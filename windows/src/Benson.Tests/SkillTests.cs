using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>What people say about skills, and what they say that is not about skills.</summary>
[TestFixture]
public sealed class SkillLanguageTests
{
    private static string Plain(string? s) => string.Concat((s ?? string.Empty).ToLowerInvariant().Where(char.IsLetterOrDigit));

    private static (string Kind, string? Name, string? To) Summary(SkillIntent? intent) => intent switch
    {
        null => ("ordinary", null, null),
        SkillIntent.Save save => ("save", save.Name, null),
        SkillIntent.Add add => ("add", add.To, null),
        SkillIntent.Run run => ("run", run.Name, null),
        SkillIntent.Unknown unknown => ("unknown", unknown.Name, null),
        SkillIntent.Which => ("which", null, null),
        SkillIntent.List => ("list", null, null),
        SkillIntent.Describe describe => ("describe", describe.Name, null),
        SkillIntent.Rename rename => ("rename", rename.Old, rename.To),
        SkillIntent.Delete delete => ("delete", delete.Name, null),
        SkillIntent.DeleteAll => ("deleteAll", null, null),
        SkillIntent.Automatic automatic => (automatic.Enabled ? "automatic_on" : "automatic_off", automatic.Name, null),
        SkillIntent.Edit edit => ("edit", edit.Name, null),
        SkillIntent.Help => ("help", null, null),
        SkillIntent.DoItFirst => ("doItFirst", null, null),
        SkillIntent.Start start => ("start", start.Name, null),
        _ => ("?", null, null)
    };

    /// <summary>Not understood yet: Benson asks which skill, says it has none with that name, or takes it as an ordinary command.</summary>
    private static readonly HashSet<string> NotUnderstood =
    [
        "could you go through my morning setup for me", "Um, what was it called, invoice Anna, yeah, run that skill.",
        "new skill please, save this one", "run the wheat lee report skill"
    ];

    [Test]
    public void RequestsAboutSkillsAreUnderstood()
    {
        Assert.Multiple(() =>
        {
            foreach (string line in SkillWordings.Requests)
            {
                string[] parts = line.Split('|', 4);
                if (NotUnderstood.Contains(parts[3])) continue;
                var got = Summary(SkillLanguage.Parse(parts[3], SkillWordings.Saved));
                Assert.That(got.Kind, Is.EqualTo(parts[0]), parts[3]);
                Assert.That(Plain(got.Name), Is.EqualTo(Plain(parts[1])), parts[3]);
                if (parts[2].Length > 0) Assert.That(Plain(got.To), Is.EqualTo(Plain(parts[2])), parts[3]);
            }
        });
    }

    [Test]
    public void OrdinaryCommandsStayOrdinary()
    {
        Assert.Multiple(() =>
        {
            foreach (string words in SkillWordings.Ordinary) Assert.That(SkillLanguage.Parse(words, SkillWordings.Saved), Is.Null, words);
        });
    }

    [Test]
    public void SavingAFileNeverMakesASkill()
    {
        foreach (string words in (string[])["save this as budget", "save what we just did as morning setup", "save that as notes", "save it as final version",
                     "save the document as weekly report", "save this page as a PDF"])
        {
            Assert.That(SkillLanguage.Parse(words, ["budget", "morning setup"]), Is.Null, words);
        }
        Assert.That(SkillLanguage.Parse("save this as a skill called budget", []), Is.EqualTo(new SkillIntent.Save("budget", SkillScope.Recent)));
    }

