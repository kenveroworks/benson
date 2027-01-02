using System.IO;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;
using Answer = Benson.Core.Audio.VoiceIdCheck.Answer;
using Result = Benson.Core.Audio.VoiceId.RecordingResult;

namespace Benson.Tests;

/// <summary>The same as <c>VoiceCheckTests</c>, <c>VoiceIDSetupTests</c> and <c>RoomVoicesTests</c> on the Mac.</summary>
[TestFixture]
public sealed class VoiceIdTests
{
    private static Answer Judge(float? score, double seconds) => VoiceIdCheck.Judge(score, seconds).Is;

    private static float[] Direction(int axis, float tilt = 0)
    {
        var v = new float[256];
        v[axis] = 1;
        v[200] = tilt;
        return v;
    }

    /// <summary>Half a second of quiet, then syllables.</summary>
    private static short[] Spoken(double seconds)
    {
        var all = new short[(int)((seconds + 0.5) * 16_000)];
        for (int i = 0; i < all.Length; i++)
        {
            double t = i / 16_000.0;
            all[i] = i <= 8_000 ? (short)(i % 7) : (short)(6_000 * (0.35 + 0.65 * Math.Abs(Math.Sin(t * 9) * Math.Sin(t * 2.3))) * Math.Sin(t * 2 * Math.PI * 170));
        }
        return all;
    }

    private static short[] Quiet(int samples) => [.. Enumerable.Repeat((short)3, samples)];

    // ---------------- one check ----------------

    [Test]
    public void TheLimitGoesByHowMuchWasSaid()
    {
        Assert.That(Judge(0.53f, 3), Is.EqualTo(Answer.Yes));
        Assert.That(Judge(0.48f, 3), Is.EqualTo(Answer.No));
        Assert.That(Judge(0.48f, 0.8), Is.EqualTo(Answer.Yes), "a short command scores lower in the same voice");
        Assert.That(Judge(0.40f, 0.8), Is.EqualTo(Answer.No));
        Assert.That(Judge(0.35f, 0.4), Is.EqualTo(Answer.Unsure));
        Assert.That(Judge(0.10f, 0.4), Is.EqualTo(Answer.No), "surely someone else, however short");
        Assert.That(Judge(0.35f, 0.7), Is.EqualTo(Answer.No), "that is enough to tell");
        Assert.That(Judge(null, 2), Is.EqualTo(Answer.Failed));
        Assert.That(Judge(float.NaN, 2), Is.EqualTo(Answer.Failed));
    }

