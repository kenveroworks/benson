import CoreGraphics
import Foundation
import os
import XCTest
@testable import JarvisCore

/// How changed frames are told apart from the pointer moving, a blinking caret or a video playing.
final class SettleDetectorTests: XCTestCase {

    // MARK: SettleChangeClassifier

    func testPointerMovingAlongItsPathIsPointer() {
        let path = [CGPoint(x: 100, y: 100), CGPoint(x: 700, y: 400)]
        // The pointer image where it started, half way, and where it ended.
        for c in [CGPoint(x: 100, y: 100), CGPoint(x: 400, y: 250), CGPoint(x: 700, y: 400)] {
            let r = CGRect(x: c.x - 4, y: c.y - 4, width: 34, height: 34)
            XCTAssertEqual(SettleChangeClassifier.classify(rects: [r], pointerPath: path, background: []), .pointer)
        }
    }

    func testChangeAwayFromThePointerIsReal() {
        let path = [CGPoint(x: 100, y: 100), CGPoint(x: 120, y: 110)]
        let menu = CGRect(x: 120, y: 120, width: 220, height: 300)
        XCTAssertEqual(SettleChangeClassifier.classify(rects: [menu], pointerPath: path, background: []), .pixels)
        // A big change that includes the pointer is still real.
        let sheet = CGRect(x: 0, y: 0, width: 600, height: 400)
        XCTAssertEqual(SettleChangeClassifier.classify(rects: [sheet], pointerPath: path, background: []), .pixels)
    }

    func testPointerPlusRealChangeIsReal() {
        let path = [CGPoint(x: 100, y: 100)]
        let rects = [CGRect(x: 90, y: 90, width: 30, height: 30), CGRect(x: 800, y: 50, width: 40, height: 20)]
        XCTAssertEqual(SettleChangeClassifier.classify(rects: rects, pointerPath: path, background: []), .pixels)
    }

    func testChangesInsideAlreadyMovingRegionsAreBackground() {
        let video = CGRect(x: 200, y: 200, width: 640, height: 360)
        let frame = CGRect(x: 210, y: 210, width: 600, height: 300)
        XCTAssertEqual(SettleChangeClassifier.classify(rects: [frame], pointerPath: [CGPoint(x: 5, y: 5)], background: [video]), .background)
        let outside = CGRect(x: 900, y: 200, width: 100, height: 40)
        XCTAssertEqual(SettleChangeClassifier.classify(rects: [frame, outside], pointerPath: [CGPoint(x: 5, y: 5)], background: [video]), .pixels)
    }

    func testChangesOutsideTheAppsWindowsAreBackground() {
        let window = CGRect(x: 100, y: 100, width: 800, height: 600)
        let path = [CGPoint(x: 300, y: 300)]
        // Another app's terminal output on the right of the screen.
        let terminal = CGRect(x: 1100, y: 200, width: 300, height: 40)
        XCTAssertEqual(SettleChangeClassifier.classify(rects: [terminal], pointerPath: path, background: [], focus: [window]), .background)
        // Inside the window.
        let inside = CGRect(x: 500, y: 400, width: 100, height: 30)
        XCTAssertEqual(SettleChangeClassifier.classify(rects: [inside], pointerPath: path, background: [], focus: [window]), .pixels)
        // Just outside the window but next to where the pointer acted (a popover edge).
        let popover = CGRect(x: 920, y: 280, width: 60, height: 40)
        XCTAssertEqual(SettleChangeClassifier.classify(rects: [popover], pointerPath: [CGPoint(x: 880, y: 300)], background: [], focus: [window]), .pixels)
        // No windows known: the whole screen counts.
        XCTAssertEqual(SettleChangeClassifier.classify(rects: [terminal], pointerPath: path, background: [], focus: []), .pixels)
    }

