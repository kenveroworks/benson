using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>"Watch me do this": what starts it, what ends it, and what is noted meanwhile.</summary>
[TestFixture]
public sealed class WatchMeTests
{
    // ---------------- the words ----------------

    [TestCase("watch me do this")]
    [TestCase("Watch me.")]
    [TestCase("Hey Benson, watch me do my invoices")]
    [TestCase("okay so can you watch me send the weekly report")]
    [TestCase("Benson, watch how I do this")]
    [TestCase("watch what I do")]
    [TestCase("I want you to watch how I file an expense")]
    [TestCase("let me show you how I do it")]
    [TestCase("I'll show you how to export the numbers")]
    [TestCase("I'm going to teach you how I book a room")]
    [TestCase("Let me teach you a new skill")]
    [TestCase("can I show you a task")]
    [TestCase("learn how I do my timesheet")]
    [TestCase("learn this from me")]
    [TestCase("please observe me while I sort these files")]
    [TestCase("see how I do this one")]
    public void ItStarts(string said) => Assert.That(ShowingOrders.Starts(said), Is.True, said);

    [TestCase("watch me by Jason Derulo")]
    [TestCase("watch the news")]
    [TestCase("watch this video")]
    [TestCase("show me how to export the numbers")]
    [TestCase("can you show me how you do that")]
    [TestCase("teach me how to juggle")]
    [TestCase("tell me when the download is done")]
    [TestCase("keep an eye on the build")]
    [TestCase("learn more about sourdough")]
    [TestCase("open the watch app")]
    [TestCase("did I show you how to do it")]
    [TestCase("send Anna watch me later")]
    [TestCase("make a skill called gym time")]
    [TestCase("look up flights to Lisbon")]
    [TestCase("see what is on my calendar")]
    public void ItDoesNotStart(string said) => Assert.That(ShowingOrders.Starts(said), Is.False, said);

    [TestCase("remember what I'm about to do")]
    [TestCase("copy what I do now")]
    [TestCase("record my steps for this")]
    [TestCase("follow along while I do the taxes")]
    public void OtherWordsLeaveItToTheModel(string said)
    {
        Assert.That(ShowingOrders.Starts(said), Is.False, said);
        Assert.That(ShowingOrders.MayStart(said), Is.True, said);
    }

    [TestCase("done", ShowingOrder.Done)]
    [TestCase("Okay, I'm done.", ShowingOrder.Done)]
    [TestCase("that's it", ShowingOrder.Done)]
    [TestCase("and that was it", ShowingOrder.Done)]
    [TestCase("That's everything, thanks", ShowingOrder.Done)]
    [TestCase("stop watching", ShowingOrder.Done)]
    [TestCase("all finished now", ShowingOrder.Done)]
    [TestCase("that is all for now, thank you", ShowingOrder.Done)]
    [TestCase("Benson, you can stop now", ShowingOrder.Done)]
    [TestCase("pause", ShowingOrder.Pause)]
    [TestCase("hold on a second", ShowingOrder.Pause)]
    [TestCase("don't watch this", ShowingOrder.Pause)]
    [TestCase("wait", ShowingOrder.Pause)]
    [TestCase("okay go on", ShowingOrder.GoOn)]
    [TestCase("continue", ShowingOrder.GoOn)]
    [TestCase("you can watch again", ShowingOrder.GoOn)]
    [TestCase("cancel that", ShowingOrder.Drop)]
    [TestCase("never mind", ShowingOrder.Drop)]
    [TestCase("forget it", ShowingOrder.Drop)]
    [TestCase("let's start over", ShowingOrder.Again)]
    [TestCase("start again from the beginning", ShowingOrder.Again)]
    public void WhileItWatches_AFewWordsAreForIt(string said, ShowingOrder order) => Assert.That(ShowingOrders.Read(said), Is.EqualTo(order), said);

    [TestCase("I'm done with Anna's mail, now Tom's")]
    [TestCase("I always pick the newest one")]
    [TestCase("scratch that, wrong button")]
    [TestCase("then I stop the timer")]
    [TestCase("this is the important part")]
    [TestCase("wait for the green tick here")]
    [TestCase("never send it before Friday")]
    [TestCase("click on finish order when it's complete")]
    [TestCase("this is my list")]
    [TestCase("if it says cancel, press that")]
    [TestCase("I forget the name of this one every time")]
    public void EverythingElseIsARemark(string said) => Assert.That(ShowingOrders.Read(said), Is.Null, said);

