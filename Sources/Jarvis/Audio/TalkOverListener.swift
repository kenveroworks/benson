import Accelerate
import Foundation

/// Hears a person over Benson's own voice. Fed the microphone and what Benson plays (the exact samples, so no other
/// app's sound and no permission) of the same stretch of time, 16 kHz: finds how far the microphone runs behind,
/// takes Benson's voice out with `EchoPathFilter`, and lets `TalkOverDetector` say when somebody speaks.
struct TalkOverListener {
    static let block = EchoPathFilter.block
    /// The filter starts this much before the delay found, for the sound that takes a shorter way.
    private static let margin = 160
    private static let sharpEnough: Float = 12
    /// This much of Benson's voice played and none of it in the microphone: headphones, or a speaker elsewhere.
    static let noEchoAfter = 40_000
    private static let keep = EchoDelayFinder.window + 6_400

    struct Output {
        /// The microphone without Benson's voice, in whole blocks. Comes late until the delay is known: up to 2.5 s
        /// the first time, never after.
        var clean: [Float] = []
        /// One score per block, see `TalkOverDetector.Result`.
        var scores: [Float] = []
        #if TALK_OVER_SCENES
        /// What the detector learns from: see scripts/talk_over.
        var linear: [Float] = []
        var inputs: [[Float]] = []
        #endif
    }

    private let weights: TalkOverDetector.Weights
    private var detector: TalkOverDetector
    private var filter = EchoPathFilter(channels: 1)
    private var mask = TalkOverMask()
    /// Blocks out of the filter that wait for the network, which looks this far ahead.
    private var waiting: [[Float]]
    /// Nil until it is known.
    private(set) var lag: Int?
    /// The echo itself was heard, so `lag` is more than a guess.
    private(set) var hearsItself = false
    private var mic: [Float] = []
    private var played: [Float] = []
    private var done = 0
    private var sinceLook = 0
    private var loudPlayed = 0
    private var otherLag: Int?
    /// Sound of Benson's the filter has learned from.
    private var learned = 0
    /// The filter has heard too little of Benson yet to take all of it out.
    var isNew: Bool { learned < 48_000 }

    init(weights: TalkOverDetector.Weights) {
        self.weights = weights
        detector = TalkOverDetector(weights)
        waiting = Self.silence(weights)
    }

    /// How far `clean` runs behind the microphone, in blocks: the network's look ahead and the mask's overlap.
    var delay: Int { weights.ahead + 1 }

    private static func silence(_ weights: TalkOverDetector.Weights) -> [[Float]] {
        Array(repeating: [Float](repeating: 0, count: block), count: weights.ahead)
    }

    mutating func process(mic newMic: [Float], played newPlayed: [Float]) -> Output {
        mic += newMic
        played += newPlayed
        sinceLook += newMic.count
        var level: Float = 0
        vDSP_measqv(newPlayed, 1, &level, vDSP_Length(newPlayed.count))
        if level > 1e-6 { loudPlayed += newPlayed.count }
        if sinceLook >= (hearsItself ? 16_000 : 4_000), mic.count >= 12_000, loudPlayed >= 8_000 {
            sinceLook = 0
            look()
        }
        if lag == nil, loudPlayed >= Self.noEchoAfter { begin(at: 0) }
        // Nothing of Benson's to wait for.
        let out = lag == nil && loudPlayed > 0 ? Output() : drain()
        let extra = min(done, mic.count - Self.keep)
        if extra > 0 {
            mic.removeFirst(extra)
            played.removeFirst(extra)
            done -= extra
        }
        return out
    }

    /// What the microphone heard that is not in `clean` yet, as it is: for going back to the microphone itself once
    /// Benson is silent, without losing or repeating anything.
    var rest: [Float] { Array(mic[max(0, done - delay * Self.block)...]) }

    private mutating func drain() -> Output {
        var out = Output()
        while done + Self.block <= mic.count {
            let m = Array(mic[done..<done + Self.block])
            let own = piece(at: done)
            let b = filter.process(mic: m, played: [own])
            if own.contains(where: { abs($0) > 1e-3 }) { learned += Self.block }
            let s = filter.forward([Float](repeating: 0, count: Self.block) + m)
            var power = [Float](repeating: 0, count: EchoPathFilter.bins)
            for i in 1..<EchoPathFilter.bins { power[i] = s.re[i] * s.re[i] + s.im[i] * s.im[i] }
            let r = detector.judge(mic: power, b, learned: learned)
            out.scores.append(r.score)
            #if TALK_OVER_SCENES
            out.linear += b.clean
            out.inputs.append(detector.lastInputs)
            #endif
            waiting.append(b.clean)
            out.clean += mask.apply(r.gains, to: waiting.removeFirst(), using: filter)
            done += Self.block
        }
        return out
    }

    private func piece(at start: Int) -> [Float] {
        let from = start - (lag ?? 0)
        if from >= 0 { return Array(played[from..<from + Self.block]) }
        let missing = min(Self.block, -from)
        return [Float](repeating: 0, count: missing) + played[0..<Self.block - missing]
    }

    private mutating func look() {
        let n = min(mic.count, EchoDelayFinder.window)
        guard let found = EchoDelayFinder.find(mic: Array(mic.suffix(n)), played: Array(played.suffix(n))),
              found.sharpness >= Self.sharpEnough else { return }
        let new = max(0, found.lag - Self.margin)
        guard let lag, hearsItself else {
            hearsItself = true
            begin(at: new)
            return
        }
        // Within the filter's reach it follows by itself. Outside it, twice in a row: the output has changed.
        guard new < lag - Self.margin / 2 || new > lag + 1_600 else { otherLag = nil; return }
        if let otherLag, abs(otherLag - new) < 160 {
            self.otherLag = nil
            begin(at: new)
        } else {
            otherLag = new
        }
    }

    /// A new filter, taught by the sound already heard. What was not given out yet is gone through again after that,
    /// so somebody who spoke before the delay was known is still heard.
    private mutating func begin(at new: Int) {
        lag = new
        filter = EchoPathFilter(channels: 1)
        mask = TalkOverMask()
        waiting = Self.silence(weights)
        detector = TalkOverDetector(weights)
        learned = 0
        let whole = mic.count / Self.block * Self.block
        var i = done % Self.block
        while i + Self.block <= whole {
            _ = filter.process(mic: Array(mic[i..<i + Self.block]), played: [piece(at: i)])
            i += Self.block
        }
    }
}
