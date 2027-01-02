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
public sealed partial class WakeAndSttController : IReplyListener, IDisposable
{
    private const int PreRollSamplesOnset = 9_600;       // 600 ms at 16 kHz
    private const int EarlybirdPreRollSamples = 8_800;   // 550 ms at 16 kHz
    private const int EarlybirdTrailingSamples = 7_200;  // 450 ms at 16 kHz
    private const int MinSpeechClipSamples = 3_200;      // 200 ms at 16 kHz
    private const double EarlybirdIdleResetSeconds = 1.6;
    private const double ConfirmationArmDelaySeconds = 0.35;
    /// <summary>Whoever stopped to think goes on within this time after the card with the message came up.</summary>
    private const double GoesOnWithinSeconds = 8;
    /// <summary>Long enough for the words after a short pause to reach the transcript ("yes, but not that one").</summary>
    private const double PlainYesSilenceSeconds = 0.7;
    private const double MessageAnswerSilenceSeconds = 0.8;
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

    /// <summary>Held while the microphone is opened or closed, before the two below. Nothing on the microphone's own thread takes it.</summary>
    private readonly object _microphoneLock = new();
    private readonly object _audioLock = new();
    private readonly object _stateLock = new();

    // Audio-thread state (guarded by _audioLock)
    private readonly PowerOfTwoPcmRingBuffer _ring = new(PowerOfTwoPcmRingBuffer.DefaultCapacity);
    private readonly HighPassFilter85Hz _hpf = new();
    private readonly RmsHysteresisVad _vad = new();
    private float[] _hpFloatScratch = new float[4096];
    private short[] _hpInt16Scratch = new short[4096];
    private bool _isMutedForTts;
    /// <summary>The user muted the microphone: nothing gets in from now on, while what was said before is still being written down.</summary>
    private bool _isClosed;
    private bool _isCommandActiveGate;
    private bool _usingEarlybirdGate;
    private bool _earlybirdGateOpen;
    private readonly LoudnessTrack _loudness = new();
    /// <summary>The level below which the command under way pauses, and when it was last worked out.</summary>
    private (float Rms, long At) _pauseBelow;
    private long _lastVoiceInFrontCursor;
    private double _lastVoiceInFrontAt = double.NegativeInfinity;
    private long _somebodyElseCursor;
    /// <summary>Where the last speech ends that was too quiet for the command, but may be the end of its last word.</summary>
    private long _softEndCursor;
    /// <summary>The end of a word can be as quiet as a pause, for no longer than this.</summary>
    private const double SoftEndSeconds = 0.3;
    /// <summary>Over other sound nobody can tell it from that, so there a pass has to begin after it.</summary>
    private const int SoftEndMs = 220;
    private long _louderVoiceFrom;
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
    private long _lastSpeechCursor;

    // Controller state (guarded by _stateLock)
    /// <summary>Parakeet on the whole command so far, started at the pause and reused at the commit.</summary>
    private sealed record FinalPass(
        int Generation, long WindowStart, long SpeechCursor, long End, int QuietMs, CancellationTokenSource Cts,
        Task<(string Text, int LatencyMs, SpokenAddress? Address)?> Task)
    {
        /// <summary>Whether the soft end of the last word ("sheets") came after it began, which it has not heard then.</summary>
        public bool Misses(long softEnd) => softEnd > End + 800;
    }

    /// <summary>The command handed over last, while speech that follows may still belong to it (see <see cref="CommandJoining"/>).</summary>
    private sealed record CommittedCommand(
        string Text, Guid TaskId, double At, long Cursor, long WindowStart, bool ViaWakeWord, bool FromOpenSession, SpokenAddress? Address, float Loudness,
        Task<CallerVoice.Heard?>? Voice = null)
    {
        /// <summary>How often it was taken for finished so far.</summary>
        public int Pieces { get; init; } = 1;
        /// <summary>How loud what plays is at the microphone, when that is known (<see cref="PlayedLoudnessLocked"/>).</summary>
        public float? Played { get; init; }
    }
    private CommittedCommand? _lastCommitted;
    private CommittedCommand? _pendingCommit;
    /// <summary>The command that the current capture goes on with.</summary>
    private CommittedCommand? _continues;
    /// <summary>Where in the audio the speech began that goes on with it.</summary>
    private long _continuesFrom;
    /// <summary>What is being heard is too quiet for the user (<see cref="SpeechLoudness"/>).</summary>
    private bool _isSomebodyElse;
    /// <summary>How loud the user's last commands were since Benson woke up.</summary>
    private readonly Queue<float> _userLoudness = new();

    /// <summary>Tells the voice that called from others. Set by the app; without it the loudness decides alone.</summary>
    public IVoiceModel? VoiceModel
    {
        get => _voiceModel;
        set
        {
            _voiceModel = value;
            VoiceId.Model = value;
            VoiceId.Microphone = () => _capture.ActiveDeviceId;
        }
    }
    private IVoiceModel? _voiceModel;
    private readonly CallerVoice _caller = new();
    /// <summary>The voice in what was said up to a pause. It is mostly ready before the command is handed over.</summary>
    private sealed record VoiceCheck(int Generation, long From, long SpeechCursor, Task<CallerVoice.Heard?> Voice);
    private VoiceCheck? _voiceCheck;
    /// <summary>How much longer than the pause a command waits for its voice check.</summary>
    private const int LongestWaitForVoiceMs = 250;
    /// <summary>What was left out last, until something is taken again.</summary>
    private OthersHeard? OthersHeardLast
    {
        get => _othersHeard;
        set => (_othersHeard, _othersLastHeard) = (value, value?.Until ?? _othersLastHeard);
    }
    private OthersHeard? _othersHeard;
    /// <summary>When anybody else was heard at all.</summary>
    private double? _othersLastHeard;
    /// <summary>The words that were just handed over, when they may be somebody else's: the words, or the model, tell.</summary>
    private OthersHeard? _maybeOthers;
    /// <summary>The voice in what followed a command, after 1, 2 and 4 seconds of it.</summary>
    private (long From, int Seconds, Task<CallerVoice.Heard?> Voice)? _voiceAfterCommand;
    private const int FinalPassStartSilenceMs = 150;
    private FinalPass? _finalPass;
    private int _lastAcousticSilenceMs;
    private double _lastSilenceTickAt = double.NegativeInfinity;
    private double _speechResumedAt = double.NegativeInfinity;
    private int _pauseTargetMs;
    private bool _disposed;
    private bool _isRunning;
    private bool _usingEarlybird;
    private int _sessionGeneration;
    private ulong _earlybirdStreamGeneration;
    private EarlybirdUpdate? _latestEarlybirdUpdate;
    /// <summary>Live words that came while the command before was still being written down, and which start of the recognizer they are from.</summary>
    private (EarlybirdUpdate Update, ulong Generation)? _saidMeanwhile;
    private bool _isCommandActive;
    private bool _isCommittingCommand;
    /// <summary>From the moment a command is taken until it is with whoever hears it again or carries it out.</summary>
    private bool _isTakingCommand;
    private Guid _activeRefineId = Guid.NewGuid();
    private bool _isSteeringCapture;
    private bool _capturedViaWakeWord;
    private bool _capturedViaManualTrigger;
    private bool _capturedViaPushToTalk;
    private PushToTalkMode _pttModeAtCapture = PushToTalkMode.Command;
    private double _lastEmergencyStopAt = double.NegativeInfinity;
    private bool _hasFiredSpeculativeTarget;
    private bool _hasFiredSpeculativeDraft;
    /// <summary>The draft moves to the final pass's words once they are in.</summary>
    private bool _draftFollowsFinalPass;
    private bool _hasFiredPerceptionWarmup;
    private bool _hasSentEndAudioFlush;
    private string _baselineTextBeforeCapture = string.Empty;
    private string _latestCommandText = string.Empty;
    private string _lastNormalizedCommand = string.Empty;
    private double _lastCommandChangedAt = double.NegativeInfinity;
    private int _lastProcessedTranscriptLength;
    private double _confirmationArmedAt = double.NegativeInfinity;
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
    /// <summary>Commands on their way from the microphone to the two below.</summary>
    private int _commandsBeingTaken;
    /// <summary>The last words that were handed on to be written down: a command, and words for the running task.</summary>
    private Task _commandRefine = Task.CompletedTask;
    private Task _steeringRefine = Task.CompletedTask;
    /// <summary>Closes the microphone once they are (<see cref="StopAfterCommand"/>).</summary>
    private CancellationTokenSource? _closingCts;
    /// <summary>Counts the times a command was joined with what followed.</summary>
    private int _joinings;
    private CancellationTokenSource? _openMicTimerCts;
    private OpenMicWindow _openMic = new(0);
    private CancellationTokenSource? _bareWakeTimerCts;
    private CancellationTokenSource? _plainYesCts;
    /// <summary>Waits for what is said about a typed message to end. The live words so far, and where their sound starts.</summary>
    private CancellationTokenSource? _messageAnswerCts;
    private CancellationTokenSource? _spokenAnswerCts;
    private string _messageAnswer = string.Empty;
    private double _messageAnswerChangedAt;
    /// <summary>It began soon after the message was shown, so it may be the rest of what the user had to say in it.</summary>
    private bool _mayGoOnWithMessage;
    private long _messageAnswerStart;
    private string? _pendingBareWakeKey;
    /// <summary>When the user's last command or accepted correction was handed over.</summary>
    private double _lastOwnCommandHandedOffAt;
    /// <summary>When the words of the current capture began.</summary>
    private double _captureBeganAt;
    /// <summary>Benson's own question was open then. Its card may be gone before the answer is written down.</summary>
    private bool _captureIsAnswer;
    private bool _hasReportedMicFailure;
    private string? _lastMicFailureDetail;
    private bool _hasActiveCloudRefine;

    // Optional hooks for host TTS coordination, live dictation acceptance and media gating
    public Func<bool>? IsTtsSpeaking { get; set; }
    public Action? StopTtsRequested { get; set; }
    public Func<string?, bool>? LiveDictationAcceptCheck { get; set; }
    public Func<bool>? IsOpenMicHeldForMedia { get; set; }
    /// <summary>Somebody is in a call. There the user talks to others as well, so the name is always needed.</summary>
    public Func<bool>? IsInCall { get; set; }
    public CommandJoining? Joining { get; set; }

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
    /// <summary>Puts the user's own names right in what was heard, and learns them.</summary>
    public OwnWords? OwnWords { get; set; }
    public event Action<string, bool>? SteeringNoteReceived;
    public event Action? EmergencyStopRequested;
    public event Action? SleepRequested;
    public event Action<bool>? ConfirmationResolved;
    /// <summary>What the user said about a typed message instead of yes or no, and whether it may stand for a yes.</summary>
    public event Action<string, bool>? MessageAnswered;
    /// <summary>Said while a card asks for permission, and neither a yes nor a plain no. The flag: it had a "not" in it.</summary>
    public event Action<string, bool>? CardWordsHeard;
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
        if (!active) StopLivePreviewLocked();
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
        _appState.Phase == JarvisPhase.Listening || _appState.IsHoldingForVoice ||
        (_appState.Phase == JarvisPhase.Confirming && _appState.HearsAnswers) ||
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
        else if (e.PropertyName == nameof(AppState.IsMuted) && !_appState.IsMuted)
        {
            MicrophoneIsWantedAgain();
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
        lock (_stateLock)
        {
            _recentLevels.Clear();
            ForgetCaller();
        }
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

        var fullMessage = $"{AssistantName.Current} can't hear you. {message}";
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
        lock (_microphoneLock) StartCore();
    }

    private void StartCore()
    {
        bool startEarlybird;
        ulong ebGen = 0;
        lock (_stateLock)
        {
            // Muted, nothing opens the microphone but unmuting.
            if (_disposed || _isRunning || _appState.IsMuted) return;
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
            _isClosed = false;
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
                        ? $" + {(_appState.SpeechPlan.Picked is null ? "system speech" : TinySpeech.Name)} for {_appState.SpeechPlan.PrimaryLanguageTag} commands"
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
        lock (_microphoneLock) StopCore();
    }

    private void StopCore()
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
            CancelAndDispose(ref _closingCts);
            CancelAndDispose(ref _openMicTimerCts);
            CancelAndDispose(ref _plainYesCts);
            CancelAndDispose(ref _messageAnswerCts);
            CancelAndDispose(ref _spokenAnswerCts);
            StopCardWordsLocked();
            CancelPendingBareWakeLocked();
            _hasActiveCloudRefine = false;
            _activeRefineId = Guid.NewGuid();
            _isCommittingCommand = false;
            ResetCaptureFieldsLocked();
            _saying.Clear();
            _lastLiveScrollDirection = null;
            _lastLiveScrollAt = double.NegativeInfinity;
            _lastProcessedTranscriptLength = 0;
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
        // A task that waited for the words goes on.
        _brain?.VoiceHoldHeardNothingForBenson();
    }

