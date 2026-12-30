using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Automation;
using Avalonia.Threading;
using Benson.Core.Images;
using Benson.Core.Models;
using Benson.Core.State;
using Benson.Linux.Platform.Tools;
using Benson.Linux.UI;
using Benson.Tests;
using NUnit.Framework;
using SkiaSharp;

namespace Benson.Linux.Tests;

/// <summary>The card of an image on a screen that nobody sees, and what the desktops say about their wallpaper. Nothing here reaches an AI.</summary>
[TestFixture]
public sealed class ImageTests
{
    private HeadlessUnitTestSession _session = null!;
    private string _folder = string.Empty;

    [OneTimeSetUp] public void Start() => _session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApp));
    [OneTimeTearDown] public void Stop() => _session.Dispose();
    [SetUp] public void MakeFolder() => _folder = Directory.CreateTempSubdirectory("benson-images-").FullName;
    [TearDown] public void DeleteFolder() => Directory.Delete(_folder, recursive: true);

    private Task Ui(Func<Task> action) => _session.Dispatch(async () =>
    {
        await action();
        return true;
    }, CancellationToken.None);

    private static byte[] Picture(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    // ---------------- the card ----------------

    [Test, CancelAfter(60_000)]
    public Task TheCardShowsWhatItIsMakingAndThenTheImage() => Ui(async () =>
    {
        var end = new TaskCompletionSource();
        var shown = new List<string>();
        var state = UiTests.NewState(_folder).State;
        state.TopBarPlace = new TopBarPlace(new TopBarScreen("one", new RectD(0, 0, 1_440, 900), new RectD(0, 30, 1_440, 870)), new RectD(600, 40, 240, 40), OpensAbove: false);
        using var desk = new ImageDesk(new ImageDesk.Means
        {
            Model = static () => ImageModels.All[0],
            Send = async (_, _, _, _) =>
            {
                await end.Task;
                return new ImageData(Picture(800, 600), ImageKind.Png);
            },
            KeptMinutes = static () => 240,
            Folder = System.IO.Path.Combine(_folder, "Images"), Downloads = System.IO.Path.Combine(_folder, "Downloads"), Wallpapers = System.IO.Path.Combine(_folder, "Wallpapers")
        });
        var window = new ImageWindow(state, desk, shown.Add);
        async Task Until(Func<bool> isSo, string what)
        {
            for (int i = 0; i < 600; i++)
            {
                Dispatcher.UIThread.RunJobs();
                if (isSo()) return;
                await Task.Delay(10);
            }
            Assert.Fail($"It never came to this: {what}");
        }
        Button Named(string name) => window.GetLogicalDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == name);
        void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        double Title() => window.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == desk.Scene.Title).Margin.Left;
        try
        {
            Assert.That(window.IsVisible, Is.False, "there is nothing to show");
            desk.Make("a boat", isChange: false);
            await Until(() => window.IsVisible, "the card comes up");
            Assert.That(window.Inside.Save.IsVisible, Is.False, "nothing to download yet");
            var place = window.SmallRect()!.Value;
            Assert.That((place.X, place.Y, place.Width), Is.EqualTo((508.0, 92.0, ImageLayout.Width)), "in the middle under the bar");

            end.SetResult();
            await Until(() => window.Inside.Save.IsVisible, "the image is there, and can be downloaded without pointing at it");
            Assert.That(window.Inside.Save.GetLogicalAncestors(), Does.Not.Contain(window.Inside.Stage), "the button is in the row at the top, not on the picture");
            Assert.That(Title(), Is.EqualTo(74));

            // It hangs from the bar, wherever that is dragged.
            state.TopBarPlace = state.TopBarPlace!.Value with { Bar = new RectD(300, 140, 240, 40) };
            await Until(() => window.SmallRect() is { X: 208, Y: 192 }, "it comes along");

            Press(Named(ImageScene.Bigger));
            await Until(() => desk.Form == ImageForm.Large && window.SmallRect() is null && window.ScreenRect() is not null, "it is large");
            Assert.That(Title(), Is.EqualTo(108), "clear of the buttons on both sides");

            Press(window.Inside.Save);
            await Until(() => AutomationProperties.GetName(window.Inside.Save) == ImageScene.ShowSaved, "it is saved");
            Press(window.Inside.Save);
            Assert.That(shown, Is.EqualTo(new[] { System.IO.Path.Combine(_folder, "Downloads", "A boat.png") }));

            Press(Named(ImageScene.Close));
            await Until(() => !window.IsVisible, "the card goes");
        }
        finally { window.DisposeWindow(); }
    });

    // ---------------- the wallpaper ----------------

    [TestCase("'file:///srv/art/My%20Pictures/a.jpg'\n", "/srv/art/My Pictures/a.jpg")]
    [TestCase("'/usr/share/backgrounds/a.png'", "/usr/share/backgrounds/a.png")]
    [TestCase("''\n", null)]
    [TestCase("'https://example.com/a.png'", null)]
    public void AnAddressOrAPathNamesTheFile(string said, string? expected) => Assert.That(LinuxWallpaper.FileOf(said), Is.EqualTo(expected));

    [Test]
    public void PlasmaKeepsItAmongManyOtherSettings()
    {
        string[] settings =
        [
            "[Containments][1]", "Image=/not/this.png", "wallpaperplugin=org.kde.image", "",
            "[Containments][1][Wallpaper][org.kde.image][General]", "Image=file:///srv/art/a.jpg", "SlidePaths=/usr/share/wallpapers", "",
            "[Containments][1][Wallpaper][org.kde.color][General]", "Image=/nor/this.png"
        ];
        Assert.That(LinuxWallpaper.OfPlasma(settings), Is.EqualTo("/srv/art/a.jpg"));
        Assert.That(LinuxWallpaper.OfPlasma(settings[..3]), Is.Null);
    }

    [Test]
    public void AFolderOrAListLeadsToThePicture()
    {
        string images = Directory.CreateDirectory(System.IO.Path.Combine(_folder, "Next", "contents", "images")).FullName;
        File.WriteAllBytes(System.IO.Path.Combine(images, "1920x1080.png"), new byte[10]);
        File.WriteAllBytes(System.IO.Path.Combine(images, "3840x2160.png"), new byte[20]);
        Assert.That(LinuxWallpaper.Shown(System.IO.Path.Combine(_folder, "Next")), Is.EqualTo(System.IO.Path.Combine(images, "3840x2160.png")));

        string list = System.IO.Path.Combine(_folder, "day.xml");
        File.WriteAllText(list, "<background><static><duration>9</duration><file>/a/morning.jpg</file></static><static><file>/a/night.jpg</file></static></background>");
        Assert.That(LinuxWallpaper.Shown(list), Is.EqualTo("/a/morning.jpg"));
        File.WriteAllText(list, "no list");
        Assert.That(LinuxWallpaper.Shown(list), Is.Null);
        Assert.That(LinuxWallpaper.Shown(System.IO.Path.Combine(_folder, "Gone")), Is.EqualTo(System.IO.Path.Combine(_folder, "Gone")));
        Assert.That(LinuxWallpaper.Read(System.IO.Path.Combine(_folder, "Gone")), Is.Null);
    }

    [Test]
    public void ItGoesOutNoLargerThanItHasToBe()
    {
        string file = System.IO.Path.Combine(_folder, "large.png");
        File.WriteAllBytes(file, Picture(4_096, 1_024));
        byte[]? read = LinuxWallpaper.Read(file);
        Assert.That(ImageData.KindOf(read), Is.EqualTo(ImageKind.Jpeg));
        using var small = SKBitmap.Decode(read);
        Assert.That((small.Width, small.Height), Is.EqualTo((2_048, 512)));
        File.WriteAllText(file, "no picture");
        Assert.That(LinuxWallpaper.Read(file), Is.Null);
    }
}
