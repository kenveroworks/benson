using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// Whole skills, from doing a task once to saying its name later, against a made-up computer: apps take time to open, pages take
/// time to load, buttons appear late or move. Nothing here touches the real screen, apps, mouse or keyboard.
/// </summary>
[TestFixture]
public sealed class SkillPlaybackTests : SkillFixture
{
    // ---------------- the made-up computer ----------------

    private sealed class App
    {
        public int OpenMs = 300, WindowMs = 100;
        public List<AXNodeSnapshot> Elements = [];
        public bool HasWindow;
    }

    /// <summary>Time only passes when something waits or acts, so the measured times are exact and the tests are instant.</summary>
    private sealed class Desk : ISkillStage
    {
        public readonly Dictionary<string, App> Apps = [];
        /// <summary>What a press, key or page does: "press Compose", "hotkey ctrl+n", "open mail.example.com".</summary>
        public readonly Dictionary<string, (int Ms, Action<Desk> Change)[]> Effects = [];
        public string Front = "Files";
        public string? Host;
        public bool Loading, FocusedField;
        /// <summary>What was done, in order, as "op target".</summary>
        public readonly List<string> Did = [];
        public readonly List<SafetyRisk> Cards = [];
        public bool Approve = true;
        public SkillInterruption? Interrupted;
        /// <summary>Called before each step; may make the user step in.</summary>
        public Action<int>? BeforeStep;
        public int PrivateTyping;
        public string? FailOnce;
        public readonly Dictionary<string, string?> Layouts = [];
        private readonly HashSet<string> _allowed = [];
        private readonly List<(int At, Action<Desk> Change)> _later = [];
        private bool _webTainted;
        private string _typed = string.Empty;
        private int _clock;

        public void Pass(int ms)
        {
            int end = _clock + ms;
            while (_later.Count > 0 && _later.MinBy(static l => l.At) is var next && next.At <= end)
            {
                _later.Remove(next);
                _clock = Math.Max(_clock, next.At);
                next.Change(this);
            }
            _clock = end;
        }

        public void After(int ms, Action<Desk> change)
        {
            int at = _clock + ms;
            while (_later.Exists(l => l.At == at)) at++;
            _later.Add((at, change));
        }

        private void Happen(string what)
        {
            foreach (var (ms, change) in Effects.GetValueOrDefault(what) ?? []) After(ms, change);
        }

        private Task<T> Took<T>(int ms, Func<T> result)
        {
            Pass(ms);
            return Task.FromResult(result());
        }

        public long NowMs => _clock;
        public bool IsInFront(string app) => Front == app;
        public SkillInterruption? Interruption() => Interrupted;

        public Task<bool> WaitForResumeAsync()
        {
            Pass(2_000);
            Interrupted = null;
            return Task.FromResult(true);
        }

        public Task<bool> WaitForPrivateTypingAsync()
        {
            PrivateTyping++;
            return Took(3_000, static () => true);
        }

        public Task<SkillSighting> FindAsync(SkillTarget target) => Took(12, () => SkillTargetFinder.Find(target, Apps.GetValueOrDefault(Front)?.Elements ?? []));

        public Task<bool> WaitForChangeAsync(int atMostMs)
        {
            if (_later.Count == 0 || _later.Min(static l => l.At) is var next && next > _clock + atMostMs) return Took(atMostMs, static () => false);
            return Took(next - _clock, static () => true);
        }

        public Task SettleAsync(string before) => Took(30, static () => true);
        public Task<bool> HasWindowAsync(string app) => Took(4, () => Front == app && Apps.GetValueOrDefault(app)?.HasWindow == true);
        public Task<string?> PageHostAsync() => Took(4, () => Host);
        public Task<bool?> PageLoadedAsync() => Took(4, () => (bool?)!Loading);
        public Task<bool> HasTextFocusAsync() => Took(4, () => FocusedField);
        public Task<bool> IsVisibleAsync(string text) => Took(60, static () => false);
        public void AllowSite(string host) => _allowed.Add(host);

        private static readonly SkillOutcome NoWindow = SkillOutcome.Failed("arrange_window", "no window");

