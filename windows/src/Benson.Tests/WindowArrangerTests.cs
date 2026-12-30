using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;
using static Benson.Tests.LoopTests;
using static Benson.Tests.ScriptedApp;
using Piece = Benson.Tests.WritingModel.Piece;

namespace Benson.Tests;

/// <summary>
/// Putting windows side by side: what counts as done is where the window ended up. Nothing here moves a real window;
/// <see cref="FakeWindow"/> behaves like the ones that caused trouble.
/// </summary>
public sealed class WindowArrangerTests
{
    /// <summary>A screen of 1512x982 without its panels.</summary>
    private static readonly RectD Area = new(0, 33, 1512, 868), Screen = new(0, 0, 1512, 982);
    internal static readonly RectD LeftHalf = new(0, 33, 756, 868), RightHalf = new(756, 33, 756, 868);

    private static readonly object[] Sides =
    [
        new object[] { WindowTileLayout.LeftHalf, LeftHalf },
        new object[] { WindowTileLayout.RightHalf, RightHalf },
        new object[] { WindowTileLayout.Maximize, Area }
    ];

    [TestCaseSource(nameof(Sides))]
    public async Task AnOrdinaryWindowGoesWhereItWasSent(WindowTileLayout layout, RectD wanted)
    {
        var window = new FakeWindow(new(200, 150, 900, 600), Area);
        var outcome = await WindowArranger.RunAsync(layout, window);
        Assert.That(outcome, Is.EqualTo(new ArrangeOutcome(ArrangeResult.Arranged)));
        Assert.That(window.Frame, Is.EqualTo(wanted));
        Assert.That(window.Log, Is.EqualTo(new[] { "place" }));
    }

    [Test]
    public async Task AFullScreenWindowLeavesFullScreenBeforeItMoves()
    {
        var window = new FakeWindow(Screen, Area) { LeavesAfterPolls = 9 };
        var outcome = await WindowArranger.RunAsync(WindowTileLayout.LeftHalf, window);
        Assert.That(outcome, Is.EqualTo(new ArrangeOutcome(ArrangeResult.Arranged, LeftFullScreen: true)));
        Assert.That(window.Log, Is.EqualTo(new[] { "leave", "place" }));
        Assert.That(window.Frame, Is.EqualTo(LeftHalf));
        Assert.That(outcome.Detail(WindowTileLayout.LeftHalf, "Brave Browser"), Does.Contain("out of full screen"));
    }

    [Test]
    public async Task ItAsksAgainWhenTheFirstRequestToLeaveWasIgnored()
    {
        var window = new FakeWindow(Screen, Area) { LeavesAfterPolls = 4, IgnoresLeaving = 1 };
        var outcome = await WindowArranger.RunAsync(WindowTileLayout.RightHalf, window);
        Assert.That(outcome, Is.EqualTo(new ArrangeOutcome(ArrangeResult.Arranged, LeftFullScreen: true)));
        Assert.That(window.Log, Is.EqualTo(new[] { "leave", "leave", "place" }));
    }

    [Test]
    public async Task AWindowThatStaysFullScreenIsReportedAndNotMoved()
    {
        var window = new FakeWindow(Screen, Area) { LeavesAfterPolls = int.MaxValue };
        var outcome = await WindowArranger.RunAsync(WindowTileLayout.LeftHalf, window);
        Assert.That(outcome.Result, Is.EqualTo(ArrangeResult.StillFullScreen));
        Assert.That(outcome.Worked, Is.False);
        Assert.That(window.Log, Has.None.EqualTo("place"));
        Assert.That(window.WaitedMs, Is.LessThan(5_000));
        Assert.That(outcome.Reply("Keynote"), Is.EqualTo("I couldn't get Keynote out of full screen."));
    }

    [Test]
    public async Task AWindowThatIgnoresTheMoveIsNeverReportedAsDone()
    {
        RectD where = new(200, 150, 900, 600);
        var window = new FakeWindow(where, Area) { Obeys = false };
        var outcome = await WindowArranger.RunAsync(WindowTileLayout.LeftHalf, window);
        Assert.That(outcome, Is.EqualTo(new ArrangeOutcome(ArrangeResult.DidNotMove, where)));
        Assert.That(outcome.Worked, Is.False);
        Assert.That(window.Log, Is.EqualTo(new[] { "place", "place", "system" }));
        Assert.That(outcome.Detail(WindowTileLayout.LeftHalf, "Slack"), Is.EqualTo("Slack's window did not move: it is still at 200,150, 900x600"));
    }

    [Test]
    public async Task TheSystemsOwnTilingIsTriedLast()
    {
        // With margins between tiles.
        var window = new FakeWindow(new(200, 150, 900, 600), Area) { Obeys = false, BySystem = static frame => frame.InsetBy(8, 8) };
        var outcome = await WindowArranger.RunAsync(WindowTileLayout.RightHalf, window);
        Assert.That(outcome, Is.EqualTo(new ArrangeOutcome(ArrangeResult.Arranged)));
        Assert.That(window.Log[^1], Is.EqualTo("system"));
    }

    [Test]
    public async Task AWindowThatIsPutBackOnceIsMovedAgain()
    {
        var window = new FakeWindow(new(200, 150, 900, 600), Area) { PutsBack = 1 };
        var outcome = await WindowArranger.RunAsync(WindowTileLayout.LeftHalf, window);
        Assert.That(outcome, Is.EqualTo(new ArrangeOutcome(ArrangeResult.Arranged)));
        Assert.That(window.Log, Is.EqualTo(new[] { "place", "place" }));
    }

