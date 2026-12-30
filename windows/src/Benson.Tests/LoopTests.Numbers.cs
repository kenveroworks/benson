using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

// Number fields: what was typed counts once the field shows it.
public sealed partial class LoopTests
{
    private static string Type(string text) => $$"""{"op":"type_text","text":"{{text}}"}""";
    private static string TypeInto(string name, string text) => $$"""{"op":"type_text","target":"{{name}}","text":"{{text}}"}""";
    private static string SetTo(string name, string text) => $$"""{"op":"ax_set_value","target":"{{name}}","text":"{{text}}"}""";
    private static string Key(string key) => $$"""{"op":"key","key":"{{key}}"}""";
    private static AXNodeSnapshot Number(string name, int x, int y, string? value, int w = 160) => new(0, "Spinner", name, value, x, y, w, 24, IsEnabled: true) { Key = $"number {name}" };

    /// <summary>
    /// A number field called "Children" and a button "Save". The app keeps the old number when the keyboard comes there, and
    /// puts what is typed behind it unless all of it is marked.
    /// </summary>
    /// <param name="takes">What the field makes of a text. As it is when this is left out.</param>
    private static Desk DeskWithNumber(string steps, string? old, Func<string, string>? takes = null, bool isInPage = false)
    {
        var desk = new Desk(n => n == 1 ? Plan($"{steps},{Press("Save")}") : [new(0, Finished)]);
        desk.App.Set(Number("Children", 100, 100, old), Button("Save", 100, 200));
        if (isInPage) desk.App.PageFrame = new RectD(0, 50, 1000, 700);
        bool isAllMarked = false;
        void Enter()
        {
            desk.App.Change("Children", n => n with { IsFocused = true });
            (desk.App.KeyboardTakes, desk.App.FocusFrame) = (true, new RectD(100, 100, 160, 24));
        }
        desk.App.WhenPressed = n => { if (n.Title == "Children") Enter(); };
        desk.Input.WhenKey = k => { if (k == "tab") Enter(); };
        desk.Input.WhenKeys = k => isAllMarked = k == "ctrl+a";
        desk.Input.WhenTyped = t =>
        {
            string made = takes?.Invoke(t) ?? t, before = isAllMarked ? "" : desk.App.Controls[0].Value ?? "";
            isAllMarked = false;
            if (made.Length > 0) desk.App.Change("Children", n => n with { Value = before + made });
        };
        return desk;
    }

    private static string OnlyDigits(string text) => string.Concat(text.Where(char.IsDigit));

    /// <summary>"three" did nothing and was told as done, and the form was saved with the old number.</summary>
    [TestCase("5", null, "typed 'three', but 'Children' shows '5'")]
    [TestCase(null, "0", "typed 'three', but 'Children' is empty")]
    [TestCase(null, null, "typed 5 chars, but nothing on screen changed, so no field took them", Description = "the field does not tell that it is empty")]
    [CancelAfter(30_000)]
    public async Task AWordThatANumberFieldIgnoresIsSaid(string? old, string? hint, string says)
    {
        foreach (string steps in new[] { TypeInto("Children", "three"), SetTo("Children", "three"), $"{Press("Children")},{Type("three")}", $"{Key("tab")},{Type("three")}" })
        {
            using var desk = DeskWithNumber(steps, old, OnlyDigits, isInPage: true);
            desk.App.Change("Children", n => n with { Hint = hint });

            await desk.Do("we have three children");

            Assert.That(desk.Model.Asked(2), Does.Contain(says), $"{steps}\n{desk.Told()}");
            Assert.That(desk.App.Pressed, Does.Not.Contain("Save"), steps);
        }
    }

    [Test, CancelAfter(30_000)]
    public async Task ANumberThatDoesNotFitInIsSaid()
    {
        using var desk = DeskWithNumber(SetTo("Children", "100"), "5", _ => "50");

        await desk.Do("a hundred children");

        Assert.That(desk.Model.Asked(2), Does.Contain("typed '100', but 'Children' shows '50'"), desk.Told());
        Assert.That(desk.App.Pressed, Does.Not.Contain("Save"));
    }

