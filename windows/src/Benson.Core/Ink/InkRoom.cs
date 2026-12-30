using Benson.Core.Models;

namespace Benson.Core.Ink;

/// <summary>Finds room beside the ink for what else Benson shows. The Mac does the same (HUDCanvasView.replyCenter).</summary>
public static class InkRoom
{
    /// <summary>The place nearest to where <paramref name="card"/> is on which it lies on none of the ink, or on as little of it as can be.</summary>
    /// <param name="ink">The room that the ink takes, and whatever else must stay free.</param>
    /// <param name="area">The card stays in here.</param>
    /// <param name="last">Where the same reply was a moment ago. It grows while it comes in, and does not jump from place to place.</param>
    /// <returns>Its top left corner.</returns>
    public static PointD Near(RectD card, IReadOnlyList<RectD> ink, RectD area, RectD? last = null)
    {
        double Covered(double x, double y) => ink.Sum(other => new RectD(x, y, card.Width, card.Height).Intersect(other).Area);
        var home = new PointD(card.X, card.Y);
        double right = area.Right - card.Width, bottom = area.Bottom - card.Height;
        if (Covered(card.X, card.Y) <= 0 || right <= area.X || bottom <= area.Y) return home;
        bool Fits(double x, double y) => x >= area.X && x <= right && y >= area.Y && y <= bottom;
        if (last is { } before && before.MidX - card.Width / 2 is var stay && Fits(stay, before.Y) && Covered(stay, before.Y) <= 0) return new PointD(stay, before.Y);

        const double Gap = 12;
        var xs = ink.SelectMany(r => new[] { r.Left - Gap - card.Width, r.Right + Gap }).Concat([card.X, area.X, right]).Where(x => x >= area.X && x <= right).Distinct().ToList();
        var ys = ink.SelectMany(r => new[] { r.Top - Gap - card.Height, r.Bottom + Gap }).Concat([card.Y, area.Y, bottom]).Where(y => y >= area.Y && y <= bottom).Distinct().ToList();
        var best = home;
        var least = (Covered: double.MaxValue, Away: double.MaxValue);
        foreach (double x in xs)
            foreach (double y in ys)
            {
                double away = home.DistanceTo(new PointD(x, y));
                if (least.Covered <= 0 && away >= least.Away) continue;
                var here = (Covered: Covered(x, y), Away: away);
                if (here.CompareTo(least) < 0) (best, least) = (new PointD(x, y), here);
            }
        return best;
    }
}
