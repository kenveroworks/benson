using Benson.Core.Accessibility;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;
using static Benson.Tests.LoopTests;
using static Benson.Tests.ScriptedApp;
using Piece = Benson.Tests.WritingModel.Piece;

namespace Benson.Tests;

/// <summary>"Switch back to my desktop" and "switch back": the words, the check of the windows, and what needs no model.</summary>
[TestFixture]
public sealed class DesktopAndBackTests
{
    // ---------------- the desktop: the words ----------------

    [TestCase("Switch back to my desktop.")]
    [TestCase("switch to my desktop")]
    [TestCase("Go back to my desktop")]
    [TestCase("go to the desktop")]
    [TestCase("Take me to my desktop.")]
    [TestCase("take me back to the desktop please")]
    [TestCase("Show my desktop")]
    [TestCase("show me the desktop")]
    [TestCase("show desktop")]
    [TestCase("Can you switch back to my desktop?")]
    [TestCase("okay now go back to my desktop")]
    [TestCase("Back to my desktop.")]
    [TestCase("Minimise everything.")]
    [TestCase("minimize everything")]
    [TestCase("Minimize all windows")]
    [TestCase("hide all my windows")]
    [TestCase("please minimise all the windows for me")]
    [TestCase("Get me back to my desktop right now")]
    [TestCase("Go to desk top")]
    public void WordsThatMeanTheDesktop(string said) => Assert.That(DesktopCommand.Matches(said), Is.True);

    [TestCase("Open the Claude desktop app")]
    [TestCase("switch to Claude desktop")]
    [TestCase("go to the Claude desktop app")]
    [TestCase("open GitHub Desktop")]
    [TestCase("switch to GitHub Desktop")]
    [TestCase("go to Docker Desktop")]
    [TestCase("open my desktop folder")]
    [TestCase("show my desktop folder")]
    [TestCase("go to the desktop folder")]
    [TestCase("switch to the desktop site")]
    [TestCase("show the desktop version")]
    [TestCase("request desktop site")]
    [TestCase("show me the files on my desktop")]
    [TestCase("what's on my desktop")]
    [TestCase("save it to my desktop")]
    [TestCase("move this to my desktop")]
    [TestCase("put the file on my desktop")]
    [TestCase("switch to desktop 2")]
    [TestCase("go to desktop two")]
    [TestCase("take a screenshot of my desktop")]
    [TestCase("clean up my desktop")]
    [TestCase("change my desktop background")]
    [TestCase("show my desktop wallpaper")]
    [TestCase("minimise this window")]
    [TestCase("minimise the window")]
    [TestCase("hide the sidebar")]
    [TestCase("hide this app")]
    [TestCase("minimize Safari")]
    [TestCase("desktop")]
    [TestCase("my desktop")]
    [TestCase("remote desktop")]
    [TestCase("go to Microsoft Remote Desktop")]
    [TestCase("search for a desktop")]
    [TestCase("don't go to my desktop")]
    [TestCase("how do I go to my desktop")]
    [TestCase("go to my desktop and open the first file")]
    [TestCase("")]
    public void WordsThatMeanSomethingElse(string said) => Assert.That(DesktopCommand.Matches(said), Is.False);

    [TestCase("Desktop", true)]
    [TestCase("desktop", true)]
    [TestCase("my desktop", true)]
    [TestCase("The Desktop", true)]
    [TestCase("Show Desktop", true)]
    [TestCase("GitHub Desktop", false)]
    [TestCase("Claude", false)]
    [TestCase("Docker Desktop", false)]
    [TestCase("Explorer", false)]
    [TestCase("~/Desktop", false)]
    [TestCase("Microsoft Remote Desktop", false)]
    [TestCase(null, false)]
    public void AModelMayNameTheDesktopAsAnApp(string? name, bool isDesktop) => Assert.That(DesktopCommand.IsDesktopTarget(name), Is.EqualTo(isDesktop));

    // ---------------- the desktop: the check ----------------

