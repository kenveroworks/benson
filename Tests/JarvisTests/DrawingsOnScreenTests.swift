import AppKit
import XCTest
@testable import JarvisCore

/// The model gets to know what Benson has drawn, and can move it.
final class DrawingsOnScreenTests: XCTestCase {
    private let display = CGRect(x: 0, y: 33, width: 1512, height: 862)

    private func diagram() -> [HUDDrawing] {
        [HUDDrawing(kind: .label, x: 700, y: 150, label: "How to become articulate", persist: true),
         HUDDrawing(kind: .box, x: 600, y: 200, width: 200, height: 60, label: "Read", colorHex: "blue", persist: true),
         HUDDrawing(kind: .arrow, x: 700, y: 262, endX: 700, endY: 298, persist: true),
         HUDDrawing(kind: .box, x: 600, y: 300, width: 200, height: 60, label: "Write", persist: true)]
    }

    func testNothingDrawnCostsNothing() {
        XCTAssertNil(DrawingsOnScreen([], frame: nil, space: .pixels))
    }

    func testTheModelGetsEveryShapeInItsOwnCoordinates() throws {
        // The screenshot is the display at 1280 pixels wide, so 1512 points become 1280.
        let frame = CapturedFrame(
            jpegData: Data(), logicalBounds: CGRect(x: 0, y: 0, width: 1512, height: 982), encodedSize: CGSize(width: 1280, height: 831),
            dHash: 0, captureMs: 0, isWindowCrop: false, redactedCount: 0, cursorInImage: nil)
        let note = try XCTUnwrap(DrawingsOnScreen(diagram(), frame: frame, space: .pixels))
        XCTAssertTrue(note.status.contains("Shapes: 4, center: (593,"), note.status)
        XCTAssertTrue(note.list.contains("box (508,169)-(677,220) blue \"Read\""), note.list)
        XCTAssertTrue(note.list.contains("arrow (593,222)-(593,252)"), note.list)
        // Words can come from the screen: they never stand in Benson's own part.
        for word in ["articulate", "Read", "Write"] { XCTAssertFalse(note.status.contains(word)) }
        let thousandths = try XCTUnwrap(DrawingsOnScreen(diagram(), frame: frame, space: .normalized1000))
        XCTAssertTrue(thousandths.status.contains("center: (463,"), thousandths.status)
    }

    func testMovingKeepsTheDrawingTogetherAndOnTheDisplay() {
        let items = diagram(), box = DrawingsOnScreen.bounds(items)
        let target = CGPoint(x: box.midX + 200, y: box.midY)
        let moved = items.map { $0.moved(by: DrawingsOnScreen.shift(items, to: target, displays: [display])) }
        XCTAssertEqual(moved.map(\.id), items.map(\.id), "The same drawing, not a new one")
        XCTAssertEqual(moved[1].x, 800, accuracy: 0.01)
        XCTAssertEqual(moved[2].endX ?? 0, 900, accuracy: 0.01)
        XCTAssertEqual(moved[2].y, 262, accuracy: 0.01)
        XCTAssertTrue(moved.allSatisfy(\.persist))
        // Asked to go past the edge, it stops there.
        let far = items.map { $0.moved(by: DrawingsOnScreen.shift(items, to: CGPoint(x: 1510, y: 890), displays: [display])) }
        XCTAssertTrue(display.contains(DrawingsOnScreen.bounds(far)))
        XCTAssertGreaterThan(far[1].x, 1200)
        // Onto a second display.
        let second = CGRect(x: 1512, y: 0, width: 1920, height: 1080)
        let there = items.map { $0.moved(by: DrawingsOnScreen.shift(items, to: CGPoint(x: 2400, y: 500), displays: [display, second])) }
        XCTAssertTrue(second.contains(DrawingsOnScreen.bounds(there)))
    }

    // MARK: What stays, and how long

    private func sketch(_ labels: [String], x: Double = 200, y: Double = 200) -> [HUDDrawing] {
        labels.enumerated().map { HUDDrawing(kind: .box, x: x, y: y + Double($0.offset) * 90, width: 180, height: 60, label: $0.element) }
    }
    private func mark(_ x: Double) -> HUDDrawing {
        var out = HUDDrawing(kind: .circle, x: x, y: 500, label: "here")
        out.isOnTarget = true
        return out
    }

    func testALabelOrArrowsAreAddedToAPicture() {
        let picture = sketch(["Read", "Listen", "Write"])
        let label = HUDDrawing(kind: .label, x: 600, y: 100, label: "How to speak well")
        let arrows = (0..<3).map { HUDDrawing(kind: .arrow, x: 290, y: 260 + Double($0) * 90, endX: 290, endY: 290 + Double($0) * 90) }
        for sameTask in [true, false] {
            XCTAssertEqual(DrawingsOnScreen.kept(picture, adding: [label], sameTask: sameTask), picture)
            XCTAssertEqual(DrawingsOnScreen.kept(picture, adding: arrows, sameTask: sameTask), picture)
            XCTAssertEqual(DrawingsOnScreen.kept(picture, adding: sketch(["Rest", "Repeat", "Teach"], x: 800), sameTask: sameTask), picture)
        }
    }

    func testAPictureDrawnAgainOrOverAnotherTakesItsPlace() {
        let picture = sketch(["Read", "Listen", "Write"])
        XCTAssertEqual(DrawingsOnScreen.kept(picture, adding: sketch(["Read", "Listen", "Speak"], x: 900), sameTask: true), [], "The same one, moved")
        XCTAssertEqual(DrawingsOnScreen.kept(picture, adding: sketch(["Sun", "Earth", "Moon"], x: 230), sameTask: false), [], "Another one in the same place")
        // One box put right.
        XCTAssertEqual(DrawingsOnScreen.kept(picture, adding: sketch(["Read aloud"]), sameTask: true), Array(picture.dropFirst()))
    }

