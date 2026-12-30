import XCTest
@testable import JarvisCore

final class DateFieldTests: XCTestCase {
    private let american: [DatePart] = [.month, .day, .year], european: [DatePart] = [.day, .month, .year]

    private func read(_ text: String, _ order: [DatePart]? = nil) -> String? { WrittenDate(text, order: order ?? american)?.text }

    func testReadsWhatSomebodyWrites() {
        for text in ["2027-07-05", "2027/7/5", " 2027-07-05 ", "7/5/2027", "07/05/2027", "July 5, 2027", "5 July 2027", "Jul 5 2027"] {
            XCTAssertEqual(read(text), "2027-07-05", text)
        }
        for text in ["5/7/2027", "05.07.2027", "05-07-2027"] { XCTAssertEqual(read(text, european), "2027-07-05", text) }
        XCTAssertEqual(read("25/12/2027"), "2027-12-25", "there is no month 25")
        XCTAssertEqual(read("12/25/2027", european), "2027-12-25")
        for (text, time) in [("14:30", "14:30"), ("2:30 pm", "14:30"), ("2:30 PM", "14:30"), ("2.30 p.m.", "14:30"), ("12 am", "00:00"), ("12pm", "12:00"), ("9am", "09:00"), ("08:05:09", "08:05:09")] {
            XCTAssertEqual(read(text), time, text)
        }
        for text in ["2027-07-05T14:30", "2027-07-05 14:30", "2027-07-05 2:30 PM", "7/5/2027, 14:30", "2027-07-05T14:30:00.000Z", "July 5, 2027 at 2:30 PM"] {
            XCTAssertEqual(read(text), "2027-07-05 14:30", text)
        }
    }

    func testReadsAMonth() {
        for text in ["2027-07", "07/2027", "7/2027", "July 2027", "Jul 2027"] { XCTAssertEqual(read(text), "2027-07", text) }
    }

    func testLeavesAloneWhatIsNoWholeDate() {
        for text in ["", "07", "2027", "July", "July 5", "7/5", "7/5/27", "2027-02-30", "2027-13-01", "2027-13", "13/2027", "25:10", "14:75", "13 pm", "next week", "Robin Vale", "call 555 123 4567", "1.2.3", "version 2027", String(repeating: "2027-07-05 ", count: 9)] {
            XCTAssertNil(read(text), text)
        }
    }

    /// The same table as in `DateFieldTests.cs`.
    func testAShortDateCountsOnlyWhenItIsClear() {
        let orders: [[DatePart]] = [american, european, [.year, .month, .day]]
        func short(_ text: String, _ order: [DatePart]) -> String? { WrittenDate(text, order: order, inField: true, thisYear: 2026)?.text }
        for (text, date) in [
            ("25122027", "2027-12-25"), ("12252027", "2027-12-25"), ("20271225", "2027-12-25"), ("20270705", "2027-07-05"), ("05052027", "2027-05-05"), ("31011999", "1999-01-31"),
            ("20101112", "2010-11-12"), (" 25122027 14:30", "2027-12-25 14:30"), ("12/25/27", "2027-12-25"), ("7/13/27", "2027-07-13"), ("5/5/27", "2027-05-05"), ("12/25/36", "2036-12-25"),
            ("2027-07-05", "2027-07-05"), ("July 5, 2027", "2027-07-05")
        ] {
            for order in orders { XCTAssertEqual(short(text, order), date, text) }
        }
        for text in [
            "25/12/27", "25.12.27", "25-12-27", "05/05/27", "30/02/27", "25/12/7",
            "07052027", "05/07/27", "5.7.27", "050727", "251227", "1430", "14.30", "12345678", "99999999", "01021213", "12/25/37", "12/25/85", "30/02/31", "7/27", "05", "2027", "5 July"
        ] {
            for order in orders { XCTAssertNil(short(text, order), text) }
        }
        // What is typed without a field that is named stays the keys that it is.
        for text in ["25122027", "20271225", "05052027", "12/25/27", "25.12.27", "5/5/27"] { for order in orders { XCTAssertNil(WrittenDate(text, order: order), text) } }
    }