    [Test]
    public void TheSystemsOwnWayIsASwitch_SoABareDesktopIsLeftAlone()
    {
        Assert.That(DesktopCommand.Methods(new(0.8)), Is.EqualTo(new[] { DesktopMethod.ShowDesktop, DesktopMethod.MinimizeWindows }));
        Assert.That(DesktopCommand.Methods(new(null)), Is.EqualTo(new[] { DesktopMethod.ShowDesktop, DesktopMethod.MinimizeWindows }));
        Assert.That(DesktopCommand.Methods(new(0.01)), Is.Empty);
    }

    [Test]
    public void UncoveringTheDesktopIsJudgedByTheWindows()
    {
        var before = new DesktopState(0.9, 0b1010);
        Assert.That(DesktopCommand.Succeeded(before, new(0)), Is.True);
        Assert.That(DesktopCommand.Succeeded(before, new(0.2)), Is.True);
        Assert.That(DesktopCommand.Succeeded(before, new(0.9, 0b1011)), Is.False);
        Assert.That(DesktopCommand.Succeeded(before, before), Is.False);
        Assert.That(DesktopCommand.Succeeded(new(null, 0b1010), new(null, ~0b1010UL)), Is.True, "nothing but the picture tells");
        Assert.That(DesktopCommand.Succeeded(new(null, 0b1010), new(null)), Is.False);
    }

    /// <summary>What the methods do on a pretended computer, which were tried, and how long was waited.</summary>
    private static async Task<(DesktopOutcome Outcome, List<DesktopMethod> Tried, int Waited)> Run(
        DesktopState now, Dictionary<DesktopMethod, DesktopState> works, DesktopMethod? unavailable = null)
    {
        var tried = new List<DesktopMethod>();
        int waited = 0;
        var outcome = await DesktopCommand.RunAsync(() => now, method =>
        {
            if (method == unavailable) return false;
            tried.Add(method);
            if (works.TryGetValue(method, out var after)) now = after;
            return true;
        }, ms => { waited += ms; return Task.CompletedTask; }, CancellationToken.None);
        return (outcome, tried, waited);
    }

    [Test]
    public async Task WhenTheFirstWayFails_TheSecondIsTried()
    {
        var (outcome, tried, _) = await Run(new(1), new() { [DesktopMethod.MinimizeWindows] = new(0) });
        Assert.That(outcome.By, Is.EqualTo(DesktopMethod.MinimizeWindows));
        Assert.That(tried, Is.EqualTo(new[] { DesktopMethod.ShowDesktop, DesktopMethod.MinimizeWindows }));
        Assert.That(outcome.Reply, Is.Empty, "nothing to say when it worked");
        Assert.That(outcome.Detail, Is.EqualTo("on the desktop now (checked)"));
    }

    [Test]
    public async Task AWayThatCannotBeTriedIsSkippedWithoutWaiting()
    {
        var (outcome, _, waited) = await Run(new(1), new() { [DesktopMethod.MinimizeWindows] = new(0) }, unavailable: DesktopMethod.ShowDesktop);
        Assert.That(outcome.By, Is.EqualTo(DesktopMethod.MinimizeWindows));
        Assert.That(waited, Is.Zero);
    }

    [Test]
    public async Task WhenNothingWorksItSaysSo()
    {
        var (outcome, tried, _) = await Run(new(1), []);
        Assert.That(tried, Has.Count.EqualTo(2));
        Assert.That(outcome.Worked, Is.False);
        Assert.That(outcome.Reply, Is.EqualTo("I couldn't show your desktop."));
        Assert.That(outcome.Detail, Is.EqualTo("windows still cover the desktop"));
    }

    [Test]
    public async Task ABareDesktopIsLeftAlone()
    {
        var (outcome, tried, _) = await Run(new(0), []);
        Assert.That(outcome.WasThere, Is.True);
        Assert.That(outcome.Worked, Is.True);
        Assert.That(tried, Is.Empty);
    }

    [Test]
    public void TheCoveredShareCountsWindowsOnce()
    {
        var screen = new RectD(0, 0, 1000, 1000);
        var left = new RectD(0, 0, 499, 1000);
        Assert.That(DesktopCommand.CoveredShare([left, left], screen), Is.EqualTo(0.5).Within(0.01));
        Assert.That(DesktopCommand.CoveredShare([], screen), Is.Zero);
        Assert.That(DesktopCommand.CoveredShare([left], RectD.Empty), Is.Null);
    }

