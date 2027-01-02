using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.Updates;

namespace Benson.Core.State;

public sealed class PopoverMetricsState : INotifyPropertyChanged
{
    private readonly object _visLock = new();
    private bool _isVisible;
    private RectD? _popoverFrame;
    private string _bufferedHeardPreview = string.Empty;
    private float _micLevel;
    private string _lastHeardPreview = string.Empty;
    private int _memoryMb;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsVisibleForAudioTap
    {
        get { lock (_visLock) return _isVisible; }
    }

    public bool IsPointInsideOpenSettingsPopover(PointD point, double padding = 12)
    {
        lock (_visLock)
        {
            if (!_isVisible) return false;
            if (_popoverFrame is null) return true;
            return _popoverFrame.Value.InsetBy(-padding, -padding).Contains(point);
        }
    }

    public string CurrentHeardPreview
    {
        get { lock (_visLock) return _bufferedHeardPreview; }
    }

    public float MicLevel
    {
        get => _micLevel;
        private set { if (SetField(ref _micLevel, value)) { } }
    }

    public string LastHeardPreview
    {
        get => _lastHeardPreview;
        private set { SetField(ref _lastHeardPreview, value); }
    }

    public int MemoryMb
    {
        get => _memoryMb;
        set { SetField(ref _memoryMb, value); }
    }

    public void SetPopoverVisible(bool visible, RectD? frame = null)
    {
        string preview;
        lock (_visLock)
        {
            _isVisible = visible;
            _popoverFrame = visible ? frame : null;
            preview = _bufferedHeardPreview;
        }
        if (visible)
        {
            if (LastHeardPreview != preview) LastHeardPreview = preview;
        }
        else if (MicLevel != 0)
        {
            MicLevel = 0;
        }
    }

    public void UpdateMicLevelIfVisible(float level)
    {
        if (!IsVisibleForAudioTap) return;
        if (MathF.Abs(_micLevel - level) > 0.002f || (level == 0 && _micLevel != 0))
            MicLevel = level;
    }

    public void UpdateHeardPreviewIfVisible(string preview)
    {
        bool vis;
        lock (_visLock)
        {
            _bufferedHeardPreview = preview;
            vis = _isVisible;
        }
        if (vis && LastHeardPreview != preview)
            LastHeardPreview = preview;
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}

public sealed class CursorOverlayState : INotifyPropertyChanged
{
    private const int DrawnSize = 56, RememberedMs = 400;
    private readonly List<(long At, PointD Point)> _drawn = [];
    private PointD? _agentCursorPoint;
    private int _agentCursorClickTick;

    /// <summary>
    /// Where the pointer was drawn a moment ago. Some systems have it in every picture of the screen, and there it is not
    /// something that the app has done.
    /// </summary>
    public IReadOnlyList<RectD> RecentAreas()
    {
        lock (_drawn)
        {
            _drawn.RemoveAll(d => Environment.TickCount64 - d.At > RememberedMs);
            return [.. _drawn.Select(d => d.Point).Concat(_agentCursorPoint is { } now ? [now] : []).Select(p => new RectD(p.X - DrawnSize / 2.0, p.Y - DrawnSize / 2.0, DrawnSize, DrawnSize))];
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public PointD? AgentCursorPoint
    {
        get => _agentCursorPoint;
        set
        {
            if (_agentCursorPoint == value) return;
            lock (_drawn)
            {
                if (_agentCursorPoint is { } left) _drawn.Add((Environment.TickCount64, left));
                _agentCursorPoint = value;
            }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AgentCursorPoint)));
        }
    }

    public int AgentCursorClickTick
    {
        get => _agentCursorClickTick;
        set
        {
            if (_agentCursorClickTick == value) return;
            _agentCursorClickTick = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AgentCursorClickTick)));
        }
    }
}

/// <summary>
/// Isolated ~15-20 Hz live voice level state for the unified top bar's mic/waveform indicator.
/// Kept off <see cref="AppState"/>'s main <see cref="INotifyPropertyChanged"/> stream so audio
/// ticks never cause Settings or unrelated HUD layers to re-evaluate.
/// </summary>
public sealed class VoiceMeterState : INotifyPropertyChanged
{
    public const float NoiseFloor = 0.025f;
    public const float MinDelta = 0.002f;

    private readonly object _lock = new();
    private float _level;
    private static readonly float[] Silence = new float[7];
    private float[] _recent = Silence;

    public event PropertyChangedEventHandler? PropertyChanged;

    public float Level
    {
        get { lock (_lock) return _level; }
    }

    /// <summary>The last few levels, the newest first: a wave shows them side by side.</summary>
    public IReadOnlyList<float> Recent
    {
        get { lock (_lock) return _recent; }
    }

    public void Update(float rawLevel)
    {
        float clamped = float.IsFinite(rawLevel) ? Math.Clamp(rawLevel, 0f, 1f) : 0f;
        float clean = clamped < NoiseFloor ? 0f : clamped;
        bool changed;
        lock (_lock)
        {
            _recent = clean == 0f ? Silence : [clean, .. _recent[..^1]];
            changed = MathF.Abs(_level - clean) > MinDelta || (clean == 0f && _level != 0f);
            if (changed) _level = clean;
        }
        if (changed)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Level)));
    }

    public void Reset() => Update(0f);
}

/// <summary>Small bars in the bar while the user speaks, and on a card that waits for an answer. They move with the voice: whoever sees them move knows that Benson hears them.</summary>
public static class VoiceWaveShape
{
    public const double Height = 14, BarWidth = 2.4, Gap = 2;
    /// <summary>How far each bar is behind the voice, and how much of it it shows: the middle one moves first and most.</summary>
    public static readonly IReadOnlyList<(int Behind, double Share)> Small = [(2, 0.55), (1, 0.8), (0, 1), (1, 0.75), (2, 0.5)];
    /// <summary>In the bar it stands alone, so it is longer.</summary>
    public static readonly IReadOnlyList<(int Behind, double Share)> Wide =
    [
        (6, 0.3), (5, 0.45), (4, 0.4), (3, 0.65), (2, 0.55), (1, 0.85), (0, 1), (1, 0.8), (2, 0.6), (3, 0.7), (4, 0.4), (5, 0.45), (6, 0.3)
    ];

    /// <summary>Speech at a desk is a quiet signal, so its square root is drawn.</summary>
    public static double BarHeight(double share, float level) => 3 + (Height - 3) * Math.Min(1, Math.Sqrt(level) * 1.35) * share;
}

public sealed partial class AppState : INotifyPropertyChanged
{
    public const double DefaultDrawingFadeSeconds = 8.0;

    private readonly ISecretStore _secrets;
    private readonly string? _settingsPath;
    private readonly string _eventsLogPath;
    private readonly object _logLock = new();
    private readonly object _flushIoLock = new();
    private readonly object _usageLock = new();
    private readonly List<string> _recentLog = [];
    private bool _logFlushPending;
    private CancellationTokenSource? _replyHideCts;
    private CancellationTokenSource? _errorPillHideCts;
    private CancellationTokenSource? _cursorHideCts;
    private CancellationTokenSource? _undoHideCts;
    private CancellationTokenSource? _drawingsHideCts;
    private DateTimeOffset _drawingsFadeAt = DateTimeOffset.MinValue;
    private bool _isReplyHoverPaused;
    /// <summary>Until when somebody may still be reading the reply.</summary>
    private DateTimeOffset? _replyReadUntil;

    private AppSettings _settings;

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Say this reply. False: it is still being written, and what is complete of it can be said already.</summary>
    public event Action<string, bool>? ReplySpeakRequested;
    /// <summary>The reply is only shown, whatever was said of it so far.</summary>
    public event Action? ReplyGoesSilent;
    /// <summary>Whatever is being said stops: spoken replies were turned off, or this one is no longer wanted.</summary>
    public event Action? VoiceReplyDisabled;
    public event Action? DrawingsChanged;
    public event Action? LogChanged;

    public PopoverMetricsState PopoverMetrics { get; } = new();
    /// <summary>What the user is saying, for the bar.</summary>
    public LiveCaption LiveCaption { get; } = new();
    public CursorOverlayState CursorOverlay { get; } = new();
    /// <summary>What lies on the bar and waits for a question.</summary>
    public BarDrop Drop { get; } = new();
    public VoiceMeterState VoiceMeter { get; } = new();
    public Func<RectD, double?>? RegionLuminanceSampler { get; set; }
    /// <summary>The displays, without the bars of the system.</summary>
    public Func<IReadOnlyList<RectD>>? GetDisplays { get; set; }
    /// <summary>The room that words take in Benson's handwriting, in letters of a size.</summary>
    public Func<string, double, SizeD>? MeasureInk { get; set; }
    public Func<int>? GetFrontmostPid { get; set; }
    /// <summary>Whether Benson is saying something right now. A reply stays until it has been said.</summary>
    public Func<bool>? IsSpeaking { get; set; }
    /// <summary>Nobody would hear a spoken reply now: the sound is off, or there is nothing to play or say it with.</summary>
    public Func<bool>? IsComputerSilent { get; set; }
    /// <summary>Has a screen reader say something, at once if it is urgent.</summary>
    public Action<string, bool>? Announce { get; set; }
    private int _drawingsOwnerPid;

    public AppState(ISecretStore secrets, bool earlybirdAvailable = false, string? settingsPath = null, string? eventsLogPath = null)
    {
        _secrets = secrets;
        _settingsPath = settingsPath;
        _eventsLogPath = eventsLogPath ?? BensonPaths.EventsLogPath;
        _settings = SettingsStore.Load(settingsPath);
        if (string.IsNullOrWhiteSpace(_settings.OpenRouterModelId))
            _settings.OpenRouterModelId = OpenRouterCatalog.DefaultModel;
        _isWakeListeningEnabled = ListeningPersistencePolicy.ResolveInitialListeningEnabled(_settings);
        _isMuted = _settings.IsMuted;
        _isEarlybirdAvailable = earlybirdAvailable;
        _preferredSpeechLanguages = SpeechLanguagePlan.SystemPreferredLanguages();
        _parakeetModelChoice = ResolveParakeetModelChoice();
        _monthlyUsageStats = RollingUsageLedger.Aggregate(_settings.MonthlyUsageBuckets);
        SensitiveSiteGuard.Shared.UpdateUserEntries(ExcludedEntries());
        DropRetiredKeys();
        RefreshSecretStatus();
    }

    /// <summary>The key of the Google helper model, which is gone. Deleted once, without looking whether there is one.</summary>
    private void DropRetiredKeys()
    {
        if (!_settings.HasRetiredKeys) return;
        _settings.HasRetiredKeys = false;
        _secrets.Delete(SecretAccount.GeminiDecision);
        Persist();
    }

    public AppSettings SnapshotSettings() => _settings;

    // Runtime state
    private JarvisPhase _phase = JarvisPhase.Sleeping;
    public JarvisPhase Phase
    {
        get => _phase;
        set
        {
            var from = _phase;
            if (!SetField(ref _phase, value)) return;
            CountTime(value);
            if (value != JarvisPhase.Acting) LiveStatusTarget = string.Empty;
            if (ScreenReaderWords.For(from, value) is { } words) Announce?.Invoke(words, value == JarvisPhase.Error);
        }
    }

    private bool _isSessionAwake;
    /// <summary>Listening without the name. <see cref="Audio.OpenMicWindow"/> says for how long.</summary>
    public bool IsSessionAwake
    {
        get => _isSessionAwake;
        set
        {
            if (!value) StaysOn = false;
            SetField(ref _isSessionAwake, value);
        }
    }

    /// <summary>Turned on with its key: awake until it is turned off, however long that is (<see cref="Audio.OnOff"/>).</summary>
    public bool StaysOn { get; set; }

