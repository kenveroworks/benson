namespace Benson.Core.Brain;

/// <summary>How words that should show up on screen are looked for.</summary>
public static class CompletionCheck
{
    /// <summary>
    /// Text to look for, most specific first. On-screen text is matched within one line, so a long expectation
    /// is also tried by its opening four words.
    /// </summary>
    public static List<string> SearchTerms(string? expected)
    {
        if (string.IsNullOrWhiteSpace(expected))
            return [];

        var flat = expected.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (flat.Length == 0)
            return [];

        var terms = new List<string>(2);
        var full = string.Join(" ", flat);
        if (full.Length <= 60)
            terms.Add(full);
        if (flat.Length > 4)
            terms.Add(string.Join(" ", flat.Take(4)));
        if (terms.Count == 0)
            terms.Add(full.Length <= 60 ? full : full[..60]);
        return terms;
    }
}
