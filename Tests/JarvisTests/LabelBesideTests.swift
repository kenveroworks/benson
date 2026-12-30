import XCTest
@testable import JarvisCore

/// The same examples as in `ControlListTests.cs`.
final class LabelBesideTests: XCTestCase {
    private func at(_ id: Int, _ role: String, _ name: String, _ x: Int, _ y: Int, _ w: Int, _ h: Int = 16) -> AXNodeSnapshot {
        AXNodeSnapshot(id: id, role: role, title: name, value: nil, x: x, y: y, w: w, h: h)
    }

    /// Places as in the settings of a real program: the names stand in one column, the fields in another.
    func testAFieldWithoutANameIsCalledByTheWordsNextToIt() {
        let texts = [
            at(0, "StaticText", "Force window style:", 100, 100, 80), at(2, "StaticText", "Raise the window:", 100, 130, 120),
            at(7, "StaticText", "Folder", 100, 200, 60), at(9, "StaticText", "Notes", 100, 420, 60)
        ]
        let controls = [
            at(1, "ComboBox", "(unlabeled)", 300, 98, 150, 20), at(3, "PopUpButton", "(unlabeled)", 300, 128, 150, 20), at(4, "ComboBox", "(unlabeled)", 460, 128, 60, 20),
            at(5, "CheckBox", "Resize", 100, 160, 90), at(6, "TextField", "(unlabeled)", 300, 158, 150, 20), at(8, "TextField", "(unlabeled)", 104, 220, 200, 24),
            at(10, "TextArea", "(unlabeled)", 300, 300, 400, 250)
        ]
        let names = Dictionary(uniqueKeysWithValues: controls.map { ($0.id, LabelBeside.name(of: $0, controls: controls, texts: texts)) })
        XCTAssertEqual(names[1], "Force window style:")
        XCTAssertEqual(names[3], "Raise the window:")
        XCTAssertEqual(names[4], .some(nil), "another field stands in between")
        XCTAssertEqual(names[6], .some(nil), "what stands there is a control of its own")
        XCTAssertEqual(names[8], "Folder", "right above it")
        XCTAssertEqual(names[10], .some(nil), "a page to write on")
        XCTAssertEqual(controls.filter(LabelBeside.isNameless).map(\.id), [1, 3, 4, 6, 8, 10])
    }

    /// The same places as in `ControlListTests.cs`.
    func testWordsBelongToTheFieldTheyStandAt() {
        let field = at(1, "TextField", "Width in centimetres", 300, 200, 150, 24)
        func isIts(_ x: Int, _ y: Int, _ w: Int = 80, _ h: Int = 16, of control: AXNodeSnapshot? = nil) -> Bool { LabelBeside.belong(at(0, "StaticText", "Width", x, y, w, h), to: control ?? field) }
        XCTAssertTrue(isIts(100, 204), "in front of it")
        XCTAssertTrue(isIts(300, 180), "above it")
        XCTAssertTrue(isIts(300, 130), "above it, with a hint in between")
        XCTAssertTrue(isIts(290, 170, 200, 80), "around it")
        XCTAssertFalse(isIts(300, 90), "too far above it")
        XCTAssertFalse(isIts(300, 230), "below it")
        XCTAssertFalse(isIts(100, 180), "above it, in another column")
        XCTAssertFalse(isIts(470, 204), "behind it")
        XCTAssertTrue(isIts(330, 204, of: at(2, "CheckBox", "Width as in the picture", 300, 204, 20)), "a box to tick has its words behind it")
    }
}
