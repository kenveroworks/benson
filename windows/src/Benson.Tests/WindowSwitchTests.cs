using Benson.Core.Accessibility;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>"Switch back to …" with the name of something that runs in an open window.</summary>
[TestFixture, NonParallelizable]
public sealed class WindowSwitchTests
{
    internal static OpenWindow Window(int id, string app, string title) => new(title, new RunningAppInfo(PidOf(app), app, app.ToLowerInvariant(), id));

    private static int PidOf(string app) => 1000 + app.Sum(static c => c) * 7 + app.Length;

    /// <summary>Front to back, a browser in front.</summary>
    private static readonly OpenWindow[] Open =
    [
        Window(1, "Firefox", "Weather in Oslo"),
        Window(2, "Terminal", "atlas — ◑ Faster search on the map — caffeinate ◂ claude — 82×41"),
        Window(3, "Terminal", "recipes — Claude Code — claude — 82×42"),
        Window(4, "Terminal", "atlas — vim notes.md — 80×24"),
        Window(5, "Obsidian", "Garden plan - Vault - Obsidian v1.8"),
        Window(6, "Krita", "poster.kra — Krita"),
        Window(7, "Xcode", "Lighthouse — Beacon.swift")
    ];

    private static WindowMatch? Match(string command, OpenWindow[]? windows = null, bool isOver = true)
    {
        windows ??= Open;
        return WindowSwitch.Window(command, windows, windows[0].App.Pid, isOver);
    }

    private static int? Meant(string command, OpenWindow[]? windows = null, bool isOver = true) => (int?)Match(command, windows, isOver)?.Window.App.MainWindowHandle;

    // ---------------- a name in a title ----------------

    [TestCase("Switch back to Claude.", 2)]
    [TestCase("switch to Claude", 2)]
    [TestCase("okay now switch back to claude please", 2)]
    [TestCase("take me back to Claude", 2)]
    [TestCase("switch to Claude Code", 3)]
    [TestCase("jump back to the garden plan", 5)]
    [TestCase("flip back to my lighthouse window", null)]
    [TestCase("swap to lighthouse", null)]
    [TestCase("switch back to lighthouse", 7)]
    [TestCase("switch to the vault", 5)]
    [TestCase("Benson, switch back to Claude and ask it to run the tests", 2)]
    [TestCase("switch to claude, tell it that the map is slow", 2)]
    public void AWindowIsFoundByWhatRunsInIt(string said, int? id) => Assert.That(Meant(said), Is.EqualTo(id));

    /// <summary>These ask for the app, the site or a page, or for nothing that is open.</summary>
    [TestCase("open Claude")]
    [TestCase("go to Claude")]
    [TestCase("Claude")]
    [TestCase("switch back")]
    [TestCase("switch to dark mode")]
    [TestCase("switch back to the Claude tab")]
    [TestCase("go back to the claude website")]
    [TestCase("switch to Claude in the browser")]
    [TestCase("switch the lights to claude")]
    [TestCase("show me Claude")]
    [TestCase("ask Claude to switch back")]
    [TestCase("switch to X")]
    [TestCase("go back")]
    [TestCase("")]
    public void AnythingElseIsLeftAlone(string said) => Assert.That(Meant(said), Is.Null);

    // ---------------- "go to" what runs in a terminal ----------------

    private static void Running(string[] names, Action act)
    {
        var before = WindowSwitch.Programs;
        var now = names.ToHashSet();
        WindowSwitch.Programs = () => now;
        try { act(); }
        finally { WindowSwitch.Programs = before; }
    }

    [TestCase("go to Claude", 2)]
    [TestCase("Go to Claude, please.", 2)]
    [TestCase("take me to claude", 2)]
    [TestCase("show me Claude", 2)]
    [TestCase("go to Claude Code", 3)]
    [TestCase("Benson, go to Claude and ask it to run the tests", 2)]
    // The page is meant, or the app and the site.
    [TestCase("go to the Claude tab", null)]
    [TestCase("go to the claude website", null)]
    [TestCase("go to Claude in the browser", null)]
    [TestCase("open Claude", null)]
    // "Atlas" and "recipes" are folders, and the garden plan is no program.
    [TestCase("go to atlas", null)]
    [TestCase("go to recipes", null)]
    [TestCase("go to the garden plan", null)]
    [TestCase("go to YouTube", null)]
    public void GoToFindsWhatRunsInATerminal(string said, int? id) => Running(["claude", "vim", "zsh"], () => Assert.That(Meant(said), Is.EqualTo(id)));