        public Task<SkillOutcome> PerformAsync(ActionStep action)
        {
            BeforeStep?.Invoke(Did.Count);
            if (Interrupted is not null) return Task.FromResult(SkillOutcome.Interrupted);
            var node = action.Id is { } id ? Apps.GetValueOrDefault(Front)?.Elements.Find(n => n.Id == id) : null;
            string title = node?.Title ?? action.Label ?? action.Target ?? string.Empty;
            // The real safety check, with what the real one would know.
            if (SafetyGate.EvaluateRisk(action, Front, targetElementTitle: title, webTainted: _webTainted, allowedWebHosts: _allowed, outbound: new SafetyOutboundContext(RecentTypedText: _typed)) is { } risk)
            {
                if (risk.HardBlocked) return Task.FromResult(new SkillOutcome(SkillOutcomeKind.Blocked, risk.Reason));
                Cards.Add(risk);
                Pass(1_500);
                if (!Approve) return Task.FromResult(new SkillOutcome(SkillOutcomeKind.Declined));
            }
            if (FailOnce == title)
            {
                FailOnce = null;
                return Task.FromResult(new SkillOutcome(SkillOutcomeKind.NotDone, $"could not press {title}"));
            }
            return Task.FromResult(Do(action, title));
        }

        private SkillOutcome Do(ActionStep action, string title)
        {
            switch (action.Op)
            {
                case "open_app":
                    string name = action.Target ?? string.Empty;
                    if (!Apps.TryGetValue(name, out var app)) return SkillOutcome.Failed("open_app", $"no app called {name}");
                    Pass(30);
                    Did.Add($"open_app {name}");
                    int opens = app.HasWindow ? 40 : app.OpenMs;
                    After(opens, d => d.Front = name);
                    After(opens + app.WindowMs, _ => app.HasWindow = true);
                    Happen($"open {name}");
                    break;
                case "open_url":
                    Pass(30);
                    Did.Add($"open_url {action.Url}");
                    _webTainted = Loading = true;
                    After(80, static d =>
                    {
                        d.Front = "Firefox";
                        d.Apps.TryAdd("Firefox", new());
                        d.Apps["Firefox"].HasWindow = true;
                    });
                    Happen($"open {SkillRunner.Host(action.Url)}");
                    break;
                case "ax_press" or "press" or "ocr_click" or "double_click" or "right_click":
                    Pass(25);
                    Did.Add($"press {title}");
                    Happen($"press {title}");
                    break;
                case "ax_set_value":
                    Pass(40);
                    Did.Add($"fill {title} = {action.Text}");
                    _typed = action.Text ?? string.Empty;
                    break;
                case "type_text":
                    if (!FocusedField) return SkillOutcome.Failed("type_text", "nothing to type in");
                    Pass(40);
                    Did.Add($"type {action.Text}");
                    _typed = action.Text ?? string.Empty;
                    break;
                case "key" or "hotkey":
                    string keys = string.Join('+', action.Keys ?? [action.Key ?? string.Empty]);
                    Pass(15);
                    Did.Add($"{action.Op} {keys}");
                    Happen($"{action.Op} {keys}");
                    break;
                case "arrange_window":
                    if (Apps.GetValueOrDefault(Front)?.HasWindow != true) return NoWindow;
                    Pass(20);
                    Layouts[Front] = action.Layout;
                    Did.Add($"arrange {Front} {action.Layout}");
                    break;
                default:
                    Pass(20);
                    Did.Add($"{action.Op} {action.Target}");
                    break;
            }
            return SkillOutcome.Done;
        }

        public Task<SkillOutcome> SayAsync(string command)
        {
            BeforeStep?.Invoke(Did.Count);
            Pass(15);
            Did.Add($"say {command}");
            Happen($"say {command}");
            return Task.FromResult(SkillOutcome.Done);
        }
    }

    private static AXNodeSnapshot Button(int id, string title, string role = "Button", string? value = null, int x = 100, int? y = null) => new(id, role, title, value, x, y ?? id * 40, 90, 26, IsEnabled: true);

    // ---------------- doing it once and saving it by voice ----------------

    /// <summary>A command Benson planned: its steps, each with the control it hit.</summary>
    private void Planned(string command, string app, params (ActionStep Action, SkillStepBuilder.Context About)[] steps)
    {
        Recorder.Begin(command);
        foreach (var (action, about) in steps) Recorder.Record(action, about with { App = about.App ?? app, SiteWasAsked = true });
        Recorder.Finish(completed: true);
    }

