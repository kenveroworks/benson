@preconcurrency import AVFoundation
import Foundation

/// What Benson plays, on the clock the microphone runs by: 16 kHz samples by the time they reach the speakers.
struct ReplyReference {
    private static let size = 1 << 17
    private var ring = [Float](repeating: 0, count: size)
    /// The position after the last sample known.
    private(set) var end: Int64 = 0

    static func position(_ seconds: Double) -> Int64 { Int64((seconds * 16_000).rounded()) }

    mutating func write(_ samples: [Float], at position: Int64) {
        // The same stream goes on: its clock and the host's agree to within a few samples, which the filter follows.
        let from = abs(position - end) <= 160 ? end : position
        if from > end { for p in max(end, from - Int64(Self.size))..<from { ring[Int(p) & (Self.size - 1)] = 0 } }
        for (i, s) in samples.enumerated() { ring[Int(from + Int64(i)) & (Self.size - 1)] = s }
        end = from + Int64(samples.count)
    }

    /// Silence where nothing was played.
    func read(from: Int64, count: Int) -> [Float] {
        (from..<from + Int64(count)).map { $0 < end && $0 >= end - Int64(Self.size) && $0 >= 0 ? ring[Int($0) & (Self.size - 1)] : 0 }
    }
}

/// Runs `TalkOverSession` beside the voice loop while Benson speaks. The microphone stays closed for everything else;
/// only this hears it, together with the exact samples Benson plays. Once a person has the floor, their speech goes on
/// to the voice loop from its first word, still without Benson's voice until the room is quiet.
final class TalkOverMonitor: @unchecked Sendable {
    static let shared = TalkOverMonitor()

    /// Without the played samples for this long, Benson is taken to be silent.
    private static let patience = 0.35
    /// After Benson's voice ends, the room and the speaker's delay still hold some of it.
    private static let echoEnds = 0.5

    private let queue = DispatchQueue(label: "benson.talk-over", qos: .userInitiated)
    private let lock = NSLock()

    // Under `lock`.
    private var isListening = false
    private var isHandingOver = false
    private var hearsSpeech = false
    private var hearsAnswer = false
    private var hearsLater = false
    private var inbox: [(samples: [Float], position: Int64)] = []
    private var reference = ReplyReference()
    private var onEvent: (@Sendable (TalkOverSession.Event) -> Void)?

    // Only on `queue`.
    private var session: TalkOverSession?
    private var sink: (@Sendable ([Float]) -> Void)?
    private var micAt: Int64?
    private var lastPlayed: Int64 = 0

    /// Only while Benson speaks in samples that come through `played`.
    var isOn: Bool { lock.withLock { isListening || isHandingOver } }
    var isGivingFloor: Bool { lock.withLock { isHandingOver } }
    /// Somebody is speaking over Benson, and it is not decided yet whether to Benson.
    var isUndecided: Bool { lock.withLock { isListening && hearsSpeech } }

    /// Starts listening for a reply; goes on if it is already. `makeStream` gives a recognizer of its own.
    func listen(
        makeStream: @escaping @Sendable () -> EarlybirdStream?,
        onEvent: @escaping @Sendable (TalkOverSession.Event) -> Void
    ) {
        guard let weights = TalkOverDetector.bundled else { return }
        let (wasGiven, isNew) = lock.withLock { () -> (Bool, Bool) in
            self.onEvent = onEvent
            defer {
                isListening = true
                isHandingOver = false
            }
            return (isHandingOver, !isListening)
        }
        queue.async { [self] in
            if wasGiven {
                // Benson speaks again: whoever had the floor has been heard.
                sink = nil
                session?.forget()
            }
            if session == nil { session = TalkOverSession(weights: weights, makeStream: makeStream) }
            if isNew { session?.beginReply() }
        }
    }

    func update(_ context: TalkOverPolicy.Context) {
        queue.async { [self] in
            // What was being said when the question came up does not answer it.
            if context.isConfirming, context.question != session?.context.question, !isGivingFloor {
                session?.forget()
                lock.withLock { (hearsAnswer, hearsLater) = (false, false) }
            }
            session?.context = context
        }
    }

    /// The sound output was opened anew: what the microphone hears of it has to be found again.
    func outputOpened() {
        queue.async { [self] in if !isGivingFloor { session = nil } }
    }

    /// The reply is over, or its voice gives no samples: nothing said from here on is this monitor's.
    func stop() {
        lock.withLock {
            isListening = false
            guard !isHandingOver else { return }
            hearsSpeech = false
            hearsAnswer = false
            hearsLater = false
            inbox.removeAll()
        }
        queue.async { [self] in
            guard !isGivingFloor else { return }
            session?.forget()
            micAt = nil
        }
    }

    /// What is being said right now does not count. What is said next does.
    func forgetSpeech() {
        queue.async { [self] in if !isGivingFloor { session?.forget() } }
    }

    /// Benson plays this, at this time on the host clock.
    func played(_ samples: [Float], at seconds: Double) {
        lock.withLock { reference.write(samples, at: ReplyReference.position(seconds)) }
    }

    /// What Benson played there, silence where it played nothing.
    func playedSamples(from position: Int64, count: Int) -> [Float] { lock.withLock { reference.read(from: position, count: count) } }

