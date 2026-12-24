using System.Text.RegularExpressions;

namespace Benson.Core.Audio;

/// <summary>
/// Writes out every number the way it is said, as the reply voice knows no digits: "13:49", "1,234", "0.9.0", "87%",
/// "$249", "2026", "28th", "8GB".
/// </summary>
public static partial class NumbersInWords
{
    private static readonly string[] Small =
    [
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen",
        "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"
    ];
    private static readonly string[] Tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];
    private static readonly (long Size, string Name)[] Large =
        [(1_000_000_000_000, "trillion"), (1_000_000_000, "billion"), (1_000_000, "million"), (1_000, "thousand"), (100, "hundred")];

    public static string Written(string text)
    {
        if (!text.Any(char.IsAsciiDigit)) return Signs(text);
        text = VersionMark().Replace(text, "version ");
        text = Dotted().Replace(text, m => string.Join(" point ", m.Value.Split('.').Select(Spelled)));
        string all = text;
        text = ClockWithHalf().Replace(text, m =>
        {
            // The dot of "8 pm." or "8 p.m." may end the sentence too.
            string rest = all[(m.Index + m.Length)..].TrimStart();
            string end = m.Value[^1] == '.' && (rest.Length == 0 || char.IsUpper(rest[0])) ? "." : "";
            return $"{Spelled(m.Groups[1].Value)}{Minutes(m.Groups[2].Value, "")} {char.ToUpperInvariant(m.Groups[3].Value[0])} M{end}";
        });
        text = Clock().Replace(text, m =>
        {
            int hour = int.Parse(m.Groups[1].Value);
            return Spelled(hour.ToString()) + Minutes(m.Groups[2].Value, hour > 12 ? " hundred" : " o'clock");
        });
        text = Money().Replace(text, m =>
        {
            string unit = m.Groups[1].Value switch { "$" => "dollar", "€" => "euro", _ => "pound" };
            return $"{Spelled(m.Groups[2].Value)} {unit}{(m.Groups[2].Value == "1" ? "" : "s")}";
        });
        text = Degrees().Replace(text, m => " degrees" + m.Groups[1].Value.ToUpperInvariant() switch { "C" => " Celsius", "F" => " Fahrenheit", _ => "" });
        text = Percent().Replace(text, " percent");
        text = Ordinal().Replace(text, m => OrdinalOf(Spelled(m.Groups[1].Value)));
        text = Decade().Replace(text, m => PluralOf(Year(int.Parse(m.Groups[1].Value))));
        text = YearNumber().Replace(text, m => Year(int.Parse(m.Value)));
        text = Range().Replace(text, " to ");
        text = Between().Replace(text, " ");
        text = Number().Replace(text, m => $" {Spelled(m.Value)} ");
        return Signs(Spaces().Replace(text, " ").Replace(" .", ".").Replace(" ,", ",").Replace(" ?", "?").Replace(" !", "!").Trim());
    }

    /// <summary>Signs that are said: "usebenson.com" as "usebenson dot com".</summary>
    private static string Signs(string text) =>
        InnerDot().Replace(text, " dot ").Replace("&", " and ").Replace("@", " at ").Replace("+", " plus ").Replace("=", " equals ");

    private static string Minutes(string minutes, string whole) =>
        minutes is "" or "00" ? whole : minutes[0] == '0' ? $" oh {Spelled(minutes[1..])}" : $" {Spelled(minutes)}";

    /// <summary>"249" as "two hundred forty-nine"; "021" digit by digit, as people read such numbers.</summary>
    internal static string Spelled(string digits)
    {
        digits = digits.Replace(",", "");
        int point = digits.IndexOf('.');
        if (point >= 0) return $"{Spelled(digits[..point])} point {EachDigit(digits[(point + 1)..])}";
        if ((digits.Length > 1 && digits[0] == '0') || digits.Length > 15) return EachDigit(digits);
        return long.TryParse(digits, out long value) ? Whole(value) : digits;
    }

    private static string EachDigit(string digits) => string.Join(' ', digits.Where(char.IsAsciiDigit).Select(d => Small[d - '0']));

    private static string Whole(long value)
    {
        if (value < 20) return Small[value];
        if (value < 100) return Tens[value / 10] + (value % 10 == 0 ? "" : "-" + Small[value % 10]);
        foreach (var (size, name) in Large)
        {
            if (value < size) continue;
            return $"{Whole(value / size)} {name}" + (value % size == 0 ? "" : " " + Whole(value % size));
        }
        return value.ToString();
    }

    private static string Year(int year)
    {
        int rest = year % 100;
        if (year is >= 2000 and < 2010 || rest == 0 && year % 1000 == 0) return Whole(year);
        return Whole(year / 100) + (rest == 0 ? " hundred" : rest < 10 ? " oh " + Small[rest] : " " + Whole(rest));
    }

    private static string OrdinalOf(string number)
    {
        int cut = number.LastIndexOfAny([' ', '-']) + 1;
        string last = number[cut..];
        return number[..cut] + last switch
        {
            "one" => "first", "two" => "second", "three" => "third", "five" => "fifth", "eight" => "eighth", "nine" => "ninth",
            "twelve" => "twelfth",
            _ => last.EndsWith('y') ? last[..^1] + "ieth" : last + "th"
        };
    }

    private static string PluralOf(string number) => number.EndsWith('y') ? number[..^1] + "ies" : number + "s";

    [GeneratedRegex(@"\bv(?=\d)", RegexOptions.IgnoreCase)] private static partial Regex VersionMark();
    [GeneratedRegex(@"\d+(?:\.\d+){2,}")] private static partial Regex Dotted();
    [GeneratedRegex(@"(?<![\d:.])(\d{1,2})(?::([0-5]\d))?\s*([ap])\.?m\b\.?(?!\w)", RegexOptions.IgnoreCase)] private static partial Regex ClockWithHalf();
    [GeneratedRegex(@"(?<![\d:.])([01]?\d|2[0-3]):([0-5]\d)(?![\d:])")] private static partial Regex Clock();
    [GeneratedRegex(@"([$€£])\s?(\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)")] private static partial Regex Money();
    [GeneratedRegex(@"(?<=\d)\s?°(?:\s?([CF])\b)?", RegexOptions.IgnoreCase)] private static partial Regex Degrees();
    [GeneratedRegex(@"(?<=\d)\s?%")] private static partial Regex Percent();
    [GeneratedRegex(@"(?<![\d.,])(\d[\d,]*)(?:st|nd|rd|th)\b", RegexOptions.IgnoreCase)] private static partial Regex Ordinal();
    [GeneratedRegex(@"(?<![\d.,])((?:1[1-9]|20)\d0)s\b")] private static partial Regex Decade();
    [GeneratedRegex(@"(?<![\d.,:$€£#/\-])(?:1[1-9]|20)\d\d(?![\d,:%]|\.\d)")] private static partial Regex YearNumber();
    [GeneratedRegex(@"(?<=\d)\s?–\s?(?=\d)")] private static partial Regex Range();
    [GeneratedRegex(@"(?<=\d)[/:](?=\d)")] private static partial Regex Between();
    [GeneratedRegex(@"\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?")] private static partial Regex Number();
    [GeneratedRegex(@"(?<=[\p{L}\d])\.(?=\p{L}{2,})")] private static partial Regex InnerDot();
    [GeneratedRegex(@"\s{2,}")] private static partial Regex Spaces();
}
