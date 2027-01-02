using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>When a hint is shown, where it stands and how it goes away. The Mac has the same tests.</summary>
[TestFixture]
public sealed class TipsTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private Dictionary<string, TipMemory>? _memory;

    [SetUp]
    public void Forget() => _memory = null;

    private Tips NewTips() => new(() => _memory, kept => _memory = kept);
    private static DateTimeOffset Later(double days = 0, double minutes = 0) => Start.AddDays(days).AddMinutes(minutes);
    private static TaskEnd Trouble(HowTaskEnded how = HowTaskEnded.Stopped, bool onFast = true) => new(how, onFast);

    private static readonly TaskEnd LookedUp = new(HowTaskEnded.Done, Seconds: 34, WasOnTheWeb: true);

    // ---------------- when ----------------

    [Test]
    public void TheCornerIsNamedOnceTheScreenWasTakenForLong()
    {
        var tips = NewTips();
        Assert.That(tips.After(new(HowTaskEnded.Done, Seconds: 9, WasOnTheWeb: true), Start), Is.Null, "it was quick");
        Assert.That(tips.After(new(HowTaskEnded.Done, Seconds: 60), Start), Is.Null, "not on the web");
        Assert.That(tips.After(new(HowTaskEnded.Stopped, Seconds: 60, WasOnTheWeb: true), Start), Is.Null, "it did not work out");
        Assert.That(tips.After(LookedUp, Start), Is.EqualTo(Tip.Background));
    }

    [Test]
    public void ThereIsNoMoreThanOneADay()
    {
        var tips = NewTips();
        tips.WasShown(Tip.Background, Start);
        Assert.That(AfterTwo(tips, Later(minutes: 60)), Is.Null);
        tips.After(new(HowTaskEnded.Done), Later(days: 1));
        Assert.That(AfterTwo(tips, Later(days: 1.1)), Is.EqualTo(Tip.Balanced));
        Assert.That(tips.After(LookedUp, Later(days: 6.9)), Is.Null, "each of them is a week apart");
        Assert.That(tips.After(LookedUp, Later(days: 7)), Is.EqualTo(Tip.Background));
        tips.WasUsed(Tip.Background);
        Assert.That(tips.After(LookedUp, Later(days: 7)), Is.Null, "nobody is told what they know");
        Assert.That(tips.MayShow(Tip.Balanced, Later(days: 7)), Is.True, "that one is about something else");
    }

    // ---------------- what the task was ----------------

    [Test]
    public void LookingSomethingUpGoesFromASearchToOtherSites()
    {
        var trail = new WebTrail();
        trail.SawAnApp();
        trail.Saw("https://www.example.org/search?q=pancakes");
        trail.Saw("https://recipes.example.com/pancakes");
        Assert.That(trail.IsAllThereWas, Is.False, "two pages are no trouble to anybody");
        trail.Saw("https://recipes.example.com/pancakes#comments");
        trail.Saw("recipes.example.com/pancakes");
        Assert.That(trail.Pages, Is.EqualTo(2), "a place on the same page, and the same as the address bar shows it");
        trail.Saw("https://recipes.example.com/pancakes/fluffy");
        Assert.That(trail.IsAllThereWas, Is.True, "what was in front before it went to the web does not count");
        trail.SawAnApp();
        Assert.That(trail.IsAllThereWas, Is.False, "it had something to do in an app as well");
    }

    [Test]
    public void ATaskOnOneSiteIsNot()
    {
        var trail = new WebTrail();
        for (int page = 1; page <= 6; page++) trail.Saw($"https://mail.example.com/inbox/{page}");
        trail.Saw("chrome://settings");
        trail.Saw("");
        trail.Saw(null);
        Assert.That((trail.Pages, trail.Sites), Is.EqualTo((6, 1)));
        Assert.That(trail.IsAllThereWas, Is.False, "that is mostly where the user is signed in");
    }

    [Test]
    public void BalancedIsNamedWhenFastGoesWrongTwice()
    {
        var tips = NewTips();
        Assert.That(tips.After(Trouble(), Start), Is.Null, "once is no sign of anything");
        Assert.That(tips.After(new(HowTaskEnded.Done, WasOnFast: true), Later(minutes: 1)), Is.Null);
        Assert.That(tips.After(Trouble(HowTaskEnded.Stuck), Later(minutes: 5)), Is.EqualTo(Tip.Balanced));

        var slow = NewTips();
        Assert.That(slow.After(Trouble(), Start), Is.Null);
        Assert.That(slow.After(Trouble(), Later(minutes: 11)), Is.Null, "too long ago to belong together");
        Assert.That(slow.After(Trouble(), Later(minutes: 12)), Is.EqualTo(Tip.Balanced));
    }

    private static Tip? AfterTwo(Tips tips, DateTimeOffset at)
    {
        tips.After(Trouble(), at);
        return tips.After(Trouble(), at.AddMinutes(1));
    }

    [Test]
    public void ATipComesTwiceAtMostAndAWeekApart()
    {
        var tips = NewTips();
        tips.WasShown(Tip.Balanced, Start);
        Assert.That(AfterTwo(tips, Later(days: 6.9)), Is.Null);
        // Benson has been started again in between.
        var again = NewTips();
        Assert.That(AfterTwo(again, Later(days: 7)), Is.EqualTo(Tip.Balanced));
        again.WasShown(Tip.Balanced, Later(days: 7));
        Assert.That(AfterTwo(again, Later(days: 400)), Is.Null, "whoever has read it twice does not want it");
    }

    [Test]
    public void WhoeverGetsNowhereIsToldSoonerAgain()
    {
        var tips = NewTips();
        // What comes after each of five tasks that go wrong.
        Tip?[] Five(double day, double apart = 12) => [.. Enumerable.Range(0, 5).Select(i => tips.After(Trouble(), Later(days: day, minutes: i * apart)))];
        tips.WasShown(Tip.Balanced, Start);
        Assert.That(Five(1.5), Is.All.Null, "two days apart even then");
        Assert.That(Five(3), Is.EqualTo(new Tip?[] { null, null, null, null, Tip.Balanced }));
        tips.WasShown(Tip.Balanced, Later(days: 3));
        Assert.That(Five(6, apart: 20), Is.All.Null, "not that many within an hour");
        foreach (double day in new double[] { 7, 10 })
        {
            Assert.That(Five(day)[4], Is.EqualTo(Tip.Balanced));
            tips.WasShown(Tip.Balanced, Later(days: day));
        }
        Assert.That(Five(20), Is.All.Null, "four times is enough for anybody");
    }

    [Test]
    public void NobodyIsToldWhatTheyKnow()
    {
        var tips = NewTips();
        tips.WasUsed(Tip.Balanced);
        Assert.That(AfterTwo(tips, Start), Is.Null);
        Assert.That(NewTips().MayShow(Tip.Balanced, Later(days: 30)), Is.False);
    }

    [Test]
    public void ItSaysNothingToThoseWhoAreNotOnFast()
    {
        var tips = NewTips();
        for (int minute = 0; minute < 4; minute++) Assert.That(tips.After(Trouble(onFast: false), Later(minutes: minute)), Is.Null);
        Assert.That(tips.After(Trouble(), Later(minutes: 5)), Is.Null);
        Assert.That(tips.After(Trouble(onFast: false), Later(minutes: 6)), Is.Null);
        Assert.That(tips.After(Trouble(), Later(minutes: 7)), Is.Null, "what went wrong before has nothing to do with Fast");
    }

    [Test]
    public void TheyAreSaidInTheMacsWords()
    {
        foreach (var tip in Enum.GetValues<Tip>()) MacSource.SaysToo("App/Tips.swift", tip.Text().Replace("\u201C", "\\u{201C}").Replace("\u201D", "\\u{201D}").Replace("\u2019", "\\u{2019}"));
    }

    // ---------------- where it stands ----------------

    [Test]
    public void ItHangsOnTheReplyAndGoesWithIt()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        state.ShowReply("I stopped halfway.", 6, speak: false);
        Assert.That(state.Show(Tip.Balanced), Is.True);
        Assert.That((state.ReplyText, state.ReplyTip, state.ReplyActionLabel), Is.EqualTo(("I stopped halfway.", Tip.Balanced.Text(), "Switch to Balanced")));
        Assert.That(state.IsReplyButtonATips, Is.True);
        state.ShowReply("Something else.", 6, speak: false);
        Assert.That((state.ReplyTip, state.ReplyActionLabel), Is.EqualTo(((string?)null, (string?)null)), "the next reply has nothing to do with it");
        Assert.That(state.Show(Tip.Balanced), Is.True);
        state.DismissReply();
        Assert.That(state.ReplyTip, Is.Null);
        state.ShowReply("The next launch is on Tuesday at 21:40.", 6, speak: false);
        Assert.That(state.Show(Tip.Background), Is.True);
        Assert.That((state.ReplyText, state.ReplyTip, state.ReplyActionLabel), Is.EqualTo(("The next launch is on Tuesday at 21:40.", Tip.Background.Text(), (string?)null)));
    }

    [Test]
    public void AReplyWithAButtonOfItsOwnIsLeftAlone()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        state.ShowReply("The key was refused.", 6, speak: false, actionLabel: "Open Settings", action: static () => { });
        Assert.That(state.Show(Tip.Balanced), Is.False);
        Assert.That((state.ReplyActionLabel, state.ReplyTip), Is.EqualTo(("Open Settings", (string?)null)));
        Assert.That(state.IsReplyButtonATips, Is.False, "that one stays while the next command runs");
        state.HideReply();
        state.PendingConfirmation = new PendingConfirmation("Delete a file", "", "notes.txt");
        Assert.That(state.Show(Tip.Balanced), Is.False, "a question comes first");
    }

    [Test]
    public void AfterAStopItComesUpByItselfAndItsButtonSwitches()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        state.ReasoningEffort = SimpleEffortLevel.Fast.ToReasoningEffort();
        state.ShowReply("Done, both are closed.", speak: false);
        state.DismissReply();
        Assert.That(state.Show(Tip.Balanced), Is.True);
        Assert.That((state.ReplyText, state.ReplyActionLabel), Is.EqualTo((Tip.Balanced.Text(), "Switch to Balanced")));
        Assert.That(state.IsReplyButtonATips, Is.True, "it goes when the next command comes");
        Assert.That(state.LastReplyText, Is.EqualTo("Done, both are closed."), "\u201Csay that again\u201D means the answer");
        Assert.That(state.Tips.MayShow(Tip.Balanced, DateTimeOffset.UtcNow), Is.True);
        state.InvokeReplyAction();
        Assert.That(state.ReasoningEffort.ToSimpleEffort(), Is.EqualTo(SimpleEffortLevel.Balanced));
        Assert.That(state.Tips.MayShow(Tip.Balanced, DateTimeOffset.UtcNow), Is.False, "whoever has switched knows how");
        Assert.That(folder.NewState(new InMemorySecretStore()).Tips.MayShow(Tip.Balanced, DateTimeOffset.UtcNow), Is.False, "also after a restart");
    }

    [Test]
    public void TheTipsAreShortAndCallNothingByItsInnerName()
    {
        foreach (var tip in Enum.GetValues<Tip>())
        {
            Assert.That(tip.Text(), Has.Length.LessThanOrEqualTo(120));
            if (!tip.IsIdea()) Assert.That(tip.Text(), Does.StartWith("Tip: "), "so nobody takes it for a part of the answer");
            else Assert.That(tip.Text(), Has.Length.LessThanOrEqualTo(62), "two lines under the bar");
            Assert.That(tip.Text(), Does.Not.Contain("\u2014"));
        }
    }

    // ---------------- while the user waits ----------------

    private static readonly HashSet<Tip> All = [.. Enum.GetValues<Tip>()];

    [Test]
    public void OneThingADayThatTheUserDoesNotKnowYet()
    {
        var tips = NewTips();
        tips.WasUsed(Tip.Ramble);
        var seen = new List<Tip>();
        for (int day = 0; day < 40; day++)
        {
            if (tips.Idea(All, Later(day)) is not { } idea) continue;
            tips.WasShown(idea, Later(day));
            seen.Add(idea);
            Assert.That(tips.Idea(All, Later(day, minutes: 600)), Is.Null, "one a day");
        }
        Assert.That(seen, Does.Not.Contain(Tip.Ramble).And.Not.Contain(Tip.Balanced).And.Not.Contain(Tip.Background));
        Assert.That(seen.Take(9).Distinct().Count(), Is.EqualTo(9), "each of them once before one comes again");
        Assert.That(seen, Has.Count.EqualTo(18), "and each twice at most");
        Assert.That(NewTips().Idea(new HashSet<Tip> { Tip.Ramble }, Later(60)), Is.Null);
    }

    [Test]
    public void AnotherSuggestionCountsAndNoMoreMeansNone()
    {
        bool isOn = true;
        DateTimeOffset? offered = Start;
        var tips = new Tips(() => _memory, kept => _memory = kept, () => isOn, () => offered);
        Assert.That(tips.Idea(All, Later(minutes: 600)), Is.Null, "notes were offered in a call today");
        Assert.That(tips.MayShow(Tip.Background, Later(minutes: 600)), Is.False);
        Assert.That(tips.Idea(All, Later(1)), Is.EqualTo(Tip.Ramble));
        isOn = false;
        Assert.That(tips.Idea(All, Later(1)), Is.Null);
        Assert.That(tips.MayShow(Tip.Balanced, Later(1)), Is.False, "those under a reply as well");
    }

    /// <param name="muted">In a call that somebody muted Benson for.</param>
    [TestCase(false, false, false, true)]
    [TestCase(true, false, false, false)]
    [TestCase(false, true, false, false)]
    [TestCase(false, false, true, false)]
    [CancelAfter(60_000)]
    public async Task ALineShowsWhileATaskGoesOnAndGoesWithIt(bool muted, bool byItself, bool off, bool shows)
    {
        using var go = new SemaphoreSlim(0);
        using var desk = new LoopTests.Desk(n =>
        {
            if (n == 1) go.Wait(TimeSpan.FromSeconds(20));
            return [new(0, """{"say":"Done.","actions":[]}""")];
        });
        desk.State.HasCompletedOnboarding = true;
        desk.State.ShowsTips = !off;
        desk.State.IsMuted = muted;
        desk.Brain.TimeForAnIdea = TimeSpan.FromMilliseconds(30);
        var seen = new List<Tip?>();
        desk.State.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppState.Idea)) lock (seen) seen.Add(desk.State.Idea); };
        var task = desk.Do("tidy up my invoices", afterReadingTheWeb: byItself);
        // A busy machine may need longer to show it. That nothing shows is only looked at for a moment.
        for (int i = 0; i < (shows ? 800 : 40) && desk.State.Idea is null; i++) await Task.Delay(10);
        var shown = desk.State.Idea;
        go.Release();
        await task;
        Assert.That(shown is not null, Is.EqualTo(shows));
        for (int i = 0; i < 100 && desk.State.Idea is not null; i++) await Task.Delay(10);
        Assert.That(desk.State.Idea, Is.Null, "it goes with the task");
        lock (seen) Assert.That(seen, Is.EqualTo(shows ? new List<Tip?> { shown, null } : []));
    }

    [Test]
    public void TheButtonOpensThePlaceAndThenItIsKnown()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        int opened = 0;
        state.PhoneSetting = (() => false, () => opened++);
        state.Idea = Tip.Wait;
        state.FollowIdea();
        Assert.That((opened, state.Idea), Is.EqualTo((0, (Tip?)Tip.Wait)), "this one has no button");
        state.Idea = Tip.Phone;
        state.FollowIdea();
        Assert.That((opened, state.Idea), Is.EqualTo((1, (Tip?)null)));
        Assert.That(state.Tips.MayShow(Tip.Phone, DateTimeOffset.UtcNow), Is.False);
    }

    // ---------------- after a task ----------------

    private static LoopTests.Desk Stuck()
    {
        var desk = new LoopTests.Desk(n => [new(0, $$"""{"say":"","actions":[{"op":"open_url","url":"ftp://files{{n}}.example/"}],"more_steps":true}""")]);
        desk.State.ReasoningEffort = SimpleEffortLevel.Fast.ToReasoningEffort();
        // The task before this one went wrong as well.
        desk.State.Tips.After(new(HowTaskEnded.Stuck, WasOnFast: true), DateTimeOffset.UtcNow);
        return desk;
    }

    [Test, CancelAfter(60_000)]
    public async Task ATaskOnFastThatGetsStuckAgainNamesIt()
    {
        using var desk = Stuck();
        await desk.Do("export this for me");
        Assert.That(desk.State.ReplyTip, Is.EqualTo(Tip.Balanced.Text()));
        Assert.That(desk.State.ReplyText, Does.StartWith("I stopped"));
        Assert.That(desk.State.Tips.MayShow(Tip.Balanced, DateTimeOffset.UtcNow), Is.False, "no more than one a day");
    }

    /// <summary>What a schedule or a page started may run with nobody there.</summary>
    [Test, CancelAfter(60_000)]
    public async Task NobodyIsToldAfterWhatStartedByItself()
    {
        using var desk = Stuck();
        await desk.Do("export this for me", afterReadingTheWeb: true);
        Assert.That(desk.State.ReplyTip, Is.Null);
        Assert.That(desk.State.Tips.MayShow(Tip.Balanced, DateTimeOffset.UtcNow), Is.True);
    }
}
