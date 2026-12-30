using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

// Steps that fill in a field: which one is meant, and whether it took what it was given.
public sealed partial class LoopTests
{
    /// <summary>A browser adds the hint under the words to the name of the field.</summary>
    [TestCase("""{"op":"ax_set_value","target":"Years of work","text":"12"}""")]
    [TestCase("""{"op":"type_text","target":"Years of work","text":"12"}""")]
    [TestCase("""{"op":"press","target":"Go on"},{"op":"ax_set_value","target":"Years of work","text":"12"}""", Description = "on a page that nobody has looked at")]
    [CancelAfter(30_000)]
    public async Task AValueIsForTheField_AndNotForTheWordsInFrontOfIt(string steps)
    {
        using var desk = new Desk(_ => Plan(steps, done: true));
        AXNodeSnapshot[] form = [Text("Years of work", 100, 100), Field("Years of work Leave out part-time jobs.", 100, 140, ""), Button("Next", 100, 220)];
        desk.App.Set(steps.Contains("Go on") ? [Button("Go on", 100, 300)] : form);
        desk.App.WhenPressed = n => { if (n.Title == "Go on") desk.App.Set(form); };
        desk.App.TakesValues = n => n.Role == "Edit";
        desk.Input.WhenTyped = t => desk.App.Change(form[1].Title, n => n with { Value = n.Value + t });

        await desk.Do("I have worked for 12 years");

        Assert.That(desk.App.Controls.Find(c => c.Role == "Edit")?.Value, Is.EqualTo("12"), desk.Told());
    }

    [Test, CancelAfter(30_000)]
    public async Task TextForAListDoesNotGoIntoTheFieldOfALongerName()
    {
        using var desk = new Desk(_ => Plan("""{"op":"type_text","target":"Country","text":"Norway"}""", done: true));
        desk.App.Set(Field("Country code", 100, 100, ""), new AXNodeSnapshot(0, "ComboBox", "Country", "", 100, 140, 200, 24, IsEnabled: true) { Key = "country" });
        desk.Input.WhenTyped = t => desk.App.Change("Country", n => n with { Value = t });

        await desk.Do("I live in Norway");

        Assert.That(desk.App.Pressed, Is.EqualTo(new[] { "Country" }), desk.Told());
    }

    // ---------------- whether it took the value ----------------

    /// <summary>The name of an empty field was taken for what is in it, and so for the new value.</summary>
    [TestCase(null)]
    [TestCase("")]
    [TestCase("Ada")]
    [CancelAfter(30_000)]
    public async Task ATextFieldThatOnlySaysYesIsTypedInto(string? old)
    {
        using var desk = new Desk(_ => Plan($$"""{"op":"ax_set_value","target":"First name","text":"Grace"},{{Press("Next")}}""", done: true));
        desk.App.Set(Field("First name", 100, 100, old), Button("Next", 100, 200));
        desk.App.OnlySaysYes = n => n.Role == "Edit";
        desk.Input.WhenTyped = t => desk.App.Change("First name", n => n with { Value = t });

        await desk.Do("the name is Grace");

        Assert.That(desk.App.Controls[0].Value, Is.EqualTo("Grace"), desk.Told());
        Assert.That(desk.App.Pressed, Does.Contain("Next"), desk.Told());
    }

    /// <summary>An app can take a moment to show it.</summary>
    [TestCase(null, 0)]
    [TestCase("", 0)]
    [TestCase("Ada", 0)]
    [TestCase("Ada", 50)]
    [CancelAfter(30_000)]
    public async Task ATextFieldThatTakesAValueIsNotTypedInto(string? old, int lateMs)
    {
        using var desk = new Desk(_ => Plan($$"""{"op":"ax_set_value","target":"First name","text":"Grace"},{{Press("Next")}}""", done: true));
        desk.App.Set(Field("First name", 100, 100, old), Button("Next", 100, 200));
        desk.App.TakesValues = n => n.Role == "Edit";
        if (lateMs > 0)
        {
            desk.App.WritesAs = _ => old!;
            desk.App.WhenPressed = n => { if (n.Title == "First name") desk.App.In(lateMs, () => desk.App.Change("First name", f => f with { Value = "Grace" })); };
        }

        await desk.Do("the name is Grace");

        Assert.That(desk.App.Controls[0].Value, Is.EqualTo("Grace"), desk.Told());
        Assert.That(desk.Input.TypedAt, Is.Zero, "there was nothing to type");
    }

