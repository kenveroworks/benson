using Benson.Core.Models;

namespace Benson.Core.Ink;

/// <summary>
/// Where the names of marks stand: above what is marked, or below it near the top of the screen where the bar is, and
/// never on each other.
/// </summary>
internal static class InkNames
{
    private sealed record Name(Guid Id, int Order, double X, double HalfWidth, double HalfHeight, double WantedY, double MinY, double MaxY);

    /// <param name="items">In the coordinates of the screen they are on.</param>
    /// <param name="size">The room that words take as they are written.</param>
    /// <param name="marks">The shapes on the screen, by drawing.</param>
    /// <returns>The middle of each name.</returns>
    public static Dictionary<Guid, PointD> Places(IReadOnlyList<HUDDrawing> items, SizeD screen, Func<string, SizeD> size, IReadOnlyDictionary<Guid, RectD> marks)
    {
        double sw = Math.Max(1, screen.Width), sh = Math.Max(1, screen.Height);
        const double Lowest = InkPage.Top + 20;
        double highest = Math.Max(Lowest, sh - 24);

        var names = new List<Name>();
        for (int index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (item.Kind == HUDDrawingKind.Line || string.IsNullOrEmpty(item.Label)) continue;
            var room = size(item.Label);
            double halfW = room.Width / 2 + 6, halfH = room.Height / 2 + 2;
            // From the edge of a shape to the middle of its words.
            double off = halfH + 7;
            double x, wanted;
            double Free(double at)
            {
                double margin = Math.Min(halfW + 16, sw * 0.5);
                return Math.Min(Math.Max(at, margin), Math.Max(margin, sw - margin));
            }
            double TopSafe() => InkPage.Top + (Math.Abs(x - sw * 0.5) < 220 ? 96 : 32);
            var r = InkPage.AreaOf(item, screen);
            switch (item.Kind)
            {
                case HUDDrawingKind.Circle:
                case HUDDrawingKind.Ripple:
                {
                    double h = item.Kind == HUDDrawingKind.Circle ? Math.Min(r.Height * 1.25 + 10, Math.Max(32, sh - 48)) : r.Height;
                    x = Free(r.MidX);
                    wanted = r.MidY - h / 2 - off - halfH >= TopSafe() ? r.MidY - h / 2 - off : r.MidY + h / 2 + off;
                    break;
                }
                case HUDDrawingKind.Box:
                case HUDDrawingKind.Highlight:
                    x = Free(r.MidX);
                    wanted = r.Top - off - halfH >= TopSafe() ? r.Top - off : r.Bottom + off;
                    break;
                case HUDDrawingKind.Underline:
                {
                    double line = item.EndY is { } low ? Math.Max(item.Y, low) + 3 : item.Y + Math.Max(0, item.Height) + 3;
                    line = Math.Min(Math.Max(line, 32), Math.Max(32, sh - 14));
                    x = Free(r.MidX);
                    wanted = line + off + halfH <= highest ? line + off : Math.Max(TopSafe(), line - off);
                    break;
                }
                case HUDDrawingKind.Arrow:
                {
                    double y = Math.Min(Math.Max(item.Y, 28), Math.Max(28, sh - 14));
                    x = Free(Math.Min(Math.Max(item.X, 14), Math.Max(14, sw - 14)));
                    wanted = y - off - halfH >= TopSafe() ? y - off : y + off;
                    break;
                }
                default:
                    x = Free(item.X);
                    wanted = item.Y;
                    break;
            }
            double minY = Lowest + Math.Max(0, halfH - 14), maxY = Math.Max(minY, highest - Math.Max(0, halfH - 14));
            names.Add(new Name(item.Id, index, x, halfW, halfH, Math.Min(Math.Max(wanted, minY), maxY), minY, maxY));
        }

        var placed = new List<RectD>();
        var result = new Dictionary<Guid, PointD>();
        foreach (var name in names.OrderBy(n => Math.Round(n.WantedY * 2)).ThenBy(n => n.Order))
        {
            RectD At(double y) => new(name.X - name.HalfWidth, y - name.HalfHeight, name.HalfWidth * 2, name.HalfHeight * 2);
            // The free height next to the wanted one in one direction: past everything that is in the way.
            double? Next(double from, bool down, IReadOnlyList<RectD> shapes)
            {
                double y = from;
                for (int tries = 0; tries <= placed.Count + shapes.Count; tries++)
                {
                    if (y < name.MinY || y > name.MaxY) return null;
                    var here = At(y);
                    // A frame around the name is not in its way.
                    var hit = placed.Concat(shapes.Where(shape => !Brain.DrawingsOnScreen.Fills(shape.Intersect(here), here))).FirstOrDefault(other => other.Intersects(here), RectD.Empty);
                    if (hit.IsEmpty) return y;
                    y = down ? hit.Bottom + name.HalfHeight + 0.5 : hit.Top - name.HalfHeight - 0.5;
                }
                return null;
            }
            double? Nearest(IReadOnlyList<RectD> shapes) => (Next(name.WantedY, down: true, shapes), Next(name.WantedY, down: false, shapes)) switch
            {
                ({ } low, { } high) => Math.Abs(low - name.WantedY) <= Math.Abs(high - name.WantedY) ? low : high,
                ({ } low, null) => low,
                (null, { } high) => high,
                _ => null
            };
            // Off every mark too, as long as it still stands by its own: a little further, or on the other side of it.
            List<RectD> all = [.. marks.Values];
            double? near = Nearest(all), other = marks.TryGetValue(name.Id, out var own) ? 2 * own.MidY - name.WantedY : (double?)null;
            double? Within(double far) => near is { } y && Math.Abs(y - name.WantedY) <= far ? y : null;
            double at = Within(45) ?? (other is { } side && Next(side, down: true, all) == side ? side : (double?)null) ?? Within(110) ?? Nearest([]) ?? name.WantedY;
            placed.Add(At(at));
            result[name.Id] = new PointD(name.X, at);
        }
        return result;
    }
}
