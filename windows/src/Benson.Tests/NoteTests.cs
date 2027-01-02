using System.Text.Json;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Networking;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Ramble mode and call notes: what starts and ends them, what is written down, and what the card is made of.</summary>
[TestFixture]
public sealed class NoteTests
{
    private static JsonElement Examples()
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
        {
            if (Path.Combine(at.FullName, "Tests", "Shared", "notes.json") is var path && File.Exists(path)) return JsonDocument.Parse(File.ReadAllText(path)).RootElement;
        }
        throw new FileNotFoundException("notes.json");
    }

    private static List<string> List(string name) => [.. Examples().GetProperty(name).EnumerateArray().Select(static e => e.GetString()!)];

    [Test]
    public void ItStartsWhenAskedInPlainWords() => Assert.Multiple(() =>
    {
        foreach (string said in List("starts")) Assert.That(NoteOrders.Starts(said), Is.True, said);
        foreach (string said in List("startsNot")) Assert.That(NoteOrders.Starts(said), Is.False, said);
        foreach (string said in List("mayStart")) Assert.That(NoteOrders.MayStart(said), Is.True, said);
        foreach (string said in List("mayStartNot")) Assert.That(NoteOrders.MayStart(said), Is.False, said);
    });

    [Test]
    public void OnlyAnOrderEndsIt_EverythingElseIsANote() => Assert.Multiple(() =>
    {
        foreach (var e in Examples().GetProperty("orders").EnumerateArray())
        {
            string said = e.GetProperty("said").GetString()!;
            Assert.That(NoteOrders.Read(said)?.ToString().ToLowerInvariant(), Is.EqualTo(e.GetProperty("is").GetString()), said);
        }
    });

    [Test]
    public void TheAnswerBecomesTheCard() => Assert.Multiple(() =>
    {
        foreach (var e in Examples().GetProperty("summaries").EnumerateArray())
        {
            string answer = e.GetProperty("answer").GetString()!;
            var summary = NoteSummary.Read(answer);
            Assert.That(summary?.InWords(), Is.EqualTo(e.GetProperty("words").GetString()), answer);
            Assert.That(summary?.Plan.Where(static t => t.Who is null).Select(static t => t.Text) ?? [],
                Is.EqualTo(e.GetProperty("mine").EnumerateArray().Select(static m => m.GetString())), answer);
        }
    });

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Test]
    public void TheOthersAreToldApartByTheirVoices_WhereThatIsClear() => Assert.Multiple(() =>
    {
        foreach (var e in Examples().GetProperty("voices").EnumerateArray())
        {
            List<CallerVoice.Heard?> lines = [.. e.GetProperty("lines").EnumerateArray().Select(static l => l.ValueKind == JsonValueKind.Null ? null
                : new CallerVoice.Heard([.. l.EnumerateArray().Take(3).Select(static x => x.GetSingle())], l[3].GetDouble()))];
            Assert.That(NoteVoices.People(lines), Is.EqualTo(e.GetProperty("people").EnumerateArray().Select(static p => p.GetInt32())), e.GetProperty("why").GetString());
        }
    });

    [Test]
    public void LinesOfOnePersonStandTogetherUnderTheirName_AndTheSummaryIsToldSo()
    {
        var book = new NoteBook();
        CallerVoice.Heard anna = new([1, 0], 12), ben = new([0, 1], 12), either = new([1, 1], 1);
        book.Add(NoteBook.You, "Who does what?", S(0), S(2));
        book.Add(NoteBook.Others, "I do the slides.", S(2), S(14), anna);
        book.Add(NoteBook.Others, "By Friday.", S(15), S(27), anna);
        book.Add(NoteBook.Others, "Then I call the printer.", S(28), S(40), ben);
        book.Add(NoteBook.Others, "Good.", S(41), S(42), either);
        book.TellOthersApart();
        Assert.Multiple(() =>
        {
            Assert.That(book.InWords(), Is.EqualTo("[0:00] You: Who does what?\n[0:02] Person 1: I do the slides. By Friday.\n[0:28] Person 2: Then I call the printer.\n[0:41] Others: Good."));
            Assert.That(book.AreToldApart, Is.True);
            Assert.That(book.Lines().Select(static l => l.Voice), Is.All.Null, "what the voices were told by is not kept");
            var route = new SideRequest.Route(SideRequest.Api.Chat, "model", string.Empty);
            Assert.That(NoteWriter.Request(route, "notes", isCall: true, areToldApart: true).Instructions, Is.EqualTo(NoteWriter.Call + NoteWriter.People));
            Assert.That(NoteWriter.Request(route, "notes", isCall: true).Instructions, Is.EqualTo(NoteWriter.Call));
        });
    }

    [Test]
    public async Task OnlyTheOthersAreTold_FromTheSoundOfEachSaying()
    {
        int asked = 0;
        double now = 0;
        Queue<string> words = new(["Good morning.", "Hello to you too.", "Shall we begin?", "Yes please."]);
        var notes = new NoteTaking((_, _) => Task.FromResult(words.Dequeue()), () => S(Volatile.Read(ref now)), "benson", static _ => { }, isCall: true,
            voiceOf: _ => new(Interlocked.Increment(ref asked) % 2 == 1 ? [1, 0] : [0, 1], 12));
        NoteEar mine = notes.Ear(NoteBook.You), theirs = notes.Ear(NoteBook.Others);
        foreach (var ear in new[] { theirs, theirs, mine, theirs })
        {
            for (int i = 0; i < 100; i++)
            {
                Volatile.Write(ref now, now + 0.02);
                var sound = new short[320];
                if (i < 50) for (int k = 0; k < sound.Length; k++) sound[k] = (short)(4_000 * Math.Sin(k * 0.2));
                ear.Hear(sound);
            }
        }
        var book = await notes.EndAsync();
        Assert.That(book.Lines().Select(static l => l.Who), Is.EqualTo(new[] { "Person 1", "Person 2", "You", "Person 1" }));
        Assert.That(asked, Is.EqualTo(3));
    }

    [Test]
    public void OnePersonNeedsNoName_AndAPauseToThinkIsNoNewLineUntilItIsLong()
    {
        var book = new NoteBook();
        book.Add(NoteBook.You, " So the launch. ", S(2), S(4));
        book.Add(NoteBook.You, "It has to be March.", S(7), S(9));
        book.Add(NoteBook.You, "And the printer.", S(65), S(67));
        book.Add(NoteBook.You, "  ", S(70), S(71));
        Assert.That(book.InWords(), Is.EqualTo("[0:02] So the launch. It has to be March.\n[1:05] And the printer."));
    }

    [Test]
    public void WhatIsWrittenDownLateStillStandsWhereItWasSaid()
    {
        var book = new NoteBook();
        Assert.That(book.IsEmpty, Is.True);
        book.Add(NoteBook.You, "Can you send the prices?", S(3_600), S(3_602));
        book.Add(NoteBook.You, "Great.", S(3_606), S(3_607));
        book.Add(NoteBook.Others, "Yes, tomorrow.", S(3_603), S(3_605));
        Assert.That(book.InWords(), Is.EqualTo("[1:00:00] You: Can you send the prices?\n[1:00:03] Others: Yes, tomorrow.\n[1:00:06] You: Great."));
        Assert.That(book.IsEmpty, Is.False);
    }

    /// <summary>Notes with a made-up microphone: a tone is speech, and each saying is "written down" as the next of these words.</summary>
    private sealed class Room
    {
        private const int Frame = 320;
        private readonly Queue<Func<string>> _words;
        private double _now;
        public List<NoteOrder> Orders { get; } = [];
        public List<double> Lengths { get; } = [];
        public NoteTaking Notes { get; }
        public NoteEar Mine { get; }
        public NoteEar Theirs { get; }

        public Room(params Func<string>[] words)
        {
            _words = new(words);
            Notes = new((sound, _) =>
            {
                Lengths.Add(sound.Length / 16_000.0);
                return Task.FromResult(_words.Dequeue()());
            }, () => TimeSpan.FromSeconds(_now), "benson", Orders.Add);
            (Mine, Theirs) = (Notes.Ear(NoteBook.You), Notes.Ear(NoteBook.Others));
        }

        public Room Hear(NoteEar? ear, double seconds)
        {
            for (int i = 0; i < seconds * 50; i++)
            {
                _now += 0.02;
                foreach (var e in new[] { Mine, Theirs })
                {
                    var sound = new short[Frame];
                    if (e == ear) for (int k = 0; k < Frame; k++) sound[k] = (short)(4_000 * Math.Sin(k * 0.2));
                    e.Hear(sound);
                }
            }
            return this;
        }

        public Room Quiet(double seconds) => Hear(null, seconds);
    }

    [Test]
    public async Task EachSayingIsWrittenDown_AlsoTheOneUnderWayAtTheEnd()
    {
        var room = new Room(() => "First the hall.", () => "Then the printer.");
        room.Quiet(1).Hear(room.Mine, 2).Quiet(6).Hear(room.Mine, 1.5);
        Assert.That((await room.Notes.EndAsync()).InWords(), Is.EqualTo("[0:00] First the hall.\n[0:08] Then the printer."));
        Assert.That(room.Lengths[0], Is.EqualTo(3).Within(0.1), "a little before it, and the pause that ended it");
        room.Hear(room.Mine, 2);
        Assert.That(room.Lengths, Has.Count.EqualTo(2), "it hears no more");
    }

    [Test]
    public async Task WhoeverTalksWithoutAPauseIsCutAtTheNextBreath_AndLosesNothing()
    {
        var room = new Room(() => "one", () => "two", () => "three", () => "four");
        room.Hear(room.Mine, 13).Quiet(0.4).Hear(room.Mine, 40).Quiet(1);
        Assert.That((await room.Notes.EndAsync()).InWords(), Is.EqualTo("[0:00] one two three four"));
        Assert.That(room.Lengths.Sum(), Is.GreaterThanOrEqualTo(53.4));
        Assert.That(room.Lengths.Max(), Is.LessThanOrEqualTo(NoteEar.Longest + 0.1));
    }

    [Test]
    public async Task AClickIsNoSaying()
    {
        var room = new Room();
        room.Quiet(1).Hear(room.Mine, 0.06).Quiet(2);
        Assert.That((await room.Notes.EndAsync()).IsEmpty, Is.True);
    }

    [Test]
    public async Task TheOrderToEndIsNoNote_AndSomebodyElseCannotGiveIt()
    {
        var room = new Room(() => "stop", () => "Benson, what time is it?", () => "We are nearly there.", () => "Ramble mode off.");
        room.Hear(room.Theirs, 1).Quiet(5).Hear(room.Mine, 1).Quiet(5).Hear(room.Mine, 1).Quiet(5).Hear(room.Mine, 1).Quiet(1);
        Assert.That((await room.Notes.EndAsync()).InWords(), Is.EqualTo("[0:00] Others: stop\n[0:11] You: We are nearly there."));
        Assert.That(room.Orders, Is.EqualTo(new[] { NoteOrder.Done }));
    }

    [Test]
    public async Task WhatCouldNotBeWrittenDownIsTriedAgain_AndThenLeavesAMark()
    {
        static string Fails() => throw new InvalidOperationException();
        var room = new Room(Fails, () => "Second time lucky.", Fails, Fails);
        room.Hear(room.Mine, 1).Quiet(6).Hear(room.Mine, 1).Quiet(1);
        Assert.That((await room.Notes.EndAsync()).InWords(), Is.EqualTo($"[0:00] Second time lucky.\n[0:06] {NoteTaking.Unclear}"));
    }

    // ---------------- from "ramble mode" to the card ----------------

    private const string Launch = "{\"title\":\"Launch\",\"summary\":\"It moves to March.\",\"mine\":[\"Tell the printer\"],\"others\":[{\"who\":\"Anna\",\"task\":\"Send the prices\"}],\"open\":[]}";

    private sealed class Mic : IAudioCaptureService
    {
        public event Action<float[], short[]>? AudioFrameCaptured16k;
        public bool IsRunning => true;
        public bool IsHeard => AudioFrameCaptured16k is not null;
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }

        /// <summary>One saying: the end of the notes closes it, so nobody has to wait for a pause.</summary>
        public void Talk(double seconds = 1)
        {
            for (int i = 0; i < seconds * 50; i++)
            {
                var sound = new short[320];
                for (int k = 0; k < sound.Length; k++) sound[k] = (short)(4_000 * Math.Sin(k * 0.2));
                AudioFrameCaptured16k?.Invoke([], sound);
            }
        }
    }

    private static async Task Until(Func<bool> isSo, string what)
    {
        for (int i = 0; i < 400 && !isSo(); i++) await Task.Delay(10);
        Assert.That(isSo(), Is.True, what);
    }

    private static LoopTests.Desk Desk(Mic mic, List<SideRequest> asked, string said = "So it has to be March.", string? answer = Launch)
    {
        var desk = new LoopTests.Desk(static _ => []);
        desk.Brain.Microphone = mic;
        desk.State.IsWakeListeningEnabled = true;
        desk.Brain.ToDos = new ToDoList();
        desk.Brain.WritesDown = (_, _) => Task.FromResult(said);
        desk.Brain.AskAside = (request, _) =>
        {
            asked.Add(request);
            return answer is null ? throw new HttpRequestException("no network") : Task.FromResult(new SideRequest.Reply(answer));
        };
        return desk;
    }

    [Test]
    public async Task ItListensQuietly_AndThenShowsTheSummary_WithTheUsersTasksOnTheirList()
    {
        List<SideRequest> asked = [];
        var mic = new Mic();
        using var desk = Desk(mic, asked);
        desk.Brain.HandleUserCommand("ramble mode");
        Assert.That(desk.State.Notes?.Text, Is.EqualTo("Taking notes"));
        mic.Talk();
        desk.Brain.HandleUserCommand("I'm done");
        await Until(() => desk.State.NoteCard is not null, "the card");
        var card = desk.State.NoteCard!;
        Assert.Multiple(() =>
        {
            Assert.That(card.Words, Is.EqualTo("# Launch\n\nIt moves to March.\n\n## To do\n\n- Tell the printer\n- Anna: Send the prices\n"));
            Assert.That(card.Whole, Does.Contain("## What was said\n\n[0:00] So it has to be March."));
            Assert.That(desk.Brain.ToDos!.Copy().Select(static t => t.Text), Is.EqualTo(new[] { "Tell the printer" }), "Anna's task is not the user's");
            Assert.That(card.ToDos, Is.EqualTo(1));
            Assert.That(asked.Single().Text, Is.EqualTo("[0:00] So it has to be March."));
            Assert.That(desk.State.Notes, Is.Null);
            Assert.That(desk.Brain.IsTakingNotes, Is.False);
            Assert.That(mic.IsHeard, Is.False, "nobody listens for the notes any more");
        });
    }

    /// <summary>Seen live: the check before a step took it for something to remember, and asked.</summary>
    [TestCase("I want to think out loud for a bit, just listen and sum it up when I'm done", true)]
    [TestCase("what does the page say", false)]
    public async Task TheModelBeginsIt_WithoutAQuestion_AndOnlyWhenTheUsersWordsAskForIt(string said, bool begins)
    {
        using var desk = new LoopTests.Desk(static _ => [new(0, "{\"say\":\"\",\"actions\":[{\"op\":\"remember\",\"kind\":\"ramble\",\"text\":\"the launch\"}],\"done\":true}")]);
        desk.Brain.Microphone = new Mic();
        desk.State.IsWakeListeningEnabled = true;
        desk.Brain.WritesDown = static (_, _) => Task.FromResult("So.");
        await desk.Do(said);
        Assert.That(desk.Model.Asked(1).Contains(JarvisOrchestrator.NoteHint), Is.EqualTo(begins));
        Assert.That(desk.Questions, Is.Empty);
        Assert.That(desk.Brain.IsTakingNotes, Is.EqualTo(begins));
    }

    [Test]
    public async Task WithoutTheModelTheNotesThemselvesAreShown()
    {
        List<SideRequest> asked = [];
        var mic = new Mic();
        using var desk = Desk(mic, asked, answer: null);
        desk.Brain.HandleUserCommand("take notes while I talk");
        mic.Talk();
        desk.Brain.TellNotes(NoteOrder.Done);
        await Until(() => desk.State.NoteCard is not null, "the card");
        Assert.That(asked, Has.Count.EqualTo(2), "it is asked once more");
        Assert.That(desk.State.NoteCard!.Words, Is.EqualTo("[0:00] So it has to be March."));
    }

    [Test]
    public async Task ThrownAwayMeansGone_AndNothingLeavesTheComputer()
    {
        List<SideRequest> asked = [];
        var mic = new Mic();
        using var desk = Desk(mic, asked);
        desk.Brain.HandleUserCommand("ramble mode");
        mic.Talk();
        desk.Brain.HandleUserCommand("cancel");
        await Until(() => desk.State.Notes is null, "it is over");
        Assert.That(asked, Is.Empty);
        Assert.That(desk.State.NoteCard, Is.Null);
        Assert.That(desk.Replies, Does.Contain("OK, I threw the notes away."));
    }

    [Test]
    public async Task TheUserCanEndItInTheMiddleOfTheTalking()
    {
        List<SideRequest> asked = [];
        var mic = new Mic();
        using var desk = Desk(mic, asked, said: "Ramble mode off.");
        desk.Brain.HandleUserCommand("ramble mode");
        mic.Talk(29);
        await Until(() => desk.State.Notes is null, "it is over");
        Assert.That(desk.Replies, Does.Contain("I didn\u2019t hear anything, so there are no notes."));
    }

    [Test]
    public async Task SwitchedOff_ItIsDone()
    {
        var mic = new Mic();
        using var desk = Desk(mic, []);
        desk.Brain.HandleUserCommand("ramble mode");
        mic.Talk();
        desk.State.IsWakeListeningEnabled = false;
        desk.Brain.LookAtCall(new CallTurns(), new(), TimeSpan.Zero);
        await Until(() => desk.State.NoteCard is not null, "the card");
        Assert.That(desk.Brain.IsTakingNotes, Is.False);
    }

    [Test]
    public void MutedItHearsNothing_SoItDoesNotStart()
    {
        var mic = new Mic();
        using var desk = Desk(mic, []);
        desk.State.IsMuted = true;
        desk.Brain.HandleUserCommand("ramble mode");
        Assert.That(desk.Brain.IsTakingNotes, Is.False);
        Assert.That(desk.State.Notes, Is.Null);
        Assert.That(mic.IsHeard, Is.False);
    }

    [Test]
    public async Task WhileTheCardIsThere_TheModelKnowsWhatStandsOnIt_AndCanSaveAndCloseIt()
    {
        List<string> printed = [];
        using var desk = new LoopTests.Desk(turn => turn switch
        {
            1 => [new(0, "{\"say\":\"\",\"actions\":[{\"op\":\"remember\",\"kind\":\"notes\",\"text\":\"save\"}],\"done\":true}")],
            _ => [new(0, "{\"say\":\"\",\"actions\":[{\"op\":\"remember\",\"kind\":\"notes\",\"text\":\"close\"}],\"done\":true}")]
        });
        string folder = Directory.CreateTempSubdirectory("benson-notes-").FullName;
        try
        {
            // It is saved already, so nothing gets into the documents of whoever runs the tests.
            desk.Brain.PrintsNotes = (_, path) => { printed.Add(path); return Task.FromResult(true); };
            desk.State.NoteCard = new(new("Launch", "It moves to March.", [new("Tell the printer")], []), "[0:00] So.", false, DateTimeOffset.Now, SavedAs: Path.Combine(folder, "x.pdf"));
            File.WriteAllText(Path.Combine(folder, "x.pdf"), "%PDF");
            await desk.Do("save that as a PDF");
            Assert.That(desk.Model.Asked(1), Does.Contain("NOTES on a card under your bar").And.Contain("It moves to March."));
            Assert.That(printed, Is.Empty);
            desk.Brain.HandleUserCommand("close it");
            await desk.Until(() => desk.State.NoteCard is null);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Test]
    public async Task ItIsSavedAsAPdf_AndAsTextWhereNoneCanBeMade()
    {
        string folder = Directory.CreateTempSubdirectory("benson-notes-").FullName;
        try
        {
            var card = new NoteCard(new("Launch <1>", "Short & sweet.", [new("Call", null), new("Pay", "Anna")], ["Who?"]), "[0:00] Hello.", false, DateTimeOffset.Now);
            string pdf = (await NoteFile.SaveAsync(card, static async (_, path) => { await File.WriteAllTextAsync(path, "%PDF"); return true; }, folder))!;
            Assert.That(Path.GetExtension(pdf), Is.EqualTo(".pdf"));
            Assert.That(Path.GetExtension(await NoteFile.SaveAsync(card, static (_, _) => throw new InvalidOperationException(), folder)), Is.EqualTo(".md"));
            Assert.That(Path.GetExtension(await NoteFile.SaveAsync(card, null, folder)), Is.EqualTo(".md"));
            string page = NoteFile.Html(card);
            Assert.That(page, Does.Contain("<h1>Launch &lt;1&gt;</h1>").And.Contain("<h2>To do</h2><ul><li>Call</li><li>Anna: Pay</li></ul><h2>Still open</h2><ul><li>Who?</li></ul><h2>What was said</h2><p>[0:00] Hello.</p>"));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Test]
    public void AFileIsNeverWrittenOver_AndItsNameStaysInTheFolder()
    {
        string folder = Directory.CreateTempSubdirectory("benson-notes-").FullName;
        try
        {
            var card = new NoteCard(new("../../a: b?", "Short.", [], []), "[0:00] Hello.", false, new(2026, 12, 31, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 31, 12, 0, 0))));
            string first = NoteFile.Save(card, folder)!, second = NoteFile.Save(card, folder)!;
            Assert.That(Path.GetFileName(first), Is.EqualTo("a b, 31 Dec 2026.md"));
            Assert.That(Path.GetFileName(second), Is.EqualTo("a b, 31 Dec 2026 2.md"));
            Assert.That(Path.GetDirectoryName(first), Is.EqualTo(folder));
            Assert.That(File.ReadAllText(first), Is.EqualTo("# ../../a: b?\n\nShort.\n\n## What was said\n\n[0:00] Hello.\n"));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    // ---------------- calls ----------------

    [Test]
    public void ACallsNotesBeginAndEndWithIt_AndAnInterruptionIsNoEnd()
    {
        var calls = new CallTurns();
        CallTurn At(double seconds, bool isInCall, bool isNoting) => calls.Turn(isInCall, isNoting, TimeSpan.FromSeconds(seconds));
        Assert.That(At(0, false, false), Is.EqualTo(CallTurn.None));
        Assert.That(At(4, true, false), Is.EqualTo(CallTurn.Begin));
        Assert.That(At(6, true, true), Is.EqualTo(CallTurn.None));
        Assert.That(At(8, false, true), Is.EqualTo(CallTurn.None), "maybe only the network");
        Assert.That(At(12, true, true), Is.EqualTo(CallTurn.None));
        Assert.That(At(14, false, true), Is.EqualTo(CallTurn.None));
        Assert.That(At(20, false, true), Is.EqualTo(CallTurn.End));
        Assert.That(At(24, true, false), Is.EqualTo(CallTurn.Begin), "the next call");
        Assert.That(At(26, true, true), Is.EqualTo(CallTurn.None));
        Assert.That(At(28, true, false), Is.EqualTo(CallTurn.None), "the user has ended them, so they stay ended");
    }

    [Test]
    public void ATaskThatOnlyOthersSpokeOf_IsNotInTheUsersWords()
    {
        var book = new NoteBook();
        book.Add(NoteBook.Others, "Please open the page with the forms and fill them in.", S(1), S(4));
        book.Add(NoteBook.You, "Sure. And I'm ordering the tiles today.", S(9), S(12));
        Assert.That(book.IsInOwnWords("Order the tiles today"), Is.True);
        Assert.That(book.IsInOwnWords("Fill in the forms on the page"), Is.False);
    }

    [Test]
    public void WhatTheMicrophoneHearsOfTheOthers_IsNotTheUsers()
    {
        static NoteBook Book(params (double From, double To, string Who, string Text)[] lines)
        {
            var book = new NoteBook();
            foreach (var (from, to, who, text) in lines) book.Add(who, text, TimeSpan.FromSeconds(from), TimeSpan.FromSeconds(to));
            return book;
        }
        // Heard a little later, not quite in the same words, and the user's own answer after it.
        Assert.That(Book((1.2, 5.4, "You", "The quote for the roof came at nine thousand"), (1, 5, "Others", "The quote for the roof came in at nine thousand."), (5.6, 7, "You", "The quote is too high.")).InWords(),
            Is.EqualTo("[0:01] Others: The quote for the roof came in at nine thousand.\n[0:05] You: The quote is too high."));
        // The user talks over them, in words of their own.
        Assert.That(Book((1, 6, "Others", "We could move it to June or July."), (2, 5, "You", "No, that is far too late for me.")).InWords(), Does.Contain("You: No, that is far too late"));
        // The same words later are an answer.
        Assert.That(Book((1, 2, "Others", "On Friday?"), (6, 7, "You", "On Friday.")).InWords(), Does.EndWith("You: On Friday."));
        Assert.That(Book((1, 2, "Others", "Stop."), (1.3, 2.2, "You", "Stop.")).Words, Is.EqualTo(1));
    }

    [Test]
    public async Task InACallBothSidesAreWrittenDown_StopIsNoOrder_AndTheEndOfTheCallShowsTheSummary()
    {
        List<SideRequest> asked = [];
        var mic = new Mic();
        Action<short[]>? played = null;
        bool isInCall = true, isLetGo = false;
        int said = 0;
        string[] words = ["Stop.", "I will tell the printer myself, by five today.", "Fine. Anna sends the prices tomorrow, and the hall is still open."];
        using var desk = Desk(mic, asked);
        desk.Brain.WritesDown = (_, _) => Task.FromResult(words[Interlocked.Increment(ref said) - 1]);
        desk.Brain.HearsTheComputer = heard => { played = heard; return new Gone(() => isLetGo = true); };
        desk.State.TakesNotesInCalls = true;
        desk.Brain.WatchCalls(() => isInCall);
        await Until(() => desk.State.Notes is { IsCall: true }, "it begins by itself");
        Assert.That(desk.Replies, Is.Empty, "and says nothing in the call");
        mic.Talk();
        await Until(() => said == 1, "the first saying");
        Assert.That(desk.Brain.IsTakingNotes, Is.True);
        mic.Talk();
        await Until(() => said == 2, "the second");
        for (int i = 0; i < 50; i++) played!([.. Enumerable.Range(0, 320).Select(static k => (short)(4_000 * Math.Sin(k * 0.2)))]);
        await Until(() => said == 3, "the others, though no sound comes after it");
        isInCall = false;
        for (int i = 0; i < 1_500 && desk.State.NoteCard is null; i++) await Task.Delay(10);
        Assert.That(desk.State.NoteCard, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(asked.Single().Text, Does.Match(@"^\[0:0\d\] You: Stop\. I will tell the printer myself, by five today\.\n\[0:0\d\] Others: Fine\."));
            Assert.That(asked.Single().Instructions, Does.StartWith("The user was in a call"));
            Assert.That(desk.Brain.ToDos!.Copy().Select(static t => t.Text), Is.EqualTo(new[] { "Tell the printer" }));
            Assert.That(isLetGo, Is.True, "the computer's sound is let go");
            Assert.That(desk.State.Notes, Is.Null);
        });
    }

    private sealed class Gone(Action when) : IDisposable { public void Dispose() => when(); }

    [Test]
    public void WithoutTheSettingACallIsLeftAlone()
    {
        var mic = new Mic();
        using var desk = Desk(mic, []);
        var calls = new CallTurns();
        desk.Brain.LookAtCall(calls, new(), TimeSpan.FromSeconds(1));
        Assert.That(desk.State.TakesNotesInCalls, Is.False);
        Assert.That(calls.IsOn, Is.False);
        Assert.That(mic.IsHeard, Is.False);
    }

    // ---------------- the shortcut ----------------

    [Test]
    public async Task TheShortcutTakesNotesOfThisCallOnly_AndNobodyHearsIt()
    {
        var mic = new Mic();
        using var desk = Desk(mic, []);
        desk.Brain.WritesDown = (_, _) => Task.FromResult("We moved the launch to March and I will tell the printer today, before five.");
        desk.Brain.WatchCalls(() => true);
        await desk.Brain.NotesKeyPressedAsync();
        Assert.Multiple(() =>
        {
            Assert.That(desk.State.Notes, Is.EqualTo(new NoteSign(IsCall: true)));
            Assert.That(desk.State.TakesNotesInCalls, Is.False, "for this call only");
            Assert.That(desk.Replies, Is.Empty, "the bar shows it, and nothing is said");
        });
        mic.Talk();
        await Task.Delay(50);
        await desk.Brain.NotesKeyPressedAsync();
        await Until(() => desk.State.NoteCard is not null, "the second press brings the summary");
        Assert.That(desk.State.NoteCard!.IsCall, Is.True);
        Assert.That(desk.Brain.IsTakingNotes, Is.False);
        desk.State.NoteCard = null;
        desk.State.IsMuted = true;
        await desk.Brain.NotesKeyPressedAsync();
        Assert.That(desk.Brain.IsTakingNotes, Is.False);
        Assert.That(desk.State.ReplyText, Is.Not.Null, "a key that does nothing says why");
    }

    [Test]
    public async Task OutsideACallTheShortcutIsRambleMode()
    {
        using var desk = Desk(new Mic(), []);
        desk.Brain.HearsTheComputer = _ => throw new AssertionException("the computer's own sound is nobody's business then");
        desk.Brain.WatchCalls(() => false);
        await desk.Brain.NotesKeyPressedAsync();
        Assert.That(desk.State.Notes, Is.EqualTo(new NoteSign(IsCall: false)));
        Assert.That(desk.Replies, Has.Count.EqualTo(1));
        await desk.Brain.NotesKeyPressedAsync();
        await Until(() => desk.State.Notes is null, "pressed again it ends");
    }

    // ---------------- the offer in a call ----------------

    [Test]
    public void NotesAreOfferedOnceACallGoesOn_AndTheCardGoesByItselfOrWithTheCall()
    {
        static List<string> Turns(params (double At, bool IsInCall, bool IsPossible)[] looks)
        {
            var offer = new CallOffer();
            return [.. looks.Select(l => (l.At, Turn: offer.Turn(l.IsInCall, l.IsPossible, TimeSpan.FromSeconds(l.At)))).Where(static t => t.Turn is not null).Select(static t => $"{t.At}:{t.Turn}")];
        }
        Assert.Multiple(() =>
        {
            Assert.That(Turns((0, true, true), (10, true, true), (21, true, true), (30, true, true), (80, true, true), (82, true, true)), Is.EqualTo(new[] { "21:True", "82:False" }), "after a minute it goes");
            Assert.That(Turns((0, true, true), (21, true, true), (30, false, true), (32, false, true)), Is.EqualTo(new[] { "21:True", "30:False" }), "with the call");
            Assert.That(Turns((0, true, true), (10, false, true), (20, true, true), (31, true, true), (41, true, true)), Is.EqualTo(new[] { "41:True" }), "the microphone was only tried out");
            Assert.That(Turns((0, true, true), (14, true, true), (18, false, true), (22, true, true)), Is.EqualTo(new[] { "22:True" }), "only the network");
            Assert.That(Turns((0, true, true), (21, true, false), (30, true, true)), Is.EqualTo(new[] { "30:True" }), "it waits until Benson has nothing else to show");
            Assert.That(Turns((0, true, true), (21, true, true), (23, true, false)), Is.EqualTo(new[] { "21:True", "23:False" }), "muted");
        });
        var now = DateTimeOffset.Now;
        Assert.That(new DateTimeOffset?[] { null, now.AddDays(-6), now.AddDays(-7), now.AddDays(30) }.Select(last => CallOffer.IsDue(last, now)), Is.EqualTo(new[] { true, false, true, true }));
    }

    [TestCase("Benson, take notes", OfferAnswer.TakeNotes)]
    [TestCase("yes please", OfferAnswer.TakeNotes)]
    [TestCase("not now", OfferAnswer.NotNow)]
    [TestCase("Benson, no thanks", OfferAnswer.NotNow)]
    [TestCase("Never again.", OfferAnswer.NeverAgain)]
    [TestCase("what does yes mean in this contract", null)]
    [TestCase("open the calendar", null)]
    public void WhatIsSaidToTheOffer(string said, OfferAnswer? answer) => Assert.That(CallOffer.Read(said, "benson", VoiceLexicon.Active), Is.EqualTo(answer));

    [Test]
    public async Task TheOfferIsMadeOnceAWeek_AndTheYesIsForThisCallOnly()
    {
        var mic = new Mic();
        using var desk = Desk(mic, []);
        desk.State.HasCompletedOnboarding = true;
        bool isInCall = true;
        desk.Brain.WatchCalls(() => isInCall);
        var calls = new CallTurns();
        var offer = new CallOffer();
        void Look(double at) => desk.Brain.LookAtCall(calls, offer, TimeSpan.FromSeconds(at));
        // A call that begins then, and goes on.
        bool IsOffered(double from)
        {
            offer = new();
            Look(from);
            Look(from + 21);
            return desk.State.OffersNotes;
        }
        Assert.That(IsOffered(0), Is.True);
        Assert.That(mic.IsHeard, Is.False, "nothing is listened to before the yes");
        Assert.That(desk.Replies, Is.Empty, "the others would hear it");
        desk.Brain.HandleUserCommand("yes");
        Assert.Multiple(() =>
        {
            Assert.That(desk.State.Notes, Is.EqualTo(new NoteSign(IsCall: true)));
            Assert.That(desk.State.OffersNotes, Is.False);
            Assert.That(desk.State.TakesNotesInCalls, Is.False, "for this call only");
            Assert.That(desk.Replies, Is.Empty);
        });
        Look(23);
        isInCall = false;
        Look(25);
        Look(33);
        await Until(() => desk.State.Notes is null && !desk.Brain.IsTakingNotes, "the notes end with the call");
        isInCall = true;
        Assert.That(IsOffered(100), Is.False, "not again so soon");
        desk.State.CallNotesOfferedAt = DateTimeOffset.Now.AddDays(-8);
        Assert.That(IsOffered(200), Is.True);
        desk.Brain.AnswerOffer(OfferAnswer.NeverAgain);
        desk.State.CallNotesOfferedAt = null;
        Assert.That(IsOffered(300), Is.False);
        desk.State.SuggestsCallNotes = true;
        Assert.That(IsOffered(400), Is.True, "the settings take it back");
        desk.State.IsMuted = true;
        Look(423);
        Assert.That(desk.State.OffersNotes, Is.False);
    }
}
