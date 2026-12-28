using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Windows.Audio;
using Wpf = System.Windows;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.UI.Liquid;

/// <summary>
/// Non-visual state and action bridge for the native Liquid Glass UI.
/// Ports the pill-relevant logic of the reference <c>LiquidGlassCornerWindow</c>:
/// snapshot building (<c>PushSnapshotCore</c>), action handling (<c>HandleAction</c>),
/// chat log maintenance, command history, and AppState/VoiceMeter/Guide subscriptions.
/// No WebView2, capture, window sizing, click-through, or settings-panel concerns live here.
/// All public members are callable from any thread; work is marshalled to the UI dispatcher.
/// </summary>
public sealed class LiquidUiController : IDisposable
{
    private const int MaxChatTurns = 30;
    private const int MaxHistoryCount = 30;
    private const int PushThrottleMs = 50;

    private readonly AppState _state;
    private readonly ITtsPlayer _tts;
    private readonly GuideModeController _guide;
    private readonly Func<bool> _hasRunningTask;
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

    private readonly WpfThreading.Dispatcher _dispatcher;
    private readonly WpfThreading.DispatcherTimer _pushThrottleTimer;
    private readonly List<ChatEntry> _chatLog = [];
    private readonly List<string> _commandHistory = [];
    private readonly ReadOnlyCollection<string> _commandHistoryView;

    private LiquidSnapshot _snapshot = new();
    private string? _lastRecordedReply;
    private bool _pendingPush;
    private volatile bool _disposed;

    /// <summary>
    /// Creates the controller with the same 28 dependencies/callbacks as the reference
    /// <c>LiquidGlassCornerWindow</c>. The settings-panel-only dependencies
    /// (<c>secrets</c>, <c>memory</c>, <c>tools</c>, <c>vision</c>, <c>audioDevices</c>,
    /// <c>isEarlybirdAvailable</c>) are accepted for signature parity and are owned by the native
    /// <c>SettingsWindow</c>.
    /// </summary>
    public LiquidUiController(
        AppState state,
        ISecretStore secrets,
        JarvisMemoryStore memory,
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
        _tts = tts;
        _guide = guide;
        _hasRunningTask = hasRunningTask;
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

        _dispatcher = Wpf.Application.Current?.Dispatcher ?? WpfThreading.Dispatcher.CurrentDispatcher;
        _commandHistoryView = _commandHistory.AsReadOnly();

        _pushThrottleTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Normal, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(PushThrottleMs)
        };
        _pushThrottleTimer.Tick += (_, _) =>
        {
            _pushThrottleTimer.Stop();
            if (_pendingPush && !_disposed)
            {
                _pendingPush = false;
                RefreshCore(force: false);
            }
        };

        _state.PropertyChanged += OnAppStatePropertyChanged;
        _state.VoiceMeter.PropertyChanged += OnVoiceMeterPropertyChanged;
        _state.LogChanged += OnLogChanged;
        _state.DrawingsChanged += OnDrawingsChanged;
        _guide.StateChanged += OnGuideStateChanged;