    /// <summary>With a key, and not with the mouse, the keyboard comes to a field in which the old number is still there.</summary>
    [TestCase("2", ", in place of '2', which was in the field")]
    [TestCase("3", ", in place of '3', which was in the field", Description = "the field held that number before the keys had got there")]
    [TestCase("12", ", in place of '12', which was in the field")]
    [TestCase(null, "")]
    [CancelAfter(30_000)]
    public async Task ANumberThatWasTypedBehindTheOldOneTakesItsPlace(string? old, string says)
    {
        using var desk = DeskWithNumber($"{Key("tab")},{Type("3")}", old);
        var type = desk.Input.WhenTyped!;
        desk.Input.WhenTyped = t => desk.App.In(40, () => type(t));

        await desk.Do("three children");

        Assert.That(desk.App.Controls[0].Value, Is.EqualTo("3"), desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain($"typed 1 chars into App{says}\n"), desk.Told());
        Assert.That(desk.Input.Hotkeys, Is.EqualTo(old is null ? [] : new[] { "ctrl+a" }));
        Assert.That(desk.App.Pressed, Does.Contain("Save"), desk.Told());
    }

    [Test, CancelAfter(30_000)]
    public async Task WhatIsWrittenBehindTheOldNumberWithAKeyStaysThere()
    {
        using var desk = DeskWithNumber($"{Key("tab")},{Key("end")},{Type("0")}", "5");

        await desk.Do("fifty children");

        Assert.That(desk.App.Controls[0].Value, Is.EqualTo("50"), desk.Told());
        Assert.That(desk.App.Pressed, Does.Contain("Save"), desk.Told());
    }

    /// <summary>The second number can have been for the next field, where the keyboard had not gone.</summary>
    [Test, CancelAfter(30_000)]
    public async Task TwoNumbersThatEndUpInOneFieldAreTold()
    {
        using var desk = DeskWithNumber($"{Key("tab")},{Type("27")},{Type("2027")}", null);

        await desk.Do("week 27 of 2027");

        Assert.That(desk.Model.Asked(2), Does.Contain("typed '2027', but 'Children' shows '272027'"), desk.Told());
        Assert.That(desk.App.Controls[0].Value, Is.EqualTo("272027"), "nothing is wiped out");
        Assert.That(desk.App.Pressed, Does.Not.Contain("Save"));
    }

    /// <summary>A Tab or a line break leaves the field or sends the form, and neither may happen with the old number in it.</summary>
    [TestCase("3", @"\n")]
    [TestCase("3", @"\t")]
    [TestCase("3", @"\tAda")]
    [TestCase("three", @"\n")]
    [TestCase("three", @"\tAda")]
    [CancelAfter(60_000)]
    public async Task WhatComesBehindANumberWaitsForIt(string number, string behind)
    {
        bool isTaken = number == "3";
        foreach (string steps in new[] { TypeInto("Children", number + behind), $"{Press("Children")},{Type(number + behind)}", $"{Key("tab")},{Type(number + behind)}" })
        {
            using var desk = DeskWithNumber(steps, "2", OnlyDigits, isInPage: true);
            List<(string Typed, string? Over)> typed = [];
            var type = desk.Input.WhenTyped!;
            desk.Input.WhenTyped = t =>
            {
                typed.Add((t, desk.App.Controls[0].Value));
                if (t[0] is not ('\t' or '\n')) desk.App.In(40, () => type(t));
                else desk.App.Picture++;
            };

            await desk.Do("three children");

            string rest = behind.Replace(@"\n", "\n").Replace(@"\t", "\t"), told = $"{steps}\n{desk.Told()}";
            Assert.That(typed.Exists(t => t.Typed == rest), Is.EqualTo(isTaken), told);
            if (isTaken) Assert.That((desk.App.Controls[0].Value, typed.Find(t => t.Typed == rest).Over), Is.EqualTo(("3", "3")), told);
            else Assert.That(desk.Model.Asked(2), Does.Contain("typed 'three', but 'Children' shows '2', so what comes behind it was not typed"), told);
            Assert.That(desk.App.Pressed.Contains("Save"), Is.EqualTo(isTaken), told);
        }
    }

