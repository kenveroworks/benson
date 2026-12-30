using Benson.Core.Accessibility;
using System.Diagnostics;
using Benson.Core.Ink;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>Benson's own drawings, as the model asks for them and is told of them.</summary>
public sealed partial class JarvisOrchestrator
{
    /// <summary>Draws what the model asked for, exactly on what it marks. More for the same task adds to what is there.</summary>
    /// <param name="shown">The window as the model saw it, for the controls it names by number.</param>
    /// <returns>
    /// What was drawn, and what the model is told: the screenshots leave Benson's drawings out, so this is how it knows
    /// that they are there, and how big. And what it is told of marks for something that is not on the screen.
    /// </returns>
    private async Task<(List<HUDDrawing> Drawn, string? Told, string? NotDrawn)> DrawAsync(
        IReadOnlyList<PlanAnnotation>? asked, CapturedFrame? frame, ModelCoordinateSpace space, AccessibilitySnapshot shown, Guid task, CancellationToken ct)
    {
        if (asked is not { Count: > 0 }) return ([], null, null);
        var (drawn, shapes, missing) = await PlaceDrawingsAsync(asked, frame, space, shown, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!IsActiveTask(task)) return ([], null, null);
        string? notDrawn = missing.Count > 0 ? NothingToMark(missing) : null;
        if (drawn.Count == 0)
        {
            _state.AppendLog($"Drawing: none of the {asked.Count} shapes has a place on the screen");
            return ([], null, notDrawn);
        }
        _state.Draw(drawn, task);
        string all = asked.Count > shapes ? $" of {asked.Count}" : string.Empty;
        string told = $"drew {shapes}{all} shapes, and the user sees them";
        _state.AppendLog($"Drawing: {told}, {_state.Drawings.Count} on screen");
        return (drawn, told + SizesOfWords(drawn, frame, space), notDrawn);
    }

    private static string NothingToMark(IEnumerable<string> names) =>
        $"{string.Join(", ", names.Distinct().Take(5).Select(name => $"'{OrchestratorHelpers.TrimDrawingLabel(name)}'"))} not found on the screen, so nothing is drawn there. Take the `id` of a control in the list, or `x`, `y`";

