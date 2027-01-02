import AppKit
import SwiftUI

// The small pictures in Settings. Each shows what its setting does, and follows it.

/// The bar at the top of the screen, as it looks with what is switched on.
struct BarPicture: View {
    let showsBar: Bool, showsTips: Bool

    private static let barWidth: CGFloat = 244
    /// Only on a Mac that has one.
    private let hasNotch = NSScreen.screens.contains { $0.safeAreaInsets.top > 0 }

    var body: some View {
        VStack(spacing: 0) {
            UnevenRoundedRectangle(bottomLeadingRadius: 9, bottomTrailingRadius: 9, style: .continuous)
                .fill(.black)
                .frame(width: 140, height: 20)
                .opacity(hasNotch ? 1 : 0)
            HStack(spacing: 10) {
                BensonMark(size: 26)
                Text("Ask \(AssistantName.current)\u{2026}").font(.system(size: 14.5, weight: .semibold)).foregroundStyle(.white.opacity(0.62)).lineLimit(1)
                Spacer(minLength: 0)
                Image(systemName: "phone.fill")
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(.black)
                    .frame(width: 27, height: 27)
                    .background(Circle().fill(.white.opacity(0.94)))
            }
            .padding(.horizontal, 8)
            .frame(width: Self.barWidth, height: 42)
            .background(Capsule().fill(.black).shadow(color: .black.opacity(0.28), radius: 11, y: 6))
            .padding(.top, hasNotch ? 12 : 0)
            .opacity(showsBar ? 1 : 0)
            TipLine(text: "Say \u{201C}show desktop\u{201D}.", width: Self.barWidth - 24)
                .padding(.top, 7)
                .opacity(showsTips ? 1 : 0)
        }
        .frame(maxWidth: .infinity)
        .frame(height: 136, alignment: .top)
        .background(LinearGradient(colors: [Color(red: 0.56, green: 0.82, blue: 1), Color(red: 0.23, green: 0.53, blue: 0.93), Color(red: 0.16, green: 0.37, blue: 0.82)],
                                   startPoint: .topLeading, endPoint: .bottomTrailing))
        .animation(.snappy(duration: 0.2), value: showsBar)
        .animation(.snappy(duration: 0.2), value: showsTips)
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }
}

/// The question Benson asks before something risky.
struct QuestionPicture: View {
    var body: some View {
        VStack(alignment: .leading, spacing: 3) {
            Text("Send this message?").font(.system(size: 11.5, weight: .semibold)).foregroundStyle(.white)
            Text("\u{201C}Running 10 minutes late\u{201D}").font(.system(size: 11)).foregroundStyle(.white.opacity(0.62))
            HStack(spacing: 6) {
                answer("Deny", Color.white.opacity(0.18))
                answer("Send", .accentColor)
            }
            .padding(.top, 5)
        }
        .lineLimit(1)
        .padding(11)
        .frame(width: 174)
        .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(Color(white: 0.06)))
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }

    private func answer(_ word: String, _ color: Color) -> some View {
        Text(word)
            .font(.system(size: 11, weight: .semibold))
            .foregroundStyle(.white)
            .frame(maxWidth: .infinity)
            .padding(.vertical, 4)
            .background(RoundedRectangle(cornerRadius: 7, style: .continuous).fill(color))
    }
}

/// One step of talking with Benson: what happens, a picture of it, and the choice.
struct TalkStep<Picture: View, Choice: View>: View {
    let number: Int
    let step: String, title: String, detail: String
    var detailTint: Color?
    let entry: SettingsSearchEntry
    @ViewBuilder var picture: () -> Picture
    @ViewBuilder var choice: () -> Choice

    var body: some View {
        VStack(alignment: .leading, spacing: 9) {
            Text("\(number). \(step)").font(.system(size: 11.5, weight: .semibold)).foregroundStyle(SettingsPicture.coral)
            HStack(spacing: 9) { picture() }
                .frame(maxWidth: .infinity)
                .frame(height: 88)
                .background(RoundedRectangle(cornerRadius: 9, style: .continuous).fill(SettingsPicture.coral.opacity(0.07)))
                .accessibilityHidden(true)
            CardWords(title: title, detail: detail, detailTint: detailTint)
            Spacer(minLength: 0)
            choice().frame(maxWidth: .infinity, alignment: .leading)
        }
        .settingsCard(entry)
    }
}

enum SettingsPicture {
    static let coral = Color(red: 0.88, green: 0.32, blue: 0.24)
}

/// Something that is said.
struct SpeechBubble: View {
    let text: String
    var symbol: String?
    /// By the user, and not by Benson.
    var isMine = false

