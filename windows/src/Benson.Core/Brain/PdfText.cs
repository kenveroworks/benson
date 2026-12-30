using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Benson.Core.Brain;

/// <summary>
/// The words in a PDF, page by page. A PDF only says which letter stands where, so the lines are put together again from
/// their places: in the order in which they were written, which keeps the columns of a page apart, and with a tab
/// between the cells of a table.
/// </summary>
public static class PdfText
{
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(8);

    /// <summary>Null when it is locked with a password or broken, empty when it holds only pictures of text.</summary>
    /// <param name="most">Reading stops soon after so many characters.</param>
    public static string? Read(byte[] file, int most, CancellationToken ct = default)
    {
        try
        {
            using var pdf = PdfDocument.Open(file, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
            var text = new StringBuilder();
            bool hasWords = false;
            long end = Environment.TickCount64 + (long)Longest.TotalMilliseconds;
            for (int number = 1; number <= pdf.NumberOfPages && text.Length <= most; number++)
            {
                ct.ThrowIfCancellationRequested();
                bool isTooLate = Environment.TickCount64 > end;
                string page = isTooLate ? $"(not read, like the {pdf.NumberOfPages - number} pages after it, because it took too long)" : TextOf(pdf.GetPage(number));
                hasWords |= page.Length > 0;
                text.Append(text.Length > 0 ? "\n\n" : string.Empty).Append($"[Page {number}]\n").Append(page);
                if (isTooLate) break;
            }
            return hasWords ? text.ToString() : string.Empty;
        }
        // Whatever is wrong with the file, it is no reason to fail.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>What the last pages say. Null when that is not to be had.</summary>
    public static string? End(byte[] file, int most, CancellationToken ct = default)
    {
        try
        {
            using var pdf = PdfDocument.Open(file, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
            string text = string.Empty;
            long end = Environment.TickCount64 + (long)Longest.TotalMilliseconds;
            for (int number = pdf.NumberOfPages; number >= 1 && text.Length < most && Environment.TickCount64 < end; number--)
            {
                ct.ThrowIfCancellationRequested();
                if (TextOf(pdf.GetPage(number)) is { Length: > 0 } page) text = $"[Page {number}]\n{page}\n\n{text}";
            }
            return text.Length > most ? text[^most..] : text;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private readonly record struct Placed(string Text, int Order, double Left, double Right, double Line, double Size);

    private static string TextOf(Page page)
    {
        var words = page.GetWords().Where(w => !string.IsNullOrWhiteSpace(w.Text) && w.Letters.Count > 0)
            .Select(w => new Placed(w.Text, w.Letters[0].TextSequence, w.BoundingBox.Left, w.BoundingBox.Right, w.Letters[0].StartBaseLine.Y, Math.Max(w.Letters[0].PointSize, 1)))
            .OrderBy(w => w.Order).ThenBy(w => w.Left);
        var text = new StringBuilder();
        Placed? before = null;
        foreach (var word in words)
        {
            if (before is { } last) text.Append(Between(last, word));
            text.Append(word.Text);
            before = word;
        }
        return text.ToString();
    }

    private static string Between(Placed last, Placed next)
    {
        double size = Math.Max(last.Size, next.Size), down = last.Line - next.Line, gap = next.Left - last.Right;
        if (Math.Abs(down) >= 0.5 * size || gap <= -0.5 * size) return down > 1.9 * size || down < -0.5 * size ? "\n\n" : "\n";
        // A small raised number belongs to the word before it.
        return gap > 0.9 * size ? "\t" : gap < 0.08 * size && Math.Abs(down) > 0.05 * size ? string.Empty : " ";
    }
}
