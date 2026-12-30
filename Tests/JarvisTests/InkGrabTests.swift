import AppKit
import XCTest
@testable import JarvisCore

/// The user can drag what Benson has drawn.
final class InkGrabTests: XCTestCase {
    private let screen = CGRect(x: 0, y: 0, width: 1512, height: 982)

    private func size(_ text: String, _ size: CGFloat) -> CGSize {
        let lines = text.split(separator: "\n")
        return CGSize(width: CGFloat(lines.map(\.count).max() ?? 0) * size * 0.5, height: CGFloat(max(1, lines.count)) * size * 1.3)
    }

    private func page(_ items: [HUDDrawing], luminance: @escaping (CGRect) -> Double? = { _ in 0.1 }) -> InkPage {
        InkPage.compose(items, in: screen, notchHeight: 32, textSize: size, luminance: luminance)
    }

    private func item(at x: Double, _ y: Double, of items: [HUDDrawing]) -> UUID? {
        InkGrab.item(at: CGPoint(x: x, y: y), on: page(items), textSize: size)
    }

    /// The point of its line that is furthest to the left. A line drawn by hand is never exactly where it was asked for.
    private func leftOf(_ id: UUID, on page: InkPage) -> CGPoint {
        page.parts.filter { $0.item == id }.flatMap { part -> [CGPoint] in
            if case .stroke(let line) = part.ink { return line.points }
            return []
        }.min { $0.x < $1.x } ?? .zero
    }

    private func diagram() -> [HUDDrawing] {
        [HUDDrawing(kind: .label, x: 700, y: 250, label: "How to speak well"),
         HUDDrawing(kind: .box, x: 600, y: 300, width: 200, height: 60, label: "Read"),
         HUDDrawing(kind: .arrow, x: 700, y: 362, endX: 700, endY: 398),
         HUDDrawing(kind: .box, x: 600, y: 400, width: 200, height: 60, label: "Write")]
    }

    func testOnlyInkCanBeTaken() {
        var ring = HUDDrawing(kind: .box, x: 400, y: 400, width: 300, height: 200), wash = HUDDrawing(kind: .highlight, x: 900, y: 400, width: 200, height: 26)
        ring.isOnTarget = true
        wash.isOnTarget = true
        let items = [ring, wash]
        let side = leftOf(ring.id, on: page(items))
        XCTAssertEqual(item(at: side.x, side.y, of: items), ring.id)
        XCTAssertEqual(item(at: side.x - 3, side.y, of: items), ring.id)
        // The button that it is around can still be pressed, and highlighted words can be selected.
        XCTAssertNil(item(at: 550, 500, of: items))
        XCTAssertNil(item(at: 1000, 413, of: items))
        XCTAssertNil(item(at: 100, 100, of: items))
        // Words are taken anywhere on them.
        let words = HUDDrawing(kind: .label, x: 700, y: 700, label: "Look here")
        XCTAssertEqual(item(at: 700, 700, of: items + [words]) ?? item(at: 700, 680, of: items + [words]), words.id)
    }

    func testAMarkedButtonStillTakesAPressUpToItsEdge() {
        // As Benson lays them around a button of 80 by 24, and under some words, which the end of the line touches.
        let button = CGRect(x: 700, y: 500, width: 80, height: 24), words = CGRect(x: 200, y: 300, width: 120, height: 18)
        for i in 0..<40 {
            var ring = HUDDrawing(kind: .box, x: button.minX - 8, y: button.minY - 5, width: button.width + 16, height: button.height + 10)
            var line = HUDDrawing(kind: .underline, x: words.minX, y: words.minY, endX: words.maxX, endY: words.maxY, width: words.width, height: words.height)
            ring.isOnTarget = i % 2 == 0
            line.isOnTarget = i % 2 == 0
            let page = page([ring, line])
            func at(_ x: CGFloat, _ y: CGFloat) -> UUID? { InkGrab.item(at: CGPoint(x: x, y: y), on: page, textSize: size) }
            for x in stride(from: button.minX + 2, through: button.maxX - 2, by: 4) {
                XCTAssertNil(at(x, button.minY + 2) ?? at(x, button.midY) ?? at(x, button.maxY - 2), "\(x)")
            }
            for x in stride(from: words.minX + 2, through: words.maxX - 2, by: 4) {
                XCTAssertNil(at(x, words.midY) ?? at(x, words.maxY - 5), "\(x)")
            }
            let side = leftOf(ring.id, on: page)
            XCTAssertEqual(at(side.x, side.y), ring.id)
            XCTAssertNil(at(side.x - 7, side.y))
        }
        // A picture of its own is easier to take hold of.
        let picture = diagram(), side = leftOf(picture[1].id, on: page(picture))
        XCTAssertEqual(item(at: side.x - 7, side.y, of: picture), picture[1].id)
    }

