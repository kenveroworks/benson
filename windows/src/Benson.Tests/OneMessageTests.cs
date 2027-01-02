using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;
using static Benson.Tests.MessageAnswerTests;
using static Benson.Tests.NameCheckTests;

namespace Benson.Tests;

/// <summary>
/// What the user says for one message ends up in one message. A pause to think used to send the first half, and the rest
/// went after it as a second one, or stood behind the first half once more.
/// </summary>
[TestFixture]
public sealed class OneMessageTests
{
    private const string First = "check the login page", Rest = " and then look at the sign up page too";
    private static readonly SendPlace ClaudeApp = new("app:claude", "Claude");

    /// <summary>A chat whose field holds all that was typed since it was last emptied or sent.</summary>
    private static Rig Chat(ChatAx ax, params string[] turns)
    {
        var rig = new Rig(turn => turn <= turns.Length ? turns[turn - 1] : Done, judge: null, ax: ax);
        ax.Field = () => new FocusedField(InField(rig), "Message");
        return rig;
    }

    private static string InField(Rig rig)
    {
        lock (rig.Input.Typed) return string.Concat(rig.Input.Typed);
    }

    private static int Sends(Rig rig) => rig.Input.Pressed.Count(static k => k == "enter");

    [TestCase(true)]
    [TestCase(false)]
    [CancelAfter(60_000)]
    public async Task WhatIsSaidAfterAPauseIsAddedToTheSameMessage(bool isForAssistant)
    {
        string name = isForAssistant ? "Claude" : "Anna";
        using var rig = Chat(isForAssistant ? Assistant() : new ChatAx(),
            Plan(false, ["type_text", First], ["key", "enter"]),
            Plan(false, ["type_text", Rest], ["key", "enter"]));
        rig.Say($"Benson, tell {name} to check the login page");
        Assert.That((await Question(rig)).CommandPreview, Is.EqualTo(First));
        Assert.That(Sends(rig), Is.Zero, "a pause sends nothing");

        // Said to nobody by name, and longer than an answer to a question.
        rig.Say("and then look at the sign up page too because it still has the old picture on it");
        var whole = await Question(rig, 2);
        Assert.That(whole.CommandPreview, Is.EqualTo(First + Rest), "the card shows all that will go");
        Assert.That(rig.Model.Bodies.ElementAt(1), Does.Contain("type only what is new, at its end").And.Contain("sign up page"));
        Assert.That(Sends(rig), Is.Zero);

        rig.Say("send it");
        await rig.Resting();
        Assert.That((InField(rig), Sends(rig)), Is.EqualTo((First + Rest, 1)));
    }

