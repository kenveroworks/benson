import AppKit
import SwiftUI
import XCTest
@testable import JarvisCore

final class InkDrawingTests: XCTestCase {

    private let screen = CGRect(x: 0, y: 0, width: 1512, height: 982)

    private func size(_ text: String, _ size: CGFloat) -> CGSize {
        let lines = text.split(separator: "\n")
        return CGSize(width: CGFloat(lines.map(\.count).max() ?? 0) * size * 0.5, height: CGFloat(max(1, lines.count)) * size * 1.3)
    }
    private func page(_ items: [HUDDrawing], luminance: Double = 0.1, drawn: Set<UUID> = []) -> InkPage {
        InkPage.compose(items, in: screen, notchHeight: 32, drawn: drawn, textSize: size, luminance: { _ in luminance })
    }
    private func label(_ text: String, _ x: Double, _ y: Double, _ color: String? = nil) -> HUDDrawing {
        HUDDrawing(kind: .label, x: x, y: y, label: text, colorHex: color)
    }
    private func box(_ x: Double, _ y: Double, _ w: Double, _ h: Double, _ color: String? = nil, label: String? = nil) -> HUDDrawing {
        HUDDrawing(kind: .box, x: x, y: y, width: w, height: h, label: label, colorHex: color)
    }
    private func arrow(_ x: Double, _ y: Double, _ ex: Double, _ ey: Double, label: String? = nil) -> HUDDrawing {
        HUDDrawing(kind: .arrow, x: x, y: y, endX: ex, endY: ey, label: label)
    }
    private func bounds(_ part: InkPart) -> CGRect {
        switch part.ink {
        case .stroke(let line): return line.outline().boundingRect
        case .words(let text, let c, let s, _): let z = size(text, s); return CGRect(x: c.x - z.width / 2, y: c.y - z.height / 2, width: z.width, height: z.height)
        case .wash(let r), .motion(_, let r): return r
        }
    }
    private func part(_ page: InkPage, _ item: HUDDrawing, _ name: String) throws -> InkPart {
        try XCTUnwrap(page.parts.first { $0.id == "\(item.id)-\(name)" }, name)
    }

    // MARK: - What the model asks for

    /// A flow in a row, as a model lays it out: boxes of one size, words of different lengths, an arrow back to the start.
    private func flow(_ colors: [String?] = ["blue", "green", "orange", "purple", "blue"]) -> [HUDDrawing] {
        let words = ["Read widely", "Notice good\nphrases", "Practice\nspeaking out loud", "Record &\nreview", "Speak"]
        var out: [HUDDrawing] = [label("How to become articulate", 756, 250)]
        for (i, w) in words.enumerated() {
            let x = 140.0 + Double(i) * 250
            out += [box(x, 400, 180, 90, colors[i]), label(w, x + 90, 445)]
            if i > 0 { out.append(arrow(x - 65, 445, x - 5, 445)) }
        }
        return out + [arrow(1230, 500, 230, 500), label("repeat every day", 756, 560)]
    }

    private func marks() -> [HUDDrawing] {
        [HUDDrawing(kind: .circle, x: 300, y: 300, width: 60, height: 60, label: "Start here", colorHex: "red"),
         box(600, 260, 220, 80, "blue", label: "Your price"),
         arrow(980, 420, 1180, 300, label: "Then this"),
         HUDDrawing(kind: .underline, x: 300, y: 600, width: 260, height: 20, colorHex: "green"),
         HUDDrawing(kind: .highlight, x: 640, y: 600, width: 300, height: 26, colorHex: "yellow"),
         HUDDrawing(kind: .line, x: 1000, y: 600, endX: 1300, endY: 640)]
    }