    func testAPictureStaysTogetherAndAMarkGoesByItself() {
        let one = UUID(), other = UUID()
        var mark = HUDDrawing(kind: .circle, x: 200, y: 200)
        mark.isOnTarget = true
        let first = diagram().map { $0.on(sheet: one) }, second = diagram().map { $0.on(sheet: other) }, all = first + second + [mark.on(sheet: one)]
        XCTAssertEqual(InkGrab.group(of: first[1].id, in: all), Set(first.map(\.id)))
        XCTAssertEqual(InkGrab.group(of: second[0].id, in: all), Set(second.map(\.id)))
        XCTAssertEqual(InkGrab.group(of: mark.id, in: all), [mark.id])
    }

    func testDraggedInkKeepsItsLook() {
        let items = diagram(), d = CGVector(dx: -580, dy: 160), before = page(items), after = page(items.map { $0.dragged(by: d) })
        XCTAssertEqual(before.parts.map(\.id), after.parts.map(\.id))
        for (a, b) in zip(before.areas, after.areas) {
            XCTAssertEqual(b.minX - a.minX, d.dx, accuracy: 0.01)
            XCTAssertEqual(b.minY - a.minY, d.dy, accuracy: 0.01)
            XCTAssertEqual(b.size.width, a.size.width, accuracy: 0.01)
        }
        // Black or white is chosen for the place where it lies now.
        let split = page(items.map { $0.dragged(by: d) }) { $0.midX < 400 ? 0.9 : 0.1 }
        XCTAssertTrue(split.parts.allSatisfy { !$0.onDark })
        // Twice is as far as once.
        XCTAssertEqual(items[1].dragged(by: d).dragged(by: d).dragged, CGVector(dx: -1160, dy: 320))
    }

    func testItStaysOnTheScreen() {
        let box = CGRect(x: 100, y: 100, width: 400, height: 300), size = CGSize(width: 1512, height: 982)
        XCTAssertEqual(InkGrab.kept(CGVector(dx: 50, dy: -20), of: box, in: size), CGVector(dx: 50, dy: -20))
        XCTAssertEqual(InkGrab.kept(CGVector(dx: -500, dy: 5000), of: box, in: size), CGVector(dx: -94, dy: 576))
        // What hangs over the edge already is not pushed back by a touch.
        XCTAssertEqual(InkGrab.kept(CGVector(dx: 0, dy: 0), of: box.offsetBy(dx: -200, dy: 0), in: size), .zero)
    }

    func testEverythingElseKnowsWhereItIsNow() {
        let items = diagram(), d = CGVector(dx: 300, dy: 200), dragged = items.map { $0.dragged(by: d) }
        XCTAssertEqual(DrawingsOnScreen.bounds(dragged).minX, DrawingsOnScreen.bounds(items).minX + 300, accuracy: 0.01)
        XCTAssertEqual(dragged[1].placed.x, 900)
        XCTAssertEqual(dragged[2].placed.endY, 598)
        XCTAssertEqual(dragged[1].moved(by: CGVector(dx: 1, dy: 1)).x, 901)
        XCTAssertEqual(dragged[1].placed.dragged, .zero)
        // Something drawn where it was before leaves it alone; drawn over it now, it takes its place.
        func three(_ x: Double, _ y: Double) -> [HUDDrawing] {
            ["One", "Two", "Six"].enumerated().map { HUDDrawing(kind: .box, x: x, y: y + Double($0.offset) * 80, width: 200, height: 60, label: $0.element) }
        }
        XCTAssertEqual(DrawingsOnScreen.kept(dragged, adding: three(560, 290), sameTask: false).count, 4)
        XCTAssertEqual(DrawingsOnScreen.kept(dragged, adding: three(860, 490), sameTask: false).count, 0)
    }

