import AppKit
import SwiftUI

/// The ink for one drawing: light on a dark background and dark on a light one.
struct InkColor: Equatable, Sendable {
    var red: Double, green: Double, blue: Double

    init(_ hex: UInt32) {
        red = Double(hex >> 16 & 255) / 255; green = Double(hex >> 8 & 255) / 255; blue = Double(hex & 255) / 255
    }

    var color: Color { Color(red: red, green: green, blue: blue) }
    var luminance: Double { 0.2126 * red + 0.7152 * green + 0.0722 * blue }

    func mixed(with other: InkColor, _ t: Double) -> InkColor {
        var out = self
        out.red += (other.red - red) * t; out.green += (other.green - green) * t; out.blue += (other.blue - blue) * t
        return out
    }

    /// White or black, whichever shows up there. This is what Benson draws with unless a color was asked for.
    static func main(onDark: Bool) -> InkColor { InkColor(onDark ? 0xFFFFFF : 0x111111) }

    /// What an animation lies on, so that it can be followed over any page: a sheet as dark or as light as the page.
    static func paper(onDark: Bool) -> InkColor { InkColor(onDark ? 0x1C1D21 : 0xFCFBF8) }
    static let paperStrength = 0.93

    /// The color of a highlighter, which has to shine through.
    static func highlighter(_ name: String?) -> InkColor {
        switch name?.lowercased() {
        case "blue", "cyan", "sky": return InkColor(0x7CC8FF)
        case "green", "mint": return InkColor(0x7CE38B)
        case "orange", "amber": return InkColor(0xFFB347)
        case "red", "coral": return InkColor(0xFF7D75)
        case "purple", "violet": return InkColor(0xC49BFF)
        case "pink", "magenta": return InkColor(0xFF8FC4)
        case let hex? where hex.hasPrefix("#"): return named(hex, onDark: true) ?? InkColor(0xFFDD33)
        default: return InkColor(0xFFDD33)
        }
    }

    /// `name` is a color name or #RRGGBB. nil when it is neither.
    static func named(_ name: String?, onDark: Bool) -> InkColor? {
        guard let name = name?.lowercased().trimmingCharacters(in: .whitespacesAndNewlines), !name.isEmpty else { return nil }
        func pick(_ dark: UInt32, _ light: UInt32) -> InkColor { InkColor(onDark ? dark : light) }
        switch name {
        case "blue", "cyan", "sky": return pick(0x9BE0FF, 0x1673D8)
        case "green", "mint": return pick(0xA9F5C0, 0x178A4C)
        case "orange", "amber": return pick(0xFFD37A, 0xD9780A)
        case "yellow", "gold": return pick(0xFFE680, 0xB58100)
        case "red", "coral": return pick(0xFF9A94, 0xD63A32)
        case "purple", "violet": return pick(0xD3B8FF, 0x7A45D6)
        case "pink", "magenta": return pick(0xFFA9D2, 0xCF3E8C)
        case "white", "black": return main(onDark: onDark)
        default:
            let digits = name.replacingOccurrences(of: "#", with: "")
            guard digits.count == 6, let hex = UInt32(digits, radix: 16) else { return nil }
            // The color that was asked for, moved only as far as it takes to see it.
            let asked = InkColor(hex)
            if onDark, asked.luminance < 0.5 { return asked.mixed(with: InkColor(0xFFFFFF), 0.6 - asked.luminance) }
            if !onDark, asked.luminance > 0.4 { return asked.mixed(with: InkColor(0x000000), min(0.7, asked.luminance)) }
            return asked
        }
    }
}

/// One thing the pen does: a stroke, a few words, or a wash of highlighter.
struct InkPart: Identifiable, Equatable {
    enum Ink: Equatable {
        case stroke(InkLine)
        /// `tilt` in radians.
        case words(String, center: CGPoint, size: CGFloat, tilt: Double)
        case wash(CGRect)
        /// It moves, on paper of its own.
        case motion(InkMotion, CGRect)
    }

    let id: String
    /// The drawing it belongs to.
    let item: UUID
    let ink: Ink
    let color: InkColor
    let onDark: Bool
    /// It is about something on the screen, not part of a picture of its own.
    var isMark = false
    /// Seconds after the drawing appears.
    var start: Double = 0
    var duration: Double = 0

    /// Where the ink is. What runs across the screen is taken in pieces, so that the empty corners beside it stay free.
    func areas(textSize: (String, CGFloat) -> CGSize) -> [CGRect] {
        switch ink {
        case .wash(let r), .motion(_, let r): return [r]
        case .words(let text, let c, let size, _):
            let z = textSize(text, size)
            return [CGRect(x: c.x - z.width / 2, y: c.y - z.height / 2, width: z.width, height: z.height)]
        case .stroke(let line):
            // A shape that comes back to where it began takes all the room inside it.
            guard let a = line.points.first, let b = line.points.last, InkPen.distance(a, b) > 60 else { return [line.bounds.insetBy(dx: 6, dy: 6)] }
            let step = max(1, (line.points.count + 3) / 4)
            return stride(from: 0, to: line.points.count, by: step).map { from in
                line.points[from...min(line.points.count - 1, from + step)].reduce(CGRect.null) { $0.union(CGRect(origin: $1, size: .zero)) }.insetBy(dx: -3, dy: -3)
            }
        }
    }
}

extension InkPart {
    func moved(by d: CGVector) -> InkPart {
        let to: Ink
        switch ink {
        case .stroke(let line): to = .stroke(line.moved(by: d))
        case .words(let text, let c, let size, let tilt): to = .words(text, center: CGPoint(x: c.x + d.dx, y: c.y + d.dy), size: size, tilt: tilt)
        case .wash(let r): to = .wash(r.offsetBy(dx: d.dx, dy: d.dy))
        case .motion(let motion, let r): to = .motion(motion, r.offsetBy(dx: d.dx, dy: d.dy))
        }
        return InkPart(id: id, item: item, ink: to, color: color, onDark: onDark, isMark: isMark, start: start, duration: duration)
    }
}

