using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Skills written and changed by hand in Settings.</summary>
[TestFixture]
public sealed class SkillDraftTests
{
    private static readonly HashSet<string> Installed = ["slack", "discord", "terminal", "notes"];
    private static string Named(string app) => app.Length == 0 ? app : char.ToUpperInvariant(app[0]) + app[1..];
    private static (IReadOnlyList<SemanticStep> Steps, SkillDraftProblem? Problem) Build(SkillDraft draft) => draft.Built("Firefox", Named, static app => Installed.Contains(app.ToLowerInvariant()));

    private static SkillDraft Draft(params SkillDraftStep[] rows)
    {
        var draft = new SkillDraft();
        draft.Steps.Clear();
        draft.Steps.AddRange(rows);
        return draft;
    }

    private static IReadOnlyList<SemanticStep> Steps(SkillDraft draft)
    {
        var (steps, problem) = Build(draft);
        Assert.That(problem, Is.Null);
        return steps;
    }

    private static string? Problem(params SkillDraftStep[] rows) => Build(Draft(rows)).Problem?.Text;

    // ---------------- writing one ----------------

    [Test]
    public void EachKindOfStepIsWhatBensonWouldHaveSaved()
    {
        var steps = Steps(Draft(
            new(SkillStepKind.OpenApp, "slack"), new(SkillStepKind.Click, "Threads"), new(SkillStepKind.Type, "hello there"), new(SkillStepKind.Keys, "Enter"), new(SkillStepKind.Arrange, place: SkillPlace.Left),
            new(SkillStepKind.OpenSite, "chess.com"), new(SkillStepKind.OpenSite, "https://news.example.org/today?x=1", SkillPlace.Right), new(SkillStepKind.Keys, "Ctrl Shift T"),
            new(SkillStepKind.Words, "Play the newest video from my subscriptions"), new(SkillStepKind.CloseApp, "notes")));
        Assert.That(steps.Select(static s => s.Op), Is.EqualTo(new[] { "open_app", "press", "type_text", "key", "arrange_window", "open_url", "open_url", "hotkey", "look", "close_app" }));
        Assert.That(steps[0].Target, Is.EqualTo("Slack"));
        Assert.That(steps[1].Label, Is.EqualTo("Threads"));
        Assert.That(steps.Skip(1).Take(4).Select(static s => s.App), Is.All.EqualTo("Slack"), "Steps happen in the app opened before them");
        Assert.That(steps[4].Layout, Is.EqualTo("left"));
        Assert.That(steps[5].Url, Is.EqualTo("https://chess.com"));
        Assert.That(steps[5].Asked, Is.True, "The user wrote the address");
        Assert.That(steps[5].Layout, Is.Null);
        Assert.That(steps[6].Url, Is.EqualTo("https://news.example.org/today?x=1"));
        Assert.That(steps[6].Layout, Is.EqualTo("right"));
        Assert.That(steps[7].Keys, Is.EqualTo(new[] { "ctrl", "shift", "t" }));
        Assert.That(steps[7].App, Is.EqualTo("Firefox"));
        Assert.That(steps[8].Command, Is.EqualTo("Play the newest video from my subscriptions"));
        Assert.That(SkillText.Describe(steps[6]), Is.EqualTo("Open news.example.org/today in its own window on the right"));
    }

    [TestCase("Ctrl T", "ctrl t")]
    [TestCase("ctrl+t", "ctrl t")]
    [TestCase("Ctrl + Shift + T", "ctrl shift t")]
    [TestCase("shift and control and 4", "shift ctrl 4")]
    [TestCase("Enter", "enter")]
    [TestCase("return", "enter")]
    [TestCase("the", null)]
    [TestCase("page down", "pagedown")]
    [TestCase("Up arrow", "up")]
    [TestCase("ctrl-c", "ctrl c")]
    [TestCase("Ctrl", null)]
    [TestCase("a b", null)]
    [TestCase("alt + space bar", "alt space")]
    [TestCase("enter key", "enter")]
    [TestCase("windows left", "win left")]
    [TestCase("ctrl +", "ctrl +")]
    [TestCase("ctrl++", "ctrl +")]
    public void KeysAreReadHoweverTheyAreWritten(string written, string? keys) =>
        Assert.That(SkillDraft.KeysIn(written) is { } found ? string.Join(' ', found) : null, Is.EqualTo(keys));

    [Test]
    public void Addresses()
    {
        Assert.That(SkillDraft.Address("chess.com"), Is.EqualTo("https://chess.com"));
        Assert.That(SkillDraft.Address("http://localhost:3000/a"), Is.EqualTo("http://localhost:3000/a"));
        foreach (string bad in (string[])["chess", "my favourite site", "file:///etc/passwd", "javascript:alert(1)", ".com", "chess."]) Assert.That(SkillDraft.Address(bad), Is.Null, bad);
    }

