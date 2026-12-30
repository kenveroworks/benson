using System.Globalization;
using System.Text;

namespace Benson.Core.Brain;

/// <summary>The words of a text, for comparing what was said with something else. The same as <c>SkillText.words</c> on the Mac.</summary>
internal static class SpokenWords
{
    /// <summary>In lower case, split at everything that is no letter and no digit.</summary>
    public static List<string> Of(string? text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        // Half a character would keep the text from being put in order. Then an accent that is a sign of its own belongs to its letter.
        string whole = string.Concat((text ?? string.Empty).EnumerateRunes());
        foreach (var rune in whole.Normalize(NormalizationForm.FormC).ToLowerInvariant().EnumerateRunes())
        {
            if (IsPartOfAWord(rune) || (word.Length > 0 && Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark))
                word.Append(rune.ToString());
            else if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }
        if (word.Length > 0) words.Add(word.ToString());
        return words;
    }

    public static bool IsPartOfAWord(Rune rune) => Rune.IsLetter(rune) || Rune.IsNumber(rune);

    /// <summary>On one line, with single spaces.</summary>
    public static string OneLine(string? text) => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The start of a text, never with half a character at its end.</summary>
    public static string Start(string? text, int length)
    {
        text ??= string.Empty;
        if (text.Length <= length) return text;
        return text[..(length > 0 && char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
    }
}
