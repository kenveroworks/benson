using Benson.Core.Ink;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>What was placed for a reply. One shape can take several strokes of the pen.</summary>
/// <param name="Shapes">How many of the shapes that were asked for have a place.</param>
/// <param name="Missing">What the others were to mark, and what is nowhere on the screen.</param>
public sealed record PlacedDrawings(List<HUDDrawing> Drawings, int Shapes, List<string> Missing);

/// <summary>
/// Puts marks exactly onto what they mark: the control or the text that the model names. The shapes of a diagram stay
/// where they were put, even when its words can also be read somewhere on the screen.
/// </summary>
public static class DrawingTargets
{
    /// <summary>Text that is further away than this is another one with the same words.</summary>
    private const double Reach = 160;

    internal const int Most = 100;

    /// <summary>A box around something and an arrow to it, so that the eye finds it.</summary>
    public const string Point = "point";

    /// <param name="lines">Text that was read in the picture the model has. Null when nobody has read it yet.</param>
    /// <param name="controls">What the app lists, as the model saw it.</param>
    /// <param name="search">Reads the screen for some words, the ones nearest to a point. Only used without <paramref name="lines"/>.</param>
    /// <param name="lineAt">Reads the screen for the line of text at a place. Only used without <paramref name="lines"/>.</param>
    /// <param name="cellAt">The cell of a sheet, or several, with an address such as "C2" or "A1:B4". Null for any other name.</param>
    public static async Task<PlacedDrawings> PlaceAsync(
        IReadOnlyList<PlanAnnotation>? asked, CapturedFrame? frame, ModelCoordinateSpace space,
        IReadOnlyList<OcrLine>? lines, IReadOnlyList<AXNodeSnapshot> controls, bool privacyEnabled, Func<string, PointD?, Task<RectD?>>? search = null,
        Func<PointD, Task<RectD?>>? lineAt = null, Func<string, RectD?>? cellAt = null)
    {
        var specs = new List<PlanAnnotation>();
        var drawings = new List<HUDDrawing>();
        var missing = new List<string>();
        RectD? screen = frame is { LogicalBounds.IsEmpty: false } ? frame.LogicalBounds : null;
        IReadOnlyList<OcrLine> read = screen is not null && lines is not null ? lines : [];
        int shapes = Math.Min(asked?.Count ?? 0, Most);
        foreach (var spec in WithWordsAtTheirMark((asked ?? []).Take(Most)))
        {
            if ((spec.HasPlace ? Drawn(spec) : await ByNameAsync(spec).ConfigureAwait(false)) is not { } drawing)
            {
                shapes--;
                if (spec is { HasPlace: false, HasTarget: true }) missing.Add(spec.TargetText ?? spec.EndTargetText ?? $"control {spec.AxId}");
                continue;
            }
            specs.Add(spec);
            drawings.Add(drawing);
        }
        async Task<HUDDrawing> There(int i) =>
            await OnTargetAsync(specs[i], drawings[i], Find, KnownAt, frame).ConfigureAwait(false)
            ?? (IsSpot(specs[i]) && await WhatIsAt(new RectD(drawings[i].X, drawings[i].Y, drawings[i].Width, drawings[i].Height).Center).ConfigureAwait(false) is { } thing ? On(drawings[i], thing, frame) : null)
            ?? OrchestratorHelpers.SnapDrawingsToOcr([drawings[i]], frame, read, privacyEnabled, specs[i].HasTarget)[0];
        async Task<RectD?> Find(string? text, PointD? near)
        {
            string words = (text ?? string.Empty).Trim();
            if (words.Length < 2 || frame is null) return null;
            RectD? found = null;
            if (read.Count > 0) found = PrivacyRedactor.SearchLines(read, words, frame.LogicalBounds, privacyEnabled, near)?.Frame;
            else if (lines is null && search is not null) found = await search(words, near).ConfigureAwait(false);
            return found is { } place && (near is not { } at || place.Center.DistanceTo(at) <= Reach) ? place : null;
        }
        RectD? ControlAt(int number) =>
            controls.FirstOrDefault(n => n.Number == number) is { } control ? InSight(control) : null;
        RectD? InSight(AXNodeSnapshot control) =>
            !control.IsOutOfView && control.Frame is { Width: >= 4, Height: >= 4 } box && (screen is not { } all || !box.Intersect(all).IsEmpty) ? box : null;
        RectD? CellAt(string? name) => string.IsNullOrWhiteSpace(name) ? null : cellAt?.Invoke(name.Trim());
        RectD? KnownAt(PlanAnnotation spec) => (spec.AxId is { } number ? ControlAt(number) : null) ?? CellAt(spec.TargetText);
        async Task<RectD?> Called(string? name) =>
            string.IsNullOrWhiteSpace(name) ? null
            : CellAt(name) is { } cell ? cell
            : (TargetResolver.BestMatch(name, controls, orLonger: true) ?? TargetResolver.DifferingInSigns(name, controls)) is { } match && InSight(match.Node) is { } box ? box
            : await Find(name, near: null).ConfigureAwait(false);
        // Something small: the page or the text around the place is not what a point is for.
        async Task<RectD?> WhatIsAt(PointD spot)
        {
            RectD all = screen ?? RectD.Empty;
            bool IsSmall(RectD r) => r.Height <= 120 && r.Width <= all.Width * 0.4;
            var there = controls.Select(InSight).OfType<RectD>().Where(r => r.Contains(spot) && IsSmall(r)).ToList();
            if (there.Count > 0) return there.MinBy(static r => r.Area);
            var line = read.Count > 0 ? PrivacyRedactor.TextAt(read, spot, all) : lines is null && lineAt is not null ? await lineAt(spot).ConfigureAwait(false) : null;
            return line is { } text && IsSmall(text) ? text : null;
        }
        HUDDrawing? Drawn(PlanAnnotation spec)
        {
            // The place of a point is its middle, or two corners, like that of a circle.
            bool isPoint = IsPoint(spec);
            if (OrchestratorHelpers.MapDrawings([isPoint ? spec with { Kind = "circle" } : spec], frame, space) is not [var item]) return null;
            return isPoint ? item with { Kind = HUDDrawingKind.Box, X = item.X - item.Width / 2, Y = item.Y - item.Height / 2 } : item;
        }
        // Nothing but a name says where it goes, so without that thing it goes nowhere.
        async Task<HUDDrawing?> ByNameAsync(PlanAnnotation spec)
        {
            if (Drawn(spec with { X = 0, Y = 0, EndX = null, EndY = null, Width = null, Height = null }) is not { } item) return null;
            bool isPath = item.Kind is HUDDrawingKind.Arrow or HUDDrawingKind.Line;
            var first = (spec.AxId is { } number ? ControlAt(number) : null) ?? await Called(spec.TargetText).ConfigureAwait(false);
            var second = await Called(spec.EndTargetText).ConfigureAwait(false);
            if (isPath && first is { } from && !string.IsNullOrWhiteSpace(spec.EndTargetText))
                return second is { } to ? Along(item, EdgeOf(from, to.Center), EdgeOf(to, from.Center)) : null;
            if ((first ?? second) is not { } target) return null;
            if (!isPath) return On(item, target, frame);
            return WayTo(target, screen) is { } way ? Along(item, way.From, way.To) : null;
        }

        var placed = new List<HUDDrawing>();
        for (int i = 0; i < drawings.Count; i++)
        {
            var there = specs[i] is { HasTarget: true, HasPlace: true } ? await There(i).ConfigureAwait(false) : drawings[i];
            placed.Add(there == drawings[i] && specs[i].HasPlace && !IsPoint(specs[i]) ? there : there with { IsOnTarget = true });
        }
        if (!InkPage.IsDiagram(placed))
            for (int i = 0; i < drawings.Count; i++)
                if (!specs[i].HasTarget) placed[i] = (await There(i).ConfigureAwait(false)) with { IsOnTarget = placed[i].IsOnTarget };
        return new([.. placed.SelectMany((item, i) => IsPoint(specs[i]) ? PointAt(item, IsItsName(specs[i]) ? null : item.Label, screen) : [item])], shapes, missing);

        bool IsItsName(PlanAnnotation spec) =>
            new[] { spec.TargetText, controls.FirstOrDefault(n => n.Number == spec.AxId)?.Title }.Any(name => NameMatching.Fit(spec.Label, name) == NameFit.Same);
    }

