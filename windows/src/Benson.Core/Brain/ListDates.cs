using System.Globalization;
using System.Text.RegularExpressions;

namespace Benson.Core.Brain;

/// <summary>
/// Finds the option of a list that is the same date or time as the one asked for, when it is written another way:
/// "January 12" for "12 January 2027", "15:00" for "3:00 PM". Only asked when no option fits by its name, and only an
/// option that can mean nothing else is chosen. Every word of both has to belong to the date or time.
/// The Mac has the same rule, and both run <c>Tests/Shared/list-dates.json</c>.
/// </summary>
public static partial class ListDates
{
    /// <param name="IsCertain">False when another entry further down the list could be meant as well, so the whole list has to be known first.</param>
    public readonly record struct Choice(int Index, bool IsCertain);

    private enum Same { No, Perhaps, Yes }

    /// <summary>How the numbers of a date like 03/04 are meant.</summary>
    [Flags]
    private enum Order { DayFirst = 1, MonthFirst = 2, Unknown = 3 }

    private sealed class Moment
    {
        public int? Year, Month, Day, Hour, Minute;
        public DayOfWeek? Weekday;
        /// <summary>Two numbers of which either can be the month. Month and Day are empty then.</summary>
        public (int First, int Second)? Numbers;
        /// <summary>An hour from 1 to 12 with nothing that says which half of the day.</summary>
        public bool IsEitherHalf;
        /// <summary>The hour alone says that this one counts to 24.</summary>
        public bool CountsTo24;
        /// <summary>"09:00". Somebody who writes that and no half of the day counts to 24.</summary>
        public bool BeginsWithZero;

        public bool HasDate => Numbers is not null || Month is not null || Day is not null;
        public bool IsEmpty => !HasDate && Hour is null && Weekday is null;

        public Moment In(Order order) => Numbers is not var (first, second) ? this : new Moment
        {
            Year = Year, Hour = Hour, Minute = Minute, Weekday = Weekday, IsEitherHalf = IsEitherHalf, CountsTo24 = CountsTo24, BeginsWithZero = BeginsWithZero,
            Day = order == Order.DayFirst ? first : second, Month = order == Order.DayFirst ? second : first,
        };
    }

    /// <summary>The only option that is the date or time asked for. Null when none is, or when it cannot be told.</summary>
    /// <param name="languages">Whose names of months and days are known. English and the ones of this computer, unless given.</param>
    public static Choice? Choose(string wanted, IReadOnlyList<string> options, IReadOnlyList<CultureInfo>? languages = null)
    {
        if (!wanted.Any(char.IsDigit) && wanted.Length < 3) return null;
        var names = NamesOf(languages ?? [CultureInfo.InvariantCulture, CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture]);
        if (Read(wanted, names) is not { } asked) return null;
        // The model writes 03/04 the way it knows it, and the list does not say which way that is.
        if (asked.Numbers is var (first, second))
        {
            var way = OrdersOf(asked);
            if (way == Order.Unknown && first != second) return null;
            asked = asked.In(way == Order.MonthFirst ? way : Order.DayFirst);
        }
        if (asked.BeginsWithZero) asked.IsEitherHalf = false;

        var offered = options.Select(o => Read(o, names)).ToList();
        var order = offered.Aggregate(Order.Unknown, (known, o) => o?.Numbers is null ? known : known & OrdersOf(o));
        bool to24 = offered.Exists(o => o?.CountsTo24 == true);

        Choice? only = null;
        for (int i = 0; i < offered.Count; i++)
        {
            if (offered[i] is not { } option) continue;
            var same = Compare(asked, option, order, to24);
            if (same == Same.No) continue;
            // One that may be it is no answer, and no other one is either as long as that is not settled.
            if (same == Same.Perhaps || (only is not null && options[only.Value.Index] != options[i])) return null;
            bool isOpen = (asked.Year is null && option.Year is not null) || asked.IsEitherHalf;
            only ??= new Choice(i, !isOpen);
        }
        return only;
    }

    private static Same Compare(Moment asked, Moment option, Order order, bool to24)
    {
        var readings = option.Numbers is null ? [option]
            : new[] { Order.DayFirst, Order.MonthFirst }.Where(o => order.HasFlag(o)).Select(option.In).ToList();
        // In a list where some are 15/01 and some 01/15 nothing can be told.
        if (readings.Count == 0) return Same.No;
        int fits = readings.Count(r => IsSameDay(asked, r));
        if (fits == 0) return Same.No;
        var time = CompareTime(asked, option, to24);
        return time == Same.No ? Same.No : fits < readings.Count ? Same.Perhaps : time;
    }

