import CoreGraphics
import Foundation

/// What was placed for a reply. One shape can take several strokes of the pen.
struct PlacedDrawings: Sendable {
    var drawings: [HUDDrawing] = []
    /// How many of the shapes that were asked for have a place.
    var shapes = 0
    /// What the others were to mark, and what is nowhere on the screen.
    var missing: [String] = []
}

/// Puts marks exactly onto what they mark: the control or the text that the model names. The shapes of a diagram stay
/// where they were put, even when its words can also be read somewhere on the screen. The same as `DrawingTargets.cs` on
/// Windows and Linux.
struct DrawingTargets {
    /// Text that is further away than this is another one with the same words.
    static let reach: CGFloat = 160
    /// A box around something and an arrow to it, so that the eye finds it.
    static let point = "point"
    static let most = 100
    /// What the model hears of a shape that says neither where it goes nor what it is about.
    static let noPlace = "say where it goes: the `id` of a control, the words in `target`, or `x`, `y`"

    let screen: CGRect?
    /// What the app lists, as the model saw it.
    let controls: [AXNodeSnapshot]
    /// The control with a number that the model wrote.
    let control: (Int) -> AXNodeSnapshot?
    /// The cell of a sheet, or several, with an address such as "C2" or "A1:B4". nil for any other name.
    let cell: (String) -> CGRect?
    /// Reads the screen for some words: within `reach` of a point, or anywhere.
    let read: (String, CGPoint?) -> CGRect?
    /// The line of text at a place.
    let line: (CGPoint) -> CGRect?
    /// The shape at the place that it says itself.
    let draw: (PlanAnnotation) -> HUDDrawing?
    /// What a shape is moved onto when it names nothing that is there: the lines of text or the picture it is meant for.
    let settle: (PlanAnnotation, HUDDrawing) -> HUDDrawing

    static func notFound(_ names: [String]) -> String {
        var seen = Set<String>()
        let all = names.filter { seen.insert($0).inserted }.prefix(5).map { "'\(JarvisOrchestrator.trimDrawingLabel($0))'" }.joined(separator: ", ")
        return "\(all) not found on the screen, so nothing is drawn there. Take the `id` of a control in the list, or `x`, `y`"
    }

    func place(_ asked: [PlanAnnotation]) -> PlacedDrawings {
        var specs: [PlanAnnotation] = [], items: [HUDDrawing] = [], out = PlacedDrawings()
        out.shapes = min(asked.count, Self.most)
        for spec in Self.withWordsAtTheirMark(Array(asked.prefix(Self.most))) {
            guard let item = spec.hasPlace ? drawn(spec) : byName(spec) else {
                out.shapes -= 1
                if !spec.hasPlace, spec.hasTarget { out.missing.append(spec.target_text ?? spec.end_target_text ?? "control \(spec.ax_id ?? 0)") }
                continue
            }
            specs.append(spec)
            items.append(item)
        }
        func there(_ i: Int) -> HUDDrawing { onTarget(specs[i], items[i]) ?? onWhatIsThere(specs[i], items[i]) ?? settle(specs[i], items[i]) }
        var placed = items.indices.map { i -> HUDDrawing in
            var item = specs[i].hasTarget && specs[i].hasPlace ? there(i) : items[i]
            if item != items[i] || !specs[i].hasPlace || Self.isPoint(specs[i]) { item.isOnTarget = true }
            return item
        }
        if !InkPage.isDiagram(placed) {
            for i in items.indices where !specs[i].hasTarget {
                let isOnTarget = placed[i].isOnTarget
                placed[i] = there(i)
                placed[i].isOnTarget = isOnTarget
            }
        }
        out.drawings = zip(specs, placed).flatMap { spec, item in Self.isPoint(spec) ? pointAt(item, words: isItsName(spec) ? nil : item.label) : [item] }
        return out
    }

    private static func isPoint(_ spec: PlanAnnotation) -> Bool { isKind(point, spec) }

    private static func isKind(_ kind: String, _ spec: PlanAnnotation) -> Bool { spec.kind.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() == kind }

    private func isItsName(_ spec: PlanAnnotation) -> Bool {
        [spec.target_text, spec.ax_id.flatMap(control)?.title].contains { NameMatching.fit(spec.label, $0) == .same }
    }

    /// Words for something that the reply marks anyway stand at that mark. Alone they stand at an arrow to it, not on top of it.
    private static func withWordsAtTheirMark(_ asked: [PlanAnnotation]) -> [PlanAnnotation] {
        func isWords(_ spec: PlanAnnotation) -> Bool { isKind("label", spec) && !spec.hasPlace && spec.hasTarget }
        var all = asked.filter { !isWords($0) }
        for var words in asked where isWords(words) {
            if let mark = all.firstIndex(where: { !$0.hasPlace && ($0.label ?? "").isEmpty && $0.ax_id == words.ax_id && $0.target_text == words.target_text }) {
                all[mark].label = words.label
            } else {
                words.kind = "arrow"
                all.append(words)
            }
        }
        return all
    }

