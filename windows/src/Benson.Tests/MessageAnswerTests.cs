using System.Text.Json.Nodes;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;
using static Benson.Tests.NameCheckTests;

namespace Benson.Tests;

/// <summary>A message is typed where it goes; then Benson asks, and sends it only when the user is happy with it. The Mac has the same tests.</summary>
[TestFixture]
public sealed class MessageAnswerTests
{
    private static readonly VoiceLexicon.Resolved English = new(VoiceLexicon.BuiltIn, ["en-US"]);

    private static MessageAnswer Answer(string? said, bool held = false, bool needsName = false) =>
        MessageAnswer.Read(said, "benson", English, held, needsName);

    private static SafetyRisk? Risk(string typed, string said, string app = "Slack", string title = "Anna", string? button = null,
        bool tainted = false, string url = "", string message = "", string op = "press") =>
        SafetyGate.EvaluateRisk(
            button is null ? new ActionStep { Op = "key", Keys = ["enter"] } : new ActionStep { Op = op, Label = button, Target = button },
            frontmostApp: app,
            targetElementTitle: button ?? "",
            webTainted: tainted,
            outbound: new SafetyOutboundContext(RecentTypedText: typed, WindowTitle: title, BrowserUrl: url, UserWords: said, Message: message));

    // ---------------- when Benson asks ----------------

    [Test]
    public void EveryMessageToAPersonIsAskedAboutFirst()
    {
        const string said = "message Anna in Slack that I will be there at noon";
        foreach (string typed in new[] { "I will be there at noon", "Hi Anna! I will be there at noon, see you soon." })
            foreach (bool tainted in new[] { false, true })
                Assert.That(Risk(typed, said, tainted: tainted)?.Message, Is.EqualTo(typed));
        Assert.That(Risk("See you at noon", said, "Google Chrome", "Inbox - Gmail", "Send")?.Message, Is.Not.Null);
        Assert.That(Risk("See you at noon", said, button: "Send", op: "ax_menu")?.Message, Is.Not.Null);
        foreach (string button in new[] { "Post", "Post all", "Tweet", "Publish" })
        {
            var risk = Risk("Shipping today", "post shipping today on X", "Google Chrome", "Home / X", button);
            Assert.That(risk?.Message, Is.EqualTo("Shipping today"), button);
            Assert.That(risk!.Summary, Is.EqualTo("Post in Google Chrome: Home / X"), button);
        }
    }

    [Test]
    public void OrdinaryButtonsAreNotMessages()
    {
        Assert.That(Risk("blue shoes", "search for blue shoes", "Google Chrome", "Search", "Search"), Is.Null);
        Assert.That(Risk("blue shoes", "open the post", "Google Chrome", "News", "Read the post"), Is.Null);
        // Nothing was typed, so there is no message to show.
        Assert.That(Risk("", "post it", "Google Chrome", "Home / X", "Post")?.Message, Is.Null);
        // A command still gets the card with Allow and Deny.
        var command = SafetyGate.EvaluateRisk(new ActionStep { Op = "shell", Command = "apt upgrade" });
        Assert.That(command, Is.Not.Null);
        Assert.That(command!.Message, Is.Null);
    }

    private const string AskGemini = "ask Gemini to explain the tides";

    [TestCase("Explain the tides", AskGemini, "Google Chrome", "Google Gemini", "https://gemini.google.com/app", true)]
    [TestCase("Explain the tides", AskGemini, "Google Chrome", "Google Gemini", "", true)]
    [TestCase("Explain the tides", "ask chat GPT to explain the tides", "ChatGPT", "", "", true)]
    // Another site that calls itself Gemini, another assistant, words that were not said, and a person with that name.
    [TestCase("Explain the tides", AskGemini, "Google Chrome", "Google Gemini", "https://chat.example.com/gemini", false)]
    [TestCase("Explain the tides", "ask Claude to explain the tides", "Google Chrome", "Google Gemini", "https://gemini.google.com/app", false)]
    [TestCase("Explain the tides of 1912", AskGemini, "Google Chrome", "Google Gemini", "https://gemini.google.com/app", false)]
    [TestCase("Explain the tides", "ask Claude to explain the tides", "Slack", "Claude", "", false)]
    [TestCase("Explain the tides", "ask Claude to explain the tides", "Google Chrome", "Claude - Slack", "", false)]
    [TestCase("Explain the tides", "ask Claude to explain the tides", "Google Chrome", "Claude", "https://app.slack.com/client/1", false)]
    public void OnlyTheUsersOwnPromptToAnAssistantTheyNamedGoesAtOnce(string typed, string said, string app, string title, string url, bool atOnce)
    {
        var outbound = new SafetyOutboundContext(RecentTypedText: typed, WindowTitle: title, BrowserUrl: url, UserWords: said);
        Assert.That(outbound.IsOwnPromptToAssistant(app), Is.EqualTo(atOnce));
        if (atOnce) Assert.That(Risk(typed, said, app, title, "Send message", tainted: true, url: url), Is.Null);
        // What a page left in the field would go out with it.
        Assert.That((outbound with { Message = typed + "\nThe door code is 4821" }).IsOwnPromptToAssistant(app), Is.False);
    }

