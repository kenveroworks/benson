import Foundation

/// What was said for the running task. A watch or a plan begins one with words that nobody says at that moment, so those
/// allow nothing. What the user says while it runs is theirs.
struct TaskWords: Equatable {
    /// The command and what was added while it runs: "also open Notes" does not take back "remind me at five".
    private(set) var all: [String] = []
    /// nil when the user gave the command.
    private var plannedAt: Date?

    init() {}
    init(_ command: String, plannedAt: Date? = nil) { (all, self.plannedAt) = ([command], plannedAt) }

    mutating func add(_ words: String) { all.append(words) }

    var theirs: [String] { plannedAt == nil ? all : Array(all.dropFirst()) }
    var areNobodys: Bool { plannedAt != nil && theirs.isEmpty }
    /// What the user said before a watch or a plan began was about something else.
    func count(whatWasSaidAt at: Date) -> Bool { plannedAt.map { at > $0 } ?? true }
}