    /// <summary>What is typed behind a number belongs to the message like anything else, so the question before it goes shows it.</summary>
    [Test, CancelAfter(30_000)]
    public async Task WordsBehindANumberAreShownBeforeTheyAreSent()
    {
        using var desk = DeskWithNumber($"{Press("Children")},{Type(@"3\tHello Ada")},{Press("Send")}", "2", OnlyDigits);
        desk.App.AppName = "Slack";
        desk.App.Add(Button("Send", 300, 200));

        await desk.Do("tell Ada", afterReadingTheWeb: true);

        Assert.That(desk.Shown, Has.Some.Contains("Hello Ada"), $"{string.Join(" | ", desk.Shown)}\n{desk.Told()}");
    }

    /// <summary>An app can take a value without a key, and then nothing comes behind it.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ALineBreakBehindANumberIsTypedAlsoWhereTheAppTakesAValue()
    {
        using var desk = DeskWithNumber(TypeInto("Children", @"3\n"), "2");
        desk.App.TakesValues = n => n.Role == "Spinner";
        List<string> typed = [];
        var type = desk.Input.WhenTyped!;
        desk.Input.WhenTyped = t =>
        {
            typed.Add(t);
            type(t.Trim());
        };

        await desk.Do("three children");

        Assert.That(typed, Does.Contain("\n"), desk.Told());
        Assert.That(desk.App.Controls[0].Value, Is.EqualTo("3"), desk.Told());
    }

    /// <summary>The Tab behind a text leaves its field, so what is typed next is not for that one any more.</summary>
    [TestCase(true, "4")]
    [TestCase(false, "4")]
    [TestCase(true, "four", Description = "the second one ignores it")]
    [CancelAfter(30_000)]
    public async Task BehindATabTheNextTextGoesIntoTheNextField(bool isNumber, string second)
    {
        bool isTaken = second == "4";
        using var desk = new Desk(n => n == 1 ? Plan($"{TypeInto("First", @"3\t")},{Type(second)},{Press("Save")}", done: isTaken) : [new(0, Finished)]);
        AXNodeSnapshot Of(string name, int y) => isNumber ? Number(name, 100, y, null) : Field(name, 100, y, "");
        desk.App.Set(Of("First", 100), Of("Second", 140), Button("Save", 100, 200));
        string at = "";
        void Enter(string name)
        {
            at = name;
            foreach (string each in new[] { "First", "Second" }) desk.App.Change(each, n => n with { IsFocused = n.Title == name });
            (desk.App.KeyboardTakes, desk.App.FocusFrame) = (true, desk.App.Controls.First(n => n.Title == name).Frame);
        }
        desk.App.WhenPressed = n =>
        {
            if (n.Title == "Save") desk.App.Add(Text("It is saved", 100, 400));
            else Enter(n.Title);
        };
        desk.Input.WhenTyped = t =>
        {
            foreach (char c in t)
                if (c == '\t') Enter("Second");
                else if (char.IsDigit(c)) desk.App.Change(at, n => n with { Value = n.Value + c });
        };
        if (!isTaken) desk.App.Change("Second", n => n with { Value = "7" });

        await desk.Do("three and four");

        Assert.That(desk.App.Controls.Take(2).Select(n => n.Value), Is.EqualTo(new[] { "3", isTaken ? "4" : "7" }), desk.Told());
        if (!isTaken) Assert.That(desk.Model.Asked(2), Does.Contain("typed 'four', but 'Second' shows '7'"), desk.Told());
    }

