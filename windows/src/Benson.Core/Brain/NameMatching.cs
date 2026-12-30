using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Benson.Core.Accessibility;
using Benson.Core.Vision;

namespace Benson.Core.Brain;

/// <summary>How the name of a control compares with the name that was asked for.</summary>
public enum NameFit
{
    None,
    /// <summary>The control's name is only a part of what was asked for ("Save" for "Don't save").</summary>
    PartOfAsked,
    /// <summary>The words asked for are somewhere in it ("Don't save" for "Save").</summary>
    Inside,
    /// <summary>It begins with the words asked for and goes on ("Save as…" for "Save").</summary>
    Longer,
    /// <summary>One whole part of a name that an app has put together says just that ("Dates: Choose dates" for "Choose dates"), or its first few parts do ("Oslo - Maps - 512 MB" for "Oslo - Maps").</summary>
    Part,
    Same
}

/// <summary>
/// Compares names by their letters only. What a longer or a different name means is for the model to judge: it knows
/// that "Don't save" is not "Save", in every language, and a list of words in here never would. So only the same name
/// is pressed outright, see <see cref="TargetResolver.BestMatch"/>. The same rules as <c>NameMatching</c> on the Mac.
/// </summary>
public static partial class NameMatching
{
    public static NameFit Fit(string? asked, string? name)
    {
        string want = Plain(asked), have = Plain(name);
        if (want.Length == 0 || have.Length == 0) return NameFit.None;
        if (IsSame(want, have)) return NameFit.Same;
        if (WithoutKeys(name!) is var bare && bare.Length < name!.Length && IsSame(want, Plain(bare))) return NameFit.Part;
        if (PartsOf(name!) is { Count: > 1 } parts && parts.Exists(p => IsSame(want, p))) return NameFit.Part;
        if (have.StartsWith(want, StringComparison.Ordinal) && IsWordEdge(have, want.Length))
            return EndsIn(name!).Any(end => Plain(name![..end]) == want) ? NameFit.Part : NameFit.Longer;
        if (HoldsWords(want, have)) return NameFit.Inside;
        return HoldsWords(have, want) ? NameFit.PartOfAsked : NameFit.None;
    }

    /// <summary>
    /// Whether words that describe a control name this one: "Open Pulse Mini" names "Pulse Mini, $59, 4.1 stars". One part
    /// of the name has to stand in them. A number alone names nothing.
    /// </summary>
    public static bool Mentions(string? description, string? name)
    {
        if (Fit(description, name) != NameFit.None) return true;
        string words = Plain(description);
        return words.Length > 0 && !string.IsNullOrWhiteSpace(name) && PartsOf(name).Exists(p => p.Length >= 3 && p.Any(char.IsLetter) && HoldsWords(p, words));
    }

    /// <summary>A name without the keys that some programs read out behind it: "Settings Ctrl+Comma", "Save All [Ctrl+K S]".</summary>
    public static string WithoutKeys(string name) => name.Contains('+') && KeysBehind().Match(name) is { Success: true } found ? found.Groups[1].Value : name;

    [GeneratedRegex(@"^(.*?\S)\s+[\[(]?(?:\p{L}{2,}\+)+\S{1,12}(?:\s(?:\p{L}{2,}\+)*\S{1,12})?$", RegexOptions.CultureInvariant)]
    private static partial Regex KeysBehind();

    /// <summary>On every desktop a command whose name ends in an ellipsis does nothing yet: it opens a dialog that asks for more.</summary>
    public static bool AsksForMore(string? name) =>
        name is not null && WithoutKeys(name).TrimEnd(' ', '\'', '"') is var end && (end.EndsWith('…') || end.EndsWith("...", StringComparison.Ordinal));

    // ---------------- names that change by themselves ----------------

    /// <summary>
    /// The same letters and digits, only the signs are others. Some programs turn a small sign in front of a name while
    /// they work: "* Fix the menu" is "· Fix the menu" a moment later. Only for a name that nothing fits as it stands,
    /// because "Save!" is another control than "Save" where both are there. Short names stay out of it: "1" is not the "1)"
    /// of a list.
    /// </summary>
    public static bool DiffersOnlyInSigns(string? asked, string? name)
    {
        string want = WithoutSigns(asked);
        return SaysEnough(want) && want == WithoutSigns(name);
    }

