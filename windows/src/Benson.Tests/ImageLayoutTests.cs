using Benson.Core.Images;
using Benson.Core.Models;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

public class ImageLayoutTests
{
    private static TopBarPlace Bar(double scale = 1, double x = 860, double y = 10, double width = 1_920, double height = 1_080, double taskbar = 40)
    {
        var frame = new RectD(0, 0, width * scale, height * scale);
        var screen = new TopBarScreen("one", frame, frame with { Height = (height - taskbar) * scale }, scale);
        var bar = new RectD(x * scale, y * scale, 200 * scale, 36 * scale);
        return new TopBarPlace(screen, bar, TopBarGeometry.CardsOpenAbove(bar, screen));
    }

    [Test]
    public void AnImageFitsWithItsProportions()
    {
        Assert.That(ImageLayout.Fit(new SizeD(2_048, 1_024), new SizeD(360, 380)), Is.EqualTo(new SizeD(360, 180)));
        Assert.That(ImageLayout.Fit(new SizeD(1_024, 2_048), new SizeD(360, 380)), Is.EqualTo(new SizeD(190, 380)));
        Assert.That(ImageLayout.Fit(new SizeD(0, 0), new SizeD(360, 380)), Is.EqualTo(new SizeD(360, 380)), "a file that says nothing about its size");
    }

    [TestCase(1.0), TestCase(1.5), TestCase(2.0)]
    public void SmallItHangsUnderTheMiddleOfTheBar(double scale)
    {
        var bar = Bar(scale);
        var place = ImageLayout.Place(ImageForm.Small, new SizeD(1_024, 1_024), bar);
        Assert.That(place.Picture, Is.EqualTo(new SizeD(380, 380)));
        Assert.That(place.Window.Width, Is.EqualTo(ImageLayout.Width * scale));
        Assert.That(place.Window.Height, Is.EqualTo((ImageLayout.Header + 380 + ImageLayout.Footer) * scale).Within(0.5));
        Assert.That(place.Window.MidX, Is.EqualTo(bar.Bar.MidX).Within(1));
        Assert.That(place.Window.Top, Is.EqualTo(bar.Bar.Bottom + ImageLayout.Gap * scale));
    }

    [Test]
    public void BeforeThereIsAnImageTheCardHasRoomForOne() =>
        Assert.That(ImageLayout.Place(ImageForm.Small, null, Bar()).Picture, Is.EqualTo(new SizeD(400, 300)));

    [Test]
    public void TheToDoListComesFirst_ThenTheImage([Values(1, 1.5)] double scale, [Values] bool low)
    {
        var screen = new TopBarScreen("one", new RectD(0, 0, 1_920, 1_080), new RectD(0, 27, 1_920, 1_053), scale);
        var alone = new TopBarPlace(screen, new RectD(800, low ? 900 : 40, 276 * scale, 36 * scale), low);
        var under = alone with { ListHeight = 100 };
        Assert.That(under.WithList.Height, Is.EqualTo(136 * scale));
        Assert.That(low ? under.WithList.Bottom - alone.Bar.Bottom : under.WithList.Top - alone.Bar.Top, Is.Zero, "it goes on from the bar");
        double Moved(TopBarPlace at) => ImageLayout.Place(ImageForm.Small, new SizeD(40, 30), at).Window.Y;
        Assert.That(Moved(under) - Moved(alone), Is.EqualTo(low ? -100 * scale : 100 * scale).Within(0.01));
    }

    [TestCase(0), TestCase(1_720)]
    public void SmallItStaysOnTheDisplay(double x)
    {
        var place = ImageLayout.Place(ImageForm.Small, new SizeD(4, 3), Bar(x: x));
        Assert.That(place.Window.Left, Is.GreaterThanOrEqualTo(8));
        Assert.That(place.Window.Right, Is.LessThanOrEqualTo(1_912));
    }

    [TestCase(300), TestCase(480), TestCase(700), TestCase(980)]
    public void ABarThatWasDraggedDownStillHasTheWholeCardBesideIt(double y)
    {
        var bar = Bar(y: y);
        foreach (var size in new[] { new SizeD(1, 1), new SizeD(9, 16), new SizeD(16, 9) })
        {
            var place = ImageLayout.Place(ImageForm.Small, size, bar);
            Assert.That(place.Window.Top, Is.GreaterThanOrEqualTo(bar.Screen.WorkArea.Top), $"{y}, {size}");
            Assert.That(place.Window.Bottom, Is.LessThanOrEqualTo(bar.Screen.WorkArea.Bottom), $"{y}, {size}");
            Assert.That(place.Window.Intersects(bar.Bar), Is.False, $"{y}, {size}");
        }
    }

    [TestCase(1_280, 800), TestCase(1_920, 1_080), TestCase(3_440, 1_440), TestCase(1_080, 1_920)]
    public void LargeItLeavesRoomAroundIt(double width, double height)
    {
        var bar = Bar(width: width, height: height);
        foreach (var size in new[] { new SizeD(1, 1), new SizeD(9, 16), new SizeD(16, 9), new SizeD(4, 1) })
        {
            var place = ImageLayout.Place(ImageForm.Large, size, bar);
            var work = bar.Screen.WorkArea;
            Assert.That(place.Window.Center.DistanceTo(work.Center), Is.LessThan(2), $"{size}");
            Assert.That(place.Window.Width, Is.LessThanOrEqualTo(work.Width * 0.8), $"{size}");
            Assert.That(place.Window.Height, Is.LessThanOrEqualTo(work.Height * 0.87), $"{size}");
            Assert.That(place.Picture.Width / place.Picture.Height, Is.EqualTo(size.Width / size.Height).Within(0.05), $"{size}");
        }
    }

    [Test]
    public void FullItCoversTheWholeDisplay()
    {
        var place = ImageLayout.Place(ImageForm.Full, new SizeD(1, 1), Bar(scale: 2));
        Assert.That(place, Is.EqualTo(new ImagePlace(new RectD(0, 0, 3_840, 2_160), new SizeD(1_080, 1_080))));
    }

    [Test]
    public void AClickMakesItLargerAndOutOfFullScreenAgain() =>
        Assert.That(new[] { ImageForm.Small, ImageForm.Large, ImageForm.Full }.Select(ImageLayout.AfterClick), Is.EqualTo(new[] { ImageForm.Large, ImageForm.Full, ImageForm.Large }));
}
