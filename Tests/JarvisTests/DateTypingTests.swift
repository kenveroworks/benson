import XCTest
@testable import JarvisCore

/// What is typed while a box of a date field has the keyboard, without an app. The same tables as in `DateTypingTests.cs`.
final class DateTypingTests: XCTestCase {
    /// "MDYhma" are the boxes of a field for a day and a time with AM and PM.
    private func parts(_ letters: String) -> [DatePart] {
        letters.map { ["Y": .year, "M": .month, "D": .day, "h": .hour, "m": .minute, "s": .second, "a": .half][$0]! }
    }

    /// What the text comes to, and behind a "+" what is typed after it. `field`: empty when nobody knows what its boxes are for.
    private func typed(_ text: String, _ field: String, at: Int? = 0, only: [DatePart: ClosedRange<Int>] = [:]) -> String {
        let parts = parts(field), boxes = parts.map { DateField.Box(number: 0, says: "0", range: only[$0]) }
        guard let (typed, behind) = DateField.typed(text, at: at, boxes: boxes, parts: field.isEmpty ? nil : parts, what: "X") else { return "as it is" }
        let told = switch typed {
        case .date(let date, let inOrder): date.text + (inOrder ? "" : " as written")
        case .parts(let numbers): numbers.map(String.init).joined(separator: "|")
        case .refused(let why): why
        }
        return told + (behind.isEmpty ? "" : "+\(behind)")
    }

    func testDigitsForAllBoxesAreADateInTheirOrder() {
        for (text, field, date) in [
            ("05012027", "MDY", "2027-05-01"), ("05012027", "DMY", "2027-01-05"), ("20270501", "YMD", "2027-05-01"), ("052027", "MY", "2027-05"), ("202705", "YM", "2027-05"),
            ("1430", "hm", "14:30"), ("0000", "hm", "00:00"), ("143020", "hms", "14:30:20"), ("14.30", "hm", "14:30"), ("0230PM", "hm", "14:30"), ("1430", "hma", "14:30"), ("0030", "hma", "00:30"),
            ("0230PM", "hma", "14:30"), ("0230 p.m.", "hma", "14:30"), ("1200am", "hma", "00:00"), ("1200PM", "hma", "12:00"), ("0230PM", "ahm", "14:30"), ("02\t30\tPM", "hma", "14:30"),
            ("050120270230PM", "MDYhma", "2027-05-01 14:30"), ("050120271430", "MDYhm", "2027-05-01 14:30"), ("143005012027", "hmDMY", "2027-01-05 14:30"), ("05\t01\t2027\t02\t30\tPM", "MDYhma", "2027-05-01 14:30")
        ] {
            // They would have no place in only some of the boxes, so it does not matter which one has the keyboard.
            for at in [0, 1, nil] { XCTAssertEqual(typed(text, field, at: at), date, "\(text) in \(field)") }
        }
    }

    func testDigitsThatAreOnlyOneDateKeepThatMeaning() {
        for (text, date) in [("25122027", "2027-12-25"), ("12252027", "2027-12-25"), ("20271225", "2027-12-25"), ("20101112", "2010-11-12"), ("12/25/27", "2027-12-25"), ("5/5/27", "2027-05-05")] {
            for field in ["MDY", "DMY", "YMD", "MDYhma", ""] {
                XCTAssertTrue([date, "\(date) as written"].contains(typed(text, field)) || field == "MDYhma" && typed(text, field) == "12|25|2027", "\(text) in \(field): \(typed(text, field))")
            }
        }
        XCTAssertEqual(typed("25122027", "MDY"), "2027-12-25 as written")
        XCTAssertEqual(typed("25122027", "DMY"), "2027-12-25")
        for field in ["DMY", "DMYhm"] { XCTAssertEqual(typed("20101112", field), "2010-11-12 as written", "nobody means the year 1112") }
        for text in ["2027-05-01", "5 July 2027", "2:30 PM", "02:30", "05/01/2027"] { XCTAssertTrue(typed(text, "MDY", at: 2).hasSuffix(" as written"), text) }
    }

    func testPartsGoFromBoxToBox() {
        for (text, field, at, numbers) in [
            ("05", "MDY", 0, "5"), ("5", "MDY", 1, "5"), (" 05 ", "MDY", 0, "5"), ("05/", "MDY", 0, "5"), ("2027", "MDY", 2, "2027"), ("0501", "MDY", 0, "5|1"), ("5/1", "MDY", 0, "5|1"), ("012027", "MDY", 1, "1|2027"), ("1\t2027", "MDY", 1, "1|2027"),
            ("202705", "YMD", 0, "2027|5"), ("0230", "hma", 0, "2|30"), ("30PM", "hma", 1, "30|1"), ("30\tam", "hma", 1, "30|0"), ("0230PM", "MDYhma", 3, "2|30|1"), ("05012027", "MDYhma", 0, "5|1|2027"), ("12", "hma", 0, "12"), ("00", "hm", 0, "0")
        ] {
            XCTAssertEqual(typed(text, field, at: at), numbers, "\(text) in \(field)")
        }
    }