    /// <summary>
    /// The name that was asked for was cut off at its end, also in the middle of a word, and this is how the whole one goes
    /// on: "Fix the men…" for "Fix the menu". A single word with dots behind it is a command: "Delete…" is not the beginning
    /// of "Deleted items". And a number is not the beginning of a longer one.
    /// </summary>
    public static bool IsCutOff(string? asked, string? name)
    {
        if (!AsksForMore(asked)) return false;
        string words = Plain(asked), want = WithoutSigns(asked), have = WithoutSigns(name);
        if (Enumerable.Range(0, words.Length).Count(i => IsOfWord(words[i]) && (i == 0 || !IsOfWord(words[i - 1]))) < 2) return false;
        if (!SaysEnough(want) || have.Length <= want.Length || !have.StartsWith(want, StringComparison.Ordinal) || IsMark(have[want.Length])) return false;
        return !char.IsNumber(want[^1]) || char.IsLetter(have[want.Length]);
    }

    /// <summary>
    /// The model is told only the beginning of a long name (<see cref="ControlList.Short"/>), so that is how it asks for it,
    /// with the dots at its end or without them.
    /// </summary>
    public static bool IsAsTold(string? asked, string? name)
    {
        if (name is null || ControlList.Short(name) == name || Plain(asked) is not { Length: > 0 } want) return false;
        return want == Plain(ControlList.Short(name)) || (OneSpaced(name) is var whole && ControlList.Short(whole) is var told && told != whole && want == Plain(told));
    }

    /// <summary>Like <see cref="Fit"/>, for looking a control up by its name: one that was cut off stands for the whole.</summary>
    internal static bool Fits(string asked, string? name, NameFit wanted) =>
        Fit(asked, name) == wanted || (wanted == NameFit.Same && IsAsTold(asked, name)) || (wanted == NameFit.Longer && IsCutOff(asked, name));

    private static bool SaysEnough(string letters) => letters.Any(IsLetter) && letters.Count(c => IsLetter(c) || char.IsNumber(c)) >= 3;

    private static bool IsOfWord(char c) => IsLetter(c) || char.IsNumber(c) || IsMark(c);

    /// <summary>Also one that takes two places. What is drawn in two, <see cref="Plain"/> has left out already.</summary>
    private static bool IsLetter(char c) => char.IsLetter(c) || char.IsSurrogate(c);

