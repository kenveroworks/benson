using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Core.Ink;

/// <summary>A drawing that the user has clicked on.</summary>
/// <param name="Box">Where its ink is on the page.</param>
/// <param name="Cross">The middle of the X that takes it away.</param>
public sealed record InkChoice(RectD Box, PointD Cross)
{
    /// <summary>What goes round it.</summary>
    public RectD Outline => Box.InsetBy(-InkGrab.Margin, -InkGrab.Margin);

    /// <summary>A little beside the X counts too.</summary>
    public bool IsOnCross(PointD p) => p.DistanceTo(Cross) <= InkGrab.CrossRadius + 3;
}

/// <summary>Which drawing the user takes hold of, and what comes along.</summary>
public static class InkGrab
{
    /// <summary>How far from a line the pointer may be.</summary>
    public const double Reach = 9;
    /// <summary>A mark lies close around a button or right below some words, and those still have to take a press: only its ink counts.</summary>
    public const double ReachOfMark = 4;
    /// <summary>The outline of a chosen drawing keeps this distance to its ink.</summary>
    public const double Margin = 8;
    /// <summary>Half as wide as the X.</summary>
    public const double CrossRadius = 11;

    /// <summary>
    /// The drawing with ink at a place on the page. What was drawn last lies on top. A highlight can't be taken: it lies on
    /// words that the user may want to click or select.
    /// </summary>
    public static Guid? ItemAt(PointD p, InkPage page, Func<string, double, SizeD> textSize) => page.Parts.LastOrDefault(part => part.Shape switch
    {
        InkWords => part.Areas(textSize).Any(r => r.InsetBy(-4, -2).Contains(p)),
        InkStroke stroke => stroke.Line.Points.Any(at => at.DistanceTo(p) <= ReachOf(part)),
        InkMoving moving => moving.Area.Contains(p),
        _ => false
    })?.Item;

    private static double ReachOf(InkPart part) => part.IsMark ? ReachOfMark : Reach;

    /// <summary>Small areas that cover everything <see cref="ItemAt"/> can find, and little more.</summary>
    public static IReadOnlyList<RectD> Areas(InkPage page, Func<string, double, SizeD> textSize)
    {
        var areas = new List<RectD>();
        foreach (var part in page.Parts)
        {
            if (part.Shape is InkWords) areas.AddRange(part.Areas(textSize).Select(r => r.InsetBy(-4, -2)));
            if (part.Shape is InkMoving moving) areas.Add(moving.Area);
            if (part.Shape is not InkStroke stroke) continue;
            PointD? last = null;
            foreach (var p in stroke.Line.Points)
            {
                if (last is { } before && before.DistanceTo(p) < 3) continue;
                areas.Add(new RectD(p.X, p.Y, 0, 0).InsetBy(-ReachOf(part), -ReachOf(part)));
                last = p;
            }
        }
        return areas;
    }

    /// <summary>A mark on something goes by itself. What was drawn as one picture stays together.</summary>
    public static IReadOnlySet<Guid> Group(Guid id, IReadOnlyList<HUDDrawing> items) =>
        items.FirstOrDefault(item => item.Id == id) is { IsOnTarget: false } held
            ? items.Where(item => !item.IsOnTarget && item.Sheet == held.Sheet).Select(item => item.Id).ToHashSet() : new HashSet<Guid> { id };

    /// <summary>Where the ink of these drawings is on the page.</summary>
    public static RectD BoundsOf(IReadOnlySet<Guid> ids, InkPage page, Func<string, double, SizeD> textSize)
    {
        var areas = page.Parts.Where(part => ids.Contains(part.Item)).SelectMany(part => part.Areas(textSize)).ToList();
        return areas.Count == 0 ? RectD.Empty : areas.Aggregate((all, next) => all.Union(next));
    }

