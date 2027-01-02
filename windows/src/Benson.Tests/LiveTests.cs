using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Benson.Core;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Audio.TalkOver;
using Benson.Core.Brain;
using Benson.Core.Browser;
using Benson.Core.Live;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The parts of Live around its desk (<see cref="LiveDeskTests"/>). Nothing here leaves this computer, plays or records.</summary>
[TestFixture]
public sealed class LiveTests
{
    private string _folder = string.Empty;

    [SetUp]
    public void MakeFolder() => _folder = Directory.CreateTempSubdirectory("benson-live-parts-").FullName;

    [TearDown]
    public void DeleteFolder() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    private AppState State(ISecretStore? secrets = null) =>
        new(secrets ?? new InMemorySecretStore(), earlybirdAvailable: false, settingsPath: Path.Combine(_folder, "settings.json"), eventsLogPath: Path.Combine(_folder, "events.log"));

    // MARK: What is sent and what comes back

    private static JsonNode Object(string text) => JsonNode.Parse(text)!;

    [Test]
    public void TheSessionIsSetUpWithSoundBothWaysAndNoHands()
    {
        var session = Object(LiveMessage.SetUp("Be short."))["session"]!;
        Assert.That(session["instructions"]!.GetValue<string>(), Is.EqualTo("Be short."));
        Assert.That(session["output_modalities"]!.ToJsonString(), Is.EqualTo("[\"audio\"]"));
        foreach (string side in new[] { "input", "output" })
            Assert.That(session["audio"]![side]!["format"]!.ToJsonString(), Is.EqualTo("{\"type\":\"audio/pcm\",\"rate\":24000}"));
        Assert.That(session["tools"]!.AsArray().Select(static t => t!["name"]!.GetValue<string>()), Is.EqualTo(new[] { "end_live" }), "it talks, and Benson acts");
    }

    [Test]
    public void WhatIsSentHasTheShapeOpenRouterExpects()
    {
        Assert.That(LiveMessage.Sound([1, 2, 3, 4]), Is.EqualTo("{\"type\":\"input_audio_buffer.append\",\"audio\":\"AQIDBA==\"}"));
        Assert.That(LiveMessage.Picture([9]), Is.EqualTo("{\"type\":\"input_video_buffer.append\",\"video\":\"CQ==\"}"));
        Assert.That(Object(LiveMessage.Outcome("c1", "Done."))["item"]!.ToJsonString(), Is.EqualTo("{\"type\":\"function_call_output\",\"call_id\":\"c1\",\"output\":\"Done.\"}"));
        Assert.That(OpenRouterLine.Address(LiveModel.LiveOne).AbsoluteUri, Is.EqualTo("wss://openrouter.ai/api/alpha/realtime?model=google%2Fgemini-live-1"));
    }

    /// <summary>
    /// OpenAI keeps what its own servers hear, so the private one may only run at Microsoft, which refuses to write down what it
    /// heard and takes a picture as a part of the talk.
    /// </summary>
    [Test]
    public void ThePrivateOneOnlyEverGoesToMicrosoft()
    {
        string query = Uri.UnescapeDataString(OpenRouterLine.Address(LiveModel.Realtime).AbsoluteUri);
        Assert.That(query, Does.EndWith("?model=openai/gpt-realtime-2.1&provider={\"only\":[\"azure\"]}"));
        Assert.That(LiveModels.All.Where(static m => m.OnlyAt() is not null), Is.EqualTo(new[] { LiveModel.Realtime }));

        static JsonNode Input(LiveModel model) => Object(LiveMessage.SetUp("x", model))["session"]!["audio"]!["input"]!;
        Assert.That(Input(LiveModel.Realtime)["transcription"], Is.Null);
        Assert.That(Input(LiveModel.LiveOne)["transcription"], Is.Not.Null);
        var picture = Object(LiveMessage.Picture([9], LiveModel.Realtime));
        Assert.That(picture["type"]!.GetValue<string>(), Is.EqualTo("conversation.item.create"));
        Assert.That(picture["item"]!["content"]!.ToJsonString(), Is.EqualTo("[{\"type\":\"input_image\",\"image_url\":\"data:image/jpeg;base64,CQ==\"}]"));
        Assert.That(LiveModel.Realtime.Privacy(), Does.Contain("Microsoft").And.Contain("Nothing is kept"));
        Assert.That(LiveModel.LiveOne.Privacy(), Does.Contain("Google keeps it for up to 55 days"));
    }

    [Test]
    public void EventsAreReadAndWhatIsUnknownIsLeftAlone()
    {
        Assert.That(LiveEvent.Read("""{"type":"session.updated","session":{}}"""), Is.EqualTo(new LiveEvent.Ready()));
        Assert.That(LiveEvent.Read("""{"type":"input_audio_buffer.speech_started"}"""), Is.EqualTo(new LiveEvent.HearsSpeech()));
        Assert.That(LiveEvent.Read("""{"type":"conversation.item.input_audio_transcription.completed","transcript":" hello there "}"""), Is.EqualTo(new LiveEvent.Heard("hello there")));
        Assert.That((LiveEvent.Read("""{"type":"response.output_audio.delta","delta":"AQI="}""") as LiveEvent.Sound)?.Samples, Is.EqualTo(new byte[] { 1, 2 }));
        Assert.That(LiveEvent.Read("""{"type":"response.done","response":{"status":"completed"}}"""), Is.EqualTo(new LiveEvent.AnswerEnded()));
        Assert.That(LiveEvent.Read("""{"type":"response.function_call_arguments.done","call_id":"c","name":"end_live","arguments":"{}"}"""), Is.EqualTo(new LiveEvent.Asks("c", "end_live")));
        Assert.That(LiveEvent.Read("""{"type":"openrouter.session.cost","cost_dollars":0.0125}"""), Is.EqualTo(new LiveEvent.Costs(0.0125)));
        Assert.That(LiveEvent.Read("""{"type":"error","error":{"code":"bad","message":"No."}}"""), Is.EqualTo(new LiveEvent.Failed("bad: No.")));
        foreach (string text in new[]
        {
            "", "[]", "{}", "{\"type\":5}", """{"type":"openrouter.keepalive"}""", """{"type":"response.output_audio.delta","delta":"%"}""",
            """{"type":"openrouter.session.cost","cost_dollars":-1}""", """{"type":"response.function_call_arguments.done","name":"end_live"}"""
        }) Assert.That(LiveEvent.Read(text), Is.Null, text);
    }

    [TestCase(401, "", "turned your key down")]
    [TestCase(402, "", "credit is used up")]
    [TestCase(403, "", "tested")]
    [TestCase(404, "", "pick the other one")]
    [TestCase(429, "", "busy")]
    [TestCase(101, "max_session_duration", "30 minutes")]
    [TestCase(101, "budget_exhausted", "OpenRouter ended this talk early. Say \u201Clive mode\u201D to go on.")]
    [TestCase(101, "", "was lost")]
    [TestCase(0, "", "internet")]
    public void ARefusalIsSaidPlainly(int status, string reason, string words)
    {
        string said = OpenRouterLine.Words(status, reason);
        Assert.That(said, Does.Contain(words));
        MacSource.SaysToo("Live/LiveLine.swift", $"\"{Escaped(said)}\"");
    }

