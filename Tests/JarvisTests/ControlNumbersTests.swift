import XCTest
@testable import JarvisCore

/// The same examples as in `ControlNumbersTests.cs`, and the way from the model's number to the engine's id.
final class ControlNumbersTests: XCTestCase {
    private var numbers = ControlNumbers()
    private var list = ListNumbers(byID: [:], earlier: [:], onlyOnes: [:])

    private func button(_ title: String, _ y: Int, key: String? = nil, role: String = "Button") -> (AXNodeSnapshot, String?) {
        (AXNodeSnapshot(id: 0, role: role, title: title, value: nil, x: 800, y: y, w: 60, h: 20), key)
    }

    /// Every look counts its ids from one again.
    @discardableResult
    private func look(_ controls: (AXNodeSnapshot, String?)...) -> [String: Int] {
        let nodes = controls.enumerated().map { at, one in
            AXNodeSnapshot(id: at + 1, role: one.0.role, title: one.0.title, value: nil, x: one.0.x, y: one.0.y, w: one.0.w, h: one.0.h)
        }
        list = numbers.number(nodes, keys: Dictionary(uniqueKeysWithValues: zip(nodes, controls).compactMap { node, one in one.1.map { (node.id, AnyHashable($0)) } }))
        return Dictionary(uniqueKeysWithValues: nodes.map { ("\($0.title)@\($0.y)", list.number(of: $0.id)) })
    }

    func testAControlKeepsItsNumberAndNoOtherOneEverGetsIt() {
        let first = look(button("Cut", 10), button("Copy", 40), button("Font size", 70, role: "TextField"))
        XCTAssertEqual(first.values.sorted(), [1, 2, 3])
        let second = look(button("Paste", 10), button("Copy", 90))
        XCTAssertEqual(second["Copy@90"], first["Copy@40"], "it only moved")
        XCTAssertFalse(first.values.contains(second["Paste@10"]!), "it stands where another one was")
        let third = look(button("Copy", 40), button("Font size", 70, role: "TextField"))
        XCTAssertEqual(third["Font size@70"], first["Font size@70"], "it was out of sight for a while")
        XCTAssertEqual(list.onlyOneNamed(first["Cut@10"]!)?.title, "Cut")
        XCTAssertNil(list.onlyOneNamed(99))
    }

    func testAPageThatIsDrawnAnewKeepsTheNumbersOfWhatHasItsOwnName() {
        let before = look(button("Select 12:30", 100, key: "a1"), button("Select 18:20", 140, key: "a2"), button("Delete", 180, key: "a3"), button("Delete", 220, key: "a4"))
        let after = look(button("Select 18:20", 100, key: "b1"), button("Delete", 140, key: "b2"), button("Delete", 180, key: "b3"))
        XCTAssertEqual(after["Select 18:20@100"], before["Select 18:20@140"])
        // Which of the two is which cannot be told, so an old number is not given to the wrong one.
        XCTAssertFalse(before.values.contains(after["Delete@140"]!) || before.values.contains(after["Delete@180"]!))
        XCTAssertNil(list.onlyOneNamed(before["Delete@180"]!))
    }

    func testAButtonThatChangesItsNameIsTheSameButtonAndAKeyThatIsUsedAgainIsNot() {
        let play = look(button("Play", 100, key: "k1"))["Play@100"]
        XCTAssertEqual(look(button("Pause", 100, key: "k1"))["Pause@100"], play)
        XCTAssertNotEqual(look(button("Log out", 400, key: "k1"))["Log out@400"], play)
    }

    func testFieldsWithoutANameAreToldApartByTheirKeys() {
        let first = look(button("(unlabeled)", 100, key: "f1"), button("(unlabeled)", 140, key: "f2"))
        let second = look(button("(unlabeled)", 140, key: "f2"))
        XCTAssertEqual(second["(unlabeled)@140"], first["(unlabeled)@140"])
        XCTAssertNil(list.onlyOneNamed(first["(unlabeled)@100"]!))
    }

    func testAForgottenConversationCountsFromOneAgain() {
        look(button("Cut", 10), button("Copy", 40))
        numbers.clear()
        XCTAssertEqual(look(button("Paste", 10)), ["Paste@10": 1])
        XCTAssertNil(list.onlyOneNamed(2))
    }

    func testANumberLeadsToTheControlOfThatNameAndNeverToTheOneInItsPlace() {
        let first = look(button("Sort", 10), button("Rename", 40))
        look(button("Undo", 5), button("Sort", 10))
        func step(_ op: String, _ name: String, x: Double? = nil) -> ActionStep? { list.step(ActionStep(op: op, id: first[name], x: x, y: x)) }
        XCTAssertEqual(step("ax_press", "Sort@10")?.id, 2, "the engine's own id in the new list")
        let gone = step("ax_press", "Rename@40")
        XCTAssertEqual([gone?.op, gone?.target, gone?.role], ["press", "Rename", "Button"], "it is waited for by its name")
        XCTAssertNil(gone?.id)
        XCTAssertEqual(step("ax_set_value", "Rename@40")?.op, "ax_set_value")
        XCTAssertNil(step("hover", "Rename@40"), "that cannot go by a name")
        XCTAssertEqual(step("click", "Rename@40", x: 5)?.x, 5, "it says where")
        XCTAssertNil(list.step(ActionStep(op: "ax_press", id: 77)), "nobody ever had that number")
        XCTAssertEqual(list.step(ActionStep(op: "press", label: "Sort"))?.label, "Sort")
        XCTAssertEqual(list.step(ActionStep(op: "press", label: "Sort")).map(list.asWritten)?.id, nil)
        XCTAssertEqual(step("ax_press", "Sort@10").map(list.asWritten)?.id, first["Sort@10"])
    }

    func testTheModelHearsItsOwnNumber() {
        let first = look(button("Sort", 10), button("Rename", 40))
        look(button("Undo", 5), button("Sort", 10))
        XCTAssertEqual(list.told("Clicked #2 in the page", about: nil, id: 2), "Clicked #\(first["Sort@10"]!) in the page")
        XCTAssertEqual(list.told("Clicked #23 in the page", about: nil, id: 2), "Clicked #23 in the page")
        let late = AXNodeSnapshot(id: 9, role: "Button", title: "Save", value: nil, x: 0, y: 0, w: 9, h: 9)
        XCTAssertEqual(list.told("Clicked #9 in the page", about: late, id: nil), "Clicked \"Save\" in the page")
        XCTAssertEqual(list.told("Pressed \"Save\"", about: late, id: nil), "Pressed \"Save\"")
    }
}