    /// <summary>Slack, Spotify and others do not go below a width: on the right they stay on the screen.</summary>
    [TestCase(WindowTileLayout.LeftHalf, 0)]
    [TestCase(WindowTileLayout.RightHalf, 1512 - 940)]
    public async Task AWindowWithASmallestWidthStaysOnTheScreen(WindowTileLayout layout, double x)
    {
        var window = new FakeWindow(new(100, 100, 1200, 700), Area) { Smallest = new(940, 560) };
        var outcome = await WindowArranger.RunAsync(layout, window);
        Assert.That(outcome, Is.EqualTo(new ArrangeOutcome(ArrangeResult.OwnSize, new(x, 33, 940, 868))));
        Assert.That(outcome.Worked, Is.True);
        Assert.That(outcome.Detail(layout, "Slack"), Does.Contain("940x868"));
    }

    /// <summary>WhatsApp needs a bit more than half of a small screen. It goes to the edge once, and stays there.</summary>
    [Test]
    public async Task AWindowThatIsTooWideDoesNotJump()
    {
        var window = new FakeWindow(new(100, 100, 900, 700), Area) { Smallest = new(800, 560) };
        Assert.That(await WindowArranger.RunAsync(WindowTileLayout.RightHalf, window), Is.EqualTo(new ArrangeOutcome(ArrangeResult.OwnSize, new(1512 - 800, 33, 800, 868))));
        Assert.That(window.Log, Is.EqualTo(new[] { "place", "place" }));
        Assert.That(window.WaitedMs, Is.LessThan(400));

        // So little that it counts as half, and still nothing of it is beyond the screen.
        window = new FakeWindow(new(100, 100, 900, 700), Area) { Smallest = new(770, 560) };
        Assert.That(await WindowArranger.RunAsync(WindowTileLayout.RightHalf, window), Is.EqualTo(new ArrangeOutcome(ArrangeResult.Arranged)));
        Assert.That(window.Frame.Right, Is.EqualTo(Area.Right));
    }

    /// <summary>One that takes its new size a moment later has no gap beside it in the end.</summary>
    [TestCase(WindowTileLayout.RightHalf)]
    [TestCase(WindowTileLayout.BottomRight)]
    public async Task AWindowThatTakesItsSizeLateEndsWhereItBelongs(WindowTileLayout layout)
    {
        var window = new FakeWindow(new(100, 100, 1200, 700), Area) { TakesSizeAfter = 3 };
        Assert.That(await WindowArranger.RunAsync(layout, window), Is.EqualTo(new ArrangeOutcome(ArrangeResult.Arranged)));
        Assert.That(window.Frame, Is.EqualTo(WindowArranger.FrameIn(layout, Area)));
    }

    /// <summary>Settings and calculators do not grow.</summary>
    [TestCase(WindowTileLayout.LeftHalf, 0)]
    [TestCase(WindowTileLayout.RightHalf, 756)]
    public async Task AWindowThatCannotGrowStillGoesToItsSide(WindowTileLayout layout, double x)
    {
        var window = new FakeWindow(new(400, 200, 715, 600), Area) { Largest = new(715, 868) };
        Assert.That((await WindowArranger.RunAsync(layout, window)).Worked, Is.True);
        Assert.That(window.Frame.X, Is.EqualTo(x));
    }

    /// <summary>The size of a terminal is a whole number of characters.</summary>
    [Test]
    public async Task TheRoundedSizeOfATerminalCounts()
    {
        var window = new FakeWindow(new(100, 100, 800, 500), Area) { Step = new(7, 16) };
        Assert.That(await WindowArranger.RunAsync(WindowTileLayout.LeftHalf, window), Is.EqualTo(new ArrangeOutcome(ArrangeResult.Arranged)));
    }

    [Test]
    public async Task AnAppWithoutAWindow()
    {
        var outcome = await WindowArranger.RunAsync(WindowTileLayout.LeftHalf, new FakeWindow(RectD.Empty, Area) { Exists = false });
        Assert.That(outcome.Result, Is.EqualTo(ArrangeResult.NoWindow));
        Assert.That(outcome.Detail(WindowTileLayout.LeftHalf, "Mail"), Is.EqualTo("Mail has no window to arrange"));
    }

    [Test]
    public void StopEndsIt()
    {
        var window = new FakeWindow(Screen, Area) { LeavesAfterPolls = 20, StopsAfterMs = 500 };
        Assert.That(() => WindowArranger.RunAsync(WindowTileLayout.LeftHalf, window), Throws.InstanceOf<OperationCanceledException>());
        Assert.That(window.Log, Has.None.EqualTo("place"));
    }

    [Test]
    public async Task AMinimizedWindowComesBackBeforeItIsArranged()
    {
        var window = new FakeWindow(new(300, 200, 700, 500), Area) { Minimized = true, ComesBackAfter = 4 };
        Assert.That(await WindowArranger.RunAsync(WindowTileLayout.RightHalf, window), Is.EqualTo(new ArrangeOutcome(ArrangeResult.Arranged)));
        Assert.That(window.Log[0], Is.EqualTo("bring back"));
        Assert.That(window.Frame, Is.EqualTo(RightHalf));
        var open = new FakeWindow(new(300, 200, 700, 500), Area);
        await WindowArranger.RunAsync(WindowTileLayout.RightHalf, open);
        Assert.That(open.Log, Has.None.EqualTo("bring back"));
    }

