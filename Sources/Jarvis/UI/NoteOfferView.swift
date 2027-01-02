import SwiftUI

/// In a call: whether Benson should take notes of it. Only ever a card, because the others would hear a question.
struct NoteOfferView: View {
    var answer: (OfferAnswer) -> Void = { _ in }

    var body: some View {
        OfferCard(question: CallOffer.question, detail: CallOffer.detail, name: "Notes") {
            offerButton(CallOffer.never) { answer(.neverAgain) }
            Spacer(minLength: 0)
            offerButton(CallOffer.notNow) { answer(.notNow) }
            offerButton(CallOffer.yes, isMain: true) { answer(.takeNotes) }
        }
    }
}

/// Whether Benson should learn the Mac's own language (`LanguageOffer`).
struct LanguageOfferView: View {
    var language = ""
    var answer: (Bool) -> Void = { _ in }

    var body: some View {
        OfferCard(question: LanguageOffer.question(language), detail: LanguageOffer.detail(language), name: "Language") {
            Spacer(minLength: 0)
            offerButton(LanguageOffer.no) { answer(false) }
            offerButton(LanguageOffer.yes, isMain: true) { answer(true) }
        }
    }
}

private struct OfferCard<Buttons: View>: View {
    let question: String, detail: String, name: String
    @ViewBuilder var buttons: Buttons

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            VStack(alignment: .leading, spacing: 6) {
                Text(question)
                    .font(.system(size: 15, weight: .semibold))
                    .foregroundStyle(.white.opacity(0.92))
                Text(detail)
                    .font(.system(size: 12))
                    .foregroundStyle(.white.opacity(0.55))
                    .lineSpacing(2)
            }
            .fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 6) { buttons }
        }
        .modifier(NoteCardView.NoteSurface())
        .accessibilityElement(children: .contain)
        .accessibilityLabel(name)
    }
}

@MainActor private func offerButton(_ label: String, isMain: Bool = false, does: @escaping () -> Void) -> some View {
    Button(label, action: does).buttonStyle(ConfirmCardButton(fill: isMain ? ConfirmCard.blue : ConfirmCard.quiet, isSmall: true))
}