    /// <summary>What stands in the next field has nothing to do with it as long as the keyboard is in this one.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ANumberThatIsCutOffIsSaid_WhateverTheNextFieldHolds()
    {
        using var desk = DeskWithNumber(TypeInto("Children", "1000"), null, t => t[..2], isInPage: true);
        desk.App.Add(Number("Rooms", 270, 100, "0"));

        await desk.Do("a thousand children");

        Assert.That(desk.Model.Asked(2), Does.Contain("typed '1000', but 'Children' shows '10'"), desk.Told());
        Assert.That(desk.App.Pressed, Does.Not.Contain("Save"));
    }

    /// <summary>A press on a number field of an app can open another field to write in. In a page it cannot.</summary>
    [TestCase("fit", true)]
    [TestCase("3", false)]
    [CancelAfter(30_000)]
    public async Task AWordBehindAPressGoesWhereTheKeyboardIs(string text, bool isForTheOther)
    {
        using var desk = DeskWithNumber($"{Press("Children")},{Type(text)}", "5");
        desk.App.Add(Field("Way to count", 100, 300, ""));
        var enter = desk.App.WhenPressed!;
        bool isOpen = false;
        desk.App.WhenPressed = n =>
        {
            enter(n);
            if (n.Title != "Children") return;
            string to = isOpen ? "Children" : "Way to count";
            isOpen = true;
            foreach (string name in new[] { "Children", "Way to count" }) desk.App.Change(name, f => f with { IsFocused = name == to });
            desk.App.FocusFrame = desk.App.Controls.First(f => f.Title == to).Frame;
        };
        var type = desk.Input.WhenTyped!;
        desk.Input.WhenTyped = t =>
        {
            if (desk.App.Controls.Exists(c => c is { Title: "Way to count", IsFocused: true })) desk.App.Change("Way to count", n => n with { Value = t });
            else type(t);
        };

        await desk.Do("count them that way");

        Assert.That(desk.App.Controls.Find(c => c.Title == "Way to count")?.Value, Is.EqualTo(isForTheOther ? text : ""), desk.Told());
        Assert.That(desk.App.Controls[0].Value, Is.EqualTo(isForTheOther ? "5" : text), desk.Told());
    }

    /// <summary>Some apps write a number their own way as soon as they have it.</summary>
    [TestCase("28", "28 pt")]
    [TestCase("0.5", "0,50")]
    [CancelAfter(30_000)]
    public async Task ANumberThatTheAppWritesItsOwnWayWasTaken(string number, string shown)
    {
        using var desk = DeskWithNumber(SetTo("Children", number), "12 pt");
        desk.App.TakesValues = n => n.Role == "Spinner";
        desk.App.WritesAs = _ => shown;

        await desk.Do("that size please");

        Assert.That(desk.App.Pressed, Does.Contain("Save"), desk.Told());
        Assert.That(desk.Input.TypedAt, Is.Zero, "there was nothing to type");
    }

    [TestCase(false)]
    [TestCase(true, Description = "a page does not do that, so it has gone wrong there")]
    [CancelAfter(30_000)]
    public async Task WhatAnAppReckonsOverWasTaken(bool isInPage)
    {
        using var desk = DeskWithNumber($"{Press("Children")},{Type("1 cm")}", "0.55 in", isInPage: isInPage);
        desk.Input.WhenTyped = _ => desk.App.Change("Children", n => n with { Value = "0.39 in" });

        await desk.Do("make it a centimetre wide");

        Assert.That(desk.App.Pressed.Contains("Save"), Is.EqualTo(!isInPage), desk.Told());
        if (isInPage) Assert.That(desk.Model.Asked(2), Does.Contain("typed '1 cm', but 'Children' shows '0.39 in'"));
    }

