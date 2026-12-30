using System.Globalization;
using System.Text.RegularExpressions;

namespace Benson.Core.Accessibility;

/// <summary>What a text comes to where one of the boxes of a date field has the keyboard: a date, numbers, or why not.</summary>
/// <param name="Behind">What follows from a Tab or a line break on.</param>
internal sealed record TypedDate(string Behind)
{
    /// <summary>It is for all the boxes.</summary>
    public WrittenDate? Date { get; init; }
    /// <summary>The numbers of <see cref="Date"/> were read in the order of the boxes, and not as somebody writes a date.</summary>
    public bool IsInOrder { get; init; }
    /// <summary>A number for each box, from the one with the keyboard on. The half of the day is 0 or 1.</summary>
    public IReadOnlyList<int>? Numbers { get; init; }
    /// <summary>Why it is not typed, in words for the model.</summary>
    public string? Refusal { get; init; }
}

// What is typed where one of the boxes of a date field has the keyboard. The same as `DateTyping.swift` on the Mac.
public static partial class DateField
{
    /// <summary>Chromium can tell so long after a Tab that the keyboard is still where it was.</summary>
    internal const int LateMs = 200;

    private static readonly char[] Ends = ['\t', '\n', '\v', '\f', '\r', '\u0085', '\u2028', '\u2029'];

    /// <summary>How many digits fill the box.</summary>
    private static int Width(DatePart part) => part == DatePart.Year ? 4 : 2;

    /// <summary>The numbers that the box for <paramref name="part"/> can have. Nobody means the year 27.</summary>
    /// <param name="box">It can say itself what it takes.</param>
    internal static (int Min, int Max)? Range(DatePart part, DateBox? box = null, bool hasHalf = false)
    {
        (int Min, int Max)? told = box is { Min: { } min, Max: { } max } && (max > min || (max == min && min > 0)) ? ((int)min, (int)max) : null;
        return part switch
        {
            DatePart.Year => told is var (first, last) ? (Math.Clamp(first, 1000, 9999), Math.Clamp(last, 1000, 9999)) : (1000, 9999),
            DatePart.Month => told ?? (1, 12),
            DatePart.Day => told ?? (1, 31),
            DatePart.Hour => told ?? (hasHalf ? (1, 12) : (0, 23)),
            DatePart.Minute or DatePart.Second => told ?? (0, 59),
            _ => null
        };
    }

    /// <summary>What each box is for. Null when nobody knows, as in Firefox, where they do not tell what they take.</summary>
    internal static IReadOnlyList<DatePart>? PartsOf(DateReading field, IReadOnlyList<DatePart>? likely = null) =>
        field.BoxesTell && Layouts(field.Boxes, AnyTime, likely ?? Order()) is [var known] ? known : null;

    /// <summary>A whole date, and what comes behind it.</summary>
    /// <param name="isBoth">The field takes a day and a time, and a Tab can stand between them.</param>
    private static (WrittenDate Date, string Behind)? Whole(string text, IReadOnlyList<DatePart> likely, bool isBoth = false)
    {
        static int endOf(string line) => line.IndexOfAny(Ends) is >= 0 and var at ? at : line.Length;
        string start = text.TrimStart(), day = start[..endOf(start)], rest = start[day.Length..];
        if (isBoth && rest.Length > 0)
        {
            string next = rest[(rest.StartsWith("\r\n", StringComparison.Ordinal) ? 2 : 1)..], time = next[..endOf(next)];
            if (time.Length > 0 && WrittenDate.Read($"{day} {time}", likely) is { Day: not null, Time: not null } both) return (both, next[time.Length..]);
        }
        return WrittenDate.Read(day, likely) is { } date ? (date, rest) : null;
    }

    /// <summary>Whether a text can be for the boxes of a date. Asked before the app is, which takes longer.</summary>
    internal static bool MayBeTyped(string? text) => text is not null && (OnlyNumbers().IsMatch(text) || Whole(text, Order()) is not null);