    [Test]
    public void TheModelIsToldThatTheProgramRunsInThatWindow()
    {
        static string Label(string name, string app) => WindowSwitch.Label(new(SpeculativeTargetKind.Window, name) { App = app });
        Running(["claude"], () => Assert.Multiple(() =>
        {
            Assert.That(Label("Claude Code", "Terminal"), Does.StartWith("the window \"Claude Code\" in Terminal, in which Claude Code is running"));
            Assert.That(Label("atlas", "Terminal"), Is.EqualTo("the window \"atlas\" in Terminal"), "a folder");
            Assert.That(Label("claude", "Notes"), Is.EqualTo("the window \"claude\" in Notes"));
        }));
        Assert.That(Label("claude", "Terminal"), Is.EqualTo("the window \"claude\" in Terminal"), "it only stands in the title");
    }

    [Test]
    public void GoTo_WhileItIsBeingSaid_AndWhenItRunsNowhere()
    {
        Running(["claude"], () =>
        {
            Assert.That(Meant("go to claude", isOver: false), Is.Null, "it may go on");
            Assert.That(Meant("go to claude and", isOver: false), Is.EqualTo(2));
        });
        Running(["vim", "zsh"], () => Assert.That(Meant("go to Claude"), Is.Null, "it runs nowhere, so the site is meant"));
    }

    [Test]
    public void WhoIsThereAlreadyStays() => Running(["claude"], () =>
    {
        Assert.That(Meant("go to Claude", [Open[2], Open[0], Open[1]]), Is.EqualTo(3));
        Assert.That(Meant("switch to Claude", [Open[2], Open[0], Open[1]]), Is.EqualTo(2), "the other one");
    });

    /// <summary>Some terminals show only what the program is busy with.</summary>
    [Test]
    public void ATitleWithoutTheName() => Running(["claude"], () =>
    {
        Assert.That(Meant("go to Claude", [Open[0], Window(8, "Ghostty", "✳ Faster search on the map"), Open[4], Open[3]]), Is.EqualTo(8));
        Assert.That(Meant("go to Claude", [Open[0], Open[4]]), Is.Null, "no terminal is open");
    });

    [Test]
    public void GoToWinsOverATabOfThatName() => Running(["claude"], () =>
        Assert.That(WindowSwitch.Tab("go to Claude", Match("go to Claude")!, [new("Weather in Oslo", true), new("Claude", false)], new()), Is.Null));

    /// <summary>The site is not opened while the words are still being said either.</summary>
    [Test]
    public void NothingOpensEarlyForIt() => Running(["claude"], () =>
    {
        var now = new WindowsNow(Open, Open[0].App);
        Assert.That(SpokenPlaces.TargetToPreOpen("go to claude", now), Is.Null);
        Assert.That(SpokenPlaces.TargetToPreOpen("go to claude and", now)?.Kind, Is.EqualTo(SpeculativeTargetKind.Window));
    });

    [TestCase("4711 (claude) S 4000 4711 4000 34817 4711 4194304", "claude")]
    [TestCase("4711 (my (odd) name) S 4000 4711 4000 34817 4711", "my (odd) name")]
    [TestCase("4711 (gnome-shell) S 1 4711 4711 0 -1 4194560", null)]
    [TestCase("", null)]
    public void AProgramWithATerminal(string stat, string? name) => Assert.That(TerminalPrograms.InTerminal(stat), Is.EqualTo(name));

