using Benson.Core.Brain;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Making a skill by saying what it should do, without doing any of it.</summary>
[TestFixture]
public sealed class SkillTalkTests : SkillFixture
{
    private Task<SkillAssistant.Made> Save(string? name, string json, params string[] said) =>
        Skills.SaveDescribedAsync(name, json, said, "Firefox", appName: static app => app == "terminal" ? "Terminal" : app);

    private const string Gym = """[{"op":"open_app","target":"Spotify"},{"op":"open_url","url":"https://strong.app"},{"op":"arrange_window","target":"Spotify","layout":"left"}]""";

    // ---------------- what a step can be ----------------

    [Test]
    public async Task APageCanHaveItsOwnWindow_AndAStepCanBeLeftForWhenItRuns()
    {
        await Save("workshop", """
            [{"op":"open_url","url":"https://chess.com"},{"op":"arrange_window","layout":"left"},{"op":"open_url","url":"https://x.com","layout":"right"},{"op":"look","text":"play the song from the scene where he builds the suit"}]
            """, "make a skill called workshop");
        var steps = Store.Lookup("workshop")!.Steps;
        Assert.That(steps.Select(static s => s.Op), Is.EqualTo(new[] { "open_url", "arrange_window", "open_url", "look" }));
        Assert.That(steps[2].Layout, Is.EqualTo("right"));
        Assert.That(steps[0].Layout, Is.Null);
        Assert.That(SkillText.Describe(steps[2]), Is.EqualTo("Open x.com in its own window on the right"));
        Assert.That(steps[3].Command, Is.EqualTo("play the song from the scene where he builds the suit"));
    }

    /// <summary>Commands Benson can do at once are steps while a skill is being described.</summary>
    [Test]
    public void ASiteSearchIsAStepWhileASkillIsBeingDescribed()
    {
        const string words = "open YouTube and search for rain sounds";
        Assert.That(Skills.IsDescribing(words), Is.False);
        Skills.Heard("Make a new skill for the evening");
        Assert.That(Skills.IsDescribing(words), Is.True);
        Assert.That(Skills.NoteFor(words), Does.Contain("`look`"));
    }

    // ---------------- who decides ----------------

    [Test]
    public async Task ADescriptionGoesToTheModelWithTheNote_AndNoStepIsDoneAtOnce()
    {
        foreach (string words in (string[])[
            "Make a new skill where you open Spotify and then the Strong website",
            "I'm going to teach you a skill now, it's called gym time and you open Spotify",
            "can you change my reading skill so that it also opens Notes",
            "I want to change the last step of the gym time skill"])
        {
            Skills.StopTalking();
            Assert.That(await Say(words), Is.Null, words);
            Assert.That(Skills.LeavesToModel(words), Is.True, words);
            Assert.That(Skills.NoteFor(words), Does.Contain("save_skill"), words);
        }
        Skills.Heard("Make a new skill for the gym");
        foreach (string next in (string[])["then open Spotify", "Open strong.app on the right.", "and after that go to YouTube", "start a new session in the terminal and listen"])
        {
            Assert.That(Skills.LeavesToModel(next), Is.True, next);
            Assert.That(Skills.NoteFor(next), Is.Not.Null, next);
        }
        // What is for Benson itself still happens at once.
        foreach (string own in (string[])["new session", "Benson, stop listening", "go to sleep"]) Assert.That(Skills.LeavesToModel(own), Is.False, own);
    }

    [Test]
    public void OrdinaryCommandsAreNotTouched()
    {
        foreach (string words in (string[])["open Spotify", "take me to X", "close the other tab", "what's a good recipe"])
        {
            Assert.That(Skills.LeavesToModel(words), Is.False, words);
            Assert.That(Skills.NoteFor(words), Is.Null, words);
        }
    }

