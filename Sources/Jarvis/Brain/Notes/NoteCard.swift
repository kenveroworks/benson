import Foundation

/// Benson is taking notes, or making the summary of them.
struct NoteSign: Equatable, Sendable {
    var isCall = false
    var isSummingUp = false

    /// What the bar says all the while. Mute is the pause of the notes.
    func text(isMuted: Bool) -> String { isSummingUp ? "Summing up" : isMuted ? "Muted, no notes" : "Taking notes" }
}

/// A line of the card.
struct NotePart: Equatable, Sendable {
    enum Kind: Sendable { case title, text, head, point }

    let kind: Kind
    let text: String

    init(_ kind: Kind, _ text: String) { (self.kind, self.text) = (kind, text) }
}

/// What came of the notes. Without a summary the card shows the notes themselves.
struct NoteCard: Equatable, Sendable {
    /// One that is not saved goes after this many hours.
    static let lastsHours = 4
    /// For so many seconds "that" can mean the card.
    static let isMeantSeconds = 1_800.0

    var summary: NoteSummary?
    /// What was said, line by line.
    var notes: String
    var isCall = false
    var madeAt = Date()
    /// How many of the user's own tasks went to the to-do list.
    var toDos = 0
    var savedAs: URL?
    /// Not a sound of the others came through, which is what a Mac does when it may not hear what it plays.
    var isDeaf = false

    var title: String { summary?.title ?? (isCall ? "Call notes" : "Notes") }

    private var lines: [NotePart] { notes.components(separatedBy: "\n").map { NotePart(.text, $0) } }

    /// What the card shows, the same on every system.
    var parts: [NotePart] {
        guard let summary else {
            return [NotePart(.title, title), NotePart(.head, "Your AI model gave no summary, so this is what was said:")] + lines
        }
        var parts = [NotePart(.title, title)]
        if !summary.summary.isEmpty { parts.append(NotePart(.text, summary.summary)) }
        if !summary.plan.isEmpty { parts.append(NotePart(.head, "To do")) }
        parts += summary.plan.map { NotePart(.point, $0.inWords) }
        if !summary.questions.isEmpty { parts.append(NotePart(.head, "Still open")) }
        return parts + summary.questions.map { NotePart(.point, $0) }
    }

    /// The same for a page on paper, with when it was and what was said.
    var page: [NotePart] {
        let when = NotePart(.head, Self.day("d MMMM yyyy, HH:mm", madeAt))
        guard summary != nil else { return [NotePart(.title, title), when] + lines }
        return [NotePart(.title, title), when] + parts.dropFirst() + [NotePart(.head, "What was said")] + lines
    }

    /// What becomes of it, small under the rest.
    var foot: String {
        let deaf = isDeaf ? "I couldn\u{2019}t hear the others. Allow \(AssistantName.current) in System Settings > Privacy & Security > Screen & System Audio Recording. " : ""
        let list = toDos == 0 ? "" : toDos == 1 ? "1 task is on your to-do list. " : "\(toDos) tasks are on your to-do list. "
        return deaf + list + (savedAs.map { "Saved as \u{201C}\($0.lastPathComponent)\u{201D}." } ?? "The notes are deleted in \(Self.lastsHours) hours unless you save them.")
    }

    /// For Copy.
    var words: String { summary?.inWords() ?? notes }

    /// For a file of text: what was said is in it too.
    var whole: String { summary?.inWords(notes: notes) ?? "# \(title)\n\n\(notes.replacingOccurrences(of: "\n", with: "\n\n"))\n" }

    static func day(_ format: String, _ date: Date) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = format
        return formatter.string(from: date)
    }
}