/// Turns the shapes the model asked for into a drawing: boxes fit the words in them and stand in line, arrows go from
/// edge to edge, and one thing is drawn after the other. Shapes around things on the screen stay exactly there.
struct InkPage {
    var parts: [InkPart] = []
    /// How long it takes to draw what is new.
    var seconds: Double = 0
    /// Goes up when what was drawn is moved.
    var moves = 0
    /// The room that the ink takes.
    var areas: [CGRect] = []
    /// How far down it went to be clear of the bar.
    private(set) var aside: CGFloat = 0
    /// Whether a diagram stands as it was asked for (true) or was put in line (false). Nil without a diagram.
    private(set) var isAsAsked: Bool?

    static let wordSize: CGFloat = 22
    static let titleSize: CGFloat = 31
    static let longest: Double = 2.6

    /// The size of the letters that makes these words fill the space that was asked for.
    static func letters(filling item: HUDDrawing, textSize: (String, CGFloat) -> CGSize) -> CGFloat? {
        guard item.fillsItsSize, let text = item.label, !text.isEmpty else { return nil }
        let z = textSize(text, 100)
        guard z.width > 0, z.height > 0 else { return nil }
        return min(400, max(12, 100 * min(item.width / z.width, item.height / z.height)))
    }

    @MainActor static func textSize(_ text: String, _ size: CGFloat) -> CGSize {
        let font = NSFont(name: InkPen.handwriting, size: size) ?? .systemFont(ofSize: size, weight: .medium)
        let box = (text as NSString).boundingRect(
            with: CGSize(width: size * 13, height: 400), options: [.usesLineFragmentOrigin], attributes: [.font: font])
        return CGSize(width: ceil(box.width), height: ceil(box.height))
    }

    /// The room that words in one line take.
    @MainActor static func lineSize(_ text: String, _ size: CGFloat) -> CGSize {
        let z = (text as NSString).size(withAttributes: [.font: NSFont(name: InkPen.handwriting, size: size) ?? .systemFont(ofSize: size, weight: .medium)])
        return CGSize(width: ceil(z.width), height: ceil(z.height))
    }

    /// The label with the size its words take when they fill `room`.
    @MainActor static func label(_ item: HUDDrawing, filling room: CGSize) -> HUDDrawing {
        func sized(_ z: CGSize) -> HUDDrawing {
            var out = HUDDrawing(id: item.id, kind: item.kind, x: item.x, y: item.y, width: z.width, height: z.height,
                                 label: item.label, colorHex: item.colorHex, persist: item.persist)
            out.isOnTarget = item.isOnTarget
            out.fillsItsSize = true
            return out
        }
        let asked = sized(room)
        guard let text = item.label, let size = letters(filling: asked, textSize: textSize) else { return item }
        return sized(textSize(text, size))
    }

    // MARK: - Layout

    private struct Box { let index: Int; let asked: CGRect; var rect: CGRect; var words: String }

    /// The boxes of a diagram with what is written in them: words placed inside a box, or the box's own name when an
    /// arrow leads from box to box. `inside` are the words that were placed.
    private static func diagram(_ items: [HUDDrawing], at origin: CGPoint) -> (boxes: [Box], inside: Set<Int>) {
        func local(_ x: Double, _ y: Double) -> CGPoint { CGPoint(x: x - origin.x, y: y - origin.y) }
        var boxes: [Box] = [], inside: Set<Int> = []
        for i in items.indices where items[i].kind == .box && !items[i].isOnTarget {
            let r = CGRect(origin: local(items[i].x, items[i].y), size: CGSize(width: max(28, items[i].width), height: max(22, items[i].height)))
            boxes.append(Box(index: i, asked: r, rect: r, words: ""))
        }
        for i in items.indices where items[i].kind == .label {
            guard let text = items[i].label, !text.isEmpty else { continue }
            let p = local(items[i].x, items[i].y)
            guard let b = boxes.indices.filter({ boxes[$0].asked.contains(p) }).min(by: { boxes[$0].asked.width * boxes[$0].asked.height < boxes[$1].asked.width * boxes[$1].asked.height }) else { continue }
            boxes[b].words += (boxes[b].words.isEmpty ? "" : "\n") + text
            inside.insert(i)
        }
        // A box with other boxes in it is a frame around them, not a box around its words.
        boxes = boxes.filter { outer in !boxes.contains { $0.index != outer.index && outer.asked.contains(CGPoint(x: $0.asked.midX, y: $0.asked.midY)) && $0.asked.width < outer.asked.width } }
        let connected = items.contains { arrow in
            guard arrow.kind == .arrow, let x = arrow.endX, let y = arrow.endY,
                  let from = box(near: local(arrow.x, arrow.y), among: boxes), let to = box(near: local(x, y), among: boxes) else { return false }
            return from.index != to.index
        }
        if connected || boxes.contains(where: { !$0.words.isEmpty }) {
            for b in boxes.indices where boxes[b].words.isEmpty { boxes[b].words = items[boxes[b].index].label ?? "" }
        }
        return (boxes.filter { !$0.words.isEmpty }, inside)
    }

    /// Whether these are a diagram: boxes with words of their own, not marks on what is on the screen.
    static func isDiagram(_ items: [HUDDrawing]) -> Bool { !diagram(items, at: .zero).boxes.isEmpty }

