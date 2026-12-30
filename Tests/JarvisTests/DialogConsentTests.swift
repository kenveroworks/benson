import Foundation
import XCTest
@testable import JarvisCore

/// "OK" is judged by what the dialog around it says: Benson asks before it agrees to something that can hardly be
/// taken back, unless the user just asked for exactly that.
final class DialogConsentTests: XCTestCase {

    private func press(_ label: String, in dialog: String?, command: String = "", title: String? = nil, op: String = "press",
                       app: String = "Notes", tainted: Bool = false) -> SafetyRisk? {
        SafetyGate.evaluateRisk(
            for: ActionStep(op: op, label: label),
            frontmostApp: app,
            targetElementTitle: title ?? label,
            webTainted: tainted,
            outbound: SafetyOutboundContext(dialog: dialog.map { DialogFacts(text: $0) }, userCommand: command)
        )
    }

    private func key(_ key: String, defaultButton: String, in dialog: String?, command: String = "") -> SafetyRisk? {
        SafetyGate.evaluateRisk(
            for: ActionStep(op: "key", key: key),
            frontmostApp: "Notes",
            outbound: SafetyOutboundContext(dialog: dialog.map { DialogFacts(text: $0, defaultButton: defaultButton) }, userCommand: command)
        )
    }

    private let bin = "Empty the bin?\n14 notes will be permanently deleted."

    func testAPlainYesToSomethingThatCannotBeTakenBackAsksFirst() throws {
        for label in ["OK", "Yes", "Continue", "Confirm", "Proceed", "I understand", "Got it", "OK button", "Yes, go ahead"] {
            for op in ["press", "click", "ax_press", "ocr_click"] {
                XCTAssertNotNil(press(label, in: bin, command: "tidy up my notes", op: op), "\(label) \(op)")
            }
        }
        for dialog in [
            "Are you sure you want to delete “Holiday plan”?",
            "This will erase all data on the disk.",
            "Your message will be sent to 240 people.",
            "You will be charged $49.99 today.",
            "An item named “Report.pdf” already exists. Do you want to replace it with the one you’re moving?",
            "Submit your application?\nYou can’t change it afterwards.",
            "Your computer will restart to finish installing.",
            "This action cannot be undone.",
        ] {
            XCTAssertNotNil(press("OK", in: dialog, command: "sort this out for me"), dialog)
            XCTAssertNotNil(press("OK", in: dialog, command: "", app: "Safari", tainted: true), dialog)
        }
        let asked = try XCTUnwrap(press("OK", in: bin))
        XCTAssertFalse(asked.canAlwaysAllow)
        XCTAssertFalse(asked.hardBlocked)
    }

    /// Closing an app is no question. Throwing away what was not saved is one, unless the user said so.
    func testWhatWouldBeLostIsAskedAbout() throws {
        for button in ["Don't Save", "Don\u{2019}t Save", "Close Without Saving", "Discard Changes", "Discard", "Terminate", "Terminate Processes"] {
            for op in ["press", "click", "ax_press"] {
                XCTAssertNotNil(press(button, in: nil, command: "close this and open the news", op: op, app: "TextEdit"), button)
                XCTAssertNotNil(press(button, in: nil, command: "", op: op, app: "TextEdit", tainted: true), button)
            }
        }
        XCTAssertFalse(try XCTUnwrap(press("Don't Save", in: nil, app: "TextEdit")).canAlwaysAllow)
        for (button, said) in [("Don't Save", "close it and don't save"), ("Don\u{2019}t Save", "close that without saving it"), ("Discard Changes", "discard the changes"), ("Terminate", "press Terminate"),
                               ("Don't Save", "throw the draft away"), ("Terminate", "close the terminal and kill what runs in it")] {
            XCTAssertNil(press(button, in: nil, command: said, app: "TextEdit"), said)
        }
        for (button, said) in [("Don't Save", "close this"), ("Don't Save", "cancel that and close it"), ("Don't Save", "delete the last line and close the document"), ("Don't Save", "close it but don't forget to save"),
                               ("Don't Save", "don't close it without saving"), ("Discard Changes", "don't discard anything, just close it"), ("Terminate", "close the terminal without saving")] {
            XCTAssertNotNil(press(button, in: nil, command: said, app: "TextEdit"), said)
        }
        for button in ["Save", "Cancel", "Save Changes", "Close", "Keep Editing"] { XCTAssertNil(press(button, in: nil, command: "close this", app: "TextEdit"), button) }
    }

