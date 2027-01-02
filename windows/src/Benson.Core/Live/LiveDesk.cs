using System.ComponentModel;
using System.Diagnostics;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Core.Live;

/// <summary>
/// Live: a talk back and forth without Benson's name, while it does what it is asked for. Off until it is switched on in
/// Settings, and it needs the key for OpenRouter.
///
/// Benson listens, decides and acts exactly as it does without Live. A small model says of everything that was said whether
/// something has to be done for it (<see cref="LiveDecision"/>), and only then is it a command. What is left is talk: with a
/// live model (<see cref="LiveModels.TalksItself"/>) that one answers, which hears the user and sees the screen but can do
/// nothing. Its answer is held back until it is clear that one is wanted. With Voxtral Benson answers itself, and with no voice
/// its answers are only shown.
///
/// The same as the Mac app's LiveDesk.swift. Everything private in here runs on <see cref="_desk"/>, one thing after the
/// other; what others call only hands it over.
/// </summary>
public sealed class LiveDesk
{
    /// <summary>What is said before the connection is there is kept: 5 s.</summary>
    private const int MostWaiting = 60;
    /// <summary>What the other end says about the user is about sound it was sent up to so long ago, in seconds.</summary>
    private const double ComesLate = 1.5;
    /// <summary>"Stop" so soon after Live has spoken only means that it should be quiet, in seconds.</summary>
    private const double Hushes = 3;
    /// <summary>So soon, in seconds, after a "stop" over its voice another one is the same word.</summary>
    private const double SameStop = 1.5;
    /// <summary>A connection that was lost sooner than this, in seconds, is not made anew.</summary>
    internal const double ShortestToGoOn = 30;
    /// <summary>So long, in seconds, the live model's own words for something wait for the ear's, and longer while the ear is at it.</summary>
    private const double WaitsForWords = 1.2, WaitsForEar = 3;
    /// <summary>What the live model has understood so soon after the ear, in seconds, is the same.</summary>
    private const double IsTheSame = 4;
    /// <summary>Shorter than this, in seconds, the user has just watched it happen and needs no telling.</summary>
    private const double NeedsNoTelling = 8;
    /// <summary>An answer waits so long, in seconds, for what was decided about the words before it.</summary>
    private const double HoldsBack = 1.5, HoldsBackLonger = 4;
    /// <summary>What was decided longer ago, in seconds, is not about the answer that comes now.</summary>
    private const double StaysDecided = 20;
    private const int MostTalk = 60;

    private readonly AppState _state;
    private readonly OneAtATime _desk = new();

    private volatile Session? _session;
    private ILiveLine? _line;
    private ILiveVoice? _voice;
    private volatile LiveHearing? _hearing;
    private Action _stopHearing = static () => { };
    private bool _isReady, _endsWhenSilent, _isLooking, _goesOn;
    private List<string> _waiting = [];
    private readonly HashSet<string> _answered = [];
    private LiveEyes _eyes = new();
    private double _lastTalk, _connectedAt;
    private double _lastSpoke = double.NegativeInfinity;
    /// <summary>"Stop" has made it quiet, or stopped what was being done. The next one is meant for Live itself.</summary>
    private bool _hasStopped;
    /// <summary>A "stop" over its voice was counted then. The open microphone may hear the same word once more.</summary>
    private double _stopHeardAt = double.NegativeInfinity;
    private LiveBill _bill = new(LiveModels.Standard);
    private readonly List<string> _said = [];
    /// <summary>All of the talk, as it is told to the model when it goes on over a new connection. Replaced, never changed.</summary>
    private volatile string[] _talk = [];
    private volatile string _saying = string.Empty;

    /// <summary>From the beginning of Live to its end.</summary>
    private sealed class Session(LiveModel model)
    {
        public readonly LiveModel Model = model;
        private readonly CancellationTokenSource _over = new();
        public CancellationToken Over => _over.Token;
        public bool IsOver => _over.IsCancellationRequested;
        public void End() => _over.Cancel();
    }

    // What was said, and what was decided about it

    /// <summary>When Benson's own ear last had something.</summary>
    private double _heardAt = double.NegativeInfinity;
    /// <summary>What only the live model has heard, until it is clear that the ear has missed it.</summary>
    private string _missed = string.Empty;
    private bool _isWaitingForEar;
    /// <summary>What the ear says until then has been taken from the live model already.</summary>
    private double _isTooLateUntil = double.NegativeInfinity;
    /// <summary>They began while the voice was speaking, and the ear has missed the beginning.</summary>
    private bool _isHalfHeard;
    /// <summary>When the ear had the rest of that.</summary>
    private double? _halfAt;
    private Task? _deciding;
    private (bool IsTalk, double At)? _decided;
    private string _asked = string.Empty;

    // What the live model says

    private enum AnswerState { Held, Plays, Dropped }

    private sealed class Answer
    {
        public AnswerState State = AnswerState.Held;
        public readonly List<byte[]> Sounds = [];
        /// <summary>All of it has come.</summary>
        public bool IsWhole;
    }

    private Answer? _answer;
    /// <summary>Somebody has spoken since the live model last answered.</summary>
    private bool _hasSpokenSince;
    /// <summary>It was told to speak about something.</summary>
    private bool _isToldToSpeak;
    /// <summary>The user has begun to speak, and the live model has not answered yet.</summary>
    private bool _isUserTalking;
    /// <summary>
    /// OpenAI's model is in the middle of an answer. What it is to know waits until that is over, and so does asking it to speak
    /// about it.
    /// </summary>
    private bool _isAnswerOpen, _isCutOff, _speaksNext;
    private List<string> _heldNews = [];