    // ---------------- the keys ----------------

    [Test]
    public void WhichLetterWasTypedIsNeverTold()
    {
        var letter = HandMove.OfKey("p", writes: true, [], shift: true, 5)!;
        Assert.That(letter.Kind, Is.EqualTo(HandMoveKind.Typed));
        Assert.That(letter.Keys, Is.Null);
        Assert.That(HandMove.OfKey("backspace", true, [], false, 5)!.Kind, Is.EqualTo(HandMoveKind.Typed));
        Assert.That(HandMove.OfKey("t", true, ["ctrl"], false, 5)!.Keys, Is.EqualTo(new[] { "ctrl", "t" }));
        Assert.That(HandMove.OfKey("tab", false, [], true, 5)!.Keys, Is.EqualTo(new[] { "shift", "tab" }));
        Assert.That(HandMove.OfKey("f5", false, [], false, 5)!.Keys, Is.EqualTo(new[] { "f5" }));
        Assert.That(HandMove.OfKey(null, false, [], true, 5), Is.Null);
    }

    // ---------------- the notes ----------------

    /// <summary>A person at a desk: what they do comes with the pauses that people make.</summary>
    private sealed class Person : IShownScreen
    {
        public ShownTask Task { get; }
        public long Now = 100_000;
        public string App = "Mail", Title = "Inbox", FieldLabel = "", FieldValue = "";
        public int Pid = 7;
        public string? Page, Bar;
        public bool HasField, IsSecret, HidesApp, ReadsNothing;
        public Dictionary<(int, int), HitTestResult> Things { get; } = [];
        public List<AXNodeSnapshot> Nodes { get; } = [];
        public Dictionary<(int, int), string> Words { get; } = [];
        public int FieldReads;

        public Person() => Task = new ShownTask(this, () => Now);

        public RunningAppInfo Front() => new(Pid, App, App.ToLowerInvariant());
        public HitTestResult? At(PointD p) => Things.GetValueOrDefault(((int)p.X, (int)p.Y));
        public bool IsBenson(int pid) => pid == 1;
        public bool IsHidden(string? app, string? process, int pid) => HidesApp || app == "Bank";
        public bool IsPrivateField() => IsSecret;
        public FocusedField? Field() { FieldReads++; return HasField && !IsSecret && !ReadsNothing ? new(FieldValue, FieldLabel) : null; }
        public AddressField? AddressBar(RunningAppInfo app) => Bar is null ? null : new(Bar);
        public string Window(RunningAppInfo app) => Title;
        public string? Address(RunningAppInfo app) => Page;
        public AccessibilitySnapshot Controls() => new(Pid, App, "", Title, null, Nodes, []);
        public string? WordsAt(PointD p) => Words.GetValueOrDefault(((int)p.X, (int)p.Y));

        public Person Begin() { Task.Begin(); return this; }

        public void Wait(int ms)
        {
            long until = Now + ms;
            while (Task.NextLookIn() is { } next && Now + next <= until) { Now += Math.Max(1, next); Task.Look(); }
            Now = until;
        }

        public HitTestResult Thing(int x, int y, string name, string role = "Button", string? app = null, int? pid = null, bool isPassword = false) =>
            Things[(x, y)] = new(pid ?? Pid, app ?? App, "", role, name, new RectD(x - 10, y - 10, 20, 20), isPassword);

        public void Press(int x, int y, int thenMs = 900) { Task.Take(new(HandMoveKind.Press, Now, new(x, y))); Wait(thenMs); }
        public void Key(params string[] keys) { Task.Take(new(HandMoveKind.Keys, Now, Keys: keys)); Wait(700); }

        /// <summary>One key after the other, as fast as people type.</summary>
        public void Type(string text, int eachMs = 90, int thenMs = 600)
        {
            foreach (char c in text)
            {
                Task.Take(new(HandMoveKind.Typed, Now));
                if (Bar is not null) Bar += c; else FieldValue += c;
                Wait(eachMs);
            }
            Wait(thenMs);
        }

        public string[] Notes() { Task.End(); return [.. Task.InWords().Split('\n')]; }
    }

