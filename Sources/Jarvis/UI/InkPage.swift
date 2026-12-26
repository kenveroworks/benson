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

    static func main(onDark: Bool) -> InkColor { InkColor(onDark ? 0xFFFFFF : 0x1E2430) }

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
    }

    let id: String
    let ink: Ink
    let color: InkColor
    let onDark: Bool
    /// Seconds after the drawing appears.
    var start: Double = 0
    var duration: Double = 0
}

/// Turns the shapes the model asked for into a drawing: boxes fit the words in them and stand in line, arrows go from
/// edge to edge, and one thing is drawn after the other. Shapes around things on the screen stay exactly there.
struct InkPage {
    var parts: [InkPart] = []
    /// How long it takes to draw what is new.
    var seconds: Double = 0
    /// Goes up when what was drawn is moved.
    var moves = 0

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

    /// `items` in global coordinates, in the order they were asked for. `drawn` are already on the page.
    static func compose(
        _ items: [HUDDrawing], in screen: CGRect, notchHeight: CGFloat, drawn: Set<UUID> = [],
        textSize: (String, CGFloat) -> CGSize, luminance: (CGRect) -> Double?
    ) -> InkPage {
        let rects = items.map { HUDCanvasView.drawingRectLocal(for: $0, in: screen, withName: false) }
        func local(_ x: Double, _ y: Double) -> CGPoint { CGPoint(x: x - screen.minX, y: y - screen.minY) }

        var (diagram, inBox) = diagram(items, at: screen.origin)
        arrange(&diagram, screen: screen.size, notchHeight: notchHeight, textSize: textSize)
        let isDiagram = !diagram.isEmpty
        let placed = Dictionary(uniqueKeysWithValues: diagram.map { ($0.index, $0) })
        let all = diagram.reduce(CGRect.null) { $0.union($1.rect) }

        // One ink for a diagram, so that it looks like one drawing; a mark on something takes the ink that shows up there.
        let pageDark = (isDiagram ? luminance(all.insetBy(dx: -40, dy: -40).offsetBy(dx: screen.minX, dy: screen.minY)) : nil).map { $0 < 0.6 }
        func onDark(_ i: Int) -> Bool {
            if isDiagram, let pageDark { return pageDark }
            return (luminance(rects[i].offsetBy(dx: screen.minX, dy: screen.minY)) ?? 0) < 0.6
        }

        var page = InkPage(), below = all.isNull ? 0 : all.maxY
        func add(_ i: Int, _ name: String, _ ink: InkPart.Ink, _ color: InkColor, _ dark: Bool, _ seconds: Double) {
            page.parts.append(InkPart(id: "\(items[i].id)-\(name)", ink: ink, color: color, onDark: dark, duration: drawn.contains(items[i].id) ? 0 : seconds))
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
            for: items.indices.filter { !inBox.contains($0) && !items[$0].fillsItsSize && !loose.contains($0) && items[$0].kind != .arrow && placed[$0]?.words != items[$0].label }.map { items[$0] }, in: screen, notchHeight: notchHeight, size: { textSize($0, wordSize - 2) })

        // Words next to an arrow of a diagram ("yes", "every day") belong to it and move along with it.
        var namesArrow: [Int: Int] = [:]
        for i in loose where i != title {
            let p = local(items[i].x, items[i].y)
            func away(_ k: Int) -> CGFloat { distance(p, toLineFrom: local(items[k].x, items[k].y), to: local(items[k].endX ?? items[k].x + 70, items[k].endY ?? items[k].y + 45)) }
            let near = items.indices.filter { items[$0].kind == .arrow && namesArrow[$0] == nil && (items[$0].label ?? "").isEmpty && away($0) < 72 }
            if let arrow = near.min(by: { away($0) < away($1) }) { namesArrow[arrow] = i }
        }

        func onScreen(_ p: CGPoint, _ z: CGSize) -> CGPoint {
            CGPoint(x: min(max(p.x, z.width / 2 + 16), max(z.width / 2 + 16, screen.width - z.width / 2 - 16)),
                    y: min(max(p.y, max(notchHeight, 26) + 20 + z.height / 2), screen.height - 20 - z.height / 2))
        }

        var looseWords: [Int] = []
        for i in items.indices {
            let item = items[i], dark = onDark(i), ink = InkColor.named(item.colorHex, onDark: dark), r = rects[i]
            let main = InkColor.main(onDark: dark), accent = ink ?? InkColor.named("blue", onDark: dark) ?? main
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
                let route = route(from: a, to: b, among: diagram)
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
        for i in looseWords {
            let text = items[i].label ?? "", dark = onDark(i), main = InkColor.main(onDark: dark), ink = InkColor.named(items[i].colorHex, onDark: dark)
            let size = letters(filling: items[i], textSize: textSize) ?? (i == title ? titleSize : wordSize - 2), z = textSize(text, size)
            var p = local(items[i].x, items[i].y)
            if abs(p.x - all.midX) < screen.width * (i == title ? 0.16 : 0.05) { p.x = all.midX }
            if i == title {
                p.y = min(p.y, all.minY - 40 - z.height / 2)
            } else if p.y > all.midY, p.x + z.width / 2 > all.minX, p.x - z.width / 2 < all.maxX {
                p.y = max(p.y, below + 16 + z.height / 2)
                below = p.y + z.height / 2
            }
            p = onScreen(p, z)
            write(i, text, p, size, i == title ? main : (ink ?? main), dark)
            if i == title {
                var pen = InkPen(id: items[i].id, salt: 5)
                let y = p.y + z.height * 0.5 + 1
                draw(i, pen.underline(CGPoint(x: p.x - z.width * 0.43, y: y), CGPoint(x: p.x + z.width * 0.45, y: y)), "title line",
                     ink ?? InkColor.named("blue", onDark: dark) ?? main, dark)
            }
        }
        // A person writes the title first.
        if let title {
            let id = "\(items[title].id)-"
            page.parts = page.parts.filter { $0.id.hasPrefix(id) } + page.parts.filter { !$0.id.hasPrefix(id) }
        }
        page.schedule()
        return page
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
        for i in boxes.indices {
            boxes[i].rect.origin.x = min(max(boxes[i].rect.minX, 14), max(14, screen.width - 14 - boxes[i].rect.width))
            boxes[i].rect.origin.y = min(max(boxes[i].rect.minY, 30), max(30, screen.height - 14 - boxes[i].rect.height))
        }
    }

    private static func box(near p: CGPoint, among boxes: [Box]) -> Box? {
        func away(_ r: CGRect) -> CGFloat { hypot(max(r.minX - p.x, 0, p.x - r.maxX), max(r.minY - p.y, 0, p.y - r.maxY)) }
        return boxes.filter { away($0.asked) < 34 }.min { away($0.asked) < away($1.asked) }
    }

    private static func distance(_ p: CGPoint, toLineFrom a: CGPoint, to b: CGPoint) -> CGFloat {
        let l = max(0.001, (b.x - a.x) * (b.x - a.x) + (b.y - a.y) * (b.y - a.y))
        let t = min(1, max(0, ((p.x - a.x) * (b.x - a.x) + (p.y - a.y) * (b.y - a.y)) / l))
        return InkPen.distance(p, InkPen.between(a, b, t))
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
    private var items: [HUDDrawing] = [], screen = CGRect.null, page = InkPage()

    func page(for items: [HUDDrawing], in screen: CGRect, notchHeight: CGFloat) -> InkPage {
        guard items != self.items || screen != self.screen else { return page }
        let drawn = screen == self.screen ? Set(self.items.map(\.id)) : []
        let moves = page.moves + (items.map(\.id) == self.items.map(\.id) ? 1 : 0)
        page = InkPage.compose(items, in: screen, notchHeight: notchHeight, drawn: drawn, textSize: InkPage.textSize,
                               luminance: { ScreenVisionEngine.shared.regionLuminance(in: $0) })
        page.moves = moves
        (self.items, self.screen) = (items, screen)
        return page
    }
}

struct InkPageView: View {
    let page: InkPage

    var body: some View {
        ZStack(alignment: .topLeading) {
            // Every soft edge lies under all of the ink, so that no line fades where it meets another.
            ForEach(page.parts) { InkPartView(part: $0, isEdge: true).transition(.opacity) }
            ForEach(page.parts) { InkPartView(part: $0, isEdge: false).transition(.opacity) }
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
