import Foundation

/// What the user said to "Shall I send this?". A plain yes or no is settled here, at once; anything else goes to the
/// model, which knows the message and can tell "a bit shorter" from "that's perfect".
enum MessageAnswer: Equatable {
    case yes
    case no
    case words(String)
    /// A mutter, a word to someone else, or something that was playing: the question stays.
    case notForBenson

    /// `leaves`: the name of the button that goes on, at a card about leaving something. "Leave it" is no plain no there, "stay" is.
    init(_ heard: String, wakeWord: String, lexicon: VoiceLexicon.Resolved, isHeldForMedia: Bool = false, filterSideTalk: Bool = true,
         modelTellsSideTalk: Bool = false, leaves: String? = nil) {
        let named = WakeAndSTTManager.extractAfterWakeWord(in: heard, wakeWord: wakeWord, requireDirectAddress: true) != nil
        let said = TranscriptHelpers.cleanRefinedTranscript(heard, wakeWord: wakeWord, capturedViaWakeWord: false)
        guard said.contains(where: \.isLetter), named || !isHeldForMedia else { self = .notForBenson; return }

        func words(_ s: String) -> [String] {
            s.lowercased().replacingOccurrences(of: "\u{2019}", with: "'").split { !$0.isLetter && $0 != "'" }.map { $0.replacingOccurrences(of: "'", with: "") }
        }
        let isLeaving = leaves.map(words)?.contains("leave") == true
        var ws = words(said)
        // "Don't leave" is a plain no. "No, leave" can mean either.
        if isLeaving { ws = ws.indices.filter { !($0 > 0 && ws[$0] == "leave" && ["dont", "not", "never"].contains(ws[$0 - 1])) }.map { ws[$0] } }
        // Benson's own question, heard by the microphone.
        if " \(words(ConfirmCopy.messageQuestion).joined(separator: " ")) ".contains(" \(ws.joined(separator: " ")) ") {
            self = .notForBenson
            return
        }
        let yes = lexicon.yesWords.union(lexicon.confirmWords.flatMap(words)).union(["send", "post"])
        let no = Set(lexicon.denyWords.flatMap(words)).union(["no", "nope", "nah", "dont", "not"]).union(isLeaving ? ["stay", "keep"] : ["leave"])
        // Words that change neither.
        let around = Set(words(wakeWord)).union(["it", "that", "this", "please", "thanks", "thank", "you", "now", "just", "do", "ok", "okay", "and", "then"])
        if ws.contains(where: no.contains) {
            if ws.allSatisfy({ no.contains($0) || yes.contains($0) || around.contains($0) || $0 == "yet" }) { self = .no; return }
        } else if ws.contains(where: yes.contains), ws.allSatisfy({ yes.contains($0) || around.contains($0) }) {
            self = .yes
            return
        }
        // Right after the question a few words are the answer, whatever they are ("that's perfect", "nice"). A longer
        // sentence without the name has to read as said to Benson, or as being about the message.
        let isMutter = ws.allSatisfy { Self.mutters.contains($0) } || WakeAndSTTManager.looksLikeASRHallucinationLoop(said)
        let isAboutIt = ws.count <= 4 || (ws.count <= 8 && Self.opinionLeads.contains { ws.starts(with: $0) })
        if isMutter || (!modelTellsSideTalk && !named && !isAboutIt && WakeAndSTTManager.shouldDropOpenMicCommand(said, filterEnabled: filterSideTalk, answerWindowOpen: true)) {
            self = .notForBenson
        } else {
            self = .words(said)
        }
    }

    /// "Send it", "allow", "post that": a yes that tells Benson to go, which nobody starts another sentence with as they do
    /// with a plain "yes". It needs no long wait for what may follow.
    static func isGoAhead(_ heard: String, wakeWord: String, lexicon: VoiceLexicon.Resolved) -> Bool {
        guard MessageAnswer(heard, wakeWord: wakeWord, lexicon: lexicon) == .yes else { return false }
        let said = heard.lowercased()
        return WakeAndSTTManager.matchesAnyPhrase(in: said, phrases: lexicon.confirmWords.union(["send", "post"]))
    }

    private static let mutters: Set<String> = ["um", "uh", "hm", "hmm", "mm", "mmm", "er", "erm", "ah", "oh", "huh", "eh", "so", "well"]
    private static let opinionLeads: [[String]] = [["that"], ["thats"], ["it"], ["its"], ["this"], ["looks"], ["sounds"], ["i", "like"], ["i", "love"]]
}
