using System.Text.Json;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Audio.TalkOver;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// Talking over Benson, on sound made by code. The Mac app's TalkOverTests cover the same parts, and both apps must give
/// the scores in Resources/Shared/talk-over-scores.json for the same sound.
/// </summary>
[TestFixture]
public sealed class TalkOverTests
{
    /// <summary>The same buzz with the rhythm of speech as TalkOverBuzz in the Mac tests, sample for sample.</summary>
    internal static class Buzz
    {
        private sealed class Dice(string name)
        {
            private ulong _state = name.Aggregate(0xCBF29CE484222325UL, (s, c) => unchecked((s ^ c) * 0x100000001B3UL));

            public double Next(double a, double b)
            {
                unchecked
                {
                    _state += 0x9E3779B97F4A7C15UL;
                    ulong z = _state;
                    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                    z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                    z ^= z >> 31;
                    return a + (b - a) * ((z >> 11) / 9007199254740992.0);
                }
            }
        }

        public static float[] Talk(string name, int count, double pitch, double level)
        {
            var dice = new Dice(name);
            var output = new float[count];
            double phase = 0;
            int at = 0;
            while (at < count)
            {
                int voiced = (int)(16_000 * dice.Next(0.08, 0.25)), pause = (int)(16_000 * dice.Next(0.02, 0.12));
                double first = dice.Next(300, 800), second = dice.Next(900, 2_300), strength = dice.Next(0.4, 1), bend = dice.Next(-0.15, 0.15);
                for (int i = 0; i < voiced && at + i < count; i++)
                {
                    double t = (double)i / voiced, f0 = pitch * (1 + bend * t), sum = 0;
                    phase += f0 / 16_000;
                    for (int h = 1; h * f0 < 6_000; h++)
                    {
                        double hz = h * f0, a = (hz - first) / 120, b = (hz - second) / 180;
                        sum += (1 / (1 + a * a) + 0.5 / (1 + b * b)) * Math.Sin(2 * Math.PI * h * phase);
                    }
                    output[at + i] = (float)(sum * Math.Sin(Math.PI * t) * strength * level);
                }
                at += voiced + pause;
            }
            return output;
        }

        public static float[] Noise(string name, int count, double level)
        {
            var dice = new Dice(name);
            return Enumerable.Range(0, count).Select(_ => (float)(dice.Next(-1, 1) * level)).ToArray();
        }

        /// <summary>What a microphone hears of it: late, softer, and from a few walls.</summary>
        public static float[] Echo(float[] played, int lag, double gain)
        {
            (int After, double Share)[] ways = [(0, 1), (37, -0.45), (91, 0.3), (240, -0.22), (611, 0.15), (1_402, 0.08)];
            var heard = new float[played.Length];
            for (int i = 0; i < heard.Length; i++)
            {
                double sum = 0;
                foreach (var (after, share) in ways)
                    if (i - lag - after >= 0) sum += share * played[i - lag - after];
                heard[i] = (float)(sum * gain);
            }
            return heard;
        }

        /// <summary>Benson speaks for eight seconds; from the fifth on a person does too, unless there is nobody.</summary>
        public static (float[] Mic, float[] Played) Scene(string name, bool hasPerson = true)
        {
            const int n = 8 * 16_000;
            float[] played = Talk(name + "-reply", n, 118, 0.12), mic = Echo(played, 1_130, 0.2);
            float[] person = Talk(name + "-person", n, 205, 0.09), noise = Noise(name, n, 0.0006);
            for (int i = 0; i < n; i++) mic[i] += noise[i] + (hasPerson && i >= 5 * 16_000 ? person[i] : 0);
            return (mic, played);
        }
    }

    private static TalkOverDetector.Weights Weights => TalkOverDetector.Weights.Bundled ?? throw new AssertionException("talk-over.json is not in the build");

    private static double Power(ReadOnlySpan<float> x)
    {
        double sum = 0;
        foreach (float v in x) sum += v * v;
        return 10 * Math.Log10(sum / x.Length + 1e-12);
    }

    private static List<float> Scores((float[] Mic, float[] Played) scene)
    {
        var listener = new TalkOverListener(Weights);
        var scores = new List<float>();
        for (int at = 0; at + 512 <= scene.Mic.Length; at += 512) scores.AddRange(listener.Process(scene.Mic.AsSpan(at, 512), scene.Played.AsSpan(at, 512)).Scores);
        return scores;
    }

