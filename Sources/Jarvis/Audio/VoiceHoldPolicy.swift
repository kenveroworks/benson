import Foundation

/// "Wait" and "no" during a running task: as soon as the recognizer writes the user's first word, Benson
/// stops starting new actions; when the words turn out to be a correction, an answer or a new instruction it waits
/// for the sentence to end and re-plans with it, and when they were not meant for Benson (someone else talking) it
/// carries on within about a second.
/// Sound with no words (noise, a cough, the TV, the end of the command's own last word) holds nothing.
///
/// Pure, so the voice regression corpus can replay it; the timing lives in the orchestrator.
public enum VoiceHoldPolicy {
    /// A hold whose words the recognizer took back (only fillers or nothing left): carry on.
    public static let noWordsReleaseMs = 900
    /// Speech that begins this soon after a command (or steering note) was committed is still its tail: the
    /// last syllable, a breath, a trailing "please". It starts a hold only when it opens a correction.
    public static let commandTailMs = 700
    /// This many words that start neither like a correction nor like an instruction: someone else. Carry on.
    public static let releaseAfterWords = 3
    /// Longest hold for speech that is neither a correction nor an instruction.
    public static let maxHoldMs = 3000
    /// Longest hold for a correction, an instruction or the rest of a command that is still being spoken. Nothing runs
    /// while the user talks to Benson, however long the sentence; this only ends a hold that something else keeps open.
    public static let maxCorrectionHoldMs = 60_000
    /// No new words for this long: the speaker is done.
    public static let endOfSpeechSeconds = 0.8
    /// After a correction or an instruction ended, how long to wait for it to arrive as a steering note (end-of-speech detection
    /// plus the final transcript) before carrying on without it.
    public static let steeringGraceSeconds = 2.0
    /// The same while the microphone still has the sentence open: the speaker is thinking, not done.
    public static let openSentenceGraceSeconds = 8.0

    public enum Decision: Sendable, Equatable {
        case hold
        /// Carry on with the task.
        case release(String)
        /// A correction, an answer or a new instruction: stop the plan in flight and plan again with it.
        case redirect
    }

    /// Words that open a correction to what Benson is doing.
    static let leadWords: Set<String> = [
        "no", "nope", "nah", "not", "wait", "actually", "instead", "wrong", "undo", "cancel", "different", "other",
        "another", "oops", "nevermind"
    ]

    /// Answers. They are also how people fill a conversation ("yeah, so anyway..."), so they only count when
    /// the whole utterance is short.
    static let answerWords: Set<String> = ["yes", "yeah", "yep", "yup", "sure", "ok", "okay", "correct", "right", "exactly"]
    static let maxAnswerWords = 2

    /// Two-word openings.
    static let leadPhrases: [[String]] = [
        ["hold", "on"], ["hang", "on"], ["one", "sec"], ["one", "second"], ["just", "a"], ["go", "back"],
        ["never", "mind"], ["the", "other"], ["that", "one"], ["this", "one"], ["the", "first"], ["the", "second"],
        ["the", "third"], ["the", "last"], ["the", "next"], ["the", "top"], ["the", "bottom"], ["the", "left"],
        ["the", "right"], ["not", "that"], ["not", "this"], ["do", "it"], ["go", "ahead"], ["try", "again"],
        ["the", "blue"], ["the", "red"], ["the", "green"], ["the", "big"], ["the", "small"]
    ]

    /// Sounds that carry no meaning at the start of a sentence.
    static let fillers: Set<String> = ["um", "umm", "uhm", "uh", "uhh", "er", "erm", "ah", "oh", "hm", "hmm", "mm", "mhm"]

    static func words(_ text: String) -> [String] {
        text.lowercased()
            .split(whereSeparator: { !($0.isLetter || $0.isNumber || $0 == "'") })
            .map { $0.replacingOccurrences(of: "'", with: "") }
            .filter { !$0.isEmpty }
    }

    /// Whether `text` starts the way a correction or answer to Benson does ("no", "wait", "actually",
    /// "not that one", "the other one", "yes", ...), or names Benson first.
    public static func startsLikeCorrection(_ text: String, wakeWord: String = "benson") -> Bool {
        var ws = words(text)
        while let f = ws.first, fillers.contains(f) { ws.removeFirst() }
        guard let first = ws.first else { return false }
        if addressesBenson(text, wakeWord: wakeWord) { return true }
        if leadWords.contains(first) { return true }
        if answerWords.contains(first) && ws.count <= maxAnswerWords { return true }
        if ws.count >= 2 {
            let two = Array(ws.prefix(2))
            if leadPhrases.contains(two) { return true }
        }
        return false
    }

    /// Benson is spoken to ("Benson, the other one"), not spoken about ("I told Benson").
    public static func addressesBenson(_ text: String, wakeWord: String = "benson") -> Bool {
        if case .direct = WakeAndSTTManager.classifyDormantWake(in: text, wakeWord: wakeWord) { return true }
        return false
    }

