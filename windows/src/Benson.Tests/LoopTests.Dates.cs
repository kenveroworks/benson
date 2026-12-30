using Benson.Core.Accessibility;
using Benson.Core.Models;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

// Steps that fill in a field for a date or a time.
public sealed partial class LoopTests
{
    private const DatePart Year = DatePart.Year, Month = DatePart.Month, Day = DatePart.Day;

    private static AXNodeSnapshot DateNode(string title, int y) => new(0, DateField.Role, title, null, 100, y, 160, 24, IsEnabled: true) { Key = title };

    /// <summary>A form with two dates, a name and a button.</summary>
    private static (FakeDateField Arrival, FakeDateField Departure) ShowForm(Desk desk)
    {
        FakeDateField arrival = new FakeChromiumDate([Day, Month, Year], tellsWhole: true), departure = new FakeFirefoxDate([Month, Day, Year]);
        (desk.App.Dates["Arrival"], desk.App.Dates["Departure"]) = (arrival, departure);
        desk.App.Set(DateNode("Arrival", 100), DateNode("Departure", 140), Field("Name", 100, 180), Button("Search", 100, 220));
        desk.App.TakesValues = _ => true;
        return (arrival, departure);
    }

    [TestCase("""{"op":"ax_set_value","target":"Arrival","text":"2027-07-05"}""")]
    [TestCase("""{"op":"ax_set_value","id":1,"text":"2027-07-05"}""")]
    [TestCase("""{"op":"type_text","target":"Arrival","text":"2027-07-05"}""")]
    [TestCase("""{"op":"type_text","id":1,"text":"5 July 2027"}""")]
    [TestCase("""{"op":"press","target":"Arrival"},{"op":"type_text","text":"2027-07-05"}""")]
    [CancelAfter(30_000)]
    public async Task ADateIsWrittenIntoItsBoxes(string steps)
    {
        using var desk = new Desk(_ => Plan(steps, done: true));
        var (arrival, departure) = ShowForm(desk);

        await desk.Do("arrive on 5 July 2027");

        Assert.That(arrival.Holds, Is.EqualTo("2027-07-05"), desk.Told());
        Assert.That(departure.Keys, Is.Empty);
    }

    /// <summary>Digits are a date in the field that is named. Where no box of a date has the keyboard they stay the keys that they are.</summary>
    [TestCase("""{"op":"type_text","target":"Arrival","text":"25122027"}""", false)]
    [TestCase("""{"op":"press","target":"Arrival"},{"op":"type_text","text":"25122027"}""", true)]
    [CancelAfter(30_000)]
    public async Task DigitsAloneAreADateInTheFieldThatIsNamed(string steps, bool isAsWritten)
    {
        using var desk = new Desk(_ => Plan(steps, done: true));
        ShowForm(desk);
        List<string> typed = [];
        desk.Input.WhenTyped = text =>
        {
            typed.Add(text);
            desk.App.Picture++;
        };

        await desk.Do("arrive on 25 December 2027");

        Assert.That(typed.Contains("25122027"), Is.EqualTo(isAsWritten), desk.Told());
        if (!isAsWritten) Assert.That(desk.App.Dates["Arrival"].Holds, Is.EqualTo("2027-12-25"));
    }

    [Test, CancelAfter(30_000)]
    public async Task ADateGoesWhereTheKeyboardIs()
    {
        using var desk = new Desk(_ => Plan("""{"op":"type_text","text":"2027-07-05"}""", done: true));
        var (arrival, departure) = ShowForm(desk);
        departure.Focus(0);

        await desk.Do("it is 5 July 2027");

        Assert.That((arrival.Holds, departure.Holds), Is.EqualTo(("", "2027-07-05")), desk.Told());
    }