    [Test]
    public void TheProgramThatARunnerWasStartedWith()
    {
        Assert.That(TerminalPrograms.Script(["node", "/opt/bin/codex", "--help"]), Is.EqualTo("codex"));
        Assert.That(TerminalPrograms.Script(["python3", "-u", "tools/atlas.py"]), Is.EqualTo("atlas"));
        Assert.That(TerminalPrograms.Script(["node"]), Is.Null);
    }

    /// <summary>Claude's own app has the same name on Windows, and is no program in a terminal.</summary>
    [Test]
    public void OnWindows_OnlyWhatAShellStarted()
    {
        TerminalPrograms.Running[] app = [new(4, 0, "System"), new(10, 4, "explorer"), new(20, 10, "Claude"), new(21, 20, "Claude"), new(30, 10, "WindowsTerminal"), new(31, 30, "powershell")];
        Assert.That(TerminalPrograms.InShells(app), Is.EqualTo(new[] { "powershell" }));
        Assert.That(TerminalPrograms.InShells([.. app, new(40, 31, "claude")]), Is.EqualTo(new[] { "powershell", "claude" }));
    }

    [Test]
    public void TheWindowInFrontIsNotSwitchedTo()
    {
        Assert.That(Meant("switch back to Claude", [Open[1], Open[0], Open[2], Open[3]]), Is.EqualTo(3), "the other one");
        Assert.That(Meant("switch back to Claude", [Open[1], Open[0], Open[3]]), Is.Null);
    }

    [Test]
    public void APageThatWasUsedLaterIsMeantInstead()
    {
        var page = Window(8, "Firefox", "Claude");
        Assert.That(Meant("switch back to Claude", [Open[4], page, Open[1]]), Is.Null, "the page in the browser");
        Assert.That(Meant("switch back to Claude", [Open[4], Open[1], page]), Is.EqualTo(2));
    }

    /// <summary>"Go back to messages" on a website can be a part of it.</summary>
    [Test]
    public void OnAWebsiteOnlyTheAppBeforeIsGoneBackTo()
    {
        Assert.That(Meant("go back to claude"), Is.EqualTo(2));
        Assert.That(Meant("go back to lighthouse"), Is.Null);
        Assert.That(Meant("go back to lighthouse", [Open[4], Open[0], Open[1], Open[6]]), Is.EqualTo(7), "no website in front");
    }

    [Test]
    public void TheNameOfAnAppIsToldApart()
    {
        Assert.That(Match("switch back to the terminal")?.IsApp, Is.True);
        Assert.That(Match("switch back to claude")?.IsApp, Is.False);
        Assert.That(Meant("switch to terminal and list the files", [Open[1], Open[2], Open[0]]), Is.Null, "it is in front, and its other window stays behind");
    }

    [Test]
    public void AnAppIsKnownByWhatPeopleCallIt()
    {
        var match = Match("switch back to the terminal and list the files", [Open[0], Window(9, "Windows Terminal", "PowerShell")]);
        Assert.That(match?.IsApp, Is.True);
        Assert.That(match?.Target, Is.EqualTo(new SpeculativeTarget(SpeculativeTargetKind.App, "Windows Terminal")));
    }

    [Test]
    public void WhetherThereIsMoreToDo()
    {
        Assert.That(Match("switch back to Claude please")?.IsAll, Is.True);
        Assert.That(Match("switch to the Claude window")?.IsAll, Is.True);
        Assert.That(Match("switch to Claude and say hello")?.IsAll, Is.False);
        Assert.That(WindowSwitch.IsAll("Switch back to clone, please.", "claude"), Is.True);
        Assert.That(WindowSwitch.IsAll("switch to Claude Code", "Claude Code"), Is.True);
        Assert.That(WindowSwitch.IsAll("switch to Claude and say hello", "claude"), Is.False);
        Assert.That(WindowSwitch.IsAll("say hello", "claude"), Is.False);
    }

