using NUnit.Framework;
using static Benson.Tests.WritingModel;

namespace Benson.Tests;

// A message to an AI agent in a terminal that tells what stands before its cursor.
public sealed partial class LoopTests
{
    private const string Prompt = "On it.\n\u276F ", Message = "Try the build again";
    private const string TypesAndSends = """{"op":"type_text","text":"Try the build again"},{"op":"key","key":"return"}""";

    /// <param name="shownAfter">So many milliseconds the program needs to show what was typed.</param>
    /// <param name="takesEnter">What stands before the cursor after the first Enter, the second one and so on. The last one stays.</param>
    private static Desk Terminal(string title, Func<int, Piece[]> answer, int shownAfter, params string[] takesEnter)
    {
        var desk = new Desk(answer) { SaysYes = true };
        (desk.App.AppName, desk.App.Title, desk.App.BeforeCursor) = ("Windows Terminal", title, Prompt);
        int enters = 0;
        void Enter()
        {
            string then = takesEnter[Math.Min(enters++, takesEnter.Length - 1)];
            desk.App.In(30, () => desk.App.BeforeCursor = then);
        }
        desk.Input.WhenTyped = text =>
        {
            desk.App.Picture++;
            if (text == "\n") Enter();
            else desk.App.In(shownAfter, () => desk.App.BeforeCursor += text.TrimEnd('\n'));
        };
        desk.Input.WhenKey = _ => Enter();
        return desk;
    }

    private const string Agent = "notes \u2014 claude \u2014 90x41", Shell = "notes \u2014 zsh \u2014 90x41";

    /// <summary>Enter that comes together with the text is a part of the text for some agents.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ALineBreakBehindAMessageWaitsUntilTheTerminalShowsTheMessage()
    {
        using var desk = Terminal(Agent, _ => Plan("""{"op":"type_text","text":"Try the build again\n"}""", done: true), shownAfter: 300, Prompt);
        string? atEnter = null;
        var typed = desk.Input.WhenTyped!;
        desk.Input.WhenTyped = text =>
        {
            if (text == "\n") atEnter = desk.App.BeforeCursor;
            typed(text);
        };

        await desk.Do("ship it", afterReadingTheWeb: true);

        Assert.That(desk.Input.Typed, Is.EqualTo(new[] { Message, "\n" }), desk.Told());
        Assert.That(atEnter, Is.EqualTo(Prompt + Message));
        Assert.That(desk.Shown, Is.EqualTo(new[] { Message }));
    }

    /// <summary>A long text can be shown as "[Pasted text]". It is there as soon as that stays as it is.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ATextThatIsShownAsSomethingElseHasArrivedToo()
    {
        using var desk = Terminal(Agent, _ => Plan("""{"op":"type_text","text":"Try the build again\n"}""", done: true), shownAfter: 0, Prompt);
        long typedAt = 0, brokeAt = 0;
        desk.Input.WhenTyped = text =>
        {
            if (text == "\n") brokeAt = Environment.TickCount64;
            else (desk.App.BeforeCursor, typedAt) = (Prompt + "[Pasted text #1]", Environment.TickCount64);
        };

        await desk.Do("ship it", afterReadingTheWeb: true);

        Assert.That(brokeAt - typedAt, Is.InRange(100, 900), desk.Told());
    }

    [Test, CancelAfter(30_000)]
    public async Task AMessageThatStillStandsAfterEnterIsSentOnceMore()
    {
        using var desk = Terminal(Agent, _ => Plan(TypesAndSends, done: true), shownAfter: 50, Prompt + Message, Prompt);

        await desk.Do("ship it", afterReadingTheWeb: true);

        Assert.That(desk.Input.Keys, Is.EqualTo(new[] { "return", "return" }), desk.Told());
        Assert.That(desk.Shown, Is.EqualTo(new[] { Message }), "it is the same message, in the same place, that was just allowed to go");
    }

    [TestCase(Agent, Prompt, Description = "it went")]
    [TestCase(Agent, Prompt + Message + "\n", Description = "it went, and nobody has answered yet")]
    [TestCase(Agent, "\u276F Try the build again\n\nDo you want to run this?\n\u276F 1. Yes", Description = "a question of the agent")]
    [TestCase(Shell, Prompt + Message, Description = "a shell")]
    [TestCase("\u2733 Tests", Prompt + Message, Description = "nobody knows what runs there")]
    [CancelAfter(30_000)]
    public async Task ASecondEnterIsNotPressedOnAGuess(string title, string after)
    {
        using var desk = Terminal(title, _ => Plan(TypesAndSends, done: true), shownAfter: 50, after);

        await desk.Do("ship it", afterReadingTheWeb: true);

        Assert.That(desk.Input.Keys, Is.EqualTo(new[] { "return" }), desk.Told());
    }

    /// <summary>Where the terminal does not tell, everything is as if nobody had asked it: one text, one Enter.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ATerminalThatDoesNotTellGetsOneEnter()
    {
        using var desk = Terminal(Agent, _ => Plan(TypesAndSends, done: true), shownAfter: 0, Prompt);
        desk.App.BeforeCursor = null;
        desk.Input.WhenTyped = null;
        desk.Input.WhenKey = null;

        await desk.Do("ship it", afterReadingTheWeb: true);

        Assert.That(desk.Input.Typed, Is.EqualTo(new[] { Message }));
        Assert.That(desk.Input.Keys, Is.EqualTo(new[] { "return" }), desk.Told());
    }

    /// <summary>The agent took neither of the two. What Enter sends next is the same message, so the user sees it again.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ALaterEnterIsJudgedByTheMessageThatStillStands()
    {
        using var desk = Terminal(Agent, turn => turn switch
        {
            1 => Plan(TypesAndSends),
            2 => Plan("""{"op":"press","target":"Nothing"}"""),
            3 => Plan("""{"op":"key","key":"return"}""", done: true),
            _ => [new(0, Finished)]
        }, shownAfter: 50, Prompt + Message, Prompt + Message, Prompt);

        await desk.Do("ship it", afterReadingTheWeb: true);

        Assert.That(desk.Input.Keys, Is.EqualTo(new[] { "return", "return", "return" }), desk.Told());
        Assert.That(desk.Shown, Is.EqualTo(new[] { Message, Message }), string.Join(" | ", desk.Questions));
    }

    [Test, CancelAfter(30_000)]
    public async Task AStopWhileItWaitsPressesNothingMore()
    {
        using var desk = Terminal(Agent, _ => Plan(TypesAndSends, done: true), shownAfter: 50, Prompt + Message);
        var enter = desk.Input.WhenKey!;
        desk.Input.WhenKey = key =>
        {
            enter(key);
            _ = Task.Run(async () => { await Task.Delay(200); desk.Brain.EmergencyStop(); });
        };

        desk.Brain.HandleUserCommand("ship it", fromOpenSession: false, preserveTaintSkipHostSeed: true);
        await desk.Until(() => desk.Input.Keys.Count > 0);
        await Task.Delay(1500);

        Assert.That(desk.Input.Keys, Is.EqualTo(new[] { "return" }));
    }
}
