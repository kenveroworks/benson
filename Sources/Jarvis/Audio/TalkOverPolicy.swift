import Foundation

/// What to do about words heard while Benson speaks. The words are what is left after Benson's own voice was taken
/// out, so they can still be a scrap of it, or somebody talking to somebody else: only words that are clearly heard
/// and clearly meant for Benson count.
enum TalkOverPolicy {
    enum Verdict: Equatable, Sendable {
        /// Not enough yet.
        case wait
        /// "Stop": go quiet now. What follows decides whether there is more to it ("stop, open the other one").
        case hush
        /// Only quiet was asked for, and nothing else.
        case quiet
        /// The person has the floor: go quiet, and take their words from the first one on as a command.
        case takeOver
        /// Not meant for Benson, or not a person.
        case ignore
    }

    struct Heard: Sendable {
        var words: [EarlybirdWord]
        /// How sure `TalkOverDetector` was, on average, while the speech lasted.
        var certainty: Float
        /// The speaker has paused.
        var isOver: Bool
        /// Benson's own voice was only just found in the microphone: leftovers are still common.
        var isEarly = false
        /// How loud the speech is, in dB below full scale.
        var level: Float = -120

        var text: String { words.map(\.text).joined(separator: " ") }
    }

    struct Context: Sendable, Equatable {
        var wakeWord = "benson"
        /// Something else is playing through the speakers, or the open mic is off: only the wake word and "stop" count.
        var needsWakeWord = false
        /// Benson reads out a question on the confirmation card. "No" may be said over it. A yes only when the speech is
        /// certainly a person's and the question holds no word that could be one, so that nothing Benson says can ever
        /// approve anything.
        var isConfirming = false
        /// Which question that is: what was being said when it came up is no answer to it.
        var question = ""
        /// Its card, whose buttons can be named.
        var card: PendingConfirmation?
        /// What Benson is saying around now.
        var reply = ""
        /// How loud the user usually is at this microphone, from their earlier commands. Nil until there are some.
        var usualLevel: Float?

        /// Nothing in what Benson reads out, or in what else is playing, could be taken for a yes.
        var mayBeAnsweredOver: Bool {
            let lexicon = VoiceLexicon.active
            return isConfirming && !needsWakeWord && !reply.isEmpty
                && WakeAndSTTManager.confirmationAnswer(in: reply, lexicon: lexicon) != true
                && !VoiceHoldPolicy.words(reply).contains(where: lexicon.yesWords.contains)
                && card?.namesNoButton(reply) != false
        }
    }

    /// Certainty from which the speech is a person's, not Benson's own: even in Benson's words, and even when the words
    /// are hard to make out.
    static let certain: Float = 4
    /// Mean word confidence speech for Benson needs. What the recognizer makes of leftovers mostly stays below it.
    static let clear: Float = 0.55
    static let clearWhenCertain: Float = 0.35
    /// The same for a command from further away than the user usually is.
    static let clearWhenFar: Float = 0.7
    /// How far below the user's usual level speech may be, in dB, and still be theirs: somebody else in the room is
    /// further away. The less the words themselves say that they are for Benson, the closer they must come from: a
    /// command, the start of a correction, anything else.
    static let nearnessOfCommand: Float = 10
    static let nearnessOfCorrection: Float = 6
    static let nearness: Float = 3

    static func judge(_ heard: Heard, _ context: Context) -> Verdict {
        let text = heard.text
        let words = VoiceHoldPolicy.words(text)
        guard !words.isEmpty else { return heard.isOver ? .ignore : .wait }
        let no: Verdict = heard.isOver ? .ignore : .wait
        let isCertain = heard.certainty >= certain
        let wantsQuiet = asksForQuiet(text, wakeWord: context.wakeWord)
        var confidences = heard.words.map(\.confidence)
        // The recognizer says how sure it is from the sound alone. Over a reply, a few words that ask for quiet and
        // the wake word are likelier than that: people begin with them more than with anything else.
        if wantsQuiet || WakeAndSTTManager.matchesWakeToken(words[0], wakeWord: context.wakeWord) { confidences[0] = likelier(confidences[0], by: usualOpening) }
        let confidence = confidences.reduce(0, +) / Float(confidences.count)
        guard isCertain || !heard.isEarly, confidence >= (isCertain ? clearWhenCertain : clear) else { return no }
        guard !WakeAndSTTManager.looksLikeThirdPersonOrHypothetical(text), !WakeAndSTTManager.looksLikeASRHallucinationLoop(text) else { return no }
        if !isCertain, isOwn(words, in: context.reply) { return no }

        let addressee = OpenMicAddressee.assess(text)
        if wantsQuiet { return heard.isOver ? .quiet : .hush }
        if context.isConfirming {
            guard words.count <= 4 else { return no }
            let answer = context.card?.button(namedIn: text, wakeWord: context.wakeWord) ?? WakeAndSTTManager.confirmationAnswer(in: text, lexicon: VoiceLexicon.active)
            if answer == false { return .takeOver }
            guard answer == true || WakeAndSTTManager.isPlainYes(text, wakeWord: context.wakeWord, lexicon: VoiceLexicon.active),
                  heard.isOver, isCertain, !heard.isEarly, context.mayBeAnsweredOver,
                  (context.usualLevel.map { $0 - heard.level } ?? 0) <= nearnessOfCommand else { return no }
            return .takeOver
        }
        if VoiceHoldPolicy.addressesBenson(text, wakeWord: context.wakeWord) { return .takeOver }
        guard !context.needsWakeWord, addressee != .sideChatter else { return no }
        // Before the first command it is not known how loud the user is.
        let below = context.usualLevel.map { $0 - heard.level }
        guard (below ?? 0) <= nearnessOfCommand, confidence >= clearWhenFar || (below ?? 0) <= nearness else { return no }
        // "Sleep" and "mute" are as short as "stop". The open microphone hears them again, and decides.
        if WakeAndSTTManager.isDirectSleepCommand(text, wakeWord: context.wakeWord) || MuteOrder(text, wakeWord: context.wakeWord) != nil {
            return heard.isOver && confidence >= clear ? .takeOver : no
        }
        if words.count == 1 {
            // One word may be the start of anything, and is easily misheard.
            return heard.isOver && confidence >= clear && VoiceEndpointPolicy.isCompleteInstantCommand(text) ? .takeOver : no
        }
        if addressee == .addressed { return .takeOver }
        if VoiceHoldPolicy.startsLikeCorrection(text, wakeWord: context.wakeWord), (below ?? 0) <= nearnessOfCorrection { return .takeOver }
        // The words alone do not say. After a reply such words are taken as meant for Benson; over one, only from
        // where the user usually speaks.
        guard heard.isOver, isCertain, words.count >= 3, let below else { return no }
        return below <= nearness ? .takeOver : no
    }

