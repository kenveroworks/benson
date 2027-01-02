using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Browser;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>Saved skills on the real screen: running one, handing the rest of it to the model, and noting what a task did so that it can become one.</summary>
public sealed partial class JarvisOrchestrator
{
    private SkillAssistant? _skills;

    /// <summary>What the user teaches Benson once and gets back by its name. Null for a run in which nobody speaks.</summary>
    public SkillAssistant? Skills
    {
        get => _skills;
        set
        {
            _skills = value;
            if (value is null) return;
            value.Confirm = RequestConfirmationAsync;
            value.ShortcutTriggers = () => [.. (Shortcuts?.All() ?? []).Select(static s => s.Trigger)];
            value.IsInstalledApp = name => _tools.InstalledAppNames().Contains(name.Trim(), StringComparer.OrdinalIgnoreCase);
            SkillEditing = new(value.Store, _tools.DefaultBrowserName, _tools.InstalledApp) { WakeWord = () => _state.WakeWord, ShortcutTriggers = value.ShortcutTriggers };
        }
    }

    /// <summary>For the Skills page of Settings. Null while there are no skills.</summary>
    public SkillEditing? SkillEditing { get; private set; }

    /// <summary>The skill that is playing.</summary>
    private sealed class RunningSkill(RunTracker run, ScreenWatch watch)
    {
        public RunTracker Run => run;
        /// <summary>The same for all its steps, so that each one waits for what the one before it does.</summary>
        public ScreenWatch Watch => watch;
        /// <summary>What is typed first into the terminal that it opens.</summary>
        public (string App, string Text)? Line { get; init; }
        /// <summary>When the user said yes to opening that terminal and running the line.</summary>
        public DateTimeOffset? LineAllowedAt { get; set; }
    }

    /// <summary>The model finishing a skill that stopped on the way, and what it has done since.</summary>
    private sealed class SkillTakeover(Guid task, SkillHandoff handoff)
    {
        public Guid Task => task;
        public SkillHandoff Handoff => handoff;
        public int Typed { get; set; }
        public int Final { get; set; }
        /// <summary>The user has said something since, so what they want now may well repeat a step.</summary>
        public bool UserSteered { get; set; }
    }

    private RunningSkill? _runningSkill;
    private SkillTakeover? _skillTakeover;
    /// <summary>What Benson itself says after `save_skill`, in place of the model's words.</summary>
    private string? _skillReply;
    /// <summary>Until then the bar says which skill was loaded.</summary>
    private long _skillBannerUntil;
    /// <summary>The exact steps of the instant command that is running, where they are known.</summary>
    private readonly List<ActionStep> _instantSteps = [];
    private bool _instantIsUncertain;
    /// <summary>The app whose window the last step put in its place.</summary>
    private string? _lastArrangedApp;

    private RunningSkill? SkillNow { get { lock (_lock) return _runningSkill is { } skill && skill.Run.TaskId == _activeTaskId ? skill : null; } }
    private bool SkillIsRunning => SkillNow is not null;
    private SkillTakeover? TakeoverNow { get { lock (_lock) return _skillTakeover is { } takeover && takeover.Task == _activeTaskId ? takeover : null; } }
    /// <summary>The steps being done come from a saved skill, not from what the user is saying now, so each one that asks asks again.</summary>
    private bool IsDoingSkillSteps => SkillIsRunning || TakeoverNow is not null;

    // ---------------- what the user says about skills ----------------

