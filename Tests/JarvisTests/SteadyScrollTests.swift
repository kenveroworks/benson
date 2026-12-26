import XCTest
@testable import JarvisCore

/// "Keep scrolling" goes on until something ends it.
final class SteadyScrollTests: XCTestCase {
    func testKeepScrollingIsACommandOfItsOwn() {
        XCTAssertEqual(SteadyScroll.asked("Keep scrolling.", last: nil), .down)
        XCTAssertEqual(SteadyScroll.asked("Okay, just keep on scrolling please", last: nil), .down)
        XCTAssertEqual(SteadyScroll.asked("keep scrolling", last: .up), .up, "It goes on the way it went")
        XCTAssertEqual(SteadyScroll.asked("Keep scrolling down", last: .up), .down)
        XCTAssertEqual(SteadyScroll.asked("keep scrolling back up for me", last: .down), .up)
        // With more in it, the model decides.
        for command in ["Keep scrolling until you find the price", "Scroll down", "Why did you keep scrolling?", "keep going",
                        "keep scrolling while I read, slowly", "Don't keep scrolling", ""] {
            XCTAssertNil(SteadyScroll.asked(command, last: .down), command)
        }
    }

    /// One scroll and a stop is not what was asked for.
    func testTheLiveWordsLeaveItAlone() {
        for flow in [false, true] {
            XCTAssertNil(WakeAndSTTManager.parseLiveScroll(from: "Keep scrolling", lastDirection: .down, inScrollFlow: flow))
            XCTAssertNil(WakeAndSTTManager.parseLiveScroll(from: "Keep scrolling for me while I just watch", lastDirection: .down, inScrollFlow: flow))
        }
        let both = WakeAndSTTManager.parseLiveScroll(from: "Scroll down, keep scrolling", lastDirection: nil, inScrollFlow: false)
        XCTAssertEqual(both?.steps.count, 1)
        XCTAssertEqual(both?.isPureScroll, false)
    }

    func testThePaceIsEvenAndNothingIsLost() {
        let scroll = SteadyScroll(lines: -4)
        var rest = 0.0, total = 0, steps: Set<Int32> = []
        for _ in 0..<600 {
            let pixels = scroll.pixels(after: 1.0 / 60, rest: &rest)
            total += Int(pixels)
            steps.insert(pixels)
        }
        XCTAssertEqual(total, -4 * 28 * 10, accuracy: 1, "Ten seconds at four lines a second")
        XCTAssertTrue(steps.isSubset(of: [-1, -2]), "\(steps)")
        XCTAssertGreaterThan(SteadyScroll(lines: 4).pixelsPerSecond, 0, "Up")
        // A busy Mac that comes back late does not make the page jump.
        rest = 0
        XCTAssertGreaterThanOrEqual(scroll.pixels(after: 3, rest: &rest), -12)
        XCTAssertEqual(SteadyScroll(lines: -500).pixelsPerSecond, SteadyScroll(lines: -20).pixelsPerSecond)
    }

    func testTheModelCanAskForItToo() throws {
        let step = try JSONDecoder().decode(ActionStep.self, from: Data(#"{"op":"scroll","dy":-3,"keep":true}"#.utf8))
        XCTAssertEqual(step.keep, true)
    }
}
