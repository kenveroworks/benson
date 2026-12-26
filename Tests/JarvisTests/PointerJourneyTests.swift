import Combine
import XCTest
@testable import JarvisCore

/// Benson's own pointer shows where the next press goes, and nothing waits for it. The same as `PointerJourneyTests.cs`.
final class PointerJourneyTests: XCTestCase {
    private let start = CGPoint(x: 100, y: 700), end = CGPoint(x: 1500, y: 200)

    func testItLeavesQuicklyAndArrivesGently() {
        XCTAssertEqual(PointerJourney.at(start, end, part: 0), start)
        XCTAssertEqual(PointerJourney.at(start, end, part: 1), end)
        let way = (0...10).map { PointerJourney.at(start, end, part: Double($0) / 10) }, left = way.map { PointerJourney.distance($0, end) }
        XCTAssertEqual(left, left.sorted(by: >))
        XCTAssertGreaterThan(PointerJourney.distance(way[0], way[1]), PointerJourney.distance(way[8], way[9]) * 5)
    }

    func testAFarTargetTakesLongerButNeverLong() {
        XCTAssertEqual(PointerJourney.duration(from: start, to: start), 0)
        XCTAssertEqual(PointerJourney.duration(from: start, to: end, still: true), 0, "less movement was asked for")
        let near = PointerJourney.duration(from: .zero, to: CGPoint(x: 60, y: 0)), far = PointerJourney.duration(from: start, to: end)
        XCTAssertTrue((0.08...0.12).contains(near), "\(near)")
        XCTAssertTrue((near...0.25).contains(far), "\(far)")
    }

    @MainActor
    func testThePressShowsOnceThePointerIsThereAndTheCallerNeverWaits() async {
        let state = AppState.shared
        state.hideAgentCursor()
        defer { state.hideAgentCursor() }
        var seen: [CGPoint] = []
        let watching = CursorOverlayState.shared.$agentCursorPoint.sink { if let point = $0 { seen.append(point) } }
        defer { watching.cancel() }
        let ticks = state.agentCursorClickTick, began = Date()

        state.sendAgentCursor(to: end, from: start, still: false)
        state.moveAgentCursor(to: end, clicked: true)
        XCTAssertLessThan(Date().timeIntervalSince(began), 0.06)
        XCTAssertEqual(state.agentCursorClickTick, ticks, "it is still on its way")

        while state.agentCursorClickTick == ticks, Date().timeIntervalSince(began) < 5 { try? await Task.sleep(nanoseconds: 5_000_000) }
        XCTAssertEqual(state.agentCursorClickTick, ticks + 1)
        XCTAssertEqual(seen.last, end)
        XCTAssertGreaterThan(seen.count, 4, "the way there is seen")
        XCTAssertTrue(seen.allSatisfy { $0.x >= start.x - 30 && $0.x <= end.x + 30 })

        state.sendAgentCursor(to: start, still: false)
        XCTAssertEqual(state.agentCursorPoint, end, "it starts where it is")
        state.moveAgentCursor(to: CGPoint(x: 400, y: 400), clicked: true)
        XCTAssertEqual(state.agentCursorPoint, CGPoint(x: 400, y: 400), "a press somewhere else shows where it was")
        XCTAssertEqual(state.agentCursorClickTick, ticks + 2)

        state.sendAgentCursor(to: start, still: false)
        state.hideAgentCursor()
        XCTAssertNil(state.agentCursorPoint)
        try? await Task.sleep(nanoseconds: 60_000_000)
        XCTAssertNil(state.agentCursorPoint, "it does not go on when it was put away")
    }
}
