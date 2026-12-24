using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// Every command reaches the voice pack whole and on its own: without the wake word in the audio, with its first word, and
/// not before the sentence is over. The Mac's SpeechUpgradeTests hold it to the same.
/// </summary>
[TestFixture]
public sealed class WholeCommandTests
{
    private static RecognizedWord[] Words(params (string Text, double Start, double End)[] words) =>
        [.. words.Select(w => new RecognizedWord(w.Text, w.Start, w.End))];

    [Test]
    public void TokensBecomeWordsWithTheirTimes()
    {
        string[] tokens = ["▁B", "ens", "on", ",", " switch", "▁to", "▁Sl", "ack"];
        float[] starts = [0.40f, 0.48f, 0.64f, 0.72f, 0.96f, 1.28f, 1.44f, 1.52f], lengths = [0.08f, 0.16f, 0.08f, 0.08f, 0.32f, 0.08f, 0.08f, 0.16f];
        var words = RecognizedWord.FromTokens(tokens, starts, lengths);
        Assert.That(words.Select(w => w.Text), Is.EqualTo(new[] { "Benson,", "switch", "to", "Slack" }));
        Assert.That(words[0].Start, Is.EqualTo(0.40).Within(1e-6));
        Assert.That(words[0].End, Is.EqualTo(0.80).Within(1e-6), "punctuation belongs to the word before it");
        Assert.That(words[3].End, Is.EqualTo(1.68).Within(1e-6));

        Assert.That(RecognizedWord.FromTokens(tokens, starts, null), Is.Empty, "no guessing where a word ends");
        foreach (float nonsense in new[] { -1.36e34f, 1.1e20f, float.NaN })
            Assert.That(RecognizedWord.FromTokens(tokens, starts, [.. lengths[..3], nonsense, .. lengths[4..]]), Is.Empty);
        Assert.That(RecognizedWord.FromTokens(tokens, starts, []), Is.Empty);
        Assert.That(RecognizedWord.FromTokens(null, null, null), Is.Empty);
    }

    /// <summary>What sherpa-onnx wrote for a real recording. The package's own durations are nonsense, these are not.</summary>
    [Test]
    public void TokenLengthsComeFromTheLibrarysJson()
    {
        const string json = """
            {"lang": "", "emotion": "", "event": "", "text": " Benson switched to Slack.", "timestamps": [0.96, 1.28, 1.68, 1.76, 1.84, 1.92, 1.92, 2.00, 2.16, 2.32, 2.48, 2.48, 2.72],
             "durations": [0.32, 0.24, 0.08, 0.08, 0.08, 0.00, 0.08, 0.08, 0.16, 0.16, 0.00, 0.24, 0.16],
             "tokens":[" B", "ens", "on", " s", "w", "it", "ch", "ed", " to", " S", "l", "ack", "."], "ys_log_probs": [], "words": []}
            """;
        float[] lengths = RecognizedWord.LengthsFromJson(json);
        Assert.That(lengths, Has.Length.EqualTo(13));
        var words = RecognizedWord.FromTokens(
            [" B", "ens", "on", " s", "w", "it", "ch", "ed", " to", " S", "l", "ack", "."],
            [0.96f, 1.28f, 1.68f, 1.76f, 1.84f, 1.92f, 1.92f, 2.00f, 2.16f, 2.32f, 2.48f, 2.48f, 2.72f], lengths);
        Assert.That(WakeWordAudioCut.WakeEndSeconds(words, "benson"), Is.EqualTo(1.76).Within(1e-3));
        foreach (string? other in new[] { null, "", "not json", "[]", "{}", """{"durations": "none"}""", """{"durations": ["a"]}""" })
            Assert.That(RecognizedWord.LengthsFromJson(other), Is.Empty);
    }