    /// `items` in global coordinates, in the order they were asked for. `drawn` are already on the page. `bar`: Benson's bar
    /// lies over the ink, so a picture stands clear of it. `asAsked`: how the diagram stood before a part of it was added or
    /// taken away, so that the rest stays there.
    static func compose(
        _ items: [HUDDrawing], in screen: CGRect, notchHeight: CGFloat, bar: CGRect? = nil, drawn: Set<UUID> = [],
        aside: CGFloat? = nil, asAsked: Bool? = nil, textSize: (String, CGFloat) -> CGSize, luminance: (CGRect) -> Double?
    ) -> InkPage {
        let rects = items.map { HUDCanvasView.drawingRectLocal(for: $0, in: screen, withName: false) }
        func local(_ x: Double, _ y: Double) -> CGPoint { CGPoint(x: x - screen.minX, y: y - screen.minY) }

        var (diagram, inBox) = diagram(items, at: screen.origin)
        let isAsAsked = asAsked ?? hasLooseEnds(items, boxes: diagram, inBox: inBox, at: screen.origin)
        if isAsAsked { keepPlaces(&diagram, screen: screen.size, textSize: textSize) } else { arrange(&diagram, screen: screen.size, notchHeight: notchHeight, textSize: textSize) }
        let isDiagram = !diagram.isEmpty
        let placed = Dictionary(uniqueKeysWithValues: diagram.map { ($0.index, $0) })
        let all = diagram.reduce(CGRect.null) { $0.union($1.rect) }

        // One ink for a diagram, so that it looks like one drawing; a mark on something takes the ink that shows up there. When
        // nobody knows what is there it is black: that still shows on a dark page by its bright edge, while white is easy to miss
        // on a light page full of words.
        let pageDark = (diagram.first.flatMap { luminance(all.insetBy(dx: -40, dy: -40).offsetBy(dx: screen.minX + items[$0.index].dragged.dx, dy: screen.minY + items[$0.index].dragged.dy)) }).map { $0 < 0.6 }
        func onDark(_ i: Int) -> Bool {
            if isDiagram, let pageDark { return pageDark }
            return (luminance(rects[i].offsetBy(dx: screen.minX + items[i].dragged.dx, dy: screen.minY + items[i].dragged.dy)) ?? 1) < 0.6
        }

        let isPicture = DrawingsOnScreen.isPicture(items)
        var page = InkPage(), below = all.isNull ? 0 : all.maxY
        func add(_ i: Int, _ name: String, _ ink: InkPart.Ink, _ color: InkColor, _ dark: Bool, _ seconds: Double) {
            page.parts.append(InkPart(id: "\(items[i].id)-\(name)", item: items[i].id, ink: ink, color: color, onDark: dark, isMark: items[i].isOnTarget || !isPicture, duration: drawn.contains(items[i].id) || items[i].isDrawn ? 0 : seconds))
        }
        func write(_ i: Int, _ text: String, _ center: CGPoint, _ size: CGFloat, _ color: InkColor, _ dark: Bool) {
            var pen = InkPen(id: items[i].id, salt: 3)
            add(i, "words", .words(text, center: center, size: size, tilt: Double(pen.random()) * 0.012), color, dark, min(0.45, 0.14 + Double(text.count) * 0.012))
        }
        func draw(_ i: Int, _ line: InkLine, _ name: String, _ color: InkColor, _ dark: Bool) {
            add(i, name, .stroke(line), color, dark, min(0.5, max(0.07, Double(line.length) / 950)))
        }

        // Words that stand on their own in a diagram, and marks with a name next to them.
        let loose = isDiagram ? items.indices.filter { items[$0].kind == .label && !inBox.contains($0) && !(items[$0].label ?? "").isEmpty } : []
        let title = loose.filter { local(items[$0].x, items[$0].y).y < all.minY }.min { items[$0].y < items[$1].y }
        let named = HUDCanvasView.resolvedCalloutChipLayouts(
            for: items.indices.filter { !inBox.contains($0) && !items[$0].fillsItsSize && !loose.contains($0) && ![.arrow, .animation].contains(items[$0].kind) && placed[$0]?.words != items[$0].label }.map { items[$0] }, in: screen, notchHeight: notchHeight,
            marks: Dictionary(uniqueKeysWithValues: items.indices.filter { ![.label, .arrow, .line].contains(items[$0].kind) }.map { (items[$0].id, placed[$0]?.rect ?? rects[$0]) }),
            size: { textSize($0, wordSize - 2) })

        // Arrows that stay where they were asked for need no words moved along with them.
        let namesArrow = isAsAsked ? [:] : wordsOfArrows(items, words: loose.filter { $0 != title }, at: screen.origin)

        func onScreen(_ p: CGPoint, _ z: CGSize) -> CGPoint {
            CGPoint(x: min(max(p.x, z.width / 2 + 16), max(z.width / 2 + 16, screen.width - z.width / 2 - 16)),
                    y: min(max(p.y, max(notchHeight, 26) + 20 + z.height / 2), screen.height - 20 - z.height / 2))
        }

        var looseWords: [Int] = []
        for i in items.indices {
            let item = items[i], dark = onDark(i), ink = InkColor.named(item.colorHex, onDark: dark), r = rects[i]
            let main = InkColor.main(onDark: dark), accent = ink ?? main
            var pen = InkPen(id: item.id)
            switch item.kind {
            case .box:
                if let box = placed[i] {
                    draw(i, pen.box(box.rect), "box", accent, dark)
                    write(i, box.words, CGPoint(x: box.rect.midX, y: box.rect.midY), wordSize, main, dark)
                } else {
                    draw(i, pen.box(r), "box", accent, dark)
                }
            case .circle, .ripple:
                draw(i, pen.circle(item.kind == .circle ? r.insetBy(dx: -r.width * 0.125 - 5, dy: -r.height * 0.125 - 5) : r), "circle", accent, dark)
            case .highlight:
                add(i, "wash", .wash(r), InkColor.highlighter(item.colorHex), dark, 0.3)
            case .underline:
                let y = item.endY.map { max(item.y, $0) - screen.minY + 3 } ?? (r.maxY + 3)
                let a = item.endX.map { min(item.x, $0) } ?? item.x, b = item.endX.map { max(item.x, $0) } ?? (item.x + item.width)
                draw(i, pen.underline(CGPoint(x: a - screen.minX, y: y), CGPoint(x: max(b, a + 24) - screen.minX, y: y)), "underline", accent, dark)
            case .arrow, .line:
                let isArrow = item.kind == .arrow
                let a = local(item.x, item.y), b = local(item.endX ?? item.x + (isArrow ? 70 : 90), item.endY ?? item.y + (isArrow ? 45 : 0))
                let asked = shortened(from: a, to: b, among: diagram)
                let route = isAsAsked && !diagram.contains { crosses($0.rect, asked[0], asked[1]) } ? asked : route(from: a, to: b, among: diagram)
                below = max(below, route.map(\.y).max() ?? 0)
                let color = ink ?? main
                if isArrow {
                    let strokes = route.count > 2 ? pen.arrow(along: route) : pen.arrow(route[0], route[1])
                    for (k, line) in strokes.enumerated() { draw(i, line, "arrow\(k)", color, dark) }
                    let words = namesArrow[i] ?? i
                    if let text = items[words].label, !text.isEmpty, let shaft = strokes.first {
                        let z = textSize(text, wordSize - 2), between = isDiagram && (namesArrow[i] != nil || route.count > 2 || box(near: a, among: diagram) != nil)
                        var p = between ? beside(shaft, z) : before(shaft, z)
                        p.x = min(max(p.x, z.width / 2 + 14), max(z.width / 2 + 14, screen.width - z.width / 2 - 14))
                        p.y = min(max(p.y, max(notchHeight, 26) + 20), screen.height - 20 - z.height / 2)
                        if between { below = max(below, p.y + z.height / 2) }
                        write(words, text, p, wordSize - 2, InkColor.named(items[words].colorHex, onDark: dark) ?? main, dark)
                    }
                } else {
                    draw(i, pen.line(route[0], route[route.count - 1]), "line", color, dark)
                }
            case .animation:
                guard let motion = item.motion else { continue }
                let paper = motion.paper, k = min(r.width / paper.width, r.height / paper.height)
                add(i, "motion", .motion(motion, r.insetBy(dx: (r.width - paper.width * k) / 2, dy: (r.height - paper.height * k) / 2)), InkColor.paper(onDark: dark), dark, 0.25)
                continue
            case .label:
                if !loose.contains(i), let size = letters(filling: item, textSize: textSize), let text = item.label {
                    write(i, text, onScreen(local(item.x, item.y), textSize(text, size)), size, ink ?? main, dark)
                }
                if loose.contains(i) {
                    if !namesArrow.values.contains(i) { looseWords.append(i) }
                    continue
                }
            }
            if !inBox.contains(i), !loose.contains(i), item.kind != .line, item.kind != .arrow, let text = item.label, !text.isEmpty, let center = named[item.id] {
                write(i, text, center, wordSize - 2, ink ?? main, dark)
            }
        }

        // The title stands over the drawing with a line under it; other words keep their side of it, clear of every box.
        let stacked = isAsAsked ? stacked(looseWords.filter { $0 != title }, items, boxes: diagram, screen: screen, textSize: textSize) : [:]
        for i in looseWords {
            let text = items[i].label ?? "", dark = onDark(i), main = InkColor.main(onDark: dark), ink = InkColor.named(items[i].colorHex, onDark: dark)
            let size = letters(filling: items[i], textSize: textSize) ?? (i == title ? titleSize : wordSize - 2), z = textSize(text, size)
            var p = local(items[i].x, items[i].y)
            if abs(p.x - all.midX) < screen.width * (i == title ? 0.16 : 0.05) { p.x = all.midX }
            if i == title {
                p.y = min(p.y, all.minY - 40 - z.height / 2)
            } else if let clear = stacked[i] {
                p.y = clear
            } else if p.y > all.midY, p.x + z.width / 2 > all.minX, p.x - z.width / 2 < all.maxX {
                p.y = max(p.y, below + 16 + z.height / 2)
                below = p.y + z.height / 2
            }
            p = onScreen(p, z)
            write(i, text, p, size, i == title ? main : (ink ?? main), dark)
            if i == title {
                var pen = InkPen(id: items[i].id, salt: 5)
                let y = p.y + z.height * 0.5 + 1
                draw(i, pen.underline(CGPoint(x: p.x - z.width * 0.43, y: y), CGPoint(x: p.x + z.width * 0.45, y: y)), "title line", ink ?? main, dark)
            }
        }
        // A person writes the title first.
        if let title {
            let id = "\(items[title].id)-"
            page.parts = page.parts.filter { $0.id.hasPrefix(id) } + page.parts.filter { !$0.id.hasPrefix(id) }
        }
        page.areas = page.parts.flatMap { $0.areas(textSize: textSize) }
        if let aside {
            page.goAside(aside)
        } else if let bar, DrawingsOnScreen.isPicture(items), !items.contains(where: \.isOnTarget) {
            page.stepAside(for: bar, in: screen.size)
        }
        // The user's hand comes last: what was dragged keeps its look, and lies where it was put.
        let dragged = Dictionary(items.filter { $0.dragged != .zero }.map { ($0.id, $0.dragged) }) { first, _ in first }
        if !dragged.isEmpty {
            page.parts = page.parts.map { part in dragged[part.item].map(part.moved) ?? part }
            page.areas = page.parts.flatMap { $0.areas(textSize: textSize) }
        }
        if isDiagram { page.isAsAsked = isAsAsked }
        page.schedule()
        return page
    }

