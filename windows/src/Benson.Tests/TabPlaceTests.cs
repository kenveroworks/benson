using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;
using static Benson.Tests.LoopTests;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

/// <summary>A tab called by its place: "the second terminal tab". The same sentences as in <c>TabPlaceTests.swift</c>.</summary>
[TestFixture]
public sealed class TabPlaceTests
{
    private static string? Asked(string command) =>
        TabPlace.Asked(command) is { } asked ? $"{asked.Number?.ToString() ?? "last"} {asked.App}".Trim() : null;

    [TestCase("Switch to first terminal tab.", "1 terminal")]
    [TestCase("switch to my second terminal tab", "2 terminal")]
    [TestCase("go to the third tab", "3")]
    [TestCase("Benson, can you go to tab 3 please", "3")]
    [TestCase("tab three", "3")]
    [TestCase("tab number 4", "4")]
    [TestCase("the 12th tab", "12")]
    [TestCase("second tab", "2")]
    [TestCase("open the 2nd tab in Brave", "2 brave")]
    [TestCase("go back to the first tab", "1")]
    [TestCase("jump to the last tab", "last")]
    [TestCase("last tab", "last")]
    [TestCase("show me the fourth tab in my terminal", "4 terminal")]
    [TestCase("take me to the last tab in google chrome", "last google chrome")]
    public void APlaceIsUnderstoodInAnyWording(string said, string place) => Assert.That(Asked(said), Is.EqualTo(place));

    private static RunningAppInfo App(string name, string? process = null) => new(1000 + name.Length, name, process ?? name.ToLowerInvariant(), 1);

    [TestCase("next tab")]
    [TestCase("new tab")]
    [TestCase("close tab")]
    [TestCase("close the second tab")]
    [TestCase("move the first tab to the end")]
    [TestCase("go back to the last tab")]
    [TestCase("switch to the second to last tab")]
    [TestCase("go to the first tab in the second window")]
    [TestCase("first tabs")]
    [TestCase("switch to the first window")]
    [TestCase("tab 0")]
    [TestCase("tab 300")]
    [TestCase("press tab three times and then enter")]
    [TestCase("switch to the Last Week Tonight tab")]
    [TestCase("")]
    public void AnythingElseIsLeftAlone(string said) => Assert.That(TabPlace.Asked(said)?.AppAmong([App("Terminal"), App("Brave")]), Is.Null);

    [Test]
    public void TheAppThatWasNamed()
    {
        RunningAppInfo[] apps = [App("Slack"), App("Konsole"), App("Terminal", "gnome-terminal-server"), App("Google Chrome", "chrome")];
        string? Meant(string command) => TabPlace.Asked(command)?.AppAmong(apps)?.AppName;
        Assert.That(Meant("second tab"), Is.EqualTo("Slack"), "the one in front");
        Assert.That(Meant("second terminal tab"), Is.EqualTo("Terminal").Or.EqualTo("Konsole"));
        Assert.That(Meant("second browser tab"), Is.EqualTo("Google Chrome"));
        Assert.That(Meant("second Chrome tab"), Is.EqualTo("Google Chrome"));
        Assert.That(Meant("second Safari tab"), Is.Null);
    }

    [TestCase("second tab", "chrome", true, "alt+2")]
    [TestCase("second tab", "chrome", false, "ctrl+2")]
    [TestCase("last tab", "chrome", true, "alt+9")]
    [TestCase("last tab", "chrome", false, "ctrl+9")]
    [TestCase("tab 9", "chrome", true, null)]
    [TestCase("tab 9", "gnome-terminal-server", true, "alt+9")]
    [TestCase("last tab", "gnome-terminal-server", true, null)]
    [TestCase("tab 12", "gnome-terminal-server", true, null)]
    [TestCase("tab 3", "WindowsTerminal", false, "ctrl+alt+3")]
    [TestCase("last tab", "WindowsTerminal", false, "ctrl+alt+9")]
    [TestCase("tab 3", "krita", true, null)]
    [TestCase("tab 3", "krita", false, null)]
    public void TheKeysThatGoThere(string said, string process, bool isLinux, string? keys) =>
        Assert.That(TabPlace.Asked(said)!.KeysIn(App(process), isLinux) is { } found ? string.Join('+', found) : null, Is.EqualTo(keys));

    private static Desk TwoWindows()
    {
        var desk = new Desk(_ => [new(0, """{"say":"Done.","actions":[],"more_steps":false}""")]);
        desk.App.Set(Button("Save", 100, 100));
        desk.App.Open.AddRange([WindowSwitchTests.Window(7, "Slack", "general"), WindowSwitchTests.Window(9, "Chrome", "News"), WindowSwitchTests.Window(11, "Terminal", "atlas - claude - 80x24")]);
        (desk.App.Pid, desk.App.AppName) = (desk.App.Open[0].App.Pid, "Slack");
        return desk;
    }

    [Test, CancelAfter(30_000)]
    public async Task ATabOfAnotherAppNeedsNoModel()
    {
        using var desk = TwoWindows();
        Assert.That((await desk.Do("switch to the second Chrome tab")).HandledLocally, Is.True);
        Assert.That(desk.App.AppName, Is.EqualTo("Chrome"));
        Assert.That(desk.Input.Hotkeys, Has.Count.EqualTo(1));
        Assert.That(desk.Input.Hotkeys[0], Does.EndWith("+2"));
        Assert.That(desk.Model.Requests, Is.Zero);
    }

    [Test, CancelAfter(30_000)]
    public async Task AnAppWithoutKeysForItIsLeftToTheModel()
    {
        using var desk = TwoWindows();
        await desk.Do("go to the second tab");
        Assert.That(desk.Input.Hotkeys, Is.Empty);
        Assert.That(desk.Model.Requests, Is.EqualTo(1));
    }

    /// <summary>No app and no site has that name, and an open window goes by it.</summary>
    [Test, CancelAfter(30_000)]
    public async Task GoToReachesAnOpenWindow()
    {
        using var desk = TwoWindows();
        desk.App.Open.Add(WindowSwitchTests.Window(13, "Obsidian", "Garden plan - Vault - Obsidian v1.8"));
        Assert.That((await desk.Do("go to the garden plan")).HandledLocally, Is.True);
        Assert.That(desk.App.AppName, Is.EqualTo("Obsidian"));
        Assert.That(desk.Model.Requests, Is.Zero);
    }
}
