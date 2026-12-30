using Benson.Core.Brain;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>"Suggest skills": the same thing three times, and then one question. The Mac has the same tests.</summary>
[TestFixture]
public sealed class SkillHabitsTests
{
    private DirectoryInfo _folder = null!;
    private SkillHabits _habits = null!;
    private DateTimeOffset _clock;
    private string HabitsFile => Path.Combine(_folder.FullName, "skill-habits.json");

    [SetUp]
    public void SetUp()
    {
        _folder = Directory.CreateTempSubdirectory("benson-habits-");
        _clock = DateTimeOffset.FromUnixTimeSeconds(1_798_000_000);
        _habits = new SkillHabits(HabitsFile, () => true) { Now = () => _clock };
    }

    [TearDown]
    public void TearDown() => _folder.Delete(recursive: true);

    private static readonly SemanticStep[] Morning =
    [
        new("open_app") { Target = "Slack" }, new("open_url") { Url = "https://example.org/today" }, new("arrange_window") { Layout = "left", App = "Slack" }
    ];

    [Test]
    public void TheThirdTimeIsTheOneToAskAbout()
    {
        Assert.That(_habits.Note(Morning), Is.False);
        Assert.That(_habits.Note(Morning), Is.False);
        Assert.That(_habits.Note([new("open_app") { Target = "Notes" }, new("key") { Key = "ctrl+n" }]), Is.False, "something else");
        Assert.That(_habits.Note(Morning), Is.True);
        Assert.That(_habits.Note(Morning), Is.True, "nobody was asked yet");
        _habits.Settle(Morning);
        Assert.That(_habits.Note(Morning), Is.False, "asked once, never again");
        // Also not a long while later, and not after a restart.
        _clock += TimeSpan.FromDays(90);
        for (int i = 0; i < 4; i++) Assert.That(_habits.Note(Morning), Is.False);
        var again = new SkillHabits(HabitsFile, () => true) { Now = () => _clock };
        for (int i = 0; i < 4; i++) Assert.That(again.Note(Morning), Is.False);
    }

    [Test]
    public void ItCountsOverARestart()
    {
        _habits.Note(Morning);
        _habits.Note(Morning);
        Assert.That(new SkillHabits(HabitsFile, () => true) { Now = () => _clock }.Note(Morning), Is.True);
    }

    [Test]
    public void SmallDifferencesAreTheSameThing()
    {
        _habits.Note(Morning);
        _habits.Note([.. Morning, new("wait_for") { Text = "Today" }, new("look") { Note = "it changes" }]);
        Assert.That(_habits.Note([.. Morning, new("key") { Key = "ctrl+1" }]), Is.True);
    }

    [Test]
    public void OneStepOrLongAgoIsNoHabit()
    {
        for (int i = 0; i < 5; i++) Assert.That(_habits.Note([new("open_app") { Target = "Slack" }]), Is.False);
        _habits.Note(Morning);
        _habits.Note(Morning);
        _clock += TimeSpan.FromDays(31);
        Assert.That(_habits.Note(Morning), Is.False);
    }

    [Test]
    public void NothingReadableIsKeptAndNothingAtAllWhenOff()
    {
        _habits.Note([.. Morning, new("type_text") { Text = "a very private sentence", App = "Notes" }]);
        string text = File.ReadAllText(HabitsFile);
        foreach (string word in new[] { "Slack", "example", "private", "Notes", "open_app" }) Assert.That(text, Does.Not.Contain(word).IgnoreCase);
        if (!OperatingSystem.IsWindows()) Assert.That(File.GetUnixFileMode(HabitsFile), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
        _habits.Clear();
        Assert.That(File.Exists(HabitsFile), Is.False);
        var off = new SkillHabits(HabitsFile, () => false);
        for (int i = 0; i < 4; i++) Assert.That(off.Note(Morning), Is.False);
        Assert.That(File.Exists(HabitsFile), Is.False);
    }

    // ---------------- the question ----------------

    private (SkillAssistant Assistant, SkillStore Store, Func<bool, string?> DoIt) Desk()
    {
        var store = new SkillStore(Path.Combine(_folder.FullName, "skills.json"));
        var recorder = new SkillRecorder(static () => true);
        var assistant = new SkillAssistant(store, recorder) { Habits = _habits };
        return (assistant, store, canAsk =>
        {
            recorder.Begin("get my morning ready");
            foreach (var step in Morning) recorder.Record(step);
            recorder.Finish(completed: true);
            return assistant.Suggestion(canAsk);
        });
    }

    [Test]
    public async Task BensonAsksOnceAndTheNextWordsAreTheName()
    {
        var (assistant, store, doIt) = Desk();
        Assert.That(doIt(true), Is.Null);
        Assert.That(doIt(true), Is.Null);
        Assert.That(doIt(false), Is.Null, "something else is being said");
        Assert.That(assistant.IsWaitingForName, Is.False);
        Assert.That(doIt(true), Does.Contain("skill?"));
        Assert.That(assistant.IsWaitingForName, Is.True);
        Assert.That(await assistant.HandleAsync("yes please", static _ => Task.FromResult("")), Is.EqualTo("What should I call it?"));
        Assert.That(await assistant.HandleAsync("call it morning setup", static _ => Task.FromResult("")), Does.Contain("Saved"));
        Assert.That(store.All(), Has.Count.EqualTo(1));
        Assert.That(doIt(true), Is.Null);
    }

    [Test]
    public async Task NoIsNo()
    {
        var (assistant, store, doIt) = Desk();
        int asked = 0;
        for (int i = 0; i < 6; i++)
        {
            if (doIt(true) is null) continue;
            asked++;
            Assert.That(await assistant.HandleAsync("no thanks", static _ => Task.FromResult("")), Is.EqualTo("OK, not saved."));
            Assert.That(assistant.IsWaitingForName, Is.False);
        }
        Assert.That(asked, Is.EqualTo(1));
        Assert.That(store.All(), Is.Empty);
    }
}
