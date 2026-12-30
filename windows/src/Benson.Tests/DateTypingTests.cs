using Benson.Core.Accessibility;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>What is typed while a box of a date field has the keyboard, without an app. The same tables as in <c>DateTypingTests.swift</c>.</summary>
[TestFixture]
public class DateTypingTests
{
    private static readonly DatePart[] American = [DatePart.Month, DatePart.Day, DatePart.Year];

    /// <summary>"MDYhma" are the boxes of a field for a day and a time with AM and PM.</summary>
    private static List<DatePart> Parts(string letters) => [.. letters.Select(c => c switch
    {
        'Y' => DatePart.Year, 'M' => DatePart.Month, 'D' => DatePart.Day, 'h' => DatePart.Hour, 'm' => DatePart.Minute, 's' => DatePart.Second, _ => DatePart.Half
    })];

    /// <summary>What the text comes to, and behind a "+" what is typed after it.</summary>
    /// <param name="field">Empty when nobody knows what its boxes are for.</param>
    private static string Typed(string text, string field, int? at = 0, params (DatePart Part, int Min, int Max)[] only)
    {
        var parts = Parts(field);
        List<DateBox> boxes = [.. parts.Select(p => only.Where(o => o.Part == p).ToList() is [var o] ? new DateBox("") { Number = 0, Min = o.Min, Max = o.Max } : new DateBox(""))];
        if (DateField.Typed(text, at, boxes, field.Length == 0 ? null : parts, "X", American) is not { } typed) return "as it is";
        string told = typed.Date is { } date ? date.Text + (typed.IsInOrder ? "" : " as written") : typed.Numbers is { } numbers ? string.Join('|', numbers) : typed.Refusal!;
        return told + (typed.Behind.Length == 0 ? "" : $"+{typed.Behind}");
    }

    [Test]
    public void DigitsForAllBoxesAreADateInTheirOrder()
    {
        foreach (var (text, field, date) in new[]
        {
            ("05012027", "MDY", "2027-05-01"), ("05012027", "DMY", "2027-01-05"), ("20270501", "YMD", "2027-05-01"), ("052027", "MY", "2027-05"), ("202705", "YM", "2027-05"),
            ("1430", "hm", "14:30"), ("0000", "hm", "00:00"), ("143020", "hms", "14:30:20"), ("14.30", "hm", "14:30"), ("0230PM", "hm", "14:30"), ("1430", "hma", "14:30"), ("0030", "hma", "00:30"),
            ("0230PM", "hma", "14:30"), ("0230 p.m.", "hma", "14:30"), ("1200am", "hma", "00:00"), ("1200PM", "hma", "12:00"), ("0230PM", "ahm", "14:30"), ("02\t30\tPM", "hma", "14:30"),
            ("050120270230PM", "MDYhma", "2027-05-01 14:30"), ("050120271430", "MDYhm", "2027-05-01 14:30"), ("143005012027", "hmDMY", "2027-01-05 14:30"), ("05\t01\t2027\t02\t30\tPM", "MDYhma", "2027-05-01 14:30")
        })
            // They would have no place in only some of the boxes, so it does not matter which one has the keyboard.
            foreach (int? at in new int?[] { 0, 1, null }) Assert.That(Typed(text, field, at), Is.EqualTo(date), $"{text} in {field}");
    }

    [Test]
    public void DigitsThatAreOnlyOneDateKeepThatMeaning()
    {
        foreach (var (text, date) in new[] { ("25122027", "2027-12-25"), ("12252027", "2027-12-25"), ("20271225", "2027-12-25"), ("20101112", "2010-11-12"), ("12/25/27", "2027-12-25"), ("5/5/27", "2027-05-05") })
            foreach (string field in new[] { "MDY", "DMY", "YMD", "MDYhma", "" })
                Assert.That(Typed(text, field), Is.AnyOf(field == "MDYhma" ? [date, $"{date} as written", "12|25|2027"] : [date, $"{date} as written"]), $"{text} in {field}");
        Assert.That(Typed("25122027", "MDY"), Is.EqualTo("2027-12-25 as written"));
        Assert.That(Typed("25122027", "DMY"), Is.EqualTo("2027-12-25"));
        foreach (string field in new[] { "DMY", "DMYhm" }) Assert.That(Typed("20101112", field), Is.EqualTo("2010-11-12 as written"), "nobody means the year 1112");
        foreach (string text in new[] { "2027-05-01", "5 July 2027", "2:30 PM", "02:30", "05/01/2027" }) Assert.That(Typed(text, "MDY", at: 2), Does.EndWith(" as written"));
    }

