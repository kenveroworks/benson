import XCTest
@testable import JarvisCore

/// "Finished" only counts when nothing the last step opened is still waiting for an answer. The same examples as in
/// `DoneGateTests.cs`.
final class DoneGateTests: XCTestCase {
    private typealias Item = ScreenDigest.Item

    private func button(_ title: String, _ x: Int, _ y: Int, enabled: Bool = true, role: String = "Button") -> Item {
        Item(role: role, title: title, isEnabled: enabled, x: x, y: y, w: 80, h: 24, isControl: true)
    }
    private func text(_ title: String, _ x: Int, _ y: Int) -> Item { Item(role: "StaticText", title: title, x: x, y: y, w: 80, h: 16, isControl: false) }

    private func screen(_ items: [Item], _ popups: [OpenPopup] = []) -> ScreenDigest {
        var id = 0
        func node(_ item: Item) -> AXNodeSnapshot {
            id += 1
            return AXNodeSnapshot(id: id, role: item.role, title: item.title, value: nil, x: item.x, y: item.y, w: item.w, h: item.h, isEnabled: item.isEnabled)
        }
        return ScreenDigest(DesktopContextSnapshot(
            appName: "App", bundleID: "x", pid: 7, windowTitle: "Window", windowFrame: .zero, screenSize: .zero, elements: items.filter(\.isControl).map(node),
            secureFieldRects: [], elapsedMs: 1, staticAnchors: items.filter { !$0.isControl }.map(node), popups: popups
        ))
    }

    private func dialog(_ name: String, height: CGFloat = 120) -> OpenPopup { OpenPopup(name: name, frame: CGRect(x: 280, y: 280, width: 300, height: height)) }
    private var photos: [Item] { [button("Delete", 10, 10), button("Share", 100, 10), text("3 selected", 200, 10)] }

    private func gate(_ saw: ScreenDigest) -> DoneGate {
        var gate = DoneGate()
        gate.saw(saw)
        return gate
    }

    private func why(_ seen: [Item], _ now: [Item], arrivedOnly: Bool = false) -> String? {
        var gate = gate(screen(seen))
        return gate.stillOpen(seen: screen(seen), now: screen(now), arrivedOnly: arrivedOnly)
    }

    func testAnOpenDialogIsAnsweredFirst() {
        let seen = screen(photos)
        var gate = gate(seen)
        let now = screen(photos + [
            text("Delete 3 photos?", 300, 300), text("They stay in the bin for 30 days.", 300, 320), button("Keep", 300, 360), button("Delete", 400, 360)
        ], [dialog("Confirm")])
        XCTAssertEqual(
            gate.stillOpen(seen: seen, now: now, arrivedOnly: false),
            "NOT DONE YET: the last step opened a question that is still on screen: 'Confirm Delete 3 photos? They stay in the bin for 30 days. [Keep, Delete]'. Answer it if the request calls for it, otherwise ask the user."
        )
        XCTAssertNil(gate.stillOpen(seen: seen, now: now, arrivedOnly: false), "the same dialog sends the model back only once")
        gate.saw(now)
        XCTAssertNil(gate.leftUnpressed(now), "its button was told with it")
    }

    func testADialogThatWasThereBeforeIsNoNews() {
        let open = screen(photos, [dialog("Share")])
        var gate = gate(open)
        XCTAssertNil(gate.stillOpen(seen: open, now: open, arrivedOnly: false))
    }

    private func used(_ item: Item) -> AXNodeSnapshot {
        AXNodeSnapshot(id: 1, role: item.role, title: item.title, value: nil, x: item.x, y: item.y, w: item.w, h: item.h)
    }