    /// <summary>What comes behind the name says whether the window is wanted now. Only the model can tell the unclear ones.</summary>
    [Test]
    public void WhetherItIsWantedNow()
    {
        foreach (string said in new[] { "Switch back to Claude.", "switch back to claude please", "okay now switch to the Claude window" })
            Assert.That(Match(said)?.Next, Is.EqualTo(AfterSwitch.Nothing), said);
        foreach (string said in new[]
        {
            "switch back to Claude and ask it how far it is", "Benson, switch to Claude, and then ask it", "switch to the claude window and say hello", "Switch to Claude. Ask it to run the tests.",
            "switch back to claude then scroll up"
        }) Assert.That(Match(said)?.Next, Is.EqualTo(AfterSwitch.Step), said);
        foreach (string said in new[]
        {
            "switch back to Claude after I send this", "switch back to Claude, after I send this", "take me back to claude when I'm done here", "switch to the claude window once this has loaded",
            "switch back to Claude Code in a minute or so if I say so", "switch back to claude before you do anything else", "switch to claude, tell it that the map is slow"
        }) Assert.That(Match(said)?.Next, Is.EqualTo(AfterSwitch.Unclear).Or.Null, said);
        Assert.That(Match("switch back to claude after", isOver: false)?.Next, Is.EqualTo(AfterSwitch.Unclear));
        Assert.That(Match("okay switch back to claude and", isOver: false)?.Next, Is.EqualTo(AfterSwitch.Step));
        Assert.That(Match("switch to the claude window", isOver: false)?.Next, Is.EqualTo(AfterSwitch.Nothing));
    }

    // ---------------- while it is being said ----------------

    [Test]
    public void ANameCountsOnceItIsWhole()
    {
        foreach (string said in new[] { "switch back to", "switch back to claude", "switch to claude co", "switch to claude we", "switch to claude in", "switch back to obsid", "switch to google d" })
            Assert.That(Meant(said, isOver: false), Is.Null, said);
        Assert.That(Meant("switch back to claude and", isOver: false), Is.EqualTo(2));
        Assert.That(Meant("switch to claude code and", isOver: false), Is.EqualTo(3));
        Assert.That(Meant("okay switch to the garden plan then", isOver: false), Is.EqualTo(5));
    }

    // ---------------- heard wrong ----------------

    private static readonly NamedThing[] Known =
        [.. NameCatalog.Apps(["Notes", "Calendar", "Blender", "Music", "Discord", "Safari"], new HashSet<string>(), privacyOn: false), .. NameCatalog.Sites(new Dictionary<string, double>())];

    private static WindowMatch? Sounding(string said) => WindowSwitch.Closest(said, Open, Open[0].App.Pid, Known);

    [TestCase("Switch back to clone.", 2)]
    [TestCase("switch back to clod", 2)]
    [TestCase("switch to clawed", 2)]
    [TestCase("Switch to clawed code.", 3)]
    [TestCase("switch to the claw code window", 3)]
    [TestCase("switch back to obsidion", 5)]
    [TestCase("switch to critter", 6)]
    [TestCase("switch back to light house", 7)]
    [TestCase("switch to the garden plant", 5)]
    public void ANameThatWasHeardWrongIsFoundByItsSound(string said, int id) => Assert.That((int?)Sounding(said)?.Window.App.MainWindowHandle, Is.EqualTo(id));

    /// <summary>The name was heard right, and the word before it says which one.</summary>
    [TestCase("Switch to my first terminal.")]
    [TestCase("switch to the second terminal")]
    [TestCase("switch to my third claude")]
    [TestCase("switch back to the last claude code window")]
    public void AWordThatSaysWhichOneIsLeftToTheModel(string said)
    {
        Assert.That(Sounding(said), Is.Null);
        Assert.That(Meant(said), Is.Null);
    }

    [TestCase("switch to dark mode")]
    [TestCase("switch back to English")]
    [TestCase("switch to full screen")]
    [TestCase("switch back to the previous version")]
    [TestCase("switch to landscape")]
    [TestCase("switch to the next one")]
    [TestCase("switch to notes")]
    [TestCase("switch back to discord")]
    [TestCase("switch to YouTube")]
    [TestCase("switch back to the old layout")]
    [TestCase("switch to airplane mode")]
    [TestCase("switch to my other account")]
    [TestCase("switch back to the last song")]
    [TestCase("switch to that color")]
    [TestCase("switch to clean")]
    [TestCase("switch to incognito")]
    [TestCase("switch to a bigger font")]
    [TestCase("go back to sleep")]
    [TestCase("go back to the start")]
    [TestCase("switch to the clone tab")]
    public void WhatSoundsLikeNothingOpenIsLeftToTheModel(string said) => Assert.That(Sounding(said), Is.Null);

