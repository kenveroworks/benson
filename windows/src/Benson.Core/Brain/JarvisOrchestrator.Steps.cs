using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Benson.Core.Accessibility;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Browser;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.Vision;

namespace Benson.Core.Brain;

/// <summary>
/// Takes the steps of one reply, in order. A step waits for what it needs and never for a fixed time. Its control is
/// found again right before the press, and only then is it judged, so that a question to the user is about what will
/// really be pressed.
/// </summary>
public sealed partial class JarvisOrchestrator
{
    /// <summary>An opened list may take this long to show its options.</summary>
    private const int OptionsMs = 1500;
    /// <summary>A reading older than this is renewed before a step, so that what changed on its own is not taken for its work.</summary>
    private const int StaleMs = 800;
    /// <summary>The user is asked this often about one step. After that the model looks again.</summary>
    private const int MaxQuestionsPerStep = 3;

    private enum StepEnd
    {
        Next,
        /// <summary>The step failed or was refused, so the ones after it are not taken.</summary>
        Stop,
        /// <summary>It needs a question to the user, which waits until the whole reply is there.</summary>
        Ask,
        /// <summary>The user took over or said something, so the step was left alone.</summary>
        Interrupted,
        /// <summary>The task is over: blocked.</summary>
        Aborted
    }

    /// <summary>One reply being carried out: the screen it was written for, and what its steps did so far.</summary>
    private sealed class StepRun(ScreenWatch watch, RunTracker tracker, CapturedFrame? frame, ModelCoordinateSpace coordSpace, string command, string browserUrl)
    {
        public ScreenWatch Watch => watch;
        public RunTracker Tracker => tracker;
        public CapturedFrame? Frame => frame;
        public ModelCoordinateSpace CoordSpace => coordSpace;
        public string Command => command;
        public string BrowserUrl => browserUrl;
        /// <summary>Text that was read from the picture and went to the model with it.</summary>
        public IReadOnlyList<OcrTextTarget> PictureTexts { get; init; } = [];
        /// <summary>The windows as they lay on each other in that picture.</summary>
        public IReadOnlyList<WindowOnScreen> Windows { get; init; } = [];
        /// <summary>Those of the whole task, also in pictures of another size.</summary>
        public GivenPoints Points { get; init; } = new();
        private IReadOnlyCollection<PointD>? _middles;

        /// <summary>The step with its points in the pixels of the picture that the model has now.</summary>
        public ActionStep InThisPicture(ActionStep step) =>
            (step.X ?? step.EndX) is not null && PixelsOf(frame, coordSpace) is { Width: > 0 } picture
                ? Points.InThisPicture(step, picture, _middles ??= [.. watch.Seen.Nodes.Select(n => frame!.ToImagePoint(n.Center.X, n.Center.Y))]) : step;

        /// <summary>A place on screen in words for the model, which may take it up later.</summary>
        public string PlaceInWords(PointD at)
        {
            if (PixelsOf(frame, coordSpace) is { Width: > 0 } picture) Points.Add(frame!.ToImagePoint(at.X, at.Y), picture);
            return OrchestratorHelpers.TellPoint(frame, at, coordSpace);
        }

        /// <summary>Windows that began to move before the first step, by the names of their apps, and that no step has asked for yet.</summary>
        public ConcurrentDictionary<string, (WindowTileLayout Layout, MovingWindow Move)> SaidFirst { get; } = new();

        /// <summary>One line for each step, for the model's next look.</summary>
        public List<string> Results { get; } = [];
        public List<StepOutcome> Story { get; } = [];
        /// <summary>The step before this one. A pause does nothing, so it is not counted.</summary>
        public StepOutcome? Before => Story.LastOrDefault(s => !WaitPolicy.OnlyWaits(s.Step.Op));
        /// <summary>How many steps of the reply are dealt with.</summary>
        public int Taken { get; private set; }
        public int Executed { get; private set; }
        public bool Failed { get; private set; }
        /// <summary>Nothing more is taken from the stream.</summary>
        public bool Halted { get; set; }
        public StepEnd End { get; set; }
        /// <summary>The user answered a question about a message with what to change in it.</summary>
        public bool AnsweredInWords { get; set; }
        /// <summary>They have written the message anew on its card. Their words are the result of the step.</summary>
        public bool WasEdited { get; set; }
        /// <summary>The user answered a card with something else to do. The step on it is left out, with the ones behind it.</summary>
        public bool WantsSomethingElse { get; set; }
        /// <summary>What the user said no to. The step is left out, with the ones behind it.</summary>
        public SafetyRisk? SaidNoTo { get; set; }
        /// <summary>Why a step of a saved skill is never allowed. The skill stops there, and says so itself.</summary>
        public string? BlockedFor { get; set; }
        /// <summary>A message that was typed went out.</summary>
        public bool SentMessage { get; set; }

        public bool TouchedScreen { get; set; }
        /// <summary>Everything it did on screen was to open an app or a page.</summary>
        public bool OnlyWentSomewhere { get; private set; } = true;
        public bool ChangedSomething { get; private set; }
        public bool RanInfo { get; private set; }
        /// <summary>The last step that touched the screen was a click or press.</summary>
        public bool EndedWithPress { get; private set; }
        public PointD? LastClick { get; private set; }
        public RectD? Zoom { get; private set; }
        public int? HistorySeconds { get; private set; }
        /// <summary>The last step began a command that has not ended yet.</summary>
        public bool IsUnfinished { get; private set; }
        /// <summary>A pause was for the end of a command. How that ended is still to be told.</summary>
        public bool AwaitedCommand { get; set; }
        /// <summary>An app was opened, and its window is to be made large once it is there.</summary>
        public bool FillNewWindow { get; set; }

        /// <summary>Text that a field was seen to hold after it was typed, until another step may have used it.</summary>
        public (AXNodeSnapshot Field, string Text)? Typed { get; set; }
        /// <summary>The same once a press or Enter has used it. The field has to give it away before it takes more.</summary>
        public (AXNodeSnapshot Field, string Text, bool ByPress)? Handed { get; set; }
        /// <summary>The last step wrote into a field that needs Enter, and pressed it too.</summary>
        public bool Entered { get; set; }

        /// <summary>The app that was in front before the last press, until another kind of step is taken.</summary>
        public RunningAppInfo? BeforePress { get; set; }

        /// <summary>One of its steps has drawn something.</summary>
        public bool HasDrawn { get; set; }

        /// <summary>The drop-down that an option was chosen from last.</summary>
        public AXNodeSnapshot? ChosenFrom { get; set; }

        /// <summary>What the last step that touched the screen acted on.</summary>
        public AXNodeSnapshot? Last { get; set; }
        /// <summary>This reply went to a cell of a sheet, and since then it only typed and moved on from cell to cell.</summary>
        public bool IsInCells { get; private set; }
        /// <summary>The first step behind this one that is not the same again, once the reply has got that far. Null at its end.</summary>
        public Func<ActionStep, CancellationToken, Task<ActionStep?>>? NextOther { get; set; }
        /// <summary>A press that was left out because its goal was there already, in words for the model.</summary>
        public string? LeftOut { get; set; }

        /// <summary>
        /// The window in front came by a name that fits others as well. The model has to see which one it is, or a message could
        /// go to the wrong chat.
        /// </summary>
        public bool IsWindowUnclear { get; private set; }

        /// <summary>The last step stopped at a control that had not come. It may still come while the model is asked.</summary>
        public bool MayGoOn { get; private set; }
        /// <summary>The model has the screen in front of it for this step, and not only an idea of what will be there.</summary>
        public bool IsFirst => Taken == 0 && !_goesOn;
        private bool _goesOn;

        /// <summary>The control is there after all, so its step and those behind it are taken as if nothing had been wrong.</summary>
        public void GoOn()
        {
            Taken--;
            Story.RemoveAt(Story.Count - 1);
            Results.RemoveRange(Story.Count, Results.Count - Story.Count);
            Failed = MayGoOn = false;
            _goesOn = true;
            End = StepEnd.Next;
        }

        public bool WasShown(string name) => watch.WasShown(name) || PictureTexts.Any(t => NameMatching.Fit(name, t.Text) == NameFit.Same);

        /// <summary>A step failed, and none of those before it did anything on screen either.</summary>
        public bool GotNowhere => Failed && !Story.Any(s => s.Ok && TouchesScreen(s.Step.Op));

        public StepEnd Fail(ActionStep step, string why, bool mayStillCome = false)
        {
            Taken++;
            Failed |= !AnsweredInWords;
            MayGoOn = mayStillCome;
            Tell(step, false, why);
            return End = StepEnd.Stop;
        }

        public void Tell(ActionStep step, bool ok, string detail)
        {
            Results.Add(BatchExecutionPolicy.ResultLine(step.Op, detail, failed: !ok));
            Story.Add(new StepOutcome(step, ok, detail));
        }

        /// <summary>What the step should have brought has come, or has not.</summary>
        public void Confirm(ActionStep step, bool ok, string detail)
        {
            Failed |= !ok;
            Results[^1] = BatchExecutionPolicy.ResultLine(step.Op, detail, failed: !ok);
            Story[^1] = new StepOutcome(step, ok, detail);
        }

        public void Took(ActionStep step, SingleExecResult res)
        {
            Taken++;
            Executed++;
            Failed |= !res.Ok;
            IsUnfinished = res.IsUnfinished;
            Tell(step, res.Ok, res.Output);
            if (OrchestratorHelpers.InfoGatheringOps.Contains(step.Op)) RanInfo = true;
            if (GoesToAWindow(step.Op)) IsWindowUnclear = res.IsUnclear;
            if (TouchesScreen(step.Op))
            {
                IsInCells = res.IsInCells || (IsInCells && StaysInCells(step));
                TouchedScreen = true;
                OnlyWentSomewhere &= step.Op is "open_app" or "open_url";
                EndedWithPress = PressesSomething(step.Op);
                ChangedSomething |= res.Ok;
            }
            if (res.LastClickLogical is { } click) LastClick = click;
            if (res.ZoomRect is { } zoom) Zoom = Zoom?.Union(zoom) ?? zoom;
            if (res.ScreenHistorySeconds is { } seconds) HistorySeconds = seconds;
        }
    }

    /// <summary>What a step acts on, as it is on screen right now.</summary>
    private sealed record StepTarget
    {
        public static readonly StepTarget None = new();
        public AXNodeSnapshot? Control { get; init; }
        /// <summary>The control itself is meant and not a point on it, so the app can be asked to press it.</summary>
        public bool ByName { get; init; }
        /// <summary>Where the pointer goes.</summary>
        public PointD? At { get; init; }
        public PointD? EndAt { get; init; }
        /// <summary>Read from the picture, because the app does not list the control.</summary>
        public OcrHit? InPicture { get; init; }
        /// <summary>The control is the first cell of these, and all of them are meant.</summary>
        public CellRange? Cells { get; init; }
        /// <summary>Why there is nothing to act on, in words for the model.</summary>
        public string? Problem { get; init; }
        public bool MayStillCome { get; init; }
        /// <summary>What the app says is there, on top of everything else.</summary>
        public HitTestResult? OnTop { get; init; }

        public static StepTarget Missing(string? problem) => new() { Problem = problem ?? "not found" };

        public static StepTarget Of(FoundControl found) =>
            found.Node is { } node ? new StepTarget { Control = node, At = node.Center, ByName = true, Cells = found.Cells }
            : found.InPicture is { } hit ? new StepTarget { InPicture = hit, At = hit.Center }
            : Missing(found.Problem) with { MayStillCome = found.MayStillCome };
    }

    /// <param name="Names">Every name of what the step would touch: the model's, the app's, and the one under the pointer.</param>
    /// <param name="SendsUnasked">It sends a message, and the user has switched the questions off.</param>
    private sealed record Verdict(SafetyRisk? Risk, RectD? Place, string?[] Names, HitTestResult? OnTop = null, bool SendsUnasked = false);

    // ---------------- kinds of steps ----------------

    private static bool PressesSomething(string op) => op is "press" or "ax_press" or "ocr_click" or "click" or "double_click" or "right_click" or "ax_menu";

    private static bool TouchesScreen(string op) => IsScreenMutatingOp(op) || op == "ocr_click";

    /// <summary>A button, a command of a menu, or something that the app gives no name for.</summary>
    private static bool MayChooseTool(ActionStep step, AXNodeSnapshot? pressed) =>
        !Types(step.Op) && pressed is not { IsOnSlide: true } && (step.Op == "ax_menu" || TargetResolver.NormalizedRole(pressed?.Role ?? string.Empty) is not ("listitem" or "treeitem" or "tab" or "tabitem"));

    private static bool Types(string op) => op is "type_text" or "replace_selection" or "ax_set_value";

    /// <summary>Steps that have nothing to do with what is on screen, so they need not wait for the step before them.</summary>
    private static bool NeedsTheScreen(string op) => TouchesScreen(op) || op is "read_text" or "copy_text" or "wait_for";

    /// <summary>Keys that move or edit inside what has the keyboard. The app takes the next key after them in order, so nothing is waited for.</summary>
    private static bool StaysInPlace(ActionStep step) =>
        SafetyGate.KeyTokens(step) is { Count: > 0 } keys && keys.All(k => k is
            "up" or "down" or "left" or "right" or "home" or "end" or "pageup" or "pagedown" or "tab" or "backspace" or "delete" or "del" or
            "shift" or "ctrl" or "control" or "alt" or "option") && keys[^1] is not ("shift" or "ctrl" or "control" or "alt" or "option");

    /// <summary>Escape and "select all" open nothing. What they do shows right away, and often it is nothing.</summary>
    private static bool ShowsAtOnce(ActionStep step) =>
        SafetyGate.KeyTokens(step) is ["escape" or "esc"] or ["ctrl" or "control" or "cmd" or "command", "a"];

    /// <summary>Enter, also with Ctrl or Command, uses what was typed. With Shift it only begins a new line.</summary>
    private static bool IsEnter(ActionStep step) =>
        step.Op is "key" or "hotkey" && SafetyGate.KeyTokens(step) is { Count: > 0 } keys && keys[^1] is "enter" or "return" && !keys.Contains("shift");

    /// <summary>The keys that save in every app, or the command and button that the app itself gives these keys.</summary>
    private static bool Saves(ActionStep step, string? saveCommand)
    {
        if (step.Op is "key" or "hotkey") return SafetyGate.KeyTokens(step) is { Count: 2 } keys && keys[0] is "ctrl" or "control" or "cmd" or "command" && keys[1] == "s";
        return saveCommand is not null && step.Op is "press" or "ax_menu" && NameMatching.Fit(NameOf(step).Split('>')[^1], saveCommand) == NameFit.Same;
    }

    /// <summary>Closes a tab, a window or an app: what shows next is what was behind it.</summary>
    internal static bool Closes(ActionStep step)
    {
        if (step.Op == "close_app") return true;
        if (step.Op is not ("key" or "hotkey") || SafetyGate.KeyTokens(step) is not [.., var last] keys) return false;
        return last switch
        {
            "w" or "q" => keys.Exists(static k => k is "ctrl" or "control" or "cmd" or "command"),
            "f4" => keys.Exists(static k => k is "alt" or "ctrl" or "control"),
            _ => false
        };
    }

    /// <summary>
    /// Another window or tab is in front since the step that closed one or went to that other one. What is on it was there
    /// before. A question of the thing itself ("Save the draft?") comes in the same window.
    /// </summary>
    internal static bool ShowsWhatWasBehind(ActionStep? after, AccessibilitySnapshot seen, AccessibilitySnapshot now) =>
        after is not null && (Closes(after) || GoesToAnother(after, seen)) && (seen.Pid != now.Pid || seen.WindowTitle != now.WindowTitle);

    /// <summary>Says itself which window or page it is about, whatever is in front.</summary>
    private static bool GoesToAWindow(string op) => op is "focus_window" or "switch_tab" or "open_app" or "open_url";

    private const string UnclearWindowResult =
        "not done yet: the name of that window fits others as well, so look which one is in front. If it is the right one, go on. Else bring the right one forward by its whole title, and ask the user when nothing tells which one they mean";