    [Test]
    public void TheMacHasTheSameLimits()
    {
        string check = MacSource.Read("Audio/VoiceCheck.swift"), room = MacSource.Read("Audio/RoomVoices.swift"), saved = MacSource.Read("Audio/SpeakerVerifierController.swift");
        static string Of(double value) => value.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture);
        static string Two(double value) => value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var (source, words) in new[]
        {
            (saved, $"defaultSimilarityThreshold: Float = {Two(VoiceIdCheck.Limit)}"), (saved, $"requiredEnrollmentPhrases: Int = {VoiceId.Required}"), (saved, $"mostRecordings: Int = {VoiceId.Most}"),
            (saved, $"differentVoiceSimilarity: Float = {Two(VoiceId.DifferentVoice)}"), (check, $"enoughSeconds = {Of(VoiceIdCheck.EnoughSeconds)}"), (check, $"surelyNot: Float = {Two(VoiceIdCheck.SurelyNot)}"),
            (room, $"isUser: Float = {Two(RoomVoices.IsUser)}"), (room, $"isSomeoneElse: Float = {Two(RoomVoices.IsSomeoneElse)}")
        })
            Assert.That(source, Does.Contain(words));
    }

    [Test]
    public void AWordOrTwoCountRightAfterTheVoiceWasKnown()
    {
        var quick = new VoiceIdCheck(Answer.Unsure, 0.35f, 0.4);
        Assert.That(quick.AllowsCommand(5), Is.True);
        Assert.That(quick.AllowsCommand(60), Is.False);
        Assert.That(quick.AllowsCommand(null), Is.False);
        Assert.That(new VoiceIdCheck(Answer.Yes, 0.6f, 2).AllowsCommand(null), Is.True);
        Assert.That(new VoiceIdCheck(Answer.No, 0.1f, 2).AllowsCommand(1), Is.False, "someone else in the middle of a conversation");
        Assert.That(new VoiceIdCheck(Answer.Failed, null, 2).AllowsCommand(1), Is.False, "nobody gets through because the check does not run");
    }

    [Test]
    public void AQuickYesIsEnoughForASmallQuestionOnly()
    {
        var quick = new VoiceIdCheck(Answer.Unsure, 0.31f, 0.4);
        Assert.That(quick.AllowsApproval(isMinor: true, known: 12, others: false), Is.True);
        Assert.That(quick.AllowsApproval(isMinor: false, known: 12, others: false), Is.False, "sending, paying and deleting need a clear voice or a click");
        Assert.That(quick.AllowsApproval(isMinor: true, known: 12, others: true), Is.False, "someone else was heard since");
        Assert.That(quick.AllowsApproval(isMinor: true, known: 61, others: false), Is.False);
        Assert.That(quick.AllowsApproval(isMinor: true, known: null, others: false), Is.False);
        Assert.That(new VoiceIdCheck(Answer.No, 0.1f, 0.4).AllowsApproval(true, 1, false), Is.False, "plainly another voice");
        Assert.That(new VoiceIdCheck(Answer.Failed, null, 0.4).AllowsApproval(true, 1, false), Is.False);
    }

    [Test]
    public void TheLogHasNumbersAndNoWords()
    {
        Assert.That(new VoiceIdCheck(Answer.No, 0.312f, 1.24).Summary, Is.EqualTo("Voice ID: not your voice, score 0.31, 1.2 s of speech"));
        Assert.That(new VoiceIdCheck(Answer.Yes, 0.7f, 2).IsWorthLearning, Is.True);
        Assert.That(new VoiceIdCheck(Answer.Yes, 0.55f, 2).IsWorthLearning, Is.False);
        Assert.That(new VoiceIdCheck(Answer.Yes, 0.7f, 0.8).IsWorthLearning, Is.False);
        Assert.That(new VoiceIdCheck(Answer.No, 0.1f, 2).MayHaveBeenTheUser, Is.False);
        Assert.That(new VoiceIdCheck(Answer.No, 0.4f, 2).MayHaveBeenTheUser, Is.True);
    }

    // ---------------- the saved voice ----------------

    [Test]
    public void FiveRecordingsMakeAVoice_AndTenAreTheMost()
    {
        using var folder = new NameCheckTests.TempFolder();
        string file = Path.Combine(folder.Path, "voice-id.json");
        string microphone = "mic";
        var voice = new VoiceId(file) { Microphone = () => microphone };
        int changes = 0;
        voice.Changed += () => changes++;
        Assert.That(voice.Keep(Direction(0)), Is.EqualTo(Result.Failed), "nothing was started");
        voice.StartOver();
        foreach (float tilt in new[] { 0f, 0.4f, -0.4f }) Assert.That(voice.Keep(Direction(0, tilt)), Is.EqualTo(Result.Kept));
        Assert.That(voice.Keep(Direction(1)), Is.EqualTo(Result.DifferentVoice), "already before it is complete");
        Assert.That(voice.Keep(Direction(0, 0.2f)), Is.EqualTo(Result.Kept));
        Assert.That((voice.HasVoice, voice.Recordings, changes), Is.EqualTo((false, 4, 0)));
        Assert.That(voice.Keep(Direction(0, -0.2f)), Is.EqualTo(Result.Kept));
        Assert.That((voice.HasVoice, voice.Recordings, changes), Is.EqualTo((true, 5, 1)));
        Assert.That(voice.Keep(Direction(1)), Is.EqualTo(Result.DifferentVoice));
        for (int count = 6; count <= 10; count++)
        {
            Assert.That(voice.Keep(Direction(0, 0.5f)), Is.EqualTo(Result.Kept));
            Assert.That(voice.Recordings, Is.EqualTo(count));
        }
        Assert.That(voice.Keep(Direction(0)), Is.EqualTo(Result.Failed));
        Assert.That(new VoiceId(file) { Microphone = () => "mic" }.Recordings, Is.EqualTo(10), "it is still there the next time");
        microphone = "another mic";
        Assert.That((voice.Recordings, voice.HasVoice), Is.EqualTo((0, true)));
        voice.Delete();
        Assert.That((voice.HasVoice, File.Exists(file)), Is.EqualTo((false, false)));
    }

    [Test]
    public void TheOldVoiceStaysUntilTheNewOneIsComplete()
    {
        var voice = new VoiceId(null);
        voice.StartOver();
        for (int i = 0; i < 5; i++) voice.Keep(Direction(0));
        voice.StartOver();
        Assert.That(voice.Keep(Direction(5)), Is.EqualTo(Result.Kept));
        voice.ForgetUnfinished();
        Assert.That(voice.Recordings, Is.EqualTo(5));
        Assert.That(voice.Keep(Direction(5)), Is.EqualTo(Result.DifferentVoice), "the old voice is still the saved one");
    }

    [Test]
    public void ADamagedFileIsNoVoice()
    {
        using var folder = new NameCheckTests.TempFolder();
        string file = Path.Combine(folder.Path, "voice-id.json");
        foreach (string text in new[] { "", "{", "[]", "{\"mic\":null}", "{\"mic\":{\"Voice\":[],\"Recordings\":5}}" })
        {
            File.WriteAllText(file, text);
            Assert.That(new VoiceId(file).HasVoice, Is.False, text);
        }
    }

    /// <summary>Somebody else gets through on no microphone.</summary>
    [Test]
    public void AnotherMicrophoneIsComparedWithTheVoiceItKnows()
    {
        string microphone = "desk";
        var voice = new VoiceId(null) { Model = new CallerVoiceTests.PitchVoice(), Microphone = () => microphone };
        var mine = SpeechLoudnessTests.Speech(3, 6_000);
        var theirs = SpeechLoudnessTests.Speech(3, 6_000, pitch: 300);
        Assert.That(voice.Check(mine).Is, Is.EqualTo(Answer.Failed), "there is no voice yet");
        SetUp(voice);
        microphone = "headphones";
        Assert.That(voice.Check(mine).Is, Is.EqualTo(Answer.Yes));
        Assert.That(voice.Check(theirs).Is, Is.EqualTo(Answer.No));
        // Once it was set up here too, only that counts.
        voice.StartOver();
        for (int i = 0; i < 5; i++) voice.Keep([0, 1]);
        Assert.That(voice.Check(mine).Is, Is.EqualTo(Answer.No));
    }

    private static void SetUp(VoiceId voice)
    {
        voice.StartOver();
        for (int i = 0; i < VoiceId.Required; i++) voice.Keep([1, 0]);
    }

    // ---------------- recording it ----------------

    [Test]
    public void OnlySpeechIsKept()
    {
        var spoken = Spoken(3)[8_000..];
        Assert.That(VoiceIdRecording.SpeechIn([.. Quiet(32_000), .. spoken, .. Quiet(32_000)])!.Length / 16_000.0, Is.EqualTo(3).Within(0.35));
        short[] word = Spoken(0.6)[8_000..], click = [.. Enumerable.Repeat((short)20_000, 500)];
        short[] noise = [.. Enumerable.Range(0, 64_000).Select(i => (short)(900 * Math.Sin(i * 0.7)))];
        foreach (short[] nothing in new[] { [], Quiet(48_000), [.. Quiet(48_000), .. word, .. Quiet(48_000)], [.. Quiet(48_000), .. click, .. Quiet(48_000), .. click], noise })
            Assert.That(VoiceIdRecording.SpeechIn(nothing), Is.Null);
    }

    [Test]
    public void EveryRecordingHasItsOwnSentence()
    {
        var sentences = Enumerable.Range(0, VoiceId.Most).Select(i => VoiceIdRecording.Sentence(i, "Hey Athena")).ToList();
        Assert.That(sentences, Is.Unique);
        Assert.That(sentences[0], Does.StartWith("Hey Athena,"));
        Assert.That(Enumerable.Range(VoiceId.FewestToCompare, VoiceId.Most - VoiceId.FewestToCompare).Select(VoiceIdRecording.Hint), Is.Unique);
        string mac = MacSource.Read("Audio/VoiceIDRecording.swift").Replace("\\u{2019}", "\u2019");
        foreach (string same in sentences.Skip(1).Concat(Enumerable.Range(0, VoiceId.Most).Select(VoiceIdRecording.Hint))) Assert.That(mac, Does.Contain(same.Replace("your computer", "your Mac")));
    }

    private sealed class Microphone(int count = 0)
    {
        private long _time;
        public int Count = count;
        public bool HearsVoice = true, IsOn = true, IsRecording;
        public Result? Result;
        public readonly List<string> Log = [];

        public VoiceIdSetup.Tools Tools => new()
        {
            Begin = () => IsRecording = IsOn,
            End = () => IsRecording = false,
            Cursor = () => Interlocked.Add(ref _time, 2_000),
            Audio = from => !HearsVoice ? Quiet(48_000) : Interlocked.Read(ref _time) - from == 960 ? Spoken(4)[((int)from * 7 % 50_000)..][..960] : Spoken(4),
            StartOver = () => { Log.Add("start over"); Count = 0; },
            ForgetUnfinished = () => Log.Add("forget"),
            Count = () => Count,
            Keep = _ => Task.FromResult(Result ?? Kept()),
            Finished = () => Log.Add("finished")
        };

        private Result Kept() { Count++; return VoiceId.RecordingResult.Kept; }
    }

    [Test]
    public async Task FiveSentencesOneAfterTheOther()
    {
        var microphone = new Microphone();
        var setup = new VoiceIdSetup("Benson", adding: false, microphone.Tools);
        setup.Record();
        for (int spoken = 1; spoken <= 5; spoken++)
        {
            Assert.That((setup.Now, microphone.IsRecording, setup.Progress), Is.EqualTo((VoiceIdSetup.Step.Recording, true, $"{spoken} of 5")));
            await setup.SaidAsync();
            Assert.That(setup.Count, Is.EqualTo(spoken));
        }
        Assert.That(setup.Now, Is.EqualTo(VoiceIdSetup.Step.Finished));
        Assert.That(microphone.IsRecording, Is.False, "Benson listens again once the setup is done");
        Assert.That(microphone.Log, Is.EqualTo(new[] { "start over", "finished" }));
        setup.Record();
        await setup.SaidAsync();
        Assert.That((setup.Count, setup.Now), Is.EqualTo((6, VoiceIdSetup.Step.Finished)));
        setup.Close();
    }

    [Test]
    public async Task OneMoreRecordingDoesNotTurnItOn()
    {
        var microphone = new Microphone(count: 5);
        var setup = new VoiceIdSetup("Benson", adding: true, microphone.Tools);
        Assert.That((setup.Title, setup.Progress), Is.EqualTo(("Add a recording", "6 of up to 10")));
        setup.Record();
        await setup.SaidAsync();
        Assert.That((setup.Now, setup.Count), Is.EqualTo((VoiceIdSetup.Step.Finished, 6)));
        Assert.That(microphone.Log, Is.Empty, "whoever turned Voice ID off finds it off");
        setup.Close();
    }

    /// <summary>It waits for the person: nothing ends the recording but the button.</summary>
    [Test]
    public async Task ARecordingGoesOnUntilTheButton()
    {
        var microphone = new Microphone();
        var setup = new VoiceIdSetup("Benson", adding: false, microphone.Tools);
        setup.Record();
        await Task.Delay(500);
        Assert.That((setup.Now, setup.Count), Is.EqualTo((VoiceIdSetup.Step.Recording, 0)));
        Assert.That(setup.Levels.Max(), Is.GreaterThan(0.3), "the level moves with the voice");
        setup.Close();
        Assert.That(microphone.IsRecording, Is.False);
        Assert.That(microphone.Log, Is.EqualTo(new[] { "start over", "forget" }));
    }

    [Test]
    public async Task AProblemKeepsWhatWasRecorded()
    {
        var microphone = new Microphone();
        var setup = new VoiceIdSetup("Benson", adding: false, microphone.Tools);
        setup.Record();
        await setup.SaidAsync();
        microphone.HearsVoice = false;
        await setup.SaidAsync();
        Assert.That((setup.Now, setup.Count, microphone.IsRecording), Is.EqualTo((VoiceIdSetup.Step.Problem, 1, false)));
        (microphone.HearsVoice, microphone.Result) = (true, Result.DifferentVoice);
        setup.Record();
        await setup.SaidAsync();
        Assert.That((setup.Now, setup.Count), Is.EqualTo((VoiceIdSetup.Step.Problem, 1)));
        microphone.Result = null;
        setup.Record();
        await setup.SaidAsync();
        Assert.That((setup.Now, setup.Count), Is.EqualTo((VoiceIdSetup.Step.Recording, 2)));
        setup.Close();

        microphone.IsOn = false;
        var deaf = new VoiceIdSetup("Benson", adding: false, microphone.Tools);
        deaf.Record();
        Assert.That(deaf.Now, Is.EqualTo(VoiceIdSetup.Step.Problem));
    }

    // ---------------- others in the room ----------------

    private const long Second = 16_000;

    /// <summary>
    /// Looks at the last second, twice a second, of a room where the user talks from <paramref name="from"/> to
    /// <paramref name="to"/> (seconds) and others all the rest of the time.
    /// </summary>
    private static RoomVoices Room(double from, double to, double until, (double From, double To)? silent = null)
    {
        var voices = new RoomVoices();
        for (double step = 1; step <= until; step += 0.5)
        {
            if (silent is { } s && step - 0.5 >= s.From && step - 0.5 <= s.To) continue;
            double share = Math.Max(0, Math.Min(to, step) - Math.Max(from, step - 1));
            voices.Add(new((long)((step - 1) * Second), (long)(step * Second), (float)(0.05 + 0.6 * share)));
        }
        return voices;
    }

    [TestCase(2.0, 5.0)]
    [TestCase(2.3, 4.1)]
    [TestCase(3.7, 6.2)]
    [TestCase(2.0, 3.2)]
    public void TheUsersSentenceIsCutOutOfTheTalkingAroundIt(double from, double to)
    {
        var part = Room(from, to, to + 2).UsersPart(0, (long)((to + 2) * Second))!.Value;
        Assert.That(part.From / 16_000.0, Is.EqualTo(from).Within(0.35).And.LessThanOrEqualTo(from + 0.05), "never a word short");
        Assert.That(part.To / 16_000.0, Is.EqualTo(to).Within(0.35));
    }

    [Test]
    public void NothingIsCutWhereNobodyElseTalked()
    {
        var alone = Room(0, 6, 6);
        Assert.That((alone.UsersPart(0, 6 * Second), alone.HeardSomeoneElse(0), alone.UserHasStopped(0)), Is.EqualTo((((long, long)?)null, false, false)));
        Assert.That(new RoomVoices().UsersPart(0, Second), Is.Null);
        var thinking = Room(0, 9, 9, silent: (3, 6));
        Assert.That((thinking.UsersPart(0, 9 * Second), thinking.UserHasStopped(0)), Is.EqualTo((((long, long)?)null, false)), "a pause is not someone else");
    }

    [Test]
    public void TheUserHasStoppedAlthoughTheTalkingGoesOn()
    {
        Assert.That(Room(2, 5, 5).UserHasStopped(0), Is.False);
        Assert.That(Room(2, 5, 5.5).UserHasStopped(0), Is.False, "one look can be a cough");
        Assert.That(Room(2, 5, 6.5).UserHasStopped(0), Is.True);
        Assert.That(Room(20, 21, 8).UserHasStopped(0), Is.False, "the user has not said anything");
    }

    [Test]
    public void AWordIsNotSomeoneElseTalking()
    {
        var voices = Room(0, 4, 4);
        voices.Add(new(4 * Second, 5 * Second, 0.21f, 0.5));
        Assert.That((voices.HeardSomeoneElse(0), voices.HeardSomeoneElseTalking(0)), Is.EqualTo((true, false)));
        voices.Add(new(5 * Second, 6 * Second, 0.08f, 0.8));
        Assert.That((voices.HeardSomeoneElseTalking(0), voices.HeardSomeoneElseTalking(6 * Second)), Is.EqualTo((true, false)));
    }

    [Test]
    public void TheUsersStretchBeginsAndEndsInAPause()
    {
        var sound = Enumerable.Range(0, 160_000).Select(static i => (short)(i % 80 < 40 ? 2_500 : -2_500)).ToArray();
        foreach (double pause in new[] { 3.1, 6.6, 8.9 })
            for (int i = (int)(pause * 16_000) - 1_600; i < (int)(pause * 16_000) + 1_600; i++) sound[i] = (short)(i % 2 == 0 ? 20 : -20);
        (double From, double To) Cut(double from, double to)
        {
            var part = RoomVoices.ToPauses(((long)(from * 16_000), (long)(to * 16_000)), (0, 160_000), (a, b) => sound[(int)a..(int)b]);
            return (part.From / 16_000.0, part.To / 16_000.0);
        }
        foreach (var (from, to) in new[] { (2.8, 6.9), (3.3, 6.4), (3.1, 6.6), (3.42, 6.31) })
        {
            Assert.That(Cut(from, to).From, Is.EqualTo(3.1).Within(0.07));
            Assert.That(Cut(from, to).To, Is.EqualTo(6.6).Within(0.07));
        }
        Assert.That(Cut(4.5, 7.7).From, Is.EqualTo(4.5).Within(0.02), "no pause near it");
        Assert.That(RoomVoices.ToPauses((3 * Second, 6 * Second), (0, 9 * Second), (_, _) => []), Is.EqualTo((3 * Second, 6 * Second)), "what was recorded so long ago is gone");
    }

    // ---------------- where the yes is ----------------

    [Test]
    public void OnlyTheWordsThatSayYesAreLookedAt()
    {
        static RecognizedWord Word(string text, double start, double end) => new(text, start, end);
        static bool IsYes(string words) => words is "yes" or "go ahead";
        RecognizedWord[] asked = [Word("Is", 0.2, 0.4), Word("that", 0.4, 0.7), Word("okay?", 0.7, 1.1), Word("go", 1.8, 2.0), Word("ahead", 2.0, 2.4)];
        var yes = YesWords.In(asked, 48_000, IsYes);
        Assert.That(yes, Has.Count.EqualTo(1));
        Assert.That(yes[0].Start.Value / 16_000.0, Is.EqualTo(1.6).Within(0.01));
        Assert.That(yes[0].End.Value / 16_000.0, Is.EqualTo(2.7).Within(0.01));
        Assert.That(YesWords.In([Word("no", 0.2, 0.4), Word("yes", 0.45, 0.8)], 16_000, IsYes)[0].Start.Value, Is.EqualTo(6_400), "what was said before is no part of it");
        Assert.That(YesWords.In([], 16_000, IsYes), Is.Empty);
    }

    // ---------------- listening ----------------

    private const double Mine = 180, Theirs = 300;

    /// <summary>Ears that know a voice, with Voice ID on.</summary>
    private static NameCheckTests.Ears Listening(bool isOn = true)
    {
        var ears = new NameCheckTests.Ears { Awake = true };
        ears.Voice.VoiceModel = new CallerVoiceTests.PitchVoice();
        SetUp(ears.State.VoiceId);
        ears.State.UseVoiceId = isOn;
        return ears;
    }

    private static async Task SayAsync(NameCheckTests.Ears ears, string words, double pitch, double seconds = 1.6)
    {
        ears.Hear(SpeechLoudnessTests.Speech(seconds, 6_000, pitch: pitch));
        ears.Partial(words);
        for (int i = 0; i < 12; i++)
        {
            ears.Hear(new short[320]);
            await Task.Delay(20);
        }
        ears.Say(words);
        await Task.Delay(250);
    }

    [TestCase(true, Mine, "Benson, open the calendar", true, TestName = "The voice that was set up")]
    [TestCase(true, Theirs, "Benson, open the calendar", false, TestName = "Somebody else, with the name")]
    [TestCase(true, Theirs, "open the calendar", false, TestName = "Somebody else, without it")]
    [TestCase(false, Theirs, "Benson, open the calendar", true, TestName = "Anybody, with Voice ID off")]
    [CancelAfter(30_000)]
    public async Task OnlyTheVoiceThatWasSetUpIsActedOn(bool isOn, double pitch, string words, bool counts)
    {
        using var ears = Listening(isOn);
        await SayAsync(ears, words, pitch);
        Assert.That(ears.Heard, Has.Count.EqualTo(counts ? 1 : 0));
        Assert.That(ears.State.Phase, Is.Not.EqualTo(JarvisPhase.Listening), "nothing is left open");
    }

    [Test]
    [CancelAfter(30_000)]
    public async Task TheUserIsHeardRightAfterSomebodyElse()
    {
        using var ears = Listening();
        await SayAsync(ears, "Benson, close the calendar", Theirs);
        Assert.That(ears.Heard, Is.Empty);
        await Task.Delay(1_200);
        await SayAsync(ears, "Benson, open the calendar", Mine);
        Assert.That(ears.Heard, Has.Count.EqualTo(1));
        Assert.That(ears.Heard[0].Command, Does.Contain("open the calendar").And.Not.Contain("close"));
    }

    [Test]
    [CancelAfter(30_000)]
    public async Task AnybodyCanStopIt()
    {
        using var ears = Listening();
        ears.IsWorking = true;
        int stops = 0;
        ears.Voice.EmergencyStopRequested += () => stops++;
        ears.Hear(SpeechLoudnessTests.Speech(0.8, 6_000, pitch: Theirs));
        ears.Partial("Benson, stop");
        await Task.Delay(250);
        Assert.That(stops, Is.EqualTo(1));
    }

    [Test]
    [CancelAfter(30_000)]
    public async Task ThereIsNoVoiceIdWithoutAVoice()
    {
        using var ears = Listening();
        ears.State.DeleteVoiceId();
        Assert.That((ears.State.UseVoiceId, ears.State.IsVoiceIdOn), Is.EqualTo((false, false)));
        ears.State.UseVoiceId = true;
        Assert.That(ears.State.IsVoiceIdOn, Is.False);
        await SayAsync(ears, "Benson, open the calendar", Theirs);
        Assert.That(ears.Heard, Has.Count.EqualTo(1));
    }

    [Test]
    [CancelAfter(30_000)]
    public async Task WhatIsReadAloudForItIsNoCommand()
    {
        using var ears = Listening();
        Assert.That(ears.Voice.BeginVoiceRecording(), Is.True);
        Assert.That(ears.Voice.BeginVoiceRecording(), Is.False, "one at a time");
        long start = ears.Voice.RecordingCursor;
        await SayAsync(ears, "Benson, open my calendar and show me what's on for Thursday", Mine, seconds: 3);
        Assert.That(ears.Heard, Is.Empty);
        Assert.That(VoiceIdRecording.SpeechIn(ears.Voice.RecordedSince(start)), Is.Not.Null);
        ears.Voice.EndVoiceRecording();
        await SayAsync(ears, "Benson, open the calendar", Mine);
        Assert.That(ears.Heard, Has.Count.EqualTo(1));
    }

    [TestCase(Mine, 1.6, false, true, null, TestName = "The user says yes")]
    [TestCase(Theirs, 1.6, false, false, "not sure", TestName = "Somebody else says yes")]
    [TestCase(Theirs, 1.6, true, false, "not sure", TestName = "Somebody else says yes to a small question")]
    [CancelAfter(30_000)]
    public async Task AYesCountsInTheVoiceThatWasSetUp(double pitch, double seconds, bool isMinor, bool counts, string? note)
    {
        using var ears = Listening();
        List<bool> decisions = [];
        ears.Voice.ConfirmationResolved += approved =>
        {
            lock (decisions) decisions.Add(approved);
            ears.State.PendingConfirmation = null;
            ears.State.Phase = JarvisPhase.Thinking;
        };
        ears.Voice.ResetForConfirmation();
        ears.State.PendingConfirmation = new("Move notes.txt to the Recycle Bin", "Deleting a file", "notes.txt") { IsMinor = isMinor };
        ears.State.Phase = JarvisPhase.Confirming;
        await Task.Delay(450);
        ears.Hear(SpeechLoudnessTests.Speech(seconds, 6_000, pitch: pitch));
        ears.Partial("go ahead");
        await Task.Delay(1_500);
        lock (decisions) Assert.That(decisions, Is.EqualTo(counts ? new[] { true } : []));
        if (note is null) Assert.That(ears.State.CardTalk.Note, Is.Null);
        else Assert.That(ears.State.CardTalk.Words, Does.Contain(note));
        if (counts) return;
        // A no is for anybody.
        ears.Hear(SpeechLoudnessTests.Speech(0.8, 6_000, pitch: pitch));
        ears.Partial("don't do that");
        await Task.Delay(1_500);
        lock (decisions) Assert.That(decisions, Is.EqualTo(new[] { false }));
    }

    [Test]
    public void OnlyWhatIsEasyToTakeBackIsASmallQuestion()
    {
        static bool? IsMinor(ActionStep step) => SafetyGate.EvaluateRisk(step, "Brave Browser", webTainted: true)?.IsMinor;
        Assert.That(IsMinor(new ActionStep { Op = "close_app", Target = "Safari" }), Is.True);
        Assert.That(IsMinor(new ActionStep { Op = "shell", Command = "rm -rf Documents" }), Is.False);
    }

    // ---------------- the switch and its key ----------------

    [Test]
    public void ItsKeyIsThereOnceAVoiceIs()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        state.VoiceId.Model = new CallerVoiceTests.PitchVoice();
        Assert.That(state.Shortcuts.ContainsKey(ShortcutUse.VoiceId), Is.False, "other apps have the key until then");
        Assert.That(VoiceIdText.Status(state), Is.EqualTo("Not set up"));
        state.ToggleVoiceId();
        Assert.That(state.UseVoiceId, Is.False, "nothing to tell apart");
        List<string?> told = [];
        state.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        SetUp(state.VoiceId);
        Assert.That(told, Does.Contain(nameof(AppState.VoiceIdKeys)).And.Contain(nameof(AppState.VoiceId)));
        Assert.That(state.Shortcuts[ShortcutUse.VoiceId], Is.EqualTo(KeyCombo.Standard(ShortcutUse.VoiceId)));
        state.ToggleVoiceId();
        Assert.That((state.IsVoiceIdOn, state.BarNote, VoiceIdText.Status(state)), Is.EqualTo((true, "Voice ID on", "On")));
        state.NotesKeys = KeyCombo.Standard(ShortcutUse.VoiceId);
        Assert.That(state.VoiceIdKeys, Is.Null, "that is their key for something else");
    }

    [Test]
    public void BensonKnowsWhetherItIsOn()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        Assert.That(OwnFeatures.Note("is voice ID on?", state), Does.Contain("Voice ID, off now"));
    }
}