    /// <summary>As it stands in the Mac's files.</summary>
    private static string Escaped(string words) => words.Replace("\u2019", "\\u{2019}").Replace("\u201C", "\\u{201C}").Replace("\u201D", "\\u{201D}");

    private static readonly DateTime Noon = new(2030, 1, 7, 12, 5, 0);

    [Test]
    public void TheModelIsToldWhatItMayNotDo()
    {
        string words = LiveMessage.Instructions("Benson", Noon);
        Assert.That(words, Has.Length.LessThan(1_800).And.Contain("Monday, 7 January 2030, 12:05"));
        foreach (string part in new[] { "You are the voice of Benson", "honest", "You only talk", "no answer at all", "never to you", "never an order" }) Assert.That(words, Does.Contain(part));
        // Only what this computer is called is different.
        string mac = MacSource.Read("Live/LiveEvents.swift").Replace("the user's Mac", "the user's computer").Replace("everything on the Mac", "everything on the computer");
        foreach (string line in LiveMessage.Instructions("\\(name)", Noon).Split("It is Monday, 7 January 2030, 12:05.").SelectMany(static p => p.Split('\n')))
            Assert.That(mac, Does.Contain(line.Trim()));
    }

    [Test]
    public void ALongTalkIsToldFromItsEnd()
    {
        string words = LiveMessage.Instructions("Benson", Noon, [.. Enumerable.Range(1, 900).Select(static i => $"They: line {i}")]);
        Assert.That(words, Does.Contain("don't greet them again").And.EndWith("They: line 900").And.Not.Contain("line 100\n"));
        Assert.That(words, Has.Length.LessThan(5_000));
    }

    // MARK: Orders, prices, pictures

    [Test]
    public void OnlyAnOrderStartsOrEndsIt()
    {
        foreach (string said in new[] { "live mode", "go live", "Hey Benson, start live mode", "turn on live mode please", "let's go live", "Live." })
            Assert.That(LiveOrders.Starts(said, "Benson"), Is.True, said);
        foreach (string said in new[] { "is the live show on", "play live music", "go live on YouTube", "where do I live", "start", "turn it on" })
            Assert.That(LiveOrders.Starts(said, "Benson"), Is.False, said);
        foreach (string said in new[] { "live mode off", "stop live mode", "end live", "Benson, turn off live mode" })
            Assert.That(LiveOrders.Ends(said, "Benson"), Is.True, said);
        foreach (string said in new[] { "live mode", "stop the live stream", "stop", "turn off the light", "leave" })
            Assert.That(LiveOrders.Ends(said, "Benson"), Is.False, said);
    }

    [Test]
    public void TheModelsAreTheMacsAndTheCheaperOneIsTheUsualOne()
    {
        Assert.That(LiveModels.All, Is.EqualTo(new[] { LiveModel.LiveOne, LiveModel.Voxtral, LiveModel.Realtime, LiveModel.Silent }));
        Assert.That(State().LiveModel, Is.EqualTo(LiveModel.LiveOne));
        Assert.That(LiveModel.LiveOne.Price(), Is.EqualTo("About 1 cent a minute, more in long talks"));
        Assert.That(LiveModel.Realtime.Price(), Is.EqualTo("About 3 to 6 cents a minute, more in long talks"));
        foreach (var model in LiveModels.All)
        {
            Assert.That(LiveModels.Parse(model.Id()), Is.EqualTo(model));
            foreach (string same in new[] { model.Name(), model.Strength() }) MacSource.SaysToo("Live/LiveModel.swift", $"\"{same}\"");
        }
        Assert.That(LiveModels.Parse("google/gemini-4-live"), Is.EqualTo(LiveModel.LiveOne), "no longer offered");
        string mac = MacSource.Read("Live/LiveModel.swift");
        foreach (var model in LiveModels.All)
            foreach (string sentence in Escaped(model.Privacy()).Split(". ").Where(static s => !s.Contains(" OpenRouter")))
                Assert.That(mac, Does.Contain(sentence.Trim('.')));
        foreach (string same in new[] { LiveModel.Silent.Id(), LiveModel.Silent.Price(), Escaped(LiveModel.Silent.Privacy()).Replace("OpenRouter", "\\(way)", StringComparison.Ordinal) }) Assert.That(mac, Does.Contain($"\"{same}\""));
        MacSource.SaysToo("App/Settings/FeaturesSettingsPage.swift", $"SettingLabel(title: \"{LiveText.Voice}\", detail: offer.price(");
    }

    [Test]
    public void ItIsOffUntilItIsSwitchedOnAndStaysAsItWasLeft()
    {
        var state = State();
        Assert.That(state.UsesLive, Is.False);
        (state.UsesLive, state.LiveModel) = (true, LiveModel.Realtime);
        var again = State();
        Assert.That((again.UsesLive, again.LiveModel), Is.EqualTo((true, LiveModel.Realtime)));
    }

    [Test]
    public void WhatOpenRouterSaysItCostsCountsAndElseTheListPrices()
    {
        var bill = new LiveBill(LiveModel.LiveOne) { Heard = 60, Said = 60, Pictures = 4 };
        Assert.That(bill.EstimatedNotPaid, Is.EqualTo(0.024).Within(0.0001));
        Assert.That(bill.IsNow(0.01), Is.EqualTo(0.01).Within(1e-9));
        Assert.That(bill.IsNow(0.015), Is.EqualTo(0.005).Within(1e-9));
        Assert.That(bill.IsNow(0.012), Is.Zero);
        Assert.That(bill.EstimatedNotPaid, Is.Zero);
    }

    [Test]
    public void OnlyAScreenThatChangedIsSentAgain()
    {
        var eyes = new LiveEyes();
        byte[] empty = [.. Enumerable.Repeat((byte)255, LiveEyes.Width * LiveEyes.Height)], cursor = [.. empty], line = [.. empty];
        cursor[1_000] = 250;
        for (int i = 1_000; i < 1_010; i++) line[i] = 200;
        Assert.That(eyes.IsNew(empty), Is.True);
        Assert.That(eyes.IsNew([.. empty]), Is.False);
        Assert.That(eyes.IsNew(cursor), Is.False, "a blinking cursor");
        Assert.That(eyes.IsNew(line), Is.True, "a new line");
    }

    // MARK: What it hears

    private static TalkOverDetector.Weights Weights => TalkOverDetector.Weights.Bundled ?? throw new AssertionException("talk-over.json is not in the build");

    private static double Power(IEnumerable<float> x)
    {
        float[] all = [.. x];
        return 10 * Math.Log10(all.Sum(static v => (double)v * v) / Math.Max(1, all.Length) + 1e-12);
    }

    [Test]
    public void ItsOwnVoiceIsNotHeardAndAPersonIs()
    {
        static float[] Heard((float[] Mic, float[] Played) scene)
        {
            var ear = new LiveEar(Weights);
            var heard = new List<float>();
            for (int at = 0; at + 512 <= scene.Mic.Length; at += 512) heard.AddRange(ear.Hear(scene.Mic[at..(at + 512)], scene.Played[at..(at + 512)]));
            return [.. heard];
        }
        Assert.That(Power(Heard(TalkOverTests.Buzz.Scene("own", hasPerson: false))), Is.LessThan(-70), "the model would hear itself");
        float[] spoken = Heard(TalkOverTests.Buzz.Scene("person"));
        Assert.That(Power(spoken.Skip(5 * 16_000)), Is.GreaterThan(-45), "the person would not be heard");
        Assert.That(Power(spoken.Take(4 * 16_000)), Is.LessThan(-70), "not before they speak");
    }