    /// <summary>Goes to a tab or a window that is open already.</summary>
    private static bool GoesToAnother(ActionStep step, AccessibilitySnapshot seen) =>
        step.Op is "focus_window" or "switch_tab" ||
        PressesSomething(step.Op) && NameOf(step) is { Length: > 0 } name && seen.Nodes.Any(n => n.Role == "TabItem" && NameMatching.Fit(name, n.Title) == NameFit.Same);

    private static bool IsCopy(ActionStep step) =>
        SafetyGate.KeyTokens(step) is { Count: 2 } keys && keys[0] is "ctrl" or "control" or "cmd" or "command" && keys[1] == "c";

    private static Expected ExpectedOf(StepRun run, ActionStep step, StepTarget target) => step.Op switch
    {
        "open_app" or "open_system_settings" => Expected.Window,
        "open_url" => Expected.Page,
        "key" or "hotkey" => StaysInPlace(step) || IsCopy(step) ? Expected.Nothing : ShowsAtOnce(step) ? Expected.AtOnce : Expected.Change,
        "drag" or "ax_menu" or "close_app" or "focus_window" => Expected.Change,
        _ when PressesSomething(step.Op) => run.Watch.IsInText(target.Control, target.At) ? Expected.Nothing : Expected.Change,
        _ => Expected.Nothing
    };

    // ---------------- taking the steps ----------------

    private bool IsInterrupted => IsPausedByUser || HasPendingSteering();