    /// Moves everything up or down, as far as it takes to have no ink under `bar`, if there is room for that.
    private mutating func stepAside(for bar: CGRect, in screen: CGSize) {
        let bar = bar.insetBy(dx: -10, dy: -10), under = areas.filter { $0.intersects(bar) }, all = areas.reduce(CGRect.null) { $0.union($1) }
        guard let top = under.map(\.minY).min(), let bottom = under.map(\.maxY).max() else { return }
        let down = bar.maxY - top + 1, up = bar.minY - bottom - 1
        let ways = [down, up].filter { all.minY + $0 >= 30 && all.maxY + $0 <= screen.height - 14 }
        // Once it has moved, other ink must not be there instead.
        guard let dy = ways.filter({ d in !areas.contains { $0.offsetBy(dx: 0, dy: d).intersects(bar) } }).min(by: { abs($0) < abs($1) }) else { return }
        goAside(dy)
    }

    private mutating func goAside(_ dy: CGFloat) {
        aside = dy
        guard dy != 0 else { return }
        parts = parts.map { $0.moved(by: CGVector(dx: 0, dy: dy)) }
        areas = areas.map { $0.offsetBy(dx: 0, dy: dy) }
    }

    /// Boxes get the size of their words. In a row or a column they get the same height and equal gaps, around the
    /// place they were asked for.
    private static func arrange(_ boxes: inout [Box], screen: CGSize, notchHeight: CGFloat, textSize: (String, CGFloat) -> CGSize) {
        for i in boxes.indices {
            let z = textSize(boxes[i].words, wordSize), size = CGSize(width: z.width + 42, height: max(58, z.height + 32)), a = boxes[i].asked
            boxes[i].rect = CGRect(x: a.midX - size.width / 2, y: a.midY - size.height / 2, width: size.width, height: size.height)
        }
        let asked = boxes.map(\.asked)
        func group(_ i: Int, _ along: (CGRect, CGRect) -> Bool) -> [Int] { asked.indices.filter { along(asked[i], asked[$0]) } }
        let rows = asked.indices.map { group($0) { abs($0.midY - $1.midY) < min($0.height, $1.height) * 0.5 } }
        let columns = asked.indices.map { group($0) { abs($0.midX - $1.midX) < min($0.width, $1.width) * 0.35 } }
        var done: Set<Int> = []
        for i in boxes.indices where rows[i].count > 1 && !done.contains(i) {
            let row = rows[i].filter { !done.contains($0) }.sorted { asked[$0].midX < asked[$1].midX }
            done.formUnion(row)
            let y = row.reduce(0) { $0 + asked[$1].midY } / CGFloat(row.count), h = row.map { boxes[$0].rect.height }.max() ?? 58
            for k in row { boxes[k].rect = CGRect(x: boxes[k].rect.minX, y: y - h / 2, width: boxes[k].rect.width, height: h) }
            // In a grid the columns decide where a box stands.
            if row.contains(where: { columns[$0].count > 1 }) { continue }
            let widths = row.reduce(0) { $0 + boxes[$1].rect.width }, first = asked[row[0]], last = asked[row[row.count - 1]]
            let room = (screen.width - 48 - widths) / CGFloat(row.count - 1)
            let gap = max(30, min(room, min(84, max(56, (last.midX - first.midX - widths * CGFloat(row.count - 1) / CGFloat(row.count)) / CGFloat(row.count - 1)))))
            let total = widths + gap * CGFloat(row.count - 1)
            var x = min(max((first.midX + last.midX) / 2 - total / 2, 24), max(24, screen.width - 24 - total))
            for k in row { boxes[k].rect.origin.x = x; x += boxes[k].rect.width + gap }
        }
        done = []
        for i in boxes.indices where columns[i].count > 1 && !done.contains(i) {
            let column = columns[i].filter { !done.contains($0) }.sorted { asked[$0].midY < asked[$1].midY }
            done.formUnion(column)
            let x = column.reduce(0) { $0 + asked[$1].midX } / CGFloat(column.count), w = column.map { boxes[$0].rect.width }.max() ?? 0
            for k in column { boxes[k].rect = CGRect(x: x - w / 2, y: boxes[k].rect.minY, width: w, height: boxes[k].rect.height) }
            if column.contains(where: { rows[$0].count > 1 }) { continue }
            let heights = column.reduce(0) { $0 + boxes[$1].rect.height }, first = asked[column[0]], last = asked[column[column.count - 1]]
            let top = max(notchHeight, 26) + 24, room = (screen.height - top - 24 - heights) / CGFloat(column.count - 1)
            let gap = max(24, min(room, min(64, max(44, (last.midY - first.midY - heights * CGFloat(column.count - 1) / CGFloat(column.count)) / CGFloat(column.count - 1)))))
            let total = heights + gap * CGFloat(column.count - 1)
            var y = min(max((first.midY + last.midY) / 2 - total / 2, top), max(top, screen.height - 24 - total))
            for k in column { boxes[k].rect.origin.y = y; y += boxes[k].rect.height + gap }
        }
        for i in boxes.indices { boxes[i].rect = inside(boxes[i].rect, screen) }
    }

