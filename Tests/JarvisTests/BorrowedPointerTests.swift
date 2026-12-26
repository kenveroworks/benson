import CoreGraphics
import XCTest
@testable import JarvisCore

final class BorrowedPointerTests: XCTestCase {
    private let user = CGPoint(x: 100, y: 100), button = CGPoint(x: 700, y: 400), other = CGPoint(x: 300, y: 600)

    func testItGoesBackAfterAClick() {
        var pointer = BorrowedPointer()
        pointer.take(now: user)
        let number = pointer.leave(at: button)
        XCTAssertEqual(pointer.giveBack(number, now: button), user)
        XCTAssertNil(pointer.giveBack(number, now: user), "only once")
    }

    func testSeveralClicksInARowGoBackToWhereTheUserHadIt() {
        var pointer = BorrowedPointer()
        pointer.take(now: user)
        let first = pointer.leave(at: button)
        pointer.take(now: button)
        XCTAssertNil(pointer.giveBack(first, now: button), "Benson is using it again")
        let second = pointer.leave(at: other)
        XCTAssertEqual(pointer.giveBack(second, now: other), user)
    }

    /// LibreOffice asks where the pointer is when it gets round to the click. A pointer that is home by then makes a drag of it.
    func testItGoesOnceTheScreenIsAtRestAndNotSooner() {
        XCTAssertGreaterThanOrEqual(BorrowedPointer.latest, 1)
        var pointer = BorrowedPointer()
        pointer.take(now: user)
        XCTAssertNil(pointer.giveBack(now: button), "the click is still going on")
        let number = pointer.leave(at: button)
        XCTAssertEqual(pointer.giveBack(now: button), user)
        XCTAssertNil(pointer.giveBack(number, now: user), "the later moment has nothing left to do")
        XCTAssertNil(pointer.giveBack(now: user))
    }

    func testItStaysWhenTheUserHasMovedIt() {
        var pointer = BorrowedPointer()
        pointer.take(now: user)
        let number = pointer.leave(at: button)
        XCTAssertNil(pointer.giveBack(number, now: CGPoint(x: 720, y: 410)))
    }

    /// A hover leaves it there, for what only shows under the pointer. The click after it takes it home, unless the user came
    /// in between.
    func testAfterAHoverTheNextClickTakesItHome() {
        var pointer = BorrowedPointer()
        pointer.take(now: user)
        _ = pointer.leave(at: button, stays: true)
        XCTAssertNil(pointer.giveBack(now: button), "a screen at rest does not end a hover")
        pointer.take(now: button)
        XCTAssertEqual(pointer.giveBack(pointer.leave(at: other), now: other), user)

        pointer.take(now: user)
        _ = pointer.leave(at: button)
        let moved = CGPoint(x: 900, y: 50)
        pointer.take(now: moved)
        XCTAssertEqual(pointer.giveBack(pointer.leave(at: other), now: other), moved)
    }
}