    /// <summary>The X is at the top right corner of the outline, and always on the screen. Null when they have no ink on this page.</summary>
    public static InkChoice? Choice(IReadOnlySet<Guid> ids, InkPage page, SizeD screen, Func<string, double, SizeD> textSize)
    {
        if (ids.Count == 0) return null;
        const double edge = CrossRadius + 4;
        var box = BoundsOf(ids, page, textSize);
        return box.IsEmpty ? null : new InkChoice(box, new PointD(
            Math.Max(edge, Math.Min(box.Right + Margin, screen.Width - edge)),
            Math.Max(edge, Math.Min(box.Top - Margin, screen.Height - edge))));
    }

    /// <summary>As far as the pointer went, but not over the edge of the screen. What hung over it before may stay so.</summary>
    public static PointD Kept(PointD d, RectD box, SizeD screen)
    {
        if (box.IsEmpty) return d;
        const double edge = 6;
        return new PointD(
            Math.Min(Math.Max(d.X, Math.Min(0, edge - box.Left)), Math.Max(0, screen.Width - edge - box.Right)),
            Math.Min(Math.Max(d.Y, Math.Min(0, edge - box.Top)), Math.Max(0, screen.Height - edge - box.Bottom)));
    }
}

/// <summary>A display with its ink.</summary>
/// <param name="Screen">In the pixels of the whole desktop.</param>
/// <param name="Scale">How many pixels one unit of the page has.</param>
/// <param name="Show">Shows these drawings so far from where they lie, in units of the page.</param>
public sealed record InkSheet(InkPage Page, RectD Screen, double Scale, Action<IReadOnlySet<Guid>, PointD> Show)
{
    /// <summary>In units of the page.</summary>
    public SizeD Size => new(Screen.Width / Scale, Screen.Height / Scale);

    /// <summary>A point of the desktop, in units of the page.</summary>
    public PointD Local(PointD p) => new((p.X - Screen.X) / Scale, (p.Y - Screen.Y) / Scale);
}

/// <summary>
/// The user's hand on the drawings: a drag moves one, and a click or a drag chooses it, which shows an X that takes it away.
/// All points are in the pixels of the whole desktop.
/// </summary>
/// <param name="sheetAt">The display at a point. Null where something of Benson's own lies over the ink.</param>
/// <param name="isActing">Benson uses the mouse itself.</param>
public sealed class InkHand(AppState state, Func<PointD, InkSheet?> sheetAt, Func<string, double, SizeD> textSize, Func<bool> isActing)
{
    private sealed record Hold(Guid Item, IReadOnlySet<Guid> Items, InkSheet Sheet, RectD Box, PointD From);

    private static readonly IReadOnlySet<Guid> None = new HashSet<Guid>();
    private Hold? _held;
    private PointD _last;
    private bool _hasMoved;
    /// <summary>The press that is still held was on ink or on the X, so the app below hears nothing of it.</summary>
    private bool _isOurs, _isOnCross;
    private (Guid Item, RectD Screen)? _chosen;

    /// <summary>While Benson itself works, its clicks must not land on the ink.</summary>
    public bool IsFree => state.Phase is JarvisPhase.Sleeping or JarvisPhase.Listening or JarvisPhase.Error && !isActing();

    public bool IsHolding => _held is not null;

    /// <summary>On something that takes a press.</summary>
    public bool IsOver(PointD p) => sheetAt(p) is { } sheet && (ItemAt(p, sheet) is not null || IsOnCross(p, sheet));

    public bool IsOnCross(PointD p) => sheetAt(p) is { } sheet && IsOnCross(p, sheet);

    private bool IsOnCross(PointD p, InkSheet sheet) =>
        InkGrab.Choice(ChosenOn(sheet.Screen), sheet.Page, sheet.Size, textSize)?.IsOnCross(sheet.Local(p)) == true;

    private Guid? ItemAt(PointD p, InkSheet sheet) => InkGrab.ItemAt(sheet.Local(p), sheet.Page, textSize);

    /// <summary>What belongs to the drawing that the user has clicked on, on the display where that was.</summary>
    public IReadOnlySet<Guid> ChosenOn(RectD screen) =>
        _chosen is { } it && it.Screen == screen ? InkGrab.Group(it.Item, state.Drawings) : None;

