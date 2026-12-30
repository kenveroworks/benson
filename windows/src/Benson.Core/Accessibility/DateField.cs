using System.Globalization;
using System.Text.RegularExpressions;
using Benson.Core.Brain;

namespace Benson.Core.Accessibility;

/// <summary>A day, a time, or both, as somebody writes it.</summary>
public sealed partial record WrittenDate(WrittenDate.CalendarDay? Day = null, WrittenDate.ClockTime? Time = null)
{
    /// <param name="Day">Without it this is a month, as "July 2027".</param>
    public readonly record struct CalendarDay(int Year, int Month, int? Day = null);
    public readonly record struct ClockTime(int Hour, int Minute, int Second = 0);

    private const int Longest = 60;

    /// <summary>
    /// Null when <paramref name="text"/> is neither, or leaves something open, such as the year. <paramref name="order"/>: how
    /// a day is written where the field is, which tells what "05/07/2027" means.
    /// </summary>
    /// <param name="inField">It is meant for a date field, so it can be a short one, see <see cref="ShortDayIn"/>.</param>
    public static WrittenDate? Read(string? text, IReadOnlyList<DatePart> order, bool inField = false, int? thisYear = null)
    {
        string rest = (text ?? string.Empty).Trim();
        if (rest.Length is 0 or > Longest || !TimeIn(rest, out var time, out var found)) return null;
        if (found is not null) rest = rest.Remove(found.Index, found.Length);
        rest = rest.Trim(' ', '\t', '\u00A0', '\u202F', ',', ';');
        // "2027-07-05T14:30": what is left ends with the "T".
        if (time is not null && rest is [.., >= '0' and <= '9', 'T']) rest = rest[..^1];
        var day = rest.Length == 0 ? null : DayIn(rest, order) ?? (inField ? ShortDayIn(rest, thisYear ?? DateTime.Now.Year) : null);
        return (rest.Length > 0 && day is null) || (day is null && time is null) ? null : new WrittenDate(day, time);
    }

    /// <summary>The time in a text and where it stands. False when the text names one that does not exist.</summary>
    private static bool TimeIn(string text, out ClockTime? time, out Match? found)
    {
        (time, found) = (null, null);
        if (WithHalf().Match(text) is { Success: true } half)
        {
            int hour = Number(half.Groups[1]);
            if (hour is < 1 or > 12) return false;
            bool isLate = half.Groups[4].Value is "p" or "P";
            (time, found) = (new ClockTime(hour % 12 + (isLate ? 12 : 0), Number(half.Groups[2]), Number(half.Groups[3])), half);
        }
        // A web page's own way of writing may end with parts of a second and the zone.
        else if (OfTheDay().Match(text) is { Success: true } whole)
            (time, found) = (new ClockTime(Number(whole.Groups[1]), Number(whole.Groups[2]), Number(whole.Groups[3])), whole);
        return time is not { } t || (t.Hour <= 23 && t.Minute <= 59 && t.Second <= 59);
    }

    private static int Number(Group digits) => digits.Success ? int.Parse(digits.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture) : 0;