    // ---------------- the names ----------------

    [TestCase("left", WindowTileLayout.LeftHalf)]
    [TestCase("Left half", WindowTileLayout.LeftHalf)]
    [TestCase("left_half", WindowTileLayout.LeftHalf)]
    [TestCase("tile left", WindowTileLayout.LeftHalf)]
    [TestCase(" LEFT ", WindowTileLayout.LeftHalf)]
    [TestCase("left side", WindowTileLayout.LeftHalf)]
    [TestCase("half", WindowTileLayout.LeftHalf)]
    [TestCase("half screen", WindowTileLayout.LeftHalf)]
    [TestCase("right", WindowTileLayout.RightHalf)]
    [TestCase("right_half", WindowTileLayout.RightHalf)]
    [TestCase("snap right", WindowTileLayout.RightHalf)]
    [TestCase("maximize", WindowTileLayout.Maximize)]
    [TestCase("maximise", WindowTileLayout.Maximize)]
    [TestCase("full", WindowTileLayout.Maximize)]
    [TestCase("fill", WindowTileLayout.Maximize)]
    [TestCase("", null)]
    [TestCase("Slack", null)]
    [TestCase("top", WindowTileLayout.TopHalf)]
    [TestCase("upper half", WindowTileLayout.TopHalf)]
    [TestCase("lower half", WindowTileLayout.BottomHalf)]
    [TestCase("bottom_half", WindowTileLayout.BottomHalf)]
    [TestCase("top left", WindowTileLayout.TopLeft)]
    [TestCase("top_right", WindowTileLayout.TopRight)]
    [TestCase("Bottom-left corner", WindowTileLayout.BottomLeft)]
    [TestCase("the lower right quarter", WindowTileLayout.BottomRight)]
    [TestCase("right top", WindowTileLayout.TopRight)]
    [TestCase("stop", null)]
    [TestCase("desktop", null)]
    [TestCase("leftover", null)]
    public void TheSideMayBeWrittenInAnyUsualWay(string said, WindowTileLayout? layout) => Assert.That(WindowArranger.LayoutOf(said), Is.EqualTo(layout));

    [Test]
    public void EveryPlaceIsReadBackAsItIsWritten()
    {
        foreach (var layout in Enum.GetValues<WindowTileLayout>()) Assert.That(WindowArranger.LayoutOf(WindowArranger.Key(layout)), Is.EqualTo(layout));
    }

    /// <summary>The name of an app or a page may have such a word in it.</summary>
    [Test]
    public void ANameWithAPlaceInItIsAName()
    {
        foreach (string place in new[] { "left", "right_half", "top right corner", "the bottom of the screen", "maximize" }) Assert.That(WindowArranger.IsOnlyAPlace(place), Is.True, place);
        foreach (string name in new[] { "Top stories", "Left 4 Dead", "1Password right", "Full Moon", "Slack", "" }) Assert.That(WindowArranger.IsOnlyAPlace(name), Is.False, name);
        Assert.That(SafetyGate.EvaluateRisk(new ActionStep { Op = "arrange_window", Target = "1Password right" }), Is.Not.Null);
    }

    // ---------------- top, bottom and corners ----------------

    [Test]
    public void HalvesAndCornersFillTheScreenWithoutAGap()
    {
        static RectD Frame(WindowTileLayout layout) => WindowArranger.FrameIn(layout, Area);
        Assert.That(Frame(WindowTileLayout.TopHalf), Is.EqualTo(new RectD(0, 33, 1512, 434)));
        Assert.That(Frame(WindowTileLayout.BottomHalf), Is.EqualTo(new RectD(0, 467, 1512, 434)));
        Assert.That(Frame(WindowTileLayout.TopLeft), Is.EqualTo(new RectD(0, 33, 756, 434)));
        Assert.That(Frame(WindowTileLayout.TopRight), Is.EqualTo(new RectD(756, 33, 756, 434)));
        Assert.That(Frame(WindowTileLayout.BottomRight), Is.EqualTo(new RectD(756, 467, 756, 434)));
    }

    [Test]
    public async Task AWindowGoesToAnyHalfOrCorner()
    {
        foreach (var layout in Enum.GetValues<WindowTileLayout>().Where(static l => l != WindowTileLayout.FullScreen))
        {
            var window = new FakeWindow(new(200, 150, 900, 600), Area);
            Assert.That(await WindowArranger.RunAsync(layout, window), Is.EqualTo(new ArrangeOutcome(ArrangeResult.Arranged)), $"{layout}");
            Assert.That(window.Frame, Is.EqualTo(WindowArranger.FrameIn(layout, Area)), $"{layout}");
        }
        Assert.That(new ArrangeOutcome(ArrangeResult.Arranged).Detail(WindowTileLayout.TopRight, "Notes"), Is.EqualTo("Notes is in the top right corner now (checked)"));
    }

    /// <summary>A window that is too big for a corner stays on the screen, against both edges.</summary>
    [Test]
    public async Task AWindowTooBigForItsCornerStaysOnTheScreen()
    {
        var window = new FakeWindow(new(100, 100, 1200, 700), Area) { Smallest = new(940, 560) };
        Assert.That(await WindowArranger.RunAsync(WindowTileLayout.BottomRight, window), Is.EqualTo(new ArrangeOutcome(ArrangeResult.OwnSize, new(1512 - 940, 901 - 560, 940, 560))));
    }