    /// <summary>
    /// Takes the steps while the reply is still being written. The first one that fails or needs a question ends that;
    /// <see cref="TakeRestAsync"/> does what is left once the reply is complete.
    /// </summary>
    /// <param name="begin">Asked before the first step: whether the answer still fits the screen, as far as that step needs it.</param>
    private async Task TakeStreamedAsync(StepRun run, Guid taskId, ChannelReader<ActionStep> steps, Func<ActionStep, Task<bool>> begin, CancellationToken ct)
    {
        try
        {
            bool begun = false;
            var arrived = new StepQueue(steps);
            run.NextOther = arrived.NextOtherAsync;
            while (await arrived.TakeAsync(ct).ConfigureAwait(false) is { } step)
            {
                if (run.Halted) continue;
                await WaitWhileCommandGoesOnAsync(taskId, ct).ConfigureAwait(false);
                bool isFirst = !begun;
                if (IsInterrupted || !IsActiveTask(taskId) || !(begun || (begun = await begin(step).ConfigureAwait(false))))
                {
                    run.Halted = true;
                    continue;
                }
                if (isFirst) await BeginWindowsSaidFirstAsync(run, step, ct).ConfigureAwait(false);
                var taking = RunStepAsync(run, step, mayAsk: false, ct);
                if (step.Op == "arrange_window") await MoveTogetherAsync(run, step, arrived, taking, taskId, ct).ConfigureAwait(false);
                run.End = await taking.ConfigureAwait(false);
                run.Halted = run.End != StepEnd.Next;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>Windows put in place one after the other move at the same time, those that arrive while the first is on its way too.</summary>
    private async Task MoveTogetherAsync(StepRun run, ActionStep first, StepQueue arrived, Task taking, Guid taskId, CancellationToken ct)
    {
        for (int i = 0; await arrived.PeekAsync(i, taking, ct).ConfigureAwait(false) is { Op: "arrange_window" } next; i++)
        {
            if (i == 0) GetAhead(run, first, taskId);
            GetAhead(run, next, taskId);
        }
    }

    /// <summary>The step will be taken in a moment, and nothing before it stands in its way. Only what would be done without a question.</summary>
    private void GetAhead(StepRun run, ActionStep step, Guid taskId)
    {
        // Already on its way, and it need not come to the front once more.
        if (WentFirst(run, step) is not null) return;
        if (step.Target?.Trim() is not { Length: > 0 } target || WindowArranger.IsOnlyAPlace(target) || DesktopCommand.IsDesktopTarget(target) ||
            WindowArranger.LayoutOf(step.Layout) is not { } layout || !IsActiveTask(taskId) || IsInterrupted || IsVoiceHoldActive) return;
        var front = _ax.GetFrontmostApp();
        var (tainted, allowed) = SnapshotWebTaint();
        if (SafetyGate.EvaluateRisk(step, front.AppName, front.ProcessName, excludedAppNames: _state.ExcludedAppNameSet(), webTainted: tainted, allowedWebHosts: allowed,
            frontmostPid: front.Pid, privacyShieldEnabled: _state.EnablePrivacyShield) is null) BeginMove(layout, target);
    }

    /// <summary>The steps of a reply that is still being written.</summary>
    private sealed class StepQueue(ChannelReader<ActionStep> reader)
    {
        private readonly List<ActionStep> _arrived = [];
        private Task<bool>? _reading;

        public async Task<ActionStep?> TakeAsync(CancellationToken ct)
        {
            if (await AtAsync(0, ct).ConfigureAwait(false) is not { } step) return null;
            lock (_arrived) _arrived.RemoveAt(0);
            return step;
        }

        public async Task<ActionStep?> NextOtherAsync(ActionStep step, CancellationToken ct)
        {
            for (int i = 0; ; i++)
            {
                var next = await AtAsync(i, ct).ConfigureAwait(false);
                if (next is null || !IsSameStep(step, next)) return next;
            }
        }

        /// <summary>The step at <paramref name="at"/>, or null when it has not arrived before <paramref name="until"/> is over.</summary>
        public async Task<ActionStep?> PeekAsync(int at, Task until, CancellationToken ct)
        {
            var step = AtAsync(at, ct);
            return await Task.WhenAny(step, until).ConfigureAwait(false) == step ? await step.ConfigureAwait(false) : null;
        }

        /// <summary>Waits until that many have arrived. Null when the reply is over before.</summary>
        private async Task<ActionStep?> AtAsync(int at, CancellationToken ct)
        {
            while (true)
            {
                Task<bool> reading;
                lock (_arrived)
                {
                    if (at < _arrived.Count) return _arrived[at];
                    // Whoever waited first may have stopped waiting. What it was waiting for still comes.
                    if (_reading is null or { IsCompleted: true }) _reading = ReadAsync(ct);
                    reading = _reading;
                }
                if (!await reading.ConfigureAwait(false)) return null;
            }
        }

        private async Task<bool> ReadAsync(CancellationToken ct)
        {
            await Task.Yield();
            while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                if (!reader.TryRead(out var step)) continue;
                lock (_arrived) _arrived.Add(step);
                return true;
            }
            return false;
        }
    }

    private static bool IsSameStep(ActionStep a, ActionStep b) =>
        (a.Op, a.Id, a.Target, a.Label, a.Role, a.Near, a.X, a.Y) == (b.Op, b.Id, b.Target, b.Label, b.Role, b.Near, b.X, b.Y);

    /// <summary>Takes the steps that the stream left, asking the user where that is needed.</summary>
    private async Task TakeRestAsync(StepRun run, IReadOnlyList<ActionStep> steps, CancellationToken ct)
    {
        run.NextOther = (step, _) => Task.FromResult(steps.Skip(run.Taken + 1).FirstOrDefault(s => !IsSameStep(step, s)));
        if (run.End is StepEnd.Aborted) return;
        while (run.End != StepEnd.Stop && run.Taken < steps.Count)
        {
            await WaitWhileCommandGoesOnAsync(run.Tracker.TaskId, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            run.End = IsInterrupted ? StepEnd.Interrupted : await RunStepAsync(run, steps[run.Taken], mayAsk: true, ct).ConfigureAwait(false);
            if (run.End == StepEnd.Aborted) return;
            if (run.End == StepEnd.Interrupted) break;
        }
        var left = steps.Skip(run.Taken).ToList();
        if (run.End == StepEnd.Stop) run.Results.AddRange(BatchExecutionPolicy.NotExecutedLines(left, run.IsUnfinished ? BatchExecutionPolicy.NotEndedReason : BatchExecutionPolicy.NotExecutedReason));
        else if (left.Count > 0 && IsPausedByUser) run.Results.AddRange(PausePolicy.NotExecutedLines(left));
        else if (left.Count > 0) run.Results.Add("Halted for live user steering.");
    }

    /// <summary>
    /// The number of a control that was on an earlier screen and not on the last one. It is waited for by its name: models
    /// use such a number when the step before brings the control back.
    /// </summary>
    private ActionStep ByNameWhenOutOfSight(StepRun run, ActionStep step) =>
        step.Id is { } id && (step.X is null || step.Y is null) && run.Watch.Seen.Nodes.All(n => n.Number != id) && _numbers.OnlyOneNamed(id) is { } was
            ? step with { Id = null, Target = was.Title, Role = was.Role, Label = null, Near = null }
            : step;

    private async Task<StepEnd> RunStepAsync(StepRun run, ActionStep step, bool mayAsk, CancellationToken ct)
    {
        await WaitWhileUserSpeaksAsync(ct).ConfigureAwait(false);
        if (IsInterrupted) return StepEnd.Interrupted;
        if (NeedsTheScreen(step.Op) && Interlocked.Exchange(ref _isInAllWindows, 0) == 1) LeaveAllWindows();
        var watch = run.Watch;
        step = run.InThisPicture(ByNameWhenOutOfSight(run, step));
        _state.Phase = JarvisPhase.Acting;
        ShowStepStatus(step);
        if (Types(step.Op) && _ax.IsSecureInputEnabled()) return run.Fail(step, PasswordFieldResult);

        long start = Environment.TickCount64;
        if (await GoalOfRepeatAsync(run, step, ct).ConfigureAwait(false) is { } goal)
        {
            string name = NameOf(step).Length > 0 ? $"'{NameOf(step)}'" : "it";
            run.LeftOut = $"{name} was not pressed again, because '{goal}' was there after the press before";
            Trace?.Invoke("step", $"{StepStory.InWords(step)} -> left out: '{goal}' is there already");
            run.Took(step, new SingleExecResult(true, run.LeftOut));
            return StepEnd.Next;
        }
        if (run.Before is { Ok: true } before && Saves(before.Step, null) && await WasForNoQuestionAsync(run, step, ct).ConfigureAwait(false) is { } told)
        {
            Trace?.Invoke("step", $"{StepStory.InWords(step)} -> left out: nothing was asked");
            run.Took(step, new SingleExecResult(true, told));
            return StepEnd.Next;
        }
        if (run.IsWindowUnclear && TouchesScreen(step.Op) && !GoesToAWindow(step.Op)) return run.Fail(step, UnclearWindowResult);
        // Only when nothing behind it needs that window in front: words that are typed next would go into another one.
        if (WentFirst(run, step) is { } wentFirst && (await wentFirst.Result.ConfigureAwait(false)).Worked &&
            (run.NextOther is not { } nextOther || await nextOther(step, ct).ConfigureAwait(false) is not { } behindIt || !NeedsTheScreen(behindIt)))
        {
            run.SaidFirst.TryRemove(NameOfApp(step.Target), out _);
            Trace?.Invoke("step", $"{StepStory.InWords(step)} -> left out: done before the first step");
            run.Took(step, new SingleExecResult(true, "that window was put there before the first step, because the user said it first"));
            return StepEnd.Next;
        }
        if (run.Taken > 0 && NeedsTheScreen(step.Op))
        {
            await AwaitEffectAsync(run, KnownNext(run, step), ct, typesNext: GoesToTheCursor(step)).ConfigureAwait(false);
            // What is typed belongs to the page that the last press leads to, and Enter to the question that it opens.
            if (run.EndedWithPress && !watch.IsInField && !watch.IsAtCursor && (GoesIntoField(run, step) || IsEnter(step))) await watch.SettleAsync(ct).ConfigureAwait(false);
            else if (step.Op is "key" or "hotkey" && run.Before is { Ok: true } last &&
                     (IsEnter(last.Step) || (run.EndedWithPress && run.Last is { } pressed && TargetResolver.NormalizedRole(pressed.Role) == "button"))) await watch.LeaveDialogAsync(ct).ConfigureAwait(false);
        }
        // Models know that such a field needs Enter. A second one would go into the document, over what is marked there.
        if (run.Entered && step.Op is "key" or "hotkey" && SafetyGate.KeyTokens(step) is ["enter" or "return" or "tab"])
        {
            run.Entered = false;
            Trace?.Invoke("step", $"{StepStory.InWords(step)} -> left out: it has been pressed");
            run.Took(step, new SingleExecResult(true, "pressed already with the step before"));
            return StepEnd.Next;
        }
        run.Entered = false;
        // The boxes of a date or a code pass the keyboard on when they are full. What is typed without a name goes to the next
        // one then, and a key that goes on would skip it.
        if (step.Op == "type_text" && GoesToTheCursor(step) && await watch.GoOnAsync(step.Text, ct).ConfigureAwait(false) is { } isFilled)
        {
            Trace?.Invoke("step", $"{StepStory.InWords(step)} -> NOT DONE: {isFilled}");
            return run.Fail(step, isFilled);
        }
        if (GoesToTheNextField(step) && await watch.WentOnAsync(ct).ConfigureAwait(false))
        {
            Trace?.Invoke("step", $"{StepStory.InWords(step)} -> left out: the keyboard had gone on");
            run.Took(step, new SingleExecResult(true, WentOnDetail));
            return StepEnd.Next;
        }
        string? hidden = WorksUnseen(step.Op);
        if (IsEnter(step)) await watch.EnterCountsAsync(ct).ConfigureAwait(false);
        bool touches = TouchesScreen(step.Op);
        if (touches && !IsInterrupted) await TypeLostTextAgainAsync(run, ct).ConfigureAwait(false);
        long ready = Environment.TickCount64;
        var target = await FindTargetAsync(run, step, ct).ConfigureAwait(false);
        long found = Environment.TickCount64;
        if (RepeatsSkillStep(run, step, target) is { } again)
        {
            Trace?.Invoke("step", $"{StepStory.InWords(step)} -> left out: the skill did it");
            run.Took(step, new SingleExecResult(true, again));
            return StepEnd.Next;
        }

        Verdict verdict;
        string? agreed = null;
        int yesesBefore = _safety.Yeses;
        for (int asked = 0; ; asked++)
        {
            if (IsInterrupted) return StepEnd.Interrupted;
            if (target.Problem is { } problem)
            {
                Trace?.Invoke("step", $"{StepStory.InWords(step)} -> NOT DONE: {problem} (last step's effect {ready - start} ms, looked for {found - ready}, {watch.Unrest})");
                return run.Fail(step, problem, target.MayStillCome);
            }
            try { verdict = await JudgeAsync(run, step, target).ConfigureAwait(false); }
            catch (InvalidOperationException ex) { return EndTask(run, step, ex.Message); }
            // A skill that somebody saved does what it says or stops.
            bool isSaved = SkillIsRunning;
            if (!isSaved && hidden is not null && run.Tracker.SwitchedOff.Contains(hidden) && verdict.Risk is not { HardBlocked: true })
                return Refuse(run, step, $"not done: {hidden} are switched off for the rest of this task. {OtherWay}");
            if (verdict.Risk is not { HardBlocked: true } && (CannotWait(step) ?? DirectStepFirst.CannotRun(step, _state.AllowShellCommands, _state.EnableBrowserCdp)) is { } never)
                return Refuse(run, step, never);
            if (!isSaved && step.Op == "shell" && verdict.Risk is not { HardBlocked: true }
                && _state.Drop.StepInstead(step.Command, wouldAsk: verdict.Risk is not null && !run.Tracker.SentToReadFile) is { } instead)
            {
                (run.Tracker.SentToReadFile, run.Tracker.TurnedScriptDown) = (true, true);
                return Refuse(run, step, instead);
            }
            if (verdict.SendsUnasked)
            {
                if (!mayAsk) return StepEnd.Ask;
                if (await MoreIsSaidAsync(run, QuietBeforeSendingMs, ct).ConfigureAwait(false) == MoreWords.ForTheMessage) return KeepUnsent(run, step);
            }
            if (verdict.Risk is not { } risk) break;
            if (!risk.HardBlocked && (!SafetyGate.ShouldAsk(risk, _state.RequireVoiceConfirmation) || SafetyGate.RiskKey(risk) == agreed)) break;
            // Nothing was done, and the model can say it better.
            if (StepMistake.Note(risk, step.Op) is { } note) return Refuse(run, step, note);
            // What a saved skill runs was chosen by the user, and has no model behind it that could say it better.
            if (!risk.HardBlocked && (!isSaved || step.Op == "applescript") && DirectStepFirst.Refusal(step, run.Tracker.TurnedScriptDown) is { } first)
            {
                run.Tracker.TurnedScriptDown = true;
                return Refuse(run, step, first);
            }
            if (!mayAsk) return StepEnd.Ask;
            // Never done either, but nothing about the task is unsafe: the wrong app was in front.
            if (risk.IsOwnWindow) return Refuse(run, step, SafetyGate.OwnWindowDetail);
            if (risk.HardBlocked && isSaved)
            {
                run.BlockedFor = risk.Reason;
                return Refuse(run, step, $"HARD-BLOCKED {risk.Reason}");
            }
            // The way through the app itself is still open, and there the user sees what is done. Whoever tries once more to
            // get at something that is never allowed does not get another chance.
            if (risk.HardBlocked && hidden is not null && run.Tracker.SwitchedOff.Add(hidden))
                return Refuse(run, step, $"{risk.Reason}. That is never allowed, so {hidden} are switched off for the rest of this task. {OtherWay}");
            if (risk.HardBlocked)
            {
                run.Tracker.Outcome = TaskRunOutcome.Blocked;
                run.Tracker.Detail = risk.Reason;
                var ended = EndTask(run, step, $"HARD-BLOCKED {risk.Reason}");
                _state.ShowReply(risk.Refusal, 5.0);
                return ended;
            }
            if (asked == MaxQuestionsPerStep) return run.Fail(step, "not done: the screen changed each time while the user was asked about it. Look again");
            var answer = await AskAsync(run, step, risk.WithTargetRect(verdict.Place), ct).ConfigureAwait(false);
            if (answer != StepEnd.Next) return answer;
            agreed = SafetyGate.RiskKey(risk);
            if (step.Op == "read_file") _state.Drop.Allow(step.Path ?? step.Target ?? step.Url);
            // Answering takes a moment, and the screen may be another by now.
            target = await FindTargetAsync(run, step, ct).ConfigureAwait(false);
        }

        if (touches && verdict.OnTop is { Behind: { } dialog } under)
        {
            string why = $"{(under.HasName ? $"'{under.Title}'" : "what is at that point")} is behind {ScreenWatch.InWords(dialog)}, which has to be closed first";
            Trace?.Invoke("step", $"{StepStory.InWords(step)} -> NOT DONE: {why}");
            return run.Fail(step, why);
        }
        if (Types(step.Op) && target.Control is null && await TextWouldGoElsewhereAsync(run, ct).ConfigureAwait(false) is { } elsewhere)
        {
            Trace?.Invoke("step", $"{StepStory.InWords(step)} -> NOT DONE: {elsewhere}");
            return run.Fail(step, elsewhere);
        }
        // A skill knows itself which way each switch goes.
        if (!SkillIsRunning && target.Control is { } box && PressesSomething(step.Op) && !watch.MayPressSwitch(box))
        {
            run.Took(step, new SingleExecResult(true, $"'{ScreenReceipt.NameFor(box)}' was already changed in this reply, so it was not pressed again"));
            return StepEnd.Next;
        }

        // Speech that went on has just made it another command.
        if (!NoteActing(run.Tracker.TaskId, step.Op)) return StepEnd.Interrupted;
        if (touches)
        {
            // Something new is being done: a drawing for an earlier request would lie over it.
            if (_state.Drawings.Count > 0 && !HasDrawnFor(CurrentTask())) _state.ClearEphemeralDrawings();
            _vision.InvalidateBuffer();
            watch.EnsureFresh(StaleMs);
            watch.BeforeInput(ExpectedOf(run, step, target), target.Control, target.At, _input.CurrentMouseLocation());
            if (run.Typed is { } writing && IsEnter(step)) watch.BeforeEnter(writing.Field);
            if (!Types(step.Op)) run.BeforePress = PressesSomething(step.Op) ? _ax.GetFrontmostApp() : null;
        }
        long judged = Environment.TickCount64;
        int? leavesIn = AppQuestion.MayFollow(step, target.Control?.Title) ? (run.BeforePress ?? _ax.GetFrontmostApp()).Pid : null;
        var noted = NoteBeforeStep(run, target, verdict.OnTop);
        var typedBefore = run.Typed;
        var field = Types(step.Op) ? target.Control ?? watch.KeyboardField() : step.Op == "ax_set_value" ? target.Control : null;
        var written = field is { H: <= TargetResolver.OneLineHeight } && TargetResolver.IsTextField(field.Role) && HomeFolder.WrittenOut(step.Text, run.Command) is { } path ? step with { Text = path } : step;
        var res = await ExecuteSingleAsync(run, written, target with { OnTop = verdict.OnTop }, verdict.Names, ct).ConfigureAwait(false);
        // A command that wrote nothing is known by that one word.
        if (_safety.Yeses > yesesBefore && res.Output != CommandRun.Nothing) res = res with { Output = res.Output + SafetyGate.SaidYesDetail };
        if (touches)
        {
            _safety.NoteStep();
            // An app, a settings page or an address that did not open brings no window and no page to wait for.
            watch.AfterInput(res.Instead ?? (!res.Ok && step.Op is ("open_app" or "open_system_settings" or "open_url") ? Expected.Change : null));
            if (IsCommand(step.Op) && CommandFacts.MayOpenAWindow(step, saidNothing: res.Output == CommandRun.Nothing)) watch.MayStillOpen();
            if (res.Ok && (step.Op == "ax_menu" ? NameMatching.AsksForMore(step.Target ?? step.Label) || NameMatching.AsksForMore(res.Output) : PressesSomething(step.Op) && NameMatching.AsksForMore(target.Control?.Title)))
                watch.AsksInDialog();
            run.Last = target.Control;
            if (Types(step.Op) || PressesSomething(step.Op)) run.Tracker.ChoseTool = MayChooseTool(step, target.Control);
            if (!Types(step.Op))
            {
                bool byPress = PressesSomething(step.Op);
                var entered = byPress && res.Ok && target.Control is { } pressed && TargetResolver.IsTextField(pressed.Role) ? pressed : null;
                // Going back into the field does not mean that it has given its text away. A number field keeps its number, as a
                // quantity does after "Add".
                if (typedBefore is { } text && (byPress || IsEnter(step))) run.Handed = TargetResolver.IsNumberField(text.Field.Role) ? null : (text.Field, text.Text, byPress);
                else if (entered is null) run.Handed = null;
                run.Typed = null;
                watch.KeyboardWentTo(entered);
            }
        }
        Trace?.Invoke("step", $"{StepStory.InWords(step)} -> {(res.Ok ? "OK" : "FAILED")}: {res.Output} (last step's effect {ready - start} ms, {watch.Answered}; found in {found - ready}, judged in {judged - found}, done in {Environment.TickCount64 - judged})");
        run.Took(step, res);
        // It closed or left something, perhaps as its last step.
        LookForQuestion(res.ClosedIn ?? (res.Ok ? leavesIn : null));
        if (res.Ok && noted is not null) NoteSkillStep(step, res, noted);
        lock (_lock)
        {
            _taskExecutedAnyAction = true;
            run.Tracker.Actions++;
        }
        if (res.AbortedPipeline) return EndTask(run, step, null);
        if (!res.Ok || res.IsUnfinished) return StepEnd.Stop;
        return string.IsNullOrWhiteSpace(step.Expect) || step.Op == "wait_for" ? StepEnd.Next : await CheckExpectedAsync(run, step, res, ct).ConfigureAwait(false);
    }

    /// <summary>The words that the model expects after this step have to show up before the next one is taken.</summary>
    /// <summary>Steps that do what they do without the screen, and say themselves what came of it.</summary>
    private static bool IsCommand(string? op) => op is "shell" or "applescript";

    private async Task<StepEnd> CheckExpectedAsync(StepRun run, ActionStep step, SingleExecResult res, CancellationToken ct)
    {
        string expected = step.Expect!.Trim();
        bool seen = await SeesWordsAsync(run.Watch, expected, WaitPolicy.ClampedTimeout(step.TimeoutMs, WaitPolicy.DefaultExpectTimeoutMs), ct).ConfigureAwait(false);
        if (!seen && IsInterrupted) return StepEnd.Interrupted;
        run.Confirm(step, seen, $"{res.Output} ({(seen ? $"confirmed \"{expected}\"" : $"expected \"{expected}\" did not appear")})");
        return seen ? StepEnd.Next : StepEnd.Stop;
    }

    /// <summary>
    /// Enter or a button right after saving is for the question that some apps ask then, such as which format to keep.
    /// When the app asked nothing, Enter would go into the document, and the button would be looked for in vain while the
    /// steps behind it wait. The file itself says that it is saved. Null when the step is to be taken.
    /// </summary>
    private static async Task<string?> WasForNoQuestionAsync(StepRun run, ActionStep step, CancellationToken ct)
    {
        var watch = run.Watch;
        bool isPress = step.Op == "press" && NameOf(step).Length > 0 && !run.WasShown(NameOf(step));
        if (!isPress && !IsEnter(step)) return null;
        await watch.SettleAsync(ct, saves: true).ConfigureAwait(false);
        // What such an app shows can only be seen in the picture.
        if (ScreenWatch.IsThin(watch.Now)) return null;
        if (!isPress) return watch.BroughtSomething ? null : "not pressed: the app asked nothing after saving, so it would have gone into the document";
        return !watch.IsSaved || watch.OpenedSomething || watch.IsThere(NameOf(step), step.Role, step.Near) ? null : "not needed: the file is saved, and the app asked nothing";
    }

    /// <summary>
    /// The keys for saving came last and the file is still the old one: they can have gone to something else that has the
    /// keyboard, such as a side bar. The app's own command for these keys does not need the keyboard.
    /// </summary>
    private async Task SaveFromMenuAsync(StepRun run, MenuCommand save, CancellationToken ct)
    {
        var watch = run.Watch;
        bool wereKeys = run.Story is [.., { Ok: true, Step: { Op: "key" or "hotkey" } last }] && Saves(last, null);
        if (!wereKeys || watch.IsSaved || watch.Document is null || watch.OpenedSomething || watch.DialogInTheWay is not null || IsInterrupted) return;
        watch.BeforeInput(Expected.Change);
        var chosen = _ax.InvokeMenuItem(save.FullPath, watch.Now.Pid);
        watch.AfterInput();
        Trace?.Invoke("step", $"the keys did not save, so from the menu -> {(chosen.Ok ? "OK" : "FAILED")}: {chosen.Output}");
        if (chosen.Ok) await watch.SettleAsync(ct, saves: true).ConfigureAwait(false);
    }

    /// <summary>Waits for what the last step does. A new app's window is made large as soon as it is there.</summary>
    private async Task AwaitEffectAsync(StepRun run, AXNodeSnapshot? next, CancellationToken ct, bool typesNext = false)
    {
        var watch = run.Watch;
        await watch.EffectAsync(next, ct, typesNext).ConfigureAwait(false);
        if (!run.FillNewWindow) return;
        run.FillNewWindow = false;
        // Without its window, this would enlarge the one behind it.
        if (watch.Answered != true || !_ax.FillFrontmostWindowIfCompact(_ax.GetFrontmostApp().Pid)) return;
        watch.BeforeInput(Expected.Change);
        watch.AfterInput();
        await watch.EffectAsync(null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The control the next step is for, when the model saw it and pressing it early does no harm: then it need not wait
    /// for what the last press shows, as with the keys of a calculator.
    /// </summary>
    private static AXNodeSnapshot? KnownNext(StepRun run, ActionStep step)
    {
        var shown = run.Watch.Seen.Nodes;
        var next = step.Op switch
        {
            "press" or "ax_press" or "click" when step.Id is { } id => shown.FirstOrDefault(n => n.Number == id),
            "press" when NameOf(step) is { Length: > 0 } name && TargetResolver.BestMatch(name, shown, step.Role, step.Near) is { Ties: 0 } match => match.Node,
            "click" when step.X is { } x && step.Y is { } y => ScreenWatch.ControlAt(run.Watch.Seen, OrchestratorHelpers.ToLogicalPoint(run.Frame, x, y, run.CoordSpace)),
            _ => null
        };
        // A list that opens over the window can hold the same name, and a field can be another one on the next page.
        bool mayBeAnother = next is null || next.IsEnabled == false || !TargetResolver.IsInteractive(next.Role) || TargetResolver.IsTextField(next.Role) || OpensAList(run.Last);
        return mayBeAnother || DialogConsequencePolicy.SaysItCommits(next!.Title) || DialogConsequencePolicy.SaysItCommits(NameOf(step)) ? null : next;
    }

    /// <summary>The step is for wherever the cursor is. Enter is not: it can be for what the last press opens.</summary>
    private static bool GoesToTheCursor(ActionStep step) =>
        step.Op is "key" or "hotkey" ? !IsEnter(step) : step.Op == "type_text" && NameOf(step).Length == 0 && step.Id is null;

    /// <summary>The step types, or clicks into a field to type there next.</summary>
    private static bool GoesIntoField(StepRun run, ActionStep step)
    {
        if (Types(step.Op)) return true;
        if (!PressesSomething(step.Op)) return false;
        var seen = run.Watch.Seen;
        if (step.Id is { } id) return seen.Nodes.Any(n => n.Number == id && TargetResolver.IsTextField(n.Role));
        if (step.X is { } x && step.Y is { } y)
            return ScreenWatch.ControlAt(seen, OrchestratorHelpers.ToLogicalPoint(run.Frame, x, y, run.CoordSpace)) is { } at && TargetResolver.IsTextField(at.Role);
        return NameOf(step) is { Length: > 0 } name && TargetResolver.BestMatch(name, seen.Nodes, step.Role, step.Near) is { } match && TargetResolver.IsTextField(match.Node.Role);
    }

    /// <summary>
    /// "Next month" twice and then "9 March": models often count one too many. When what comes after the repeated presses
    /// is there already and was not before, one more press would take it away again. Its name, or null to press as told.
    /// </summary>
    private static async Task<string?> GoalOfRepeatAsync(StepRun run, ActionStep step, CancellationToken ct)
    {
        if (!PressesSomething(step.Op) || run.NextOther is null || run.Before is not { Ok: true } last || !IsSameStep(last.Step, step)) return null;
        if (await run.NextOther(step, ct).ConfigureAwait(false) is not { } goal || !PressesSomething(goal.Op) || NameOf(goal) is not { Length: > 0 } name || run.WasShown(name)) return null;
        await run.Watch.SettleAsync(ct).ConfigureAwait(false);
        return run.Watch.IsThere(name, goal.Role, goal.Near) ? name : null;
    }

    // ---------------- finding ----------------

    private static string NameOf(ActionStep step) => (step.Target ?? step.Label ?? string.Empty).Trim();

    private const string OwnPagesResult = "For a browser's own pages, such as its settings, use its menu";

    private async Task<StepTarget> FindTargetAsync(StepRun run, ActionStep step, CancellationToken ct)
    {
        bool hasPoint = step.X.HasValue && step.Y.HasValue;
        if (Types(step.Op) && SafetyGate.IsBlockedBrowserText(step.Text) && SafetyGate.IsBrowserApp(_ax.GetFrontmostApp().AppName))
            return StepTarget.Missing($"nothing was typed: that kind of address cannot be opened. {OwnPagesResult}");
        switch (step.Op)
        {
            case "press" or "ax_press" or "ax_set_value":
            case "click" or "double_click" or "right_click" or "hover" when !hasPoint:
                return Aimed(await FindControlAsync(run, step, ct).ConfigureAwait(false));
            case "click" or "double_click" or "right_click" or "hover" or "drag":
                bool pageMoved = await PageMovedUnderAsync().ConfigureAwait(false);
                var point = await FindPointAsync(run, step, ct).ConfigureAwait(false);
                return pageMoved && (point.Control is null || step.Op == "drag") ? StepTarget.Missing(MovedPage.Skipped) : Aimed(point);
            case "zoom" when await PageMovedUnderAsync().ConfigureAwait(false):
                return StepTarget.Missing(MovedPage.Skipped);
            case "ocr_click":
                return Aimed(await FindWordsAsync(run, step, ct).ConfigureAwait(false));
            case "type_text" when await FindDateAsync(run, step, ct).ConfigureAwait(false) is { } date:
                return date;
            case "type_text" or "replace_selection":
                return await FindFieldAsync(run, step, ct).ConfigureAwait(false);
            case "scroll" when hasPoint:
                return PointOf(run, step.X, step.Y) is { } at ? new StepTarget { At = at } : StepTarget.Missing("missing or invalid x/y");
            // A menu cannot be opened either while such a dialog is there.
            case "ax_menu" when await run.Watch.BlockedByAsync(ct).ConfigureAwait(false) is { } open:
                return StepTarget.Missing($"not chosen: {open} is open and has to be closed first");
            // An address or path that cannot be used is a mistake in one step. It ends nothing, and nothing is opened.
            case "open_url" or "fetch_url" when !SafetyGate.TryNormalizeHttpUrl(step.Url ?? step.Target ?? string.Empty, out _):
                return StepTarget.Missing(step.Op == "open_url" && !SafetyGate.IsBlockedBrowserText(step.Url ?? step.Target)
                    ? UnsafeUrlRecoveryPolicy.CorrectiveNote
                    : "only http and https addresses can be opened. " + OwnPagesResult);
            case "read_file" when FileTools.NormalizedPath(step.Path ?? step.Target ?? step.Url ?? string.Empty) is null:
                return StepTarget.Missing("give the full path of the file, or look for it with `find_files`");
            case "show_in_folder" when FileTools.NormalizedPath(step.Path ?? step.Target) is null:
                return StepTarget.Missing("give the full path of the file, or look for it with `find_files`");
            case "create_folder" when FileTools.NormalizedPath(step.Path ?? step.Target) is null:
                return StepTarget.Missing("give the full path of the new folder");
            case "move_file" when FileTools.NormalizedPath(step.Path ?? step.Target) is null || FileTools.NormalizedPath(step.Destination) is null:
                return StepTarget.Missing("give the full path of the file and of where it goes");
            default:
                return StepTarget.None;
        }
    }

    private const string PasswordFieldResult = "Blocked: password field focused.";
    private const string NoFocusResult = "no text field has the focus, so nothing was typed. Press the field first. In an app without one, press its buttons.";

    /// <summary>Benson's pointer sets off as soon as it is known where to, while the rest is still being checked.</summary>
    private StepTarget Aimed(StepTarget target)
    {
        if (target.At is { } at) _state.ShowAgentCursor(at, from: _input.CurrentMouseLocation());
        return target;
    }

    private async Task<StepTarget> FindControlAsync(StepRun run, ActionStep step, CancellationToken ct)
    {
        var watch = run.Watch;
        string name = NameOf(step);
        if (step.Id is { } id && watch.Seen.Nodes.FirstOrDefault(n => n.Number == id) is { } shown &&
            (name.Length == 0 || step.Op != "press" || NameMatching.Fit(name, ScreenReceipt.NameFor(shown)) != NameFit.None))
            return StepTarget.Of(await watch.FollowAsync(shown, ct).ConfigureAwait(false));
        if (name.Length == 0) return StepTarget.Missing(step.Id is null ? "missing `target`" : TargetResolver.MissingPointerTargetDetail(step));

        bool first = run.IsFirst;
        // The model shortens a name it has in front of it, and the user says it as people do. A name for a screen that
        // was not there yet is a guess, and has to be right.
        bool orLonger = first || SafetyGate.ContainsWholePhrase(name.ToLowerInvariant(), run.Command.ToLowerInvariant());
        int limit = Math.Clamp(step.TimeoutMs ?? ScreenWatch.NameMs, ScreenWatch.NameMs, WaitPolicy.MaxTimeoutMs);
        string? role = step.Role ?? (step.Op == "ax_set_value" ? TargetResolver.RoleWithValue : null);
        // Words in the picture can be clicked but not set. They are often there a moment before the app lists the control.
        Func<CancellationToken, Task<OcrHit?>>? inPicture = step.Op == "ax_set_value" ? null : token => LabelInPictureAsync(run, name, step.Near, first, token);
        var found = await watch.FindAsync(name, role, step.Near, orLonger, limit, inPicture, ct).ConfigureAwait(false);
        return !first && (found.Node?.Title ?? found.InPicture?.LabelText) is { } isCalled && NotBeforeItIsSeen(run, name, isCalled, found.Node) is { } problem
            ? StepTarget.Missing(problem)
            : StepTarget.Of(found);
    }

    /// <summary>Why a control on a screen that came with the steps of this very reply is not pressed before the model has seen it. Null when it may be.</summary>
    private static string? NotBeforeItIsSeen(StepRun run, string name, string isCalled, AXNodeSnapshot? node)
    {
        var watch = run.Watch;
        // A switch or tab does nothing that cannot be taken back, whatever it is called ("Delete old mail: on"), and what
        // only opens a menu or shows what is in a folder ("Address Book") does nothing yet.
        if (node is not null && (TargetResolver.IsSwitch(node) || TargetResolver.NormalizedRole(node.Role) is "tab" or "tabitem" or "treeitem" || TargetResolver.IsTextField(node.Role) || OnlyOpens(node))) return null;
        if (new[] { name, isCalled }.FirstOrDefault(n => DialogConsequencePolicy.SaysItCommits(n) && (!run.WasShown(n) || (node is not null && watch.IsOfUntouchedForm(node)))) is { } unseen)
        {
            // Adding and saving can be taken back. It has to be called just that, and there must be nothing left to choose.
            if (NameMatching.Fit(name, isCalled) != NameFit.Same || !DialogConsequencePolicy.CanBeTakenBack(isCalled))
                return $"not pressed yet: '{unseen}' came on a screen you had not seen. Now you see it: if this is what the user asked for, press it without asking";
            if (watch.AsksForMore(node) is { Count: > 0 } more)
                return $"not pressed: '{unseen}' is on a new screen, which also has {string.Join(", ", more.Take(4).Select(m => $"'{m}'"))}. Set what the request needs first";
        }
        if (node is null) return null;
        // "Sort…" and then "OK", with no step for anything in between: whatever the button is called, nobody has looked at
        // what it would agree to.
        if (TargetResolver.NormalizedRole(node.Role) == "button" && watch.LeftUnset(node) is { Count: > 0 } unset)
            return $"not pressed: '{node.Title}' is in a dialog that has just come up, with {string.Join(", ", unset.Take(6).Select(m => $"'{m}'"))}, and no step has set any of them. Now you see it: set what the request needs, then press it";
        // "Next" and then "Next": the page in between has something to choose, and the model has not seen it.
        if (run.Last is { Title.Length: > 0 } last && NameMatching.Fit(last.Title, node.Title) == NameFit.Same && watch.ChoicesNobodyMet(node) is { Count: > 0 } open)
            return $"'{node.Title}' not pressed a second time: the page before it has {string.Join(", ", open.Take(6).Select(m => $"'{m}'"))}. Now you see it: set what the request needs, then press it";
        return null;
    }

    /// <summary>
    /// A control's label in the picture, for apps that do not list their controls. A word inside a sentence is no label,
    /// and a longer label is another control unless the model has it in front of it.
    /// </summary>
    private async Task<OcrHit?> LabelInPictureAsync(StepRun run, string name, string? near, bool first, CancellationToken ct)
    {
        PointD? anchor = TargetResolver.NearAnchor(near, run.PictureTexts, run.Watch.Now.Nodes);
        OcrHit? hit = null;
        if (first && run.PictureTexts.Where(t => NameMatching.Fit(name, t.Text) == NameFit.Same).ToList() is { Count: > 0 } known && (known.Count == 1 || anchor is not null))
        {
            var text = known.MinBy(t => anchor?.DistanceTo(t.Center) ?? 0)!;
            hit = new OcrHit(text.Text, text.Center, text.LogicalBounds, text.Confidence);
        }
        hit ??= await _vision.FindTextOnScreenAsync(name, _state.EnablePrivacyShield, anchor ?? _input.CurrentMouseLocation(), ct: ct).ConfigureAwait(false);
        if (hit is null || !double.IsFinite(hit.Center.X) || !double.IsFinite(hit.Center.Y)) return null;
        bool isTheLabel = hit.Standing switch
        {
            LabelStanding.Alone => true,
            LabelStanding.ShortLabel => NameMatching.Fit(name, hit.LabelText) is var fit && (fit == NameFit.Same || (first && fit == NameFit.Longer)),
            LabelStanding.InsideText => first,
            _ => false
        };
        if (!isTheLabel) return null;
        // The same word in a window of another app is not what this step is for.
        int front = run.Watch.Now.Pid;
        return front > 0 && _ax.AppAt(hit.Center) is { } app && app.Pid != front ? null : hit;
    }

    private async Task<StepTarget> FindWordsAsync(StepRun run, ActionStep step, CancellationToken ct)
    {
        string words = NameOf(step);
        if (words.Length == 0) return StepTarget.Missing("missing `target`");
        if (await LabelInPictureAsync(run, words, step.Near, run.IsFirst, ct).ConfigureAwait(false) is { } hit) return StepTarget.Of(new FoundControl(null) { InPicture = hit });
        if (run.Frame is { } frame && _state.JevKey() is { } key &&
            await JevClient.Shared.LocateUIElementBoxAsync(words, frame.JpegData, key, ct).ConfigureAwait(false) is { } box)
        {
            _state.JevCallsCount++;
            var at = frame.ToLogicalPoint(box.NormalizedCenter.X * frame.EncodedSize.Width, box.NormalizedCenter.Y * frame.EncodedSize.Height);
            if (double.IsFinite(at.X) && double.IsFinite(at.Y)) return new StepTarget { At = at };
        }
        return StepTarget.Missing($"could not find '{words}' in the picture");
    }

    private static async Task<StepTarget> FindPointAsync(StepRun run, ActionStep step, CancellationToken ct)
    {
        var watch = run.Watch;
        if (PointOf(run, step.X, step.Y) is not { } at) return StepTarget.Missing("missing or invalid x/y");
        if (OutsideThePicture(run, at) is { } outside) return StepTarget.Missing(outside);
        bool isInNewDialog = await watch.IsForDialogAskedForAsync(at, ct).ConfigureAwait(false);
        // Just beside a control means the control.
        if (!isInNewDialog && step.Op is "click" or "double_click" && TargetResolver.SnapTarget(at, watch.Seen.Nodes) is { } snap) at = snap.Point;
        var (now, control, problem) = await watch.FollowPointAsync(at, run.IsFirst, ct, NameOf(step)).ConfigureAwait(false);
        if (now is null) return StepTarget.Missing(problem);
        if (step.Op is "click" or "double_click" && control is not null && watch.NamedInsteadOf(control, NameOf(step)) is { } meant && run.Tracker.Doubted != (NameOf(step), control.Title))
        {
            run.Tracker.Doubted = (NameOf(step), control.Title);
            return StepTarget.Missing($"not clicked: '{ScreenReceipt.NameFor(control)}' is at that spot, and not what you called it. Press '{ScreenReceipt.NameFor(meant)}' by its name if that is the one");
        }
        if (isInNewDialog && step.Op is "click" or "double_click" && control is not null && NotBeforeItIsSeen(run, control.Title, control.Title, control) is { } notYet) return StepTarget.Missing(notYet);
        PointD? end = null;
        if (step.Op == "drag")
        {
            if (PointOf(run, step.EndX, step.EndY) is not { } to) return StepTarget.Missing("missing or invalid end_x/end_y");
            if (OutsideThePicture(run, to) is { } beyond) return StepTarget.Missing(beyond);
            end = (await watch.FollowPointAsync(to, firstStep: true, ct).ConfigureAwait(false)).At ?? to;
        }
        return new StepTarget { At = now, Control = control, EndAt = end };
    }

    /// <summary>The mouse would stop at the edge of the screen, and click what is there.</summary>
    private static string? OutsideThePicture(StepRun run, PointD at) =>
        run.Frame is { LogicalBounds: { IsEmpty: false } seen } frame && !seen.InsetBy(-2, -2).Contains(at) && OrchestratorHelpers.PromptCoordinateSize(frame, run.CoordSpace) is { } size
            ? $"nothing done: {OrchestratorHelpers.TellPoint(frame, at, run.CoordSpace)} is outside the picture, which is {size.Width:0} wide and {size.Height:0} high"
            : null;

    private static PointD? PointOf(StepRun run, double? x, double? y) =>
        x is { } px && y is { } py && double.IsFinite(px) && double.IsFinite(py) &&
        OrchestratorHelpers.ToLogicalPoint(run.Frame, px, py, run.CoordSpace) is var at && double.IsFinite(at.X) && double.IsFinite(at.Y) ? at : null;

    /// <summary>
    /// The field that a typing step has to go into first. None when the keyboard is where it should be: in the field the
    /// step names, or for a step that names none in whatever takes text.
    /// </summary>
    private static async Task<StepTarget> FindFieldAsync(StepRun run, ActionStep step, CancellationToken ct)
    {
        var watch = run.Watch;
        string name = NameOf(step);
        bool isNamed = step.Op == "type_text" && (step.Id is not null || name.Length > 0);
        var current = watch.KeyboardField();
        var field = isNamed ? NamedField(run, step) : null;
        // The model may call a field by other words than the app does. Where its own steps have just gone is the one it
        // means, or the one that they have opened.
        bool isTheOneMeant = current is not null && (watch.WasBroughtTo(current) || (run.TouchedScreen && !run.EndedWithPress) || current.Title.Length == 0 || NameMatching.Fit(name, current.Title) != NameFit.None);
        var opened = step.Op == "type_text" && run.EndedWithPress && !isTheOneMeant ? watch.OnlyNewField() : null;
        if (isNamed) field ??= opened;
        if (isNamed && field is null && name.Length > 0 && !isTheOneMeant)
        {
            var found = await watch.FindAsync(name, "field", step.Near, orLonger: true, ScreenWatch.NameMs, null, ct).ConfigureAwait(false);
            if (found.Node is { } cell && TargetResolver.NormalizedRole(cell.Role) == "cell") return StepTarget.Of(found);
            field = found.Node is { } node && (TargetResolver.TakesTyping(node.Role) || TargetResolver.NormalizedRole(node.Role) is "combobox" or "datetimearea") ? node : null;
            if (field is null && current is not null) return StepTarget.Of(found with { Node = null, Problem = found.Problem ?? $"'{name}' is not a text field" });
        }

        bool isElsewhere = field is not null && !ScreenWatch.SameControl(field, current);
        if (run.Handed is { } handed && ScreenWatch.SameControl(handed.Field, field ?? current))
        {
            run.Handed = null;
            // Typing now would add to the old text, or be wiped out with it.
            if (!await watch.GaveAwayAsync(handed.Field, handed.Text, ct).ConfigureAwait(false) && handed.ByPress && handed.Field.H <= TargetResolver.OneLineHeight)
                return StepTarget.Missing($"'{ScreenReceipt.NameFor(handed.Field)}' still holds '{handed.Text}', so the press before has not used it. Nothing was typed. To replace it use `ax_set_value`");
        }
        if (!isElsewhere)
        {
            if (await watch.KeyboardReadyAsync(ct, ScreenWatch.KeyboardMs, orElsewhere: false).ConfigureAwait(false)) return StepTarget.None;
            // What is typed after a press on a number field is for that one, and not for the one that has kept the keyboard. A
            // word can only be for the field in a page: one that an app has takes the keyboard itself.
            var pressed = run.EndedWithPress && TargetResolver.IsNumberField(run.Last?.Role) && (watch.Now.PageFrame is not null || NumberText.IsPlain(step.Text)) ? run.Last : null;
            field ??= step.Op == "type_text" ? pressed ?? current ?? opened : null;
        }
        if (field is not null) return StepTarget.Of(await watch.FollowAsync(field, ct).ConfigureAwait(false));
        return await watch.KeyboardReadyAsync(ct).ConfigureAwait(false) ? StepTarget.None : StepTarget.Missing(NoFocusResult);
    }

    /// <summary>The text field with the number or name that a step gives, among those the model saw and those that have come since.</summary>
    private static AXNodeSnapshot? NamedField(StepRun run, ActionStep step)
    {
        AXNodeSnapshot? In(AccessibilitySnapshot list, bool withIds)
        {
            var fields = list.Nodes.Where(n => TargetResolver.TakesTyping(n.Role)).ToList();
            if (withIds && step.Id is { } id && fields.FirstOrDefault(n => n.Number == id) is { } numbered) return numbered;
            if (NameOf(step) is not { Length: > 0 } name) return null;
            // With a list called "Country" there, "Country code" is not it.
            bool isAnother = list.Nodes.Any(n => n is { W: > 0, H: > 0 } && !fields.Contains(n) && TargetResolver.HoldsAChoice(n) && NameMatching.Fit(name, n.Title) == NameFit.Same);
            if (TargetResolver.BestMatch(name, fields, null, step.Near, orLonger: !isAnother) is { } match) return match.Ties == 0 ? match.Node : null;
            if (isAnother) return null;
            // Writing in a field does nothing by itself, so "Album name" may be the one that is called "New album name".
            return fields.Where(n => NameMatching.Fit(name, n.Title) is NameFit.Inside or NameFit.PartOfAsked).Take(2).ToList() is [var one] ? one : null;
        }
        return In(run.Watch.Seen, withIds: true) ?? In(run.Watch.Now, withIds: false);
    }

    // ---------------- judging and asking ----------------

    private async Task<Verdict> JudgeAsync(StepRun run, ActionStep step, StepTarget target)
    {
        if (new[] { step.X, step.Y, step.EndX, step.EndY }.Any(v => v is { } number && !double.IsFinite(number)))
            return new(new SafetyRisk("Blocked non-finite pointer coordinates", "Blocked invalid coordinates", step.Op, HardBlocked: true), null, []);

        var front = _ax.GetFrontmostApp();
        var excluded = _state.ExcludedAppNameSet();
        bool shield = _state.EnablePrivacyShield;
        var (tainted, allowed) = SnapshotWebTaint();
        // Benson's own bar moves out of the way, or it would be what is found here.
        async Task<HitTestResult?> Under(PointD? point) => point is not { } p ? null : await _overlay.WithStatusPillDodgeAsync(p, async () =>
        {
            var top = await TopAtAsync(run, p).ConfigureAwait(false);
            while (top?.Behind is not null && await run.Watch.MayStillCloseAsync(CancellationToken.None).ConfigureAwait(false)) top = await TopAtAsync(run, p).ConfigureAwait(false);
            return top;
        }).ConfigureAwait(false);

        var hit = await Under(target.At).ConfigureAwait(false);
        var place = target.Control?.Frame is { IsEmpty: false } frame ? frame
            : hit?.Frame is { Width: > 0, Height: > 0 } under ? under
            : target.At is { } at ? new RectD(at.X - 24, at.Y - 16, 48, 32) : (RectD?)null;
        string?[] names = [step.Label, step.Target, target.Control?.Title, target.InPicture?.LabelText, hit?.Title];

        if (await Under(target.EndAt).ConfigureAwait(false) is { } end)
        {
            if (PrivacyAppPolicy.IsSystemSecurityOrSelf(end.ProcessName, end.Pid) || PrivacyAppPolicy.IsSystemSecurityOrSelf(end.AppName, end.Pid))
                return new(new SafetyRisk("Blocked dragging into Benson or a system security dialog", "Blocked protected drag target",
                    string.IsNullOrEmpty(end.ProcessName) ? end.AppName : end.ProcessName, HardBlocked: true)
                    { IsOwnWindow = PrivacyAppPolicy.IsSelf(end.AppName, end.ProcessName, end.Pid) }, end.Frame ?? place, names);
            if (shield && PrivacyAppPolicy.IsPrivacyBlocked(end.AppName, end.ProcessName, excluded))
                return new(new SafetyRisk($"Blocked dragging into Privacy Shield hidden app ({end.AppName})", "Blocked hidden app drag target", end.AppName, HardBlocked: true), end.Frame ?? place, names);
        }

        // A yes to a text for a terminal covers the Enter that sends it, and ends with any other step.
        if (!IsPlainEnter(step) && step.Op is not ("type_text" or "wait_ms" or "pause" or "wait_for")) lock (_lock) _allowedTerminalText = null;
        TakeBackWhatStillStands(step, front);
        var outbound = SnapshotOutboundContext(front, TitleOf(run, front), run.BrowserUrl);
        outbound = WithDialog(outbound, step, target.At, names);
        bool startsLine = SafetyGate.MayStartThere(step, front.AppName, front.ProcessName, names);
        outbound = WithMessage(outbound, step, front, starts: tainted && startsLine, names);
        if (startsLine || hit is not null && SafetyGate.MayStartThere(step, hit.AppName, hit.ProcessName, names)) outbound = outbound with { Clicked = WhatIsClicked(target, hit) };
        if (step.Op == "clipboard_get") outbound = WithClipboard(outbound);
        // "What is phone tracking?", and then "look for it in my files".
        if (step.Op is "close_app" or "shell" || SafetyGate.QuitsApp(step)) outbound = WithWhatWasJustSaid(outbound);
        if (step.Op == "schedule" && WhatTheySaid().Length > 0) outbound = outbound with { IsAskedForLater = Scheduler.IsAskedFor(SaidLately(), step) };
        if (step.Op == "watch_screen") outbound = outbound with { LaterRunsOwnWords = true };
        if (step.Op == "mini_app") outbound = WithMiniAppsToDelete(outbound, step);
        outbound = WithForgetting(outbound, step, tainted);
        outbound = await WithJudgedAssistantAsync(outbound, step, front).ConfigureAwait(false);
        // "Don't ask again" is about one site, so its address has to be known.
        if (outbound.Message.Length > 0 && outbound.BrowserUrl.Length == 0 && SafetyGate.IsBrowserApp(front.AppName)) outbound = outbound with { PlaceUrl = PageIn(front) ?? string.Empty };
        outbound = WithSkillLine(outbound, step, front);

        SafetyRisk? worst = null;
        void Weigh(ActionStep judged, string elementTitle)
        {
            var risk = SafetyGate.EvaluateRisk(
                judged, front.AppName, front.ProcessName, elementTitle, hit?.AppName ?? string.Empty, hit?.ProcessName ?? string.Empty,
                excluded, tainted, allowed, frontmostPid: front.Pid, targetPid: hit?.Pid ?? 0, privacyShieldEnabled: shield, outbound: outbound);
            if (Weight(risk) > Weight(worst)) worst = risk;
        }
        int Weight(SafetyRisk? risk) => risk is null ? 0 : risk.HardBlocked ? 3 : SafetyGate.ShouldAsk(risk, _state.RequireVoiceConfirmation) ? 2 : 1;

        Weigh(step.Op is "open_app" or "close_app" or "arrange_window" ? step with { Target = BrowserUrlHelpers.CanonicalAppName(step.Target ?? string.Empty) } : step,
            names.Skip(2).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? string.Empty);
        // A title brings its app forward, so what holds for opening that app holds here.
        if (step.Op == "focus_window" && WindowNamed(step.Target ?? step.Label ?? step.Query ?? string.Empty, excluded) is { } meant)
            Weigh(new ActionStep { Op = "open_app", Target = BrowserUrlHelpers.CanonicalAppName(meant.App.AppName) }, string.Empty);
        // Choosing from a list presses an option, and that can say "Delete" as well as "Red".
        if (step.Op == "ax_set_value" && OpensAList(target.Control) && !string.IsNullOrWhiteSpace(step.Text))
            Weigh(new ActionStep { Op = "press", Target = step.Text }, step.Text);
        // One control can have several names, and any of them may say what it does.
        if (target.At is not null)
            foreach (string? name in names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase)) Weigh(step with { Label = name }, name!);
        if (step.Op is "shell" or "applescript" or "cdp_eval" && worst is not null) worst = worst with { Purpose = ConfirmCopy.PurposeOf(step.Label) };
        // A pause must not send half a message there either.
        bool sends = !outbound.ConfirmSends && worst is null && run.Tracker.LastWordAt is not null && !outbound.UserSaidSend && !outbound.SaidToSendAtOnce &&
                     SafetyGate.EvaluateRisk(step, front.AppName, front.ProcessName, names.Skip(2).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? string.Empty,
                         excludedAppNames: excluded, allowedWebHosts: allowed, frontmostPid: front.Pid, privacyShieldEnabled: shield, outbound: outbound with { ConfirmSends = true })?.Message is not null;
        return new(worst, place, names, hit, sends);
    }

    /// <summary>What a click lands on, as the app or the picture names it, and never as the model does.</summary>
    private static ClickedThing WhatIsClicked(StepTarget target, HitTestResult? hit)
    {
        string?[] told = [target.Control?.Title, hit is { IsContainer: false } ? hit.Title : null, target.InPicture?.LabelText, hit?.Title];
        return new(told.FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)) ?? string.Empty, TargetResolver.IsTextField(target.Control?.Role ?? hit?.Role));
    }