    private static readonly SkillStepBuilder.Context Plain = new();
    private static SkillStepBuilder.Context Hit(string label, string role = "Button", string detail = "") => new() { Label = label, Role = role, Detail = detail };
    private static readonly SkillStepBuilder.Context InField = new() { HadTextFocus = true };

    private async Task<SkillRun> RunOn(Desk desk, string words)
    {
        SkillRun? run = null;
        await Skills.HandleAsync(words, async skill =>
        {
            run = await new SkillRunner(skill.Steps, desk).RunAsync();
            return string.Empty;
        });
        Assert.That(run, Is.Not.Null, words);
        TestContext.Out.WriteLine(run!.Log(words));
        return run;
    }

    // ---------------- 1. several apps and sites, asked for one after another ----------------

    [Test]
    public async Task MorningSetupIsSeveralCommandsInOneSkill()
    {
        Recorder.NoteInstant("open slack", string.Empty, [new() { Op = "open_app", Target = "Slack" }], "Files");
        Recorder.NoteInstant("open calendar", string.Empty, [new() { Op = "open_app", Target = "Calendar" }], "Slack");
        Recorder.NoteInstant("go to mail.example.com", string.Empty, [new() { Op = "open_url", Url = "https://mail.example.com" }], "Calendar");
        Planned("open our notes site", "Firefox", (new() { Op = "open_url", Url = "https://notes.example.com/team" }, Plain));

        Assert.That(await Say("save that as a skill called morning setup"),
            Is.EqualTo("Saved \u201Cmorning setup\u201D: open Slack, open Calendar, open mail.example.com, open notes.example.com/team."));

        var desk = new Desk { Apps = { ["Slack"] = new() { OpenMs = 900 }, ["Calendar"] = new() { OpenMs = 500 }, ["Files"] = new() { HasWindow = true } } };
        var run = await RunOn(desk, "morning setup");
        Assert.That(run.End.Kind, Is.EqualTo(SkillEndKind.Finished));
        Assert.That(desk.Did, Is.EqualTo(new[] { "open_app Slack", "open_app Calendar", "open_url https://mail.example.com", "open_url https://notes.example.com/team" }));
        Assert.That(run.WaitMs, Is.LessThan(50), "Opening things needs no waiting in between");
    }

    // ---------------- 2. arranging windows ----------------

    [Test]
    public async Task WindowsAreArrangedOnlyOnceTheyAreThere()
    {
        Planned("put notes on the left and firefox on the right", "Notes",
            (new() { Op = "open_app", Target = "Notes" }, Plain),
            (new() { Op = "arrange_window", Layout = "left_half" }, Plain),
            (new() { Op = "open_app", Target = "Firefox" }, Plain),
            (new() { Op = "arrange_window", Layout = "right_half" }, Plain with { App = "Firefox" }));
        await Say("make that a skill called side by side");

        var desk = new Desk { Apps = { ["Notes"] = new() { OpenMs = 1_400, WindowMs = 600 }, ["Firefox"] = new() { OpenMs = 700, WindowMs = 250 } } };
        var run = await RunOn(desk, "side by side");
        Assert.That(run.End.Kind, Is.EqualTo(SkillEndKind.Finished));
        Assert.That(desk.Layouts, Is.EqualTo(new Dictionary<string, string?> { ["Notes"] = "left", ["Firefox"] = "right" }));
        Assert.That(run.WaitMs, Is.LessThan(2_000 + 950 + 300), "It waited for the windows and hardly longer");
    }

    // ---------------- 3. starting a document ----------------

    [Test]
    public async Task StartingADocumentTypesOnlyWhenTheTextBoxIsReady()
    {
        Planned("start a new note called standup notes", "Notes",
            (new() { Op = "open_app", Target = "Notes" }, Plain),
            (new() { Op = "hotkey", Keys = ["ctrl", "n"] }, Plain),
            (new() { Op = "type_text", Text = "Standup notes" }, InField),
            (new() { Op = "key", Key = "enter" }, Plain),
            (new() { Op = "type_text", Text = "Yesterday:" }, InField));
        await Say("turn what we just did into a skill called standup notes");

        var desk = new Desk { Apps = { ["Notes"] = new() { OpenMs = 600 } }, Effects = { ["hotkey ctrl+n"] = [(450, static d => d.FocusedField = true)] } };
        var run = await RunOn(desk, "run standup notes");
        Assert.That(run.End.Kind, Is.EqualTo(SkillEndKind.Finished));
        Assert.That(desk.Did, Is.EqualTo(new[] { "open_app Notes", "hotkey ctrl+n", "type Standup notes", "key enter", "type Yesterday:" }));
        Assert.That(run.Timings[2].WaitMs, Is.InRange(430, 560), "It must not type before the new note is there");
    }