    /// <summary>A calculator keeps its size.</summary>
    [Test]
    public async Task ASmallWindowGoesToItsCorner()
    {
        foreach (var layout in Enum.GetValues<WindowTileLayout>().Where(l => l is not (WindowTileLayout.LeftHalf or WindowTileLayout.RightHalf or WindowTileLayout.Maximize)))
        {
            var window = new FakeWindow(new(600, 300, 230, 408), Area) { Largest = new(230, 408) };
            Assert.That((await WindowArranger.RunAsync(layout, window)).Worked, Is.True, $"{layout}");
            var place = WindowArranger.FrameIn(layout, Area);
            Assert.That(place.Intersect(window.Frame), Is.EqualTo(window.Frame), $"{layout}");
        }
    }

    /// <summary>The system has no keys for the corners.</summary>
    [Test]
    public async Task ACornerIsNotAskedOfTheSystem()
    {
        var window = new FakeWindow(new(200, 150, 900, 600), Area) { Obeys = false };
        Assert.That((await WindowArranger.RunAsync(WindowTileLayout.TopLeft, window)).Worked, Is.False);
        Assert.That(window.Log, Is.EqualTo(new[] { "place", "place", "place" }));
    }

    private static OpenWindow Window(int pid, string app, string title = "") => new(title, new RunningAppInfo(pid, app, app.ToLowerInvariant(), pid * 10));

    [Test]
    public void AWindowIsFoundByItsTitleOrItsApp()
    {
        OpenWindow[] open = [Window(1, "Brave Browser", "Lo-fi mix - YouTube"), Window(2, "Slack", "general - Workshop"), Window(3, "Preview", "Invoice 12.pdf")];
        Assert.That(OpenWindows.Named("YouTube", open)?.App.AppName, Is.EqualTo("Brave Browser"));
        Assert.That(OpenWindows.Named("the invoice", open), Is.Null);
        Assert.That(OpenWindows.Named("invoice", open)?.App.AppName, Is.EqualTo("Preview"));
        Assert.That(OpenWindows.Named("slack", open)?.App.AppName, Is.EqualTo("Slack"));
        Assert.That(OpenWindows.Named("Figma", open), Is.Null);
        Assert.That(OpenWindows.Named(" ", open), Is.Null);
        // The sign in the title of a terminal moved on, and the app was put behind the title.
        OpenWindow[] terminal = [Window(1, "Slack", "general"), Window(2, "Terminal", "garden — ◐ Tidy the garden shed — agent")];
        Assert.That(OpenWindows.Named("garden — ◑ Tidy the garden shed", terminal)?.App.AppName, Is.EqualTo("Terminal"));
        Assert.That(OpenWindows.Named("Tidy the garden shed — , Terminal", terminal)?.App.AppName, Is.EqualTo("Terminal"));
        Assert.That(OpenWindows.Named("Tidy the garden house", terminal), Is.Null);
    }

    /// <summary>A message that is typed after a switch must not go to the wrong chat.</summary>
    [Test]
    public void ANameThatFitsSeveralWindowsIsInDoubt()
    {
        OpenWindow browser = Window(1, "Firefox", "Weather in Oslo"), menu = Window(2, "Terminal", "atlas: Fix the menu"), map = Window(3, "Terminal", "atlas: Draw the map"), twin = Window(4, "Terminal", "atlas: Draw the map"),
            sketch = Window(5, "Krita", "map of the atlas.kra");
        static int[] Meant(string name, OpenWindow[] open, params OpenWindow[] minimized) =>
            OpenWindows.Meant(name, open, open[0].App.MainWindowHandle, handle => minimized.Any(m => m.App.MainWindowHandle == handle)) is var (window, others) ? [window.App.Pid, .. others.Select(o => o.App.Pid)] : [];
        Assert.That(Meant("atlas", [browser, menu, map, sketch], menu, map, sketch), Is.EqualTo(new[] { 2, 3 }), "neither shows, and both fit");
        Assert.That(Meant("atlas: Draw the map", [browser, menu, map], menu, map), Is.EqualTo(new[] { 3 }), "the whole title");
        Assert.That(Meant("atlas: Draw the map", [browser, menu, map, twin], menu, map, twin), Is.EqualTo(new[] { 3, 4 }), "two chats of one name");
        Assert.That(Meant("atlas", [browser, map, menu], menu), Is.EqualTo(new[] { 3 }), "it shows behind the browser, so it was used last");
        Assert.That(Meant("atlas", [map, browser, menu]), Is.EqualTo(new[] { 3, 2 }), "asked for while it is in front already: the other one may be meant");
        Assert.That(Meant("Terminal", [map, browser, menu]), Is.EqualTo(new[] { 3 }), "the app itself");
        Assert.That(Meant("fix the menu", [browser, map, menu], map, menu), Is.EqualTo(new[] { 2 }));
        Assert.That(Meant("kitchen", [browser, map, menu]), Is.Empty);
    }

    // ---------------- safety ----------------