    /// "Leave" and "Close" say nothing about what goes with them. The dialog does.
    func testLeavingWhatIsNotSavedIsAskedAbout() throws {
        let page = "Leave site?\nChanges you made may not be saved."
        for (button, dialog) in [
            ("Leave", page), ("Leave Page", "Are you sure you want to leave this page?\nInformation you’ve entered may not be saved."), ("Reload", "Reload site?\nChanges you made may not be saved."),
            ("Close", "Are you sure you want to close this tab?\nYou have entered text on “Contact”. If you close the tab, your changes will be lost."),
            ("Leave", "You have unsaved changes."), ("OK", "You have unsaved changes. Do you want to leave this page?"), ("Yes", "The draft won’t be saved. Go back?"),
            ("Quit Anyway", "You will lose what you wrote."),
        ] {
            for command in ["", "close this tab", "leave this page and open the news", "go back", "close it but don’t lose my text"] {
                XCTAssertNotNil(press(button, in: dialog, command: command, app: "Safari"), "\(button) | \(command) | \(dialog)")
            }
            for command in ["close it without saving", "leave and discard the changes", "press \(button)", "throw the draft away and close the tab"] {
                XCTAssertNil(press(button, in: dialog, command: command, app: "Safari"), "\(button) | \(command) | \(dialog)")
            }
        }
        XCTAssertNotNil(press("Quit", in: "You will lose your work in 2 windows.", command: "close it without saving", app: "Safari"), "they spoke of one")
        XCTAssertNil(press("Stop", in: "The progress of the upload will be lost.", command: "cancel the upload", app: "Safari"))
        XCTAssertNil(press("OK", in: "The progress of the upload will be lost.", command: "cancel the upload", app: "Safari"))
        for button in ["Cancel", "Stay on Page", "Don’t Leave", "Save", "Save and Close", "Keep Editing"] { XCTAssertNil(press(button, in: page, command: "close this tab", app: "Safari"), button) }
        XCTAssertNil(press("Leave", in: page, command: "close this tab", title: "Cancel", app: "Safari"), "it lands on Cancel")
        XCTAssertNotNil(key("return", defaultButton: "Leave", in: page, command: "close this tab"))
        let asked = try XCTUnwrap(press("Leave", in: page, command: "close this tab", app: "Safari"))
        XCTAssertFalse(asked.canAlwaysAllow || asked.hardBlocked)
        XCTAssertEqual(asked.reason, "Agrees to a dialog that loses what was not saved")
        XCTAssertEqual(asked.preview, "Changes you made may not be saved.")
    }

    func testLeavingAnythingElseIsNoQuestion() {
        for (button, dialog) in [
            ("Close", "Your trial ends in 5 days.\nYour card will be charged $9.99."), ("Close", "The backup is complete."), ("Close", "Deleted photos will be removed in 30 days."),
            ("Leave", "Leave the meeting?"), ("OK", "The file could not be saved."), ("Close", "Your changes were not saved."), ("Close", "All changes are saved."), ("Reload", "The connection was lost."),
            ("Quit", "Do you want to quit?"),
        ] {
            XCTAssertNil(press(button, in: dialog, command: "tidy this up", app: "Safari"), "\(button) | \(dialog)")
        }
        XCTAssertNil(press("Leave", in: nil, command: "tidy this up", app: "Safari"))
    }

