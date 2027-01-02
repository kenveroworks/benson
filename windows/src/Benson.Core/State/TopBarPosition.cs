using System.Globalization;
using Benson.Core.Models;

namespace Benson.Core.State;

/// <summary>
/// Where the top bar sits on one display: in one of three slots along the top, or where it was dragged to. X and Y place
/// it within the room it has: X 0 is flush left and 1 flush right, Y 0 is at the top and 1 just above the taskbar.
/// Fractions keep the spot sensible when the resolution changes.
/// </summary>
public readonly record struct TopBarSpot(StatusPillPlacement? Slot, double X = 0, double Y = 0)
{
    public static readonly TopBarSpot TopCenter = new(StatusPillPlacement.TopCenter);

    /// <summary>Dragging near one of them snaps to it.</summary>
    public static readonly IReadOnlyList<TopBarSpot> SnapSpots =
        [TopCenter, new(StatusPillPlacement.TopLeft), new(StatusPillPlacement.TopRight)];

    /// <summary>"topLeft" or "0.25,0.5", for the settings file.</summary>
    public string Written => Slot is { } slot
        ? StatusPillPolicy.ToWireValue(slot)
        : string.Create(CultureInfo.InvariantCulture, $"{X},{Y}");

    public static TopBarSpot Read(string? written)
    {
        var parts = (written ?? string.Empty).Split(',');
        return parts.Length == 2
            && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
                ? new TopBarSpot(null, x, y)
                : new TopBarSpot(StatusPillPolicy.ParsePlacement(written));
    }
}

/// <summary>A display as the bar sees it, in pixels, with Y down.</summary>
/// <param name="Key">A name that stays the same after a restart.</param>
/// <param name="WorkArea">The display without its taskbar or panels.</param>
/// <param name="Scale">Pixels in one point.</param>
public readonly record struct TopBarScreen(string Key, RectD Frame, RectD WorkArea, double Scale = 1);

/// <summary>Where the bar rests, for all that follows it: its window, its cards and the reply.</summary>
/// <param name="Bar">The resting bar in pixels, without a shadow.</param>
/// <param name="OpensAbove">It is in the lower half of its display, so cards open above it.</param>
/// <param name="ListHeight">How far the to-do list and the line with a tip go on from the bar, in points. 0 while there are none.</param>
public readonly record struct TopBarPlace(TopBarScreen Screen, RectD Bar, bool OpensAbove, double ListHeight = 0)
{
    /// <summary>The bar and its to-do list: what opens at the bar opens after it.</summary>
    public RectD WithList => OpensAbove ? Bar with { Y = Bar.Y - ListHeight * Screen.Scale, Height = Bar.Height + ListHeight * Screen.Scale } : Bar with { Height = Bar.Height + ListHeight * Screen.Scale };
}

/// <summary>The maths behind placing, dragging and snapping the bar, all in pixels.</summary>
public static class TopBarGeometry
{
    /// <summary>Room between the bar and the sides of the display or the taskbar, in points.</summary>
    public const double EdgeMargin = 8;
    public const double GapAtTop = 10;
    /// <summary>The left and right slots put the middle of the bar this far from the edge.</summary>
    public const double SideCenterInset = 200;
    /// <summary>A drag that brings the bar this close to a slot lands on it.</summary>
    public const double SnapDistance = 24;
    /// <summary>A press that moves less than this is a click.</summary>
    public const double DragThreshold = 5;

    /// <summary>Where the bar may go on a display.</summary>
    public static RectD Bounds(TopBarScreen screen)
    {
        double edge = EdgeMargin * screen.Scale, top = screen.WorkArea.Top + GapAtTop * screen.Scale;
        return new RectD(
            screen.WorkArea.Left + edge, top,
            Math.Max(0, screen.WorkArea.Width - 2 * edge), Math.Max(0, screen.WorkArea.Bottom - edge - top));
    }

    /// <summary>Moves it the least distance that puts it inside. Too wide or too high, it keeps to the left or the top.</summary>
    public static RectD Clamp(RectD rect, RectD bounds) => rect with
    {
        X = Math.Max(bounds.Left, Math.Min(rect.X, bounds.Right - rect.Width)),
        Y = Math.Max(bounds.Top, Math.Min(rect.Y, bounds.Bottom - rect.Height))
    };