    func testABlinkingCaretIsNotAChange() {
        let caret = CGRect(x: 300, y: 200, width: 2, height: 17)
        let path = [CGPoint(x: 800, y: 600)]
        let field = CGRect(x: 280, y: 190, width: 400, height: 40)
        // In the field that had the focus, or where one was already blinking.
        XCTAssertEqual(SettleChangeClassifier.classify(rects: [caret], pointerPath: path, background: [], carets: [field]), .background)
        XCTAssertEqual(SettleChangeClassifier.classify(rects: [caret], pointerPath: path, background: [], carets: [caret]), .background)
        let glyphs = CGRect(x: 300, y: 200, width: 9, height: 17)
        XCTAssertEqual(SettleChangeClassifier.classify(rects: [glyphs], pointerPath: path, background: [], carets: [field]), .pixels)
    }

    func testAThinChangeAnywhereElseIsAChange() {
        // The digit of a counter, a caret in a field that just got the focus.
        let digit = CGRect(x: 900, y: 500, width: 5, height: 14)
        let path = [CGPoint(x: 800, y: 600)]
        XCTAssertEqual(SettleChangeClassifier.classify(rects: [digit], pointerPath: path, background: []), .pixels)
        XCTAssertEqual(
            SettleChangeClassifier.classify(rects: [digit], pointerPath: path, background: [], carets: [CGRect(x: 280, y: 190, width: 400, height: 40)]), .pixels
        )
        // A blinking caret does not hide it.
        let caret = CGRect(x: 300, y: 200, width: 2, height: 17)
        XCTAssertEqual(SettleChangeClassifier.classify(rects: [caret, digit], pointerPath: path, background: [], carets: [caret]), .pixels)
    }

    func testCaretsAreTheThinChangesBeforeTheStep() {
        let caret = CGRect(x: 300, y: 200, width: 2, height: 17)
        XCTAssertEqual(SettleChangeClassifier.slivers([[caret], [CGRect(x: 0, y: 0, width: 300, height: 200)], [caret]]), [caret])
        XCTAssertEqual(SettleChangeClassifier.slivers([]), [])
    }

    // MARK: - Nothing changed

    private func reading(
        _ from: Double, _ to: Double, title: String = "Form", value: String = "1", text: String = "Pressed 1", focused: Bool = false, cap: Int = 110
    ) -> ScreenReading {
        let snapshot = DesktopContextSnapshot(
            appName: "App", bundleID: "x", pid: 7, windowTitle: title, windowFrame: .zero, screenSize: .zero,
            elements: [AXNodeSnapshot(id: 1, role: "CheckBox", title: "Alerts", value: value, x: 1, y: 2, w: 30, h: 20, isFocused: focused)],
            secureFieldRects: [], elapsedMs: 1,
            staticAnchors: [AXNodeSnapshot(id: -1, role: "StaticText", title: text, value: nil, x: 1, y: 40, w: 60, h: 20)]
        )
        return ScreenReading(digest: ScreenDigest(snapshot), startedAt: from, finishedAt: to, maxElements: cap)
    }

    private func nothingChanged(_ before: ScreenReading?, _ after: ScreenReading, acted: Double = 10, input: Double = 5) -> Bool {
        ScreenReading.nothingChanged(before: before, after: after, stepActedAt: acted, lastInputBeforeStep: input)
    }

    func testNothingChangedNeedsEverythingToBeTheSame() {
        let before = reading(8, 8.01)
        XCTAssertTrue(nothingChanged(before, reading(10.3, 10.31)))
        XCTAssertFalse(nothingChanged(before, reading(10.3, 10.31, text: "Pressed 2")))
        XCTAssertFalse(nothingChanged(before, reading(10.3, 10.31, value: "0")))
        XCTAssertFalse(nothingChanged(before, reading(10.3, 10.31, focused: true)))
        XCTAssertFalse(nothingChanged(before, reading(10.3, 10.31, title: "Done")))
    }

    func testWithoutASureLookFromBeforeItIsNotSaid() {
        let after = reading(10.3, 10.31)
        XCTAssertFalse(nothingChanged(nil, after))
        XCTAssertFalse(nothingChanged(reading(9.9, 10.1), after), "the look was still running when the step acted")
        XCTAssertFalse(nothingChanged(reading(4, 4.01), after), "something was pressed after the look")
        XCTAssertFalse(nothingChanged(reading(8, 8.01, cap: 140), after), "another limit")
    }

