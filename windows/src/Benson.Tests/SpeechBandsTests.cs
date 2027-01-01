using Benson.Core.Audio;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>What Benson does itself where the speech library is refused.</summary>
public sealed class SpeechBandsTests
{
    /// <summary>Compared with the same sum worked out in another way: a plain Fourier sum in Python.</summary>
    [TestCase(0, 0, 4.349)]
    [TestCase(5, 3, -0.264)]
    [TestCase(20, 12, -0.051)]
    [TestCase(40, 29, 0.656)]
    [TestCase(64, 15, -0.451)]
    [TestCase(90, 7, 0.610)]
    [TestCase(127, 22, 0.254)]
    [TestCase(127, 29, 0.429)]
    public void TheBandsAreTheOnesTheNetworkKnows(int band, int frame, double expected)
    {
        var bands = SpeechBands.Of(Sound, 128);
        Assert.That(bands, Has.Length.EqualTo(128 * 30));
        Assert.That(bands[band * 30 + frame], Is.EqualTo(expected).Within(0.02));
    }

    [Test]
    public void SilenceGivesNumbersToo()
    {
        var bands = SpeechBands.Of(new float[16_000], 128);
        Assert.That(bands, Has.Length.EqualTo(128 * SpeechBands.FramesIn(16_000)));
        Assert.That(bands.All(float.IsFinite), Is.True);
    }

    private static readonly float[] Sound = [.. Enumerable.Range(0, 4_800).Select(i => (float)(
        0.3 * Math.Sin(2 * Math.PI * (200 + 0.25 * i) * i / 16_000) + 0.05 * Math.Sin(2 * Math.PI * 3_000 * i / 16_000) +
        0.01 * Math.Cos((double)i * i * 0.37)))];

    private const int Window = 512;

    private static string Heard(TalkRules rules, params (float Chance, int Windows)[] sound) => string.Concat(
        sound.SelectMany(s => Enumerable.Repeat(s.Chance, s.Windows)).Select(chance => rules.Next(chance, Window) ? '1' : '0'));

    private static TalkRules Rules => new(SttAudioHelpers.SileroDefaultThreshold, 1_280, 480_000);

    [Test]
    public void SpeechBeginsAfterAMomentAndEndsAtOnce()
    {
        Assert.That(Heard(Rules, (0.05f, 2), (0.9f, 6), (0.05f, 3)), Is.EqualTo("00" + "000111" + "000"));
        Assert.That(Heard(Rules, (0.9f, 2), (0.05f, 1), (0.9f, 3)), Is.EqualTo("000000"), "a click is not speech");
    }

    [Test]
    public void ALessCertainWindowDoesNotEndIt()
    {
        Assert.That(Heard(Rules, (0.9f, 5), (0.2f, 3), (0.1f, 1)), Is.EqualTo("00011" + "111" + "0"));
        Assert.That(Heard(Rules, (0.2f, 5)), Is.EqualTo("00000"), "nor does it begin it");
    }

    /// <summary>After half a minute a pause that would not have been one ends it, and a single window does not.</summary>
    [Test]
    public void SpeechThatGoesOnIsCutAtAShortPause()
    {
        int long30 = 480_000 / Window + 6;
        string heard = Heard(Rules, (0.95f, long30), (0.5f, 1), (0.95f, 2), (0.5f, 6));
        Assert.That(heard[long30..(long30 + 3)], Is.EqualTo("111"));
        Assert.That(heard[^1], Is.EqualTo('0'));
        Assert.That(Heard(Rules, (0.95f, 20), (0.5f, 20))[^1], Is.EqualTo('1'), "before that it is speech");
    }

    /// <summary>0 would be taken for "not set" by the speech library, and it would wait half a second then.</summary>
    [Test]
    public void NoSilenceIsAskedForOnTop()
    {
        Assert.That(SttAudioHelpers.SileroNoExtraSilence, Is.GreaterThan(0));
        Assert.That((int)(16_000 * SttAudioHelpers.SileroNoExtraSilence), Is.Zero);
    }
}
