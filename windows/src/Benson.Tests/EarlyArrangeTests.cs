using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Windows that move while the user is still talking. Nothing here asks a model or moves a real window.</summary>
[TestFixture]
public sealed class EarlyArrangeTests
{
    // ---------------- the answer ----------------

    private static WindowPlan Plan(string answer) =>
        WindowPlan.From(answer, static name => new[] { "Terminal", "Calculator", "Brave Browser" }.FirstOrDefault(a => a.Equals(name, StringComparison.OrdinalIgnoreCase)));

    private static readonly WindowPlace Terminal = new("Terminal", WindowTileLayout.RightHalf), Calculator = new("Calculator", WindowTileLayout.LeftHalf);

    private static void AssertPlan(string answer, WindowPlace[] places, bool isAll, string why = "")
    {
        var plan = Plan(answer);
        Assert.That(plan.Places, Is.EqualTo(places), why.Length > 0 ? why : answer);
        Assert.That(plan.IsAll, Is.EqualTo(isAll), why.Length > 0 ? why : answer);
    }

    [Test]
    public void AnAnswerIsRead()
    {
        AssertPlan("window: right: Terminal\nwindow: left: Calculator", [Terminal, Calculator], true);
        AssertPlan("- Window: Top right: terminal (in front)\nother: play some jazz", [new("Terminal", WindowTileLayout.TopRight)], false);
        AssertPlan("window: full: Brave Browser", [new("Brave Browser", WindowTileLayout.Maximize)], true);
        AssertPlan("none", [], false);
        AssertPlan("", [], false);
    }

    /// <summary>"Summarise the post at the top" once moved the browser to the top, and the summary was forgotten.</summary>
    [Test]
    public void WhatIsSomewhereOnAPageMovesNoWindow()
    {
        AssertPlan("other: summarise the post at the top", [], false);
        AssertPlan("other: window: top: Brave Browser", [], false);
        AssertPlan("top: Brave Browser", [], false, "it did not say that this is a window");
    }

    /// <summary>Then the model that sees the screen does the command as well.</summary>
    [TestCase("other: write a shopping list")]
    [TestCase("unfinished")]
    [TestCase("other:")]
    [TestCase("Then I would open the notes.")]
    [TestCase("window: over there: Calculator")]
    [TestCase("window: left: Unknown app")]
    public void AnythingInDoubtIsNotAll(string rest) => AssertPlan($"window: right: Terminal\n{rest}", [Terminal], false);

    [Test]
    public void ASiteIsNoAppAndTwoWindowsOfOneAppAreNotToldApart()
    {
        AssertPlan("window: left: chess.com\nwindow: right: Terminal", [Terminal], false);
        AssertPlan("window: left: Terminal\nwindow: right: Terminal\nwindow: right: Calculator", [new("Calculator", WindowTileLayout.RightHalf)], false);
    }

    [TestCase("window: right: Terminal\nother: open X\nwindow: left: Calculator", 1)]
    [TestCase("window: right: Terminal\nwindow: left: x.com", 1, Description = "a site is no app")]
    [TestCase("window: left: x.com\nwindow: right: Terminal", 0)]
    [TestCase("window: left: Terminal\nwindow: right: Terminal\nwindow: right: Calculator", 0, Description = "two windows of one app")]
    [TestCase("window: right: Terminal\nwindow: left: Calculator\nunfinished", 2)]
    public void ItIsKnownWhatWasSaidBeforeEverythingElse(string answer, int places) => Assert.That(Plan(answer).SaidFirst, Is.EqualTo(places));

    [Test]
    public void TheQuestionSaysWhatIsOpenAndWhetherTheSentenceGoesOn()
    {
        Assert.That(WindowPlan.Question("put this left", true, ["Notes", "Terminal"], "Terminal"), Is.EqualTo("Open apps: Notes, Terminal (in front)\nThey said: \"put this left\""));
        Assert.That(WindowPlan.Question("put this", false, [], null), Is.EqualTo("Open apps: none\nThey said so far: \"put this\u2026\""));
    }

    /// <summary>"Can you move it further left?" right after a question about a file moved the terminal.</summary>
    [Test]
    public void TheQuestionSaysWhatTheyTalkedAboutBefore()
    {
        Assert.That(WindowPlan.Question("move it left", true, ["Notes"], "Notes", ["what is that file", "read it to me"]),
            Is.EqualTo("Open apps: Notes (in front)\nBefore that they said: \"what is that file\", then \"read it to me\"\nThey said: \"move it left\""));
        Assert.That(WindowPlan.Question("left", true, [], null, [new string('a', 300)]), Does.Contain($"\"{new string('a', 200)}\""));
    }