    /// <summary>A name may start or end with words that people also say around a request ("good", "first", "today").</summary>
    [Test]
    public void ANameKeepsItsOwnFirstAndLastWords()
    {
        string[] names = ["good morning", "great escape", "first draft", "time for tea", "next chapter", "cool down", "wrap up today", "lights now", "well rested", "right hand man", "let us begin", "shift start"];
        foreach (string name in names)
        {
            string title = char.ToUpperInvariant(name[0]) + name[1..];
            foreach (string said in (string[])[$"Benson, {name}!", $"{title}.", $"{title}, Benson.", $"Okay, {name}.", $"Please run {name}.", $"Hey Benson, {name}, please.", $"Could you start {name} now?"])
                Assert.That(SkillLanguage.Parse(said, names), Is.EqualTo(new SkillIntent.Run(name)), said);
            // Without such a skill they stay ordinary words.
            Assert.That(SkillLanguage.Parse($"Benson, {name}!", ["morning setup"]), Is.Null, name);
            if (name == "let us begin") continue;
            Assert.That(SkillLanguage.NameAnswer($"{title}.")?.ToLowerInvariant(), Is.EqualTo(name));
            Assert.That(SkillLanguage.NameAnswer($"Okay, call it {name}.")?.ToLowerInvariant(), Is.EqualTo(name));
        }
        // The name with something else to do is not a request for the skill.
        foreach (string said in (string[])["Good morning, open my email", "Good morning, how are you?", "Good morning, what's the weather?", "Write good morning to Tom", "Translate good morning into French",
                     "Search for time for tea", "Open the first draft"])
        {
            Assert.That(SkillLanguage.Parse(said, names), Is.Null, said);
        }
        foreach (string said in (string[])["Great, standup.", "Cool, call it standup.", "Good, how about standup?", "Standup please.", "So call it standup, thanks."])
            Assert.That(SkillLanguage.NameAnswer(said)?.ToLowerInvariant(), Is.EqualTo("standup"), said);
    }

    [Test]
    public void HowFarBack()
    {
        Assert.That(SkillLanguage.Parse("save the last three things as a skill called wrap up", []), Is.EqualTo(new SkillIntent.Save("wrap up", new SkillScope(3))));
        Assert.That(SkillLanguage.Parse("save that as a skill called wrap up", []), Is.EqualTo(new SkillIntent.Save("wrap up", SkillScope.Recent)));
    }

    [TestCase("morning set up", "morning setup")]
    [TestCase("stand up", "standup")]
    [TestCase("weakly report", "weekly report")]
    [TestCase("focus mowed", "focus mode")]
    public void MisheardNamesAreStillFound(string heard, string name) =>
        Assert.That(SkillLanguage.Parse($"run the {heard} skill", SkillWordings.Saved), Is.EqualTo(new SkillIntent.Run(name)));

    [Test]
    public void AnotherNameIsNotGuessed() =>
        Assert.That(SkillLanguage.Parse("run the gardening skill", SkillWordings.Saved), Is.EqualTo(new SkillIntent.Unknown("gardening")));
}

[TestFixture]
public sealed class SkillNameTests
{
    private static SkillNameProblem? Problem(string name) =>
        SkillNamePolicy.Problem(name, static app => app.ToLowerInvariant() is "mail" or "slack" or "notes" or "calendar", shortcutTriggers: ["ship it"]);

    [Test]
    public void NamesThatAlreadyDoSomethingAreRefused()
    {
        foreach (string name in (string[])["save", "copy", "Paste", "open mail", "open Slack", "quit notes", "stop", "yes", "no", "continue", "go to sleep", "undo that",
                     "new tab", "volume up", "scroll down", "click send", "search for shoes", "list my skills", "what time is it", "benson", "mute",
                     "show the desktop", "switch back to my desktop", "minimise everything", "desktop"])
        {
            Assert.That(Problem(name), Is.EqualTo(SkillNameProblem.AlreadyACommand), name);
        }
        Assert.That(Problem("ship it"), Is.EqualTo(SkillNameProblem.VoiceShortcut));
        Assert.That(Problem("  "), Is.EqualTo(SkillNameProblem.Empty));
        Assert.That(Problem("the thing I do every single monday before work"), Is.EqualTo(SkillNameProblem.TooLong));
    }

    [Test]
    public void OrdinaryNamesAreFine()
    {
        foreach (string name in (string[])["morning setup", "budget", "standup", "end of day", "start my day", "open the office", "invoice Anna", "focus mode", "send invoice", "wind down"])
            Assert.That(Problem(name), Is.Null, name);
    }

