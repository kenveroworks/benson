using System.Text;

namespace Benson.Core.Audio;

/// <summary>
/// An English sentence as the sounds the reply voice reads: the word list first, then letter names for initials ("FBI"),
/// the parts of a compound, "'s" by rule, and a small model for the names nobody listed.
/// </summary>
public sealed class EnglishSounds(EnglishWordList words, bool british, Func<string, string?> unknownWord)
{
    /// <summary>Punctuation the voice knows as a pause or a tone.</summary>
    private const string Pauses = ";:,.!?—…\"()“”";

    private const string Vowels = "AIOQWYaeiouæɑɒɔəɛɜɪʊʌᵻɐ";

    public string Of(string sentence)
    {
        var said = new List<string>();
        bool hasWord = false;
        foreach (string piece in Split(NumbersInWords.Written(sentence).Replace('’', '\'').Replace('‘', '\'')))
        {
            if (piece.Length == 1 && !char.IsLetterOrDigit(piece[0]))
            {
                if (!Pauses.Contains(piece[0])) continue;
                if (said.Count == 0) said.Add(piece);
                else said[^1] += piece;
            }
            else if (Word(piece, mayAskModel: true) is { Length: > 0 } sounds)
            {
                said.Add(sounds);
                hasWord = true;
            }
        }
        if (!hasWord) return "";
        return WithWeakForms(string.Join(' ', said)).Replace('ɾ', 'T').Replace('ʔ', 't');
    }

    /// <summary>
    /// "The", "a", "an" and "to" as people say them inside a sentence: "thuh window", "thee app", "uh page". The word list
    /// has only the way they sound alone.
    /// </summary>
    public static string WithWeakForms(string sounds)
    {
        string[] said = sounds.Split(' ');
        for (int i = 0; i + 1 < said.Length; i++)
        {
            string next = said[i + 1].TrimStart('ˈ', 'ˌ', '"', '“', '(');
            bool vowel = next.Length > 0 && Vowels.Contains(next[0]);
            said[i] = said[i] switch
            {
                "A" => "ɐ",
                "æn" or "an" => "ɐn",
                "ði" or "ðə" => vowel ? "ði" : "ðə",
                "tu" or "tuː" => vowel ? "tʊ" : "tə",
                _ => said[i]
            };
        }
        return string.Join(' ', said);
    }

    private string? Word(string word, bool mayAskModel)
    {
        // The list has these two as words ("eye", "us"), but in capitals they are read as letters.
        if (word is "AI" or "US" && Letters(word) is { } spelled) return spelled;
        if (Listed(word) is { } listed) return listed;
        if (word.Length is >= 2 and <= 5 && word.All(char.IsAsciiLetterUpper) && Letters(word) is { } initials) return initials;

        bool owns = word.Length >= 3 && word.EndsWith("'s", StringComparison.OrdinalIgnoreCase);
        if (owns && word.Contains('-') && Listed(word[..^2]) is { } whole) return whole + Ending(whole);
        if (word.Contains('-'))
        {
            var parts = word.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(part => Word(part, mayAskModel)).ToList();
            if (parts.Count >= 2 && parts.All(part => !string.IsNullOrEmpty(part))) return string.Join(' ', parts);
        }
        if (owns && Word(word[..^2], mayAskModel: false) is { } stem) return stem + Ending(stem);

        string bare = Bare(word);
        return mayAskModel && bare.Length > 0 ? words.Name(bare) ?? unknownWord(bare) : null;
    }

    private string? Listed(string word)
    {
        string bare = Bare(word);
        return words.Exact(word) ?? words.Exact(bare) ?? words.Lowercase(word.ToLowerInvariant()) ?? words.Lowercase(bare);
    }

    private string? Letters(string word)
    {
        var names = word.Select(letter => words.Exact(letter.ToString())).ToList();
        return names.All(name => name is not null) ? string.Join(' ', names) : null;
    }

    /// <summary>How "'s" sounds after a word: "Slack's", "Anna's", "the boss's".</summary>
    private string Ending(string sounds) => sounds[^1] switch
    {
        'p' or 't' or 'k' or 'f' or 'θ' => "s",
        's' or 'z' or 'ʃ' or 'ʒ' or 'ʧ' or 'ʤ' => british ? "ɪz" : "ᵻz",
        _ => "z"
    };

    private static string Bare(string word) =>
        new(word.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == '\'').ToArray());

    /// <summary>Words with their inner apostrophes and hyphens, and every other sign by itself.</summary>
    private static IEnumerable<string> Split(string text)
    {
        var word = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            bool inside = c == '\'' && word.Length > 0 && i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1]);
            if (char.IsLetterOrDigit(c) || c == '-' || inside || char.IsSurrogate(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                word.Append(c);
                continue;
            }
            if (word.Length > 0) yield return word.ToString();
            word.Clear();
            if (!char.IsWhiteSpace(c)) yield return c.ToString();
        }
        if (word.Length > 0) yield return word.ToString();
    }
}
