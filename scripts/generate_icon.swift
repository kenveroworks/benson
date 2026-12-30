#!/usr/bin/env swift
import CoreGraphics
import Foundation
import ImageIO

// Draws Benson's icon and writes every file made from it. Run it from the repo root:
//
//     swift scripts/generate_icon.swift
//
// The icon is Benson's face from the bar (`BensonFace` and `BensonMark`): the same rings, head and eyes, in a square instead
// of a circle. Mac files keep the usual margin and shadow around the icon; Windows and Linux files fill the whole square.

/// The face, on the 26-point square it has in the bar.
enum Face {
    static let side: CGFloat = 26
    static let ground: UInt32 = 0x0552D6
    /// From the outside in, each circle around the same point.
    static let tip: CGFloat = 8.6
    static let rings: [(radius: CGFloat, color: UInt32)] = [(17.5, 0x0F74F5), (12, 0x3A9BFF), (7, 0x7CC2FF)]
    static let ink: UInt32 = 0x0A2A6B
    static let eyes = [9.2, 16.8].map { CGRect(x: $0 - 1.6, y: 14.6 - 3.6, width: 3.2, height: 7.2) }
    static let head: CGPath = {
        let path = CGMutablePath()
        path.move(to: CGPoint(x: 2.2, y: 30))
        path.addLine(to: CGPoint(x: 2.2, y: 16.2))
        path.addCurve(to: CGPoint(x: 13, y: 5), control1: CGPoint(x: 2.2, y: 9), control2: CGPoint(x: 7, y: 5))
        path.addCurve(to: CGPoint(x: 23.8, y: 16.2), control1: CGPoint(x: 19, y: 5), control2: CGPoint(x: 23.8, y: 9))
        path.addLine(to: CGPoint(x: 23.8, y: 30))
        path.closeSubpath()
        return path
    }()
}

let sRGB = CGColorSpace(name: CGColorSpace.sRGB)!

func color(_ hex: UInt32, alpha: CGFloat = 1) -> CGColor {
    CGColor(srgbRed: CGFloat(hex >> 16 & 0xFF) / 255, green: CGFloat(hex >> 8 & 0xFF) / 255, blue: CGFloat(hex & 0xFF) / 255, alpha: alpha)
}

/// A square with continuous corners, like the system's own icons, 1024 points wide with (0, 0) at the top left.
let tile: CGPath = {
    let path = CGMutablePath()
    path.move(to: CGPoint(x: 671.8, y: 0))
    let curves: [[CGFloat]] = [
        [773.21, 0, 823.92, 0, 878.5, 17.26], [938.1, 38.95, 985.05, 85.9, 1006.74, 145.5],
        [1024, 200.08, 1024, 250.79, 1024, 352.2], [1024, 671.8],
        [1024, 773.21, 1024, 823.92, 1006.74, 878.5], [985.05, 938.1, 938.1, 985.05, 878.5, 1006.74],
        [823.92, 1024, 773.21, 1024, 671.8, 1024], [352.2, 1024],
        [250.79, 1024, 200.08, 1024, 145.5, 1006.74], [85.9, 985.05, 38.95, 938.1, 17.26, 878.5],
        [0, 823.92, 0, 773.21, 0, 671.8], [0, 352.2],
        [0, 250.79, 0, 200.08, 17.26, 145.5], [38.95, 85.9, 85.9, 38.95, 145.5, 17.26],
        [200.08, 0, 250.79, 0, 352.2, 0]
    ]
    for c in curves {
        if c.count == 2 {
            path.addLine(to: CGPoint(x: c[0], y: c[1]))
        } else {
            path.addCurve(to: CGPoint(x: c[4], y: c[5]), control1: CGPoint(x: c[0], y: c[1]), control2: CGPoint(x: c[2], y: c[3]))
        }
    }
    path.closeSubpath()
    return path
}()

func draw(in context: CGContext) {
    context.saveGState()
    context.addPath(tile)
    context.clip()
    context.saveGState()
    context.scaleBy(x: 1024 / Face.side, y: 1024 / Face.side)
    context.setFillColor(color(Face.ground))
    context.fill(CGRect(x: 0, y: 0, width: Face.side, height: Face.side))
    for ring in Face.rings {
        context.setFillColor(color(ring.color))
        context.fillEllipse(in: CGRect(x: Face.tip - ring.radius, y: Face.tip - ring.radius, width: ring.radius * 2, height: ring.radius * 2))
    }
    context.setFillColor(color(0xFFFFFF))
    context.addPath(Face.head)
    context.fillPath()
    context.setFillColor(color(Face.ink))
    for eye in Face.eyes { context.addPath(CGPath(roundedRect: eye, cornerWidth: 1.6, cornerHeight: 1.6, transform: nil)) }
    context.fillPath()
    context.restoreGState()

    // A fine blue edge, so the white of the head ends somewhere on a white page.
    context.addPath(tile)
    context.setLineWidth(rim.width)
    context.setStrokeColor(color(Face.ground, alpha: rim.alpha))
    context.strokePath()
    context.restoreGState()
}

/// Half of it lies outside the square and is cut off.
let rim: (width: CGFloat, alpha: CGFloat) = (28, 0.45)