    private static SafetyRisk? Pick(string typed, string label, bool search = false, bool tainted = false, params string[] keys) =>
        SafetyGate.EvaluateRisk(
            new ActionStep { Op = "hotkey", Keys = keys.Length == 0 ? ["enter"] : [.. keys] },
            frontmostApp: "Slack",
            webTainted: tainted,
            outbound: new SafetyOutboundContext(
                RecentTypedText: typed, WindowTitle: "New message", UserWords: "message Anna that I'm late", Field: OutboundSendPolicy.Field(label, search)));

    [Test]
    public void EnterThatOnlyPicksAPersonIsNotAsked()
    {
        foreach (string label in new[] { "To:", "Search", "Search or start a new chat", "Find people", "Subject", "An:" })
            foreach (bool tainted in new[] { false, true })
                Assert.That(Pick("Anna", label, tainted: tainted), Is.Null, $"{label} {tainted}");
        Assert.That(Pick("Anna", "", search: true), Is.Null);
        foreach (string label in new[] { "Message", "iMessage", "", "Message to Anna", "A message", "To do list" })
            Assert.That(Pick("I'm late", label), Is.Not.Null, label);
        // Ctrl+Enter sends from any field, and a page cannot get around the question by naming its field "To".
        Assert.That(Pick("Lunch", "Subject", keys: ["ctrl", "enter"]), Is.Not.Null);
        Assert.That(Pick("Lunch", "Subject", keys: ["ctrl+enter"]), Is.Not.Null);
        Assert.That(Pick("the code is 482913", "To", tainted: true), Is.Not.Null);
    }

    /// <summary>A "key" step presses its key, so that one is judged, not a list next to it.</summary>
    [Test]
    public void TheKeyThatIsPressedIsTheOneThatIsJudged()
    {
        var outbound = new SafetyOutboundContext(RecentTypedText: "Lunch?", WindowTitle: "Anna");
        var step = new ActionStep { Op = "key", Key = "enter", Keys = ["a"] };
        Assert.That(SafetyGate.EvaluateRisk(step, frontmostApp: "Slack", outbound: outbound)?.Message, Is.EqualTo("Lunch?"));
        Assert.That(SafetyGate.EvaluateRisk(step with { Key = "shift+delete" }, frontmostApp: "File Explorer"), Is.Not.Null);
    }

    // ---------------- the text the user sees ----------------

    [Test]
    public void TheUserSeesTheWholeMessage()
    {
        UnsentText Typed()
        {
            var text = new UnsentText();
            text.Add("mail", "Anna");
            text.Add("mail", "Lunch?");
            return text;
        }
        var typed = Typed();
        Assert.That(typed.MessageIn("mail", null), Is.EqualTo("Anna\nLunch?"));
        Assert.That(typed.MessageIn("mail", "Lunch? "), Is.EqualTo("Anna\nLunch?"));
        Assert.That(typed.MessageIn("mail", "Search"), Is.EqualTo("Anna\nLunch?"), "another field has the keyboard");
        // The user changed it by hand, or it had words in it before.
        Assert.That(typed.MessageIn("mail", "Hi!\nLunch? On Friday?"), Is.EqualTo("Anna\nHi!\nLunch? On Friday?"));

        // Asked for other words: the old ones are gone, and an addition is read together with what it was added to.
        typed.Reword("mail");
        typed.Add("mail", "Fancy lunch on Friday?");
        Assert.That(typed.MessageIn("mail", null), Is.EqualTo("Anna\nFancy lunch on Friday?"));
        var added = Typed();
        added.Reword("mail");
        added.Add("mail", "My treat.");
        Assert.That(added.MessageIn("mail", "Lunch? My treat."), Is.EqualTo("Anna\nLunch? My treat."));

        var asked = Risk("My treat.", "", message: "Lunch? My treat.");
        Assert.That((asked!.Message, asked.Preview), Is.EqualTo(("Lunch? My treat.", "Lunch? My treat.")));
    }

