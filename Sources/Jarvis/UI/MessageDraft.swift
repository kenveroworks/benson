import Foundation

/// The message on the card while the user changes it there. As long as it is open, every yes, from wherever it comes, is
/// about these words: what was typed before can never go by mistake.
@MainActor
final class MessageDraft: ObservableObject {
    static let shared = MessageDraft()

    /// nil: it is not being changed.
    @Published var words: String?

    var isOpen: Bool { words != nil }

    /// Line breaks and spaces are often drawn anew by the field they are typed into. All of their line breaks gone is another
    /// message, though.
    nonisolated static func isSame(_ written: String, _ typed: String) -> Bool {
        func flat(_ text: String) -> [Substring] { text.split(whereSeparator: \.isWhitespace) }
        func hasLines(_ text: String) -> Bool { text.trimmingCharacters(in: .whitespacesAndNewlines).contains(where: \.isNewline) }
        return flat(written) == flat(typed) && (!hasLines(written) || hasLines(typed))
    }
}
