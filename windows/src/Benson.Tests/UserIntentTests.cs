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
        Assert.That(SpokenPlaces.TargetToPreOpen(said), Is.Null);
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

    [TestCase("Slack", "Firefox", "summarise this article")]
    [TestCase("Slack", "Firefox", "close that and open the news")]
    [TestCase("Slack", "Slack", "don't close Slack, just read it")]
    [TestCase("Firefox", "Firefox", "close that tab")]
    [TestCase("Google Chrome", "Slack", "close chest dot com")]
    [TestCase("Slack", "Firefox", "close this tab and reply to Anna")]
    [TestCase("Slack", "Firefox", "leave a comment on this")]
    [TestCase("Slack", "Firefox", "")]
    public void ClosingAnythingElseAfterWebContentAsks(string app, string front, string said) =>
        Assert.That(CloseRisk(app, front, said, tainted: true), Is.Not.Null);

    [Test]
    public void ClosingByKeyboardFollowsTheSameRule()
    {
        SafetyRisk? Risk(string said) => SafetyGate.EvaluateRisk(
            new ActionStep { Op = "hotkey", Keys = ["alt", "f4"] }, "Slack", "slack", webTainted: true, outbound: new SafetyOutboundContext(UserCommand: said));
        Assert.That(Risk("close Slack and go back to the video"), Is.Null);
        Assert.That(Risk("read me this page"), Is.Not.Null);
        Assert.That(Risk(""), Is.Not.Null);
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
