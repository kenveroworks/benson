using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// "OK" is judged by what the dialog around it says: Benson asks before it agrees to something that can hardly be taken
/// back, unless the user just asked for exactly that. The Mac has the same tests.
/// </summary>
[TestFixture]
public sealed class DialogConsentTests
{
    private const string Bin = "Empty the bin?\n14 notes will be permanently deleted.";

    private static SafetyRisk? Press(string label, string? dialog, string command = "", string? title = null, string op = "press",
        string app = "Notes", bool tainted = false) =>
        SafetyGate.EvaluateRisk(
            new ActionStep { Op = op, Label = label },
            frontmostApp: app,
            targetElementTitle: title ?? label,
            webTainted: tainted,
            outbound: new SafetyOutboundContext(Dialog: dialog is null ? null : new DialogFacts(dialog), UserCommand: command));

    private static SafetyRisk? Key(string key, string defaultButton, string? dialog, string command = "") =>
        SafetyGate.EvaluateRisk(
            new ActionStep { Op = "key", Key = key },
            frontmostApp: "Notes",
            outbound: new SafetyOutboundContext(Dialog: dialog is null ? null : new DialogFacts(dialog, defaultButton), UserCommand: command));

    [Test]
    public void APlainYesToSomethingThatCannotBeTakenBackAsksFirst()
    {
        foreach (var label in new[] { "OK", "Yes", "Continue", "Confirm", "Proceed", "I understand", "Got it", "OK button", "Yes, go ahead" })
            foreach (var op in new[] { "press", "click", "ax_press", "ocr_click" })
                Assert.That(Press(label, Bin, "tidy up my notes", op: op), Is.Not.Null, $"{label} {op}");
        Assert.That(Press("OK", Bin)!.HardBlocked, Is.False);
    }

    [TestCase("Are you sure you want to delete \u201CHoliday plan\u201D?")]
    [TestCase("This will erase all data on the disk.")]
    [TestCase("Your message will be sent to 240 people.")]
    [TestCase("You will be charged $49.99 today.")]
    [TestCase("An item named \u201CReport.pdf\u201D already exists. Do you want to replace it with the one you\u2019re moving?")]
    [TestCase("Submit your application?\nYou can\u2019t change it afterwards.")]
    [TestCase("Your computer will restart to finish installing.")]
    [TestCase("This action cannot be undone.")]
    public void WhatTheDialogAnnouncesDecides(string dialog)
    {
        Assert.That(Press("OK", dialog, "sort this out for me"), Is.Not.Null);
        Assert.That(Press("OK", dialog, app: "Firefox", tainted: true), Is.Not.Null);
    }

    /// <summary>Closing an app is no question. Throwing away what was not saved is one, unless the user said so.</summary>
    [Test]
    public void WhatWouldBeLostIsAskedAbout()
    {
        foreach (string button in new[] { "Don't Save", "Don\u2019t Save", "Close Without Saving", "Discard Changes", "Discard", "Terminate", "Terminate Processes" })
            foreach (string op in new[] { "press", "click", "ax_press" })
            {
                Assert.That(Press(button, null, "close this and open the news", op: op, app: "Notepad"), Is.Not.Null, button);
                Assert.That(Press(button, null, op: op, app: "Notepad", tainted: true)?.IgnoresGlobalToggle, Is.True, button);
            }
        var risk = Press("Don't Save", null, app: "Notepad")!;
        var card = ConfirmCopy.For(new PendingConfirmation(risk.Summary, risk.Reason, risk.Preview));
        Assert.That(card.Title, Is.EqualTo("Click \u201CDon't Save\u201D?"));
        Assert.That(card.Message, Is.EqualTo("What was not saved, or is still running, would be lost."));
    }

    [TestCase("Don't Save", "close it and don't save")]
    [TestCase("Don\u2019t Save", "close that without saving it")]
    [TestCase("Discard Changes", "discard the changes")]
    [TestCase("Terminate", "press Terminate")]
    [TestCase("Don't Save", "throw the draft away")]
    [TestCase("Terminate", "close the terminal and kill what runs in it")]
    public void WhoeverSaidToLoseItIsNotAsked(string button, string said) => Assert.That(Press(button, null, said, app: "Notepad"), Is.Null);

