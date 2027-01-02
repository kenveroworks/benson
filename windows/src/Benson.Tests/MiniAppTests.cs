using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Benson.Core.Audio;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// The small apps that the user's AI writes for them. The Mac has the same tests (MiniAppTests), in a real web view. Here the
/// windows are scripted ones. Whether a web view keeps an app in is tried where there is one, with the page of
/// <see cref="MiniAppSealTrial"/>.
/// </summary>
[TestFixture]
[Parallelizable(ParallelScope.Children)]
[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public sealed class MiniAppTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"benson-mini-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private MiniAppStore Store() => new(_folder);
    private MiniAppWindows Windows(MiniAppStore? store = null, ScriptedScreens? screens = null, Func<Task<bool>>? trial = null) => new(store ?? Store(), screens ?? new ScriptedScreens(), trial);
    private static MiniApp App(string name, string? html = null, string? saved = null) => new(Guid.NewGuid(), name, html ?? Page(), saved);

    private static string Page(string title = "Tip Calculator", string size = "300x330", string body = "<p>hello</p>") =>
        $"<!doctype html><html><head><title>{title}</title><meta name=\"size\" content=\"{size}\"></head><body>{body}</body></html>";

    // ---------------- what the AI wrote ----------------

    [Test]
    public void ThePageIsFoundInWhatTheAIWrote()
    {
        var app = MiniApp.Read($"Sure!\n```html\n{Page()}\n```\nEnjoy.", wasCutOff: false, name: null);
        Assert.That((app.Name, app.Width, app.Height), Is.EqualTo(("Tip Calculator", 300, 330)));
        Assert.That(app.Html, Does.StartWith("<!doctype").And.EndsWith("</html>"));
        Assert.That(MiniApp.Read(Page(), false, "tip splitter").Name, Is.EqualTo("Tip splitter"), "the user's name for it wins");
        var odd = MiniApp.Read(Page("", "9000x20"), false, " ");
        Assert.That((odd.Name, odd.Width, odd.Height), Is.EqualTo(("Mini app", 900, 140)));
        foreach (var (reply, cutOff, problem) in ((string, bool, MiniAppProblem)[])[("I can't do that.", false, MiniAppProblem.NoPage), (Page(), true, MiniAppProblem.CutOff), ("<!doctype html><p>half", false, MiniAppProblem.CutOff),
                     (Page(body: new string('x', MiniApp.MaxPageBytes)), false, MiniAppProblem.TooBig)])
            Assert.That(Assert.Throws<MiniAppException>(() => MiniApp.Read(reply, cutOff, null))!.Problem, Is.EqualTo(problem));
    }

    [Test]
    public async Task APageThatDoesNotRunGoesBackWithItsError()
    {
        List<string> asked = [];
        Queue<SideRequest.Reply> answers = [];
        async Task<string> Write(params string?[] slips)
        {
            asked.Clear();
            Queue<string?> left = new(slips);
            var app = await MiniAppWriter.WriteAsync("a timer", null, "timer", new(SideRequest.Api.Messages, "m", "k"),
                request => { asked.Add(request.Text); return Task.FromResult(answers.Dequeue()); }, _ => Task.FromResult(left.Count > 0 ? left.Dequeue() : null));
            return app.Html;
        }
        static SideRequest.Reply Says(string body) => new(Page(body: body));

        answers = new([Says("one")]);
        Assert.That(await Write((string?)null), Does.Contain("one"));
        Assert.That(asked, Is.EqualTo(new[] { "a timer" }));

        answers = new([Says("one"), Says("two")]);
        Assert.That(await Write("Can't find variable: letI (line 3)", null), Does.Contain("two"));
        Assert.That(asked[1], Does.Contain("letI (line 3)").And.Contain("a timer").And.Contain("one"));

        answers = new([Says("try 1"), Says("try 2"), Says("try 3")]);
        Assert.ThrowsAsync<MiniAppException>(() => Write("a", "b", MiniAppWindows.Endless), "one that never ends is not shown");

        answers = new([Says("try 1"), Says("try 2"), Says("try 3")]);
        Assert.That(await Write("a", "b", "c"), Does.Contain("try 3"), "after two times it is shown as it is");

        answers = new([Says("one"), new("Sorry.")]);
        Assert.That(await Write("a"), Does.Contain("one"), "an answer without a page mends nothing");

        answers = new([new("<!doctype html><p>", WasCutOff: true), Says("short")]);
        Assert.That(await Write((string?)null), Does.Contain("short"));
        Assert.That(asked[1], Does.EndWith(MiniAppWriter.TooLong));
        answers = new([new("<!doctype html><p>", WasCutOff: true), new("<!doctype html><p>", WasCutOff: true)]);
        Assert.That(async () => await Write((string?)null), Throws.TypeOf<MiniAppException>());
    }

    [Test]
    public void EachProviderIsAskedInItsOwnWay()
    {
        static JsonObject Sent(SideRequest.Api api, string address) => MiniAppWriter.Request("a timer", null, new(api, "m", "k")).Body(new Uri(address));
        var claude = Sent(SideRequest.Api.Messages, "https://api.anthropic.com/v1/messages");
        Assert.That((string?)claude["system"], Is.EqualTo(MiniAppWriter.Instructions));
        Assert.That((int?)claude["max_tokens"], Is.EqualTo(32_000), "a page is long");
        Assert.That(claude.ContainsKey("temperature"), Is.False);
        Assert.That((string?)claude["messages"]![0]!["content"], Is.EqualTo("a timer"));
        var openAI = Sent(SideRequest.Api.Responses, "https://api.openai.com/v1/responses");
        Assert.That((bool?)openAI["store"], Is.False);
        Assert.That((int?)openAI["max_output_tokens"], Is.EqualTo(32_000));
        Assert.That(Sent(SideRequest.Api.Chat, "http://localhost:11434/v1/chat/completions").ContainsKey("provider"), Is.False);
        // 28 of 48 apps never got done on 31 December: the model had thought until there was no room left to write in.
        JsonObject quick = MiniAppWriter.Request("chess", null, new(SideRequest.Api.Chat, OpenRouterCatalog.DefaultModel, "k", OpenRouterCatalog.BaseUrl)).Body(new Uri("https://openrouter.ai/api/v1/chat/completions"));
        Assert.That((string?)quick["reasoning"]!["effort"], Is.EqualTo("none"));
        Assert.That(((double?)quick["temperature"], (int?)quick["max_tokens"]), Is.EqualTo(((double?)0.2, (int?)32_000)));
        JsonObject other = MiniAppWriter.Request("chess", null, new(SideRequest.Api.Chat, "some/model", "k", OpenRouterCatalog.BaseUrl)).Body(new Uri("https://openrouter.ai/api/v1/chat/completions"));
        Assert.That((other.ContainsKey("temperature"), (string?)other["reasoning_effort"]), Is.EqualTo((false, "low")), "not every model takes it");
        Assert.That((string?)MiniAppWriter.Request("make it red", App("Timer", "<html>now</html>"), new(SideRequest.Api.Chat, "m", "k")).Text, Does.Contain("make it red").And.EndsWith("<html>now</html>"));
    }

    [Test]
    public void EachProvidersAnswerIsRead()
    {
        static SideRequest.Reply Read(SideRequest.Api api, string json) => new SideRequest(new(api, "m", "k"), "", "", []).ReplyIn(json, new Uri("https://example.com"));
        var claude = Read(SideRequest.Api.Messages, """{"content":[{"type":"thinking","thinking":"no"},{"type":"text","text":"<p>"}],"stop_reason":"max_tokens","usage":{"input_tokens":5,"output_tokens":7}}""");
        Assert.That((claude.Text, claude.WasCutOff, claude.Usage?.OutputTokens), Is.EqualTo(("<p>", true, (int?)7)));
        var chat = Read(SideRequest.Api.Chat, """{"choices":[{"message":{"content":"<p>"},"finish_reason":"stop"}],"usage":{"prompt_tokens":5,"completion_tokens":7}}""");
        Assert.That((chat.Text, chat.WasCutOff, chat.Usage?.OutputTokens), Is.EqualTo(("<p>", false, (int?)7)));
        Assert.That(Read(SideRequest.Api.Chat, """{"choices":[{"message":{"content":"<p>"},"finish_reason":"length"}]}""").WasCutOff, Is.True);
        var openAI = Read(SideRequest.Api.Responses, """{"status":"incomplete","output":[{"type":"reasoning"},{"type":"message","content":[{"type":"output_text","text":"<p>"}]}],"usage":{"input_tokens":5,"output_tokens":7}}""");
        Assert.That((openAI.Text, openAI.WasCutOff), Is.EqualTo(("<p>", true)));
        Assert.That(Read(SideRequest.Api.Chat, "no json"), Is.EqualTo(new SideRequest.Reply("")));
    }

    // ---------------- names ----------------

    [Test]
    public void AnAppIsFoundByItsNameHoweverItIsSaid()
    {
        var store = Store();
        var windows = Windows(store);
        Assert.That(windows.Note(), Is.Null);
        Assert.That(windows.LeavingOutNames("open my tip calculator"), Is.EqualTo("open my tip calculator"));
        store.Keep(App("Tip Calculator"));
        store.Keep(App("To-do"));
        foreach (string said in (string[])["tip calculator", "my Tip Calculator", "the tip calculator app"]) Assert.That(windows.Find(said)?.Name, Is.EqualTo("Tip Calculator"), said);
        foreach (string? said in (string?[])["calculator", "tip", "", null]) Assert.That(windows.Find(said), Is.Null, said);
        Assert.That(windows.LeavingOutNames("Open my Tip Calculator, please"), Is.EqualTo("Open my please"), "nothing left that is the system's own calculator");
        Assert.That(windows.Names("open the calculator"), Is.False);
        Assert.That(windows.Note(), Is.EqualTo("MINI APPS THERE ARE: Tip Calculator, To-do"));
    }

    /// <summary>"Open calculator", heard as "cogulator", opened the Mac's own one on 26 December.</summary>
    [Test]
    public void TheUsersOwnAppComesBeforeOneOfTheSystemsWithItsName()
    {
        var store = Store();
        store.Keep(App("Calculator"));
        store.Keep(App("Habit Tracker"));
        var all = Windows(store).Named.Concat(((string[])["Calculator", "Calendar", "Notes", "Contacts"]).Select(static n => new NamedThing(n, NamePlace.Mine, new(NamedTargetKind.App, n), 1))).ToList();
        foreach (string said in (string[])["cogulator", "calculator", "calculater"])
            Assert.That(NameMatcher.Match(said, all).One?.Target, Is.EqualTo(new NamedTarget(NamedTargetKind.MiniApp, "Calculator")), said);
        Assert.That(NameMatcher.Match("habit tracer", all).One?.Target, Is.EqualTo(new NamedTarget(NamedTargetKind.MiniApp, "Habit Tracker")));
        foreach (string said in (string[])["calendar", "notes", "contacts"]) Assert.That(NameMatcher.Match(said, all).One?.Target.Kind, Is.EqualTo(NamedTargetKind.App), said);
    }

    [Test]
    public void AnAppCanBeRenamed()
    {
        var store = Store();
        var windows = Windows(store);
        var app = App("Calculator", saved: "7");
        store.Keep(app);
        windows.Rename(app.Id, "  ");
        Assert.That(store.All.Select(static a => a.Name), Is.EqualTo(new[] { "Calculator" }), "no name is no change");
        windows.Rename(app.Id, " my  sums ");
        Assert.That(Store().All.Select(static a => (a.Name, a.Saved)), Is.EqualTo(new[] { ("My sums", "7") }), "also after a restart");
        Assert.That(windows.Find("sums")?.Id, Is.EqualTo(app.Id));
        Assert.That(windows.Find("calculator"), Is.Null);
    }

    // ---------------- deleting ----------------

    /// <summary>"Delete all of your mini apps" on 26 December: there was no way to do it, so the model went for the files.</summary>
    [Test]
    public void AppsAreDeletedByNameOrAllAtOnce()
    {
        var store = Store();
        var screens = new ScriptedScreens();
        var windows = Windows(store, screens);
        foreach (string name in (string[])["Tip Calculator", "To-do", "Timer"]) store.Keep(App(name));
        windows.Show(windows.Find("timer")!);
        static string[] Names(IEnumerable<MiniApp> apps) => [.. apps.Select(static a => a.Name)];
        Assert.That(Names(windows.ToDelete("delete", "my to-do app")), Is.EqualTo(new[] { "To-do" }));
        Assert.That(Names(windows.ToDelete("delete_all", null)), Is.EqualTo(new[] { "Timer", "Tip Calculator", "To-do" }), "each once");
        foreach (var (kind, name) in ((string?, string?)[])[("delete", null), ("delete", "notes"), ("close", "To-do"), (null, "To-do")]) Assert.That(windows.ToDelete(kind, name), Is.Empty);
        windows.Delete(windows.ToDelete("delete", "to-do"));
        Assert.That(Names(Store().All), Is.EqualTo(new[] { "Timer", "Tip Calculator" }));
        windows.Delete(windows.ToDelete("delete_all", null));
        Assert.That(Store().All, Is.Empty, "also after a restart");
        Assert.That(windows.Open, Is.Empty);
        Assert.That(screens.Made[0].IsClosed, Is.True);
    }

    [Test]
    public void DeletingAKeptAppIsAskedAboutOnce()
    {
        static SafetyRisk? Risk(params string[] names) =>
            SafetyGate.EvaluateRisk(new ActionStep { Op = "mini_app", Kind = "delete_all" }, outbound: new SafetyOutboundContext { MiniAppsToDelete = names });
        Assert.That(Risk(), Is.Null, "opening, making and closing one harm nothing");
        foreach (var (risk, title, detail) in ((SafetyRisk, string, string)[])[(Risk("To-do")!, "Delete the mini app \u201CTo-do\u201D?", ""), (Risk("Timer", "To-do")!, "Delete 2 mini apps?", "Timer, To-do")])
        {
            Assert.That(risk.HardBlocked, Is.False);
            Assert.That(risk.AutoProceedSeconds, Is.Null, "it waits for an answer");
            var card = ConfirmCopy.For(new PendingConfirmation(risk.Summary, risk.Reason, risk.Preview));
            Assert.That((card.Title, card.Detail, card.Message), Is.EqualTo((title, detail, "This can\u2019t be undone.")));
        }
    }

    // ---------------- keeping ----------------

    [Test]
    public void AKeptAppIsThereAfterANewStart()
    {
        var store = Store();
        var app = App("Shopping", saved: "milk");
        Assert.That(store.Keep(app), Is.True);
        string file = Path.Combine(_folder, $"{app.Id:D}.json");
        Assert.That(File.Exists(file), Is.True);
        if (!OperatingSystem.IsWindows())
        {
            Assert.That(File.GetUnixFileMode(file), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            Assert.That(File.GetUnixFileMode(_folder), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
        }
        store.Keep(app with { Saved = "milk, eggs" });
        File.WriteAllText(Path.Combine(_folder, "x.json"), "broken");
        var again = Store();
        Assert.That(again.All.Select(static a => a.Saved), Is.EqualTo(new[] { "milk, eggs" }), "one app, and a broken file is no reason to lose it");
        Assert.That(again.All[0], Is.EqualTo(app with { Saved = "milk, eggs" }));
        again.Delete(app.Id);
        Assert.That(Store().All, Is.Empty);
        Assert.That(Directory.GetFiles(_folder).Select(Path.GetFileName), Is.EqualTo(new[] { "x.json" }), "nothing half written stays");
    }

    // ---------------- the window ----------------

    [Test]
    public async Task AnAppIsWrittenWhileEverythingElseGoesOnAndKeepsWhatItSaved()
    {
        var store = Store();
        var screens = new ScriptedScreens();
        var windows = Windows(store, screens);
        string html = Page(body: "<p id=p></p><script>p.textContent = 'last: ' + benson.saved; benson.save('seven')</script>");
        MiniApp? given = App("x");
        Assert.That(windows.Make("counter", async (before, ct) =>
        {
            given = before;
            await Task.Delay(100, ct);
            return MiniApp.Read(html, false, "counter");
        }), Is.EqualTo(MiniAppWindows.Outcome.New));
        var window = windows.Open[0];
        Assert.That(window.IsBuilding, Is.True);
        Assert.That(window.NoteTitle, Is.EqualTo("Building Counter\u2026"));
        Assert.That(windows.Make("Counter", static (_, _) => throw new MiniAppException(MiniAppProblem.NoPage)), Is.EqualTo(MiniAppWindows.Outcome.StillBuilding));
        Assert.That(windows.Note(), Is.EqualTo("MINI APPS THERE ARE: Counter (being made)"));
        await WaitAsync(() => window.App?.Saved == "seven", "the app says what to remember");
        Assert.That(given, Is.Null);
        Assert.That(store.All, Is.Empty, "nothing is kept unless the user says so");
        window.ToggleKept();
        Assert.That((store.All[0].Saved, window.KeepButton), Is.EqualTo(("seven", "Kept")));

        // A change that does not work leaves the app as it is. One that does keeps its name and what it saved.
        Assert.That(windows.Make("my counter", static (_, _) => throw new MiniAppException(MiniAppProblem.NoPage)), Is.EqualTo(MiniAppWindows.Outcome.Change));
        await WaitAsync(() => window.Problem is not null, "the failed change is over");
        Assert.That((window.App!.Html, window.StatusLine), Is.EqualTo((html, "The AI did not write an app.")));
        var id = window.App.Id;
        windows.Make("counter", (before, _) =>
        {
            given = before;
            return Task.FromResult(MiniApp.Read(Page("Other", body: "<b id=p></b><script>p.textContent = 'last: ' + benson.saved</script>"), false, "Other"));
        });
        await WaitAsync(() => screens.Made[0].Shown?.Html.Contains("<b id=p>", StringComparison.Ordinal) == true, "the change is there");
        Assert.That(given?.Html, Is.EqualTo(html));
        Assert.That(store.All.Select(static a => (a.Id, a.Name, a.Saved)), Is.EqualTo(new[] { (id, "Counter", "seven") }));
        Assert.That(store.All[0].Html, Does.Contain("<b id=p>"));
        window.Close();
        Assert.That(windows.Open, Is.Empty);
        Assert.That(store.All, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task WhatAKeptAppSavesIsWrittenAtTheLatestWhenItCloses()
    {
        var store = Store();
        var windows = Windows(store);
        var app = App("Shopping");
        store.Keep(app);
        windows.Show(app);
        var window = windows.Open[0];
        window.Save("milk");
        window.Save("milk, eggs");
        window.Save(new string('x', MiniApp.MaxSavedBytes + 1));
        Assert.That(store.All[0].Saved, Is.Null, "not at every key");
        window.HasClosed();
        Assert.That(Store().All[0].Saved, Is.EqualTo("milk, eggs"));
        window.Save("late");
        await Task.Delay(700);
        Assert.That(Store().All[0].Saved, Is.EqualTo("milk, eggs"));
        // Deleted in Settings while it is open, it does not come back.
        windows.Show(store.All[0]);
        windows.Open[0].Save("bread");
        store.Delete(app.Id);
        await WaitAsync(() => !windows.Open[0].IsKept, "it knows that it is no longer kept");
        Assert.That(Store().All, Is.Empty);
    }

    [Test]
    public void NoMoreThanSixAreOpen()
    {
        var windows = Windows();
        for (int i = 0; i < MiniAppWindows.MaxOpen; i++) Assert.That(windows.Make($"App {i}", static (_, ct) => Task.Delay(-1, ct).ContinueWith(static _ => App("x"))), Is.EqualTo(MiniAppWindows.Outcome.New));
        Assert.That(windows.Make("One more", static (_, _) => Task.FromResult(App("x"))), Is.EqualTo(MiniAppWindows.Outcome.TooMany));
        windows.CloseAll();
        Assert.That(windows.Open, Is.Empty);
    }

    [Test]
    public void TheWindowGrowsToTheLeftAndStaysOnTheScreen()
    {
        RectD screen = new(0, 30, 1_000, 700);
        var note = MiniAppPlaces.First(MiniAppWindow.NoteSize, screen, others: 0);
        Assert.That((note.Right, note.Top), Is.EqualTo((972.0, 156.0)));
        var second = MiniAppPlaces.First(MiniAppWindow.NoteSize, screen, others: 1);
        Assert.That((second.Right, second.Top), Is.EqualTo((942.0, 186.0)), "beside the first");
        var app = MiniAppPlaces.Resized(note, new(400, 600), screen);
        Assert.That((app.Right, app.Bottom), Is.EqualTo((972.0, 730.0)));
        Assert.That(MiniAppPlaces.SizeOf(App("x"), 5_000), Is.EqualTo(new SizeD(320, 800)));
        Assert.That(MiniAppPlaces.SizeOf(App("x"), null), Is.EqualTo(new SizeD(320, 420)));
        Assert.That(MiniAppPlaces.SizeOf(App("x"), double.NaN), Is.EqualTo(new SizeD(320, 420)));
    }

    // ---------------- the seal ----------------

    [Test]
    public void TheSealIsTheMacs()
    {
        const string file = "MiniApps/MiniAppSeal.swift";
        foreach (string same in (string[])[MiniAppSeal.Rules, MiniAppSeal.NoCalls]) MacSource.SaysToo(file, same);
        // The policy is written on two lines there.
        foreach (string part in MiniAppSeal.Policy.Split("media-src")) MacSource.SaysToo(file, part.Trim());
        MacSource.SaysToo("MiniApps/MiniAppWindows.swift", MiniAppSeal.PageHeight);
        MacSource.SaysToo("MiniApps/MiniAppWriter.swift", MiniAppWriter.Template);
        Assert.That(MiniAppWriter.Template, Does.Contain(MiniAppWriter.LooksLike));
        Assert.That(MiniAppWriter.Instructions, Does.Not.Contain("Mac").And.Not.Contain("-apple-system"));
        string page = MiniAppSeal.Sealed(Page());
        Assert.That(page.IndexOf("Content-Security-Policy", StringComparison.Ordinal), Is.LessThan(page.IndexOf("Tip Calculator", StringComparison.Ordinal)), "before anything of the app's own");
        string memory = MiniAppSeal.Memory("</script>\"\u2028", "window.port");
        Assert.That(memory, Does.Not.Contain("</script>").And.Not.Contain("\u2028"));
        Assert.That(MiniAppSeal.Memory(null, "window.port"), Does.Contain("saved: null,").And.Contain("const port = window.port;"));
    }

    [Test]
    public void OnlyThePageItselfIsLetInAndOnlyOnce()
    {
        var guard = new MiniAppGuard();
        Assert.That(guard.MayGo("about:blank", isMainFrame: false), Is.False, "a frame before the page");
        Assert.That(guard.MayGo("about:blank", isMainFrame: true, isDownload: true), Is.False);
        Assert.That(guard.MayGo("https://example.com/", isMainFrame: true), Is.False);
        Assert.That(guard.MayGo("about:blank", isMainFrame: true), Is.True);
        Assert.That(guard.Refused, Is.EqualTo(3));
        foreach (string? address in (string?[])["about:blank", "about:srcdoc", "file:///etc/hosts", "data:text/html,x", null]) Assert.That(guard.MayGo(address, isMainFrame: true), Is.False, address);
        Assert.That(guard.Refused, Is.EqualTo(8));
    }

    /// <summary>A web view that does what the test says with the page that tries to get out.</summary>
    private sealed class TriedPage(string found, int refused, Func<string, Task>? leaks = null) : ISealedPage
    {
        public int Refused => refused;
        public Task LoadAsync(string html, bool runsText = false) => leaks?.Invoke(html) ?? Task.CompletedTask;
        public Task<string?> AskAsync(string expression) => Task.FromResult<string?>(found);
        public void Dispose() { }
    }

    /// <summary>A page that is tried out of sight, and what it was given.</summary>
    private sealed class PageOutOfSight(Func<string, string?> answers, List<(string Html, bool RunsText)> given) : ISealedPage
    {
        public int Refused => 0;
        public Task LoadAsync(string html, bool runsText = false)
        {
            given.Add((html, runsText));
            return Task.CompletedTask;
        }
        public Task<string?> AskAsync(string expression) => Task.FromResult(answers(expression));
        public void Dispose() { }
    }

    [Test]
    public async Task AnErrorWithoutWordsIsLookedForAgainWithThem()
    {
        List<(string Html, bool RunsText)> given = [];
        async Task<string?> Slips(Func<string, string?> answers)
        {
            given.Clear();
            var windows = new MiniAppWindows(new MiniAppStore("unused"), new ScriptedScreens { Sealed = () => new PageOutOfSight(answers, given) });
            return await windows.SlipsAsync(MiniApp.Read(Page(body: "<script>let a = 1;</script>"), false, "timer"), null, CancellationToken.None);
        }
        Assert.That(await Slips(static _ => ""), Is.Null);
        Assert.That(await Slips(static _ => null), Is.EqualTo(MiniAppWindows.Endless));
        Assert.That(await Slips(static _ => "TypeError: a is null (line 3)"), Is.EqualTo("TypeError: a is null (line 3)"));
        Assert.That(given, Has.Count.EqualTo(1), "it had its words");

        Assert.That(await Slips(static q => q == MiniAppSeal.Slips ? "Script error. (line 0)" : "ReferenceError: letI"), Is.EqualTo("ReferenceError: letI"));
        Assert.That(given.Select(static g => g.RunsText), Is.EqualTo(new[] { false, true }));
        Assert.That(given[1].Html, Does.Contain("<script type=\"text/plain\">let a = 1;"));
        Assert.That(await Slips(static q => q == MiniAppSeal.Slips ? "Script error. (line 0)" : null), Is.EqualTo("Script error. (line 0)"));

        Assert.That(MiniAppSeal.Sealed("x"), Does.Not.Contain("unsafe-eval"));
        Assert.That(MiniAppSeal.Sealed("x", runsText: true), Does.Contain("script-src 'unsafe-inline' 'unsafe-eval';").And.Contain("connect-src 'none'"));
    }

    [Test]
    public async Task ASealThatLetsAnythingOutIsNoSeal()
    {
        const string fine = "still here 17, about:blank undefined";
        static Task<string?> Try(ISealedPage? page) => MiniAppSealTrial.WhatGotOutAsync(() => Task.FromResult(page));
        static int Port(string html, string before) => int.Parse(Regex.Match(html, Regex.Escape(before) + "([0-9]+)").Groups[1].Value);
        Assert.That(await Try(new TriedPage(fine, 5)), Is.Null);
        Assert.That(await Try(null), Is.Not.Null);
        Assert.That(await Try(new TriedPage(fine, 3)), Does.Contain("refused"), "the guard never heard of it, so nothing was tried");
        Assert.That(await Try(new TriedPage("still here 16, about:blank undefined", 5)), Does.Contain("16"));
        Assert.That(await Try(new TriedPage("still here 17, about:blank string", 5)), Does.Contain("string"), "it read a file");
        Assert.That(await Try(new TriedPage(fine, 5, static async html =>
        {
            using var http = new HttpClient();
            try { await http.GetAsync($"http://127.0.0.1:{Port(html, "href=\"http://127.0.0.1:")}/img"); }
            catch (HttpRequestException) { }
        })), Does.Contain("GET /img"));
        Assert.That(await Try(new TriedPage(fine, 5, static async html =>
        {
            using var knock = new TcpClient();
            await knock.ConnectAsync("127.0.0.1", Port(html, "href=\"http://127.0.0.1:"));
            await Task.Delay(800);
        })), Does.Contain("a connection"));
        Assert.That(await Try(new TriedPage(fine, 5, static async html =>
        {
            using var call = new UdpClient();
            await call.SendAsync(new byte[] { 1 }, "127.0.0.1", Port(html, "stun:127.0.0.1:"));
        })), Does.Contain("a call"));
    }

    [Test]
    public async Task WhereTheSealDoesNotHoldThereAreNoMiniApps()
    {
        var store = Store();
        store.Keep(App("Timer"));
        int tries = 0;
        var screens = new ScriptedScreens();
        var windows = Windows(store, screens, () => { tries++; return Task.FromResult(false); });
        Assert.That(windows.IsAvailable, Is.True, "nobody has tried it yet");
        windows.Show(store.All[0]);
        await WaitAsync(() => windows.Open[0].Problem is not null, "it says so");
        Assert.That(windows.Open[0].Problem, Is.EqualTo("This app can\u2019t be opened safely on this computer."));
        Assert.That(screens.Made[0].Shown, Is.Null, "its page was never loaded");
        Assert.That(windows.IsAvailable, Is.False);
        await windows.IsTightAsync();
        Assert.That(tries, Is.EqualTo(1));
        var broken = Windows(screens: new ScriptedScreens { CanSeal = false });
        broken.Show(App("Timer"));
        await WaitAsync(() => broken.Open[0].Problem is not null, "and when a part of the seal is missing");
        Assert.That(broken.Open[0].HasPage, Is.False);
    }

    [Test]
    public void WithoutAWebViewNothingIsSaidOfThem()
    {
        var store = Store();
        store.Keep(App("Timer"));
        var windows = new MiniAppWindows(store, null);
        Assert.That(windows.IsAvailable, Is.False);
        Assert.That(windows.Note(), Is.Null);
        Assert.That(windows.Find("timer"), Is.Null);
        Assert.That(windows.Named, Is.Empty);
        Assert.That(windows.LeavingOutNames("open the timer"), Is.EqualTo("open the timer"));
    }

    private static async Task WaitAsync(Func<bool> isTrue, string what)
    {
        for (int i = 0; i < 500 && !isTrue(); i++) await Task.Delay(10);
        Assert.That(isTrue(), Is.True, what);
    }
}
