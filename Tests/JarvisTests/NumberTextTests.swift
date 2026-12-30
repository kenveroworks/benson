import XCTest
@testable import JarvisCore

/// Numbers as fields show them. The same cases are in NumberTextTests.cs.
final class NumberTextTests: XCTestCase {
    func testANumberAndNothingElse() {
        for text in ["3", " 3\n", "-2.5", "\u{2212}5", ".5", "1,5", "1234.5", "1,234.50", "1.234.567,8"] { XCTAssertTrue(NumberText.isPlain(text), text) }
        for text in ["", nil, "-", "three", "1 cm", "1-2", "14:30", "2027-07-05", "05.07.2027"] { XCTAssertFalse(NumberText.isPlain(text), text ?? "nil") }
    }

    func testItHoldsTheNumber() {
        for (shown, typed, holds) in [
            ("07", "7", true),
            ("7", "07", true),
            ("27", "7", false),
            ("7", "27", false),
            ("2027", "2027", true),
            ("0002", "2027", false), // it is still being typed
            ("28 pt", "28", true),
            ("28", "28 pt", true),
            ("28", "28\n", true),
            ("$ 7", "7", true),
            ("100 %", "100%", true),
            ("-1.50 cm", "-1.5 cm", true),
            ("0.39\"", "1 cm", false),
            ("1\"", "1 cm", false),
            ("0,50", "0.5", true),
            ("5", "0.5", false),
            ("25", "2.5", false), // the field left the point out
            ("0.05", "5", false),
            ("1,234", "1234", true),
            ("1.234", "1234", true),
            ("1.234.567", "1234567", true),
            ("12.34", "1234", false),
            ("1,234.50", "1234.5", true),
            ("1.234,50", "1234.5", true),
            ("1234.50", "1,234.5", true),
            ("1,234.00", "1,234", true),
            ("1234", "1,234", false), // it can have been a decimal
            ("1 234", "1234", true),
            ("1\u{202F}234", "1234", true),
            ("1\u{2019}234.5", "1234.5", true),
            // Two fields.
            ("27\t2027", "272027", false),
            // The boxes of a week, one after the other.
            ("27 2027", "27/2027", true),
            ("5", "-5", false),
            ("\u{2212}5", "-5", true),
            (".5", "0.5", true),
            ("0", "00", true),
            ("\u{0660}\u{0667}", "7", true), // 07 as it is written in Arabic
            ("March", "March", true),
            ("March", "mar", true),
            ("PM", "p", true),
            ("March", "3", false),
            ("03", "March", false),
            ("14:30", "14:30", true),
            ("02:30 PM", "2:30 pm", true),
            ("14:30", "4:30", false),
            ("07", "07/05/2027", false),
            ("01/01/2000 14:30", "14:30", true),
            ("12", "1-2", false), // the field left the sign out
            ("", "7", false),
            (nil, "7", false),
            ("0", "", false),
        ] as [(String?, String, Bool)] {
            XCTAssertEqual(NumberText.holds(shown, typed), holds, "\(typed) in \(shown ?? "nil")")
        }
    }

    func testWhatItTook() {
        for (typed, was, now, isInPage, took) in [
            ("3", "2", "3", true, true),
            ("28", "12 pt", "28 pt", false, true),
            ("3", "2", "2", false, false), // it did nothing
            ("3", "2", "23", true, false),
            ("31", nil, "03", true, false),
            ("100", "5", "50", false, false), // no more than 50 fit in
            ("3", "2", "", true, false),
            ("3", nil, "March", true, true),
            ("3", "2", "--", true, false),
            ("abc", "5", "5", true, false),
            ("abc", nil, "", true, false),
            ("three", "5", "ee", true, false),
            ("three", "5", "5ee", true, false),
            ("March", nil, "03", false, true),
            ("March", nil, "03", true, false),
            ("1 cm", "0.55\"", "0.39\"", false, true),
            ("1 cm", "0.55\"", "0.39\"", true, false),
            ("10 cm", "5 pt", "10 pt", false, false),
            ("1-2", nil, "12", false, false),
            ("3", "2", nil, true, nil),
        ] as [(String, String?, String?, Bool, Bool?)] {
            XCTAssertEqual(NumberText.took(typed, was: was, now: now, isInPage: isInPage), took, "\(typed): \(was ?? "nil") to \(now ?? "nil")")
        }
    }

    func testWhatStandsInTheOldNumber() {
        for (typed, was, now, isMixed) in [
            ("3", "2", "23", true),
            ("3", "2", "32", true),
            ("3", "25", "235", true),
            ("3", "2 pt", "23 pt", true),
            ("3", "3", "33", true),
            ("3", "2", "3", false),
            ("31", nil, "03", false),
            ("100", "5", "50", false),
            ("abc", "5", "5abc", false),
            ("3", "2", nil, false),
        ] as [(String, String?, String?, Bool)] {
            XCTAssertEqual(NumberText.isMixed(typed, was: was, now: now), isMixed, "\(typed): \(was ?? "nil") to \(now ?? "nil")")
        }
    }

    /// Several boxes in a row, as for a week, a date, a time or a code.
    func testInWhichBoxATextEnds() {
        for (typed, boxes, last) in [
            ("27/2027", ["27", "2027"], 1),
            ("27/2027", ["27", "2027", "5"], 1),
            ("27/2027", ["27", "0202"], nil), // it is still being typed
            ("27/2027", ["27", nil], nil),
            ("272027", ["27", "2027"], 1),
            ("052027", ["5", "2027"], 1),
            ("14042027", ["14", "4", "2027"], 2),
            ("1400", ["14", "0"], 1),
            ("1400", ["14", ""], nil),
            ("272027", ["27", "202"], nil),
            // One number that a box has torn apart.
            ("31", ["3", "1"], nil),
            ("2027", ["20", "2", "7"], nil),
            ("100", ["10", "0"], nil),
            ("345", ["3", "4", "5"], nil),
            ("4071", ["4", "0", "7", "1", ""], 3), // a code
            ("4071", ["4", "0", "7"], nil),
            ("4071", ["4", "0", "71", "1"], nil),
            ("27", ["27", "2027"], nil), // all of it is in the first one
            ("-1430", ["14", "30"], nil),
            ("March 2027", ["March", "2027"], 1),
            ("three", ["3", "2027"], nil),
        ] as [(String, [String?], Int?)] {
            XCTAssertEqual(NumberText.lastPart(of: typed, in: boxes), last, "\(typed) in \(boxes)")
        }
    }

    func testItIsSaidWhatIsThereInstead() {
        XCTAssertEqual(NumberText.told("3", "X", now: "23", behind: true), "typed \"3\", but X shows \"23\", so what comes behind it was not typed")
        XCTAssertEqual(NumberText.told("abc", "X", now: "5"), "typed \"abc\", but X shows \"5\"")
        XCTAssertEqual(NumberText.told("abc", "X", now: " "), "typed \"abc\", but X is empty")
    }
}
