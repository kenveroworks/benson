using Benson.Core.Models;

namespace Benson.Core.Vision;

/// <summary>
/// A screen is read in strips at the same time, which takes less than half as long as in one piece. Neighbours overlap, so
/// that every line of text is whole in one of them. A strip in which nothing has changed is not read again.
/// </summary>
public static class ScreenStrips
{
    /// <summary>Rows <paramref name="From"/> to <paramref name="To"/> are read, and the lines whose middle is between <paramref name="Top"/> and <paramref name="Bottom"/> are this strip's.</summary>
    public readonly record struct Strip(int From, int To, int Top, int Bottom);

    private const int LeastRows = 280;
    /// <summary>How near to the middle between two strips a line may belong to either.</summary>
    private const double EitherRows = 4;

    public static IReadOnlyList<Strip> Of(int height, int most)
    {
        int count = Math.Clamp(height / LeastRows, 1, Math.Max(1, most));
        // Text of this height is whole in one of two neighbours.
        int margin = Math.Max(40, height / 30);
        return [.. Enumerable.Range(0, count).Select(i =>
        {
            int top = (int)((long)height * i / count), bottom = (int)((long)height * (i + 1) / count);
            return new Strip(Math.Max(0, top - margin), Math.Min(height, bottom + margin), top, bottom);
        })];
    }

    /// <summary>
    /// The lines of the whole picture, from top to bottom. Null when one was cut through: then the picture has to be read in
    /// one piece.
    /// </summary>
    /// <param name="read">What was read in each strip, placed in the whole picture (0 to 1).</param>
    public static List<OcrLine>? Join(IReadOnlyList<Strip> strips, IReadOnlyList<IReadOnlyList<OcrLine>> read, int height)
    {
        var all = new List<OcrLine>();
        for (int i = 0; i < strips.Count; i++)
        {
            var strip = strips[i];
            int before = all.Count;
            foreach (var line in read[i])
            {
                var box = line.NormalizedBounds;
                double middle = box.MidY * height;
                if (middle < strip.Top - EitherRows || middle > strip.Bottom + EitherRows) continue;
                if ((strip.From > 0 && box.Top * height < strip.From + 1.5) || (strip.To < height && box.Bottom * height > strip.To - 1.5)) return null;
                // Both strips have it. Only what the one above has all of is left out.
                if (middle < strip.Top + EitherRows + 1 && all.Take(before).Any(l => Covers(l.NormalizedBounds, box))) continue;
                all.Add(line);
            }
        }
        return all;
    }

    private static bool Covers(RectD whole, RectD part)
    {
        double width = Math.Min(whole.Right, part.Right) - Math.Max(whole.Left, part.Left);
        double height = Math.Min(whole.Bottom, part.Bottom) - Math.Max(whole.Top, part.Top);
        return width >= part.Width * 0.97 && height >= part.Height * 0.6;
    }
}
