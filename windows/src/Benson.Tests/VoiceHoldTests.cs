using System.Reflection;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// "Wait" and "no" while a task runs: speech holds new steps, a correction is planned with, anything else carries on. The Mac
/// has the same tests (VoiceHoldTests).
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class VoiceHoldTests
{
    private static readonly VoiceHoldDecision Hold = VoiceHoldDecision.Hold, Redirect = VoiceHoldDecision.Redirect;
    private static VoiceHoldDecision Release(string why) => VoiceHoldDecision.Release(why);

    [TestCase("no"), TestCase("nope"), TestCase("wait"), TestCase("no the other one"), TestCase("not that one"), TestCase("the other one")]
    [TestCase("actually open the second one"), TestCase("hold on"), TestCase("wait a second"), TestCase("yes"), TestCase("yeah"), TestCase("ok")]
    [TestCase("the blue one"), TestCase("um no"), TestCase("benson stop scrolling"), TestCase("go back"), TestCase("never mind"), TestCase("wrong one")]
    [TestCase("the first one"), TestCase("instead use safari")]
    public void CorrectionsAndAnswersAreRecognized(string text) => Assert.That(VoiceHoldPolicy.StartsLikeCorrection(text), Is.True);

    [TestCase("did you see the game"), TestCase("I think we should leave"), TestCase("she said the meeting moved"), TestCase("good morning")]
    [TestCase("yeah so anyway I told him"), TestCase("okay we need to talk about the budget"), TestCase("how are you doing today")]
    [TestCase("I told Benson about it yesterday")]
    public void OtherTalkIsNoCorrection(string text) => Assert.That(VoiceHoldPolicy.StartsLikeCorrection(text), Is.False);

    [TestCase("no", true), TestCase("yes", true), TestCase("not that one", true)]
    [TestCase("top", false, Description = "a lone word that is no cue stays dropped"), TestCase("uh", false)]
    [TestCase("no I want you to open the report in numbers please", false)]
    public void ShortCorrectionsPassTheGateForShortWords(string text, bool passes) => Assert.That(VoiceHoldPolicy.IsShortCorrection(text), Is.EqualTo(passes));

    /// <summary>All the way to the task: the last look for noise dropped them again.</summary>
    [TestCase("no", false), TestCase("No.", false), TestCase("yes", false), TestCase("okay", false), TestCase("wait", false)]
    [TestCase("um", true), TestCase("uh", true), TestCase("hmm", true), TestCase("Benson", true), TestCase("or", true)]
    public void AnAnswerIsNoNoiseDuringATask(string said, bool isNoise) => Assert.That(VoiceTurnPolicy.IsNoiseMidTask(said, "benson"), Is.EqualTo(isNoise));

    [Test]
    public void NoiseWithoutWordsCarriesOn()
    {
        Assert.That(VoiceHoldPolicy.Decide("", 300, hasEnded: false), Is.EqualTo(Hold));
        Assert.That(VoiceHoldPolicy.Decide("", VoiceHoldPolicy.NoWordsReleaseMs, hasEnded: false), Is.EqualTo(Release("no words")));
        Assert.That(VoiceHoldPolicy.Decide("um", 1_000, hasEnded: false), Is.EqualTo(Release("no words")));
    }

    [Test]
    public void OtherSpeechCarriesOnAfterAFewWords()
    {
        Assert.That(VoiceHoldPolicy.Decide("did you", 600, hasEnded: false), Is.EqualTo(Hold));
        Assert.That(VoiceHoldPolicy.Decide("did you see", 900, hasEnded: false), Is.EqualTo(Release("not a correction")));
        Assert.That(VoiceHoldPolicy.Decide("thanks", 1_500, hasEnded: true), Is.EqualTo(Release("not a correction")));
        Assert.That(VoiceHoldPolicy.Decide("hmm", 400, hasEnded: false), Is.EqualTo(Hold));
    }

    [Test]
    public void ACorrectionHoldsUntilItEndsAndIsPlannedWith()
    {
        Assert.That(VoiceHoldPolicy.Decide("no the other", 900, hasEnded: false), Is.EqualTo(Hold));
        Assert.That(VoiceHoldPolicy.Decide("no the other one", 1_800, hasEnded: true), Is.EqualTo(Redirect));
        Assert.That(VoiceHoldPolicy.Decide("wait", 1_400, hasEnded: true), Is.EqualTo(Redirect));
        Assert.That(VoiceHoldPolicy.Decide("actually", VoiceHoldPolicy.MaxCorrectionHoldMs, hasEnded: false), Is.EqualTo(Redirect), "one that never ends, at the limit");
    }

    [Test]
    public void AnAnswerWordOnlyCountsWhenLittleElseIsSaid()
    {
        Assert.That(VoiceHoldPolicy.Decide("yeah", 500, hasEnded: false), Is.EqualTo(Hold));
        Assert.That(VoiceHoldPolicy.Decide("yeah", 1_300, hasEnded: true), Is.EqualTo(Redirect));
        Assert.That(VoiceHoldPolicy.Decide("yeah so anyway", 1_100, hasEnded: false), Is.EqualTo(Release("not a correction")));
    }

    [Test]
    public void TalkAboutBensonIsNoCorrection()
    {
        Assert.That(VoiceHoldPolicy.Decide("I told Benson about it yesterday", 1_500, hasEnded: false), Is.EqualTo(Release("not a correction")));
        Assert.That(VoiceHoldPolicy.Decide("benson the other one", 1_500, hasEnded: true), Is.EqualTo(Redirect));
        Assert.That(VoiceHoldPolicy.Decide("if I say benson open youtube", 900, hasEnded: false), Is.EqualTo(Release("not meant for Benson")));
    }

    [Test]
    public void WithoutOpenMicOnlyTheNameSteers()
    {
        Assert.That(VoiceHoldPolicy.Decide("no the other one", 1_500, hasEnded: false, needsName: true), Is.EqualTo(Release("not a correction")));
        Assert.That(VoiceHoldPolicy.Decide("benson no the other one", 1_500, hasEnded: true, needsName: true), Is.EqualTo(Redirect));
        Assert.That(VoiceHoldPolicy.ShouldStartHold("no the other one", null, needsName: true), Is.False);
        Assert.That(VoiceHoldPolicy.ShouldStartHold("benson", null, needsName: true), Is.True);
        Assert.That(VoiceHoldPolicy.ShouldStartHold("benson no", null, needsName: true), Is.True);
    }

    [TestCase(JarvisPhase.Acting, true, "Listening"), TestCase(JarvisPhase.Thinking, true, "Listening"), TestCase(JarvisPhase.Acting, false, "Clicking")]
    [TestCase(JarvisPhase.Confirming, true, "Waiting for you", Description = "a question keeps its own label")]
    public void TheBarSaysListeningWhileItWaitsForWords(JarvisPhase phase, bool isHolding, string title) =>
        Assert.That(StatusPillPolicy.ResolvedStatusTitle(phase, "Clicking", false, null, false, string.Empty, isHoldingForVoice: isHolding), Is.EqualTo(title));

    // ---------------- when a hold starts ----------------

    [TestCase("", null, false, Description = "sound alone")]
    [TestCase("um", null, false)]
    [TestCase("uh hmm", 3_000, false, Description = "fillers are no words")]
    [TestCase("a", 3_000, false, Description = "single letters come out of noise")]
    [TestCase("no", null, true)]
    [TestCase("did", 3_000, true, Description = "a real word may still turn into a correction")]
    // The command's own tail.
    [TestCase("beats", 150, false, Description = "the command's last word again")]
    [TestCase("please", 300, false)]
    [TestCase("and play lofi", 400, false)]
    [TestCase("thanks", -50, false, Description = "speech from before the command was taken")]
    // A correction right after the command still holds at its first word.
    [TestCase("no", 200, true)]
    [TestCase("wait", 100, true)]
    [TestCase("the other one", 300, true)]
    [TestCase("benson the other one", 300, true)]
    [TestCase("beats", VoiceHoldPolicy.CommandTailMs, true, Description = "later speech is no tail")]
    // Talk that is already under way.
    [TestCase("did you see the game", null, false, Description = "it would carry on at once")]
    [TestCase("no I meant the other one", null, true)]
    // An instruction that is heard in one piece.
    [TestCase("open Spotify instead", null, true)]
    [TestCase("can you go to the other tab", 4_000, true)]
    public void WhatStartsAHold(string heard, int? msAfterCommand, bool starts) =>
        Assert.That(VoiceHoldPolicy.ShouldStartHold(heard, msAfterCommand), Is.EqualTo(starts));

    [Test]
    public void TheRestOfACommandHoldsWhateverItSoundsLike()
    {
        Assert.That(VoiceHoldPolicy.ShouldStartHold("she sent me", 200, continuesCommand: true), Is.True);
        Assert.That(VoiceHoldPolicy.ShouldStartHold("um", 200, continuesCommand: true), Is.False);
        Assert.That(VoiceHoldPolicy.Decide("she sent me yesterday", 1_200, hasEnded: false, continuesCommand: true), Is.EqualTo(Hold));
        Assert.That(VoiceHoldPolicy.Decide("she sent me yesterday", 2_000, hasEnded: true, continuesCommand: true), Is.EqualTo(Redirect));
    }

    // ---------------- a new instruction ----------------

    [TestCase("open Spotify instead"), TestCase("search for flights to Rome"), TestCase("can you close the window on the left")]
    [TestCase("okay now scroll down to the reviews"), TestCase("I want you to reply to Emma first"), TestCase("please find the invoice from March")]
    [TestCase("just click the second result"), TestCase("also download the attachment"), TestCase("sorry use the other account")]
    public void ANewInstructionHoldsUntilTheSentenceEnds(string text)
    {
        string[] words = text.Split(' ');
        for (int n = 1; n <= words.Length; n++)
        {
            string partial = string.Join(' ', words.Take(n));
            Assert.That(VoiceHoldPolicy.Decide(partial, n * 280, hasEnded: false), Is.EqualTo(Hold), partial);
        }
        Assert.That(VoiceHoldPolicy.Decide(text, words.Length * 280 + 800, hasEnded: true), Is.EqualTo(Redirect));
        Assert.That(VoiceHoldPolicy.ShouldStartHold(text, null, needsName: true), Is.False);
    }

    [Test]
    public void AnInstructionThatNeverEndsLetsGoAtTheLimit()
    {
        const string text = "write a letter to Sam that says";
        Assert.That(VoiceHoldPolicy.Decide(text, VoiceHoldPolicy.MaxCorrectionHoldMs - 100, hasEnded: false), Is.EqualTo(Hold));
        Assert.That(VoiceHoldPolicy.Decide(text, VoiceHoldPolicy.MaxCorrectionHoldMs, hasEnded: false), Is.EqualTo(Release("held too long")));
    }

    [TestCase("look I told him already"), TestCase("right so today we"), TestCase("yeah so anyway I"), TestCase("I want a sandwich")]
    [TestCase("I would like that very much"), TestCase("okay we need to talk")]
    public void TalkThatOnlyStartsLikeAnInstructionCarriesOn(string text)
    {
        string[] words = text.Split(' ');
        int released = Enumerable.Range(1, words.Length)
            .FirstOrDefault(n => VoiceHoldPolicy.Decide(string.Join(' ', words.Take(n)), n * 280, hasEnded: false) != Hold, 99);
        Assert.That(released, Is.LessThanOrEqualTo(5));
        Assert.That(VoiceHoldPolicy.Decide("open Spotify instead", 900, hasEnded: false, needsName: true), Is.EqualTo(Release("not a correction")));
    }

    // Sentences that were written after the rule and not used to shape it.

    [TestCase("play some jazz in the kitchen"), TestCase("zoom in on the map of Berlin"), TestCase("could you translate the last paragraph into Spanish")]
    [TestCase("turn the brightness down a bit"), TestCase("now switch to the second tab"), TestCase("take me to the checkout page")]
    [TestCase("mute the meeting while I talk"), TestCase("actually could you sort them by price"), TestCase("and then email it to Emma")]
    [TestCase("yeah so can you open the other document"), TestCase("set a timer for twelve minutes"), TestCase("wait no drag it to the left side")]
    [TestCase("I'd like you to compare both offers"), TestCase("maybe try the one below it"), TestCase("hey could you rename that folder to invoices")]
    public void InstructionsTheRuleWasNotWrittenFor(string text)
    {
        var hold = VoiceRegressionHarness.ReplayVoiceHold(text);
        Assert.That((hold.IsRedirected, hold.IsCutOff), Is.EqualTo((true, false)));
    }

    [TestCase("Sam is coming over at eight"), TestCase("what do you want for dinner tonight"), TestCase("I was just about to call you")]
    [TestCase("she never opens her emails"), TestCase("we should open a window in here"), TestCase("so I said close the door behind you")]
    [TestCase("it started raining so we went home"), TestCase("you can play outside after lunch"), TestCase("my phone was on mute all day")]
    [TestCase("the bus was full again this morning"), TestCase("have you seen my keys anywhere"), TestCase("yesterday he sent me the wrong address")]
    [TestCase("look we need to talk about this"), TestCase("right so the meeting is at ten"), TestCase("good luck with the exam tomorrow")]
    public void TalkTheRuleWasNotWrittenFor(string text)
    {
        var hold = VoiceRegressionHarness.ReplayVoiceHold(text);
        Assert.That(hold.IsRedirected, Is.False);
        Assert.That(hold.HeldMs, Is.LessThanOrEqualTo(1_500));
    }

    /// <summary>"Open the ... settings page": the pause is long enough to count as the end, then the speaker goes on.</summary>
    [TestCase("open the settings page of this app"), TestCase("no the other one next to it")]
    public void APauseInTheMiddleDoesNotEndTheHold(string text)
    {
        int words = text.Split(' ').Length;
        var hold = VoiceRegressionHarness.ReplayVoiceHold(text, [120, 1_300, .. Enumerable.Repeat(500, words - 3)]);
        Assert.That((hold.IsRedirected, hold.IsCutOff), Is.EqualTo((true, false)));
    }

    // ---------------- replay ----------------

    [Test]
    public void TheReplayTimesTheHold()
    {
        var noise = VoiceRegressionHarness.ReplayVoiceHold("");
        Assert.That((noise.IsRedirected, noise.HeldMs), Is.EqualTo((false, 0)), "noise starts no hold");
        Assert.That(VoiceRegressionHarness.ReplayVoiceHold("", startsOnWords: false).HeldMs, Is.EqualTo(VoiceHoldPolicy.NoWordsReleaseMs), "the old rule");
        var chat = VoiceRegressionHarness.ReplayVoiceHold("did you see the game last night");
        Assert.That(chat.IsRedirected, Is.False);
        Assert.That(chat.HeldMs, Is.LessThanOrEqualTo(800), "three words in, Benson carries on");
        Assert.That(VoiceRegressionHarness.ReplayVoiceHold("no the other one").IsRedirected, Is.True);
        Assert.That(VoiceRegressionHarness.ReplayVoiceHold("no", msAfterCommand: 200).IsRedirected, Is.True, "right after the command");
        Assert.That(VoiceRegressionHarness.ReplayVoiceHold("please", msAfterCommand: 250).HeldMs, Is.Zero, "the command's own tail");
        Assert.That(VoiceRegressionHarness.ReplayVoiceHold("please", msAfterCommand: 250, startsOnWords: false).HeldMs, Is.GreaterThan(900));
    }

    /// <summary>
    /// The shared sentences: nothing said to someone else, or about Benson, reads as a correction, and it holds new steps for
    /// about a second at most. Noise and the tail of the command hold nothing.
    /// </summary>
    [Test]
    public void FalseHoldsOnTheSharedSentences()
    {
        var corpus = VoiceRegressionHarness.DecodeCorpus(File.ReadAllBytes(VoiceLexicon.ResolveSharedFile(VoiceRegressionHarness.CorpusFileName)!));
        var before = VoiceRegressionHarness.ReportHolds(corpus, startsOnWords: false);
        var report = VoiceRegressionHarness.ReportHolds(corpus);
        TestContext.Progress.WriteLine($"VOICEHOLD {report.Summary}");
        Assert.That(report.FalseRedirects, Is.Empty);
        Assert.That(report.OthersMaxMs, Is.LessThanOrEqualTo(1_500));
        // The longest has eight words and a thinking pause of over a second.
        Assert.That(report.CommandsMaxMs, Is.LessThanOrEqualTo(7_000));
        Assert.That(report.CommandsCutOff, Is.EqualTo(new[] { "what does that mean", "what is this error on line twelve" }), "questions change nothing about the task");
        Assert.That(report.NoiseHolds, Is.Zero);
        Assert.That(before.NoiseHolds, Is.EqualTo(before.NoiseCount), "the old rule held on every one of them");
        Assert.That(report.OthersP50Ms, Is.LessThanOrEqualTo(before.OthersP50Ms));
        Assert.That(report.CommandsP50Ms, Is.LessThanOrEqualTo(before.CommandsP50Ms));
        foreach (string text in new[] { "no the other one", "the blue one" })
        {
            Assert.That(corpus.OpenMicCommands, Does.Contain(text));
            Assert.That(VoiceRegressionHarness.ReplayVoiceHold(text).IsRedirected, Is.True, text);
        }
    }

    // ---------------- from the first word to the next plan ----------------

    private const string WaitThenPress =
        """{"say":"","actions":[{"op":"pause","seconds":1,"text":"wait one second"},{"op":"key","key":"tab"}],"more_steps":false}""";

    private static string Answer(string say) => $$"""{"say":"{{say}}","actions":[],"more_steps":false}""";

    private static NameCheckTests.Rig Awake(Func<int, string> plan)
    {
        var rig = new NameCheckTests.Rig(plan, judge: null);
        rig.Voice.GetReadyWith(rig.Brain);
        rig.State.IsSessionAwake = true;
        return rig;
    }

    /// <summary>A task whose only key is pressed one second from now.</summary>
    private static async Task<NameCheckTests.Rig> AboutToPress(string next = "Done.")
    {
        var rig = Awake(turn => turn == 1 ? WaitThenPress : Answer(next));
        rig.Brain.HandleUserCommand("wait one second, then press tab", fromOpenSession: false);
        await NameCheckTests.Until(() => rig.State.Phase == JarvisPhase.Acting, "the task runs");
        return rig;
    }

    /// <summary>The sentence comes in word by word, slower than anyone speaks.</summary>
    private static async Task Speak(NameCheckTests.Rig rig, string text, int wordMs)
    {
        rig.Hum();
        string[] words = text.Split(' ');
        for (int n = 1; n <= words.Length; n++)
        {
            rig.Partial(string.Join(' ', words.Take(n)));
            await Task.Delay(wordMs);
        }
    }

    private static int Pressed(NameCheckTests.Rig rig) { lock (rig.Input.Pressed) return rig.Input.Pressed.Count; }

    [Test, CancelAfter(60_000)]
    public async Task NewStepsWaitForACorrectionAndTheNextPlanKnowsIt()
    {
        using var rig = await AboutToPress();
        rig.Hum();
        rig.Partial("no");
        Assert.That(rig.State.IsHoldingForVoice, Is.True, "from the first word on");
        Assert.That(StatusPillPolicy.ShowsHeardWords(rig.State), Is.True);
        rig.Hum();
        Assert.That(rig.State.VoiceMeter.Level, Is.GreaterThan(0), "the wave in the bar moves with the voice");
        await Speak(rig, "no wait the other one on the left", wordMs: 250);
        Assert.That(Pressed(rig), Is.Zero, "the pause was over long ago");
        rig.Say("no wait the other one on the left");
        await rig.Resting();
        Assert.That(Pressed(rig), Is.Zero);
        Assert.That(rig.Model.Bodies, Has.Count.EqualTo(2));
        Assert.That(rig.Model.Bodies.Last(), Does.Contain("the other one on the left"));
        Assert.That(rig.State.IsHoldingForVoice, Is.False);
        Assert.That(File.ReadAllText(rig.LogPath()), Does.Contain("planning again with what you said"));
    }

    [Test, CancelAfter(60_000)]
    public async Task TalkToSomebodyElseLetsTheTaskGoOn()
    {
        using var rig = await AboutToPress();
        rig.Hum();
        rig.Partial("did you");
        Assert.That(rig.State.IsHoldingForVoice, Is.True);
        rig.Partial("did you see the game");
        Assert.That(rig.State.IsHoldingForVoice, Is.False);
        rig.Say("did you see the game last night");
        await rig.Resting();
        Assert.That(Pressed(rig), Is.EqualTo(1));
        Assert.That(string.Concat(rig.Model.Bodies), Does.Not.Contain("last night"));
        Assert.That(File.ReadAllText(rig.LogPath()), Does.Contain("carried on (not a correction)"));
    }

    [Test, CancelAfter(60_000)]
    public async Task SoundWithoutWordsHoldsNothing()
    {
        using var rig = await AboutToPress();
        bool hasHeld = false;
        rig.State.PropertyChanged += (_, e) => hasHeld |= e.PropertyName == nameof(AppState.IsHoldingForVoice);
        rig.Hum();
        rig.Partial("um");
        await rig.Resting();
        Assert.That(hasHeld, Is.False);
        Assert.That(Pressed(rig), Is.EqualTo(1));
    }

    /// <summary>Two letters are noise from an open microphone, except when the task waits for exactly them.</summary>
    [TestCase("no"), TestCase("yes"), CancelAfter(60_000)]
    public async Task AShortAnswerInTheMiddleOfATaskArrives(string word)
    {
        using var rig = await AboutToPress();
        rig.Hum();
        rig.Partial(word);
        rig.Say(word);
        await rig.Resting();
        Assert.That(File.ReadAllText(rig.LogPath()), Does.Contain($"Steering: {word}"));
        Assert.That(Pressed(rig), Is.Zero);
        Assert.That(rig.Model.Bodies, Has.Count.EqualTo(2));
    }

    /// <summary>
    /// "Should I open it?" - "Yes". What counts is when the word began: its card may be gone before the word is written down.
    /// Without a question, a lone "yes" in the room stays noise.
    /// </summary>
    [TestCase("yes", true, false), TestCase("no", true, false), TestCase("yes", true, true), TestCase("yes", false, false), CancelAfter(60_000)]
    public async Task AShortAnswerToItsOwnQuestionArrives(string word, bool hasAsked, bool goesAwayMeanwhile)
    {
        using var rig = Awake(turn => Answer(turn == 1 ? hasAsked ? "I found two of them. Should I open the second one?" : "It has seven pages." : "Done."));
        rig.Brain.HandleUserCommand("how long is the report?", fromOpenSession: false);
        await NameCheckTests.Until(() => rig.Replies.Any(), "the answer is there");
        await rig.Resting();
        rig.Hum();
        // The time for an answer is one for the whole process, and the card of an earlier test may just have ended it.
        if (hasAsked) ShortAnswerWindow.Open(20);
        rig.Partial(word);
        if (goesAwayMeanwhile) rig.State.HideReply();
        rig.Say(word);
        await Task.Delay(500);
        await rig.Resting();
        Assert.That(rig.Model.Bodies, Has.Count.EqualTo(hasAsked ? 2 : 1), File.ReadAllText(rig.LogPath()));
        if (hasAsked) Assert.That(rig.Model.Bodies.Last(), Does.Contain($"USER COMMAND: {word}"));
    }

    [TearDown]
    public void NoQuestionIsLeftOpen() => ShortAnswerWindow.Close();

    [Test, CancelAfter(60_000)]
    public async Task AWordThatNobodyWritesDownAgainHoldsForAFewSecondsOnly()
    {
        using var rig = await AboutToPress();
        rig.Brain.BeginVoiceHold();
        rig.Brain.UpdateVoiceHold("wait");
        await rig.Resting();
        Assert.That(Pressed(rig), Is.EqualTo(1));
        Assert.That(File.ReadAllText(rig.LogPath()), Does.Contain("carried on (no correction came)"));
    }

    [Test, CancelAfter(60_000)]
    public async Task AStopEndsTheHold()
    {
        using var rig = await AboutToPress();
        rig.Hum();
        rig.Partial("no");
        rig.Brain.EmergencyStop();
        Assert.That(rig.State.IsHoldingForVoice, Is.False);
        await Task.Delay(1_500);
        Assert.That(Pressed(rig), Is.Zero);
    }

    /// <summary>
    /// The stop ended the wait first and the task a moment later. On a busy computer the step behind the wait got through:
    /// a key was pressed after the stop. Here that moment lasts longer than the wait.
    /// </summary>
    [Test, CancelAfter(60_000)]
    public async Task NoStepGetsThroughWhileTheStopIsUnderWay()
    {
        using var rig = await AboutToPress();
        rig.Hum();
        rig.Partial("no");
        Assert.That(rig.State.IsHoldingForVoice, Is.True);
        rig.State.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppState.IsHoldingForVoice) && !rig.State.IsHoldingForVoice) Thread.Sleep(2_000);
        };
        rig.Brain.EmergencyStop();
        await Task.Delay(500);
        Assert.That(Pressed(rig), Is.Zero);
    }

    [Test, CancelAfter(60_000)]
    public async Task AnAnswerDoesNotLandOnNewerWords()
    {
        using var answers = new ManualResetEventSlim();
        using var rig = Awake(turn =>
        {
            if (turn == 1) answers.Wait(20_000);
            return Answer(turn == 1 ? "Seven people wrote it." : "Two people did.");
        });
        rig.Brain.HandleUserCommand("who wrote this page?", fromOpenSession: false);
        await NameCheckTests.Until(() => rig.Model.Bodies.Count == 1, "the model is asked");
        rig.Hum();
        rig.Partial("no");
        answers.Set();
        await Speak(rig, "no I mean the page before it", wordMs: 200);
        Assert.That(rig.Replies, Is.Empty);
        rig.Say("no I mean the page before it");
        await NameCheckTests.Until(() => rig.State.ReplyText == "Two people did.", "the answer to all of it");
        Assert.That(rig.Replies, Has.None.Contains("Seven"));
    }

    [Test, CancelAfter(60_000)]
    public async Task AnAnswerWaitsOnlyBrieflyForTalkThatIsNotForBenson()
    {
        using var answers = new ManualResetEventSlim();
        using var rig = Awake(_ =>
        {
            answers.Wait(20_000);
            return Answer("Seven people wrote it.");
        });
        rig.Brain.HandleUserCommand("who wrote this page?", fromOpenSession: false);
        await NameCheckTests.Until(() => rig.Model.Bodies.Count == 1, "the model is asked");
        rig.Hum();
        rig.Partial("did you see the game last night");
        answers.Set();
        await Task.Delay(300);
        Assert.That(rig.Replies, Is.Empty);
        rig.Say("did you see the game last night");
        await NameCheckTests.Until(() => rig.State.ReplyText == "Seven people wrote it.", "the answer");
        Assert.That(rig.Model.Bodies, Has.Count.EqualTo(1));
    }

    /// <summary>People go on after a short pause, and what they say then does not sound like a command.</summary>
    [Test, CancelAfter(60_000)]
    public async Task WhatFollowsACommandAtOnceBelongsToIt()
    {
        using var answers = new ManualResetEventSlim();
        using var rig = Awake(turn =>
        {
            if (turn == 1) answers.Wait(20_000);
            return Answer("Done.");
        });
        const string rest = "she sent me yesterday";
        Assert.That(OpenMicAddressee.AllowsSteering(rest, 0), Is.False, "alone it is talk to somebody else");
        rig.Say("Benson, open the budget file");
        await NameCheckTests.Until(() => rig.Model.Bodies.Count == 1, "the model is asked");
        rig.Hum();
        rig.Partial(rest);
        Assert.That(rig.State.IsHoldingForVoice, Is.True);
        rig.Say(rest);
        answers.Set();
        await rig.Resting();
        Assert.That(rig.Model.Bodies.Last(), Does.Contain(rest));
    }

    /// <summary>The voice pack still writes down the command while the user goes on talking.</summary>
    [Test, CancelAfter(60_000)]
    public async Task WhatIsSaidWhileTheCommandIsWrittenDownIsHeardAfterIt()
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true) { Awake = true };
        ears.Pack.Hears = "open the budget file";
        ears.Pack.TakesMs = 2_000;
        ears.Voice.CommandCommitted += (_, _) => (ears.IsWorking, ears.Pack.TakesMs, ears.Pack.Hears) = (true, 0, "close the other window");
        ears.Hum();
        var type = typeof(WakeAndSttController);
        const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
        object Inside(string field) => type.GetField(field, inside)!.GetValue(ears.Voice)!;
        int before = (int)Inside("_sessionGeneration");
        ears.Say("open the budget file");
        // The command is taken, and then the recognizer starts over. What came before that belongs to the command.
        await NameCheckTests.Until(() => (int)Inside("_sessionGeneration") >= before + 2, "the recognizer starts over");
        ears.Hum();
        type.GetMethod("OnEarlybirdUpdate", inside)!.Invoke(ears.Voice, [new EarlybirdUpdate(1, "close the other window", [], []), Inside("_earlybirdStreamGeneration")]);
        Assert.That(ears.Heard, Is.Empty);
        await NameCheckTests.Until(() => ears.Heard.Count == 1, "the command is taken");
        Assert.That(ears.Heard[0].Command, Is.EqualTo("open the budget file"));
        await NameCheckTests.Until(() => ears.Notes.Count == 1, "what came after it is heard as well");
        Assert.That(ears.Notes[0].Command, Is.EqualTo("close the other window"));
        // The live words may have asked it once more.
        Assert.That(ears.Pack.Samples, Has.Count.GreaterThanOrEqualTo(2).And.All.EqualTo(16_000), "the voice pack hears each on its own");
    }
}
