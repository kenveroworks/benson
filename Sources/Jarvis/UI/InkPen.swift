import SwiftUI

/// One stroke of a pen: where it goes, and how thick it is at each point.
struct InkLine: Sendable, Equatable {
    let points: [CGPoint]
    /// Half the thickness at each point.
    let halfWidths: [CGFloat]
    let length: CGFloat
    /// The area the stroke can touch, its soft edge included.
    let bounds: CGRect

    init(points: [CGPoint], halfWidths: [CGFloat], length: CGFloat) {
        (self.points, self.halfWidths, self.length) = (points, halfWidths, length)
        bounds = points.reduce(CGRect.null) { $0.union(CGRect(origin: $1, size: .zero)) }.insetBy(dx: -9, dy: -9)
    }

    func moved(by d: CGVector) -> InkLine {
        InkLine(points: points.map { CGPoint(x: $0.x + d.dx, y: $0.y + d.dy) }, halfWidths: halfWidths, length: length)
    }

    /// The filled outline of the first part of the stroke, `grow` points thicker on each side.
    func outline(upTo progress: CGFloat = 1, grow: CGFloat = 0) -> Path {
        var path = Path()
        let count = min(points.count, Int((CGFloat(points.count) * min(max(progress, 0), 1)).rounded(.up)))
        guard count >= 2 else { return path }
        var left: [CGPoint] = [], right: [CGPoint] = []
        for i in Array(stride(from: 0, to: count - 1, by: 2)) + [count - 1] {
            let a = points[max(0, i - 1)], b = points[min(points.count - 1, i + 1)], d = max(0.001, InkPen.distance(a, b))
            let nx = -(b.y - a.y) / d, ny = (b.x - a.x) / d, w = halfWidths[i] + grow
            left.append(CGPoint(x: points[i].x + nx * w, y: points[i].y + ny * w))
            right.append(CGPoint(x: points[i].x - nx * w, y: points[i].y - ny * w))
        }
        func follow(_ side: [CGPoint]) {
            for i in side.indices.dropFirst().dropLast() { path.addQuadCurve(to: InkPen.between(side[i], side[i + 1], 0.5), control: side[i]) }
            path.addLine(to: side[side.count - 1])
        }
        path.move(to: left[0])
        follow(left)
        path.addLine(to: right[right.count - 1])
        follow(right.reversed())
        path.closeSubpath()
        // Round ends, turning the same way as the outline so that they never cut a hole in it.
        for i in [0, count - 1] {
            let w = halfWidths[i] + grow
            path.addLines((0..<14).map { k in
                let u = -CGFloat(k) / 14 * 2 * .pi
                return CGPoint(x: points[i].x + cos(u) * w, y: points[i].y + sin(u) * w)
            })
            path.closeSubpath()
        }
        return path
    }
}

/// Draws lines as a hand with a pen would: they swell and thin out, drift a little, and no corner is quite exact.
struct InkPen {
    static let width: CGFloat = 3
    /// Bradley Hand comes with macOS. Letters it does not have are drawn in the system font.
    static let handwriting = "BradleyHandITCTT-Bold"

    private var state: UInt64

    init(seed: UInt64) { state = seed | 1 }

    /// The same drawing always looks the same.
    init(id: UUID, salt: UInt64 = 0) {
        let b = id.uuid
        let bytes = [b.0, b.1, b.2, b.3, b.4, b.5, b.6, b.7]
        self.init(seed: bytes.reduce(UInt64(0)) { $0 << 8 | UInt64($1) } &+ salt &* 0x9E37_79B9_7F4A_7C15)
    }

    /// From -1 to 1.
    mutating func random() -> CGFloat {
        state = state &* 6_364_136_223_846_793_005 &+ 1_442_695_040_888_963_407
        return CGFloat((state >> 33) & 0xFF_FFFF) / CGFloat(0xFF_FFFF) * 2 - 1
    }

    static func distance(_ a: CGPoint, _ b: CGPoint) -> CGFloat { hypot(a.x - b.x, a.y - b.y) }
    static func between(_ a: CGPoint, _ b: CGPoint, _ t: CGFloat) -> CGPoint { CGPoint(x: a.x + (b.x - a.x) * t, y: a.y + (b.y - a.y) * t) }

    // MARK: - The hand

    /// A smooth curve through the points, sampled every 2 points or so.
    static func smooth(_ p: [CGPoint]) -> [CGPoint] {
        guard p.count >= 2 else { return p }
        var out: [CGPoint] = []
        for i in 0..<(p.count - 1) {
            let a = p[max(0, i - 1)], b = p[i], c = p[i + 1], d = p[min(p.count - 1, i + 2)]
            let n = max(1, Int(distance(b, c) / 2))
            for k in 0..<n {
                let t = CGFloat(k) / CGFloat(n), t2 = t * t, t3 = t2 * t
                func f(_ a: CGFloat, _ b: CGFloat, _ c: CGFloat, _ d: CGFloat) -> CGFloat {
                    0.5 * ((2 * b) + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t2 + (3 * b - a - 3 * c + d) * t3)
                }
                out.append(CGPoint(x: f(a.x, b.x, c.x, d.x), y: f(a.y, b.y, c.y, d.y)))
            }
        }
        out.append(p[p.count - 1])
        return out
    }

