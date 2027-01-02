import XCTest
@testable import JarvisCore

/// Runs the examples that the Windows and Linux tests run too: `Tests/Shared/list-dates.json`.
final class ListDatesTests: XCTestCase {
    func testEveryDateAndTimeInTheSharedExamplesIsChosenAsWritten() throws {
        let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().appendingPathComponent("Shared/list-dates.json")
        let all = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any])
        let cases = try XCTUnwrap(all["cases"] as? [[String: Any]])
        XCTAssertGreaterThan(cases.count, 40)
        for c in cases {
            let wanted = try XCTUnwrap(c["wanted"] as? String), options = try XCTUnwrap(c["options"] as? [String])
            let languages = ["en_US_POSIX"] + [c["language"] as? String].compactMap { $0 }, about = "\"\(wanted)\" in \(options.joined(separator: ", "))"
            let choice = ListDates.choose(wanted, from: options, languages: languages)
            XCTAssertEqual(choice.map { options[$0.index] }, c["chosen"] as? String, about)
            if let choice { XCTAssertEqual(choice.isCertain, c["certain"] as? Bool, about) }
            // The order of a list changes nothing.
            let back = Array(options.reversed())
            XCTAssertEqual(ListDates.choose(wanted, from: back, languages: languages).map { back[$0.index] }, c["chosen"] as? String, about + ", backwards")
        }
    }

    func testAnOptionThatFitsByItsNameComesFirst() {
        XCTAssertEqual(DropdownPolicy.option(for: "3:00 PM", in: ["15:00", "3:00 PM (last one)"]), .one(1))
        XCTAssertEqual(DropdownPolicy.option(for: "3:00 PM", in: ["14:00", "15:00"]), .one(1))
        XCTAssertEqual(DropdownPolicy.option(for: "3:00 PM", in: ["15:00", "15:00"]), .several([0, 1]), "two of one name: neither")
        XCTAssertEqual(DropdownPolicy.option(for: "3:00", in: ["03:00", "15:00"]), .none)
    }

    func testWhatTheRestOfTheListCanChangeIsNotSure() {
        XCTAssertTrue(DropdownPolicy.isSurely("15:00", asked: "3:00 PM"))
        XCTAssertFalse(DropdownPolicy.isSurely("15:00", asked: "3:00"))
        XCTAssertFalse(DropdownPolicy.isSurely("03/04/2027", asked: "3 April 2027"))
        XCTAssertFalse(DropdownPolicy.isSurely("15:00", asked: "4:00 PM"))
    }
}