        _snapshot = BuildSnapshot();
    }

    /// <summary>Latest snapshot, rebuilt from AppState/Guide/TTS/VoiceMeter by <see cref="Refresh"/>.</summary>
    public LiquidSnapshot Snapshot => _snapshot;

    /// <summary>Last 30 secret-filtered commands recorded via <see cref="RecordCommandHistory"/>.</summary>
    public IReadOnlyList<string> CommandHistory => _commandHistoryView;

    /// <summary>Raised on the UI thread when the snapshot changed (or on an explicit <see cref="Refresh"/>).</summary>
    public event Action? Changed;

    /// <summary>Rebuilds <see cref="Snapshot"/> from AppState and raises <see cref="Changed"/>.</summary>
    public void Refresh()
    {
        if (_disposed) return;
        if (_dispatcher.CheckAccess())
        {
            RefreshCore(force: true);
        }
        else if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
        {
            _dispatcher.BeginInvoke(new Action(() => RefreshCore(force: true)));
        }
    }

    /// <summary>Re-reads mic failure state and rebuilds the snapshot (no mic-device cache lives here).</summary>
    public void RefreshMicStatus() => Refresh();

    /// <summary>Records a command in the 30-entry history and as a user chat entry (secrets are ignored).</summary>
    public void RecordCommandHistory(string command)
    {
        var trimmed = (command ?? string.Empty).Trim();
        if (trimmed.Length == 0 || PrivacyRedactor.ContainsSecret(trimmed)) return;
        RunOnUi(() =>
        {
            if (_commandHistory.Count == 0 || !string.Equals(_commandHistory[^1], trimmed, StringComparison.Ordinal))
            {
                _commandHistory.Add(trimmed);
                if (_commandHistory.Count > MaxHistoryCount)
                    _commandHistory.RemoveRange(0, _commandHistory.Count - MaxHistoryCount);
            }
            AddChatEntry("user", trimmed);
            SchedulePush();
        });
    }

    /// <summary>
    /// Adds the user chat entry and submits the command; while a task is running the text is sent as a
    /// steering note instead (reference <c>submitCommand</c>).
    /// </summary>
    public void SubmitCommand(string text)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0) return;
        RunOnUi(() =>
        {
            if (_hasRunningTask())
            {
                AddChatEntry("user", trimmed);
                _onSteerCommand(trimmed);
            }
            else
            {
                AddChatEntry("user", trimmed);
                _onSubmitCommand(trimmed);
            }
            SchedulePush();
        });
    }

    /// <summary>Sends a steering note to the running task.</summary>
    public void SteerCommand(string note)
    {
        var trimmed = (note ?? string.Empty).Trim();
        if (trimmed.Length == 0) return;
        RunOnUi(() =>
        {
            AddChatEntry("user", trimmed);
            _onSteerCommand(trimmed);
            SchedulePush();
        });
    }

    public void VoiceTap() => RunOnUi(() => _onVoiceTap());

    public void ResolveConfirmation(bool approved) => RunOnUi(() => _onResolveConfirmation(approved));

    public void EmergencyStop() => RunOnUi(() => _onEmergencyStop());

    public void StopRecording() => RunOnUi(() => _onStopRecording());

    public void ResumeFromPause() => RunOnUi(() => _onResumeFromPause());

    public void UndoLastTask() => RunOnUi(() => _onUndoLastTask());

    public void DismissUndo() => RunOnUi(() => _state.HideUndoChip());

    public void DismissError() => RunOnUi(() => _state.DismissErrorPill());

    public void InvokeReplyAction() => RunOnUi(() => _state.InvokeReplyAction());

    /// <summary>Focuses the background PiP tab; falls back to <c>AppState.BackgroundPipTabId</c> when no id is given.</summary>
    public void FocusPipTab(string? tabId)
    {
        RunOnUi(() =>
        {
            var id = string.IsNullOrEmpty(tabId) ? _state.BackgroundPipTabId : tabId;
            if (!string.IsNullOrEmpty(id))
                _onFocusPipTab(id);
        });
    }

    public void ClearDrawings() => RunOnUi(() => _state.ClearDrawings());

    public void NewSession()
    {
        RunOnUi(() =>
        {
            _chatLog.Clear();
            _lastRecordedReply = null;
            _onNewSession();
            SchedulePush();
        });
    }

    public void Quit() => RunOnUi(() => _onQuit());

    /// <summary>Toggles wake-word listening (reference <c>listeningEnabled</c> setting action).</summary>
    public void ToggleWakeListening(bool enabled)
    {
        RunOnUi(() =>
        {
            _state.IsListeningPausedForLock = false;
            _state.ListeningEnabled = enabled;
            _onToggleWakeListening(enabled);
            SchedulePush();
        });
    }

    public Task DownloadParakeetAsync() => RunOnUiAsync(() =>
    {
        SchedulePush();
        return _onDownloadParakeet();
    });

    public Task RemoveParakeetAsync() => RunOnUiAsync(() =>
    {
        SchedulePush();
        return _onRemoveParakeet();
    });

    public Task DownloadSileroVadAsync() => RunOnUiAsync(() =>
    {
        SchedulePush();
        return _onDownloadSileroVad();
    });

    public void RefreshPermissions()
    {
        RunOnUi(() =>
        {
            _onRefreshPermissions();
            SchedulePush();
        });
    }

    public void RetryMicrophone()
    {
        RunOnUi(() =>
        {
            _onRetryMicrophone();
            SchedulePush();
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _pushThrottleTimer.Stop(); } catch { }
        _state.PropertyChanged -= OnAppStatePropertyChanged;
        _state.VoiceMeter.PropertyChanged -= OnVoiceMeterPropertyChanged;
        _state.LogChanged -= OnLogChanged;
        _state.DrawingsChanged -= OnDrawingsChanged;
        _guide.StateChanged -= OnGuideStateChanged;
        Changed = null;
    }

    // ───────────────────────────── Snapshot building ─────────────────────────────

    private void RefreshCore(bool force)
    {
        if (_disposed) return;
        var next = BuildSnapshot();
        if (!force && SnapshotsEqual(_snapshot, next)) return;
        _snapshot = next;
        Changed?.Invoke();
    }

    private LiquidSnapshot BuildSnapshot()
    {
        var replyText = _state.ReplyText;
        if (!string.IsNullOrWhiteSpace(replyText) && replyText != _lastRecordedReply && !_state.IsReplyStreaming)
        {
            _lastRecordedReply = replyText;
            AddChatEntry("assistant", replyText);
        }

        var pending = _state.PendingConfirmation;
        ConfirmInfo? confirm = null;
        if (pending is not null)
        {
            var copy = ConfirmCopy.For(pending);
            confirm = new ConfirmInfo
            {
                Title = copy.Title,
                Message = copy.Message,
                Detail = copy.Detail,
                DetailIsCode = copy.DetailIsCode,
                AllowLabel = copy.Allow,
                DenyLabel = copy.Deny,
                ShowDetailLabel = copy.ShowDetail,
                HideDetailLabel = "Hide",
                IsMessage = copy.IsMessage,
                SpokenHint = copy.SpokenAnswers(),
                ShowVoiceHint = _state.RequireVoiceConfirmation
            };
        }

        var phase = _state.Phase;
        var guideActive = _guide.IsActive;
        var guideStepLabel = _guide.StepProgressLabel;
        var hasRunningTask = _hasRunningTask();

        return new LiquidSnapshot
        {
            Phase = phase.ToString(),
            BarMode = StatusPillPolicy.ResolveUnifiedBarMode(
                phase,
                isTypingMode: false,
                hasRunningTask: hasRunningTask,
                alwaysShowCommandBar: _state.AlwaysShowCommandBar,
                isSessionAwake: _state.IsSessionAwake,
                isListeningEnabled: _state.IsWakeListeningEnabled,
                isPausedForLock: _state.IsListeningPausedForLock,
                hasPendingConfirmation: pending is not null,
                isScreenRecording: _state.IsScreenRecording,
                recordingCountdown: _state.ScreenRecordingCountdown,
                canUndoLastTask: _state.CanUndoLastTask,
                errorPillLabel: _state.ErrorPillLabel,
                pausedByUserTakeover: _state.PausedByUserTakeover,
                isGuideActive: guideActive,
                isMessageQuestion: pending is { IsMessage: true }).ToString(),
            StatusTitle = StatusPillPolicy.ResolvedStatusTitle(
                phase,
                _state.LiveStatusText,
                _state.IsScreenRecording,
                _state.ScreenRecordingCountdown,
                guideActive,
                guideStepLabel,
                liveStatusTarget: string.Empty,
                errorLabel: _state.ErrorPillLabel,
                pausedByUserTakeover: _state.PausedByUserTakeover),
            LiveStatusText = _state.LiveStatusText,
            ErrorPillLabel = _state.ErrorPillLabel,
            PausedByUserTakeover = _state.PausedByUserTakeover,
            HasRunningTask = hasRunningTask,
            IsSessionAwake = _state.IsSessionAwake,
            IsWakeListeningEnabled = _state.IsWakeListeningEnabled,
            ListeningEnabled = _state.ListeningEnabled,
            IsListeningPausedForLock = _state.IsListeningPausedForLock,
            AlwaysShowCommandBar = _state.AlwaysShowCommandBar,
            IsScreenRecording = _state.IsScreenRecording,
            ScreenRecordingCountdown = _state.ScreenRecordingCountdown,
            CanUndoLastTask = _state.CanUndoLastTask,
            LastTaskUndoSummary = _state.LastTaskUndoSummary,
            GuideActive = guideActive,
            GuideStepLabel = guideStepLabel,
            HasDrawings = _state.Drawings.Count > 0,
            SessionTurnCount = _state.SessionTurnCount,
            ReplyText = pending is null ? replyText : null,
            IsReplyStreaming = _state.IsReplyStreaming,
            ReplyActionLabel = _state.ReplyActionLabel,
            PipTitle = _state.BackgroundPipTabTitle,
            PendingConfirmation = confirm,
            LastHeardText = _state.PopoverMetrics.LastHeardPreview,
            MicFailureDetail = _getMicFailureDetail(),
            IsTtsSpeaking = _tts.IsSpeaking,
            VoiceLevel = _state.VoiceMeter.Level,
            LiquidUiTopCenter = _state.LiquidUiTopCenter,
            HotkeyHint = $"Shortcut: {_state.TalkKeys?.Text ?? "Alt+Space"} (twice to type) \u00B7 Stop: {_state.StopKeys?.Text ?? "Esc"}",
            ChatLog = _chatLog.ToArray()
        };
    }

    private void AddChatEntry(string role, string text)
    {
        var clean = (text ?? string.Empty).Trim();
        if (clean.Length == 0) return;
        if (role == "user" && PrivacyRedactor.ContainsSecret(clean)) return;

        // Deduplicate consecutive identical entries (e.g., submitCommand + RecordCommandHistory, or repeated reply pushes)
        if (_chatLog.Count > 0)
        {
            var last = _chatLog[^1];
            if (last.Role == role && string.Equals(last.Text.Trim(), clean, StringComparison.Ordinal))
                return;
        }
        // Also guard against the same user prompt arriving twice within the same push cycle
        if (role == "user" && _chatLog.Count >= 2)
        {
            for (int i = _chatLog.Count - 1; i >= Math.Max(0, _chatLog.Count - 2); i--)
            {
                if (_chatLog[i].Role == "user" && string.Equals(_chatLog[i].Text.Trim(), clean, StringComparison.Ordinal))
                    return;
            }
        }

        _chatLog.Add(new ChatEntry
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Role = role,
            Text = clean,
            Ts = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture)
        });
        if (_chatLog.Count > MaxChatTurns)
            _chatLog.RemoveRange(0, _chatLog.Count - MaxChatTurns);
    }

    private static bool SnapshotsEqual(LiquidSnapshot a, LiquidSnapshot b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Phase != b.Phase || a.BarMode != b.BarMode || a.StatusTitle != b.StatusTitle || a.LiveStatusText != b.LiveStatusText) return false;
        if (a.ErrorPillLabel != b.ErrorPillLabel || a.PausedByUserTakeover != b.PausedByUserTakeover || a.HasRunningTask != b.HasRunningTask) return false;
        if (a.IsSessionAwake != b.IsSessionAwake || a.IsWakeListeningEnabled != b.IsWakeListeningEnabled || a.ListeningEnabled != b.ListeningEnabled) return false;
        if (a.IsListeningPausedForLock != b.IsListeningPausedForLock || a.AlwaysShowCommandBar != b.AlwaysShowCommandBar) return false;
        if (a.IsScreenRecording != b.IsScreenRecording || a.ScreenRecordingCountdown != b.ScreenRecordingCountdown) return false;
        if (a.CanUndoLastTask != b.CanUndoLastTask || a.LastTaskUndoSummary != b.LastTaskUndoSummary) return false;
        if (a.GuideActive != b.GuideActive || a.GuideStepLabel != b.GuideStepLabel || a.HasDrawings != b.HasDrawings) return false;
        if (a.SessionTurnCount != b.SessionTurnCount || a.ReplyText != b.ReplyText || a.IsReplyStreaming != b.IsReplyStreaming) return false;
        if (a.ReplyActionLabel != b.ReplyActionLabel || a.PipTitle != b.PipTitle) return false;
        if (!ConfirmEquals(a.PendingConfirmation, b.PendingConfirmation)) return false;
        if (a.LastHeardText != b.LastHeardText || a.MicFailureDetail != b.MicFailureDetail) return false;
        if (a.IsTtsSpeaking != b.IsTtsSpeaking || a.VoiceLevel != b.VoiceLevel || a.LiquidUiTopCenter != b.LiquidUiTopCenter) return false;
        if (a.HotkeyHint != b.HotkeyHint) return false;

        var left = a.ChatLog;
        var right = b.ChatLog;
        if (left.Count != right.Count) return false;
        for (int i = 0; i < left.Count; i++)
        {
            if (left[i].Id != right[i].Id || left[i].Role != right[i].Role || left[i].Text != right[i].Text || left[i].Ts != right[i].Ts)
                return false;
        }
        return true;
    }

    private static bool ConfirmEquals(ConfirmInfo? a, ConfirmInfo? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        return a.Title == b.Title && a.Message == b.Message && a.Detail == b.Detail && a.DetailIsCode == b.DetailIsCode
            && a.AllowLabel == b.AllowLabel && a.DenyLabel == b.DenyLabel && a.ShowDetailLabel == b.ShowDetailLabel
            && a.HideDetailLabel == b.HideDetailLabel && a.IsMessage == b.IsMessage && a.SpokenHint == b.SpokenHint
            && a.ShowVoiceHint == b.ShowVoiceHint;
    }

    // ───────────────────────────── Events / dispatch ─────────────────────────────

    private void OnAppStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        SchedulePush();
    }

    private void OnVoiceMeterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(VoiceMeterState.Level) || _disposed) return;
        SchedulePush();
    }

    private void OnLogChanged() => SchedulePush();
    private void OnDrawingsChanged() => SchedulePush();
    private void OnGuideStateChanged() => SchedulePush();

    private void SchedulePush()
    {
        if (_disposed) return;
        RunOnUi(() =>
        {
            _pendingPush = true;
            if (!_pushThrottleTimer.IsEnabled) _pushThrottleTimer.Start();
        });
    }

    private void RunOnUi(Action action)
    {
        if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
        if (_dispatcher.CheckAccess())
        {
            if (!_disposed) action();
        }
        else
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_disposed) action();
            }));
        }
    }

    private Task RunOnUiAsync(Func<Task> action)
    {
        if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
            return Task.CompletedTask;
        if (_dispatcher.CheckAccess())
        {
            try { return action() ?? Task.CompletedTask; }
            catch (Exception ex) { return Task.FromException(ex); }
        }
        return _dispatcher.InvokeAsync(action).Task.Unwrap();
    }
}
