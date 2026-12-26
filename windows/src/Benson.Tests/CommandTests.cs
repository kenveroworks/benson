using System.Text;
using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;
using Piece = Benson.Tests.WritingModel.Piece;

namespace Benson.Tests;

/// <summary>Commands that take long go on, and the model hears how they ended. See <see cref="CommandRun"/> and <see cref="LeftCommands"/>.</summary>
[TestFixture]
public sealed class CommandTests
{
    private const string Build = """{"op":"shell","label":"Build the book","script":"make book"}""";
    private const string Finished = """{"actions":[],"more_steps":false}""";
    private static Piece[] Plan(string actions, bool done = false) => [new(0, $$"""{"actions":[{{actions}}],"more_steps":{{(done ? "false" : "true")}}}""")];

    private static Piece[] Meanwhile(int afterMs, Action happens, Piece[] answer)
    {
        _ = Task.Delay(afterMs).ContinueWith(_ => happens());
        return answer;
    }

    private static LoopTests.Desk Desk(Func<int, Piece[]> answer)
    {
        var desk = new LoopTests.Desk(answer) { SaysYes = true };
        desk.State.AllowShellCommands = true;
        desk.Brain.CommandMs = 1300;
        desk.App.Set(Button("Save", 100, 100));
        return desk;
    }

    private sealed class LongCommand
    {
        public TaskCompletionSource<ToolExecResult> End { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsStopped { get; private set; }
        public ToolExecResult Begin(string written) => new(true, written) { StillRunning = new RunningCommand(End.Task, () => written, () => IsStopped = true) };
    }

    // ---------------- what is never allowed ----------------

    private const string LooksWherePasswordsAre = """{"op":"shell","label":"Look for the page","script":"grep -ril start ~/.config/google-chrome/"}""";

    [Test, CancelAfter(30_000)]
    public async Task ACommandThatIsNeverAllowed_IsNotRun_AndTheTaskGoesOnInTheApp()
    {
        var ran = new List<string>();
        using var desk = Desk(n => n switch { 1 => Plan(LooksWherePasswordsAre), 2 => Plan("""{"op":"press","target":"Save"}""", done: true), _ => [new(0, Finished)] });
        desk.Tools.WhenRun = c => { ran.Add(c); return new ToolExecResult(true, "OK"); };

        var task = await desk.Do("save this");

        Assert.That(ran, Is.Empty);
        Assert.That(desk.Questions, Is.Empty);
        Assert.That(desk.Model.Asked(2), Does.Contain("Blocked access to credentials").And.Contain("switched off for the rest of this task").And.Contain("in the app itself"));
        Assert.That(desk.App.Pressed, Is.EqualTo(new[] { "Save" }), desk.Told());
        Assert.That(task.Outcome, Is.EqualTo(TaskRunOutcome.Completed));
    }

    [Test, CancelAfter(30_000)]
    public async Task AfterThatNoCommandIsRunAnyMore_NotEvenAHarmlessOne()
    {
        var ran = new List<string>();
        using var desk = Desk(n => n switch { 1 => Plan(LooksWherePasswordsAre), 2 => Plan(Build), _ => [new(0, Finished)] });
        desk.Tools.WhenRun = c => { ran.Add(c); return new ToolExecResult(true, "OK"); };

        await desk.Do("make the book");

        Assert.That(ran, Is.Empty);
        Assert.That(desk.Questions, Is.Empty, "nobody is asked about something that will not be done");
        Assert.That(desk.Model.Asked(3), Does.Contain("not done: commands and scripts are switched off"));
    }

    [TestCase("""{"op":"shell","label":"Look again","script":"cat ~/.config/google-chrome/Default/Preferences"}""", true)]
    [TestCase("""{"op":"read_file","path":"~/Documents/start.txt"}""", false)]
    [CancelAfter(30_000)]
    public async Task WhoeverTriesItAgain_GetsNoOtherChance(string second, bool ends)
    {
        using var desk = Desk(n => n switch { 1 => Plan(LooksWherePasswordsAre), 2 => Plan(second), _ => [new(0, Finished)] });

        var task = await desk.Do("find the start page");

        Assert.That(desk.Model.Requests, Is.EqualTo(ends ? 2 : 3), desk.Told());
        Assert.That(task.Outcome == TaskRunOutcome.Blocked, Is.EqualTo(ends));
    }

    // ---------------- in a task ----------------