    // ---------------- 4. a form that needs a yes ----------------

    private async Task SaveInvoiceForm()
    {
        Planned("fill in the invoice form for Anna and submit it", "Firefox",
            (new() { Op = "open_url", Url = "https://forms.example.com/invoice" }, Plain),
            (new() { Op = "ax_set_value", Id = 3, Text = "Anna Petrov" }, Hit("Client", "Edit")),
            (new() { Op = "ax_set_value", Id = 4, Text = "450" }, Hit("Amount", "Edit")),
            (new() { Op = "press", Label = "Send invoice" }, Hit("Send invoice")));
        await Say("save that as a skill called invoice Anna");
    }

    private static Desk FormDesk() => new()
    {
        Host = "old.example.com",
        // The page that was open before also has such a button.
        Apps = { ["Firefox"] = new() { Elements = [Button(1, "Send invoice")] } },
        Effects =
        {
            ["open forms.example.com"] =
            [
                (700, static d => { d.Host = "forms.example.com"; d.Apps["Firefox"].Elements = []; }),
                (1_600, static d => { d.Loading = false; d.Apps["Firefox"].Elements = [Button(3, "Client", "Edit"), Button(4, "Amount", "Edit"), Button(5, "Send invoice")]; })
            ]
        }
    };

    [Test]
    public async Task AFormAsksEveryTimeBeforeItIsSent()
    {
        await SaveInvoiceForm();
        for (int i = 0; i < 2; i++)
        {
            var desk = FormDesk();
            var run = await RunOn(desk, "invoice Anna");
            Assert.That(run.End.Kind, Is.EqualTo(SkillEndKind.Finished));
            Assert.That(desk.Did, Is.EqualTo(new[] { "open_url https://forms.example.com/invoice", "fill Client = Anna Petrov", "fill Amount = 450", "press Send invoice" }));
            Assert.That(desk.Cards, Has.Count.EqualTo(1), "Sending asks, each time");
            Assert.That(desk.Cards[0].AutoProceedSeconds, Is.Null, "A skill never turns sending into something that goes ahead by itself");
        }
    }

    [Test]
    public async Task SayingNoStopsTheSkill()
    {
        await SaveInvoiceForm();
        var desk = FormDesk();
        desk.Approve = false;
        Assert.That((await RunOn(desk, "invoice Anna")).End, Is.EqualTo(new SkillEnd(SkillEndKind.Declined, 3)));
        Assert.That(desk.Did, Does.Not.Contain("press Send invoice"));
    }

    // ---------------- 5. something has moved ----------------

    [Test]
    public async Task AMovedButtonAndAChangedCountAreStillFound()
    {
        Planned("open the inbox and start an email to the team", "Mail",
            (new() { Op = "open_app", Target = "Mail" }, Plain),
            (new() { Op = "click", X = 60, Y = 200 }, Hit("Inbox (3)", "ListItem")),
            (new() { Op = "click", X = 900, Y = 40 }, Hit("New Message")),
            (new() { Op = "type_text", Text = "team@example.com" }, InField));
        await Say("save this as a skill named team email");

        var desk = new Desk
        {
            Apps = { ["Mail"] = new() { OpenMs = 400, Elements = [Button(1, "Inbox (12)", "ListItem", x: 700, y: 610)] } },
            Effects =
            {
                // The button is somewhere else now, and only shows after the inbox has opened.
                ["press Inbox (12)"] = [(350, static d => d.Apps["Mail"].Elements.Add(Button(9, "New Message", x: 40, y: 700)))],
                ["press New Message"] = [(200, static d => d.FocusedField = true)]
            }
        };
        var run = await RunOn(desk, "team email");
        Assert.That(run.End.Kind, Is.EqualTo(SkillEndKind.Finished));
        Assert.That(desk.Did, Is.EqualTo(new[] { "open_app Mail", "press Inbox (12)", "press New Message", "type team@example.com" }));
    }