    var body: some View {
        HStack(spacing: 6) {
            Text(text).lineLimit(1).truncationMode(.tail)
            if let symbol { Image(systemName: symbol).font(.system(size: 11, weight: .semibold)).foregroundStyle(.secondary) }
        }
        .font(.system(size: 13.5, weight: .semibold))
        .foregroundStyle(isMine ? .white : .primary)
        .padding(.horizontal, 13)
        .padding(.vertical, 7)
        .background {
            let shape = UnevenRoundedRectangle(topLeadingRadius: 14, bottomLeadingRadius: isMine ? 14 : 4, bottomTrailingRadius: isMine ? 4 : 14, topTrailingRadius: 14, style: .continuous)
            if isMine {
                shape.fill(SettingsPicture.coral)
            } else {
                shape.fill(Color(nsColor: .controlBackgroundColor))
                shape.strokeBorder(Color.primary.opacity(0.12), lineWidth: 0.8)
            }
        }
    }
}

/// A clock with as much of an hour filled as Benson keeps listening.
struct MinutesRing: View {
    let minutes: Int

    var body: some View {
        ZStack {
            Circle().stroke(Color.primary.opacity(0.09), lineWidth: 7)
            Circle()
                // The choices go from 1 to 60: by the root a minute is still seen.
                .trim(from: 0, to: min(1, max(0.06, sqrt(Double(minutes) / 60))))
                .stroke(SettingsPicture.coral, style: StrokeStyle(lineWidth: 7, lineCap: .round))
                .rotationEffect(.degrees(-90))
            Text(minutes >= 60 ? "\(minutes / 60)h" : "\(minutes)m").font(.system(size: 15, weight: .semibold))
        }
        .frame(width: 54, height: 54)
        .animation(.snappy(duration: 0.25), value: minutes)
    }
}

/// How loud it is now, while Benson listens. It opens no microphone itself.
struct MicrophoneBars: View {
    let isListening: Bool
    @ObservedObject private var meter = VoiceMeterState.shared
    private static let shape: [CGFloat] = [0.3, 0.5, 0.8, 0.6, 1, 0.7, 0.95, 0.6, 0.4, 0.55, 0.75, 0.45, 0.3]

    var body: some View {
        let level = CGFloat(isListening ? meter.level : 0)
        HStack(spacing: 2.5) {
            ForEach(Array(Self.shape.enumerated()), id: \.offset) { _, share in
                Capsule()
                    .fill(isListening ? AnyShapeStyle(Color.green) : AnyShapeStyle(Color.primary.opacity(0.18)))
                    .frame(width: 3.2, height: 6 + 20 * share * (isListening ? 0.25 + 0.75 * level : 0.4))
            }
        }
        .frame(height: 28)
        .animation(.linear(duration: 0.08), value: level)
        .accessibilityHidden(true)
    }
}

/// An app or a website Benson never looks at: its own icon when it is on this Mac, else its first letter.
struct HiddenThing: View {
    let name: String
    let onRemove: () -> Void
    @State private var icon: NSImage?
    @State private var isPointedAt = false

    private var isSite: Bool { SensitiveSites.siteHost(fromEntry: name) != nil }

    var body: some View {
        VStack(spacing: 5) {
            Group {
                if let icon {
                    Image(nsImage: icon).resizable()
                } else {
                    RoundedRectangle(cornerRadius: 9, style: .continuous)
                        .fill(Color(red: 0.32, green: 0.38, blue: 0.5))
                        .overlay {
                            if isSite {
                                Image(systemName: "globe").font(.system(size: 17, weight: .medium)).foregroundStyle(.white)
                            } else {
                                Text(name.prefix(1).uppercased()).font(.system(size: 16, weight: .bold)).foregroundStyle(.white)
                            }
                        }
                        .padding(2)
                }
            }
            .frame(width: 38, height: 38)
            .overlay(alignment: .topTrailing) {
                Button(action: onRemove) {
                    Image(systemName: "xmark.circle.fill")
                        .symbolRenderingMode(.palette)
                        .foregroundStyle(.white, Color(white: 0.35))
                        .font(.system(size: 15))
                }
                .buttonStyle(.plain)
                .offset(x: 5, y: -5)
                .opacity(isPointedAt ? 1 : 0)
                .help("Stop hiding \(name)")
                .accessibilityHidden(true)
            }
            Text(name).font(.system(size: 11.5)).lineLimit(2).multilineTextAlignment(.center).truncationMode(.middle).frame(width: 78)
        }
        .contentShape(Rectangle())
        .onHover { isPointedAt = $0 }
        .contextMenu { Button("Stop hiding \(name)", action: onRemove) }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(name)
        .accessibilityAction(named: "Stop hiding \(name)", onRemove)
        .task(id: name) { icon = await Self.icon(of: name) }
    }

    private static func icon(of name: String) async -> NSImage? {
        let path = await Task.detached(priority: .utility) { () -> String? in
            let folders = ["/Applications", "/System/Applications", NSHomeDirectory() + "/Applications"].map { URL(fileURLWithPath: $0, isDirectory: true) }
            return NameCatalog.appURLs(in: folders).first { $0.deletingPathExtension().lastPathComponent.caseInsensitiveCompare(name) == .orderedSame }?.path
        }.value
        return path.map { NSWorkspace.shared.icon(forFile: $0) }
    }
}