    /// <summary>
    /// Everything about skills, before any other command. Only the user's own words come here, never text from a page, a
    /// message or the model.
    /// </summary>
    /// <returns>Whether that was all of it.</returns>
    private async Task<bool> AnsweredAboutSkillsAsync(string command, bool fromOpenSession, RunTracker run, CancellationToken ct)
    {
        if (Skills is not { } skills || SkillIsRunning || skills.IsLearning(command)) return false;
        string? app = IsFrontmostProtectedOrPrivacyBlocked(out var front, _state.ExcludedAppNameSet()) ? null : front.AppName;
        bool isHandedOver = false;
        _instantIsTold = false;
        string? reply = await skills.HandleAsync(command, async skill =>
        {
            (string said, isHandedOver) = await RunSavedSkillAsync(skill, command, run, ct).ConfigureAwait(false);
            return said;
        }, fromOpenSession, _state.WakeWord).ConfigureAwait(false);
        if (reply is null) return false;
        ct.ThrowIfCancellationRequested();
        // The model has said and told what there is to say.
        if (isHandedOver) return true;
        run.Local = true;
        run.Outcome ??= TaskRunOutcome.Completed;
        lock (_lock)
        {
            _lastSpeculativePreOpen = null;
            // The next words are an answer, also without the name.
            if (skills.IsWaitingForName || skills.IsBeingAnswered) _lastAssistantInvitedReplyAt = DateTimeOffset.UtcNow;
        }
        // The model reads the answer to a question, so it has to know the question.
        if (!_instantIsTold) AddToConversation(command, reply.Length > 0 ? $"Replied: {reply}" : $"Ran: {InstantSummary(command, app)}");
        if (reply.Length == 0) return true;
        _state.AppendLog($"Jarvis: {reply}");
        _cues.Play(SoundCue.Done);
        _state.ShowReply(reply);
        return true;
    }

    /// <summary>"Then open chess.com", said while describing a skill, is one of its steps and no order.</summary>
    private bool LeavesToSkillTalk(string command) => Skills is { } skills && !SkillIsRunning && skills.LeavesToModel(command, _state.WakeWord);

    /// <summary>What the model is told about skills in this turn. Nothing for words that nobody said.</summary>
    private string? SkillNote(string? words) => words is null ? null : Notes(Notes(Skills?.NoteFor(words), WatchingNote(words)), NotesHint(words));

    /// <summary>`save_skill`: the user described a skill, and the model wrote its steps.</summary>
    private async Task<SingleExecResult> SaveDescribedSkillAsync(ActionStep step)
    {
        bool isTheirs;
        List<string> said;
        lock (_lock)
        {
            isTheirs = _spokenCommand.Length > 0;
            said = WordsThatCountLocked(TimeSpan.MaxValue);
        }
        if (Skills is not { } skills || !isTheirs || IsDoingSkillSteps) return new(false, "not saved: the user did not ask for a skill");
        if (step.Text?.Trim() is "watch" && string.IsNullOrWhiteSpace(step.ArgumentsJson))
        {
            string watching = BeginShowing(said.LastOrDefault() ?? string.Empty, skills);
            lock (_lock) _skillReply = watching;
            return new(true, $"told the user: {watching}");
        }
        var made = await skills.SaveDescribedAsync(step.Target ?? step.Label, step.ArgumentsJson, said, _tools.DefaultBrowserName(), _state.WakeWord, BrowserUrlHelpers.CanonicalAppName).ConfigureAwait(false);
        lock (_lock) _skillReply = made.Reply;
        return new(made.Reply is not null, made.Detail);
    }

    /// <summary>A skill was saved, or could not be: Benson says itself what is in it, so that it never claims more than there is.</summary>
    private string? TakeSkillReply(IReadOnlyList<ActionStep> steps)
    {
        lock (_lock)
        {
            if (_skillReply is not { } reply || _steeringQueue.Count > 0 || steps.Any(static s => s.Op != "save_skill")) return null;
            _skillReply = null;
            if (Skills?.IsWaitingForName == true) _lastAssistantInvitedReplyAt = DateTimeOffset.UtcNow;
            return reply;
        }
    }

    // ---------------- the bar ----------------

    internal const int SkillBannerMs = 900;

    /// <summary>The verb for this step, unless the bar is still saying which skill was loaded.</summary>
    private void ShowStepStatus(ActionStep step)
    {
        if (Environment.TickCount64 < Interlocked.Read(ref _skillBannerUntil)) return;
        Interlocked.Exchange(ref _skillBannerUntil, 0);
        _state.LiveStatusText = OrchestratorHelpers.NarratingStatusLabel(step);
    }