    func testKnowsTheOrderOfALanguage() {
        XCTAssertEqual(DateField.order(in: "en-US"), american)
        XCTAssertEqual(DateField.order(in: "en-GB"), european)
        XCTAssertEqual(DateField.order(in: "de-DE"), european)
        XCTAssertEqual(DateField.order(in: "sv-SE"), [.year, .month, .day])
        XCTAssertEqual(DateField.order(in: "ja-JP"), [.year, .month, .day])
        XCTAssertEqual(DateField.orders(likely: european), [european, american, [.year, .month, .day]])
    }

    func testKnowsWhatEachBoxIsFor() {
        let day = WrittenDate("2027-07-05", order: american)!, time = WrittenDate("14:30", order: american)!, both = WrittenDate("2027-07-05 14:30", order: american)!
        func parts(_ boxes: String, _ wanted: WrittenDate) -> [DatePart]? { DateField.parts(isHalf: boxes.map { $0 == "a" }, wanted: wanted, order: european) }
        XCTAssertEqual(parts("111", day), european)
        XCTAssertEqual(parts("111", both), european, "a field for a day takes the day")
        XCTAssertEqual(parts("11", time), [.hour, .minute])
        XCTAssertEqual(parts("11a", both), [.hour, .minute, .half])
        XCTAssertEqual(parts("a11", time), [.half, .hour, .minute])
        XCTAssertEqual(parts("111a", time), [.hour, .minute, .second, .half])
        XCTAssertEqual(parts("11111a", both), european + [.hour, .minute, .half])
        XCTAssertEqual(parts("11111", day), european + [.hour, .minute])
        XCTAssertNil(parts("111", time), "a day is no time")
        XCTAssertNil(parts("11", day))
        XCTAssertNil(parts("1", day))
        XCTAssertNil(parts("", day))
        XCTAssertNil(parts("1aa1", time))
    }

    /// What Chrome tells of its boxes, for the fields of a page.
    private func boxes(_ all: (Int, String, ClosedRange<Int>)...) -> [DateField.Box] { all.map { .init(number: $0.0, says: $0.1, range: $0.2) } }

    func testABoxThatTellsItsNumbersNeedsNoGuess() {
        func parts(_ ranges: ClosedRange<Int>..., order: [DatePart]? = nil) -> [DatePart]? {
            DateField.parts(byRange: ranges.map { .init(number: 0, says: "0", range: $0) }, order: order ?? american)
        }
        let year = 1...275_760
        XCTAssertEqual(parts(1...12, 1...31, year), american)
        XCTAssertEqual(parts(1...31, 1...12, year), european, "whatever the language of the Mac")
        XCTAssertEqual(parts(year, 1...12, 1...31), [.year, .month, .day])
        XCTAssertEqual(parts(1...12, 0...59, 1...2), [.hour, .minute, .half])
        XCTAssertEqual(parts(1...2, 1...12, 0...59), [.half, .hour, .minute])
        XCTAssertEqual(parts(0...23, 0...59), [.hour, .minute])
        XCTAssertEqual(parts(0...23, 0...59, 0...59), [.hour, .minute, .second])
        XCTAssertEqual(parts(1...12, 1...31, year, 1...12, 0...59, 1...2), american + [.hour, .minute, .half])
        XCTAssertEqual(parts(1...12, year), [.month, .year])
        XCTAssertEqual(parts(5...9, 3...4, 2027...2028, order: european), european, "a page that allows a few days only")
        XCTAssertNil(parts(1...53, year), "a week")
        XCTAssertNil(parts(1...12))
        XCTAssertNil(DateField.parts(byRange: [.init(number: 0, says: "0"), .init(number: 0, says: "0"), .init(number: 0, says: "0")], order: american), "Safari does not tell")
    }