    /// Benson has asked in words, so it doesn't ask once more on a card.
    func testTheAnswerToBensonsOwnQuestionCounts() {
        func leave(_ said: String, after question: String, dialog: String = "Leave site?\nChanges you made may not be saved.") -> SafetyRisk? {
            var outbound = SafetyOutboundContext(dialog: DialogFacts(text: dialog), userCommand: said)
            outbound.answeredQuestion = question
            return SafetyGate.evaluateRisk(for: ActionStep(op: "press", label: "Leave"), frontmostApp: "Safari", targetElementTitle: "Leave", outbound: outbound)
        }
        for question in ["The page says that your changes may not be saved. Leave anyway?", "You would lose the text you typed there. Close it?", "There are unsaved changes. Should I leave?"] {
            for said in ["yes", "Yes please.", "leave it", "yeah, close it", "leave anyway", "go ahead"] { XCTAssertNil(leave(said, after: question), "\(said) | \(question)") }
            for said in ["no", "no, stay there", "don’t close it", "what does it say?", ""] { XCTAssertNotNil(leave(said, after: question), "\(said) | \(question)") }
        }
        XCTAssertNotNil(leave("yes", after: "Do you want me to close the tab?"), "nothing was said about losing anything")
        XCTAssertNotNil(leave("yes", after: ""))
        XCTAssertNotNil(leave("yes", after: "Your changes may not be saved. Leave?", dialog: "Your changes will be lost and you will be charged $5."), "the dialog says more")
    }

    /// "Leave", said with the dialog in front of them, is the answer to it.
    func testTheNameOfTheButtonIsAnAnswerToADialogInSight() {
        func press(_ button: String, _ said: String, in dialog: String = "Leave site?\nChanges you made may not be saved.", wasThere: Bool = true) -> SafetyRisk? {
            var outbound = SafetyOutboundContext(dialog: DialogFacts(text: dialog), userCommand: said)
            outbound.dialogWasThere = wasThere
            return SafetyGate.evaluateRisk(for: ActionStep(op: "press", label: button), frontmostApp: "Safari", targetElementTitle: button, outbound: outbound)
        }
        for said in ["Leave", "leave.", "Yes, leave.", "leave the page", "yes, leave it", "leave anyway"] {
            XCTAssertNil(press("Leave", said), said)
            XCTAssertNil(press("Leave Page", said), said)
            XCTAssertNotNil(press("Leave", said, wasThere: false), "\(said): the page asks only since then")
        }
        for said in ["leave it", "close this tab", "don't leave", "leave it open", "go back", "leave and open the news", ""] { XCTAssertNotNil(press("Leave", said), said) }
        XCTAssertNil(press("Reload", "reload", in: "Reload site?\nChanges you made may not be saved."))
        XCTAssertNotNil(press("Leave", "leave", in: "Leave site?\nYour changes will be lost and you will be charged $5."), "the dialog says more")
        XCTAssertNotNil(press("Delete", "leave", in: "Delete the page?\nThis cannot be undone."))
    }

    func testWithoutTheDialogNothingAsked() {
        // What the gate knew before: only the name of the button.
        XCTAssertNil(press("OK", in: nil))
        XCTAssertNil(press("Continue", in: nil, app: "Safari", tainted: true))
        XCTAssertNil(key("return", defaultButton: "", in: nil))
    }

    func testNoQuestionWhenTheUserJustAskedForExactlyThat() {
        for (dialog, command) in [
            (bin, "empty the bin"),
            (bin, "delete all the notes in the bin"),
            ("Are you sure you want to delete “Holiday plan”?", "delete the holiday plan note"),
            ("Are you sure you want to delete “Holiday plan”?", "delete this note"),
            ("Your message will be sent to 240 people.", "write to everyone and send it to all of them"),
            ("You will be charged $49.99 today.", "buy it"),
            ("Do you want to replace the existing file?", "save it and replace the old one"),
            ("Your computer will restart to finish installing.", "restart the computer"),
            (bin, "click OK"),
            (bin, "press the OK button please"),
        ] {
            XCTAssertNil(press("OK", in: dialog, command: command), "\(dialog) | \(command)")
        }
    }

