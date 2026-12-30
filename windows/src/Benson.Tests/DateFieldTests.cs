using System.Globalization;
using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;
using static Benson.Core.Accessibility.DatePart;

namespace Benson.Tests;

[TestFixture]
public class DateFieldTests
{
    /// <summary>.NET has a number of that name.</summary>
    private const DatePart Half = DatePart.Half;
    private static readonly DatePart[] American = [Month, Day, Year], European = [Day, Month, Year];

    private static string? Read(string text, DatePart[]? order = null) => WrittenDate.Read(text, order ?? American)?.Text;
    private static WrittenDate Date(string text) => WrittenDate.Read(text, American)!;

    [Test]
    public void ReadsWhatSomebodyWrites()
    {
        foreach (string text in new[] { "2027-07-05", "2027/7/5", " 2027-07-05 ", "7/5/2027", "07/05/2027", "July 5, 2027", "5 July 2027", "Jul 5 2027" })
            Assert.That(Read(text), Is.EqualTo("2027-07-05"), text);
        foreach (string text in new[] { "5/7/2027", "05.07.2027", "05-07-2027" }) Assert.That(Read(text, European), Is.EqualTo("2027-07-05"), text);
        Assert.That(Read("25/12/2027"), Is.EqualTo("2027-12-25"), "there is no month 25");
        Assert.That(Read("12/25/2027", European), Is.EqualTo("2027-12-25"));
        foreach (var (text, time) in new[] { ("14:30", "14:30"), ("2:30 pm", "14:30"), ("2:30 PM", "14:30"), ("2.30 p.m.", "14:30"), ("12 am", "00:00"), ("12pm", "12:00"), ("9am", "09:00"), ("08:05:09", "08:05:09") })
            Assert.That(Read(text), Is.EqualTo(time), text);
        foreach (string text in new[] { "2027-07-05T14:30", "2027-07-05 14:30", "2027-07-05 2:30 PM", "7/5/2027, 14:30", "2027-07-05T14:30:00.000Z", "July 5, 2027 at 2:30 PM" })
            Assert.That(Read(text), Is.EqualTo("2027-07-05 14:30"), text);
    }

    [Test]
    public void ReadsAMonth()
    {
        foreach (string text in new[] { "2027-07", "07/2027", "7/2027", "July 2027", "Jul 2027" }) Assert.That(Read(text), Is.EqualTo("2027-07"), text);
    }

    [Test]
    public void LeavesAloneWhatIsNoWholeDate()
    {
        foreach (string text in new[]
        {
            "", "07", "2027", "July", "July 5", "7/5", "7/5/27", "2027-02-30", "2027-13-01", "2027-13", "13/2027", "next July 2027", "25:10", "14:75", "13 pm", "next week", "Robin Vale", "call 555 123 4567", "1.2.3", "version 2027",
            string.Concat(Enumerable.Repeat("2027-07-05 ", 9))
        })
            Assert.That(Read(text), Is.Null, text);
    }

