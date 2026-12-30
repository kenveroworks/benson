using System.Globalization;
using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Dates that are written into fields which behave as those of the browsers do.</summary>
[TestFixture]
public class DateWriterTests
{
    private const DatePart Y = DatePart.Year, M = DatePart.Month, D = DatePart.Day, H = DatePart.Hour, Min = DatePart.Minute, S = DatePart.Second, Half = DatePart.Half;
    private static readonly DatePart[] American = [M, D, Y], European = [D, M, Y], YearFirst = [Y, M, D];
    private static readonly DatePart[][] Orders = [American, European, YearFirst];

    private static ToolExecResult Write(FakeDateField field, string text, DatePart[]? likely = null)
    {
        var clock = new JumpClock();
        var app = new ScriptedApp(clock) { Dates = { ["arrival"] = field } };
        var node = new AXNodeSnapshot(1, DateField.Role, "Arrival", null, 100, 100, 160, 24, IsEnabled: true) { Key = "arrival" };
        return DateWriter.WriteAsync(app, new LoopTests.Hands(app), clock, node, text, CancellationToken.None, likely ?? American).GetAwaiter().GetResult();
    }

    private static ToolExecResult Empty(FakeDateField field)
    {
        var clock = new JumpClock();
        var app = new ScriptedApp(clock) { Dates = { ["arrival"] = field } };
        var node = new AXNodeSnapshot(1, DateField.Role, "Arrival", null, 100, 100, 160, 24, IsEnabled: true) { Key = "arrival" };
        return DateWriter.EmptyAsync(app, new LoopTests.Hands(app), clock, node, CancellationToken.None).GetAwaiter().GetResult();
    }

    [Test]
    public void ADateIsTakenOutBoxByBox()
    {
        foreach (var order in Orders)
        foreach (int lost in new[] { 0, 1 })
        {
            int[] values = [.. order.Select(p => p == Y ? 2027 : 7), 10, 5, 1];
            foreach (var field in new FakePageDate[]
            {
                new FakeChromiumDate([.. order, H, Min, Half], tellsWhole: true) { TellsEveryMs = 150, LosesPresses = lost },
                new FakeChromiumDate([.. order, H, Min, Half], tellsWhole: false) { SaysZero = true, LosesPresses = lost },
                new FakeFirefoxDate([.. order, H, Min, Half]) { TellsEveryMs = 60, LosesPresses = lost }
            })
            {
                Assert.That(field.Filled(values).Holds, Is.EqualTo("2027-07-07T22:05"));
                Assert.That(Empty(field), Is.EqualTo(new ToolExecResult(true, "DateTimeArea \"Arrival\" is empty now")), field.Keys);
                Assert.That(field.Read(long.MaxValue).Boxes, Has.All.Property(nameof(DateBox.IsEmpty)).True, field.Keys);
            }
        }
    }

    [Test]
    public void WhatCannotBeTakenOutIsSaid()
    {
        var deaf = new FakeChromiumDate(American, tellsWhole: true) { IsDeaf = true }.Filled(7, 5, 2027);
        Assert.That((Empty(deaf), deaf.Keys), Is.EqualTo((new ToolExecResult(false, "DateTimeArea \"Arrival\" still holds 2027-07-05"), "")));

        // The page allows only this year, and then nobody can change it.
        var ofOneYear = new FakeChromiumDate(American, tellsWhole: true).Fixed(Y, 2027).Filled(7, 5);
        Assert.That(Empty(ofOneYear), Is.EqualTo(new ToolExecResult(true, "DateTimeArea \"Arrival\" is empty now")));
        Assert.That(ofOneYear.Keys, Is.EqualTo("[backspace][backspace]"));

        var isOff = new FakeChromiumDate([Y], tellsWhole: true).Fixed(Y, 2027);
        Assert.That(Empty(isOff), Is.EqualTo(new ToolExecResult(false, "DateTimeArea \"Arrival\" is disabled")));
    }

    private static void Expect(FakeDateField field, string text, string holds, string says, DatePart[]? likely = null)
    {
        var done = Write(field, text, likely);
        Assert.That(field.Holds, Is.EqualTo(holds), $"{done.Output}\n{field.Keys}");
        Assert.That(done, Is.EqualTo(new ToolExecResult(true, $"DateTimeArea \"Arrival\" now holds {says}")), field.Keys);
    }

