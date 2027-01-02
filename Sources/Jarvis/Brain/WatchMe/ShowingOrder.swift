import Foundation

/// What the user tells Benson while they show it a task. Everything else they say then is a remark about the task.
enum ShowingOrder: Equatable, Sendable { case done, pause, goOn, again, drop }

/// Understands "watch me do this", and what ends or stops the watching.
///
/// No list of sentences: a request is somebody who watches and somebody who does it, and an order while Benson watches is one
/// word that says it with nothing left over. "I'm done" ends it, "I'm done with Anna's mail, now Tom's" is a remark.
enum ShowingOrders {
    // MARK: - Starting

    private static let leadIn: Set<String> = [
        "hey", "hi", "ok", "okay", "so", "now", "well", "right", "alright", "please", "can", "could", "would", "will", "you", "just",
        "i", "want", "need", "to", "like", "i'd", "id", "and", "then", "go", "ahead", "first", "here", "let's", "lets", "yes", "yeah",
        "no", "actually"
    ]
    private static let lookVerbs: Set<String> = [
        "watch", "observe", "see", "look", "learn", "study"
    ]
    private static let showVerbs: Set<String> = [
        "show", "teach", "demonstrate"
    ]
    /// After "watch me": a film or a song goes on like this, a task does not.
    private static let noTask: Set<String> = [
        "by", "on", "in", "from", "movie", "song", "video", "trailer", "episode"
    ]
    private static let taskWords: Set<String> = [
        "task", "skill", "routine", "workflow", "process", "steps", "job", "thing", "one", "way"
    ]

    /// The words clearly ask Benson to watch the user do something.
    static func starts(_ said: String, wakeWord: String = "benson") -> Bool {
        let words = split(said, wakeWord)
        // "Let me show you", "I'll teach you how I do my invoices": who shows comes before the verb.
        for i in words.indices.dropLast().prefix(9) where showVerbs.contains(words[i]) && words[i + 1] == "you" {
            let before = Set(words.prefix(i))
            guard !before.isDisjoint(with: ["me", "i", "i'll", "ill", "i'm", "im", "i'd", "id", "gonna"]),
                  before.isDisjoint(with: ["don't", "dont", "not", "never", "did", "didn't", "didnt", "already", "if"]) else { return false }
            let rest = Array(words.dropFirst(i + 2))
            return rest.isEmpty || isHow(rest) || isThisTask(rest)
        }
        var at = 0
        while at < words.count - 1, leadIn.contains(words[at]) { at += 1 }
        guard at < words.count, lookVerbs.contains(words[at]) else { return false }
        let after = Array(words.dropFirst(at + 1))
        if words[at] == "learn" {
            if after == ["this"] || after == ["this", "from", "me"] || after.starts(with: ["from", "me"]) || after.starts(with: ["by", "watching"]) { return true }
            if after.count == 2, after[0] == "this", taskWords.contains(after[1]) { return true }
        }
        if isHow(after) { return true }
        return ["watch", "observe"].contains(words[at]) && after.first == "me" && !(after.count > 1 && noTask.contains(after[1]))
    }

    /// "how I do my invoices", "what I do now".
    private static func isHow(_ rest: [String]) -> Bool {
        if rest.first == "how" { return rest.prefix(6).contains { ["i", "i'm", "im", "to", "it's", "its", "this"].contains($0) } }
        return rest.first == "what" && rest.count > 1 && ["i", "i'm", "im"].contains(rest[1])
    }

    private static func isThisTask(_ rest: [String]) -> Bool {
        guard let first = rest.first, let last = rest.last else { return false }
        if ["this", "it"].contains(first), rest.count == 1 || rest.count == 2 && ["once", "now", "first"].contains(last) { return true }
        return rest.count <= 8 && ["a", "my", "the", "this"].contains(first) && taskWords.contains(last) && last != "thing" && last != "way"
    }

