import SwiftUI

/// The pages, the feature cards, the colours and the icons of Settings. `Resources/Shared/settings.json` holds them for every
/// system, so all three look alike. Every icon is drawn on a square of 24 units, with Benson's rings behind it.
struct SettingsLook: Decodable, Sendable {
    struct Words: Decodable, Sendable {
        let id: String, title: String, summary: String
        /// What to say to use it. Empty for a feature with a switch.
        var say: String?
        /// What is behind the Advanced card of a page.
        var advanced: String?
    }

    struct Layer: Decodable, Sendable {
        /// The name of a colour: `paper`, `ink`, `tone` or `tint`. A layer is filled, or a line of the width `w`.
        let fill: String?, line: String?
        let w: Double?
        let d: String
    }

    struct Icon: Decodable, Sendable {
        let tone: String, layers: [Layer]
    }

    static let fileName = "settings.json"

    var tones: [String: [String]] = [:]
    var pages: [Words] = [], features: [Words] = []
    var icons: [String: Icon] = [:]

    static let shared: SettingsLook = VoiceLexicon.sharedResourceDirectories().lazy
        .compactMap { try? Data(contentsOf: $0.appendingPathComponent(fileName)) }
        .compactMap { try? JSONDecoder().decode(SettingsLook.self, from: $0) }
        .first ?? SettingsLook()

    /// From dark to light, and the ink for eyes and signs last.
    func colors(of tone: String) -> [Color] {
        (tones[tone] ?? []).map { hex in
            let value = UInt32(hex, radix: 16) ?? 0
            return Color(.sRGB, red: Double(value >> 16 & 255) / 255, green: Double(value >> 8 & 255) / 255, blue: Double(value & 255) / 255)
        }
    }

    /// Reads M, L, H, V, C, Q and Z with spaces between everything. Nil for anything else.
    static func path(_ words: String, scale: CGFloat) -> Path? {
        var rest = words.split(separator: " ")[...]
        var path = Path(), at = CGPoint.zero
        func number() -> CGFloat? { rest.popFirst().flatMap { Double($0) }.map { CGFloat($0) * scale } }
        func point() -> CGPoint? {
            guard let x = number(), let y = number() else { return nil }
            return CGPoint(x: x, y: y)
        }
        while let step = rest.popFirst() {
            switch step {
            case "M":
                guard let to = point() else { return nil }
                at = to
                path.move(to: to)
            case "L":
                guard let to = point() else { return nil }
                at = to
                path.addLine(to: to)
            case "H":
                guard let x = number() else { return nil }
                at.x = x
                path.addLine(to: at)
            case "V":
                guard let y = number() else { return nil }
                at.y = y
                path.addLine(to: at)
            case "C":
                guard let first = point(), let second = point(), let to = point() else { return nil }
                at = to
                path.addCurve(to: to, control1: first, control2: second)
            case "Q":
                guard let bend = point(), let to = point() else { return nil }
                at = to
                path.addQuadCurve(to: to, control: bend)
            case "Z": path.closeSubpath()
            default: return nil
            }
        }
        return path
    }
}

/// One of Benson's own icons, on its rounded tile.
struct SettingsIcon: View {
    let id: String
    var size: CGFloat = 22
    /// The sign takes this much of the tile.
    private static let share = 0.76

    var body: some View {
        Canvas { canvas, area in draw(canvas, area.width / 24) }
            .frame(width: size, height: size)
            .clipShape(RoundedRectangle(cornerRadius: size * 0.27, style: .continuous))
            .accessibilityHidden(true)
    }

    private func draw(_ canvas: GraphicsContext, _ unit: CGFloat) {
        let look = SettingsLook.shared
        guard let icon = look.icons[id] else { return }
        let tones = look.colors(of: icon.tone)
        guard tones.count == 5 else { return }
        canvas.fill(Path(CGRect(x: 0, y: 0, width: 24 * unit, height: 24 * unit)), with: .color(tones[0]))
        for (radius, color) in [(21.25, tones[1]), (14.6, tones[2]), (8.45, tones[3].opacity(0.55))] {
            canvas.fill(Path(ellipseIn: CGRect(x: 7.4 * unit, y: 7.4 * unit, width: 0, height: 0).insetBy(dx: -radius * unit, dy: -radius * unit)), with: .color(color))
        }
        var sign = canvas
        let edge = 12 * (1 - Self.share) * unit
        sign.translateBy(x: edge, y: edge)
        for layer in icon.layers {
            guard let path = SettingsLook.path(layer.d, scale: unit * Self.share) else { continue }
            let color: Color = switch layer.fill ?? layer.line {
            case "ink": tones[4]
            case "tone": tones[1]
            case "tint": tones[3]
            default: .white
            }
            if layer.fill != nil {
                sign.fill(path, with: .color(color))
            } else {
                sign.stroke(path, with: .color(color), style: StrokeStyle(lineWidth: (layer.w ?? 1.5) * unit * Self.share, lineCap: .round, lineJoin: .round))
            }
        }
    }
}