    // ---------------- the app before this one ----------------

    [TestCase("Switch back.")]
    [TestCase("switch back")]
    [TestCase("Switchback.")]
    [TestCase("okay, switchback please")]
    [TestCase("Benson, switch back please")]
    [TestCase("okay now switch back again")]
    [TestCase("can you switch back for me")]
    [TestCase("jump back")]
    [TestCase("go back to the last app")]
    [TestCase("switch to the previous app")]
    [TestCase("take me back to the other app")]
    [TestCase("Get back to my previous application")]
    public void WordsForTheAppBefore(string said) => Assert.That(SwitchBackCommand.Matches(said), Is.True);

    [TestCase("go back")]
    [TestCase("switch back to Slack")]
    [TestCase("switchback to Slack")]
    [TestCase("show me the switchback")]
    [TestCase("switch back to my desktop")]
    [TestCase("switch back to the last tab")]
    [TestCase("switch to dark mode")]
    [TestCase("switch")]
    [TestCase("back")]
    [TestCase("open the last app I downloaded")]
    [TestCase("the last app")]
    [TestCase("switch back and close this")]
    [TestCase("switch the last app off")]
    [TestCase("don't switch back")]
    public void WordsThatAreNotForTheAppBefore(string said) => Assert.That(SwitchBackCommand.Matches(said), Is.False);

    [TestCase("Terminal", "Go back to my terminal", true)]
    [TestCase("Slack", "switch back to Slack.", true)]
    [TestCase("Slack", "take me back to the Slack app please", true)]
    [TestCase("Visual Studio Code", "return to Visual Studio Code", true)]
    [TestCase("Slack", "switch to Slack", false)]
    [TestCase("Slack", "go back to Slack and answer the last message", false)]
    [TestCase("Slack", "back up Slack", false)]
    [TestCase("Notes", "go back to my meeting notes", false)]
    [TestCase("", "go back to ", false)]
    public void GoingBackToAnAppByItsName(string app, string said, bool goes) => Assert.That(SwitchBackCommand.GoesBackTo(app, said), Is.EqualTo(goes));

    private static OpenWindow Window(int pid, string app, string title = "") => new(title, new RunningAppInfo(pid, app, app.ToLowerInvariant(), pid * 10));

    [Test]
    public void TheOrderIsThatOfTheWindows()
    {
        List<OpenWindow> open = [Window(1, "Slack"), Window(1, "Slack", "Another"), Window(2, "Notes"), Window(1, "Slack"), Window(3, "Terminal")];
        Assert.That(EarlierApps.Of(open, open[0].App).Select(w => w.App.AppName), Is.EqualTo(new[] { "Notes", "Terminal" }));
        Assert.That(EarlierApps.Of([open[0]], open[0].App), Is.Empty, "nothing came before the first app");
    }

    [Test]
    public void APageOpenedInTheSameBrowserLeavesItToTheModel()
    {
        Assert.That(default(PageOpenedInFront).StillCounts(1, 2), Is.False);
        var opened = new PageOpenedInFront(1, 2);
        Assert.That(opened.StillCounts(1, 2), Is.True);
        Assert.That(opened.StillCounts(2, 1), Is.False, "another app is in front");
        Assert.That(opened.StillCounts(1, 3), Is.False, "another app was in front since then");
    }

    // ---------------- at work ----------------

    private static readonly Piece[] Done = [new(0, """{"say":"Done.","actions":[],"more_steps":false}""")];

    private static Desk TwoApps(string front = "Slack")
    {
        var desk = new Desk(_ => Done);
        desk.App.Set(Button("Save", 100, 100));
        desk.App.Open.AddRange([Window(7, front), Window(8, "Notes"), Window(9, "Terminal")]);
        (desk.App.Pid, desk.App.AppName) = (7, front);
        return desk;
    }

    [Test, CancelAfter(30_000)]
    public async Task SwitchBackNeedsNoModel()
    {
        using var desk = TwoApps();
        Assert.That((await desk.Do("switch back")).HandledLocally, Is.True);
        Assert.That(desk.App.AppName, Is.EqualTo("Notes"));
        Assert.That(desk.Model.Requests, Is.Zero);
    }

