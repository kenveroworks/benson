import CoreGraphics
import Foundation

/// Benson's screenshots leave out its own windows, its drawings too. So the model is told what it has drawn and where:
/// otherwise it says that there is no drawing, or that it cleared one that is still there.
struct DrawingsOnScreen: Equatable, Sendable {
    /// Benson's own words, with numbers only.
    let status: String
    /// Every shape with its words. The words can come from the screen, so they are data to the model.
    let list: String

    init?(_ items: [HUDDrawing], frame: CapturedFrame?, space: ModelCoordinateSpace) {
        guard !items.isEmpty else { return nil }
        func at(_ p: CGPoint) -> String? {
            guard let frame else { return JarvisOrchestrator.formatModelPoint(p, space: .pixels) }
            return frame.toImagePoint(logicalPoint: p).map { JarvisOrchestrator.formatModelPoint(frame.toModelPoint(imagePoint: $0, space: space), space: space) }
        }
        let box = Self.bounds(items)
        let center = at(CGPoint(x: box.midX, y: box.midY))
        status = "YOUR DRAWINGS ARE ON SCREEN; the screenshot leaves them out. "
            + (center.map { "Shapes: \(items.count), center: \($0). `move_drawings` with x, y puts that center there. " } ?? "Shapes: \(items.count), on another display. ")
            + "`clear_drawings` removes them. `annotate` adds to them; to change one, clear and draw again."
        list = "YOUR DRAWINGS:\n" + items.prefix(40).map { item in
            let r = HUDDrawing.Kind.box == item.kind || item.kind == .highlight
            let from = at(CGPoint(x: item.x, y: item.y)) ?? "off screen"
            let to = item.endX.flatMap { x in item.endY.flatMap { at(CGPoint(x: x, y: $0)) } }
                ?? (r ? at(CGPoint(x: item.x + item.width, y: item.y + item.height)) : nil)
            return [item.kind.rawValue, to.map { "\(from)-\($0)" } ?? from, item.colorHex, item.label.map { "\"\($0)\"" }]
                .compactMap { $0 }.joined(separator: " ")
        }.joined(separator: "\n")
    }

    /// Around all of them, in points from the top left of the main display.
    static func bounds(_ items: [HUDDrawing]) -> CGRect {
        items.reduce(CGRect.null) { $0.union(HUDCanvasView.globalBoundingRect(for: $1)) }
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
    /// The same drawing somewhere else: it keeps its id, so it is not drawn again.
    func moved(by d: CGVector) -> HUDDrawing {
        var out = HUDDrawing(id: id, kind: kind, x: x + d.dx, y: y + d.dy, endX: endX.map { $0 + d.dx }, endY: endY.map { $0 + d.dy },
                             width: width, height: height, label: label, colorHex: colorHex, persist: persist)
        out.isOnTarget = isOnTarget
        return out
    }
}
