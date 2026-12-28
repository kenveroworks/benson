using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Windows.Audio;
using Benson.Windows.UI.Liquid;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfInterop = System.Windows.Interop;
using WpfMedia = System.Windows.Media;
using WpfThreading = System.Windows.Threading;
using Point = System.Windows.Point;

namespace Benson.Windows.UI;

/// <summary>
/// Native WPF Liquid Glass Corner shell for Benson on Windows: a transparent, topmost, click-through-except-the-pill
/// 540×600 window that draws the Liquid Glass capsule / Working Orb / Ready pill with the OG spring physics and the
/// alive Benson pointer, and hosts the real native SettingsWindow / OnboardingWindow / UpdateQuestionWindow.
/// </summary>
public sealed partial class LiquidGlassCornerWindow : Wpf.Window, IDisposable
{
    private const int WmNcHitTest = 0x0084;
    private const int HtTransparent = -1;
    private const int HtClient = 1;
    private const int MaxHistoryCount = 30;

    // ── Dependencies (same 28 parameters as the reference window) ───────────
    private readonly AppState _state;
    private readonly ISecretStore _secrets;
    private readonly JarvisMemoryStore _memory;
    private readonly ISystemToolsEngine _tools;
    private readonly ITtsPlayer _tts;
    private readonly IScreenVisionEngine _vision;
    private readonly GuideModeController _guide;
    private readonly WindowsAudioInputDevices _audioDevices;
    private readonly Func<bool> _hasRunningTask;
    private readonly Func<bool> _isEarlybirdAvailable;
    private readonly Func<string?> _getMicFailureDetail;
    private readonly Action _onEmergencyStop;
    private readonly Action _onStopRecording;
    private readonly Action _onUndoLastTask;
    private readonly Action<string?> _onFocusPipTab;
    private readonly Action<bool> _onResolveConfirmation;
    private readonly Action _onResumeFromPause;
    private readonly Action<string> _onSubmitCommand;
    private readonly Action<string> _onSteerCommand;
    private readonly Action _onVoiceTap;
    private readonly Action<bool> _onToggleWakeListening;
    private readonly Action _onNewSession;
    private readonly Func<Task> _onDownloadParakeet;
    private readonly Func<Task> _onRemoveParakeet;
    private readonly Func<Task> _onDownloadSileroVad;
    private readonly Action _onRefreshPermissions;
    private readonly Action _onRetryMicrophone;
    private readonly Action _onQuit;

    // ── Owned objects ───────────────────────────────────────────────────────
    private readonly LiquidUiController _controller;
    private readonly SettingsWindow _settings;
    private OnboardingWindow? _onboarding;
    private UpdateQuestionWindow? _updateQuestion;
    private readonly LiquidSurface _surface;
    private readonly WpfControls.TextBox _inputBox;
    private IntPtr _hwnd;
    private WpfInterop.HwndSource? _source;

    // ── Window / interaction state ──────────────────────────────────────────
    private bool _disposed;
    private bool _typingMode;
    private bool _userDismissed;
    private bool _capsuleDismissed;
    private bool _forceReadyPill;
    private bool _suppressDeactivate;
    private IntPtr _previousHwnd;
    private int _dodgeDepth;
    private double _dodgeLeft;
    private double _dodgeTop;
    private LiquidSnapshot _snapshot = new();
    private string _attentionSignature = "";
    private bool _topCenter = true;

    // ── Animation state ─────────────────────────────────────────────────────
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastFrameMs;
    private bool _loopRunning;
    private readonly BensonPointerAnimator _animator = new();
    private readonly Spring2 _center;
    private readonly Spring2 _half;
    private readonly Spring _radius;
    private readonly Spring _opacity;
    private readonly Spring _contentFade;
    private readonly Spring _tintR;
    private readonly Spring _tintG;
    private readonly Spring _tintB;
    private readonly Spring _tintStr;
    private LiquidUiMode _mode = LiquidUiMode.Hidden;
    private double _workingGraceUntilMs;
    private double _happyUntilMs;