    [Test]
    public void ScoresAreTheMacApps()
    {
        string path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Resources", "Shared", "talk-over-scores.json");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        foreach (var scene in doc.RootElement.GetProperty("scenes").EnumerateObject())
        {
            var scores = Scores(Buzz.Scene(scene.Name));
            var expected = scene.Value.EnumerateArray().Select(v => v.GetSingle()).ToArray();
            Assert.That(expected.Length, Is.EqualTo(scores.Count / 8));
            for (int i = 0; i < expected.Length; i++) Assert.That(scores[i * 8], Is.EqualTo(expected[i]).Within(0.25f), $"{scene.Name}, block {i * 8}");
        }
    }

    [Test]
    public void FourierIsTheUsualOneAndComesBack()
    {
        var f = new RealFourier(64);
        float[] x = Buzz.Noise("fourier", 64, 1), re = new float[32], im = new float[32], back = new float[64];
        float mean = x.Average();
        f.Forward(x, re, im);
        double top = 0;
        for (int k = 1; k < 32; k++)
        {
            double r = 0, i = 0;
            for (int n = 0; n < 64; n++)
            {
                r += x[n] * Math.Cos(2 * Math.PI * k * n / 64);
                i -= x[n] * Math.Sin(2 * Math.PI * k * n / 64);
            }
            Assert.That(re[k], Is.EqualTo(r).Within(1e-4));
            Assert.That(im[k], Is.EqualTo(i).Within(1e-4));
            top += r * r + i * i;
        }
        Assert.That(top, Is.GreaterThan(1));
        f.Inverse(re, im, back);
        // Everything but the average and the highest frequency.
        double high = x.Select((v, n) => n % 2 == 0 ? v : -v).Average();
        for (int n = 0; n < 64; n++) Assert.That(back[n], Is.EqualTo(x[n] - mean - (n % 2 == 0 ? high : -high)).Within(1e-4));
    }

    [Test]
    public void TheFilterTakesBensonOutAndTheDelayIsFound()
    {
        float[] played = Buzz.Talk("filter", 6 * 16_000, 120, 0.12), echo = Buzz.Echo(played, 0, 0.2);
        var filter = new EchoPathFilter();
        var clean = new List<float>();
        for (int at = 0; at + 256 <= echo.Length; at += 256) clean.AddRange(filter.Process(echo.AsSpan(at, 256), played.AsSpan(at, 256)).Clean);
        Assert.That(Power(echo.AsSpan(4 * 16_000, 16_000)) - Power(clean.ToArray().AsSpan(4 * 16_000, 16_000)), Is.GreaterThan(18));

        foreach (int lag in new[] { 200, 1_500, 4_800 })
        {
            float[] mic = Buzz.Echo(played, lag, 0.05), other = Buzz.Talk("other", mic.Length, 210, 0.004);
            for (int i = 0; i < mic.Length; i++) mic[i] += other[i];
            var found = EchoDelayFinder.Find(mic.AsSpan(16_000, EchoDelayFinder.Window), played.AsSpan(16_000, EchoDelayFinder.Window));
            Assert.That(found?.Sharpness, Is.GreaterThan(12), $"{lag}");
            Assert.That(found?.Lag, Is.EqualTo(lag).Within(60));
        }
    }

    // MARK: - What the words mean