    /// Where an arrow ends, from the origin of the screen.
    private static func ends(_ arrow: HUDDrawing, at origin: CGPoint) -> (from: CGPoint, to: CGPoint) {
        (CGPoint(x: arrow.x - origin.x, y: arrow.y - origin.y), CGPoint(x: (arrow.endX ?? arrow.x + 70) - origin.x, y: (arrow.endY ?? arrow.y + 45) - origin.y))
    }

    /// Words next to an arrow of a diagram ("yes", "every day") belong to it and move along with it. By the arrow.
    private static func wordsOfArrows(_ items: [HUDDrawing], words: [Int], at origin: CGPoint) -> [Int: Int] {
        var names: [Int: Int] = [:]
        for i in words {
            let p = CGPoint(x: items[i].x - origin.x, y: items[i].y - origin.y)
            var nearest: (arrow: Int, away: CGFloat)?
            for k in items.indices where items[k].kind == .arrow && names[k] == nil && (items[k].label ?? "").isEmpty {
                let line = ends(items[k], at: origin), (away, along) = distance(p, toLineFrom: line.from, to: line.to)
                // At an end stands what it leads to.
                if away < nearest?.away ?? 72, along > 0.1, along < 0.9 { nearest = (k, away) }
            }
            if let nearest { names[nearest.arrow] = i }
        }
        return names
    }

    /// Whether something in a diagram stands by itself: words that are no title and belong to no box or arrow, or an arrow
    /// that begins or ends beside the boxes. When only the boxes moved it would be left behind, so then nothing moves.
    private static func hasLooseEnds(_ items: [HUDDrawing], boxes: [Box], inBox: Set<Int>, at origin: CGPoint) -> Bool {
        guard let top = boxes.map(\.asked.minY).min() else { return false }
        var words = items.indices.filter { items[$0].kind == .label && !(items[$0].label ?? "").isEmpty && !items[$0].isOnTarget && !inBox.contains($0) }
        let title = words.filter { items[$0].y - origin.y < top }.min { items[$0].y < items[$1].y }
        words.removeAll { $0 == title }
        return words.count > wordsOfArrows(items, words: words, at: origin).count
            || items.contains { $0.kind == .arrow && !$0.isOnTarget && isOnItsOwnWay($0, items, boxes: boxes, at: origin) }
    }

