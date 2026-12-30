using Benson.Core.Audio;

namespace Benson.Linux.Platform.Tools;

/// <summary>Everyday English words from the spelling dictionary that comes with the desktop. Read once, when it is first needed.</summary>
public sealed class LinuxEverydayWords(IReadOnlyList<string>? places = null) : IEverydayWords
{
    private static readonly string[] UsualPlaces =
    [
        "/usr/share/hunspell/en_US.dic", "/usr/share/hunspell/en_GB.dic", "/usr/share/myspell/en_US.dic", "/usr/share/myspell/dicts/en_US.dic",
        "/usr/share/dict/words", "/usr/share/dict/american-english", "/usr/share/dict/british-english"
    ];

    private readonly Lazy<HashSet<string>?> _words = new(() => Read(places ?? UsualPlaces));

    public bool? Contains(string word)
    {
        if (_words.Value is not { } words) return null;
        string low = word.ToLowerInvariant();
        return words.Contains(low) || Bases(low).Any(words.Contains);
    }

    /// <summary>Spelling dictionaries hold "meet", not "meets", "meeting" or "meetings".</summary>
    private static IEnumerable<string> Bases(string word)
    {
        foreach (string ending in new[] { "'s", "s", "es", "ed", "d", "ing", "ings", "er", "ers", "r", "ly", "ies", "ied", "n't" })
        {
            if (word.Length - ending.Length < 2 || !word.EndsWith(ending, StringComparison.Ordinal)) continue;
            string stem = word[..^ending.Length];
            yield return stem;
            if (ending is "ing" or "ings" or "ed" or "er" or "ers") yield return stem + "e";
            if (ending is "ies" or "ied") yield return stem + "y";
            if (stem.Length > 2 && stem[^1] == stem[^2]) yield return stem[..^1];
        }
    }

    private static HashSet<string>? Read(IReadOnlyList<string> places)
    {
        foreach (string place in places)
        {
            try
            {
                if (!File.Exists(place)) continue;
                // "meet/SGJ": the word and how it may end. One with a capital is a name.
                HashSet<string> words = [.. File.ReadLines(place).Select(line => line.Split('/', '\t')[0].Trim()).Where(word => word.Length > 0 && char.IsLower(word[0]))];
                if (words.Count > 1_000) return words;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { /* The next one. */ }
        }
        return null;
    }
}