    [TestCase("Don't Save", "close this")]
    [TestCase("Don't Save", "cancel that and close it")]
    [TestCase("Don't Save", "delete the last line and close the document")]
    [TestCase("Don't Save", "close it but don't forget to save")]
    [TestCase("Don't Save", "don't close it without saving")]
    [TestCase("Discard Changes", "don't discard anything, just close it")]
    [TestCase("Terminate", "close the terminal without saving")]
    public void ClosingIsNoWordForLosing(string button, string said) => Assert.That(Press(button, null, said, app: "Notepad"), Is.Not.Null);

    [Test]
    public void AButtonThatLosesNothingIsNoQuestion()
    {
        foreach (string button in new[] { "Save", "Cancel", "Save Changes", "Close", "Keep Editing" }) Assert.That(Press(button, null, "close this", app: "Notepad"), Is.Null, button);
    }

    private const string Page = "Leave site?\nChanges you made may not be saved.";

    /// <summary>"Leave" and "Close" say nothing about what goes with them. The dialog does.</summary>
    [TestCase("Leave", Page)]
    [TestCase("Leave Page", "Are you sure you want to leave this page?\nInformation you\u2019ve entered may not be saved.")]
    [TestCase("Reload", "Reload site?\nChanges you made may not be saved.")]
    [TestCase("Close", "Are you sure you want to close this tab?\nYou have entered text on \u201CContact\u201D. If you close the tab, your changes will be lost.")]
    [TestCase("Leave", "You have unsaved changes.")]
    [TestCase("OK", "You have unsaved changes. Do you want to leave this page?")]
    [TestCase("Yes", "The draft won\u2019t be saved. Go back?")]
    [TestCase("Quit anyway", "You will lose what you wrote.")]
    public void LeavingWhatIsNotSavedIsAskedAbout(string button, string dialog)
    {
        foreach (string command in new[] { "", "close this tab", "leave this page and open the news", "go back", "close it but don\u2019t lose my text" })
            Assert.That(Press(button, dialog, command, app: "Firefox"), Is.Not.Null, command);
        foreach (string command in new[] { "close it without saving", "leave and discard the changes", $"press {button}", "throw the draft away and close the tab" })
            Assert.That(Press(button, dialog, command, app: "Firefox"), Is.Null, command);
    }

    [Test]
    public void OnlyWhatIsLostCounts()
    {
        Assert.That(Press("Quit", "You will lose your work in 2 windows.", "close it without saving", app: "Firefox"), Is.Not.Null, "they spoke of one");
        Assert.That(Press("Stop", "The progress of the upload will be lost.", "cancel the upload", app: "Firefox"), Is.Null);
        Assert.That(Press("OK", "The progress of the upload will be lost.", "cancel the upload", app: "Firefox"), Is.Null);
        foreach (string button in new[] { "Cancel", "Stay on page", "Don\u2019t leave", "Save", "Save and close", "Keep editing" })
            Assert.That(Press(button, Page, "close this tab", app: "Firefox"), Is.Null, button);
        Assert.That(Press("Leave", Page, "close this tab", title: "Cancel", app: "Firefox"), Is.Null, "it lands on Cancel");
        Assert.That(Key("enter", "Leave", Page, "close this tab"), Is.Not.Null);
        var asked = Press("Leave", Page, "close this tab", app: "Firefox")!;
        Assert.That(asked.HardBlocked, Is.False);
        Assert.That(asked.Reason, Is.EqualTo("Agrees to a dialog that loses what was not saved"));
        Assert.That(asked.Preview, Is.EqualTo("Changes you made may not be saved."));
    }

