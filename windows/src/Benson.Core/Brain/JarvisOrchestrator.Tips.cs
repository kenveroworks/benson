using System.Diagnostics;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Brain;

public sealed partial class JarvisOrchestrator
{
    /// <summary>What the browser in front shows. Only for the tip about the background.</summary>
    internal Func<RunningAppInfo, string?> PageIn { get; set; } = static browser => SensitiveSiteGuard.Shared.AddressOf(browser).Address;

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
        // Nobody may be there for what started by itself.
        lock (_lock) if (_spokenCommand.Length == 0 || _activeRun?.Watched is not null) return;
        bool isOnFast = _state.ReasoningEffort.ToSimpleEffort() == SimpleEffortLevel.Fast;
        if (_state.Tips.After(new TaskEnd(how, isOnFast, seconds, wasOnTheWeb), DateTimeOffset.UtcNow) is not { } tip || !_state.Show(tip)) return;
        _state.Tips.WasShown(tip, DateTimeOffset.UtcNow);
        _state.AppendLog($"Tip: {tip}");
    }
}