    private func column() -> [HUDDrawing] {
        var out = [label("Morning", 1100, 150)]
        for (i, w) in ["Wake up", "Drink a big glass of water", "Walk"].enumerated() {
            let y = 230.0 + Double(i) * 170
            out += [box(1000, y, 200, 80, i == 1 ? "green" : nil), label(w, 1100, y + 40)]
            if i > 0 { out.append(arrow(1100, y - 85, 1100, y - 5)) }
        }
        return out + [arrow(1210, 610, 1210, 270)]
    }

    /// The same kind of diagram with every step as the name of its box, as a model also asks for it: wide boxes close
    /// together, and arrows that start inside a box.
    private func namedColumn() -> [HUDDrawing] {
        var out = [label("How to become articulate", 756, 353, "blue")]
        for (i, w) in ["Read widely and aloud", "Practice speaking daily", "Get feedback and record yourself", "Refine vocabulary and clarity"].enumerated() {
            let y = 386.0 + Double(i) * 107
            out.append(box(496, y, 520, 86, ["blue", "green", "orange", "purple"][i], label: w))
            if i > 0 { out.append(arrow(756, y - 92, 756, y + 2)) }
        }
        return out
    }

    func testTheNameOfADiagramsBoxStandsInTheBox() throws {
        let items = namedColumn(), p = page(items)
        let boxes = items.filter { $0.kind == .box }
        var frames: [CGRect] = []
        for item in boxes {
            let frame = bounds(try part(p, item, "box")), words = try part(p, item, "words")
            XCTAssertTrue(frame.insetBy(dx: 6, dy: 4).contains(bounds(words)), "\(item.label ?? ""): \(bounds(words)) in \(frame)")
            XCTAssertEqual(p.parts.filter { $0.id == words.id }.count, 1, "Written once")
            XCTAssertLessThan(frame.width, 460, "The box fits its words")
            frames.append(frame)
        }
        for (a, b) in zip(frames, frames.dropFirst()) { XCTAssertGreaterThan(b.minY - a.maxY, 14, "Room for an arrow") }
        // The title is a title: above everything, with its line.
        let title = bounds(try part(p, items[0], "words"))
        XCTAssertLessThan(title.maxY, frames[0].minY)
        _ = try part(p, items[0], "title line")
    }

    @MainActor func testWordsThatWrapKeepTheirLastLine() {
        for text in ["Speak", "Get feedback and record yourself", "Refine vocabulary\nand clarity", "One long step that needs quite a few words, on three lines or more, to say everything"] {
            let size = NSHostingView(rootView: InkWords(text: text, size: InkPage.wordSize)).fittingSize, needed = InkPage.textSize(text, InkPage.wordSize)
            XCTAssertGreaterThanOrEqual(size.height, needed.height - 1.5, text)
            XCTAssertLessThan(size.height, needed.height + 12, "No line more than was planned for: \(text)")
            XCTAssertLessThan(size.width, needed.width + 12, text)
        }
    }

    func testMarksOnTheScreenStayWhereTheyAre() throws {
        // "Drag this here": an arrow between two things that were found on the screen is no diagram.
        var from = box(200, 300, 260, 44, "blue", label: "This file"), to = box(900, 500, 300, 160, "green", label: "Drop it here")
        let drag = arrow(462, 322, 898, 560)
        XCTAssertTrue(InkPage.isDiagram([from, to, drag]))
        from.isOnTarget = true; to.isOnTarget = true
        XCTAssertFalse(InkPage.isDiagram([from, to, drag]))
        let p = page([from, to, drag])
        for item in [from, to] {
            let r = bounds(try part(p, item, "box")), words = bounds(try part(p, item, "words"))
            XCTAssertEqual(r.midX, item.x + item.width / 2, accuracy: 8); XCTAssertEqual(r.width, item.width, accuracy: 16)
            XCTAssertLessThan(words.midY, item.y, "The name stands above what is marked")
        }
        XCTAssertFalse(InkPage.isDiagram(marks()))
        XCTAssertTrue(from.moved(by: CGVector(dx: 5, dy: 5)).isOnTarget)
    }