    [Test]
    public void AMessageIsNotedStepByStep_WithWhatWasSaidMeanwhile()
    {
        var p = new Person().Begin();
        p.Thing(10, 10, "New mail");
        p.Thing(50, 50, "To", "Edit");
        p.Press(10, 10);
        (p.HasField, p.FieldLabel) = (true, "To");
        p.Press(50, 50);
        p.Type("anna");
        p.Task.Say("I always send it to Anna");
        p.Key("tab");
        (p.FieldLabel, p.FieldValue) = ("Subject", "");
        p.Wait(500);
        p.Type("Weekly report");
        p.Key("ctrl", "enter");
        string[] notes = p.Notes();
        Assert.That(p.Task.Steps.Select(static s => s.Op), Is.EqualTo(new[] { "press", "press", "fill", "key", "fill", "hotkey" }), string.Join('\n', notes));
        Assert.That(p.Task.Steps[2].Text, Is.EqualTo("anna"));
        Assert.That(p.Task.Steps[4].Label, Is.EqualTo("Subject"));
        Assert.That(notes[0], Is.EqualTo("In Mail:"));
        Assert.That(notes, Does.Contain("You said: \u201CI always send it to Anna\u201D"));
        Assert.That(p.Task.ForModel(), Does.Contain("Weekly report"));
    }

    [Test]
    public void AFieldThatHadTextOnlyGivesWhatWasAdded()
    {
        var p = new Person { HasField = true, FieldLabel = "Notes", FieldValue = "Monday\nTuesday\n" }.Begin();
        p.Type("Wednesday");
        p.Notes();
        Assert.That(p.Task.Steps.Single(), Is.EqualTo(new SemanticStep("type_text") { Text = "Wednesday", App = "Mail", NeedsFocus = p.Task.Steps[0].NeedsFocus }));
    }

    [Test]
    public void EnterRightAfterTheLastLetter_StillGivesTheText_AlsoWhenTheFieldIsEmptiedByIt()
    {
        var p = new Person { HasField = true, FieldLabel = "Message" }.Begin();
        p.Type("see you at noon", eachMs: 100, thenMs: 0);
        p.FieldValue = "";
        p.Key("enter");
        p.Notes();
        Assert.That(p.Task.Steps[0].Text, Does.StartWith("see you at noo"));
        Assert.That(p.Task.Steps[^1].Key, Is.EqualTo("enter"));
    }

    [Test]
    public void APasswordIsNeverRead()
    {
        var p = new Person { HasField = true, IsSecret = true, FieldLabel = "Password", FieldValue = "" }.Begin();
        p.Thing(10, 10, "Password", "Edit", isPassword: true);
        p.Press(10, 10);
        int before = p.FieldReads;
        p.Type("hunter2hunter2");
        p.Key("enter");
        string all = string.Join('\n', p.Notes()) + p.Task.ForModel();
        Assert.That(all, Does.Not.Contain("hunter2"));
        Assert.That(p.Task.Steps.Any(static s => s.Op == "secret"), Is.True, all);
        Assert.That(p.FieldReads, Is.EqualTo(before));
    }

    [Test]
    public void WhereBensonDoesNotLook_NothingIsNotedButThatSomethingWasDone()
    {
        var p = new Person { App = "Bank" }.Begin();
        p.Thing(10, 10, "Account 12345");
        p.HasField = true;
        p.Press(10, 10);
        p.Type("4000 euros");
        string all = string.Join('\n', p.Notes()) + p.Task.ForModel();
        Assert.That(all, Does.Not.Contain("12345").And.Not.Contain("4000").And.Not.Contain("Bank"));
        Assert.That(p.Task.Lines, Has.Count.EqualTo(1));
    }

    [Test]
    public void BensonsOwnBarIsNoPartOfTheTask()
    {
        var p = new Person().Begin();
        p.Thing(5, 5, "Pause", app: "Benson", pid: 1);
        p.Press(5, 5);
        Assert.That(p.Task.Count, Is.Zero);
    }

    /// <summary>`open_url` refuses these, so a skill with one would stop at its first step.</summary>
    [TestCase("file:///srv/forms/new%20order.html", "open the file /srv/forms/new order.html")]
    [TestCase("file:///C:/forms/new%20order.html", @"open the file C:\forms\new order.html")]
    [TestCase("chrome://downloads/", "open chrome://downloads/")]
    [TestCase("https://weather.example/today", null)]
    [TestCase("weather.example/a:/b", null)]
    [TestCase("localhost:3000/", null)]
    public void WhatIsNoPageOfTheWeb_IsPutInWords(string address, string? words)
    {
        var step = ((SkillStepBuilder.Built.Step)SkillStepBuilder.Build(new() { Op = "open_url", Url = address })).Value;
        Assert.That(step.Op, Is.EqualTo(words is null ? "open_url" : "look"));
        Assert.That(words is null ? step.Url : step.Command, Is.EqualTo(words ?? address));
    }