    func testWhatIsAddedToAPictureBelongsToIt() {
        let sheet = UUID(), old = diagram().map { $0.on(sheet: sheet) }
        XCTAssertEqual(DrawingsOnScreen.sheet(for: [HUDDrawing(kind: .label, x: 760, y: 500, label: "every day")], among: old, sameTask: false), sheet)
        XCTAssertNil(DrawingsOnScreen.sheet(for: [HUDDrawing(kind: .label, x: 1400, y: 900, label: "far away")], among: old, sameTask: false))
        XCTAssertEqual(DrawingsOnScreen.sheet(for: [HUDDrawing(kind: .label, x: 1400, y: 900, label: "far away")], among: old, sameTask: true), sheet)
        XCTAssertNil(DrawingsOnScreen.sheet(for: diagram(), among: [], sameTask: true))
    }

    @MainActor func testTheAppKeepsThemWhereTheUserPutsThem() {
        let state = AppState.shared
        state.clearDrawings()
        state.draw(diagram(), for: nil)
        let ids = Set(state.drawings.map(\.id))
        XCTAssertEqual(Set(state.drawings.map(\.sheet)).count, 1)
        state.dragDrawings(ids, by: CGVector(dx: 40, dy: 30))
        XCTAssertTrue(state.drawings.allSatisfy { $0.dragged == CGVector(dx: 40, dy: 30) })
        XCTAssertEqual(state.drawings.map(\.x), diagram().map(\.x))
        // On another display they are laid out anew, all of them on it.
        let other = CGRect(x: 1512, y: 0, width: 1920, height: 1080)
        state.dragDrawings(ids, by: CGVector(dx: 1100, dy: 0), onto: other)
        XCTAssertTrue(state.drawings.allSatisfy { $0.dragged == .zero })
        XCTAssertTrue(other.contains(DrawingsOnScreen.bounds(state.drawings)))
        // One that is added comes to the same picture.
        let box = DrawingsOnScreen.bounds(state.drawings)
        state.draw([HUDDrawing(kind: .label, x: box.midX, y: box.maxY + 30, label: "every day")], for: nil)
        XCTAssertEqual(state.drawings.count, 5)
        XCTAssertEqual(Set(state.drawings.map(\.sheet)).count, 1)
        state.clearDrawings()
    }

