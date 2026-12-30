using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Benson.Core;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Headless;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>"Benson, open flights" is for Benson; "Benson is really good at finding flights" is about it.</summary>
[TestFixture]
public sealed class NameCheckTests
{
    private const double About = 0.02;
    private const double Said = 0.97;

    // ---------------- the sentence ----------------

    private static SpokenAddress Address(string live, bool woke = true) => SpokenAddress.Heard(live, "benson", woke);

    [TestCase("benson is really good at", "is really good at finding flights.", "Benson is really good at finding flights.")]
    [TestCase("yeah so benson basically", "basically clicks things for you", "yeah so Benson basically clicks things for you")]
    [TestCase("benson", "open my email", "Benson open my email")]
    [TestCase("Benson's really quick now", "really quick now", "Benson's really quick now")]
    [TestCase("Benson\u2019s really quick now", "really quick now", "Benson's really quick now")]
    public void TheSentenceIsPutBackTogether(string live, string command, string expected) =>
        Assert.That(Address(live).Sentence(command), Is.EqualTo(expected));

    [Test]
    public void OnlyAFewWordsBeforeTheNameAreKept()
    {
        var before = string.Join(' ', Enumerable.Range(1, 40).Select(i => $"word{i}"));
        var lead = Address(before + ". benson open my email").Lead.Split(' ');
        Assert.That(lead, Has.Length.EqualTo(SpokenAddress.MaxLeadWords));
        Assert.That(lead[^1], Is.EqualTo("word40."));
        Assert.That(lead, Does.Not.Contain("word1"));
    }

    [Test]
    public void OtherNamesForTheAssistant() =>
        Assert.That(SpokenAddress.Heard("so friday can you", "friday", wokeBenson: false).Sentence("can you see this"),
            Is.EqualTo("so Friday can you see this"));

    /// <summary>Benson is awake and the live transcript wrote "bans" for its name; the final wording has it right.</summary>
    [TestCase("Benson can sort out your photos.", "Benson can sort out your photos", false)]
    [TestCase("Okay, Benson, add milk to the list", "Okay, Benson add milk to the list", false)]
    [TestCase("Add milk to the list", null, false)]
    [TestCase("Play the song Bohemian Rhapsody", null, false)]
    [TestCase("Benson can sort out your photos.", null, true)]
    public async Task ANameOnlyTheFinalWordingHasIsCheckedToo(string final, string? expected, bool byButton)
    {
        using var ears = new Ears(withVoicePack: true) { Awake = true };
        Assume.That(ears.State.UsesSystemSpeechForCommands, Is.False, "the voice pack does not cover this computer's language");
        if (byButton) ears.Voice.TriggerManualListen();
        ears.Hum();
        ears.Say("bans can sort out your photos");
        await Until(() => ears.Pack.IsBusy, "the voice pack is at work");
        ears.Pack.Answer.SetResult(final);
        await Until(() => ears.Heard.Count == 1, "the command is handed over");
        var (command, _, address) = ears.Heard.Single();
        Assert.That(address?.Sentence(command), Is.EqualTo(expected));
        Assert.That(address?.WokeBenson, Is.Not.True);
    }

    // ---------------- who is asked, and what is sent ----------------

    [Test]
    public async Task TheQuestionGoesToAnOpenRouterEndpointThatKeepsNothing()
    {
        var jev = new StubJev(_ => Task.FromResult(About)) { CostUsd = 0.000008 };
        var triage = await new JevClient(new HttpClient(jev)).ClassifyVoiceUtteranceAsync(
            "Benson is really quick", "Benson", "Notes", JevAccess.OpenRouter("test-key"));

        var request = jev.Requests.Single();
        Assert.That(request.Url, Is.EqualTo("https://openrouter.ai/api/v1/decisions"));
        Assert.That(request.Headers["Authorization"], Is.EqualTo("Bearer test-key"));
        Assert.That(request.Headers["HTTP-Referer"], Is.EqualTo(OpenRouterCatalog.AppReferer));
        Assert.That(request.Headers["X-Title"], Is.EqualTo(OpenRouterCatalog.AppTitle));
        Assert.That((string?)request.Body["model"], Is.EqualTo("typesafe/jev-1.16"));
        Assert.That((string?)request.Body["state"],
            Is.EqualTo($"Assistant name: Benson\nActive {HostPlatform.OsName} app: Notes\nTranscript: Benson is really quick"));
        Assert.That((string?)request.Body["provider"]!["data_collection"], Is.EqualTo("deny"));
        Assert.That((bool?)request.Body["provider"]!["zdr"], Is.True);
        Assert.That(triage!.IsLikelySideChatter, Is.True);
        Assert.That(triage.CostUsd, Is.EqualTo(0.000008).Within(0.0000001));
    }

    [Test]
    public async Task TheOwnJevKeyGoesToTypeSafe()
    {
        var jev = new StubJev(_ => Task.FromResult(Said));
        var triage = await new JevClient(new HttpClient(jev)).ClassifyVoiceUtteranceAsync(
            "Benson open flights", "Benson", "Notes", JevAccess.TypeSafe("test-key"));

        var request = jev.Requests.Single();
        Assert.That(request.Url, Is.EqualTo("https://api.typesafe.ai/v1/systemone"));
        Assert.That(request.Headers, Does.Not.ContainKey("HTTP-Referer"));
        Assert.That(request.Sentence, Is.EqualTo("Benson open flights"));
        Assert.That(request.Body.ContainsKey("provider"), Is.False);
        Assert.That(triage!.IsLikelySideChatter, Is.False);
        Assert.That(triage.CostUsd, Is.Null);
    }

    [Test]
    public async Task AGoogleKeyAsksGoogleTheSameQuestionInWordsOnly()
    {
        var google = new StubJev(_ => Task.FromResult(About));
        var triage = await new GeminiDecisionClient(new HttpClient(google)).ClassifyNamedSentenceAsync(
            "Benson is really quick", "Benson", "Notes", "test-key");
        var jev = new StubJev(_ => Task.FromResult(About));
        await new JevClient(new HttpClient(jev)).ClassifyVoiceUtteranceAsync("Benson is really quick", "Benson", "Notes", JevAccess.OpenRouter("test-key"));

        var request = google.Requests.Single();
        Assert.That(request.Url, Is.EqualTo("https://generativelanguage.googleapis.com/v1beta/decisions"));
        Assert.That(request.Headers["x-goog-api-key"], Is.EqualTo("test-key"));
        Assert.That((string?)request.Body["model"], Is.EqualTo("gemini-decision-2"));
        Assert.That(request.Sentence, Is.EqualTo(jev.Requests.Single().Sentence));
        Assert.That(request.Body["questions"]!.ToJsonString(), Is.EqualTo(jev.Requests.Single().Body["questions"]!.ToJsonString()));
        Assert.That(triage!.IsLikelySideChatter, Is.True);
        Assert.That(triage.InputTokens, Is.EqualTo(380));
    }

