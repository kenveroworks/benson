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

    [Test]
    public void AQuestionInOrdinaryTextIsNone()
    {
        var seen = Screen(Photos);
        Assert.That(GateThatSaw(seen).StillOpen(seen, Screen([.. Photos, Text("Why is the sky blue?", 300, 300)]), arrivedOnly: false), Is.Null);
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