    /// <summary>A field can hold the date already and not have the keyboard, and a line break would go somewhere else then.</summary>
    [TestCase(false, ", and the line break behind it was typed")]
    [TestCase(true, ", but it does not have the keyboard, so the line break behind it was not typed")]
    public void ALineBreakGoesOnlyToTheFieldItself(bool isDeaf, string says)
    {
        var clock = new JumpClock();
        var field = new FakeChromiumDate(American, tellsWhole: true) { IsDeaf = isDeaf }.Filled(7, 5, 2027);
        var app = new ScriptedApp(clock) { Dates = { ["arrival"] = field } };
        var node = new AXNodeSnapshot(1, DateField.Role, "Arrival", null, 100, 100, 160, 24, IsEnabled: true) { Key = "arrival" };
        List<(string Keys, bool HadKeyboard)> typed = [];
        Task Write(string keys)
        {
            typed.Add((keys, field.HasKeyboard));
            return Task.CompletedTask;
        }
        var typer = new DateTyper(app, new LoopTests.Hands(app), clock, () => [node], Write, () => Task.FromResult(false), (_, _, _) => { });
        var done = typer.TypeBehindAsync(node, "It is in", "2027-07-05", "\r\n", CancellationToken.None).GetAwaiter().GetResult();
        Assert.That(done, Is.EqualTo(new DateTyper.Done(true, $"It is in{says}", isDeaf ? "2027-07-05" : "2027-07-05\r\n")));
        Assert.That(typed, Is.EqualTo(isDeaf ? [] : new[] { ("\n", true) }));
    }

    /// <summary>A Tab behind a date goes on from the box in which somebody who types ends, also when that box held its number already.</summary>
    [Test]
    public void TheKeyboardEndsInTheLastBoxThatGotANumber()
    {
        foreach (DatePart[] parts in new DatePart[][] { American, YearFirst, [.. American, H, Min], [.. YearFirst, H, Min, Half], [.. European, Half, H, Min] })
        foreach (var (text, isDay) in new[] { ("2027-07-05", true), ("2027-07-05 14:30", false) })
        foreach (var old in new int[][] { [], [.. parts.Select(p => p switch { Y => 2027, M => 7, D => 5, H => parts.Contains(Half) ? 2 : 14, Min => 30, _ => 1 })], [.. parts.Select(p => p switch { Y => 2020, Half => 0, _ => 11 })] })
        foreach (bool isFirefox in new[] { false, true })
        {
            if ((!isDay && !parts.Contains(H)) || (isDay && old.Length == 0 && parts.Contains(H))) continue;
            FakePageDate field = isFirefox ? new FakeFirefoxDate(parts) { TellsEveryMs = 60 } : new FakeChromiumDate(parts, tellsWhole: true) { TellsEveryMs = 150 };
            field.Filled(old);
            var clock = new JumpClock();
            var app = new ScriptedApp(clock) { Dates = { ["arrival"] = field } };
            var node = new AXNodeSnapshot(1, DateField.Role, "Arrival", null, 100, 100, 160, 24, IsEnabled: true) { Key = "arrival" };
            List<(int Box, string Typed)> filled = [];
            var done = DateWriter.WriteAsync(app, new LoopTests.Hands(app), clock, node, text, CancellationToken.None, European, (box, typed) => filled.Add((box, typed))).GetAwaiter().GetResult();

            string told = $"{string.Join(' ', parts)}, {text}, Firefox: {isFirefox}, before: {string.Join(' ', old)}\n{done.Output}\n{field.Keys}";
            int last = isDay ? 2 : parts.Length - 1;
            string digits = parts[last] switch { Y => "2027", D => "05", Half => "01", _ => "30" };
            Assert.That((done.Ok, filled), Is.EqualTo((true, new[] { (last, digits) })), told);
            Assert.That((field.HasKeyboard, field.At >= last), Is.EqualTo((true, true)), told);
        }
    }

    [Test]
    public void ABoxThatDoesNotTakeItsNumberIsNamed()
    {
        static (string Says, string Keys) fill(FakePageDate field, DatePart[] parts, int first, params int[] numbers)
        {
            var clock = new JumpClock();
            var app = new ScriptedApp(clock) { Dates = { ["arrival"] = field } };
            var node = new AXNodeSnapshot(1, DateField.Role, "Arrival", null, 100, 100, 160, 24, IsEnabled: true) { Key = "arrival" };
            var done = DateWriter.FillAsync(app, new LoopTests.Hands(app), clock, node, parts, first, numbers, CancellationToken.None).GetAwaiter().GetResult();
            return ($"{done.Ok}: {done.Output}", field.Keys);
        }
        DatePart[] clock = [H, Min, Half];
        Assert.That(fill(new FakeChromiumDate(American, tellsWhole: true), American, 0, 7, 5), Is.EqualTo(("True: typed 07 into the month and 05 into the day", "0705")));
        Assert.That(fill(new FakeChromiumDate(clock, tellsWhole: true).Filled(9, 0, 0), clock, 1, 30, 1), Is.EqualTo(("True: typed 30 into the minute and PM into the half of the day", "30[up]")));
        Assert.That(fill(new FakeChromiumDate(American, tellsWhole: true) { IsDeaf = true }.Filled(1, 2, 2020), American, 0, 7, 5).Says, Is.EqualTo("False: typed '07', but the month shows '01'"));
        Assert.That(fill(new FakeChromiumDate(clock, tellsWhole: true) { IsDeaf = true }, clock, 2, 1).Says, Is.EqualTo("False: typed 'PM', but the half of the day is empty"));
        Assert.That(fill(new FakeChromiumDate(American, tellsWhole: true).Fixed(Y, 2028), American, 1, 5, 2027).Says, Is.EqualTo("False: typed '2027', but the year shows '2028'"));
    }

