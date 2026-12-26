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
    /// The name came in the middle of what was said to a listening Benson, and the command is all of it.
    private let isInsideCommand: Bool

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
        isInsideCommand = false
    }

    /// Open-mic speech in its final wording, when the name is in it. At the front it is taken off the command
    /// (`cleanRefinedTranscript`); further in, it is part of what was said.
    init?(openMic text: String, wakeWord: String) {
        if WakeAndSTTManager.afterLeadingName(in: text, wakeWord: wakeWord) != nil {
            self.init(live: text, wakeWord: wakeWord, wokeBenson: false)
        } else if !WakeAndSTTManager.findWakeMatchRanges(in: text, wakeWord: wakeWord).isEmpty {
            self.init(lead: "", name: wakeWord.prefix(1).uppercased() + wakeWord.dropFirst(), wokeBenson: false, isInsideCommand: true)
        } else {
            return nil
        }
    }

    private init(lead: String, name: String, wokeBenson: Bool, isInsideCommand: Bool = false) {
        self.lead = lead
        self.name = name
        self.wokeBenson = wokeBenson
        self.isInsideCommand = isInsideCommand
    }

    /// The same, right after other words to Benson: "you didn't mention", a breath, "Benson wrote this" is one sentence, and
    /// only its first half tells who it is for.
    func following(_ words: String) -> SpokenAddress {
        guard !isInsideCommand else { return self }
        let before = (words + " " + lead).split(whereSeparator: \.isWhitespace).suffix(Self.maxLeadWords)
        return SpokenAddress(lead: before.joined(separator: " "), name: name, wokeBenson: wokeBenson)
    }

    /// The sentence as it was said, with `command` (what follows the name) in its final wording.
    public func sentence(command: String) -> String {
        guard !isInsideCommand else { return command }
        return [lead, name, command].filter { !$0.isEmpty }.joined(separator: " ")
    }
}
