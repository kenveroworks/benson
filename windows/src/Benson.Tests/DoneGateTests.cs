using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

/// <summary>"Finished" only counts when nothing the last step opened is still waiting for an answer.</summary>
public class DoneGateTests
{
    private static AccessibilitySnapshot Screen(params AXNodeSnapshot[] nodes) => new(7, "App", "app", "Window", new RectD(0, 0, 1000, 800), nodes, []);
    private static readonly AXNodeSnapshot[] Photos = [Button("Delete", 10, 10), Button("Share", 100, 10), Text("3 selected", 200, 10)];

    private static DoneGate GateThatSaw(AccessibilitySnapshot s)
    {
        var gate = new DoneGate();
        gate.Saw(s);
        return gate;
    }

    [Test]
    public void AnOpenDialogIsAnsweredFirst()
    {
        var seen = Screen(Photos);
        var gate = GateThatSaw(seen);
        var now = Screen([.. Photos, Text("Delete 3 photos?", 300, 300), Text("They stay in the bin for 30 days.", 300, 320), Button("Keep", 300, 360), Button("Delete", 400, 360)]) with
        {
            Dialogs = [new OpenDialog("Confirm", new RectD(280, 280, 300, 120))]
        };
        Assert.That(gate.StillOpen(seen, now, arrivedOnly: false), Is.EqualTo(
            "NOT DONE YET: the last step opened a question that is still on screen: 'Confirm Delete 3 photos? They stay in the bin for 30 days. [Keep, Delete]'. Answer it if the request calls for it, otherwise ask the user."));
        Assert.That(gate.StillOpen(seen, now, arrivedOnly: false), Is.Null, "the same dialog sends the model back only once");
    }

    [Test]
    public void ADialogThatWasThereBeforeIsNoNews()
    {
        var open = Screen(Photos) with { Dialogs = [new OpenDialog("Share", new RectD(280, 280, 300, 120))] };
        Assert.That(GateThatSaw(open).StillOpen(open, open, arrivedOnly: false), Is.Null);
    }

    [TestCase("Leave without paying?")]
    [TestCase("¿Eliminar 3 fotos?")]
    [TestCase("3枚の写真を削除しますか？")]
    [TestCase("هل تريد الحذف؟")]
    public void AQuestionWithNewButtonsCountsWithoutADialog(string question)
    {
        var seen = Screen(Photos);
        string? why = GateThatSaw(seen).StillOpen(seen, Screen([.. Photos, Text(question, 300, 300), Button("A", 300, 360), Button("B", 400, 360)]), arrivedOnly: false);
        Assert.That(why, Does.Contain(question).And.Contain("[A, B]"));
    }

    /// <summary>A chat shows the message that was just sent, and its "Send" button is new because something was typed.</summary>
    [TestCase("How is my latest post doing?", "How is my latest post doing?", false)]
    [TestCase("Hi Anna,\nare you free on Friday?\n", "are you free on Friday?", false)]
    [TestCase("How is my latest post doing?", "Send it without a picture?", true)]
    [TestCase("Delete", "Delete 3 photos?", true)]
    public void WhatTheStepsWroteThemselvesIsNoQuestion(string wrote, string shows, bool isAsked)
    {
        var seen = Screen(Photos);
        var gate = GateThatSaw(seen);
        gate.Wrote([wrote]);
        string? why = gate.StillOpen(seen, Screen([.. Photos, Text(shows, 300, 300), Button("Attach", 300, 360)]), arrivedOnly: false);
        Assert.That(why, isAsked ? Does.Contain(shows) : Is.Null);
    }

    [Test]
    public void AQuestionInOrdinaryTextIsNone()
    {
        var seen = Screen(Photos);
        Assert.That(GateThatSaw(seen).StillOpen(seen, Screen([.. Photos, Text("Why is the sky blue?", 300, 300)]), arrivedOnly: false), Is.Null);
    }

