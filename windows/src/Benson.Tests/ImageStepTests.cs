using System.Text.Json.Nodes;
using Benson.Core.Brain;
using Benson.Core.Images;
using Benson.Core.Models;
using Benson.Core.Networking;
using NUnit.Framework;
using static Benson.Tests.WritingModel;

namespace Benson.Tests;

/// <summary>What the user says about images, through the whole loop. Nothing here reaches an AI.</summary>
public class ImageStepTests
{
    private const string Finished = """{"say":"Done.","actions":[],"more_steps":false}""";
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8, 9];
    private string _folder = string.Empty;

    [SetUp]
    public void MakeFolder()
    {
        _folder = Directory.CreateTempSubdirectory("benson-images-").FullName;
        _onDesktop.Clear();
    }
    [TearDown] public void DeleteFolder() => Directory.Delete(_folder, recursive: true);

    private readonly List<string> _onDesktop = [];

    private ImageDesk Images(Func<ImageModel?>? model = null, Task? until = null) => new(new ImageDesk.Means
    {
        Model = model ?? (static () => ImageModels.All[0]),
        Send = async (_, _, _, _) =>
        {
            if (until is not null) await until;
            return new ImageData(Jpeg, ImageKind.Jpeg);
        },
        KeptMinutes = static () => 240, Folder = Path.Combine(_folder, "Images"), Downloads = Path.Combine(_folder, "Downloads"),
        Wallpapers = Path.Combine(_folder, "Wallpapers"), Wallpaper = static _ => Task.FromResult<byte[]?>(Jpeg),
        PutOnDesktop = file =>
        {
            _onDesktop.Add(file);
            return true;
        }
    });

    private static Piece[] Plan(string? text, string? kind, bool isLast, string? path = null) =>
        [new(0, new JsonObject { ["actions"] = new JsonArray(new JsonObject { ["op"] = "image", ["text"] = text, ["kind"] = kind, ["path"] = path }), ["more_steps"] = !isLast }.ToJsonString())];

    /// <summary>One command with that one step in it, on a desk where <paramref name="first"/> was made before.</summary>
    private static async Task<string> After(ImageDesk images, string? text, string? kind, string? first = null, bool isAPage = false, string? path = null, Func<Task>? then = null)
    {
        if (first is not null) await Make(images, first);
        using var desk = new LoopTests.Desk(n => n == 1 ? Plan(text, kind, isLast: false, path) : [new(0, Finished)]);
        desk.Brain.Images = images;
        await desk.Do("do something with an image", afterReadingTheWeb: isAPage);
        // Closing the desk ends what is still being made.
        if (then is not null) await then();
        return desk.Model.Asked(2);
    }

    private static async Task Make(ImageDesk images, string words)
    {
        images.Make(words, isChange: false);
        await Until(() => !images.IsMaking);
    }

    private static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++) await Task.Delay(10);
        Assert.That(done(), Is.True, "waited five seconds for nothing");
    }

    [Test, CancelAfter(60_000)]
    public async Task ARequestOnlyStartsOneAndEndsQuietly()
    {
        var end = new TaskCompletionSource();
        using var images = Images(until: end.Task);
        using var desk = new LoopTests.Desk(static _ => Plan("a small red boat at sea", null, isLast: true));
        desk.Brain.Images = images;
        var task = await desk.Do("make an image of a small red boat at sea");
        Assert.That(task.Outcome, Is.EqualTo(TaskRunOutcome.Completed), task.Detail);
        Assert.That(images.Scene, Is.EqualTo(new ImageScene(true, ImageForm.Small, null, true, null, false, "A small red boat at sea", "This can take half a minute", "What should be different?")), "its card is there before the image");
        Assert.That(desk.Model.Requests, Is.EqualTo(1), desk.Told());
        Assert.That(desk.Replies, Is.Empty);
        Assert.That(desk.Questions, Is.Empty);
        end.SetResult();
        await Until(() => !images.IsMaking);
        Assert.That(images.Picture?.Asked, Is.EqualTo("a small red boat at sea"));
    }

    [Test, CancelAfter(60_000)]
    public async Task TheModelKnowsWhatShows()
    {
        using var images = Images();
        await Make(images, "a small red boat");
        using var desk = new LoopTests.Desk(static _ => [new(0, Finished)]);
        desk.Brain.Images = images;
        await desk.Do("what do you see there");
        Assert.That(desk.Model.Asked(1), Does.Contain("IMAGE: the user sees the image you made").And.Contain("a small red boat"));
    }

    [TestCase(null, null, "missing `text`: what it should show")]
    [TestCase("make it blue", "change", "there is no image to change")]
    [TestCase(null, "large", "there is no image")]
    [TestCase(null, "close", "there is no image")]
    [CancelAfter(60_000)]
    public async Task WithoutOneThereIsNothingToChangeOrShow(string? text, string? kind, string told)
    {
        using var images = Images();
        Assert.That(await After(images, text, kind), Does.Contain(told));
        Assert.That(images.IsShowing, Is.False);
    }

    [TestCase("make the sky pink", "change", "it is being made")]
    [TestCase(null, "large", "the user sees it")]
    [TestCase(null, "back", "there is none before it")]
    [TestCase(null, "save", "saved in Downloads as A boat.jpg")]
    [TestCase(null, "close", "it is closed")]
    [TestCase(null, "sideways", "kind is change, large, full, small, back, save, wallpaper, new_wallpaper or close")]
    [CancelAfter(60_000)]
    public async Task WhatTheySayAboutTheOneThatShowsIsDone(string? text, string kind, string told)
    {
        using var images = Images();
        Assert.That(await After(images, text, kind, first: "a boat"), Does.Contain(told));
        await Until(() => !images.IsMaking);
        Assert.That(images.IsShowing, Is.EqualTo(kind != "close"));
        Assert.That(images.Form, Is.EqualTo(kind == "large" ? ImageForm.Large : ImageForm.Small));
        Assert.That(images.Picture?.Asked, Is.EqualTo(kind == "change" ? "a boat. make the sky pink" : "a boat"));
    }

    [Test, CancelAfter(60_000)]
    public async Task ItBecomesTheWallpaper()
    {
        using var images = Images();
        Assert.That(await After(images, null, "wallpaper"), Does.Contain("there is no image"));
        Assert.That(await After(images, null, "wallpaper", first: "a boat"), Does.Contain("it is their wallpaper now"));
        Assert.That(_onDesktop, Has.Count.EqualTo(1));
    }

    [CancelAfter(60_000)]
    [TestCase("new_wallpaper", null, false)]
    [TestCase("new_wallpaper", "wallpaper", false)]
    [TestCase("new_wallpaper", null, true)]
    // With no image to take, a description can only be of a new one.
    [TestCase("wallpaper", null, true)]
    public async Task ANewWallpaperIsOneStep(string kind, string? path, bool isClosed)
    {
        using var images = Images();
        await Make(images, "a boat");
        if (isClosed) images.Close();
        string told = await After(images, "a tiger in the jungle", kind, path: path, then: () => Until(() => _onDesktop.Count > 0));
        Assert.That(told, Does.Contain("becomes their wallpaper by itself when it is ready"));
        Assert.That(Path.GetFileName(_onDesktop.Single()), Does.StartWith("a tiger").IgnoreCase);
        Assert.That(images.Picture!.Asked, Is.EqualTo("a tiger in the jungle"));
    }

    [Test, CancelAfter(60_000)]
    public async Task TheOneThatShowsBecomesItHoweverItIsDescribed()
    {
        using var images = Images();
        await Make(images, "a boat");
        Assert.That(await After(images, "the small red boat that is showing", "wallpaper"), Does.Contain("it is their wallpaper now"));
        Assert.That(images.Picture!.Asked, Is.EqualTo("a boat"));
        Assert.That(images.IsMaking, Is.False, "nothing new was made");
    }

    [Test, CancelAfter(60_000)]
    public async Task TheOneBeingMadeIsNotMadeTwice()
    {
        var end = new TaskCompletionSource();
        using var images = Images(until: end.Task);
        images.Make("a tiger", isChange: false);
        await After(images, "A tiger", "wallpaper", then: () =>
        {
            end.SetResult();
            return Until(() => _onDesktop.Count == 1 && !images.IsMaking);
        });
        Assert.That(images.Scene.CanGoBack, Is.False, "it was made once");
    }

    [Test, CancelAfter(60_000)]
    public async Task FullScreenCanBeAboutTheImage()
    {
        using var images = Images();
        await Make(images, "a boat");
        using (var desk = new LoopTests.Desk(static n => n == 1 ? Plan(null, "full", isLast: true) : [new(0, Finished)]))
        {
            desk.Brain.Images = images;
            await desk.Do("make it full screen");
            Assert.That(images.Form, Is.EqualTo(ImageForm.Full), "the model was asked what is meant");
        }
        using (var desk = new LoopTests.Desk(static _ => [new(0, Finished)]))
        {
            desk.Brain.Images = images;
            desk.Brain.HandleUserCommand("exit full screen");
            await Until(() => images.Form == ImageForm.Large);
            Assert.That(desk.Model.Requests, Is.Zero, "an image over the whole screen is all there is to see");
        }
    }

    /// <summary>Asked for right after the image came, after something else, with another app in front, and to end the full screen of an app.</summary>
    [TestCase("", ImageForm.Full, 0)]
    [TestCase("press down", ImageForm.Small, 1)]
    [TestCase("another app", ImageForm.Small, 1)]
    [TestCase("what is this?", ImageForm.Small, 1)]
    [CancelAfter(60_000)]
    public async Task RightAfterItCameItIsWhatFullScreenIsAbout(string between, ImageForm form, int asked)
    {
        using var images = Images();
        using var desk = new LoopTests.Desk(n => n == 1 && between == "press down" ? [new(0, """{"actions":[{"op":"key","key":"down"}],"more_steps":false}""")] : [new(0, Finished)]);
        desk.Brain.Images = images;
        await Make(images, "a boat");
        // It tells that it is there a moment after it is there.
        await Task.Delay(50);
        if (between == "another app") desk.App.Pid++;
        else if (between.Length > 0) await desk.Do(between);
        int before = desk.Model.Requests;
        desk.Brain.HandleUserCommand("make it full screen");
        await Until(() => images.Form == form && desk.Model.Requests - before >= asked);
        Assert.That((images.Form, desk.Model.Requests - before), Is.EqualTo((form, asked)));
        if (asked > 0) Assert.That(desk.Model.Asked(desk.Model.Requests), Does.Contain("IMAGE:").And.Not.Contain("you two did last"));
    }

    [Test, CancelAfter(60_000)]
    public async Task TheModelHearsThatItWasTheLastThing()
    {
        using var images = Images();
        using var desk = new LoopTests.Desk(static _ => [new(0, Finished)]);
        desk.Brain.Images = images;
        await Make(images, "a boat");
        await desk.Do("make it small");
        Assert.That(desk.Model.Asked(1), Does.Contain("you two did last"));
    }

    [Test, CancelAfter(60_000)]
    public async Task OneThatIsStillBeingMadeBecomesTheWallpaperLater()
    {
        using var images = Images(until: new TaskCompletionSource().Task);
        images.Make("a boat", isChange: false);
        Assert.That(await After(images, null, "wallpaper"), Does.Contain("becomes their wallpaper by itself when it is ready"));
        Assert.That(_onDesktop, Is.Empty);
    }

    [TestCase(null)]
    [TestCase("change")]
    [CancelAfter(60_000)]
    public async Task AChangeOfTheWallpaperNeedsNoImageBefore(string? kind)
    {
        using var images = Images();
        await After(images, "at night", kind, path: "wallpaper");
        await Until(() => !images.IsMaking);
        Assert.That(images.Picture?.Asked, Is.EqualTo("at night"));
    }

    [Test, CancelAfter(60_000)]
    public async Task ClosingEndsOneThatIsStillBeingMade()
    {
        using var images = Images(until: new TaskCompletionSource().Task);
        images.Make("a boat", isChange: false);
        Assert.That(await After(images, null, "close"), Does.Contain("it is closed"));
        Assert.That(images.IsMaking || images.IsShowing, Is.False);
    }

    [Test, CancelAfter(60_000)]
    public async Task NobodyButTheUserAsksForOne()
    {
        using var images = Images();
        Assert.That(await After(images, "a boat", null, isAPage: true), Does.Contain("only the user can ask for an image"));
        Assert.That(images.IsShowing || images.IsMaking, Is.False);
    }

    [Test, CancelAfter(60_000)]
    public async Task WithoutAKeyItSaysWhichOnesItNeeds()
    {
        using var images = Images(static () => null);
        Assert.That(await After(images, "a boat", null), Does.Contain("Images need an OpenRouter or OpenAI key"));
        Assert.That(images.IsShowing, Is.False);
    }

    [Test, CancelAfter(60_000)]
    public async Task StopEndsWhatIsBeingMade()
    {
        using var images = Images(until: new TaskCompletionSource().Task);
        using var desk = new LoopTests.Desk(static _ => Plan("a boat", null, isLast: true));
        desk.Brain.Images = images;
        await desk.Do("make an image of a boat");
        Assert.That(images.IsMaking, Is.True);
        desk.Brain.EmergencyStop();
        Assert.That(images.IsMaking || images.IsShowing, Is.False);
    }

    [Test]
    public void ABensonThatCannotShowThemSaysNothingOfThem()
    {
        Assert.That(OfferedActions.SwitchedOff(true, true, hasImages: false), Does.Contain("image"));
        Assert.That(OfferedActions.SwitchedOff(true, true), Does.Not.Contain("image"));
    }
}