    /// A press on ink is taken on its way to the app below, and that hears nothing of it.
    @MainActor func testAClickOnInkChoosesThePictureAndADragMovesIt() {
        let state = AppState.shared, handle = InkHandle(), ink = InkPageStore(), screen = screen, phase = state.phase
        defer {
            handle.follow(state, isNeeded: false)
            state.clearDrawings()
            state.phase = phase
        }
        state.clearDrawings()
        state.phase = .listening
        state.draw(diagram(), for: nil)
        _ = ink.page(for: state.drawings, in: screen, notchHeight: 32)
        handle.sheet = { _ in .init(ink: ink, screen: screen) }
        handle.follow(state, isNeeded: true)
        /// How far they have been dragged, each way named once.
        func dragged() -> [CGVector] {
            state.drawings.map(\.dragged).reduce(into: []) { ways, way in if !ways.contains(way) { ways.append(way) } }
        }

        // On the outline of a box, wherever the page has put it.
        guard case .stroke(let line)? = ink.page.parts.first(where: { $0.id.hasSuffix("-box") })?.ink, let edge = line.points.min(by: { $0.x < $1.x }) else {
            return XCTFail("no box")
        }
        func at(_ dx: CGFloat, _ dy: CGFloat) -> CGPoint { CGPoint(x: edge.x + dx, y: edge.y + dy) }
        XCTAssertTrue(handle.press(at: edge))
        handle.drag(to: at(2, 1))
        XCTAssertTrue(handle.release(at: at(2, 1)))
        XCTAssertEqual(dragged(), [.zero], "a hand that shakes a little still clicks")
        XCTAssertEqual(state.drawings.count, 4)
        XCTAssertNotNil(ink.drag.chosen)
        XCTAssertFalse(handle.press(at: CGPoint(x: 1200, y: 700)), "no ink there")
        XCTAssertFalse(handle.release(at: CGPoint(x: 1200, y: 700)))
        XCTAssertNil(ink.drag.chosen)

        XCTAssertTrue(handle.press(at: edge))
        handle.drag(to: at(60, 40))
        XCTAssertTrue(state.isDraggingDrawings)
        XCTAssertEqual(ink.drag.offset, CGVector(dx: 60, dy: 40))
        XCTAssertNotNil(ink.drag.chosen, "a drag shows the X too")
        XCTAssertTrue(handle.release(at: at(60, 40)))
        XCTAssertNotNil(ink.drag.chosen, "and it stays there")
        XCTAssertFalse(state.isDraggingDrawings)
        XCTAssertEqual(dragged(), [CGVector(dx: 60, dy: 40)], "all of the picture, by the same way")

        // Benson goes to work in the middle of it: they stay where they are by then, and the app hears nothing of it.
        _ = ink.page(for: state.drawings, in: screen, notchHeight: 32)
        XCTAssertTrue(handle.press(at: at(60, 40)))
        handle.drag(to: at(70, 40))
        state.phase = .acting
        handle.drag(to: at(80, 40))
        XCTAssertFalse(state.isDraggingDrawings)
        XCTAssertTrue(handle.release(at: at(300, 40)))
        XCTAssertEqual(dragged(), [CGVector(dx: 80, dy: 40)])
        _ = ink.page(for: state.drawings, in: screen, notchHeight: 32)
        XCTAssertFalse(handle.press(at: at(80, 40)), "the screen is Benson's own then")

        // Something of Benson's own lies over the ink.
        state.phase = .listening
        XCTAssertTrue(handle.press(at: at(80, 40)))
        XCTAssertTrue(handle.release(at: at(80, 40)))
        handle.sheet = { _ in nil }
        XCTAssertFalse(handle.press(at: at(80, 40)))
    }

    /// What the user has clicked on shows an X, and that takes it away.
    @MainActor func testTheXTakesThePictureAway() throws {
        let state = AppState.shared, handle = InkHandle(), ink = InkPageStore(), screen = screen, phase = state.phase
        defer {
            handle.follow(state, isNeeded: false)
            state.clearDrawings()
            state.phase = phase
        }
        state.clearDrawings()
        state.phase = .listening
        state.draw(diagram(), for: nil)
        state.draw([HUDDrawing(kind: .label, x: 1300, y: 900, label: "far away")], for: nil)
        handle.sheet = { _ in .init(ink: ink, screen: screen) }
        handle.follow(state, isNeeded: true)
        _ = ink.page(for: state.drawings, in: screen, notchHeight: 32)
        let picture = Set(state.drawings.filter { $0.label != "far away" }.map(\.id))
        guard case .stroke(let line)? = ink.page.parts.first(where: { $0.id.hasSuffix("-box") })?.ink, let edge = line.points.first else { return XCTFail("no box") }
        func choice() throws -> InkChoice {
            let item = try XCTUnwrap(ink.drag.chosen)
            return try XCTUnwrap(InkGrab.choice(of: InkGrab.group(of: item, in: state.drawings), on: ink.page, in: screen.size, textSize: InkPage.textSize))
        }
        func click(_ p: CGPoint) {
            XCTAssertTrue(handle.press(at: p))
            XCTAssertTrue(handle.release(at: p))
        }

        click(edge)
        XCTAssertEqual(state.drawings.count, 5, "a click takes nothing away")
        let cross = try choice().cross
        XCTAssertEqual(try choice().ids, picture)
        // Let go somewhere else, the X does nothing.
        XCTAssertTrue(handle.press(at: cross))
        XCTAssertTrue(handle.release(at: CGPoint(x: 20, y: 500)))
        XCTAssertEqual(state.drawings.count, 5)

        // It comes along with a drag.
        XCTAssertTrue(handle.press(at: edge))
        handle.drag(to: CGPoint(x: edge.x + 60, y: edge.y + 40))
        XCTAssertTrue(handle.release(at: CGPoint(x: edge.x + 60, y: edge.y + 40)))
        _ = ink.page(for: state.drawings, in: screen, notchHeight: 32)
        let moved = try choice().cross
        XCTAssertEqual(moved.x - cross.x, 60, accuracy: 0.01)
        XCTAssertEqual(moved.y - cross.y, 40, accuracy: 0.01)

        // Benson goes to work: no X any more, and nothing is taken away.
        XCTAssertTrue(handle.press(at: moved))
        state.phase = .acting
        XCTAssertNil(ink.drag.chosen)
        XCTAssertTrue(handle.release(at: moved))
        XCTAssertEqual(state.drawings.count, 5)
        state.phase = .listening

        click(CGPoint(x: edge.x + 60, y: edge.y + 40))
        click(moved)
        XCTAssertEqual(state.drawings.map(\.label), ["far away"])
        XCTAssertNil(ink.drag.chosen)
    }