    [Test, CancelAfter(30_000)]
    public async Task AnEarlierAppByItsNameNeedsNoModel()
    {
        using var desk = TwoApps();
        await desk.Do("go back to my terminal");
        Assert.That(desk.App.AppName, Is.EqualTo("Terminal"));
        Assert.That(desk.Model.Requests, Is.Zero);
    }

    /// <summary>"Go back to my notes" can be a part of the site in front, unless that app was the last one.</summary>
    [TestCase("go back to my terminal", false)]
    [TestCase("go back to my notes", true)]
    [CancelAfter(30_000)]
    public async Task WithAWebsiteInFront_OnlyTheLastAppIsMeant(string said, bool isLocal)
    {
        using var desk = TwoApps("Chrome");
        await desk.Do(said);
        Assert.That(desk.Model.Requests, Is.EqualTo(isLocal ? 0 : 1));
    }

    [Test, CancelAfter(30_000)]
    public async Task TheModelIsToldWhichAppWasInFrontBefore()
    {
        using var desk = TwoApps();
        await desk.Do("what did I have open before this one, and why?");
        Assert.That(desk.Model.Asked(1), Does.Contain("APP IN FRONT BEFORE THIS ONE: Notes"));
    }

    [Test, CancelAfter(30_000)]
    public async Task TheDesktopNeedsNoModel()
    {
        using var desk = TwoApps();
        desk.App.Covered = 0.9;
        desk.App.WhenDesktopShown = () => desk.App.Covered = 0;
        await desk.Do("switch back to my desktop");
        Assert.That(desk.App.DesktopShown, Is.EqualTo(1));
        Assert.That(desk.Model.Requests, Is.Zero);
    }

    // ---------------- all windows at once ----------------

    [TestCase("Mission control.", true)]
    [TestCase("mission control", true)]
    [TestCase("Benson, open Mission Control please", true)]
    [TestCase("show me mission control", true)]
    [TestCase("go to the task view", true)]
    [TestCase("task view", true)]
    [TestCase("open activities", true)]
    [TestCase("activities", false)]
    [TestCase("show my activities on Strava", false)]
    [TestCase("what is mission control", false)]
    [TestCase("close mission control", false)]
    [TestCase("open mission control settings", false)]
    [TestCase("a mission control room on YouTube", false)]
    public void AllWindowsAreAskedForByName(string said, bool isIt) =>
        Assert.That(SystemViews.Asked(said), Is.EqualTo(isIt ? SystemView.AllWindows : (SystemView?)null));

    [TestCase("Mission controls", SystemView.AllWindows, true)]
    [TestCase("missing control", SystemView.AllWindows, true)]
    [TestCase("emission control", SystemView.AllWindows, true)]
    [TestCase("mission can troll", SystemView.AllWindows, true)]
    [TestCase("Shroud desktop.", SystemView.Desktop, false)]
    [TestCase("shrewd desktop", SystemView.Desktop, false)]
    [TestCase("sure desktop", SystemView.Desktop, false)]
    [TestCase("share desktop", SystemView.Desktop, false)]
    [TestCase("version control", null, false)]
    [TestCase("permission control", null, false)]
    [TestCase("vision control", null, false)]
    [TestCase("volume control", null, false)]
    [TestCase("remote control", null, false)]
    [TestCase("open docker desktop", null, false)]
    [TestCase("open notes", null, false)]
    [TestCase("show desktop", null, false)]
    public void AWordHeardWrongStillSoundsLikeIt(string said, object? view, bool isSure)
    {
        var guess = SystemViews.SoundsLike(said);
        Assert.That((guess?.View, guess?.IsSure ?? false), Is.EqualTo(((SystemView?)view, isSure)));
    }

    [TestCase("show desktop")]
    [TestCase("mission control")]
    [TestCase("open mission control")]
    public void TheyAreTakenAsSoonAsTheyAreSaid(string said)
    {
        Assert.That(VoiceEndpointPolicy.IsCompleteInstantCommand(said), Is.True);
        Assert.That(VoiceCommandParsers.ShouldSkipCloudRefine(said), Is.True);
    }