    /// <summary>The same table as in <c>DateFieldTests.swift</c>.</summary>
    [Test]
    public void AShortDateCountsOnlyWhenItIsClear()
    {
        DatePart[][] orders = [American, European, [Year, Month, Day]];
        static string? Short(string text, DatePart[] order) => WrittenDate.Read(text, order, inField: true, thisYear: 2026)?.Text;
        foreach (var (text, date) in new[]
        {
            ("25122027", "2027-12-25"), ("12252027", "2027-12-25"), ("20271225", "2027-12-25"), ("20270705", "2027-07-05"), ("05052027", "2027-05-05"), ("31011999", "1999-01-31"),
            ("20101112", "2010-11-12"), (" 25122027 14:30", "2027-12-25 14:30"), ("12/25/27", "2027-12-25"), ("7/13/27", "2027-07-13"), ("5/5/27", "2027-05-05"), ("12/25/36", "2036-12-25"),
            ("2027-07-05", "2027-07-05"), ("July 5, 2027", "2027-07-05")
        })
            foreach (var order in orders) Assert.That(Short(text, order), Is.EqualTo(date), text);
        foreach (string text in new[]
        {
            "25/12/27", "25.12.27", "25-12-27", "05/05/27", "30/02/27", "25/12/7",
            "07052027", "05/07/27", "5.7.27", "050727", "251227", "1430", "14.30", "12345678", "99999999", "01021213", "12/25/37", "12/25/85", "30/02/31", "7/27", "05", "2027", "5 July"
        })
            foreach (var order in orders) Assert.That(Short(text, order), Is.Null, text);
        // What is typed without a field that is named stays the keys that it is.
        foreach (string text in new[] { "25122027", "20271225", "05052027", "12/25/27", "25.12.27", "5/5/27" })
            foreach (var order in orders) Assert.That(Read(text, order), Is.Null, text);
    }

    [Test, SetCulture("de-DE")]
    public void KnowsTheMonthsOfTheSystemsLanguage()
    {
        Assert.That(Read("5. März 2027"), Is.EqualTo("2027-03-05"));
        Assert.That(Read("March 5, 2027"), Is.EqualTo("2027-03-05"), "and those in English");
        Assert.That(Read("March or May 5, 2027"), Is.Null);
    }

    [Test]
    public void KnowsTheOrderOfALanguage()
    {
        static IReadOnlyList<DatePart> In(string language) => DateField.Order(CultureInfo.GetCultureInfo(language));
        Assert.That(In("en-US"), Is.EqualTo(American));
        Assert.That(In("en-GB"), Is.EqualTo(European));
        Assert.That(In("de-DE"), Is.EqualTo(European));
        Assert.That(In("sv-SE"), Is.EqualTo(new[] { Year, Month, Day }));
        Assert.That(In("ja-JP"), Is.EqualTo(new[] { Year, Month, Day }));
        Assert.That(DateField.Orders(European), Is.EqualTo(new[] { European, American, [Year, Month, Day] }));
    }

    [Test]
    public void KnowsWhatEachBoxIsFor()
    {
        WrittenDate day = Date("2027-07-05"), time = Date("14:30"), both = Date("2027-07-05 14:30");
        static IReadOnlyList<DatePart>? Parts(string boxes, WrittenDate wanted) => DateField.Parts([.. boxes.Select(b => b == 'a')], wanted, European);
        Assert.That(Parts("111", day), Is.EqualTo(European));
        Assert.That(Parts("111", both), Is.EqualTo(European), "a field for a day takes the day");
        Assert.That(Parts("11", time), Is.EqualTo(new[] { Hour, Minute }));
        Assert.That(Parts("11a", both), Is.EqualTo(new[] { Hour, Minute, Half }));
        Assert.That(Parts("a11", time), Is.EqualTo(new[] { Half, Hour, Minute }));
        Assert.That(Parts("111a", time), Is.EqualTo(new[] { Hour, Minute, Second, Half }));
        Assert.That(Parts("11111a", both), Is.EqualTo(new[] { Day, Month, Year, Hour, Minute, Half }));
        Assert.That(Parts("11111", day), Is.EqualTo(new[] { Day, Month, Year, Hour, Minute }));
        Assert.That(Parts("111", time), Is.Null, "a day is no time");
        Assert.That(Parts("11", day), Is.Null);
        Assert.That(Parts("1", day), Is.Null);
        Assert.That(Parts("", day), Is.Null);
        Assert.That(Parts("1aa1", time), Is.Null);
    }