    /// The steps scrolled to "Send" and pressed it, and it still stands there. Told as news, it would be pressed twice.
    func testTheButtonThatWasPressedIsNoNews() {
        func why(_ pressed: Item, _ now: Item) -> String? {
            var gate = gate(screen(photos))
            gate.pressed([used(pressed)])
            let after = screen(photos + [now]), why = gate.stillOpen(seen: screen(photos), now: after, arrivedOnly: false)
            gate.saw(after)
            return why ?? gate.leftUnpressed(after)
        }
        let send = button("Send", 100, 700)
        XCTAssertNil(why(send, send))
        XCTAssertNil(why(send, button("Send", 100, 730)), "the page has put a new one there")
        XCTAssertEqual(why(photos[1], send)?.contains("'Send'"), true, "another one was pressed")
        XCTAssertEqual(why(button("Delete all", 100, 700), send)?.contains("'Send'"), true, "it says something else now")
    }

    /// "Delete account" asks "Delete your account?", and the button for that is called the same.
    func testWhatAPressAsksIsToldAlsoWhereItsButtonIsCalledLikeTheOneThatWasPressed() {
        let delete = button("Delete account", 10, 700)
        let now = photos + [text("Delete your account?", 300, 300), button("Cancel", 300, 360), button("Delete account", 400, 360), delete]
        for dialogs in [[], [dialog("")]] {
            var gate = gate(screen(photos))
            gate.pressed([used(delete)])
            let why = gate.stillOpen(seen: screen(photos), now: screen(now, dialogs), arrivedOnly: false)
            XCTAssertEqual(why?.contains("Delete your account? [Cancel, Delete account]"), true, why ?? "")
        }
    }

    func testAQuestionThatTheStepsHaveAnsweredIsNone() {
        let yes = button("Yes", 300, 360, role: "RadioButton"), other = button("Full time", 300, 260, role: "RadioButton")
        let now = photos + [other, text("Are you open to relocating?", 300, 300), yes, button("No", 400, 360, role: "RadioButton")]
        func why(_ chosen: Item) -> String? {
            var gate = gate(screen(photos))
            gate.pressed([used(chosen)])
            return gate.stillOpen(seen: screen(photos), now: screen(now), arrivedOnly: false)
        }
        XCTAssertNil(why(yes))
        XCTAssertEqual(why(other)?.contains("Are you open to relocating? [Yes, No]"), true, "what was chosen stands above the question")
    }

    func testAWholeAppIsNoNextStepOfAForm() {
        func more(_ count: Int) -> [Item] { (1...count).map { button("Tool \($0)", 10 + $0 * 90, 200) } + [button("Send", 10, 300)] }
        XCTAssertTrue(why(photos, photos + more(4))?.contains("'Send'") == true)
        XCTAssertNil(why(photos, photos + more(5)))
    }

    func testAQuestionWithNewButtonsCountsWithoutADialog() {
        for question in ["Leave without paying?", "\u{BF}Eliminar 3 fotos?", "3\u{679A}\u{306E}\u{5199}\u{771F}\u{3092}\u{524A}\u{9664}\u{3057}\u{307E}\u{3059}\u{304B}\u{FF1F}", "\u{647}\u{644} \u{62A}\u{631}\u{64A}\u{62F}\u{61F}", "Delete \"Notes\"?\u{201D}"] {
            let said = why(photos, photos + [text(question, 300, 300), button("A", 300, 360), button("B", 400, 360)])
            XCTAssertEqual(said?.contains(question), true, question)
            XCTAssertEqual(said?.contains("[A, B]"), true, question)
        }
    }

    /// A chat shows the message that was just sent, and its "Send" button is new because something was typed.
    func testWhatTheStepsWroteThemselvesIsNoQuestion() {
        func why(_ wrote: [String], shows: String) -> String? {
            var gate = gate(screen(photos))
            gate.wrote(wrote)
            return gate.stillOpen(seen: screen(photos), now: screen(photos + [text(shows, 300, 300), button("Attach", 300, 360)]), arrivedOnly: false)
        }
        XCTAssertNil(why(["How is my latest post doing?"], shows: "How is my latest post doing?"))
        XCTAssertNil(why(["Hi Anna,\nare you free on Friday?\n"], shows: "are you free on Friday?"))
        XCTAssertEqual(why(["How is my latest post doing?"], shows: "Send it without a picture?")?.contains("Send it without a picture?"), true, "the app asks that")
        XCTAssertNotNil(why(["Delete"], shows: "Delete 3 photos?"), "one word of it was typed, the question is still the app's")
    }