    /// <summary>A name that was heard wrong is no other matter.</summary>
    [Test]
    public void AMisheardNameIsWantedNowOrLaterToo()
    {
        Assert.That(Sounding("Switch back to clone.")?.Next, Is.EqualTo(AfterSwitch.Nothing));
        Assert.That(Sounding("switch back to clone and ask it how far it is")?.Next, Is.EqualTo(AfterSwitch.Step));
        Assert.That(Sounding("Okay switch back to clone. Ask it how far it is.")?.Next, Is.EqualTo(AfterSwitch.Step));
        Assert.That(Sounding("switch back to clone, after I send this")?.Next, Is.EqualTo(AfterSwitch.Unclear));
        Assert.That(Sounding("switch back to clone after I send this"), Is.Null, "the model has all the words");
    }

    // ---------------- titles ----------------

    // ---------------- a tab of that name ----------------

    private static readonly BrowserTab[] Tabs = [new("Weather in Oslo", true), new("Claude", false), new("Lighthouse | Fares and times", false), new("Obsidian forum", false)];

    private static int? Tab(string command, SeenInFront? seen = null, BrowserTab[]? tabs = null) =>
        (Match(command) ?? WindowSwitch.Closest(command, Open, Open[0].App.Pid, Known)) is { } window ? WindowSwitch.Tab(command, window, tabs ?? Tabs, seen ?? new()) : null;

    [TestCase("switch back to Claude", 1)]
    [TestCase("switch back to clawed", 1)]
    [TestCase("switch back to light house", 2)]
    [TestCase("switch back to Claude and ask it how far it is", 1)]
    [TestCase("switch back to the garden plan", null)]
    [TestCase("switch to the terminal", null)]
    public void ATabOfTheBrowserInFrontIsNearerThanAWindow(string said, int? at) => Assert.That(Tab(said), Is.EqualTo(at));

    [Test]
    public void OfAWindowAndATabTheLaterOneIsMeant()
    {
        var seen = new SeenInFront();
        seen.Note(true, "Claude");
        seen.Note(false, "atlas — ◐ Slower search — claude — 82×41");
        Assert.That(Tab("switch back to Claude", seen), Is.Null, "the terminal was used after the page");
        Assert.That(Tab("switch back to lighthouse", seen), Is.EqualTo(2), "neither was seen");
        seen.Note(true, "Claude");
        seen.Note(true, "Weather in Oslo");
        Assert.That(Tab("switch back to Claude", seen), Is.EqualTo(1));
    }

    [Test]
    public void SomebodyWhoLooksAtThePageWantsTheWindow() =>
        Assert.That(Tab("switch back to Claude", tabs: [new("Claude", true), new("New chat | Claude", false)]), Is.Null);

    [Test]
    public void TheNamesInATitle()
    {
        Assert.That(NameCatalog.NamesInTitle("atlas — caffeinate ◂ claude — 80×24"), Does.Contain("claude"));
        Assert.That(NameCatalog.NamesInTitle("Home / X"), Does.Contain("X"));
        Assert.That(NameCatalog.NamesInTitle("Home/X"), Does.Not.Contain("X"), "a path");
    }

    [Test]
    public void TheOpenWindowsAreReadBesideTheWords()
    {
        int reads = 0;
        var now = new OpenWindowsNow(() => { Interlocked.Increment(ref reads); return new(Open, Open[0].App); });
        Assert.That(now.Current(), Is.Null, "not known yet, and nobody waits for it");
        Assert.That(() => now.Current()?.Open, Is.EqualTo(Open).After(2000, 10));
        Assert.That(reads, Is.EqualTo(1));
    }
}