    /// <summary>A post in a feed that ends in a question mark, with buttons elsewhere on the page.</summary>
    [Test]
    public void AQuestionThatNothingNearCouldAnswerIsNone()
    {
        var seen = Screen(Photos);
        string? Why(params AXNodeSnapshot[] more) => GateThatSaw(seen).StillOpen(seen, Screen([.. Photos, .. more]), arrivedOnly: false);
        var asked = Text("Which one would you pick?", 300, 300);
        Assert.That(Why(asked, Button("New tab", 300, 20)), Is.Null, "above it");
        Assert.That(Why(asked, Button("Scan free", 300, 700)), Is.Null, "far below it");
        Assert.That(Why(asked, Button("Open menu", 900, 320)), Is.Null, "far beside it");
        Assert.That(Why(asked, Button("New tab", 300, 20), Button("This one", 300, 360)), Does.Contain("[This one]"), "only what stands with it is told");
        Assert.That(Why(asked, Text("Was it any good?", 300, 700), Button("This one", 300, 340)), Does.Contain("Which one would you pick? [This one]"), "the question that can be answered");
        var feed = Text("What\u2019s happening?", 300, 300);
        Assert.That(Why(feed, Button("For you", 300, 330) with { Role = "TabItem" }, Button("Following", 400, 330) with { Role = "TabItem" }), Is.Null, "a tab leads to another page and answers nothing");
    }

    /// <summary>The steps scrolled to "Send" and pressed it, and it still stands there. Told as news, it would be pressed twice.</summary>
    [Test]
    public void TheButtonThatWasPressedIsNoNews()
    {
        var seen = Screen(Photos);
        string? Why(AXNodeSnapshot pressed, AXNodeSnapshot now)
        {
            var gate = GateThatSaw(seen);
            gate.Pressed([pressed]);
            var after = Screen([.. Photos, now]);
            string? why = gate.StillOpen(seen, after, arrivedOnly: false);
            gate.Saw(after);
            return why ?? gate.LeftUnpressed(after);
        }

        var send = Button("Send", 100, 700);
        Assert.That(Why(send, send), Is.Null);
        Assert.That(Why(send, Button("Send", 100, 730)), Is.Null, "the page has put a new one there");
        Assert.That(Why(Photos[1], send), Does.Contain("'Send'"), "another one was pressed");
        Assert.That(Why(Button("Delete all", 100, 700), send), Does.Contain("'Send'"), "it says something else now");
    }

    /// <summary>"Delete account" asks "Delete your account?", and the button for that is called the same.</summary>
    [Test]
    public void WhatAPressAsksIsTold_AlsoWhereItsButtonIsCalledLikeTheOneThatWasPressed()
    {
        var seen = Screen(Photos);
        var delete = Button("Delete account", 10, 700);
        AccessibilitySnapshot now = Screen([.. Photos, Text("Delete your account?", 300, 300), Button("Cancel", 300, 360), Button("Delete account", 400, 360), delete]);
        foreach (var asks in new[] { now, now with { Dialogs = [new OpenDialog("", new RectD(280, 280, 300, 120))] } })
        {
            var gate = GateThatSaw(seen);
            gate.Pressed([delete]);
            Assert.That(gate.StillOpen(seen, asks, arrivedOnly: false), Does.Contain("Delete your account? [Cancel, Delete account]"));
        }
    }

    [Test]
    public void AQuestionThatTheStepsHaveAnsweredIsNone()
    {
        var seen = Screen(Photos);
        AXNodeSnapshot Choice(string name, int x, int y) => Button(name, x, y) with { Role = "RadioButton" };
        AXNodeSnapshot yes = Choice("Yes", 300, 360), other = Choice("Full time", 300, 260);
        var now = Screen([.. Photos, other, Text("Are you open to relocating?", 300, 300), yes, Choice("No", 400, 360)]);
        string? Why(AXNodeSnapshot chosen)
        {
            var gate = GateThatSaw(seen);
            gate.Pressed([chosen]);
            return gate.StillOpen(seen, now, arrivedOnly: false);
        }

        Assert.That(Why(yes), Is.Null);
        Assert.That(Why(other), Does.Contain("Are you open to relocating? [Yes, No]"), "what was chosen stands above the question");
    }

    /// <summary>The form went on to "Check your transfer". The model looks at that page and ends without a word.</summary>
    [Test]
    public void AButtonThatTheStepsHaveBrought_IsAskedAboutOnce_WhenTheTaskEndsWithoutAWord()
    {
        var form = Screen(Text("Transfer", 10, 10), Button("Continue", 10, 100));
        var page = Screen(Text("Check your transfer", 10, 10), Button("Confirm transfer", 10, 100), Button("Back", 100, 100));

        var gate = GateThatSaw(form);
        gate.Saw(page);
        Assert.That(gate.LeftUnpressed(page), Does.StartWith("NOT DONE YET: your steps have brought a screen with 'Confirm transfer', which nobody has pressed"));
        Assert.That(gate.LeftUnpressed(page), Is.Null, "asked once");

        gate = GateThatSaw(page);
        gate.Saw(page);
        Assert.That(gate.LeftUnpressed(page), Is.Null, "it was there when the user spoke");

        gate = GateThatSaw(form);
        gate.Saw(page);
        Assert.That(gate.LeftUnpressed(form), Is.Null, "it is gone");
        gate.Pressed([Button("Confirm transfer", 10, 100)]);
        Assert.That(gate.LeftUnpressed(page), Is.Null, "a step has pressed it, and it stayed");
    }

