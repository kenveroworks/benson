using Benson.Core.Audio;
using Benson.Core.Brain;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

/// <summary>"when I say good morning, open Mail then open Calendar": how it is understood, kept and found again.</summary>
[TestFixture]
public sealed class VoiceShortcutsTests
{
    private NameCheckTests.TempFolder _folder = null!;
    private string _file = null!;
    private VoiceShortcutStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = new NameCheckTests.TempFolder();
        _file = Path.Combine(_folder.Path, "shortcuts.md");
        _store = new VoiceShortcutStore(_file);
    }

    [TearDown]
    public void TearDown() => _folder.Dispose();

    [Test]
    public void ItIsKeptInAFileThatPeopleCanEdit()
    {
        Assert.That(_store.All(), Is.Empty);
        Assert.That(_store.Lookup("morning setup"), Is.Null);
        Assert.That(_store.TimesRead, Is.Zero, "no file, nothing to read");

        var saved = _store.Save("morning setup", "open Slack; open Calendar; tile left");
        Assert.That(saved?.Steps, Is.EqualTo(new[] { "open Slack", "open Calendar", "tile left" }));
        Assert.That(_store.Lookup("  Morning Setup!  "), Is.EqualTo(saved));
        Assert.That(_store.TimesRead, Is.Zero);
        Assert.That(File.ReadAllText(_file), Is.EqualTo("- morning setup => open Slack; open Calendar; tile left\n"));
        if (!OperatingSystem.IsWindows()) Assert.That(File.GetUnixFileMode(_file), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));

        // Another start of Benson reads it once, and again only when it was changed.
        var reader = new VoiceShortcutStore(_file);
        Assert.That(reader.Lookup("morning setup"), Is.EqualTo(saved));
        Assert.That(reader.All(), Has.Count.EqualTo(1));
        Assert.That(reader.TimesRead, Is.EqualTo(1));
        File.WriteAllText(_file, "# mine\n\n- wrap up => close Slack; open Notes\n");
        Assert.That(reader.Lookup("wrap up")?.Steps, Is.EqualTo(new[] { "close Slack", "open Notes" }));
        Assert.That(reader.TimesRead, Is.EqualTo(2));
        Assert.That(reader.Lookup("morning setup"), Is.Null);

        Assert.That(reader.Delete("Wrap Up"), Is.True);
        Assert.That(reader.Lookup("wrap up"), Is.Null);
        Assert.That(reader.Delete("wrap up"), Is.False);

        File.WriteAllText(_file, "   \n# comment\n");
        Assert.That(reader.All(), Is.Empty);
    }

    [Test]
    public void SavingAgainReplaces_AndClearingLeavesNothing()
    {
        _store.Save("focus mode", "close Slack");
        _store.Save("Focus mode", "open Notes");
        Assert.That(_store.All(), Is.EqualTo(new[] { new VoiceShortcut("Focus mode", "open Notes") }));
        _store.Clear();
        Assert.That(File.Exists(_file), Is.False);
        Assert.That(_store.All(), Is.Empty);
    }

    [Test]
    public void ASecretDoesNotGetIntoTheFile()
    {
        var saved = _store.Save("paste key", "type " + "sk-ant-" + "api03-abcdefghijklmnop12345678");
        Assert.That(saved?.Action, Does.Contain("[REDACTED_SECRET]"));
        Assert.That(File.ReadAllText(_file), Does.Not.Contain("sk-ant-api03"));
    }

    [Test]
    public void WordsThatStopOrWakeBensonStayWhatTheyAre()
    {
        foreach (string word in new[]
                 {
                     "", "   ", "stop", "STOP!", "abort", "halt", "cancel", "confirm", "sleep", "go to sleep", "stop listening",
                     "undo", "undo that", "undo all of that", "jarvis", "benson", "nova", "hey nova"
                 })
        {
            Assert.That(VoiceShortcutStore.IsReserved(word, "Nova"), Is.True, word);
            Assert.That(_store.Save(word, "open Firefox", "Nova"), Is.Null, word);
        }
        Assert.That(VoiceShortcutStore.IsReserved("nova", "Hey Nova"), Is.True);
        Assert.That(VoiceShortcutStore.IsReserved("focus mode", "Nova"), Is.False);
        Assert.That(File.Exists(_file), Is.False);
    }

    [Test]
    public void AMishearingIsForgiven_ButAnotherCommandIsNot()
    {
        _store.Save("morning setup", "open Slack; open Calendar");
        _store.Save("focus mode", "close Slack");
        Assert.That(_store.Lookup("morning set up")?.Trigger, Is.EqualTo("morning setup"));
        Assert.That(_store.Lookup("Morning set-up.")?.Trigger, Is.EqualTo("morning setup"));
        Assert.That(_store.Lookup("focusmode")?.Trigger, Is.EqualTo("focus mode"));
        Assert.That(_store.Lookup("focus mood")?.Trigger, Is.EqualTo("focus mode"));
        foreach (string other in new[] { "open Slack", "morning", "evening setup", "focus", "morning setup please open mail" })
            Assert.That(_store.Lookup(other), Is.Null, other);

        // Two that both fit: no guess.
        _store.Save("morning set up", "open Music");
        Assert.That(_store.Lookup("morning set-up"), Is.Null);
        Assert.That(_store.Lookup("morning setup")?.Action, Is.EqualTo("open Slack; open Calendar"));
        Assert.That(_store.Lookup("morning set up")?.Action, Is.EqualTo("open Music"));
    }

    [Test]
    public void SavingAndDeletingAreUnderstoodAsPeopleSayThem()
    {
        ShortcutVoiceCommand Save(string trigger, string action) => new(trigger, action);
        foreach (var (said, meant) in new[]
                 {
                     ("when I say morning setup, open Slack; open Calendar; tile left", Save("morning setup", "open Slack; open Calendar; tile left")),
                     ("When I say focus mode then close Slack", Save("focus mode", "close Slack")),
                     ("When I say, good morning, open Mail", Save("good morning", "open Mail")),
                     ("when I say wrap up, close Slack then quit Mail and then lock the screen", Save("wrap up", "close Slack; quit Mail; lock the screen")),
                     ("when i say play time open spotify", Save("play time", "open spotify")),
                     ("when I say \"lights, camera\" then open Cheese", Save("lights, camera", "open Cheese")),
                     ("shortcut standup to open Zoom.", Save("standup", "open Zoom")),
                     ("delete shortcut morning setup", new ShortcutVoiceCommand("morning setup", null)),
                     ("remove shortcut focus mode!", new ShortcutVoiceCommand("focus mode", null))
                 })
        {
            Assert.That(VoiceShortcutStore.ParseVoiceCommand(said), Is.EqualTo(meant), said);
        }
        foreach (string other in new[] { "open Firefox", "when I sayonara open mail", "when I say", "when I say hello", "delete shortcut ", "" })
            Assert.That(VoiceShortcutStore.ParseVoiceCommand(other), Is.Null, other);
    }

    [Test]
    public void ItSaysWhatItDid()
    {
        Assert.That(_store.Answer("open Firefox", "benson"), Is.Null);
        Assert.That(_store.Answer("when I say wrap up, close Slack then open Notes", "benson"), Is.EqualTo("Saved shortcut: \"wrap up\" runs close Slack; open Notes"));
        Assert.That(_store.Answer("when I say stop, open Slack", "benson"), Is.EqualTo("Can't use \"stop\". Benson needs those words itself."));
        Assert.That(_store.Answer("delete shortcut wrap up", "benson"), Is.EqualTo("Deleted shortcut: \"wrap up\""));
        Assert.That(_store.Answer("delete shortcut wrap up", "benson"), Is.EqualTo("No shortcut named \"wrap up\"."));
    }

    /// <summary>The same examples as on the Mac.</summary>
    [Test]
    public void GoldenShortcutVectors_AllPass()
    {
        string? path = VoiceLexicon.ResolveSharedFile(VoiceRegressionHarness.GoldenVectorsFileName);
        Assert.That(path, Is.Not.Null);
        var vectors = VoiceRegressionHarness.DecodeGoldenVectors(File.ReadAllBytes(path!)).Shortcuts;
        Assert.That(vectors, Is.Not.Null.And.Not.Empty);
        foreach (var vector in vectors!)
        {
            var meant = vector.Kind == "none" ? null : new ShortcutVoiceCommand(vector.Trigger!, vector.Action);
            Assert.That(VoiceShortcutStore.ParseVoiceCommand(vector.Utterance), Is.EqualTo(meant), vector.Id);
        }
    }

    // ---------------- in a task ----------------

    private const string Finished = """{"say":"Done.","actions":[],"more_steps":false}""";
    private static string Press(string name) => $$"""{"actions":[{"op":"press","target":"{{name}}"}],"more_steps":false}""";

    private static LoopTests.Desk Desk(params string[] answers) => new(n => [new(0, n <= answers.Length ? answers[n - 1] : Finished)]);

    [Test, CancelAfter(30_000)]
    public async Task SayingItSavesIt()
    {
        using var desk = Desk();
        var task = await desk.Do("When I say wrap up, select all then copy");
        Assert.That(desk.Shortcuts.All(), Is.EqualTo(new[] { new VoiceShortcut("wrap up", "select all; copy") }));
        Assert.That(desk.Replies, Is.EqualTo(new[] { "Saved shortcut: \"wrap up\" runs select all; copy" }));
        Assert.That((task.Outcome, desk.Model.Requests), Is.EqualTo((TaskRunOutcome.Completed, 0)));
        Assert.That(desk.Input.Hotkeys, Is.Empty, "it is kept, not done");
    }

    /// <summary>What was only overheard, or came from a page or a schedule, saves nothing.</summary>
    [TestCase(false)]
    [TestCase(true)]
    [CancelAfter(30_000)]
    public async Task OnlyWordsToBensonAreSaved(bool fromPage)
    {
        using var desk = Desk();
        if (fromPage) await desk.Do("when I say wrap up, open Notes", afterReadingTheWeb: true);
        else
        {
            desk.Brain.HandleUserCommand("when I say wrap up, open Notes", fromOpenSession: true);
            await desk.Until(() => desk.Model.Requests > 0 && !desk.Brain.HasRunningTask);
        }
        Assert.That(desk.Shortcuts.All(), Is.Empty);
        Assert.That(desk.Model.Requests, Is.GreaterThan(0));
    }

    [Test, CancelAfter(30_000)]
    public async Task ItsStepsRunOneAfterTheOther()
    {
        using var desk = Desk(Press("Red"));
        desk.App.Set(Button("Red", 100, 100));
        string order = string.Empty;
        desk.Input.WhenKeys = keys => order += $"{keys} ";
        desk.App.WhenPressed = n => { order += $"{n.Title} "; desk.App.Picture++; };
        desk.Shortcuts.Save("tidy up", "select all; switch red on; copy");

        var task = await desk.Do("Tidy up.");

        Assert.That(order, Is.EqualTo("ctrl+a Red ctrl+c "), desk.Told());
        Assert.That(desk.Model.Asked(1), Does.Contain("switch red on").And.Not.Contain("idy up"), "the model gets the step, as if it had been said");
        Assert.That(desk.Model.Requests, Is.EqualTo(1));
        Assert.That((task.Command, task.Outcome, task.HandledLocally), Is.EqualTo(("Tidy up.", TaskRunOutcome.Completed, false)));
    }

    /// <summary>The look after the end is for the end of all of it, and not in the middle.</summary>
    [Test, CancelAfter(30_000)]
    public async Task OnlyTheLastStepIsLookedAtOnceMore()
    {
        using var desk = new LoopTests.Desk(n => [new(0, n switch { 1 => Press("Red"), 2 => Press("Blue"), _ => """{"plan":"","actions":[],"more_steps":false}""" })]) { LooksAtTheEnd = true };
        desk.App.Set(Button("Red", 100, 100), Button("Blue", 300, 100));
        desk.App.WhenPressed = n => desk.App.Add(Text($"{n.Title} is on", 100, 300 + desk.App.Pressed.Count * 40));
        desk.Shortcuts.Save("lights", "switch red on; switch blue on");
        await desk.Do("lights");
        Assert.That(desk.App.Pressed, Is.EqualTo(new[] { "Red", "Blue" }), desk.Told());
        Assert.That(desk.Model.System(2), Does.Not.StartWith("You check the work"));
        Assert.That(desk.Model.System(3), Does.StartWith("You check the work"));
        Assert.That(desk.Model.Requests, Is.EqualTo(3));
    }

    /// <summary>A shortcut only saves the user from saying its steps.</summary>
    [TestCase("close Firefox and tell me when it is gone", 0)]
    [TestCase("look what is new in there", 1)]
    [CancelAfter(60_000)]
    public async Task AStepAsksWhatItWouldAskWhenItIsSaid(string step, int questions)
    {
        foreach (string said in new[] { step, "wrap up" })
        {
            using var desk = Desk("""{"actions":[{"op":"close_app","target":"Firefox"}],"more_steps":true}""");
            desk.Shortcuts.Save("wrap up", step);
            await desk.Do(said);
            Assert.That(desk.Questions, Has.Count.EqualTo(questions), $"{said}: {desk.Told()}");
            Assert.That(desk.Tools.Closed, Has.Count.EqualTo(1 - questions), said);
        }
    }

    [Test, CancelAfter(30_000)]
    public async Task WhatAScheduleOrAPageBringsStartsNone()
    {
        using var desk = Desk();
        desk.Shortcuts.Save("good morning", "select all");
        await desk.Do("good morning", afterReadingTheWeb: true);
        Assert.That(desk.Input.Hotkeys, Is.Empty);
        Assert.That(desk.Model.Asked(1), Does.Contain("good morning"));
    }

    [Test, CancelAfter(30_000)]
    public async Task AStepStartsNoOtherShortcut_AndSavesNone()
    {
        using var desk = Desk();
        desk.Shortcuts.Save("good morning", "select all");
        desk.Shortcuts.Save("start of work", "good morning; when I say good night, open Notes");
        await desk.Do("start of work");
        Assert.That(desk.Input.Hotkeys, Is.Empty);
        Assert.That(desk.Model.Asked(1), Does.Contain("good morning"));
        Assert.That(desk.Shortcuts.Lookup("good night"), Is.Null);
    }

    [Test, CancelAfter(30_000)]
    public async Task StopEndsAllOfIt()
    {
        using var desk = new LoopTests.Desk(_ => [new(5_000, Finished)]);
        desk.Shortcuts.Save("tidy up", "switch red on; select all");
        var task = desk.Do("tidy up");
        await desk.Until(() => desk.Model.Requests == 1);
        desk.Brain.EmergencyStop();
        Assert.That((await task).Outcome, Is.EqualTo(TaskRunOutcome.Cancelled));
        Assert.That(desk.Input.Hotkeys, Is.Empty);
    }

    // ---------------- told by name ----------------

    private static readonly string[] Orders =
        ["when I say good morning, open Mail then open Calendar", "When I say focus mode then close Slack", "when I say good morning open Mail and Calendar"];

    /// <summary>Said to a Benson that sleeps, it was once taken for talk about Benson and nothing happened.</summary>
    [TestCaseSource(nameof(Orders))]
    public void AShortcutToldToBensonByNameIsAnOrder(string said)
    {
        Assert.That(VoiceShortcutStore.IsOrder(said, "benson"), Is.True);
        foreach (var context in new[] { VoiceIntentClassifier.Context.Dormant, VoiceIntentClassifier.Context.Awake })
        {
            var heard = VoiceIntentClassifier.Classify($"Benson, {said}", context, "benson");
            Assert.That(heard.Intent, Is.EqualTo(VoiceIntentClassifier.Intent.Wake), context.ToString());
            Assert.That(heard.Command, Is.EqualTo(said).IgnoreCase);
        }
    }

    [TestCase("when I say stop, it stops")]
    [TestCase("when I say good morning, nobody answers")]
    [TestCase("when I say Benson, it wakes up")]
    [TestCase("if I say open Mail, it opens Mail")]
    [TestCase("when you say open Mail, wait")]
    public void TalkAboutOneIsNot(string talk)
    {
        Assert.That(VoiceShortcutStore.IsOrder(talk, "benson"), Is.False);
        Assert.That(VoiceIntentClassifier.Classify($"Benson, {talk}", VoiceIntentClassifier.Context.Dormant, "benson").Intent, Is.EqualTo(VoiceIntentClassifier.Intent.None));
    }

    [Test]
    public void OnlyTheNameMakesItOneAndWhatWeSuggestIsUnderstood()
    {
        Assert.That(VoiceIntentClassifier.Classify("when I say go, open the door", VoiceIntentClassifier.Context.Dormant, "benson").Intent, Is.EqualTo(VoiceIntentClassifier.Intent.None), "nobody was asked by name");
        Assert.That(Enumerable.Range(0, 10).Select(static i => Benson.Core.State.ThingsToTry.Placeholder(i, "Benson").Replace("Try: ", "")).Any(static p => VoiceShortcutStore.IsOrder(p, "benson")), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ItIsHeardAsleepAndAwake(bool isAwake)
    {
        using var ears = new NameCheckTests.Ears { Awake = isAwake };
        ears.Say("Benson, when I say good morning, open Mail then open Calendar");
        await NameCheckTests.Until(() => ears.Heard.Count > 0, "it is handed over");
        Assert.That(ears.Heard.Single().Command, Is.EqualTo("when I say good morning, open Mail then open Calendar").IgnoreCase);
        Assert.That(ears.Heard.Single().FromOpenMic, Is.False);
    }

    [Test]
    public async Task TalkAboutOneWakesNobody()
    {
        using var ears = new NameCheckTests.Ears { Awake = false };
        ears.Say("Benson, when I say stop, it stops");
        await Task.Delay(1_500);
        Assert.That(ears.Heard, Is.Empty);
        Assert.That(ears.State.IsSessionAwake, Is.False);
    }
}
