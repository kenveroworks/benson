using System.Text.Json;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;
using static Benson.Core.State.BensonFace;

namespace Benson.Tests;

[TestFixture]
public sealed class BensonFaceTests
{
    [TestCase(JarvisPhase.Listening, false, false, false, Mood.Listening)]
    [TestCase(JarvisPhase.Thinking, false, false, false, Mood.Thinking)]
    [TestCase(JarvisPhase.Acting, false, false, false, Mood.Working)]
    [TestCase(JarvisPhase.Confirming, false, false, false, Mood.Asking)]
    [TestCase(JarvisPhase.Sleeping, false, false, false, Mood.Ready)]
    [TestCase(JarvisPhase.Acting, false, false, true, Mood.Resting)]
    [TestCase(JarvisPhase.Acting, true, false, false, Mood.Ready)]
    [TestCase(JarvisPhase.Error, false, true, false, Mood.Ready)]
    public void EachStateHasItsFace(JarvisPhase phase, bool recording, bool error, bool paused, Mood mood)
    {
        var (palette, motion) = BensonMark.Look(phase, recording, error, paused);
        Assert.That(MoodOf(palette, motion), Is.EqualTo(mood));
    }

    [TestCase(false, true, false, false, Mood.Ready)]
    [TestCase(true, true, false, false, Mood.Listening)]
    [TestCase(true, true, false, true, Mood.Happy)]
    [TestCase(false, true, false, true, Mood.Happy)]
    [TestCase(false, false, false, false, Mood.Resting)]
    [TestCase(false, true, true, true, Mood.Resting)]
    public void AtRestItShowsWhetherItHears(bool openMic, bool listening, bool muted, bool smiling, Mood mood)
    {
        var (palette, motion) = BensonMark.RestingLook(openMic, listening, muted, smiling);
        Assert.That(MoodOf(palette, motion), Is.EqualTo(mood));
    }

    /// <summary>Nothing jumps between two drawings, and the eyes stay on the head.</summary>
    [Test]
    public void EveryFaceMovesSmoothlyAndKeepsItsEyes([Values] Mood mood)
    {
        const double step = 1.0 / 120;
        var before = At(mood, 0, 0.5);
        for (double t = 0; t < 30; t += step)
        {
            var now = At(mood, t, 0.5);
            Assert.That(Math.Abs(now.Lift - before.Lift), Is.LessThan(0.15));
            Assert.That(Math.Abs(now.LookX - before.LookX), Is.LessThan(0.3));
            Assert.That(Math.Abs(now.Open - before.Open), Is.LessThan(0.2));
            Assert.That(now.Open, Is.InRange(0.05, 1.16));
            double side = BensonFace.EyeWidth * 1.06 / 2, high = EyeSize(now.Open).Height / 2;
            Assert.That(LeftEye + now.LookX - side, Is.GreaterThan(3.4));
            Assert.That(RightEye + now.LookX + side, Is.LessThan(22.6));
            // The head's top is at 5, in its own place.
            Assert.That(EyeLine + now.LookY - high, Is.GreaterThan(6.8));
            before = now;
        }
    }

    [Test]
    public void ItLooksToBothSidesWhileItThinks()
    {
        var looks = Enumerable.Range(0, 44).Select(i => At(Mood.Thinking, i / 10.0).LookX).ToArray();
        Assert.That(looks.Max(), Is.EqualTo(2.1).Within(0.001));
        Assert.That(looks.Min(), Is.EqualTo(-2.1).Within(0.001));
        // While it works it looks down, where the work is.
        Assert.That(At(Mood.Thinking, 0).LookY, Is.LessThan(0));
        Assert.That(At(Mood.Working, 0).LookY, Is.GreaterThan(0));
    }

    /// <summary>The same examples as on the Mac: <c>Tests/Shared/mascot-poses.json</c>.</summary>
    [Test]
    public void ItMovesAsOnTheMac()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestCases", "mascot-poses.json");
        var examples = JsonDocument.Parse(File.ReadAllText(path)).RootElement.EnumerateArray().ToList();
        Assert.That(examples, Has.Count.GreaterThan(80));
        foreach (var e in examples)
        {
            double Number(string name) => e.GetProperty(name).GetDouble();
            var pose = At(Enum.Parse<Mood>(e.GetProperty("mood").GetString()!, true), Number("seconds"), Number("level"));
            Assert.That(pose.Eyes.ToString(), Is.EqualTo(e.GetProperty("eyes").GetString()).IgnoreCase, e.ToString());
            Assert.That(new[] { pose.Lift, pose.LookX, pose.LookY, pose.Open },
                Is.EqualTo(new[] { Number("lift"), Number("lookX"), Number("lookY"), Number("open") }).Within(0.0006), e.ToString());
        }
    }

    [Test]
    public void ItRisesWithTheVoice()
    {
        Assert.That(At(Mood.Listening, 0, 1).Lift, Is.LessThan(At(Mood.Listening, 0, 0).Lift));
        Assert.That(At(Mood.Listening, 5, float.NaN), Is.EqualTo(At(Mood.Listening, 0, 0)));
    }

    [Test]
    public void OneFaceGoesOverIntoTheNext()
    {
        var ready = At(Mood.Ready, 0);
        var asleep = At(Mood.Resting, 0);
        Assert.That(ready.Toward(asleep, 0), Is.EqualTo(ready with { Eyes = Eyes.Closed }));
        Assert.That(ready.Toward(asleep, 0.5).Lift, Is.EqualTo(1.3).Within(0.001));
        Assert.That(ready.Toward(asleep, 1), Is.EqualTo(asleep));
        Assert.That(ready.Toward(asleep, 7), Is.EqualTo(asleep));
    }

    [Test]
    public async Task ASmileLastsAMoment()
    {
        var state = new AppState(new InMemorySecretStore(), settingsPath: Path.Combine(TestContext.CurrentContext.WorkDirectory, $"face-{Guid.NewGuid():N}.json"));
        state.Smile(0.05);
        Assert.That(state.IsSmiling, Is.True);
        for (int i = 0; i < 100 && state.IsSmiling; i++) await Task.Delay(20);
        Assert.That(state.IsSmiling, Is.False);
    }
}
