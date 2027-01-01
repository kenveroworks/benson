using Benson.Core.Accessibility;
using Benson.Core.Security;
using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

/// <summary>Waiting ends on what is on screen: never before the control is there, and never long after.</summary>
public class ScreenWatchTests
{
    private JumpClock _clock = null!;
    private ScriptedApp _app = null!;

    [SetUp]
    public void SetUp()
    {
        _clock = new JumpClock();
        _app = new ScriptedApp(_clock);
        _app.Set(Button("New", 10, 10), Button("Open", 100, 10), Button("Print", 190, 10), Text("Ready", 10, 700));
    }

    private Task<FoundControl> Find(ScreenWatch w, string name, string? near = null, bool first = false, string? role = null) =>
        w.FindAsync(name, role, near, first, ScreenWatch.NameMs, null, CancellationToken.None);

    /// <summary>A step has just been taken, so the app may be at work.</summary>
    private ScreenWatch WatchAfterAPress()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Change);
        w.AfterInput();
        return w;
    }

    private async Task<long> Took(Func<Task> what)
    {
        long start = _clock.NowMs;
        await what();
        return _clock.NowMs - start;
    }

    // ---------------- a named control ----------------

    [Test]
    public async Task AControlThatIsThereIsPressedAtOnce()
    {
        var w = _app.Watch();
        FoundControl found = null!;
        long ms = await Took(async () => found = await Find(w, "Open", first: true));
        Assert.That(found.Node?.Title, Is.EqualTo("Open"));
        Assert.That(ms, Is.LessThan(60));
    }

    private static AXNodeSnapshot Tab(string name, int x = 300) => new(0, "TabItem", name, null, x, 40, 120, 24, IsEnabled: true) { Key = $"tab {x}" };

    /// <summary>The sign in front of a terminal's name turns while something runs in it, and the model was given that name cut off at its end.</summary>
    [TestCase("⠂ Fix the men…", '⠂', '⠐')]
    [TestCase("· Fix the men…", '·', '*')]
    [TestCase("· Fix the menu", '·', '*')]
    public async Task AControlWhoseNameChangesByItselfIsFound(string asked, char one, char other)
    {
        void Turn(int i) => _app.Set(Button("New", 10, 10), Tab($"{(i % 2 == 0 ? one : other)} Fix the menu"), Tab("Notes", 500));
        Turn(0);
        var w = _app.Watch();
        for (int i = 1; i < 60; i++) { int at = i; _app.In(i * 30, () => Turn(at)); }

        FoundControl found = null!;
        long ms = await Took(async () => found = await Find(w, asked, first: true));

        Assert.That(found.Node?.Key, Is.EqualTo("tab 300"), found.Problem);
        Assert.That(ms, Is.LessThan(500));
    }

    /// <summary>"Save!" is another control than "Save" where both are there.</summary>
    [Test]
    public async Task AControlWithOtherSignsIsOnlyMeantWhenItIsNotAnotherOne()
    {
        _app.Add(Button("Save", 300, 300), Button("Save!", 400, 300));
        var w = _app.Watch();
        Assert.That((await Find(w, "Save!", first: true)).Node?.X, Is.EqualTo(400));
        _app.Remove("Save!");
        _clock.Pass(300);
        Assert.That((await Find(w, "Save!", first: true)).Problem, Does.StartWith("no control named 'Save!' appeared"));
        w = _app.Watch();
        Assert.That((await Find(w, "Save!", first: true)).Node?.X, Is.EqualTo(300), "the model has not seen another one now");
        // The very name goes first, also where one has to scroll to it.
        _app.Below.Add(Button("Save!", 300, 1500));
        w = _app.Watch();
        Assert.That((await Find(w, "Save!", first: true)).Node?.Title, Is.EqualTo("Save!"));
        Assert.That(_app.Scrolled, Is.EqualTo(new[] { "Save!" }));
    }

    [Test]
    public async Task TwoThatBeginWithACutNameAreAChoiceForTheModel()
    {
        _app.Add(Tab("⠐ Fix the menu"), Tab("Fix the mentions", 500));
        var found = await Find(_app.Watch(), "⠂ Fix the men…", first: true);
        Assert.That(found.Problem, Is.EqualTo("2 controls match '⠂ Fix the men…': '⠐ Fix the menu', 'Fix the mentions'. Nothing was pressed: use the full name or the id, or add `near`"));
        Assert.That((await Find(_app.Watch(), "⠂ Fix the men…")).Problem, Does.StartWith("no control named"), "in a later step the whole name may still come");
    }

    /// <summary>
    /// A page of a dialog as LibreOffice brings it: first a button that is called after the colour it shows, then the words
    /// around it, and only then the button by the name that stands beside it.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task WordsBesideAControlAreNotPressedInItsPlace(bool isListedBefore)
    {
        var button = Button("Automatic", 400, 200) with { Key = "colour", InPopup = true, Value = "off" };
        var tab = new AXNodeSnapshot(0, "TabItem", "Effects", null, 300, 100, 80, 24, IsEnabled: true) { Key = "tab", InPopup = true };
        AXNodeSnapshot[] words = [Text("Line Color", 300, 160) with { InPopup = true }, Text("Line color:", 300, 200) with { InPopup = true }];
        AXNodeSnapshot[] before = isListedBefore ? [tab, button] : [tab];
        _app.Set(before);
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        w.AfterInput();
        _app.In(60, () => _app.Set([.. before, .. words]));
        _app.In(320, () => _app.Set([tab, button with { Role = "MenuButton", Title = "Line color:", Value = "Automatic" }, .. words]));

        var found = await Find(w, "Line color:");

        Assert.That((found.Node?.Key, found.Node?.Role), Is.EqualTo(("colour", "MenuButton")), found.Problem);
    }

    [TestCase(false, 900)]
    [TestCase(true, 400)]
    public async Task WordsThatAreAllThereIsArePressedAfterAll(bool isOnAPage, int withinMs)
    {
        if (isOnAPage) _app.PageFrame = new RectD(0, 80, 1000, 700);
        var w = WatchAfterAPress();
        _app.In(60, () => _app.Add(Text("Holiday pictures", 300, 200) with { InPopup = true }));
        FoundControl found = null!;
        long ms = await Took(async () => found = await Find(w, "Holiday pictures"));
        Assert.That(found.Node?.Title, Is.EqualTo("Holiday pictures"), found.Problem);
        Assert.That(ms, Is.LessThan(withinMs));
    }

    /// <summary>More controls than fit in the model's list, and one name that is there twice.</summary>
    private void SetMany(string name, int first, int second)
    {
        _app.Set([.. Enumerable.Range(0, ControlList.Lines + 40).Select(i => Button(i == first || i == second ? name : $"Tool {i}", 10 + i % 20 * 45, 10 + i / 20 * 30))]);
    }

    [Test]
    public async Task OfTwoWithOneNameTheOneInTheListIsMeant()
    {
        SetMany("Underline", 5, ControlList.Lines + 10);
        Assert.That((await Find(_app.Watch(), "Underline", first: true)).Node?.Y, Is.EqualTo(10));
        SetMany("Underline", 5, 50);
        Assert.That((await Find(_app.Watch(), "Underline", first: true)).Problem, Does.StartWith("2 controls are called 'Underline'"), "both are in it");
        SetMany("Underline", ControlList.Lines + 5, ControlList.Lines + 10);
        Assert.That((await Find(_app.Watch(), "Underline", first: true)).Problem, Does.StartWith("2 controls are called 'Underline'"), "neither is in it");
    }

    [Test]
    public async Task AControlThatTheModelOnlyHasTheNameOfIsPressedLikeAnyOther()
    {
        SetMany("Font Color", ControlList.Lines + 10, -1);
        FoundControl found = null!;
        Assert.That(await Took(async () => found = await Find(_app.Watch(), "Font Color", first: true)), Is.LessThan(60));
        Assert.That(found.Node?.Title, Is.EqualTo("Font Color"));
    }

    [Test]
    public async Task AControlThatComesLaterIsWaitedForAndNoLonger()
    {
        var w = WatchAfterAPress();
        _app.In(300, () => _app.Add(Text("Preparing", 300, 160)));
        _app.In(700, () => _app.Add(Button("Export", 300, 200)));
        FoundControl found = null!;
        long ms = await Took(async () => found = await Find(w, "Export"));
        Assert.That(found.Node?.Title, Is.EqualTo("Export"));
        Assert.That(ms, Is.InRange(700, 900));
    }

    [Test]
    public async Task WhenNothingMovesAnyMore_AControlThatIsNotThereIsGivenUp()
    {
        var w = WatchAfterAPress();
        _app.In(200, () => _app.Add(Text("All your files", 300, 160)));
        FoundControl found = null!;
        Assert.That(await Took(async () => found = await Find(w, "Export")), Is.InRange(650, 900));
        Assert.That(found.Node, Is.Null);
        Assert.That(found.MayStillCome, Is.True);

        Assert.That(w.HasCome(_app.CaptureFrontmostSnapshot(120)), Is.False);
        _app.Add(Button("Export", 300, 200, enabled: false));
        Assert.That(w.HasCome(_app.CaptureFrontmostSnapshot(120)), Is.False, "greyed out, it is not there yet");
        _app.Change("Export", c => c with { IsEnabled = true });
        Assert.That(w.HasCome(_app.CaptureFrontmostSnapshot(120)), Is.True);
        w.BeforeInput(Expected.Change);
        Assert.That(w.HasCome(_app.CaptureFrontmostSnapshot(120)), Is.False, "another step was taken, so nobody waits for it any more");
    }

    [Test]
    public async Task WhileSomethingTurns_TheAppIsAtWork_AndTheControlIsWaitedFor()
    {
        var w = WatchAfterAPress();
        for (int i = 1; i < 40; i++) { int n = i; _app.In(40 + i * 40, () => _app.Picture = n % 4); }
        _app.In(1700, () => _app.Add(Button("Export", 300, 200)));
        Assert.That((await Find(w, "Export")).Node?.Title, Is.EqualTo("Export"));
    }

    [Test]
    public async Task AVideoThatWasPlayingAlreadySaysNothingAboutTheApp()
    {
        for (int i = 1; i < 200; i++) { int n = i; _app.At(i * 40, () => _app.Picture = n % 4); }
        var w = WatchAfterAPress();
        await w.SettleAsync(CancellationToken.None);
        w.BeforeInput(Expected.Change);
        w.AfterInput();
        FoundControl found = null!;
        Assert.That(await Took(async () => found = await Find(w, "Export")), Is.LessThan(900));
        Assert.That(found.MayStillCome, Is.True);
    }

    [Test]
    public async Task OfSeveralWithOneName_TheOneInFrontIsMeant()
    {
        _app.PageFrame = new RectD(0, 80, 1000, 700);
        _app.Add(Button("Close", 960, 10), Button("Close", 400, 40));
        var w = _app.Watch();
        Assert.That((await Find(w, "Close")).Problem, Does.StartWith("2 controls are called 'Close'"), "the window or the tab");

        _app.Add(Button("Close", 900, 100));
        Assert.That((await Find(w, "Close")).Node?.Y, Is.EqualTo(100), "the one on the page");

        _app.Add(Button("Close", 700, 300));
        w = _app.Watch();
        Assert.That((await Find(w, "Close")).Node, Is.Null, "two on the page");
        _app.Dialogs.Add(new OpenDialog("Sizes", new RectD(300, 280, 500, 300)));
        Assert.That((await Find(w, "Close")).Node?.Y, Is.EqualTo(300), "the one in the dialog");
        Assert.That((await Find(w, "Close", near: "Prices")).Node, Is.Null, "a place that is not there chooses nothing");
    }

    [Test]
    public async Task OfSeveralWithOneName_TheOneThatHasJustComeIsMeant()
    {
        for (int i = 0; i < 3; i++) _app.Add(Button("Reply", 600, 100 + i * 60));
        var w = WatchAfterAPress();
        _app.In(100, () => _app.Add(Button("Reply", 600, 180)));
        await w.EffectAsync(null, CancellationToken.None);
        Assert.That((await Find(w, "Reply")).Node?.Y, Is.EqualTo(180));
    }

    [Test]
    public async Task AnOptionOfAListThatHasJustOpenedMayBeCalledSomethingLonger()
    {
        _app.Add(Button("4 stars", 500, 500));
        var w = WatchAfterAPress();
        for (int i = 1; i < 6; i++) _app.Add(Button($"{i} guests", 300, 100 + i * 24) with { InPopup = true });
        Assert.That((await Find(w, "4")).Node?.Title, Is.EqualTo("4 guests"));
        Assert.That((await Find(w, "guests")).Node, Is.Null);
    }

    [Test]
    public async Task InADialogThatHasJustOpenedAFieldIsMeantAndNotTheWordsInFrontOfIt()
    {
        var w = WatchAfterAPress();
        _app.Add(Text("Width:", 300, 100) with { InPopup = true }, Field("Width:", 360, 100) with { InPopup = true }, Button("Width:", 600, 100) with { InPopup = true });
        Assert.That((await Find(w, "Width", role: TargetResolver.RoleWithValue)).Node?.Role, Is.EqualTo("Edit"));
        Assert.That((await Find(w, "Width", role: "button")).Node?.Role, Is.EqualTo("Button"));
        Assert.That((await Find(w, "Width")).Node, Is.Null, "a field and a button of one name are a choice");
    }

    [Test]
    public async Task InADialogThatHasJustOpenedAValueIsForTheFieldThatTheWordsBelongTo()
    {
        var w = WatchAfterAPress();
        _app.Add(Text("Width:", 300, 100) with { InPopup = true }, Field("Width: in centimetres, up to 40", 360, 100) with { InPopup = true });
        Assert.That((await Find(w, "Width", role: TargetResolver.RoleWithValue)).Node?.Role, Is.EqualTo("Edit"));
        Assert.That((await Find(w, "Width", role: "field")).Node?.Role, Is.EqualTo("Edit"), "text is typed into it as well");
        Assert.That((await Find(w, "Width")).Node?.Role, Is.EqualTo("Text"), "only a value cannot be meant for the words");
    }

    [Test]
    public async Task WhatAMenuOffersIsMeantBeforeThePageBehindIt()
    {
        _app.Add(Text("12", 500, 500), Button("Month", 300, 80));
        var w = WatchAfterAPress();
        _app.In(180, () => { for (int i = 10; i < 15; i++) _app.Add(Button($"January {i}", 300, 100 + i * 24) with { InPopup = true }); });
        Assert.That((await Find(w, "12")).Node?.Title, Is.EqualTo("January 12"), "the page has a 12 as well, but the list was just opened for this");
    }

    [Test]
    public async Task WhatComesUpWhileTypingIsNotMeant()
    {
        _app.Add(Button("Search", 500, 40), Field("Find", 100, 40) with { Role = "ComboBox" });
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes.First(n => n.Title == "Find"));
        w.AfterInput();
        _app.Add(Button("Search engines", 100, 70) with { InPopup = true }, Button("Search party", 100, 94) with { InPopup = true });
        Assert.That((await Find(w, "Search")).Node?.Title, Is.EqualTo("Search"));
    }

    [Test]
    public async Task ALongerNameIsTakenOnlyOnceTheVeryNameCanNoLongerCome()
    {
        var w = WatchAfterAPress();
        _app.In(60, () => _app.Add(Button("Bold italic", 300, 100)));
        _app.In(170, () => _app.Add(Button("Bold", 300, 130)));
        Assert.That((await Find(w, "Bold", first: true)).Node?.Title, Is.EqualTo("Bold"), "the user said \"bold\", so a longer name would do as well");
    }

    [Test]
    public async Task AWordAtTheEndOfAnOptionIsNotThatOption()
    {
        var w = WatchAfterAPress();
        _app.Add(Button("Turn off sound", 300, 100) with { InPopup = true }, Button("Turn off lights", 300, 124) with { InPopup = true });
        Assert.That((await Find(w, "Sound")).Node, Is.Null, "that would do the opposite");
    }

    [Test]
    public async Task PlainTextOfTheNameIsPressedOnlyWhenNothingBetterComes()
    {
        _app.Add(Text("Taxes", 100, 300));
        var w = WatchAfterAPress();
        _app.In(90, () => _app.Add(Text("Move to", 400, 200)));
        _app.In(150, () => _app.Add(Button("Taxes", 400, 240), Button("Travel", 400, 270)));
        Assert.That((await Find(w, "Taxes")).Node?.Role, Is.EqualTo("Button"));

        _app.Remove("Taxes");
        _app.Add(Text("Taxes", 100, 300));
        w = WatchAfterAPress();
        FoundControl found = null!;
        Assert.That(await Took(async () => found = await Find(w, "Taxes")), Is.LessThan(ScreenWatch.NoChangeMs + 250), "text that can be clicked, as in a list of folders");
        Assert.That(found.Node?.Role, Is.EqualTo("Text"));
    }

    [Test]
    public async Task WhatHasJustComeMayBeCalledSomethingLonger_WhatWasThereMayNot()
    {
        _app.Add(Button("Options for Rome, Italy", 700, 100));
        var w = WatchAfterAPress();
        _app.In(120, () => _app.Add(Button("Options for Oslo, Norway", 700, 140)));
        Assert.That((await Find(w, "Options for Oslo")).Node?.Title, Is.EqualTo("Options for Oslo, Norway"));
        Assert.That((await Find(w, "Options for Rome")).Node, Is.Null, "the model had that name in front of it and chose another one");
    }

    [Test]
    public async Task WordsInsideAControlMeanThatControl()
    {
        var list = Button("Date", 300, 100, 160, 30) with { Role = "ComboBox", Value = "Choose a date" };
        _app.Add(list, Text("Choose a date", 310, 106), Button("Row of a table", 300, 200, 400, 30) with { Role = "ListItem" }, Text("Anna", 310, 206));
        var w = WatchAfterAPress();
        Assert.That((await Find(w, "Choose a date")).Node?.Role, Is.EqualTo("ComboBox"));
        Assert.That((await Find(w, "Anna")).Node?.Role, Is.EqualTo("Text"), "a row holds more than one thing");
    }

    [Test]
    public async Task AControlThatSlidesInIsPressedOnlyOnceItStands()
    {
        var w = WatchAfterAPress();
        for (int i = 0; i <= 10; i++)
        {
            int y = 400 - i * 20;
            _app.In(100 + i * 30, () => { _app.Controls.RemoveAll(c => c.Title == "Export"); _app.Add(Button("Export", 300, y) with { Key = "slides" }); });
        }
        var found = await Find(w, "Export");
        Assert.That(found.Node?.Y, Is.EqualTo(200));
    }

    [Test]
    public async Task AGreyedOutControlIsWaitedForAndNothingElseTakesItsPlace()
    {
        _app.Add(Button("Continue", 300, 200, enabled: false), Button("Continue as guest", 300, 240));
        var w = WatchAfterAPress();
        _app.In(400, () => _app.Change("Continue", c => c with { IsEnabled = true }));
        Assert.That((await Find(w, "Continue", first: true)).Node?.Title, Is.EqualTo("Continue"));

        _app.Change("Continue", c => c with { IsEnabled = false });
        _clock.Pass(200);
        var never = await Find(w, "Continue", first: true);
        Assert.That(never.Node, Is.Null);
        Assert.That(never.Problem, Does.Contain("greyed out"));
        Assert.That(never.NotThere, Is.False);
    }

    [Test]
    public async Task ANameThatOnlyContainsTheWordIsNotPressedButTold()
    {
        _app.Add(Button("Don't save", 300, 200), Button("Save as template", 300, 240));
        var found = await Find(_app.Watch(), "Save");
        Assert.That(found.Node, Is.Null);
        Assert.That(found.NotThere, Is.True);
        Assert.That(found.Problem, Does.Contain("Don't save").And.Contain("Save as template"));
    }

    [Test]
    public async Task OfSeveralWithOneNameNothingIsPressedUnlessNearChooses()
    {
        _app.Add(Text("Garden order", 20, 200), Button("Edit", 700, 198), Text("Office order", 20, 240), Button("Edit", 700, 238));
        var w = _app.Watch();
        FoundControl many = null!;
        Assert.That(await Took(async () => many = await Find(w, "Edit")), Is.LessThan(250), "a choice for the model is handed back soon");
        Assert.That(many.Node, Is.Null);
        Assert.That(many.Problem, Does.StartWith("2 controls are called 'Edit'"));
        Assert.That((await Find(w, "Edit", near: "Office order")).Node?.Y, Is.EqualTo(238));
        Assert.That((await Find(w, "Edit", near: "Kitchen order")).Node, Is.Null, "words that are not on screen choose nothing");
    }

    [Test]
    public async Task ADoubleThatIsGoneAMomentLaterIsNoChoice()
    {
        _app.Add(Button("Export", 300, 200), Button("Export", 300, 500));
        var w = _app.Watch();
        _app.In(50, () => _app.Controls.RemoveAll(c => c.Title == "Export" && c.Y == 500));
        Assert.That((await Find(w, "Export")).Node?.Y, Is.EqualTo(200));
    }

    [Test]
    public async Task AControlFurtherDownIsScrolledTo()
    {
        _app.Below.Add(Button("Close account", 40, 2400));
        var found = await Find(_app.Watch(), "Close account");
        Assert.That(_app.Scrolled, Is.EqualTo(new[] { "Close account" }));
        Assert.That(found.Node?.Y, Is.EqualTo(300));
    }

    [Test]
    public async Task AControlFurtherUpIsScrolledToAsWell()
    {
        _app.Below.AddRange([Button("Help", 40, 2400), Button("Filters", 40, -900) with { IsAbove = true }]);
        var w = _app.Watch();
        Assert.That((await Find(w, "Filters")).Node?.Y, Is.EqualTo(300));
        Assert.That(_app.Scrolled, Is.EqualTo(new[] { "Filters" }));
    }

    [Test]
    public async Task WhatTheAppDoesNotListIsLookedForInThePicture()
    {
        var w = _app.Watch();
        var drawn = new OcrHit("Start", new PointD(500, 500), new RectD(480, 490, 40, 20), 0.9f);
        var found = await w.FindAsync("Start", null, null, orLonger: true, ScreenWatch.NameMs, _ => Task.FromResult<OcrHit?>(drawn), CancellationToken.None);
        Assert.That(found.InPicture, Is.EqualTo(drawn));
    }

    [TestCase(true, 260)]
    [TestCase(false, 500)]
    public async Task ANameInTheOpenDialogComesBeforeTheSameNameBehindIt(bool isOpen, int y)
    {
        _app.Set(Button("Taxes", 40, 500), Text("\U0001F4C1 Work", 320, 230), Text("\U0001F4C1 Taxes", 320, 260));
        if (isOpen) _app.Dialogs.Add(new OpenDialog("Move to", new RectD(300, 200, 300, 200)));
        var w = _app.Watch();
        Assert.That((await w.FindAsync("Taxes", null, null, orLonger: true, ScreenWatch.NameMs, null, CancellationToken.None)).Node?.Y, Is.EqualTo(y));
    }

    /// <summary>A page draws its panel anew after a choice in it. For a moment only the window's own "Close" is left.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public async Task WhileThePanelIsDrawnAnewItsCloseIsNotTheOneOfTheWindow(bool comesBack)
    {
        _app.PageFrame = new RectD(0, 80, 1000, 700);
        _app.Set(Button("Close", 960, 10, 40), Button("Close", 900, 300));
        var w = _app.Watch();
        w.BeforeInput(Expected.Change);
        _app.Set(Button("Close", 960, 10, 40));
        if (comesBack) _app.In(400, () => _app.Add(Button("Close", 890, 310)));
        w.AfterInput();
        await w.EffectAsync(null, CancellationToken.None);
        var found = await Find(w, "Close");
        Assert.That(found.Node?.X, Is.EqualTo(comesBack ? 890 : null));
    }

    [Test]
    public async Task AWordForTheListThatJustOpenedIsNotTakenFromElsewhereInThePicture()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Change);
        _app.In(120, () => _app.Controls.Add(Button("Priya", 900, 300) with { Role = "MenuItem", InPopup = true }));
        w.AfterInput();
        var elsewhere = new OcrHit("Priya", new PointD(470, 237), new RectD(450, 230, 40, 14), 0.9f);
        var found = await w.FindAsync("Priya", null, null, orLonger: true, ScreenWatch.NameMs, _ => Task.FromResult<OcrHit?>(elsewhere), CancellationToken.None);
        Assert.That((found.InPicture, found.Node?.X), Is.EqualTo(((OcrHit?)null, (int?)900)));
    }

    [Test]
    public async Task AnEngineThatCannotTellOneControlReadsTheListAgain()
    {
        _app.TellsOneControl = false;
        var w = WatchAfterAPress();
        _app.In(300, () => _app.Add(Button("Export", 300, 200)));
        Assert.That((await Find(w, "Export")).Node?.Title, Is.EqualTo("Export"));
    }

    [Test]
    public async Task PausingEndsEveryWait()
    {
        bool paused = false;
        var w = _app.Watch(() => paused);
        w.BeforeInput(Expected.Change);
        _app.In(200, () => paused = true);
        long ms = await Took(async () => await Find(w, "Export"));
        Assert.That(ms, Is.InRange(200, 350));
    }

    // ---------------- a control the model saw ----------------

    [Test]
    public async Task AControlThatMovedIsFollowed()
    {
        var w = _app.Watch();
        _app.Change("Open", c => c with { Y = 60 });
        Assert.That((await w.FollowAsync(w.Seen.Nodes[1], CancellationToken.None)).Node?.Y, Is.EqualTo(60));
    }

    [Test]
    public async Task AControlThatIsGoneIsNotReplacedByItsNeighbour()
    {
        var w = _app.Watch();
        _app.Remove("Open");
        _app.Add(Button("Delete", 100, 10));
        var found = await w.FollowAsync(w.Seen.Nodes[1], CancellationToken.None);
        Assert.That(found.Node, Is.Null);
        Assert.That(found.Problem, Is.EqualTo("'Open' is gone"));
    }

    [Test]
    public async Task AControlWhoseSignHasTurnedIsFollowed()
    {
        _app.Add(Tab("· Fix the menu"), Button("Save", 300, 300), Button("Save!", 400, 300));
        var w = _app.Watch();
        var tab = w.Seen.Nodes.First(n => n.Title == "· Fix the menu");
        var save = w.Seen.Nodes.First(n => n.Title == "Save!");
        _app.Change("· Fix the menu", c => c with { Title = "* Fix the menu" });
        Assert.That((await w.FollowAsync(tab, CancellationToken.None)).Node?.Title, Is.EqualTo("* Fix the menu"));
        _app.Change("* Fix the menu", c => c with { Key = "drawn anew" });
        Assert.That((await w.FollowAsync(tab, CancellationToken.None)).Node?.Key, Is.EqualTo("drawn anew"));
        _app.Remove("Save!");
        Assert.That((await w.FollowAsync(save, CancellationToken.None)).Problem, Is.EqualTo("'Save!' is gone"), "the one beside it was there before");
    }

    [Test]
    public async Task WhatStandsInItsPlaceIsTheSameToAPersonWhenItIsCalledTheSame()
    {
        _app.Add(Button("Beach", 300, 300, 120, 90), Field("Message design", 300, 600));
        var w = _app.Watch();
        var photo = w.Seen.Nodes.First(n => n.Title == "Beach");
        var message = w.Seen.Nodes.First(n => n.Title == "Message design");
        w.BeforeInput(Expected.Change);
        w.AfterInput();
        // The gallery now lets photos be ticked, and another conversation is open.
        _app.Remove("Beach");
        _app.Add(Box("Beach", 300, 300) with { W = 120, H = 90 });
        _app.Change("Message design", _ => Field("Message general", 300, 600));
        Assert.That((await w.FollowAsync(photo, CancellationToken.None)).Node?.Role, Is.EqualTo("CheckBox"));
        Assert.That((await w.FollowAsync(message, CancellationToken.None)).Node?.Title, Is.EqualTo("Message general"));

        _app.Add(Button("Archive", 700, 300));
        w = _app.Watch();
        var archive = w.Seen.Nodes.First(n => n.Title == "Archive");
        _app.Change("Archive", _ => Button("Delete", 700, 300));
        Assert.That((await w.FollowAsync(archive, CancellationToken.None)).Node, Is.Null, "another button in the same place is another button");
    }

    [Test]
    public async Task TheThirdOfFiveStaysTheThirdWhenThePageDrawsThemAnew()
    {
        for (int i = 0; i < 5; i++) _app.Add(Button("Add", 600, 100 + i * 40));
        var w = _app.Watch();
        var third = w.Seen.Nodes.Where(n => n.Title == "Add").ElementAt(2);
        _app.Controls.RemoveAll(c => c.Title == "Add");
        for (int i = 0; i < 5; i++) _app.Add(Button("Add", 600, 130 + i * 40) with { Key = $"new {i}" });
        Assert.That((await w.FollowAsync(third, CancellationToken.None)).Node?.Y, Is.EqualTo(210));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task WhileAPanelIsDrawnAnewItsCloseIsNotTheOneOfTheWindow(bool comesBack)
    {
        _app.Add(Button("Close", 1200, 10) with { Key = "window" }, Button("Close", 900, 300) with { Key = "panel" });
        var w = _app.Watch();
        var close = w.Seen.Nodes.First(n => n.Key == "panel");
        w.BeforeInput(Expected.Change);
        w.AfterInput();
        _app.Controls.RemoveAll(c => c.Key == "panel");
        if (comesBack) _app.In(150, () => _app.Add(Button("Close", 900, 320) with { Key = "panel drawn anew" }));
        var found = await w.FollowAsync(close, CancellationToken.None);
        Assert.That(found.Node?.Key, Is.EqualTo(comesBack ? "panel drawn anew" : null));
        Assert.That(found.Problem, Is.EqualTo(comesBack ? null : "'Close' is gone"));
    }

    [Test]
    public async Task APointGoesWithTheControlItWasOn()
    {
        var w = _app.Watch();
        _app.Change("Open", c => c with { Y = 60 });
        var (at, control, _) = await w.FollowPointAsync(new PointD(110, 20), firstStep: true, CancellationToken.None);
        Assert.That(at, Is.EqualTo(new PointD(110, 70)));
        Assert.That(control?.Title, Is.EqualTo("Open"));

        _app.Remove("Open");
        var gone = await w.FollowPointAsync(new PointD(110, 20), firstStep: true, CancellationToken.None);
        Assert.That(gone.At, Is.Null);
        Assert.That(gone.Problem, Does.Contain("no longer on screen"));
    }

    [TestCase("", true, TestName = "APointInADialogThatHasBeenClosedIsForWhatLayBehind")]
    [TestCase("Line style", false, TestName = "WhatWasInADialogThatHasBeenClosedIsNoLongerThere")]
    public async Task APointInAClosedDialog(string words, bool isForWhatLayBehind)
    {
        var title = Field("Title", 260, 290, "Our plan");
        _app.Set(title, Button("OK", 500, 400) with { InPopup = true }, new AXNodeSnapshot(0, "ComboBox", "Line style", null, 300, 300, 120, 24, IsEnabled: true) { Key = "style", InPopup = true });
        _app.Dialogs.Add(new OpenDialog("Lines", new RectD(250, 250, 400, 200)));
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes.First(n => n.Title == "OK"));
        w.AfterInput();
        _app.Dialogs.Clear();
        _app.Set(title);

        var (at, control, problem) = await w.FollowPointAsync(new PointD(310, 310), firstStep: false, CancellationToken.None, words);

        if (isForWhatLayBehind) Assert.That((at, control?.Title, problem), Is.EqualTo(((PointD?)new PointD(310, 310), "Title", (string?)null)));
        else Assert.That((at, problem), Is.EqualTo(((PointD?)null, "what was at that spot ('Line style') is no longer on screen")));
    }

    /// <summary>
    /// A press has opened something over a control, and the next step of the same reply gives a point there. In a list or a
    /// palette that is what the model meant. With a dialog it did not reckon, unless it names what is in it.
    /// </summary>
    [TestCase(false, "", "Red")]
    [TestCase(false, "Choose Red", "Red")]
    [TestCase(false, "Line style", "Line style")]
    [TestCase(true, "", "Line style")]
    [TestCase(true, "Red", "Red")]
    public async Task APointWhereThePressBeforeHasOpenedSomething(bool isDialog, string words, string meant)
    {
        var style = new AXNodeSnapshot(0, "ComboBox", "Line style", null, 300, 300, 120, 24, IsEnabled: true) { Key = "style" };
        var colour = Button("Colour", 300, 260);
        _app.Set(colour, style);
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes.First(n => n.Title == "Colour"));
        w.AfterInput();
        _app.In(100, () =>
        {
            _app.Set(colour, style with { IsCovered = true }, new AXNodeSnapshot(0, "ListItem", "Red", null, 300, 300, 20, 20, IsEnabled: true) { Key = "red", InPopup = true });
            if (isDialog) _app.Dialogs.Add(new OpenDialog("Colours", new RectD(290, 290, 200, 200)));
        });
        await w.EffectAsync(null, CancellationToken.None);

        var (at, control, problem) = await w.FollowPointAsync(new PointD(310, 310), firstStep: false, CancellationToken.None, words);

        Assert.That((at, control?.Title, problem), Is.EqualTo(((PointD?)new PointD(310, 310), meant, (string?)null)));
    }

    /// <summary>
    /// The window for picking a colour was open over "Character", and a click meant for its OK went to the OK behind it. The
    /// app did that, and crashed as soon as the window on top was closed.
    /// </summary>
    [TestCase(null, "'OK' is behind 'Pick a Color', which has to be closed first")]
    [TestCase(150, null)]
    public async Task WhatIsBehindADialogThatBlocksWaitsUntilItIsClosed(int? closesAfter, string? told)
    {
        var ok = Button("OK", 300, 300) with { InPopup = true, Key = "behind" };
        _app.Dialogs.Add(new OpenDialog("Character", new RectD(200, 200, 300, 200)));
        _app.Set(ok, Button("Help", 400, 300) with { InPopup = true });
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, _app.Controls[1]);
        w.AfterInput();
        _app.Dialogs.Add(new OpenDialog("Pick a Color", new RectD(250, 250, 200, 200)) { Blocks = true });
        _app.Set(ok with { Behind = "Pick a Color", IsCovered = true }, Button("Help", 400, 300) with { InPopup = true, Behind = "Pick a Color" }, Button("OK", 310, 420) with { InPopup = true, Key = "on top" });
        await w.EffectAsync(null, CancellationToken.None);

        var found = await w.FindAsync("OK", null, null, orLonger: false, 1000, null, CancellationToken.None);
        Assert.That((found.Node?.Key, found.Problem), Is.EqualTo(("on top", (string?)null)));
        if (closesAfter is { } ms) _app.In(ms, () =>
        {
            _app.Dialogs.RemoveAt(1);
            _app.Set(ok, Button("Help", 400, 300) with { InPopup = true });
        });
        var (_, control, problem) = await w.FollowPointAsync(new PointD(340, 312), firstStep: false, CancellationToken.None);
        Assert.That((control?.Key, problem), Is.EqualTo((told is null ? "behind" : null, told)));
        if (told is not null) Assert.That((await w.FindAsync("Help", null, null, orLonger: false, 1000, null, CancellationToken.None)).Problem, Does.Contain("behind 'Pick a Color'"));
    }

    /// <summary>
    /// "Character…" asks for a dialog, so the points that come after it in the same reply are for what is in there, and not
    /// for the slide behind it.
    /// </summary>
    [Test]
    public async Task PointsAfterACommandThatAsksForMoreAreForItsDialog()
    {
        var slide = Field("Slide 1", 100, 100) with { W = 300, H = 300 };
        var dialog = new OpenDialog("Character", new RectD(200, 200, 300, 200));
        _app.Set(slide);
        var w = _app.Watch();
        w.BeforeInput(Expected.Change);
        w.AfterInput();
        w.AsksInDialog();
        _app.In(100, () =>
        {
            _app.Dialogs.Add(dialog);
            _app.Set(slide with { IsCovered = true }, Button("Font Effects", 220, 220) with { InPopup = true }, Button("Colour", 220, 300) with { InPopup = true });
        });
        await w.EffectAsync(null, CancellationToken.None);
        async Task<string?> At(double x, double y) => (await w.FollowPointAsync(new PointD(x, y), firstStep: false, CancellationToken.None)).Control?.Title;

        Assert.That(await At(230, 230), Is.EqualTo("Font Effects"));
        w.BeforeInput(Expected.Change, _app.Controls[1]);
        w.AfterInput();
        Assert.That(await At(230, 310), Is.EqualTo("Colour"), "it is still the same dialog");

        w.BeforeInput(Expected.Change, _app.Controls[2]);
        w.AfterInput();
        _app.Dialogs.Clear();
        _app.Set(slide);
        Assert.That(await At(230, 230), Is.EqualTo("Slide 1"), "it has closed");

        w.BeforeInput(Expected.Change, _app.Controls[0]);
        w.AfterInput();
        _app.Dialogs.Add(new OpenDialog("Keep the format?", dialog.Frame));
        _app.Set(slide with { IsCovered = true }, Button("Keep", 220, 220) with { InPopup = true });
        Assert.That(await At(230, 230), Is.Not.EqualTo("Keep"), "nobody asked for this one");
    }

    [Test]
    public void WhatAPointLiesInIsNoOtherControl()
    {
        var slide = Field("Slide 2", 0, 100) with { W = 600, H = 400 };
        var title = Field("Paragraph: 0 Introduction", 100, 120);
        _app.Set(slide, title, Field("Slide 3", 700, 100));
        var w = _app.Watch();
        Assert.That(w.NamedInsteadOf(title, "Select the Introduction title on slide 2"), Is.Null);
        Assert.That(w.NamedInsteadOf(title, "Select the title on slide 3")?.Title, Is.EqualTo("Slide 3"));
    }

    [Test]
    public async Task APointOnNothingStaysWhereItIs()
    {
        var (at, control, problem) = await _app.Watch().FollowPointAsync(new PointD(500, 400), firstStep: true, CancellationToken.None);
        Assert.That((at, control, problem), Is.EqualTo(((PointD?)new PointD(500, 400), (AXNodeSnapshot?)null, (string?)null)));
    }

    // ---------------- what a press does ----------------

    [Test]
    public async Task TheNextStepStartsOnceThePressShows()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        _app.In(300, () => _app.Add(Button("Blank page", 10, 60)));
        Assert.That(await Took(() => w.EffectAsync(null, CancellationToken.None)), Is.InRange(300, 480));
    }

    [Test]
    public async Task APressThatShowsNothingDoesNotHoldUpForLong()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        Assert.That(await Took(() => w.EffectAsync(null, CancellationToken.None)), Is.InRange(1150, 1350));
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        Assert.That(await Took(() => w.EffectAsync(w.Seen.Nodes[1], CancellationToken.None)), Is.InRange(ScreenWatch.KnownNextMs, ScreenWatch.KnownNextMs + 60), "the next button is known and in its place");
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        Assert.That(await Took(() => w.EffectAsync(w.Seen.Nodes[0], CancellationToken.None)), Is.InRange(1150, 1350), "the same button again: \"Next\", \"Next\"");
        w.BeforeInput(Expected.Nothing);
        Assert.That(await Took(() => w.EffectAsync(null, CancellationToken.None)), Is.Zero);
    }

    [Test]
    public async Task WhatOnlyTheEyeCanSeeCountsOnceItIsAtRest()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Change);
        _app.In(100, () => _app.Picture = 1);
        _app.In(200, () => _app.Picture = 2);
        Assert.That(await Took(() => w.EffectAsync(null, CancellationToken.None)), Is.InRange(300, 520));
    }

    [Test]
    public async Task AButtonThatLightsUpUnderThePointerHasDoneNothingYet()
    {
        _app.Add(Button("Draw", 300, 200, 90, 90));
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes.First(n => n.Title == "Draw"));
        _app.In(30, () => _app.Picture = 1);
        Assert.That(await Took(() => w.EffectAsync(null, CancellationToken.None)), Is.GreaterThan(1100));
    }

    [Test]
    public async Task AnAppThatStartsIsWaitedFor()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Window);
        _app.In(2000, () => { _app.Pid = 9; _app.Title = "Paint is starting"; _app.Set(); });
        _app.In(2600, () => { _app.Title = "Paint"; _app.Set(Button("Brush", 10, 10), Button("Fill", 10, 40)); });
        long ms = await Took(() => w.SettleAsync(CancellationToken.None));
        Assert.That(w.Now.Nodes, Has.Count.EqualTo(2));
        Assert.That(ms, Is.InRange(2600, 3100));
    }

    // ---------------- before the next look ----------------

    [Test]
    public async Task TheNextLookComesSoonAfterTheScreenIsAtRest()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        _app.In(150, () => _app.Add(Button("Blank page", 10, 60)));
        _app.In(210, () => _app.Add(Button("From template", 10, 90)));
        long ms = await Took(() => w.SettleAsync(CancellationToken.None));
        Assert.That(w.Now.Nodes.Select(n => n.Title), Has.Member("From template"));
        Assert.That(ms, Is.InRange(290, 520));
    }

    [Test]
    public async Task AMenuThatClosesIsHalfAnAnswer()
    {
        _app.Add(Button("Delete note", 300, 100) with { InPopup = true }, Button("Pin note", 300, 124) with { InPopup = true });
        var w = WatchAfterAPress();
        _app.In(60, () => _app.Controls.RemoveAll(c => c.InPopup));
        _app.In(330, () => _app.Add(Text("Delete this note?", 400, 300), Button("Yes", 400, 340)));
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None)), Is.InRange(330, 650));
        Assert.That(w.Now.Nodes.Select(n => n.Title), Has.Member("Delete this note?"));

        _app.Add(Button("Copy", 300, 100) with { InPopup = true });
        w = WatchAfterAPress();
        _app.In(60, () => _app.Controls.RemoveAll(c => c.InPopup));
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None)), Is.InRange(ScreenWatch.NoChangeMs, ScreenWatch.NoChangeMs + 200), "nothing comes, so it was all there is");
    }

    [Test]
    public async Task WhatMovedWhileTheModelThoughtSaysNothingAboutTheStep()
    {
        for (int i = 1; i < 300; i++) { int n = i; _app.At(i * 40, () => _app.Picture = n % 4); }
        var w = _app.Watch();
        await OutdatedWithin(w, 2500);
        w.BeforeInput(Expected.Change);
        w.AfterInput();
        _app.In(500, () => _app.Add(Text("Sent", 300, 300)));
        Assert.That(await Took(() => w.EffectAsync(null, CancellationToken.None)), Is.InRange(500, 700), "not at once, only because a video is playing");
        Assert.That(w.Answered, Is.True);
    }

    [Test]
    public async Task WithoutAnyChangeTheLookComesAfterAMoment()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None)), Is.InRange(ScreenWatch.NoChangeMs, ScreenWatch.NoChangeMs + 150));
    }

    [Test]
    public async Task ACounterThatGetsWiderAndNarrowerIsNoAnswer()
    {
        // Its text stands in the middle, so its place changes with its length, and the page draws it anew each time.
        string[] counts = ["998 people are here", "1,003 people are here", "1,011 people are here", "987 people are here"];
        void Count(int i) { _app.Controls.RemoveAll(c => c.Title.EndsWith("are here")); _app.Add(Text(counts[i % 4], 400 - counts[i % 4].Length * 3, 90)); }
        Count(0);
        for (int i = 1; i < 40; i++) { int n = i; _app.At(i * 450, () => { _app.Picture = n % 4; Count(n); }); }
        var w = _app.Watch();
        Assert.That(await OutdatedWithin(w, 3000), Is.False);

        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        w.AfterInput();
        _app.In(900, () => { _app.Add(Button("Keep both", 300, 300)); _app.Dialogs.Add(new OpenDialog("Replace?", new RectD(250, 200, 300, 200))); });
        await w.SettleAsync(CancellationToken.None, 1200, isEnd: true);
        Assert.That(w.Now.Nodes.Select(n => n.Title), Has.Member("Keep both"), "the count that goes on is not what the press did");
        Assert.That(w.Receipt(w.Now), Does.Contain("Keep both").And.Not.Contain("people"));
    }

    [Test]
    public async Task AtTheEndAnAnswerThatTakesASecondIsWaitedFor()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        w.AfterInput();
        _app.In(1200, () => _app.Add(Button("Try again", 300, 300)));
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None, 1200, isEnd: true)), Is.InRange(1200, 1500));
        Assert.That(w.Now.Nodes.Select(n => n.Title), Has.Member("Try again"));
    }

    [Test]
    public async Task AClickIntoAnEditorOnlyPutsTheCursor_SoTypingNeedNotWait()
    {
        var w = WatchAfterAPress();
        _app.KeyboardTakes = true;
        Assert.That(await Took(() => w.EffectAsync(null, CancellationToken.None, typesNext: true)), Is.InRange(300, 400));
        Assert.That(w.IsAtCursor, Is.True);

        w = WatchAfterAPress();
        Assert.That(await Took(() => w.EffectAsync(null, CancellationToken.None)), Is.GreaterThan(1000), "what comes next is a press, so the click may still open something");
        Assert.That(w.IsAtCursor, Is.False);

        w = WatchAfterAPress();
        _app.KeyboardTakes = false;
        Assert.That(await Took(() => w.EffectAsync(null, CancellationToken.None, typesNext: true)), Is.GreaterThan(1000), "the keyboard is on a button");
    }

    [TestCase(true, false, 300, 400, true)]
    [TestCase(null, false, 300, 400, true, Description = "an app need not tell of a field that is no text field")]
    [TestCase(false, false, ScreenWatch.EffectMs, ScreenWatch.EffectMs + 100, false, Description = "the keyboard is on a button")]
    [TestCase(true, true, 60, 299, false, Description = "the press met one of its arrows")]
    public async Task APressOnANumberFieldOnlyPutsTheCursor_UnlessItChangesTheNumber(bool? takes, bool changes, int from, int to, bool isAtCursor)
    {
        _app.Add(new AXNodeSnapshot(0, "Spinner", "Copies", "1", 300, 300, 60, 24, IsEnabled: true));
        _app.KeyboardTakes = takes;
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes.First(n => n.Title == "Copies"));
        w.AfterInput();
        if (changes) _app.In(60, () => _app.Change("Copies", n => n with { Value = "2" }));
        Assert.That(await Took(() => w.EffectAsync(null, CancellationToken.None, typesNext: true)), Is.InRange(from, to));
        Assert.That(w.IsAtCursor, Is.EqualTo(isAtCursor));
    }

    [Test]
    public async Task AtTheEndAButtonThatOnlyLooksPressedIsNoAnswerYet()
    {
        _app.Add([.. Enumerable.Range(1, 6).Select(i => Button($"Choice {i}", 10, 100 + i * 30))]);
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        w.AfterInput();
        _app.In(60, () => _app.Picture = 1);
        _app.In(900, () => _app.Add(Text("Send these answers?", 300, 300), Button("Yes, send", 300, 340)));
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None, 1200, isEnd: true)), Is.InRange(900, 1250));
        Assert.That(w.Answered, Is.True);
    }

    [Test]
    public async Task AtTheEndADialogThatIsGreyedOutIsNoAnswerYet()
    {
        _app.Title = "Export image";
        _app.Set(Field("Name:", 100, 100, "cat.png"), Button("Export", 300, 400), Button("Cancel", 200, 400));
        var w = WatchAfterAPress();
        _app.In(60, () => _app.Controls.ForEach(c => _app.Change(c.Title, x => x with { IsEnabled = false })));
        _app.In(640, () => _app.Add(Text("Export image as PNG", 400, 100), Button("Save defaults", 400, 200)));
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None, 1200, isEnd: true)), Is.InRange(640, 1000));
        Assert.That(w.Now.Nodes.Select(n => n.Title), Has.Member("Save defaults"));
    }

    [Test]
    public async Task TheFileSaysWhenTheDocumentIsSaved()
    {
        var written = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        _app.DocumentFile = "/home/anna/plan.docx";
        var w = _app.Watch(writtenAt: _ => { _app.Print(); return written; });
        Assert.That((w.Document, w.IsSaved), Is.EqualTo(("plan.docx", false)));

        w.BeforeInput(Expected.Change);
        w.AfterInput();
        _app.In(300, () => written = written.AddMinutes(1));
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None, 1200, isEnd: true, saves: true)), Is.InRange(300, 600));
        Assert.That(w.IsSaved, Is.True);

        w.Show(_app.CaptureFrontmostSnapshot(120), [], 120);
        Assert.That(w.IsSaved, Is.False, "not since this look");
        w.BeforeInput(Expected.Change);
        w.AfterInput();
        _app.In(100, () => _app.Picture = 1);
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None, saves: true)), Is.InRange(ScreenWatch.LastAnswerMs, ScreenWatch.LastAnswerMs + 400), "an icon that lights up does not say that the file was saved");

        w.BeforeInput(Expected.Change);
        w.AfterInput();
        _app.In(200, () => _app.Add(Button("Keep the format", 300, 300)));
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None, saves: true)), Is.LessThan(600), "a question comes before the file");
    }

    [Test]
    public async Task TextThatChangesNothingWasTakenByNoField()
    {
        var w = _app.Watch();
        w.BeforeTyping();
        Assert.That(await w.TookTextAsync(CancellationToken.None), Is.False);
        w.BeforeTyping();
        _app.In(200, () => _app.Picture = 2);
        Assert.That(await w.TookTextAsync(CancellationToken.None), Is.True);
        Assert.That(await _app.Watch(withPicture: false).TookTextAsync(CancellationToken.None), Is.True, "it cannot be seen");
    }

    /// <summary>The picture of the test changes at 300, 200. A date was typed at a list that takes no text while a bubble of the browser closed.</summary>
    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task ABubbleThatClosesMeanwhileIsNoTextThatWasTaken(bool isItsPlace, bool took)
    {
        _app.PageFrame = new RectD(0, 100, 1000, 700);
        _app.Set(Button("Reload", 20, 20), Button("Date", 100, 300), Text("Update the browser", 300, 190));
        _app.Dialogs.Add(new OpenDialog("", isItsPlace ? new RectD(280, 180, 200, 120) : new RectD(700, 180, 200, 120)));
        var w = _app.Watch();
        w.BeforeTyping();
        _app.In(100, () =>
        {
            _app.Remove("Update the browser");
            _app.Dialogs.Clear();
            _app.Picture = 3;
        });
        Assert.That(await w.TookTextAsync(CancellationToken.None), Is.EqualTo(took));
    }

    [Test]
    public async Task TextThatShowsUpInTheListWasTaken()
    {
        _app.Set(Field("Name", 100, 300));
        var w = _app.Watch();
        w.BeforeTyping();
        _app.In(100, () => _app.Change("Name", n => n with { Value = "Ada" }));
        Assert.That(await w.TookTextAsync(CancellationToken.None), Is.True);
    }

    /// <summary>Asked alone, a field at the end of a long form tells what it holds. The next list leaves it out again, and nothing has changed by that.</summary>
    [Test]
    public async Task WhatTheListLeavesOutIsNoTextThatWasTaken()
    {
        _app.Set(Field("Name", 100, 300, "Ada"));
        _app.AsListed = n => n with { Value = null, IsValueLeftOut = true };
        var w = _app.Watch();
        Assert.That(w.WithValue(w.Seen.Nodes[0]).Value, Is.EqualTo("Ada"));
        w.BeforeTyping();
        Assert.That(await w.TookTextAsync(CancellationToken.None), Is.False);
    }

    [Test]
    public async Task BensonsOwnPointerIsNoAnswer()
    {
        // Where the picture of the test changes.
        var w = _app.Watch(ownDrawing: () => [new RectD(290, 190, 100, 100)]);
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        w.AfterInput();
        _app.In(60, () => _app.Picture = 2);
        _app.In(120, () => _app.Picture = 3);
        await w.SettleAsync(CancellationToken.None);
        Assert.That(w.Answered, Is.False);
    }

    [Test]
    public async Task WhatBensonWroteItselfIsNoAnswerToTheNextPress()
    {
        _app.Add(Field("Name:", 100, 100, "cat.png"), Button("Export", 500, 400));
        _app.TakesValues = _ => true;
        var w = _app.Watch(withPicture: false);
        var name = w.Seen.Nodes.First(n => n.Title == "Name:");
        _app.SetValue(name, "dog.png");
        Assert.That(w.ReadValue(name), Is.EqualTo("dog.png"));
        w.BeforeInput(Expected.Change, w.Seen.Nodes.First(n => n.Title == "Export"));
        w.AfterInput();
        _app.In(700, () => _app.Add(Button("Save defaults", 400, 300)));
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None, 1200, isEnd: true)), Is.InRange(700, 1000));
        Assert.That(w.Receipt(w.Now), Does.Contain("dog.png"), "the model is still told");
    }

    [Test]
    public async Task AFieldThatLosesTheKeyboardLooksDifferent_WhichIsNoAnswer()
    {
        // Where the picture of the test changes.
        _app.Add(Field("Name:", 290, 216, "cat.png") with { W = 100, H = 48 }, Button("Export", 500, 400));
        var w = _app.Watch();
        w.KeyboardWentTo(w.Seen.Nodes.First(n => n.Title == "Name:"));
        w.BeforeInput(Expected.Change, w.Seen.Nodes.First(n => n.Title == "Export"));
        w.AfterInput();
        _app.In(30, () => _app.Picture = 1);
        _app.In(700, () => _app.Add(Button("Save defaults", 400, 300)));
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None, 1200, isEnd: true)), Is.InRange(700, 1000));
    }

    [Test]
    public async Task AtTheEndTheWindowBehindAClosedDialogIsNoAnswerYet()
    {
        var page = _app.Controls;
        var w = _app.Watch();
        async Task<long> SaveInTheDialog(Action comes)
        {
            _app.Title = "Save as";
            _app.Set(Field("Name:", 100, 100, "letter"), Button("Save", 300, 400));
            w.Show(_app.CaptureFrontmostSnapshot(120), [], 120);
            w.BeforeInput(Expected.Change);
            w.AfterInput();
            _app.In(80, () => { _app.Title = "Window"; _app.Set([.. page]); });
            _app.In(700, comes);
            return await Took(() => w.SettleAsync(CancellationToken.None, 1200, isEnd: true));
        }

        Assert.That(await SaveInTheDialog(() => { _app.Title = "Keep the format?"; _app.Set(Button("Keep", 300, 400), Button("Change", 200, 400)); }), Is.InRange(700, 1000));
        Assert.That(w.Now.WindowTitle, Is.EqualTo("Keep the format?"));

        Assert.That(await SaveInTheDialog(() => { }), Is.InRange(ScreenWatch.LastAnswerMs, ScreenWatch.LastAnswerMs + 200), "nothing more comes");
        page = [.. page, Text("letter was saved", 10, 740)];
        Assert.That(await SaveInTheDialog(() => { }), Is.LessThan(500), "the window says what came of it");
    }

    [Test]
    public async Task AfterAStepThatOftenShowsNothingTheLookComesSooner()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing);
        w.AfterInput();
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None)), Is.InRange(ScreenWatch.QuietNoChangeMs, ScreenWatch.QuietNoChangeMs + 120));
        Assert.That(w.Answered, Is.False);

        // What a command opens may come after it has ended.
        w.BeforeInput(Expected.Nothing);
        w.AfterInput();
        w.MayStillOpen();
        _app.In(400, () => _app.Add(Text("Colors", 300, 300)));
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None)), Is.InRange(400, 620));
        Assert.That(w.Now.Nodes.Select(n => n.Title), Has.Member("Colors"));

        // That holds until the next look, and no longer.
        w.BeforeInput(Expected.Nothing);
        w.AfterInput();
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None)), Is.LessThan(ScreenWatch.QuietNoChangeMs + 120));
    }

    [TestCase("Start-Process ms-settings:colors", true, true)]
    [TestCase("$p = Start-Process notepad -PassThru; $p.Id", false, true)]
    [TestCase("start ms-settings:colors", true, true)]
    [TestCase("notepad list.txt", true, true)]
    [TestCase("Get-ChildItem Documents", false, false)]
    [TestCase("ls Documents", true, false)]
    [TestCase("New-Object System.Drawing.Bitmap 10, 10; Write-Output saved", false, false)]
    public void OnlyACommandThatMayOpenSomethingIsWaitedForLonger(string command, bool saidNothing, bool isLonger) =>
        Assert.That(CommandFacts.MayOpenAWindow(new ActionStep { Op = "shell", Command = command }, saidNothing), Is.EqualTo(isLonger));

    [Test]
    public async Task TheEndIsNotWaitedForWithoutEnd()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        w.AfterInput();
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None, 1200, isEnd: true)), Is.InRange(ScreenWatch.LastAnswerMs, ScreenWatch.LastAnswerMs + 200));
        Assert.That(w.Answered, Is.False);

        w.BeforeInput(Expected.Nothing);
        w.AfterInput();
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None, 1200, isEnd: true)), Is.LessThan(ScreenWatch.NoChangeMs + 200), "keys that copy show nothing");
    }

    [Test]
    public void APointMeansWhatIsOnTop()
    {
        _app.Set(Button("Edit", 400, 300, 60) with { IsCovered = true }, Button("Restart the browser now", 380, 295, 120, 40) with { InPopup = true });
        var w = _app.Watch();
        Assert.That(ScreenWatch.ControlAt(w.Seen, new PointD(430, 312))?.Title, Is.EqualTo("Restart the browser now"));
        _app.Set(Button("Edit", 400, 300, 60) with { IsCovered = true });
        Assert.That(ScreenWatch.ControlAt(_app.Watch().Seen, new PointD(430, 312))?.Title, Is.EqualTo("Edit"));
    }

    [Test]
    public void WhatLiesOverAPointIsCalledByItsNameOrItsFirstWords()
    {
        _app.Add(Text("Cannot update", 520, 110) with { InPopup = true }, Button("Later", 520, 160) with { InPopup = true });
        _app.Dialogs.Add(new OpenDialog("", new RectD(500, 100, 200, 100)));
        var w = _app.Watch();
        Assert.That(w.WhatLiesOver(new PointD(600, 150)), Is.EqualTo("Cannot update"));
        Assert.That(w.WhatLiesOver(new PointD(100, 150)), Is.Null);
        _app.Dialogs.Add(new OpenDialog("Sign in", new RectD(550, 120, 200, 100)));
        Assert.That(_app.Watch().WhatLiesOver(new PointD(600, 150)), Is.EqualTo("Sign in"));
    }

    [Test]
    public async Task AVideoDoesNotHoldUpTheLook()
    {
        for (int i = 1; i < 200; i++) { int n = i; _app.At(i * 30, () => _app.Picture = n % 4); }
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        _app.In(150, () => _app.Add(Button("Blank page", 10, 60)));
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None)), Is.LessThan(900));
    }

    [Test]
    public async Task APageThatHasEmptiedIsStillLoading()
    {
        _app.PageFrame = new RectD(0, 80, 1000, 700);
        for (int i = 0; i < 6; i++) _app.Add(Button($"Product {i}", 100, 100 + i * 40));
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[5]);
        _app.In(100, () => { _app.Controls.RemoveAll(c => c.Y > 80 && c.Y < 700); _app.Title = "Product 1"; });
        _app.In(1500, () => _app.Add(Button("Add to basket", 100, 200)));
        long ms = await Took(() => w.SettleAsync(CancellationToken.None));
        Assert.That(w.Now.Nodes.Select(n => n.Title), Has.Member("Add to basket"));
        Assert.That(ms, Is.InRange(1500, 1900));
    }

    /// <param name="emptyMs">How long the list is empty until the shorter one is there. Null: it is shorter at once.</param>
    [TestCase(null, 30, 300)]
    [TestCase(130, 160, 420)]
    [TestCase(430, 460, 700)]
    [TestCase(1200, 1230, 1500)]
    public async Task AFilterHasAnsweredOnceItsShorterListIsThere(int? emptyMs, int from, int to)
    {
        _app.PageFrame = new RectD(0, 80, 1000, 700);
        var all = Enumerable.Range(1, 7).SelectMany(i => new[] { Text($"{i}0:00 to {i}2:00", 300, 100 + i * 40), Button($"Select {i}0:00", 800, 100 + i * 40) }).ToArray();
        AXNodeSnapshot tab = new(0, "TabItem", "Flights", null, 20, 10, 160, 20) { Key = "tab" };
        _app.Set([tab, Box("Direct only", 60, 100), .. all]);
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[1]);
        _app.In(20, () => { _app.Change("Direct only", c => c with { Value = "on" }); _app.Change("Flights", c => c with { IsSelected = true }); });
        if (emptyMs is not null) _app.In(30, () => _app.Controls.RemoveAll(c => c.X >= 300));
        // Nothing in the shorter list is new: all of it was in the long one.
        _app.In(30 + (emptyMs ?? 0), () => { _app.Controls.RemoveAll(c => c.X >= 300); _app.Add([.. all.Skip(8).Select(c => c with { Y = c.Y - 160 })]); });

        long ms = await Took(() => w.SettleAsync(CancellationToken.None));

        Assert.That(w.Now.Nodes.Count(n => n.Role == "Button"), Is.EqualTo(3));
        Assert.That(ms, Is.InRange(from, to));
    }

    [Test]
    public async Task WhatChangesAroundAPageIsNoAnswerFromThePage()
    {
        _app.PageFrame = new RectD(0, 80, 1000, 700);
        AXNodeSnapshot tab = new(0, "TabItem", "Table for four", null, 20, 10, 160, 20) { Key = "tab" };
        _app.Set(tab, Button("Update the browser", 900, 40), Button("Book", 400, 300));
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[2]);
        _app.In(40, () => { _app.Remove("Update the browser"); _app.Change("Table for four", c => c with { Title = "Table for four, loading" }); });
        _app.In(450, () => _app.Set(tab, Text("You are booked in", 400, 200)));

        long ms = await Took(() => w.SettleAsync(CancellationToken.None));

        Assert.That(w.Now.Nodes.Select(n => n.Title), Has.Member("You are booked in"));
        Assert.That(ms, Is.InRange(450, 700));
    }

    [Test]
    public async Task ABoxThatOnlyShowsItsTickHasAnswered()
    {
        _app.PageFrame = new RectD(0, 80, 1000, 700);
        _app.Set([.. Enumerable.Range(1, 5).Select(i => Box($"Option {i}", 60, 100 + i * 30))]);
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[2]);
        _app.In(20, () => _app.Change("Option 3", c => c with { Value = "on" }));
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None)), Is.LessThan(300));
    }

    [Test]
    public async Task AMenuThatClosedIsNoPageThatLoads()
    {
        for (int i = 0; i < 8; i++) _app.Add(Button($"Choice {i}", 200, 100 + i * 24) with { InPopup = true });
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[6]);
        _app.In(40, () => _app.Controls.RemoveAll(c => c.InPopup));
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None)), Is.LessThan(ScreenWatch.NoChangeMs + 100));
    }

    [Test]
    public async Task WhileTheServerHasNotAnswered_OnlySomethingThatTurnsSaysSo()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        for (int i = 1; i < 45; i++) { int n = i; _app.In(i * 40, () => _app.Picture = n % 4); }
        _app.In(1800, () => { _app.Title = "Results"; _app.Set(Button("First result", 100, 200), Text("12 results", 100, 100)); });
        long ms = await Took(() => w.SettleAsync(CancellationToken.None));
        Assert.That(w.Now.WindowTitle, Is.EqualTo("Results"));
        Assert.That(ms, Is.InRange(1800, 2300));
    }

    [Test]
    public async Task SomethingThatTurnsAfterThePressHasShownDoesNotHoldUpTheLook()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        for (int i = 1; i < 200; i++) { int n = i; _app.In(i * 40, () => _app.Picture = n % 4); }
        _app.In(100, () => _app.Change("New", c => c with { Title = "Pause" }));
        Assert.That(await Took(() => w.SettleAsync(CancellationToken.None)), Is.LessThan(900), "a song that plays now, with its bars moving");
    }

    // ---------------- what a control says afterwards ----------------

    [Test]
    public async Task AListIsReadOnceItHasClosedOverWhatWasChosen()
    {
        var list = Button("Status", 300, 100) with { Role = "ComboBox", Value = "To do" };
        AXNodeSnapshot Option(string name, int y) => Button(name, 300, y) with { InPopup = true };
        _app.Add(list, Option("To do", 130), Option("Done", 154));
        var w = _app.Watch();
        _app.In(120, () => _app.Controls.RemoveAll(c => c.InPopup));
        _app.In(260, () => _app.Change("Status", c => c with { Value = "Done" }));
        string? reads = null;
        Assert.That(await Took(async () => (reads, _) = await w.ReadChosenAsync(list, Option("Done", 154), CancellationToken.None)), Is.InRange(260, 400));
        Assert.That(reads, Is.EqualTo("Done"));

        (reads, _) = await w.ReadChosenAsync(list with { Value = "Done" }, Option("To do", 130), CancellationToken.None);
        Assert.That(reads, Is.EqualTo("Done"), "a list that did not take it says what it still holds");

        var menu = Button("Actions", 500, 100) with { Role = "MenuButton" };
        _app.Add(menu);
        Assert.That(await Took(async () => (reads, _) = await w.ReadChosenAsync(menu, Option("Duplicate", 130), CancellationToken.None)), Is.LessThan(100), "a menu shows nothing of what was chosen in it");
        Assert.That(reads, Is.Null);
    }

    /// <summary>In GTK 4 the press on an option can move the page, and the list goes with it. The press does not count then.</summary>
    [TestCase(-68, true)]
    [TestCase(0, false, Description = "it only takes its time")]
    public async Task AListThatWentAwayUnderThePointer_IsStillOpenAndSaysSo(int by, bool hasMoved)
    {
        var list = Button("Status", 300, 100) with { Role = "ComboBox", Value = "To do" };
        AXNodeSnapshot Option(string name, int y) => Button(name, 300, y) with { InPopup = true };
        _app.Add(list, Option("To do", 230), Option("Done", 254));
        var w = _app.Watch();
        if (by != 0) for (int i = 1; i <= 4; i++) { int part = by * i / 4; _app.In(i * 20, () => _app.Change("Done", c => c with { Y = 254 + part })); }
        (string? Says, bool HasMoved) chosen = default;
        long ms = await Took(async () => chosen = await w.ReadChosenAsync(list, Option("Done", 254), CancellationToken.None));
        Assert.That(chosen, Is.EqualTo(("To do", hasMoved)));
        Assert.That(ms, hasMoved ? Is.InRange(80, 400) : Is.GreaterThan(700));
    }

    [Test]
    public async Task ASwitchIsReadAsSoonAsItSaysSomethingElse()
    {
        _app.Add(Box("Dark mode", 100, 100));
        var w = _app.Watch();
        var box = w.Seen.Nodes.First(n => n.Title == "Dark mode");
        _app.In(300, () => _app.Change("Dark mode", c => c with { Value = "on" }));
        bool? state = null;
        Assert.That(await Took(async () => state = (await w.ReadSwitchAsync(box, CancellationToken.None)).State), Is.InRange(300, 400));
        Assert.That(state, Is.True);

        _app.Change("Dark mode", c => c with { Value = "off" });
        Assert.That(await w.ReadSwitchAsync(box, CancellationToken.None), Is.EqualTo((false, false)), "nothing happened");
        _app.Remove("Dark mode");
        Assert.That((await w.ReadSwitchAsync(box, CancellationToken.None)).State, Is.Null, "gone with its row, which says neither");
    }

    [Test]
    public async Task ASwitchThatOpensSomethingInsteadIsNoFailure()
    {
        _app.Add(Box("Two-step login", 100, 100));
        var w = _app.Watch();
        var box = w.Seen.Nodes.First(n => n.Title == "Two-step login");
        w.BeforeInput(Expected.Change, box);
        w.AfterInput();
        _app.In(200, () => _app.Add(Text("Where should the code go?", 300, 300), Button("Text message", 300, 330)));
        (bool? State, bool Opened) says = default;
        Assert.That(await Took(async () => says = await w.ReadSwitchAsync(box, CancellationToken.None)), Is.InRange(300, 600));
        Assert.That(says, Is.EqualTo((false, true)));
    }

    [Test]
    public async Task ASwitchThatGoesOnAndShowsMoreIsOn()
    {
        _app.Add(Box("Night light", 100, 100));
        var w = _app.Watch();
        var box = w.Seen.Nodes.First(n => n.Title == "Night light");
        w.BeforeInput(Expected.Change, box);
        w.AfterInput();
        _app.In(150, () => _app.Add(Button("Warmer", 300, 330)));
        _app.In(240, () => _app.Change("Night light", c => c with { Value = "on" }));
        Assert.That(await w.ReadSwitchAsync(box, CancellationToken.None), Is.EqualTo((true, false)));
    }

    // ---------------- typing ----------------

    [Test]
    public async Task ATypedTextIsWaitedForUntilTheFieldShowsIt()
    {
        _app.Add(Field("Phone", 300, 300), Field("Notes", 300, 340));
        var w = _app.Watch();
        var phone = w.Seen.Nodes.First(n => n.Title == "Phone");
        _app.In(80, () => _app.Change("Phone", c => c with { Value = "(555) 01" }));
        _app.In(160, () => _app.Change("Phone", c => c with { Value = "(555) 0123" }));
        bool shows = false;
        Assert.That(await Took(async () => shows = await w.ShowsTypedAsync(phone, "5550123", CancellationToken.None)), Is.InRange(160, 220));
        Assert.That(shows, Is.True);
        Assert.That(await Took(async () => shows = await w.ShowsTypedAsync(w.Seen.Nodes.First(n => n.Title == "Notes"), "Call back", CancellationToken.None)), Is.LessThan(160), "a field that never says what it holds");
        Assert.That(shows, Is.False);
    }

    [Test]
    public void ATextIsLostOnlyWhenItIsNowhere()
    {
        _app.Add(Field("Item", 300, 300, "Garlic"));
        var w = _app.Watch();
        var item = w.Seen.Nodes.First(n => n.Title == "Item");
        Assert.That(w.LostText(item, "Garlic"), Is.Null, "it is still there");
        _app.Change("Item", c => c with { Value = null });
        Assert.That(w.LostText(item, "Garlic")?.Title, Is.EqualTo("Item"));
        _app.Add(Text("Garlic", 300, 400));
        Assert.That(w.LostText(item, "Garlic"), Is.Null, "the field gave it to the list below");
        _app.Remove("Garlic");
        _app.Change("Item", c => c with { Value = "Butter" });
        Assert.That(w.LostText(item, "Garlic"), Is.Null, "something else was written there on purpose");
    }

    [Test]
    public async Task AFieldGivesItsTextAwayBeforeItTakesMore()
    {
        _app.Add(Field("Item", 300, 300, "Garlic"));
        var w = _app.Watch();
        var item = w.Seen.Nodes.First(n => n.Title == "Item");
        // The page draws the field anew, so it is another object with the same name.
        _app.In(190, () => { _app.Remove("Item"); _app.Add(Field("Item", 300, 300) with { Key = "drawn anew" }); });
        bool gave = false;
        Assert.That(await Took(async () => gave = await w.GaveAwayAsync(item, "Garlic", CancellationToken.None)), Is.InRange(190, 300));
        Assert.That(gave, Is.True);
        _app.Change("Item", c => c with { Value = "Garlic" });
        Assert.That(await w.GaveAwayAsync(item, "Garlic", CancellationToken.None), Is.False);
    }

    [Test]
    public async Task EnterInALetterHasSentNothing_AndNothingMoreComesOfIt()
    {
        string text = "Garlic";
        _app.Length = _ => text.Length;
        _app.Add(Field("List", 300, 300, text));
        var w = _app.Watch();
        var list = w.Seen.Nodes.First(n => n.Title == "List");
        w.BeforeInput(Expected.Change);
        w.BeforeEnter(list);
        text += "\n";
        w.AfterInput();
        Assert.That(await Took(() => w.EffectAsync(null, CancellationToken.None)), Is.LessThan(200));
        Assert.That(w.Answered, Is.True);
        bool mayGoOn = false;
        Assert.That(await Took(async () => mayGoOn = await w.GaveAwayAsync(list, "Garlic", CancellationToken.None)), Is.LessThan(20));
        Assert.That(mayGoOn, Is.True);
    }

    [Test]
    public async Task APageMayBeginTheLineAndSendTheTextAfterThat()
    {
        string text = "Garlic";
        _app.Length = _ => text.Length;
        _app.Add(Field("Message", 300, 300, text));
        var w = _app.Watch();
        var message = w.Seen.Nodes.First(n => n.Title == "Message");
        w.BeforeInput(Expected.Change);
        w.BeforeEnter(message);
        text += "\n";
        w.AfterInput();
        _app.In(30, () =>
        {
            text = string.Empty;
            _app.Change("Message", m => m with { Value = null });
        });
        Assert.That(await w.GaveAwayAsync(message, "Garlic", CancellationToken.None), Is.True);
        Assert.That(text, Is.Empty, "what is typed next would be wiped out with it");
    }

    [Test]
    public async Task ANoticeInTheCornerIsNotInTheWayOfTheKeys()
    {
        var notice = new OpenDialog("Install the helper for this language?", new RectD(700, 600, 280, 120));
        _app.Dialogs.Add(notice);
        _app.Add(Button("Install", 720, 680) with { InPopup = true });
        _app.FocusFrame = new RectD(200, 100, 480, 400);
        var w = _app.Watch();
        w.BeforeInput(Expected.Change);
        w.AfterInput();
        Assert.That(w.DialogInTheWay, Is.Null);
        Assert.That(await Took(() => w.LeaveDialogAsync(CancellationToken.None)), Is.Zero);
        _app.FocusFrame = new RectD(720, 680, 80, 24);
        Assert.That(w.DialogInTheWay, Is.Not.Null, "the keyboard is in it");
        _app.FocusFrame = null;
        Assert.That(w.DialogInTheWay, Is.Not.Null, "the app does not say where the keyboard is");
    }

    [Test]
    public async Task APauseThatNobodyAskedForEndsWhenItsReasonDoes()
    {
        var w = WatchAfterAPress();
        _app.In(1400, () => _app.Add(Button("Continue", 300, 300)));
        bool came = false;
        Assert.That(await Took(async () => came = await w.AwaitSomethingAsync(5000, CancellationToken.None)), Is.InRange(1400, 1800));
        Assert.That(came, Is.True);
        w = WatchAfterAPress();
        Assert.That(await Took(async () => came = await w.AwaitSomethingAsync(3000, CancellationToken.None)), Is.InRange(2800, 3300));
        Assert.That(came, Is.False);
    }

    [Test]
    public async Task TypingWaitsForTheFieldAndNeverGoesToAButton()
    {
        _app.Add(Field("Name", 300, 300));
        var w = _app.Watch();
        _app.KeyboardTakes = false;
        _app.In(400, () => _app.KeyboardTakes = true);
        bool ready = false;
        Assert.That(await Took(async () => ready = await w.KeyboardReadyAsync(CancellationToken.None)), Is.InRange(400, 450));
        Assert.That(ready, Is.True);
        _app.KeyboardTakes = false;
        Assert.That(await w.KeyboardReadyAsync(CancellationToken.None), Is.False);
        _app.KeyboardTakes = null;
        Assert.That(await Took(() => w.KeyboardReadyAsync(CancellationToken.None)), Is.Zero, "an app that does not say is typed into as before");
    }

    [Test]
    public async Task TypingWaitsUntilTheFieldThatWasPressedHasTheKeyboard()
    {
        _app.Add(Field("Name", 300, 300), Field("City", 300, 340));
        var w = _app.Watch();
        _app.KeyboardTakes = true;
        _app.FocusFrame = new RectD(300, 300, 200, 24);
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes.First(n => n.Title == "City"));
        _app.In(120, () => _app.FocusFrame = new RectD(302, 342, 190, 20));
        Assert.That(await Took(() => w.KeyboardReadyAsync(CancellationToken.None)), Is.InRange(120, 160));
    }

    [Test]
    public async Task AFieldThatWasPushedDownIsStillTheOneWithTheKeyboard()
    {
        _app.Add(Field("Amount", 300, 300), Field("Note", 300, 340));
        var w = _app.Watch();
        _app.KeyboardTakes = true;
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes.First(n => n.Title == "Note"));
        // A list of names opens above both fields.
        _app.Change("Amount", n => n with { Y = 340 });
        _app.Change("Note", n => n with { Y = 380 });
        _app.FocusFrame = new RectD(300, 380, 200, 24);
        Assert.That(await Took(() => w.KeyboardReadyAsync(CancellationToken.None)), Is.LessThan(20));
        // The keyboard is in neither place.
        _app.FocusFrame = new RectD(300, 420, 200, 24);
        bool ready = true;
        await Took(async () => ready = await w.KeyboardReadyAsync(CancellationToken.None, orElsewhere: false));
        Assert.That(ready, Is.False);
    }

    // ---------------- while the model thinks ----------------

    private async Task<bool> OutdatedWithin(ScreenWatch w, int ms)
    {
        var stop = new CancellationTokenSource();
        _app.In(ms, stop.Cancel);
        return await w.OutdatedAsync(stop.Token);
    }

    [Test]
    public async Task ADialogThatOpensMakesTheAnswerUseless()
    {
        var w = _app.Watch();
        _app.In(500, () => { _app.Picture = 1; _app.Add(Text("Connection lost", 300, 300), Button("Retry", 300, 330)); });
        long ms = await Took(async () => Assert.That(await OutdatedWithin(w, 3000), Is.True));
        Assert.That(ms, Is.LessThan(900));
    }

    [Test]
    public async Task ATabThatAddsHowMuchMemoryItTakesIsNoNewScreen()
    {
        _app.Add(Button("Orders", 100, 40) with { Role = "TabItem", Key = "tab" });
        var w = _app.Watch();
        _app.In(300, () => { _app.Picture = 1; _app.Change("Orders", c => c with { Title = "Orders - Memory usage - 80 MB" }); });
        Assert.That(await OutdatedWithin(w, 2000), Is.False);
        _app.In(300, () => { _app.Picture = 2; _app.Change("New", c => c with { Title = "Stop" }); _app.Change("Open", c => c with { Title = "Skip" }); _app.Change("Print", c => c with { Title = "Help" }); });
        Assert.That(await OutdatedWithin(w, 2000), Is.True, "three other buttons are another screen, wherever they stand");
    }

    [Test]
    public async Task AControlThatWasWaitedForEndsTheWaitForTheAnswer()
    {
        _app.Add(Button("Send", 300, 200, enabled: false));
        var w = WatchAfterAPress();
        await Find(w, "Send", first: true);
        w.Show(_app.CaptureFrontmostSnapshot(120), [], 120);
        _app.In(400, () => { _app.Picture = 1; _app.Change("Send", c => c with { IsEnabled = true }); });
        Assert.That(await OutdatedWithin(w, 2000), Is.True, "nothing else on screen has changed");
        w.Show(_app.CaptureFrontmostSnapshot(120), [], 120);
        Assert.That(await OutdatedWithin(w, 1000), Is.False, "this time it was there when the model looked");
    }

    [Test]
    public async Task AClockThatTicksDoesNot()
    {
        _app.Add(Text("10:00:00", 900, 700));
        var w = _app.Watch();
        for (int i = 1; i < 6; i++) { int n = i; _app.In(i * 500, () => { _app.Picture = n; _app.Controls.RemoveAll(c => c.X == 900); _app.Add(Text($"10:00:0{n}", 900, 700)); }); }
        Assert.That(await OutdatedWithin(w, 3000), Is.False);
        Assert.That(w.Receipt(w.Now), Is.EqualTo(ScreenReceipt.Heading + "nothing yet"), "and it is no news either");
    }

    [Test]
    public async Task AnAdvertThatChangesCountsOnlyOnce()
    {
        _app.Add(Button("Offer 0", 900, 300));
        var w = _app.Watch();
        for (int i = 1; i < 9; i++) { int n = i; _app.In(i * 700, () => { _app.Picture = n; _app.Controls.RemoveAll(c => c.X == 900); _app.Add(Button($"Offer {n}", 900, 300)); }); }
        int asked = 0;
        while (await OutdatedWithin(w, 2500) && asked < 5)
        {
            asked++;
            w.Show(_app.CaptureFrontmostSnapshot(120), [], 120);
        }
        Assert.That(asked, Is.LessThanOrEqualTo(2));
    }

    [Test]
    public async Task AnAdvertWithAnotherTextAndButtonIsNoNewScreen_WhenNothingWasDoneForAWhile()
    {
        _app.Add(Text("Fly to Rome", 700, 100), Button("Book Rome", 700, 130), Text("Cheap", 700, 160));
        var w = WatchAfterAPress();
        w.Show(_app.CaptureFrontmostSnapshot(120), [], 120);
        void NextAdvert()
        {
            _app.Change("Fly to Rome", t => t with { Title = "New shoes" });
            _app.Change("Book Rome", b => b with { Title = "See shoes" });
            _app.Change("Cheap", t => t with { Title = "Today only" });
        }
        _app.In(4500, NextAdvert);
        Assert.That(await OutdatedWithin(w, 6000), Is.False);
    }

    [Test]
    public void AFieldThatHasJustComeIsTheOneToWriteIn()
    {
        _app.Add(Field("Search", 300, 40));
        var w = WatchAfterAPress();
        Assert.That(w.OnlyNewField(), Is.Null);
        _clock.Pass(5);
        _app.Add(Field("New album name", 300, 300));
        w.BeforeInput(Expected.Change);
        w.AfterInput();
        Assert.That(w.OnlyNewField()?.Title, Is.EqualTo("New album name"));
        _clock.Pass(5);
        _app.Add(Field("Notes", 300, 340));
        w.BeforeInput(Expected.Change);
        w.AfterInput();
        Assert.That(w.OnlyNewField(), Is.Null, "which of the two is for the model to say");
    }

    [Test]
    public void ALookTakenBackIsComparedWithTheOneBeforeIt()
    {
        var w = _app.Watch();
        _app.Add(Text("Saving", 300, 300));
        w.EnsureFresh(-1);
        _app.Remove("Saving");
        _app.Add(Button("Undo", 300, 340));
        w.Show(_app.CaptureFrontmostSnapshot(120), [], 120);
        _app.Add(Button("Share", 400, 340));

        w.TakeBack();

        Assert.That(w.Receipt(_app.CaptureFrontmostSnapshot(120)), Is.EqualTo(
            ScreenReceipt.Heading + "a message came and went before this picture: 'Saving'; appeared: 'Undo', 'Share'"),
            "the model never answered to the look in between, so it must not miss what came with it");
    }

    [Test]
    public void AListFromWhileTheUserSpokeIsOnlyUsedForTheSameScreen()
    {
        var w = _app.Watch();
        Assert.That(w.IsOutdated(), Is.False);
        _app.Add(Text("Two new messages", 300, 300));
        Assert.That(w.IsOutdated(), Is.False, "a line of text that comes changes nothing about what to press");
        _app.Add(Button("Reply", 300, 340));
        Assert.That(w.IsOutdated(), Is.True);
    }

    /// <summary>A terminal turns a mark in its title and on its tabs while something works in it.</summary>
    [TestCase("\u25D0", "\u25D1")]
    [TestCase("\u2802", "\u2733")]
    [TestCase("", "\u2022")]
    [TestCase("|", "/")]
    public void AnotherSignWithTheSameWordsIsNoNewScreen(string was, string now)
    {
        void Draw(string sign, string words)
        {
            _app.Title = $"code {sign} {words}";
            _app.Set(Button($"~/code {sign} {words}", 100, 10) with { Role = "TabItem" }, Button($"~/notes {sign} Notes", 300, 10) with { Role = "TabItem" }, Text($"code {sign} {words}, 80 by 24", 100, 60));
        }
        foreach (bool afterAStep in new[] { false, true })
        {
            Draw(was, "Fix the bug");
            var w = afterAStep ? WatchAfterAPress() : _app.Watch();
            Draw(now, "Fix the bug");
            Assert.That(w.IsOutdated(), Is.False, $"after a step: {afterAStep}");
            if (!afterAStep) continue;
            Draw(now, "Write the tests");
            Assert.That(w.IsOutdated(), Is.True, "other words");
        }
    }

    /// <summary>The button for a new tab is there only while the pointer is over the tabs.</summary>
    [Test]
    public void AButtonThatComesBesideTheTabsIsNoNewScreen()
    {
        AXNodeSnapshot[] seen = [Button("Notes", 100, 10) with { Role = "TabItem" }, Button("Code", 300, 10) with { Role = "TabItem" }, Button("Run", 100, 60)];
        var plus = Button("new tab", 500, 10);
        bool IsOutdated(AXNodeSnapshot[] was, params AXNodeSnapshot[] now)
        {
            _app.Set(was);
            var w = _app.Watch();
            _app.Set(now);
            return w.IsOutdated();
        }
        Assert.That(IsOutdated(seen, [.. seen, plus]), Is.False);
        Assert.That(IsOutdated([.. seen, plus], seen), Is.False);
        Assert.That(IsOutdated(seen, [.. seen, Button("Stop", 500, 60)]), Is.True, "not beside the tabs");
        Assert.That(IsOutdated(seen, [.. seen, plus, Button("Stop", 500, 60)]), Is.True, "more than that");
        Assert.That(IsOutdated(seen, [.. seen, Button("Logs", 500, 10) with { Role = "TabItem" }]), Is.True, "another tab");
        Assert.That(IsOutdated([seen[2]], [seen[2], plus]), Is.True, "no tabs there");
    }

    [TestCase("letter.txt", "\u2022 letter.txt", true)]
    [TestCase("Inbox (2)", "Inbox (3)", false)]
    [TestCase("+", "-", false, Description = "without words the sign is the name")]
    [TestCase("", "\u2022", false)]
    public void OnlyTheWordsOfATitleCount(string a, string b, bool isSame) => Assert.That(ScreenChange.SaysTheSame(a, b), Is.EqualTo(isSame));

    [Test]
    public void TheModelIsStillToldOfAnotherSign()
    {
        var w = _app.Watch();
        _app.Set(Button("\u2606 Star", 100, 100));
        w.Show(_app.CaptureFrontmostSnapshot(120), [], 120);
        _app.Set(Button("\u2605 Star", 100, 100));
        w.EnsureFresh(-1);
        Assert.That(w.ChangeSinceLook().IsEmpty, Is.False);
    }

    // ---------------- lists to choose from ----------------

    private static AXNodeSnapshot Choice(string name, int y) => Button(name, 100, y) with { Role = "MenuItem", InPopup = true };

    [Test]
    public async Task AnOptionIsChosenOnceTheListHasOpened()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes[0]);
        _app.In(250, () => _app.Add(Choice("Small", 40), Choice("Medium", 60), Choice("Large", 80)));
        FoundOption? found = null;
        long ms = await Took(async () => found = await w.FindOptionAsync("Medium", 1500, CancellationToken.None));
        Assert.That(found?.Option?.Title, Is.EqualTo("Medium"));
        Assert.That(ms, Is.InRange(250, 500));
    }

    [Test]
    public async Task OfOptionsThatHoldTheWordsOnlyASingleOneIsChosen()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes[0]);
        _app.Add(Choice("A4 (210 x 297)", 40), Choice("A5 portrait", 60), Choice("A5 landscape", 80));
        Assert.That((await w.FindOptionAsync("A4", 1500, CancellationToken.None)).Option?.Title, Is.EqualTo("A4 (210 x 297)"));

        var several = await w.FindOptionAsync("A5", 1500, CancellationToken.None);
        Assert.That(several.Option, Is.Null);
        Assert.That(several.Offered, Is.EqualTo(new[] { "A4 (210 x 297)", "A5 portrait", "A5 landscape" }), "the model gets the choices, and not the buttons that were there before");
    }

    [Test]
    public async Task AnOptionFurtherDownInALongListIsFoundAsSoonAsTheListIsThere()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes[0]);
        _app.In(100, () =>
        {
            _app.Add(Choice("Afaan", 40), Choice("Afrikaans", 60));
            _app.Below.AddRange([ScriptedApp.Unseen("Dutch (Belgium)"), ScriptedApp.Unseen("Dutch (Netherlands)"), ScriptedApp.Unseen("Zulu")]);
        });
        FoundOption? found = null;
        long ms = await Took(async () => found = await w.FindOptionAsync("Zulu", 1500, CancellationToken.None));
        Assert.That(found?.Option?.Title, Is.EqualTo("Zulu"));
        Assert.That(ms, Is.LessThan(400), "the list stands still, so nothing more will come into view");

        var several = await w.FindOptionAsync("Dutch", 1500, CancellationToken.None);
        Assert.That(several.Option, Is.Null, "two of them");
        Assert.That(several.Offered, Is.EqualTo(new[] { "Afaan", "Afrikaans", "Dutch (Belgium)", "Dutch (Netherlands)", "Zulu" }));
    }

    /// <summary>A list of which the app only tells what is in view: 12 rows of 34 pixels.</summary>
    internal sealed class ScrolledList
    {
        public const int Row = 34, Rows = 12, Top = 100;
        private readonly ScriptedApp _app;
        private readonly string[] _names;
        private readonly int _perClick;
        private int _offset;

        public ScrolledList(ScriptedApp app, string[] names, int startsAt = 0, int perClick = 53, bool reusesRows = false, int further = 0)
        {
            (_app, _names, _perClick, ReusesRows) = (app, names, perClick, reusesRows);
            _offset = Math.Min(startsAt * Row + further, End);
            Show();
        }

        /// <summary>A row that goes out of view at one end comes in again at the other, with another name.</summary>
        public bool ReusesRows { get; }
        public List<int> Turns { get; } = [];
        private int End => Math.Max(0, _names.Length * Row - Rows * Row);

        public void Turn(PointD at, int clicks)
        {
            Turns.Add(clicks);
            Assert.That(new RectD(100, Top, 80, Rows * Row).Contains(at), Is.True, "over the list");
            _app.In(30, () =>
            {
                _offset = Math.Clamp(_offset + clicks * _perClick, 0, End);
                Show();
            });
        }

        private void Show()
        {
            _app.Controls.RemoveAll(c => c.InPopup);
            for (int i = 0; i < _names.Length; i++)
            {
                int from = Math.Max(i * Row - _offset, 0), to = Math.Min((i + 1) * Row - _offset, Rows * Row);
                if (to - from >= 4) _app.Add(Button(_names[i], 100, Top + from, h: to - from) with { Role = "ListItem", InPopup = true, Key = ReusesRows ? $"row {i % (Rows + 2)}" : $"entry {i}" });
            }
        }
    }

    private static string[] Hours => [.. Enumerable.Range(0, 24).Select(i => $"{i:00}:00")];

    [TestCase("3:00 PM", 0, "15:00")]
    [TestCase("3 PM", 12, "15:00")]
    [TestCase("9 a.m.", 12, "09:00", Description = "above where the list opened")]
    [TestCase("3:00", 12, null, Description = "15:00 is in view, and 03:00 is further up")]
    [TestCase("3:30 PM", 0, null)]
    public async Task ATimeThatTheListWritesInAnotherWayIsScrolledTo(string words, int startsAt, string? chosen)
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes[0]);
        var list = new ScrolledList(_app, Hours, startsAt);

        var found = await w.FindOptionAsync(words, 1500, CancellationToken.None, wheel: list.Turn);

        Assert.That(found.Option?.Title, Is.EqualTo(chosen), string.Join(" ", list.Turns));
    }

    [Test]
    public async Task ATimeThatCanBeTwoOptionsIsNotChosenThoughOnlyOneIsInView()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes[0]);
        _app.Add(Choice("14:00", 40), Choice("15:00", 60));
        Assert.That((await w.FindOptionAsync("3:00", 1500, CancellationToken.None)).Option?.Title, Is.EqualTo("15:00"));

        _app.Below.Add(ScriptedApp.Unseen("03:00"));
        Assert.That((await w.FindOptionAsync("3:00", 1500, CancellationToken.None)).Option, Is.Null);
        Assert.That((await w.FindOptionAsync("3:00 PM", 1500, CancellationToken.None)).Option?.Title, Is.EqualTo("15:00"));
    }

    private static string[] Sizes => [.. Enumerable.Range(1, 60).Select(i => $"Size {i}")];

    [TestCase("Size 5", 0, 53, false, 0)]
    [TestCase("Size 13", 0, 53, false, 1)]
    [TestCase("Size 57", 0, 53, false, 6)]
    [TestCase("Size 57", 0, 53, true, 6)]
    [TestCase("Size 60", 30, 53, false, 4)]
    [TestCase("Size 2", 30, 53, false, 12, Description = "above where the list opened, so its end comes first")]
    [TestCase("Size 2", 30, 53, true, 12)]
    [TestCase("Size 41", 0, 170, false, 20, Description = "a click goes five rows")]
    [TestCase("Size 14", 0, 400, false, 20, Description = "a click goes nearly as far as the list is high")]
    [TestCase("Size 3", 45, 400, true, 20)]
    public async Task AnOptionOutOfViewIsScrolledTo(string words, int startsAt, int perClick, bool reusesRows, int mostTurns)
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes[0]);
        var list = new ScrolledList(_app, Sizes, startsAt, perClick, reusesRows);

        var found = await w.FindOptionAsync(words, 1500, CancellationToken.None, wheel: list.Turn);

        Assert.That(found.Option?.Title, Is.EqualTo(words), string.Join(" ", list.Turns));
        Assert.That(found.Option, Is.EqualTo(_app.Controls.Single(c => c.Title == words)).Using<AXNodeSnapshot>((a, b) => a.Frame == b.Frame ? 0 : 1), "it stands still where it is told to be");
        Assert.That(list.Turns, Has.Count.LessThanOrEqualTo(mostTurns));
    }

    [TestCase(0, 53)]
    [TestCase(20, 53)]
    [TestCase(20, 170)]
    [TestCase(45, 400)]
    public async Task ForAnOptionThatIsNotThere_TheWholeListIsTold(int startsAt, int perClick)
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes[0]);
        var list = new ScrolledList(_app, Sizes, startsAt, perClick);

        var found = await w.FindOptionAsync("Height 9", 1500, CancellationToken.None, wheel: list.Turn);

        Assert.That(found, Is.EqualTo(new { Option = (AXNodeSnapshot?)null, GoesOn = false, HasClosed = false }).Using<FoundOption, object>((a, _) => a is { Option: null, GoesOn: false, HasClosed: false }));
        Assert.That(found.Offered, Is.EqualTo(Sizes), string.Join(" ", list.Turns));
    }

    [Test]
    public async Task AShortListIsKnownToBeWholeInAMoment()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes[0]);
        var list = new ScrolledList(_app, ["Small", "Medium", "Large"]);
        FoundOption? found = null;
        long ms = await Took(async () => found = await w.FindOptionAsync("Huge", 1500, CancellationToken.None, wheel: list.Turn));
        Assert.That(found?.Offered, Is.EqualTo(new[] { "Small", "Medium", "Large" }));
        Assert.That(ms, Is.LessThan(1000));
    }

    /// <summary>The click on it would be a click at the edge of the list, where the place of a row is not told exactly.</summary>
    [TestCase("Size 13", 10, 53, 1, 34, Description = "10 of its 34 pixels show below")]
    [TestCase("Size 1", 20, 53, -1, 34, Description = "14 show above")]
    [TestCase("Size 13", 30, 53, 0, 30, Description = "enough shows")]
    [TestCase("Size 13", 10, 0, 1, 10, Description = "the list does not move: it is as it is")]
    public async Task AnOptionThatIsCutOff_IsBroughtIntoViewBeforeItIsChosen(string words, int further, int perClick, int turn, int shows)
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes[0]);
        var list = new ScrolledList(_app, Sizes, further: further, perClick: perClick);

        var found = await w.FindOptionAsync(words, 1500, CancellationToken.None, wheel: list.Turn);

        Assert.That(found.Option?.H, Is.EqualTo(shows), found.Option?.Title);
        Assert.That(list.Turns, Is.EqualTo(turn == 0 ? new int[0] : [turn]));
        Assert.That(found.Offered, Does.Contain("Size 12").And.Contain("Size 13").Or.Contain("Size 1"));
    }

    /// <summary>On a busy machine there is one look at the list, and then the time to wait for more is over.</summary>
    [Test]
    public async Task ASlowListIsScrolledAllTheSame()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes[0]);
        var list = new ScrolledList(_app, Sizes);
        _app.ReadingMs = 400;
        Assert.That((await w.FindOptionAsync("Size 27", 700, CancellationToken.None, wheel: list.Turn)).Option?.Title, Is.EqualTo("Size 27"));
    }

    /// <summary>"German" alone could be either, and only the whole list says that there are two.</summary>
    [TestCase("German", null)]
    [TestCase("Dutch", "Dutch (Belgium)")]
    [TestCase("German (Germany)", "German (Germany)")]
    [TestCase("Zell", "Zell", Description = "'Upper Zell' is in view")]
    [TestCase("Berg", null, Description = "'Upper Berg' is in view, and 'Lower Berg' is not")]
    [TestCase("Moor", "Upper Moor")]
    [TestCase("13", "Size 13")]
    public async Task AnOptionThatOnlyHoldsTheWordsIsTakenWhenThereIsNoOther(string words, string? chosen)
    {
        var names = Sizes;
        (names[14], names[25], names[55]) = ("Dutch (Belgium)", "German (Austria)", "German (Germany)");
        (names[2], names[40], names[3], names[41], names[4]) = ("Upper Zell", "Zell", "Upper Berg", "Lower Berg", "Upper Moor");
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes[0]);
        var list = new ScrolledList(_app, names);

        var found = await w.FindOptionAsync(words, 1500, CancellationToken.None, wheel: list.Turn);

        Assert.That(found.Option?.Title, Is.EqualTo(chosen));
        if (chosen is null) Assert.That(found.Offered, Is.EqualTo(names));
    }

    /// <summary>Here the app tells the whole list, also what is out of view, so nothing has to be scrolled.</summary>
    [TestCase("Zell", "Zell")]
    [TestCase("Berg", null)]
    [TestCase("Moor", "Upper Moor")]
    [TestCase("Friday", "Friday 8 January", Description = "it begins with the words, and the next one is not in view")]
    [TestCase("4", "4", Description = "'4 guests' is in view")]
    public async Task AnOptionOfTheVeryNameComesBeforeALongerOneInView(string words, string? chosen)
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes[0]);
        _app.Add(Choice("Upper Zell", 40), Choice("Upper Berg", 60), Choice("Upper Moor", 80), Choice("Friday 8 January", 100), Choice("4 guests", 120));
        _app.Below.AddRange([ScriptedApp.Unseen("Lower Berg"), ScriptedApp.Unseen("Zell"), ScriptedApp.Unseen("Friday 15 January"), ScriptedApp.Unseen("4")]);
        var found = await w.FindOptionAsync(words, 1500, CancellationToken.None, wheel: (_, _) => Assert.Fail("scrolled"));
        Assert.That(found.Option?.Title, Is.EqualTo(chosen));
        if (chosen is null) Assert.That(found.Offered, Does.Contain("Upper Berg").And.Contain("Lower Berg"));
    }

    [Test]
    public async Task AListThatTheWheelCloses_IsToldToBeGone()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes[0]);
        _app.Add(Choice("Small", 100), Choice("Medium", 120), Choice("Large", 140));
        var found = await w.FindOptionAsync("Huge", 1500, CancellationToken.None, wheel: (_, _) => _app.In(20, () => _app.Controls.RemoveAll(c => c.InPopup)));
        Assert.That((found.Option, found.HasClosed), Is.EqualTo(((AXNodeSnapshot?)null, true)));
        Assert.That(found.Offered, Is.EqualTo(new[] { "Small", "Medium", "Large" }));
    }

    [TestCase("Huge", null)]
    [TestCase("Berg", "Upper Berg")]
    public async Task WhenTheWheelMovesThePageAndNotTheList_ItIsTurnedBack(string words, string? chosen)
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes[0]);
        _app.Add(Choice("Small", 100), Choice("Upper Berg", 120), Choice("Large", 140));
        var turns = new List<int>();
        var found = await w.FindOptionAsync(words, 1500, CancellationToken.None, wheel: (_, clicks) =>
        {
            turns.Add(clicks);
            _app.In(20, () => _app.Set([.. _app.Controls.Select(c => c with { Y = c.Y - clicks * 10 })]));
        });
        Assert.That(found.Option?.Title, Is.EqualTo(chosen));
        Assert.That(found.Option?.Y, Is.EqualTo(chosen is null ? null : 120));
        Assert.That(turns, Has.Count.EqualTo(2));
        Assert.That(turns.Sum(), Is.Zero);
    }

    [Test]
    public async Task WhereNoListOpens_TheOtherButtonsOfTheDialogAreNotItsOptions()
    {
        _app.Add(Button("Reset", 300, 300), Button("Cancel", 400, 300));
        var w = _app.Watch();
        w.BeforeInput(Expected.Nothing, w.Seen.Nodes[0]);
        var found = await w.FindOptionAsync("German (Germany)", 1500, CancellationToken.None);
        Assert.That(found.Option, Is.Null);
        Assert.That(found.Offered, Is.Empty);
    }

    [Test]
    public void AFieldIsReadBackAfterItWasSet()
    {
        _app.Add(Field("City", 300, 300, "Paris"));
        var w = _app.Watch();
        var field = w.Seen.Nodes.First(n => n.Title == "City");
        _app.Change("City", c => c with { Value = "Rome" });
        Assert.That(w.ReadValue(field), Is.EqualTo("Rome"));
        _app.Remove("City");
        Assert.That(w.ReadValue(field), Is.Null);
    }

    // ---------------- did it answer? ----------------

    [Test]
    public async Task WhetherAPressDidAnythingIsKnownAfterwards()
    {
        var w = _app.Watch();
        Assert.That(w.Answered, Is.Null, "nothing was pressed yet");
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        await w.SettleAsync(CancellationToken.None);
        Assert.That(w.Answered, Is.False);

        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        _app.In(100, () => _app.Add(Text("Created", 300, 300)));
        await w.SettleAsync(CancellationToken.None);
        Assert.That(w.Answered, Is.True);
    }

    [Test]
    public async Task AnAppThatWasOpenAlreadyIsNotWaitedForLikeOneThatStarts()
    {
        var w = _app.Watch();
        w.BeforeInput(Expected.Window);
        w.AfterInput(Expected.Nothing);
        Assert.That(await Took(() => w.EffectAsync(null, CancellationToken.None)), Is.Zero);
    }

    [Test]
    public void AClickInTextOnlyMovesTheCursor()
    {
        _app.Set(Field("Name", 300, 300), new AXNodeSnapshot(0, "Document", "Letter", null, 0, 100, 900, 600, IsEnabled: true) { Key = "doc" }, Button("Save", 10, 10));
        var w = _app.Watch();
        Assert.That(w.IsInText(w.Seen.Nodes.First(n => n.Title == "Name"), null), Is.True);
        Assert.That(w.IsInText(null, new PointD(500, 600)), Is.True);
        Assert.That(w.IsInText(w.Seen.Nodes.First(n => n.Title == "Save"), null), Is.False);

        _app.PageFrame = new RectD(0, 100, 900, 600);
        w = _app.Watch();
        Assert.That(w.IsInText(null, new PointD(500, 600)), Is.False, "in a browser the document is the page, and a click there may do anything");
    }

    // ---------------- what is told afterwards ----------------

    [Test]
    public void WhatIsOutsideThePictureIsNamedOnceAndNotWithoutEnd()
    {
        static List<AXNodeSnapshot> Below(int count) => [.. Enumerable.Range(0, count).Select(i => Button($"Link {i}", 0, 900 + i))];
        static List<AXNodeSnapshot> Above(int count) => [.. Enumerable.Range(0, count).Select(i => Button($"Row {i}", 0, -40 - i) with { IsAbove = true })];
        static (int Below, int Above) Named(params AXNodeSnapshot[] rest)
        {
            string told = ScreenReceipt.OutsideThePicture(rest)!;
            return (told.Split("'Link ").Length - 1, told.Split("'Row ").Length - 1);
        }

        Assert.That(ScreenReceipt.OutsideThePicture([]), Is.Null);
        Assert.That(ScreenReceipt.OutsideThePicture([Button("", 0, 0), Button("•", 0, 0)]), Is.Null, "nothing the model could name");
        Assert.That(ScreenReceipt.OutsideThePicture([Button("Terms", 0, 900), Button("Terms", 0, 940), Button("Help", 0, 980)]), Is.EqualTo(
            "FURTHER DOWN THE PAGE, not in the picture (3 controls; `press` scrolls to them): 'Terms', 'Help'"));
        Assert.That(ScreenReceipt.OutsideThePicture([Button("Help", 0, 980), Button("Filters", 0, -20) with { IsAbove = true }, Button("Sort", 0, -60) with { IsAbove = true }]), Is.EqualTo(
            "FURTHER DOWN THE PAGE, not in the picture (1 controls; `press` scrolls to them): 'Help'\nFURTHER UP THE PAGE, not in the picture (2 controls; `press` scrolls to them): 'Filters', 'Sort'"));
        Assert.That(ScreenReceipt.OutsideThePicture([Button("Filters", 0, -20) with { IsAbove = true }]), Does.StartWith("FURTHER UP THE PAGE"));
        Assert.That(Named([.. Below(80), .. Above(80)]), Is.EqualTo((30, 10)));
        Assert.That(Named([.. Below(5), .. Above(80)]), Is.EqualTo((5, 25)), "there is room for more of what is above");

        string all = ScreenReceipt.OutsideThePicture([.. Enumerable.Range(0, 269).Select(i => ScriptedApp.Unseen($"Language {i}"))])!;
        Assert.That(all, Does.StartWith("MORE IN THE OPEN LIST, by name only (269 entries; `press` chooses one, also when it is out of view): 'Language 0', "));
        Assert.That(all, Does.EndWith("'Language 268'"), "a list to choose from is told whole");
    }

    [Test]
    public async Task AMessageThatWentAwayAgainIsStillTold()
    {
        _app.Add(Box("Dark mode", 300, 300));
        var w = _app.Watch();
        w.BeforeInput(Expected.Change, w.Seen.Nodes[0]);
        _app.In(60, () => { _app.Add(Text("Copied to clipboard", 400, 650)); _app.Change("Dark mode", c => c with { Value = "on" }); });
        await w.SettleAsync(CancellationToken.None);
        _app.Remove("Copied to clipboard");
        _app.Remove("Print");
        Assert.That(w.Receipt(_app.CaptureFrontmostSnapshot(120)), Is.EqualTo(
            ScreenReceipt.Heading + "a message came and went before this picture: 'Copied to clipboard'; gone: 'Print'; changed: 'Dark mode' is now on"));
    }

    /// <summary>"Find All" and "Close" in one reply: the window said why it found nothing, and was closed before anyone could read it.</summary>
    [Test]
    public void WhatAWindowSaidBeforeTheNextStepClosedItIsStillTold()
    {
        var find = new OpenDialog("Find", new RectD(200, 200, 400, 300));
        static AXNodeSnapshot In(AXNodeSnapshot n) => n with { InPopup = true };
        AXNodeSnapshot[] page = [.. _app.Controls], window = [In(Text("Look for", 210, 220)), In(Field("Words", 300, 220)), In(Button("Find All", 210, 400)), In(Button("Close", 400, 400)), In(Text("Match case", 210, 260))];
        var w = _app.Watch(withPicture: false);
        _app.Dialogs.Add(find);
        _app.Set([.. page, .. window]);
        w.EnsureFresh(-1);
        _app.Set([.. page, .. window, In(Text("Search key not found", 210, 300))]);
        w.EnsureFresh(-1);
        _app.Dialogs.Clear();
        _app.Set(page);

        Assert.That(w.Receipt(_app.CaptureFrontmostSnapshot(120)), Is.EqualTo(ScreenReceipt.Heading + "a message came and went before this picture: 'Search key not found'"));
    }

    /// <summary>The labels of a side bar that changed twice, or of a page that only led to the next one, are no messages.</summary>
    [Test]
    public void WhatWasOnlyPassedThroughIsNoMessage()
    {
        AXNodeSnapshot[] page = [.. _app.Controls];
        var w = _app.Watch(withPicture: false);
        _app.Set([.. page, .. Enumerable.Range(0, 6).Select(i => Text($"Label {i}", 600, 100 + i * 30))]);
        w.EnsureFresh(-1);
        _app.Set([.. page, Button("Edit Formula", 600, 100)]);
        w.EnsureFresh(-1);
        _app.Set(page);
        Assert.That(w.Receipt(_app.CaptureFrontmostSnapshot(120)), Is.EqualTo(ScreenReceipt.Heading + "nothing yet"));
    }

    [Test]
    public void ATitleThatIsAllThatChangedIsTold()
    {
        _app.Title = "\u25CF Notes";
        var w = _app.Watch();
        _app.Title = "Notes";
        Assert.That(w.Receipt(_app.CaptureFrontmostSnapshot(120)), Is.EqualTo(ScreenReceipt.Heading + "only the window's title: it was \"\u25CF Notes\" and is \"Notes\" now"));
        _app.Add(Button("Later", 300, 300));
        Assert.That(w.Receipt(_app.CaptureFrontmostSnapshot(120)), Is.EqualTo(ScreenReceipt.Heading + "appeared: 'Later'"), "the window line in the list says the rest");
    }

    // ---------------- whether the pointer is still needed ----------------

    private static void PressOn(ScreenWatch w, string name) => w.BeforeInput(Expected.Change, w.Now.Nodes.First(n => n.Title == name));

    [Test]
    public async Task AMenuIsMoreThanWasThereAndAnotherPageIsNot()
    {
        _app.Add(Button("Open menu", 10, 60), Button("Search", 10, 90));
        var w = _app.Watch();
        PressOn(w, "Open menu");
        _app.In(60, () =>
        {
            _app.Remove("Open menu");
            _app.Add(Button("Close menu", 10, 60), Button("Rename", 10, 120), Button("Delete", 10, 150));
        });
        await w.SettleAsync(default);
        Assert.That(w.BroughtMore, Is.True);
        PressOn(w, "Rename");
        _app.In(60, () => { _app.Remove("Rename"); _app.Remove("Delete"); });
        await w.SettleAsync(default);
        Assert.That(w.BroughtMore, Is.False, "it has closed");
        PressOn(w, "Search");
        _app.In(60, () => _app.Set([.. Enumerable.Range(0, 5).Select(i => Button($"Result {i}", 100, 100 + i * 40))]));
        await w.SettleAsync(default);
        Assert.That(w.BroughtMore, Is.False, "another page");
        PressOn(w, "Result 1");
        _app.In(60, () => { _app.Title = "Result 1"; _app.Add(Button("Back", 10, 10)); });
        await w.SettleAsync(default);
        Assert.That(w.BroughtMore, Is.False, "another window");
    }

    /// <summary>Straight from one open menu to the next one. The first closes with all it held, and the page is there as before.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task TheNextMenuTakesThePlaceOfTheOneBeforeIt(bool looksBetween)
    {
        string[] first = ["Save", "Print", "Share", "Export"], second = ["Undo", "Copy", "Paste"];
        _app.Set(Button("File", 10, 60), Button("Edit", 100, 60), Button("Search", 10, 700), Button("Help", 100, 700));
        var w = _app.Watch();
        void Look() { if (looksBetween) w.Show(_app.CaptureFrontmostSnapshot(120), [], 120); }
        PressOn(w, "File");
        _app.In(60, () => _app.Add([.. first.Select((name, i) => Button(name, 10, 90 + i * 30))]));
        await w.SettleAsync(default);
        Assert.That(w.BroughtMore, Is.True);
        Look();
        PressOn(w, "Edit");
        _app.In(60, () =>
        {
            foreach (string name in first) _app.Remove(name);
            _app.Add([.. second.Select((name, i) => Button(name, 100, 90 + i * 30))]);
        });
        await w.SettleAsync(default);
        Assert.That(w.BroughtMore, Is.True);
        Look();
        PressOn(w, "Copy");
        _app.In(60, () => _app.Set([.. Enumerable.Range(0, 5).Select(i => Button($"Result {i}", 100, 100 + i * 40))]));
        await w.SettleAsync(default);
        Assert.That(w.BroughtMore, Is.False, "another page");
    }

    [Test]
    public async Task WhatAnUnfinishedReadingLeavesOutIsNotTakenForGone()
    {
        _app.Set([.. Enumerable.Range(0, 6).Select(i => Button($"Row {i}", 10, 60 + i * 40))]);
        var w = _app.Watch();
        PressOn(w, "Row 0");
        _app.In(60, () =>
        {
            for (int row = 2; row < 6; row++) _app.Remove($"Row {row}");
            _app.Add(Button("Rename", 200, 60), Button("Delete", 200, 90));
            _app.Busy = true;
        });
        await w.SettleAsync(default);
        Assert.That(w.BroughtMore, Is.True);
    }

    /// <summary>A day chosen in a calendar closes it, and what comes then does not need the pointer.</summary>
    [Test]
    public async Task WhatWasChosenInAMenuIsNoOtherMenu()
    {
        _app.Set(Button("Date", 10, 60), Button("Search", 10, 700), Button("Help", 100, 700));
        var w = _app.Watch();
        PressOn(w, "Date");
        _app.In(60, () => _app.Add([.. Enumerable.Range(1, 5).Select(day => Button($"{day} June", 10, 90 + day * 30))]));
        await w.SettleAsync(default);
        Assert.That(w.BroughtMore, Is.True);
        w.Show(_app.CaptureFrontmostSnapshot(120), [], 120);
        PressOn(w, "3 June");
        _app.In(60, () =>
        {
            for (int day = 1; day < 6; day++) _app.Remove($"{day} June");
            _app.Add(Button("Clear the date", 200, 60));
        });
        await w.SettleAsync(default);
        Assert.That(w.BroughtMore, Is.False);
    }
}