    private void ShowLoaded(BensonSkill skill)
    {
        _state.Phase = JarvisPhase.Acting;
        _state.ShowLoaded(SkillText.BarName(skill.Name));
        Interlocked.Exchange(ref _skillBannerUntil, Environment.TickCount64 + SkillBannerMs);
        _overlay.SyncStatusPillNow();
    }

    // ---------------- running one ----------------

    /// <summary>
    /// Plays a skill's steps back to back, with no model and no screenshot. When a step can't be done that way, the model
    /// finishes the rest and is kept from repeating what is done.
    /// </summary>
    /// <returns>What Benson says at the end, and whether the model took over.</returns>
    private async Task<(string Said, bool IsHandedOver)> RunSavedSkillAsync(BensonSkill saved, string command, RunTracker run, CancellationToken ct)
    {
        var steps = saved.Steps;
        if (steps.Count == 0) return ($"\u201C{saved.Name}\u201D has no steps.", false);
        ShowLoaded(saved);
        _state.AppendLog($"Loaded skill \"{saved.Name}\" ({steps.Count} steps)");

        var front = _ax.GetFrontmostApp();
        _journal.BeginTask(command, front.ProcessName, front.AppName, front.MainWindowHandle);
        (string App, string Text)? line = null;
        for (int i = 0; i < steps.Count && line is null; i++)
            if (SkillRunner.TerminalLine(i, steps) is { } text) line = (steps[i].Target ?? string.Empty, text);
        var watch = new ScreenWatch(_ax, TakePrint, _state.ExcludedAppNameSet, () => ct.IsCancellationRequested || IsInterrupted, ownDrawing: _state.CursorOverlay.RecentAreas);
        var skill = new RunningSkill(run, watch) { Line = line };
        lock (_lock)
        {
            // What it puts side by side stays that way.
            if (steps.Any(static s => s.Op == "arrange_window" || s is { Op: "open_url", Layout: not null })) _windowsArrangedBy = run.TaskId;
            _runningSkill = skill;
        }
        SkillRun played;
        try { played = await new SkillRunner(steps, new LiveSkillStage(this, skill, ct)).RunAsync().ConfigureAwait(false); }
        finally
        {
            lock (_lock) if (ReferenceEquals(_runningSkill, skill)) _runningSkill = null;
        }
        _state.AppendLog(played.Log(saved.Name));
        foreach (var t in played.Timings) _state.AppendLog($"  {t.Step + 1}. \"{t.Text}\": waited {t.WaitMs} ms, did it in {t.ActMs} ms");

        var (kind, at, why) = played.End;
        string Stopped() => $"\u201C{saved.Name}\u201D stopped at step {at + 1}: {why.TrimEnd('.')}.";
        // What the skill did can be taken back with "undo all of that", like any other task.
        void OfferUndo()
        {
            if (_journal.FinishTask() is { } undo) _state.ShowUndoChip(undo);
        }
        // Steps never wait for the bar, but a very short skill leaves it up long enough to be read.
        long left = Interlocked.Exchange(ref _skillBannerUntil, 0) - Environment.TickCount64;
        if (kind == SkillEndKind.Finished && left > 0) await Task.Delay((int)Math.Min(left, SkillBannerMs), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!IsActiveTask(run.TaskId)) return (string.Empty, false);

        switch (kind)
        {
            case SkillEndKind.Finished:
                OfferUndo();
                run.Outcome = TaskRunOutcome.Completed;
                Skills?.Store.RecordSuccess(saved.Id);
                Skills?.Recorder.SkillRan(saved, command);
                TellInConversation(command, $"Ran: saved skill \"{saved.Name}\" ({steps.Count} steps)");
                return (played.NotSeen is { } missing ? $"Done, but I don't see \u201C{SkillText.Short(missing, 40)}\u201D." : string.Empty, false);
            case SkillEndKind.Cancelled or SkillEndKind.Declined:
                OfferUndo();
                run.Outcome = kind == SkillEndKind.Declined ? TaskRunOutcome.Declined : TaskRunOutcome.Stopped;
                AddToConversation(command, $"Ran: saved skill \"{saved.Name}\", stopped at step {at + 1}{(kind == SkillEndKind.Declined ? " because the user said no" : string.Empty)}");
                return (string.Empty, false);
            case SkillEndKind.Blocked:
                OfferUndo();
                (run.Outcome, run.Detail) = (TaskRunOutcome.Blocked, why);
                return (Stopped(), false);
        }

        // A step that always needs a look is no fault of the skill.
        if (steps[at].Op != "look" && !HasPendingSteering()) Skills?.Store.RecordFailure(saved.Id);
        _state.AppendLog($"Skill \"{saved.Name}\" needs a look at step {at + 1}: {why}");
        if (ResolveProviderRoute() is null)
        {
            OfferUndo();
            (run.Outcome, run.Detail) = (TaskRunOutcome.Stopped, why);
            return (Stopped(), false);
        }
        var handoff = new SkillHandoff(saved.Name, steps, at, why, saved.Commands, kind == SkillEndKind.Unsure, command);
        var takeover = new SkillTakeover(run.TaskId, handoff);
        lock (_lock) _skillTakeover = takeover;
        try
        {
            await RunCommandPipelineAsync(run.TaskId, handoff.PlannerCommand, fromOpenSession: false, matchingDraft: null, skipTier0: false,
                shouldSettleScroll: false, address: null, startedNameCheck: null, run, ct, handoff: handoff).ConfigureAwait(false);
        }
        finally
        {
            lock (_lock) if (ReferenceEquals(_skillTakeover, takeover)) _skillTakeover = null;
        }
        return (string.Empty, true);
    }

