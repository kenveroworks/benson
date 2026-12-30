import XCTest
@testable import JarvisCore

/// What an empty field shows in grey. The same cases are in FieldHintTests.cs.
final class FieldHintTests: XCTestCase {
    func testAHintIsToldWhenItSaysMoreThanTheName() {
        for (shown, name, hint) in [
            ("dd/mm/yyyy", "Arrival", "dd/mm/yyyy"),
            (" 0.00\n", "Price", "0.00"),
            ("such as  Oslo", "City", "such as Oslo"),
            ("Search the web", "Search", "Search the web"),
            ("Search", "Search", nil),
            ("dd/mm/yyyy", "Arrival (dd/mm/yyyy)", nil),
            ("--", "Week", nil),
            ("", "City", nil),
            ("the \"short\" name", "Name", nil),
            ("Write here what the driver has to know about the way", "Remarks", nil),
        ] as [(String, String, String?)] {
            XCTAssertEqual(FieldHint.of(shown, name: name), hint, "\(shown) in \(name)")
        }
        XCTAssertNil(FieldHint.of(nil, name: "City"))
    }

    func testAZeroBesideAMaskIsAnEmptyBox() {
        for (number, shown, isEmpty) in [
            ("0", "--", true), ("0", "yyyy", true), ("0", " MM ", true), ("0", "TT", true),
            ("00", "--", false), ("7", "--", false), ("0", "Children", false), ("0", "0", false), ("0", "00", false), ("0", "", false),
        ] {
            XCTAssertEqual(FieldHint.isEmpty(number: number, shown: shown), isEmpty, "\(number) in \(shown)")
        }
        XCTAssertFalse(FieldHint.isEmpty(number: nil, shown: "--"))
        XCTAssertFalse(FieldHint.isEmpty(number: "0", shown: nil))
    }

    func testTheHintStandsInTheListAsAHint() {
        var field = AXNodeSnapshot(id: 5, role: "TextField", title: "Arrival", value: nil, x: 10, y: 20, w: 200, h: 24)
        field.hint = "dd/mm/yyyy"
        let line = field.compactLine(redactSecrets: true)
        XCTAssertTrue(line.contains("\"Arrival\" hint=\"dd/mm/yyyy\""), line)
        XCTAssertFalse(line.contains("val="), line)
        XCTAssertEqual(field.with(id: 7).hint, "dd/mm/yyyy")
    }
}
