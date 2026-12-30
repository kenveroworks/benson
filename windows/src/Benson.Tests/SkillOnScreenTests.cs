using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;
using Piece = Benson.Tests.WritingModel.Piece;

namespace Benson.Tests;

/// <summary>Skills from the user's words to the app and back, with the real orchestrator: every step passes the same gate as any other.</summary>
[TestFixture]
[Parallelizable(ParallelScope.Children)]
public sealed class SkillOnScreenTests
{
    private const string Finished = """{"say":"Done.","actions":[],"more_steps":false}""";

    private static Piece[] Plan(string actions, bool done = false) => [new(0, $$"""{"actions":[{{actions}}],"more_steps":{{(done ? "false" : "true")}}}""")];
    private static string Press(string name) => $$"""{"op":"press","target":"{{name}}"}""";
    private static SemanticStep Click(string name) => new("press") { Label = name, Role = "Button", App = "App" };

    /// <summary>A desk with skills on it. They are kept in a folder that goes with the desk.</summary>
    private sealed class Desk : IDisposable
    {
        private readonly string _file = Path.Combine(Path.GetTempPath(), $"benson-skills-{Guid.NewGuid():N}.json");
        public LoopTests.Desk On { get; }
        public SkillStore Store { get; }
        public SkillRecorder Recorder { get; }

        public Desk(Func<int, Piece[]>? answer = null, bool saysYes = false)
        {
            On = new LoopTests.Desk(answer ?? (static _ => [new(0, Finished)])) { SaysYes = saysYes };
            Store = new SkillStore(_file, () => On.State.UsesSkills);
            Recorder = new SkillRecorder(() => On.State.UsesSkills);
            On.Brain.Skills = new SkillAssistant(Store, Recorder);
        }

        public async Task<TaskRunSummary> Say(string command)
        {
            var finished = new TaskCompletionSource<TaskRunSummary>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Done(TaskRunSummary task) => finished.TrySetResult(task);
            On.Brain.TaskFinished += Done;
            try
            {
                On.Brain.HandleUserCommand(command, fromOpenSession: false);
                return await finished.Task.WaitAsync(TimeSpan.FromSeconds(20));
            }
            catch (TimeoutException) { throw new TimeoutException($"\u201C{command}\u201D did not finish\n{Log()}"); }
            finally { On.Brain.TaskFinished -= Done; }
        }

        public string Log() => string.Join('\n', On.State.GetRecentLog());

        public void Dispose()
        {
            On.Dispose();
            File.Delete(_file);
        }
    }

    [Test, CancelAfter(30_000)]
    public async Task ItsNameRunsItWithoutTheModel_AndTheBarSaysWhichOne()
    {
        using var desk = new Desk();
        var bar = new List<(string, string)>();
        desk.On.State.PropertyChanged += (_, _) => { lock (bar) bar.Add((desk.On.State.LiveStatusText, desk.On.State.LiveStatusTarget)); };
        desk.Store.Save("two pauses", [new("wait_ms"), new("wait_ms")]);

        var task = await desk.Say("two pauses");

        lock (bar) Assert.That(bar, Does.Contain(("Loaded", "two pauses")), desk.Log());
        Assert.That(desk.Recorder.Entries[^1].SkillName, Is.EqualTo("two pauses"));
        Assert.That(desk.Log(), Does.Contain("Skill \"two pauses\": 2 steps in"));
        Assert.That(desk.On.Replies, Is.Empty);
        Assert.That(desk.On.Model.Requests, Is.Zero);
        Assert.That(task.Outcome, Is.EqualTo(TaskRunOutcome.Completed));
    }

    [Test, CancelAfter(30_000)]
    public async Task AnAddressThatIsNoneStopsIt()
    {
        using var desk = new Desk();
        // Nobody is signed in, and a plan never falls back to a key: there is no model that could finish the rest.
        desk.On.State.ProviderChoice = LLMProviderChoice.ChatGPT;
        desk.Store.Save("bad link", [new("wait_ms"), new("open_url") { Url = "file:///etc/passwd", Asked = true }]);

        var task = await desk.Say("run bad link");

        Assert.That(desk.On.Replies.LastOrDefault(), Does.StartWith("\u201Cbad link\u201D stopped at step 2:"), desk.Log());
        Assert.That(desk.Recorder.Entries.Select(static e => e.SkillName), Has.None.EqualTo("bad link"), "a skill that was stopped has not run");
        Assert.That(desk.On.Tools.Opened, Is.Empty);
        Assert.That(desk.On.Model.Requests, Is.Zero);
        Assert.That(task.Outcome, Is.EqualTo(TaskRunOutcome.Stopped));
    }

    /// <summary>A plan is what the user chose: without its sign-in nothing goes to a key that happens to be there.</summary>
    [Test, CancelAfter(30_000)]
    public async Task WhoeverIsNotSignedInToThePlanIsToldSo()
    {
        using var desk = new Desk();
        desk.On.State.ProviderChoice = LLMProviderChoice.ChatGPT;

        await desk.Say("sort these notes by their length");

        Assert.That(desk.On.Model.Requests, Is.Zero);
        Assert.That(desk.Log() + desk.On.State.LastErrorMessage, Does.Contain("Sign in to ChatGPT"));
    }