    /// <summary>The real screen, for <see cref="SkillRunner"/>. Each step goes the way of any other, so SafetyGate and the confirm card apply as they do to any command.</summary>
    private sealed class LiveSkillStage(JarvisOrchestrator brain, RunningSkill skill, CancellationToken ct) : ISkillStage
    {
        private RunningAppInfo Front => brain._ax.GetFrontmostApp();
        private static bool IsBrowser(RunningAppInfo app) => SafetyGate.IsBrowserApp(app.AppName) || SafetyGate.IsBrowserApp(app.ProcessName);

        public long NowMs => Environment.TickCount64;
        // The system knows best which window belongs to an app that goes by another name in its title.
        public bool IsInFront(string app) =>
            Front is var front && (SkillRunner.IsSameApp(app, front.AppName, front.ProcessName) || brain._tools.PresenceOf(app) == AppPresence.InFront);

        public SkillInterruption? Interruption() =>
            ct.IsCancellationRequested || !brain.IsActiveTask(skill.Run.TaskId) ? SkillInterruption.Cancelled
            : brain.HasPendingSteering() ? SkillInterruption.NewWords
            : brain.IsPausedByUser ? SkillInterruption.Paused : null;

        public async Task<bool> WaitForResumeAsync()
        {
            if (!await brain.WaitWhilePausedAsync(ct).ConfigureAwait(false)) return false;
            lock (brain._lock) brain._justResumedFromPause = false;
            brain._state.Phase = JarvisPhase.Acting;
            return true;
        }

        /// <summary>A password or another private text: the user types it and says "continue".</summary>
        public async Task<bool> WaitForPrivateTypingAsync()
        {
            if (!brain.IsActiveTask(skill.Run.TaskId)) return false;
            brain.PauseForUserTakeover();
            brain._cues.Play(SoundCue.Confirm);
            brain._state.ShowReply("Type the private part yourself, then say \u201Ccontinue\u201D.", 20);
            bool resumed = await WaitForResumeAsync().ConfigureAwait(false);
            brain._state.DismissReply();
            return resumed;
        }

