using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The card shows that the answer has arrived, and so does the undo chip.</summary>
[TestFixture]
public sealed class QuestionAnswerTests
{
    private static readonly TimeSpan UntilItIsGone = TimeSpan.FromSeconds(AppState.TickSeconds + AppState.LeaveSeconds + 0.4);

    private NameCheckTests.TempFolder _folder = null!;
    private AppState _state = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = new NameCheckTests.TempFolder();
        _state = _folder.NewState(new InMemorySecretStore());
    }

    [TearDown]
    public void TearDown() => _folder.Dispose();

    private PendingConfirmation Ask(string summary)
    {
        var question = new PendingConfirmation(summary, "", "Hi, I'm on my way.", IsMessage: true);
        _state.PendingConfirmation = question;
        return question;
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task TheAnswerShowsForAMomentAndGoes(bool isYes)
    {
        var question = Ask("Send in Mail");
        Assert.That(_state.QuestionAnswer, Is.EqualTo(QuestionAnswer.None));
        _state.SoundsLikeYes(true);
        Assert.That(_state.QuestionAnswer, Is.EqualTo(QuestionAnswer.Heard));
        _state.SoundsLikeYes(false);
        Assert.That(_state.QuestionAnswer, Is.EqualTo(QuestionAnswer.None));
        if (isYes) _state.ShowYes();
        else _state.ShowNo();
        _state.SoundsLikeYes(false);
        _state.PendingConfirmation = null;
        _state.SoundsLikeYes(false);
        Assert.That(_state.QuestionOnScreen, Is.EqualTo(question), "the card stays for its tick or cross");
        Assert.That(_state.QuestionAnswer, Is.EqualTo(isYes ? QuestionAnswer.Yes : QuestionAnswer.No));
        Assert.That((_state.QuestionAnswer.IsYes(), _state.QuestionAnswer.IsNo(), _state.QuestionAnswer.IsLeaving()), Is.EqualTo((isYes, !isYes, false)));
        await Task.Delay(UntilItIsGone);
        Assert.That((_state.QuestionOnScreen, _state.QuestionAnswer), Is.EqualTo(((PendingConfirmation?)null, QuestionAnswer.None)));
    }

    /// <summary>From the live words to the button, before anything is decided.</summary>
    [TestCase(false, "yes", true)]
    [TestCase(false, "yes but which file", false)]
    [TestCase(false, "send it", false, Description = "a card takes only its own words")]
    [TestCase(true, "yes", true)]
    [TestCase(true, "send it", false, Description = "it turns green as soon as it is heard again")]
    [TestCase(true, "send it to Ben instead", false)]
    [TestCase(true, "no", false)]
    public void TheButtonIsPressedInWhileAYesIsHeard(bool isMessage, string words, bool isPressed)
    {
        using var ears = new NameCheckTests.Ears();
        ears.Voice.ResetForConfirmation();
        ears.State.PendingConfirmation = new PendingConfirmation(isMessage ? "Send in Mail" : "Delete a file", "", "notes.txt", IsMessage: isMessage);
        ears.State.Phase = JarvisPhase.Confirming;
        Thread.Sleep(450);
        var all = words.Split(' ');
        for (int n = 1; n <= all.Length; n++) ears.Partial(string.Join(' ', all.Take(n)));
        Assert.That(ears.State.QuestionAnswer, Is.EqualTo(isPressed ? QuestionAnswer.Heard : QuestionAnswer.None));
        ears.Partial(words + " and then tell me about it");
        Assert.That(ears.State.QuestionAnswer, Is.EqualTo(QuestionAnswer.None), "it was not the whole answer");
    }

    /// <summary>
    /// Goes through a second and a half in steps of 20 ms. <paramref name="loud"/>: when there was speech. Gives back what
    /// happened, and when (ms).
    /// </summary>
    private static List<string> Steps((int From, int To)[] loud, Func<int, bool> isYes, Func<int, string>? live = null, int after = AnswerPause.CountMs)
    {
        var pause = new AnswerPause(100);
        List<string> happened = [];
        for (int ms = 0; ms <= 1_500; ms += 20)
        {
            var before = loud.Where(l => l.From <= ms).Select(l => Math.Min(l.To, ms)).ToList();
            switch (pause.Next(200 + ms / 1_000.0, before.Count > 0 ? 200 + before.Max() / 1_000.0 : 100, live?.Invoke(ms) ?? ""))
            {
                case AnswerPause.Step.Hear:
                    happened.Add($"hear {ms}");
                    if (isYes(ms)) pause.IsYes(after);
                    break;
                case AnswerPause.Step.WentOn: happened.Add($"went on {ms}"); break;
                case AnswerPause.Step.Count: happened.Add($"count {ms}"); break;
                case AnswerPause.Step.CountYes: happened.Add($"yes {ms}"); break;
            }
        }
        return happened;
    }

    [Test]
    public void AYesIsHeardAtTheFirstPauseAndCountsAfterALongerOne()
    {
        Assert.That(Steps([], _ => true), Is.Empty, "nothing said");
        Assert.That(Steps([(200, 500)], _ => true), Is.EqualTo(new[] { "hear 600", "yes 860" }));
        Assert.That(Steps([(200, 500)], _ => false), Is.EqualTo(new[] { "hear 600", "count 860" }), "what is no clear yes is heard once more");
        // "Send it ... but change the time."
        Assert.That(Steps([(200, 500), (640, 1_000)], ms => ms < 700), Is.EqualTo(new[] { "hear 600", "went on 800", "hear 1100", "count 1360" }));
        // A click of the mouse takes nothing back. The yes counts from there.
        Assert.That(Steps([(200, 500), (700, 720)], _ => true), Is.EqualTo(new[] { "hear 600", "hear 820", "yes 1080" }));
        // Late live words: it is heard again before it counts.
        Assert.That(Steps([(200, 500)], ms => ms < 650, ms => ms < 700 ? "send" : "send it later"), Is.EqualTo(new[] { "hear 600", "hear 700", "count 860" }));
    }

    /// <summary>"Allow" at a message, first taken for another word: it shows at once, and waits longer for what may still go into the message.</summary>
    [Test]
    public void AnAllowOfTheSecondHearing_WaitsLongerAtAMessage()
    {
        Assert.That(Steps([(200, 500)], _ => true, after: AnswerPause.MessageMs), Is.EqualTo(new[] { "hear 600", "yes 1200" }));
        Assert.That(Steps([(200, 500), (1_000, 1_300)], ms => ms < 700, after: AnswerPause.MessageMs), Is.EqualTo(new[] { "hear 600", "went on 1160", "hear 1400" }), "it went on");
    }

    [Test]
    public void AFreshRecognizerSessionLosesNoAnswer()
    {
        var pause = new AnswerPause(100);
        Assert.That(pause.Next(200.1, 200, ""), Is.EqualTo(AnswerPause.Step.Hear));
        pause.IsYes();
        // The clock of the last loud moment starts again at zero.
        Assert.That(pause.Next(200.2, 0, ""), Is.EqualTo(AnswerPause.Step.Wait));
        Assert.That(pause.Next(200.36, 0, ""), Is.EqualTo(AnswerPause.Step.CountYes));
        Assert.That(pause.Next(201, 0, ""), Is.EqualTo(AnswerPause.Step.Wait), "it counts once");
    }

    [Test]
    public void WhatIsAClearYesAtAMessageAndAtACard()
    {
        var english = new VoiceLexicon.Resolved(VoiceLexicon.BuiltIn, ["en-US"]);
        bool IsClear(string said, bool isMessage, bool isHeldForMedia = false, bool needsName = false) =>
            WakeAndSttController.IsClearYes(said, isMessage, isHeldForMedia, "benson", english, needsName);
        foreach (string said in new[] { "Send.", "Send it.", "Yes, send it", "go ahead" }) Assert.That(IsClear(said, true), Is.True, said);
        foreach (string said in new[] { "Yes.", "Send it to Anna instead", "Don't send it", "Sand", "" }) Assert.That(IsClear(said, true), Is.False, said);
        Assert.That(IsClear("Send it.", true, isHeldForMedia: true), Is.False, "a video says it too");
        foreach (string said in new[] { "Allow.", "Yes, go ahead" }) Assert.That(IsClear(said, false), Is.True, said);
        foreach (string said in new[] { "Yes.", "Send it", "What happens if I allow this?", "Hello" }) Assert.That(IsClear(said, false), Is.False, said);
        Assert.That(IsClear("Allow", false, isHeldForMedia: true), Is.True);
        Assert.That(IsClear("Go ahead", false, isHeldForMedia: true), Is.False);
        // On Linux nothing tells what a video says, so a yes to a message comes with the name.
        Assert.That((IsClear("Send it", true, needsName: true), IsClear("Benson, send it", true, needsName: true)), Is.EqualTo((false, true)));
    }

    [Test]
    public void TheButtonIsGreenBeforeTheYesCountsAndGoesBackWhenMoreFollows()
    {
        var question = Ask("Send in Mail");
        _state.YesIsComing(true);
        Assert.That(_state.QuestionAnswer.IsYes(), Is.True);
        Assert.That(_state.QuestionAnswer.IsGiven(), Is.False, "nothing has gone out: the other button still works");
        Assert.That(_state.PendingConfirmation, Is.EqualTo(question));
        // The live words come after it.
        _state.SoundsLikeYes(true);
        _state.SoundsLikeYes(false);
        Assert.That(_state.QuestionAnswer, Is.EqualTo(QuestionAnswer.Coming));
        _state.YesIsComing(false);
        Assert.That(_state.QuestionAnswer, Is.EqualTo(QuestionAnswer.None));

        // A plain yes that waits is not touched by it.
        _state.SoundsLikeYes(true);
        _state.YesIsComing(false);
        Assert.That(_state.QuestionAnswer, Is.EqualTo(QuestionAnswer.Heard));

        _state.YesIsComing(true);
        _state.ShowYes();
        _state.YesIsComing(false);
        _state.PendingConfirmation = null;
        Assert.That(_state.QuestionAnswer.IsGiven(), Is.True);
        Assert.That(_state.QuestionOnScreen, Is.EqualTo(question));
    }

    [Test]
    public void ACardThatCannotHearDoesNotSayThatItCan()
    {
        _state.IsWakeListeningEnabled = true;
        Assert.That(_state.HearsAnswers, Is.True);
        _state.IsMuted = true;
        Assert.That(_state.HearsAnswers, Is.False);
        _state.IsMuted = false;
        _state.IsListeningPausedForLock = true;
        Assert.That(_state.HearsAnswers, Is.False);
        _state.IsListeningPausedForLock = false;
        _state.IsWakeListeningEnabled = false;
        Assert.That(_state.HearsAnswers, Is.False);
    }

    [Test]
    public void TheWaveMovesWithTheVoiceAndRestsWithoutIt()
    {
        var meter = new VoiceMeterState();
        Assert.That(meter.Recent, Is.EqualTo(new float[7]));
        foreach (float level in new[] { 0.1f, 0.4f, 0.2f }) meter.Update(level);
        Assert.That(meter.Recent.Take(4), Is.EqualTo(new[] { 0.2f, 0.4f, 0.1f, 0f }), "the newest first, so that the wave runs outwards");
        // Speech at a desk (0.1 to 0.3) is easy to see, a shout stays inside the line, and silence is a row of dots.
        Assert.That(VoiceWaveShape.BarHeight(1, 0.12f), Is.GreaterThan(7));
        Assert.That(VoiceWaveShape.BarHeight(1, 1), Is.LessThanOrEqualTo(VoiceWaveShape.Height));
        Assert.That(VoiceWaveShape.BarHeight(1, 0), Is.EqualTo(3));
        meter.Update(0);
        Assert.That(meter.Recent, Is.EqualTo(new float[7]));
        Assert.That(VoiceWaveShape.Small.Concat(VoiceWaveShape.Wide).Max(b => b.Behind), Is.EqualTo(meter.Recent.Count - 1), "every bar has its level");
    }

    /// <summary>From the sound to the answer, with a voice pack that hears <paramref name="heard"/>.</summary>
    [TestCase(true, "Send it.", true)]
    [TestCase(false, "Allow.", true)]
    [TestCase(true, "Make it friendlier.", false)]
    [TestCase(false, "What is in that file?", false)]
    [CancelAfter(10_000)]
    public async Task WhatIsSaidShowsOnTheCard_AndAClearYesCountsOnceNothingFollows(bool isMessage, string heard, bool approves, CancellationToken ct)
    {
        using var ears = new NameCheckTests.Ears(withVoicePack: true);
        ears.Pack.Hears = heard;
        List<bool> answers = [];
        List<QuestionAnswer> shown = [];
        List<string> words = [];
        ears.Voice.ConfirmationResolved += yes => { lock (answers) answers.Add(yes); };
        ears.State.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppState.QuestionAnswer)) lock (shown) shown.Add(ears.State.QuestionAnswer); };
        ears.State.LiveCaption.Changed += () => { lock (words) words.Add(ears.State.LiveCaption.Spoken); };
        ears.Voice.ResetForConfirmation();
        ears.State.PendingConfirmation = new PendingConfirmation(isMessage ? "Send in Mail" : "Delete a file", "", "notes.txt", IsMessage: isMessage);
        ears.State.Phase = JarvisPhase.Confirming;
        await Task.Delay(450, ct);
        Assert.That(ears.State.VoiceMeter.Level, Is.Zero);
        for (int i = 0; i < 4; i++)
        {
            ears.Hum();
            await Task.Delay(50, ct);
        }
        Assert.That(ears.State.VoiceMeter.Level, Is.GreaterThan(0), "the wave on the card moves");
        await Task.Delay(1_200, ct);
        lock (words) Assert.That(words.Any(w => w.Contains(heard.TrimEnd('.').Split(' ')[0])), Is.True, "the words are on the card");
        lock (answers) Assert.That(answers, Is.EqualTo(approves ? new[] { true } : []));
        lock (shown) Assert.That(shown.Contains(QuestionAnswer.Coming), Is.EqualTo(approves), "green before it counts");
        if (approves) return;
        ears.State.PendingConfirmation = null;
        ears.State.Phase = JarvisPhase.Thinking;
        await Task.Delay(150, ct);
        Assert.That(ears.State.LiveCaption.HasText, Is.False, "the words go with the card");
    }

    [Test]
    public async Task TheNextQuestionTakesThePlaceOfTheTick()
    {
        Ask("Send in Mail");
        _state.ShowYes();
        _state.PendingConfirmation = null;
        var next = Ask("Send in Slack");
        Assert.That((_state.QuestionOnScreen, _state.QuestionAnswer), Is.EqualTo((next, QuestionAnswer.None)));
        await Task.Delay(UntilItIsGone);
        Assert.That(_state.QuestionOnScreen, Is.EqualTo(next), "the first tick's end leaves it alone");
    }

    [Test, CancelAfter(10_000)]
    public async Task TheAnswerIsGivenAtOnceAndShowsOnTheCard(CancellationToken ct)
    {
        var gate = new SafetyGate { SaidYes = _state.ShowYes, SaidNo = _state.ShowNo };
        async Task<Task<bool>> Asked()
        {
            var asked = gate.RequestVerbalConfirmationAsync(
                new SafetyRisk("test", "Delete a file", "notes.txt", IgnoresGlobalToggle: true), requireVoiceConfirmation: true,
                setPending: p => _state.PendingConfirmation = p, setPhase: _ => { }, resetSttForConfirmation: () => { }, playConfirmCue: () => { },
                speakPrompt: _ => { }, stopTts: () => { }, log: _ => { });
            while (_state.PendingConfirmation is null) await Task.Delay(5, ct);
            return asked;
        }

        foreach (bool approves in new[] { false, true })
        {
            var asked = await Asked();
            gate.Answer(approves, p => _state.PendingConfirmation = p);
            Assert.That(_state.PendingConfirmation, Is.Null);
            Assert.That(_state.QuestionOnScreen, Is.Not.Null, "the card stays for its tick or cross");
            Assert.That(_state.QuestionAnswer, Is.EqualTo(approves ? QuestionAnswer.Yes : QuestionAnswer.No));
            Assert.That(await asked, Is.EqualTo(approves));
        }
        // "Stop" is no answer to the question: its card just goes.
        var stopped = await Asked();
        gate.ResolveConfirmation(false, p => _state.PendingConfirmation = p);
        Assert.That(_state.QuestionOnScreen, Is.Null);
        Assert.That(await stopped, Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task UndoIsTickedOffOnlyWhenSomethingWasTakenBack(bool tookBack)
    {
        _state.ShowUndoChip("typed text");
        var result = await _state.UndoingAsync(async () =>
        {
            Assert.That(_state.UndoAnswer, Is.EqualTo(QuestionAnswer.Heard));
            Assert.That(_state.CanUndoLastTask, Is.True, "the chip stays while it works");
            Assert.That(await _state.UndoingAsync(() => throw new InvalidOperationException("one undo at a time")), Is.Null);
            return new Rewound("done", tookBack);
        });
        Assert.That(result?.Said, Is.EqualTo("done"));
        Assert.That(_state.UndoAnswer, Is.EqualTo(tookBack ? QuestionAnswer.Yes : QuestionAnswer.None));
        Assert.That(_state.CanUndoLastTask, Is.EqualTo(tookBack), "no tick, no chip");
        await Task.Delay(UntilItIsGone);
        Assert.That((_state.CanUndoLastTask, _state.UndoAnswer), Is.EqualTo((false, QuestionAnswer.None)));
    }

    [Test]
    public async Task UndoGivesTimeToReadItsLine_AndWaitsForTheMouse()
    {
        _state.ShowUndoChip("typed text");
        Assert.That(_state.UndoChipSeconds, Is.EqualTo(4.2));
        const string more = "moved four files, renamed two folders, typed a line in Notes and closed the window that was in front";
        _state.ShowUndoChip(more);
        Assert.That(_state.UndoChipSeconds, Is.EqualTo(ReadingTime.Seconds(more)).And.GreaterThan(4.2));

        await Task.Delay(100);
        Assert.That(_state.UndoChipLeft, Is.LessThan(1).And.GreaterThan(0));
        _state.SetUndoHoverPaused(true);
        double held = _state.UndoChipLeft;
        await Task.Delay(100);
        Assert.That(_state.UndoChipLeft, Is.EqualTo(held));
        _state.SetUndoHoverPaused(false);
        await Task.Delay(100);
        Assert.That(_state.UndoChipLeft, Is.LessThan(held));
        _state.HideUndoChip();
        Assert.That(_state.UndoChipLeft, Is.Zero);
    }
}
