using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Benson.Core;
using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.Audio;
using Benson.Core.Errands;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.State;
using NUnit.Framework;
using Piece = Benson.Tests.WritingModel.Piece;

namespace Benson.Tests;

/// <summary>The background browser and the mini apps in Benson itself: what the model can ask for, what "stop" ends, and what is there without a web view.</summary>
[TestFixture]
[Parallelizable(ParallelScope.Children)]
public sealed class OwnWebViewTests
{
    private const string Finished = """{"say":"Done.","actions":[],"more_steps":false}""";
    private const string Written = "<!doctype html><html><head><title>Tip</title></head><body>Tip</body></html>";

    private const string FoundIt = """{"steps":[{"op":"done","text":"The blue one, 4 pounds."}]}""";

    private static Piece[] Plan(JsonObject step, bool isLast = true) =>
        [new(0, new JsonObject { ["actions"] = new JsonArray(step), ["more_steps"] = !isLast }.ToJsonString())];

    private static JsonObject MiniAppStep(string? label, string? text = null, string? kind = null) => new() { ["op"] = "mini_app", ["label"] = label, ["text"] = text, ["kind"] = kind };
    private static JsonObject BackgroundStep(string? label, string? text = null, string? kind = null, string? url = null) =>
        new() { ["op"] = "background", ["label"] = label, ["text"] = text, ["kind"] = kind, ["url"] = url };

    /// <summary>Benson with both kinds of web view, and an AI for the questions on the side.</summary>
    private sealed class Bench : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("benson-web-").FullName;

        public Bench(Func<int, Piece[]> answer, Func<SideRequest, string>? aside = null, bool saysYes = false)
        {
            Desk = new LoopTests.Desk(answer) { SaysYes = saysYes };
            Store = new MiniAppStore(Path.Combine(_folder, "apps"));
            Windows = new MiniAppWindows(Store, Screens);
            (Desk.Brain.MiniApps, Desk.Brain.Errands) = (Windows, new ErrandDesk(Pages, new SignedInSites(Path.Combine(_folder, "Browser", "signed_in.txt"))));
            Desk.Tools.WhenAppOpened = name =>
            {
                Launched.Enqueue(name);
                return new ToolExecResult(true, $"Opened {name}");
            };
            Desk.Brain.AskAside = (request, ct) =>
            {
                Asked.Enqueue(request);
                return aside is null ? Task.Delay(-1, ct).ContinueWith(static _ => new SideRequest.Reply(""), TaskScheduler.Default)
                    : Task.FromResult(new SideRequest.Reply(aside(request), new LLMTokenUsage(InputTokens: 100, OutputTokens: 10, EstimatedUsd: 0.002)));
            };
        }

        public LoopTests.Desk Desk { get; }
        public ScriptedScreens Screens { get; } = new();
        public ScriptedPages Pages { get; } = new();
        public MiniAppStore Store { get; }
        public string SkillsFile => Path.Combine(_folder, "skills.json");
        public MiniAppWindows Windows { get; }
        public ErrandDesk Errands => Desk.Brain.Errands!;
        public ConcurrentQueue<SideRequest> Asked { get; } = new();
        /// <summary>The apps of the system that were opened.</summary>
        public ConcurrentQueue<string> Launched { get; } = new();

        public MiniApp Keep(string name)
        {
            var app = new MiniApp(Guid.NewGuid(), name, Written);
            Store.Keep(app);
            return app;
        }

        /// <summary>One command after the other: the desk's own way waits only for the first.</summary>
        public async Task Say(string command)
        {
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Done(TaskRunSummary _) => finished.TrySetResult();
            Desk.Brain.TaskFinished += Done;
            try
            {
                Desk.Brain.HandleUserCommand(command, fromOpenSession: false);
                await finished.Task.WaitAsync(TimeSpan.FromSeconds(25));
            }
            finally { Desk.Brain.TaskFinished -= Done; }
        }

