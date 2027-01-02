using Benson.Core.Audio;
using Benson.Core.Audio.TalkOver;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;
using Piece = Benson.Tests.WritingModel.Piece;

namespace Benson.Tests;

/// <summary>"Leave site? Changes you made may not be saved.": what an app asks before it closes something. The Mac has the same tests.</summary>
[TestFixture]
public sealed class AppQuestionTests
{
    internal static readonly AppQuestion Page = new("Leave site?\nChanges you made may not be saved.", ["Cancel", "Leave"]);
    private static readonly VoiceLexicon.Resolved English = new(VoiceLexicon.BuiltIn, ["en-US"]);

    [Test]
    public void WhichButtonGoesOnAndWhichOneStays()
    {
        foreach (var (buttons, goes, stays) in new (string[], string, string)[]
        {
            (["Cancel", "Leave"], "Leave", "Cancel"), (["Leave", "Cancel"], "Leave", "Cancel"), (["Stay on Page", "Leave Page"], "Leave Page", "Stay on Page"),
            (["Cancel", "Reload"], "Reload", "Cancel"), (["Cancel", "Terminate"], "Terminate", "Cancel"), (["", "Cancel", "Quit"], "Quit", "Cancel"),
            (["Keep Editing", "Discard"], "Discard", "Keep Editing"), (["Yes", "No"], "Yes", "No"),
            // The X of the window is no third way.
            (["Close", "Leave", "Cancel"], "Leave", "Cancel"), (["Leave", "Cancel", "Close"], "Leave", "Cancel"), (["Close", "Cancel"], "Close", "Cancel")
        })
            Assert.That(new AppQuestion("", buttons).Choice, Is.EqualTo(new AppQuestion.Ways(goes, stays)), string.Join(", ", buttons));
        // Whether to save as well is for the user to say.
        foreach (string[] buttons in new string[][]
                 {
                     ["Delete", "Cancel", "Save"], ["Don\u2019t Save", "Cancel", "Save"], ["Save", "Don't Save", "Cancel", "Close"], ["Cancel", "Save"], ["OK"], ["Leave"], ["Leave", "Close"], ["Buy", "Cancel"], []
                 })
            Assert.That(new AppQuestion("", buttons).Choice, Is.Null, string.Join(", ", buttons));
    }

    [Test]
    public void AWindowThatPicksAFileAsksNothing()
    {
        Assert.That(Page.IsAsked, Is.True);
        Assert.That(new AppQuestion("You have unsaved changes.", ["Cancel", "OK"]).IsAsked, Is.True);
        Assert.That(new AppQuestion("Open\nFavourites\nDocuments", ["Cancel", "Open"]).IsAsked, Is.False);
        Assert.That(new AppQuestion("", ["Cancel", "OK"]).IsAsked, Is.False);
    }

    private static bool NeedsYes(AppQuestion question, string command) => question.NeedsYes(question.Choice!, command);

    [Test]
    public void TheUserIsAskedWhenSomethingWouldBeLost()
    {
        foreach (string command in new[] { "close this tab", "Close the tab.", "reload", "go back", "quit firefox", "" }) Assert.That(NeedsYes(Page, command), Is.True, command);
        foreach (string command in new[] { "close it without saving", "throw the draft away and close the tab" }) Assert.That(NeedsYes(Page, command), Is.False, command);

        var terminal = new AppQuestion("Do you want to terminate running processes in this window?\nClosing this window will terminate the running processes: node.", ["Cancel", "Terminate"]);
        foreach (string command in new[] { "close this window", "quit terminal", "" }) Assert.That(NeedsYes(terminal, command), Is.True, command);

        // It only wants to hear once more what it was told.
        var quit = new AppQuestion("Are you sure you want to quit?", ["Cancel", "Quit"]);
        Assert.That(NeedsYes(quit, "quit it"), Is.False);
        Assert.That(NeedsYes(quit, ""), Is.True, "nobody said so");
        var more = new AppQuestion("Quit the player?\nTwo downloads are still going on.", ["Cancel", "Quit"]);
        Assert.That(NeedsYes(more, "quit it"), Is.True, "there is something they may not know");
    }

    [Test]
    public void TheQuestionInWords()
    {
        var editor = new AppQuestion("Notepad\nDo you want to save changes to Plan?", ["Save", "Don't Save", "Cancel"]);
        Assert.That(editor.InWords, Is.EqualTo("Do you want to save changes to Plan? Save, Don't Save or Cancel?"));
        Assert.That(editor.Parts.More, Is.EqualTo("Notepad"));
        Assert.That(Page.Parts, Is.EqualTo(("Leave site?", "Changes you made may not be saved.")));
        Assert.That(new AppQuestion("", []).InWords, Is.Empty);
    }