    /// The stroke along a curve. It drifts in a few long waves, starts and ends thin, and is a little heavier going down.
    mutating func stroke(_ through: [CGPoint], width: CGFloat = InkPen.width, drift: CGFloat = 1, taper: CGFloat = 26) -> InkLine {
        let curve = Self.smooth(through)
        guard curve.count >= 2 else { return InkLine(points: [], halfWidths: [], length: 0) }
        var along: [CGFloat] = [0]
        for i in 1..<curve.count { along.append(along[i - 1] + Self.distance(curve[i], curve[i - 1])) }
        let total = max(1, along[along.count - 1]), ph = (0..<6).map { _ in random() * .pi }
        let amount = drift * min(1, total / 60)
        let points = curve.enumerated().map { i, q in
            let s = along[i]
            return CGPoint(x: q.x + amount * (sin(s / 61 + ph[0]) * 0.65 + sin(s / 27 + ph[1]) * 0.3),
                           y: q.y + amount * (sin(s / 53 + ph[2]) * 0.65 + sin(s / 31 + ph[3]) * 0.3))
        }
        let ends = min(taper, total * 0.35)
        let halfWidths = points.indices.map { i -> CGFloat in
            let a = points[max(0, i - 1)], b = points[min(points.count - 1, i + 1)], s = along[i]
            let fromEnd = min(1, min(s / ends, (total - s) / (ends * 1.4))), ease = 0.24 + 0.76 * sin(fromEnd * .pi / 2)
            let down = 1 + 0.12 * abs(b.y - a.y) / max(0.001, Self.distance(a, b))
            return max(0.35, width * 0.5 * ease * down * (1 + 0.2 * sin(s / 47 + ph[4]) + 0.13 * sin(s / 19 + ph[5])))
        }
        return InkLine(points: points, halfWidths: halfWidths, length: total)
    }

    // MARK: - Shapes

    /// One go around a box: round corners, sides that bow, and an end that runs a little past the start.
    mutating func box(_ r: CGRect) -> InkLine { stroke(boxOutline(r, runsOver: min(34, r.width * 0.3))) }

    mutating func boxOutline(_ r: CGRect, runsOver: CGFloat) -> [CGPoint] {
        let c = min(18, min(r.width, r.height) * 0.3), slip = min(2.2, r.height * 0.04)
        let off = (0..<4).map { _ in CGPoint(x: random() * slip, y: random() * slip) }
        let tl = CGPoint(x: r.minX + c + off[0].x, y: r.minY + c + off[0].y), tr = CGPoint(x: r.maxX - c + off[1].x, y: r.minY + c + off[1].y)
        let br = CGPoint(x: r.maxX - c + off[2].x, y: r.maxY - c + off[2].y), bl = CGPoint(x: r.minX + c + off[3].x, y: r.maxY - c + off[3].y)
        var out: [CGPoint] = []
        func side(_ a: CGPoint, _ b: CGPoint, _ n: CGPoint) {
            // A short side hardly bows: it would look like a bump.
            let k = max(2, Int(Self.distance(a, b) / 9)), bow = min(2.6, Self.distance(a, b) * 0.018)
            for i in 0..<k {
                let t = CGFloat(i) / CGFloat(k), q = Self.between(a, b, t), e = sin(t * .pi) * bow
                out.append(CGPoint(x: q.x + n.x * e, y: q.y + n.y * e))
            }
        }
        func corner(_ m: CGPoint, from: CGFloat) {
            for i in 0..<4 { let u = from + CGFloat(i) / 4 * .pi / 2; out.append(CGPoint(x: m.x + cos(u) * c, y: m.y + sin(u) * c)) }
        }
        side(CGPoint(x: tl.x, y: tl.y - c), CGPoint(x: tr.x, y: tr.y - c), CGPoint(x: 0, y: -1)); corner(tr, from: -.pi / 2)
        side(CGPoint(x: tr.x + c, y: tr.y), CGPoint(x: br.x + c, y: br.y), CGPoint(x: 1, y: 0)); corner(br, from: 0)
        side(CGPoint(x: br.x, y: br.y + c), CGPoint(x: bl.x, y: bl.y + c), CGPoint(x: 0, y: 1)); corner(bl, from: .pi / 2)
        side(CGPoint(x: bl.x - c, y: bl.y), CGPoint(x: tl.x - c, y: tl.y), CGPoint(x: -1, y: 0)); corner(tl, from: .pi)
        out.append(CGPoint(x: tl.x, y: tl.y - c - 0.5))
        var t: CGFloat = 9
        while t < runsOver { out.append(CGPoint(x: tl.x + t, y: tl.y - c - 0.5 - t * 0.115)); t += 9 }
        return out
    }