    /// <summary>The bar at a spot, always fully on the display. Its size is in points.</summary>
    public static RectD BarFrame(TopBarSpot spot, SizeD bar, TopBarScreen screen)
    {
        var area = Bounds(screen);
        double width = bar.Width * screen.Scale, height = bar.Height * screen.Scale, side = SideCenterInset * screen.Scale;
        double x = spot.Slot switch
        {
            StatusPillPlacement.TopLeft => screen.Frame.Left + side - width / 2,
            StatusPillPlacement.TopRight => screen.Frame.Right - side - width / 2,
            StatusPillPlacement.TopCenter => screen.Frame.MidX - width / 2,
            _ => area.Left + Math.Max(0, area.Width - width) * Unit(spot.X)
        };
        double y = spot.Slot is null ? area.Top + Math.Max(0, area.Height - height) * Unit(spot.Y) : area.Top;
        return Clamp(new RectD(Math.Round(x), Math.Round(y), width, height), area);
    }

    /// <summary>The slot that the bar is close to.</summary>
    public static TopBarSpot? SnapSpot(RectD bar, TopBarScreen screen)
    {
        TopBarSpot? best = null;
        double closest = SnapDistance * screen.Scale;
        foreach (var spot in TopBarSpot.SnapSpots)
        {
            var slot = BarFrame(spot, InPoints(bar, screen), screen);
            double distance = double.Hypot(slot.MidX - bar.MidX, slot.Top - bar.Top);
            if (distance > closest || best is not null && distance == closest) continue;
            (best, closest) = (spot, distance);
        }
        return best;
    }

    /// <summary>Where the bar is shown while it is dragged there: on the display, and pulled into a slot that is close.</summary>
    public static RectD DraggedBarFrame(RectD proposed, TopBarScreen screen)
    {
        var inside = Clamp(proposed, Bounds(screen));
        return SnapSpot(inside, screen) is { } slot ? BarFrame(slot, InPoints(proposed, screen), screen) : inside;
    }

    /// <summary>The spot to remember for a bar that was dropped there.</summary>
    public static TopBarSpot SpotOf(RectD bar, TopBarScreen screen)
    {
        var area = Bounds(screen);
        var inside = Clamp(bar, area);
        if (SnapSpot(inside, screen) is { } slot) return slot;
        double roomX = area.Width - bar.Width, roomY = area.Height - bar.Height;
        return new TopBarSpot(null,
            roomX > 0 ? Math.Round(Unit((inside.Left - area.Left) / roomX), 4) : 0.5,
            roomY > 0 ? Math.Round(Unit((inside.Top - area.Top) / roomY), 4) : 0);
    }

    public static bool CardsOpenAbove(RectD bar, TopBarScreen screen) => bar.MidY > screen.WorkArea.MidY;

    /// <summary>How far something wide, centered on the bar, moves to stay on the display.</summary>
    public static double CenteringOffset(double width, double leftRoom, double rightRoom)
    {
        double half = width / 2;
        return half > leftRoom ? half - leftRoom : half > rightRoom ? rightRoom - half : 0;
    }

    /// <summary>The top left corner of the bar's window. All sizes are in points.</summary>
    /// <param name="content">The width of the widest thing in it.</param>
    /// <param name="above">From the top of the window to the bar, when cards open below it.</param>
    /// <param name="below">From the bar to the bottom of the window, when they open above it.</param>
    public static PointD WindowOrigin(TopBarPlace place, SizeD window, double content, double above, double below)
    {
        double scale = place.Screen.Scale;
        var area = Bounds(place.Screen);
        double middle = place.Bar.MidX;
        return new PointD(
            Math.Round(middle - window.Width * scale / 2 + CenteringOffset(content * scale, middle - area.Left, area.Right - middle)),
            Math.Round(place.OpensAbove ? place.Bar.Bottom + (below - window.Height) * scale : place.Bar.Top - above * scale));
    }

    /// <summary>The display that a point is on, or the nearest one.</summary>
    public static int? ScreenIndex(PointD point, IReadOnlyList<RectD> frames)
    {
        int? best = null;
        double closest = double.MaxValue;
        for (int i = 0; i < frames.Count; i++)
        {
            var frame = frames[i];
            double distance = double.Hypot(
                Math.Max(Math.Max(frame.Left - point.X, 0), point.X - frame.Right),
                Math.Max(Math.Max(frame.Top - point.Y, 0), point.Y - frame.Bottom));
            if (distance >= closest) continue;
            (best, closest) = (i, distance);
        }
        return best;
    }