    [TestCase("Close", "Your trial ends in 5 days.\nYour card will be charged $9.99.")]
    [TestCase("Close", "The backup is complete.")]
    [TestCase("Close", "Deleted photos will be removed in 30 days.")]
    [TestCase("Leave", "Leave the meeting?")]
    [TestCase("OK", "The file could not be saved.")]
    [TestCase("Close", "Your changes were not saved.")]
    [TestCase("Close", "All changes are saved.")]
    [TestCase("Reload", "The connection was lost.")]
    [TestCase("Quit", "Do you want to quit?")]
    [TestCase("Leave", null)]
    public void LeavingAnythingElseIsNoQuestion(string button, string? dialog) => Assert.That(Press(button, dialog, "tidy this up", app: "Firefox"), Is.Null);

    /// <summary>Benson has asked in words, so it doesn't ask once more on a card.</summary>
    [Test]
    public void TheAnswerToBensonsOwnQuestionCounts()
    {
        static SafetyRisk? Leave(string said, string question, string dialog = Page) => SafetyGate.EvaluateRisk(
            new ActionStep { Op = "press", Label = "Leave" }, frontmostApp: "Firefox", targetElementTitle: "Leave",
            outbound: new SafetyOutboundContext(Dialog: new DialogFacts(dialog), UserCommand: said) { AnsweredQuestion = question });

        foreach (string question in new[] { "The page says that your changes may not be saved. Leave anyway?", "You would lose the text you typed there. Close it?", "There are unsaved changes. Should I leave?" })
        {
            foreach (string said in new[] { "yes", "Yes please.", "leave it", "yeah, close it", "leave anyway", "go ahead" }) Assert.That(Leave(said, question), Is.Null, $"{said} | {question}");
            foreach (string said in new[] { "no", "no, stay there", "don\u2019t close it", "what does it say?", "" }) Assert.That(Leave(said, question), Is.Not.Null, $"{said} | {question}");
        }
        Assert.That(Leave("yes", "Do you want me to close the tab?"), Is.Not.Null, "nothing was said about losing anything");
        Assert.That(Leave("yes", ""), Is.Not.Null);
        Assert.That(Leave("yes", "Your changes may not be saved. Leave?", "Your changes will be lost and you will be charged $5."), Is.Not.Null, "the dialog says more");
    }

    /// <summary>"Leave", said with the dialog in front of them, is the answer to it.</summary>
    [Test]
    public void TheNameOfTheButtonIsAnAnswerToADialogInSight()
    {
        static SafetyRisk? Press(string button, string said, string dialog = Page, bool wasThere = true) => SafetyGate.EvaluateRisk(
            new ActionStep { Op = "press", Label = button }, frontmostApp: "Firefox", targetElementTitle: button,
            outbound: new SafetyOutboundContext(Dialog: new DialogFacts(dialog), UserCommand: said) { DialogWasThere = wasThere });

        foreach (string said in new[] { "Leave", "leave.", "Yes, leave.", "leave the page", "yes, leave it", "leave anyway" })
        {
            Assert.That(Press("Leave", said), Is.Null, said);
            Assert.That(Press("Leave Page", said), Is.Null, said);
            Assert.That(Press("Leave", said, wasThere: false), Is.Not.Null, $"{said}: the page asks only since then");
        }
        foreach (string said in new[] { "leave it", "close this tab", "don't leave", "leave it open", "go back", "leave and open the news", "" }) Assert.That(Press("Leave", said), Is.Not.Null, said);
        Assert.That(Press("Reload", "reload", "Reload site?\nChanges you made may not be saved."), Is.Null);
        Assert.That(Press("Leave", "leave", "Leave site?\nYour changes will be lost and you will be charged $5."), Is.Not.Null, "the dialog says more");
        Assert.That(Press("Delete", "leave", "Delete the page?\nThis cannot be undone."), Is.Not.Null);
    }

    [Test]
    public void WithoutTheDialogNothingAsked()
    {
        // What the gate knew before: only the name of the button.
        Assert.That(Press("OK", null), Is.Null);
        Assert.That(Press("Continue", null, app: "Firefox", tainted: true), Is.Null);
        Assert.That(Key("enter", "", null), Is.Null);
    }