    /// <summary>A counter that a page has made of a text and two buttons is listed as a number field and takes no keys.</summary>
    [Test, CancelAfter(60_000)]
    public async Task WhenANumberFieldDoesNotGetTheKeyboard_TheNumberGoesNowhereElse(
        [Values("""{"op":"ax_set_value","target":"Children","text":"3"}""", """{"op":"type_text","target":"Children","text":"3"}""", """{"op":"press","target":"Children"},{"op":"type_text","text":"3"}""")] string steps,
        [Values(true, false)] bool saysWhereTheKeyboardIs)
    {
        using var desk = DeskWithNumber(steps, "0", isInPage: true);
        desk.App.Add(Field("Name", 100, 300, "Ada") with { IsFocused = true }, Button("One more child", 300, 100));
        desk.App.OnlySaysYes = n => n.Role == "Spinner";
        desk.App.WhenPressed = null;
        if (saysWhereTheKeyboardIs) (desk.App.KeyboardTakes, desk.App.FocusFrame) = (true, new RectD(100, 300, 200, 24));
        desk.Input.WhenTyped = t => desk.App.Change("Name", n => n with { Value = n.Value + t });

        await desk.Do("three children");

        Assert.That(desk.App.Controls.Find(c => c.Title == "Name")?.Value, Is.EqualTo("Ada"), desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain("'Children' did not get the keyboard, so nothing was typed"), desk.Told());
    }

    /// <summary>What looks like the number of a card is hidden from the list, so the number itself is not to be seen there.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ANumberThatIsHiddenInTheListWasTaken()
    {
        const string number = "4012888888881881";
        static AXNodeSnapshot Hidden(AXNodeSnapshot n) => n.Value is { } v ? n with { Value = PrivacyRedactor.RedactText(v) } : n;
        using var desk = DeskWithNumber(SetTo("Children", number), "1");
        desk.App.TakesValues = n => n.Role == "Spinner";
        (desk.App.AsListed, desk.App.AskedAlone) = (Hidden, Hidden);

        await desk.Do("fill in the number");

        Assert.That(Hidden(desk.App.Controls[0]).Value, Does.Not.Contain(number), "this test is about a number that is hidden");
        Assert.That(desk.App.Pressed, Does.Contain("Save"), desk.Told());
        Assert.That(desk.Input.TypedAt, Is.Zero, "there was nothing to type");
    }

    /// <summary>A message is gone from its field after "Send". A quantity stays there after "Add", and the next one takes its place.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ANumberFieldNeedNotGiveItsNumberAway()
    {
        using var desk = DeskWithNumber($"{TypeInto("Children", "3")},{Press("Add")},{TypeInto("Children", "4")}", "1");
        desk.App.Add(Button("Add", 300, 100));

        await desk.Do("three of these and four of the next");

        Assert.That(desk.App.Controls[0].Value, Is.EqualTo("4"), desk.Told());
        Assert.That(desk.App.Pressed, Does.Contain("Save"), desk.Told());
    }

    // ---------------- boxes that pass the keyboard on ----------------

    private const string Week = "Week Trip", OfYear = "Year Trip";

    /// <summary>
    /// A week the way browsers show it: two number fields. Each takes digits as they are typed and passes the keyboard on
    /// once no further digit fits. "5" waits, because it can become 50 to 53, and "6" does not. Letters do nothing. Tab goes to
    /// the next one and then out of the week, and the arrow stays in it.
    /// </summary>
    private sealed class FakeWeek
    {
        private static readonly (string Name, int Most, int Width)[] Kinds = [(Week, 53, 2), (OfYear, 275760, 4)];
        private readonly Desk _desk;
        private readonly int _lateMs;
        private string _digits = "";
        private int _at = -1;

        /// <param name="lateMs">How long after it passed the keyboard on the app says so.</param>
        public FakeWeek(Desk desk, string old = "/", int lateMs = 0)
        {
            (_desk, _lateMs) = (desk, lateMs);
            string[] values = old.Split('/');
            desk.App.PageFrame = new RectD(0, 50, 1000, 700);
            desk.App.Set([.. Kinds.Select((k, i) => Number(k.Name, 100 + 30 * i, 200, values[i], 22)), Button("Save", 100, 400)]);
            desk.App.OnlySaysYes = n => n.Role == "Spinner";
            desk.App.WhenPressed = n =>
            {
                if (Array.FindIndex(Kinds, k => k.Name == n.Title) is >= 0 and var i) GoTo(i, 0);
                else desk.App.Add(Text("Your trip is saved", 100, 500));
            };
            desk.Input.WhenTyped = Take;
            desk.Input.WhenKey = GoOn;
        }