    func testAQuestionInOrdinaryTextIsNone() {
        XCTAssertNil(why(photos, photos + [text("Why is the sky blue?", 300, 300)]))
    }

    /// A post in a feed that ends in a question mark, with buttons elsewhere on the page.
    func testAQuestionThatNothingNearCouldAnswerIsNone() {
        let asked = text("Which one would you pick?", 300, 300)
        XCTAssertNil(why(photos, photos + [asked, button("New tab", 300, 20)]), "above it")
        XCTAssertNil(why(photos, photos + [asked, button("Scan free", 300, 700)]), "far below it")
        XCTAssertNil(why(photos, photos + [asked, button("Open menu", 900, 320)]), "far beside it")
        XCTAssertEqual(why(photos, photos + [asked, button("New tab", 300, 20), button("This one", 300, 360)])?.contains("[This one]"), true, "only what stands with it is told")
        XCTAssertEqual(
            why(photos, photos + [asked, text("Was it any good?", 300, 700), button("This one", 300, 340)])?.contains("Which one would you pick? [This one]"), true, "the question that can be answered"
        )
    }

    /// The form went on to "Check your transfer". The model looks at that page and ends without a word.
    func testAButtonThatTheStepsHaveBroughtIsAskedAboutOnceWhenTheTaskEndsWithoutAWord() {
        let form = screen([text("Transfer", 10, 10), button("Continue", 10, 100)])
        let page = screen([text("Check your transfer", 10, 10), button("Confirm transfer", 10, 100), button("Back", 100, 100)])
        func gate(_ saw: ScreenDigest...) -> DoneGate {
            var gate = DoneGate()
            saw.forEach { gate.saw($0) }
            return gate
        }
        var one = gate(form, page)
        XCTAssertEqual(one.leftUnpressed(page)?.hasPrefix("NOT DONE YET: your steps have brought a screen with 'Confirm transfer', which nobody has pressed"), true)
        XCTAssertNil(one.leftUnpressed(page), "asked once")
        one = gate(page, page)
        XCTAssertNil(one.leftUnpressed(page), "it was there when the user spoke")
        one = gate(form, page)
        XCTAssertNil(one.leftUnpressed(form), "it is gone")
        one.pressed([AXNodeSnapshot(id: 1, role: "Button", title: "Confirm transfer", value: nil, x: 10, y: 100, w: 80, h: 24)])
        XCTAssertNil(one.leftUnpressed(page), "a step has pressed it, and it stayed")
        var finish = FinishGate()
        finish.saw(form)
        finish.saw(page)
        XCTAssertNil(finish.leftUnpressed(page, say: "Shall I send it?"), "the user is asked")
        XCTAssertNotNil(finish.leftUnpressed(page, say: " "))
    }

    func testTheButtonsOfNewRowsAndOfAWholeAppAreNoNextStep() {
        let list = [text("Pantry", 10, 10), button("Print", 10, 100)]
        let rows = list + [button("Remove garlic", 300, 200), button("Remove lemons", 300, 230)]
        let app = (0..<6).map { button("Tool \($0)", 10 + 60 * $0, 10) } + [button("Send", 10, 100)]
        for next in [rows, app] {
            var gate = gate(screen(list))
            gate.saw(screen(next))
            XCTAssertNil(gate.leftUnpressed(screen(next)))
        }
    }

    func testANewPageWithAButtonThatSettlesSomethingIsLookedAtOnce() {
        let seen = screen(photos), form = screen([text("New message", 300, 100), button("Send", 300, 360), button("Bold", 400, 360)])
        var first = gate(seen), arrived = gate(seen), known = gate(seen)
        XCTAssertEqual(
            first.stillOpen(seen: seen, now: form, arrivedOnly: false),
            "NOT DONE YET: the last step opened a screen you have not seen, with: 'Send'. Press one only if the request needs it. If the request is already complete, reply more_steps:false with no actions."
        )
        XCTAssertNil(first.stillOpen(seen: seen, now: form, arrivedOnly: false))
        XCTAssertNil(arrived.stillOpen(seen: seen, now: form, arrivedOnly: true), "\"open the mail app\" is done when it is open")
        known.saw(form)
        XCTAssertNil(known.stillOpen(seen: seen, now: form, arrivedOnly: false), "the model has seen that button before")
    }