    [TestCase("""{"op":"ax_set_value","target":"Arrival","text":"soon"}""")]
    [TestCase("""{"op":"type_text","target":"Arrival","text":"soon"}""")]
    [CancelAfter(30_000)]
    public async Task WhatIsNoDateIsExplainedAndNotTyped(string step)
    {
        using var desk = new Desk(n => n == 1 ? Plan(step, done: false) : Plan("", done: true));
        var (arrival, _) = ShowForm(desk);

        await desk.Do("arrive soon");

        Assert.That(desk.Model.Asked(2), Does.Contain("takes a full date or time, such as 2027-03-04 or 14:30, so \"soon\" was not typed."), desk.Told());
        Assert.That(arrival.Keys, Is.Empty);
        Assert.That(desk.Input.TypedAt, Is.Zero);
    }

    [Test, CancelAfter(30_000)]
    public async Task ADateThatDidNotArriveIsNoSuccess()
    {
        using var desk = new Desk(n => n == 1 ? Plan("""{"op":"ax_set_value","target":"Arrival","text":"2027-07-05"},{"op":"press","target":"Search"}""", done: true) : Plan("", done: true));
        ShowForm(desk);
        desk.App.Dates["Arrival"] = new FakeChromiumDate([Day, Month, Year], tellsWhole: true) { IsDeaf = true };

        await desk.Do("search from 5 July 2027");

        Assert.That(desk.Model.Asked(2), Does.Contain("is not complete after 2027-07-05"), desk.Told());
        Assert.That(desk.App.Pressed, Does.Not.Contain("Search"), "what counts on the date is not done");
    }

    /// <summary>What the field held each time a line break was typed.</summary>
    private static List<string> HeldAtBreaks(Desk desk, FakeDateField field)
    {
        List<string> held = [];
        desk.Input.WhenTyped = text => { if (text.Contains('\n')) held.Add(field.Holds); };
        return held;
    }

    /// <summary>As behind any other text, the line break comes when the date is in, and not before.</summary>
    [TestCase("""{"op":"type_text","target":"Arrival","text":"2027-07-05\n"}""", true)]
    [TestCase("""{"op":"press","target":"Arrival"},{"op":"type_text","text":"2027-07-05\n"}""", true)]
    [TestCase("""{"op":"type_text","target":"Arrival","text":"2027-07-05"}""", false)]
    [TestCase("""{"op":"ax_set_value","target":"Arrival","text":"2027-07-05\n"}""", false, Description = "a value that is set is not typed")]
    [CancelAfter(30_000)]
    public async Task ALineBreakBehindADateIsTypedOnceTheFieldHoldsIt(string steps, bool isTyped)
    {
        using var desk = new Desk(_ => Plan(steps, done: true));
        var (arrival, _) = ShowForm(desk);
        var held = HeldAtBreaks(desk, arrival);

        await desk.Do("arrive on 5 July 2027");

        Assert.That(arrival.Holds, Is.EqualTo("2027-07-05"), desk.Told());
        Assert.That(held, Is.EqualTo(isTyped ? new[] { "2027-07-05" } : []), arrival.Keys);
    }

    [TestCase("2027-07-05\\n")]
    [TestCase("soon\\n")]
    [CancelAfter(30_000)]
    public async Task NoLineBreakIsTypedBehindADateThatIsNotIn(string text)
    {
        using var desk = new Desk(n => n == 1 ? Plan($$"""{"op":"type_text","target":"Arrival","text":"{{text}}"}""", done: true) : Plan("", done: true));
        var (_, departure) = ShowForm(desk);
        desk.App.Dates["Arrival"] = new FakeChromiumDate([Day, Month, Year], tellsWhole: true) { IsDeaf = true };
        var held = HeldAtBreaks(desk, departure);

        await desk.Do("arrive then");

        Assert.That(held, Is.Empty, desk.Told());
        Assert.That(desk.Input.Keys, Does.Not.Contain("return"));
    }

