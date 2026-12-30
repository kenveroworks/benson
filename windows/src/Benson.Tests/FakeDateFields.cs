using System.Globalization;
using Benson.Core.Accessibility;

namespace Benson.Tests;

/// <summary>A date field as its program behaves, for tests without the program. It has the keyboard while a box of it is chosen.</summary>
internal abstract class FakeDateField
{
    public int? At { get; protected set; }
    public bool HasKeyboard { get; set; }
    /// <summary>The program tells of what has changed only so often.</summary>
    public int TellsEveryMs { get; init; }
    /// <summary>So many digits are lost.</summary>
    public int Loses { get; set; }
    /// <summary>So many other keys are lost.</summary>
    public int LosesPresses { get; set; }
    /// <summary>It never gets the keyboard.</summary>
    public bool IsDeaf { get; init; }
    public string Keys { get; private set; } = string.Empty;
    private (long At, DateReading Says)? _told;

    protected abstract DateReading Says();
    protected abstract void Digit(char key);
    protected abstract void Key(string key);

    /// <summary>What the page was told in the end.</summary>
    public abstract string Holds { get; }

    public DateReading Read(long now)
    {
        if (_told is not { } told || now - told.At >= TellsEveryMs) _told = told = (now, Says());
        return told.Says;
    }

    public virtual void Focus(int box)
    {
        if (IsDeaf) return;
        HasKeyboard = true;
    }

    public void Type(string text)
    {
        foreach (char c in text)
        {
            Keys += c;
            if (Loses > 0) Loses--;
            else if (c == '\t') Key("tab");
            else Digit(c);
        }
    }

    public void Press(string key)
    {
        Keys += $"[{key}]";
        if (LosesPresses > 0) LosesPresses--;
        else Key(key);
    }

    protected static string Iso(int? year, int? month, int? day, int? hour, int? minute, bool hasDay, bool hasTime)
    {
        if ((hasDay && (year is null || month is null || day is null || day > DateTime.DaysInMonth(year.Value, month.Value))) || (hasTime && (hour is null || minute is null))) return string.Empty;
        return (hasDay ? $"{year:0000}-{month:00}-{day:00}" : "") + (hasDay && hasTime ? "T" : "") + (hasTime ? $"{hour:00}:{minute:00}" : "");
    }
}

/// <summary>One made of a box for each part, as browsers have them.</summary>
internal abstract class FakePageDate : FakeDateField
{
    protected sealed class Part(DatePart kind, int min, int max)
    {
        public DatePart Kind => kind;
        public int Min => min;
        public int Max => max;
        public int? Value;
        public string Buffer = string.Empty;
        public bool IsEnabled = true;
    }

    protected List<Part> Parts { get; } = [];
    protected Part? Of(DatePart kind) => Parts.Find(p => p.Kind == kind);
    protected bool HasHalf => Of(DatePart.Half) is not null;

    public override void Focus(int box)
    {
        if (IsDeaf || !Parts[box].IsEnabled) return;
        base.Focus(box);
        Go(box);
    }

    protected virtual void Go(int to)
    {
        if (At is { } from && from != to) Parts[from].Buffer = string.Empty;
        At = to;
    }

    protected void Advance()
    {
        for (int next = At!.Value + 1; next < Parts.Count; next++)
        {
            if (!Parts[next].IsEnabled) continue;
            Go(next);
            return;
        }
    }

    /// <summary>The arrow goes to the next box, and Tab leaves the field behind the last one.</summary>
    protected void GoOn(string key)
    {
        if (key is not ("right" or "tab")) return;
        int? from = At;
        Advance();
        if (key == "tab" && At == from) HasKeyboard = false;
    }