    private func branches() -> [HUDDrawing] {
        [box(660, 220, 190, 80, "blue"), label("Is it urgent?", 755, 260),
         box(420, 480, 160, 80, "green"), label("Do it now", 500, 520),
         box(930, 480, 160, 80, "orange"), label("Plan it", 1010, 520),
         arrow(720, 300, 520, 475), arrow(800, 300, 1000, 475), label("yes", 580, 380), label("no", 940, 380)]
    }

    // MARK: - Layout

    func testBoxesFitTheirWordsAndStandInLine() throws {
        let items = flow(), page = page(items), boxes = items.filter { $0.kind == .box }
        let rects = try boxes.map { bounds(try part(page, $0, "box")) }
        for (item, r) in zip(boxes, rects) {
            let words = bounds(try part(page, item, "words"))
            XCTAssertTrue(r.insetBy(dx: 6, dy: 6).contains(words), "\(words) in \(r)")
            XCTAssertTrue(screen.contains(r))
        }
        for (a, b) in zip(rects, rects.dropFirst()) {
            XCTAssertEqual(a.midY, b.midY, accuracy: 6)
            XCTAssertEqual(a.height, b.height, accuracy: 9)
            XCTAssertGreaterThan(b.minX - a.maxX, 24)
        }
        let gaps = zip(rects, rects.dropFirst()).map { $1.minX - $0.maxX }
        XCTAssertLessThan(gaps.max()! - gaps.min()!, 9)
    }

    func testWordsInABoxAreNotWrittenTwice() {
        let items = flow(), page = page(items)
        let words = page.parts.compactMap { part -> String? in if case .words(let t, _, _, _) = part.ink { return t }; return nil }
        XCTAssertEqual(words.count, Set(words).count)
        XCTAssertEqual(words.count, 7)
    }

    func testArrowsRunFromEdgeToEdgeAndAroundWhatIsBetween() throws {
        let items = flow(), page = page(items), boxes = try items.filter { $0.kind == .box }.map { bounds(try part(page, $0, "box")).insetBy(dx: 5, dy: 5) }
        for item in items where item.kind == .arrow {
            guard case .stroke(let shaft) = try part(page, item, "arrow0").ink else { return XCTFail("no shaft") }
            for b in boxes { XCTAssertFalse(shaft.points.contains { b.contains($0) }, "an arrow goes through a box") }
        }
        let back = try XCTUnwrap(items.last { $0.kind == .arrow }), r = bounds(try part(page, back, "arrow0"))
        XCTAssertGreaterThan(r.maxY, boxes.map(\.maxY).max()! + 30)
        let note = try XCTUnwrap(items.last)
        XCTAssertGreaterThan(bounds(try part(page, note, "words")).minY, r.maxY, "the words stay clear of the arrow")
    }

    func testWordsBesideArrowsStayApart() throws {
        let items = branches(), page = page(items)
        let words = page.parts.filter { if case .words = $0.ink { return true }; return false }.map(bounds)
        XCTAssertEqual(words.count, 5)
        for (i, a) in words.enumerated() { for b in words[(i + 1)...] { XCTAssertFalse(a.intersects(b), "\(a) \(b)") } }
        let yes = bounds(try part(page, items[8], "words")), no = bounds(try part(page, items[9], "words"))
        XCTAssertLessThan(yes.maxX, no.minX)
        for item in items where item.kind == .arrow {
            guard case .stroke(let shaft) = try part(page, item, "arrow0").ink else { return XCTFail("no shaft") }
            for w in [yes, no] { XCTAssertFalse(shaft.points.contains { w.insetBy(dx: 2, dy: 4).contains($0) }, "words on an arrow") }
        }
    }

    func testAnArrowStartsAtItsWords() throws {
        for (x, y) in [(1180.0, 300.0), (700, 300), (980, 700), (985, 120), (1300, 425)] {
            let item = arrow(980, 420, x, y, label: "Then this"), page = page([item]), words = bounds(try part(page, item, "words"))
            guard case .stroke(let shaft) = try part(page, item, "arrow0").ink else { return XCTFail("no shaft") }
            XCTAssertFalse(shaft.points.contains { words.insetBy(dx: 2, dy: 4).contains($0) }, "to \(x), \(y)")
            XCTAssertLessThan(hypot(words.midX - 980, words.midY - 420), 80)
        }
    }