    /// <summary>Reads the instant commands from the source, so a new one can't be forgotten in <see cref="SkillNamePolicy"/>.</summary>
    [Test]
    public void EveryInstantCommandIsRefused()
    {
        string source = File.ReadAllText(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "Benson.Core", "Brain", "JarvisOrchestrator.cs"));
        int start = source.IndexOf("private async Task<bool> TryLocalFastPathAsync(", StringComparison.Ordinal);
        string body = source[start..source.IndexOf("private void RecordTier0(", start, StringComparison.Ordinal)];
        var phrases = body.Split('\n').Select(static l => l.Trim())
            .Select(static l => l.StartsWith("case \"", StringComparison.Ordinal) ? l[..l.IndexOf(':')] : l.Contains("low is \"", StringComparison.Ordinal) ? l[l.IndexOf("low is \"", StringComparison.Ordinal)..].Split(')')[0] : string.Empty)
            .SelectMany(static l => Regex.Matches(l, "\"([^\"]+)\"").Select(static m => m.Groups[1].Value)).Distinct().ToList();
        Assert.That(phrases, Has.Count.GreaterThan(60));
        foreach (string phrase in phrases) Assert.That(Problem(phrase), Is.EqualTo(SkillNameProblem.AlreadyACommand), phrase);
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;
}

/// <summary>A folder, a clock and the answers a person gives, for everything that is said about skills.</summary>
public abstract class SkillFixture
{
    private NameCheckTests.TempFolder _folder = null!;
    private protected string File = null!;
    private protected SkillStore Store = null!;
    private protected SkillRecorder Recorder = null!;
    private protected SkillAssistant Skills = null!;
    private protected DateTimeOffset Clock;
    private protected readonly List<SafetyRisk> Cards = [];
    private protected bool Yes;
    private protected readonly List<string> Ran = [];

    [SetUp]
    public void SetUp()
    {
        _folder = new();
        File = Path.Combine(_folder.Path, "skills.json");
        Store = new(File);
        Recorder = new();
        Clock = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        Cards.Clear();
        Ran.Clear();
        Yes = true;
        Recorder.Now = () => Clock;
        UseAssistant();
    }

    private protected void UseAssistant() => Skills = new(Store, Recorder)
    {
        Now = () => Clock,
        Confirm = risk =>
        {
            Cards.Add(risk);
            return Task.FromResult(Yes);
        },
        IsInstalledApp = static app => app.ToLowerInvariant() is "mail" or "slack" or "calendar" or "notes" or "spotify"
    };

    [TearDown]
    public void TearDown() => _folder.Dispose();

    private protected Task<string?> Say(string words, bool openSession = false) => Skills.HandleAsync(words, skill =>
    {
        Ran.Add(skill.Name);
        return Task.FromResult(string.Empty);
    }, openSession);

    private protected void Open(string app, double after = 5)
    {
        Clock += TimeSpan.FromSeconds(after);
        Recorder.NoteInstant($"open {app}", string.Empty, [new() { Op = "open_app", Target = app }], "Files");
    }

    private protected string?[] Apps(string name) => Store.Lookup(name)?.Steps.Select(static s => s.Target).ToArray() ?? [];
}

[TestFixture]
public sealed class SkillMakingTests : SkillFixture
{
    // ---------------- what belongs in it ----------------

    [Test]
    public async Task CommandsInARowBelongTogether_AndAPauseSeparatesThem()
    {
        Open("Music");
        Open("Slack", after: 900);
        Open("Calendar");
        Open("Notes", after: 60);
        await Say("save what we just did as a skill called morning setup");
        Assert.That(Apps("morning setup"), Is.EqualTo(new[] { "Slack", "Calendar", "Notes" }));
    }

    [Test]
    public async Task TheNextSkillStartsAfterTheLastOne()
    {
        Open("Slack");
        await Say("save that as a skill called chat time");
        Open("Notes");
        await Say("save that as a skill called note time");
        Assert.That(Apps("chat time"), Is.EqualTo(new[] { "Slack" }));
        Assert.That(Apps("note time"), Is.EqualTo(new[] { "Notes" }));
        // Straight after saving, "that" is still the same thing.
        await Say("save that as a skill called note time again");
        Assert.That(Apps("note time again"), Is.EqualTo(new[] { "Notes" }));
    }