    /// <summary>What a text comes to while box <paramref name="at"/> has the keyboard. Null when it is a text like any other.</summary>
    /// <param name="at">Null when the app does not say which one has it.</param>
    /// <param name="parts">What the boxes are for, see <see cref="PartsOf"/>.</param>
    /// <param name="what">The field in words.</param>
    internal static TypedDate? Typed(string text, int? at, IReadOnlyList<DateBox> boxes, IReadOnlyList<DatePart>? parts, string what, IReadOnlyList<DatePart>? likely = null)
    {
        likely ??= Order();
        if (Whole(text, likely, isBoth: boxes.Count > 4) is var (whole, rest)) return new(rest) { Date = whole };
        if (OnlyNumbers().Match(text) is not { Success: true } found) return null;
        string all = found.Groups["all"].Value, behind = found.Groups["behind"].Value;
        var numbers = found.Groups["number"].Captures.Select(c => c.Value).ToList();
        int? half = found.Groups["half"] is { Success: true } of ? of.Value is "p" or "P" ? 1 : 0 : null;
        // "25122027" is a day in every order, also where the month comes first.
        var only = WrittenDate.Read(all, likely, inField: true) is { } one ? new TypedDate(behind) { Date = one } : null;
        if (parts is null) return only ?? UpToTheTab();
        var places = Enumerable.Range(0, parts.Count).Where(i => parts[i] != DatePart.Half).ToList();
        int halfBox = parts.ToList().IndexOf(DatePart.Half);

        if (Cut(0) is { } every && every.Count == places.Count)
        {
            // "1430" says which half of the day it is, and "0230" does not.
            bool isOpen = halfBox >= 0 && half is null && every.Exists(n => parts[n.Box] == DatePart.Hour && Number(n.Digits) is >= 1 and <= 12);
            if (!isOpen)
            {
                var (date, why) = Together(every, half is not null ? (1, 12) : halfBox >= 0 ? (0, 23) : null);
                return date is not null ? new(behind) { Date = date, IsInOrder = true } : only ?? Refused(why);
            }
        }
        if (at is not { } first || !places.Contains(first)) return only ?? UpToTheTab();
        if (Cut(first) is { } some)
        {
            int last = some[^1].Box, end = half is null ? last : Math.Max(last, halfBox);
            List<int> pieces = [.. Enumerable.Range(first, end - first + 1).Select(box => box == halfBox ? half : some.Exists(n => n.Box == box) ? Number(some.Find(n => n.Box == box).Digits) : null).OfType<int>()];
            // The half of the day comes with all of the time.
            bool isAll = half is null || (last == places[^1] && halfBox >= first);
            if (isAll && pieces.Count == end - first + 1)
            {
                var (date, why) = Together(some);
                return date is not null ? new(behind) { Numbers = pieces } : only ?? Refused(why);
            }
        }
        if (only is null && UpToTheTab() is { } before) return before;
        // All of it would end up in this one box, or go through the others in some way.
        if (numbers is [{ Length: <= 4 }] && half is null && Takes(first) is { } takes) return Refused(TakesDetail(parts[first], takes, all));
        return only ?? Refused(NotADateDetail(what, all));

        TypedDate Refused(string why) => new(behind) { Refusal = why };

        static int Number(string digits) => int.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);

        // With Tabs between them each number is for one box. Where they are too many, one of the Tabs goes on to another field.
        TypedDate? UpToTheTab() =>
            numbers.Count > 1 && text[..^behind.Length].LastIndexOf('\t') is >= 0 and var tab && Typed(text[..tab], at, boxes, parts, what, likely) is { } typed ? typed with { Behind = typed.Behind + text[tab..] } : null;

        // Which number goes into which box, from box `from` on. Null when the last one does not fill its box.
        List<(int Box, string Digits)>? Cut(int from)
        {
            var open = places.Where(p => p >= from).ToList();
            if (numbers.Count > 1) return numbers.Count <= open.Count && numbers.Zip(open).All(n => n.First.Length <= Width(parts[n.Second])) ? [.. open.Zip(numbers)] : null;
            List<(int, string)> cut = [];
            string left = numbers[0];
            foreach (int box in open)
            {
                if (left.Length == 0) break;
                string digits = left[..Math.Min(Width(parts[box]), left.Length)];
                // Only a part that comes alone can be shorter.
                if (cut.Count > 0 && digits.Length < Width(parts[box])) return null;
                cut.Add((box, digits));
                left = left[digits.Length..];
            }
            return left.Length == 0 ? cut : null;
        }

        (int Min, int Max)? Takes(int box) => Range(parts[box], box < boxes.Count ? boxes[box] : null, halfBox >= 0);