    /// An arrow that does not lead from box to box, or is not the only one between the two.
    private static func isOnItsOwnWay(_ arrow: HUDDrawing, _ items: [HUDDrawing], boxes: [Box], at origin: CGPoint) -> Bool {
        func joined(_ item: HUDDrawing) -> Set<Int>? {
            let line = ends(item, at: origin)
            guard let from = box(near: line.from, among: boxes), let to = box(near: line.to, among: boxes), from.index != to.index else { return nil }
            return [from.index, to.index]
        }
        guard let both = joined(arrow) else { return true }
        return items.contains { $0.kind == .arrow && $0.id != arrow.id && joined($0) == both }
    }

    /// Boxes as big as they were asked for, or as big as their words need.
    private static func keepPlaces(_ boxes: inout [Box], screen: CGSize, textSize: (String, CGFloat) -> CGSize) {
        for i in boxes.indices {
            let z = textSize(boxes[i].words, wordSize), a = boxes[i].asked, w = max(a.width, z.width + 32), h = max(a.height, z.height + 22)
            boxes[i].rect = inside(CGRect(x: a.midX - w / 2, y: a.midY - h / 2, width: w, height: h), screen)
        }
    }

    private static func inside(_ r: CGRect, _ screen: CGSize) -> CGRect {
        CGRect(x: min(max(r.minX, 14), max(14, screen.width - 14 - r.width)), y: min(max(r.minY, 30), max(30, screen.height - 14 - r.height)), width: r.width, height: r.height)
    }

    /// How high words stand that were put under each other: as asked for, and further apart where they would lie on each
    /// other. They grow downwards, or upwards when a box is in the way.
    private static func stacked(_ words: [Int], _ items: [HUDDrawing], boxes: [Box], screen: CGRect, textSize: (String, CGFloat) -> CGSize) -> [Int: CGFloat] {
        var high: [Int: CGFloat] = [:], left = words.sorted { items[$0].y < items[$1].y }
        func place(_ i: Int) -> CGPoint { CGPoint(x: items[i].x - screen.minX, y: items[i].y - screen.minY) }
        while let first = left.first {
            var stack = [first]
            for i in left.dropFirst() where abs(items[i].x - items[first].x) < 60 && items[i].y - items[stack[stack.count - 1]].y < 110 { stack.append(i) }
            left.removeAll(where: stack.contains)
            let sizes = stack.map { textSize(items[$0].label ?? "", letters(filling: items[$0], textSize: textSize) ?? wordSize - 2) }
            var down = stack.map { place($0).y }, up = down
            for k in stack.indices.dropFirst() { down[k] = max(down[k], down[k - 1] + (sizes[k - 1].height + sizes[k].height) / 2 + 3) }
            for k in stack.indices.dropLast().reversed() { up[k] = min(up[k], up[k + 1] - (sizes[k + 1].height + sizes[k].height) / 2 - 3) }
            func hits(_ at: [CGFloat]) -> Int {
                stack.indices.filter { k in
                    let r = CGRect(x: place(stack[k]).x - sizes[k].width / 2, y: at[k] - sizes[k].height / 2, width: sizes[k].width, height: sizes[k].height)
                    return boxes.contains { $0.rect.intersects(r) }
                }.count
            }
            let best = hits(up) < hits(down) ? up : down
            let tooLow = max(0, best[best.count - 1] + sizes[sizes.count - 1].height / 2 - (screen.height - 20))
            for k in stack.indices { high[stack[k]] = best[k] - tooLow }
        }
        return high
    }

    /// An arrow as it was asked for, without what lies in the boxes at its ends.
    private static func shortened(from a: CGPoint, to b: CGPoint, among boxes: [Box]) -> [CGPoint] {
        func out(_ from: CGPoint, _ to: CGPoint, _ gap: CGFloat) -> CGPoint {
            guard let box = box(near: from, among: boxes) else { return from }
            let r = box.rect.insetBy(dx: -gap, dy: -gap)
            return (0..<40).lazy.map { InkPen.between(from, to, CGFloat($0) / 40) }.first { !r.contains($0) } ?? from
        }
        return [out(a, b, 9), out(b, a, 11)]
    }

    private static func box(near p: CGPoint, among boxes: [Box]) -> Box? {
        func away(_ r: CGRect) -> CGFloat { hypot(max(r.minX - p.x, 0, p.x - r.maxX), max(r.minY - p.y, 0, p.y - r.maxY)) }
        return boxes.filter { away($0.asked) < 34 }.min { away($0.asked) < away($1.asked) }
    }

    /// How far it is, and where along the line that is, from 0 to 1.
    private static func distance(_ p: CGPoint, toLineFrom a: CGPoint, to b: CGPoint) -> (away: CGFloat, along: CGFloat) {
        let l = max(0.001, (b.x - a.x) * (b.x - a.x) + (b.y - a.y) * (b.y - a.y))
        let t = min(1, max(0, ((p.x - a.x) * (b.x - a.x) + (p.y - a.y) * (b.y - a.y)) / l))
        return (InkPen.distance(p, InkPen.between(a, b, t)), t)
    }

    /// Where words of size `z` stand beside the middle of an arrow, on the outside of its curve.
    private static func beside(_ shaft: InkLine, _ z: CGSize) -> CGPoint {
        guard let a = shaft.points.first, let b = shaft.points.last else { return .zero }
        let mid = shaft.points[shaft.points.count / 2], d = max(1, InkPen.distance(a, b))
        var n = CGPoint(x: -(b.y - a.y) / d, y: (b.x - a.x) / d)
        let bow = (mid.x - a.x) * n.x + (mid.y - a.y) * n.y
        if bow < 0 { n = CGPoint(x: -n.x, y: -n.y) }
        let room = abs(n.x) * z.width / 2 + abs(n.y) * z.height / 2 + 9
        return CGPoint(x: mid.x + n.x * room, y: mid.y + n.y * room)
    }