    [TestCase(false, 1)]
    [TestCase(true, 0)]
    [TestCase(null, 1)]
    [CancelAfter(30_000)]
    public async Task MissionControlNeedsNoModel(bool? isOpen, int asked)
    {
        using var desk = TwoApps();
        desk.App.AllWindows = isOpen;
        await desk.Do("mission control");
        Assert.That((desk.App.AllWindowsAsked, desk.Model.Requests), Is.EqualTo((asked, 0)));
    }

    [TestCase("yes", 1, 0)]
    [TestCase("No", 0, 1)]
    [TestCase(null, 0, 1)]
    [CancelAfter(30_000)]
    public async Task ADesktopHeardWrongIsAskedAbout(string? answer, int shown, int requests)
    {
        using var desk = TwoApps();
        desk.App.Covered = 0.9;
        desk.App.WhenDesktopShown = () => desk.App.Covered = 0;
        string asked = string.Empty;
        desk.Brain.AskEarly = (_, words, _) =>
        {
            asked = words;
            return Task.FromResult(answer is null ? null : (EarlyReply?)new EarlyReply(answer, 1, 1, 0));
        };
        await desk.Do("shroud desktop");
        Assert.That((desk.App.DesktopShown, desk.Model.Requests), Is.EqualTo((shown, requests)));
        Assert.That(asked, Does.Contain("shroud desktop").And.Contain("show desktop"));
    }

    [TestCase("show desktop")]
    [TestCase("Mission control.")]
    [CancelAfter(30_000)]
    public async Task SaidWhileATaskIsAtWork_ItIsDoneAtOnce_AndTheTaskGoesOn(string said)
    {
        using var desk = new Desk(n =>
        {
            if (n == 1) return [new(0, """{"say":"","actions":[{"op":"press","target":"Save"}],"more_steps":true}""")];
            return Done;
        });
        desk.App.Set(Button("Save", 100, 100));
        desk.App.Covered = 0.9;
        desk.App.WhenDesktopShown = () => desk.App.Covered = 0;
        desk.App.WhenPressed = _ => desk.Brain.InjectSteeringNote(said);
        await desk.Do("save this and tell me when it is done");
        await NameCheckTests.Until(() => desk.App.DesktopShown + desk.App.AllWindowsAsked == 1, "it is shown");
        Assert.That(desk.Model.Asked(2), Does.Not.Contain("LIVE USER STEERING"));
    }

    [Test, CancelAfter(30_000)]
    public async Task ATaskThatGoesOn_ClosesTheViewOfAllWindows()
    {
        bool? wasOpen = null;
        using var desk = new Desk(n => n switch
        {
            1 => [new(0, """{"say":"","actions":[{"op":"press","target":"Save"}],"more_steps":true}""")],
            2 => [new(0, """{"say":"","actions":[{"op":"press","target":"Next"}],"more_steps":true}""")],
            _ => Done
        });
        desk.App.Set(Button("Save", 100, 100), Button("Next", 100, 200));
        int pressed = 0;
        desk.App.WhenPressed = _ =>
        {
            if (++pressed == 2)
            {
                wasOpen = desk.App.AllWindows;
                return;
            }
            desk.Brain.InjectSteeringNote("Mission control.");
            SpinWait.SpinUntil(() => desk.State.GetRecentLog().Any(static l => l.Contains("showing now", StringComparison.Ordinal)), 5_000);
        };
        await desk.Do("save this, then go to the next page");
        Assert.That((desk.App.AllWindowsAsked, wasOpen), Is.EqualTo((1, (bool?)false)));
    }

    [Test, CancelAfter(30_000)]
    public async Task AQuestionIsNotLeftBehindTheViewOfAllWindows()
    {
        bool? wasOpen = null;
        using var desk = new Desk(n => n == 1
            ? [new(0, """{"say":"","actions":[{"op":"press","target":"Delete account"}],"more_steps":true}""")]
            : Done)
        {
            WhenAsked = d =>
            {
                wasOpen = d.App.AllWindows;
                d.Click(false);
            }
        };
        desk.App.Set(Button("Delete account", 100, 100));
        desk.App.AllWindows = true;
        await desk.Do("have a look at my settings");
        Assert.That((desk.Questions.Count, wasOpen), Is.EqualTo((1, (bool?)false)));
    }