    /// <summary>Naming an app opens it, so what cannot be opened cannot be arranged either.</summary>
    [Test]
    public void ArrangingAnAppFollowsTheRulesForOpeningIt()
    {
        static SafetyRisk? Risk(string? target, bool web = false, string? layout = "left") =>
            SafetyGate.EvaluateRisk(new ActionStep { Op = "arrange_window", Target = target, Layout = layout }, webTainted: web);
        foreach (string? target in new[] { null, "", "Slack", "Brave Browser", "YouTube", "Desktop", "my desktop", "Benson" }) Assert.That(Risk(target), Is.Null, target ?? "none");
        Assert.That(Risk("right", layout: null), Is.Null);
        foreach (string target in new[] { "1Password", "../../evil.app", "../../evil.exe", "-flag" }) Assert.That(Risk(target)?.HardBlocked, Is.True, target);
        Assert.That(Risk("1Password", web: true)?.HardBlocked, Is.True);
        Assert.That(Risk("Terminal", web: true), Is.Null);
    }

    // ---------------- full screen ----------------

    [Test]
    public async Task AWindowGoesIntoFullScreenAndStaysThere()
    {
        var window = new FakeWindow(new(200, 150, 900, 600), Area) { GoesFullAfter = 7 };
        var outcome = await WindowArranger.RunAsync(WindowTileLayout.FullScreen, window);
        Assert.That(outcome, Is.EqualTo(new ArrangeOutcome(ArrangeResult.Arranged)));
        Assert.That(outcome.Detail(WindowTileLayout.FullScreen, "Photos"), Is.EqualTo("Photos is in full screen now (checked)"));
        Assert.That(window.Log, Is.EqualTo(new[] { "enter" }));
        // Asked for once more, it is not taken out of it.
        Assert.That(await WindowArranger.RunAsync(WindowTileLayout.FullScreen, window), Is.EqualTo(new ArrangeOutcome(ArrangeResult.Arranged)));
        Assert.That(window.Log, Is.EqualTo(new[] { "enter" }));
    }

    [Test]
    public async Task ItAsksAgainWhenTheFirstRequestForFullScreenWasIgnored()
    {
        var window = new FakeWindow(new(200, 150, 900, 600), Area) { GoesFullAfter = 2, IgnoresEntering = 1 };
        Assert.That(await WindowArranger.RunAsync(WindowTileLayout.FullScreen, window), Is.EqualTo(new ArrangeOutcome(ArrangeResult.Arranged)));
        Assert.That(window.Log, Is.EqualTo(new[] { "enter", "enter" }));
    }

    /// <summary>The Calculator has no full screen.</summary>
    [Test]
    public async Task AWindowWithoutFullScreenFillsTheScreenAndSaysSo()
    {
        var window = new FakeWindow(new(200, 150, 900, 600), Area) { HasFullScreen = false };
        var outcome = await WindowArranger.RunAsync(WindowTileLayout.FullScreen, window);
        Assert.That(outcome.Result, Is.EqualTo(ArrangeResult.OnlyFills));
        Assert.That(outcome.Worked, Is.True);
        Assert.That(window.Frame, Is.EqualTo(Area));
        Assert.That(outcome.Reply("Notes"), Is.EqualTo("Notes can't go full screen, so its window fills the screen."));
        var stuck = new FakeWindow(new(200, 150, 900, 600), Area) { HasFullScreen = false, Obeys = false };
        Assert.That((await WindowArranger.RunAsync(WindowTileLayout.FullScreen, stuck)).Worked, Is.False);
    }

    [Test]
    public void OnlyTheWordsFullScreenMeanFullScreen()
    {
        foreach (string said in new[] { "full screen", "full_screen", "Full-Screen", "fullscreen", "make it full screen", "you didn't make it full screen" })
            Assert.That(WindowArranger.IsFullScreen(said), Is.True, said);
        foreach (string said in new[] { "fill the screen", "make it full", "maximize it", "not full screen, just maximize it", "the screen is full", "zoom it to full screen size" })
            Assert.That(WindowArranger.IsFullScreen(said), Is.False, said);
        foreach (var layout in Enum.GetValues<WindowTileLayout>()) Assert.That(WindowArranger.LayoutOf(WindowArranger.Key(layout)), Is.EqualTo(layout));
        Assert.That(SkillText.Describe(new("arrange_window") { Layout = "full_screen" }), Is.EqualTo("Make the window full screen"));
        Assert.That(SkillSettingsText.PlaceOf("full_screen"), Is.EqualTo(SkillPlace.FullScreen));
    }

    /// <summary>
    /// F11 goes only to programs that go into full screen with it: Excel makes a chart of it. Linux has a way of its own for every window.
    /// </summary>
    [TestCase("Firefox", "firefox", "a page", "make it full screen", new[] { "f11" }, null)]
    [TestCase("Firefox", "firefox", "Lo-fi mix - YouTube", "make it full screen", new[] { "f" }, null)]
    [TestCase("Firefox", "firefox", "Lo-fi mix - YouTube", "leave full screen", new[] { "f" }, null)]
    [TestCase("Firefox", "firefox", "a page", "leave full screen", new string[0], "Firefox isn't in full screen.")]
    [TestCase("Excel", "EXCEL", "Budget", "full screen", new string[0], "Excel can't go full screen, so its window fills the screen.")]
    [CancelAfter(30_000)]
    public async Task FullScreenNeedsNoModel(string app, string process, string title, string said, string[] keys, string? reply)
    {
        using var desk = TwoApps();
        desk.App.Open.Insert(0, new OpenWindow(title, new RunningAppInfo(12, app, process, 120)));
        desk.App.Placed[120] = new WindowPlacement(new(200, 150, 900, 600), Area);
        desk.App.ActivateWindow(120);
        desk.App.Title = title;
        desk.Input.WhenKey = _ => desk.App.Placed[120] = desk.App.Placed[120] with { IsFullScreen = true };
        await desk.Do(said);
        Assert.That(desk.Input.Keys, Is.EqualTo(keys), desk.Told());
        Assert.That(desk.Model.Requests, Is.Zero);
        Assert.That(desk.Replies, reply is null ? Is.Empty : Is.EqualTo(new[] { reply }));
        if (reply?.Contains("fills", StringComparison.Ordinal) == true) Assert.That(desk.App.Placed[120].Frame, Is.EqualTo(Area));
    }