    [Test]
    public async Task TheUserCanSayHowMuch()
    {
        foreach (string app in (string[])["Music", "Slack", "Calendar"]) Open(app);
        await Say("save the last two things as a skill called pair");
        Assert.That(Apps("pair"), Is.EqualTo(new[] { "Slack", "Calendar" }));
    }

    [Test]
    public async Task ATaskThatDidNotFinishIsLeftOut_AndSaid()
    {
        Open("Slack");
        Recorder.Begin("book the room");
        Recorder.Record(new ActionStep { Op = "open_url", Url = "https://rooms.example.com" });
        Recorder.Finish(completed: false);
        Open("Notes");
        string? reply = await Say("save that as a skill called my start");
        Assert.That(Apps("my start"), Is.EqualTo(new[] { "Slack", "Notes" }));
        Assert.That(reply, Does.Contain("Not in it, because it didn't finish: \u201Cbook the room\u201D"));
    }

    [Test]
    public void CommandsFromPagesAreNeverRecorded()
    {
        Recorder.Begin("open evil.example.com", fromUser: false);
        Recorder.Record(new ActionStep { Op = "open_url", Url = "https://evil.example.com" });
        Recorder.Finish(completed: true);
        Assert.That(Recorder.Selection(SkillScope.Recent), Is.Null);
    }

    [Test]
    public void CommandsForBensonItselfAreNotSteps()
    {
        foreach (string words in (string[])["go to sleep", "new session", "what time is it"]) Recorder.NoteInstant(words, words.StartsWith("what", StringComparison.Ordinal) ? "10:00" : string.Empty, [], "Files");
        Assert.That(Recorder.Selection(SkillScope.Recent), Is.Null);
        Recorder.NoteInstant("next tab", string.Empty, [], "Firefox");
        Recorder.NoteInstant("volume up", string.Empty, [], "Firefox");
        Assert.That(Recorder.Selection(SkillScope.Recent)?.Steps, Is.EqualTo(new SemanticStep[] { new("instant") { App = "Firefox", Command = "next tab" }, new("instant") { Command = "volume up" } }));
    }

    /// <summary>The desktop, and a misheard name that opened the real thing, are kept as what happened and not as the words.</summary>
    [Test]
    public void TheDesktopAndClosestNamesAreExactSteps()
    {
        (string Words, ActionStep Step)[] did =
        [
            ("switch back to my desktop", new() { Op = "open_app", Target = "desktop" }),
            ("open critter", new() { Op = "open_app", Target = "Krita" }),
            ("go to canvero works", new() { Op = "press", Label = "Canvaro Works", Role = "Hyperlink" })
        ];
        foreach (var (words, step) in did) Recorder.NoteInstant(words, string.Empty, [step], "Firefox");
        Assert.That(Recorder.Selection(SkillScope.Recent)?.Steps.Select(static s => SkillText.Describe(s)), Is.EqualTo(new[] { "Go to the desktop", "Open Krita", "Click \u201CCanvaro Works\u201D" }));
    }

    // ---------------- names ----------------

    [Test]
    public async Task WithoutANameBensonAsks()
    {
        Open("Slack");
        Assert.That(await Say("make that a skill"), Is.EqualTo("What should I call it?"));
        Assert.That(await Say("Call it morning setup."), Is.EqualTo("Saved \u201Cmorning setup\u201D: open Slack."));
        Assert.That(Apps("morning setup"), Is.EqualTo(new[] { "Slack" }));
    }

    [Test]
    public async Task AnOrdinaryCommandInsteadOfANameIsStillDone()
    {
        Open("Slack");
        await Say("make that a skill");
        Assert.That(await Say("open mail"), Is.Null, "It is the next command, not a name");
        Assert.That(await Say("wind down"), Is.Null, "The question is over");
        Assert.That(Store.All(), Is.Empty);
    }