    [Test]
    public void AfterWhichStepsAnAppMayAsk()
    {
        static ActionStep Keys(params string[] keys) => new() { Op = "hotkey", Keys = [.. keys] };
        foreach (var step in new[]
                 {
                     Keys("ctrl", "w"), Keys("ctrl", "shift", "w"), Keys("ctrl", "f4"), Keys("alt", "f4"), Keys("ctrl", "q"), Keys("ctrl", "r"), Keys("alt", "left"), Keys("ctrl+w"),
                     new ActionStep { Op = "key", Key = "f5" }, new ActionStep { Op = "ax_menu", Label = "File > Close Tab" }, new ActionStep { Op = "press", Label = "Close Tab" }, new ActionStep { Op = "press", Target = "Reload" }
                 })
            Assert.That(AppQuestion.MayFollow(step), Is.True, step.ToString());
        foreach (var step in new[]
                 {
                     Keys("ctrl", "t"), Keys("win", "w"), Keys("ctrl", "s"), new ActionStep { Op = "key", Key = "w" }, new ActionStep { Op = "press", Label = "Post" },
                     new ActionStep { Op = "type_text", Text = "close" }, new ActionStep { Op = "ax_menu", Label = "File > New Tab" }
                 })
            Assert.That(AppQuestion.MayFollow(step), Is.False, step.ToString());
        Assert.That(AppQuestion.MayFollow(new ActionStep { Op = "press", X = 40, Y = 60 }, "Quit"), Is.True);
    }

    // ---------------- the card ----------------

    private static PendingConfirmation Card(AppQuestion question)
    {
        var risk = question.Risk(question.Choice!);
        Assert.That(risk.HardBlocked, Is.False);
        return new PendingConfirmation(risk.Summary, risk.Reason, risk.Preview, Leaves: risk.Control, Stays: risk.Stays);
    }

    private static readonly PendingConfirmation Leave = new("Leave site?", "", "Changes you made may not be saved.", Leaves: "Leave", Stays: "Cancel");

    [Test]
    public void TheCardHasTheAppsWordsAndButtons()
    {
        var copy = ConfirmCopy.For(Card(Page));
        Assert.That((copy.Title, copy.Message, copy.Detail), Is.EqualTo(("Leave site?", "Changes you made may not be saved.", "")));
        Assert.That((copy.Deny, copy.Allow), Is.EqualTo(("Cancel", "Leave")));
        Assert.That(copy.SpokenAnswers(), Is.EqualTo("Say \u201Cleave\u201D or \u201Ccancel\u201D, or ask me about it."));
        Assert.That(copy.SpokenAnswers("benson"), Is.EqualTo("Say \u201CBenson, leave\u201D or \u201Ccancel\u201D."), "where a yes needs the name");
        var safari = ConfirmCopy.For(Card(new("Are you sure you want to leave this page?\nInformation you\u2019ve entered may not be saved.", ["Stay on page", "Leave page"])));
        Assert.That((safari.Deny, safari.Allow), Is.EqualTo(("Stay on page", "Leave page")));
        Assert.That(safari.SpokenAnswers(), Is.EqualTo("Say \u201Cleave\u201D or \u201Cstay\u201D, or ask me about it."), "it has one line");
        Assert.That(ConfirmCopy.For(Card(new("Discard the draft?", ["Keep Editing", "Discard"]))).SpokenAnswers(), Is.EqualTo("Say \u201Cdiscard\u201D or \u201Ckeep editing\u201D."));
        // No room for them.
        var longer = ConfirmCopy.For(Card(new("Quit?\nYour changes will be lost.", ["Cancel and go back to it", "Quit Anyway"])));
        Assert.That((longer.Deny, longer.Allow), Is.EqualTo(("Deny", "Go ahead")));
        Assert.That(longer.SpokenAnswers(), Is.EqualTo("Say \u201Cgo ahead\u201D or \u201Callow\u201D, or ask me about it."));
        Assert.That(longer.Message, Is.EqualTo("Your changes will be lost.\n\u201CGo ahead\u201D presses \u201CQuit Anyway\u201D."));
        Assert.That(ConfirmCopy.For(Card(new("You have unsaved changes.", ["Cancel", "Leave"]))).Title, Is.EqualTo("You have unsaved changes."));
    }

