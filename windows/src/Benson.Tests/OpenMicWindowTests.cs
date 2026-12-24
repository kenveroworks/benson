using System.Diagnostics;
using System.Reflection;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>How long Benson keeps listening after it was last used, and what counts as use.</summary>
[TestFixture]
public sealed class OpenMicWindowTests
{
    private const double About = 0.02;
    private const double Said = 0.97;
    private const string Finished = """{"say":"The budget file is open now, as you asked.","actions":[],"done":true,"need_screenshot":false,"escalate_deep":false}""";
    private const string NotForMe = """{"ignore":true,"say":"","actions":[],"done":true,"need_screenshot":false,"escalate_deep":false}""";

    // ---------------- the rules ----------------

    [Test]
    public void ItEndsAfterTheChosenTimeWithoutUse()
    {
        foreach (int minutes in OpenMicWindow.Choices)
        {
            var window = new OpenMicWindow(1_000);
            window.Used(1_000);
            Assert.That(window.EndingAt(1_000 + minutes * 60 - 1, minutes), Is.Null);
            Assert.That(window.EndingAt(1_000 + minutes * 60, minutes), Is.EqualTo(OpenMicWindow.Ending.Silence));
        }
    }

    [Test]
    public void EveryUseStartsTheTimeAgain()
    {
        var window = new OpenMicWindow(0);
        for (double now = 0; now <= 3_600; now += 290)
        {
            Assert.That(window.EndingAt(now, 5), Is.Null);
            window.Used(now);
        }
    }

    [Test]
    public void TalkWithSomeoneElseDoesNotKeepItOn()
    {
        var window = new OpenMicWindow(0);
        window.Used(0);
        window.HeardSideTalk();
        window.HeardSideTalk();
        Assert.That(window.EndingAt(299, 5), Is.Null);
        Assert.That(window.EndingAt(300, 5), Is.EqualTo(OpenMicWindow.Ending.Silence));
    }

    [Test]
    public void AConversationEndsItSoonerButNeverInTheFirstMinute()
    {
        var window = new OpenMicWindow(0);
        window.Used(0);
        for (int i = 0; i < 20; i++) window.HeardSideTalk();
        Assert.That(window.EndingAt(59, 60), Is.Null);
        Assert.That(window.EndingAt(60, 60), Is.EqualTo(OpenMicWindow.Ending.Conversation));
        window.Used(100);
        window.HeardSideTalk();
        window.HeardSideTalk();
        Assert.That(window.EndingAt(399, 5), Is.Null, "one thing said to Benson and it is no longer a conversation");
    }

    [Test]
    public void WordsThatWereForSomeoneElseAfterAllAreNoUse()
    {
        var window = new OpenMicWindow(0);
        window.Used(0);
        window.Used(200);
        window.StillInUse(204);
        window.TakeBackUse();
        Assert.That(window.EndingAt(300, 5), Is.EqualTo(OpenMicWindow.Ending.Silence));

        window = new OpenMicWindow(0);
        window.Used(100);
        for (double now = 110; now <= 130; now += 10)
        {
            window.Used(now);
            window.TakeBackUse();
        }
        Assert.That(window.EndingAt(159, 5), Is.Null);
        Assert.That(window.EndingAt(160, 5), Is.EqualTo(OpenMicWindow.Ending.Conversation));
    }

    [TestCase(-3, 1)]
    [TestCase(0, 1)]
    [TestCase(3, 2)]
    [TestCase(5, 5)]
    [TestCase(7, 5)]
    [TestCase(9, 10)]
    [TestCase(9_999, 60)]
    [TestCase(int.MinValue, 1)]
    public void ASavedNumberBecomesTheClosestChoice(int saved, int choice) =>
        Assert.That(OpenMicWindow.ChoiceClosestTo(saved), Is.EqualTo(choice));

    [Test]
    public void FiveMinutesIsNormalAndAnHourIsTheMost()
    {
        Assert.That(new AppSettings().OpenMicMinutes, Is.EqualTo(OpenMicWindow.DefaultMinutes).And.EqualTo(5));
        Assert.That(OpenMicWindow.Choices.Max(), Is.EqualTo(60));
        Assert.That(new[] { 1, 5, 60 }.Select(OpenMicWindow.Label), Is.EqualTo(new[] { "1 minute", "5 minutes", "1 hour" }));
    }

