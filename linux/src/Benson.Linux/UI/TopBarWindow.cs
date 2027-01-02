using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;

namespace Benson.Linux.UI;

/// <summary>
/// The one floating bar at the top of the screen, as on Mac and Windows: resting "Ask Benson…" bar with
/// Benson's mark, inline typing and steering, the working status with Stop, Resume and Dismiss, the
/// Undo chip, guide steps, and the SafetyGate confirmation card. It names the action, never your words.
/// </summary>
internal sealed partial class TopBarWindow : Window
{
    private const double ReadyWidth = StatusPillPolicy.BarWidth;
    private const double TypingWidth = 456;
    private const double MarkSize = 30;
    private const double BarHeight = 36;
    /// <summary>Room in the window around the bar.</summary>
    private const double AboveBar = 4, BelowBar = 10, SideRoom = 10;
    private const int MaxHistory = 30;

    private readonly AppState _state;
    private readonly GuideModeController _guide;
    private readonly Func<bool> _hasRunningTask;
    private readonly Action _onStop;
    private readonly Action _onUndo;
    private readonly Action<bool> _onResolveConfirmation;
    private readonly Action _onResume;
    private readonly Action<string> _onSubmit;
    private readonly Action<string> _onSteer;
    private readonly Action _onVoiceTap;
    private readonly Action _onEndOpenSession;
    private readonly Action _onTypingShown;
    private readonly Action _onStopWatching;

    private readonly StackPanel _root;
    /// <summary>As large as the window, so that painting it again paints everything.</summary>
    private readonly Panel _paper;
    private readonly DispatcherTimer _repaint;
    private readonly TopBarPlacer _placer;
    private readonly bool _isPointerKnown;
    /// <summary>With more than one display, an idle bar goes along when the user turns to a window on another one.</summary>
    private readonly DispatcherTimer _followTimer;
    private nuint _frontWindow;
    private bool _opensAbove;
    private readonly Border _readyBar;
    private readonly Border _micButton;
    private readonly BensonMarkView _readyMark = new(MarkSize);
    private readonly Control _mutedGlyph = MutedGlyph();
    private readonly TextBlock _readyPrompt;
    private readonly HearingLine _readyLine, _statusLine;
    private readonly ListeningLine _confirmListens;
    private readonly Border _hotkeyChip;
    private readonly TextBlock _hotkeyText;
    /// <summary>The x beside what Benson keeps an eye on.</summary>
    private readonly Button _stopWatching;

    private readonly Border _typingBar;
    private readonly TextBox _input;
    private readonly Button _send;

    private readonly Border _workingBar;
    private readonly BensonMarkView _workingMark = new(MarkSize);
    /// <summary>In place of the mark while it works muted: the task goes on, but nothing is heard. A click unmutes.</summary>
    private readonly Border _workingMuted = new()
    {
        Background = Brushes.Transparent, Width = MarkSize, Height = MarkSize, Child = MutedGlyph(), Cursor = new Cursor(StandardCursorType.Hand), IsVisible = false
    };
    private readonly TextBlock _statusText;
    private readonly Button _resume;
    private readonly Button _stop;
    private readonly Button _dismiss;

    private readonly Border _undoChip;
    private readonly TextBlock _undoText;
    private readonly StackPanel _undoRow;
    private readonly TickView _undoTick = new(cornerRadius: 12, isSmall: true) { Width = 44, Height = 24 };
    private readonly ScaleTransform _undoLineSize = new(1, 1);
    private readonly Border _undoLine;
    private readonly DispatcherTimer _undoLineTimer;

    private readonly Border _guideBar;
    private readonly TextBlock _guideText;
    private readonly ShowingBar _showing;
    private readonly Border _showingBar;
    /// <summary>What the buttons say while Benson watches the user do a task.</summary>
    public Action<Benson.Core.Brain.ShowingOrder>? OnShowing { get; set; }

    private ToDoList? _toDos;
    private ToDoCard? _toDo;
    private readonly TipLine _tip;
    private readonly Border _confirmCard;
    /// <summary>Below the card: what Benson answers to a question about it.</summary>
    private readonly Border _cardReply;
    private readonly TextBlock _cardReplyText;
    private readonly StackPanel _confirmArea;
    private readonly UpdateCardView _updateCard;
    private readonly TextBlock _confirmTitle;
    private readonly TextBlock _confirmMessage;
    private readonly Border _confirmDetailBox;
    private readonly ScrollViewer _confirmScroll;
    private readonly TextBlock _confirmDetail;
    private readonly TextBlock _confirmHint;
    private readonly Button _confirmDeny;
    private readonly Button _confirmAllow;
    private readonly TickView _confirmTick = new(cornerRadius: 19);
    private readonly TickView _confirmCross = new(cornerRadius: 19, isCross: true);
    private readonly Grid _confirmButtons;
    private readonly DontAskAgain _dontAskAgain;
    private QuestionAnswer _shownAnswer;
    /// <summary>The question about a message that the text bar was opened for.</summary>
    private PendingConfirmation? _answering;

    private readonly DispatcherTimer _hideTimer;
    private readonly List<string> _history = [];
    private int? _historyIndex;
    private string _draftBeforeHistory = string.Empty;
    private int _placeholderIndex;
    private bool _isTyping;
    private long _typedUntil = long.MinValue / 2;
    private bool _typing
    {
        get => _isTyping;
        set
        {
            if (_isTyping && !value) Volatile.Write(ref _typedUntil, Environment.TickCount64);
            _isTyping = value;
        }
    }
    private bool _steering;
    private nuint _previousWindow;
    private int _dodgeDepth;
    private DateTime _confirmShownAt;
    private PendingConfirmation? _lastConfirmation;
    private bool _disposed;
    private bool _ready;

    public bool IsTypingMode => _typing;

    /// <summary>The user is writing to Benson, or was until just now: X tells of the Enter that sent it after the bar has gone.</summary>
    public bool IsTypedIn => _typing || _toDo is { IsWriting: true } || Environment.TickCount64 - Volatile.Read(ref _typedUntil) < LastKeyMs;
    private const int LastKeyMs = 300;
    /// <summary>Behind the card about an update. Set by the app.</summary>
    public UpdateNews? News { get; set; }
    public bool IsPointerOnUpdateCard => IsVisible && _updateCard.IsPointerOver;