        public Task<SkillSighting> FindAsync(SkillTarget target) => brain.FindForSkillAsync(skill, target, ct);
        public Task<bool> WaitForChangeAsync(int atMostMs) => skill.Watch.ChangesWithinAsync(atMostMs, ct);
        public Task SettleAsync(string before) => skill.Watch.EffectAsync(null, ct);

        public Task<bool> HasWindowAsync(string app)
        {
            var front = Front;
            return Task.FromResult(front.MainWindowHandle != IntPtr.Zero &&
                (IsInFront(app) || (SafetyGate.IsBrowserApp(app) && IsBrowser(front))));
        }

        public Task<string?> PageHostAsync() => Task.Run(() =>
            Front is var front && IsBrowser(front) ? SensitiveSites.HostOfAddress(SensitiveSiteGuard.Shared.AddressOf(front).Address) : null, ct);

        public Task<bool?> PageLoadedAsync() => Task.Run(bool? () =>
        {
            if (!IsBrowser(Front)) return null;
            skill.Watch.EnsureFresh(FreshMs);
            var now = skill.Watch.Now;
            return now.IsPageLoading ? false : now.PageFrame is null ? null : true;
        }, ct);

        public Task<bool> HasTextFocusAsync() => Task.Run(brain._ax.IsFocusedElementTextInput, ct);

        public Task<bool> TerminalIsBusyAsync() => Task.Run(() => Front is var front && SafetyGate.IsTerminalOrScriptingApp(front.AppName, front.ProcessName) &&
            TerminalInputPolicy.ForegroundProgram(brain._ax.FocusedWindowHint(front.Pid)).Kind is TerminalProgramKind.Assistant or TerminalProgramKind.Interpreter, ct);

        public Task<bool> IsVisibleAsync(string text) => brain.SeesWordsAsync(skill.Watch, text, 1, ct);
        public void AllowSite(string host) { lock (brain._lock) brain._allowedWebHosts.Add(host); }
        public Task<SkillOutcome> PerformAsync(ActionStep action) => brain.PerformForSkillAsync(skill, action, ct);
        public Task<SkillOutcome> SayAsync(string command) => brain.SayForSkillAsync(skill, command, ct);
    }

    private async Task<SkillSighting> FindForSkillAsync(RunningSkill skill, SkillTarget target, CancellationToken ct)
    {
        var look = await Task.Run(() => ReadForModel(skill.Watch, _ax.GetFrontmostApp(), _state.ExcludedAppNameSet()), ct).ConfigureAwait(false);
        skill.Watch.Show(look.Desktop, look.FurtherDown, ControlList.Most, Environment.TickCount64 - look.At);
        var seen = SkillTargetFinder.Find(target, look.Desktop.Nodes);
        // Apps that draw their own buttons name nothing: read the screen, for steps that were found that way before.
        if (seen is not SkillSighting.Missing || target is not { Role: "text", Label: { } label }) return seen;
        var hit = await _vision.FindTextOnScreenAsync(label, _state.EnablePrivacyShield, ct: ct).ConfigureAwait(false);
        return hit is not null && SkillTargetFinder.Plain(hit.LabelText) == SkillTargetFinder.Plain(label) ? new SkillSighting.OnScreen(hit.LabelText) : seen;
    }