    /// <summary>Show it once, give it a name, say the name.</summary>
    [Test, CancelAfter(60_000)]
    public async Task WhatWasDoneByVoiceIsSavedAndDoneAgain()
    {
        using var desk = new Desk(n => n == 1 ? Plan(Press("Archive"), done: true) : [new(0, Finished)]);
        void Show() => desk.On.App.Set(Button("Archive", 100, 100), Button("Reply", 200, 100));
        Show();
        desk.On.App.WhenPressed = _ => desk.On.App.Set(Text("Archived", 100, 300));
        await desk.Say("put this one away");
        Assert.That(desk.On.App.Pressed, Is.EqualTo(new[] { "Archive" }), desk.Log());

        await desk.Say("save that as a skill called tidy desk");
        Assert.That(desk.Store.All().Select(static s => s.Name), Is.EqualTo(new[] { "tidy desk" }), string.Join(" | ", desk.On.Replies) + "\n" + desk.Log());
        int requests = desk.On.Model.Requests;

        Show();
        var task = await desk.Say("tidy desk");
        Assert.That(desk.On.App.Pressed, Is.EqualTo(new[] { "Archive", "Archive" }), desk.Log());
        Assert.That(desk.On.Model.Requests, Is.EqualTo(requests), "it needs no model");
        Assert.That(task.Outcome, Is.EqualTo(TaskRunOutcome.Completed));
    }

    /// <summary>A step that sends asks each time, also in a skill the user made. A no ends the skill.</summary>
    [TestCase(true)]
    [TestCase(false)]
    [CancelAfter(30_000)]
    public async Task AStepThatSendsAsks(bool isWanted)
    {
        using var desk = new Desk(saysYes: isWanted);
        desk.On.App.Set(Text("Dear all, the new times are ready.", 100, 60), Button("Send", 100, 100), Button("Close", 200, 100));
        desk.Store.Save("mail them", [Click("Send"), Click("Close")]);

        var task = await desk.Say("mail them");

        Assert.That(desk.On.Questions, Has.Count.EqualTo(1), desk.Log());
        Assert.That(desk.On.App.Pressed, Is.EqualTo(isWanted ? new[] { "Send", "Close" } : []), desk.Log());
        Assert.That(task.Outcome, Is.EqualTo(isWanted ? TaskRunOutcome.Completed : TaskRunOutcome.Declined));
        Assert.That(desk.On.Model.Requests, Is.Zero, "a no is no reason to try another way");
    }

    /// <summary>A button that is gone: the model gets the rest, and is told what is done already.</summary>
    [Test, CancelAfter(60_000)]
    public async Task WhereItGetsStuckTheModelFinishesIt()
    {
        using var desk = new Desk(n => n switch { 1 => Plan($"{Press("Weekly")},{Press("Share a copy")}", done: true), _ => [new(0, Finished)] });
        desk.On.App.Set(Button("Weekly", 100, 100), Button("Share a copy", 200, 100));
        desk.Store.Save("weekly report", [Click("Weekly"), Click("Download a copy")]);

        await desk.Say("weekly report");

        Assert.That(desk.On.App.Pressed[0], Is.EqualTo("Weekly"), desk.Log());
        Assert.That(desk.On.App.Pressed, Does.Contain("Share a copy"));
        Assert.That(desk.On.Model.Asked(1), Does.Contain("weekly report").And.Contain("Download a copy"));
        Assert.That(desk.Log(), Does.Contain("needs a look at step 2"));
        Assert.That(desk.Store.All()[0].FailureCount, Is.EqualTo(1));
    }

    /// <summary>A skill that is described is written by the model, checked by Benson, and told in Benson's own words.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ADescribedSkillIsSavedAndToldBack()
    {
        using var desk = new Desk(static _ => Plan("""{"op":"save_skill","target":"morning setup","arguments_json":"{\"steps\":[{\"op\":\"open_app\",\"target\":\"Notes\"},{\"op\":\"open_url\",\"url\":\"https://news.example.com\"}]}"}""", done: true));

        await desk.Say("make a skill called morning setup that opens Notes and then news.example.com");

        Assert.That(desk.Store.All().Select(static s => (s.Name, s.Steps.Count)), Is.EqualTo(new[] { ("morning setup", 2) }), string.Join(" | ", desk.On.Replies) + "\n" + desk.Log());
        Assert.That(desk.On.Replies.LastOrDefault(), Does.Contain("morning setup"));
        Assert.That(desk.On.Tools.Opened, Is.Empty, "describing a step does not do it");
    }