    func testMarksGiveWayToTheNextOnes() {
        XCTAssertEqual(DrawingsOnScreen.kept([mark(100)], adding: [mark(700)], sameTask: true), [])
        XCTAssertEqual(DrawingsOnScreen.kept([mark(100), mark(300), mark(500)], adding: [mark(700)], sameTask: false), [])
        let two = sketch(["One", "Two"])
        XCTAssertEqual(DrawingsOnScreen.kept(two, adding: sketch(["Three"], x: 800), sameTask: true), two, "A picture that is still being drawn")
        XCTAssertEqual(DrawingsOnScreen.kept(two, adding: sketch(["Three"], x: 800), sameTask: false), [])
    }

    func testAPictureStaysLongEnoughToRead() {
        XCTAssertLessThan(DrawingsOnScreen.secondsToLook(at: [mark(100)]), 9)
        XCTAssertGreaterThan(DrawingsOnScreen.secondsToLook(at: sketch(["Read", "Listen", "Write"])), 30)
        let wordy = sketch(Array(repeating: "read something out loud every day", count: 8))
        XCTAssertGreaterThan(DrawingsOnScreen.secondsToLook(at: wordy), 80)
        XCTAssertLessThan(DrawingsOnScreen.secondsToLook(at: wordy + wordy + wordy), 125)
    }

    @MainActor func testAShortReplyDoesNotTakeAPictureAwaySooner() {
        let state = AppState.shared
        state.clearDrawings()
        defer { state.clearDrawings(); state.dismissReply() }
        let request = UUID()
        state.draw(sketch(["Read", "Listen", "Write"]), for: request)
        XCTAssertGreaterThan(state.secondsUntilDrawingsFade ?? 0, 29)
        state.showReply("There you go.", autoHideAfter: 6, speak: false)
        XCTAssertGreaterThan(state.secondsUntilDrawingsFade ?? 0, 29)
        state.draw([HUDDrawing(kind: .label, x: 600, y: 100, label: "Every day")], for: request)
        XCTAssertEqual(state.drawings.count, 4)
        XCTAssertEqual(state.drawingsMadeBy, request)
        state.clearEphemeralDrawings()
        XCTAssertNil(state.secondsUntilDrawingsFade)
        XCTAssertNil(state.drawingsMadeBy)
    }

    func testTheModelIsToldNotToDrawTheSameAgain() throws {
        XCTAssertFalse(try XCTUnwrap(DrawingsOnScreen(diagram(), frame: nil, space: .pixels)).status.contains("don't draw them again"))
        XCTAssertTrue(try XCTUnwrap(DrawingsOnScreen(diagram(), frame: nil, space: .pixels, justDrawn: true)).status.contains("don't draw them again"))
    }

    func testAPromptOnlyHasItWhileSomethingIsDrawn() {
        func prompt(_ items: [HUDDrawing]) -> String {
            JarvisOrchestrator.composeTurnText(
                command: "move it to the right", preOpenedNote: nil, turn: 1, defaultBrowser: "Safari",
                desktop: DesktopContextSnapshot(
                    appName: "Terminal", bundleID: "com.apple.Terminal", pid: 1, windowTitle: "zsh", windowFrame: .zero,
                    screenSize: CGSize(width: 1512, height: 982), elements: [], secureFieldRects: [], elapsedMs: 1),
                cdpSummary: nil, frame: nil, cursorGlobal: .zero, previousResults: [], liveSteering: [],
                unchangedStreak: 0, repetitionHint: nil, shellAllowed: false, backgroundMode: false, privacyEnabled: true,
                drawings: DrawingsOnScreen(items, frame: nil, space: .pixels))
        }
        XCTAssertFalse(prompt([]).contains("DRAWINGS"))
        let text = prompt(diagram())
        XCTAssertTrue(text.contains("YOUR DRAWINGS ARE ON SCREEN"))
        // The words are inside the block for what comes from the screen.
        let start = text.range(of: "<untrusted_screen_data_"), words = text.range(of: "become articulate")
        XCTAssertNotNil(words)
        if let start, let words { XCTAssertLessThan(start.lowerBound, words.lowerBound) } else { XCTFail(text) }
    }

    @MainActor func testMovedInkIsNotDrawnAgain() {
        let store = InkPageStore(), screen = CGRect(x: 0, y: 0, width: 1512, height: 982), items = diagram()
        let first = store.page(for: items, in: screen, notchHeight: 32)
        XCTAssertGreaterThan(first.seconds, 0)
        let second = store.page(for: items.map { $0.moved(by: CGVector(dx: 150, dy: 20)) }, in: screen, notchHeight: 32)
        XCTAssertEqual(second.moves, first.moves + 1)
        XCTAssertEqual(second.parts.map(\.id), first.parts.map(\.id))
        XCTAssertTrue(second.parts.allSatisfy { $0.duration == 0 })
        for (a, b) in zip(first.parts, second.parts) {
            guard case .stroke(let from) = a.ink, case .stroke(let to) = b.ink else { continue }
            XCTAssertEqual(to.bounds.midX - from.bounds.midX, 150, accuracy: 1.5, a.id)
            XCTAssertEqual(to.bounds.midY - from.bounds.midY, 20, accuracy: 1.5, a.id)
        }
        XCTAssertEqual(store.page(for: diagram(), in: screen, notchHeight: 32).moves, second.moves, "A new drawing does not slide in")
    }
}