    // ---------------- in the app ----------------

    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>As if Benson had last been used this many seconds ago.</summary>
    private static void LastUsed(WakeAndSttController voice, double secondsAgo) =>
        typeof(WakeAndSttController).GetField("_openMic", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(voice, new OpenMicWindow(Now - secondsAgo));

    private static NameCheckTests.Rig Awake(NameCheckTests.Rig rig, double lastUsed)
    {
        rig.State.IsSessionAwake = true;
        rig.Voice.OpenMicStillInUse();
        LastUsed(rig.Voice, lastUsed);
        return rig;
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ACommandKeepsItListeningForAnotherFiveMinutes()
    {
        using var rig = Awake(new NameCheckTests.Rig(_ => Finished, judge: null), lastUsed: 290);
        rig.Say("open the budget file");
        await NameCheckTests.Until(() => rig.Tasks.Count == 1, "the command is done");
        await rig.Resting();
        rig.State.HideReply();
        Assert.That(rig.Voice.CloseOpenMicIfUnused(Now + 280), Is.False);
        Assert.That(rig.State.IsSessionAwake, Is.True);
        Assert.That(rig.Voice.CloseOpenMicIfUnused(Now + 301), Is.True);
        Assert.That(rig.State.IsSessionAwake, Is.False);
        Assert.That(rig.Sounds.Played.Last(), Is.EqualTo(SoundCue.SessionClosed));
    }

    /// <summary>Dropped by the word rules, by the helper, by the model and by the name check: none of it is use.</summary>
    [TestCase("words")]
    [TestCase("helper")]
    [TestCase("model")]
    [TestCase("name")]
    [CancelAfter(60_000)]
    public async Task WordsForSomeoneElseDoNotKeepItListening(string droppedBy)
    {
        using var rig = Awake(new NameCheckTests.Rig(
            _ => droppedBy == "model" ? NotForMe : Finished,
            droppedBy is "helper" or "name" ? _ => Task.FromResult(About) : null), lastUsed: 290);
        rig.Say(droppedBy switch
        {
            "words" => "she said the meeting moved to Friday",
            "name" => "Benson basically clicks things for you",
            _ => "the blue one for the kitchen probably"
        });
        if (droppedBy != "words") await NameCheckTests.Until(() => rig.Tasks.Count == 1, "it was looked at");
        await rig.Resting();
        Assert.That(rig.Replies, Is.Empty);
        Assert.That(rig.State.IsSessionAwake, Is.True, "not in the middle of the five minutes");
        Assert.That(rig.Voice.CloseOpenMicIfUnused(Now + 12), Is.True);
        Assert.That(rig.State.IsSessionAwake, Is.False);
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ThreeSentencesInARowForSomeoneElseAreAConversation()
    {
        using var rig = Awake(new NameCheckTests.Rig(_ => Finished, judge: null), lastUsed: 70);
        rig.State.OpenMicMinutes = 60;
        rig.Say("she said the meeting moved to Friday");
        rig.Say("he was really annoyed about it");
        await Task.Delay(800);
        Assert.That(rig.State.IsSessionAwake, Is.True);
        rig.Say("we're going to be late again");
        await NameCheckTests.Until(() => !rig.State.IsSessionAwake, "Benson is on standby");
        Assert.That(File.ReadAllText(rig.LogPath()), Does.Contain("Standby: the talk is with someone else"));
        Assert.That(rig.Model.Bodies, Is.Empty);

        // Its name wakes it again.
        rig.Say("Benson, open the budget file");
        await NameCheckTests.Until(() => rig.Tasks.Count == 1, "the command is done");
        Assert.That(rig.State.IsSessionAwake, Is.True);
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ItWaitsForAWorkingBensonAndThenCountsFromTheEnd()
    {
        using var gate = new ManualResetEventSlim();
        using var rig = Awake(new NameCheckTests.Rig(_ => { gate.Wait(20_000); return Finished; }, judge: null), lastUsed: 0);
        rig.Say("open the budget file");
        await NameCheckTests.Until(() => rig.Model.Bodies.Count == 1, "the model is asked");
        Assert.That(rig.Voice.CloseOpenMicIfUnused(Now + 10_000), Is.False);
        gate.Set();
        await rig.Resting();
        rig.State.HideReply();
        Assert.That(rig.Voice.CloseOpenMicIfUnused(Now + 10_299), Is.False);
        Assert.That(rig.Voice.CloseOpenMicIfUnused(Now + 10_302), Is.True);
    }

    [Test]
    [CancelAfter(60_000)]
    public void TheTimeInSettingsCountsAtOnce()
    {
        using var rig = Awake(new NameCheckTests.Rig(_ => Finished, judge: null), lastUsed: 130);
        Assert.That(rig.Voice.CloseOpenMicIfUnused(Now), Is.False);
        rig.State.OpenMicMinutes = 2;
        Assert.That(rig.Voice.CloseOpenMicIfUnused(Now), Is.True);
    }

    // ---------------- the screen, while Benson is on ----------------

    [Test]
    [CancelAfter(60_000)]
    public async Task TheScreenIsOnlyKeptWhileBensonHasSomethingToDo()
    {
        int starts = 0, stops = 0;
        using var screen = new LiveScreenBuffer(() => starts++, () => stops++, _ => { }, warmTime: TimeSpan.FromMilliseconds(300));
        screen.Sync(isAwake: true, JarvisPhase.Sleeping, "a");
        Assert.That((starts, stops), Is.EqualTo((0, 0)), "on, with nothing to do");
        screen.Sync(isAwake: true, JarvisPhase.Listening, "a");
        screen.Sync(isAwake: true, JarvisPhase.Acting, "a");
        Assert.That((starts, stops), Is.EqualTo((1, 0)));
        screen.Sync(isAwake: true, JarvisPhase.Sleeping, "a");
        await Task.Delay(100);
        screen.Sync(isAwake: true, JarvisPhase.Thinking, "a");
        await Task.Delay(500);
        Assert.That((starts, stops), Is.EqualTo((1, 0)), "needed again in time");
        screen.Sync(isAwake: true, JarvisPhase.Thinking, "b");
        Assert.That((starts, stops), Is.EqualTo((2, 0)), "another list of hidden apps");
        screen.Sync(isAwake: true, JarvisPhase.Sleeping, "b");
        await NameCheckTests.Until(() => stops == 1, "stopped by itself");
        screen.Sync(isAwake: true, JarvisPhase.Acting, "b");
        screen.Sync(isAwake: false, JarvisPhase.Sleeping, "b");
        Assert.That((starts, stops), Is.EqualTo((3, 2)), "standby stops it at once");
        screen.Sync(isAwake: true, JarvisPhase.Sleeping, "b", staysOn: true);
        await Task.Delay(500);
        Assert.That((starts, stops), Is.EqualTo((4, 2)), "recent computer audio needs it");
    }
}