    private string TitleOf(StepRun run, RunningAppInfo front) =>
        _ax.FocusedWindowHint(front.Pid) is { Length: > 0 } title ? title : run.Watch.Now.WindowTitle;

    /// <summary>Shows the question and waits for the answer. <see cref="StepEnd.Next"/> is a yes.</summary>
    private async Task<StepEnd> AskAsync(StepRun run, ActionStep step, SafetyRisk risk, CancellationToken ct)
    {
        var front = _ax.GetFrontmostApp();
        string app = front.ProcessName is { Length: > 0 } process ? process : front.AppName;
        var allowed = _safety.TakeAllowedChoice();
        // Read while the card is up, so that the question never waits for it.
        var dialogAround = risk.Control is null ? null : Task.Run(() => DialogAround(risk), ct);
        if (allowed is { } last && dialogAround is not null && await dialogAround.ConfigureAwait(false) is { } dialog &&
            last.Choice.Answers(risk.Control!, app, dialog.Text, last.Since))
        {
            _state.AppendLog($"SafetyGate: {front.AppName} asked again about what you allowed ({last.Choice.Name})");
            return StepEnd.Next;
        }
        if (allowed is { } before && dialogAround is not null &&
            before.Choice.GoesOnWith(risk.Control!, app, risk.TargetRect, WhatTheySaid(), (await dialogAround.ConfigureAwait(false))?.Text, before.Since))
        {
            _state.AppendLog($"SafetyGate: \"{risk.Control}\" goes on with what you allowed ({before.Choice.Name})");
            _safety.Allowed(ChoiceOf(run, before.Choice.Name, app, risk.TargetRect) with { Covered = before.Choice.Covered + 1 });
            return StepEnd.Next;
        }
        if (risk.Message is not null)
        {
            // What a page or the clock started has no words of the user's behind it, so it always has its card.
            bool isLetGo = risk.SendsTo is { } place && !IsUntrustedCommand && _state.MaySendUnasked(place);
            var more = await MoreIsSaidAsync(run, isLetGo ? QuietBeforeSendingMs : 0, ct).ConfigureAwait(false);
            if (more == MoreWords.ForTheMessage) return KeepUnsent(run, step);
            if (isLetGo && more == MoreWords.None)
            {
                if (!await IsStillInFrontAsync(ct).ConfigureAwait(false)) return run.Fail(step, "not sent: another app came to the front. Go back to the message and press Send again");
                _state.AppendLog($"SafetyGate: {risk.Summary}, which needs no question ({risk.SendsTo!.Name})");
                NoteAllowedTerminalText(step);
                return StepEnd.Next;
            }
        }
        if (_state.IsReplyStreaming) _state.HideReply();
        if (await RequestConfirmationAsync(risk).ConfigureAwait(false))
        {
            // A yes given inside a dialog has answered that dialog; what comes after it is new.
            if (dialogAround is not null && await dialogAround.ConfigureAwait(false) is null) _safety.Allowed(ChoiceOf(run, risk.Control!, app, risk.TargetRect));
            if (risk.Message is not null && (step.Op == "type_text" || SafetyGate.IsSendKeyAction(step)) && !await IsStillInFrontAsync(ct).ConfigureAwait(false))
            {
                _safety.Agree(risk);
                return run.Fail(step, OtherAppInFrontResult);
            }
            NoteAllowedTerminalText(step);
            NoteAllowedSkillLine(step);
            _state.Phase = JarvisPhase.Acting;
            _overlay.SyncStatusPillNow();
            return StepEnd.Next;
        }
        if (TakeAnsweredInWords())
        {
            run.AnsweredInWords = true;
            if (TakeEditedWords() is not { } written) return run.Fail(step, NotSentYetResult);
            run.WasEdited = true;
            return run.Fail(step, OutboundSendPolicy.NewMessage(written));
        }
        if (TakeCardAnsweredInWords())
        {
            run.WantsSomethingElse = true;
            return run.Fail(step, DeclinedStep.SomethingElseResult);
        }
        // "Stop" closes the question too, and then nothing goes on.
        ct.ThrowIfCancellationRequested();
        run.SaidNoTo = risk;
        _state.Phase = JarvisPhase.Thinking;
        _overlay.SyncStatusPillNow();
        return run.Fail(step, $"CANCELLED by user ({risk.Summary})");
    }

