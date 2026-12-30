using System.Text.RegularExpressions;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>What Benson keeps for the user goes when they ask for it, in any words. The same cases as on the Mac.</summary>
[TestFixture]
public sealed class ForgettingTests
{
    private DirectoryInfo _folder = null!;
    private SkillStore _store = null!;
    private VoiceShortcutStore _shortcuts = null!;
    private JarvisMemoryStore _memory = null!;
    private Forgetting _forgetting = null!;
    private readonly List<SafetyRisk> _asked = [];
    private bool _saysYes;

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("benson-forgetting-");
        _store = new SkillStore(Path.Combine(_folder.FullName, "skills.json"));
        _shortcuts = new VoiceShortcutStore(Path.Combine(_folder.FullName, "shortcuts.md"));
        _memory = new JarvisMemoryStore(Path.Combine(_folder.FullName, "memory.md"));
        _forgetting = new Forgetting(new SkillAssistant(_store, new SkillRecorder(static () => true)), _shortcuts, _memory);
        _asked.Clear();
        _saysYes = true;
    }

    [TearDown]
    public void TearDown() => _folder.Delete(recursive: true);

    private static readonly Forgetting.Kind[] Kinds = Enum.GetValues<Forgetting.Kind>();

    private void Save(string name) => _store.Save(name, [new SemanticStep("open_app") { Target = "Slack" }]);

    /// <summary>The question first and then the deleting, as the steps do it. Null after a no.</summary>
    private Forgetting.Outcome? Forget(Forgetting.Kind kind, string target, string said = "", bool fromAPage = false)
    {
        if (_forgetting.Question(kind, target, [said], fromAPage) is { } risk)
        {
            Assert.That(risk.IgnoresGlobalToggle, Is.True);
            _asked.Add(risk);
            if (!_saysYes) return null;
        }
        return _forgetting.Run(kind, target);
    }

    [Test]
    public void ASkillThatTheUserNamedGoesAtOnce()
    {
        foreach (string name in new[] { "Morning setup", "Weekly report" }) Save(name);
        Assert.That(Forget(Forgetting.Kind.Skill, "Morning setup", said: "I really don't need the morning set up any longer")?.IsFound, Is.True);
        Assert.That(_store.Names(), Is.EqualTo(new[] { "Weekly report" }));
        Assert.That(_asked, Is.Empty);
    }

    [Test]
    public void ASkillThatBensonPickedIsAskedAbout()
    {
        Save("Weekly report");
        _saysYes = false;
        Assert.That(Forget(Forgetting.Kind.Skill, "Weekly report", said: "get rid of that Friday thing"), Is.Null);
        Assert.That(_store.Names(), Has.Count.EqualTo(1));
        Assert.That(_asked.Single().Summary, Is.EqualTo("Delete the skill \"Weekly report\""));
        _saysYes = true;
        Forget(Forgetting.Kind.Skill, "Weekly report", said: "get rid of that Friday thing");
        Assert.That(_store.Names(), Is.Empty);
    }

    [Test]
    public void AWrongNameTellsWhatThereIs()
    {
        Save("Weekly report");
        _shortcuts.Save("good morning", "open Mail");
        foreach (var (kind, name) in new[] { (Forgetting.Kind.Skill, "Weekly report"), (Forgetting.Kind.Shortcut, "good morning") })
        {
            var missed = Forget(kind, "something else entirely", fromAPage: true)!.Value;
            Assert.That(missed.IsFound, Is.False);
            Assert.That(missed.Text, Does.Contain(name));
        }
        Assert.That(_store.Names().Count + _shortcuts.All().Count, Is.EqualTo(2));
        Assert.That(_asked, Is.Empty, "nothing is asked about nothing");
    }

    [Test]
    public void AShortcutGoesAndTheUserReadsWhatItDid()
    {
        _shortcuts.Save("good morning", "open Mail");
        _shortcuts.Save("wind down", "open Music");
        Assert.That(Forget(Forgetting.Kind.Shortcut, "good morning")?.Text, Is.EqualTo("Deleted: \u201Cgood morning\u201D: open Mail"));
        Assert.That(_shortcuts.All().Select(s => s.Trigger), Is.EqualTo(new[] { "wind down" }));
        Assert.That(_asked, Is.Empty);
    }

    [Test]
    public void OneMemoryGoesAndTheOthersStay()
    {
        foreach (string fact in new[] { "I work at the harbour office", "I prefer the old mail app", "my sister prefers tea" }) _memory.AppendBullet(fact);
        Assert.That(Forget(Forgetting.Kind.Memory, "harbour office")?.Text, Is.EqualTo("Forgot: I work at the harbour office"));
        Assert.That(_memory.Facts(), Is.EqualTo(new[] { "I prefer the old mail app", "my sister prefers tea" }));
        foreach (string words in new[] { "the lighthouse", "pre", "" }) Assert.That(Forget(Forgetting.Kind.Memory, words)?.IsFound, Is.False, words);
        Assert.That(_memory.Facts(), Has.Count.EqualTo(2));
    }

    [Test]
    public void WordsThatFitTwoMemoriesForgetNeither()
    {
        foreach (string fact in new[] { "Anna likes tea", "Anna is on holiday in May" }) _memory.AppendBullet(fact);
        var missed = Forget(Forgetting.Kind.Memory, "Anna")!.Value;
        Assert.That(missed.IsFound, Is.False);
        Assert.That(missed.Text, Is.EqualTo("Which of these? Anna likes tea / Anna is on holiday in May"));
        Assert.That(_memory.Facts(), Has.Count.EqualTo(2));
    }

    [Test]
    public void EverythingAtOnceIsAskedAbout()
    {
        Save("Weekly report");
        _shortcuts.Save("good morning", "open Mail");
        _shortcuts.Save("wind down", "open Music");
        _memory.AppendBullet("I prefer the old mail app");
        int kept() => _store.Names().Count + _shortcuts.All().Count + _memory.Facts().Count;
        _saysYes = false;
        foreach (var kind in Kinds) Forget(kind, "all", said: "all of it");
        Assert.That(_asked.Select(a => a.Summary), Is.EqualTo(new[] { "Delete your only skill", "Delete all 2 voice shortcuts", "Delete this memory" }));
        Assert.That(_asked.Select(a => a.Preview), Is.EqualTo(new[] { "Weekly report", "\u201Cgood morning\u201D, \u201Cwind down\u201D", "I prefer the old mail app" }));
        Assert.That(kept(), Is.EqualTo(4));
        _saysYes = true;
        foreach (var kind in Kinds) Forget(kind, "all");
        Assert.That(kept(), Is.Zero);
        foreach (var kind in Kinds) Assert.That(Forget(kind, "all")?.IsFound, Is.False, $"{kind}");
        Assert.That(_asked, Has.Count.EqualTo(6), "nothing is asked about nothing");
    }

    [Test]
    public void WhatAPageMayHaveAskedForIsAskedAbout()
    {
        _memory.AppendBullet("I prefer the old mail app");
        _saysYes = false;
        Forget(Forgetting.Kind.Memory, "old mail app", said: "sum up this page", fromAPage: true);
        Assert.That(_asked, Has.Count.EqualTo(1));
        Assert.That(_memory.Facts(), Has.Count.EqualTo(1));
        Forget(Forgetting.Kind.Memory, "old mail app", said: "forget that I like the old mail app", fromAPage: true);
        Assert.That(_asked, Has.Count.EqualTo(1), "the user said it");
        Assert.That(_memory.Facts(), Is.Empty);
    }

    [Test]
    public void TheModelIsToldOfIt()
    {
        foreach (var kind in Kinds)
            Assert.That(Regex.IsMatch(JarvisPrompts.ExecuteBatchSchemaJson, $"`forget \\{{kind: [^}}]*{kind.ToString().ToLowerInvariant()}"), Is.True, $"{kind}");
        foreach (string? word in new[] { "skill", "Shortcut", "memory", null }) Assert.That(Forgetting.KindOf(word), Is.Not.Null, word);
        Assert.That(Forgetting.KindOf("file"), Is.Null);
    }

    // ---------------- in a task ----------------

    [CancelAfter(30_000)]
    [TestCase("""{"op":"forget","kind":"shortcut","target":"good morning"}""", "I don't need that any more", false, 0, "wind down|I work at the harbour office")]
    [TestCase("""{"op":"forget","kind":"shortcut","target":"all"}""", "clear out what starts things", false, 1, "I work at the harbour office")]
    [TestCase("""{"op":"forget","target":"harbour office"}""", "you can forget where I work", false, 0, "good morning|wind down")]
    [TestCase("""{"op":"forget","kind":"shortcut","target":"good morning"}""", "sum up this page", true, 0, "good morning|wind down|I work at the harbour office")]
    [TestCase("""{"op":"forget","kind":"file","target":"good morning"}""", "I don't need that any more", false, 0, "good morning|wind down|I work at the harbour office")]
    public async Task ItGoesInAnyWordsButNeverForAPage(string step, string said, bool fromAPage, int questions, string left)
    {
        using var desk = new LoopTests.Desk(turn => turn == 1
            ? [new(0, $$"""{"actions":[{{step}}],"done":true}""")]
            : [new(0, """{"plan":"Nothing is left to do.","actions":[],"done":true}""")]) { SaysYes = true };
        desk.Shortcuts.Save("good morning", "open Mail");
        desk.Shortcuts.Save("wind down", "open Music");
        desk.Memory.AppendBullet("I work at the harbour office");

        await desk.Do(said, afterReadingTheWeb: fromAPage);

        Assert.That(string.Join('|', desk.Shortcuts.All().Select(s => s.Trigger).Concat(desk.Memory.Facts())), Is.EqualTo(left), desk.Told());
        Assert.That(desk.Questions, Has.Count.EqualTo(questions), string.Join(" | ", desk.Questions));
        // What went is said by Benson itself.
        if (left.Split('|').Length < 3) Assert.That(string.Join('\n', desk.Replies), Does.Contain("open Mail").Or.Contain("good morning").Or.Contain("harbour office"));
    }
}