        private void GoOn(string key)
        {
            if (_at == 0 && key is "right" or "tab") GoTo(1, 0);
            else if (_at == 1 && key == "tab")
            {
                _at = -1;
                foreach (var k in Kinds) _desk.App.Change(k.Name, n => n with { IsFocused = false });
                (_desk.App.KeyboardTakes, _desk.App.FocusFrame) = (false, _desk.App.Controls[2].Frame);
            }
        }

        public string Says => string.Join('/', Kinds.Select(k => _desk.App.Controls.First(c => c.Title == k.Name).Value));

        private void GoTo(int box, int lateMs)
        {
            (_at, _digits) = (box, "");
            _desk.App.In(lateMs, () =>
            {
                foreach (var k in Kinds) _desk.App.Change(k.Name, n => n with { IsFocused = n.Title == Kinds[box].Name });
                (_desk.App.KeyboardTakes, _desk.App.FocusFrame) = (true, _desk.App.Controls[box].Frame);
            });
        }

        private void Take(string text)
        {
            foreach (char c in text)
            {
                if (c == '\t') GoOn("tab");
                if (_at < 0 || !char.IsDigit(c)) continue;
                var (name, most, width) = Kinds[_at];
                if (int.Parse(_digits + c) > most) _digits = "";
                _digits += c;
                int number = int.Parse(_digits);
                _desk.App.Change(name, n => n with { Value = number.ToString().PadLeft(width, '0') });
                if (_at == 0 && (_digits.Length == width || number * 10 > most)) GoTo(1, _lateMs);
            }
        }
    }

    private static IEnumerable<TestCaseData> WaysIntoAWeek()
    {
        foreach (var (old, isOver) in new[] { ("/", "empty"), ("50/2025", "filled"), ("27/2027", "the same") })
        {
            yield return Case("by their names", TypeInto(Week, "27"), TypeInto(OfYear, "2027"));
            yield return Case("set", SetTo(Week, "27"), SetTo(OfYear, "2027"));
            yield return Case("one after the other", Press(Week), Type("27"), Type("2027"));
            yield return Case("the second one without a name", TypeInto(Week, "27"), Type("2027"));
            yield return Case("both at once", Press(Week), Type("27/2027"));
            yield return Case("both at once with nothing between", Press(Week), Type("272027"));
            yield return Case("both at once with a tab between", Press(Week), Type(@"27\t2027"));
            yield return Case("with a tab in the text", Press(Week), Type(@"27\t"), Type("2027"));
            yield return Case("with the key tab", Press(Week), Type("27"), Key("tab"), Type("2027"));
            yield return Case("by their names with the key tab", TypeInto(Week, "27"), Key("tab"), TypeInto(OfYear, "2027"));
            yield return Case("set, with an arrow", SetTo(Week, "27"), Key("right"), Type("2027"));
            yield return Case("with a look between", Press(Week), Type("27"), """{"op":"wait_for","target":"Week"}""", Key("tab"), Type("2027"));

            TestCaseData Case(string how, params string[] steps) => new TestCaseData(old, string.Join(',', steps)).SetName($"TheBoxesOfAWeekAreFilledIn({isOver}, {how})");
        }
    }

    [TestCaseSource(nameof(WaysIntoAWeek)), CancelAfter(30_000)]
    public async Task TheBoxesOfAWeekAreFilledIn(string old, string steps)
    {
        foreach (int lateMs in new[] { 0, 50 })
        {
            using var desk = new Desk(_ => Plan($"{steps},{Press("Save")}", done: true));
            var week = new FakeWeek(desk, old, lateMs);

            await desk.Do("fill in week 27 of 2027");

            Assert.That(week.Says, Is.EqualTo("27/2027"), $"{lateMs} ms late\n{desk.Told()}");
            Assert.That(desk.Input.Keys, Is.Empty, "the keyboard had gone on by itself");
            Assert.That(desk.App.Pressed, Does.Contain("Save"), desk.Told());
            Assert.That(desk.Model.Requests, Is.EqualTo(1), desk.Told());
        }
    }

