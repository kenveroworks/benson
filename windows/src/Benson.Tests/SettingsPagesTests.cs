using Benson.Core.Brain;
using NUnit.Framework;
using static Benson.Tests.LoopTests;
using static Benson.Tests.ScriptedApp;
using Piece = Benson.Tests.WritingModel.Piece;

namespace Benson.Tests;

/// <summary>Opening the system's settings on the page that is asked for.</summary>
public sealed class SettingsPagesTests
{
    [TestCase("wifi", SettingsPage.Wifi)]
    [TestCase(" Wi-Fi ", SettingsPage.Wifi)]
    [TestCase("displays", SettingsPage.Display)]
    [TestCase("Bluetooth & devices", SettingsPage.Bluetooth)]
    [TestCase("microphone access", SettingsPage.Microphone)]
    [TestCase("update", SettingsPage.SoftwareUpdate)]
    [TestCase("general", SettingsPage.Home)]
    [TestCase("nonexistent-pane-xyz", null)]
    [TestCase("", null)]
    public void APageIsFoundByItsName(string name, SettingsPage? page) => Assert.That(SettingsPages.Named(name), Is.EqualTo(page));

    private static readonly Piece[] Done = [new(0, """{"say":"Done.","actions":[],"more_steps":false}""")];

    [TestCase("background mode on")]
    [TestCase("turn off background mode")]
    [CancelAfter(30_000)]
    public async Task ASwitchThatIsGoneIsAnsweredWithoutAskingTheModel(string said)
    {
        using var desk = new Desk(_ => Done);
        await desk.Do(said);
        Assert.That(desk.Replies, Does.Contain(JarvisOrchestrator.NoBackgroundMode));
        Assert.That(desk.Model.Requests, Is.Zero);
        Assert.That(desk.State.BackgroundModeEnabled, Is.False);
    }

    [TestCase("bluetooth", true, "Opened Settings (bluetooth)")]
    [TestCase("nonexistent-pane-xyz", false, "Unknown settings page")]
    [CancelAfter(30_000)]
    public async Task TheModelOpensAPage(string target, bool opens, string told)
    {
        using var desk = new Desk(n => n == 1 ? [new(0, $$"""{"say":"","actions":[{"op":"open_system_settings","target":"{{target}}"}],"more_steps":true}""")] : Done);
        desk.App.Set(Button("Save", 100, 100));
        await desk.Do("open that page of the settings, then tell me what is switched on");
        Assert.That(desk.Tools.Settings, Has.Count.EqualTo(opens ? 1 : 0));
        Assert.That(desk.Model.Asked(2), Does.Contain(told));
    }
}