    [Test]
    public void TypesEveryPartInFull()
    {
        WrittenDate morning = Date("2027-07-05 00:05"), noon = Date("12:00");
        static string? Typed(DatePart part, WrittenDate wanted, bool half = false) => DateField.Number(part, wanted, half) is { } number ? DateField.Digits(number, part) : null;
        Assert.That(new[] { Month, Day, Year, Hour, Minute }.Select(p => Typed(p, morning)), Is.EqualTo(new[] { "07", "05", "2027", "00", "05" }));
        Assert.That(Typed(Hour, morning, half: true), Is.EqualTo("12"));
        Assert.That(Typed(Hour, noon, half: true), Is.EqualTo("12"));
        Assert.That(new[] { morning, noon }.Select(w => DateField.Number(Half, w, hasHalf: true)), Is.EqualTo(new int?[] { 0, 1 }));
        Assert.That(Typed(Year, noon), Is.Null, "what was not said stays as it is");
    }

    [Test]
    public void AnEmptyFieldDoesNotHoldToday()
    {
        static string? Held(DatePart[] parts, params int?[] boxes) => DateField.Held(boxes, parts)?.Text;
        DatePart[] both = [Month, Day, Year, Hour, Minute], clock = [Hour, Minute], late = [Hour, Minute, Half];
        Assert.That(Held(American, null, null, null), Is.Null);
        Assert.That(Held(American, 0, 0, 0), Is.Null, "a box that is empty can say that it holds 0");
        Assert.That(Held(clock, null, null), Is.Null);
        Assert.That(Held(both, 7, 5, 2027, null, null), Is.Null, "without its time it is not complete");
        Assert.That(Held(American, 7, null, 2027), Is.Null);
        Assert.That(Held(American, 2, 30, 2027), Is.Null, "there is no such day");
        Assert.That(Held(American, 7, 5, 2027), Is.EqualTo("2027-07-05"));
        Assert.That(Held(European, 5, 7, 2027), Is.EqualTo("2027-07-05"));
        Assert.That(Held([.. European, .. clock], 5, 7, 2027, 14, 30), Is.EqualTo("2027-07-05 14:30"));
        Assert.That(Held([.. both, Half], 7, 5, 2027, 2, 30, 1), Is.EqualTo("2027-07-05 14:30"));
        Assert.That(Held(late, 2, 30, 1), Is.EqualTo("14:30"));
        Assert.That(Held(late, 12, 0, 0), Is.EqualTo("00:00"), "midnight");
        Assert.That(Held(late, 12, 0, 1), Is.EqualTo("12:00"));
        Assert.That(Held(late, 2, 30, null), Is.Null);
        Assert.That(Held(clock, 14, 30), Is.EqualTo("14:30"));
        Assert.That(Held(clock, 0, 0), Is.EqualTo("00:00"));
    }

    [Test]
    public void SaysSoWhenTheFieldHoldsSomethingElse()
    {
        static bool Told(string wanted, string? holds) => DateField.Detail("DateTimeArea \"Arrival\"", Date(wanted), holds is null ? null : Date(holds)).Ok;
        Assert.That(Told("2027-07-05", "2027-07-05"));
        Assert.That(Told("2027-07-05 14:30", "2027-07-05"), "it has no place for the time");
        Assert.That(Told("14:30", "2027-07-05 14:30"), "the day was there before");
        Assert.That(Told("2027-07-05", "2027-05-07"), Is.False);
        Assert.That(Told("2027-07-05", "0002-07-05"), Is.False);
        Assert.That(Told("14:30", "02:30"), Is.False);
        Assert.That(Told("2027-07-05", null), Is.False);
        Assert.That(Told("2027-07-05", "2027-07"), "a field for a month");
        Assert.That(Told("2027-07", "2027-08"), Is.False);
    }