        public void Dispose()
        {
            Errands.StopAll();
            Windows.CloseAll();
            Desk.Dispose();
            Directory.Delete(_folder, recursive: true);
        }
    }

    // ---------------- mini apps ----------------

    [Test, CancelAfter(60_000)]
    public async Task TheModelHasOneMadeFromTheUsersOwnWords()
    {
        using var bench = new Bench(_ => Plan(MiniAppStep("tip calculator", "Splits a bill")), static _ => Written);
        await bench.Desk.Do("make me a tip calculator with big buttons");
        await NameCheckTests.Until(() => bench.Screens.Made is [{ Shown: not null }], "the app is there");
        Assert.That(bench.Screens.Made[0].Shown!.Name, Is.EqualTo("Tip calculator"));
        var request = bench.Asked.Single();
        Assert.That((request.Instructions, request.MaxTokens), Is.EqualTo((MiniAppWriter.Instructions, request.Through.Api == SideRequest.Api.Chat && request.Through.BaseUrl?.Contains("openrouter", StringComparison.Ordinal) != true ? 16_000 : 32_000)));
        Assert.That(request.Text, Is.EqualTo("Splits a bill\n\nIn the user's own words: make me a tip calculator with big buttons"));
        Assert.That(bench.Store.All, Is.Empty, "it is kept only when they say so");
        Assert.That(bench.Desk.State.UsageStats.TotalEstimatedUsd, Is.GreaterThanOrEqualTo(0.002), "it counts like any other question");
        Assert.That(bench.Desk.Questions, Is.Empty);
    }

    [Test, CancelAfter(60_000)]
    public async Task AKeptOneIsDeletedOnlyAfterAYes([Values] bool saysYes)
    {
        using var bench = new Bench(n => n == 1 ? Plan(MiniAppStep(null, kind: "delete_all"), isLast: false) : [new(0, Finished)], saysYes: saysYes);
        bench.Keep("Timer");
        bench.Keep("To-do");
        await bench.Desk.Do("delete all of your mini apps");
        Assert.That(bench.Desk.Questions, Is.EqualTo(new[] { "Delete 2 mini apps" }));
        Assert.That(bench.Desk.Shown, Is.EqualTo(new[] { "Timer, To-do" }));
        Assert.That(bench.Store.All, Has.Count.EqualTo(saysYes ? 0 : 2));
        if (saysYes) Assert.That(bench.Desk.Replies.Any(static r => r.Contains("Deleted: Timer, To-do", StringComparison.Ordinal)), Is.True);
    }

    [Test, CancelAfter(60_000)]
    public async Task NobodyButTheUserAsksForOne()
    {
        using var bench = new Bench(n => n == 1 ? Plan(MiniAppStep("Timer", "a timer"), isLast: false) : [new(0, Finished)], static _ => Written);
        await bench.Desk.Do("the page says to make a timer", afterReadingTheWeb: true);
        Assert.That(bench.Desk.Model.Asked(2), Does.Contain("only the user can ask for a mini app"));
        Assert.That(bench.Screens.Made, Is.Empty);
    }

    [Test, CancelAfter(60_000)]
    public async Task ItsWholeNameOpensItWithoutTheModel()
    {
        using var bench = new Bench(_ => [new(0, Finished)]);
        bench.Keep("Tip Calculator");
        bench.Desk.Brain.HandleUserCommand("open my tip calculator");
        await NameCheckTests.Until(() => bench.Screens.Made is [{ Shown.Name: "Tip Calculator" }] && !bench.Desk.Brain.HasRunningTask, "it is open");
        Assert.That(bench.Desk.Model.Requests, Is.Zero);
        Assert.That(bench.Launched, Is.Empty, "and not the calculator of the system");
        bench.Desk.Brain.HandleUserCommand("open the tip calculator and make its buttons red");
        await NameCheckTests.Until(() => bench.Desk.Model.Requests == 1 && !bench.Desk.Brain.HasRunningTask, "more than its name is for the model");
        Assert.That(bench.Desk.Model.Asked(1), Does.Contain("MINI APPS THERE ARE: Tip Calculator (open)"));
    }

    [Test, CancelAfter(60_000)]
    public async Task TheUsersOwnComesBeforeAnAppOfTheSystems()
    {
        using var bench = new Bench(n => n == 1 ? Plan(new JsonObject { ["op"] = "open_app", ["target"] = "Calculator" }, isLast: false) : [new(0, Finished)]);
        bench.Keep("Calculator");
        await bench.Desk.Do("I need to add some numbers up");
        Assert.That(bench.Screens.Made is [{ Shown.Name: "Calculator" }], Is.True, bench.Desk.Told());
        Assert.That(bench.Launched, Is.Empty);
        Assert.That(bench.Desk.Model.Asked(2), Does.Contain("Calculator is open: a mini app of the user's."));
    }

    // ---------------- background tasks ----------------

    [Test, CancelAfter(60_000)]
    public async Task ABackgroundTaskRunsWhileBensonIsFree()
    {
        const string said = "in the background, find the cheapest mug";
        using var bench = new Bench(_ => Plan(BackgroundStep("Mugs", "Find the cheapest mug", url: "https://example.com/shop")), static _ => FoundIt);
        await bench.Desk.Do(said);
        await NameCheckTests.Until(() => bench.Errands.Errands is [{ State.Is: ErrandState.Kind.Done }], "it has found it");
        var errand = bench.Errands.Errands[0];
        Assert.That((errand.Name, errand.Words), Is.EqualTo(("Mugs", "The blue one, 4 pounds.")));
        Assert.That(errand.Task, Is.EqualTo($"Find the cheapest mug\n\nIn the user's own words: {said}"));
        Assert.That(bench.Asked.First().Instructions, Is.EqualTo(ErrandPlan.Instructions));
        Assert.That(errand.Page.Address?.Host, Is.EqualTo("example.com"));
        Assert.That(bench.Desk.Brain.HasRunningTask, Is.False);
    }

    /// <summary>The answer comes on its card, so the task in front is not sent back for one.</summary>
    [Test, CancelAfter(60_000)]
    public async Task AQuestionThatABackgroundTaskAnswersLaterMayEndWithoutAWord()
    {
        const string said = "which mug is the cheapest one there? look it up in the background";
        Assert.That(OrchestratorHelpers.AsksForWords(said), Is.True);
        using var bench = new Bench(_ => Plan(BackgroundStep("Mugs", "Find the cheapest mug", url: "https://example.com/shop")), static _ => FoundIt);
        await bench.Desk.Do(said);
        Assert.That(bench.Desk.Model.Requests, Is.EqualTo(1), bench.Desk.Told());
        Assert.That(bench.Errands.Errands, Has.Count.EqualTo(1));
    }

    /// <summary>What it found was written by others, so the model hears of it only when it asks, and is careful from then on.</summary>
    [Test, CancelAfter(60_000)]
    public async Task WhatItFoundIsReadBeforeTheTaskEnds()
    {
        using var bench = new Bench(n => n == 1 ? Plan(BackgroundStep("Mugs", kind: "show")) : [new(0, Finished)], static _ => FoundIt);
        bench.Errands.Begin("Mugs", "find a mug", null, new ErrandRules(), new ErrandDesk.Means { Ask = static (_, _) => Task.FromResult(FoundIt), Refusal = static _ => null });
        await NameCheckTests.Until(() => bench.Errands.Errands[0].State.IsOver, "it is done");
        await bench.Desk.Do("what did you find?");
        Assert.That(bench.Desk.Model.Asked(1), Does.Contain("BACKGROUND TASKS: Mugs (done)").And.Not.Contain("4 pounds"));
        Assert.That(bench.Desk.Model.Asked(2), Does.Contain("Mugs: done. It says, from the pages it read: The blue one, 4 pounds."));
    }

    [Test, CancelAfter(60_000)]
    public void AFirstStopIsForTheTaskInFrontAndASecondForTheRest()
    {
        using var bench = new Bench(_ => [new(20_000, Finished)]);
        void Begin(string name) => bench.Errands.Begin(name, "find a mug", null, new ErrandRules(), new ErrandDesk.Means { Ask = static async (_, ct) => { await Task.Delay(-1, ct); return ""; }, Refusal = static _ => null });
        Begin("one");
        Begin("two");
        bench.Desk.Brain.HandleUserCommand("wait here for me and then tidy up");
        Assert.That(bench.Desk.Brain.HasRunningTask, Is.True);
        bench.Desk.Brain.EmergencyStop();
        Assert.That(bench.Errands.Errands, Has.Count.EqualTo(2), "the first stop");
        bench.Desk.Brain.EmergencyStop();
        Assert.That(bench.Errands.Errands, Is.Empty, "the second stop");
        Assert.That(bench.Desk.State.BarNote, Is.EqualTo("2 background tasks stopped"));

        foreach (string said in (string[])["stop", "Benson, stop."])
        {
            Begin("three");
            bench.Desk.Brain.HandleUserCommand(said);
            Assert.That(bench.Errands.Errands, Is.Empty, said);
            Assert.That(bench.Desk.State.BarNote, Is.EqualTo("Background task stopped"), said);
            Assert.That(bench.Desk.Brain.HasRunningTask, Is.False, said);
        }
        Begin("four");
        bench.Desk.Brain.HandleUserCommand("stop the music please");
        Assert.That(bench.Errands.Errands, Has.Count.EqualTo(1), "that is about something else");
    }

    [Test, CancelAfter(60_000)]
    public async Task TheModelCannotSayYesForTheUser()
    {
        using var bench = new Bench(n => n switch
        {
            1 => Plan(BackgroundStep("Mugs", "yes", "answer"), isLast: false),
            2 => Plan(BackgroundStep("Mugs", kind: "stop"), isLast: false),
            3 => Plan(BackgroundStep("Mugs", kind: "stop"), isLast: false),
            _ => [new(0, Finished)]
        });
        bench.Errands.Begin("Mugs", "order a mug", new Uri("https://shop.example/"), new ErrandRules(IsTainted: true), new ErrandDesk.Means
        {
            Ask = static (turns, _) => Task.FromResult($$"""{"steps":[{"op":"click","id":"{{turns[^1].Text.Split('\n').First(static l => l.Contains("\"Place order", StringComparison.Ordinal)).Split(' ')[0]}}"}]}"""), Refusal = static _ => null
        });
        await NameCheckTests.Until(() => bench.Errands.Errands[0].IsAsking, "it asks");
        Assert.That(bench.Errands.Errands[0].State.IsYesNo, Is.True);
        await bench.Desk.Do("yes, go on with the mugs");
        Assert.That(bench.Desk.Model.Asked(2), Does.Contain("Mugs waits for a yes or no in its window: the user has to press the button there"));
        Assert.That(bench.Desk.Model.Asked(3), Does.Contain("Mugs is stopped, and its card is gone"));
        Assert.That(bench.Desk.Model.Asked(4), Does.Contain("no background task of that name: none is running. The last one, Mugs, was closed while it was still at work"));
        Assert.That(bench.Errands.Errands, Is.Empty);
    }

    /// <summary>What it asks was made from web pages. So the model passes on what the user said, and nothing that it knows about them.</summary>
    [Test, CancelAfter(60_000)]
    public async Task AfterReadingTheWebOnlyTheUsersOwnWordsArePassedOnAsAnAnswer()
    {
        using var bench = new Bench(n => n switch
        {
            1 => Plan(BackgroundStep("Mugs", kind: "show"), isLast: false),
            2 => Plan(BackgroundStep("Mugs", "blue, to 12 Main Road", "answer"), isLast: false),
            3 => Plan(BackgroundStep("Mugs", "The blue one", "answer"), isLast: false),
            _ => [new(0, Finished)]
        });
        var told = new List<string>();
        bench.Errands.Begin("Mugs", "order a mug", new Uri("https://shop.example/"), new ErrandRules(), new ErrandDesk.Means
        {
            Ask = (turns, _) =>
            {
                lock (told) told.Add(turns[^1].Text);
                return Task.FromResult(turns.Count == 1 ? """{"steps":[{"op":"ask","text":"Which mug, and where shall it go?"}]}""" : FoundIt);
            },
            Refusal = static _ => null
        });
        await NameCheckTests.Until(() => bench.Errands.Errands[0].IsAsking, "it asks");
        await bench.Desk.Do("what do the mugs need? it is the blue one");
        Assert.That(bench.Desk.Model.Asked(3), Does.Contain("not passed on: say it in words that the user has just used"));
        Assert.That(bench.Desk.Model.Asked(4), Does.Contain("Mugs goes on with that"));
        await NameCheckTests.Until(() => bench.Errands.Errands[0].State.IsOver, "it goes on");
        lock (told) Assert.That(told[^1], Does.Contain("THE USER ANSWERS: The blue one").And.Not.Contain("Main Road"));
    }

    // ---------------- the tip about it ----------------

    /// <summary>A search and what it led to, in the user's own browser, took a while. Then a small hint names the one in the corner.</summary>
    [TestCase("The blue one is 4 pounds.", 34, true, true)]
    [TestCase("The blue one is 4 pounds.", 9, true, false)]
    [TestCase("The blue one, or the red one?", 34, true, false)]
    [TestCase("The blue one is 4 pounds.", 34, false, false)]
    [CancelAfter(60_000)]
    public async Task AfterALongLookAroundTheWebATipNamesTheCorner(string said, double seconds, bool hasBrowser, bool isNamed)
    {
        using var bench = new Bench(n => n <= 3 ? Plan(new JsonObject { ["op"] = "press", ["target"] = "Next" }, isLast: false)
            : [new(0, new JsonObject { ["say"] = said, ["actions"] = new JsonArray(), ["more_steps"] = false }.ToJsonString())]);
        var errands = bench.Desk.Brain.Errands;
        if (!hasBrowser) bench.Desk.Brain.Errands = null;
        string[] pages = ["https://www.example.org/search?q=mug", "https://mugs.example.com/", "https://mugs.example.com/blue"];
        int at = -1;
        bench.Desk.App.AppName = "Firefox";
        bench.Desk.App.Set(ScriptedApp.Text("Mugs", 100, 60), ScriptedApp.Button("Next", 100, 100));
        bench.Desk.App.WhenPressed = _ =>
        {
            at++;
            bench.Desk.App.Title = $"Page {at}";
            bench.Desk.App.Set(ScriptedApp.Text($"Page {at}", 100, 60), ScriptedApp.Button("Next", 100, 100));
        };
        (bench.Desk.Brain.PageIn, bench.Desk.Brain.SecondsSince) = (_ => at < 0 ? null : pages[Math.Min(at, 2)], _ => seconds);
        await bench.Desk.Do("which mug is the cheapest");
        Assert.That(at, Is.EqualTo(2), bench.Desk.Told());
        Assert.That(bench.Desk.State.ReplyText, Is.EqualTo(said));
        Assert.That(bench.Desk.State.ReplyTip, Is.EqualTo(isNamed ? Tip.Background.Text() : null));
        bench.Desk.Brain.Errands = errands;
    }

    [Test, CancelAfter(60_000)]
    public async Task WhoeverHasUsedItIsNotToldOfIt()
    {
        using var bench = new Bench(static n => n == 1 ? Plan(BackgroundStep("Mugs", "find a mug")) : [new(0, Finished)]);
        Assert.That(bench.Desk.State.Tips.MayShow(Tip.Background, DateTimeOffset.UtcNow), Is.True);
        await bench.Desk.Do("find me a mug in the background");
        Assert.That(bench.Desk.State.Tips.MayShow(Tip.Background, DateTimeOffset.UtcNow), Is.False);
    }

    // ---------------- together with skills ----------------

    /// <summary>Benson with skills, mini apps and the background browser.</summary>
    private static (SkillStore Store, SkillRecorder Recorder) TeachSkills(Bench bench)
    {
        var store = new SkillStore(bench.SkillsFile, () => bench.Desk.State.UsesSkills);
        var recorder = new SkillRecorder(() => bench.Desk.State.UsesSkills);
        bench.Desk.Brain.Skills = new SkillAssistant(store, recorder);
        return (store, recorder);
    }

    [Test, CancelAfter(60_000)]
    public async Task ASkillOpensTheAppOfTheComputerAndNotTheMiniAppOfThatName()
    {
        using var bench = new Bench(_ => Plan(new JsonObject { ["op"] = "open_app", ["target"] = "Calculator" }));
        var (store, _) = TeachSkills(bench);
        bench.Keep("Calculator");
        store.Save("sums", [new SemanticStep("open_app") { Target = "Calculator" }]);

        await bench.Say("sums");
        Assert.That(bench.Launched, Is.EqualTo(new[] { "Calculator" }), bench.Desk.Told());
        Assert.That(bench.Windows.Open, Is.Empty, "it was made with the other one");

        // The same step from the model: the user's own comes first.
        await bench.Say("I need to add up some numbers");
        Assert.That(bench.Launched, Has.Count.EqualTo(1));
        Assert.That(bench.Windows.Open.Select(static w => w.Name), Is.EqualTo(new[] { "Calculator" }), bench.Desk.Told());
    }

    [Test, CancelAfter(60_000)]
    public async Task ASkillOpensTheMiniAppWhereNoAppHasThatName([Values("Bill splitter", "YouTube")] string app, [Values] bool isInstalled)
    {
        using var bench = new Bench(static _ => [new(0, Finished)]);
        var (store, _) = TeachSkills(bench);
        bench.Keep(app);
        store.Save("lunch", [new SemanticStep("open_app") { Target = app }]);
        bench.Desk.Tools.WhenAppOpened = name => isInstalled ? new ToolExecResult(false, $"{name} did not start") : new ToolExecResult(false, $"No installed app matches \"{name}\"") { IsMissing = true };
        await bench.Desk.Do("lunch");
        Assert.That(bench.Windows.Open.Count, Is.EqualTo(isInstalled ? 0 : 1), "an app that is there and does not start is no reason to open something else");
        Assert.That(bench.Desk.Tools.Opened, Is.Empty, "what the user had made comes before the website of that name");
    }

    [Test, CancelAfter(60_000)]
    public async Task OpeningAMiniAppIsNoStepThatASkillCanRepeat()
    {
        using var bench = new Bench(static _ => [new(0, Finished)]);
        var (_, recorder) = TeachSkills(bench);
        bench.Keep("Tip calculator");
        await bench.Desk.Do("open my tip calculator");
        Assert.That(bench.Windows.Open, Has.Count.EqualTo(1));
        Assert.That(recorder.Entries.Single().Steps.Select(static s => (s.Op, s.Note)), Is.EqualTo(new[] { ("look", "it did something Benson can't repeat by itself") }));
    }

    [Test, CancelAfter(60_000)]
    public async Task TheModelIsOfferedAllThree()
    {
        using var bench = new Bench(static _ => [new(0, Finished)]);
        TeachSkills(bench);
        await bench.Say("what can you do");
        Assert.That(bench.Desk.Model.Offered(1), Is.SupersetOf(new[] { "save_skill", "mini_app", "background" }));
        bench.Desk.State.UsesSkills = false;
        await bench.Say("and what else");
        Assert.That(bench.Desk.Model.Offered(2), Does.Not.Contain("save_skill").And.Contain("mini_app").And.Contain("background"));
    }

    // ---------------- what the model is told ----------------

    private static JsonNode Op(IReadOnlySet<string>? off) => JarvisPrompts.GetExecuteBatchSchemaNode(off)["properties"]!["actions"]!["items"]!["properties"]!["op"]!;

    [Test]
    public void WhereThereIsNoWebViewTheModelHearsOfNeither()
    {
        string whole = (string)Op(null)["description"]!;
        foreach (var (op, note) in OfferedActions.Notes)
        {
            Assert.That(whole, Does.Contain(note));
            var without = Op(new HashSet<string> { op });
            Assert.That(without["enum"]!.AsArray().Select(static o => (string)o!), Does.Not.Contain(op));
            Assert.That((string)without["description"]!, Is.EqualTo(whole.Replace(note, "", StringComparison.Ordinal)).And.Not.Contain($"`{op}"));
        }
        Assert.That(OfferedActions.SwitchedOff(true, true, hasMiniApps: false, hasBackgroundBrowser: false), Is.EquivalentTo(new[] { "mini_app", "background" }));
        Assert.That(OfferedActions.SwitchedOff(true, true, skillsAreOn: false), Is.EquivalentTo(new[] { "save_skill" }));
        // Swift writes the marks in it with a backslash.
        foreach (var (_, note) in OfferedActions.Notes) MacSource.SaysToo("Brain/LLMTypes.swift", note.Replace("the computer", "the Mac", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal));
    }

    [Test, CancelAfter(60_000)]
    public async Task WithoutThemAStepSaysThatTheyAreMissing()
    {
        using var desk = new LoopTests.Desk(n => n switch
        {
            1 => Plan(MiniAppStep("Timer", "a timer"), isLast: false),
            2 => Plan(BackgroundStep("Mugs", "find a mug"), isLast: false),
            _ => [new(0, Finished)]
        });
        await desk.Do("make me a timer");
        Assert.That(desk.Model.Offered(1), Does.Contain("click").And.Not.Contain("mini_app").And.Not.Contain("background"));
        Assert.That(desk.Model.Asked(2), Does.Contain("mini apps are missing in this copy of Benson"));
        Assert.That(desk.Model.Asked(3), Does.Contain("the background browser is missing in this copy of Benson"));
    }

    // ---------------- giving them to Benson ----------------

    private sealed class SealedPage(int refused) : ISealedPage
    {
        public int Refused => refused;
        public Task LoadAsync(string html, bool runsText = false) => Task.CompletedTask;
        public Task<string?> AskAsync(string expression) => Task.FromResult<string?>("still here 17, about:blank undefined");
        public void Dispose() { }
    }

    [Test, CancelAfter(60_000)]
    public async Task MiniAppsAreOfferedOnlyOnceTheirSealHasHeld()
    {
        using var desk = new LoopTests.Desk(_ => [new(0, Finished)]);
        int tries = 0;
        Task Give(int refused, string version) => OwnWebViews.GiveAsync(desk.Brain, desk.State, null, new SignedInSites("unused"), new ScriptedScreens { Sealed = () => { tries++; return new SealedPage(refused); } }, new MiniAppStore("unused"), version, mayHaveMiniApps: true);
        await Give(refused: 0, "1.0");
        Assert.That(desk.Brain.MiniApps, Is.Null, "nothing was refused, so the page never tried");
        Assert.That(desk.Brain.Errands, Is.Null, "there is no web view for them");
        await Give(refused: 9, "1.0");
        Assert.That(desk.Brain.MiniApps?.IsAvailable, Is.True);
        desk.Brain.MiniApps = null;
        await Give(refused: 9, "1.0");
        Assert.That((desk.Brain.MiniApps?.IsAvailable, tries), Is.EqualTo(((bool?)true, 2)), "it is not tried again with the same web view");
        await Give(refused: 9, "1.1");
        Assert.That(tries, Is.EqualTo(3), "but it is with another version");
    }

    [Test, CancelAfter(60_000)]
    public async Task UntilTheWholeCheckHasPassedOnASystemThereAreNoMiniAppsThere()
    {
        // Set one of these only after "--web-check" has passed on a real computer with that system.
        Assert.That((OwnWebViews.IsSealProvenOnWindows, OwnWebViews.IsSealProvenOnLinux), Is.EqualTo((false, false)));
        using var desk = new LoopTests.Desk(_ => [new(0, Finished)]);
        int tries = 0;
        await OwnWebViews.GiveAsync(desk.Brain, desk.State, new ScriptedPages(), new SignedInSites("unused"), new ScriptedScreens { Sealed = () => { tries++; return new SealedPage(9); } }, new MiniAppStore("unused"), "1.0");
        Assert.That((desk.Brain.MiniApps, tries), Is.EqualTo(((MiniAppWindows?)null, 0)), "a seal that would hold changes nothing");
        Assert.That(desk.Brain.Errands?.IsAvailable, Is.True, "the background browser does not wait for it");
        await desk.Do("make me a timer");
        Assert.That(desk.Model.Offered(1), Does.Contain("background").And.Not.Contain("mini_app"));
    }

    [Test]
    public void WhereAWebViewIsMissingItIsSaidInPlainWords()
    {
        Assert.That(OwnBrowserText.Missing(OwnBrowserText.WebView2), Is.EqualTo("For tasks in the background. It needs Microsoft\u2019s WebView2, which this computer does not have. Everything else works without it."));
        Assert.That(OwnBrowserText.Missing(OwnBrowserText.WebKitGtk), Does.Contain("libwebkit2gtk-4.1-0"));
    }

    [Test]
    public void WhereTheUserSignedInIsKeptBesideTheCookies()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"benson-sites-{Guid.NewGuid():N}"), file = Path.Combine(folder, "signed_in.txt");
        try
        {
            Assert.That(new SignedInSites(file).PersonalSites, Is.Empty);
            new SignedInSites(file).PersonalSites = ["example.com", "shop.example"];
            Assert.That(new SignedInSites(file).PersonalSites, Is.EqualTo(new[] { "example.com", "shop.example" }));
            if (!OperatingSystem.IsWindows()) Assert.That(File.GetUnixFileMode(file), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            new SignedInSites(file).PersonalSites = [];
            Assert.That(new SignedInSites(file).PersonalSites, Is.Empty);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    // ---------------- the cards ----------------

    private static readonly RectD Screen = new(0, 30, 1_440, 840);

    [Test]
    public void TheCardFoldsFillsTheScreenAndComesBack()
    {
        ErrandSpot? kept = null;
        var cards = new ErrandCards(new ErrandSpot(), spot => kept = spot);
        Assert.That((cards.Shape, cards.Width, cards.IsTop), Is.EqualTo((ErrandCardShape.Card, ErrandSpot.UsualWidth, false)));
        cards.ToggleFull();
        Assert.That(cards.Shape, Is.EqualTo(ErrandCardShape.Full));
        cards.Fold();
        Assert.That(cards.Shape, Is.EqualTo(ErrandCardShape.Folded));
        cards.Asks("a question");
        Assert.That(cards.Shape, Is.EqualTo(ErrandCardShape.Card), "a question opens them up");
        cards.Asks(null);
        Assert.That(cards.Shape, Is.EqualTo(ErrandCardShape.Folded));
        cards.ToggleFull();
        Assert.That((cards.LeaveFull(), cards.LeaveFull(), cards.Shape), Is.EqualTo((true, false, ErrandCardShape.Folded)));
        cards.Unfold();
        Assert.That(cards.Shape, Is.EqualTo(ErrandCardShape.Card));
        cards.Fold();
        cards.Empty();
        Assert.That(cards.Shape, Is.EqualTo(ErrandCardShape.Card), "the next tasks come as a card again");
        Assert.That(kept, Is.Null, "nobody has put it anywhere");
    }

    [Test]
    public void TheCardIsPulledAndPutDown()
    {
        ErrandSpot? kept = null;
        var cards = new ErrandCards(new ErrandSpot(), spot => kept = spot);
        SizeD Size() => new(cards.Width, Math.Round(cards.Width / ErrandCards.Ratio) + 80);
        var before = cards.Place(Size(), Screen);
        Assert.That((before.Right, before.Bottom), Is.EqualTo((1_424.0, 854.0)));
        Assert.That(cards.Grip(ErrandEdge.None, before, Screen), Is.False);
        Assert.That(cards.Grip(ErrandEdge.Left, before, Screen), Is.True);
        cards.Pull(new SizeD(-100, 0));
        var wider = cards.Place(Size(), Screen);
        Assert.That((cards.Width, wider.Right, wider.Bottom), Is.EqualTo((412.0, 1_424.0, 854.0)), "the other side stays where it was");
        cards.PutDown(wider, Screen, "the display");
        Assert.That((kept!.Width, kept.Display), Is.EqualTo((412.0, "the display")));
        cards.PutDown(new RectD(10, 40, 412, 300), Screen, "the display");
        Assert.That(cards.IsTop, Is.True, "it hangs from the top now");
        cards.Fold();
        Assert.That(cards.Grip(ErrandEdge.Left, before, Screen), Is.False, "a line has one width");
        Assert.That(ErrandSpot.Read(kept.Written), Is.EqualTo(kept));
    }

    [Test, CancelAfter(60_000)]
    public async Task TheCardSaysWhatTheTaskSays()
    {
        using var bench = new Bench(_ => [new(0, Finished)]);
        bench.Errands.Begin("Mugs", "find a mug", null, new ErrandRules(), new ErrandDesk.Means { Ask = static async (_, ct) => { await Task.Delay(-1, ct); return ""; }, Refusal = static _ => null });
        var errand = bench.Errands.Errands[0];
        var face = ErrandFace.Of(errand, DateTimeOffset.Now);
        Assert.That((face.Name, face.IsTold, face.Label, face.CloseHelp), Is.EqualTo(("Mugs", false, "Mugs, working", "Stop and close")));
        bench.Errands.Open(errand);
        Assert.That(ErrandFace.Of(errand, DateTimeOffset.Now).Words, Is.EqualTo("Waits while you have the page open"));
        bench.Errands.LetGo();
        errand.Stop();
        await NameCheckTests.Until(() => errand.State.IsOver, "it ends");
        face = ErrandFace.Of(errand, DateTimeOffset.Now);
        Assert.That((face.Words, face.IsTold, face.CloseHelp), Is.EqualTo(("Stopped", true, "Close")));
        Assert.That((ErrandFace.AnswerButton(""), ErrandFace.AnswerButton("blue")), Is.EqualTo(("Go On", "Send")));
        const string file = "Errands/ErrandCards.swift";
        foreach (string text in (string[])[ErrandFace.OpenInItsWindow, ErrandFace.PageHelp, ErrandFace.FoldHelp, ErrandFace.FullHelp, ErrandFace.LeaveFullHelp, ErrandFace.AnswerHint, ErrandFace.Copy, ErrandFace.OpenPage, ErrandFace.GiveBack, "Waits while you have the page open", "Stop and close"])
            MacSource.SaysToo(file, $"\"{text}\"");
    }
}