    /// <summary>Benson's own name in the middle of a command used to throw away everything before it.</summary>
    [TestCase("Can you please open WhatsApp and send Sam a message saying that um Benson's working again, but the update comes tomorrow", "Can you please open WhatsApp and send Sam a message saying that um Benson's working again, but the update comes tomorrow")]
    [TestCase("Send Maria a note that says, um, Benson works on Windows too", "Send Maria a note that says, um, Benson works on Windows too")]
    [TestCase("Okay, write to Tom that uh. Benson\u2019s new version is out", "Okay, write to Tom that uh. Benson\u2019s new version is out")]
    [TestCase("I was telling her about it yesterday. Benson, open Safari", "open Safari")]
    [TestCase("yeah it was fun, Benson, open the calendar", "open the calendar")]
    [TestCase("Open the door for me. Benson, what's the weather", "what's the weather")]
    [TestCase("Open Chrome, no, Benson, open Safari", "open Safari")]
    public void TheNameInsideACommandDropsNothing(string heard, string command)
    {
        foreach (bool viaWakeWord in new[] { false, true })
            Assert.That(WakeAndSttController.CleanRefinedTranscript(heard, "Benson", viaWakeWord), Is.EqualTo(command));
        Assert.That(VoiceTurnPolicy.AddressingWakeRange(heard, "Benson") is null, Is.EqualTo(heard == command));
    }

    [TestCase("", "send a message to Priya", true)]
    [TestCase("Yeah.", "turn the volume up to 80%", true)]
    [TestCase("Is this?", "what is this", true)]
    [TestCase("You summarize this page.", "can you summarize this page", true)]
    [TestCase("Can you humorize this page?", "can you sumerize this page", false)]
    [TestCase("Copy the link and paste it", "copied the link and pasted", false)]
    [TestCase("switch to Slack", "switched to Slack", false)]
    [TestCase("", "", false)]
    public void TheFirstListenStaysWhenTheSecondMissesWords(string second, string first, bool misses) =>
        Assert.That(WakeWordAudioCut.LosesWords(second, first), Is.EqualTo(misses));

    [Test]
    public void TheCutFallsWhereTheWakeWordEnds()
    {
        var heard = Words(("Benson,", 0.40, 0.80), ("switched", 0.96, 1.28), ("to", 1.28, 1.36), ("Slack", 1.44, 1.68));
        Assert.That(WakeWordAudioCut.WakeEndSeconds(heard, "benson"), Is.EqualTo(0.80));
        Assert.That(WakeWordAudioCut.CutSamples(heard, "benson", 40_000), Is.EqualTo(12_800));

        var hey = Words(("Hey", 0.2, 0.4), ("Benson,", 0.4, 0.8), ("open", 0.9, 1.1), ("Mail", 1.1, 1.4));
        Assert.That(WakeWordAudioCut.WakeEndSeconds(hey, "benson"), Is.EqualTo(0.8));
        Assert.That(WakeWordAudioCut.WakeEndSeconds(hey, "hey benson"), Is.EqualTo(0.8));

        // Another wake word, in one word or in two.
        var other = Words(("Computer,", 0.3, 0.9), ("mute", 1.0, 1.3), ("this", 1.3, 1.5));
        Assert.That(WakeWordAudioCut.WakeEndSeconds(other, "computer"), Is.EqualTo(0.9));
        Assert.That(WakeWordAudioCut.WakeEndSeconds(other, "benson"), Is.Null);

        // The multilingual pack writes "Benes". After a wake-word capture that is the wake word; otherwise only the exact name is.
        var benes = Words(("Benes,", 0.3, 0.7), ("turn", 0.8, 1.0), ("the", 1.0, 1.1), ("volume", 1.1, 1.5), ("up", 1.5, 1.7));
        Assert.That(WakeWordAudioCut.WakeEndSeconds(benes, "benson"), Is.EqualTo(0.7));
        Assert.That(WakeWordAudioCut.WakeEndSeconds(benes, "benson", leadingOnly: true), Is.Null);
        Assert.That(WakeWordAudioCut.WakeEndSeconds(heard, "benson", leadingOnly: true), Is.EqualTo(0.80));
    }

    [Test]
    public void NoCutWithoutAnAddressOrWithNothingAfterIt()
    {
        Assert.That(WakeWordAudioCut.WakeEndSeconds(Words(("Open", 0.2, 0.5), ("the", 0.5, 0.6), ("Benson", 0.6, 1.0), ("folder", 1.0, 1.4)), "benson"), Is.Null);
        Assert.That(WakeWordAudioCut.WakeEndSeconds(Words(("Benson.", 0.2, 0.6)), "benson"), Is.Null);
        Assert.That(WakeWordAudioCut.WakeEndSeconds(
            Words(("I", 0.1, 0.2), ("told", 0.2, 0.4), ("Benson", 0.4, 0.8), ("already", 0.8, 1.2)), "benson", leadingOnly: true), Is.Null);
        var chatter = Words(("Yeah,", 0.1, 0.3), ("sure.", 0.3, 0.6), ("Benson,", 1.0, 1.4), ("open", 1.5, 1.7), ("Safari", 1.7, 2.1));
        Assert.That(WakeWordAudioCut.WakeEndSeconds(chatter, "benson"), Is.EqualTo(1.4), "after the name that addresses Benson");
        Assert.That(WakeWordAudioCut.CutSamples(Words(("Benson,", 0.2, 0.9), ("go", 0.95, 1.0)), "benson", 17_000), Is.Null, "too little left");
    }