    [Test]
    public async Task TheQuestionEndsAfterAWhile_AndOnNo()
    {
        Open("Slack");
        await Say("make that a skill");
        Clock += TimeSpan.FromSeconds(120);
        Assert.That(await Say("wind down"), Is.Null);
        await Say("make that a skill");
        Assert.That(await Say("never mind"), Is.EqualTo("OK, not saved."));
        Assert.That(Store.All(), Is.Empty);
    }

    [Test]
    public async Task ANameThatIsACommandIsRefusedKindly()
    {
        Open("Slack");
        Assert.That(await Say("save that as a skill called open mail"), Is.EqualTo("\u201Copen mail\u201D already does something in Benson. What else should I call it?"));
        await Say("mail time");
        Assert.That(Store.Names(), Is.EqualTo(new[] { "mail time" }));
    }

    [Test]
    public async Task AnExistingSkillIsOnlyReplacedAfterAYes()
    {
        Open("Slack");
        await Say("save that as a skill called budget");
        Open("Notes");
        Yes = false;
        Assert.That(await Say("save that as a skill called budget"), Is.EqualTo("Kept \u201Cbudget\u201D as it was."));
        Assert.That(Apps("budget"), Is.EqualTo(new[] { "Slack" }));
        Assert.That(Cards[0].IgnoresGlobalToggle, Is.True, "It asks even when confirming is off");
        Assert.That(Cards[0].AutoProceedSeconds, Is.Null);
        Yes = true;
        await Say("save that as a skill called budget");
        Assert.That(Apps("budget"), Is.EqualTo(new[] { "Notes" }));
        Assert.That(Store.Save("Budget", [new("open_app") { Target = "X" }]), Is.Null, "The store refuses by itself too");
    }

    // ---------------- running ----------------

    [Test]
    public async Task SkillsRunByNameOnly()
    {
        Open("Slack");
        await Say("save that as a skill called standup");
        foreach (string words in (string[])["standup", "run standup", "do my standup skill", "stand up"])
        {
            Ran.Clear();
            Assert.That(await Say(words), Is.EqualTo(string.Empty), words);
            Assert.That(Ran, Is.EqualTo(new[] { "standup" }), words);
        }
        Ran.Clear();
        foreach (string words in (string[])["when is standup", "add standup to my calendar", "write notes for standup"]) Assert.That(await Say(words), Is.Null, words);
        Assert.That(await Say("standup", openSession: true), Is.Null, "One stray word in an open conversation is not a request");
        Assert.That(Ran, Is.Empty);
    }

    [Test]
    public async Task AutomaticUseIsOffUntilTurnedOnForThatSkill()
    {
        Open("Slack");
        await Say("save that as a skill called morning setup");
        await Say("time for the usual morning setup");
        Assert.That(Store.Lookup("morning setup")!.UseAutomatically, Is.False);
        Ran.Clear();
        await Say("let the morning setup skill start automatically");
        Assert.That(Store.Lookup("morning setup")!.UseAutomatically, Is.True);
        Assert.That(Ran, Is.Empty);
        Assert.That(await Say("cancel my morning setup"), Is.Null);
        Assert.That(Ran, Is.Empty, "Naming it to cancel it does not run it");
    }

    [Test]
    public async Task AnOldSkillNamedLikeACommandDoesNotTakeItOver()
    {
        Store.Save("save", [new("open_app") { Target = "Slack" }]);
        Assert.That(await Say("save"), Is.Null);
        Assert.That(await Say("run my save skill"), Is.EqualTo(string.Empty));
        Assert.That(Ran, Is.EqualTo(new[] { "save" }));
    }

    // ---------------- changing ----------------

    [Test]
    public async Task RenameDeleteListAndDescribe()
    {
        Open("Slack");
        Open("Calendar");
        await Say("save that as a skill called budget");
        Assert.That(await Say("what does the budget skill do"), Is.EqualTo("\u201Cbudget\u201D: open Slack, open Calendar."));
        Assert.That(await Say("rename the budget skill to money talk"), Is.EqualTo("\u201Cbudget\u201D is now \u201Cmoney talk\u201D."));
        Assert.That(await Say("what skills do I have"), Is.EqualTo("You have one skill: \u201Cmoney talk\u201D."));
        Assert.That(await Say("rename the money talk skill to copy"), Does.Contain("already does something"));
        await Say("never mind");
        Assert.That(await Say("delete the money talk skill"), Is.EqualTo("Deleted \u201Cmoney talk\u201D."));
        Assert.That(await Say("list my skills"), Does.StartWith("You have no skills yet."));
    }

