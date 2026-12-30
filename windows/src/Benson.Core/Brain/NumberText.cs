using System.Globalization;
using System.Text.RegularExpressions;

namespace Benson.Core.Brain;

/// <summary>Numbers the way number fields show them: "07", "28 pt", "0,5".</summary>
public static partial class NumberText
{
    /// <summary>A number and nothing else: "3", "-2.5", "1,234.50". A date is none.</summary>
    public static bool IsPlain(string? text) => text is not null && PlainNumber().IsMatch(text.Trim());

    /// <summary>
    /// Whether a field that shows <paramref name="shown"/> holds what was typed. A number counts as a number, so "07" and
    /// "7 pt" hold 7, and "27" does not.
    /// </summary>
    public static bool Holds(string? shown, string typed)
    {
        shown ??= string.Empty;
        if (One(typed) is { } asked && One(shown) is { } now)
        {
            if (asked.Unit.Length > 0 && now.Unit.Length > 0 && !asked.Unit.Equals(now.Unit, StringComparison.OrdinalIgnoreCase)) return false;
            // Where a field shows no comma any more, the "1,234" that was typed can have been a decimal.
            return now.Number == asked.Number || now.Thousands == asked.Number || (now.Number == asked.Thousands && shown.Contains(typed.Trim(), StringComparison.Ordinal));
        }
        // A word, a date or a time: there is no one number to compare.
        List<string> there = Parts(shown), wanted = Parts(typed);
        return wanted.Count > 0 && Enumerable.Range(0, there.Count).Any(i => there.Count - i >= wanted.Count && wanted.Zip(there.Skip(i)).All(p => IsIn(p.First, p.Second)));

        static bool IsIn(string part, string whole) => part == whole || (char.IsLetter(part[0]) && whole.StartsWith(part, StringComparison.Ordinal));
    }

    /// <summary>
    /// Whether a number field took what was typed into it. It takes what it likes: a word does nothing in most of them, and
    /// "31" is a 3 in a month. It can show the name of a month for its number, and an app reckons "1 cm" over into inches.
    /// </summary>
    /// <param name="was">What it held before.</param>
    /// <param name="now">What it holds now. Null when it does not tell, and then this is null as well.</param>
    public static bool? Took(string typed, string? was, string? now, bool isInPage)
    {
        if (now is null) return null;
        if (Holds(now, typed)) return true;
        if (now == (was ?? string.Empty)) return false;
        string digits = Digits(now);
        return IsPlain(typed) ? digits.Length == 0 && now.Any(char.IsLetter) : !isInPage && digits.Length > 0 && digits != Digits(typed);
    }

    /// <summary>What was typed stands in the old number now, before it, behind it or in it: "3" made "23" of "2".</summary>
    public static bool IsMixed(string typed, string? was, string? now)
    {
        string more = Digits(typed), old = Digits(was), all = Digits(now);
        return more.Length > 0 && old.Length > 0 && Enumerable.Range(0, old.Length + 1).Any(i => old.Insert(i, more) == all);
    }

    /// <summary>
    /// What goes into a number field, and what comes behind it from the first Tab or line break on. That one leaves the field or
    /// sends a form, so it is typed once the field has taken its part. Null for a text that has none for the field.
    /// </summary>
    public static (string Inside, string Behind)? Split(string? text)
    {
        string all = text ?? string.Empty, inside = string.Concat(all.TakeWhile(c => !char.IsControl(c)));
        return string.IsNullOrWhiteSpace(inside) ? null : (inside.Trim(), all[inside.Length..]);
    }