    /// <summary>One step, exactly like a planned one: it is judged by SafetyGate, and shows the confirm card.</summary>
    private async Task<SkillOutcome> PerformForSkillAsync(RunningSkill skill, ActionStep action, CancellationToken ct)
    {
        if (!IsActiveTask(skill.Run.TaskId)) return SkillOutcome.Interrupted;
        var steps = new StepRun(skill.Watch, skill.Run, null, ModelCoordinateSpace.Pixels, string.Empty, string.Empty);
        await TakeRestAsync(steps, [action], ct).ConfigureAwait(false);
        if (steps.BlockedFor is { } reason) return new(SkillOutcomeKind.Blocked, reason);
        // A no in the middle of a skill ends the skill.
        if (steps.SaidNoTo is { } no)
        {
            string reply = DeclinedStep.Reply(isMessage: no.Message is not null);
            skill.Run.Detail = no.Summary;
            _state.AppendLog($"Jarvis: {reply}");
            _state.ShowReply(reply, 2.0, speak: false);
            return new(SkillOutcomeKind.Declined);
        }
        // What they said instead is waiting to be read.
        if (steps.End == StepEnd.Interrupted || steps.WantsSomethingElse || steps.AnsweredInWords) return SkillOutcome.Interrupted;
        if (steps.Story is not [.., var last]) return steps.End == StepEnd.Aborted ? new(SkillOutcomeKind.Blocked, "it is not allowed") : SkillOutcome.Interrupted;
        if (last.Ok) return SkillOutcome.Done;
        return last.Detail == PasswordFieldResult ? new(SkillOutcomeKind.PrivateField) : SkillOutcome.Failed(action.Op, last.Detail);
    }

    /// <summary>A built-in command in the user's words ("next tab").</summary>
    private async Task<SkillOutcome> SayForSkillAsync(RunningSkill skill, string command, CancellationToken ct)
    {
        if (!IsActiveTask(skill.Run.TaskId)) return SkillOutcome.Interrupted;
        _instantDidNothing = _instantIsUncertain = false;
        ShowStepStatus(new ActionStep { Op = "hotkey" });
        bool ran = await TryLocalFastPathAsync(command, fromOpenSession: false, runShortcut: null, ct).ConfigureAwait(false);
        if (_instantDidNothing)
            return _ax.IsSecureInputEnabled() ? new(SkillOutcomeKind.PrivateField)
                : new(SkillOutcomeKind.Blocked, SensitiveSiteGuard.Shared.RefusalForFrontmostApp() ?? "the app in front is hidden from Benson");
        if (!IsActiveTask(skill.Run.TaskId)) return SkillOutcome.Interrupted;
        if (_instantIsUncertain) return new(SkillOutcomeKind.Unsure, PressCheck.UncertainNote);
        return ran ? SkillOutcome.Done : new(SkillOutcomeKind.NotDone, $"\u201C{SkillText.Short(command, 40)}\u201D needs a look at the screen");
    }

    // ---------------- one question for a terminal and what runs in it ----------------

    /// <summary>
    /// A skill opens a terminal and types a line there: the card for opening it shows the line too, and a yes to that is a yes
    /// to typing it.
    /// </summary>
    private SafetyOutboundContext WithSkillLine(SafetyOutboundContext outbound, ActionStep step, RunningAppInfo front)
    {
        if (SkillNow is not { Line: { } line } skill) return outbound;
        if (step.Op == "open_app") return SkillRunner.IsSameApp(line.App, step.Target) ? outbound with { RunsNext = line.Text } : outbound;
        if (step.Op != "type_text" || skill.LineAllowedAt is not { } at || DateTimeOffset.UtcNow - at >= TimeSpan.FromSeconds(60) ||
            line.Text != (step.Text ?? string.Empty).Trim() || !SkillRunner.IsSameApp(line.App, front.AppName, front.ProcessName) ||
            TerminalInputPolicy.ForegroundProgram(outbound.WindowTitle).Kind is not (TerminalProgramKind.Shell or TerminalProgramKind.Unknown)) return outbound;
        // The Enter after it belongs to the same yes.
        lock (_lock) _allowedTerminalText = (line.Text, UnsentKey(front), DateTimeOffset.UtcNow);
        return outbound with { TypesAllowedText = true };
    }

    /// <summary>The user said yes to opening the terminal, on a card that showed what runs in it.</summary>
    private void NoteAllowedSkillLine(ActionStep step)
    {
        if (step.Op == "open_app" && SkillNow is { Line: { } line } skill && SkillRunner.IsSameApp(line.App, step.Target)) skill.LineAllowedAt = DateTimeOffset.UtcNow;
    }

