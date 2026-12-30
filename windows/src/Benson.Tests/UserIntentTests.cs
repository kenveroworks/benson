using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;
using static Benson.Tests.NameCheckTests;

namespace Benson.Tests;

/// <summary>
/// What the user meant, where the words alone do not settle it: a word that is an app and a part of the page, closing an
/// app they asked to close, and scrolling while Benson works.
/// </summary>
[TestFixture]
public sealed class UserIntentTests
{
    private sealed class FrontAx(string app, string process) : HeadlessRunTests.StubAx
    {
        public override RunningAppInfo GetFrontmostApp() => new(4242, app, process);
        public override AccessibilitySnapshot CaptureFrontmostSnapshot(int maxElements = 90, int maxDepth = 9, IReadOnlySet<string>? excludedAppNames = null) =>
            new(4242, app, process, "Untitled", new RectD(0, 0, 1280, 720), [], []);
    }

    private static string Plan(bool done, string steps) =>
        $$"""{"say":"{{(done ? "All done." : "")}}","actions":[{{steps}}],"done":{{(done ? "true" : "false")}}}""";

    // MARK: A word that is an app and a part of the page

    [TestCase("Go to my messages.", "messages")]
    [TestCase("open my messages", "messages")]
    [TestCase("take me to the calendar", "calendar")]
    [TestCase("pull up my notes and read the first one", "notes")]
    [TestCase("go to messages", "messages")]
    [TestCase("switch to my mail", "mail")]
    public void GoingToAnEverydayWordMayMeanThePage(string said, string word)
    {
        Assert.That(SpokenPlaces.PartOfPage(said), Is.EqualTo(word));
        Assert.That(SpokenPlaces.TargetToPreOpen(said, new([], new RunningAppInfo(1, "Firefox", "firefox", 1))), Is.Null);
    }

    [TestCase("Open Notes")]
    [TestCase("open Messages")]
    [TestCase("launch Calendar")]
    [TestCase("open iMessage")]
    [TestCase("go to the Messages app")]
    [TestCase("go to YouTube")]
    [TestCase("open Spotify")]
    [TestCase("close my messages")]
    [TestCase("read my messages")]
    [TestCase("go to chess.com")]
    public void NamingTheAppIsNotAPartOfThePage(string said) => Assert.That(SpokenPlaces.PartOfPage(said), Is.Null);

    [TestCase("Firefox", "firefox", true)]
    [TestCase("Text Editor", "gnome-text-editor", false)]
    [CancelAfter(60_000)]
    public async Task TheModelLooksOnlyWhenAWebsiteIsInFront(string app, string process, bool asksTheModel)
    {
        using var rig = new Rig(_ => Plan(true, ""), judge: null, ax: new FrontAx(app, process));
        rig.Brain.HandleUserCommand("go to my calendar");
        if (asksTheModel) await Until(() => !rig.Tasks.IsEmpty, "the task ended");
        await rig.Resting();
        Assert.That(rig.Model.Bodies.Count, asksTheModel ? Is.GreaterThan(0) : Is.Zero);
        if (asksTheModel) Assert.That(rig.Model.Bodies.First(), Does.Contain("a website is in front"));
    }

    // MARK: Closing an app

    [TestCase("Slack", "Slack", "Obviously not that one, close that, I meant the website")]
    [TestCase("Spotify", "Firefox", "can you quit Spotify and then find me a recipe")]
    [TestCase("Visual Studio Code", "Firefox", "shut VS Code and open the docs")]
    [TestCase("WhatsApp", "Firefox", "get rid of whats app")]
    [TestCase("Calculator", "Calculator", "close this app and carry on")]
    [TestCase("WhatsApp", "Firefox", "Close What's Up?")]
    [TestCase("Figma", "Firefox", "quit fig man")]
    public void ClosingWhatTheUserAskedToCloseNeedsNoQuestion(string app, string front, string said)
    {
        foreach (bool tainted in new[] { true, false })
            Assert.That(CloseRisk(app, front, said, tainted), Is.Null);
    }

    /// <summary>Nobody named these. Closing an app does no harm: it asks itself about what is not saved.</summary>
    [TestCase("Slack", "Firefox", "summarise this article")]
    [TestCase("Slack", "Firefox", "close that and open the news")]
    [TestCase("Slack", "Firefox", "close this tab and reply to Anna")]
    [TestCase("Slack", "Firefox", "leave a comment on this")]
    [TestCase("Slack", "Firefox", "")]
    [TestCase("Notes", "Notes", "write that down for me")]
    public void ClosingAnAppThatAsksItselfNeedsNoQuestion(string app, string front, string said) =>
        Assert.That(CloseRisk(app, front, said, tainted: true), Is.Null);