    /// <summary>Answers each pass in turn, and remembers how much audio it was given.</summary>
    private sealed class ScriptedPack(params HeardSpeech[] answers) : IParakeetStt
    {
        public readonly List<int> Heard = [];
        public bool IsModelDownloaded => true;
        public bool IsLoadedInRam => true;
        public Task<bool> WarmLoadIfInstalledAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> DownloadModelAsync(IProgress<string>? status = null, CancellationToken ct = default) => Task.FromResult(true);
        public Task UnloadFromMemoryAsync() => Task.CompletedTask;
        public void RemoveDownloadedModel() { }
        public async Task<string> TranscribePcm16Async(short[] pcm16k, string wakeWord = "benson", CancellationToken ct = default) =>
            (await TranscribeWordsAsync(pcm16k, ct)).Text;
        public Task<HeardSpeech> TranscribeWordsAsync(short[] pcm16k, CancellationToken ct = default)
        {
            Heard.Add(pcm16k.Length);
            return Task.FromResult(answers[Math.Min(Heard.Count, answers.Length) - 1]);
        }
        public void Dispose() { }
    }

    private static void WithController(IParakeetStt pack, Action<WakeAndSttController, AppState, VoiceTurnPolicyTests.FakeAudioCaptureService> test)
    {
        string folder = Directory.CreateTempSubdirectory("benson-whole-command").FullName;
        try
        {
            using var earlybird = new EarlybirdLocalStt();
            var state = new AppState(new InMemorySecretStore(), earlybirdAvailable: false, settingsPath: Path.Combine(folder, "settings.json"),
                                     eventsLogPath: Path.Combine(folder, "events.log")) { WakeWord = "benson", EnableChimes = false };
            var capture = new VoiceTurnPolicyTests.FakeAudioCaptureService();
            using var controller = new WakeAndSttController(state, capture, earlybird, pack, new VoiceTurnPolicyTests.FakeSileroVad(),
                new VoiceTurnPolicyTests.FakeWindowsSpeechEngine(), new VoiceTurnPolicyTests.FakeSoundCuePlayer(), hasRunningTask: () => false);
            controller.Start();
            test(controller, state, capture);
        }
        finally { Directory.Delete(folder, true); }
    }

    private static HeardSpeech Heard(string text, params (string, double, double)[] words) => new(text, Words(words));

    [Test]
    public void TheCommandIsHeardAgainWithoutTheWakeWord()
    {
        var withName = Heard("Benson switched to Slack.", ("Benson", 0.4, 0.8), ("switched", 0.96, 1.28), ("to", 1.28, 1.36), ("Slack.", 1.44, 1.68));
        var pack = new ScriptedPack(withName, Heard("Switch to Slack."));
        WithController(pack, (controller, _, _) =>
        {
            var result = controller.TranscribeWithParakeetAsync(new short[40_000], "benson", true, default).GetAwaiter().GetResult();
            Assert.That(result?.Text.TrimEnd('.'), Is.EqualTo("Switch to Slack"));
            Assert.That(pack.Heard, Is.EqualTo(new[] { 40_000, 27_200 }));
        });

        // The rest on its own gave next to nothing: what the first pass heard behind the name stands.
        pack = new ScriptedPack(withName, Heard("Yeah."));
        WithController(pack, (controller, _, _) =>
            Assert.That(controller.TranscribeWithParakeetAsync(new short[40_000], "benson", true, default).GetAwaiter().GetResult()?.Text.TrimEnd('.'),
                Is.EqualTo("switched to Slack")));

        // Nobody said the name, or the pack gives no times: one pass, as before.
        foreach (var only in new[] { Heard("Open Slack.", ("Open", 0.2, 0.5), ("Slack.", 0.5, 0.9)), Heard("Benson, open Slack.") })
        {
            pack = new ScriptedPack(only);
            WithController(pack, (controller, _, _) =>
            {
                var result = controller.TranscribeWithParakeetAsync(new short[40_000], "benson", only.Words.Count == 0, default).GetAwaiter().GetResult();
                Assert.That(result?.Text.TrimEnd('.').ToLowerInvariant(), Is.EqualTo("open slack"));
                Assert.That(pack.Heard, Has.Count.EqualTo(1));
            });
        }
    }