    [Test]
    public void TheInstructionsAreTheMacs() => MacSource.SaysToo("Audio/EarlyArrange.swift", WindowPlan.Instructions);

    // ---------------- one sentence ----------------

    private sealed class Desk
    {
        public readonly List<string> Asked = [], Moved = [];
        public Dictionary<string, WindowPlan> Answers = [];
        public bool Works = true, IsModelLooking;
        /// <summary>Answers wait for this one.</summary>
        public TaskCompletionSource? Held;
    }

    private static (EarlyArranger Arranger, Desk Desk) Arranger(params (string Words, WindowPlan Plan)[] answers)
    {
        var desk = new Desk { Answers = answers.ToDictionary(static a => a.Words, static a => a.Plan) };
        return (new EarlyArranger
        {
            Ask = async (words, _) =>
            {
                desk.Asked.Add(words);
                if (desk.Held is { } held) await held.Task;
                return desk.Answers.GetValueOrDefault(words);
            },
            Move = place =>
            {
                desk.Moved.Add($"{place.App} {WindowArranger.Key(place.Layout)}");
                return new(Task.FromResult(new WindowMove(desk.Works, $"{place.App} {WindowArranger.Place(place.Layout)}", "", place.App, place.Layout)), static () => { });
            },
            IsModelLooking = () => desk.IsModelLooking
        }, desk);
    }

    private static WindowPlan Some(params WindowPlace[] places) => new(places);
    private static WindowPlan All(params WindowPlace[] places) => new(places, IsAll: true);
    private static string First(string[] words, int count) => string.Join(' ', words.Take(count));

    /// <summary>"Move the terminal to the right side of the screen and then open the calculator on the left": the first window moves before the second is named.</summary>
    [Test]
    public async Task AWindowMovesAsSoonAsItsPlaceWasSaid()
    {
        const string whole = "Move the terminal to the right side of the screen and then open the calculator on the left";
        string[] words = whole.Split(' ');
        var (arranger, desk) = Arranger((First(words, 7), Some(Terminal)), (whole, All(Terminal, Calculator)));
        for (int count = 1; count <= words.Length; count++)
        {
            arranger.Heard(First(words, count), count < 4 ? 0 : count < 17 ? 1 : 2);
            if (count == 7) Assert.That(desk.Moved, Is.EqualTo(new[] { "Terminal right" }));
        }
        Assert.That(desk.Asked[0], Is.EqualTo("Move the terminal to the right side"));
        Assert.That(desk.Asked, Has.Count.LessThanOrEqualTo(EarlyArranger.MostQuestions));
        arranger.NewSentence();
        var end = await arranger.HandOverAsync(whole, static () => true);
        var moves = end.IsAll ? end.Moves : end.Later is { } later ? await later ?? [] : [];
        Assert.That(moves.Select(static m => m.App), Is.EqualTo(new[] { "Terminal", "Calculator" }));
        Assert.That(desk.Moved, Is.EqualTo(new[] { "Terminal right", "Calculator left" }), "each window moves once");
    }

    /// <summary>The first question came one word before the place, and the next one only after the pause.</summary>
    [Test]
    public void ItAsksAgainSoonWhenThePlaceWasNotSaidYet()
    {
        string[] words = "Open my terminal and move it to the right and".Split(' ');
        var (arranger, desk) = Arranger((First(words, 9), Some(Terminal)));
        for (int count = 1; count <= words.Length; count++) arranger.Heard(First(words, count), count < 4 ? 0 : 1);
        Assert.That(desk.Asked.Select(static a => a.Split(' ').Length), Is.EqualTo(new[] { 7, 9 }));
        Assert.That(desk.Moved, Is.EqualTo(new[] { "Terminal right" }));
    }

    /// <summary>"Open the terminal and move it to ...": the model said "full" once and "left" another time.</summary>
    [Test]
    public void APlaceNobodyHasSaidYetIsAGuess()
    {
        string[] words = "Open the terminal and move it to the right and then open the calculator".Split(' ');
        var (arranger, desk) = Arranger(
            (First(words, 7), Some(new WindowPlace("Terminal", WindowTileLayout.Maximize))), (First(words, 9), Some(Terminal)),
            (string.Join(' ', words), Some(Terminal, new WindowPlace("Calculator", WindowTileLayout.RightHalf))));
        for (int count = 1; count <= words.Length; count++) arranger.Heard(First(words, count), count < 4 ? 0 : 1);
        arranger.Paused(string.Join(' ', words));
        Assert.That(desk.Moved, Is.EqualTo(new[] { "Terminal right" }), "one \"right\" is one window");
    }

