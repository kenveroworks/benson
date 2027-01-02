@preconcurrency import AVFoundation
import Foundation

/// What the live model gets to hear. While it speaks, the microphone hears its voice too, and it would stop for itself: that
/// is taken out (`TalkOverListener`), and only what is a person's goes through.
struct LiveEar {
    static let block = TalkOverListener.block
    /// Score from which somebody may be speaking, and below which they have stopped. As in `TalkOverSession`.
    private static let speaks: Float = 2, isSilent: Float = 0.5
    /// Blocks in a row until it counts, longer while Benson still learns what the speakers sound like: 80 and 190 ms.
    private static let fewest = 5, fewestAtFirst = 12
    /// Blocks of silence until it is over: 0.5 s.
    private static let end = 32
    /// Goes along from before that, for the first word: 0.5 s.
    private static let before = 32
    /// The room still holds some of the voice after it ends.
    private static let echoEnds = 8_000

    private var listener: TalkOverListener
    private var sincePlayed = Int.max / 2
    private var isFiltering = false
    private var kept: [Float] = []
    private var loud = 0, quiet = 0
    private(set) var isOpen = false

    init(weights: TalkOverDetector.Weights) { listener = TalkOverListener(weights: weights) }

    /// Both of the same stretch of time, 16 kHz.
    mutating func hear(_ mic: [Float], played: [Float]) -> [Float] {
        let isPlaying = played.contains { abs($0) > 1e-4 }
        sincePlayed = isPlaying ? 0 : min(sincePlayed, Int.max / 2) + mic.count
        guard isPlaying || sincePlayed < Self.echoEnds else {
            defer { (isFiltering, isOpen, loud, quiet, kept) = (false, false, 0, 0, []) }
            return isFiltering && isOpen ? listener.rest + mic : mic
        }
        isFiltering = true
        let out = listener.process(mic: mic, played: played)
        var sound: [Float] = []
        for (i, score) in out.scores.enumerated() {
            let block = Array(out.clean[i * Self.block..<(i + 1) * Self.block])
            if isOpen {
                sound += block
                quiet = score > Self.isSilent ? 0 : quiet + 1
                if quiet >= Self.end { (isOpen, loud) = (false, 0) }
                continue
            }
            kept = kept.suffix((Self.before - 1) * Self.block) + block
            loud = score > Self.speaks ? loud + 1 : 0
            if loud >= (listener.isNew ? Self.fewestAtFirst : Self.fewest) {
                (isOpen, quiet) = (true, 0)
                sound += kept
                kept = []
            } else {
                sound += [Float](repeating: 0, count: Self.block)
            }
        }
        return sound
    }
}

/// Brings the microphone and what Live plays together, and hands on what the model gets to hear: 16-bit samples, 24 kHz.
final class LiveHearing: @unchecked Sendable {
    /// Without the played samples for this long, nothing was played. Longer before the first ones of an answer: the sound
    /// output may only just be opening.
    private static let patience = 0.35, patienceAtFirst = 1.0

    private let queue = DispatchQueue(label: "benson.live-hearing", qos: .userInitiated)
    private let lock = NSLock()
    private let out: @Sendable (Data) -> Void

    // Under `lock`.
    private var inbox: [(samples: [Float], position: Int64)] = []
    private var reference = ReplyReference()
    private var isDeaf = false
    private var hasEcho = true
    private var speaksUntil: Int64 = 0
    /// Since when its voice has been coming out of the speakers. Nil: it is silent.
    private var speaksSince: Int64?
    private var silence = 0

    // Only on `queue`.
    private var ear: LiveEar?
    private var micAt: Int64?
    private let faster = Resampler(from: 16_000, to: Double(LiveMessage.rate))

    init(weights: TalkOverDetector.Weights? = TalkOverDetector.bundled, out: @escaping @Sendable (Data) -> Void) {
        ear = weights.map(LiveEar.init)
        self.out = out
    }

    /// Muted, or a question is open: the model hears silence.
    func setDeaf(_ isDeaf: Bool) { lock.withLock { self.isDeaf = isDeaf } }

    /// With headphones the microphone does not hear what is played, so there is nothing to take out.
    func setHasEcho(_ hasEcho: Bool) { lock.withLock { self.hasEcho = hasEcho } }

