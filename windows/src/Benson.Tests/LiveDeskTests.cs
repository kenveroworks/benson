using System.Text.Json.Nodes;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Live;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Live: the user and a model talk like on the phone. Nothing here connects to anything, plays or records. As LiveTests on the Mac.</summary>
[TestFixture]
public sealed class LiveDeskTests
{
    private sealed class Line : ILiveLine
    {
        private readonly List<string> _sent = [];
        public volatile bool IsClosed;
        public void Send(string message) { lock (_sent) _sent.Add(message); }
        public void Close() => IsClosed = true;
        public List<string> Sent { get { lock (_sent) return [.. _sent]; } }
        public void Forget() { lock (_sent) _sent.Clear(); }
        public List<string> OfType(string type) => Sent.FindAll(m => m.Contains($"\"type\":\"{type}\"", StringComparison.Ordinal));
    }

    private sealed class Voice : ILiveVoice
    {
        public Action<bool> OnTurn { get; set; } = static _ => { };
        public volatile int Played, Hushed;
        public volatile bool IsClosed;

        public void Play(byte[] samples)
        {
            if (Played == 0) OnTurn(true);
            Played += samples.Length;
        }

        public void AnswerEnded() { if (Played > 0) Stops(); }

        public void Hush()
        {
            Hushed++;
            if (Played > 0) Stops();
        }

        public void Close() => IsClosed = true;

        private void Stops()
        {
            Played = 0;
            OnTurn(false);
        }
    }

    private static readonly LiveDecision Order = new(NeedsDoing: true, WantsWords: false), Talk = new(NeedsDoing: false, WantsWords: true);
    private static readonly LiveDecision Both = new(NeedsDoing: true, WantsWords: true), Nothing = new(NeedsDoing: false, WantsWords: false);
    private const string Sky = "what's on my screen";

    private sealed class Desk : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("benson-live-").FullName;
        public readonly AppState State;
        public readonly LiveDesk Live;
        public readonly Voice Voice = new();
        public volatile Line Line = new();
        public volatile Action<LiveEvent>? Tells;
        public volatile Action<LiveEnd>? Ends;
        public volatile Action<float[], double>? Microphone;
        public volatile bool IsBusy, HasActed, IsHearing, IsHeardWhole, OnlyKnownVoice, Knows = true;
        public double Now = 1_000;
        public readonly List<bool> Speaks = [];
        public readonly List<string> Remembered = [], Corrections = [];
        /// <summary>Everything that Benson was given to do.</summary>
        public readonly List<LiveWish> Wishes = [];
        /// <summary>What the small model says about what was said, and what it was asked.</summary>
        public readonly Dictionary<string, LiveDecision> Decisions = [];
        public readonly List<(string Said, string? Before, string? Reply)> Asked = [];
        public readonly HashSet<string> AtOnce = [];
        public volatile int WentOn, Slept;
        private volatile TaskCompletionSource<LiveOutcome>? _finish;

        public readonly InMemorySecretStore Secrets = new();

        public Desk(LiveModel model = LiveModels.Standard)
        {
            State = new AppState(Secrets, earlybirdAvailable: false, settingsPath: Path.Combine(_folder, "settings.json"), eventsLogPath: Path.Combine(_folder, "events.log"))
            {
                IsWakeListeningEnabled = true, WakeWord = "Benson", DailySpendLimitUsd = 0, HasOpenRouterKey = true, UsesLive = true, LiveModel = model
            };
            Live = new LiveDesk(State)
            {
                Connect = (_, tells, ends) =>
                {
                    if (Tells is not null) Line = new();
                    (Tells, Ends) = (tells, ends);
                    return Line;
                },
                MakeVoice = _ => Voice,
                HearMicrophone = hears =>
                {
                    Microphone = hears;
                    return () => Microphone = null;
                },
                CarryOut = wish =>
                {
                    Wishes.Add(wish);
                    IsBusy = true;
                    _finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    return _finish.Task;
                },
                Correct = Corrections.Add,
                StartsAtOnce = AtOnce.Contains,
                IsHearing = () => IsHearing,
                OnlyKnownVoice = () => OnlyKnownVoice,
                IsBusy = () => IsBusy,
                Decide = (said, before, reply) =>
                {
                    Asked.Add((said, before, reply));
                    return Task.FromResult(!Knows ? null : Decisions.GetValueOrDefault(said, Talk));
                },
                GoOnWorking = () => WentOn++,
                HasActed = () => HasActed,
                Sleep = () => Slept++,
                HasEcho = static () => false,
                Speaks = isSpeaking =>
                {
                    Speaks.Add(isSpeaking);
                    return !isSpeaking && IsHeardWhole;
                },
                Remember = (_, did) => Remembered.Add(did),
                Uptime = () => Volatile.Read(ref Now)
            };
            State.LiveTells = Live.Tells;
        }

        public string[] Tasks => [.. Wishes.Select(static w => w.Words)];

        public async Task Begin()
        {
            Assert.That(await Live.BeginAsync(), Is.Null);
            await Live.SettleAsync();
        }

        public async Task BeginReady()
        {
            await Begin();
            await Tell(new LiveEvent.Ready());
        }

        public async Task Tell(LiveEvent told)
        {
            Tells!(told);
            await Live.SettleAsync();
        }

        public Task Sound(int bytes = 9_600) => Tell(new LiveEvent.Sound(new byte[bytes]));
        public Task AnswerEnds() => Tell(new LiveEvent.AnswerEnded());

        /// <summary>Benson's own ear has it.</summary>
        public async Task Hears(string words, LiveDecision? decision = null, bool isScrolled = false)
        {
            if (decision is not null) Decisions[words] = decision;
            Live.HeardToo(words, isScrolled: isScrolled);
            await Live.SettleAsync();
        }

        public async Task Done(bool isDone = true)
        {
            await Until(() => _finish is not null);
            var finish = _finish!;
            (_finish, IsBusy) = (null, false);
            finish.SetResult(new(isDone, HasActed));
            await finish.Task;
            await Task.Delay(30);
            await Live.SettleAsync();
        }

        public async Task Pass(double seconds)
        {
            Volatile.Write(ref Now, Now + seconds);
            await Live.SettleAsync();
        }

        public async Task Check()
        {
            Live.Check();
            await Live.SettleAsync();
        }