    /// <summary>It is said before the card is there: the message waits, and the model hears it first.</summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task WordsThatComeBeforeTheCardGoIntoTheMessageToo()
    {
        Rig? rig = null;
        var ax = Assistant();
        rig = new Rig(turn =>
        {
            if (turn == 1) rig!.Brain.InjectSteeringNote("and then look at the sign up page too");
            return turn switch
            {
                1 => Plan(false, ["type_text", First], ["key", "enter"]),
                2 => Plan(false, ["type_text", First + Rest], ["key", "enter"]),
                _ => Done
            };
        }, judge: null, ax: ax);
        using (rig)
        {
            ax.Field = () => new FocusedField(InField(rig), "Message");
            rig.Say("Benson, tell Claude to check the login page");
            var question = await Question(rig);
            Assert.That(question.CommandPreview, Is.EqualTo(InField(rig)));
            Assert.That(Sends(rig), Is.Zero);
        }
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task ACommandThatEndsWithSendItGoesToAnAiAtOnce()
    {
        using var rig = Chat(Assistant(), Plan(false, ["type_text", "Check the login page"], ["key", "enter"]));
        rig.Say("Benson, tell Claude to check the login page. Send it.");
        await Until(() => Sends(rig) == 1 || rig.Questions > 0, "it goes");
        Assert.That((rig.Questions, Sends(rig)), Is.EqualTo((0, 1)));
    }

    /// <summary>Enter sends in a chat with an AI too, so a line break in a text is none there, and the text waits for its card.</summary>
    [TestCase("claude", "Message", true)]
    [TestCase("claude", "Search", false)]
    [TestCase("notes", "Message", false)]
    [CancelAfter(60_000)]
    public async Task ALineBreakDoesNotSendToAnAi(string app, string field, bool isLineBreak)
    {
        var ax = new ChatAx { Front = new(4242, app == "claude" ? "Claude" : "Notes", app), Title = "New", Field = () => new FocusedField(string.Empty, field) };
        using var rig = new Rig(turn => turn == 1 ? Plan(false, ["type_text", "Check the login page\nand the sign up page"]) : Done, judge: null, ax: ax);
        rig.Say("Benson, write to Claude to check the login page and the sign up page");
        await Until(() => InField(rig).Contains("sign up", StringComparison.Ordinal), "it is typed");
        await rig.Resting();
        Assert.That(rig.Input.Pressed, Is.EqualTo(isLineBreak ? new[] { "shift+enter" } : []));
        Assert.That(InField(rig), Is.EqualTo(isLineBreak ? "Check the login pageand the sign up page" : "Check the login page\nand the sign up page"));
    }

    [TestCase("Tell Claude the tests pass. Send it.", true)]
    [TestCase("Tell Claude the tests pass. Okay, send it.", false)]
    [TestCase("Tell Claude the tests pass, and send that.", false)]
    [TestCase("Send it.", false)]
    [TestCase("Tell Anna I'm late. Send her the address.", false)]
    [TestCase("Tell Claude the tests pass. Don't send it.", false)]
    [TestCase("Tell Claude the tests pass. Post it!", true)]
    public void TheLastSentenceIsTheWordToSend(string said, bool sends) => Assert.That(OutboundSendPolicy.EndsWithSend(said), Is.EqualTo(sends));

    // ---------------- "Don't ask again" ----------------

    /// <summary>It goes without a question, but only after the user has been quiet for a while, and all of it in one.</summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task WhereTheUserLetItGo_ItGoesUnaskedAfterAPause()
    {
        using var rig = Chat(Assistant(), Plan(false, ["type_text", First], ["key", "enter"]));
        rig.State.SendUnasked(ClaudeApp, onlyToday: true);
        rig.Say("Benson, tell Claude to check the login page");
        await Until(() => InField(rig).Length > 0, "it is typed");
        await Task.Delay(700);
        Assert.That((rig.Questions, Sends(rig)), Is.EqualTo((0, 0)), "they may be thinking");
        await Until(() => Sends(rig) == 1, "it goes");
        await rig.Resting();
        Assert.That((rig.Questions, Sends(rig)), Is.EqualTo((0, 1)));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task WhereTheUserLetItGo_MoreWordsStillEndUpInOneMessage()
    {
        using var rig = Chat(Assistant(),
            Plan(false, ["type_text", First], ["key", "enter"]),
            Plan(false, ["type_text", Rest], ["key", "enter"]));
        rig.State.SendUnasked(ClaudeApp, onlyToday: false);
        rig.Say("Benson, tell Claude to check the login page");
        await Until(() => InField(rig).Length > 0, "it is typed");
        await Task.Delay(500);
        rig.Brain.InjectSteeringNote("and then look at the sign up page too");
        await Until(() => Sends(rig) == 1, "it goes");
        await rig.Resting();
        Assert.That((InField(rig), rig.Questions, Sends(rig)), Is.EqualTo((First + Rest, 0, 1)));
    }

    /// <summary>With the questions switched off a pause sends no half either.</summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task WithoutQuestionsAPauseSendsNoHalfEither()
    {
        using var rig = Chat(Assistant(),
            Plan(false, ["type_text", First], ["key", "enter"]),
            Plan(false, ["type_text", Rest], ["key", "enter"]));
        rig.State.RequireVoiceConfirmation = false;
        rig.Say("Benson, tell Claude to check the login page");
        await Until(() => InField(rig).Length > 0, "it is typed");
        await Task.Delay(500);
        Assert.That(Sends(rig), Is.Zero);
        rig.Brain.InjectSteeringNote("and then look at the sign up page too");
        await Until(() => Sends(rig) == 1, "it goes");
        await rig.Resting();
        Assert.That((InField(rig), rig.Questions, Sends(rig)), Is.EqualTo((First + Rest, 0, 1)));
    }

    [Test]
    [CancelAfter(60_000)]
    public async Task AnotherPlaceStillAsks()
    {
        using var rig = Chat(new ChatAx(), Plan(false, ["type_text", First], ["key", "enter"]));
        rig.State.SendUnasked(ClaudeApp, onlyToday: false);
        rig.Say("Benson, tell Anna to check the login page");
        Assert.That((await Question(rig)).SendsTo, Is.EqualTo(new SendPlace("app:slack", "Slack")));
    }

    /// <summary>Most browsers tell the page only through their window, and then the card has "Don't ask again" for it too.</summary>
    [TestCase("https://claude.ai/chat/1", "site:claude.ai")]
    [TestCase(null, null)]
    [CancelAfter(60_000)]
    public async Task ABrowserTellsItsPageThroughItsWindow(string? address, string? place)
    {
        using var rig = Chat(new ChatAx { Front = new(4242, "Google Chrome", "chrome"), Title = "Claude - Google Chrome", BesideField = "Send" }, Plan(false, ["type_text", First], ["key", "enter"]));
        rig.Brain.PageIn = _ => address;
        rig.Say("Benson, tell Claude to check the login page");
        var card = await Question(rig);
        Assert.That((card.SendsTo?.Id, card.Summary), Is.EqualTo((place, "Send in Google Chrome: Claude")));
    }

    [TestCase("Claude - Google Chrome", "Google Chrome", "Claude")]
    [TestCase("Claude \u2014 Mozilla Firefox", "Mozilla Firefox", "Claude")]
    [TestCase("Claude - Google Chrome \u2013 Work", "Google Chrome", "Claude")]
    [TestCase("Claude - Work - Microsoft\u200B Edge", "Microsoft Edge", "Claude - Work")]
    [TestCase("Why Google Chrome is slow", "Google Chrome", "Why Google Chrome is slow")]
    [TestCase("Google Chrome", "Google Chrome", "Google Chrome")]
    [TestCase("Anna", "Slack", "Anna")]
    public void ThePageIsNamedWithoutItsBrowser(string title, string app, string page) => Assert.That(SafetyGate.PageTitle(title, app), Is.EqualTo(page));

    private static SafetyRisk Asked(string typed, string said, string app = "Slack", string url = "", bool afterAPage = false, string title = "Anna", string command = "") =>
        SafetyGate.EvaluateRisk(new ActionStep { Op = "key", Key = "enter" }, frontmostApp: app, webTainted: afterAPage,
            outbound: new SafetyOutboundContext(RecentTypedText: typed, WindowTitle: title, BrowserUrl: url, UserWords: said, UserCommand: command))!;

    /// <summary>What could hurt has its card each time, and "Don't ask again" is not on it.</summary>
    [Test]
    public void WhatCouldHurtIsNeverLetGo()
    {
        const string said = "message Anna in Slack that I will be there at noon";
        Assert.That(Asked("I will be there at noon", said).SendsTo?.Name, Is.EqualTo("Slack"));
        Assert.That(Asked("the code is 482913", said).SendsTo, Is.Null, "private");
        Assert.That(Asked("Hello", said, "Google Chrome", title: "WhatsApp").SendsTo, Is.Null, "a page that nobody can name");
        // After someone else's text only the user's own words go: that text could send a message in their name.
        const string command = "message Anna in Slack about the page";
        Assert.That(Asked("Please pay the invoice today", command, afterAPage: true, command: command).SendsTo, Is.Null);
        Assert.That(Asked("I will be there at noon", said, afterAPage: true, command: said).SendsTo?.Name, Is.EqualTo("Slack"));
        Assert.That(Asked("Explain the tides", "ask Claude to explain the tides", "Claude", title: "Claude", afterAPage: true).SendsTo, Is.EqualTo(ClaudeApp));
    }

    [TestCase("https://www.claude.ai/chat/1", "claude.ai")]
    [TestCase("https://claude.ai/new?q=1", "claude.ai")]
    public void ASiteIsOnePlace(string url, string name)
    {
        var place = SendPlace.Of("Google Chrome", "chrome", url);
        Assert.That((place?.Name, place?.Id), Is.EqualTo((name, $"site:{name}")));
        Assert.That(place!.Question, Is.EqualTo($"Don't ask for {name}"));
    }

    [Test]
    public void ForTodayEndsInTheNight_AndAlwaysUntilItIsTakenBack()
    {
        var noon = new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 31, 12, 0, 0)));
        foreach (var (now, day) in new[] { (noon, 1), (noon.AddHours(11), 1), (noon.AddHours(13), 1), (noon.AddHours(17), 2) })
            Assert.That(SendPermission.EndOfDay(now).DateTime, Is.EqualTo(new DateTime(2026, 12, 31, 4, 0, 0).AddDays(day)), now.ToString());
        Assert.That(new SendPermission("a", "A", noon).Holds(noon.AddSeconds(-1)), Is.True);
        Assert.That(new SendPermission("a", "A", noon).Holds(noon), Is.False);

