import CoreGraphics
import Foundation

/// A drawing that the user has clicked on: all that belongs to it, where its ink is on the page, and the middle of the X that
/// takes it away.
struct InkChoice: Equatable {
    let ids: Set<UUID>
    let box: CGRect
    let cross: CGPoint
}

/// Which drawing the user takes hold of, and what comes along.
enum InkGrab {
    /// How far from a line the pointer may be.
    static let reach: CGFloat = 9
    /// A mark lies close around a button or right below some words, and those still have to take a press: only its ink counts.
    static let reachOfMark: CGFloat = 4
    /// The outline of a chosen drawing keeps this distance to its ink.
    static let margin: CGFloat = 8
    /// Half as wide as the X.
    static let crossRadius: CGFloat = 11

    /// The drawing with ink at `p`, a place on the page. What was drawn last lies on top. A highlight can't be taken: it lies
    /// on words that the user may want to click or select.
    static func item(at p: CGPoint, on page: InkPage, textSize: (String, CGFloat) -> CGSize) -> UUID? {
        page.parts.last { part in
            switch part.ink {
            case .wash: return false
            case .motion(_, let r): return r.contains(p)
            case .words: return part.areas(textSize: textSize).contains { $0.insetBy(dx: -4, dy: -2).contains(p) }
            case .stroke(let line): return line.bounds.insetBy(dx: -4, dy: -4).contains(p) && line.points.contains { InkPen.distance($0, p) <= (part.isMark ? reachOfMark : reach) }
            }
        }?.item
    }

    /// A mark on something goes by itself. What was drawn as one picture stays together.
    static func group(of id: UUID, in items: [HUDDrawing]) -> Set<UUID> {
        guard let held = items.first(where: { $0.id == id }), !held.isOnTarget else { return [id] }
        return Set(items.filter { !$0.isOnTarget && $0.sheet == held.sheet }.map(\.id))
    }

    /// Where the ink of these drawings is on the page.
    static func bounds(of ids: Set<UUID>, on page: InkPage, textSize: (String, CGFloat) -> CGSize) -> CGRect {
        page.parts.filter { ids.contains($0.item) }.flatMap { $0.areas(textSize: textSize) }.reduce(CGRect.null) { $0.union($1) }
    }

    /// The X is at the top right corner of the outline, and always on the screen. nil when they have no ink on this page.
    static func choice(of ids: Set<UUID>, on page: InkPage, in screen: CGSize, textSize: (String, CGFloat) -> CGSize) -> InkChoice? {
        let box = bounds(of: ids, on: page, textSize: textSize), edge = crossRadius + 4
        guard !box.isNull else { return nil }
        return InkChoice(ids: ids, box: box, cross: CGPoint(x: max(edge, min(box.maxX + margin, screen.width - edge)),
                                                            y: max(edge, min(box.minY - margin, screen.height - edge))))
    }

    /// A little beside the X counts too.
    static func isOnCross(_ p: CGPoint, of choice: InkChoice) -> Bool { InkPen.distance(p, choice.cross) <= crossRadius + 3 }

    /// As far as the pointer went, but not over the edge of the screen. What hung over it before may stay so.
    static func kept(_ d: CGVector, of box: CGRect, in screen: CGSize) -> CGVector {
        guard !box.isNull else { return d }
        let edge: CGFloat = 6
        return CGVector(dx: min(max(d.dx, min(0, edge - box.minX)), max(0, screen.width - edge - box.maxX)),
                        dy: min(max(d.dy, min(0, edge - box.minY)), max(0, screen.height - edge - box.maxY)))
    }
}