    public TopBarWindow(
        AppState state,
        GuideModeController guide,
        Func<bool> hasRunningTask,
        Action onStop,
        Action onUndo,
        Action<bool> onResolveConfirmation,
        Action onResume,
        Action<string> onSubmit,
        Action<string> onSteer,
        Action onVoiceTap,
        Action onEndOpenSession,
        Action onTypingShown,
        Action onStopWatching,
        bool isPointerKnown = true)
    {
        _state = state;
        _guide = guide;
        _hasRunningTask = hasRunningTask;
        _onStop = onStop;
        _onUndo = onUndo;
        _onResolveConfirmation = onResolveConfirmation;
        _onResume = onResume;
        _onSubmit = onSubmit;
        _onSteer = onSteer;
        _onVoiceTap = onVoiceTap;
        _onEndOpenSession = onEndOpenSession;
        _onTypingShown = onTypingShown;
        _onStopWatching = onStopWatching;
        _placer = new TopBarPlacer(state);
        _isPointerKnown = isPointerKnown;

        Title = "Benson";
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;

        // Ready bar
        _micButton = new Border
        {
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Panel { Children = { _readyMark, _mutedGlyph } },
            Cursor = new Cursor(StandardCursorType.Hand)
        };
        _micButton.PointerEntered += (_, _) => UpdateReadyMarkStrength();
        _micButton.PointerExited += (_, _) => UpdateReadyMarkStrength();
        OnClick(_micButton, () =>
        {
            if (_state.IsSessionAwake && !_state.IsMuted && !_hasRunningTask()) _onEndOpenSession();
            else _onVoiceTap();
        });
        _readyPrompt = UiKit.Text(string.Empty, 12.5, UiKit.Muted);
        _readyPrompt.Margin = new Thickness(9, 0, 0, 0);
        _hotkeyText = UiKit.Text(string.Empty, 10.5, UiKit.Muted);
        _hotkeyChip = new Border
        {
            Background = UiKit.Hex("#14FFFFFF"),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2),
            Child = _hotkeyText,
            VerticalAlignment = VerticalAlignment.Center
        };
        _stopWatching = StopWatchingButton();
        var readyGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        readyGrid.Children.Add(_micButton);
        _readyLine = new HearingLine(_readyPrompt, _state.LiveCaption, _state.VoiceMeter);
        Grid.SetColumn(_readyLine, 1);
        readyGrid.Children.Add(_readyLine);
        Grid.SetColumn(_hotkeyChip, 2);
        readyGrid.Children.Add(_hotkeyChip);
        Grid.SetColumn(_stopWatching, 3);
        readyGrid.Children.Add(_stopWatching);
        _readyBar = Capsule(readyGrid, ReadyWidth, 36);
        FitMark(_readyBar);
        _readyBar.Cursor = new Cursor(StandardCursorType.Ibeam);
        OnClick(_readyBar, EnterTypingMode);