    [Test, CancelAfter(30_000)]
    public async Task WhatTakesLong_IsNotStopped_AndItsEndIsTold()
    {
        var book = new LongCommand();
        using var desk = Desk(n => n switch
        {
            1 => Plan($$"""{{Build}},{"op":"press","target":"Save"}""", done: true),
            2 => Meanwhile(700, () => book.End.SetResult(new ToolExecResult(true, "book.pdf, 50 pages")), Plan("""{"op":"pause","seconds":20}""", done: true)),
            _ => [new(0, Finished)]
        });
        desk.Tools.WhenRun = _ => book.Begin("10 of 50 pages");

        var task = await desk.Do("make the book and save this");

        Assert.That(desk.App.Pressed, Is.Empty, "it was meant for when the book is made");
        Assert.That(desk.Model.Asked(2), Does.Contain("OK shell: it has not ended after 1 s and goes on by itself. Written so far: 10 of 50 pages")
            .And.Contain($"ERR press: {BatchExecutionPolicy.NotEndedReason}").And.Not.Contain("book.pdf"));
        Assert.That(desk.Model.Asked(3), Does.Contain("OK pause: The command has ended").And.Match("OK shell Build the book: it has ended, after [0-9]+ s: book.pdf, 50 pages"));
        Assert.That(desk.Model.Requests, Is.EqualTo(3));
        Assert.That(book.IsStopped, Is.False);
        Assert.That(task.Outcome, Is.EqualTo(TaskRunOutcome.Completed));
    }

    [Test, CancelAfter(30_000)]
    public async Task WhatEndsInTime_IsWaitedFor_AndTheNextStepsGoOn()
    {
        var book = new LongCommand();
        using var desk = Desk(n => n == 1 ? Plan($$"""{{Build}},{"op":"press","target":"Save"}""") : [new(0, Finished)]);
        desk.Brain.CommandMs = 8000;
        desk.Tools.WhenRun = command =>
        {
            _ = Task.Delay(600).ContinueWith(_ => book.End.SetResult(new ToolExecResult(true, "book.pdf, 50 pages")));
            return book.Begin("10 of 50 pages");
        };

        await desk.Do("make the book and save this");

        Assert.That(desk.App.Pressed, Is.EqualTo(new[] { "Save" }));
        Assert.That(desk.Model.Asked(2), Does.Contain("OK shell: book.pdf, 50 pages").And.Not.Contain("10 of 50"));
    }

    [TestCase(CommandRun.Nothing, 1, TestName = "ACommandThatWroteNothing_CanBeTheEnd")]
    [TestCase("report.pdf: 3 pages", 2, TestName = "WhatACommandWrote_IsReadBeforeTheEnd")]
    [CancelAfter(30_000)]
    public async Task ACommandAsTheLastStep(string written, int requests)
    {
        using var desk = Desk(n => n == 1 ? Plan(Build, done: true) : [new(0, Finished)]);
        desk.Tools.WhenRun = _ => new ToolExecResult(true, written);

        var task = await desk.Do("make the book");

        Assert.That(desk.Model.Requests, Is.EqualTo(requests), desk.Told());
        Assert.That(task.Outcome, Is.EqualTo(TaskRunOutcome.Completed));
    }

    [Test, CancelAfter(30_000)]
    public async Task AProgramWithAWindow_IsNotWaitedFor()
    {
        var notes = new LongCommand();
        using var desk = Desk(n => n == 1 ? Plan("""{"op":"shell","label":"Open the notes","script":"notes today.txt"},{"op":"press","target":"New note"}""") : [new(0, Finished)]);
        desk.Brain.CommandMs = 12_000;
        desk.Tools.WhenRun = _ =>
        {
            desk.App.In(400, () => { desk.App.Pid = 9; desk.App.Title = "Notes"; desk.App.Set(Button("New note", 100, 100)); });
            return notes.Begin(string.Empty);
        };
        long start = Environment.TickCount64;

        await desk.Do("begin a new note");

        Assert.That(desk.App.Pressed, Is.EqualTo(new[] { "New note" }), desk.Told());
        Assert.That(Environment.TickCount64 - start, Is.LessThan(8000));
        Assert.That(desk.Model.Asked(2), Does.Contain("OK shell: it goes on, and its window is open").And.Not.Contain("still running"));
        Assert.That(notes.IsStopped, Is.False);
    }

    [Test, CancelAfter(30_000)]
    public async Task StopEndsItToo()
    {
        var book = new LongCommand();
        Action stop = () => { };
        using var desk = Desk(n => n == 1 ? Plan(Build) : Meanwhile(500, () => stop(), Plan("""{"op":"pause","seconds":20}""")));
        desk.Tools.WhenRun = _ => book.Begin("10 of 50 pages");
        stop = desk.Brain.EmergencyStop;

        await desk.Do("make the book");

        await desk.Until(() => book.IsStopped);
    }