    func testTheXIsAlwaysOnTheScreen() throws {
        for (x, y) in [(60.0, 40.0), (1450, 40), (1450, 940), (60, 940)] {
            let item = HUDDrawing(kind: .circle, x: x, y: y, width: 90, height: 60)
            let cross = try XCTUnwrap(InkGrab.choice(of: [item.id], on: page([item]), in: screen.size, textSize: size)).cross
            XCTAssertTrue(CGRect(origin: .zero, size: screen.size).insetBy(dx: InkGrab.crossRadius, dy: InkGrab.crossRadius).contains(cross), "\(x), \(y)")
        }
        XCTAssertNil(InkGrab.choice(of: [UUID()], on: page(diagram()), in: screen.size, textSize: size), "it is gone")
    }

    /// While Benson is busy, a press goes to the app at once, and nobody takes hold of the ink afterwards.
    func testAnAnswerThatComesTooLateIsNone() {
        final class Notes: @unchecked Sendable { var answer: Bool?, wasAsked = false }
        let notes = Notes(), done = DispatchSemaphore(value: 0)
        func ask(within seconds: Double) {
            Thread.detachNewThread {
                notes.answer = LateAnswer.of(within: seconds) { notes.wasAsked = true; return true }
                done.signal()
            }
        }
        ask(within: 0.05)
        // This wait keeps the main thread busy.
        XCTAssertEqual(done.wait(timeout: .now() + 5), .success)
        RunLoop.main.run(until: Date().addingTimeInterval(0.1))
        XCTAssertNil(notes.answer)
        XCTAssertFalse(notes.wasAsked)

        ask(within: 5)
        let end = Date().addingTimeInterval(5)
        while !notes.wasAsked, Date() < end { RunLoop.main.run(until: Date().addingTimeInterval(0.01)) }
        XCTAssertEqual(done.wait(timeout: .now() + 5), .success)
        XCTAssertEqual(notes.answer, true)
    }

    @MainActor func testDraggedInkDoesNotSlide() {
        let store = InkPageStore(), items = diagram(), first = store.page(for: items, in: screen, notchHeight: 32)
        let dragged = store.page(for: items.map { $0.dragged(by: CGVector(dx: 60, dy: 0)) }, in: screen, notchHeight: 32)
        XCTAssertEqual(dragged.moves, first.moves, "it is there already")
        XCTAssertTrue(dragged.parts.allSatisfy { $0.duration == 0 }, "and is not drawn again")
        let moved = store.page(for: items.map { $0.dragged(by: CGVector(dx: 60, dy: 0)).moved(by: CGVector(dx: 0, dy: 50)) }, in: screen, notchHeight: 32)
        XCTAssertEqual(moved.moves, first.moves + 1)
    }
}