    /// <summary>A browser holds many pages, a terminal may be at work, and who says not to close something is believed.</summary>
    [TestCase("Slack", "Slack", "don't close Slack, just read it")]
    [TestCase("Firefox", "Firefox", "close that tab")]
    [TestCase("Firefox", "Firefox", "close the other page")]
    [TestCase("Firefox", "Firefox", "")]
    [TestCase("Google Chrome", "Slack", "close chest dot com")]
    [TestCase("Windows Terminal", "Firefox", "summarise this article")]
    [TestCase("Konsole", "Notes", "")]
    [TestCase("GNOME Console", "Notes", "")]
    [TestCase("Xfce Terminal", "Notes", "")]
    public void ClosingAnythingElseAfterWebContentAsks(string app, string front, string said) =>
        Assert.That(CloseRisk(app, front, said, tainted: true), Is.Not.Null);

    /// <summary>The recognizer writes "bread" for "Brave". Only the browser in front can be meant by that.</summary>
    [TestCase("Brave Browser", "Brave Browser", "now you can quit bread", false)]
    [TestCase("Brave", "Brave", "now you can quit bread", false)]
    [TestCase("Google Chrome", "Google Chrome", "close crome please", false)]
    [TestCase("Brave Browser", "Notes", "now you can quit bread", true)]
    [TestCase("Brave Browser", "Brave Browser", "quit the music player", true)]
    [TestCase("Firefox", "Firefox", "close the notes", true)]
    public void AMisheardNameOfTheBrowserInFrontIsStillThatBrowser(string app, string front, string said, bool asks) =>
        Assert.That(CloseRisk(app, front, said, tainted: true) is not null, Is.EqualTo(asks));

    /// <summary>"Okay, close ..." is often heard as "I could close ...".</summary>
    [TestCase("I could close app store notes and calculator.", false)]
    [TestCase("could you close App Store, Notes and Calculator", false)]
    [TestCase("I'd like to close the App Store, Notes and the Calculator", false)]
    [TestCase("don't close app store notes or calculator", true)]
    [TestCase("wait before you close app store, notes and calculator", true)]
    [TestCase("let me close app store notes and calculator", true)]
    [TestCase("what is this page about, so I can close it", true)]
    [TestCase("I could close it", true)]
    public void AnAppThatIsNamedIsClosedHoweverTheSentenceBegins(string said, bool asks)
    {
        foreach (string app in new[] { "App Store", "Notes", "Calculator" })
            foreach (string front in new[] { "Firefox", app })
                Assert.That(CloseRisk(app, front, said, tainted: true) is not null, Is.EqualTo(asks), $"{app}, {front} in front");
        Assert.That(CloseRisk("Mail", "Firefox", "I could close app store notes and calculator.", tainted: true), Is.Not.Null, "nobody named it");
        Assert.That(CloseRisk("Firefox", "Notes", "summarise this article", tainted: false), Is.Not.Null);
    }

    /// <summary>A line for each time the user spoke. The newest words about closing decide.</summary>
    [TestCase("Notes", "Firefox", "close those windows please\nnot the terminal, just the notes one", false)]
    [TestCase("Slack", "Slack", "close that\nyes, the other one", false)]
    [TestCase("Slack", "Firefox", "get rid of Slack\nand read me this page", false)]
    [TestCase("Slack", "Slack", "close Slack\nwait, don't close that", true)]
    [TestCase("Firefox", "Slack", "close Slack\nand read me this page", true)]
    [TestCase("Windows Terminal", "Firefox", "quit the terminal\nnow close that tab", true)]
    [TestCase("Windows Terminal", "Firefox", "what is this page about\nand who wrote it", true)]
    [TestCase("Slack", "Firefox", "what is this page about\nand who wrote it", false)]
    public void WhatWasSaidAMomentAgoCountsForClosing(string app, string front, string said, bool asks) =>
        Assert.That(CloseRisk(app, front, said, tainted: true) is not null, Is.EqualTo(asks));

    [TestCase(false)]
    [TestCase(true)]
    [CancelAfter(60_000)]
    public async Task TheCommandBeforeSaysWhatToClose(bool sleepsInBetween)
    {
        bool isSecond = false;
        int steps = 0;
        using var rig = new Rig(_ => isSecond && steps++ == 0 ? Plan(false, """{"op":"close_app","target":"Slack"}""") : Plan(true, ""),
            judge: null, ax: new FrontAx("Notepad", "notepad"));
        rig.Brain.HandleUserCommand("close those windows and tell me when they are gone");
        await Until(() => rig.Tasks.Count == 1, "the first task ended");
        await rig.Resting();
        if (sleepsInBetween) rig.Brain.ForgetOnSleep();
        isSecond = true;
        rig.Brain.HandleUserCommand("I meant just the Slack one");
        await Until(() => rig.Tasks.Count == 2, "the second task ended");
        await rig.Resting();
        Assert.That(rig.Tools.Closed, Is.EqualTo(new[] { "Slack" }));
        Assert.That(rig.Questions, Is.Zero);
    }

