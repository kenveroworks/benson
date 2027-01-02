using System.Net;
using System.Runtime.InteropServices;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Linux.Platform.Audio;
using NUnit.Framework;

namespace Benson.Linux.Tests;

/// <summary>Benson says a reply sentence by sentence, also while it is still being written, and hears nothing only while it speaks. No voice and no speakers are needed.</summary>
[TestFixture]
public sealed class ReplyVoiceTests
{
    private const string Whole = "Your train leaves at ten. It is on platform four. The next one is at eleven.";

    private sealed class Stage : IReplyListener, IDisposable
    {
        private readonly List<string> _story = [];
        private readonly List<string> _made = [];
        public readonly ManualResetEventSlim GoesOn = new(true);
        public readonly LinuxTtsPlayer Voice;
        public bool IsClosed;
        public string? CannotSay;

        public Stage()
        {
            Voice = new LinuxTtsPlayer
            {
                Listener = this,
                Stage = (
                    sentence =>
                    {
                        lock (_made) _made.Add(sentence);
                        return Task.FromResult(sentence == CannotSay ? null : sentence.Select(c => (short)c).ToArray());
                    },
                    (sound, isOver) =>
                    {
                        Tell(new string(sound.Select(s => (char)s).ToArray()) + (IsClosed ? string.Empty : " (heard by itself)"));
                        while (!GoesOn.Wait(5)) if (isOver()) return false;
                        return !isOver();
                    })
            };
        }

        public string Story { get { lock (_story) return string.Join(" | ", _story); } }
        public string Made { get { lock (_made) return string.Join(" | ", _made); } }
        private void Tell(string what) { lock (_story) _story.Add(what); }
        public void Clear() { lock (_story) _story.Clear(); }

        public void Close(bool closed)
        {
            IsClosed = closed;
            Tell(closed ? "closed" : "open");
        }

        public void Grows(string text) => Voice.SpeakStreamingSnapshot(text, DarianVoiceChoice.Heart, Close);
        public void Ends(string text) => Voice.FinishStreamingReply(text, DarianVoiceChoice.Heart, Close);

        public void Tells(string story)
        {
            for (int i = 0; i < 400 && Story != story; i++) Thread.Sleep(10);
            Assert.That(Story, Is.EqualTo(story));
        }

        void IReplyListener.Speaking(string sentence) { }
        void IReplyListener.OutputOpened() { }
        void IReplyListener.Played(ReadOnlySpan<float> samples, double seconds) { }
        void IReplyListener.Ended(double seconds) { }
        public void Dispose() => Voice.Dispose();
    }

    [Test]
    public void ItSpeaksWhileTheRestIsBeingWritten()
    {
        using var stage = new Stage();
        stage.GoesOn.Reset();
        stage.Grows("Your train leaves at ten.");
        Assert.That(stage.Voice.IsSpeaking, Is.False, "it may still go on");
        stage.Grows("Your train leaves at ten. It");
        stage.Tells("closed | Your train leaves at ten.");
        Assert.That(stage.Voice.IsSpeaking, Is.True);
        stage.Grows(Whole[..60]);
        for (int i = 0; i < 200 && !stage.Made.Contains("platform"); i++) Thread.Sleep(10);
        Assert.That(stage.Made, Is.EqualTo("Your train leaves at ten. | It is on platform four."), "the next one is made while the first is heard");
        stage.Ends(Whole);
        stage.GoesOn.Set();
        stage.Tells("closed | Your train leaves at ten. | It is on platform four. | The next one is at eleven. | open");
        Assert.That(stage.Voice.IsSpeaking, Is.False);
    }

    [Test]
    public void ItListensWhileItWaitsForMoreWords()
    {
        using var stage = new Stage();
        stage.Grows("Your train leaves at ten. It");
        stage.Tells("closed | Your train leaves at ten. | open");
        stage.Clear();
        stage.Grows(Whole[..60]);
        stage.Tells("closed | It is on platform four. | open");
        stage.Clear();
        stage.Ends("Your train leaves at ten. It is on platform four.");
        Thread.Sleep(100);
        Assert.That(stage.Story, Is.Empty, "all of it was said");
        stage.Ends(Whole);
        stage.Tells("closed | Your train leaves at ten. | It is on platform four. | The next one is at eleven. | open");
    }

