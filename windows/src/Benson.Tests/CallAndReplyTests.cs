using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>In a call only the name counts, and a reply leaves unless somebody reads it or it waits for an answer.</summary>
[TestFixture]
public sealed class CallAndReplyTests
{
    [Test]
    public async Task ACallIsNoticedWithoutWaitingForIt()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        bool inCall = true;
        int looks = 0;
        // Looking takes until the answer is there, however quick the computer is.
        using var answered = new ManualResetEventSlim();
        var watch = new CallWatch(() => { answered.Wait(TimeSpan.FromSeconds(10)); looks++; return inCall; }, TimeSpan.FromSeconds(1), () => now);
        Assert.That(watch.IsInCall(), Is.False, "it tells what it knows and looks meanwhile");
        answered.Set();
        await watch.LastLook;
        Assert.That(watch.IsInCall(), Is.True);
        Assert.That(looks, Is.EqualTo(1), "not again within the second");

        inCall = false;
        now = now.AddSeconds(2);
        answered.Reset();
        Assert.That(watch.IsInCall(), Is.True);
        answered.Set();
        await watch.LastLook;
        Assert.That(watch.IsInCall(), Is.False);
    }

    [Test]
    public async Task NoAnswerIsNoCall()
    {
        var watch = new CallWatch(() => throw new InvalidOperationException("no sound server"));
        watch.IsInCall();
        await watch.LastLook;
        Assert.That(watch.IsInCall(), Is.False);
    }

    [Test]
    public void OnlyAMouseThatWasMovedOntoAReplyHoldsIt()
    {
        var hold = new ReplyHold();
        hold.Entered(700, 90);
        Assert.That(hold.Moved(700, 90), Is.False, "the reply came up under it");
        Assert.That(hold.Moved(702, 91), Is.False, "a bumped desk");
        Assert.That(hold.Moved(720, 95), Is.True);
        Assert.That(hold.Moved(701, 90), Is.True, "it stays held until the mouse leaves");
        hold.Left();
        Assert.That(hold.IsHolding, Is.False);
    }

    [TestCase("Which of the two files do you mean?", 20)]
    [TestCase("There are two. **Which one do you mean?**", 20)]
    [TestCase("Let me know which option to open.", 20)]
    [TestCase("Is it safe? Yes, it only reads the page.", 10)]
    public void AQuestionAtTheEndWaitsForItsAnswer(string say, double seconds) =>
        Assert.That(OrchestratorHelpers.SecondsForAnAnswer(say), Is.EqualTo(seconds));

    [Test]
    public void AnythingElseLeavesOnceItIsRead() =>
        Assert.That(OrchestratorHelpers.SecondsForAnAnswer("It is ten past nine."), Is.EqualTo(ReadingTime.Shortest));
}
