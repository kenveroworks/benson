import Foundation

/// What the user tells Benson while it takes notes. Everything else they say then is part of the notes.
enum NoteOrder: String, Sendable { case done, drop }

/// Understands "ramble mode" and "take notes while I talk", and what ends them.
///
/// An order has nothing left over: "ramble mode off" ends it, "I should turn the heating off" is a note. Whoever
/// thinks aloud says "I'm done" about many things, so that one counts only with Benson's name.
enum NoteOrders {
    /// The kinds of `remember` that are about notes: to begin them, and what becomes of the card.
    static let ramble = "ramble", card = "notes"

    static func isKind(_ kind: String?) -> Bool { [ramble, card].contains(kind?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()) }

    private static let small: Set<String> = [
        "hey", "hi", "ok", "okay", "so", "and", "now", "then", "please", "can", "could", "would", "will", "you", "i", "i'm", "im", "i'd", "i'll", "want", "need", "like", "to", "let",
        "let's", "lets", "me", "my", "the", "a", "an", "just", "for", "some", "bit", "while", "minute", "moment", "second", "sec", "thanks", "thank", "that's", "thats", "that", "it", "this",
        "here", "well", "right", "alright", "yes", "yeah", "gonna", "going", "with", "of", "am", "we", "we're", "all", "everything", "benson"
    ]
    private static let begins: Set<String> = [
        "ramble", "rambling", "mode", "on", "start", "turn", "switch", "begin", "enter", "go", "into", "in", "activate", "enable", "take", "taking",
        "notes", "as", "talk", "talking", "speak", "speaking", "think", "thinking", "out", "loud", "aloud", "listen"
    ]
    private static let ends: Set<String> = ["done", "finished", "finish", "stop", "end", "off", "enough", "exit", "quit", "leave"]
    private static let drops: Set<String> = ["cancel", "discard", "forget", "delete", "throw"]
    private static let closes = ends.union(drops).union(["ramble", "rambling", "mode", "take", "taking", "notes", "turn", "switch", "away"])
    private static let hints: Set<String> = [
        "ramble", "rambling", "notes", "aloud", "loud", "listen", "brainstorm", "brainstorming", "think", "thinking", "thoughts", "dump", "vent", "talk", "talking", "dictate", "meeting", "call"
    ]
    private static let own: Set<String> = ["me", "i", "i'm", "im", "i'll", "i'd", "my", "we", "we're", "our", "this"]

    /// The words clearly ask Benson to listen and take notes from now on.
    static func starts(_ said: String, wakeWord: String = "benson") -> Bool {
        let words = words(said, wakeWord).all
        guard (1...14).contains(words.count), words.allSatisfy({ small.contains($0) || begins.contains($0) }) else { return false }
        return words.contains { $0 == "ramble" || $0 == "rambling" } || takesNotes(words)
    }

    /// The words may ask for it in another way ("I need to think this through out loud"). The model is told then how to start
    /// it; it knows better than any list.
    static func mayStart(_ said: String, wakeWord: String = "benson") -> Bool {
        let words = words(said, wakeWord).all
        return words.contains(where: hints.contains) && words.contains(where: own.contains)
    }

    /// What these words tell Benson while it takes notes, or nil when they belong in the notes.
    /// - Parameter isToBenson: It was said to Benson, whose name may be gone from the words by now.
    static func read(_ said: String, wakeWord: String = "benson", isToBenson: Bool = false) -> NoteOrder? {
        let (words, hasName) = words(said, wakeWord)
        guard (1...12).contains(words.count), words.allSatisfy({ small.contains($0) || closes.contains($0) }) else { return nil }
        let counts = hasName || isToBenson || words.contains { ["ramble", "rambling", "notes"].contains($0) }
        if counts, words.contains(where: drops.contains) { return .drop }
        if counts, words.contains(where: ends.contains) { return .done }
        // A plain "stop" stops whatever Benson does, here as everywhere.
        return words.filter { !["ok", "okay", "please", "now", "thanks"].contains($0) } == ["stop"] ? .done : nil
    }

    private static func takesNotes(_ words: [String]) -> Bool {
        guard let at = words.firstIndex(where: { $0 == "take" || $0 == "taking" }) else { return false }
        return words[(at + 1)...].drop { ["some", "a", "the"].contains($0) }.first == "notes"
    }

    private static func words(_ said: String, _ wakeWord: String) -> (all: [String], hasName: Bool) {
        let after = WakeAndSTTManager.stripLeadingWakeWord(in: said, wakeWord: wakeWord)
        let words = DesktopCommand.split((after ?? said).replacingOccurrences(of: "\u{2019}", with: "'"))
        return (words, after != nil || words.contains(wakeWord.lowercased()))
    }
}
