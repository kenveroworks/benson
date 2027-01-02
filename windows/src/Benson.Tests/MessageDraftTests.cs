using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>A message on its card can be changed there. What was typed before must never go instead.</summary>
[TestFixture]
public sealed class MessageDraftTests
{
    private const string Place = "Send in Slack: Anna";

    private static SafetyRisk With(string text, bool sensitive = false, string place = Place) => new("", place, text, Message: text) { IsSensitive = sensitive };

    private sealed class Cards
    {
        public readonly MessageDraft Draft = new();
        public readonly SafetyGate Gate = new();
        public readonly List<string> Edited = [];

        public Cards(bool hasTask = true)
        {
            Gate.Draft = Draft;
            Gate.TakesEdited = words =>
            {
                if (!hasTask) return false;
                Edited.Add(words);
                Gate.AnswerEdited(words);
                return true;
            };
        }

        public async Task<(bool Asked, bool Allowed)> Ask(SafetyRisk risk, Action answer)
        {
            bool asked = false;
            bool allowed = await Gate.RequestVerbalConfirmationAsync(risk, requireVoiceConfirmation: true, setPending: _ => { }, setPhase: _ => { },
                resetSttForConfirmation: () => { }, playConfirmCue: () => { }, speakPrompt: _ => { asked = true; Task.Run(answer); }, stopTts: () => { },
                log: _ => { }, timeout: TimeSpan.FromSeconds(10));
            return (asked, allowed);
        }

        public void Yes() => Gate.ResolveConfirmation(true);
        public void No() => Gate.ResolveConfirmation(false);
    }

    [Test]
    public async Task AnyYesWhileItIsOpenIsAboutTheNewWords()
    {
        var cards = new Cards();
        var first = await cards.Ask(With("Lunch?"), () => { cards.Draft.Words = "Lunch at one? "; cards.Yes(); });
        Assert.That(first, Is.EqualTo((true, false)), "the old words must not go");
        Assert.That((cards.Edited.Single(), cards.Draft.IsOpen), Is.EqualTo(("Lunch at one?", false)));
        Assert.That(await cards.Ask(With("Lunch at one?"), cards.No), Is.EqualTo((false, true)), "they have just read and sent exactly this");
        Assert.That((await cards.Ask(With("Lunch at one?"), cards.No)).Asked, Is.True, "one yes sends one message");
    }

    [TestCase("Lunch?", false, Place, true, TestName = "The old words")]
    [TestCase("Lunch at one? Bring Tom.", false, Place, true, TestName = "More than they wrote")]
    [TestCase("Lunch at one?", false, "Send in Slack: Tom", true, TestName = "Somebody else")]
    [TestCase("Lunch at one?", true, Place, true, TestName = "What must not go by accident has its own question")]
    [TestCase("Lunch  at\none?", false, Place, false, TestName = "The field drew the line break anew")]
    public async Task OnlyExactlyTheseWordsGoAndOnlyThere(string text, bool sensitive, string place, bool asks)
    {
        var cards = new Cards();
        await cards.Ask(With("Lunch?"), () => { cards.Draft.Words = "Lunch at one?"; cards.Yes(); });
        Assert.That(cards.Edited, Has.Count.EqualTo(1));
        Assert.That((await cards.Ask(With(text, sensitive, place), cards.No)).Asked, Is.EqualTo(asks));
    }

    [Test]
    public void TheirLinesMayBeDrawnAnewButNotAllBeGone()
    {
        Assert.That(MessageDraft.IsSame("Hi Anna,\n\nlunch?\nSam", "Hi Anna,\r\nlunch?\r\nSam\r\n"), Is.True);
        Assert.That(MessageDraft.IsSame("Hi Anna,\n\nlunch?\nSam", "Hi Anna, lunch? Sam\n"), Is.False);
    }

    /// <summary>With "ask me about every message" each card is a sensitive one. Their yes was a clear one then, and is not asked for twice.</summary>
    [Test]
    public async Task AfterACardForASensitiveOneItIsNotAskedTwice()
    {
        var cards = new Cards();
        await cards.Ask(With("Lunch?", sensitive: true), () => { cards.Draft.Words = "Lunch at one?"; cards.Yes(); });
        Assert.That((await cards.Ask(With("Lunch at one?", sensitive: true), cards.No)).Asked, Is.False);
    }

    [Test]
    public async Task NothingWrittenIsNothingToSend()
    {
        var cards = new Cards();
        bool stayed = false;
        var result = await cards.Ask(With("Lunch?"), () =>
        {
            cards.Draft.Words = " \n";
            cards.Yes();
            stayed = cards.Draft.IsOpen;
            cards.No();
        });
        Assert.That((result.Allowed, stayed, cards.Draft.IsOpen, cards.Edited.Count), Is.EqualTo((false, true, false, 0)));
    }