    func testANumberThatABoxCannotHaveIsNotTyped() {
        func takes(_ what: String, _ text: String) -> String { "The \(what), so \"\(text)\" was not typed." }
        for (text, field, at, what) in [
            ("45", "MDY", 0, "month takes 1 to 12"), ("25", "MDY", 0, "month takes 1 to 12"), ("0", "MDY", 0, "month takes 1 to 12"), ("45/", "MDY", 0, "month takes 1 to 12"), ("32", "MDY", 1, "day takes 1 to 31"),
            ("27", "MDY", 2, "year takes 1000 to 9999"), ("24", "hm", 0, "hour takes 0 to 23"), ("13", "hma", 0, "hour takes 1 to 12"), ("60", "hm", 1, "minute takes 0 to 59"), ("60", "hms", 2, "second takes 0 to 59"),
            ("0545", "MDY", 0, "day takes 1 to 31"), ("45012027", "MDY", 0, "month takes 1 to 12"), ("45\t01\t2027", "MDY", 0, "month takes 1 to 12"), ("2530", "hma", 0, "hour takes 1 to 12"), ("1330PM", "hma", 0, "hour takes 1 to 12"), ("0260PM", "hma", 0, "minute takes 0 to 59"),
            // Safari would put all of it into the one box, and "05/07/27" can be two days.
            ("2027", "MDY", 1, "day takes 1 to 31"), ("501", "MDY", 0, "month takes 1 to 12"), ("05/07/27", "MDY", 0, "year takes 1000 to 9999"), ("25/12/27", "DMY", 0, "year takes 1000 to 9999")
        ] {
            XCTAssertEqual(typed(text, field, at: at), takes(what, text), "\(text) in \(field)")
        }
        // A page can allow less.
        XCTAssertEqual(typed("25", "MDY", at: 1, only: [.day: 10...20]), takes("day takes 10 to 20", "25"))
        XCTAssertEqual(typed("2026", "MDY", at: 2, only: [.year: 2027...2027]), takes("year takes only 2027", "2026"))
        XCTAssertEqual(typed("15", "MDY", at: 1, only: [.day: 10...20, .year: 1...275_760]), "15")
        XCTAssertEqual(typed("0830", "hm", only: [.hour: 9...17]), takes("hour takes 9 to 17", "0830"))
        XCTAssertEqual(typed("1430", "hma", only: [.hour: 1...12]), "14:30")
        XCTAssertEqual(typed("27", "MDY", at: 2, only: [.year: 1...275_760]), takes("year takes 1000 to 9999", "27"))
    }

    func testWhatIsNoDateInTheseBoxesIsNotTyped() {
        for (text, field, at) in [("02312027", "MDY", 0), ("02312027", "MDYhm", 0), ("5551234567", "MDY", 0), ("555 123 4567", "MDY", 0), ("5012027", "MDY", 0), ("0501PM", "MDY", 0), ("202705010230", "YMDahm", 0)] {
            XCTAssertEqual(typed(text, field, at: at), DateField.notADateDetail("X", text), "\(text) in \(field)")
        }
        for (text, field, at) in [("Hotel", "MDY", 0), ("", "MDY", 0), ("-5", "MDY", 0), ("Room 12", "MDY", 0), ("5 rooms", "MDY", 0), ("\t05", "MDY", 0), ("05", "MDY", nil), ("PM", "hma", 2), ("05", "hma", 2), ("05", "", 0), ("05012027", "", 0)] {
            XCTAssertEqual(typed(text, field, at: at), "as it is", "\(text) in \(field)")
        }
    }