    [Test]
    public void ANameSaidInAnOpenConversationIsStillNoted()
    {
        var pack = new ScriptedPack(
            Heard("Benson, open Slack.", ("Benson,", 0.4, 0.8), ("open", 0.9, 1.1), ("Slack.", 1.1, 1.5)), Heard("Open Slack."));
        WithController(pack, (controller, _, _) =>
        {
            var result = controller.TranscribeWithParakeetAsync(new short[40_000], "benson", false, default).GetAwaiter().GetResult();
            Assert.That(result?.Text.TrimEnd('.'), Is.EqualTo("Open Slack"));
            Assert.That(result?.Address, Is.Not.Null);
        });
    }

    // MARK: The first word after a reply

    /// <summary>A reply that is over, 0.4 s of its echo with somebody speaking in it from 0.2 s on, and the open microphone.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public void TheFirstWordAfterAReplyIsKept(bool voiceTells)
    {
        WithController(new VoiceTurnPolicyTests.FakeParakeetStt(), (controller, _, _) =>
        {
            const int frame = 320;
            IReplyListener listener = controller;
            double now = 100;
            void Hear(float level, int frames)
            {
                for (int i = 0; i < frames; i++, now += frame / 16_000.0)
                {
                    var samples = new float[frame];
                    for (int k = 0; k < frame; k++) samples[k] = level * MathF.Sin(k * 0.35f);
                    controller.HandleAudioFrame16k(samples, [], now);
                }
            }
            controller.SetOutputSpeechMuted(true);
            long before = controller.RecordedSamples;
            Hear(0.5f, 25);
            Assert.That(controller.RecordedSamples, Is.EqualTo(before), "Benson's own voice is never recorded");
            if (voiceTells) listener.Ended(now);
            Hear(0f, 10);
            Hear(0.2f, 10);
            controller.SetOutputSpeechMuted(false);
            long kept = controller.RecordedSamples - controller.EarliestUsable;
            if (!voiceTells)
            {
                Assert.That(kept, Is.Zero);
                return;
            }
            // All but the first 50 ms, which may still hold the end of the reply.
            Assert.That(kept, Is.InRange(17 * frame, 18 * frame));

            // The next reply closes the microphone again, and what is said then is Benson.
            controller.SetOutputSpeechMuted(true);
            listener.Ended(now);
            Hear(0.2f, 5);
            listener.Speaking("One more thing.");
            Hear(0.5f, 10);
            controller.SetOutputSpeechMuted(false);
            Assert.That(controller.RecordedSamples - controller.EarliestUsable, Is.Zero);
        });
    }

    // MARK: The end of the sentence

    [TestCase("Reply to Mohammed and say thanks,", true)]
    [TestCase("Benson, cancel", true)]
    [TestCase("open the second one, actually", true)]
    [TestCase("make it blue, I mean", true)]
    [TestCase("No", true)]
    [TestCase("wait...", true)]
    [TestCase("search for flights to Lisbon", false)]
    [TestCase("say no", false)]
    [TestCase("what does it mean", false)]
    [TestCase("", false)]
    public void APauseInAThoughtDoesNotEndIt(string partial, bool goesOn)
    {
        Assert.That(VoiceEndpointPolicy.EndsOnMidThoughtPause(partial), Is.EqualTo(goesOn));
        foreach (bool steering in new[] { false, true })
        {
            int wait = VoiceEndpointPolicy.TargetSilenceMs(partial, new VoiceEndpointPolicy.Context(UsingEarlybird: true, IsSteering: steering));
            if (goesOn) Assert.That(wait, Is.GreaterThanOrEqualTo(VoiceEndpointPolicy.MidThoughtPauseMs));
        }
    }
}