func png(size: Int, macMargin: Bool) -> Data {
    let context = CGContext(
        data: nil, width: size, height: size, bitsPerComponent: 8, bytesPerRow: 0,
        space: sRGB, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
    )!
    let scale = CGFloat(size) / 1024
    context.translateBy(x: 0, y: CGFloat(size))
    context.scaleBy(x: scale, y: -scale)
    if macMargin {
        context.setShadow(offset: CGSize(width: 0, height: -12 * scale), blur: 28 * scale, color: color(0x000000, alpha: 0.3))
        context.beginTransparencyLayer(auxiliaryInfo: nil)
        context.translateBy(x: 100, y: 100)
        context.scaleBy(x: 0.8047, y: 0.8047)
        draw(in: context)
        context.endTransparencyLayer()
    } else {
        draw(in: context)
    }

    let data = NSMutableData()
    let destination = CGImageDestinationCreateWithData(data, "public.png" as CFString, 1, nil)!
    CGImageDestinationAddImage(destination, context.makeImage()!, nil)
    precondition(CGImageDestinationFinalize(destination), "The image could not be written as a PNG")
    return data as Data
}

func bytes<T: FixedWidthInteger>(_ value: T) -> Data { withUnsafeBytes(of: value) { Data($0) } }

/// A Mac icon file, written by Apple's own tool. It has no 16 and 32 px pictures for screens that are not Retina: macOS
/// makes those from the larger ones. Given its own, it draws a PNG as coloured noise and puts a grey plate behind the rest.
func icns() throws -> Data {
    let folder = FileManager.default.temporaryDirectory.appendingPathComponent("benson-\(UUID().uuidString)")
    let iconset = folder.appendingPathComponent("AppIcon.iconset")
    try FileManager.default.createDirectory(at: iconset, withIntermediateDirectories: true)
    defer { try? FileManager.default.removeItem(at: folder) }
    for points in [16, 32, 128, 256, 512] {
        if points > 32 {
            try png(size: points, macMargin: true).write(to: iconset.appendingPathComponent("icon_\(points)x\(points).png"))
        }
        try png(size: points * 2, macMargin: true).write(to: iconset.appendingPathComponent("icon_\(points)x\(points)@2x.png"))
    }
    let result = folder.appendingPathComponent("AppIcon.icns")
    let tool = Process()
    tool.executableURL = URL(fileURLWithPath: "/usr/bin/iconutil")
    tool.arguments = ["-c", "icns", iconset.path, "-o", result.path]
    try tool.run()
    tool.waitUntilExit()
    precondition(tool.terminationStatus == 0, "iconutil could not write the Mac icon")
    return try Data(contentsOf: result)
}

/// A Windows icon file: one PNG per size.
func ico() -> Data {
    let sizes = [16, 24, 32, 48, 64, 128, 256]
    var header = bytes(UInt16(0).littleEndian) + bytes(UInt16(1).littleEndian) + bytes(UInt16(sizes.count).littleEndian)
    var body = Data()
    for size in sizes {
        let image = png(size: size, macMargin: false)
        let side = UInt8(size == 256 ? 0 : size)
        header += Data([side, side, 0, 0]) + bytes(UInt16(1).littleEndian) + bytes(UInt16(32).littleEndian)
        header += bytes(UInt32(image.count).littleEndian) + bytes(UInt32(6 + 16 * sizes.count + body.count).littleEndian)
        body += image
    }
    return header + body
}

/// The same picture as a drawing for web pages. The website's own script looks for the names `c` and `rim`.
func svg() -> Data {
    func n(_ value: CGFloat) -> String { String(format: "%g", (Double(value) * 100).rounded() / 100) }
    func hex(_ value: UInt32) -> String { String(format: "#%06X", value) }
    func outline(_ path: CGPath) -> String {
        var text = ""
        path.applyWithBlock { step in
            let at = step.pointee.points
            func p(_ i: Int) -> String { "\(n(at[i].x)) \(n(at[i].y))" }
            switch step.pointee.type {
            case .moveToPoint: text += "M\(p(0))"
            case .addLineToPoint: text += "L\(p(0))"
            case .addCurveToPoint: text += "C\(p(0)) \(p(1)) \(p(2))"
            case .addQuadCurveToPoint: text += "Q\(p(0)) \(p(1))"
            case .closeSubpath: text += "Z"
            @unknown default: break
            }
        }
        return text
    }
    let rings = Face.rings.map { "<circle cx=\"\(n(Face.tip))\" cy=\"\(n(Face.tip))\" r=\"\(n($0.radius))\" fill=\"\(hex($0.color))\"/>" }
    let eyes = Face.eyes.map {
        "<rect x=\"\(n($0.minX))\" y=\"\(n($0.minY))\" width=\"\(n($0.width))\" height=\"\(n($0.height))\" rx=\"1.6\"/>"
    }
    return Data("""
    <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1024 1024"><defs><clipPath id="c"><path d="\(outline(tile))"/></clipPath></defs>
    <g clip-path="url(#c)"><g transform="scale(\(1024 / Double(Face.side)))"><rect width="26" height="26" fill="\(hex(Face.ground))"/>\(rings.joined())
    <path d="\(outline(Face.head))" fill="#fff"/><g fill="\(hex(Face.ink))">\(eyes.joined())</g></g>
    <path id="rim" d="\(outline(tile))" fill="none" stroke="\(hex(Face.ground))" stroke-opacity="\(n(rim.alpha))" stroke-width="\(n(rim.width))"/></g></svg>

    """.utf8)
}

let files: [(path: String, data: Data)] = [
    ("docs/logo.svg", svg()),
    ("Resources/AppIcon.icns", try icns()),
    ("docs/icon.png", png(size: 512, macMargin: true)),
    ("windows/resources/AppIcon.ico", ico()),
    ("windows/docs/icon.png", png(size: 512, macMargin: false)),
    ("linux/resources/icon.png", png(size: 512, macMargin: false)),
    ("linux/resources/tray.png", png(size: 32, macMargin: false))
]
for file in files {
    let url = URL(fileURLWithPath: file.path)
    try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
    try file.data.write(to: url, options: .atomic)
    print("Wrote \(file.path) (\(file.data.count) bytes)")
}