    [Test]
    public void PartsGoFromBoxToBox()
    {
        foreach (var (text, field, at, numbers) in new[]
        {
            ("05", "MDY", 0, "5"), ("5", "MDY", 1, "5"), (" 05 ", "MDY", 0, "5"), ("05/", "MDY", 0, "5"), ("2027", "MDY", 2, "2027"), ("0501", "MDY", 0, "5|1"), ("5/1", "MDY", 0, "5|1"), ("012027", "MDY", 1, "1|2027"), ("1\t2027", "MDY", 1, "1|2027"),
            ("202705", "YMD", 0, "2027|5"), ("0230", "hma", 0, "2|30"), ("30PM", "hma", 1, "30|1"), ("30\tam", "hma", 1, "30|0"), ("0230PM", "MDYhma", 3, "2|30|1"), ("05012027", "MDYhma", 0, "5|1|2027"), ("12", "hma", 0, "12"), ("00", "hm", 0, "0")
        })
            Assert.That(Typed(text, field, at), Is.EqualTo(numbers), $"{text} in {field}");
    }

    [Test]
    public void ANumberThatABoxCannotHaveIsNotTyped()
    {
        static string takes(string what, string text) => $"The {what}, so \"{text}\" was not typed.";
        foreach (var (text, field, at, what) in new[]
        {
            ("45", "MDY", 0, "month takes 1 to 12"), ("25", "MDY", 0, "month takes 1 to 12"), ("0", "MDY", 0, "month takes 1 to 12"), ("45/", "MDY", 0, "month takes 1 to 12"), ("32", "MDY", 1, "day takes 1 to 31"),
            ("27", "MDY", 2, "year takes 1000 to 9999"), ("24", "hm", 0, "hour takes 0 to 23"), ("13", "hma", 0, "hour takes 1 to 12"), ("60", "hm", 1, "minute takes 0 to 59"), ("60", "hms", 2, "second takes 0 to 59"),
            ("0545", "MDY", 0, "day takes 1 to 31"), ("45012027", "MDY", 0, "month takes 1 to 12"), ("45\t01\t2027", "MDY", 0, "month takes 1 to 12"), ("2530", "hma", 0, "hour takes 1 to 12"), ("1330PM", "hma", 0, "hour takes 1 to 12"), ("0260PM", "hma", 0, "minute takes 0 to 59"),
            // A browser would put all of it into the one box, and "05/07/27" can be two days.
            ("2027", "MDY", 1, "day takes 1 to 31"), ("501", "MDY", 0, "month takes 1 to 12"), ("05/07/27", "MDY", 0, "year takes 1000 to 9999"), ("25/12/27", "DMY", 0, "year takes 1000 to 9999")
        })
            Assert.That(Typed(text, field, at), Is.EqualTo(takes(what, text)), $"{text} in {field}");
        // A page can allow less.
        Assert.That(Typed("25", "MDY", 1, (DatePart.Day, 10, 20)), Is.EqualTo(takes("day takes 10 to 20", "25")));
        Assert.That(Typed("2026", "MDY", 2, (DatePart.Year, 2027, 2027)), Is.EqualTo(takes("year takes only 2027", "2026")));
        Assert.That(Typed("15", "MDY", 1, (DatePart.Day, 10, 20), (DatePart.Year, 1, 275_760)), Is.EqualTo("15"));
        Assert.That(Typed("0830", "hm", 0, (DatePart.Hour, 9, 17)), Is.EqualTo(takes("hour takes 9 to 17", "0830")));
        Assert.That(Typed("1430", "hma", 0, (DatePart.Hour, 1, 12)), Is.EqualTo("14:30"));
        Assert.That(Typed("27", "MDY", 2, (DatePart.Year, 1, 275_760)), Is.EqualTo(takes("year takes 1000 to 9999", "27")));
    }

