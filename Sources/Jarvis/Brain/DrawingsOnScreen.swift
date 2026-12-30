import CoreGraphics
import Foundation

/// Benson's screenshots leave out its own windows, its drawings too. So the model is told what it has drawn and where:
/// otherwise it says that there is no drawing, or that it cleared one that is still there.
struct DrawingsOnScreen: Equatable, Sendable {
    /// Benson's own words, with numbers only.
    let status: String
    /// Every shape with its words. The words can come from the screen, so they are data to the model.
    let list: String

    /// `justDrawn`: they were drawn for the request that is still being worked on.
    init?(_ items: [HUDDrawing], frame: CapturedFrame?, space: ModelCoordinateSpace, justDrawn: Bool = false) {
        guard !items.isEmpty else { return nil }
        let items = items.map(\.placed)
        func at(_ p: CGPoint) -> String? {
            guard let frame else { return JarvisOrchestrator.formatModelPoint(p, space: .pixels) }
            return frame.toImagePoint(logicalPoint: p).map { JarvisOrchestrator.formatModelPoint(frame.toModelPoint(imagePoint: $0, space: space), space: space) }
        }
        let box = Self.bounds(items)
        let center = at(CGPoint(x: box.midX, y: box.midY))
        status = "YOUR DRAWINGS ARE ON SCREEN; the screenshot leaves them out. "
            + (center.map { "Shapes: \(items.count), center: \($0). `move_drawings` with x, y puts that center there. " } ?? "Shapes: \(items.count), on another display. ")
            + "`clear_drawings` removes them. `draw` adds to them; to change one, clear and draw again."
            + (justDrawn ? " You drew them for this request and the user sees them: don't draw them again. If nothing is missing, `more_steps: false`." : "")
        list = "YOUR DRAWINGS:\n" + items.prefix(40).map { item in
            let r = HUDDrawing.Kind.box == item.kind || item.kind == .highlight
            let from = at(CGPoint(x: item.x, y: item.y)) ?? "off screen"
            let to = item.endX.flatMap { x in item.endY.flatMap { at(CGPoint(x: x, y: $0)) } }
                ?? (r ? at(CGPoint(x: item.x + item.width, y: item.y + item.height)) : nil)
            return [item.kind.rawValue, to.map { "\(from)-\($0)" } ?? from, item.colorHex, item.label.map { "\"\($0)\"" }]
                .compactMap { $0 }.joined(separator: " ")
        }.joined(separator: "\n")
    }

    /// A drawing of its own (a diagram, a sketch, an animation), not a mark or two on something that is on screen.
    static func isPicture(_ items: [HUDDrawing]) -> Bool { items.count { !$0.isOnTarget } >= 3 || items.contains { $0.kind == .animation } }

    /// What `clear_drawings` takes away. Right behind `animate` it means what was there before: a model writes the two steps in
    /// either order, and nobody has seen the animation yet.
    static func cleared(_ items: [HUDDrawing], after before: StepOutcome?) -> Set<UUID> {
        let stays = before?.step.op == "animate" && before?.ok == true ? items.last { $0.kind == .animation }?.id : nil
        return Set(items.map(\.id).filter { $0 != stays })
    }

    /// What stays of the drawings on screen when `new` ones are added. Marks give way to the next ones. A picture stays, so
    /// that a label or some arrows can be added to it, unless the new one is drawn over it.
    static func kept(_ old: [HUDDrawing], adding new: [HUDDrawing], sameTask: Bool) -> [HUDDrawing] {
        let old = old.map(\.placed)
        func words(_ item: HUDDrawing) -> String? {
            [.arrow, .line, .underline].contains(item.kind) ? nil : item.label.map { $0.lowercased() }.flatMap { $0.isEmpty ? nil : $0 }
        }
        /// Two shapes with words in one place can't both be read.
        func collide(_ a: HUDDrawing, _ b: HUDDrawing, by part: CGFloat = 0.3) -> Bool {
            let one = HUDCanvasView.globalBoundingRect(for: a), other = HUDCanvasView.globalBoundingRect(for: b), both = one.intersection(other)
            return !both.isNull && both.width * both.height > part * min(one.width * one.height, other.width * other.height)
        }
        func isShape(_ item: HUDDrawing) -> Bool { [.box, .circle, .ripple, .highlight, .animation].contains(item.kind) }
        /// Something is written in it: its own name, or a label that was put there.
        func isFilled(_ item: HUDDrawing, among all: [HUDDrawing]) -> Bool {
            let r = HUDCanvasView.globalBoundingRect(for: item)
            return words(item) != nil || all.contains { $0.kind == .label && words($0) != nil && r.contains(CGPoint(x: $0.x, y: $0.y)) }
        }
        /// Two shapes across each other. One inside the other is a frame or a ring around it, unless there are words in both.
        func cross(_ a: HUDDrawing, _ b: HUDDrawing) -> Bool {
            guard isShape(a), isShape(b), collide(a, b, by: 0.12) else { return false }
            let one = HUDCanvasView.globalBoundingRect(for: a), other = HUDCanvasView.globalBoundingRect(for: b)
            return !(one.contains(other) || other.contains(one)) || (isFilled(a, among: new) && isFilled(b, among: old))
        }
        let named = new.filter { words($0) != nil }
        guard isPicture(old) || (sameTask && !old.contains(where: \.isOnTarget)) else {
            // Marks that were to stay do, but not under the next ones.
            return old.filter { o in o.persist && !new.contains { cross($0, o) || (words($0) != nil && words(o) != nil && (words($0) == words(o) || collide($0, o))) } }
        }
        if isPicture(new) {
            let again = Set(named.compactMap(words)).intersection(old.compactMap(words)).count >= 2
            if again || old.contains(where: { o in new.contains { cross($0, o) } || (words(o) != nil && named.contains { collide($0, o) }) }) { return [] }
        }
        return old.filter { o in !new.contains { $0.kind == o.kind && words($0) != nil && words(o) != nil && collide($0, o) } }
    }

