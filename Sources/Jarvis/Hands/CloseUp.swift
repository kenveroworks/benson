import CoreGraphics
import Foundation

/// A part of the screen that the model wants to see larger. It gets the whole screen as always and this part as a second
/// picture, so every point and every control is where it was.
enum CloseUp {
    private static let margin = 0.1, leastMargin = 20.0
    private static let least = CGSize(width: 240, height: 135), usual = CGSize(width: 640, height: 360)

    /// Where that part is on screen. It is given like any part of a picture, by its top left corner and its size. When it
    /// would reach over the edge that way and lies in the picture around that point, the point is its middle.
    static func region(_ frame: CapturedFrame?, x: Double, y: Double, width: Double?, height: Double?, space: ModelCoordinateSpace) -> CGRect {
        let at = frame?.toLogicalPoint(modelX: x, modelY: y, space: space) ?? CGPoint(x: x, y: y)
        let screen = frame?.logicalBounds ?? .null
        var part = around(at, usual)
        if let width, let height, width > 0, height > 0 {
            let points = frame?.modelScaleFactors(space: space) ?? (sx: 1, sy: 1)
            part = CGRect(origin: at, size: CGSize(width: width * points.sx, height: height * points.sy))
            if !screen.isEmpty, !holds(screen, part), holds(screen, around(at, part.size)) { part = around(at, part.size) }
        }
        part = part.insetBy(dx: -max(leastMargin, part.width * margin), dy: -max(leastMargin, part.height * margin))
        part = around(CGPoint(x: part.midX, y: part.midY), CGSize(width: max(part.width, least.width), height: max(part.height, least.height)))
        return screen.isEmpty ? part : within(part, screen)
    }

    /// Moved and cut so that all of it is on that screen.
    static func within(_ part: CGRect, _ screen: CGRect) -> CGRect {
        let wide = min(part.width, screen.width), high = min(part.height, screen.height)
        return CGRect(x: min(max(part.minX, screen.minX), screen.maxX - wide), y: min(max(part.minY, screen.minY), screen.maxY - high), width: wide, height: high)
    }

    /// How much larger than on screen it is shown: enough for small print, and no more than a picture of a whole screen.
    static func scale(_ part: CGSize) -> Double {
        let most = 3.0, widest = 1920.0, highest = 1080.0, pixels = 1_200_000.0
        guard part.width > 0, part.height > 0 else { return 1 }
        return min(most, (pixels / (part.width * part.height)).squareRoot(), widest / part.width, highest / part.height)
    }

    /// What the model is told about the second picture, in the numbers of the first.
    static func note(_ closeUp: CapturedFrame, whole: CapturedFrame, space: ModelCoordinateSpace) -> String {
        let part = closeUp.logicalBounds
        func told(_ x: CGFloat, _ y: CGFloat) -> String { whole.told(CGPoint(x: x, y: y), space: space) }
        let larger = closeUp.encodedSize.width / part.width * whole.scaleFactors().sx
        return "SECOND PICTURE: the part of the first from \(told(part.minX, part.minY)) to \(told(part.maxX, part.maxY)), \(String(format: "%.1f", larger)) times as large. It is only there to look at: every point you give is one in the first picture."
    }

    private static func around(_ middle: CGPoint, _ size: CGSize) -> CGRect { CGRect(x: middle.x - size.width / 2, y: middle.y - size.height / 2, width: size.width, height: size.height) }

    private static func holds(_ screen: CGRect, _ part: CGRect) -> Bool { screen.insetBy(dx: -2, dy: -2).contains(part) }
}

extension CapturedFrame {
    /// A place on screen in the numbers of this picture. The model takes up points from everything it is told.
    func told(_ at: CGPoint, space: ModelCoordinateSpace) -> String {
        guard logicalBounds.width > 0, logicalBounds.height > 0 else { return JarvisOrchestrator.formatModelPoint(at, space: .pixels) }
        let there = CGPoint(x: (at.x - logicalBounds.minX) * encodedSize.width / logicalBounds.width, y: (at.y - logicalBounds.minY) * encodedSize.height / logicalBounds.height)
        return JarvisOrchestrator.formatModelPoint(toModelPoint(imagePoint: there, space: space), space: space)
    }
}