    [Test]
    public void OnlyThePickedHelperIsAsked()
    {
        using var folder = new TempFolder();
        var secrets = new InMemorySecretStore();
        var state = folder.NewState(secrets);
        void Save(string key, SecretAccount account)
        {
            secrets.Save(key, account);
            state.RefreshSecretStatus();
        }

        // With OpenAI and Claude, Settings shows the field for the Jev key right under theirs. OpenRouter has Jev already.
        foreach (var (provider, helper) in new[] { (LLMProviderChoice.OpenRouter, HelperModelChoice.Google), (LLMProviderChoice.Custom, HelperModelChoice.Google),
                                                   (LLMProviderChoice.OpenAI, HelperModelChoice.Jev), (LLMProviderChoice.ChatGPT, HelperModelChoice.Jev), (LLMProviderChoice.Anthropic, HelperModelChoice.Jev) })
        {
            state.ProviderChoice = provider;
            Assert.That(state.HelperModel, Is.EqualTo(helper), provider.ToString());
            Assert.That(HelperModels.Detail(provider), Does.StartWith(helper == HelperModelChoice.Jev ? "Recommended. " : "Optional. "));
            Assert.That(state.NameCheckAccess(), Is.Null, "nobody is asked without a key");
        }
        Save("jev-key", SecretAccount.Jev);
        Assert.That(state.HelperModel, Is.EqualTo(HelperModelChoice.Jev), "the one with a key");
        Assert.That(state.NameCheckAccess(), Is.EqualTo(new NameJudge(JevAccess.TypeSafe("jev-key"))));
        Save("google-key", SecretAccount.GeminiDecision);
        Assert.That(state.NameCheckAccess(), Is.EqualTo(new NameJudge(GoogleKey: "google-key")));
        Assert.That(state.HelperKey(HelperModelChoice.Jev), Is.Null);
        Assert.That((state.UsesGoogleHelper, state.UsesJevHelper), Is.EqualTo((true, false)));

        state.HelperModel = HelperModelChoice.Jev;
        Assert.That(state.NameCheckAccess(), Is.EqualTo(new NameJudge(JevAccess.TypeSafe("jev-key"))));
        Assert.That(state.HelperKey(HelperModelChoice.Google), Is.Null);
        Assert.That((state.UsesGoogleHelper, state.UsesJevHelper), Is.EqualTo((false, true)));
        Assert.That(folder.NewState(secrets).HelperModel, Is.EqualTo(HelperModelChoice.Jev), "the choice is kept");

        // The picked one has no key: nothing is asked with the other's.
        secrets.Delete(SecretAccount.Jev);
        state.RefreshSecretStatus();
        Assert.That(state.NameCheckAccess(), Is.Null);
    }

    [Test]
    public void AnOpenRouterKeyIsUsedOnlyWhileTheModelRunsThere()
    {
        using var folder = new TempFolder();
        var secrets = new InMemorySecretStore();
        var state = folder.NewState(secrets);
        void Refresh(LLMProviderChoice provider)
        {
            state.ProviderChoice = provider;
            state.RefreshSecretStatus();
        }

        Refresh(LLMProviderChoice.OpenRouter);
        Assert.That(state.NameCheckAccess(), Is.Null);

        secrets.Save("router-key", SecretAccount.OpenRouter);
        Refresh(LLMProviderChoice.Anthropic);
        Assert.That(state.NameCheckAccess(), Is.Null);
        Refresh(LLMProviderChoice.OpenRouter);
        Assert.That(state.NameCheckAccess(), Is.EqualTo(new NameJudge(JevAccess.OpenRouter("router-key"))));

        secrets.Save("jev-key", SecretAccount.Jev);
        Refresh(LLMProviderChoice.OpenRouter);
        Assert.That(state.NameCheckAccess(), Is.EqualTo(new NameJudge(JevAccess.TypeSafe("jev-key"))));
        Refresh(LLMProviderChoice.Anthropic);
        Assert.That(state.NameCheckAccess(), Is.EqualTo(new NameJudge(JevAccess.TypeSafe("jev-key"))));
    }

    // ---------------- which commands have an address ----------------

    [Test]
    public void OnlyTheSpokenNameGivesACommandAnAddress()
    {
        using var ears = new Ears();

        ears.Say("Benson, open the budget file");
        Assert.That(ears.Heard.Single().Address, Is.EqualTo(new SpokenAddress("", "Benson", WokeBenson: true)));

        ears.State.Phase = JarvisPhase.Sleeping;
        ears.Say("click the second link");
        Assert.That(ears.Heard[^1], Is.EqualTo(("click the second link", true, (SpokenAddress?)null)));

        ears.Voice.TriggerManualListen();
        ears.Say("Benson, open the budget file");
        Assert.That(ears.Heard, Has.Count.EqualTo(3));
        Assert.That(ears.Heard[^1].Address, Is.Null, "the button");

        ears.Voice.BeginPushToTalkCapture();
        ears.Say("Benson, open the budget file");
        Assert.That(ears.Voice.CurrentAddress(), Is.Null);
        ears.Voice.EndPushToTalkCapture();
        Assert.That(() => ears.Heard.Count, Is.EqualTo(4).After(5000, 20));
        Assert.That(ears.Heard[^1].Address, Is.Null, "push-to-talk");
    }

    [Test]
    public void WordsBeforeTheNameAreKeptWhenBensonWasAlreadyAwake()
    {
        using var ears = new Ears { Awake = true };
        ears.Partial("I'm tired of this song");
        Assert.That(ears.Voice.CurrentAddress(), Is.Null);
        ears.Say("I'm tired of this song, Benson, play something else");

        var (command, fromOpenMic, address) = ears.Heard.Single();
        Assert.That(fromOpenMic, Is.False);
        Assert.That(address!.WokeBenson, Is.False);
        Assert.That(address.Sentence(command), Is.EqualTo("I'm tired of this song, Benson play something else"));
    }

    [Test]
    public void TheApostropheSMayArriveAfterTheName()
    {
        using var ears = new Ears();
        ears.Partial("Benson");
        Assert.That(ears.Voice.CurrentAddress()!.Name, Is.EqualTo("Benson"));
        ears.Say("Benson's really quick these days");
        var (command, _, address) = ears.Heard.Single();
        Assert.That(address!.Sentence(command), Is.EqualTo("Benson's really quick these days"));
    }