    [Test]
    public async Task AButtonThatIsGoneIsHandedOverFromThere_AndNothingIsSentTwice()
    {
        const string words = "I'm in, ping me if you need anything";
        Planned("tell the team I'm in and then archive the thread", "Slack",
            (new() { Op = "open_app", Target = "Slack" }, Plain),
            (new() { Op = "type_text", Text = words }, InField),
            (new() { Op = "press", Label = "Send" }, Hit("Send")),
            (new() { Op = "press", Label = "Archive" }, Hit("Archive")));
        await Say("save that as a skill called say hi");

        var desk = new Desk { FocusedField = true, Apps = { ["Slack"] = new() { Elements = [Button(1, "Send"), Button(2, "Archive all")] } } };
        var run = await RunOn(desk, "say hi");
        Assert.That(run.End, Is.EqualTo(new SkillEnd(SkillEndKind.NeedsHelp, 3, "\u201CArchive\u201D is not on the screen")));
        Assert.That(desk.Did, Does.Not.Contain("press Archive all"), "Never the next best button");
        Assert.That(desk.Cards, Has.Count.EqualTo(1));

        var handoff = new SkillHandoff("say hi", Store.Lookup("say hi")!.Steps, run.End.At, run.End.Why);
        Assert.That(handoff.PlannerCommand, Does.Contain("Already done, never do these again: 1. Open Slack; 2. Type"));
        Assert.That(handoff.PlannerCommand, Does.Contain("Still to do, in this order: 4. Click"));
        // The model may finish, but not send or type the same again.
        Assert.That(handoff.Refusal(new() { Op = "press", Label = "Send" }, string.Empty, typedSince: 0, finalSince: 0), Is.Not.Null);
        Assert.That(handoff.Refusal(new() { Op = "click", X = 1, Y = 1 }, "Send", 0, 0), Is.Not.Null);
        Assert.That(handoff.Refusal(new() { Op = "type_text", Text = words }, string.Empty, 0, 0), Is.Not.Null);
        Assert.That(handoff.Refusal(new() { Op = "press", Label = "Archive all" }, string.Empty, 0, 0), Is.Null);
        Assert.That(handoff.Refusal(new() { Op = "press", Label = "Send" }, string.Empty, typedSince: 1, finalSince: 0), Is.Null, "something new was typed, so this sends that");
    }

    // ---------------- 6. a slow page, a switch, and the user stepping in ----------------

    [Test]
    public async Task ASlowPageIsWaitedFor_AndAFastOneIsNot()
    {
        Planned("open the dashboard and export it", "Firefox",
            (new() { Op = "open_url", Url = "https://stats.example.com" }, Plain),
            (new() { Op = "press", Label = "Export" }, Hit("Export")));
        await Say("create a skill from that and call it export stats");
        async Task<SkillRun> Ready(int ms)
        {
            var desk = new Desk
            {
                Effects =
                {
                    ["open stats.example.com"] =
                    [
                        (Math.Min(ms, 300), static d => d.Host = "stats.example.com"),
                        (ms, static d => { d.Loading = false; d.Apps["Firefox"].Elements = [Button(2, "Export")]; })
                    ]
                }
            };
            var run = await RunOn(desk, "export stats");
            Assert.That(run.End.Kind, Is.EqualTo(SkillEndKind.Finished));
            return run;
        }
        Assert.That((await Ready(350)).WaitMs, Is.LessThan(350 + 100));
        Assert.That((await Ready(6_000)).WaitMs, Is.InRange(5_900, 6_000 + 250));
    }

    [TestCase("on", 0)]
    [TestCase("off", 1)]
    public async Task ASwitchThatIsAlreadyRightIsLeftAlone(string value, int presses)
    {
        Planned("turn on night light", "Settings", (new() { Op = "press", Label = "Night light" }, Hit("Night light", "CheckBox", "Pressed CheckBox \"Night light\", it is on now")));
        await Say("save that as a skill called evening light");
        Assert.That(Store.Lookup("evening light")?.Steps[0].State, Is.EqualTo("on"));
        var desk = new Desk { Front = "Settings", Apps = { ["Settings"] = new() { HasWindow = true, Elements = [Button(1, "Night light", "CheckBox", value)] } } };
        Assert.That((await RunOn(desk, "evening light")).End.Kind, Is.EqualTo(SkillEndKind.Finished));
        Assert.That(desk.Did, Has.Count.EqualTo(presses));
    }