    /// A cycle as a model lays it out: two arrows between the same two boxes, and words that stand by themselves.
    private func cycle() -> [HUDDrawing] {
        [label("The water cycle", 1100, 70), box(900, 160, 400, 90), label("Clouds", 1100, 205), box(900, 700, 400, 90), label("Sea", 1100, 745),
         arrow(930, 695, 930, 255), arrow(1270, 255, 1270, 695), label("Evaporation", 780, 470), label("Rain", 1390, 470),
         label("Warm air rises", 300, 400), label("It cools high up", 300, 412), label("Drops grow heavy", 300, 424)]
    }

    /// When the boxes alone came closer together, the words and the arrows beside them were left behind.
    func testADiagramWithLooseWordsStandsAsItWasAskedFor() throws {
        let items = cycle(), page = page(items)
        for i in [1, 3] {
            let r = bounds(try part(page, items[i], "box"))
            XCTAssertLessThan(InkPen.distance(CGPoint(x: r.midX, y: r.midY), CGPoint(x: 1100, y: items[i].y + 45)), 8)
            XCTAssertEqual(r.width, 400, accuracy: 14)
        }
        for (i, x) in [(5, 930.0), (6, 1270)] {
            guard case .stroke(let shaft) = try part(page, items[i], "arrow0").ink else { return XCTFail("no shaft") }
            XCTAssertEqual(shaft.points[0].x, x, accuracy: 4, "each arrow keeps its own side")
        }
        for i in [7, 8, 9] {
            let r = bounds(try part(page, items[i], "words"))
            XCTAssertLessThan(InkPen.distance(CGPoint(x: r.midX, y: r.midY), CGPoint(x: items[i].x, y: items[i].y)), 2)
        }
        let words = page.parts.filter { if case .words = $0.ink { return true }; return false }.map(bounds)
        for (i, a) in words.enumerated() { for b in words[(i + 1)...] { XCTAssertFalse(a.intersects(b), "\(a) \(b)") } }
    }

    func testTakingAWordAwayLeavesTheRestOfADiagramWhereItIs() throws {
        let items = flow() + [label("a note", 300, 800)], fewer = Array(items.dropLast()), first = page(items)
        XCTAssertEqual(first.isAsAsked, true)
        let then = InkPage.compose(fewer, in: screen, notchHeight: 0, asAsked: first.isAsAsked, textSize: size, luminance: { _ in 0.1 })
        XCTAssertEqual(bounds(try part(then, items[1], "box")), bounds(try part(first, items[1], "box")))
        XCTAssertEqual(page(fewer).isAsAsked, false, "alone it is put in line")
    }

    func testMarksStayWhereTheyWereAskedFor() throws {
        let items = marks(), page = page(items)
        let box = bounds(try part(page, items[1], "box"))
        XCTAssertEqual(box.midX, 710, accuracy: 5); XCTAssertEqual(box.midY, 300, accuracy: 5)
        // As far as the pen may go past an edge: a corner slips by 2.2, the side bows by 2.6 (or, where the line runs past its
        // start, climbs by 3.6), the hand drifts by 0.95, and half the line is 2.25 wide at its thickest.
        let past = 2.2 + 0.95 + 2.25
        XCTAssertEqual(box.width, 220, accuracy: 2 * (past + 2.6)); XCTAssertEqual(box.height, 80, accuracy: 2 * past + 2.6 + 3.6)
        let circle = bounds(try part(page, items[0], "circle"))
        XCTAssertTrue(circle.contains(CGRect(x: 275, y: 275, width: 50, height: 50)))
        XCTAssertEqual(circle.midX, 300, accuracy: 8)
        guard case .stroke(let shaft) = try part(page, items[2], "arrow0").ink else { return XCTFail("no shaft") }
        XCTAssertLessThan(InkPen.distance(shaft.points.last!, CGPoint(x: 1180, y: 300)), 5)
        XCTAssertEqual(page.parts.filter { if case .words = $0.ink { return true }; return false }.count, 3)
    }

