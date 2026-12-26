using Benson.Core.Abstractions;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class PressCheckTests
{
    private static Dictionary<string, string> Facts(string name, string value) => new() { ["windows"] = "3", [name] = value };

    [TestCase("windows", "3", "3,4", 0, TestName = "a dialog opened")]
    [TestCase("toggle", "Off", "On", 0, TestName = "a switch turned")]
    [TestCase("control", "Pause|True", "Play|True", 0, TestName = "a button renamed itself")]
    [TestCase("control", "Close|True", "gone", 600, TestName = "the control went away a little later")]
    public void AnUnconfirmedPress_WithASignThatItWorked_CountsAsPressed(string fact, string before, string after, int afterMs)
    {
        int presses = 0, waited = 0;
        var outcome = PressCheck.Attempt(
            () => { presses++; return PressOutcome.Uncertain; },
            () => Facts(fact, presses > 0 && waited >= afterMs ? after : before),
            ms => waited += ms);
        Assert.That(outcome, Is.EqualTo(PressOutcome.Pressed));
        Assert.That(presses, Is.EqualTo(1));
    }

    [Test]
    public void ADialogThatKeepsTheAppFromAnswering_IsAnswerEnough()
    {
        // The app answers only when its dialog is closed.
        using var closed = new ManualResetEventSlim();
        int presses = 0;
        bool open = false;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var outcome = PressCheck.Attempt(() => { presses++; open = true; closed.Wait(3000); return PressOutcome.Pressed; }, () => Facts("windows", open ? "2" : "1"));
        closed.Set();
        Assert.That(outcome, Is.EqualTo(PressOutcome.Pressed));
        Assert.That(presses, Is.EqualTo(1));
        Assert.That(watch.ElapsedMilliseconds, Is.LessThan(1500));
    }

    [Test]
    public void ALateAnswerCounts_WhenNothingElseShowsThePress()
    {
        var outcome = PressCheck.Attempt(() => { Thread.Sleep(400); return PressOutcome.NotPressed; }, () => Facts("windows", "1"));
        Assert.That(outcome, Is.EqualTo(PressOutcome.NotPressed));
        // Facts that never come do not hold up the answer.
        int asked = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        outcome = PressCheck.Attempt(() => { Thread.Sleep(300); return PressOutcome.Pressed; }, () => { if (asked++ > 0) Thread.Sleep(2500); return Facts("windows", "1"); });
        Assert.That(outcome, Is.EqualTo(PressOutcome.Pressed));
        Assert.That(watch.ElapsedMilliseconds, Is.LessThan(1500));
    }

    [Test]
    public void AnUnconfirmedPress_WithoutAnySign_StaysUncertain_AndIsNotRepeated()
    {
        int presses = 0, waited = 0;
        var outcome = PressCheck.Attempt(() => { presses++; return PressOutcome.Uncertain; }, () => Facts("toggle", "Off"), ms => waited += ms);
        Assert.That(outcome, Is.EqualTo(PressOutcome.Uncertain));
        Assert.That(presses, Is.EqualTo(1));
        Assert.That(waited, Is.EqualTo(PressCheck.EvidenceWaitMs));
    }

    [Test]
    public void AClearAnswer_IsTakenAtOnce()
    {
        foreach (var answer in new[] { PressOutcome.Pressed, PressOutcome.NotPressed })
            Assert.That(PressCheck.Attempt(() => answer, () => Facts("toggle", "Off"), _ => Assert.Fail("no wait")), Is.EqualTo(answer));
    }

    [Test]
    public void AnAppTooBusyToBeRead_HasNotChanged()
    {
        Assert.That(PressCheck.Change(Facts("toggle", "Off"), new Dictionary<string, string>()), Is.Null);
        Assert.That(PressCheck.Change(new Dictionary<string, string>(), Facts("toggle", "Off")), Is.Null);
        Assert.That(PressCheck.Change(Facts("toggle", "Off"), Facts("toggle", "On")), Is.EqualTo("toggle"));
    }
}