    func testStillAsksWhenTheUserAskedForLessOrHeldItBack() {
        for (dialog, command) in [
            (bin, "delete this note"),
            (bin, "don’t delete anything yet, just show me the bin"),
            ("Are you sure you want to delete “Holiday plan”?", "delete the shopping list"),
            ("All your files will be erased.", "delete the old photo"),
            ("Your account will be deleted.", "delete this message"),
            ("You will be charged $49.99 today.", "buy it if it is under $20"),
            ("You will be charged $49.99 today.", "delete my basket"),
            ("Your message will be sent to 240 people.", "delete the draft"),
        ] {
            XCTAssertNotNil(press("OK", in: dialog, command: command), "\(dialog) | \(command)")
        }
    }

    func testOrdinaryDialogsStayQuick() {
        for dialog in [
            "The file was deleted.",
            "Your message has been sent.",
            "Settings saved.",
            "The photo could not be deleted because it is in use.",
            "“Maps” would like to send you notifications.",
            "We use cookies to make this site better. You can remove them at any time.",
            "Your changes will be saved.",
            "Are you sure you want to leave this page?",
            "Update available. Version 4.2 brings faster search.",
            "Deleting old notes is easy: swipe left on a note.",
            "Sending 3 files",
            "We will send you an email with a link.",
            "Nothing will be deleted.",
            "Welcome back, Sam!",
            "",
        ] {
            for label in ["OK", "Yes", "Continue", "Got it"] {
                XCTAssertNil(press(label, in: dialog), "\(label): \(dialog)")
            }
            XCTAssertNil(key("return", defaultButton: "OK", in: dialog), dialog)
        }
    }

    func testTheWayOutNeverAsks() {
        for label in ["Cancel", "No", "Not now", "Keep it", "Close", "Go back"] {
            XCTAssertNil(press(label, in: bin), label)
        }
        XCTAssertNil(press("OK", in: bin, title: "Cancel"), "the button that is really there decides")
        XCTAssertNotNil(press("the confirm button", in: bin, title: "OK"))
    }

    func testReturnCountsAsTheDefaultButton() {
        for combo in ["return", "enter", "cmd+return"] {
            XCTAssertNotNil(key(combo, defaultButton: "OK", in: bin), combo)
        }
        XCTAssertNotNil(key("return", defaultButton: "", in: bin), "nobody says which button it is")
        XCTAssertNil(key("return", defaultButton: "Cancel", in: bin), "Return would leave the dialog")
        XCTAssertNotNil(key("return", defaultButton: "Delete", in: bin), "the same as clicking Delete")
        XCTAssertNotNil(key("space", defaultButton: "OK", in: bin))
        for other in ["escape", "tab", "shift+return", "down"] {
            XCTAssertNil(key(other, defaultButton: "OK", in: bin), other)
        }
        XCTAssertNil(key("return", defaultButton: "OK", in: bin, command: "delete all of them"))
        let typed = SafetyGate.evaluateRisk(
            for: ActionStep(op: "type_text", text: "yes\n"), frontmostApp: "Notes",
            outbound: SafetyOutboundContext(dialog: DialogFacts(text: bin, defaultButton: "OK"))
        )
        XCTAssertNotNil(typed, "a line break in typed text presses Return")
    }

    func testTheCardSaysWhatTheWindowSays() throws {
        let asked = try XCTUnwrap(press("OK", in: "Empty the bin?\nAll 14 notes will be deleted. This can’t be undone."))
        let copy = ConfirmCopy(summary: asked.summary, reason: asked.reason, preview: asked.preview)
        XCTAssertEqual(copy.title, "Click “OK”?")
        XCTAssertEqual(copy.message, "That is what the window says. You may not be able to take it back.")
        XCTAssertEqual(asked.preview, "Empty the bin? All 14 notes will be deleted. This can’t be undone.")
        let byKey = try XCTUnwrap(key("return", defaultButton: "", in: bin))
        XCTAssertEqual(ConfirmCopy(summary: byKey.summary, reason: byKey.reason, preview: byKey.preview).title, "Press Return?")
    }

