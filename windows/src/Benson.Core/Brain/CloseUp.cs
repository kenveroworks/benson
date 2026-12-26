using System.Globalization;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// A part of the screen that the model wants to see larger. It gets the whole screen as always and this part as a second
/// picture, so every point and every control is where it was.
/// </summary>
public static class CloseUp
{
    private const double Margin = 0.1, LeastMargin = 20;
    private static readonly SizeD Least = new(240, 135), Usual = new(640, 360);

    /// <summary>
    /// Where that part is on screen. It is given like any part of a picture, by its top left corner and its size. When it
    /// would reach over the edge that way and lies in the picture around that point, the point is its middle.
    /// </summary>
    public static RectD Region(CapturedFrame? frame, double x, double y, double? width, double? height, ModelCoordinateSpace space)
    {
        var at = OrchestratorHelpers.ToLogicalPoint(frame, x, y, space);
        var part = Around(at, Usual);
        if (width is { } w and > 0 && height is { } h and > 0)
        {
            var end = OrchestratorHelpers.ToLogicalPoint(frame, x + w, y + h, space);
            var size = new SizeD(end.X - at.X, end.Y - at.Y);
            part = frame is not null && !Holds(frame.LogicalBounds, new RectD(at.X, at.Y, size.Width, size.Height)) && Holds(frame.LogicalBounds, Around(at, size))
                ? Around(at, size) : new RectD(at.X, at.Y, size.Width, size.Height);
        }
        part = part.InsetBy(-Math.Max(LeastMargin, part.Width * Margin), -Math.Max(LeastMargin, part.Height * Margin));
        part = Around(part.Center, new SizeD(Math.Max(part.Width, Least.Width), Math.Max(part.Height, Least.Height)));
        if (frame is null || frame.LogicalBounds.IsEmpty) return part;
        var screen = frame.LogicalBounds;
        double wide = Math.Min(part.Width, screen.Width), high = Math.Min(part.Height, screen.Height);
        return new RectD(Math.Clamp(part.X, screen.X, screen.Right - wide), Math.Clamp(part.Y, screen.Y, screen.Bottom - high), wide, high);
    }

    /// <summary>What the model is told about the second picture, in the numbers of the first.</summary>
    public static string Note(CapturedFrame closeUp, CapturedFrame whole, ModelCoordinateSpace space)
    {
        var part = closeUp.LogicalBounds;
        double larger = closeUp.EncodedSize.Width / part.Width / whole.ScaleFactors.Sx;
        return $"SECOND PICTURE: the part of the first from {OrchestratorHelpers.TellPoint(whole, new PointD(part.X, part.Y), space)} to {OrchestratorHelpers.TellPoint(whole, new PointD(part.Right, part.Bottom), space)}, {larger.ToString("0.#", CultureInfo.InvariantCulture)} times as large. It is only there to look at: every point you give is one in the first picture.";
    }

    private static RectD Around(PointD middle, SizeD size) => new(middle.X - size.Width / 2, middle.Y - size.Height / 2, size.Width, size.Height);

    private static bool Holds(RectD screen, RectD part) => part.X >= screen.X - 2 && part.Y >= screen.Y - 2 && part.Right <= screen.Right + 2 && part.Bottom <= screen.Bottom + 2;
}