    [Test]
    public void TheButtonsOfNewRowsAndOfAWholeProgramAreNoNextStep()
    {
        var list = Screen(Text("Pantry", 10, 10), Button("Print", 10, 100));
        var rows = Screen(Text("Pantry", 10, 10), Button("Print", 10, 100), Button("Remove garlic", 300, 200), Button("Remove lemons", 300, 230));
        var program = Screen([.. Enumerable.Range(0, 6).Select(i => Button($"Tool {i}", 10 + 60 * i, 10)), Button("Send", 10, 100)]);
        foreach (var next in new[] { rows, program })
        {
            var gate = GateThatSaw(list);
            gate.Saw(next);
            Assert.That(gate.LeftUnpressed(next), Is.Null);
        }
    }

    [Test]
    public void ANewPageWithAButtonThatSettlesSomethingIsLookedAtOnce()
    {
        var seen = Screen(Photos);
        var gate = GateThatSaw(seen);
        var form = Screen(Text("New message", 300, 100), Button("Send", 300, 360), Button("Bold", 400, 360));
        Assert.That(gate.StillOpen(seen, form, arrivedOnly: false), Does.StartWith("NOT DONE YET: the last step opened a screen you have not seen, with: 'Send'. Press one only if the request needs it."));
        Assert.That(gate.StillOpen(seen, form, arrivedOnly: false), Is.Null);
        Assert.That(GateThatSaw(seen).StillOpen(seen, form, arrivedOnly: true), Is.Null, "\"open the mail app\" is done when it is open");
        var known = GateThatSaw(seen);
        known.Saw(form);
        Assert.That(known.StillOpen(seen, form, arrivedOnly: false), Is.Null, "the model has seen that button before");
    }

    [Test]
    public void ASideBarThatShowsOtherThings_OrAWholeProgram_IsNoNextStep()
    {
        var seen = Screen(Photos);
        AXNodeSnapshot[] bar = [.. Enumerable.Range(0, 12).Select(i => Button($"Style {i}", 800, 100 + i * 30)), Button("Send to Back", 800, 500), Button("Merge", 800, 530, enabled: false), Box("Banded rows", 800, 560)];
        Assert.That(GateThatSaw(seen).StillOpen(seen, Screen([.. Photos, .. bar]), arrivedOnly: false), Is.Null);
        Assert.That(GateThatSaw(seen).StillOpen(seen, Screen([.. Photos, .. bar.TakeLast(3)]), arrivedOnly: false), Does.Contain("Its button 'Merge' is greyed out"), "a page with little else on it");
    }

    [Test]
    public void TheNextPageOfADialogWithoutANameIsNews()
    {
        OpenDialog[] open = [new OpenDialog("", new RectD(280, 280, 300, 200))];
        var first = Screen([.. Photos, Text("Turn on backup?", 300, 300), Text("It uses mobile data.", 300, 320), Button("Not now", 300, 440), Button("Next", 400, 440)]) with { Dialogs = open };
        var second = Screen([.. Photos, Text("Your phone number", 300, 300), Text("We send you a code.", 300, 320), Button("Not now", 300, 440), Button("Turn on", 400, 440)]) with { Dialogs = open };
        Assert.That(GateThatSaw(first).StillOpen(first, second, arrivedOnly: false), Does.Contain("Your phone number We send you a code. [Not now, Turn on]"));

        var typed = Screen([.. first.Nodes, Text("3 of 160 letters", 300, 400)]) with { Dialogs = open };
        Assert.That(GateThatSaw(first).StillOpen(first, typed, arrivedOnly: false), Is.Null, "it is the same page and says a little more");
    }