    // MARK: Where things are

    private func inSight(_ node: AXNodeSnapshot) -> CGRect? {
        let box = CGRect(x: node.x, y: node.y, width: node.w, height: node.h)
        guard node.w >= 4, node.h >= 4, !node.isOutOfView else { return nil }
        return screen.map { box.intersects($0) } ?? true ? box : nil
    }

    private func find(_ words: String?, near: CGPoint?) -> CGRect? {
        guard let words = words?.trimmingCharacters(in: .whitespacesAndNewlines), words.count >= 2 else { return nil }
        return read(words, near)
    }

    /// The control of that name, or else the words wherever they stand.
    private func called(_ name: String?) -> CGRect? {
        guard let name, name.contains(where: { !$0.isWhitespace }) else { return nil }
        if let cell = cell(name.trimmingCharacters(in: .whitespacesAndNewlines)) { return cell }
        let match = TargetResolver.bestMatch(label: name, in: controls, orLonger: true) ?? TargetResolver.differingInSigns(label: name, in: controls)
        return match.flatMap { inSight($0.node) } ?? find(name, near: nil)
    }

    // MARK: Shapes

    /// The place of a point is its middle, or two corners, like that of a circle.
    private func drawn(_ spec: PlanAnnotation) -> HUDDrawing? {
        guard Self.isPoint(spec) else { return draw(spec) }
        var round = spec
        round.kind = HUDDrawing.Kind.circle.rawValue
        return draw(round).map { item in
            var box = item
            (box.kind, box.x, box.y) = (.box, item.x - item.width / 2, item.y - item.height / 2)
            return box
        }
    }

    /// Nothing but a name says where it goes, so without that thing it goes nowhere.
    private func byName(_ spec: PlanAnnotation) -> HUDDrawing? {
        var bare = spec
        (bare.x, bare.y, bare.end_x, bare.end_y, bare.width, bare.height) = (0, 0, nil, nil, nil, nil)
        guard spec.hasTarget, let item = drawn(bare) else { return nil }
        let isPath = item.kind == .arrow || item.kind == .line
        let first = spec.ax_id.flatMap(control).flatMap(inSight) ?? called(spec.target_text), second = called(spec.end_target_text)
        if isPath, let first, spec.namesItsEnd {
            return second.map { Self.along(item, from: Self.edge(of: first, toward: $0.middle), to: Self.edge(of: $0, toward: first.middle)) }
        }
        guard let target = first ?? second else { return nil }
        return isPath ? way(to: target).map { Self.along(item, from: $0.from, to: $0.to) } : on(target, item)
    }

    /// The drawing on the control or the text it is about. nil when there is none.
    private func onTarget(_ spec: PlanAnnotation, _ item: HUDDrawing) -> HUDDrawing? {
        let known = spec.ax_id.flatMap(control).flatMap(inSight) ?? spec.target_text.flatMap { cell($0.trimmingCharacters(in: .whitespacesAndNewlines)) }
        // Without a target its own name may be what it is about.
        let wanted = spec.target_text ?? (item.kind == .label || (spec.label ?? "").count > 48 ? nil : spec.label)
        if item.kind == .arrow || item.kind == .line {
            let start = CGPoint(x: item.x, y: item.y), end = CGPoint(x: item.endX ?? item.x, y: item.endY ?? item.y)
            var atStart: CGRect?, atEnd: CGRect?
            if spec.namesItsEnd {
                (atStart, atEnd) = (find(wanted, near: start), find(spec.end_target_text, near: end))
            } else {
                atEnd = find(wanted, near: end)
                if atEnd == nil { atStart = find(wanted, near: start) }
            }
            if let known {
                if atEnd == nil, Self.distance(known.middle, end) <= Self.distance(known.middle, start) { atEnd = known } else { atStart = atStart ?? known }
            }
            guard let only = atEnd ?? atStart else { return nil }
            if item.endX == nil {
                // One place and one thing: from there to it, or simply to it when that is where it is.
                if !only.insetBy(dx: -24, dy: -24).contains(start) { return Self.along(item, from: start, to: Self.edge(of: only, toward: start)) }
                return way(to: only).map { Self.along(item, from: $0.from, to: $0.to) }
            }
            let from = atStart.map { Self.edge(of: $0, toward: end) } ?? start
            return Self.along(item, from: from, to: atEnd.map { Self.edge(of: $0, toward: from) } ?? end)
        }
        let isCentered = [.circle, .ripple, .label].contains(item.kind)
        let middle = isCentered ? CGPoint(x: item.x, y: item.y) : CGPoint(x: item.x + item.width / 2, y: item.y + item.height / 2)
        return (known ?? find(wanted, near: middle)).flatMap { on($0, item) }
    }