    [Test]
    public void AnAddressNobodyAskedForDoesNotStickToTheNextCommand()
    {
        using var ears = new Ears { AsksForAddress = false };
        ears.Say("Benson, open the budget file");
        Assert.That(ears.Heard, Has.Count.EqualTo(1));
        Assert.That(ears.Voice.ConsumeLatestAddress(), Is.Null);

        ears.IsWorking = true;
        ears.Say("Benson, use the newest one");
        Assert.That(ears.Notes, Has.Count.EqualTo(1));
        Assert.That(ears.Voice.ConsumeLatestAddress(), Is.Null);
    }

    // ---------------- what is said after a sentence about Benson ----------------

    [TestCase(true)]
    [TestCase(false)]
    public void UnaddressedWordsBeingSaidAreDropped(bool thenSleep)
    {
        using var ears = new Ears { Awake = true };
        ears.Partial("click on the second");
        ears.Voice.DropTalkAfterMention(thenSleep);

        Assert.That(ears.State.IsSessionAwake, Is.EqualTo(!thenSleep));
        Assert.That(ears.Sleeps, Is.EqualTo(thenSleep ? 1 : 0));
        Thread.Sleep(2500);
        Assert.That(ears.Heard, Is.Empty);
    }

    [Test]
    public void TheNameSaidAgainKeepsItsCommandAndTheSession()
    {
        using var ears = new Ears { Awake = true };
        ears.Partial("Benson, open the");
        ears.Voice.DropTalkAfterMention(thenSleep: true);
        Assert.That(ears.State.IsSessionAwake, Is.True);
        Assert.That(ears.Sleeps, Is.Zero);
        ears.Say("Benson, open the budget file");
        Assert.That(ears.Heard.Single().Command, Is.EqualTo("open the budget file"));
    }

    /// <summary>With the voice pack a command is written down again after it was said, which takes a moment.</summary>
    [TestCase(false, false, true, 0)]
    [TestCase(false, false, false, 0)]
    [TestCase(false, true, true, 1)]
    [TestCase(true, false, true, 0)]
    [TestCase(true, false, false, 0)]
    [TestCase(true, true, true, 1)]
    public async Task WordsStillBeingTranscribed(bool isWorking, bool withName, bool thenSleep, int delivered)
    {
        using var ears = new Ears(withVoicePack: true) { Awake = true, IsWorking = isWorking };
        Assume.That(ears.State.UsesSystemSpeechForCommands, Is.False, "the voice pack does not cover this computer's language");
        ears.Hum();
        ears.Say(withName ? "Benson, click the second link" : "click the second link");
        await Until(() => ears.Pack.IsBusy, "the voice pack is at work");

        ears.Voice.DropTalkAfterMention(thenSleep);
        Assert.That(ears.State.IsSessionAwake, Is.EqualTo(withName || !thenSleep));

        ears.Pack.Answer.SetResult(withName ? "Benson, click the second link." : "Click the second link.");
        await Task.Delay(400);
        Assert.That(ears.Heard.Count + ears.Notes.Count, Is.EqualTo(delivered));
    }

    // ---------------- the name in the middle ----------------

    [Test]
    public void ANameInTheMiddleIsSettledByWhatThereIsToDo()
    {
        static ModelPlanResponse Plan(string? say = null, params ActionStep[] steps) => new() { Say = say, Actions = [.. steps], Done = true };
        Assert.That(IgnorePolicy.HasNothingToDo(Plan("Thank you!")), Is.True);
        Assert.That(IgnorePolicy.HasNothingToDo(Plan(null, new ActionStep { Op = "say", Text = "Thank you!" })), Is.True);
        Assert.That(IgnorePolicy.HasNothingToDo(Plan("On it.", new ActionStep { Op = "type_text", Text = "Benson is booking the table" })), Is.False);
        Assert.That(IgnorePolicy.HasNothingToDo(Plan() with { NeedScreenshot = true }), Is.False, "it wants to see the screen first");
        Assert.That(IgnorePolicy.HasNothingToDo(Plan() with { SleepListening = true }), Is.False);
    }

    /// <summary>"Tell them that Benson is booking the table" is an order and sounds like talk about Benson.</summary>
    [TestCase("Tell them that Benson is booking the table", """{"say":"","actions":[{"op":"type_text","text":"Benson is booking the table"}],"done":true}""", true)]
    [TestCase("Show them how quick Benson is at this", """{"say":"Thank you, that is kind of you!","actions":[],"done":true}""", false)]
    [TestCase("Tell them that the table is booked", """{"say":"","actions":[{"op":"type_text","text":"The table is booked"}],"done":true}""", false)]
    public async Task OnlyWithNothingToDoItWasNotSaidToBenson(string said, string plan, bool isDone)
    {
        using var rig = new Rig(_ => plan, _ => Task.FromResult(About));
        rig.State.IsSessionAwake = true;
        rig.Say(said);
        await Until(() => rig.Tasks.Count > 0, "the task is over");
        Assert.That(rig.Input.Typed, isDone ? Is.EqualTo(new[] { "Benson is booking the table" }) : Is.Empty);
        Assert.That(rig.Replies, Is.Empty, "and else it leaves no trace");
        Assert.That(rig.State.IsSessionAwake, Is.True);
    }

    // ---------------- from the words to the reply ----------------

    private const string Finished = """{"say":"The budget file is open now, as you asked.","actions":[],"done":true,"need_screenshot":false,"escalate_deep":false}""";

    /// <summary>Types one line, then is done. A task that only acts ends without a reply.</summary>
    private static string TypeThenFinish(int turn) => turn == 1
        ? """{"say":"I am opening the budget file for you right now.","actions":[{"op":"type_text","text":"budget"}],"done":false,"need_screenshot":false,"escalate_deep":false}"""
        : Finished;

    [TestCase(false, 0, true)]
    [TestCase(false, 500, true)]
    [TestCase(false, 500, false)]
    [TestCase(true, 0, true)]
    [TestCase(true, 500, true)]
    [CancelAfter(60_000)]
    public async Task ASentenceAboutBensonLeavesNoTrace(bool wasAwake, int judgedAfterMs, bool streams)
    {
        using var rig = new Rig(TypeThenFinish, async sentence =>
        {
            await Task.Delay(sentence.Contains("clicks things") ? judgedAfterMs : 0);
            return sentence.Contains("clicks things") ? About : Said;
        }, streams);
        rig.State.IsSessionAwake = wasAwake;

        rig.Say("Benson basically clicks things for you");
        await rig.Resting();

        Assert.That(rig.Jev.Requests.Single().Sentence, Is.EqualTo("Benson basically clicks things for you"));
        Assert.That(rig.Replies, Is.Empty);
        Assert.That(rig.Sounds.Played, Is.Empty);
        Assert.That(rig.Input.Typed, Is.Empty);
        Assert.That(rig.State.IsSessionAwake, Is.EqualTo(wasAwake));
        Assert.That(rig.State.LiveStatusText, Is.Empty);
        Assert.That(rig.State.SessionTurnCount, Is.Zero);

        // The next command hears nothing of it.
        rig.Say("Benson, open the budget file");
        await rig.Resting();
        Assert.That(rig.Tasks.Last().Outcome, Is.EqualTo(TaskRunOutcome.Completed));
        Assert.That(rig.Model.Bodies.Last().Contains("\"stream\":true"), Is.EqualTo(streams));
        Assert.That(rig.Model.Bodies.Last(), Does.Contain("open the budget file").And.Not.Contain("clicks things"));
    }