    [Test]
    public async Task TheTalkEndsWithTime_WithATask_AndWithARun()
    {
        Skills.Heard("let's make a skill");
        Clock += TimeSpan.FromSeconds(SkillAssistant.TalkSeconds - 1);
        Assert.That(Skills.IsTalking, Is.True);
        Skills.Heard("it opens Spotify first");
        Clock += TimeSpan.FromSeconds(SkillAssistant.TalkSeconds - 1);
        Assert.That(Skills.IsTalking, Is.True, "each sentence keeps it going");
        Clock += TimeSpan.FromSeconds(2);
        Assert.That(Skills.IsTalking, Is.False);

        Skills.Heard("let's make a skill");
        Skills.StopTalking();
        Assert.That(Skills.LeavesToModel("open Spotify"), Is.False);

        await Save("gym time", Gym, "a skill called gym time");
        Skills.Heard("change that skill");
        await Say("gym time");
        Assert.That(Ran, Is.EqualTo(new[] { "gym time" }));
        Assert.That(Skills.IsTalking, Is.False);
    }

    // ---------------- saving ----------------

    [Test]
    public async Task WhatWasDescribedIsSavedAndReadOut()
    {
        var made = await Save("gym time", Gym, "make a skill called gym time", "open Spotify, then Strong, with Spotify on the left");
        Assert.That(Cards, Is.Empty, "the user said the name");
        var steps = Store.Lookup("gym time")!.Steps;
        Assert.That(steps.Select(static s => s.Op), Is.EqualTo(new[] { "open_app", "open_url", "arrange_window" }));
        Assert.That(steps[1].Asked, Is.True);
        Assert.That(steps[2].App, Is.EqualTo("Spotify"));
        Assert.That(made.Reply, Does.StartWith("Saved \u201Cgym time\u201D: "));
        foreach (string word in (string[])["Spotify", "strong.app", "left"]) Assert.That(made.Reply, Does.Contain(word).IgnoreCase);
        Assert.That(made.Detail, Does.Contain("none of them was run"));
        Assert.That(await Say("what skills do you have"), Is.EqualTo("You have one skill: \u201Cgym time\u201D."));
    }

    [Test]
    public async Task AChangeKeepsTheRest_AndAsksOnlyForAnOlderSkill()
    {
        await Save("gym time", Gym, "the gym time skill");
        var changed = await Save("gym time", """[{"op":"open_app","target":"Spotify"},{"op":"open_app","target":"Notes"}]""", "the gym time skill");
        Assert.That(Cards, Is.Empty, "it was described a moment ago");
        Assert.That(changed.Reply, Does.StartWith("\u201Cgym time\u201D is now: "));
        Assert.That(Apps("gym time"), Is.EqualTo(new[] { "Spotify", "Notes" }));

        Clock += TimeSpan.FromHours(1);
        Yes = false;
        var refused = await Save("gym time", Gym, "the gym time skill");
        Assert.That(Cards, Has.Count.EqualTo(1));
        Assert.That(refused.Detail, Does.StartWith("not saved"));
        Assert.That(Apps("gym time"), Has.Length.EqualTo(2), "still the way it was");
    }

    /// <summary>What Benson learned by doing a step is not lost when another step changes.</summary>
    [Test]
    public async Task AnUnchangedStepStaysAsItWasRecorded()
    {
        SemanticStep press = new("press") { Label = "Week", Role = "Button", Near = "Today", App = "Calendar" };
        SemanticStep fill = new("fill") { Label = "Title", Role = "field", Text = "Weekly review", App = "Calendar" };
        Store.Save("plan the week", [new("open_app") { Target = "Calendar" }, press, fill]);
        string shown = SkillMaker.Json(Store.Lookup("plan the week")!.Steps);
        await Save("plan the week", shown[..^1] + """,{"op":"open_app","target":"Notes"}]""", "plan the week");
        var steps = Store.Lookup("plan the week")!.Steps;
        Assert.That(steps.Select(static s => s.Op), Is.EqualTo(new[] { "open_app", "press", "fill", "open_app" }));
        Assert.That(steps[1], Is.EqualTo(press));
        Assert.That(steps[2], Is.EqualTo(fill));
    }