    [Test]
    public void AnAddressIsNotedAsThePageItLedTo()
    {
        var p = new Person { App = "Firefox", Page = "https://start.example/", Bar = "" }.Begin();
        p.Type("wea");
        p.Task.Take(new(HandMoveKind.Keys, p.Now, Keys: ["enter"]));
        p.Bar = null;
        p.Wait(1000);
        p.Page = "https://weather.example/today";
        p.Wait(2000);
        p.Notes();
        Assert.That(p.Task.Steps.Single().Op, Is.EqualTo("open_url"));
        Assert.That(p.Task.Steps.Single().Url, Is.EqualTo("https://weather.example/today"));
        Assert.That(p.Task.Steps.Single().Asked, Is.True);
    }

    [Test]
    public void TwoPressesAreADoubleClick_AndADragSaysFromWhereToWhere()
    {
        var p = new Person { App = "Files" }.Begin();
        p.Thing(10, 10, "report.pdf", "ListItem");
        p.Thing(200, 200, "Archive", "ListItem");
        p.Press(10, 10, 150);
        p.Press(10, 10);
        Assert.That(p.Task.Steps.Single().Op, Is.EqualTo("double_click"));
        p.Press(10, 10, 200);
        p.Task.Take(new(HandMoveKind.Drag, p.Now, new(10, 10), new(200, 200)));
        p.Notes();
        Assert.That(p.Task.Steps[^1].Command, Is.EqualTo("drag \u201Creport.pdf\u201D to \u201CArchive\u201D"));
    }

    [Test]
    public void AnotherAppInFrontIsAStep_UnlessAPressInItBroughtItThere()
    {
        var p = new Person().Begin();
        p.Thing(10, 10, "New mail");
        p.Press(10, 10);
        (p.App, p.Pid) = ("Numbers", 8);
        p.Key("win", "2");
        p.Thing(30, 30, "Save");
        p.Press(30, 30);
        p.Notes();
        Assert.That(p.Task.Steps.Select(static s => s.Op), Is.EqualTo(new[] { "press", "hotkey", "open_app", "press" }));
        Assert.That(p.Task.Steps[2].Target, Is.EqualTo("Numbers"));
    }

    [Test]
    public void OneOfSeveralButtonsOfTheSameName_IsNotedWithItsRow()
    {
        var p = new Person { App = "Books" };
        foreach (var (y, who, day) in new[] { (100, "Anna Weber", "09 Dec"), (140, "Lerato Dube", "28 Dec") })
        {
            p.Nodes.Add(ScriptedApp.Text(who, 20, y));
            p.Nodes.Add(ScriptedApp.Text(day, 200, y));
            p.Nodes.Add(ScriptedApp.Button("Bill", 400, y));
        }
        p.Begin();
        p.Wait(400);
        p.Things[(420, 150)] = new(p.Pid, p.App, "", "Button", "Bill", new RectD(400, 140, 80, 24), false);
        p.Press(420, 150);
        Assert.That(p.Notes()[1], Is.EqualTo("1. Click \u201CBill\u201D (in the row \u201CLerato Dube\u201D, \u201C28 Dec\u201D)"));
        Assert.That(p.Task.ForModel(), Does.Contain("28 Dec"));
    }

    [Test]
    public void AButtonThatIsGoneTheMomentItIsPressed_IsStillNotedWithItsRow()
    {
        var p = new Person { App = "Books" };
        foreach (var (y, who) in new[] { (100, "Anna Weber"), (140, "Lerato Dube") })
        {
            p.Nodes.Add(ScriptedApp.Text(who, 20, y));
            p.Nodes.Add(ScriptedApp.Button("Bill", 400, y));
        }
        p.Begin();
        p.Wait(400);
        p.Things[(420, 150)] = new(p.Pid, p.App, "", "Group", "", new RectD(0, 0, 1000, 700), false) { IsContainer = true };
        p.Press(420, 150);
        Assert.That(p.Notes()[1], Is.EqualTo("1. Click \u201CBill\u201D (in the row \u201CLerato Dube\u201D)"));
        Assert.That(p.Task.Steps[0].Near, Is.EqualTo("Lerato Dube"));
    }