    func testUnknownRectsCountAsAChange() {
        XCTAssertEqual(SettleChangeClassifier.classify(rects: nil, pointerPath: [.zero], background: []), .pixels)
        XCTAssertEqual(SettleChangeClassifier.classify(rects: [], pointerPath: [.zero], background: []), .idle)
    }

    func testMovingRegionsMergeNearbyChangesAndSkipThePointer() {
        let pointer = CGPoint(x: 1000, y: 700)
        let frames: [[CGRect]] = [
            [CGRect(x: 100, y: 100, width: 50, height: 50), CGRect(x: 990, y: 690, width: 30, height: 30)],
            [CGRect(x: 160, y: 100, width: 50, height: 50)],
            [CGRect(x: 100, y: 100, width: 50, height: 50)],
            [CGRect(x: 120, y: 110, width: 50, height: 30)]
        ]
        let regions = SettleChangeClassifier.movingRegions(frames, pointerPath: [pointer])
        XCTAssertEqual(regions.count, 1)
        XCTAssertEqual(regions.first, CGRect(x: 100, y: 100, width: 110, height: 50))
    }

    func testARegionThatChangedOnceIsNotMoving() {
        // A list that filled in once before the step is not a video: changes there still count after it.
        let frames: [[CGRect]] = [
            [CGRect(x: 300, y: 200, width: 400, height: 300)],
            [CGRect(x: 1200, y: 40, width: 200, height: 120)],
            [CGRect(x: 1200, y: 40, width: 200, height: 120)],
            [CGRect(x: 1200, y: 40, width: 200, height: 120)],
            [CGRect(x: 1200, y: 40, width: 200, height: 120)]
        ]
        let regions = SettleChangeClassifier.movingRegions(frames, pointerPath: [.zero])
        XCTAssertEqual(regions, [CGRect(x: 1200, y: 40, width: 200, height: 120)])
    }

    // MARK: Log

    func testWaitsAreRecordedPerTurnAndSummarized() throws {
        let clock = OSAllocatedUnfairLock(initialState: 100.0)
        let recorder = StageTimingRecorder(now: { clock.withLock { $0 } })
        recorder.beginTurn(source: "typed", wordCount: 3)
        recorder.mark(.dispatch)
        recorder.noteWait(StepWaitTiming(op: "click", how: "settle", phase: "step", ms: 140, outcome: "settled", firstChangeMs: 35))
        recorder.noteWait(StepWaitTiming(op: "key", how: "fixed", phase: "step", ms: 65))
        clock.withLock { $0 += 1 }
        let turn = try XCTUnwrap(recorder.finishTurn())
        XCTAssertEqual(turn.waits?.count, 2)
        XCTAssertEqual(turn.waits?.first?.firstChangeMs, 35)
        XCTAssertTrue(StageTimingRecorder.summaryLine(turn).contains("waits 205 ms over 2"))
        let data = try JSONEncoder().encode(turn)
        let back = try JSONDecoder().decode(VoiceTurnTiming.self, from: data)
        XCTAssertEqual(back.waits, turn.waits)
    }

    func testOldLogLinesWithoutWaitsStillDecode() throws {
        let line = #"{"id":1,"endedSpeakingAt":0,"source":"typed","wordCount":2,"doneMs":900}"#
        let t = try JSONDecoder().decode(VoiceTurnTiming.self, from: Data(line.utf8))
        XCTAssertNil(t.waits)
        XCTAssertFalse(StageTimingRecorder.summaryLine(t).contains("waits"))
    }

    func testWaitsOutsideATurnAreIgnored() {
        let recorder = StageTimingRecorder()
        recorder.noteWait(StepWaitTiming(op: "click", how: "settle", phase: "step", ms: 100))
        XCTAssertNil(recorder.finishTurn())
    }

    // MARK: Input clock

    func testInputClockOnlyMovesForward() {
        let now = ProcessInfo.processInfo.systemUptime
        InputClock.noteInput(at: now)
        InputClock.noteInput(at: now - 5)
        XCTAssertGreaterThanOrEqual(InputClock.lastInputUptime, now)
    }
}