    private static IEnumerable<TestCaseData> InEveryOrder() =>
        from order in Orders from likely in Orders from text in new[] { "2027-07-05", "2027-12-25", "2027-08-08", "2027-01-31" } select new TestCaseData(order, likely, text);

    [TestCaseSource(nameof(InEveryOrder))]
    public void AnyOrderOfAnyBrowser(DatePart[] order, DatePart[] likely, string text)
    {
        Expect(new FakeChromiumDate(order, tellsWhole: true) { TellsEveryMs = 150 }, text, text, text, likely);
        Expect(new FakeChromiumDate(order, tellsWhole: false) { TellsEveryMs = 150 }, text, text, text, likely);
        Expect(new FakeFirefoxDate(order) { TellsEveryMs = 60 }, text, text, text, likely);
        // What was in it before does not matter.
        int[] old = [.. order.Select(p => p switch { Y => 2020, M => 7, _ => 12 })];
        Expect(new FakeChromiumDate(order, tellsWhole: true).Filled(old), text, text, text, likely);
        Expect(new FakeFirefoxDate(order).Filled(old), text, text, text, likely);
    }

    /// <summary>
    /// Which box is for what says nothing about the order in which somebody wrote. That stays the one of the system, and what
    /// the field holds is told with the year first.
    /// </summary>
    [Test]
    public void AnUnclearDateIsReadAsTheSystemWritesIt()
    {
        foreach (var order in Orders)
        foreach (var (likely, date) in new[] { (American, "2027-05-07"), (European, "2027-07-05") })
        {
            Expect(new FakeChromiumDate(order, tellsWhole: true), "05/07/2027", date, date, likely);
            Expect(new FakeFirefoxDate(order), "05/07/2027", date, date, likely);
        }
    }

    [Test]
    public void AShortDateIsWrittenOnlyWhenItIsClear()
    {
        foreach (var order in Orders)
        foreach (var likely in Orders)
        {
            Expect(new FakeChromiumDate(order, tellsWhole: true), "25122027", "2027-12-25", "2027-12-25", likely);
            Expect(new FakeFirefoxDate(order), "12/25/27", "2027-12-25", "2027-12-25", likely);
            foreach (string text in new[] { "07052027", "05/07/27" })
            {
                var field = new FakeChromiumDate(order, tellsWhole: true).Filled([.. order.Select(p => p == Y ? 2020 : 2)]);
                Assert.That(Write(field, text, likely), Is.EqualTo(new ToolExecResult(false, DateField.NotADateDetail("DateTimeArea \"Arrival\"", text))));
                Assert.That((field.Keys, field.Holds), Is.EqualTo(("", "2020-02-02")));
            }
        }
    }

    [TestCase("14:30")]
    [TestCase("00:05")]
    [TestCase("12:00")]
    [TestCase("09:59")]
    [TestCase("23:00")]
    public void AnyClock(string time)
    {
        foreach (DatePart[] clock in new DatePart[][] { [H, Min], [H, Min, Half], [Half, H, Min] })
        {
            Expect(new FakeChromiumDate(clock, tellsWhole: true) { TellsEveryMs = 150 }, time, time, time);
            Expect(new FakeChromiumDate(clock, tellsWhole: false, "vorm.", "nachm."), time, time, time);
            Expect(new FakeFirefoxDate(clock, "오전", "오후") { TellsEveryMs = 60 }, time, time, time);
            foreach (var order in Orders)
            {
                string text = $"2027-07-05 {time}", holds = $"2027-07-05T{time}";
                Expect(new FakeChromiumDate([.. order, .. clock], tellsWhole: true), text, holds, text, European);
                Expect(new FakeChromiumDate([.. order, .. clock], tellsWhole: false), text, holds, text, European);
                Expect(new FakeFirefoxDate([.. order, .. clock]), text, holds, text, European);
            }
        }
    }