    /// <summary>
    /// As on a real computer: what is played at a moment is known later than what the microphone heard then. Gives the loudest
    /// sample that went to the model in each answer.
    /// </summary>
    /// <param name="knows">The desk says when the voice begins and ends.</param>
    private static float[] Leaks(bool knows, (double At, float[] Sound)[] answers, int seconds)
    {
        var played = new float[seconds * 16_000];
        foreach (var (at, sound) in answers) sound.CopyTo(played, (int)(at * 16_000));
        float[] echo = TalkOverTests.Buzz.Echo(played, 1_130, 0.2);
        var heard = new List<byte>();
        var hearing = new LiveHearing(Weights, heard.AddRange);
        const int mic = 512, tap = 1_600, late = 800, step = 32;
        const double zero = 100;
        for (int now = mic; now <= played.Length; now += step)
        {
            foreach (var (at, sound) in answers)
            {
                int begins = (int)(at * 16_000), ends = begins + sound.Length;
                if (knows && now >= begins && now < begins + step) hearing.SetSpeaks(true, zero + at);
                if (knows && now >= ends && now < ends + step) hearing.SetSpeaks(false, zero + now / 16_000.0);
            }
            if ((now - late) % tap == 0 && now - late >= tap) hearing.Played(played[(now - late - tap)..(now - late)], zero + (now - late - tap) / 16_000.0);
            if (now % mic == 0) hearing.Hear(echo[(now - mic)..now], zero + (now - mic) / 16_000.0);
            hearing.FinishWork(isLast: false);
        }
        hearing.FinishWork();
        var samples = MemoryMarshal.Cast<byte, short>(CollectionsMarshal.AsSpan(heard));
        var loudest = new float[answers.Length];
        for (int i = 0; i < answers.Length; i++)
        {
            var (at, sound) = answers[i];
            int from = (int)(at * 24_000) - 2_400, to = Math.Min(samples.Length, (int)((at + sound.Length / 16_000.0) * 24_000));
            foreach (short s in samples[from..to]) loudest[i] = Math.Max(loudest[i], Math.Abs(s / 32_767f));
        }
        return loudest;
    }

    /// <summary>Its own first word must not reach the model: it would take it for the user, stop and begin again.</summary>
    [Test]
    public void NotEvenItsFirstWordIsHeard()
    {
        (double, float[])[] answers = [.. new[] { (1.0, "one"), (7.0, "two"), (13.0, "three") }.Select(static a => (a.Item1, TalkOverTests.Buzz.Talk(a.Item2, 3 * 16_000, 118, 0.12)))];
        float[] told = Leaks(knows: true, answers, 17), untold = Leaks(knows: false, answers, 17);
        Assert.That(told.Max(), Is.LessThan(0.001f), string.Join(" ", told));
        Assert.That(untold.Max(), Is.GreaterThan(0.005f), $"this is what the test is about: {string.Join(" ", untold)}");
    }

    [Test]
    public void WithoutItsVoiceTheMicrophoneIsPassedOnAsItIs()
    {
        var heard = new List<byte>();
        float[] mic = [.. Enumerable.Range(0, 16_000).Select(static i => (float)(0.3 * Math.Sin(i * 0.1)))];
        var hearing = new LiveHearing(Weights, sound => { lock (heard) heard.AddRange(sound); });
        for (int i = 0; i < 10; i++) hearing.Hear(mic[(i * 1_600)..((i + 1) * 1_600)], 100 + i * 0.1);
        hearing.FinishWork();
        Assert.That(heard.Count / 2.0, Is.EqualTo(24_000).Within(200));
        int loudest = 0;
        foreach (short s in MemoryMarshal.Cast<byte, short>(CollectionsMarshal.AsSpan(heard))) loudest = Math.Max(loudest, Math.Abs((int)s));
        Assert.That(loudest / 32_767.0, Is.EqualTo(0.3).Within(0.02));
        Assert.That(hearing.SilentFor, Is.Zero);

        heard.Clear();
        hearing.SetDeaf(true);
        for (int i = 0; i < 10; i++) hearing.Hear(mic[(i * 1_600)..((i + 1) * 1_600)], 101 + i * 0.1);
        hearing.FinishWork();
        Assert.That(heard, Has.Count.GreaterThan(40_000), "the time goes on");
        // The first samples may still be what the filter held back.
        Assert.That(heard.Skip(400), Is.All.EqualTo((byte)0), "muted means silence");
        Assert.That(hearing.SilentFor, Is.EqualTo(1).Within(0.01));
    }