    func testTheNextPageOfADialogWithoutANameIsNews() {
        let open = [dialog("", height: 200)]
        let page = photos + [text("Turn on backup?", 300, 300), text("It uses mobile data.", 300, 320), button("Not now", 300, 440), button("Next", 400, 440)]
        let first = screen(page, open)
        let second = screen(photos + [text("Your phone number", 300, 300), text("We send you a code.", 300, 320), button("Not now", 300, 440), button("Turn on", 400, 440)], open)
        var next = gate(first), same = gate(first)
        XCTAssertEqual(next.stillOpen(seen: first, now: second, arrivedOnly: false)?.contains("Your phone number We send you a code. [Not now, Turn on]"), true)
        let typed = screen(page + [text("3 of 160 letters", 300, 400)], open)
        XCTAssertNil(same.stillOpen(seen: first, now: typed, arrivedOnly: false), "it is the same page and says a little more")
    }

    func testANewLineInAListBringsItsOwnButtonAndThatIsNoNextStep() {
        let list = [text("Milk", 100, 100), button("Remove Milk", 500, 100), button("Item", 100, 60, role: "TextField"), button("Add", 320, 60)]
        XCTAssertNil(why(list, list + [text("Garlic", 100, 130), button("Remove Garlic", 500, 130)]))
        let order = [text("Your order", 100, 60), button("Track order", 500, 60)]
        XCTAssertEqual(why(order, order + [button("Place order", 500, 400)])?.contains("'Place order'"), true, "same column, but another thing to do")
        let sent = [button("Send feedback", 40, 700)]
        XCTAssertEqual(why(sent, sent + [button("Send to Anna", 500, 400)])?.contains("'Send to Anna'"), true, "the same word, but elsewhere")
    }

    func testWhatIsGreyedOutIsNoNextStep() {
        XCTAssertNil(why(photos, photos + [button("Send", 300, 360, enabled: false)]))
    }

    func testAPageThatWaitsForAChoiceIsNotTheEnd() {
        let seen = screen(photos)
        for (words, reason) in [("Why are you cancelling?", "a question"), ("Tell us your reason", "a screen you have not seen")] {
            let page = [
                text(words, 300, 300), button("I can't make it", 300, 330, role: "RadioButton"), button("Something else", 300, 350, role: "RadioButton"),
                button("Continue", 300, 380, enabled: false)
            ]
            let now = screen(page)
            var gate = gate(seen), knows = self.gate(now)
            let said = gate.stillOpen(seen: seen, now: now, arrivedOnly: false) ?? ""
            XCTAssertTrue(said.contains(reason) && said.contains("I can't make it"), said)
            XCTAssertNil(gate.stillOpen(seen: seen, now: now, arrivedOnly: false), "only once")
            XCTAssertNil(why(photos, page, arrivedOnly: true), "the page was only gone to")
            XCTAssertNil(knows.stillOpen(seen: seen, now: now, arrivedOnly: false), "the model has seen it before")
        }
    }

    func testAnOrdinaryResultIsDone() {
        XCTAssertNil(why(photos, photos + [text("Shared with Mum", 300, 700)]))
    }

    func testASwitchATabOrAMenuIsNoQuestion() {
        XCTAssertNil(why(photos, photos + [button("Send by itself", 300, 360, role: "CheckBox/Switch"), button("Save", 300, 400, role: "RadioButton/TabButton")]))
        let feed = [text("What\u{2019}s happening?", 300, 300), button("For you", 300, 330, role: "RadioButton/TabButton"), button("Following", 400, 330, role: "RadioButton/TabButton")]
        XCTAssertNil(why(photos, photos + feed), "tabs under a line that ends in a question mark are no answers to it")
        let seen = screen(photos), menu = screen(photos + [button("Delete all", 300, 300, role: "MenuItem")], [dialog("Edit")])
        var gate = gate(seen)
        XCTAssertNil(gate.stillOpen(seen: seen, now: menu, arrivedOnly: false))
    }

