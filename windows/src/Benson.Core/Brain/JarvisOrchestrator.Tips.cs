using System.Diagnostics;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Brain;

public sealed partial class JarvisOrchestrator
{
    /// <summary>What the browser in front shows, for the tip about the background and for where a message goes. Null while it does not tell.</summary>
    internal Func<RunningAppInfo, string?> PageIn { get; set; } = static browser => SensitiveSiteGuard.Shared.AddressOf(browser) is { Known: true } page ? page.Address : null;

    internal Func<long, double> SecondsSince { get; set; } = static began => Stopwatch.GetElapsedTime(began).TotalSeconds;

    /// <summary>Where the task has got to, for as long as there is a tip that asks about it.</summary>
    /// <param name="address">Empty where the browser has not told it by itself.</param>
    private void NoteOnTheWay(RunTracker run, AccessibilitySnapshot desktop, string address)
    {
        if (!HasBackgroundBrowser || desktop.IsPrivacyBlocked || !_state.Tips.MayShow(Tip.Background, DateTimeOffset.UtcNow)) return;
        if (!SafetyGate.IsBrowserApp(desktop.AppName)) run.Trail.SawAnApp();
        else if (address.Length > 0) run.Trail.Saw(address);
        // Asking the browser takes a while, and nothing waits for it.
        else _ = Task.Run(() => run.Trail.Saw(PageIn(_ax.GetFrontmostApp())));
    }

    /// <summary>Whoever has waited this long has time to read a line.</summary>
    internal TimeSpan TimeForAnIdea { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Files can be dropped on the bar.</summary>
    internal bool TakesFiles { get; set; } = !OperatingSystem.IsLinux();

    /// <summary>One line about something else that Benson can do, while the user waits for this task. Rarely: see <see cref="Tips"/>.</summary>
    private async Task ShowIdeaAsync(RunTracker run, CancellationToken ct)
    {
        try { await Task.Delay(TimeForAnIdea, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        // Nobody may be there for what started by itself.
        bool isTheirs() { lock (_lock) return _activeRun == run && run.Watched is null && _spokenCommand.Length > 0; }
        if (!isTheirs() || _state is not { ShowsTips: true, HasCompletedOnboarding: true, IsMuted: false, PausedByUserTakeover: false, QuestionOnScreen: null, Showing: null, Notes: null, Live: null } ||
            _guide.IsActive || !string.IsNullOrWhiteSpace(_state.ReplyCardText)) return;
        var now = DateTimeOffset.UtcNow;
        // In a call the others may be looking at the screen, and it is not the time to read.
        if (_state.Tips.Idea(PossibleIdeas(), now) is not { } idea || _isInCall?.Invoke() == true || !isTheirs()) return;
        _state.Tips.WasShown(idea, now);
        _state.Idea = idea;
        // The task may have ended in between.
        if (!isTheirs()) _state.Idea = null;
        else _state.AppendLog($"Tip: {idea}");
    }

    /// <summary>Only what works here, and what is there already needs no telling.</summary>
    private HashSet<Tip> PossibleIdeas()
    {
        var ideas = new HashSet<Tip> { Tip.Guide, Tip.Wait };
        void Add(Tip tip, bool works, bool isKnown = false)
        {
            if (isKnown) _state.Tips.WasUsed(tip);
            else if (works) ideas.Add(tip);
        }
        Add(Tip.Ramble, CanTakeNotes);
        Add(Tip.Drop, TakesFiles);
        Add(Tip.ToDo, ToDos is not null, ToDos?.Tasks.Count > 0);
        Add(Tip.Watch, Skills?.Store is { IsOn: true, IsFull: false } && _input.SeesHands);
        Add(Tip.Image, Images?.Model is not null);
        Add(Tip.MiniApp, HasMiniApps && SideRoute(ModelTier.Fast) is not null);
        Add(Tip.Schedule, true, Scheduler.Items.Count > 0);
        Add(Tip.Phone, _state.PhoneSetting is not null, _state.PhoneSetting?.IsOn() == true);
        return ideas;
    }

    /// <summary>
    /// The same thing was done a few times now, so Benson asks once whether it should be a skill. Only when nothing else is
    /// being said. False when nothing was asked.
    /// </summary>
    /// <param name="noteReply">The answer needs no wake word.</param>
    private bool OfferSkill(RunTracker run, Action<string> noteReply)
    {
        // Nobody may be there for what started by itself.
        lock (_lock) if (_spokenCommand.Length == 0 || _activeRun?.Watched is not null) return false;
        bool canAsk = string.IsNullOrEmpty(_state.ReplyText) && _state.Drawings.Count == 0 && run.StartedToWatch.Count == 0;
        if (Skills?.Suggestion(canAsk) is not { } offer) return false;
        _state.AppendLog($"Skill offered: {offer}");
        noteReply(offer);
        _state.ShowReply(offer, 20.0);
        return true;
    }

    /// <summary>After what the user was told at the end. Beside a drawing there is no room for a hint, and a question comes first.</summary>
    private void OfferTipAfter(RunTracker run) => OfferTip(HowTaskEnded.Done, SecondsSince(run.Began),
        wasOnTheWeb: HasBackgroundBrowser && run.HasRoomForATip && run.Trail.IsAllThereWas);

    /// <summary>A hint about something that would have helped with the task that has just ended. Rarely: see <see cref="Tips"/>.</summary>
    private void OfferTip(HowTaskEnded how, double seconds = 0, bool wasOnTheWeb = false)
    {
        if (how == HowTaskEnded.Stuck) Away.GotStuck();
        // Nobody may be there for what started by itself.
        lock (_lock) if (_spokenCommand.Length == 0 || _activeRun?.Watched is not null) return;
        bool isOnFast = _state.ReasoningEffort.ToSimpleEffort() == SimpleEffortLevel.Fast;
        if (_state.Tips.After(new TaskEnd(how, isOnFast, seconds, wasOnTheWeb), DateTimeOffset.UtcNow) is not { } tip || !_state.Show(tip)) return;
        _state.Tips.WasShown(tip, DateTimeOffset.UtcNow);
        _state.AppendLog($"Tip: {tip}");
    }
}
