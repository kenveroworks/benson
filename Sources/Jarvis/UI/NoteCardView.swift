import SwiftUI

/// What came of the notes: a short summary, what is to be done and what is still open, with Copy and Save.
struct NoteCardView: View {
    enum Action { case copy, save, showInFinder, close, always }

    static let width: CGFloat = 380
    /// Longer notes scroll.
    static let tallest: CGFloat = 420
    private static let side: CGFloat = 16

    let card: NoteCard
    /// How tall the notes are, as `partsHeight` measured them.
    var height: CGFloat = NoteCardView.tallest
    /// Notes of a call that were taken only this once.
    var offersAlways = false
    var act: (Action) -> Void = { _ in }

    @State private var isCopied = false
    @State private var isAlways = false

    @MainActor static func partsHeight(_ card: NoteCard) -> CGFloat {
        ceil(NSHostingView(rootView: Parts(card: card).frame(width: width - 2 * side)).fittingSize.height)
    }

    @MainActor static func fullHeight(_ view: NoteCardView) -> CGFloat { ceil(NSHostingView(rootView: view).fittingSize.height) }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            ScrollView { Parts(card: card).frame(width: Self.width - 2 * Self.side, alignment: .leading) }
                .scrollBounceBehavior(.basedOnSize)
                .frame(height: height)
            Text(card.foot)
                .font(.system(size: 11.5))
                .foregroundStyle(.white.opacity(0.55))
                .fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 6) {
                if offersAlways || isAlways {
                    Button(isAlways ? CallOffer.isAlways : CallOffer.always) {
                        isAlways = true
                        act(.always)
                    }
                    .buttonStyle(ConfirmCardButton(fill: ConfirmCard.quiet, isSmall: true))
                    .disabled(isAlways)
                }
                Spacer(minLength: 0)
                Button(isCopied ? "Copied" : "Copy") {
                    act(.copy)
                    isCopied = true
                }
                .buttonStyle(ConfirmCardButton(fill: ConfirmCard.quiet, isSmall: true))
                Button(card.savedAs == nil ? "Save" : "Show in Finder") { act(card.savedAs == nil ? .save : .showInFinder) }
                    .buttonStyle(ConfirmCardButton(fill: ConfirmCard.blue, isSmall: true))
                Button("Close") { act(.close) }
                    .buttonStyle(ConfirmCardButton(fill: ConfirmCard.quiet, isSmall: true))
            }
        }
        .modifier(NoteSurface())
        .task(id: isCopied) {
            guard isCopied else { return }
            try? await Task.sleep(for: .seconds(1.8))
            if !Task.isCancelled { isCopied = false }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Notes")
    }

    /// The black card under the bar.
    struct NoteSurface: ViewModifier {
        func body(content: Content) -> some View {
            let outline = RoundedRectangle(cornerRadius: 17, style: .continuous)
            content
                .padding(.horizontal, NoteCardView.side)
                .padding(.vertical, 14)
                .frame(width: NoteCardView.width)
                .background(.black, in: outline)
                .overlay { outline.strokeBorder(.white.opacity(0.12), lineWidth: 0.85).allowsHitTesting(false) }
        }
    }

    private struct Parts: View {
        let card: NoteCard

        var body: some View {
            VStack(alignment: .leading, spacing: 6) {
                ForEach(Array(card.parts.enumerated()), id: \.offset) { _, part in
                    if part.kind == .point {
                        // Its second line stands under the first, not under the dot.
                        HStack(alignment: .firstTextBaseline, spacing: 0) {
                            Text("\u{2022}").frame(width: 14, alignment: .leading).accessibilityHidden(true)
                            words(part)
                        }
                        .font(.system(size: 13.2))
                    } else {
                        words(part)
                    }
                }
            }
            .foregroundStyle(.white.opacity(0.92))
        }

        private func words(_ part: NotePart) -> some View {
            let (size, weight): (CGFloat, Font.Weight) = switch part.kind {
            case .title: (15, .semibold)
            case .head: (12, .medium)
            case .text, .point: (13.2, .regular)
            }
            return Text(part.text)
                .font(.system(size: size, weight: weight))
                .foregroundStyle(.white.opacity(part.kind == .head ? 0.55 : 0.92))
                .lineSpacing(3)
                .textSelection(.enabled)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.top, part.kind == .head ? 6 : 0)
        }
    }
}