    /// Where words of size `z` stand at the start of an arrow, so that it runs from them to what it points at.
    private static func before(_ shaft: InkLine, _ z: CGSize) -> CGPoint {
        guard let a = shaft.points.first, shaft.points.count > 1 else { return .zero }
        let next = shaft.points[min(shaft.points.count - 1, 14)], d = max(1, InkPen.distance(a, next)), u = CGPoint(x: (next.x - a.x) / d, y: (next.y - a.y) / d)
        let room = min(abs(u.x) > 0.01 ? (z.width / 2 + 7) / abs(u.x) : .infinity, abs(u.y) > 0.01 ? (z.height / 2 + 5) / abs(u.y) : .infinity)
        return CGPoint(x: a.x - u.x * room, y: a.y - u.y * room)
    }

    /// Where an arrow goes once the boxes have moved: from edge to edge, and around a box that stands between.
    private static func route(from a: CGPoint, to b: CGPoint, among boxes: [Box]) -> [CGPoint] {
        let start = box(near: a, among: boxes), end = box(near: b, among: boxes)
        if let start, let end, start.index != end.index {
            let s = CGPoint(x: start.rect.midX, y: start.rect.midY), e = CGPoint(x: end.rect.midX, y: end.rect.midY)
            let blocking = boxes.filter { $0.index != start.index && $0.index != end.index && crosses($0.rect, s, e) }
            if blocking.isEmpty { return [edge(of: start.rect, toward: e, gap: 9), edge(of: end.rect, toward: s, gap: 11)] }
            let around = blocking.reduce(start.rect.union(end.rect)) { $0.union($1.rect) }
            if abs(e.x - s.x) >= abs(e.y - s.y) {
                let from = CGPoint(x: s.x, y: start.rect.maxY + 11), to = CGPoint(x: e.x, y: end.rect.maxY + 13), dir: CGFloat = e.x < s.x ? -1 : 1
                let span = abs(to.x - from.x), low = around.maxY + min(96, 54 + span * 0.07)
                return [from, CGPoint(x: from.x + dir * span * 0.045, y: from.y + (low - from.y) * 0.5), CGPoint(x: from.x + dir * span * 0.22, y: from.y + (low - from.y) * 0.88),
                        CGPoint(x: from.x + dir * span * 0.5, y: low), CGPoint(x: to.x - dir * span * 0.2, y: to.y + (low - to.y) * 0.84),
                        CGPoint(x: to.x - dir * span * 0.045, y: to.y + (low - to.y) * 0.42), to]
            }
            let from = CGPoint(x: start.rect.maxX + 11, y: s.y), to = CGPoint(x: end.rect.maxX + 13, y: e.y), dir: CGFloat = e.y < s.y ? -1 : 1
            let span = abs(to.y - from.y), out = around.maxX + min(96, 54 + span * 0.07)
            return [from, CGPoint(x: from.x + (out - from.x) * 0.5, y: from.y + dir * span * 0.045), CGPoint(x: from.x + (out - from.x) * 0.88, y: from.y + dir * span * 0.22),
                    CGPoint(x: out, y: from.y + dir * span * 0.5), CGPoint(x: to.x + (out - to.x) * 0.84, y: to.y - dir * span * 0.2),
                    CGPoint(x: to.x + (out - to.x) * 0.42, y: to.y - dir * span * 0.045), to]
        }
        return [start.map { edge(of: $0.rect, toward: b, gap: 9) } ?? a, end.map { edge(of: $0.rect, toward: a, gap: 11) } ?? b]
    }

    /// The point just outside `r` on the way from its center to `p`.
    private static func edge(of r: CGRect, toward p: CGPoint, gap: CGFloat) -> CGPoint {
        let o = r.insetBy(dx: -gap, dy: -gap), dx = p.x - o.midX, dy = p.y - o.midY
        guard abs(dx) > 0.5 || abs(dy) > 0.5 else { return CGPoint(x: o.maxX, y: o.midY) }
        let t = min(abs(dx) > 0.01 ? o.width / 2 / abs(dx) : .infinity, abs(dy) > 0.01 ? o.height / 2 / abs(dy) : .infinity)
        return CGPoint(x: o.midX + dx * t, y: o.midY + dy * t)
    }

    private static func crosses(_ r: CGRect, _ a: CGPoint, _ b: CGPoint) -> Bool {
        (1..<40).contains { r.contains(InkPen.between(a, b, CGFloat($0) / 40)) }
    }

    /// One thing after the other, and never longer than a person would wait.
    private mutating func schedule() {
        let total = parts.reduce(0) { $0 + $1.duration }, faster = total > Self.longest ? Self.longest / total : 1
        var now = 0.0
        for i in parts.indices {
            parts[i].duration *= faster
            parts[i].start = now
            now += parts[i].duration
        }
        seconds = now
    }
}

/// Keeps the page between redraws: the screen behind is looked at once, when something new is drawn.
@MainActor final class InkPageStore {
    private var items: [HUDDrawing] = [], screen = CGRect.null
    private(set) var page = InkPage()
    let drag = InkDrag()
    /// Where Benson's bar is on this screen.
    var bar: @MainActor () -> CGRect? = { nil }

    func page(for items: [HUDDrawing], in screen: CGRect, notchHeight: CGFloat) -> InkPage {
        guard items != self.items || screen != self.screen else { return page }
        let drawn = screen == self.screen ? Set(self.items.map(\.id)) : []
        // What the user drags is there already and does not slide.
        let isSame = screen == self.screen && items.map(\.id) == self.items.map(\.id)
        let isMoved = isSame && zip(items, self.items).contains { ($0.x, $0.y) != ($1.x, $1.y) }
        let moves = page.moves + (isMoved ? 1 : 0)
        page = InkPage.compose(items, in: screen, notchHeight: notchHeight, bar: bar(), drawn: drawn, aside: isSame && !isMoved ? page.aside : nil,
                               asAsked: items.contains { drawn.contains($0.id) } ? page.isAsAsked : nil, textSize: InkPage.textSize,
                               luminance: { ScreenVisionEngine.shared.regionLuminance(in: $0) })
        page.moves = moves
        (self.items, self.screen) = (items, screen)
        return page
    }
}