    [Test]
    public void SecondsAreFilledInWhereThereIsAPlaceForThem()
    {
        Expect(new FakeChromiumDate([H, Min, S], tellsWhole: false), "14:30", "14:30", "14:30");
        Expect(new FakeChromiumDate([H, Min, S, Half], tellsWhole: false), "14:30:20", "14:30", "14:30:20");
        Expect(new FakeFirefoxDate([H, Min, S]), "14:30:20", "14:30", "14:30:20");
    }

    /// <summary>A box can lose a digit that comes while it is getting the keyboard.</summary>
    [Test]
    public void ALostKeyIsNoticed()
    {
        foreach (int lost in new[] { 1, 2 })
        {
            Expect(new FakeChromiumDate(American, tellsWhole: true) { Loses = lost }, "2027-07-05", "2027-07-05", "2027-07-05");
            Expect(new FakeFirefoxDate(American) { Loses = lost }, "2027-07-05", "2027-07-05", "2027-07-05");
        }
    }

    [Test]
    public void APartThatIsFixedStaysAsItIs()
    {
        Expect(new FakeChromiumDate(American, tellsWhole: true).Fixed(Y, 2027), "2027-07-05", "2027-07-05", "2027-07-05");
        var other = new FakeChromiumDate(American, tellsWhole: true).Fixed(Y, 2028);
        var done = Write(other, "2027-07-05");
        Assert.That(done, Is.EqualTo(new ToolExecResult(false, "DateTimeArea \"Arrival\" did not take 2027-07-05: it now holds 2028-07-05.")));
    }

    [Test]
    public void ADisabledOneSaysSo()
    {
        var field = new FakeChromiumDate([Y], tellsWhole: true).Fixed(Y, 2027);
        Assert.That(Write(field, "2027-07-05"), Is.EqualTo(new ToolExecResult(false, "DateTimeArea \"Arrival\" is disabled")));
    }

    [Test]
    public void OnlyWhatWasSaidIsChanged()
    {
        var both = new FakeChromiumDate([.. American, H, Min], tellsWhole: true).Filled(7, 5, 2027, 9, 0);
        Expect(both, "14:30", "2027-07-05T14:30", "2027-07-05 14:30");
        Expect(new FakeFirefoxDate([.. American, H, Min, Half]).Filled(1, 2, 2020, 2, 30, 1), "2027-07-05", "2027-07-05T14:30", "2027-07-05");
        // A field that is not complete holds nothing, and that does not say that the order was wrong.
        var few = new FakeChromiumDate([.. European, H, Min], tellsWhole: true).Only(D, 5, 9).Only(M, 5, 8);
        Assert.That(Write(few, "2027-07-05", European).Output, Does.Contain("is not complete after 2027-07-05"));
        Assert.That(few.Keys.Split("2027"), Has.Length.EqualTo(2), few.Keys);
        var empty = Write(new FakeChromiumDate([.. American, H, Min], tellsWhole: true), "2027-07-05");
        Assert.That(empty, Is.EqualTo(new ToolExecResult(false, "DateTimeArea \"Arrival\" is not complete after 2027-07-05. It may want a date and a time, such as 2027-03-04 14:30.")));
    }

    [Test]
    public void AMonth()
    {
        foreach (DatePart[] parts in new DatePart[][] { [M, Y], [Y, M] })
        {
            Expect(new FakeChromiumDate(parts, tellsWhole: true), "2027-07", "2027-07", "2027-07");
            Expect(new FakeChromiumDate(parts, tellsWhole: false), "July 2027", "2027-07", "2027-07");
            Expect(new FakeChromiumDate(parts, tellsWhole: true), "2027-07-05", "2027-07", "2027-07");
        }
        foreach (FakeDateField field in new FakeDateField[] { new FakeChromiumDate(American, tellsWhole: true).Filled(1, 2, 2020), new FakeFirefoxDate(American).Filled(1, 2, 2020) })
        {
            Assert.That(Write(field, "July 2027").Output, Does.Contain("takes a full date or time"), "the day is missing");
            Assert.That(field.Holds, Does.StartWith("2020-01-02"));
        }
    }