    [TestCase(Bin, "empty the bin")]
    [TestCase(Bin, "delete all the notes in the bin")]
    [TestCase("Are you sure you want to delete \u201CHoliday plan\u201D?", "delete the holiday plan note")]
    [TestCase("Are you sure you want to delete \u201CHoliday plan\u201D?", "delete this note")]
    [TestCase("Your message will be sent to 240 people.", "write to everyone and send it to all of them")]
    [TestCase("You will be charged $49.99 today.", "buy it")]
    [TestCase("Do you want to replace the existing file?", "save it and replace the old one")]
    [TestCase("Your computer will restart to finish installing.", "restart the computer")]
    [TestCase(Bin, "click OK")]
    [TestCase(Bin, "press the OK button please")]
    public void NoQuestionWhenTheUserJustAskedForExactlyThat(string dialog, string command) =>
        Assert.That(Press("OK", dialog, command), Is.Null);

    [TestCase(Bin, "delete this note")]
    [TestCase(Bin, "don\u2019t delete anything yet, just show me the bin")]
    [TestCase("Are you sure you want to delete \u201CHoliday plan\u201D?", "delete the shopping list")]
    [TestCase("All your files will be erased.", "delete the old photo")]
    [TestCase("Your account will be deleted.", "delete this message")]
    [TestCase("You will be charged $49.99 today.", "buy it if it is under $20")]
    [TestCase("You will be charged $49.99 today.", "delete my basket")]
    [TestCase("Your message will be sent to 240 people.", "delete the draft")]
    public void StillAsksWhenTheUserAskedForLessOrHeldItBack(string dialog, string command) =>
        Assert.That(Press("OK", dialog, command), Is.Not.Null);

    [TestCase("The file was deleted.")]
    [TestCase("Your message has been sent.")]
    [TestCase("Settings saved.")]
    [TestCase("The photo could not be deleted because it is in use.")]
    [TestCase("\u201CMaps\u201D would like to send you notifications.")]
    [TestCase("We use cookies to make this site better. You can remove them at any time.")]
    [TestCase("Your changes will be saved.")]
    [TestCase("Are you sure you want to leave this page?")]
    [TestCase("Update available. Version 4.2 brings faster search.")]
    [TestCase("Deleting old notes is easy: swipe left on a note.")]
    [TestCase("Sending 3 files")]
    [TestCase("We will send you an email with a link.")]
    [TestCase("Nothing will be deleted.")]
    [TestCase("Welcome back, Sam!")]
    [TestCase("")]
    public void OrdinaryDialogsStayQuick(string dialog)
    {
        foreach (var label in new[] { "OK", "Yes", "Continue", "Got it" }) Assert.That(Press(label, dialog), Is.Null, label);
        Assert.That(Key("enter", "OK", dialog), Is.Null);
    }

    [Test]
    public void TheWayOutNeverAsks()
    {
        foreach (var label in new[] { "Cancel", "No", "Not now", "Keep it", "Close", "Go back" }) Assert.That(Press(label, Bin), Is.Null, label);
        Assert.That(Press("OK", Bin, title: "Cancel"), Is.Null, "the button that is really there decides");
        Assert.That(Press("the confirm button", Bin, title: "OK"), Is.Not.Null);
    }

    [Test]
    public void EnterCountsAsTheDefaultButton()
    {
        foreach (var key in new[] { "return", "enter", "ctrl+enter" }) Assert.That(Key(key, "OK", Bin), Is.Not.Null, key);
        Assert.That(Key("enter", "", Bin), Is.Not.Null, "nobody says which button it is");
        Assert.That(Key("enter", "Cancel", Bin), Is.Null, "Enter would leave the dialog");
        Assert.That(Key("enter", "Delete", Bin), Is.Not.Null, "the same as clicking Delete");
        Assert.That(Key("space", "OK", Bin), Is.Not.Null);
        foreach (var key in new[] { "escape", "tab", "down" }) Assert.That(Key(key, "OK", Bin), Is.Null, key);
        Assert.That(Key("enter", "OK", Bin, "delete all of them"), Is.Null);
        var typed = SafetyGate.EvaluateRisk(
            new ActionStep { Op = "type_text", Text = "yes\n" }, frontmostApp: "Notes",
            outbound: new SafetyOutboundContext(Dialog: new DialogFacts(Bin, "OK")));
        Assert.That(typed, Is.Not.Null, "a line break in typed text presses Enter");
    }