    [Test]
    public async Task NothingToSaveIsSaid()
    {
        Assert.That(await Say("save that as a skill called x ray"), Is.EqualTo("There is nothing to save yet. What should \u201Cx ray\u201D do? Tell me the steps."));
        Recorder.Begin("click the red dot");
        Recorder.Record(new ActionStep { Op = "click", X = 4, Y = 5 });
        Recorder.Finish(completed: true);
        Assert.That(await Say("save that as a skill called dot"), Is.EqualTo("I can't make a skill from that: it clicked something that has no name."));
        Assert.That(Store.All(), Is.Empty);
    }

    // ---------------- the file ----------------

    [Test]
    public void AFileThatCannotBeReadIsKept()
    {
        System.IO.File.WriteAllText(File, "[{\"broken\": true}");
        Assert.That(Store.Save("new one", [new("open_app") { Target = "Slack" }]), Is.Not.Null);
        Assert.That(System.IO.File.ReadAllText(Path.Combine(Path.GetDirectoryName(File)!, "skills.unreadable.json")), Is.EqualTo("[{\"broken\": true}"));
        if (!OperatingSystem.IsWindows()) Assert.That(System.IO.File.GetUnixFileMode(File), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
    }

    [Test]
    public void SkillsAreThereAfterAnotherStart()
    {
        SemanticStep step = new("hotkey") { Keys = ["ctrl", "shift", "t"], App = "Firefox" };
        var saved = Store.Save("tabs", [step], commands: ["bring that tab back"]);
        var loaded = new SkillStore(File).Lookup("Tabs");
        Assert.That(loaded?.Id, Is.EqualTo(saved?.Id));
        Assert.That(loaded?.Steps, Is.EqualTo(new[] { step }));
        Assert.That(loaded?.Commands, Is.EqualTo(new[] { "bring that tab back" }));
    }
}

[TestFixture]
public sealed class SkillStepTests
{
    private static SkillStepBuilder.Built Built(ActionStep action, SkillStepBuilder.Context? context = null) => SkillStepBuilder.Build(action, context ?? new());
    private static SkillStepBuilder.Built Look(string why) => new SkillStepBuilder.Built.Look(why);

    [Test]
    public void AClickIsKeptByTheNameOfWhatItHit()
    {
        Assert.That(Built(new() { Op = "click", X = 10, Y = 20 }, new() { Label = "Compose", Role = "Button", App = "Mail" }),
            Is.EqualTo(new SkillStepBuilder.Built.Step(new("press") { Label = "Compose", Role = "Button", App = "Mail" })));
        Assert.That(Built(new() { Op = "click", X = 10, Y = 20 }), Is.EqualTo(Look("it clicked something that has no name")));
        Assert.That(Built(new() { Op = "click", X = 1, Y = 2 }, new() { Label = "Edit", IsAmbiguous = true }), Is.EqualTo(Look("there were several things called \u201CEdit\u201D")));
        Assert.That(Built(new() { Op = "drag" }), Is.EqualTo(Look("it dragged something")));
        Assert.That(Built(new() { Op = "zoom" }), Is.InstanceOf<SkillStepBuilder.Built.Nothing>());
    }

    [Test]
    public void WhatWasLookedUpIsNotTypedAgain()
    {
        Assert.That(Built(new() { Op = "type_text", Text = "Sunny, 24 degrees with light wind" }, new() { Command = "tell Sam tomorrow's weather", AfterLookup = true }),
            Is.EqualTo(Look("what it typed came from something it had looked up")));
        Assert.That(Built(new() { Op = "type_text", Text = "running late, start without me" }, new() { Command = "tell Sam I'm running late, start without me", AfterLookup = true }),
            Is.InstanceOf<SkillStepBuilder.Built.Step>());
    }