    [Test]
    public void APlaceInOtherWordsNeedsTwoAnswers()
    {
        var left = Some(Calculator);
        const string said = "put the calculator beside it";
        Assert.That(left.SurePlaces(said, []), Is.Empty);
        Assert.That(left.SurePlaces(said, [Calculator]), Is.EqualTo(new[] { Calculator }));
        Assert.That(left.SurePlaces("the calculator on the LEFT, please", []), Is.EqualTo(new[] { Calculator }));
        var full = Some(new WindowPlace("Terminal", WindowTileLayout.Maximize));
        Assert.That(full.SurePlaces("make the terminal full screen", []), Is.EqualTo(full.Places));
        Assert.That(full.SurePlaces("open the terminal and move it to", []), Is.Empty);
        var corner = Some(new WindowPlace("Terminal", WindowTileLayout.TopRight));
        Assert.That(corner.SurePlaces("terminal in the top right corner", []), Is.EqualTo(corner.Places));
        Assert.That(corner.SurePlaces("terminal on the right", []), Is.Empty);
    }

    /// <summary>The question to the model has one word for both.</summary>
    [Test]
    public void FullScreenIsNotTheSameAsFillingTheScreen()
    {
        var full = Some(new WindowPlace("Terminal", WindowTileLayout.Maximize), Calculator);
        var own = Some(new WindowPlace("Terminal", WindowTileLayout.FullScreen), Calculator);
        Assert.That(full.Meant("calculator on the left and the terminal in full screen").Places, Is.EqualTo(own.Places));
        Assert.That(full.Meant("calculator on the left and the terminal should fill the screen").Places, Is.EqualTo(full.Places));
        Assert.That(own.SurePlaces("calculator on the left and the terminal in full screen", []), Is.EqualTo(own.Places));
    }

    /// <summary>"Open my terminal and move it to the right and ... | then open the calculator": the pause was not the end.</summary>
    [Test]
    public async Task AWindowDoesNotWaitForTheEndWhenTheUserGoesOn()
    {
        const string said = "open my terminal and move it to the right and";
        var (arranger, desk) = Arranger((said, Some(Terminal)));
        desk.IsModelLooking = true;
        arranger.GoesOn();
        await arranger.HandOverAsync(said, static () => true);
        Assert.That(desk.Moved, Is.Empty, "the model looks at the screen, and nobody goes on yet");
        arranger.NewSentence();
        arranger.GoesOn();
        Assert.That(desk.Moved, Is.EqualTo(new[] { "Terminal right" }));
        arranger.GoesOn();
        Assert.That(desk.Moved, Is.EqualTo(new[] { "Terminal right" }), "once");
    }

    [Test]
    public async Task ASentenceWithoutAnAppAsksOnlyWhenItIsOver()
    {
        var (arranger, desk) = Arranger(("put that on the right side", All(Terminal)));
        foreach (string words in new[] { "put that on", "put that on the right side" }) arranger.Heard(words, 0);
        Assert.That(desk.Asked, Is.Empty);
        arranger.Paused("put that on the right side");
        Assert.That(desk.Moved, Is.EqualTo(new[] { "Terminal right" }));
        var end = await arranger.HandOverAsync("Put that on the right side.", static () => true);
        Assert.That(end.IsAll, Is.True);
        Assert.That(desk.Asked, Has.Count.EqualTo(1), "the same words are not asked about again");
    }

    [Test]
    public async Task WhatElseWasAskedForGoesToTheModel()
    {
        const string said = "terminal right and tell me the time";
        var (arranger, desk) = Arranger((said, Some(Terminal)));
        arranger.Paused(said);
        var end = await arranger.HandOverAsync(said, static () => true);
        Assert.That(end.IsAll, Is.False);
        Assert.That(end.Later, Is.Null);
        Assert.That(end.Moves.Select(static m => m.App), Is.EqualTo(new[] { "Terminal" }), "the model is told");
        Assert.That(desk.Moved, Is.EqualTo(new[] { "Terminal right" }));
    }

    private static readonly WindowPlace Guess = new("Terminal", WindowTileLayout.Maximize);