    /// <summary>Enter sends in a chat, and typing there is not asked about. The window's title does not say that this is one, its address does.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ALineBreakBehindADateInAChatIsNotEnterAlone()
    {
        using var desk = new Desk(_ => Plan("""{"op":"type_text","target":"Arrival","text":"2027-07-05\n"}""", done: true));
        var (arrival, _) = ShowForm(desk);
        (desk.App.AppName, desk.App.Title) = ("Google Chrome", "Anna");
        (desk.State.EnableBrowserCdp, desk.Tools.Tabs) = (true, "Anna https://app.slack.com/client/1");
        var held = HeldAtBreaks(desk, arrival);

        await desk.Do("remind me of it on 5 July 2027");

        Assert.That(arrival.Holds, Is.EqualTo("2027-07-05"), desk.Told());
        Assert.That(desk.Questions, Is.Empty, "so it must not be a key that sends");
        Assert.That(desk.Input.Hotkeys, Is.EqualTo(new[] { "shift+enter" }));
        Assert.That(held, Is.Empty);
        Assert.That(desk.Input.Keys, Does.Not.Contain("return").And.Not.Contain("enter"));
    }

    /// <summary>The boxes take keys, and keys go to the app in front.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ADateIsAlsoWrittenWhileBensonWorksInTheBackground()
    {
        using var desk = new Desk(_ => Plan("""{"op":"ax_set_value","target":"Arrival","text":"2027-07-05"}""", done: true));
        desk.State.BackgroundModeEnabled = true;
        var (arrival, _) = ShowForm(desk);

        await desk.Do("arrive on 5 July 2027");

        Assert.That(arrival.Holds, Is.EqualTo("2027-07-05"), desk.Told());
    }

    // ---------------- part by part ----------------

    private static IEnumerable<TestCaseData> PartsOfADate()
    {
        foreach (var (parts, keysNeeded, holds) in new[] { ("14/04/2027", 0, "2027-04-14"), ("14/4/2027", 0, "2027-04-14"), ("1/1/2027", 2, "2027-01-01"), ("1/04/2027", 1, "2027-04-01") })
        {
            var each = parts.Split('/');
            foreach (string key in new[] { "right", "tab" })
                yield return Case($"with the key {key}", [.. each.SelectMany((p, i) => i == 0 ? new[] { Type(p) } : [Key(key), Type(p)])]);
            yield return Case("with a tab in the text", [.. each.Select((p, i) => Type(i < 2 ? $@"{p}\t" : p))]);

            TestCaseData Case(string how, params string[] steps) => new TestCaseData(string.Join(',', steps), keysNeeded, holds).SetName($"TheKeysBetweenThePartsOfADateSkipNone({parts}, {how})");
        }
    }

    /// <summary>Once a box is full, the keyboard is in the next one already, and a key that goes on would skip that.</summary>
    [TestCaseSource(nameof(PartsOfADate)), CancelAfter(60_000)]
    public async Task TheKeysBetweenThePartsOfADateSkipNone(string steps, int keysNeeded, string holds)
    {
        foreach (int tellsEveryMs in new[] { 0, 50 })
            foreach (bool isFirefox in new[] { false, true })
            {
                using var desk = new Desk(_ => Plan($"{Press("Arrival")},{steps},{Press("Search")}", done: true));
                ShowForm(desk);
                FakeDateField arrival = isFirefox ? new FakeFirefoxDate([Day, Month, Year]) { TellsEveryMs = tellsEveryMs } : new FakeChromiumDate([Day, Month, Year], tellsWhole: true) { TellsEveryMs = tellsEveryMs };
                desk.App.Dates["Arrival"] = arrival;
                // A click takes a moment to bring the keyboard.
                (desk.App.KeyboardTakes, desk.App.FocusFrame) = (true, new RectD(100, 180, 200, 24));
                desk.App.WhenPressed = n =>
                {
                    if (n.Title != "Arrival") desk.App.Add(Text("Three rooms are free", 100, 400));
                    else desk.App.In(60, () =>
                    {
                        arrival.Focus(0);
                        desk.App.FocusFrame = new RectD(104, 104, 20, 16);
                    });
                };

                await desk.Do("arrive on that day");

                string told = $"{(isFirefox ? "Firefox" : "Chrome")}, tells every {tellsEveryMs} ms\n{desk.Told()}";
                Assert.That(arrival.Holds, Is.EqualTo(holds), told);
                Assert.That(arrival.Keys.Split("[right]").Length + arrival.Keys.Split("[tab]").Length + arrival.Keys.Split('\t').Length - 3, Is.EqualTo(keysNeeded), arrival.Keys);
                Assert.That(desk.App.Pressed, Does.Contain("Search"), told);
            }
    }