    func testReadsTheBoxesOfChrome() {
        let clock: [DatePart] = [.hour, .minute, .half]
        XCTAssertEqual(DateField.held(boxes((3, "03", 1...12), (4, "04", 1...31), (2027, "2027", 1...275_760)), parts: american)?.text, "2027-03-04")
        XCTAssertNil(DateField.held(boxes((3, "03", 1...12), (0, "0", 1...31), (2027, "2027", 1...275_760)), parts: american))
        XCTAssertEqual(DateField.held(boxes((2, "02", 1...12), (30, "30", 0...59), (2, "PM", 1...2)), parts: clock)?.text, "14:30")
        XCTAssertEqual(DateField.held(boxes((12, "12", 1...12), (0, "00", 0...59), (1, "AM", 1...2)), parts: clock)?.text, "00:00")
        XCTAssertEqual(DateField.held(boxes((12, "12", 1...12), (5, "05", 0...59), (2, "PM", 1...2)), parts: clock)?.text, "12:05")
        XCTAssertNil(DateField.held(boxes((0, "0", 1...12), (0, "0", 0...59), (0, "0", 1...2)), parts: clock))
        XCTAssertEqual(DateField.held(boxes((7, "July", 1...12), (2027, "2027", 1...275_760)), parts: [.month, .year])?.text, "2027-07")
    }

    func testAFieldTakesWhatItHasBoxesFor() {
        func fits(_ text: String, _ parts: [DatePart]) -> Bool { DateField.fits(WrittenDate(text, order: american)!, parts) }
        XCTAssertTrue(fits("2027-07-05", american))
        XCTAssertTrue(fits("2027-07-05", [.month, .year]))
        XCTAssertTrue(fits("2027-07", [.month, .year]))
        XCTAssertFalse(fits("2027-07", american), "the day is missing")
        XCTAssertFalse(fits("14:30", american))
        XCTAssertFalse(fits("2027-07-05", [.hour, .minute]))
        XCTAssertTrue(fits("14:30", american + [.hour, .minute]), "the day may be there already")
    }

    func testTypesEveryPartInFull() {
        let morning = WrittenDate("2027-07-05 00:05", order: american)!, noon = WrittenDate("12:00", order: american)!
        func typed(_ part: DatePart, _ wanted: WrittenDate, half: Bool = false) -> String? { DateField.number(part, of: wanted, hasHalf: half).map { DateField.digits($0, for: part) } }
        XCTAssertEqual([DatePart.month, .day, .year, .hour, .minute].map { typed($0, morning) }, ["07", "05", "2027", "00", "05"])
        XCTAssertEqual(typed(.hour, morning, half: true), "12")
        XCTAssertEqual(typed(.hour, noon, half: true), "12")
        XCTAssertEqual([morning, noon].map { DateField.number(.half, of: $0, hasHalf: true) }, [0, 1])
        XCTAssertNil(typed(.year, noon), "what was not said stays as it is")
    }

    func testAnEmptyFieldDoesNotHoldToday() {
        var says = "2027-07-05T00:00:00Z"
        func held(_ boxes: Int...) -> String? { DateField.held(ISO8601DateFormatter().date(from: says)!, boxes: boxes)?.text }
        XCTAssertNil(held(0, 0, 0), "it says midnight of today, and its boxes are empty")
        XCTAssertNil(held(0, 0))
        says = "2027-07-05T14:30:00Z"
        XCTAssertNil(held(0, 0, 0))
        XCTAssertNil(held(0, 0))
        XCTAssertNil(held(7, 5, 2027, 0, 0), "without its time it is not complete")
        XCTAssertNil(held(7, 0, 2027))
        XCTAssertEqual(held(7, 5, 2027), "2027-07-05")
        XCTAssertEqual(held(5, 7, 2027), "2027-07-05")
        XCTAssertEqual(held(5, 7, 2027, 14, 30), "2027-07-05 14:30")
        XCTAssertEqual(held(7, 5, 2027, 2, 30), "2027-07-05 14:30")
        says = "1970-01-01T14:30:00Z"
        XCTAssertEqual(held(2, 30), "14:30")
        XCTAssertEqual(held(14, 30), "14:30")
        XCTAssertNil(held(0, 0))
        says = "1970-01-01T00:00:00Z"
        XCTAssertEqual(held(0, 0), "00:00", "midnight")
    }

