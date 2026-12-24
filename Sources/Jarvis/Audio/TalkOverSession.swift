import Foundation

/// Follows Benson's replies: hears somebody start to speak over one, has their words recognized, and says when Benson
/// should give way. Works on samples alone, so the tests run the very same code on files.
struct TalkOverSession {
    enum Event: Equatable, Sendable {
        /// Somebody is speaking, not yet known to whom: speak much more softly, so that they are heard.
        case lower
        /// It was not for Benson: carry on as before.
        case raise
        /// Stop speaking now. `isStop`: a plain "stop", which also ends a running task.
        case hush(isStop: Bool)
        /// Nothing more was asked than to be quiet.
        case quiet
        /// The person has the floor. Their speech, from its first word, is in `takeFloor()`.
        case takeOver
        /// Speech that was not for Benson has ended.
        case ignored(String)
        /// Speech that may have been for Benson has ended. It is heard once Benson has finished: `hearsLater`.
        case kept
    }

    /// Score from which somebody may be speaking, and below which they have stopped.
    private static let suspicion: Float = 2
    private static let silence: Float = 0.5
    /// Score from which it is so clearly a person that Benson lowers its voice at once.
    private static let sure: Float = 4
    /// Blocks Benson stays soft while nothing says that the words are for it, and at most.
    private static let shortSoft = 75
    private static let longSoft = 250
    /// Speech this many dB below the user's usual level is somebody further away: no reason to speak softly.
    private static let farBelow: Float = 9
    /// Audio before that moment that belongs to the first word: 0.64 s.
    private static let before = 40
    /// Blocks without speech after which a sentence so far is judged as whole, and after which it is over. The detector
    /// itself holds on for a sixth of a second after a word.
    private static let pause = 5
    private static let end = 32
    private static let step = EarlybirdModel.stepSamples
    private static let longest = 20 * 16_000
    /// What was said longer ago than this when Benson finishes is not taken up any more.
    private static let keeping = 8 * 16_000

    private let makeStream: () -> EarlybirdStream?
    private(set) var listener: TalkOverListener
    var context = TalkOverPolicy.Context()

    /// The microphone without Benson's voice, and the position of its first sample.
    private var clean: [Float] = []
    private var cleanFrom = 0
    private var blocks = 0

    /// One stretch of speech.
    private struct Speech {
        var from: Int
        var fed: Int
        /// Nil while there is no recognizer: somebody speaks, and nobody knows what.
        var stream: EarlybirdStream?
        var scores: Float = 0
        var loud = 0
        var quiet = 0
        var isFlushed = false
        var hushed = false
        var isEarly: Bool
        var words: [EarlybirdWord] = []
        /// The loudest tenth of a second.
        var power: Float = 0
        var wasSoft = false
    }
    private var speech: Speech?
    /// Benson speaks softly since this block.
    private var softSince: Int?
    /// How often it did so for nothing, one time after the other. Each one makes it slower to do it again.
    private var misses = 0
    private var powers: [Float] = []
    /// Where the person's words begin that have not been taken yet, once they have the floor.
    private var floorFrom: Int?
    /// Where speech begins that waits for Benson to finish.
    private var keptFrom: Int?

    init(weights: TalkOverDetector.Weights, makeStream: @escaping () -> EarlybirdStream?) {
        listener = TalkOverListener(weights: weights)
        self.makeStream = makeStream
    }

    /// Somebody seems to be speaking, and nothing is decided yet.
    var hearsSpeech: Bool { speech != nil }
    var hasFloor: Bool { floorFrom != nil }
    /// Something said a moment ago is still to be heard.
    var hearsLater: Bool { keptFrom != nil }
    var heard: TalkOverPolicy.Heard? {
        speech.map { .init(words: $0.words, certainty: $0.scores / Float(max(1, $0.loud)), isOver: $0.isFlushed, isEarly: $0.isEarly,
                              level: Self.level($0.power)) }
    }

    /// Somebody is answering the question Benson is reading out: certainly a person, whatever the words turn out to be.
    var hearsAnswer: Bool {
        guard context.mayBeAnsweredOver, let heard, !heard.isEarly else { return false }
        return heard.certainty >= TalkOverPolicy.certain
    }

    private static func level(_ power: Float) -> Float { 10 * log10(power + 1e-12) }

    /// How loud a command was, the way `heard` measures it: its loudest tenth of a second, in dB below full scale.
    static func level(of samples: [Float]) -> Float {
        let block = TalkOverListener.block
        let powers = stride(from: 0, to: samples.count - block + 1, by: block).map { at in
            samples[at..<at + block].reduce(0) { $0 + $1 * $1 } / Float(block)
        }
        guard powers.count >= 6 else { return -120 }
        return level((0...powers.count - 6).map { powers[$0..<$0 + 6].reduce(0, +) / 6 }.max() ?? 0)
    }

    /// Benson has finished speaking while somebody was: they have the floor, whatever they say.
    mutating func giveFloor() {
        guard let from = keptFrom ?? speech?.from else { return }
        floorFrom = max(from, cleanFrom)
        keptFrom = nil
        speech = nil
        softSince = nil
        misses = 0
    }

    /// The person's speech since the last call, without Benson's voice.
    mutating func takeFloor() -> [Float] {
        guard let from = floorFrom else { return [] }
        let all = Array(clean[max(0, from - cleanFrom)...])
        floorFrom = cleanFrom + clean.count
        return all
    }