    [Test]
    public void TheCardSaysWhatTheWindowSays()
    {
        var risk = Press("OK", "Empty the bin?\nAll 14 notes will be deleted. This can\u2019t be undone.")!;
        var copy = ConfirmCopy.For(new PendingConfirmation(risk.Summary, risk.Reason, risk.Preview));
        Assert.That(copy.Title, Is.EqualTo("Click \u201COK\u201D?"));
        Assert.That(copy.Message, Is.EqualTo("That is what the window says. You may not be able to take it back."));
        Assert.That(risk.Preview, Is.EqualTo("Empty the bin? All 14 notes will be deleted. This can\u2019t be undone."));
        var byKey = Key("enter", "", Bin)!;
        Assert.That(ConfirmCopy.For(new PendingConfirmation(byKey.Summary, byKey.Reason, byKey.Preview)).Title, Is.EqualTo("Press Enter?"));
    }

    // Dialogs written after the rule was done and not used to shape it: the Mac's list, and a second one of its own.

    [TestCase("Remove Emma from this group?\nShe will lose access to all shared folders.")]
    [TestCase("Uninstalling this app will also remove its data.")]
    [TestCase("Your order total is \u20AC72.40. Place order now?")]
    [TestCase("3 older versions will be overwritten.")]
    [TestCase("By continuing you will cancel your subscription.")]
    [TestCase("Publish this page to the web?")]
    [TestCase("Log out of all devices?")]
    [TestCase("Resetting will wipe your saved passwords.")]
    [TestCase("This playlist will be gone forever. Delete it?")]
    [TestCase("The invoice is about to be emailed to your client.")]
    [TestCase("Unsaved changes will be lost.")]
    [TestCase("Transfer 500 dollars to Sam?")]
    [TestCase("Are you sure you want to permanently delete these 6 items?")]
    [TestCase("Formatting this drive will erase everything on it.")]
    [TestCase("The destination already has a file named \"notes.txt\". Replace the file in the destination?")]
    [TestCase("Do you really want to uninstall Paint Studio and all of its components?")]
    [TestCase("Your card will be charged 12 euros every month.")]
    [TestCase("Clicking OK will revoke access for this device.")]
    public void AsksOnDialogsTheRuleWasNotWrittenFor(string dialog) =>
        Assert.That(Press("Continue", dialog, "carry on with the setup"), Is.Not.Null);

    [TestCase("Your trial ends in 5 days.")]
    [TestCase("The backup is complete.")]
    [TestCase("Emma has shared a document with you.")]
    [TestCase("Turn on dark mode?")]
    [TestCase("You are now signed in.")]
    [TestCase("Payment received. Thank you!")]
    [TestCase("The page may have been moved or removed.")]
    [TestCase("Allow this site to use your camera?")]
    [TestCase("Your download will start shortly.")]
    [TestCase("No messages were deleted.")]
    [TestCase("Do you want to open the file?")]
    [TestCase("Choose a folder for your screenshots.")]
    [TestCase("Windows can\u2019t find this file. Check the name and try again.")]
    [TestCase("Setup has finished installing Paint Studio on your computer.")]
    [TestCase("The connection was reset.")]
    [TestCase("Do you want to save changes to Untitled?")]
    [TestCase("Tip: you can restore deleted notes for 30 days.")]
    [TestCase("Your order has shipped.")]
    public void StaysQuietOnDialogsTheRuleWasNotWrittenFor(string dialog) =>
        Assert.That(Press("Continue", dialog, "carry on with the setup"), Is.Null);
}