struct InkPageView: View {
    let page: InkPage
    var drag = InkDrag()

    var body: some View {
        ZStack(alignment: .topLeading) {
            // Every soft edge lies under all of the ink, so that no line fades where it meets another.
            ForEach(page.parts) { InkPartView(part: $0, isEdge: true).modifier(InkDragged(drag: drag, item: $0.item)).transition(.opacity) }
            ForEach(page.parts) { InkPartView(part: $0, isEdge: false).modifier(InkDragged(drag: drag, item: $0.item)).transition(.opacity) }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        // A drawing that is moved slides there.
        .animation(NSWorkspace.shared.accessibilityDisplayShouldReduceMotion ? nil : .easeInOut(duration: 0.35), value: page.moves)
    }
}

/// Handwriting in a frame as wide and as high as its lines. A frame that is only limited in width is one line high,
/// however many lines there are, and the tails of the last line are cut off.
struct InkWords: View {
    let text: String, size: CGFloat

    var body: some View {
        Text(text)
            .font(.custom(InkPen.handwriting, fixedSize: size))
            .multilineTextAlignment(.center)
            .frame(width: InkPage.textSize(text, size).width + 6)
            .fixedSize(horizontal: false, vertical: true)
    }
}

/// A small animation on its paper. It starts again and again until the drawing goes.
private struct InkMotionView: View {
    let motion: InkMotion, id: UUID, onDark: Bool
    @State private var began = Date()

    var body: some View {
        TimelineView(.animation(minimumInterval: 1.0 / 30)) { now in
            let heading = motion.heading(id: id, onDark: onDark, lineSize: InkPage.lineSize)
            let marks = motion.marks(at: max(0, now.date.timeIntervalSince(began)), id: id, onDark: onDark, lineSize: InkPage.lineSize)
            let paper = motion.paper, origin = motion.origin
            Canvas { context, size in
                context.clip(to: Path(roundedRect: CGRect(origin: .zero, size: size), cornerRadius: 16, style: .continuous))
                context.scaleBy(x: size.width / paper.width, y: size.height / paper.height)
                for mark in heading { Self.draw(mark, in: context) }
                context.translateBy(x: origin.x, y: origin.y)
                for mark in marks { Self.draw(mark, in: context) }
            }
        }
    }

    nonisolated private static func draw(_ mark: InkMotion.Mark, in context: GraphicsContext) {
        switch mark.shape {
        case .stroke(let line): context.fill(line.outline(), with: .color(mark.color.color))
        case .area(let points): context.fill(Path { $0.addLines(points); $0.closeSubpath() }, with: .color(mark.color.color))
        case .words(let text, let center, let size):
            context.draw(Text(text).font(.custom(InkPen.handwriting, fixedSize: size)).foregroundColor(mark.color.color), at: center)
        }
    }
}

private struct InkPartView: View {
    let part: InkPart
    let isEdge: Bool
    @State private var progress: CGFloat

    init(part: InkPart, isEdge: Bool) {
        self.part = part
        self.isEdge = isEdge
        _progress = State(initialValue: part.duration > 0 && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion ? 0 : 1)
    }

    var body: some View {
        // What makes it readable on any background: a soft edge of the opposite brightness.
        let edge = part.onDark ? Color.black : Color.white, strength = part.onDark ? 1 : 2.2
        Group {
            switch part.ink {
            case .stroke(let line):
                ZStack {
                    if isEdge {
                        InkStrokeShape(line: line, grow: 3.4, progress: progress).fill(edge.opacity(0.07 * strength))
                        InkStrokeShape(line: line, grow: 2.2, progress: progress).fill(edge.opacity(0.11 * strength))
                        InkStrokeShape(line: line, grow: 1.1, progress: progress).fill(edge.opacity(0.18 * strength))
                    } else {
                        InkStrokeShape(line: line, progress: progress).fill(part.color.color)
                    }
                }
                .frame(width: line.bounds.width, height: line.bounds.height)
                .position(x: line.bounds.midX, y: line.bounds.midY)
            case .motion(let motion, let r) where !isEdge:
                InkMotionView(motion: motion, id: part.item, onDark: part.onDark)
                    .frame(width: r.width, height: r.height)
                    .opacity(progress)
                    .position(x: r.midX, y: r.midY)
            case .motion(_, let r):
                RoundedRectangle(cornerRadius: 16, style: .continuous)
                    .fill(part.color.color.opacity(InkColor.paperStrength))
                    .strokeBorder(edge.opacity(0.25), lineWidth: 1)
                    .shadow(color: .black.opacity(0.22), radius: 14, y: 5)
                    .frame(width: r.width, height: r.height)
                    .opacity(progress)
                    .position(x: r.midX, y: r.midY)
            case .words where isEdge, .wash where isEdge:
                EmptyView()
            case .words(let text, let center, let size, let tilt):
                InkWords(text: text, size: size)
                    .foregroundStyle(part.color.color)
                    .shadow(color: edge.opacity(part.onDark ? 0.5 : 0.95), radius: part.onDark ? 2.5 : 2)
                    .shadow(color: edge.opacity(part.onDark ? 0.25 : 0.9), radius: part.onDark ? 6 : 5)
                    .padding(12)
                    .mask(alignment: .leading) { Rectangle().scaleEffect(x: progress, anchor: .leading) }
                    .rotationEffect(.radians(tilt))
                    .position(center)
            case .wash(let r):
                RoundedRectangle(cornerRadius: min(7, r.height * 0.3), style: .continuous)
                    .fill(part.color.color.opacity(part.onDark ? 0.34 : 0.45))
                    .frame(width: r.width, height: r.height)
                    .mask(alignment: .leading) { Rectangle().scaleEffect(x: progress, anchor: .leading) }
                    .rotationEffect(.radians(-0.004))
                    .position(x: r.midX, y: r.midY)
            }
        }
        .onAppear {
            guard progress < 1 else { return }
            withAnimation(.easeInOut(duration: part.duration).delay(part.start)) { progress = 1 }
        }
    }
}