        // Typing bar
        _input = UiKit.Bare(new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = UiKit.White,
            CaretBrush = UiKit.White,
            FontSize = 14,
            VerticalContentAlignment = VerticalAlignment.Center,
            Watermark = ThingsToTry.Placeholder(0, AssistantName.Current),
            AcceptsReturn = false,
            MaxLength = 4000
        });
        _input.KeyDown += OnInputKeyDown;
        _input.TextChanged += (_, _) => UpdateSend();
        _send = UiKit.Button("Send", SubmitCurrentInput, primary: true);
        var voice = UiKit.Button("Voice", SwitchTypingToVoice, tip: "Speak instead");
        var typingGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        typingGrid.Children.Add(_input);
        Grid.SetColumn(voice, 1);
        voice.Margin = new Thickness(6, 0, 0, 0);
        typingGrid.Children.Add(voice);
        Grid.SetColumn(_send, 2);
        _send.Margin = new Thickness(6, 0, 0, 0);
        typingGrid.Children.Add(_send);
        _typingBar = Capsule(typingGrid, TypingWidth, 46);

        // Working bar
        _statusText = UiKit.Text("Working", 13, UiKit.White, FontWeight.Medium);
        _statusText.Margin = new Thickness(9, 0, 6, 0);
        OnClick(_statusText, () =>
        {
            if (_state.PendingConfirmation is { IsMessage: true } ||
                (_hasRunningTask() && _state.Phase is JarvisPhase.Thinking or JarvisPhase.Acting)) EnterTypingMode();
        });
        _resume = UiKit.Button("Resume", () => _onResume(), primary: true);
        _stop = UiKit.Button("Stop", () => _onStop(), destructive: true);
        _dismiss = UiKit.Button("Dismiss", () => _state.DismissErrorPill());
        var workingGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto") };
        workingGrid.Children.Add(_workingMark);
        workingGrid.Children.Add(_workingMuted);
        ToolTip.SetTip(_workingMuted, StatusPillPolicy.MicrophoneHint(isOpenMic: false, isMuted: true, isListeningEnabled: true, isPausedForLock: false));
        Avalonia.Automation.AutomationProperties.SetName(_workingMuted, "Microphone muted");
        OnClick(_workingMuted, () => _onVoiceTap());
        _statusLine = new HearingLine(_statusText, _state.LiveCaption, _state.VoiceMeter);
        Grid.SetColumn(_statusLine, 1);
        workingGrid.Children.Add(_statusLine);
        Grid.SetColumn(_resume, 2);
        _resume.Margin = new Thickness(4, 0, 0, 0);
        workingGrid.Children.Add(_resume);
        Grid.SetColumn(_stop, 3);
        _stop.Margin = new Thickness(4, 0, 0, 0);
        workingGrid.Children.Add(_stop);
        Grid.SetColumn(_dismiss, 4);
        _dismiss.Margin = new Thickness(4, 0, 0, 0);
        workingGrid.Children.Add(_dismiss);
        _workingBar = Capsule(workingGrid, ReadyWidth, 40);
        _workingBar.Name = "WorkingBar";
        FitMark(_workingBar);

        // Undo chip
        _undoText = UiKit.Text("Undo", 12.5);
        _undoText.MaxWidth = 200;
        _undoRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 4, 8, 4),
            Spacing = 8,
            Children = { UiKit.Text("Undo", 12.5, UiKit.Accent, FontWeight.SemiBold), _undoText }
        };
        // On the straight part of the bar's lower edge, between its round ends.
        _undoLine = new Border
        {
            Height = 1.5,
            Margin = new Thickness(17, 0),
            Background = UiKit.Hex("#8CFFFFFF"),
            VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransform = _undoLineSize,
            RenderTransformOrigin = RelativePoint.TopLeft,
            IsHitTestVisible = false
        };
        _undoLineTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.0 / 30) };
        _undoLineTimer.Tick += (_, _) => UpdateUndoLine();
        _undoChip = Capsule(new Grid { Children = { _undoRow, _undoTick, _undoLine } }, ReadyWidth, 34);
        _undoChip.Padding = new Thickness(0);
        _undoChip.Cursor = new Cursor(StandardCursorType.Hand);
        OnClick(_undoChip, _onUndo);
        _undoChip.PointerEntered += (_, _) => _state.SetUndoHoverPaused(true);
        _undoChip.PointerExited += (_, _) => _state.SetUndoHoverPaused(false);

        // Guide bar
        _guideText = UiKit.Text("Step 1", 12.5);
        _guideBar = Capsule(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { _guideText, UiKit.Button("Next", () => _guide.AdvanceStep()), UiKit.Button("End", () => _guide.Stop(completed: false)) }
        }, ReadyWidth, 38);
        _showing = new ShowingBar(order => OnShowing?.Invoke(order));
        _showingBar = Capsule(_showing, ReadyWidth, 38);
        _showingBar.Cursor = new Cursor(StandardCursorType.Ibeam);
        OnClick(_showingBar, EnterTypingMode);

        // Confirmation card
        _confirmTitle = UiKit.Text(string.Empty, 17, UiKit.White, FontWeight.SemiBold, wrap: true);
        _confirmMessage = UiKit.Text(string.Empty, 13, UiKit.Hex("#ADFFFFFF"), wrap: true);
        _confirmMessage.Margin = new Thickness(0, 5, 0, 0);
        _confirmDetail = new TextBlock { Foreground = UiKit.Hex("#EBFFFFFF"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(13, 11) };
        // Long commands scroll, so nothing in them is ever cut off unseen.
        _confirmDetailBox = new Border
        {
            Background = UiKit.Hex("#17FFFFFF"),
            CornerRadius = new CornerRadius(13),
            Margin = new Thickness(0, 14, 0, 0)
        };
        _confirmScroll = new ScrollViewer { MaxHeight = 104, Content = _confirmDetail };
        BuildMessageEditor();
        _confirmButtons = ConfirmButtons(
            _confirmDeny = ConfirmButton("Deny", "#24FFFFFF", DenyOrLeave),
            _confirmAllow = ConfirmButton(ConfirmCopy.UsualYes, "#FF0A6EED", () => AllowIfReady()));
        (_confirmTick.Margin, _confirmCross.Margin) = (_confirmAllow.Margin, _confirmDeny.Margin);
        Grid.SetColumn(_confirmTick, 1);
        _confirmButtons.Children.AddRange([_confirmTick, _confirmCross]);
        _dontAskAgain = new DontAskAgain((place, onlyToday) => AllowIfReady(() => _state.SendUnasked(place, onlyToday)));
        _confirmHint = UiKit.Text(string.Empty, 12, UiKit.Hex("#8CFFFFFF"), wrap: true);
        _confirmHint.TextAlignment = TextAlignment.Center;
        _confirmHint.MaxWidth = 275;
        _confirmListens = new ListeningLine(_confirmHint, _state.LiveCaption, room: 275)
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 13, 0, 0)
        };
        _confirmCard = new Border
        {
            Width = 340,
            Background = UiKit.Black,
            BorderBrush = UiKit.Hex("#21FFFFFF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(26),
            Padding = new Thickness(19),
            Child = new StackPanel { Children = { _confirmTitle, _confirmMessage, _confirmDetailBox, _editor, _confirmButtons, _dontAskAgain, _confirmListens } }
        };
        _cardReplyText = UiKit.Text(string.Empty, 13.8, UiKit.Hex("#FFFFFFFF"), wrap: true);
        _cardReplyText.FontWeight = FontWeight.Medium;
        _cardReplyText.LineHeight = 19;
        _cardReplyText.MaxLines = 7;
        _cardReplyText.TextTrimming = TextTrimming.WordEllipsis;
        _cardReply = new Border
        {
            Background = UiKit.Black,
            BorderBrush = UiKit.Hex("#14FFFFFF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(16, 12),
            Margin = new Thickness(0, 8, 0, 0),
            IsVisible = false,
            Child = _cardReplyText
        };
        _confirmArea = new StackPanel
        {
            Margin = new Thickness(0, 6, 0, 0),
            RenderTransformOrigin = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            Children = { _confirmCard, _cardReply }
        };
        _updateCard = new UpdateCardView(yes => News?.Answer(yes), () => News?.OpenPage());

        _tip = new TipLine(_state);
        _root = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(SideRoom, AboveBar, SideRoom, BelowBar),
            Children = { _readyBar, _typingBar, _workingBar, _guideBar, _showingBar, _undoChip, _tip, _confirmArea, _updateCard }
        };
        _paper = new Panel { Background = Brushes.Transparent, Children = { _root } };
        Content = _paper;
        _repaint = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _repaint.Tick += (_, _) =>
        {
            _repaint.Stop();
            if (!_disposed) _paper.InvalidateVisual();
        };
        AddDragging();
        _followTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _followTimer.Tick += (_, _) => FollowUser();

        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            if (!_disposed && CurrentMode() == UnifiedBarDisplayMode.Hidden && IsVisible) Hide();
        };

        Deactivated += (_, _) =>
        {
            if (_typing) ExitTypingMode(restoreFocus: false);
            _toDo?.StopWriting();
        };
        Closing += (_, e) =>
        {
            if (!_disposed) e.Cancel = true;
        };

        _state.PropertyChanged += OnStateChanged;
        _state.VoiceMeter.PropertyChanged += OnVoiceMeter;
        _state.LiveCaption.Changed += OnHeardWords;
        _guide.StateChanged += () => SyncNow();
        WindowHints.SetWindowType(this, "UTILITY");
        // The next command's keys are for the app the user is in, also after a click on a button here.
        WindowHints.TakeKeyboard(this, false);
        WindowHints.KeepOnEveryDesktop(this);
        _ready = true;
        SyncCore();
    }

    /// <summary>The bars, of which one shows at a time.</summary>
    private Border[] Bars => [_readyBar, _typingBar, _workingBar, _guideBar, _showingBar, _undoChip];

    /// <summary>Puts the to-do list under the bar.</summary>
    public void ShowToDos(ToDoList list)
    {
        _toDo = new ToDoCard(list, TakeKeysForToDo) { IsVisible = false };
        _root.Children.Insert(_root.Children.IndexOf(_opensAbove ? Bars[0] : Bars[^1]) + (_opensAbove ? 0 : 1), _toDo);
        _toDos = list;
        list.Changed += SyncNow;
        SyncNow();
    }

    /// <summary>The list and the bar are one card: together they have its round corners. A question or news takes the place of the list.</summary>
    private void SyncToDo(ToDoList list)
    {
        bool shows = list.IsShown && !_confirmCard.IsVisible && !_updateCard.IsVisible;
        _toDo!.IsVisible = shows;
        if (shows)
        {
            _toDo.Width = _typingBar.IsVisible ? TypingWidth : ReadyWidth;
            _toDo.Sync(_opensAbove);
            _toDo.Measure(Size.Infinity);
        }
        else _toDo.StopWriting();
        _placer.ListHeight = shows ? _toDo.DesiredSize.Height : 0;
        foreach (var bar in Bars)
        {
            double round = bar.MinHeight / 2;
            bar.CornerRadius = !shows ? new CornerRadius(round) : _opensAbove ? new CornerRadius(0, 0, round, round) : new CornerRadius(round, round, 0, 0);
            bar.BorderThickness = !shows ? new Thickness(1) : _opensAbove ? new Thickness(1, 0, 1, 1) : new Thickness(1, 1, 1, 0);
        }
    }

    /// <summary>Under the list, or under the bar while there is none, so it covers nothing. A question, news or an answer takes its place.</summary>
    private void SyncTip()
    {
        double list = _toDo is { IsVisible: true } toDo ? toDo.DesiredSize.Height : 0;
        bool mayShow = _workingBar.IsVisible && !_confirmCard.IsVisible && !_updateCard.IsVisible && string.IsNullOrWhiteSpace(_state.ReplyCardText);
        _placer.ListHeight = list + _tip.Sync(ReadyWidth, mayShow, _opensAbove);
    }

    private void TakeKeysForToDo(bool takes) => TakeKeys(takes);

    /// <summary>The keys go to a field of a card, or back to the app that had them.</summary>
    private void TakeKeys(bool takes)
    {
        if (_typing) return;
        nuint before = _previousWindow;
        if (takes)
        {
            nuint active = WindowHints.ActiveWindow(), own = WindowHints.Xid(this);
            if (active != 0 && active != own) _previousWindow = active;
        }
        else _previousWindow = 0;
        WindowHints.TakeKeyboard(this, takes);
        if (takes)
        {
            Activate();
            WindowHints.Activate(WindowHints.Xid(this));
        }
        else if (before != 0) WindowHints.Activate(before);
    }

    private static Border Capsule(Control child, double width, double height) => new()
    {
        Width = width,
        MinHeight = height,
        Background = UiKit.Black,
        BorderBrush = UiKit.Hex("#1FFFFFFF"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(height / 2),
        Padding = new Thickness(6, 4, 8, 4),
        Child = child,
        HorizontalAlignment = HorizontalAlignment.Center
    };

    /// <summary>Gives the mark the same gap at the bar's end as above and below it.</summary>
    private static void FitMark(Border bar)
    {
        double gap = (bar.MinHeight - MarkSize) / 2 - bar.BorderThickness.Left;
        bar.Padding = new Thickness(gap, gap, 8, gap);
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppState.IsWakeListeningEnabled) && !_state.IsWakeListeningEnabled) _toDos?.BarGoes();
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
            case nameof(AppState.IsScreenRecording):
            case nameof(AppState.ScreenRecordingCountdown):
            case nameof(AppState.LiveStatusText):
            case nameof(AppState.IsNoted):
            case nameof(AppState.Showing):
            case nameof(AppState.Notes):
            case nameof(AppState.Live):
            case nameof(AppState.Idea):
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
            case nameof(AppState.RequireVoiceConfirmation):
                SyncNow();
                break;
        }
    }

    /// <summary>Raised while the listening part holds its lock, so never waited for.</summary>
    private void OnHeardWords() => Dispatcher.UIThread.Post(RefreshHeardWords);

    /// <summary>The bar shows the wave while the user speaks, a card their words.</summary>
    private void RefreshHeardWords()
    {
        if (_disposed) return;
        bool isHearing = _readyLine.Refresh(_readyBar.IsVisible && CurrentMode() == UnifiedBarDisplayMode.ReadyOpenMic && _state.LiveCaption.HasText, _state.KeepsStill);
        // While the user speaks there is only the wave, and what the bar has to say needs the room.
        _hotkeyChip.IsVisible = !isHearing && !string.IsNullOrEmpty(_hotkeyText.Text) && _state.BarLine is null;
        _statusLine.Refresh(StatusPillPolicy.ShowsWave(_state), _state.KeepsStill);
        RefreshCardWords();
    }

    /// <summary>The card shows that it is listening, and the words it hears.</summary>
    private void RefreshCardWords()
    {
        // While the user writes, nothing that is said is an answer.
        bool writes = IsChangingMessage, hears = _state.HearsAnswers && !writes;
        _confirmListens.Refresh(hears);
        _confirmListens.IsVisible = hears || writes;
    }

    private void OnVoiceMeter(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(VoiceMeterState.Level)) return;
        float level = _state.VoiceMeter.Level;
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            _readyMark.SetLevel(level);
            _workingMark.SetLevel(level);
            _readyLine.ShowVoice(_state.KeepsStill);
            _statusLine.ShowVoice(_state.KeepsStill);
            if (_state.Phase != JarvisPhase.Confirming) return;
            _confirmListens.ShowVoice(_state.VoiceMeter, _state.KeepsStill);
        });
    }

    public void SyncNow()
    {
        if (_disposed) return;
        if (Dispatcher.UIThread.CheckAccess()) SyncCore();
        else Dispatcher.UIThread.Post(SyncCore);
    }

    private UnifiedBarDisplayMode CurrentMode() =>
        StatusPillPolicy.ResolveUnifiedBarMode(
            phase: _state.Phase,
            isTypingMode: _typing,
            hasRunningTask: _hasRunningTask(),
            alwaysShowCommandBar: _state.AlwaysShowCommandBar,
            isSessionAwake: _state.IsSessionAwake,
            isListeningEnabled: _state.IsWakeListeningEnabled,
            isPausedForLock: _state.IsListeningPausedForLock,
            hasPendingConfirmation: _state.PendingConfirmation is not null,
            isMessageQuestion: _state.PendingConfirmation is { IsMessage: true },
            isScreenRecording: _state.IsScreenRecording,
            recordingCountdown: _state.ScreenRecordingCountdown,
            canUndoLastTask: _state.CanUndoLastTask,
            errorPillLabel: _state.ErrorPillLabel,
            pausedByUserTakeover: _state.PausedByUserTakeover,
            isGuideActive: _guide.IsActive,
            isMuted: _state.IsMuted,
            note: _state.BarLine,
            isBeingShown: _state.Showing is not null || _state.Notes is not null || _state.Live is not null,
            isListAskedFor: _toDos is { KeepsBar: true });

    private void SyncCore()
    {
        if (_disposed) return;
        if (_typing && _state.PendingConfirmation is { } raised && !ReferenceEquals(raised, _answering))
        {
            _typing = false;
            _input.Text = string.Empty;
        }

        ShowAnswer(_state.QuestionAnswer);
        var mode = CurrentMode();
        if (mode == UnifiedBarDisplayMode.Hidden)
        {
            _lastConfirmation = null;
            _placer.ListHeight = 0;
            // A reply opens where the bar would be, and stays there.
            if (string.IsNullOrEmpty(_state.ReplyText)) PlaceBar();
            LetGoOfDisplay();
            _followTimer.Stop();
            _toDo?.StopWriting();
            if (IsVisible && !_hideTimer.IsEnabled) _hideTimer.Start();
            return;
        }
        _hideTimer.Stop();

        _readyBar.IsVisible = mode is UnifiedBarDisplayMode.Ready or UnifiedBarDisplayMode.ReadyOpenMic;
        _typingBar.IsVisible = mode is UnifiedBarDisplayMode.Typing or UnifiedBarDisplayMode.TypingSteering;
        _undoChip.IsVisible = mode == UnifiedBarDisplayMode.UndoChip;
        bool working = mode == UnifiedBarDisplayMode.Working;
        var pending = _state.PendingConfirmation;
        var phase = _state.Phase;
        bool recording = _state.IsScreenRecording || (_state.ScreenRecordingCountdown ?? 0) > 0;
        bool paused = !recording && pending is null && (phase == JarvisPhase.Paused || (_state.PausedByUserTakeover && phase is JarvisPhase.Sleeping or JarvisPhase.Acting));
        bool error = !recording && pending is null && !paused && (phase == JarvisPhase.Error || (!string.IsNullOrWhiteSpace(_state.ErrorPillLabel) && phase == JarvisPhase.Sleeping));
        bool guide = working && pending is null && _guide.IsActive && phase == JarvisPhase.Sleeping && !recording && !paused && !error;

        _guideBar.IsVisible = guide;
        _showingBar.IsVisible = mode == UnifiedBarDisplayMode.Showing;
        if (_state.Showing is { } sign) _showing.Show(sign);
        else if (_state.Notes is { } notes) _showing.Show(notes, _state.IsMuted);
        else if (_state.Live is { } live) _showing.Show(live, _state.IsMuted, _state.LiveStatusText);
        _workingBar.IsVisible = working && !guide;
        // The question about a message stays below the text bar while it is answered by typing.
        var question = _state.QuestionOnScreen;
        _confirmCard.IsVisible = (working || _typingBar.IsVisible) && question is not null;
        _cardReply.IsVisible = _confirmCard.IsVisible && _state.CardTalk.Words is not null;
        if (_confirmCard.IsVisible) FillConfirmCard(question!);
        _updateCard.Figure = _state.MarkFigure;
        _updateCard.Show(_typingBar.IsVisible || question is not null ? null : _state.UpdateCard);

        var readyLook = (Palette: BensonMark.Palette.Blue, Motion: BensonMark.Motion.Still);
        if (_readyBar.IsVisible)
        {
            bool openMic = mode == UnifiedBarDisplayMode.ReadyOpenMic;
            _readyPrompt.Text = StatusPillPolicy.ReadyText(AssistantName.Current, _state.IsMuted, _state.BarLine);
            ToolTip.SetTip(_readyBar, _state.ActiveWatcherSummary);
            _stopWatching.IsVisible = _state.ActiveWatcherSummary is not null;
            Avalonia.Automation.AutomationProperties.SetName(_readyBar, $"Ask {AssistantName.Current}");
            _readyBar.BorderBrush = openMic ? UiKit.Hex("#4D5BC7FF") : UiKit.Hex("#1FFFFFFF");
            readyLook = BensonMark.RestingLook(openMic, _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock, _state.IsMuted, _state.IsSmiling);
            // Without the mascot, which sleeps then, the crossed-out microphone says it.
            bool showsMutedGlyph = _state.IsMuted && !_state.ShowsMascot;
            _readyMark.Opacity = showsMutedGlyph ? 0 : 1;
            _mutedGlyph.IsVisible = showsMutedGlyph;
            ToolTip.SetTip(_micButton, StatusPillPolicy.MicrophoneHint(openMic, _state.IsMuted, _state.IsWakeListeningEnabled, _state.IsListeningPausedForLock));
            Avalonia.Automation.AutomationProperties.SetName(_micButton, _state.IsMuted ? "Microphone muted" : "Microphone");
            _hotkeyText.Text = _state.TalkKeys?.Name ?? string.Empty;
        }

        if (_typingBar.IsVisible)
        {
            _steering = mode == UnifiedBarDisplayMode.TypingSteering;
            Avalonia.Automation.AutomationProperties.SetName(_input, _steering ? $"Steer {AssistantName.Current}" : $"Command for {AssistantName.Current}");
            _input.Watermark = _steering ? $"Steer {AssistantName.Current}\u2026" : ThingsToTry.Placeholder(_placeholderIndex, AssistantName.Current);
        }

        if (_undoChip.IsVisible)
        {
            _undoText.Text = _state.LastTaskUndoSummary ?? string.Empty;
            _undoRow.Opacity = _state.UndoAnswer switch { QuestionAnswer.None => 1, QuestionAnswer.Heard => 0.6, _ => 0 };
            _undoTick.Show(_state.UndoAnswer == QuestionAnswer.Yes, _state.KeepsStill);
        }

        if (guide)
            _guideText.Text = $"Step {_guide.StepProgressLabel}";

        if (_workingBar.IsVisible)
        {
            _workingBar.Background = pending is not null ? UiKit.AskingFill : error ? UiKit.ErrorFill : UiKit.Black;
            if (pending is not null)
            {
                _statusText.Text = "Waiting for you";
                _statusText.Foreground = UiKit.White;
                _workingBar.BorderBrush = UiKit.AmberBorder;
                _resume.IsVisible = false;
                _stop.IsVisible = true;
                _dismiss.IsVisible = false;
            }
            else
            {
                if (question is null) _lastConfirmation = null;
                _statusText.Text = StatusPillPolicy.ResolvedStatusTitle(phase, _state.LiveStatusText, _state.IsScreenRecording,
                    _state.ScreenRecordingCountdown, _guide.IsActive, _guide.StepProgressLabel, _state.LiveStatusTarget, _state.ErrorPillLabel, _state.PausedByUserTakeover, _state.IsHoldingForVoice);
                _statusText.Foreground = error ? UiKit.ErrorText : UiKit.White;
                _workingBar.BorderBrush = error ? UiKit.ErrorBorder : paused ? UiKit.AmberBorder : _state.IsNoted ? UiKit.NotedBorder : UiKit.Hairline;
                _resume.IsVisible = paused;
                _stop.IsVisible = !error;
                _dismiss.IsVisible = error;
                ToolTip.SetTip(_stop, recording ? "Stop screen recording" : paused ? "Cancel paused task" : $"Stop {AssistantName.Current} now");
            }
        }

        RefreshHeardWords();
        if (_toDos is { } list) SyncToDo(list);
        SyncTip();
        PlaceBar();
        if (!IsVisible && _dodgeDepth == 0) Show();
        UpdateUndoLine();

        _readyMark.Figure = _workingMark.Figure = _state.MarkFigure;
        _readyMark.Show(readyLook.Palette, readyLook.Motion);
        UpdateReadyMarkStrength();
        var look = BensonMark.Look(pending is null ? phase : JarvisPhase.Confirming, recording && pending is null, error, paused);
        _workingMark.Show(look.Palette, look.Motion);
        _workingMark.Strength = paused ? 0.75 : 1;
        _workingMuted.IsVisible = _state.IsMuted && !recording && !error;
        _workingMark.IsVisible = !_workingMuted.IsVisible;
    }

    /// <summary>The line under Undo runs out with the time that is left for it.</summary>
    private void UpdateUndoLine()
    {
        bool runs = !_disposed && IsVisible && _undoChip.IsVisible && _state.UndoAnswer == QuestionAnswer.None;
        _undoLine.IsVisible = runs;
        _undoLineSize.ScaleX = _state.UndoChipLeft;
        if (_undoLineTimer.IsEnabled != runs) _undoLineTimer.IsEnabled = runs;
    }

    private void FillConfirmCard(PendingConfirmation pending)
    {
        var copy = ConfirmCopy.For(pending);
        // A message is read before it goes, so more of it shows without scrolling.
        _confirmScroll.MaxHeight = copy.IsMessage ? MessageHeight : 104;
        _dontAskAgain.Show(pending);
        _confirmTitle.Text = copy.Title;
        _confirmMessage.Text = copy.Message;
        _confirmMessage.IsVisible = copy.Message.Length > 0;
        _confirmDetail.Text = copy.Detail;
        _confirmDetail.FontFamily = copy.DetailIsCode ? new FontFamily("monospace") : FontFamily.Default;
        _confirmDetail.FontSize = copy.DetailIsCode ? 12 : 13;
        _confirmDetailBox.IsVisible = copy.Detail.Length > 0;
        _confirmAllow.Content = copy.Allow;
        // Benson cannot tell here whether a video said it, so a spoken yes needs its name.
        _confirmHint.Text = copy.SpokenAnswers(_state.WakeWord);
        SyncMessageEditor(pending, copy.Deny);
        RefreshCardWords();
        _cardReply.Width = _confirmCard.Width;
        _cardReplyText.Text = _state.CardTalk.Words ?? string.Empty;
        Avalonia.Automation.AutomationProperties.SetName(_cardReplyText, $"{AssistantName.Current}: {_cardReplyText.Text}");
        if (!ReferenceEquals(pending, _lastConfirmation))
        {
            _lastConfirmation = pending;
            _confirmShownAt = DateTime.UtcNow;
        }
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
        _confirmTick.Show(answer.IsYes(), _state.KeepsStill);
        _confirmCross.Show(answer.IsNo(), _state.KeepsStill);
        // Pressed in: a yes was heard and is being checked.
        bool isHeard = answer == QuestionAnswer.Heard;
        _confirmAllow.Background = UiKit.Hex(isHeard ? "#FF2A84F5" : "#FF0A6EED");
        _confirmAllow.RenderTransform = TransformOperations.Parse(isHeard && !_state.KeepsStill ? "scale(0.95)" : "scale(1)");
        _confirmArea.IsHitTestVisible = !answer.IsGiven();
        var time = TimeSpan.FromSeconds(AppState.LeaveSeconds);
        _confirmArea.Transitions = leaves
            ? [new DoubleTransition { Property = OpacityProperty, Duration = time }, new TransformOperationsTransition { Property = RenderTransformProperty, Duration = time }]
            : null;
        _confirmArea.Opacity = leaves ? 0 : 1;
        _confirmArea.RenderTransform = TransformOperations.Parse(leaves && !_state.KeepsStill ? "scale(0.96)" : "scale(1)");
    }

    /// <summary>A small x in a larger target.</summary>
    private Button StopWatchingButton()
    {
        var button = UiKit.Button(string.Empty, () => _onStopWatching(), tip: "Stop watching");
        button.Content = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = UiKit.Hex("#29FFFFFF"),
            Child = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M0,0 L7,7 M7,0 L0,7"),
                Stroke = UiKit.Hex("#DBFFFFFF"),
                StrokeThickness = 1.6,
                StrokeLineCap = PenLineCap.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        button.Background = Brushes.Transparent;
        button.CornerRadius = new CornerRadius(14);
        button.Padding = new Thickness(4);
        button.Margin = new Thickness(4, 0, -4, 0);
        button.Focusable = false;
        button.IsVisible = false;
        Avalonia.Automation.AutomationProperties.SetName(button, "Stop watching");
        return button;
    }

    private static Control MutedGlyph()
    {
        Avalonia.Controls.Shapes.Path Line(string data, double thickness) => new()
        {
            Data = UiKit.Geo(data), Stroke = UiKit.White, StrokeThickness = thickness, StrokeLineCap = PenLineCap.Round
        };
        return new Canvas
        {
            Width = 12, Height = 12, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Avalonia.Controls.Shapes.Path { Data = UiKit.Geo(BensonMark.MicrophonePath), Fill = UiKit.White },
                Line(BensonMark.MicrophoneStandPath, 1.2),
                Line(BensonMark.MutedPath, 1.4)
            }
        };
    }

    private void UpdateReadyMarkStrength() => _readyMark.Strength = _state.IsSessionAwake || _micButton.IsPointerOver ? 1 : 0.92;

    // The window sizes itself to its content, so it is placed again whenever that size changes.
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Avalonia raises this from the base constructor too, before this window's fields exist.
        if (change.Property != ClientSizeProperty || !_ready || _disposed) return;
        PlaceBar();
        // On X11 the picture for the size before can come last: after a card had closed, the bar stayed where it was in the
        // wider window, cut off at its end. So it is painted once more when the window has its new size.
        _repaint.Stop();
        _repaint.Start();
    }

    // ---------------- place and dragging ----------------

    internal List<TopBarScreen> Displays() =>
    [
        .. Screens.All.OrderByDescending(s => s.IsPrimary).Select(s => new TopBarScreen(
            s.DisplayName ?? $"{s.Bounds.X},{s.Bounds.Y}",
            new RectD(s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height),
            new RectD(s.WorkingArea.X, s.WorkingArea.Y, s.WorkingArea.Width, s.WorkingArea.Height),
            s.Scaling))
    ];

    /// <summary>Puts the window where its bar belongs: on the display in use, at the spot the user chose there.</summary>
    private void PlaceBar()
    {
        var displays = Displays();
        if (_placer.Place(displays, _isPointerKnown ? WindowHints.PointerPosition() : null, new SizeD(ReadyWidth, BarHeight)) is not { } place) return;
        OpenCards(place.OpensAbove);
        double width = ClientSize.Width > 1 ? ClientSize.Width : (_typing ? TypingWidth : ReadyWidth) + 2 * SideRoom;
        var corner = TopBarGeometry.WindowOrigin(place, new SizeD(width, ClientSize.Height), width - 2 * SideRoom, AboveBar, BelowBar);
        var target = new PixelPoint((int)corner.X, (int)corner.Y);
        if (Position != target) Position = target;
        _followTimer.IsEnabled = _isPointerKnown && displays.Count > 1;
    }

    /// <summary>In the lower half of a display the card is above the bar.</summary>
    private void OpenCards(bool above)
    {
        if (_opensAbove == above) return;
        _opensAbove = above;
        // Right at the bar, before the cards.
        if (_toDo is { } toDo)
        {
            _root.Children.Remove(toDo);
            _root.Children.Insert(above ? 0 : _root.Children.Count, toDo);
        }
        _root.Children.Remove(_tip);
        _root.Children.Insert(above ? 0 : _root.Children.Count, _tip);
        foreach (Control card in (Control[])[_confirmArea, _updateCard])
        {
            _root.Children.Remove(card);
            _root.Children.Insert(above ? 0 : _root.Children.Count, card);
            card.Margin = above ? new Thickness(0, 0, 0, 6) : new Thickness(0, 6, 0, 0);
        }
        if (_toDos is { } list) SyncToDo(list);
        SyncTip();
    }

    private void FollowUser()
    {
        nuint front = WindowHints.ActiveWindow();
        if (_disposed || !IsVisible || front == _frontWindow) return;
        _frontWindow = front;
        if (_placer.IsDragging || CurrentMode() is not (UnifiedBarDisplayMode.Ready or UnifiedBarDisplayMode.ReadyOpenMic)) return;
        LetGoOfDisplay();
        PlaceBar();
    }

    /// <summary>The bar opens on the display in use next time. Where that is not known it stays where it was put.</summary>
    private void LetGoOfDisplay()
    {
        if (_isPointerKnown) _placer.Release();
    }

    private void AddDragging()
    {
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!_typing && !_confirmArea.IsPointerOver && !_updateCard.IsPointerOver && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) _placer.Press(PointerAt(e));
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (!_placer.Move(PointerAt(e), Displays())) return;
            // Takes the press away from the button under the pointer: a drag is never a click.
            e.Pointer.Capture(this);
            e.Handled = true;
            PlaceBar();
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (!_placer.Drop()) return;
            e.Pointer.Capture(null);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        PointerCaptureLost += (_, _) => _placer.Drop();

        var toTopCenter = new MenuItem { Header = "Move to top center" };
        toTopCenter.Click += (_, _) => _state.ResetTopBarPosition();
        var menu = new ContextMenu { ItemsSource = new[] { toTopCenter } };
        menu.Opened += (_, _) => toTopCenter.IsEnabled = !_state.IsTopBarAtTopCenter;
        foreach (var bar in new[] { _readyBar, _workingBar, _guideBar, _showingBar, _undoChip }) bar.ContextMenu = menu;
    }

    /// <summary>On the display, because the window moves along with the pointer.</summary>
    private PointD PointerAt(PointerEventArgs e)
    {
        if (WindowHints.PointerPosition() is { } known) return known;
        var at = this.PointToScreen(e.GetPosition(this));
        return new PointD(at.X, at.Y);
    }

    /// <summary>A click counts when the button goes up, because a press can also be the start of a drag.</summary>
    private static void OnClick(Control control, Action click) => control.PointerReleased += (_, e) =>
    {
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        e.Handled = true;
        click();
    };

    /// <summary>Global rectangle of the bar, for screenshot masking and click dodging.</summary>
    public RectD? ScreenRect()
    {
        if (!IsVisible) return null;
        double scale = _state.TopBarPlace?.Screen.Scale ?? 1.0;
        return new RectD(Position.X, Position.Y, ClientSize.Width * scale, ClientSize.Height * scale);
    }

    // ---------------- typing ----------------

    public void EnterTypingMode()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || _state.PendingConfirmation is { IsMessage: false }) return;
            if (!_typing)
            {
                nuint active = WindowHints.ActiveWindow();
                nuint own = WindowHints.Xid(this);
                if (active != 0 && active != own) _previousWindow = active;
                _typing = true;
                _answering = _state.PendingConfirmation;
                _input.Text = string.Empty;
                _historyIndex = null;
                _draftBeforeHistory = string.Empty;
                _placeholderIndex++;
                LetGoOfDisplay();
                SyncCore();
                _onTypingShown();
            }
            WindowHints.TakeKeyboard(this, true);
            if (!IsVisible) Show();
            Activate();
            WindowHints.Activate(WindowHints.Xid(this));
            _input.Focus();
            UpdateSend();
        });
    }

    public void ExitTypingMode(bool restoreFocus)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            var prev = _previousWindow;
            _previousWindow = 0;
            if (_typing)
            {
                _typing = false;
                WindowHints.TakeKeyboard(this, false);
                _input.Text = string.Empty;
                SyncCore();
            }
            if (restoreFocus && prev != 0) WindowHints.Activate(prev);
        });
    }

    /// <summary>Closes the text bar, and is done once the app the user was in has had time to take the keyboard back.</summary>
    public async Task LeaveTypingAsync()
    {
        if (_disposed || !_typing) return;
        ExitTypingMode(restoreFocus: true);
        // The front app is remembered for a moment.
        await Task.Delay(250).ConfigureAwait(false);
    }

    public void ToggleTypingMode()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_typing) ExitTypingMode(restoreFocus: true);
            else EnterTypingMode();
        });
    }

    public void RecordCommandHistory(string cmd)
    {
        string trimmed = (cmd ?? string.Empty).Trim();
        _state.NoteStatusTarget(trimmed);
        if (trimmed.Length == 0 || PrivacyRedactor.ContainsSecret(trimmed)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_history.Count == 0 || _history[^1] != trimmed)
            {
                _history.Add(trimmed);
                if (_history.Count > MaxHistory) _history.RemoveRange(0, _history.Count - MaxHistory);
            }
        });
    }

    private void UpdateSend() => _send.IsEnabled = !string.IsNullOrWhiteSpace(_input.Text);

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                SubmitCurrentInput();
                break;
            case Key.Escape:
                e.Handled = true;
                ExitTypingMode(restoreFocus: true);
                break;
            case Key.Up:
                e.Handled = true;
                if (_history.Count == 0) break;
                if (_historyIndex is { } idx) _historyIndex = Math.Max(0, idx - 1);
                else
                {
                    _draftBeforeHistory = _input.Text ?? string.Empty;
                    _historyIndex = _history.Count - 1;
                }
                SetInput(_history[_historyIndex.Value]);
                break;
            case Key.Down:
                e.Handled = true;
                if (_historyIndex is not { } i) break;
                if (i + 1 < _history.Count)
                {
                    _historyIndex = i + 1;
                    SetInput(_history[i + 1]);
                }
                else
                {
                    _historyIndex = null;
                    SetInput(_draftBeforeHistory);
                }
                break;
        }
    }

    private void SetInput(string text)
    {
        _input.Text = text;
        _input.CaretIndex = text.Length;
    }

    private void SubmitCurrentInput()
    {
        string cmd = (_input.Text ?? string.Empty).Trim();
        // A card can be open without a task, and then it is what the words are for.
        bool steering = _hasRunningTask() || _state.PendingConfirmation is not null;
        var prev = _previousWindow;
        ExitTypingMode(restoreFocus: false);
        if (prev != 0) WindowHints.Activate(prev);
        if (cmd.Length == 0) return;
        RecordCommandHistory(cmd);
        if (steering && _state.PendingConfirmation is null)
        {
            _onSteer(cmd);
            return;
        }
        // Let the previous window take focus back before the first action runs, or the message goes.
        DispatcherTimer.RunOnce(() =>
        {
            if (_disposed) return;
            if (steering) _onSteer(cmd);
            else _onSubmit(cmd);
        }, TimeSpan.FromMilliseconds(120));
    }

    private void SwitchTypingToVoice()
    {
        var prev = _previousWindow;
        ExitTypingMode(restoreFocus: false);
        if (prev != 0) WindowHints.Activate(prev);
        _onVoiceTap();
    }

    /// <summary>A click right as the card appears is ignored, so a stray click never approves a risky action.</summary>
    private void AllowIfReady(Action? first = null)
    {
        if (!IsConfirmReady) return;
        first?.Invoke();
        _onResolveConfirmation(true);
    }

    /// <summary>Buttons side by side, all equally wide.</summary>
    internal static Grid ConfirmButtons(params Button[] buttons)
    {
        var grid = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 18, 0, 0) };
        for (int i = 0; i < buttons.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            Grid.SetColumn(buttons[i], i);
            grid.Children.Add(buttons[i]);
        }
        return grid;
    }

    internal static Button ConfirmButton(string label, string fill, Action onClick, bool isSmall = false)
    {
        var button = UiKit.Button(label, onClick);
        button.Background = UiKit.Hex(fill);
        // The theme turns every button grey under the mouse: the blue one stays the one that goes on.
        var under = UiKit.Lighter(fill);
        foreach (string state in new[] { "PointerOver", "Pressed" }) (button.Resources[$"ButtonBackground{state}"], button.Resources[$"ButtonForeground{state}"]) = (under, UiKit.White);
        button.FontSize = isSmall ? 12 : 14;
        button.FontWeight = FontWeight.SemiBold;
        button.Height = isSmall ? 26 : 38;
        button.CornerRadius = new CornerRadius(isSmall ? 13 : 19);
        if (isSmall) button.Padding = new Thickness(11, 0);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        return button;
    }

    // ---------------- dodge ----------------

    /// <summary>Hides the bar while Benson clicks right where it sits, and refuses clicks on the confirmation card.</summary>
    public async Task<T> WithTemporaryDodgeAsync<T>(PointD globalPoint, Func<Task<T>> action)
    {
        if (_disposed) return await action().ConfigureAwait(false);
        var (blocked, dodged) = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_typing && _state.PendingConfirmation is null) return (false, false);
            var rect = ScreenRect();
            if (_state.PendingConfirmation is not null)
                return (rect is { } r && r.InsetBy(-12, -12).Contains(globalPoint), false);
            if (rect is not { } frame || !frame.InsetBy(-36, -36).Contains(globalPoint)) return (false, false);
            if (_dodgeDepth++ == 0) Hide();
            return (false, true);
        });
        if (blocked) throw new InvalidOperationException("Blocked click on active confirmation dialog");
        if (!dodged) return await action().ConfigureAwait(false);
        try
        {
            await Task.Delay(40).ConfigureAwait(false);
            return await action().ConfigureAwait(false);
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_dodgeDepth > 0) _dodgeDepth--;
                if (_dodgeDepth == 0) SyncCore();
            });
        }
    }

    public void HideImmediately()
    {
        Dispatcher.UIThread.Post(() =>
        {
            _hideTimer.Stop();
            _typing = false;
            if (IsVisible) Hide();
        });
    }

    public void DisposeBar()
    {
        _disposed = true;
        _state.PropertyChanged -= OnStateChanged;
        _state.VoiceMeter.PropertyChanged -= OnVoiceMeter;
        _state.LiveCaption.Changed -= OnHeardWords;
        _state.Draft.Changed -= OnDraftChanged;
        if (_toDos is { } list) list.Changed -= SyncNow;
        _hideTimer.Stop();
        _repaint.Stop();
        _undoLineTimer.Stop();
        _followTimer.Stop();
        try { Close(); } catch { }
    }
}
