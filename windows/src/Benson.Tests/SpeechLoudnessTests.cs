using Benson.Core.Audio;
using Benson.Core.Models;
using NUnit.Framework;
using static Benson.Core.Audio.SpeechLoudness;

namespace Benson.Tests;

/// <summary>Whose speech it is, by how loud it is. The Mac has the same tests (SpeechLoudnessTests).</summary>
[TestFixture]
public sealed class SpeechLoudnessTests
{
    /// <summary>Something like speech: syllables of four in a second, with a gap after each.</summary>
    internal static short[] Speech(double seconds, double amplitude, int seed = 1, double pitch = 180)
    {
        var rnd = new Random(seed);
        var a = new short[(int)(seconds * 16_000)];
        for (int i = 0; i < a.Length; i++)
        {
            double syllable = Math.Max(0, Math.Sin(2 * Math.PI * 4 * i / 16_000.0));
            a[i] = (short)(amplitude * syllable * Math.Sin(2 * Math.PI * pitch * i / 16_000.0) + rnd.Next(-3, 4));
        }
        return a;
    }

    private static short[] Quiet(double seconds) => Speech(seconds, 0, seed: 2);

    /// <summary>
    /// "Benson, write to Anna that ... [pause] and that ..." over a video: the rest of it needs no name. What the video says in
    /// the pause, or after the last word, is never taken for it.
    /// </summary>
    [Test]
    public void TheRestOfARequestNeedsNoNameOverAVideo()
    {
        static short[] Voice(double seconds, double level) => Speech(seconds, 6_000 * level);
        float usual = Of(Voice(2, 1)), video = Of(Voice(4, 0.1));
        double? GoesOn(short[] after, float? played = null, double within = 1.5) =>
            OthersSound.WhereUserGoesOn(after, played ?? video, usual, within) / 16_000.0;
        Assert.Multiple(() =>
        {
            Assert.That(GoesOn([.. Voice(0.6, 0.1), .. Voice(1, 1)]), Is.EqualTo(0.4).Within(0.05), "from a moment before the first word");
            Assert.That(GoesOn([.. Voice(0.1, 0.1), .. Voice(1, 0.8)]), Is.Not.Null, "hardly a pause, and a little softer");
            Assert.That(GoesOn(Voice(4, 0.1)), Is.Null, "only the video");
            Assert.That(GoesOn([.. Voice(2, 0.1), .. Voice(1, 1)]), Is.Null, "too late to be the same sentence");
            Assert.That(GoesOn([.. Voice(2, 0.1), .. Voice(1, 1)], within: double.PositiveInfinity), Is.Not.Null, "but not when Benson waits for the rest");
            Assert.That(GoesOn([.. Voice(0.6, 0.1), .. Voice(1, 0.5)]), Is.Null, "softer than the command: that may be the video");
            Assert.That(GoesOn([.. Voice(0.6, 0.4), .. Voice(1, 1)]), Is.Null, "the video has become louder");
            Assert.That(GoesOn([.. Voice(0.6, 0.1), .. Voice(1, 1)], played: usual - 10), Is.Null, "a video this loud cannot be told from the user");
            Assert.That(GoesOn([.. Voice(0.6, 0.1), .. Voice(1, 1)], played: Nothing), Is.Null, "nobody knows how loud it is");
        });
    }

    [TestCase(1.0, Speaker.User)]
    [TestCase(1.6, Speaker.User, TestName = "Louder is the user as well")]
    [TestCase(0.8, Speaker.User)]
    [TestCase(0.55, Speaker.Maybe)]
    [TestCase(0.3, Speaker.SomebodyElse)]
    [TestCase(0.08, Speaker.SomebodyElse)]
    public void WhoeverIsFurtherAwayIsSomebodyElse(double times, Speaker who) =>
        Assert.That(WhoSpoke(Of(Speech(1.5, 6_000 * times)), Of(Speech(2, 6_000))), Is.EqualTo(who));

    [Test]
    public void TheNameStopAndSleepCountHoweverSoftlyTheyAreSaid()
    {
        Assert.That(IsLeftOut(Speaker.SomebodyElse, noticed: false, hasName: false, stops: false));
        Assert.That(IsLeftOut(Speaker.SomebodyElse, noticed: true, hasName: true, stops: false), Is.False);
        Assert.That(IsLeftOut(Speaker.SomebodyElse, noticed: true, hasName: false, stops: true), Is.False);
        Assert.That(IsLeftOut(Speaker.Maybe, noticed: false, hasName: false, stops: false), Is.False);
        Assert.That(IsLeftOut(Speaker.Maybe, noticed: true, hasName: false, stops: false));
        Assert.That(IsLeftOut(Speaker.User, noticed: true, hasName: false, stops: false), Is.False, "the user spoke up in the middle of it");
    }

