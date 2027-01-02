using System.Collections.Concurrent;
using System.Text.Json;
using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.State;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;
using Piece = Benson.Tests.WritingModel.Piece;

namespace Benson.Tests;

/// <summary>Before "Done", the steps are held against the request, in words only. See <see cref="PartCheck"/>.</summary>
[TestFixture]
public sealed class PartCheckTests
{
    private static string Press(string name) => $$"""{"op":"press","target":"{{name}}"}""";
    private static Piece[] Last(params string[] names) => [new(0, $$"""{"plan":"","actions":[{{string.Join(',', names.Select(Press))}}],"more_steps":false}""")];
    private static readonly Piece[] Nothing = [new(0, """{"plan":"","actions":[],"more_steps":false}""")];

    /// <summary>Two buttons, and each press shows as a line of text. What the check is asked lands in <see cref="Asked"/>.</summary>
    private sealed class Rig : IDisposable
    {
        public Rig(Func<int, Piece[]> model, Func<string, Task<string?>> check, Func<string, double?>? jev = null)
        {
            Desk = new LoopTests.Desk(model) { LooksAtTheEnd = true };
            Desk.App.Set(Button("Red", 100, 100), Button("Blue", 300, 100));
            Desk.App.WhenPressed = n =>
            {
                Order.Enqueue(n.Title);
                Desk.App.Add(Text($"{n.Title} is on", 100, 300 + Desk.App.Pressed.Count * 40));
            };
            Desk.Brain.AskAboutParts = async (instructions, words) =>
            {
                Asked.Enqueue((instructions == PartCheck.AgainInstructions, words));
                return await check(instructions == PartCheck.AgainInstructions ? "again" : "first") is { } text ? new EarlyReply(text, 0, 0, 0) : null;
            };
            if (jev is not null) Desk.Brain.JudgeParts = (question, words) =>
            {
                Judged.Enqueue(words);
                return Task.FromResult(jev(question == PartCheck.AgainQuestion ? "again" : "first"));
            };
            Desk.State.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AppState.LiveStatusText) && Desk.State.LiveStatusText == "Done") Order.Enqueue("Done");
            };
        }

        public LoopTests.Desk Desk { get; }
        public ConcurrentQueue<(bool IsAgain, string Words)> Asked { get; } = new();
        public ConcurrentQueue<string> Judged { get; } = new();
        /// <summary>What was pressed, and when the bar said "Done".</summary>
        public ConcurrentQueue<string> Order { get; } = new();
        public void Dispose() => Desk.Dispose();
    }

    private static Func<string, Task<string?>> Says(string first, string? again = null) => which => Task.FromResult<string?>(which == "again" ? again : first);

    [Test, CancelAfter(30_000)]
    public async Task APartThatIsMissing_IsDoneBeforeTheUserHearsDone()
    {
        using var rig = new Rig(n => n switch { 1 => Last("Red"), 2 => Last("Blue"), _ => Nothing }, Says("missing", "missing"));
        Assert.That((await rig.Desk.Do("switch red on and switch blue on")).Outcome, Is.EqualTo(TaskRunOutcome.Completed));

        Assert.That(rig.Order.Take(2), Is.EqualTo(new[] { "Red", "Blue" }), "\"Done\" was not said in between");
        Assert.That(rig.Desk.Model.Asked(2), Does.Contain(PartCheck.Note));
        Assert.That(rig.Asked.Select(a => a.IsAgain), Is.EqualTo(new[] { false, true }), "it is asked about once in a task, so it never goes round in circles");
        Assert.That(rig.Asked.First().Words, Is.EqualTo("THE REQUEST: switch red on and switch blue on\n\nTHE STEPS:\n1. press Red -> OK"));
        Assert.That(rig.Asked.Last().Words, Does.Contain("\n1. press Red -> OK: ").And.EndsWith("NEW ON SCREEN SINCE THE LAST STEPS: no new controls"));
    }

    /// <summary>A spoken command was often asked about already while the user was still finishing it. That answer is checked too.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ASpokenCommandIsCheckedLikeATypedOne()
    {
        using var rig = new Rig(n => n switch { 1 => Last("Red"), 2 => Last("Blue"), _ => Nothing }, Says("missing", "missing"));
        rig.Desk.Brain.StartSpeculativeDraft("switch red on and switch blue on", false);
        await rig.Desk.Until(() => rig.Desk.Model.Requests == 1);
        await rig.Desk.Do("switch red on and switch blue on");
        Assert.That(rig.Order.Take(2), Is.EqualTo(new[] { "Red", "Blue" }));
        Assert.That(rig.Asked, Has.Count.EqualTo(2));
        Assert.That(rig.Desk.Model.Asked(2), Does.Contain(PartCheck.Note), "the first answer came from the question asked early");
    }

    [Test, CancelAfter(30_000)]
    public async Task TheSecondAnswerCounts()
    {
        using var rig = new Rig(n => n == 1 ? Last("Red") : Nothing, Says("missing", "complete"));
        await rig.Desk.Do("switch red on and leave blue as it is");
        Assert.That(rig.Desk.App.Pressed.Count, Is.EqualTo(1));
        Assert.That(rig.Desk.Model.Requests, Is.EqualTo(2), "the work and the last look");
        Assert.That(rig.Desk.Model.System(2), Does.StartWith("You check the work of an assistant"));
    }

    [Test, CancelAfter(30_000)]
    public async Task WhatIsComplete_EndsAsItAlwaysDid()
    {
        using var rig = new Rig(n => n == 1 ? Last("Red", "Blue") : Nothing, Says("complete"));
        await rig.Desk.Do("switch red on and switch blue on");
        Assert.That(rig.Asked, Has.Count.EqualTo(1));
        Assert.That(rig.Desk.Model.Requests, Is.EqualTo(2), "the work and the last look");
    }

    [Test, CancelAfter(30_000)]
    public async Task AButtonThatTheRequestNames_IsAskedAboutWithTheScreen()
    {
        using var rig = new Rig(n => n switch { 1 => Last("Red"), 2 => Last("Show details"), _ => Nothing }, Says("complete", "missing"));
        rig.Desk.App.WhenPressed = n =>
        {
            rig.Order.Enqueue(n.Title);
            if (n.Title == "Red") rig.Desk.App.Add(Button("Show details", 300, 300));
            else rig.Desk.App.Add(Text("Made of light", 100, 400));
        };
        await rig.Desk.Do("switch red on and show the details");
        Assert.That(rig.Order.Take(2), Is.EqualTo(new[] { "Red", "Show details" }));
        Assert.That(rig.Asked.Last().Words, Does.EndWith("NEW ON SCREEN SINCE THE LAST STEPS: button 'Show details'"));
    }

    [Test, CancelAfter(30_000)]
    public async Task WithoutAnAnswer_TheTaskEndsAsItAlwaysDid([Values] bool tooLate)
    {
        using var rig = new Rig(n => n == 1 ? Last("Red") : Nothing, async _ =>
        {
            if (!tooLate) return null;
            await Task.Delay(8_000);
            return "missing";
        });
        long from = Environment.TickCount64;
        var task = rig.Desk.Do("switch red on and that is all");
        await rig.Desk.Until(() => rig.Desk.App.Pressed.Count == 1 && !rig.Desk.Brain.HasRunningTask);
        Assert.That(Environment.TickCount64 - from, Is.LessThan(6_000));
        await task;
        Assert.That(rig.Desk.App.Pressed.Count, Is.EqualTo(1));
    }

    private static async Task<string?> Never(string _)
    {
        await Task.Delay(8_000);
        return "complete";
    }

    [Test, CancelAfter(30_000)]
    public async Task WhereJevIsSure_NobodyWaitsForTheOtherAnswer()
    {
        using var rig = new Rig(n => n switch { 1 => Last("Red"), 2 => Last("Blue"), _ => Nothing }, Never, _ => 0.97);
        long from = Environment.TickCount64;
        await rig.Desk.Do("switch red on and switch blue on");
        Assert.That(rig.Order.Take(2), Is.EqualTo(new[] { "Red", "Blue" }), "\"Done\" was not said in between");
        Assert.That(rig.Desk.Model.Asked(2), Does.Contain(PartCheck.Note));
        Assert.That(rig.Judged, Is.EqualTo(rig.Asked.Select(a => a.Words)), "both are told the same");
        Assert.That(Environment.TickCount64 - from, Is.LessThan(6_000));
    }

    [Test, CancelAfter(30_000)]
    public async Task WhereJevIsNotSure_TheOtherAnswerCounts([Values] bool isMissing)
    {
        using var rig = new Rig(n => n switch { 1 => Last("Red"), 2 => Last("Blue"), _ => Nothing }, Says(isMissing ? "missing" : "complete", "missing"), _ => 0.7);
        await rig.Desk.Do("switch red on and switch blue on");
        Assert.That(rig.Desk.App.Pressed.Count, Is.EqualTo(isMissing ? 2 : 1));
    }

    [Test, CancelAfter(30_000)]
    public async Task WhereNobodyElseIsAsked_OnlyASureJevCounts([Values(0.1, 0.7, 0.97)] double likelihood)
    {
        using var rig = new Rig(n => n switch { 1 => Last("Red"), 2 => Last("Blue"), _ => Nothing }, _ => Task.FromResult<string?>(null), _ => likelihood);
        await rig.Desk.Do("switch red on and switch blue on");
        Assert.That(rig.Desk.App.Pressed.Count, Is.EqualTo(likelihood > 0.9 ? 2 : 1));
    }

    [Test, CancelAfter(10_000)]
    public async Task TheFirstClearAnswerCounts()
    {
        static async Task<bool?> In(int ms, bool? answer) { await Task.Delay(ms); return answer; }
        Assert.That(await PartCheck.FirstClearAsync(In(0, null), In(60, true)), Is.True, "no answer is none");
        Assert.That(await PartCheck.FirstClearAsync(In(5_000, true), In(0, false)), Is.False);
        Assert.That(await PartCheck.FirstClearAsync(In(0, null), In(20, null)), Is.Null);
    }

    [TestCase(0.0, false)]
    [TestCase(0.29, false)]
    [TestCase(0.3, null)]
    [TestCase(0.89, null)]
    [TestCase(0.9, true)]
    [TestCase(1.0, true)]
    [TestCase(null, null)]
    public void InBetweenJevSaysNothing(double? likelihood, bool? isMissing) => Assert.That(PartCheck.IsMissing(likelihood), Is.EqualTo(isMissing));

    [Test]
    public void OnlyAPlaceThatStoresNothingMayJudge()
    {
        var body = JsonDocument.Parse(JevClient.BuildPartRequestJson(PartCheck.Question, "THE REQUEST: x")).RootElement;
        Assert.That(body.GetProperty("model").GetString(), Is.EqualTo(JevClient.OpenRouterModelId));
        Assert.That(body.GetProperty("state").GetString(), Is.EqualTo("THE REQUEST: x"));
        Assert.That((body.GetProperty("provider").GetProperty("data_collection").GetString(), body.GetProperty("provider").GetProperty("zdr").GetBoolean()), Is.EqualTo(("deny", true)));
        var asked = body.GetProperty("questions").GetProperty("part_missing");
        Assert.That((asked.GetProperty("type").GetString(), asked.GetProperty("instructions").GetString()), Is.EqualTo(("noul", PartCheck.Question)));
    }

    [Test, CancelAfter(30_000)]
    public async Task NobodyIsAsked_WhenTheUserIs()
    {
        using var rig = new Rig(n => n == 1 ? [new(0, $$"""{"plan":"","actions":[{{Press("Red")}}],"more_steps":false,"say":"Blue as well?"}""")] : Nothing, Says("missing", "missing"));
        await rig.Desk.Do("switch red on");
        Assert.That(rig.Asked, Is.Empty);
    }

    private static AXNodeSnapshot Link(string name) => Button(name, 100, 100) with { Role = "Hyperlink" };

    private static JsonElement Shared() => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestCases", "part-check.json"))).RootElement;

    [Test]
    public void TheMacAsksTheSame()
    {
        var shared = Shared();
        Assert.That(new[] { PartCheck.Instructions, PartCheck.AgainInstructions, PartCheck.Question, PartCheck.AgainQuestion, PartCheck.Note }, Is.EqualTo(new[] { "instructions", "again", "question", "againQuestion", "note" }.Select(n => shared.GetProperty(n).GetString())));
        foreach (var one in shared.GetProperty("steps").EnumerateArray())
            Assert.That(PartCheck.InWords(one.GetProperty("step").Deserialize<ActionStep>()!), Is.EqualTo(one.GetProperty("words").GetString()));
    }

    [Test]
    public void AButtonIsNamed_WhenAllItsWordsWereSaid()
    {
        foreach (var one in Shared().GetProperty("named").EnumerateArray())
        {
            string request = one.GetProperty("request").GetString()!, button = one.GetProperty("button").GetString()!;
            bool isNamed = one.GetProperty("is").GetBoolean();
            Assert.That(PartCheck.IsNamed(request, [Button(button, 100, 100)]), Is.EqualTo(isNamed), $"{button}: {request}");
            Assert.That(PartCheck.IsNamed(request, [Link(button)]), Is.EqualTo(isNamed), $"{button}: {request}");
            Assert.That(PartCheck.IsNamed(request, [Text(button, 100, 100)]), Is.False, "nobody can press that");
        }
    }

    [Test]
    public void AWholeNewPageIsNoSingleButton() =>
        Assert.That(PartCheck.IsNamed("open the news and continue", [Button("Continue", 100, 100), .. Enumerable.Range(1, 8).Select(i => Link($"Story {i}"))]), Is.False);

    [TestCase("missing", true)]
    [TestCase(" Missing.\n", true)]
    [TestCase("complete", false)]
    [TestCase("Nothing is missing, it is complete", false)]
    [TestCase("", false)]
    public void OnlyAClearMissingIsOne(string answer, bool isMissing) => Assert.That(PartCheck.IsMissing(answer), Is.EqualTo(isMissing));

    [Test]
    public void ANumberIsToldWithItsName_AndWhatIsSaidToo()
    {
        var seen = new[] { Button("Direct only", 100, 100) with { Number = 7 } };
        Assert.That(
            PartCheck.Words("only direct ones", [new(new ActionStep { Op = "press", Target = "Flights" }, true, "Pressed  Link\n\"Flights\"")], [new ActionStep { Op = "click", Id = 7 }], seen, "Only direct flights now."),
            Is.EqualTo("THE REQUEST: only direct ones\n\nTHE STEPS:\n1. press Flights -> OK: Pressed Link \"Flights\"\n2. click #7 'Direct only' -> OK\n\nWITH THE LAST STEPS IT TELLS THE USER (telling counts as done, claims about steps do not): Only direct flights now."));
    }

    [TestCase(OpenRouterCatalog.DeepSeekFlashModel, true)]
    [TestCase(OpenRouterCatalog.HaikuModel, false)]
    [TestCase("openai/gpt-6.1-terra", false)]
    [TestCase(null, false)]
    public void OnlyTheModelThatAnswersAtOnceIsAsked(string? model, bool isAsked) => Assert.That(PartCheck.IsFor(model), Is.EqualTo(isAsked));

    [Test]
    public void ItThinksALittle_WhereOtherShortQuestionsDoNot()
    {
        var body = EarlyQuestionClient.Body(PartCheck.Instructions, "x", PartCheck.Tokens, "deepseek/deepseek-v4.1-flash-1214", "low");
        Assert.That(((string?)body["reasoning_effort"], body["reasoning"], body["temperature"]), Is.EqualTo(("low", (object?)null, (object?)null)));
        Assert.That((bool?)EarlyQuestionClient.Body("x", "x", 20, "deepseek/deepseek-v4.1-flash-1214")["reasoning"]!["enabled"], Is.False);
    }
}