    /// <summary>It is across the screen already. Only a model that sees what is there takes it out.</summary>
    [Test, CancelAfter(30_000)]
    public async Task FillScreenLeavesAFullScreenWindowAlone()
    {
        using var desk = TwoApps();
        desk.App.Placed[70] = new WindowPlacement(Screen, Area, IsFullScreen: true);
        await desk.Do("maximize window");
        Assert.That(desk.App.Placed[70].Frame, Is.EqualTo(Screen), desk.Told());
        Assert.That(desk.Input.Hotkeys, Is.Empty);
        Assert.That(desk.Replies, Is.Empty);
    }

    // ---------------- at work ----------------

    private static readonly Piece[] Done = [new(0, """{"say":"Done.","actions":[],"more_steps":false}""")];

    internal static Desk TwoApps(string? step = null, int afterMs = 0)
    {
        var desk = new Desk(n => n == 1 && step is not null ? [new(afterMs, $$"""{"say":"","actions":[{{step}}],"more_steps":true}""")] : Done);
        desk.App.Set(Button("Save", 100, 100));
        desk.App.Open.AddRange([Window(7, "Slack"), Window(8, "Notes"), Window(9, "Firefox", "Lo-fi mix - YouTube")]);
        foreach (var window in desk.App.Open) desk.App.Placed[window.App.MainWindowHandle] = new WindowPlacement(new(200, 150, 900, 600), Area);
        (desk.App.Pid, desk.App.AppName) = (7, "Slack");
        desk.Tools.WhenAppOpened = name =>
        {
            if (desk.App.Open.Find(w => w.App.AppName == name) is not { } open) return new(false, $"Application not found: {name}");
            bool wasInFront = desk.App.Pid == open.App.Pid;
            desk.App.ActivateWindow(open.App.MainWindowHandle);
            return OpenWindows.CameForward(name, wasInFront);
        };
        return desk;
    }

    [Test, CancelAfter(30_000)]
    public async Task TheWindowInFrontGoesToItsSide()
    {
        using var desk = TwoApps("""{"op":"arrange_window","layout":"left"}""");
        await desk.Do("put this on the left, then tell me what it says");
        Assert.That(desk.App.Placed[70].Frame, Is.EqualTo(LeftHalf), desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain("Slack is on the left half now (checked)"));
    }

    /// <summary>An app, a page by the title of its window, and the side alone in the wrong field.</summary>
    [TestCase("""{"op":"arrange_window","target":"Notes","layout":"right"}""", 80, "Notes is on the right half now (checked)")]
    [TestCase("""{"op":"arrange_window","target":"YouTube","layout":"right"}""", 90, "Firefox is on the right half now (checked)")]
    [TestCase("""{"op":"arrange_window","target":"right"}""", 70, "Slack is on the right half now (checked)")]
    [CancelAfter(30_000)]
    public async Task ANamedWindowComesForwardAndGoesToItsSide(string step, int window, string told)
    {
        using var desk = TwoApps(step);
        await desk.Do("put it on the right, then tell me what it says");
        Assert.That(desk.App.Placed[window].Frame, Is.EqualTo(RightHalf), desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain(told));
    }

    /// <summary>The second window is on its way before the first is there.</summary>
    [Test, CancelAfter(30_000)]
    public async Task WindowsOfOneReplyMoveAtTheSameTime()
    {
        using var desk = TwoApps("""{"op":"arrange_window","target":"Notes","layout":"right"},{"op":"arrange_window","target":"Firefox","layout":"left"}""");
        // One after the other, the first would never get there.
        desk.App.TakesFrame = window => window != 80 || desk.App.PlacedInOrder.Contains(90);
        await desk.Do("put my notes and the browser side by side, then tell me what they say");
        Assert.That(desk.App.Placed[80].Frame, Is.EqualTo(RightHalf), desk.Told());
        Assert.That(desk.App.Placed[90].Frame, Is.EqualTo(LeftHalf));
        Assert.That(desk.App.PlacedInOrder.Distinct(), Is.EqualTo(new IntPtr[] { 80, 90 }), "in the order they were named");
        Assert.That(desk.Model.Asked(2), Does.Contain("Notes is on the right half now (checked)").And.Contain("Firefox is on the left half now (checked)"));
    }

    [Test, CancelAfter(30_000)]
    public async Task ANameThatNothingHas_IsToldAsSuch()
    {
        using var desk = TwoApps("""{"op":"arrange_window","target":"Figma","layout":"right"}""");
        await desk.Do("put Figma on the right, then tell me what it says");
        Assert.That(desk.Model.Asked(2), Does.Contain("No app or open window called \"Figma\""));
    }