    // ── Content state ───────────────────────────────────────────────────────
    private bool _showFullChat;
    private bool _showConfirmDetail;
    private string _lastConfirmTitle = "";
    private double _chatScrollOffset;
    private double _detailScrollOffset;
    private readonly List<string> _cmdHistory = [];
    private int? _historyIndex;
    private string _historyDraft = "";
    private bool _suppressTextChanged;
    private string? _hoverId;
    private Point _mousePos;
    private double _pixelsPerDip = 1.0;
    private int _layoutVersion;
    private string _layoutKey = "";
    private FrameLayout? _frameLayout;

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    public LiquidGlassCornerWindow(
        AppState state,
        ISecretStore secrets,
        JarvisMemoryStore memory,
        VoiceShortcutStore shortcuts,
        ISystemToolsEngine tools,
        ITtsPlayer tts,
        IScreenVisionEngine vision,
        GuideModeController guide,
        WindowsAudioInputDevices audioDevices,
        Func<bool> hasRunningTask,
        Func<bool> isEarlybirdAvailable,
        Func<string?> getMicFailureDetail,
        Action onEmergencyStop,
        Action onStopRecording,
        Action onUndoLastTask,
        Action<string?> onFocusPipTab,
        Action<bool> onResolveConfirmation,
        Action onResumeFromPause,
        Action<string> onSubmitCommand,
        Action<string> onSteerCommand,
        Action onVoiceTap,
        Action<bool> onToggleWakeListening,
        Action onNewSession,
        Func<Task> onDownloadParakeet,
        Func<Task> onRemoveParakeet,
        Func<Task> onDownloadSileroVad,
        Action onRefreshPermissions,
        Action onRetryMicrophone,
        Action onQuit)
    {
        _state = state;
        _secrets = secrets;
        _memory = memory;
        _tools = tools;
        _tts = tts;
        _vision = vision;
        _guide = guide;
        _audioDevices = audioDevices;
        _hasRunningTask = hasRunningTask;
        _isEarlybirdAvailable = isEarlybirdAvailable;
        _getMicFailureDetail = getMicFailureDetail;
        _onEmergencyStop = onEmergencyStop;
        _onStopRecording = onStopRecording;
        _onUndoLastTask = onUndoLastTask;
        _onFocusPipTab = onFocusPipTab;
        _onResolveConfirmation = onResolveConfirmation;
        _onResumeFromPause = onResumeFromPause;
        _onSubmitCommand = onSubmitCommand;
        _onSteerCommand = onSteerCommand;
        _onVoiceTap = onVoiceTap;
        _onToggleWakeListening = onToggleWakeListening;
        _onNewSession = onNewSession;
        _onDownloadParakeet = onDownloadParakeet;
        _onRemoveParakeet = onRemoveParakeet;
        _onDownloadSileroVad = onDownloadSileroVad;
        _onRefreshPermissions = onRefreshPermissions;
        _onRetryMicrophone = onRetryMicrophone;
        _onQuit = onQuit;

        _topCenter = state.LiquidUiTopCenter;
        _center = new Spring2(0, 0, LiquidSpec.CenterStiffness, LiquidSpec.CenterDamping);
        _half = new Spring2(0, 0, LiquidSpec.HalfStiffness, LiquidSpec.HalfDamping);
        _radius = new Spring(8, LiquidSpec.RadiusStiffness, LiquidSpec.RadiusDamping);
        _opacity = new Spring(0, LiquidSpec.OpacityStiffness, LiquidSpec.OpacityDamping);
        _contentFade = new Spring(1, 300, 26);
        _tintR = new Spring(1, 140, 20);
        _tintG = new Spring(1, 140, 20);
        _tintB = new Spring(1, 140, 20);
        _tintStr = new Spring(0, 140, 20);
        ResetSpringsToHiddenRest();

        Title = "Benson";
        Width = LiquidSpec.WindowWidth;
        Height = LiquidSpec.WindowHeight;
        WindowStartupLocation = Wpf.WindowStartupLocation.Manual;
        WindowStyle = Wpf.WindowStyle.None;
        AllowsTransparency = true;
        Background = WpfHelpers.TransparentBrush;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = Wpf.ResizeMode.NoResize;
        ShowActivated = false;
        Focusable = false;

        _controller = new LiquidUiController(
            state, secrets, memory, tools, tts, vision, guide, audioDevices,
            hasRunningTask, isEarlybirdAvailable, getMicFailureDetail,
            onEmergencyStop, onStopRecording, onUndoLastTask, onFocusPipTab,
            onResolveConfirmation, onResumeFromPause, onSubmitCommand, onSteerCommand,
            onVoiceTap, onToggleWakeListening, onNewSession,
            onDownloadParakeet, onRemoveParakeet, onDownloadSileroVad,
            onRefreshPermissions, onRetryMicrophone, onQuit);
        _controller.Changed += OnControllerChanged;
        _snapshot = _controller.Snapshot ?? new LiquidSnapshot();

        _settings = new SettingsWindow(
            state,
            secrets,
            memory,
            shortcuts,
            tools,
            tts,
            vision,
            isEarlybirdAvailable: isEarlybirdAvailable,
            onOpenCommandBar: () => EnterTypingMode(),
            onToggleWakeListening: onToggleWakeListening,
            onNewSession: onNewSession,
            onDownloadParakeet: () => _ = onDownloadParakeet(),
            onRemoveParakeet: () => _ = onRemoveParakeet(),
            onDownloadSileroVad: () => _ = onDownloadSileroVad(),
            onRefreshPermissions: onRefreshPermissions,
            onQuit: onQuit,
            onRerunSetup: () => ShowOnboarding(0),
            audioInputDevices: audioDevices,
            getMicFailureDetail: getMicFailureDetail,
            onRetryMicrophone: onRetryMicrophone);

        var canvas = new WpfControls.Canvas
        {
            Width = LiquidSpec.WindowWidth,
            Height = LiquidSpec.WindowHeight,
            Background = WpfHelpers.TransparentBrush,
            ClipToBounds = false
        };
        _surface = new LiquidSurface(this)
        {
            Width = LiquidSpec.WindowWidth,
            Height = LiquidSpec.WindowHeight
        };
        WpfControls.Canvas.SetLeft(_surface, 0);
        WpfControls.Canvas.SetTop(_surface, 0);
        _inputBox = CreateInputBox();
        canvas.Children.Add(_surface);
        canvas.Children.Add(_inputBox);
        Content = canvas;

        _surface.MouseMove += OnSurfaceMouseMove;
        _surface.MouseLeave += OnSurfaceMouseLeave;
        _surface.MouseLeftButtonDown += OnSurfaceMouseLeftButtonDown;
        _surface.MouseWheel += OnSurfaceMouseWheel;

        Closing += OnWindowClosing;
        Deactivated += OnWindowDeactivated;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        SourceInitialized += OnSourceInitialized;

        PositionBottomLeft();
        WpfHelpers.EnsureWindowHandle(this);
        WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: true);
        AttachHook();

