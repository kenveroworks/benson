import CoreGraphics
import XCTest
@testable import JarvisCore

/// What is typed into number fields, with made-up fields. The same examples as in `LoopTests.Numbers.cs`.
final class NumberTypingTests: XCTestCase {
    /// Number fields in a row. Each keeps its old number when the keyboard comes there, and puts what is typed behind it
    /// unless all of it is marked.
    private final class Fields {
        var holds: [String?]
        /// Which one has the keyboard. nil: something else.
        var at: Int? = 0
        /// What a field makes of a text, and how long that takes.
        var takes: (String) -> String = { $0 }
        var takesMs = 30
        /// The boxes of a week: digits only, each takes so many and passes the keyboard on then, and begins anew.
        var lengths: [Int]?
        private(set) var typed: [Bool] = []
        private(set) var ms = 0
        private var due: [(ms: Int, what: () -> Void)] = []

        init(_ holds: String?...) { self.holds = holds }

        private func type(_ text: String, overAll: Bool) {
            typed.append(overAll)
            due.append((ms + takesMs, { [unowned self] in take(text, overAll: overAll) }))
        }

        private func take(_ text: String, overAll: Bool) {
            guard let at else { return }
            guard let lengths else {
                let made = takes(text)
                if !made.isEmpty { holds[at] = (overAll ? "" : holds[at] ?? "") + made }
                return
            }
            var here = at, digits = ""
            for digit in text where digit.isNumber && here < holds.count {
                digits.append(digit)
                holds[here] = String(Int(digits) ?? 0)
                if digits.count == lengths[here] { (here, digits) = (here + 1, "") }
            }
            self.at = min(here, holds.count - 1)
        }

        func put(_ text: String, overAll: Bool = false, isNamed: Bool = false, after before: NumberTyping.Before = .nothing, isInPage: Bool = true) -> NumberTyping.Made {
            NumberTyping(
                text: text, isInPage: isInPage, row: { self.holds }, type: { self.type(text, overAll: $0) },
                keyboard: { self.at.map { .box($0) } ?? .elsewhere }, nowMs: { self.ms },
                sleep: { [unowned self] in
                    ms += $0
                    let now = due.filter { $0.ms <= ms }
                    due.removeAll { $0.ms <= ms }
                    now.forEach { $0.what() }
                }
            ).run(overAll: overAll, isNamed: isNamed, after: before)
        }
    }

    func testWhatTheFieldShowsWasTaken() {
        for old in ["", "2", "3", "12"] {
            let field = Fields(old), made = field.put("3", overAll: true, isNamed: true)
            XCTAssertEqual(made, .init(took: true, holds: "3"), old)
            XCTAssertEqual(field.typed, [true], old)
        }
    }

    func testAWordThatTheFieldIgnoresIsNoticed() {
        for old in ["5", ""] {
            for isNamed in [true, false] {
                let field = Fields(old)
                field.takes = { $0.filter(\.isNumber) }
                XCTAssertEqual(field.put("three", overAll: isNamed, isNamed: isNamed), .init(took: false, holds: old), old)
            }
        }
        let small = Fields("5")
        small.takes = { _ in "50" }
        XCTAssertEqual(small.put("100", overAll: true, isNamed: true), .init(took: false, holds: "50"))
    }

    func testAFieldThatDoesNotTellIsNotWaitedForLong() {
        let field = Fields(nil)
        field.takes = { _ in "" }
        XCTAssertNil(field.put("3").took)
        XCTAssertLessThan(field.ms, 200)
    }

    /// With a key, and not with the mouse, the keyboard comes to a field in which the old number is still there.
    func testANumberBehindTheOldOneTakesItsPlace() {
        for old in ["2", "3", "12"] {
            let field = Fields(old)
            XCTAssertEqual(field.put("3"), .init(took: true, holds: "3", instead: old))
            XCTAssertEqual(field.typed, [false, true])
        }
    }

    func testWhatIsWrittenOnStaysThere() {
        let field = Fields("5")
        XCTAssertEqual(field.put("0", after: .wentToWriteOn), .init(took: true, holds: "50"))
        // The second number can have been for the next field, where the keyboard had not gone.
        let one = Fields("27")
        XCTAssertEqual(one.put("2027", after: .typed), .init(took: false, holds: "272027"))
        XCTAssertEqual(one.typed, [false], "nothing is wiped out")
    }