    /// Back to listening for the next reply. Returns what is still on its way through the filter, as the microphone
    /// heard it.
    mutating func endFloor() -> [Float] {
        defer { forget() }
        return floorFrom == nil ? [] : takeFloor() + listener.rest
    }

    /// Benson starts to speak: what kept it from speaking softly for nothing counts a little less each time.
    mutating func beginReply() { misses = max(0, misses - 1) }

    /// Whatever was said is done with.
    mutating func forget() {
        speech = nil
        softSince = nil
        floorFrom = nil
        keptFrom = nil
        cleanFrom += clean.count
        clean = []
    }

    mutating func process(mic: [Float], played: [Float]) -> [Event] {
        let out = listener.process(mic: mic, played: played)
        clean += out.clean
        var events: [Event] = []
        for score in out.scores {
            blocks += 1
            powers.append(power(before: blocks))
            if powers.count > 6 { powers.removeFirst() }
            guard floorFrom == nil else { continue }
            if score > (speech == nil ? Self.suspicion : Self.silence) {
                if speech == nil {
                    let from = max(cleanFrom, (blocks - Self.before) * TalkOverListener.block)
                    speech = Speech(from: from, fed: from, stream: makeStream(), isEarly: listener.isNew)
                }
                speech?.quiet = 0
                speech?.isFlushed = false
                speech?.scores += score
                speech?.loud += 1
                let loudest = max(speech?.power ?? 0, powers.reduce(0, +) / Float(powers.count))
                speech?.power = loudest
            } else {
                speech?.quiet += 1
            }
            if speech != nil {
                events += soften(score)
                events += follow()
            }
        }
        if let kept = keptFrom, cleanFrom + clean.count - kept > Self.keeping { keptFrom = nil }
        let extra = clean.count - (speech == nil && floorFrom == nil && keptFrom == nil ? Self.before * TalkOverListener.block : Self.longest)
        if extra > 0 {
            clean.removeFirst(extra)
            cleanFrom += extra
        }
        return events
    }

    /// Speaking more softly takes a moment and is undone as quickly, so it needs less than going quiet does: only that a
    /// person speaks, close by.
    private mutating func soften(_ score: Float) -> [Event] {
        guard let s = speech, !s.hushed else { return [] }
        let isFar = context.usualLevel.map { Self.level(s.power) < $0 - Self.farBelow } ?? false
        if let since = softSince {
            let mayBeForBenson = !isFar && OpenMicAddressee.assess(heard?.text ?? "") != .sideChatter
            guard blocks - since > (mayBeForBenson ? Self.longSoft : Self.shortSoft) else { return [] }
            softSince = nil
            misses += 1
            return [.raise]
        }
        guard !s.wasSoft, !s.isEarly, !isFar, score > Self.sure + Float(min(misses, 3)) else { return [] }
        softSince = blocks
        speech?.wasSoft = true
        return [.lower]
    }

    /// Of the cleaned block that ends at block `n`.
    private func power(before n: Int) -> Float {
        let to = n * TalkOverListener.block - cleanFrom, from = to - TalkOverListener.block
        guard from >= 0, to <= clean.count else { return 0 }
        return clean[from..<to].reduce(0) { $0 + $1 * $1 } / Float(TalkOverListener.block)
    }

    /// Recognizes what has come in, and judges it.
    private mutating func follow() -> [Event] {
        guard var s = speech else { return [] }
        let now = min(blocks * TalkOverListener.block, cleanFrom + clean.count)
        var changed = false
        while s.fed + Self.step <= now {
            let at = s.fed - cleanFrom
            if let last = s.stream?.feed(Array(clean[at..<at + Self.step]), includeGuess: false).last, last.words != s.words {
                s.words = last.words
                changed = true
            }
            s.fed += Self.step
        }
        if s.quiet == Self.pause, !s.isFlushed {
            // The recognizer looks 0.4 s ahead: silence brings the last word out at once.
            s.isFlushed = true
            changed = true
            if let last = s.stream?.feed([Float](repeating: 0, count: 5 * Self.step), includeGuess: false).last { s.words = last.words }
        }
        speech = s
        let isEnd = s.quiet >= Self.end || now - s.from > Self.longest - 2 * 16_000
        guard changed || isEnd, let heard else { return [] }
        switch TalkOverPolicy.judge(heard, context) {
        case .takeOver:
            giveFloor()
            return [.takeOver]
        case .hush, .quiet:
            speech?.hushed = true
            softSince = nil
            let hush = Event.hush(isStop: WakeAndSTTManager.isExplicitStopIntent(heard.text, wakeWord: context.wakeWord))
            // More may follow "stop": it is over once they have been silent for a while.
            guard isEnd else { return s.hushed ? [] : [hush] }
            forget()
            return s.hushed ? [.quiet] : [hush, .quiet]
        case .wait, .ignore:
            guard isEnd else { return [] }
            // They asked for quiet and then said more: that is for Benson too.
            if s.hushed {
                giveFloor()
                return [.takeOver]
            }
            speech = nil
            let isKept = TalkOverPolicy.mayWait(heard, context)
            if isKept { keptFrom = keptFrom ?? s.from }
            let end = isKept ? Event.kept : .ignored(heard.text)
            guard softSince != nil else { return [end] }
            softSince = nil
            misses += 1
            return [.raise, end]
        }
    }
}
