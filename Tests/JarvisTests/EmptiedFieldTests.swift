import XCTest
@testable import JarvisCore

/// What is said about a field that was emptied. The same cases are in EmptiedFieldTests.cs.
final class EmptiedFieldTests: XCTestCase {
    func testItIsSaidWhatIsLeft() {
        for (was, left, isNumber, ok, says) in [
            ("Ada", "", false, true, "X is empty now"),
            ("Ada", " \n", false, true, "X is empty now"),
            ("Ada", "\u{200B}", false, true, "X is empty now"),
            (nil, "", false, true, "X is empty now"),
            ("Ada", nil, false, true, "emptied X. What is in it now cannot be read"),
            ("Ada", "Ada", false, false, "X still holds \"Ada\""),
            ("Ada and Grace", "and Grace", false, false, "X still holds \"and Grace\""),
            ("Ada", "Your name", false, true, "emptied X, which shows \"Your name\" now"),
            (nil, "Your name", false, true, "emptied X, which shows \"Your name\" now"),
            ("7", "0", true, true, "emptied X, which shows \"0\" now"),
            ("10", "0", true, true, "emptied X, which shows \"0\" now"),
            ("10 cm", "0 cm", true, true, "emptied X, which shows \"0 cm\" now"),
            ("10", "1", true, false, "X still holds \"1\""),
            ("10", "0", false, false, "X still holds \"0\""),
            ("7", "1", true, true, "emptied X, which shows \"1\" now"),
        ] as [(String?, String?, Bool, Bool, String)] {
            let told = EmptiedField.told("X", was: was, left: left, isNumber: isNumber)
            XCTAssertEqual(told.detail, says, "\(was ?? "nil") to \(left ?? "nil")")
            XCTAssertEqual(told.ok, ok, says)
        }
    }
}