    // MARK: - What lies over the ink

    func testAPictureStandsClearOfTheBar() {
        let bar = CGRect(x: 606, y: 40, width: 300, height: 40)
        func page(_ items: [HUDDrawing]) -> InkPage {
            InkPage.compose(items, in: screen, notchHeight: 32, bar: bar, textSize: size, luminance: { _ in 0.1 })
        }
        let steps = ["Read", "Listen", "Write"].enumerated().map { box(660, 130 + Double($0.offset) * 120, 190, 80, label: $0.element) }
        let high = [label("How to speak well", 756, 60)] + steps
        XCTAssertTrue(self.page(high).areas.contains { $0.intersects(bar) }, "the title would be under it")
        XCTAssertFalse(page(high).areas.contains { $0.intersects(bar) })
        // All of it moves, so it is still one drawing.
        let before = self.page(high).areas, after = page(high).areas, d = after[0].minY - before[0].minY
        XCTAssertGreaterThan(d, 0)
        for (a, b) in zip(before, after) { XCTAssertEqual(b.minY - a.minY, d, accuracy: 0.01); XCTAssertEqual(a.minX, b.minX, accuracy: 0.01) }
        // What is clear of it stays, and so does a mark on something.
        XCTAssertEqual(page(steps).areas, self.page(steps).areas)
        var marks = high
        for i in marks.indices { marks[i].isOnTarget = true }
        XCTAssertEqual(page(marks).areas, self.page(marks).areas)
    }

    func testAReplyKeepsOffTheInk() {
        let area = CGRect(x: 8, y: 40, width: 1496, height: 934), home = CGPoint(x: 756, y: 160), card = CGSize(width: 380, height: 120)
        func rect(_ c: CGPoint, _ z: CGSize) -> CGRect { CGRect(x: c.x - z.width / 2, y: c.y - z.height / 2, width: z.width, height: z.height) }
        func place(_ ink: [CGRect], _ z: CGSize, last: CGRect? = nil) -> CGPoint { HUDCanvasView.replyCenter(near: home, clearOf: ink, cardSize: z, last: last, area: area) }
        XCTAssertEqual(place([], card), home)
        XCTAssertEqual(place([CGRect(x: 100, y: 500, width: 900, height: 300)], card), home, "nothing in the way")
        for items in [flow(), column(), namedColumn()] {
            let ink = page(items.map { $0.moved(by: CGVector(dx: 0, dy: -150)) }).areas, at = place(ink, card)
            XCTAssertFalse(ink.contains { $0.intersects(rect(at, card)) })
            XCTAssertTrue(area.contains(rect(at, card)))
            // It grows while it comes in, and stays where it is as long as there is room.
            let taller = CGSize(width: 380, height: 150), first = rect(at, card), grown = place(ink, taller, last: first)
            if !ink.contains(where: { $0.intersects(CGRect(x: first.minX, y: first.minY, width: 380, height: 150)) }), at != home, first.minY + 150 <= area.maxY {
                XCTAssertEqual(rect(grown, taller).minY, first.minY, accuracy: 0.01)
                XCTAssertEqual(grown.x, at.x, accuracy: 0.01)
            }
        }
        // No room anywhere: it covers as little as it can, and stays on the screen.
        let full = place([CGRect(x: 0, y: 0, width: 1512, height: 700), CGRect(x: 0, y: 700, width: 700, height: 282)], CGSize(width: 900, height: 200))
        XCTAssertTrue(area.contains(rect(full, CGSize(width: 900, height: 200))))
        XCTAssertGreaterThan(full.y, 700)
    }