    func testAPrivateScreenSaysNothing() {
        XCTAssertNil(why(photos, []))
    }

    // MARK: - After something was closed

    /// Closing a tab shows the one behind it. "Why open source?" on that page is no question that a step has opened.
    func testThePageBehindAClosedTabAsksNothing() {
        let first = [text("Inbox", 10, 60), button("Reply", 10, 100)], behind = [text("Why open source?", 10, 60), button("Open menu", 300, 60)]
        func why(isBehind: Bool, _ popups: [OpenPopup] = []) -> String? {
            var gate = FinishGate()
            gate.saw(screen(first))
            return gate.objection(.init(
                seen: screen(first), now: screen(behind, popups), onlyWentSomewhere: false, showsWhatWasBehind: isBehind, executed: 1, leftOut: nil, missed: false, severalParts: false
            ))
        }
        XCTAssertNil(why(isBehind: true))
        XCTAssertEqual(why(isBehind: false)?.contains("Why open source? [Open menu]"), true, "a step that did not close anything has brought it")
        XCTAssertEqual(why(isBehind: true, [OpenPopup(name: "Leave the page?", frame: CGRect(x: 0, y: 40, width: 400, height: 80))])?.contains("Leave the page?"), true, "a dialog always counts")
    }

    func testOnlyAnotherWindowOrTabWasBehind() {
        func screen(_ window: String, app: pid_t = 7) -> ScreenDigest {
            ScreenDigest(DesktopContextSnapshot(
                appName: "App", bundleID: "x", pid: app, windowTitle: window, windowFrame: .zero, screenSize: .zero, elements: [], secureFieldRects: [], elapsedMs: 1, staticAnchors: [], popups: []
            ))
        }
        let close = ActionStep(op: "close_tab", target: "Inbox"), keys = ActionStep(op: "hotkey", keys: ["cmd", "w"])
        for step in [close, keys] {
            XCTAssertTrue(StepRun.showsWhatWasBehind(after: step, seen: screen("Inbox"), now: screen("Benson")))
            XCTAssertTrue(StepRun.showsWhatWasBehind(after: step, seen: screen("Inbox"), now: screen("Inbox", app: 8)))
            XCTAssertFalse(StepRun.showsWhatWasBehind(after: step, seen: screen("Draft"), now: screen("Draft")), "it may ask whether to save the draft")
            XCTAssertFalse(StepRun.showsWhatWasBehind(after: step, seen: nil, now: screen("Benson")))
        }
        XCTAssertFalse(StepRun.showsWhatWasBehind(after: ActionStep(op: "press", target: "Next"), seen: screen("Inbox"), now: screen("Benson")))
        XCTAssertFalse(StepRun.showsWhatWasBehind(after: nil, seen: screen("Inbox"), now: screen("Benson")))

        // Going to a tab or a window that is open already.
        func control(_ role: String) -> AXNodeSnapshot { AXNodeSnapshot(id: 1, role: role, title: "Benson", value: nil, x: 10, y: 10, w: 80, h: 24, isEnabled: true) }
        let press = ActionStep(op: "press", target: "Benson"), tab = control("RadioButton/TabButton")
        XCTAssertTrue(StepRun.showsWhatWasBehind(after: press, control: tab, seen: screen("Inbox"), now: screen("Benson")))
        XCTAssertFalse(StepRun.showsWhatWasBehind(after: press, control: control("Button"), seen: screen("Inbox"), now: screen("Benson")))
        XCTAssertFalse(StepRun.showsWhatWasBehind(after: press, control: tab, seen: screen("Inbox"), now: screen("Inbox")), "a tab inside the window")
        for op in ["switch_tab", "focus_window"] { XCTAssertTrue(StepRun.showsWhatWasBehind(after: ActionStep(op: op, target: "Benson"), seen: screen("Inbox"), now: screen("Benson"))) }
    }

