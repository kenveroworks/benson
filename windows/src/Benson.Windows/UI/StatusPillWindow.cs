using System.ComponentModel;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using Wpf = System.Windows;
using WpfAutomation = System.Windows.Automation;
using WpfAnim = System.Windows.Media.Animation;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfInterop = System.Windows.Interop;
using WpfMedia = System.Windows.Media;
using WpfShapes = System.Windows.Shapes;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.UI;

/// <summary>
/// Unified Morphing Top Bar (a persistent pure-black capsule with Benson's mark and action verbs):
/// - Mode 1 (Ready / Open-Mic): 276×36 pure-black capsule with the mark as the microphone button,
///   "Ask Benson…" inline trigger, and the keycap hint of the talk shortcut
/// - Mode 2 (Typing / Steering): widens cleanly to 492 (456×46 inner bar), takes focus with saved foreground HWND
///   restoration, 30-entry secret-filtered history, voice handoff, and forced capture exclusion while typing
/// - Mode 3 (Working / Paused / Error / Confirm / Guide / Undo): 36px pure-black capsule with the mark
///   moving to match the state, click-to-steer during Thinking/Acting, Resume / Stop [■] / Dismiss [×],
///   Guide Mode bar, Undo chip, SafetyGate confirmation popover (below amber header bar), and Mini-PiP card
/// - Isolated VoiceMeterState subscription drives only the mark's rings (~15-20 Hz, 0% CPU in silence)
/// </summary>
public sealed partial class StatusPillWindow : Wpf.Window, IDisposable
{
    /// <summary>Wide enough for the confirm card and its shadow. A narrower window cuts off both.</summary>
    public const double PillWindowWidth = 384.0;
    public const double TypingWindowWidth = 492.0;

    /// <summary>Width of the resting and working bar. The reply card uses the same width.</summary>
    internal const double ReadyBarWidth = StatusPillPolicy.BarWidth;
    private const double MarkSize = 30.0;
    /// <summary>With the 0.9 border this leaves the mark the same gap at the bar's end as above and below it.</summary>
    private const double MarkInset = (CompactBarHeight - MarkSize) / 2 - 0.9;
    private const double TypingBarWidth = 456.0;
    private const double CompactBarHeight = 36.0;
    private const double TypingBarHeight = 46.0;
    /// <summary>Room in the window over the bar, and under it for its shadow and those of the cards.</summary>
    private const double AboveBar = 4.0, BelowBar = 28.0;
    private const int MaxHistoryCount = 30;

    private static readonly TimeSpan ConfirmationClickCooldown = TimeSpan.FromMilliseconds(300);

    // Frozen brushes (zero per-sync / per-hover allocations)
    internal static readonly WpfMedia.SolidColorBrush CardBorderBrush = WpfHelpers.HexBrush("#21FFFFFF");
    private static readonly WpfMedia.SolidColorBrush LightCardBorderBrush = WpfHelpers.HexBrush("#14FFFFFF");
    private static readonly WpfMedia.SolidColorBrush ReadyBorderDormantBrush = WpfHelpers.HexBrush("#1FFFFFFF");
    private static readonly WpfMedia.SolidColorBrush ReadyBorderOpenMicBrush = WpfHelpers.HexBrush("#4D5BC7FF");
    private static readonly WpfMedia.SolidColorBrush ReadyPromptIdleBrush = WpfHelpers.HexBrush("#99FFFFFF");
    private static readonly WpfMedia.SolidColorBrush ReadyPromptHoverBrush = WpfHelpers.HexBrush("#EBFFFFFF");
    private static readonly WpfMedia.SolidColorBrush WorkingBorderNormalBrush = WpfHelpers.HexBrush("#24FFFFFF");
    private static readonly WpfMedia.SolidColorBrush WorkingBorderNotedBrush = WpfHelpers.HexBrush("#D94DDB8A");
    private static readonly WpfMedia.SolidColorBrush WorkingBorderAmberBrush = WpfHelpers.HexBrush("#66FFB340");
    private static readonly WpfMedia.SolidColorBrush WorkingBorderErrorBrush = WpfHelpers.HexBrush("#66FF5A5F");
    private static readonly WpfMedia.SolidColorBrush AskingFillBrush = WpfHelpers.HexBrush(StatusPillPolicy.AskingFill);
    private static readonly WpfMedia.SolidColorBrush ErrorFillBrush = WpfHelpers.HexBrush(StatusPillPolicy.ErrorFill);
    private static readonly WpfMedia.SolidColorBrush ErrorTextBrush = WpfHelpers.HexBrush("#FFFFB4B7");
    private static readonly WpfMedia.SolidColorBrush SendDisabledBrush = WpfHelpers.HexBrush("#52FFFFFF");

    // Frozen vector geometries for a crisp 12×12 microphone glyph
    private static readonly WpfMedia.Geometry MicCapsuleGeometry = WpfHelpers.Freeze(
        WpfMedia.Geometry.Parse(BensonMark.MicrophonePath));
    private static readonly WpfMedia.Geometry MicCradleGeometry = WpfHelpers.Freeze(
        WpfMedia.Geometry.Parse(BensonMark.MicrophoneStandPath));
    private static readonly WpfMedia.Geometry MutedGeometry = WpfHelpers.Freeze(WpfMedia.Geometry.Parse(BensonMark.MutedPath));

    private readonly AppState _appState;
    private readonly GuideModeController _guide;
    private readonly Func<bool> _hasRunningTask;
    private readonly Action _onEmergencyStop;
    private readonly Action _onStopRecording;
    private readonly Action _onUndoLastTask;
    private readonly Action<string?> _onFocusPipTab;
    private readonly Action<bool> _onResolveConfirmation;
    private readonly Action? _onResumeFromPause;
    private readonly Action<string>? _onSubmitCommand;
    private readonly Action<string>? _onSteerCommand;
    private readonly Action? _onVoiceTap;
    private readonly Action? _onEndOpenSession;
    private readonly Action? _onTypingShownCue;
    private readonly Action? _onStopWatching;

    private readonly WpfThreading.DispatcherTimer _hideDebounceTimer;

    // Root container
    private readonly WpfControls.StackPanel _rootStack;
    private readonly TopBarPlacer _placer;
    /// <summary>With more than one display, an idle bar goes along when the user turns to a window on another one.</summary>
    private readonly WpfThreading.DispatcherTimer _followTimer;
    private IntPtr _frontWindow;
    private bool _opensAbove;

    // Mode 1: Ready / Open-Mic bar
    private readonly WpfControls.Border _readyBar;
    private readonly WpfControls.Border _readyMicButton;
    private readonly BensonMarkView _readyMark = new(MarkSize);
    private readonly WpfControls.Canvas _mutedGlyph = BuildMicGlyph(WpfMedia.Brushes.White, isMuted: true);
    private readonly WpfControls.TextBlock _readyPromptText;
    private HearingLine? _readyLine, _statusLine;
    private ListeningLine _confirmListens = null!;
    private readonly WpfControls.Border _readyHotkeyHintBorder;
    private readonly WpfControls.TextBlock _readyHotkeyHintText;
    /// <summary>The x beside what Benson keeps an eye on.</summary>
    private readonly WpfControls.Button _stopWatchingButton;

    // Mode 2: Typing / Steering bar
    private readonly WpfControls.Border _typingBar;
    private readonly WpfShapes.Path _typingNormalIcon;
    private readonly WpfShapes.Path _typingSteerIcon;
    private readonly WpfControls.TextBox _inputBox;
    private readonly WpfControls.TextBlock _inputPlaceholder;
    private readonly WpfControls.Button _sendButton;

    // Mode 3: Working bar
    private readonly WpfControls.Border _statusPill;
    private readonly BensonMarkView _workingMark = new(MarkSize);
    /// <summary>In place of the mark while it works muted: the task goes on, but nothing is heard. A click unmutes.</summary>
    private WpfControls.Border _workingMuted = null!;
    private readonly WpfControls.Border _statusClickArea;
    private readonly WpfShapes.Ellipse _recDot;
    private readonly WpfControls.TextBlock _statusText;
    private readonly WpfControls.Button _resumeButton;
    private readonly WpfControls.Button _stopButton;
    private readonly WpfControls.Button _dismissErrorButton;

    // Guide / Undo / Mini-PiP / Confirm
    private readonly WpfControls.Border _guidePill;
    private readonly ShowingBar _showing;
    private readonly WpfControls.Border _showingPill;
    /// <summary>What the buttons say while Benson watches the user do a task.</summary>
    public Action<Benson.Core.Brain.ShowingOrder>? OnShowing { get; set; }
    private readonly WpfControls.TextBlock _guideStepText;

    private readonly WpfControls.Button _undoChipButton;
    private readonly WpfControls.TextBlock _undoDotText;
    private readonly WpfControls.TextBlock _undoSummaryText;
    private readonly WpfControls.StackPanel _undoRow;
    private readonly TickView _undoTick = new(cornerRadius: 12, isSmall: true) { Width = 44, Height = 24 };
    private readonly WpfMedia.ScaleTransform _undoLineSize = new(1, 1);
    private readonly WpfControls.Border _undoLine;
    private readonly WpfThreading.DispatcherTimer _undoLineTimer;

    private readonly WpfControls.Button _pipCardButton;
    private readonly WpfControls.TextBlock _pipTitleText;
    private readonly WpfControls.Image _pipImage;

    private ToDoList? _toDos;
    private ToDoCard? _toDo;
    private readonly TipLine _tip;
    private readonly WpfControls.Border _confirmCard;
    private readonly UpdateCardView _updateCard;
    private readonly DropTrayView _dropTray;
    /// <summary>Below the card: what Benson answers to a question about it.</summary>
    private readonly WpfControls.Border _cardReply;
    private readonly WpfControls.TextBlock _cardReplyText;
    private readonly WpfControls.StackPanel _confirmArea;
    private readonly WpfControls.TextBlock _confirmTitle;
    private readonly WpfControls.TextBlock _confirmMessage;
    private readonly WpfControls.Border _confirmDetailBox;
    private readonly WpfControls.TextBlock _confirmDetail;
    private readonly WpfControls.Button _confirmDeny;
    private readonly WpfControls.Button _confirmAllow;
    private readonly TickView _confirmTick = new(cornerRadius: 19);
    private readonly TickView _confirmCross = new(cornerRadius: 19, isCross: true);
    private readonly WpfControls.Grid _confirmButtons;
    private readonly DontAskAgain _dontAskAgain;
    private QuestionAnswer _shownAnswer;
    private readonly WpfControls.TextBlock _confirmVoiceHint;

    // Typing & command history state
    private readonly List<string> _history = [];
    private int? _historyIndex;
    private int _placeholderIndex;
    private string _draftBeforeHistory = string.Empty;
    private IntPtr _previousHwnd;
    private volatile bool _isTypingMode;
    private int _typingOpened;
    private bool _suppressDeactivate;

    // Visual & dodge state
    private bool _isOpenMicVisual;
    private bool _isMicHovered;
    private int _dodgeDepth;
    private RectD _dodgedFrame;
    private PendingConfirmation? _lastConfirmation;
    private WpfControls.ScrollViewer _confirmScroll = null!;
    /// <summary>The question about a message that the text bar was opened for.</summary>
    private PendingConfirmation? _answering;
    private DateTime _confirmShownAtUtc;
    private bool _disposed;
    private byte[]? _lastPipBytes;
    private string? _activePipTabId;

    public bool IsTypingMode => _isTypingMode;
    /// <summary>Behind the card about an update. Set by the app.</summary>
    public UpdateNews? News { get; set; }
    public bool IsPointerOnUpdateCard => IsVisible && _updateCard.IsMouseOver;

    public StatusPillWindow(
        AppState appState,
        GuideModeController guide,
        Func<bool> hasRunningTask,
        Action onEmergencyStop,
        Action onStopRecording,
        Action onUndoLastTask,
        Action<string?> onFocusPipTab,
        Action<bool> onResolveConfirmation,
        Action? onResumeFromPause = null,
        Action<string>? onSubmitCommand = null,
        Action<string>? onSteerCommand = null,
        Action? onVoiceTap = null,
        Action? onEndOpenSession = null,
        Action? onTypingShownCue = null,
        Action? onStopWatching = null)
    {
        _appState = appState;
        _guide = guide;
        _hasRunningTask = hasRunningTask;
        _onEmergencyStop = onEmergencyStop;
        _onStopRecording = onStopRecording;
        _onUndoLastTask = onUndoLastTask;
        _onFocusPipTab = onFocusPipTab;
        _onResolveConfirmation = onResolveConfirmation;
        _onResumeFromPause = onResumeFromPause;
        _onSubmitCommand = onSubmitCommand;
        _onSteerCommand = onSteerCommand;
        _onVoiceTap = onVoiceTap;
        _onEndOpenSession = onEndOpenSession;
        _onTypingShownCue = onTypingShownCue;
        _onStopWatching = onStopWatching;
        _placer = new TopBarPlacer(appState);

        Title = "Benson";
        Width = PillWindowWidth;
        SizeToContent = Wpf.SizeToContent.Height;
        AllowsTransparency = true;
        WindowStyle = Wpf.WindowStyle.None;
        Background = WpfHelpers.TransparentBrush;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = Wpf.ResizeMode.NoResize;
        Focusable = false;

        WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: true);
        WpfHelpers.SetStealthExcludeFromCapture(this, _appState.StealthOnScreenShare);