    [Test]
    public void WhoSpeaksOverItSilencesTheWholeReply()
    {
        using var stage = new Stage();
        stage.GoesOn.Reset();
        stage.Grows("Your train leaves at ten. It");
        stage.Tells("closed | Your train leaves at ten.");
        stage.Voice.GiveWay();
        Assert.That(stage.Voice.IsSpeaking, Is.False);
        stage.Grows(Whole[..60]);
        stage.Ends(Whole);
        Thread.Sleep(100);
        Assert.That(stage.Story, Is.EqualTo("closed | Your train leaves at ten."), "the microphone waits until it is clear what they want");
        stage.Voice.ReopenMicrophone();
        stage.Tells("closed | Your train leaves at ten. | open");
        stage.Clear();
        stage.GoesOn.Set();
        stage.Grows("Your bus leaves at nine. It");
        stage.Tells("closed | Your bus leaves at nine. | open");
    }

    private sealed class Mistral(Func<int> status) : HttpMessageHandler
    {
        public int Asked;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Asked);
            short[] sound = [.. Enumerable.Repeat((short)4_000, 7_000)];
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status()) { Content = new ByteArrayContent(MemoryMarshal.AsBytes(sound.AsSpan()).ToArray()) });
        }
    }

    /// <summary>Voxtral's sentences come in pieces, each is asked for once, and the microphone is closed from the first to the last.</summary>
    [Test]
    public void VoxtralSpeaksASentenceAsItComesIn()
    {
        string folder = Directory.CreateTempSubdirectory("benson-voxtral-").FullName;
        try
        {
            var secrets = new InMemorySecretStore();
            secrets.Save("made-up", SecretAccount.OpenRouter);
            var state = new AppState(secrets, false, Path.Combine(folder, "settings.json"), Path.Combine(folder, "events.log"));
            var mistral = new Mistral(() => 200);
            List<string> story = [];
            void Tell(string what) { lock (story) story.Add(what); }
            string[] Story() { lock (story) return [.. story]; }
            int heard = 0;
            using var voice = new LinuxTtsPlayer
            {
                Voxtral = new VoxtralVoice(state, new HttpClient(mistral)),
                Stage = (static _ => Task.FromResult<short[]?>(null), (piece, isOver) =>
                {
                    Interlocked.Add(ref heard, piece.Length);
                    return !isOver();
                })
            };
            voice.Speak(Whole, DarianVoiceChoice.Jane, closed => Tell(closed ? "closed" : "open"));
            for (int i = 0; i < 400 && !Story().Contains("open"); i++) Thread.Sleep(10);
            Assert.That(Story(), Is.EqualTo(new[] { "closed", "open" }));
            Assert.That(heard, Is.EqualTo(mistral.Asked * 7_000), "nothing is lost and nothing is heard twice");
            Assert.That(mistral.Asked, Is.InRange(1, 3));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Test]
    public void StopEndsItAndTheNextReplyIsSaid()
    {
        using var stage = new Stage();
        stage.GoesOn.Reset();
        stage.Voice.Speak(Whole, DarianVoiceChoice.Heart, stage.Close);
        stage.Tells("closed | Your train leaves at ten.");
        stage.Voice.Stop();
        stage.Tells("closed | Your train leaves at ten. | open");
        stage.Voice.Stop();
        stage.GoesOn.Set();
        stage.Clear();
        stage.Voice.Speak("It is on platform four.", DarianVoiceChoice.Heart, stage.Close);
        stage.Tells("closed | It is on platform four. | open");
        stage.Clear();
        stage.Grows("Your train leaves");
        stage.Voice.EndStreamingReplySilently();
        stage.Voice.Speak("...", DarianVoiceChoice.Off, stage.Close);
        Thread.Sleep(100);
        Assert.That(stage.Story, Is.Empty);
    }

    [Test]
    public void ASentenceItCannotSayDoesNotEndTheReply()
    {
        using var stage = new Stage { CannotSay = "It is on platform four." };
        stage.Voice.Speak(Whole, DarianVoiceChoice.Heart, stage.Close);
        stage.Tells("closed | Your train leaves at ten. | The next one is at eleven. | open");
    }

    /// <summary>The words come in while other sentences end.</summary>
    [Test]
    public void ItNeverHearsItself()
    {
        for (int round = 0; round < 60; round++)
        {
            using var stage = new Stage();
            string soFar = string.Empty;
            for (int n = 0; n < 12; n++)
            {
                soFar += $"This is sentence number {n}. ";
                stage.Grows(soFar + "And");
                Thread.SpinWait(round * 700);
            }
            stage.Ends(soFar);
            for (int i = 0; i < 400 && (stage.Voice.IsSpeaking || stage.IsClosed); i++) Thread.Sleep(5);
            Assert.That(stage.IsClosed, Is.False);
            string[] all = stage.Story.Split(" | ");
            Assert.That(all.Where(s => s.StartsWith("This", StringComparison.Ordinal)), Is.EqualTo(Enumerable.Range(0, 12).Select(n => $"This is sentence number {n}.")));
        }
    }
}