    /// <summary>What Benson reads out answers nothing when the microphone hears it.</summary>
    [Test]
    public void ReadingTheCardOutAnswersNothing()
    {
        foreach (var card in new[] { Card(Page), Card(new("Quit?\nTwo downloads go on.", ["Cancel", "Quit"])) })
        {
            string spoken = ConfirmCopy.For(card).Spoken;
            Assert.That(CardTalk.MaySayOutLoud(spoken, English), Is.True, spoken);
            Assert.That(card.NamesNoButton(spoken), Is.True, spoken);
            string[] words = spoken.Split(' ');
            for (int from = 0; from < words.Length; from++)
            {
                string piece = string.Join(' ', words[from..]);
                Assert.That(card.ButtonNamedIn(piece, "benson"), Is.Null, piece);
                Assert.That(VoiceTurnPolicy.IsPlainYes(piece, "benson", English, card: card), Is.False, piece);
            }
        }
        Assert.That(Leave.NamesNoButton("The text in the form would be gone."), Is.True);
        Assert.That(Leave.NamesNoButton("If you leave, the text is gone."), Is.False);
    }

    [Test]
    public void TheNameOfTheButtonIsTheAnswer()
    {
        static bool? Named(string said, PendingConfirmation card) => card.ButtonNamedIn(said, "benson");
        foreach (string said in new[] { "Leave.", "leave", "Yes, leave.", "Leave please", "Benson, leave", "leave the page", "Leave this site.", "yes, leave it", "leave anyway" }) Assert.That(Named(said, Leave), Is.True, said);
        foreach (string said in new[] { "Cancel.", "cancel please", "Benson, cancel" }) Assert.That(Named(said, Leave), Is.False, said);
        // Benson reading the question out, the opposite, or something else.
        foreach (string said in new[] { "Leave site?", "Leave site? Changes you made may not be saved.", "leave it", "don't leave", "do not leave", "leave it open", "leave and open the news", "should I leave", "believe", "yes", "" })
            Assert.That(Named(said, Leave), Is.Null, said);
        var firefox = new PendingConfirmation("", "", "", Leaves: "Leave page", Stays: "Stay on page");
        foreach (string said in new[] { "Leave page", "leave", "leave the page" }) Assert.That(Named(said, firefox), Is.True, said);
        foreach (string said in new[] { "Stay on page", "stay", "stay on this page" }) Assert.That(Named(said, firefox), Is.False, said);
        Assert.That(Named("leave", new PendingConfirmation("", "", "")), Is.Null, "no other card has it");
        Assert.That(new PendingConfirmation("", "", "", Leaves: "Leave").ButtonNamedIn("Athena, leave", "Athena"), Is.True);
    }

    /// <summary>Where Benson cannot tell what a video says from what the user says, a yes needs the name. So does the name of the button.</summary>
    [Test]
    public void WhereAYesNeedsTheNameSoDoesTheButton()
    {
        static bool IsYes(string said, bool needsName) => VoiceTurnPolicy.IsPlainYes(said, "benson", English, needsName, Leave);
        Assert.That(IsYes("leave", needsName: false), Is.True);
        Assert.That(IsYes("leave", needsName: true), Is.False);
        Assert.That(IsYes("Benson, leave", needsName: true), Is.True);
        Assert.That(IsYes("cancel", needsName: false), Is.False);
        Assert.That(VoiceTurnPolicy.IsPlainYes("leave", "benson", English), Is.False, "no other card has it");
    }

    [Test]
    public void LeaveIsNoNoAtACardAboutLeaving()
    {
        var trash = new PendingConfirmation("Delete notes.txt", "", "notes.txt");
        static bool IsNo(string said, PendingConfirmation card) => VoiceTurnPolicy.IsPlainNo(said, "benson", English, card);
        foreach (string said in new[] { "leave", "Leave it.", "yes, leave it", "leave the page", "no, leave", "no, leave it" }) Assert.That(IsNo(said, Leave), Is.False, said);
        foreach (string said in new[] { "no", "don't", "Cancel.", "no, don't leave", "do not leave", "stay", "Stay, please.", "keep it", "never mind", "stop" }) Assert.That(IsNo(said, Leave), Is.True, said);
        foreach (string said in new[] { "Leave it.", "leave that" }) Assert.That(IsNo(said, trash), Is.True, said);
        Assert.That(IsNo("stay", trash), Is.False);
        Assert.That(MessageAnswer.Read("leave it", "benson", English, leaves: "Leave").Kind, Is.EqualTo(MessageAnswerKind.Words), "that can mean either");
        Assert.That(MessageAnswer.Read("leave it", "benson", English).Kind, Is.EqualTo(MessageAnswerKind.No));
        // It is never one of the words that count at once.
        Assert.That(VoiceTurnPolicy.IsClearGoAhead("leave", "benson", English), Is.False);
    }

