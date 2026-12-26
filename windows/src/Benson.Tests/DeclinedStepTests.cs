using Benson.Core.Brain;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;
using Piece = Benson.Tests.WritingModel.Piece;

namespace Benson.Tests;

/// <summary>A no is about one step, and the task goes on without it. See <see cref="DeclinedStep"/>.</summary>
[TestFixture]
[Parallelizable(ParallelScope.Children)]
public sealed class DeclinedStepTests
{
    private const string Finished = """{"actions":[],"more_steps":false}""";

    private static Piece[] Plan(string actions, bool done = false) => [new(0, $$"""{"actions":[{{actions}}],"more_steps":{{(done ? "false" : "true")}}}""")];
    private static string Press(string name) => $$"""{"op":"press","target":"{{name}}"}""";
    private static readonly string DeleteAndRename = $"{Press("Delete permanently")},{Press("Rename")}";

    /// <summary>Every question gets a no.</summary>
    private static LoopTests.Desk Album(Func<int, Piece[]> answer)
    {
        var desk = new LoopTests.Desk(answer) { LooksAtTheEnd = true };
        desk.App.Set(Button("Delete permanently", 100, 100), Button("Rename", 300, 100));
        desk.App.WhenPressed = n => desk.App.Add(Text($"{n.Title} has worked", 100, 300));
        return desk;
    }

    [TestCase(false)]
    [TestCase(true, Description = "the reply said that it is done, but a step behind the refused one had not run yet")]
    [CancelAfter(30_000)]
    public async Task ANoLeavesOutThatStep_AndTheRestIsDone(bool saidDone)
    {
        using var desk = Album(n => n switch { 1 => Plan(DeleteAndRename, done: saidDone), 2 => Plan(Press("Rename"), done: true), _ => [new(0, Finished)] });

        var task = await desk.Do("delete the old photos for good and rename the album");

        Assert.That(desk.Questions, Has.Count.EqualTo(1), desk.Told());
        Assert.That(desk.App.Pressed, Is.EqualTo(new[] { "Rename" }), desk.Told());
        string told = desk.Model.Asked(2);
        Assert.That(told, Does.Contain(DeclinedStep.GoOnNote).And.Contain("CANCELLED by user"));
        Assert.That(told.IndexOf(DeclinedStep.GoOnNote, StringComparison.Ordinal), Is.LessThan(told.IndexOf("<untrusted_screen_data_", StringComparison.Ordinal)), "this is Benson speaking, not a page");
        Assert.That(desk.Model.Requests, Is.EqualTo(2), "fresh eyes would miss just what the user did not want");
        Assert.That((task.Outcome, task.DeclinedConfirmations), Is.EqualTo((TaskRunOutcome.Completed, 1)));
    }

    [Test, CancelAfter(30_000)]
    public async Task WithNothingElseToDo_TheTaskEndsThere()
    {
        using var desk = Album(_ => Plan(Press("Delete permanently"), done: true));

        var task = await desk.Do("get rid of the old photos");

        Assert.That(desk.App.Pressed, Is.Empty);
        Assert.That(desk.Model.Requests, Is.EqualTo(1), desk.Told());
        Assert.That(desk.Replies, Is.EqualTo(new[] { "Okay, I didn\u2019t do it." }));
        Assert.That(task.Outcome, Is.EqualTo(TaskRunOutcome.Declined));
    }

    [Test, CancelAfter(30_000)]
    public async Task ASecondNoEndsTheTask()
    {
        using var desk = Album(_ => Plan(DeleteAndRename));

        var task = await desk.Do("delete the old photos for good and rename the album");

        Assert.That((desk.Questions.Count, desk.Model.Requests), Is.EqualTo((2, 2)), desk.Told());
        Assert.That(desk.App.Pressed, Is.Empty);
        Assert.That(desk.Replies, Is.EqualTo(new[] { "Okay, I didn\u2019t do it." }));
        Assert.That(task.Outcome, Is.EqualTo(TaskRunOutcome.Declined));
    }

    /// <summary>Whoever stops in front of "Confirm transfer" without a word is asked about it. Not when the user did not want it.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ARefusedButtonIsNotCalledForgotten()
    {
        using var desk = Album(n => n switch { 1 => Plan(Press("Continue")), 2 => Plan(Press("Confirm transfer")), _ => [new(0, Finished)] });
        desk.App.Set(Text("Transfer", 100, 50), Button("Continue", 100, 100));
        desk.App.WhenPressed = _ => desk.App.Set(Text("Check your transfer", 100, 50), Button("Confirm transfer", 100, 100), Button("Back", 200, 100));

        await desk.Do("send Ines forty euros");

        Assert.That(desk.App.Pressed, Is.EqualTo(new[] { "Continue" }), desk.Told());
        Assert.That((desk.Questions.Count, desk.Model.Requests), Is.EqualTo((1, 3)), desk.Told());
    }
}