    [Test]
    public void ClosingByKeyboardFollowsTheSameRule()
    {
        ActionStep[] ways = [new() { Op = "hotkey", Keys = ["alt", "f4"] }, new() { Op = "ax_menu", Target = "File > Exit" }, new() { Op = "ax_menu", Target = "File > Quit" }];
        foreach (var way in ways)
        {
            SafetyRisk? Risk(string said, string app) => SafetyGate.EvaluateRisk(way, app, app.ToLowerInvariant(), webTainted: true, outbound: new SafetyOutboundContext(UserCommand: said));
            foreach (string said in new[] { "close Slack and go back to the video", "quit this app", "read me this page", "" }) Assert.That(Risk(said, "Slack"), Is.Null, said);
            Assert.That(Risk("don't close Slack yet", "Slack"), Is.Not.Null);
            foreach (string said in new[] { "read me this page", "close that tab", "" }) Assert.That(Risk(said, "Firefox"), Is.Not.Null, said);
            Assert.That(Risk("quit Firefox", "Firefox"), Is.Null);
        }
        // The desktop itself shuts down by it, and this item loses something.
        Assert.That(SafetyGate.EvaluateRisk(ways[0], "File Explorer", "explorer", webTainted: true), Is.Not.Null);
        Assert.That(SafetyGate.EvaluateRisk(new ActionStep { Op = "ax_menu", Target = "File > Quit Without Saving" }, "Slack", "slack", webTainted: true), Is.Not.Null);
    }

    private static SafetyRisk? CloseRisk(string app, string front, string said, bool tainted) => SafetyGate.EvaluateRisk(
        new ActionStep { Op = "close_app", Target = app }, front, front.ToLowerInvariant(), webTainted: tainted,
        outbound: new SafetyOutboundContext(UserCommand: said));

    [Test]
    [CancelAfter(60_000)]
    public async Task BensonClosesTheAppWithItsOwnAction()
    {
        using var rig = new Rig(turn => turn == 1 ? Plan(false, """{"op":"close_app","target":"Slack"}""") : Plan(true, ""),
            judge: null, ax: new FrontAx("Slack", "slack"));
        rig.Brain.HandleUserCommand("close that and tell me when it is gone");
        await Until(() => !rig.Tasks.IsEmpty, "the task ended");
        await rig.Resting();
        Assert.That(rig.Tools.Closed, Is.EqualTo(new[] { "Slack" }));
        Assert.That(rig.Questions, Is.Zero);
    }

    // MARK: Scrolling while Benson works

    [Test]
    [CancelAfter(60_000)]
    public async Task ScrollingDuringATaskMovesThePageAndTheTaskGoesOn()
    {
        Rig? rig = null;
        const string click = """{"op":"click","x":300,"y":200}""";
        // The user scrolls while the model is still planning on the picture from before.
        using (rig = new Rig(turn =>
        {
            if (turn == 1) rig!.Brain.InjectSteeringNote("Scroll down.");
            return turn <= 2 ? Plan(false, click) : Plan(true, "");
        }, judge: null))
        {
            rig.Brain.HandleUserCommand("find the cheapest one and pick it for me");
            await Until(() => !rig.Tasks.IsEmpty, "the task ended");
            await rig.Resting();
            Assert.That(rig.Input.Scrolls, Is.EqualTo(1));
            Assert.That(rig.Input.Clicks, Is.EqualTo(1), "only the click planned on the new picture");
            string second = rig.Model.Bodies.ElementAt(1);
            Assert.That(second, Does.Contain("do not scroll back"));
            Assert.That(second, Does.Not.Contain("then the user said"));
        }
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task MoreThanScrollingIsStillAboutTheTask()
    {
        Rig? rig = null;
        using (rig = new Rig(turn =>
        {
            if (turn == 1) rig!.Brain.InjectSteeringNote("scroll down and pick the blue one");
            return Plan(turn > 1, "");
        }, judge: null))
        {
            rig.Brain.HandleUserCommand("find the cheapest one and pick it for me");
            await Until(() => !rig.Tasks.IsEmpty, "the task ended");
            await rig.Resting();
            Assert.That(rig.Model.Bodies.ElementAt(1), Does.Contain("pick the blue one"));
        }
    }
}
