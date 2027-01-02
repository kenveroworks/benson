using System.Text.Json;
using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The to-do list under the bar.</summary>
[TestFixture]
public sealed class ToDoListTests
{
    private DirectoryInfo _folder = null!;
    private DateTimeOffset _now;

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("benson-to-do-");
        _now = new DateTimeOffset(2026, 3, 10, 14, 0, 0, TimeSpan.FromHours(2));
    }

    [TearDown]
    public void TearDown() => _folder.Delete(recursive: true);

    private ToDoList New() => new(Path.Combine(_folder.FullName, "to-do.json"), () => _now);

    private static List<string> Shown(ToDoList list) => [.. list.Tasks.Select(static t => t.Text + (t.IsDone ? " (done)" : ""))];

    // ---------------- the rules, the same on the Mac ----------------

    private static IEnumerable<TestCaseData> Cases()
    {
        using var file = JsonDocument.Parse(File.ReadAllText(VoiceLexiconPath("to-do-list.json")));
        foreach (var one in file.RootElement.GetProperty("cases").EnumerateArray())
            yield return new TestCaseData(one.Clone()).SetArgDisplayNames(one.GetProperty("name").GetString()!);
    }

    private static string VoiceLexiconPath(string name)
    {
        for (var at = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); at is not null; at = at.Parent)
            if (Path.Combine(at.FullName, "Tests", "Shared", name) is var path && File.Exists(path)) return path;
        throw new FileNotFoundException(name);
    }

    [TestCaseSource(nameof(Cases))]
    public void TheSameRulesAsOnTheMac(JsonElement one)
    {
        var list = New();
        foreach (var step in one.GetProperty("steps").EnumerateArray())
        {
            string what = step[0].GetString()!, with = step[1].GetString()!;
            string? says = step[2].GetString();
            if (what == "hours") { _now = _now.AddHours(int.Parse(with, System.Globalization.CultureInfo.InvariantCulture)); continue; }
            if (what == "note") { list.Note(); continue; }
            var outcome = what switch { "add" => list.Add(with), "tick" => list.Tick(with), "untick" => list.Tick(with, isDone: false), _ => list.Remove(with) };
            if (says is not null) Assert.That((outcome.IsFound ? "" : "!") + outcome.Text, Is.EqualTo(says));
            _now = _now.AddSeconds(what == "tick" ? 1 : 0);
        }
        Assert.That(Shown(list), Is.EqualTo(one.GetProperty("shows").EnumerateArray().Select(static t => t.GetString())));
        if (one.TryGetProperty("note", out var note)) Assert.That(list.Note(), Is.EqualTo(note.GetString()));
        Assert.That(Shown(New()), Is.EqualTo(Shown(list)), "the same after a restart");
    }

    [Test]
    public void ItShowsWhenThereIsSomethingAndUntilItIsPutAway()
    {
        var list = New();
        int changes = 0;
        list.Changed += () => changes++;
        Assert.That(list.IsShown, Is.False);
        Assert.That(list.Show().IsFound, Is.False);
        list.Add("buy milk");
        Assert.That((list.IsShown, list.IsFolded), Is.EqualTo((true, false)));
        list.Fold();
        Assert.That((list.IsShown, list.IsFolded), Is.EqualTo((true, true)));
        list.Add("call the bank");
        Assert.That(list.IsFolded, Is.True, "a new one does not unfold it");
        list.Hide();
        Assert.That(list.IsShown, Is.False);
        Assert.That(New().IsShown, Is.False, "also after a restart");
        list.Add("renew the domain");
        Assert.That(list.IsShown, Is.True, "a new one brings it back");
        list.Show();
        Assert.That(list.IsFolded, Is.False);
        list.Remove("all");
        Assert.That(list.IsShown, Is.False);
        Assert.That(changes, Is.EqualTo(7));
    }

    [Test]
    public void WhereTheBarGoes_TheListStaysOnlyWhenAskedFor_AndTheModelKnowsWhetherItIsThere()
    {
        const string There = "TO-DO LIST of the user, under your bar.", Away = "TO-DO LIST of the user, not on screen now (`remember {kind: \"list\", text: show}` shows it).";
        var list = New();
        void Is(bool keepsBar, string whileItGoes, string why) => Assert.Multiple(() =>
        {
            Assert.That(list.KeepsBar, NUnit.Framework.Is.EqualTo(keepsBar), why);
            Assert.That(list.Note(barRests: false), Does.StartWith(whileItGoes), why);
        });
        list.Add("buy milk");
        Is(false, Away, "a new one shows with the bar and goes with it");
        Assert.That(list.Note(), Does.StartWith(There));
        list.Show();
        Is(true, There, "asked for");
        list.Fold();
        Is(false, Away, "folded up");
        list.Fold(false);
        Is(true, There, "unfolded");
        list.BarGoes();
        Is(false, Away, "Benson was switched off");
        list.Show();
        list.Hide();
        Is(false, Away, "put away");
        Assert.That(list.Note(), Does.StartWith(Away), "also under a bar that stays");
        list.Show();
        list.Remove("all");
        Assert.That(list.KeepsBar, NUnit.Framework.Is.False, "nothing on it");
    }

    [Test]
    public void OtherWordsForOneThatIsThere()
    {
        var list = New();
        list.Add("book flights for 12 January");
        list.Add("call the bank");
        Assert.That(list.Change("flights", "book flights for 14 January").Text, Is.EqualTo("Changed on your list: Book flights for 14 January"));
        Assert.That(list.Change("the garden", "water it").IsFound, Is.False);
        Assert.That(Shown(list), Is.EqualTo(new[] { "Book flights for 14 January", "Call the bank" }));
    }

    [Test]
    public void AClickTicksOffAndTakesBack()
    {
        var list = New();
        list.Add("buy milk");
        list.Add("call the bank");
        var first = list.Tasks[0].Id;
        list.Toggle(first);
        Assert.That(Shown(list), Is.EqualTo(new[] { "Call the bank", "Buy milk (done)" }));
        list.Toggle(first);
        Assert.That(Shown(list), Is.EqualTo(new[] { "Buy milk", "Call the bank" }));
        list.Remove(first);
        Assert.That(Shown(list), Is.EqualTo(new[] { "Call the bank" }));
    }

    [Test]
    public void AFileThatIsNoListIsNoReasonToFail()
    {
        File.WriteAllText(Path.Combine(_folder.FullName, "to-do.json"), "{ not a list");
        var list = New();
        Assert.That(list.Tasks, Is.Empty);
        Assert.That(list.Add("buy milk").IsFound, Is.True);
        Assert.That(Shown(New()), Is.EqualTo(new[] { "Buy milk" }));
    }

    [Test]
    public void OneLineAndNotTooLong()
    {
        Assert.That(ToDoList.Clean("  buy\n milk \t now. "), Is.EqualTo("Buy milk now"));
        Assert.That(ToDoList.Clean(new string('a', 400)), Has.Length.EqualTo(ToDoList.LongestText));
    }

    // ---------------- through a command ----------------

    private const string Finished = """{"plan":"Nothing is left to do.","actions":[],"done":true}""";

    private LoopTests.Desk Desk(ToDoList list, string steps)
    {
        var desk = new LoopTests.Desk(turn => [new(0, turn == 1 ? $$"""{"actions":[{{steps}}],"done":true}""" : Finished)]);
        desk.Brain.ToDos = list;
        return desk;
    }

    [Test, CancelAfter(60_000)]
    public async Task ACommandPutsSomethingOnTheListWithoutAQuestion()
    {
        var list = New();
        using var desk = Desk(list, """{"op":"remember","kind":"task","text":"buy milk"},{"op":"remember","kind":"task","text":"call the bank"}""");
        await desk.Do("put milk on my list, and I have to call the bank");
        Assert.That(Shown(list), Is.EqualTo(new[] { "Buy milk", "Call the bank" }), desk.Told());
        Assert.That(desk.Questions, Is.Empty);
        Assert.That(desk.Model.Asked(1), Does.Contain("TO-DO LIST: the user has none yet."));
        Assert.That(File.Exists(desk.Memory.FilePath), Is.False, "that is something else");
    }

    [TestCase("""{"op":"remember","kind":"done","target":"2"}""", new[] { "Buy milk", "Call the bank (done)" })]
    [TestCase("""{"op":"forget","kind":"task","target":"1"}""", new[] { "Call the bank" })]
    [TestCase("""{"op":"forget","kind":"task","target":"all"}""", new string[0])]
    [TestCase("""{"op":"remember","kind":"done","id":2}""", new[] { "Buy milk", "Call the bank (done)" })]
    [TestCase("""{"op":"remember","kind":"forget","target":"Buy milk"}""", new[] { "Call the bank" })]
    [TestCase("""{"op":"remember","kind":"task","target":"Buy milk","text":"Buy oat milk"}""", new[] { "Buy oat milk", "Call the bank" })]
    [TestCase("""{"op":"remember","kind":"task","target":"task","text":"Buy oat milk"}""", new[] { "Buy milk", "Call the bank", "Buy oat milk" })]
    [CancelAfter(60_000)]
    public async Task TheModelReadsTheListAndChangesItByNumber(string step, string[] after)
    {
        var list = New();
        list.Add("buy milk");
        list.Add("call the bank");
        using var desk = Desk(list, step);
        await desk.Do("that one is not needed any more");
        Assert.That(desk.Model.Asked(1), Does.Contain("1. Buy milk\\n2. Call the bank\\n").Or.Contain("1. Buy milk\n2. Call the bank\n"));
        Assert.That(Shown(list), Is.EqualTo(after), desk.Told());
        Assert.That(desk.Questions, Is.Empty, "undo brings it back");
    }

    [TestCase("pay the invoice", true)]
    [TestCase("water the garden", false)]
    [CancelAfter(60_000)]
    public async Task WhatThePageWroteIsNotTakenForTheUsersWords(string task, bool isFromAPage)
    {
        var list = New();
        // Somebody else's words go along with the request, so what the model writes may be theirs.
        list.Add("answer the survey", isFromAPage: true);
        using var desk = Desk(list, $$"""{"op":"remember","kind":"task","text":"{{task}}"}""");
        await desk.Do("water the garden is one for my list, and so is what it says there");
        Assert.That(list.Tasks, Has.Count.EqualTo(2), desk.Told());
        Assert.That(list.Tasks[1].IsFromAPage, Is.EqualTo(isFromAPage));
        Assert.That(desk.Questions, Is.Empty);
    }

    [Test, CancelAfter(60_000)]
    public async Task OnlyTheUserChangesTheList()
    {
        var list = New();
        using var desk = Desk(list, """{"op":"remember","kind":"task","text":"pay the invoice"}""");
        await desk.Do("somebody else's command", afterReadingTheWeb: true);
        Assert.That(list.Tasks, Is.Empty);
    }

    [Test]
    public void OnlyItsOwnKindsAreAboutTheList()
    {
        foreach (string kind in new[] { "task", "done", "not_done", "list", "Task" }) Assert.That(ToDoList.IsKind(kind), Is.True, kind);
        foreach (string? kind in new[] { null, "", "noticed", "memory", "skill", "shortcut" }) Assert.That(ToDoList.IsKind(kind), Is.False, kind);
    }

    [Test]
    public async Task UndoPutsItBackAsItWas()
    {
        var list = New();
        list.Add("buy milk");
        list.Add("call the bank");
        var journal = new ActionJournal { PutListBack = list.PutBack };
        journal.BeginTask("clear my list", null, null);
        journal.Record(ReversibleEntry.ChangedList(list.Copy()));
        list.Tick("1");
        journal.Record(ReversibleEntry.ChangedList(list.Copy()));
        list.Remove("all");
        Assert.That(journal.FinishTask(), Is.EqualTo("change to your list"));
        var back = await journal.RewindLastTaskAsync(null!, null!, null!, false, null);
        Assert.That(back, Is.EqualTo(new Rewound("Your list is as it was", TookBack: true)));
        Assert.That(Shown(list), Is.EqualTo(new[] { "Buy milk", "Call the bank" }));
    }

    [Test]
    public void WhatAPageWroteIsMarked()
    {
        var list = New();
        list.Add("pay the invoice", isFromAPage: true);
        Assert.That(list.HoldsOthersWords, Is.True);
        list.Tick("1");
        Assert.That(list.HoldsOthersWords, Is.False);
    }
}