    private static CalendarDay? DayIn(string text, IReadOnlyList<DatePart> order)
    {
        if (InNumbers().Match(text) is { Success: true } found)
        {
            var (a, b, c) = (Number(found.Groups[1]), Number(found.Groups[2]), Number(found.Groups[3]));
            if (found.Groups[1].Length == 4 && found.Groups[3].Length <= 2) return Existing(a, b, c);
            if (found.Groups[3].Length != 4 || found.Groups[1].Length > 2) return null;
            bool dayFirst = order.ToList().IndexOf(DatePart.Day) < order.ToList().IndexOf(DatePart.Month);
            return dayFirst ? Existing(c, b, a) ?? Existing(c, a, b) : Existing(c, a, b) ?? Existing(c, b, a);
        }
        if (YearAndMonth().Match(text) is { Success: true } byYear) return ExistingMonth(Number(byYear.Groups[1]), Number(byYear.Groups[2]));
        if (MonthAndYear().Match(text) is { Success: true } byMonth) return ExistingMonth(Number(byMonth.Groups[2]), Number(byMonth.Groups[1]));
        if (NamedMonth().Match(text) is { Success: true } named) return MonthIn(named.Groups[1].Value) is { } only ? ExistingMonth(Number(named.Groups[2]), only) : null;
        // With the month as a word. Nothing is filled in that is not there.
        var numbers = Digits().Matches(text).Select(m => m.Value).ToList();
        if (numbers.Where(n => n.Length == 4).ToList() is not [var year] || numbers.Where(n => n.Length <= 2).ToList() is not [var day] || numbers.Count != 2) return null;
        return MonthIn(text) is { } month ? Existing(int.Parse(year, CultureInfo.InvariantCulture), month, int.Parse(day, CultureInfo.InvariantCulture)) : null;
    }

    /// <summary>
    /// "25122027" or "12/25/27". Such a day is written in different orders, so it counts only when it can be no other one:
    /// "07052027" and "05/07/27" are not clear, and "25/12/27" is also 27 December 2025.
    /// </summary>
    private static CalendarDay? ShortDayIn(string text, int thisYear)
    {
        static CalendarDay? only(params IEnumerable<CalendarDay?> ways) => ways.OfType<CalendarDay>().Distinct().Take(2).ToList() is [var one] ? one : null;
        if (EightDigits().Match(text) is { Success: true } all)
        {
            var (a, b, c, d) = (Number(all.Groups[1]), Number(all.Groups[2]), Number(all.Groups[3]), Number(all.Groups[4]));
            // Nobody means the year 1213.
            return only(new[] { Existing(c * 100 + d, b, a), Existing(c * 100 + d, a, b), Existing(a * 100 + b, c, d) }.Where(way => way is { Year: >= 1900 and <= 2099 }));
        }
        if (InNumbers().Match(text) is not { Success: true } found || found.Groups[1].Length > 2 || found.Groups[3].Length != 2) return null;
        var (first, second, third) = (Number(found.Groups[1]), Number(found.Groups[2]), Number(found.Groups[3]));
        if (found.Groups[1].Length == 2 && Existing(2000 + first, second, third) is not null) return null;
        var day = only(Existing(2000 + third, second, first), Existing(2000 + third, first, second));
        // A passport or a card runs for up to ten years. A later year could as well be one of the last century.
        return day?.Year <= thisYear + 10 ? day : null;
    }

    /// <summary>The one month that a text names, in English or the languages of the system.</summary>
    internal static int? MonthIn(string text)
    {
        var words = Words().Matches(text).Select(m => m.Value.TrimEnd('.')).ToList();
        var named = new[] { CultureInfo.InvariantCulture, CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture }.SelectMany(culture =>
        {
            var says = culture.DateTimeFormat;
            return new[] { says.MonthNames, says.MonthGenitiveNames, says.AbbreviatedMonthNames, says.AbbreviatedMonthGenitiveNames }
                .SelectMany(names => names.Select((name, at) => (Name: name.TrimEnd('.'), Month: at + 1)))
                .Where(m => m.Name.Any(char.IsLetter) && words.Exists(w => culture.CompareInfo.Compare(w, m.Name, CompareOptions.IgnoreCase) == 0));
        });
        return named.Select(m => m.Month).Distinct().Take(2).ToList() is [var one] ? one : null;
    }