    public override string Holds
    {
        get
        {
            int? hour = Of(DatePart.Hour)?.Value;
            if (Of(DatePart.Day) is null && Of(DatePart.Month) is { } month) return month.Value is { } m && Of(DatePart.Year)!.Value is { } y ? $"{y:0000}-{m:00}" : string.Empty;
            if (HasHalf) hour = Of(DatePart.Half)!.Value is { } half && hour is { } h ? h % 12 + 12 * half : null;
            return Iso(Of(DatePart.Year)?.Value, Of(DatePart.Month)?.Value, Of(DatePart.Day)?.Value, hour, Of(DatePart.Minute)?.Value, Of(DatePart.Day) is not null, Of(DatePart.Hour) is not null);
        }
    }

    public FakePageDate Filled(params int[] values)
    {
        for (int i = 0; i < values.Length; i++) Parts[i].Value = values[i];
        return this;
    }

    protected static string Format(Part p) => p.Value is not { } v ? string.Empty : v.ToString(p.Kind == DatePart.Year ? "0000" : "00", CultureInfo.InvariantCulture);
}

/// <summary>
/// As in Chrome and Edge (date_time_numeric_field_element.cc and date_time_symbolic_field_element.cc). Digits are kept until
/// the box is full or no other digit can follow, and a number that is too large becomes the largest. The boxes tell their
/// numbers and what they take; on Windows the field tells the whole besides.
/// </summary>
internal sealed class FakeChromiumDate : FakePageDate
{
    private readonly bool _tellsWhole;
    private readonly string[] _halves;

    /// <summary>As seen in Chrome on the Mac: an empty box says 0, and its text is "0".</summary>
    public bool SaysZero { get; init; }
    /// <summary>As seen in Chrome on the Mac: the whole stays what it was when the boxes change.</summary>
    public string? OldWhole { get; init; }
    /// <summary>The page allows only these numbers.</summary>
    public FakeChromiumDate Only(DatePart kind, int min, int max)
    {
        Parts[Parts.FindIndex(p => p.Kind == kind)] = new(kind, min, max);
        return this;
    }

    public FakeChromiumDate(IEnumerable<DatePart> parts, bool tellsWhole, params string[] halves)
    {
        (_tellsWhole, _halves) = (tellsWhole, halves is [_, _] ? halves : ["AM", "PM"]);
        bool of12 = parts.Contains(DatePart.Half);
        foreach (var kind in parts)
            Parts.Add(kind switch
            {
                DatePart.Year => new(kind, 1, 275760),
                DatePart.Month => new(kind, 1, 12),
                DatePart.Day => new(kind, 1, 31),
                DatePart.Hour => of12 ? new(kind, 1, 12) : new(kind, 0, 23),
                DatePart.Half => new(kind, 0, 1),
                _ => new(kind, 0, 59)
            });
    }

    /// <summary>The page allows only one number for this part, and that is filled in.</summary>
    public FakeChromiumDate Fixed(DatePart kind, int value)
    {
        int at = Parts.FindIndex(p => p.Kind == kind);
        Parts[at] = new(kind, value, value) { Value = value, IsEnabled = false };
        return this;
    }

    protected override DateReading Says() => new(OldWhole ?? (_tellsWhole ? Holds : null), [.. Parts.Select((p, i) =>
    {
        bool isHalf = p.Kind == DatePart.Half;
        int first = isHalf ? 1 : 0;
        return new DateBox(p.Value is null ? SaysZero ? "0" : string.Empty : isHalf ? _halves[p.Value.Value] : Format(p))
        {
            Number = p.Value + first ?? 0, Min = p.Min + first, Max = p.Max + first, HasKeyboard = HasKeyboard && At == i, IsEnabled = p.IsEnabled
        };
    })]);

