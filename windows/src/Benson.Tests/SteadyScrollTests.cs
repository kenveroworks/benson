using System.Text.Json;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

/// <summary>"Keep scrolling" goes on until something ends it.</summary>
[TestFixture]
public sealed class SteadyScrollTests
{
    [TestCase("Keep scrolling.", null, ScrollDirection.Down)]
    [TestCase("Okay, just keep on scrolling please", null, ScrollDirection.Down)]
    [TestCase("keep scrolling", ScrollDirection.Up, ScrollDirection.Up)]
    [TestCase("Keep scrolling down", ScrollDirection.Up, ScrollDirection.Down)]
    [TestCase("keep scrolling back up for me", ScrollDirection.Down, ScrollDirection.Up)]
    public void KeepScrollingIsACommandOfItsOwn(string command, ScrollDirection? last, ScrollDirection way) =>
        Assert.That(SteadyScroll.Asked(command, last), Is.EqualTo(way));

    /// <summary>With more in it, the model decides.</summary>
    [TestCase("Keep scrolling until you find the price")]
    [TestCase("Scroll down")]
    [TestCase("Why did you keep scrolling?")]
    [TestCase("keep going")]
    [TestCase("keep scrolling while I read, slowly")]
    [TestCase("Don't keep scrolling")]
    [TestCase("")]
    public void WithMoreInItTheModelDecides(string command) =>
        Assert.That(SteadyScroll.Asked(command, ScrollDirection.Down), Is.Null);

    /// <summary>One scroll and a stop is not what was asked for.</summary>
    [Test]
    public void TheLiveWordsLeaveItAlone()
    {
        foreach (bool flow in new[] { false, true })
        {
            Assert.That(VoiceCommandParsers.ParseLiveScrollSteps("Keep scrolling", ScrollDirection.Down, flow), Is.Null);
            Assert.That(VoiceCommandParsers.ParseLiveScrollSteps("Keep scrolling for me while I just watch", ScrollDirection.Down, flow), Is.Null);
        }
        var both = VoiceCommandParsers.ParseLiveScrollSteps("Scroll down, keep scrolling");
        Assert.That(both!.Steps, Has.Count.EqualTo(1));
        Assert.That(both.IsPureScroll, Is.False);
    }

    [Test]
    public void ThePaceIsEvenAndNothingIsLost()
    {
        var scroll = new SteadyScroll(-4);
        double rest = 0;
        int total = 0;
        var steps = new HashSet<int>();
        for (int i = 0; i < 600; i++)
        {
            int pixels = scroll.Pixels(1.0 / 60, ref rest);
            total += pixels;
            steps.Add(pixels);
        }
        Assert.That(total, Is.EqualTo(-4 * 28 * 10).Within(1), "ten seconds at four lines a second");
        Assert.That(steps, Is.SubsetOf(new[] { -1, -2 }));
        Assert.That(new SteadyScroll(4).PixelsPerSecond, Is.GreaterThan(0), "up");
        // A busy computer that comes back late does not make the page jump.
        rest = 0;
        Assert.That(scroll.Pixels(3, ref rest), Is.GreaterThanOrEqualTo(-12));
        Assert.That(new SteadyScroll(-500).PixelsPerSecond, Is.EqualTo(new SteadyScroll(-20).PixelsPerSecond));
    }

    /// <summary>Where the wheel only turns in whole clicks, it turns less often and the pace stays.</summary>
    [Test]
    public void AWheelWithClicksKeepsThePace()
    {
        var scroll = new SteadyScroll(-4);
        double rest = 0;
        var turned = Enumerable.Range(0, 600).Select(_ => scroll.Pixels(1.0 / 60, ref rest, smallest: 50)).Where(p => p != 0).ToList();
        Assert.That(turned, Is.All.EqualTo(-50));
        Assert.That(turned.Sum(), Is.EqualTo(-1120).Within(50));
    }

    [Test]
    public void TheModelCanAskForItToo()
    {
        Assert.That(JsonSerializer.Deserialize<ActionStep>("""{"op":"scroll","dy":-3,"keep":true}""")!.Keep, Is.True);
        using var schema = JsonDocument.Parse(JarvisPrompts.ExecuteBatchSchemaJson);
        Assert.That(schema.RootElement.GetProperty("properties").GetProperty("actions").GetProperty("items").GetProperty("properties").TryGetProperty("keep", out _), Is.True);
    }

    // ---------------- in the brain ----------------

    private static LoopTests.Desk Page()
    {
        var desk = new LoopTests.Desk(_ => [new(0, """{"actions":[],"more_steps":false}""")]);
        desk.App.Set(Text("A long page", 100, 60));
        return desk;
    }

    [Test, CancelAfter(30_000)]
    public async Task ItEndsWithThePage_AndNeedsNoModel()
    {
        using var desk = Page();
        var task = await desk.Do("keep scrolling");
        Assert.That(desk.Input.Scrolls, Is.GreaterThan(20));
        Assert.That(task.HandledLocally, Is.True);
        Assert.That(desk.Model.Requests, Is.Zero);
    }

    [TestCase(true)]
    [TestCase(false)]
    [CancelAfter(30_000)]
    public async Task ItEndsWithTheUsersWordsOrHand(bool byWords)
    {
        using var desk = Page();
        // The page goes on and on.
        using var moving = new Timer(_ => { if (desk.Input.Scrolls > 0) desk.App.Picture++; }, null, 0, 100);
        var task = desk.Do("keep scrolling");
        await Task.Delay(4_000);
        Assert.That(task.IsCompleted, Is.False, "it goes on while the page moves");

        if (byWords) desk.Brain.InjectSteeringNote("tell me what the second part is about");
        else desk.Input.LastHumanInputAt = Environment.TickCount64 + 1;
        await task;
        moving.Change(Timeout.Infinite, Timeout.Infinite);
        await Task.Delay(500);
        int turned = desk.Input.Scrolls;
        await Task.Delay(300);
        Assert.That(desk.Input.Scrolls, Is.EqualTo(turned));
        if (byWords) await desk.Until(() => desk.Model.Requests == 1);
        Assert.That(desk.Model.Requests, Is.EqualTo(byWords ? 1 : 0), "what ended it is the next command");
    }
}
