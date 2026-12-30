import SwiftUI

/// What is new, or that a new version is out, in the look of Benson's other cards (`UpdateCard`).
struct UpdateCardView: View {
    nonisolated static let width: CGFloat = ConfirmCard.width

    let card: UpdateCard
    var onAnswer: (_ yes: Bool) -> Void = { _ in }
    var onLink: () -> Void = {}

    private static let shape = RoundedRectangle(cornerRadius: 26, style: .continuous)

    /// How tall the card is for its text.
    @MainActor static func height(_ card: UpdateCard) -> CGFloat {
        ceil(NSHostingView(rootView: UpdateCardView(card: card)).fittingSize.height)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 10) {
                BensonMark(size: 22)
                    .accessibilityHidden(true)
                Text(card.title)
                    .font(.system(size: 17, weight: .semibold))
                    .foregroundStyle(.white)
                    .lineLimit(2)
                    .fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 0)
                if card.kind == .updating { ProgressView().controlSize(.small) }
            }
            if !card.message.isEmpty {
                Text(card.message)
                    .font(.system(size: 13))
                    .foregroundStyle(.white.opacity(0.68))
                    .lineSpacing(1.5)
                    .lineLimit(8)
                    .fixedSize(horizontal: false, vertical: true)
                    .padding(.top, 8)
            }
            if !card.lines.isEmpty { news.padding(.top, 14) }
            if let yes = card.yes {
                HStack(spacing: 8) {
                    if let no = card.no {
                        Button(no) { onAnswer(false) }.buttonStyle(ConfirmCardButton(fill: ConfirmCard.quiet))
                    }
                    Button(yes) { onAnswer(true) }.buttonStyle(ConfirmCardButton(fill: ConfirmCard.blue))
                }
                .padding(.top, 18)
            }
            if card.kind == .isHere || card.kind == .isOut {
                Button("Everything new in \(card.notes.shortVersion)", action: onLink)
                    .buttonStyle(.plain)
                    .font(.system(size: 12))
                    .foregroundStyle(.white.opacity(0.55))
                    .frame(maxWidth: .infinity)
                    .padding(.top, 13)
            }
        }
        .padding(20)
        .frame(width: Self.width)
        .background(Self.shape.fill(.black).overlay(Self.shape.strokeBorder(.white.opacity(0.13), lineWidth: 1)))
        .clipShape(Self.shape)
        .accessibilityElement(children: .contain)
        .accessibilityLabel(card.title)
    }

    private var news: some View {
        VStack(alignment: .leading, spacing: 8) {
            ForEach(card.lines, id: \.self) { line in
                HStack(alignment: .firstTextBaseline, spacing: 10) {
                    Circle().fill(ConfirmCard.blue).frame(width: 5, height: 5).alignmentGuide(.firstTextBaseline) { $0[.bottom] + 2.5 }
                    Text(line)
                        .font(.system(size: 13.5))
                        .foregroundStyle(.white.opacity(0.86))
                        .lineSpacing(1.5)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
        }
    }
}