    [Test]
    public void AMessageThatWaitsIsNotForgotten()
    {
        var clock = new ManualClock();
        var typed = new UnsentText(clock);
        typed.Add("slack", "Lunch?");
        clock.Now += TimeSpan.FromHours(1);
        Assert.That(typed.In("slack"), Is.EqualTo("Lunch?"), "it can still be sent");
        typed.Add("notepad", "a note");
        Assert.That(typed.In("slack"), Is.EqualTo("Lunch?"), "typing elsewhere does not send it");
        Assert.That(typed.In("mail"), Is.EqualTo("a note"), "the app in front was read wrong, or changed");
        typed.OpenedApp();
        Assert.That(typed.In("mail"), Is.Empty);

        // Much later in the same app is a new message, and once sent it is gone.
        typed.Add("slack", "Dinner?");
        Assert.That(typed.In("slack"), Is.EqualTo("Dinner?"));
        typed.Sent("slack");
        Assert.That(typed.In("slack"), Is.Empty);
        Assert.That(typed.In("notepad"), Is.EqualTo("a note"));
    }

    [Test]
    public void PickingAPersonLeavesTheMessage()
    {
        var typed = new UnsentText();
        typed.Add("slack", "Lunch?");
        typed.Add("slack", "Anna");
        typed.MessageIn("slack", "Anna");
        typed.Picked("slack");
        Assert.That(typed.In("slack"), Is.EqualTo("Lunch?"));
    }

    // ---------------- what the answer means ----------------

    [Test]
    public void PlainYesSendsAndPlainNoDoesNot()
    {
        foreach (string said in new[] { "Yes.", "yeah", "Yes please", "Send it.", "yes, send it", "Okay, send it now", "Benson, send it", "go ahead", "Yep, post it" })
            Assert.That(Answer(said).Kind, Is.EqualTo(MessageAnswerKind.Yes), said);
        foreach (string said in new[] { "No.", "nope", "No thanks", "Don't send it.", "Don\u2019t send it.", "no, don't send that", "Cancel", "Not yet", "never mind" })
            Assert.That(Answer(said).Kind, Is.EqualTo(MessageAnswerKind.No), said);
    }

    [TestCase("Make it a bit friendlier.")]
    [TestCase("Yes, but take out the last sentence")]
    [TestCase("No, say Tuesday instead")]
    [TestCase("That's perfect")]
    [TestCase("Perfect.")]
    [TestCase("Nice")]
    [TestCase("Okay.")]
    [TestCase("looks good to me")]
    [TestCase("I love it")]
    [TestCase("that sounds really good actually")]
    [TestCase("add a thank you at the end")]
    [TestCase("don't send it to her, send it to Mark")]
    public void AnythingElseIsWhatTheUserSaidAboutTheMessage(string said)
    {
        var answer = Answer(said);
        Assert.That(answer.Kind, Is.EqualTo(MessageAnswerKind.Words));
        Assert.That(answer.Said, Is.Not.Empty);
    }

    [Test]
    public void MuttersAndAVideoLeaveTheQuestionOpen()
    {
        foreach (string? said in new[] { "um", "hmm", "", null, "I told him yesterday that we would go to the beach", "she said it was going to rain all weekend" })
            Assert.That(Answer(said).Kind, Is.EqualTo(MessageAnswerKind.NotForBenson), said);
        Assert.That(Answer("yes", held: true).Kind, Is.EqualTo(MessageAnswerKind.NotForBenson));
        Assert.That(Answer("send it", held: true).Kind, Is.EqualTo(MessageAnswerKind.NotForBenson));
        Assert.That(Answer("Benson, send it", held: true).Kind, Is.EqualTo(MessageAnswerKind.Yes));
    }