    /// <summary>"00" has to be typed where an empty box says 0 already.</summary>
    [TestCase("00:00")]
    [TestCase("12:00")]
    [TestCase("14:30")]
    public void AnEmptyBoxThatSaysZeroIsStillEmpty(string time)
    {
        foreach (DatePart[] clock in new DatePart[][] { [H, Min], [H, Min, Half], [Half, H, Min] })
        {
            Expect(new FakeChromiumDate(clock, tellsWhole: true) { SaysZero = true, TellsEveryMs = 150 }, time, time, time);
            foreach (var order in Orders)
                Expect(new FakeChromiumDate([.. order, .. clock], tellsWhole: true) { SaysZero = true, OldWhole = "" }, $"2027-07-05 {time}", $"2027-07-05T{time}", $"2027-07-05 {time}", European);
        }
        Assert.That(Write(new FakeChromiumDate([H, Min], tellsWhole: true) { SaysZero = true, IsDeaf = true }, "00:00").Ok, Is.False);
        Expect(new FakeChromiumDate([M, Y], tellsWhole: true) { SaysZero = true }, "2027-07", "2027-07", "2027-07");
    }

    [Test]
    public void AWholeThatIsToldTooLateDoesNotMatter()
    {
        Expect(new FakeChromiumDate(European, tellsWhole: true) { OldWhole = "2020-01-02" }, "2027-07-05", "2027-07-05", "2027-07-05");
        Assert.That(Write(new FakeChromiumDate(European, tellsWhole: true) { OldWhole = "2027-07-05", IsDeaf = true }, "2027-07-05").Ok, Is.False, "it can also be wrong the other way round");
    }

    /// <summary>A page can allow so few days that nobody can tell the box for the day from that for the month.</summary>
    [Test]
    public void AFewDaysOnly()
    {
        foreach (var likely in Orders)
            foreach (string? old in new[] { null, "2020-01-02" })
                Expect(new FakeChromiumDate(old is null ? European : likely, tellsWhole: true) { OldWhole = old }.Only(D, 5, 9).Only(M, 5, 8), "2027-07-05", "2027-07-05", "2027-07-05", likely);
    }

    /// <summary>As in Vietnamese.</summary>
    [Test]
    public void TheTimeCanStandBeforeTheDay()
    {
        foreach (var order in Orders)
        {
            Expect(new FakeChromiumDate([H, Min, .. order], tellsWhole: true), "2027-07-05 14:30", "2027-07-05T14:30", "2027-07-05 14:30", European);
            Expect(new FakeChromiumDate([H, Min, .. order], tellsWhole: false), "2027-07-05 14:30", "2027-07-05T14:30", "2027-07-05 14:30", European);
            Expect(new FakeFirefoxDate([H, Min, .. order]), "2027-07-05 14:30", "2027-07-05T14:30", "2027-07-05 14:30", European);
        }
    }

    [TestCase("soon")]
    [TestCase("07")]
    [TestCase("2027")]
    public void WhatIsNoWholeDateIsNotTyped(string text)
    {
        var field = new FakeChromiumDate(American, tellsWhole: true);
        var done = Write(field, text);
        Assert.That(done, Is.EqualTo(new ToolExecResult(false, $"DateTimeArea \"Arrival\" takes a full date or time, such as 2027-03-04 or 14:30, so \"{text}\" was not typed.")));
        Assert.That(field.Keys, Is.Empty);
    }

    [Test]
    public void ATimeIsNotTypedIntoAFieldForADay()
    {
        foreach (FakeDateField field in new FakeDateField[] { new FakeChromiumDate(American, tellsWhole: true).Filled(1, 2, 2020), new FakeFirefoxDate(American).Filled(1, 2, 2020), new FakeFirefoxDate(YearFirst).Filled(2020, 1, 2) })
        {
            Assert.That(Write(field, "14:30").Output, Does.Contain("takes a full date or time"));
            Assert.That(field.Holds, Is.EqualTo("2020-01-02"), "it holds what it held");
        }
        var time = new FakeFirefoxDate([H, Min, S]).Filled(9, 15, 0);
        Assert.That(Write(time, "2027-07-05").Output, Does.Contain("takes a full date or time"));
        Assert.That(time.Holds, Is.EqualTo("09:15"));
    }

    /// <summary>Success is only what the field says itself.</summary>
    [Test]
    public void AFieldThatDoesNothingIsNoSuccess()
    {
        foreach (var order in Orders)
        {
            Assert.That(Write(new FakeChromiumDate(order, tellsWhole: true) { IsDeaf = true }, "2027-07-05").Ok, Is.False);
            Assert.That(Write(new FakeFirefoxDate(order) { IsDeaf = true }, "2027-07-05").Ok, Is.False);
            var old = new FakeFirefoxDate(European) { IsDeaf = true };
            old.Filled(7, 5, 2027);
            Assert.That(Write(old, "2027-07-05").Ok, Is.False, "7 May");
        }
    }
}