    /// <summary>A vowel or an accent that is written on the letter before it.</summary>
    private static bool IsMark(char c) => char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    /// <summary>The letters and digits of a name, and the few signs without which it would say something else.</summary>
    private static string WithoutSigns(string? name)
    {
        string text = Plain(name).Replace('\u2013', '-').Replace('\u2014', '-').Replace('\u2212', '-');
        var kept = new StringBuilder(text.Length);
        int from = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (!IsOfWord(text[i]) && !SaysSomething(text, i)) continue;
            // "1.5" is not "15", and nor is "1 - 5".
            if (char.IsNumber(text[i]) && kept.Length > 0 && char.IsNumber(kept[^1])) kept.Append(text, from, i - from);
            kept.Append(text[i]);
            from = i + 1;
        }
        return kept.ToString();
    }

    /// <summary>"5 €", "50 %", "Volume +", "C++", "Volume -", "Level -1", "&gt; 5 km" and "C#".</summary>
    private static bool SaysSomething(string text, int i)
    {
        char before = i > 0 ? text[i - 1] : ' ';
        string rest = text[(i + 1)..], next = rest.TrimStart(' ');
        bool isLast = rest.Length == 0, isBeforeNumber = next.Length > 0 && char.IsNumber(next[0]);
        return text[i] switch
        {
            '+' => isLast || IsOfWord(before) || isBeforeNumber,
            '-' => isLast || (!IsOfWord(before) && char.IsNumber(rest[0])),
            '<' or '>' or '\u2264' or '\u2265' => isBeforeNumber,
            '#' => IsLetter(before),
            '%' or '\u2030' => true,
            _ => char.GetUnicodeCategory(text[i]) == UnicodeCategory.CurrencySymbol
        };
    }

    // ---------------- parts of a comparison ----------------

    private static bool IsSame(string want, string have) => want == have || Joined(want) == Joined(have);

    /// <summary>
    /// Apps read a label, a value and a state out as one name. What stands between them is a colon, a comma, a bar, a
    /// bracket or a dash with room around it, the same in every language.
    /// </summary>
    private static List<string> PartsOf(string name)
    {
        var parts = new List<string>();
        int from = 0;
        foreach (int end in EndsIn(name))
        {
            if (Plain(name[from..end]) is { Length: > 0 } part) parts.Add(part);
            from = end + 1;
        }
        return parts;
    }

    /// <summary>Where each of its parts ends.</summary>
    private static IEnumerable<int> EndsIn(string name)
    {
        for (int i = 0; i <= name.Length; i++)
        {
            bool before = i == 0 || char.IsWhiteSpace(name[i - 1]), after = i + 1 >= name.Length || char.IsWhiteSpace(name[i + 1]);
            bool splits = i == name.Length || name[i] switch
            {
                ';' or '|' or '\u2022' or '\u00B7' or '(' or ')' or '[' or ']' or '\n' or '\uFF1A' or '\u3001' or '\uFF0C' => true,
                ':' or ',' => after,
                '-' or '\u2013' or '\u2014' => before && after,
                _ => false
            };
            if (splits) yield return i;
        }
    }

    /// <summary>
    /// A name without what belongs to its drawing: capitals, icons, quotation marks, the sign in front of a channel or a
    /// person, double spaces, and the dots or colon at its end. A name that is only a symbol ("+", "★") stays as it is.
    /// </summary>
    internal static string Plain(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        string text = name.Normalize(NormalizationForm.FormC).ToLowerInvariant().Replace('\u2019', '\'');
        var kept = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            var kind = Rune.GetUnicodeCategory(rune);
            bool isDrawing = kind is UnicodeCategory.OtherSymbol or UnicodeCategory.PrivateUse or UnicodeCategory.Format or UnicodeCategory.Control
                || rune.Value is >= 0xFE00 and <= 0xFE0F or '"' or '\u201C' or '\u201D' or '\u201E' or '\u00AB' or '\u00BB';
            if (isDrawing || Rune.IsWhiteSpace(rune)) kept.Append(' ');
            else kept.Append(rune.ToString());
        }
        for (int i = kept.Length - 2; i >= 0; i--)
            if (kept[i] is '#' or '@' && char.IsLetter(kept[i + 1]) && (i == 0 || kept[i - 1] == ' ')) kept.Remove(i, 1);
        string plain = OneSpaced(kept.ToString()).Trim(' ', '.', ':', '\u2026');
        return plain.Length > 0 ? plain : OneSpaced(text);
    }

    private static string OneSpaced(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>"log in" and "login", "wi-fi" and "wifi" are one name. "A+" and "A-", "1.5" and "15" are not.</summary>
    private static string Joined(string name)
    {
        var joined = new StringBuilder(name.Length);
        for (int i = 0; i < name.Length; i++)
        {
            bool isJoint = name[i] is ' ' or '-' or '\'' or '.' && i > 0 && i + 1 < name.Length && char.IsLetter(name[i - 1]) && char.IsLetter(name[i + 1]);
            if (!isJoint) joined.Append(name[i]);
        }
        return joined.ToString();
    }

    private static bool HoldsWords(string words, string text)
    {
        for (int at = text.IndexOf(words, StringComparison.Ordinal); at >= 0; at = text.IndexOf(words, at + 1, StringComparison.Ordinal))
            if (IsWordEdge(text, at) && IsWordEdge(text, at + words.Length)) return true;
        return false;
    }

    /// <summary>Whether a word can begin or end at <paramref name="index"/>. Scripts without spaces have no such places, so any will do.</summary>
    private static bool IsWordEdge(string text, int index)
    {
        if (index <= 0 || index >= text.Length) return true;
        char before = text[index - 1], after = text[index];
        if (!char.IsLetterOrDigit(before) || !char.IsLetterOrDigit(after)) return true;
        return OnScreenLabelSearch.IsUnspacedScript(before) || OnScreenLabelSearch.IsUnspacedScript(after);
    }
}