    func testANameKeepsOffOtherMarks() throws {
        let upper = box(400, 300, 300, 100), lower = box(400, 420, 300, 100, label: "Your price")
        let page = page([upper, lower]), words = bounds(try part(page, lower, "words"))
        XCTAssertFalse(words.intersects(CGRect(x: 400, y: 300, width: 300, height: 100)))
        XCTAssertGreaterThan(words.minY, 515, "under its own box")
        // A frame around it is no obstacle: the name stands above its own mark, as always.
        let frame = box(200, 150, 800, 500), inside = box(400, 420, 300, 100, label: "Your price")
        XCTAssertLessThan(bounds(try part(self.page([frame, inside]), inside, "words")).maxY, 420)
    }

    func testDrawnInWhiteOrBlackUnlessAColorWasAskedFor() {
        for dark in [true, false] {
            let items = [box(300, 300, 200, 80), HUDDrawing(kind: .circle, x: 700, y: 300), arrow(800, 300, 900, 380), HUDDrawing(kind: .underline, x: 300, y: 600, width: 260, height: 20)]
            XCTAssertTrue(page(items, luminance: dark ? 0.1 : 0.9).parts.allSatisfy { $0.color == .main(onDark: dark) })
            XCTAssertTrue(page(flow([nil, nil, nil, nil, nil]), luminance: dark ? 0.1 : 0.9).parts.allSatisfy { $0.color == .main(onDark: dark) })
        }
        // Black when nobody knows what is behind it.
        for items in [flow([nil, nil, nil, nil, nil]), [box(300, 300, 200, 80)]] {
            let page = InkPage.compose(items, in: screen, notchHeight: 32, textSize: size, luminance: { _ in nil })
            XCTAssertTrue(!page.parts.isEmpty && page.parts.allSatisfy { !$0.onDark && $0.color == .main(onDark: false) })
        }
        XCTAssertGreaterThan(InkColor.main(onDark: true).luminance, 0.95)
        XCTAssertLessThan(InkColor.main(onDark: false).luminance, 0.1)
        XCTAssertNotEqual(page([box(300, 300, 200, 80, "red")]).parts[0].color, .main(onDark: true))
    }

    func testOneThingAfterTheOther() {
        let page = page(flow())
        XCTAssertTrue(page.parts.first?.id.hasSuffix("words") == true, "the title comes first")
        for (a, b) in zip(page.parts, page.parts.dropFirst()) { XCTAssertEqual(b.start, a.start + a.duration, accuracy: 0.001) }
        XCTAssertLessThanOrEqual(page.seconds, InkPage.longest + 0.001)
        XCTAssertLessThan(self.page(Array(marks().prefix(1))).seconds, 1)
    }

    func testWhatIsAlreadyDrawnIsNotDrawnAgain() {
        let items = marks(), page = page(items, drawn: Set(items.prefix(5).map(\.id)))
        XCTAssertTrue(page.parts.filter { !$0.id.hasPrefix(items[5].id.uuidString) }.allSatisfy { $0.duration == 0 })
        XCTAssertEqual(page.parts.last?.start, 0)
    }

    func testTheSameDrawingAlwaysLooksTheSame() {
        let items = flow()
        XCTAssertEqual(page(items).parts, page(items).parts)
    }

    func testInkShowsUpOnDarkAndLight() {
        for name in [nil, "blue", "green", "yellow", "red", "purple", "pink", "orange", "white", "black", "#222222", "#F4F4F4", "#3366FF"] {
            let dark = InkColor.named(name, onDark: true) ?? .main(onDark: true), light = InkColor.named(name, onDark: false) ?? .main(onDark: false)
            XCTAssertGreaterThan(dark.luminance, 0.42, name ?? "none")
            XCTAssertLessThan(light.luminance, 0.56, name ?? "none")
        }
        XCTAssertNil(InkColor.named("a nice one", onDark: true))
    }

