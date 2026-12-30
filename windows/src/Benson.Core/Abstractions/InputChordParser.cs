namespace Benson.Core.Abstractions;

/// <summary>
/// Pure chord token parser (preserves literal "+" in e.g. "ctrl++", "cmd++", auto-adds Shift for "+").
/// Also maps UTF-16 strings into safe chunks without splitting surrogate pairs.
/// </summary>
public static class InputChordParser
{
    public const long SyntheticEventTag = 0x4A52_5653_0001;

    private static readonly HashSet<string> Modifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "command", "meta", "super", "win", "windows", "⌘",
        "ctrl", "control", "⌃",
        "alt", "opt", "option", "⌥",
        "shift", "⇧"
    };

    public static bool IsModifier(string token) => Modifiers.Contains((token ?? string.Empty).Trim());

    /// <summary>
    /// The shortcuts in <paramref name="keys"/>, one after the other: "ctrl+x ctrl+s" is two. A modifier behind a finished
    /// shortcut begins the next one, and so does anything behind a shortcut that was written in one piece, as in ["ctrl+k", "s"].
    /// </summary>
    public static List<List<string>> Shortcuts(IReadOnlyList<string> keys)
    {
        static bool IsFinished(List<string> tokens) => tokens.Exists(IsModifier) && !tokens.TrueForAll(IsModifier);
        var all = new List<List<string>>();
        var now = new List<string>();
        bool isWhole = false;
        foreach (string piece in keys.SelectMany(Pieces))
        {
            var tokens = ParseChordTokens([piece]);
            if (IsFinished(now) && (isWhole || tokens.Exists(IsModifier)))
            {
                all.Add(now);
                now = [];
            }
            now.AddRange(tokens);
            isWhole = IsFinished(tokens);
        }
        // A modifier on its own at the end belongs to what stands before it: ["ctrl", "a", "shift"].
        if (all.Count > 0 && now.TrueForAll(IsModifier)) all[^1].AddRange(now);
        else if (now.Count > 0) all.Add(now);
        return all;
    }

    /// <summary>"ctrl+x, ctrl+s" in two. "ctrl+page down" and "ctrl+," stay whole.</summary>
    private static List<string> Pieces(string? text)
    {
        var pieces = new List<string>();
        foreach (string word in (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            bool begins = word.IndexOf('+') is > 0 and var plus && IsModifier(word[..plus]);
            if (pieces.Count == 0 || begins)
            {
                if (pieces.Count > 0 && pieces[^1].EndsWith(',') && !pieces[^1].EndsWith("+,", StringComparison.Ordinal)) pieces[^1] = pieces[^1][..^1];
                pieces.Add(word);
            }
            else pieces[^1] += " " + word;
        }
        return pieces;
    }

    public static List<string> ParseChordTokens(IReadOnlyList<string> rawTokens)
    {
        var result = new List<string>();
        foreach (var raw in rawTokens)
        {
            var t = (raw ?? string.Empty).Trim();
            if (t.Length == 0) continue;
            if (t == "+" || t == "plus")
            {
                if (!result.Any(x => x.Equals("shift", StringComparison.OrdinalIgnoreCase)))
                    result.Add("shift");
                result.Add("=");
                continue;
            }
            if (t.Contains('+') && t.Length > 1)
            {
                // Preserve trailing literal '+' like "ctrl++" or "cmd++"
                int trailingPlus = 0;
                int idx = t.Length - 1;
                while (idx >= 0 && t[idx] == '+') { trailingPlus++; idx--; }
                var core = t[..(t.Length - trailingPlus)];
                foreach (var part in core.Split('+', StringSplitOptions.RemoveEmptyEntries))
                {
                    var p = part.Trim().ToLowerInvariant();
                    if (p.Length > 0) result.Add(p);
                }
                if (trailingPlus >= 2)
                {
                    if (!result.Any(x => x.Equals("shift", StringComparison.OrdinalIgnoreCase)))
                        result.Add("shift");
                    result.Add("=");
                }
            }
            else
            {
                result.Add(t.ToLowerInvariant());
            }
        }
        return result;
    }

    public static List<string> Utf16SafeChunks(string text, int maxCodeUnits = 20)
    {
        var chunks = new List<string>();
        if (string.IsNullOrEmpty(text)) return chunks;
        maxCodeUnits = Math.Max(2, maxCodeUnits);
        int i = 0;
        while (i < text.Length)
        {
            int len = Math.Min(maxCodeUnits, text.Length - i);
            if (i + len < text.Length && char.IsHighSurrogate(text[i + len - 1]))
                len = Math.Max(1, len - 1);
            chunks.Add(text.Substring(i, len));
            i += len;
        }
        return chunks;
    }
}