    func testWhatComesBehindIsKept() {
        for (text, field, told) in [
            ("05012027\t", "MDY", "2027-05-01+\t"), ("05012027\tHotel\n", "MDY", "2027-05-01+\tHotel\n"), ("2027-05-01\t", "MDY", "2027-05-01 as written+\t"), ("2027-05-01 \n ", "MDY", "2027-05-01 as written+\n "), ("\n2027-05-01", "MDY", "2027-05-01 as written"),
            ("2027-05-01\t14:30", "MDYhma", "2027-05-01 14:30 as written"), ("2027-05-01\n14:30\t5", "MDYhm", "2027-05-01 14:30 as written+\t5"), ("2027-05-01\t14:30", "MDY", "2027-05-01 as written+\t14:30"), ("2027-05-01\t", "MDYhm", "2027-05-01 as written+\t"),
            ("05\t01\t2027\t05\t08\t2027", "MDY", "2027-05-01+\t05\t08\t2027"), ("14\t30\t2\t1", "hm", "14:30+\t2\t1"), ("25\t12\t2027\t26\t12\t2027", "", "2027-12-25 as written+\t26\t12\t2027"),
            ("05012027\t06022027", "MDY", "2027-05-01+\t06022027"), ("0230\t0345\t", "hm", "02:30+\t0345\t"), ("25122027\t26122027", "", "2027-12-25 as written+\t26122027"), ("2027\t05\t01", "MDY", "2027-05-01 as written"),
            ("05\t01\t2027\r\n", "MDY", "2027-05-01+\r\n"), ("05\t", "MDY", "5+\t"), ("05\t\t2027", "MDY", "5+\t\t2027"), ("05\t12 rooms", "MDY", "5+\t12 rooms"), ("0230\tPM\t", "hma", "14:30+\t"), ("25122027\n", "", "2027-12-25 as written+\n")
        ] {
            XCTAssertEqual(typed(text, field), told, text)
        }
        for text in ["05", "05012027\tHotel", "2027-05-01", "25/12/27", "0230PM"] { XCTAssertTrue(DateField.mayBeTyped(text), text) }
        for text in ["Hotel", "", "\t05", "Room 12", "PM"] { XCTAssertFalse(DateField.mayBeTyped(text), text) }
    }

    func testAFullBoxIsDone() {
        func isDone(_ typed: String, _ part: DatePart, _ next: String, behind: DatePart? = nil) -> Bool {
            DateField.isDone(typed, part, takes: DateField.range(of: part), before: next, behind: behind)
        }
        for (typed, part, next) in [
            ("05", .month, "01"), ("05", .month, "1"), ("5", .month, "01"), ("5", .month, "1"), ("1", .month, "05"), ("05", .month, "012027"), ("05", .month, "01\t2027"), ("05/", .month, "01"), ("01", .day, "2027"), ("1", .day, "2027"),
            ("2027", .year, "05"), ("02", .hour, "30"), ("02", .hour, "30PM"), ("01", .half, "02")
        ] as [(String, DatePart, String)] {
            XCTAssertTrue(isDone(typed, part, next), "\(typed), then \(next)")
        }
        XCTAssertTrue(isDone("30", .minute, "PM", behind: .half))
        XCTAssertFalse(isDone("30", .minute, "PM"), "no box takes a word")
        for next in ["Room 12", "\tPM", "\n", ""] { XCTAssertFalse(isDone("30", .minute, next, behind: .half), next) }
        // The same once more, a Tab that goes on by itself, and what makes one number of the two.
        for (typed, part, next) in [("05", .month, "05"), ("05", .month, " 05"), ("2027", .year, "2027"), ("05", .month, "\t01"), ("1", .month, "2"), ("3", .day, "1"), ("0", .month, "5")] as [(String, DatePart, String)] {
            XCTAssertFalse(isDone(typed, part, next), "\(typed), then \(next)")
        }
    }

    func testTheSignsBetweenTheBoxesTellADayFromATime() {
        func kinds(_ boxes: String, _ signs: String) -> [DatePart]? { DateField.parts(isHalf: boxes.map { $0 == "a" }, signs: signs, order: parts("DMY")) }
        for (boxes, signs, field) in [
            ("111", "//", "DMY"), ("111", ". . ", "DMY"), ("111", "::", "hms"), ("11", ":", "hm"), ("11", ".", "hm"), ("11a", ": ", "hma"), ("a11", " :", "ahm"), ("111a", ":: ", "hmsa"),
            ("11111a", "//, : ", "DMYhma"), ("11111", ": //", "hmDMY"), ("111111", "// ::", "DMYhms")
        ] {
            XCTAssertEqual(kinds(boxes, signs), parts(field), "\(boxes) \(signs)")
        }
        for (boxes, signs) in [("111", ""), ("111", " "), ("1", ":"), ("1111", "//:"), ("1aa1", ":")] { XCTAssertNil(kinds(boxes, signs), "\(boxes) \(signs)") }
    }

    func testSaysItInTheSameWords() {
        XCTAssertEqual(DateField.typedDetail([5, 1, 2027], parts("MDY")), "typed 05 into the month, 01 into the day and 2027 into the year")
        XCTAssertEqual(DateField.typedDetail([30, 1], parts("ma")), "typed 30 into the minute and PM into the half of the day")
        XCTAssertEqual(DateField.filledDetail(.year, "10"), "The year is filled in and still has the keyboard, so \"10\" was not typed. Press the field it is for first.")
    }
}