    /// <summary>
    /// Muted. Nothing is heard from now on, but what was already said to Benson is still done, also when it was not
    /// written down yet: only "stop" takes a command back.
    /// </summary>
    public void StopAfterCommand()
    {
        CancellationToken token;
        bool isHearing;
        lock (_stateLock)
        {
            CancelAndDispose(ref _closingCts);
            _closingCts = new CancellationTokenSource();
            token = _closingCts.Token;
            isHearing = _isRunning && (_isCommandActive || _commandsBeingTaken > 0 || _isCommittingCommand || !_steeringRefine.IsCompleted);
            StopLivePreviewLocked();
        }
        if (!isHearing)
        {
            CloseForMute(token);
            return;
        }
        lock (_audioLock) _isClosed = true;
        _ = Task.Run(async () =>
        {
            try
            {
                if (Is(() => _isCommandActive))
                {
                    // The live words come a moment after the voice.
                    await Task.Delay(200, token).ConfigureAwait(false);
                    if (Is(() => _isCommandActive)) CommitCommand();
                }
                while (Is(() => _commandsBeingTaken > 0)) await Task.Delay(10, token).ConfigureAwait(false);
                Task command, note;
                lock (_stateLock) (command, note) = (_commandRefine, _steeringRefine);
                try { await Task.WhenAll(command, note).WaitAsync(token).ConfigureAwait(false); }
                catch (Exception) when (!token.IsCancellationRequested) { }
                CloseForMute(token);
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);

        bool Is(Func<bool> so) { lock (_stateLock) return so(); }
    }

    private void CloseForMute(CancellationToken token)
    {
        lock (_microphoneLock)
        {
            if (token.IsCancellationRequested) return;
            bool wasListening = _appState.Phase == JarvisPhase.Listening;
            StopCore();
            if (wasListening && _hasRunningTask()) _appState.Phase = JarvisPhase.Thinking;
        }
    }

    /// <summary>
    /// No longer muted. Without this, a command still being written down when the microphone comes back would close it again.
    /// </summary>
    private void MicrophoneIsWantedAgain()
    {
        lock (_microphoneLock)
        {
            lock (_stateLock) CancelAndDispose(ref _closingCts);
            lock (_audioLock) _isClosed = false;
        }
    }

    /// <summary>Listens at once, without the name. <paramref name="staysOn"/>: until it is turned off.</summary>
    public void Listen(bool staysOn)
    {
        StartManualCapture(asSteering: _hasRunningTask());
        _appState.StaysOn = staysOn;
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
                IsOpenMicOn: _appState.IsSessionAwake && _appState.IsWakeListeningEnabled && !_appState.IsListeningPausedForLock && !_appState.IsMuted && !heldForMedia,
                IsBeingShown: _appState.Showing is not null,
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

    /// <summary>After "off" nobody is the caller any more (<see cref="CallerVoice"/>).</summary>
    public void ForgetCaller()
    {
        lock (_stateLock)
        {
            _caller.Forget();
            _userLoudness.Clear();
            (_othersHeard, _maybeOthers, _othersLastHeard) = (null, null, null);
        }
    }

    private void StartManualCapture(bool asSteering)
    {
        // A key or a click that starts it opens the microphone again.
        _appState.IsMuted = false;
        if (!_appState.IsWakeListeningEnabled)
        {
            _appState.IsListeningPausedForLock = false;
            _appState.IsWakeListeningEnabled = true;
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
        // Muted is muted: holding a key by accident does not open the microphone.
        if (_appState.IsMuted) return;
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

    /// <returns>True at the end when somebody spoke over it.</returns>
    private bool MuteForSpeech(bool muted)
    {
        // Somebody began to speak while Benson was still speaking: their words count from the first one.
        bool hasSpeaker = !muted && _talkOver.EndReply(_appState.Phase == JarvisPhase.Confirming);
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
            return false;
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
        return hasSpeaker;
    }

    // MARK: - Talking over Benson

    private readonly TalkOverMonitor _talkOver = new();
    private ITtsPlayer? _voice;
    /// <summary>What is being said now and what was said just before.</summary>
    private readonly List<string> _saying = [];
    /// <summary>Why only its name and "stop" count while Benson speaks, for the log. Null: anything said to it counts.</summary>
    private volatile string? _needsNameBecause;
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

    void IReplyListener.Played(ReadOnlySpan<float> samples, double seconds)
    {
        // A live model has the voice then, and tells what it plays itself.
        if (_live?.HasLiveModel != true) _talkOver.Played(samples, seconds);
    }

    /// <summary>The question on the confirmation card, while it waits for an answer.</summary>
    private (bool IsOpen, PendingConfirmation? Question) OpenQuestion =>
        _appState.Phase == JarvisPhase.Confirming ? (true, _appState.PendingConfirmation) : (false, null);

    void IReplyListener.Speaking(string sentence) => ListenOver(sentence);

    private void ListenOver(string sentence)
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
        _ = Task.Run(() =>
        {
            // Asked here, where the voice does not wait for the answer.
            var context = ContextOverReply(saying, usual, question);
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

    /// <summary>What counts over the sentence that is being spoken now. Something else may have begun or stopped to play since the last one.</summary>
    internal TalkOverContext ContextOverReply(string saying, float? usual, (bool IsOpen, PendingConfirmation? Question) question)
    {
        _needsNameBecause = !_appState.IsSessionAwake ? "it was asleep" : IsHeldForMedia ? "something else plays, or a call is on" : null;
        return new TalkOverContext
        {
            WakeWord = _appState.WakeWord,
            NeedsWakeWord = _needsNameBecause is not null,
            IsConfirming = question.IsOpen,
            Card = question.Question,
            Reply = saying,
            UsualLevel = usual
        };
    }

    /// <param name="question">The one that was open when Benson began to say what was spoken over.</param>
    internal void HandleTalkOver(TalkOverEvent e, (bool IsOpen, PendingConfirmation? Question) question)
    {
        // The reply may have ended, or been stopped another way, since.
        lock (_audioLock)
        {
            if (!_isMutedForTts) return;
        }
        bool isLive = IsLiveSpeaking;
        if (_voice is not { } voice) return;
        switch (e.Kind)
        {
            // The voice of Live can only stop. It opens the microphone as soon as it is quiet, and what was said over it is heard then.
            case TalkOverEventKind.Lower or TalkOverEventKind.Raise or TalkOverEventKind.Quiet when isLive:
                break;
            case TalkOverEventKind.Lower:
                voice.SpeakSoftly(true);
                break;
            case TalkOverEventKind.Raise:
                voice.SpeakSoftly(false);
                break;
            case TalkOverEventKind.Hush:
                _appState.AppendLog("Spoken over: going quiet");
                if (!isLive) voice.GiveWay();
                bool isForLive = e.IsStop && !_hasRunningTask() && _appState.Phase != JarvisPhase.Confirming;
                if (e.IsStop && !isForLive)
                {
                    // Everything ends here: the word is not to be heard a second time.
                    _talkOver.Stop();
                    lock (_stateLock) _lastEmergencyStopAt = NowSeconds();
                    EmergencyStopRequested?.Invoke();
                }
                if (isForLive) _live?.StopSaidOver();
                else if (isLive) _live?.Hush();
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
                if (!isLive) voice.GiveWay();
                // They spoke to Benson in the middle of a conversation: no need to say its name first.
                _appState.IsSessionAwake = true;
                OpenMicUsed();
                if (isLive) _live?.Hush();
                else voice.ReopenMicrophone();
                break;
            case TalkOverEventKind.Ignored:
                string why = _needsNameBecause is { } because ? $", its name was needed: {because}" : "";
                _appState.AppendLog($"Spoken over: not for Benson ({e.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length} words{why})");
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
            StopCardWordsLocked();
            _messageAnswer = string.Empty;
            _messageAnswerStart = _ring.WriteCursor;
            _confirmationArmedAt = NowSeconds() + ConfirmationArmDelaySeconds;
            running = _isRunning;
        }
        if (running)
        {
            BeginRecognitionSession();
            HearSpokenAnswer();
            ShowWordsOnCard();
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
            // Benson finished what it was asked: the time counts from here, not from the words.
            if (_lastExchangeAt is not null) _lastExchangeAt = NowSeconds();
        }
        if (!isWatched) WatchOpenMic();
    }

    /// <summary>A sentence for someone else.</summary>
    private void OpenMicHeardSideTalk()
    {
        lock (_stateLock)
        {
            _lastExchangeAt = null;
            _openMic.HeardSideTalk();
            OthersHeardLast = _maybeOthers ?? _othersHeard;
        }
        // What was asked about their words opens and moves nothing any more.
        Opener?.NewSentence();
        Arranger?.LeaveOutUntaken();
        WatchOpenMic(firstLookAfter: 0.5);
    }

    /// <summary>What just counted as use was for someone else after all: a helper or the model said so.</summary>
    public void TakeBackOpenMicUse()
    {
        lock (_stateLock)
        {
            _lastExchangeAt = null;
            _openMic.TakeBackUse();
            OthersHeardLast = _maybeOthers ?? _othersHeard;
        }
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

    /// <summary>The microphone is open, for the name at least.</summary>
    internal bool IsRunning { get { lock (_stateLock) return _isRunning; } }

    /// <summary>
    /// Ends the open mic once Benson has not been used for as long as Settings says. Never while it works, asks,
    /// answers or hears someone out. True when it is closed.
    /// </summary>
    internal bool CloseOpenMicIfUnused(double now, CancellationToken timer = default)
    {
        if (_appState.IsSessionAwake && (_appState.StaysOn || _appState.IsMuted)) return false;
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
        lock (_audioLock)
        {
            if (_isClosed) return;
        }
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
        long? emitLouderVoice = null;

        double now = NowSeconds();
        bool useSilero = _appState.UseSileroVad;
        bool wantsVoiceMeter = WantsLiveVoiceMeter();
        bool speechBegan = false;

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
            if (_isCommandActiveGate && totalWritten - _pauseBelow.At >= 1_600)
            {
                float command = _loudness.Of(_commandStartCursor, totalWritten);
                _pauseBelow = (command <= SpeechLoudness.Nothing ? 0 : MathF.Pow(10, (command - SpeechLoudness.PauseDb) / 20), totalWritten);
            }
            var vadRes = _vad.Update(rms, sileroSnap, now, _isCommandActiveGate, _pauseBelow.Rms);
            _loudness.Append(iSpan, totalWritten, _vad.IsFrameSpeech);
            if (_vad.IsSomebodyElse)
            {
                _somebodyElseCursor = totalWritten;
                if (now - _lastVoiceInFrontAt <= SoftEndSeconds) _softEndCursor = totalWritten;
            }
            else if (_vad.IsFrameSpeech && rms >= _pauseBelow.Rms) (_lastVoiceInFrontCursor, _lastVoiceInFrontAt) = (totalWritten, now);
            if (usingEb && _vad.IsFrameSpeech && totalWritten - _louderVoiceFrom > 16_000 &&
                _loudness.LouderVoiceSince(totalWritten, Math.Max(Math.Max(_muteEndCursor, _ring.LastCommittedCursor), _louderVoiceFrom)) is { } began)
            {
                _louderVoiceFrom = began;
                emitLouderVoice = Math.Max(_muteEndCursor, began - 4_800);
            }

            if (_vad.IsFrameSpeech)
            {
                _lastSpeechCursor = totalWritten;
                if (vadRes.SpeechOnset)
                {
                    speechBegan = true;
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
                if (vadRes.IsActive && _isCommandActiveGate && vadRes.SilenceDurationMs >= FinalPassStartSilenceMs)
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

        LookWhatPlays(speechBegan);
        if (speechBegan) NoteSpeechBegan();
        bool afresh = emitLouderVoice is { } from && ListenAfreshFrom(from);
        if (!afresh && emitEarlybirdChunk is { Length: > 0 })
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
            if (!_isRunning || !_usingEarlybird || _earlybirdStreamGeneration != expectedGen)
                return;
        }
        TakeLiveWords(update);
    }

    internal void TakeLiveWords(EarlybirdUpdate update)
    {
        lock (_stateLock)
        {
            // Also in the moment before that: a late word of the command would start one of its own, without any sound,
            // and that would push the real one out.
            bool handingOver = _isCommittingCommand || _isTakingCommand;
            _saidMeanwhile = handingOver && update.Text.Length > 0 ? (update, _earlybirdStreamGeneration) : null;
            if (handingOver) return;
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

    /// <summary>
    /// The command is handed over. The person may have gone on and finished while it was being written down, on a slow
    /// computer that takes a while, and then no more live words come that would show it.
    /// </summary>
    private void TakeUpWhatWasSaidMeanwhile()
    {
        (EarlybirdUpdate Update, ulong Generation)? said;
        lock (_stateLock)
        {
            said = _saidMeanwhile;
            _saidMeanwhile = null;
            if (_isCommandActive || _isCommittingCommand) return;
            // When the recognizer has started over since, they repeat what the command has already.
            if (said?.Generation != _earlybirdStreamGeneration) return;
            // Without speech since then, they are the end of the command itself.
            lock (_audioLock) if (_lastSpeechCursor <= _ring.LastCommittedCursor) return;
        }
        if (said is { } words) TakeLiveWords(words.Update);
    }

    /// <summary>
    /// What is being said now is somebody else's, as far as one can tell by now. That can come from a pause in the user's own
    /// command too, also one with the name. Benson opens nothing for it; what the command does is decided at its end.
    /// </summary>
    private bool IsSomebodyElseTalkingLocked() => IsSomebodyElseTalkingLocked(UsualLoudnessLocked);

    /// <param name="usual">Null where it does not matter how loud it is (<see cref="LoudnessToCompare"/>).</param>
    private bool IsSomebodyElseTalkingLocked(float? usual)
    {
        if (DecidesVoiceIdLocked) return WaitsForVoiceLocked;
        float said;
        lock (_audioLock)
        {
            if (_loudness.EndsWithSomebodyElse(_commandStartCursor, _ring.WriteCursor)) return true;
            if (_capturedViaWakeWord || _capturedViaManualTrigger || _capturedViaPushToTalk) return false;
            said = _loudness.Of(_commandStartCursor, _ring.WriteCursor);
        }
        return WhoSpokeLocked(said, usual, Known(_voiceCheck?.Voice), _captureBeganAt) == SpeechLoudness.Speaker.SomebodyElse;
    }

    /// <summary>Who said words without Benson's name, by the voice, how loud it was, and who was heard before.</summary>
    private SpeechLoudness.Speaker WhoSpokeLocked(float loudness, float? usual, CallerVoice.Heard? voice, double began) =>
        _caller.WhoSpoke(SpeechLoudness.WhoSpoke(loudness, usual), voice, loudness, began, _othersHeard, _othersLastHeard,
            isAnswer: ShortAnswerWindow.IsOpenNow || _appState.Phase == JarvisPhase.Confirming);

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
            var target = IsSomebodyElseTalkingLocked() ? null : TargetToPreOpen(predicted, OpenWindows?.Current());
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
            _speechResumedAt = NowSeconds();
            _lastAcousticSilenceMs = 0;
            DropFinalPassLocked();
            if (_hasFiredSpeculativeDraft)
            {
                _hasFiredSpeculativeDraft = false;
                cancelDraft = true;
            }
            if (_isCommandActive && _hasSentEndAudioFlush)
            {
                _hasSentEndAudioFlush = false;
                _lastCommandChangedAt = NowSeconds();
                int waitMs = FallbackWaitMs(_latestCommandText);
                ResetSilenceCommitTimerLocked(waitMs);
            }
        }

        if (cancelDraft)
        {
            SpeculativeDraftCancelled?.Invoke();
        }
    }

    /// <summary>
    /// Somebody much louder begins to speak after others did: the user, close to the microphone. What the others said is not
    /// part of it, so listening starts afresh there. In the middle of their talk "Benson" would not be made out.
    /// </summary>
    private bool ListenAfreshFrom(long cursor)
    {
        bool wasHearing;
        lock (_stateLock)
        {
            if (!_isRunning || !_usingEarlybird || _isCommittingCommand || _appState.Phase == JarvisPhase.Confirming) return false;
            wasHearing = _isCommandActive;
            if (wasHearing)
            {
                if (_capturedViaWakeWord || _capturedViaManualTrigger || _capturedViaPushToTalk || _isLiveDictating || _isLiveScrollingPure) return false;
                float before;
                double until;
                lock (_audioLock) (before, until) = (_loudness.Of(_commandStartCursor, cursor), NowSeconds() - Math.Max(0, _ring.WriteCursor - cursor) / 16_000.0);
                if (UsualLoudnessLocked is not { } usual || SpeechLoudness.WhoSpoke(before, usual) != SpeechLoudness.Speaker.SomebodyElse) return false;
                OthersHeardLast = new OthersHeard(before, until);
            }
            _sessionGeneration++;
            CancelAndDispose(ref _silenceTimerCts);
            _latestEarlybirdUpdate = null;
            _lastProcessedTranscriptLength = 0;
            ResetCaptureFieldsLocked();
        }
        // The open mic starts a command only while Benson is not listening to one.
        if (wasHearing) ResetPhaseToSleepingIfIdle();
        ListenFrom(cursor, forgetEarlier: true);
        return true;
    }

    /// <summary>The live words start again with what was said since <paramref name="cursor"/>.</summary>
    /// <param name="forgetEarlier">Nothing from before it is used any more. Not when a command just ended there: what is said
    /// now may belong to it, and then the two are heard again as one.</param>
    private void ListenFrom(long cursor, bool forgetEarlier)
    {
        // Under the lock, so that no newer sound comes in between.
        lock (_audioLock)
        {
            if (forgetEarlier) _muteEndCursor = Math.Max(_muteEndCursor, cursor);
            _lastSpeechOnsetCursor = Math.Max(_lastSpeechOnsetCursor, cursor);
            _earlybird.ResetStream();
            var heard = _ring.ReadRange(cursor, _ring.WriteCursor, _muteEndCursor);
            if (heard.Length > 0) _earlybird.FeedPcm16(heard);
            _lastEarlybirdFedCursor = _ring.WriteCursor;
            _earlybirdGateOpen = true;
            _earlybirdTrailingLeft = EarlybirdTrailingSamples;
            _emittedIdleResetForSilence = false;
        }
    }

    private void HandleEarlybirdIdleSilence()
    {
        lock (_stateLock)
        {
            if (!_isRunning || !_usingEarlybird || _isCommandActive || _appState.Phase == JarvisPhase.Confirming)
                return;
            // Words that wait for the last command to be transcribed are not forgotten because the user went quiet.
            if (_isCommittingCommand && _saidMeanwhile is not null) return;
        }
        if (!ResetEarlybirdGateIfIdle())
            return;
        lock (_stateLock)
        {
            if (!_isRunning || !_usingEarlybird || _isCommandActive || _appState.Phase == JarvisPhase.Confirming)
                return;
            _latestEarlybirdUpdate = null;
            _lastProcessedTranscriptLength = 0;
            BeginTranscriptLocked();
        }
        _earlybird.ResetStream();
    }

    private void HandleAcousticSilence(int silenceMs)
    {
        MuteOnceSaid();
        string? warmupPartial = null;
        (string Partial, bool FromOpen)? draftRequest = null;
        bool commitNow = false;
        bool flushWindows = false;

        lock (_stateLock)
        {
            if (!_isCommandActive || _capturedViaPushToTalk || _latestCommandText.Length == 0)
                return;

            double now = NowSeconds();
            _lastSilenceTickAt = now;
            _lastAcousticSilenceMs = silenceMs;
            int sinceTextMs = (int)((now - _lastCommandChangedAt) * 1000.0);
            var lex = VoiceLexicon.Active;
            var endpointCfg = lex.Endpoint;
            var engineCfg = _usingEarlybird ? endpointCfg.Earlybird : endpointCfg.Apple;
            int wordCount = _latestCommandText.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

            // 0. Turn-1 perception warmup
            if (!_isSteeringCapture && !_isLiveDictating && !_isLiveScrollingPure && !_hasFiredPerceptionWarmup &&
                silenceMs >= endpointCfg.PerceptionWarmupMs && sinceTextMs >= 120 && wordCount >= 3 &&
                !WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(_latestCommandText))
            {
                _hasFiredPerceptionWarmup = true;
                warmupPartial = _latestCommandText;
            }

            // 1. The voice pack's final pass on the whole command so far, during the end-of-speech wait.
            if (!_isLiveDictating && !_isLiveScrollingPure)
            {
                StartFinalPassLocked(silenceMs);
                StartVoiceCheckLocked();
            }

            // 2. Speculative draft on the live words (skipped when power-constrained). When the final pass hears something
            // else, its words replace the draft. A draft does nothing until the command turns out to be exactly its words.
            bool fromOpen = !_capturedViaWakeWord && !_capturedViaManualTrigger && _appState.IsSessionAwake;
            if ((_appState.SttMode == STTProviderMode.WindowsLocal || !_appState.UsesSystemSpeechForCommands) &&
                !CurrentPowerPolicy().IsConstrained &&
                !_isSteeringCapture && !_isLiveDictating && !_isLiveScrollingPure && !_hasFiredSpeculativeDraft &&
                wordCount >= 2 &&
                (LiveWordsFit
                    ? !(fromOpen && OpenMicAddressee.Assess(_latestCommandText, lex) == OpenMicAddressee.Verdict.SideChatter)
                    : _finalPass is not null) &&
                silenceMs >= engineCfg.SpeculativeDraftMs && sinceTextMs >= 130 &&
                !(fromOpen && CurrentAddressLocked() is null &&
                  WhoSpokeLocked(SpeechLoudness.Of(SnapshotCommandAudio()), UsualLoudnessLocked, Known(_voiceCheck?.Voice), _captureBeganAt)
                      == SpeechLoudness.Speaker.SomebodyElse) &&
                !WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(_latestCommandText) &&
                !VoiceTurnPolicy.IsDirectSleepCommand(_latestCommandText, _appState.WakeWord, lex) &&
                VoiceCommandParsers.ParseLiveScroll(_latestCommandText)?.IsPureScroll != true &&
                VoiceCommandParsers.ParseLiveDictation(_latestCommandText) is null)
            {
                _hasFiredSpeculativeDraft = true;
                if (LiveWordsFit) draftRequest = (_latestCommandText, fromOpen);
                _draftFollowsFinalPass = _finalPass is not null;
                if (_finalPass is { } pass) _ = DraftFromFinalPassAsync(pass, fromOpen);
            }

            // 3. Prosodic acoustic VAD endpointing table (from shared VoiceLexicon + VoiceEndpointPolicy)
            int targetSilenceMs = VoiceEndpointPolicy.TargetSilenceMs(
                _latestCommandText,
                new VoiceEndpointPolicy.Context(
                    UsingEarlybird: _usingEarlybird,
                    IsSteering: _isSteeringCapture,
                    IsLiveDictating: _isLiveDictating,
                    IsPureLiveScroll: _isLiveScrollingPure && _liveScrolledStepCount > 0),
                lex);
            if (_continues is { } before)
                targetSilenceMs = VoiceEndpointPolicy.TargetSilenceMs(targetSilenceMs, before.Pieces, before.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length + wordCount);
            if (silenceMs >= targetSilenceMs && targetSilenceMs < SkillAssistant.PauseWhileDescribingMs && NeedsTimeForSkill(_latestCommandText))
                targetSilenceMs = SkillAssistant.PauseWhileDescribingMs;
            if (targetSilenceMs > engineCfg.InstantCommandMs && MovesGuide?.Invoke(_latestCommandText) == true) targetSilenceMs = engineCfg.InstantCommandMs;
            _pauseTargetMs = targetSilenceMs;

            int minSinceTextMs = (_isLiveScrollingPure && _liveScrolledStepCount > 0) ? 80 : engineCfg.MinSinceTextMs;
            // Without the name it matters whose voice it is. On a slow computer that can take longer than the pause.
            bool waitsForVoice = (DecidesVoiceIdLocked || !_capturedViaWakeWord && !_capturedViaManualTrigger && _caller.IsKnown) && silenceMs < targetSilenceMs + LongestWaitForVoiceMs &&
                                 CoveringVoiceCheckLocked(_continues is null ? _commandStartCursor : _continuesFrom) is { Voice.IsCompleted: false };
            if (silenceMs >= targetSilenceMs && sinceTextMs >= minSinceTextMs && !_hasSentEndAudioFlush && !waitsForVoice)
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

        if (warmupPartial is not null)
        {
            PerceptionWarmupRequested?.Invoke(warmupPartial);
            ArrangeEarly(warmupPartial);
        }
        if (draftRequest is { } dr) SpeculativeDraftRequested?.Invoke(dr.Partial, dr.FromOpen);
        if (flushWindows) _windowsSpeech.Flush();
        if (commitNow) CommitCommand();
    }

    private void HandleTranscriptInternal(string fullText, bool isFinal)
    {
        lock (_stateLock) if (_recordsVoice) return;
        FollowVoices();
        var lower = fullText.ToLowerInvariant();
        var previewWords = fullText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var preview = previewWords.Length <= 8
            ? string.Join(' ', previewWords)
            : string.Join(' ', previewWords[^8..]);
        _appState.PopoverMetrics.UpdateHeardPreviewIfVisible(preview);
        HearDuringTask(lower);

        var wakeWord = _appState.WakeWord;
        bool isAwaited = _brain?.IsVoiceHoldActive == true;
        double now = NowSeconds();
        var events = new List<Action>();
        bool shouldResetSession = false;
        bool shouldCommit = false;
        bool isUse = false;
        bool playWakeChime = false;
        bool hideReply = false;
        bool setListeningPhase = false;
        bool isHeldForMedia = _appState.Phase == JarvisPhase.Confirming && _appState.RequireWakeWordDuringMedia && (IsOpenMicHeldForMedia?.Invoke() ?? false);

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
                var question = _appState.PendingConfirmation;
                string saidNow = fullText.Length > _lastProcessedTranscriptLength ? fullText[_lastProcessedTranscriptLength..].Trim() : string.Empty;
                if (question is { IsMessage: true })
                {
                    if (!tailText.Any(char.IsLetter)) return;
                    // "Send it" turns the button green as soon as it is said (HearSpokenAnswer). A plain "yes" waits for what may
                    // follow, and the button shows that it was heard.
                    _appState.SoundsLikeYes(!isHeldForMedia && MessageAnswer.Read(tailText, wakeWord, lex, yesNeedsName: PlainYesNeedsName).Kind == MessageAnswerKind.Yes
                                            && !MessageAnswer.IsGoAhead(tailText, wakeWord, lex, PlainYesNeedsName));
                    TakeAnswerOnceSaidLocked(saidNow, question);
                    return;
                }
                // "I don't know what that is" has a "not" in it too, and "what happens if I allow this" an "allow". The name of the
                // button that goes on counts no sooner than a plain "yes" does.
                bool? named = question?.ButtonNamedIn(tailText, wakeWord);
                bool? approved = (named ?? VoiceTurnPolicy.ConfirmationAnswer(tailText, lex)) switch
                {
                    false when question is null || VoiceTurnPolicy.IsPlainNo(tailText, wakeWord, lex, question) => false,
                    true when named is null && VoiceTurnPolicy.IsClearGoAhead(tailText, wakeWord, lex) => true,
                    _ => null
                };
                if (approved == true && isHeldForMedia && !VoiceTurnPolicy.ApprovesWhileMediaPlays(tailText, wakeWord, lex)) return;
                if (approved is { } answer)
                {
                    _lastProcessedTranscriptLength = _isRunning ? lower.Length : 0;
                    CancelAndDispose(ref _plainYesCts);
                    events.Add(() => SettleQuestion(answer, tailText));
                    shouldResetSession = _isRunning;
                    goto Dispatch;
                }
                if (VoiceTurnPolicy.IsPlainYes(tailText, wakeWord, lex, PlainYesNeedsName, question))
                {
                    if (!isHeldForMedia) _appState.SoundsLikeYes(true);
                    AcceptPlainYesOnceAloneLocked();
                }
                else if (tailText.Any(char.IsLetter))
                {
                    _appState.SoundsLikeYes(false);
                    CancelAndDispose(ref _plainYesCts);
                    if (question is not null) TakeAnswerOnceSaidLocked(saidNow, question);
                }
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
                NoticeSomebodyElseLocked(events);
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
                            if (_hasFiredSpeculativeDraft && LateWordsDropDraft(finalPassOut: _finalPass is not null, draftsOnLiveWordsOnly: !_draftFollowsFinalPass))
                            {
                                _hasFiredSpeculativeDraft = false;
                                events.Add(() => SpeculativeDraftCancelled?.Invoke());
                            }
                        }
                    }

                    bool waitsForVoice = WaitsForVoiceLocked;
                    if (!_isSteeringCapture && !_liveDictationDeclined && !waitsForVoice)
                    {
                        ProcessLiveDictationPartialLocked(cmd, isFinal, events);
                    }

                    if (!_isSteeringCapture && !_isLiveDictating && !waitsForVoice)
                    {
                        if (ProcessLiveScrollPartialLocked(cmd, fullText, now, events))
                        {
                            isUse = true;
                        }
                    }

                    if (!_isSteeringCapture && !_isLiveDictating && !_isLiveScrollingPure && !_hasFiredSpeculativeTarget &&
                        VoiceCommandParsers.IsEarlybirdConfidentForSpeculativePreOpen(_latestEarlybirdUpdate))
                    {
                        var target = IsSomebodyElseTalkingLocked() ? null : TargetToPreOpen(cmd, OpenWindows?.Current());
                        if (target is not null)
                        {
                            _hasFiredSpeculativeTarget = true;
                            SyncEarlybirdGuessGateLocked();
                            events.Add(() => SpeculativeTargetDetected?.Invoke(target));
                        }
                    }
                    if (contentChanged) events.Add(() => GetReadyEarly(cmd));

                    if (contentChanged && !isFinal && !_capturedViaPushToTalk)
                    {
                        ResetSilenceCommitTimerLocked(FallbackWaitMs(cmd, lex));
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
                if (WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(fullText) && !VoiceShortcutStore.IsOrder(afterWake, wakeWord))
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
            bool heldForMedia = IsHeldForMedia && !IsRestOfCommandLocked;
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
                         ((cleanOpenTail.Length >= 4 &&
                           !VoiceTurnPolicy.IsTrivialOpenSessionNoise(cleanOpenTail, wakeWord, allowShortAnswers: false, lexicon: lex)) ||
                          // "No", "yes", "the other one": short, but a correction while the task waits for the words.
                          (isAwaited && VoiceHoldPolicy.IsShortCorrection(cleanOpenTail, wakeWord))))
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
        else MuteOnceSaid();
    }

    private float? UsualLoudnessLocked => _userLoudness.Count == 0 ? null : _userLoudness.Order().ElementAt(_userLoudness.Count / 2);

    /// <summary>
    /// Somebody else began to talk right after the command: they do not go on with it, and it does not wait for them. Known
    /// once enough of it was heard.
    /// </summary>
    private void NoticeSomebodyElseLocked(List<Action> events)
    {
        if (_continues is not { } first) return;
        short[] said;
        lock (_audioLock) said = _ring.ReadRange(_continuesFrom, _ring.WriteCursor);
        if (said.Length < SpeechLoudness.JudgeAfterSeconds * 16_000) return;
        CallerVoice.Heard? voice = null;
        if (_caller.IsKnown && VoiceModel is { IsReady: true } model)
        {
            int seconds = said.Length >= 64_000 ? 4 : said.Length >= 32_000 ? 2 : 1;
            if (_voiceAfterCommand is not { } heard || heard.From != _continuesFrom || heard.Seconds < seconds)
            {
                heard = (_continuesFrom, seconds, Task.Run(() => CallerVoice.Hear(model, said)));
                _voiceAfterCommand = heard;
            }
            if (!heard.Voice.IsCompleted) return;
            voice = Known(heard.Voice);
        }
        if (said.Length < SpeechLoudness.TellRestAfterSeconds * 16_000) return;
        float loudness = SpeechLoudness.Of(said);
        var who = _caller.WhoSpoke(SpeechLoudness.WhoSpoke(loudness, first.Loudness), voice);
        if (who == SpeechLoudness.Speaker.User) return;
        // Without a voice to go by it is more often the user than not, so it is heard to its end. Then the model gets it as what it
        // is: maybe somebody else's.
        if (who == SpeechLoudness.Speaker.Maybe && (voice is null || said.Length < SpeechLoudness.MaybeSeconds * 16_000)) return;
        _continues = null;
        _isSomebodyElse = true;
        string why = Compared(loudness, first.Loudness, voice);
        events.Add(() =>
        {
            _appState.AppendLog($"Voice: what followed is somebody else's, as far as one can tell ({why})");
            // What was asked about their words opens and moves nothing any more.
            Opener?.NewSentence();
            Arranger?.LeaveOutThis();
            Joining?.Release();
            _brain?.VoiceHoldHeardNothingForBenson();
        });
    }

    private List<Action> ActivateCommandCaptureLocked(
        string initialCommand,
        bool asSteering,
        bool viaWakeWord,
        bool manualTrigger,
        string baseline,
        SpokenAddress? address = null,
        bool wasListening = false)
    {
        var events = new List<Action>();
        SetCommandActiveLocked(true);
        _callsAlone = 0;
        _captureBeganAt = NowSeconds();
        _captureIsAnswer = ShortAnswerWindow.IsOpenNow;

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
        BeginSentenceLocked();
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
        StartLivePreviewLocked();
        // Benson's name can be part of the sentence ("you didn't mention [pause] Benson wrote this"), and a second command is done
        // along with the first. A hotkey or push-to-talk starts something new instead.
        _continues = asSteering && !manualTrigger ? CommandStillOpenLocked() : null;
        _isSomebodyElse = false;
        _isRest = false;
        if (_continues is { } open)
        {
            long? from = WhereUserGoesOnLocked();
            _isRest = !open.FromOpenSession && (from is not null || !IsHeldForMedia);
            lock (_audioLock) _continuesFrom = from ?? _lastSpeechOnsetCursor;
            events.Add(() => Joining?.Hold(open.TaskId));
        }

        events.Add(() => SpeechOnsetPrewarm?.Invoke());

        if (!asSteering && _latestCommandText.Length > 0 && !WaitsForVoiceLocked)
        {
            ProcessLiveDictationPartialLocked(_latestCommandText, isFinal: false, events);
            if (!_isLiveDictating)
            {
                ProcessLiveScrollPartialLocked(_latestCommandText, baseline.Length == 0 ? _latestCommandText : baseline, _lastCommandChangedAt, events);
            }
            if (!_isLiveDictating && !_isLiveScrollingPure &&
                VoiceCommandParsers.IsEarlybirdConfidentForSpeculativePreOpen(_latestEarlybirdUpdate))
            {
                var target = IsSomebodyElseTalkingLocked() ? null : TargetToPreOpen(_latestCommandText, OpenWindows?.Current());
                if (target is not null)
                {
                    _hasFiredSpeculativeTarget = true;
                    SyncEarlybirdGuessGateLocked();
                    events.Add(() => SpeculativeTargetDetected?.Invoke(target));
                }
            }
            string first = _latestCommandText;
            events.Add(() => GetReadyEarly(first));
        }

        if (_latestCommandText.Length == 0 && (viaWakeWord || manualTrigger) && !wasListening)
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
            : FallbackWaitMs(_latestCommandText, lex);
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
                    if (_appState.RequireWakeWordDuringMedia && (IsOpenMicHeldForMedia?.Invoke() ?? false))
                    {
                        _appState.SoundsLikeYes(false);
                        break;
                    }

                    bool running;
                    lock (_stateLock)
                    {
                        if (token.IsCancellationRequested) return;
                        CancelAndDispose(ref _plainYesCts);
                        running = _isRunning;
                    }
                    ApproveAsHeard();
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

    /// <summary>True once <paramref name="heard"/> has settled the question.</summary>
    private async Task<bool> TakeSpokenAnswerAsync(
        string heard, double saidAt, bool isHeld, PendingConfirmation question, long asked, CancellationToken token)
    {
        string wakeWord = _appState.WakeWord;
        var lexicon = VoiceLexicon.Active;
        bool? named = question.ButtonNamedIn(heard, wakeWord);
        bool? answer = named == true ? null : named ?? VoiceTurnPolicy.ConfirmationAnswer(heard, lexicon);
        if (answer == true && isHeld && !VoiceTurnPolicy.ApprovesWhileMediaPlays(heard, wakeWord, lexicon)) return false;
        if (answer is { } settled && !(settled ? VoiceTurnPolicy.IsClearGoAhead(heard, wakeWord, lexicon) : VoiceTurnPolicy.IsPlainNo(heard, wakeWord, lexicon, question)))
        {
            TalkAboutCard();
            return false;
        }
        if (answer is null)
        {
            if (!VoiceTurnPolicy.IsPlainYes(heard, wakeWord, lexicon, PlainYesNeedsName, question))
            {
                if (heard.Any(char.IsLetter) && !isHeld)
                {
                    _appState.AppendLog($"Heard {VoiceTurnPolicy.AnswerForLog(heard)} at the question, which is neither allow nor deny");
                    TalkAboutCard();
                }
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

        void TalkAboutCard()
        {
            // Unless the live words are at it already, or these have been answered meanwhile.
            lock (_stateLock)
                if (!token.IsCancellationRequested && _messageAnswerCts is null && _messageAnswerStart == asked) TakeAnswerOnceSaidLocked(heard, question);
        }
    }

    /// <summary>A no leaves out the step that was asked about, and the task goes on. "Stop" ends the task.</summary>
    private void SettleQuestion(bool approved, string heard)
    {
        if (!approved)
        {
            _appState.AppendLog($"Heard {VoiceTurnPolicy.AnswerForLog(heard)} at the question: a no");
            if (VoiceTurnPolicy.IsExplicitStopIntent(heard, _appState.WakeWord, VoiceLexicon.Active)) EmergencyStopRequested?.Invoke();
        }
        if (approved) ApproveAsHeard();
        else ConfirmationResolved?.Invoke(false);
    }

    /// <summary>
    /// "Make it friendlier", said about a typed message, or "what does that do?" at a card: once it has been said in full, the
    /// voice pack hears it again and it is handed on. A plain yes or no is still just that.
    /// </summary>
    private void TakeAnswerOnceSaidLocked(string live, PendingConfirmation question)
    {
        if (live != _messageAnswer)
        {
            if (_messageAnswer.Length == 0) _mayGoOnWithMessage = question.IsMessage && NowSeconds() - _confirmationArmedAt < GoesOnWithinSeconds;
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
                if (await HearMessageAnswerAsync(question, token).ConfigureAwait(false) is not var (heard, pcm)) return;
                bool isHeld = _appState.RequireWakeWordDuringMedia && (IsOpenMicHeldForMedia?.Invoke() ?? false), mayGoOn;
                lock (_stateLock) mayGoOn = _mayGoOnWithMessage;
                var answer = MessageAnswer.Read(
                    heard, _appState.WakeWord, VoiceLexicon.Active, isHeld, PlainYesNeedsName, _appState.UseLocalAddresseeFilter,
                    modelTellsSideTalk: !question.IsMessage || mayGoOn, leaves: question.Leaves);
                if (!question.IsMessage)
                {
                    // "Send it" agrees to a message. A card takes only its own words for a yes.
                    if (answer.Kind == MessageAnswerKind.Yes) answer = new(MessageAnswerKind.Words, heard);
                    if (answer.Kind != MessageAnswerKind.NotForBenson && question.ButtonNamedIn(heard, _appState.WakeWord) is { } goesOn)
                        answer = new(!goesOn ? MessageAnswerKind.No
                            : VoiceTurnPolicy.IsPlainYes(heard, _appState.WakeWord, VoiceLexicon.Active, PlainYesNeedsName, question) ? MessageAnswerKind.Yes : MessageAnswerKind.NotForBenson);
                    if (CardTalk.IsOwnVoice(heard, question, _appState.CardTalk.Exchanges.Select(e => e.Answer))) answer = new(MessageAnswerKind.NotForBenson);
                }
                // Whoever else is talking changes no message and closes no card.
                bool isOther = false, mayMeanYes = answer.MayMeanYes;
                if (answer.Kind == MessageAnswerKind.Words)
                    (isOther, mayMeanYes) = WhoAnswered(pcm, hasName: VoiceTurnPolicy.AddressingWakeRange(heard, _appState.WakeWord, lexicon: VoiceLexicon.Active) is not null, mayMeanYes);
                bool running;
                lock (_stateLock)
                {
                    if (token.IsCancellationRequested) return;
                    CancelAndDispose(ref _messageAnswerCts);
                    _messageAnswer = string.Empty;
                    _messageAnswerStart = _ring.WriteCursor;
                    running = _isRunning;
                }
                if (answer.Kind != MessageAnswerKind.Yes) _appState.SoundsLikeYes(false);
                if (isOther) _appState.AppendLog("Said at the card by somebody else, by the voice or from further away");
                else if (answer.Kind == MessageAnswerKind.Words && question.IsMessage) MessageAnswered?.Invoke(answer.Said, mayMeanYes);
                else if (answer.Kind == MessageAnswerKind.Words) CardWordsHeard?.Invoke(answer.Said, VoiceTurnPolicy.ConfirmationAnswer(answer.Said, VoiceLexicon.Active) == false);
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

    private bool IsSomebodyElse(short[] pcm)
    {
        bool isKnown;
        lock (_stateLock) isKnown = _caller.IsKnown;
        var voice = isKnown && VoiceModel is { IsReady: true } model ? CallerVoice.Hear(model, pcm) : null;
        lock (_stateLock)
            return _caller.WhoSpoke(SpeechLoudness.WhoSpoke(SpeechLoudness.Of(pcm), UsualLoudnessLocked), voice) == SpeechLoudness.Speaker.SomebodyElse;
    }

    /// <summary>The whole answer and its sound, once nothing has followed it. Null when the question is gone.</summary>
    private async Task<(string Heard, short[] Pcm)?> HearMessageAnswerAsync(PendingConfirmation question, CancellationToken token)
    {
        while (true)
        {
            await Task.Delay(40, token).ConfigureAwait(false);
            if (!IsStillAsked(question)) return null;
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
            return (heard, pcm);
        }
    }

    private bool IsStillAsked(PendingConfirmation question) =>
        _appState.Phase == JarvisPhase.Confirming && ReferenceEquals(_appState.PendingConfirmation, question);

    private async Task<string?> HearAgainAsync(short[] pcm16k, CancellationToken token)
    {
        if (pcm16k.Length < MinSpeechClipSamples) return null;
        try
        {
            string? raw = null;
            if (_appState.UsesSystemSpeechForCommands)
                raw = await HearInItsLanguageAsync(pcm16k, token).ConfigureAwait(false);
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
        if (IsBeingShown || WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(fullText))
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
        var match = IsBeingShown ? null : VoiceCommandParsers.ParseLiveDictation(cmd);
        if (match is null) return;
        if (!_capturedViaWakeWord && !_capturedViaManualTrigger && match.TargetBox is null) return;

        var words = match.InitialText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return;

        if (!_isLiveDictating)
        {
            if (words.Length < 2 && !isFinal) return;
            bool accepted = !IsLive && LiveDictationStarted is not null &&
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

    private const string HeardNoWords = "the engine that listens all the time heard no words", TookItForNoise = "the engine that listens all the time took it for noise";

    /// <summary>The bar showed words and nothing comes of them: without this the log does not say why.</summary>
    private void LogIgnored(string why, string shown)
    {
        if (shown.Length > 0) _appState.AppendLog($"Ignored, {why}. The bar showed: {shown}");
    }

    private void CommitCommand()
    {
        lock (_stateLock)
        {
            if (_recordsVoice) return;
            _commandsBeingTaken++;
        }
        try { TakeCommand(); }
        finally
        {
            lock (_stateLock)
            {
                _commandsBeingTaken--;
                _isTakingCommand = false;
            }
        }
    }

    /// <summary>For tests: a command was just taken, and nothing is done with it yet.</summary>
    internal Action? CommandTaken { get; set; }

    private void TakeCommand()
    {
        bool steering;
        bool wasLiveDictating;
        bool wasPureLiveScroll;
        bool wasPtt;
        PushToTalkMode? activePttMode;
        bool fromOpenSession;
        string cmd;
        bool wasWakeCaptured, wasManual;
        string capturedBaseline;
        bool usedEarlybird;
        EarlybirdUpdate? cachedEarlybirdUpdate;
        bool isRunning;
        string[] dictatedSnapshot;
        bool dictatedPrefixSnapshot;
        CommittedCommand? continues;
        bool somebodyElse;
        VoiceCheck? voiceCheck;
        CallerVoice.Heard? voice;
        SpokenAddress? address;
        double beganAt;
        bool isTheCaller, isAnswer;
        string shown;

        lock (_stateLock)
        {
            beganAt = _captureBeganAt;
            isAnswer = _captureIsAnswer || ShortAnswerWindow.IsOpenNow;
            // What is heard right after this is the command's own tail, and the speech that made it can start no hold.
            _lastCommitAt = NowSeconds();
            _freshSpeech = null;
            CancelAndDispose(ref _silenceTimerCts);
            continues = _continues;
            _continues = null;
            somebodyElse = _isSomebodyElse;
            _isSomebodyElse = false;
            voiceCheck = CoveringVoiceCheckLocked(continues is null ? _commandStartCursor : _continuesFrom);
            _voiceCheck = null;
            var voiceAfter = (continues is not null || somebodyElse) && _voiceAfterCommand is { } after && after.From == _continuesFrom ? after.Voice : null;
            _voiceAfterCommand = null;
            voice = Known(voiceCheck?.Voice) ?? Known(voiceAfter);
            isTheCaller = _caller.IsTheCaller(voice);
            address = CurrentAddressLocked();
            var (agreed, stillOpen) = _appState.LiveCaption.Words;
            shown = $"{agreed} {stillOpen}".Trim();
            SetCommandActiveLocked(false);
            _isTakingCommand = _usingEarlybird;
            steering = _isSteeringCapture;
            wasLiveDictating = _isLiveDictating;
            wasPureLiveScroll = _isLiveScrollingPure && _liveScrolledStepCount > 0;
            _hasScrolledForCommand = _liveScrolledStepCount > 0;
            wasPtt = _capturedViaPushToTalk;
            activePttMode = wasPtt ? _pttModeAtCapture : null;
            _capturedViaPushToTalk = false;
            fromOpenSession = !_capturedViaWakeWord && !_capturedViaManualTrigger && !wasPtt && _appState.IsSessionAwake;
            _isCommitFromOpenMic = fromOpenSession;
            _isSteeringCapture = false;
            cmd = _latestCommandText.Trim();
            _latestCommandText = string.Empty;
            wasWakeCaptured = _capturedViaWakeWord;
            wasManual = _capturedViaManualTrigger;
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

        // By name or with a key, or the last pass heard the name where the live words had something else.
        bool IsCall(string live, SpokenAddress? inFinalWording) =>
            wasWakeCaptured || wasManual || (fromOpenSession && inFinalWording is not null && IsAsShortAsAName(live));

        CommandTaken?.Invoke();
        bool allowEarlybirdEmptyPtt = usedEarlybird && wasPtt;
        short[] pcmSnapshot = (!wasLiveDictating && (cmd.Length > 0 || allowEarlybirdEmptyPtt) &&
                               _appState.SttMode != STTProviderMode.WindowsLocal)
            ? SnapshotCommandAudio()
            : [];
        short[] heard = pcmSnapshot.Length > 0 ? pcmSnapshot : SnapshotCommandAudio();
        bool liveWordsFit = LiveWordsFit, liveWordsAreGuesses = !_appState.SpeechPlan.LiveWordsFitTheLanguage;
        short[]? maybeSomebodyElse = null;
        bool tooQuiet = false;
        lock (_stateLock) _maybeOthers = null;
        bool isVoiceIdOn = IsVoiceIdOn && !wasPtt && !wasManual;
        if (isVoiceIdOn && cmd.Length > 0 && !wasLiveDictating && !wasPureLiveScroll &&
            !VoiceTurnPolicy.IsExplicitStopIntent(cmd, _appState.WakeWord) && !VoiceTurnPolicy.IsDirectSleepCommand(cmd, _appState.WakeWord))
        {
            short[]? part = UsersPartOfCommand();
            if (part is not null)
            {
                // What was heard so far has the others' words in it.
                lock (_stateLock) DropFinalPassLocked();
                (heard, voice, liveWordsFit, liveWordsAreGuesses) = (part, null, false, true);
                if (pcmSnapshot.Length > 0) pcmSnapshot = part;
            }
            bool isUsers = IsUsersVoice(part is null && continues is not null ? SnapshotSince(_continuesFrom) : heard, voice, out isTheCaller);
            // Only what is surely the user's voice goes on with the command before. Anything else is a sentence of its own.
            if (continues is not null && (!isTheCaller || part is not null))
            {
                Joining?.Release();
                continues = null;
            }
            if (!isUsers)
            {
                LeaveOutOtherVoice(isRunning);
                return;
            }
        }
        // A question from Benson is answered by whoever it was asked.
        if (fromOpenSession && !isVoiceIdOn && cmd.Length > 0 && !wasLiveDictating && !wasPureLiveScroll && _appState.Phase != JarvisPhase.Confirming)
        {
            lock (_stateLock)
            {
                float said = SpeechLoudness.Of(continues is null ? heard : SnapshotSince(_continuesFrom));
                float? usual = LoudnessToCompare(continues?.Loudness ?? UsualLoudnessLocked, cmd, _appState.WakeWord);
                var who = WhoSpokeLocked(said, usual, voice, beganAt);
                tooQuiet = SpeechLoudness.IsLeftOut(who, noticed: somebodyElse, hasName: address is not null,
                    stops: VoiceTurnPolicy.IsExplicitStopIntent(cmd, _appState.WakeWord) || VoiceTurnPolicy.IsDirectSleepCommand(cmd, _appState.WakeWord));
                double until;
                lock (_audioLock) until = NowSeconds() - Math.Max(0, _ring.WriteCursor - _lastSpeechCursor) / 16_000.0;
                if (tooQuiet)
                {
                    OthersHeardLast = new OthersHeard(said, until);
                    _leftOutBecause = Compared(said, usual, voice);
                }
                else if (who == SpeechLoudness.Speaker.Maybe) _maybeOthers = new OthersHeard(said, until);
                // With the name in it, it is for Benson whoever said it.
                if (continues is not null && address is null && who == SpeechLoudness.Speaker.Maybe) maybeSomebodyElse = SnapshotSince(_continuesFrom - 4_800);
            }
        }
        if (tooQuiet && continues is not null)
        {
            Joining?.Release();
            continues = null;
        }
        bool joins = continues is not null && steering && !wasPtt && cmd.Length > 0 &&
                     (liveWordsAreGuesses || !(fromOpenSession && VoiceTurnPolicy.IsTrivialOpenSessionNoise(cmd, _appState.WakeWord, allowShortAnswers: false))) &&
                     !VoiceTurnPolicy.IsExplicitStopIntent(cmd, _appState.WakeWord) &&
                     Joining?.CanJoin(continues.TaskId) == true;
        if (continues is not null && !joins) Joining?.Release();
        FinalPass? finalPass = TakeFinalPassForCommit(joins ? continues : null);
        var joinedAudio = joins && _appState.SttMode != STTProviderMode.WindowsLocal ? SnapshotJoinedAudio(continues!) : ([], true);
        if (!steering && !tooQuiet) NotePendingCommit(wasPtt, wasWakeCaptured, fromOpenSession, address, SpeechLoudness.Of(heard), voiceCheck?.Voice);
        if (!tooQuiet) NoteLevel(heard);
        MarkCommandCommitted();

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
            LogIgnored(HeardNoWords, shown);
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

        if (joins)
        {
            if (_appState.IsSessionAwake) OpenMicUsed();
            CommitContinuation(continues!, cmd, liveWordsFit, finalPass, joinedAudio, fromOpenSession, maybeSomebodyElse, beganAt, isTheCaller);
            if (isRunning) BeginRecognitionSession();
            return;
        }

        if (steering)
        {
            if (usedEarlybird && isRunning) BeginRecognitionSession();
            if (IsNoiseForTask(cmd, fromOpenSession))
            {
                LogIgnored(TookItForNoise, shown);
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
                var noteRefining = Task.Run(async () =>
                {
                    try
                    {
                        var refined = wantsSystemRefine
                            ? await TranscribeWithSystemSpeechAsync(pcmSnapshot, wakeWord, wasWakeCaptured, ct).ConfigureAwait(false)
                            : await (finalPass?.Task ?? TranscribeWithParakeetAsync(pcmSnapshot, wakeWord, wasWakeCaptured, ct)).ConfigureAwait(false);
                        if (ct.IsCancellationRequested) return;
                        if (!wasPtt && HasOnlyCalled(refined?.Text, cmd, liveWordsAreGuesses, IsCall(cmd, refined?.Address)))
                        {
                            ListenAfterCall(wasManual, wasListening: !fromOpenSession);
                            return;
                        }
                        // Earlybird only knows English, so for another language the system engine's words are kept as they are.
                        if (refined is not { Text.Length: > 0 } && liveWordsAreGuesses && !VoiceTurnPolicy.IsExplicitStopIntent(cmd, wakeWord)) return;
                        var finalNote = refined is { Text.Length: > 0 }
                            ? (wantsSystemRefine ? refined.Value.Text : VoiceCommandParsers.SelectBestRefinedTranscript(cmd, refined.Value.Text, liveWordsFit))
                            : cmd;
                        if (IsNoiseForTask(finalNote, fromOpenSession)) return;
                        var heardAs = address ?? (tooQuiet ? refined?.Address : null);
                        if (tooQuiet && heardAs is null)
                        {
                            IgnoreTooQuiet();
                            return;
                        }
                        DeliverSteeringNote(finalNote, fromOpenSession, heardAs, beganAt, isTheCaller);
                    }
                    finally
                    {
                        lock (_stateLock)
                        {
                            if (ReferenceEquals(_namedSteeringCts, steerCts)) _namedSteeringCts = null;
                        }
                    }
                }, ct);
                lock (_stateLock) _steeringRefine = noteRefining;
            }
            else if (tooQuiet)
            {
                IgnoreTooQuiet();
            }
            else
            {
                DeliverSteeringNote(cmd, fromOpenSession, address, beganAt, isTheCaller);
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
                                        VoiceTurnPolicy.IsTrivialOpenSessionNoise(cmd, wakeWord, isAnswer);
            if (isTentativeOpenNoise && cachedMinConf >= 0.90f)
            {
                LogIgnored(TookItForNoise, shown);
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
                if (!isTentativeOpenNoise && !tooQuiet && !_hasFiredPerceptionWarmup)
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
                !tooQuiet &&
                !VoiceTurnPolicy.ShouldDropOpenMicCommand(cmd, filterEnabled: _appState.UseLocalAddresseeFilter, answerWindowOpen: isAnswer);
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

            var refining = Task.Run(async () =>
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
                        ? finalPass?.Task ?? TranscribeWithParakeetAsync(pcmSnapshot, wakeWord, wasWakeCaptured, localCt)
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
                    if (restartEb) BeginRecognitionSession(goesOn: true);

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

                    if (fromOpenSession && VoiceTurnPolicy.IsTrivialOpenSessionNoise(resolvedCmd, wakeWord, isAnswer))
                    {
                        LogIgnored(TookItForNoise, shown);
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

                    if (!wasPtt && HasOnlyCalled(refinedResult?.Text, resolvedCmd, liveWordsAreGuesses, IsCall(resolvedCmd, refinedResult?.Address)))
                    {
                        ListenAfterCall(wasManual, wasListening: !fromOpenSession);
                        return;
                    }

                    if (refinedResult is { Text.Length: > 0 } r)
                    {
                        // Prefer the full Parakeet transcript (keeping only the >35% clipping guard) instead of
                        // span-splicing over confident-but-wrong Earlybird 4-bit words. Earlybird only knows English,
                        // so a system speech transcript in another language is kept as it is.
                        var (chosenText, usedRefined) = speculativeSystem is not null
                            ? (r.Text, true)
                            : VoiceCommandParsers.SelectBestRefinedTranscriptDetailed(resolvedCmd, r.Text, liveWordsFit);
                        _appState.AppendLog(usedRefined
                            ? $"STT (Earlybird {confPct}% -> {r.Label} {r.LatencyMs}ms): {chosenText}"
                            : $"STT (kept Earlybird {confPct}% - {r.Label} clipped '{r.Text}'): {chosenText}");
                        ClearCommittingIfCurrent(refineId);
                        if (VoiceTurnPolicy.IsDirectSleepCommand(chosenText, wakeWord))
                        {
                            SleepRequested?.Invoke();
                            return;
                        }
                        if (chosenText.Length > 0)
                        {
                            // Open mic: the name may only show in this final wording.
                            var heardAs = address ?? (fromOpenSession && usedRefined ? r.Address : null);
                            if (tooQuiet && heardAs is null) IgnoreTooQuiet();
                            else DispatchFinalText(chosenText, fromOpenSession, isAnswer, activePttMode, heardAs);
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
                            LogIgnored("the last pass heard no words", shown);
                            if (!_hasRunningTask())
                            {
                                _appState.Phase = JarvisPhase.Sleeping;
                                _appState.LiveStatusText = string.Empty;
                            }
                            return;
                        }
                        if (liveWordsAreGuesses && (cachedWantsParakeet || useSystemSpeech) && !VoiceTurnPolicy.IsExplicitStopIntent(resolvedCmd, wakeWord))
                        {
                            _appState.AppendLog("STT: the words could not be made out, dropped");
                            ResetPhaseToSleepingIfIdle();
                            return;
                        }
                        _appState.AppendLog($"STT (Earlybird {confPct}% \u00B7 0ms): {resolvedCmd}");
                        if (tooQuiet)
                        {
                            IgnoreTooQuiet();
                            return;
                        }
                        DispatchFinalText(resolvedCmd, fromOpenSession, isAnswer, activePttMode, address);
                    }
                }
                finally
                {
                    if (localCts is not null)
                    {
                        try { localCts.Cancel(); } catch { }
                        try { localCts.Dispose(); } catch { }
                    }
                    bool isLatest;
                    lock (_stateLock)
                    {
                        isLatest = _activeRefineId == refineId;
                        if (isLatest)
                        {
                            _hasActiveCloudRefine = false;
                            _isCommittingCommand = false;
                        }
                    }
                    if (isLatest) TakeUpWhatWasSaidMeanwhile();
                }
            }, ct);
            lock (_stateLock) _commandRefine = refining;
            return;
        }

        if (fromOpenSession && VoiceTurnPolicy.IsTrivialOpenSessionNoise(cmd, wakeWord, isAnswer))
        {
            LogIgnored(TookItForNoise, shown);
            ResetPhaseToSleepingIfIdle();
            if (isRunning) BeginRecognitionSession();
            return;
        }

        if (tooQuiet)
        {
            IgnoreTooQuiet();
            if (isRunning) BeginRecognitionSession();
            return;
        }

        _appState.AppendLog($"STT (cmd): {cmd}");
        DispatchFinalText(cmd, fromOpenSession, isAnswer, activePttMode, address);

        if (isRunning) BeginRecognitionSession();
    }

    /// <summary>What the live words made of the name alone: "Vincent", "Ben, soon".</summary>
    private static bool IsAsShortAsAName(string words) =>
        words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length <= 3;

    /// <summary>How often in a row the call was all that could be made out.</summary>
    private int _callsAlone;
    private const int MostCallsAlone = 3;

    /// <summary>
    /// Somebody called Benson, by name or with a key, and no more than an "um" could be made out behind it: the live words had
    /// taken the name for something else ("Vincent"), or the first word was too quiet ("Benson, so"). A noise after such a call
    /// does not end the listening either, except over something that plays.
    /// </summary>
    /// <param name="heard">What the last pass heard behind the name. Null: nothing.</param>
    private bool HasOnlyCalled(string? heard, string live, bool liveWordsAreGuesses, bool isCall)
    {
        // The live words count where the last pass has none, and they fit the language.
        string words = heard ?? (liveWordsAreGuesses && !VoiceTurnPolicy.IsExplicitStopIntent(live, _appState.WakeWord) ? "" : live);
        if (!VoiceHoldPolicy.Words(words).All(VoiceHoldPolicy.Fillers.Contains)) return false;
        lock (_stateLock) return _callsAlone == 0 ? isCall : _callsAlone < MostCallsAlone && !IsHeldForMedia;
    }

    /// <summary>What was called listens: the next words are for it, as when the name is said alone.</summary>
    /// <param name="wasListening">It showed that already.</param>
    private void ListenAfterCall(bool byKey, bool wasListening)
    {
        List<Action> events;
        EarlybirdUpdate? said = null;
        lock (_stateLock)
        {
            if (_disposed || _isCommandActive) return;
            int before = _callsAlone;
            // The user may have gone on by now.
            if (_saidMeanwhile is { } words && words.Generation == _earlybirdStreamGeneration)
            {
                lock (_audioLock) if (_lastSpeechCursor > _ring.LastCommittedCursor) said = words.Update;
            }
            _saidMeanwhile = null;
            events = ActivateCommandCaptureLocked(string.Empty, asSteering: _hasRunningTask(), viaWakeWord: !byKey, manualTrigger: byKey, baseline: string.Empty,
                wasListening: wasListening);
            _callsAlone = before + 1;
        }
        _appState.AppendLog(wasListening ? "No words after the call yet: still listening" : "Called by name: listening");
        foreach (var act in events) act();
        if (said is not null) TakeLiveWords(said);
    }

    /// <summary>For the log: what spoke against the words that were left out last.</summary>
    private string _leftOutBecause = "";

    /// <summary>For the log: how much quieter than the user's commands something was, and how like the voice that called.</summary>
    private string Compared(float loudness, float? usual, CallerVoice.Heard? voice) => string.Join(", ", new[]
    {
        usual is { } u ? FormattableString.Invariant($"{u - loudness:0} dB quieter") : null,
        _caller.Likeness(voice) is { } likeness ? FormattableString.Invariant($"voice {likeness:0.00}") : null
    }.Where(part => part is not null));

    /// <summary>Open mic: speech without the name that is much quieter than the user's own commands.</summary>
    private void IgnoreTooQuiet()
    {
        _appState.AppendLog($"Open mic: ignored somebody else, by the voice or from further away ({_leftOutBecause}; say \"{_appState.WakeWord}\" to address Benson)");
        OpenMicHeardSideTalk();
        _brain?.VoiceHoldHeardNothingForBenson();
        ResetPhaseToSleepingIfIdle();
    }

    /// <param name="beganAt">When the words began: a long sentence must not be too late because it took long to say.</param>
    /// <param name="isTheCaller">The voice is known to be the one that called.</param>
    private void DeliverSteeringNote(string note, bool fromOpenSession, SpokenAddress? address, double beganAt, bool isTheCaller)
    {
        note = OwnWords?.Corrected(note) ?? note;
        double? sinceOwnCommand;
        bool isRest;
        lock (_stateLock)
        {
            sinceOwnCommand = _lastOwnCommandHandedOffAt > 0.0
                ? Math.Max(0.0, beganAt - _lastOwnCommandHandedOffAt)
                : null;
            isRest = sinceOwnCommand is { } gap && CommandJoining.IsTheRest(gap, isTheCaller);
            // Once somebody else has spoken in between, what follows is no longer the rest of the user's sentence.
            if (_othersHeard is not null) sinceOwnCommand = null;
        }

        // In Live that is decided for everything that is said (LiveDecision).
        if (fromOpenSession && !IsLive &&
            _appState.UseLocalAddresseeFilter &&
            !isRest &&
            !OpenMicAddressee.AllowsSteering(note, sinceOwnCommand))
        {
            _appState.AppendLog($"Mid-task: ignored speech not addressed to Benson (say \"{_appState.WakeWord}\" to steer)");
            OpenMicHeardSideTalk();
            _brain?.VoiceHoldHeardNothingForBenson();
            return;
        }

        lock (_stateLock)
        {
            _lastOwnCommandHandedOffAt = NowSeconds();
            _lastExchangeAt = _lastOwnCommandHandedOffAt;
            _lastCommittedAddress = address;
            _othersHeard = null;
        }
        if (fromOpenSession) OpenMicUsed();
        else OpenMicStillInUse();
        _appState.AppendLog($"STT (steer): {note}");
        OwnWords?.Heard(note);
        if (!LeftToLive(note, fromOpenSession)) SteeringNoteReceived?.Invoke(note, fromOpenSession);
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

    private void DispatchFinalText(string text, bool openSession, bool isAnswer, PushToTalkMode? pttMode, SpokenAddress? address)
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
            text = OwnWords?.Corrected(text) ?? text;
            if (openSession && !IsLive &&
                VoiceTurnPolicy.ShouldDropOpenMicCommand(text, filterEnabled: _appState.UseLocalAddresseeFilter, answerWindowOpen: isAnswer))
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
                _lastExchangeAt = _lastOwnCommandHandedOffAt;
                _lastCommittedAddress = address;
                _othersHeard = null;
            }
            var taskBefore = Joining?.RunningTask();
            OwnWords?.Heard(text);
            if (!LeftToLive(text, openSession)) CommandCommitted?.Invoke(text, openSession);
            RememberCommitted(text, taskBefore);
            ConsumeLatestAddress();
            // Nothing is being done about it: a lone "yeah" that the live words had taken for more, or something that was over
            // at once. "Thinking" would stay up for good otherwise.
            ResetPhaseToSleepingIfIdle();
        }
    }

    // MARK: Joining speech that goes on right after its command (see CommandJoining)

    private void NotePendingCommit(bool viaPushToTalk, bool viaWakeWord, bool fromOpenSession, SpokenAddress? address, float loudness, Task<CallerVoice.Heard?>? voice)
    {
        lock (_stateLock)
        {
            _lastCommitted = null;
            // Push-to-talk ends where the key is released.
            if (viaPushToTalk) { _pendingCommit = null; return; }
            lock (_audioLock)
            {
                _pendingCommit = new CommittedCommand(
                    string.Empty, Guid.Empty, NowSeconds(), _ring.WriteCursor, _commandStartCursor, viaWakeWord, fromOpenSession, address, loudness, voice)
                {
                    Played = fromOpenSession ? null : PlayedLoudnessLocked(_commandStartCursor)
                };
            }
            if (_pendingCommit.Played is { } played && played > SpeechLoudness.Nothing)
                _appState.AppendLog($"Voice: what plays is {loudness - played:0} dB quieter than the command");
        }
    }

    /// <summary>
    /// How long the person has been quiet, for the command that is being handed over. Null when it cannot go on: it was
    /// not spoken, or it ended where the key was released.
    /// </summary>
    public double? SecondsSinceLastWord()
    {
        lock (_stateLock)
        {
            if (_pendingCommit is null) return null;
            lock (_audioLock) return Math.Max(0, _ring.WriteCursor - _lastSpeechCursor) / 16_000.0;
        }
    }

    /// <summary>The command started a task: speech that follows at once may still join it.</summary>
    private void RememberCommitted(string text, Guid? taskBefore)
    {
        var task = Joining?.RunningTask();
        lock (_stateLock)
        {
            // A command that was taken: this is how loud the user is, and this is their voice.
            if (_pendingCommit is { Loudness: > -100 } taken && task is not null)
            {
                if (taken.ViaWakeWord) _userLoudness.Clear();
                _userLoudness.Enqueue(taken.Loudness);
                if (_userLoudness.Count > 5) _userLoudness.Dequeue();
                if (taken.Voice is { } voice) _ = RememberVoiceAsync(voice, taken.ViaWakeWord);
            }
            _lastCommitted = _pendingCommit is { } pending && task is { } id && task != taskBefore
                ? pending with { Text = text, TaskId = id }
                : null;
            _pendingCommit = null;
        }
    }

    private async Task RememberVoiceAsync(Task<CallerVoice.Heard?> heard, bool called)
    {
        CallerVoice.Heard? voice;
        try { voice = await heard.ConfigureAwait(false); }
        catch { return; }
        lock (_stateLock) _caller.Took(voice, called);
    }

    /// <summary>Listens to whose voice it is, once per pause, next to the final pass.</summary>
    private void StartVoiceCheckLocked()
    {
        if (VoiceModel is not { IsReady: true } model) return;
        long from = _continues is null ? _commandStartCursor : _continuesFrom;
        if (CoveringVoiceCheckLocked(from) is not null) return;
        short[] audio;
        long speech;
        lock (_audioLock)
        {
            speech = _lastSpeechCursor;
            audio = _continues is null ? SnapshotCommandAudio() : SnapshotSince(from);
        }
        _voiceCheck = new VoiceCheck(_sessionGeneration, from, speech, Task.Run(() => CallerVoice.Hear(model, audio)));
    }

    /// <summary>The check on the speech from this cursor on, when nothing was said after it began.</summary>
    private VoiceCheck? CoveringVoiceCheckLocked(long from)
    {
        lock (_audioLock)
        {
            return _voiceCheck is { } check && check.Generation == _sessionGeneration && check.From == from && _lastSpeechCursor <= check.SpeechCursor + 800
                ? check : null;
        }
    }

    private static CallerVoice.Heard? Known(Task<CallerVoice.Heard?>? voice) => voice is { IsCompletedSuccessfully: true } ? voice.Result : null;

    /// <summary>The command handed over last, when the speech that begins now still belongs to it.</summary>
    private CommittedCommand? CommandStillOpenLocked()
    {
        if (_lastCommitted is not { } last || Joining is not { } joining) return null;
        long onset;
        lock (_audioLock) onset = _lastSpeechOnsetCursor;
        return (CommandJoining.Continues((onset - last.Cursor) / 16_000.0, NowSeconds() - last.At) || joining.WaitsForMore?.Invoke(last.TaskId) == true) &&
               joining.CanJoin(last.TaskId) ? last : null;
    }

    /// <summary>The command and what followed, as one stretch of audio, or only what followed when the command's own is no longer usable.</summary>
    private (short[] Audio, bool IsWhole) SnapshotJoinedAudio(CommittedCommand first)
    {
        lock (_audioLock)
        {
            long end = UserSpokeUntil();
            bool whole = CommandJoining.IsWhole(first.WindowStart, end, _muteEndCursor, _ring.Capacity);
            return (_ring.ReadRange(whole ? first.WindowStart : first.Cursor, end, _muteEndCursor), whole);
        }
    }

    /// <summary>
    /// Hears the command and what followed as one sentence and starts the command over with it. If the command did
    /// something in the meantime, what followed goes to it as a note, as other speech during a task does.
    /// </summary>
    /// <param name="maybeSomebodyElse">The audio of what followed, when it may have been somebody else: then the model decides whether it belongs to the command.</param>
    private void CommitContinuation(CommittedCommand first, string tail, bool liveWordsFit, FinalPass? finalPass, (short[] Audio, bool IsWhole) said, bool fromOpenSession, short[]? maybeSomebodyElse,
        double beganAt, bool isTheCaller)
    {
        // With Benson's name in what followed, the whole is no longer something that may be for somebody else.
        if (!fromOpenSession) first = first with { FromOpenSession = false };
        // The live words hold what a video said as well.
        bool plays = IsHeldForMedia;
        if (plays) liveWordsFit = false;
        CancellationToken ct;
        int joining;
        lock (_stateLock)
        {
            if (_disposed) return;
            CancelAndDispose(ref _steeringRefineCts);
            _steeringRefineCts = new CancellationTokenSource();
            ct = _steeringRefineCts.Token;
            joining = ++_joinings;
        }
        var wakeWord = _appState.WakeWord;
        var hearing = Task.Run(async () =>
        {
            try
            {
                if (maybeSomebodyElse is not null)
                {
                    var alone = maybeSomebodyElse.Length >= MinSpeechClipSamples && _parakeet.IsModelDownloaded && !_appState.UsesSystemSpeechForCommands
                        ? await TranscribeWithParakeetAsync(maybeSomebodyElse, wakeWord, capturedViaWakeWord: false, ct).ConfigureAwait(false)
                        : null;
                    if (ct.IsCancellationRequested) return;
                    var rest = alone is { Text.Length: > 0 } a ? a.Text : liveWordsFit ? tail : string.Empty;
                    if (rest.Length > 0 && JoinTo(first, first.Text, heardAfter: rest) is not null)
                    {
                        _appState.AppendLog($"STT (after the command, maybe somebody else): {rest}");
                        lock (_stateLock) _lastCommitted = null;
                    }
                    else _brain?.VoiceHoldHeardNothingForBenson();
                    return;
                }
                bool guesses = plays || !_appState.SpeechPlan.LiveWordsFitTheLanguage;
                var spliced = guesses ? first.Text : $"{first.Text} {tail}";
                (string Text, int LatencyMs, SpokenAddress? Address)? heard = null;
                bool system = _appState.UsesSystemSpeechForCommands;
                bool viaWakeWord = first.ViaWakeWord && said.IsWhole;
                if (said.Audio.Length >= MinSpeechClipSamples && system)
                    heard = await TranscribeWithSystemSpeechAsync(said.Audio, wakeWord, viaWakeWord, ct).ConfigureAwait(false);
                else if (said.Audio.Length >= MinSpeechClipSamples && _parakeet.IsModelDownloaded)
                    heard = await (said.IsWhole && finalPass is not null ? finalPass.Task : TranscribeWithParakeetAsync(said.Audio, wakeWord, viaWakeWord, ct)).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;
                var whole = heard is not { Text.Length: > 0 } h ? spliced
                    : !said.IsWhole ? $"{first.Text} {h.Text}"
                    : system ? h.Text : VoiceCommandParsers.SelectBestRefinedTranscript(spliced, h.Text, liveWordsFit);
                // Only a sound after it, or words nobody could make out: the command goes on as it is.
                if (CommandJoining.AddsNothing(first.Text, whole))
                {
                    _brain?.VoiceHoldHeardNothingForBenson();
                    return;
                }
                double now = NowSeconds();
                long cursor;
                lock (_audioLock) cursor = _ring.LastCommittedCursor;
                if (JoinTo(first, whole, heardAfter: null) is { } task)
                {
                    _appState.AppendLog($"STT (joined with the command before): {whole}");
                    bool goesOn;
                    lock (_stateLock)
                    {
                        _lastCommitted = first with { Text = whole, TaskId = task, At = now, Cursor = cursor, Pieces = first.Pieces + 1 };
                        _lastExchangeAt = _lastOwnCommandHandedOffAt = now;
                        _othersHeard = null;
                        // The person went on while the two halves were joined: that belongs to the new task, which waits for it too.
                        goesOn = _continues?.TaskId == first.TaskId;
                        if (goesOn) _continues = _lastCommitted;
                    }
                    if (goesOn) Joining?.Hold(task);
                }
                else
                {
                    DeliverSteeringNote(guesses ? whole : tail, fromOpenSession, address: null, beganAt, isTheCaller);
                }
            }
            finally
            {
                // Not while the person still speaks, or while what they said after this is being joined.
                bool isOver;
                lock (_stateLock) isOver = joining == _joinings && _continues is null;
                if (isOver) Joining?.Release();
            }
        }, CancellationToken.None);
        lock (_stateLock) _steeringRefine = hearing;
    }

    private Guid? JoinTo(CommittedCommand first, string words, string? heardAfter)
    {
        // The sentence is still said to Benson the way it began.
        lock (_stateLock)
        {
            _lastCommittedAddress = first.Address;
            _pendingCommit = first;
        }
        var task = Joining?.Join(first.TaskId, words, heardAfter, first.FromOpenSession);
        lock (_stateLock) _pendingCommit = null;
        ConsumeLatestAddress();
        return task;
    }

    // MARK: Final pass (the voice pack's text, during the end-of-speech wait)

    /// <summary>
    /// Runs the voice pack on the whole command so far as soon as the speaker pauses, once per pause. Speech that
    /// resumes drops it; the commit reuses it. When the last word ended softly after it began, one more hears all of it.
    /// </summary>
    private void StartFinalPassLocked(int silenceMs)
    {
        var first = _continues is { } open && Joining?.CanJoin(open.TaskId) == true ? open : null;
        bool again = false;
        if (_finalPass is { } old)
        {
            lock (_audioLock)
            {
                if (CoversCommandLocked(old, first))
                {
                    if (!MissesSoftEndLocked(old) || silenceMs < (PlaysNowLocked ? SoftEndMs : SoftEndSeconds * 1000)) return;
                    again = true;
                }
            }
            DropFinalPassLocked();
        }
        if (!_usingEarlybird || _appState.UsesSystemSpeechForCommands ||
            CurrentPowerPolicy().IsConstrained || !_parakeet.IsModelDownloaded)
            return;
        var wakeWord = _appState.WakeWord;
        if (first is null &&
            !EarlybirdLocalStt.ShouldRefineWithParakeet(_latestEarlybirdUpdate, _latestCommandText, wakeWord, _capturedViaWakeWord))
            return;
        short[] audio;
        long start, speech, end;
        lock (_audioLock)
        {
            // Speech that goes on with the command before it is heard together with it, as it will be at the commit.
            bool whole = true;
            (audio, whole) = first is null ? (SnapshotCommandAudio(), true) : SnapshotJoinedAudio(first);
            if (!whole) return;
            start = first?.WindowStart ?? _commandStartCursor;
            (speech, end) = (_lastSpeechCursor, _ring.WriteCursor);
        }
        if (audio.Length < MinSpeechClipSamples) return;
        bool viaWakeWord = first?.ViaWakeWord ?? _capturedViaWakeWord;
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _finalPass = new FinalPass(_sessionGeneration, start, speech, end, silenceMs, cts,
            Task.Run(() => TranscribeWithParakeetAsync(audio, wakeWord, viaWakeWord, token), CancellationToken.None));
        if (again && _hasFiredSpeculativeDraft) _ = DraftFromFinalPassAsync(_finalPass, !_capturedViaWakeWord && !_capturedViaManualTrigger && _appState.IsSessionAwake);
    }

    /// <summary>True when the pass is for this command and no speech came after it began.</summary>
    private bool CoversCommandLocked(FinalPass pass, CommittedCommand? continues) =>
        pass.Generation == _sessionGeneration && pass.WindowStart == (continues?.WindowStart ?? _commandStartCursor) &&
        _lastSpeechCursor <= pass.SpeechCursor + 800;

    /// <summary>Whether the last word may have ended softly after this pass began.</summary>
    private bool MissesSoftEndLocked(FinalPass pass) => pass.Misses(_softEndCursor) || (pass.QuietMs < SoftEndMs && PlaysNowLocked);

    private void DropFinalPassLocked()
    {
        var pass = _finalPass;
        _finalPass = null;
        if (pass is null) return;
        try { pass.Cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// The final pass for the commit, when it covers this command and no speech came after it began (what followed is
    /// the end-of-speech silence).
    /// </summary>
    private FinalPass? TakeFinalPassForCommit(CommittedCommand? continues)
    {
        lock (_stateLock)
        {
            if (_finalPass is not { } pass) return null;
            bool covers;
            lock (_audioLock) covers = CoversCommandLocked(pass, continues) && !MissesSoftEndLocked(pass);
            if (!covers)
            {
                DropFinalPassLocked();
                return null;
            }
            _finalPass = null;
            return pass;
        }
    }

    /// <summary>
    /// Whether live words that change during the pause drop the draft. Not while the final pass on the same audio is out:
    /// it replaces the draft itself when it heard something else, and speech that resumes ends both.
    /// </summary>
    public static bool LateWordsDropDraft(bool finalPassOut, bool draftsOnLiveWordsOnly) => !finalPassOut || draftsOnLiveWordsOnly;

    /// <summary>The live words are English only, and hold what somebody else said after the command as well.</summary>
    private bool LiveWordsFit
    {
        get
        {
            lock (_audioLock) if (OthersTalkedOn) return false;
            return _appState.SpeechPlan.LiveWordsFitTheLanguage;
        }
    }

    /// <summary>Moves the draft to the final pass's words once they are in (same pause, nothing resumed).</summary>
    private async Task DraftFromFinalPassAsync(FinalPass pass, bool fromOpenSession)
    {
        var result = await pass.Task.ConfigureAwait(false);
        string text;
        lock (_stateLock)
        {
            if (!ReferenceEquals(_finalPass, pass) || !_isCommandActive || !_hasFiredSpeculativeDraft) return;
            text = result is { Text.Length: > 0 } heard
                ? VoiceCommandParsers.SelectBestRefinedTranscript(_latestCommandText, heard.Text, LiveWordsFit)
                : LiveWordsFit ? _latestCommandText : string.Empty;
        }
        if (text.Length == 0) return;
        SpeculativeDraftRequested?.Invoke(text, fromOpenSession);
    }

    /// <summary>
    /// Transcribes a command with the system speech engine in the person's language (Windows Speech), for a language
    /// the voice pack does not cover. Null when the engine has nothing.
    /// </summary>
    /// <summary>A language the voice pack does not cover, or one that was picked in Settings.</summary>
    private Task<string?> HearInItsLanguageAsync(short[] pcm16k, CancellationToken ct)
    {
        var plan = _appState.SpeechPlan;
        return plan.Picked is { } picked ? HearPicked(pcm16k, picked, ct) : _windowsSpeech.TranscribePcm16Async(pcm16k, plan.PrimaryLanguageTag, ct);
    }

    /// <summary>Tests hear without the library.</summary>
    internal Func<short[], SpokenLanguage, CancellationToken, Task<string?>> HearPicked { get; set; } = TinySpeech.Shared.HearAsync;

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
            var raw = await HearInItsLanguageAsync(pcm16k, ct).ConfigureAwait(false);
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
            if (string.IsNullOrWhiteSpace(whole.Text) && !ct.IsCancellationRequested)
            {
                // Now and then the voice pack hears nothing in clear speech, and hears it with a moment of silence in front.
                pcm16k = [.. new short[3_200], .. pcm16k];
                whole = await _parakeet.TranscribeWordsAsync(pcm16k, ct).ConfigureAwait(false);
            }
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
            // Only the name, or nothing.
            if (cleaned.Length == 0 && address is null) return null;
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

    /// <param name="goesOn">After a command was handed over: what was said since then is heard too. On a slow computer
    /// getting here takes a while, and the person may have said the rest of their sentence in it.</param>
    internal void BeginRecognitionSession(bool goesOn = false)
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
            // Words from before the recognizer starts over belong to the command that was just taken.
            _saidMeanwhile = null;
            _lastProcessedTranscriptLength = 0;
            BeginTranscriptLocked();
            ResetCaptureFieldsLocked();
        }

        long? since = null;
        if (goesOn && usingEb)
            lock (_audioLock) since = CommandJoining.StartOfWhatFollowed(_muteEndCursor, _ring.LastCommittedCursor, _lastSpeechCursor);
        if (since is { } start)
        {
            ListenFrom(start, forgetEarlier: false);
            return;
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
        _lastAcousticSilenceMs = 0;
        _lastSilenceTickAt = double.NegativeInfinity;
        _speechResumedAt = double.NegativeInfinity;
        _pauseTargetMs = 0;
        _isSteeringCapture = false;
        if (_continues is not null)
        {
            _continues = null;
            Joining?.Release();
        }
        _capturedViaWakeWord = false;
        _capturedViaManualTrigger = false;
        _capturedViaPushToTalk = false;
        _captureAddress = null;
        CancelPendingBareWakeLocked();
        BeginSentenceLocked();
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
                    if (shouldCommit && !token.IsCancellationRequested && FallbackExtensionLocked() is { } more)
                    {
                        ResetSilenceCommitTimerLocked(more, allowWhilePtt);
                        return;
                    }
                }
                if (shouldCommit)
                {
                    CommitCommand();
                }
            }
            catch (OperationCanceledException) { }
        }, token);
    }

    /// <summary>Whether the fallback timer should stand back because the pause is being heard, or the speaker went on.</summary>
    private int? FallbackExtensionLocked()
    {
        if (_latestCommandText.Length == 0 || _hasSentEndAudioFlush || _capturedViaPushToTalk || !double.IsFinite(_lastCommandChangedAt))
            return null;
        double now = NowSeconds();
        int Since(double t) => double.IsFinite(t) ? (int)Math.Min((now - t) * 1000.0, 1_000_000) : 1_000_000;
        // The voice in a song or a video never stops. By the clock: a microphone that has stopped sending is not somebody who
        // goes on talking.
        int? sinceVoice = null;
        if (!IsHeldForMedia || IsRestOfCommandLocked)
        {
            lock (_audioLock) if (_lastVoiceInFrontCursor > _commandStartCursor) sinceVoice = Since(_lastVoiceInFrontAt);
        }
        return VoiceEndpointPolicy.FallbackExtensionMs(
            pauseMs: _lastAcousticSilenceMs,
            msSincePauseHeard: Since(_lastSilenceTickAt),
            targetMs: _pauseTargetMs,
            msSinceResumed: _speechResumedAt >= _lastCommandChangedAt ? Since(_speechResumedAt) : null,
            msSinceText: Since(Math.Max(_lastCommandChangedAt, _packHeardAt)),
            fallbackMs: FallbackWaitMs(_latestCommandText),
            msSinceVoice: sinceVoice);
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
            _vad.NoteHandOver();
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
            _pauseBelow = default;
        }
    }

    private short[] SnapshotCommandAudio()
    {
        lock (_audioLock)
        {
            long floorCursor = Math.Max(_muteEndCursor, _ring.LastCommittedCursor);
            return _ring.ReadRange(_commandStartCursor, UserSpokeUntil(), floorCursor);
        }
    }

    /// <summary>Whether somebody else has talked on since the user's last sound. Call it under the audio lock.</summary>
    private bool OthersTalkedOn => _somebodyElseCursor > Math.Max(_lastVoiceInFrontCursor, _commandStartCursor);

    /// <summary>
    /// Where the command's audio ends: now, or a moment after the user's last sound when somebody else has talked on since.
    /// Call it under the audio lock.
    /// </summary>
    private long UserSpokeUntil() =>
        OthersTalkedOn && _lastVoiceInFrontCursor > _commandStartCursor ? Math.Min(_ring.WriteCursor, _lastVoiceInFrontCursor + 4_800) : _ring.WriteCursor;

    private short[] SnapshotSince(long cursor)
    {
        lock (_audioLock) return _ring.ReadRange(cursor, _ring.WriteCursor, Math.Max(_muteEndCursor, _ring.LastCommittedCursor));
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