    [Test, CancelAfter(30_000)]
    public async Task WhatIsSecretIsNotTypedASecondTime()
    {
        using var desk = new Desk(_ => Plan($$"""{"op":"ax_set_value","target":"{{SensitiveFields.Title}}","text":"1234"},{{Press("Next")}}""", done: true));
        desk.App.Set(Field(SensitiveFields.Title, 100, 100), Button("Next", 100, 200));
        desk.App.OnlySaysYes = n => n.Role == "Edit";

        await desk.Do("that is my number");

        Assert.That(desk.Input.TypedAt, Is.Zero, desk.Told());
        Assert.That(desk.App.Pressed, Does.Contain("Next"), desk.Told());
    }

    /// <summary>The list of a long form leaves out what its last fields hold. Asked alone, they tell it.</summary>
    [TestCase(true, true)]
    [TestCase(false, false, Description = "on some systems nothing can be asked alone, and there the yes has to do")]
    [CancelAfter(30_000)]
    public async Task WhatTheListLeavesOutIsAskedOfTheFieldItself(bool tellsAlone, bool isTyped)
    {
        using var desk = new Desk(_ => Plan($$"""{"op":"ax_set_value","target":"First name","text":"Grace"},{{Press("Next")}}""", done: true));
        desk.App.Set(Field("First name", 100, 100, "Ada"), Button("Next", 100, 200));
        desk.App.AsListed = n => n.Role == "Edit" ? n with { Value = null, IsValueLeftOut = true } : n;
        desk.App.TellsOneControl = tellsAlone;
        desk.App.OnlySaysYes = n => n.Role == "Edit";
        desk.Input.WhenTyped = t => desk.App.Change("First name", n => n with { Value = t });

        await desk.Do("the name is Grace");

        Assert.That(desk.App.Controls[0].Value, Is.EqualTo(isTyped ? "Grace" : "Ada"), desk.Told());
        Assert.That(desk.App.Pressed, Does.Contain("Next"), desk.Told());
    }

    /// <summary>A field that only looks empty in the list can hold a text, and that is not what the app has added to the new one.</summary>
    [TestCase("", false, new[] { "plan b" })]
    [TestCase("old", true, new string[0])]
    [CancelAfter(30_000)]
    public async Task WhatTheListLeavesOutIsNotTakenForEmpty(string before, bool isLeftOut, string[] kept)
    {
        using var desk = new Desk(n => n == 1 ? Plan("""{"op":"type_text","target":"Path","text":"plan b"}""") : [new(0, Finished)]);
        desk.App.Set(Field("Path", 100, 100, before));
        if (isLeftOut) desk.App.AsListed = n => n with { Value = null, IsValueLeftOut = true };
        desk.Input.WhenTyped = t => desk.App.In(20, () => desk.App.Change("Path", n => n with { Value = n.Value + t }));

        await desk.Do("that path please");

        Assert.That(desk.App.Kept, Is.EqualTo(kept), desk.Told());
    }

    // ---------------- emptying ----------------

    private const string Empty = """{"op":"ax_set_value","target":"Entry","text":""}""";