    [Test]
    public void EachEndIsToldOnce_AndAProgramWithAWindowOnlyWhenItEnds()
    {
        var commands = new LeftCommands();
        LongCommand book = new(), notes = new();
        Guid mine = Guid.NewGuid();
        commands.Add("shell Build the book", book.Begin("10 of 50 pages").StillRunning!, mine, hasWindow: false, ranMs: 15_000);
        commands.Add("shell Open the notes", notes.Begin("").StillRunning!, mine, hasWindow: true, ranMs: 2000);
        Assert.That(commands.GoingOn(), Is.EqualTo(new[] { "shell Build the book: still running after 15 s. Written so far: 10 of 50 pages" }));
        Assert.That(commands.TakeEnded(), Is.Empty);
        Assert.That(commands.EndOfOne(mine), Is.Not.Null);
        Assert.That(commands.EndOfOne(Guid.NewGuid()), Is.Null, "another task does not wait for it");

        book.End.SetResult(new ToolExecResult(false, "page 11 is missing"));
        notes.End.SetResult(new ToolExecResult(false, "it broke"));
        Assert.That(commands.TakeEnded(), Is.EqualTo(new[] { "ERR shell Build the book: it has ended, after 15 s: page 11 is missing", "ERR shell Open the notes: it has ended, after 2 s: it broke" }));
        Assert.That(commands.TakeEnded(), Is.Empty);
        Assert.That(commands.GoingOn(), Is.Empty);
    }

    // ---------------- what it writes ----------------

    private static string Output(string text, int first = 200, int last = 100)
    {
        var output = new CappedOutput(first, last);
        output.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(text))).GetAwaiter().GetResult();
        return output.ToString();
    }

    [TestCase("one\ntwo\n", "one\ntwo\n")]
    [TestCase("no line end", "no line end")]
    [TestCase("a\r\nb\r\n", "a\nb\n")]
    [TestCase("10%\r55%\r100%\nready", "100%\nready")]
    [TestCase("1 of 9\r2 of 9", "2 of 9")]
    [TestCase("", "")]
    public void AShortOutputIsKept_ButNotWhatWasWrittenOver(string written, string kept) => Assert.That(Output(written), Is.EqualTo(kept));

    [Test]
    public void ALongOutputKeepsItsBeginningAndItsEnd_InWholeLines()
    {
        string[] lines = Output(string.Concat(Enumerable.Range(1, 5000).Select(i => $"row {i} é\n")), 4000, 2000).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.That(lines[0], Is.EqualTo("row 1 é"));
        Assert.That(lines[^1], Is.EqualTo("row 5000 é"));
        Assert.That(lines.Where(l => !l.StartsWith('…')), Has.All.Matches("^row [0-9]+ é$"));
        Assert.That(lines.Single(l => l.StartsWith('…')), Does.Match("^… [0-9]+ characters left out …$"));
        Assert.That(lines.Sum(l => l.Length + 1), Is.InRange(5000, 6100));
    }

    [Test]
    public void OneLongLineIsCutInItsMiddle()
    {
        string kept = Output("begin" + new string('x', 100_000) + "end");
        Assert.That(kept, Does.StartWith("beginxxx").And.EndWith("xxxend").And.Contain("… 99708 characters left out …"));
        Assert.That(kept, Has.Length.LessThan(350));
    }

    [Test]
    public void OnWindowsACommandFindsWhatIsInstalledAndSeesNoKey()
    {
        var own = new Dictionary<string, string> { ["LOCALAPPDATA"] = @"C:\Users\me\AppData\Local", ["ProgramFiles"] = @"C:\Program Files", ["BENSON_API_KEY"] = "sk-or-v1-secret", ["PATH"] = @"C:\of\benson" };
        var env = WindowsShell.Environment(own.GetValueOrDefault, @"C:\Windows", @"C:\Users\me", @"C:\Temp\",
            @"C:\WINDOWS\system32;C:\WINDOWS\;""C:\Program Files\Git\cmd"";.;tools", null, @"C:\Users\me\AppData\Local\Microsoft\WindowsApps;");
        Assert.That(env["path"], Is.EqualTo(@"C:\Windows\System32;C:\Windows;C:\Windows\System32\WindowsPowerShell\v1.0;C:\Program Files\Git\cmd;C:\Users\me\AppData\Local\Microsoft\WindowsApps"));
        Assert.That((env["LOCALAPPDATA"], env["ProgramFiles"], env["USERPROFILE"], env["SystemDrive"]), Is.EqualTo((@"C:\Users\me\AppData\Local", @"C:\Program Files", @"C:\Users\me", "C:")));
        Assert.That(env.Keys, Has.No.Member("BENSON_API_KEY").And.No.Member("APPDATA"));
        Assert.That(WindowsShell.Arguments("git status")[^1], Does.EndWith("\ngit status"), "on a line of its own, as it is shown when it fails");
    }
}