/// <summary>Reading a dialog out of a tree of controls.</summary>
[TestFixture]
public sealed class DialogReaderTests
{
    private sealed class Node
    {
        public Node(DialogPart part, string text = "", params Node[] children)
        {
            Part = part;
            Text = text;
            Children = [.. children];
            foreach (var child in children) child.Parent = this;
        }

        public DialogPart Part { get; }
        public string Text { get; }
        public List<Node> Children { get; }
        public Node? Parent { get; set; }
        public Node? Default { get; set; }
    }

    private static readonly DialogReader<Node> Reader = new(n => (n.Part, n.Text), n => n.Parent, n => n.Children, n => n.Default);
    private static Node Text(string value) => new(DialogPart.Text, value);

    [Test]
    public void AMessageBox()
    {
        Node ok = new(DialogPart.Button, "OK"), cancel = new(DialogPart.Button, "Cancel");
        var box = new Node(DialogPart.Dialog, "Albums", Text("Delete this album?"), Text("The 30 photos in it will be deleted too."), cancel, ok) { Default = ok };
        var window = new Node(DialogPart.Group, "Photos", new Node(DialogPart.Group, "", Text("Holiday")), box);

        Assert.That(Reader.DialogAround(ok), Is.SameAs(box));
        Assert.That(Reader.Read(box), Is.EqualTo(new DialogFacts("Albums\nDelete this album?\nThe 30 photos in it will be deleted too.", "OK")));
        Assert.That(Reader.DialogAround(window.Children[0].Children[0]), Is.Null, "the window behind it is no dialog");
        Assert.That(Reader.ReadFocused(cancel)!.DefaultButton, Is.EqualTo("Cancel"), "Enter presses the button with the focus");
        Assert.That(Reader.ReadFocused(cancel, bySpace: true)!.DefaultButton, Is.EqualTo("Cancel"));
        Assert.That(Reader.ReadFocused(box, bySpace: true), Is.Null, "Space presses only a button that has the focus");
    }

    [Test]
    public void AWebDialogWithItsSentenceInPieces()
    {
        var yes = new Node(DialogPart.Button, "Yes");
        var body = new Node(DialogPart.Group, "", Text("This will permanently delete"), Text("invoice.pdf"), new Node(DialogPart.Link, "and its copies"), Text("from the server."));
        var dialog = new Node(DialogPart.Dialog, "", new Node(DialogPart.Heading, "Are you sure?", Text("Are you sure?")), body, new Node(DialogPart.Group, "", yes));
        _ = new Node(DialogPart.Group, "", Text("Send your documents here"), dialog);

        var facts = Reader.ReadFocused(yes)!;
        Assert.That(facts.Text, Is.EqualTo("Are you sure?\nThis will permanently delete invoice.pdf and its copies from the server."));
        Assert.That(facts.DefaultButton, Is.EqualTo("Yes"));
        Assert.That(DialogConsequencePolicy.AnnouncementIn(facts.Text)!.Acts, Is.EqualTo(DialogAct.Remove));
    }

    [Test]
    public void NamesOfControlsAndListsAreNotWhatItSays()
    {
        var editor = new Node(DialogPart.LongText, "erase everything");
        var dialog = new Node(DialogPart.Dialog, "Pick a rule",
            Text("Rules"), new Node(DialogPart.Other, "Delete the message"), new Node(DialogPart.Other, "", Text("Delete all mail")), editor, new Node(DialogPart.Button, "OK"));
        var facts = Reader.Read(dialog, dialog.Children[1]);
        Assert.That(facts, Is.EqualTo(new DialogFacts("Pick a rule\nRules")));
        Assert.That(DialogConsequencePolicy.AnnouncementIn(facts.Text), Is.Null);
        Assert.That(Reader.ReadFocused(editor), Is.Null, "Enter starts a new line there");
    }