    /// <summary>A field called "Entry" that holds <paramref name="left"/> once all of it was marked and deleted, and a button.</summary>
    private static Desk DeskWithEntry(string role, string? old, string? left, string name = "Entry", string steps = Empty)
    {
        var desk = new Desk(n => n == 1 ? Plan($"{steps},{Press("Next")}") : [new(0, Finished)]);
        desk.App.Set(Button("Next", 100, 200), Field(name, 100, 100, old) with { Role = role });
        (desk.App.KeyboardTakes, desk.App.FocusFrame) = (true, new RectD(100, 100, 200, 24));
        bool isAllMarked = false;
        desk.Input.WhenKeys = k => isAllMarked = k == "ctrl+a";
        desk.Input.WhenKey = k => { if (k == "delete" && isAllMarked) desk.App.Change(name, n => n with { Value = left }); };
        return desk;
    }

    [TestCase("Edit", "Ada", "", "'Entry' is empty now")]
    [TestCase("Edit", "Ada", null, "'Entry' is empty now")]
    [TestCase("Spinner", "7", "", "'Entry' is empty now")]
    [TestCase("Spinner", "10", "0", "emptied 'Entry', which shows '0' now", Description = "a counter goes back to zero")]
    [TestCase("Edit", "Ada", "Your name", "emptied 'Entry', which shows 'Your name' now", Description = "an editor says what it is for")]
    [TestCase("Edit", "Ada", "Ada", "'Entry' still holds 'Ada'", Description = "it cannot be emptied")]
    [TestCase("Edit", "Ada and Grace", "and Grace", "'Entry' still holds 'and Grace'")]
    [TestCase("Spinner", "10", "1", "'Entry' still holds '1'")]
    [CancelAfter(30_000)]
    public async Task AFieldIsEmptied(string role, string old, string? left, string says)
    {
        using var desk = DeskWithEntry(role, old, left);

        await desk.Do("take that out");

        Assert.That((desk.Input.Hotkeys, desk.Input.Keys), Is.EqualTo((new[] { "ctrl+a" }, new[] { "delete" })), desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain(says), desk.Told());
        Assert.That(desk.App.Pressed.Contains("Next"), Is.EqualTo(!says.Contains("still")), desk.Told());
    }

    [Test, CancelAfter(30_000)]
    public async Task AFieldThatTakesAnEmptyTextNeedsNoKeys()
    {
        using var desk = DeskWithEntry("Edit", "Ada", "wrong");
        desk.App.TakesValues = _ => true;

        await desk.Do("take that out");

        Assert.That(desk.App.Controls[1].Value, Is.Empty, desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain("'Entry' is empty now"), desk.Told());
        Assert.That(desk.Input.Hotkeys, Is.Empty);
    }

    /// <summary>It told that the empty text was in, and the old one stayed there.</summary>
    [Test, CancelAfter(30_000)]
    public async Task AFieldThatOnlySaysYesToAnEmptyTextIsEmptied()
    {
        using var desk = DeskWithEntry("Edit", "Ada", "");
        desk.App.OnlySaysYes = _ => true;

        await desk.Do("take that out");

        Assert.That(desk.App.Controls[1].Value, Is.Empty, desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain("'Entry' is empty now"), desk.Told());
    }

    /// <summary>In a list of files the same keys would delete all of them.</summary>
    [TestCase(null, true, Description = "the app does not say where the keyboard is")]
    [TestCase(true, false, Description = "another field has it")]
    [CancelAfter(30_000)]
    public async Task OnlyInTheFieldItselfAnythingIsDeleted(bool? takes, bool isThere)
    {
        using var desk = DeskWithEntry("Edit", "Ada", "");
        desk.App.KeyboardTakes = takes;
        if (!isThere) desk.App.FocusFrame = new RectD(100, 400, 200, 24);

        await desk.Do("take that out");

        Assert.That((desk.Input.Hotkeys, desk.Input.Keys), Is.EqualTo((Array.Empty<string>(), Array.Empty<string>())), desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain("'Entry' did not get the keyboard, so nothing was deleted"), desk.Told());
    }