    [Test]
    public void OverBensonsVoiceTheNameCountsOnlyWhenItSaysNoName()
    {
        static TalkOverVerdict Verdict(string said, string reply) => TalkOverPolicy.Judge(
            new TalkOverHeard([.. said.Split(' ').Select(w => new EarlybirdWord(w, 0.95f))], 9, true, Level: -30),
            new TalkOverContext { UsualLevel = -30, IsConfirming = true, Reply = reply, Card = Leave });
        Assert.That(Verdict("cancel", "Shall I leave the page?"), Is.EqualTo(TalkOverVerdict.TakeOver));
        Assert.That(Verdict("leave", "Something there may get lost. What should I do?"), Is.EqualTo(TalkOverVerdict.Ignore), "said over the question, nothing approves it");
        Assert.That(Verdict("leave it open", "Something there may get lost. What should I do?"), Is.EqualTo(TalkOverVerdict.Ignore));
    }

    /// <summary>A card can go without an answer. That is not the user's no.</summary>
    [Test]
    public async Task OnlyTheUsersOwnNoIsOne()
    {
        var gate = new SafetyGate();
        PendingConfirmation? open = null;
        Task<bool> Ask(SafetyRisk risk) => gate.RequestVerbalConfirmationAsync(risk, true, p => open = p, _ => { }, () => { }, () => { }, _ => { }, () => { }, _ => { });
        SafetyRisk New() => Page.Risk(Page.Choice!);

        var (first, second, third) = (New(), New(), New());
        var asking = Ask(first);
        var next = Ask(second);
        Assert.That(await asking, Is.False);
        Assert.That(gate.IsTurnedDown(first), Is.False, "another card took its place");

        gate.TakeBack(first, p => open = p);
        Assert.That(open, Is.Not.Null, "it was not the one that is open");
        gate.TakeBack(second, p => open = p);
        Assert.That((await next, open, gate.IsTurnedDown(second)), Is.EqualTo((false, (PendingConfirmation?)null, false)));

        var last = Ask(third);
        gate.Answer(false, p => open = p);
        Assert.That((await last, gate.IsTurnedDown(third), gate.IsTurnedDown(second)), Is.EqualTo((false, true, false)));
    }
}

/// <summary>The look for such a question beside whatever comes next.</summary>
[TestFixture]
public sealed class QuestionLookTests
{
    private static readonly AppQuestion Page = AppQuestionTests.Page;
    private static readonly AppQuestion Editor = new("Do you want to keep this new document \u201CPlan\u201D?", ["Delete", "Cancel", "Save"]);

    /// <summary>An app, the user and a clock that runs ahead.</summary>
    private sealed class Desk
    {
        private readonly TaskCompletionSource _isWaiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private double _time;
        private int _looks;

        public Desk(double time = 0)
        {
            _time = time;
            Look = new QuestionLook(new QuestionLook.Means
            {
                Question = _ =>
                {
                    lock (this)
                    {
                        _looks++;
                        if (AnswersItself is { } at && _time >= at && Asks.Count > 0) { Asks.RemoveAt(0); AnswersItself = null; }
                        return Task.FromResult(_time >= After ? Asks.FirstOrDefault() : null);
                    }
                },
                Press = (button, asked, _) =>
                {
                    lock (this)
                    {
                        Pressed.Add(button);
                        if (IsDeaf || !asked.Equals(Asks.FirstOrDefault())) return Task.FromResult(false);
                        Asks.RemoveAt(0);
                        return Task.FromResult(true);
                    }
                },
                IsFree = () => Time >= IsBusyUntil,
                LastAsked = () => LastAsked is { } at ? DateTimeOffset.UnixEpoch.AddSeconds(at) : null,
                AsksOnCards = () => HasCards,
                Ask = async (risk, ct) =>
                {
                    lock (this)
                    {
                        Cards.Add(risk);
                        if (Answers.Count > 0) { var answer = Answers[0]; Answers.RemoveAt(0); return answer; }
                    }
                    var gone = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _isWaiting.TrySetResult();
                    using (ct.Register(() => { Dropped++; gone.TrySetResult(null); })) return await gone.Task;
                },
                Say = Said.Add,
                Note = Notes.Add,
                Now = () => DateTimeOffset.UnixEpoch.AddSeconds(Time),
                Sleep = async (seconds, ct) =>
                {
                    lock (this) _time += seconds;
                    await Task.Delay(1, ct);
                }
            });
        }