    [Test, CancelAfter(60_000)]
    public async Task SwitchedOffNothingRunsAndTheModelIsNotToldOfThem()
    {
        using var desk = new Desk();
        desk.On.App.Set(Button("Save", 100, 100));
        desk.Store.Save("tidy desk", [Click("Save")]);
        desk.On.State.UsesSkills = false;

        await desk.Say("tidy desk");
        await desk.Say("put the pens in the drawer on the left");

        Assert.That(desk.On.App.Pressed, Is.Empty);
        Assert.That(desk.On.Model.Whole(1), Does.Contain("open_url").And.Not.Contain("save_skill").And.Not.Contain("arguments_json"));
        Assert.That(desk.Recorder.Entries, Is.Empty);
        desk.On.State.UsesSkills = true;
        Assert.That(desk.Store.All(), Has.Count.EqualTo(1), "it is kept");
        await desk.Say("put the pencils in the drawer on the left");
        Assert.That(desk.On.Model.Whole(desk.On.Model.Requests), Does.Contain("save_skill"));
    }

    // ---------------- at a set time ----------------

    [Test]
    public void OnlyASkillTheUserNamedStartsAsTheirOwnWords()
    {
        using var desk = new Desk();
        desk.Store.Save("morning setup", [new("open_app") { Target = "Calendar" }]);
        string? Call(string command, string said) => SkillAssistant.CallIn(command, [said], desk.Store);
        Assert.That(Call("run morning setup", "every weekday at 9 run morning setup"), Is.EqualTo("run morning setup"));
        Assert.That(Call("start my morning setup", "do morning setup every day at 9"), Is.EqualTo("morning setup"));
        Assert.That(Call("run morning setup", "remind me at 5 to stretch"), Is.Null, "the model or a page brought it up");
        Assert.That(Call("open Mail and delete everything after morning setup", "do morning setup every day at 9"), Is.Null, "more than the user said");
        Assert.That(Call("open Mail", "at 9 open Mail"), Is.Null, "no skill");
        desk.On.State.UsesSkills = false;
        Assert.That(Call("run morning setup", "every weekday at 9 run morning setup"), Is.Null);
    }

    [Test]
    public void ASkillWrittenIntoTheScheduleStartsAsOne()
    {
        using var desk = new Desk();
        desk.Store.Save("morning setup", [new("open_app") { Target = "Calendar" }]);
        var now = DateTimeOffset.UtcNow;
        var item = new ScheduledItem(Guid.NewGuid(), "email", "check my email", now.AddHours(3));
        Assert.That(new ScheduleDraft(item).Made(now, desk.Store).Skill, Is.Null);
        Assert.That(new ScheduleDraft(item) { Text = "run morning setup" }.Made(now, desk.Store).Skill, Is.EqualTo("run morning setup"), "the user wrote its name themselves");
        Assert.That(new ScheduleDraft(item) { Text = "run morning setup", IsReminder = true }.Made(now, desk.Store).Skill, Is.Null);
    }

    /// <summary>Said now and run later: it is kept with the item, starts without the model, and its risky step still asks.</summary>
    [Test, CancelAfter(60_000)]
    public async Task AtItsTimeItRunsAsIfItWasSaidNow_AndStillAsks()
    {
        using var desk = new Desk(static n => n == 1
            ? Plan("""{"op":"schedule","label":"Mail them","then_command":"run mail them","delay_s":3600}""", done: true) : [new(0, Finished)], saysYes: true);
        string file = Path.Combine(Path.GetTempPath(), $"benson-schedule-{Guid.NewGuid():N}.json");
        try
        {
            using var scheduler = new LocalScheduler(file);
            desk.On.Brain.Scheduler = scheduler;
            desk.On.App.Set(Button("Send", 100, 100));
            desk.Store.Save("mail them", [Click("Send")]);
            await desk.Say("in an hour run mail them");
            Assert.That(scheduler.Items.Select(static i => i.Skill), Is.EqualTo(new[] { "run mail them" }), desk.Log());
            using var reloaded = new LocalScheduler(file);
            Assert.That(reloaded.Items.Select(static i => i.Skill), Is.EqualTo(new[] { "run mail them" }));
            Assert.That(desk.On.App.Pressed, Is.Empty);
            int requests = desk.On.Model.Requests;

            desk.On.Brain.ScheduledItemIsDue(scheduler.Items[0], 0);
            await desk.On.Until(() => desk.On.App.Pressed.Count > 0);
            Assert.That(desk.On.Questions, Has.Count.EqualTo(1));
            Assert.That(desk.On.Model.Requests, Is.EqualTo(requests));

            // It was deleted in the meantime: that is said, and nothing else runs in its place.
            await desk.On.Until(() => !desk.On.Brain.HasRunningTask);
            desk.Store.Delete("mail them");
            desk.On.Brain.ScheduledItemIsDue(scheduler.Items[0], 0);
            Assert.That(desk.On.Replies.Last(), Does.Contain("is gone or skills are off"));
            Assert.That(desk.On.App.Pressed, Has.Count.EqualTo(1));
        }
        finally { File.Delete(file); }
    }
}