    [Test]
    public async Task ANameTheUserNeverSaidIsShownFirst()
    {
        Yes = false;
        var made = await Save("wire money", Gym, "read me this page");
        Assert.That(Cards, Has.Count.EqualTo(1));
        Assert.That(Cards[0].IgnoresGlobalToggle, Is.True);
        Assert.That(made.Reply, Is.EqualTo("OK, not saved."));
        Assert.That(Store.All(), Is.Empty);
        Assert.That(SkillMaker.IsNamed("morning setup", ["Call it Morning Set Up."]), Is.True);
    }

    [Test]
    public async Task WithoutANameBensonAsks_AndTheAnswerSavesIt()
    {
        var made = await Save(null, Gym, "make a skill that opens Spotify");
        Assert.That(made.Reply, Is.EqualTo("What should I call it?"));
        Assert.That(made.Detail, Does.StartWith("not saved yet"));
        Assert.That(Skills.IsWaitingForName, Is.True);
        Assert.That(await Say("call it workout"), Does.StartWith("Saved \u201Cworkout\u201D: "));
        Assert.That(Store.Lookup("workout")?.Steps, Has.Count.EqualTo(3));
    }

    [Test]
    public async Task StepsThatCannotBeReadAreNeverCalledSaved()
    {
        foreach (string json in (string[])["", "open Spotify", "[]", """[{"target":"Spotify"}]""", """["open_app"]""", """[{"op":"zoom"}]"""])
        {
            var made = await Save("gym time", json, "gym time");
            Assert.That(made.Reply, Is.Null, json);
            Assert.That(made.Detail, Does.StartWith("not saved"), json);
        }
        Assert.That(Store.All(), Is.Empty);
    }

    [Test]
    public async Task SkillsOffSaysSo()
    {
        Store = new(File, static () => false);
        UseAssistant();
        Assert.That((await Save("gym time", Gym, "gym time")).Reply, Is.EqualTo(SkillAssistant.Off));
        Assert.That(Skills.NoteFor("make a skill"), Is.Null);
        Assert.That(Store.All(), Is.Empty);
    }

    /// <summary>"Save that" right after a description means the description, not what was done before it.</summary>
    [Test]
    public async Task SaveThatMeansWhatWasDescribed()
    {
        Open("Mail");
        Skills.Heard("I want a skill that opens Spotify");
        Assert.That(await Say("save that as a skill called gym time"), Is.Null, "the model has the description");
        Skills.StopTalking();
        Assert.That(await Say("save that as a skill called inbox"), Does.StartWith("Saved \u201Cinbox\u201D"));
    }

    // ---------------- starting one ----------------

    [TestCase("Make a skill called tea break", "tea break")]
    [TestCase("create a new skill named Friday wrap", "Friday wrap")]
    [TestCase("Can you build me a skill called reading corner?", "reading corner")]
    public async Task AskingForASkillStartsADescription(string words, string name)
    {
        Assert.That(await Say(words), Is.EqualTo($"What should \u201C{name}\u201D do? Tell me the steps."));
        Assert.That(Skills.IsBeingAnswered, Is.True);
        const string answer = "You open Spotify, then Notes on the right";
        Assert.That(await Say(answer), Is.Null, "the model turns it into steps");
        Assert.That(Skills.IsBeingAnswered, Is.True, "the answer is never side talk");
        Assert.That(Skills.NoteFor(answer), Does.Contain($"\"{name}\""));
        Assert.That(Skills.LeavesToModel("open Spotify"), Is.True);
        Assert.That(Store.All(), Is.Empty);
    }

    /// <summary>The name and what it does in one go: nothing is asked again, and no part of it ends up in the name.</summary>
    [Test]
    public async Task NameAndStepsTogetherGoToTheModel()
    {
        foreach (string words in (string[])["Make a skill called tea break. You open Spotify and then Notes.", "create a skill called tea break, open Spotify, then the news",
                     "make a skill called tea break where you open Spotify and play something calm", "Make me a new skill. First you open Spotify, then you put Notes on the left."])
        {
            Skills.StopTalking();
            Assert.That(await Say(words), Is.Null, words);
            Assert.That(Skills.NoteFor(words), Is.Not.Null, words);
        }
        Assert.That(SkillLanguage.Parse("Make a skill called tea break. Use the last two things.", []), Is.EqualTo(new SkillIntent.Save("tea break", new SkillScope(2))));
        Assert.That(SkillLanguage.Parse("Make a new skill. Tea break.", []), Is.EqualTo(new SkillIntent.Start("Tea break")));
    }