    [Test]
    public async Task TakingTheMousePauses_AndTheStepIsNotLostOrDoubled()
    {
        await SaveInvoiceForm();
        var desk = FormDesk();
        bool hasPaused = false;
        desk.BeforeStep = count =>
        {
            if (count != 2 || hasPaused) return;
            hasPaused = true;
            desk.Interrupted = SkillInterruption.Paused;
        };
        Assert.That((await RunOn(desk, "invoice Anna")).End.Kind, Is.EqualTo(SkillEndKind.Finished));
        Assert.That(hasPaused, Is.True);
        Assert.That(desk.Did.Count(static d => d.StartsWith("fill Amount", StringComparison.Ordinal)), Is.EqualTo(1));
        Assert.That(desk.Did, Has.Count.EqualTo(4));
    }

    [Test]
    public async Task NewWordsStopTheSkillWhereItIs()
    {
        await SaveInvoiceForm();
        var desk = FormDesk();
        desk.BeforeStep = count => { if (count == 2) desk.Interrupted = SkillInterruption.NewWords; };
        Assert.That((await RunOn(desk, "invoice Anna")).End, Is.EqualTo(new SkillEnd(SkillEndKind.NeedsHelp, 2, "you said something new")));
        Assert.That(desk.Did, Has.Count.EqualTo(2));
    }

    // ---------------- 7. private text ----------------

    [Test]
    public async Task APasswordIsNeverSaved_AndTheUserTypesIt()
    {
        Planned("log in to the portal with my password hunter22x", "Firefox",
            (new() { Op = "open_url", Url = "https://portal.example.com/login?token=abc123def456&lang=en" }, Plain),
            (new() { Op = "ax_set_value", Id = 1, Text = "sam@example.com" }, Hit("Email", "Edit")),
            (new() { Op = "ax_set_value", Id = 2, Text = "hunter22x" }, Hit("Password", "Edit")),
            (new() { Op = "press", Label = "Log in" }, Hit("Log in")));
        Assert.That(await Say("save that as a skill called portal"), Does.Contain("I didn't keep the private text"));
        string file = await System.IO.File.ReadAllTextAsync(File);
        foreach (string secret in (string[])["hunter22x", "abc123def456"]) Assert.That(file, Does.Not.Contain(secret));

        var desk = new Desk
        {
            Effects =
            {
                ["open portal.example.com"] =
                [
                    (400, static d =>
                    {
                        d.Host = "portal.example.com";
                        d.Loading = false;
                        d.Apps["Firefox"].Elements = [Button(1, "Email", "Edit"), Button(3, "Log in")];
                    })
                ]
            }
        };
        Assert.That((await RunOn(desk, "open the portal skill")).End.Kind, Is.EqualTo(SkillEndKind.Finished));
        Assert.That(desk.PrivateTyping, Is.EqualTo(1));
        Assert.That(desk.Did[^1], Is.EqualTo("press Log in"));
    }

    // ---------------- 8. steps that can't be repeated ----------------