    [Test]
    public async Task UnchangedItGoesAsItIs_AndWithNoTaskLeftNothingGoes()
    {
        var cards = new Cards();
        Assert.That((await cards.Ask(With("Lunch?"), () => { cards.Draft.Words = "Lunch?"; cards.Yes(); })).Allowed, Is.True);
        Assert.That(cards.Edited, Is.Empty);
        // A new line is a change, so the old words don't go for it.
        Assert.That((await cards.Ask(With("Lunch? Anna"), () => { cards.Draft.Words = "Lunch?\nAnna"; cards.Yes(); })).Allowed, Is.False);
        var alone = new Cards(hasTask: false);
        Assert.That((await alone.Ask(With("Lunch?"), () => { alone.Draft.Words = "Lunch at one?"; alone.Yes(); })).Allowed, Is.False);
    }
}

/// <summary>Benson tells them outside its own bar when nobody is at the computer.</summary>
[TestFixture]
public sealed class AwayNotesTests
{
    private bool _locked;
    private long _quiet;
    private readonly List<AwayNotes.Note> _sent = [];
    private readonly List<string> _withdrawn = [];

    private AwayNotes Notes()
    {
        (_locked, _quiet) = (false, 0);
        _sent.Clear();
        _withdrawn.Clear();
        return new AwayNotes
        {
            IsLocked = () => _locked, QuietForMs = _ => _quiet, Pause = ct => Task.Delay(5, ct),
            Send = n => { lock (_sent) _sent.Add(n); }, Withdraw = _withdrawn.Add
        };
    }

    private int Count { get { lock (_sent) return _sent.Count; } }

    private static async Task Settled(AwayNotes notes)
    {
        for (int i = 0; i < 200 && notes.IsWaiting; i++) await Task.Delay(5);
    }

    [Test]
    public async Task AtTheComputerThereIsNone_AndWhenDoneItIsLookedAtOnce()
    {
        var notes = Notes();
        notes.TaskBegan();
        notes.Replied("It's sent.", isError: false);
        notes.TaskEnded();
        await Settled(notes);
        _quiet = AwayNotes.AwayAfterMs;
        await Task.Delay(40);
        Assert.That(Count, Is.Zero, "who asked for a film is there, two minutes later too");

        notes.TaskBegan();
        notes.Replied("It's sent.", isError: false);
        notes.TaskEnded();
        await Settled(notes);
        Assert.That(_sent, Is.EqualTo(new[] { new AwayNotes.Note("over", "Benson is done", "It's sent.") }));
        notes.TaskBegan();
        Assert.That(_withdrawn, Is.EqualTo(new[] { "over" }));
    }

    [Test]
    public async Task AQuestionWaitsUntilTheyAreGone_AndNeverSaysWhatTheMessageSays()
    {
        var notes = Notes();
        var card = new PendingConfirmation("Send in Slack: Anna", "Sends this message. Confirm before sending.", "See you at the clinic", IsMessage: true);
        notes.Asked(card, () => true);
        await Task.Delay(40);
        Assert.That(Count, Is.Zero);
        _quiet = AwayNotes.AwayAfterMs;
        await Settled(notes);
        Assert.That(_sent.Single(), Is.EqualTo(new AwayNotes.Note("question", "Benson needs your answer", "Send this? Slack: Anna")));
        notes.Asked(null, () => false);
        Assert.That(_withdrawn, Is.EqualTo(new[] { "question" }), "it is answered");

        _quiet = 0;
        notes.Asked(card, () => true);
        notes.Asked(null, () => false);
        _quiet = AwayNotes.AwayAfterMs;
        await Task.Delay(40);
        Assert.That(Count, Is.EqualTo(1), "answered before they left");
    }

    [Test]
    public async Task ALockedScreenSaysNothingAboutWhatItWas()
    {
        var notes = Notes();
        _locked = true;
        notes.TaskBegan();
        notes.Replied("Anna has paid.", isError: false);
        notes.GotStuck();
        notes.TaskEnded();
        await Settled(notes);
        Assert.That(_sent.Single(), Is.EqualTo(new AwayNotes.Note("over", "Benson has stopped", "")));
    }

    [Test]
    public void BensonsOwnClicksAreNobody()
    {
        // The news is 1 s old. The last input was 3 s ago, and Benson's: the user was last there five minutes ago.
        Assert.That(AwayNotes.Quiet(now: 400_000, ageMs: 1_000, anyInputAt: 397_000, theirInputAt: 100_000, saidAt: 90_000), Is.EqualTo(300_000));
        Assert.That(AwayNotes.Quiet(now: 400_000, ageMs: 1_000, anyInputAt: 397_000, theirInputAt: 100_000, saidAt: 395_000), Is.EqualTo(5_000), "what they said counts");
        Assert.That(AwayNotes.Quiet(now: 400_000, ageMs: 9_000, anyInputAt: 397_000, theirInputAt: 100_000, saidAt: 90_000), Is.EqualTo(3_000), "Benson's hands are still since the news");
    }
}
