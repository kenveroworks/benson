using Benson.Core.Accessibility;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Brain;

/// <summary>
/// "Watch me do this": the user does a task, Benson notes the steps, and the model makes a skill of them. It watches only after the
/// user has asked for it, shows all the time that it does, and the user reads the notes before anything leaves the computer.
/// </summary>
public sealed partial class JarvisOrchestrator
{
    private Showing? _showing;
    /// <summary>What the user said to start it.</summary>
    private string _showingBegan = string.Empty;

    public bool IsBeingShown => Volatile.Read(ref _showing) is not null;

    /// <summary>
    /// The user's words, before anything else reads them: "watch me do this" starts it, and while Benson watches, everything is
    /// an order about the watching or a remark about the task, never a command.
    /// </summary>
    private bool TakesShowing(string said)
    {
        if (Volatile.Read(ref _showing) is { } showing)
        {
            _openMicStillInUse();
            if (ShowingOrders.Read(said, _state.WakeWord) is { } order) TellShowing(order);
            else if (!showing.IsPaused)
            {
                showing.Say(WakeWordMatcher.StripLeadingWakeWord(said, _state.WakeWord) ?? said);
                _state.ShowBarNote("Noted");
            }
            if (_state.Phase == JarvisPhase.Listening) _state.Phase = JarvisPhase.Sleeping;
            return true;
        }
        if (Skills is not { } skills || !ShowingOrders.Starts(said, _state.WakeWord)) return false;
        if (HasRunningTask) StopEverything();
        if (_state.Phase == JarvisPhase.Listening) _state.Phase = JarvisPhase.Sleeping;
        string reply = BeginShowing(said, skills);
        AddToConversation(said, $"Replied: {reply}");
        Tell(reply);
        return true;
    }

    private void Tell(string reply)
    {
        _state.AppendLog($"Jarvis: {reply}");
        _state.ShowReply(reply);
    }

    /// <returns>What Benson says.</returns>
    private string BeginShowing(string said, SkillAssistant skills)
    {
        if (!skills.Store.IsOn) return SkillAssistant.Off;
        if (!_input.SeesHands) return "I can't see your mouse and keyboard on this desktop, so I can't watch. Tell me the steps instead.";
        if (skills.Store.IsFull) return $"You have {SkillStore.MaxSkills} skills, the most I can keep. Delete one first.";
        var showing = new Showing(new ShownTask(new ShownScreen(this), static () => Environment.TickCount64), ShowCount, () => TellShowing(ShowingOrder.Done));
        if (Interlocked.CompareExchange(ref _showing, showing, null) is not null)
        {
            _ = showing.EndAsync();
            return "I'm watching already.";
        }
        _showingBegan = said;
        skills.StopTalking();
        _input.WatchHands(move =>
        {
            // What the user writes to Benson is no part of the task. Asked at once: the bar is gone a moment after Enter.
            if (move.Kind is HandMoveKind.Typed or HandMoveKind.Keys && _overlay.IsTyping) return;
            showing.Take(move);
        });
        _state.Showing = new ShowingSign(0, IsPaused: false);
        _state.Tips.WasUsed(Tip.Watch);
        _state.IsSessionAwake = true;
        _openMicStillInUse();
        _state.AppendLog("Watching the user do a task.");
        _overlay.SyncStatusPillNow();
        return "I'm watching. Do it as you always do, tell me what matters, and say \u201Cdone\u201D at the end.";
    }

    private void ShowCount(int steps)
    {
        // Whoever works for minutes without a word still wants "done" to be heard.
        _openMicStillInUse();
        if (_state.Showing is { } sign && IsBeingShown) _state.Showing = sign with { Steps = steps };
    }

    /// <summary>One of the buttons on the bar, or the same in words.</summary>
    public void TellShowing(ShowingOrder order)
    {
        if (Volatile.Read(ref _showing) is not { } showing) return;
        switch (order)
        {
            case ShowingOrder.Pause or ShowingOrder.GoOn:
                showing.IsPaused = order == ShowingOrder.Pause;
                if (_state.Showing is { } sign) _state.Showing = sign with { IsPaused = showing.IsPaused };
                _overlay.SyncStatusPillNow();
                break;
            case ShowingOrder.Done: _ = Task.Run(FinishShowingAsync); break;
            case ShowingOrder.Drop:
                _ = Task.Run(async () =>
                {
                    if (await EndShowingAsync().ConfigureAwait(false) is not null) Tell("OK, I threw the notes away.");
                });
                break;
            case ShowingOrder.Again:
                _ = Task.Run(async () =>
                {
                    if (await EndShowingAsync().ConfigureAwait(false) is null || Skills is not { } skills) return;
                    BeginShowing(_showingBegan, skills);
                    Tell("OK, from the beginning. I'm watching.");
                });
                break;
        }
    }