    [Test, CancelAfter(30_000)]
    public async Task TheDesktopOnOneSide_LeavesTheAppInFront()
    {
        using var desk = TwoApps("""{"op":"arrange_window","target":"my desktop","layout":"right"}""");
        desk.App.Covered = 0;
        await desk.Do("show my desktop on the right, then tell me what is on it");
        Assert.That(desk.App.MinimizedExcept, Is.EqualTo(new[] { 7 }));
        Assert.That(desk.Model.Asked(2), Does.Contain("the desktop shows on the right half now (checked)"));
    }

    // ---------------- which windows are open ----------------

    [Test, CancelAfter(30_000)]
    public async Task TheOpenWindowsAreTold_ButNotWhichPagesAreOpenBehindTheOthers()
    {
        using var desk = TwoApps("""{"op":"list_windows"}""");
        desk.App.Open.AddRange([Window(11, "Editor", "plan.odt"), Window(12, "1Password", "Vault")]);
        desk.App.Placed[110] = new WindowPlacement(new(-32000, -32000, 160, 28), Area, IsMinimized: true);
        await desk.Do("which windows do I have open?");
        string told = desk.Model.Asked(2);
        Assert.That(told, Does.Contain("1. Slack: \"(untitled)\" (900x600) *in front"));
        Assert.That(told, Does.Contain("3. Firefox: (a page) (900x600)"));
        Assert.That(told, Does.Contain("4. Editor: \"plan.odt\" (minimized)"));
        Assert.That(told, Does.Not.Contain("Lo-fi").And.Not.Contain("Vault"));
    }

    [TestCase("YouTube", "Focused window: Firefox: \"Lo-fi mix - YouTube\"", "Firefox")]
    [TestCase("notes", "Focused window: Notes", "Notes")]
    [TestCase("Slack", "Slack is in front already", "Slack")]
    [TestCase("Figma", "No open window matching \"Figma\"", "Slack")]
    [CancelAfter(30_000)]
    public async Task AWindowComesForwardByItsTitleOrApp(string target, string told, string inFront)
    {
        using var desk = TwoApps($$"""{"op":"focus_window","target":"{{target}}"}""");
        await desk.Do("bring that window forward, then tell me what it says");
        Assert.That(desk.Model.Asked(2), Does.Contain(told));
        Assert.That(desk.App.AppName, Is.EqualTo(inFront));
    }

    /// <summary>Two chats of one name: the words wait until the model has seen which one came forward.</summary>
    [TestCase("atlas", 2)]
    [TestCase("atlas: Draw the map", 1)]
    [CancelAfter(30_000)]
    public async Task NothingIsTypedIntoAWindowWhoseNameFitsOthersAsWell(string target, int asks)
    {
        const string words = """{"op":"type_text","text":"are the tests done?"}""";
        using var desk = new Desk(n => n > 2 ? Done : [new(0, $$"""{"say":"","actions":[{{(n == 1 ? $$"""{"op":"focus_window","target":"{{target}}"},""" : "")}}{{words}}],"more_steps":false}""")]);
        desk.App.Set(Field("Chat", 100, 100) with { IsFocused = true });
        desk.App.Open.AddRange([Window(7, "Slack"), Window(8, "Terminal", "atlas: Fix the menu"), Window(9, "Terminal", "atlas: Draw the map")]);
        foreach (var window in desk.App.Open) desk.App.Placed[window.App.MainWindowHandle] = new WindowPlacement(new(200, 150, 900, 600), Area, IsMinimized: window.App.Pid != 7);
        (desk.App.Pid, desk.App.AppName) = (7, "Slack");
        await desk.Do("go to the atlas window and ask whether the tests are done");
        Assert.That(desk.Input.Typed, Is.EqualTo(new[] { "are the tests done?" }), desk.Told());
        Assert.That(desk.Model.Requests, Is.GreaterThanOrEqualTo(asks));
        if (asks == 2) Assert.That(desk.Model.Asked(2), Does.Contain("The name fits these as well: \"atlas: Draw the map\"").And.Contain("so look which one is in front"));
        else Assert.That(desk.Told(), Does.Not.Contain("fits these as well"));
    }

    /// <summary>A title is no way round the question that opening the app asks.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ATerminalByItsTitle_ComesForwardWithoutAQuestion()
    {
        using var desk = TwoApps("""{"op":"focus_window","target":"garden shed"}""");
        desk.App.Open.Add(Window(11, "Windows Terminal", "Tidy the garden shed"));
        await desk.Do("bring the garden shed forward, then tell me what it says", afterReadingTheWeb: true);
        Assert.That(desk.Questions, Is.Empty, desk.Told());
        Assert.That(desk.App.AppName, Is.EqualTo("Windows Terminal"));
    }