    /// <summary>"Can you move it | further left?": the model guessed a place at the pause, and the terminal was made large.</summary>
    [Test]
    public async Task APauseMovesOnlyWhatWasSaid()
    {
        var (arranger, desk) = Arranger(("can you move it", All(Guess)), ("can you move it further left", Some()));
        arranger.Paused("can you move it");
        Assert.That(desk.Moved, Is.Empty);
        var end = await arranger.HandOverAsync("can you move it further left", static () => true);
        Assert.That(end.IsAll, Is.False);
        Assert.That(desk.Moved, Is.Empty, "the guess is not taken up later either");
    }

    /// <summary>The first answer is still on its way when the user has said the rest.</summary>
    [Test]
    public async Task ALateGuessFromThePauseMovesNothing()
    {
        var (arranger, desk) = Arranger(("can you move it", All(Guess)), ("can you move it further left", Some()));
        desk.Held = new();
        arranger.Paused("can you move it");
        var end = await arranger.HandOverAsync("can you move it further left", static () => true);
        desk.Held.SetResult();
        Assert.That(await end.Later!, Is.Null);
        Assert.That(desk.Moved, Is.Empty);
    }

    /// <summary>The model's word counts once the sentence is over, also for a place said in other words.</summary>
    [Test]
    public async Task APlaceInOtherWordsMovesAtTheEnd()
    {
        const string said = "das Terminal bitte nach rechts";
        var (arranger, desk) = Arranger((said, All(Terminal)));
        arranger.Paused(said);
        Assert.That(desk.Moved, Is.Empty);
        Assert.That((await arranger.HandOverAsync(said, static () => true)).IsAll, Is.True);
        Assert.That(desk.Moved, Is.EqualTo(new[] { "Terminal right" }));
        Assert.That(desk.Asked, Has.Count.EqualTo(1));
    }

    /// <summary>Its picture of the screen would be wrong.</summary>
    [Test]
    public void NothingMovesUnderTheModelUnlessThatIsAll()
    {
        var (arranger, desk) = Arranger(("terminal right and", Some(Terminal)), ("terminal right", All(Terminal)));
        desk.IsModelLooking = true;
        arranger.Paused("terminal right and");
        Assert.That(desk.Moved, Is.Empty);
        arranger.Paused("terminal right");
        Assert.That(desk.Moved, Is.EqualTo(new[] { "Terminal right" }));
    }