        // 1. Mode 1: Ready / Open-Mic bar
        (_readyBar, _readyMicButton, _readyPromptText, _readyHotkeyHintBorder, _readyHotkeyHintText, _stopWatchingButton) = BuildReadyBar();

        // 2. Mode 2: Typing / Steering bar
        (_typingBar, _typingNormalIcon, _typingSteerIcon, _inputBox, _inputPlaceholder, _sendButton) = BuildTypingBar();

        // 3. Mode 3: Working status bar
        (_statusPill, _statusClickArea, _recDot, _statusText, _resumeButton, _stopButton, _dismissErrorButton) = BuildStatusPill();

        // 4. Guide mode bar
        (_guidePill, _guideStepText) = BuildGuidePill();
        _showing = new ShowingBar(order => OnShowing?.Invoke(order));
        _showingPill = SmallPill(_showing);
        _showingPill.Cursor = WpfInput.Cursors.IBeam;
        _showingPill.MouseLeftButtonUp += (_, _) => EnterTypingMode();

        // 5. Undo chip
        _undoLine = new WpfControls.Border
        {
            Height = 1.5,
            Background = WpfHelpers.HexBrush("#8CFFFFFF"),
            VerticalAlignment = Wpf.VerticalAlignment.Bottom,
            RenderTransform = _undoLineSize,
            IsHitTestVisible = false
        };
        _undoLineTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromSeconds(1.0 / 30) };
        _undoLineTimer.Tick += (_, _) => UpdateUndoLine();
        (_undoChipButton, _undoRow, _undoDotText, _undoSummaryText) = BuildUndoChip();

        // 6. Mini-PiP card
        (_pipCardButton, _pipTitleText, _pipImage) = BuildPipCard();

        // 7. Confirm popover card
        (_confirmCard, _confirmTitle, _confirmMessage, _confirmDetailBox, _confirmDetail, _confirmButtons, _confirmDeny, _confirmAllow, _confirmVoiceHint) = BuildConfirmCard();
        _dontAskAgain = new DontAskAgain((place, onlyToday) =>
        {
            if (!CanAcceptConfirmationApproval()) return;
            _appState.SendUnasked(place, onlyToday);
            _onResolveConfirmation(true);
        });
        var cardParts = ((WpfControls.StackPanel)_confirmCard.Child).Children;
        cardParts.Insert(cardParts.IndexOf(_confirmListens), _dontAskAgain);
        BuildMessageEditor(cardParts);
        (_cardReply, _cardReplyText) = BuildCardReply();
        _confirmArea = new WpfControls.StackPanel
        {
            Margin = new Wpf.Thickness(0, 6, 0, 0),
            RenderTransform = new WpfMedia.ScaleTransform(1, 1),
            RenderTransformOrigin = new Wpf.Point(0.5, 0),
            Children = { _confirmCard, _cardReply }
        };

        _rootStack = new WpfControls.StackPanel
        {
            Orientation = WpfControls.Orientation.Vertical,
            HorizontalAlignment = Wpf.HorizontalAlignment.Center,
            Margin = new Wpf.Thickness(18, AboveBar, 18, BelowBar)
        };
        _rootStack.Children.Add(_readyBar);
        _rootStack.Children.Add(_typingBar);
        _rootStack.Children.Add(_statusPill);
        _rootStack.Children.Add(_guidePill);
        _rootStack.Children.Add(_showingPill);
        _rootStack.Children.Add(_undoChipButton);
        _tip = new TipLine(_appState);
        _rootStack.Children.Add(_tip);
        _rootStack.Children.Add(_confirmArea);
        _rootStack.Children.Add(_pipCardButton);
        _updateCard = new UpdateCardView(yes => News?.Answer(yes), () => News?.OpenPage());
        _rootStack.Children.Add(_updateCard);
        _dropTray = new DropTrayView(_appState.Drop);
        _rootStack.Children.Add(_dropTray);

        Content = _rootStack;
        AddDragging();
        TakeDrops();

        _followTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _followTimer.Tick += (_, _) => FollowUser();
        SizeChanged += (_, _) =>
        {
            if (!_disposed && _opensAbove) PlaceBar();
        };

        _hideDebounceTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(220)
        };
        _hideDebounceTimer.Tick += (_, _) =>
        {
            _hideDebounceTimer.Stop();
            if (_disposed) return;
            if (!IsActiveState())
            {
                if (IsVisible) Hide();
            }
        };

        Deactivated += (_, _) =>
        {
            if (!_disposed && !_suppressDeactivate && _isTypingMode)
                ExitTypingMode(restoreFocus: false);
            if (!_disposed && !_suppressDeactivate) _toDo?.StopWriting();
        };
        Closing += (_, e) =>
        {
            if (!_disposed)
            {
                e.Cancel = true;
                if (_isTypingMode)
                    ExitTypingMode(restoreFocus: true);
            }
        };

        _appState.PropertyChanged += OnAppStatePropertyChanged;
        _appState.VoiceMeter.PropertyChanged += OnVoiceMeterPropertyChanged;
        _appState.LiveCaption.Changed += OnHeardWordsChanged;
        _guide.StateChanged += OnGuideStateChanged;
        _appState.Drop.ReadPicture = DropTrayView.ForTheModel;
        _appState.Drop.Changed += SyncNow;

        // Pre-warm HWND for 0 ms reveal and sync initial visibility (Ready bar shows immediately if AlwaysShowCommandBar)
        WpfHelpers.EnsureWindowHandle(this);
        SyncOnUiThread();
    }

    // MARK: - The to-do list

    /// <summary>The bars, of which one shows at a time.</summary>
    private Wpf.FrameworkElement[] Bars => [_readyBar, _typingBar, _statusPill, _guidePill, _showingPill, _undoChipButton];

    /// <summary>Puts the to-do list under the bar.</summary>
    public void ShowToDos(ToDoList list)
    {
        (_toDos, _toDo) = (list, new ToDoCard(list, TakeKeysForToDo));
        _rootStack.Children.Insert(_opensAbove ? _rootStack.Children.IndexOf(_readyBar) : _rootStack.Children.IndexOf(_undoChipButton) + 1, _toDo);
        list.Changed += SyncNow;
        SyncNow();
    }

    /// <summary>The list and the bar are one card: together they have its round corners. A question or news takes the place of the list.</summary>
    private void SyncToDo(ToDoList list)
    {
        bool shows = list.IsShown && _confirmCard.Visibility != Wpf.Visibility.Visible && _updateCard.Visibility != Wpf.Visibility.Visible;
        _toDo!.Visibility = shows ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        // These two are only as wide as their words, but one card has one width.
        double width = ReadyBarWidth;
        foreach (var pill in new[] { _guidePill, _showingPill })
        {
            pill.MinWidth = shows ? ReadyBarWidth : 0;
            if (!shows || pill.Visibility != Wpf.Visibility.Visible) continue;
            pill.Measure(new Wpf.Size(double.PositiveInfinity, double.PositiveInfinity));
            width = Math.Max(width, pill.DesiredSize.Width);
        }
        if (shows)
        {
            _toDo.Width = _typingBar.Visibility == Wpf.Visibility.Visible ? TypingBarWidth : width;
            _toDo.Sync(_opensAbove);
            _toDo.Measure(new Wpf.Size(double.PositiveInfinity, double.PositiveInfinity));
        }
        else _toDo.StopWriting();
        _placer.ListHeight = shows ? _toDo.DesiredSize.Height : 0;
        foreach (var bar in Bars)
        {
            var edge = bar as WpfControls.Border;
            if (bar is WpfControls.Button button)
            {
                button.ApplyTemplate();
                edge = button.Template.FindName("bd", button) as WpfControls.Border;
            }
            if (edge is null) continue;
            double round = bar == _typingBar ? 20 : CompactBarHeight / 2, line = edge.BorderThickness.Left;
            edge.CornerRadius = !shows ? new Wpf.CornerRadius(round) : _opensAbove ? new Wpf.CornerRadius(0, 0, round, round) : new Wpf.CornerRadius(round, round, 0, 0);
            // The edge lets the desktop through, so there is none where the list goes on.
            edge.BorderThickness = !shows ? new Wpf.Thickness(line) : _opensAbove ? new Wpf.Thickness(line, 0, line, line) : new Wpf.Thickness(line, line, line, 0);
        }
    }

    /// <summary>Under the list, or under the bar while there is none, so it covers nothing. A question, news or an answer takes its place.</summary>
    private void SyncTip()
    {
        double list = _toDo is { Visibility: Wpf.Visibility.Visible } toDo ? toDo.DesiredSize.Height : 0;
        bool mayShow = _statusPill.Visibility == Wpf.Visibility.Visible && _confirmCard.Visibility != Wpf.Visibility.Visible &&
            _updateCard.Visibility != Wpf.Visibility.Visible && _dropTray.Visibility != Wpf.Visibility.Visible && string.IsNullOrWhiteSpace(_appState.ReplyCardText);
        _placer.ListHeight = list + _tip.Sync(ReadyBarWidth, mayShow, _opensAbove);
    }

    private void TakeKeysForToDo(bool takes) => TakeKeys(takes, _toDo!.FocusField);

    /// <summary>The keys go to a field of a card, or back to the app that had them.</summary>
    private void TakeKeys(bool takes, Action? focus)
    {
        if (_disposed || _isTypingMode) return;
        var before = _previousHwnd;
        _suppressDeactivate = true;
        try
        {
            if (takes)
            {
                var front = WpfHelpers.GetForegroundWindow();
                if (front != IntPtr.Zero && front != new WpfInterop.WindowInteropHelper(this).Handle) _previousHwnd = front;
                Focusable = true;
                WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: false);
                Native.Win32.EarnTheForeground();
                Activate();
                focus?.Invoke();
                return;
            }
            _previousHwnd = IntPtr.Zero;
            WpfInput.Keyboard.ClearFocus();
            Focusable = false;
            WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: true);
            if (before != IntPtr.Zero && Native.Win32.IsInFront(new WpfInterop.WindowInteropHelper(this).Handle)) WpfHelpers.SetForegroundWindow(before);
        }
        finally { _suppressDeactivate = false; }
    }

    // MARK: - Public API

    public void SyncNow()
    {
        if (_disposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (Dispatcher.CheckAccess())
            SyncOnUiThread();
        else
            Dispatcher.BeginInvoke(new Action(SyncOnUiThread));
    }

    public void EnterTypingMode()
    {
        RunOnUi(() =>
        {
            if (_disposed) return;
            var question = _appState.PendingConfirmation;
            if (question is { IsMessage: false }) return;

            if (_isTypingMode)
            {
                if (!IsVisible) Show();
                WpfHelpers.SetStealthExcludeFromCapture(this, exclude: true);
                Topmost = true;
                TakeKeyboard();
                return;
            }

            // Capture the user's active window BEFORE taking focus so we can restore it on submit/Esc/voice.
            var ownHwnd = new WpfInterop.WindowInteropHelper(this).Handle;
            var fg = WpfHelpers.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != ownHwnd)
                _previousHwnd = fg;

            _hideDebounceTimer.Stop();
            _isTypingMode = true;
            _answering = question;
            // The text bar opens on the display in use.
            _placer.Release();

            bool steering = _hasRunningTask();
            _typingNormalIcon.Visibility = steering ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
            _typingSteerIcon.Visibility = steering ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _inputPlaceholder.Text = steering ? $"Steer {AssistantName.Current}\u2026" : _appState.Drop.Items.Count > 0 ? BarDrop.Ask : ThingsToTry.Placeholder(_placeholderIndex++, AssistantName.Current);

            _inputBox.Text = string.Empty;
            _historyIndex = null;
            _draftBeforeHistory = string.Empty;
            UpdateInputAffordances();

            Focusable = true;
            WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: false);
            WpfHelpers.SetStealthExcludeFromCapture(this, exclude: true);

            _suppressDeactivate = true;
            try
            {
                SyncOnUiThread();
                if (!IsVisible)
                    Show();
                WpfHelpers.SetStealthExcludeFromCapture(this, exclude: true);
                Topmost = true;
                TakeKeyboard();
            }
            finally
            {
                Dispatcher.BeginInvoke(WpfThreading.DispatcherPriority.Input, new Action(() =>
                {
                    _suppressDeactivate = false;
                    if (!_disposed && _isTypingMode && IsVisible)
                    {
                        _inputBox.Focus();
                        WpfInput.Keyboard.Focus(_inputBox);
                        KeepKeyboard();
                    }
                }));
            }

            _onTypingShownCue?.Invoke();
        });
    }

    /// <summary>
    /// The shortcut comes through the keyboard hook, which gives no right to come forward. Without that right the words, and
    /// the Enter behind them, go to the app in front.
    /// </summary>
    private void TakeKeyboard()
    {
        Native.Win32.EarnTheForeground();
        Activate();
        _inputBox.Focus();
        WpfInput.Keyboard.Focus(_inputBox);
    }

    /// <summary>Tries again when Windows refused. A field that still has no keyboard is closed: it would look ready and is not.</summary>
    private async void KeepKeyboard()
    {
        int opened = ++_typingOpened;
        var own = new WpfInterop.WindowInteropHelper(this).Handle;
        for (int left = 4; !Native.Win32.IsInFront(own); left--)
        {
            if (left == 0)
            {
                ExitTypingMode(restoreFocus: false);
                _appState.AppendLog("The field to type in did not get the keyboard, closed again");
                _appState.ShowBarNote("Click here to type", 4);
                return;
            }
            await Task.Delay(40);
            if (_disposed || !_isTypingMode || opened != _typingOpened) return;
            TakeKeyboard();
        }
    }

    public void ExitTypingMode(bool restoreFocus)
    {
        RunOnUi(() =>
        {
            if (_disposed) return;
            if (!_isTypingMode)
            {
                if (restoreFocus && _previousHwnd != IntPtr.Zero)
                {
                    var target = _previousHwnd;
                    _previousHwnd = IntPtr.Zero;
                    WpfHelpers.SetForegroundWindow(target);
                }
                return;
            }

            var prev = _previousHwnd;
            _previousHwnd = IntPtr.Zero;

            _isTypingMode = false;
            _inputBox.Text = string.Empty;
            _historyIndex = null;
            _draftBeforeHistory = string.Empty;
            UpdateInputAffordances();

            _suppressDeactivate = true;
            try
            {
                WpfInput.Keyboard.ClearFocus();
                Focusable = false;
                WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: true);
                WpfHelpers.SetStealthExcludeFromCapture(this, _appState.StealthOnScreenShare);

                if (!IsActiveState())
                {
                    _hideDebounceTimer.Stop();
                    if (IsVisible) Hide();
                }
                else
                {
                    SyncOnUiThread();
                }
            }
            finally
            {
                _suppressDeactivate = false;
            }

            if (restoreFocus && prev != IntPtr.Zero)
            {
                WpfHelpers.SetForegroundWindow(prev);
            }
        });
    }

    /// <summary>Closes the text bar, and is done once the app the user was in has had time to take the keyboard back.</summary>
    public async Task LeaveTypingAsync()
    {
        if (_disposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        bool wasTyping = await Dispatcher.InvokeAsync(() =>
        {
            bool typing = _isTypingMode;
            if (typing) ExitTypingMode(restoreFocus: true);
            return typing;
        });
        if (wasTyping) await Task.Delay(120).ConfigureAwait(false);
    }

    public void ToggleTypingMode()
    {
        RunOnUi(() =>
        {
            if (_disposed) return;
            if (_isTypingMode) ExitTypingMode(restoreFocus: true);
            else EnterTypingMode();
        });
    }

    public void RecordCommandHistory(string cmd)
    {
        var trimmed = (cmd ?? string.Empty).Trim();
        _appState.NoteStatusTarget(trimmed);
        if (trimmed.Length == 0 || PrivacyRedactor.ContainsSecret(trimmed)) return;
        RunOnUi(() =>
        {
            if (_history.Count == 0 || !string.Equals(_history[^1], trimmed, StringComparison.Ordinal))
            {
                _history.Add(trimmed);
                if (_history.Count > MaxHistoryCount)
                    _history.RemoveRange(0, _history.Count - MaxHistoryCount);
            }
        });
    }

    public void HideImmediately()
    {
        if (_disposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        void DoHide()
        {
            _hideDebounceTimer.Stop();
            _followTimer.Stop();
            _placer.Release();
            _dodgeDepth = 0;
            _isTypingMode = false;
            _isOpenMicVisual = false;
            _previousHwnd = IntPtr.Zero;
            _lastConfirmation = null;
            Focusable = false;
            WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: true);
            if (IsVisible) Hide();
        }
        if (Dispatcher.CheckAccess()) DoHide();
        else Dispatcher.BeginInvoke(new Action(DoHide));
    }

    protected override void OnDpiChanged(Wpf.DpiScale oldDpi, Wpf.DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_disposed) return;
        WpfHelpers.SetStealthExcludeFromCapture(this, _isTypingMode || _appState.StealthOnScreenShare);
        // On a display with another scale the window has another size.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_disposed && IsVisible) PlaceBar();
        }));
    }

    public async Task<T> WithTemporaryDodgeAsync<T>(PointD globalPoint, Func<Task<T>> action)
    {
        if (_disposed)
            return await action().ConfigureAwait(false);

        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            if (_appState.PendingConfirmation is not null)
                throw new InvalidOperationException("Blocked click on active confirmation dialog");
            return await action().ConfigureAwait(false);
        }

        (bool blocked, bool dodged) = await Dispatcher.InvokeAsync(() =>
        {
            if (_disposed)
                return (false, false);

            // Never dodge while the user is actively typing or steering inline.
            if (_isTypingMode && _appState.PendingConfirmation is null)
                return (false, false);

            double scale = WpfHelpers.GetDpiScale(this);
            if (_appState.PendingConfirmation is not null)
            {
                double confirmPad = Math.Max(12.0, 12.0 * scale);
                if (IsVisible)
                {
                    var confirmFrame = WpfHelpers.GetWindowPhysicalBounds(this);
                    if (confirmFrame.InsetBy(-confirmPad, -confirmPad).Contains(globalPoint))
                        return (true, false);
                }
                else if (_dodgeDepth > 0 && _dodgedFrame.InsetBy(-confirmPad, -confirmPad).Contains(globalPoint))
                {
                    return (true, false);
                }
                return (false, false);
            }

            if (!IsVisible && _dodgeDepth == 0)
                return (false, false);

            var frame = _dodgeDepth > 0 ? _dodgedFrame : WpfHelpers.GetWindowPhysicalBounds(this);
            double pad = 36.0 * scale;
            if (!frame.InsetBy(-pad, -pad).Contains(globalPoint))
                return (false, false);

            if (_dodgeDepth == 0)
            {
                _dodgedFrame = frame;
                WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: true, noActivate: true);
                Hide();
            }
            _dodgeDepth++;
            return (false, true);
        });

        if (blocked)
            throw new InvalidOperationException("Blocked click on active confirmation dialog");

        if (!dodged)
            return await action().ConfigureAwait(false);

        try
        {
            await Task.Delay(25).ConfigureAwait(false);
            return await action().ConfigureAwait(false);
        }
        finally
        {
            if (!_disposed && !Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_disposed) return;
                    if (_dodgeDepth > 0) _dodgeDepth--;
                    if (_dodgeDepth == 0)
                    {
                        WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: !_isTypingMode);
                        if (IsActiveState()) SyncOnUiThread();
                    }
                });
            }
        }
    }

    // MARK: - Reactive Listeners

    private void OnAppStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppState.IsWakeListeningEnabled) && !_appState.IsWakeListeningEnabled) _toDos?.BarGoes();
        switch (e.PropertyName)
        {
            case nameof(AppState.Phase):
            case nameof(AppState.PendingConfirmation):
            case nameof(AppState.CanUndoLastTask):
            case nameof(AppState.LastTaskUndoSummary):
            case nameof(AppState.UndoAnswer):
            case nameof(AppState.AnsweredQuestion):
            case nameof(AppState.QuestionAnswer):
            case nameof(AppState.CardTalk):
            case nameof(AppState.Idea):
            case nameof(AppState.BackgroundPipThumbnail):
            case nameof(AppState.BackgroundPipTabTitle):
            case nameof(AppState.BackgroundPipTabId):
            case nameof(AppState.IsScreenRecording):
            case nameof(AppState.ScreenRecordingCountdown):
            case nameof(AppState.LiveStatusText):
            case nameof(AppState.IsNoted):
            case nameof(AppState.Showing):
            case nameof(AppState.Notes):
            case nameof(AppState.Live):
            case nameof(AppState.IsHoldingForVoice):
            case nameof(AppState.LiveStatusTarget):
            case nameof(AppState.ErrorPillLabel):
            case nameof(AppState.PausedByUserTakeover):
            case nameof(AppState.IsSessionAwake):
            case nameof(AppState.IsWakeListeningEnabled):
            case nameof(AppState.IsMuted):
            case nameof(AppState.BarNote):
            case nameof(AppState.ActiveWatcherSummary):
            case nameof(AppState.UpdateCard):
            case nameof(AppState.ListeningEnabled):
            case nameof(AppState.IsListeningPausedForLock):
            case nameof(AppState.StatusPillPlacement):
            case nameof(AppState.TopBarSpots):
            case nameof(AppState.AlwaysShowCommandBar):
            case nameof(AppState.ShowsMascot):
            case nameof(AppState.IsSmiling):
            case nameof(AppState.TalkKeys):
            case nameof(AppState.WakeWord):
            case nameof(AppState.StealthOnScreenShare):
            case nameof(AppState.RequireVoiceConfirmation):
                SyncNow();
                break;
        }
    }

    private void OnVoiceMeterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(VoiceMeterState.Level)) return;
        if (_disposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (Dispatcher.CheckAccess()) UpdateMarkLevels();
        else Dispatcher.BeginInvoke(new Action(UpdateMarkLevels));
    }

    /// <summary>Raised while the listening part holds its lock, so never waited for.</summary>
    private void OnHeardWordsChanged()
    {
        if (_disposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(new Action(RefreshHeardWords));
    }

    /// <summary>The bar shows the wave while the user speaks, a card their words.</summary>
    private void RefreshHeardWords()
    {
        if (_disposed) return;
        bool isHearing = _readyLine?.Refresh(_isOpenMicVisual && _appState.LiveCaption.HasText, _appState.KeepsStill) == true;
        // While the user speaks there is only the wave, and what the bar has to say needs the room.
        _readyHotkeyHintBorder.Visibility = isHearing || _readyHotkeyHintText.Text.Length == 0 || _appState.BarLine is not null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
        _statusLine?.Refresh(StatusPillPolicy.ShowsWave(_appState), _appState.KeepsStill);
        RefreshCardWords();
    }

    /// <summary>The card shows that it is listening, and the words it hears.</summary>
    private void RefreshCardWords()
    {
        // While the user writes, nothing that is said is an answer.
        bool writes = IsChangingMessage, hears = _appState.HearsAnswers && !writes;
        _confirmListens.Refresh(hears);
        _confirmListens.Visibility = (hears || writes) && _confirmVoiceHint.Text.Length > 0 ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
    }

    private void OnGuideStateChanged() => SyncNow();

    private UnifiedBarDisplayMode ResolveCurrentMode() =>
        StatusPillPolicy.ResolveUnifiedBarMode(
            phase: _appState.Phase,
            isTypingMode: _isTypingMode,
            hasRunningTask: _hasRunningTask(),
            alwaysShowCommandBar: _appState.AlwaysShowCommandBar,
            isSessionAwake: _appState.IsSessionAwake,
            isListeningEnabled: _appState.IsWakeListeningEnabled,
            isPausedForLock: _appState.IsListeningPausedForLock,
            hasPendingConfirmation: _appState.PendingConfirmation is not null,
            isMessageQuestion: _appState.PendingConfirmation is { IsMessage: true },
            isScreenRecording: _appState.IsScreenRecording,
            recordingCountdown: _appState.ScreenRecordingCountdown,
            canUndoLastTask: _appState.CanUndoLastTask,
            errorPillLabel: _appState.ErrorPillLabel,
            pausedByUserTakeover: _appState.PausedByUserTakeover,
            isGuideActive: _guide.IsActive,
            isMuted: _appState.IsMuted,
            note: _appState.Drop.Line ?? _appState.BarLine,
            isBeingShown: _appState.Showing is not null || _appState.Notes is not null || _appState.Live is not null,
            isListAskedFor: _toDos is { KeepsBar: true });

    /// <summary>A file, a picture or some text can be dropped on the bar, to ask about it.</summary>
    private void TakeDrops()
    {
        AllowDrop = true;
        void Over(object sender, Wpf.DragEventArgs e)
        {
            bool takes = DropTrayView.Takes(e.Data);
            e.Effects = takes ? Wpf.DragDropEffects.Copy : Wpf.DragDropEffects.None;
            e.Handled = true;
            _appState.Drop.IsOver = takes;
        }
        PreviewDragEnter += Over;
        PreviewDragOver += Over;
        PreviewDragLeave += (_, _) => _appState.Drop.IsOver = false;
        PreviewDrop += (_, e) =>
        {
            e.Handled = true;
            _appState.Drop.IsOver = false;
            _appState.Drop.Add(DropTrayView.Things(e.Data));
        };
    }

    private bool IsActiveState() => ResolveCurrentMode() != UnifiedBarDisplayMode.Hidden;

    // MARK: - Core Sync

    private void SyncOnUiThread()
    {
        if (_disposed) return;

        // If SafetyGate raises a confirmation while typing, exit typing cleanly so approval UI is never occluded.
        if (_isTypingMode && _appState.PendingConfirmation is { } raised && !ReferenceEquals(raised, _answering))
        {
            _isTypingMode = false;
            _previousHwnd = IntPtr.Zero;
            _inputBox.Text = string.Empty;
            _historyIndex = null;
            _draftBeforeHistory = string.Empty;
            UpdateInputAffordances();
            _suppressDeactivate = true;
            try
            {
                WpfInput.Keyboard.ClearFocus();
                Focusable = false;
                WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: true);
            }
            finally
            {
                _suppressDeactivate = false;
            }
        }

        WpfHelpers.SetStealthExcludeFromCapture(this, _isTypingMode || _appState.StealthOnScreenShare);

        ShowAnswer(_appState.QuestionAnswer);
        var mode = ResolveCurrentMode();
        if (mode == UnifiedBarDisplayMode.Hidden)
        {
            _lastConfirmation = null;
            _isOpenMicVisual = false;
            _placer.ListHeight = 0;
            _toDo?.StopWriting();
            // A reply opens where the bar would be, and stays there.
            if (string.IsNullOrEmpty(_appState.ReplyText)) PlaceBar();
            _placer.Release();
            _followTimer.Stop();
            if (IsVisible && !_hideDebounceTimer.IsEnabled)
                _hideDebounceTimer.Start();
            return;
        }

        _hideDebounceTimer.Stop();
        bool wasConfirmVisible = IsVisible && _confirmCard.Visibility == Wpf.Visibility.Visible;

        var phase = _appState.Phase;
        var pending = _appState.PendingConfirmation;
        var question = _appState.QuestionOnScreen;
        var isRec = _appState.IsScreenRecording;
        var countdown = _appState.ScreenRecordingCountdown;
        var isRecActive = isRec || (countdown ?? 0) > 0;
        var guideActive = _guide.IsActive;
        var errorLabel = _appState.ErrorPillLabel;
        var pausedByUser = _appState.PausedByUserTakeover;

        _showingPill.Visibility = mode == UnifiedBarDisplayMode.Showing ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        if (_appState.Showing is { } sign) _showing.Show(sign);
        else if (_appState.Notes is { } notes) _showing.Show(notes, _appState.IsMuted);
        else if (_appState.Live is { } live) _showing.Show(live, _appState.IsMuted, _appState.LiveStatusText);
        switch (mode)
        {
            case UnifiedBarDisplayMode.Showing:
                _isOpenMicVisual = false;
                foreach (var other in new Wpf.UIElement[] { _readyBar, _typingBar, _statusPill, _guidePill, _undoChipButton, _confirmCard, _cardReply, _pipCardButton }) other.Visibility = Wpf.Visibility.Collapsed;
                break;

            case UnifiedBarDisplayMode.Typing:
            case UnifiedBarDisplayMode.TypingSteering:
            {
                _isOpenMicVisual = false;
                _readyBar.Visibility = Wpf.Visibility.Collapsed;
                _typingBar.Visibility = Wpf.Visibility.Visible;
                _statusPill.Visibility = Wpf.Visibility.Collapsed;
                _guidePill.Visibility = Wpf.Visibility.Collapsed;
                _undoChipButton.Visibility = Wpf.Visibility.Collapsed;
                _confirmCard.Visibility = question is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
                _pipCardButton.Visibility = Wpf.Visibility.Collapsed;
                if (question is not null) FillConfirmCard(question);
                else _cardReply.Visibility = Wpf.Visibility.Collapsed;

                bool steering = mode == UnifiedBarDisplayMode.TypingSteering;
                WpfAutomation.AutomationProperties.SetName(_inputBox, steering ? $"Steer {AssistantName.Current}" : $"Command for {AssistantName.Current}");
                _typingNormalIcon.Visibility = steering ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
                _typingSteerIcon.Visibility = steering ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
                if (steering) _inputPlaceholder.Text = $"Steer {AssistantName.Current}\u2026";
                else if (_appState.Drop.Items.Count > 0) _inputPlaceholder.Text = BarDrop.Ask;
                else if (_inputPlaceholder.Text == BarDrop.Ask || _inputPlaceholder.Text.StartsWith("Steer ", StringComparison.Ordinal)) _inputPlaceholder.Text = ThingsToTry.Placeholder(_placeholderIndex, AssistantName.Current);
                break;
            }

            case UnifiedBarDisplayMode.Ready:
            case UnifiedBarDisplayMode.ReadyOpenMic:
            {
                bool openMic = mode == UnifiedBarDisplayMode.ReadyOpenMic;
                _isOpenMicVisual = openMic;
                _readyBar.Visibility = Wpf.Visibility.Visible;
                _typingBar.Visibility = Wpf.Visibility.Collapsed;
                _statusPill.Visibility = Wpf.Visibility.Collapsed;
                _guidePill.Visibility = Wpf.Visibility.Collapsed;
                _undoChipButton.Visibility = Wpf.Visibility.Collapsed;
                _confirmCard.Visibility = _cardReply.Visibility = Wpf.Visibility.Collapsed;
                _pipCardButton.Visibility = Wpf.Visibility.Collapsed;

                _readyBar.BorderBrush = openMic ? ReadyBorderOpenMicBrush : ReadyBorderDormantBrush;
                _readyPromptText.Text = StatusPillPolicy.ReadyText(AssistantName.Current, _appState.IsMuted, _appState.Drop.Line ?? _appState.BarLine);
                _readyBar.ToolTip = _appState.ActiveWatcherSummary;
                _stopWatchingButton.Visibility = _appState.ActiveWatcherSummary is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
                WpfAutomation.AutomationProperties.SetName(_readyBar, $"Ask {AssistantName.Current}");

                _readyHotkeyHintText.Text = _appState.TalkKeys?.Name ?? string.Empty;

                UpdateReadyMicVisual();
                RefreshHeardWords();
                break;
            }

            case UnifiedBarDisplayMode.UndoChip:
            {
                _isOpenMicVisual = false;
                _readyBar.Visibility = Wpf.Visibility.Collapsed;
                _typingBar.Visibility = Wpf.Visibility.Collapsed;
                _statusPill.Visibility = Wpf.Visibility.Collapsed;
                _guidePill.Visibility = Wpf.Visibility.Collapsed;
                _confirmCard.Visibility = _cardReply.Visibility = Wpf.Visibility.Collapsed;
                _pipCardButton.Visibility = Wpf.Visibility.Collapsed;
                _undoChipButton.Visibility = Wpf.Visibility.Visible;

                var summary = _appState.LastTaskUndoSummary;
                bool hasSummary = !string.IsNullOrWhiteSpace(summary);
                _undoDotText.Visibility = hasSummary ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
                _undoSummaryText.Visibility = hasSummary ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
                _undoSummaryText.Text = summary;
                _undoChipButton.ToolTip = $"Rewind {AssistantName.Current}'s last reversible actions";
                WpfAutomation.AutomationProperties.SetName(_undoChipButton, hasSummary ? $"Undo: {summary}" : "Undo last task");
                var answer = _appState.UndoAnswer;
                _undoRow.Opacity = answer switch { QuestionAnswer.None => 1, QuestionAnswer.Heard => 0.6, _ => 0 };
                _undoTick.Show(answer == QuestionAnswer.Yes, _appState.KeepsStill);
                break;
            }

            case UnifiedBarDisplayMode.Working:
            default:
            {
                _isOpenMicVisual = false;
                _readyBar.Visibility = Wpf.Visibility.Collapsed;
                _typingBar.Visibility = Wpf.Visibility.Collapsed;
                _undoChipButton.Visibility = Wpf.Visibility.Collapsed;
                _confirmCard.Visibility = question is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
                if (question is not null) FillConfirmCard(question);
                else _cardReply.Visibility = Wpf.Visibility.Collapsed;

                bool isPausedState = !isRecActive &&
                                     pending is null &&
                                     (phase == JarvisPhase.Paused || (pausedByUser && phase is JarvisPhase.Sleeping or JarvisPhase.Acting));

                bool isErrorState = !isRecActive &&
                                    pending is null &&
                                    !isPausedState &&
                                    (phase == JarvisPhase.Error || (!string.IsNullOrWhiteSpace(errorLabel) && phase == JarvisPhase.Sleeping));

                _statusPill.Background = pending is not null ? AskingFillBrush : isErrorState ? ErrorFillBrush : WpfHelpers.BlackBrush;
                if (pending is not null)
                {
                    // Amber inline header bar directly above the confirmation card
                    _guidePill.Visibility = Wpf.Visibility.Collapsed;
                    _statusPill.Visibility = Wpf.Visibility.Visible;
                    _pipCardButton.Visibility = Wpf.Visibility.Collapsed;

                    ShowWorkingMark(JarvisPhase.Confirming);

                    _recDot.Visibility = Wpf.Visibility.Collapsed;
                    _statusText.Text = "Waiting for you";
                    _statusText.Foreground = WpfHelpers.WhiteBrush;
                    _statusPill.BorderBrush = WorkingBorderAmberBrush;
                    _statusClickArea.Cursor = pending.IsMessage ? WpfInput.Cursors.Hand : WpfInput.Cursors.Arrow;
                    _statusClickArea.ToolTip = pending.IsMessage ? "Click to type an answer" : null;
                    _resumeButton.Visibility = Wpf.Visibility.Collapsed;
                    _stopButton.Visibility = Wpf.Visibility.Visible;
                    _stopButton.ToolTip = $"Cancel action and stop {AssistantName.Current}";
                    _dismissErrorButton.Visibility = Wpf.Visibility.Collapsed;
                }
                else if (guideActive && phase == JarvisPhase.Sleeping && !isRecActive && !isPausedState && !isErrorState)
                {
                    _statusPill.Visibility = Wpf.Visibility.Collapsed;
                    _guidePill.Visibility = Wpf.Visibility.Visible;
                    _guideStepText.Text = $"Step {_guide.StepProgressLabel}";
                    UpdatePipCard(allowShow: question is null);
                }
                else
                {
                    _guidePill.Visibility = Wpf.Visibility.Collapsed;
                    _statusPill.Visibility = Wpf.Visibility.Visible;

                    ShowWorkingMark(phase, isRecActive, isErrorState, isPausedState);

                    _recDot.Visibility = isRecActive ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
                    _statusText.Text = ResolveStatusTitle(phase, isRec, countdown, guideActive, errorLabel, pausedByUser);

                    bool canSteer = !isErrorState && !isPausedState && !isRecActive &&
                                    phase is JarvisPhase.Thinking or JarvisPhase.Acting;
                    _statusClickArea.Cursor = canSteer ? WpfInput.Cursors.Hand : WpfInput.Cursors.Arrow;
                    _statusClickArea.ToolTip = canSteer ? $"Click to steer {AssistantName.Current}" : null;

                    if (isErrorState)
                    {
                        _statusPill.BorderBrush = WorkingBorderErrorBrush;
                        _statusText.Foreground = ErrorTextBrush;
                        _resumeButton.Visibility = Wpf.Visibility.Collapsed;
                        _stopButton.Visibility = Wpf.Visibility.Collapsed;
                        _dismissErrorButton.Visibility = Wpf.Visibility.Visible;
                    }
                    else if (isPausedState)
                    {
                        _statusPill.BorderBrush = WorkingBorderAmberBrush;
                        _statusText.Foreground = WpfHelpers.WhiteBrush;
                        _resumeButton.Visibility = _onResumeFromPause is not null ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
                        _resumeButton.ToolTip = $"Resume {AssistantName.Current} where it left off";
                        _stopButton.Visibility = Wpf.Visibility.Visible;
                        _stopButton.ToolTip = "Cancel paused task";
                        _dismissErrorButton.Visibility = Wpf.Visibility.Collapsed;
                    }
                    else
                    {
                        _statusPill.BorderBrush = _appState.IsNoted ? WorkingBorderNotedBrush : WorkingBorderNormalBrush;
                        _statusText.Foreground = WpfHelpers.WhiteBrush;
                        _resumeButton.Visibility = Wpf.Visibility.Collapsed;
                        _stopButton.Visibility = Wpf.Visibility.Visible;
                        _stopButton.ToolTip = isRecActive ? "Stop screen recording" : $"Stop {AssistantName.Current} immediately";
                        _dismissErrorButton.Visibility = Wpf.Visibility.Collapsed;
                    }

                    RefreshHeardWords();
                    UpdatePipCard(allowShow: !isErrorState && question is null);
                }
                break;
            }
        }

        _updateCard.Figure = _appState.MarkFigure;
        var (dropped, isInUse) = question is null ? _appState.Drop.Shown : ([], false);
        _dropTray.Show(dropped, isInUse);
        _updateCard.Show(_isTypingMode || question is not null || dropped.Count > 0 ? null : _appState.UpdateCard);
        if (_toDos is { } list) SyncToDo(list);
        SyncTip();
        PlaceBar();

        if (!IsVisible && _dodgeDepth == 0)
        {
            Show();
            PlaceBar();
            WpfHelpers.SetStealthExcludeFromCapture(this, _isTypingMode || _appState.StealthOnScreenShare);
            Topmost = true;
        }
        UpdateUndoLine();

        bool isConfirmVisible = IsVisible && _confirmCard.Visibility == Wpf.Visibility.Visible && pending is not null;
        if (isConfirmVisible)
        {
            if (!wasConfirmVisible || !ReferenceEquals(pending, _lastConfirmation))
            {
                _lastConfirmation = pending;
                _confirmShownAtUtc = DateTime.UtcNow;
            }
        }
        else if (question is null)
        {
            _lastConfirmation = null;
        }
    }

    /// <summary>The line under Undo runs out with the time that is left for it.</summary>
    private void UpdateUndoLine()
    {
        bool runs = !_disposed && IsVisible && _undoChipButton.Visibility == Wpf.Visibility.Visible && _appState.UndoAnswer == QuestionAnswer.None;
        _undoLine.Visibility = runs ? Wpf.Visibility.Visible : Wpf.Visibility.Hidden;
        _undoLineSize.ScaleX = _appState.UndoChipLeft;
        if (_undoLineTimer.IsEnabled != runs) _undoLineTimer.IsEnabled = runs;
    }

    /// <summary>
    /// The button is pressed in while a yes is heard. Then it turns green with a tick, or the other one red with a cross, and
    /// the card goes. The task goes on meanwhile.
    /// </summary>
    private void ShowAnswer(QuestionAnswer answer)
    {
        if (answer == _shownAnswer) return;
        _shownAnswer = answer;
        bool leaves = answer.IsLeaving();
        _confirmTick.Show(answer.IsYes(), _appState.KeepsStill);
        _confirmCross.Show(answer.IsNo(), _appState.KeepsStill);
        // Pressed in: a yes was heard and is being checked.
        bool isHeard = answer == QuestionAnswer.Heard;
        double pressed = isHeard && !_appState.KeepsStill ? 0.95 : 1;
        _confirmAllow.Background = WpfHelpers.HexBrush(isHeard ? "#FF2A84F5" : "#FF0A6EED");
        _confirmAllow.RenderTransformOrigin = new Wpf.Point(0.5, 0.5);
        _confirmAllow.RenderTransform = new WpfMedia.ScaleTransform(pressed, pressed);
        _confirmArea.IsHitTestVisible = !answer.IsGiven();
        WpfAnim.DoubleAnimation? To(double value) => leaves
            ? new WpfAnim.DoubleAnimation(1, value, TimeSpan.FromSeconds(AppState.LeaveSeconds)) { EasingFunction = new WpfAnim.QuadraticEase { EasingMode = WpfAnim.EasingMode.EaseIn } }
            : null;
        _confirmArea.BeginAnimation(OpacityProperty, To(0));
        var size = (WpfMedia.ScaleTransform)_confirmArea.RenderTransform;
        double small = _appState.KeepsStill ? 1 : 0.96;
        size.BeginAnimation(WpfMedia.ScaleTransform.ScaleXProperty, To(small));
        size.BeginAnimation(WpfMedia.ScaleTransform.ScaleYProperty, To(small));
    }

    private void FillConfirmCard(PendingConfirmation pending)
    {
        var copy = ConfirmCopy.For(pending);
        // A message is read before it goes, so more of it shows without scrolling.
        _confirmScroll.MaxHeight = copy.IsMessage ? MessageHeight : 104;
        _dontAskAgain.Show(pending);
        _confirmTitle.Text = copy.Title;
        _confirmMessage.Text = copy.Message;
        _confirmMessage.Visibility = copy.Message.Length > 0 ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _confirmDetail.Text = copy.Detail;
        _confirmDetail.FontFamily = copy.DetailIsCode ? WpfHelpers.MonoFont : WpfHelpers.UiFont;
        _confirmDetail.FontSize = copy.DetailIsCode ? 12 : 13;
        _confirmDetailBox.Visibility = copy.Detail.Length > 0 ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _confirmAllow.Content = copy.Allow;
        _confirmVoiceHint.Text = copy.SpokenAnswers();
        SyncMessageEditor(pending, copy.Deny);
        RefreshCardWords();
        string? reply = _appState.CardTalk.Words;
        _cardReply.Width = _confirmCard.Width;
        _cardReply.Visibility = reply is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
        _cardReplyText.Text = reply ?? string.Empty;
        WpfAutomation.AutomationProperties.SetName(_cardReplyText, $"{AssistantName.Current}: {reply}");
    }

    private void UpdatePipCard(bool allowShow)
    {
        var pipBytes = _appState.BackgroundPipThumbnail;
        if (allowShow && _appState.UpdateCard is null && pipBytes is { Length: > 0 })
        {
            if (!ReferenceEquals(pipBytes, _lastPipBytes))
            {
                _lastPipBytes = pipBytes;
                _pipImage.Source = WpfHelpers.DecodeImageFromBytes(pipBytes);
            }
            var title = _appState.BackgroundPipTabTitle;
            _pipTitleText.Text = string.IsNullOrWhiteSpace(title) ? "Background Tab" : title;
            WpfAutomation.AutomationProperties.SetName(_pipCardButton, string.IsNullOrWhiteSpace(title) ? "Background browser tab. Focus it" : $"Background browser tab: {title}. Focus it");
            _activePipTabId = _appState.BackgroundPipTabId;
            _pipCardButton.Visibility = _pipImage.Source is not null ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        }
        else
        {
            _pipCardButton.Visibility = Wpf.Visibility.Collapsed;
        }
    }

    private void UpdateReadyMicVisual()
    {
        bool isMuted = _appState.IsMuted;
        // Without the mascot, which sleeps then, the crossed-out microphone says it.
        bool showsMutedGlyph = isMuted && !_appState.ShowsMascot;
        _readyMark.Visibility = showsMutedGlyph ? Wpf.Visibility.Hidden : Wpf.Visibility.Visible;
        _mutedGlyph.Visibility = showsMutedGlyph ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _mutedGlyph.Opacity = _isMicHovered ? 1.0 : 0.85;
        var (palette, motion) = BensonMark.RestingLook(
            _isOpenMicVisual, _appState.IsWakeListeningEnabled && !_appState.IsListeningPausedForLock, isMuted, _appState.IsSmiling);
        _readyMark.Figure = _appState.MarkFigure;
        _readyMark.Show(palette, motion);
        _readyMark.Opacity = _isOpenMicVisual || _isMicHovered ? 1.0 : 0.92;
        _readyMicButton.ToolTip = StatusPillPolicy.MicrophoneHint(_isOpenMicVisual, isMuted, _appState.IsWakeListeningEnabled, _appState.IsListeningPausedForLock);
        WpfAutomation.AutomationProperties.SetName(_readyMicButton, isMuted ? "Microphone muted" : "Microphone");
    }

    private void UpdateMarkLevels()
    {
        if (_disposed) return;
        _readyMark.SetLevel(_appState.VoiceMeter.Level);
        _workingMark.SetLevel(_appState.VoiceMeter.Level);
        _readyLine?.ShowVoice(_appState.KeepsStill);
        _statusLine?.ShowVoice(_appState.KeepsStill);
        if (_appState.Phase != JarvisPhase.Confirming) return;
        _confirmListens.ShowVoice(_appState.VoiceMeter, _appState.KeepsStill);
    }

    private void ShowWorkingMark(JarvisPhase phase, bool isRecording = false, bool isError = false, bool isPaused = false)
    {
        var (palette, motion) = BensonMark.Look(phase, isRecording, isError, isPaused);
        _workingMark.Figure = _appState.MarkFigure;
        _workingMark.Show(palette, motion);
        _workingMark.Opacity = isPaused ? 0.75 : 1.0;
        bool isMuted = _appState.IsMuted && !isRecording && !isError;
        _workingMuted.Visibility = isMuted ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _workingMark.Visibility = isMuted ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
    }

    private string ResolveStatusTitle(
        JarvisPhase phase,
        bool isRec,
        int? countdown,
        bool guideActive,
        string? errorLabel,
        bool pausedByUser) =>
        StatusPillPolicy.ResolvedStatusTitle(
            phase,
            _appState.LiveStatusText,
            isRec,
            countdown,
            guideActive,
            _guide.StepProgressLabel,
            liveStatusTarget: _appState.LiveStatusTarget,
            errorLabel: errorLabel,
            pausedByUserTakeover: pausedByUser,
            isHoldingForVoice: _appState.IsHoldingForVoice);

    /// <summary>Has a screen reader say it, at once if it is urgent.</summary>
    public void Announce(string words, bool isUrgent)
    {
        if (_disposed || Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed) return;
            WpfAutomation.Peers.UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseNotificationEvent(
                WpfAutomation.AutomationNotificationKind.Other,
                isUrgent ? WpfAutomation.AutomationNotificationProcessing.ImportantAll : WpfAutomation.AutomationNotificationProcessing.All,
                words,
                "Benson");
        }));
    }

    // MARK: - Place & Dragging

    private static List<TopBarScreen> Displays() => [.. WpfHelpers.GetAllScreensInfo().Select(s => s.ForBar)];

    /// <summary>Puts the window where its bar belongs: on the display in use, at the spot the user chose there.</summary>
    private void PlaceBar()
    {
        double width = _isTypingMode ? TypingWindowWidth : PillWindowWidth;
        if (Math.Abs(Width - width) > 0.5)
            Width = width;

        var displays = Displays();
        if (_placer.Place(displays, WpfHelpers.PointerPosition(), new SizeD(ReadyBarWidth, CompactBarHeight)) is not { } place) return;
        OpenCards(place.OpensAbove);
        // Above the bar the window grows upwards, so its height has to be known first.
        if (place.OpensAbove) UpdateLayout();
        double content = _isTypingMode ? TypingBarWidth : ReadyBarWidth;
        if (_confirmCard.Visibility == Wpf.Visibility.Visible) content = Math.Max(content, _confirmCard.Width);
        if (_updateCard.Visibility == Wpf.Visibility.Visible) content = Math.Max(content, _updateCard.Width);
        if (_dropTray.Visibility == Wpf.Visibility.Visible) content = Math.Max(content, _dropTray.ActualWidth);
        WpfHelpers.MoveWindow(this, TopBarGeometry.WindowOrigin(place, new SizeD(width, ActualHeight), content, AboveBar, BelowBar));
        _followTimer.IsEnabled = displays.Count > 1;
    }

    /// <summary>In the lower half of a display the cards are above the bar.</summary>
    private void OpenCards(bool above)
    {
        if (_opensAbove == above) return;
        _opensAbove = above;
        _rootStack.Margin = new Wpf.Thickness(18, above ? 18 : AboveBar, 18, BelowBar);
        // Right at the bar, before the cards.
        if (_toDo is { } toDo)
        {
            _rootStack.Children.Remove(toDo);
            _rootStack.Children.Insert(above ? 0 : _rootStack.Children.Count, toDo);
        }
        _rootStack.Children.Remove(_tip);
        _rootStack.Children.Insert(above ? 0 : _rootStack.Children.Count, _tip);
        foreach (var card in new Wpf.FrameworkElement[] { _confirmArea, _pipCardButton, _updateCard, _dropTray })
        {
            _rootStack.Children.Remove(card);
            _rootStack.Children.Insert(above ? 0 : _rootStack.Children.Count, card);
            card.Margin = above ? new Wpf.Thickness(0, 0, 0, 6) : new Wpf.Thickness(0, 6, 0, 0);
        }
        if (_toDos is { } list) SyncToDo(list);
        SyncTip();
    }

    private void FollowUser()
    {
        var front = WpfHelpers.GetForegroundWindow();
        if (_disposed || !IsVisible || front == _frontWindow) return;
        _frontWindow = front;
        if (_placer.IsDragging || ResolveCurrentMode() is not (UnifiedBarDisplayMode.Ready or UnifiedBarDisplayMode.ReadyOpenMic)) return;
        _placer.Release();
        PlaceBar();
    }

    private void AddDragging()
    {
        PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (!_isTypingMode && !_confirmArea.IsMouseOver && !_pipCardButton.IsMouseOver && !_updateCard.IsMouseOver && !_dropTray.IsMouseOver) _placer.Press(WpfHelpers.PointerPosition());
        };
        PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != WpfInput.MouseButtonState.Pressed)
            {
                if (_placer.Drop()) ReleaseMouseCapture();
                return;
            }
            if (!_placer.Move(WpfHelpers.PointerPosition(), Displays())) return;
            // Takes the press away from the button under the pointer: a drag is never a click.
            if (!IsMouseCaptured) CaptureMouse();
            e.Handled = true;
            PlaceBar();
        };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!_placer.Drop()) return;
            ReleaseMouseCapture();
            e.Handled = true;
        };

        var toTopCenter = new WpfControls.MenuItem { Header = "Move to Top Center" };
        toTopCenter.Click += (_, _) => _appState.ResetTopBarPosition();
        var menu = new WpfControls.ContextMenu();
        menu.Items.Add(toTopCenter);
        menu.Opened += (_, _) => toTopCenter.IsEnabled = !_appState.IsTopBarAtTopCenter;
        // This window is never the active one, so a click elsewhere does not close the menu.
        menu.MouseLeave += (_, _) => menu.IsOpen = false;
        foreach (var bar in new Wpf.FrameworkElement[] { _readyBar, _statusPill, _guidePill, _showingPill, _undoChipButton })
            bar.ContextMenu = menu;
    }

    // MARK: - Inline Typing & History Handlers

    private void UpdateInputAffordances()
    {
        bool empty = string.IsNullOrWhiteSpace(_inputBox.Text);
        _inputPlaceholder.Visibility = _inputBox.Text.Length == 0 ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _sendButton.IsEnabled = !empty;
        _sendButton.Background = empty ? SendDisabledBrush : WpfHelpers.WhiteBrush;
    }

    private void OnInputPreviewKeyDown(object sender, WpfInput.KeyEventArgs e)
    {
        switch (e.Key)
        {
            case WpfInput.Key.Enter:
                e.Handled = true;
                SubmitCurrentInput();
                break;
            case WpfInput.Key.Escape:
                e.Handled = true;
                ExitTypingMode(restoreFocus: true);
                break;
            case WpfInput.Key.Up:
                e.Handled = true;
                NavigateHistoryUp();
                break;
            case WpfInput.Key.Down:
                e.Handled = true;
                NavigateHistoryDown();
                break;
        }
    }

    private void NavigateHistoryUp()
    {
        if (_history.Count == 0) return;
        if (_historyIndex is { } idx)
        {
            int next = Math.Max(0, idx - 1);
            _historyIndex = next;
            SetInputWithCaret(_history[next]);
        }
        else
        {
            _draftBeforeHistory = _inputBox.Text;
            int last = _history.Count - 1;
            _historyIndex = last;
            SetInputWithCaret(_history[last]);
        }
    }

    private void NavigateHistoryDown()
    {
        if (_historyIndex is not { } idx) return;
        if (idx + 1 < _history.Count)
        {
            int next = idx + 1;
            _historyIndex = next;
            SetInputWithCaret(_history[next]);
        }
        else
        {
            _historyIndex = null;
            SetInputWithCaret(_draftBeforeHistory);
        }
    }

    private void SetInputWithCaret(string text)
    {
        _inputBox.Text = text;
        _inputBox.CaretIndex = text.Length;
    }

    private void SubmitCurrentInput()
    {
        var cmd = (_inputBox.Text ?? string.Empty).Trim();
        var prev = _previousHwnd;
        // A card can be open without a task, and then it is what the words are for.
        bool steering = _hasRunningTask() || _appState.PendingConfirmation is not null;
        ExitTypingMode(restoreFocus: false);

        if (cmd.Length == 0)
        {
            if (prev != IntPtr.Zero) WpfHelpers.SetForegroundWindow(prev);
            return;
        }

        RecordCommandHistory(cmd);
        if (prev != IntPtr.Zero) WpfHelpers.SetForegroundWindow(prev);

        if (steering && _appState.PendingConfirmation is null)
        {
            _onSteerCommand?.Invoke(cmd);
        }
        else
        {
            var timer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Normal, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(90)
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (_disposed) return;
                // An answer to a question: the app must have the keyboard back before the message goes.
                if (steering) _onSteerCommand?.Invoke(cmd);
                else _onSubmitCommand?.Invoke(cmd);
            };
            timer.Start();
        }
    }

    private void SwitchTypingToVoice()
    {
        var prev = _previousHwnd;
        ExitTypingMode(restoreFocus: false);
        if (prev != IntPtr.Zero) WpfHelpers.SetForegroundWindow(prev);
        _onVoiceTap?.Invoke();
    }

    // MARK: - Subtree Builders

    private static WpfControls.Canvas BuildMicGlyph(WpfMedia.Brush brush, bool isMuted = false)
    {
        var canvas = new WpfControls.Canvas
        {
            Width = 12,
            Height = 12,
            HorizontalAlignment = Wpf.HorizontalAlignment.Center,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            IsHitTestVisible = false
        };

        canvas.Children.Add(new WpfShapes.Path
        {
            Data = MicCapsuleGeometry,
            Fill = brush
        });
        canvas.Children.Add(new WpfShapes.Path
        {
            Data = MicCradleGeometry,
            Stroke = brush,
            StrokeThickness = 1.2,
            StrokeStartLineCap = WpfMedia.PenLineCap.Round,
            StrokeEndLineCap = WpfMedia.PenLineCap.Round
        });
        if (isMuted)
            canvas.Children.Add(new WpfShapes.Path
            {
                Data = MutedGeometry,
                Stroke = brush,
                StrokeThickness = 1.4,
                StrokeStartLineCap = WpfMedia.PenLineCap.Round,
                StrokeEndLineCap = WpfMedia.PenLineCap.Round
            });
        return canvas;
    }

    private (
        WpfControls.Border Bar,
        WpfControls.Border MicBtn,
        WpfControls.TextBlock PromptText,
        WpfControls.Border HotkeyHintBorder,
        WpfControls.TextBlock HotkeyHintText,
        WpfControls.Button StopWatchingButton) BuildReadyBar()
    {
        var grid = new WpfControls.Grid
        {
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        // Left: Benson's mark, which is also the microphone button (non-focus-stealing)
        var micBtn = new WpfControls.Border
        {
            Background = WpfHelpers.TransparentBrush,
            Cursor = WpfInput.Cursors.Hand,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Margin = new Wpf.Thickness(0, 0, 9, 0),
            Child = new WpfControls.Grid { Children = { _readyMark, _mutedGlyph } }
        };
        micBtn.MouseEnter += (_, _) =>
        {
            _isMicHovered = true;
            UpdateReadyMicVisual();
        };
        micBtn.MouseLeave += (_, _) =>
        {
            _isMicHovered = false;
            UpdateReadyMicVisual();
        };
        micBtn.MouseLeftButtonDown += (_, e) => e.Handled = true;
        micBtn.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (_disposed) return;
            if (_isOpenMicVisual)
                _onEndOpenSession?.Invoke();
            else
                _onVoiceTap?.Invoke();
        };
        WpfControls.Grid.SetColumn(micBtn, 0);

        // Middle + Right: Clickable "Ask Benson…" prompt + compact keycap hint capsule
        var promptGrid = new WpfControls.Grid
        {
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        promptGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        promptGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        var promptText = new WpfControls.TextBlock
        {
            FontFamily = WpfHelpers.UiFont,
            FontSize = 12.5,
            FontWeight = Wpf.FontWeights.Medium,
            Foreground = ReadyPromptIdleBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            TextTrimming = Wpf.TextTrimming.CharacterEllipsis
        };
        _readyLine = new HearingLine(promptText, _appState.LiveCaption, _appState.VoiceMeter);
        WpfControls.Grid.SetColumn(_readyLine, 0);

        var hkText = new WpfControls.TextBlock
        {
            Text = _appState.TalkKeys?.Name ?? string.Empty,
            FontFamily = WpfHelpers.UiFont,
            FontSize = 10,
            FontWeight = Wpf.FontWeights.Medium,
            Foreground = WpfHelpers.HexBrush("#6BFFFFFF"),
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        var hkBorder = WpfHelpers.MakeRoundedBorder(
            child: hkText,
            cornerRadius: 8,
            background: WpfHelpers.HexBrush("#14FFFFFF"),
            padding: new Wpf.Thickness(6, 2, 6, 2));
        hkBorder.VerticalAlignment = Wpf.VerticalAlignment.Center;
        hkBorder.Margin = new Wpf.Thickness(8, 0, 0, 0);
        WpfControls.Grid.SetColumn(hkBorder, 1);

        promptGrid.Children.Add(_readyLine);
        promptGrid.Children.Add(hkBorder);

        var promptHit = new WpfControls.Border
        {
            Background = WpfHelpers.TransparentBrush,
            Cursor = WpfInput.Cursors.Hand,
            VerticalAlignment = Wpf.VerticalAlignment.Stretch,
            Child = promptGrid
        };
        promptHit.MouseEnter += (_, _) => promptText.Foreground = ReadyPromptHoverBrush;
        promptHit.MouseLeave += (_, _) => promptText.Foreground = ReadyPromptIdleBrush;
        promptHit.MouseLeftButtonDown += (_, e) => e.Handled = true;
        promptHit.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (!_disposed) EnterTypingMode();
        };
        WpfControls.Grid.SetColumn(promptHit, 1);

        grid.Children.Add(micBtn);
        grid.Children.Add(promptHit);

        // Right, while something is being watched: a small x in a larger target
        var stopWatching = WpfHelpers.MakeModernButton(
            content: WpfHelpers.MakeRoundedBorder(
                child: new WpfControls.TextBlock
                {
                    Text = "\u00D7",
                    FontSize = 13,
                    FontWeight = Wpf.FontWeights.Bold,
                    Foreground = WpfHelpers.HexBrush("#DBFFFFFF"),
                    HorizontalAlignment = Wpf.HorizontalAlignment.Center,
                    VerticalAlignment = Wpf.VerticalAlignment.Center,
                    Margin = new Wpf.Thickness(0, -2, 0, 0)
                },
                cornerRadius: 10,
                background: WpfHelpers.HexBrush("#29FFFFFF")),
            onClick: () => _onStopWatching?.Invoke(),
            cornerRadius: 14,
            padding: new Wpf.Thickness(0),
            background: WpfHelpers.TransparentBrush,
            hoverBackground: WpfHelpers.HexBrush("#1CFFFFFF"),
            pressedBackground: WpfHelpers.HexBrush("#2BFFFFFF"),
            borderBrush: WpfHelpers.TransparentBrush,
            borderThickness: 0,
            toolTip: "Stop watching",
            focusable: false);
        ((Wpf.FrameworkElement)stopWatching.Content).Width = ((Wpf.FrameworkElement)stopWatching.Content).Height = 20;
        stopWatching.Width = stopWatching.Height = 28;
        stopWatching.Margin = new Wpf.Thickness(4, 0, -4, 0);
        stopWatching.Visibility = Wpf.Visibility.Collapsed;
        WpfAutomation.AutomationProperties.SetName(stopWatching, "Stop watching");
        WpfControls.Grid.SetColumn(stopWatching, 2);
        grid.Children.Add(stopWatching);

        var bar = WpfHelpers.MakeRoundedBorder(
            child: grid,
            cornerRadius: 18,
            background: WpfHelpers.BlackBrush,
            borderBrush: ReadyBorderDormantBrush,
            borderThickness: 0.9,
            padding: new Wpf.Thickness(MarkInset, 0, 8, 0),
            effect: WpfHelpers.MakeShadow(blurRadius: 14, shadowDepth: 4, opacity: 0.34));
        bar.Width = ReadyBarWidth;
        bar.Height = CompactBarHeight;
        bar.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        bar.Visibility = Wpf.Visibility.Collapsed;

        return (bar, micBtn, promptText, hkBorder, hkText, stopWatching);
    }

    private (
        WpfControls.Border Bar,
        WpfShapes.Path NormalIcon,
        WpfShapes.Path SteerIcon,
        WpfControls.TextBox InputBox,
        WpfControls.TextBlock Placeholder,
        WpfControls.Button SendButton) BuildTypingBar()
    {
        var row = new WpfControls.Grid
        {
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        // Normal waveform icon (blue)
        var waveGeom = new WpfMedia.GeometryGroup();
        double[] xs = [1.5, 4.5, 7.5, 10.5, 13.5];
        double[] hs = [4.0, 9.0, 13.0, 8.0, 4.5];
        for (int i = 0; i < xs.Length; i++)
        {
            waveGeom.Children.Add(new WpfMedia.RectangleGeometry(new Wpf.Rect(xs[i] - 0.85, (15.0 - hs[i]) * 0.5, 1.7, hs[i]), 0.85, 0.85));
        }
        WpfHelpers.Freeze(waveGeom);
        var normalIcon = new WpfShapes.Path
        {
            Data = waveGeom,
            Width = 15,
            Height = 15,
            Fill = WpfHelpers.HexBrush("#FF59C7FF"),
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };

        // Steering turn-right icon (green)
        var steerFig = new WpfMedia.PathFigure { StartPoint = new Wpf.Point(3, 12), IsClosed = false };
        steerFig.Segments.Add(new WpfMedia.LineSegment(new Wpf.Point(3, 6.5), true));
        steerFig.Segments.Add(new WpfMedia.LineSegment(new Wpf.Point(12.5, 6.5), true));
        var steerHead = new WpfMedia.PathFigure { StartPoint = new Wpf.Point(9, 3), IsClosed = false };
        steerHead.Segments.Add(new WpfMedia.LineSegment(new Wpf.Point(12.5, 6.5), true));
        steerHead.Segments.Add(new WpfMedia.LineSegment(new Wpf.Point(9, 10), true));
        var steerIcon = new WpfShapes.Path
        {
            Data = WpfHelpers.Freeze(new WpfMedia.PathGeometry([steerFig, steerHead])),
            Width = 15,
            Height = 15,
            Stroke = WpfHelpers.HexBrush("#FF5CE08A"),
            StrokeThickness = 2.0,
            StrokeStartLineCap = WpfMedia.PenLineCap.Round,
            StrokeEndLineCap = WpfMedia.PenLineCap.Round,
            StrokeLineJoin = WpfMedia.PenLineJoin.Round,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Visibility = Wpf.Visibility.Collapsed
        };

        var iconHost = new WpfControls.Grid
        {
            Width = 16,
            Height = 16,
            Margin = new Wpf.Thickness(0, 0, 10, 0),
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        iconHost.Children.Add(normalIcon);
        iconHost.Children.Add(steerIcon);
        WpfControls.Grid.SetColumn(iconHost, 0);

        // Input box + placeholder
        var inputGrid = new WpfControls.Grid
        {
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Margin = new Wpf.Thickness(0, 0, 8, 0)
        };
        var inputBox = new WpfControls.TextBox
        {
            FontFamily = WpfHelpers.UiFont,
            FontSize = 14,
            FontWeight = Wpf.FontWeights.Medium,
            Foreground = WpfHelpers.WhiteBrush,
            CaretBrush = WpfHelpers.WhiteBrush,
            SelectionBrush = WpfHelpers.AccentBlueBrush,
            Background = WpfHelpers.TransparentBrush,
            BorderThickness = new Wpf.Thickness(0),
            VerticalContentAlignment = Wpf.VerticalAlignment.Center,
            Padding = new Wpf.Thickness(0)
        };
        var placeholder = new WpfControls.TextBlock
        {
            Text = ThingsToTry.Placeholder(0, AssistantName.Current),
            FontFamily = WpfHelpers.UiFont,
            FontSize = 14,
            FontWeight = Wpf.FontWeights.Medium,
            Foreground = WpfHelpers.HexBrush("#6EFFFFFF"),
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Margin = new Wpf.Thickness(2, 0, 0, 0),
            TextTrimming = Wpf.TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false
        };
        inputBox.TextChanged += (_, _) => UpdateInputAffordances();
        inputBox.PreviewKeyDown += OnInputPreviewKeyDown;
        inputGrid.Children.Add(inputBox);
        inputGrid.Children.Add(placeholder);
        WpfControls.Grid.SetColumn(inputGrid, 1);

        // Voice handoff mic button
        var micBtn = WpfHelpers.MakeModernButton(
            content: BuildMicGlyph(WpfHelpers.HexBrush("#B0FFFFFF")),
            onClick: SwitchTypingToVoice,
            cornerRadius: 13,
            padding: new Wpf.Thickness(0),
            background: WpfHelpers.HexBrush("#16FFFFFF"),
            hoverBackground: WpfHelpers.HexBrush("#2BFFFFFF"),
            borderBrush: WpfHelpers.TransparentBrush,
            borderThickness: 0,
            toolTip: "Switch to voice listening",
            focusable: false);
        micBtn.Width = 26;
        micBtn.Height = 26;
        micBtn.Margin = new Wpf.Thickness(0, 0, 7, 0);
        WpfControls.Grid.SetColumn(micBtn, 2);

        // Circular send button [↑]
        var sendBtn = WpfHelpers.MakeModernButton(
            content: "\u2191",
            onClick: SubmitCurrentInput,
            cornerRadius: 13,
            padding: new Wpf.Thickness(0, 0, 0, 1),
            background: SendDisabledBrush,
            hoverBackground: WpfHelpers.WhiteBrush,
            pressedBackground: WpfHelpers.HexBrush("#D8FFFFFF"),
            foreground: WpfHelpers.BlackBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            borderThickness: 0,
            fontSize: 13,
            fontWeight: Wpf.FontWeights.Bold,
            toolTip: "Send command (Enter)",
            focusable: false);
        sendBtn.Width = 26;
        sendBtn.Height = 26;
        sendBtn.IsEnabled = false;
        WpfControls.Grid.SetColumn(sendBtn, 3);

        row.Children.Add(iconHost);
        row.Children.Add(inputGrid);
        row.Children.Add(micBtn);
        row.Children.Add(sendBtn);

        var bar = WpfHelpers.MakeRoundedBorder(
            child: row,
            cornerRadius: 20,
            background: WpfHelpers.BlackBrush,
            borderBrush: WpfHelpers.HexBrush("#22FFFFFF"),
            borderThickness: 0.9,
            padding: new Wpf.Thickness(14, 0, 10, 0),
            effect: WpfHelpers.MakeShadow(blurRadius: 18, shadowDepth: 6, opacity: 0.40));
        bar.Width = TypingBarWidth;
        bar.Height = TypingBarHeight;
        bar.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        bar.Visibility = Wpf.Visibility.Collapsed;

        return (bar, normalIcon, steerIcon, inputBox, placeholder, sendBtn);
    }

    private (
        WpfControls.Border Pill,
        WpfControls.Border ClickArea,
        WpfShapes.Ellipse RecDot,
        WpfControls.TextBlock Label,
        WpfControls.Button ResumeBtn,
        WpfControls.Button StopBtn,
        WpfControls.Button DismissBtn) BuildStatusPill()
    {
        // Mark, words, and the buttons at the far end. The words get what is left, and are cut off there.
        var row = new WpfControls.Grid { VerticalAlignment = Wpf.VerticalAlignment.Center };
        for (int i = 0; i < 5; i++)
            row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = i == 1 ? new Wpf.GridLength(1, Wpf.GridUnitType.Star) : Wpf.GridLength.Auto });

        var clickRow = new WpfControls.Grid { VerticalAlignment = Wpf.VerticalAlignment.Center };
        clickRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        clickRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });

        var recDot = new WpfShapes.Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = WpfHelpers.BrushOf(WpfHelpers.RgbF(1.0, 0.30, 0.30)),
            Margin = new Wpf.Thickness(0, 0, 7, 0),
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Visibility = Wpf.Visibility.Collapsed
        };

        var label = new WpfControls.TextBlock
        {
            Text = "Listening",
            FontFamily = WpfHelpers.UiFont,
            FontSize = 12.5,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.WhiteBrush,
            TextTrimming = Wpf.TextTrimming.CharacterEllipsis,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        _statusLine = new HearingLine(label, _appState.LiveCaption, _appState.VoiceMeter);
        WpfControls.Grid.SetColumn(_statusLine, 1);

        clickRow.Children.Add(recDot);
        clickRow.Children.Add(_statusLine);

        var statusClickArea = new WpfControls.Border
        {
            Background = WpfHelpers.TransparentBrush,
            Padding = new Wpf.Thickness(0, 4, 10, 4),
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Child = clickRow
        };
        statusClickArea.MouseLeftButtonDown += (_, e) => e.Handled = true;
        statusClickArea.MouseLeftButtonUp += (_, e) =>
        {
            if (_disposed) return;
            bool isRecNow = _appState.IsScreenRecording || (_appState.ScreenRecordingCountdown ?? 0) > 0;
            bool isPausedNow = _appState.Phase == JarvisPhase.Paused || _appState.PausedByUserTakeover;
            bool isErrNow = _appState.Phase == JarvisPhase.Error || !string.IsNullOrWhiteSpace(_appState.ErrorPillLabel);
            bool canType = _appState.PendingConfirmation is { } asked
                ? asked.IsMessage
                : _appState.Phase is JarvisPhase.Thinking or JarvisPhase.Acting;
            if (!isRecNow && !isPausedNow && !isErrNow && canType)
            {
                e.Handled = true;
                EnterTypingMode();
            }
        };

        var resumeBtn = WpfHelpers.MakeModernButton(
            content: "Resume",
            onClick: () => _onResumeFromPause?.Invoke(),
            cornerRadius: 10,
            padding: new Wpf.Thickness(9, 2.5, 9, 2.5),
            background: WpfHelpers.WhiteBrush,
            hoverBackground: WpfHelpers.HexBrush("#E8FFFFFF"),
            pressedBackground: WpfHelpers.HexBrush("#D0FFFFFF"),
            foreground: WpfHelpers.BlackBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            borderThickness: 0,
            fontSize: 11,
            fontWeight: Wpf.FontWeights.SemiBold,
            focusable: false);
        resumeBtn.Margin = new Wpf.Thickness(0, 0, 6, 0);
        resumeBtn.Visibility = Wpf.Visibility.Collapsed;

        var stopSquare = new WpfControls.Border
        {
            Width = 7,
            Height = 7,
            CornerRadius = new Wpf.CornerRadius(2),
            Background = WpfHelpers.HexBrush("#FF14171F"),
            HorizontalAlignment = Wpf.HorizontalAlignment.Center,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };

        var stopBtn = WpfHelpers.MakeModernButton(
            content: stopSquare,
            onClick: () =>
            {
                bool rec = _appState.IsScreenRecording || (_appState.ScreenRecordingCountdown ?? 0) > 0;
                if (rec && !_hasRunningTask())
                    _onStopRecording();
                else
                    _onEmergencyStop();
            },
            cornerRadius: 9.5,
            padding: new Wpf.Thickness(0),
            background: WpfHelpers.HexBrush("#F0FFFFFF"),
            hoverBackground: WpfHelpers.WhiteBrush,
            pressedBackground: WpfHelpers.HexBrush("#D8FFFFFF"),
            borderBrush: WpfHelpers.TransparentBrush,
            borderThickness: 0,
            focusable: false);
        stopBtn.Width = 19;
        stopBtn.Height = 19;

        var dismissBtn = WpfHelpers.MakeModernButton(
            content: "\u00D7",
            onClick: () => _appState.DismissErrorPill(),
            cornerRadius: 9.5,
            padding: new Wpf.Thickness(0, 0, 0, 1),
            background: WpfHelpers.HexBrush("#28FFFFFF"),
            hoverBackground: WpfHelpers.HexBrush("#42FFFFFF"),
            pressedBackground: WpfHelpers.HexBrush("#58FFFFFF"),
            foreground: WpfHelpers.WhiteBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            borderThickness: 0,
            fontSize: 12.5,
            fontWeight: Wpf.FontWeights.Bold,
            toolTip: "Dismiss error",
            focusable: false);
        dismissBtn.Width = 19;
        dismissBtn.Height = 19;
        dismissBtn.Visibility = Wpf.Visibility.Collapsed;

        _workingMark.Margin = new Wpf.Thickness(0, 0, 9, 0);
        _workingMuted = new WpfControls.Border
        {
            Background = WpfHelpers.TransparentBrush,
            Cursor = WpfInput.Cursors.Hand,
            Width = MarkSize,
            Height = MarkSize,
            Margin = _workingMark.Margin,
            Child = BuildMicGlyph(WpfHelpers.WhiteBrush, isMuted: true),
            ToolTip = StatusPillPolicy.MicrophoneHint(isOpenMic: false, isMuted: true, isListeningEnabled: true, isPausedForLock: false),
            Visibility = Wpf.Visibility.Collapsed
        };
        WpfAutomation.AutomationProperties.SetName(_workingMuted, "Microphone muted");
        _workingMuted.MouseLeftButtonDown += (_, e) => e.Handled = true;
        _workingMuted.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (!_disposed) _onVoiceTap?.Invoke();
        };
        row.Children.Add(_workingMuted);
        Wpf.UIElement[] parts = [_workingMark, statusClickArea, resumeBtn, stopBtn, dismissBtn];
        for (int i = 0; i < parts.Length; i++)
        {
            WpfControls.Grid.SetColumn(parts[i], i);
            row.Children.Add(parts[i]);
        }

        var pill = WpfHelpers.MakeRoundedBorder(
            child: row,
            cornerRadius: 18,
            background: WpfHelpers.BlackBrush,
            borderBrush: WorkingBorderNormalBrush,
            borderThickness: 0.9,
            padding: new Wpf.Thickness(MarkInset, 0, 8, 0),
            effect: WpfHelpers.MakeShadow(blurRadius: 14, shadowDepth: 4, opacity: 0.34));
        pill.Height = CompactBarHeight;
        pill.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        pill.Width = ReadyBarWidth;
        pill.Visibility = Wpf.Visibility.Collapsed;
        return (pill, statusClickArea, recDot, label, resumeBtn, stopBtn, dismissBtn);
    }

    private (WpfControls.Border, WpfControls.TextBlock) BuildGuidePill()
    {
        var row = new WpfControls.StackPanel
        {
            Orientation = WpfControls.Orientation.Horizontal,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };

        var stepText = new WpfControls.TextBlock
        {
            Text = "Step 1/1",
            FontFamily = WpfHelpers.UiFont,
            FontSize = 12.5,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.HexBrush("#FF63B3FF"),
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Margin = new Wpf.Thickness(0, 0, 8, 0)
        };

        var nextBtn = WpfHelpers.MakeModernButton(
            content: "Next",
            onClick: () => _guide.AdvanceStep(),
            cornerRadius: 11,
            padding: new Wpf.Thickness(10, 3, 10, 3),
            background: WpfHelpers.WhiteBrush,
            hoverBackground: WpfHelpers.HexBrush("#E8FFFFFF"),
            pressedBackground: WpfHelpers.HexBrush("#D0FFFFFF"),
            foreground: WpfHelpers.BlackBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            fontSize: 11.5,
            focusable: false);
        nextBtn.Margin = new Wpf.Thickness(0, 0, 6, 0);

        var doneBtn = WpfHelpers.MakeModernButton(
            content: "Done",
            onClick: () => _guide.Stop(completed: false),
            cornerRadius: 11,
            padding: new Wpf.Thickness(10, 3, 10, 3),
            background: WpfHelpers.HexBrush("#24FFFFFF"),
            hoverBackground: WpfHelpers.HexBrush("#38FFFFFF"),
            foreground: WpfHelpers.HexBrush("#DCFFFFFF"),
            borderBrush: WpfHelpers.TransparentBrush,
            fontSize: 11.5,
            focusable: false);

        row.Children.Add(stepText);
        row.Children.Add(nextBtn);
        row.Children.Add(doneBtn);

        return (SmallPill(row), stepText);
    }

    private WpfControls.Border SmallPill(Wpf.UIElement row)
    {
        var pill = WpfHelpers.MakeRoundedBorder(
            child: row,
            cornerRadius: 18,
            background: WpfHelpers.BlackBrush,
            borderBrush: WorkingBorderNormalBrush,
            borderThickness: 0.9,
            padding: new Wpf.Thickness(12, 0, 8, 0),
            effect: WpfHelpers.MakeShadow(blurRadius: 14, shadowDepth: 4, opacity: 0.34));
        pill.Height = CompactBarHeight;
        pill.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        pill.Visibility = Wpf.Visibility.Collapsed;
        return pill;
    }

    private (WpfControls.Button, WpfControls.StackPanel, WpfControls.TextBlock, WpfControls.TextBlock) BuildUndoChip()
    {
        var row = new WpfControls.StackPanel
        {
            Orientation = WpfControls.Orientation.Horizontal,
            HorizontalAlignment = Wpf.HorizontalAlignment.Center,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        row.Children.Add(new WpfControls.TextBlock
        {
            Text = "\u21A9 Undo",
            FontFamily = WpfHelpers.UiFont,
            FontSize = 12.5,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.WhiteBrush
        });
        var dot = new WpfControls.TextBlock
        {
            Text = "\u00B7",
            FontFamily = WpfHelpers.UiFont,
            FontSize = 12.5,
            Foreground = WpfHelpers.HexBrush("#73FFFFFF"),
            Margin = new Wpf.Thickness(6, 0, 6, 0)
        };
        var summary = new WpfControls.TextBlock
        {
            FontFamily = WpfHelpers.UiFont,
            FontSize = 11.5,
            FontWeight = Wpf.FontWeights.Medium,
            Foreground = WpfHelpers.HexBrush("#B8FFFFFF"),
            TextTrimming = Wpf.TextTrimming.CharacterEllipsis,
            MaxWidth = 170
        };
        row.Children.Add(dot);
        row.Children.Add(summary);
        // As wide as the straight part of the bar's lower edge, where the line is.
        var content = new WpfControls.Grid { Width = ReadyBarWidth - CompactBarHeight, Height = CompactBarHeight - 1.8 };
        content.Children.Add(row);
        content.Children.Add(_undoTick);
        content.Children.Add(_undoLine);

        var btn = WpfHelpers.MakeModernButton(
            content: content,
            onClick: () => _onUndoLastTask(),
            cornerRadius: 18,
            padding: new Wpf.Thickness(13, 0, 13, 0),
            background: WpfHelpers.BlackBrush,
            hoverBackground: WpfHelpers.HexBrush("#FF1A1D24"),
            pressedBackground: WpfHelpers.HexBrush("#FF262A34"),
            borderBrush: WorkingBorderNormalBrush,
            borderThickness: 0.9,
            focusable: false);
        btn.Height = CompactBarHeight;
        btn.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        btn.Width = ReadyBarWidth;
        btn.Effect = WpfHelpers.MakeShadow(blurRadius: 12, shadowDepth: 4, opacity: 0.34);
        btn.Visibility = Wpf.Visibility.Collapsed;
        btn.MouseEnter += (_, _) => _appState.SetUndoHoverPaused(true);
        btn.MouseLeave += (_, _) => _appState.SetUndoHoverPaused(false);
        return (btn, row, dot, summary);
    }

    private (WpfControls.Button, WpfControls.TextBlock, WpfControls.Image) BuildPipCard()
    {
        var inner = new WpfControls.StackPanel
        {
            Orientation = WpfControls.Orientation.Vertical,
            Width = 192
        };

        var headerGrid = new WpfControls.Grid
        {
            Background = WpfHelpers.BlackBrush
        };
        headerGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        var dot = new WpfShapes.Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = WpfHelpers.HexBrush("#FF5CE08A"),
            Margin = new Wpf.Thickness(8, 0, 5, 0),
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        var title = new WpfControls.TextBlock
        {
            Text = "Background Tab",
            FontFamily = WpfHelpers.UiFont,
            FontSize = 10.5,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.HexBrush("#E0FFFFFF"),
            TextTrimming = Wpf.TextTrimming.CharacterEllipsis,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Margin = new Wpf.Thickness(0, 4, 4, 4)
        };
        var arrow = new WpfControls.TextBlock
        {
            Text = "\u2197",
            FontFamily = WpfHelpers.UiFont,
            FontSize = 10,
            FontWeight = Wpf.FontWeights.Bold,
            Foreground = WpfHelpers.HexBrush("#99FFFFFF"),
            Margin = new Wpf.Thickness(0, 0, 8, 0),
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        WpfControls.Grid.SetColumn(dot, 0);
        WpfControls.Grid.SetColumn(title, 1);
        WpfControls.Grid.SetColumn(arrow, 2);
        headerGrid.Children.Add(dot);
        headerGrid.Children.Add(title);
        headerGrid.Children.Add(arrow);

        var img = new WpfControls.Image
        {
            Width = 192,
            Height = 100,
            Stretch = WpfMedia.Stretch.UniformToFill
        };
        WpfMedia.RenderOptions.SetBitmapScalingMode(img, WpfMedia.BitmapScalingMode.HighQuality);

        inner.Children.Add(headerGrid);
        inner.Children.Add(img);

        var clipBorder = new WpfControls.Border
        {
            Width = 192,
            CornerRadius = new Wpf.CornerRadius(12),
            Background = WpfHelpers.BlackBrush,
            ClipToBounds = true,
            Child = inner
        };
        clipBorder.Clip = WpfHelpers.Freeze(new WpfMedia.RectangleGeometry(new Wpf.Rect(0, 0, 192, 122), 12, 12));

        var btn = WpfHelpers.MakeModernButton(
            content: clipBorder,
            onClick: () => _onFocusPipTab(_activePipTabId),
            cornerRadius: 12,
            padding: new Wpf.Thickness(0),
            background: WpfHelpers.BlackBrush,
            hoverBackground: WpfHelpers.HexBrush("#FF181A20"),
            borderBrush: WpfHelpers.HexBrush("#29FFFFFF"),
            borderThickness: 0.9,
            toolTip: "Click to focus background browser tab",
            focusable: false);
        btn.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        btn.Margin = new Wpf.Thickness(0, 6, 0, 0);
        btn.Effect = WpfHelpers.MakeShadow(blurRadius: 14, shadowDepth: 6, opacity: 0.36);
        btn.Visibility = Wpf.Visibility.Collapsed;
        return (btn, title, img);
    }

    /// <summary>One plain question and two big buttons, the same card as on the Mac.</summary>
    private (WpfControls.Border Card, WpfControls.TextBlock Title, WpfControls.TextBlock Message, WpfControls.Border DetailBox,
        WpfControls.TextBlock Detail, WpfControls.Grid Buttons, WpfControls.Button Deny, WpfControls.Button Allow, WpfControls.TextBlock VoiceHint) BuildConfirmCard()
    {
        var title = new WpfControls.TextBlock
        {
            FontFamily = WpfHelpers.UiFont,
            FontSize = 17,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.WhiteBrush,
            TextWrapping = Wpf.TextWrapping.Wrap
        };
        var message = new WpfControls.TextBlock
        {
            FontFamily = WpfHelpers.UiFont,
            FontSize = 13,
            Foreground = WpfHelpers.HexBrush("#ADFFFFFF"),
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 5, 0, 0)
        };

        // Long commands scroll, so nothing in them is ever cut off unseen.
        var detail = new WpfControls.TextBlock
        {
            Foreground = WpfHelpers.HexBrush("#EBFFFFFF"),
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(13, 11, 13, 11)
        };
        var detailBox = new WpfControls.Border
        {
            CornerRadius = new Wpf.CornerRadius(13),
            Background = WpfHelpers.HexBrush("#17FFFFFF"),
            Margin = new Wpf.Thickness(0, 14, 0, 0),
            Child = _confirmScroll = new WpfControls.ScrollViewer
            {
                MaxHeight = 104,
                VerticalScrollBarVisibility = WpfControls.ScrollBarVisibility.Auto,
                Focusable = false,
                Content = detail
            }
        };

        var deny = MakeConfirmButton("Deny", "#24FFFFFF", "#38FFFFFF", DenyOrLeave);
        var allow = MakeConfirmButton(ConfirmCopy.UsualYes, "#FF0A6EED", "#FF2A84F5", AllowIfReady);
        var buttons = BuildConfirmButtons(deny, allow);
        (_confirmTick.Margin, _confirmCross.Margin) = (allow.Margin, deny.Margin);
        WpfControls.Grid.SetColumn(_confirmTick, 1);
        buttons.Children.Add(_confirmTick);
        buttons.Children.Add(_confirmCross);

        var voiceHint = new WpfControls.TextBlock
        {
            FontFamily = WpfHelpers.UiFont,
            FontSize = 12,
            Foreground = WpfHelpers.HexBrush("#8CFFFFFF")
        };
        _confirmListens = new ListeningLine(voiceHint, _appState.LiveCaption, room: 275)
        {
            Margin = new Wpf.Thickness(0, 13, 0, 0),
            HorizontalAlignment = Wpf.HorizontalAlignment.Center
        };

        var stack = new WpfControls.StackPanel();
        stack.Children.Add(title);
        stack.Children.Add(message);
        stack.Children.Add(detailBox);
        stack.Children.Add(buttons);
        stack.Children.Add(_confirmListens);

        var card = new WpfControls.Border
        {
            CornerRadius = new Wpf.CornerRadius(26),
            Background = WpfHelpers.BlackBrush,
            BorderBrush = CardBorderBrush,
            BorderThickness = new Wpf.Thickness(1),
            Padding = new Wpf.Thickness(19),
            Width = 340,
            HorizontalAlignment = Wpf.HorizontalAlignment.Center,
            Visibility = Wpf.Visibility.Collapsed,
            Effect = WpfHelpers.MakeShadow(blurRadius: 20, shadowDepth: 8, opacity: 0.44),
            Child = stack
        };
        return (card, title, message, detailBox, detail, buttons, deny, allow, voiceHint);
    }

    private static (WpfControls.Border Card, WpfControls.TextBlock Text) BuildCardReply()
    {
        var text = new WpfControls.TextBlock
        {
            FontFamily = WpfHelpers.UiFont,
            FontSize = 13.8,
            FontWeight = Wpf.FontWeights.Medium,
            LineHeight = 19,
            MaxHeight = 19 * 7,
            Foreground = WpfHelpers.WhiteBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            TextTrimming = Wpf.TextTrimming.WordEllipsis
        };
        var card = new WpfControls.Border
        {
            CornerRadius = new Wpf.CornerRadius(18),
            Background = WpfHelpers.BlackBrush,
            BorderBrush = LightCardBorderBrush,
            BorderThickness = new Wpf.Thickness(1),
            Padding = new Wpf.Thickness(16, 12, 16, 12),
            Margin = new Wpf.Thickness(0, 8, 0, 0),
            HorizontalAlignment = Wpf.HorizontalAlignment.Center,
            Visibility = Wpf.Visibility.Collapsed,
            Effect = WpfHelpers.MakeShadow(blurRadius: 20, shadowDepth: 8, opacity: 0.44),
            Child = text
        };
        return (card, text);
    }

    private void AllowIfReady()
    {
        if (CanAcceptConfirmationApproval()) _onResolveConfirmation(true);
    }

    /// <summary>Buttons side by side, all equally wide.</summary>
    internal static WpfControls.Grid BuildConfirmButtons(params WpfControls.Button[] buttons)
    {
        var grid = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 18, 0, 0) };
        for (int i = 0; i < buttons.Length; i++)
        {
            grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition());
            buttons[i].Margin = new Wpf.Thickness(i == 0 ? 0 : 4, 0, i == buttons.Length - 1 ? 0 : 4, 0);
            WpfControls.Grid.SetColumn(buttons[i], i);
            grid.Children.Add(buttons[i]);
        }
        return grid;
    }

    internal static WpfControls.Button MakeConfirmButton(string label, string fill, string hoverFill, Action onClick, bool isSmall = false)
    {
        var button = WpfHelpers.MakeModernButton(
            content: label,
            onClick: onClick,
            cornerRadius: isSmall ? 13 : 19,
            padding: new Wpf.Thickness(isSmall ? 11 : 0, 0, isSmall ? 11 : 0, 0),
            background: WpfHelpers.HexBrush(fill),
            hoverBackground: WpfHelpers.HexBrush(hoverFill),
            pressedBackground: WpfHelpers.HexBrush(fill),
            foreground: WpfHelpers.WhiteBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            fontSize: isSmall ? 12 : 14,
            focusable: false);
        button.Height = isSmall ? 26 : 38;
        return button;
    }

    private bool CanAcceptConfirmationApproval() =>
        _appState.PendingConfirmation is not null &&
        _lastConfirmation is not null &&
        DateTime.UtcNow - _confirmShownAtUtc >= ConfirmationClickCooldown;

    private void RunOnUi(Action action)
    {
        if (_disposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (Dispatcher.CheckAccess()) action();
        else Dispatcher.BeginInvoke(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _appState.PropertyChanged -= OnAppStatePropertyChanged;
        _appState.VoiceMeter.PropertyChanged -= OnVoiceMeterPropertyChanged;
        _appState.LiveCaption.Changed -= OnHeardWordsChanged;
        _appState.Draft.Changed -= OnDraftChanged;
        _guide.StateChanged -= OnGuideStateChanged;
        _appState.Drop.Changed -= SyncNow;
        if (_toDos is { } list) list.Changed -= SyncNow;
        if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            void Cleanup()
            {
                _hideDebounceTimer.Stop();
                _undoLineTimer.Stop();
                _followTimer.Stop();
                try { Close(); } catch { }
            }
            if (Dispatcher.CheckAccess()) Cleanup();
            else Dispatcher.BeginInvoke(new Action(Cleanup));
        }
    }
}