    /// <summary>A 5 can become a 50, so the box keeps the keyboard. Behind the last box there is no other one to skip.</summary>
    [TestCase("5", "tab", "05/2027")]
    [TestCase("5", "right", "05/2027")]
    [TestCase("27", "right", "27/2027")]
    [CancelAfter(30_000)]
    public async Task AKeyThatGoesOnIsPressedWhenItIsNeeded(string number, string key, string says)
    {
        using var desk = new Desk(n => n == 1 ? Plan($"{Press(Week)},{Type(number)},{Key(key)},{Type("2027")},{Key("tab")},{Press("Save")}") : [new(0, Finished)]);
        var week = new FakeWeek(desk);

        await desk.Do("fill in that week");

        bool isNeeded = number == "5";
        Assert.That(week.Says, Is.EqualTo(says), desk.Told());
        Assert.That(desk.Input.Keys, Is.EqualTo(isNeeded ? new[] { key, "tab" } : ["tab"]), desk.Told());
        Assert.That(desk.Model.Asked(2).Contains("not pressed, because the keyboard had gone on to the next field by itself"), Is.EqualTo(!isNeeded), desk.Told());
    }

    /// <summary>The press only brings the keyboard, and that is all there is to wait for.</summary>
    [Test, CancelAfter(30_000)]
    public async Task AfterAPressOnANumberField_TypingDoesNotWaitForMore()
    {
        using var desk = new Desk(_ => Plan($"{Press(Week)},{Type("27")},{Press("Save")}", done: true));
        _ = new FakeWeek(desk);

        await desk.Do("fill in week 27");

        Assert.That(desk.Input.TypedAt - desk.App.PressedAt[Week], Is.LessThan(800), desk.Told());
    }

    /// <summary>What was typed before into a number field says nothing about a key behind another step.</summary>
    [Test, CancelAfter(30_000)]
    public async Task AKeyBehindAnotherStepIsPressed()
    {
        using var desk = new Desk(_ => Plan($"{Press(Week)},{Type("27")},{Press(OfYear)},{Key("tab")},{Press("Save")}", done: true));
        _ = new FakeWeek(desk);

        await desk.Do("fill in week 27");

        Assert.That(desk.Input.Keys, Is.EqualTo(new[] { "tab" }), desk.Told());
    }

    /// <summary>The model has seen by then where the keyboard is, and means its key from there.</summary>
    [Test, CancelAfter(30_000)]
    public async Task AKeyThatBeginsAnAnswerIsPressed()
    {
        using var desk = new Desk(n => n switch { 1 => Plan($"{Press(Week)},{Type("27")}"), 2 => Plan(Key("tab")), _ => [new(0, Finished)] });
        _ = new FakeWeek(desk);

        await desk.Do("fill in week 27");

        Assert.That(desk.Input.Keys, Is.EqualTo(new[] { "tab" }), desk.Told());
    }