    /// <summary>The user goes on talking: the message stays where it is, and the model hears the rest first.</summary>
    private StepEnd KeepUnsent(StepRun run, ActionStep step)
    {
        lock (_lock) _unsent.Reword(_checkedApp);
        run.AnsweredInWords = true;
        return run.Fail(step, NotSentYetResult);
    }

    private static AllowedChoice ChoiceOf(StepRun run, string name, string app, RectD? place) =>
        new(name, app, Place: place, HadTwin: AllowedChoice.IsTwinIn(run.Watch.Now.Nodes.Select(n => (n.Title, n.Frame)), name, place));

    /// <summary>What the user said for the running task. Empty when somebody else wrote it.</summary>
    private string WhatTheySaid()
    {
        lock (_lock) return IsDoingSkillSteps ? string.Empty : string.Join('\n', _saidThisTask);
    }

    /// <summary>
    /// Why this step plans nothing for later, so that nobody is asked about it: nothing that runs by itself may, and a
    /// command that sits and waits is no way to do it. When the user named no time, the model decides, and Benson says what
    /// it planned. After a page <see cref="SafetyGate"/> asks them.
    /// </summary>
    private string? CannotWait(ActionStep step) => step.Op switch
    {
        "schedule" when WhatTheySaid().Length == 0 => "only the user can plan something for later",
        "shell" or "applescript" when LocalScheduler.IsAHiddenTimer(step.Command ?? step.Script) && LocalScheduler.CommandAsksForLater(WhatTheySaid()) =>
            "not run: use `schedule` for anything later. The user can see, change and cancel it there",
        _ => null
    };

    /// <summary>The dialog a step would answer: around the control it presses, or the one with the keyboard.</summary>
    private DialogFacts? DialogAround(SafetyRisk risk) => risk.TargetRect is { } place ? _ax.DialogAt(place.Center) : _ax.DialogWithKeyboard();

    private StepEnd Refuse(StepRun run, ActionStep step, string why)
    {
        Trace?.Invoke("step", $"{StepStory.InWords(step)} -> NOT ALLOWED: {why}");
        _state.AppendLog($"{step.Op}: {why}");
        return run.Fail(step, why);
    }

    private const string OtherWay = "Do it in the app itself, or tell the user what cannot be done";

    /// <summary>The kinds of steps that reach files and settings without anything to see on screen, in words for the model.</summary>
    private static string? WorksUnseen(string op) => op switch
    {
        "shell" or "applescript" or "cdp_eval" => "commands and scripts",
        "read_file" or "find_files" => "file reading and file search",
        _ => null
    };

    private StepEnd EndTask(StepRun run, ActionStep step, string? why)
    {
        if (why is not null)
        {
            run.Results.Add($"{step.Op}: {why}");
            _state.AppendLog($"{step.Op}: {why}");
        }
        if (_state.IsReplyStreaming) _state.HideReply();
        _state.PendingConfirmation = null;
        _state.Phase = JarvisPhase.Sleeping;
        _overlay.SyncStatusPillNow();
        return run.End = StepEnd.Aborted;
    }