    func testStrokesSurviveOddShapes() {
        for (w, h) in [(0.0, 0.0), (1, 900), (4000, 2), (28, 22)] {
            let page = page([box(-50, -50, w, h), HUDDrawing(kind: .circle, x: 5, y: 5, width: w, height: h), arrow(10, 10, 10, 10),
                             HUDDrawing(kind: .underline, x: 3, y: 970, width: w, height: h)])
            for part in page.parts { XCTAssertFalse(bounds(part).isNull && part.id.hasSuffix("box"), "\(w)x\(h)"); XCTAssertTrue(bounds(part).minX.isFinite) }
        }
        XCTAssertTrue(page([]).parts.isEmpty)
    }

    /// What was laid out is also on the screen: ink where every stroke, word and highlight should be, none elsewhere.
    @MainActor func testEveryPartIsVisible() throws {
        for items in [flow(), marks()] {
            for dark in [true, false] {
                let page = InkPage.compose(items, in: screen, notchHeight: 32, drawn: Set(items.map(\.id)), textSize: InkPage.textSize, luminance: { _ in dark ? 0.1 : 0.95 })
                let image = try XCTUnwrap(ImageRenderer(content: InkPageView(page: page).frame(width: screen.width, height: screen.height)
                    .background(dark ? Color.black : Color.white)).cgImage)
                let w = image.width, h = image.height
                var pixels = [UInt8](repeating: 0, count: w * h)
                let context = try XCTUnwrap(CGContext(data: &pixels, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w, space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue))
                context.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
                func ink(_ r: CGRect) -> Int {
                    let r = r.integral.intersection(screen)
                    return (Int(r.minY)..<Int(r.maxY)).reduce(0) { n, y in n + (Int(r.minX)..<Int(r.maxX)).filter { dark ? pixels[y * w + $0] > 40 : pixels[y * w + $0] < 248 }.count }
                }
                for part in page.parts {
                    let r: CGRect
                    if case .words(let text, let c, let s, _) = part.ink { let z = InkPage.textSize(text, s); r = CGRect(x: c.x - z.width / 2, y: c.y - z.height / 2, width: z.width, height: z.height) } else { r = bounds(part) }
                    // The middle of a word is all its own; a shape may be hollow there.
                    if case .words = part.ink { XCTAssertGreaterThan(ink(r.insetBy(dx: r.width * 0.1, dy: r.height * 0.2)), 60, "\(part.id) \(dark)") } else { XCTAssertGreaterThan(ink(r), 12, "\(part.id) \(dark)") }
                }
                XCTAssertEqual(ink(CGRect(x: 20, y: 700, width: 1400, height: 200)), 0)
            }
        }
    }

    // MARK: - Pictures

    /// Writes pictures of the drawings to look at: `INK_PICTURES=/some/folder swift test --filter InkDrawingTests/testPictures`
    @MainActor func testPictures() throws {
        guard let folder = ProcessInfo.processInfo.environment["INK_PICTURES"] else { throw XCTSkip("only on request") }
        for (name, items) in [("flow", flow()), ("plain", flow([nil, nil, nil, nil, nil])), ("marks", marks()), ("column", column()), ("branches", branches()), ("named", namedColumn())] {
            for dark in [true, false] {
                let page = InkPage.compose(items, in: screen, notchHeight: 32, drawn: Set(items.map(\.id)), textSize: InkPage.textSize, luminance: { _ in dark ? 0.1 : 0.95 })
                let view = InkPageView(page: page).frame(width: screen.width, height: screen.height).background(dark ? Color(white: 0.11) : Color(white: 0.97))
                let renderer = ImageRenderer(content: view)
                renderer.scale = 1.5
                let image = try XCTUnwrap(renderer.cgImage), data = try XCTUnwrap(NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:]))
                try data.write(to: URL(fileURLWithPath: folder).appendingPathComponent("\(name)-\(dark ? "dark" : "light").png"))
            }
        }
    }
}