    [Test]
    public void WhatIsNoDateInTheseBoxesIsNotTyped()
    {
        foreach (var (text, field) in new[] { ("02312027", "MDY"), ("02312027", "MDYhm"), ("5551234567", "MDY"), ("555 123 4567", "MDY"), ("5012027", "MDY"), ("0501PM", "MDY"), ("202705010230", "YMDahm") })
            Assert.That(Typed(text, field), Is.EqualTo(DateField.NotADateDetail("X", text)), $"{text} in {field}");
        foreach (var (text, field, at) in new (string, string, int?)[] { ("Hotel", "MDY", 0), ("", "MDY", 0), ("-5", "MDY", 0), ("Room 12", "MDY", 0), ("5 rooms", "MDY", 0), ("\t05", "MDY", 0), ("05", "MDY", null), ("PM", "hma", 2), ("05", "hma", 2), ("05", "", 0), ("05012027", "", 0) })
            Assert.That(Typed(text, field, at), Is.EqualTo("as it is"), $"{text} in {field}");
    }

    [Test]
    public void WhatComesBehindIsKept()
    {
        foreach (var (text, field, told) in new[]
        {
            ("05012027\t", "MDY", "2027-05-01+\t"), ("05012027\tHotel\n", "MDY", "2027-05-01+\tHotel\n"), ("2027-05-01\t", "MDY", "2027-05-01 as written+\t"), ("2027-05-01 \n ", "MDY", "2027-05-01 as written+\n "), ("\n2027-05-01", "MDY", "2027-05-01 as written"),
            ("2027-05-01\t14:30", "MDYhma", "2027-05-01 14:30 as written"), ("2027-05-01\n14:30\t5", "MDYhm", "2027-05-01 14:30 as written+\t5"), ("2027-05-01\t14:30", "MDY", "2027-05-01 as written+\t14:30"), ("2027-05-01\t", "MDYhm", "2027-05-01 as written+\t"),
            ("05\t01\t2027\t05\t08\t2027", "MDY", "2027-05-01+\t05\t08\t2027"), ("14\t30\t2\t1", "hm", "14:30+\t2\t1"), ("25\t12\t2027\t26\t12\t2027", "", "2027-12-25 as written+\t26\t12\t2027"),
            ("05012027\t06022027", "MDY", "2027-05-01+\t06022027"), ("0230\t0345\t", "hm", "02:30+\t0345\t"), ("25122027\t26122027", "", "2027-12-25 as written+\t26122027"), ("2027\t05\t01", "MDY", "2027-05-01 as written"),
            ("05\t01\t2027\r\n", "MDY", "2027-05-01+\r\n"), ("05\t", "MDY", "5+\t"), ("05\t\t2027", "MDY", "5+\t\t2027"), ("05\t12 rooms", "MDY", "5+\t12 rooms"), ("0230\tPM\t", "hma", "14:30+\t"), ("25122027\n", "", "2027-12-25 as written+\n")
        })
            Assert.That(Typed(text, field), Is.EqualTo(told), text);
        foreach (string text in new[] { "05", "05012027\tHotel", "2027-05-01", "25/12/27", "0230PM" }) Assert.That(DateField.MayBeTyped(text), Is.True, text);
        foreach (string? text in new[] { "Hotel", "", "\t05", "Room 12", "PM", null }) Assert.That(DateField.MayBeTyped(text), Is.False, text);
    }

    [Test]
    public void ALineBreakBehindADateIsToldApart()
    {
        foreach (string text in new[] { "2027-07-05\n", "2027-07-05\r\n", "2027-07-05 \n ", "14:30\r" }) Assert.That(DateField.IsBreak(DateField.Behind(text)), Is.True, text);
        foreach (string text in new[] { "2027-07-05", "\n2027-07-05", "2027-07-05 ", "", "2027-07-05\t", "2027-07-05\t\n" }) Assert.That(DateField.IsBreak(DateField.Behind(text)), Is.False, text);
    }