    [Test, CancelAfter(30_000)]
    public async Task APartOfADateThatTheBoxDoesNotTakeIsSaid()
    {
        using var desk = new Desk(n => n == 1 ? Plan($"{Press("Arrival")},{Type("45")},{Press("Search")}") : [new(0, Finished)]);
        var (arrival, _) = ShowForm(desk);
        desk.App.WhenPressed = n => { if (n.Title == "Arrival") arrival.Focus(0); };

        await desk.Do("arrive on that day");

        Assert.That(desk.Model.Asked(2), Does.Contain("The day takes 1 to 31, so \"45\" was not typed."), desk.Told());
        Assert.That(arrival.Keys, Is.Empty, "a browser could show it and keep another number");
        Assert.That(desk.App.Pressed, Does.Not.Contain("Search"));
    }

    /// <summary>Firefox does not tell what a box takes, but it shows what it has made of a number.</summary>
    [Test, CancelAfter(30_000)]
    public async Task WhatABoxMadeOfANumberIsSaid()
    {
        using var desk = new Desk(n => n == 1 ? Plan($"{Type("45")},{Press("Search")}") : [new(0, Finished)]);
        var (_, departure) = ShowForm(desk);
        departure.Focus(0);

        await desk.Do("leave on that day");

        Assert.That(desk.Model.Asked(2), Does.Contain("typed '45', but 'Departure' shows"), desk.Told());
        Assert.That(desk.App.Pressed, Does.Not.Contain("Search"));
    }

    // ---------------- all at once, or one after the other ----------------

    private static readonly DatePart[] DayFirst = [Day, Month, Year], YearFirst = [Year, Month, Day];

    /// <summary>The keyboard is in the first box of "Arrival" and a Tab behind the last one goes to "Departure", and from there to "Name".</summary>
    private static (FakePageDate Arrival, FakePageDate Departure) ShowDates(Desk desk, FakePageDate arrival, FakePageDate? departure = null)
    {
        ShowForm(desk);
        departure ??= new FakeChromiumDate(DayFirst, tellsWhole: true);
        (desk.App.Dates["Arrival"], desk.App.Dates["Departure"]) = (arrival, departure);
        arrival.Focus(0);
        void GoOn()
        {
            // The field that a Tab has just left says that it does not have the keyboard any more.
            if (desk.App.DateWithKeyboard is null && departure.At is null) departure.Focus(0);
        }
        string into = "";
        desk.Input.WhenKey = k => { if (k == "tab") GoOn(); };
        desk.Input.WhenTyped = text =>
        {
            if (text.StartsWith('\t')) GoOn();
            if (desk.App.DateWithKeyboard is null) desk.App.Change("Name", n => n with { Value = into += text.Trim('\t', '\n') });
            desk.App.Picture++;
        };
        desk.App.WhenPressed = _ => desk.App.Add(Text("Three rooms are free", 100, 400));
        return (arrival, departure);
    }