    /// <summary>With a key such as End the steps go into a number to write on. One that was left out has done nothing.</summary>
    [Test, CancelAfter(30_000)]
    public async Task BehindAKeyThatWasLeftOut_TheOldNumberGoesAsWell()
    {
        using var desk = new Desk(_ => Plan($"{Press("Hours")},{Type("12")},{Key("right")},{Type("30")},{Press("Save")}", done: true));
        desk.App.PageFrame = new RectD(0, 50, 1000, 700);
        desk.App.Set(Number("Hours", 100, 100, null, 22), Number("Minutes", 130, 100, "45", 22), Button("Save", 100, 200));
        string at = "";
        bool isAllMarked = false;
        void Enter(string name)
        {
            at = name;
            foreach (string each in new[] { "Hours", "Minutes" }) desk.App.Change(each, n => n with { IsFocused = n.Title == name });
            (desk.App.KeyboardTakes, desk.App.FocusFrame) = (true, desk.App.Controls.First(n => n.Title == name).Frame);
        }
        desk.App.WhenPressed = n => { if (n.Role == "Spinner") Enter(n.Title); };
        desk.Input.WhenKeys = k => isAllMarked = k == "ctrl+a";
        desk.Input.WhenTyped = t =>
        {
            desk.App.Change(at, n => n with { Value = isAllMarked ? t : n.Value + t });
            isAllMarked = false;
            if (at == "Hours") Enter("Minutes");
        };

        await desk.Do("at half past twelve");

        Assert.That(string.Join(':', desk.App.Controls.Take(2).Select(n => n.Value)), Is.EqualTo("12:30"), desk.Told());
        Assert.That(desk.App.Pressed, Does.Contain("Save"), desk.Told());
    }

    /// <summary>A code has a box for each digit, and the page goes on from one to the next.</summary>
    [TestCase("named")]
    [TestCase("pressed")]
    [TestCase("one by one")]
    [CancelAfter(30_000)]
    public async Task ACodeGoesIntoTheBoxesOfItsDigits(string how)
    {
        string steps = how switch
        {
            "named" => TypeInto("Digit 1", "4071"),
            "pressed" => $"{Press("Digit 1")},{Type("4071")}",
            _ => $"{Press("Digit 1")},{string.Join($",{Key("tab")},", "4071".Select(d => Type($"{d}")))}"
        };
        using var desk = new Desk(_ => Plan($"{steps},{Press("Save")}", done: true));
        desk.App.PageFrame = new RectD(0, 50, 1000, 700);
        desk.App.Set([.. Enumerable.Range(1, 4).Select(i => Number($"Digit {i}", 100 + 40 * i, 100, null, 30)), Button("Save", 100, 200)]);
        int at = 0;
        void Enter(int digit)
        {
            at = digit;
            for (int i = 1; i <= 4; i++) desk.App.Change($"Digit {i}", n => n with { IsFocused = n.Title == $"Digit {digit}" });
            (desk.App.KeyboardTakes, desk.App.FocusFrame) = (true, desk.App.Controls[digit - 1].Frame);
        }
        desk.App.WhenPressed = n => { if (n.Role == "Spinner") Enter(n.Title[^1] - '0'); };
        desk.Input.WhenKey = k => { if (k == "tab" && at is > 0 and < 4) Enter(at + 1); };
        desk.Input.WhenTyped = t =>
        {
            foreach (char digit in t)
            {
                desk.App.Change($"Digit {at}", n => n with { Value = $"{digit}" });
                if (at < 4) Enter(at + 1);
            }
        };

        await desk.Do("the code is 4071");

        Assert.That(string.Concat(desk.App.Controls.Take(4).Select(n => n.Value)), Is.EqualTo("4071"), desk.Told());
        Assert.That(desk.App.Pressed, Does.Contain("Save"), desk.Told());
    }

    [TestCase(Week, "July", $"'{Week}' shows '50'")]
    [TestCase(Week, "60", $"'{Week}' shows '06'", Description = "the 6 is a week, and the 0 went on to the year")]
    [CancelAfter(30_000)]
    public async Task WhatAWeekDoesNotTakeIsSaid(string box, string text, string says)
    {
        foreach (string step in new[] { TypeInto(box, text), SetTo(box, text), $"{Press(box)},{Type(text)}" })
        {
            using var desk = new Desk(n => n == 1 ? Plan($"{step},{Press("Save")}") : [new(0, Finished)]);
            _ = new FakeWeek(desk, "50/2025");

            await desk.Do("fill in when it is");

            Assert.That(desk.Model.Asked(2), Does.Contain($"typed '{text}', but {says}"), $"{step}\n{desk.Told()}");
            Assert.That(desk.App.Pressed, Does.Not.Contain("Save"));
        }
    }
}