    /// <summary>What the model reads is the same on every system.</summary>
    [Test]
    public void SaysItInTheSameWords()
    {
        var wanted = Date("2027-07-05");
        Assert.That(DateField.NotADateDetail("DateTimeArea \"Arrival\"", "soon"), Is.EqualTo("DateTimeArea \"Arrival\" takes a full date or time, such as 2027-03-04 or 14:30, so \"soon\" was not typed."));
        Assert.That(DateField.Detail("X", wanted, wanted).Detail, Is.EqualTo("X now holds 2027-07-05"));
        Assert.That(DateField.Detail("X", wanted, Date("2027-05-07")).Detail, Is.EqualTo("X did not take 2027-07-05: it now holds 2027-05-07."));
        Assert.That(DateField.Detail("X", wanted, null).Detail, Is.EqualTo("X is not complete after 2027-07-05. It may want a date and a time, such as 2027-03-04 14:30."));
        Assert.That(DateField.NativeDetail("X", wanted, ok: false), Is.EqualTo("X did not take 2027-07-05. Click its parts and type them one by one."));
    }

    // ---------------- boxes that tell which numbers they take ----------------

    private static DateBox Box(int min, int max, int? holds = null, string? text = null) => new(text ?? holds?.ToString("00", CultureInfo.InvariantCulture) ?? "") { Number = holds ?? 0, Min = min, Max = max };
    private static readonly DateBox[] DayFirst = [Box(1, 31), Box(1, 12), Box(1, 275760)];

    [Test]
    public void ABoxForAMonthDoesNotTakeThirty()
    {
        Assert.That(DateField.Layouts(DayFirst, Date("2027-07-05"), American), Is.EqualTo(new[] { European }), "whatever the language of the system is");
        Assert.That(DateField.Layouts([Box(1, 12), Box(0, 59), Box(1, 2)], Date("14:30"), American), Is.EqualTo(new[] { new[] { Hour, Minute, Half } }));
        Assert.That(DateField.Layouts([Box(0, 23), Box(0, 59), Box(0, 59)], Date("14:30"), American), Is.EqualTo(new[] { new[] { Hour, Minute, Second } }));
        Assert.That(DateField.Layouts([Box(0, 23), Box(0, 59)], Date("2027-07-05"), American), Is.Empty, "a day is no time");
        DateBox[] twoDays = [Box(3, 3, 3), Box(1, 2), Box(2027, 2027, 2027), Box(1, 12), Box(0, 59), Box(1, 2)];
        Assert.That(DateField.Layouts(twoDays, Date("2027-03-02 14:30"), American)[0], Is.EqualTo(new[] { Month, Day, Year, Hour, Minute, Half }), "only two days can be chosen, and one of two halves");
    }

    /// <summary>What Chrome tells of its boxes, for the fields of a page.</summary>
    [Test]
    public void ABoxThatTellsItsNumbersNeedsNoGuess()
    {
        static IReadOnlyList<DatePart>? Parts(DatePart[] order, params (int Min, int Max)[] ranges) =>
            DateField.Layouts([.. ranges.Select(r => Box(r.Min, r.Max))], new WrittenDate(new(2000, 1, 1), new(1, 1, 1)), order).FirstOrDefault();
        (int, int) year = (1, 275760), month = (1, 12), day = (1, 31), minute = (0, 59), half = (1, 2);
        Assert.That(Parts(American, month, day, year), Is.EqualTo(American));
        Assert.That(Parts(American, day, month, year), Is.EqualTo(European), "whatever the language of the system");
        Assert.That(Parts(American, year, month, day), Is.EqualTo(new[] { Year, Month, Day }));
        Assert.That(Parts(American, (1, 12), minute, half), Is.EqualTo(new[] { Hour, Minute, Half }));
        Assert.That(Parts(American, half, (1, 12), minute), Is.EqualTo(new[] { Half, Hour, Minute }));
        Assert.That(Parts(American, (0, 23), minute), Is.EqualTo(new[] { Hour, Minute }));
        Assert.That(Parts(American, (0, 23), minute, minute), Is.EqualTo(new[] { Hour, Minute, Second }));
        Assert.That(Parts(American, month, day, year, (1, 12), minute, half), Is.EqualTo(new[] { Month, Day, Year, Hour, Minute, Half }));
        Assert.That(Parts(American, month, year), Is.EqualTo(new[] { Month, Year }));
        Assert.That(Parts(American, year, month), Is.EqualTo(new[] { Year, Month }));
        Assert.That(Parts(European, (5, 9), (3, 4), (2027, 2028)), Is.EqualTo(European), "a page that allows a few days only");
        Assert.That(Parts(American, (1, 53), year), Is.Null, "a week");
        Assert.That(Parts(American, month), Is.Null);
    }