    [Test]
    public void AFullBoxIsDone()
    {
        static bool isDone(string typed, DatePart part, string next, DatePart? behind = null) => DateField.IsDone(typed, part, DateField.Range(part), next, behind);
        foreach (var (typed, part, next) in new[]
        {
            ("05", DatePart.Month, "01"), ("05", DatePart.Month, "1"), ("5", DatePart.Month, "01"), ("5", DatePart.Month, "1"), ("1", DatePart.Month, "05"), ("05", DatePart.Month, "012027"), ("05", DatePart.Month, "01\t2027"), ("05/", DatePart.Month, "01"),
            ("01", DatePart.Day, "2027"), ("1", DatePart.Day, "2027"), ("2027", DatePart.Year, "05"), ("02", DatePart.Hour, "30"), ("02", DatePart.Hour, "30PM"), ("01", DatePart.Half, "02")
        })
            Assert.That(isDone(typed, part, next), Is.True, $"{typed}, then {next}");
        Assert.That(isDone("30", DatePart.Minute, "PM", behind: DatePart.Half), Is.True);
        Assert.That(isDone("30", DatePart.Minute, "PM"), Is.False, "no box takes a word");
        foreach (string next in new[] { "Room 12", "\tPM", "\n", "" }) Assert.That(isDone("30", DatePart.Minute, next, behind: DatePart.Half), Is.False, next);
        // The same once more, a Tab that goes on by itself, and what makes one number of the two.
        foreach (var (typed, part, next) in new[]
        {
            ("05", DatePart.Month, "05"), ("05", DatePart.Month, " 05"), ("2027", DatePart.Year, "2027"), ("05", DatePart.Month, "\t01"), ("1", DatePart.Month, "2"), ("3", DatePart.Day, "1"), ("0", DatePart.Month, "5")
        })
            Assert.That(isDone(typed, part, next), Is.False, $"{typed}, then {next}");
    }

    [Test]
    public void ItIsSaidInTheSameWords()
    {
        Assert.That(DateField.TypedDetail([5, 1, 2027], Parts("MDY")), Is.EqualTo("typed 05 into the month, 01 into the day and 2027 into the year"));
        Assert.That(DateField.TypedDetail([30, 1], Parts("ma")), Is.EqualTo("typed 30 into the minute and PM into the half of the day"));
        Assert.That(DateField.FilledDetail(DatePart.Year, "10"), Is.EqualTo("The year is filled in and still has the keyboard, so \"10\" was not typed. Press the field it is for first."));
        Assert.That(DateField.BehindDetail("It is in", "\n", typed: true), Is.EqualTo("It is in, and the line break behind it was typed"));
        Assert.That(DateField.BehindDetail("It is in", "\n", typed: false), Is.EqualTo("It is in, but it does not have the keyboard, so the line break behind it was not typed"));
        Assert.That(DateField.BehindDetail("It is in", "\t", typed: true), Is.EqualTo("It is in, and the Tab behind it was typed"));
        Assert.That(DateField.BehindDetail("It is in", "\tHotel", typed: false), Is.EqualTo("It is in, but it does not have the keyboard, so what comes behind it was not typed"));
    }

    /// <summary>What the boxes are for, by the numbers that they take.</summary>
    [Test]
    public void WhatTheBoxesAreForIsKnownOnlyWhereTheyTellIt()
    {
        foreach (string field in new[] { "MDY", "DMY", "YMD", "MY", "hm", "hma", "ahm", "MDYhma", "hmDMY" })
        {
            Assert.That(DateField.PartsOf(new FakeChromiumDate(Parts(field), tellsWhole: true).Read(0), American), Is.EqualTo(Parts(field)));
            Assert.That(DateField.PartsOf(new FakeFirefoxDate(Parts(field)).Read(0), American), Is.Null);
        }
        var few = new FakeChromiumDate(Parts("DMY"), tellsWhole: true).Only(DatePart.Day, 5, 9).Only(DatePart.Month, 5, 8);
        Assert.That(DateField.PartsOf(few.Read(0), American), Is.Null, "nobody can tell the day from the month");
        Assert.That(DateField.PartsOf(new FakeChromiumDate(Parts("MDY"), tellsWhole: true).Fixed(DatePart.Year, 2027).Read(0), American), Is.EqualTo(Parts("MDY")));
        Assert.That(DateField.Range(DatePart.Year, new FakeChromiumDate(Parts("MDY"), tellsWhole: true).Read(0).Boxes[2]), Is.EqualTo((1000, 9999)));
    }
}