    /// Whether words that do not stop Benson are kept until it has finished: a person said them, about where the user
    /// usually speaks from. "Done" takes a second, and what is said during it was most likely meant to come after it.
    static func mayWait(_ heard: Heard, _ context: Context) -> Bool {
        let words = VoiceHoldPolicy.words(heard.text)
        guard !context.isConfirming, !context.needsWakeWord, words.count >= 2, heard.certainty >= certain,
              !WakeAndSTTManager.looksLikeASRHallucinationLoop(heard.text) else { return false }
        return (context.usualLevel.map { $0 - heard.level } ?? 0) <= nearnessOfCorrection
    }

    private static func likelier(_ confidence: Float, by bias: Float) -> Float {
        let odds = confidence * exp(bias)
        return odds / max(odds + 1 - confidence, 1e-6)
    }

    /// Words that begin an interruption, and how much likelier than elsewhere they are as the first word (as a
    /// logarithm): the small recognizer otherwise writes "Place some music" and "Vincent, stop".
    static func openings(wakeWord: String) -> [String: Float] {
        var out: [String: Float] = [:]
        for word in VoiceLexicon.active.coreActionVerbs.union(VoiceHoldPolicy.leadWords).union(["can", "could", "what", "how"]) { out[word] = likelyOpening }
        for word in VoiceLexicon.active.stopWords.union(["wait", "no"]) { out[word] = usualOpening }
        for word in wakeWord.split(separator: " ").prefix(1) { out[String(word)] = usualOpening }
        return out
    }
    static let likelyOpening: Float = 1.2
    static let usualOpening: Float = 2.4

    /// The recognizer for speech over a reply.
    static func makeStream(_ model: EarlybirdModel, wakeWord: String, openings: [Int: Float]) -> EarlybirdStream {
        let stream = model.makeStream(guessWords: 0)
        stream.setDormantWakeBias(phrase: WakeAndSTTManager.wakeBiasPhrase(for: wakeWord))
        stream.setDormantWakeBiasEnabled(true)
        stream.setOpeningBias(openings)
        return stream
    }

    static func openingTokens(_ model: EarlybirdModel, wakeWord: String) -> [Int: Float] {
        let words = openings(wakeWord: wakeWord)
        var out: [Int: Float] = [:]
        for (word, ids) in model.tokenizer.openingTokenIDs(for: Set(words.keys)) {
            for id in ids { out[id] = max(out[id] ?? 0, words[word] ?? 0) }
        }
        return out
    }

    /// "Stop", "Benson, stop", "be quiet", "okay, stop talking".
    static func asksForQuiet(_ text: String, wakeWord: String) -> Bool {
        if WakeAndSTTManager.isExplicitStopIntent(text, wakeWord: wakeWord) { return true }
        let extra: Set<String> = ["okay", "ok", "please", "now", "just", "alright", "right", "oh", "hey", "thats", "that", "is", "be", "talking",
                                  "speaking", "reading", "it", "up", "wakeword"]
        let core: Set<String> = ["quiet", "silence", "hush", "shush", "enough", "shut", "stop"]
        let words = VoiceHoldPolicy.words(text).map { WakeAndSTTManager.matchesWakeToken($0, wakeWord: wakeWord) ? "wakeword" : $0 }
        guard words.count <= 6, words.contains(where: core.contains) else { return false }
        return words.allSatisfy { core.contains($0) || extra.contains($0) }
    }

    /// Most of the words are the reply's, in its order: Benson hears itself.
    static func isOwn(_ heard: [String], in reply: String) -> Bool {
        let said = VoiceHoldPolicy.words(reply)
        guard !said.isEmpty, !heard.isEmpty else { return false }
        var row = [Int](repeating: 0, count: said.count + 1)
        for h in heard {
            var diagonal = 0
            for (i, s) in said.enumerated() {
                let above = row[i + 1]
                row[i + 1] = h == s ? diagonal + 1 : max(above, row[i])
                diagonal = above
            }
        }
        return Double(row[said.count]) >= 0.6 * Double(heard.count)
    }
}