    [Test]
    public void WhatIsWrongIsSaidWithTheNumberOfTheStep()
    {
        Assert.That(Problem(), Is.EqualTo("Add at least one step."));
        Assert.That(Problem(new(SkillStepKind.OpenApp, "Slack"), new(SkillStepKind.Click, "  ")), Is.EqualTo("Step 2 is empty. Fill it in or remove it."));
        Assert.That(Problem(new SkillDraftStep(SkillStepKind.OpenApp, "youtube")), Does.StartWith("Step 1 needs an app on this computer"));
        Assert.That(Problem(new SkillDraftStep(SkillStepKind.OpenSite, "the news")), Does.StartWith("Step 1 needs a web address"));
        Assert.That(Problem(new SkillDraftStep(SkillStepKind.Keys, "the big one")), Does.StartWith("Step 1 needs a key"));
        Assert.That(Problem(new SkillDraftStep(SkillStepKind.Words, string.Concat(Enumerable.Repeat("look ", 100)))), Does.StartWith("Step 1 is too long"));
    }

    [Test]
    public void PrivateTextIsNeverSaved()
    {
        string key = "sk-" + "ant-api03-" + string.Concat(Enumerable.Repeat("Ab3dEf6h", 6));
        Assert.That(Problem(new(SkillStepKind.OpenApp, "Notes"), new(SkillStepKind.Type, key)), Does.Contain("never saved"));
        Assert.That(Problem(new SkillDraftStep(SkillStepKind.Words, $"log in with {key}")), Does.Contain("never saved"));
    }

    // ---------------- changing one ----------------

    private static readonly BensonSkill Recorded = new()
    {
        Name = "standup",
        Steps =
        [
            new("open_app") { Target = "Slack" },
            new("press") { Label = "Standup", Role = "Button", Near = "Channels", App = "Slack" },
            new("type_text") { Text = "Good morning", App = "Slack", NeedsFocus = true },
            new("press") { Label = "Do not disturb", Role = "CheckBox", App = "Slack", State = "on" },
            new("look") { App = "Slack", Note = "it clicked something that has no name" }
        ]
    };

    [Test]
    public void StepsThatAreLeftAloneStayExactlyAsTheyWere()
    {
        Assert.That(Steps(new(Recorded)), Is.EqualTo(Recorded.Steps));
        // Moved, with one taken out.
        var draft = new SkillDraft(Recorded);
        draft.Move(draft.Steps[1].Id, by: 1);
        draft.Steps.RemoveAt(4);
        Assert.That(Steps(draft), Is.EqualTo(new[] { Recorded.Steps[0], Recorded.Steps[2], Recorded.Steps[1], Recorded.Steps[3] }));
        draft.Move(draft.Steps[0].Id, by: -1);
        Assert.That(draft.Steps, Has.Count.EqualTo(4), "The first one can't go higher");
    }

    [Test]
    public void AChangedTextKeepsWhatIsKnownAboutTheStep()
    {
        var draft = new SkillDraft(Recorded);
        draft.Steps[2].Text = "Morning all";
        var steps = Steps(draft);
        Assert.That(steps[2].Text, Is.EqualTo("Morning all"));
        Assert.That(steps[2].NeedsFocus, Is.True);
        Assert.That(steps[2].App, Is.EqualTo("Slack"));
        Assert.That(steps[1], Is.EqualTo(Recorded.Steps[1]));
    }

    [Test]
    public void AnotherAppTakesItsStepsWithIt()
    {
        var draft = new SkillDraft(Recorded);
        draft.Steps[0].Text = "discord";
        Assert.That(draft.Elsewhere("Firefox", Named), Is.Empty);
        var steps = Steps(draft);
        Assert.That(steps[0].Target, Is.EqualTo("Discord"));
        Assert.That(steps.Skip(1).Select(static s => s.App), Is.All.EqualTo("Discord"));
        Assert.That(steps[1].Near, Is.EqualTo("Channels"));
    }

    [Test]
    public void AStepThatHappensSomewhereElseSaysWhere()
    {
        var draft = new SkillDraft(Recorded);
        Assert.That(draft.Elsewhere("Firefox"), Is.Empty);
        draft.Steps.Insert(1, new(SkillStepKind.OpenApp, "Notes"));
        Assert.That(draft.Elsewhere("Firefox"), Is.EqualTo(new Dictionary<Guid, string> { [draft.Steps[2].Id] = "Slack" }), "The ones after it are in Slack again");
        // A page opens in whichever browser is the default one now.
        var site = new SkillDraft(new BensonSkill { Name = "x", Steps = [new("open_url") { Url = "https://chess.com" }, new("arrange_window") { Layout = "left", App = "Brave" }] });
        Assert.That(site.Elsewhere("Firefox"), Is.Empty);
    }

    [Test]
    public void AStepWithoutATargetCanBePutInWords()
    {
        var draft = new SkillDraft(Recorded);
        Assert.That(draft.Steps[3].Kind, Is.EqualTo(SkillStepKind.Fixed), "\u201CTurn on\u201D is more than a click");
        Assert.That(draft.Steps[4].Kind, Is.EqualTo(SkillStepKind.Words));
        Assert.That(draft.Steps[4].Text, Is.Empty);
        draft.Steps[4].Text = "Open the thread from Anna";
        var last = Steps(draft)[^1];
        Assert.That(last.Command, Is.EqualTo("Open the thread from Anna"));
        Assert.That(last.Note, Is.Null);
        Assert.That(last.App, Is.EqualTo("Slack"));
    }