    /// <summary>The display for the bar: the one it is kept on while that is connected, else the one in use, else the main one, which is the first.</summary>
    public static int? ScreenIndex(string? kept, PointD? pointer, IReadOnlyList<TopBarScreen> screens)
    {
        int? inUse = null, stays = null;
        for (int i = 0; i < screens.Count; i++)
        {
            if (kept is not null && screens[i].Key == kept) stays ??= i;
            if (pointer is { } at && screens[i].Frame.Contains(at)) inUse ??= i;
        }
        return stays ?? inUse ?? (screens.Count > 0 ? (int?)0 : null);
    }

    private static SizeD InPoints(RectD bar, TopBarScreen screen) => new(bar.Width / screen.Scale, bar.Height / screen.Scale);

    private static double Unit(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0.5;
}

/// <summary>
/// Keeps the bar in its place: on the display in use, where the user put it there, or under the pointer that drags it.
/// Used by one window, on its own thread.
/// </summary>
public sealed class TopBarPlacer(AppState state)
{
    private string? _kept;
    private (PointD From, RectD Bar, double Scale)? _press;
    private TopBarPlace? _dragged;

    public bool IsDragging => _dragged is not null;

    /// <summary>How tall the to-do list at the bar is, in points.</summary>
    public double ListHeight { get; set; }

    /// <summary>The bar may go to another display now. While it does something it stays where it is.</summary>
    public void Release() => _kept = null;

    /// <param name="pointer">Null where the system does not tell.</param>
    /// <param name="bar">The size of the resting bar in points.</param>
    public TopBarPlace? Place(IReadOnlyList<TopBarScreen> screens, PointD? pointer, SizeD bar)
    {
        var place = _dragged;
        if (place is null)
        {
            if (TopBarGeometry.ScreenIndex(_kept, pointer, screens) is not { } index) return null;
            var screen = screens[index];
            _kept = screen.Key;
            place = Placed(screen, TopBarGeometry.BarFrame(state.TopBarSpotOn(screen.Key), bar, screen));
        }
        place = place.Value with { ListHeight = ListHeight };
        state.TopBarPlace = place;
        return place;
    }

    public void Press(PointD pointer)
    {
        _dragged = null;
        _press = state.TopBarPlace is { } place ? (pointer, place.Bar, place.Screen.Scale) : null;
    }

    /// <summary>True once the press has become a drag.</summary>
    public bool Move(PointD pointer, IReadOnlyList<TopBarScreen> screens)
    {
        if (_press is not { } press) return false;
        double x = pointer.X - press.From.X, y = pointer.Y - press.From.Y;
        if (_dragged is null && double.Hypot(x, y) < TopBarGeometry.DragThreshold * press.Scale) return false;
        var proposed = press.Bar with { X = press.Bar.X + x, Y = press.Bar.Y + y };
        if (TopBarGeometry.ScreenIndex(proposed.Center, [.. screens.Select(s => s.Frame)]) is not { } index) return false;
        var screen = screens[index];
        // On a display with another scale the bar is larger or smaller, around the pointer.
        double grown = screen.Scale / press.Scale;
        if (grown != 1)
        {
            proposed = new RectD(
                pointer.X - (pointer.X - proposed.X) * grown, pointer.Y - (pointer.Y - proposed.Y) * grown,
                proposed.Width * grown, proposed.Height * grown);
            _press = (pointer, proposed, screen.Scale);
        }
        _dragged = Placed(screen, TopBarGeometry.DraggedBarFrame(proposed, screen));
        _kept = screen.Key;
        return true;
    }

    /// <summary>The button went up. False when it was only a click.</summary>
    public bool Drop()
    {
        _press = null;
        if (_dragged is not { } dropped) return false;
        _dragged = null;
        state.MoveTopBar(dropped.Screen.Key, TopBarGeometry.SpotOf(dropped.Bar, dropped.Screen));
        return true;
    }

    private static TopBarPlace Placed(TopBarScreen screen, RectD bar) => new(screen, bar, TopBarGeometry.CardsOpenAbove(bar, screen));
}