    [Test]
    public void AFieldTakesWhatItHasBoxesFor()
    {
        static bool Fits(string text, params (int Min, int Max)[] ranges) => DateField.Layouts([.. ranges.Select(r => Box(r.Min, r.Max))], Date(text), American).Count > 0;
        (int, int) year = (1, 275760), month = (1, 12), day = (1, 31), hour = (0, 23), minute = (0, 59);
        Assert.That(Fits("2027-07-05", month, day, year));
        Assert.That(Fits("2027-07-05", month, year));
        Assert.That(Fits("2027-07", month, year));
        Assert.That(Fits("2027-07", month, day, year), Is.False, "the day is missing");
        Assert.That(Fits("14:30", month, day, year), Is.False);
        Assert.That(Fits("2027-07-05", hour, minute), Is.False);
        Assert.That(Fits("14:30", month, day, year, hour, minute), "the day may be there already");
        Assert.That(DateField.Held([7, 2027], [Month, Year])?.Text, Is.EqualTo("2027-07"));
    }

    [Test]
    public void TwoNumbersOrAWeekAreNoDate()
    {
        Assert.That(DateField.IsMadeOf(DayFirst));
        Assert.That(DateField.IsMadeOf([Box(0, 23), Box(0, 59)]));
        Assert.That(DateField.IsMadeOf([Box(1, 12), Box(0, 59), Box(1, 2)]));
        Assert.That(DateField.IsMadeOf([Box(1, 12), Box(1, 275760)]), "a month and its year");
        Assert.That(DateField.IsMadeOf([Box(1, 12), Box(1, 9)]), Is.False, "guests and rooms");
        Assert.That(DateField.IsMadeOf([Box(1, 53), Box(1, 275760)]), Is.False, "a week");
        Assert.That(DateField.IsMadeOf([Box(0, 0), Box(0, 0), Box(0, 0)]), Is.False, "fields for numbers that say nothing");
        Assert.That(DateField.IsMadeOf([Box(0, 100), Box(0, 100), Box(0, 100)]), Is.False);
        Assert.That(DateField.IsMadeOf([new("1"), new("2")]), Is.False);
    }