    /// The picture among those on screen that `new` ones add to: the one of the same task, or the one they are drawn right beside.
    static func sheet(for new: [HUDDrawing], among old: [HUDDrawing], sameTask: Bool) -> UUID? {
        let old = old.filter { !$0.isOnTarget }
        if sameTask, let last = old.last { return last.sheet }
        let place = bounds(new).insetBy(dx: -60, dy: -60)
        return old.last { !place.isNull && HUDCanvasView.globalBoundingRect(for: $0).intersects(place) }?.sheet
    }

    /// The ones that go by themselves. A picture is the user's, and stays until they take it away.
    static func passing(_ items: [HUDDrawing]) -> [HUDDrawing] {
        let isPicture = Self.isPicture(items)
        return items.filter { !$0.persist && ($0.isOnTarget || !isPicture) }
    }

    /// Long enough to look at a mark or two. Drawing takes a moment itself: the time to look at it starts after that.
    static func secondsToLook(at items: [HUDDrawing]) -> Double { 8 + min(InkPage.longest, Double(items.count) * 0.4) }

    /// Around all of them, in points from the top left of the main display.
    static func bounds(_ items: [HUDDrawing]) -> CGRect {
        items.reduce(CGRect.null) { $0.union(HUDCanvasView.globalBoundingRect(for: $1.placed)) }
    }

    /// How far to move them so that their center gets to `target`, or as near to it as the display it is on allows.
    static func shift(_ items: [HUDDrawing], to target: CGPoint, displays: [CGRect]) -> CGVector {
        let box = bounds(items)
        guard !box.isNull else { return .zero }
        var d = CGVector(dx: target.x - box.midX, dy: target.y - box.midY)
        guard let area = (displays.first { $0.contains(target) } ?? displays.first { $0.intersects(box) })?.insetBy(dx: 12, dy: 12) else { return d }
        func keep(_ move: CGFloat, _ low: CGFloat, _ high: CGFloat, _ from: CGFloat, _ to: CGFloat) -> CGFloat {
            // What is wider than the display can only be centered on it.
            high - low > to - from ? (from + to - low - high) / 2 : min(max(move, from - low), to - high)
        }
        d.dx = keep(d.dx, box.minX, box.maxX, area.minX, area.maxX)
        d.dy = keep(d.dy, box.minY, box.maxY, area.minY, area.maxY)
        return d
    }
}

extension HUDDrawing {
    /// The same drawing somewhere else, laid out for there: it keeps its id, so it is not drawn again.
    func moved(by d: CGVector) -> HUDDrawing {
        let d = CGVector(dx: d.dx + dragged.dx, dy: d.dy + dragged.dy)
        var out = HUDDrawing(id: id, kind: kind, x: x + d.dx, y: y + d.dy, endX: endX.map { $0 + d.dx }, endY: endY.map { $0 + d.dy },
                             width: width, height: height, label: label, colorHex: colorHex, persist: persist)
        out.isOnTarget = isOnTarget
        out.fillsItsSize = fillsItsSize
        out.sheet = sheet
        out.isDrawn = isDrawn
        out.motion = motion
        return out
    }

    /// With coordinates that say where it is now.
    var placed: HUDDrawing { dragged == .zero ? self : moved(by: .zero) }

    /// Dragged by the user, it keeps the look it has.
    func dragged(by d: CGVector) -> HUDDrawing {
        var out = self
        out.dragged = CGVector(dx: dragged.dx + d.dx, dy: dragged.dy + d.dy)
        return out
    }

    func on(sheet: UUID) -> HUDDrawing {
        var out = self
        out.sheet = self.sheet ?? sheet
        return out
    }
}