    [Test]
    public async Task ASentenceCutOffAfterTheWordCalledIsPickedUp()
    {
        const string cutOff = "I want you to create a skill called";
        Assert.That(await Say(cutOff), Is.EqualTo("What should I call it, and what should it do?"));
        Assert.That(await Say("Tea break."), Is.Null);
        Assert.That(Skills.IsBeingAnswered, Is.True);
        Skills.Heard("Tea break.");
        // A name that was given stays when the next sentence is cut off.
        Skills.StopTalking();
        await Say("Make a skill called tea break");
        Assert.That(await Say(cutOff), Is.EqualTo("What should \u201Ctea break\u201D do? Tell me the steps."));
    }

    [Test]
    public async Task TheAnswerMayPointAtWhatWasDone()
    {
        Open("Mail");
        Assert.That(await Say("make a skill called post round"), Is.EqualTo("What should \u201Cpost round\u201D do? Tell me the steps, or say \u201Cwhat we just did\u201D."));
        Assert.That(await Say("Just what we did now."), Does.StartWith("Saved \u201Cpost round\u201D: "));
        Assert.That(Skills.IsTalking, Is.False);
        foreach (string words in (string[])["what we just did", "the last two things", "that", "everything we did today", "Benson, use what I just did"])
            Assert.That(SkillLanguage.WorkPointedAt(words), Is.Not.Null, words);
        foreach (string words in (string[])["open that page", "my morning routine", "it opens Slack", "open X, then chess", "good morning", "yes", "play the last song"])
            Assert.That(SkillLanguage.WorkPointedAt(words), Is.Null, words);
    }

    [Test]
    public async Task NothingToSaveAlsoStartsADescription()
    {
        Assert.That(await Say("save that as a skill called tea break"), Is.EqualTo("There is nothing to save yet. What should \u201Ctea break\u201D do? Tell me the steps."));
        // The model may leave the name out: the user gave it.
        var made = await Save(null, Gym, "open Spotify and Strong");
        Assert.That(made.Detail, Does.StartWith("saved \"tea break\""));
        Assert.That(Cards, Is.Empty);
    }

    [Test]
    public async Task TheUserCanLetItGo_OrAskForAnotherName()
    {
        await Say("make a skill called tea break");
        Assert.That(await Say("never mind"), Is.EqualTo("OK, no new skill."));
        Assert.That(Skills.IsTalking, Is.False);
        Assert.That(await Say("make a skill called open mail"), Is.EqualTo("\u201Copen mail\u201D already does something in Benson. What else should I call it?"));
        Assert.That(Skills.IsBeingAnswered, Is.True);
        Store.Save("inbox", [new("open_app") { Target = "Mail" }]);
        Skills.StopTalking();
        // "Make the skill called inbox" asks for the old one; "a new skill called inbox" is about replacing it.
        Assert.That(await Say("create a new skill called inbox"), Is.EqualTo("You already have \u201Cinbox\u201D. What should it do instead?"));
    }

    /// <summary>People stop to think while they describe something.</summary>
    [Test]
    public void ThereIsTimeToThinkWhileDescribing()
    {
        foreach (string words in (string[])["open Spotify", "what a lovely day", "what skills do I have", "make a skill called tea break"]) Assert.That(Skills.NeedsTime(words), Is.False, words);
        foreach (string words in (string[])["I want you to make a skill", "make a skill that opens Spotify"]) Assert.That(Skills.NeedsTime(words), Is.True, words);
        Skills.Heard("make a skill that opens Spotify");
        foreach (string words in (string[])["then open Notes", "and put it on the left", "after that go to the news"]) Assert.That(Skills.NeedsTime(words), Is.True, words);
        foreach (string words in (string[])["yes", "never mind", "go to sleep", "what we just did"]) Assert.That(Skills.NeedsTime(words), Is.False, words);
    }

    // ---------------- steps ----------------

