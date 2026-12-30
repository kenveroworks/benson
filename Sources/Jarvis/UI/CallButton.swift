import SwiftUI

/// Talking to Benson is like a call: a green phone while it hears the user, a white one while it does not, and a crossed-out
/// microphone while it is muted. Under the pointer it shows what a click does.
struct CallButton: View {
    enum Line: CaseIterable, Equatable {
        /// It waits for its name, or listening is off.
        case off
        /// It hears what is said, without the name.
        case open
        case muted

        /// While something plays, the name is needed again.
        static func now(isOpenMic: Bool, isMuted: Bool, isHeldForMedia: Bool) -> Line {
            isMuted ? .muted : isOpenMic && !isHeldForMedia ? .open : .off
        }
    }

    struct Look: Equatable {
        let symbol: String, fill: Color, ink: Color
    }

    static let green = Color(red: 0.19, green: 0.82, blue: 0.35), red = Color(red: 1.0, green: 0.27, blue: 0.23)

    static func look(_ line: Line, isPointedAt: Bool) -> Look {
        switch line {
        case .off:
            isPointedAt ? Look(symbol: "phone.fill", fill: green, ink: .white)
                : Look(symbol: "phone.fill", fill: Color.white.opacity(0.94), ink: Color(red: 0.08, green: 0.09, blue: 0.12))
        case .open:
            isPointedAt ? Look(symbol: "phone.down.fill", fill: red, ink: .white) : Look(symbol: "phone.fill", fill: green, ink: .white)
        case .muted:
            Look(symbol: "mic.slash.fill", fill: Color.white.opacity(isPointedAt ? 0.38 : 0.24), ink: .white)
        }
    }

    static func help(_ line: Line) -> String {
        switch line {
        case .off: "Talk to \(AssistantName.current)"
        case .open: "Hang up"
        case .muted: "Muted. Click to turn the microphone on"
        }
    }

    /// Every round button at that end of the bar, nearly as large as the face at the other end.
    static let side: CGFloat = 28

    let line: Line
    /// The microphone is not open yet.
    var isRinging = false
    let onTap: () -> Void

    @State private var isPointedAt = false
    @Environment(\.accessibilityReduceMotion) private var isStill

    var body: some View {
        Button(action: onTap) {
            Self.face(Self.look(line, isPointedAt: isPointedAt))
                .opacity(isRinging ? 0.55 : 1)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isPointedAt = $0 }
        .animation(isStill ? nil : .easeOut(duration: 0.15), value: isPointedAt)
        .animation(isStill ? nil : .easeOut(duration: 0.2), value: line)
        .help(Self.help(line))
        .accessibilityLabel(Self.help(line))
    }

    static func face(_ look: Look) -> some View {
        let size: CGFloat = switch look.symbol {
        case "phone.fill": 14.5
        case "phone.down.fill": 12.5
        case "xmark": 11.5
        default: 13
        }
        // Most of a handset lies below and left of its middle, so in the middle it looks as if it had slipped.
        let up = look.symbol == "phone.fill" ? size * 0.045 : 0
        return Image(systemName: look.symbol)
            .font(.system(size: size, weight: look.symbol == "xmark" ? .bold : .semibold))
            .foregroundStyle(look.ink)
            .offset(x: up, y: -up)
            .frame(width: side, height: side)
            .background(look.fill, in: Circle())
    }

    /// The ✕ that ends watching or puts an error away.
    static let cross = Look(symbol: "xmark", fill: Color.white.opacity(0.16), ink: Color.white.opacity(0.86))
}
