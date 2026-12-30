import XCTest
@testable import JarvisCore

/// A circle or an arrow stays on what it marks while the page scrolls.
final class MarkFollowerTests: XCTestCase {
    private let button = CGRect(x: 400, y: 500, width: 120, height: 30)

    func testAMarkGoesWhereItsAppSaysItIs() {
        var spot = MarkedSpot(from: button)
        spot.scrolled(by: CGVector(dx: 0, dy: -10), now: 1)
        XCTAssertEqual(spot.shift, CGVector(dx: 0, dy: -10), "at once, before the app has said anything")
        spot.looked(at: button.offsetBy(dx: 0, dy: -10), now: 1.01)
        XCTAssertEqual(spot.shift, CGVector(dx: 0, dy: -10), "and not twice")
        spot.looked(at: button.offsetBy(dx: 40, dy: 60), now: 5)
        XCTAssertEqual(spot.shift, CGVector(dx: 40, dy: 60), "its window was dragged")
    }

    /// A browser tells it in steps, a moment later.
    func testItDoesNotLagBehindABrowser() {
        var spot = MarkedSpot(from: button)
        for i in 1...10 { spot.scrolled(by: CGVector(dx: 0, dy: -8), now: Double(i) * 0.016) }
        spot.looked(at: button.offsetBy(dx: 0, dy: -48), now: 0.17)
        XCTAssertEqual(spot.told.dy, -48)
        XCTAssertEqual(spot.shift.dy, -80)
        spot.looked(at: button.offsetBy(dx: 0, dy: -80), now: 0.3)
        XCTAssertEqual(spot.shift.dy, -80)
        XCTAssertEqual(spot.ahead, .zero)
    }

    func testAtTheEndOfAPageItComesBack() {
        var spot = MarkedSpot(from: button)
        spot.scrolled(by: CGVector(dx: 0, dy: -30), now: 1)
        spot.looked(at: button.offsetBy(dx: 0, dy: -12), now: 1.05)
        XCTAssertEqual(spot.shift.dy, -30)
        spot.looked(at: button.offsetBy(dx: 0, dy: -12), now: 1.5)
        XCTAssertEqual(spot.shift.dy, -12, "the page went no further")
        spot.scrolled(by: CGVector(dx: 0, dy: 5), now: 3)
        XCTAssertEqual(spot.shift.dy, -7, "and back up it follows at once")
    }

    /// The fingers go on at the top of a page, and the page does not. The mark must not jump down there and back.
    func testItDoesNotGoPastTheEndOfThePage() {
        let view = CGRect(x: 0, y: 100, width: 1000, height: 800)
        var spot = MarkedSpot(from: button)
        spot.measured(page: CGRect(x: 0, y: 100, width: 1000, height: 5000), in: view)
        spot.scrolled(by: CGVector(dx: 3, dy: 40), now: 1)
        XCTAssertEqual(spot.shift, .zero, "it is at the top, and as wide as the window")

        for i in 1...10 { spot.scrolled(by: CGVector(dx: 0, dy: -30), now: 1 + Double(i) * 0.016) }
        XCTAssertEqual(spot.shift.dy, -300)
        for i in 1...20 { spot.scrolled(by: CGVector(dx: 0, dy: 30), now: 1.2 + Double(i) * 0.016) }
        XCTAssertEqual(spot.shift.dy, 0, "back at the top, however far the fingers went")
        spot.scrolled(by: CGVector(dx: 0, dy: -30), now: 1.6)
        XCTAssertEqual(spot.shift.dy, -30, "and down again at once")

        var low = MarkedSpot(from: button)
        low.measured(page: CGRect(x: 0, y: -4080, width: 1000, height: 5000), in: view)
        low.scrolled(by: CGVector(dx: 0, dy: -90), now: 1)
        XCTAssertEqual(low.shift.dy, -20, "the bottom")
    }

    /// Only a part of the page is scrolled, or nothing is known about it: then nothing holds the mark back.
    func testAPageOfUnknownLengthIsNoLimit() {
        let view = CGRect(x: 0, y: 100, width: 1000, height: 800)
        for page in [view, nil] {
            var spot = MarkedSpot(from: button)
            spot.measured(page: page, in: view)
            spot.scrolled(by: CGVector(dx: 0, dy: -40), now: 1)
            XCTAssertEqual(spot.shift.dy, -40)
        }
    }

