using Benson.Core.Models;

namespace Benson.Core.Vision;

/// <summary>How much a piece of on-screen text stands on its own, the way the label of a button or link does.</summary>
public enum LabelStanding
{
    /// <summary>The letters sit inside another word ("ok" in "book").</summary>
    PartOfWord,
    /// <summary>A word inside a sentence or a longer line.</summary>
    InsideText,
    /// <summary>A short line that holds the label and a few words more ("Save as…" for "Save").</summary>
    ShortLabel,
    /// <summary>Exactly the label, on a line or in a column of its own.</summary>
    Alone
}

/// <summary>
/// Finds a control by its label on a screen known only from a picture. The same word is often on screen twice: in
/// the text that explains the choice and on the button itself. Text that stands alone wins over a word inside a
/// sentence; only between equals does nearness decide. Same rules as <c>OnScreenLabelSearch.swift</c>.
/// </summary>
public static class OnScreenLabelSearch
{
    /// <summary>A label may hold this many words more than were asked for and still be a label.</summary>
    private const int ExtraLabelWords = 3;
    /// <summary>Words further apart than this many line heights are separate labels that were read as one line.</summary>
    private const double ColumnGapInLineHeights = 1.0;
    /// <summary>Lines of one paragraph are closer than this many line heights. Buttons and menu rows have padding.</summary>
    private const double ParagraphGapInLineHeights = 0.55;

    private readonly record struct PlacedWord(int Start, int End, RectD Frame);

    /// <summary>
    /// How the match at <paramref name="start"/> on line <paramref name="lineIndex"/> stands, and the whole label
    /// it belongs to. The lines are in screen points, so that widths and heights can be compared.
    /// </summary>
    public static (LabelStanding Standing, string Label) Describe(IReadOnlyList<OcrLine> lines, int lineIndex, int start, int length)
    {
        var line = lines[lineIndex];
        var text = line.Text;
        var (pieceStart, pieceEnd, frame) = PieceAround(line, start, start + length);
        var standing = StandingOf(text, start, length, pieceStart, pieceEnd);
        if (standing > LabelStanding.InsideText && ContinuesParagraph(frame, lineIndex, lines))
            standing = LabelStanding.InsideText;
        return (standing, standing == LabelStanding.ShortLabel ? text[pieceStart..pieceEnd].Trim() : text.Substring(start, length));
    }

    private static LabelStanding StandingOf(string text, int start, int length, int pieceStart, int pieceEnd)
    {
        if (!IsWordBoundary(text, start) || !IsWordBoundary(text, start + length))
            return LabelStanding.PartOfWord;
        var query = text.Substring(start, length).Trim();
        var label = text[pieceStart..pieceEnd].Trim();
        if (string.Equals(label, query, StringComparison.OrdinalIgnoreCase))
            return LabelStanding.Alone;
        // Icons, bullets, brackets, key symbols and a closing "…" belong to a button's drawing, not to its name.
        // A question mark or full stop belongs to a sentence, so "Delete file?" is the question, not the button.
        var bare = TrimDecoration(label);
        if (string.Equals(bare, TrimDecoration(query), StringComparison.OrdinalIgnoreCase))
            return LabelStanding.Alone;
        if (Core(label) == Core(query))
            return LabelStanding.ShortLabel;
        if (ReadsAsRunningText(bare))
            return LabelStanding.InsideText;
        return WordCount(bare) <= WordCount(query) + ExtraLabelWords ? LabelStanding.ShortLabel : LabelStanding.InsideText;
    }

    /// <summary>Whether a line reads as a sentence and not as the name of a control.</summary>
    public static bool ReadsAsRunningText(string? text)
    {
        var t = (text ?? string.Empty).TrimEnd();
        if (t.Length == 0) return false;
        if (".?!。？！｡".Contains(t[^1]) && !t.EndsWith("..", StringComparison.Ordinal)) return true;
        for (int i = 0; i + 1 < t.Length; i++)
        {
            if (",.;?!".Contains(t[i]) && char.IsWhiteSpace(t[i + 1])) return true;
        }
        return t.AsSpan().IndexOfAny("，、。；？！") >= 0;
    }

