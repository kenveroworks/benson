using System.Text;
using System.Text.Json.Nodes;
using Benson.Core.Images;
using Benson.Core.Models;
using Benson.Core.Networking;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Images: what goes out for one, what comes back, and what the user sees and keeps of it. Nothing here reaches an AI. The same as on the Mac (ImageTests.swift).</summary>
public class ImageDeskTests
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8, 9];
    private string _folder = string.Empty;

    [SetUp] public void MakeFolder() => _folder = Directory.CreateTempSubdirectory("benson-images-").FullName;
    [TearDown] public void DeleteFolder() => Directory.Delete(_folder, recursive: true);

    private sealed class Sent
    {
        public List<string> Prompts { get; } = [];
        public List<ImageData?> Before { get; } = [];
        public Exception? Fails { get; set; }
        /// <summary>Nothing comes back before this has come to its end.</summary>
        public Task Until { get; set; } = Task.CompletedTask;
        /// <summary>The one they have now.</summary>
        public byte[]? Wallpaper { get; set; }
        public List<string> OnDesktop { get; } = [];
        public bool RefusesWallpapers { get; set; }
    }

    private ImageDesk Desk(Sent? sent = null, int minutes = 240, Func<DateTime>? now = null, Func<ImageModel>? model = null)
    {
        sent ??= new Sent();
        return new ImageDesk(new ImageDesk.Means
        {
            Model = model ?? (static () => ImageModels.All[0]),
            Send = async (prompt, before, _, _) =>
            {
                sent.Prompts.Add(prompt);
                sent.Before.Add(before);
                var (number, fails) = (sent.Prompts.Count, sent.Fails);
                await sent.Until;
                return fails is null ? new ImageData(Jpeg, ImageKind.Jpeg, $"{{\"data\":\"{number}\"}}") : throw fails;
            },
            KeptMinutes = () => minutes,
            Folder = Path.Combine(_folder, "Images"),
            Downloads = Path.Combine(_folder, "Downloads"),
            Wallpapers = Path.Combine(_folder, "Wallpapers"),
            Wallpaper = _ => Task.FromResult(sent.Wallpaper),
            PutOnDesktop = file =>
            {
                if (sent.RefusesWallpapers) return false;
                sent.OnDesktop.Add(file);
                return true;
            },
            Now = now ?? (static () => DateTime.UtcNow)
        });
    }

    private static async Task Settle(ImageDesk desk)
    {
        for (int i = 0; i < 500 && desk.IsMaking; i++) await Task.Delay(10);
        Assert.That(desk.IsMaking, Is.False);
    }

    private string[] Files(string name) => Directory.Exists(Path.Combine(_folder, name)) ? [.. Directory.GetFiles(Path.Combine(_folder, name)).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)] : [];

    // ---------------- what goes out ----------------

    [TestCase("", false, true, true, "google/gemini-nano-banana-3")]
    [TestCase(null, true, true, true, "gpt-image-2.6-flare")]
    [TestCase("", false, false, true, "gpt-image-2.6-flare")]
    [TestCase("", true, true, false, "google/gemini-nano-banana-3")]
    [TestCase("gpt-image-2.6-sunburst", false, true, true, "gpt-image-2.6-sunburst")]
    [TestCase("gpt-image-2.6-sunburst", false, true, false, "google/gemini-nano-banana-3")]
    [TestCase("", false, false, false, null)]
    public void TheModelIsTheOneWhoseKeyIsThere(string? picked, bool prefersOpenAI, bool openRouter, bool openAI, string? expected) =>
        Assert.That(ImageModels.InUse(picked, prefersOpenAI, openRouter, openAI)?.Id, Is.EqualTo(expected));

    private static void IsSame(JsonNode body, string expected) => Assert.That(JsonNode.DeepEquals(body, JsonNode.Parse(expected)), Is.True, body.ToJsonString());

    [Test]
    public async Task OpenRouterGetsTheWordsAndMayKeepNothing()
    {
        using var request = new ImageRequest(ImageModels.All[0], "k", "a red boat").Request();
        Assert.That(request.RequestUri?.AbsoluteUri, Is.EqualTo("https://openrouter.ai/api/v1/images"));
        Assert.That(request.Headers.GetValues("Authorization"), Is.EqualTo(new[] { "Bearer k" }));
        IsSame(JsonNode.Parse(await request.Content!.ReadAsStringAsync())!, """{"model":"google/gemini-nano-banana-3","prompt":"a red boat","resolution":"2K","provider":{"zdr":true,"data_collection":"deny"}}""");
    }

    [Test]
    public void AChangeTakesTheImageAndWhatItsMakerGaveWithIt()
    {
        string address = $"data:image/jpeg;base64,{Convert.ToBase64String(Jpeg)}";
        var body = new ImageRequest(ImageModels.All[0], "k", "make it blue", new(Jpeg, ImageKind.Jpeg, """{"format":"google-gemini-v1","data":"abc"}""")).Body();
        IsSame(body["input_references"]!, $$$"""[{"type":"image_url","image_url":{"url":"{{{address}}}"}}]""");
        IsSame(body["image_edit_details"]!, """[{"format":"google-gemini-v1","data":"abc"}]""");

        var other = new ImageRequest(ImageModels.All[2], "k", "make it blue", new(Jpeg, ImageKind.Jpeg, "state"));
        Assert.That(other.Address.AbsoluteUri, Is.EqualTo("https://api.openai.com/v1/images/edits"));
        IsSame(other.Body(), $$$"""{"model":"gpt-image-2.6-flare","prompt":"make it blue","size":"auto","quality":"medium","output_format":"jpeg","store":false,"images":[{"image_url":"{{{address}}}"}],"encrypted_edit_state":"state"}""");
        Assert.That((other with { Before = null }).Address.AbsoluteUri, Is.EqualTo("https://api.openai.com/v1/images/generations"));
    }

    [TestCase("", "2K", "medium")]
    [TestCase("fast", "1K", "low")]
    [TestCase("best", "4K", "high")]
    [TestCase("ultra", "2K", "medium")]
    public void TheQualityGoesOutInTheWordsOfWhoeverMakesIt(string picked, string resolution, string rendering)
    {
        string? Sent(int model, string name) => (string?)new ImageRequest(ImageModels.All[model], "k", "a boat", Quality: ImageQuality.Of(picked)).Body()[name];
        Assert.That(Sent(0, "resolution"), Is.EqualTo(resolution));
        Assert.That(Sent(1, "resolution"), Is.Null, "this one can't be told");
        Assert.That(Sent(2, "quality"), Is.EqualTo(rendering));
    }

    // ---------------- what comes back ----------------

    [Test]
    public void TheAnswerIsReadWithItsPrice()
    {
        string text = Convert.ToBase64String(Jpeg);
        var router = ImageRequest.ReplyIn($$$"""{"created":1,"data":[{"b64_json":"{{{text}}}","media_type":"image/png","image_edit_details":[{"data":"abc"}]}],"usage":{"prompt_tokens":12,"completion_tokens":1680,"cost":0.05}}""", ImageModels.All[0])!;
        Assert.That(router.Picture.Bytes, Is.EqualTo(Jpeg));
        Assert.That(router.Picture.Kind, Is.EqualTo(ImageKind.Jpeg), "what it is stands in its first bytes");
        Assert.That(router.Picture.Memory, Is.EqualTo("""{"data":"abc"}"""));
        Assert.That(router.Usage, Is.EqualTo(new LLMTokenUsage(InputTokens: 12, OutputTokens: 1_680, EstimatedUsd: 0.05)));
        var openAI = ImageRequest.ReplyIn($$$"""{"data":[{"b64_json":"{{{text}}}"}],"usage":{"input_tokens":1000,"input_tokens_details":{"text_tokens":200,"image_tokens":800},"output_tokens":2000}}""", ImageModels.All[2])!;
        Assert.That(openAI.Picture.Memory, Is.Null);
        Assert.That(openAI.Usage.EstimatedUsd, Is.EqualTo((200 * 5 + 800 * 8 + 2_000 * 30) / 1_000_000.0).Within(0.000_001));
    }

    [Test]
    public void WhatIsNoImageIsNotTaken()
    {
        string page = Convert.ToBase64String(Encoding.UTF8.GetBytes("<html></html>"));
        foreach (string answer in new[] { "", "{}", "[]", "null", """{"data":[]}""", """{"data":[null]}""", """{"data":[{"b64_json":"%%"}]}""", $$$"""{"data":[{"b64_json":"{{{page}}}"}]}""" })
            Assert.That(ImageRequest.ReplyIn(answer, ImageModels.All[0]), Is.Null, answer);
        Assert.That(ImageData.KindOf([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0]), Is.EqualTo(ImageKind.Png));
        Assert.That(ImageData.KindOf("RIFF1234WEBPVP8 "u8), Is.EqualTo(ImageKind.Webp));
        Assert.That(ImageData.KindOf("RIFF1234WAVE"u8), Is.Null);
    }

    [TestCase(400, """{"error":{"code":"moderation_blocked"}}""", "The AI turned this one down. Say it in other words.")]
    [TestCase(402, "", "Your AI account has no credit left.")]
    [TestCase(429, "insufficient_quota", "Your AI account has no credit left.")]
    [TestCase(429, "", "Your AI is busy. Try again in a moment.")]
    [TestCase(401, "", "Your AI provider turned the key down.")]
    [TestCase(403, "Your organization must be verified to use the model", "OpenAI makes images only for organizations it has verified. You can do that in your OpenAI account.")]
    [TestCase(502, "", "Your AI did not answer. Try again.")]
    public void WhatWentWrongIsSaidInPlainWords(int status, string body, string expected) =>
        Assert.That(ImageRequest.Explain(LLMClientException.HttpError(status, body)), Is.EqualTo(expected));

    [Test]
    public void ALongWaitAndAMissingKeyAreSaidToo()
    {
        Assert.That(ImageRequest.Explain(new TimeoutException()), Is.EqualTo("The image took too long. Try again."));
        Assert.That(ImageRequest.Explain(new ImageException(ImageProblem.NoKey)), Does.Contain("OpenRouter or OpenAI key"));
    }

    // ---------------- the desk ----------------

    [Test]
    public async Task AnImageShowsAsSoonAsItIsThere()
    {
        var wait = new TaskCompletionSource();
        using var desk = Desk(new Sent { Until = wait.Task });
        desk.Make("a small red boat, at sea", isChange: false);
        Assert.That(desk.Scene, Is.EqualTo(new ImageScene(true, ImageForm.Small, null, true, null, false, "A small red boat, at sea", "This can take half a minute", "What should be different?")), "its card is there before the image");
        Assert.That(desk.Note(), Does.Contain("still being made"));
        wait.SetResult();
        await Settle(desk);
        Assert.That(Path.GetFileName(desk.Picture!.File), Is.EqualTo("A small red boat at sea.jpg"));
        Assert.That(Files("Images"), Is.EqualTo(new[] { "A small red boat at sea.jpg" }));
        Assert.That(File.ReadAllBytes(desk.Picture.File), Is.EqualTo(Jpeg));
        Assert.That(desk.Note(), Does.Contain("a small red boat, at sea"));
        if (!OperatingSystem.IsWindows()) Assert.That(File.GetUnixFileMode(desk.Picture.File), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
    }

    [Test]
    public async Task AChangeIsMadeToTheOneThatShowsAndCanBeTakenBack()
    {
        var sent = new Sent();
        using var desk = Desk(sent);
        desk.Make("a boat", isChange: false);
        // Said while the first is still on its way.
        desk.Make("make the sky pink", isChange: true);
        await Settle(desk);
        Assert.That(sent.Prompts, Is.EqualTo(new[] { "a boat", "make the sky pink" }));
        Assert.That(sent.Before[0], Is.Null);
        Assert.That(sent.Before[1]!.Memory, Is.EqualTo("""{"data":"1"}"""));
        Assert.That(sent.Before[1]!.Bytes, Is.EqualTo(Jpeg));
        Assert.That(desk.Picture!.Asked, Is.EqualTo("a boat. make the sky pink"));
        Assert.That(Files("Images"), Is.EqualTo(new[] { "A boat 2.jpg", "A boat.jpg" }));
        Assert.That(desk.Back(), Is.True);
        Assert.That(desk.Picture!.Asked, Is.EqualTo("a boat"));
        Assert.That(desk.Back(), Is.False);
    }

    [Test]
    public async Task AnotherModelGetsOnlyTheImage()
    {
        var (sent, model) = (new Sent(), ImageModels.All[0]);
        using var desk = Desk(sent, model: () => model);
        desk.Make("a boat", isChange: false);
        await Settle(desk);
        model = ImageModels.All[2];
        desk.Make("make the sky pink", isChange: true);
        await Settle(desk);
        Assert.That(sent.Before[1], Is.Not.Null);
        Assert.That(sent.Before[1]!.Memory, Is.Null, "what the first one gave with it says nothing to this one");
    }

    [Test]
    public async Task WhatFailsLeavesTheImageAndCanBeTriedAgain()
    {
        var sent = new Sent();
        using var desk = Desk(sent);
        desk.Make("a boat", isChange: false);
        await Settle(desk);
        sent.Fails = LLMClientException.HttpError(502, "");
        desk.Change("  add a dog ");
        await Settle(desk);
        Assert.That(desk.Scene.Problem, Is.EqualTo("Your AI did not answer. Try again."));
        Assert.That(desk.Picture!.Asked, Is.EqualTo("a boat"));
        sent.Fails = null;
        desk.TryAgain();
        await Settle(desk);
        Assert.That(desk.Scene.Problem, Is.Null);
        Assert.That(desk.Picture!.Asked, Is.EqualTo("a boat. add a dog"));
    }

    [Test, CancelAfter(60_000)]
    public async Task WhatWasClosedIsNoFailure()
    {
        var told = new List<string>();
        var asked = new TaskCompletionSource();
        using var desk = new ImageDesk(new ImageDesk.Means
        {
            Model = static () => ImageModels.All[0],
            Send = async (_, _, _, stop) =>
            {
                asked.SetResult();
                await Task.Delay(Timeout.Infinite, stop);
                return new ImageData(Jpeg, ImageKind.Jpeg);
            },
            KeptMinutes = static () => 240, Folder = Path.Combine(_folder, "Images"), Downloads = _folder, Wallpapers = _folder,
            Wallpaper = static _ => Task.FromResult<byte[]?>(null), PutOnDesktop = static _ => true, Log = told.Add
        });
        desk.Make("a boat", isChange: false);
        await asked.Task;
        desk.Close();
        await Task.Delay(50);
        Assert.That(told, Is.Empty);
        Assert.That(desk.Scene.Problem, Is.Null);
    }

    [Test]
    public async Task StopEndsWhatIsBeingMade()
    {
        var wait = new TaskCompletionSource();
        var sent = new Sent { Until = wait.Task };
        using var desk = Desk(sent);
        desk.Make("a boat", isChange: false);
        while (sent.Prompts.Count == 0) await Task.Delay(5);
        desk.Stop();
        Assert.That(desk.Scene.IsShowing || desk.IsMaking, Is.False);
        wait.SetResult();
        await Task.Delay(80);
        Assert.That(desk.Picture, Is.Null);
        Assert.That(desk.Note(), Is.Null);
        Assert.That(Files("Images"), Is.Empty);
        desk.Make("a horse", isChange: false);
        await Settle(desk);
        Assert.That(desk.Picture!.Asked, Is.EqualTo("a horse"));
    }

    [Test]
    public async Task WhatWasStoppedDoesNotComeBack()
    {
        var wait = new TaskCompletionSource();
        var sent = new Sent { Until = wait.Task };
        using var desk = Desk(sent);
        desk.Make("a boat", isChange: false);
        desk.Make("a dog", isChange: false);
        while (sent.Prompts.Count == 0) await Task.Delay(5);
        desk.Close();
        desk.Make("a horse", isChange: false);
        wait.SetResult();
        await Settle(desk);
        await Task.Delay(80);
        Assert.That(sent.Prompts, Is.EqualTo(new[] { "a boat", "a horse" }), "the dog was never asked for");
        Assert.That(desk.Picture!.Asked, Is.EqualTo("a horse"));
        Assert.That(desk.Scene.CanGoBack, Is.False);
    }

    [Test]
    public async Task ANewOneDoesNotShowTheOneBefore()
    {
        var sent = new Sent();
        using var desk = Desk(sent);
        desk.Make("a boat", isChange: false);
        await Settle(desk);
        var wait = new TaskCompletionSource();
        sent.Until = wait.Task;
        desk.Change("add a dog");
        Assert.That((desk.Scene.Picture?.Asked, desk.Scene.Title), Is.EqualTo(("a boat", "Changing it")));
        wait.SetResult();
        await Settle(desk);
        sent.Fails = LLMClientException.HttpError(502, "");
        sent.Until = (wait = new TaskCompletionSource()).Task;
        desk.Make("a horse", isChange: false);
        desk.Change("make it white");
        Assert.That((desk.Scene.Picture, desk.Scene.Title, desk.Scene.IsShowing), Is.EqualTo(((ImagePicture?)null, "A horse", true)));
        wait.SetResult();
        await Settle(desk);
        Assert.That(sent.Prompts, Is.EqualTo(new[] { "a boat", "add a dog", "a horse" }), "without the horse there is nothing to make white");
        Assert.That(desk.Scene.Picture?.Asked, Is.EqualTo("a boat. add a dog"));
        Assert.That(desk.Scene.Problem, Is.Not.Null);
    }

    [Test]
    public async Task TheSizesGoUpAndDown()
    {
        using var desk = Desk();
        desk.Show(ImageForm.Large);
        Assert.That(desk.Form, Is.EqualTo(ImageForm.Small), "there is nothing to show yet");
        desk.Make("a boat", isChange: false);
        await Settle(desk);
        desk.Show(ImageForm.Full);
        foreach (var form in new[] { ImageForm.Large, ImageForm.Small })
        {
            desk.Shrink();
            Assert.That(desk.Form, Is.EqualTo(form));
        }
        desk.Shrink();
        Assert.That(desk.Scene.IsShowing, Is.False);
        desk.Show(ImageForm.Small);
        Assert.That(desk.Scene.IsShowing, Is.True, "asked for again, it comes back");
    }

    [Test]
    public async Task SavingPutsItInDownloadsOnce()
    {
        using var desk = Desk();
        Assert.That(desk.Save(), Is.Null);
        desk.Make("a boat", isChange: false);
        await Settle(desk);
        Assert.That(desk.Scene.Note, Is.EqualTo("Deleted in 4 hours unless you save it"));
        for (int i = 0; i < 2; i++) Assert.That(Path.GetFileName(desk.Save()), Is.EqualTo("A boat.jpg"));
        Assert.That(Files("Downloads"), Is.EqualTo(new[] { "A boat.jpg" }));
        Assert.That(desk.Scene.Note, Is.EqualTo("Saved to Downloads"));
        desk.Make("a boat", isChange: false);
        await Settle(desk);
        Assert.That(Path.GetFileName(desk.Save()), Is.EqualTo("A boat 2.jpg"), "it writes over nothing");
    }

    [Test]
    public async Task OldOnesAreDeletedButNotTheOneThatShows()
    {
        var now = DateTime.UtcNow;
        using var desk = Desk(minutes: 5, now: () => now);
        foreach (string words in new[] { "a boat", "a horse" })
        {
            desk.Make(words, isChange: false);
            await Settle(desk);
        }
        Assert.That(Files("Images"), Has.Length.EqualTo(2));
        now += TimeSpan.FromMinutes(6);
        desk.DeleteOld();
        Assert.That(Files("Images"), Is.EqualTo(new[] { "A horse.jpg" }));
        Assert.That(desk.Scene.CanGoBack, Is.False);
        desk.Close();
        Assert.That(Files("Images"), Is.Empty);
        Assert.That(desk.Picture, Is.Null);
    }

    [Test]
    public async Task TheyStayWhenTheUserWantsThat()
    {
        using var desk = Desk(minutes: 0, now: static () => DateTime.UtcNow.AddDays(400));
        desk.Make("a boat", isChange: false);
        await Settle(desk);
        desk.Close();
        Assert.That(Files("Images"), Is.EqualTo(new[] { "A boat.jpg" }));
        Assert.That(ImageKeeping.Note(0), Is.EqualTo("Kept until you delete it"));
        Assert.That(ImageKeeping.Note(5), Is.EqualTo("Deleted in 5 minutes unless you save it"));
    }

    // ---------------- the wallpaper ----------------

    [Test]
    public async Task OneOfThemBecomesTheWallpaper()
    {
        var sent = new Sent();
        using var desk = Desk(sent, minutes: 5);
        Assert.That(desk.MakeWallpaper(), Is.EqualTo(ImageDesk.Wallpaper.NoImage));
        desk.Make("a boat", isChange: false);
        await Settle(desk);
        Assert.That(desk.MakeWallpaper(), Is.EqualTo(ImageDesk.Wallpaper.Done));
        Assert.That(sent.OnDesktop, Is.EqualTo(new[] { Path.Combine(_folder, "Wallpapers", "A boat.jpg") }));
        Assert.That(File.ReadAllBytes(sent.OnDesktop[0]), Is.EqualTo(Jpeg));
        // The desktop shows the file itself, so it stays when the image goes.
        desk.Close();
        Assert.That(Files("Wallpapers"), Is.EqualTo(new[] { "A boat.jpg" }));
    }

    [Test]
    public async Task OneThatIsStillBeingMadeBecomesItWhenItIsReady()
    {
        var end = new TaskCompletionSource();
        var sent = new Sent { Until = end.Task };
        using var desk = Desk(sent);
        desk.Make("a boat", isChange: false);
        Assert.That(desk.MakeWallpaper(), Is.EqualTo(ImageDesk.Wallpaper.WhenReady));
        Assert.That(sent.OnDesktop, Is.Empty);
        end.SetResult();
        await Settle(desk);
        for (int i = 0; i < 200 && sent.OnDesktop.Count == 0; i++) await Task.Delay(10);
        Assert.That(sent.OnDesktop, Has.Count.EqualTo(1));
        // Only that one.
        desk.Make("a horse", isChange: false);
        await Settle(desk);
        await Task.Delay(50);
        Assert.That(sent.OnDesktop, Has.Count.EqualTo(1));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task OneThatFailedOrWasStoppedNeverBecomesIt(bool fails)
    {
        var end = new TaskCompletionSource();
        var sent = new Sent { Until = end.Task, Fails = fails ? new ImageException(ImageProblem.NoPicture) : null };
        using var desk = Desk(sent);
        desk.Make("a boat", isChange: false);
        Assert.That(desk.MakeWallpaper(), Is.EqualTo(ImageDesk.Wallpaper.WhenReady));
        if (!fails) desk.Stop();
        end.SetResult();
        await Settle(desk);
        (sent.Fails, sent.Until) = (null, Task.CompletedTask);
        desk.Make("a horse", isChange: false);
        await Settle(desk);
        await Task.Delay(50);
        Assert.That(sent.OnDesktop, Is.Empty);
    }

    [Test]
    public async Task ASystemThatRefusesItLeavesNothingBehind()
    {
        var sent = new Sent { RefusesWallpapers = true };
        using var desk = Desk(sent);
        desk.Make("a boat", isChange: false);
        await Settle(desk);
        Assert.That(desk.MakeWallpaper(), Is.EqualTo(ImageDesk.Wallpaper.Refused));
        Assert.That(Files("Wallpapers"), Is.Empty);
    }

    [Test]
    public async Task OnlyTheLastTenAreKept()
    {
        using var desk = Desk();
        desk.Make("a boat", isChange: false);
        await Settle(desk);
        for (int i = 0; i < 13; i++) Assert.That(desk.MakeWallpaper(), Is.EqualTo(ImageDesk.Wallpaper.Done));
        Assert.That(Files("Wallpapers"), Has.Length.EqualTo(10));
    }

    [Test]
    public async Task OneCanStartFromTheWallpaperTheyHave()
    {
        var sent = new Sent { Wallpaper = [.. Jpeg, 42] };
        using var desk = Desk(sent);
        desk.Make("a boat", isChange: false);
        await Settle(desk);
        desk.Make("at night", isChange: true, fromWallpaper: true);
        await Settle(desk);
        // From the wallpaper, and not from the image that shows.
        Assert.That(sent.Before[1]?.Bytes, Is.EqualTo(sent.Wallpaper));
        Assert.That(sent.Prompts[1], Is.EqualTo("Change this picture and keep everything else in it as it is: at night"));
        Assert.That(desk.Picture?.Asked, Is.EqualTo("at night"));
    }

    [Test]
    public async Task AWallpaperThatCannotBeReadIsSaidAndTriedAgain()
    {
        var sent = new Sent();
        using var desk = Desk(sent);
        desk.Make("at night", isChange: false, fromWallpaper: true);
        await Settle(desk);
        Assert.That(desk.Scene.Problem, Is.EqualTo("Your wallpaper could not be read. Say what it should show instead."));
        Assert.That(sent.Prompts, Is.Empty);
        sent.Wallpaper = Jpeg;
        desk.TryAgain();
        await Settle(desk);
        Assert.That(sent.Before.Single()?.Bytes, Is.EqualTo(Jpeg));
        Assert.That(desk.Scene.Problem, Is.Null);
    }

    [Test]
    public void TheModelOnlyHearsOfTheWallpaperWhenTheUserSpeaksOfIt()
    {
        using var desk = Desk();
        Assert.That(desk.WallpaperNote("make my Wallpaper darker"), Does.StartWith("WALLPAPER: ").And.Contain("`path` `wallpaper`"));
        Assert.That(desk.WallpaperNote("put it on my desktop"), Is.Not.Null);
        Assert.That(desk.WallpaperNote("make an image of a boat"), Is.Null);
    }

    [TestCase("a cat / dog: \"friends\"?", "A cat dog friends")]
    [TestCase("../../x", "X")]
    [TestCase("???", "Image")]
    [TestCase("con", "Image con")]
    public void AFileNameIsReadable(string asked, string expected) => Assert.That(ImageDesk.NameFor(asked), Is.EqualTo(expected));

    [Test]
    public void AFileNameIsShort() => Assert.That(ImageDesk.NameFor(string.Concat(Enumerable.Repeat("mountain ", 40))), Has.Length.LessThanOrEqualTo(48));
}