    public bool HasChosen => _chosen is not null;

    public event Action? ChosenChanged;

    private void Choose((Guid Item, RectD Screen)? now)
    {
        if (now == _chosen) return;
        _chosen = now;
        ChosenChanged?.Invoke();
    }

    /// <summary>The user has clicked somewhere else, or Benson starts to work.</summary>
    public void ChooseNone() => Choose(null);

    /// <summary>On ink, on the X, or anywhere else, which ends the choice.</summary>
    public void Press(PointD p)
    {
        (_held, _hasMoved, _last, _isOurs, _isOnCross) = (null, false, p, false, false);
        if (!IsFree || sheetAt(p) is not { } sheet)
        {
            ChooseNone();
            return;
        }
        if (IsOnCross(p, sheet))
        {
            _isOurs = _isOnCross = true;
            return;
        }
        if (ItemAt(p, sheet) is not { } item)
        {
            ChooseNone();
            return;
        }
        var ids = InkGrab.Group(item, state.Drawings);
        if (_chosen is { } chosen && !ids.Contains(chosen.Item)) ChooseNone();
        _held = new Hold(item, ids, sheet, InkGrab.BoundsOf(ids, sheet.Page, textSize), p);
        _isOurs = true;
    }

    public void Drag(PointD p)
    {
        if (_held is not { } held) return;
        _last = p;
        if (!_hasMoved && p.DistanceTo(held.From) < 4 * held.Sheet.Scale) return;
        if (!_hasMoved) Choose((held.Item, held.Sheet.Screen));
        _hasMoved = state.IsDraggingDrawings = true;
        held.Sheet.Show(held.Items, Offset(held));
    }

    /// <summary>In units of the page.</summary>
    private PointD Offset(Hold held)
    {
        var (sheet, d) = (held.Sheet, new PointD((_last.X - held.From.X) / held.Sheet.Scale, (_last.Y - held.From.Y) / held.Sheet.Scale));
        return InkGrab.Kept(d, held.Box, sheet.Size);
    }

    /// <summary>What is held stays where it is by now.</summary>
    public void Drop()
    {
        if (_held is not { } held) return;
        _held = null;
        if (!_hasMoved) return;
        state.IsDraggingDrawings = false;
        // Dropped on another display, they are laid out again for that one.
        if (sheetAt(_last) is { } other && other.Screen != held.Sheet.Screen)
        {
            state.DragDrawings(held.Items, _last.X - held.From.X, _last.Y - held.From.Y, other.Screen);
            if (_chosen is { } chosen) Choose((chosen.Item, other.Screen));
            return;
        }
        var d = Offset(held);
        state.DragDrawings(held.Items, d.X * held.Sheet.Scale, d.Y * held.Sheet.Scale);
    }

    /// <returns>False when the press was on nothing of ours, so it was meant for the app below.</returns>
    public bool Release(PointD p)
    {
        bool isOurs = _isOurs;
        if (_isOnCross)
        {
            // As on any button: it counts when it is let go there too.
            if (IsFree && sheetAt(p) is { } sheet && IsOnCross(p, sheet))
            {
                var ids = ChosenOn(sheet.Screen);
                ChooseNone();
                state.RemoveDrawings(ids);
            }
        }
        else
        {
            Drag(p);
            var clicked = _held;
            Drop();
            if (clicked is not null && !_hasMoved && IsFree)
            {
                Choose((clicked.Item, clicked.Sheet.Screen));
                state.KeepDrawings();
            }
        }
        (_hasMoved, _isOurs, _isOnCross) = (false, false, false);
        return isOurs;
    }

    /// <summary>The drawings are gone.</summary>
    public void LetGo()
    {
        if (_held is not null && _hasMoved) state.IsDraggingDrawings = false;
        (_held, _hasMoved, _isOurs, _isOnCross) = (null, false, false, false);
        ChooseNone();
    }
}