    // What is being done

    /// <param name="Count">How many are not over yet.</param>
    /// <param name="WantsWords">The user wants to hear what comes of it.</param>
    private sealed record Doing(int Count = 0, bool WantsWords = false, double Began = 0);

    private volatile Doing _doing = new();
    /// <summary>What Benson last answered while it did something for Live.</summary>
    private string? _reply;
    private bool _hasProblem;

    /// <summary>The last reply has not been told yet, and it is not on the screen.</summary>
    private volatile bool _isUntold;
    private int _started;

    // Given by the orchestrator, and replaced in tests.

    /// <summary>Null: there is no way to connect.</summary>
    internal Func<LiveModel, Action<LiveEvent>, Action<LiveEnd>, ILiveLine?> Connect { get; set; } = static (_, _, _) => null;
    /// <summary>What it is given hears all that the voice plays. Null: there is nothing to speak with.</summary>
    internal Func<IReplyListener, ILiveVoice?> MakeVoice { get; set; } = static _ => null;
    /// <summary>Hands on what the microphone hears, 16 kHz, until what it gives back is called.</summary>
    internal Func<Action<float[], double>, Action> HearMicrophone { get; set; } = static _ => static () => { };
    /// <summary>The screen as it may be shown to others: a JPEG, and the same small and in grey.</summary>
    internal Func<Task<(byte[] Jpeg, byte[] Small)?>> Picture { get; set; } = static () => Task.FromResult<(byte[], byte[])?>(null);
    /// <summary>Whether something has to be done, and whether the user wants to hear something. Null when nobody could say.</summary>
    internal Func<string, string?, string?, Task<LiveDecision?>> Decide { get; set; } = static (_, _, _) => Task.FromResult<LiveDecision?>(null);
    /// <summary>Begins at once, and tells when it is over.</summary>
    internal Func<LiveWish, Task<LiveOutcome>> CarryOut { get; set; } = static _ => Task.FromResult(new LiveOutcome());
    /// <summary>Something the user said while Benson is at it: it takes that in, as it does without Live.</summary>
    internal Action<string> Correct { get; set; } = static _ => { };
    /// <summary>What is being done waits while the user speaks. That was not about it.</summary>
    internal Action GoOnWorking { get; set; } = static () => { };
    /// <summary>"Scroll down", "open Calendar": nobody has to think about what is meant.</summary>
    internal Func<string, bool> StartsAtOnce { get; set; } = static _ => false;
    /// <summary>Something has happened on the screen in this task.</summary>
    internal Func<bool> HasActed { get; set; } = static () => false;
    /// <summary>As "sleep" does without Live: Benson waits for its name.</summary>
    internal Action Sleep { get; set; } = static () => { };
    internal Func<bool> IsHearing { get; set; } = static () => false;
    /// <summary>With Voice ID only the user's own voice is acted on, and only the ear can tell whose it was.</summary>
    internal Func<bool> OnlyKnownVoice { get; set; } = static () => false;
    internal Func<bool> IsBusy { get; set; } = static () => false;
    internal Func<bool> IsInCall { get; set; } = static () => false;
    /// <summary>
    /// The microphone is closed for the ear while Live speaks, as it is for Benson's own voice, and only somebody who speaks over
    /// it is heard. True at the end: they are heard from their first word.
    /// </summary>
    internal Func<bool, bool> Speaks { get; set; } = static _ => false;
    /// <summary>What the voice says around now, so that the ear does not take it for the user.</summary>
    internal Action<string> ListenOver { get; set; } = static _ => { };
    /// <summary>What the voice plays, for the ear that listens over it.</summary>
    internal IReplyListener? AlsoPlaysTo { get; set; }
    /// <summary>What is played comes back in through the microphone. Not with headphones.</summary>
    public Func<bool> HasEcho { internal get; set; } = static () => true;
    internal Action KeepListening { get; set; } = static () => { };
    internal Action<string, string> Remember { get; set; } = static (_, _) => { };
    internal Action Chime { get; set; } = static () => { };
    /// <summary>The voice Benson itself answers with is about to be needed.</summary>
    internal Action<DarianVoiceChoice> WarmUp { get; set; } = static _ => { };
    internal Func<double> Uptime { get; set; } = static () => IReplyListener.Clock;

    public LiveDesk(AppState state) => _state = state;

    public bool IsOn => _session is not null;

    /// <summary>A live model answers what is only talk.</summary>
    public bool HasLiveModel => _session?.Model.TalksItself() == true;

    /// <summary>The live model is speaking. Benson's own voice has its own way (<see cref="ITtsPlayer"/>).</summary>
    public bool IsSpeaking => HasLiveModel && _state.Live?.Phase == LivePhase.Speaking;

    /// <summary>Something that waits in between goes on at the desk. What goes wrong in one is not the end of Live.</summary>
    private async Task Job(Func<Task> work)
    {
        await Task.Yield();
        try { await work(); }
        // What the message says could hold what the user said.
        catch (Exception e) when (e is not OperationCanceledException) { _state.AppendLog($"Live: {e.GetType().Name}"); }
        catch (OperationCanceledException) { }
    }