        /// <summary>What the app asks one after the other. The first comes at that time.</summary>
        public List<AppQuestion> Asks { get; init; } = [];
        public double After { get; init; } = 0.3;
        public double IsBusyUntil { get; init; }
        public double? LastAsked { get; init; }
        public bool HasCards { get; init; } = true;
        /// <summary>What the user says to each card. None: the card stays.</summary>
        public List<bool?> Answers { get; init; } = [];
        /// <summary>The user presses a button in the app itself.</summary>
        public double? AnswersItself { get; set; }
        public bool IsDeaf { get; init; }

        public QuestionLook Look { get; }
        public double Time { get { lock (this) return _time; } }
        public int Looks { get { lock (this) return _looks; } }
        public List<SafetyRisk> Cards { get; } = [];
        public List<string> Pressed { get; } = [];
        public List<string> Said { get; } = [];
        public List<string> Notes { get; } = [];
        public int Dropped { get; private set; }

        /// <summary>A card is open that nobody answers.</summary>
        public Task IsWaiting => _isWaiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
        public Task Close(string command = "close this tab") => Look.Begin(7, command).WaitAsync(TimeSpan.FromSeconds(20));
    }

    [TestCase(true, "Leave")]
    [TestCase(false, "Cancel")]
    public async Task YesPressesTheOneAndNoTheOther(bool isYes, string button)
    {
        var desk = new Desk { Asks = [Page], Answers = [isYes] };
        await desk.Close();
        Assert.That(desk.Cards.Select(c => (c.Summary, c.Preview)), Is.EqualTo(new[] { ("Leave site?", "Changes you made may not be saved.") }));
        Assert.That(desk.Pressed, Is.EqualTo(new[] { button }));
        Assert.That(desk.Notes, Is.EqualTo(new[] { $"\"Leave site?\": Benson pressed \"{button}\", because the user said {(isYes ? "yes" : "no")}" }));
        Assert.That(desk.Said, Is.Empty);
    }

    [Test]
    public async Task NothingHappensWithoutAQuestion()
    {
        var desk = new Desk();
        await desk.Close();
        Assert.That(desk.Cards.Count + desk.Pressed.Count + desk.Said.Count + desk.Notes.Count, Is.Zero);
        Assert.That(desk.Time, Is.GreaterThanOrEqualTo(QuestionLook.Seconds));
        Assert.That(desk.Looks, Is.LessThan(30));
        // One that comes much later has nothing to do with it.
        var late = new Desk { Asks = [Page], After = 5 };
        await late.Close();
        Assert.That(late.Cards, Is.Empty);
    }

    [Test]
    public async Task TheNextCommandEndsIt()
    {
        var desk = new Desk { Asks = [Page] };
        var look = desk.Close();
        await desk.IsWaiting;
        desk.Look.End();
        await look;
        Assert.That(desk.Pressed, Is.Empty, "what the app asks stays for the user");
        Assert.That(desk.Asks, Has.Count.EqualTo(1));
        Assert.That((desk.Notes.Count, desk.Dropped), Is.EqualTo((0, 1)));

        var early = new Desk { Asks = [Page] };
        look = early.Close();
        early.Look.End();
        await look;
        Assert.That(early.Cards, Is.Empty);

        // Another close begins another look, and the older one is over.
        var twice = new Desk { Asks = [Page] };
        look = twice.Close();
        await twice.IsWaiting;
        var second = twice.Close("close it without saving");
        await Task.WhenAll(look, second);
        Assert.That((twice.Cards.Count, twice.Dropped), Is.EqualTo((1, 1)));
        Assert.That(twice.Pressed, Is.EqualTo(new[] { "Leave" }));
    }