    /// The microphone heard this at this time. True: this monitor passes it on, and nothing else may.
    func hear(_ samples: [Float], at seconds: Double) -> Bool {
        let (isTaken, isOwner) = lock.withLock { () -> (Bool, Bool) in
            guard isListening || isHandingOver else { return (false, false) }
            inbox.append((samples, ReplyReference.position(seconds)))
            return (true, isHandingOver)
        }
        if isTaken { queue.async { [self] in work() } }
        return isOwner
    }

    /// Benson stops speaking. True: somebody had the floor, was still speaking or had said something a moment ago
    /// that waited for this, and their words come through `giveFloor`. While a question is open, what is undecided gets that far only when it is certainly a person's
    /// (`hearsAnswer`): it may be a scrap of Benson reading out "say yes to allow", and must never answer it.
    func endReply(isConfirming: Bool) -> Bool {
        let (answers, later) = lock.withLock { (hearsAnswer, hearsLater) }
        guard isGivingFloor || (isConfirming ? isUndecided && answers : isUndecided || later) else {
            stop()
            return false
        }
        claimFloor()
        return true
    }

    /// The person has the floor: from now on what the microphone hears goes through this monitor alone, until the room
    /// is quiet. It is kept until `giveFloor`.
    func claimFloor() {
        lock.withLock {
            isHandingOver = true
            isListening = false
        }
    }

    /// Passes the person's speech on to `sink`, from its first word. Once Benson's voice has died away, `hear` returns
    /// false again.
    func giveFloor(to sink: @escaping @Sendable ([Float]) -> Void) {
        queue.async { [self] in
            guard isGivingFloor else { return }
            self.sink = sink
            if session?.hasFloor != true { session?.giveFloor() }
            work()
        }
    }

    /// For tests: everything given so far has been worked through.
    func finishWork() { queue.sync { work() } }

    private func work() {
        while true {
            // The played samples of the same moment may be a little behind.
            let next: (mic: [Float], played: [Float], position: Int64, isPlaying: Bool)? = lock.withLock {
                guard let first = inbox.first else { return nil }
                let newest = inbox[inbox.count - 1]
                let waited = Double(newest.position + Int64(newest.samples.count) - first.position) / 16_000
                let expected = micAt ?? first.position
                // A gap in the microphone's time means it stopped; a few samples are only its clock.
                let from = abs(first.position - expected) <= 160 ? expected : first.position
                guard reference.end >= from + Int64(first.samples.count) || waited >= Self.patience else { return nil }
                inbox.removeFirst()
                let own = reference.read(from: from, count: first.samples.count)
                return (first.samples, own, from, own.contains { abs($0) > 1e-4 })
            }
            guard let next, session != nil else { break }
            micAt = next.position + Int64(next.mic.count)
            if next.isPlaying { lastPlayed = micAt ?? 0 }
            let events = session?.process(mic: next.mic, played: next.played) ?? []
            let undecided = session?.hearsSpeech ?? false, answering = session?.hearsAnswer ?? false, later = session?.hearsLater ?? false
            let handler = lock.withLock { () -> (@Sendable (TalkOverSession.Event) -> Void)? in
                hearsSpeech = undecided
                hearsAnswer = answering
                hearsLater = later
                return isListening ? onEvent : nil
            }
            for event in events { handler?(event) }
            if let sink, let audio = session?.takeFloor(), !audio.isEmpty { sink(audio) }
        }
        guard let sink, let at = micAt, Double(at - lastPlayed) / 16_000 >= Self.echoEnds else { return }
        // Benson's voice has died away. The last of the filtered audio, then the microphone itself.
        let isDone = lock.withLock { () -> Bool in
            guard inbox.isEmpty else { return false }
            let rest = session?.endFloor() ?? []
            if !rest.isEmpty { sink(rest) }
            isHandingOver = false
            hearsSpeech = false
            hearsLater = false
            return true
        }
        guard isDone else { return }
        self.sink = nil
        micAt = nil
    }
}

/// Any microphone or engine format to 16 kHz mono, one buffer after the other.
final class SixteenKilohertz: @unchecked Sendable {
    private static let format = AVAudioFormat(standardFormatWithSampleRate: 16_000, channels: 1)!
    private let lock = NSLock()
    private var converter: AVAudioConverter?

    func samples(of buffer: AVAudioPCMBuffer) -> [Float] {
        lock.withLock {
            guard buffer.frameLength > 0 else { return [] }
            if converter?.inputFormat != buffer.format { converter = AVAudioConverter(from: buffer.format, to: Self.format) }
            let room = AVAudioFrameCount(Double(buffer.frameLength) * 16_000 / max(1, buffer.format.sampleRate)) + 64
            guard let converter, let out = AVAudioPCMBuffer(pcmFormat: Self.format, frameCapacity: room) else { return [] }
            nonisolated(unsafe) var isGiven = false
            nonisolated(unsafe) let input = buffer
            var error: NSError?
            converter.convert(to: out, error: &error) { _, status in
                status.pointee = isGiven ? .noDataNow : .haveData
                defer { isGiven = true }
                return isGiven ? nil : input
            }
            guard error == nil, out.frameLength > 0, let p = out.floatChannelData?[0] else { return [] }
            return Array(UnsafeBufferPointer(start: p, count: Int(out.frameLength)))
        }
    }

    static func seconds(_ time: AVAudioTime) -> Double {
        time.isHostTimeValid ? AVAudioTime.seconds(forHostTime: time.hostTime) : ProcessInfo.processInfo.systemUptime
    }
}