    /// Once around, starting at the upper left, with an end that passes the start on the outside.
    mutating func circle(_ r: CGRect) -> InkLine {
        let rx = max(6, r.width / 2), ry = max(6, r.height / 2), start = -CGFloat.pi * 0.62 + random() * 0.25, turn = 2 * CGFloat.pi + 0.42
        let lean = random() * 0.02, n = max(16, Int((rx + ry) / 7))
        return stroke((0...n).map { i in
            let t = CGFloat(i) / CGFloat(n), u = start + turn * t
            let k = 0.985 + 0.02 * sin(t * .pi * 2 + lean * 40) + 0.05 * t * t
            return CGPoint(x: r.midX + cos(u) * rx * k + sin(u) * ry * lean, y: r.midY + sin(u) * ry * k)
        })
    }

    mutating func line(_ a: CGPoint, _ b: CGPoint) -> InkLine { stroke(arched(a, b, by: min(7, Self.distance(a, b) * 0.03) * random())) }

    /// Under words: quick, and rising a little at the end.
    mutating func underline(_ a: CGPoint, _ b: CGPoint) -> InkLine {
        stroke([CGPoint(x: a.x, y: a.y + 2), CGPoint(x: Self.between(a, b, 0.36).x, y: a.y - 1.5),
                CGPoint(x: Self.between(a, b, 0.72).x, y: b.y - 1), CGPoint(x: b.x, y: b.y - 3)], drift: 0.6)
    }

    /// The shaft and the two strokes of the head.
    mutating func arrow(_ a: CGPoint, _ b: CGPoint) -> [InkLine] {
        let d = Self.distance(a, b)
        // Always over the top, as a right hand draws it.
        let side: CGFloat = b.x >= a.x ? -1 : 1
        return arrow(along: arched(a, b, by: min(16, d * 0.13) * side))
    }

    mutating func arrow(along path: [CGPoint]) -> [InkLine] {
        let curve = Self.smooth(path)
        guard let tip = curve.last, curve.count >= 2 else { return [] }
        let length = zip(curve, curve.dropFirst()).reduce(0) { $0 + Self.distance($1.0, $1.1) }
        let back = curve[max(0, curve.count - 7)], angle = atan2(tip.y - back.y, tip.x - back.x), head = min(16, max(9, length * 0.24))
        func barb(_ spread: CGFloat, _ size: CGFloat) -> [CGPoint] {
            let end = CGPoint(x: tip.x - size * cos(angle + spread), y: tip.y - size * sin(angle + spread)), mid = Self.between(tip, end, 0.5)
            return [CGPoint(x: tip.x + cos(angle), y: tip.y + sin(angle)), CGPoint(x: mid.x + cos(angle) * 1.4, y: mid.y + sin(angle) * 1.4), end]
        }
        return [stroke(path), stroke(barb(0.56, head), drift: 0.2), stroke(barb(-0.5, head * 0.88), drift: 0.2)]
    }

    /// Points from `a` to `b` on a bow that is `height` high.
    private func arched(_ a: CGPoint, _ b: CGPoint, by height: CGFloat) -> [CGPoint] {
        let d = max(1, Self.distance(a, b)), nx = -(b.y - a.y) / d, ny = (b.x - a.x) / d
        return [(CGFloat(0), CGFloat(0)), (0.25, 0.72), (0.52, 1), (0.8, 0.6), (1, 0)].map { t, k in
            // `ny` is positive to the right, so a negative height bows upward.
            let q = Self.between(a, b, t)
            return CGPoint(x: q.x + nx * height * k, y: q.y + ny * height * k)
        }
    }
}

/// The part of a stroke that has been drawn so far, in a frame of the size of its `bounds`.
struct InkStrokeShape: Shape {
    let line: InkLine
    var grow: CGFloat = 0
    var progress: CGFloat

    var animatableData: CGFloat {
        get { progress }
        set { progress = newValue }
    }

    func path(in rect: CGRect) -> Path { line.outline(upTo: progress, grow: grow).offsetBy(dx: -line.bounds.minX, dy: -line.bounds.minY) }
}

/// A finished circle that fills its frame.
struct InkCircleShape: Shape {
    let id: UUID

    func path(in rect: CGRect) -> Path {
        var pen = InkPen(id: id)
        return pen.circle(rect).outline()
    }
}

/// A finished arrow in the coordinates of its frame.
struct InkArrowShape: Shape {
    let start: CGPoint
    let end: CGPoint
    let id: UUID

    func path(in rect: CGRect) -> Path {
        var pen = InkPen(id: id, salt: 7), path = Path()
        for line in pen.arrow(start, end) { path.addPath(line.outline()) }
        return path
    }
}