    func testSaysSoWhenTheFieldHoldsSomethingElse() {
        func told(_ wanted: String, _ holds: String?) -> Bool {
            DateField.detail("DateTimeArea \"Arrival\"", wanted: WrittenDate(wanted, order: american)!, holds: holds.map { WrittenDate($0, order: american)! }).ok
        }
        XCTAssertTrue(told("2027-07-05", "2027-07-05"))
        XCTAssertTrue(told("2027-07-05 14:30", "2027-07-05"), "it has no place for the time")
        XCTAssertTrue(told("14:30", "2027-07-05 14:30"), "the day was there before")
        XCTAssertFalse(told("2027-07-05", "2027-05-07"))
        XCTAssertFalse(told("2027-07-05", "0002-07-05"))
        XCTAssertFalse(told("14:30", "02:30"))
        XCTAssertFalse(told("2027-07-05", nil))
        XCTAssertTrue(told("2027-07-05", "2027-07"), "a field for a month")
        XCTAssertFalse(told("2027-07", "2027-08"))
    }

    func testALineBreakBehindADateIsToldApart() {
        func isBreak(_ text: String) -> Bool { DateField.isBreak(DateField.behind(text)) }
        for text in ["2027-07-05\n", "2027-07-05\r\n", "2027-07-05 \n ", "14:30\r"] { XCTAssertTrue(isBreak(text), text) }
        for text in ["2027-07-05", "\n2027-07-05", "2027-07-05 ", "", "2027-07-05\t", "2027-07-05\t\n"] { XCTAssertFalse(isBreak(text), text) }
        XCTAssertEqual(read("2027-07-05\n"), "2027-07-05")
        XCTAssertEqual(DateField.behindDetail("It is in", "\n", typed: true), "It is in, and the line break behind it was typed")
        XCTAssertEqual(DateField.behindDetail("It is in", "\n", typed: false), "It is in, but it does not have the keyboard, so the line break behind it was not typed")
        XCTAssertEqual(DateField.behindDetail("It is in", "\t", typed: true), "It is in, and the Tab behind it was typed")
        XCTAssertEqual(DateField.behindDetail("It is in", "\tHotel", typed: false), "It is in, but it does not have the keyboard, so what comes behind it was not typed")
    }

    func testATypedDateGoesToItsField() {
        func node(_ id: Int, _ role: String, _ title: String) -> AXNodeSnapshot { AXNodeSnapshot(id: id, role: role, title: title, value: nil, x: 0, y: id * 40, w: 120, h: 24) }
        let seen = [node(1, "TextField", "Name"), node(2, "DateTimeArea", "Arrival"), node(3, "DateTimeArea", "Departure"), node(4, "Incrementor", "Guests")]
        func field(_ text: String, _ name: String? = nil, id: Int? = nil, pressed: AXNodeSnapshot? = nil) -> Int? {
            TargetResolver.numberField(for: ActionStep(op: "type_text", id: id, text: text, label: name), pressed: pressed, in: seen)?.id
        }
        XCTAssertEqual(field("2027-07-05", "Arrival"), 2)
        XCTAssertEqual(field("2027-07-05", id: 3), 3)
        XCTAssertEqual(field("2027-07-05", pressed: seen[1]), 2)
        XCTAssertEqual(field("soon", "Departure"), 3, "the field tells what it takes")
        XCTAssertNil(field("07", pressed: seen[1]), "one part of it, typed by hand")
        XCTAssertNil(field("2027-07-05", "Name"))
        XCTAssertNil(field("2027-07-05", pressed: seen[0]), "a text field takes any text")
        XCTAssertEqual(field("3", "Guests"), 4)
        XCTAssertEqual(field("2027-07-05", "Guests"), 4, "and nowhere else: the field tells what it made of it")
        for role in ["DateTimeArea", "DateField", "TimeField", "AXDateField"] { XCTAssertTrue(DateField.isOne(role: role), role) }
        for role in ["TextField", "Incrementor", "", "SearchField"] { XCTAssertFalse(DateField.isOne(role: role), role) }
    }
}