    [Test]
    public async Task AWindowThatDidNotMoveIsNotDone()
    {
        var (arranger, desk) = Arranger(("terminal right", All(Terminal)));
        desk.Works = false;
        arranger.Paused("terminal right");
        Assert.That((await arranger.HandOverAsync("terminal right", static () => true)).IsAll, Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ALateAnswerCountsOnlyWhileItIsStillWanted(bool isWanted)
    {
        var (arranger, desk) = Arranger(("a", All(Terminal)));
        desk.Held = new();
        var end = await arranger.HandOverAsync("a", () => isWanted);
        Assert.That(end.IsAll, Is.False);
        desk.Held.SetResult();
        var late = await end.Later!;
        Assert.That(late?.Select(static m => m.App), isWanted ? Is.EqualTo(new[] { "Terminal" }) : Is.Null);
        Assert.That(desk.Moved, Is.EqualTo(isWanted ? new[] { "Terminal right" } : []));
    }

    [Test]
    public void StopEndsIt()
    {
        var (arranger, desk) = Arranger(("terminal right", All(Terminal)));
        desk.Held = new();
        arranger.Paused("terminal right");
        arranger.Drop();
        desk.Held.SetResult();
        Assert.That(desk.Moved, Is.Empty);
    }

    /// <summary>"Make it full screen" was done with a key. The answer that came right after it undid that.</summary>
    [Test]
    public async Task NothingMovesForWhatWasDoneInAnotherWay()
    {
        var (arranger, desk) = Arranger(("terminal right", All(Terminal)), ("calculator left", All(Calculator)));
        desk.Held = new();
        var end = await arranger.HandOverAsync("terminal right", static () => true);
        arranger.WasDoneOtherwise();
        arranger.NewSentence();
        arranger.Paused("calculator left");
        desk.Held.SetResult();
        Assert.That(await end.Later!, Is.Null);
        Assert.That(() => desk.Moved.ToArray(), Is.EqualTo(new[] { "Calculator left" }).After(2_000, 10), "the next sentence keeps its windows");
    }

    /// <summary>"On the left. No, on the right": the last word counts.</summary>
    [Test]
    public async Task AChangeOfMindMovesItAgain()
    {
        const string first = "terminal on the left", both = "terminal on the left no on the right";
        var (arranger, desk) = Arranger((first, Some(new WindowPlace("Terminal", WindowTileLayout.LeftHalf))), (both, All(Terminal)));
        arranger.Paused(first);
        arranger.Paused(both);
        Assert.That(desk.Moved, Is.EqualTo(new[] { "Terminal left", "Terminal right" }));
        var end = await arranger.HandOverAsync(both, static () => true);
        Assert.That(end.IsAll, Is.True);
        Assert.That(end.Moves.Select(static m => m.Layout), Is.EqualTo(new WindowTileLayout?[] { WindowTileLayout.RightHalf }));
    }

    [Test]
    public void AStoryFullOfNamesAsksNoMoreThanAFewTimes()
    {
        var (arranger, desk) = Arranger();
        for (int count = 1; count <= 80; count++) arranger.Heard(string.Concat(Enumerable.Repeat("word ", count)) + count, count / 3);
        Assert.That(desk.Asked, Has.Count.EqualTo(EarlyArranger.MostQuestions));
    }

    /// <summary>
    /// "Open terminal on the right and open X on the left": the answer about the windows came while the model was looking, and
    /// the model wrote X first.
    /// </summary>
    [Test]
    public async Task WhatWasSaidFirstGoesBeforeTheFirstStep()
    {
        const string said = "open terminal on the right and open X on the left";
        var notes = new WindowPlace("Notes", WindowTileLayout.TopHalf);
        static WindowPlan First(int count, params WindowPlace[] places) => new(places) { SaidFirst = count };
        async Task<List<string>> Begun(WindowPlan plan, string? before = null, bool isWanted = true, string words = said, int times = 1)
        {
            var (arranger, desk) = Arranger((words, plan));
            desk.IsModelLooking = true;
            await arranger.HandOverAsync(words, () => isWanted);
            Assert.That(desk.Moved, Is.Empty, "not under the model");
            var began = new List<string>();
            for (int i = 0; i < times; i++)
                arranger.BeginWhatWasSaidFirst(before, place =>
                {
                    began.Add(place.App);
                    return new(Task.FromResult(new WindowMove(true, "", "", place.App, place.Layout)), static () => { });
                });
            return began;
        }
        Assert.That(await Begun(First(1, Terminal), times: 2), Is.EqualTo(new[] { "Terminal" }), "once");
        Assert.That(await Begun(First(0, Terminal)), Is.Empty, "X was said first");
        Assert.That(await Begun(First(1, Terminal), "terminal"), Is.Empty, "the first step is about it");
        Assert.That(await Begun(First(3, Terminal, Calculator, notes), "Calculator", words: "terminal right calculator left notes top"), Is.EqualTo(new[] { "Terminal" }), "only what was said before the step's own app");
        Assert.That(await Begun(First(2, notes, Terminal)), Is.Empty, "nobody said top, so that is a guess, and the next one was not first");
        Assert.That(await Begun(First(1, Terminal), isWanted: false), Is.Empty, "the user has said something else");
    }

    // ---------------- at work ----------------

    private const string BrowserLeft = """{"op":"arrange_window","target":"Firefox","layout":"left"}""", NotesRight = """{"op":"arrange_window","target":"Notes","layout":"right"}""";

    /// <summary>The model writes the browser first, and asks for the notes too, or leaves them out, or types into them next.</summary>
    [TestCase(BrowserLeft + "," + NotesRight, 9, "that window was put there before the first step")]
    [TestCase(BrowserLeft, 9, "ALREADY DONE before your first step, because the user said it first: Notes is on the right half now (checked)")]
    [TestCase(BrowserLeft + "," + NotesRight + """,{"op":"key","key":"end"}""", 8, "Notes is on the right half now (checked)")]
    [CancelAfter(30_000)]
    public async Task TheWindowNamedLastEndsInFront(string steps, int front, string told)
    {
        using var desk = WindowArrangerTests.TwoApps(steps, afterMs: 400);
        desk.Brain.AskEarly = static (_, _, _) => Task.FromResult<EarlyReply?>(new EarlyReply("window: right: Notes\nother: open YouTube on the left", 0, 0, 0));
        await desk.Do("put my notes on the right and open YouTube on the left, then tell me what it says");
        Assert.That(desk.App.Placed[80].Frame, Is.EqualTo(WindowArrangerTests.RightHalf), desk.Told());
        Assert.That(desk.App.Placed[90].Frame, Is.EqualTo(WindowArrangerTests.LeftHalf));
        Assert.That(desk.App.Pid, Is.EqualTo(front), desk.Told());
        Assert.That(desk.Model.Asked(2), Does.Contain(told));
    }

    /// <summary>The model that is asked for the plan answers with these lines. The one that sees the screen says "Done.".</summary>
    private static LoopTests.Desk Asked(string plan, List<string>? questions = null, Task? after = null)
    {
        var desk = WindowArrangerTests.TwoApps();
        desk.Brain.AskEarly = async (_, words, _) =>
        {
            lock (desk) questions?.Add(words);
            if (after is not null) await after;
            return new EarlyReply(plan, 0, 0, 0);
        };
        return desk;
    }

    [Test, CancelAfter(30_000)]
    public async Task WindowsAloneNeedNoLookAtTheScreen()
    {
        var questions = new List<string>();
        using var desk = Asked("window: right: Notes\nwindow: left: Firefox", questions);
        const string said = "put my notes on the right and Firefox over on the left";
        desk.Brain.Arranger.Paused(said);
        await desk.Until(() => desk.App.Placed[80].Frame == WindowArrangerTests.RightHalf);
        var end = await desk.Do(said);
        Assert.That(end.Outcome, Is.EqualTo(TaskRunOutcome.Completed));
        Assert.That(desk.Model.Requests, Is.Zero, desk.Told());
        Assert.That(desk.App.Placed[90].Frame, Is.EqualTo(WindowArrangerTests.LeftHalf));
        Assert.That(desk.Replies, Is.Empty, "it can be seen");
        Assert.That(questions, Is.EqualTo(new[] { $"Open apps: Slack (in front), Notes, Firefox\nThey said: \"{said}\"" }));
    }

    [Test, CancelAfter(30_000)]
    public async Task TheModelIsToldWhatWasDoneAlready()
    {
        using var desk = Asked("window: right: Notes\nother: read it to me");
        const string said = "put my notes on the right and read them to me";
        desk.Brain.Arranger.Paused(said);
        await desk.Until(() => desk.App.Placed[80].Frame == WindowArrangerTests.RightHalf);
        await desk.Do(said);
        Assert.That(desk.Model.Asked(1), Does.Contain("ALREADY DONE WHILE THE USER WAS SPEAKING: Notes is on the right half now (checked). Do the rest."));
    }

    [Test, CancelAfter(30_000)]
    public async Task AnInstantCommandKeepsTheWindowsWhereTheyAre()
    {
        var held = new TaskCompletionSource();
        using var desk = Asked("window: right: Notes", after: held.Task);
        const string said = "press escape";
        desk.Brain.Arranger.Paused(said);
        await desk.Do(said);
        Assert.That(desk.Model.Requests, Is.Zero, desk.Told());
        var before = desk.App.Placed[80].Frame;
        held.SetResult();
        await Task.Delay(200);
        Assert.That(desk.App.Placed[80].Frame, Is.EqualTo(before));
    }

    /// <summary>A schedule or a page says it, so nobody was talking.</summary>
    [Test, CancelAfter(30_000)]
    public async Task WhatNobodySaidIsNotAskedAbout()
    {
        var questions = new List<string>();
        using var desk = Asked("window: right: Notes", questions);
        await desk.Do("put my notes on the right side of the screen", afterReadingTheWeb: true);
        Assert.That(questions, Is.Empty);
        Assert.That(desk.Model.Requests, Is.EqualTo(1));
    }

    [Test, CancelAfter(30_000)]
    public async Task WhatThisComputerDoesByItselfIsNotAskedAbout()
    {
        var questions = new List<string>();
        using var desk = Asked("none", questions);
        await desk.Do("switch back to my desktop");
        Assert.That(questions, Is.Empty);
    }

    /// <summary>An app is not called twice, and the newest place counts.</summary>
    [Test, CancelAfter(30_000)]
    public async Task AWindowEndsWhereItWasWantedLast()
    {
        using var desk = Asked("none");
        var first = desk.Brain.Arranger.Move(new("Notes", WindowTileLayout.LeftHalf));
        var last = desk.Brain.Arranger.Move(new("Notes", WindowTileLayout.RightHalf));
        Assert.That(desk.Brain.Arranger.Move(new("Notes", WindowTileLayout.RightHalf)), Is.SameAs(last));
        await first.Result;
        Assert.That((await last.Result).Worked, Is.True);
        Assert.That(desk.App.Placed[80].Frame, Is.EqualTo(WindowArrangerTests.RightHalf));
    }
}