    [Test, CancelAfter(30_000)]
    public async Task AModelThatOpensMissionControl_ShowsAllWindows()
    {
        using var desk = new Desk(n => n == 1
            ? [new(0, """{"say":"","actions":[{"op":"open_app","target":"Mission Control"}],"more_steps":true}""")]
            : Done);
        desk.App.Set(Button("Save", 100, 100));
        await desk.Do("look at everything that is open, then tell me what I forgot");
        Assert.That(desk.App.AllWindowsAsked, Is.EqualTo(1));
        Assert.That(desk.Model.Asked(2), Does.Contain("all open windows are showing now (checked)"));
    }

    [Test, CancelAfter(30_000)]
    public async Task AModelThatOpensTheDesktop_UncoversIt()
    {
        using var desk = new Desk(n => n == 1
            ? [new(0, """{"say":"","actions":[{"op":"open_app","target":"Desktop"}],"more_steps":true}""")]
            : Done);
        desk.App.Set(Button("Save", 100, 100));
        desk.App.Covered = 0.9;
        desk.App.WhenDesktopShown = () => desk.App.Covered = 0;
        await desk.Do("look at the first file on my desktop, then tell me its name");
        Assert.That(desk.App.DesktopShown, Is.EqualTo(1));
        Assert.That(desk.Model.Asked(2), Does.Contain("on the desktop now (checked)"));
    }

    // ---------------- a window by its title, or by a name that was heard wrong ----------------

    private static Desk AClaudeWindow()
    {
        var desk = new Desk(_ => Done);
        desk.App.Set(Button("Save", 100, 100));
        desk.App.Open.AddRange([Window(7, "Slack"), Window(8, "Notes"), Window(9, "Terminal", "atlas - faster search on the map - claude - 80x24")]);
        (desk.App.Pid, desk.App.AppName) = (7, "Slack");
        return desk;
    }

    [TestCase("switch back to Claude")]
    [TestCase("okay now switch to the Claude window please")]
    [TestCase("Switch back to clone.")]
    [CancelAfter(30_000)]
    public async Task AWindowByWhatRunsInItNeedsNoModel(string said)
    {
        using var desk = AClaudeWindow();
        Assert.That((await desk.Do(said)).HandledLocally, Is.True);
        Assert.That(desk.App.AppName, Is.EqualTo("Terminal"));
        Assert.That(desk.Model.Requests, Is.Zero);
    }

    [Test, CancelAfter(30_000)]
    public async Task WithAFurtherStep_TheWindowIsThereBeforeTheModel()
    {
        using var desk = AClaudeWindow();
        await desk.Do("switch back to Claude and tell me how far it is");
        Assert.That(desk.App.AppName, Is.EqualTo("Terminal"));
        Assert.That(desk.Model.Asked(1), Does.Contain("Terminal"));
        Assert.That(desk.Model.Requests, Is.EqualTo(1));
    }

    [Test, CancelAfter(30_000)]
    public async Task AWindowThatMayBeWantedLater_IsLeftToTheModel()
    {
        using var desk = AClaudeWindow();
        await desk.Do("switch back to Claude after I have sent this message");
        Assert.That(desk.App.AppName, Is.EqualTo("Slack"), "nothing moves");
        Assert.That(desk.Model.Asked(1), Does.Contain("is what an open window of Terminal goes by"));
    }

    [Test, CancelAfter(30_000)]
    public async Task AnAppIsFoundByItsSound()
    {
        using var desk = AClaudeWindow();
        desk.Tools.Installed.AddRange(["Krita", "Blender"]);
        Assert.That((await desk.Do("open critter")).HandledLocally, Is.True);
        Assert.That(desk.Model.Requests, Is.Zero);
    }

    [Test, CancelAfter(30_000)]
    public async Task ANameThatIsNothingGoesToTheModelWithWhatIsOpen()
    {
        using var desk = AClaudeWindow();
        await desk.Do("close that and go back to my claw chapter");
        Assert.That(desk.Model.Asked(1), Does.Contain("claw chapter").And.Contain("(open window)"));
    }
}