    /// <summary>For tests: everything handed over so far has been worked through, and what came of that.</summary>
    internal async Task SettleAsync()
    {
        for (int i = 0; i < 12; i++)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _desk.Do(done.SetResult);
            await done.Task.ConfigureAwait(false);
        }
    }

    private static Task Pause(int milliseconds, CancellationToken until) =>
        Task.Delay(milliseconds, until).ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private void Sign(Func<LiveSign, LiveSign> change)
    {
        if (_state.Live is { } sign) _state.Live = change(sign);
    }

    // Beginning and ending

    /// <summary>The button in the menu.</summary>
    public void Toggle() => _desk.Do(() =>
    {
        if (IsOn) End(null);
        else _ = StartAsync();
    });

    public void End() => _desk.Do(() => End(null));

    private Task StartAsync() => Job(async () =>
    {
        bool isInCall = await Task.Run(IsInCall);
        if (!IsOn && Begin(isInCall) is { } problem) Say(problem);
    });

    /// <summary>For tests: null when it has begun, or why it has not.</summary>
    internal async Task<string?> BeginAsync(bool isInCall = false)
    {
        var said = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _desk.Do(() => said.SetResult(Begin(isInCall)));
        return await said.Task.ConfigureAwait(false);
    }

    private string? Begin(bool isInCall)
    {
        var offer = _state.LiveOffer;
        if (!offer.IsThere) return "Live needs an OpenRouter key. You can add one in Settings, under Model.";
        if (!_state.IsWakeListeningEnabled || _state.IsMuted) return "I\u2019m muted, so I can\u2019t hear you. Unmute me first.";
        if (isInCall) return "You\u2019re in a call. Live would hear the others too, so it stays off.";
        if (_state.Notes is not null) return "I\u2019m taking notes. Live can start when they\u2019re done.";
        _bill = new(offer.Model, offer.IsIncluded(offer.Model));
        if (IsOverLimit) return SpendingGuard.DailyLimitReply(_state.DailySpendLimitUsd);
        var session = new Session(offer.Model);
        (_talk, _saying, _goesOn, _connectedAt) = ([], string.Empty, false, Uptime());
        _line = null;
        if (session.Model.TalksItself() && (_line = ConnectTo(session)) is null) return "I couldn\u2019t start Live.";
        _session = session;
        (_isReady, _endsWhenSilent, _waiting, _eyes) = (false, false, [], new());
        _answered.Clear();
        _said.Clear();
        (_heardAt, _missed, _isWaitingForEar, _isTooLateUntil, _isHalfHeard, _halfAt) = (double.NegativeInfinity, string.Empty, false, double.NegativeInfinity, false, null);
        (_deciding, _decided, _asked, _doing, _reply, _lastSpoke) = (null, null, string.Empty, new(), null, double.NegativeInfinity);
        (_hasStopped, _isUntold) = (false, false);
        ForgetAnswer();
        _lastTalk = Uptime();
        _state.BeginLive(tells: session.Model.TalksItself());
        _ = Job(() => WatchAsync(session));
        if (_line is not null)
        {
            _state.AppendLog($"Live: connecting to {session.Model.Name()}");
            _line.Send(LiveMessage.SetUp(LiveMessage.Instructions(AssistantName.Current, DateTime.Now), session.Model));
            Listen();
        }
        else
        {
            _state.AppendLog($"Live: on, with {session.Model.Name()}");
            DarianVoiceChoice? voice = session.Model == LiveModel.Silent ? null : _state.VoiceReplyChoice.NearestVoxtral();
            _state.Live = new(LivePhase.Listening, Voice: voice);
            if (voice is { } needed) WarmUp(needed);
            Chime();
        }
        _state.PropertyChanged += StateChanged;
        StateChanged(null, new(null));
        _state.IsSessionAwake = true;
        KeepListening();
        return null;
    }

    private ILiveLine? ConnectTo(Session session) => Connect(session.Model,
        heard => _desk.Do(() => { if (!session.IsOver) Hear(heard); }),
        end => _desk.Do(() => { if (!session.IsOver && !GoOn(session, end)) End(end.Words); }));

    private void ForgetAnswer()
    {
        (_answer, _hasSpokenSince, _isToldToSpeak, _isUserTalking) = (null, false, false, false);
        (_isAnswerOpen, _isCutOff, _speaksNext, _heldNews) = (false, false, false, []);
    }

    private void Listen()
    {
        // One after the other, in the order they were heard.
        var hearing = new LiveHearing(sound =>
        {
            string message = LiveMessage.Sound(sound);
            _desk.Do(() => SendSound(message, sound.Length / 2.0 / LiveMessage.Rate));
        });
        _hearing = hearing;
        _voice = MakeVoice(new Playing(hearing, AlsoPlaysTo));
        if (_voice is not null) _voice.OnTurn = Turned;
        _stopHearing = HearMicrophone(hearing.Hear);
    }

    /// <summary>What Live plays is taken out of what the live model hears, and out of what the ear hears over it.</summary>
    private sealed class Playing(LiveHearing hearing, IReplyListener? also) : IReplyListener
    {
        public void Speaking(string sentence) { }
        public void OutputOpened() => also?.OutputOpened();
        public void Played(ReadOnlySpan<float> samples, double seconds)
        {
            hearing.Played(samples.ToArray(), seconds);
            also?.Played(samples, seconds);
        }
    }

    private void StateChanged(object? sender, PropertyChangedEventArgs change)
    {
        if (change.PropertyName is null or nameof(AppState.IsListeningPausedForLock) or nameof(AppState.IsWakeListeningEnabled)
            && (_state.IsListeningPausedForLock || !_state.IsWakeListeningEnabled)) End();
        if (change.PropertyName == nameof(AppState.UsesLive) && !_state.UsesLive) End();
        if (change.PropertyName is not (null or nameof(AppState.IsMuted) or nameof(AppState.Phase))) return;
        bool isAsking = _state.Phase == JarvisPhase.Confirming;
        _hearing?.SetDeaf(_state.IsMuted || isAsking);
        // Benson asks for a yes, and the answer is not for the live model.
        if (isAsking && HasLiveModel) Hush();
    }

    /// <summary>
    /// OpenRouter closes some talks after two minutes, and all after 30. The user need not notice: what was said goes along to a
    /// new connection, which OpenRouter checks like the first. False: it is over.
    /// </summary>
    private bool GoOn(Session session, LiveEnd why)
    {
        if (!why.MayGoOn || !_isReady || _endsWhenSilent || Uptime() - _connectedAt < ShortestToGoOn || IsOverLimit || ConnectTo(session) is not { } line) return false;
        _voice?.AnswerEnded();
        KeepWords();
        Pay(_bill.EstimatedNotPaid);
        _state.AppendLog($"Live: goes on over a new connection, {_bill.Summary}");
        (_line, _isReady, _goesOn, _connectedAt) = (line, false, true, Uptime());
        (_waiting, _eyes, _bill) = ([], new(), new(session.Model, _state.LiveOffer.IsIncluded(session.Model)));
        _answered.Clear();
        ForgetAnswer();
        line.Send(LiveMessage.SetUp(LiveMessage.Instructions(AssistantName.Current, DateTime.Now, _talk), session.Model));
        return true;
    }

    private void Note(string line) => _talk = [.. _talk.TakeLast(MostTalk), line];

    private void KeepWords()
    {
        string words = _saying.Trim();
        _saying = string.Empty;
        if (words.Length > 0) Note($"You: {words}");
    }

    private void End(string? why)
    {
        if (_session is not { } session) return;
        _session = null;
        session.End();
        _state.PropertyChanged -= StateChanged;
        _line?.Close();
        _line = null;
        _stopHearing();
        _stopHearing = static () => { };
        // Its last turn opens the microphone again.
        _voice?.Close();
        (_voice, _hearing) = (null, null);
        (_deciding, _isWaitingForEar, _doing) = (null, false, new());
        bool talksItself = session.Model.TalksItself();
        if (talksItself) Pay(_bill.EstimatedNotPaid);
        _state.AppendLog(talksItself ? $"Live: ended, {_bill.Summary}" : "Live: ended");
        _state.EndLive();
        if (_said.Count > 0)
        {
            string said = string.Join('\n', _said);
            Remember("(talked live)", $"Talked live with the user. What they said in it:\n{said[Math.Max(0, said.Length - 1_500)..]}");
        }
        // What it did not get to tell is shown after all.
        string? untold = _isUntold && _state.IsReplyOnlySpoken ? _state.ReplyText : null;
        if (why is not null) Say(untold is null ? why : $"{why}\n\n{untold}");
        else if (untold is not null) _state.ShowReply(untold, speak: false);
    }

    /// <summary>"Live mode" and "live mode off", said or typed. True: it was that.</summary>
    public bool Take(string said)
    {
        if (IsOn && LiveOrders.Ends(said, _state.WakeWord))
        {
            End();
            return true;
        }
        if (!_state.UsesLive || !_state.LiveOffer.IsThere || !LiveOrders.Starts(said, _state.WakeWord)) return false;
        _desk.Do(() => { if (!IsOn) _ = StartAsync(); });
        return true;
    }

    // What the user says

    /// <summary>What Benson itself heard the user say while Live is on. What needs no thinking begins at once.</summary>
    /// <param name="isScrolled">The scrolling in it is done already.</param>
    public void HeardToo(string said, bool fromOpenSession = true, bool isScrolled = false) => _desk.Do(() =>
    {
        if (!IsOn) return;
        if (Take(said))
        {
            GoOnWorking();
            return;
        }
        if (VoiceCommandParsers.IsExplicitStopIntent(said, _state.WakeWord))
        {
            GoOnWorking();
            WasStoppedNow(hadTask: false);
            return;
        }
        _lastTalk = Uptime();
        // Microsoft does not write down what it hears.
        bool isWrittenHere = _session?.Model == LiveModel.Realtime;
        if (isWrittenHere) Heard(said);
        if (_halfAt is { } at && Uptime() - at > IsTheSame) (_isHalfHeard, _halfAt) = (false, null);
        if (_isHalfHeard)
        {
            _state.AppendLog("Live: spoken over, so only the live model has heard all of it");
            // Google's models tell what it was, a moment before or after this.
            if (isWrittenHere) _isHalfHeard = false;
            else _halfAt = Uptime();
            GoOnWorking();
            return;
        }
        if (Uptime() < _isTooLateUntil)
        {
            _state.AppendLog("Live: heard later than by the live model");
            return;
        }
        (_heardAt, _missed) = (Uptime(), string.Empty);
        if (!isScrolled && !IsBusy() && StartsAtOnce(said))
        {
            IsDecided(isTalk: false);
            BeginWish(new(said, IsCertain: !fromOpenSession), wantsWords: false);
            return;
        }
        Consider(isScrolled ? $"{said} (the scrolling in this is done)" : said, isOwn: true);
    });

    /// <summary>The page moved as soon as the user said so.</summary>
    public void HasScrolled() => _desk.Do(() => { if (IsOn) IsDecided(isTalk: false); });

    /// <summary>What was said just before, for what "it" and "yes" mean. Empty when Benson itself has said all of it.</summary>
    public string Context
    {
        get
        {
            if (!HasLiveModel) return string.Empty;
            string saying = _saying;
            string last = string.Join('\n', (saying.Length == 0 ? _talk : [.. _talk, $"You: {saying}"]).TakeLast(8));
            return last.Length == 0 ? string.Empty
                : "LIVE TALK (you and the user are talking live. This only tells what their words are about; what they want done is the command):\n" + last[Math.Max(0, last.Length - 1_200)..];
        }
    }

    private void Heard(string words)
    {
        _said.Add(words);
        Note($"They: {words}");
    }

    /// <summary>The live model tells what it heard. Mostly the ear has it as well.</summary>
    private void LiveHeard(string words)
    {
        if (!_isHalfHeard && Uptime() - _heardAt <= IsTheSame) return;
        _missed += _missed.Length == 0 ? words : $" {words}";
        if (_isWaitingForEar || _session is not { } session) return;
        _isWaitingForEar = true;
        _ = Job(async () =>
        {
            long since = Stopwatch.GetTimestamp();
            while (_missed.Length > 0 && !_isHalfHeard && Stopwatch.GetElapsedTime(since).TotalSeconds < (IsHearing() ? WaitsForEar : WaitsForWords))
            {
                await Pause(30, session.Over);
                if (session.IsOver) return;
            }
            if (session.IsOver) return;
            string missed = _missed;
            (_isWaitingForEar, _missed, _isHalfHeard, _halfAt) = (false, string.Empty, false, null);
            if (missed.Length == 0) return;
            _isTooLateUntil = Uptime() + 2;
            _state.AppendLog("Live: the live model\u2019s words, because the ear has none");
            Consider(missed, isOwn: false);
        });
    }

    /// <summary>Asks what is to come of it, and does that. One after the other, in the order they were said.</summary>
    private void Consider(string words, bool isOwn)
    {
        if (_session is not { } session) return;
        var before = _deciding;
        double at = Uptime();
        _decided = null;
        Task? mine = null;
        mine = _deciding = Job(async () =>
        {
            string? lastSaid = Array.FindLast(_talk, static line => line.StartsWith("You: ", StringComparison.Ordinal))?[5..];
            LiveDecision? decision;
            try { decision = await Decide(words, _asked.Length == 0 ? null : _asked, lastSaid); }
            catch (Exception e) when (e is not OperationCanceledException) { decision = null; }
            if (before is not null) await before;
            if (session.IsOver) return;
            if (ReferenceEquals(_deciding, mine)) _deciding = null;
            ActOn(decision ?? LiveDecision.ByItsWords(words, _state.WakeWord), words, isOwn, Uptime() - at);
        });
    }

    private void ActOn(LiveDecision decision, string words, bool isOwn, double age)
    {
        if (decision.IsOver)
        {
            _state.AppendLog("Live: they want it to end");
            // What is being done goes on. Nothing else is heard without the name again.
            bool isBusy = IsBusy();
            End(null);
            if (isBusy) _state.IsSessionAwake = false;
            else Sleep();
            GoOnWorking();
            return;
        }
        bool isBensons = decision.NeedsDoing || !HasLiveModel && decision.WantsWords;
        _state.AppendLog($"Live: {(decision.NeedsDoing ? "to be done" : decision.WantsWords ? "talk" : "nothing to do or to say")}");
        IsDecided(isTalk: !decision.NeedsDoing && decision.WantsWords);
        // A card hears its own answers. Nothing that comes from here can be one.
        if (!isBensons || _state.PendingConfirmation is not null)
        {
            GoOnWorking();
            return;
        }
        bool isAtWork = IsBusy();
        // Only what the ear has heard may change what is being done.
        if (!isOwn && (isAtWork || OnlyKnownVoice()))
        {
            GoOnWorking();
            Bring($"They wanted something {(isAtWork ? "changed" : "done")}, and it was not heard clearly. Ask them to say it again, in one short sentence.", isWorthTelling: true);
            return;
        }
        if (!isAtWork)
        {
            BeginWish(new(words, isOwn, decision.IsSure, age), decision.WantsWords);
            return;
        }
        _doing = _doing with { WantsWords = _doing.WantsWords || decision.WantsWords };
        Sign(s => s with { IsQuiet = !_doing.WantsWords });
        Correct(words);
    }

    private void BeginWish(LiveWish wish, bool wantsWords)
    {
        if (_session is not { } session) return;
        double began = Uptime();
        (_reply, _hasProblem, _asked) = (null, false, wish.Words);
        _doing = new(_doing.Count + 1, wantsWords, began);
        Sign(s => s with { IsWorking = true, IsQuiet = !wantsWords });
        Note($"(Being done: {wish.Words})");
        int number = ++_started;
        Bring($"Being done now: {wish.Words}", isWorthTelling: false);
        var work = CarryOut(wish);
        _ = Job(async () =>
        {
            LiveOutcome came;
            try { came = await work; }
            catch (Exception) { came = new(IsDone: false); }
            if (session.IsOver) return;
            _doing = _doing with { Count = Math.Max(0, _doing.Count - 1) };
            _lastTalk = Uptime();
            if (number == _started)
            {
                bool isBusy = IsBusy();
                Sign(s => s with { IsWorking = isBusy, IsQuiet = false });
            }
            string told = _reply?.Trim() ?? string.Empty;
            Note(came.IsDone ? $"(Done. {told})" : "(Stopped before it was done.)");
            if (!came.IsDone)
            {
                Bring("That was stopped before it was done.", isWorthTelling: false);
                return;
            }
            bool isWorthTelling = told.Length == 0
                ? _doing.WantsWords || !came.HasActed || Uptime() - began >= NeedsNoTelling
                : IsWorthTelling(told, came.HasActed, _hasProblem, _doing with { Began = began });
            if (!isWorthTelling) _isUntold = false;
            Bring(!isWorthTelling ? $"That is done, and they can see it. {told}"
                : told.Length == 0 ? "That is done. Tell them so in two or three words."
                : $"That is done. What came of it: {told}\nTell them that now, in one or two short sentences.", isWorthTelling);
        });
    }

    /// <summary>Simple things are seen. What was asked, what went wrong and what took long is told.</summary>
    private bool IsWorthTelling(string reply, bool hasActed, bool hasProblem, Doing doing) =>
        doing.WantsWords || hasProblem || !hasActed || Uptime() - doing.Began >= NeedsNoTelling || ShortAnswerWindow.ReplyInvitesAnswer(reply);

    /// <summary>"Stop", Esc twice or the button. With nothing else to stop, it is meant for Live.</summary>
    public void WasStopped(bool hadTask) => _desk.Do(() => WasStoppedNow(hadTask));

    private void WasStoppedNow(bool hadTask)
    {
        if (!IsOn) return;
        bool hushes = _state.Live?.Phase == LivePhase.Speaking || Uptime() - _lastSpoke < Hushes;
        bool isTheSame = Uptime() - _stopHeardAt < SameStop;
        _stopHeardAt = double.NegativeInfinity;
        HushNow();
        if (!hadTask && isTheSame) return;
        if (!hadTask && (_hasStopped || !hushes)) End(null);
        else _hasStopped = true;
    }

    /// <summary>"Stop", heard over its voice with nothing else to stop.</summary>
    public void StopSaidOver() => _desk.Do(() =>
    {
        HushNow();
        if (IsOn) (_hasStopped, _stopHeardAt) = (true, Uptime());
    });

    /// <summary>Quiet at once: the user speaks over it, or said so.</summary>
    public void Hush() => _desk.Do(HushNow);

    private void HushNow()
    {
        if (_answer?.State == AnswerState.Plays) KeepWords();
        if (_answer is not null) _answer.State = AnswerState.Dropped;
        _voice?.Hush();
    }

    /// <summary>Benson's own voice begins or ends, in a talk without a live model.</summary>
    public void BensonSpeaks(bool isSpeaking)
    {
        if (!IsOn || HasLiveModel) return;
        _desk.Do(() =>
        {
            if (!IsOn || HasLiveModel) return;
            Sign(s => s with { Phase = isSpeaking ? LivePhase.Speaking : LivePhase.Listening });
            _lastTalk = Uptime();
            if (isSpeaking) _hasStopped = false;
            else _lastSpoke = _lastTalk;
        });
    }

    // What the other end tells

    private void Hear(LiveEvent told)
    {
        switch (told)
        {
            case LiveEvent.Ready: IsConnected(); break;
            case LiveEvent.HearsSpeech: HearsSpeech(); break;
            case LiveEvent.Heard(var words):
                _lastTalk = Uptime();
                // Google's models say that somebody speaks only when it is over their own voice. This comes a second later.
                _hasSpokenSince = true;
                Heard(words);
                LiveHeard(words);
                break;
            case LiveEvent.Says(var words):
                _isAnswerOpen = true;
                if (_answer?.State != AnswerState.Dropped) _saying += words;
                break;
            case LiveEvent.Sound(var samples):
                _lastTalk = Uptime();
                (_isAnswerOpen, _isUserTalking) = (true, false);
                _bill.Said += samples.Length / 2.0 / LiveMessage.Rate;
                Play(samples);
                break;
            case LiveEvent.AnswerEnded: AnswerEnded(); break;
            case LiveEvent.Asks(var id, var tool):
                (_isAnswerOpen, _isUserTalking) = (true, false);
                Use(tool, id);
                break;
            case LiveEvent.Costs(var total): Pay(_bill.IsNow(total)); break;
            case LiveEvent.Failed(var why): _state.AppendLog($"Live: {why[..Math.Min(why.Length, 200)]}"); break;
        }
    }

    private void IsConnected()
    {
        if (_isReady) return;
        _isReady = true;
        _state.AppendLog($"Live: connected in {(int)((Uptime() - _connectedAt) * 1_000)} ms");
        _connectedAt = Uptime();
        if (!_goesOn)
        {
            _lastTalk = Uptime();
            Sign(static s => s with { Phase = LivePhase.Listening });
            Chime();
        }
        foreach (string message in _waiting) _line?.Send(message);
        _waiting = [];
        Look();
    }

    private void HearsSpeech()
    {
        _lastTalk = Uptime();
        // It stops for a sound that was none of the user's. What is here of its answer is still said.
        if (IsSpeaking && _hearing is { SilentFor: > ComesLate })
        {
            _state.AppendLog("Live: it stopped although nobody spoke");
            return;
        }
        (_hasSpokenSince, _isUserTalking) = (true, true);
        // Their turn gets an answer of its own.
        (_isCutOff, _speaksNext) = (_isAnswerOpen, false);
        (_isHalfHeard, _halfAt, _isToldToSpeak) = (IsSpeaking, null, false);
        if (IsSpeaking) _state.AppendLog("Live: stopped talking, because it heard somebody");
        _voice?.Hush();
        if (_answer?.State != AnswerState.Plays) _saying = string.Empty;
        KeepWords();
        (_answer, _decided) = (null, null);
        Look(asTheySpeak: true);
    }

    private void AnswerEnded()
    {
        // Cut off by the user, who is still speaking.
        if (!_isCutOff) _isUserTalking = false;
        (_isAnswerOpen, _isCutOff) = (false, false);
        if (_answer?.State == AnswerState.Held) _answer.IsWhole = true;
        else AnswerIsOver();
        var (late, isWorthTelling) = (_heldNews, _speaksNext);
        (_heldNews, _speaksNext) = ([], false);
        if (late.Count > 0) Tell(late, isWorthTelling);
        if (_endsWhenSilent && !IsSpeaking) End(null);
    }

    // Whether it is heard

    private void Play(byte[] samples)
    {
        if (_answer is null or { IsWhole: true })
        {
            // One that was never decided about makes room for the next.
            _answer = new();
            if (_isToldToSpeak || _endsWhenSilent)
            {
                _answer.State = AnswerState.Plays;
                _isToldToSpeak = false;
            }
            else HoldBack();
        }
        if (_answer?.State == AnswerState.Held) _answer.Sounds.Add(samples);
        else if (_answer?.State == AnswerState.Plays && _state.Phase != JarvisPhase.Confirming) _voice?.Play(samples);
    }

    /// <summary>What was decided may be there already, and mostly comes a moment later.</summary>
    private void HoldBack()
    {
        if (_decided is { } decided && Uptime() - decided.At < StaysDecided)
        {
            LetAnswer(decided.IsTalk);
            return;
        }
        if (_session is not { } session) return;
        _ = Job(async () =>
        {
            long since = Stopwatch.GetTimestamp();
            while (_answer?.State == AnswerState.Held
                && Stopwatch.GetElapsedTime(since).TotalSeconds < (_deciding is not null || _isWaitingForEar || IsHearing() ? HoldsBackLonger : HoldsBack))
            {
                await Pause(30, session.Over);
                if (session.IsOver) return;
            }
            // Nobody could say. When nobody has spoken either, it is talking to itself.
            if (!session.IsOver && _answer?.State == AnswerState.Held) LetAnswer(_hasSpokenSince);
        });
    }

    private void IsDecided(bool isTalk)
    {
        _decided = (isTalk, Uptime());
        LetAnswer(isTalk);
    }

    private void LetAnswer(bool play)
    {
        if (_answer is not { State: AnswerState.Held } held) return;
        held.State = play ? AnswerState.Plays : AnswerState.Dropped;
        byte[][] sounds = [.. held.Sounds];
        held.Sounds.Clear();
        if (!play) _state.AppendLog("Live: its answer is not needed");
        if (play && _state.Phase != JarvisPhase.Confirming) foreach (byte[] sound in sounds) _voice?.Play(sound);
        if (held.IsWhole) AnswerIsOver();
    }

    private void AnswerIsOver()
    {
        // What nobody has heard was not said.
        if (_answer?.State != AnswerState.Plays) _saying = string.Empty;
        _answer = null;
        _hasSpokenSince = false;
        _voice?.AnswerEnded();
        if (IsSpeaking) ListenOver(_saying);
        KeepWords();
    }

    private void Turned(bool isSpeaking)
    {
        Sign(s => s with { Phase = isSpeaking ? LivePhase.Speaking : LivePhase.Listening });
        _lastTalk = Uptime();
        _hearing?.SetSpeaks(isSpeaking, _lastTalk);
        if (isSpeaking)
        {
            _hasStopped = false;
            if (_doing.Count == 0 && _heldNews.Count == 0) _isUntold = false;
            var hearing = _hearing;
            _ = Task.Run(() => hearing?.SetHasEcho(HasEcho()));
        }
        else _lastSpoke = _lastTalk;
        bool isHeardWhole = Speaks(isSpeaking);
        if (isSpeaking)
        {
            ListenOver(_saying);
            return;
        }
        if (isHeardWhole) _isHalfHeard = false;
        // A short yes is an answer now, and not a stray word.
        if (_talk is [.., var last] && last.StartsWith("You: ", StringComparison.Ordinal) && ShortAnswerWindow.ReplyInvitesAnswer(last)) ShortAnswerWindow.Open(20);
        if (_endsWhenSilent) End(null);
    }

    private void Use(string tool, string id)
    {
        if (!_answered.Add(id) || _session is not { } session) return;
        void answer(string words, bool isWorthTelling) => Tell([LiveMessage.Outcome(id, words)], isWorthTelling, isAnswer: true);
        if (tool != LiveTool.EndLive)
        {
            answer("There is no tool of that name.", isWorthTelling: false);
            return;
        }
        _endsWhenSilent = true;
        answer("Say goodbye in two words.", isWorthTelling: true);
        _ = Job(async () =>
        {
            await Pause(4_000, session.Over);
            if (!session.IsOver && !IsSpeaking) End(null);
        });
    }

    /// <summary>Something for the live model to know, and mostly not to talk about.</summary>
    private void Bring(string words, bool isWorthTelling)
    {
        if (!HasLiveModel) return;
        string news = LiveMessage.News(words);
        if (_isReady)
        {
            Tell([news], isWorthTelling);
            return;
        }
        _isToldToSpeak |= isWorthTelling;
        _waiting.Add(news);
        if (isWorthTelling) _waiting.Add(LiveMessage.GoOn);
    }

    /// <summary>
    /// Nothing is said to it in the middle of its answer: Google's models stop for that and begin anew. Only what it has asked for
    /// itself (<paramref name="isAnswer"/>) they wait for. OpenAI's is asked to speak when it is not speaking, and nobody is talked
    /// over.
    /// </summary>
    private void Tell(List<string> messages, bool isWorthTelling, bool isAnswer = false)
    {
        bool isGoogle = _bill.Model.IsGoogle();
        if (_isAnswerOpen && !(isGoogle && isAnswer))
        {
            _heldNews.AddRange(messages);
            _speaksNext |= isWorthTelling;
            return;
        }
        foreach (string message in messages) _line?.Send(message);
        if (!isWorthTelling || !isGoogle && _isUserTalking) return;
        (_isAnswerOpen, _isToldToSpeak) = (true, true);
        _line?.Send(LiveMessage.GoOn);
    }

    /// <summary>
    /// What Benson has to say while Live is on. With a live model that one tells it, and Benson does not speak. Without one it
    /// is only not spoken when the user can see it anyway. False: it is to be spoken.
    /// </summary>
    public bool Tells(string reply, bool isProblem = false)
    {
        if (!IsOn) return false;
        var doing = _doing;
        bool isTold = HasLiveModel || doing.Count > 0 && !IsWorthTelling(reply, HasActed(), isProblem, doing);
        if (HasLiveModel) _isUntold = true;
        _desk.Do(() =>
        {
            if (!IsOn) return;
            if (_doing.Count > 0) (_reply, _hasProblem) = (reply, isProblem);
            else if (HasLiveModel) Bring($"Tell them this now, in one short sentence: {reply}", isWorthTelling: true);
        });
        return isTold;
    }

    // What it hears and sees

    private void SendSound(string message, double seconds)
    {
        if (!IsOn) return;
        if (!_isReady)
        {
            _waiting = [.. _waiting.TakeLast(MostWaiting - 1), message];
            return;
        }
        _bill.Heard += seconds;
        _line?.Send(message);
    }

    private void Look(bool asTheySpeak = false)
    {
        if (_session is not { } session || _line is null || !_isReady || _isLooking || _state.Phase == JarvisPhase.Confirming || _state.IsMuted
            || !_bill.Model.IsGoogle() && !asTheySpeak) return;
        _isLooking = true;
        _ = Job(async () =>
        {
            try
            {
                if (await Task.Run(Picture) is not { } picture || session.IsOver || !_eyes.IsNew(picture.Small)) return;
                _bill.Pictures++;
                _line?.Send(LiveMessage.Picture(picture.Jpeg, _bill.Model));
            }
            finally { _isLooking = false; }
        });
    }

    /// <summary>Looks at the screen, and at whether it is time to end.</summary>
    private async Task WatchAsync(Session session)
    {
        for (int turns = 1; !session.IsOver; turns++)
        {
            await Pause((int)LiveEyes.Every.TotalMilliseconds, session.Over);
            if (session.IsOver) return;
            Look();
            if (turns % 5 == 0 && await Task.Run(IsInCall) && !session.IsOver)
            {
                End("Live ended: you\u2019re in a call, and it would hear the others too.");
                return;
            }
            if (!session.IsOver) CheckNow();
        }
    }

    internal void Check() => _desk.Do(CheckNow);

    private void CheckNow()
    {
        if (!IsOn) return;
        if (IsBusy()) _lastTalk = Uptime();
        if (Uptime() - _lastTalk >= _bill.Model.LongestSilence()) End("Live ended, because nobody has said anything for a while.");
        else if (IsOverLimit) End(SpendingGuard.DailyLimitReply(_state.DailySpendLimitUsd));
        // Benson needs no name for as long as it is on.
        else KeepListening();
    }

    // Money

    private bool IsOverLimit => SpendingGuard.IsOverDailyLimit(_state.TodaySpendUsd + _bill.EstimatedNotPaid, _state.SpendLimitTodayUsd);

    private void Pay(double usd)
    {
        if (usd > 0) _state.RecordUsage(0, 0, 0, usd, "OpenRouter");
    }

    private void Say(string words)
    {
        _state.AppendLog($"Jarvis: {words}");
        _state.ShowReply(words);
    }
}