    private static IEnumerable<TestCaseData> DatesInDigits()
    {
        DatePart[] clock = [DatePart.Hour, DatePart.Minute], halves = [.. clock, DatePart.Half];
        foreach (var (name, parts, steps, holds) in new (string, DatePart[], string[], string)[]
        {
            ("one after the other", DayFirst, ["14", "04", "2027"], "2027-04-14"), ("one digit each", DayFirst, ["5", "4", "2027"], "2027-04-05"), ("one that could go on", DayFirst, ["1", "04", "2027"], "2027-04-01"), ("the year first", YearFirst, ["2027", "04", "14"], "2027-04-14"),
            ("the year first, then a Tab in the text", YearFirst, [@"2027\t", @"04\t", "14"], "2027-04-14"), ("two and one", DayFirst, ["1404", "2027"], "2027-04-14"),
            ("two, then a Tab in the text", DayFirst, [@"1404\t", "2027"], "2027-04-14"), ("another date behind the last part", DayFirst, ["14", "04", "2027", "05062028"], "2028-06-05"),
            ("all at once", DayFirst, ["05012027"], "2027-01-05"), ("all at once, the year first", YearFirst, ["20270105"], "2027-01-05"), ("the only date it can be", YearFirst, ["25122027"], "2027-12-25"),
            ("a time one after the other", halves, ["02", "30", "PM"], "14:30"), ("a time at once", halves, ["0230PM"], "14:30"), ("a time that counts to 24", halves, ["1430"], "14:30"), ("midnight", clock, ["0000"], "00:00"),
            ("a day and its time", [.. YearFirst, .. clock], ["202701051430"], "2027-01-05T14:30"), ("the day, then the time", [.. YearFirst, .. clock], ["20270105", "1430"], "2027-01-05T14:30"),
            ("a day and its time with a Tab", [.. DayFirst, .. halves], [@"2027-01-05\t14:30"], "2027-01-05T14:30"), ("a day and its time in digits with a Tab", [.. DayFirst, .. halves], [@"05012027\t0230PM"], "2027-01-05T14:30")
        })
            yield return new TestCaseData(parts, string.Join(',', steps.Select(Type)), holds).SetName($"DigitsGoThroughTheBoxesOfADate({name})");
    }

    [TestCaseSource(nameof(DatesInDigits)), CancelAfter(60_000)]
    public async Task DigitsGoThroughTheBoxesOfADate(DatePart[] parts, string steps, string holds)
    {
        foreach (int tellsEveryMs in new[] { 0, 150 })
            foreach (bool isFilled in new[] { false, true })
            {
                using var desk = new Desk(_ => Plan($"{steps},{Press("Search")}", done: true));
                var field = new FakeChromiumDate(parts, tellsWhole: true) { TellsEveryMs = tellsEveryMs };
                if (isFilled) field.Filled([.. parts.Select(p => p switch { Year => 2020, DatePart.Half => 0, _ => 11 })]);
                var (arrival, departure) = ShowDates(desk, field);

                await desk.Do("it is on that day");

                string told = $"tells every {tellsEveryMs} ms, filled before: {isFilled}\n{arrival.Keys}\n{desk.Told()}";
                Assert.That(arrival.Holds, Is.EqualTo(holds), told);
                Assert.That(departure.Keys, Is.Empty, told);
                Assert.That(desk.App.Pressed, Does.Contain("Search"), told);
            }
    }

    /// <summary>What cannot be in the boxes is not typed, and no other number takes the place of one that is there.</summary>
    [TestCase("45", "2020-11-11", "The day takes 1 to 31, so \"45\" was not typed.")]
    [TestCase("4513", "2020-11-11", "The day takes 1 to 31, so \"4513\" was not typed.")]
    [TestCase("1413", "2020-11-11", "The month takes 1 to 12, so \"1413\" was not typed.")]
    [TestCase("14|45", "2020-11-14", "The month takes 1 to 12, so \"45\" was not typed.")]
    [TestCase("14|04|27", "2020-04-14", "The year takes 1000 to 9999, so \"27\" was not typed.")]
    [TestCase("31022027", "2020-11-11", "takes a full date or time, such as 2027-03-04 or 14:30, so \"31022027\" was not typed.")]
    [TestCase("14|04|2027|10", "2027-04-14", "The year is filled in and still has the keyboard, so \"10\" was not typed. Press the field it is for first.")]
    [TestCase(@"45\tAda", "2020-11-11", "The day takes 1 to 31, so \"45\" was not typed.")]
    [CancelAfter(60_000)]
    public async Task ANumberThatDoesNotGoIntoADateIsSaid(string texts, string holds, string says)
    {
        using var desk = new Desk(n => n == 1 ? Plan($"{string.Join(',', texts.Split('|').Select(Type))},{Press("Search")}") : [new(0, Finished)]);
        var (arrival, departure) = ShowDates(desk, new FakeChromiumDate(DayFirst, tellsWhole: true) { TellsEveryMs = 150 }.Filled(11, 11, 2020));

        await desk.Do("it is on that day");

        Assert.That(desk.Model.Asked(2), Does.Contain(says), desk.Told());
        Assert.That((arrival.Holds, departure.Keys), Is.EqualTo((holds, "")), arrival.Keys);
        Assert.That(desk.App.Controls.First(c => c.Title == "Name").Value, Is.Null.Or.Empty);
        Assert.That(desk.App.Pressed, Does.Not.Contain("Search"));
    }