    /// <summary>It has pressed for one page and is at the next one: still the same look.</summary>
    [Test]
    public async Task TheNextCommandEndsItBetweenTwoPagesToo()
    {
        var desk = new Desk { Asks = [Page, Page], Answers = [true] };
        var look = desk.Close("quit firefox");
        await desk.IsWaiting;
        desk.Look.End();
        await look;
        Assert.That(desk.Pressed, Is.EqualTo(new[] { "Leave" }));
        Assert.That(desk.Asks, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task SomethingElseInsteadLeavesTheQuestionAlone()
    {
        var desk = new Desk { Asks = [Page], Answers = [null] };
        await desk.Close();
        Assert.That((desk.Cards.Count, desk.Pressed.Count, desk.Asks.Count), Is.EqualTo((1, 0, 1)));
    }

    [Test]
    public async Task TheCardGoesWhenTheUserAnswersInTheAppItself()
    {
        var desk = new Desk { Asks = [Page], AnswersItself = 2 };
        await desk.Close();
        Assert.That((desk.Cards.Count, desk.Dropped), Is.EqualTo((1, 1)));
        Assert.That(desk.Pressed, Is.Empty, "nothing is pressed for them");
        Assert.That(desk.Notes, Is.Empty);
    }

    [Test]
    public async Task MoreThanTwoWaysAreAskedInWords()
    {
        var desk = new Desk { Asks = [Editor] };
        await desk.Close("close this window");
        Assert.That(desk.Said, Is.EqualTo(new[] { "Do you want to keep this new document \u201CPlan\u201D? Delete, Cancel or Save?" }));
        Assert.That(desk.Cards.Count + desk.Pressed.Count, Is.Zero);
    }

    [Test]
    public async Task WithCardsSwitchedOffNothingIsLostWithoutAWord()
    {
        var desk = new Desk { Asks = [Page], HasCards = false };
        await desk.Close();
        Assert.That(desk.Said, Is.EqualTo(new[] { "Leave site? Cancel or Leave?" }));
        Assert.That(desk.Pressed, Is.Empty);
    }

    [Test]
    public async Task WhatTheyAskedForIsNotAskedTwice()
    {
        var desk = new Desk { Asks = [Page] };
        await desk.Close("close it without saving");
        Assert.That(desk.Pressed, Is.EqualTo(new[] { "Leave" }));
        Assert.That(desk.Cards, Is.Empty);
        Assert.That(desk.Notes, Is.EqualTo(new[] { "\"Leave site?\": Benson pressed \"Leave\", as the user had asked" }));
    }

    /// <summary>To quit, a browser asks for one page after the other, all in the same words.</summary>
    [Test]
    public async Task EveryPageHasItsOwnQuestion()
    {
        var desk = new Desk { Asks = [Page, Page, Page], Answers = [true, true, false] };
        await desk.Close("quit firefox");
        Assert.That(desk.Cards, Has.Count.EqualTo(3), "after a no nothing more is looked for");
        Assert.That(desk.Pressed, Is.EqualTo(new[] { "Leave", "Leave", "Cancel" }));
    }

    [Test]
    public async Task ItWaitsForItsTurn()
    {
        var desk = new Desk { Asks = [Page], Answers = [true], IsBusyUntil = 9 };
        await desk.Close();
        Assert.That(desk.Pressed, Is.EqualTo(new[] { "Leave" }));
        Assert.That(desk.Time, Is.GreaterThanOrEqualTo(9));
        // The task that went on has answered it.
        var answered = new Desk { Asks = [Page], IsBusyUntil = 9, AnswersItself = 4 };
        await answered.Close();
        Assert.That(answered.Cards, Is.Empty);
        // Or it has asked the user already, in its own words.
        var asked = new Desk { Asks = [Page], IsBusyUntil = 2, LastAsked = 1 };
        await asked.Close();
        Assert.That(asked.Cards, Is.Empty);
        // A question from before has nothing to do with this.
        var before = new Desk(time: 50) { After = 50.3, Asks = [Page], Answers = [true], LastAsked = 40 };
        await before.Close();
        Assert.That(before.Pressed, Is.EqualTo(new[] { "Leave" }));
    }

    [Test]
    public async Task AnAppThatDoesNotTakeThePressIsNoted()
    {
        var desk = new Desk { Asks = [Page], Answers = [true], IsDeaf = true };
        await desk.Close();
        Assert.That(desk.Pressed, Is.EqualTo(new[] { "Leave" }), "it is pressed once");
        Assert.That(desk.Notes, Is.EqualTo(new[] { "\"Leave site?\": the app did not take a press on \"Leave\", because the user said yes" }));
    }
}

/// <summary>The same through the whole of Benson, with a page in front that has something typed in it.</summary>
[TestFixture]
public sealed class LeavingAPageTests
{
    private static readonly AppQuestion Page = AppQuestionTests.Page;
    private const string Finished = """{"say":"","actions":[],"more_steps":false}""";
    private static Piece[] Plan(string actions) => [new(0, $$"""{"actions":[{{actions}}],"more_steps":false}""")];

    /// <param name="whenAsked">What the user does at the card. Without it, a yes with a click.</param>
    private static LoopTests.Desk Browser(Func<int, Piece[]>? answer = null, Action<LoopTests.Desk>? whenAsked = null)
    {
        var desk = new LoopTests.Desk(answer ?? (_ => [new(0, Finished)])) { WhenAsked = whenAsked ?? (d => Task.Run(() => d.Click(true))) };
        desk.App.AppName = "Firefox";
        desk.Input.WhenKeys = keys => { if (keys is "ctrl+w" or "ctrl+r" or "alt+left" or "alt+f4") desk.App.Asks = Page; };
        return desk;
    }

    private static Task Rests(LoopTests.Desk desk) => desk.Until(() => desk.State is { PendingConfirmation: null, Phase: JarvisPhase.Sleeping });

    [TestCase("close this tab", "ctrl+w")]
    [TestCase("reload", "ctrl+r")]
    [TestCase("go back", "alt+left")]
    [CancelAfter(30_000)]
    public async Task ThePageAsksAndBensonComesBackWithIt(string command, string keys)
    {
        using var desk = Browser();

        var task = await desk.Do(command);
        await desk.Until(() => desk.App.Answered.Count > 0);

        Assert.That(task.Outcome, Is.EqualTo(TaskRunOutcome.Completed), "the command is over before anything is asked");
        Assert.That(desk.Input.Hotkeys, Is.EqualTo(new[] { keys }));
        Assert.That(desk.Questions, Is.EqualTo(new[] { "Leave site?" }));
        Assert.That(desk.App.Answered, Is.EqualTo(new[] { "Leave" }));
        Assert.That(desk.Model.Requests, Is.Zero, "no model is needed for any of it");
        await Rests(desk);
    }

    [Test, CancelAfter(30_000)]
    public async Task ANoStaysOnThePage()
    {
        using var desk = Browser(whenAsked: d => Task.Run(() => d.Click(false)));

        await desk.Do("close this tab");
        await desk.Until(() => desk.App.Answered.Count > 0);

        Assert.That(desk.App.Answered, Is.EqualTo(new[] { "Cancel" }));
        await Rests(desk);
    }

    /// <summary>Told to close once more while it asks, a browser may close the page with all that was written there.</summary>
    [Test, CancelAfter(30_000)]
    public async Task WhileThePageAsksNothingMoreIsPressed()
    {
        using var desk = Browser();
        desk.App.Asks = Page;

        await desk.Do("close this tab");
        await desk.Until(() => desk.App.Answered.Count > 0);

        Assert.That(desk.Input.Hotkeys, Is.Empty);
        Assert.That(desk.Questions, Has.Count.EqualTo(1), "it says what the page wants");
    }

    /// <summary>Firefox draws the question in its window. Benson has seen it there, so it looks once more before it closes over it.</summary>
    [Test, CancelAfter(30_000)]
    public async Task AQuestionThatWasLeftOpenIsNotClosedOver()
    {
        int left = 0;
        using var desk = Browser(whenAsked: d => Task.Run(() => { d.Brain.ClearSession(); Interlocked.Increment(ref left); }));
        desk.App.AsksInItsWindow = true;

        // A command that comes before the card is gone would be stopped with it.
        await desk.Do("close this tab");
        await desk.Until(() => Volatile.Read(ref left) == 1);
        await Rests(desk);
        await desk.Do("close this tab");
        await desk.Until(() => Volatile.Read(ref left) == 2);
        await Rests(desk);
        Assert.That(desk.Questions, Has.Count.EqualTo(2));
        Assert.That(desk.Input.Hotkeys, Is.EqualTo(new[] { "ctrl+w" }), "it still asks");

        // The user has answered it there.
        desk.App.Asks = null;
        desk.Input.WhenKeys = null;
        await desk.Do("close this tab");
        await desk.Until(() => desk.Input.Hotkeys.Count == 2);
        Assert.That(desk.App.Answered, Is.Empty);
    }

    /// <summary>The next command does not wait for it, and what the page asks stays for the user.</summary>
    [Test, CancelAfter(30_000)]
    public async Task TheNextCommandComesFirst()
    {
        using var desk = Browser(whenAsked: d => Task.Run(() => d.Brain.HandleUserCommand("next tab")));

        await desk.Do("close this tab");
        await desk.Until(() => desk.Input.Hotkeys.Count == 2);
        await Rests(desk);
        await Task.Delay(300);

        Assert.That(desk.Input.Hotkeys, Is.EqualTo(new[] { "ctrl+w", "ctrl+tab" }));
        Assert.That(desk.App.Answered, Is.Empty);
        Assert.That((desk.Questions.Count, desk.App.Asks), Is.EqualTo((1, Page)));
    }

    [Test, CancelAfter(30_000)]
    public async Task ANewSessionOrStopTakesTheCardAway()
    {
        foreach (Action<LoopTests.Desk> over in new Action<LoopTests.Desk>[] { d => d.Brain.ClearSession(), d => d.Brain.EmergencyStop(), d => d.Answer(false) })
        {
            using var desk = Browser(whenAsked: d => Task.Run(() => over(d)));
            await desk.Do("close this tab");
            await desk.Until(() => !desk.Questions.IsEmpty);
            await Rests(desk);
            await Task.Delay(100);
            Assert.That(desk.App.Answered, Is.Empty, "nobody has answered the page");
        }
    }

    /// <summary>Typed words never allow what is on a card, but they can turn it down, also when no task is going on.</summary>
    [Test, CancelAfter(30_000)]
    public async Task ATypedNoIsOne()
    {
        using var desk = Browser(whenAsked: d => Task.Run(() => d.Brain.InjectSteeringNote("no, stay")));

        await desk.Do("close this tab");
        await desk.Until(() => desk.App.Answered.Count > 0);

        Assert.That(desk.App.Answered, Is.EqualTo(new[] { "Cancel" }));
        Assert.That(desk.Model.Requests, Is.Zero);
    }

    [Test, CancelAfter(30_000)]
    public async Task SomethingElseAtTheCardIsDoneInstead()
    {
        using var desk = Browser(
            // What the words at the card mean comes first: something is to be done.
            n => [new(0, n == 1 ? """{"actions":[],"more_steps":true}""" : """{"say":"Here is your day.","actions":[],"more_steps":false}""")],
            d => Task.Run(() => d.Brain.InjectSteeringNote("actually, show me my day")));

        await desk.Do("close this tab");
        await desk.Until(() => desk.Replies.Contains("Here is your day."));
        await Rests(desk);

        Assert.That(desk.App.Answered, Is.Empty, "that is no answer to the page");
        Assert.That(desk.Model.Asked(2), Does.Contain("actually, show me my day"));
    }

    /// <summary>The page asks after the last step of the model, when the task is over.</summary>
    [Test, CancelAfter(30_000)]
    public async Task AfterTheModelsLastStepToo()
    {
        using var desk = Browser(n => n == 1 ? Plan("""{"op":"hotkey","keys":["ctrl","w"]}""") : [new(0, Finished)]);

        await desk.Do("I am done with the page about cats, you can close that one");
        await desk.Until(() => desk.App.Answered.Count > 0);

        Assert.That(desk.Questions, Is.EqualTo(new[] { "Leave site?" }));
        Assert.That(desk.App.Answered, Is.EqualTo(new[] { "Leave" }));
        await Rests(desk);
    }

    [Test, CancelAfter(30_000)]
    public async Task WhoeverSaidToLoseItIsNotAsked()
    {
        using var desk = Browser(n => n == 1 ? Plan("""{"op":"hotkey","keys":["ctrl","w"]}""") : [new(0, Finished)]);

        await desk.Do("close the page about cats without saving");
        await desk.Until(() => desk.App.Answered.Count > 0);

        Assert.That(desk.Questions, Is.Empty);
        Assert.That(desk.App.Answered, Is.EqualTo(new[] { "Leave" }));
    }

    /// <summary>What a page with nothing typed in it needs: the keys, and not a moment more.</summary>
    [Test, CancelAfter(30_000)]
    public async Task APageThatAsksNothingClosesAsFastAsBefore()
    {
        using var desk = Browser();
        desk.Input.WhenKeys = null;

        await desk.Do("next tab");
        long before = Environment.TickCount64;
        desk.Brain.HandleUserCommand("close this tab");
        await desk.Until(() => desk.Input.Hotkeys.Count == 2);
        long took = desk.Input.HotkeyAt - before;
        await desk.Until(() => !desk.Brain.HasRunningTask);
        long over = Environment.TickCount64 - before;
        await Rests(desk);

        Assert.That(took, Is.LessThan(500));
        Assert.That(over, Is.LessThan(1_000), "the look for a question goes on beside the next command");
        Assert.That(desk.Questions, Is.Empty);
    }
}