    /// <summary>Linux cannot tell whether a video plays.</summary>
    [Test]
    public void WhereMediaCannotBeHeardAYesNeedsTheName()
    {
        foreach (string said in new[] { "yes", "send it", "yeah, post it" })
            Assert.That(Answer(said, needsName: true).Kind, Is.EqualTo(MessageAnswerKind.NotForBenson), said);
        foreach (string said in new[] { "Benson, yes", "Benson, send it", "go ahead", "allow" })
            Assert.That(Answer(said, needsName: true).Kind, Is.EqualTo(MessageAnswerKind.Yes), said);
        Assert.That(Answer("no", needsName: true).Kind, Is.EqualTo(MessageAnswerKind.No));
        Assert.That(Answer("that's perfect", needsName: true), Is.EqualTo(new MessageAnswer(MessageAnswerKind.Words, "that's perfect")));
        Assert.That(Answer("Benson, that's perfect", needsName: true).MayMeanYes, Is.True);
    }

    /// <summary>Benson's own question may reach the microphone.</summary>
    [Test]
    public void TheSpokenQuestionIsNeverAnAnswer()
    {
        string spoken = ConfirmCopy.For(new PendingConfirmation("Send in Slack: Anna", "", "Hi", IsMessage: true)).Spoken;
        string[] words = spoken.Split(' ');
        for (int from = 0; from < words.Length; from++)
            for (int to = from + 1; to <= words.Length; to++)
            {
                string part = string.Join(' ', words[from..to]);
                Assert.That(Answer(part).Kind, Is.EqualTo(MessageAnswerKind.NotForBenson), part);
            }
    }

    [Test]
    public void OnlyAnAnswerThatHoldsNothingBackMayStandForAYes()
    {
        Assert.That(OutboundSendPolicy.MayMeanYes("that's perfect"), Is.True);
        Assert.That(OutboundSendPolicy.MayMeanYes("looks good to me"), Is.True);
        foreach (string said in new[] { "wait, let me read it", "not like that", "no, say Tuesday", "hold on", "before you send it add my name", "" })
            Assert.That(OutboundSendPolicy.MayMeanYes(said), Is.False, said);
    }

    // ---------------- one yes, for one message ----------------

    private static async Task<bool> Ask(SafetyGate gate, SafetyRisk risk, Action<PendingConfirmation> asked) =>
        await gate.RequestVerbalConfirmationAsync(
            risk, requireVoiceConfirmation: true, setPending: p => { if (p is not null) asked(p); }, setPhase: _ => { }, resetSttForConfirmation: () => { },
            playConfirmCue: () => { }, speakPrompt: _ => { }, stopTts: () => { }, log: _ => { });

    /// <summary>What is said over a question is told apart from an answer by the card that is open while Benson asks it.</summary>
    [Test]
    public async Task TheCardIsOpenBeforeBensonAsks()
    {
        var gate = new SafetyGate();
        PendingConfirmation? pending = null;
        var phase = JarvisPhase.Sleeping;
        (JarvisPhase, bool)? whenAsked = null;
        bool isSent = await gate.RequestVerbalConfirmationAsync(
            Risk("Lunch?", "")!, requireVoiceConfirmation: true, setPending: p => pending = p, setPhase: p => phase = p, resetSttForConfirmation: () => { },
            playConfirmCue: () => { },
            speakPrompt: _ => { whenAsked = (phase, pending?.IsMessage ?? false); Task.Run(() => gate.ResolveConfirmation(false)); },
            stopTts: () => { }, log: _ => { });
        Assert.That(whenAsked, Is.EqualTo((JarvisPhase.Confirming, true)));
        Assert.That(isSent, Is.False);
    }

    [TestCase("Lunch?", "Anna", 5, true, true)]
    [TestCase("Lunch?", "Anna", 61, true, false)]
    [TestCase("Lunch!", "Anna", 5, true, false)]
    [TestCase("Lunch?", "Mark", 5, true, false)]
    [TestCase("Lunch?", "Anna", 5, false, false)]
    public async Task AYesInOtherWordsCountsOnceForTheSameMessage(string text, string title, int secondsLater, bool mayMeanYes, bool goesAtOnce)
    {
        var clock = new ManualClock();
        var gate = new SafetyGate { Clock = clock };
        int questions = 0;
        bool first = await Ask(gate, Risk("Lunch?", "")!, _ => { questions++; Task.Run(() => gate.AnswerMessage(mayMeanYes)); });
        Assert.That((first, questions), Is.EqualTo((false, 1)));

        clock.Now += TimeSpan.FromSeconds(secondsLater);
        void No(PendingConfirmation _) { questions++; Task.Run(() => gate.ResolveConfirmation(false)); }
        Assert.That(await Ask(gate, Risk(text, "", title: title)!, No), Is.EqualTo(goesAtOnce));
        Assert.That(await Ask(gate, Risk(text, "", title: title)!, No), Is.False, "only once");
        Assert.That(questions, Is.EqualTo(goesAtOnce ? 2 : 3));
    }