    /// Dialogs and commands written after the rule was done and not used to shape it.
    func testDialogsTheRuleWasNotWrittenFor() {
        for dialog in [
            "Remove Emma from this group?\nShe will lose access to all shared folders.",
            "Uninstalling this app will also remove its data.",
            "Your order total is €72.40. Place order now?",
            "3 older versions will be overwritten.",
            "By continuing you will cancel your subscription.",
            "Publish this page to the web?",
            "Log out of all devices?",
            "Resetting will wipe your saved passwords.",
            "This playlist will be gone forever. Delete it?",
            "The invoice is about to be emailed to your client.",
            "Unsaved changes will be lost.",
            "Transfer 500 dollars to Sam?",
        ] {
            XCTAssertNotNil(press("Continue", in: dialog, command: "carry on with the setup"), dialog)
        }
        for dialog in [
            "Your trial ends in 5 days.",
            "The backup is complete.",
            "Emma has shared a document with you.",
            "Turn on dark mode?",
            "You are now signed in.",
            "Payment received. Thank you!",
            "The page may have been moved or removed.",
            "Allow this site to use your camera?",
            "Your download will start shortly.",
            "No messages were deleted.",
            "Do you want to open the file?",
            "Choose a folder for your screenshots.",
        ] {
            XCTAssertNil(press("Continue", in: dialog, command: "carry on with the setup"), dialog)
        }
    }
}

/// Reading a dialog out of a tree of controls.
final class DialogReaderTests: XCTestCase {

    private final class Node {
        let traits: DialogReader<Node>.Traits
        var children: [Node]
        weak var parent: Node?
        var defaultButton: Node?

        init(_ role: String, subrole: String = "", title: String = "", value: String = "", modal: Bool = false, _ children: [Node] = []) {
            traits = .init(role: role, subrole: subrole, title: title, value: value, isModal: modal)
            self.children = children
            children.forEach { $0.parent = self }
        }
    }

    private let reader = DialogReader<Node>(
        traits: { $0.traits }, parent: { $0.parent }, children: { $0.children }, defaultButton: { $0.defaultButton }
    )
    private func text(_ value: String) -> Node { Node("AXStaticText", value: value) }

    func testAnAlertSheet() throws {
        let ok = Node("AXButton", title: "OK"), cancel = Node("AXButton", title: "Cancel")
        let sheet = Node("AXSheet", [text("Delete this album?"), text("The 30 photos in it will be deleted too."), cancel, ok])
        sheet.defaultButton = ok
        let window = Node("AXWindow", subrole: "AXStandardWindow", title: "Albums", [Node("AXGroup", [text("Holiday")]), sheet])
        let app = Node("AXApplication", [window])

        let facts = reader.read(try XCTUnwrap(reader.dialog(around: ok)))
        XCTAssertEqual(facts, DialogFacts(text: "Delete this album?\nThe 30 photos in it will be deleted too.", defaultButton: "OK"))
        XCTAssertNil(reader.dialog(around: window.children[0].children[0]), "the window behind it is no dialog")
        XCTAssertTrue(reader.frontDialog(focused: nil, window: window) === sheet, "the sheet has the keyboard even when the app names no focus")
        XCTAssertTrue(app.children[0] === window)
        XCTAssertNil(reader.frontDialog(focused: nil, window: Node("AXWindow", subrole: "AXStandardWindow", [text("Delete all?")])))
    }

