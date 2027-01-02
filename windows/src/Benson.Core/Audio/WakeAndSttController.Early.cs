using Benson.Core.Brain;
using Benson.Core.Models;

namespace Benson.Core.Audio;

/// <summary>What the words that are still being said already need. See <see cref="EarlyOpen"/> and <see cref="EarlyArranger"/>.</summary>
public sealed partial class WakeAndSttController
{
    /// <summary>
    /// Right after an exchange, the next words are most likely part of it, however they read: "that's too high up", "hello,
    /// why aren't you writing it?".
    /// </summary>
    private const double ExchangeGoesOnSeconds = 45;

    /// <summary>What is open, for names of windows in the words that are still being said.</summary>
    internal OpenWindowsNow? OpenWindows { get; set; }
    internal EarlyOpener? Opener { get; set; }
    internal EarlyArranger? Arranger { get; set; }

    /// <summary>When the user and Benson last had to do with each other. Null once something was said to somebody else.</summary>
    private double? _lastExchangeAt;

    /// <summary>
    /// Lets <paramref name="brain"/> get ready what a sentence needs before it is over, and wait while the user speaks during a
    /// task.
    /// </summary>
    public void GetReadyWith(JarvisOrchestrator brain)
    {
        _brain = brain;
        brain.IsStillHearingWords = IsStillHearingWords;
        brain.IsHearingUser = IsHearingUser;
        brain.IsTakingWords = IsTakingWords;
        OpenWindows = new(brain.WindowsAndTabsNow);
        Opener = brain.Opener;
        Opener.IsForSomebodyElse = IsHearingSomebodyElse;
        Arranger = brain.Arranger;
        FollowLive(brain.Live);
    }

    /// <summary>The words that come now belong to another sentence.</summary>
    private void BeginSentenceLocked()
    {
        _hasFiredSpeculativeTarget = false;
        Opener?.NewSentence();
        Arranger?.NewSentence();
    }

    internal static bool IsExchangeGoingOn(double? last, double now) => last is { } at && now - at <= ExchangeGoesOnSeconds;

    /// <summary>The words Benson is listening to now are somebody else's.</summary>
    private bool IsHearingSomebodyElse()
    {
        lock (_stateLock) return _isCommandActive && IsSomebodyElseTalkingLocked();
    }

    /// <summary>Said to Benson, and something to do now. Whoever else is talking must not open anything.</summary>
    /// <param name="isSure">The voice pack heard them, which is right far more often than the small model that hears them first.</param>
    private bool MayBeActedOnEarly(string words, bool isSure = false)
    {
        if (IsBeingShown) return false;
        bool isAnswering = IsTtsSpeaking?.Invoke() == true;
        lock (_stateLock)
        {
            if (!_isCommandActive || _isCommittingCommand || _isSteeringCapture || _isLiveDictating || _isLiveScrollingPure || _liveScrolledStepCount > 0 ||
                !isSure && !VoiceCommandParsers.IsEarlybirdConfidentForSpeculativePreOpen(_latestEarlybirdUpdate)) return false;
            if (!_capturedViaWakeWord && !_capturedViaManualTrigger && !_capturedViaPushToTalk &&
                (!(isAnswering && _lastExchangeAt is not null) && !IsExchangeGoingOn(_lastExchangeAt, NowSeconds()) ||
                 OpenMicAddressee.Assess(words) != OpenMicAddressee.Verdict.Addressed)) return false;
            if (IsSomebodyElseTalkingLocked()) return false;
        }
        return !WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(words) && _brain?.Skills?.IsDescribing(words) != true;
    }

    /// <summary>Benson watches the user do a task: what they say is about it, and nothing they say is done.</summary>
    private bool IsBeingShown => _appState.Showing is not null;

    /// <summary>What to open while the user is still speaking. "...then open chess.com" may be a step of the skill they are describing.</summary>
    private SpeculativeTarget? TargetToPreOpen(string partial, WindowsNow? now) =>
        IsBeingShown || _brain?.Skills?.IsDescribing(partial) == true ? null : SpokenPlaces.TargetToPreOpen(partial, now);

    /// <summary>The user is thinking about what a skill should do.</summary>
    private bool NeedsTimeForSkill(string words) => _brain?.Skills?.NeedsTime(words, _appState.WakeWord) == true;

    /// <summary>The fallback timer for these words, longer while the user is thinking about what a skill should do.</summary>
    private int FallbackWaitMs(string words, VoiceLexicon.Resolved? lexicon = null)
    {
        int usual = VoiceEndpointPolicy.FallbackSilenceMs(words, lexicon);
        return NeedsTimeForSkill(words) ? Math.Max(usual, SkillAssistant.PauseWhileDescribingMs + 300) : usual;
    }

    /// <summary>The words in the bar, as the voice pack has heard them so far. The small model is often not sure enough of its own.</summary>
    private void ActEarly(string words)
    {
        if (words.Length == 0 || !MayBeActedOnEarly(words, isSure: true)) return;
        SpeculativeTarget? target = null;
        lock (_stateLock)
        {
            if (!_isCommandActive || _isCommittingCommand || _capturedViaPushToTalk) return;
            if (!_hasFiredSpeculativeTarget && (target = TargetToPreOpen(words, OpenWindows?.Current())) is not null)
            {
                _hasFiredSpeculativeTarget = true;
                SyncEarlybirdGuessGateLocked();
            }
        }
        if (target is not null) SpeculativeTargetDetected?.Invoke(target);
        GetReadyEarly(words, isSure: true);
    }

    /// <summary>Any other way to ask for a site or an app, and the apps a sentence names further on.</summary>
    private void GetReadyEarly(string words, bool isSure = false)
    {
        if (Opener is not { } opener || !MayBeActedOnEarly(words, isSure)) return;
        var now = OpenWindows?.Current();
        // "My messages" with a website in front may be that site's own.
        if (SpokenPlaces.PartOfPage(words) is not null && now?.IsBrowserInFront != false) return;
        // Nor is a site opened where an open window goes by that name. "Switch back to Claude after ...": whether the window
        // is wanted now is asked.
        EarlyMention? window = null;
        if (WindowSwitch.Begins(words))
        {
            if (now is null) return;
            if (WindowSwitch.Window(words, now.Open, now.Front.Pid, isOver: false) is { } match)
            {
                if (match.Next != AfterSwitch.Unclear) return;
                window = new(match.Name, match.Target);
            }
            else if (WindowSwitch.Window(words, now.Open, now.Front.Pid, isOver: true) is not null) return;
        }
        _ = opener.HeardAsync(words, HasOpened, Open, window);

        bool HasOpened() { lock (_stateLock) return _hasFiredSpeculativeTarget; }
        void Open(SpeculativeTarget target)
        {
            lock (_stateLock)
            {
                // Whose words they are may only be known by the time the answer is there.
                if (!_isCommandActive || _isCommittingCommand || _isLiveDictating || _hasFiredSpeculativeTarget || IsSomebodyElseTalkingLocked()) return;
                _hasFiredSpeculativeTarget = true;
                SyncEarlybirdGuessGateLocked();
            }
            SpeculativeTargetDetected?.Invoke(target);
        }
    }

    /// <summary>The user has stopped talking, perhaps only for a moment.</summary>
    private void ArrangeEarly(string words)
    {
        if (Arranger is { } arranger && MayBeActedOnEarly(words)) arranger.Paused(words);
    }
}