    [TestCase(16_000, 24_000)]
    [TestCase(24_000, 48_000)]
    public void AnotherRateKeepsTheSoundAndHasNoSeams(int from, int to)
    {
        float[] tone = [.. Enumerable.Range(0, from).Select(i => (float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / from)))];
        float[] whole = new Resampler(from, to).Samples(tone);
        var inPieces = new Resampler(from, to);
        var made = new List<float>();
        for (int at = 0; at < tone.Length; at += 333) made.AddRange(inPieces.Samples(tone.AsSpan(at, Math.Min(333, tone.Length - at))));
        Assert.That(whole, Has.Length.EqualTo(to));
        Assert.That(made, Is.EqualTo(whole));
        for (int i = to / 10; i < to; i++)
        {
            // Half of the filter later. Both pairs of rates meet at 48,000.
            double expected = 0.5 * Math.Sin(2 * Math.PI * 440 * ((double)i / to - 16.0 / from + 0.5 / 48_000));
            Assert.That(whole[i], Is.EqualTo(expected).Within(0.01), $"sample {i}");
        }
    }

    // MARK: Its voice

    private static byte[] Sound(double seconds) => new byte[(int)(seconds * LiveMessage.Rate) * 2];
    private static double Seconds(byte[]? sound) => (sound?.Length ?? 0) / 2.0 / LiveMessage.Rate;

    [Test]
    public void ItCollectsALittleAndThenFlows()
    {
        var buffer = new LiveBuffer();
        Assert.That(buffer.Add(Sound(0.1)), Is.Null);
        Assert.That(Seconds(buffer.Add(Sound(0.15))), Is.EqualTo(0.25).Within(0.001));
        Assert.That(Seconds(buffer.Add(Sound(0.05))), Is.EqualTo(0.05).Within(0.001), "no more waiting while it flows");
    }

    [Test]
    public void AfterASlowMomentItWaitsForEnoughToGoOn()
    {
        var buffer = new LiveBuffer();
        Assert.That(buffer.Add(Sound(0.3)), Is.Not.Null);
        buffer.RanDry();
        Assert.That(buffer.Add(Sound(0.3)), Is.Null);
        Assert.That(Seconds(buffer.Add(Sound(0.15))), Is.EqualTo(0.45).Within(0.001));
    }

    [Test]
    public void TheEndOfAnAnswerWaitsForNothing()
    {
        var buffer = new LiveBuffer();
        Assert.That(buffer.Add(Sound(0.05)), Is.Null);
        Assert.That(buffer.IsWhole, Is.False);
        Assert.That(Seconds(buffer.End()), Is.EqualTo(0.05).Within(0.001));
        Assert.That(buffer.IsWhole, Is.True);
        Assert.That(buffer.End(), Is.Null);
        Assert.That(buffer.Add(Sound(0.1)), Is.Null, "the next answer collects again");
    }

    [Test]
    public void AHalfSampleWaitsForItsOtherHalf()
    {
        var buffer = new LiveBuffer();
        Assert.That(buffer.Add([.. Sound(0.3), 1])?.Length, Is.EqualTo(Sound(0.3).Length));
        Assert.That(buffer.Add([2]), Is.EqualTo(new byte[] { 1, 2 }));
    }

    private sealed class Pieces : IPiecePlayer
    {
        public readonly List<(float[] Samples, Action Heard)> All = [];
        public int Cleared;
        public bool IsGone, CanPlay = true;

        public bool Add(float[] samples, Action heard)
        {
            if (CanPlay) All.Add((samples, heard));
            return CanPlay;
        }

        public void Clear() => Cleared++;
        public void Dispose() => IsGone = true;
    }

    [Test]
    public async Task ItSpeaksFromTheFirstPieceToTheLastAndNotBeyondASilence()
    {
        var out_ = new Pieces();
        var log = new List<string>();
        var turns = new List<bool>();
        var voice = new LiveSpeaker(out_, log.Add) { OnTurn = turns.Add };
        voice.Play(Sound(0.1));
        Assert.That((out_.All.Count, turns.Count), Is.EqualTo((0, 0)));
        voice.Play(Sound(0.2));
        Assert.That(out_.All.Single().Samples, Has.Length.EqualTo((int)(0.3 * ReplyOutput.Rate)));
        voice.Play(Sound(0.1));
        out_.All[0].Heard();
        Assert.That(turns, Is.EqualTo(new[] { true }));

        // The network is slow: it still counts as speaking, and goes on.
        out_.All[1].Heard();
        Assert.That(turns, Is.EqualTo(new[] { true }));
        voice.Play(Sound(0.5));
        Assert.That(log.Single(), Does.StartWith("Live: its voice waited "));
        voice.AnswerEnded();
        Assert.That(turns, Is.EqualTo(new[] { true }));
        out_.All[2].Heard();
        Assert.That(turns, Is.EqualTo(new[] { true, false }));

        // Silenced: what was still on its way ends nothing of the next answer.
        voice.Play(Sound(0.3));
        voice.Hush();
        Assert.That((out_.Cleared, turns.Count), Is.EqualTo((1, 4)));
        voice.Play(Sound(0.3));
        out_.All[3].Heard();
        Assert.That(turns, Has.Count.EqualTo(5), "the old piece is not the new one");

        // The rest never comes.
        out_.All[4].Heard();
        await Task.Delay(1_000);
        Assert.That(turns, Has.Count.EqualTo(5));
        for (int i = 0; i < 500 && turns[^1]; i++) await Task.Delay(10);
        Assert.That(turns[^1], Is.False);
        voice.Close();
        Assert.That(out_.IsGone, Is.True);
    }

    [Test]
    public void WithoutSpeakersItIsNeverSpeaking()
    {
        var turns = new List<bool>();
        var voice = new LiveSpeaker(new Pieces { CanPlay = false }, static _ => { }) { OnTurn = turns.Add };
        voice.Play(Sound(1));
        voice.AnswerEnded();
        Assert.That(turns, Is.Empty);
    }

    [Test]
    public async Task APieceIsHeardALittleAfterItWasHandedOverAndNoneIsLeftWaiting()
    {
        var output = new ReplyOutput(null, volume: 1);
        var underway = new PiecesUnderway(latencyMs: 60);
        int heard = 0;
        void Hear() => Interlocked.Increment(ref heard);
        underway.Add(output, new float[480], Hear);
        output.Read(new float[960], 1);
        Assert.That(Volatile.Read(ref heard), Is.Zero);
        for (int i = 0; i < 200 && Volatile.Read(ref heard) == 0; i++) await Task.Delay(10);
        Assert.That(heard, Is.EqualTo(1));

        underway.Add(output, new float[480], Hear);
        underway.Add(output, new float[480], Hear);
        underway.Lost();
        Assert.That(heard, Is.EqualTo(3), "the output is gone");
        underway.Add(output, new float[480], Hear);
        underway.Forget();
        underway.Lost();
        Assert.That(heard, Is.EqualTo(3), "silenced");
    }

    // MARK: The connection

    /// <summary>A server on this computer in place of OpenRouter.</summary>
    private sealed class Server : IDisposable
    {
        private readonly HttpListener _http;
        private readonly CancellationTokenSource _over = new(TimeSpan.FromSeconds(20));
        public readonly Uri Address;
        public readonly BlockingCollection<string> Got = [];
        public readonly TaskCompletionSource<WebSocketCloseStatus?> Closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? Authorization;

        /// <param name="talk">What it does once somebody is connected. What comes in goes to <see cref="Got"/>.</param>
        /// <param name="why">How our own server says why it refuses.</param>
        public Server(int refuses = 0, Func<WebSocket, CancellationToken, Task>? talk = null, string? why = null)
        {
            (_http, string address) = WritingModel.Open();
            Address = new Uri(address.Replace("http://", "ws://", StringComparison.Ordinal) + "/realtime");
            _ = Task.Run(async () =>
            {
                try
                {
                    var came = await _http.GetContextAsync();
                    Authorization = came.Request.Headers["Authorization"];
                    if (refuses > 0)
                    {
                        came.Response.StatusCode = refuses;
                        if (why is not null) came.Response.Headers[BensonPro.WhyHeader] = why;
                        came.Response.Close();
                        return;
                    }
                    var socket = (await came.AcceptWebSocketAsync(null)).WebSocket;
                    if (talk is not null) await talk(socket, _over.Token);
                    var piece = new byte[1 << 20];
                    while (true)
                    {
                        var got = await socket.ReceiveAsync(piece.AsMemory(), _over.Token);
                        if (got.MessageType == WebSocketMessageType.Close) break;
                        Got.Add(Encoding.UTF8.GetString(piece, 0, got.Count));
                    }
                    Closed.TrySetResult(socket.CloseStatus);
                }
                catch (Exception e) { Closed.TrySetException(e); }
            });
        }

        public void Dispose()
        {
            _over.Cancel();
            _http.Close();
        }
    }

    private static Task Say(WebSocket socket, string text, CancellationToken ct, bool isLast = true) => socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, isLast, ct);

    [Test, CancelAfter(30_000)]
    public async Task ItSendsInOrderAndReadsWhatComesEvenInParts()
    {
        using var server = new Server(talk: static async (socket, ct) =>
        {
            await Say(socket, """{"type":"session.up""", ct, isLast: false);
            await Say(socket, """dated"}""", ct);
            await Say(socket, """{"type":"openrouter.keepalive"}""", ct);
            await Say(socket, """{"type":"input_audio_buffer.speech_started"}""", ct);
        });
        var heard = new BlockingCollection<LiveEvent>();
        var ends = new ConcurrentQueue<LiveEnd>();
        var line = new OpenRouterLine(server.Address, "made-up", heard.Add, ends.Enqueue);
        // What is sent before the connection is there waits for it.
        for (int i = 0; i < 50; i++) line.Send($"message {i}");
        foreach (var expected in new LiveEvent[] { new LiveEvent.Ready(), new LiveEvent.HearsSpeech() })
        {
            Assert.That(heard.TryTake(out var came, 10_000), Is.True);
            Assert.That(came, Is.EqualTo(expected));
        }
        for (int i = 0; i < 50; i++)
        {
            Assert.That(server.Got.TryTake(out string? got, 10_000), Is.True);
            Assert.That(got, Is.EqualTo($"message {i}"));
        }
        Assert.That(server.Authorization, Is.EqualTo("Bearer made-up"));
        line.Close();
        line.Close();
        Assert.That(await server.Closed.Task.WaitAsync(TimeSpan.FromSeconds(10)), Is.EqualTo(WebSocketCloseStatus.NormalClosure));
        line.Send("too late");
        Assert.That(ends, Is.Empty, "Benson closed it");
    }

    [TestCase(401)]
    [TestCase(402)]
    [TestCase(429)]
    [CancelAfter(30_000)]
    public async Task ARefusedConnectionSaysWhy(int status)
    {
        using var server = new Server(refuses: status);
        var end = new TaskCompletionSource<LiveEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = new OpenRouterLine(server.Address, "made-up", static _ => { }, end.SetResult);
        Assert.That(await end.Task.WaitAsync(TimeSpan.FromSeconds(10)), Is.EqualTo(new LiveEnd(OpenRouterLine.Words(status, string.Empty))));
    }

    [Test, CancelAfter(30_000)]
    public async Task ATalkThatTheOtherSideEndsMayGoOnAndNobodyThereIsNoConnection()
    {
        using var server = new Server(talk: static (socket, ct) => socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "budget_exhausted", ct));
        var end = new TaskCompletionSource<LiveEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = new OpenRouterLine(server.Address, "made-up", static _ => { }, end.SetResult);
        Assert.That(await end.Task.WaitAsync(TimeSpan.FromSeconds(10)), Is.EqualTo(new LiveEnd(OpenRouterLine.Words(101, "budget_exhausted"), MayGoOn: true)));

        var (free, address) = WritingModel.Open();
        free.Close();
        var none = new TaskCompletionSource<LiveEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = new OpenRouterLine(new Uri(address.Replace("http://", "ws://", StringComparison.Ordinal)), "made-up", static _ => { }, none.SetResult);
        Assert.That(await none.Task.WaitAsync(TimeSpan.FromSeconds(25)), Is.EqualTo(new LiveEnd(OpenRouterLine.Words(0, string.Empty))));
    }

    // MARK: With Benson Pro

    /// <summary>What is included is never paid for on top, and what is not included never goes through it.</summary>
    [Test]
    public void BensonProIncludesTwoVoicesAndTheOthersNeedAKey()
    {
        static LiveOffer Offer(LiveModel picked, bool isPro = true, bool hasKey = false) => new(isPro, hasKey, picked);
        Assert.That(Offer(LiveModel.LiveOne).Models, Is.EqualTo(new[] { LiveModel.LiveOne, LiveModel.Silent }));
        Assert.That(Offer(LiveModel.LiveOne, hasKey: true).Models, Is.EqualTo(LiveModels.All));
        Assert.That(Offer(LiveModel.LiveOne, isPro: false).IsThere, Is.False);
        foreach (bool hasKey in new[] { true, false }) Assert.That(Offer(LiveModel.LiveOne, hasKey: hasKey).IsIncluded(LiveModel.LiveOne), Is.True);
        Assert.That(Offer(LiveModel.Voxtral, hasKey: true).IsIncluded(LiveModel.Voxtral), Is.False);
        Assert.That(Offer(LiveModel.LiveOne, isPro: false, hasKey: true).IsIncluded(LiveModel.LiveOne), Is.False);

        Assert.That(Offer(LiveModel.Voxtral, hasKey: true).Model, Is.EqualTo(LiveModel.Voxtral));
        foreach (var keepsNothing in new[] { LiveModel.Voxtral, LiveModel.Realtime })
            Assert.That(Offer(keepsNothing).Model, Is.EqualTo(LiveModel.Silent), "nobody is moved to a voice that keeps something");

        Assert.That(Offer(LiveModel.LiveOne).Price(new(661, 3_600)), Is.EqualTo("Included in Benson Pro: 12 of 60 minutes used this month."));
        Assert.That(Offer(LiveModel.LiveOne).Price(), Is.EqualTo("Included in Benson Pro."));
        MacSource.SaysToo("Live/LiveModel.swift", $"\"{Offer(LiveModel.Silent).Price(new(0, 3_600))}\"");
        Assert.That(Offer(LiveModel.Voxtral, hasKey: true).Price(), Does.EndWith("Comes from your OpenRouter credit."));
        Assert.That(Offer(LiveModel.LiveOne).Privacy, Does.Contain("go to Google through Benson Pro and OpenRouter").And.Contain("Google keeps it for up to 55 days"));
        Assert.That(Offer(LiveModel.LiveOne, isPro: false, hasKey: true).Privacy, Does.Not.Contain("Benson Pro"));
    }

    [Test]
    public void TheKeyDecidesWhereItGoes()
    {
        Assert.That(OpenRouterLine.Address(LiveModel.LiveOne, "kv_made.up").AbsoluteUri, Is.EqualTo("wss://api.usebenson.com/v1/live"));
        Assert.That(OpenRouterLine.Address(LiveModel.LiveOne, "sk-or-made-up").Host, Is.EqualTo("openrouter.ai"));

        var secrets = new InMemorySecretStore();
        secrets.Save("kv_made_up", SecretAccount.Pro);
        secrets.Save("sk-or-made-up", SecretAccount.OpenRouter);
        var state = State(secrets);
        state.RefreshSecretStatus();
        state.ProviderChoice = LLMProviderChoice.Pro;
        Assert.That((state.LiveKey(LiveModel.LiveOne), state.LiveKey(LiveModel.Voxtral)), Is.EqualTo(("kv_made_up", "sk-or-made-up")));
        Assert.That(state.LiveDecisionAccess()?.Key, Is.EqualTo("kv_made_up"));
        state.ProviderChoice = LLMProviderChoice.OpenRouter;
        Assert.That((state.LiveKey(LiveModel.LiveOne), state.LiveDecisionAccess()?.Key), Is.EqualTo(("sk-or-made-up", "sk-or-made-up")));
    }

    [Test]
    public void ItSaysWhyItIsOverAndOnlyGoesOnWhereThatHelps()
    {
        foreach (var problem in Enum.GetValues<BensonPro.Problem>())
            foreach (int status in new[] { 101, 401, 402 }) Assert.That(OpenRouterLine.EndInPro(status, BensonPro.Code(problem)), Is.EqualTo(new LiveEnd(BensonPro.Text(problem))));
        foreach (string reason in new[] { "lost", "max_session_duration", "budget_exhausted", "" }) Assert.That(OpenRouterLine.EndInPro(101, reason).MayGoOn, Is.True, reason);
        foreach (int status in new[] { 0, 400, 503 }) Assert.That(OpenRouterLine.EndInPro(status, "busy").MayGoOn, Is.False, status.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (int status in new[] { 0, 101, 400, 401, 402, 503 })
            foreach (string reason in new[] { "", "budget_exhausted", "busy" })
            {
                string said = OpenRouterLine.EndInPro(status, reason).Words;
                Assert.That(said, Does.Not.Contain("OpenRouter").And.Not.Contain("key"));
                MacSource.SaysToo("Live/LiveLine.swift", $"\"{Escaped(said)}\"");
            }
    }

    [Test, CancelAfter(30_000)]
    public async Task OurServersWordForItIsHeardFromARefusalAndFromAnEnd()
    {
        using var refuses = new Server(refuses: 402, why: "no_live");
        using var ends = new Server(talk: static (socket, ct) => socket.CloseOutputAsync((WebSocketCloseStatus)4000, "no_live", ct));
        foreach (var server in new[] { refuses, ends })
        {
            var end = new TaskCompletionSource<LiveEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = new OpenRouterLine(server.Address, "kv_made_up", static _ => { }, end.SetResult);
            Assert.That(await end.Task.WaitAsync(TimeSpan.FromSeconds(10)), Is.EqualTo(new LiveEnd(BensonPro.Text(BensonPro.Problem.NoLive))));
        }
    }

    [Test]
    public void AnIncludedTalkIsNotPaidFor()
    {
        var bill = new LiveBill(LiveModel.LiveOne, isIncluded: true) { Heard = 600, Said = 60 };
        Assert.That(bill.EstimatedNotPaid, Is.Zero);
        Assert.That(bill.Summary, Does.Not.Contain("$"));
        Assert.That(new LiveBill(LiveModel.LiveOne) { Heard = 600 }.EstimatedNotPaid, Is.GreaterThan(0));
    }

    // MARK: Voxtral

    [Test]
    public async Task OnlyTheTextGoesToVoxtralAndOnlyWhereNothingIsKept()
    {
        using var request = VoxtralVoice.Request("It is 204.", "gb_jane_neutral", "made-up");
        Assert.That(request.RequestUri!.AbsoluteUri, Is.EqualTo("https://openrouter.ai/api/v1/audio/speech"));
        string text = await request.Content!.ReadAsStringAsync();
        var body = Object(text).AsObject();
        Assert.That(body.Select(static p => p.Key), Is.EquivalentTo(new[] { "model", "input", "voice", "response_format", "provider" }));
        Assert.That((body["input"]!.GetValue<string>(), body["response_format"]!.GetValue<string>()), Is.EqualTo(("It is 204.", "pcm")));
        Assert.That((body["provider"]!["zdr"]!.GetValue<bool>(), body["provider"]!["data_collection"]!.GetValue<string>()), Is.EqualTo((true, "deny")));
        Assert.That(text, Does.Not.Contain("made-up"));
    }

    private sealed class Speech(byte[] sound, int status = 200) : HttpMessageHandler
    {
        public int Asked;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Asked);
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent(sound) });
        }
    }

    private static async Task<short[]> All(VoxtralSound sound)
    {
        var all = new List<short>();
        await foreach (short[] piece in sound.Pieces.ReadAllAsync()) all.AddRange(piece);
        return [.. all];
    }

    /// <summary>Without a key, or when it is refused, it says so at once, and the computer's own voice speaks.</summary>
    [Test]
    public async Task VoxtralWithoutAKeyOrWithoutCreditGivesNoSound()
    {
        var unasked = new Speech(new byte[9_600]);
        Assert.That(await All(new VoxtralVoice(State(), new HttpClient(unasked)).Render("Hello.", DarianVoiceChoice.Oliver)), Is.Empty);
        Assert.That(unasked.Asked, Is.Zero);
        var secrets = new InMemorySecretStore();
        secrets.Save("made-up", SecretAccount.OpenRouter);
        var state = State(secrets);
        double spent = state.TodaySpendUsd;
        Assert.That(await All(new VoxtralVoice(state, new HttpClient(new Speech([], 402))).Render("Hello.", DarianVoiceChoice.Oliver)), Is.Empty);
        Assert.That(state.TodaySpendUsd, Is.EqualTo(spent));
    }

    [Test]
    public async Task ASentenceIsMadeOnceAndPaidForOnce()
    {
        var secrets = new InMemorySecretStore();
        secrets.Save("made-up", SecretAccount.OpenRouter);
        var state = State(secrets);
        double spent = state.TodaySpendUsd;
        short[] said = [.. Enumerable.Repeat((short)0, 6_000), .. Enumerable.Repeat((short)4_000, 12_001)];
        var speech = new Speech(MemoryMarshal.AsBytes(said.AsSpan()).ToArray());
        var voxtral = new VoxtralVoice(state, new HttpClient(speech));
        voxtral.GetReady("It is open.", DarianVoiceChoice.Jane);
        voxtral.GetReady("It is open.", DarianVoiceChoice.Jane);
        short[] heard = await All(voxtral.Render("It is open.", DarianVoiceChoice.Jane));
        Assert.That(heard.Count(static s => s == 4_000), Is.EqualTo(12_001), "all of it");
        Assert.That(heard, Has.Length.LessThanOrEqualTo(12_001 + 960), "without the silence before");
        Assert.That(speech.Asked, Is.EqualTo(1));
        Assert.That(state.TodaySpendUsd - spent, Is.EqualTo("It is open.".Length * VoxtralVoice.UsdPerCharacter).Within(1e-9));
        Assert.That(string.Join('\n', state.GetRecentLog()), Does.Not.Contain("It is open"));

        // Over the daily limit nothing more is bought.
        state.DailySpendLimitUsd = 1;
        state.RecordUsage(0, 0, 0, 2, "OpenRouter");
        Assert.That(await All(voxtral.Render("And now?", DarianVoiceChoice.Jane)), Is.Empty);
        Assert.That(speech.Asked, Is.EqualTo(1));
    }

    [Test]
    public void TheSilenceBeforeASentenceIsLeftOut()
    {
        var quiet = new LeadingQuiet();
        Assert.That(quiet.Without([.. Enumerable.Repeat((short)20, 2_400)]), Is.Empty);
        Assert.That(quiet.Without([.. Enumerable.Repeat((short)0, 2_000), .. Enumerable.Repeat((short)4_000, 400)]), Has.Length.EqualTo(400 + 960), "40 ms before it stay");
        Assert.That(quiet.Without([0, 0, 0]), Has.Length.EqualTo(3), "a pause in it is a pause");
        Assert.That(new LeadingQuiet().Without([5_000, 5_000]), Has.Length.EqualTo(2));
        Assert.That(new LeadingQuiet().Without([short.MinValue]), Has.Length.EqualTo(1));
    }

    /// <summary>They come with a key. A voice that was chosen stays in the list when the key is gone.</summary>
    [Test]
    public void TheVoicesByMistralComeWithAKey()
    {
        DarianVoiceChoice[] theirs = [DarianVoiceChoice.Oliver, DarianVoiceChoice.Jane, DarianVoiceChoice.Paul];
        Assert.That(CoreEnumExtensions.VoicesOffered(hasOpenRouterKey: true), Is.SupersetOf(theirs));
        Assert.That(CoreEnumExtensions.VoicesOffered(hasOpenRouterKey: false).Intersect(theirs), Is.Empty);
        Assert.That(CoreEnumExtensions.VoicesOffered(hasOpenRouterKey: false, DarianVoiceChoice.Paul).Intersect(theirs), Is.EqualTo(new[] { DarianVoiceChoice.Paul }));
        string mac = MacSource.Read("Audio/VoxtralVoice.swift") + MacSource.Read("App/AppState.swift");
        foreach (var voice in theirs)
        {
            Assert.That(voice.IsVoxtral(), Is.True);
            Assert.That(voice.NearestVoxtral(), Is.EqualTo(voice));
            Assert.That(voice.VoxtralName(), Is.Not.Null.And.Not.Empty);
        }
        Assert.That(DarianVoiceChoice.Heart.NearestVoxtral().IsVoxtral(), Is.True);
        Assert.That(mac, Does.Contain(VoxtralVoice.Model));
    }

    // MARK: The question whether something is to be done

    [Test]
    public void WhatIsAskedAboutEverythingThatIsSaid()
    {
        var body = Object(JevClient.BuildLiveRequestJson("yes please", "find a hotel", "Shall I look for one with a pool?", "Benson", "Browser", viaOpenRouter: true));
        Assert.That(body["questions"]!.AsObject().Select(static p => p.Key), Is.EqualTo(new[] { "needs_doing", "wants_words", "is_over" }));
        Assert.That(body["provider"]!.ToJsonString(), Is.EqualTo("{\"data_collection\":\"deny\",\"zdr\":true}"));
        Assert.That(body["state"]!.GetValue<string>(), Is.EqualTo(
            $"Assistant name: Benson\nActive {HostPlatform.OsName} app: Browser\nWhat the speaker asked the assistant just before: find a hotel\nWhat the assistant said last: Shall I look for one with a pool?\nTranscript: yes please"));
        var own = Object(JevClient.BuildLiveRequestJson("hello", null, null, "Benson", "Browser", viaOpenRouter: false));
        Assert.That(own["provider"], Is.Null);
        Assert.That(own["state"]!.GetValue<string>(), Is.EqualTo($"Assistant name: Benson\nActive {HostPlatform.OsName} app: Browser\nTranscript: hello"));
        foreach (var question in JevClient.LiveQuestions()) MacSource.SaysToo("Brain/JevClient.swift", $"\"{question.Value!["instructions"]!.GetValue<string>()}\"");
    }

    private sealed class Answers(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }

    /// <summary>To end it a little more certainty is needed, and no answer to that is a no.</summary>
    [TestCase(""","is_over":{"noul":0.56}""", true)]
    [TestCase(""","is_over":{"noul":0.54}""", false)]
    [TestCase("", false)]
    public async Task WhatTheAnswersMean(string isOver, bool ends)
    {
        string json = $$$"""{"answers":{"needs_doing":{"noul":0.49},"wants_words":{"noul":0.5}{{{isOver}}}},"usage":{"input_tokens":500}}""";
        var answer = await new JevClient(new HttpClient(new Answers(json))).DecideLiveAsync("bye", null, null, "Benson", "Browser", JevAccess.OpenRouter("made-up"));
        Assert.That(answer, Is.Not.Null);
        Assert.That(JarvisOrchestrator.Decided(answer!), Is.EqualTo(new LiveDecision(NeedsDoing: false, WantsWords: true, IsOver: ends)));
    }

    // MARK: What comes of it

    [Test]
    public void OnlyShortPlainOrdersBeginAtOnce()
    {
        using var desk = new LoopTests.Desk(static _ => []);
        foreach (string said in new[] { "open Calendar", "scroll down", "close tab", "go back", "Benson, open Notes", "volume up" })
            Assert.That(desk.Brain.StartsAtOnce(said), Is.True, said);
        foreach (string said in new[]
        {
            "what time is it", "what's the date", "copy", "repeat that", "is Calendar open?", "I think we should open a shop one day", "how do I open a shop",
            "open my mail and find the one from the bank", "tell me the time", "leave it", "yes", ""
        }) Assert.That(desk.Brain.StartsAtOnce(said), Is.False, said);
    }

    private const string Risky = """{"actions":[{"op":"type_text","text":"make release"},{"op":"key","key":"return"}],"more_steps":false}""";

    private static LoopTests.Desk Terminal()
    {
        var desk = new LoopTests.Desk(static _ => [new(0, Risky)]);
        desk.App.AppName = "Windows Terminal";
        return desk;
    }

    /// <summary>What only the live model has understood is a plan from outside: nothing in it was asked for, so the card asks.</summary>
    [Test, CancelAfter(60_000)]
    public async Task TheLiveModelsWordsGiveNoYesAndTheUsersOwnCountLikeWithoutLive()
    {
        using var notTheirs = Terminal();
        await notTheirs.Brain.CarryOutForLive(new LiveWish("run make release", IsOwn: false));
        Assert.That(notTheirs.Questions, Is.Not.Empty);
        Assert.That(notTheirs.Input.Keys, Does.Not.Contain("return"), "nobody said yes");

        using var usual = Terminal();
        await usual.Do("run make release");
        using var theirs = Terminal();
        var outcome = await theirs.Brain.CarryOutForLive(new LiveWish("run make release"));
        Assert.That(theirs.Questions, Is.EqualTo(usual.Questions));
        Assert.That(theirs.Input.Keys, Is.EqualTo(usual.Input.Keys));
        Assert.That(outcome.IsDone, Is.True);
    }

    /// <summary>Both were asked about on the Mac when they were taken for the live model's own ideas.</summary>
    [TestCase("""{"op":"schedule","label":"Timer","then_command":"say {text: 'Your one-hour timer is up.'}","delay_s":3600}""", "Set a timer for one hour")]
    [TestCase("""{"op":"open_url","url":"https://www.wikipedia.org"}""", "Open Wikipedia")]
    public void ASimpleWishInTheUsersOwnWordsNeedsNoYes(string step, string said)
    {
        var action = System.Text.Json.JsonSerializer.Deserialize<ActionStep>(step)!;
        SafetyRisk? Risk(string words) => SafetyGate.EvaluateRisk(action, "Browser", webTainted: true,
            allowedWebHosts: BrowserUrlHelpers.ExtractHosts(words).Union(RequestedSitePolicy.SpokenNames(words)).ToHashSet(), outbound: new SafetyOutboundContext(UserCommand: words));
        Assert.That(Risk(said), Is.Null);
        Assert.That(Risk(string.Empty), Is.Not.Null, "nobody asked for it");
    }

    private sealed class Line : ILiveLine
    {
        public readonly ConcurrentQueue<string> Sent = new();
        public void Send(string message) => Sent.Enqueue(message);
        public void Close() { }
    }

    private sealed class NoVoice : ILiveVoice
    {
        public Action<bool> OnTurn { get; set; } = static _ => { };
        public void Play(byte[] samples) { }
        public void AnswerEnded() { }
        public void Hush() { }
        public void Close() { }
    }

    /// <summary>All the way: what the ear has heard is decided about, done by Benson itself, and the live model is told.</summary>
    [Test, CancelAfter(60_000)]
    public async Task WhatIsSaidInLiveIsDoneByBensonAndTold()
    {
        using var desk = new LoopTests.Desk(static _ => [new(0, """{"actions":[{"op":"press","target":"Save"}],"more_steps":false}""")]);
        desk.App.Set(ScriptedApp.Button("Save", 100, 100));
        (desk.State.HasOpenRouterKey, desk.State.UsesLive, desk.State.IsWakeListeningEnabled) = (true, true, true);
        var line = new Line();
        Action<LiveEvent>? tells = null;
        var live = desk.Brain.Live;
        live.Connect = (_, hears, _) =>
        {
            tells = hears;
            return line;
        };
        live.MakeVoice = static _ => new NoVoice();
        live.Decide = static (said, _, _) => Task.FromResult<LiveDecision?>(new(said.Contains("save"), said.Contains('?')));
        Assert.That(desk.Brain.LeavesToLive("save the letter please"), Is.False, "Live is not on");
        Assert.That(await live.BeginAsync(), Is.Null);
        tells!(new LiveEvent.Ready());
        Assert.That(desk.Brain.LeavesToLive("what a lovely letter"), Is.True);
        await live.SettleAsync();
        Assert.That(desk.Brain.HasRunningTask, Is.False, "only talk");

        Assert.That(desk.Brain.LeavesToLive("save the letter please"), Is.True);
        await desk.Until(() => desk.App.Pressed.Contains("Save"));
        await desk.Until(() => line.Sent.Any(static m => m.Contains("save the letter please") && m.Contains("conversation.item.create")));
        await desk.Until(() => desk.State.Live?.IsWorking == false);
        Assert.That(desk.Questions, Is.Empty);

        // "Live mode off" needs no decision, and going to sleep ends it as well.
        Assert.That(desk.Brain.LeavesToLive("go to sleep"), Is.False);
        desk.Brain.SleepListening();
        await live.SettleAsync();
        Assert.That(live.IsOn, Is.False);
    }

    [Test]
    public async Task WhenTheyWantItToEndBensonSleepsAsWell()
    {
        using var desk = new LoopTests.Desk(static _ => []);
        (desk.State.HasOpenRouterKey, desk.State.UsesLive, desk.State.IsWakeListeningEnabled, desk.State.LiveModel) = (true, true, true, LiveModel.Silent);
        var live = desk.Brain.Live;
        live.Decide = static (_, _, _) => Task.FromResult<LiveDecision?>(new(NeedsDoing: false, WantsWords: false, IsOver: true));
        Assert.That(await live.BeginAsync(), Is.Null);
        Assert.That(desk.State.IsSessionAwake, Is.True);
        Assert.That(desk.Brain.LeavesToLive("me uh sleep"), Is.True);
        await desk.Until(() => !live.IsOn && !desk.State.IsSessionAwake);
        Assert.That((live.IsOn, desk.State.IsSessionAwake, desk.Brain.HasRunningTask), Is.EqualTo((false, false, false)));
    }

    /// <summary>No name is needed in Live, and what the ear hears is no command before it is decided about.</summary>
    [Test, CancelAfter(60_000)]
    public async Task TheEarGivesEverythingToLiveWhileItIsOn()
    {
        using var rig = new CommandJoiningTests.Rig(_folder, static _ => """{"actions":[],"done":true}""");
        rig.Voice.GetReadyWith(rig.Brain);
        var commands = new ConcurrentQueue<string>();
        rig.Voice.CommandCommitted += (command, _) => commands.Enqueue(command);
        (rig.State.HasOpenRouterKey, rig.State.UsesLive, rig.State.IsWakeListeningEnabled) = (true, true, true);
        var live = rig.Brain.Live;
        live.Connect = static (_, _, _) => new Line();
        live.MakeVoice = static _ => new NoVoice();
        var asked = new ConcurrentQueue<string>();
        live.Decide = (said, _, _) =>
        {
            asked.Enqueue(said);
            return Task.FromResult<LiveDecision?>(new(false, false));
        };
        rig.State.IsSessionAwake = false;
        rig.Voice.HandleTranscriptForTest("the weather is lovely over there", isFinal: true);
        Assert.That(await live.BeginAsync(), Is.Null);
        rig.Voice.HandleTranscriptForTest("the weather is lovely today", isFinal: true);
        for (int i = 0; i < 400 && asked.IsEmpty; i++) await Task.Delay(10);
        Assert.That(asked, Is.EqualTo(new[] { "the weather is lovely today" }));
        Assert.That((commands.Count, rig.Model.Turns), Is.EqualTo((0, 0)));
        live.End();
        await live.SettleAsync();
        Assert.That(rig.State.Live, Is.Null);
    }

    [Test]
    public async Task NotesAndLiveDoNotRunAtTheSameTime()
    {
        using var desk = new LoopTests.Desk(static _ => []);
        (desk.State.HasOpenRouterKey, desk.State.UsesLive, desk.State.IsWakeListeningEnabled) = (true, true, true);
        desk.Brain.Live.Connect = static (_, _, _) => new Line();
        desk.Brain.Live.MakeVoice = static _ => new NoVoice();
        desk.State.Notes = new(false);
        Assert.That(await desk.Brain.Live.BeginAsync(), Does.Contain("taking notes"));
        desk.State.Notes = null;
        Assert.That(await desk.Brain.Live.BeginAsync(), Is.Null);
        desk.Brain.HandleUserCommand("take notes");
        await desk.Until(() => desk.State.ReplyText is not null);
        Assert.That(desk.State.Notes, Is.Null);
        Assert.That(desk.Brain.Live.IsOn, Is.True);
        desk.Brain.Live.End();
        await desk.Brain.Live.SettleAsync();
    }

    // MARK: Where it is found

    [Test]
    public void TheMenuOffersItOnlyWhenItIsSwitchedOnAndThereIsAKey()
    {
        var state = State();
        state.UsesLive = true;
        Assert.That(LiveText.InMenu(state), Is.Null);
        state.HasOpenRouterKey = true;
        Assert.That(LiveText.InMenu(state), Is.EqualTo("Start Live"));
        Assert.That(LiveText.MenuHelp(state), Does.Contain("1 cent a minute").And.Contain("OpenRouter credit"));
        state.Live = new LiveSign();
        Assert.That(LiveText.InMenu(state), Is.EqualTo("End Live"));
        state.UsesLive = false;
        Assert.That(LiveText.InMenu(state), Is.Null);
    }

    [Test]
    public void TheBarSaysWhatIsGoingOn()
    {
        Assert.That(new LiveSign().Text(false, string.Empty), Is.EqualTo("Connecting\u2026"));
        Assert.That(new LiveSign(LivePhase.Listening).Text(false, string.Empty), Is.EqualTo("Live, listening"));
        Assert.That(new LiveSign(LivePhase.Speaking).Text(false, string.Empty), Is.EqualTo("Live, talking"));
        Assert.That(new LiveSign(LivePhase.Listening).Text(true, string.Empty), Is.EqualTo("Live, muted"));
        Assert.That(new LiveSign(LivePhase.Listening, IsWorking: true).Text(false, "Opening Calendar"), Is.EqualTo("Opening Calendar"));
    }
}