    /// <summary>A point that says a place and nothing else.</summary>
    private static bool IsSpot(PlanAnnotation spec) => IsPoint(spec) && spec is { HasPlace: true, EndX: null, EndY: null, Width: null, Height: null };

    private static bool IsPoint(PlanAnnotation spec) => string.Equals(spec.Kind?.Trim(), Point, StringComparison.OrdinalIgnoreCase);

    /// <summary>Words for something that the reply marks anyway stand at that mark. Alone they stand at an arrow to it, not on top of it.</summary>
    private static IEnumerable<PlanAnnotation> WithWordsAtTheirMark(IEnumerable<PlanAnnotation> asked)
    {
        var all = asked.ToList();
        foreach (var words in all.Where(a => a is { HasPlace: false, HasTarget: true } && IsLabel(a)).ToList())
        {
            int mark = all.FindIndex(a => a is { HasPlace: false } && !IsLabel(a) && string.IsNullOrWhiteSpace(a.Label) && a.AxId == words.AxId && a.TargetText == words.TargetText);
            if (mark >= 0) all[mark] = all[mark] with { Label = words.Label };
            else all.Add(words with { Kind = "arrow" });
            all.Remove(words);
        }
        return all;

        static bool IsLabel(PlanAnnotation a) => string.Equals(a.Kind?.Trim(), "label", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The box, and an arrow to it with the words at its tail. Only the box when it fills the screen.</summary>
    private static HUDDrawing[] PointAt(HUDDrawing box, string? words, RectD? screen)
    {
        if (WayTo(new RectD(box.X, box.Y, box.Width, box.Height), screen) is not { } way) return [box with { Label = words }];
        return [box with { Label = null }, Along(box with { Id = Guid.NewGuid(), Kind = HUDDrawingKind.Arrow, Label = words }, way.From, way.To)];
    }

    /// <summary>From the side where the middle of the screen is, as there is always room, to just outside of it.</summary>
    private static (PointD From, PointD To)? WayTo(RectD target, RectD? screen)
    {
        const double length = 90, gap = 7, margin = 30;
        double dx = 1, dy = 1;
        if (screen is { } all && all.Center.DistanceTo(target.Center) > 40) (dx, dy) = (all.Center.X - target.MidX, all.Center.Y - target.MidY);
        double size = double.Hypot(dx, dy);
        (dx, dy) = (dx / size, dy / size);
        double edge = Math.Min(target.Width / 2 / Math.Max(Math.Abs(dx), 1e-6), target.Height / 2 / Math.Max(Math.Abs(dy), 1e-6)) + gap;
        PointD to = new(target.MidX + dx * edge, target.MidY + dy * edge), from = new(to.X + dx * length, to.Y + dy * length);
        return screen is { } s && !s.InsetBy(margin, margin).Contains(from) ? null : (from, to);
    }

    private static HUDDrawing Along(HUDDrawing item, PointD from, PointD to) => item with { X = from.X, Y = from.Y, EndX = to.X, EndY = to.Y };

    /// <summary>The drawing on the control or the text it is about. Null when there is none.</summary>
    private static async Task<HUDDrawing?> OnTargetAsync(
        PlanAnnotation spec, HUDDrawing item, Func<string?, PointD?, Task<RectD?>> find, Func<PlanAnnotation, RectD?> knownAt, CapturedFrame? frame)
    {
        RectD? control = knownAt(spec);
        // Without a target its own name may be what it is about.
        string? wanted = spec.TargetText ?? (spec.Label is { Length: <= 48 } && item.Kind != HUDDrawingKind.Label ? spec.Label : null);

        if (item.Kind is HUDDrawingKind.Arrow or HUDDrawingKind.Line)
        {
            PointD start = new(item.X, item.Y), end = new(item.EndX ?? item.X, item.EndY ?? item.Y);
            RectD? atStart = null, atEnd = null;
            if (!string.IsNullOrWhiteSpace(spec.EndTargetText))
            {
                atStart = await find(wanted, start).ConfigureAwait(false);
                atEnd = await find(spec.EndTargetText, end).ConfigureAwait(false);
            }
            else
            {
                atEnd = await find(wanted, end).ConfigureAwait(false);
                if (atEnd is null) atStart = await find(wanted, start).ConfigureAwait(false);
            }
            if (control is { } known)
            {
                if (known.Center.DistanceTo(end) <= known.Center.DistanceTo(start) && atEnd is null) atEnd = known;
                else atStart ??= known;
            }
            if (atStart is null && atEnd is null) return null;
            if (item.EndX is null)
            {
                // One place and one thing: from there to it, or simply to it when that is where it is.
                var only = (atEnd ?? atStart)!.Value;
                if (!only.InsetBy(-24, -24).Contains(start)) return Along(item, start, EdgeOf(only, start));
                return WayTo(only, frame is { LogicalBounds.IsEmpty: false } ? frame.LogicalBounds : null) is { } way ? Along(item, way.From, way.To) : null;
            }
            if (atStart is { } first) start = EdgeOf(first, end);
            if (atEnd is { } last) end = EdgeOf(last, start);
            return Along(item, start, end);
        }

        bool isCentered = item.Kind is HUDDrawingKind.Circle or HUDDrawingKind.Ripple or HUDDrawingKind.Label;
        var middle = isCentered ? new PointD(item.X, item.Y) : new PointD(item.X + item.Width * 0.5, item.Y + item.Height * 0.5);
        return (control ?? await find(wanted, middle).ConfigureAwait(false)) is { } target ? On(item, target, frame) : null;
    }

    /// <summary>The shape around, under or in the middle of something. Null when that is too small or out of sight.</summary>
    private static HUDDrawing? On(HUDDrawing item, RectD target, CapturedFrame? frame)
    {
        RectD Inside(RectD r)
        {
            if (frame is null || frame.LogicalBounds.IsEmpty) return r;
            var bounds = frame.LogicalBounds;
            return r.Intersect(bounds is { Width: > 24, Height: > 24 } ? bounds.InsetBy(8, 8) : bounds);
        }
        switch (item.Kind)
        {
            case HUDDrawingKind.Box:
            case HUDDrawingKind.Highlight:
            {
                var r = Inside(item.Kind == HUDDrawingKind.Box ? target.InsetBy(-8, -5) : target.InsetBy(-4, -2));
                return r is { Width: >= 8, Height: >= 12 }
                    ? item with { X = r.X, Y = r.Y, EndX = item.EndX is null ? null : r.Right, EndY = item.EndY is null ? null : r.Bottom, Width = r.Width, Height = r.Height }
                    : null;
            }
            case HUDDrawingKind.Underline:
            {
                var r = Inside(target);
                return r is { Width: >= 8, Height: >= 4 }
                    ? item with { X = r.X, Y = r.Y, EndX = r.Right, EndY = r.Bottom, Width = r.Width, Height = r.Height }
                    : null;
            }
            case HUDDrawingKind.Circle:
            {
                var r = Inside(target) is { Width: >= 8, Height: >= 12 } seen ? seen : target;
                return item with { X = r.MidX, Y = r.MidY, EndX = null, EndY = null, Width = Math.Clamp(r.Width, 24, 1200), Height = Math.Clamp(r.Height, 24, 900) };
            }
            default:
            {
                var r = Inside(target) is { Width: >= 8, Height: >= 8 } seen ? seen : target;
                return item with { X = r.MidX, Y = r.MidY };
            }
        }
    }

    /// <summary>The point just outside of it that is nearest to another one.</summary>
    private static PointD EdgeOf(RectD r, PointD toward)
    {
        var around = r.InsetBy(-4, -4);
        return new PointD(Math.Clamp(toward.X, around.Left, around.Right), Math.Clamp(toward.Y, around.Top, around.Bottom));
    }
}
