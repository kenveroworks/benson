using System.Text;

namespace Benson.Core.Brain;

/// <summary>
/// The places in a long text that a question is about, with the lines around them. No list of small words is needed: a word
/// counts for more the fewer lines have it.
/// </summary>
public static class TextSearch
{
    private const int LinesAround = 2;

    /// <summary>A paragraph can be one long line. In parts it can be told without telling all of it.</summary>
    private const int LongestLine = 400;

    /// <summary>Null when no word of the question is in the text.</summary>
    public static string? Around(string text, string question, int most)
    {
        var lines = LinesOf(text);
        var worth = new double[lines.Count];
        foreach (string word in WordsOf(question).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var at = Enumerable.Range(0, lines.Count).Where(i => lines[i].Contains(word, StringComparison.OrdinalIgnoreCase)).ToHashSet();
            double each = at.Count == 0 ? 0 : Math.Log(1 + (double)lines.Count / at.Count);
            // A sentence goes on in the next line, so a word there counts too, but only half.
            foreach (int i in at.SelectMany(i => new[] { i - 1, i, i + 1 }).Distinct())
                if (i >= 0 && i < lines.Count) worth[i] += at.Contains(i) ? each : each / 2;
        }
        double best = worth.DefaultIfEmpty().Max();
        if (best <= 0) return null;

        var told = new SortedSet<int>();
        int length = 0;
        foreach (int line in Enumerable.Range(0, lines.Count).Where(i => worth[i] >= best / 2).OrderByDescending(i => worth[i]).ThenBy(i => i))
        {
            var part = Enumerable.Range(line - LinesAround, 2 * LinesAround + 1).Where(i => i >= 0 && i < lines.Count && !told.Contains(i)).ToList();
            if (HeadingOf(lines, line) is { } heading && !told.Contains(heading)) part.Add(heading);
            int more = part.Sum(i => lines[i].Length + 3);
            if (told.Count > 0 && length + more > most) break;
            length += more;
            told.UnionWith(part);
        }

        var found = new StringBuilder();
        int last = -1;
        foreach (int i in told)
        {
            if (i > last + 1) found.Append("…\n");
            found.Append(lines[i]).Append('\n');
            last = i;
        }
        if (last < lines.Count - 1) found.Append('…');
        return found.ToString().TrimEnd();
    }

    /// <summary>The page, slide or sheet that a line is on. Our own readers write it as a line in brackets.</summary>
    private static int? HeadingOf(List<string> lines, int line)
    {
        for (int i = line; i >= 0; i--)
            if (lines[i].StartsWith('[') && lines[i].EndsWith(']')) return i;
        return null;
    }

    private static List<string> LinesOf(string text)
    {
        var lines = new List<string>();
        foreach (string whole in text.Split('\n'))
        {
            string line = whole.TrimEnd();
            while (line.Length > LongestLine)
            {
                int cut = line.LastIndexOf(' ', LongestLine);
                if (cut <= 0) cut = LongestLine;
                lines.Add(line[..cut]);
                line = line[cut..].TrimStart();
            }
            if (line.Length > 0) lines.Add(line);
        }
        return lines;
    }

    private static IEnumerable<string> WordsOf(string question)
    {
        var word = new StringBuilder();
        foreach (char c in question + " ")
        {
            if (char.IsLetterOrDigit(c)) { word.Append(c); continue; }
            if (word.Length > 0) yield return word.ToString();
            word.Clear();
        }
    }
}