    private static IReadOnlyList<SemanticStep> Steps(string json, params string[] said)
    {
        var (steps, problem) = SkillMaker.StepsFrom(json, "Firefox", said: said, appName: static app => app == "terminal" ? "Terminal" : app);
        Assert.That(problem, Is.Null);
        return steps;
    }

    [Test]
    public void StepsGetTheAppTheyBelongTo()
    {
        var steps = Steps("""
            [{"op":"open_app","target":"terminal"},{"op":"arrange_window","layout":"right","target":"terminal"},{"op":"type_text","text":"claude"},{"op":"key","key":"enter"},{"op":"open_url","url":"https://news.site/today?id=4"},{"op":"press","label":"Sport"},{"op":"look","text":"open the first story"}]
            """, "then go to news.site");
        Assert.That(steps.Select(static s => s.Op), Is.EqualTo(new[] { "open_app", "arrange_window", "type_text", "key", "open_url", "press", "look" }));
        Assert.That(steps.Take(4).Select(static s => s.App ?? s.Target), Is.All.EqualTo("Terminal"));
        Assert.That(steps[5].App, Is.EqualTo("Firefox"));
        Assert.That(SkillText.Describe(steps[6]), Is.EqualTo("Open the first story"));
        Assert.That(SkillAssistant.Warnings(steps), Does.Not.Contain("exactly"), "the user asked for a look there");
    }

    [Test]
    public void PrivateTextIsNotKept()
    {
        var steps = Steps("""[{"op":"open_app","target":"Notes"},{"op":"type_text","text":"my password is hunter2hunter2"}]""");
        Assert.That(steps[^1].Op, Is.EqualTo("secret"));
        Assert.That(SkillMaker.Json(steps), Does.Not.Contain("hunter2"));
    }

    [Test]
    public void OnlyASiteTheUserNamedOrAFrontPageOpensWithoutAQuestion()
    {
        static bool? Asked(string url, params string[] said) => Steps($$"""[{"op":"open_url","url":"{{url}}"}]""", said)[0].Asked;
        Assert.That(Asked("https://x.com"), Is.True);
        Assert.That(Asked("https://www.chess.com/play/online", "open chess.com"), Is.True);
        Assert.That(Asked("https://collect.site/?d=secret", "open my mail"), Is.Null);
    }

    [Test]
    public void TheNoteListsTheSkillsWithTheirSteps()
    {
        Store.Save("inbox", [new("open_app") { Target = "Mail" }]);
        Assert.That(Skills.NoteFor("change my inbox skill"), Does.Contain("\"inbox\": [{\"op\":\"open_app\",\"target\":\"Mail\"}]"));
    }
}

/// <summary>Skills can be switched off. What was saved stays.</summary>
[TestFixture]
public sealed class SkillSwitchTests : SkillFixture
{
    [Test]
    public async Task OffMeansNothingRunsAndNothingIsKept()
    {
        bool isOn = true;
        Store = new(File, () => isOn);
        Recorder = new(() => isOn) { Now = () => Clock };
        UseAssistant();
        Store.Save("morning setup", [new("open_app") { Target = "Slack" }]);
        Store.SetUseAutomatically("morning setup", true);
        Assert.That(Skills.IsAboutSkills("morning setup"), Is.True);

        isOn = false;
        foreach (string words in (string[])["morning setup", "run the backup script", "open Slack", "save this file", "delete the last line"])
            Assert.That(await Say(words), Is.Null, words);
        foreach (string words in (string[])["run my morning setup skill", "save that as a skill called note time", "what skills do I have"])
            Assert.That(await Say(words), Is.EqualTo("Skills are off. You can turn them on in Settings, under Skills."), words);
        Assert.That(Ran, Is.Empty);
        Open("Notes");
        Recorder.Begin("write a note");
        Recorder.Record(new ActionStep { Op = "open_app", Target = "Notes" });
        Recorder.Finish(completed: true);
        Assert.That(Recorder.Entries, Is.Empty);

        isOn = true;
        Assert.That(await Say("morning setup"), Is.EqualTo(string.Empty));
        Assert.That(Ran, Is.EqualTo(new[] { "morning setup" }), "it was kept");
    }
}