    /// Its voice begins, or is over. What is played at a moment is known a little later than what the microphone heard then. So
    /// while it speaks the microphone waits for that, or the model would hear its own first word and stop for itself.
    func setSpeaks(_ speaks: Bool, at seconds: Double) {
        let now = ReplyReference.position(seconds)
        lock.withLock {
            if !speaks, speaksSince != nil { speaksUntil = max(speaksUntil, now) }
            speaksSince = speaks ? speaksSince ?? now : nil
        }
    }

    /// For so many seconds the model has been given nothing but silence.
    var silentFor: Double { lock.withLock { Double(silence) / 16_000 } }

    func played(_ samples: [Float], at seconds: Double) {
        lock.withLock {
            guard hasEcho else { return }
            reference.write(samples, at: ReplyReference.position(seconds))
            if samples.contains(where: { abs($0) > 1e-4 }) { speaksUntil = reference.end }
        }
    }

    func hear(_ samples: [Float], at seconds: Double) {
        guard !samples.isEmpty else { return }
        lock.withLock { inbox.append((samples, ReplyReference.position(seconds))) }
        queue.async { [self] in work() }
    }

    /// For tests: everything given so far has been worked through, also what waits for the played samples if this is the end.
    func finishWork(isLast: Bool = true) { queue.sync { work(isLast: isLast) } }

    private func work(isLast: Bool = false) {
        while true {
            let next: (mic: [Float], played: [Float], isDeaf: Bool)? = lock.withLock {
                guard let first = inbox.first else { return nil }
                let newest = inbox[inbox.count - 1]
                let waited = Double(newest.position + Int64(newest.samples.count) - first.position) / 16_000
                let expected = micAt ?? first.position
                // A gap in the microphone's time means it stopped; a few samples are only its clock.
                let from = abs(first.position - expected) <= 160 ? expected : first.position
                let end = from + Int64(first.samples.count)
                // While it speaks, what it plays at this moment may still be on its way here.
                let mayPlay = hasEcho && (speaksSince != nil || from - speaksUntil < 16_000)
                let patience = speaksSince.map { reference.end < $0 } == true ? Self.patienceAtFirst : Self.patience
                guard isLast || !mayPlay || reference.end >= end || waited >= patience else { return nil }
                inbox.removeFirst()
                micAt = end
                return (first.samples, reference.read(from: from, count: first.samples.count), isDeaf)
            }
            guard let next else { return }
            let heard = ear?.hear(next.mic, played: next.played) ?? next.mic
            let isSilent = next.isDeaf || !heard.contains { $0 != 0 }
            lock.withLock { silence = isSilent ? silence + next.mic.count : 0 }
            let sound = faster.samples(next.isDeaf ? [Float](repeating: 0, count: heard.count) : heard)
            if !sound.isEmpty { out(Self.bytes(sound)) }
        }
    }

    static func bytes(_ samples: [Float]) -> Data {
        samples.map { Int16(max(-1, min(1, $0)) * 32_767).littleEndian }.withUnsafeBytes { Data($0) }
    }
}

/// Mono samples from one rate to another, one piece after the other.
final class Resampler {
    private let converter: AVAudioConverter?
    private let from: AVAudioFormat, to: AVAudioFormat

    init(from: Double, to: Double) {
        self.from = AVAudioFormat(standardFormatWithSampleRate: from, channels: 1)!
        self.to = AVAudioFormat(standardFormatWithSampleRate: to, channels: 1)!
        converter = AVAudioConverter(from: self.from, to: self.to)
    }

    func samples(_ samples: [Float]) -> [Float] {
        guard !samples.isEmpty, let converter, let input = AVAudioPCMBuffer(pcmFormat: from, frameCapacity: AVAudioFrameCount(samples.count)),
              let out = AVAudioPCMBuffer(pcmFormat: to, frameCapacity: AVAudioFrameCount(Double(samples.count) * to.sampleRate / from.sampleRate) + 64),
              let place = input.floatChannelData?[0] else { return [] }
        samples.withUnsafeBufferPointer { place.update(from: $0.baseAddress!, count: $0.count) }
        input.frameLength = AVAudioFrameCount(samples.count)
        nonisolated(unsafe) var isGiven = false
        nonisolated(unsafe) let given = input
        converter.convert(to: out, error: nil) { _, status in
            status.pointee = isGiven ? .noDataNow : .haveData
            defer { isGiven = true }
            return isGiven ? nil : given
        }
        guard let p = out.floatChannelData?[0] else { return [] }
        return Array(UnsafeBufferPointer(start: p, count: Int(out.frameLength)))
    }
}
