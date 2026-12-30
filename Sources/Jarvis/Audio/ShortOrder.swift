import Foundation

/// What is left of a short order to Benson without its name, politeness and the small words around it.
enum ShortOrder {
    /// Nil when it is about somebody else, or only might be.
    static func words(_ said: String, wakeWord: String) -> [String]? {
        guard !WakeAndSTTManager.looksLikeThirdPersonOrHypothetical(said) else { return nil }
        let edges = CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters)
        let names = WakePhraseChoice.names(wakeWord: wakeWord)
        var text = said.trimmingCharacters(in: edges)
        var before = ""
        while before != text {
            before = text
            text = JarvisOrchestrator.stripLeadingFillersAndPoliteLead(text)
            for lead in ["by the way", "btw", "actually", "just", "oh", "alright", "all right", "now"] where text.lowercased().hasPrefix(lead) {
                let rest = text.dropFirst(lead.count)
                if let next = rest.first, !next.isLetter { text = rest.trimmingCharacters(in: edges) }
            }
            for name in names { text = WakeAndSTTManager.stripLeadingWakeWord(in: text, wakeWord: name) ?? text }
            for end in ["please", "now", "again", "thanks", "thank you"] where text.lowercased().hasSuffix(" " + end) {
                text = text.dropLast(end.count).trimmingCharacters(in: edges)
            }
            for name in names {
                if let place = WakeAndSTTManager.findWakeMatchRanges(in: text, wakeWord: name).last, place.upperBound == text.endIndex, place.lowerBound > text.startIndex {
                    text = text[..<place.lowerBound].trimmingCharacters(in: edges)
                }
            }
        }
        return text.lowercased().split { !$0.isLetter }.map(String.init)
    }
}