    [Test]
    public void ANewLineInAListBringsItsOwnButton_AndThatIsNoNextStep()
    {
        var seen = Screen(Text("Milk", 100, 100), Button("Remove Milk", 500, 100), Field("Item", 100, 60), Button("Add", 320, 60));
        var after = Screen([.. seen.Nodes, Text("Garlic", 100, 130), Button("Remove Garlic", 500, 130)]);
        Assert.That(GateThatSaw(seen).StillOpen(seen, after, arrivedOnly: false), Is.Null);

        var order = Screen(Text("Your order", 100, 60), Button("Track order", 500, 60));
        Assert.That(GateThatSaw(order).StillOpen(order, Screen([.. order.Nodes, Button("Place order", 500, 400)]), arrivedOnly: false), Does.Contain("'Place order'"), "same column, but another thing to do");
        var sent = Screen(Button("Send feedback", 40, 700));
        Assert.That(GateThatSaw(sent).StillOpen(sent, Screen([.. sent.Nodes, Button("Send to Anna", 500, 400)]), arrivedOnly: false), Does.Contain("'Send to Anna'"), "the same word, but elsewhere");
    }

    [Test]
    public void WhatIsGreyedOutIsNoNextStep()
    {
        var seen = Screen(Photos);
        Assert.That(GateThatSaw(seen).StillOpen(seen, Screen([.. Photos, Button("Send", 300, 360, enabled: false)]), arrivedOnly: false), Is.Null);
    }

    [TestCase("Why are you cancelling?", "a question")]
    [TestCase("Tell us your reason", "a screen you have not seen")]
    public void APageThatWaitsForAChoiceIsNotTheEnd(string words, string why)
    {
        var seen = Screen(Photos);
        AXNodeSnapshot Reason(string name, int y) => new(0, "RadioButton", name, "off", 300, y, 200, 20, IsEnabled: true);
        var now = Screen([Text(words, 300, 300), Reason("I can't make it", 330), Reason("Something else", 350), Button("Continue", 300, 380, enabled: false)]);
        var gate = GateThatSaw(seen);
        Assert.That(gate.StillOpen(seen, now, arrivedOnly: false), Does.Contain(why).And.Contain("I can't make it"));
        Assert.That(gate.StillOpen(seen, now, arrivedOnly: false), Is.Null, "only once");
        Assert.That(GateThatSaw(seen).StillOpen(seen, now, arrivedOnly: true), Is.Null, "the page was only gone to");
        Assert.That(GateThatSaw(now).StillOpen(seen, now, arrivedOnly: false), Is.Null, "the model has seen it before");
    }

    // ---------------- what a step closes ----------------

    [Test]
    public void ThePageBehindAClosedTabAsksNothing()
    {
        var seen = Screen(Text("Inbox", 10, 60), Button("Reply", 10, 100));
        var behind = Screen(Text("Why open source?", 10, 60), Button("Open menu", 300, 60));
        Assert.That(GateThatSaw(seen).StillOpen(seen, behind, arrivedOnly: true), Is.Null);
        Assert.That(GateThatSaw(seen).StillOpen(seen, behind, arrivedOnly: false), Does.Contain("Why open source? [Open menu]"), "a step that did not close anything has brought it");
        var asks = behind with { Dialogs = [new OpenDialog("Leave the page?", new RectD(0, 40, 400, 80))] };
        Assert.That(GateThatSaw(seen).StillOpen(seen, asks, arrivedOnly: true), Does.Contain("Leave the page?"), "a dialog always counts");
    }

    [Test]
    public void OnlyAnotherWindowOrTabWasBehind()
    {
        AccessibilitySnapshot Window(string title, int app = 7) => Screen() with { WindowTitle = title, Pid = app };
        foreach (var step in new ActionStep[] { new() { Op = "close_app", Target = "Mail" }, new() { Op = "hotkey", Keys = ["ctrl", "w"] } })
        {
            Assert.That(JarvisOrchestrator.ShowsWhatWasBehind(step, Window("Inbox"), Window("Benson")), Is.True);
            Assert.That(JarvisOrchestrator.ShowsWhatWasBehind(step, Window("Inbox"), Window("Inbox", 8)), Is.True);
            Assert.That(JarvisOrchestrator.ShowsWhatWasBehind(step, Window("Draft"), Window("Draft")), Is.False, "it may ask whether to save the draft");
        }
        Assert.That(JarvisOrchestrator.ShowsWhatWasBehind(new ActionStep { Op = "press", Target = "Next" }, Window("Inbox"), Window("Benson")), Is.False);
        Assert.That(JarvisOrchestrator.ShowsWhatWasBehind(null, Window("Inbox"), Window("Benson")), Is.False);

        // Going to a tab or a window that is open already.
        var tabs = Window("Inbox") with { Nodes = [Button("Benson", 10, 10) with { Role = "TabItem" }, Button("Next", 10, 60)] };
        Assert.That(JarvisOrchestrator.ShowsWhatWasBehind(new ActionStep { Op = "press", Target = "Benson" }, tabs, Window("Benson")), Is.True);
        Assert.That(JarvisOrchestrator.ShowsWhatWasBehind(new ActionStep { Op = "press", Target = "Next" }, tabs, Window("Benson")), Is.False);
        Assert.That(JarvisOrchestrator.ShowsWhatWasBehind(new ActionStep { Op = "press", Target = "Benson" }, tabs, tabs), Is.False, "a tab inside the window");
        Assert.That(JarvisOrchestrator.ShowsWhatWasBehind(new ActionStep { Op = "focus_window", Target = "Benson" }, Window("Inbox"), Window("Benson")), Is.True);
    }

