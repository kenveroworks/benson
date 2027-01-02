using System.Globalization;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Live;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.State;
using Benson.Core.Watching;

namespace Benson.Core.Brain;

/// <summary>What Benson does for a live talk (<see cref="LiveDesk"/>): it decides, acts and remembers as it does without one.</summary>
public sealed partial class JarvisOrchestrator
{
    /// <summary>Longer than this nobody waits for what is decided.</summary>
    private static readonly TimeSpan LongestDecision = TimeSpan.FromMilliseconds(1_200);
    /// <summary>After so many seconds the head start was made for a screen that has changed since.</summary>
    private const double KeepsHeadStart = 5;

    public LiveDesk Live { get; }

    private LiveDesk NewLive()
    {
        var live = new LiveDesk(_state)
        {
            Connect = (model, hears, ended) => _state.LiveKey(model) is { } key ? new OpenRouterLine(model, key, hears, ended) : null,
            MakeVoice = plays => _tts.MakePiecePlayer(plays) is { } player ? new LiveSpeaker(player, _state.AppendLog) : null,
            HearMicrophone = HearMicrophoneForLive,
            Picture = PictureForLiveAsync,
            Decide = DecideForLiveAsync,
            CarryOut = CarryOutForLive,
            Correct = words => InjectSteeringNote(words),
            GoOnWorking = VoiceHoldHeardNothingForBenson,
            StartsAtOnce = StartsAtOnce,
            HasActed = () => HasActedIn(CurrentTask()),
            Sleep = SleepListening,
            IsHearing = () => IsHearingUser?.Invoke() == true,
            OnlyKnownVoice = () => _state.IsVoiceIdOn,
            IsBusy = () => HasRunningTask || _state.PendingConfirmation is not null,
            IsInCall = () => _isInCall?.Invoke() == true,
            Remember = AddToConversation,
            Chime = () => _cues.Play(SoundCue.Wake),
            WarmUp = _tts.WarmUp
        };
        _tts.Voxtral ??= new VoxtralVoice(_state);
        _state.LiveTells = live.Tells;
        return live;
    }

    private Action HearMicrophoneForLive(Action<float[], double> hears)
    {
        if (Microphone is not { } microphone) return static () => { };
        void ear(float[] samples, short[] sound) =>
            hears(samples.Length > 0 ? [.. samples] : Array.ConvertAll(sound, static s => s / 32_768f), IReplyListener.Clock);
        microphone.AudioFrameCaptured16k += ear;
        return () => microphone.AudioFrameCaptured16k -= ear;
    }

    private async Task<(byte[] Jpeg, byte[] Small)?> PictureForLiveAsync()
    {
        if (IsFrontmostProtectedOrPrivacyBlocked(out _, _state.ExcludedAppNameSet())) return null;
        return await PictureForOthersAsync(maxWidth: 1_280, quality: 60, CancellationToken.None).ConfigureAwait(false) is { } jpeg
            && _vision.InGrey(jpeg, LiveEyes.Width, LiveEyes.Height) is { } small ? (jpeg, small) : null;
    }

    /// <summary>"Live mode" and "live mode off".</summary>
    private bool TakesLive(string said)
    {
        if (!Live.Take(said)) return false;
        if (_state.Phase == JarvisPhase.Listening) _state.Phase = JarvisPhase.Sleeping;
        return true;
    }

    /// <summary>
    /// Something the user said while a live talk is on: it is decided there whether that is to be done or is only talk. Being
    /// muted, sent to sleep and stopped need no decision.
    /// </summary>
    /// <param name="isScrolled">The page has moved for it already.</param>
    /// <returns>True when nothing else is to be done with it.</returns>
    public bool LeavesToLive(string said, bool fromOpenSession = true, bool isScrolled = false)
    {
        said = said.Trim();
        if (!Live.IsOn || said.Length == 0 || VoiceTurnPolicy.IsDirectSleepCommand(said, _state.WakeWord)) return false;
        if (HasRunningTask && VoiceCommandParsers.IsExplicitStopIntent(said, _state.WakeWord)) return false;
        if (MutesItself(said)) VoiceHoldHeardNothingForBenson();
        else Live.HeardToo(said, fromOpenSession, isScrolled);
        if (_state.Phase == JarvisPhase.Listening) _state.Phase = JarvisPhase.Sleeping;
        return true;
    }

    /// <summary>A short order that no model has to think about, and no question or talk.</summary>
    internal bool StartsAtOnce(string said)
    {
        string words = WakeWordMatcher.StripLeadingWakeWord(said, _state.WakeWord) ?? said;
        // A single word may be anything in the middle of a talk.
        if (words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length < 2 || words.Contains('?')) return false;
        string order = WakeWordMatcher.StripPoliteLead(words).Trim(' ', '\t', '\r', '\n', '.', '!', ',', ';', ':');
        string first = order.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(string.Empty).ToLowerInvariant().Replace('\u2019', '\'');
        return first is not ("" or "what" or "what's" or "whats" or "current" or "tell" or "show" or "repeat" or "leave")
            && IsDoneWithoutAModel(words, order)
            && QuickAnswerPolicy.Classify(words, _state.WakeWord) == QuickAnswerPolicy.Kind.Task;
    }

