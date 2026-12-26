using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;
using Piece = Benson.Tests.WritingModel.Piece;

namespace Benson.Tests;

/// <summary>A quick reply that only explains is thought about once, before the user hears it. See <see cref="HowTo"/>.</summary>
[TestFixture]
public sealed class HowToTests
{
    private const string Words = "Open the menu, then choose Wide.";
    private const string Tells = $$"""{"plan":"Answer only.","actions":[],"more_steps":false,"tells_how":true,"say":"{{Words}}"}""";
    private const string Nothing = """{"plan":"","actions":[],"more_steps":false,"say":""}""";
    private const string DoesIt = """{"plan":"Press it.","actions":[{"op":"press","target":"Wide"}],"more_steps":false}""";

    private static LoopTests.Desk Page(Func<int, Piece[]> answer, ReasoningEffortLevel effort = ReasoningEffortLevel.Lowest)
    {
        var desk = new LoopTests.Desk(answer);
        desk.State.ReasoningEffort = effort;
        desk.App.Set(Button("Wide", 100, 100));
        desk.App.WhenPressed = _ => desk.App.Add(Text("The page is wide", 100, 300));
        return desk;
    }

    [Test, CancelAfter(30_000)]
    public async Task ItIsThoughtAbout_AndThenDone_AndTheUserHearsNoExplanation()
    {
        using var desk = Page(n => [new(0, n == 1 ? Tells : DoesIt)]);
        var efforts = new List<string>();
        desk.Brain.Trace = (kind, text) => { if (kind == "ask") lock (efforts) efforts.Add(text.Split('\n')[0]); };

        var task = await desk.Do("can the page be made wider");

        Assert.That(desk.App.Pressed, Is.EqualTo(new[] { "Wide" }));
        Assert.That(desk.Replies, Is.Empty);
        Assert.That(efforts, Is.EqualTo(new[] { "turn 1, Lowest", "turn 1, Medium" }));
        Assert.That(desk.Model.Asked(2), Does.Contain("can the page be made wider").And.Contain(HowTo.Note));
        Assert.That(string.Join(" ", desk.Model.Messages(2).Select(m => m.Text)), Does.Not.Contain(Words), "words can come from a page, and here they would sound like Benson");
        Assert.That(task.Outcome, Is.EqualTo(TaskRunOutcome.Completed));
    }

    [Test, CancelAfter(30_000)]
    public async Task WhoWantsToLearnIt_HearsTheFirstWords_Once()
    {
        using var desk = Page(n => [new(0, n == 1 ? Tells : Nothing)]);
        await desk.Do("teach me how to make the page wider");
        Assert.That(desk.Model.Requests, Is.EqualTo(2));
        Assert.That(desk.Replies, Is.EqualTo(new[] { Words }));
        Assert.That(desk.App.Pressed, Is.Empty);
    }

    [Test, CancelAfter(30_000)]
    public async Task WhenTheSecondAnswerBreaksOff_TheFirstIsStillGood()
    {
        using var desk = Page(n => n == 1 ? [new(0, Tells)] : [new(0, """{"plan":"Pre"""), new(0, null)]);
        await desk.Do("can the page be made wider");
        Assert.That(desk.Replies, Is.EqualTo(new[] { Words }));
    }

    [Test, CancelAfter(30_000)]
    public async Task AReplyThatWasThoughtAbout_IsHeardAtOnce()
    {
        using var desk = Page(_ => [new(0, Tells)], ReasoningEffortLevel.Medium);
        await desk.Do("can the page be made wider");
        Assert.That(desk.Model.Requests, Is.EqualTo(1));
        Assert.That(desk.Replies.Last(), Is.EqualTo(Words));
    }

    [Test, CancelAfter(30_000)]
    public async Task AnAnswerToAQuestion_IsHeardAtOnce()
    {
        using var desk = Page(_ => [new(0, """{"plan":"","actions":[],"more_steps":false,"say":"It is eleven inches."}""")]);
        await desk.Do("how wide is a letter page");
        Assert.That(desk.Model.Requests, Is.EqualTo(1));
        Assert.That(desk.Replies.Last(), Is.EqualTo("It is eleven inches."));
    }

    [TestCase("""{"tells_how": true, "say":"First this."}""", true, "")]
    [TestCase("""{"tells_how":false,"say":"It is blue."}""", true, "It is blue.")]
    [TestCase("""{"actions":[{"tells_how":true}],"say":"It is blue."}""", true, "It is blue.")]
    [TestCase("""{"plan":"tells_how","say":"It is blue."}""", true, "It is blue.")]
    [TestCase("""{"tells_how":true,"say":"First this."}""", false, "First this.")]
    public void OnlyWordsThatTellHow_AreKeptBackWhileTheyAreWritten(string reply, bool holds, string streamed)
    {
        var scanner = new StreamingSayScanner(holds);
        Assert.That(string.Concat(reply.Select(c => scanner.Feed(c.ToString()))), Is.EqualTo(streamed));
        Assert.That(new StreamingSayScanner(holds).Feed(reply), Is.EqualTo(streamed));
    }
}
