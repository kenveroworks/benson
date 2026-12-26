import XCTest
@testable import JarvisCore

/// What a field says about text that was typed into it, and what lies over a control (rules 2.10 and 2.12).
final class TypedTextTests: XCTestCase {
    func testAFieldMayWriteTheTextItsOwnWay() {
        XCTAssertTrue(TypedTextPolicy.holds("(555) 123-4", "5551234"))
        XCTAssertTrue(TypedTextPolicy.holds("Hello, Ana!", "hello ana"))
        XCTAssertTrue(TypedTextPolicy.holds("Before. Then more", "then more"))
        XCTAssertTrue(TypedTextPolicy.holds(String(repeating: "a", count: 40), String(repeating: "a", count: 90)), "long text that is cut")
        XCTAssertFalse(TypedTextPolicy.holds("", "hello"))
        XCTAssertFalse(TypedTextPolicy.holds(nil, "hello"))
        XCTAssertFalse(TypedTextPolicy.holds("Search", "hello"))
        XCTAssertFalse(TypedTextPolicy.holds("anything", "..."), "nothing to compare")
    }

    func testATextThatEndsAnEntryMayBeTakenAtOnce() {
        for text in ["ana,", "ana;", "ana ", "ana\n", ""] { XCTAssertFalse(TypedTextPolicy.staysInField(text), text) }
        for text in ["ana", "ana.", "ana@example.com"] { XCTAssertTrue(TypedTextPolicy.staysInField(text), text) }
    }

    /// Safari sometimes takes a press on a field and leaves the keyboard with the page.
    func testTextGoesIntoTheFieldThatWasPressedAndNotIntoThePage() {
        func node(_ role: String) -> AXNodeSnapshot { AXNodeSnapshot(id: 4, role: role, title: "Your reply", value: nil, x: 150, y: 283, w: 680, h: 80) }
        XCTAssertEqual(TypedTextPolicy.fieldToEnter(isNamed: false, pressed: node("TextArea"), pageHasKeyboard: true)?.id, 4)
        XCTAssertNil(TypedTextPolicy.fieldToEnter(isNamed: false, pressed: node("TextArea"), pageHasKeyboard: false), "a field has it, or the app does not say")
        XCTAssertNil(TypedTextPolicy.fieldToEnter(isNamed: true, pressed: node("TextArea"), pageHasKeyboard: true), "the step says where")
        XCTAssertNil(TypedTextPolicy.fieldToEnter(isNamed: false, pressed: node("Button"), pageHasKeyboard: true))
    }

    func testAListThatStillSaysTheSameTookNoText() {
        let why = TypedTextPolicy.listDetail("ComboBox \"Size\"", before: "Pick one", now: "Pick one", text: "Medium")
        XCTAssertEqual(why, "ComboBox \"Size\" took no typed text: it still says \"Pick one\". Choose from its list with `ax_set_value`, or press the option.")
        XCTAssertNil(TypedTextPolicy.listDetail("ComboBox \"Size\"", before: "Pick one", now: "Medium", text: "Medium"))
        XCTAssertNil(TypedTextPolicy.listDetail("ComboBox \"Time\"", before: "9:00", now: "15:00", text: "3 pm"), "it writes it its own way")
        XCTAssertNil(TypedTextPolicy.listDetail("ComboBox \"Size\"", before: "Medium", now: "Medium", text: "medium"))
        XCTAssertNil(TypedTextPolicy.listDetail("ComboBox \"Size\"", before: nil, now: nil, text: "Medium"), "it does not say what it holds")
        XCTAssertNil(TypedTextPolicy.listDetail("ComboBox \"Size\"", before: "", now: "", text: "Medium"))
    }

    func testWhatLiesOverAControlIsNamed() {
        XCTAssertEqual(PressTargetPolicy.coveredDetail(by: "\"Can't update\""), "\"Can't update\" lies over it, so nothing was pressed. Close that first.")
        XCTAssertTrue(PressTargetPolicy.isFinal(PressTargetPolicy.coveredDetail(by: "An open menu or dialog")), "no other way of pressing is tried")
    }

    func testAPointInAnOpenDialogBelongsToTheDialog() {
        func node(_ id: Int, _ title: String, w: Int, h: Int) -> AXNodeSnapshot { AXNodeSnapshot(id: id, role: "Button", title: title, value: nil, x: 100, y: 100, w: w, h: h) }
        let behind = node(1, "Row action", w: 20, h: 20), dialog = node(2, "Continue", w: 200, h: 60)
        let popup = OpenPopup(name: "Question", frame: CGRect(x: 50, y: 50, width: 400, height: 300))
        let at = CGPoint(x: 110, y: 110)
        XCTAssertEqual(PressTargetPolicy.listedControl(at: at, in: [behind, dialog])?.id, 1)
        XCTAssertEqual(PressTargetPolicy.listedControl(at: at, in: [behind, dialog], popups: [popup], inPopup: [2])?.id, 2)
        XCTAssertNil(PressTargetPolicy.listedControl(at: at, in: [behind], popups: [popup]))
    }
}