    [Test]
    public void AnotherKindStartsAnew_AndGoingBackBringsTheOldOne()
    {
        var row = new SkillDraftStep(Recorded.Steps[1]);
        row.Become(SkillStepKind.Type);
        Assert.That(row.Text, Is.EqualTo("Standup"));
        row.Become(SkillStepKind.Arrange);
        Assert.That(row.Text, Is.Empty);
        Assert.That(row.Place, Is.EqualTo(SkillPlace.Left));
        row.Become(SkillStepKind.OpenSite);
        Assert.That(row.Place, Is.EqualTo(SkillPlace.Tab));
        row.Become(SkillStepKind.Click);
        Assert.That(row.IsAsSaved, Is.True);
    }

    [Test]
    public void OnlyAWebsiteCanStayATab()
    {
        Assert.That(SkillSettingsText.PlacesFor(SkillStepKind.OpenSite), Does.Contain(SkillPlace.Tab));
        Assert.That(SkillSettingsText.PlacesFor(SkillStepKind.Arrange), Does.Not.Contain(SkillPlace.Tab));
        foreach (var place in SkillSettingsText.PlacesFor(SkillStepKind.Arrange).Skip(1))
            Assert.That(new SkillDraftStep(new SemanticStep("arrange_window") { Layout = WindowArranger.Key(place.Layout()!.Value) }).Place, Is.EqualTo(place));
    }

    // ---------------- keeping it ----------------

    [Test]
    public void AChangedSkillIsStillTheSameOne()
    {
        using var folder = new NameCheckTests.TempFolder();
        var store = new SkillStore(Path.Combine(folder.Path, "skills.json"));
        var old = store.Save("standup", Recorded.Steps)!;
        store.SetUseAutomatically("standup", true);
        for (int i = 0; i < 3; i++) store.RecordFailure(old.Id);
        var (result, changed) = store.Keep(old.Id, "Daily standup", [.. Recorded.Steps.Take(2)]);
        Assert.That(result, Is.EqualTo(SkillEditResult.Saved));
        Assert.That(changed!.Id, Is.EqualTo(old.Id));
        Assert.That(changed.CreatedAt, Is.EqualTo(old.CreatedAt));
        Assert.That(changed.UseAutomatically, Is.True);
        Assert.That(changed.FlaggedNeedsReview, Is.False, "New steps get a fresh start");
        Assert.That(store.Lookup("standup"), Is.Null);
        Assert.That(store.Lookup("daily standup")?.Steps, Has.Count.EqualTo(2));
        Assert.That(store.All(), Has.Count.EqualTo(1));
    }

    [Test]
    public void ANewSkillNeedsItsOwnName()
    {
        using var folder = new NameCheckTests.TempFolder();
        var store = new SkillStore(Path.Combine(folder.Path, "skills.json"));
        SemanticStep[] steps = [new("open_app") { Target = "Slack" }];
        var first = store.Keep(null, "Morning", steps).Skill!;
        Assert.That(store.Keep(null, "morning", steps).Result, Is.EqualTo(SkillEditResult.NameTaken));
        var second = store.Keep(null, "Evening", steps).Skill!;
        Assert.That(store.Keep(second.Id, "Morning!", steps).Result, Is.EqualTo(SkillEditResult.NameTaken));
        Assert.That(store.Keep(null, "  ", steps).Result, Is.EqualTo(SkillEditResult.Failed));
        Assert.That(store.Keep(null, "Nothing", []).Result, Is.EqualTo(SkillEditResult.Failed));
        // Deleted by voice while its window was open: what was written is kept.
        store.Delete("Morning");
        Assert.That(store.Keep(first.Id, "Morning", steps).Result, Is.EqualTo(SkillEditResult.Saved));
        Assert.That(store.All(), Has.Count.EqualTo(2));
    }

    [Test]
    public void TheNameIsCheckedLikeAnyOther()
    {
        using var folder = new NameCheckTests.TempFolder();
        var store = new SkillStore(Path.Combine(folder.Path, "skills.json"));
        SkillDraftProblem? SavedAs(string name)
        {
            var draft = Draft(new SkillDraftStep(SkillStepKind.OpenApp, "slack"));
            draft.Name = name;
            return draft.SaveTo(store, "Firefox", Named, static app => Installed.Contains(app.ToLowerInvariant()));
        }
        Assert.That(SavedAs(" ")?.Text, Does.StartWith("Give it a name."));
        Assert.That(SavedAs("open slack")?.Text, Does.Contain("already does something"));
        Assert.That(SavedAs("chat time"), Is.Null);
        Assert.That(SavedAs("Chat time")?.Text, Is.EqualTo("You already have a skill with that name."));
        Assert.That(store.Lookup("chat time")?.Steps[0].Target, Is.EqualTo("Slack"));
    }
}