    [Test]
    public void SilenceAroundTheWordsAndASingleClickDoNotCount()
    {
        float plain = Of(Speech(1.2, 5_000));
        Assert.That(Of([.. Quiet(1.5), .. Speech(1.2, 5_000), .. Quiet(0.6)]), Is.EqualTo(plain).Within(1));
        var clicked = Speech(1.2, 5_000);
        for (int i = 0; i < 160; i++) clicked[i] = 30_000;
        Assert.That(Of(clicked), Is.EqualTo(plain).Within(1.5));
    }

    [Test]
    public void WithNothingToCompareWithItIsTheUser()
    {
        Assert.That(WhoSpoke(Of(Speech(1, 300)), null), Is.EqualTo(Speaker.User));
        Assert.That(WhoSpoke(Of(Quiet(0.1)), Of(Speech(1, 6_000))), Is.EqualTo(Speaker.User), "too short to tell");
        Assert.That(WhoSpoke(Of(Speech(1, 300)), Of([])), Is.EqualTo(Speaker.User));
    }

    // Who is in front of the microphone

    private static LoudnessTrack Track(params short[][] parts)
    {
        var track = new LoudnessTrack();
        long at = 0;
        foreach (var part in parts)
        {
            bool speaks = part.Max() > 50;
            for (int i = 0; i + 320 <= part.Length; i += 320) track.Append(part.AsSpan(i, 320), at += 320, speaks);
        }
        return track;
    }

    [Test]
    public void AVoiceThatBeginsMuchLouderThanTheTalkBeforeItIsNoticed()
    {
        short[] others = Speech(3, 1_500), user = Speech(0.3, 6_000, seed: 4);
        long now = others.Length + user.Length;
        Assert.That(Track(others, user).LouderVoiceSince(now, 0), Is.EqualTo(now - 13 * 320));
        Assert.That(Track(Speech(3, 5_000), user).LouderVoiceSince(now, 0), Is.Null, "the same voice goes on");
        Assert.That(Track(Quiet(3), user).LouderVoiceSince(now, 0), Is.Null, "after silence nothing has to be left out");
        Assert.That(Track(others, user).LouderVoiceSince(now, others.Length - 3_200), Is.Null, "hardly anything was said before");
    }

    /// <summary>"Benson, open the calendar", and somebody across the room goes on: nothing is opened early for their words.</summary>
    [Test]
    public void AQuieterVoiceAfterAPauseIsSomebodyElse()
    {
        bool Ends(params short[][] parts) => Track(parts).EndsWithSomebodyElse(0, parts.Sum(p => p.Length));
        short[] user = Speech(1.5, 6_000), others = Speech(1, 1_800, seed: 3);
        Assert.That(Ends(user, Quiet(0.4), others));
        Assert.That(Ends(user, Quiet(0.4), Speech(1, 5_000, seed: 3)), Is.False, "the user goes on");
        Assert.That(Ends(user, Quiet(0.4), Speech(1, 3_300, seed: 3)), Is.False, "a little softer may still be the user");
        Assert.That(Ends(others, Quiet(0.4), user), Is.False, "the user spoke last");
        Assert.That(Ends(user), Is.False);
        Assert.That(Ends(user, Quiet(1)), Is.False);
        Assert.That(Ends(others), Is.False, "nobody to compare with");
        Assert.That(Ends(Quiet(1)), Is.False);
    }

    /// <summary>What anybody says right after their last words goes with them.</summary>
    [TestCase(-36, 100.5, true)]
    [TestCase(-41, 102.9, true, Description = "a word can be softer")]
    [TestCase(-34, 100.2, true)]
    [TestCase(-30, 100.5, false, Description = "a louder voice")]
    [TestCase(-36, 103.5, false, Description = "too long ago")]
    public void WhoWasLeftOutMayGoOn(float loudness, double began, bool goOn) =>
        Assert.That(new OthersHeard(-36, 100).GoOn(loudness, began), Is.EqualTo(goOn));

    [Test]
    public void APauseInACommandIsAPauseAlsoWhileSomebodyElseTalks()
    {
        var hearsThem = new VadSnapshot(true, true, 0.95f, 0);
        double Silence(float pauseBelow)
        {
            var vad = new RmsHysteresisVad();
            double now = 0, silent = 0;
            for (int i = 0; i < 100; i++) vad.Update(0.1f, hearsThem with { UpdatedAtSeconds = now += 0.02 }, now, true, pauseBelow);
            for (int i = 0; i < 25; i++) silent = vad.Update(0.012f, hearsThem with { UpdatedAtSeconds = now += 0.02 }, now, true, pauseBelow).SilenceDurationMs;
            return silent;
        }
        Assert.That(Silence(pauseBelow: 0.02f), Is.EqualTo(500).Within(30));
        Assert.That(Silence(pauseBelow: 0), Is.Zero, "as before, when it is not known yet how loud the user is");
    }
}
