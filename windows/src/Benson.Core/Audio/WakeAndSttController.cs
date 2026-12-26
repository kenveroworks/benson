using System.ComponentModel;
using System.Diagnostics;
using Benson.Core.Abstractions;
using Benson.Core.Audio.TalkOver;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Audio;

/// <summary>
/// Full wake-word, open-session, VAD-gated Earlybird streaming, endpointing, live-scroll,
/// live-dictation, push-to-talk smart dictation, and Parakeet (or system speech) refinement controller.
/// </summary>
public sealed class WakeAndSttController : IReplyListener, IDisposable
{
    private const int PreRollSamplesOnset = 9_600;       // 600 ms at 16 kHz
    private const int EarlybirdPreRollSamples = 8_800;   // 550 ms at 16 kHz
    private const int EarlybirdTrailingSamples = 7_200;  // 450 ms at 16 kHz
    private const int MaxGeminiAudioSamples = 160_000;   // 10 s at 16 kHz
    private const int MinSpeechClipSamples = 3_200;      // 200 ms at 16 kHz
    private const double EarlybirdIdleResetSeconds = 1.6;
    private const double ConfirmationArmDelaySeconds = 0.35;
    /// <summary>Long enough for the words after a short pause to reach the transcript ("yes, but not that one").</summary>
    private const double PlainYesSilenceSeconds = 0.7;
    private const double MessageAnswerSilenceSeconds = 0.8;
    private const double SpokenAnswerSilenceSeconds = 0.35;
    private const double StopListeningCompletionWindowSeconds = 4.5;
    private const double ScrollFlowWindowSeconds = 10.0;

    private readonly AppState _appState;
    private readonly IAudioCaptureService _capture;
    private readonly EarlybirdLocalStt _earlybird;
    private readonly IParakeetStt _parakeet;
    private readonly ISileroVad _silero;
    private readonly IWindowsSpeechEngine _windowsSpeech;
    private readonly ISoundCuePlayer _cues;
    private readonly Func<bool> _hasRunningTask;

    private readonly object _audioLock = new();
    private readonly object _stateLock = new();

    // Audio-thread state (guarded by _audioLock)
    private readonly PowerOfTwoPcmRingBuffer _ring = new(PowerOfTwoPcmRingBuffer.DefaultCapacity);
    private readonly HighPassFilter85Hz _hpf = new();
    private readonly RmsHysteresisVad _vad = new();
    private float[] _hpFloatScratch = new float[4096];
    private short[] _hpInt16Scratch = new short[4096];
    private bool _isMutedForTts;
    private bool _isCommandActiveGate;
    private bool _usingEarlybirdGate;
    private bool _earlybirdGateOpen;
    private int _earlybirdTrailingLeft;
    private long _lastEarlybirdFedCursor;
    private bool _emittedIdleResetForSilence;
    private long _commandStartCursor;
    private long _lastSpeechOnsetCursor;
    private long _muteEndCursor;
    /// <summary>From when on the microphone hears only the room's echo of a reply that is over, or somebody who already speaks.</summary>
    private double _echoTailFrom = double.PositiveInfinity;
    /// <summary>Where that recording begins, once there is some.</summary>
    private long? _echoTailStart;
    /// <summary>The speakers can be a little later than they say.</summary>
    private const double EchoTailGuardSeconds = 0.05;
    private double _lastMeterUpdateAt = double.NegativeInfinity;
    private double _lastVoiceMeterUpdateAt = double.NegativeInfinity;
    private float _lastEmittedVoiceLevel;
    private double _lastResumeNotifyAt = double.NegativeInfinity;

    // Controller state (guarded by _stateLock)
    private bool _disposed;
    private bool _isRunning;
    private bool _usingEarlybird;
    private int _sessionGeneration;
    private ulong _earlybirdStreamGeneration;
    private EarlybirdUpdate? _latestEarlybirdUpdate;
    private bool _isCommandActive;
    private bool _isCommittingCommand;
    private Guid _activeRefineId = Guid.NewGuid();
    private bool _isSteeringCapture;
    private bool _capturedViaWakeWord;
    private bool _capturedViaManualTrigger;
    private bool _capturedViaPushToTalk;
    private PushToTalkMode _pttModeAtCapture = PushToTalkMode.Command;
    private double _lastEmergencyStopAt = double.NegativeInfinity;
    private bool _hasFiredSpeculativeTarget;
    private bool _hasFiredSpeculativeDraft;
    private bool _hasFiredPerceptionWarmup;
    private bool _hasSentEndAudioFlush;
    private string _baselineTextBeforeCapture = string.Empty;
    private string _latestCommandText = string.Empty;
    private string _lastNormalizedCommand = string.Empty;
    private double _lastCommandChangedAt = double.NegativeInfinity;
    private int _lastProcessedTranscriptLength;
    private double _confirmationArmedAt = double.NegativeInfinity;
    private byte[]? _lastCommittedWavData;
    /// <summary>How the capture under way was addressed; null when it began without the name.</summary>
    private SpokenAddress? _captureAddress;
    /// <summary>The same for the command being handed over; null when a key or button started it.</summary>
    private SpokenAddress? _lastCommittedAddress;
    /// <summary>The words being transcribed now came from the open mic, without the name, a key or a button.</summary>
    private bool _isCommitFromOpenMic;
    /// <summary>Words for the running task with the name in them, still being transcribed.</summary>
    private CancellationTokenSource? _namedSteeringCts;

    // Live streaming dictation state
    private bool _isLiveDictating;
    private bool _liveDictationDeclined;
    private string[] _liveDictatedWords = [];
    private bool _liveDictationPrefixTyped;

    // Live partial scrolling & 10-second Scroll Flow state
    private int _liveScrolledStepCount;
    private bool _isLiveScrollingPure;
    private ScrollDirection? _lastLiveScrollDirection;
    private double _lastLiveScrollAt = double.NegativeInfinity;

    // Timers / in-flight refinement tasks
    private CancellationTokenSource? _silenceTimerCts;
    private CancellationTokenSource? _cloudRefineCts;
    private CancellationTokenSource? _steeringRefineCts;
    private CancellationTokenSource? _openMicTimerCts;
    private OpenMicWindow _openMic = new(0);
    private CancellationTokenSource? _bareWakeTimerCts;
    private CancellationTokenSource? _plainYesCts;
    /// <summary>Waits for what is said about a typed message to end. The live words so far, and where their sound starts.</summary>
    private CancellationTokenSource? _messageAnswerCts;
    private CancellationTokenSource? _spokenAnswerCts;
    private string _messageAnswer = string.Empty;
    private double _messageAnswerChangedAt;
    private long _messageAnswerStart;
    private string? _pendingBareWakeKey;
    /// <summary>When the user's last command or accepted correction was handed over, and what it said.</summary>
    private double _lastOwnCommandHandedOffAt;
    private string _lastOwnWords = string.Empty;
    /// <summary>When the words of the current capture began.</summary>
    private double _captureBeganAt;
    private bool _hasReportedMicFailure;
    private string? _lastMicFailureDetail;
    private bool _hasActiveCloudRefine;

    // Optional hooks for host TTS coordination, live dictation acceptance and media gating
    public Func<bool>? IsTtsSpeaking { get; set; }
    public Action? StopTtsRequested { get; set; }
    public Func<string?, bool>? LiveDictationAcceptCheck { get; set; }
    public Func<bool>? IsOpenMicHeldForMedia { get; set; }

    /// <summary>
    /// A plain "yes" approves only after Benson's name. For systems where Benson cannot tell whether something plays
    /// through the speakers: a video says "yes" too.
    /// </summary>
    public bool PlainYesNeedsName { get; set; }
    public VoicePowerPolicy? PowerPolicyOverride { get; set; }

    public string? LastMicFailureDetail
    {
        get
        {
            lock (_stateLock) return _lastMicFailureDetail;
        }
    }

    public event Action<string, bool>? CommandCommitted;
    public event Action<string, bool>? SteeringNoteReceived;
    public event Action? EmergencyStopRequested;
    public event Action? SleepRequested;
    public event Action<bool>? ConfirmationResolved;
    /// <summary>What the user said about a typed message instead of yes or no, and whether it may stand for a yes.</summary>
    public event Action<string, bool>? MessageAnswered;
    public event Action? WakeDetected;
    public event Action<SpeculativeTarget>? SpeculativeTargetDetected;
    public event Action<string>? PerceptionWarmupRequested;
    public event Action<string, bool>? SpeculativeDraftRequested;
    public event Action? SpeculativeDraftCancelled;
    public event Action<LiveScrollCommand>? LiveScrollDetected;
    public event Action<string?>? LiveDictationStarted;
    public event Action<string>? LiveDictationDelta;
    public event Action? LiveDictationFinished;
    public event Action<string>? SmartDictationCommitted;
    public event Action? SessionSlept;
    public event Action? SpeechOnsetPrewarm;
    public event Action<string>? MicFailureReported;
    public event Action? MicFailureCleared;

    public WakeAndSttController(
        AppState appState,
        IAudioCaptureService capture,
        EarlybirdLocalStt earlybird,
        IParakeetStt parakeet,
        ISileroVad silero,
        IWindowsSpeechEngine windowsSpeech,
        ISoundCuePlayer cues,
        Func<bool> hasRunningTask)
    {
        _appState = appState ?? throw new ArgumentNullException(nameof(appState));
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _earlybird = earlybird ?? throw new ArgumentNullException(nameof(earlybird));
        _parakeet = parakeet ?? throw new ArgumentNullException(nameof(parakeet));
        _silero = silero ?? throw new ArgumentNullException(nameof(silero));
        _windowsSpeech = windowsSpeech ?? throw new ArgumentNullException(nameof(windowsSpeech));
        _cues = cues ?? throw new ArgumentNullException(nameof(cues));
        _hasRunningTask = hasRunningTask ?? throw new ArgumentNullException(nameof(hasRunningTask));
    }

    private static double NowSeconds() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private bool IsInScrollFlowLocked(double now) =>
        _lastLiveScrollDirection.HasValue && (now - _lastLiveScrollAt) < ScrollFlowWindowSeconds;

    private void SetCommandActiveLocked(bool active)
    {
        _isCommandActive = active;
        lock (_audioLock)
        {
            _isCommandActiveGate = active;
        }
        _earlybird.SetCommandActive(active);
        SyncEarlybirdGuessGateLocked();
        _earlybird.SetDormantWakeBias(ComputeDormantWakeBiasPhraseLocked());
    }

    private VoicePowerPolicy CurrentPowerPolicy() => PowerPolicyOverride ?? VoicePowerPolicy.Current;

    private string? ComputeDormantWakeBiasPhraseLocked()
    {
        if (!_isRunning || _disposed || _isCommandActive || _isCommittingCommand || _appState.IsSessionAwake)
            return null;
        var word = (_appState.WakeWord ?? string.Empty).Trim();
        if (word.Length == 0) return null;
        var bias = VoiceTurnPolicy.WakeBiasPhrase(word);
        return bias.Length > 0 ? bias : null;
    }

    private void SyncDormantWakeBias()
    {
        string? phrase;
        lock (_stateLock)
        {
            phrase = ComputeDormantWakeBiasPhraseLocked();
        }
        _earlybird.SetDormantWakeBias(phrase);
    }

    private bool WantsLiveVoiceMeter() =>
        _appState.Phase == JarvisPhase.Listening ||
        (_appState.IsSessionAwake && _appState.IsWakeListeningEnabled && !_appState.IsListeningPausedForLock);

    private void ResetVoiceMeter()
    {
        lock (_audioLock)
        {
            _lastVoiceMeterUpdateAt = double.NegativeInfinity;
            _lastEmittedVoiceLevel = 0f;
        }
        _appState.VoiceMeter.Reset();
    }

