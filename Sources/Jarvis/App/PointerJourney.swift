import CoreGraphics
import Foundation

/// The way Benson's own pointer takes to the next control. It sets off as soon as the target is known, while the rest is
/// still being checked, and nothing ever waits for it: the press comes when it comes. So the user sees at once that
/// something happens, and where. The same as `PointerJourney.cs` on Windows and Linux.
enum PointerJourney {
    private static let shortest = 0.09, longest = 0.24, perPoint = 0.00016
    /// A hand does not move along a ruler.
    private static let bendPerPoint = 0.05, mostBend = 22.0
    /// Two points this close are the same place to the eye.
    static let near = 4.0

    static func distance(_ a: CGPoint, _ b: CGPoint) -> Double { hypot(b.x - a.x, b.y - a.y) }

    /// In seconds. A far target takes longer, but not much longer. Zero when it is there already or nothing is to move.
    static func duration(from: CGPoint, to: CGPoint, still: Bool = false) -> Double {
        let distance = distance(from, to)
        return still || distance < near ? 0 : min(max(shortest + distance * perPoint, shortest), longest)
    }

    /// Where it is after a part of the time, 0 to 1: quick at first and gentle on arrival.
    static func at(_ from: CGPoint, _ to: CGPoint, part: Double) -> CGPoint {
        guard part < 1 else { return to }
        let t = 1 - pow(1 - max(part, 0), 3), dx = to.x - from.x, dy = to.y - from.y, distance = hypot(dx, dy)
        guard distance >= 1 else { return to }
        let bend = sin(.pi * t) * min(distance * bendPerPoint, mostBend) * (dx >= 0 ? -1 : 1)
        return CGPoint(x: from.x + dx * t - dy / distance * bend, y: from.y + dy * t + dx / distance * bend)
    }
}
