using Benson.Core.Models;

namespace Benson.Core.State;

/// <summary>
/// The way Benson's own pointer takes to the next control. It sets off as soon as the target is known, while the rest is
/// still being checked, and nothing ever waits for it: the press comes when it comes. So the user sees at once that
/// something happens, and where.
/// </summary>
public static class PointerJourney
{
    private const double ShortestMs = 90, LongestMs = 240, MsPerPixel = 0.16;
    /// <summary>A hand does not move along a ruler.</summary>
    private const double BendPerPixel = 0.05, MostBend = 22;

    /// <summary>A far target takes longer, but not much longer. Zero when it is there already or nothing is to move.</summary>
    public static double DurationMs(PointD from, PointD to, bool still = false)
    {
        double distance = from.DistanceTo(to);
        return still || distance < 4 ? 0 : Math.Clamp(ShortestMs + distance * MsPerPixel, ShortestMs, LongestMs);
    }

    /// <summary>Where it is after a part of the time, 0 to 1: quick at first and gentle on arrival.</summary>
    public static PointD At(PointD from, PointD to, double part)
    {
        if (part >= 1) return to;
        double t = 1 - Math.Pow(1 - Math.Clamp(part, 0, 1), 3);
        double dx = to.X - from.X, dy = to.Y - from.Y, distance = double.Hypot(dx, dy);
        if (distance < 1) return to;
        double bend = Math.Sin(Math.PI * t) * Math.Min(distance * BendPerPixel, MostBend) * (dx >= 0 ? -1 : 1);
        return new PointD(from.X + dx * t - dy / distance * bend, from.Y + dy * t + dx / distance * bend);
    }
}
