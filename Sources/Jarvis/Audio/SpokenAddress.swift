import Foundation

/// How a command that began with Benson's name was said: the name, and the few words in front of it. The word rules
/// that wake Benson cannot tell "Benson, open flights" from "Benson is really good at finding flights", so a small
/// model reads the sentence as a whole before anything is done about it (`JarvisOrchestrator.startNameCheck`).
public struct SpokenAddress: Equatable, Sendable {
    /// The last words before the name ("yeah so", "I was telling"), as the live transcript has them.
    public let lead: String
    public let name: String
    /// The name woke Benson, so a sentence that was only about it puts Benson back to sleep.
    public let wokeBenson: Bool

    /// Enough to tell who is being spoken to. What was said earlier stays on this Mac.
    static let maxLeadWords = 12

    /// `live`: the live transcript when the name was heard.
    init(live: String, wakeWord: String, wokeBenson: Bool) {
        let range = WakeAndSTTManager.directAddressWakeRange(in: live, wakeWord: wakeWord)
            ?? WakeAndSTTManager.findWakeMatchRanges(in: live, wakeWord: wakeWord).last
        let before = range.map { live[..<$0.lowerBound] } ?? ""
        lead = before.split(whereSeparator: \.isWhitespace).suffix(Self.maxLeadWords).joined(separator: " ")
        // "Benson's really quick now": what follows the name decides who is meant, and the 's is part of that.
        let heard = range.map { live[$0].replacingOccurrences(of: "\u{2019}", with: "'").lowercased() } ?? ""
        name = wakeWord.prefix(1).uppercased() + wakeWord.dropFirst() + (heard.hasSuffix("'s") ? "'s" : "")
        self.wokeBenson = wokeBenson
    }

    /// Open-mic speech in its final wording, when the name in it only shows there: the live transcript wrote something
    /// else. Nil unless the cleanup takes the name off the front of the command (`cleanRefinedTranscript`).
    init?(openMic text: String, wakeWord: String) {
        guard TranscriptHelpers.cleanRefinedTranscript(text, wakeWord: wakeWord, capturedViaWakeWord: false)
                != text.trimmingCharacters(in: .whitespacesAndNewlines.union(.init(charactersIn: ","))),
              WakeAndSTTManager.directAddressWakeRange(in: text, wakeWord: wakeWord) != nil
                || !WakeAndSTTManager.findWakeMatchRanges(in: text, wakeWord: wakeWord).isEmpty else { return nil }
        self.init(live: text, wakeWord: wakeWord, wokeBenson: false)
    }

    private init(lead: String, name: String, wokeBenson: Bool) {
        self.lead = lead
        self.name = name
        self.wokeBenson = wokeBenson
    }

    /// The same, right after other words to Benson: "you didn't mention", a breath, "Benson wrote this" is one sentence, and
    /// only its first half tells who it is for.
    func following(_ words: String) -> SpokenAddress {
        let before = (words + " " + lead).split(whereSeparator: \.isWhitespace).suffix(Self.maxLeadWords)
        return SpokenAddress(lead: before.joined(separator: " "), name: name, wokeBenson: wokeBenson)
    }

    /// The sentence as it was said, with `command` (what follows the name) in its final wording.
    public func sentence(command: String) -> String {
        [lead, name, command].filter { !$0.isEmpty }.joined(separator: " ")
    }
}
