import Foundation

/// Tells a sentence that has stopped from one that has only paused, and whether what is said next is the rest of it.
///
/// People stop to think in the middle of a sentence, most of all when they say what a message should say. The rest
/// then arrives as speech of its own, and it reads like conversation, not like a command. It is judged by the sentence
/// it follows and by how soon it began, never by what it sounds like.
public enum UnfinishedSentence {
    private static let beForms: Set<String> = ["is", "are", "was", "were"]
    private static let pronouns: Set<String> = ["it", "this", "that", "these", "those", "he", "she", "they", "i", "you", "we"]
    /// Something has to follow these.
    private static let openers: Set<String> = [
        "because", "while", "until", "unless", "than", "whether", "without", "between", "including", "include", "includes",
        "called", "named", "titled"
    ]
    private static let sayForms: Set<String> = [
        "say", "says", "said", "saying", "tell", "tells", "told", "telling", "mention", "mentions", "mentioned", "mentioning"
    ]
    private static let askingWords: Set<String> = ["what", "what's", "whats", "how", "how's", "why", "whatever"]
    /// These ask at the start or after a word like "me" ("show me where it is"), and link two halves elsewhere ("one
    /// of the issues when I send it is ...").
    private static let linkingWords: Set<String> = ["where", "where's", "who", "who's", "when", "which"]
    private static let beforeAQuestion: Set<String> = [
        "me", "us", "know", "see", "out", "show", "check", "explain", "ask", "understand", "remember", "and", "so", "of", "about"
    ]
    private static let questionStarts: Set<String> = [
        "is", "are", "was", "were", "do", "does", "did", "can", "could", "would", "should", "will", "has", "have"
    ]
    private static let holdWords: Set<String> = ["don't", "dont", "not", "never", "didn't", "didnt"]
    /// Commands that carry words to pass on.
    private static let carriers: Set<String> = [
        "say", "saying", "tell", "telling", "ask", "asking", "write", "writing", "type", "typing", "reply", "replying",
        "respond", "responding", "send", "sending", "dictate", "post", "tweet"
    ]

    /// Speech that begins this soon after any command may still be part of it.
    public static let shortPause = 1.5
    /// The same after a command that carries words ("tell Anna I'm late"), which people often add to.
    public static let pauseWhileDictating = 3.0
    /// The same after a sentence that plainly had not ended.
    public static let pauseMidSentence = 6.0

    private static func words(_ text: String) -> [String] {
        text.lowercased()
            .replacingOccurrences(of: "\u{2019}", with: "'")
            .split { !$0.isLetter && !$0.isNumber && $0 != "'" }
            .map(String.init)
    }

    /// True when the last words need something after them: "one of the issues is that", "tell Anna that", "the problem
    /// is", "I like it because". Questions and answers that end the same way are complete: "what is that", "show me
    /// where it is", "yes it is", "don't say that".
    public static func endsOpen(_ text: String) -> Bool {
        let ws = words(text)
        guard ws.count >= 2, let last = ws.last else { return false }
        let before = Array(ws.dropLast())
        // "What I like is ..." tells something. "What is ..." and "how good is ..." ask.
        let tells = before.count >= 2 && askingWords.contains(before[0]) && pronouns.contains(before[1])
        let asks = before.indices.contains { i in
            (askingWords.contains(before[i]) && !(i == 0 && tells))
                || (linkingWords.contains(before[i]) && (i == 0 || beforeAQuestion.contains(before[i - 1])))
        }
        guard !asks else { return false }
        if openers.contains(last) { return true }
        guard let previous = before.last else { return false }
        if beForms.contains(last) { return !pronouns.contains(previous) }
        guard last == "that", !questionStarts.contains(ws[0]) else { return false }
        if beForms.contains(previous) { return ws.count >= 4 }
        let near = before.suffix(4)
        guard !near.contains(where: holdWords.contains) else { return false }
        return near.suffix(3).contains(where: sayForms.contains) || (previous == "know" && near.contains("let"))
    }

    /// The sentence stopped before its end, by its last word, by its punctuation or by what it still needs.
    public static func isUnfinished(_ text: String) -> Bool {
        WakeAndSTTManager.hasTrailingContinuationWord(text) || VoiceEndpointPolicy.endsOnMidThoughtPause(text)
    }

    /// The command passes words on, so what follows it is what to say, whatever it sounds like.
    public static func carriesWords(_ text: String) -> Bool {
        let ws = words(text)
        if ws.contains(where: carriers.contains) { return true }
        guard let lets = ws.firstIndex(of: "let") else { return false }
        return ws[lets...].contains("know")
    }

    /// How soon after `previous` ended speech has to begin to be joined to it.
    public static func joinWindow(after previous: String) -> Double {
        if isUnfinished(previous) { return pauseMidSentence }
        return carriesWords(previous) ? pauseWhileDictating : shortPause
    }

    /// Whether speech that began `gap` seconds after the user's own `previous` words is plainly the rest of them. It
    /// needs no "Benson", and it is not judged by whether it reads like a command.
    public static func isRest(of previous: String, gap: Double) -> Bool {
        guard isUnfinished(previous) || carriesWords(previous) else { return false }
        return gap <= joinWindow(after: previous)
    }
}