        // The date that the numbers make in their boxes, or why they make none: one is no number for its box, or there is no
        // such day. `hours`: when the hour is written in another way than its box has it.
        (WrittenDate? Date, string Why) Together(List<(int Box, string Digits)> cut, (int Min, int Max)? hours = null)
        {
            foreach (var (box, digits) in cut)
            {
                if (Takes(box) is not { } own) continue;
                var (min, max) = parts[box] == DatePart.Hour ? hours ?? own : own;
                if (Number(digits) < min || Number(digits) > max) return (null, TakesDetail(parts[box], own, all));
            }
            var date = WrittenDate.Of(part => cut.Exists(n => parts[n.Box] == part) ? Number(cut.Find(n => parts[n.Box] == part).Digits) : null, half);
            return (date is { Day: null or { Year: >= 1900 and <= 2099 } } ? date : null, NotADateDetail(what, all));
        }
    }

    /// <summary>
    /// Whether <paramref name="next"/> is for the box behind the one for <paramref name="part"/>, into which
    /// <paramref name="typed"/> has just gone: that one is full, or takes no number that begins like that. The same text once
    /// more is for the same box.
    /// </summary>
    /// <param name="behind">What the next box is for.</param>
    internal static bool IsDone(string typed, DatePart part, (int Min, int Max)? takes, string next, DatePart? behind = null)
    {
        next = next.TrimStart(' ');
        if (next == typed) return false;
        string digits = string.Concat(next.TakeWhile(char.IsAsciiDigit));
        if (digits.Length == 0) return behind == DatePart.Half && next.Length > 0 && char.IsLetter(next[0]) && !next.Any(char.IsNumber);
        if (takes is not var (min, max) || !int.TryParse(typed + digits, NumberStyles.None, CultureInfo.InvariantCulture, out int together)) return true;
        return typed.Length + digits.Length > Width(part) || together < min || together > max;
    }

    /// <summary>What comes behind the date is only a line break.</summary>
    internal static bool IsBreak(string behind) => behind.IndexOfAny(Ends) >= 0 && !behind.Contains('\t') && string.IsNullOrWhiteSpace(behind);

    /// <summary>What comes behind a text that is a date as a whole, from a Tab or a line break on.</summary>
    internal static string Behind(string text)
    {
        string rest = text[text.TrimEnd().Length..];
        return rest.IndexOfAny(Ends) is >= 0 and var at ? rest[at..] : string.Empty;
    }

    // ---------------- what is said to the model ----------------

    /// <param name="behind">What came behind the date.</param>
    /// <param name="typed">Whether that was typed as well.</param>
    internal static string BehindDetail(string written, string behind, bool typed)
    {
        string what = IsBreak(behind) ? "the line break behind it" : behind == "\t" ? "the Tab behind it" : "what comes behind it";
        return written + (typed ? $", and {what} was typed" : $", but it does not have the keyboard, so {what} was not typed");
    }

    internal static string Name(DatePart part) => part == DatePart.Half ? "half of the day" : part.ToString().ToLowerInvariant();

    internal static string Said(int number, DatePart part) => part == DatePart.Half ? number == 0 ? "AM" : "PM" : Digits(number, part);

    internal static string TakesDetail(DatePart part, (int Min, int Max) takes, string text) =>
        $"The {Name(part)} takes {(takes.Min == takes.Max ? $"only {takes.Min}" : $"{takes.Min} to {takes.Max}")}, so \"{Short(text)}\" was not typed.";

    internal static string FilledDetail(DatePart part, string text) =>
        $"The {Name(part)} is filled in and still has the keyboard, so \"{Short(text)}\" was not typed. Press the field it is for first.";

    /// <summary>"typed 05 into the month and 01 into the day"</summary>
    internal static string TypedDetail(IReadOnlyList<int> numbers, IEnumerable<DatePart> parts)
    {
        var all = numbers.Zip(parts, (number, part) => $"{Said(number, part)} into the {Name(part)}").ToList();
        return "typed " + (all.Count < 2 ? string.Concat(all) : $"{string.Join(", ", all[..^1])} and {all[^1]}");
    }

    private static string Short(string text) => text.Length > 60 ? text[..60] : text;

    /// <summary>
    /// Numbers for one box or several: "05", "0501", "05/07/27", "02:30 PM", also with Tabs between them. What is behind
    /// follows from a Tab or a line break on. A text that begins with anything else is none.
    /// </summary>
    [GeneratedRegex(@"^\p{Zs}*(?<all>(?<number>[0-9]+)(?:(?:\p{Zs}?[-/.:]\p{Zs}?|[\p{Zs}\t])(?<number>[0-9]+))*(?:\p{Zs}?[-/.:,]|[\p{Zs}\t]?(?<half>[ap])\.?\s?m\.?)?)\p{Zs}*(?<behind>[\t\n\v\f\r\u0085\u2028\u2029][\s\S]*)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OnlyNumbers();
}

public sealed partial record WrittenDate
{
    /// <summary>The numbers of the boxes together. Null when there is no such day.</summary>
    /// <param name="half">0 or 1, and null when the hour counts to 24.</param>
    internal static WrittenDate? Of(Func<DatePart, int?> number, int? half)
    {
        CalendarDay? day = null;
        if (number(DatePart.Year) is { } year && number(DatePart.Month) is { } month)
        {
            day = number(DatePart.Day) is { } of ? Existing(year, month, of) : ExistingMonth(year, month);
            if (day is null) return null;
        }
        ClockTime? time = number(DatePart.Hour) is { } hour ? new(half is { } h ? hour % 12 + 12 * h : hour, number(DatePart.Minute) ?? 0, number(DatePart.Second) ?? 0) : null;
        return new(day, time);
    }
}