    /// A point can say a place and nothing else. Then it goes around the control or the line of text there, when that is
    /// small: the page or the text around the place is not what a point is for.
    private func onWhatIsThere(_ spec: PlanAnnotation, _ item: HUDDrawing) -> HUDDrawing? {
        guard Self.isPoint(spec), spec.hasPlace, spec.end_x == nil, spec.end_y == nil, spec.width == nil, spec.height == nil, let screen else { return nil }
        let spot = CGPoint(x: item.x + item.width / 2, y: item.y + item.height / 2)
        func isSmall(_ r: CGRect) -> Bool { r.height <= 120 && r.width <= screen.width * 0.4 }
        let there = controls.compactMap(inSight).filter { $0.contains(spot) && isSmall($0) }
        let thing = there.min { $0.width * $0.height < $1.width * $1.height } ?? line(spot).flatMap { isSmall($0) ? $0 : nil }
        return thing.flatMap { on($0, item) }
    }

    /// The shape around, under or in the middle of something. nil when that is too small or out of sight.
    private func on(_ target: CGRect, _ item: HUDDrawing) -> HUDDrawing? {
        func inside(_ r: CGRect, atLeast height: CGFloat) -> CGRect? {
            let room = screen.map { $0.width > 24 && $0.height > 24 ? $0.insetBy(dx: 8, dy: 8) : $0 }
            let seen = room.map { r.intersection($0) } ?? r
            return !seen.isNull && seen.width >= 8 && seen.height >= height ? seen : nil
        }
        var out = item
        switch item.kind {
        case .box, .highlight:
            guard let r = inside(item.kind == .box ? target.insetBy(dx: -8, dy: -5) : target.insetBy(dx: -4, dy: -2), atLeast: 12) else { return nil }
            (out.x, out.y, out.width, out.height) = (r.minX, r.minY, r.width, r.height)
            (out.endX, out.endY) = (item.endX.map { _ in r.maxX }, item.endY.map { _ in r.maxY })
        case .underline:
            guard let r = inside(target, atLeast: 4) else { return nil }
            (out.x, out.y, out.width, out.height, out.endX, out.endY) = (r.minX, r.minY, r.width, r.height, r.maxX, r.maxY)
        case .circle:
            let r = inside(target, atLeast: 12) ?? target
            (out.x, out.y, out.endX, out.endY) = (r.midX, r.midY, nil, nil)
            (out.width, out.height) = (min(max(r.width, 24), 1200), min(max(r.height, 24), 900))
        default:
            let r = inside(target, atLeast: 8) ?? target
            (out.x, out.y) = (r.midX, r.midY)
        }
        return out
    }

    /// The box, and an arrow to it with the words at its tail. Only the box when it fills the screen.
    private func pointAt(_ item: HUDDrawing, words: String?) -> [HUDDrawing] {
        var box = item
        guard let way = way(to: CGRect(x: box.x, y: box.y, width: box.width, height: box.height)) else {
            box.label = words
            return [box]
        }
        box.label = nil
        var arrow = Self.along(HUDDrawing(kind: .arrow, x: 0, y: 0, width: box.width, height: box.height, label: words, colorHex: box.colorHex, persist: box.persist), from: way.from, to: way.to)
        arrow.isOnTarget = box.isOnTarget
        return [box, arrow]
    }

    /// From the side where the middle of the screen is, as there is always room, to just outside of it.
    private func way(to target: CGRect) -> (from: CGPoint, to: CGPoint)? {
        let length: CGFloat = 90, gap: CGFloat = 7, margin: CGFloat = 30
        var (dx, dy): (CGFloat, CGFloat) = (1, 1)
        if let screen, Self.distance(screen.middle, target.middle) > 40 { (dx, dy) = (screen.midX - target.midX, screen.midY - target.midY) }
        let size = hypot(dx, dy)
        (dx, dy) = (dx / size, dy / size)
        let edge = min(target.width / 2 / max(abs(dx), 1e-6), target.height / 2 / max(abs(dy), 1e-6)) + gap
        let to = CGPoint(x: target.midX + dx * edge, y: target.midY + dy * edge), from = CGPoint(x: to.x + dx * length, y: to.y + dy * length)
        if let screen, !screen.insetBy(dx: margin, dy: margin).contains(from) { return nil }
        return (from, to)
    }

    private static func along(_ item: HUDDrawing, from: CGPoint, to: CGPoint) -> HUDDrawing {
        var out = item
        (out.x, out.y, out.endX, out.endY) = (from.x, from.y, to.x, to.y)
        return out
    }

    /// The point just outside of it that is nearest to another one.
    private static func edge(of rect: CGRect, toward other: CGPoint) -> CGPoint {
        let around = rect.insetBy(dx: -4, dy: -4)
        return CGPoint(x: min(max(other.x, around.minX), around.maxX), y: min(max(other.y, around.minY), around.maxY))
    }

    private static func distance(_ a: CGPoint, _ b: CGPoint) -> CGFloat { hypot(a.x - b.x, a.y - b.y) }
}

private extension CGRect {
    var middle: CGPoint { CGPoint(x: midX, y: midY) }
}