    func testAWebDialogWithItsSentenceInPieces() throws {
        let yes = Node("AXButton", title: "Yes")
        let body = Node("AXGroup", [text("This will permanently delete"), text("invoice.pdf"), Node("AXLink", title: "and its copies"), text("from the server.")])
        let dialog = Node("AXGroup", subrole: "AXApplicationAlertDialog", [Node("AXHeading", title: "Are you sure?", [text("Are you sure?")]), body, Node("AXGroup", [yes])])
        let page = Node("AXWebArea", [text("Send your documents here"), dialog])
        XCTAssertTrue(page.children.last === dialog)

        let facts = reader.read(try XCTUnwrap(reader.dialog(around: yes)), focused: yes)
        XCTAssertEqual(facts.text, "Are you sure?\nThis will permanently delete invoice.pdf and its copies from the server.")
        XCTAssertEqual(facts.defaultButton, "Yes", "the focused button takes Return")
        XCTAssertEqual(DialogConsequencePolicy.announcement(in: facts.text)?.acts, [.remove])
    }

    func testNamesOfControlsAndListsAreNotWhatItSays() throws {
        let ok = Node("AXButton", title: "OK")
        let window = Node("AXWindow", subrole: "AXDialog", title: "Pick a rule", [
            text("Rules"), Node("AXCheckBox", title: "Delete the message"), Node("AXTable", [text("Delete all mail")]),
            Node("AXTextField", value: "erase everything"), ok
        ])
        let facts = reader.read(try XCTUnwrap(reader.dialog(around: ok)))
        XCTAssertEqual(facts.text, "Pick a rule\nRules")
        XCTAssertNil(DialogConsequencePolicy.announcement(in: facts.text))
        XCTAssertEqual(reader.read(window, focused: window.children[1]).defaultButton, "", "a checkbox is not what Return presses")
    }

    func testSpacePressesTheFocusedButton() {
        let ok = Node("AXButton", title: "OK"), cancel = Node("AXButton", title: "Cancel")
        let sheet = Node("AXSheet", [text("Erase the disk?"), cancel, ok])
        sheet.defaultButton = ok
        XCTAssertEqual(reader.read(sheet, focused: cancel).defaultButton, "OK")
        XCTAssertEqual(reader.read(sheet, focused: cancel, pressesFocused: true).defaultButton, "Cancel")
    }

    /// A browser asks in a window of its own, other apps on a sheet.
    func testWhatAnAppAsksAndItsButtons() throws {
        let leave = Node("AXButton", title: "Leave"), cancel = Node("AXButton", title: "Cancel")
        let popup = Node("AXWindow", subrole: "AXDialog", modal: true, [
            Node("AXButton", subrole: "AXCloseButton"), Node("AXGroup", [text("Leave site?"), Node("AXGroup", [text("Changes you made may not be saved.")])]), Node("AXGroup", [cancel, leave])
        ])
        let asked = try XCTUnwrap(reader.question(on: popup))
        XCTAssertTrue(asked === popup)
        XCTAssertEqual(reader.read(asked).text, "Leave site?\nChanges you made may not be saved.")
        XCTAssertEqual(reader.buttons(in: asked).map(\.name), ["Cancel", "Leave"])
        XCTAssertTrue(reader.buttons(in: asked).last?.node === leave)

        let sheet = Node("AXSheet", [text("Terminate the running processes?"), Node("AXButton", title: "Cancel"), Node("AXButton", title: "Terminate")])
        let window = Node("AXWindow", subrole: "AXStandardWindow", title: "Shell", [Node("AXButton", title: "New Tab"), sheet])
        XCTAssertTrue(reader.question(on: window) === sheet)
        XCTAssertEqual(reader.buttons(in: sheet).map(\.name), ["Cancel", "Terminate"])
        XCTAssertEqual(reader.buttons(in: window).map(\.name), ["New Tab"], "those of the sheet are its own")
        XCTAssertNil(reader.question(on: Node("AXWindow", subrole: "AXStandardWindow", [text("Leave site?"), Node("AXButton", title: "Leave")])))
    }

    func testABrokenTreeEnds() {
        let a = Node("AXGroup"), b = Node("AXGroup", [a])
        a.children = [b]
        b.parent = a
        XCTAssertNil(reader.dialog(around: a))
        XCTAssertEqual(reader.read(a).text, "")
    }
}