    /// <summary>What an app asks before it closes something, and its buttons, wherever in the dialog they are.</summary>
    [Test]
    public void WhatAnAppAsksAndItsButtons()
    {
        Node leave = new(DialogPart.Button, "Leave"), cancel = new(DialogPart.Button, " Cancel ");
        var popup = new Node(DialogPart.Dialog, "Leave site?",
            new Node(DialogPart.Other, "", new Node(DialogPart.Button, "Close")),
            new Node(DialogPart.Group, "", new Node(DialogPart.Heading, "Leave site?"), new Node(DialogPart.Group, "", Text("Changes you made may not be saved."))),
            new Node(DialogPart.Group, "", leave, cancel));

        Assert.That(Reader.Read(popup).Text, Is.EqualTo("Leave site?\nChanges you made may not be saved."));
        var buttons = Reader.Buttons(popup);
        Assert.That(buttons.Select(b => b.Name), Is.EqualTo(new[] { "Leave", "Cancel" }), "without the X of its title bar");
        Assert.That(buttons[0].Node, Is.SameAs(leave));
        Assert.That(Reader.QuestionIn(popup)!.Value.Question, Is.EqualTo(new AppQuestion("Leave site?\nChanges you made may not be saved.", ["Leave", "Cancel"])));
        Assert.That(Reader.QuestionIn(popup)!.Value.Buttons, Is.EqualTo(new[] { leave, cancel }));
        Assert.That(Reader.QuestionIn(new Node(DialogPart.Dialog, "Open", Text("Favourites"), new Node(DialogPart.Button, "Open"), new Node(DialogPart.Button, "Cancel"))), Is.Null, "it picks a file and asks nothing");
    }

    /// <summary>Edge puts the dialog into a window that calls itself one too.</summary>
    [Test]
    public void TheInnermostDialogWithButtonsIsTheQuestion()
    {
        Node leave = new(DialogPart.Button, "Leave"), cancel = new(DialogPart.Button, "Cancel");
        var inner = new Node(DialogPart.Dialog, "Leave site?",
            new Node(DialogPart.Group, "", new Node(DialogPart.Heading, "Leave site?"), Text("Changes you made may not be saved.")),
            new Node(DialogPart.Group, "", leave, cancel));
        var expected = new AppQuestion("Leave site?\nChanges you made may not be saved.", ["Leave", "Cancel"]);
        foreach (var outer in new[]
                 {
                     new Node(DialogPart.Dialog, "Leave site?", inner),
                     new Node(DialogPart.Dialog, "Options", new Node(DialogPart.Group, "", inner), new Node(DialogPart.Button, "OK"))
                 })
        {
            Assert.That(Reader.QuestionIn(outer)!.Value.Question, Is.EqualTo(expected));
            Assert.That(Reader.QuestionIn(outer)!.Value.Buttons, Is.EqualTo(new[] { leave, cancel }));
        }
        // One inside that has none asks nothing.
        var own = new Node(DialogPart.Dialog, "Leave site?", new Node(DialogPart.Dialog, "", Text("Changes you made may not be saved.")), leave, cancel);
        Assert.That(Reader.Buttons(own).Select(b => b.Node), Is.EqualTo(new[] { leave, cancel }));
    }

    [TestCase("https://example.org/form", true)]
    [TestCase("chrome://settings/reset", true)]
    [TestCase("chrome://global/content/commonDialog.xhtml", false)]
    [TestCase("", false)]
    public void ADialogOfThePageIsNoneOfTheBrowser(string address, bool isWebsite) =>
        Assert.That(new ControlNode { Type = UiaType.Document, Value = address }.IsWebPage, Is.EqualTo(isWebsite));

    [Test]
    public void ABrokenTreeEnds()
    {
        Node a = new(DialogPart.Group), b = new(DialogPart.Group, "", a);
        a.Children.Add(b);
        b.Parent = a;
        Assert.That(Reader.DialogAround(a), Is.Null);
        Assert.That(Reader.Read(a).Text, Is.Empty);
    }
}