    // ---------------- pressing ----------------

    /// <summary>
    /// Over a sheet, the field that holds the address of the chosen cell. The line in which a cell is changed stands to the
    /// right of it, and can read "B7" as well.
    /// </summary>
    internal static bool SaysWhichCellIsChosen(AccessibilitySnapshot now, AXNodeSnapshot field)
    {
        static bool Holds(AXNodeSnapshot n) => TargetResolver.IsTextField(n.Role) || TargetResolver.NormalizedRole(n.Role) == "combobox";
        return now.Grid is not null && now.Dialogs.Count == 0 && !field.InPopup && Holds(field) && CellAddress.Chosen(field.Value) is not null &&
               !now.Nodes.Any(n => Holds(n) && n.X < field.X && n.Y < field.Y + field.H && n.Y + n.H > field.Y);
    }

    private bool IsSheetCell(AXNodeSnapshot control) => TargetResolver.NormalizedRole(control.Role) == "cell" && _ax.FindCell(control.Title)?.Title == control.Title;

    /// <summary>Asks the app to press its own control, and clicks it when the app cannot.</summary>
    private async Task<SingleExecResult> PressControlAsync(StepRun run, AXNodeSnapshot control, bool bg, CancellationToken ct)
    {
        string what = TargetResolver.Describe(control.Role, control.Title, _state.EnablePrivacyShield);
        // There is no place where it could be clicked.
        if (control.IsOutOfView)
        {
            var asked = _ax.Press(control, bg);
            return new(asked.Ok, asked.Ok && what.Length > 0 ? $"Chose {what}" : asked.Ok ? asked.Output : $"not chosen: {asked.Output}. Scroll to it in the open list and click it", LastClickLogical: control.Center);
        }
        // A cell of a sheet is found by its address and is in no list. When the sheet cannot go there by itself, it is clicked.
        if (IsSheetCell(control))
            return _ax.Press(control, bg) is { Ok: true } went ? new(true, went.Output, LastClickLogical: control.Center, Instead: Expected.Nothing, IsInCells: true)
                : await ClickAsync(run, new StepTarget { Control = control, At = control.Center, ByName = true }, false, false, bg, ct).ConfigureAwait(false) with { IsInCells = true };
        var pressed = _ax.Press(control, bg);
        if (pressed.Ok) _state.ShowAgentPress();
        if (pressed.Ok) return new(true, what.Length == 0 ? pressed.Output : $"Pressed {what}", LastClickLogical: control.Center);
        // It may have been pressed: a click now could send twice, or undo it.
        if (PressCheck.IsUncertain(pressed.Output)) return new(false, what.Length == 0 ? pressed.Output : PressCheck.Uncertain($"Pressed {what}").Output, LastClickLogical: control.Center);
        // The app may have drawn it anew since it was found. Then another control can be in its old place, and what was typed may be gone.
        var found = await run.Watch.FollowAsync(control, ct).ConfigureAwait(false);
        if (found.Node is not { } now) return new(false, $"not pressed: {found.Problem}");
        if (now.Key != control.Key)
        {
            await TypeLostTextAgainAsync(run, ct).ConfigureAwait(false);
            run.Watch.BeforeInput(Expected.Change, now, now.Center, _input.CurrentMouseLocation());
            pressed = _ax.Press(now, bg);
            if (pressed.Ok) return new(true, what.Length == 0 ? pressed.Output : $"Pressed {what}", LastClickLogical: now.Center);
            if (PressCheck.IsUncertain(pressed.Output)) return new(false, PressCheck.Uncertain($"Pressed {what}").Output, LastClickLogical: now.Center);
        }
        return await ClickAsync(run, new StepTarget { Control = now, At = now.Center, ByName = true }, false, false, bg, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A text field is pressed to write in it. Some apps say yes to that and leave the keyboard where it was, as Impress
    /// does right after a slide was chosen at the side, and keys that follow would go there. Then the field is clicked, the
    /// way a person does it.
    /// </summary>
    private async Task<SingleExecResult> BringKeyboardAsync(StepRun run, AXNodeSnapshot field, SingleExecResult pressed, CancellationToken ct)
    {
        run.Watch.KeyboardWentTo(field);
        // A search box can open another one that takes over. Then that is where the keyboard belongs.
        if (await run.Watch.KeyboardReadyAsync(ct, run.Watch.Now.PageFrame is null ? ScreenWatch.BringMs : ScreenWatch.KeyboardMs, orElsewhere: false).ConfigureAwait(false) || _ax.KeyboardTakesText() == true) return pressed;
        var clicked = await ClickAsync(run, new StepTarget { Control = field, At = field.Center, ByName = true }, false, false, bg: false, ct).ConfigureAwait(false);
        return clicked.Ok ? pressed : clicked;
    }

    /// <summary>Goes to the first cell and marks up to the last one the way the keyboard does it, which every sheet knows.</summary>
    private async Task<SingleExecResult> MarkCellsAsync(StepRun run, AXNodeSnapshot first, CellRange cells, bool bg, CancellationToken ct)
    {
        if (bg) return new(false, "several cells can only be marked in front of the user");
        if (cells.Right + cells.Down > CellRange.MostSteps) return new(false, $"not marked: {cells} is too large for that. Use the app's own way to mark it");
        var went = await PressControlAsync(run, first, bg, ct).ConfigureAwait(false);
        if (!went.Ok) return went;
        for (int i = 0; i < cells.Right; i++) _input.PressHotkey(["shift", "right"]);
        for (int i = 0; i < cells.Down; i++) _input.PressHotkey(["shift", "down"]);
        if (cells.Whole == CellLines.Rows) _input.PressHotkey(["shift", "space"]);
        else if (cells.Whole == CellLines.Columns) _input.PressHotkey(["ctrl", "space"]);
        return went with { Output = $"Marked {(cells.Whole switch { CellLines.Rows => "the rows", CellLines.Columns => "the columns", _ => "the cells" })} {cells}" };
    }

    /// <summary>A switch says whether the press worked. When it is as it was, the steps that count on it are not taken.</summary>
    private static async Task<SingleExecResult> SaysItsStateAsync(StepRun run, AXNodeSnapshot control, SingleExecResult pressed, CancellationToken ct)
    {
        if (!pressed.Ok || TargetResolver.OnOrOff(control.Value) is not { } was) return pressed;
        // Its menu has closed over it, so it cannot be asked any more.
        if (TargetResolver.NormalizedRole(control.Role) == "menuitem") return pressed with { Output = $"{pressed.Output}. It was {(was ? "on" : "off")}, so it should be {(was ? "off" : "on")} now" };
        if (!TargetResolver.IsSwitch(control)) return pressed;
        var (state, opened) = await run.Watch.ReadSwitchAsync(control, ct).ConfigureAwait(false);
        if (state is null) return pressed;
        if (state != was) return pressed with { Output = $"{pressed.Output}, it is {(was ? "off" : "on")} now" };
        // One of a group, as "Color" beside "Gradient" and "Image": the chosen one stays chosen, and that is what was wanted.
        if (was && !opened && TargetResolver.NormalizedRole(control.Role) is "button" or "togglebutton") return pressed with { Output = $"{pressed.Output}, it was on before and still is" };
        return opened
            ? pressed with { Output = $"{pressed.Output}. Something opened that comes first, it is still {(was ? "on" : "off")}" }
            : pressed with { Ok = false, Output = $"{pressed.Output}, but it is still {(was ? "on" : "off")}" };
    }

    private async Task<SingleExecResult> ClickAsync(StepRun run, StepTarget target, bool rightClick, bool doubleClick, bool bg, CancellationToken ct)
    {
        if (target.At is not { } at) return new(false, "missing or invalid x/y");
        if (target.Control is { IsOutOfView: true } unseen) return new(false, $"not clicked: where '{unseen.Title}' is in the open list is not known. `press` chooses it");
        if (await CoveredByAsync(run, target, at, ct).ConfigureAwait(false) is { } other)
            return new(false, $"not clicked: {other} is over that spot now");
        string what = target.Control is { } control ? TargetResolver.Describe(control.Role, control.Title, _state.EnablePrivacyShield) : string.Empty;
        if (target.Control is { IsCovered: true } under)
        {
            // The app can still be asked to press it. By name that was tried already.
            if (!target.ByName && !rightClick && !doubleClick && _ax.Press(under, bg) is var pressed && (pressed.Ok || PressCheck.IsUncertain(pressed.Output)))
                return new(pressed.Ok, what.Length == 0 ? pressed.Output : pressed.Ok ? $"Pressed {what}" : PressCheck.Uncertain($"Pressed {what}").Output, LastClickLogical: at);
            return new(false, $"not clicked: {(run.Watch.WhatLiesOver(at) is { } over ? $"'{over}'" : "an open menu or dialog")} lies over it. Close that first");
        }
        var (place, onTop) = await PlaceOnAsync(run, target, at, doubleClick).ConfigureAwait(false);
        if (place != at) _state.ShowAgentCursor(at = place, from: _input.CurrentMouseLocation());
        if (onTop is not null) what = $"{TargetResolver.Describe(onTop.Role, onTop.Title, _state.EnablePrivacyShield)}, which lies over {what}";
        // What the model gave a place for may not have been in its list, as a row behind a dialog that has just been closed.
        // What the click went to tells it whether it was the right one.
        string hit = target is { Control: null, OnTop: { IsContainer: false, HasName: true } there } ? $" on {TargetResolver.Describe(there.Role, there.Title, _state.EnablePrivacyShield)}" : string.Empty;
        var res = await ClickLogicalAsync(at, rightClick, doubleClick, bg, ct).ConfigureAwait(false);
        if (res.Ok && !rightClick && !doubleClick && !bg && !run.Tracker.ChoseTool && target.Control is { IsOnSlide: true } box && TargetResolver.IsTextField(box.Role) && await run.Watch.MadeNewBoxAsync(box, ct).ConfigureAwait(false))
        {
            // The first leaves the new box, which goes away because it is empty, and the second puts the tool down.
            _input.PressKey("escape");
            _input.PressKey("escape");
            run.Watch.BeforeInput(Expected.Nothing, box, at, _input.CurrentMouseLocation());
            res = await ClickLogicalAsync(at, false, false, bg, ct).ConfigureAwait(false);
            Trace?.Invoke("step", $"the click made a new box in '{ScreenReceipt.NameFor(box)}', so the app was given Escape and it was clicked again");
            if (res.Ok && await run.Watch.MadeNewBoxAsync(box, ct).ConfigureAwait(false)) return res with { Output = $"{res.Output} on {what}, but that made a new, empty box there: the app is set to making new boxes" };
        }
        return res.Ok ? res with { Output = what.Length > 0 ? $"{res.Output} on {what}" : $"{res.Output} at {run.PlaceInWords(at)}{hit}" } : res;
    }

    /// <summary>
    /// Where the pointer goes to be on the control, which can be another place than its middle: something can lie over that,
    /// or it is scrolled out of sight.
    /// </summary>
    /// <returns>Also what is there instead, when the point was meant for the control and it has to stay as it is.</returns>
    private async Task<(PointD At, HitTestResult? Over)> PlaceOnAsync(StepRun run, StepTarget target, PointD at, bool isInText)
    {
        int pid = run.Watch.Now.Pid;
        if (target.Control is not { } meant || (target.OnTop ?? (target.ByName ? await TopAtAsync(run, at).ConfigureAwait(false) : null)) is not { } top) return (at, null);
        if (LiesBehind(top, meant, pid)) return (await FreePlaceAsync(run, meant, at, alongTheMiddle: true).ConfigureAwait(false) ?? at, null);
        if (!LiesOver(top, meant, pid)) return (at, null);
        // A model that gives the very middle has it from the list, and means the control and not that spot. To write on a
        // slide or in a drawing it does not matter where in the box the click goes, as long as it goes there.
        bool isOnPage = run.Watch.Now.PageFrame is not null;
        bool anyPlaceWillDo = target.ByName || at.DistanceTo(meant.Center) <= FromTheList || (isInText && TargetResolver.IsTextField(meant.Role) && !isOnPage);
        return anyPlaceWillDo && await FreePlaceAsync(run, meant, at, alongTheMiddle: isOnPage).ConfigureAwait(false) is { } free ? (free, null) : (at, top);
    }

    /// <summary>
    /// What a click at this place goes to. A browser answers at once with what it takes to be there, which can be what was
    /// at the place asked for before, and asks the page meanwhile. The page's own answer comes with the next question.
    /// </summary>
    private async Task<HitTestResult?> TopAtAsync(StepRun run, PointD at)
    {
        var top = _ax.HitTestElement(at);
        if (top is null || run.Watch.Now.PageFrame?.Contains(at) != true) return top;
        await Task.Delay(PageAnswersInMs).ConfigureAwait(false);
        return _ax.HitTestElement(at);
    }

    private const int PageAnswersInMs = 10;

    /// <summary>
    /// Another thing of the app is on top there, as pictures and boxes on a slide lie over each other: neither a part of
    /// the control, nor something that the control is a part of. Apps name the panel around a control as what is there when they
    /// do not know better, and not always where that panel is.
    /// </summary>
    private static bool LiesOver(HitTestResult top, AXNodeSnapshot control, int pid) =>
        top.Pid == pid && (!top.IsContainer || top.HasName) && top.Frame is { IsEmpty: false } frame && !IsWithin(control.Frame, frame) && !IsWithin(frame, control.Frame);

    /// <summary>
    /// The app says that only what the control lies on is there: the page around a list whose last row is half scrolled
    /// away. Some apps say that of every point, and then there is no better place either.
    /// </summary>
    private static bool LiesBehind(HitTestResult top, AXNodeSnapshot control, int pid) =>
        top.Pid == pid && (!top.IsContainer || top.HasName) && top.Frame is { IsEmpty: false } frame && IsWithin(control.Frame, frame) && !IsWithin(frame, control.Frame);

    private static bool IsWithin(RectD part, RectD whole) => part.Intersect(whole).Area >= part.Area * 0.95;

    /// <summary>The list gives places in whole pixels of the picture, which can be half as fine as the screen.</summary>
    private const double FromTheList = 3;

    /// <summary>The place on a control closest to <paramref name="at"/> where the app says that a click goes to the control itself.</summary>
    /// <param name="alongTheMiddle">Only up and down and to both sides of the middle, for a control that is cut off at an edge.</param>
    private async Task<PointD?> FreePlaceAsync(StepRun run, AXNodeSnapshot control, PointD at, bool alongTheMiddle)
    {
        double[] share = [0.5, 0.25, 0.75, 0.06, 0.94];
        var places = share.SelectMany(x => share.Where(y => !alongTheMiddle || (x == 0.5) != (y == 0.5)).Select(y => new PointD(control.X + control.W * x, control.Y + control.H * y)));
        foreach (var place in places.OrderBy(p => p.DistanceTo(at)))
            if (await TopAtAsync(run, place).ConfigureAwait(false) is { Frame: { IsEmpty: false } frame } there && there.Pid == run.Watch.Now.Pid && IsWithin(frame, control.Frame)) return place;
        return null;
    }

    /// <summary>
    /// A click goes to whatever is on top at that point. When another app has come over it since the model looked, the
    /// right one is brought forward; its name comes back when that does not help.
    /// </summary>
    private async Task<string?> CoveredByAsync(StepRun run, StepTarget target, PointD at, CancellationToken ct)
    {
        if (target.Control?.InPopup == true || _ax.AppAt(at) is not { } now || now.Pid == Environment.ProcessId) return null;
        var seen = target.ByName || target.InPicture is not null ? null : run.Windows.FirstOrDefault(w => w.Frame.Contains(at))?.App;
        int meant = seen?.Pid ?? run.Watch.Now.Pid;
        if (meant <= 0 || now.Pid == meant || (seen is null && !target.ByName && target.InPicture is null)) return null;
        var window = (seen is not null ? run.Windows : _ax.WindowsFromTop()).FirstOrDefault(w => w.App.Pid == meant)?.App;
        if (window is null) return now.AppName;
        _ax.ActivateWindow(window.MainWindowHandle, window.ProcessName);
        for (int i = 0; i < 12; i++)
        {
            await Task.Delay(50, ct).ConfigureAwait(false);
            if (_ax.AppAt(at)?.Pid == meant) return null;
        }
        return now.AppName;
    }

    /// <summary>
    /// A number typed right after a number field was pressed replaces the old one. The app keeps the old one there when it
    /// was not a mouse that pressed it, and "3" would become "23".
    /// </summary>
    private static AXNodeSnapshot? NumberFieldFor(StepRun run, ActionStep step, AXNodeSnapshot? target) =>
        (target ?? (run.EndedWithPress ? run.Last : null)) is { } field && TargetResolver.IsNumberField(field.Role) && NumberText.IsPlain(step.Text) ? field : null;

    /// <summary>
    /// Why text for whatever has the keyboard must not be typed now: that is in another app than the one it is for. Null when
    /// it may. What a key or a press has just opened can take a moment to get the keyboard.
    /// </summary>
    private async Task<string?> TextWouldGoElsewhereAsync(StepRun run, CancellationToken ct)
    {
        long start = Environment.TickCount64;
        while (true)
        {
            var front = _ax.GetFrontmostApp();
            string? from = run.BeforePress is { } before && before.Pid != front.Pid ? before.AppName : null;
            if (from is null && !KeyTargetPolicy.IsFileManager(front)) return null;
            if (KeyTargetPolicy.TypingRefusal(front, _ax.KeyboardTakesText(), from) is not { } why) return null;
            if (IsInterrupted || Environment.TickCount64 - start >= ScreenWatch.KeyboardMs)
                return run.IsInCells || run.Watch.KeyboardField() is not null || _ax.IsCellChosen() == true ? null : why;
            await Task.Delay(20, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Types text, first going into <paramref name="field"/> when there is one.</summary>
    /// <param name="isInIt">The keyboard is in that field already.</param>
    private async Task<SingleExecResult> TypeAsync(StepRun run, AXNodeSnapshot? field, string text, bool replaceAll, bool bg, CancellationToken ct, bool isInIt = false)
    {
        var watch = run.Watch;
        bool isInCell = field is null && run.IsInCells;
        string? old = replaceAll || isInCell ? null : watch.CameWith(field ?? watch.KeyboardField());
        if (field is not null && IsSheetCell(field))
        {
            var there = await PressControlAsync(run, field, bg, ct).ConfigureAwait(false);
            if (!there.Ok) return there;
            watch.KeyboardWentTo(null);
            (field, replaceAll, isInCell) = (null, false, true);
        }
        else if (field is not null)
        {
            if (!isInIt && await GoIntoAsync(run, field, bg, ct).ConfigureAwait(false) is { } problem) return problem;
            if (_ax.IsSecureInputEnabled()) return new(false, "Blocked: password field focused.");
        }
        if (!replaceAll && !isInCell && text.Length > 0)
        {
            var there = _ax.GetFrontmostApp();
            string app = UnsentKey(there);
            bool goesOn;
            lock (_lock) goesOn = _unsent.GoesOn(app);
            if (goesOn)
            {
                // A press on a field puts the cursor where the pointer is.
                if (field is not null && !isInIt) _input.PressHotkey(["ctrl", "end"]);
                // A terminal breaks a long line where its window ends.
                string? shown = SafetyGate.IsTerminalApp(there.AppName, there.ProcessName) ? null : _ax.ReadFocusedField()?.Value;
                (int Erase, string Added)? more;
                lock (_lock) more = _unsent.NewIn(app, text, shown);
                if (more is { } add)
                {
                    for (int i = 0; i < add.Erase; i++) _input.PressKey("backspace");
                    lock (_lock) _unsent.Erased(app, add.Erase);
                    if (add.Added.Trim().Length == 0) return new(true, "that is typed there already, so it was not typed again");
                    text = add.Added;
                }
                // A text that goes on in the middle of a sentence belongs behind the old one.
                if (!char.IsLetterOrDigit(text[0])) old = null;
            }
        }
        // A dialog for saving marks the name without its ending, so "plan.pdf" would become "plan.pdf.pdf".
        bool isAll = replaceAll || (IsFileName(text) && (field ?? watch.KeyboardField()) is { } named && IsFileName(watch.ReadValue(named) ?? named.Value));
        if (isAll) _input.PressHotkey(["ctrl", "a"]);
        if (!isInCell && field is null && await DateTyper.MeantByAsync(_ax, watch.Clock, watch.Now.Nodes, text, ct).ConfigureAwait(false) is { } meant)
            return await WriteDateAsync(run, meant.Field, text, ct, isTyped: true, isAtCursor: true).ConfigureAwait(false);
        if (!isInCell && NumberText.Split(text) is var (inside, behind) && NumberFieldAt(watch, field, inside) is { } into && (field is not null || _ax.IsCellChosen() != true))
            return await TypeNumberAsync(run, into, inside, behind, isNamed: field is not null, ct).ConfigureAwait(false);
        watch.BeforeTyping();
        var front = _ax.GetFrontmostApp();
        bool? isCell = isInCell ? true : field is null ? _ax.IsCellChosen() : false;
        string rest = text;
        var box = field ?? watch.KeyboardField();
        bool isOpening = isCell == false && !replaceAll && text.Length > 1 && !char.IsWhiteSpace(text[0]) && watch.OpensByTyping(box);
        if (isOpening)
        {
            string first = System.Globalization.StringInfo.GetNextTextElement(text);
            await _input.TypeTextAsync(first, ct).ConfigureAwait(false);
            await watch.OpensForWritingAsync(box, ct).ConfigureAwait(false);
            rest = text[first.Length..];
        }
        bool? isInTerminal = null;
        if (isCell != false) await TypeIntoCellsAsync(text, isCertain: isCell == true, ct).ConfigureAwait(false);
        else if ((isInTerminal = await TypeInTerminalAsync(run, front, rest, ct).ConfigureAwait(false)) is null)
            await TypeWithoutSendingAsync(rest, front, TitleOf(run, front), run.BrowserUrl, ct).ConfigureAwait(false);
        NoteTypedText(text, replaces: isAll);
        _journal.Record(ReversibleEntry.TypedText(text.Length, front.ProcessName, front.AppName, front.MainWindowHandle));
        // The keys and the next press go to the app by different ways, so the press could overtake them.
        if (isOpening) watch.EnsureFresh(0);
        field ??= watch.KeyboardField();
        if (field is not null) watch.WasUsed(field);
        // A terminal shows all that was ever typed in it, so the text as a whole says nothing about this one.
        bool isShown = isInTerminal is null && field is not null && await watch.ShowsTypedAsync(field, text, ct).ConfigureAwait(false);
        // Some apps mark the text that a field opens with and some do not, and "Robin Vale" becomes "Robin ValeR. Vale" then.
        // The model did not know of the old text, so it cannot have meant to add to it.
        bool isMixed = isShown && isCell == false && old is not null && watch.IsMixedWith(old, text, field!);
        if (isMixed)
        {
            _input.PressHotkey(["ctrl", "a"]);
            lock (_lock) _unsent.IsAll(UnsentKey(front), text);
            await TypeWithoutSendingAsync(text, front, TitleOf(run, front), run.BrowserUrl, ct).ConfigureAwait(false);
            await watch.ShowsTypedAsync(field!, text, ct, without: old).ConfigureAwait(false);
        }
        if (isShown && isCell == false && (isAll || isMixed || watch.WasEmpty(field!))) _ax.KeepOnlyTyped(field!, text);
        run.Typed = isShown && StaysInField(text) ? (field!, text) : null;
        // What is typed next is for the field that the Tab went to.
        if (isCell == false && text.Contains('\t')) watch.KeyboardLeft();
        if (!isShown && isInTerminal != true && !string.IsNullOrWhiteSpace(text) && !await watch.TookTextAsync(ct).ConfigureAwait(false)) return new(false, NobodyTook(text));
        return new(true, TargetResolver.TypedDetail(text.Length, front.AppName) + (isMixed ? InPlaceOf(old!) : string.Empty), IsInCells: isCell == true);
    }

    private static string NobodyTook(string text) => $"typed {text.Length} chars, but nothing on screen changed, so no field took them. Click into the right place first";

    private static string InPlaceOf(string old) => $", in place of '{old}', which was in the field";

    /// <summary>
    /// Each line goes into the next cell down and each tab one cell to the right, the way a person fills a sheet. Some apps
    /// ask how to divide what is pasted. Delete takes away what the app has added by itself: it knows "Tom" from another
    /// row, and "To" would become that.
    /// </summary>
    /// <param name="isCertain">Nothing stands behind the cursor that was there before, so Delete can take nothing else away.</param>
    private async Task TypeIntoCellsAsync(string text, bool isCertain, CancellationToken ct)
    {
        string[] rows = text.ReplaceLineEndings("\n").Split('\n');
        for (int r = 0; r < rows.Length; r++)
        {
            if (r > 0) _input.PressKey("enter");
            string[] cells = rows[r].Split('\t');
            for (int c = 0; c < cells.Length; c++)
            {
                ct.ThrowIfCancellationRequested();
                if (c > 0) _input.PressKey("tab");
                if (cells[c].Length == 0) continue;
                await _input.TypeByKeysAsync(cells[c], ct).ConfigureAwait(false);
                if (isCertain) _input.PressKey("delete");
            }
        }
    }

    /// <summary>Keys that go on to another cell, or empty the chosen one.</summary>
    private static bool StaysInCells(ActionStep step) =>
        step.Op is "key" or "hotkey" &&
        SafetyGate.KeyTokens(step).Where(k => k != "shift").ToList() is ["enter" or "return" or "tab" or "up" or "down" or "left" or "right" or "delete" or "escape" or "esc"];

    /// <summary>One name with an ending, such as "plan.pdf".</summary>
    private static bool IsFileName(string? text) => text is not null && FileNamePattern().IsMatch(text);

    [GeneratedRegex(@"^[^@\r\n]{0,200}[\p{L}\p{N})\]_-]\.(?=[0-9]*[A-Za-z])[A-Za-z0-9]{1,5}$")]
    private static partial Regex FileNamePattern();

    /// <summary>A comma, a space or a new line at the end can make a field take the text at once, as a tag or a message. It is not lost then.</summary>
    private static bool StaysInField(string text) => text.Length > 0 && !char.IsWhiteSpace(text[^1]) && text[^1] is not (',' or ';');

    /// <summary>Gives a field the keyboard: first the app is asked to, and when that does not do it the field is clicked. Null when it has it.</summary>
    private async Task<SingleExecResult?> GoIntoAsync(StepRun run, AXNodeSnapshot field, bool bg, CancellationToken ct)
    {
        var watch = run.Watch;
        watch.BeforeInput(Expected.Nothing, field, field.Center, _input.CurrentMouseLocation());
        watch.KeyboardWentTo(field);
        bool asked = _ax.Press(field, bg).Ok;
        watch.AfterInput();
        if (asked && await watch.KeyboardReadyAsync(ct, bg ? ScreenWatch.SpotMs : ScreenWatch.KeyboardMs, orElsewhere: bg).ConfigureAwait(false)) return null;
        if (!asked || !bg)
        {
            var clicked = await ClickAsync(run, new StepTarget { Control = field, At = field.Center, ByName = true }, false, false, bg, ct).ConfigureAwait(false);
            if (!clicked.Ok) return clicked;
        }
        // A search box can open another field that takes over. A number field of a page does not: one that a page has made of a
        // text and two buttons takes no keys, and the number would go into whatever has the keyboard.
        bool orElsewhere = watch.Now.PageFrame is null || !TargetResolver.IsNumberField(field.Role);
        return await watch.KeyboardReadyAsync(ct, orElsewhere: orElsewhere).ConfigureAwait(false) ? null
            : new(false, orElsewhere ? NoFocusResult : $"'{ScreenReceipt.NameFor(field)}' did not get the keyboard, so nothing was typed");
    }

    /// <summary>
    /// A page that draws itself anew can wipe out what was typed into it a moment ago. It is typed once more then, before
    /// the step that would use it.
    /// </summary>
    private async Task TypeLostTextAgainAsync(StepRun run, CancellationToken ct)
    {
        if (run.Typed is not { } typed || run.Watch.LostText(typed.Field, typed.Text) is not { } field) return;
        run.Typed = null;
        Trace?.Invoke("step", $"'{ScreenReceipt.NameFor(field)}' has lost its text, so it is typed again");
        await TypeAsync(run, field, typed.Text, replaceAll: false, _state.BackgroundModeEnabled, ct).ConfigureAwait(false);
    }

    /// <summary>Gives a control what it should hold: a switch its state, a list one of its options, a field its text.</summary>
    private async Task<SingleExecResult> SetControlAsync(StepRun run, ActionStep step, AXNodeSnapshot control, bool bg, CancellationToken ct)
    {
        string name = $"'{ScreenReceipt.NameFor(control)}'", value = step.Text ?? string.Empty;
        if (DateField.IsOne(control.Role)) return await WriteDateAsync(run, control, value, ct).ConfigureAwait(false);
        bool isMenuSwitch = TargetResolver.NormalizedRole(control.Role) == "menuitem" && TargetResolver.OnOrOff(control.Value) is not null;
        if ((TargetResolver.IsSwitch(control) || isMenuSwitch) && TargetResolver.OnOrOff(value) is { } wanted)
        {
            if (TargetResolver.OnOrOff(control.Value) is not { } state) return new(false, $"{name} does not say whether it is on. Press it only if the picture shows that it is not {(wanted ? "on" : "off")}");
            if (state == wanted) return new(true, $"{name} is already {(wanted ? "on" : "off")}");
            run.Watch.MayPressSwitch(control);
            return await SaysItsStateAsync(run, control, await PressControlAsync(run, control, bg, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        }

        // One of several to choose from. A press chooses it, and only another one takes its place.
        if (TargetResolver.NormalizedRole(control.Role) == "radiobutton" && (TargetResolver.OnOrOff(value) is not null || NameMatching.Fit(value, control.Title) == NameFit.Same))
        {
            if (TargetResolver.OnOrOff(value) == false) return new(false, $"{name} goes off by itself when another one is chosen. Press that one");
            return TargetResolver.OnOrOff(control.Value) == true ? new(true, $"{name} is chosen already") : await PressControlAsync(run, control, bg, ct).ConfigureAwait(false);
        }

        // A cell of a sheet: gone to, written and left with Enter, the way a person does it.
        if (IsSheetCell(control))
        {
            if (value.Length == 0) return await EmptyCellAsync(run, control, bg, ct).ConfigureAwait(false);
            var written = await TypeAsync(run, control, value, replaceAll: false, bg, ct).ConfigureAwait(false);
            if (!written.Ok) return written;
            _input.PressKey("enter");
            return new(true, $"wrote it into {name}", LastClickLogical: control.Center, IsInCells: true);
        }

        // The field over a sheet that says which cell is chosen. Benson goes to the cell itself, or what comes next would wait for the keyboard to leave that field.
        if (!bg && SaysWhichCellIsChosen(run.Watch.Now, control) && CellAddress.Chosen(value) is { } address)
        {
            var several = CellRange.Parse(address);
            if ((several is not { } range || range.Right + range.Down <= CellRange.MostSteps) && _ax.FindCell(several?.First.ToString() ?? address) is { } cell)
            {
                var went = several is { } cells ? await MarkCellsAsync(run, cell, cells, bg, ct).ConfigureAwait(false) : await PressControlAsync(run, cell, bg, ct).ConfigureAwait(false);
                run.Watch.KeyboardLeft();
                // An Enter after this was meant for the field.
                run.Entered = went.Ok;
                return went;
            }
        }

        // As if it were typed: an Enter or Tab after this belongs to the field. A background task leaves the keyboard alone.
        bool isField = TargetResolver.TakesTyping(control.Role);
        if (isField) control = run.Watch.WithValue(control);
        // The next step may count on the keyboard going on by itself, and that only comes with typing.
        bool passesOn = isField && !bg && value.Length > 0 && run.Watch.MayPassOn(control);
        // Writing the same text again would only lose what is marked in it.
        if (isField && !passesOn && !control.NeedsEnter && control.IsFocused && value.Length > 0 && value == control.Value) return new(true, $"{name} already reads '{value}'");
        bool isInIt = isField && !bg && await GoIntoAsync(run, control, bg, ct).ConfigureAwait(false) is null;
        var set = passesOn ? new(false, $"{name} has to be typed into") : _ax.SetValue(control, value, bg);
        // Some apps say yes and leave everything as it was.
        if (set.Ok && (!control.NeedsEnter || isInIt) &&
            (isField ? await run.Watch.TookValueAsync(control, value, ct).ConfigureAwait(false) : value == control.Value || run.Watch.ReadValue(control) is not { } now || now != control.Value))
        {
            if (isField && value.Length == 0) return await SaysWhatIsLeftAsync(run, control, ct).ConfigureAwait(false);
            NoteTypedText(value, replaces: true);
            return control.NeedsEnter ? await EnterValueAsync(run, control, value, ct).ConfigureAwait(false) : new(true, set.Output);
        }
        if (OpensAList(control))
        {
            var chosen = await ChooseOptionAsync(run, control, value, bg, ct).ConfigureAwait(false);
            if (chosen.Ok) NoteTypedText(value, replaces: true);
            return chosen;
        }
        if (!isField) return new(false, set.Ok ? $"{name} did not take the value" : set.Output);
        if (value.Length == 0) return await EmptyAsync(run, control, bg, isInIt, ct).ConfigureAwait(false);
        // Then the way a person does it: click into the field, mark everything, type.
        var typed = await TypeAsync(run, control, value, replaceAll: true, bg, ct, isInIt).ConfigureAwait(false);
        if (typed.Ok && control.NeedsEnter) return await EnterValueAsync(run, control, value, ct).ConfigureAwait(false);
        // Meant for the size of a text box, "60" can end up as its text. Said plainly, the model sees that and takes it back.
        return typed.Ok ? typed with { Output = $"{typed.Output}, which is now the whole text of {name}" } : typed;
    }

    /// <summary>Marks everything in a field and deletes it.</summary>
    /// <param name="isInIt">A step or the app has brought the keyboard there already.</param>
    private async Task<SingleExecResult> EmptyAsync(StepRun run, AXNodeSnapshot field, bool bg, bool isInIt, CancellationToken ct)
    {
        if (!isInIt && await GoIntoAsync(run, field, bg, ct).ConfigureAwait(false) is { } problem) return problem;
        if (_ax.IsSecureInputEnabled()) return new(false, "Blocked: password field focused.");
        if (!await run.Watch.HasKeyboardAsync(field, ct).ConfigureAwait(false)) return new(false, NothingDeleted(field));
        run.Watch.BeforeTyping();
        _input.PressHotkey(["ctrl", "a"]);
        _input.PressKey("delete");
        run.Watch.WasUsed(field);
        return await SaysWhatIsLeftAsync(run, field, ct).ConfigureAwait(false);
    }

    private async Task<SingleExecResult> EmptyCellAsync(StepRun run, AXNodeSnapshot cell, bool bg, CancellationToken ct)
    {
        var there = await PressControlAsync(run, cell, bg, ct).ConfigureAwait(false);
        if (!there.Ok) return there;
        run.Watch.KeyboardWentTo(null);
        if (_ax.IsSecureInputEnabled()) return new(false, "Blocked: password field focused.");
        long start = Environment.TickCount64;
        while (_ax.IsCellChosen() == false)
        {
            if (IsInterrupted || Environment.TickCount64 - start >= ScreenWatch.KeyboardMs) return new(false, NothingDeleted(cell));
            await Task.Delay(20, ct).ConfigureAwait(false);
        }
        _input.PressKey("delete");
        _input.PressKey("enter");
        return new(true, $"emptied '{ScreenReceipt.NameFor(cell)}'", LastClickLogical: cell.Center, IsInCells: true);
    }

    private static string NothingDeleted(AXNodeSnapshot at) => $"'{ScreenReceipt.NameFor(at)}' did not get the keyboard, so nothing was deleted";

    private static async Task<SingleExecResult> SaysWhatIsLeftAsync(StepRun run, AXNodeSnapshot field, CancellationToken ct)
    {
        string? left = await run.Watch.LeftInAsync(field, ct).ConfigureAwait(false);
        var (ok, detail) = EmptiedField.Told($"'{ScreenReceipt.NameFor(field)}'", field.Value, left, TargetResolver.IsNumberField(field.Role));
        return new(ok, detail);
    }

    /// <summary>Makes the app take what was just written into a field, and tells what the field says then.</summary>
    private async Task<SingleExecResult> EnterValueAsync(StepRun run, AXNodeSnapshot field, string value, CancellationToken ct)
    {
        string name = $"'{ScreenReceipt.NameFor(field)}'";
        _input.PressKey("enter");
        run.Entered = true;
        run.Typed = null;
        run.Watch.KeyboardLeft();
        string? reads = await run.Watch.ReadEnteredAsync(field, value, ct).ConfigureAwait(false);
        // A size box is empty when nothing is marked that could have a size, or several sizes at once.
        if (string.IsNullOrEmpty(reads))
            return string.IsNullOrEmpty(field.Value) ? new(true, $"wrote it into {name} and pressed Enter") : new(false, $"wrote '{value}' into {name} and pressed Enter, but it shows nothing now. What it is for may not be marked any more");
        bool isOld = reads == field.Value && NameMatching.Fit(value, reads) == NameFit.None;
        return new(!isOld, isOld ? $"wrote '{value}' into {name} and pressed Enter, but it still reads '{reads}'" : $"{name} now reads '{reads}'");
    }

    /// <summary>
    /// Goes through menus the way a person does, for apps that fill a menu only when it opens: a press on each, and then on
    /// the command. Null when the first menu is not in the window.
    /// </summary>
    private async Task<SingleExecResult?> PressThroughMenusAsync(StepRun run, IReadOnlyList<string> path, CancellationToken ct)
    {
        var watch = run.Watch;
        if (path.Count < 2 || TargetResolver.BestMatch(path[0], watch.Now.Nodes) is not { Ties: 0, Fit: NameFit.Same, Node: { IsEnabled: not false } menu } ||
            TargetResolver.NormalizedRole(menu.Role) is not ("menuitem" or "menubutton" or "button")) return null;
        for (int i = 0; i < path.Count; i++)
        {
            string opened = string.Join(" > ", path.Take(i));
            if (i > 0)
            {
                await watch.EffectAsync(null, ct).ConfigureAwait(false);
                var found = await watch.FindAsync(path[i], null, null, orLonger: false, ScreenWatch.NameMs, null, ct).ConfigureAwait(false);
                // The user was asked about the words of the step, and not about another name. The menu stays open for the next look.
                if (found.Node is not { InPopup: true } next || NameMatching.Fit(path[i], NameMatching.WithoutKeys(next.Title)) != NameFit.Same)
                    return new(false, $"'{opened}' is open now, and has no '{path[i]}' that could be pressed. See what is in it");
                menu = next;
                watch.BeforeInput(Expected.Change, menu, menu.Center, _input.CurrentMouseLocation());
            }
            Aimed(new StepTarget { At = menu.Center });
            var pressed = await PressControlAsync(run, menu, bg: false, ct).ConfigureAwait(false);
            watch.AfterInput();
            if (!pressed.Ok) return pressed;
        }
        return new(true, $"Chose '{string.Join(" > ", path)}'");
    }

    /// <summary>A press on it opens a list or a menu, and only what is pressed there does something.</summary>
    private static bool OnlyOpens(AXNodeSnapshot control) =>
        control.OpensMenu || TargetResolver.NormalizedRole(control.Role) is "combobox" or "menubutton" || (TargetResolver.NormalizedRole(control.Role) == "menuitem" && control.IsExpanded is not null);

    /// <summary>A drop-down or a button with a menu. Its value is chosen from what it shows once it is open.</summary>
    private static bool OpensAList(AXNodeSnapshot? control) =>
        control is not null && (TargetResolver.NormalizedRole(control.Role) is "combobox" or "popupbutton" or "menubutton" or "splitbutton" || control.IsExpanded is not null);

    /// <summary>
    /// Sets a drop-down to one of its options and tells what it shows then. Many apps do that when they are asked to, without
    /// opening the list, and then it does not matter how far down the option is. Else the list is opened and the option
    /// pressed, the way a person does it.
    /// </summary>
    private async Task<SingleExecResult> ChooseOptionAsync(StepRun run, AXNodeSnapshot list, string words, bool bg, CancellationToken ct, bool isAgain = false)
    {
        var watch = run.Watch;
        string name = $"'{ScreenReceipt.NameFor(list)}'";
        if (IsSetTo(words, list.Value)) return new(true, $"{name} already reads '{list.Value}'");

        // A list with a single entry may be filled only when it opens.
        if (_ax.OptionsOf(list) is { Count: > 1 } told)
        {
            var known = told.Where(o => o.CanBeUsed).ToList();
            // Some are called what they are set to.
            if (string.IsNullOrEmpty(list.Value) && known.Exists(o => o.Title == list.Title)) list = list with { Value = list.Title };
            if (IsSetTo(words, list.Value)) return new(true, $"{name} already reads '{list.Value}'");
            if (TargetResolver.OptionCalled(words, known, anywhere: true) is not { Ties: 0, Node: var called }) return new(false, $"{name}: {NoOption(words, [.. known.Select(o => o.Title)])}");
            if (NotCalledThat(words, called) is { } problem) return problem;
            if (await TakeOptionAsync(run, list, called, bg, ct).ConfigureAwait(false) is { } taken) return taken;
        }

        bool isOpen = watch.IsListOpen(list);
        if (!isOpen)
        {
            if (isAgain) watch.BeforeInput(Expected.Change, list, list.Center, _input.CurrentMouseLocation());
            var opened = await PressControlAsync(run, list, bg, ct).ConfigureAwait(false);
            watch.AfterInput();
            if (!opened.Ok) return opened;
        }
        var found = await watch.FindOptionAsync(words, OptionsMs, ct, isOpen ? list : null, Turn).ConfigureAwait(false);
        if (!isOpen && !isAgain && found is { Option: null, Offered.Count: 0 } && _ax.Refresh(list) is { Known: true, Node: { IsExpanded: false } closed })
        {
            // The app says that it is closed still: the press was lost.
            Trace?.Invoke("step", $"{name} did not open and is pressed again");
            return await ChooseOptionAsync(run, closed, words, bg, ct, isAgain: true).ConfigureAwait(false);
        }
        if (found.Option is not { } option)
        {
            if (!found.HasClosed) _input.PressKey("escape");
            return new(false, found.Offered.Count == 0 ? $"opened {name}, but no options appeared"
                : $"opened {name}, but {NoOption(words, found.Offered)}{(found.GoesOn ? ". The list goes on after these" : string.Empty)}");
        }
        if (NotCalledThat(words, option) is { } other)
        {
            _input.PressKey("escape");
            return other;
        }
        Aimed(new StepTarget { At = option.Center });
        watch.BeforeInput(Expected.Change, option, option.Center, _input.CurrentMouseLocation());
        var chosen = await PressControlAsync(run, option, bg, ct).ConfigureAwait(false);
        watch.AfterInput();
        if (!chosen.Ok) return chosen;
        run.ChosenFrom = list;
        var (reads, hasMoved) = await watch.ReadChosenAsync(list, option, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(reads)) return new(true, $"chose '{option.Title}' from {name}", LastClickLogical: option.Center);
        // It can also move just before the press. Then it reads like the option that came under the pointer.
        bool isOther = reads != list.Value && found.Offered.Contains(reads) && NameMatching.Fit(option.Title, reads) != NameFit.Same;
        if ((hasMoved || isOther) && !isAgain)
        {
            Trace?.Invoke("step", $"{name} reads '{reads}' and not '{option.Title}': the list has moved, and it is chosen again");
            return await ChooseOptionAsync(run, (watch.Now.Nodes.FirstOrDefault(n => n.Key is not null && n.Key == list.Key) ?? list) with { Value = reads }, words, bg, ct, isAgain: true).ConfigureAwait(false);
        }
        if (isOther) return new(false, $"chose '{option.Title}' from {name}, but it reads '{reads}' now", LastClickLogical: option.Center);
        bool isOld = reads == list.Value && NameMatching.Fit(option.Title, reads) == NameFit.None;
        return new(!isOld, isOld ? $"chose '{option.Title}' from {name}, but it still reads '{reads}'" : $"{name} now reads '{reads}'", LastClickLogical: option.Center);

        void Turn(PointD at, int clicks)
        {
            Aimed(new StepTarget { At = at });
            _input.Scroll(0, -3 * clicks, at, bg);
            Trace?.Invoke("step", $"the wheel was turned by {clicks} over the open list");
        }
    }

    private static bool IsSetTo(string words, string? value) =>
        NameMatching.Fit(words, value) == NameFit.Same || (value is not null && ListDates.Choose(words, [value]) is { IsCertain: true });

    /// <summary>The user was asked about the words of the step, and not about a longer name that says that it commits to something.</summary>
    private static SingleExecResult? NotCalledThat(string words, AXNodeSnapshot option) =>
        NameMatching.Fit(words, option.Title) != NameFit.Same && DialogConsequencePolicy.SaysItCommits(option.Title)
            ? new(false, $"not chosen: the option is called '{option.Title}'. Use its full name if that is what the user wants")
            : null;

    /// <summary>What there is instead. Of a long list, the options that share the most words with the one that was asked for.</summary>
    private static string NoOption(string words, IReadOnlyList<string> offered)
    {
        const int most = 20;
        var asked = WordsOf(words);
        var closest = offered.Count <= most ? offered : [.. offered.OrderByDescending(o => WordsOf(o).Count(asked.Contains)).Take(most)];
        return $"no single option matches '{words}'. Options: {string.Join(", ", closest.Select(o => $"'{o}'"))}" + (offered.Count > most ? $" and {offered.Count - most} more" : string.Empty);

        static HashSet<string> WordsOf(string text) => new(TextWords().Matches(text).Select(m => m.Value), StringComparer.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex TextWords();

    /// <summary>Asks the app to choose this option. Null when that did not change what the drop-down says: then it has to be opened.</summary>
    private async Task<SingleExecResult?> TakeOptionAsync(StepRun run, AXNodeSnapshot list, AXNodeSnapshot option, bool bg, CancellationToken ct)
    {
        var watch = run.Watch;
        string name = $"'{ScreenReceipt.NameFor(list)}'";
        watch.BeforeInput(Expected.Change, list, list.Center, _input.CurrentMouseLocation());
        if (_ax.Press(option, bg) is { Ok: false } refused && !PressCheck.IsUncertain(refused.Output)) return null;
        watch.AfterInput();
        string? reads = (await watch.ReadChosenAsync(list, option, ct).ConfigureAwait(false)).Says;
        if (string.IsNullOrEmpty(reads))
        {
            // It does not say what it is set to, but its options may. One that is gone has led to another page.
            var now = _ax.OptionsOf(list).FirstOrDefault(o => o.Key is not null && o.Key == option.Key);
            return now is null || now.IsSelected == true ? new(true, $"chose '{option.Title}' from {name}", LastClickLogical: list.Center) : null;
        }
        if (NameMatching.Fit(option.Title, reads) == NameFit.None)
        {
            if (reads == list.Value) return null;
            // Something else than its option, which can be short for it. The option knows whether it is the one.
            if (_ax.OptionsOf(list).Any(o => o.IsSelected == true && o.Key is not null && o.Key == option.Key)) return new(true, $"chose '{option.Title}' from {name}", LastClickLogical: list.Center);
        }
        return new(true, $"{name} now reads '{reads}'", LastClickLogical: list.Center);
    }

    // ---------------- looking for words ----------------

    /// <summary>Waits until words show up in the window, in the app's list first and in the picture after a moment.</summary>
    private async Task<bool> SeesWordsAsync(ScreenWatch watch, string expected, int limit, CancellationToken ct)
    {
        var words = CompletionCheck.SearchTerms(expected);
        if (words.Count == 0) return true;
        return await watch.SeesAsync(words, limit, async token =>
        {
            foreach (string w in words)
                if (await _vision.FindTextOnScreenAsync(w, _state.EnablePrivacyShield, ct: token).ConfigureAwait(false) is not null) return true;
            return false;
        }, ct).ConfigureAwait(false);
    }
}