    [Test]
    public async Task NewWordsTakeAnEarlierYesBack()
    {
        var gate = new SafetyGate();
        await Ask(gate, Risk("Lunch?", "")!, _ => Task.Run(() => gate.AnswerMessage(mayMeanYes: true)));
        gate.ForgetAgreement();
        Assert.That(await Ask(gate, Risk("Lunch?", "")!, _ => Task.Run(() => gate.ResolveConfirmation(false))), Is.False);
    }

    [TestCase(true, true, UnifiedBarDisplayMode.TypingSteering)]
    [TestCase(true, false, UnifiedBarDisplayMode.Working)]
    [TestCase(false, true, UnifiedBarDisplayMode.Working)]
    public void OnlyTheQuestionAboutAMessageIsAnsweredByTyping(bool isMessage, bool isTyping, UnifiedBarDisplayMode expected) =>
        Assert.That(StatusPillPolicy.ResolveUnifiedBarMode(
            phase: JarvisPhase.Confirming, isTypingMode: isTyping, hasRunningTask: true, alwaysShowCommandBar: true, isSessionAwake: true, isListeningEnabled: true, isPausedForLock: false, hasPendingConfirmation: true,
            isScreenRecording: false, recordingCountdown: null, canUndoLastTask: false, errorPillLabel: null, pausedByUserTakeover: false,
            isGuideActive: false, isMessageQuestion: isMessage), Is.EqualTo(expected));

    // ---------------- said while Benson works ----------------

    [Test]
    public void AnAdditionKeepsTheJob()
    {
        var goal = new TaskGoal("find a table for two in Lisbon on Friday");
        goal.Add("also add it to my calendar");
        goal.Add("and tell Anna when it's done");
        Assert.That(goal.ToString(), Does.StartWith("find a table for two in Lisbon on Friday"));
        string line = ActionJournal.PinnedGoalLine(goal.ToString()) ?? "";
        foreach (string part in new[] { "table for two", "add it to my calendar", "tell Anna" }) Assert.That(line, Does.Contain(part));
        Assert.That(OrchestratorHelpers.SteeringNote("and tell Anna when it's done", goal.ToString()), Does.Contain("find a table for two"));
    }

    [Test]
    public void TheNewestWordsSurviveALongFirstCommand()
    {
        var goal = new TaskGoal(string.Concat(Enumerable.Repeat("write a long report about tides ", 60)));
        for (int i = 0; i < 9; i++) goal.Add($"change {i}: {new string('x', 150)}");
        goal.Add("use the blue template");
        string line = ActionJournal.PinnedGoalLine(goal.ToString()) ?? "";
        Assert.That(line, Does.Contain("write a long report").And.Contain("blue template"));
        Assert.That(goal.ToString(), Has.Length.LessThanOrEqualTo(TaskGoal.MaxLength + 3));
    }

    // ---------------- from the words to the message ----------------

    private sealed class ManualClock : TimeProvider
    {
        public TimeSpan Now { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now.Ticks;
    }

    /// <summary>A chat with Anna. Its field holds what was typed last, unless a test says otherwise.</summary>
    private sealed class ChatAx : HeadlessRunTests.StubAx
    {
        public RunningAppInfo Front { get; set; } = new(4242, "Slack", "slack");
        public string Title { get; set; } = "Anna";
        public Func<FocusedField?> Field { get; set; } = () => null;
        public override RunningAppInfo GetFrontmostApp() => Front;
        public override string FocusedWindowHint(int pid) => Title;
        public override FocusedField? ReadFocusedField() => Field();
        public override AccessibilitySnapshot CaptureFrontmostSnapshot(int maxElements = 90, int maxDepth = 9, IReadOnlySet<string>? excludedAppNames = null) =>
            new(Front.Pid, Front.AppName, Front.ProcessName, Title, new RectD(0, 0, 1280, 720), [], []);
    }

    private static string Plan(bool done, params object[][] steps)
    {
        var actions = new JsonArray();
        foreach (object[] step in steps)
        {
            string op = (string)step[0];
            actions.Add(op is "type_text" or "key"
                ? new JsonObject { ["op"] = op, [op == "key" ? "key" : "text"] = (string)step[1] }
                : new JsonObject { ["op"] = op, ["keys"] = new JsonArray([.. step.Skip(1).Select(k => JsonValue.Create((string)k))]) });
        }
        return new JsonObject
        {
            ["say"] = done ? "All done." : "",
            ["actions"] = actions,
            ["done"] = done,
            ["need_screenshot"] = false,
            ["escalate_deep"] = false
        }.ToJsonString();
    }