    [Test, CancelAfter(30_000)]
    public async Task APageOpensInItsOwnWindowOnItsSide()
    {
        using var desk = TwoApps("""{"op":"open_url","url":"https://chess.com","layout":"left"}""");
        desk.Input.WhenKeys = keys =>
        {
            if (keys != "ctrl+n") return;
            desk.App.Open.Insert(0, new OpenWindow("New tab", new RunningAppInfo(9, "Firefox", "firefox", 95)));
            desk.App.Placed[95] = new WindowPlacement(new(200, 150, 900, 600), Area);
        };
        await desk.Do("open chess.com on the left, then tell me who is online");
        Assert.That(desk.Input.Hotkeys, Is.EqualTo(new[] { "ctrl+n" }), desk.Told());
        Assert.That(desk.Tools.Opened, Has.Count.EqualTo(1));
        Assert.That(desk.App.Placed[95].Frame, Is.EqualTo(LeftHalf));
        Assert.That(desk.App.Placed[90].Frame, Is.Not.EqualTo(LeftHalf), "the window that was open stays where it is");
        Assert.That(desk.Model.Asked(2), Does.Contain("Firefox is on the left half now (checked)"));
    }

    [Test, CancelAfter(30_000)]
    public async Task SnapLeftNeedsNoModel_AndSaysWhenItDidNotWork()
    {
        using (var desk = TwoApps())
        {
            await desk.Do("tile left");
            Assert.That(desk.App.Placed[70].Frame, Is.EqualTo(LeftHalf));
            Assert.That(desk.Model.Requests, Is.Zero);
            Assert.That(desk.Replies, Is.Empty);
        }
        using (var desk = TwoApps())
        {
            desk.App.Placed.Clear();
            await desk.Do("snap left");
            Assert.That(desk.Replies, Does.Contain("Slack has no window to move."));
        }
    }
}

internal sealed class FakeWindow(RectD frame, RectD area) : IArrangedWindow
{
    public RectD Frame { get; private set; } = frame;
    public bool Exists { get; init; } = true;
    /// <summary>In full screen, and how many looks it takes to leave that once it was asked.</summary>
    public int? LeavesAfterPolls { get; init; }
    public int IgnoresLeaving { get; set; }
    public bool Obeys { get; init; } = true;
    public int PutsBack { get; set; }
    /// <summary>How many looks it takes until the window has the size it was asked for. The place it takes at once.</summary>
    public int TakesSizeAfter { get; init; }
    private (SizeD Size, int Looks)? _comingSize;
    public SizeD Smallest { get; init; }
    public SizeD Largest { get; init; } = new(10_000, 10_000);
    public SizeD Step { get; init; } = new(1, 1);
    public Func<RectD, RectD>? BySystem { get; init; }
    public int StopsAfterMs { get; init; } = int.MaxValue;
    public bool Minimized { get; set; }
    public int ComesBackAfter { get; set; }
    public bool HasFullScreen { get; init; } = true;
    /// <summary>How many looks it takes to go into full screen, and how many requests for it are lost.</summary>
    public int GoesFullAfter { get; set; }
    public int IgnoresEntering { get; set; }
    public List<string> Log { get; } = [];
    public int WaitedMs { get; private set; }

    private bool _isLeaving, _isComingBack, _isEntering;
    private int _polls;
    private RectD? _before;

    public WindowPlacement? State()
    {
        if (!Exists) return null;
        if (_comingSize is { } coming)
        {
            _comingSize = coming.Looks > 1 ? (coming.Size, coming.Looks - 1) : null;
            if (_comingSize is null) Frame = Frame with { Width = coming.Size.Width, Height = coming.Size.Height };
        }
        if (_isLeaving) _polls++;
        if (_isComingBack)
        {
            if (ComesBackAfter > 0) ComesBackAfter--;
            else Minimized = false;
        }
        if (_isEntering) GoesFullAfter--;
        return new WindowPlacement(Frame, area, LeavesAfterPolls is { } polls && _polls <= polls || _isEntering && GoesFullAfter < 0, Minimized);
    }

    public bool EnterFullScreen()
    {
        Log.Add("enter");
        if (!HasFullScreen) return false;
        if (IgnoresEntering > 0) IgnoresEntering--;
        else _isEntering = true;
        return true;
    }

    public void BringBack()
    {
        Log.Add("bring back");
        _isComingBack = true;
    }

    public void LeaveFullScreen()
    {
        Log.Add("leave");
        if (IgnoresLeaving > 0) IgnoresLeaving--;
        else _isLeaving = true;
    }

    public void Place(RectD wanted)
    {
        Log.Add("place");
        if (!Obeys || Minimized) return;
        var was = Frame;
        double Sized(double size, double step, double least, double most) => Math.Min(most, Math.Max(least, Math.Floor(size / step) * step));
        var size = new SizeD(Sized(wanted.Width, Step.Width, Smallest.Width, Largest.Width), Sized(wanted.Height, Step.Height, Smallest.Height, Largest.Height));
        if (TakesSizeAfter > 0 && (Frame.Width, Frame.Height) != (size.Width, size.Height))
        {
            Frame = Frame with { X = wanted.X, Y = wanted.Y };
            if (_comingSize?.Size != size) _comingSize = (size, TakesSizeAfter);
        }
        else Frame = new(wanted.X, wanted.Y, size.Width, size.Height);
        if (PutsBack <= 0) return;
        PutsBack--;
        _before = was;
    }

    public void TileWithSystem(WindowTileLayout layout)
    {
        Log.Add("system");
        if (BySystem is { } place) Frame = place(WindowArranger.FrameIn(layout, area));
    }

    public Task PauseAsync(int ms)
    {
        WaitedMs += ms;
        if (WaitedMs >= StopsAfterMs) throw new OperationCanceledException();
        if (_before is { } was) (Frame, _before) = (was, null);
        return Task.CompletedTask;
    }
}