        RefreshFromController();
    }

    // ───────────────────────────── Public API ─────────────────────────────

    public Action? OnRestartToUpdate
    {
        get => _settings.OnRestartToUpdate;
        set => _settings.OnRestartToUpdate = value;
    }

    public bool IsTypingMode => _typingMode;
    public bool IsSettingsVisible => _settings.IsVisible;
    public bool IsSettingsInUse => _settings.IsInUse;
    public bool IsOnboardingOpen => _onboarding is not null;
    public bool IsUpdateQuestionOpen => _updateQuestion is not null;

    /// <summary>(Re)positions the 540×600 window for the current mode (top-center droplet or bottom-left corner).</summary>
    public void PositionBottomLeft()
    {
        RunOnUi(() =>
        {
            if (_disposed || _dodgeDepth > 0) return;
            var primary = WpfHelpers.GetPrimaryScreenInfo();
            var wa = primary.DipWorkArea;
            if (wa.Width <= 0 || wa.Height <= 0) wa = primary.DipBounds;
            bool topCenter = _state.LiquidUiTopCenter;
            double w = LiquidSpec.WindowWidth;
            double h = LiquidSpec.WindowHeight;
            Left = topCenter ? wa.X + (wa.Width - w) / 2 : wa.X;
            Top = topCenter ? wa.Y : wa.Y + wa.Height - h;
            Width = w;
            Height = h;
        });
    }

    /// <summary>Rebuilds the snapshot from AppState and repaints.</summary>
    public void SyncNow()
    {
        RunOnUi(() =>
        {
            if (_disposed) return;
            _controller.Refresh();
            RefreshFromController();
        });
    }

    public void RefreshMicStatus()
    {
        RunOnUi(() =>
        {
            if (!_disposed) _controller.RefreshMicStatus();
        });
    }

    /// <summary>Shows the capsule, activates the window and focuses the text input reliably.</summary>
    public void EnterTypingMode()
    {
        RunOnUi(() =>
        {
            if (_disposed) return;
            var own = _hwnd;
            var fg = WpfHelpers.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != own) _previousHwnd = fg;

            _typingMode = true;
            _userDismissed = false;
            _capsuleDismissed = false;
            _forceReadyPill = false;
            _suppressDeactivate = true;
            try
            {
                Focusable = true;
                WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: false);
                Topmost = true;
                UpdateTargets();
                Activate();
                FocusInputHard();
            }
            finally
            {
                Dispatcher.BeginInvoke(WpfThreading.DispatcherPriority.Input, new Action(() =>
                {
                    _suppressDeactivate = false;
                    if (!_disposed && _typingMode && IsVisible)
                        FocusInputHard();
                }));
            }
        });
    }

    public void ExitTypingMode(bool restoreFocus)
    {
        RunOnUi(() =>
        {
            if (_disposed) return;
            if (!_typingMode)
            {
                if (restoreFocus && _previousHwnd != IntPtr.Zero)
                {
                    var target = _previousHwnd;
                    _previousHwnd = IntPtr.Zero;
                    WpfHelpers.SetForegroundWindow(target);
                }
                return;
            }

            _typingMode = false;
            if (!HasUrgentCapsuleContent(_snapshot))
            {
                _capsuleDismissed = true;
                _forceReadyPill = false;
                _userDismissed = !_snapshot.AlwaysShowCommandBar;
            }
            var prev = _previousHwnd;
            _previousHwnd = IntPtr.Zero;
            _suppressDeactivate = true;
            try
            {
                ReleaseTypingFocus();
            }
            finally
            {
                _suppressDeactivate = false;
            }
            if (restoreFocus && prev != IntPtr.Zero) WpfHelpers.SetForegroundWindow(prev);
            InvalidateLayout();
            UpdateTargets();
        });
    }

    public async Task LeaveTypingAsync()
    {
        if (_disposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        bool wasTyping = await Dispatcher.InvokeAsync(() =>
        {
            bool t = _typingMode;
            if (t) ExitTypingMode(restoreFocus: true);
            return t;
        });
        if (wasTyping) await Task.Delay(120).ConfigureAwait(false);
    }

    public void ToggleTypingMode()
    {
        RunOnUi(() =>
        {
            if (_disposed) return;
            if (_typingMode) ExitTypingMode(restoreFocus: true);
            else EnterTypingMode();
        });
    }

    public void ShowSettings() => RunOnUi(() => { if (!_disposed) _settings.ShowWindow(); });

    public void HideSettings() => RunOnUi(() => { if (!_disposed) _settings.HideWindow(); });

    public void ToggleSettings() => RunOnUi(() => { if (!_disposed) _settings.ToggleWindow(); });

    public void ShowOnboarding(int startStep = 0)
    {
        RunOnUi(() =>
        {
            if (_disposed) return;
            _settings.HideWindow();
            try { _onboarding?.Close(); } catch { }
            var win = new OnboardingWindow(
                _state,
                _secrets,
                onDownloadParakeet: _onDownloadParakeet,
                onDownloadSileroVad: _onDownloadSileroVad,
                onRefreshPermissions: _onRefreshPermissions,
                startStep: Math.Clamp(startStep, 0, 4));
            win.Closed += (_, _) =>
            {
                if (ReferenceEquals(_onboarding, win)) _onboarding = null;
            };
            _onboarding = win;
            win.Show();
            win.Activate();
        });
    }

    public void ShowUpdateQuestion()
    {
        RunOnUi(() =>
        {
            if (_disposed) return;
            if (_updateQuestion is not null)
            {
                try { _updateQuestion.Activate(); } catch { }
                return;
            }
            var win = new UpdateQuestionWindow(_state);
            win.Closed += (_, _) =>
            {
                if (ReferenceEquals(_updateQuestion, win)) _updateQuestion = null;
            };
            _updateQuestion = win;
            win.Show();
        });
    }

    public void RecordCommandHistory(string command)
    {
        var trimmed = (command ?? string.Empty).Trim();
        if (trimmed.Length == 0 || PrivacyRedactor.ContainsSecret(trimmed)) return;
        RunOnUi(() =>
        {
            if (_disposed) return;
            PushHistory(trimmed);
            _controller.RecordCommandHistory(trimmed);
        });
    }

    public void HideImmediately()
    {
        RunOnUi(() =>
        {
            if (_disposed) return;
            _typingMode = false;
            _userDismissed = false;
            _capsuleDismissed = false;
            _forceReadyPill = false;
            _previousHwnd = IntPtr.Zero;
            StopLoop();
            ResetSpringsToHiddenRest();
            _mode = LiquidUiMode.Hidden;
            InvalidateLayout();
            ReleaseTypingFocus();
            if (_inputBox.Visibility != Wpf.Visibility.Collapsed) _inputBox.Visibility = Wpf.Visibility.Collapsed;
            if (IsVisible) Hide();
        });
    }

    /// <summary>
    /// Runs <paramref name="action"/> while the pill does not cover <paramref name="globalPoint"/> (physical screen px):
    /// slides the window away when the point lies inside the pill, then slides it back.
    /// </summary>
    public async Task<T> WithTemporaryDodgeAsync<T>(PointD globalPoint, Func<Task<T>> action)
    {
        if (_disposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return await action().ConfigureAwait(false);

        (bool blocked, bool dodged) = await Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return (false, false);
            if (_typingMode && _state.PendingConfirmation is null) return (false, false);

            double scale = WpfHelpers.GetDpiScale(this);
            var frame = WpfHelpers.GetWindowPhysicalBounds(this);

            if (_state.PendingConfirmation is not null)
            {
                if (IsVisible && frame.InsetBy(-12 * scale, -12 * scale).Contains(globalPoint))
                    return (true, false);
                return (false, false);
            }

            if (!IsVisible || _mode == LiquidUiMode.Hidden) return (false, false);

            var pill = GetPillScreenRectPhysical(scale);
            if (!pill.InsetBy(-24 * scale, -24 * scale).Contains(globalPoint))
                return (false, false);

            if (_dodgeDepth == 0)
            {
                _dodgeLeft = Left;
                _dodgeTop = Top;
                double margin = 16 * scale;
                double pillCenterY = pill.Y + pill.Height / 2;
                double shiftPx = globalPoint.Y < pillCenterY
                    ? (pill.Y + pill.Height + margin) - globalPoint.Y
                    : -((globalPoint.Y - pill.Y) + margin);
                Top = _dodgeTop + shiftPx / scale;
            }
            _dodgeDepth++;
            return (false, true);
        });

        if (blocked) throw new InvalidOperationException("Blocked click on active confirmation dialog");
        if (!dodged) return await action().ConfigureAwait(false);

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
                        Left = _dodgeLeft;
                        Top = _dodgeTop;
                        Topmost = true;
                    }
                });
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopLoop();
        try { _controller.Changed -= OnControllerChanged; } catch { }
        try { _controller.Dispose(); } catch { }
        try { _settings.Dispose(); } catch { }
        try { _onboarding?.Close(); } catch { }
        try { _updateQuestion?.Close(); } catch { }
        void CloseWindow()
        {
            try { if (IsVisible) Close(); } catch { }
        }
        try
        {
            if (Dispatcher.CheckAccess()) CloseWindow();
            else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(new Action(CloseWindow));
        }
        catch { }
    }

    // ───────────────────────────── Controller sync ─────────────────────────────

    private void OnControllerChanged()
    {
        if (_disposed) return;
        if (Dispatcher.CheckAccess()) RefreshFromController();
        else Dispatcher.BeginInvoke(new Action(RefreshFromController));
    }

    private void RefreshFromController()
    {
        if (_disposed) return;
        var s = _controller.Snapshot ?? new LiquidSnapshot();
        _snapshot = s;

        string sig = AttentionSignature(s);
        if (sig != _attentionSignature)
        {
            _attentionSignature = sig;
            _userDismissed = false;
            _capsuleDismissed = false;
            _forceReadyPill = false;
        }

        if (s.LiquidUiTopCenter != _topCenter)
        {
            _topCenter = s.LiquidUiTopCenter;
            PositionBottomLeft();
        }

        if (s.PendingConfirmation is { } pending)
        {
            if (pending.Title != _lastConfirmTitle)
            {
                _lastConfirmTitle = pending.Title;
                _showConfirmDetail = false;
                _detailScrollOffset = 0;
            }
        }
        else
        {
            _lastConfirmTitle = "";
            _showConfirmDetail = false;
            _detailScrollOffset = 0;
        }

        UpdateTintTargets(s);
        InvalidateLayout();
        UpdateTargets();
    }

    private static string AttentionSignature(LiquidSnapshot s)
    {
        var sb = new StringBuilder(128);
        sb.Append(s.Phase).Append('|')
            .Append(s.HasRunningTask).Append('|')
            .Append(s.PendingConfirmation?.Title ?? string.Empty).Append('|')
            .Append(s.ErrorPillLabel ?? string.Empty).Append('|')
            .Append(s.PausedByUserTakeover).Append('|')
            .Append(s.GuideActive).Append('|')
            .Append(s.IsReplyStreaming).Append('|')
            .Append(s.ReplyText ?? string.Empty).Append('|')
            .Append(s.ReplyActionLabel ?? string.Empty).Append('|')
            .Append(s.CanUndoLastTask).Append('|')
            .Append(s.IsScreenRecording).Append('|')
            .Append(s.ScreenRecordingCountdown?.ToString(CultureInfo.InvariantCulture) ?? string.Empty).Append('|')
            .Append(s.SessionTurnCount).Append('|')
            .Append(s.ChatLog?.Count ?? 0).Append('|')
            .Append(s.IsSessionAwake).Append('|')
            .Append(s.IsWakeListeningEnabled).Append('|')
            .Append(s.AlwaysShowCommandBar);
        return sb.ToString();
    }

    private void UpdateTintTargets(LiquidSnapshot s)
    {
        string phase = s.Phase ?? "Sleeping";
        bool hasConfirm = s.PendingConfirmation is not null;
        bool paused = s.PausedByUserTakeover || phase == "Paused";
        bool err = phase == "Error" || (!string.IsNullOrEmpty(s.ErrorPillLabel) && phase == "Sleeping");
        double r = 1, g = 1, b = 1, str = 0;
        if (err) { r = 1.0; g = 0.35; b = 0.37; str = 0.65; }
        else if (hasConfirm || paused) { r = 1.0; g = 0.7; b = 0.25; str = 0.52; }
        else if (phase is "Listening" or "Thinking" or "Acting") { r = 1; g = 1; b = 1; str = 0.22; }
        _tintR.To(r, 140, 20);
        _tintG.To(g, 140, 20);
        _tintB.To(b, 140, 20);
        _tintStr.To(str, 140, 20);
    }

    private static bool HasUrgentCapsuleContent(LiquidSnapshot s)
    {
        bool pending = s.PendingConfirmation is not null;
        bool isError = s.Phase == "Error" || (!string.IsNullOrEmpty(s.ErrorPillLabel) && s.Phase == "Sleeping");
        bool isPaused = !s.IsScreenRecording && !pending && (s.Phase == "Paused" || s.PausedByUserTakeover);
        bool isRec = s.IsScreenRecording || (s.ScreenRecordingCountdown ?? 0) > 0;
        bool isUndo = !pending && !isError && !isPaused && !isRec && s.CanUndoLastTask && !s.HasRunningTask;
        bool hasReplyAction = !pending && !string.IsNullOrEmpty(s.ReplyActionLabel);
        return pending || isError || isPaused || isRec || isUndo || s.GuideActive || hasReplyAction;
    }

    private LiquidUiMode ComputeTargetMode(LiquidSnapshot s)
    {
        if (HasUrgentCapsuleContent(s)) return LiquidUiMode.Capsule;
        if (_typingMode) return LiquidUiMode.Capsule;

        string liveReply = (s.ReplyText ?? string.Empty).Trim();
        if (liveReply == "Started a new session.") liveReply = string.Empty;
        double nowMs = _clock.Elapsed.TotalMilliseconds;
        bool isWorking = s.HasRunningTask || s.Phase is "Thinking" or "Acting" || nowMs < _workingGraceUntilMs;

        if (s.IsReplyStreaming && !_capsuleDismissed) return LiquidUiMode.Capsule;
        if (liveReply.Length > 0 && !isWorking && !_capsuleDismissed) return LiquidUiMode.Capsule;
        if (s.Phase == "Listening" && s.IsSessionAwake) return LiquidUiMode.Capsule;
        if (isWorking) return LiquidUiMode.Orb;
        if (_userDismissed) return LiquidUiMode.Hidden;
        if (_forceReadyPill) return LiquidUiMode.ReadyPill;
        if (s.AlwaysShowCommandBar) return LiquidUiMode.ReadyPill;
        // Only show ReadyPill when AlwaysShowCommandBar is explicitly enabled
        return LiquidUiMode.Hidden;
    }

    private void UpdateTargets()
    {
        if (_disposed) return;
        var s = _snapshot;
        var target = ComputeTargetMode(s);
        bool modeChanged = target != _mode;
        var prev = _mode;

        if (modeChanged)
        {
            _mode = target;
            if (target == LiquidUiMode.Hidden)
            {
                var tuning = LiquidSpec.TransitionFor(LiquidUiMode.Hidden, _topCenter);
                _opacity.To(0, tuning.Stiffness, tuning.Damping);
                _contentFade.To(0, tuning.Stiffness, tuning.Damping);
                if (_topCenter)
                {
                    _center.To(LiquidSpec.TopCenterX, -6, tuning.Stiffness, tuning.Damping);
                    _half.To(0, 0, tuning.Stiffness, tuning.Damping);
                    _radius.To(8, tuning.Stiffness, tuning.Damping);
                }
                else
                {
                    _center.To(0, LiquidSpec.WindowHeight, tuning.Stiffness, tuning.Damping);
                    _half.To(0, 0, tuning.Stiffness, tuning.Damping);
                    _radius.To(8, tuning.Stiffness, tuning.Damping);
                }
            }
            else
            {
                if (prev == LiquidUiMode.Hidden)
                {
                    if (_opacity.Value < 0.05 && _half.X.Value < 1.0 && _half.Y.Value < 1.0)
                        SeedFromEdge();
                    _contentFade.Set(1);
                }
                else
                {
                    _contentFade.Set(0);
                    _contentFade.To(1, 300, 26);
                }
                _opacity.To(1, LiquidSpec.OpacityStiffness, LiquidSpec.OpacityDamping);
            }
        }

        if (_mode != LiquidUiMode.Hidden)
        {
            var tuning = LiquidSpec.TransitionFor(_mode, _topCenter);
            double halfW, halfH, radius, cx, cy;
            switch (_mode)
            {
                case LiquidUiMode.Capsule:
                {
                    halfW = LiquidSpec.CapsuleWidth / 2;
                    double targetH = MeasureCapsuleTargetHeight();
                    halfH = targetH / 2;
                    radius = LiquidSpec.CapsuleRadiusFor(targetH);
                    cx = _topCenter ? LiquidSpec.TopCenterX : LiquidSpec.CornerCapsuleCenterX;
                    cy = _topCenter
                        ? LiquidSpec.TopDropMargin + halfH
                        : LiquidSpec.WindowHeight - LiquidSpec.CornerCapsuleBottomMargin - halfH;
                    break;
                }
                case LiquidUiMode.ReadyPill:
                    halfW = LiquidSpec.ReadyPillWidth / 2;
                    halfH = LiquidSpec.ReadyPillHeight / 2;
                    radius = LiquidSpec.ReadyPillRadius;
                    cx = _topCenter ? LiquidSpec.TopCenterX : LiquidSpec.CornerReadyPillCenterX;
                    cy = _topCenter ? LiquidSpec.TopDropMargin + halfH : LiquidSpec.CornerReadyPillCenterY;
                    break;
                default:
                    halfW = LiquidSpec.OrbRadius;
                    halfH = LiquidSpec.OrbRadius;
                    radius = LiquidSpec.OrbRadius;
                    cx = _topCenter ? LiquidSpec.TopCenterX : LiquidSpec.CornerOrbCenterX;
                    cy = _topCenter ? LiquidSpec.TopDropMargin + LiquidSpec.OrbRadius : LiquidSpec.CornerOrbCenterY;
                    break;
            }

            if (modeChanged)
            {
                _center.To(cx, cy, tuning.Stiffness, tuning.Damping);
                _half.To(halfW, halfH, tuning.Stiffness, tuning.Damping);
                _radius.To(radius, tuning.Stiffness, tuning.Damping);
            }
            else
            {
                _center.To(cx, cy, LiquidSpec.CenterStiffness, LiquidSpec.CenterDamping);
                _half.To(halfW, halfH, LiquidSpec.HalfStiffness, LiquidSpec.HalfDamping);
                _radius.To(radius, LiquidSpec.RadiusStiffness, LiquidSpec.RadiusDamping);
            }
            EnsureShown();
        }
        else if (!IsVisible)
        {
            StopLoop();
        }

        UpdateInputBox();
        _surface?.InvalidateVisual();
    }

    // ───────────────────────────── Render loop ─────────────────────────────

    private void EnsureShown()
    {
        if (_disposed) return;
        if (!IsVisible)
        {
            if (_dodgeDepth > 0) return;
            PositionBottomLeft();
            Show();
            Topmost = true;
        }
        StartLoop();
    }

    private void StartLoop()
    {
        if (_loopRunning || _disposed) return;
        _loopRunning = true;
        _lastFrameMs = _clock.Elapsed.TotalMilliseconds;
        WpfMedia.CompositionTarget.Rendering += OnRendering;
    }

    private void StopLoop()
    {
        if (!_loopRunning) return;
        _loopRunning = false;
        WpfMedia.CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            StopLoop();
            return;
        }

        double nowMs = _clock.Elapsed.TotalMilliseconds;
        double dt = Math.Min(0.04, Math.Max(0.001, (nowMs - _lastFrameMs) / 1000.0));
        _lastFrameMs = nowMs;

        _center.Step(dt);
        _half.Step(dt);
        _radius.Step(dt);
        _opacity.Step(dt);
        _contentFade.Step(dt);
        _tintR.Step(dt);
        _tintG.Step(dt);
        _tintB.Step(dt);
        _tintStr.Step(dt);

        _animator.VoiceLevel = _snapshot.VoiceLevel;
        _animator.SetMode(ResolveMarkMode(_snapshot), nowMs);
        _animator.Step(nowMs, dt);

        if (_workingGraceUntilMs > 0 && nowMs >= _workingGraceUntilMs)
        {
            _workingGraceUntilMs = 0;
            UpdateTargets();
        }

        UpdateInputBox();
        _surface.InvalidateVisual();

        if (_mode == LiquidUiMode.Hidden
            && _opacity.Value < 0.02
            && _half.X.Value < 0.6
            && _half.Y.Value < 0.6
            && _dodgeDepth == 0)
        {
            FinishHide();
        }
    }

    private void FinishHide()
    {
        StopLoop();
        ResetSpringsToHiddenRest();
        InvalidateLayout();
        if (_inputBox.Visibility != Wpf.Visibility.Collapsed) _inputBox.Visibility = Wpf.Visibility.Collapsed;
        if (IsVisible && _dodgeDepth == 0) Hide();
    }

    private void ResetSpringsToHiddenRest()
    {
        if (_topCenter)
        {
            _center.Set(LiquidSpec.TopCenterX, -18);
            _half.Set(_topCenter ? 148 : 0, _topCenter ? 20 : 0);
            _radius.Set(8);
        }
        else
        {
            _center.Set(0, LiquidSpec.WindowHeight);
            _half.Set(_topCenter ? 148 : 0, _topCenter ? 20 : 0);
            _radius.Set(8);
        }
        _opacity.Set(0);
        _contentFade.Set(1);
        _tintR.Set(1);
        _tintG.Set(1);
        _tintB.Set(1);
        _tintStr.Set(0);
    }

    private void SeedFromEdge()
    {
        if (_topCenter)
        {
            _center.Set(LiquidSpec.TopCenterX, -4);
            _half.Set(34, 10);
            _radius.Set(14);
        }
        else
        {
            _center.Set(18, LiquidSpec.WindowHeight - 18);
            _half.Set(18, 18);
            _radius.Set(18);
        }
        _opacity.Set(0);
        _contentFade.Set(1);
    }

    private MarkMode ResolveMarkMode(LiquidSnapshot s)
    {
        if (s.PendingConfirmation is not null) return MarkMode.Confirming;
        if (s.Phase == "Error" || (!string.IsNullOrEmpty(s.ErrorPillLabel) && s.Phase == "Sleeping")) return MarkMode.Error;
        if (s.PausedByUserTakeover || s.Phase == "Paused") return MarkMode.Paused;
        if (s.IsTtsSpeaking) return MarkMode.Speaking;
        if (s.Phase == "Listening") return MarkMode.Listening;
        if (s.Phase == "Thinking") return MarkMode.Thinking;
        if (s.Phase == "Acting") return MarkMode.Acting;
        if (_clock.Elapsed.TotalMilliseconds < _happyUntilMs) return MarkMode.Happy;
        if (_typingMode && (_inputBox?.Text ?? string.Empty).Trim().Length > 0) return MarkMode.Curious;
        if (s.IsSessionAwake) return MarkMode.Listening;
        if (_mode == LiquidUiMode.Orb) return MarkMode.Thinking;
        return MarkMode.Idle;
    }

    // ───────────────────────────── Window plumbing ─────────────────────────────

    private void OnSourceInitialized(object? sender, EventArgs e) => AttachHook();

    private void AttachHook()
    {
        if (_source is not null) return;
        _hwnd = new WpfInterop.WindowInteropHelper(this).Handle;
        if (_hwnd == IntPtr.Zero) return;
        _source = WpfInterop.HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmNcHitTest && !_disposed)
        {
            handled = true;
            if (!IsVisible || _mode == LiquidUiMode.Hidden || _opacity.Value < 0.05)
                return new IntPtr(HtTransparent);

            int sx = unchecked((short)((long)lParam & 0xFFFF));
            int sy = unchecked((short)(((long)lParam >> 16) & 0xFFFF));
            Point p;
            try
            {
                p = PointFromScreen(new Point(sx, sy));
            }
            catch
            {
                double scale = WpfHelpers.GetDpiScale(this);
                var frame = WpfHelpers.GetWindowPhysicalBounds(this);
                p = new Point((sx - frame.X) / scale, (sy - frame.Y) / scale);
            }
            var layout = GetFrameLayout();
            return layout.HitRect.Contains(p) ? new IntPtr(HtClient) : new IntPtr(HtTransparent);
        }
        return IntPtr.Zero;
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!_disposed) e.Cancel = true;
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_disposed || _suppressDeactivate) return;
        if (_typingMode) ExitTypingMode(restoreFocus: false);
    }

    protected override void OnDpiChanged(Wpf.DpiScale oldDpi, Wpf.DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_disposed) return;
        _pixelsPerDip = newDpi.PixelsPerDip > 0 ? newDpi.PixelsPerDip : 1.0;
        InvalidateLayout();
        PositionBottomLeft();
    }

    private void RunOnUi(Action action)
    {
        if (_disposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (Dispatcher.CheckAccess()) action();
        else Dispatcher.BeginInvoke(action);
    }

    private RectD GetPillScreenRectPhysical(double scale)
    {
        var frame = WpfHelpers.GetWindowPhysicalBounds(this);
        double cx = _center.X.Value;
        double cy = _center.Y.Value;
        double hx = Math.Max(0, _half.X.Value);
        double hy = Math.Max(0, _half.Y.Value);
        return new RectD(frame.X + (cx - hx) * scale, frame.Y + (cy - hy) * scale, hx * 2 * scale, hy * 2 * scale);
    }
}