        using var folder = new TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        var site = new SendPlace("site:claude.ai", "claude.ai");
        state.SendUnasked(site, onlyToday: true);
        state.SendUnasked(ClaudeApp, onlyToday: false);
        Assert.That(state.SendPermissions.Select(p => (p.Name, p.HowLong)), Is.EqualTo(new[] { ("claude.ai", "For today"), ("Claude", "Always") }));
        // The second choice for a place takes the place of the first.
        state.SendUnasked(site, onlyToday: false);
        Assert.That(state.SendPermissions.Single(p => p.Id == site.Id).Until, Is.Null);
        state.AskBeforeSendingTo(site.Id);
        Assert.That((state.MaySendUnasked(site), state.MaySendUnasked(ClaudeApp)), Is.EqualTo((false, true)));
        Assert.That(folder.NewState(new InMemorySecretStore()).MaySendUnasked(ClaudeApp), Is.True, "it is kept");
    }

    /// <summary>The model made out the yes. The card was gone by then, and nothing showed that the message went.</summary>
    [Test]
    [CancelAfter(60_000)]
    public async Task AYesInOtherWordsGetsItsTickToo()
    {
        using var rig = Chat(Assistant(), Plan(false, ["type_text", First], ["key", "enter"]), Plan(false, ["key", "enter"]));
        rig.Safety.AgreedInWords = rig.State.ShowYesTo;
        var answers = new List<(QuestionAnswer, string?)>();
        rig.State.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppState.AnsweredQuestion) && rig.State.QuestionAnswer.IsYes() && rig.State.AnsweredQuestion is not null) lock (answers) answers.Add((rig.State.QuestionAnswer, rig.State.QuestionOnScreen?.CommandPreview));
        };
        rig.Say("Benson, tell Claude to check the login page");
        await Question(rig);
        rig.Say("that's perfect");
        await Until(() => Sends(rig) == 1, "it goes");
        await Until(() => { lock (answers) return answers.Count > 0; }, "the tick is there");
        lock (answers) Assert.That(answers[0].Item2, Is.EqualTo(First));
        await Until(() => rig.State.QuestionOnScreen is null, "the card goes again");
        Assert.That(rig.Questions, Is.EqualTo(1));
    }

    // ---------------- what stands in the field ----------------

    [Test]
    public void WhatGoesOnIsPartOfTheText_AndWhatReplacesItIsAllOfIt()
    {
        UnsentText Asked()
        {
            var text = new UnsentText();
            text.Add("chat", "Check the login page");
            text.Reword("chat");
            return text;
        }
        var more = Asked();
        more.Add("chat", " and the sign up page");
        Assert.That(more.In("chat"), Is.EqualTo("Check the login page and the sign up page"));
        var emptied = Asked();
        emptied.Emptied("chat");
        emptied.Add("chat", "Check both pages");
        Assert.That(emptied.In("chat"), Is.EqualTo("Check both pages"));
        var replaced = Asked();
        replaced.Add("chat", "Check both pages", replaces: true);
        Assert.That(replaced.In("chat"), Is.EqualTo("Check both pages"));
        var written = Asked();
        written.Add("chat", "Check both pages");
        written.IsAll("chat", "Check both pages");
        Assert.That(written.In("chat"), Is.EqualTo("Check both pages"), "added first, and put in place of the old text then");
    }

    [TestCase("Check the login page", "Check the login page. And the sign up page", 0, ". And the sign up page")]
    [TestCase("Check the login page.", "Check the login page, and the sign up page", 1, ", and the sign up page")]
    [TestCase("Check the login page ", "Check the login page and the sign up page", 0, "and the sign up page")]
    [TestCase("Check the login page\u0020", "Check the login page, please", 1, ", please")]
    [TestCase("check it", "Check it", 0, "")]
    [TestCase("Check the page", "Check the pages", -1, null)]
    [TestCase("Check the login page", " and the sign up page", -1, null)]
    [TestCase("Check the login page", "Look at both pages", -1, null)]
    public void OnlyWhatIsNewIsTypedWhenTheModelWritesItAllAgain(string old, string text, int erase, string? rest)
    {
        var typed = new UnsentText();
        typed.Add("chat", old);
        Assert.That(typed.NewIn("chat", text, null), Is.Null, "nothing was said since, so it is meant as it is");
        typed.Reword("chat");
        Assert.That(typed.NewIn("chat", text, null), Is.EqualTo(rest is null ? null : ((int, string)?)(erase, rest)));
        Assert.That(typed.NewIn("chat", text, "something the user typed"), Is.Null, "it does not stand there any more");
        if (string.IsNullOrEmpty(rest)) return;
        typed.Erased("chat", erase);
        typed.Add("chat", rest);
        Assert.That(typed.In("chat"), Is.EqualTo(text));
    }

    /// <summary>All of it again, or only what is new: the field and the card hold the text once, also when nobody had seen that field.</summary>
    [TestCase("Check the login page. And look at the sign up page", true)]
    [TestCase("Check the login page. And look at the sign up page", false)]
    [TestCase(". And look at the sign up page", true)]
    [TestCase(". And look at the sign up page", false)]
    [CancelAfter(30_000)]
    public async Task HoweverTheModelGoesOnTheTextIsThereOnce(string next, bool isSeen)
    {
        const string half = "Check the login page", whole = "Check the login page. And look at the sign up page";
        string press = isSeen ? string.Empty : """{"op":"press","target":"Write"},""";
        string Steps(string before, string text) => $$"""{"say":"","actions":[{{before}}{"op":"type_text","text":"{{text}}"},{"op":"key","key":"enter"}],"more_steps":true}""";
        using var desk = new LoopTests.Desk(n => [new(0, n == 1 ? Steps(string.Empty, half) : n == 2 ? Steps(press, next) : """{"say":"Done.","actions":[],"more_steps":false}""")])
        {
            WhenAsked = d =>
            {
                if (d.Shown.Count > 1) { d.Click(true); return; }
                if (!isSeen) d.App.Set(ScriptedApp.Button("Write", 100, 100));
                d.Brain.InjectSteeringNote("and look at the sign up page");
            }
        };
        desk.App.AppName = "Claude";
        string text = string.Empty;
        AXNodeSnapshot Message() => ScriptedApp.Field("Message", 100, 200, text) with { IsFocused = true };
        desk.App.Set(Message());
        desk.App.WhenPressed = _ => desk.App.Set(Message(), ScriptedApp.Button("Write", 100, 100));
        bool isMarked = false;
        desk.Input.WhenKeys = k => isMarked |= k == "ctrl+a";
        desk.Input.WhenTyped = t => { text = isMarked ? t : text + t; isMarked = false; desk.App.Change("Message", n => n with { Value = text }); };

        await desk.Do("tell Claude to check the login page");

        Assert.That($"{text} | {string.Join(" | ", desk.Shown)}", Is.EqualTo($"{whole} | {half} | {whole}"));
    }

    [TestCase("ctrl", "a", true)]
    [TestCase("ctrl", "u", true)]
    [TestCase("cmd", "a", true)]
    [TestCase("ctrl", "v", false)]
    [TestCase("ctrl", "c", false)]
    [TestCase("shift", "a", false)]
    public void SomeKeysEmptyAField(string first, string second, bool empties) =>
        Assert.That(SafetyGate.EmptiesField(new ActionStep { Op = "hotkey", Keys = [first, second] }), Is.EqualTo(empties));
}