        public bool IsDoing => _finish is not null;
        /// <summary>The live model knows of it.</summary>
        public bool Told(string words) => Line.OfType("message").Exists(m => m.Contains(words, StringComparison.Ordinal));
        public int Answers => Line.OfType("response.create").Count;
        public LivePhase? Phase => State.Live?.Phase;

        public async Task Until(Func<bool> isSo)
        {
            for (int i = 0; i < 500 && !isSo(); i++) await Task.Delay(10);
            await Live.SettleAsync();
        }

        public void Dispose()
        {
            Live.End();
            Live.SettleAsync().GetAwaiter().GetResult();
            try { Directory.Delete(_folder, true); } catch (IOException) { }
        }
    }

    [TearDown]
    public void NoQuestionIsLeftOpen() => ShortAnswerWindow.Close();

    // MARK: What it stops for

    /// <summary>It stopped for a sound of the computer's own, while nothing but silence went to it.</summary>
    [Test]
    public async Task ItSaysTheRestWhenItStoppedForNobody()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Hears(Sky, Talk);
        await d.Tell(new LiveEvent.Heard(Sky));
        await d.Sound(48_000);
        Assert.That(d.Phase, Is.EqualTo(LivePhase.Speaking));
        async Task Hears(float level, double seconds)
        {
            int before = d.Line.OfType("input_audio_buffer.append").Count;
            d.Microphone!(Enumerable.Repeat(level, 32_000).ToArray(), seconds);
            await d.Until(() => d.Line.OfType("input_audio_buffer.append").Count > before);
        }
        await Hears(0, 60);
        int hushed = d.Voice.Hushed;
        await d.Tell(new LiveEvent.HearsSpeech());
        Assert.That((d.Phase, d.Voice.Hushed), Is.EqualTo(((LivePhase?)LivePhase.Speaking, hushed)));
        await Hears(0.1f, 62);
        await d.Tell(new LiveEvent.HearsSpeech());
        Assert.That(d.Phase, Is.EqualTo(LivePhase.Listening), "somebody did speak");
    }

    [Test]
    public async Task ATalkFromBeginningToEnd()
    {
        using var d = new Desk();
        double spent = d.State.TodaySpendUsd;
        await d.Begin();
        Assert.That(d.Phase, Is.EqualTo(LivePhase.Connecting));
        Assert.That(d.Line.OfType("session.update"), Has.Count.EqualTo(1));

        // What is said before the connection is there is not lost.
        d.Microphone!(Enumerable.Repeat(0.1f, 3_200).ToArray(), 50);
        await Task.Delay(200);
        Assert.That(d.Line.OfType("input_audio_buffer.append"), Is.Empty);
        await d.Tell(new LiveEvent.Ready());
        Assert.That(d.Phase, Is.EqualTo(LivePhase.Listening));
        Assert.That(d.Line.OfType("input_audio_buffer.append"), Is.Not.Empty);

        await d.Hears(Sky, Talk);
        await d.Tell(new LiveEvent.Heard(Sky));
        await d.Sound(48_000);
        Assert.That(d.Phase, Is.EqualTo(LivePhase.Speaking));
        await d.Tell(new LiveEvent.HearsSpeech());
        Assert.That(d.Phase, Is.EqualTo(LivePhase.Listening), "it stops for the user");
        Assert.That(d.Speaks, Is.EqualTo(new[] { true, false }));

        await d.Tell(new LiveEvent.Costs(0.02));
        Assert.That(d.State.TodaySpendUsd - spent, Is.EqualTo(0.02).Within(1e-9));

        await d.Hears("Benson, live mode off");
        Assert.That(d.Live.IsOn, Is.False);
        Assert.That(d.State.Live, Is.Null);
        Assert.That((d.Line.IsClosed, d.Voice.IsClosed, d.Microphone is null), Is.EqualTo((true, true, true)));
        Assert.That(d.State.TodaySpendUsd - spent, Is.EqualTo(0.02).Within(1e-9), "it is not paid twice");
        Assert.That(d.Remembered[0], Does.Contain(Sky));
    }

    // MARK: Who does what

    /// <summary>Benson does it, and the live model neither begins it nor talks about it.</summary>
    [Test]
    public async Task AnOrderIsDoneAndNothingIsSaid()
    {
        using var d = new Desk { HasActed = true };
        await d.BeginReady();
        await d.Tell(new LiveEvent.Says("Sure, I'm opening it."));
        await d.Sound();
        Assert.That(d.Voice.Played, Is.Zero, "held back until it is clear that an answer is wanted");
        await d.Hears("open the report from March", Order);
        Assert.That(d.Wishes, Is.EqualTo(new[] { new LiveWish("open the report from March") }));
        Assert.That(d.State.Live?.IsWorking, Is.True);
        await d.Sound();
        await d.AnswerEnds();
        Assert.That(d.Voice.Played, Is.Zero);
        Assert.That(d.Live.Context, Does.Not.Contain("Sure"), "nobody has heard it");
        Assert.That(d.Told("Being done now: open the report from March"), Is.True);

        Assert.That(d.Live.Tells("The report is open."), Is.True, "no second voice says it");
        await d.Done();
        Assert.That(d.Told("The report is open."), Is.True, "it knows, in case the user asks");
        Assert.That(d.Answers, Is.Zero);
        Assert.That(d.State.Live?.IsWorking, Is.False);
        d.Live.End();
        await d.Live.SettleAsync();
        Assert.That(d.Live.Tells("later"), Is.False, "without Live Benson speaks for itself");
    }

    [Test]
    public async Task TalkIsAnsweredByTheLiveModelAndNothingIsDone()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Tell(new LiveEvent.Says("Canberra."));
        await d.Sound();
        Assert.That(d.Voice.Played, Is.Zero);
        await d.Hears("what's the capital of Australia", Talk);
        Assert.That(d.Voice.Played, Is.EqualTo(9_600), "what was held back comes first");
        await d.Sound(4_800);
        Assert.That(d.Voice.Played, Is.EqualTo(14_400));
        await d.AnswerEnds();
        Assert.That(d.Tasks, Is.Empty);
        Assert.That(d.Live.Context, Does.Contain("You: Canberra."));
        Assert.That(d.WentOn, Is.Positive, "what was being done need not wait any longer");

        // An answer that was all there before it was clear.
        await d.Tell(new LiveEvent.HearsSpeech());
        await d.Sound();
        await d.AnswerEnds();
        Assert.That(d.Speaks, Has.Count.EqualTo(2));
        await d.Hears("and of New Zealand", Talk);
        Assert.That(d.Speaks, Is.EqualTo(new[] { true, false, true, false }));
    }

    /// <summary>Somebody in the room talks, and the live model takes it for a question.</summary>
    [Test]
    public async Task WhatIsForNobodyIsNeitherDoneNorAnswered()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Sound();
        await d.Hears("can you pass me the salt Tom", Nothing);
        await d.Sound();
        Assert.That(d.Tasks, Is.Empty);
        Assert.That(d.Voice.Played, Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task AnAnswerToNobodyIsNotHeardAndOneThatNobodyCouldDecideAboutIs(bool hasSpoken)
    {
        using var d = new Desk();
        await d.BeginReady();
        if (hasSpoken) await d.Tell(new LiveEvent.HearsSpeech());
        await d.Sound();
        Assert.That(d.Voice.Played, Is.Zero);
        if (hasSpoken) await d.Until(() => d.Voice.Played > 0);
        else await Task.Delay(1_900);
        Assert.That(d.Voice.Played > 0, Is.EqualTo(hasSpoken));
    }

    /// <summary>"Open Notes, and what's 12 times 17?"</summary>
    [Test]
    public async Task AQuestionThatComesWithATaskIsAnsweredByBenson()
    {
        using var d = new Desk { HasActed = true };
        await d.BeginReady();
        await d.Hears("open Notes and what's twelve times seventeen", Both);
        await d.Sound();
        Assert.That(d.Voice.Played, Is.Zero, "or it would be said twice");
        await d.AnswerEnds();
        Assert.That(d.Tasks, Has.Length.EqualTo(1));
        Assert.That(d.Live.Tells("It is 204."), Is.True);
        await d.Done();
        Assert.That(d.Told("It is 204."), Is.True);
        Assert.That(d.Answers, Is.EqualTo(1));
        await d.Sound();
        Assert.That(d.Voice.Played, Is.Positive, "it was asked to");
    }

    /// <summary>Without the small model Benson's own rule decides, and then it is not certain that it was meant.</summary>
    [Test]
    public async Task WithoutAnAnswerTheWordsThemselvesDecide()
    {
        using var d = new Desk { Knows = false };
        await d.BeginReady();
        await d.Hears("what is the capital of Australia");
        Assert.That(d.Tasks, Is.Empty);
        await d.Hears("open the Downloads folder and sort it by size");
        Assert.That(d.Wishes, Is.EqualTo(new[] { new LiveWish("open the Downloads folder and sort it by size", IsCertain: false) }));
        await d.Done();
    }

    [Test]
    public async Task TheDecisionKnowsWhatItIsAbout()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Hears("find a hotel in Rome", Order);
        await d.Done();
        await d.AnswerEnds();
        await d.Hears("is that a good area", Talk);
        await d.Tell(new LiveEvent.Says("It is. Shall I look for one with a pool?"));
        await d.Sound();
        await d.AnswerEnds();
        await d.Hears("yes please", Order);
        Assert.That(d.Asked.Select(static a => a.Said), Is.EqualTo(new[] { "find a hotel in Rome", "is that a good area", "yes please" }));
        Assert.That((d.Asked[^1].Before, d.Asked[^1].Reply), Is.EqualTo(("find a hotel in Rome", "It is. Shall I look for one with a pool?")));
        Assert.That(d.Tasks[^1], Is.EqualTo("yes please"));
        Assert.That(d.Live.Context, Does.Contain("with a pool"), "what the yes is about");
        await d.Done();
        d.Live.End();
        await d.Live.SettleAsync();
        Assert.That(d.Live.Context, Is.Empty);
    }

    /// <summary>A timer, or what was typed: nobody had asked the live model for it.</summary>
    [TestCase(LiveModel.LiveOne)]
    [TestCase(LiveModel.Realtime)]
    public async Task WhatComesByItselfIsToldByLiveAndNotByASecondVoice(LiveModel model)
    {
        using var d = new Desk(model);
        d.State.VoiceReplyChoice = DarianVoiceChoice.Fable;
        Assert.That(d.State.SpeaksAloud, Is.True);
        await d.Begin();
        Assert.That(d.State.SpeaksAloud, Is.False, "a question at a card is read, not heard in another voice");
        Assert.That(d.Live.Tells("Your tea is ready."), Is.True);
        await d.Live.SettleAsync();
        Assert.That(d.Told("Your tea is ready."), Is.False, "the connection is not there yet");
        await d.Tell(new LiveEvent.Ready());
        Assert.That(d.Line.Sent.Count(static m => m.Contains("Your tea is ready.")), Is.EqualTo(1));
        Assert.That(d.Answers, Is.EqualTo(1));
        await d.Sound();
        Assert.That(d.Voice.Played, Is.Positive);
        await d.AnswerEnds();

        // What a task says is its outcome, and is told once.
        await d.Hears("how many notes do I have", Both);
        await d.AnswerEnds();
        Assert.That(d.Live.Tells("You have twelve notes."), Is.True);
        await d.Live.SettleAsync();
        Assert.That(d.Told("twelve notes"), Is.False);
        await d.Done();
        Assert.That(d.Line.Sent.Count(static m => m.Contains("twelve notes")), Is.EqualTo(1));
        d.Live.End();
        await d.Live.SettleAsync();
        Assert.That(d.State.SpeaksAloud, Is.True);
    }

    /// <summary>Every reply goes past Live, and with a live model none is spoken by Benson itself.</summary>
    [Test]
    public async Task AReplyIsToldOnceAndNotShownAsWell()
    {
        using var d = new Desk { HasActed = true };
        d.State.VoiceReplyChoice = DarianVoiceChoice.Fable;
        List<string> spoken = [];
        d.State.ReplySpeakRequested += (text, _) => spoken.Add(text);
        await d.BeginReady();
        d.State.ShowReply("Your tea is ready.");
        await d.Live.SettleAsync();
        Assert.That((d.State.ReplyText, d.State.ReplyCardText), Is.EqualTo(("Your tea is ready.", (string?)null)));
        Assert.That(spoken, Is.Empty);
        Assert.That(d.Told("Your tea is ready."), Is.True);
        d.State.ShowReply("It is at https://example.org/tea");
        Assert.That(d.State.ReplyCardText, Is.EqualTo("It is at https://example.org/tea"), "a link is there to be clicked");
        d.State.ShowReply("The kettle is broken.", isError: true);
        Assert.That(d.State.ReplyCardText, Is.EqualTo("The kettle is broken."));
        d.Live.End();
        await d.Live.SettleAsync();
        d.State.ShowReply("And so are the scones.");
        Assert.That(spoken, Is.EqualTo(new[] { "And so are the scones." }));
    }

    [Test]
    public async Task WhatItDidNotGetToTellIsShownAfterAll([Values] bool isTold, [Values] bool isLost)
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Hears("what's twelve times seventeen in my notes", Both);
        d.State.UpdateStreamingReply("It is");
        Assert.That(d.State.ReplyCardText, Is.Null, "nor while it is being written");
        d.State.ShowReply("It is 204.");
        await d.Done();
        if (isTold) await d.Sound();
        Assert.That(d.State.ReplyCardText, Is.Null);
        if (isLost) d.Ends!(new LiveEnd("The connection to Live was lost."));
        else d.Live.End();
        await d.Live.SettleAsync();
        string? lost = isLost ? "The connection to Live was lost." : null;
        Assert.That(d.State.ReplyCardText, Is.EqualTo(isTold ? lost : isLost ? $"{lost}\n\nIt is 204." : "It is 204."));
    }

    // MARK: Whose words count

    /// <summary>What the live model has understood is only used when Benson's ear has nothing, and then nothing in it counts as asked for.</summary>
    [Test]
    public async Task TheEarComesFirstAndWithoutItNothingCountsAsTheirs()
    {
        using var d = new Desk();
        await d.BeginReady();
        foreach (string said in new[] { "write Anna that I'm late", "Write Hannah that I am late.", "Open Notes.", "open notes" }) d.Decisions[said] = Order;

        // The ear is a little later than the live model.
        await d.Tell(new LiveEvent.Heard("Write Hannah that I am late."));
        Assert.That(d.Tasks, Is.Empty);
        await d.Hears("write Anna that I'm late");
        Assert.That(d.Wishes, Is.EqualTo(new[] { new LiveWish("write Anna that I'm late") }));
        await d.Done();
        // And now a little earlier.
        await d.Pass(30);
        await d.Hears("write Anna that I'm late");
        await d.Done();
        await d.Tell(new LiveEvent.Heard("Write Hannah that I am late."));
        await Task.Delay(1_400);
        Assert.That(d.Wishes, Has.Count.EqualTo(2));

        // The ear has nothing, and then comes too late.
        await d.Pass(30);
        await d.Tell(new LiveEvent.Heard("Open Notes."));
        await d.Until(() => d.IsDoing);
        Assert.That(d.Wishes[^1], Is.EqualTo(new LiveWish("Open Notes.", IsOwn: false)));
        await d.Hears("open notes");
        Assert.That(d.Wishes, Has.Count.EqualTo(3));
        Assert.That(d.Corrections, Is.Empty);
        await d.Done();
    }

    [Test]
    public async Task TheEarIsWaitedForLongerWhileItIsAtIt()
    {
        using var d = new Desk { IsHearing = true };
        await d.BeginReady();
        (d.Decisions["Find the invoice."], d.Decisions["find the invoice from March"]) = (Order, Order);
        await d.Tell(new LiveEvent.Heard("Find the invoice."));
        await Task.Delay(1_500);
        Assert.That(d.Tasks, Is.Empty);
        d.IsHearing = false;
        await d.Hears("find the invoice from March");
        Assert.That(d.Wishes, Is.EqualTo(new[] { new LiveWish("find the invoice from March") }));
        await d.Done();
    }

    /// <summary>The ear opens in the middle of a sentence that began over the voice: "don't delete it" is not "delete it".</summary>
    [TestCase(false, true)]
    [TestCase(false, false)]
    [TestCase(true, true)]
    public async Task HalfASentenceIsNotWhatTheUserSaid(bool isHeardWhole, bool isEarFirst)
    {
        using var d = new Desk { IsHeardWhole = isHeardWhole };
        foreach (string said in new[] { "delete it", "Don't delete it, move it.", "sort it by date" }) d.Decisions[said] = Order;
        await d.BeginReady();
        await d.Hears("what is this file", Talk);
        await d.Sound();
        Assert.That(d.Voice.Played, Is.Positive);
        await d.Pass(10);
        await d.Tell(new LiveEvent.HearsSpeech());
        if (isEarFirst) await d.Hears("delete it");
        await d.Tell(new LiveEvent.Heard("Don't delete it, move it."));
        if (!isEarFirst) await d.Hears("delete it");
        await d.Until(() => d.IsDoing);
        Assert.That(d.Wishes, Is.EqualTo(new[] { isHeardWhole ? new LiveWish("delete it") : new LiveWish("Don't delete it, move it.", IsOwn: false) }));
        await d.Done();

        // The next sentence is heard from its beginning.
        await d.Pass(10);
        await d.Hears("sort it by date");
        Assert.That(d.Wishes[^1], Is.EqualTo(new LiveWish("sort it by date")));
        await d.Done();
    }

    [Test]
    public async Task AShortOrderBeginsAtOnceAndIsNotDoneTwice()
    {
        using var d = new Desk { HasActed = true };
        d.AtOnce.Add("open Calendar");
        await d.BeginReady();
        await d.Hears("open Calendar");
        Assert.That(d.Wishes, Is.EqualTo(new[] { new LiveWish("open Calendar", IsCertain: false) }), "before anybody was asked");
        await d.Tell(new LiveEvent.Heard("Open the Calendar."));
        await d.Sound();
        Assert.That(d.Voice.Played, Is.Zero);
        await d.Done();
        await Task.Delay(1_400);
        Assert.That(d.Asked, Is.Empty);
        Assert.That(d.Wishes, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task TheScrollingIsDoneWhileTheyStillSpeak()
    {
        using var d = new Desk();
        await d.BeginReady();
        d.Live.HasScrolled();
        await d.Sound();
        Assert.That((d.Voice.Played, d.Tasks.Length), Is.EqualTo((0, 0)));

        const string rest = "open the first one (the scrolling in this is done)";
        d.Decisions[rest] = Order;
        d.Live.HasScrolled();
        await d.Hears("open the first one", isScrolled: true);
        Assert.That(d.Tasks, Is.EqualTo(new[] { rest }));
        await d.Done();
    }

    [Test]
    public async Task WithVoiceIdNothingIsDoneForAVoiceTheEarDoesNotKnow()
    {
        using var d = new Desk { OnlyKnownVoice = true };
        await d.BeginReady();
        d.Decisions["Close everything."] = Order;
        await d.Tell(new LiveEvent.Heard("Close everything."));
        await d.Until(() => d.Told("say it again"));
        Assert.That(d.Told("say it again"), Is.True);
        Assert.That(d.Tasks, Is.Empty);
        await d.Pass(30);
        await d.Hears("open my notes from Monday", Order);
        Assert.That(d.Tasks, Is.EqualTo(new[] { "open my notes from Monday" }), "the ear knows this one");
    }

    [Test]
    public async Task WhatIsSaidWhileItWorksGoesToWhatItIsDoing()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Hears("find a hotel in Rome", Order);
        await d.Hears("how is the weather there", Talk);
        Assert.That(d.Corrections, Is.Empty, "only talk");
        Assert.That(d.WentOn, Is.EqualTo(1));
        await d.Hears("with a pool please", Order);
        Assert.That(d.Corrections, Is.EqualTo(new[] { "with a pool please" }));
        Assert.That(d.Tasks, Is.EqualTo(new[] { "find a hotel in Rome" }));

        // What only the live model has heard changes nothing: the user is asked to say it again.
        await d.Pass(30);
        d.Decisions["And a sauna."] = Order;
        await d.Tell(new LiveEvent.Heard("And a sauna."));
        await d.Until(() => d.Told("say it again"));
        Assert.That(d.Told("say it again"), Is.True);
        Assert.That(d.Corrections, Has.Count.EqualTo(1));

        // While Benson asks for a yes, nothing that is said in Live can be an answer to it.
        d.State.PendingConfirmation = new PendingConfirmation("Book it?", string.Empty, string.Empty);
        await d.Hears("yes do it", Order);
        Assert.That((d.Corrections.Count, d.Tasks.Length), Is.EqualTo((1, 1)));
        d.State.PendingConfirmation = null;
        await d.Done();
    }

    /// <summary>A short order while the one before is still being decided about.</summary>
    [Test]
    public async Task WhatIsBeingDecidedAboutIsNotLostOverTheNextOrder()
    {
        using var d = new Desk();
        d.AtOnce.Add("scroll down");
        await d.BeginReady();
        var knows = new TaskCompletionSource<LiveDecision?>(TaskCreationOptions.RunContinuationsAsynchronously);
        d.Live.Decide = (_, _, _) => knows.Task;
        await d.Hears("find the invoice from March");
        await d.Hears("scroll down");
        knows.SetResult(Order);
        await d.Until(() => d.Corrections.Count > 0);
        Assert.That(d.Tasks, Is.EqualTo(new[] { "scroll down" }));
        Assert.That(d.Corrections, Is.EqualTo(new[] { "find the invoice from March" }));
        await d.Done();
    }

    /// <summary>Simple things are seen. What went wrong, what was asked and what took long is told.</summary>
    [TestCase(null, false, true, 2, false, ExpectedResult = false)]
    [TestCase("Calendar is open.", false, true, 2, false, ExpectedResult = false)]
    [TestCase("It is 14 degrees.", false, false, 2, false, ExpectedResult = true)]
    [TestCase("The report is in Documents.", false, true, 30, false, ExpectedResult = true)]
    [TestCase("Which of the two?", false, true, 2, false, ExpectedResult = true)]
    [TestCase("The key was turned down.", false, true, 2, true, ExpectedResult = true)]
    [TestCase("There are three.", true, true, 2, false, ExpectedResult = true)]
    [TestCase(null, true, true, 2, false, ExpectedResult = true)]
    public async Task<bool> WhatIsToldAfterwards(string? reply, bool wantsWords, bool hasActed, double seconds, bool isProblem)
    {
        using var d = new Desk { HasActed = hasActed };
        await d.BeginReady();
        await d.Hears("x y z", wantsWords ? Both : Order);
        await d.Pass(seconds);
        if (reply is not null) Assert.That(d.Live.Tells(reply, isProblem), Is.True);
        await d.Done();
        if (reply is not null) Assert.That(d.Told(reply), Is.True);
        return d.Answers > 0;
    }

    /// <summary>OpenAI's model speaks about an outcome only when it is asked to, never over the user, and learns nothing in the middle of an answer.</summary>
    [Test]
    public async Task ThePrivateOneIsAskedToGoOnOnlyWhenThereIsSomethingToTell()
    {
        using var d = new Desk(LiveModel.Realtime) { HasActed = true };
        int looked = 0;
        d.Live.Picture = () =>
        {
            Interlocked.Increment(ref looked);
            return Task.FromResult<(byte[], byte[])?>(null);
        };
        await d.BeginReady();
        await Task.Delay(50);
        Assert.That(looked, Is.Zero, "it keeps every picture, so it gets one when it is asked something");
        await d.Tell(new LiveEvent.HearsSpeech());
        await d.Until(() => Volatile.Read(ref looked) > 0);
        Assert.That(looked, Is.EqualTo(1));
        await d.Sound();
        await d.Hears("make the window bigger", Order);
        Assert.That(d.Live.Context, Does.Contain("They: make the window bigger"), "it does not write down what it heard");
        await d.Done();
        Assert.That(d.Told("make the window bigger"), Is.False, "it is still in the middle of its answer");
        await d.AnswerEnds();
        Assert.That(d.Told("make the window bigger"), Is.True);
        Assert.That(d.Answers, Is.Zero);

        foreach (bool isSpeaking in new[] { false, true })
        {
            await d.Tell(new LiveEvent.HearsSpeech());
            await d.Hears("sum up my mail", Both);
            await d.AnswerEnds();
            await d.Pass(30);
            if (isSpeaking) await d.Tell(new LiveEvent.HearsSpeech());
            await d.Done();
            Assert.That(d.Answers, Is.EqualTo(1));
            await d.AnswerEnds();
        }

        // Somebody who speaks over an answer ends it, and is still speaking when its end comes.
        await d.Hears("how are you", Talk);
        await d.Sound();
        await d.Hears("sum up my notes", Both);
        await d.Tell(new LiveEvent.HearsSpeech());
        await d.AnswerEnds();
        await d.Pass(30);
        await d.Done();
        Assert.That(d.Answers, Is.EqualTo(1));
    }

    [Test]
    public async Task WhatIsLeftOfAnAnswerStaysUnheardOnceItIsSpokenOver()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Hears("tell me a story", Talk);
        await d.Sound();
        Assert.That(d.Voice.Played, Is.Positive);
        d.Live.Hush();
        await d.Sound();
        Assert.That(d.Voice.Played, Is.Zero);
        await d.AnswerEnds();
        await d.Hears("another one", Talk);
        await d.Sound();
        Assert.That(d.Voice.Played, Is.Positive);
    }

    // MARK: Voxtral

    /// <summary>Benson does all of it, as without Live: only its name is not needed, and it is quiet about what is seen.</summary>
    [Test]
    public async Task WithVoxtralBensonAnswersItself()
    {
        using var d = new Desk(LiveModel.Voxtral) { HasActed = true };
        double spent = d.State.TodaySpendUsd;
        d.State.VoiceReplyChoice = DarianVoiceChoice.Heart;
        await d.Begin();
        Assert.That((d.Tells is null, d.Microphone is null), Is.EqualTo((true, true)), "nobody else listens");
        Assert.That((d.Live.IsOn, d.Live.HasLiveModel, d.Phase), Is.EqualTo((true, false, (LivePhase?)LivePhase.Listening)));
        Assert.That((d.State.SpokenVoice, d.State.SpeaksAloud), Is.EqualTo((DarianVoiceChoice.Jane, true)));
        Assert.That(d.Live.Context, Is.Empty, "Benson has said all of it itself");

        await d.Hears("open the report from March", Order);
        Assert.That(d.Tasks, Is.EqualTo(new[] { "open the report from March" }));
        Assert.That(d.State.SpeaksAloud, Is.False);
        Assert.That(d.Live.Tells("The report is open."), Is.True, "it is seen");
        Assert.That(d.Live.Tells("There is no such report.", isProblem: true), Is.False);
        await d.Done();
        Assert.That(d.State.SpeaksAloud, Is.True);

        await d.Hears("what's the capital of Australia", Talk);
        Assert.That(d.Tasks[^1], Is.EqualTo("what's the capital of Australia"));
        Assert.That(d.State.SpeaksAloud, Is.True);
        Assert.That(d.Live.Tells("Canberra."), Is.False);
        d.Live.BensonSpeaks(true);
        await d.Live.SettleAsync();
        Assert.That(d.Phase, Is.EqualTo(LivePhase.Speaking));
        d.Live.BensonSpeaks(false);
        await d.Live.SettleAsync();
        Assert.That(d.Phase, Is.EqualTo(LivePhase.Listening));
        await d.Done();
        Assert.That(d.Live.Tells("Your tea is ready."), Is.False, "a timer");
        await d.Hears("can you pass me the salt Tom", Nothing);
        Assert.That(d.Tasks, Has.Length.EqualTo(2));

        await d.Pass(LiveModel.LiveOne.LongestSilence() + 1);
        await d.Check();
        Assert.That(d.Live.IsOn, Is.True, "nothing is paid for while nobody speaks");
        await d.Pass(LiveModel.Voxtral.LongestSilence());
        await d.Check();
        Assert.That(d.Live.IsOn, Is.False);
        Assert.That(d.State.TodaySpendUsd, Is.EqualTo(spent).Within(1e-9));
        Assert.That(d.State.SpokenVoice, Is.EqualTo(DarianVoiceChoice.Heart));
    }

    /// <summary>Nobody speaks: what Benson has to say is only shown.</summary>
    [Test]
    public async Task WithNoVoiceTheAnswersAreOnlyShown()
    {
        using var d = new Desk(LiveModel.Silent);
        List<DarianVoiceChoice> warmed = [];
        List<string> spoken = [];
        d.Live.WarmUp = warmed.Add;
        d.State.ReplySpeakRequested += (words, _) => spoken.Add(words);
        d.State.VoiceReplyChoice = DarianVoiceChoice.Heart;
        await d.Begin();
        Assert.That((d.Tells is null, d.Microphone is null), Is.EqualTo((true, true)), "nobody else listens");
        Assert.That((d.Live.IsOn, d.Live.HasLiveModel, d.Phase), Is.EqualTo((true, false, (LivePhase?)LivePhase.Listening)));
        Assert.That((d.State.SpokenVoice, d.State.SpeaksAloud), Is.EqualTo((DarianVoiceChoice.Off, false)));
        await d.Hears("what's the capital of Australia", Talk);
        Assert.That(d.Tasks, Is.EqualTo(new[] { "what's the capital of Australia" }));
        Assert.That(d.State.SpeaksAloud, Is.False);
        d.State.ShowReply("Canberra.");
        Assert.That(d.State.ReplyCardText, Is.EqualTo("Canberra."));
        await d.Done();
        Assert.That(d.State.SpeaksAloud, Is.False);
        Assert.That((spoken.Count, warmed.Count), Is.EqualTo((0, 0)));
        Assert.That(LiveModel.Silent.Privacy(), Does.Not.Contain("spoken"));
        Assert.That(LiveModel.Silent.OnlyAt(), Is.Null);
        d.Live.End();
        await d.Live.SettleAsync();
        Assert.That(d.State.SpokenVoice, Is.EqualTo(DarianVoiceChoice.Heart));
    }

    // MARK: Questions, stopping and ending

    [Test]
    public async Task WhileAQuestionIsOpenLiveIsQuietAndHearsNothing()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Hears("tell me a story", Talk);
        await d.Sound();
        d.State.Phase = JarvisPhase.Confirming;
        await d.Live.SettleAsync();
        Assert.That(d.Voice.Hushed, Is.Positive);
        int before = d.Voice.Played;
        await d.Sound();
        Assert.That(d.Voice.Played, Is.EqualTo(before), "it does not talk over the question");
        d.Line.Forget();
        d.Microphone!(Enumerable.Range(0, 3_200).Select(static i => (float)(0.3 * Math.Sin(i * 0.1))).ToArray(), 60);
        await d.Until(() => d.Line.OfType("input_audio_buffer.append").Count > 0);
        byte[] sound = Convert.FromBase64String(JsonNode.Parse(d.Line.OfType("input_audio_buffer.append")[0])!["audio"]!.GetValue<string>());
        Assert.That(sound.Skip(200), Is.All.EqualTo((byte)0), "the answer is not for the live model");
        d.State.Phase = JarvisPhase.Sleeping;
    }

    [Test]
    public async Task StopFirstMeansQuietThenTheTaskAndThenLive()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Hears("tell me a story", Talk);
        await d.Sound();
        d.Live.WasStopped(hadTask: false);
        await d.Live.SettleAsync();
        Assert.That(d.Live.IsOn, Is.True, "it was speaking: it is only quiet now");
        await d.Pass(10);
        d.Live.WasStopped(hadTask: true);
        await d.Live.SettleAsync();
        Assert.That(d.Live.IsOn, Is.True, "the task was meant");
        await d.Hears("open Calendar");
        Assert.That(d.Live.IsOn, Is.True);
        await d.Hears("stop");
        Assert.That(d.Live.IsOn, Is.False);
    }

    [Test]
    public async Task AStopSaidOverItsVoiceCountsAndIsNotHeardTwice()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Hears("tell me a story", Talk);
        await d.Sound();
        d.Live.StopSaidOver();
        await d.Live.SettleAsync();
        Assert.That(d.Voice.Hushed, Is.Positive);
        await d.Pass(1);
        await d.Hears("stop");
        Assert.That(d.Live.IsOn, Is.True, "the microphone opened, and there was the same word again");
        await d.Pass(1);
        await d.Hears("stop");
        Assert.That(d.Live.IsOn, Is.False, "the second one");
    }

    [Test]
    public async Task TheSecondStopEndsItWhenTheFirstWasOnlyHeardOverItsVoice()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Hears("tell me a story", Talk);
        await d.Sound();
        d.Live.StopSaidOver();
        await d.Live.SettleAsync();
        await d.Pass(2);
        await d.Hears("stop");
        Assert.That(d.Live.IsOn, Is.False);
    }

    [Test]
    public async Task ASecondStopEndsItAlsoRightAfterTheFirst()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Hears("tell me a story", Talk);
        await d.Sound();
        await d.Hears("okay, stop");
        Assert.That((d.Live.IsOn, d.Voice.Hushed > 0), Is.EqualTo((true, true)));
        await d.AnswerEnds();
        await d.Hears("tell me another one", Talk);
        await d.Sound();
        await d.Hears("stop");
        Assert.That(d.Live.IsOn, Is.True, "that was about the new answer");
        await d.Hears("stop");
        Assert.That(d.Live.IsOn, Is.False);
    }

    /// <summary>Also so soon after it has spoken that it could only mean to be quiet.</summary>
    [Test]
    public async Task AStopAfterTheTaskWasStoppedEndsIt()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Hears("tell me a story", Talk);
        await d.Sound();
        d.Live.WasStopped(hadTask: true);
        await d.Live.SettleAsync();
        Assert.That(d.Live.IsOn, Is.True, "the task was meant");
        await d.Hears("stop");
        Assert.That(d.Live.IsOn, Is.False);
    }

    /// <summary>No exact words are needed for it.</summary>
    [Test]
    public async Task ItEndsWhenTheyWantItTo()
    {
        var over = Nothing with { IsOver = true };
        using var d = new Desk();
        await d.BeginReady();
        await d.Hears("me uh sleep", over);
        Assert.That((d.Live.IsOn, d.Slept), Is.EqualTo((false, 1)));
        Assert.That(d.Tasks, Is.Empty);

        using var e = new Desk();
        await e.BeginReady();
        await e.Hears("find a hotel in Rome", Order);
        await e.Hears("okay bye", over);
        Assert.That((e.Live.IsOn, e.Slept, e.State.IsSessionAwake), Is.EqualTo((false, 0, false)), "what it is doing goes on, and nothing more is heard without the name");
        Assert.That(e.Corrections, Is.Empty);
        await e.Done();
    }

    [Test]
    public async Task ATypedCommandIsStillBensons()
    {
        using var d = new Desk();
        Assert.That(d.Live.Take("live mode off"), Is.False, "Live is not on");
        await d.Begin();
        Assert.That(d.Live.Take("open Calendar"), Is.False);
        Assert.That(d.Live.Take("live mode"), Is.True, "it is on already");
        await d.Live.SettleAsync();
        Assert.That(d.Live.IsOn, Is.True);
        Assert.That(d.Live.Take("live mode off"), Is.True);
        await d.Live.SettleAsync();
        Assert.That(d.Live.IsOn, Is.False);
        d.State.UsesLive = false;
        Assert.That(d.Live.Take("live mode"), Is.False, "switched off in Settings");
    }

    [Test]
    public async Task SaidOrPressedItBeginsAndEnds()
    {
        using var d = new Desk();
        Assert.That(d.Live.Take("Hey Benson, live mode"), Is.True);
        await d.Until(() => d.Live.IsOn);
        Assert.That(d.Live.IsOn, Is.True);
        d.Live.Toggle();
        await d.Live.SettleAsync();
        Assert.That(d.Live.IsOn, Is.False);
        d.Live.Toggle();
        await d.Until(() => d.Live.IsOn);
        Assert.That(d.Live.IsOn, Is.True);
        d.State.UsesLive = false;
        await d.Live.SettleAsync();
        Assert.That(d.Live.IsOn, Is.False, "switched off in Settings");
    }

    [Test]
    public async Task ItDoesNotStartWhereItShouldNot()
    {
        using var d = new Desk();
        Assert.That(await d.Live.BeginAsync(isInCall: true), Does.Contain("in a call"));
        d.State.IsMuted = true;
        Assert.That(await d.Live.BeginAsync(), Does.Contain("muted"));
        d.State.IsMuted = false;
        d.State.Notes = new(false);
        Assert.That(await d.Live.BeginAsync(), Does.Contain("taking notes"));
        d.State.Notes = null;
        d.State.HasOpenRouterKey = false;
        Assert.That(await d.Live.BeginAsync(), Does.Contain("OpenRouter key"));
        d.State.HasOpenRouterKey = true;
        d.State.DailySpendLimitUsd = 1;
        d.State.RecordUsage(0, 0, 0, 2, "OpenRouter");
        Assert.That(await d.Live.BeginAsync(), Is.EqualTo(SpendingGuard.DailyLimitReply(1)));
        Assert.That(d.Live.IsOn, Is.False);
        Assert.That(d.Tells, Is.Null, "nothing was connected");
    }

    /// <summary>With Benson Pro nobody pays for a talk on top, and no key of their own is asked for.</summary>
    [Test]
    public async Task ATalkThatIsIncludedCostsNothing()
    {
        using var d = new Desk();
        d.Secrets.Save("kv_made_up", SecretAccount.Pro);
        d.State.RefreshSecretStatus();
        (d.State.ProviderChoice, d.State.HasOpenRouterKey) = (LLMProviderChoice.Pro, false);
        double spent = d.State.TodaySpendUsd;
        await d.BeginReady();
        for (int i = 0; i < 40; i++) await d.Sound(96_000);
        Assert.That(d.Live.IsOn, Is.True);
        d.Live.End();
        await d.Live.SettleAsync();
        Assert.That(d.State.TodaySpendUsd, Is.EqualTo(spent));
    }

    /// <summary>The list prices count until OpenRouter tells what it costs.</summary>
    [Test]
    public async Task ItEndsAtTheDailyLimit()
    {
        using var d = new Desk();
        d.State.DailySpendLimitUsd = 1;
        await d.BeginReady();
        await d.Check();
        Assert.That(d.Live.IsOn, Is.True);
        await d.Tell(new LiveEvent.Costs(1.01));
        await d.Check();
        Assert.That(d.Live.IsOn, Is.False);
        Assert.That(d.State.ReplyText, Is.EqualTo(SpendingGuard.DailyLimitReply(1)));
    }

    [Test]
    public async Task ItEndsAfterALongSilence()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Pass(LiveModel.LiveOne.LongestSilence() - 1);
        await d.Check();
        Assert.That(d.Live.IsOn, Is.True);
        await d.Tell(new LiveEvent.Heard("still here"));
        await d.Pass(LiveModel.LiveOne.LongestSilence() - 1);
        await d.Check();
        Assert.That(d.Live.IsOn, Is.True);
        await d.Pass(1);
        await d.Check();
        Assert.That(d.Live.IsOn, Is.False);
        Assert.That(d.State.ReplyText, Does.Contain("Live ended"));
    }

    [Test]
    public async Task ItEndsWhenTheConnectionIsLostAtOnce()
    {
        using var d = new Desk();
        await d.Begin();
        d.Ends!(new LiveEnd("The connection to Live was lost.", MayGoOn: true));
        await d.Live.SettleAsync();
        Assert.That(d.Live.IsOn, Is.False);
        Assert.That(d.State.ReplyText, Is.EqualTo("The connection to Live was lost."));
    }

    [Test]
    public async Task ATalkGoesOnWhenTheOtherSideClosesIt()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Hears("what is the capital of Australia", Talk);
        await d.Tell(new LiveEvent.Heard("What is the capital of Australia?"));
        await d.Tell(new LiveEvent.Says("It is "));
        await d.Tell(new LiveEvent.Says("Canberra."));
        await d.Sound();
        await d.AnswerEnds();
        await d.Hears("open Calendar", Order);
        await d.Pass(120);
        var ends = d.Ends!;
        ends(new LiveEnd("OpenRouter ended this talk early.", MayGoOn: true));
        await d.Live.SettleAsync();
        Assert.That(d.Live.IsOn, Is.True);
        Assert.That(d.State.ReplyText, Is.Null, "nothing to tell the user");
        Assert.That(d.Phase, Is.EqualTo(LivePhase.Listening));
        foreach (string part in new[] { "They: What is the capital of Australia?", "You: It is Canberra.", "open Calendar" }) Assert.That(d.Line.Sent[0], Does.Contain(part));

        // What was begun before is told over the new connection.
        await d.Done();
        Assert.That(d.Line.OfType("conversation.item.create"), Is.Empty, "not before it listens");
        await d.Tell(new LiveEvent.Ready());
        Assert.That(d.Line.OfType("conversation.item.create"), Has.Count.EqualTo(1));
        Assert.That(d.Answers, Is.EqualTo(1));

        // A connection that is closed again at once is not tried for ever.
        ends(new LiveEnd("OpenRouter ended this talk early.", MayGoOn: true));
        await d.Live.SettleAsync();
        Assert.That(d.Live.IsOn, Is.False);
        Assert.That(d.State.ReplyText, Is.EqualTo("OpenRouter ended this talk early."));
    }

    [Test]
    public async Task ARefusalStaysOne()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Pass(120);
        d.Ends!(new LiveEnd("Your key was turned down."));
        await d.Live.SettleAsync();
        Assert.That(d.Live.IsOn, Is.False);
    }

    [Test]
    public async Task SwitchingListeningOffEndsIt()
    {
        using var d = new Desk();
        await d.Begin();
        d.State.IsWakeListeningEnabled = false;
        await d.Live.SettleAsync();
        Assert.That(d.Live.IsOn, Is.False);
    }

    [Test]
    public async Task AGoodbyeEndsItOnceItIsSaid()
    {
        using var d = new Desk();
        await d.BeginReady();
        await d.Tell(new LiveEvent.Asks("x", "end_live"));
        Assert.That(d.Live.IsOn, Is.True, "it may still say goodbye");
        await d.Sound();
        await d.AnswerEnds();
        Assert.That(d.Live.IsOn, Is.False);
    }

    /// <summary>What goes wrong in one part of it is no end of Live, and what was said does not get into the log.</summary>
    [Test]
    public async Task AMistakeIsNoEndAndSaysNothingOfTheTalk()
    {
        using var d = new Desk();
        await d.BeginReady();
        d.Live.Correct = static words => throw new InvalidOperationException(words);
        await d.Hears("find a hotel in Rome", Order);
        await d.Hears("with a pool please", Order);
        await d.Done();
        await d.Hears("what's the capital of Australia", Talk);
        await d.Sound();
        Assert.That((d.Live.IsOn, d.Voice.Played), Is.EqualTo((true, 9_600)));
        string log = string.Join('\n', d.State.GetRecentLog());
        Assert.That(log, Does.Contain("Live: InvalidOperationException").And.Not.Contain("pool").And.Not.Contain("Australia").And.Not.Contain("Rome"));
    }
}