    [Test]
    public async Task AStepWithoutANameIsSaidWhenSaving_AndHandedOver()
    {
        Planned("open the board and click the blue dot", "Firefox",
            (new() { Op = "open_url", Url = "https://board.example.com" }, Plain),
            (new() { Op = "click", X = 412, Y = 300 }, Plain),
            (new() { Op = "press", Label = "Share" }, Hit("Share")));
        Assert.That(await Say("save that as a skill called board"), Does.Contain("I can't repeat step 2 exactly, because it clicked something that has no name"));
        Assert.That(Store.Lookup("board")?.Steps, Has.Count.EqualTo(3), "No step goes missing");
        var desk = new Desk { Effects = { ["open board.example.com"] = [(100, static d => { d.Host = "board.example.com"; d.Loading = false; })] } };
        Assert.That((await RunOn(desk, "board skill")).End, Is.EqualTo(new SkillEnd(SkillEndKind.NeedsHelp, 1, "it clicked something that has no name")));
        Assert.That(desk.Did, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task AStepThatFailsOnceIsTriedAgain_ButOneThatMayHaveWorkedIsNot()
    {
        await SaveInvoiceForm();
        var desk = FormDesk();
        desk.FailOnce = "Send invoice";
        Assert.That((await RunOn(desk, "invoice Anna")).End.Kind, Is.EqualTo(SkillEndKind.Finished));
        Assert.That(desk.Did.Count(static d => d == "press Send invoice"), Is.EqualTo(1));

        Assert.That(SkillOutcome.Failed("shell", "exit 1"), Is.EqualTo(new SkillOutcome(SkillOutcomeKind.Unsure, "exit 1")));
        Assert.That(SkillOutcome.Failed("ax_press", "gone"), Is.EqualTo(new SkillOutcome(SkillOutcomeKind.NotDone, "gone")));
        foreach (string op in (string[])["press", "ax_press", "ax_menu", "click", "ocr_click", "cdp_eval"])
            Assert.That(SkillOutcome.Failed(op, Benson.Core.Abstractions.PressCheck.Uncertain("Pressed 'Pay'").Output).Kind, Is.EqualTo(SkillOutcomeKind.Unsure), $"{op}: a press that may have worked is not tried again");
    }
}

/// <summary>A skill that starts a program in a terminal while another program is running there.</summary>
[TestFixture]
public sealed class SkillTerminalTests
{
    private sealed class Shell(bool isBusy, bool opensWindow = true) : ISkillStage
    {
        private bool _isBusy = isBusy;
        private string _front = "Files";
        private long _time;
        public readonly List<string> Did = [];
        public long NowMs => _time += 10;
        public bool IsInFront(string app) => _front == app;
        public SkillInterruption? Interruption() => null;
        public Task<bool> WaitForResumeAsync() => Task.FromResult(true);
        public Task<bool> WaitForPrivateTypingAsync() => Task.FromResult(true);
        public Task<SkillSighting> FindAsync(SkillTarget target) => Task.FromResult<SkillSighting>(new SkillSighting.Missing());

        public Task<bool> WaitForChangeAsync(int atMostMs)
        {
            _time += atMostMs;
            return Task.FromResult(false);
        }

        public Task SettleAsync(string before) => Task.CompletedTask;
        public Task<bool> HasWindowAsync(string app) => Task.FromResult(_front == app);
        public Task<string?> PageHostAsync() => Task.FromResult<string?>(null);
        public Task<bool?> PageLoadedAsync() => Task.FromResult<bool?>(true);
        public Task<bool> HasTextFocusAsync() => Task.FromResult(true);
        public Task<bool> TerminalIsBusyAsync() => Task.FromResult(_isBusy);
        public Task<bool> IsVisibleAsync(string text) => Task.FromResult(true);
        public void AllowSite(string host) { }

        public Task<SkillOutcome> PerformAsync(ActionStep action)
        {
            if (action.Op == "open_app") _front = action.Target ?? string.Empty;
            if (action.Op == "hotkey" && opensWindow) _isBusy = false;
            Did.Add($"{action.Op} {(action.Keys is { } keys ? string.Join('+', keys) : action.Text ?? action.Layout ?? action.Target ?? action.Key)}");
            return Task.FromResult(SkillOutcome.Done);
        }

        public Task<SkillOutcome> SayAsync(string command) => Task.FromResult(SkillOutcome.Done);
    }

    internal static SemanticStep[] Steps(string typed, params SemanticStep[] between) =>
    [
        new("open_app") { Target = "Terminal" }, new("arrange_window") { Layout = "right", App = "Terminal" }, .. between,
        new("type_text") { Text = typed, App = "Terminal" }, new("key") { Key = "enter", App = "Terminal" }
    ];

    [Test]
    public async Task ABusyTerminalGetsANewWindowBeforeItIsArranged()
    {
        var shell = new Shell(isBusy: true);
        Assert.That((await new SkillRunner(Steps("codex"), shell).RunAsync()).End.Kind, Is.EqualTo(SkillEndKind.Finished));
        Assert.That(shell.Did, Is.EqualTo(new[] { "open_app Terminal", "hotkey ctrl+shift+n", "arrange_window right", "type_text codex", "key enter" }));
    }

    [Test]
    public async Task AFreeTerminalAndAMessageToTheAgentNeedNone()
    {
        var free = new Shell(isBusy: false);
        await new SkillRunner(Steps("claude"), free).RunAsync();
        Assert.That(free.Did, Does.Not.Contain("hotkey ctrl+shift+n"));
        var message = new Shell(isBusy: true);
        await new SkillRunner(Steps("what is new in the project"), message).RunAsync();
        Assert.That(message.Did, Does.Not.Contain("hotkey ctrl+shift+n"), "it is meant for the program that runs there");
    }

    [Test]
    public async Task NothingIsTypedWhenNoFreeWindowComes()
    {
        var stuck = new Shell(isBusy: true, opensWindow: false);
        Assert.That((await new SkillRunner(Steps("cd app && claude"), stuck).RunAsync()).End, Is.EqualTo(new SkillEnd(SkillEndKind.NeedsHelp, 1, "Terminal is busy with something else")));
        Assert.That(stuck.Did.Any(static d => d.StartsWith("type_text", StringComparison.Ordinal)), Is.False);
    }
}

/// <summary>One yes for the terminal a skill opens and the line it types there.</summary>
[TestFixture]
public sealed class SkillTerminalQuestionTests
{
    private static SafetyRisk? Opening(SafetyOutboundContext context, string front = "Firefox") =>
        SafetyGate.EvaluateRisk(new ActionStep { Op = "open_app", Target = "Terminal" }, front, webTainted: true, outbound: context);

    private static SafetyRisk? Typing(string text, SafetyOutboundContext context) =>
        SafetyGate.EvaluateRisk(new ActionStep { Op = "type_text", Text = text }, "Terminal", webTainted: true, outbound: context);

    [Test]
    public void TheQuestionSaysWhatTheLineDoes()
    {
        Assert.That(SkillRunner.TerminalLine(0, SkillTerminalTests.Steps("claude")), Is.EqualTo("claude"));
        var context = new SafetyOutboundContext(RunsNext: "npm run deploy");
        var risk = Opening(context)!;
        Assert.That(risk.HardBlocked, Is.False);
        Assert.That(risk.IgnoresGlobalToggle, Is.True);
        Assert.That(risk.Preview, Is.EqualTo("npm run deploy"));
        var card = ConfirmCopy.For(new PendingConfirmation(risk.Summary, risk.Reason, risk.Preview, Plain: risk.Plain));
        Assert.That(card.Title, Is.EqualTo("Open Terminal and start something there?"));
        Assert.That(card.Message, Does.Contain(PlainWords.Unknown.Explanation()));
        Assert.That(card.Detail, Is.EqualTo("npm run deploy"), "after a page, the line itself is there to see");
        // Opening it, or starting an assistant there, harms nothing.
        Assert.That(Opening(new()), Is.Null);
        foreach (string name in (string[])["claude", "gemini", "codex", "python3"]) Assert.That(Opening(new(RunsNext: name)), Is.Null, name);
        Assert.That(Opening(context, front: "Terminal"), Is.Null, "it is open already, so the line is asked about when it is typed");
    }

    [Test]
    public void OnlyTheLineThatWasShownIsCovered()
    {
        var context = new SafetyOutboundContext(WindowTitle: "notes \u2014 bash");
        Assert.That(Typing("npm run deploy", context), Is.Not.Null);
        Assert.That(Typing("claude", context), Is.Null);
        context = context with { TypesAllowedText = true };
        Assert.That(Typing("npm run deploy", context), Is.Null);
        Assert.That(Typing("rm -rf ~/Documents", context), Is.Not.Null, "A dangerous line is always asked about by itself");
        Assert.That(Typing("cat ~/.ssh/id_ed25519", context)?.HardBlocked, Is.EqualTo(Typing("cat ~/.ssh/id_ed25519", new())?.HardBlocked).And.True);
        // Something else happens in between, or the line is not one line: two questions, as before.
        Assert.That(SkillRunner.TerminalLine(0, SkillTerminalTests.Steps("claude", new SemanticStep("open_url") { Url = "https://x.com" })), Is.Null);
        Assert.That(SkillRunner.TerminalLine(0, SkillTerminalTests.Steps("one\ntwo")), Is.Null);
        Assert.That(SkillRunner.TerminalLine(1, SkillTerminalTests.Steps("claude")), Is.Null);
    }

    /// <summary>Waiting because the user said so is part of that one time, not of the skill.</summary>
    [Test]
    public void APauseIsNoStepOfASkill()
    {
        Assert.That(SkillStepBuilder.Build(new() { Op = "pause" }, new()), Is.InstanceOf<SkillStepBuilder.Built.Nothing>());
        Assert.That(SkillStepBuilder.Build(new() { Op = "save_skill" }, new()), Is.InstanceOf<SkillStepBuilder.Built.Nothing>());
        Assert.That(SkillStepBuilder.Build(new() { Op = "press", Target = "Save" }, new()), Is.Not.InstanceOf<SkillStepBuilder.Built.Nothing>());
    }
}
