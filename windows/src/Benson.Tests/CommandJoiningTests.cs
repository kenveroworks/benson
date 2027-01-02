using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Headless;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// "Translate the selected text ... into Spanish": the pause ends the turn, and what follows completes the command as long
/// as it has done nothing. The voice side and the orchestrator together, against a local model that answers on cue.
/// </summary>
[TestFixture]
public sealed class CommandJoiningTests
{
    private string _dir = "";

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"benson-join-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        ShortAnswerWindow.Close();
    }

    [TearDown]
    public void TearDown()
    {
        ShortAnswerWindow.Close();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    /// <summary>A whole Benson without microphone, screen or network: words go in, what it typed comes out.</summary>
    internal sealed class Rig : IDisposable
    {
        public readonly HeadlessRunTests.StubInput Input = new();
        public readonly HeadlessRunTests.FakeModelServer Model;
        public readonly AppState State;
        public readonly JarvisOrchestrator Brain;
        public readonly WakeAndSttController Voice;
        public readonly List<string> Notes = [];
        private readonly VoiceTurnPolicyTests.FakeSileroVad _silero = new();
        private readonly VoiceTurnPolicyTests.FakeWindowsSpeechEngine _speech = new();
        private readonly EarlybirdLocalStt _earlybird = new();

        public Rig(string dir, Func<int, string> plan)
        {
            Model = new HeadlessRunTests.FakeModelServer(plan);
            var secrets = new InMemorySecretStore();
            State = new AppState(secrets, earlybirdAvailable: false, settingsPath: Path.Combine(dir, "settings.json"),
                eventsLogPath: Path.Combine(dir, "events.log")) { WakeWord = "benson" };
            HeadlessTaskRunner.ApplyHeadlessSettings(State,
                new HeadlessProviderConfig(LLMProviderChoice.Custom, string.Empty, "fake-model", Model.BaseUrl));
            State.RefreshSecretStatus();
            var cues = new SilentSoundCuePlayer();
            var overlay = new HeadlessOverlayHost();
            var vision = new HeadlessRunTests.StubVision();
            Brain = new JarvisOrchestrator(
                State, secrets, new SafetyGate(), new ActionJournal(), new JarvisMemoryStore(Path.Combine(dir, "memory.md")),
                new GuideModeController(State, vision, cues, overlay),
                new HeadlessRunTests.StubAx(), Input, vision, new UnavailableScreenRecorder(), new HeadlessRunTests.StubTools(),
                new UnavailableParakeetStt(), _earlybird, new SilentTtsPlayer(), cues, overlay,
                resetSttForConfirmation: () => { }, markEmergencyStop: () => { },
                openMicStillInUse: () => { }, forceSleepStt: () => { }, setMicMuted: _ => { });
            Voice = new WakeAndSttController(State, new VoiceTurnPolicyTests.FakeAudioCaptureService(), _earlybird,
                new UnavailableParakeetStt(), _silero, _speech, cues, hasRunningTask: () => Brain.HasRunningTask)
            {
                Joining = Brain.CommandJoining
            };
            Brain.SecondsSinceLastWord = Voice.SecondsSinceLastWord;
            Brain.LooksAtTheEnd = false;
            Voice.CommandCommitted += (c, open) => Brain.HandleUserCommand(c, open);
            Voice.SteeringNoteReceived += (n, open) =>
            {
                lock (Notes) Notes.Add(n);
                Brain.InjectSteeringNote(n, open);
            };
        }

        public string[] Typed { get { lock (Input.Typed) return [.. Input.Typed]; } }
        public string[] NotesSoFar { get { lock (Notes) return [.. Notes]; } }

        public void Dispose()
        {
            Voice.Dispose();
            Brain.EmergencyStop();
            Brain.Dispose();
            Model.Dispose();
            _silero.Dispose();
            _speech.Dispose();
            _earlybird.Dispose();
        }
    }

    private static async Task<bool> Until(Func<bool> done, int ms = 15_000)
    {
        for (int waited = 0; waited < ms; waited += 20)
        {
            if (done()) return true;
            await Task.Delay(20);
        }
        return done();
    }

    private static string Type(string text, bool done) =>
        $"{{\"actions\":[{{\"op\":\"type_text\",\"text\":\"{text}\"}}],\"done\":{(done ? "true" : "false")},\"need_screenshot\":false,\"escalate_deep\":false}}";

    [Test]
    [CancelAfter(60_000)]
    public async Task WhatFollowsAPauseCompletesTheCommand()
    {
        using var firstAnswer = new ManualResetEventSlim();
        using var rig = new Rig(_dir, turn =>
        {
            if (turn > 1) return Type("whole", done: true);
            firstAnswer.Wait(20_000);
            return Type("half", done: true);
        });
        rig.Brain.LooksAtTheEnd = true;
        rig.Voice.HandleTranscriptForTest("Benson, translate the selected text", isFinal: true);
        Assert.That(await Until(() => rig.Model.Turns == 1), Is.True, "the first part goes to the model at once");

        rig.Voice.HandleTranscriptForTest("into Spa", isFinal: false);
        firstAnswer.Set();
        await Task.Delay(700);
        Assert.That(rig.Typed, Is.Empty, "no step for half a sentence while the rest is being said");

        rig.Voice.HandleTranscriptForTest("into Spanish", isFinal: true);
        Assert.That(await Until(() => rig.Typed.Length > 0 && !rig.Brain.HasRunningTask), Is.True);
        Assert.That(rig.Typed, Is.EqualTo(new[] { "whole" }));
        Assert.That(rig.NotesSoFar, Is.Empty);
        Assert.That(await Until(() => rig.Model.Turns == 3), Is.True, "the look at the end");
        foreach (var asked in rig.Model.Bodies.ToArray()[1..])
        {
            Assert.That(asked, Does.Contain("translate the selected text into Spanish"));
            Assert.That(System.Text.RegularExpressions.Regex.Count(asked, "translate the selected text(?! into Spanish)"), Is.Zero,
                "the first part is gone from the conversation, and from what the user said before");
        }
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ACommandThatHasActedIsNotStartedOver()
    {
        using var secondAnswer = new ManualResetEventSlim();
        using var rig = new Rig(_dir, turn =>
        {
            if (turn == 1) return Type("first step", done: false);
            if (turn == 2) secondAnswer.Wait(20_000);
            return "{\"say\":\"Done.\",\"actions\":[],\"done\":true,\"need_screenshot\":false,\"escalate_deep\":false}";
        });
        rig.Voice.HandleTranscriptForTest("Benson, write down the total", isFinal: true);
        Assert.That(await Until(() => rig.Typed.Length == 1 && rig.Model.Turns == 2), Is.True);
        rig.Voice.HandleTranscriptForTest("use the second column", isFinal: true);
        Assert.That(await Until(() => rig.NotesSoFar.Length == 1), Is.True, "it goes to the running task as a note, as before");
        secondAnswer.Set();
        Assert.That(await Until(() => !rig.Brain.HasRunningTask), Is.True);
        Assert.That(rig.Typed, Is.EqualTo(new[] { "first step" }), "the first step is not done again");
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task NoiseRightAfterACommandLetsItCarryOn()
    {
        using var answer = new ManualResetEventSlim();
        using var rig = new Rig(_dir, _ => { answer.Wait(20_000); return Type("text", done: true); });
        rig.Voice.HandleTranscriptForTest("Benson, sort the list by price", isFinal: true);
        Assert.That(await Until(() => rig.Model.Turns == 1), Is.True);
        rig.Voice.HandleTranscriptForTest("okay", isFinal: true);
        answer.Set();
        Assert.That(await Until(() => rig.Typed.Length == 1, 5_000), Is.True, "nothing holds the task back");
        Assert.That(rig.NotesSoFar, Is.Empty);
    }

    /// <summary>
    /// "Send a note to my ... brother": the last word is said while the first part is still being written down, and no live
    /// words follow that would show it.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    [CancelAfter(60_000)]
    public async Task WhatIsSaidWhileACommandIsWrittenDownIsNotLost(bool speaksOn)
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true) { Awake = true };
        ears.Voice.CommandCommitted += (_, _) => ears.IsWorking = true;
        ears.Hum();
        ears.Say("send a note to my");
        Assert.That(await Until(() => ears.Pack.IsBusy), Is.True);
        if (speaksOn) ears.Hum();
        ears.Voice.TakeLiveWords(new EarlybirdUpdate(1, "brother", [new EarlybirdWord("brother", 0.9f)], []));
        ears.Pack.Answer.SetResult("Send a note to my");
        Assert.That(await Until(() => ears.Heard.Count == 1), Is.True);
        Assert.That(await Until(() => ears.Notes.Count == 1, 4_000), Is.EqualTo(speaksOn),
            "without speech since then it is only the end of the command, heard late");
        Assert.That(ears.Heard, Has.Count.EqualTo(1));
    }

    /// <summary>
    /// The "ts" of "sheets" is as quiet as a pause, and comes when the pass at the pause has begun: one more hears all of it.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    [CancelAfter(60_000)]
    public async Task TheSoftEndOfTheLastWordIsHeardToo(bool endsSoftly)
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true) { Awake = true };
        ears.Pack.Hears = "Cancel, I meant the garden, not the sheets.";
        ears.Hear(SpeechLoudnessTests.Speech(1.6, 6_000));
        ears.Partial("cancel I meant the garden not the sheets");
        var began = Environment.TickCount64;
        // Sound comes as fast as it is made.
        for (int at = 0; at < 1_200 && ears.Heard.Count == 0; at += 20)
        {
            ears.Hear(endsSoftly && at < 260 ? SpeechLoudnessTests.Speech(0.02, 850) : new short[320]);
            int ahead = (int)(at + 20 - (Environment.TickCount64 - began));
            if (ahead > 0) await Task.Delay(ahead);
        }
        Assert.That(await Until(() => ears.Heard.Count == 1), Is.True);
        int[] passes;
        lock (ears.Pack.Samples) passes = [.. ears.Pack.Samples];
        const int fifthOfASecondLater = 25_600 + 3_840;
        Assert.That(passes[^1], endsSoftly ? Is.GreaterThanOrEqualTo(fifthOfASecondLater) : Is.LessThan(fifthOfASecondLater),
            "when only quiet follows, nothing waits for more: " + string.Join(", ", passes));
    }

    /// <summary>
    /// Late live words of the command itself, and then a sound: the recognizer has started over since, so they are not taken for
    /// something that was said after it. With the name in front, the command would otherwise be carried out twice in one.
    /// </summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task TheCommandsOwnLateWordsAreNotHeardAgainAfterASound()
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true) { Awake = true };
        ears.Voice.CommandCommitted += (_, _) => ears.IsWorking = true;
        int taken = 0;
        ears.Voice.CommandTaken = () =>
        {
            if (++taken == 1) ears.Voice.TakeLiveWords(new EarlybirdUpdate(1, "benson water the plants on the", [new EarlybirdWord("the", 0.9f)], []));
        };
        ears.Hum();
        ears.Say("Benson, water the plants on the balcony");
        Assert.That(await Until(() => ears.Pack.IsBusy), Is.True);
        ears.Hum();
        ears.Pack.Answer.SetResult("Benson, water the plants on the balcony.");
        Assert.That(await Until(() => ears.Heard.Count == 1), Is.True);
        await Task.Delay(2_500);
        Assert.That(ears.Heard, Has.Count.EqualTo(1));
        Assert.That(ears.Notes, Is.Empty);
    }

    /// <summary>
    /// The live words had more in them than was said ("Yeah."), and nothing comes of it. Benson listens again, instead of staying
    /// on "Thinking" until somebody says its name.
    /// </summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task WhenNothingComesOfItBensonListensAgain()
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true) { Awake = true };
        ears.Pack.Hears = "Yeah.";
        ears.Hum();
        ears.Say("we should do that");
        Assert.That(await Until(() => ears.Heard.Count == 1), Is.True);
        Assert.That(await Until(() => ears.State.Phase == JarvisPhase.Sleeping, 2_000), Is.True, "not stuck");
        ears.Pack.Hears = "Open the calendar.";
        ears.Hum();
        ears.Say("open the calendar");
        Assert.That(await Until(() => ears.Heard.Count == 2), Is.True);
        Assert.That(ears.Heard[1].Command, Is.EqualTo("Open the calendar."));
    }

    /// <summary>The live words made something else of the name, and the last pass hears nothing but it: Benson was called.</summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task TheNameTheLiveWordsMissedIsACall()
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true) { Awake = true };
        ears.Pack.Hears = "Benson.";
        ears.Hum();
        ears.Say("vincent");
        Assert.That(await Until(() => ears.State.Phase == JarvisPhase.Listening), Is.True);
        Assert.That(ears.Heard, Is.Empty, "a name is no command");
        ears.Pack.Hears = "Open the calendar.";
        ears.Hum();
        ears.Say("open the calendar");
        Assert.That(await Until(() => ears.Heard.Count == 1), Is.True);
        Assert.That(ears.Heard[0].Command, Is.EqualTo("Open the calendar."));
        Assert.That(ears.Heard[0].FromOpenMic, Is.False, "it was called for this");
    }

    /// <summary>"Benson, um ... [pause] ... open the calendar": it listens on, and what comes next needs no name.</summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task WhoeverCallsAndThinksFirstIsStillHeard()
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true) { Awake = true };
        ears.Pack.Hears = "Benson, um.";
        for (int i = 1; i <= 2; i++)
        {
            ears.Hum();
            ears.Say(i == 1 ? "benson um" : "um");
            Assert.That(await Until(() => ears.State.GetRecentLog().Count(line => line.Contains("still listening")) == i), Is.True, $"round {i}");
            Assert.That(ears.State.Phase, Is.EqualTo(JarvisPhase.Listening));
        }
        Assert.That(ears.Heard, Is.Empty, "an \"um\" is no command");
        ears.Pack.Hears = "Open the calendar.";
        ears.Hum();
        ears.Say("open the calendar");
        Assert.That(await Until(() => ears.Heard.Count == 1), Is.True);
        Assert.That(ears.Heard[0].Command, Is.EqualTo("Open the calendar."));
        Assert.That(ears.Heard[0].FromOpenMic, Is.False, "it was called for this");
    }

    /// <summary>But not for ever: a room full of noise cannot keep it open.</summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task ACallWithNothingBehindItEnds()
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true) { Awake = true };
        ears.Pack.Hears = "Um.";
        int rounds = 0;
        for (; rounds < 8; rounds++)
        {
            ears.Hum();
            ears.Say(rounds == 0 ? "benson um" : "um");
            int now = rounds + 1;
            if (!await Until(() => ears.State.GetRecentLog().Count(line => line.Contains("still listening")) == now, ms: 3_000)) break;
        }
        Assert.That(rounds, Is.EqualTo(3));
    }

    /// <summary>
    /// The live words can be written over a moment after the command was taken, and get shorter by it. They are not a
    /// command of their own.
    /// </summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task ALateLiveWordDoesNotPushTheCommandOut()
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true) { Awake = true };
        ears.Voice.CommandCommitted += (_, _) => ears.IsWorking = true;
        int taken = 0;
        ears.Voice.CommandTaken = () =>
        {
            if (++taken > 1) return;
            ears.Voice.TakeLiveWords(new EarlybirdUpdate(1, "water the plant on balcony",
                [new EarlybirdWord("water", 0.9f), new EarlybirdWord("balcony", 0.9f)], []));
        };
        async Task Quiet(int tenths)
        {
            for (int i = 0; i < tenths; i++)
            {
                ears.Voice.HandleAudioFrame16k([], new short[1_600]);
                await Task.Delay(100);
            }
        }
        ears.Hum();
        await Quiet(6);
        ears.Say("water the plants on the bal");
        Assert.That(await Until(() => ears.Pack.IsBusy), Is.True);
        await Quiet(25);
        ears.Pack.Answer.SetResult("Water the plants on the balcony.");
        Assert.That(await Until(() => ears.Heard.Count == 1), Is.True);
        await Task.Delay(300);
        Assert.That(taken, Is.EqualTo(1));
        Assert.That(ears.Heard.Select(h => h.Command), Is.EqualTo(new[] { "Water the plants on the balcony." }));
        Assert.That(ears.Notes, Is.Empty);
    }

    /// <summary>
    /// The rest is said while the first part is still being written down: both are heard again as one. When Benson made a
    /// sound in between, only the rest is, and the first part keeps the words it had.
    /// </summary>
    [TestCase(false, "Send a note to my brother about the boat")]
    [TestCase(true, "Send a note to my Send a note to my brother about the boat")]
    [CancelAfter(60_000)]
    public async Task WhatIsSaidDuringTheHandOverIsHeardWithTheBeginning(bool soundInBetween, string expected)
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true) { Awake = true };
        var task = Guid.NewGuid();
        var joined = new List<string>();
        ears.Voice.Joining = new CommandJoining(() => ears.IsWorking ? task : null, id => id == task, _ => { }, () => { },
            (_, words, _, _) => { lock (joined) joined.Add(words); return task; });
        ears.Voice.CommandCommitted += (_, _) => ears.IsWorking = true;
        ears.Hum();
        ears.Say("send a note to my");
        Assert.That(await Until(() => ears.Pack.IsBusy), Is.True);
        ears.Hum();
        // A slow computer gets to this only now.
        ears.Voice.BeginRecognitionSession(goesOn: true);
        int first = ears.Pack.Samples[0];
        ears.Pack.Hears = "Send a note to my brother about the boat";
        ears.Pack.Answer.SetResult("Send a note to my");
        Assert.That(await Until(() => ears.Heard.Count == 1), Is.True);
        if (soundInBetween)
        {
            ears.Voice.SetOutputSpeechMuted(true);
            ears.Voice.SetOutputSpeechMuted(false);
            ears.Hum();
        }
        ears.Partial("brother about the boat");
        ears.Say("brother about the boat");
        Assert.That(await Until(() => joined.Count == 1), Is.True);
        Assert.That(joined[0], Is.EqualTo(expected));
        if (!soundInBetween) Assert.That(ears.Pack.Samples[^1], Is.GreaterThanOrEqualTo(first + 15_000), "the beginning is in it");
    }

    /// <summary>
    /// The user goes on while the first two parts are still being joined: the third belongs to the same command, which waits
    /// for it all the time.
    /// </summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task WhoGoesOnWhileTheirWordsAreJoinedIsStillWaitedFor()
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true) { Awake = true };
        var task = Guid.NewGuid();
        Guid? held = null;
        var joined = new List<string>();
        ears.Voice.Joining = new CommandJoining(() => ears.IsWorking ? task : null, id => id == task, id => held = id, () => held = null,
            (id, words, _, _) =>
            {
                if (id != task) return null;
                lock (joined) joined.Add(words);
                held = null;
                return task = Guid.NewGuid();
            });
        ears.Voice.CommandCommitted += (_, _) => ears.IsWorking = true;
        ears.Pack.Hears = "Send a note to my";
        ears.Hum();
        ears.Say("send a note to my");
        Assert.That(await Until(() => ears.Heard.Count == 1), Is.True);

        ears.Pack.Hears = null;
        ears.Hum();
        ears.Partial("brother and");
        ears.Say("brother and sister");
        Assert.That(await Until(() => ears.Pack.IsBusy), Is.True);
        ears.Hum();
        ears.Partial("about the");
        ears.Pack.Hears = "Send a note to my brother and sister about the boat";
        ears.Pack.Answer.SetResult("Send a note to my brother and sister");
        Assert.That(await Until(() => joined.Count == 1), Is.True);
        await Task.Delay(200);
        Assert.That(held, Is.EqualTo(task), "the new task waits while they speak");

        ears.Say("about the boat");
        Assert.That(await Until(() => joined.Count == 2), Is.True);
        Assert.That(joined, Is.EqualTo(new[] { "Send a note to my brother and sister", "Send a note to my brother and sister about the boat" }));
        Assert.That(ears.Notes, Is.Empty);
        Assert.That(await Until(() => held is null), Is.True, "and goes on afterwards");
    }

    /// <summary>
    /// While a video plays, speech needs the name, but not in the middle of a sentence that began with it. In a call it always
    /// does, and a video as loud as the user cannot be told from them.
    /// </summary>
    [TestCase(0.05, 1.0, false, true, TestName = "TheRestOfARequestIsHeardOverAVideo")]
    [TestCase(0.05, 0.05, false, false, TestName = "WhatTheVideoSaysNextIsNoRestOfARequest")]
    [TestCase(0.6, 1.0, false, false, TestName = "OverALoudVideoTheRestNeedsTheName")]
    [TestCase(0.05, 1.0, true, false, TestName = "InACallTheRestNeedsTheName")]
    [CancelAfter(60_000)]
    public async Task TheRestOverAVideo(double video, double next, bool isInCall, bool joins)
    {
        static short[] Voice(double seconds, double level) => SpeechLoudnessTests.Speech(seconds, 8_000 * level);
        using var ears = new NameCheckTests.Ears(withVoicePack: true) { Awake = true };
        var task = Guid.NewGuid();
        var joined = new List<string>();
        int looks = 0;
        ears.Voice.IsOpenMicHeldForMedia = () => Interlocked.Increment(ref looks) > 0;
        ears.Voice.IsInCall = () => isInCall;
        ears.Voice.Joining = new CommandJoining(() => ears.IsWorking ? task : null, id => id == task, _ => { }, () => { },
            (_, words, _, _) => { lock (joined) joined.Add(words); return task; });
        ears.Voice.CommandCommitted += (_, _) => ears.IsWorking = true;
        ears.Hear(Voice(9, video));
        Assert.That(await Until(() => looks >= 8), Is.True);
        await Task.Delay(50);
        ears.Pack.Hears = "Send a note to my";
        ears.Hear(Voice(1.5, 1));
        ears.Say("benson send a note to my");
        Assert.That(await Until(() => ears.Heard.Count == 1), Is.True);

        ears.Pack.Hears = "Send a note to my brother about the boat";
        ears.Hear([.. Voice(0.4, video), .. Voice(1.2, next)]);
        ears.Partial("brother about the");
        ears.Say("brother about the boat");
        Assert.That(await Until(() => joined.Count == 1, joins ? 15_000 : 700), Is.EqualTo(joins));
        Assert.That(joined, Is.EqualTo(joins ? new[] { "Send a note to my brother about the boat" } : []));
        Assert.That(ears.Heard, Has.Count.EqualTo(1));
        Assert.That(ears.Notes, Is.Empty);
    }

    /// <summary>The live words are English guesses in any other language: they decide nothing and are never carried out.</summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task InAnotherLanguageTheGuessedWordsAreNeitherJudgedNorCarriedOut()
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true) { Awake = true };
        ears.State.PreferredSpeechLanguages = ["nl-NL"];
        var task = Guid.NewGuid();
        var joined = new List<string>();
        ears.Voice.Joining = new CommandJoining(() => ears.IsWorking ? task : null, id => id == task, _ => { }, () => { },
            (_, words, _, _) => { lock (joined) joined.Add(words); return task; });
        ears.Voice.CommandCommitted += (_, _) => ears.IsWorking = true;

        ears.Pack.Hears = "";
        ears.Hum();
        ears.Say("set a wrecker four");
        Assert.That(await Until(() => ears.Pack.Samples.Count >= 2), Is.True, "heard once more");
        Assert.That(ears.Pack.Samples[1], Is.EqualTo(ears.Pack.Samples[0] + 3_200), "with a moment of silence in front");
        await Task.Delay(300);
        Assert.That(ears.Heard, Is.Empty);

        ears.Pack.Hears = "Zet een wekker voor";
        ears.Hum();
        ears.Say("set a wrecker four");
        Assert.That(await Until(() => ears.Heard.Count == 1), Is.True);
        Assert.That(ears.Heard[0].Command, Is.EqualTo("Zet een wekker voor"));

        ears.Pack.Hears = "Zet een wekker voor zeven uur";
        ears.Hum();
        ears.Partial("say even");
        ears.Say("uh");
        Assert.That(await Until(() => joined.Count == 1), Is.True, "what sounds like nothing in English was the time");
        Assert.That(joined[0], Is.EqualTo("Zet een wekker voor zeven uur"));
        Assert.That(ears.Heard, Has.Count.EqualTo(1));
    }

    [TestCase("Open het bericht.", "open het bericht", true)]
    [TestCase("¿Qué hora es?", "Qué hora es", true)]
    [TestCase("Open het bericht.", "Open het bericht van de school.", false)]
    [TestCase("Remind me", "Remind Lee", false)]
    public void ASoundAfterTheCommandAddsNothing(string first, string whole, bool nothing) =>
        Assert.That(CommandJoining.AddsNothing(first, whole), Is.EqualTo(nothing));

    [TestCase(1_000, 90_000, 0, true)]
    [TestCase(1_000, 90_000, 1_000, true)]
    [TestCase(1_000, 90_000, 40_000, false, Description = "Benson's own sound, or others who talked, came in between")]
    [TestCase(1_000, 300_000, 0, false, Description = "too long ago")]
    public void TheBeginningIsHeardAgainOnlyWhenItIsStillThere(long commandStart, long end, long usableFrom, bool whole) =>
        Assert.That(CommandJoining.IsWhole(commandStart, end, usableFrom, kept: 262_144), Is.EqualTo(whole));

    // Somebody else in the room

    private static void Hear(Rig rig, double seconds, double amplitude, double pitch = 180)
    {
        var audio = SpeechLoudnessTests.Speech(seconds, amplitude, pitch: pitch);
        for (int i = 0; i + 320 <= audio.Length; i += 320) rig.Voice.HandleAudioFrame16k([], audio[i..(i + 320)]);
    }

    [TestCase(1.0, "until the soup is done", "whole", TestName = "The user goes on: one sentence")]
    [TestCase(0.55, "until the soup is done", "maybe", TestName = "Perhaps somebody nearby: the model decides")]
    [TestCase(0.55, "until the soup is done", "maybe", 5.0, TestName = "Perhaps somebody nearby, for longer: it is still the model that decides")]
    [TestCase(0.55, "Benson, until the soup is done", "whole", TestName = "Perhaps somebody nearby, but with the name: it is for Benson")]
    [TestCase(0.2, "until the soup is done", "first", TestName = "Somebody across the room: the command carries on alone")]
    [CancelAfter(60_000)]
    public async Task WhoSpeaksRightAfterACommandIsKnownByHowLoudTheyAre(double times, string goesOn, string typed, double seconds = 1.3)
    {
        using var answer = new ManualResetEventSlim();
        Rig? made = null;
        using var rig = made = new Rig(_dir, turn =>
        {
            answer.Wait(20_000);
            var asked = made!.Model.Bodies.ToArray()[turn - 1];
            return Type(asked.Contains("the microphone heard") ? "maybe" : asked.Contains("until the soup is done") ? "whole" : "first", done: true);
        });
        rig.Voice.Start();
        rig.State.IsSessionAwake = true;
        Hear(rig, 1.6, 6_000);
        rig.Voice.HandleTranscriptForTest("Benson, remind me", isFinal: true);
        Assert.That(await Until(() => rig.Model.Turns == 1), Is.True);
        Hear(rig, 0.4, 0);
        Hear(rig, seconds, 6_000 * times);
        rig.Voice.HandleTranscriptForTest(goesOn, isFinal: false);
        rig.Voice.HandleTranscriptForTest(goesOn, isFinal: true);
        await Task.Delay(300);
        answer.Set();
        Assert.That(await Until(() => rig.Typed.Length > 0 && !rig.Brain.HasRunningTask), Is.True);
        Assert.That(rig.Typed, Is.EqualTo(new[] { typed }));
        Assert.That(rig.NotesSoFar, Is.Empty);
    }

    /// <summary>With a voice model: from across the room it is still the same voice, and somebody as close is still somebody else.</summary>
    [TestCase(0.2, 180, "whole", TestName = "The user goes on from across the room: one sentence")]
    [TestCase(1.0, 300, "first", TestName = "Somebody as close as the user: the command carries on alone")]
    [TestCase(0.2, 285, "first", TestName = "Not surely the same voice: the loudness decides")]
    [CancelAfter(60_000)]
    public async Task WhoSpeaksRightAfterACommandIsKnownByTheirVoice(double times, double pitch, string typed)
    {
        using var answer = new ManualResetEventSlim();
        Rig? made = null;
        using var rig = made = new Rig(_dir, turn =>
        {
            answer.Wait(20_000);
            return Type(made!.Model.Bodies.ToArray()[turn - 1].Contains("until the soup is done") ? "whole" : "first", done: true);
        });
        rig.Voice.VoiceModel = new CallerVoiceTests.PitchVoice();
        rig.Voice.Start();
        rig.State.IsSessionAwake = true;
        Hear(rig, 1.6, 6_000);
        await PauseAsync(rig, "Benson, remind me");
        rig.Voice.HandleTranscriptForTest("Benson, remind me", isFinal: true);
        Assert.That(await Until(() => rig.Model.Turns == 1), Is.True);
        Hear(rig, 0.4, 0);
        Hear(rig, 2.2, 6_000 * times, pitch);
        rig.Voice.HandleTranscriptForTest("until the", isFinal: false);
        rig.Voice.HandleTranscriptForTest("until the soup is", isFinal: false);
        await Task.Delay(100);
        rig.Voice.HandleTranscriptForTest("until the soup is done", isFinal: true);
        await Task.Delay(300);
        answer.Set();
        Assert.That(await Until(() => rig.Typed.Length > 0 && !rig.Brain.HasRunningTask), Is.True);
        Assert.That(rig.Typed, Is.EqualTo(new[] { typed }));
        Assert.That(rig.NotesSoFar, Is.Empty);
    }

    [TestCase(0.15, 180, true, TestName = "The user calls out a command from across the room")]
    [TestCase(1.0, 300, false, TestName = "Somebody next to the user talks")]
    [CancelAfter(60_000)]
    public async Task InTheOpenMicTheVoiceThatCalledCounts(double times, double pitch, bool counts)
    {
        using var rig = new Rig(_dir, _ => Type("done", done: true));
        List<string> heard = [];
        rig.Voice.CommandCommitted += (c, _) => { lock (heard) heard.Add(c); };
        rig.Voice.VoiceModel = new CallerVoiceTests.PitchVoice();
        rig.Voice.Start();
        rig.State.IsSessionAwake = true;
        Hear(rig, 1.6, 6_000);
        await PauseAsync(rig, "Benson, sort the list by price");
        rig.Voice.HandleTranscriptForTest("Benson, sort the list by price", isFinal: true);
        Assert.That(await Until(() => rig.Typed.Length == 1 && !rig.Brain.HasRunningTask && rig.State.Phase == JarvisPhase.Sleeping), Is.True);
        await Task.Delay(1_600);
        Hear(rig, 2.2, 6_000 * times, pitch);
        await PauseAsync(rig, "open the calendar");
        rig.Voice.HandleTranscriptForTest("open the calendar", isFinal: true);
        await Until(() => { lock (heard) return heard.Count == 2; }, counts ? 5_000 : 800);
        Assert.That(heard, Has.Count.EqualTo(counts ? 2 : 1));
    }

    /// <summary>A rig that has done one command of the user's, whose voice it knows.</summary>
    private async Task<(Rig Rig, List<string> Heard)> AfterACommandAsync(IVoiceModel voice, Func<int, string>? plan = null)
    {
        var rig = new Rig(_dir, plan ?? (_ => Type("done", done: true)));
        List<string> heard = [];
        rig.Voice.CommandCommitted += (c, _) => { lock (heard) heard.Add(c); };
        rig.Voice.VoiceModel = voice;
        rig.Voice.Start();
        rig.State.IsSessionAwake = true;
        Hear(rig, 1.6, 6_000);
        await PauseAsync(rig, "Benson, sort the list by price");
        rig.Voice.HandleTranscriptForTest("Benson, sort the list by price", isFinal: true);
        Assert.That(await Until(() => rig.Typed.Length == 1), Is.True);
        return (rig, heard);
    }

    private static async Task SayAsync(Rig rig, string words, double seconds, double times, double pitch)
    {
        Hear(rig, seconds, 6_000 * times, pitch);
        await PauseAsync(rig, words);
        rig.Voice.HandleTranscriptForTest(words, isFinal: true);
        await Task.Delay(100);
    }

    /// <summary>Somebody else talks on in pieces that are too short to know a voice by.</summary>
    [TestCase(0.55, 300, 0, false, TestName = "They go on: it is still them")]
    [TestCase(0.95, 300, 0, false, TestName = "They go on, as loud as the user is")]
    [TestCase(0.7, 180, 0, true, TestName = "The user goes on after them, not much louder")]
    [TestCase(1.0, 180, 0, true, TestName = "The user speaks up right after them")]
    [TestCase(0.55, 180, 3.5, true, TestName = "Some time later a soft voice may be the user")]
    [CancelAfter(60_000)]
    public async Task WhatFollowsSomebodyElsesWordsAtOnceIsTheirsToo(double times, double pitch, double pause, bool counts)
    {
        var (rig, heard) = await AfterACommandAsync(new CallerVoiceTests.PitchVoice());
        using var _ = rig;
        Assert.That(await Until(() => !rig.Brain.HasRunningTask && rig.State.Phase == JarvisPhase.Sleeping), Is.True);
        await Task.Delay(1_600);
        await SayAsync(rig, "show me the pictures from Rome", 2.2, 0.55, 300);
        Assert.That(heard, Has.Count.EqualTo(1), "another voice");
        await Task.Delay((int)(pause * 1_000));
        await SayAsync(rig, "open the album", 0.7, times, pitch);
        await Until(() => { lock (heard) return heard.Count == 2; }, counts ? 5_000 : 800);
        Assert.That(heard, Has.Count.EqualTo(counts ? 2 : 1));
    }

    /// <summary>"Benson", and then somebody asks for a site: it opens while they are still talking, for the user only.</summary>
    [TestCase(1.0, true, TestName = "The user goes on after a pause: the site opens early")]
    [TestCase(0.25, false, TestName = "Somebody across the room goes on: nothing opens early")]
    [CancelAfter(60_000)]
    public async Task NothingOpensEarlyForSomebodyElse(double times, bool opens)
    {
        var (rig, _) = await AfterACommandAsync(new CallerVoiceTests.PitchVoice());
        using var __ = rig;
        Assert.That(await Until(() => !rig.Brain.HasRunningTask && rig.State.Phase == JarvisPhase.Sleeping), Is.True);
        await Task.Delay(1_600);
        int opened = 0;
        rig.Voice.SpeculativeTargetDetected += _ => Interlocked.Increment(ref opened);
        Hear(rig, 0.8, 6_000);
        rig.Voice.HandleTranscriptForTest("Benson", isFinal: false);
        Hear(rig, 0.4, 0);
        Hear(rig, 0.9, 6_000 * times);
        rig.Voice.HandleTranscriptForTest("Benson, go to YouTube and", isFinal: false);
        Assert.That(opened, Is.EqualTo(opens ? 1 : 0));
    }

    /// <summary>The end of a cut sentence is taken for some seconds, whatever its words are. Not once somebody else has spoken.</summary>
    [TestCase(false, true, TestName = "The rest of the user's own sentence")]
    [TestCase(true, false, TestName = "Somebody else has spoken in between")]
    [CancelAfter(60_000)]
    public async Task ASentenceIsOverOnceSomebodyElseSpeaks(bool othersSpeak, bool counts)
    {
        using var answer = new ManualResetEventSlim();
        var (rig, _) = await AfterACommandAsync(new CallerVoiceTests.PitchVoice(), turn =>
        {
            if (turn > 1) answer.Wait(20_000);
            return Type("step", done: turn > 1);
        });
        using var __ = rig;
        await Task.Delay(1_600);
        if (othersSpeak) await SayAsync(rig, "the boat leaves at nine from the old harbour", 2.2, 1.0, 300);
        Assert.That(rig.NotesSoFar, Is.Empty);
        await SayAsync(rig, "the ones from March", 0.7, 0.8, 180);
        await Until(() => rig.NotesSoFar.Length == 1, counts ? 5_000 : 800);
        Assert.That(rig.NotesSoFar, Is.EqualTo(counts ? new[] { "the ones from March" } : []));
        answer.Set();
    }

    [TestCase(1.0, 180, true, TestName = "The user answers")]
    [TestCase(1.0, 300, false, TestName = "Somebody next to the user is no answer")]
    [TestCase(0.2, 180, true, TestName = "The user answers from across the room")]
    [CancelAfter(60_000)]
    public async Task BensonsQuestionIsAnsweredByWhoeverItWasAsked(double times, double pitch, bool counts)
    {
        var (rig, heard) = await AfterACommandAsync(new CallerVoiceTests.PitchVoice());
        using var _ = rig;
        Assert.That(await Until(() => !rig.Brain.HasRunningTask && rig.State.Phase == JarvisPhase.Sleeping), Is.True);
        await Task.Delay(1_600);
        ShortAnswerWindow.Open(20);
        await SayAsync(rig, "the second one please", 2.2, times, pitch);
        await Until(() => { lock (heard) return heard.Count == 2; }, counts ? 5_000 : 800);
        Assert.That(heard, Has.Count.EqualTo(counts ? 2 : 1));
    }

    /// <summary>A computer that takes as long to know a voice as the pause that ends a command.</summary>
    private sealed class SlowVoice : IVoiceModel
    {
        private readonly CallerVoiceTests.PitchVoice _voice = new();
        public bool IsReady => true;
        public void WarmLoadIfCached() { }
        public Task<bool> DownloadAndLoadAsync(IProgress<string>? status = null, CancellationToken ct = default) => Task.FromResult(true);
        public void Dispose() { }
        public float[]? VoiceOf(ReadOnlySpan<short> pcm16k)
        {
            Thread.Sleep(280);
            return _voice.VoiceOf(pcm16k);
        }
    }

    [TestCase(300, false, TestName = "Somebody else is known in time")]
    [TestCase(180, true, TestName = "The user is known in time")]
    [CancelAfter(60_000)]
    public async Task ACommandWaitsForTheVoice(double pitch, bool counts)
    {
        var (rig, heard) = await AfterACommandAsync(new SlowVoice());
        using var _ = rig;
        Assert.That(await Until(() => !rig.Brain.HasRunningTask && rig.State.Phase == JarvisPhase.Sleeping), Is.True);
        await Task.Delay(1_600);
        typeof(WakeAndSttController).GetMethod("SetUsingEarlybirdLocked", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(rig.Voice, [true]);
        Hear(rig, 2.2, 6_000 * (counts ? 0.3 : 0.55), pitch);
        rig.Voice.HandleTranscriptForTest("open the calendar", isFinal: false);
        for (int i = 0; i < 60; i++)
        {
            Hear(rig, 0.02, 0);
            await Task.Delay(20);
        }
        await Until(() => { lock (heard) return heard.Count == 2; }, counts ? 5_000 : 800);
        Assert.That(heard, Has.Count.EqualTo(counts ? 2 : 1));
    }

    /// <summary>A message waits for a yes, and people nearby go on talking: only the user changes it.</summary>
    [TestCase(1.0, 180, "make it a bit shorter please", true, TestName = "The user changes the message")]
    [TestCase(0.15, 180, "make it a bit shorter please", true, TestName = "The user changes it from across the room")]
    [TestCase(1.0, 300, "make it a bit shorter please", false, TestName = "Somebody next to the user changes nothing")]
    [TestCase(1.0, 300, "Benson, make it a bit shorter", true, TestName = "Somebody else who says the name is heard")]
    [CancelAfter(60_000)]
    public async Task OnlyTheUserChangesTheMessage(double times, double pitch, string said, bool counts)
    {
        using var rig = new Rig(_dir, _ => Type("done", done: true));
        List<string> changes = [];
        rig.Voice.MessageAnswered += (words, _) => { lock (changes) changes.Add(words); };
        rig.Voice.VoiceModel = new CallerVoiceTests.PitchVoice();
        rig.Voice.Start();
        rig.State.IsSessionAwake = true;
        Hear(rig, 1.6, 6_000);
        await PauseAsync(rig, "Benson, sort the list by price");
        rig.Voice.HandleTranscriptForTest("Benson, sort the list by price", isFinal: true);
        Assert.That(await Until(() => rig.Typed.Length == 1 && !rig.Brain.HasRunningTask && rig.State.Phase == JarvisPhase.Sleeping), Is.True);
        var question = new PendingConfirmation("Send it to Sam", "", "See you at six", IsMessage: true);
        rig.State.PendingConfirmation = question;
        rig.State.Phase = JarvisPhase.Confirming;
        rig.Voice.ResetForConfirmation();
        await Task.Delay(400);
        Hear(rig, 2.2, 6_000 * times, pitch);
        rig.Voice.HandleTranscriptForTest(said, isFinal: false);
        for (int i = 0; i < 100; i++)
        {
            Hear(rig, 0.02, 0);
            await Task.Delay(20);
            lock (changes) if (changes.Count > 0) break;
        }
        Assert.That(changes, Has.Count.EqualTo(counts ? 1 : 0));
        Assert.That(rig.State.PendingConfirmation, Is.SameAs(question), "the message still waits");
        rig.State.PendingConfirmation = null;
        rig.State.Phase = JarvisPhase.Sleeping;
    }

    /// <summary>The live words are there, and the speaker is quiet long enough for the final pass and the voice check.</summary>
    private static async Task PauseAsync(Rig rig, string words)
    {
        rig.Voice.HandleTranscriptForTest(words, isFinal: false);
        for (int i = 0; i < 12; i++)
        {
            Hear(rig, 0.02, 0);
            await Task.Delay(20);
        }
        await Task.Delay(60);
    }

    /// <summary>Others talk in the room, then the user gives a command: only their own words are the command.</summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task ACommandGivenAfterOthersHaveTalkedStartsAfresh()
    {
        using var rig = new Rig(_dir, _ => Type("done", done: true));
        List<string> heard = [];
        rig.Voice.CommandCommitted += (c, _) => { lock (heard) heard.Add(c); };
        rig.Voice.Start();
        rig.State.IsSessionAwake = true;
        Hear(rig, 1.6, 6_000);
        rig.Voice.HandleTranscriptForTest("Benson, sort the list by price", isFinal: true);
        Assert.That(await Until(() => rig.Typed.Length == 1 && !rig.Brain.HasRunningTask && rig.State.Phase == JarvisPhase.Sleeping), Is.True);
        await Task.Delay(1_600);
        // As if Earlybird were listening: its model is not on the test machine.
        typeof(WakeAndSttController).GetMethod("SetUsingEarlybirdLocked", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(rig.Voice, [true]);

        Hear(rig, 2.6, 1_500);
        rig.Voice.HandleTranscriptForTest("can you help me with the early train", isFinal: false);
        Assert.That(rig.State.Phase, Is.EqualTo(JarvisPhase.Listening));
        Hear(rig, 0.6, 6_000);
        Assert.That(rig.State.Phase, Is.EqualTo(JarvisPhase.Sleeping), "what they said is dropped, and Benson is ready for a command");
        rig.Voice.HandleTranscriptForTest("open the calendar", isFinal: true);
        Assert.That(await Until(() => { lock (heard) return heard.Count == 2; }), Is.True);
        Assert.That(heard[1], Is.EqualTo("open the calendar").IgnoreCase);
    }

    /// <summary>Another one of those people sits close by, and is as loud as the user. A second of speech tells whose voice it is.</summary>
    [TestCase(300, false, TestName = "Somebody close by joins the talk of others")]
    [TestCase(180, true, TestName = "The user speaks up while others talk")]
    [CancelAfter(60_000)]
    public async Task WhoSpeaksUpWhileOthersTalkIsKnownByTheVoice(double pitch, bool counts)
    {
        var (rig, heard) = await AfterACommandAsync(new CallerVoiceTests.PitchVoice());
        using var _ = rig;
        Assert.That(await Until(() => !rig.Brain.HasRunningTask && rig.State.Phase == JarvisPhase.Sleeping), Is.True);
        await Task.Delay(1_600);
        typeof(WakeAndSttController).GetMethod("SetUsingEarlybirdLocked", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(rig.Voice, [true]);
        Hear(rig, 2.6, 900, 300);
        rig.Voice.HandleTranscriptForTest("we should leave before the rain starts", isFinal: false);
        await SayAsync(rig, "close the big window", 1.1, 1.0, pitch);
        await Until(() => { lock (heard) return heard.Count == 2; }, counts ? 5_000 : 800);
        Assert.That(heard, Has.Count.EqualTo(counts ? 2 : 1));
    }

    // Half a sentence, by the model's word

    private const string KeepListening = "{\"actions\":[{\"op\":\"keep_listening\"},{\"op\":\"type_text\",\"text\":\"half\"}],\"done\":true}";

    [Test]
    [CancelAfter(60_000)]
    public async Task NothingIsDoneForHalfASentence_AndTheRestCompletesItAlsoLater()
    {
        using var rig = new Rig(_dir, turn => turn == 1 ? KeepListening : Type(turn == 2 ? "half" : "whole", done: true));
        rig.Voice.HandleTranscriptForTest("Benson, open the drawing I got from", isFinal: true);
        Assert.That(await Until(() => rig.Model.Turns == 2), Is.True, "it is asked again at once about what there is");
        // Later than speech normally still belongs to the command before.
        await Task.Delay(1_900);
        Assert.That(rig.Typed, Is.Empty, "the second answer waits");
        rig.Voice.HandleTranscriptForTest("the architect", isFinal: true);
        Assert.That(await Until(() => rig.Typed.Length > 0 && !rig.Brain.HasRunningTask), Is.True);
        Assert.That(rig.Typed, Is.EqualTo(new[] { "whole" }));
        Assert.That(rig.NotesSoFar, Is.Empty);
        var bodies = rig.Model.Bodies.ToArray();
        Assert.That(bodies[0], Does.Contain("may still be in the middle of the sentence"));
        Assert.That(bodies[1], Does.Contain("this is all they said").And.Not.Contain("may still be in the middle"));
        Assert.That(bodies[2], Does.Contain("open the drawing I got from the architect").And.Contain("may still be in the middle"));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task WhenNothingMoreIsSaid_TheSecondAnswerIsUsed()
    {
        using var rig = new Rig(_dir, turn => turn == 1 ? KeepListening : Type("as it stands", done: true));
        var said = System.Diagnostics.Stopwatch.StartNew();
        rig.Voice.HandleTranscriptForTest("Benson, put the big one on", isFinal: true);
        Assert.That(await Until(() => rig.Typed.Length > 0 && !rig.Brain.HasRunningTask), Is.True, "it never hangs");
        Assert.That(said.Elapsed.TotalSeconds, Is.GreaterThan(SpokenPause.LimitSeconds - 0.3).And.LessThan(SpokenPause.LimitSeconds + 2.5));
        Assert.That(rig.Typed, Is.EqualTo(new[] { "as it stands" }));
        Assert.That(rig.Model.Turns, Is.EqualTo(2));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ATypedCommandIsNeverHalfASentence()
    {
        using var rig = new Rig(_dir, _ => Type("typed", done: true));
        rig.Brain.HandleUserCommand("open the drawing I got from");
        Assert.That(await Until(() => rig.Typed.Length > 0 && !rig.Brain.HasRunningTask), Is.True);
        Assert.That(rig.Model.Bodies.ToArray()[0], Does.Not.Contain("middle of the sentence"));
    }

    /// <summary>The step is offered in every request, so the model may take it for a typed command too. That has no pause to wait for.</summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task ATypedCommandIsAskedAboutOnceMoreAndNotHeld()
    {
        using var rig = new Rig(_dir, turn => turn == 1 ? KeepListening : Type("typed", done: true));
        var asked = System.Diagnostics.Stopwatch.StartNew();
        rig.Brain.HandleUserCommand("open the drawing I got from");
        Assert.That(await Until(() => rig.Typed.Length > 0 && !rig.Brain.HasRunningTask), Is.True);
        Assert.That(asked.Elapsed.TotalSeconds, Is.LessThan(SpokenPause.LimitSeconds));
        Assert.That(rig.Typed, Is.EqualTo(new[] { "typed" }));
        Assert.That(rig.Model.Turns, Is.EqualTo(2));
        Assert.That(rig.Model.Bodies.ToArray()[1], Does.Contain("this is all they said"));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ItIsAskedAgainOnlyOnce()
    {
        using var rig = new Rig(_dir, turn => turn <= 2 ? "{\"actions\":[{\"op\":\"keep_listening\"}],\"say\":\"Which one?\",\"done\":true}" : Type("too often", done: true));
        rig.Brain.HandleUserCommand("open the drawing I got from");
        Assert.That(await Until(() => rig.Model.Turns == 2 && !rig.Brain.HasRunningTask), Is.True);
        await Task.Delay(300);
        Assert.That(rig.Model.Turns, Is.EqualTo(2));
        Assert.That(rig.Typed, Is.Empty);
    }

    [TestCase(false, false, null, null)]
    [TestCase(true, false, null, SpokenPause.MayGoOnNote)]
    [TestCase(true, true, null, SpokenPause.SaidAllNote)]
    [TestCase(false, true, null, SpokenPause.SaidAllNote)]
    public void WhatARequestSaysAboutThePause(bool isSpoken, bool saidAll, string? heardAfter, string? note) =>
        Assert.That(SpokenPause.Note(isSpoken, saidAll, heardAfter), Is.EqualTo(note));

    [Test]
    public void WhatMaybeSomebodyElseSaidIsToldInTheSecondRequestToo()
    {
        Assert.That(SpokenPause.Note(true, false, "the kettle is on"), Is.EqualTo(SpokenPause.HeardAfterNote("the kettle is on")));
        Assert.That(SpokenPause.Note(true, true, "the kettle is on"), Does.Contain("the kettle is on").And.EndWith(SpokenPause.SaidAllNote));
    }

    [Test]
    public void TheModelCanTakeTheStep()
    {
        using var schema = System.Text.Json.JsonDocument.Parse(Benson.Core.Networking.JarvisPrompts.ExecuteBatchSchemaJson);
        var op = schema.RootElement.GetProperty("properties").GetProperty("actions").GetProperty("items").GetProperty("properties").GetProperty("op");
        Assert.That(op.GetProperty("enum")[0].GetString(), Is.EqualTo(SpokenPause.Op));
        Assert.That(op.GetProperty("description").GetString(), Does.Contain($"`{SpokenPause.Op}`"));
        var plan = new ModelPlanResponse { Actions = [new() { Op = SpokenPause.Op }] };
        Assert.That(SpokenPause.AsksAgain(plan, turn: 1, saidAll: false, stepsTaken: 0), Is.True);
        Assert.That(SpokenPause.AsksAgain(plan, turn: 1, saidAll: true, stepsTaken: 0), Is.False, "once");
        Assert.That(SpokenPause.AsksAgain(plan, turn: 1, saidAll: false, stepsTaken: 1), Is.False, "something ran");
        Assert.That(SpokenPause.AsksAgain(plan, turn: 2, saidAll: false, stepsTaken: 0), Is.False);
    }

    [Test]
    public void NothingAfterKeepListeningPasses()
    {
        var gate = new OpenMicActionGate(open: true);
        Assert.That(gate.Offer(new ActionStep { Op = SpokenPause.Op }), Is.Empty);
        Assert.That(gate.Offer(new ActionStep { Op = "press", Target = "Send" }), Is.Empty);
        Assert.That(gate.Release(), Is.Empty);
        var plan = SpokenPause.WithoutWaiting(new ModelPlanResponse { Actions = [new() { Op = SpokenPause.Op }, new() { Op = "key", Key = "Enter" }] });
        Assert.That(plan.Actions.Select(a => a.Op), Is.EqualTo(new[] { "key" }));
    }

    [TestCase(0, 48_000, 52_800, 48_000L, Description = "went on while the command was handed over")]
    [TestCase(50_000, 48_000, 52_800, 50_000L, Description = "Benson's own sound is left out")]
    [TestCase(0, 48_000, 48_000, null)]
    [TestCase(0, 48_000, 31_000, null)]
    [TestCase(60_000, 48_000, 52_800, null)]
    public void WhatWasSaidDuringTheHandOverIsHeardToo(long mutedUntil, long committedUntil, long lastSpeech, long? start) =>
        Assert.That(CommandJoining.StartOfWhatFollowed(mutedUntil, committedUntil, lastSpeech), Is.EqualTo(start));

    [TestCase(0.0, 0.4, true)]
    [TestCase(1.4, 1.9, true)]
    [TestCase(1.6, 2.0, false)]
    [TestCase(0.2, 3.0, false)]
    public void OnlySpeechRightAfterTheCommandContinuesIt(double onset, double now, bool continues) =>
        Assert.That(CommandJoining.Continues(onset, now), Is.EqualTo(continues));
}