    [Test, CancelAfter(60_000)]
    public async Task ItLeavesNoTraceInTheLookAfterTheNextTaskEither()
    {
        // The model may already have been asked about the first sentence when it is judged, so it types twice to be sure.
        using var rig = new Rig(turn => TypeThenFinish(turn <= 2 ? 1 : turn), sentence => Task.FromResult(sentence.Contains("clicks things") ? About : Said));
        rig.Brain.LooksAtTheEnd = true;
        rig.Say("Benson basically clicks things for you");
        await rig.Resting();

        rig.Say("Benson, open the budget file");
        string? look = null;
        await Until(() => (look = rig.Model.Bodies.FirstOrDefault(b => b.Contains("THE REQUEST, in the person"))) is not null, "the look after the task");
        Assert.That(look, Does.Contain("open the budget file").And.Not.Contain("clicks things"));
    }

    [TestCase(0, true, true)]
    [TestCase(500, true, true)]
    [TestCase(500, false, true)]
    [TestCase(500, true, false)]
    [CancelAfter(60_000)]
    public async Task ASentenceSaidToBensonIsDone_ButNothingHappensBeforeItIsJudged(int judgedAfterMs, bool streams, bool acts)
    {
        Rig? running = null;
        int before = -1;
        using var rig = new Rig(turn => acts ? TypeThenFinish(turn) : Finished, async _ =>
        {
            await Task.Delay(judgedAfterMs);
            before = running!.Replies.Count + running.Input.Typed.Count;
            return Said;
        }, streams);
        running = rig;

        rig.Say("Benson, open the budget file");
        await rig.Resting();

        Assert.That(before, Is.Zero);
        Assert.That(rig.Jev.Requests.Single().Sentence, Is.EqualTo("Benson open the budget file"));
        Assert.That(rig.Tasks.Single().Outcome, Is.EqualTo(TaskRunOutcome.Completed));
        Assert.That(rig.Model.Bodies.Last().Contains("\"stream\":true"), Is.EqualTo(streams));
        if (acts) Assert.That(rig.Input.Typed, Is.EqualTo(new[] { "budget" }));
        else Assert.That(rig.Replies.Last(), Does.Contain("as you asked"));
        Assert.That(rig.State.IsSessionAwake, Is.True);
        Assert.That(File.ReadAllText(rig.LogPath()).Split('\n').Where(l => l.Contains("Name check")),
            Has.All.Contains("said to Benson").And.All.Not.Contains("budget"));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task WithoutAKeyNothingIsAsked()
    {
        using var rig = new Rig(_ => Finished, judge: null);
        rig.Say("Benson basically clicks things for you");
        await rig.Resting();
        Assert.That(rig.Jev.Requests, Is.Empty);
        Assert.That(rig.Replies, Is.Not.Empty);
        Assert.That(rig.State.IsSessionAwake, Is.True);
    }

    /// <summary>"What should the message say?" "Say it's from you, Benson, as a test": an answer is never judged as talk about Benson.</summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task WhatIsSaidAfterBensonsOwnQuestionIsTheAnswer()
    {
        using var rig = new Rig(turn => turn == 1 ? """{"say":"What should the message say?","actions":[],"more_steps":false}""" : Finished, _ => Task.FromResult(About));
        rig.Brain.HandleUserCommand("write a message to Anna");
        await rig.Resting();
        Assert.That(rig.Replies.Last(), Is.EqualTo("What should the message say?"));

        rig.Say("Benson basically clicks things for you");
        await Until(() => rig.Tasks.Count == 2, "the answer is taken");
        await rig.Resting();
        Assert.That(rig.Jev.Requests, Is.Empty);
        Assert.That(rig.Replies.Last(), Does.Contain("as you asked"));

        // That was no question, so what comes next is judged as ever.
        rig.Say("Benson basically clicks things for you");
        await Until(() => !rig.Jev.Requests.IsEmpty, "the sentence is judged");
        await rig.Resting();
    }

    /// <summary>"Your changes may not be saved. Leave anyway?" "Yes": no card on top of that. The next command is asked about again.</summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task AYesToItsOwnQuestionNeedsNoCard()
    {
        const string leave = """{"actions":[{"op":"press","label":"Leave"}],"more_steps":false}""";
        var ax = new HeadlessRunTests.PressingAx("Leave", new ToolExecResult(true, "Invoked UI element #7")) { Dialog = new DialogFacts("Leave site?\nChanges you made may not be saved.", "Leave") };
        using var rig = new Rig(turn => turn switch
        {
            1 => """{"say":"Your changes may not be saved. Leave anyway?","actions":[],"more_steps":false}""",
            2 or 4 => leave,
            _ => Finished
        }, judge: null, ax: ax);
        rig.Brain.HandleUserCommand("show me the news in this tab");
        await rig.Resting();
        Assert.That(rig.Replies.Last(), Does.EndWith("Leave anyway?"));

        rig.Brain.HandleUserCommand("yes, leave it");
        await Until(() => ax.Presses == 1, "it leaves");
        await rig.Resting();
        Assert.That(rig.Questions, Is.Zero);

        int turns = rig.Model.Bodies.Count;
        rig.Brain.HandleUserCommand("show me the weather in this tab");
        await Until(() => rig.Questions == 1 || ax.Presses > 1 || rig.Model.Bodies.Count > turns + 3, "the next one asks");
        Assert.That((rig.Questions, ax.Presses), Is.EqualTo((1, 1)));
        rig.Brain.EmergencyStop();
    }

    [Test]
    public void OnlyForAMomentIsItTheAnswer()
    {
        var asked = DateTimeOffset.UtcNow;
        Assert.That(JarvisOrchestrator.IsAnswer(asked, asked.AddSeconds(7)), Is.True);
        Assert.That(JarvisOrchestrator.IsAnswer(asked, asked.AddSeconds(60)), Is.False, "too long ago");
        Assert.That(JarvisOrchestrator.IsAnswer(null, asked), Is.False, "nothing was asked");
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ASlowAnswerCountsAsSaidToBenson()
    {
        // A server that does not even notice that the request was given up.
        using var rig = new Rig(_ => Finished, async _ => { await Task.Delay(20_000); return About; });
        var clock = Stopwatch.StartNew();
        rig.Say("Benson, open the budget file");
        await rig.Resting();
        Assert.That(rig.Replies, Is.Not.Empty);
        Assert.That(clock.ElapsedMilliseconds, Is.InRange(1_300, 9_000));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task GoogleTellsTalkAboutBensonFromTalkToIt()
    {
        using var rig = new Rig(_ => Finished, sentence => Task.FromResult(sentence.Contains("really quick") ? About : Said), helper: HelperModelChoice.Google);
        rig.Say("Benson is really quick at finding flights");
        await Until(() => !rig.Jev.Requests.IsEmpty, "Google is asked");
        await rig.Resting();
        Assert.That(rig.Replies, Is.Empty);

        rig.Say("Benson, open the budget file");
        await Until(() => !rig.Replies.IsEmpty, "a command is answered");
        await rig.Resting();
        Assert.That(rig.Jev.Requests.All(r => r.IsForGoogle), Is.True);
        Assert.That(rig.State.GeminiDecisionCallsCount, Is.EqualTo(2));
        Assert.That(rig.State.JevCallsCount, Is.Zero);
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task TypedCommandsPushToTalkAndUntrustedTextNeverAsk()
    {
        using var rig = new Rig(_ => Finished, _ => Task.FromResult(About));

        rig.Brain.HandleUserCommand("Benson, open the budget file");
        await rig.Resting();
        Assert.That(rig.Replies, Has.Count.GreaterThan(0), "typed");

        rig.State.HideReply();
        rig.Replies.Clear();
        rig.Voice.BeginPushToTalkCapture();
        rig.Say("Benson, open the budget file");
        rig.Voice.EndPushToTalkCapture();
        await Until(() => !rig.Replies.IsEmpty, "push-to-talk is answered");
        await rig.Resting();

        rig.State.HideReply();
        rig.Replies.Clear();
        rig.Brain.HandleLaterCommand("Benson, open the budget file", fromUntrustedPlan: true);
        await rig.Resting();
        Assert.That(rig.Replies, Has.Count.GreaterThan(0), "untrusted");

        Assert.That(rig.Jev.Requests, Is.Empty);
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ATypedCommandAfterASpokenOneIsNotAsked()
    {
        using var rig = new Rig(_ => Finished, _ => Task.FromResult(Said));
        rig.Say("Benson, open the budget file");
        await rig.Resting();
        rig.Brain.HandleUserCommand("open the holiday file");
        await rig.Resting();
        Assert.That(rig.Jev.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ACommandWithoutAModelDoesNotWait()
    {
        using var rig = new Rig(_ => Finished, async _ => { await Task.Delay(20_000); return About; });
        var clock = Stopwatch.StartNew();
        rig.Say("Benson, select all");
        await rig.Resting();
        Assert.That(rig.Input.Keys, Is.EqualTo(1));
        Assert.That(clock.ElapsedMilliseconds, Is.LessThan(1_300));
        Assert.That(rig.Jev.Requests, Is.Empty);
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task TheCheckBeginsWithTheDraftAndIsNotAskedTwice()
    {
        using var rig = new Rig(_ => Finished, _ => Task.FromResult(About));
        rig.Partial("Benson basically clicks things for you");
        rig.Brain.StartSpeculativeDraft("basically clicks things for you", fromOpenSession: false);
        await Until(() => rig.Jev.Requests.Count == 1, "asked while it is still being said");

        rig.Say("Benson basically clicks things for you");
        await rig.Resting();
        Assert.That(rig.Jev.Requests, Has.Count.EqualTo(1));
        Assert.That(rig.Replies, Is.Empty);
        Assert.That(rig.State.IsSessionAwake, Is.False);
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task WordsAboutBensonGetNoQuestionAboutMoneyAndNoRefusal()
    {
        using var rig = new Rig(_ => Finished, _ => Task.FromResult(About));
        rig.State.RecordUsage(0, 0, 0, rig.State.SpendLimitTodayUsd + 1, "OpenRouter");
        rig.Say("Benson basically clicks things for you");
        await rig.Resting();
        Assert.That(rig.Questions, Is.Zero);
        Assert.That(rig.Replies, Is.Empty);

        var browser = new RunningAppInfo(9897, "Brave Browser", "brave");
        try
        {
            SensitiveSiteGuard.Shared.Configure(() => browser, _ => new BrowserTabAddress("https://vault.bitwarden.com/#/vault", true), _ => true);
            Assume.That(SensitiveSiteGuard.Shared.RefusalForFrontmostApp(), Is.Not.Null);
            rig.Say("Benson basically clicks things for you");
            await rig.Resting();
            Assert.That(rig.Replies, Is.Empty);

            rig.Brain.HandleUserCommand("open the budget file");
            await rig.Resting();
            Assert.That(rig.Replies, Is.Not.Empty, "a command is still told why not");
        }
        finally
        {
            SensitiveSiteGuard.Shared.Configure(null!, null!, null!);
            SensitiveSiteGuard.Shared.Forget(browser.Pid);
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    [CancelAfter(60_000)]
    public async Task TalkThatGoesOnAfterASentenceAboutBensonIsDropped(bool wasAwake)
    {
        var verdict = Later();
        using var rig = new Rig(_ => Finished, _ => verdict.Task);
        rig.State.IsSessionAwake = wasAwake;
        rig.Say("Benson basically clicks things for you");
        rig.Partial("click on the second");
        verdict.SetResult(About);
        await rig.Resting();
        await Task.Delay(2500);
        Assert.That(rig.State.IsSessionAwake, Is.EqualTo(wasAwake));
        Assert.That(rig.Replies, Is.Empty);
        Assert.That(rig.Sounds.Played, Is.Empty);
        // Said at once, it is heard and judged together with the sentence, and all of it is dropped.
        Assert.That(rig.Tasks.Select(t => (t.Actions, t.Outcome)), Has.All.Matches<(int Actions, TaskRunOutcome Outcome)>(t => t.Actions == 0 && t.Outcome is TaskRunOutcome.Stopped or TaskRunOutcome.Cancelled));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ANoteStillBeingJudgedForATaskThatWasOnlyTalkIsDropped()
    {
        var first = Later();
        var second = Later();
        using var rig = new Rig(_ => Finished, sentence => sentence.StartsWith("Benson") ? first.Task : second.Task);
        rig.Voice.Joining = null; // Two sentences that are not heard as one.
        rig.Say("Benson basically clicks things for you");
        rig.Say("click the second link");
        await Until(() => rig.Jev.Requests.Count == 2, "both are judged");
        first.SetResult(About);
        await rig.Resting();
        second.SetResult(Said);
        await Task.Delay(400);
        Assert.That(rig.Sounds.Played, Is.Empty);
        Assert.That(rig.State.LiveStatusText, Is.Empty);
        Assert.That(rig.Tasks, Has.Count.EqualTo(1));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ACommandSaidWhileASentenceAboutBensonIsJudgedStands()
    {
        var verdict = Later();
        using var rig = new Rig(_ => Finished, sentence => sentence.Contains("clicks things") ? verdict.Task : Task.FromResult(Said));
        rig.Voice.Joining = null; // Two sentences that are not heard as one.
        rig.Say("Benson basically clicks things for you");
        rig.Partial("Benson, open the");
        verdict.SetResult(About);
        await rig.Resting();
        Assert.That(rig.State.IsSessionAwake, Is.True);

        rig.Say("Benson, open the budget file");
        await Until(() => rig.Tasks.Count == 2, "the command is done");
        await rig.Resting();
        Assert.That(rig.Replies.Last(), Does.Contain("as you asked"));
    }

    /// <summary>Open mic, and only the final wording has the name: one question about the whole sentence.</summary>
    [TestCase(About)]
    [TestCase(Said)]
    [CancelAfter(60_000)]
    public async Task OpenMicSpeechWithTheNameIsJudgedOnce(double verdict)
    {
        using var rig = new Rig(_ => Finished, _ => Task.FromResult(verdict));
        rig.State.IsSessionAwake = true;
        SpokenAddress? address = new("", "Benson", WokeBenson: false);
        rig.Brain.ConsumeLatestAddress = () => Interlocked.Exchange(ref address, null);
        rig.Brain.HandleUserCommand("can sort out your photos", fromOpenSession: true);
        await rig.Resting();
        Assert.That(rig.Jev.Requests.Single().Sentence, Is.EqualTo("Benson can sort out your photos"));
        Assert.That(rig.Replies, verdict == Said ? Is.Not.Empty : Is.Empty);
        Assert.That(rig.State.IsSessionAwake, Is.True);

        // Without the name the open-mic check asks, about the words alone.
        rig.Brain.HandleUserCommand("open the budget file", fromOpenSession: true);
        await rig.Resting();
        Assert.That(rig.Jev.Requests.Last().Sentence, Is.EqualTo("open the budget file"));
        Assert.That(rig.Jev.Requests, Has.Count.EqualTo(2));
    }

    // ---------------- while a task runs ----------------

    [TestCase(About)]
    [TestCase(Said)]
    [CancelAfter(60_000)]
    public async Task TheNameSaidWhileBensonWorks(double verdict)
    {
        using var firstTurn = new ManualResetEventSlim();
        using var rig = new Rig(turn =>
        {
            if (turn == 1) firstTurn.Wait(20_000);
            return TypeThenFinish(turn);
        }, _ => Task.FromResult(verdict));
        rig.Brain.HandleUserCommand("sort the notes on this page by date");
        await Until(() => rig.Model.Bodies.Count == 1, "the model is asked");

        rig.Say("Benson, use the newest one first");
        await Until(() => File.Exists(rig.LogPath()) && File.ReadAllText(rig.LogPath()).Contains("Name check"), "it is judged");
        await Task.Delay(200);
        bool isNoted = rig.State.LiveStatusText == "Noted";
        firstTurn.Set();
        await rig.Resting();

        Assert.That(rig.Jev.Requests.Single().Sentence, Is.EqualTo("Benson use the newest one first"));
        Assert.That(isNoted, Is.EqualTo(verdict == Said));
        Assert.That(rig.Sounds.Played.Contains(SoundCue.Wake), Is.EqualTo(verdict == Said));
        Assert.That(rig.Model.Bodies.Any(b => b.Contains("newest one first")), Is.EqualTo(verdict == Said));
        Assert.That(rig.Tasks.Single().Outcome, Is.EqualTo(TaskRunOutcome.Completed), "the task goes on");
        Assert.That(rig.State.IsSessionAwake, Is.True);
    }

    /// <summary>The answer to the older words waits until it is known who the newer ones are for.</summary>
    [TestCase(Said, 2)]
    [TestCase(About, 1)]
    [CancelAfter(60_000)]
    public async Task ATaskDoesNotEndWhileANamedNoteIsJudged(double answer, int turns)
    {
        var verdict = Later();
        using var firstTurn = new ManualResetEventSlim();
        using var rig = new Rig(turn =>
        {
            if (turn == 1) firstTurn.Wait(20_000);
            return Finished;
        }, _ => verdict.Task);
        rig.Brain.HandleUserCommand("sort the notes on this page by date");
        await Until(() => rig.Model.Bodies.Count == 1, "the model is asked");
        rig.Say("Benson, open the budget file");
        firstTurn.Set();
        await Task.Delay(400);
        Assert.That(rig.Tasks, Is.Empty);
        Assert.That(rig.Replies, Is.Empty);

        verdict.SetResult(answer);
        await rig.Resting();
        Assert.That(rig.Tasks, Has.Count.EqualTo(1));
        Assert.That(rig.Jev.Requests, Has.Count.EqualTo(1), "judged once");
        Assert.That(rig.Model.Bodies, Has.Count.EqualTo(turns));
        Assert.That(rig.Model.Bodies.Last().Contains("open the budget file"), Is.EqualTo(answer == Said));
    }

    /// <summary>A task that fails does not take the note with it.</summary>
    [TestCase(Said, 2)]
    [TestCase(About, 1)]
    [CancelAfter(60_000)]
    public async Task ANamedNoteWhoseTaskFailsWhileItIsJudgedIsTheNextCommand(double answer, int tasks)
    {
        var verdict = Later();
        using var firstTurn = new ManualResetEventSlim();
        using var rig = new Rig(turn =>
        {
            if (turn > 1) return Finished;
            firstTurn.Wait(20_000);
            throw new HttpRequestException(null, null, HttpStatusCode.Unauthorized);
        }, _ => verdict.Task);
        rig.Brain.HandleUserCommand("sort the notes on this page by date");
        await Until(() => rig.Model.Bodies.Count == 1, "the model is asked");
        rig.Say("Benson, open the budget file");
        firstTurn.Set();
        await Until(() => !rig.Brain.HasRunningTask, "it failed");
        verdict.SetResult(answer);
        await Task.Delay(300);
        await rig.Resting();
        Assert.That(rig.Tasks, Has.Count.EqualTo(tasks));
        Assert.That(rig.Model.Bodies.Last().Contains("open the budget file"), Is.EqualTo(answer == Said));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ANamedNoteIsNotRunAfterAStop()
    {
        var verdict = Later();
        using var firstTurn = new ManualResetEventSlim();
        using var rig = new Rig(turn =>
        {
            if (turn == 1) firstTurn.Wait(20_000);
            return Finished;
        }, _ => verdict.Task);
        rig.Brain.HandleUserCommand("sort the notes on this page by date");
        await Until(() => rig.Model.Bodies.Count == 1, "the model is asked");
        rig.Say("Benson, open the budget file");
        rig.Brain.EmergencyStop();
        verdict.SetResult(Said);
        firstTurn.Set();
        await Task.Delay(400);
        await rig.Resting();
        Assert.That(rig.Tasks, Has.Count.EqualTo(1));
        Assert.That(rig.Model.Bodies, Has.Count.EqualTo(1));
    }

    // ---------------- stand-ins ----------------

    private static TaskCompletionSource<double> Later() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal static async Task Until(Func<bool> isDone, string what)
    {
        for (var clock = Stopwatch.StartNew(); !isDone(); await Task.Delay(10))
            if (clock.ElapsedMilliseconds > 20_000) Assert.Fail($"never happened: {what}");
    }

    internal sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("benson-name-check-").FullName;
        public string Log => System.IO.Path.Combine(Path, "events.log");
        public AppState NewState(ISecretStore secrets) =>
            new(secrets, earlybirdAvailable: false, settingsPath: System.IO.Path.Combine(Path, "settings.json"), eventsLogPath: Log) { WakeWord = "benson" };
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }

    /// <summary>Answers like Jev, without a network, and keeps what it was asked.</summary>
    internal sealed class StubJev(Func<string, Task<double>> judge) : HttpMessageHandler
    {
        public sealed record Asked(string Url, Dictionary<string, string> Headers, JsonObject Body)
        {
            public string Sentence => Body["state"] is JsonObject state ? (string)state["heard_speech"]! : (string)(Body["state"] ?? Body["input"])!;
            public bool IsForGoogle => Url.Contains("googleapis", StringComparison.Ordinal);
        }

        public double? CostUsd { get; init; }
        public ConcurrentQueue<Asked> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var asked = new Asked(
                request.RequestUri!.AbsoluteUri,
                request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value)),
                JsonNode.Parse(await request.Content!.ReadAsStringAsync(CancellationToken.None))!.AsObject());
            Requests.Enqueue(asked);
            double addressed = await judge(asked.Sentence);
            var reply = new JsonObject
            {
                ["answers"] = new JsonObject
                {
                    ["addressed_to_assistant"] = new JsonObject { ["noul"] = addressed },
                    ["wants_sleep"] = new JsonObject { ["noul"] = 0.01 }
                },
                ["usage"] = new JsonObject { [asked.IsForGoogle ? "total_input_tokens" : "input_tokens"] = 380 }
            };
            if (CostUsd is { } cost) reply["usage"]!["cost"] = cost;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply.ToJsonString(), Encoding.UTF8, "application/json") };
        }
    }

    internal sealed class SoundLog : ISoundCuePlayer
    {
        public ConcurrentQueue<SoundCue> Played { get; } = new();
        public ConcurrentQueue<SoundCue> Awaited { get; } = new();
        public void Play(SoundCue cue, bool isAwaited = false)
        {
            Played.Enqueue(cue);
            if (isAwaited) Awaited.Enqueue(cue);
        }
        public void Dispose() { }
    }

    /// <summary>A voice pack that is still at work until <see cref="Answer"/> is set.</summary>
    internal sealed class SlowVoicePack(bool isInstalled) : IParakeetStt
    {
        public TaskCompletionSource<string> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsBusy { get; private set; }
        /// <summary>Set, it hears this at once, or after <see cref="TakesMs"/>.</summary>
        public string? Hears { get; set; }
        public int TakesMs { get; set; }
        public int Passes;
        /// <summary>How much audio each pass was given.</summary>
        public List<int> Samples { get; } = [];
        public bool IsModelDownloaded => isInstalled;
        public bool IsLoadedInRam => isInstalled;
        public Task<bool> WarmLoadIfInstalledAsync(CancellationToken ct = default) => Task.FromResult(isInstalled);
        public Task<bool> DownloadModelAsync(IProgress<string>? status = null, CancellationToken ct = default) => Task.FromResult(false);
        public Task UnloadFromMemoryAsync() => Task.CompletedTask;
        public void RemoveDownloadedModel() { }
        public Task<string> TranscribePcm16Async(short[] pcm16k, string wakeWord = "benson", CancellationToken ct = default)
        {
            lock (Samples) Samples.Add(pcm16k.Length);
            if (Hears is { } heard)
            {
                Interlocked.Increment(ref Passes);
                return TakesMs == 0 ? Task.FromResult(heard) : Task.Delay(TakesMs, ct).ContinueWith(_ => heard, TaskScheduler.Default);
            }
            IsBusy = true;
            return Answer.Task;
        }
        public void Dispose() { }
    }

    /// <summary>A second of sound, so there is something to write down.</summary>
    private static void HumTo(WakeAndSttController voice)
    {
        var frame = Enumerable.Range(0, 1_600).Select(i => (short)(8_000 * Math.Sin(i * 0.17))).ToArray();
        for (int i = 0; i < 10; i++) voice.HandleAudioFrame16k([], frame);
    }

    /// <summary>The listening part alone.</summary>
    internal sealed class Ears : IDisposable
    {
        private readonly TempFolder _folder = new();
        private readonly EarlybirdLocalStt _earlybird;

        public Ears(bool withVoicePack = false)
        {
            State = _folder.NewState(new InMemorySecretStore());
            _earlybird = new EarlybirdLocalStt { OverrideModelDirectory = _folder.Path };
            Pack = new SlowVoicePack(withVoicePack);
            Voice = new WakeAndSttController(
                State, new VoiceTurnPolicyTests.FakeAudioCaptureService(), _earlybird, Pack, new VoiceTurnPolicyTests.FakeSileroVad(),
                new VoiceTurnPolicyTests.FakeWindowsSpeechEngine(), new SoundLog(), hasRunningTask: () => IsWorking);
            Voice.CommandCommitted += (text, open) => Add(Heard, text, open);
            Voice.SteeringNoteReceived += (text, open) => Add(Notes, text, open);
            Voice.SessionSlept += () => Sleeps++;
            Voice.Start();
            if (!withVoicePack) return;
            // As if Earlybird were listening: its model is not on the test machine.
            State.IsEarlybirdAvailable = true;
            typeof(WakeAndSttController).GetMethod("SetUsingEarlybirdLocked", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(Voice, [true]);
        }

        private void Add(List<(string, bool, SpokenAddress?)> to, string text, bool open) =>
            to.Add((text, open, AsksForAddress ? Voice.ConsumeLatestAddress() : null));

        public AppState State { get; }
        public WakeAndSttController Voice { get; }
        public SlowVoicePack Pack { get; }
        public bool IsWorking { get; set; }
        public bool AsksForAddress { get; init; } = true;
        public bool Awake { init => State.IsSessionAwake = value; }
        public int Sleeps { get; private set; }
        public List<(string Command, bool FromOpenMic, SpokenAddress? Address)> Heard { get; } = [];
        public List<(string Command, bool FromOpenMic, SpokenAddress? Address)> Notes { get; } = [];

        public void Partial(string text) => Voice.HandleTranscriptForTest(text, isFinal: false);
        public void Say(string text) => Voice.HandleTranscriptForTest(text, isFinal: true);

        public void Hum() => HumTo(Voice);

        public void Dispose()
        {
            Voice.Dispose();
            _earlybird.Dispose();
            _folder.Dispose();
        }
    }

    /// <summary>Everything from the transcript to the reply, with a model and a Jev that answer on this computer.</summary>
    internal sealed class Rig : IDisposable
    {
        private readonly TempFolder _folder = new();
        private readonly EarlybirdLocalStt _earlybird;
        private readonly GuideModeController _guide;

        public Rig(Func<int, string> plan, Func<string, Task<double>>? judge, bool streams = true, HeadlessRunTests.StubAx? ax = null,
            HelperModelChoice helper = HelperModelChoice.Jev, HeadlessRunTests.StubTools? tools = null)
        {
            Tools = tools ?? new();
            Model = new HeadlessRunTests.FakeModelServer(plan) { Streams = streams };
            Jev = new StubJev(judge ?? (_ => Task.FromResult(About)));
            var secrets = new InMemorySecretStore();
            if (judge is not null) secrets.Save("test-key", helper.Account());
            State = _folder.NewState(secrets);
            // Its own model name: the client remembers per host and model that a server refused to stream.
            HeadlessTaskRunner.ApplyHeadlessSettings(State, new HeadlessProviderConfig(LLMProviderChoice.Custom, string.Empty, $"fake-{Guid.NewGuid():N}", Model.BaseUrl));
            State.EnableChimes = true;
            State.RefreshSecretStatus();

            var vision = new HeadlessRunTests.StubVision();
            var overlay = new HeadlessOverlayHost();
            var pack = new SlowVoicePack(isInstalled: false);
            _earlybird = new EarlybirdLocalStt { OverrideModelDirectory = _folder.Path };
            _guide = new GuideModeController(State, vision, Sounds, overlay);
            JarvisOrchestrator? brain = null;
            Voice = new WakeAndSttController(
                State, Microphone, _earlybird, pack, new VoiceTurnPolicyTests.FakeSileroVad(),
                new VoiceTurnPolicyTests.FakeWindowsSpeechEngine(), Sounds, hasRunningTask: () => brain?.HasRunningTask ?? false);
            Brain = brain = new JarvisOrchestrator(
                State, secrets, Safety, new ActionJournal(), new JarvisMemoryStore(Path.Combine(_folder.Path, "memory.md")), _guide,
                ax ?? new HeadlessRunTests.StubAx(), Input, vision, new UnavailableScreenRecorder(), Tools, pack, _earlybird,
                new SilentTtsPlayer(), Sounds, overlay,
                Voice.ConsumeLatestCommandWav, Voice.ResetForConfirmation, Voice.MarkEmergencyStop, Voice.OpenMicStillInUse, Voice.ForceSleep,
                Voice.SetOutputSpeechMuted)
            {
                CurrentAddress = Voice.CurrentAddress,
                ConsumeLatestAddress = Voice.ConsumeLatestAddress,
                DropTalkAfterMention = Voice.DropTalkAfterMention,
                TakeBackOpenMicUse = Voice.TakeBackOpenMicUse,
                Jev = new JevClient(new HttpClient(Jev)),
                Gemini = new GeminiDecisionClient(new HttpClient(Jev)),
                LooksAtTheEnd = false
            };
            Voice.Joining = Brain.CommandJoining;
            Brain.SecondsSinceLastWord = Voice.SecondsSinceLastWord;
            Voice.CommandCommitted += (text, open) => Brain.HandleUserCommand(text, open);
            Voice.SteeringNoteReceived += (text, open) => Brain.InjectSteeringNote(text, open);
            Voice.SessionSlept += Brain.ForgetOnSleep;
            Voice.ConfirmationResolved += Resolve;
            Voice.EmergencyStopRequested += Brain.EmergencyStop;
            Voice.MessageAnswered += Brain.TakeMessageAnswer;
            Voice.CardWordsHeard += Brain.TakeCardWords;
            Brain.TaskFinished += Tasks.Enqueue;
            State.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AppState.ReplyText) && State.ReplyText is { Length: > 0 } reply) Replies.Enqueue(reply);
                if (e.PropertyName == nameof(AppState.PendingConfirmation) && State.PendingConfirmation is not null) Questions++;
            };
            Voice.Start();
        }

        public AppState State { get; }
        public VoiceTurnPolicyTests.FakeAudioCaptureService Microphone { get; } = new();
        public WakeAndSttController Voice { get; }
        public JarvisOrchestrator Brain { get; }
        public SafetyGate Safety { get; } = new();
        public HeadlessRunTests.StubTools Tools { get; }
        public HeadlessRunTests.FakeModelServer Model { get; }
        public StubJev Jev { get; }
        public HeadlessRunTests.StubInput Input { get; } = new();
        public SoundLog Sounds { get; } = new();
        public ConcurrentQueue<string> Replies { get; } = new();
        public ConcurrentQueue<TaskRunSummary> Tasks { get; } = new();
        public int Questions { get; private set; }

        public void Partial(string text) => Voice.HandleTranscriptForTest(text, isFinal: false);
        public void Say(string text) => Voice.HandleTranscriptForTest(text, isFinal: true);
        public void Hum() => HumTo(Voice);
        public void Resolve(bool approved) => Safety.ResolveConfirmation(approved, p => State.PendingConfirmation = p);

        public string LogPath()
        {
            State.FlushLogNow();
            return _folder.Log;
        }

        /// <summary>The task is over and Benson's status is back to resting.</summary>
        public async Task Resting()
        {
            await Until(() => !Brain.HasRunningTask && State.Phase == JarvisPhase.Sleeping, "Benson rests");
            await Task.Delay(50);
        }

        public void Dispose()
        {
            Brain.EmergencyStop();
            Brain.Dispose();
            Voice.Dispose();
            _guide.Dispose();
            _earlybird.Dispose();
            Model.Dispose();
            _folder.Dispose();
        }
    }
}