    internal static CalendarDay? Existing(int year, int month, int day) =>
        year is >= 1 and <= 9999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) ? new CalendarDay(year, month, day) : null;

    private static CalendarDay? ExistingMonth(int year, int month) => year >= 1 && month is >= 1 and <= 12 ? new CalendarDay(year, month) : null;

    /// <summary>"2027-07-05 14:30", which is also how it can be written into the field again.</summary>
    public string Text => string.Join(' ', new[]
    {
        Day is { } d ? string.Create(CultureInfo.InvariantCulture, $"{d.Year:0000}-{d.Month:00}") + (d.Day is { } of ? string.Create(CultureInfo.InvariantCulture, $"-{of:00}") : string.Empty) : null,
        Time is { } t ? string.Create(CultureInfo.InvariantCulture, $"{t.Hour:00}:{t.Minute:00}") + (t.Second > 0 ? string.Create(CultureInfo.InvariantCulture, $":{t.Second:00}") : string.Empty) : null
    }.OfType<string>());

    [GeneratedRegex(@"\b([0-9]{1,2})(?:[:.]([0-9]{2}))?(?::([0-9]{2}))?\s*([ap])\.?\s?m\b\.?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WithHalf();

    [GeneratedRegex(@"([0-9]{1,2}):([0-9]{2})(?::([0-9]{2})(?:\.[0-9]+)?)?Z?(?![0-9:])")]
    private static partial Regex OfTheDay();

    [GeneratedRegex(@"^([0-9]{1,4})\s?[-/.\s]\s?([0-9]{1,2})\s?[-/.\s]\s?([0-9]{1,4})\.?$")]
    private static partial Regex InNumbers();

    [GeneratedRegex("^([0-9]{2})([0-9]{2})([0-9]{2})([0-9]{2})$")]
    private static partial Regex EightDigits();

    [GeneratedRegex("^([0-9]{4})[-/.]([0-9]{1,2})$")]
    private static partial Regex YearAndMonth();

    [GeneratedRegex("^([0-9]{1,2})[-/.]([0-9]{4})$")]
    private static partial Regex MonthAndYear();

    [GeneratedRegex(@"^(\p{L}[\p{L}\p{M}]*\.?)\s+([0-9]{4})$")]
    private static partial Regex NamedMonth();

    [GeneratedRegex("[0-9]+")]
    private static partial Regex Digits();

    [GeneratedRegex(@"\p{L}[\p{L}\p{M}]*\.?")]
    private static partial Regex Words();
}

/// <summary>One of the small boxes that a field for a date or a time is made of.</summary>
public enum DatePart
{
    Year, Month, Day, Hour, Minute, Second,
    /// <summary>Morning or afternoon.</summary>
    Half
}

/// <summary>What one of the boxes of a date field says of itself. <paramref name="Text"/> is empty when nothing is in it.</summary>
public sealed record DateBox(string Text)
{
    /// <summary>What is in it as a number, the smallest and the largest that it takes. Null when the app does not say.</summary>
    public double? Number { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    /// <summary>Whether it is for a word like "PM" and no number. Null when the app does not say.</summary>
    public bool? IsHalf { get; init; }
    public bool HasKeyboard { get; init; }
    public bool IsEnabled { get; init; } = true;

    public bool TellsRange => Min is not null && Max > Min;

    /// <summary>Nothing is in it. Chrome's then says the number 0 with the text "0". A zero of its own would be written "00" there.</summary>
    public bool IsEmpty => Number is { } n ? n < (Min ?? 0) || (n == 0 && Text is "" or "0") : Text.Length == 0;

    public int? Holds => IsEmpty ? null : Number is { } n ? (int)Math.Round(n) : Digits(Text);

    /// <summary>In whatever digits the language has.</summary>
    internal static int? Digits(string text)
    {
        int number = 0, count = 0;
        foreach (char c in text)
        {
            if (!char.IsDigit(c)) continue;
            if (++count > 6) return null;
            number = number * 10 + (int)char.GetNumericValue(c);
        }
        return count > 0 ? number : null;
    }
}

/// <summary>A field for a date or a time as it is at this moment.</summary>
/// <param name="Whole">All that the field says it holds: empty when it holds nothing or is not complete, null when it does not tell.</param>
public sealed record DateReading(string? Whole, IReadOnlyList<DateBox> Boxes)
{
    /// <summary>Why nothing may be put into it, in words for the model.</summary>
    public string? Problem { get; init; }
    public bool HasKeyboard { get; init; }

    /// <summary>Every box says which numbers it takes, and so what is in the field.</summary>
    public bool BoxesTell => Boxes.Count > 0 && Boxes.All(b => b is { Min: { } min, Max: { } max } && max >= min && max > 0);

    public static DateReading Refused(string why) => new(null, []) { Problem = why };
}

/// <summary>
/// A field for a date or a time. A browser makes it of one small box for each part, and none of them tells which part it is
/// other than in the language of the browser.
/// </summary>
public static partial class DateField
{
    public const string Role = "DateTimeArea";

    /// <summary>
    /// How long a box may take to get the keyboard, to show what was typed, and the field to tell what it holds. Chromium
    /// tells of changes only every 150 ms.
    /// </summary>
    internal const int KeyboardMs = 500, TakesMs = 500, TellsMs = 700;

    public static bool IsOne(string? role) => TargetResolver.NormalizedRole(role) == "datetimearea";

    // ---------------- the order of a language ----------------

    private static readonly DatePart[] American = [DatePart.Month, DatePart.Day, DatePart.Year], European = [DatePart.Day, DatePart.Month, DatePart.Year], YearFirst = [DatePart.Year, DatePart.Month, DatePart.Day];
    private static readonly DatePart[] Clock = [DatePart.Hour, DatePart.Minute, DatePart.Second];

    /// <summary>How a day is written in a language: which part comes first, second and third.</summary>
    public static IReadOnlyList<DatePart> Order(CultureInfo? language = null)
    {
        var order = new List<DatePart>();
        foreach (char letter in (language ?? CultureInfo.CurrentCulture).DateTimeFormat.ShortDatePattern)
        {
            DatePart? part = letter switch { 'y' => DatePart.Year, 'M' => DatePart.Month, 'd' => DatePart.Day, _ => null };
            if (part is { } one && !order.Contains(one)) order.Add(one);
        }
        return order.Count == 3 ? order : American;
    }

    /// <summary>The orders to try, the likely one first. The browser can be in another language than the system.</summary>
    public static IReadOnlyList<IReadOnlyList<DatePart>> Orders(IReadOnlyList<DatePart> likely) =>
        [likely, .. new[] { American, European, YearFirst }.Where(o => !o.SequenceEqual(likely))];

    // ---------------- what each box is for ----------------

    /// <summary>For asking what boxes are for that may be for anything.</summary>
    private static readonly WrittenDate AnyTime = new(new(2000, 1, 1), new(1, 1, 1));

    /// <summary>
    /// What each box is for. <paramref name="isHalf"/>: for every box, whether it holds a word like "PM" and no number. Null
    /// when no date or time is made of such boxes, or when <paramref name="wanted"/> has nothing for them.
    /// </summary>
    /// <param name="isTimeFirst">The time stands before the day, as in Vietnamese.</param>
    public static IReadOnlyList<DatePart>? Parts(IReadOnlyList<bool> isHalf, WrittenDate wanted, IReadOnlyList<DatePart> order, bool isTimeFirst = false)
    {
        int numbers = isHalf.Count(h => !h);
        if (isHalf.Count - numbers > 1) return null;
        bool hasHalf = numbers < isHalf.Count;
        IEnumerable<DatePart>? kinds = numbers switch
        {
            2 when wanted.Time is not null => Clock.Take(2),
            3 when !hasHalf && wanted.Day?.Day is not null => order,
            3 when (hasHalf && wanted.Time is not null) || wanted.Time?.Second > 0 => Clock,
            5 or 6 when wanted.Day is null || wanted.Day?.Day is not null => isTimeFirst ? Clock.Take(numbers - 3).Concat(order) : order.Concat(Clock.Take(numbers - 3)),
            _ => null
        };
        if (kinds is null) return null;
        // In some languages the half of the day stands before the hour.
        var rest = new Queue<DatePart>(kinds);
        return [.. isHalf.Select(h => h ? DatePart.Half : rest.Dequeue())];
    }

    /// <summary>
    /// What the boxes can be for, the likely answer first. A box that tells which numbers it takes says by that what it is
    /// not for: none for a month takes 30.
    /// </summary>
    internal static IReadOnlyList<IReadOnlyList<DatePart>> Layouts(IReadOnlyList<DateBox> boxes, WrittenDate wanted, IReadOnlyList<DatePart> likely)
    {
        bool isTold = boxes.Any(b => b.TellsRange);
        foreach (var halves in Halves(boxes))
        {
            var all = Orders(likely).Select(order => Parts(halves, wanted, order)).OfType<IReadOnlyList<DatePart>>().ToList();
            // Three numbers can be a time with its seconds as well.
            if (wanted.Time is not null && boxes.Count == 3 && !halves.Contains(true)) all.Add(Clock);
            // A month has two numbers as a time has, and only what they take tells them apart.
            if (boxes.Count == 2 && isTold && wanted.Day is not null) all.AddRange([[DatePart.Month, DatePart.Year], [DatePart.Year, DatePart.Month]]);
            if (boxes.Count >= 5) all.AddRange(Orders(likely).Select(order => Parts(halves, wanted, order, isTimeFirst: true)).OfType<IReadOnlyList<DatePart>>());
            var some = all.Where((parts, at) => all.FindIndex(o => o.SequenceEqual(parts)) == at && (!isTold || Fits(boxes, parts, null))).ToList();
            if (some.Count == 0) continue;
            return isTold && some.Where(parts => Fits(boxes, parts, wanted)).ToList() is { Count: > 0 } exact ? exact : some;
        }
        return [];
    }

    /// <summary>For every box, whether it is the one for the half of the day.</summary>
    private static IEnumerable<IReadOnlyList<bool>> Halves(IReadOnlyList<DateBox> boxes)
    {
        var sure = boxes.Select(b => b.IsHalf ?? (!b.TellsRange && b.Text.Length > 0 && DateBox.Digits(b.Text) is null)).ToList();
        if (sure.Contains(true)) return [sure];
        // It takes one of two. So does the day where only two days can be chosen.
        var maybe = Enumerable.Range(0, boxes.Count).Where(i => boxes[i] is { IsHalf: null, TellsRange: true } b && b.Max - b.Min <= 1 && (b.IsEmpty || DateBox.Digits(b.Text) is null)).ToList();
        return [.. maybe.Select(i => (IReadOnlyList<bool>)[.. boxes.Select((_, at) => at == i)]), sure];
    }

    private static bool Fits(IReadOnlyList<DateBox> boxes, IReadOnlyList<DatePart> parts, WrittenDate? wanted)
    {
        bool hasHalf = parts.Contains(DatePart.Half);
        return boxes.Zip(parts).All(p =>
        {
            var (box, part) = p;
            // One that takes a single number, such as the only year there is, tells it in the same way.
            if (box.Min is not { } min || box.Max is not { } max || max < min || (min == 0 && max == 0)) return true;
            var (least, most) = part switch
            {
                DatePart.Year => (1, int.MaxValue),
                DatePart.Month => (1, 12),
                DatePart.Day => (1, 31),
                DatePart.Hour => (0, 24),
                DatePart.Minute or DatePart.Second => (0, 59),
                _ => (0, 2)
            };
            if (min < least || max > most || (part == DatePart.Year && max <= 1000)) return false;
            return part == DatePart.Half || wanted is null || Number(part, wanted, hasHalf) is not { } number || (number >= min && number <= max);
        });
    }

    /// <summary>Whether a day, a month or a time can be made of these boxes, by the numbers that they take. A week is none.</summary>
    /// <param name="isMarked">The browser says in another way that they are the boxes of a date.</param>
    internal static bool IsMadeOf(IReadOnlyList<DateBox> boxes, bool isMarked = false)
    {
        if (boxes.Count is < 2 or > 7 || (!isMarked && boxes.Any(b => b is { Min: null } or { Max: null } or { Min: 0, Max: 0 }))) return false;
        // Two small numbers can be guests and rooms. The page can allow so little time that only the minutes of one hour are left.
        if (!isMarked && !boxes.Any(b => b.Max > 1000 || b is { Min: 0, Max: 59 } || b.Min == b.Max)) return false;
        return Layouts(boxes, AnyTime, American).Count > 0;
    }

    // ---------------- what is typed ----------------

    /// <summary>
    /// What is typed into the box for <paramref name="part"/>. Null when <paramref name="wanted"/> says nothing about it. The
    /// half of the day is not typed: 0 for the morning, 1 for the afternoon.
    /// </summary>
    public static int? Number(DatePart part, WrittenDate wanted, bool hasHalf) => part switch
    {
        DatePart.Year => wanted.Day?.Year,
        DatePart.Month => wanted.Day?.Month,
        DatePart.Day => wanted.Day?.Day,
        DatePart.Hour => wanted.Time is { } t ? hasHalf ? (t.Hour % 12 == 0 ? 12 : t.Hour % 12) : t.Hour : null,
        DatePart.Minute => wanted.Time?.Minute,
        DatePart.Second => wanted.Time?.Second,
        _ => wanted.Time is { } t ? t.Hour < 12 ? 0 : 1 : null
    };

    public static string Digits(int number, DatePart part) => number.ToString(part == DatePart.Year ? "0000" : "00", CultureInfo.InvariantCulture);

    // ---------------- what is in it ----------------

    /// <summary>
    /// What the numbers in the boxes come to. Null when one of them is empty: a field that is not complete holds nothing.
    /// The half of the day is 0 or 1.
    /// </summary>
    public static WrittenDate? Held(IReadOnlyList<int?> numbers, IReadOnlyList<DatePart> parts)
    {
        if (numbers.Count != parts.Count || numbers.Contains(null)) return null;
        int? In(DatePart part) => parts.ToList().IndexOf(part) is >= 0 and var at ? numbers[at] : null;
        WrittenDate.CalendarDay? day = null;
        WrittenDate.ClockTime? time = null;
        if (In(DatePart.Day) is { } d)
        {
            if (WrittenDate.Existing(In(DatePart.Year) ?? 0, In(DatePart.Month) ?? 0, d) is not { } existing) return null;
            day = existing;
        }
        else if (In(DatePart.Year) is { } year && In(DatePart.Month) is { } month)
        {
            if (WrittenDate.Existing(year, month, 1) is not { } first) return null;
            day = first with { Day = null };
        }
        if (In(DatePart.Hour) is { } hour)
        {
            // Some count to 24 and others from 0 to 11.
            var (minute, second) = (In(DatePart.Minute) ?? 0, In(DatePart.Second) ?? 0);
            if (hour > 24 || minute > 59 || second > 59) return null;
            time = new(In(DatePart.Half) is { } half ? hour % 12 + 12 * half : hour % 24, minute, second);
        }
        return day is null && time is null ? null : new WrittenDate(day, time);
    }

    /// <summary>What the boxes hold when each is for the part that <paramref name="parts"/> says.</summary>
    /// <param name="half">Tells the half of the day for a box that has only a word for it.</param>
    internal static WrittenDate? Held(IReadOnlyList<DateBox> boxes, IReadOnlyList<DatePart> parts, Func<DateBox, int?>? half = null) =>
        Held([.. boxes.Zip(parts, (box, part) => part != DatePart.Half ? box.Holds : box.TellsRange ? box.Holds is { } n && n >= box.Min ? n - (int)box.Min!.Value : null : half?.Invoke(box))], parts);

    /// <summary>
    /// What the list says of a field: "2027-07-05 14:30" where that is certain, else its parts as they are shown, and nothing
    /// at all for one that is not complete.
    /// </summary>
    public static string? Shown(DateReading field, IReadOnlyList<DatePart>? likely = null)
    {
        likely ??= Order();
        // Chromium can tell an old date for the field as a whole after its boxes have changed.
        if (PartsOf(field, likely) is { } known) return Held(field.Boxes, known)?.Text;
        if (field.Whole is { Length: > 0 } whole) return WrittenDate.Read(whole, likely)?.Text ?? whole;
        if (field.Boxes.Count == 0 || field.Boxes.Any(b => b.IsEmpty)) return null;
        var says = Layouts(field.Boxes, AnyTime, likely).Select(parts => Held(field.Boxes, parts)?.Text).OfType<string>().Distinct().ToList();
        bool isDay = field.Boxes.Any(b => b.TellsRange || DateBox.Digits(b.Text) > 99);
        if (isDay && says is [var one]) return one;
        // The order is not certain, or the half of the day is only a word.
        bool isHalf(DateBox b) => DateBox.Digits(b.Text) is null;
        var numbers = field.Boxes.Where(b => !isHalf(b)).Select(b => b.Text).ToList();
        int ofDay = numbers.Count >= 5 || (numbers.Count == 3 && numbers.Exists(n => DateBox.Digits(n) > 99)) ? 3 : 0;
        if (numbers.Count >= 5 && DateBox.Digits(numbers[^1]) > 99) return $"{string.Join(':', numbers.Take(numbers.Count - 3))} {string.Join('/', numbers.Skip(numbers.Count - 3))}";
        return string.Join(' ', new[] { string.Join('/', numbers.Take(ofDay)), string.Join(':', numbers.Skip(ofDay)), field.Boxes.FirstOrDefault(isHalf)?.Text }.Where(t => !string.IsNullOrEmpty(t)));
    }

    // ---------------- what is said to the model ----------------

    /// <summary>What is in the field, also when that is not a whole date.</summary>
    public static string InWords(DateReading field) =>
        Shown(field) ?? string.Join(' ', field.Boxes.Where(b => !b.IsEmpty).Select(b => b.Text.Length > 0 ? b.Text : b.Holds?.ToString(CultureInfo.InvariantCulture)));

    public static string NotADateDetail(string what, string text) =>
        $"{what} takes a full date or time, such as 2027-03-04 or 14:30, so \"{Short(text)}\" was not typed.";

    public static (bool Ok, string Detail) Detail(string what, WrittenDate wanted, WrittenDate? holds)
    {
        if (holds is null) return (false, $"{what} is not complete after {wanted.Text}. It may want a date and a time, such as 2027-03-04 14:30.");
        // It may hold more or less than was written: a day has no time, and a time without seconds has none.
        bool isDay = holds.Day is not { } day || wanted.Day is not { } ofDay || (day.Year == ofDay.Year && day.Month == ofDay.Month && (day.Day is null || day.Day == ofDay.Day));
        bool isTime = holds.Time is not { } time || wanted.Time is not { } ofTime || (time.Hour == ofTime.Hour && time.Minute == ofTime.Minute && (time.Second == 0 || time.Second == ofTime.Second));
        return isDay && isTime ? (true, $"{what} now holds {holds.Text}") : (false, $"{what} did not take {wanted.Text}: it now holds {holds.Text}.");
    }

    public static string InFrontOnly(string what) => $"{what} can only be filled in when its app is in front.";

    public static string NativeDetail(string what, WrittenDate wanted, bool ok) =>
        ok ? $"{what} now holds {wanted.Text}" : $"{what} did not take {wanted.Text}. Click its parts and type them one by one.";
}
