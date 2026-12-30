using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Vision;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Whether a scroll moved the page, also when something beside it moves all the time.</summary>
[TestFixture]
public sealed class ScrollAnswerTests
{
    private const int Width = 1200, Height = 720;
    private static readonly RectD Screen = new(0, 0, Width, Height), Page = new(0, 0, Width, Height), Column = new(480, 0, 240, Height), Video = new(1020, 60, 120, 60);

    /// <summary>A grey screen on which each part is painted in its own shade.</summary>
    private static ScreenPrint Print(params (RectD Part, int Shade)[] parts)
    {
        var pixels = new byte[Width * Height * 4];
        Array.Fill(pixels, (byte)90);
        foreach (var (part, shade) in parts)
            for (int y = (int)part.Y; y < part.Bottom; y++) Array.Fill(pixels, (byte)shade, (y * Width + (int)part.X) * 4, (int)part.Width * 4);
        return ScreenPrint.Of(pixels, Width, Height, Width * 4, Screen)!;
    }

    /// <param name="scrolled">What the scroll moves, if anything.</param>
    private static async Task<(bool Moved, long Ms)> Scroll(PointD at, RectD? scrolled, bool hasVideo)
    {
        int frame = 0;
        ScreenPrint Now(bool isAfter)
        {
            var parts = new List<(RectD, int)>();
            if (isAfter && scrolled is { } page) parts.Add((page, 160));
            if (hasVideo) parts.Add((Video, ++frame % 2 == 0 ? 20 : 230));
            return Print([.. parts]);
        }
        var before = Now(false);
        long began = Environment.TickCount64;
        return (await ScrollAim.MovedAsync(before, at, () => Now(true), default), Environment.TickCount64 - began);
    }

    [TestCase(false, false, false)]
    [TestCase(true, false, true)]
    [TestCase(false, true, false)]
    [TestCase(true, true, true)]
    public async Task AVideoIsNoAnswerToAScroll(bool scrolls, bool hasVideo, bool moved) =>
        Assert.That((await Scroll(new(200, 400), scrolls ? Page : null, hasVideo)).Moved, Is.EqualTo(moved));

    /// <summary>The pointer beside a narrow column that scrolls. It must not be scrolled a second time.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task ThePointerMayBeBesideTheText(bool hasVideo) =>
        Assert.That((await Scroll(new(100, 400), Column, hasVideo)).Moved, Is.True);

    /// <summary>Movement around the pointer needs no second look.</summary>
    [Test]
    public async Task APageThatScrollsIsKnownAtOnce() => Assert.That((await Scroll(new(200, 400), Page, true)).Ms, Is.LessThan(400));

    [Test]
    public void OtherPlacesAreTheMiddleAndTheFarSide()
    {
        var window = new RectD(100, 100, 800, 600);
        Assert.That(ScrollAim.OtherPlaces(window, new(200, 500)), Is.EqualTo(new PointD[] { new(500, 400), new(700, 400) }));
        Assert.That(ScrollAim.OtherPlaces(window, new(800, 500)), Is.EqualTo(new PointD[] { new(500, 400), new(300, 400) }));
    }
}