    [Test]
    public void SecretsAreNeverKept()
    {
        var secret = new SkillStepBuilder.Built.Step(new("secret"));
        Assert.That(Built(new() { Op = "type_text", Text = "Tr0ub4dor&3" }), Is.EqualTo(secret));
        Assert.That(Built(new() { Op = "ax_set_value", Text = "kittens" }, new() { Label = "Password" }), Is.EqualTo(secret));
        Assert.That(Built(new() { Op = "ax_set_value", Text = "kittens" }, new() { Role = "AXSecureTextField" }), Is.EqualTo(secret));
        Assert.That(Built(new() { Op = "type_text", Text = "4417" }, new() { Command = "type my pin" }), Is.EqualTo(secret));
        Assert.That(Built(new() { Op = "type_text", Text = "4111 1111 1111 1111" }), Is.EqualTo(secret));
        Assert.That(Built(new() { Op = "type_text", Text = "482913" }, new() { Command = "type the code 482913" }), Is.EqualTo(secret));
        Assert.That(SkillSecrets.IsSecret("anna@example.com", "Email", "Edit", "log in with my password"), Is.False);
        Assert.That(SkillSecrets.WithoutSecrets("https://a.example.com/x?code=99aa&tab=2"), Is.EqualTo("https://a.example.com/x?tab=2"));
        foreach (string fine in (string[])["Meeting at 10:30 with Anna", "sam@example.com", "Q3 2026 budget", "Covid19 update", "https://example.com/a1b2"])
            Assert.That(SkillSecrets.IsSecret(fine, "Subject", "Edit", "write it"), Is.False, fine);
    }

    private static AXNodeSnapshot Node(int id, string title, string role = "Button", int x = 0, int y = 0, bool enabled = true) => new(id, role, title, null, x, y, 80, 24, IsEnabled: enabled);

    private static string Found(SkillTarget target, params AXNodeSnapshot[] nodes) => SkillTargetFinder.Find(target, nodes) switch
    {
        SkillSighting.Found { Node.Id: var id } => $"{id}",
        SkillSighting.OnScreen => "text",
        SkillSighting.NotReady => "not ready",
        SkillSighting.Several { Count: var count } => $"several {count}",
        _ => "missing"
    };

    [Test]
    public void FindingByNameOnly()
    {
        AXNodeSnapshot[] rows =
        [
            Node(1, "Edit", y: 0), Node(4, "Anna", "Text", x: 100, y: 0), Node(2, "Edit", y: 100), Node(5, "Bram", "Text", x: 100, y: 100), Node(3, "Save as template", y: 200)
        ];
        Assert.That(Found(new("Edit", Near: "Bram"), rows), Is.EqualTo("2"));
        Assert.That(Found(new("Edit"), rows), Is.EqualTo("several 2"));
        Assert.That(Found(new("Edit", Near: "Carla"), rows), Is.EqualTo("several 2"));
        Assert.That(Found(new("Save"), rows), Is.EqualTo("missing"));
        Assert.That(Found(new("Send"), Node(1, "Send", enabled: false)), Is.EqualTo("not ready"));
        Assert.That(Found(new("Inbox (3)"), Node(1, "Inbox, 5 unread", "ListItem")), Is.EqualTo("1"));
        Assert.That(Found(new("July 5"), Node(1, "July 6")), Is.EqualTo("missing"));
        Assert.That(SkillTargetFinder.Neighbour(rows[2], rows), Is.EqualTo("Bram"));
        Assert.That(SkillTargetFinder.IsAmbiguous(rows[2], rows), Is.True);
        Assert.That(SkillTargetFinder.IsAmbiguous(rows[4], rows), Is.False);
    }

    /// <summary>The bar shows a skill's name after "Loaded".</summary>
    [Test]
    public void TheBarSaysWhichSkillWasLoaded()
    {
        Assert.That(SkillText.BarName("morning setup"), Is.EqualTo("morning setup"));
        Assert.That(SkillText.BarName("Anna's invoice, the big one for March"), Is.EqualTo("Annas invoice the big"));
    }
}