    private bool IsDoneWithoutAModel(string words, string order) =>
        VoiceCommandParsers.ParseScreenRecordingCommand(order) is not null || WatchOrder.IsStop(order)
        || JarvisMemoryStore.ParseVoiceCommand(order) is not null || VoiceShortcutStore.ParseVoiceCommand(order) is not null
        || Shortcuts?.Lookup(order) is not null || Skills?.IsAboutSkills(words, _state.WakeWord) == true
        || VoiceCommandParsers.ParseYouTubeSeekDigit(order) is not null || SystemViews.Asked(order) is not null || SwitchBackCommand.Matches(order) || TabPlace.Asked(order) is not null
        || VoiceCommandParsers.ParseLiveScroll(order)?.IsPureScroll == true || VoiceCommandParsers.IsPlainOrder(order);

    /// <summary>What is to come of something that was said in Live. Null when nobody could say.</summary>
    internal async Task<LiveDecision?> DecideForLiveAsync(string said, string? before, string? reply)
    {
        if (_state.LiveDecisionAccess() is not { } access) return null;
        string front = _ax.GetFrontmostApp().AppName;
        using var limit = new CancellationTokenSource(LongestDecision);
        if (await Jev.DecideLiveAsync(said, before, reply, AssistantName.Current, front.Length == 0 ? "Desktop" : front, access, limit.Token).ConfigureAwait(false) is not { } answer)
        {
            _state.AppendLog("Live: nobody could decide");
            return null;
        }
        _state.JevCallsCount++;
        _state.RecordUsage(answer.InputTokens, 0, 0, answer.CostUsd ?? JevClient.EstimatedCostUsd(answer.InputTokens), access.Provider);
        _state.AppendLog(string.Create(CultureInfo.InvariantCulture, $"Live: decided in {answer.LatencyMs} ms (to do {answer.NeedsDoing:0.00}, to say {answer.WantsWords:0.00}, to end {answer.IsOver:0.00})"));
        return Decided(answer);
    }

    internal static LiveDecision Decided(JevLiveAnswer answer) => new(answer.NeedsDoing >= 0.5, answer.WantsWords >= 0.5, answer.IsOver >= 0.55);

    /// <summary>The task in which something was done without asking a model.</summary>
    private Guid _actedAtOnce;
    /// <summary>The task that Live waits for, and the one that was over last.</summary>
    private (Guid Task, TaskCompletionSource<bool> IsDone)? _liveWaits;
    private (Guid Task, bool IsDone) _overLast;

    private void ActedAtOnce(Guid taskId) { lock (_lock) _actedAtOnce = taskId; }

    private bool HasActedIn(Guid taskId) { lock (_lock) return _lastTaskOnScreen == taskId || _actedAtOnce == taskId; }

    /// <summary>For the user the task is over, whatever Benson still looks at.</summary>
    private void TellLive(Guid taskId, bool isDone)
    {
        TaskCompletionSource<bool>? waits = null;
        lock (_lock)
        {
            if (_overLast.Task == taskId) return;
            if (_activeTaskId == taskId) _overLast = (taskId, isDone);
            if (_liveWaits is { } live && live.Task == taskId) (waits, _liveWaits) = (live.IsDone, null);
        }
        waits?.TrySetResult(isDone);
    }

    /// <summary>
    /// What the user wants done in a live talk. Their own words are a command like any other. The live model's count for nothing
    /// as the user's.
    /// </summary>
    internal async Task<LiveOutcome> CarryOutForLive(LiveWish wish)
    {
        if (wish.Age > KeepsHeadStart) CancelSpeculativeDraft();
        var before = CurrentTask();
        HandleUserCommand(wish.Words, fromOpenSession: wish.IsOwn && !wish.IsCertain, preserveTaintSkipHostSeed: !wish.IsOwn);
        var id = CurrentTask();
        // "Mute the microphone" and the like need no task.
        if (id == before) return new(HasActed: true);
        var over = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (_overLast.Task == id) over.SetResult(_overLast.IsDone);
            else if (_activeTaskId != id) over.SetResult(false);
            else
            {
                // Only one thing is done at a time. What was before it has been stopped for this.
                _liveWaits?.IsDone.TrySetResult(false);
                _liveWaits = (id, over);
            }
        }
        bool isDone = await over.Task.ConfigureAwait(false);
        return new(isDone, HasActedIn(id));
    }
}