    private static TalkOverVerdict Judge(string text, float sure = 0.9f, float certainty = 6, bool over = true, float level = -30, TalkOverContext? context = null)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new EarlybirdWord(w, sure)).ToList();
        return TalkOverPolicy.Judge(new TalkOverHeard(words, certainty, over, Level: level), context ?? new TalkOverContext { UsualLevel = -30 });
    }

    [TestCase("Benson, what time is it?")]
    [TestCase("wait, the other one")]
    [TestCase("no, the second one")]
    [TestCase("open the mail app")]
    [TestCase("can you say that again")]
    [TestCase("what about the week after that")]
    public void WordsForBensonGetTheFloor(string text) => Assert.That(Judge(text), Is.EqualTo(TalkOverVerdict.TakeOver));

    [TestCase("stop")]
    [TestCase("Benson, stop")]
    [TestCase("okay, stop talking")]
    [TestCase("be quiet")]
    [TestCase("that's enough")]
    public void AskingForQuietGetsIt(string text)
    {
        Assert.That(Judge(text, over: false), Is.EqualTo(TalkOverVerdict.Hush));
        Assert.That(Judge(text), Is.EqualTo(TalkOverVerdict.Quiet));
    }

    [TestCase("sleep")]
    [TestCase("go to sleep")]
    [TestCase("mute")]
    [TestCase("mute yourself")]
    public void SleepAndMuteGetTheFloorWhenTheSentenceIsOver(string text)
    {
        Assert.That(Judge(text, over: false), Is.EqualTo(TalkOverVerdict.Wait));
        Assert.That(Judge(text), Is.EqualTo(TalkOverVerdict.TakeOver));
        Assert.That(Judge(text, level: -44), Is.EqualTo(TalkOverVerdict.Ignore));
        Assert.That(Judge(text, context: new TalkOverContext { UsualLevel = -30, NeedsWakeWord = true }), Is.EqualTo(TalkOverVerdict.Ignore));
    }

    [Test]
    public void OtherPeopleAndLeftoversDoNot()
    {
        foreach (string text in new[] { "she told me it was closed on Monday", "did you get the milk", "I don't think so either", "we could go there in spring" })
            Assert.That(Judge(text, level: -44), Is.EqualTo(TalkOverVerdict.Ignore), text);
        Assert.That(Judge("open the store", sure: 0.2f), Is.EqualTo(TalkOverVerdict.Ignore));
        var own = new TalkOverContext { UsualLevel = -30, Reply = "First open the settings window, then pick a language." };
        Assert.That(Judge("open the settings window", certainty: 2.5f, context: own), Is.EqualTo(TalkOverVerdict.Ignore));
        Assert.That(Judge("open", over: false), Is.EqualTo(TalkOverVerdict.Wait));
        Assert.That(Judge(""), Is.EqualTo(TalkOverVerdict.Ignore));
    }

    [TestCase("Benson", 0.15f, 6f, TalkOverVerdict.TakeOver)]
    [TestCase("stop", 0.15f, 6f, TalkOverVerdict.Quiet)]
    [TestCase("open", 0.15f, 6f, TalkOverVerdict.Ignore)]
    [TestCase("Benson", 0.05f, 2f, TalkOverVerdict.Ignore)]
    [TestCase("stop", 0.05f, 2f, TalkOverVerdict.Ignore)]
    public void TheNameAndStopNeedLessToBeBelieved(string text, float sure, float certainty, object expected) =>
        Assert.That(Judge(text, sure, certainty), Is.EqualTo(expected));

    [Test]
    public void TheLessTheWordsSayTheNearerTheVoiceMustBe()
    {
        foreach (var (text, near) in new[] { ("open the calendar", 9f), ("no, the other tab", 5f), ("the week after that one", 2f) })
        {
            Assert.That(Judge(text, level: -30 - near), Is.EqualTo(TalkOverVerdict.TakeOver), text);
            Assert.That(Judge(text, level: -30 - near - 2), Is.EqualTo(TalkOverVerdict.Ignore), text);
        }
        Assert.That(Judge("Benson, open the calendar", level: -50), Is.EqualTo(TalkOverVerdict.TakeOver));
        // From further away, a command must be heard clearly.
        Assert.That(Judge("open the calendar", sure: 0.5f, level: -32), Is.EqualTo(TalkOverVerdict.TakeOver));
        Assert.That(Judge("open the calendar", sure: 0.5f, level: -36), Is.EqualTo(TalkOverVerdict.Ignore));
        var before = new TalkOverContext();
        Assert.That(Judge("open the calendar", context: before), Is.EqualTo(TalkOverVerdict.TakeOver));
        Assert.That(Judge("the week after that one", context: before), Is.EqualTo(TalkOverVerdict.Ignore));
    }

    [Test]
    public void WhileSomethingElsePlaysOnlyTheNameAndStopCount()
    {
        var context = new TalkOverContext { UsualLevel = -30, NeedsWakeWord = true };
        Assert.That(Judge("open the mail app", context: context), Is.EqualTo(TalkOverVerdict.Ignore));
        Assert.That(Judge("Benson, open the mail app", context: context), Is.EqualTo(TalkOverVerdict.TakeOver));
        Assert.That(Judge("stop", context: context), Is.EqualTo(TalkOverVerdict.Quiet));
    }

    [Test]
    public void NothingSaidOverAQuestionApprovesIt()
    {
        var context = new TalkOverContext { UsualLevel = -30, IsConfirming = true };
        foreach (string text in new[] { "yes", "yes do it", "go ahead", "okay", "sure" }) Assert.That(Judge(text, context: context), Is.EqualTo(TalkOverVerdict.Ignore), text);
        Assert.That(Judge("no", context: context), Is.EqualTo(TalkOverVerdict.TakeOver));
    }

    // MARK: - Running beside the voice loop

    [Test]
    public void BensonsOwnVoiceChangesNothing()
    {
        var model = EarlybirdModel.LoadDefault();
        for (int i = 0; i < 4; i++)
        {
            var (mic, played) = Buzz.Scene($"own{i}", hasPerson: false);
            var session = new TalkOverSession(Weights, () => model.MakeStream(guessWords: 0));
            for (int at = 0; at + 512 <= mic.Length; at += 512)
                foreach (var e in session.Process(mic.AsSpan(at, 512), played.AsSpan(at, 512))) Assert.That(e.Kind, Is.EqualTo(TalkOverEventKind.Ignored), $"scene {i} at {at / 16_000.0:F1} s");
        }
    }

    [Test]
    public void TheFloorIsHandedOverWithoutLosingOrRepeatingASample()
    {
        var model = EarlybirdModel.LoadDefault();
        var (mic, played) = Buzz.Scene("floor");
        var monitor = new TalkOverMonitor();
        var taken = new List<float>();
        bool isSoft = false;
        Assert.That(monitor.Listen(() => model.MakeStream(guessWords: 0), e => isSoft |= e.Kind == TalkOverEventKind.Lower), Is.True);
        int? claimed = null;
        for (int at = 0; at + 512 <= mic.Length; at += 512)
        {
            // Sound comes in a little early or late, as it does from a sound card.
            double seconds = 1_000 + at / 16_000.0 + at / 512 % 5 * 0.004;
            monitor.Played(claimed is null ? played.AsSpan(at, 512) : new float[512], seconds);
            float[] heard = mic.AsSpan(at, 512).ToArray();
            if (!monitor.Hear(heard, seconds) && claimed is not null) taken.AddRange(heard);
            monitor.FinishWork();
            if (claimed is not null || !isSoft) continue;
            claimed = at + 512;
            monitor.ClaimFloor();
            monitor.GiveFloor(taken.AddRange);
            monitor.FinishWork();
        }
        Assert.That(claimed, Is.GreaterThan(5 * 16_000), "somebody spoke, and Benson noticed");
        Assert.That(claimed, Is.LessThan(6 * 16_000));
        Assert.That(monitor.IsOn, Is.False);
        // Everything since shortly before the person's first word, in one piece.
        int begins = mic.Length - taken.Count;
        Assert.That(begins, Is.InRange(4 * 16_000, 5 * 16_000));
        Assert.That(taken.TakeLast(8_000), Is.EqualTo(mic.TakeLast(8_000)).AsCollection);
    }

    /// <summary>Benson falls silent while somebody is speaking and nobody knows yet what they want.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void NothingUndecidedReachesAnOpenQuestion(bool isConfirming)
    {
        var model = EarlybirdModel.LoadDefault();
        var (mic, played) = Buzz.Scene("floor");
        var monitor = new TalkOverMonitor();
        monitor.Listen(() => model.MakeStream(guessWords: 0), _ => { });
        for (int at = 0; at + 512 <= mic.Length && !monitor.IsUndecided; at += 512)
        {
            monitor.Played(played.AsSpan(at, 512), 1_000 + at / 16_000.0);
            monitor.Hear(mic.AsSpan(at, 512).ToArray(), 1_000 + at / 16_000.0);
            monitor.FinishWork();
        }
        Assert.That(monitor.IsUndecided, Is.True);
        Assert.That(monitor.EndReply(isConfirming), Is.EqualTo(!isConfirming));
        Assert.That(monitor.IsGivingFloor, Is.EqualTo(!isConfirming));
        // Whoever was recognized as answering it is heard out.
        monitor.ClaimFloor();
        Assert.That(monitor.EndReply(true), Is.True);
    }

    [Test]
    public void PlayedSoundIsFoundAtItsTime()
    {
        var reference = new ReplyReference();
        float[] a = Enumerable.Range(0, 480).Select(i => (float)i).ToArray();
        long at = ReplyReference.Position(10);
        reference.Write(a, at);
        // The same stream, handed over a little late: no gap and no overlap.
        reference.Write(a, at + 480 + 300);
        Assert.That(reference.End, Is.EqualTo(at + 960));
        Assert.That(reference.Read(at + 479, 2), Is.EqualTo(new[] { 479f, 0f }));
        reference.Write(a, at + 5_000);
        Assert.That(reference.Read(at + 960, 3), Is.EqualTo(new float[3]));
        Assert.That(reference.Read(at + 5_001, 2), Is.EqualTo(new[] { 1f, 2f }));
        Assert.That(reference.Read(at + 9_000, 1), Is.EqualTo(new float[1]));
    }

    private sealed class Heard : IReplyListener
    {
        public readonly List<float> Samples = [];
        public readonly List<double> Times = [];
        public void Speaking(string sentence) { }
        public void OutputOpened() { }
        public void Played(ReadOnlySpan<float> samples, double seconds)
        {
            Samples.AddRange(samples);
            Times.Add(seconds);
        }
    }

    [Test]
    public void ReplyOutputTellsWhatItPlaysAtTheVolumeItPlaysIt()
    {
        var heard = new Heard();
        var output = new ReplyOutput(heard, volume: 0.5f);
        float[] tone = Enumerable.Range(0, 48_000).Select(i => MathF.Sin(2 * MathF.PI * 440 * i / 48_000)).ToArray();
        bool isDone = false;
        output.Add(tone, () => isDone = true);
        var played = new List<float>();
        // Buffers of a length that does not divide by three.
        var buffer = new float[1_921];
        for (int i = 0; i < 30; i++)
        {
            if (i == 13) output.SpeakSoftly(true);
            output.Read(buffer, 50 + i);
            played.AddRange(buffer);
        }
        Assert.That(isDone, Is.True);
        Assert.That(output.IsEmpty, Is.True);
        Assert.That(heard.Samples.Count, Is.EqualTo(played.Count / 3).Within(1));
        // Counted from the first sample, whenever the sound card asks.
        Assert.That(heard.Times[^1], Is.EqualTo(50 + 29 * 1_921 / 48_000.0).Within(1e-6));
        double Level(IEnumerable<float> x, double from, double to, int rate) => Power(x.Skip((int)(from * rate)).Take((int)((to - from) * rate)).ToArray());
        double loud = Level(played, 0.1, 0.4, 48_000), soft = Level(played, 0.6, 0.9, 48_000);
        Assert.That(loud, Is.EqualTo(20 * Math.Log10(0.5) - 3).Within(0.1));
        Assert.That(loud - soft, Is.EqualTo(-20 * Math.Log10(ReplyOutput.Softly)).Within(0.1));
        Assert.That(Level(heard.Samples, 0.1, 0.4, 16_000), Is.EqualTo(loud).Within(0.1));
        Assert.That(Level(heard.Samples, 0.6, 0.9, 16_000), Is.EqualTo(soft).Within(0.1));
        Assert.That(Level(played, 1.05, 1.15, 48_000), Is.LessThan(-100));
    }

    private sealed record SavedScene(string kind, string before, string reply, int replyAt, float usual, string[] steps);

    /// <summary>
    /// The scenes the Mac's TalkOverRigTests saved (BENSON_TALKOVER_SAVE), through the detector, recognizer and rules here:
    /// the same decisions at the same moments, give or take a tenth of a second. Set BENSON_TALKOVER_SAVED to the folder.
    /// </summary>
    [Test]
    public void SavedScenesGetTheMacAppsDecisions()
    {
        string? folder = Environment.GetEnvironmentVariable("BENSON_TALKOVER_SAVED");
        if (folder is null) Assert.Ignore("Set BENSON_TALKOVER_SAVED");
        var model = EarlybirdModel.Load(EarlybirdLocalStt.ResolveModelDirectory()!);
        var openings = TalkOverPolicy.OpeningTokens(model.Tokenizer, "benson");
        int same = 0, all = 0, acted = 0;
        double audio = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (string path in Directory.GetFiles(folder!, "*.json").Order())
        {
            var scene = JsonSerializer.Deserialize<SavedScene>(File.ReadAllText(path))!;
            byte[] bytes = File.ReadAllBytes(Path.ChangeExtension(path, ".f32"));
            var sound = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes);
            var session = new TalkOverSession(Weights, () => TalkOverPolicy.MakeStream(model, "benson", openings));
            var steps = new List<string>();
            int at = 0;
            while (at * 2 < sound.Length && !session.HasFloor)
            {
                int n = Math.Min(512, sound.Length / 2 - at);
                session.Context = new TalkOverContext { UsualLevel = scene.usual, Reply = at < scene.replyAt - 8_000 ? scene.before : scene.reply };
                var events = session.Process(sound.Slice(at * 2, n), sound.Slice(at * 2 + n, n));
                at += n;
                foreach (var e in events) steps.Add($"{char.ToLowerInvariant(e.Kind.ToString()[0])}{e.Kind.ToString()[1..]} {at / 16}");
            }
            all++;
            audio += at / 16_000.0;
            if (scene.steps.Any(s => s.StartsWith("takeOver") || s.StartsWith("hush"))) acted++;
            bool equal = steps.Count == scene.steps.Length && steps.Zip(scene.steps).All(p =>
                p.First.Split(' ')[0] == p.Second.Split(' ')[0] && Math.Abs(int.Parse(p.First.Split(' ')[1]) - int.Parse(p.Second.Split(' ')[1])) <= 100);
            if (equal) same++;
            else TestContext.Out.WriteLine($"{Path.GetFileNameWithoutExtension(path)} {scene.kind}: Mac [{string.Join(", ", scene.steps)}], here [{string.Join(", ", steps)}]");
        }
        TestContext.Out.WriteLine($"{same} of {all} scenes the same; Benson gave way in {acted}; {clock.Elapsed.TotalSeconds / audio:F3} of real time");
        Assert.That(same, Is.GreaterThanOrEqualTo(all * 95 / 100));
    }

    /// <summary>What the controller tells the voice to do, and what the voice then does with the microphone.</summary>
    private sealed class FakeVoice : ITtsPlayer
    {
        public WakeAndSttController? Controller;
        public AppState? State;
        public readonly List<string> Calls = [];
        public bool IsSoft;
        public IReplyListener? Listener { get; set; }
        public bool IsSpeaking => true;
        public bool IsDarianBinaryAvailable(DarianVoiceChoice voice) => false;
        public void Speak(string text, DarianVoiceChoice voice, Action<bool>? setMicMuted = null) { }
        public void SpeakSoftly(bool soft) => IsSoft = soft;
        public void GiveWay() { lock (Calls) Calls.Add("quiet"); }
        public void ReopenMicrophone() => Controller!.SetOutputSpeechMuted(false);
        public void Stop() { }
        public void Dispose() { }
    }

    private static WakeAndSttController MakeController(FakeVoice voice, EarlybirdLocalStt earlybird, bool hasEarlybird, string folder)
    {
        var state = new AppState(new InMemorySecretStore(), earlybirdAvailable: hasEarlybird, settingsPath: Path.Combine(folder, "settings.json"),
                                 eventsLogPath: Path.Combine(folder, "events.log")) { WakeWord = "benson", EnableChimes = false };
        var controller = new WakeAndSttController(state, new VoiceTurnPolicyTests.FakeAudioCaptureService(), earlybird, new VoiceTurnPolicyTests.FakeParakeetStt(),
                                                  new VoiceTurnPolicyTests.FakeSileroVad(), new VoiceTurnPolicyTests.FakeWindowsSpeechEngine(),
                                                  new VoiceTurnPolicyTests.FakeSoundCuePlayer(), hasRunningTask: () => false);
        voice.Controller = controller;
        voice.State = state;
        controller.FollowReplies(voice);
        controller.Start();
        state.IsSessionAwake = true;
        return controller;
    }

    /// <summary>It was a setting once. Whatever is saved from then, everybody can talk over Benson, and nothing else is lost.</summary>
    [TestCase("true")]
    [TestCase("false")]
    public void TheOldSettingIsIgnored(string saved)
    {
        string folder = Directory.CreateTempSubdirectory("benson-talk-over").FullName;
        try
        {
            string path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, $"{{ \"EnableTtsBargeIn\": {saved}, \"WakeWord\": \"computer\" }}");
            var state = new AppState(new InMemorySecretStore(), earlybirdAvailable: false, settingsPath: path, eventsLogPath: Path.Combine(folder, "events.log"));
            Assert.That(state.WakeWord, Is.EqualTo("computer"));
            state.EnableChimes = !state.EnableChimes;
            Assert.That(File.ReadAllText(path), Does.Not.Contain("BargeIn"));
            Assert.That(typeof(AppSettings).GetProperties().Select(p => p.Name), Has.None.Contains("Barge"));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Test]
    public void TheNextReplyIsAsLoudAsEver()
    {
        string folder = Directory.CreateTempSubdirectory("benson-talk-over").FullName;
        try
        {
            using var earlybird = new EarlybirdLocalStt();
            var voice = new FakeVoice();
            using var controller = MakeController(voice, earlybird, hasEarlybird: false, folder);
            controller.SetOutputSpeechMuted(true);
            voice.SpeakSoftly(true);
            controller.SetOutputSpeechMuted(false);
            Assert.That(voice.IsSoft, Is.False);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>Asked again for every sentence: a video may begin or stop while Benson speaks.</summary>
    [Test]
    public void OnlyWhatPlaysNowAsksForTheName()
    {
        string folder = Directory.CreateTempSubdirectory("benson-talk-over").FullName;
        try
        {
            using var earlybird = new EarlybirdLocalStt();
            var voice = new FakeVoice();
            using var controller = MakeController(voice, earlybird, hasEarlybird: false, folder);
            bool plays = true;
            controller.IsOpenMicHeldForMedia = () => plays;
            bool NeedsName() => controller.ContextOverReply("One, two, three.", null, (false, null)).NeedsWakeWord;
            controller.SetOutputSpeechMuted(true);
            Assert.That(NeedsName(), Is.True);
            controller.HandleTalkOver(new TalkOverEvent(TalkOverEventKind.Ignored, Text: "the other one"), (false, null));
            plays = false;
            Assert.That(NeedsName(), Is.False, "it has stopped since the reply began");
            controller.HandleTalkOver(new TalkOverEvent(TalkOverEventKind.Ignored, Text: "the other one"), (false, null));
            string log = string.Join("\n", voice.State!.GetRecentLog());
            Assert.That(log, Does.Contain("not for Benson (3 words, its name was needed: something else plays").And.Contain("not for Benson (3 words)"));
            Assert.That(log, Does.Not.Contain("the other one"), "what was said stays out of the log");
            voice.State!.IsSessionAwake = false;
            Assert.That(NeedsName(), Is.True, "asleep");
        }
        finally { Directory.Delete(folder, true); }
    }

    [Test]
    public void BensonsOwnVoiceIsNoVideo()
    {
        const uint own = 7;
        static bool Heard(params AppSound[] sounds) => OthersSound.IsHeard(sounds, own);
        Assert.That(Heard(), Is.False);
        Assert.That(Heard(new AppSound(own, 0.4f)), Is.False);
        Assert.That(Heard(new(own, 0.4f), new(8, 0f)), Is.False, "a page with a silent stream");
        Assert.That(Heard(new(own, 0.4f), new(8, 0.1f)), Is.True, "a video under Benson's voice");
        Assert.That(Heard(new AppSound(8, 0.1f)), Is.True);
        Assert.That(Heard(new AppSound(8, 0.1f, IsMuted: true)), Is.False);
        Assert.That(Heard(new AppSound(8, 0.1f, IsSystemSound: true)), Is.False, "an alert");
        // Nobody says how loud it is.
        Assert.That(Heard(new(own, 0f), new(8, null)), Is.True);
        Assert.That(Heard(new(own, 0.4f), new(8, null)), Is.False);
    }

    [Test]
    public void WhatWasSaidBeforeAQuestionDoesNotAnswerIt()
    {
        string folder = Directory.CreateTempSubdirectory("benson-talk-over").FullName;
        try
        {
            using var earlybird = new EarlybirdLocalStt();
            var voice = new FakeVoice();
            using var controller = MakeController(voice, earlybird, hasEarlybird: false, folder);
            var question = new PendingConfirmation("Send it to Sam", "", "See you at six", IsMessage: true);
            controller.SetOutputSpeechMuted(true);
            voice.State!.Phase = JarvisPhase.Confirming;
            controller.HandleTalkOver(new TalkOverEvent(TalkOverEventKind.TakeOver), (false, null));
            Assert.That(voice.Calls, Is.Empty, "the card is only just coming up");
            voice.State.PendingConfirmation = question;
            controller.HandleTalkOver(new TalkOverEvent(TalkOverEventKind.TakeOver), (false, null));
            Assert.That(voice.Calls, Is.Empty);
            controller.HandleTalkOver(new TalkOverEvent(TalkOverEventKind.TakeOver), (true, question));
            Assert.That(voice.Calls, Is.EqualTo(new[] { "quiet" }));
            voice.State.PendingConfirmation = null;
            voice.State.Phase = JarvisPhase.Sleeping;
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>
    /// Saved scenes at the pace of a microphone, through the voice loop as the app runs it with nothing downloaded: the
    /// closed microphone, the monitor, the hand-over, and the command that comes of it. Set BENSON_TALKOVER_SAVED.
    /// </summary>
    [Test]
    public void SavedScenesBecomeCommands()
    {
        string? folder = Environment.GetEnvironmentVariable("BENSON_TALKOVER_SAVED");
        if (folder is null) Assert.Ignore("Set BENSON_TALKOVER_SAVED");
        var lines = new System.Collections.Concurrent.ConcurrentBag<(string Line, bool Gives, bool Should)>();
        var paths = Directory.GetFiles(folder!, "*.json").Order().ToArray();
        Parallel.ForEach(paths, new ParallelOptions { MaxDegreeOfParallelism = 6 }, path =>
        {
            var scene = JsonSerializer.Deserialize<SavedScene>(File.ReadAllText(path))!;
            float[] sound = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(File.ReadAllBytes(Path.ChangeExtension(path, ".f32"))).ToArray();
            string own = Directory.CreateTempSubdirectory("benson-talk-over").FullName;
            using var earlybird = new EarlybirdLocalStt();
            var voice = new FakeVoice();
            using (var controller = MakeController(voice, earlybird, hasEarlybird: true, own))
            {
                var commands = new List<string>();
                controller.CommandCommitted += (text, _) => { lock (commands) commands.Add(text); };
                // An earlier command, as loud as the user usually is.
                double loud = 32_768 * Math.Pow(10, scene.usual / 20) * Math.Sqrt(2);
                controller.NoteLevel([.. Enumerable.Range(0, 16_000).Select(i => (short)(loud * Math.Sin(i * 0.2)))]);
                Thread.Sleep(500);
                controller.SetOutputSpeechMuted(true);
                voice.Listener!.Speaking(scene.before);
                voice.Listener!.Speaking(scene.reply);
                Thread.Sleep(300);
                double start = IReplyListener.Clock;
                int count = sound.Length / 2, tail = 4 * 16_000;
                for (int at = 0; at < count + tail; at += 512)
                {
                    int n = at < count ? Math.Min(512, count - at) : 512;
                    float[] mic = at < count ? sound[(at * 2)..(at * 2 + n)] : new float[n], played = at < count ? sound[(at * 2 + n)..(at * 2 + 2 * n)] : new float[n];
                    voice.Listener.Played(played, start + at / 16_000.0);
                    double wait = start + (at + n) / 16_000.0 - IReplyListener.Clock;
                    if (wait > 0) Thread.Sleep(TimeSpan.FromSeconds(wait));
                    controller.HandleAudioFrame16k(mic, [.. mic.Select(v => (short)Math.Clamp(v * 32_768, -32_768, 32_767))], start + at / 16_000.0);
                    if (at >= count && at < count + 512) controller.SetOutputSpeechMuted(false);
                }
                string first = scene.steps.FirstOrDefault(s => s.StartsWith("takeOver") || s.StartsWith("hush")) ?? "";
                bool gives;
                lock (voice.Calls) gives = voice.Calls.Count > 0;
                lock (commands) lines.Add(($"{Path.GetFileNameWithoutExtension(path)} {scene.kind}: Mac [{first}] here [{string.Join(' ', voice.Calls)}] -> [{string.Join(" | ", commands)}]", gives, first != ""));
            }
            Directory.Delete(own, true);
        });
        foreach (var (line, _, _) in lines.OrderBy(l => l.Line)) TestContext.Out.WriteLine(line);
        int same = lines.Count(l => l.Gives == l.Should);
        TestContext.Out.WriteLine($"{same} of {lines.Count} the same as on the Mac");
        Assert.That(same, Is.GreaterThanOrEqualTo(lines.Count * 95 / 100));
    }
}