    [Test]
    public void TheListSaysWhatAFieldHolds()
    {
        static string? Shown(string? whole, params DateBox[] boxes) => DateField.Shown(new DateReading(whole, boxes), American);
        Assert.That(Shown("2027-07-05T14:30"), Is.EqualTo("2027-07-05 14:30"));
        Assert.That(Shown("", DayFirst), Is.Null);
        Assert.That(Shown("", Box(1, 31, 5), Box(1, 12), Box(1, 275760, 2027)), Is.Null, "not complete");
        Assert.That(Shown(null, Box(1, 31, 5), Box(1, 12, 7), Box(1, 275760, 2027)), Is.EqualTo("2027-07-05"));
        Assert.That(Shown(null, Box(1, 12, 2), Box(0, 59, 30), Box(1, 2, 2, "PM")), Is.EqualTo("14:30"));
        Assert.That(Shown(null, Box(0, 23, 0), Box(0, 59, 0)), Is.EqualTo("00:00"));
        Assert.That(Shown("2020-01-02", Box(1, 31, 5), Box(1, 12, 7), Box(1, 275760, 2027)), Is.EqualTo("2027-07-05"), "the whole is told too late");
        Assert.That(Shown("2020-01", Box(1, 12, 7, "July"), Box(1, 275760, 2027)), Is.EqualTo("2027-07"));
        Assert.That(Shown("", Box(1, 12, 3), new("0") { Number = 0, Min = 1, Max = 31 }, Box(1, 275760, 2027)), Is.Null, "Chrome's empty box says 0");
        Assert.That(Shown("", Box(1, 12, 12), Box(0, 59, 0), Box(1, 2, 1, "AM")), Is.EqualTo("00:00"));
        Assert.That(Shown("", Box(0, 23, 14), new("0") { Number = 0, Min = 0, Max = 59 }), Is.Null);
        // Firefox tells the texts and no more.
        Assert.That(Shown(null, new("25"), new("07"), new("2027")), Is.EqualTo("2027-07-25"));
        Assert.That(Shown(null, new("05"), new("07"), new("2027")), Is.EqualTo("05/07/2027"), "nobody knows which is the month");
        Assert.That(Shown(null, new("05"), new("07"), new("2027"), new("02"), new("30"), new("PM") { IsHalf = true }), Is.EqualTo("05/07/2027 02:30 PM"));
        Assert.That(Shown(null, new("14"), new("30")), Is.EqualTo("14:30"));
        Assert.That(Shown(null, new("14"), new("")), Is.Null);
    }

    // ---------------- which field a typed text is for ----------------

    [Test]
    public void TheRoleIsReadTheSameWayAsOnTheMac()
    {
        Assert.That(DateField.IsOne(DateField.Role));
        Assert.That(DateField.IsOne("AXDateTimeArea"));
        Assert.That(DateField.IsOne("Edit"), Is.False);
    }

    [Test, SetCulture("en-US")]
    public void ATypedDateGoesToItsField()
    {
        static AXNodeSnapshot Node(int id, string role, string title) => new(id, role, title, null, 0, id * 40, 120, 24, IsEnabled: true) { Key = title };
        AXNodeSnapshot[] seen = [Node(1, "Edit", "Name"), Node(2, "DateTimeArea", "Arrival"), Node(3, "DateTimeArea", "Departure"), Node(4, "Spinner", "Guests")];
        int? Field(string text, string? name = null, int? id = null, AXNodeSnapshot? pressed = null) =>
            TargetResolver.DateFieldFor(new ActionStep { Op = "type_text", Id = id, Text = text, Label = name }, pressed, seen)?.Id;
        Assert.That(Field("2027-07-05", "Arrival"), Is.EqualTo(2));
        Assert.That(Field("2027-07-05", id: 3), Is.EqualTo(3));
        Assert.That(Field("2027-07-05", pressed: seen[1]), Is.EqualTo(2));
        Assert.That(Field("soon", "Departure"), Is.EqualTo(3), "the field tells what it takes");
        Assert.That(Field("07", pressed: seen[1]), Is.Null, "one part of it, typed by hand");
        Assert.That(Field("2027-07-05", "Name"), Is.Null);
        Assert.That(Field("2027-07-05", pressed: seen[0]), Is.Null, "a text field takes any text");
        Assert.That(Field("3", "Guests"), Is.Null, "a number field is found elsewhere");
        Assert.That(Field("2027-07-05", "Guests"), Is.Null);
    }

    [Test]
    public void AFieldForADateCanBeSet()
    {
        var field = new AXNodeSnapshot(1, DateField.Role, "Arrival", null, 0, 0, 120, 24);
        Assert.That(TargetResolver.IsInteractive(field.Role) && TargetResolver.HoldsAChoice(field));
        Assert.That(TargetResolver.IsTextField(field.Role), Is.False, "it takes no typed text as it comes");
        foreach (string role in new[] { "field", "input", TargetResolver.RoleWithValue }) Assert.That(TargetResolver.BestMatch("Arrival", [field], role)?.Node, Is.EqualTo(field), role);
    }
}