    /// <summary>One step of the kind `draw`. The first of a reply decides what stays of the drawings before it, the others add to it.</summary>
    private async Task<SingleExecResult> DrawStepAsync(PlanAnnotation asked, StepRun run, CapturedFrame? frame, ModelCoordinateSpace space, CancellationToken ct)
    {
        var (drawn, _, missing) = await PlaceDrawingsAsync([asked], frame, space, run.Watch.Seen, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (drawn.Count == 0) return new(false, missing.Count > 0 ? NothingToMark(missing) : NoPlaceToDraw);
        if (run.HasDrawn) _state.AddDrawings(drawn);
        else _state.Draw(drawn, CurrentTask());
        run.HasDrawn = true;
        return new(true, $"drew {asked.Kind} on screen, and the user sees it" + SizesOfWords(drawn, frame, space));
    }

    /// <summary>A small moving picture. The user's AI writes it on the side while the task waits, so that what is said next fits it.</summary>
    private async Task<SingleExecResult> AnimateAsync(ActionStep step, CapturedFrame? frame, ModelCoordinateSpace space, CancellationToken ct)
    {
        string asked = (step.Text ?? step.Label ?? string.Empty).Trim(), said = WhatTheySaid();
        if (asked.Length == 0) return new(false, "missing `text`: what it shows and what moves");
        if (SideRoute(ModelTier.Fast) is not { } route) return new(false, "no model is set up");
        PointD middle;
        if (step is { X: { } x, Y: { } y } && double.IsFinite(x) && double.IsFinite(y)) middle = frame is { EncodedSize: { Width: > 0, Height: > 0 } } ? OrchestratorHelpers.ToLogicalPoint(frame, x, y, space) : new PointD(x, y);
        else if ((frame?.LogicalBounds ?? _state.GetDisplays?.Invoke().FirstOrDefault()) is { IsEmpty: false } display) middle = display.Center;
        else return new(false, "no display to draw on");
        string words = said.Length == 0 || said == asked ? asked : $"{asked}\n\nIn the user's own words: {said}";
        var task = CurrentTask();
        HUDDrawing Drawing(InkMotion motion, bool persist) =>
            new(Guid.NewGuid(), HUDDrawingKind.Animation, middle.X, middle.Y, Width: motion.Paper.Width, Height: motion.Paper.Height, Label: motion.Title, Persist: persist) { Motion = motion };
        // Its sheet is there at once. The user can drag it out of the way while the model still writes.
        var sheet = AnimationWriter.BeingMade is { } sign ? Drawing(sign, persist: true) : null;
        if (sheet is not null) _state.Draw([sheet], task);
        void TakeSheetAway()
        {
            if (_state.Drawings.FirstOrDefault(item => item.Id == sheet?.Id)?.Placed is not { } there) return;
            middle = new PointD(there.X, there.Y);
            _state.RemoveDrawings(new HashSet<Guid> { there.Id });
        }
        try { return await WriteAsync().ConfigureAwait(false); }
        finally { TakeSheetAway(); }

        async Task<SingleExecResult> WriteAsync()
        {
            // It rarely runs out of room or writes what can't be read, and then does well the second time.
            foreach (bool isSecondTry in new[] { false, true })
            {
                if (SpendingGuard.IsOverDailyLimit(_state.TodaySpendUsd, _state.SpendLimitTodayUsd)) return new(false, "today's spending limit is reached");
                long began = Stopwatch.GetTimestamp();
                SideRequest.Reply reply;
                try { reply = await AskAside(AnimationWriter.Request(RedactIfEnabled(words), route, isSecondTry), ct).ConfigureAwait(false); }
                catch (Exception ex) when (!ct.IsCancellationRequested) { return new(false, $"no animation: {SideRequest.Explain(ex)}"); }
                Paid(reply, route);
                var motion = InkMotion.Read(reply.Text) is { } read && read.IsQuick() ? read : null;
                _state.AppendLog($"Animation: {reply.Text.Length} characters in {Stopwatch.GetElapsedTime(began).TotalSeconds:0} s, {SpendingGuard.FormatUsd(reply.Usage?.EstimatedUsd ?? 0)}{(motion is null ? ", can't be read" : string.Empty)}");
                ct.ThrowIfCancellationRequested();
                if (motion is null) continue;
                TakeSheetAway();
                _state.Draw([Drawing(motion, step.Persist ?? false)], task);
                return new(true, $"the animation{(motion.Title is { } title ? $" \"{title}\"" : string.Empty)} runs on screen, and the user sees it");
            }
            return new(false, "the animation could not be made");
        }
    }

    private const string NoPlaceToDraw = "say where it goes: the `id` of a control, the words in `target`, or `x`, `y`";

    private Task<PlacedDrawings> PlaceDrawingsAsync(
        IReadOnlyList<PlanAnnotation> asked, CapturedFrame? frame, ModelCoordinateSpace space, AccessibilitySnapshot shown, CancellationToken ct)
    {
        bool privacyEnabled = _state.EnablePrivacyShield;
        var lines = frame is { DHash: not 0 } ? _vision.CachedOcrLinesForFrame(frame.DHash, frame.LogicalBounds) : null;
        return DrawingTargets.PlaceAsync(asked, frame, space, lines, shown.Nodes, privacyEnabled, Search, LineAt, CellAt);

        RectD? CellAt(string name)
        {
            // A list that lies over the sheet can have an "A4" of its own.
            if (shown.Nodes.Any(n => n.InPopup)) return null;
            var several = CellRange.Parse(name);
            if (_ax.FindCell(several?.First.ToString() ?? name) is not { } first) return null;
            return several is not { } cells ? first.Frame : _ax.FindCell(cells.Last.ToString())?.Frame.Union(first.Frame);
        }
        async Task<RectD?> Search(string words, PointD? near)
        {
            try { return (await _vision.FindTextOnScreenAsync(words, privacyEnabled, near, ct: ct).ConfigureAwait(false))?.Frame; }
            catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
        }
        async Task<RectD?> LineAt(PointD place)
        {
            try
            {
                var read = await _vision.ExtractOcrTargetsAsync(privacyEnabled, accurate: false, ct).ConfigureAwait(false);
                return read.FirstOrDefault(line => line.LogicalBounds.InsetBy(-4, -3).Contains(place))?.LogicalBounds;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
        }
    }

    /// <summary>What words that stand on their own really measure, so that the model doesn't say they are bigger when they are not.</summary>
    private string SizesOfWords(IReadOnlyList<HUDDrawing> drawn, CapturedFrame? frame, ModelCoordinateSpace space)
    {
        if (_state.MeasureInk is not { } measure || InkPage.IsDiagram(drawn)) return string.Empty;
        var (sx, sy) = OrchestratorHelpers.ModelScaleFactors(frame, space);
        if (sx <= 0 || sy <= 0) return string.Empty;
        var sizes = new List<string>();
        foreach (var item in drawn.Where(item => item is { Kind: HUDDrawingKind.Label, Label.Length: > 0 }).Take(3))
        {
            var z = measure(item.Label!, InkPage.LettersFilling(item, measure) ?? InkPage.WordSize - 2);
            sizes.Add(OrchestratorHelpers.FormatModelPoint(new PointD(z.Width / sx, z.Height / sy), space));
        }
        return sizes.Count == 0 ? string.Empty
            : $". The words measure {string.Join(", ", sizes)}; `width` and `height` of a label make them bigger or smaller";
    }

    /// <summary>The step `move_drawings`: their center goes to a place, or as near to it as the display allows.</summary>
    private SingleExecResult MoveDrawings(ActionStep step, StepRun run, CapturedFrame? frame, ModelCoordinateSpace space)
    {
        if (_state.Drawings.Count == 0) return new(false, "nothing is drawn on screen");
        if (step.X is not { } x || step.Y is not { } y || !double.IsFinite(x) || !double.IsFinite(y))
            return new(false, "missing `x`, `y`: where the center of the drawings goes");
        var to = frame is { EncodedSize: { Width: > 0, Height: > 0 } } ? OrchestratorHelpers.ToLogicalPoint(frame, x, y, space) : new PointD(x, y);
        IReadOnlyList<RectD> displays = _state.GetDisplays?.Invoke() ?? (frame is null ? [] : [frame.LogicalBounds]);
        var (dx, dy) = DrawingsOnScreen.Shift(_state.Drawings, to, displays);
        if (double.Hypot(dx, dy) < 1) return new(true, "the drawings are already as far that way as the screen allows");
        _state.MoveDrawings(dx, dy);
        return new(true, $"moved the drawings, center now {run.PlaceInWords(DrawingsOnScreen.BoundsOf(_state.Drawings).Center)}");
    }

    /// <summary>What the model is told of the drawings with every new look at the screen. Null when there are none in sight.</summary>
    private DrawingsNote? NoteOnDrawings(CapturedFrame? frame, ModelCoordinateSpace space, Guid task) =>
        DrawingsOnScreen.Describe(_state.Drawings, frame, space, justDrawn: HasDrawnFor(task));

    private bool HasDrawnFor(Guid task) => _state.Drawings.Count > 0 && Equals(_state.DrawingsMadeBy, task);
}