    /// Words that can start a hold: no fillers ("um", "uh") and no single letters, which a recognizer makes
    /// out of noise.
    public static func holdWords(_ text: String) -> [String] {
        words(text).filter { !fillers.contains($0) && $0.count >= 2 }
    }

    /// Whether speech heard during a running task starts a hold. A voice-activity onset alone never does: only
    /// a word the streaming recognizer wrote. `heard` is the text since the speech began; `onsetMsAfterCommit`
    /// is how long after the last committed command or steering note that speech began (nil when none was).
    /// `wakeWordRequired`: open mic is off, so only speech that names Benson can steer, and only it holds.
    /// `continuesCommand`: the speech began within moments of the command being committed, before its task did
    /// anything irreversible, so it may be the rest of that command. It holds until it ends and is joined to it.
    public static func shouldStartHold(
        heard: String,
        onsetMsAfterCommit: Int?,
        wakeWord: String = "benson",
        wakeWordRequired: Bool = false,
        continuesCommand: Bool = false
    ) -> Bool {
        guard !holdWords(heard).isEmpty else { return false }
        if wakeWordRequired,
           WakeAndSTTManager.classifyDormantWake(in: heard, wakeWord: wakeWord) == DormantWakeDecision.none {
            return false
        }
        if continuesCommand { return true }
        let correction = startsLikeCorrection(heard, wakeWord: wakeWord)
        // The command's own tail: carry on unless it opens a correction ("open YouTube. No, Spotify").
        if let ms = onsetMsAfterCommit, ms < commandTailMs, !correction { return false }
        // Several words in, no correction and no instruction: the hold would end at once ("not a correction").
        let spoken = words(heard).filter { !fillers.contains($0) }
        if spoken.count >= releaseAfterWords && !correction && OpenMicAddressee.opening(heard) == .other { return false }
        return true
    }

    /// A whole utterance short enough to be an answer or a correction on its own ("no", "yes", "wait",
    /// "the other one", "not that"). The steering path normally drops anything under four letters.
    public static func isShortCorrection(_ text: String, wakeWord: String = "benson") -> Bool {
        let ws = words(text)
        guard !ws.isEmpty, ws.count <= 4 else { return false }
        return startsLikeCorrection(text, wakeWord: wakeWord)
    }

    /// Whether new words after a pause that counted as the end ("open the ... settings page") keep the hold going.
    /// Without this the wait for the steering note would run out while the user is still talking.
    public static func continuesAfterPause(heldMs: Int) -> Bool {
        heldMs < maxCorrectionHoldMs
    }

    /// What to do with the speech heard so far, `heldMs` after it began. `ended`: the speaker has paused long
    /// enough to count as done. `wakeWordRequired`: open mic is off, so only an utterance that names Benson can
    /// steer.
    public static func decide(
        utterance: String,
        heldMs: Int,
        ended: Bool,
        wakeWord: String = "benson",
        wakeWordRequired: Bool = false,
        continuesCommand: Bool = false
    ) -> Decision {
        let ws = words(utterance).filter { !fillers.contains($0) }
        if ws.isEmpty {
            if ended { return .release("no words") }
            return heldMs >= noWordsReleaseMs ? .release("no words") : .hold
        }
        // The rest of the command just given: wait for it to end and be joined to the command.
        if continuesCommand {
            if ended { return .redirect }
            return heldMs >= maxCorrectionHoldMs ? .redirect : .hold
        }
        if WakeAndSTTManager.looksLikeThirdPersonOrHypothetical(utterance) { return .release("not meant for Benson") }
        let namesBenson = addressesBenson(utterance, wakeWord: wakeWord)
        let correction = wakeWordRequired ? namesBenson : (namesBenson || startsLikeCorrection(utterance, wakeWord: wakeWord))
        if correction, !namesBenson, let first = ws.first, answerWords.contains(first), !ended {
            // "Yes" or "okay" so far: an answer if it stops here, small talk if it goes on.
            return heldMs >= maxHoldMs ? .release("held too long") : .hold
        }
        if correction {
            if ended { return .redirect }
            return heldMs >= maxCorrectionHoldMs ? .redirect : .hold
        }
        // The steering path takes an instruction when it ends, so nothing may run between its third word and that.
        let opening = wakeWordRequired ? .other : OpenMicAddressee.opening(utterance)
        if opening == .instruction {
            if ended { return .redirect }
            return heldMs >= maxCorrectionHoldMs ? .release("held too long") : .hold
        }
        if ended || (ws.count >= releaseAfterWords && opening == .other) { return .release("not a correction") }
        return heldMs >= maxHoldMs ? .release("held too long") : .hold
    }
}
