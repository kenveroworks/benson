import XCTest
@testable import JarvisCore

/// What is waited for after a step, and which steps need not wait or are left out (rules 1.8, 1.9, 5.4 and 9).
final class StepExpectationTests: XCTestCase {
    private func key(_ keys: String...) -> ActionStep { ActionStep(op: keys.count == 1 ? "key" : "hotkey", key: keys.count == 1 ? keys[0] : nil, keys: keys.count == 1 ? nil : keys) }
    private func press(_ name: String) -> ActionStep { ActionStep(op: "press", label: name) }
    private func node(_ id: Int, _ title: String, _ role: String = "Button", enabled: Bool = true) -> AXNodeSnapshot {
        AXNodeSnapshot(id: id, role: role, title: title, value: nil, x: id * 100, y: 10, w: 80, h: 24, isEnabled: enabled)
    }

    func testKeysThatMoveOrEditInPlaceExpectNothing() {
        for step in [key("down"), key("tab"), key("shift", "tab"), key("shift", "right"), key("option", "left"), key("cmd", "shift", "right"), key("shift+command+left"), key("backspace"), key("page_down"), key("cmd", "c"), key("volumeup")] {
            XCTAssertEqual(StepExpectation.of(step), .nothing, "\(StepExpectation.keys(step))")
        }
        for step in [key("return"), key("space"), key("cmd", "down"), key("ctrl", "right"), key("cmd", "delete"), key("cmd", "v"), key("cmd+n"), key("cmd+s"), key("a")] {
            XCTAssertEqual(StepExpectation.of(step), .change, "\(StepExpectation.keys(step))")
        }
        // To the start of the line, or a page back: that shows at once.
        for step in [key("cmd", "left"), key("command+right"), key("escape"), key("cmd", "a")] { XCTAssertEqual(StepExpectation.of(step), .atOnce, "\(StepExpectation.keys(step))") }
        XCTAssertEqual(StepExpectation.keys(key("+")), ["+"])
    }

    func testWhatOtherStepsExpect() {
        XCTAssertEqual(StepExpectation.of(press("Next")), .change)
        XCTAssertEqual(StepExpectation.of(press("Message"), goesIntoText: true), .nothing)
        XCTAssertEqual(StepExpectation.of(ActionStep(op: "open_app")), .window)
        XCTAssertEqual(StepExpectation.of(ActionStep(op: "open_url")), .page)
        XCTAssertEqual(StepExpectation.of(ActionStep(op: "ax_menu")), .change)
        for op in ["type_text", "ax_set_value", "hover", "scroll", "read_text"] { XCTAssertEqual(StepExpectation.of(ActionStep(op: op)), .nothing, op) }
    }

    func testANumberGoesIntoItsFieldAsAWhole() {
        let columns = node(1, "Columns", "Incrementor"), rows = node(2, "Rows", "Incrementor"), name = node(3, "Name", "TextField"), seen = [columns, rows, name]
        func type(_ text: String, _ target: String? = nil) -> ActionStep { ActionStep(op: "type_text", text: text, target: target) }
        XCTAssertEqual(TargetResolver.numberField(for: type("3"), pressed: columns, in: seen)?.id, 1)
        XCTAssertEqual(TargetResolver.numberField(for: type("3", "Rows"), pressed: nil, in: seen)?.id, 2)
        XCTAssertEqual(TargetResolver.numberField(for: type("2.5", "Rows"), pressed: columns, in: seen)?.id, 2)
        XCTAssertNil(TargetResolver.numberField(for: type("three"), pressed: columns, in: seen))
        XCTAssertNil(TargetResolver.numberField(for: type("3"), pressed: name, in: seen), "a text field may be written on")
        XCTAssertNil(TargetResolver.numberField(for: type("3", "Name"), pressed: nil, in: seen))
        XCTAssertNil(TargetResolver.numberField(for: type("3"), pressed: nil, in: seen))
    }

    /// Whatever the text is, it is for that field and never for the one with the keyboard. The field tells what it made of it.
    func testANumberFieldThatIsNamedGetsAnyText() {
        let columns = node(1, "Columns", "Incrementor"), rows = node(2, "Rows", "Incrementor"), seen = [columns, rows, node(3, "Name", "TextField")]
        func field(_ text: String, _ target: String? = nil, id: Int? = nil, in seen: [AXNodeSnapshot]) -> Int? {
            TargetResolver.numberField(for: ActionStep(op: "type_text", id: id, text: text, target: target), pressed: nil, in: seen)?.id
        }
        for text in ["three", "3 pt", "3\n", "3\t4"] {
            XCTAssertEqual(field(text, "Rows", in: seen), 2, text)
            XCTAssertEqual(field(text, id: 1, in: seen), 1, text)
        }
        XCTAssertNil(field("three", id: 3, in: seen))
        XCTAssertNil(field("\tthree", id: 1, in: seen), "it is for the next field")
        XCTAssertNil(field("three", "Row", in: seen), "only by its whole name")
        XCTAssertNil(field("three", "Rows", in: seen + [node(4, "Rows", "TextField")]), "the arrows beside a text field")
        XCTAssertNil(field("three", "Rows", in: seen + [node(5, "Rows", "Incrementor")]))
    }

    func testWhatGoesToTheNextField() {
        for step in [key("tab"), key("Right"), key("arrow_right"), ActionStep(op: "hotkey", keys: ["tab"])] { XCTAssertTrue(StepExpectation.goesToTheNextField(step), "\(step)") }
        for step in [key("shift", "tab"), key("shift+tab"), key("cmd", "right"), key("left"), key("enter"), ActionStep(op: "type_text", text: "tab"), ActionStep(op: "key")] {
            XCTAssertFalse(StepExpectation.goesToTheNextField(step), "\(step)")
        }
    }