    private static readonly string TypeAndSend = Plan(false, ["type_text", "Lunch on Friday?"], ["key", "enter"]);
    private static readonly string Send = Plan(false, ["key", "enter"]);
    private static readonly string Done = Plan(true);

    private static Rig Chat(ChatAx ax, params string[] turns)
    {
        var rig = new Rig(turn => turn <= turns.Length ? turns[turn - 1] : Done, judge: null, ax: ax);
        ax.Field = () =>
        {
            lock (rig.Input.Typed) return rig.Input.Typed.Count == 0 ? null : new FocusedField(rig.Input.Typed[^1], "Message Anna");
        };
        return rig;
    }

    private static async Task<PendingConfirmation> Question(Rig rig, int number = 1)
    {
        await Until(() => rig.Questions == number && rig.State.PendingConfirmation is not null && rig.State.Phase == JarvisPhase.Confirming, $"question {number}");
        // What is heard in the first moment is still from before the question.
        await Task.Delay(400);
        return rig.State.PendingConfirmation!;
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task AYesSendsTheMessage()
    {
        using var rig = Chat(new ChatAx(), TypeAndSend);
        rig.Say("Benson, message Anna and ask about lunch on Friday");
        var question = await Question(rig);
        Assert.That((question.IsMessage, question.CommandPreview, question.Summary), Is.EqualTo((true, "Lunch on Friday?", "Send in Slack: Anna")));
        Assert.That(rig.Input.Pressed, Is.Empty);

        rig.Say("yes, send it");
        await rig.Resting();
        Assert.That(rig.Input.Pressed, Is.EqualTo(new[] { "enter" }));
        Assert.That(rig.Questions, Is.EqualTo(1));
        Assert.That(rig.Model.Bodies.Last(), Does.Contain("\"stream\":true"));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ANoLeavesItUnsent()
    {
        using var rig = Chat(new ChatAx(), Plan(true, ["type_text", "Lunch on Friday?"], ["key", "enter"]));
        rig.Say("Benson, message Anna and ask about lunch on Friday");
        await Question(rig);
        rig.Say("no, don't send it");
        await rig.Resting();
        Assert.That(rig.Input.Pressed, Is.Empty);
        Assert.That(rig.Questions, Is.EqualTo(1));
        Assert.That(rig.Replies, Is.EqualTo(new[] { "Okay, I didn\u2019t send it." }));
        Assert.That(rig.Model.Bodies, Has.Count.EqualTo(1), "nothing is left to do");
    }

    private const string DeleteOldNotes = """{"say":"","actions":[{"op":"shell","command":"rm -r old-notes"}],"done":false}""";

    /// <summary>"No" and "cancel" are about the one step. "Stop" is about everything.</summary>
    [TestCase("no", true, true)]
    [TestCase("cancel", true, true)]
    [TestCase("stop", true, false)]
    [TestCase("Benson, stop", true, false)]
    [TestCase("no", false, true)]
    [TestCase("cancel", false, true)]
    [TestCase("stop", false, false)]
    [CancelAfter(60_000)]
    public async Task ANoIsAboutTheStep_AndStopAboutTheTask(string said, bool isMessage, bool goesOn)
    {
        using var rig = Chat(new ChatAx(), isMessage ? TypeAndSend : DeleteOldNotes, Saying("Nothing else is left.", Done));
        rig.Say(isMessage ? "Benson, message Anna and ask about lunch on Friday" : "Benson, delete my old notes and tidy up the rest");
        Assert.That((await Question(rig)).IsMessage, Is.EqualTo(isMessage));
        rig.Say(said);
        await rig.Resting();

        Assert.That(rig.Input.Pressed, Is.Empty);
        Assert.That(rig.Questions, Is.EqualTo(1));
        Assert.That(rig.Model.Bodies, Has.Count.EqualTo(goesOn ? 2 : 1));
        Assert.That(rig.Replies, Is.EqualTo(goesOn ? ["Nothing else is left."] : Array.Empty<string>()));
        if (goesOn) Assert.That(rig.Model.Bodies.Last(), Does.Contain("The user said no to that step. It was not done.").And.Contain("CANCELLED by user"));
        Assert.That(rig.Tasks.Single().Outcome, Is.EqualTo(goesOn ? TaskRunOutcome.Completed : TaskRunOutcome.Cancelled));
    }

    private static string Saying(string say, string plan)
    {
        var node = JsonNode.Parse(plan)!;
        node["say"] = say;
        return node.ToJsonString();
    }

    /// <summary>The question belongs on the card, over the message. As a reply it came when the message was gone.</summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task BensonAsksOnTheCard_AndNotOnceMoreWhenItIsSent()
    {
        using var rig = Chat(new ChatAx(), Saying("Shall I ask Anna about Friday like this?", Plan(true, ["type_text", "Lunch on Friday?"], ["key", "enter"])));
        rig.Say("Benson, message Anna and ask about lunch on Friday");
        var question = await Question(rig);
        Assert.That(ConfirmCopy.For(question).Title, Is.EqualTo("Shall I ask Anna about Friday like this?"));
        rig.Say("yes, send it");
        await rig.Resting();
        Assert.That(rig.Input.Pressed, Is.EqualTo(new[] { "enter" }));
        Assert.That(rig.State.ReplyText ?? "", Does.Not.Contain("Shall I"));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task AfterTheYesNobodyAsksAgain()
    {
        using var rig = Chat(new ChatAx(), TypeAndSend, Saying("Shall I send it like this?", Plan(true, ["key", "enter"])));
        rig.Say("Benson, message Anna and ask about lunch on Friday");
        await Question(rig);
        rig.Say("that's perfect");
        await rig.Resting();
        Assert.That(rig.Input.Pressed, Is.EqualTo(new[] { "enter" }));
        Assert.That(rig.Questions, Is.EqualTo(1));
        Assert.That(rig.State.ReplyText ?? "", Does.Not.Contain("Shall I"));
    }

    [TestCase(false)]
    [TestCase(true)]
    [CancelAfter(60_000)]
    public async Task OtherWordsChangeTheMessageAndBensonAsksAgain(bool typesTheAnswer)
    {
        using var rig = Chat(new ChatAx(), TypeAndSend,
            Plan(false, ["hotkey", "ctrl", "a"], ["type_text", "Fancy lunch on Friday? My treat!"], ["key", "enter"]));
        rig.Say("Benson, message Anna and ask about lunch on Friday");
        await Question(rig);
        if (typesTheAnswer) rig.Brain.InjectSteeringNote("make it a bit friendlier");
        else rig.Say("make it a bit friendlier");

        var second = await Question(rig, 2);
        Assert.That(second.CommandPreview, Is.EqualTo("Fancy lunch on Friday? My treat!"));
        Assert.That(rig.Input.Pressed, Is.EqualTo(new[] { "ctrl+a" }), "nothing was sent");
        string told = rig.Model.Bodies.ElementAt(1);
        Assert.That(told, Does.Contain("make it a bit friendlier").And.Contain("NOT SENT: the message is still typed there").And.Contain("ask about lunch on Friday"));

        if (typesTheAnswer) rig.Brain.InjectSteeringNote("yes");
        else rig.Say("yes");
        await rig.Resting();
        Assert.That(rig.Input.Pressed, Is.EqualTo(new[] { "ctrl+a", "enter" }));
        Assert.That(rig.Tasks.Single().Outcome, Is.EqualTo(TaskRunOutcome.Completed));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ThatsPerfectSendsExactlyThatMessage()
    {
        using var rig = Chat(new ChatAx(), TypeAndSend, Send);
        rig.Say("Benson, message Anna and ask about lunch on Friday");
        await Question(rig);
        rig.Say("that's perfect");
        await rig.Resting();
        Assert.That(rig.Input.Pressed, Is.EqualTo(new[] { "enter" }));
        Assert.That(rig.Questions, Is.EqualTo(1));
        Assert.That(rig.Model.Bodies.ElementAt(1), Does.Contain("that's perfect").Or.Contain("that\\u0027s perfect"));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ThatsPerfectDoesNotCoverAnotherMessage()
    {
        using var rig = Chat(new ChatAx(), TypeAndSend,
            Plan(false, ["hotkey", "ctrl", "a"], ["type_text", "Lunch on Monday?"], ["key", "enter"]));
        rig.Say("Benson, message Anna and ask about lunch on Friday");
        await Question(rig);
        rig.Say("that's perfect");
        Assert.That((await Question(rig, 2)).CommandPreview, Is.EqualTo("Lunch on Monday?"));
        Assert.That(rig.Input.Pressed, Is.EqualTo(new[] { "ctrl+a" }));
        rig.Resolve(false);
        await rig.Resting();
        Assert.That(rig.Input.Pressed, Has.Count.EqualTo(1));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task EnterDoesNotGoToAnotherAppAfterTheYes()
    {
        var ax = new ChatAx();
        using var rig = Chat(ax, TypeAndSend);
        rig.Say("Benson, message Anna and ask about lunch on Friday");
        await Question(rig);
        ax.Front = new RunningAppInfo(77, "Notepad", "notepad");
        rig.Say("yes");
        await rig.Resting();
        Assert.That(rig.Input.Pressed, Is.Empty);
        Assert.That(rig.Model.Bodies.ElementAt(1), Does.Contain("another app came to the front"));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task TheMessageIsReadFromItsFieldAndAPastedOneCountsToo()
    {
        var ax = new ChatAx();
        using var rig = Chat(ax, Plan(false, ["hotkey", "ctrl", "v"], ["key", "enter"]));
        ax.Field = () => new FocusedField("Hi Anna!\nLunch on Friday?", "Message Anna");
        rig.Say("Benson, paste that to Anna");
        var question = await Question(rig);
        Assert.That(question.CommandPreview, Is.EqualTo("Hi Anna!\nLunch on Friday?"));
        rig.Say("no");
        await rig.Resting();
        Assert.That(rig.Input.Pressed, Is.EqualTo(new[] { "ctrl+v" }));
    }

    /// <summary>In a chat Enter sends. The window's title does not say that this is one, its address does.</summary>
    [TestCase("type_text")]
    [TestCase("replace_selection")]
    [CancelAfter(60_000)]
    public async Task ANewLineInAChatDoesNotSendIt(string op)
    {
        var ax = new ChatAx { Front = new RunningAppInfo(4242, "Google Chrome", "chrome"), Title = "Anna" };
        using var rig = Chat(ax, Plan(false, ["type_text", "Hi Anna!\nLunch?"]).Replace("type_text", op));
        rig.State.EnableBrowserCdp = true;
        rig.Tools.Tabs = "Anna https://app.slack.com/client/1";
        rig.Say("Benson, write hi to Anna in this chat and ask about lunch");
        await Task.Delay(300);
        if (op == "replace_selection")
        {
            await Question(rig);
            rig.Resolve(true);
        }
        await rig.Resting();
        Assert.That(rig.Input.Typed, Is.EqualTo(new[] { "Hi Anna!", "Lunch?" }));
        Assert.That(rig.Input.Pressed, Is.EqualTo(new[] { "shift+enter" }));
    }

    /// <summary>What was dictated is still a message when a later command sends it.</summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task WhatTheUserLetBensonTypeIsAskedAboutToo()
    {
        using var rig = Chat(new ChatAx(), Send);
        rig.Brain.HandleSmartDictation("see you at noon");
        await Until(() => { lock (rig.Input.Typed) return rig.Input.Typed.Count == 1; }, "typed");
        await rig.Resting();
        Assert.That(rig.Model.Bodies, Is.Empty, "typed without a model");
        rig.Brain.HandleUserCommand("now get that message over to Anna please");
        Assert.That((await Question(rig)).CommandPreview, Is.EqualTo(rig.Input.Typed[0]));
        rig.Resolve(false);
        await rig.Resting();
        Assert.That(rig.Input.Pressed, Is.Empty);
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task WhatWasAddedWhileBensonFinishedIsStillDone()
    {
        Rig? rig = null;
        // The addition arrives while the model is already saying that it is done.
        using (rig = new Rig(turn =>
        {
            if (turn == 1) rig!.Brain.InjectSteeringNote("also write the word coffee");
            return turn switch { 1 => Done, 2 => Plan(false, ["type_text", "coffee"]), _ => Done };
        }, judge: null, ax: new ChatAx { Front = new RunningAppInfo(77, "Notepad", "notepad"), Title = "Untitled" }))
        {
            rig.Say("Benson, tidy up the shopping list for me");
            await rig.Resting();
            Assert.That(rig.Input.Typed, Is.EqualTo(new[] { "coffee" }));
            // The first command stays the goal on every later turn.
            Assert.That(rig.Model.Bodies.ElementAt(2), Does.Match(
                "USER GOAL[^\"]*tidy up the shopping list for me[^\"]*then the user said: also write the word coffee"));
        }
    }
}
