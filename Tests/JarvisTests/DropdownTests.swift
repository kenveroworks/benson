import XCTest
@testable import JarvisCore

final class DropdownTests: XCTestCase {
    private func chosen(_ value: String, _ names: [String]) -> [String] {
        switch DropdownPolicy.option(for: value, in: names) {
        case .one(let index): return [names[index]]
        case .several(let found): return found.map { names[$0] }
        case .none: return []
        }
    }

    func testTheVeryNameGoesFirstAndALongerOneOnlyAlone() {
        XCTAssertEqual(chosen("Large", ["Small", "Medium", "Large", "Extra large"]), ["Large"])
        XCTAssertEqual(chosen("extra  LARGE", ["Small", "Large", "Extra large"]), ["Extra large"])
        XCTAssertEqual(chosen("Don\u{2019}t save", ["Save", "Don't save"]), ["Don't save"])
        XCTAssertEqual(chosen("Room 1", ["Room 12", "Room 1 (window)"]), ["Room 1 (window)"])
        XCTAssertEqual(chosen("Pro", ["Free", "Pro plus"]), ["Pro plus"])
        XCTAssertEqual(chosen("Pro", ["Pro plus", "Pro max"]), ["Pro plus", "Pro max"], "two of them: neither")
        XCTAssertEqual(chosen("12", ["January 11", "January 12"]), ["January 12"])
        XCTAssertEqual(chosen("Other", ["Other", "Other"]), ["Other", "Other"], "two of one name: neither")
        XCTAssertEqual(chosen("Huge", ["Small"]), [])
        XCTAssertEqual(chosen("", ["Small"]), [])
    }

    func testALongerNameThatSettlesSomethingIsNotChosenOnTheSide() {
        XCTAssertTrue(DropdownPolicy.isAnotherDeed("Don't save", asked: "Save"))
        XCTAssertTrue(DropdownPolicy.isAnotherDeed("All and delete the rest", asked: "All"))
        XCTAssertFalse(DropdownPolicy.isAnotherDeed("Delete", asked: "delete"), "the step said so, and was judged by it")
        XCTAssertFalse(DropdownPolicy.isAnotherDeed("Pro plus", asked: "Pro"))
        XCTAssertTrue(DropdownPolicy.mayTake("Delete", asked: "delete", mayChoose: { _ in false }), "judged with the step")
        XCTAssertTrue(DropdownPolicy.mayTake("Pro plus", asked: "Pro", mayChoose: { _ in true }))
        XCTAssertFalse(DropdownPolicy.mayTake("Pro plus", asked: "Pro", mayChoose: { _ in false }))
        XCTAssertFalse(DropdownPolicy.mayTake("Save as PDF", asked: "PDF", mayChoose: { _ in true }))
        XCTAssertFalse(DropdownPolicy.mayTake("Pro " + String(repeating: "x", count: 56), asked: "Pro", mayChoose: { _ in true }), "cut short, so nobody knows how it ends")
    }

    func testWhatTheControlSaysAfterwards() {
        XCTAssertTrue(DropdownPolicy.says(["Large"], option: "Large"))
        XCTAssertTrue(DropdownPolicy.says(["", "Size: Large"], option: "Large"))
        XCTAssertFalse(DropdownPolicy.says(["Choose", "Size"], option: "Large"))
        XCTAssertFalse(DropdownPolicy.says([], option: "Large"))
        XCTAssertFalse(DropdownPolicy.says(["Room 12"], option: "Room 1"))
    }

    func testAControlThatSaysItsOptionInOtherWords() {
        let short = DropdownPolicy.toldOtherwise(option: "Three people", what: "\"Guests\"", was: ["2", "Guests"], reads: "3")
        XCTAssertTrue(short.ok && short.detail.hasPrefix(DropdownPolicy.chose) && short.detail.contains("now reads \"3\""), short.detail)
        let same = DropdownPolicy.toldOtherwise(option: "Three people", what: "\"Guests\"", was: ["2", "Guests"], reads: "2")
        XCTAssertTrue(!same.ok && same.detail.contains("but \"Guests\" says \"2\""), same.detail)
        XCTAssertFalse(DropdownPolicy.toldOtherwise(option: "Three people", what: "\"Guests\"", was: ["2"], reads: "").ok)
    }

    func testWhichControlsAreLists() {
        func isList(_ role: String, popup: Bool = false, editable: Bool = false, web: Bool = false) -> Bool {
            DropdownPolicy.isDropdown(role: role, hasPopup: popup, isEditable: editable, inWebPage: web)
        }
        XCTAssertTrue(isList("AXPopUpButton"))
        XCTAssertTrue(isList("AXMenuButton"))
        XCTAssertTrue(isList("AXComboBox", web: true))
        XCTAssertTrue(isList("AXButton", popup: true, web: true))
        XCTAssertFalse(isList("AXButton", web: true))
        // Fields to type in: a search box with suggestions, and the Mac's own combo box.
        XCTAssertFalse(isList("AXComboBox", popup: true, editable: true, web: true))
        XCTAssertFalse(isList("AXComboBox"))
        XCTAssertFalse(isList("AXTextField", popup: true))
    }

    func testWhatTakesText() {
        XCTAssertTrue(DropdownPolicy.takesText(hasEditableAncestor: true, cursorLine: nil))
        XCTAssertTrue(DropdownPolicy.takesText(hasEditableAncestor: false, cursorLine: 0), "a field in Safari")
        XCTAssertFalse(DropdownPolicy.takesText(hasEditableAncestor: false, cursorLine: nil), "a list in Safari")
        XCTAssertFalse(DropdownPolicy.takesText(hasEditableAncestor: false, cursorLine: NSNotFound), "a list in Chrome")
    }

    func testTheReasonsSayThatNothingWasChosenAndNameTheOptions() {
        let none = DropdownPolicy.noneDetail(asked: "Huge", options: (1...28).map { "Size \($0)" })
        XCTAssertTrue(none.contains("nothing was chosen") && none.contains("\"Size 20\"") && none.contains("8 more"), none)
        XCTAssertFalse(none.contains("Size 21"), none)
        // Of a long list, those that share the most words with what was asked for go first.
        let zones = DropdownPolicy.noneDetail(asked: "New York time", options: (1...60).map { "Zone \($0)" } + ["New Delhi", "Eastern Time - New York"])
        XCTAssertTrue(zones.contains("It has \"Eastern Time - New York\", \"New Delhi\", \"Zone 1\"") && zones.contains("and 42 more"), zones)
        XCTAssertTrue(DropdownPolicy.noneDetail(asked: "Huge", options: []).contains("nothing was chosen"))
        let several = DropdownPolicy.severalDetail(asked: "New", options: ["New Zealand", "New Caledonia"])
        XCTAssertTrue(several.contains("nothing was chosen") && several.contains("New Caledonia"), several)
        XCTAssertTrue(DropdownPolicy.needsPressDetail(option: "Delete all").contains("nothing was chosen"))
    }
}