    /// <summary>For a field in a dialog, Windows gives the frame of the whole dialog.</summary>
    [Test, CancelAfter(30_000)]
    public async Task AFieldThatSaysThatItHasTheKeyboardIsEmptied()
    {
        using var desk = DeskWithEntry("Edit", "Ada", "");
        desk.App.FocusFrame = new RectD(50, 50, 600, 400);
        desk.App.WhenPressed = n => { if (n.Title == "Entry") desk.App.Change("Entry", f => f with { IsFocused = true }); };

        await desk.Do("take that out");

        Assert.That(desk.Model.Asked(2), Does.Contain("'Entry' is empty now"), desk.Told());
    }

    [Test, CancelAfter(30_000)]
    public async Task WhatIsSecretIsEmptiedAndNotRead()
    {
        using var desk = DeskWithEntry("Edit", null, null, SensitiveFields.Title, $$"""{"op":"ax_set_value","target":"{{SensitiveFields.Title}}","text":""}""");

        await desk.Do("take that out");

        Assert.That(desk.Input.Keys, Is.EqualTo(new[] { "delete" }), desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain($"emptied '{SensitiveFields.Title}'. What is in it now cannot be read"), desk.Told());
    }

    /// <summary>A step can come without its text by mistake.</summary>
    [Test, CancelAfter(30_000)]
    public async Task AStepWithoutATextEmptiesNothing()
    {
        using var desk = DeskWithEntry("Edit", "Ada", "", steps: """{"op":"ax_set_value","target":"Entry"}""");
        desk.App.TakesValues = _ => true;

        await desk.Do("fill that in");

        Assert.That(desk.App.Controls[1].Value, Is.EqualTo("Ada"), desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain("missing `text`"), desk.Told());
    }

    [TestCase(true)]
    [TestCase(false, Description = "the keyboard stays somewhere else")]
    [CancelAfter(30_000)]
    public async Task ACellIsEmptied(bool isThere)
    {
        using var desk = new Desk(n => n == 1 ? Plan("""{"op":"ax_set_value","target":"B8","text":""}""") : [new(0, Finished)]);
        desk.App.Set(Button("Sum", 100, 100));
        desk.App.Cells["B8"] = new AXNodeSnapshot(0, "Cell", "B8", "12", 300, 400, 80, 20, IsEnabled: true);
        desk.App.CellChosen = isThere;

        await desk.Do("take the number out of B8");

        Assert.That(desk.Input.Keys, Is.EqualTo(isThere ? new[] { "delete", "enter" } : []), desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain(isThere ? "emptied 'B8'" : "'B8' did not get the keyboard, so nothing was deleted"), desk.Told());
    }

    [TestCase("Arrival", true)]
    [TestCase("Departure", true)]
    [TestCase("Arrival", false, Description = "it does not get the keyboard")]
    [CancelAfter(30_000)]
    public async Task ADateIsEmptied(string field, bool isEmptied)
    {
        using var desk = new Desk(n => n == 1 ? Plan($$"""{"op":"ax_set_value","target":"{{field}}","text":""},{{Press("Search")}}""") : [new(0, Finished)]);
        var (arrival, departure) = ShowForm(desk);
        ((FakePageDate)arrival).Filled(5, 7, 2027);
        ((FakePageDate)departure).Filled(7, 5, 2027);
        if (!isEmptied) desk.App.Dates[field] = new FakeChromiumDate([Day, Month, Year], tellsWhole: true) { IsDeaf = true }.Filled(5, 7, 2027);

        await desk.Do("take the date out again");

        var date = desk.App.Dates[field];
        Assert.That(date.Holds, Is.EqualTo(isEmptied ? "" : "2027-07-05"), desk.Told());
        Assert.That(date.Keys, Is.EqualTo(isEmptied ? "[backspace][backspace][backspace]" : ""), desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain($"{field}\" {(isEmptied ? "is empty now" : "still holds 2027-07-05")}"), desk.Told());
        Assert.That(desk.App.Pressed.Contains("Search"), Is.EqualTo(isEmptied));
        Assert.That(desk.App.Dates[field == "Arrival" ? "Departure" : "Arrival"].Holds, Is.EqualTo("2027-07-05"));
    }
}
