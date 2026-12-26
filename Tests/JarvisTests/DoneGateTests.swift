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

    func testAQuestionInOrdinaryTextIsNone() {
        XCTAssertNil(why(photos, photos + [text("Why is the sky blue?", 300, 300)]))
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
        let seen = screen(photos), menu = screen(photos + [button("Delete all", 300, 300, role: "MenuItem")], [dialog("Edit")])
        var gate = gate(seen)
        XCTAssertNil(gate.stillOpen(seen: seen, now: menu, arrivedOnly: false))
    }

    func testAPrivateScreenSaysNothing() {
        XCTAssertNil(why(photos, []))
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