    [Test]
    public void WhereAnAppNamesNothing_TheWordsOnTheScreenAreTheName()
    {
        var p = new Person { App = "Game" }.Begin();
        p.Thing(10, 10, "", "Pane");
        p.Words[(10, 10)] = "Play";
        p.Press(10, 10);
        p.Press(300, 300);
        p.Notes();
        Assert.That(p.Task.Steps[0].Label, Is.EqualTo("Play"));
        Assert.That(p.Task.Steps[1].Op, Is.EqualTo("look"));
    }

    [Test]
    public void WhatWasPastedIsInTheNote_AndAKeyIsNot()
    {
        string key = "sk-ant-" + "api03-" + string.Concat(Enumerable.Repeat("aB3dE5fG7h", 9));
        var p = new Person { HasField = true, FieldLabel = "Search" }.Begin();
        p.Task.Take(new(HandMoveKind.Keys, p.Now, Keys: ["ctrl", "v"]));
        p.FieldValue = "invoice 2041";
        p.Wait(800);
        p.FieldValue = "";
        p.Wait(500);
        p.Task.Take(new(HandMoveKind.Scroll, p.Now, Turns: -2));
        p.Wait(500);
        p.Task.Take(new(HandMoveKind.Keys, p.Now, Keys: ["ctrl", "v"]));
        p.FieldValue = key;
        p.Wait(800);
        string all = string.Join('\n', p.Notes()) + p.Task.ForModel();
        Assert.That(all, Does.Contain("invoice 2041"));
        Assert.That(all, Does.Not.Contain(key));
    }

    [Test]
    public void ScrollingAndTheSameKeyAgainAreOneLine()
    {
        var p = new Person().Begin();
        for (int i = 0; i < 5; i++) { p.Task.Take(new(HandMoveKind.Scroll, p.Now, Turns: -1)); p.Wait(80); }
        for (int i = 0; i < 3; i++) p.Key("down");
        Assert.That(p.Task.Lines, Has.Count.EqualTo(2));
        Assert.That(p.Task.Lines[0].Step!.Dy, Is.EqualTo(-5));
        Assert.That(p.Task.Lines[1].Times, Is.EqualTo(3));
        Assert.That(p.Task.Steps, Has.Count.EqualTo(4));
    }

    [Test]
    public async Task WhileItIsPausedNothingIsTaken()
    {
        var p = new Person();
        p.Thing(10, 10, "First");
        p.Thing(20, 20, "Private");
        p.Thing(30, 30, "Second");
        var counts = new List<int>();
        var showing = new Showing(new ShownTask(p, static () => Environment.TickCount64), n => { lock (counts) counts.Add(n); }, static () => { });
        showing.Take(new(HandMoveKind.Press, Environment.TickCount64, new(10, 10)));
        showing.IsPaused = true;
        showing.Take(new(HandMoveKind.Press, Environment.TickCount64, new(20, 20)));
        showing.Say("this is not for you");
        showing.IsPaused = false;
        showing.Take(new(HandMoveKind.Press, Environment.TickCount64 + 5000, new(30, 30)));
        var task = await showing.EndAsync();
        Assert.That(task.Steps.Select(static s => s.Label), Is.EqualTo(new[] { "First", "Second" }));
        Assert.That(task.Remarks, Is.Empty);
        lock (counts) Assert.That(counts, Does.Contain(2));
    }

    /// <summary>"I always bill the newest one" sounds like talk with somebody else, and "scroll down" like an order. Now both are about the task.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void WhatIsSaidWhileItWatchesIsHeardInFull_AndNothingOfItIsDone(bool isShown)
    {
        using var ears = new NameCheckTests.Ears { Awake = true };
        int scrolls = 0, dictations = 0;
        ears.Voice.LiveScrollDetected += _ => scrolls++;
        ears.Voice.LiveDictationStarted += _ => dictations++;
        if (isShown) ears.State.Showing = new(0, IsPaused: false);
        ears.Say("I always bill the newest order");
        ears.Say("Benson, scroll down");
        ears.Say("Benson, type in the chat hello there");
        var heard = ears.Heard.ConvertAll(static h => h.Command);
        Assert.That(heard.Any(static h => h.Contains("newest order")), Is.EqualTo(isShown), string.Join(" | ", heard));
        Assert.That(scrolls > 0, Is.EqualTo(!isShown));
        Assert.That(dictations > 0, Is.EqualTo(!isShown));
        if (isShown) Assert.That(heard, Has.One.Contains("scroll down").And.One.Contains("hello there"));
    }
}
