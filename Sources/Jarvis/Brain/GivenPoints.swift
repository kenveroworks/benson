import CoreGraphics
import Foundation

/// The points of a task and the picture that each of them is in. The model reads its earlier steps, and takes up a point
/// from one of them although the picture has another size by now, or shows another part. Then the point is meant where it was.
struct GivenPoints {
    struct Picture: Equatable, Sendable {
        let size: CGSize
        /// The part of the screen that it shows.
        let shows: CGRect

        init?(size: CGSize, shows: CGRect) {
            guard size.width > 0, size.height > 0, shows.width > 0, shows.height > 0 else { return nil }
            (self.size, self.shows) = (size, shows)
        }

        /// nil when the model gives its points as shares of the picture: those mean the same in every size.
        init?(_ frame: CapturedFrame?, space: ModelCoordinateSpace) {
            guard let frame, space == .pixels || space == .auto else { return nil }
            self.init(size: frame.encodedSize, shows: frame.logicalBounds)
        }

        fileprivate func onScreen(_ at: CGPoint) -> CGPoint { CGPoint(x: shows.minX + at.x * shows.width / size.width, y: shows.minY + at.y * shows.height / size.height) }
        func inPicture(_ at: CGPoint) -> CGPoint { CGPoint(x: (at.x - shows.minX) * size.width / shows.width, y: (at.y - shows.minY) * size.height / shows.height) }
        /// The same place in another picture, in whole pixels.
        fileprivate func moved(_ at: CGPoint, to other: Picture) -> CGPoint {
            let there = other.inPicture(onScreen(at))
            return CGPoint(x: there.x.rounded(), y: there.y.rounded())
        }
    }

    // The model does not repeat a point to the pixel. A control's middle is told to it in whole pixels.
    private static let samePlace = 4.0, fromTheList = 3.0
    private var given: [(at: CGPoint, picture: Picture)] = []

    mutating func add(_ at: CGPoint, _ picture: Picture?) {
        if let picture, !given.contains(where: { $0.at == at && $0.picture == picture }) { given.append((at, picture)) }
    }

    /// The step as it is meant in this picture, and its points are kept for later. `middles`: of the controls that the model
    /// was told with this picture, in its pixels. A point there is from that list.
    mutating func inThisPicture(_ step: ActionStep, _ picture: Picture?, middles: [CGPoint]) -> ActionStep {
        guard let picture else { return step }
        var step = step
        if let x = step.x, let y = step.y {
            let end = (step.end_x, step.end_y)
            step = Self.scaled(step, from: self.picture(of: CGPoint(x: x, y: y), now: picture, middles), to: picture)
            (step.end_x, step.end_y) = end
            add(CGPoint(x: step.x ?? x, y: step.y ?? y), picture)
        }
        if let x = step.end_x, let y = step.end_y {
            let from = self.picture(of: CGPoint(x: x, y: y), now: picture, middles), end = from == picture ? CGPoint(x: x, y: y) : from.moved(CGPoint(x: x, y: y), to: picture)
            (step.end_x, step.end_y) = (end.x, end.y)
            add(end, picture)
        }
        return step
    }

    /// The same step in the pixels of another picture.
    static func scaled(_ step: ActionStep, from: Picture?, to: Picture?) -> ActionStep {
        guard let from, let to, from != to else { return step }
        var step = step
        if let x = step.x, let y = step.y {
            let at = from.moved(CGPoint(x: x, y: y), to: to)
            (step.x, step.y) = (at.x, at.y)
        }
        if let x = step.end_x, let y = step.end_y {
            let at = from.moved(CGPoint(x: x, y: y), to: to)
            (step.end_x, step.end_y) = (at.x, at.y)
        }
        step.width = step.width.map { ($0 * from.shows.width / from.size.width * to.size.width / to.shows.width).rounded() }
        step.height = step.height.map { ($0 * from.shows.height / from.size.height * to.size.height / to.shows.height).rounded() }
        return step
    }

    private func picture(of at: CGPoint, now: Picture, _ middles: [CGPoint]) -> Picture {
        func near(_ other: CGPoint, _ limit: Double) -> Bool { abs(other.x - at.x) <= limit && abs(other.y - at.y) <= limit }
        let same = given.filter { near($0.at, Self.samePlace) }
        guard let last = same.last, !same.contains(where: { $0.picture == now }), !middles.contains(where: { near($0, Self.fromTheList) }) else { return now }
        return last.picture
    }
}