    protected override void Digit(char key)
    {
        if (At is not { } at) return;
        var p = Parts[at];
        if (p.Kind == DatePart.Half)
        {
            if (Array.FindIndex(_halves, h => h.StartsWith(key.ToString(), StringComparison.OrdinalIgnoreCase)) is >= 0 and var half) p.Value = half;
            return;
        }
        if (!char.IsAsciiDigit(key)) return;
        int longest = p.Max.ToString(CultureInfo.InvariantCulture).Length;
        if (p.Buffer.Length >= longest) p.Buffer = p.Buffer[^(longest - 1)..];
        p.Buffer += key;
        int number = int.Parse(p.Buffer, CultureInfo.InvariantCulture);
        p.Value = number >= p.Min ? Math.Min(number, p.Max) : null;
        if (p.Buffer.Length >= longest || number * 10 > p.Max) Advance();
    }

    protected override void Key(string key)
    {
        if (At is not { } at) return;
        var p = Parts[at];
        if (key == "backspace") (p.Value, p.Buffer) = (null, string.Empty);
        if (key == "up") (p.Value, p.Buffer) = (p.Value is { } v && v < p.Max ? v + 1 : p.Min, string.Empty);
        GoOn(key);
    }
}

/// <summary>
/// As in Firefox (datetimebox.js). The boxes tell only the text in them. Home and End give a box its smallest and largest
/// number but do nothing for a year, A and P choose the half of the day, and an hour can change that half.
/// </summary>
internal sealed class FakeFirefoxDate : FakePageDate
{
    private readonly string[] _halves;

    public FakeFirefoxDate(IEnumerable<DatePart> parts, params string[] halves)
    {
        _halves = halves is [_, _] ? halves : ["AM", "PM"];
        bool of12 = parts.Contains(DatePart.Half);
        foreach (var kind in parts)
            Parts.Add(kind switch
            {
                DatePart.Year => new(kind, 1, 9999),
                DatePart.Month => new(kind, 1, 12),
                DatePart.Day => new(kind, 1, 31),
                DatePart.Hour => of12 ? new(kind, 1, 12) : new(kind, 0, 23),
                DatePart.Half => new(kind, 0, 1),
                _ => new(kind, 0, 59)
            });
    }

    protected override DateReading Says() => new(null, [.. Parts.Select((p, i) =>
        new DateBox(p.Kind == DatePart.Half ? p.Value is { } v ? _halves[v] : string.Empty : Format(p)) { IsHalf = p.Kind == DatePart.Half, HasKeyboard = HasKeyboard && At == i })]);

    protected override void Digit(char key)
    {
        if (At is not { } at) return;
        var p = Parts[at];
        if (p.Kind == DatePart.Half)
        {
            if (key is 'a' or 'p') p.Value = key == 'a' ? 0 : 1;
            return;
        }
        if (!char.IsAsciiDigit(key)) return;
        p.Buffer += key;
        Set(p, p.Buffer);
        int number = int.Parse(p.Buffer, CultureInfo.InvariantCulture), longest = p.Kind == DatePart.Year ? 4 : 2;
        if (p.Buffer.Length < longest && number * 10 <= (p.Kind == DatePart.Hour ? 23 : p.Max)) return;
        p.Buffer = string.Empty;
        Advance();
    }

    private void Set(Part p, string text)
    {
        int number = int.Parse(text, CultureInfo.InvariantCulture);
        if (p.Kind == DatePart.Hour && Of(DatePart.Half) is { } half)
        {
            if (number == 0 && text.Length == 2) (number, half.Value) = (12, 0);
            else if (number == 12) half.Value = 1;
            else if (number < 12) half.Value ??= 0;
            else if (number < 24) (number, half.Value) = (number % 12, 1);
            else number /= 10;
        }
        if (text.Length == (p.Kind == DatePart.Year ? 4 : 2)) number = Math.Clamp(number, p.Min, p.Max);
        p.Value = number;
    }

    protected override void Key(string key)
    {
        if (At is not { } at) return;
        var p = Parts[at];
        if (key == "backspace") (p.Value, p.Buffer) = (null, string.Empty);
        if (key is "home" or "end" && p.Kind is not (DatePart.Year or DatePart.Half)) Set(p, (key == "home" ? p.Min : p.Max).ToString(CultureInfo.InvariantCulture));
        GoOn(key);
    }
}