    /// The words may ask for it in another way ("remember what I'm about to do"). The model is told then how to start it; it knows
    /// better than any list.
    static func mayStart(_ said: String, wakeWord: String = "benson") -> Bool {
        let words = Set(split(said, wakeWord))
        return !words.isDisjoint(with: [
            "watch", "watching", "observe", "learn", "show", "teach", "demonstrate", "record", "remember", "memorize", "memorise", "copy", "follow",
            "imitate", "repeat", "note"
        ]) && !words.isDisjoint(with: ["me", "i", "i'm", "im", "i'll", "my", "myself"])
    }

    // MARK: - While it watches

    private static let small: Set<String> = [
        "ok", "okay", "so", "and", "now", "then", "i", "i'm", "im", "am", "we", "we're", "that", "that's", "thats", "was", "is", "it",
        "it's", "its", "this", "all", "right", "alright", "well", "yeah", "yes", "yep", "there", "you", "go", "can", "could",
        "please", "the", "a", "just", "for", "with", "me", "my", "here", "think", "great", "good", "cool", "perfect", "thanks",
        "thank", "watching", "recording", "showing", "noting", "learning", "task", "skill", "benson", "of", "at", "to", "be",
        "should", "about", "wraps", "up", "again", "on", "moment", "second", "sec", "minute", "bit", "one", "while", "quick",
        "quickly", "have", "i've", "ive", "we've", "everything", "let's", "lets", "don't", "dont", "no", "not"
    ]
    private static let ends: Set<String> = [
        "done", "finished", "finish", "stop", "end", "complete", "completed", "enough", "finito"
    ]

    /// What these words tell Benson while it watches, or nil when they are a remark about the task.
    static func read(_ said: String, wakeWord: String = "benson") -> ShowingOrder? {
        let words = split(said, wakeWord)
        guard (1...12).contains(words.count) else { return nil }
        func only(_ core: String...) -> Bool { words.allSatisfy { small.contains($0) || core.contains($0) } }
        func has(_ word: String) -> Bool { words.contains(word) }
        let flat = " \(words.joined(separator: " ")) "
        func says(_ phrase: String) -> Bool { flat.contains(" \(phrase) ") }

        let isDropped = (has("cancel") && only("cancel")) || (says("never mind") && only("never", "mind")) || (has("nevermind") && only("nevermind"))
            || (has("forget") && words.count <= 6 && only("forget")) || (has("discard") && only("discard"))
            || ((says("throw it away") || says("throw that away")) && only("throw", "away"))
        if isDropped { return .drop }
        if has("start") || has("begin"), has("over") || has("again") || has("fresh"), only("start", "begin", "over", "fresh", "beginning", "from", "scratch") { return .again }
        if says("from the beginning"), only("from", "beginning", "again", "start") { return .again }
        if (has("pause") && only("pause")) || (has("wait") && only("wait")) || (says("hold on") && only("hold")) { return .pause }
        if says("don't watch") || says("dont watch") || says("stop watching") || says("not watch"),
           ["second", "moment", "minute", "bit", "sec", "this", "while"].contains(where: has), only("watch", "stop") { return .pause }
        let goesOn = (has("continue") && only("continue")) || (has("resume") && only("resume")) || (says("go on") && only()) || (says("carry on") && only("carry"))
            || (has("keep") && only("keep", "watch")) || (says("watch again") && only("watch"))
        if goesOn { return .goOn }
        if words.contains(where: ends.contains), words.allSatisfy({ small.contains($0) || ends.contains($0) }) { return .done }
        let points = ["that's", "thats"].contains(words[0]) || says("that was") || says("that is") || says("that's") || says("this is")
        let last = words.last { !["thanks", "thank", "you", "then", "now", "for", "please", "okay", "ok"].contains($0) }
        return points && only() && ["it", "all", "everything"].contains(last ?? "") ? .done : nil
    }

    private static func split(_ said: String, _ wakeWord: String) -> [String] {
        let words = WakeAndSTTManager.stripLeadingWakeWord(in: said, wakeWord: wakeWord) ?? said
        return DesktopCommand.split(words.replacingOccurrences(of: "\u{2019}", with: "'"))
    }
}