    private static bool IsSameDay(Moment asked, Moment option)
    {
        if (asked.Month != option.Month || asked.Day != option.Day) return false;
        // A year that the list leaves out may be left out, one that differs may not.
        if (asked.Year is { } a && option.Year is { } b && a != b) return false;
        if (!asked.HasDate) return asked.Weekday == option.Weekday && asked.Year == option.Year;
        if (asked.Weekday is { } day && option.Weekday is { } other && day != other) return false;
        // "Monday, January 12" is not the twelfth of a year in which that is a Tuesday.
        if ((asked.Year ?? option.Year) is { } year && asked is { Month: { } month, Day: { } date } && (asked.Weekday ?? option.Weekday) is { } said)
            return date <= DateTime.DaysInMonth(year, month) && new DateTime(year, month, date).DayOfWeek == said;
        return true;
    }

    private static Same CompareTime(Moment asked, Moment option, bool to24)
    {
        if (asked.Hour is null || option.Hour is null) return asked.Hour is null && option.Hour is null ? Same.Yes : Same.No;
        if (asked.Minute != option.Minute) return Same.No;
        bool isOpen = option.IsEitherHalf && !to24;
        if (asked.IsEitherHalf || isOpen)
        {
            if (asked.Hour % 12 != option.Hour % 12) return Same.No;
            // Asked for "3:00": both 03:00 and 15:00 are that, and two are never chosen from. An option that only says
            // "3:00" is either as well, and may have its half of the day in another list beside it.
            return isOpen ? Same.Perhaps : Same.Yes;
        }
        return asked.Hour == option.Hour ? Same.Yes : Same.No;
    }

    private static Order OrdersOf(Moment moment)
    {
        var (first, second) = moment.Numbers!.Value;
        return (second <= 12 ? Order.DayFirst : 0) | (first <= 12 ? Order.MonthFirst : 0);
    }

    // MARK: - Reading