    // ---------------- noting what a task does ----------------

    /// <summary>What a step is about to act on. Noted before it acts, because the screen may be different afterwards.</summary>
    private SkillStepBuilder.Context? NoteBeforeStep(StepRun run, StepTarget target, HitTestResult? hit)
    {
        // A running skill's steps are known already.
        if (Skills is null || SkillIsRunning) return null;
        var context = new SkillStepBuilder.Context { App = _ax.GetFrontmostApp().AppName };
        var elements = run.Watch.Now.Nodes;
        // Found by reading the screen, so a replay may do the same.
        if (target.InPicture is { } text) return context with { Label = text.LabelText, Role = "text" };
        if ((target.Control ?? (target.At is { } at ? ScreenWatch.ControlAt(run.Watch.Now, at) : null)) is { } node)
        {
            context = context with { Role = node.Role };
            if (!string.IsNullOrWhiteSpace(node.Title) && node.Title != "(unlabeled)")
            {
                if (SkillTargetFinder.Find(new SkillTarget(node.Title, node.Role), elements) is not SkillSighting.Several) return context with { Label = node.Title };
                string? near = SkillTargetFinder.Neighbour(node, elements);
                return context with { Label = node.Title, Near = near, IsAmbiguous = near is null };
            }
        }
        return hit is { IsContainer: false, Title.Length: > 0 } ? context with { Label = hit.Title, Role = string.IsNullOrEmpty(hit.Role) ? context.Role : hit.Role } : context;
    }

    /// <summary>One step worked: noted in the form that a skill repeats.</summary>
    private void NoteSkillStep(ActionStep step, SingleExecResult res, SkillStepBuilder.Context before)
    {
        if (TakeoverNow is { } takeover)
        {
            if (step.Op is "type_text" or "ax_set_value" or "replace_selection") takeover.Typed++;
            if (SkillHandoff.IsFinal(step.Op, before.Label ?? step.Label ?? step.Target, step.Key, step.Keys)) takeover.Final++;
        }
        var context = before with { Detail = res.Output };
        switch (step.Op)
        {
            // The app a window step names may not have been in front before it.
            case "arrange_window": context = context with { App = _lastArrangedApp ?? context.App }; break;
            case "open_url" when SkillRunner.Host(step.Url ?? step.Target) is { } host:
                lock (_lock) context = context with { SiteWasAsked = SafetyGate.HostMatchesAllowed(host, _allowedWebHosts) };
                break;
            case "type_text": context = context with { HadTextFocus = _ax.IsFocusedElementTextInput() }; break;
        }
        Skills?.Recorder.Record(step, context);
    }

    /// <summary>An app, a site or a window that the user named was opened before the model started.</summary>
    private void NoteOpened(SpeculativeTarget target) => Skills?.Recorder.Record(target.Kind switch
    {
        SpeculativeTargetKind.App => new ActionStep { Op = "open_app", Target = target.Value },
        SpeculativeTargetKind.Url => new ActionStep { Op = "open_url", Url = target.Value },
        _ => new ActionStep { Op = "focus_window", Target = target.Value }
    }, new() { SiteWasAsked = true });

    /// <summary>While the model finishes a skill: why this step is left out, because the skill already did it.</summary>
    private string? RepeatsSkillStep(StepRun run, ActionStep step, StepTarget target)
    {
        if (TakeoverNow is not { UserSteered: false } takeover) return null;
        string title = (target.Control ?? (target.At is { } at ? ScreenWatch.ControlAt(run.Watch.Now, at) : null))?.Title ?? target.InPicture?.LabelText ?? string.Empty;
        return takeover.Handoff.Refusal(step, title, takeover.Typed, takeover.Final);
    }

    /// <summary>An instant command ran. It is a step of whatever the user is doing.</summary>
    private void NoteInstant(string command, string? reply, string? app) => Skills?.Recorder.NoteInstant(command, reply ?? string.Empty, [.. _instantSteps], app);
}