    private bool _isMuted;
    /// <summary>
    /// The microphone is off, but Benson is on: a task goes on, and you can type. Saved, so that a restart, such as the one
    /// for an update, does not open the microphone again.
    /// </summary>
    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (_settings.IsMuted != value)
            {
                _settings.IsMuted = value;
                Persist();
            }
            SetField(ref _isMuted, value);
        }
    }

    private string? _barNote;
    private int _barNotes;
    /// <summary>Said by the bar for a moment, where it would otherwise be gone.</summary>
    public string? BarNote { get => _barNote; set => SetField(ref _barNote, value); }

    public void ShowBarNote(string text, double seconds = 1.4)
    {
        int shown = Interlocked.Increment(ref _barNotes);
        BarNote = text;
        _ = Task.Delay(TimeSpan.FromSeconds(seconds)).ContinueWith(_ =>
        {
            if (Volatile.Read(ref _barNotes) == shown) BarNote = null;
        }, TaskScheduler.Default);
    }

    private bool _isSmiling;
    private int _smiles;
    /// <summary>The mascot is glad for a moment, because a task went well.</summary>
    public bool IsSmiling { get => _isSmiling; private set => SetField(ref _isSmiling, value); }

    public void Smile(double seconds = 1.6)
    {
        int smile = Interlocked.Increment(ref _smiles);
        IsSmiling = true;
        _ = Task.Delay(TimeSpan.FromSeconds(seconds)).ContinueWith(_ =>
        {
            if (Volatile.Read(ref _smiles) == smile) IsSmiling = false;
        }, TaskScheduler.Default);
    }

    private bool _isWakeListeningEnabled = true;
    public bool IsWakeListeningEnabled
    {
        get => _isWakeListeningEnabled;
        set
        {
            if (_isWakeListeningEnabled == value && _settings.ListeningEnabled == value) return;
            _isWakeListeningEnabled = value;
            // Off is off, and on starts with the microphone on.
            IsMuted = false;
            _settings.ListeningEnabled = value;
            Persist();
            // Off is off, and on starts with the microphone on.
            IsMuted = false;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ListeningEnabled));
        }
    }

    private string? _errorPillLabel;
    public string? ErrorPillLabel { get => _errorPillLabel; set => SetField(ref _errorPillLabel, value); }

    private bool _pausedByUserTakeover;
    public bool PausedByUserTakeover { get => _pausedByUserTakeover; set => SetField(ref _pausedByUserTakeover, value); }

    private bool _isListeningPausedForLock;
    public bool IsListeningPausedForLock { get => _isListeningPausedForLock; set => SetField(ref _isListeningPausedForLock, value); }

    private bool _isReplyError;
    public bool IsReplyError { get => _isReplyError; private set => SetField(ref _isReplyError, value); }

    private string? _replyActionLabel;
    public string? ReplyActionLabel { get => _replyActionLabel; set => SetField(ref _replyActionLabel, value); }

    private Action? _replyAction;
    public Action? ReplyAction { get => _replyAction; set => SetField(ref _replyAction, value); }

    private string? _lastHeardCommand;
    public string? LastHeardCommand
    {
        get => _lastHeardCommand;
        set
        {
            LastHeardCommandAt = DateTimeOffset.UtcNow;
            SetField(ref _lastHeardCommand, value);
        }
    }
    public DateTimeOffset? LastHeardCommandAt { get; private set; }

    private string? _lastErrorMessage;
    public string? LastErrorMessage { get => _lastErrorMessage; private set => SetField(ref _lastErrorMessage, value); }

    private DateTimeOffset? _lastErrorAt;
    public DateTimeOffset? LastErrorAt { get => _lastErrorAt; private set => SetField(ref _lastErrorAt, value); }

    private string? _replyText;
    public string? ReplyText { get => _replyText; set { if (_replyText != value) ReplyTip = null; SetField(ref _replyText, value); } }

    private bool _isReplyOnlySpoken;
    /// <summary>The reply is heard and not shown as well, see <see cref="SpokenReplyPolicy"/>.</summary>
    public bool IsReplyOnlySpoken { get => _isReplyOnlySpoken; private set => SetField(ref _isReplyOnlySpoken, value); }

    /// <summary>The words of the reply card, if it is shown.</summary>
    public string? ReplyCardText => IsReplyOnlySpoken ? null : ReplyText;

    private bool IsEnoughToHear(string reply, bool hasButton = false, bool isError = false, bool looksAtSound = true) =>
        HasVoice
        && !SpokenReplyPolicy.NeedsText(reply, hasButton, isError, looksAtSound && IsComputerSilent?.Invoke() == true);

    private string? _lastReplyText;
    /// <summary>What Benson said last, so that it can be shown again.</summary>
    public string? LastReplyText { get => _lastReplyText; private set => SetField(ref _lastReplyText, value); }

    /// <summary>How many replies were shown so far, also the same one again.</summary>
    public int RepliesShown { get; private set; }
    /// <summary>Called with every reply, and whether it is about something that went wrong.</summary>
    public Action<string, bool>? Replied { get; set; }

    public void ClearLastReply() => LastReplyText = null;

    /// <summary>Shows the last reply again, or says it again when spoken replies are on.</summary>
    public void RecallLastReply(bool aloud = false)
    {
        if (LastReplyText is { Length: > 0 } last) ShowReply(last, speak: aloud);
    }

    private PointD? _replyAnchorPoint;
    public PointD? ReplyAnchorPoint { get => _replyAnchorPoint; set => SetField(ref _replyAnchorPoint, value); }

    private RectD? _replyAvoidRect;
    public RectD? ReplyAvoidRect { get => _replyAvoidRect; set => SetField(ref _replyAvoidRect, value); }

    private bool _replyUseLightSurface;
    public bool ReplyUseLightSurface { get => _replyUseLightSurface; set => SetField(ref _replyUseLightSurface, value); }

    private bool _isReplyStreaming;
    public bool IsReplyStreaming { get => _isReplyStreaming; set => SetField(ref _isReplyStreaming, value); }

    private IReadOnlyList<HUDDrawing> _drawings = [];
    public IReadOnlyList<HUDDrawing> Drawings
    {
        get => _drawings;
        set
        {
            _drawings = value;
            OnPropertyChanged();
            DrawingsChanged?.Invoke();
        }
    }
    /// <summary>The request that the drawings were made for.</summary>
    public object? DrawingsMadeBy { get; private set; }
    /// <summary>What is drawn now belongs to this picture.</summary>
    private Guid _drawingsSheet = Guid.NewGuid();
    /// <summary>The user has hold of them: they don't go away in the middle of it.</summary>
    public bool IsDraggingDrawings { get; set; }

    private PendingConfirmation? _pendingConfirmation;
    public PendingConfirmation? PendingConfirmation
    {
        get => _pendingConfirmation;
        set
        {
            lock (_answerLock)
            {
                if (value is not null && value != _pendingConfirmation)
                {
                    AnsweredQuestion = null;
                    QuestionAnswer = QuestionAnswer.None;
                    CardTalk = CardTalkState.None;
                }
                if (value != _pendingConfirmation) Draft.Words = null;
                if (!SetField(ref _pendingConfirmation, value) || value is null) return;
            }
            Announce?.Invoke(ScreenReaderWords.For(value), true);
        }
    }

    /// <summary>The message on its card while the user changes it there.</summary>
    public MessageDraft Draft { get; } = new();

    private CardTalkState _cardTalk = CardTalkState.None;
    /// <summary>What the user asked about the open card, and the answers. They stand below it.</summary>
    public CardTalkState CardTalk { get => _cardTalk; set => SetField(ref _cardTalk, value); }

    /// <summary>How long the tick or the cross on a button is there, and how long its card then takes to go.</summary>
    public const double TickSeconds = 0.30, LeastTickSeconds = 0.12, LeaveSeconds = 0.15;
    private readonly object _answerLock = new();

    private PendingConfirmation? _answeredQuestion;
    /// <summary>The question that was just answered, while its card shows the tick or the cross. The task goes on meanwhile.</summary>
    public PendingConfirmation? AnsweredQuestion { get => _answeredQuestion; private set => SetField(ref _answeredQuestion, value); }

    private QuestionAnswer _questionAnswer;
    public QuestionAnswer QuestionAnswer { get => _questionAnswer; private set => SetField(ref _questionAnswer, value); }

    /// <summary>The question whose card is on the screen, answered or not.</summary>
    public PendingConfirmation? QuestionOnScreen => PendingConfirmation ?? AnsweredQuestion;

    /// <summary>The live words sound like a yes, or no longer do. The button shows it at once, before it is certain.</summary>
    public void SoundsLikeYes(bool does)
    {
        lock (_answerLock)
        {
            if (PendingConfirmation is null || QuestionAnswer is not (QuestionAnswer.None or QuestionAnswer.Heard)) return;
            QuestionAnswer = does ? QuestionAnswer.Heard : QuestionAnswer.None;
        }
    }

    /// <summary>A clear yes was said: the button turns green at once, a moment before the yes counts. It goes back when more follows.</summary>
    public void YesIsComing(bool does)
    {
        lock (_answerLock)
        {
            if (PendingConfirmation is null || QuestionAnswer.IsGiven() || (QuestionAnswer == QuestionAnswer.Coming) == does) return;
            QuestionAnswer = does ? QuestionAnswer.Coming : QuestionAnswer.None;
            _greenSince = System.Diagnostics.Stopwatch.GetTimestamp();
        }
    }
    private long _greenSince;

    /// <summary>The bar is on screen although there is nothing to do.</summary>
    public bool BarRests => IsMuted || IsWakeListeningEnabled && (IsSessionAwake || AlwaysShowCommandBar);

    /// <summary>An answer said out loud is heard: the microphone is on.</summary>
    public bool HearsAnswers => IsWakeListeningEnabled && !IsMuted && !IsListeningPausedForLock;

    /// <summary>What the user answered. Call these before the question goes, so that its card never blinks.</summary>
    public void ShowYes() => Show(QuestionAnswer.Yes, QuestionAnswer.YesLeaving);
    public void ShowNo() => Show(QuestionAnswer.No, QuestionAnswer.NoLeaving);
    /// <summary>The card of this question comes back for the tick, unless another question is open.</summary>
    public void ShowYesTo(PendingConfirmation question)
    {
        if (PendingConfirmation is null) Show(QuestionAnswer.Yes, QuestionAnswer.YesLeaving, question);
    }

    private void Show(QuestionAnswer answer, QuestionAnswer leaving, PendingConfirmation? about = null)
    {
        if ((about ?? PendingConfirmation) is not { } question) return;
        double rest;
        lock (_answerLock)
        {
            // The tick is there already when the yes was seen coming.
            double shown = QuestionAnswer == QuestionAnswer.Coming ? System.Diagnostics.Stopwatch.GetElapsedTime(_greenSince).TotalSeconds : 0;
            rest = Math.Max(LeastTickSeconds, TickSeconds - shown);
            QuestionAnswer = answer;
            AnsweredQuestion = question;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(rest)).ConfigureAwait(false);
            if (!Goes(leaving)) return;
            await Task.Delay(TimeSpan.FromSeconds(LeaveSeconds)).ConfigureAwait(false);
            Goes(QuestionAnswer.None);
        });

        bool Goes(QuestionAnswer next)
        {
            lock (_answerLock)
            {
                // Another question has taken its place.
                if (PendingConfirmation is not null || !ReferenceEquals(AnsweredQuestion, question)) return false;
                if (next == QuestionAnswer.None) AnsweredQuestion = null;
                QuestionAnswer = next;
                return true;
            }
        }
    }

    private string _liveStatusText = string.Empty;
    public string LiveStatusText
    {
        get => _liveStatusText;
        set
        {
            if (_liveStatusText == value) return;
            // "Opening" gets the known app or site the command named, once. Every other verb is shown bare.
            LiveStatusTarget = value == "Opening" ? Interlocked.Exchange(ref _nextStatusTarget, string.Empty) : string.Empty;
            SetField(ref _liveStatusText, value);
        }
    }

    private CancellationTokenSource? _notedCts;
    private bool _isNoted;
    /// <summary>For a second after something was said to Benson while it works: "Noted", in a bar with a green rim.</summary>
    public bool IsNoted { get => _isNoted; private set => SetField(ref _isNoted, value); }

    private bool _isHoldingForVoice;
    /// <summary>Benson begins no new step because the user is speaking (see <see cref="VoiceHoldPolicy"/>).</summary>
    public bool IsHoldingForVoice { get => _isHoldingForVoice; set => SetField(ref _isHoldingForVoice, value); }
    /// <summary>Whether the user is saying something that an answer on its way does not know of.</summary>
    public Func<bool>? IsHearingNewerWords { get; set; }

    /// <summary>Benson took in what was said while it works. <paramref name="text"/> is one of the bar's own labels.</summary>
    public void FlashNoted(double seconds = 1, string text = "Noted")
    {
        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _notedCts, cts)?.Cancel();
        IsNoted = true;
        LiveStatusText = text;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(seconds), cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            IsNoted = false;
            if (LiveStatusText == text) LiveStatusText = string.Empty;
        });
    }

    /// <summary>Known app or site named by the current command, waiting for the first "Opening" step.</summary>
    private string _nextStatusTarget = string.Empty;

    private string _liveStatusTarget = string.Empty;
    /// <summary>
    /// "YouTube" in the bar's "Opening YouTube". Only ever an app or a site from Benson's own table, or the name of a saved
    /// skill, never words that were said or are on the screen.
    /// </summary>
    public string LiveStatusTarget { get => _liveStatusTarget; private set => SetField(ref _liveStatusTarget, value); }

    /// <summary>"Loaded morning setup": the bar says which skill starts, by the name that the user gave it.</summary>
    public void ShowLoaded(string name)
    {
        LiveStatusText = "Loaded";
        LiveStatusTarget = name;
    }

    /// <summary>Looks for a known app or site in a command, for the bar's "Opening YouTube".</summary>
    public void NoteStatusTarget(string command) =>
        _nextStatusTarget = StatusPillPolicy.KnownTargetInCommand(command) ?? string.Empty;

    private byte[]? _backgroundPipThumbnail;
    public byte[]? BackgroundPipThumbnail { get => _backgroundPipThumbnail; set => SetField(ref _backgroundPipThumbnail, value); }

    private string? _backgroundPipTabId;
    public string? BackgroundPipTabId { get => _backgroundPipTabId; set => SetField(ref _backgroundPipTabId, value); }

    private string _backgroundPipTabTitle = string.Empty;
    public string BackgroundPipTabTitle { get => _backgroundPipTabTitle; set => SetField(ref _backgroundPipTabTitle, value); }

    private bool _canUndoLastTask;
    public bool CanUndoLastTask { get => _canUndoLastTask; set => SetField(ref _canUndoLastTask, value); }

    private string _lastTaskUndoSummary = string.Empty;
    public string LastTaskUndoSummary { get => _lastTaskUndoSummary; set => SetField(ref _lastTaskUndoSummary, value); }

    private QuestionAnswer _undoAnswer;
    /// <summary>What the undo chip shows of a click on it.</summary>
    public QuestionAnswer UndoAnswer { get => _undoAnswer; private set => SetField(ref _undoAnswer, value); }

    private string? _availableUpdateTag;
    public string? AvailableUpdateTag { get => _availableUpdateTag; set => SetField(ref _availableUpdateTag, value); }

    private bool _canUpdateItself;
    /// <summary>This copy sits where it may replace itself, and was built with an update key.</summary>
    public bool CanUpdateItself { get => _canUpdateItself; set => SetField(ref _canUpdateItself, value); }

    /// <summary>"Update now" can work, as far as anybody knows before it was tried.</summary>
    public bool CanUpdateNow => CanUpdateItself && UpdateStatus.State != UpdateState.Manual;

    private UpdateCard? _updateCard;
    /// <summary>The card about an update, under the bar (<see cref="UpdateNews"/>).</summary>
    public UpdateCard? UpdateCard { get => _updateCard; set => SetField(ref _updateCard, value); }

    /// <summary>
    /// The question about automatic updates still has to be asked, and makes sense here. Asking counts from the moment
    /// it is shown: closing it is a no, and it does not come back.
    /// </summary>
    public bool ShouldAskAboutUpdates => CanUpdateItself && !UpdateQuestionAsked && !UpdatesAutomatically;

    private UpdateStatus _updateStatus;
    /// <summary>Where an automatic update stands (see <see cref="AutoUpdater"/>).</summary>
    public UpdateStatus UpdateStatus { get => _updateStatus; set => SetField(ref _updateStatus, value); }

    private string? _activeWatcherSummary;
    /// <summary>What Benson keeps an eye on, or why it can't see it right now. Null while there is nothing.</summary>
    public string? ActiveWatcherSummary { get => _activeWatcherSummary; set => SetField(ref _activeWatcherSummary, value); }

    /// <summary>What the bar says in place of "Ask Benson", and stays on the screen for.</summary>
    public string? BarLine => BarNote ?? ActiveWatcherSummary ?? UpdateCard?.Title;

    private bool _isScreenRecording;
    public bool IsScreenRecording { get => _isScreenRecording; set => SetField(ref _isScreenRecording, value); }

    private int? _screenRecordingCountdown;
    public int? ScreenRecordingCountdown { get => _screenRecordingCountdown; set => SetField(ref _screenRecordingCountdown, value); }

    private PermissionStatus _permissions = new();
    public PermissionStatus Permissions { get => _permissions; set => SetField(ref _permissions, value); }

    private int _lastLatencyMs;
    public int LastLatencyMs { get => _lastLatencyMs; set => SetField(ref _lastLatencyMs, value); }

    private int _sessionTurnCount;
    public int SessionTurnCount { get => _sessionTurnCount; set => SetField(ref _sessionTurnCount, value); }

    private TokenUsageStats _usageStats = new();
    public TokenUsageStats UsageStats
    {
        get { lock (_usageLock) return _usageStats; }
        set
        {
            bool changed;
            lock (_usageLock)
            {
                changed = !EqualityComparer<TokenUsageStats>.Default.Equals(_usageStats, value);
                if (changed) _usageStats = value;
            }
            if (changed) OnPropertyChanged();
        }
    }

    private TokenUsageStats _monthlyUsageStats;
    public TokenUsageStats MonthlyUsageStats
    {
        get { lock (_usageLock) return _monthlyUsageStats; }
        set
        {
            bool changed;
            lock (_usageLock)
            {
                changed = !EqualityComparer<TokenUsageStats>.Default.Equals(_monthlyUsageStats, value);
                if (changed) _monthlyUsageStats = value;
            }
            if (changed) OnPropertyChanged();
        }
    }

    private int _lastRedactionCount;
    public int LastRedactionCount { get => _lastRedactionCount; set => SetField(ref _lastRedactionCount, value); }

    private int _jevCallsCount;
    public int JevCallsCount { get => _jevCallsCount; set => SetField(ref _jevCallsCount, value); }

    private bool _isParakeetInstalled;
    public bool IsParakeetInstalled { get => _isParakeetInstalled; set => SetField(ref _isParakeetInstalled, value); }

    private bool _isParakeetDownloading;
    public bool IsParakeetDownloading { get => _isParakeetDownloading; set => SetField(ref _isParakeetDownloading, value); }

    private bool _isParakeetLoadedInRam;
    public bool IsParakeetLoadedInRam { get => _isParakeetLoadedInRam; set => SetField(ref _isParakeetLoadedInRam, value); }

    private string _parakeetStatusNote = string.Empty;
    public string ParakeetStatusNote { get => _parakeetStatusNote; set => SetField(ref _parakeetStatusNote, value); }

    private bool _isEarlybirdAvailable;
    public bool IsEarlybirdAvailable
    {
        get => _isEarlybirdAvailable;
        set
        {
            if (!SetField(ref _isEarlybirdAvailable, value)) return;
            OnPropertyChanged(nameof(SttMode));
            OnPropertyChanged(nameof(UsesSystemSpeechForCommands));
            OnPropertyChanged(nameof(NeedsParakeet));
        }
    }

    private bool _isEarlybirdLoadedInRam;
    public bool IsEarlybirdLoadedInRam { get => _isEarlybirdLoadedInRam; set => SetField(ref _isEarlybirdLoadedInRam, value); }

    private bool _isSileroVadInstalled;
    public bool IsSileroVadInstalled { get => _isSileroVadInstalled; set => SetField(ref _isSileroVadInstalled, value); }

    private bool _isSileroVadLoaded;
    public bool IsSileroVadLoaded { get => _isSileroVadLoaded; set => SetField(ref _isSileroVadLoaded, value); }

    private bool _isSileroVadDownloading;
    public bool IsSileroVadDownloading { get => _isSileroVadDownloading; set => SetField(ref _isSileroVadDownloading, value); }

    // Secret presence flags
    private bool _hasOpenAIKey; public bool HasOpenAIKey { get => _hasOpenAIKey; private set => SetField(ref _hasOpenAIKey, value); }
    private bool _hasAnthropicKey; public bool HasAnthropicKey { get => _hasAnthropicKey; private set => SetField(ref _hasAnthropicKey, value); }
    private bool _hasOpenRouterKey;
    public bool HasOpenRouterKey
    {
        get => _hasOpenRouterKey;
        set
        {
            if (SetField(ref _hasOpenRouterKey, value))
            {
                OnPropertyChanged(nameof(HasAnyPrimaryKey));
                OnPropertyChanged(nameof(HasUsablePrimaryProvider));
            }
        }
    }
    private bool _hasDeepSeekKey;
    public bool HasDeepSeekKey
    {
        get => _hasDeepSeekKey;
        set
        {
            if (SetField(ref _hasDeepSeekKey, value))
            {
                OnPropertyChanged(nameof(HasAnyPrimaryKey));
                OnPropertyChanged(nameof(HasUsablePrimaryProvider));
            }
        }
    }
    private bool _hasGeminiKey;
    public bool HasGeminiKey
    {
        get => _hasGeminiKey;
        set
        {
            if (SetField(ref _hasGeminiKey, value))
            {
                OnPropertyChanged(nameof(HasAnyPrimaryKey));
                OnPropertyChanged(nameof(HasUsablePrimaryProvider));
            }
        }
    }
    private bool _hasPro;
    /// <summary>Signed in to Benson Pro.</summary>
    public bool HasPro { get => _hasPro; private set { if (SetField(ref _hasPro, value)) OnPropertyChanged(nameof(HasUsablePrimaryProvider)); } }
    /// <summary>Benson works on the plan now.</summary>
    public bool UsesPro => ProviderChoice == LLMProviderChoice.Pro && HasPro;
    /// <summary>The server may move to a better model, and Benson has to know which one it talks to.</summary>
    public string ProModelId
    {
        get => _settings.ProModelId is { Length: > 0 } told ? told : OpenRouterCatalog.DefaultModel;
        set
        {
            if (value == ProModelId) return;
            _settings.ProModelId = value;
            Persist();
            OnPropertyChanged();
        }
    }
    private bool _hasCustomKey; public bool HasCustomKey { get => _hasCustomKey; private set => SetField(ref _hasCustomKey, value); }
    private bool _hasJevKey; public bool HasJevKey { get => _hasJevKey; private set => SetField(ref _hasJevKey, value); }

    public bool HasAnyPrimaryKey => HasAnthropicKey || HasOpenAIKey || HasOpenRouterKey || HasDeepSeekKey || HasGeminiKey || HasCustomKey;

    public bool HasKeylessLocalCustomEndpoint =>
        !string.IsNullOrWhiteSpace(CustomModelId) &&
        CustomOpenAIClient.ResolvedEndpointUrl(CustomBaseUrl) is { } uri &&
        CustomOpenAIClient.IsLocalEndpoint(uri);

    public bool HasUsablePrimaryProvider => ProviderChoice switch
    {
        LLMProviderChoice.OpenRouter => HasOpenRouterKey,
        LLMProviderChoice.ChatGPT => HasChatGPTSignIn,
        LLMProviderChoice.DeepSeek => HasDeepSeekKey,
        LLMProviderChoice.Gemini => HasGeminiKey,
        LLMProviderChoice.Pro => HasPro,
        _ => HasAnthropicKey || HasOpenAIKey || HasCustomKey || HasKeylessLocalCustomEndpoint
    };

    /// <summary>
    /// Returns true when voice-pack downloads are still missing: Silero speech detection (always on) and, unless
    /// commands go to the system speech engine, the Parakeet voice pack.
    /// </summary>
    public static bool NeedsVoicePack(bool needsParakeet, bool isParakeetInstalled, bool isSileroVadInstalled) =>
        !isSileroVadInstalled || (needsParakeet && !isParakeetInstalled);

    /// <summary>
    /// Returns the onboarding step to open automatically on launch (0 = welcome, 2 = voice pack), or null.
    /// Never reopens onboarding once <paramref name="hasCompletedOnboarding"/> is true.
    /// </summary>
    public static int? AutoPresentOnboardingStep(bool hasCompletedOnboarding, bool needsProvider, bool needsVoicePack)
    {
        if (hasCompletedOnboarding) return null;
        if (needsProvider) return 0;
        if (needsVoicePack) return 3;
        return null;
    }

    /// <summary>The key of Jev, the helper model, if one is saved.</summary>
    public string? JevKey() => HasJevKey && _secrets.Load(SecretAccount.Jev) is { Length: > 0 } key ? key : null;

    /// <summary>
    /// Who judges whether a sentence with Benson's name in it was said to Benson: Jev with a key of its own, or else on
    /// OpenRouter. An OpenRouter key is used only while Benson's model runs on OpenRouter too, so the words go nowhere
    /// they were not going already.
    /// </summary>
    public JevAccess? NameCheckAccess()
    {
        if (JevKey() is { } jevKey) return JevAccess.TypeSafe(jevKey);
        if (UsesPro) return _secrets.Load(SecretAccount.Pro) is { Length: > 0 } pro ? JevAccess.OpenRouter(pro) : null;
        if (ProviderChoice == LLMProviderChoice.OpenRouter && HasOpenRouterKey &&
            _secrets.Load(SecretAccount.OpenRouter) is { Length: > 0 } openRouterKey)
            return JevAccess.OpenRouter(openRouterKey);
        return null;
    }

    public void RefreshSecretStatus()
    {
        HasOpenAIKey = _secrets.Exists(SecretAccount.OpenAI);
        HasAnthropicKey = _secrets.Exists(SecretAccount.Anthropic);
        HasOpenRouterKey = _secrets.Exists(SecretAccount.OpenRouter);
        HasChatGPTSignIn = _secrets.Exists(SecretAccount.ChatGPT);
        HasDeepSeekKey = _secrets.Exists(SecretAccount.DeepSeek);
        HasGeminiKey = _secrets.Exists(SecretAccount.Gemini);
        HasPro = _secrets.Exists(SecretAccount.Pro);
        HasCustomKey = _secrets.Exists(SecretAccount.Custom);
        HasJevKey = _secrets.Exists(SecretAccount.Jev);
        OnPropertyChanged(nameof(HasAnyPrimaryKey));
        OnPropertyChanged(nameof(HasUsablePrimaryProvider));
    }

    // Persisted preferences
    private void Persist()
    {
        lock (_usageLock)
        {
            SettingsStore.Save(_settings, _settingsPath);
        }
    }

    public LLMProviderChoice ProviderChoice
    {
        get => _settings.ProviderChoice;
        set
        {
            if (_settings.ProviderChoice != value)
            {
                if (_settings.ProviderChoice == LLMProviderChoice.OpenRouter) LeftRecommendedModel(OpenRouterModelId);
                _settings.ProviderChoice = value;
                if (value.Listed() == LLMProviderChoice.OpenAI) _settings.OpenAIUsesPlan = value == LLMProviderChoice.ChatGPT;
                Persist();
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasUsablePrimaryProvider));
            }
        }
    }
    /// <summary>Fast, Balanced or Thorough. Any other level is folded into the nearest of the three, so a spoken
    /// "max effort" lands on Thorough.</summary>
    public ReasoningEffortLevel ReasoningEffort
    {
        get => _settings.ReasoningEffort;
        set
        {
            var v = value.Folded();
            if (_settings.ReasoningEffort == v) return;
            bool wasFast = _settings.ReasoningEffort.ToSimpleEffort() == SimpleEffortLevel.Fast;
            _settings.ReasoningEffort = v;
            Persist();
            if (wasFast) Tips.WasUsed(Tip.Balanced);
            OnPropertyChanged();
        }
    }
    public string WakeWord { get => _settings.WakeWord; set { var v = string.IsNullOrWhiteSpace(value) ? "benson" : value.Trim(); if (_settings.WakeWord != v) { _settings.WakeWord = v; Persist(); OnPropertyChanged(); } } }
    public bool UpdateQuestionAsked { get => _settings.UpdateQuestionAsked; set { if (_settings.UpdateQuestionAsked != value) { _settings.UpdateQuestionAsked = value; Persist(); OnPropertyChanged(); } } }
    public string LastRunVersion { get => _settings.LastRunVersion; set { if (_settings.LastRunVersion != value) { _settings.LastRunVersion = value; Persist(); } } }
    public UpdateCardMemory UpdateCards { get => _settings.UpdateCards ?? new(); set { if (_settings.UpdateCards != value) { _settings.UpdateCards = value; Persist(); } } }
    public bool UpdatesAutomatically { get => _settings.UpdatesAutomatically; set { if (_settings.UpdatesAutomatically != value) { _settings.UpdatesAutomatically = value; Persist(); OnPropertyChanged(); } } }
    /// <summary>"Keep listening for", in minutes since Benson was last used: one of <c>OpenMicWindow.Choices</c>.</summary>
    public int OpenMicMinutes { get => OpenMicWindow.ChoiceClosestTo(_settings.OpenMicMinutes); set { if (_settings.OpenMicMinutes != value) { _settings.OpenMicMinutes = value; Persist(); OnPropertyChanged(); } } }
    /// <summary>How Benson words its replies, and what it calls the person. Nothing unless chosen.</summary>
    public Persona Persona { get => Personas.Parse(_settings.Persona); set { if (Persona != value) { _settings.Persona = value.ToString(); Persist(); OnPropertyChanged(); } } }
    public string CallMe { get => _settings.CallMe ?? ""; set { var v = Personas.CleanName(value); if (CallMe != v) { _settings.CallMe = v; Persist(); OnPropertyChanged(); } } }
    /// <summary>Names Benson should hear right: see <c>OwnWords</c>.</summary>
    public IReadOnlyList<OwnWord> OwnWords { get => _settings.OwnWords ?? []; set { _settings.OwnWords = [.. value]; Persist(); OnPropertyChanged(); } }
    public bool UsesMemory { get => _settings.UsesMemory; set { if (_settings.UsesMemory != value) { _settings.UsesMemory = value; Persist(); OnPropertyChanged(); } } }
    public bool LearnsFacts { get => _settings.LearnsFacts; set { if (_settings.LearnsFacts != value) { _settings.LearnsFacts = value; Persist(); OnPropertyChanged(); } } }
    public bool EnableChimes { get => _settings.EnableChimes; set { if (_settings.EnableChimes != value) { _settings.EnableChimes = value; Persist(); OnPropertyChanged(); } } }
    /// <summary>"Voice on": the voice used last, else one of Benson's own, else the system's.</summary>
    public DarianVoiceChoice VoiceToTurnOn(Func<DarianVoiceChoice, bool> isInstalled) =>
        _settings.LastReplyVoice != DarianVoiceChoice.Off ? _settings.LastReplyVoice
        : isInstalled(DarianVoiceChoice.Heart) ? DarianVoiceChoice.Heart : DarianVoiceChoice.Pico;

    public DarianVoiceChoice VoiceReplyChoice
    {
        get => _settings.VoiceReplyChoice;
        set
        {
            if (_settings.VoiceReplyChoice == value) return;
            _settings.VoiceReplyChoice = value;
            if (value != DarianVoiceChoice.Off) _settings.LastReplyVoice = value;
            Persist();
            OnPropertyChanged();
            if (value == DarianVoiceChoice.Off) VoiceReplyDisabled?.Invoke();
        }
    }
    public ReplyVoiceSpeed ReplyVoiceSpeed { get => _settings.ReplyVoiceSpeed; set { if (_settings.ReplyVoiceSpeed != value) { _settings.ReplyVoiceSpeed = value; Persist(); OnPropertyChanged(); } } }
    /// <summary>The Hidden apps and sites list: app names and site hosts, comma separated. Privacy Shield is always
    /// on, so the list always applies; its sites are also hidden in the browser (see <see cref="SensitiveSiteGuard"/>).</summary>
    public string ExcludedPrivacyApps
    {
        get => _settings.ExcludedPrivacyApps;
        set
        {
            var v = value ?? string.Empty;
            if (_settings.ExcludedPrivacyApps == v) return;
            _settings.ExcludedPrivacyApps = v;
            Persist();
            SensitiveSiteGuard.Shared.UpdateUserEntries(ExcludedEntries());
            OnPropertyChanged();
        }
    }
    /// <summary>Confirm before risky actions. Sending a message follows it (see <see cref="ConfirmSends"/>).</summary>
    public bool RequireVoiceConfirmation
    {
        get => _settings.RequireVoiceConfirmation;
        set
        {
            if (_settings.RequireVoiceConfirmation == value) return;
            _settings.RequireVoiceConfirmation = value;
            Persist();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ConfirmSends));
        }
    }
    /// <summary>Where messages go without a question at the moment. Only the user's own clicks change it.</summary>
    public IReadOnlyList<SendPermission> SendPermissions => [.. _settings.SendPermissions.Where(p => p.Holds(DateTimeOffset.Now))];
    public bool MaySendUnasked(SendPlace place) => SendPermissions.Any(p => p.Id == place.Id);
    public void SendUnasked(SendPlace place, bool onlyToday) => KeepSendPermissions(
        [.. SendPermissions.Where(p => p.Id != place.Id), new SendPermission(place.Id, place.Name, onlyToday ? SendPermission.EndOfDay(DateTimeOffset.Now) : null)]);
    public void AskBeforeSendingTo(string id) => KeepSendPermissions([.. SendPermissions.Where(p => p.Id != id)]);
    private void KeepSendPermissions(List<SendPermission> now)
    {
        _settings.SendPermissions = now;
        Persist();
        OnPropertyChanged(nameof(SendPermissions));
    }
    public bool HasCompletedOnboarding { get => _settings.HasCompletedOnboarding; set { if (_settings.HasCompletedOnboarding != value) { _settings.HasCompletedOnboarding = value; Persist(); OnPropertyChanged(); } } }
    public bool VoicePackPendingFromSetup { get => _settings.VoicePackPendingFromSetup; set { if (_settings.VoicePackPendingFromSetup != value) { _settings.VoicePackPendingFromSetup = value; Persist(); OnPropertyChanged(); } } }
    public PushToTalkTrigger PushToTalkTrigger { get => _settings.PushToTalkTrigger; set { if (_settings.PushToTalkTrigger != value) { _settings.PushToTalkTrigger = value; Persist(); OnPropertyChanged(); } } }
    public bool TakesNotesInCalls { get => _settings.TakesNotesInCalls; set { if (_settings.TakesNotesInCalls != value) { _settings.TakesNotesInCalls = value; Persist(); OnPropertyChanged(); } } }
    public bool PhoneRemoteOn { get => _settings.PhoneRemoteOn; set { if (_settings.PhoneRemoteOn != value) { _settings.PhoneRemoteOn = value; Persist(); OnPropertyChanged(); } } }
    public PhoneWay PhoneWay { get => _settings.PhoneWay; set { if (_settings.PhoneWay != value) { _settings.PhoneWay = value; Persist(); OnPropertyChanged(); } } }
    public int PhonePort { get => _settings.PhonePort; set { if (_settings.PhonePort != value) { _settings.PhonePort = value; Persist(); } } }
    public PushToTalkMode PushToTalkMode { get => _settings.PushToTalkMode; set { if (_settings.PushToTalkMode != value) { _settings.PushToTalkMode = value; Persist(); OnPropertyChanged(); } } }
    public bool StealthOnScreenShare { get => _settings.StealthOnScreenShare; set { if (_settings.StealthOnScreenShare != value) { _settings.StealthOnScreenShare = value; Persist(); OnPropertyChanged(); } } }
    /// <summary>Keeps the conversation over a restart (<see cref="Brain.ConversationMemory"/>). Off deletes what was kept.</summary>
    /// <summary>Whether tasks can be saved as skills and run by their name.</summary>
    public bool UsesSkills { get => _settings.UsesSkills; set { if (_settings.UsesSkills != value) { _settings.UsesSkills = value; Persist(); OnPropertyChanged(); } } }
    public bool SuggestsSkills { get => _settings.SuggestsSkills; set { if (_settings.SuggestsSkills != value) { _settings.SuggestsSkills = value; Persist(); OnPropertyChanged(); } } }
    public bool RemembersConversation { get => _settings.RemembersConversation; set { if (_settings.RemembersConversation != value) { _settings.RemembersConversation = value; Persist(); OnPropertyChanged(); } } }
    /// <summary>The shortcuts. Null: the user wants no key for it.</summary>
    public KeyCombo? TalkKeys
    {
        get => KeyCombo.Saved(_settings.CommandBarHotkey, ShortcutUse.Talk);
        set
        {
            if (TalkKeys == value) return;
            _settings.CommandBarHotkey = value?.Text ?? KeyCombo.None;
            Persist();
            OnPropertyChanged();
        }
    }
    public KeyCombo? StopKeys
    {
        get => KeyCombo.Saved(_settings.AbortHotkey, ShortcutUse.Stop);
        set
        {
            if (StopKeys == value) return;
            _settings.AbortHotkey = value?.Text ?? KeyCombo.None;
            Persist();
            OnPropertyChanged();
        }
    }
    public KeyCombo? OnOffKeys
    {
        get => KeyCombo.Saved(_settings.OnOffHotkey, ShortcutUse.OnOff);
        set
        {
            if (OnOffKeys == value) return;
            _settings.OnOffHotkey = value?.Text ?? KeyCombo.None;
            Persist();
            OnPropertyChanged();
        }
    }
    public KeyCombo? MuteKeys
    {
        get => KeyCombo.Saved(_settings.MuteHotkey, ShortcutUse.Mute);
        set
        {
            if (MuteKeys == value) return;
            _settings.MuteHotkey = value?.Text ?? KeyCombo.None;
            Persist();
            OnPropertyChanged();
        }
    }
    /// <summary>
    /// Notes of one call. This key came later: until the user chooses, its usual one may be their own choice for something
    /// else, and stays that.
    /// </summary>
    public KeyCombo? NotesKeys
    {
        get
        {
            var keys = KeyCombo.Saved(_settings.NotesHotkey, ShortcutUse.Notes);
            return _settings.NotesHotkey is null && (keys == TalkKeys || keys == StopKeys || keys == OnOffKeys || keys == MuteKeys) ? null : keys;
        }
        set
        {
            if (NotesKeys == value) return;
            _settings.NotesHotkey = value?.Text ?? KeyCombo.None;
            Persist();
            OnPropertyChanged();
        }
    }
    public KeyCombo? KeysFor(ShortcutUse use) => use switch
    {
        ShortcutUse.OnOff => OnOffKeys,
        ShortcutUse.Mute => MuteKeys,
        ShortcutUse.Notes => NotesKeys,
        ShortcutUse.VoiceId => VoiceIdKeys,
        ShortcutUse.Talk => TalkKeys,
        ShortcutUse.Stop => StopKeys,
        _ => PushToTalkTrigger == PushToTalkTrigger.F13Key ? KeyCombo.Of(KeyModifiers.None, "F13") : null
    };
    public void SetKeys(ShortcutUse use, KeyCombo? keys)
    {
        if (use == ShortcutUse.OnOff) OnOffKeys = keys;
        else if (use == ShortcutUse.Mute) MuteKeys = keys;
        else if (use == ShortcutUse.Notes) NotesKeys = keys;
        else if (use == ShortcutUse.VoiceId) VoiceIdKeys = keys;
        else if (use == ShortcutUse.Talk) TalkKeys = keys;
        else if (use == ShortcutUse.Stop) StopKeys = keys;
    }
    /// <summary>Every shortcut that has a key.</summary>
    public IReadOnlyDictionary<ShortcutUse, KeyCombo> Shortcuts =>
        Enum.GetValues<ShortcutUse>().Where(use => KeysFor(use) is not null && (use != ShortcutUse.VoiceId || VoiceId.IsReady)).ToDictionary(use => use, use => KeysFor(use)!);
    public string OpenAIFastModel { get => _settings.OpenAIFastModel; set { if (_settings.OpenAIFastModel != value) { _settings.OpenAIFastModel = value; Persist(); OnPropertyChanged(); } } }
    public string OpenAIVisionModel { get => _settings.OpenAIVisionModel; set { if (_settings.OpenAIVisionModel != value) { _settings.OpenAIVisionModel = value; Persist(); OnPropertyChanged(); } } }
    public string AnthropicFastModel { get => _settings.AnthropicFastModel; set { if (_settings.AnthropicFastModel != value) { _settings.AnthropicFastModel = value; Persist(); OnPropertyChanged(); } } }
    public string CustomBaseUrl
    {
        get => _settings.CustomBaseUrl;
        set
        {
            if (_settings.CustomBaseUrl != value)
            {
                _settings.CustomBaseUrl = value;
                Persist();
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasKeylessLocalCustomEndpoint));
                OnPropertyChanged(nameof(HasUsablePrimaryProvider));
            }
        }
    }
    public string CustomModelId
    {
        get => _settings.CustomModelId;
        set
        {
            if (_settings.CustomModelId != value)
            {
                _settings.CustomModelId = value;
                Persist();
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasKeylessLocalCustomEndpoint));
                OnPropertyChanged(nameof(HasUsablePrimaryProvider));
            }
        }
    }

    public string OpenRouterModelId
    {
        get => string.IsNullOrWhiteSpace(_settings.OpenRouterModelId) ? OpenRouterCatalog.DefaultModel : _settings.OpenRouterModelId;
        set
        {
            var v = string.IsNullOrWhiteSpace(value) ? OpenRouterCatalog.DefaultModel : value.Trim();
            if (_settings.OpenRouterModelId == v) return;
            if (ProviderChoice == LLMProviderChoice.OpenRouter) LeftRecommendedModel(_settings.OpenRouterModelId);
            _settings.OpenRouterModelId = v;
            Persist();
            OnPropertyChanged();
        }
    }
    /// <summary>They worked with this model and went to another one by themselves. When it was the one Benson does best with,
    /// nobody needs to ask them about it any more.</summary>
    private void LeftRecommendedModel(string modelId)
    {
        if (HasOpenRouterKey && OpenRouterCatalog.IsRecommended(modelId)) _settings.UpdateCards = UpdateCards with { ModelIsDecided = true };
    }
    public string DeepSeekModelId
    {
        get => string.IsNullOrWhiteSpace(_settings.DeepSeekModelId) ? DeepSeekCatalog.DefaultModel : _settings.DeepSeekModelId;
        set
        {
            var v = string.IsNullOrWhiteSpace(value) ? DeepSeekCatalog.DefaultModel : value.Trim();
            if (_settings.DeepSeekModelId != v) { _settings.DeepSeekModelId = v; Persist(); OnPropertyChanged(); }
        }
    }
    public string GeminiModelId
    {
        get => string.IsNullOrWhiteSpace(_settings.GeminiModelId) ? GeminiCatalog.DefaultModel : _settings.GeminiModelId;
        set
        {
            var v = string.IsNullOrWhiteSpace(value) ? GeminiCatalog.DefaultModel : value.Trim();
            if (_settings.GeminiModelId != v) { _settings.GeminiModelId = v; Persist(); OnPropertyChanged(); }
        }
    }
    public string? SelectedAudioInputDeviceId
    {
        get => _settings.SelectedAudioInputDeviceId;
        set
        {
            var v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (_settings.SelectedAudioInputDeviceId != v) { _settings.SelectedAudioInputDeviceId = v; Persist(); OnPropertyChanged(); }
        }
    }
    /// <summary>
    /// "Terminal and script commands": PowerShell or bash commands and scripts the model runs (risky ones still
    /// ask). Benson's own instant app and tab shortcuts never depend on it.
    /// </summary>
    public bool AllowShellCommands { get => _settings.AllowShellCommands; set { if (_settings.AllowShellCommands != value) { _settings.AllowShellCommands = value; Persist(); OnPropertyChanged(); } } }
    public bool ListeningEnabled
    {
        get => _settings.ListeningEnabled;
        set
        {
            if (_settings.ListeningEnabled != value || _isWakeListeningEnabled != value)
            {
                _settings.ListeningEnabled = value;
                _isWakeListeningEnabled = value;
                IsMuted = false;
                Persist();
                IsMuted = false;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsWakeListeningEnabled));
            }
        }
    }
    public string StatusPillPlacement
    {
        get => string.IsNullOrWhiteSpace(_settings.StatusPillPlacement) ? "topCenter" : _settings.StatusPillPlacement;
        set
        {
            var v = string.IsNullOrWhiteSpace(value) ? "topCenter" : value.Trim();
            if (_settings.StatusPillPlacement != v) { _settings.StatusPillPlacement = v; Persist(); OnPropertyChanged(); }
        }
    }

    public IReadOnlyDictionary<string, string> TopBarSpots => _settings.TopBarSpots;

    public TopBarSpot TopBarSpotOn(string display) =>
        TopBarSpot.Read(TopBarSpots.TryGetValue(display, out var written) ? written : StatusPillPlacement);

    public void MoveTopBar(string display, TopBarSpot spot)
    {
        if (TopBarSpotOn(display) == spot) return;
        _settings.TopBarSpots = new Dictionary<string, string>(_settings.TopBarSpots) { [display] = spot.Written };
        Persist();
        OnPropertyChanged(nameof(TopBarSpots));
    }

    public bool IsTopBarAtTopCenter =>
        TopBarSpot.Read(StatusPillPlacement) == TopBarSpot.TopCenter && TopBarSpots.Values.All(spot => TopBarSpot.Read(spot) == TopBarSpot.TopCenter);

    /// <summary>Back to the middle of the top, on every display.</summary>
    public void ResetTopBarPosition()
    {
        _settings.TopBarSpots = new();
        _settings.StatusPillPlacement = StatusPillPolicy.ToWireValue(Benson.Core.State.StatusPillPlacement.TopCenter);
        Persist();
        OnPropertyChanged(nameof(TopBarSpots));
    }

    private TopBarPlace? _topBarPlace;
    /// <summary>Where the bar rests now, for what opens next to it.</summary>
    public TopBarPlace? TopBarPlace { get => _topBarPlace; internal set => SetField(ref _topBarPlace, value); }

    public bool AlwaysShowCommandBar { get => _settings.AlwaysShowCommandBar; set { if (_settings.AlwaysShowCommandBar != value) { _settings.AlwaysShowCommandBar = value; Persist(); OnPropertyChanged(); } } }
    /// <summary>The mascot in Benson's mark. Off shows the pointer.</summary>
    public bool ShowsMascot { get => _settings.ShowsMascot; set { if (_settings.ShowsMascot != value) { _settings.ShowsMascot = value; Persist(); OnPropertyChanged(); } } }
    public string ImageModel { get => _settings.ImageModel; set { if (_settings.ImageModel != value) { _settings.ImageModel = value; Persist(); OnPropertyChanged(); } } }
    public string ImageQuality { get => _settings.ImageQuality; set { if (_settings.ImageQuality != value) { _settings.ImageQuality = value; Persist(); OnPropertyChanged(); } } }
    public int ImagesKeptMinutes { get => _settings.ImagesKeptMinutes; set { if (_settings.ImagesKeptMinutes != value) { _settings.ImagesKeptMinutes = value; Persist(); OnPropertyChanged(); } } }
    public BensonMark.Figure MarkFigure => ShowsMascot ? BensonMark.Figure.Mascot : BensonMark.Figure.Pointer;

    // MARK: - Automatic behaviour
    // These used to be settings and now just work. Each is fixed or follows another setting; none is saved, so a
    // value an older version saved can never switch one back.

    /// <summary>Always on. The Hidden apps and sites list is the control people need.</summary>
    public bool EnablePrivacyShield => true;
    /// <summary>Always on: Silero speech detection (downloaded with the voice pack; basic detection covers the gap).</summary>
    public bool UseSileroVad => true;
    /// <summary>Always on: the built-in mic is used instead of a Bluetooth headset's, which keeps its audio clear.</summary>
    public bool PreferBuiltInMicOverBluetooth => true;
    /// <summary>Always on: listening pauses while the computer is locked or asleep.</summary>
    public bool PauseListeningWhenLocked => true;
    /// <summary>Always on: while media plays through the speakers, follow-ups need the wake word.</summary>
    public bool RequireWakeWordDuringMedia => true;
    /// <summary>Follow-ups that sound like talk with someone else are dropped on this computer. Not while the user shows a task: "I always take the newest" is about it.</summary>
    public bool UseLocalAddresseeFilter => Showing is null or { IsPaused: true };
    /// <summary>Off: Benson keeps none of the computer's sound.</summary>
    public bool EnableSystemAudioEar => false;
    /// <summary>The System Audio Ear keeps the last 90 seconds.</summary>
    public int SystemAudioBufferSeconds => 90;
    /// <summary>Off: it clicks like a person does, with the pointer. "In the background" is something else (<c>Errands</c>). Tests turn it on.</summary>
    public bool BackgroundModeEnabled { get; internal set; }
    /// <summary>Off: pages are read from the screen, never through the browser's debugging port. Tests turn it on.</summary>
    public bool EnableBrowserCdp { get; internal set; }
    /// <summary>The browser's debugging port. Linux reads it from the browser.</summary>
    public int CdpPort => CdpPortProvider?.Invoke() ?? 9222;
    public Func<int>? CdpPortProvider { get; set; }
    /// <summary>The last 2 screenshots stay in the conversation.</summary>
    public int ScreenshotHistoryTurns => 2;
    /// <summary>Sending a message asks first exactly when risky actions do; content from the web or messages always asks.</summary>
    public bool ConfirmSends => RequireVoiceConfirmation;
    /// <summary>Always on: links to sites nobody asked for, opened after reading web content, ask first.</summary>
    public bool GuardUnrequestedLinks => true;

    // MARK: - Speech (picks itself)

    private IReadOnlyList<string> _preferredSpeechLanguages;
    private IReadOnlySet<string> _systemSpeechLanguages = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The person's preferred languages, most preferred first (read from the system at launch).</summary>
    public IReadOnlyList<string> PreferredSpeechLanguages
    {
        get => _preferredSpeechLanguages;
        set
        {
            IReadOnlyList<string> v = value is { Count: > 0 } ? [.. value] : ["en-US"];
            if (_preferredSpeechLanguages.SequenceEqual(v)) return;
            _preferredSpeechLanguages = v;
            OnSpeechPlanChanged();
        }
    }

    /// <summary>Two-letter codes of the languages the system speech engine can transcribe (Windows Speech). Empty on Linux.</summary>
    public IReadOnlySet<string> SystemSpeechLanguages
    {
        get => _systemSpeechLanguages;
        set
        {
            var v = new HashSet<string>(value ?? new HashSet<string>(), StringComparer.Ordinal);
            if (_systemSpeechLanguages.SetEquals(v)) return;
            _systemSpeechLanguages = v;
            OnSpeechPlanChanged();
        }
    }

    public SpeechLanguagePlan SpeechPlan => new(_preferredSpeechLanguages, _systemSpeechLanguages) { Picked = _spokenLanguageInUse };

    /// <summary>
    /// Earlybird hears the wake phrase and the voice pack transcribes commands; the system speech engine takes over
    /// only when the Earlybird weights are missing. Not a setting.
    /// </summary>
    public STTProviderMode SttMode => _isEarlybirdAvailable ? STTProviderMode.Earlybird : STTProviderMode.WindowsLocal;

    /// <summary>
    /// Commands in a language the voice pack does not cover go to the system speech engine in that language, while
    /// Earlybird still hears the wake phrase.
    /// </summary>
    public bool UsesSystemSpeechForCommands => SttMode == STTProviderMode.Earlybird && SpeechPlan.UsesSystemEngineForCommands;

    /// <summary>True when the Parakeet voice pack is part of the voice setup.</summary>
    public bool NeedsParakeet => SttMode.RequiresParakeet() && !UsesSystemSpeechForCommands;

    private ParakeetModelChoice _parakeetModelChoice;
    /// <summary>The voice pack Benson uses, picked from the preferred languages (see <see cref="SpeechLanguagePlan"/>). Not a setting.</summary>
    public ParakeetModelChoice ParakeetModelChoice { get => _parakeetModelChoice; private set => SetField(ref _parakeetModelChoice, value); }

    private ParakeetModelChoice ResolveParakeetModelChoice() =>
        SpeechPlan.ParakeetChoice(
            BensonPaths.IsParakeetModelInstalled(ParakeetModelChoice.EnglishV2),
            BensonPaths.IsParakeetModelInstalled(ParakeetModelChoice.MultilingualV3));

    /// <summary>Picks the voice pack again, after the languages changed.</summary>
    public void RefreshParakeetModelChoice() => ParakeetModelChoice = ResolveParakeetModelChoice();

    private void OnSpeechPlanChanged()
    {
        OnPropertyChanged(nameof(PreferredSpeechLanguages));
        OnPropertyChanged(nameof(SystemSpeechLanguages));
        OnPropertyChanged(nameof(UsesSystemSpeechForCommands));
        OnPropertyChanged(nameof(NeedsParakeet));
        RefreshParakeetModelChoice();
    }

    // MARK: - Hidden apps and sites

    /// <summary>The Hidden apps and sites list, entry by entry, without repeats.</summary>
    public IReadOnlyList<string> ExcludedEntries()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (var entry in SensitiveSites.SplitEntries(ExcludedPrivacyApps))
        {
            if (seen.Add(entry)) list.Add(entry);
        }
        return list;
    }

    /// <summary>
    /// Adds an app or a site to the hidden list. A web address is stored as its host
    /// ("https://online.mybank.com/x" becomes "online.mybank.com"). Returns the stored entry, or null when the entry
    /// was empty or already there.
    /// </summary>
    public string? AddExcludedEntry(string? raw)
    {
        var entry = SensitiveSites.StoredEntry(raw);
        if (entry.Length == 0) return null;
        var list = ExcludedEntries().ToList();
        if (list.Any(x => x.Equals(entry, StringComparison.OrdinalIgnoreCase))) return null;
        list.Add(entry);
        ExcludedPrivacyApps = string.Join(", ", list);
        return entry;
    }

    /// <summary>Removes an entry from the hidden list.</summary>
    public void RemoveExcludedEntry(string? entry)
    {
        var target = (entry ?? string.Empty).Trim();
        var list = ExcludedEntries().Where(x => !x.Equals(target, StringComparison.OrdinalIgnoreCase)).ToList();
        ExcludedPrivacyApps = string.Join(", ", list);
    }

    public HashSet<string> ExcludedAppNameSet() => PrivacyAppPolicy.ParseExcludedAppNames(ExcludedPrivacyApps);

    public double DailySpendLimitUsd
    {
        get => _settings.DailySpendLimitUsd;
        set
        {
            double v = Benson.Core.Brain.SpendingGuard.SanitizedDailyLimit(value);
            if (_settings.DailySpendLimitUsd != v) { _settings.DailySpendLimitUsd = v; Persist(); OnPropertyChanged(); }
        }
    }

    /// <summary>The daily limit plus what the person allowed on top of it today.</summary>
    public double SpendLimitTodayUsd =>
        DailySpendLimitUsd + Benson.Core.Brain.SpendingGuard.ExtraOn(RollingUsageLedger.DayKey(DateTimeOffset.Now), _settings.ExtraSpendDay, _settings.ExtraSpendUsd);

    /// <summary>The person said yes at the limit: as much again, for today only. Kept over a restart.</summary>
    public void AllowMoreSpendingToday()
    {
        string today = RollingUsageLedger.DayKey(DateTimeOffset.Now);
        double amount = Benson.Core.Brain.SpendingGuard.AmountToAllow(DailySpendLimitUsd, TodaySpendUsd, SpendLimitTodayUsd);
        _settings.ExtraSpendUsd = Benson.Core.Brain.SpendingGuard.ExtraOn(today, _settings.ExtraSpendDay, _settings.ExtraSpendUsd) + amount;
        _settings.ExtraSpendDay = today;
        Persist();
        AppendLog($"Spending limit for today raised to {Benson.Core.Brain.SpendingGuard.FormatUsd(SpendLimitTodayUsd)}");
    }

    /// <summary>Estimated paid-model spend so far today (local models count as $0).</summary>
    public double TodaySpendUsd
    {
        get
        {
            lock (_usageLock)
                return RollingUsageLedger.SpendOnDay(RollingUsageLedger.DayKey(DateTimeOffset.Now), _settings.MonthlyUsageBuckets);
        }
    }

    /// <summary>What all the days that are kept cost.</summary>
    public double CostOf90Days
    {
        get { lock (_usageLock) return RollingUsageLedger.Aggregate(_settings.MonthlyUsageBuckets, maxDays: RollingUsageLedger.DaysKept).TotalEstimatedUsd; }
    }

    /// <summary>What each provider cost in the last 30 days, the most first. Empty when nothing is known.</summary>
    public IReadOnlyList<(string Name, double Usd)> CostByProvider
    {
        get { lock (_usageLock) return RollingUsageLedger.ByProvider(_settings.MonthlyUsageBuckets); }
    }

    /// <param name="provider">Who is paid for it.</param>
    public void RecordUsage(int inputTokens, int cachedReadTokens, int outputTokens, double estimatedUsd, string provider)
    {
        // The plan has paid for it already, whatever it may have cost.
        if (provider == BensonPro.Name) estimatedUsd = 0;
        lock (_usageLock)
        {
            _usageStats = new TokenUsageStats(
                _usageStats.TotalInputTokens + inputTokens,
                _usageStats.TotalCachedReadTokens + cachedReadTokens,
                _usageStats.TotalOutputTokens + outputTokens,
                _usageStats.TotalEstimatedUsd + estimatedUsd);
            _settings.MonthlyUsageBuckets = RollingUsageLedger.Record(
                _settings.MonthlyUsageBuckets, inputTokens, cachedReadTokens, outputTokens, estimatedUsd, provider);
            _monthlyUsageStats = RollingUsageLedger.Aggregate(_settings.MonthlyUsageBuckets);
            Persist();
        }
        OnPropertyChanged(nameof(UsageStats));
        OnPropertyChanged(nameof(MonthlyUsageStats));
    }

    public void UpdateStreamingReply(string text, PointD? anchor = null, RectD? avoidRect = null)
    {
        var clean = PrivacyRedactor.RedactText(text).TrimStart();
        if (clean.Length == 0) return;
        // An answer to older words does not come up while the user is saying newer ones.
        if ((ReplyText is null || !IsReplyStreaming) && IsHearingNewerWords?.Invoke() == true) return;

        if (ReplyText is null && RegionLuminanceSampler is not null)
        {
            var sampleRect = anchor is { } a
                ? new RectD(a.X - 160, a.Y - 40, 320, 80)
                : new RectD(600, 110, 320, 80);
            var luma = RegionLuminanceSampler(sampleRect);
            if (luma.HasValue) ReplyUseLightSurface = luma.Value < 0.44;
        }
        bool isNew = ReplyText is null || !IsReplyStreaming;
        // Once shown, a reply stays shown while the rest of it comes in.
        if (isNew || IsReplyOnlySpoken)
            IsReplyOnlySpoken = IsEnoughToHear(clean, looksAtSound: isNew);
        if (isNew || avoidRect is not null)
            ReplyAvoidRect = avoidRect;
        _replyHideCts?.Cancel();
        ReplyActionLabel = null;
        ReplyAction = null;
        IsReplyStreaming = true;
        ReplyAnchorPoint = anchor;
        Drop.Answered();
        ReplyText = clean;
        if (SpeaksAloud) ReplySpeakRequested?.Invoke(clean, false);
    }

    public void RefreshReplySurfaceLuminance(RectD globalRect)
    {
        if (RegionLuminanceSampler is null || globalRect.IsEmpty) return;
        var luma = RegionLuminanceSampler(globalRect);
        if (luma.HasValue) ReplyUseLightSurface = luma.Value < 0.44;
    }

    public void DismissErrorPill()
    {
        _errorPillHideCts?.Cancel();
        ErrorPillLabel = null;
        if (Phase == JarvisPhase.Error)
            Phase = JarvisPhase.Sleeping;
    }

    public void ShowErrorPill(string label, double autoHideAfter = 8.0)
    {
        var clean = PrivacyRedactor.RedactText(label).Trim();
        ErrorPillLabel = clean.Length == 0 ? "Error" : clean;
        Phase = JarvisPhase.Error;
        ScheduleErrorPillAutoHide(ErrorPillLabel, Math.Max(0.05, autoHideAfter));
    }

    private void ScheduleErrorPillAutoHide(string expectedLabel, double delaySeconds)
    {
        _errorPillHideCts?.Cancel();
        var cts = new CancellationTokenSource();
        _errorPillHideCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested && ErrorPillLabel == expectedLabel)
                {
                    ErrorPillLabel = null;
                    if (Phase == JarvisPhase.Error)
                        Phase = JarvisPhase.Sleeping;
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    /// <param name="autoHideAfter">The least a reply gets. The words themselves say how long they take to read (<see cref="ReadingTime"/>).</param>
    public void ShowReply(
        string text,
        double autoHideAfter = 0,
        bool speak = true,
        PointD? anchor = null,
        RectD? avoidRect = null,
        bool isError = false,
        string? actionLabel = null,
        Action? action = null)
    {
        var clean = PrivacyRedactor.RedactText(text).Trim();
        if (clean.Length == 0) return;
        bool isHeard = speak;
        speak = speak && LiveTells?.Invoke(clean, isError) != true;
        RepliesShown++;
        Replied?.Invoke(clean, isError);

        bool invitesAnswer = ShortAnswerWindow.ReplyInvitesAnswer(clean);
        // Keep every reply card as one unified text block (what was heard stays in the log and tooltip).
        string display = clean;

        if (isError)
        {
            _errorPillHideCts?.Cancel();
            LastErrorMessage = clean;
            LastErrorAt = DateTimeOffset.UtcNow;
        }
        else
        {
            _errorPillHideCts?.Cancel();
            ErrorPillLabel = null;
        }

        bool wasStreaming = IsReplyStreaming;
        bool continues = wasStreaming || ReplyText is { Length: > 0 } before
            && (clean.StartsWith(before, StringComparison.Ordinal) || before.StartsWith(clean, StringComparison.Ordinal));
        if (!wasStreaming && RegionLuminanceSampler is not null)
        {
            var sampleRect = anchor is { } a
                ? new RectD(a.X - 160, a.Y - 40, 320, 80)
                : new RectD(600, 110, 320, 80);
            var luma = RegionLuminanceSampler(sampleRect);
            if (luma.HasValue) ReplyUseLightSurface = luma.Value < 0.44;
        }
        IsReplyStreaming = false;
        IsReplyError = isError;
        // A button needs both its word and something to do.
        bool hasAction = !string.IsNullOrWhiteSpace(actionLabel) && action is not null;
        ReplyActionLabel = hasAction ? actionLabel!.Trim() : null;
        ReplyAction = hasAction ? action : null;
        ReplyAnchorPoint = anchor;
        ReplyAvoidRect = avoidRect;
        IsReplyOnlySpoken = isHeard && (IsReplyOnlySpoken || !continues) && IsEnoughToHear(clean, hasAction, isError);
        Drop.Answered();
        ReplyText = display;
        LastReplyText = display;

        if (invitesAnswer)
            ShortAnswerWindow.Open(Math.Max(autoHideAfter, 15.0));
        else
            ShortAnswerWindow.Close();

        if (speak && SpokenVoice != DarianVoiceChoice.Off)
        {
            ReplySpeakRequested?.Invoke(clean, true);
        }
        else
        {
            ReplyGoesSilent?.Invoke();
            Announce?.Invoke(ReplyMarkup.Plain(clean), isError);
        }

        double reading = ReadingTime.Seconds(clean);
        double readTime = Math.Max(Math.Max(autoHideAfter, reading), !isError ? 0 : hasAction ? 9.0 : 6.5);
        _replyReadUntil = DateTimeOffset.UtcNow.AddSeconds(reading);

        if (Drawings.Any(d => !d.Persist))
            ExtendEphemeralDrawings(readTime + 1.0);

        if (_isReplyHoverPaused)
        {
            _replyHideCts?.Cancel();
            return;
        }
        ScheduleReplyAutoHide(display, readTime, isError);
    }

    public void InvokeReplyAction()
    {
        var act = ReplyAction;
        HideReply();
        try { act?.Invoke(); } catch { }
    }

    public void SetReplyHoverPaused(bool paused)
    {
        if (_isReplyHoverPaused == paused) return;
        _isReplyHoverPaused = paused;
        if (paused)
        {
            _replyHideCts?.Cancel();
        }
        else if (!IsReplyStreaming && ReplyText is { Length: > 0 } current)
        {
            double left = (_replyReadUntil - DateTimeOffset.UtcNow)?.TotalSeconds ?? 0;
            ScheduleReplyAutoHide(current, Math.Max(3.5, left), IsReplyError);
        }
    }

    private void ScheduleReplyAutoHide(string expectedText, double delaySeconds, bool isError = false)
    {
        _replyHideCts?.Cancel();
        var cts = new CancellationTokenSource();
        _replyHideCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cts.Token).ConfigureAwait(false);
                // Not before Benson has finished saying it.
                while (IsSpeaking?.Invoke() == true) await Task.Delay(300, cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested && !IsReplyStreaming && !_isReplyHoverPaused && ReplyText == expectedText)
                {
                    ReplyText = null;
                    ReplyAnchorPoint = null;
                    ReplyAvoidRect = null;
                    ReplyActionLabel = null;
                    ReplyAction = null;
                    IsReplyError = false;
                    ShortAnswerWindow.Close();
                    if (isError)
                    {
                        ErrorPillLabel = null;
                        if (Phase == JarvisPhase.Error)
                            Phase = JarvisPhase.Sleeping;
                    }
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    /// <summary>What is final is said to the end. A reply that was still being written was not one after all.</summary>
    public void HideReply() => HideReply(isSaidToTheEnd: !IsReplyStreaming);

    private void HideReply(bool isSaidToTheEnd)
    {
        _replyHideCts?.Cancel();
        bool wasError = IsReplyError;
        _replyReadUntil = null;
        _isReplyHoverPaused = false;
        IsReplyStreaming = false;
        IsReplyError = false;
        ReplyText = null;
        ReplyAnchorPoint = null;
        ReplyAvoidRect = null;
        ReplyActionLabel = null;
        ReplyAction = null;
        ShortAnswerWindow.Close();
        if (wasError)
            DismissErrorPill();
        if (!isSaidToTheEnd) VoiceReplyDisabled?.Invoke();
    }

    /// <summary>The user is done with it, so it is not said to the end either.</summary>
    public void DismissReply() => HideReply(isSaidToTheEnd: false);

    /// <summary>
    /// The user says something new. A reply that there was no time to read yet stays until there was, or until the next
    /// reply takes its place.
    /// </summary>
    public void DismissReplyOnceRead()
    {
        double left = (_replyReadUntil - DateTimeOffset.UtcNow)?.TotalSeconds ?? 0;
        if (ReplyText is not { Length: > 0 } reply || IsReplyStreaming || left <= 0.5)
        {
            DismissReply();
            return;
        }
        ShortAnswerWindow.Close();
        VoiceReplyDisabled?.Invoke();
        if (!_isReplyHoverPaused) ScheduleReplyAutoHide(reply, left, IsReplyError);
    }

    private int SafeGetFrontmostPid()
    {
        try { return GetFrontmostPid?.Invoke() ?? 0; }
        catch { return 0; }
    }

    /// <summary>New drawings for a request. What was on screen stays when they add to it, see <see cref="DrawingsOnScreen.Kept"/>.</summary>
    public void Draw(IReadOnlyList<HUDDrawing> items, object? request, int? ownerPid = null)
    {
        if (items.Count == 0) return;
        bool isSameTask = request is not null && Equals(request, DrawingsMadeBy);
        var kept = DrawingsOnScreen.Kept(Drawings, items, isSameTask);
        _drawingsSheet = DrawingsOnScreen.SheetFor(items, kept, isSameTask) ?? Guid.NewGuid();
        if (kept.Count == 0) ClearDrawings();
        else Drawings = kept;
        DrawingsMadeBy = request;
        AddDrawings(items, ownerPid: ownerPid);
    }

    /// <summary>These and no others.</summary>
    public void SetDrawings(
        IReadOnlyList<HUDDrawing> items,
        double ephemeralFadeSeconds = DefaultDrawingFadeSeconds,
        int? ownerPid = null,
        bool trackOwner = true)
    {
        _drawingsHideCts?.Cancel();
        _drawingsFadeAt = DateTimeOffset.MinValue;
        DrawingsMadeBy = null;
        ShowDrawings(items, items, ephemeralFadeSeconds, ownerPid, trackOwner);
    }

    public void AddDrawings(
        IReadOnlyList<HUDDrawing> items,
        double ephemeralFadeSeconds = DefaultDrawingFadeSeconds,
        int? ownerPid = null,
        bool trackOwner = true)
    {
        if (items.Count > 0) ShowDrawings([.. Drawings, .. items.Select(item => item with { Sheet = item.Sheet ?? _drawingsSheet })], items, ephemeralFadeSeconds, ownerPid, trackOwner);
    }

    private void ShowDrawings(IReadOnlyList<HUDDrawing> all, IReadOnlyList<HUDDrawing> added, double ephemeralFadeSeconds, int? ownerPid, bool trackOwner)
    {
        if (all.Count == 0 || !trackOwner)
        {
            _drawingsOwnerPid = 0;
        }
        else
        {
            int own = Environment.ProcessId;
            int resolved = ownerPid ?? SafeGetFrontmostPid();
            if (resolved > 0 && resolved != own)
                _drawingsOwnerPid = resolved;
        }
        Drawings = all;
        if (added.Any(d => !d.Persist))
            ScheduleEphemeralDrawingsFade(Math.Max(ephemeralFadeSeconds, DrawingsOnScreen.SecondsToLook(all)));
    }

    /// <summary>The user or Benson has just done something with them, so somebody looks at them: the time starts again.</summary>
    public void KeepDrawings() => ExtendEphemeralDrawings(DrawingsOnScreen.SecondsToLook(Drawings));

    /// <summary>The user has clicked these away.</summary>
    public void RemoveDrawings(IReadOnlySet<Guid> ids)
    {
        List<HUDDrawing> left = [.. Drawings.Where(item => !ids.Contains(item.Id))];
        if (left.Count == 0) ClearDrawings();
        else Drawings = left;
    }

    public void MoveDrawings(double dx, double dy)
    {
        Drawings = [.. Drawings.Select(d => d.MovedBy(dx, dy))];
        KeepDrawings();
    }

    /// <summary>The app that the marks are for. Zero when that is not known.</summary>
    public int DrawingsOwnerPid => _drawingsOwnerPid;

    /// <summary>What they mark was scrolled, or its window moved.</summary>
    public void MoveMarks(IReadOnlyDictionary<Guid, Ink.MarkMove> moves) =>
        Drawings = [.. Drawings.Select(item => moves.TryGetValue(item.Id, out var by) ? item.DraggedBy(by.Dx, by.Dy) with { IsAway = by.IsAway } : item)];

    /// <summary>The user has dragged some of them.</summary>
    /// <param name="display">Another one than they were on. They are laid out anew for it.</param>
    public void DragDrawings(IReadOnlySet<Guid> ids, double dx, double dy, RectD? display = null)
    {
        if (display is { } there)
        {
            var items = Drawings.Where(item => ids.Contains(item.Id)).ToList();
            var center = DrawingsOnScreen.BoundsOf(items).Center;
            (dx, dy) = DrawingsOnScreen.Shift(items, new PointD(center.X + dx, center.Y + dy), [there]);
        }
        Drawings = [.. Drawings.Select(item => !ids.Contains(item.Id) ? item
            : display is null ? item.DraggedBy(dx, dy) : item.MovedBy(dx, dy) with { IsDrawn = true })];
        KeepDrawings();
    }

    public void ExtendEphemeralDrawings(double fadeSeconds)
    {
        var desired = DateTimeOffset.UtcNow.AddSeconds(Math.Max(0.5, fadeSeconds));
        if (desired <= _drawingsFadeAt) return;
        ScheduleEphemeralDrawingsFade(Math.Max(0.5, fadeSeconds));
    }

    /// <summary>How long the drawings that go by themselves still have.</summary>
    public double? SecondsUntilDrawingsFade => _drawingsFadeAt == DateTimeOffset.MinValue ? null : (_drawingsFadeAt - DateTimeOffset.UtcNow).TotalSeconds;

    /// <summary>Only ever later than it was: a short reply beside a mark does not take it away sooner.</summary>
    private void ScheduleEphemeralDrawingsFade(double fadeSeconds)
    {
        if (DrawingsOnScreen.Passing(Drawings).Count == 0) return;
        _drawingsHideCts?.Cancel();
        var end = DateTimeOffset.UtcNow.AddSeconds(Math.Max(0.5, fadeSeconds));
        if (end > _drawingsFadeAt) _drawingsFadeAt = end;
        var cts = new CancellationTokenSource();
        _drawingsHideCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    double left = (_drawingsFadeAt - DateTimeOffset.UtcNow).TotalSeconds;
                    // Something is being done, maybe to the drawing: it doesn't go in the middle of that.
                    bool isBusy = IsDraggingDrawings || Phase is JarvisPhase.Thinking or JarvisPhase.Acting or JarvisPhase.Confirming;
                    if (left <= 0 && !isBusy) break;
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(left, isBusy ? 2 : 0.05)), cts.Token).ConfigureAwait(false);
                }
                if (!cts.IsCancellationRequested) ClearEphemeralDrawings();
            }
            catch (OperationCanceledException) { }
        });
    }

    public void ClearEphemeralDrawings()
    {
        _drawingsHideCts?.Cancel();
        _drawingsFadeAt = DateTimeOffset.MinValue;
        var passing = DrawingsOnScreen.Passing(Drawings);
        var remaining = Drawings.Except(passing).ToList();
        if (remaining.Count == 0)
        {
            _drawingsOwnerPid = 0;
            DrawingsMadeBy = null;
        }
        if (remaining.Count != Drawings.Count)
            Drawings = remaining;
    }

    public void ClearDrawings()
    {
        _drawingsHideCts?.Cancel();
        _drawingsFadeAt = DateTimeOffset.MinValue;
        _drawingsOwnerPid = 0;
        DrawingsMadeBy = null;
        if (Drawings.Count > 0)
            Drawings = [];
    }

    /// <summary>
    /// A mark or two points at something in an app, and is gone when the user leaves that. A picture stays over every app.
    /// Benson itself doesn't count.
    /// </summary>
    public void HandleForegroundAppChanged(int activePid, int? terminatedPid = null, int? ownPid = null)
    {
        int owner = _drawingsOwnerPid;
        if (Drawings.Count == 0 || owner <= 0) return;
        if (terminatedPid != owner && (activePid <= 0 || activePid == owner || activePid == (ownPid ?? Environment.ProcessId))) return;
        if (!DrawingsOnScreen.IsPicture(Drawings))
        {
            ClearDrawings();
            return;
        }
        var marks = Drawings.Where(item => item.IsOnTarget).Select(item => item.Id).ToHashSet();
        if (marks.Count > 0) RemoveDrawings(marks);
    }

    /// <summary>The user has asked the system for less movement.</summary>
    public bool KeepsStill { get; set; }

    /// <summary>
    /// Benson's pointer goes to a point, on the screen for everyone to see. It starts from where it is, else from
    /// <paramref name="from"/>, where the user's own pointer is. Nothing waits for it.
    /// </summary>
    public void ShowAgentCursor(PointD pt, double autoHideAfter = 0.75, PointD? from = null)
    {
        CancellationTokenSource cts;
        PointD start;
        lock (_pointerLock)
        {
            // Already on its way there, or there.
            if (_pointerTarget == pt && from is null && CursorOverlay.AgentCursorPoint is not null && _cursorHideCts is { IsCancellationRequested: false } && _pointerTravels) return;
            _cursorHideCts?.Cancel();
            _cursorHideCts = cts = new CancellationTokenSource();
            start = CursorOverlay.AgentCursorPoint ?? from ?? pt;
            _pointerTarget = pt;
            _pointerTravels = true;
        }
        double takes = PointerJourney.DurationMs(start, pt, KeepsStill);
        if (takes <= 0) CursorOverlay.AgentCursorPoint = pt;
        _ = Task.Run(async () =>
        {
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (clock.Elapsed.TotalMilliseconds < takes)
                {
                    CursorOverlay.AgentCursorPoint = PointerJourney.At(start, pt, clock.Elapsed.TotalMilliseconds / takes);
                    await Task.Delay(PointerFrameMs, cts.Token).ConfigureAwait(false);
                }
                lock (_pointerLock)
                {
                    if (cts.IsCancellationRequested) return;
                    _pointerTravels = false;
                    CursorOverlay.AgentCursorPoint = pt;
                }
                // A press that came before the pointer did shows once it is there.
                if (Interlocked.Exchange(ref _pressesToShow, 0) > 0) CursorOverlay.AgentCursorClickTick++;
                await Task.Delay(TimeSpan.FromSeconds(autoHideAfter), cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested) CursorOverlay.AgentCursorPoint = null;
            }
            catch (OperationCanceledException) { }
        });
    }

    private const int PointerFrameMs = 12;
    private readonly object _pointerLock = new();
    private PointD? _pointerTarget;
    private bool _pointerTravels;
    private int _pressesToShow;

    /// <summary>The user's own pointer moves with a click. Benson's is on its way already, so it only follows when it is not.</summary>
    public void FollowPointer(PointD pt)
    {
        lock (_pointerLock) if (_pointerTravels) return;
        ShowAgentCursor(pt, autoHideAfter: 0.70);
    }

    /// <summary>Something was pressed where the pointer is or goes to.</summary>
    public void ShowAgentPress()
    {
        lock (_pointerLock)
        {
            if (_pointerTravels)
            {
                _pressesToShow = 1;
                return;
            }
        }
        CursorOverlay.AgentCursorClickTick++;
    }

    public void HideAgentCursor()
    {
        lock (_pointerLock)
        {
            _cursorHideCts?.Cancel();
            _pointerTravels = false;
            _pressesToShow = 0;
        }
        CursorOverlay.AgentCursorPoint = null;
    }

    /// <summary>How long Undo is offered: at least as long as it takes to read what it would take back.</summary>
    public double UndoChipSeconds { get; private set; } = 4.2;
    private long _undoEndsAt;
    private double _undoSecondsLeft;
    private bool _isUndoHoverPaused;

    /// <summary>The part of that time that is left, from 1 to 0: the line under the chip. It stands still while the mouse is on it.</summary>
    public double UndoChipLeft => !CanUndoLastTask ? 0
        : Math.Clamp((_isUndoHoverPaused ? _undoSecondsLeft : (_undoEndsAt - Environment.TickCount64) / 1000.0) / UndoChipSeconds, 0, 1);

    public void ShowUndoChip(string summary, double durationSeconds = 4.2)
    {
        UndoChipSeconds = Math.Max(Math.Max(0.5, durationSeconds), ReadingTime.Seconds(summary));
        _isUndoHoverPaused = false;
        HideUndoChipAfter(UndoChipSeconds);
        LastTaskUndoSummary = summary;
        UndoAnswer = QuestionAnswer.None;
        CanUndoLastTask = true;
    }

    /// <summary>The chip waits while the mouse is on it.</summary>
    public void SetUndoHoverPaused(bool paused)
    {
        if (_isUndoHoverPaused == paused || !CanUndoLastTask || UndoAnswer != QuestionAnswer.None) return;
        if (paused)
        {
            _undoHideCts?.Cancel();
            _undoSecondsLeft = Math.Max(0.8, UndoChipLeft * UndoChipSeconds);
            _isUndoHoverPaused = true;
        }
        else
        {
            HideUndoChipAfter(Math.Min(UndoChipSeconds, Math.Max(1.2, _undoSecondsLeft)));
            _isUndoHoverPaused = false;
        }
    }

    private void HideUndoChipAfter(double seconds)
    {
        _undoEndsAt = Environment.TickCount64 + (long)(seconds * 1000);
        _undoHideCts?.Cancel();
        var cts = new CancellationTokenSource();
        _undoHideCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested && !_isUndoHoverPaused)
                {
                    CanUndoLastTask = false;
                    LastTaskUndoSummary = string.Empty;
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    /// <summary>
    /// Keeps the chip there while things are taken back, and ticks it off when something was. What there is to say is said at
    /// once: the tick holds nothing up. Null when an undo is under way already.
    /// </summary>
    public async Task<Rewound?> UndoingAsync(Func<Task<Rewound>> takeBack)
    {
        lock (_answerLock)
        {
            if (UndoAnswer != QuestionAnswer.None) return null;
            UndoAnswer = QuestionAnswer.Heard;
        }
        _undoHideCts?.Cancel();
        Rewound result;
        try { result = await takeBack().ConfigureAwait(false); }
        catch
        {
            HideUndoChip();
            throw;
        }
        // A new command has put the chip away.
        if (UndoAnswer != QuestionAnswer.Heard) return result;
        if (!result.TookBack || !CanUndoLastTask)
        {
            HideUndoChip();
            return result;
        }
        UndoAnswer = QuestionAnswer.Yes;
        var cts = new CancellationTokenSource();
        _undoHideCts = cts;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(TickSeconds + LeaveSeconds), cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            HideUndoChip();
        });
        return result;
    }

    public void HideUndoChip()
    {
        _undoHideCts?.Cancel();
        _isUndoHoverPaused = false;
        UndoAnswer = QuestionAnswer.None;
        CanUndoLastTask = false;
        LastTaskUndoSummary = string.Empty;
    }

    public void ClearBackgroundPip()
    {
        BackgroundPipThumbnail = null;
        BackgroundPipTabId = null;
        BackgroundPipTabTitle = string.Empty;
    }

    public IReadOnlyList<string> GetRecentLog()
    {
        lock (_logLock) return [.. _recentLog];
    }

    public void AppendLog(string message)
    {
        var safe = PrivacyRedactor.RedactText(message).Trim();
        if (safe.Length == 0) return;
        var line = $"[{DateTime.Now:HH:mm:ss}] {safe}";
        bool scheduleFlush = false;
        lock (_logLock)
        {
            _recentLog.Add(line);
            if (_recentLog.Count > 80) _recentLog.RemoveRange(0, _recentLog.Count - 80);
            if (!_logFlushPending)
            {
                _logFlushPending = true;
                scheduleFlush = true;
            }
        }
        LogChanged?.Invoke();
        OnPropertyChanged(nameof(GetRecentLog));
        if (scheduleFlush)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(250).ConfigureAwait(false);
                FlushLogNow();
            });
        }
    }

    public void ClearLog()
    {
        lock (_logLock) _recentLog.Clear();
        LogChanged?.Invoke();
        OnPropertyChanged(nameof(GetRecentLog));
        FlushLogNow();
    }

    public void FlushLogNow()
    {
        lock (_flushIoLock)
        {
            string content;
            lock (_logLock)
            {
                _logFlushPending = false;
                content = string.Join(Environment.NewLine, _recentLog) + (_recentLog.Count > 0 ? Environment.NewLine : string.Empty);
            }
            string? tmp = null;
            try
            {
                var dir = Path.GetDirectoryName(_eventsLogPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                tmp = $"{_eventsLogPath}.{Guid.NewGuid():N}.tmp";
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
                if (!OperatingSystem.IsWindows())
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (var writer = new StreamWriter(tmp, Encoding.UTF8, options))
                    writer.Write(content);
                File.Move(tmp, _eventsLogPath, overwrite: true);
            }
            catch
            {
                if (tmp is not null)
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
        }
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