    func testWhatTheStepBeforeDidWhereTheNumberGoes() {
        func before(_ step: ActionStep, ok: Bool = true, _ detail: String = "") -> NumberTyping.Before { NumberTyping.Before(StepOutcome(step: step, ok: ok, detail: detail)) }
        XCTAssertEqual(NumberTyping.Before(nil), .nothing)
        XCTAssertEqual(before(ActionStep(op: "type_text", text: "27")), .typed)
        XCTAssertEqual(before(ActionStep(op: "ax_set_value", text: "27")), .typed)
        XCTAssertEqual(before(ActionStep(op: "type_text", text: "27"), ok: false), .nothing)
        for step in [key("end"), key("right"), key("cmd", "right")] { XCTAssertEqual(before(step), .wentToWriteOn, "\(step)") }
        for step in [key("tab"), key("shift", "tab"), key("return"), press("Rows")] { XCTAssertEqual(before(step), .nothing, "\(step)") }
        XCTAssertEqual(before(key("right"), StepExpectation.wentOnDetail), .nothing, "that key was not pressed")
    }

    func testWhatSaves() {
        for step in [key("cmd", "s"), key("command+S"), press("Save"), ActionStep(op: "ax_menu", label: "File > Save…")] { XCTAssertTrue(StepExpectation.saves(step, command: "Save"), "\(step)") }
        for step in [key("s"), key("cmd", "shift", "s"), press("Save as"), ActionStep(op: "type_text", text: "Save")] { XCTAssertFalse(StepExpectation.saves(step, command: "Save"), "\(step)") }
        XCTAssertFalse(StepExpectation.saves(press("Save"), command: nil), "only when the app itself gives it these keys")
        XCTAssertTrue(StepExpectation.saves(press("Sichern"), command: "Sichern"))
    }

    func testEnterUsesWhatWasTyped() {
        XCTAssertTrue(StepExpectation.isEnter(key("return")))
        XCTAssertTrue(StepExpectation.isEnter(key("cmd", "enter")))
        XCTAssertFalse(StepExpectation.isEnter(key("shift", "return")), "a new line")
        XCTAssertFalse(StepExpectation.isEnter(key("tab")))
    }

    func testTypingWaitsForThePageThatThePressLeadsTo() {
        let seen = [node(1, "Name", "TextField"), node(2, "Next"), node(3, "City", "PopUpButton")]
        XCTAssertTrue(StepExpectation.needsRestAfterPress(press("City"), seen: seen), "its list would close again")
        XCTAssertTrue(StepExpectation.needsRestAfterPress(ActionStep(op: "type_text", text: "x"), seen: seen))
        XCTAssertTrue(StepExpectation.needsRestAfterPress(key("return"), seen: seen))
        XCTAssertTrue(StepExpectation.needsRestAfterPress(press("Name"), seen: seen))
        XCTAssertTrue(StepExpectation.needsRestAfterPress(ActionStep(op: "click", x: 5, y: 5), seen: seen, at: CGPoint(x: 120, y: 20)))
        XCTAssertFalse(StepExpectation.needsRestAfterPress(press("Next"), seen: seen))
        XCTAssertTrue(StepExpectation.isInText(nil, at: CGPoint(x: 120, y: 20), in: seen))
        XCTAssertFalse(StepExpectation.isInText(seen[1]))
    }

    func testAKnownButtonIsPressedStraightAway() {
        let seen = [node(1, "7"), node(2, "8"), node(3, "Send"), node(4, "Name", "TextField"), node(5, "City", "PopUpButton"), node(6, "9", enabled: false), node(7, "Text", "StaticText")]
        XCTAssertEqual(StepExpectation.knownNext(press("8"), after: seen[0], seen: seen)?.id, 2)
        XCTAssertEqual(StepExpectation.knownNext(ActionStep(op: "ax_press", id: 2), after: seen[0], seen: seen)?.id, 2)
        XCTAssertNil(StepExpectation.knownNext(press("8"), after: seen[4], seen: seen), "the list that opened may hold the same name")
        for name in ["Send", "Name", "City", "9", "Text", "Other"] { XCTAssertNil(StepExpectation.knownNext(press(name), after: seen[0], seen: seen), name) }
        XCTAssertNil(StepExpectation.knownNext(ActionStep(op: "type_text", text: "8"), after: seen[0], seen: seen))
    }

    func testOnePressTooManyIsLeftOut() {
        let next = press("Next month"), day = press("9 March")
        XCTAssertEqual(StepExpectation.goalOfRepeat(next, after: next, next: [next, day], wasShown: { _ in false })?.label, "9 March")
        XCTAssertNil(StepExpectation.goalOfRepeat(next, after: next, next: [day], wasShown: { _ in true }), "it was there before, so it says nothing")
        XCTAssertNil(StepExpectation.goalOfRepeat(next, after: day, next: [day], wasShown: { _ in false }), "no repeat")
        XCTAssertNil(StepExpectation.goalOfRepeat(next, after: nil, next: [day], wasShown: { _ in false }))
        XCTAssertNil(StepExpectation.goalOfRepeat(next, after: next, next: [next], wasShown: { _ in false }), "nothing comes after")
        XCTAssertNil(StepExpectation.goalOfRepeat(next, after: next, next: [ActionStep(op: "type_text", text: "9")], wasShown: { _ in false }))
        XCTAssertEqual(StepExpectation.leftOutDetail(next, goal: day), "\"Next month\" was not pressed again, because \"9 March\" was there after the press before")
    }
}