    /// Down and right back up. What the browser tells late is where it was a moment ago.
    func testTurningRoundDoesNotShakeIt() {
        var spot = MarkedSpot(from: button)
        for i in 1...5 { spot.scrolled(by: CGVector(dx: 0, dy: -20), now: Double(i) * 0.016) }
        for i in 6...8 { spot.scrolled(by: CGVector(dx: 0, dy: 20), now: Double(i) * 0.016) }
        XCTAssertEqual(spot.shift.dy, -40)
        for (told, now) in [(-60.0, 0.14), (-100.0, 0.18), (-80.0, 0.2), (-40.0, 0.24), (-40.0, 0.7)] {
            spot.looked(at: button.offsetBy(dx: 0, dy: told), now: now)
            XCTAssertEqual(spot.shift.dy, -40, "told \(told)")
        }
    }

    func testAHeaderThatStaysKeepsItsMark() {
        var spot = MarkedSpot(from: button)
        spot.scrolled(by: CGVector(dx: 0, dy: -20), now: 1)
        spot.looked(at: button, now: 1.2)
        spot.scrolled(by: CGVector(dx: 0, dy: -20), now: 1.3)
        spot.looked(at: button, now: 1.4)
        XCTAssertEqual(spot.shift, .zero)
        spot.scrolled(by: CGVector(dx: 0, dy: -20), now: 1.45)
        XCTAssertEqual(spot.shift, .zero, "it is known to stay now")
        XCTAssertFalse(spot.isMoving(now: 2))
        spot.looked(at: button.offsetBy(dx: 0, dy: -5), now: 3)
        spot.scrolled(by: CGVector(dx: 0, dy: -20), now: 3.01)
        XCTAssertEqual(spot.shift.dy, -25, "until it moves after all")
    }

    /// At the edge of the page an app may tell only the part that is in sight.
    func testHalfOutOfSightItStillMovesTheWholeWay() {
        let cutAtTheTop = CGRect(x: 400, y: 480, width: 120, height: 12)
        XCTAssertEqual(MarkedSpot.shift(from: button, to: cutAtTheTop), CGVector(dx: 0, dy: -38))
        let cutAtTheBottom = CGRect(x: 400, y: 790, width: 120, height: 10)
        XCTAssertEqual(MarkedSpot.shift(from: button, to: cutAtTheBottom), CGVector(dx: 0, dy: 290))
        XCTAssertEqual(MarkedSpot.shift(from: button, to: button), .zero)
    }

    @MainActor func testAnArrowIsAboutItsTip() {
        let arrow = HUDDrawing(kind: .arrow, x: 100, y: 100, endX: 300, endY: 240)
        XCTAssertEqual(MarkFollower.spot(of: arrow), CGPoint(x: 300, y: 240))
        let box = HUDDrawing(kind: .box, x: 100, y: 100, width: 80, height: 40)
        let middle = MarkFollower.spot(of: box)
        XCTAssertEqual(middle.x, 140, accuracy: 1)
        XCTAssertEqual(middle.y, 120, accuracy: 1)
    }

    /// The drawing itself is moved once it is quiet, keeps its look, and gets no more time for it.
    @MainActor func testTheDrawingEndsUpWhereItIsShown() {
        let state = AppState.shared
        let before = state.drawings
        defer { state.drawings = before }
        var mark = HUDDrawing(kind: .circle, x: 200, y: 200)
        mark.isOnTarget = true
        let other = HUDDrawing(kind: .label, x: 50, y: 50, label: "Title")
        state.drawings = [mark, other]
        let left = state.secondsUntilDrawingsFade
        state.shiftMarks([mark.id: CGVector(dx: 0, dy: -70)])
        XCTAssertEqual(state.drawings[0].placed.y, 130)
        XCTAssertEqual(state.drawings[0].y, 200, "not laid out again")
        XCTAssertEqual(state.drawings[1], other)
        XCTAssertEqual(left == nil, state.secondsUntilDrawingsFade == nil)
    }
}