    /// <summary>What follows from a Tab or a line break on is for the next field, and that can be a date as well.</summary>
    [TestCase(@"14042027\t", "", "", "and the Tab behind it was typed")]
    [TestCase(@"2027-04-14\t2027-04-15", "2027-04-15", "", "'Departure' now holds 2027-04-15")]
    [TestCase(@"14042027\t15042027", "2027-04-15", "", "'Departure' now holds 2027-04-15")]
    [TestCase(@"14042027\t15042027\tAda", "2027-04-15", "Ada", "and what comes behind it was typed")]
    [TestCase(@"14\t04\t2027\t15042027", "2027-04-15", "", "'Departure' now holds 2027-04-15")]
    [TestCase(@"14\t04\t2027\t15\t04\t2027\t", "2027-04-15", "", "'Departure' now holds 2027-04-15, and the Tab behind it was typed")]
    [CancelAfter(60_000)]
    public async Task WhatComesBehindADateGoesToTheNextField(string text, string holds, string name, string says)
    {
        foreach (int tellsEveryMs in new[] { 0, 150 })
        {
            using var desk = new Desk(n => n == 1 ? Plan(Type(text)) : [new(0, Finished)]);
            var (arrival, departure) = ShowDates(desk, new FakeChromiumDate(DayFirst, tellsWhole: true) { TellsEveryMs = tellsEveryMs }, new FakeChromiumDate(DayFirst, tellsWhole: true) { TellsEveryMs = tellsEveryMs });

            await desk.Do("fill it in");

            string told = $"tells every {tellsEveryMs} ms\n{arrival.Keys}\n{departure.Keys}\n{desk.Told()}";
            Assert.That((arrival.Holds, departure.Holds, desk.App.Controls.First(c => c.Title == "Name").Value ?? ""), Is.EqualTo(("2027-04-14", holds, name)), told);
            Assert.That(desk.Model.Asked(2).Replace("DateTimeArea \"Departure\"", "'Departure'"), Does.Contain(says), told);
        }
    }

    [Test, CancelAfter(60_000)]
    public async Task WhenTheSecondDateCannotBe_ItIsSaidAndTheFirstOneStays()
    {
        using var desk = new Desk(n => n == 1 ? Plan($"{Type(@"2027-04-14\t45")},{Press("Search")}") : [new(0, Finished)]);
        var (arrival, departure) = ShowDates(desk, new FakeChromiumDate(DayFirst, tellsWhole: true));

        await desk.Do("fill it in");

        Assert.That((arrival.Holds, departure.Keys), Is.EqualTo(("2027-04-14", "")), desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain("\"Arrival\" now holds 2027-04-14. The day takes 1 to 31, so \"45\" was not typed."), desk.Told());
        Assert.That(desk.App.Pressed, Does.Not.Contain("Search"));
    }

