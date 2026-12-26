using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// The points of a task and the size of the picture that each of them is in. The model reads its earlier steps, and takes
/// up a point from one of them although the picture has another size by now. Then the point is meant where it was.
/// </summary>
public sealed class GivenPoints
{
    // The model does not repeat a point to the pixel. A control's middle is told to it in whole pixels.
    private const double SamePlace = 4, FromTheList = 3;
    private readonly List<(PointD At, SizeD Picture)> _given = [];

    public void Add(PointD at, SizeD picture)
    {
        if (picture is { Width: > 0, Height: > 0 } && !_given.Contains((at, picture))) _given.Add((at, picture));
    }

    /// <summary>The step as it is meant in this picture, and its points are kept for later.</summary>
    /// <param name="middles">Of the controls that the model was told with this picture, in its pixels. A point there is from that list.</param>
    public ActionStep InThisPicture(ActionStep step, SizeD picture, IReadOnlyCollection<PointD> middles)
    {
        if (picture is not { Width: > 0, Height: > 0 }) return step;
        if (step is { X: { } x, Y: { } y })
        {
            var at = new PointD(x, y);
            step = Scaled(step, PictureOf(at, picture, middles), picture) with { EndX = step.EndX, EndY = step.EndY };
            Add(new PointD(step.X!.Value, step.Y!.Value), picture);
        }
        if (step is { EndX: { } endX, EndY: { } endY })
        {
            var end = Scaled(new ActionStep { X = endX, Y = endY }, PictureOf(new PointD(endX, endY), picture, middles), picture);
            step = step with { EndX = end.X, EndY = end.Y };
            Add(new PointD(end.X!.Value, end.Y!.Value), picture);
        }
        return step;
    }

    /// <summary>The same step in the pixels of another picture of the same screen.</summary>
    public static ActionStep Scaled(ActionStep step, SizeD from, SizeD to)
    {
        if (from == to || from is not { Width: > 0, Height: > 0 } || to is not { Width: > 0, Height: > 0 }) return step;
        double across = to.Width / from.Width, down = to.Height / from.Height;
        return step with { X = Times(step.X, across), Y = Times(step.Y, down), EndX = Times(step.EndX, across), EndY = Times(step.EndY, down), Width = Times(step.Width, across), Height = Times(step.Height, down) };

        static double? Times(double? n, double by) => n is { } v ? Math.Round(v * by) : null;
    }

    private SizeD PictureOf(PointD at, SizeD now, IReadOnlyCollection<PointD> middles)
    {
        var same = _given.Where(g => Math.Abs(g.At.X - at.X) <= SamePlace && Math.Abs(g.At.Y - at.Y) <= SamePlace).ToList();
        if (same.Count == 0 || same.Exists(g => g.Picture == now) || middles.Any(m => Math.Abs(m.X - at.X) <= FromTheList && Math.Abs(m.Y - at.Y) <= FromTheList)) return now;
        return same[^1].Picture;
    }
}