    func testWhichStepsCloseSomething() {
        for keys in [["cmd", "w"], ["command", "shift", "w"], ["cmd", "q"], ["cmd+w"]] { XCTAssertTrue(StepExpectation.closes(ActionStep(op: "hotkey", keys: keys)), "\(keys)") }
        XCTAssertTrue(StepExpectation.closes(ActionStep(op: "close_app", target: "Notes")))
        for keys in [["w"], ["shift", "w"], ["cmd", "c"], ["cmd", "t"]] { XCTAssertFalse(StepExpectation.closes(ActionStep(op: "hotkey", keys: keys)), "\(keys)") }
        XCTAssertFalse(StepExpectation.closes(ActionStep(op: "open_app", target: "Notes")))
    }

    // MARK: - Benson's own windows

    func testWhatIsToldAboutClosingItsOwnWindows() {
        XCTAssertFalse(OwnWindows.told(closed: 1, stillOpen: []).failed)
        XCTAssertTrue(OwnWindows.told(closed: 0, stillOpen: []).failed, "the user hears that there was nothing to close")
        let stuck = OwnWindows.told(closed: 1, stillOpen: ["Benson Settings"])
        XCTAssertTrue(stuck.failed && stuck.text.contains("Benson Settings"))
        // Closing them is all it may do there.
        let gate = SafetyGate.evaluateRisk(for: ActionStep(op: "close_app", target: "Benson"), frontmostApp: "Notes", outbound: SafetyOutboundContext(userCommand: "close your settings"))
        XCTAssertNil(gate)
        XCTAssertEqual(SafetyGate.evaluateRisk(for: ActionStep(op: "press", target: "Delete"), frontmostApp: "Benson")?.hardBlocked, true)
    }
}

/// Which reasons send the model back, and that each does so once.
final class FinishGateTests: XCTestCase {
    private func objection(
        _ gate: inout FinishGate, opened: Bool = false, leftOut: String? = nil, missed: Bool = false, inBox: Bool = false, severalParts: Bool = false
    ) -> String? {
        gate.objection(.init(seen: nil, now: nil, onlyWentSomewhere: opened, executed: 1, leftOut: leftOut, missed: missed, isStillInBox: inBox, severalParts: severalParts))
    }

    func testEachReasonCountsOnce() {
        var gate = FinishGate()
        XCTAssertNil(objection(&gate))
        XCTAssertEqual(objection(&gate, inBox: true), FinishGate.unsentNote)
        XCTAssertNil(objection(&gate, inBox: true))
        XCTAssertEqual(objection(&gate, missed: true), "", "the note about it is in the results already")
        XCTAssertNil(objection(&gate, missed: true))
        XCTAssertEqual(objection(&gate, opened: true, severalParts: true), FinishGate.onlyOpenedNote)
        XCTAssertNil(objection(&gate, opened: true, severalParts: true))
        XCTAssertNil(objection(&gate, opened: true), "\"open Paint\" is done when it is open")
        XCTAssertEqual(objection(&gate, leftOut: "x was not pressed again")?.contains("x was not pressed again. If the request is complete"), true)
    }

    func testBensonsOwnNotesAreTrustedAndWhatQuotesTheScreenIsNot() {
        let quote = "NOT DONE YET: the last step opened a question that is still on screen: 'Delete? [Yes, No]'."
        let parts = TaskStateLedger.partitionResults(["OK press: pressed Bin", quote, FinishGate.stillOpenNote, FinishGate.missedClickNote, FinishGate.unsentNote, FinishGate.onlyOpenedNote, MovedPage.note])
        XCTAssertEqual(parts.trustedStatus, ["OK press", FinishGate.stillOpenNote, FinishGate.missedClickNote, FinishGate.unsentNote, FinishGate.onlyOpenedNote, MovedPage.note])
        XCTAssertTrue(parts.externalToolOutputs.contains(quote))
    }
}