    /// <summary>
    /// Which of the boxes in a row the last part of a text went into: "27/2027" and "272027" go through the boxes of a week.
    /// Null when they do not hold all of it, one part after the other.
    /// </summary>
    public static int? LastPart(string typed, IReadOnlyList<string?> boxes)
    {
        if (!IsPlain(typed))
        {
            for (int i = 1; i < boxes.Count; i++)
                if (Holds(string.Join(' ', boxes.Take(i + 1)), typed)) return i;
            return null;
        }
        string rest = Digits(typed);
        int last = -1;
        if (typed.Trim().Length != rest.Length) return null;
        // A code has a box for each digit. No date or time has so many boxes that hold only one.
        if (rest.Length > 3 && rest.Length <= boxes.Count && rest.Zip(boxes).All(p => Digits(p.Second) == p.First.ToString())) return rest.Length - 1;
        // Nothing stands between the parts, so each has all its digits. A "31" that became a March and a 1 was one number.
        while (rest.Length > 0)
        {
            if (++last >= boxes.Count || boxes[last] is not { Length: > 0 } box) return null;
            string number = Digits(box).TrimStart('0'), part = rest[..Math.Min(rest.Length, Math.Max(2, number.Length))];
            if (part.Length < 2 || part.TrimStart('0') != number) return null;
            rest = rest[part.Length..];
        }
        return last > 0 ? last : null;
    }

    /// <param name="now">What the field holds instead.</param>
    /// <param name="behind">A Tab or a line break was to follow, and was not typed.</param>
    public static string Told(string typed, string field, string now, bool behind = false) =>
        $"typed '{Short(typed)}', but {field} {(now.Trim() is { Length: > 0 } shown ? $"shows '{Short(shown)}'" : "is empty")}{(behind ? ", so what comes behind it was not typed" : string.Empty)}";

    private static string Short(string text) => text.Length > 60 ? text[..60] : text;

    /// <summary>The only number in a text, the same number if its signs stand between thousands, and what is written around it.</summary>
    private static (string Number, string? Thousands, string Unit)? One(string text)
    {
        if (OneNumber().Match(text) is not { Success: true, Groups: var parts }) return null;
        string minus = parts[2].Length > 0 ? "-" : string.Empty, found = parts[3].Value;
        string unit = string.Concat($"{parts[1].Value}{parts[4].Value}".Where(c => !char.IsWhiteSpace(c) && c is not ('.' or ',')));
        string? thousands = DividedThousands().IsMatch(found) ? $"{minus}{Digits(found)}." : null;
        int last = found.LastIndexOfAny(['.', ',']);
        // Only one sign can stand before the decimals, so one that comes twice stands between thousands.
        if (last >= 0 && found.IndexOf(found[last]) < last) return thousands is null ? null : (thousands, null, unit);
        string whole = Digits(last < 0 ? found : found[..last]).TrimStart('0'), rest = last < 0 ? string.Empty : Digits(found[last..]).TrimEnd('0');
        return ($"{minus}{whole}.{rest}", thousands, unit);
    }

    /// <summary>The numbers and words of a text, one by one: "02:30 PM" has a 2, a 30 and a "pm".</summary>
    private static List<string> Parts(string text) =>
        [.. NumberOrWord().Matches(text).Select(m => char.IsDigit(m.Value[0]) ? Digits(m.Value).TrimStart('0').PadLeft(1, '0') : m.Value.ToLowerInvariant())];

    private static string Digits(string? text) => string.Concat((text ?? string.Empty).Where(char.IsDigit).Select(c => CharUnicodeInfo.GetDecimalDigitValue(c)));

    [GeneratedRegex(@"^(?=.*\d)[\u2212-]?(?:\d{1,3}(?:[.,]\d{3})+|\d*)(?:[.,]\d+)?$")]
    private static partial Regex PlainNumber();

    [GeneratedRegex(@"^([^\d.,\u2212-]*)([\u2212-]?)([.,]?\d(?:[\d.,'\u2019\p{Zs}]*\d)?)(\D*)$")]
    private static partial Regex OneNumber();

    [GeneratedRegex(@"^[1-9]\d{0,2}(?:(?:\.\d{3})+|(?:,\d{3})+)$")]
    private static partial Regex DividedThousands();

    [GeneratedRegex(@"\d+|\p{L}+")]
    private static partial Regex NumberOrWord();
}
