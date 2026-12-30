import XCTest
@testable import JarvisCore

/// Whether a scroll moved the page, also when something beside it moves all the time.
final class ScrollAnswerTests: XCTestCase {
    private let window = CGRect(x: 0, y: 40, width: 1200, height: 800)
    private let video = CGRect(x: 1000, y: 100, width: 160, height: 90)

    func testAVideoIsNoAnswerToAScroll() {
        func kind(_ rects: [CGRect]) -> SettleSignal.Kind {
            SettleChangeClassifier.classify(rects: rects, pointerPath: [], background: [video], focus: [window], streamShowsCursor: false)
        }
        XCTAssertEqual(kind([video.insetBy(dx: 10, dy: 10)]), .background)
        XCTAssertEqual(kind([video, CGRect(x: 300, y: 200, width: 600, height: 500)]), .pixels)
    }

    /// Where most of the window moves by itself, a page that scrolls could not be told from it.
    func testAVideoThatFillsTheWindow() {
        XCTAssertTrue(SettleChangeClassifier.leaveRoom([video], in: [window]))
        XCTAssertFalse(SettleChangeClassifier.leaveRoom([window.insetBy(dx: 50, dy: 50)], in: [window]))
        XCTAssertTrue(SettleChangeClassifier.leaveRoom([CGRect(x: 1300, y: 0, width: 600, height: 900)], in: [window]), "in another window")
    }

    /// Two scrolls right behind each other: the column that still moves from the first one must not hide the second.
    func testAPageThatStillGlidesDoesNotMoveByItself() {
        XCTAssertTrue(SettleChangeClassifier.stillGlides(secondsSinceWheel: 0.4))
        XCTAssertFalse(SettleChangeClassifier.stillGlides(secondsSinceWheel: 5))
    }

    func testOtherPlacesAreTheMiddleAndTheFarSide() {
        let window = CGRect(x: 100, y: 100, width: 800, height: 600)
        XCTAssertEqual(SteadyScroll.otherPlaces(in: window, pointer: CGPoint(x: 200, y: 500)), [CGPoint(x: 500, y: 400), CGPoint(x: 700, y: 400)])
        XCTAssertEqual(SteadyScroll.otherPlaces(in: window, pointer: CGPoint(x: 800, y: 500)), [CGPoint(x: 500, y: 400), CGPoint(x: 300, y: 400)])
    }
}