    /// <summary>In a field with a time behind the day the keyboard is there already once the day is in. A Tab behind it must not go one box too far.</summary>
    [TestCase("tab")]
    [TestCase("right")]
    [CancelAfter(60_000)]
    public async Task ATabBehindADateMovesOneBox(string key)
    {
        foreach (var order in new[] { DayFirst, YearFirst })
            foreach (int tellsEveryMs in new[] { 0, 150 })
            {
                using var desk = new Desk(_ => Plan($"{Type("2027-04-14")},{Key(key)},{Type("14")},{Key(key)},{Type("30")},{Press("Search")}", done: true));
                DatePart[] parts = [.. order, DatePart.Hour, DatePart.Minute];
                var (arrival, _) = ShowDates(desk, new FakeChromiumDate(parts, tellsWhole: true) { TellsEveryMs = tellsEveryMs }.Filled([.. parts.Select(p => p == Year ? 2020 : 11)]));

                await desk.Do("it is on that day at half past two");

                Assert.That(arrival.Holds, Is.EqualTo("2027-04-14T14:30"), $"{string.Join(' ', order)}, tells every {tellsEveryMs} ms\n{arrival.Keys}\n{desk.Told()}");
            }
    }

    /// <summary>Firefox does not tell what its boxes are for. Digits go through them all the same, and a Tab behind the last one leaves the field.</summary>
    [Test, CancelAfter(60_000)]
    public async Task ATabBehindDigitsThatWentThroughAllBoxesLeavesTheField()
    {
        using var desk = new Desk(_ => Plan($"{Type("05012027")},{Key("tab")},{Type("15042027")},{Press("Search")}", done: true));
        var (arrival, departure) = ShowDates(desk, new FakeFirefoxDate(DayFirst));

        await desk.Do("fill it in");

        Assert.That((arrival.Holds, departure.Holds), Is.EqualTo(("2027-01-05", "2027-04-15")), $"{arrival.Keys}\n{desk.Told()}");
    }

    /// <summary>A key has brought the keyboard back to the box that was filled, so what is typed now is for that one again.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ANumberTypedAfterGoingBackIsForTheSameBox()
    {
        using var desk = new Desk(_ => Plan($"{Type("14")},{Key("left")},{Type("15")},{Press("Search")}", done: true));
        var (arrival, _) = ShowDates(desk, new FakeChromiumDate(DayFirst, tellsWhole: true).Filled(11, 11, 2020));
        desk.Input.WhenKey = k => { if (k == "left") arrival.Focus(0); };

        await desk.Do("the 15th");

        Assert.That(arrival.Holds, Is.EqualTo("2020-11-15"), $"{arrival.Keys}\n{desk.Told()}");
    }

    /// <summary>What is typed behind a date belongs to the message like anything else, so the question before it goes shows it.</summary>
    [Test, CancelAfter(30_000)]
    public async Task WordsBehindADateAreShownBeforeTheyAreSent()
    {
        using var desk = new Desk(n => n == 1 ? Plan($"{Type(@"14042027\t15042027\tHello Ada")},{Press("Send")}") : [new(0, Finished)]);
        ShowDates(desk, new FakeChromiumDate(DayFirst, tellsWhole: true));
        desk.App.AppName = "Slack";
        desk.App.Add(Button("Send", 300, 220));

        await desk.Do("tell Ada", afterReadingTheWeb: true);

        Assert.That(desk.Shown, Has.Some.Contains("Hello Ada"), $"{string.Join(" | ", desk.Shown)}\n{desk.Told()}");
    }

    /// <summary>The same once more can be for another box, and typed into this one it would make a year of 6 digits.</summary>
    [Test, CancelAfter(30_000)]
    public async Task TheSameNumberOnceMoreIsNotTyped()
    {
        using var desk = new Desk(n => n == 1 ? Plan($"{Type("2027")},{Type("2027")}") : [new(0, Finished)]);
        var (arrival, _) = ShowDates(desk, new FakeChromiumDate(YearFirst, tellsWhole: true).Filled(2020, 11, 11));

        await desk.Do("that year");

        Assert.That((arrival.At, arrival.Holds, arrival.Keys), Is.EqualTo((0, "2027-11-11", "2027")), desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain("The year is filled in and still has the keyboard, so \"2027\" was not typed. Press the field it is for first."), desk.Told());
    }
}
