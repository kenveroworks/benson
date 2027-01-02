import Foundation

/// Something to do that came up. `who` is nil when it is the user's own.
struct NoteTask: Equatable, Sendable {
    var text: String
    var who: String?

    var inWords: String { who.map { "\($0): \(text)" } ?? text }
}

/// What the model made of the notes, and what the card shows: a short summary, what to do, and what is still open.
struct NoteSummary: Equatable, Sendable {
    var title: String
    var summary: String
    var plan: [NoteTask]
    var questions: [String]

    /// Nil when the answer is no summary. The notes are shown as they are then: nothing said is lost.
    static func read(_ answer: String) -> NoteSummary? {
        guard let from = answer.firstIndex(of: "{"), let to = answer.lastIndex(of: "}"), from < to,
              let all = try? JSONSerialization.jsonObject(with: Data(answer[from...to].utf8), options: .json5Allowed) as? [String: Any] else { return nil }
        func text(_ value: Any?) -> String { (value as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? "" }
        func texts(_ value: Any?) -> [String] { (value as? [Any] ?? []).map(text).filter { !$0.isEmpty } }
        let others = (all["others"] as? [Any] ?? []).compactMap { $0 as? [String: Any] }.map { NoteTask(text: text($0["task"]), who: name(text($0["who"]))) }
        let plan = texts(all["mine"]).map { NoteTask(text: $0) } + others.filter { !$0.text.isEmpty }
        let title = text(all["title"]), summary = text(all["summary"]), questions = texts(all["open"])
        guard !summary.isEmpty || !plan.isEmpty || !questions.isEmpty else { return nil }
        return NoteSummary(title: title.isEmpty ? "Notes" : title, summary: summary, plan: plan, questions: questions)
    }

    /// The model writes "the other person" where the notes have no name.
    private static func name(_ who: String) -> String {
        ["", "others", "other", "the others", "the other person", "other person", "the other speaker", "the caller"].contains(who.lowercased())
            ? NoteBook.others : who.prefix(1).uppercased() + who.dropFirst()
    }

    /// For Copy and Save.
    func inWords(notes: String? = nil) -> String {
        var text = "# \(title)\n"
        if !summary.isEmpty { text += "\n\(summary)\n" }
        if !plan.isEmpty { text += "\n## To do\n\n" + plan.map { "- \($0.inWords)\n" }.joined() }
        if !questions.isEmpty { text += "\n## Still open\n\n" + questions.map { "- \($0)\n" }.joined() }
        if let notes, !notes.isEmpty { text += "\n## What was said\n\n\(notes.replacingOccurrences(of: "\n", with: "\n\n"))\n" }
        return text
    }
}
