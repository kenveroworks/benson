using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Vision;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class ScreenStripsTests
{
    private const int Height = 1_800;

    private static OcrLine Line(string text, double top, double bottom, double left = 0.1, double right = 0.4, int height = Height) =>
        new(text, new RectD(left, top / height, right - left, (bottom - top) / height), 0.95f);

    /// <summary>What an engine reads in this strip: everything in it, cut off where the strip ends.</summary>
    private static List<OcrLine> Read(ScreenStrips.Strip strip, IEnumerable<OcrLine> screen, int height = Height) =>
        [.. screen.Select(l => (l.Text, l.NormalizedBounds, Top: Math.Max(strip.From, l.NormalizedBounds.Top * height), Bottom: Math.Min(strip.To, l.NormalizedBounds.Bottom * height)))
            .Where(l => l.Bottom - l.Top > 4).Select(l => Line(l.Text, l.Top, l.Bottom, l.NormalizedBounds.Left, l.NormalizedBounds.Right, height))];

    [TestCase(400, 4, 1)]
    [TestCase(800, 4, 2)]
    [TestCase(1_200, 4, 4)]
    [TestCase(1_800, 3, 3)]
    [TestCase(1_800, 1, 1)]
    [TestCase(40, 4, 1)]
    public void TheStripsCoverEveryRow(int height, int most, int count)
    {
        var strips = ScreenStrips.Of(height, most);
        Assert.That(strips, Has.Count.EqualTo(count));
        Assert.That((strips[0].From, strips[0].Top), Is.EqualTo((0, 0)));
        Assert.That((strips[^1].To, strips[^1].Bottom), Is.EqualTo((height, height)));
        foreach (var (above, below) in strips.Zip(strips.Skip(1)))
        {
            Assert.That(below.Top, Is.EqualTo(above.Bottom));
            Assert.That(above.To - below.From, Is.GreaterThanOrEqualTo(80));
        }
    }

    [Test]
    public void EveryLineIsThereOnce_WhereverItStands()
    {
        var strips = ScreenStrips.Of(Height, 4);
        for (int shift = 0; shift < 30; shift++)
        {
            var screen = Enumerable.Range(0, 58).Select(i => Line($"line {i}", 4 + shift + i * 30, 24 + shift + i * 30)).ToList();
            var all = ScreenStrips.Join(strips, [.. strips.Select(s => Read(s, screen))], Height);
            Assert.That(all?.Select(l => l.Text), Is.EqualTo(screen.Select(l => l.Text)), $"{shift} rows further down");
        }
    }

    /// <summary>Two readings of one line are never just alike, and nothing may be missing: a password could be in it.</summary>
    [Test]
    public void ALineBetweenTwoStripsIsNeverLost()
    {
        var strips = ScreenStrips.Of(Height, 4);
        double edge = strips[1].Top;
        for (double off = -6; off <= 6; off += 0.5)
        {
            foreach (double apart in new[] { -2.0, 0, 2 })
            {
                var read = strips.Select(_ => (IReadOnlyList<OcrLine>)[]).ToArray();
                read[0] = [Line("key", edge + off - 10, edge + off + 10)];
                read[1] = [Line("key", edge + off + apart - 10, edge + off + apart + 10)];
                Assert.That(ScreenStrips.Join(strips, read, Height), Is.Not.Null.And.Count.InRange(1, 2), $"{off}, {apart}");
            }
        }
        // The one below has more of it: that stays, too.
        var half = strips.Select(_ => (IReadOnlyList<OcrLine>)[]).ToArray();
        half[0] = [Line("the key is", edge - 10, edge + 10, 0.1, 0.2)];
        half[1] = [Line("the key is 1234", edge - 10, edge + 10, 0.1, 0.3)];
        Assert.That(ScreenStrips.Join(strips, half, Height)?.Select(l => l.Text), Does.Contain("the key is 1234"));
    }

    [Test]
    public void TextThatIsCutThroughMeansReadingInOnePiece()
    {
        var strips = ScreenStrips.Of(Height, 4);
        var screen = new[] { Line("HUGE", strips[1].Top - 90, strips[1].Top + 110) };
        Assert.That(ScreenStrips.Join(strips, [.. strips.Select(s => Read(s, screen))], Height), Is.Null);
    }

    // MARK: - The voice pack stays for a while

    [Test]
    public async Task TheVoicePackIsNotLoadedAgainAfterAShortPause()
    {
        int loads = 0, unloads = 0;
        using var stay = new VoicePackResidency(() => loads++, () => unloads++, TimeSpan.FromMilliseconds(300));
        stay.Sync(isAwake: false, isNeeded: true);
        Assert.That((loads, unloads), Is.EqualTo((0, 0)), "nobody has called yet");
        stay.Sync(true, true);
        stay.Sync(true, true);
        stay.Sync(false, true);
        stay.Sync(false, true);
        Assert.That((loads, unloads), Is.EqualTo((1, 0)));
        stay.Sync(true, true);
        await Task.Delay(500);
        Assert.That((loads, unloads), Is.EqualTo((1, 0)), "called again in time");
        stay.Sync(false, true);
        for (int i = 0; i < 100 && unloads == 0; i++) await Task.Delay(20);
        Assert.That((loads, unloads), Is.EqualTo((1, 1)));
        stay.Sync(true, true);
        Assert.That(loads, Is.EqualTo(2));
        stay.Sync(true, isNeeded: false);
        Assert.That(unloads, Is.EqualTo(2), "another engine hears the commands now");
    }

    [Test]
    public void TheVoicePackLeavesAtOnceWhereThePcSavesPower()
    {
        int unloads = 0;
        using var stay = new VoicePackResidency(() => { }, () => unloads++, TimeSpan.Zero);
        stay.Sync(true, true);
        stay.Sync(false, true);
        Assert.That(unloads, Is.EqualTo(1));
        stay.Sync(true, true);
        stay.Forget();
        stay.Sync(false, true);
        Assert.That(unloads, Is.EqualTo(1), "removed already");
    }
}