    /// <summary>Words in <paramref name="text"/>. Scripts written without spaces count two characters as a word.</summary>
    public static int WordCount(string? text)
    {
        int words = 0, unspaced = 0;
        bool inWord = false;
        foreach (char c in text ?? string.Empty)
        {
            if (IsUnspacedScript(c))
            {
                unspaced++;
                inWord = false;
            }
            else if (char.IsLetterOrDigit(c))
            {
                if (!inWord) words++;
                inWord = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                inWord = false;
            }
        }
        return words + (unspaced + 1) / 2;
    }

    private static bool IsWordBoundary(string text, int index)
    {
        if (index <= 0 || index >= text.Length) return true;
        char before = text[index - 1], after = text[index];
        if (!char.IsLetterOrDigit(before) || !char.IsLetterOrDigit(after)) return true;
        return IsUnspacedScript(before) || IsUnspacedScript(after);
    }

    /// <summary>Thai, Lao, Chinese and Japanese, which are written without spaces between words.</summary>
    internal static bool IsUnspacedScript(char c) =>
        c is (>= '\u0E00' and <= '\u0EFF') or (>= '\u3040' and <= '\u30FF') or (>= '\u3400' and <= '\u9FFF');

    private static string TrimDecoration(string text)
    {
        int a = 0, b = text.Length;
        while (a < b && !char.IsLetterOrDigit(text[a])) a++;
        while (b > a && !char.IsLetterOrDigit(text[b - 1]))
        {
            char c = text[b - 1];
            if ("?!。？！".Contains(c)) break;
            if (c == '.')
            {
                if (b - 2 < a || text[b - 2] != '.') break;
                while (b > a && text[b - 1] == '.') b--;
            }
            else
            {
                b--;
            }
        }
        return text[a..b];
    }

    private static string Core(string text) =>
        string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>The stretch of a line around a match, cut where a gap is too wide to be a space between two words.</summary>
    private static (int Start, int End, RectD Frame) PieceAround(OcrLine line, int start, int end)
    {
        var words = PlaceWords(line);
        int first = words.FindIndex(w => w.End > start && w.Start < end);
        int last = words.FindLastIndex(w => w.End > start && w.Start < end);
        if (first < 0) return (0, line.Text.Length, line.NormalizedBounds);
        double widest = line.NormalizedBounds.Height * ColumnGapInLineHeights;
        while (first > 0 && words[first].Frame.Left - words[first - 1].Frame.Right <= widest) first--;
        while (last + 1 < words.Count && words[last + 1].Frame.Left - words[last].Frame.Right <= widest) last++;
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        for (int i = first; i <= last; i++)
        {
            var f = words[i].Frame;
            left = Math.Min(left, f.Left);
            top = Math.Min(top, f.Top);
            right = Math.Max(right, f.Right);
            bottom = Math.Max(bottom, f.Bottom);
        }
        return (words[first].Start, words[last].End, new RectD(left, top, right - left, bottom - top));
    }

    /// <summary>The words of a line with their places. Empty when a word has no place or is not in the text.</summary>
    private static List<PlacedWord> PlaceWords(OcrLine line)
    {
        var placed = new List<PlacedWord>();
        int from = 0;
        foreach (var w in line.Words ?? [])
        {
            if (w.Text.Length == 0) continue;
            int at = line.Text.IndexOf(w.Text, from, StringComparison.Ordinal);
            if (at < 0 || w.NormalizedBounds.IsEmpty) return [];
            from = at + w.Text.Length;
            placed.Add(new PlacedWord(at, from, w.NormalizedBounds));
        }
        return placed;
    }

    /// <summary>
    /// A sentence that wraps leaves its last words alone on a line. They sit right under a longer line of the same
    /// size, with no room for a button's edge between them.
    /// </summary>
    private static bool ContinuesParagraph(RectD piece, int index, IReadOnlyList<OcrLine> lines)
    {
        double h = piece.Height;
        if (h <= 0) return false;
        for (int i = 0; i < lines.Count; i++)
        {
            var above = lines[i].NormalizedBounds;
            if (i == index || above.Width <= piece.Width || WordCount(lines[i].Text) <= ExtraLabelWords) continue;
            double ratio = above.Height / h;
            double gap = piece.Top - above.Bottom;
            if (ratio is <= 0.7 or >= 1.4 || gap <= -0.5 * h || gap >= ParagraphGapInLineHeights * h) continue;
            if (Math.Abs(above.Left - piece.Left) < 0.6 * h || Math.Abs(above.MidX - piece.MidX) < 0.6 * h) return true;
        }
        return false;
    }
}