    /// <summary>Benson no longer watches. Null when it did not.</summary>
    private async Task<ShownTask?> EndShowingAsync()
    {
        if (Interlocked.Exchange(ref _showing, null) is not { } showing) return null;
        _input.WatchHands(null);
        var shown = await showing.EndAsync().ConfigureAwait(false);
        _state.Showing = null;
        _overlay.SyncStatusPillNow();
        return shown;
    }

    private async Task FinishShowingAsync()
    {
        string began = _showingBegan;
        if (await EndShowingAsync().ConfigureAwait(false) is not { } shown || Skills is not { } skills) return;
        _state.AppendLog($"Watched {shown.Count} steps.");
        if (shown.Count == 0)
        {
            Tell("I didn't see you do anything, so there is nothing to learn.");
            return;
        }
        string notes = shown.InWords();
        bool learns = await RequestConfirmationAsync(new SafetyRisk(
            "This is what I noted. It goes to your AI model, which makes a skill of it. Then the notes are deleted.",
            "Learn this task?", notes, FullPayload: notes, IgnoresGlobalToggle: true) { Goes = "Learn it", Stays = "Throw away" }).ConfigureAwait(false);
        if (!learns)
        {
            Tell("OK, I threw the notes away.");
            return;
        }
        skills.Learn(shown, began);
        _ = Task.Delay(TimeSpan.FromSeconds(SkillAssistant.LessonSeconds + 5)).ContinueWith(_ => skills.DropOldLesson(), TaskScheduler.Default);
        StartUserCommand(SkillAssistant.LearnCommand, fromOpenSession: false, preserveTaintSkipHostSeed: false, address: null);
    }

    private string? WatchingNote(string words) =>
        Skills is { Store.IsOn: true, HasLesson: false } && !IsBeingShown && _input.SeesHands && ShowingOrders.MayStart(words, _state.WakeWord) ? SkillAssistant.WatchNote : null;

    private sealed class ShownScreen(JarvisOrchestrator brain) : IShownScreen
    {
        private const int WordsWaitMs = 1_500;
        private const double WordsReach = 8;

        public RunningAppInfo Front() => brain._ax.GetFrontmostApp();
        public HitTestResult? At(PointD point) => brain._ax.HitTestElement(point);
        public bool IsBenson(int pid) => pid == Environment.ProcessId;

        public bool IsHidden(string? app, string? process, int pid)
        {
            if (brain._state.EnablePrivacyShield && SensitiveSiteGuard.IsBrowser(new(pid, app ?? string.Empty, process ?? string.Empty)))
            {
                try { SensitiveSiteGuard.Shared.Refresh(); } catch (Exception e) when (e is not OutOfMemoryException) { return true; }
            }
            return brain.IsAppProtectedOrPrivacyBlocked(app, process, pid);
        }

        public bool IsPrivateField() => brain._ax.IsSecureInputEnabled();
        public FocusedField? Field() => brain._ax.ReadFocusedField();
        public AddressField? AddressBar(RunningAppInfo app) => IsBrowser(app) ? brain._ax.ReadAddressBar() : null;
        public string Window(RunningAppInfo app) => brain._ax.FocusedWindowHint(app.Pid);
        public string? Address(RunningAppInfo app) => IsBrowser(app) ? SensitiveSiteGuard.Shared.AddressOf(app).Address : null;
        public AccessibilitySnapshot Controls() => brain._ax.CaptureFrontmostSnapshot(ControlList.Most, ControlDepth, brain._state.ExcludedAppNameSet());

        public string? WordsAt(PointD point)
        {
            using var wait = new CancellationTokenSource(WordsWaitMs);
            try
            {
                var found = brain._vision.ExtractOcrTargetsAsync(brain._state.EnablePrivacyShield, accurate: false, wait.Token).WaitAsync(wait.Token).GetAwaiter().GetResult();
                static RectD Around(RectD r) => new(r.X - WordsReach, r.Y - WordsReach, r.Width + 2 * WordsReach, r.Height + 2 * WordsReach);
                return found.Where(t => Around(t.LogicalBounds).Contains(point)).MinBy(static t => t.LogicalBounds.Area)?.Text.Trim();
            }
            catch (Exception e) when (e is not OutOfMemoryException) { return null; }
        }
    }
}