    [GeneratedRegex("""
        \G(?:
          (?<y>\d{4})(?<s>[-/.])(?<m>\d{1,2})\k<s>(?<d>\d{1,2})(?!\d)
        | (?<a>\d{1,2})(?<s>[-/.])(?<b>\d{1,2})\k<s>(?<y>\d{4}|\d{2})(?!\d)
        | (?<h>\d{1,2}):(?<min>\d{2})(?::(?<sec>\d{2}))?(?!\d)(?:\s*(?<half>[ap])\.?\s?m\b\.?)?
        | (?<h>\d{1,2})(?:\.(?<min>\d{2}))?\s*(?<half>[ap])\.?\s?m\b\.?
        | (?<h>\d{1,2})\s?h(?:\s?(?<min>\d{2}))?(?![\p{L}\d])
        | (?<m>\d{1,2})/(?<y>\d{4})(?!\d)
        | (?<a>\d{1,2})/(?<b>\d{1,2})(?![\d/])
        | (?<y>\d{4})(?!\d)
        | (?<d>\d{1,2})(?!\d)(?:\p{L}{1,2}(?!\p{L})|[.ºª])?
        | (?<word>\p{L}+)\.?
        | (?<sign>[\s,.()·|–—-]+)
        )
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Piece();

    /// <summary>Null when it is no date or time, or says anything besides.</summary>
    private static Moment? Read(string text, Names names)
    {
        text = text.Trim();
        if (text.Length is 0 or > 60) return null;
        var read = new Moment();
        int at = 0;
        while (at < text.Length)
        {
            var piece = Piece().Match(text, at);
            if (!piece.Success || piece.Length == 0) return null;
            at += piece.Length;
            if (piece.Groups["sign"].Success) continue;
            if (!(piece.Groups["word"] is { Success: true, Value: var word } ? names.TakeWord(word, read) : TakeNumbers(piece, read))) return null;
        }
        if (read.IsEmpty || (read.Day is not null && read.Month is null)) return null;
        // "2027" alone is a number like any other.
        if (read.Month is not null && read.Day is null && read.Year is null && read.Hour is not null) return null;
        return read is { Month: { } m, Day: { } d } && d > DateTime.DaysInMonth(read.Year ?? 2028, m) ? null : read;
    }

    private static bool TakeNumbers(Match piece, Moment read)
    {
        int? Of(string name) => piece.Groups[name] is { Success: true, Value: var v } ? int.Parse(v, CultureInfo.InvariantCulture) : null;
        if (Of("h") is { } hour)
        {
            if (read.Hour is not null || (Of("min") ?? 0) > 59 || (Of("sec") ?? 0) != 0) return false;
            if (piece.Groups["half"] is { Success: true, Value: var half })
            {
                if (hour is < 1 or > 12) return false;
                hour = (hour % 12) + (half is "p" or "P" ? 12 : 0);
            }
            else
            {
                if (hour > 23) return false;
                read.CountsTo24 = hour is 0 or > 12;
                read.IsEitherHalf = !read.CountsTo24;
                read.BeginsWithZero = piece.Groups["h"].Value[0] == '0';
            }
            (read.Hour, read.Minute) = (hour, Of("min") ?? 0);
            return true;
        }
        if (Of("y") is { } year)
        {
            if (piece.Groups["y"].Length == 2) year += 2000;
            if (read.Year is not null || year is < 1900 or > 2199) return false;
            read.Year = year;
        }
        if (Of("a") is { } a && Of("b") is { } b)
        {
            if (read.HasDate || a is < 1 or > 31 || b is < 1 or > 31 || (a > 12 && b > 12)) return false;
            read.Numbers = (a, b);
            return true;
        }
        if (Of("m") is { } month)
        {
            if (read.HasDate || month is < 1 or > 12) return false;
            read.Month = month;
        }
        if (Of("d") is { } day)
        {
            if (read.Day is not null || read.Numbers is not null || day is < 1 or > 31) return false;
            read.Day = day;
        }
        return true;
    }

    // MARK: - Names of months and days

    private sealed class Names
    {
        private readonly Dictionary<string, HashSet<int>> _called = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(string Name, int Is)> _full = [];

        public Names(IEnumerable<CultureInfo> languages)
        {
            foreach (var format in languages.Select(l => l.DateTimeFormat))
            {
                // Months are 1 to 12, days of the week 100 to 106.
                foreach (var (months, isFull) in new[] { (format.MonthNames, true), (format.MonthGenitiveNames, true), (format.AbbreviatedMonthNames, false), (format.AbbreviatedMonthGenitiveNames, false) })
                    for (int i = 0; i < 12; i++) Add(months[i], i + 1, isFull);
                foreach (var (days, isFull) in new[] { (format.DayNames, true), (format.AbbreviatedDayNames, false) })
                    for (int i = 0; i < 7; i++) Add(days[i], 100 + i, isFull);
            }
        }

        private void Add(string name, int means, bool isFull)
        {
            name = name.Trim().TrimEnd('.');
            if (name.Length == 0 || !name.All(char.IsLetter)) return;
            (_called.TryGetValue(name, out var all) ? all : _called[name] = []).Add(means);
            if (isFull) _full.Add((name, means));
        }

        /// <summary>A month or a day of the week, also cut short ("Sept", "Thur"). Words of up to two letters join dates together ("at", "of").</summary>
        public bool TakeWord(string word, Moment read)
        {
            int[] means = _called.TryGetValue(word, out var exact) ? [.. exact]
                : word.Length < 3 ? [] : [.. _full.Where(f => f.Name.StartsWith(word, StringComparison.OrdinalIgnoreCase)).Select(f => f.Is).Distinct()];
            // "Tue AM" says more than the day.
            if (means.Length == 0) return word.Length <= 2 && word.ToUpperInvariant() is not ("AM" or "PM");
            if (means.Length > 1) return false;
            if (means[0] >= 100)
            {
                if (read.Weekday is not null) return false;
                read.Weekday = (DayOfWeek)(means[0] - 100);
                return true;
            }
            if (read.Month is not null || read.Numbers is not null) return false;
            read.Month = means[0];
            return true;
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Names> Known = new();

    private static Names NamesOf(IReadOnlyList<CultureInfo> languages) =>
        Known.GetOrAdd(string.Join('|', languages.Select(l => l.Name).Distinct()), _ => new Names(languages.DistinctBy(l => l.Name)));
}