    func testWhatAnAppReckonsOverWasTaken() {
        for isInPage in [true, false] {
            let field = Fields("0.55 in")
            field.takes = { _ in "0.39 in" }
            XCTAssertEqual(field.put("1 cm", overAll: true, isNamed: true, isInPage: isInPage).took, !isInPage)
        }
    }

    /// "1000" that became "10" beside a "0" looks like two parts, and it is still the first box that has the keyboard.
    func testANumberThatIsCutOffIsSaidWhateverTheNextFieldHolds() {
        let field = Fields("5", "0")
        field.takes = { String($0.prefix(2)) }
        XCTAssertEqual(field.put("1000", overAll: true, isNamed: true), .init(took: false, holds: "10"))
    }

    private func week(_ holds: String...) -> Fields {
        let week = Fields()
        (week.holds, week.lengths) = (holds, [2, 4])
        return week
    }

    func testTheBoxesOfAWeek() {
        for old in [["", ""], ["50", "2025"], ["27", "2027"]] {
            for text in ["27/2027", "272027"] {
                let week = week(old[0], old[1])
                XCTAssertEqual(week.put(text), .init(took: true, holds: "2027", box: 1), "\(text) over \(old)")
                XCTAssertEqual(week.holds, ["27", "2027"])
            }
        }
        XCTAssertEqual(week("50", "2025").put("July"), .init(took: false, holds: "50"))
    }

    func testABoxThatPassedTheKeyboardOnIsNotAskedForTheNextNumber() {
        for old in [["", ""], ["50", "2025"]] {
            let week = week(old[0], old[1])
            XCTAssertEqual(week.put("27").took, true, "\(old)")
            XCTAssertEqual(week.at, 1)
            // The app had not said yet that the keyboard had gone on, so it is still looked for in the first box.
            XCTAssertEqual(week.put("2027", after: .typed), .init(took: true, holds: "2027", box: 1), "\(old)")
            XCTAssertEqual(week.holds, ["27", "2027"])
        }
        let other = week("50", "2025")
        other.at = 1
        XCTAssertEqual(other.put("2027", isNamed: true), .init(took: false, holds: "50"), "it was for the first one")
    }

    func testATextThatWentElsewhereSaysNothingAboutTheField() {
        let field = Fields("2")
        field.at = nil
        XCTAssertNil(field.put("Ada").took)
        XCTAssertEqual(field.put("Ada", isNamed: true).took, false, "it was for this very field")
    }

    func testWhatComesBehindTheNumberWaitsForIt() {
        for (text, inside, behind) in [
            ("3", "3", ""), (" 3 ", "3", ""), ("1 cm", "1 cm", ""), ("3\n", "3", "\n"), ("3 \t", "3", "\t"), ("three\n\n", "three", "\n\n"),
            ("3\t4", "3", "\t4"), ("27\r\n2027", "27", "\r\n2027"),
        ] {
            XCTAssertEqual(NumberTyping.split(text)?.inside, inside, text)
            XCTAssertEqual(NumberTyping.split(text)?.behind, behind, text)
        }
        // These are for another field.
        for text in ["", " \n", "\t3"] { XCTAssertNil(NumberTyping.split(text)?.inside, text) }
    }

    func testBoxesInARow() {
        let boxes = [(100, 0, 20), (125, 0, 40), (600, 0, 20), (100, 40, 20)].map { CGRect(x: $0.0, y: $0.1, width: $0.2, height: 20) }
        XCTAssertEqual(NumberTyping.row(of: 1, in: boxes), [0, 1])
        XCTAssertEqual(NumberTyping.row(of: 0, in: boxes), [0, 1])
        XCTAssertEqual(NumberTyping.row(of: 2, in: boxes), [2], "too far away")
        XCTAssertEqual(NumberTyping.row(of: 3, in: boxes), [3], "in the row below")
        XCTAssertEqual(NumberTyping.row(of: 0, in: [.null, .null]), [0], "no place is told")
    }

    /// Browsers tell their numbers with seven digits.
    func testHowANumberReads() {
        for (number, typed, reads) in [
            (3, "07", "3"), (3, "03", "03"), (3, "three", "3"), (Double(Float(0.1)), "0.1", "0.1"), (Double(Float(0.1)), "7", "0.1"), (12.75, "", "12.75"), (-2.5, "3", "-2.5"),
            (Double(Float(20270705)), "20270705", "20270705"),
        ] as [(Double, String, String)] {
            XCTAssertEqual(NumberTyping.text(number, typed: typed), reads, "\(number)")
        }
    }
}