    private void OnAppStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppState.IsSessionAwake) or nameof(AppState.WakeWord))
        {
            SyncDormantWakeBias();
        }
        else if (e.PropertyName is nameof(AppState.ReplyText) or nameof(AppState.IsReplyStreaming))
        {
            SyncShortAnswerWindowFromAppState();
        }

        if (e.PropertyName is nameof(AppState.Phase)
            or nameof(AppState.IsSessionAwake)
            or nameof(AppState.IsWakeListeningEnabled)
            or nameof(AppState.IsListeningPausedForLock))
        {
            if (!WantsLiveVoiceMeter())
            {
                ResetVoiceMeter();
            }
        }
    }

    private void SyncShortAnswerWindowFromAppState()
    {
        var reply = _appState.ReplyText;
        if (string.IsNullOrEmpty(reply))
        {
            ShortAnswerWindow.Close();
        }
        else if (!_appState.IsReplyStreaming)
        {
            NotifyReplyShown(reply);
        }
    }

    /// <summary>
    /// Opens <see cref="ShortAnswerWindow"/> when a shown reply invites a short answer
    /// (ignoring URL query strings), or closes it otherwise.
    /// </summary>
    public void NotifyReplyShown(string? replyText, double? durationSeconds = null)
    {
        if (ShortAnswerWindow.ReplyInvitesAnswer(replyText))
        {
            ShortAnswerWindow.Open(durationSeconds ?? 20.0);
        }
        else
        {
            ShortAnswerWindow.Close();
        }
    }

    /// <summary>
    /// Closes <see cref="ShortAnswerWindow"/> when a reply card is dismissed.
    /// </summary>
    public void NotifyReplyDismissed() => ShortAnswerWindow.Close();

    /// <summary>
    /// Updates the preferred input microphone and Bluetooth preference on the underlying capture service.
    /// </summary>
    public void ConfigureInputDevice(string? selectedDeviceId, bool preferBuiltInMicOverBluetooth)
    {
        var normalized = string.IsNullOrWhiteSpace(selectedDeviceId) ? null : selectedDeviceId.Trim();
        // Another microphone hears the user at another level.
        lock (_stateLock) _recentLevels.Clear();
        _capture.ConfigureInputDevice(normalized, preferBuiltInMicOverBluetooth);
    }

    /// <summary>
    /// Applies the selected microphone (the built-in mic is always preferred over Bluetooth) and
    /// restarts capture cleanly when listening is active.
    /// </summary>
    public void ApplyInputDevicePreferenceChange()
    {
        ConfigureInputDevice(_appState.SelectedAudioInputDeviceId, _appState.PreferBuiltInMicOverBluetooth);
    }

    /// <summary>
    /// Reports a microphone startup or capture failure once per episode so the UI can inform the user
    /// instead of silently staying deaf.
    /// </summary>
    public void ReportMicFailure(string detail)
    {
        var message = string.IsNullOrWhiteSpace(detail)
            ? "The microphone could not start. Another app may be holding it, or no input device is connected."
            : detail.Trim();

        bool shouldNotify;
        lock (_stateLock)
        {
            _lastMicFailureDetail = message;
            shouldNotify = !_hasReportedMicFailure;
            _hasReportedMicFailure = true;
        }

        if (!shouldNotify) return;

        var fullMessage = $"Benson can't hear you. {message}";
        _appState.AppendLog(fullMessage);
        if (_appState.EnableChimes)
        {
            try { _cues.Play(SoundCue.Abort); } catch { }
        }
        MicFailureReported?.Invoke(fullMessage);
    }

    /// <summary>
    /// Clears the active microphone failure state once capture is healthy again.
    /// </summary>
    public void ClearMicFailure()
    {
        bool hadFailure;
        lock (_stateLock)
        {
            hadFailure = _hasReportedMicFailure || _lastMicFailureDetail is not null;
            _hasReportedMicFailure = false;
            _lastMicFailureDetail = null;
        }

        if (hadFailure)
        {
            MicFailureCleared?.Invoke();
        }
    }

    /// <summary>
    /// Tears down and restarts microphone capture (the Retry action after a mic failure).
    /// </summary>
    public void RetryMicrophone()
    {
        lock (_stateLock)
        {
            _hasReportedMicFailure = false;
        }
        Stop();
        if (_appState.IsWakeListeningEnabled)
        {
            Start();
        }
        else
        {
            ClearMicFailure();
        }
    }

    /// <summary>
    /// Ends the open-mic session immediately when awake and idle.
    /// </summary>
    public void EndOpenSessionNow()
    {
        if (!_appState.IsSessionAwake || _hasRunningTask()) return;
        lock (_stateLock)
        {
            CancelAndDispose(ref _openMicTimerCts);
        }
        SleepRequested?.Invoke();
    }

    private void SyncEarlybirdGuessGateLocked()
    {
        bool enabled = _isCommandActive && !_isSteeringCapture && !_isLiveDictating && !_hasFiredSpeculativeTarget;
        _earlybird.SetGuessEnabled(enabled);
    }

    private void SetUsingEarlybirdLocked(bool enabled)
    {
        _usingEarlybird = enabled;
        lock (_audioLock)
        {
            _usingEarlybirdGate = enabled;
            _earlybirdGateOpen = false;
            _earlybirdTrailingLeft = 0;
            _emittedIdleResetForSilence = false;
            if (enabled)
            {
                _lastEarlybirdFedCursor = _ring.WriteCursor;
            }
            long committed = _ring.MarkCommandCommitted();
            if (_lastSpeechOnsetCursor < committed)
            {
                _lastSpeechOnsetCursor = committed;
            }
        }
    }

    public void Start()
    {
        bool startEarlybird;
        ulong ebGen = 0;
        lock (_stateLock)
        {
            if (_disposed || _isRunning) return;
            _isRunning = true;
            startEarlybird = _appState.SttMode.UsesEarlybirdTriggerWhenAvailable() &&
                             (_earlybird.IsLoadedInRam || EarlybirdLocalStt.IsAvailableOnDisk());
            SetUsingEarlybirdLocked(startEarlybird);
            if (startEarlybird)
            {
                ebGen = ++_earlybirdStreamGeneration;
            }
        }

        lock (_audioLock)
        {
            _hpf.Reset();
            _vad.ResetAll();
            _lastMeterUpdateAt = double.NegativeInfinity;
            _lastVoiceMeterUpdateAt = double.NegativeInfinity;
            _lastEmittedVoiceLevel = 0f;
            _lastResumeNotifyAt = double.NegativeInfinity;
            _lastEarlybirdFedCursor = _ring.WriteCursor;
            long committed = _ring.MarkCommandCommitted();
            _lastSpeechOnsetCursor = Math.Max(_muteEndCursor, committed);
            _emittedIdleResetForSilence = false;
            _earlybirdGateOpen = false;
            _earlybirdTrailingLeft = 0;
        }

        _silero.SetEnabled(_appState.UseSileroVad);
        if (_appState.UseSileroVad) _silero.WarmLoadIfCached();

        _appState.PropertyChanged -= OnAppStatePropertyChanged;
        _appState.PropertyChanged += OnAppStatePropertyChanged;
        SyncDormantWakeBias();

        _capture.AudioFrameCaptured16k -= OnAudioFrameCaptured16k;
        _capture.AudioFrameCaptured16k += OnAudioFrameCaptured16k;
        _windowsSpeech.TranscriptReceived -= OnWindowsTranscriptReceived;
        _windowsSpeech.TranscriptReceived += OnWindowsTranscriptReceived;

        try
        {
            _capture.ConfigureInputDevice(_appState.SelectedAudioInputDeviceId, _appState.PreferBuiltInMicOverBluetooth);

            if (startEarlybird)
            {
                if (_earlybird.StartStream(ebGen, update => OnEarlybirdUpdate(update, ebGen)))
                {
                    var hybridNote = _appState.UsesSystemSpeechForCommands
                        ? $" + system speech for {_appState.SpeechPlan.PrimaryLanguageTag} commands"
                        : (_parakeet.IsModelDownloaded ? " + Parakeet parallel refine" : string.Empty);
                    _appState.AppendLog($"Speech engine: Earlybird-29M (-90ms stream{hybridNote})");
                }
                else
                {
                    lock (_stateLock) SetUsingEarlybirdLocked(false);
                    _appState.AppendLog("Earlybird unavailable; falling back to Windows Speech");
                    _windowsSpeech.Start();
                }
            }
            else
            {
                _windowsSpeech.Start();
                _appState.AppendLog($"Wake listener active (\"{_appState.WakeWord}\", Windows Speech + local VAD)");
            }

            _capture.Start();
            ClearMicFailure();
        }
        catch (Exception ex)
        {
            ReportMicFailure(
                string.IsNullOrWhiteSpace(ex.Message)
                    ? "The microphone could not start. Another app may be holding it, or no input device is connected."
                    : $"The microphone could not start ({ex.Message}).");
            Stop();
            throw;
        }
    }

    public void Stop()
    {
        bool shouldSetSleeping = false;
        lock (_stateLock)
        {
            _isRunning = false;
            SetUsingEarlybirdLocked(false);
            _latestEarlybirdUpdate = null;
            _sessionGeneration++;
            _earlybirdStreamGeneration++;
            CancelAndDispose(ref _silenceTimerCts);
            CancelAndDispose(ref _cloudRefineCts);
            CancelAndDispose(ref _steeringRefineCts);
            CancelAndDispose(ref _openMicTimerCts);
            CancelAndDispose(ref _plainYesCts);
            CancelAndDispose(ref _messageAnswerCts);
            CancelAndDispose(ref _spokenAnswerCts);
            CancelPendingBareWakeLocked();
            _hasActiveCloudRefine = false;
            _activeRefineId = Guid.NewGuid();
            _isCommittingCommand = false;
            ResetCaptureFieldsLocked();
            _saying.Clear();
            _lastLiveScrollDirection = null;
            _lastLiveScrollAt = double.NegativeInfinity;
            _lastProcessedTranscriptLength = 0;
            _lastCommittedWavData = null;
        }

        lock (_audioLock)
        {
            _vad.ResetAll();
            _hpf.Reset();
            _lastSpeechOnsetCursor = Math.Max(_muteEndCursor, _ring.LastCommittedCursor);
            _isMutedForTts = false;
            ForgetEchoTailLocked();
            _earlybirdGateOpen = false;
            _earlybirdTrailingLeft = 0;
            _emittedIdleResetForSilence = false;
            _lastVoiceMeterUpdateAt = double.NegativeInfinity;
            _lastEmittedVoiceLevel = 0f;
            _lastResumeNotifyAt = double.NegativeInfinity;
        }

        _appState.PropertyChanged -= OnAppStatePropertyChanged;
        _earlybird.SetDormantWakeBias(null);
        _capture.AudioFrameCaptured16k -= OnAudioFrameCaptured16k;
        _windowsSpeech.TranscriptReceived -= OnWindowsTranscriptReceived;

        _talkOver.Stop();

        try { _earlybird.StopAndSuppress(); } catch { }
        try { _windowsSpeech.Stop(); } catch { }
        try { _capture.Stop(); } catch { }

        _appState.PopoverMetrics.UpdateMicLevelIfVisible(0f);
        _appState.VoiceMeter.Reset();
        if (_appState.Phase == JarvisPhase.Listening)
        {
            shouldSetSleeping = true;
        }
        if (shouldSetSleeping)
        {
            _appState.Phase = JarvisPhase.Sleeping;
        }
    }

    public void SyncSttMode()
    {
        bool startEarlybird = false;
        bool stopEarlybird = false;
        ulong ebGen = 0;
        lock (_stateLock)
        {
            if (!_isRunning) return;
            bool wantsEarlybird = _appState.SttMode.UsesEarlybirdTriggerWhenAvailable() &&
                                  (_earlybird.IsLoadedInRam || EarlybirdLocalStt.IsAvailableOnDisk());
            if (wantsEarlybird && !_usingEarlybird)
            {
                SetUsingEarlybirdLocked(true);
                ebGen = ++_earlybirdStreamGeneration;
                startEarlybird = true;
            }
            else if (!wantsEarlybird && _usingEarlybird)
            {
                SetUsingEarlybirdLocked(false);
                _latestEarlybirdUpdate = null;
                _earlybirdStreamGeneration++;
                stopEarlybird = true;
            }
        }

        if (startEarlybird)
        {
            _windowsSpeech.Stop();
            if (!_earlybird.StartStream(ebGen, update => OnEarlybirdUpdate(update, ebGen)))
            {
                lock (_stateLock) SetUsingEarlybirdLocked(false);
                _windowsSpeech.Start();
            }
            else
            {
                SyncDormantWakeBias();
            }
        }
        else if (stopEarlybird)
        {
            _earlybird.StopAndSuppress();
            _ = _earlybird.UnloadFromMemoryAsync();
            _windowsSpeech.Start();
        }
    }

    public void TriggerManualListen() => StartManualCapture(asSteering: false);

    private double _lastShortcutPress = double.NegativeInfinity;

    /// <summary>
    /// The shortcut was pressed (<see cref="TalkShortcut"/>). Listening starts or stops here; the caller opens or
    /// closes its typing bar when the answer says so.
    /// </summary>
    public TalkShortcut.Act ShortcutPressed(bool isTyping)
    {
        double now = NowSeconds();
        bool heldForMedia = IsOpenMicHeldForMedia?.Invoke() ?? false;
        TalkShortcut.Situation situation;
        lock (_stateLock)
        {
            bool isAddressed = _capturedViaWakeWord || _capturedViaManualTrigger || _capturedViaPushToTalk;
            situation = new TalkShortcut.Situation(
                IsTyping: isTyping,
                CanListen: _lastMicFailureDetail is null,
                IsAsking: _appState.Phase == JarvisPhase.Confirming,
                IsHearingCommand: _isCommandActive && (isAddressed || _appState.Phase == JarvisPhase.Listening),
                HasHeardWords: _latestCommandText.Length > 0,
                IsOpenMicOn: _appState.IsSessionAwake && _appState.IsWakeListeningEnabled && !_appState.IsListeningPausedForLock && !heldForMedia,
                SecondsSinceLastPress: now - _lastShortcutPress);
        }
        bool isWorking = _hasRunningTask();
        situation = situation with
        {
            IsSpeaking = IsTtsSpeaking?.Invoke() == true,
            IsOpenMicOn = situation.IsOpenMicOn && !isWorking
        };
        var act = TalkShortcut.Decide(situation);
        // A third press starts over: it is not the second half of another double press.
        _lastShortcutPress = act is TalkShortcut.Act.OpenTyping or TalkShortcut.Act.CloseTyping ? double.NegativeInfinity : now;
        switch (act)
        {
            case TalkShortcut.Act.Listen:
                if (situation.IsSpeaking) StopTtsRequested?.Invoke();
                StartManualCapture(asSteering: isWorking);
                break;
            case TalkShortcut.Act.Finish:
                // A moment for the last syllable.
                lock (_stateLock)
                {
                    if (_isCommandActive) ResetSilenceCommitTimerLocked(140);
                }
                break;
            case TalkShortcut.Act.StopListening:
                // A running task goes on.
                if (isWorking) CancelPendingCaptureForExternalCommand();
                else EndOpenSessionNow();
                break;
            case TalkShortcut.Act.OpenTyping:
                // The first of two presses had started to listen.
                CancelPendingCaptureForExternalCommand();
                if (_appState.Phase == JarvisPhase.Listening) _appState.Phase = JarvisPhase.Sleeping;
                break;
        }
        return act;
    }

    private void StartManualCapture(bool asSteering)
    {
        _appState.IsSessionAwake = true;
        OpenMicUsed();

        bool running;
        lock (_stateLock) running = _isRunning;
        if (!running) Start();
        else BeginRecognitionSession();

        MarkFreshManualStart(0.20);
        List<Action> events;
        lock (_stateLock)
        {
            events = ActivateCommandCaptureLocked(
                initialCommand: string.Empty,
                asSteering: asSteering,
                viaWakeWord: false,
                manualTrigger: true,
                baseline: string.Empty);
        }
        DispatchEvents(events);
    }

    public void BeginPushToTalkCapture()
    {
        lock (_stateLock)
        {
            if (_capturedViaPushToTalk) return;
        }

        var mode = _appState.PushToTalkMode;
        if (IsTtsSpeaking?.Invoke() == true)
        {
            StopTtsRequested?.Invoke();
        }

        _appState.IsSessionAwake = true;
        OpenMicUsed();

        bool running;
        lock (_stateLock) running = _isRunning;
        if (!running) Start();
        else BeginRecognitionSession();

        MarkFreshManualStart(0.20);
        List<Action> events;
        lock (_stateLock)
        {
            _capturedViaPushToTalk = true;
            _pttModeAtCapture = mode;
            events = ActivateCommandCaptureLocked(
                initialCommand: string.Empty,
                asSteering: false,
                viaWakeWord: false,
                manualTrigger: true,
                baseline: string.Empty);
            CancelAndDispose(ref _silenceTimerCts);
        }

        _appState.LiveStatusText = mode == PushToTalkMode.SmartDictation ? "Dictating" : "Listening";
        DispatchEvents(events);
    }

    public void EndPushToTalkCapture()
    {
        lock (_stateLock)
        {
            if (!_capturedViaPushToTalk) return;
            if (!_isCommandActive)
            {
                _capturedViaPushToTalk = false;
                return;
            }
            int graceMs = (_latestCommandText.Length > 0 || _usingEarlybird) ? 140 : 180;
            ResetSilenceCommitTimerLocked(graceMs, allowWhilePtt: true);
        }
    }

    public void SetOutputSpeechMuted(bool muted)
    {
        // Somebody began to speak while Benson was still speaking: their words count from the first one.
        bool hasSpeaker = !muted && _talkOver.EndReply(_appState.Phase == JarvisPhase.Confirming);
        if (muted) _playedBeforeReply = _appState.RequireWakeWordDuringMedia && (IsOpenMicHeldForMedia?.Invoke() ?? false);
        if (!muted)
        {
            // The next reply starts at its usual volume, whoever was speaking when this one ended.
            _voice?.SpeakSoftly(false);
            lock (_stateLock) _saying.Clear();
        }
        lock (_audioLock)
        {
            _isMutedForTts = muted;
            _vad.Reset();
            _lastResumeNotifyAt = double.NegativeInfinity;
            _earlybirdGateOpen = false;
            _earlybirdTrailingLeft = 0;
            // Somebody who began to speak in the echo of the reply keeps their first word: the next command may reach back
            // to where the reply ended. Who spoke over the reply itself is heard from there anyway.
            long? tail = muted || hasSpeaker ? null : _echoTailStart;
            ForgetEchoTailLocked();
            if (!muted)
            {
                if (tail is null) _hpf.Reset();
                long cursor = _ring.MarkCommandCommitted(tail);
                _muteEndCursor = cursor;
                _lastSpeechOnsetCursor = cursor;
                _lastEarlybirdFedCursor = _ring.WriteCursor;
                _emittedIdleResetForSilence = false;
            }
            else
            {
                _lastSpeechOnsetCursor = Math.Max(_muteEndCursor, _ring.LastCommittedCursor);
                _lastVoiceMeterUpdateAt = double.NegativeInfinity;
                _lastEmittedVoiceLevel = 0f;
            }
        }

        if (muted)
        {
            _appState.PopoverMetrics.UpdateMicLevelIfVisible(0f);
            _appState.VoiceMeter.Reset();
            return;
        }

        _silero.Reset();
        bool usingEb;
        lock (_stateLock)
        {
            usingEb = _usingEarlybird;
            _latestEarlybirdUpdate = null;
            _lastProcessedTranscriptLength = 0;
        }
        if (usingEb)
        {
            _earlybird.ResetStream();
            ResetEarlybirdGate();
        }
        else
        {
            _windowsSpeech.ResetBuffer();
        }
        if (hasSpeaker) _talkOver.GiveFloor(samples => IngestAudioFrame16k(samples, []));
    }

    // MARK: - Talking over Benson

    private readonly TalkOverMonitor _talkOver = new();
    private ITtsPlayer? _voice;
    /// <summary>What is being said now and what was said just before.</summary>
    private readonly List<string> _saying = [];
    /// <summary>Something else was playing through the speakers when Benson began to speak.</summary>
    private bool _playedBeforeReply;
    /// <summary>How loud the last few commands were: the user's usual level at this microphone.</summary>
    private readonly Queue<float> _recentLevels = new();

    /// <summary>
    /// While <paramref name="voice"/> speaks, the microphone stays closed to everything but <see cref="TalkOverMonitor"/>,
    /// which hears it together with what is played: somebody speaking to Benson over a reply cuts it off. A voice that
    /// cannot tell what it plays never calls, and cannot be talked over.
    /// </summary>
    public void FollowReplies(ITtsPlayer voice)
    {
        _voice = voice;
        voice.Listener = this;
    }

    void IReplyListener.OutputOpened() => _talkOver.OutputOpened();

    void IReplyListener.Ended(double seconds)
    {
        lock (_audioLock)
        {
            ForgetEchoTailLocked();
            if (_isMutedForTts) _echoTailFrom = seconds + EchoTailGuardSeconds;
        }
    }

    private void ForgetEchoTailLocked()
    {
        _echoTailFrom = double.PositiveInfinity;
        _echoTailStart = null;
    }

    /// <summary>For tests: how much was recorded so far, and from where on a command may use it.</summary>
    internal long RecordedSamples => _ring.WriteCursor;
    internal long EarliestUsable { get { lock (_audioLock) return Math.Max(_muteEndCursor, _ring.LastCommittedCursor); } }

    /// <summary>
    /// The moment between a reply and the open microphone is recorded, and nothing listens to it: "Go to YouTube", said
    /// right after a reply, was "to YouTube" without it.
    /// </summary>
    private void RecordEchoTail(float[] samples, short[] pcm16k, double seconds)
    {
        lock (_audioLock)
        {
            if (!_isMutedForTts || seconds < _echoTailFrom) return;
            float[] heard = samples.Length > 0 ? samples.ToArray() : Array.ConvertAll(pcm16k, s => s / 32_768f);
            if (heard.Length == 0) return;
            if (_echoTailStart is null)
            {
                _hpf.Reset();
                _echoTailStart = _ring.WriteCursor;
            }
            _hpf.ProcessInPlace(heard);
            _ring.Append(Array.ConvertAll(heard, v => (short)Math.Clamp(MathF.Round(v * 32_768f), -32_768f, 32_767f)));
        }
    }

    void IReplyListener.Played(ReadOnlySpan<float> samples, double seconds) => _talkOver.Played(samples, seconds);

    /// <summary>The question on the confirmation card, while it waits for an answer.</summary>
    private (bool IsOpen, PendingConfirmation? Question) OpenQuestion =>
        _appState.Phase == JarvisPhase.Confirming ? (true, _appState.PendingConfirmation) : (false, null);

    void IReplyListener.Speaking(string sentence)
    {
        lock (_audioLock) ForgetEchoTailLocked();
        var question = OpenQuestion;
        string saying;
        float? usual;
        lock (_stateLock)
        {
            if (!_isRunning) return;
            if (_saying.Count > 1) _saying.RemoveAt(0);
            _saying.Add(sentence);
            saying = string.Join(' ', _saying);
            usual = _recentLevels.Count == 0 ? null : _recentLevels.Order().ElementAt(_recentLevels.Count / 2);
        }
        var context = new TalkOverContext
        {
            WakeWord = _appState.WakeWord,
            NeedsWakeWord = !_appState.IsSessionAwake || _playedBeforeReply,
            IsConfirming = question.IsOpen,
            Reply = saying,
            UsualLevel = usual
        };
        _ = Task.Run(() =>
        {
            // Not loaded yet only the first time.
            if (_earlybird.SharedModel() is not { } model) return;
            lock (_audioLock)
            {
                if (!_isMutedForTts) return;
            }
            var openings = TalkOverPolicy.OpeningTokens(model.Tokenizer, context.WakeWord);
            _talkOver.Listen(() => TalkOverPolicy.MakeStream(model, context.WakeWord, openings), e => HandleTalkOver(e, question));
            _talkOver.Update(context);
        });
    }

    /// <param name="question">The one that was open when Benson began to say what was spoken over.</param>
    internal void HandleTalkOver(TalkOverEvent e, (bool IsOpen, PendingConfirmation? Question) question)
    {
        // The reply may have ended, or been stopped another way, since.
        lock (_audioLock)
        {
            if (!_isMutedForTts) return;
        }
        if (_voice is not { } voice) return;
        switch (e.Kind)
        {
            case TalkOverEventKind.Lower:
                voice.SpeakSoftly(true);
                break;
            case TalkOverEventKind.Raise:
                voice.SpeakSoftly(false);
                break;
            case TalkOverEventKind.Hush:
                _appState.AppendLog("Spoken over: going quiet");
                voice.GiveWay();
                if (e.IsStop && (_hasRunningTask() || _appState.Phase == JarvisPhase.Confirming))
                {
                    // Everything ends here: the word is not to be heard a second time.
                    _talkOver.Stop();
                    lock (_stateLock) _lastEmergencyStopAt = NowSeconds();
                    EmergencyStopRequested?.Invoke();
                }
                break;
            case TalkOverEventKind.Quiet:
                voice.ReopenMicrophone();
                break;
            case TalkOverEventKind.TakeOver when question != OpenQuestion:
                // "Yes, do that", said just before the question came up, is no answer to it.
                _talkOver.ForgetSpeech();
                break;
            case TalkOverEventKind.TakeOver:
                _appState.AppendLog("Spoken over: listening");
                _talkOver.ClaimFloor();
                voice.GiveWay();
                // They spoke to Benson in the middle of a conversation: no need to say its name first.
                _appState.IsSessionAwake = true;
                OpenMicUsed();
                voice.ReopenMicrophone();
                break;
        }
    }

    internal void NoteLevel(ReadOnlySpan<short> command)
    {
        float level = TalkOverSession.Level(command);
        if (level <= -70) return;
        lock (_stateLock)
        {
            _recentLevels.Enqueue(level);
            if (_recentLevels.Count > 5) _recentLevels.Dequeue();
        }
    }

    public void ResetForConfirmation()
    {
        bool running;
        lock (_stateLock)
        {
            CancelAndDispose(ref _plainYesCts);
            CancelAndDispose(ref _messageAnswerCts);
            CancelAndDispose(ref _spokenAnswerCts);
            _messageAnswer = string.Empty;
            _messageAnswerStart = _ring.WriteCursor;
            _confirmationArmedAt = NowSeconds() + ConfirmationArmDelaySeconds;
            running = _isRunning;
        }
        if (running)
        {
            BeginRecognitionSession();
            HearSpokenAnswer();
        }
    }

    public void MarkEmergencyStop()
    {
        lock (_stateLock)
        {
            _lastEmergencyStopAt = NowSeconds();
            CancelAndDispose(ref _cloudRefineCts);
            CancelAndDispose(ref _steeringRefineCts);
            _hasActiveCloudRefine = false;
            _activeRefineId = Guid.NewGuid();
            _isCommittingCommand = false;
        }
    }

    public void CancelPendingCaptureForExternalCommand()
    {
        bool resetSession = false;
        lock (_stateLock)
        {
            CancelAndDispose(ref _silenceTimerCts);
            CancelAndDispose(ref _cloudRefineCts);
            CancelPendingBareWakeLocked();
            _hasActiveCloudRefine = false;
            _activeRefineId = Guid.NewGuid();
            _isCommittingCommand = false;
            _lastCommittedWavData = null;
            if (_isCommandActive)
            {
                SetCommandActiveLocked(false);
                _isSteeringCapture = false;
                _latestCommandText = string.Empty;
                _lastNormalizedCommand = string.Empty;
                _hasSentEndAudioFlush = false;
                resetSession = _isRunning;
            }
        }
        MarkCommandCommitted();
        if (resetSession) BeginRecognitionSession();
    }

    public void ResetTranscriptBufferForIdle()
    {
        bool shouldReset = false;
        bool usingEb = false;
        lock (_stateLock)
        {
            if (!_isCommandActive)
            {
                shouldReset = true;
                usingEb = _usingEarlybird;
                _latestEarlybirdUpdate = null;
                _lastProcessedTranscriptLength = 0;
            }
        }

        if (shouldReset)
        {
            _silero.Reset();
            if (usingEb)
            {
                _earlybird.ResetStream();
                ResetEarlybirdGate();
            }
            else if (_isRunning)
            {
                _windowsSpeech.ResetBuffer();
            }
            lock (_audioLock)
            {
                _vad.Reset();
                long committed = _ring.MarkCommandCommitted();
                _lastSpeechOnsetCursor = Math.Max(_muteEndCursor, committed);
                _lastResumeNotifyAt = double.NegativeInfinity;
            }
        }
    }

    /// <summary>Something was said to Benson, or a key or button started it: the time (<see cref="OpenMicWindow"/>) starts again.</summary>
    internal void OpenMicUsed()
    {
        lock (_stateLock)
        {
            if (_openMicTimerCts is null) _openMic = new OpenMicWindow(NowSeconds());
            _openMic.Used(NowSeconds());
        }
        WatchOpenMic();
    }

    /// <summary>The rest of a command that already counted, or one that came another way.</summary>
    public void OpenMicStillInUse()
    {
        bool isWatched;
        lock (_stateLock)
        {
            isWatched = _openMicTimerCts is not null;
            if (!isWatched) _openMic = new OpenMicWindow(NowSeconds());
            _openMic.StillInUse(NowSeconds());
        }
        if (!isWatched) WatchOpenMic();
    }

    /// <summary>A sentence for someone else.</summary>
    private void OpenMicHeardSideTalk()
    {
        lock (_stateLock) _openMic.HeardSideTalk();
        WatchOpenMic(firstLookAfter: 0.5);
    }

    /// <summary>What just counted as use was for someone else after all: a helper or the model said so.</summary>
    public void TakeBackOpenMicUse()
    {
        lock (_stateLock) _openMic.TakeBackUse();
        WatchOpenMic(firstLookAfter: 0.5);
    }

    private const double OpenMicLookSeconds = 5.0;

    private void WatchOpenMic(double firstLookAfter = OpenMicLookSeconds)
    {
        CancellationTokenSource timer;
        lock (_stateLock)
        {
            CancelAndDispose(ref _openMicTimerCts);
            if (_disposed || !_appState.IsSessionAwake) return;
            timer = _openMicTimerCts = new CancellationTokenSource();
        }
        var token = timer.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                double wait = firstLookAfter;
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(wait), token).ConfigureAwait(false);
                    if (CloseOpenMicIfUnused(NowSeconds(), token)) return;
                    wait = OpenMicLookSeconds;
                }
            }
            catch (OperationCanceledException) { }
        }, token);
    }

    /// <summary>
    /// Ends the open mic once Benson has not been used for as long as Settings says. Never while it works, asks,
    /// answers or hears someone out. True when it is closed.
    /// </summary>
    internal bool CloseOpenMicIfUnused(double now, CancellationToken timer = default)
    {
        bool isBusy = _hasRunningTask() || IsTtsSpeaking?.Invoke() == true || _appState.ReplyText is not null ||
                      _appState.Phase is JarvisPhase.Thinking or JarvisPhase.Acting or JarvisPhase.Confirming;
        int minutes = _appState.OpenMicMinutes;
        OpenMicWindow.Ending? ending;
        lock (_stateLock)
        {
            timer.ThrowIfCancellationRequested();
            if (_disposed || !_appState.IsSessionAwake)
            {
                CancelAndDispose(ref _openMicTimerCts);
                return true;
            }
            if (isBusy)
            {
                _openMic.StillInUse(now);
                return false;
            }
            if (_isCommandActive || _appState.Phase == JarvisPhase.Listening) return false;
            ending = _openMic.EndingAt(now, minutes);
            if (ending is null) return false;
            CancelAndDispose(ref _openMicTimerCts);
            _appState.IsSessionAwake = false;
        }
        if (_appState.Phase == JarvisPhase.Error) _appState.Phase = JarvisPhase.Sleeping;
        ResetVoiceMeter();
        ShortAnswerWindow.Close();
        if (_appState.EnableChimes) _cues.Play(SoundCue.SessionClosed);
        _appState.AppendLog(ending == OpenMicWindow.Ending.Silence
            ? $"Standby: not used for {OpenMicWindow.Label(minutes)}"
            : "Standby: the talk is with someone else");
        SessionSlept?.Invoke();
        return true;
    }

    public void ForceSleep()
    {
        bool running;
        lock (_stateLock)
        {
            CancelAndDispose(ref _silenceTimerCts);
            CancelAndDispose(ref _openMicTimerCts);
            CancelPendingBareWakeLocked();
            CancelAndDispose(ref _cloudRefineCts);
            CancelAndDispose(ref _steeringRefineCts);
            _hasActiveCloudRefine = false;
            _activeRefineId = Guid.NewGuid();
            _isCommittingCommand = false;
            ResetCaptureFieldsLocked();
            _lastLiveScrollDirection = null;
            _lastLiveScrollAt = double.NegativeInfinity;
            _lastCommittedWavData = null;
            running = _isRunning;
        }

        MarkCommandCommitted();
        _appState.IsSessionAwake = false;
        if (!_hasRunningTask() || _appState.Phase is JarvisPhase.Listening or JarvisPhase.Error)
        {
            _appState.Phase = JarvisPhase.Sleeping;
            if (!_appState.IsScreenRecording && (_appState.ScreenRecordingCountdown ?? 0) == 0)
            {
                _appState.LiveStatusText = string.Empty;
            }
        }
        ResetVoiceMeter();

        if (running) BeginRecognitionSession();
        SessionSlept?.Invoke();
    }

    public byte[]? ConsumeLatestCommandWav()
    {
        lock (_stateLock)
        {
            var data = _lastCommittedWavData;
            _lastCommittedWavData = null;
            return data;
        }
    }

    /// <summary>How the command being handed over was addressed to Benson, once.</summary>
    public SpokenAddress? ConsumeLatestAddress()
    {
        lock (_stateLock)
        {
            var address = _lastCommittedAddress;
            _lastCommittedAddress = null;
            return address;
        }
    }

    /// <summary>The same for the command still being said.</summary>
    public SpokenAddress? CurrentAddress()
    {
        lock (_stateLock) return CurrentAddressLocked();
    }

    private SpokenAddress? CurrentAddressLocked() =>
        _isCommandActive && _capturedViaWakeWord && !_capturedViaManualTrigger && !_capturedViaPushToTalk
            ? _captureAddress
            : null;

    /// <summary>
    /// The last sentence was only about Benson. What the same people went on to say is not for Benson either, so it is
    /// dropped, captured or still being transcribed, and Benson sleeps again if that sentence woke it. If the name was
    /// said again since then, that command stands and the session stays awake for it.
    /// </summary>
    public void DropTalkAfterMention(bool thenSleep)
    {
        bool isAddressedSince;
        lock (_stateLock)
        {
            // It was no command, so what follows is not the rest of one.
            _lastOwnCommandHandedOffAt = 0;
            isAddressedSince =
                (_isCommandActive && (_capturedViaWakeWord || _capturedViaManualTrigger || _capturedViaPushToTalk)) ||
                (_namedSteeringCts is not null && ReferenceEquals(_namedSteeringCts, _steeringRefineCts)) ||
                (_isCommittingCommand && !_isCommitFromOpenMic);
            if (!isAddressedSince)
            {
                CancelAndDispose(ref _steeringRefineCts);
                if (thenSleep) _appState.IsSessionAwake = false;
            }
        }
        if (!isAddressedSince)
        {
            CancelPendingCaptureForExternalCommand();
            TakeBackOpenMicUse();
        }
        ResetTranscriptBufferForIdle();
        if (isAddressedSince || !thenSleep) return;
        ResetVoiceMeter();
        ShortAnswerWindow.Close();
        SessionSlept?.Invoke();
    }

    /// <summary>
    /// Public entry point for deterministic unit testing of transcript routing, endpointing,
    /// confirmation guard, sleep, stop, and Earlybird guess speculation.
    /// </summary>
    public void HandleTranscriptForTest(string text, bool isFinal, EarlybirdUpdate? ebUpdate = null)
    {
        string effectiveText = text ?? string.Empty;
        if (ebUpdate is not null)
        {
            lock (_stateLock)
            {
                _latestEarlybirdUpdate = ebUpdate;
            }
            if (effectiveText.Length == 0 && !string.IsNullOrEmpty(ebUpdate.Text))
            {
                effectiveText = ebUpdate.Text;
            }
        }

        if (effectiveText.Length > 0)
        {
            HandleTranscriptInternal(effectiveText, isFinal);
        }

        if (ebUpdate is { Guess.Count: > 0 })
        {
            TryEmitEarlybirdGuessSpeculativeTarget(ebUpdate);
        }

        if (isFinal)
        {
            bool shouldCommit;
            lock (_stateLock)
            {
                shouldCommit = _isCommandActive && _latestCommandText.Length > 0 && !_capturedViaPushToTalk;
            }
            if (shouldCommit)
            {
                CommitCommand();
            }
        }
    }

    private void OnAudioFrameCaptured16k(float[] samples, short[] pcm16k) =>
        HandleAudioFrame16k(samples, pcm16k);

    public void HandleAudioFrame16k(float[] samples, short[] pcm16k) => HandleAudioFrame16k(samples, pcm16k, NowSeconds());

    /// <param name="seconds">When the microphone heard it, by <see cref="IReplyListener.Clock"/>.</param>
    internal void HandleAudioFrame16k(float[] samples, short[] pcm16k, double seconds)
    {
        samples ??= [];
        pcm16k ??= [];
        RecordEchoTail(samples, pcm16k, seconds);
        if (_talkOver.IsOn)
        {
            float[] heard = samples.Length > 0 ? samples.ToArray() : Array.ConvertAll(pcm16k, s => s / 32_768f);
            if (_talkOver.Hear(heard, seconds)) return;
        }
        IngestAudioFrame16k(samples, pcm16k);
    }

    private void IngestAudioFrame16k(float[] samples, short[] pcm16k)
    {
        if (samples.Length == 0 && pcm16k.Length == 0) return;
        if (pcm16k.Length == 0) pcm16k = Array.ConvertAll(samples, v => (short)Math.Clamp(MathF.Round(v * 32_768f), -32_768f, 32_767f));

        bool muted;
        bool usingEb;
        lock (_audioLock)
        {
            muted = _isMutedForTts;
            usingEb = _usingEarlybirdGate;
        }
        if (muted) return;

        if (!usingEb && pcm16k.Length > 0)
        {
            bool running;
            lock (_stateLock) running = _isRunning;
            if (running)
            {
                _windowsSpeech.FeedAudio16k(pcm16k);
            }
        }

        float? emitLevel = null;
        float? emitVoiceLevel = null;
        int? emitSilenceMs = null;
        bool emitResumed = false;
        short[]? emitEarlybirdChunk = null;
        bool emitEarlybirdIdleReset = false;

        double now = NowSeconds();
        bool useSilero = _appState.UseSileroVad;
        bool wantsVoiceMeter = WantsLiveVoiceMeter();

        lock (_audioLock)
        {
            int count = samples.Length > 0 ? samples.Length : pcm16k.Length;
            if (_hpFloatScratch.Length < count)
            {
                _hpFloatScratch = new float[count];
                _hpInt16Scratch = new short[count];
            }

            var fSpan = _hpFloatScratch.AsSpan(0, count);
            if (samples.Length > 0)
            {
                samples.AsSpan(0, count).CopyTo(fSpan);
            }
            else
            {
                const float inv = 1.0f / 32768.0f;
                for (int i = 0; i < count; i++) fSpan[i] = pcm16k[i] * inv;
            }

            _hpf.ProcessInPlace(fSpan);

            float rms = PcmRingBuffer.ComputeRms(fSpan);

            if (useSilero && _silero.IsReadyForAudioTap)
            {
                _silero.PushAudioFloat16k(fSpan);
            }

            var iSpan = _hpInt16Scratch.AsSpan(0, count);
            for (int i = 0; i < count; i++)
            {
                float scaled = Math.Clamp(MathF.Round(fSpan[i] * 32768.0f, MidpointRounding.AwayFromZero), -32768.0f, 32767.0f);
                iSpan[i] = (short)scaled;
            }
            _ring.Append(iSpan);

            long totalWritten = _ring.WriteCursor;

            if (_appState.PopoverMetrics.IsVisibleForAudioTap && (now - _lastMeterUpdateAt) >= 0.08)
            {
                _lastMeterUpdateAt = now;
                emitLevel = Math.Min(1.0f, rms * 10.0f);
            }

            if (wantsVoiceMeter)
            {
                if ((now - _lastVoiceMeterUpdateAt) >= 0.055)
                {
                    _lastVoiceMeterUpdateAt = now;
                    float raw = Math.Min(1.0f, rms * 10.0f);
                    float clean = raw < VoiceMeterState.NoiseFloor ? 0f : raw;
                    if (clean > 0f || _lastEmittedVoiceLevel > 0f)
                    {
                        _lastEmittedVoiceLevel = clean;
                        emitVoiceLevel = clean;
                    }
                }
            }
            else if (_lastEmittedVoiceLevel > 0f)
            {
                _lastEmittedVoiceLevel = 0f;
                emitVoiceLevel = 0f;
            }

            bool wasSpeechActive = _vad.IsSpeechActive;
            VadSnapshot? sileroSnap = useSilero ? _silero.LatestSnapshot : null;
            var vadRes = _vad.Update(rms, sileroSnap, now);

            if (_vad.IsFrameSpeech)
            {
                if (vadRes.SpeechOnset)
                {
                    long floorCursor = Math.Max(_muteEndCursor, _ring.LastCommittedCursor);
                    _lastSpeechOnsetCursor = Math.Max(floorCursor, totalWritten - PreRollSamplesOnset);
                }
                if (_isCommandActiveGate && wasSpeechActive && _vad.LastSilentGapSeconds >= 0.16 && (now - _lastResumeNotifyAt) >= 0.15)
                {
                    _lastResumeNotifyAt = now;
                    emitResumed = true;
                }
                _emittedIdleResetForSilence = false;

                if (_usingEarlybirdGate)
                {
                    long chunkStart;
                    if (!_earlybirdGateOpen)
                    {
                        _earlybirdGateOpen = true;
                        _earlybirdTrailingLeft = EarlybirdTrailingSamples;
                        chunkStart = Math.Max(_lastEarlybirdFedCursor, totalWritten - count - EarlybirdPreRollSamples);
                    }
                    else
                    {
                        _earlybirdTrailingLeft = EarlybirdTrailingSamples;
                        chunkStart = Math.Max(_lastEarlybirdFedCursor, totalWritten - count);
                    }
                    if (totalWritten > chunkStart)
                    {
                        emitEarlybirdChunk = _ring.ReadRange(chunkStart, totalWritten, _muteEndCursor);
                        _lastEarlybirdFedCursor = totalWritten;
                    }
                }
            }
            else
            {
                if (vadRes.IsActive && _isCommandActiveGate && vadRes.SilenceDurationMs >= 180.0)
                {
                    emitSilenceMs = (int)vadRes.SilenceDurationMs;
                }

                if (_usingEarlybirdGate)
                {
                    if (_isCommandActiveGate)
                    {
                        long chunkStart = Math.Max(_lastEarlybirdFedCursor, totalWritten - count);
                        if (totalWritten > chunkStart)
                        {
                            emitEarlybirdChunk = _ring.ReadRange(chunkStart, totalWritten, _muteEndCursor);
                            _lastEarlybirdFedCursor = totalWritten;
                        }
                        _earlybirdGateOpen = true;
                        _earlybirdTrailingLeft = EarlybirdTrailingSamples;
                    }
                    else if (_earlybirdGateOpen)
                    {
                        if (_earlybirdTrailingLeft > 0)
                        {
                            int take = Math.Min(count, _earlybirdTrailingLeft);
                            long chunkStart = Math.Max(_lastEarlybirdFedCursor, totalWritten - count);
                            long chunkEnd = Math.Min(totalWritten, chunkStart + take);
                            if (chunkEnd > chunkStart)
                            {
                                emitEarlybirdChunk = _ring.ReadRange(chunkStart, chunkEnd, _muteEndCursor);
                                _lastEarlybirdFedCursor = chunkEnd;
                            }
                            _earlybirdTrailingLeft = Math.Max(0, _earlybirdTrailingLeft - take);
                            if (_earlybirdTrailingLeft == 0)
                            {
                                _earlybirdGateOpen = false;
                            }
                        }
                        else
                        {
                            _earlybirdGateOpen = false;
                        }
                    }
                    else if (!_emittedIdleResetForSilence && _vad.HasSpeech && (now - _vad.LastSpeechAtSeconds) >= EarlybirdIdleResetSeconds)
                    {
                        _emittedIdleResetForSilence = true;
                        emitEarlybirdIdleReset = true;
                    }
                }
            }
        }

        if (emitEarlybirdChunk is { Length: > 0 })
        {
            _earlybird.FeedPcm16(emitEarlybirdChunk);
        }
        if (emitEarlybirdIdleReset)
        {
            HandleEarlybirdIdleSilence();
        }
        if (emitLevel is { } lvl)
        {
            _appState.PopoverMetrics.UpdateMicLevelIfVisible(lvl);
        }
        if (emitVoiceLevel is { } vLvl)
        {
            _appState.VoiceMeter.Update(vLvl);
        }
        if (emitResumed)
        {
            HandleSpeechResumed();
        }
        else if (emitSilenceMs is { } ms)
        {
            HandleAcousticSilence(ms);
        }
    }

    private void OnWindowsTranscriptReceived(string text, bool isFinal)
    {
        lock (_stateLock)
        {
            if (!_isRunning || _usingEarlybird) return;
        }

        if (!string.IsNullOrEmpty(text))
        {
            HandleTranscriptInternal(text, isFinal);
        }

        if (isFinal)
        {
            bool shouldCommit;
            lock (_stateLock)
            {
                shouldCommit = _isCommandActive && _latestCommandText.Length > 0 && !_capturedViaPushToTalk;
            }
            if (shouldCommit)
            {
                CommitCommand();
            }
        }
    }

    private void OnEarlybirdUpdate(EarlybirdUpdate update, ulong expectedGen)
    {
        lock (_stateLock)
        {
            if (!_isRunning || !_usingEarlybird || _earlybirdStreamGeneration != expectedGen || _isCommittingCommand)
                return;
            _latestEarlybirdUpdate = update;
        }

        if (!string.IsNullOrEmpty(update.Text))
        {
            HandleTranscriptInternal(update.Text, isFinal: false);
        }

        if (update.Guess.Count > 0)
        {
            TryEmitEarlybirdGuessSpeculativeTarget(update);
        }
    }

    private void TryEmitEarlybirdGuessSpeculativeTarget(EarlybirdUpdate update)
    {
        SpeculativeTarget? emitted = null;
        lock (_stateLock)
        {
            if (!_isCommandActive || _isSteeringCapture || _isLiveDictating || _hasFiredSpeculativeTarget || _latestCommandText.Length == 0 ||
                !VoiceCommandParsers.IsEarlybirdConfidentForSpeculativePreOpen(update))
                return;

            var confident = new List<string>(update.Guess.Count);
            foreach (var g in update.Guess)
            {
                if (g.Confidence < 0.85f) break;
                if (!string.IsNullOrWhiteSpace(g.Text)) confident.Add(g.Text);
            }
            if (confident.Count == 0) return;

            var predicted = _latestCommandText + " " + string.Join(' ', confident);
            var target = SpokenPlaces.TargetToPreOpen(predicted);
            if (target is not null)
            {
                _hasFiredSpeculativeTarget = true;
                SyncEarlybirdGuessGateLocked();
                emitted = target;
            }
        }

        if (emitted is not null)
        {
            SpeculativeTargetDetected?.Invoke(emitted);
        }
    }

    private void HandleSpeechResumed()
    {
        bool cancelDraft = false;
        lock (_stateLock)
        {
            _hasFiredPerceptionWarmup = false;
            if (_hasFiredSpeculativeDraft)
            {
                _hasFiredSpeculativeDraft = false;
                cancelDraft = true;
            }
            if (_isCommandActive && _hasSentEndAudioFlush)
            {
                _hasSentEndAudioFlush = false;
                _lastCommandChangedAt = NowSeconds();
                int waitMs = VoiceEndpointPolicy.FallbackSilenceMs(_latestCommandText);
                ResetSilenceCommitTimerLocked(waitMs);
            }
        }

        if (cancelDraft)
        {
            SpeculativeDraftCancelled?.Invoke();
        }
    }

    private void HandleEarlybirdIdleSilence()
    {
        lock (_stateLock)
        {
            if (!_isRunning || !_usingEarlybird || _isCommandActive || _appState.Phase == JarvisPhase.Confirming)
                return;
        }
        if (!ResetEarlybirdGateIfIdle())
            return;
        lock (_stateLock)
        {
            if (!_isRunning || !_usingEarlybird || _isCommandActive || _appState.Phase == JarvisPhase.Confirming)
                return;
            _latestEarlybirdUpdate = null;
            _lastProcessedTranscriptLength = 0;
        }
        _earlybird.ResetStream();
    }

    private void HandleAcousticSilence(int silenceMs)
    {
        string? warmupPartial = null;
        (string Partial, bool FromOpen)? draftRequest = null;
        bool commitNow = false;
        bool flushWindows = false;

        lock (_stateLock)
        {
            if (!_isCommandActive || _capturedViaPushToTalk || _latestCommandText.Length == 0)
                return;

            double now = NowSeconds();
            int sinceTextMs = (int)((now - _lastCommandChangedAt) * 1000.0);
            var lex = VoiceLexicon.Active;
            var endpointCfg = lex.Endpoint;
            var engineCfg = _usingEarlybird ? endpointCfg.Earlybird : endpointCfg.Apple;
            bool isTrailing = VoiceEndpointPolicy.HasTrailingContinuationWord(_latestCommandText, lex);
            int wordCount = _latestCommandText.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

            // 0. Turn-1 perception warmup
            if (!_isSteeringCapture && !_isLiveDictating && !_isLiveScrollingPure && !_hasFiredPerceptionWarmup &&
                !isTrailing && silenceMs >= endpointCfg.PerceptionWarmupMs && sinceTextMs >= 120 && wordCount >= 3 &&
                !WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(_latestCommandText))
            {
                _hasFiredPerceptionWarmup = true;
                warmupPartial = _latestCommandText;
            }

            // 1. Speculative draft (skipped when power-constrained)
            if (ShouldUseSpeculativeDraftForModeLocked() &&
                !CurrentPowerPolicy().IsConstrained &&
                !_isSteeringCapture && !_isLiveDictating && !_isLiveScrollingPure && !_hasFiredSpeculativeDraft &&
                !isTrailing &&
                wordCount >= 4 &&
                silenceMs >= engineCfg.SpeculativeDraftMs && sinceTextMs >= 130 &&
                !WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(_latestCommandText) &&
                !VoiceTurnPolicy.IsDirectSleepCommand(_latestCommandText, _appState.WakeWord, lex) &&
                VoiceCommandParsers.ParseLiveScroll(_latestCommandText)?.IsPureScroll != true &&
                VoiceCommandParsers.ParseLiveDictation(_latestCommandText) is null)
            {
                _hasFiredSpeculativeDraft = true;
                bool fromOpen = !_capturedViaWakeWord && !_capturedViaManualTrigger && _appState.IsSessionAwake;
                draftRequest = (_latestCommandText, fromOpen);
            }

            // 2. Prosodic acoustic VAD endpointing table (from shared VoiceLexicon + VoiceEndpointPolicy)
            int targetSilenceMs = VoiceEndpointPolicy.TargetSilenceMs(
                _latestCommandText,
                new VoiceEndpointPolicy.Context(
                    UsingEarlybird: _usingEarlybird,
                    IsSteering: _isSteeringCapture,
                    IsLiveDictating: _isLiveDictating,
                    IsPureLiveScroll: _isLiveScrollingPure && _liveScrolledStepCount > 0),
                lex);

            int minSinceTextMs = (_isLiveScrollingPure && _liveScrolledStepCount > 0) ? 80 : engineCfg.MinSinceTextMs;
            if (silenceMs >= targetSilenceMs && sinceTextMs >= minSinceTextMs && !_hasSentEndAudioFlush)
            {
                _hasSentEndAudioFlush = true;
                if ((_isLiveScrollingPure && _liveScrolledStepCount > 0) || _usingEarlybird)
                {
                    commitNow = true;
                }
                else
                {
                    flushWindows = true;
                    ResetSilenceCommitTimerLocked(150);
                }
            }
        }

        if (warmupPartial is not null) PerceptionWarmupRequested?.Invoke(warmupPartial);
        if (draftRequest is { } dr) SpeculativeDraftRequested?.Invoke(dr.Partial, dr.FromOpen);
        if (flushWindows) _windowsSpeech.Flush();
        if (commitNow) CommitCommand();
    }

    private void HandleTranscriptInternal(string fullText, bool isFinal)
    {
        var lower = fullText.ToLowerInvariant();
        var previewWords = fullText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var preview = previewWords.Length <= 8
            ? string.Join(' ', previewWords)
            : string.Join(' ', previewWords[^8..]);
        _appState.PopoverMetrics.UpdateHeardPreviewIfVisible(preview);

        var wakeWord = _appState.WakeWord;
        double now = NowSeconds();
        var events = new List<Action>();
        bool shouldResetSession = false;
        bool shouldCommit = false;
        bool isUse = false;
        bool playWakeChime = false;
        bool hideReply = false;
        bool setListeningPhase = false;

        lock (_stateLock)
        {
            if (lower.Length < _lastProcessedTranscriptLength)
            {
                _lastProcessedTranscriptLength = 0;
            }
            string tailText = lower.Length > _lastProcessedTranscriptLength
                ? lower[_lastProcessedTranscriptLength..].Trim()
                : string.Empty;

            var lex = VoiceLexicon.Active;

            // 1. Highest priority: verbal confirmation gate (with 350 ms arming delay)
            if (_appState.Phase == JarvisPhase.Confirming)
            {
                if (now < _confirmationArmedAt)
                {
                    _lastProcessedTranscriptLength = lower.Length;
                    return;
                }
                if (_appState.PendingConfirmation is { IsMessage: true } question)
                {
                    if (tailText.Any(char.IsLetter))
                        TakeMessageAnswerOnceSaidLocked(fullText[_lastProcessedTranscriptLength..].Trim(), question);
                    return;
                }
                if (VoiceTurnPolicy.ConfirmationAnswer(tailText, lex) is { } approved)
                {
                    _lastProcessedTranscriptLength = _isRunning ? lower.Length : 0;
                    CancelAndDispose(ref _plainYesCts);
                    events.Add(() => SettleQuestion(approved, tailText));
                    shouldResetSession = _isRunning;
                    goto Dispatch;
                }
                if (VoiceTurnPolicy.IsPlainYes(tailText, wakeWord, lex, PlainYesNeedsName)) AcceptPlainYesOnceAloneLocked();
                else if (tailText.Any(char.IsLetter)) CancelAndDispose(ref _plainYesCts);
                return;
            }

            // 1.5 Explicit multi-word sleep phrases (checked before stop words so "stop listening" sleeps)
            if (!_isLiveDictating && _appState.IsSessionAwake && tailText.Length > 0)
            {
                var cleanTail = WakeWordMatcher.TrimWhitespaceAndPunctuation(tailText);
                bool completingStopListening = (now - _lastEmergencyStopAt) < StopListeningCompletionWindowSeconds && cleanTail == "listening";
                if (!WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(fullText) &&
                    (VoiceTurnPolicy.MatchesUnambiguousSleepPhrase(tailText, lex) || completingStopListening))
                {
                    _lastProcessedTranscriptLength = _isRunning ? lower.Length : 0;
                    _lastLiveScrollDirection = null;
                    _lastLiveScrollAt = double.NegativeInfinity;
                    events.Add(() => SleepRequested?.Invoke());
                    shouldResetSession = _isRunning;
                    goto Dispatch;
                }
            }

            // 2. Standalone / utterance-final STOP / ABORT while actively working
            if (!_isLiveDictating && (_appState.Phase is JarvisPhase.Acting or JarvisPhase.Thinking))
            {
                if (VoiceTurnPolicy.IsExplicitStopIntent(tailText, wakeWord, lex))
                {
                    _lastProcessedTranscriptLength = _isRunning ? lower.Length : 0;
                    _lastEmergencyStopAt = now;
                    events.Add(() => EmergencyStopRequested?.Invoke());
                    shouldResetSession = _isRunning;
                    goto Dispatch;
                }
            }

            // 3. Already capturing an utterance
            if (_isCommandActive)
            {
                if (!_isSteeringCapture &&
                    !_capturedViaWakeWord &&
                    !_capturedViaManualTrigger &&
                    !WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(fullText))
                {
                    var promotedAfter = VoiceTurnPolicy.ExtractAfterWakeWord(fullText, wakeWord, requireDirectAddress: true, lexicon: lex);
                    bool trailingBareWakeOnCommand = promotedAfter is not null &&
                        promotedAfter.Length == 0 &&
                        _latestCommandText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length > 2;
                    if (promotedAfter is not null && !trailingBareWakeOnCommand)
                    {
                        _capturedViaWakeWord = true;
                        _captureAddress = SpokenAddress.Heard(fullText, wakeWord, wokeBenson: false);
                        hideReply = true;
                        setListeningPhase = true;
                        events.Add(() => WakeDetected?.Invoke());
                        if (promotedAfter.Length == 0)
                        {
                            _latestCommandText = string.Empty;
                            _lastNormalizedCommand = string.Empty;
                            _lastCommandChangedAt = now;
                            playWakeChime = true;
                            ResetSilenceCommitTimerLocked(Math.Max(500, lex.Endpoint.EmptyWakeListenMs));
                            goto Dispatch;
                        }
                    }
                }

                // The name often arrives a moment before its 's does.
                if (_captureAddress is { } heard)
                {
                    var again = SpokenAddress.Heard(fullText, wakeWord, heard.WokeBenson);
                    if (again.Lead == heard.Lead && again.Name.Length > heard.Name.Length) _captureAddress = again;
                }

                var cmd = VoiceTurnPolicy.ExtractActiveCommand(fullText, wakeWord, _capturedViaWakeWord, _baselineTextBeforeCapture, lex);
                if (cmd.Length > 0)
                {
                    if (!WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(fullText) &&
                        VoiceTurnPolicy.MatchesUnambiguousSleepPhrase(cmd, lex))
                    {
                        events.Add(() => SleepRequested?.Invoke());
                        shouldResetSession = _isRunning;
                        goto Dispatch;
                    }
                    if (_isSteeringCapture && VoiceTurnPolicy.IsExplicitStopIntent(cmd, wakeWord, lex))
                    {
                        _lastEmergencyStopAt = now;
                        events.Add(() => EmergencyStopRequested?.Invoke());
                        shouldResetSession = _isRunning;
                        goto Dispatch;
                    }

                    var normalized = WakeWordMatcher.NormalizeForTimerComparison(cmd);
                    bool contentChanged = !string.Equals(normalized, _lastNormalizedCommand, StringComparison.Ordinal);
                    _latestCommandText = cmd;

                    if (!_isSteeringCapture &&
                        !_capturedViaWakeWord &&
                        !_capturedViaManualTrigger &&
                        _appState.Phase == JarvisPhase.Sleeping &&
                        !_hasRunningTask() &&
                        !VoiceTurnPolicy.IsTrivialOpenSessionNoise(cmd, wakeWord, lexicon: lex) &&
                        OpenMicAddressee.ShouldShowListeningOrb(cmd, lexicon: lex))
                    {
                        setListeningPhase = true;
                    }

                    if (contentChanged)
                    {
                        _lastNormalizedCommand = normalized;
                        _lastCommandChangedAt = now;
                        if (!isFinal)
                        {
                            _hasSentEndAudioFlush = false;
                            if (_hasFiredSpeculativeDraft)
                            {
                                _hasFiredSpeculativeDraft = false;
                                events.Add(() => SpeculativeDraftCancelled?.Invoke());
                            }
                        }
                    }

                    if (!_isSteeringCapture && !_liveDictationDeclined)
                    {
                        ProcessLiveDictationPartialLocked(cmd, isFinal, events);
                    }

                    if (!_isSteeringCapture && !_isLiveDictating)
                    {
                        if (ProcessLiveScrollPartialLocked(cmd, fullText, now, events))
                        {
                            isUse = true;
                        }
                    }

                    if (!_isSteeringCapture && !_isLiveDictating && !_isLiveScrollingPure && !_hasFiredSpeculativeTarget &&
                        VoiceCommandParsers.IsEarlybirdConfidentForSpeculativePreOpen(_latestEarlybirdUpdate))
                    {
                        var target = SpokenPlaces.TargetToPreOpen(cmd);
                        if (target is not null)
                        {
                            _hasFiredSpeculativeTarget = true;
                            SyncEarlybirdGuessGateLocked();
                            events.Add(() => SpeculativeTargetDetected?.Invoke(target));
                        }
                    }

                    if (contentChanged && !isFinal && !_capturedViaPushToTalk)
                    {
                        ResetSilenceCommitTimerLocked(VoiceEndpointPolicy.FallbackSilenceMs(cmd, lex));
                    }
                }

                if (isFinal && !_capturedViaPushToTalk && _latestCommandText.Length > 0)
                {
                    shouldCommit = true;
                }
                goto Dispatch;
            }

            // 4. Wake-word detection (while dormant, only direct address wakes Benson; mentions never do)
            DormantWakeDecision wakeDecision;
            if (_appState.IsSessionAwake)
            {
                var afterDirect = VoiceTurnPolicy.ExtractAfterWakeWord(fullText, wakeWord, requireDirectAddress: true, lexicon: lex);
                wakeDecision = afterDirect is not null ? DormantWakeDecision.Direct(afterDirect) : DormantWakeDecision.None;
            }
            else
            {
                wakeDecision = VoiceTurnPolicy.ClassifyDormantWake(fullText, wakeWord, lex);
            }

            if (wakeDecision.IsAmbiguousBare)
            {
                if (!WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(fullText))
                {
                    ScheduleBareWakeIfQuietLocked(fullText, lex);
                }
                return;
            }
            CancelPendingBareWakeLocked();

            if (wakeDecision.IsDirect)
            {
                var afterWake = wakeDecision.Command;
                if (WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(fullText))
                {
                    if (!_appState.IsSessionAwake)
                    {
                        _lastProcessedTranscriptLength = lower.Length;
                        return;
                    }
                }
                else
                {
                    bool isMidTask = _hasRunningTask();
                    if (VoiceTurnPolicy.IsDirectSleepCommand(afterWake, wakeWord, lex))
                    {
                        events.Add(() => SleepRequested?.Invoke());
                        shouldResetSession = _isRunning;
                        goto Dispatch;
                    }
                    if (isMidTask && VoiceTurnPolicy.IsExplicitStopIntent(afterWake, wakeWord, lex))
                    {
                        _lastEmergencyStopAt = now;
                        events.Add(() => EmergencyStopRequested?.Invoke());
                        shouldResetSession = _isRunning;
                        goto Dispatch;
                    }
                    var address = SpokenAddress.Heard(fullText, wakeWord, wokeBenson: !_appState.IsSessionAwake);
                    _appState.IsSessionAwake = true;
                    isUse = true;
                    events.Add(() => WakeDetected?.Invoke());
                    events.AddRange(ActivateCommandCaptureLocked(
                        initialCommand: afterWake,
                        asSteering: isMidTask,
                        viaWakeWord: true,
                        manualTrigger: false,
                        baseline: fullText,
                        address: address));
                    goto Dispatch;
                }
            }

            // 5. Open-session follow-up or mid-task steering
            var cleanOpenTail = WakeWordMatcher.TrimWhitespaceAndPunctuation(tailText);
            bool allowShortScrollCue = IsInScrollFlowLocked(now) && cleanOpenTail == "up";
            bool allowShortAnswer = ShortAnswerWindow.IsOpenNow && ShortAnswerWindow.IsShortAnswer(cleanOpenTail, lex);
            bool heldForMedia = _appState.RequireWakeWordDuringMedia && (IsOpenMicHeldForMedia?.Invoke() ?? false);
            if (_appState.IsSessionAwake &&
                !_isCommittingCommand &&
                !_hasActiveCloudRefine &&
                _appState.Phase != JarvisPhase.Confirming &&
                !heldForMedia &&
                tailText.Length > 0)
            {
                if (_appState.Phase == JarvisPhase.Sleeping && !_hasRunningTask())
                {
                    if (tailText.Length >= 3 || allowShortScrollCue || allowShortAnswer)
                    {
                        events.AddRange(ActivateCommandCaptureLocked(
                            initialCommand: fullText,
                            asSteering: false,
                            viaWakeWord: false,
                            manualTrigger: false,
                            baseline: string.Empty));
                    }
                }
                else if (_hasRunningTask() &&
                         cleanOpenTail.Length >= 4 &&
                         !VoiceTurnPolicy.IsTrivialOpenSessionNoise(cleanOpenTail, wakeWord, allowShortAnswers: false, lexicon: lex))
                {
                    events.AddRange(ActivateCommandCaptureLocked(
                        initialCommand: fullText,
                        asSteering: true,
                        viaWakeWord: false,
                        manualTrigger: false,
                        baseline: string.Empty));
                }
            }
        }

    Dispatch:
        if (hideReply) _appState.HideReply();
        if (setListeningPhase) _appState.Phase = JarvisPhase.Listening;
        if (playWakeChime && _appState.EnableChimes) _cues.Play(SoundCue.Wake);
        if (isUse && _appState.IsSessionAwake) OpenMicUsed();
        DispatchEvents(events);
        if (shouldResetSession) BeginRecognitionSession();
        if (shouldCommit) CommitCommand();
    }

    private List<Action> ActivateCommandCaptureLocked(
        string initialCommand,
        bool asSteering,
        bool viaWakeWord,
        bool manualTrigger,
        string baseline,
        SpokenAddress? address = null)
    {
        var events = new List<Action>();
        SetCommandActiveLocked(true);
        _captureBeganAt = NowSeconds();

        if (viaWakeWord || manualTrigger || asSteering)
        {
            CancelAndDispose(ref _cloudRefineCts);
            _hasActiveCloudRefine = false;
            _activeRefineId = Guid.NewGuid();
            _isCommittingCommand = false;
        }

        _isSteeringCapture = asSteering;
        _capturedViaWakeWord = viaWakeWord;
        _capturedViaManualTrigger = manualTrigger;
        _captureAddress = address;
        CancelPendingBareWakeLocked();
        _hasFiredSpeculativeTarget = false;
        _hasFiredSpeculativeDraft = false;
        _hasFiredPerceptionWarmup = false;
        _hasSentEndAudioFlush = false;
        _isLiveDictating = false;
        _liveDictationDeclined = false;
        _liveDictatedWords = [];
        _liveDictationPrefixTyped = false;
        _liveScrolledStepCount = 0;
        _isLiveScrollingPure = false;
        _baselineTextBeforeCapture = baseline;
        SyncEarlybirdGuessGateLocked();
        _latestCommandText = (initialCommand ?? string.Empty).Trim();
        _lastNormalizedCommand = WakeWordMatcher.NormalizeForTimerComparison(_latestCommandText);
        _lastCommandChangedAt = NowSeconds();

        int initialWordCount = _latestCommandText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        double preRoll = initialWordCount == 0
            ? 1.5
            : Math.Min(10.0, Math.Max(2.2, initialWordCount * 0.45 + 1.8));
        MarkCommandStart(preRoll);

        events.Add(() => SpeechOnsetPrewarm?.Invoke());

        if (!asSteering && _latestCommandText.Length > 0)
        {
            ProcessLiveDictationPartialLocked(_latestCommandText, isFinal: false, events);
            if (!_isLiveDictating)
            {
                ProcessLiveScrollPartialLocked(_latestCommandText, baseline.Length == 0 ? _latestCommandText : baseline, _lastCommandChangedAt, events);
            }
            if (!_isLiveDictating && !_isLiveScrollingPure &&
                VoiceCommandParsers.IsEarlybirdConfidentForSpeculativePreOpen(_latestEarlybirdUpdate))
            {
                var target = SpokenPlaces.TargetToPreOpen(_latestCommandText);
                if (target is not null)
                {
                    _hasFiredSpeculativeTarget = true;
                    SyncEarlybirdGuessGateLocked();
                    events.Add(() => SpeculativeTargetDetected?.Invoke(target));
                }
            }
        }

        if (_latestCommandText.Length == 0 && (viaWakeWord || manualTrigger))
        {
            events.Add(() =>
            {
                if (_appState.EnableChimes) _cues.Play(SoundCue.Wake);
            });
        }

        if (!asSteering)
        {
            if (viaWakeWord || manualTrigger)
            {
                bool hide = viaWakeWord;
                events.Add(() =>
                {
                    if (hide) _appState.HideReply();
                    _appState.Phase = JarvisPhase.Listening;
                });
            }
            else if (_latestCommandText.Length > 0 &&
                     _appState.Phase == JarvisPhase.Sleeping &&
                     !_hasRunningTask() &&
                     !VoiceTurnPolicy.IsTrivialOpenSessionNoise(_latestCommandText, _appState.WakeWord) &&
                     OpenMicAddressee.ShouldShowListeningOrb(_latestCommandText))
            {
                events.Add(() => _appState.Phase = JarvisPhase.Listening);
            }
        }

        var lex = VoiceLexicon.Active;
        int waitMs = _latestCommandText.Length == 0
            ? Math.Max(500, lex.Endpoint.EmptyWakeListenMs)
            : VoiceEndpointPolicy.FallbackSilenceMs(_latestCommandText, lex);
        ResetSilenceCommitTimerLocked(waitMs);
        return events;
    }

    private void ScheduleBareWakeIfQuietLocked(string transcript, VoiceLexicon.Resolved lex)
    {
        var key = WakeWordMatcher.NormalizeForTimerComparison(transcript);
        if (string.Equals(_pendingBareWakeKey, key, StringComparison.Ordinal) && _bareWakeTimerCts is not null)
            return;

        CancelPendingBareWakeLocked();
        if (_disposed) return;

        _pendingBareWakeKey = key;
        int delayMs = Math.Max(100, lex.Wake.AmbiguousBareWakeDelayMs);
        int gen = _sessionGeneration;
        var cts = new CancellationTokenSource();
        _bareWakeTimerCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;

                List<Action>? events = null;
                lock (_stateLock)
                {
                    if (_disposed ||
                        _sessionGeneration != gen ||
                        !string.Equals(_pendingBareWakeKey, key, StringComparison.Ordinal) ||
                        _isCommandActive ||
                        _appState.IsSessionAwake)
                    {
                        return;
                    }
                    CancelPendingBareWakeLocked();
                    _appState.IsSessionAwake = true;
                    events = ActivateCommandCaptureLocked(
                        initialCommand: string.Empty,
                        asSteering: false,
                        viaWakeWord: true,
                        manualTrigger: false,
                        baseline: transcript,
                        address: SpokenAddress.Heard(transcript, _appState.WakeWord, wokeBenson: true));
                }

                OpenMicUsed();
                WakeDetected?.Invoke();
                if (events is not null) DispatchEvents(events);
            }
            catch (OperationCanceledException) { }
        }, token);
    }

    /// <summary>
    /// People start sentences with "yes", so it approves only once nothing has followed it, and never while something
    /// plays: a video says "yes" too.
    /// </summary>
    private void AcceptPlainYesOnceAloneLocked()
    {
        if (_plainYesCts is not null) return;
        var cts = new CancellationTokenSource();
        _plainYesCts = cts;
        var token = cts.Token;
        double heardAt = NowSeconds();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    await Task.Delay(80, token).ConfigureAwait(false);
                    if (_appState.Phase != JarvisPhase.Confirming) break;
                    double lastSpeechAt;
                    lock (_audioLock) lastSpeechAt = _vad.HasSpeech ? _vad.LastSpeechAtSeconds : heardAt;
                    if (NowSeconds() - Math.Max(heardAt, lastSpeechAt) < PlainYesSilenceSeconds) continue;
                    if (_appState.RequireWakeWordDuringMedia && (IsOpenMicHeldForMedia?.Invoke() ?? false)) break;

                    bool running;
                    lock (_stateLock)
                    {
                        if (token.IsCancellationRequested) return;
                        CancelAndDispose(ref _plainYesCts);
                        running = _isRunning;
                    }
                    ConfirmationResolved?.Invoke(true);
                    if (running) BeginRecognitionSession();
                    return;
                }
                lock (_stateLock)
                {
                    if (!token.IsCancellationRequested) CancelAndDispose(ref _plainYesCts);
                }
            }
            catch (OperationCanceledException) { }
        }, token);
    }

    /// <summary>
    /// The live words come from a small, quick model that often takes a lone "allow" for another word. So once something
    /// was said and nothing has followed it, it is heard again: by the speech engine for whole sentences, and as one of
    /// the expected answers (<see cref="SpokenAnswer"/>). An answer the live words already gave has closed the question by
    /// then.
    /// </summary>
    private void HearSpokenAnswer()
    {
        var cts = new CancellationTokenSource();
        CancellationToken token;
        long asked;
        lock (_stateLock)
        {
            _spokenAnswerCts = cts;
            token = cts.Token;
            asked = _messageAnswerStart;
        }
        double askedAt = NowSeconds();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(ConfirmationArmDelaySeconds), token).ConfigureAwait(false);
                if (_appState.PendingConfirmation is not { IsMessage: false } question) return;
                double? speechBegan = null;
                double heardUpTo = askedAt;
                while (_appState.Phase == JarvisPhase.Confirming && ReferenceEquals(_appState.PendingConfirmation, question))
                {
                    await Task.Delay(80, token).ConfigureAwait(false);
                    short[] all, word;
                    double saidAt;
                    lock (_audioLock)
                    {
                        double now = NowSeconds();
                        saidAt = _vad.LastSpeechAtSeconds;
                        // Benson reading its own question out says "allow" too.
                        if (_isMutedForTts) (speechBegan, heardUpTo) = (null, now);
                        if (_isMutedForTts || !_vad.HasSpeech || saidAt <= heardUpTo) continue;
                        speechBegan ??= saidAt;
                        if (now - saidAt < SpokenAnswerSilenceSeconds) continue;
                        // From the question on, so that "I would not" before "allow it" still counts.
                        long end = _ring.WriteCursor;
                        all = _ring.ReadRange(Math.Max(asked, end - 8 * 16_000), end, _muteEndCursor);
                        word = _ring.ReadRange(Math.Max(asked, end - (long)((now - speechBegan.Value + 0.5) * 16_000)), end, _muteEndCursor);
                        (speechBegan, heardUpTo) = (null, saidAt);
                    }
                    bool isHeld = _appState.RequireWakeWordDuringMedia && (IsOpenMicHeldForMedia?.Invoke() ?? false);
                    var lexicon = VoiceLexicon.Active;
                    string heard = await HearAgainAsync(all, token).ConfigureAwait(false) ?? string.Empty;
                    if (!isHeld && _usingEarlybird && word.Length <= (SpokenAnswer.LongestSeconds + 0.9) * 16_000 &&
                        VoiceTurnPolicy.ConfirmationAnswer(heard, lexicon) is null &&
                        !VoiceTurnPolicy.IsPlainYes(heard, _appState.WakeWord, lexicon) && _earlybird.SharedModel() is { } model)
                        heard = SpokenAnswer.Hear(word, model, lexicon) ?? heard;
                    if (await TakeSpokenAnswerAsync(heard, saidAt, isHeld, question, token).ConfigureAwait(false)) return;
                }
            }
            catch (OperationCanceledException) { }
        }, token);
    }

    /// <summary>True once <paramref name="heard"/> has settled the question.</summary>
    private async Task<bool> TakeSpokenAnswerAsync(
        string heard, double saidAt, bool isHeld, PendingConfirmation question, CancellationToken token)
    {
        string wakeWord = _appState.WakeWord;
        var lexicon = VoiceLexicon.Active;
        bool? answer = VoiceTurnPolicy.ConfirmationAnswer(heard, lexicon);
        if (answer is null)
        {
            if (!VoiceTurnPolicy.IsPlainYes(heard, wakeWord, lexicon, PlainYesNeedsName))
            {
                if (heard.Any(char.IsLetter) && !isHeld)
                    _appState.AppendLog($"Heard {VoiceTurnPolicy.AnswerForLog(heard)} at the question, which is neither allow nor deny");
                return false;
            }
            // A "yes" counts once nothing has followed it, and never while something plays.
            double left = PlainYesSilenceSeconds - (NowSeconds() - saidAt);
            if (left > 0) await Task.Delay(TimeSpan.FromSeconds(left), token).ConfigureAwait(false);
            lock (_audioLock)
            {
                if (_vad.LastSpeechAtSeconds > saidAt) return false;
            }
            if (isHeld) return false;
            answer = true;
        }
        bool running;
        lock (_stateLock)
        {
            if (token.IsCancellationRequested || _appState.Phase != JarvisPhase.Confirming ||
                !ReferenceEquals(_appState.PendingConfirmation, question)) return true;
            CancelAndDispose(ref _plainYesCts);
            _lastProcessedTranscriptLength = 0;
            running = _isRunning;
        }
        SettleQuestion(answer.Value, heard);
        if (running) BeginRecognitionSession();
        return true;
    }

    /// <summary>A no leaves out the step that was asked about, and the task goes on. "Stop" ends the task.</summary>
    private void SettleQuestion(bool approved, string heard)
    {
        if (!approved && VoiceTurnPolicy.IsExplicitStopIntent(heard, _appState.WakeWord, VoiceLexicon.Active)) EmergencyStopRequested?.Invoke();
        ConfirmationResolved?.Invoke(approved);
    }

    /// <summary>
    /// "Make it friendlier", said about a typed message: once it has been said in full, the voice pack hears it again and
    /// it is handed on. A plain yes or no is still just that.
    /// </summary>
    private void TakeMessageAnswerOnceSaidLocked(string live, PendingConfirmation question)
    {
        if (live != _messageAnswer)
        {
            _messageAnswer = live;
            _messageAnswerChangedAt = NowSeconds();
        }
        if (_messageAnswerCts is not null) return;
        var cts = new CancellationTokenSource();
        _messageAnswerCts = cts;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                if (await HearMessageAnswerAsync(question, token).ConfigureAwait(false) is not { } heard) return;
                bool isHeld = _appState.RequireWakeWordDuringMedia && (IsOpenMicHeldForMedia?.Invoke() ?? false);
                var answer = MessageAnswer.Read(
                    heard, _appState.WakeWord, VoiceLexicon.Active, isHeld, PlainYesNeedsName, _appState.UseLocalAddresseeFilter);
                bool running;
                lock (_stateLock)
                {
                    if (token.IsCancellationRequested) return;
                    CancelAndDispose(ref _messageAnswerCts);
                    _messageAnswer = string.Empty;
                    _messageAnswerStart = _ring.WriteCursor;
                    running = _isRunning;
                }
                if (answer.Kind == MessageAnswerKind.Words) MessageAnswered?.Invoke(answer.Said, answer.MayMeanYes);
                else if (answer.Kind != MessageAnswerKind.NotForBenson) SettleQuestion(answer.Kind == MessageAnswerKind.Yes, heard);
                if (running) BeginRecognitionSession();
            }
            catch (OperationCanceledException) { }
            finally
            {
                lock (_stateLock)
                {
                    if (ReferenceEquals(_messageAnswerCts, cts)) CancelAndDispose(ref _messageAnswerCts);
                }
            }
        }, token);
    }

    /// <summary>The whole answer, once nothing has followed it. Null when the question is gone.</summary>
    private async Task<string?> HearMessageAnswerAsync(PendingConfirmation question, CancellationToken token)
    {
        while (true)
        {
            await Task.Delay(80, token).ConfigureAwait(false);
            if (_appState.Phase != JarvisPhase.Confirming || !ReferenceEquals(_appState.PendingConfirmation, question)) return null;
            string live;
            double lastSaidAt;
            long from;
            lock (_stateLock) (live, lastSaidAt, from) = (_messageAnswer, _messageAnswerChangedAt, _messageAnswerStart);
            short[] pcm;
            lock (_audioLock)
            {
                if (_vad.HasSpeech) lastSaidAt = Math.Max(lastSaidAt, _vad.LastSpeechAtSeconds);
                if (NowSeconds() - lastSaidAt < MessageAnswerSilenceSeconds) continue;
                pcm = _ring.ReadRange(from, _ring.WriteCursor, _muteEndCursor);
            }
            // Without a speech engine for whole sentences, the live words are all there is.
            string heard = await HearAgainAsync(pcm, token).ConfigureAwait(false) ?? live;
            lock (_stateLock)
            {
                // More was said in the meantime.
                if (_messageAnswer != live) continue;
            }
            return heard;
        }
    }

    private async Task<string?> HearAgainAsync(short[] pcm16k, CancellationToken token)
    {
        if (pcm16k.Length < MinSpeechClipSamples) return null;
        try
        {
            string? raw = null;
            if (_appState.UsesSystemSpeechForCommands)
                raw = await _windowsSpeech.TranscribePcm16Async(pcm16k, _appState.SpeechPlan.PrimaryLanguageTag, token).ConfigureAwait(false);
            else if (_parakeet.IsModelDownloaded)
                raw = await _parakeet.TranscribePcm16Async(pcm16k, string.Empty, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return string.IsNullOrWhiteSpace(raw) ? null : raw;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    private void CancelPendingBareWakeLocked()
    {
        CancelAndDispose(ref _bareWakeTimerCts);
        _pendingBareWakeKey = null;
    }

    private bool ProcessLiveScrollPartialLocked(string cmd, string fullText, double now, List<Action> events)
    {
        if (WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(fullText))
        {
            _isLiveScrollingPure = false;
            return false;
        }
        var parsed = VoiceCommandParsers.ParseLiveScrollSteps(cmd, _lastLiveScrollDirection, IsInScrollFlowLocked(now));
        if (parsed is null)
        {
            _isLiveScrollingPure = false;
            return false;
        }

        _isLiveScrollingPure = parsed.IsPureScroll;
        if (parsed.Steps.Count <= _liveScrolledStepCount) return false;

        for (int idx = _liveScrolledStepCount; idx < parsed.Steps.Count; idx++)
        {
            var step = parsed.Steps[idx];
            _lastLiveScrollDirection = step.Direction;
            _lastLiveScrollAt = now;
            events.Add(() => LiveScrollDetected?.Invoke(step));
        }
        _liveScrolledStepCount = parsed.Steps.Count;
        return true;
    }

    private void ProcessLiveDictationPartialLocked(string cmd, bool isFinal, List<Action> events)
    {
        var match = VoiceCommandParsers.ParseLiveDictation(cmd);
        if (match is null) return;
        if (!_capturedViaWakeWord && !_capturedViaManualTrigger && match.TargetBox is null) return;

        var words = match.InitialText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return;

        if (!_isLiveDictating)
        {
            if (words.Length < 2 && !isFinal) return;
            bool accepted = LiveDictationStarted is not null &&
                            (LiveDictationAcceptCheck?.Invoke(match.TargetBox) ?? true);
            if (!accepted)
            {
                _liveDictationDeclined = true;
                return;
            }
            _isLiveDictating = true;
            SyncEarlybirdGuessGateLocked();
            _liveDictatedWords = [];
            _liveDictationPrefixTyped = false;
            var box = match.TargetBox;
            events.Add(() =>
            {
                LiveDictationStarted?.Invoke(box);
                _appState.Phase = JarvisPhase.Acting;
            });
        }

        bool earlybirdFinalConfident = false;
        if (_latestEarlybirdUpdate is { Words.Count: > 0 } ebUpdate)
        {
            var lastW = ebUpdate.Words[^1];
            earlybirdFinalConfident = lastW.Confidence >= 0.96f && lastW.Text.Length >= 3;
        }

        int commitLimit = (isFinal || earlybirdFinalConfident) ? words.Length : Math.Max(0, words.Length - 1);
        var (newWords, nextCommitted) = VoiceCommandParsers.LiveDictationSuffixWords(_liveDictatedWords, words, commitLimit);
        if (newWords.Length == 0) return;

        var chunk = (_liveDictationPrefixTyped ? " " : string.Empty) + string.Join(' ', newWords);
        _liveDictatedWords = nextCommitted;
        _liveDictationPrefixTyped = true;
        events.Add(() => LiveDictationDelta?.Invoke(chunk));
    }

    private void CommitCommand()
    {
        bool steering;
        bool wasLiveDictating;
        bool wasPureLiveScroll;
        bool wasPtt;
        PushToTalkMode? activePttMode;
        bool fromOpenSession;
        string cmd;
        bool wasWakeCaptured;
        string capturedBaseline;
        bool usedEarlybird;
        EarlybirdUpdate? cachedEarlybirdUpdate;
        bool isRunning;
        string[] dictatedSnapshot;
        bool dictatedPrefixSnapshot;
        SpokenAddress? address;
        double beganAt;

        lock (_stateLock)
        {
            beganAt = _captureBeganAt;
            CancelAndDispose(ref _silenceTimerCts);
            address = CurrentAddressLocked();
            SetCommandActiveLocked(false);
            steering = _isSteeringCapture;
            wasLiveDictating = _isLiveDictating;
            wasPureLiveScroll = _isLiveScrollingPure && _liveScrolledStepCount > 0;
            wasPtt = _capturedViaPushToTalk;
            activePttMode = wasPtt ? _pttModeAtCapture : null;
            _capturedViaPushToTalk = false;
            fromOpenSession = !_capturedViaWakeWord && !_capturedViaManualTrigger && !wasPtt && _appState.IsSessionAwake;
            _isCommitFromOpenMic = fromOpenSession;
            _isSteeringCapture = false;
            cmd = _latestCommandText.Trim();
            _latestCommandText = string.Empty;
            wasWakeCaptured = _capturedViaWakeWord;
            capturedBaseline = _baselineTextBeforeCapture;
            usedEarlybird = _usingEarlybird;
            cachedEarlybirdUpdate = _latestEarlybirdUpdate;
            isRunning = _isRunning;
            dictatedSnapshot = _liveDictatedWords;
            dictatedPrefixSnapshot = _liveDictationPrefixTyped;
            ResetCaptureFieldsLocked();
            if (!isRunning)
            {
                _lastProcessedTranscriptLength = 0;
            }
        }

        bool needsGeminiAudio = fromOpenSession && _appState.UsesGoogleHelper;
        bool allowEarlybirdEmptyPtt = usedEarlybird && wasPtt;
        short[] pcmSnapshot = (!wasLiveDictating && (cmd.Length > 0 || allowEarlybirdEmptyPtt) &&
                               (_appState.SttMode != STTProviderMode.WindowsLocal || needsGeminiAudio))
            ? SnapshotCommandAudio()
            : [];
        NoteLevel(pcmSnapshot.Length > 0 ? pcmSnapshot : SnapshotCommandAudio());
        MarkCommandCommitted();
        byte[]? wavForDecision = null;
        if (needsGeminiAudio && pcmSnapshot.Length >= MinSpeechClipSamples)
        {
            int take = Math.Min(pcmSnapshot.Length, MaxGeminiAudioSamples);
            wavForDecision = CloudSttClient.WrapPcm16kMonoInWav(pcmSnapshot.AsSpan(pcmSnapshot.Length - take, take));
        }

        if (wasPureLiveScroll)
        {
            if (!_hasRunningTask() && _appState.Phase == JarvisPhase.Listening)
                _appState.Phase = JarvisPhase.Sleeping;
            _appState.AppendLog($"Live scrolled ($0): {cmd}");
            if (_appState.IsSessionAwake) OpenMicUsed();
            if (isRunning) BeginRecognitionSession();
            return;
        }

        if (wasLiveDictating)
        {
            var match = VoiceCommandParsers.ParseLiveDictation(cmd);
            if (match is not null)
            {
                var words = match.InitialText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var (newWords, _) = VoiceCommandParsers.LiveDictationSuffixWords(dictatedSnapshot, words, words.Length);
                if (newWords.Length > 0)
                {
                    var chunk = (dictatedPrefixSnapshot ? " " : string.Empty) + string.Join(' ', newWords);
                    LiveDictationDelta?.Invoke(chunk);
                }
            }
            LiveDictationFinished?.Invoke();
            if (!_hasRunningTask()) _appState.Phase = JarvisPhase.Sleeping;
            _appState.AppendLog($"Live dictated ($0): {cmd}");
            if (_appState.IsSessionAwake) OpenMicUsed();
            if (isRunning) BeginRecognitionSession();
            return;
        }

        if (cmd.Length == 0 && !allowEarlybirdEmptyPtt)
        {
            if (!steering && _appState.Phase == JarvisPhase.Listening && !_hasRunningTask())
            {
                _appState.Phase = JarvisPhase.Sleeping;
                _appState.LiveStatusText = string.Empty;
            }
            if (isRunning) BeginRecognitionSession();
            return;
        }

        var wakeWord = _appState.WakeWord;
        if (!steering && VoiceTurnPolicy.IsDirectSleepCommand(cmd, wakeWord))
        {
            lock (_stateLock)
            {
                _lastLiveScrollDirection = null;
                _lastLiveScrollAt = double.NegativeInfinity;
            }
            SleepRequested?.Invoke();
            if (isRunning) BeginRecognitionSession();
            return;
        }

        if (steering)
        {
            if (usedEarlybird && isRunning) BeginRecognitionSession();
            if (fromOpenSession && VoiceTurnPolicy.IsTrivialOpenSessionNoise(cmd, wakeWord, allowShortAnswers: false))
            {
                if (!usedEarlybird && isRunning) BeginRecognitionSession();
                return;
            }

            bool wantsSystemRefine = usedEarlybird &&
                                     pcmSnapshot.Length >= MinSpeechClipSamples &&
                                     _appState.UsesSystemSpeechForCommands;
            bool wantsParakeetRefine = !wantsSystemRefine &&
                                       usedEarlybird &&
                                       pcmSnapshot.Length >= MinSpeechClipSamples &&
                                       _parakeet.IsModelDownloaded &&
                                       EarlybirdLocalStt.ShouldRefineWithParakeet(cachedEarlybirdUpdate, cmd, wakeWord, wasWakeCaptured);
            if (wantsSystemRefine || wantsParakeetRefine)
            {
                CancellationToken ct;
                var steerCts = new CancellationTokenSource();
                lock (_stateLock)
                {
                    if (_disposed) return;
                    CancelAndDispose(ref _steeringRefineCts);
                    _steeringRefineCts = steerCts;
                    _namedSteeringCts = address is null ? null : steerCts;
                    ct = steerCts.Token;
                }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var refined = wantsSystemRefine
                            ? await TranscribeWithSystemSpeechAsync(pcmSnapshot, wakeWord, wasWakeCaptured, ct).ConfigureAwait(false)
                            : await TranscribeWithParakeetAsync(pcmSnapshot, wakeWord, wasWakeCaptured, ct).ConfigureAwait(false);
                        if (ct.IsCancellationRequested) return;
                        // Earlybird only knows English, so for another language the system engine's words are kept as they are.
                        var finalNote = refined is { Text.Length: > 0 }
                            ? (wantsSystemRefine ? refined.Value.Text : VoiceCommandParsers.SelectBestRefinedTranscript(cmd, refined.Value.Text))
                            : cmd;
                        if (fromOpenSession && VoiceTurnPolicy.IsTrivialOpenSessionNoise(finalNote, wakeWord, allowShortAnswers: false))
                            return;
                        lock (_stateLock) _lastCommittedWavData = wavForDecision;
                        DeliverSteeringNote(finalNote, fromOpenSession, address, beganAt);
                    }
                    finally
                    {
                        lock (_stateLock)
                        {
                            if (ReferenceEquals(_namedSteeringCts, steerCts)) _namedSteeringCts = null;
                        }
                    }
                }, ct);
            }
            else
            {
                lock (_stateLock) _lastCommittedWavData = wavForDecision;
                DeliverSteeringNote(cmd, fromOpenSession, address, beganAt);
            }

            if (!usedEarlybird && isRunning) BeginRecognitionSession();
            return;
        }

        if (usedEarlybird)
        {
            float cachedMinConf = cachedEarlybirdUpdate is { Words.Count: > 0 }
                ? cachedEarlybirdUpdate.MinCommandWordConfidence(wakeWord, wasWakeCaptured)
                : 0.0f;
            bool isTentativeOpenNoise = fromOpenSession &&
                                        !allowEarlybirdEmptyPtt &&
                                        VoiceTurnPolicy.IsTrivialOpenSessionNoise(cmd, wakeWord);
            if (isTentativeOpenNoise && cachedMinConf >= 0.90f)
            {
                if (isRunning) BeginRecognitionSession();
                ResetPhaseToSleepingIfIdle();
                return;
            }

            Guid refineId;
            CancellationToken ct;
            bool fireWarmup = false;
            lock (_stateLock)
            {
                if (_disposed) return;
                _isCommittingCommand = true;
                _sessionGeneration++;
                if (!isTentativeOpenNoise && !_hasFiredPerceptionWarmup)
                {
                    _hasFiredPerceptionWarmup = true;
                    fireWarmup = true;
                }
                CancelAndDispose(ref _cloudRefineCts);
                refineId = Guid.NewGuid();
                _activeRefineId = refineId;
                var refineCts = new CancellationTokenSource();
                _cloudRefineCts = refineCts;
                ct = refineCts.Token;
                _hasActiveCloudRefine = true;
            }

            _earlybird.SuppressUpdatesForCurrentGeneration();
            if (fireWarmup) PerceptionWarmupRequested?.Invoke(cmd);
            bool promoteOpenThinking = fromOpenSession &&
                !isTentativeOpenNoise &&
                !VoiceTurnPolicy.ShouldDropOpenMicCommand(cmd, filterEnabled: _appState.UseLocalAddresseeFilter);
            if (!fromOpenSession || promoteOpenThinking) _appState.Phase = JarvisPhase.Thinking;

            // A language the voice pack does not cover: the system speech engine transcribes the command.
            bool useSystemSpeech = !isTentativeOpenNoise &&
                                   pcmSnapshot.Length >= MinSpeechClipSamples &&
                                   _appState.UsesSystemSpeechForCommands;
            bool cachedWantsParakeet = !isTentativeOpenNoise &&
                                       !useSystemSpeech &&
                                       _parakeet.IsModelDownloaded &&
                                       pcmSnapshot.Length >= MinSpeechClipSamples &&
                                       EarlybirdLocalStt.ShouldRefineWithParakeet(cachedEarlybirdUpdate, cmd, wakeWord, wasWakeCaptured);

            _ = Task.Run(async () =>
            {
                CancellationTokenSource? localCts = null;
                try
                {
                    if (ct.IsCancellationRequested) return;
                    try
                    {
                        localCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                    var localCt = localCts.Token;
                    Task<(string Text, int LatencyMs, SpokenAddress? Address)?>? speculativeSystem = useSystemSpeech
                        ? TranscribeWithSystemSpeechAsync(pcmSnapshot, wakeWord, wasWakeCaptured, localCt)
                        : null;
                    Task<(string Text, int LatencyMs, SpokenAddress? Address)?>? speculativeParakeet = cachedWantsParakeet
                        ? TranscribeWithParakeetAsync(pcmSnapshot, wakeWord, wasWakeCaptured, localCt)
                        : null;
                    EarlybirdUpdate? flushed = null;
                    try
                    {
                        flushed = await _earlybird.FinishCurrentUtteranceAsync(localCt).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { return; }
                    catch { }

                    var finalUpdate = flushed ?? cachedEarlybirdUpdate;
                    if (localCt.IsCancellationRequested || !IsActiveRefine(refineId)) return;

                    bool restartEb;
                    lock (_stateLock) restartEb = !_isCommandActive && _usingEarlybird && _isRunning;
                    if (restartEb) BeginRecognitionSession();

                    string resolvedCmd = cmd;
                    if (finalUpdate is { Text.Length: > 0 })
                    {
                        var extracted = VoiceTurnPolicy.ExtractActiveCommand(finalUpdate.Text, wakeWord, wasWakeCaptured, capturedBaseline);
                        if (extracted.Length > 0) resolvedCmd = extracted;
                    }

                    float minConf = finalUpdate is { Words.Count: > 0 }
                        ? finalUpdate.MinCommandWordConfidence(wakeWord, wasWakeCaptured)
                        : 0.0f;
                    int confPct = (int)MathF.Round(minConf * 100.0f);

                    if (fromOpenSession && VoiceTurnPolicy.IsTrivialOpenSessionNoise(resolvedCmd, wakeWord))
                    {
                        ClearCommittingIfCurrent(refineId);
                        ResetPhaseToSleepingIfIdle();
                        return;
                    }

                    if (minConf >= 0.98f && VoiceTurnPolicy.IsDirectSleepCommand(resolvedCmd, wakeWord))
                    {
                        ClearCommittingIfCurrent(refineId);
                        SleepRequested?.Invoke();
                        return;
                    }

                    (string Text, int LatencyMs, string Label, SpokenAddress? Address)? refinedResult = null;
                    if (speculativeSystem is not null)
                    {
                        var sys = await speculativeSystem.ConfigureAwait(false);
                        if (sys is { } sr) refinedResult = (sr.Text, sr.LatencyMs, "system speech", sr.Address);
                    }

                    if (refinedResult is null && speculativeSystem is null)
                    {
                        // Do not cancel a prestarted speculative Parakeet task after finalizing Earlybird.
                        if (speculativeParakeet is not null)
                        {
                            var pk = await speculativeParakeet.ConfigureAwait(false);
                            if (pk is { } p) refinedResult = (p.Text, p.LatencyMs, "Parakeet", p.Address);
                        }
                        else if (_parakeet.IsModelDownloaded &&
                                 pcmSnapshot.Length >= MinSpeechClipSamples &&
                                 EarlybirdLocalStt.ShouldRefineWithParakeet(finalUpdate, resolvedCmd, wakeWord, wasWakeCaptured))
                        {
                            var pk = await TranscribeWithParakeetAsync(pcmSnapshot, wakeWord, wasWakeCaptured, localCt).ConfigureAwait(false);
                            if (pk is { } p) refinedResult = (p.Text, p.LatencyMs, "Parakeet", p.Address);
                        }
                    }

                    if (localCt.IsCancellationRequested || !IsActiveRefine(refineId)) return;

                    if (refinedResult is { Text.Length: > 0 } r)
                    {
                        // Prefer the full Parakeet transcript (keeping only the >35% clipping guard) instead of
                        // span-splicing over confident-but-wrong Earlybird 4-bit words. Earlybird only knows English,
                        // so a system speech transcript in another language is kept as it is.
                        var (chosenText, usedRefined) = speculativeSystem is not null
                            ? (r.Text, true)
                            : VoiceCommandParsers.SelectBestRefinedTranscriptDetailed(resolvedCmd, r.Text);
                        _appState.AppendLog(usedRefined
                            ? $"STT (Earlybird {confPct}% -> {r.Label} {r.LatencyMs}ms): {chosenText}"
                            : $"STT (kept Earlybird {confPct}% - {r.Label} clipped '{r.Text}'): {chosenText}");
                        ClearCommittingIfCurrent(refineId);
                        if (VoiceTurnPolicy.IsDirectSleepCommand(chosenText, wakeWord))
                        {
                            SleepRequested?.Invoke();
                            return;
                        }
                        lock (_stateLock) _lastCommittedWavData = wavForDecision;
                        if (chosenText.Length > 0)
                        {
                            // Open mic: the name may only show in this final wording.
                            var heardAs = address ?? (fromOpenSession && usedRefined ? r.Address : null);
                            DispatchFinalText(chosenText, fromOpenSession, activePttMode, heardAs);
                        }
                        else if (!_hasRunningTask())
                        {
                            _appState.Phase = JarvisPhase.Sleeping;
                            _appState.LiveStatusText = string.Empty;
                        }
                    }
                    else
                    {
                        ClearCommittingIfCurrent(refineId);
                        if (VoiceTurnPolicy.IsDirectSleepCommand(resolvedCmd, wakeWord))
                        {
                            SleepRequested?.Invoke();
                            return;
                        }
                        if (resolvedCmd.Length == 0)
                        {
                            if (!_hasRunningTask())
                            {
                                _appState.Phase = JarvisPhase.Sleeping;
                                _appState.LiveStatusText = string.Empty;
                            }
                            return;
                        }
                        _appState.AppendLog($"STT (Earlybird {confPct}% \u00B7 0ms): {resolvedCmd}");
                        lock (_stateLock) _lastCommittedWavData = wavForDecision;
                        DispatchFinalText(resolvedCmd, fromOpenSession, activePttMode, address);
                    }
                }
                finally
                {
                    if (localCts is not null)
                    {
                        try { localCts.Cancel(); } catch { }
                        try { localCts.Dispose(); } catch { }
                    }
                    lock (_stateLock)
                    {
                        if (_activeRefineId == refineId)
                        {
                            _hasActiveCloudRefine = false;
                            _isCommittingCommand = false;
                        }
                    }
                }
            }, ct);
            return;
        }

        if (fromOpenSession && VoiceTurnPolicy.IsTrivialOpenSessionNoise(cmd, wakeWord))
        {
            ResetPhaseToSleepingIfIdle();
            if (isRunning) BeginRecognitionSession();
            return;
        }

        _appState.AppendLog($"STT (cmd): {cmd}");
        lock (_stateLock) _lastCommittedWavData = wavForDecision;
        DispatchFinalText(cmd, fromOpenSession, activePttMode, address);

        if (isRunning) BeginRecognitionSession();
    }

    /// <param name="beganAt">When the words began: a long sentence must not be too late because it took long to say.</param>
    private void DeliverSteeringNote(string note, bool fromOpenSession, SpokenAddress? address, double beganAt)
    {
        double? sinceOwnCommand;
        bool isRest;
        lock (_stateLock)
        {
            sinceOwnCommand = _lastOwnCommandHandedOffAt > 0.0
                ? Math.Max(0.0, beganAt - _lastOwnCommandHandedOffAt)
                : null;
            isRest = sinceOwnCommand is { } gap && UnfinishedSentence.IsRest(_lastOwnWords, gap);
        }

        if (fromOpenSession &&
            _appState.UseLocalAddresseeFilter &&
            !isRest &&
            !OpenMicAddressee.AllowsSteering(note, sinceOwnCommand))
        {
            _appState.AppendLog($"Mid-task: ignored speech not addressed to Benson (say \"{_appState.WakeWord}\" to steer)");
            OpenMicHeardSideTalk();
            return;
        }

        lock (_stateLock)
        {
            _lastOwnCommandHandedOffAt = NowSeconds();
            _lastOwnWords = note;
            _lastCommittedAddress = address;
        }
        if (fromOpenSession) OpenMicUsed();
        else OpenMicStillInUse();
        _appState.AppendLog($"STT (steer): {note}");
        SteeringNoteReceived?.Invoke(note, fromOpenSession);
        // It belongs to these words only, whether or not anything asked for it.
        ConsumeLatestAddress();
    }

    private void ResetPhaseToSleepingIfIdle()
    {
        if (!_hasRunningTask() && _appState.Phase is JarvisPhase.Listening or JarvisPhase.Thinking)
        {
            _appState.Phase = JarvisPhase.Sleeping;
            _appState.LiveStatusText = string.Empty;
        }
    }

    private void DispatchFinalText(string text, bool openSession, PushToTalkMode? pttMode, SpokenAddress? address)
    {
        if (pttMode == PushToTalkMode.SmartDictation)
        {
            var cleaned = VoiceCommandParsers.CleanSmartDictation(text);
            if (!_hasRunningTask())
            {
                _appState.Phase = JarvisPhase.Sleeping;
                _appState.LiveStatusText = string.Empty;
            }
            if (cleaned.Length == 0) return;
            _appState.AppendLog($"STT (Smart Dictation): {cleaned}");
            SmartDictationCommitted?.Invoke(cleaned);
        }
        else
        {
            if (openSession &&
                VoiceTurnPolicy.ShouldDropOpenMicCommand(text, filterEnabled: _appState.UseLocalAddresseeFilter))
            {
                _appState.AppendLog($"Open mic: ignored side conversation (say \"{_appState.WakeWord}\" to address Benson)");
                OpenMicHeardSideTalk();
                ResetPhaseToSleepingIfIdle();
                return;
            }

            ShortAnswerWindow.Close();
            if (openSession) OpenMicUsed();
            else OpenMicStillInUse();
            lock (_stateLock)
            {
                _lastOwnCommandHandedOffAt = NowSeconds();
                _lastOwnWords = text;
                _lastCommittedAddress = address;
            }
            CommandCommitted?.Invoke(text, openSession);
            ConsumeLatestAddress();
        }
    }

    private bool ShouldUseSpeculativeDraftForModeLocked() => _appState.SttMode switch
    {
        STTProviderMode.WindowsLocal => true,
        // Earlybird's partial is only worth drafting from when no voice pack refines it and it hears the right language.
        _ => !_appState.IsParakeetInstalled && !_appState.UsesSystemSpeechForCommands
    };

    /// <summary>
    /// Transcribes a command with the system speech engine in the person's language (Windows Speech), for a language
    /// the voice pack does not cover. Null when the engine has nothing.
    /// </summary>
    private async Task<(string Text, int LatencyMs, SpokenAddress? Address)?> TranscribeWithSystemSpeechAsync(
        short[] pcm16k,
        string wakeWord,
        bool capturedViaWakeWord,
        CancellationToken ct)
    {
        if (pcm16k.Length < MinSpeechClipSamples)
            return null;
        long start = Stopwatch.GetTimestamp();
        try
        {
            var raw = await _windowsSpeech.TranscribePcm16Async(pcm16k, _appState.SpeechPlan.PrimaryLanguageTag, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(raw)) return null;
            var cleaned = CleanRefinedTranscript(raw, wakeWord, capturedViaWakeWord);
            if (cleaned.Length == 0) return null;
            int ms = (int)((Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency);
            return (cleaned, ms, capturedViaWakeWord ? null : SpokenAddress.HeardInFinalWording(raw, cleaned, wakeWord));
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            _appState.AppendLog($"System speech transcribe fallback: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The voice pack on the whole command. With the wake word in it, the first pass finds where that ends, and the rest is
    /// heard again on its own (see <see cref="WakeWordAudioCut"/>).
    /// </summary>
    internal async Task<(string Text, int LatencyMs, SpokenAddress? Address)?> TranscribeWithParakeetAsync(
        short[] pcm16k,
        string wakeWord,
        bool capturedViaWakeWord,
        CancellationToken ct)
    {
        if (!_parakeet.IsModelDownloaded || pcm16k.Length < MinSpeechClipSamples)
            return null;
        long start = Stopwatch.GetTimestamp();
        try
        {
            var whole = await _parakeet.TranscribeWordsAsync(pcm16k, ct).ConfigureAwait(false);
            string raw = whole.Text;
            if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(raw)) return null;
            var cleaned = CleanRefinedTranscript(raw, wakeWord, capturedViaWakeWord);
            var address = capturedViaWakeWord ? null : SpokenAddress.HeardInFinalWording(raw, cleaned, wakeWord);
            // Only a wake-word capture is cut after a name further in, behind side talk.
            if (WakeWordAudioCut.CutSamples(whole.Words, wakeWord, pcm16k.Length, leadingOnly: !capturedViaWakeWord) is { } cut)
            {
                var rest = await _parakeet.TranscribeWordsAsync(pcm16k[cut..], ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return null;
                string alone = CleanRefinedTranscript(rest.Text, wakeWord, capturedViaWakeWord: true);
                string behindTheName = CleanRefinedTranscript(raw, wakeWord, capturedViaWakeWord: true);
                cleaned = WakeWordAudioCut.LosesWords(alone, behindTheName) ? behindTheName : alone;
            }
            if (cleaned.Length == 0) return null;
            int ms = (int)((Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency);
            return (cleaned, ms, address);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            _appState.AppendLog($"Parakeet transcribe fallback: {ex.Message}");
            return null;
        }
    }

    internal static string CleanRefinedTranscript(string rawText, string wakeWord, bool capturedViaWakeWord)
    {
        var output = (rawText ?? string.Empty).Trim();
        if (output.Length == 0) return string.Empty;

        if (capturedViaWakeWord)
        {
            var afterLeading = VoiceTurnPolicy.StripLeadingWakeWord(output, wakeWord);
            if (afterLeading is not null)
            {
                output = afterLeading;
            }
            else if (VoiceTurnPolicy.ExtractAfterWakeWord(output, wakeWord, requireDirectAddress: true, wholeUtterance: true) is { } afterWake &&
                     (afterWake.Length > 0 || output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length <= 2))
            {
                output = afterWake;
            }
            else
            {
                bool stripped = false;
                var wakeLow = (wakeWord ?? string.Empty).Trim().ToLowerInvariant();
                IReadOnlyList<string> nearMisses = VoiceLexicon.Active.Wake.NearMisses.TryGetValue(wakeLow, out var lexMisses)
                    ? lexMisses
                    : WakeWordMatcher.PhoneticWakeNearMissesFor(wakeWord ?? string.Empty);
                foreach (var nearMiss in nearMisses)
                {
                    if (output.StartsWith(nearMiss, StringComparison.OrdinalIgnoreCase))
                    {
                        bool rightOk = output.Length == nearMiss.Length || !char.IsLetter(output[nearMiss.Length]);
                        if (rightOk)
                        {
                            output = WakeWordMatcher.TrimWhitespaceAndPunctuation(output[nearMiss.Length..]);
                            stripped = true;
                            break;
                        }
                    }
                }
                if (!stripped)
                {
                    output = CloudSttClient.CleanCloudTranscript(output, wakeWord ?? string.Empty);
                }
            }
        }
        else if (!WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(output))
        {
            var afterDirect = VoiceTurnPolicy.ExtractAfterWakeWord(output, wakeWord, requireDirectAddress: true, wholeUtterance: true);
            if (!string.IsNullOrEmpty(afterDirect))
            {
                output = afterDirect;
            }
            else
            {
                var afterLead = VoiceTurnPolicy.StripLeadingWakeWord(output, wakeWord);
                if (afterLead is not null) output = afterLead;
            }
        }

        return output.Trim().Trim(',').Trim();
    }

    private void BeginRecognitionSession()
    {
        bool usingEb;
        lock (_stateLock)
        {
            if (!_isRunning) return;
            _sessionGeneration++;
            CancelAndDispose(ref _silenceTimerCts);
            CancelPendingBareWakeLocked();
            usingEb = _usingEarlybird;
            _latestEarlybirdUpdate = null;
            _lastProcessedTranscriptLength = 0;
            ResetCaptureFieldsLocked();
        }

        _silero.Reset();
        lock (_audioLock)
        {
            _vad.Reset();
            _lastSpeechOnsetCursor = Math.Max(_muteEndCursor, _ring.LastCommittedCursor);
            _lastResumeNotifyAt = double.NegativeInfinity;
            if (usingEb)
            {
                _earlybirdGateOpen = false;
                _earlybirdTrailingLeft = 0;
                _lastEarlybirdFedCursor = _ring.WriteCursor;
                _emittedIdleResetForSilence = false;
            }
        }

        if (usingEb)
        {
            _earlybird.ResetStream();
        }
        else
        {
            _windowsSpeech.ResetBuffer();
        }
    }

    private void ResetCaptureFieldsLocked()
    {
        SetCommandActiveLocked(false);
        _isSteeringCapture = false;
        _capturedViaWakeWord = false;
        _capturedViaManualTrigger = false;
        _capturedViaPushToTalk = false;
        _captureAddress = null;
        CancelPendingBareWakeLocked();
        _hasFiredSpeculativeTarget = false;
        _hasFiredSpeculativeDraft = false;
        _hasFiredPerceptionWarmup = false;
        _hasSentEndAudioFlush = false;
        _isLiveDictating = false;
        _liveDictationDeclined = false;
        _liveDictatedWords = [];
        _liveDictationPrefixTyped = false;
        _liveScrolledStepCount = 0;
        _isLiveScrollingPure = false;
        _baselineTextBeforeCapture = string.Empty;
        _latestCommandText = string.Empty;
        _lastNormalizedCommand = string.Empty;
        _lastCommandChangedAt = double.NegativeInfinity;
        SyncEarlybirdGuessGateLocked();
    }

    private void ResetSilenceCommitTimerLocked(int ms, bool allowWhilePtt = false)
    {
        CancelAndDispose(ref _silenceTimerCts);
        if (_disposed) return;
        int gen = _sessionGeneration;
        var cts = new CancellationTokenSource();
        _silenceTimerCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(Math.Max(1, ms), token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;
                bool shouldCommit;
                lock (_stateLock)
                {
                    shouldCommit = !_disposed && _isCommandActive && _sessionGeneration == gen && (allowWhilePtt || !_capturedViaPushToTalk);
                }
                if (shouldCommit)
                {
                    CommitCommand();
                }
            }
            catch (OperationCanceledException) { }
        }, token);
    }

    private void ResetEarlybirdGate()
    {
        lock (_audioLock)
        {
            _earlybirdGateOpen = false;
            _earlybirdTrailingLeft = 0;
            _lastEarlybirdFedCursor = _ring.WriteCursor;
            _emittedIdleResetForSilence = false;
        }
    }

    /// <summary>
    /// Confirms the dormant gate is still closed and the 1.6 s idle-reset latch is armed before
    /// resetting Earlybird's KV cache. Keeps <c>_emittedIdleResetForSilence = true</c> and leaves
    /// <c>_lastEarlybirdFedCursor</c> untouched so idle silence resets once instead of every frame
    /// and never wipes the 550 ms speech-onset pre-roll.
    /// </summary>
    private bool ResetEarlybirdGateIfIdle()
    {
        lock (_audioLock)
        {
            if (_isCommandActiveGate || _earlybirdGateOpen || !_emittedIdleResetForSilence)
                return false;
            _earlybirdTrailingLeft = 0;
            return true;
        }
    }

    private void MarkCommandCommitted()
    {
        lock (_audioLock)
        {
            long committed = _ring.MarkCommandCommitted();
            if (_lastSpeechOnsetCursor < committed)
            {
                _lastSpeechOnsetCursor = committed;
            }
        }
    }

    private void MarkFreshManualStart(double marginSeconds = 0.20)
    {
        lock (_audioLock)
        {
            long committed = _ring.MarkFreshManualStart(marginSeconds, _muteEndCursor);
            _lastSpeechOnsetCursor = committed;
        }
    }

    private void MarkCommandStart(double preRollSeconds)
    {
        lock (_audioLock)
        {
            _commandStartCursor = _ring.ComputeCommandStartCursor(preRollSeconds, _lastSpeechOnsetCursor, _muteEndCursor);
        }
    }

    private short[] SnapshotCommandAudio()
    {
        lock (_audioLock)
        {
            long floorCursor = Math.Max(_muteEndCursor, _ring.LastCommittedCursor);
            return _ring.ReadRange(_commandStartCursor, _ring.WriteCursor, floorCursor);
        }
    }

    private bool IsActiveRefine(Guid refineId)
    {
        lock (_stateLock) return !_disposed && _activeRefineId == refineId;
    }

    private void ClearCommittingIfCurrent(Guid refineId)
    {
        bool cleared = false;
        lock (_stateLock)
        {
            if (_activeRefineId == refineId)
            {
                _isCommittingCommand = false;
                cleared = true;
            }
        }
        if (cleared) SyncDormantWakeBias();
    }

    private static void CancelAndDispose(ref CancellationTokenSource? cts)
    {
        var current = cts;
        cts = null;
        if (current is null) return;
        try { current.Cancel(); } catch { }
        try { current.Dispose(); } catch { }
    }

    private static void DispatchEvents(List<Action> events)
    {
        for (int i = 0; i < events.Count; i++)
        {
            events[i]();
        }
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Stop();
    }
}