    [TestCase(true, "ctrl", "w")]
    [TestCase(true, "ctrl", "shift", "w")]
    [TestCase(true, "ctrl", "q")]
    [TestCase(true, "ctrl+w")]
    [TestCase(true, "alt", "f4")]
    [TestCase(false, "w")]
    [TestCase(false, "shift", "w")]
    [TestCase(false, "ctrl", "c")]
    [TestCase(false, "ctrl", "t")]
    [TestCase(false, "f4")]
    public void WhichKeysCloseSomething(bool closes, params string[] keys) =>
        Assert.That(JarvisOrchestrator.Closes(new ActionStep { Op = "hotkey", Keys = [.. keys] }), Is.EqualTo(closes));

    [Test]
    public void WhichStepsCloseSomething()
    {
        Assert.That(JarvisOrchestrator.Closes(new ActionStep { Op = "close_app", Target = "Notes" }), Is.True);
        Assert.That(JarvisOrchestrator.Closes(new ActionStep { Op = "open_app", Target = "Notes" }), Is.False);
    }

    // ---------------- Benson's own windows ----------------

    [Test]
    public void WhatIsToldAboutClosingItsOwnWindows()
    {
        Assert.That(OwnWindows.Told(1, []), Is.EqualTo(("closed your own window", true)));
        Assert.That(OwnWindows.Told(0, []).Ok, Is.False, "the user hears that there was nothing to close");
        var stuck = OwnWindows.Told(1, ["Benson Settings"]);
        Assert.That(stuck.Ok, Is.False);
        Assert.That(stuck.Text, Does.Contain("Benson Settings"));
        // Closing them is all it may do there.
        Assert.That(SafetyGate.EvaluateRisk(new ActionStep { Op = "close_app", Target = "Benson" }, "Notes", outbound: new SafetyOutboundContext(UserCommand: "close your settings")), Is.Null);
        Assert.That(SafetyGate.EvaluateRisk(new ActionStep { Op = "press", Target = "Delete" }, "Benson")?.HardBlocked, Is.True);
    }

    [Test]
    public void AnOrdinaryResultIsDone()
    {
        var seen = Screen(Photos);
        Assert.That(GateThatSaw(seen).StillOpen(seen, Screen([.. Photos, Text("Shared with Mum", 300, 700)]), arrivedOnly: false), Is.Null);
    }

    [TestCase("Send", true)]
    [TestCase("Add to basket", true)]
    [TestCase("Pay $20.00", true)]
    [TestCase("Save & close", true)]
    [TestCase("Place order", true)]
    [TestCase("Remove", true)]
    [TestCase("Next", false)]
    [TestCase("Address", false)]
    [TestCase("Settings", false)]
    [TestCase("Bookmarks", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void ButtonsThatSettleSomethingAreKnownByTheirOwnWords(string? name, bool settles) =>
        Assert.That(DialogConsequencePolicy.SaysItCommits(name), Is.EqualTo(settles));

    [TestCase("Add to basket", true)]
    [TestCase("Save", true)]
    [TestCase("Create folder", true)]
    [TestCase("Next", true)]
    [TestCase("Send", false)]
    [TestCase("Pay $20.00", false)]
    [TestCase("Save and send", false)]
    [TestCase("Delete", false)]
    [TestCase("Book now", false)]
    [TestCase("Confirm", false)]
    [TestCase("Cancel subscription", false)]
    public void WhatCanBeTakenBackIsKnownByItsOwnWords(string name, bool canBe) =>
        Assert.That(DialogConsequencePolicy.CanBeTakenBack(name), Is.EqualTo(canBe));
}
