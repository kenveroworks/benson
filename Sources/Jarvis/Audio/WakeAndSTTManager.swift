import Accelerate
import AppKit
@preconcurrency import AVFoundation
import Combine
import CoreAudio
import Darwin
import Foundation
import os
@preconcurrency import Speech

private final class AudioConverterOnceFlag: @unchecked Sendable {
    var provided = false
}

/// Power-of-2 lock-free-math 16 kHz mono Int16 circular ring buffer (`262_144` samples = ~16.38s, 512 KB)
/// using bitmask wrap (`& mask`) and contiguous `memcpy` reads/writes (zero `%` modulo, zero per-sample bounds checks).
public struct PowerOfTwoPCMRingBuffer: Sendable {
    public static let defaultCapacity: Int = 262_144 // 2^18 (~16.384s at 16 kHz)

    public let capacity: Int
    public let mask: Int
    private var storage: [Int16]
    public private(set) var totalWritten: Int64 = 0

    public init(capacity: Int = defaultCapacity) {
        // Round up to next power of 2 (minimum 16) so `& mask` is always exact.
        var cap = max(16, capacity)
        if (cap & (cap - 1)) != 0 {
            var p = 16
            while p < cap { p <<= 1 }
            cap = p
        }
        self.capacity = cap
        self.mask = cap - 1
        self.storage = [Int16](repeating: 0, count: cap)
    }

    public mutating func write(_ src: UnsafePointer<Int16>, count: Int) {
        guard count > 0 else { return }
        // If a single write exceeds capacity, keep only the newest `capacity` samples
        let effectiveSrc: UnsafePointer<Int16>
        let effectiveCount: Int
        if count >= capacity {
            effectiveSrc = src.advanced(by: count - capacity)
            effectiveCount = capacity
            totalWritten += Int64(count - capacity)
        } else {
            effectiveSrc = src
            effectiveCount = count
        }

        let startIdx = Int(totalWritten) & mask
        let firstPart = min(effectiveCount, capacity - startIdx)
        let secondPart = effectiveCount - firstPart
        let sampleBytes = MemoryLayout<Int16>.stride

        storage.withUnsafeMutableBufferPointer { dstBuf in
            guard let dstBase = dstBuf.baseAddress else { return }
            _ = memcpy(dstBase.advanced(by: startIdx), effectiveSrc, firstPart * sampleBytes)
            if secondPart > 0 {
                _ = memcpy(dstBase, effectiveSrc.advanced(by: firstPart), secondPart * sampleBytes)
            }
        }
        totalWritten += Int64(effectiveCount)
    }

    public mutating func write(_ samples: [Int16]) {
        samples.withUnsafeBufferPointer { buf in
            guard let base = buf.baseAddress else { return }
            write(base, count: buf.count)
        }
    }

    public func read(from rawStart: Int64, to rawEnd: Int64, earliestBound: Int64 = 0) -> [Int16] {
        let end = min(rawEnd, totalWritten)
        let earliestAvailable = max(earliestBound, max(0, end - Int64(capacity)))
        let start = max(earliestAvailable, rawStart)
        let count = Int(max(0, end - start))
        guard count > 0 else { return [] }

        let startIdx = Int(start) & mask
        let firstPart = min(count, capacity - startIdx)
        let secondPart = count - firstPart
        let sampleBytes = MemoryLayout<Int16>.stride

        return Array<Int16>(unsafeUninitializedCapacity: count) { outBuf, initializedCount in
            guard let outBase = outBuf.baseAddress else {
                initializedCount = 0
                return
            }
            storage.withUnsafeBufferPointer { srcBuf in
                guard let srcBase = srcBuf.baseAddress else {
                    initializedCount = 0
                    return
                }
                _ = memcpy(outBase, srcBase.advanced(by: startIdx), firstPart * sampleBytes)
                if secondPart > 0 {
                    _ = memcpy(outBase.advanced(by: firstPart), srcBase, secondPart * sampleBytes)
                }
                initializedCount = count
            }
        }
    }
}

/// What the audio thread reports to the voice loop, off the main actor.
struct AudioTapCallbacks: Sendable {
    let onLevel: @Sendable (Float) -> Void
    let onAcousticSilence: @Sendable (Int) -> Void
    let onSpeechResumed: @Sendable () -> Void
    let onEarlybirdIdleSilence: @Sendable () -> Void
}

/// Lock-protected, completely nonisolated holder for the active recognition pipeline,
/// anti-aliased `AVAudioConverter` power-of-2 16 kHz mono Int16 ring buffer (131 s), and hysteresis RMS acoustic VAD
/// so CoreAudio's realtime tap NEVER touches `@MainActor` or allocates per callback.
final class AudioRequestBox: @unchecked Sendable {
    private let lock = NSLock()
    private let converterOnce = AudioConverterOnceFlag()
    private var request: SFSpeechAudioBufferRecognitionRequest?
    private var modernFeed: (@Sendable (AVAudioPCMBuffer) -> Void)?
    private var earlybirdFeed: (@Sendable ([Int16]) -> Void)?
    private var speechEnhancer: SpeechEnhancerController?
    private var earlybirdGateOpen: Bool = false
    private var earlybirdTrailingLeft: Int = 0
    private var lastEarlybirdFedCursor: Int64 = 0
    private var emittedIdleResetForSilence: Bool = false
    private var isMutedForTTS: Bool = false
    private var isClosed = false
    private var isCommandActiveGate: Bool = false
    private var lastMeterUpdate: CFAbsoluteTime = 0
    private var lastEmittedMeterLevel: Float = 0
    private var ambientFloorRMS: Float = 0.0012
    private var hpPrevIn: Float = 0
    private var hpPrevOut: Float = 0
    private var speechActive: Bool = false
    private var lastSpeechAt: CFAbsoluteTime = 0
    private var lastRmsSpeechAt: CFAbsoluteTime = 0
    private var prevSileroVoiceActive: Bool = false
    private var pause = PauseReport()

    // Persistent anti-aliased converter + pre-allocated scratch buffers (native format -> 16 kHz mono Int16)
    private let pcm16Format = AVAudioFormat(commonFormat: .pcmFormatInt16, sampleRate: 16_000, channels: 1, interleaved: true)!
    private var pcm16Converter: AVAudioConverter?
    private var pcm16Scratch: AVAudioPCMBuffer?
    private var hpFloatScratch: [Float] = [Float](repeating: 0, count: 4096)
    private var hpInt16Scratch: [Int16] = [Int16](repeating: 0, count: 4096)
    private var enhancedFloatScratch: [Float] = []
    private var enhancerGeneration: UInt64 = 0

    // Two 16 kHz mono Int16 rings written in lockstep (same cursors), 131 s each (4 MB): a long request that goes on after a
    // pause is heard again from its first word.
    // - `pcmRing`: the high-passed (and, while it cancels speaker echo, enhanced) audio that wake detection, voice
    //   activity, Voice ID and the live preview hear.
    // - `recognitionRing`: what the speech engines transcribe: the converter's output with no high-pass and no gain,
    //   as in the owner's dictation recipe. Only while the speech enhancer is actually removing far-end audio does it
    //   hold the enhanced audio instead (echo handling needs it there too).
    private var pcmRing = PowerOfTwoPCMRingBuffer(capacity: AudioRequestBox.ringCapacity)
    private var recognitionRing = PowerOfTwoPCMRingBuffer(capacity: AudioRequestBox.ringCapacity)
    static let ringCapacity = 2_097_152
    /// Audio kept before the detected speech onset (600 ms, at least the 400 ms that quiet first consonants and a
    /// late Silero onset need).
    static let onsetPreRollSamples: Int64 = 9_600
    private var commandStartCursor: Int64 = 0
    private var lastSpeechOnsetCursor: Int64 = 0
    private var muteEndCursor: Int64 = 0
    private var lastCommittedCursor: Int64 = 0
    /// A command was handed over, and nobody has spoken since.
    private var isQuietSinceCommit = false
    /// Where the sound of the current utterance begins. `lastSpeechOnsetCursor` is a little before it.
    private var speechBeganCursor: Int64 = 0
    private var confirmationStartCursor: Int64 = 0
    /// Recording through a reply's echo tail: the rings keep the microphone, nothing reacts to it.
    private var isRecordingEchoTail: Bool = false
    private var echoTailStartCursor: Int64?
    /// Ring cursor at the end of the last chunk the voice detector called speech.
    private var lastSpeechEndCursor: Int64 = 0
    /// Who is in front of the microphone (`SpeechLoudness`).
    private var loudness = LoudnessTrack()
    private var frontVoice = FrontVoice()
    /// The level below which the command under way pauses, and when it was last worked out.
    private var pauseBelow: (rms: Float, at: Int64) = (0, 0)
    private var lastVoiceInFrontCursor: Int64 = 0
    private var lastVoiceInFrontAt: CFAbsoluteTime = 0
    private var somebodyElseCursor: Int64 = 0
    /// Where the last speech ends that was too quiet for the command, but may be the end of its last word.
    private var softEndCursor: Int64 = 0
    private var louderVoiceCursor: Int64 = 0
    /// Its first sound is softer than that.
    private static let beforeLouderVoice: Int64 = 4_800
    /// Earlybird gets everything from `lastEarlybirdFedCursor` on with the next chunk.
    private var earlybirdCatchesUp = false
    /// Hears the microphone while Benson speaks, when nothing else does.
    private let talkOver = TalkOverMonitor.shared
    private let talkOverInput = SixteenKilohertz()

    /// The microphone is opened, or changed: nothing from before counts as part of what is said now. The converter follows
    /// the format of the first sound.
    func beginRecording() {
        lock.withLock {
            pcm16Converter = nil
            hpPrevIn = 0
            hpPrevOut = 0
            lastEmittedMeterLevel = 0
            ambientFloorRMS = 0.0012
            speechActive = false
            lastSpeechAt = 0
            lastRmsSpeechAt = 0
            prevSileroVoiceActive = false
            pause = PauseReport()
            earlybirdGateOpen = false
            earlybirdTrailingLeft = 0
            lastEarlybirdFedCursor = pcmRing.totalWritten
            lastCommittedCursor = pcmRing.totalWritten
            confirmationStartCursor = pcmRing.totalWritten
            enhancerGeneration &+= 1
            emittedIdleResetForSilence = false
        }
    }

    func setCommandActive(_ active: Bool) {
        lock.withLock {
            isCommandActiveGate = active
        }
    }

    func resetVAD() {
        lock.withLock {
            speechActive = false
            lastSpeechAt = 0
            lastRmsSpeechAt = 0
            prevSileroVoiceActive = false
            pause = PauseReport()
            lastSpeechOnsetCursor = max(muteEndCursor, lastCommittedCursor)
        }
    }

    func setEarlybirdFeed(_ handler: (@Sendable ([Int16]) -> Void)?) {
        lock.withLock {
            earlybirdFeed = handler
            earlybirdGateOpen = false
            earlybirdTrailingLeft = 0
            lastEarlybirdFedCursor = pcmRing.totalWritten
            lastCommittedCursor = pcmRing.totalWritten
            emittedIdleResetForSilence = false
        }
    }

    func resetEarlybirdGate() {
        lock.withLock {
            earlybirdGateOpen = false
            earlybirdTrailingLeft = 0
            lastEarlybirdFedCursor = pcmRing.totalWritten
            emittedIdleResetForSilence = false
        }
    }

    /// Confirms the dormant gate is still closed and the 1.6s idle-reset latch is still armed
    /// before resetting Earlybird's KV cache. Keeps `emittedIdleResetForSilence = true` and leaves
    /// `lastEarlybirdFedCursor` at the end of the closed trailing window so idle silence triggers
    /// only ONE reset instead of resetting every 20 ms and wiping the 550 ms speech-onset pre-roll.
    func resetEarlybirdGateIfIdle() -> Bool {
        lock.withLock {
            guard !isCommandActiveGate, !earlybirdGateOpen, emittedIdleResetForSilence else {
                return false
            }
            earlybirdTrailingLeft = 0
            return true
        }
    }

    var isMuted: Bool { lock.withLock { isMutedForTTS } }

    /// The user muted the microphone: nothing gets in from now on, while what was said before is still being written down.
    func setClosed(_ closed: Bool) { lock.withLock { isClosed = closed } }
    /// No command reaches back further than this: the end of the last reply that was spoken.
    var floorCursor: Int64 { lock.withLock { muteEndCursor } }

    /// `keepsEchoTail`: false when somebody spoke over the reply, whose words come from `takeFloor` instead.
    func setMuted(_ muted: Bool, keepsEchoTail: Bool = true) {
        lock.withLock {
            isMutedForTTS = muted
            lastEmittedMeterLevel = 0
            enhancerGeneration &+= 1
            speechActive = false
            lastSpeechAt = 0
            lastRmsSpeechAt = 0
            prevSileroVoiceActive = false
            pause = PauseReport()
            earlybirdGateOpen = false
            earlybirdTrailingLeft = 0
            let tailStart = keepsEchoTail ? echoTailStartCursor : nil
            isRecordingEchoTail = false
            echoTailStartCursor = nil
            if !muted {
                // Post-reply commands never reach back across the mute gap into Benson's own voice. When the echo
                // tail was recorded, the floor is where the reply's audio ended (plus the speaker's output latency),
                // so a command started during the tail keeps its first word ("go to YouTube", not "to YouTube").
                let now = pcmRing.totalWritten
                let floor = WakeAndSTTManager.unmuteFloorCursor(now: now, echoTailStart: tailStart)
                if tailStart == nil {
                    hpPrevIn = 0
                    hpPrevOut = 0
                }
                muteEndCursor = floor
                lastCommittedCursor = floor
                lastSpeechOnsetCursor = floor
                lastEarlybirdFedCursor = now
                confirmationStartCursor = floor
                emittedIdleResetForSilence = false
            }
        }
    }

    /// The reply's audio has ended: until the microphone opens again, keep recording into the rings (nothing
    /// listens to it), so speech that starts during the echo tail is not lost.
    func beginEchoTail() {
        lock.withLock {
            guard isMutedForTTS, !isRecordingEchoTail else { return }
            isRecordingEchoTail = true
            echoTailStartCursor = pcmRing.totalWritten
        }
    }

    /// Stamp the current ring-buffer position after a command finishes/cancels so the next
    /// command's pre-roll never reaches back into prior-command audio (even when TTS replies are off).
    func markCommandCommitted() {
        lock.withLock {
            lastCommittedCursor = max(lastCommittedCursor, pcmRing.totalWritten)
            isQuietSinceCommit = true
            if lastSpeechOnsetCursor < lastCommittedCursor {
                lastSpeechOnsetCursor = lastCommittedCursor
            }
        }
    }

    /// Unprocessed audio of the current command, from its start (pre-roll included) to its end so far.
    func snapshotRecognitionAudio() -> [Int16] {
        lock.withLock {
            recognitionRing.read(from: commandStartCursor, to: userSpokeUntilLocked(), earliestBound: muteEndCursor)
        }
    }

    /// The same for a command that began at `startCursor`, with what goes on with it.
    func snapshotJoinedAudio(from startCursor: Int64) -> [Int16] {
        lock.withLock {
            recognitionRing.read(from: startCursor, to: userSpokeUntilLocked(), earliestBound: muteEndCursor)
        }
    }

    /// Whether somebody else has talked on since the user's last sound.
    var othersTalkedOn: Bool { lock.withLock { othersTalkedOnLocked } }
    private var othersTalkedOnLocked: Bool { somebodyElseCursor > max(lastVoiceInFrontCursor, commandStartCursor) }

    /// Where the command's audio ends: now, or a moment after the user's last sound when somebody else has talked on since.
    func userSpokeUntil() -> Int64 { lock.withLock { userSpokeUntilLocked() } }
    private func userSpokeUntilLocked() -> Int64 {
        let now = pcmRing.totalWritten
        return othersTalkedOnLocked && lastVoiceInFrontCursor > commandStartCursor ? min(now, lastVoiceInFrontCursor + 4_800) : now
    }

    func loudness(from: Int64, to: Int64) -> Float { lock.withLock { loudness.loudness(from: from, to: to) } }

    /// Whether what this command's audio ends with is somebody else, by how loud it is.
    var endsWithSomebodyElse: Bool {
        lock.withLock { loudness.endsWithSomebodyElse(from: commandStartCursor, to: pcmRing.totalWritten) }
    }

    /// Earlybird hears everything from `cursor` on again. `restart` runs under the lock, so that no newer sound comes
    /// in between. `forgetEarlier`: nothing from before it is used any more. Not when a command just ended there: what
    /// is said now may belong to it, and then the two are heard again as one.
    func listenAfresh(from cursor: Int64, forgetEarlier: Bool, restart: () -> Void) {
        lock.withLock {
            restart()
            if forgetEarlier { muteEndCursor = max(muteEndCursor, cursor) }
            lastSpeechOnsetCursor = max(lastSpeechOnsetCursor, cursor)
            lastEarlybirdFedCursor = max(muteEndCursor, cursor)
            earlybirdCatchesUp = true
            earlybirdGateOpen = true
            earlybirdTrailingLeft = 7_200
            emittedIdleResetForSilence = false
        }
    }

    /// One stretch of the command: the user's, where others were talking around it.
    func snapshotRecognitionAudio(within part: Range<Int64>) -> [Int16] {
        lock.withLock {
            recognitionRing.read(from: part.lowerBound, to: min(part.upperBound, recognitionRing.totalWritten), earliestBound: muteEndCursor)
        }
    }

    func snapshotAudio(within part: Range<Int64>) -> [Int16] {
        lock.withLock { readRingSliceLocked(from: part.lowerBound, to: min(part.upperBound, pcmRing.totalWritten)) }
    }

    /// These stretches, one right behind the other.
    func snapshotAudio(within parts: [Range<Int64>]) -> [Int16] { parts.flatMap { snapshotAudio(within: $0) } }

    /// Unprocessed audio from `startCursor` to now.
    func snapshotRecognitionAudio(from startCursor: Int64) -> [Int16] {
        lock.withLock {
            recognitionRing.read(from: startCursor, to: recognitionRing.totalWritten, earliestBound: muteEndCursor)
        }
    }

    /// Unprocessed audio since the question, at most the last `maxSeconds`.
    func snapshotAnswerAudio(maxSeconds: Double) -> (start: Int64, samples: [Int16]) {
        lock.withLock {
            let end = recognitionRing.totalWritten
            let start = max(muteEndCursor, lastCommittedCursor, confirmationStartCursor, end - Int64(maxSeconds * 16_000), 0)
            return (start, recognitionRing.read(from: start, to: end, earliestBound: muteEndCursor))
        }
    }

    /// Where the answer to the question can begin: after the question itself, and after what was said and taken since.
    func answerStartCursor() -> Int64 {
        lock.withLock { max(muteEndCursor, lastCommittedCursor, confirmationStartCursor) }
    }

    func currentCommandStartCursor() -> Int64 {
        lock.withLock { commandStartCursor }
    }

    /// Ring cursor at the end of the last chunk heard as speech.
    func lastSpeechCursor() -> Int64 {
        lock.withLock { lastSpeechEndCursor }
    }

    func currentSoftEndCursor() -> Int64 {
        lock.withLock { softEndCursor }
    }

    func speechOnsetCursor() -> Int64 {
        lock.withLock { lastSpeechOnsetCursor }
    }

    func heardSpeechSinceCommit() -> Bool {
        lock.withLock { lastSpeechEndCursor > lastCommittedCursor }
    }

    /// Where the sound after the last command begins, if someone has spoken since.
    func startOfSpeechSinceCommit() -> Int64? {
        lock.withLock {
            WakeAndSTTManager.startOfWhatFollowed(mutedUntil: muteEndCursor, committedUntil: lastCommittedCursor, lastSpeech: lastSpeechEndCursor)
        }
    }

    /// How long the person has been quiet.
    func secondsSinceLastSpeech() -> Double {
        lock.withLock { Double(max(0, recognitionRing.totalWritten - lastSpeechEndCursor)) / 16_000 }
    }

    /// Starts the command at a known place in the rings.
    func markCommandStart(at cursor: Int64) {
        lock.withLock {
            commandStartCursor = max(muteEndCursor, lastCommittedCursor, cursor)
            pauseBelow = (0, 0)
        }
    }

    /// Unprocessed audio of the last `seconds`, no further back than the last command, and where it starts.
    func recentRecognitionAudio(seconds: Double) -> (start: Int64, samples: [Int16]) {
        lock.withLock { recentRecognitionAudioLocked(from: recognitionRing.totalWritten - Int64(seconds * 16_000)) }
    }

    /// The same from where somebody much louder than the talk before began to speak, if that was in the last `seconds`.
    func recognitionAudioOfLouderVoice(withinSeconds seconds: Double) -> (start: Int64, samples: [Int16])? {
        lock.withLock {
            guard louderVoiceCursor > 0, recognitionRing.totalWritten - louderVoiceCursor <= Int64(seconds * 16_000) else { return nil }
            return recentRecognitionAudioLocked(from: louderVoiceCursor - Self.beforeLouderVoice)
        }
    }

    private func recentRecognitionAudioLocked(from cursor: Int64) -> (start: Int64, samples: [Int16]) {
        let start = max(muteEndCursor, lastCommittedCursor, cursor, 0)
        return (start, recognitionRing.read(from: start, to: recognitionRing.totalWritten, earliestBound: muteEndCursor))
    }

    /// How much speech the command holds so far, and how long ago the last of it was (ms), by loudness alone: the
    /// neural detector answers a quarter of a second late.
    func commandSpeech(now: CFAbsoluteTime = CFAbsoluteTimeGetCurrent()) -> (speechMs: Int, silenceMs: Int) {
        lock.withLock {
            guard lastRmsSpeechAt > 0 else { return (0, .max) }
            let start = max(commandStartCursor, speechBeganCursor)
            let speech = lastSpeechEndCursor > start ? Int((lastSpeechEndCursor - start) / 16) : 0
            return (speech, Int((now - lastRmsSpeechAt) * 1000))
        }
    }

    /// How long ago the voice in front made its last sound in this command (ms). Somebody quieter behind it does not count. By
    /// the clock: a microphone that has stopped sending is not somebody who goes on talking.
    func msSinceVoiceInFront() -> Int? {
        lock.withLock { lastVoiceInFrontCursor > commandStartCursor ? Int((CFAbsoluteTimeGetCurrent() - lastVoiceInFrontAt) * 1000) : nil }
    }

    /// When something was last loud enough for speech, as `commandSpeech` counts it. It moves on while somebody speaks.
    func lastLoudAt() -> CFAbsoluteTime { lock.withLock { lastRmsSpeechAt } }

    /// Anchor a fresh Push-to-Talk or manual trigger near the current cursor (keeping a brief
    /// margin so words started a split second before pressing the key aren't clipped).
    func markFreshManualStart(marginSeconds: Double = 0.40) {
        lock.withLock {
            let total = pcmRing.totalWritten
            let margin = Int64(max(0.0, marginSeconds) * 16_000.0)
            let anchor = max(muteEndCursor, max(0, total - margin))
            lastCommittedCursor = max(lastCommittedCursor, anchor)
            lastSpeechOnsetCursor = lastCommittedCursor
        }
    }

    /// How far back a command's audio reaches from the moment it is recognized as one.
    enum CommandStart {
        /// To the start of the speech, or the pre-roll if that is earlier.
        case speechOrPreRoll
        /// Only the pre-roll: something else has been talking since the speech began.
        case preRollOnly
        /// Only to the start of the speech: what came before it is not the user's.
        case speechOnly
    }

    func markCommandStart(preRollSeconds: Double = 1.8, reaching: CommandStart = .speechOrPreRoll) {
        lock.withLock {
            pauseBelow = (0, 0)
            let totalWritten = pcmRing.totalWritten
            let floorCursor = max(muteEndCursor, lastCommittedCursor)
            if reaching == .speechOnly, lastSpeechOnsetCursor >= floorCursor {
                commandStartCursor = lastSpeechOnsetCursor
                return
            }
            let preSamples = Int64(max(1.2, preRollSeconds) * 16_000.0)
            let fallbackStart = max(0, totalWritten - preSamples)
            // Prefer the real acoustic speech-onset cursor if recent (< 10s), taking the EARLIER of onset & word-scaled pre-roll
            // so the first words ("Open YouTube and find the best video...") are NEVER clipped off,
            // while clamping strictly to `floorCursor` so prior commands never bleed in!
            let candidate: Int64
            if reaching != .preRollOnly, lastSpeechOnsetCursor > floorCursor && (totalWritten - lastSpeechOnsetCursor) <= Int64(16_000 * 10) {
                candidate = min(fallbackStart, lastSpeechOnsetCursor)
            } else {
                candidate = fallbackStart
            }
            commandStartCursor = max(floorCursor, candidate)
        }
    }

    private func readRingSliceLocked(from rawStart: Int64, to end: Int64) -> [Int16] {
        pcmRing.read(from: rawStart, to: end, earliestBound: muteEndCursor)
    }

    func snapshotCommandAudio() -> [Int16] {
        lock.withLock {
            readRingSliceLocked(from: commandStartCursor, to: userSpokeUntilLocked())
        }
    }

    func currentWriteCursor() -> Int64 {
        lock.withLock { pcmRing.totalWritten }
    }

    func snapshotAudio(from startCursor: Int64) -> [Int16] {
        lock.withLock {
            readRingSliceLocked(from: startCursor, to: pcmRing.totalWritten)
        }
    }

    /// `cursor`: where the answer that was just judged ended. What was said while it was being judged is part of the next one.
    func markConfirmationStart(at cursor: Int64? = nil) {
        lock.withLock {
            confirmationStartCursor = max(muteEndCursor, max(lastCommittedCursor, cursor ?? pcmRing.totalWritten))
        }
    }

    func snapshotConfirmationAudio(maxSeconds: Double) -> (start: Int64, samples: [Int16]) {
        lock.withLock {
            let total = pcmRing.totalWritten
            let floorCursor = max(muteEndCursor, max(lastCommittedCursor, confirmationStartCursor))
            let maxSamples = Int64(max(0.0, maxSeconds) * 16_000.0)
            let start = max(floorCursor, max(0, total - maxSamples))
            return (start, readRingSliceLocked(from: start, to: total))
        }
    }

    func set(_ newRequest: SFSpeechAudioBufferRecognitionRequest?) {
        lock.withLock {
            request = newRequest
            speechActive = false
            lastSpeechAt = 0
            lastRmsSpeechAt = 0
            prevSileroVoiceActive = false
            pause = PauseReport()
        }
    }

    func setModernFeed(_ handler: (@Sendable (AVAudioPCMBuffer) -> Void)?) {
        lock.withLock {
            modernFeed = handler
        }
    }

    func setSpeechEnhancer(_ enhancer: SpeechEnhancerController?) {
        lock.withLock {
            speechEnhancer = enhancer
        }
    }

    /// `seconds`: when the microphone heard it, on the host clock.
    func append(_ buffer: AVAudioPCMBuffer, at seconds: Double, callbacks: AudioTapCallbacks) {
        if talkOver.isOn, talkOver.hear(talkOverInput.samples(of: buffer), at: seconds) { return }
        append(
            buffer,
            onLevel: callbacks.onLevel,
            onAcousticSilence: callbacks.onAcousticSilence,
            onSpeechResumed: callbacks.onSpeechResumed,
            onEarlybirdIdleSilence: callbacks.onEarlybirdIdleSilence
        )
    }

    private func append(
        _ buffer: AVAudioPCMBuffer,
        onLevel: @escaping @Sendable (Float) -> Void,
        onAcousticSilence: @escaping @Sendable (Int) -> Void,
        onSpeechResumed: @escaping @Sendable () -> Void,
        onEarlybirdIdleSilence: @escaping @Sendable () -> Void
    ) {
        let (req, modern, earlybird, muted, echoTail, enhancer): (
            SFSpeechAudioBufferRecognitionRequest?,
            (@Sendable (AVAudioPCMBuffer) -> Void)?,
            (@Sendable ([Int16]) -> Void)?,
            Bool,
            Bool,
            SpeechEnhancerController?
        ) = lock.withLock {
            (request, modernFeed, earlybirdFeed, isMutedForTTS || isClosed, isRecordingEchoTail && !isClosed, speechEnhancer)
        }
        if muted && !echoTail { return }
        // When Earlybird is active, skip Apple Speech completely (zero double-STT CPU overhead!)
        if earlybird == nil && !echoTail {
            if let modern {
                modern(buffer)
            } else {
                req?.append(buffer)
            }
        }

        let now = CFAbsoluteTimeGetCurrent()
        // The echo tail is only recorded: no enhancer, no voice activity, no Earlybird.
        let useEnhancer = !echoTail && enhancer?.isActiveForAudioPath == true
        var outputs = IngestOutputs(earlybird: earlybird)
        var deferredEnhanceSamples: [Float]?
        var deferredEnhanceRaw: [Int16] = []
        var deferredEnhanceGen: UInt64 = 0

        lock.lock()
        // Convert natively via persistent anti-aliased AVAudioConverter -> 16 kHz mono Int16.
        // Auto-rebuild converter & scratch capacity on the fly if CoreAudio switches hardware format
        // mid-call (e.g. AirPods A2DP 48 kHz -> Bluetooth HFP 8 kHz / 16 kHz mono)!
        var convertedCount = 0
        var sumSq: Float = 0
        if buffer.frameLength > 0 {
            let bufFmt = buffer.format
            if pcm16Converter == nil
                || pcm16Converter?.inputFormat.sampleRate != bufFmt.sampleRate
                || pcm16Converter?.inputFormat.channelCount != bufFmt.channelCount
                || pcm16Converter?.inputFormat.commonFormat != bufFmt.commonFormat
                || pcm16Converter?.inputFormat.isInterleaved != bufFmt.isInterleaved {
                pcm16Converter = AVAudioConverter(from: bufFmt, to: pcm16Format)
                hpPrevIn = 0
                hpPrevOut = 0
                enhancerGeneration &+= 1
            }
            let ratio = 16_000.0 / max(1.0, bufFmt.sampleRate)
            let neededFrames = max(4096, AVAudioFrameCount(ceil(Double(buffer.frameLength) * ratio)) + 64)
            if pcm16Scratch == nil || (pcm16Scratch?.frameCapacity ?? 0) < neededFrames {
                pcm16Scratch = AVAudioPCMBuffer(pcmFormat: pcm16Format, frameCapacity: neededFrames)
            }
        }
        if let conv = pcm16Converter, let scratch = pcm16Scratch, buffer.frameLength > 0 {
            scratch.frameLength = scratch.frameCapacity
            let once = converterOnce
            once.provided = false
            var err: NSError?
            let status = conv.convert(to: scratch, error: &err) { _, outStatus in
                if once.provided {
                    outStatus.pointee = .noDataNow
                    return nil
                }
                once.provided = true
                outStatus.pointee = .haveData
                return buffer
            }
            if status != .error, err == nil, scratch.frameLength > 0, let int16Ptr = scratch.int16ChannelData?[0] {
                let count = Int(scratch.frameLength)
                convertedCount = count
                if hpFloatScratch.count < count {
                    hpFloatScratch = [Float](repeating: 0, count: count)
                    hpInt16Scratch = [Int16](repeating: 0, count: count)
                }
                let n = vDSP_Length(count)
                var invScale: Float = 1.0 / 32768.0
                let hpAlpha: Float = 0.9677
                var prevIn = hpPrevIn
                var prevOut = hpPrevOut

                hpFloatScratch.withUnsafeMutableBufferPointer { fBuf in
                    guard let fPtr = fBuf.baseAddress else { return }
                    vDSP_vflt16(int16Ptr, 1, fPtr, 1, n)
                    vDSP_vsmul(fPtr, 1, &invScale, fPtr, 1, n)

                    // 1-pole 85 Hz causal high-pass filter (0-sample latency): strips DC offset, 50/60 Hz AC hum & fan rumble
                    for i in 0..<count {
                        let rawF = fPtr[i]
                        let hp = hpAlpha * (prevOut + rawF - prevIn)
                        prevIn = rawF
                        prevOut = hp
                        fPtr[i] = hp
                    }

                    if echoTail {
                        recordOnlyLocked(fPtr, raw: int16Ptr, count: count)
                    } else if useEnhancer {
                        deferredEnhanceSamples = Array(UnsafeBufferPointer(start: fPtr, count: count))
                        deferredEnhanceRaw = Array(UnsafeBufferPointer(start: int16Ptr, count: count))
                        deferredEnhanceGen = enhancerGeneration
                    } else {
                        sumSq = feedDownstreamFloat16kLocked(
                            fPtr,
                            count: count,
                            raw: int16Ptr,
                            pendingSileroBatch: &outputs.pendingSileroBatch
                        )
                    }
                }
                hpPrevIn = prevIn
                hpPrevOut = prevOut
            }
        } else if let ch = buffer.floatChannelData?[0], buffer.frameLength > 0 {
            // Defensive fallback if converter wasn't configured
            let n = Int(buffer.frameLength)
            convertedCount = n
            vDSP_svesq(ch, 1, &sumSq, vDSP_Length(n))
        }

        if echoTail {
            lock.unlock()
            return
        }

        if deferredEnhanceSamples == nil, convertedCount > 0 {
            processVADAndEarlybirdLocked(
                convertedCount: convertedCount,
                sumSq: sumSq,
                now: now,
                earlybird: earlybird,
                outputs: &outputs
            )
        }
        lock.unlock()

        if let pendingSamples = deferredEnhanceSamples, let enhancer {
            let gen = deferredEnhanceGen
            let raw = deferredEnhanceRaw
            enhancer.enqueueAndEnhance(pendingSamples) { [weak self] output, wasEnhanced in
                self?.ingestEnhancedFloat16k(
                    output,
                    // Passed through unchanged: recognition keeps the unprocessed samples.
                    raw: (!wasEnhanced && raw.count == output.count) ? raw : nil,
                    generation: gen,
                    onLevel: onLevel,
                    onAcousticSilence: onAcousticSilence,
                    onSpeechResumed: onSpeechResumed,
                    onEarlybirdIdleSilence: onEarlybirdIdleSilence
                )
            }
            return
        }

        emitOutputs(
            outputs,
            onLevel: onLevel,
            onAcousticSilence: onAcousticSilence,
            onSpeechResumed: onSpeechResumed,
            onEarlybirdIdleSilence: onEarlybirdIdleSilence
        )
    }

    /// Speech somebody began while Benson was speaking, without Benson's voice.
    func takeFloor(_ samples: [Float], callbacks: AudioTapCallbacks) {
        let generation = lock.withLock { enhancerGeneration }
        for from in stride(from: 0, to: samples.count, by: 512) {
            ingestEnhancedFloat16k(
                Array(samples[from..<min(samples.count, from + 512)]),
                raw: nil,
                generation: generation,
                onLevel: callbacks.onLevel,
                onAcousticSilence: callbacks.onAcousticSilence,
                onSpeechResumed: callbacks.onSpeechResumed,
                onEarlybirdIdleSilence: callbacks.onEarlybirdIdleSilence
            )
        }
    }

    private struct IngestOutputs {
        var pendingSileroBatch: SileroVADController.PendingChunkBatch = .empty
        var earlybird: (@Sendable ([Int16]) -> Void)? = nil
        var emitEarlybirdChunk: [Int16]? = nil
        var emitEarlybirdIdleReset: Bool = false
        var emitLevel: Float? = nil
        var emitResumed: Bool = false
        var emitSilenceMs: Int? = nil
        /// A fresh utterance began (voice activity after a pause).
        var emitOnset: Bool = false
        /// Where somebody much louder began to speak after others did.
        var emitLouderVoice: Int64? = nil
    }

    /// Consumes LocalVQE-enhanced 16 kHz mono Float32 samples off the realtime tap thread without double-feeding.
    /// `raw`: the unprocessed samples of the same chunk when the enhancer passed it through unchanged.
    private func ingestEnhancedFloat16k(
        _ samples: [Float],
        raw: [Int16]?,
        generation: UInt64,
        onLevel: @escaping @Sendable (Float) -> Void,
        onAcousticSilence: @escaping @Sendable (Int) -> Void,
        onSpeechResumed: @escaping @Sendable () -> Void,
        onEarlybirdIdleSilence: @escaping @Sendable () -> Void
    ) {
        let count = samples.count
        guard count > 0 else { return }
        let now = CFAbsoluteTimeGetCurrent()
        var outputs = IngestOutputs()

        lock.lock()
        guard !isMutedForTTS, enhancerGeneration == generation else {
            lock.unlock()
            return
        }
        let earlybird = earlybirdFeed
        outputs.earlybird = earlybird
        if enhancedFloatScratch.count < count {
            enhancedFloatScratch = [Float](repeating: 0, count: count)
        }
        if hpInt16Scratch.count < count {
            hpInt16Scratch = [Int16](repeating: 0, count: count)
        }
        var sumSq: Float = 0
        enhancedFloatScratch.withUnsafeMutableBufferPointer { dstBuf in
            guard let dstPtr = dstBuf.baseAddress else { return }
            samples.withUnsafeBufferPointer { srcBuf in
                guard let srcPtr = srcBuf.baseAddress else { return }
                _ = memcpy(dstPtr, srcPtr, count * MemoryLayout<Float>.stride)
            }
            if let raw {
                sumSq = raw.withUnsafeBufferPointer { rawBuf in
                    feedDownstreamFloat16kLocked(dstPtr, count: count, raw: rawBuf.baseAddress, pendingSileroBatch: &outputs.pendingSileroBatch)
                }
            } else {
                sumSq = feedDownstreamFloat16kLocked(dstPtr, count: count, raw: nil, pendingSileroBatch: &outputs.pendingSileroBatch)
            }
        }
        processVADAndEarlybirdLocked(
            convertedCount: count,
            sumSq: sumSq,
            now: now,
            earlybird: earlybird,
            outputs: &outputs
        )
        lock.unlock()

        emitOutputs(
            outputs,
            onLevel: onLevel,
            onAcousticSilence: onAcousticSilence,
            onSpeechResumed: onSpeechResumed,
            onEarlybirdIdleSilence: onEarlybirdIdleSilence
        )
    }

    /// Writes one chunk to both rings. `fPtr` holds the processed samples (high-passed, maybe enhanced) that
    /// detection hears; `raw`, when given, the unprocessed converter output for recognition (else recognition gets
    /// the processed samples too, which happens only while the enhancer is cancelling speaker echo).
    private func feedDownstreamFloat16kLocked(
        _ fPtr: UnsafeMutablePointer<Float>,
        count: Int,
        raw: UnsafePointer<Int16>?,
        pendingSileroBatch: inout SileroVADController.PendingChunkBatch
    ) -> Float {
        let n = vDSP_Length(count)
        var sumSq: Float = 0
        vDSP_svesq(fPtr, 1, &sumSq, n)
        // C1: Copy 16 kHz high-pass-filtered Float32 frames into Silero's fixed ring buffer; yield outside `lock`.
        if SileroVADController.shared.isReadyForAudioTap {
            pendingSileroBatch = SileroVADController.shared.enqueueAudioFloat16k(UnsafeBufferPointer(start: fPtr, count: count))
        }
        if SmartTurnController.shared.isReadyForInference {
            SmartTurnController.shared.pushAudioFloat16k(UnsafeBufferPointer(start: fPtr, count: count))
        }
        writeRingsLocked(fPtr, raw: raw, count: count)
        return sumSq
    }

    /// The echo tail after a reply: kept in both rings for the next command's pre-roll, heard by nothing.
    private func recordOnlyLocked(_ fPtr: UnsafeMutablePointer<Float>, raw: UnsafePointer<Int16>, count: Int) {
        writeRingsLocked(fPtr, raw: raw, count: count)
    }

    private func writeRingsLocked(_ fPtr: UnsafeMutablePointer<Float>, raw: UnsafePointer<Int16>?, count: Int) {
        let n = vDSP_Length(count)
        var scaleUp: Float = 32768.0
        var lo: Float = -32768.0
        var hi: Float = 32767.0
        vDSP_vsmul(fPtr, 1, &scaleUp, fPtr, 1, n)
        vDSP_vclip(fPtr, 1, &lo, &hi, fPtr, 1, n)
        hpInt16Scratch.withUnsafeMutableBufferPointer { iBuf in
            guard let iPtr = iBuf.baseAddress else { return }
            vDSP_vfixr16(fPtr, 1, iPtr, 1, n)
            pcmRing.write(iPtr, count: count)
            recognitionRing.write(raw ?? UnsafePointer(iPtr), count: count)
        }
    }

    private func processVADAndEarlybirdLocked(
        convertedCount: Int,
        sumSq: Float,
        now: CFAbsoluteTime,
        earlybird: (@Sendable ([Int16]) -> Void)?,
        outputs: inout IngestOutputs
    ) {
        let totalWritten = pcmRing.totalWritten
        let rms = sqrt(sumSq / Float(convertedCount))
        // B3: Skip spawning MainActor level-meter tasks completely while popover AND listening meter are inactive!
        let popoverVisible = PopoverMetricsState.isVisibleForAudioTap
        let meterActive = popoverVisible || WakeAndSTTManager.isListeningMeterActiveForAudioTap
        if meterActive && (now - lastMeterUpdate) >= 0.05 {
            lastMeterUpdate = now
            let rawLevel = min(1.0, rms * 10.0)
            let cleanLevel: Float = (!popoverVisible && rawLevel < 0.025) ? 0 : rawLevel
            if popoverVisible || cleanLevel > 0 || lastEmittedMeterLevel > 0 {
                lastEmittedMeterLevel = cleanLevel
                outputs.emitLevel = cleanLevel
            }
        }

        // C1: CoreML Silero neural VAD when loaded & fresh, with graceful automatic fallback
        // to our sensitive dual-threshold hysteresis RMS VAD (strictly capped ambientFloorRMS <= 0.016).
        let thresholds = WakeAndSTTManager.vadThresholds(ambientFloorRMS: ambientFloorRMS)
        let rmsSpeech = speechActive ? (rms > thresholds.hold) : (rms > thresholds.onset)
        if rmsSpeech {
            lastRmsSpeechAt = now
        }
        let silero = SileroVADController.shared.latestSnapshot
        let sileroFresh = silero.isReady && silero.updatedAt > 0 && (now - silero.updatedAt) < 0.75
        var isSpeech: Bool
        if sileroFresh {
            // When Silero's 256 ms chunk latch drops true -> false, backdate `lastSpeechAt` to the
            // most recent RMS-active frame (clamped within 350 ms) to remove 200-350 ms of quantization tail.
            if prevSileroVoiceActive && !silero.isVoiceActive && speechActive && lastRmsSpeechAt > 0 && (now - lastRmsSpeechAt) <= 0.75 {
                let backdated = max(now - 0.35, min(now, lastRmsSpeechAt))
                if backdated < lastSpeechAt {
                    lastSpeechAt = backdated
                }
            }
            prevSileroVoiceActive = silero.isVoiceActive
            if speechActive {
                isSpeech = silero.isVoiceActive || (rms > thresholds.onset * 1.4 && silero.probability >= 0.15)
            } else {
                isSpeech = silero.isVoiceActive || (rms > thresholds.onset * 1.6 && silero.probability >= 0.15)
            }
            // Silero answers once per 256 ms block and keeps its verdict one block longer. The end of a command is
            // counted from the audio itself: from the last loud frame, as soon as that is long enough for a pause.
            if isCommandActiveGate, speechActive, WakeAndSTTManager.hasGoneQuiet(
                rms: rms, hold: thresholds.hold, lastLoudAt: lastRmsSpeechAt, now: now, silero: silero
            ) {
                isSpeech = false
                lastSpeechAt = min(lastSpeechAt, lastRmsSpeechAt)
            }
        } else {
            prevSileroVoiceActive = false
            isSpeech = rmsSpeech
        }

        if isCommandActiveGate, totalWritten - pauseBelow.at >= 1_600 {
            let command = loudness.loudness(from: commandStartCursor, to: totalWritten)
            pauseBelow = (command <= SpeechLoudness.nothing ? 0 : pow(10, (command - SpeechLoudness.pauseDb) / 20), totalWritten)
        }
        let pauseLevel = isCommandActiveGate ? pauseBelow.rms : 0
        if let stopped = frontVoice.isSomebodyElse(rms: rms, isSpeech: isSpeech, pauseBelow: pauseLevel, now: now) {
            isSpeech = false
            lastSpeechAt = min(lastSpeechAt, stopped)
            somebodyElseCursor = totalWritten
            if frontVoice.maySoftlyEnd(now: now) { softEndCursor = totalWritten }
        } else if isSpeech, rms >= pauseLevel {
            lastVoiceInFrontCursor = totalWritten
            lastVoiceInFrontAt = now
        }
        hpInt16Scratch.withUnsafeBufferPointer {
            loudness.append(UnsafeBufferPointer(rebasing: $0.prefix(convertedCount)), end: totalWritten, isSpeech: isSpeech)
        }
        if earlybird != nil, isSpeech, totalWritten - louderVoiceCursor > 16_000,
           let began = loudness.louderVoice(now: totalWritten, earliest: max(muteEndCursor, lastCommittedCursor, louderVoiceCursor)) {
            louderVoiceCursor = began
            outputs.emitLouderVoice = max(muteEndCursor, began - Self.beforeLouderVoice)
        }

        if isSpeech {
            let silentGap = lastSpeechAt > 0 ? (now - lastSpeechAt) : 10.0
            // What goes on right after a command was handed over begins something too, however short the pause before it was:
            // it is most often the rest of that command, and the last onset is from before it.
            let goesOnAfterCommand = isQuietSinceCommit && rms > thresholds.hold
            if !speechActive || silentGap >= 0.85 || goesOnAfterCommand {
                speechBeganCursor = totalWritten - Int64(convertedCount)
                // Fresh utterance onset: keep 600 ms before it so quiet opening consonants (/h/, /s/, /f/) and a late
                // Silero onset never cost the first word.
                lastSpeechOnsetCursor = max(muteEndCursor, isQuietSinceCommit ? lastCommittedCursor : 0, totalWritten - Self.onsetPreRollSamples)
                isQuietSinceCommit = false
                outputs.emitOnset = true
            }
            if pause.speech(after: silentGap, inCommand: isCommandActiveGate && speechActive, now: now) {
                outputs.emitResumed = true
            }
            speechActive = true
            lastSpeechAt = now
            lastSpeechEndCursor = totalWritten
            emittedIdleResetForSilence = false

            // VAD-gated Earlybird streaming: open gate with 550 ms non-overlapping pre-roll on onset, 0% CPU when quiet!
            if earlybird != nil {
                let chunkStart: Int64
                if !earlybirdGateOpen {
                    earlybirdGateOpen = true
                    earlybirdTrailingLeft = 7_200 // 450 ms trailing audio so 320 ms encoder lookahead + 80 ms step buffer drain cleanly
                    chunkStart = max(lastEarlybirdFedCursor, totalWritten - Int64(convertedCount) - 8_800)
                } else {
                    earlybirdTrailingLeft = 7_200
                    chunkStart = earlybirdCatchesUp ? lastEarlybirdFedCursor : max(lastEarlybirdFedCursor, totalWritten - Int64(convertedCount))
                }
                earlybirdCatchesUp = false
                if totalWritten > chunkStart {
                    outputs.emitEarlybirdChunk = readRingSliceLocked(from: chunkStart, to: totalWritten)
                    lastEarlybirdFedCursor = totalWritten
                }
            }
        } else {
            ambientFloorRMS = WakeAndSTTManager.updatedAmbientFloorRMS(
                current: ambientFloorRMS,
                sampleRMS: rms,
                speechActive: speechActive
            )
            if speechActive {
                let silentFor = now - lastSpeechAt
                if silentFor > 3.0 {
                    // Stop tracking active speech once speaker has been quiet > 3s
                    speechActive = false
                } else if isCommandActiveGate {
                    // Every buffer, with no throttle, so this Mac's final pass is on its way before any endpoint can commit.
                    outputs.emitSilenceMs = pause.quiet(for: silentFor)
                }
            }

            // Keep feeding Earlybird continuously while a command is active so a 0.9-1.5s mid-thought pause
            // never drops a gap and splices discontinuous audio into its causal conv layers.
            // When idle, close the gate after 350 ms trailing silence (0% CPU & zero CMVN hallucinations!).
            if earlybird != nil {
                if isCommandActiveGate || earlybirdCatchesUp {
                    let chunkStart = earlybirdCatchesUp ? lastEarlybirdFedCursor : max(lastEarlybirdFedCursor, totalWritten - Int64(convertedCount))
                    earlybirdCatchesUp = false
                    if totalWritten > chunkStart {
                        outputs.emitEarlybirdChunk = readRingSliceLocked(from: chunkStart, to: totalWritten)
                        lastEarlybirdFedCursor = totalWritten
                    }
                    earlybirdGateOpen = true
                    earlybirdTrailingLeft = 7_200
                } else if earlybirdGateOpen {
                    if earlybirdTrailingLeft > 0 {
                        let take = min(convertedCount, earlybirdTrailingLeft)
                        let chunkStart = max(lastEarlybirdFedCursor, totalWritten - Int64(convertedCount))
                        let chunkEnd = min(totalWritten, chunkStart + Int64(take))
                        if chunkEnd > chunkStart {
                            outputs.emitEarlybirdChunk = readRingSliceLocked(from: chunkStart, to: chunkEnd)
                            lastEarlybirdFedCursor = chunkEnd
                        }
                        earlybirdTrailingLeft = max(0, earlybirdTrailingLeft - take)
                        if earlybirdTrailingLeft == 0 {
                            earlybirdGateOpen = false
                        }
                    } else {
                        earlybirdGateOpen = false
                    }
                } else if !emittedIdleResetForSilence && lastSpeechAt > 0 && (now - lastSpeechAt) >= 1.6 {
                    emittedIdleResetForSilence = true
                    outputs.emitEarlybirdIdleReset = true
                }
            }
        }
    }

    private func emitOutputs(
        _ outputs: IngestOutputs,
        onLevel: @escaping @Sendable (Float) -> Void,
        onAcousticSilence: @escaping @Sendable (Int) -> Void,
        onSpeechResumed: @escaping @Sendable () -> Void,
        onEarlybirdIdleSilence: @escaping @Sendable () -> Void
    ) {
        if !outputs.pendingSileroBatch.isEmpty {
            outputs.pendingSileroBatch.yield()
        }
        if let eb = outputs.earlybird, let chunk = outputs.emitEarlybirdChunk, !chunk.isEmpty {
            eb(chunk)
        }
        if outputs.emitEarlybirdIdleReset {
            onEarlybirdIdleSilence()
        }
        if let lvl = outputs.emitLevel {
            onLevel(lvl)
        }
        if outputs.emitResumed {
            onSpeechResumed()
        } else if let ms = outputs.emitSilenceMs {
            onAcousticSilence(ms)
        }
        if outputs.emitOnset, let onset = WakeAndSTTManager.voiceOnsetHook.withLock({ $0 }) {
            onset()
        }
        if let from = outputs.emitLouderVoice, let louder = WakeAndSTTManager.louderVoiceHook.withLock({ $0 }) {
            louder(from)
        }
    }
}

/// Strictly nonisolated ObjC callback wrappers so Swift 6 NEVER inserts `_swift_task_checkIsolatedSwift`
/// main-actor assertions onto TCC / CoreAudio / Speech framework background callbacks.
private enum AudioCallbackBridge {
    static func requestMicrophoneAccess() async -> Bool {
        let status = AVCaptureDevice.authorizationStatus(for: .audio)
        if status == .authorized { return true }
        if status == .denied || status == .restricted { return false }
        return await withCheckedContinuation { cont in
            AVCaptureDevice.requestAccess(for: .audio) { granted in
                cont.resume(returning: granted)
            }
        }
    }

    static func requestSpeechAccess() async -> Bool {
        let status = SFSpeechRecognizer.authorizationStatus()
        if status == .authorized { return true }
        if status == .denied || status == .restricted { return false }
        return await withCheckedContinuation { cont in
            SFSpeechRecognizer.requestAuthorization { newStatus in
                cont.resume(returning: newStatus == .authorized)
            }
        }
    }

    static func startRecognitionTask(
        recognizer: SFSpeechRecognizer,
        request: SFSpeechAudioBufferRecognitionRequest,
        onEvent: @escaping @Sendable (String?, Bool, String?) -> Void
    ) -> SFSpeechRecognitionTask {
        recognizer.recognitionTask(with: request) { result, error in
            let text = result?.bestTranscription.formattedString
            let isFinal = result?.isFinal ?? false
            let errMsg = error?.localizedDescription
            onEvent(text, isFinal, errMsg)
        }
    }
}

/// Safe, zero-LLM destination detected mid-sentence while the user is still speaking
/// (e.g. "open X and go check my latest post" -> focuses/opens X immediately before speech ends).
public enum SpeculativeTarget: Equatable, Sendable {
    case app(String)
    case url(String, label: String)
    /// A window that is open, by what its title names: `id` is macOS's own number for it.
    case window(id: UInt32, name: String, app: String)

    public var displayLabel: String {
        switch self {
        case .app(let name): return name
        case .window(_, let name, let app): return "the window \"\(name.prefix(60))\" in \(app)"
        case .url(let u, let label): return "\(label) (\(u))"
        }
    }
}

/// Parsed live streaming dictation intent (e.g. "type what's up guys" or "type in the chat what's up guys").
public struct LiveDictationMatch: Equatable, Sendable {
    public let targetBox: String?
    public let body: String

    public init(targetBox: String?, body: String) {
        self.targetBox = targetBox
        self.body = body
    }
}

public enum LiveScrollDirection: Equatable, Sendable {
    case down
    case up
}

public enum LiveScrollMagnitude: Equatable, Sendable {
    case small
    case normal
    case large
    case extreme
}

public struct LiveScrollStep: Equatable, Sendable {
    public let direction: LiveScrollDirection
    public let magnitude: LiveScrollMagnitude

    public init(direction: LiveScrollDirection, magnitude: LiveScrollMagnitude) {
        self.direction = direction
        self.magnitude = magnitude
    }
}

public struct LiveScrollParseResult: Equatable, Sendable {
    public let steps: [LiveScrollStep]
    public let isPureScroll: Bool
    /// What follows the scrolls as something of its own ("scroll down, [go to sleep]"), nil when nothing does or when it
    /// belongs to them ("scroll down to the comments").
    public let rest: String?

    public init(steps: [LiveScrollStep], isPureScroll: Bool, rest: String? = nil) {
        self.steps = steps
        self.isPureScroll = isPureScroll
        self.rest = rest
    }
}

/// Scrolling starts while the words are still coming in, so by the time the whole command is known part of it has
/// happened. This is what is left.
public struct LiveScrollRemainder: Equatable, Sendable {
    /// Scrolls that were asked for and have not run yet.
    public var scrolls: [LiveScrollStep]
    /// The command to carry out, nil when scrolling was all of it.
    public var command: String?
    /// Scrolls in `command` that have run: whoever carries it out must not repeat them.
    public var alreadyScrolled: Int

    /// `done` scrolls have run for `text`, the final transcript. `lastDirection` and `inScrollFlow` are as they were
    /// when it began.
    public static func of(_ text: String, done: Int, lastDirection: LiveScrollDirection?, inScrollFlow: Bool) -> LiveScrollRemainder {
        guard done > 0 else { return .init(scrolls: [], command: text, alreadyScrolled: 0) }
        guard let parsed = WakeAndSTTManager.parseLiveScroll(from: text, lastDirection: lastDirection, inScrollFlow: inScrollFlow) else {
            // "Scroll out" for "scroll up": no more words than the scrolls that ran, and no command. It was heard worse.
            let isSameScroll = text.split(separator: " ").count <= 2 * done && !isInstant(text)
            return .init(scrolls: [], command: isSameScroll ? nil : text, alreadyScrolled: isSameScroll ? 0 : done)
        }
        let missing = Array(parsed.steps.dropFirst(done))
        if parsed.isPureScroll { return .init(scrolls: missing, command: nil, alreadyScrolled: 0) }
        // An instant command behind the scrolls is one on its own too.
        if let rest = parsed.rest, isInstant(rest) { return .init(scrolls: missing, command: rest, alreadyScrolled: 0) }
        return .init(scrolls: missing, command: text, alreadyScrolled: max(done, parsed.steps.count))
    }

    private static func isInstant(_ text: String) -> Bool {
        WakeAndSTTManager.shouldSkipCloudRefine(for: text) || VoiceEndpointPolicy.isCompleteInstantCommand(text)
            || OpenMicMediaPolicy.localCommand(in: text) != nil
    }
}

/// C8: Pure-Swift Smart Dictation post-processor for Push-to-Talk dictation mode:
/// - Strips conversational fillers (`um`, `uh`, `umm`, `er`, `erm`, `hmm`)
/// - Resolves `"scratch that"` resets and inline self-corrections (`"at 2 actually 3pm"` -> `"At 3pm"`, `"Bob I mean Sarah"` -> `"Sarah"`)
/// - Collapses repeated stutter words and normalizes capitalization, spacing, and sentence punctuation.
public enum SmartDictationCleaner {
    private static let standaloneFillers: Set<String> = [
        "um", "umm", "ummm", "uh", "uhh", "uhhh", "er", "erm", "hmm", "hmmm", "ah"
    ]
    private static let meridiemAndUnits: Set<String> = [
        "am", "pm", "a.m.", "p.m.", "o'clock", "oclock", "thirty", "fifteen", "forty", "fifty",
        "percent", "dollars", "bucks", "minutes", "mins", "hours", "hrs", "seconds", "days", "weeks", "months"
    ]
    private static let contractionFixes: [String: String] = [
        "i": "I", "i'm": "I'm", "i'll": "I'll", "i've": "I've", "i'd": "I'd"
    ]
    private static let questionStarters: Set<String> = [
        "what", "where", "when", "who", "why", "how", "is", "are", "was", "were",
        "do", "does", "did", "can", "could", "would", "will", "should"
    ]

    public static func clean(_ raw: String) -> String {
        var text = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return "" }

        // 1. Handle "scratch that" (sentence/clause-aware)
        text = resolveScratchThat(text)
        guard !text.isEmpty else { return "" }

        // 2. Tokenize on whitespace and resolve inline self-corrections ("actually", "no wait", "wait no", "I mean", "or rather")
        let rawTokens = text.split(whereSeparator: { $0.isWhitespace }).map(String.init)
        var resolved: [String] = []
        resolved.reserveCapacity(rawTokens.count)

        func norm(_ token: String) -> String {
            token.lowercased().trimmingCharacters(in: CharacterSet.punctuationCharacters.union(.symbols))
        }

        func backtrackForCorrection(nextToken: String?, isClausePivot: Bool = false, remainingReplacementCount: Int = 1) {
            guard !resolved.isEmpty else { return }
            let nextNorm = nextToken.map(norm) ?? ""

            // Find the start of the current sentence so clause backtracking never deletes a prior completed sentence.
            var sentenceStart = 0
            for idx in stride(from: resolved.count - 1, through: 0, by: -1) {
                if let lastCh = resolved[idx].last, ".!?".contains(lastCh) {
                    sentenceStart = idx + 1
                    break
                }
            }
            let avail = resolved.count - sentenceStart
            guard avail > 0 else { return }

            // 1. If replacement repeats an anchor word in the current sentence (up to 8–10 tokens back,
            //    e.g. "let's meet at the coffee shop on Tuesday no I meant at the office on Wednesday"),
            //    drop back to that anchor word so the entire erroneous multi-word phrase is replaced!
            if !nextNorm.isEmpty {
                let maxLookback = min(isClausePivot ? 10 : 8, avail)
                for offset in 1...maxLookback {
                    let idx = resolved.count - offset
                    if norm(resolved[idx]) == nextNorm {
                        resolved.removeSubrange(idx..<resolved.count)
                        return
                    }
                }
            }

            // 2. For explicit clause-reset pivots ("no I meant", "wait make that", "actually make that", "no no")
            //    followed by a multi-word replacement (>= 3 words), roll back to the nearest clause boundary
            //    (comma/semicolon or leading clause preposition) rather than only dropping 1 word!
            if isClausePivot && remainingReplacementCount >= 3 {
                let clauseLeadWords: Set<String> = [
                    "to", "at", "for", "on", "in", "about", "that", "with", "from", "by", "let's", "lets"
                ]
                var clauseCut = sentenceStart
                let scanLimit = max(sentenceStart, resolved.count - 10)
                for idx in stride(from: resolved.count - 1, through: scanLimit, by: -1) {
                    if let lastCh = resolved[idx].last, ",;:".contains(lastCh) {
                        clauseCut = idx + 1
                        break
                    }
                    if idx > sentenceStart && clauseLeadWords.contains(norm(resolved[idx])) && (resolved.count - idx) >= 2 {
                        clauseCut = idx + 1
                        break
                    }
                }
                if clauseCut < resolved.count {
                    resolved.removeSubrange(clauseCut..<resolved.count)
                    return
                }
            }

            // 3. If previous two tokens form a quantity+unit pair (e.g. "2 pm", "ten thirty"), drop both
            if avail >= 2 {
                let lastNorm = norm(resolved[resolved.count - 1])
                let prevNorm = norm(resolved[resolved.count - 2])
                let prevLooksNumeric = prevNorm.first?.isNumber == true || [
                    "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "next", "this", "last"
                ].contains(prevNorm)
                if meridiemAndUnits.contains(lastNorm) && prevLooksNumeric {
                    resolved.removeLast(2)
                    return
                }
            }

            // 4. For explicit clause pivots with a 2-word replacement (e.g. "email Bob Smith no I meant Sarah Chen")
            //    where the trailing 2 tokens are both capitalized proper names, drop both!
            if isClausePivot && remainingReplacementCount == 2 && avail >= 2 {
                let lastTok = resolved[resolved.count - 1]
                let prevTok = resolved[resolved.count - 2]
                if lastTok.first?.isUppercase == true && prevTok.first?.isUppercase == true {
                    resolved.removeLast(2)
                    return
                }
            }

            resolved.removeLast()
        }

        var i = 0
        while i < rawTokens.count {
            let curNorm = norm(rawTokens[i])
            let nextNorm = (i + 1 < rawTokens.count) ? norm(rawTokens[i + 1]) : ""
            let next2Norm = (i + 2 < rawTokens.count) ? norm(rawTokens[i + 2]) : ""

            // Strip standalone fillers first (keeping them from blocking correction anchors)
            if standaloneFillers.contains(curNorm) {
                i += 1
                continue
            }

            // Three-word clause self-correction pivots ("no I meant", "wait I meant", "sorry I meant",
            // "actually I meant", "no make that", "wait make that", "actually make that", "no I mean")
            if i + 3 < rawTokens.count && !resolved.isEmpty {
                let isThreeWordClausePivot =
                    ((curNorm == "no" || curNorm == "wait" || curNorm == "sorry" || curNorm == "actually")
                        && nextNorm == "i" && (next2Norm == "meant" || next2Norm == "mean")) ||
                    ((curNorm == "no" || curNorm == "wait" || curNorm == "actually")
                        && nextNorm == "make" && next2Norm == "that") ||
                    (curNorm == "never" && nextNorm == "mind" && next2Norm == "actually")
                if isThreeWordClausePivot {
                    var look = i + 3
                    while look < rawTokens.count && standaloneFillers.contains(norm(rawTokens[look])) {
                        look += 1
                    }
                    let remCount = max(0, rawTokens.count - look)
                    backtrackForCorrection(
                        nextToken: look < rawTokens.count ? rawTokens[look] : nil,
                        isClausePivot: true,
                        remainingReplacementCount: remCount
                    )
                    i = look
                    continue
                }
            }

            // Two-word self-correction pivots
            if i + 2 < rawTokens.count && !resolved.isEmpty {
                let isTwoWordPivot =
                    (curNorm == "no" && nextNorm == "wait") ||
                    (curNorm == "wait" && nextNorm == "no") ||
                    (curNorm == "i" && (nextNorm == "mean" || nextNorm == "meant")) ||
                    (curNorm == "or" && nextNorm == "rather") ||
                    (curNorm == "make" && nextNorm == "that") ||
                    (curNorm == "no" && nextNorm == "no")
                if isTwoWordPivot {
                    var look = i + 2
                    while look < rawTokens.count && standaloneFillers.contains(norm(rawTokens[look])) {
                        look += 1
                    }
                    let isClause = (curNorm == "make" && nextNorm == "that") || (curNorm == "no" && nextNorm == "no")
                        || (curNorm == "i" && nextNorm == "meant")
                    backtrackForCorrection(
                        nextToken: look < rawTokens.count ? rawTokens[look] : nil,
                        isClausePivot: isClause,
                        remainingReplacementCount: max(0, rawTokens.count - look)
                    )
                    i = look
                    continue
                }
            }

            // Single-word self-correction pivot ("actually" mid-sentence with a replacement token following)
            if curNorm == "actually" && !resolved.isEmpty && i + 1 < rawTokens.count {
                var look = i + 1
                while look < rawTokens.count && standaloneFillers.contains(norm(rawTokens[look])) {
                    look += 1
                }
                if look < rawTokens.count {
                    backtrackForCorrection(
                        nextToken: rawTokens[look],
                        isClausePivot: false,
                        remainingReplacementCount: max(0, rawTokens.count - look)
                    )
                    i = look
                    continue
                }
            }

            // Collapse immediate repeated stutter words ("the the" -> "the")
            if let last = resolved.last, !curNorm.isEmpty, norm(last) == curNorm {
                i += 1
                continue
            }

            // Strip leading stray comma/punctuation left behind by stripped fillers
            var token = rawTokens[i]
            if resolved.isEmpty {
                token = token.trimmingCharacters(in: CharacterSet(charactersIn: ",;:"))
            }
            if !token.isEmpty {
                resolved.append(token)
            }
            i += 1
        }

        guard !resolved.isEmpty else { return "" }

        // 3. Normalize standalone English "I" contractions & clean punctuation spacing
        let normalizedTokens: [String] = resolved.map { tok in
            let core = tok.lowercased().trimmingCharacters(in: CharacterSet(charactersIn: ",.!?;:"))
            if let fixed = contractionFixes[core] {
                var leading = ""
                var trailing = ""
                for ch in tok {
                    if ",.!?;:".contains(ch) { leading.append(ch) } else { break }
                }
                for ch in tok.reversed() {
                    if ",.!?;:".contains(ch) { trailing.insert(ch, at: trailing.startIndex) } else { break }
                }
                return leading + fixed + trailing
            }
            return tok
        }

        var joined = normalizedTokens.joined(separator: " ")
        for punct in [",", ".", "!", "?", ";", ":"] {
            joined = joined.replacingOccurrences(of: " \(punct)", with: punct)
        }
        joined = joined.trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn: ",")))
        guard !joined.isEmpty else { return "" }

        // 4. Capitalize start of string and start of each sentence
        var chars = Array(joined)
        var capNext = true
        for idx in chars.indices {
            let ch = chars[idx]
            if capNext && ch.isLetter {
                let upper = String(ch).uppercased()
                if let first = upper.first {
                    chars[idx] = first
                }
                capNext = false
            } else if ch == "." || ch == "!" || ch == "?" {
                capNext = true
            } else if !ch.isWhitespace && ch != "\"" && ch != "'" && ch != "(" {
                capNext = false
            }
        }
        var out = String(chars).trimmingCharacters(in: .whitespacesAndNewlines)

        // 5. Add clean terminal punctuation on full sentences (>= 4 words) without mangling short fragments ("At 3pm")
        let wordList = out.split(whereSeparator: { $0.isWhitespace })
        if wordList.count >= 4, let lastChar = out.last, !".!?;:".contains(lastChar) {
            let firstWord = wordList.first.map { $0.lowercased().filter { $0.isLetter } } ?? ""
            if questionStarters.contains(firstWord) {
                out.append("?")
            } else {
                out.append(".")
            }
        }
        return out
    }

    private struct DictationRegex: @unchecked Sendable {
        let regex: NSRegularExpression
    }

    private static let scratchThatRegex: DictationRegex? = (try? NSRegularExpression(
        pattern: #"\b(?:(?:actually|wait|no)\s+)?scratch\s+that\b[,.!?]*"#,
        options: [.caseInsensitive]
    )).map(DictationRegex.init)

    private static func resolveScratchThat(_ input: String) -> String {
        guard let regex = scratchThatRegex?.regex else {
            return input
        }
        var current = input
        while let match = regex.firstMatch(in: current, range: NSRange(location: 0, length: (current as NSString).length)) {
            let ns = current as NSString
            let before = ns.substring(to: match.range.location).trimmingCharacters(in: .whitespacesAndNewlines)
            let after = ns.substring(from: match.range.location + match.range.length)
                .trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn: ",;")))
            // Keep any completed prior sentence before the scratched clause
            var preservedPrefix = ""
            if let lastTermIdx = before.lastIndex(where: { $0 == "." || $0 == "!" || $0 == "?" }) {
                preservedPrefix = String(before[...lastTermIdx]).trimmingCharacters(in: .whitespacesAndNewlines)
            }
            if preservedPrefix.isEmpty {
                current = after
            } else if after.isEmpty {
                current = preservedPrefix
            } else {
                current = preservedPrefix + " " + after
            }
        }
        return current.trimmingCharacters(in: .whitespacesAndNewlines)
    }
}

/// Minimal-RAM (<45 MB) Apple Speech + local Acoustic VAD wake-word & command listener:
/// - Adaptive RMS+ZCR VAD + `endAudio()` flush (~280–380 ms EOS-to-text instead of 1–2s!)
/// - Live streaming dictation ("type in the chat what's up guys" types words live AS you speak, $0)
/// - Skydive-style speculative mid-speech pre-launch & 200 ms early draft dispatch (cancels cleanly if you keep talking)
/// - Ignores pure punctuation/casing edits so timers never falsely reset
/// - Fires `onCommandReady` BEFORE deferring STT session restart (shaves 20–40 ms off critical path)
@MainActor
public final class WakeAndSTTManager {
    public static let shared = WakeAndSTTManager()

    public var onCommandReady: ((String, Bool) -> Void)?
    /// The words, whether they came from the open mic, and whether it is open that they were meant for Benson.
    public var onSteeringNote: ((String, Bool, Bool) -> Void)?
    public var onSpeculativeTarget: ((SpeculativeTarget) -> Void)?
    public var onSpeculativeDraftReady: ((String, Bool) -> Void)?
    public var onSpeculativeDraftCancelled: (() -> Void)?
    public var onSpeechOnset: (() -> Void)?
    public var onPerceptionWarmup: ((String) -> Void)?
    public var onLiveDictationStart: ((String?) -> Bool)?
    public var onLiveDictationDelta: ((String) -> Void)?
    public var onLiveDictationEnd: (() -> Void)?
    public var onLiveScroll: ((LiveScrollStep) -> Void)?
    public var onEmergencyStop: (() -> Void)?
    public var onQuickUndo: (() -> Void)?
    public var onSleepListening: (() -> Void)?
    public var onConfirmationDecision: ((Bool) -> Void)?
    /// What the user said about a typed message instead of yes or no, and whether it may stand for a yes.
    public var onMessageAnswer: ((_ answer: String, _ mayMeanYes: Bool) -> Void)?
    /// Said while a card asks for permission, and neither a yes nor a plain no.
    var onCardWords: ((_ said: String, _ soundsLikeNo: Bool) -> Void)?
    public var onSmartDictationReady: ((String) -> Void)?
    /// Optional ~20 Hz voice-level callback active ONLY while `setListeningMeterActive(true)` (0% idle cost).
    public var onListeningVoiceLevel: (@MainActor (Float) -> Void)?

    private nonisolated static let listeningMeterActiveLock = OSAllocatedUnfairLock(initialState: false)

    /// Thread-safe ~4 ns check for whether the listening voice-level meter should emit 20 Hz RMS updates.
    public nonisolated static var isListeningMeterActiveForAudioTap: Bool {
        listeningMeterActiveLock.withLock { $0 }
    }

    /// Enables or disables 20 Hz RMS voice-level emissions to `onListeningVoiceLevel` (0% idle cost when off).
    public func setListeningMeterActive(_ active: Bool) {
        Self.listeningMeterActiveLock.withLock { $0 = active }
        if !active {
            onListeningVoiceLevel?(0)
        }
    }

    /// Tests put one in its place that macOS knows nothing of.
    var microphone = Microphone()
    /// For tests of the microphone alone.
    var understandsSpeech = true
    /// What is said now is heard.
    private(set) var isMicrophoneOpen = false
    private var lastMicrophone: AudioObjectID?
    private var openingTask: Task<Void, Never>?
    private var openings = 0
    private var earlybirdStart: Task<Bool, Never>?
    private let requestBox = AudioRequestBox()
    private var stateCancellables: Set<AnyCancellable> = []
    private var recognizer: SFSpeechRecognizer?
    private var recognitionRequest: SFSpeechAudioBufferRecognitionRequest?
    private var recognitionTask: SFSpeechRecognitionTask?
    /// Type-erased holder for `#available(macOS 26.0, *) ModernSpeechEngine` so Jarvis builds cleanly on macOS 14+ target.
    private var modernEngineBox: AnyObject?
    private var usingModernAnalyzer: Bool = false
    private var usingEarlybird: Bool = false
    private var latestEarlybirdUpdate: EarlybirdUpdate?
    private var watchesForMicrophone = false
    private var routeChangeTask: Task<Void, Never>?
    /// When the microphone was last opened again after a change.
    private var lastRebuildAt: CFAbsoluteTime?
    /// How often in a row that did not last.
    private var shortLives = 0
    private var longWaitUntil: CFAbsoluteTime = 0

    /// Listening, or about to: the microphone opens in the background.
    public private(set) var isRunning = false
    private var preferOnDevice = true
    private var onDeviceCooldownUntil: Date = .distantPast
    private var consecutiveOnDeviceErrors = 0
    private var lastLoggedError = ""
    private var sessionGeneration: Int = 0
    var isCommandActive = false {
        didSet {
            requestBox.setCommandActive(isCommandActive)
            EarlybirdLocalSTT.shared.setCommandActive(isCommandActive)
            syncEarlybirdGuessGate()
            syncDormantWakeBias()
        }
    }
    private var isCommittingCommand = false {
        didSet { syncDormantWakeBias() }
    }
    /// Words that may be for Benson are coming in, or are being made out. A question that came up now would throw them away.
    var isHearingWords: Bool { (isCommandActive && !isCaptureHeldForMedia) || isCommittingCommand || steeringRefineTask != nil }
    /// What was said while the last command was still being transcribed. It is looked at as soon as that is done.
    private var saidMeanwhile: LateWords?
    private var activeCloudRefineID: UUID = UUID()
    private var isSteeringCapture = false {
        didSet { syncEarlybirdGuessGate() }
    }
    private var capturedViaWakeWord = false
    private var liveVoice = LiveVoice()
    private var roomVoices = RoomVoices()
    private var roomTask: Task<Void, Never>?
    /// How long the transcript was at the last look at who is talking.
    private var transcriptAtLook = 0
    private var capturedViaManualTrigger = false
    private var capturedViaPushToTalk = false
    private var pttModeAtCapture: PushToTalkMode = .command
    private var lastEmergencyStopAt: CFAbsoluteTime = 0
    private var hasFiredSpeculativeTarget = false {
        didSet {
            syncEarlybirdGuessGate()
            if !hasFiredSpeculativeTarget {
                EarlyOpener.shared.newSentence()
                EarlyArranger.shared.newSentence()
            }
        }
    }
    private var hasFiredSpeculativeDraft = false
    private var hasFiredPerceptionWarmup = false
    private var hasSentEndAudioFlush = false
    private var baselineTextBeforeCapture = ""
    private var latestCommandText = ""
    private var lastNormalizedCommand = ""
    private var lastCommandChangedAt: CFAbsoluteTime = 0
    /// The same for the words in the bar, which the voice pack hears better.
    private var liveWordsChangedAt: CFAbsoluteTime = 0

    // Live streaming dictation state ("type what's up guys" / "type in the chat ...")
    private var isLiveDictating = false {
        didSet { syncEarlybirdGuessGate() }
    }

    private func syncEarlybirdGuessGate() {
        let enabled = isCommandActive && !isSteeringCapture && !isLiveDictating && !hasFiredSpeculativeTarget
        EarlybirdLocalSTT.shared.setGuessEnabled(enabled)
    }

    private func syncDormantWakeBias(isSessionAwake: Bool? = nil, wakeWord: String? = nil) {
        let state = AppState.shared
        let awake = isSessionAwake ?? state.isSessionAwake
        let word = wakeWord ?? state.wakeWord
        // While something plays, an open mic needs the wake word as much as a sleeping one.
        let isDormant = isRunning && (!awake || state.isOpenMicHeldForMedia)
            && (!isCommandActive || isCaptureHeldForMedia) && !isCommittingCommand
        EarlybirdLocalSTT.shared.setDormantWakeBias(phrase: isDormant ? Self.wakeBiasPhrase(for: word) : nil)
    }
    private var liveDictationDeclined = false
    private var liveDictatedWords: [String] = []
    private var liveDictationPrefixTyped = false

    // Instant 0ms live-partial scrolling & 10-second Scroll Flow ("scroll down ... more ... more ... up")
    private var liveScrolledStepCount = 0
    private var isLiveScrollingPure = false
    /// The scroll flow as this utterance began: its own scrolls change it.
    private var scrollFlowAtCapture: (direction: LiveScrollDirection?, isOn: Bool) = (nil, false)
    /// The scrolls that ran while the command now being transcribed was spoken.
    private var committedLiveScroll: (done: Int, direction: LiveScrollDirection?, isOn: Bool) = (0, nil, false)
    private(set) var lastLiveScrollDirection: LiveScrollDirection?
    private var lastLiveScrollAt: CFAbsoluteTime = 0

    private var isInScrollFlow: Bool {
        lastLiveScrollDirection != nil && (CFAbsoluteTimeGetCurrent() - lastLiveScrollAt) < 10.0
    }

    private var silenceTimer: Task<Void, Never>?
    private var cloudRefineTask: Task<Void, Never>?
    private var steeringRefineTask: Task<Void, Never>?
    /// Closes the microphone once the last words from before the mute are on their way.
    private var closingTask: Task<Void, Never>?
    /// Waits for the end of "mute yourself".
    private var muteTask: Task<Void, Never>?
    private var confirmationVerifyTask: Task<Void, Never>?
    /// Waits for a plain "yes" to turn out to be the whole answer.
    private var plainYesTask: Task<Void, Never>?
    /// Waits for what is said about a typed message to end.
    private var messageAnswerTask: Task<Void, Never>?
    private var messageAnswer = ""
    private var spokenAnswerTask: Task<Void, Never>?
    /// The last times the user said yes to this question and Voice ID could not tell that it was them. One short word says
    /// little about a voice, two or three together say more.
    private var unsureYeses: [[Int16]] = []
    private var recycleTimer: Task<Void, Never>?
    private var restartTimer: Task<Void, Never>?
    private var openMicTimer: Task<Void, Never>?
    var openMicWindow = OpenMicWindow(startedAt: 0)
    private var smartTurnTask: Task<Void, Never>?
    private var isEnrollingSpeaker = false
    private var smartTurnStartedAt: CFAbsoluteTime = 0
    private var smartTurnPauseToken: Int = 0
    private var smartTurnEvaluatedToken: Int = -1
    private var smartTurnLastProb: Float?
    private var noRestInPause: (pause: Int, isLost: Bool)?
    private var confirmationArmedAt: Date = .distantPast
    private var lastProcessedTranscriptLength = 0
    /// Length of the last transcript seen, and where the speech of the current voice hold begins in it.
    private var lastTranscriptLength = 0
    private var voiceHoldTranscriptStart: Int?
    /// The latest fresh utterance that may start a voice hold: when it began (uptime) and where its words begin
    /// in the transcript. It starts the hold only once the recognizer writes a word (`startVoiceHoldIfWordsHeard`).
    private var pendingVoiceOnset: (uptime: Double, transcriptStart: Int)?
    /// When the last command or steering note was committed (uptime). Speech right after it is its tail.
    private var lastCommitUptime: Double = 0
    /// When the voice detector last heard a fresh utterance begin (uptime).
    private var lastVoiceOnsetUptime: Double?
    /// Where the words of the current utterance begin in the transcript (its length when the speech began).
    private var utteranceTextStart = 0
    /// When the speech of the current capture began (uptime).
    private var captureSpeechStart: Double = 0
    /// When the words of the current capture began (uptime).
    private var captureWordsBegan: Double = 0
    /// The current transcript holds words heard while something played; they are never part of a command.
    private var transcriptHasHeldWords = false
    /// Already said in the activity log that speech is being ignored, for what is playing now.
    private var hasLoggedHeldSpeech = false
    private var heldHintTask: Task<Void, Never>?
    /// When Benson last pressed pause (uptime), and when speech was heard to begin since.
    private var ownPauseUptime: Double?
    private var onsetsSinceOwnPause: [Double] = []
    /// The words in the bar (`startLivePreview`).
    private var previewTask: Task<Void, Never>?
    private var previewText = LivePreviewText()
    /// The last short utterance while something played that was no command (its words, normalized): not looked at again.
    private var decidedHeldWords = ""
    /// Earlybird heard the wake word of this capture while something played: until the voice pack hears it too, nothing
    /// happens on the words.
    private var wakeWordNeedsProof = false
    /// Where in the rings Earlybird had just heard it.
    private var wakeHeardCursor: Int64 = 0
    /// The voice pack listening for the wake word over what plays (`watchHeldSpeechForWakeWord`).
    private var heldWakeTask: Task<Void, Never>?

    /// Called off the audio thread when a fresh utterance begins.
    nonisolated static let voiceOnsetHook = OSAllocatedUnfairLock<(@Sendable () -> Void)?>(initialState: nil)
    /// Called off the audio thread when somebody much louder begins to speak after others did, with where in the audio.
    nonisolated static let louderVoiceHook = OSAllocatedUnfairLock<(@Sendable (Int64) -> Void)?>(initialState: nil)

    /// Somebody much louder begins to speak after others did: the user, close to the microphone. What the others said is
    /// not part of it, so listening starts afresh there. In the middle of their talk "Benson" would not be made out.
    /// While something plays, `OpenMicMediaPolicy` tells the user from the speakers.
    private func listenAfresh(from cursor: Int64) {
        guard isRunning, usingEarlybird, !isCommittingCommand, AppState.shared.phase != .confirming, !isEnrollingSpeaker,
              !requestBox.isMuted, !MediaPlaybackMonitor.shared.isPlaying, !transcriptHasHeldWords else { return }
        if isCommandActive {
            guard !capturedViaWakeWord, !capturedViaManualTrigger, !capturedViaPushToTalk, !isLiveDictating, liveScrolledStepCount == 0,
                  !(isVoiceChecked && liveVoice.isKnown),
                  let usual = usualLoudness else { return }
            let before = requestBox.loudness(from: requestBox.currentCommandStartCursor(), to: cursor)
            guard SpeechLoudness.whoSpoke(before, usual: usual) == .somebodyElse else { return }
            if !isVoiceChecked { othersHeard = OthersHeard(loudness: before, until: uptime(at: cursor)) }
            withdrawLiveWork()
            invalidateFinalPass()
            if captureContinuesLastCommand { JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson() }
            captureContinuesLastCommand = false
            isSomebodyElse = false
            isCommandActive = false
            isSteeringCapture = false
            latestCommandText = ""
            lastNormalizedCommand = ""
            hasSentEndAudioFlush = false
            lastAcousticSilenceMs = 0
            // The open mic starts a command only while Benson is not listening to one.
            resetPhaseToSleepingIfIdle()
        }
        sessionGeneration += 1
        silenceTimer?.cancel()
        silenceTimer = nil
        cancelPendingBareWake()
        resetSmartTurnPauseState(clearAudio: true)
        latestEarlybirdUpdate = nil
        lastProcessedTranscriptLength = 0
        forgetTranscript()
        let began = uptime(at: cursor)
        lastVoiceOnsetUptime = began
        if !JarvisOrchestrator.shared.isVoiceHoldActive { pendingVoiceOnset = (began, 0) }
        requestBox.listenAfresh(from: cursor, forgetEarlier: true) { EarlybirdLocalSTT.shared.resetStream() }
    }

    private func uptime(at cursor: Int64) -> Double {
        ProcessInfo.processInfo.systemUptime - Double(requestBox.currentWriteCursor() - cursor) / 16_000
    }

    /// A fresh utterance began. By itself it holds nothing: noise, a cough, the room or the end of the command's
    /// own last word open the voice detector too, so the hold waits for the recognizer's first word. Never for
    /// Benson's own voice (the microphone is muted while it speaks) or its chimes. While something plays, the words
    /// must name Benson (`startVoiceHoldIfWordsHeard`).
    func handleVoiceOnset() {
        let now = ProcessInfo.processInfo.systemUptime
        lastVoiceOnsetUptime = now
        utteranceTextStart = lastTranscriptLength
        decidedHeldWords = ""
        if ownPauseUptime != nil { onsetsSinceOwnPause.append(now) }
        guard !JarvisOrchestrator.shared.isVoiceHoldActive else { return }
        guard !isEnrollingSpeaker,
              !DarianTTSPlayer.shared.isSpeaking,
              now > SoundCuePlayer.shared.playingUntilUptime + 0.3 else {
            pendingVoiceOnset = nil
            return
        }
        pendingVoiceOnset = (ProcessInfo.processInfo.systemUptime, lastTranscriptLength)
    }

    /// While a task runs, the first real word of fresh speech starts the voice hold (`VoiceHoldPolicy.shouldStartHold`):
    /// new actions wait until it is clear whether the words are for Benson. The hold hears everything said since
    /// the speech began.
    private func startVoiceHoldIfWordsHeard(lower: String) {
        guard let onset = pendingVoiceOnset else { return }
        let state = AppState.shared
        guard JarvisOrchestrator.shared.hasRunningTask,
              state.phase != .confirming,
              !isEnrollingSpeaker,
              !DarianTTSPlayer.shared.isSpeaking else { return }
        var start = onset.transcriptStart
        if lower.count < start {
            // The recognizer began a new transcript since the onset.
            start = 0
            pendingVoiceOnset = (onset.uptime, 0)
        }
        let from = lower.index(lower.startIndex, offsetBy: min(start, lower.count))
        let heard = String(lower[from...])
        let onsetMsAfterCommit: Int? = lastCommitUptime > 0
            ? Int(((onset.uptime - lastCommitUptime) * 1000).rounded())
            : nil
        let continues = !isSomebodyElse && speechContinuesLastCommand(onsetUptime: onset.uptime)
        guard VoiceHoldPolicy.shouldStartHold(
            heard: heard,
            onsetMsAfterCommit: onsetMsAfterCommit,
            wakeWord: state.wakeWord,
            wakeWordRequired: !state.isSessionAwake || (isSpeechHeldForMedia() && !isRestOfCommand),
            continuesCommand: continues
        ) else { return }
        // In a busy room the words wait until it is clear whose they are (`lookWhoIsTalking`).
        if isRoomBusy, heardByVoiceID != .user { return }
        pendingVoiceOnset = nil
        voiceHoldTranscriptStart = start
        JarvisOrchestrator.shared.beginVoiceHold(continuingCommand: continues)
        if JarvisOrchestrator.shared.isVoiceHoldActive {
            JarvisOrchestrator.shared.updateVoiceHold(utterance: heard)
        }
    }
    /// How the latest command was addressed; nil when Benson's name was not in it, or a key or button started it.
    private var lastCommittedAddress: SpokenAddress?
    /// What was heard besides the words of the latest command.
    private var lastHeardSounds: [String] = []
    /// The live transcript when the name was heard, for the capture under way.
    private var transcriptWithName = ""
    /// The capture under way began with the name while Benson was asleep.
    private var captureWokeBenson = false
    /// The words being transcribed now came from the open mic, without the name, a key or a button.
    private var isCommitFromOpenMic = false
    /// Words for the running task with the name in them, still being transcribed.
    private var namedSteeringID: UUID?

    /// This Mac's final pass, started at the first pause on the whole utterance so far (the voice pack, wake word
    /// cut out of the audio). It runs during the end-of-speech wait and is reused at commit when no speech resumed,
    /// so always hearing the whole utterance again adds little time. Its text also seeds the speculative draft.
    private struct FinalPass {
        let id: Int
        let covers: FinalPassCover
        let task: Task<LocalCommandPass, Never>
        /// What it heard, once it is done.
        var text: String?
        /// What can be done at a pause, before the command is complete, has been done (`actOnFinalPass`).
        var isActedOn = false
        /// How long it had been quiet when it began.
        let quietMs: Int
    }
    private var finalPass: FinalPass?
    /// The pass for the words in the bar that runs now. The final pass stops it.
    private var previewPass: Task<LocalTranscription?, Never>?
    /// Shows what is said on the card that waits for an answer.
    private var cardWordsTask: Task<Void, Never>?
    private var finalPassCounter: Int = 0
    /// Where the wake word ends in the current window, once a pass found it for certain (`WakeWordAudioCut.isSteady`).
    private var utteranceWakeCut: (windowStart: Int64, cut: KnownWakeCut)?
    /// Speech that resumes this soon after a command was committed, while nothing irreversible has run for it, is
    /// joined to it and the whole thing transcribed again (`commitContinuation`).
    nonisolated static let continuationMergeWindowSeconds: Double = 1.5

    /// True when the command, heard again with what followed, has the words it had.
    nonisolated static func addsNothing(to first: String, _ whole: String) -> Bool {
        func words(_ s: String) -> [String] {
            s.lowercased().split(whereSeparator: \.isWhitespace)
                .map { $0.trimmingCharacters(in: CharacterSet(charactersIn: ".,!?:;\"¿¡…")) }
                .filter { !$0.isEmpty }
        }
        return words(first) == words(whole)
    }

    /// What the caller says this soon after their last words to Benson goes with them, also when the task has done something
    /// by then and the two can no longer be joined: the rest of a message often reads like talk about somebody else. It
    /// goes by the voice and the time, never by the words. A voice that is not known for sure is judged as other speech is.
    nonisolated static let restSeconds: Double = 3.0
    /// Benson's name this soon after other words to Benson: who is meant is read from both together (`SpokenAddress.following`).
    nonisolated static let sameBreathSeconds: Double = 6.0
    nonisolated static func isTheRest(gap: Double, isTheCaller: Bool) -> Bool {
        isTheCaller && gap >= 0 && gap <= restSeconds
    }

    /// Whether the recording still holds the command from its first word on: not when it is too long ago, or when what
    /// was recorded before a later moment may no longer be used.
    nonisolated static func isWhole(commandStart: Int64, end: Int64, usableFrom: Int64, kept: Int64) -> Bool {
        commandStart >= usableFrom && end - commandStart <= kept
    }

    /// Handing a command over takes a while on a slow Mac, and the person may have gone on speaking in it. Where the
    /// sound after the command begins (positions in the recording), or nil when nobody spoke since.
    nonisolated static func startOfWhatFollowed(mutedUntil: Int64, committedUntil: Int64, lastSpeech: Int64) -> Int64? {
        let since = max(mutedUntil, committedUntil)
        return lastSpeech > since ? since : nil
    }
    /// The command committed last, while it may still take a continuation.
    private struct CommittedCommand {
        /// The text the orchestrator was given.
        let text: String
        /// The task it started.
        let taskID: UUID
        let committedUptime: Double
        /// Where in the recording it was said: more than one stretch when somebody else talked in between.
        let said: [Range<Int64>]
        var windowStart: Int64 { said[0].lowerBound }
        let viaWakeWord: Bool
        let fromOpenSession: Bool
        let address: SpokenAddress?
        /// Scrolls that ran while it was spoken.
        var liveScrolls = 0
        /// How loud it was said (`SpeechLoudness`).
        var loudness: Float
        /// How often it was taken for finished so far.
        var pieces = 1
        /// How loud what plays is at the microphone, when that is known (`playedLoudness`).
        var played: Float?
    }
    /// The voice in what was said up to a pause. It is ready well before the command is handed over, and nothing waits for it.
    private struct VoiceAtPause {
        let sessionGen: Int
        let from: Int64
        let lastSpeechCursor: Int64
        let task: Task<CallerVoice.Heard?, Never>
        var heard: CallerVoice.Heard?
        var isDone = false
    }
    private var voiceAtPause: VoiceAtPause?
    /// How much longer than the pause a command waits for its voice check.
    private nonisolated static let longestWaitForVoiceMs = 250
    /// The voice in what goes on being said from a cursor on, after 1, 2 and 4 seconds of it.
    private var voiceSoFar: (from: Int64, seconds: Int, isDone: Bool, heard: CallerVoice.Heard?)?
    /// What was left out last, until something is taken again.
    private var othersHeard: OthersHeard? {
        didSet { othersLastHeard = othersHeard?.until ?? othersLastHeard }
    }
    /// When anybody else was heard at all (uptime).
    private var othersLastHeard: Double?
    /// The words that were just handed over, when they may be somebody else's: the words, or the model, tell.
    private var maybeOthers: OthersHeard?
    private var caller = CallerVoice()
    /// The voice of the command that is being handed over (`notePendingCommit`).
    private var voiceOfThisCommand: Task<CallerVoice.Heard?, Never>?
    private var lastCommittedCommand: CommittedCommand?
    /// Set just before a command is handed over, so `dispatchFinalText` can remember the task it started.
    private var pendingCommitWindow: (said: Range<Int64>, viaWakeWord: Bool, fromOpenSession: Bool, address: SpokenAddress?, loudness: Float,
                                      voice: Task<CallerVoice.Heard?, Never>?, played: Float?)?
    /// How loud what plays was before the command that is being handed over.
    private var playedWithThisCommand: Float?
    /// The current capture began within the merge window of `lastCommittedCommand`.
    private var captureContinuesLastCommand = false
    /// The same, after a command by name, and it is the user who goes on, also when something plays (`isRestOfCommand`).
    private var captureIsTheRest = false
    /// Where in the audio the speech began that goes on with it.
    private var continuesFrom: Int64 = 0
    /// What is being heard is too quiet for the user (`SpeechLoudness`).
    private var isSomebodyElse = false
    /// For the log: what spoke against the words that were left out last.
    private var leftOutBecause = ""
    /// How loud the user's last commands were since Benson woke up.
    private var userLoudness: [Float] = []
    private var usualLoudness: Float? { userLoudness.isEmpty ? nil : userLoudness.sorted()[userLoudness.count / 2] }
    /// Deferred bare wake ("a benson" with nothing after it): the transcript being watched and its timer.
    private var pendingBareWakeText: String?
    private var pendingBareWakeTask: Task<Void, Never>?
    /// Silence already elapsed when the VAD last reported it (feeds the stage timings at commit).
    private var lastAcousticSilenceMs: Int = 0
    /// When the pause above was last reported, and how long it has to be to end the turn.
    private var lastSilenceTickAt: CFAbsoluteTime = 0
    private var pauseTargetMs: Int = 0
    /// When the speaker went on after a pause, until new words arrive (0: not since the last words).
    private var speechResumedAt: CFAbsoluteTime = 0
    /// Set once per mic-failure episode so the user is told once, not on every retry.
    private var hasReportedMicFailure = false
    /// Runs while Benson waits to see whether a microphone turns up.
    private var microphoneSearch: Task<Void, Never>?
    /// Whether this Mac has a microphone at all. Tests replace it.
    var hasMicrophone: () -> Bool = { AudioInputDevices.isThereOne }
    private static var noMicrophoneNote: String {
        "No microphone is connected. You can still type to \(AssistantName.current), and it starts listening when you connect one."
    }
    private static let couldNotStartNote = "The microphone could not start. Another app may be holding it."
    private static var noAnswerNote: String {
        "macOS does not answer when \(AssistantName.current) asks for the microphone. Opening \(AssistantName.current) again usually helps."
    }

    // Control words (stop, confirm, deny, sleep, filler) and the wake and endpoint
    // constants live in `Resources/Shared/voice-lexicon.json`, loaded through `VoiceLexicon.active`
    // so the macOS and Windows apps share one copy.
    private nonisolated static var stopWords: Set<String> { VoiceLexicon.active.stopWords }
    /// Distinct confirmation phrases, which count anywhere in an answer. A plain "yes" counts only alone: `isPlainYes`.
    private nonisolated static var confirmWords: Set<String> { VoiceLexicon.active.confirmWords }

    /// Known UI text-input target nouns for live streaming dictation ("type in the chat ...").
    private nonisolated static let liveDictationBoxNouns: Set<String> = [
        "chat", "chat box", "chatbox", "search", "search bar", "search box",
        "message", "message box", "comment", "comment box", "reply", "reply box",
        "input", "text box", "textbox", "box", "field", "composer", "bar",
        "address bar", "url bar", "subject", "note", "notes", "prompt"
    ]

    private init() {
        Self.voiceOnsetHook.withLock {
            $0 = { Task { @MainActor in WakeAndSTTManager.shared.handleVoiceOnset() } }
        }
        Self.louderVoiceHook.withLock {
            $0 = { from in Task { @MainActor in WakeAndSTTManager.shared.listenAfresh(from: from) } }
        }
    }

    public func requestPermissions(includeSpeech: Bool? = nil) async -> (mic: Bool, speech: Bool) {
        let state = AppState.shared
        let mic = await AudioCallbackBridge.requestMicrophoneAccess()
        let canUseEarlybirdOnly = EarlybirdLocalSTT.isAvailableOnDisk()
            && state.sttMode.usesEarlybirdTriggerWhenAvailable
        // Commands in a language the voice pack does not cover need Apple's speech recognition.
        let shouldRequestSpeech = includeSpeech ?? (!canUseEarlybirdOnly || SpeechLanguagePlan.current.appleCommandLocale != nil)
        let speech: Bool
        if shouldRequestSpeech {
            speech = await AudioCallbackBridge.requestSpeechAccess()
        } else {
            speech = SFSpeechRecognizer.authorizationStatus() == .authorized
        }
        state.permissions.microphone = mic
        state.permissions.speechRecognition = speech
        if mic && (speech || canUseEarlybirdOnly) && state.isWakeListeningEnabled && !isRunning {
            startListening()
        }
        return (mic, speech)
    }

    public func requestSpeechPermission() async -> Bool {
        let speech = await AudioCallbackBridge.requestSpeechAccess()
        let state = AppState.shared
        state.permissions.speechRecognition = speech
        if speech && state.permissions.microphone && state.isWakeListeningEnabled && !isRunning {
            startListening()
        }
        return speech
    }

    private static func contextualStrings(for wakeWord: String) -> [String] {
        let base = wakeWord.trimmingCharacters(in: .whitespacesAndNewlines)
        var list: [String] = []
        if !base.isEmpty {
            let cap = base.prefix(1).uppercased() + base.dropFirst()
            list.append(cap)
            if base.lowercased() != cap.lowercased() {
                list.append(base)
            }
            for v in wakeWordVariants(for: base).prefix(4) where !list.contains(where: { $0.caseInsensitiveCompare(v) == .orderedSame }) {
                list.append(v.prefix(1).uppercased() + v.dropFirst())
            }
        }
        let defaults = [
            "Benson", "Brave", "WhatsApp", "Chrome", "Safari",
            "Slack", "Notion", "Figma", "Terminal", "VS Code", "OpenAI", "Anthropic",
            "confirm", "cancel", "abort", "new session", "clear drawings", "type in the chat"
        ]
        for item in defaults where !list.contains(where: { $0.caseInsensitiveCompare(item) == .orderedSame }) {
            list.append(item)
        }
        return list
    }

    /// Upper ceiling on `ambientFloorRMS` so call/speaker bleed can NEVER ratchet VAD onset out of reach.
    public nonisolated static let maxAmbientFloorRMS: Float = 0.016

    public nonisolated static func vadThresholds(ambientFloorRMS: Float) -> (onset: Float, hold: Float) {
        let clamped = min(maxAmbientFloorRMS, max(0.0006, ambientFloorRMS))
        let onset = min(0.034, max(0.0028, clamped * 2.1))
        let hold = min(0.022, max(0.0015, clamped * 1.35))
        return (onset, hold)
    }

    /// Quiet after which what goes on more quietly is somebody else (`FrontVoice`).
    nonisolated static let quietEndsSpeechSeconds = 0.15

    /// True when the audio has been below the speech level long enough for a pause, before Silero's block is complete. A
    /// voice too soft for that level still counts as speech when Silero hears it in a block that began after the quiet did
    /// (its first 100 ms may hold an echo).
    public nonisolated static func hasGoneQuiet(
        rms: Float, hold: Float, lastLoudAt: CFAbsoluteTime, now: CFAbsoluteTime, silero: SileroVADController.Snapshot
    ) -> Bool {
        guard rms <= hold, lastLoudAt > 0 else { return false }
        let quiet = now - lastLoudAt
        guard quiet >= PauseReport.beginsSeconds, quiet < 3 else { return false }
        let blockStart = silero.updatedAt - SileroVADController.blockSeconds
        return silero.probability < SileroVADController.speechThreshold || blockStart < lastLoudAt + 0.1
    }

    public nonisolated static func updatedAmbientFloorRMS(
        current: Float,
        sampleRMS: Float,
        speechActive: Bool
    ) -> Float {
        let clampedCurrent = min(maxAmbientFloorRMS, max(0.0006, current))
        let (onset, _) = vadThresholds(ambientFloorRMS: clampedCurrent)
        if sampleRMS < onset * 0.85 {
            let alpha: Float = sampleRMS < clampedCurrent ? 0.14 : 0.008
            return min(maxAmbientFloorRMS, max(0.0006, clampedCurrent * (1.0 - alpha) + sampleRMS * alpha))
        }
        if !speechActive && sampleRMS <= maxAmbientFloorRMS * 2.0 {
            let alpha: Float = 0.004
            let target = min(sampleRMS, maxAmbientFloorRMS)
            return min(maxAmbientFloorRMS, max(0.0006, clampedCurrent * (1.0 - alpha) + target * alpha))
        }
        return clampedCurrent
    }

    /// A voice, and how loud it is, are known by how they sound at one microphone.
    private func listens(on device: MicrophoneDevice) {
        clearMicFailure()
        isMicrophoneOpen = true
        AudioInputDevices.activeOverrideUID = device.pinned?.uid
        if let lastMicrophone, lastMicrophone != device.id {
            recentLevels = []
            forgetCaller()
        }
        lastMicrophone = device.id
    }

    /// Another microphone was chosen in Settings. What is being said goes on.
    public func applyInputDevicePreferenceChange() {
        guard isRunning else { return }
        handleAudioConfigurationChange(isChosen: true)
    }

    /// Tells the user once per episode that the microphone could not start, instead of only logging it. `reopens`: only
    /// opening Benson again helps.
    private func reportMicFailure(_ detail: String, reopens: Bool = false) {
        AppState.shared.micFailureNote = detail
        guard !hasReportedMicFailure else { return }
        hasReportedMicFailure = true
        AppState.shared.recordError(Self.cannotHear(detail))
        // Playing a sound could wait for macOS just the same.
        if !reopens { SoundCuePlayer.shared.play(.error) }
        AppState.shared.showReply(
            Self.cannotHear(detail),
            autoHideAfter: reopens ? 60 : 10,
            speak: false,
            actionLabel: reopens ? "Reopen" : "Retry"
        ) {
            if reopens { AppUpdater.shared.reopen() } else { WakeAndSTTManager.shared.retryMicrophone() }
        }
    }

    private static func cannotHear(_ why: String) -> String { "\(AssistantName.current) can't hear you. \(why)" }

    private func clearMicFailure() {
        hasReportedMicFailure = false
        let state = AppState.shared
        guard let note = state.micFailureNote else { return }
        state.micFailureNote = nil
        // The card that said so is no longer true.
        if state.replyText == Self.cannotHear(note) { state.dismissReply() }
    }

    /// If it does not work again, that is worth saying again.
    private func startListeningByHand() {
        clearMicFailure()
        startListening()
    }

    /// The "Retry" button after a failure, and what a newly connected microphone does.
    public func retryMicrophone() {
        clearMicFailure()
        stopListening()
        if AppState.shared.isWakeListeningEnabled {
            startListening()
        }
    }

    /// How long to wait before the microphone is set up again. Setting it up can itself bring the next change, and then the
    /// Mac's microphone sign blinks for as long as that goes round. So when it does not last, each try waits longer.
    nonisolated static func rebuildDelaysMs(shortLives: Int) -> [UInt64] {
        let first: UInt64 = [250, 250, 1_000, 3_000, 8_000, 20_000][min(max(shortLives, 0), 5)]
        return [first, 450, 800, 1_200, 1_800]
    }

    /// Set up, and changed again this soon: it did not hold.
    nonisolated static let shortLifeSeconds: Double = 3

    /// What the audio thread reports back: the meter level, silence and resumed speech of a command, idle silence.
    private static func makeTapCallbacks() -> AudioTapCallbacks {
        AudioTapCallbacks(
            onLevel: { level in
                Task { @MainActor in
                    if PopoverMetricsState.shared.isVisible {
                        AppState.shared.micLevel = level
                    }
                    if WakeAndSTTManager.isListeningMeterActiveForAudioTap {
                        WakeAndSTTManager.shared.onListeningVoiceLevel?(level)
                    }
                }
            },
            onAcousticSilence: { silenceMs in
                Task { @MainActor in
                    WakeAndSTTManager.shared.handleAcousticSilence(silenceMs: silenceMs)
                }
            },
            onSpeechResumed: {
                Task { @MainActor in
                    WakeAndSTTManager.shared.handleSpeechResumed()
                }
            },
            onEarlybirdIdleSilence: {
                Task { @MainActor in
                    WakeAndSTTManager.shared.handleEarlybirdIdleSilence()
                }
            }
        )
    }

    // MARK: - Speech from files (tests)

    /// Starts the voice loop with no microphone: tests feed it recorded audio through `makeFileAudioSink`, at the pace of the
    /// clock, through the same path as the microphone's sound.
    func startWithoutMicrophone() async -> Bool {
        guard !isRunning else { return false }
        isRunning = true
        SpeechEnhancerController.shared.microphone(isOn: true)
        requestBox.beginRecording()
        let ok = await EarlybirdLocalSTT.shared.startStreaming { [weak self] update in
            guard let self, self.isRunning, self.usingEarlybird else { return }
            self.handleEarlybirdUpdate(update)
        }
        guard ok else {
            isRunning = false
            SpeechEnhancerController.shared.microphone(isOn: false)
            return false
        }
        usingEarlybird = true
        requestBox.setEarlybirdFeed(EarlybirdLocalSTT.shared.makeAudioFeedHandler())
        observeSession()
        syncDormantWakeBias()
        return true
    }

    /// Takes file audio one piece at a time, off the main actor, as the microphone's sound comes.
    func makeFileAudioSink() -> @Sendable (AVAudioPCMBuffer) -> Void {
        let box = requestBox
        let callbacks = Self.makeTapCallbacks()
        return { buffer in box.append(buffer, at: ProcessInfo.processInfo.systemUptime, callbacks: callbacks) }
    }

    /// The same for audio that says when it was heard.
    func makeTimedAudioSink() -> @Sendable (AVAudioPCMBuffer, Double) -> Void {
        let box = requestBox
        let callbacks = Self.makeTapCallbacks()
        return { buffer, seconds in box.append(buffer, at: seconds, callbacks: callbacks) }
    }

    var isOutputSpeechMuted: Bool { requestBox.isMuted }
    var earliestUsableAudioCursor: Int64 { requestBox.floorCursor }

    /// Forgets everything heard so far, between two test clips.
    func resetBetweenFiles() {
        cancelPendingCloudSTT()
        cancelPendingCaptureForExternalCommand()
        lastCommittedCommand = nil
        beginRecognitionSession()
    }

    /// Headphones, a microphone that is connected or unplugged, a Mac that woke up: is it still the right microphone, and does
    /// it hear? A Mac mini, Mac Studio or Mac Pro has none of its own, so this is also how Benson learns of the first one.
    private func watchForMicrophone() {
        guard !watchesForMicrophone else { return }
        watchesForMicrophone = true
        let look: @Sendable () -> Void = { Task { @MainActor in WakeAndSTTManager.shared.microphonesChanged() } }
        AudioInputDevices.onChange(look)
        NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.didWakeNotification, object: nil, queue: nil) { _ in look() }
    }

    private func microphonesChanged() {
        if isRunning { handleAudioConfigurationChange() } else { microphoneMayHaveBeenConnected() }
    }

    private func microphoneMayHaveBeenConnected() {
        let state = AppState.shared
        guard hasReportedMicFailure, !isRunning, state.isWakeListeningEnabled, !state.isListeningPausedForLock,
              state.permissions.microphone, hasMicrophone() else { return }
        retryMicrophone()
    }

    /// Setup and Settings ask to listen again and again while they are open, so one search runs to its end and
    /// says there is no microphone. Connecting one later starts listening.
    private func searchForMicrophone() {
        guard !hasReportedMicFailure, microphoneSearch == nil else { return }
        AppState.shared.appendLog("No microphone is connected yet")
        microphoneSearch = Task { @MainActor [weak self] in
            // After login a microphone can turn up a few seconds late.
            try? await Task.sleep(for: .milliseconds(4_500))
            guard !Task.isCancelled, let self else { return }
            self.microphoneSearch = nil
            guard !self.isRunning, AppState.shared.isWakeListeningEnabled else { return }
            if self.hasMicrophone() {
                self.startListening()
            } else {
                self.reportMicFailure(Self.noMicrophoneNote)
            }
        }
    }

    /// The only place that opens the microphone, so nothing gets around mute. macOS does it in the background: nothing waits
    /// for it but what follows here. `again`: Benson listened already, and what was said until now is over.
    private func openMicrophoneNow(again: Bool) async -> Microphone.Answer {
        // Turned off again before it came to this.
        guard !Task.isCancelled, !AppState.shared.isMuted else { return .notWanted }
        guard hasMicrophone() else { return .failed("there is none") }
        let box = requestBox, callbacks = Self.makeTapCallbacks(), enhancer = SpeechEnhancerController.shared
        box.setSpeechEnhancer(enhancer)
        microphone.onLateOpening = { [weak self] in self?.microphoneOpenedLate() }
        openings += 1
        let number = openings
        // Usually it takes a moment that nobody notices.
        let notice = Task { @MainActor [weak self] in
            try? await Task.sleep(for: .milliseconds(400))
            if !Task.isCancelled, self?.openings == number { AppState.shared.isMicrophoneStarting = true }
        }
        let answer = await microphone.open(
            preferring: AppState.shared.preferredInputDeviceUID,
            before: {
                enhancer.stopTapForMicrophone()
                if again { box.beginRecording() }
            },
            hear: { sound, seconds in box.append(sound, at: seconds, callbacks: callbacks) },
            changed: { Task { @MainActor in WakeAndSTTManager.shared.microphonesChanged() } }
        )
        notice.cancel()
        if number == openings { AppState.shared.isMicrophoneStarting = answer.isWorthAnotherTry }
        switch answer {
        case .opened(let device):
            AppState.shared.appendLog("Microphone on (\(device.kind), \(Int(device.rate)) Hz)")
            listens(on: device)
            enhancer.microphoneHasOpened()
        case .asBefore(let device):
            listens(on: device)
            enhancer.microphone(isOn: true)
        case .failed, .silent:
            isMicrophoneOpen = false
        case .notWanted:
            break
        }
        return answer
    }

    /// Looks whether the microphone is still the right one and hears, and opens it again if not: AirPods that join a call
    /// change how they send sound. Tries for a while, so that Benson never stays deaf.
    /// Muted, or with the screen locked, the microphone stays closed: headphones that connect do not open it again.
    func handleAudioConfigurationChange(isChosen: Bool = false) {
        guard AppState.shared.hearsAnswers, isRunning || hasMicrophone() else { return }
        let now = CFAbsoluteTimeGetCurrent()
        // Already waiting longer: further changes do not push that back.
        guard isChosen || now >= longWaitUntil else { return }
        let wasShort = lastRebuildAt.map { now - $0 < Self.shortLifeSeconds } ?? false
        let lives = wasShort && !isChosen ? shortLives + 1 : 0
        var retryDelaysMs = Self.rebuildDelaysMs(shortLives: lives)
        if isChosen { retryDelaysMs[0] = 0 }
        longWaitUntil = lives > 1 ? now + Double(retryDelaysMs[0]) / 1_000 : 0
        let earlier = routeChangeTask, first = openingTask
        earlier?.cancel()
        routeChangeTask = Task { @MainActor [weak self] in
            // A headset tells of changes while its microphone opens. That goes on to its end, and then this looks.
            await earlier?.value
            await first?.value
            for (attempt, delayMs) in retryDelaysMs.enumerated() {
                try? await Task.sleep(nanoseconds: delayMs * 1_000_000)
                guard !Task.isCancelled, let self, AppState.shared.hearsAnswers else { return }
                switch await self.openMicrophoneNow(again: true) {
                case .opened(let device):
                    self.isRunning = true
                    (self.lastRebuildAt, self.shortLives) = (CFAbsoluteTimeGetCurrent(), lives)
                    if lives == 3 { AppState.shared.appendLog("The microphone keeps changing by itself; waiting longer between tries") }
                    SpeechEnhancerController.shared.resetDelayAndState()
                    self.rewireActiveSpeechBackend(for: device)
                    return
                case .asBefore, .notWanted:
                    return
                case .silent:
                    return self.microphoneDoesNotAnswer()
                case .failed(let why):
                    if attempt == 0 { AppState.shared.appendLog("The microphone did not open again (\(why)); trying on") }
                }
            }
            guard !Task.isCancelled else { return }
            self?.microphoneDidNotOpen()
        }
    }

    private func microphoneDidNotOpen() {
        AppState.shared.appendLog("The microphone did not open; waiting for the next change")
        endListening()
        reportMicFailure(hasMicrophone() ? Self.couldNotStartNote : Self.noMicrophoneNote)
    }

    /// macOS keeps the microphone waiting. The rest of Benson goes on, and should it still open, Benson listens again.
    private func microphoneDoesNotAnswer() {
        AppState.shared.appendLog("macOS has not opened the microphone for \(Microphone.patience.components.seconds) s, and does not say why")
        endListening(stillWaiting: true)
        reportMicFailure(Self.noAnswerNote, reopens: true)
    }

    private func microphoneOpenedLate() {
        guard AppState.shared.hearsAnswers else { return microphone.close() }
        AppState.shared.appendLog("macOS has opened the microphone after all")
        startListening()
    }

    /// Nothing is heard from now on. macOS turns it off in the background. `stillWaiting`: it has not opened it yet, and
    /// should it still do so, that is wanted.
    private func closeMicrophone(stillWaiting: Bool = false) {
        if !stillWaiting { microphone.close() }
        isMicrophoneOpen = false
        SpeechEnhancerController.shared.microphone(isOn: false)
    }

    public func startListening() {
        guard !isRunning, !AppState.shared.isMuted else { return }
        // Setup asks again and again. macOS still owes an answer, and that was said.
        guard !hasReportedMicFailure || !microphone.isUnanswered else { return }
        isRunning = true

        observeSession()
        MediaPlaybackMonitor.shared.setActive(AppState.shared.isSessionAwake)
        syncDormantWakeBias()

        watchForMicrophone()
        guard hasMicrophone() else {
            isRunning = false
            LiveCaptionState.shared.clear()
            searchForMicrophone()
            return
        }
        // Now, not once it is open: what starts right after this counts from here.
        requestBox.beginRecording()
        // It loads while the microphone opens.
        if usesEarlybird, understandsSpeech { startEarlybird() }
        openingTask = Task { @MainActor [weak self] in
            guard let answer = await self?.openMicrophoneNow(again: false), let self else { return }
            switch answer {
            case .opened(let device), .asBefore(let device):
                self.startSpeechBackend(for: device)
            case .failed(let why):
                AppState.shared.appendLog("The microphone did not open (\(why)); trying again")
                // Held open by a key, with listening off, there is no time for more.
                if AppState.shared.hearsAnswers { self.handleAudioConfigurationChange() } else { self.microphoneDidNotOpen() }
            case .silent:
                self.microphoneDoesNotAnswer()
            case .notWanted:
                break
            }
        }
    }

    private var usesEarlybird: Bool {
        AppState.shared.sttMode.usesEarlybirdTriggerWhenAvailable && EarlybirdLocalSTT.isAvailableOnDisk()
    }

    private func startSpeechBackend(for device: MicrophoneDevice) {
        guard understandsSpeech else { return }
        guard usesEarlybird else { return startAppleSpeechBackend(for: device) }
        guard !usingEarlybird else { return }
        let earlybird = startEarlybird()
        Task { @MainActor [weak self] in
            if await !earlybird.value { self?.startAppleSpeechBackend(for: device) }
        }
    }

    /// Its value is false when it cannot run, and Apple's speech recognition has to do instead.
    @discardableResult
    private func startEarlybird() -> Task<Bool, Never> {
        if let earlybirdStart { return earlybirdStart }
        let start = Task { @MainActor [weak self] in
            defer { self?.earlybirdStart = nil }
            return await self?.loadEarlybird() ?? true
        }
        earlybirdStart = start
        return start
    }

    private func loadEarlybird() async -> Bool {
        let ok = await EarlybirdLocalSTT.shared.startStreaming { [weak self] update in
            guard let self, self.isRunning, self.usingEarlybird else { return }
            self.handleEarlybirdUpdate(update)
        }
        guard isRunning, AppState.shared.sttMode.usesEarlybirdTriggerWhenAvailable else {
            if ok { EarlybirdLocalSTT.shared.unloadFromMemory() }
            return true
        }
        usingEarlybird = ok
        guard ok else {
            requestBox.setEarlybirdFeed(nil)
            AppState.shared.appendLog("Earlybird unavailable — falling back to Apple Speech")
            return false
        }
        latestEarlybirdUpdate = nil
        requestBox.setEarlybirdFeed(EarlybirdLocalSTT.shared.makeAudioFeedHandler())
        syncDormantWakeBias()
        let packNote = ParakeetLocalSTT.isModelDownloaded()
            ? "; \(ParakeetLocalSTT.activeChoice.shortName) hears every command and writes the live words"
            : ""
        AppState.shared.appendLog("Speech engine: Earlybird-29M for the wake word\(packNote)")
        return true
    }

    private func rewireActiveSpeechBackend(for device: MicrophoneDevice) {
        if usingEarlybird {
            requestBox.setEarlybirdFeed(EarlybirdLocalSTT.shared.makeAudioFeedHandler())
        } else if usingModernAnalyzer {
            stopAppleSpeechBackend()
            startAppleSpeechBackend(for: device)
        } else if recognizer != nil {
            beginRecognitionSession()
        } else {
            startSpeechBackend(for: device)
        }
    }

    private func startAppleSpeechBackend(for device: MicrophoneDevice) {
        guard let format = SoundPieces.format(rate: device.rate) else { return }
        if #available(macOS 26.0, *) {
            Task { @MainActor [weak self] in
                guard let self, self.isRunning, !self.usingEarlybird else { return }
                let engine = ModernSpeechEngine()
                self.modernEngineBox = engine
                self.requestBox.setModernFeed(engine.makeAudioFeedHandler())
                let ok = await engine.start(
                    nativeFormat: format,
                    contextualStrings: Self.contextualStrings(for: AppState.shared.wakeWord),
                    onTranscript: { [weak self] text, isFinal in
                        guard let self, self.isRunning, self.usingModernAnalyzer, !self.usingEarlybird, self.modernEngineBox === engine else { return }
                        self.handleTranscript(text, isFinal: isFinal)
                    },
                    onError: { [weak self] errMsg in
                        guard let self, self.isRunning, self.usingModernAnalyzer, !self.usingEarlybird, self.modernEngineBox === engine else { return }
                        AppState.shared.appendLog("SpeechAnalyzer notice: \(errMsg) - falling back to legacy Apple Speech")
                        self.usingModernAnalyzer = false
                        self.modernEngineBox = nil
                        self.requestBox.setModernFeed(nil)
                        self.startLegacySpeechFallback(sampleRate: format.sampleRate)
                    }
                )
                guard self.isRunning, !self.usingEarlybird, self.modernEngineBox === engine else {
                    await engine.stop()
                    return
                }
                if ok {
                    self.usingModernAnalyzer = true
                    AppState.shared.appendLog("Speech engine: macOS 26 SpeechAnalyzer (on-device, \(Int(format.sampleRate))Hz + local VAD)")
                } else {
                    self.usingModernAnalyzer = false
                    self.modernEngineBox = nil
                    self.requestBox.setModernFeed(nil)
                    self.startLegacySpeechFallback(sampleRate: format.sampleRate)
                }
            }
        } else {
            startLegacySpeechFallback(sampleRate: format.sampleRate)
        }
    }

    private func stopAppleSpeechBackend() {
        usingModernAnalyzer = false
        recycleTimer?.cancel()
        recycleTimer = nil
        restartTimer?.cancel()
        restartTimer = nil
        requestBox.setModernFeed(nil)
        if #available(macOS 26.0, *), let engine = modernEngineBox as? ModernSpeechEngine {
            modernEngineBox = nil
            Task { @MainActor in
                await engine.stop()
            }
        } else {
            modernEngineBox = nil
        }
        recognitionTask?.cancel()
        recognitionTask = nil
        requestBox.set(nil)
        recognitionRequest?.endAudio()
        recognitionRequest = nil
    }

    private func startLegacySpeechFallback(sampleRate: Double) {
        guard let rec = SFSpeechRecognizer(locale: Locale(identifier: "en-US")), rec.isAvailable else {
            AppState.shared.appendLog("SpeechRecognizer unavailable for en-US")
            return
        }
        self.recognizer = rec
        beginRecognitionSession()
        AppState.shared.appendLog("Wake listener active (\"\(AppState.shared.wakeWord)\", \(Int(sampleRate))Hz + local VAD)")
    }

    public func stopListening() {
        stopListening(stillWaiting: false)
    }

    private func stopListening(stillWaiting: Bool) {
        closeMicrophone(stillWaiting: stillWaiting)
        openingTask?.cancel()
        openingTask = nil
        openings += 1
        AppState.shared.isMicrophoneStarting = false
        routeChangeTask?.cancel()
        routeChangeTask = nil
        (lastRebuildAt, shortLives, longWaitUntil) = (nil, 0, 0)
        microphoneSearch?.cancel()
        microphoneSearch = nil
        isRunning = false
        requestBox.setClosed(false)
        MediaPlaybackMonitor.shared.setActive(false)
        heldWakeTask?.cancel()
        stopLivePreview()
        usingModernAnalyzer = false
        usingEarlybird = false
        latestEarlybirdUpdate = nil
        sessionGeneration += 1
        silenceTimer?.cancel()
        silenceTimer = nil
        cloudRefineTask?.cancel()
        cloudRefineTask = nil
        steeringRefineTask?.cancel()
        steeringRefineTask = nil
        cancelConfirmationTasks()
        activeCloudRefineID = UUID()
        isCommittingCommand = false
        recycleTimer?.cancel()
        recycleTimer = nil
        restartTimer?.cancel()
        restartTimer = nil
        openMicTimer?.cancel()
        openMicTimer = nil
        resetSmartTurnPauseState(clearAudio: true)
        isCommandActive = false
        isSteeringCapture = false
        capturedViaWakeWord = false
        capturedViaManualTrigger = false
        capturedViaPushToTalk = false
        syncDormantWakeBias()
        hasFiredSpeculativeTarget = false
        hasFiredSpeculativeDraft = false
        hasFiredPerceptionWarmup = false
        hasSentEndAudioFlush = false
        isLiveDictating = false
        liveDictationDeclined = false
        liveDictatedWords = []
        liveDictationPrefixTyped = false
        liveScrolledStepCount = 0
        isLiveScrollingPure = false
        lastLiveScrollDirection = nil
        lastLiveScrollAt = 0
        latestCommandText = ""
        lastNormalizedCommand = ""
        baselineTextBeforeCapture = ""
        lastProcessedTranscriptLength = 0
        invalidateFinalPass()
        cancelPendingBareWake()
        lastAcousticSilenceMs = 0
        requestBox.resetVAD()
        requestBox.setEarlybirdFeed(nil)
        EarlybirdLocalSTT.shared.unloadFromMemory()
        requestBox.setModernFeed(nil)
        if #available(macOS 26.0, *), let engine = modernEngineBox as? ModernSpeechEngine {
            modernEngineBox = nil
            Task { @MainActor in
                await engine.stop()
            }
        } else {
            modernEngineBox = nil
        }
        recognitionTask?.cancel()
        recognitionTask = nil
        requestBox.set(nil)
        recognitionRequest?.endAudio()
        recognitionRequest = nil
        AppState.shared.micLevel = 0
        if Self.isListeningMeterActiveForAudioTap {
            onListeningVoiceLevel?(0)
        }
        if AppState.shared.phase == .listening {
            AppState.shared.phase = .sleeping
        }
    }

    /// A spoken reply's audio has ended and the microphone opens again after the echo tail: record the tail (nothing
    /// listens to it) so the next command's pre-roll can reach back to the reply's end.
    public func beginOutputSpeechEchoTail() {
        requestBox.beginEchoTail()
    }

    /// After a spoken reply, the first samples of the echo tail are skipped: the speaker's own output latency (50 ms).
    nonisolated static let echoTailGuardSamples: Int64 = 800

    /// Where the audio Benson may use begins after a reply: where its echo tail began (plus the output-latency
    /// guard), or now when no tail was recorded.
    nonisolated static func unmuteFloorCursor(now: Int64, echoTailStart: Int64?) -> Int64 {
        guard let echoTailStart else { return now }
        return min(now, echoTailStart + echoTailGuardSamples)
    }

    /// Temporarily gate microphone capture while Darian TTS plays a spoken reply so Jarvis never hears itself.
    /// - Returns: True when somebody has spoken over it, and is heard from their first word.
    @discardableResult
    public func setOutputSpeechMuted(_ muted: Bool) -> Bool {
        // Hiding a reply that is not being spoken "unmutes" too, on every wake word. The audio before it must stay: it
        // holds the wake word, and the start of the command when the name was recognized late.
        guard muted || requestBox.isMuted else { return false }
        // The next reply starts at its usual volume, whoever was speaking when this one ended.
        if !muted { DarianTTSPlayer.shared.speakSoftly(false) }
        // Somebody began to speak while Benson was still speaking: their words count from the first one.
        let hasSpeaker = !muted && TalkOverMonitor.shared.endReply(isConfirming: AppState.shared.phase == .confirming)
        defer { if hasSpeaker { passFloorOn() } }
        requestBox.setMuted(muted, keepsEchoTail: !hasSpeaker)
        if muted {
            AppState.shared.micLevel = 0
            if Self.isListeningMeterActiveForAudioTap {
                onListeningVoiceLevel?(0)
            }
        } else {
            SileroVADController.shared.resetStreamState()
            resetSmartTurnPauseState(clearAudio: true)
            // Advance SpeechAnalyzer / Earlybird timeline cutoff cleanly on unmute so zero pre-TTS text leaks forward!
            if usingEarlybird {
                EarlybirdLocalSTT.shared.resetStream()
                requestBox.resetEarlybirdGate()
                latestEarlybirdUpdate = nil
            } else if usingModernAnalyzer, #available(macOS 26.0, *), let engine = modernEngineBox as? ModernSpeechEngine {
                engine.resetTranscriptBuffer()
            }
            lastProcessedTranscriptLength = 0
        }
        return hasSpeaker
    }

    // MARK: - Talking over Benson

    /// How loud the last few commands were, `TalkOverSession.level`: the user's usual level at this microphone.
    private var recentLevels: [Float] = []
    var usualLevel: Float? { recentLevels.isEmpty ? nil : recentLevels.sorted()[recentLevels.count / 2] }

    private func noteLevel(of command: [Int16]) {
        let level = TalkOverSession.level(of: command.map { Float($0) / 32_768 })
        guard level > -70 else { return }
        recentLevels = recentLevels.suffix(4) + [level]
    }

    /// The question on the confirmation card, while it waits for an answer.
    private var openQuestion: PendingConfirmation? {
        AppState.shared.phase == .confirming ? AppState.shared.pendingConfirmation : nil
    }

    /// Why only its name and "stop" count while Benson speaks, for the log. Nil: anything said to it counts.
    private var needsNameBecause: String?

    /// Listens for somebody speaking over the reply that is being spoken now. `saying`: what Benson says around now.
    func listenOverReply(saying: String) {
        let state = AppState.shared, now = ProcessInfo.processInfo.systemUptime
        let question = openQuestion
        if !state.isSessionAwake {
            needsNameBecause = "it was asleep"
        } else if OpenMicMediaPolicy.playsNow(effectivePlayback(speechStart: now), now: now) {
            needsNameBecause = MediaPlaybackMonitor.shared.isInCall ? "in a call" : "something else plays"
        } else {
            needsNameBecause = nil
        }
        let context = TalkOverPolicy.Context(
            wakeWord: state.wakeWord,
            needsWakeWord: needsNameBecause != nil,
            isConfirming: state.phase == .confirming,
            question: question.map { "\($0.summary)\n\($0.commandPreview)" } ?? "",
            card: question,
            reply: saying,
            usualLevel: usualLevel
        )
        Task { @MainActor [weak self] in
            // Not loaded yet only the first time.
            guard let model = await EarlybirdLocalSTT.shared.sharedModel(), let self, self.requestBox.isMuted,
                  DarianTTSPlayer.shared.isHeardByBenson || LiveDesk.shared.isSpeaking else { return }
            let openings = TalkOverPolicy.openingTokens(model, wakeWord: context.wakeWord)
            TalkOverMonitor.shared.listen {
                TalkOverPolicy.makeStream(model, wakeWord: context.wakeWord, openings: openings)
            } onEvent: { event in
                Task { @MainActor in WakeAndSTTManager.shared.handleTalkOver(event, over: question) }
            }
            TalkOverMonitor.shared.update(context)
        }
    }

    /// `question`: the one that was open when Benson began to say what was spoken over.
    func handleTalkOver(_ event: TalkOverSession.Event, over question: PendingConfirmation? = nil) {
        // The reply may have ended, or been stopped another way, since.
        guard requestBox.isMuted else { return }
        let state = AppState.shared
        switch event {
        case .lower:
            DarianTTSPlayer.shared.speakSoftly(true)
        case .raise:
            DarianTTSPlayer.shared.speakSoftly(false)
        case .hush(let isStop):
            state.appendLog("Spoken over: going quiet")
            DarianTTSPlayer.shared.giveWay()
            let isForLive = isStop && !JarvisOrchestrator.shared.hasRunningTask && state.phase != .confirming
            if isStop, !isForLive {
                // Everything ends here: the word is not to be heard a second time.
                TalkOverMonitor.shared.stop()
                lastEmergencyStopAt = CFAbsoluteTimeGetCurrent()
                onEmergencyStop?()
            }
            // The voice of Live opens the microphone as soon as it is quiet, and what was said over it is heard then.
            if isForLive { LiveDesk.shared.stopSaidOver() } else { LiveDesk.shared.hush() }
        case .quiet:
            DarianTTSPlayer.shared.reopenMicrophone()
        case .takeOver where question != openQuestion:
            // "Yes, do that", said just before the question came up, is no answer to it.
            TalkOverMonitor.shared.forgetSpeech()
        case .takeOver:
            state.appendLog("Spoken over: listening")
            TalkOverMonitor.shared.claimFloor()
            DarianTTSPlayer.shared.giveWay()
            // They spoke to Benson in the middle of a conversation: no need to say its name first.
            state.isSessionAwake = true
            openMicUsed()
            DarianTTSPlayer.shared.reopenMicrophone()
            LiveDesk.shared.hush()
        case .kept:
            state.appendLog("Spoken over: heard next")
        case .ignored(let words):
            let why = needsNameBecause.map { ", its name was needed: \($0)" } ?? ""
            state.appendLog("Spoken over: not for Benson (\(words.split(separator: " ").count) words\(why))")
        }
    }

    private func passFloorOn() {
        let box = requestBox
        let callbacks = Self.makeTapCallbacks()
        TalkOverMonitor.shared.giveFloor { samples in box.takeFloor(samples, callbacks: callbacks) }
    }

    /// Returns `true` when the active macOS default output device is Bluetooth (e.g. AirPods/headset)
    /// or headphones, where there is no echo.
    public nonisolated static func isOutputHeadphonesOrBluetooth() -> Bool {
        var deviceID = AudioDeviceID(kAudioObjectUnknown)
        var size = UInt32(MemoryLayout<AudioDeviceID>.size)
        var defaultAddr = AudioObjectPropertyAddress(
            mSelector: kAudioHardwarePropertyDefaultOutputDevice,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )
        guard AudioObjectGetPropertyData(
            AudioObjectID(kAudioObjectSystemObject),
            &defaultAddr,
            0,
            nil,
            &size,
            &deviceID
        ) == noErr, deviceID != AudioDeviceID(kAudioObjectUnknown) else {
            return false
        }

        var transport: UInt32 = 0
        var transportSize = UInt32(MemoryLayout<UInt32>.size)
        var transportAddr = AudioObjectPropertyAddress(
            mSelector: kAudioDevicePropertyTransportType,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )
        if AudioObjectHasProperty(deviceID, &transportAddr),
           AudioObjectGetPropertyData(deviceID, &transportAddr, 0, nil, &transportSize, &transport) == noErr {
            if transport == kAudioDeviceTransportTypeBluetooth
                || transport == kAudioDeviceTransportTypeBluetoothLE {
                return true
            }
            if transport == kAudioDeviceTransportTypeBuiltIn {
                var dataSource: UInt32 = 0
                var dsSize = UInt32(MemoryLayout<UInt32>.size)
                var dsAddr = AudioObjectPropertyAddress(
                    mSelector: kAudioDevicePropertyDataSource,
                    mScope: kAudioObjectPropertyScopeOutput,
                    mElement: kAudioObjectPropertyElementMain
                )
                if AudioObjectHasProperty(deviceID, &dsAddr),
                   AudioObjectGetPropertyData(deviceID, &dsAddr, 0, nil, &dsSize, &dataSource) == noErr,
                   dataSource == 0x6864706E { // 'hdpn'
                    return true
                }
            }
        }

        var nameRef: Unmanaged<CFString>?
        var nameSize = UInt32(MemoryLayout<Unmanaged<CFString>?>.size)
        var nameAddr = AudioObjectPropertyAddress(
            mSelector: kAudioObjectPropertyName,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )
        if AudioObjectHasProperty(deviceID, &nameAddr) {
            let status = withUnsafeMutablePointer(to: &nameRef) { ptr in
                AudioObjectGetPropertyData(deviceID, &nameAddr, 0, nil, &nameSize, ptr)
            }
            if status == noErr, let cfName = nameRef?.takeRetainedValue() {
                let lower = (cfName as String).lowercased()
                if lower.contains("airpods")
                    || lower.contains("headphone")
                    || lower.contains("headset")
                    || lower.contains("earpods")
                    || lower.contains("beats") {
                    return true
                }
            }
        }
        return false
    }

    /// C8: Hold-to-Talk Push-to-Talk key-down — starts capturing immediately with zero wake word and holds open until key-up.
    public func beginPushToTalkCapture() {
        // Muted is muted: holding a key by accident does not open the microphone.
        guard !capturedViaPushToTalk, !AppState.shared.isMuted else { return }
        let mode = AppState.shared.pushToTalkMode
        if DarianTTSPlayer.shared.isSpeaking {
            // The key says when the command starts, not what was said before it.
            TalkOverMonitor.shared.stop()
            DarianTTSPlayer.shared.stop(unmuteImmediately: true, skipEchoTail: true)
        }
        AppState.shared.isSessionAwake = true
        openMicUsed()
        if !isRunning {
            startListeningByHand()
        } else {
            beginRecognitionSession()
        }
        capturedViaPushToTalk = true
        pttModeAtCapture = mode
        requestBox.markFreshManualStart(marginSeconds: 0.20)
        activateCommandCapture(initialCommand: "", asSteering: false, viaWakeWord: false, manualTrigger: true, baseline: "")
        // User controls endpoint via key release — cancel silence timer while holding key
        silenceTimer?.cancel()
        silenceTimer = nil
        AppState.shared.liveStatusText = (mode == .smartDictation) ? "Dictating" : "Listening"
        StatusPillController.shared.syncNow(appState: AppState.shared)
    }

    /// C8: Hold-to-Talk Push-to-Talk key-up — brief 140 ms grace window so soft final syllables aren't clipped.
    public func endPushToTalkCapture() {
        guard capturedViaPushToTalk else { return }
        guard isCommandActive else {
            capturedViaPushToTalk = false
            return
        }
        let gen = sessionGeneration
        let graceMs: UInt64 = (!latestCommandText.isEmpty || usingEarlybird) ? 140 : 180
        silenceTimer?.cancel()
        silenceTimer = Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: graceMs * 1_000_000)
            guard !Task.isCancelled, let self, self.isCommandActive, self.sessionGeneration == gen else { return }
            self.commitCommand()
        }
    }

    /// Cancel any in-flight cloud/Parakeet transcription refinement immediately on emergency stop.
    public func cancelPendingCloudSTT() {
        cloudRefineTask?.cancel()
        cloudRefineTask = nil
        steeringRefineTask?.cancel()
        steeringRefineTask = nil
        cancelConfirmationTasks()
        activeCloudRefineID = UUID()
        isCommittingCommand = false
    }

    /// Consume how the most recently committed voice command was addressed. Cleared at once.
    public func consumeLatestAddress() -> SpokenAddress? {
        defer { lastCommittedAddress = nil }
        return lastCommittedAddress
    }

    /// The same for the sounds around it.
    func consumeHeardSounds() -> [String] {
        defer { lastHeardSounds = [] }
        return lastHeardSounds
    }

    /// The same for the command still being said.
    public var currentAddress: SpokenAddress? {
        guard isCommandActive, capturedViaWakeWord, !capturedViaManualTrigger, !capturedViaPushToTalk else { return nil }
        let address = SpokenAddress(live: transcriptWithName, wakeWord: AppState.shared.wakeWord, wokeBenson: captureWokeBenson)
        guard let own = lastOwnWords, (0...Self.sameBreathSeconds).contains(captureWordsBegan - own.committedAt) else { return address }
        return address.following(own.text)
    }

    /// The name often arrives a moment before its 's does, and "Benson's really quick" is about Benson.
    nonisolated static func transcriptWithName(_ heard: String, then text: String, wakeWord: String) -> String {
        guard !heard.isEmpty, text.contains("'s") || text.contains("\u{2019}s") else { return heard }
        let before = SpokenAddress(live: heard, wakeWord: wakeWord, wokeBenson: false)
        let now = SpokenAddress(live: text, wakeWord: wakeWord, wokeBenson: false)
        return now.lead == before.lead && now.name.count > before.name.count ? text : heard
    }

    /// The last sentence was only about Benson. What the same people went on to say is not for Benson either, so it
    /// is dropped, captured or still being transcribed, and Benson sleeps again if that sentence woke it. If the name
    /// was said again since then, that command stands and the session stays awake for it.
    func dropTalkAfterMention(thenSleep: Bool) {
        lastCommittedCommand = nil
        captureContinuesLastCommand = false
        let isAddressedSince = (isCommandActive && isCaptureAddressed) || namedSteeringID != nil
            || (isCommittingCommand && !isCommitFromOpenMic)
        guard !isAddressedSince else { return }
        cancelPendingCloudSTT()
        cancelPendingCaptureForExternalCommand()
        if thenSleep { AppState.shared.isSessionAwake = false }
        takeBackOpenMicUse()
    }

    /// Called by `JarvisOrchestrator` when a command is launched externally (Notch Bar / Settings) so a stale
    /// voice capture timer can never overwrite the active task's phase to `.sleeping`.
    public func cancelPendingCaptureForExternalCommand() {
        silenceTimer?.cancel()
        silenceTimer = nil
        resetSmartTurnPauseState(clearAudio: true)
        requestBox.markCommandCommitted()
        cloudRefineTask?.cancel()
        cloudRefineTask = nil
        cancelConfirmationTasks()
        activeCloudRefineID = UUID()
        isCommittingCommand = false
        invalidateFinalPass()
        if isCommandActive {
            isCommandActive = false
            isSteeringCapture = false
            latestCommandText = ""
            lastNormalizedCommand = ""
            hasSentEndAudioFlush = false
            beginRecognitionSession()
        }
    }

    /// Called by `JarvisOrchestrator` when a task finishes and returns to `.sleeping`: clears accumulated
    /// background speech from `SpeechAnalyzer` so words spoken while Jarvis was acting never replay as a command!
    public func resetTranscriptBufferForIdle() {
        clearWordsOfFinishedCommand()
        if !isCommandActive {
            SileroVADController.shared.resetStreamState()
            resetSmartTurnPauseState(clearAudio: true)
            if usingEarlybird {
                EarlybirdLocalSTT.shared.resetStream()
                requestBox.resetEarlybirdGate()
                latestEarlybirdUpdate = nil
            } else if usingModernAnalyzer, #available(macOS 26.0, *), let engine = modernEngineBox as? ModernSpeechEngine {
                engine.resetTranscriptBuffer()
            }
            lastProcessedTranscriptLength = 0
            requestBox.markCommandCommitted()
            requestBox.resetVAD()
        }
    }

    /// Starts listening from the bar or a menu, without the wake word.
    public func triggerManualListen() {
        startManualCapture(asSteering: false)
    }

    private func startManualCapture(asSteering: Bool) {
        AppState.shared.isSessionAwake = true
        openMicUsed()
        if !isRunning {
            startListeningByHand()
        } else {
            beginRecognitionSession()
        }
        requestBox.markFreshManualStart(marginSeconds: 0.20)
        activateCommandCapture(initialCommand: "", asSteering: asSteering, viaWakeWord: false, manualTrigger: true, baseline: "")
    }

    // MARK: - The talk shortcut

    /// What the shortcut needs to know about the microphone.
    func fillShortcutSituation(_ situation: inout TalkShortcut.Situation) {
        let state = AppState.shared
        situation.isHearingCommand = isCommandActive && (isCaptureAddressed || state.phase == .listening)
        situation.hasHeardWords = !latestCommandText.isEmpty
        situation.isOpenMicOn = state.isSessionAwake && state.isWakeListeningEnabled && !state.isListeningPausedForLock && !state.isMuted
            && !JarvisOrchestrator.shared.hasRunningTask && !isSpeechHeldForMedia()
    }

    /// After "off" nobody is the caller any more (`CallerVoice`).
    func forgetCaller() {
        caller.forget()
        userLoudness = []
        (othersHeard, maybeOthers, othersLastHeard) = (nil, nil, nil)
    }

    /// Listens at once, for a new command or for a change to the task that is running.
    func listenFromShortcut() {
        if DarianTTSPlayer.shared.isSpeaking {
            // The key says when the command starts, not what was said before it.
            TalkOverMonitor.shared.stop()
            DarianTTSPlayer.shared.stop(unmuteImmediately: true, skipEchoTail: true)
        }
        startManualCapture(asSteering: JarvisOrchestrator.shared.hasRunningTask)
    }

    /// Done talking: the words so far are the command, after a moment for the last syllable.
    func finishCaptureFromShortcut() {
        guard isCommandActive else { return }
        resetSilenceCommitTimer(ms: 140)
    }

    /// Muted. Nothing is heard from now on, but what was already said to Benson is still done, also when it was not written
    /// down yet: only "stop" takes a command back.
    func stopListeningAfterCommand() {
        closingTask?.cancel()
        closingTask = nil
        guard isRunning, isCommandActive || isCommittingCommand || steeringRefineTask != nil else { return endListening() }
        requestBox.setClosed(true)
        closingTask = Task { @MainActor [weak self] in
            if self?.isCommandActive == true {
                // The live words come a moment after the voice.
                try? await Task.sleep(nanoseconds: 200_000_000)
                guard !Task.isCancelled else { return }
                if let self, self.isCommandActive { self.commitCommand() }
            }
            await self?.cloudRefineTask?.value
            await self?.steeringRefineTask?.value
            guard !Task.isCancelled, let self else { return }
            self.closingTask = nil
            self.endListening()
        }
    }

    /// The microphone goes off, and the rest of Benson goes on.
    private func endListening(stillWaiting: Bool = false) {
        let state = AppState.shared, wasListening = state.phase == .listening
        stopListening(stillWaiting: stillWaiting)
        LiveCaptionState.shared.clear()
        if wasListening, JarvisOrchestrator.shared.hasRunningTask { state.phase = .thinking }
        // A task that waited for these words goes on.
        JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson()
        StatusPillController.shared.syncNow(appState: state)
    }

    /// No longer muted. Without this, a command still being written down when the microphone comes back would close it again.
    func microphoneIsWantedAgain() {
        closingTask?.cancel()
        closingTask = nil
        requestBox.setClosed(false)
    }

    /// Stops listening. A running task goes on.
    func stopListeningFromShortcut() {
        guard JarvisOrchestrator.shared.hasRunningTask else { return endOpenSessionNow() }
        cancelPendingCaptureForExternalCommand()
        LiveCaptionState.shared.clear()
    }

    /// Flush any prior buffered transcript and arm a 350 ms guard before accepting verbal confirmation,
    /// preventing stale words from earlier turns from auto-approving a SafetyGate prompt.
    public func resetForConfirmation() {
        cancelConfirmationTasks()
        confirmationArmedAt = Date().addingTimeInterval(0.35)
        requestBox.markConfirmationStart()
        unsureYeses = []
        if isRunning {
            beginRecognitionSession()
            hearSpokenAnswer()
            showWordsOnCard()
        }
    }

    // MARK: - Recording a voice for Voice ID

    /// Until `endVoiceIDRecording`, nothing said is a command: the sentences to read sound like commands. False when
    /// the microphone is off.
    func beginVoiceIDRecording() -> Bool {
        guard SpeakerVerifierController.isSupportedOnThisOS, isRunning, isMicrophoneOpen, !isEnrollingSpeaker else {
            return false
        }
        isEnrollingSpeaker = true
        return true
    }

    func endVoiceIDRecording() {
        guard isEnrollingSpeaker else { return }
        isEnrollingSpeaker = false
        requestBox.markCommandCommitted()
        if isRunning { beginRecognitionSession() }
    }

    func recordingCursor() -> Int64 { requestBox.currentWriteCursor() }

    func recordedAudio(from cursor: Int64) -> [Int16] { requestBox.snapshotAudio(from: cursor) }

    // MARK: - How long the open mic stays open

    /// Something was said to Benson, or a key or button started it: the time (`OpenMicWindow`) starts again.
    func openMicUsed() {
        let now = ProcessInfo.processInfo.systemUptime
        if openMicTimer == nil { openMicWindow = OpenMicWindow(startedAt: now) }
        openMicWindow.used(at: now)
        watchOpenMic()
    }

    /// The rest of a command that already counted.
    private func openMicStillInUse() {
        openMicWindow.stillInUse(at: ProcessInfo.processInfo.systemUptime)
    }

    /// When the user and Benson last had to do with each other (uptime). Nil once something was said to somebody else.
    private var lastExchangeAt: Double?
    /// Right after an exchange, the next words are most likely part of it, however they read: "that's too high up", "hello,
    /// why aren't you writing it?". The model then says whether they were for Benson, not how they begin.
    nonisolated static let exchangeGoesOnFor: Double = 45

    nonisolated static func isExchangeGoingOn(last: Double?, now: Double) -> Bool {
        last.map { now - $0 <= exchangeGoesOnFor } ?? false
    }

    private var isExchangeGoingOn: Bool {
        guard lastExchangeAt != nil else { return false }
        return DarianTTSPlayer.shared.isSpeaking || Self.isExchangeGoingOn(last: lastExchangeAt, now: ProcessInfo.processInfo.systemUptime)
    }

    /// Benson finished what it was asked: the time counts from here, not from the words.
    func exchangeWentOn() {
        if lastExchangeAt != nil { lastExchangeAt = ProcessInfo.processInfo.systemUptime }
    }

    /// A sentence for someone else.
    private func openMicHeardSideTalk() {
        othersHeard = maybeOthers ?? othersHeard
        openMicWindow.heardSideTalk()
        EarlyOpener.shared.newSentence()
        EarlyArranger.shared.leaveOutUntaken()
        watchOpenMic(firstLookAfter: 0.5)
    }

    /// What just counted as use was for someone else after all: a helper or the model said so.
    func takeBackOpenMicUse() {
        lastExchangeAt = nil
        othersHeard = maybeOthers ?? othersHeard
        openMicWindow.takeBackUse()
        watchOpenMic(firstLookAfter: 0.5)
    }

    private func watchOpenMic(firstLookAfter first: Double = openMicLookSeconds) {
        openMicTimer?.cancel()
        openMicTimer = nil
        guard AppState.shared.isSessionAwake else { return }
        openMicTimer = Task { @MainActor [weak self] in
            var wait = first
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(wait), tolerance: .seconds(wait / 5))
                guard !Task.isCancelled, let self else { return }
                if self.closeOpenMicIfUnused(at: ProcessInfo.processInfo.systemUptime) {
                    self.openMicTimer = nil
                    return
                }
                wait = Self.openMicLookSeconds
            }
        }
    }

    private static let openMicLookSeconds = 5.0

    /// Ends the open mic once Benson has not been used for as long as Settings says. Never while it works, asks,
    /// answers or hears someone out. True when it is closed.
    func closeOpenMicIfUnused(at now: Double) -> Bool {
        let state = AppState.shared
        guard state.isSessionAwake else { return true }
        guard !state.staysOn, !state.isMuted else { return false }
        let isBusy = JarvisOrchestrator.shared.hasRunningTask || DarianTTSPlayer.shared.isSpeaking
            || state.replyText != nil || [.thinking, .acting, .confirming].contains(state.phase)
        if isBusy {
            openMicWindow.stillInUse(at: now)
            return false
        }
        guard state.phase != .listening, !isCommandActive || isCaptureHeldForMedia,
              let ending = openMicWindow.ending(at: now, minutes: state.openMicMinutes) else { return false }
        state.isSessionAwake = false
        if state.phase == .error { state.phase = .sleeping }
        SoundCuePlayer.shared.play(.sessionClosed)
        state.appendLog(ending == .silence
            ? "Standby: not used for \(OpenMicWindow.label(minutes: state.openMicMinutes))"
            : "Standby: the talk is with someone else")
        return true
    }

    /// Ends the open-mic window right away (the visible indicator's click target).
    public func endOpenSessionNow() {
        guard AppState.shared.isSessionAwake, !JarvisOrchestrator.shared.hasRunningTask else { return }
        openMicTimer?.cancel()
        openMicTimer = nil
        onSleepListening?()
    }

    /// `goesOn`: after a command was handed over. What was said since then is heard too: on a slow Mac that takes a
    /// while, and the person may have gone on.
    private func beginRecognitionSession(goesOn: Bool = false) {
        guard isRunning else { return }

        // On native Earlybird-29M, reset encoder/decoder KV cache in O(1) — zero audio tap teardown!
        if usingEarlybird {
            sessionGeneration += 1
            silenceTimer?.cancel()
            silenceTimer = nil
            resetSmartTurnPauseState(clearAudio: true)
            if goesOn, let since = requestBox.startOfSpeechSinceCommit() {
                requestBox.listenAfresh(from: since, forgetEarlier: false) { EarlybirdLocalSTT.shared.resetStream() }
            } else {
                SileroVADController.shared.resetStreamState()
                EarlybirdLocalSTT.shared.resetStream()
                requestBox.resetEarlybirdGate()
                requestBox.resetVAD()
            }
            self.latestEarlybirdUpdate = nil
            self.lastProcessedTranscriptLength = 0
            self.forgetTranscript()
            self.stopLivePreview()
            self.isCommandActive = false
            self.isSteeringCapture = false
            self.capturedViaWakeWord = false
            self.capturedViaManualTrigger = false
            self.capturedViaPushToTalk = false
            self.hasFiredSpeculativeTarget = false
            self.hasFiredSpeculativeDraft = false
            self.hasFiredPerceptionWarmup = false
            self.hasSentEndAudioFlush = false
            self.isLiveDictating = false
            self.liveDictationDeclined = false
            self.liveDictatedWords = []
            self.liveDictationPrefixTyped = false
            self.liveScrolledStepCount = 0
            self.isLiveScrollingPure = false
            self.baselineTextBeforeCapture = ""
            self.latestCommandText = ""
            self.lastNormalizedCommand = ""
            self.lastCommandChangedAt = 0
            return
        }

        // On macOS 26+ SpeechAnalyzer, reset the transcript buffer with CMTime cutoff in O(1) — zero teardown!
        if usingModernAnalyzer {
            sessionGeneration += 1
            silenceTimer?.cancel()
            silenceTimer = nil
            SileroVADController.shared.resetStreamState()
            resetSmartTurnPauseState(clearAudio: true)
            if #available(macOS 26.0, *), let engine = modernEngineBox as? ModernSpeechEngine {
                engine.resetTranscriptBuffer()
            }
            self.requestBox.resetVAD()
            self.lastProcessedTranscriptLength = 0
            self.forgetTranscript()
            self.stopLivePreview()
            self.isCommandActive = false
            self.isSteeringCapture = false
            self.capturedViaWakeWord = false
            self.capturedViaManualTrigger = false
            self.capturedViaPushToTalk = false
            self.hasFiredSpeculativeTarget = false
            self.hasFiredSpeculativeDraft = false
            self.hasFiredPerceptionWarmup = false
            self.hasSentEndAudioFlush = false
            self.isLiveDictating = false
            self.liveDictationDeclined = false
            self.liveDictatedWords = []
            self.liveDictationPrefixTyped = false
            self.liveScrolledStepCount = 0
            self.isLiveScrollingPure = false
            self.baselineTextBeforeCapture = ""
            self.latestCommandText = ""
            self.lastNormalizedCommand = ""
            self.lastCommandChangedAt = 0
            return
        }

        guard let recognizer else { return }

        sessionGeneration += 1
        let gen = sessionGeneration

        restartTimer?.cancel()
        silenceTimer?.cancel()
        resetSmartTurnPauseState(clearAudio: true)
        recognitionTask?.cancel()
        recognitionTask = nil
        requestBox.set(nil)
        recognitionRequest?.endAudio()
        recognitionRequest = nil

        // Periodically retry on-device recognition after temporary cooldown instead of disabling forever
        if !preferOnDevice && Date() >= onDeviceCooldownUntil {
            preferOnDevice = true
            consecutiveOnDeviceErrors = 0
        }

        let request = SFSpeechAudioBufferRecognitionRequest()
        request.shouldReportPartialResults = true
        if preferOnDevice && recognizer.supportsOnDeviceRecognition {
            request.requiresOnDeviceRecognition = true
        }
        // `.search` emits partial command tokens noticeably faster than `.dictation`
        request.taskHint = .search
        request.contextualStrings = Self.contextualStrings(for: AppState.shared.wakeWord)
        self.recognitionRequest = request
        self.requestBox.set(request)
        self.lastProcessedTranscriptLength = 0
        self.isCommandActive = false
        self.isSteeringCapture = false
        self.capturedViaWakeWord = false
        self.capturedViaManualTrigger = false
        self.capturedViaPushToTalk = false
        self.hasFiredSpeculativeTarget = false
        self.hasFiredSpeculativeDraft = false
        self.hasFiredPerceptionWarmup = false
        self.hasSentEndAudioFlush = false
        self.isLiveDictating = false
        self.liveDictationDeclined = false
        self.liveDictatedWords = []
        self.liveDictationPrefixTyped = false
        self.liveScrolledStepCount = 0
        self.isLiveScrollingPure = false
        self.baselineTextBeforeCapture = ""
        self.latestCommandText = ""
        self.lastNormalizedCommand = ""
        self.lastCommandChangedAt = 0

        recognitionTask = AudioCallbackBridge.startRecognitionTask(recognizer: recognizer, request: request) { text, isFinal, errMsg in
            Task { @MainActor in
                let manager = WakeAndSTTManager.shared
                guard manager.isRunning, manager.sessionGeneration == gen else { return }

                if let text, !text.isEmpty {
                    manager.consecutiveOnDeviceErrors = 0
                    manager.handleTranscript(text, isFinal: isFinal)
                }

                if let errMsg {
                    manager.handleRecognitionError(errMsg, gen: gen)
                } else if isFinal {
                    if manager.isCommandActive && !manager.latestCommandText.isEmpty {
                        manager.commitCommand()
                    } else {
                        manager.scheduleSessionRestart(expectedGen: gen, delayMs: 60)
                    }
                }
            }
        }

        // Apple Speech caps single tasks around 60s; recycle cleanly every 45s while sleeping.
        recycleTimer?.cancel()
        recycleTimer = Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: 45_000_000_000)
            guard !Task.isCancelled, let self, self.isRunning, self.sessionGeneration == gen else { return }
            if !self.isCommandActive {
                self.beginRecognitionSession()
            }
        }
    }

    private func handleRecognitionError(_ errMsg: String, gen: Int) {
        let low = errMsg.lowercased()
        let isBenignSilence = low.contains("no speech detected") || low.contains("canceled") || low.contains("cancelled")

        if !isBenignSilence && errMsg != lastLoggedError {
            lastLoggedError = errMsg
            AppState.shared.appendLog("STT notice: \(errMsg)")
        }

        if !isBenignSilence && preferOnDevice {
            consecutiveOnDeviceErrors += 1
            if consecutiveOnDeviceErrors >= 2 {
                preferOnDevice = false
                onDeviceCooldownUntil = Date().addingTimeInterval(300)
                AppState.shared.appendLog("Temporarily using standard Apple Speech (will retry on-device in 5m)")
            }
        }

        if isCommandActive && !latestCommandText.isEmpty {
            commitCommand()
        } else {
            let backoff: UInt64 = isBenignSilence ? 100 : 500
            scheduleSessionRestart(expectedGen: gen, delayMs: backoff)
        }
    }

    private func scheduleSessionRestart(expectedGen: Int, delayMs: UInt64) {
        restartTimer?.cancel()
        restartTimer = Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: delayMs * 1_000_000)
            guard !Task.isCancelled, let self, self.isRunning, self.sessionGeneration == expectedGen else { return }
            self.beginRecognitionSession()
        }
    }

    // MARK: - Local Acoustic VAD Fast-Endpointing & Draft-and-Cancel

    private func resetSmartTurnPauseState(clearAudio: Bool = false) {
        smartTurnTask?.cancel()
        smartTurnTask = nil
        smartTurnStartedAt = 0
        smartTurnPauseToken &+= 1
        smartTurnEvaluatedToken = -1
        smartTurnLastProb = nil
        if clearAudio {
            SmartTurnController.shared.resetAudioBuffer()
        }
    }

    private func handleSpeechResumed() {
        resetSmartTurnPauseState(clearAudio: false)
        hasFiredPerceptionWarmup = false
        lastAcousticSilenceMs = 0
        if speechResumedAt < lastCommandChangedAt { speechResumedAt = CFAbsoluteTimeGetCurrent() }
        invalidateFinalPass()
        if hasFiredSpeculativeDraft {
            hasFiredSpeculativeDraft = false
            onSpeculativeDraftCancelled?()
        }
        // Cancellable flush: if user paused for a breath and immediately resumed speaking, abort the commit!
        if isCommandActive && hasSentEndAudioFlush {
            hasSentEndAudioFlush = false
            lastCommandChangedAt = CFAbsoluteTimeGetCurrent()
            resetSilenceCommitTimer(ms: fallbackWaitMs(for: latestCommandText))
        }
    }

    /// The recognizer starts a new transcript: nothing in it was heard before now.
    private func forgetTranscript() {
        lastTranscriptLength = 0
        utteranceTextStart = 0
        transcriptHasHeldWords = false
        decidedHeldWords = ""
    }

    private func handleEarlybirdIdleSilence() {
        guard isRunning, usingEarlybird, !isCommandActive, AppState.shared.phase != .confirming else { return }
        // Words that are waiting for the last command to be transcribed are not forgotten because the user went quiet.
        guard !(isCommittingCommand && saidMeanwhile != nil) else { return }
        guard requestBox.resetEarlybirdGateIfIdle() else { return }
        resetSmartTurnPauseState(clearAudio: true)
        EarlybirdLocalSTT.shared.resetStream()
        latestEarlybirdUpdate = nil
        lastProcessedTranscriptLength = 0
        forgetTranscript()
    }

    /// Pillar 5.2: Sub-100 ms Earlybird partial interrupt reflex for `"stop"`, `"wait"`, `"cancel"`, and `"undo"`.
    public enum EarlyInterruptReflex: Equatable, Sendable {
        case stop
        case undo
    }

    /// Evaluates a live ASR transcript for an immediate interrupt reflex without waiting for VAD silence.
    /// - During `.acting`/`.thinking`: fires `.stop` on explicit stop intents (`"stop"`, `"stop benson"`, etc.), as
    ///   soon as a partial says it. Never aborts on `"wait"`, `"hold on"` or bare `"cancel"` (`"cancel the
    ///   subscription"`), which `VoiceHoldPolicy` holds and re-plans with.
    /// - `"cancel that"`, `"never mind"` and `"undo that"` count only once the utterance is final (`isFinal`): a
    ///   partial "never mind" may still go on ("never mind, the other one"), and that correction re-plans through
    ///   the voice hold instead of stopping the task.
    /// - For `.undo`: fires ONLY on exact `"undo that"` / `"revert that"` (never bare `"undo"`), and ONLY
    ///   while actively listening (`.listening`) OR explicitly addressed with the wake word while `.sleeping`.
    public nonisolated static func earlyInterruptReflex(
        for text: String,
        phase: JarvisPhase,
        isLiveDictating: Bool,
        canUndoLastTask: Bool,
        wakeWord: String,
        isFinal: Bool = true
    ) -> EarlyInterruptReflex? {
        guard !isLiveDictating else { return nil }
        let trimChars = CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters)
        let clean = text.lowercased().trimmingCharacters(in: trimChars)
        guard !clean.isEmpty else { return nil }
        let wakeDirectedBody = extractAfterWakeWord(in: clean, wakeWord: wakeWord, requireDirectAddress: true)?
            .trimmingCharacters(in: trimChars)
        let body = (wakeDirectedBody ?? clean).trimmingCharacters(in: trimChars)
        guard !body.isEmpty else { return nil }

        if phase == .acting || phase == .thinking {
            if isExplicitStopIntent(clean, wakeWord: wakeWord) {
                return .stop
            }
            if isFinal, ["cancel that", "never mind", "nevermind"].contains(body) {
                return .stop
            }
        }

        if isFinal, canUndoLastTask {
            if phase == .listening {
                if ["undo that", "revert that"].contains(body) {
                    return .undo
                }
            } else if phase == .sleeping, let wakeBody = wakeDirectedBody {
                if ["undo that", "revert that"].contains(wakeBody) {
                    return .undo
                }
            }
        }
        return nil
    }

    private func handleEarlybirdUpdate(_ update: EarlybirdUpdate) {
        guard !isCommittingCommand else {
            saidMeanwhile = LateWords(update, generation: EarlybirdLocalSTT.shared.currentGeneration)
            return
        }
        saidMeanwhile = nil
        latestEarlybirdUpdate = update
        if !update.text.isEmpty {
            let appState = AppState.shared
            if let reflex = Self.earlyInterruptReflex(
                for: update.text,
                phase: appState.phase,
                isLiveDictating: isLiveDictating,
                canUndoLastTask: appState.canUndoLastTask,
                wakeWord: appState.wakeWord,
                isFinal: false
            ) {
                LiveCaptionState.shared.clear()
                switch reflex {
                case .stop:
                    lastEmergencyStopAt = CFAbsoluteTimeGetCurrent()
                    onEmergencyStop?()
                    beginRecognitionSession()
                    return
                case .undo:
                    onQuickUndo?()
                    beginRecognitionSession()
                    return
                }
            }
            handleTranscript(update.text, isFinal: false)
            muteOnceSaid()
        }

        // Next-word `guess` pre-open boost: only fire when Earlybird's latest committed words AND predicted continuation are confident.
        if isCommandActive,
           mayActOnLiveWords,
           !isSteeringCapture,
           !isLiveDictating,
           !hasFiredSpeculativeTarget,
           !latestCommandText.isEmpty,
           !update.guess.isEmpty,
           Self.isEarlybirdConfidentForSpeculativePreOpen(update) {
            let confidentGuess = update.guess.prefix(while: { $0.confidence >= 0.85 }).map(\.text)
            if !confidentGuess.isEmpty {
                let predicted = latestCommandText + " " + confidentGuess.joined(separator: " ")
                if !isSomebodyElseTalking, let target = Self.targetToPreOpen(in: predicted) {
                    hasFiredSpeculativeTarget = true
                    onSpeculativeTarget?(target)
                }
            }
        }
    }

    /// Whether the words so far are surely for Benson: whoever else is talking must not open anything. In the open mic that
    /// takes words that ask for something, no quieter than the user usually is (`SpeechLoudness`).
    nonisolated static func areSurelyForBenson(_ words: String, isAddressed: Bool, isExchangeGoingOn: Bool, loudness: Float, usual: Float?) -> Bool {
        if isAddressed { return true }
        return isExchangeGoingOn && OpenMicAddressee.assess(words) == .addressed && SpeechLoudness.whoSpoke(loudness, usual: usual) != .somebodyElse
    }

    /// What is being said now is somebody else's, as far as one can tell by now. That can come from a pause in the user's own
    /// command too, also one with the name. Benson opens and moves nothing for it; what the command does is decided at its end.
    private var isSomebodyElseTalking: Bool { isSomebodyElseTalking(usual: usualLoudness) }

    /// `usual`: nil where it does not matter how loud it is (`WhoseWords.loudnessToCompare`).
    private func isSomebodyElseTalking(usual: Float?) -> Bool {
        if speakerNow(usual: usual) == .somebodyElse { return true }
        // Opening an app too late costs little, so here a voice that is known has to be the caller's.
        return heardByVoiceID == nil && !isCaptureAddressed && caller.isKnown && voiceNow?.isEnough == true && !caller.isTheCaller(voiceNow)
    }

    /// Who is talking now, as far as one can tell by now (`WhoseWords`).
    private var speakerNow: SpeechLoudness.Speaker { speakerNow(usual: usualLoudness) }

    private func speakerNow(usual: Float?) -> SpeechLoudness.Speaker {
        WhoseWords.speaker(voiceID: heardByVoiceID, fadedAway: requestBox.endsWithSomebodyElse, hasName: isCaptureAddressed) {
            let said = requestBox.loudness(from: wordsFrom, to: requestBox.currentWriteCursor())
            return whoSpoke(said, usual: usual, voice: voiceNow, began: captureWordsBegan)
        }
    }

    /// Who said words without Benson's name, by the voice, how loud it was, and who was heard before.
    private func whoSpoke(_ loudness: Float, usual: Float?, voice: CallerVoice.Heard?, began: Double) -> SpeechLoudness.Speaker {
        caller.whoSpoke(SpeechLoudness.whoSpoke(loudness, usual: usual), voice, loudness: loudness, began: began,
                        after: othersHeard, othersLastHeard: othersLastHeard,
                        isAnswer: ShortAnswerWindow.isOpenNow || AppState.shared.phase == .confirming)
    }

    /// Where in the audio the words being heard now began.
    private var wordsFrom: Int64 { captureContinuesLastCommand ? continuesFrom : requestBox.currentCommandStartCursor() }
    private var voiceNow: CallerVoice.Heard? { voiceSoFar.flatMap { $0.from == wordsFrom ? $0.heard : nil } }

    /// The words Benson is listening to now are somebody else's.
    var isHearingSomebodyElse: Bool { isCommandActive && isSomebodyElseTalking }

    private func areSurelyForBenson(_ words: String) -> Bool {
        guard !isSomebodyElseTalking else { return false }
        let said = requestBox.loudness(from: requestBox.currentCommandStartCursor(), to: requestBox.currentWriteCursor())
        // A voice that Voice ID knows is the user's however quiet it is, and nothing gets this far before it is known.
        return Self.areSurelyForBenson(words, isAddressed: isCaptureAddressed, isExchangeGoingOn: isExchangeGoingOn, loudness: said,
                                       usual: isVoiceChecked ? nil : usualLoudness)
    }

    /// Any other way to ask for a site or an app, and the apps a sentence names further on. Only where the words are
    /// surely for Benson: whoever else is talking must not open anything.
    /// `isSure`: the voice pack heard them, which is right far more often than the small model that hears them first.
    private func getReadyEarly(for words: String, isSure: Bool = false) {
        guard isSure || Self.isEarlybirdConfidentForSpeculativePreOpen(latestEarlybirdUpdate), mayBeActedOnEarly(words) else { return }
        // "My messages" with a website in front may be that site's own.
        guard SpokenPlaces.partOfPage(in: words) == nil || !SafetyGate.isBrowserApp(NSWorkspace.shared.frontmostApplication?.localizedName ?? "") else { return }
        // Nor is a site opened where an open window goes by that name. "Switch back to Claude after ...": whether the window
        // is wanted now is asked.
        var window: EarlyOpen.Mention?
        if WindowSwitch.begins(words) {
            guard let open = OpenWindowsNow.shared.current() else { return }
            let front = NSWorkspace.shared.frontmostApplication?.processIdentifier
            if let match = WindowSwitch.window(in: words, open: open, front: front, isOver: false) {
                guard match.next == .unclear else { return }
                window = .init(name: match.name, target: Self.target(match))
            } else if WindowSwitch.window(in: words, open: open, front: front, isOver: true) != nil { return }
        }
        EarlyOpener.shared.heard(words, window: window, hasOpened: { [weak self] in self?.hasFiredSpeculativeTarget ?? true }) { [weak self] target in
            guard let self, self.isCommandActive, !self.isCommittingCommand, !self.isLiveDictating, !self.hasFiredSpeculativeTarget else { return }
            self.hasFiredSpeculativeTarget = true
            self.onSpeculativeTarget?(target)
        }
    }

    /// The words in the bar, as the voice pack has heard them so far. The small model is often not sure enough of its own.
    private func actEarly(on words: String) {
        guard !words.isEmpty, !isCommittingCommand, !isSteeringCapture, !isLiveDictating, !isLiveScrollingPure, !capturedViaPushToTalk else { return }
        if !hasFiredSpeculativeTarget, mayBeActedOnEarly(words), let target = Self.targetToPreOpen(in: words) {
            hasFiredSpeculativeTarget = true
            onSpeculativeTarget?(target)
        }
        getReadyEarly(for: words, isSure: true)
    }

    // MARK: - Muted at once

    /// "Mute yourself" counts as soon as it was said, as "stop" does, and not after the sentence was sent off.
    private func muteOnceSaid() {
        guard muteTask == nil, saidMute != nil else { return }
        let gen = sessionGeneration
        muteTask = Task { @MainActor [weak self] in
            while let self, !Task.isCancelled, self.sessionGeneration == gen, let order = self.saidMute {
                let quietMs = self.requestBox.commandSpeech().silenceMs
                let unchangedMs = Int((CFAbsoluteTimeGetCurrent() - self.lastCommandChangedAt) * 1000)
                // Where others talk or a fan runs it never gets quiet.
                if quietMs >= order.quietMs || unchangedMs >= order.quietMs * 3 {
                    self.muteTask = nil
                    AppState.shared.appendLog("Voice: told to mute, done \(min(quietMs, unchangedMs)) ms after the last word")
                    // Those words were the order: no command, and nothing for the task that is running.
                    self.cancelPendingCaptureForExternalCommand()
                    return OnOff.mute()
                }
                try? await Task.sleep(for: .milliseconds(30))
            }
            self?.muteTask = nil
        }
    }

    /// Whether the words so far are the order to mute itself, and not in somebody else's voice. It may be said softly.
    private var saidMute: MuteOrder? {
        guard isCommandActive, !isCommittingCommand, !isLiveDictating, !capturedViaPushToTalk, mayActOnLiveWords,
              !requiresVerificationBeforeLiveActions else { return nil }
        // The final pass hears best, as long as nothing was said since it began. Until then the quicker ones have to agree.
        // Right behind a command it has heard that one again too.
        let final = finalPass.flatMap { pass -> String? in
            guard let text = pass.text, requestBox.lastSpeechCursor() <= pass.covers.lastSpeechCursor + 800 else { return nil }
            guard let before = lastCommittedCommand, before.windowStart == pass.covers.windowStart else { return text }
            return FinalPassCover.words(in: text, behind: before.text)
        }
        let isHeardWell = final != nil || !previewText.said.isEmpty || !canTranscribeCommandsLocally
        let heard = final.map { [$0] } ?? [latestCommandText, previewText.said].filter { !$0.isEmpty }
        let orders = heard.map { MuteOrder($0, wakeWord: AppState.shared.wakeWord) }
        guard !orders.isEmpty, !orders.contains(nil), !isSomebodyElseTalking(usual: nil) else { return nil }
        guard orders.contains(.alone) else { return .itself }
        // One short word: the small model alone may have got it wrong, and with music on it is about the music.
        return isHeardWell && !AudioOutputProbe.isSomethingPlaying() ? .alone : nil
    }

    /// Said to Benson, and something to do now.
    private func mayBeActedOnEarly(_ words: String) -> Bool {
        !requiresVerificationBeforeLiveActions && areSurelyForBenson(words)
            && !Self.looksLikeThirdPersonOrHypothetical(words) && !SkillAssistant.shared.isDescribing(words)
    }

    /// The last command is on its way: words that came in while it was being transcribed count from here, unless the
    /// recognizer has started over since.
    private func hearWhatWasSaidMeanwhile() {
        guard let said = saidMeanwhile else { return }
        saidMeanwhile = nil
        guard isRunning, usingEarlybird, !isCommittingCommand, !isCommandActive,
              said.wereSaidAfterCommand(heardSpeechSince: requestBox.heardSpeechSinceCommit(), generationNow: EarlybirdLocalSTT.shared.currentGeneration)
        else { return }
        handleEarlybirdUpdate(said.update)
    }

    /// How long to wait for the voice pack when it is not in memory yet. The first time after an update macOS prepares it
    /// for many seconds: nobody waits that long for an answer, so then the live words are used almost at once.
    nonisolated static func longestWaitForVoicePack(isPreparing: Bool) -> Double { isPreparing ? 0.4 : 2.0 }

    /// This Mac's pass of a command. While the voice pack is still being prepared, the live words stand in for it.
    private func heard(_ pass: Task<LocalCommandPass, Never>?, or liveWords: LocalCommandPass) async -> LocalCommandPass {
        guard let pass else { return liveWords }
        guard SpeechLanguagePlan.current.usesVoicePack, !AppState.shared.isParakeetLoadedInRAM else { return await pass.value }
        let limit = Self.longestWaitForVoicePack(isPreparing: ParakeetLocalSTT.shared.isUnprepared)
        if let done = await pass.value(within: limit) { return done }
        if !Task.isCancelled { AppState.shared.appendLog("The voice pack is still being prepared: going by the live words") }
        return liveWords
    }

    /// The fallback timer for these words, longer while the user is thinking about what a skill should do.
    private func fallbackWaitMs(for command: String) -> UInt64 {
        let usual = Self.recommendedSilenceMs(for: command)
        return SkillAssistant.shared.needsTime(command) ? max(usual, UInt64(SkillAssistant.pauseWhileDescribingMs) + 300) : usual
    }

    private func handleAcousticSilence(silenceMs: Int) {
        guard isCommandActive, !capturedViaPushToTalk, !latestCommandText.isEmpty else { return }
        lastAcousticSilenceMs = silenceMs
        muteOnceSaid()
        // With Voice ID on, nothing is prepared or sent for a voice that is not known yet.
        let mayAct = mayActOnLiveWords && !requiresVerificationBeforeLiveActions

        let now = CFAbsoluteTimeGetCurrent()
        lastSilenceTickAt = now
        let sinceTextMs = Int((now - lastCommandChangedAt) * 1000.0)

        // 0. This Mac's final pass on the whole utterance so far, during the end-of-speech wait (reused at commit).
        if !isLiveDictating, silenceMs >= Self.finalPassStartSilenceMs,
           !isCaptureHeldForMedia
            || (finalPass?.text ?? latestCommandText).split(separator: " ").count <= OpenMicMediaPolicy.maxLocalCommandWords {
            startFinalPassIfNeeded(silenceMs: silenceMs)
            startVoiceCheckIfNeeded()
            actOnFinalPass()
        }

        // Whether the command is finished is judged on the final pass once it is in: the live words come from a much
        // smaller model, and one it got wrong ("scroll to" for "scroll down") reads as a sentence that goes on.
        let finalWords = finalPass?.text
        let words = finalWords ?? latestCommandText
        let wordCount = words.split(separator: " ").count

        // 1. The first look (AX + CDP + Screenshot), so that it is there when the command is complete.
        let endpointCfg = VoiceLexicon.active.endpoint
        let engineCfg = usingEarlybird ? endpointCfg.earlybird : endpointCfg.apple
        if mayAct, !isSteeringCapture && !isLiveDictating && !isLiveScrollingPure && !hasFiredPerceptionWarmup,
           silenceMs >= endpointCfg.perceptionWarmupMs, sinceTextMs >= 80,
           wordCount >= 2,
           !Self.looksLikeThirdPersonOrHypothetical(latestCommandText) {
            hasFiredPerceptionWarmup = true
            onPerceptionWarmup?(latestCommandText)
        }

        // 2. Skydive-style Draft-and-Cancel. The draft starts on the live words at the first quiet moment, because the
        // final pass is only ready when the command is. When that pass heard something else, its words replace the
        // draft. A draft does nothing until the command turns out to be exactly its words.
        let fromOpenNow = isFromOpenMic
        let isSideChatterDraft = liveWordsFit && fromOpenNow && !isExchangeGoingOn && OpenMicAddressee.assess(latestCommandText) == .sideChatter
        let draftEligible = mayAct && !isSteeringCapture && !isLiveDictating && !isLiveScrollingPure && liveScrolledStepCount == 0
            && !hasFiredSpeculativeDraft && !isSideChatterDraft
            && silenceMs >= engineCfg.speculativeDraftMs && sinceTextMs >= 100
            && wordCount >= 2
            && !Self.looksLikeThirdPersonOrHypothetical(latestCommandText)
            && !VoicePowerPolicy.current.isConstrained
            && !(fromOpenNow && currentAddress == nil && !SpeakerVerifierController.shared.isReadyForVerification
                 && caller.whoSpoke(SpeechLoudness.whoSpoke(SpeechLoudness.of(requestBox.snapshotCommandAudio()), usual: usualLoudness),
                                    voiceAtPause?.heard) == .somebodyElse)
        if draftEligible {
            if shouldUseSpeculativeDraft() {
                hasFiredSpeculativeDraft = true
                onSpeculativeDraftReady?(latestCommandText, fromOpenNow)
            } else if let pass = finalPass {
                hasFiredSpeculativeDraft = true
                if SpeechLanguagePlan.current.usesVoicePack, liveWordsFit, !wakeWordNeedsProof {
                    onSpeculativeDraftReady?(latestCommandText, fromOpenNow)
                }
                draftFromFinalPass(pass, fromOpenSession: fromOpenNow)
            }
        }

        // 2. Prosodic Acoustic VAD endpointing:
        // - Pure live scroll resets ultra-fast (240 ms) so follow-up "more / up" works back-to-back seamlessly!
        // - Earlybird-29M is already −90 ms ahead -> ultra-snappy 320 ms on complete >=4-word commands!
        // - Generous 2200 ms on trailing connectors/fillers ("and", "of", "uh", "um") so we never cut mid-thought
        // Complete, safe instant commands ("open YouTube", "next tab") commit after ~300 ms; other
        // one or two word fragments keep the longer wait because they are usually unfinished.
        var targetSilenceMs = VoiceEndpointPolicy.targetSilenceMs(
            for: words,
            context: VoiceEndpointPolicy.Context(
                usingEarlybird: usingEarlybird,
                isSteering: isSteeringCapture,
                isLiveDictating: isLiveDictating,
                isPureLiveScroll: isLiveScrollingPure && liveScrolledStepCount > 0
            )
        )

        // "Next" in a guide is a whole command, though it is one word.
        if GuideModeController.shared.isActive, GuideOrder(words, wakeWord: AppState.shared.wakeWord) != nil { targetSilenceMs = min(targetSilenceMs, engineCfg.instantCommandMs) }

        // Optional CoreML Smart Turn v3.2 prosodic end-of-turn detector (runs at most once per pause, and
        // only on utterances long enough for it to judge; see `SmartTurnController.targetSilenceMs`).
        if SmartTurnController.shared.isReadyForInference,
           SmartTurnController.judges(partial: words),
           !(isLiveScrollingPure && liveScrolledStepCount > 0),
           !isLiveDictating,
           !hasSentEndAudioFlush,
           silenceMs >= 180 {
            let token = smartTurnPauseToken
            if smartTurnEvaluatedToken != token && smartTurnTask == nil {
                smartTurnEvaluatedToken = token
                let gen = sessionGeneration
                let evalStartedAt = now
                smartTurnStartedAt = now
                smartTurnTask = Task { @MainActor [weak self] in
                    let prob = await SmartTurnController.shared.predictEndOfTurn()
                    guard !Task.isCancelled, let self, self.isCommandActive,
                          self.sessionGeneration == gen, self.smartTurnPauseToken == token else { return }
                    self.smartTurnTask = nil
                    self.smartTurnStartedAt = 0
                    self.smartTurnLastProb = prob
                    // A confident "finished" may commit sooner; Smart Turn never makes Benson wait longer.
                    if let prob, prob >= SmartTurnController.defaultThreshold {
                        let elapsedMs = max(0, Int((CFAbsoluteTimeGetCurrent() - evalStartedAt) * 1000.0))
                        self.handleAcousticSilence(silenceMs: silenceMs + elapsedMs)
                    }
                }
            }
            if let prob = smartTurnLastProb {
                targetSilenceMs = SmartTurnController.targetSilenceMs(
                    baseMs: targetSilenceMs,
                    probability: prob,
                    partial: words,
                    atLeastMs: takesNoRest() ? SmartTurnController.withoutARestMs : 0
                )
            }
        }

        if captureContinuesLastCommand, let before = lastCommittedCommand {
            targetSilenceMs = VoiceEndpointPolicy.targetSilenceMs(
                targetSilenceMs, goesOnAfter: before.pieces, words: before.text.split(separator: " ").count + wordCount
            )
        }

        if silenceMs >= targetSilenceMs, targetSilenceMs < SkillAssistant.pauseWhileDescribingMs, SkillAssistant.shared.needsTime(words) {
            targetSilenceMs = SkillAssistant.pauseWhileDescribingMs
        }

        pauseTargetMs = targetSilenceMs

        // The live words may still be catching up; the final pass has heard everything already.
        let minSinceTextMs = finalWords != nil ? 0 : (isLiveScrollingPure && liveScrolledStepCount > 0) ? 80 : engineCfg.minSinceTextMs
        let smartTurnElapsedMs = (smartTurnTask != nil && smartTurnStartedAt > 0)
            ? Int((now - smartTurnStartedAt) * 1000.0)
            : 0
        if silenceMs >= targetSilenceMs
            && sinceTextMs >= minSinceTextMs
            && !hasSentEndAudioFlush
            && (smartTurnTask == nil || smartTurnElapsedMs >= 120)
            && !isWaitingForVoice(silenceMs: silenceMs, targetMs: targetSilenceMs) {
            hasSentEndAudioFlush = true
            if isLiveScrollingPure && liveScrolledStepCount > 0 {
                commitCommand()
                return
            }
            // ZERO-FLUSH EARLYBIRD / PARAKEET / OPENAI PATH: skip the 220 ms Apple Speech flush wait!
            if usingEarlybird {
                commitCommand()
                return
            }
            // The command is heard again anyway (voice pack, Apple's recognizer or the cloud): no flush wait.
            if !isSteeringCapture && !isLiveDictating
                && (canTranscribeCommandsLocally || AppState.shared.effectiveTranscriptionMode.sendsAudio) {
                commitCommand()
                return
            }
            if usingModernAnalyzer {
                if #available(macOS 26.0, *), let engine = modernEngineBox as? ModernSpeechEngine {
                    engine.flushCurrentUtterance()
                }
            }
            // Note: On legacy SFSpeechRecognizer, avoid calling `recognitionRequest?.endAudio()` on tentative
            // pauses because `endAudio()` permanently closes the request if the user resumes speaking!
            // Allow 150 ms for flushed tokens to arrive (aborted automatically if user resumes speaking!)
            resetSilenceCommitTimer(ms: 150)
        }
    }

    // MARK: - Final pass (this Mac's text, during the end-of-speech wait)

    /// The final pass starts as soon as the speaker pauses, so that the words are there when the command is complete.
    nonisolated static let finalPassStartSilenceMs = Int((PauseReport.beginsSeconds * 1_000).rounded())
    /// What a pass heard is acted on before the command is complete only in a pause this long. In a shorter gap between
    /// two words it is often half of what is being said.
    nonisolated static let actInPauseMs = 150

    /// True when this Mac transcribes commands itself: the voice pack in a language it covers (installed), or
    /// Apple's recognizer or TinyASR in one it does not.
    private var canTranscribeCommandsLocally: Bool {
        !SpeechLanguagePlan.current.usesVoicePack || ParakeetLocalSTT.isModelDownloaded()
    }

    /// Runs this Mac's pass on the whole utterance so far (wake word cut out of the audio) as soon as the speaker
    /// pauses, once per pause. Speech that resumes invalidates it (`handleSpeechResumed`); a commit reuses it. When the last
    /// word ended softly after it began, one more hears all of it.
    private func startFinalPassIfNeeded(silenceMs: Int) {
        guard isCommandActive, canTranscribeCommandsLocally else { return }
        // Speech that goes on with the command before it is heard together with it, as it will be at the commit.
        let continued = captureContinuesLastCommand
            ? lastCommittedCommand.flatMap { JarvisOrchestrator.shared.canMergeContinuation(taskID: $0.taskID) ? $0 : nil } : nil
        let windowStart = continued?.windowStart ?? requestBox.currentCommandStartCursor()
        let lastSpeech = requestBox.lastSpeechCursor()
        var before: FinalPass?
        if let finalPass {
            if finalPass.covers.isWhole(sessionGen: sessionGeneration, windowStart: windowStart, lastSpeechCursor: lastSpeech) {
                guard missesSoftEnd(finalPass), silenceMs >= (takesNoRest() ? Self.softEndMs : Int(FrontVoice.softEndSeconds * 1_000)) else { return }
                before = finalPass
            }
            invalidateFinalPass()
        }
        let end = requestBox.currentWriteCursor()
        let window = continued.map { requestBox.snapshotJoinedAudio(from: $0.windowStart) } ?? requestBox.snapshotRecognitionAudio()
        guard window.count >= 4_800 else { return }
        let wakeWord = AppState.shared.wakeWord
        let viaWake = continued?.viaWakeWord ?? capturedViaWakeWord
        let knownCut = utteranceWakeCut.flatMap { $0.windowStart == windowStart ? $0.cut : nil }
        let appleLocale = SpeechLanguagePlan.current.appleCommandLocale
        let appleTerms = appleLocale == nil ? [] : currentSTTContext(wakeWord: wakeWord).appleTerms
        finalPassCounter &+= 1
        let id = finalPassCounter
        let task = Task { @MainActor in
            await CommandTranscriber.localPass(
                window: window,
                viaWakeWord: viaWake,
                wakeWord: wakeWord,
                knownWakeCut: knownCut,
                appleLocale: appleLocale,
                appleTerms: appleTerms,
                picked: SpeechLanguagePlan.current.picked
            )
        }
        // The words in the bar can wait.
        previewPass?.cancel()
        finalPass = FinalPass(
            id: id,
            covers: FinalPassCover(sessionGen: sessionGeneration, windowStart: windowStart, windowSamples: window.count,
                                   lastSpeechCursor: lastSpeech, end: end),
            task: task, text: before?.text, isActedOn: before?.isActedOn ?? false, quietMs: silenceMs
        )
        if before != nil, hasFiredSpeculativeDraft, let finalPass {
            draftFromFinalPass(finalPass, fromOpenSession: isFromOpenMic)
        }
        Task { @MainActor [weak self] in
            let pass = await task.value
            guard let self else { return }
            if self.finalPass?.id == id, self.isCommandActive, pass.wakeCutSamples != nil { self.wakeWordNeedsProof = false }
            if self.finalPass?.id == id, self.isCommandActive, pass.status == .text {
                self.finalPass?.text = pass.text
                self.muteOnceSaid()
                self.actOnFinalPass()
            }
            if self.finalPass?.id == id, self.isCommandActive, self.previewTask != nil, pass.status == .text, self.mayActOnLiveWords {
                self.show(self.previewText.settle(pass.text))
            }
            // The wake word sits at the start of the window: later passes of this utterance skip finding it.
            if let cut = pass.wakeCutSamples, WakeWordAudioCut.isSteady(cut: cut, clipSamples: pass.windowSamples) {
                self.utteranceWakeCut = (windowStart, KnownWakeCut(samples: cut, behindTheName: pass.text, address: pass.address))
            }
        }
    }

    /// The page moves as the words are heard, by whichever engine heard them right.
    private func actOnFinalPass() {
        guard let pass = finalPass, let text = pass.text, !pass.isActedOn, lastAcousticSilenceMs >= Self.actInPauseMs else { return }
        finalPass?.isActedOn = true
        guard mayActOnLiveWords, !isSteeringCapture, !isLiveDictating, !capturedViaPushToTalk, !requiresVerificationBeforeLiveActions else { return }
        processLiveScrollPartial(text, fullText: text)
        if liveScrolledStepCount == 0, mayBeActedOnEarly(text) { EarlyArranger.shared.paused(text) }
    }

    /// Voices are compared with the one that called. Where Voice ID is on, it knows better.
    private var listensForCaller: Bool {
        SpeakerVerifierController.shared.canTellVoices && !SpeakerVerifierController.shared.isReadyForVerification
    }

    /// Listens to whose voice it is, once per pause, next to the final pass.
    private func startVoiceCheckIfNeeded() {
        guard isCommandActive, listensForCaller else { return }
        let from = wordsFrom
        guard coveringVoiceCheck(from: from) == nil else { return }
        let audio = captureContinuesLastCommand ? requestBox.snapshotAudio(from: from) : requestBox.snapshotCommandAudio()
        let speech = requestBox.lastSpeechCursor(), gen = sessionGeneration
        let task = Task { await SpeakerVerifierController.shared.hear(audio) }
        voiceAtPause = VoiceAtPause(sessionGen: gen, from: from, lastSpeechCursor: speech, task: task)
        Task { @MainActor [weak self] in
            let heard = await task.value
            guard let self, let now = self.voiceAtPause, now.sessionGen == gen, now.from == from, now.lastSpeechCursor == speech else { return }
            self.voiceAtPause?.heard = heard
            self.voiceAtPause?.isDone = true
        }
    }

    /// Without the name it matters whose voice it is, and that takes about as long as the final pass. A pause that already
    /// ends the command can be shorter than that.
    private func isWaitingForVoice(silenceMs: Int, targetMs: Int) -> Bool {
        guard !isCaptureAddressed, currentAddress == nil, caller.isKnown, silenceMs < targetMs + Self.longestWaitForVoiceMs,
              let check = coveringVoiceCheck(from: wordsFrom) else { return false }
        return !check.isDone
    }

    /// Listens to whose voice it is while it goes on being said, from this cursor on.
    private func hearVoice(in said: @autoclosure () -> [Int16], from: Int64, seconds spoken: Double) {
        guard caller.isKnown, listensForCaller, spoken >= SpeechLoudness.judgeAfterSeconds else { return }
        let seconds = spoken >= 4 ? 4 : spoken >= 2 ? 2 : 1
        guard voiceSoFar.map({ $0.from != from || $0.seconds < seconds }) ?? true else { return }
        voiceSoFar = (from, seconds, false, nil)
        let audio = said()
        Task { @MainActor [weak self] in
            let heard = await SpeakerVerifierController.shared.hear(audio)
            guard let self, let now = self.voiceSoFar, now.from == from, now.seconds == seconds else { return }
            self.voiceSoFar = (from, seconds, true, heard)
        }
    }

    /// The check on the speech from this cursor on, when nothing was said after it began.
    private func coveringVoiceCheck(from: Int64) -> VoiceAtPause? {
        guard let check = voiceAtPause, check.sessionGen == sessionGeneration, check.from == from,
              requestBox.lastSpeechCursor() <= check.lastSpeechCursor + 800 else { return nil }
        return check
    }

    /// Whether live words that change during the pause drop the draft. Not while the final pass on the same audio is out:
    /// it replaces the draft itself when it heard something else, and speech that resumes ends both.
    nonisolated static func lateWordsDropDraft(finalPassOut: Bool, draftsOnLiveWordsOnly: Bool) -> Bool {
        !finalPassOut || draftsOnLiveWordsOnly
    }

    private var isFromOpenMic: Bool { !capturedViaWakeWord && !capturedViaManualTrigger && AppState.shared.isSessionAwake }

    /// Starts the speculative draft on the final pass's text once it is ready (same pause, nothing resumed).
    private func draftFromFinalPass(_ pass: FinalPass, fromOpenSession: Bool) {
        let gen = sessionGeneration
        Task { @MainActor [weak self] in
            let local = await pass.task.value
            guard let self, let current = self.finalPass, current.id == pass.id,
                  self.isCommandActive, self.sessionGeneration == gen, self.hasFiredSpeculativeDraft,
                  self.liveScrolledStepCount == 0,
                  !self.wakeWordNeedsProof || local.wakeCutSamples != nil else { return }
            let draftText = local.status == .text ? local.text : self.liveWordsFit ? self.latestCommandText : ""
            guard !draftText.isEmpty else { return }
            self.onSpeculativeDraftReady?(draftText, fromOpenSession)
        }
    }

    /// Nobody waits for it any more, so it does not stand in the way of the next one.
    private func invalidateFinalPass() {
        finalPass?.task.cancel()
        finalPass = nil
    }

    /// Over other sound nobody can tell the soft end of a word ("sheets") from it, so there a pass has to begin after it.
    private static let softEndMs = 220

    /// Whether the last word may have ended softly after this pass began.
    private func missesSoftEnd(_ pass: FinalPass) -> Bool {
        pass.covers.misses(softEnd: requestBox.currentSoftEndCursor()) || pass.quietMs < Self.softEndMs && takesNoRest()
    }

    /// The final pass for the commit, when it covers this window. To be taken before the commit starts a new session
    /// generation: after that it looks like the pass of an earlier command, and the command waits for a second one.
    private func takeFinalPassForCommit(windowSamplesNow: Int, windowStart: Int64) -> Task<LocalCommandPass, Never>? {
        let commit = FinalPassCover(sessionGen: sessionGeneration, windowStart: windowStart, windowSamples: windowSamplesNow,
                                    lastSpeechCursor: requestBox.lastSpeechCursor())
        guard let current = finalPass, current.covers.includes(commit), !missesSoftEnd(current) else {
            invalidateFinalPass()
            return nil
        }
        finalPass = nil
        return current.task
    }

    /// This Mac's pass for a commit: the one started at the pause (`takeFinalPassForCommit`), or a fresh one on `window`.
    private func localPassTask(startedAtPause: Task<LocalCommandPass, Never>?, window: [Int16], windowStart: Int64,
                               viaWakeWord: Bool, wakeWord: String, appleTerms: [String]) -> Task<LocalCommandPass, Never>? {
        guard canTranscribeCommandsLocally, window.count >= 3_200 else { return nil }
        if let startedAtPause { return startedAtPause }
        let knownCut = utteranceWakeCut.flatMap { $0.windowStart == windowStart ? $0.cut : nil }
        let appleLocale = SpeechLanguagePlan.current.appleCommandLocale
        return Task { @MainActor in
            await CommandTranscriber.localPass(
                window: window,
                viaWakeWord: viaWakeWord,
                wakeWord: wakeWord,
                knownWakeCut: knownCut,
                appleLocale: appleLocale,
                appleTerms: appleTerms,
                picked: SpeechLanguagePlan.current.picked
            )
        }
    }

    // MARK: - Dormant bare wake ("a benson" with nothing after it)

    private func scheduleBareWakeIfQuiet(transcript: String) {
        let key = Self.normalizeForTimerComparison(transcript)
        if pendingBareWakeText == key, pendingBareWakeTask != nil { return }
        pendingBareWakeTask?.cancel()
        pendingBareWakeText = key
        let delayMs = UInt64(max(100, VoiceLexicon.active.wake.ambiguousBareWakeDelayMs))
        let gen = sessionGeneration
        pendingBareWakeTask = Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: delayMs * 1_000_000)
            guard !Task.isCancelled, let self, self.isRunning, self.sessionGeneration == gen,
                  self.pendingBareWakeText == key, !self.isCommandActive, !AppState.shared.isSessionAwake else {
                return
            }
            self.pendingBareWakeTask = nil
            self.pendingBareWakeText = nil
            AppState.shared.isSessionAwake = true
            self.openMicUsed()
            self.activateCommandCapture(
                initialCommand: "",
                asSteering: false,
                viaWakeWord: true,
                manualTrigger: false,
                baseline: transcript,
                wokeBenson: true
            )
        }
    }

    private func cancelPendingBareWake() {
        pendingBareWakeTask?.cancel()
        pendingBareWakeTask = nil
        pendingBareWakeText = nil
    }

    /// Voice ID is on, and neither a hotkey nor push-to-talk started this: nothing may act on it until the voice is known.
    /// Anybody can say Benson's name.
    /// Where others talk too, the words so far are partly theirs, so they wait for the user's own stretch.
    private var requiresVerificationBeforeLiveActions: Bool {
        isVoiceChecked && (!liveVoice.isKnown || roomVoices.heardSomeoneElse(since: requestBox.currentCommandStartCursor()))
    }

    private var isVoiceChecked: Bool {
        SpeakerVerifierController.shared.isReadyForVerification && !capturedViaManualTrigger && !capturedViaPushToTalk
    }

    /// Looks at whose voice it is while the words are still being said.
    private func checkVoiceWhileTalking() {
        guard isCommandActive, isVoiceChecked, liveVoice.begin(at: ProcessInfo.processInfo.systemUptime) else { return }
        let capture = liveVoice.capture, heard = requestBox.snapshotCommandAudio()
        Task { @MainActor [weak self] in
            let check = await SpeakerVerifierController.shared.check(
                pcm16k: heard, deviceID: SpeakerVerifierController.currentDefaultInputDeviceUID()
            )
            self?.liveVoice.finish(check ?? .init(answer: .failed), capture: capture)
        }
    }

    // MARK: - Who is talking (Voice ID in a room with other people)

    /// Who is talking right now, by Voice ID. Nil when it is off or cannot tell.
    private var heardByVoiceID: RoomVoices.Voice? {
        SpeakerVerifierController.shared.isReadyForVerification ? roomVoices.talking(at: requestBox.currentWriteCursor()) : nil
    }

    /// Someone else was heard moments ago: a few words by themselves are as likely theirs.
    private var isRoomBusy: Bool {
        SpeakerVerifierController.shared.isReadyForVerification
            && roomVoices.heardSomeoneElse(since: requestBox.currentWriteCursor() - 10 * RoomVoices.window)
    }

    /// Runs while there is something that the wrong voice could disturb: words being heard as a command, or a task.
    private func followVoices() {
        guard roomTask == nil, mustFollowVoices else { return }
        roomTask = Task { @MainActor [weak self] in
            while !Task.isCancelled, let self, self.mustFollowVoices {
                await self.lookWhoIsTalking()
                try? await Task.sleep(for: .seconds(RoomVoices.every))
            }
            self?.roomTask = nil
        }
    }

    private var mustFollowVoices: Bool {
        isRunning && !isEnrollingSpeaker && SpeakerVerifierController.shared.isReadyForVerification
            && ((isCommandActive && !capturedViaPushToTalk) || JarvisOrchestrator.shared.hasRunningTask)
    }

    private func lookWhoIsTalking() async {
        let end = requestBox.currentWriteCursor(), start = end - RoomVoices.window
        guard start > 0, end - requestBox.lastSpeechCursor() < RoomVoices.window / 4, !DarianTTSPlayer.shared.isSpeaking else { return }
        let before = roomVoices.talkedLast(at: end), transcript = transcriptAtLook
        transcriptAtLook = lastTranscriptLength
        let check = await SpeakerVerifierController.shared.check(
            pcm16k: requestBox.snapshotAudio(within: start..<end), deviceID: SpeakerVerifierController.currentDefaultInputDeviceUID()
        )
        guard let check, let score = check.score, (check.speechSeconds ?? 1) >= RoomVoices.leastSpeech else { return }
        roomVoices.add(.init(start: start, end: end, score: score, speech: check.speechSeconds ?? 1))
        switch roomVoices.talking(at: end) {
        case .someoneElse:
            // "Wait" from across the room is not for Benson.
            if JarvisOrchestrator.shared.isVoiceHoldActive { JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson() }
            if isCommandActive, !capturedViaPushToTalk, !latestCommandText.isEmpty,
               roomVoices.userHasStopped(since: requestBox.currentCommandStartCursor()) {
                AppState.shared.appendLog("Voice ID: you stopped, and others go on talking")
                commitCommand()
            }
        case .user where before == .someoneElse && JarvisOrchestrator.shared.hasRunningTask:
            // The voice detector never closed between them, so this is where the user's words begin.
            pendingVoiceOnset = (ProcessInfo.processInfo.systemUptime - 1, min(transcript, lastTranscriptLength))
        default:
            break
        }
    }

    // MARK: - Something is playing

    /// Follows the session: playback is only watched while the open mic is on.
    private func observeSession() {
        guard stateCancellables.isEmpty else { return }
        MediaPlaybackMonitor.shared.onChange { playing in
            Task { @MainActor in WakeAndSTTManager.shared.handlePlaybackChange(playing: playing) }
        }
        let state = AppState.shared
        state.$isSessionAwake
            .combineLatest(state.$wakeWord)
            .sink { [weak self] isAwake, wakeWord in
                guard let self else { return }
                MediaPlaybackMonitor.shared.setActive(isAwake && self.isRunning && state.requireWakeWordDuringMedia)
                self.syncDormantWakeBias(isSessionAwake: isAwake, wakeWord: wakeWord)
            }
            .store(in: &stateCancellables)
    }

    private func handlePlaybackChange(playing: Bool) {
        hasLoggedHeldSpeech = false
        heldHintTask?.cancel()
        guard playing else {
            showOpenMicHeld(false)
            return
        }
        ownPauseUptime = nil
        onsetsSinceOwnPause = []
        // The bar says so once it is more than an alert sound; the verdict itself does not wait.
        heldHintTask = Task { @MainActor [weak self] in
            while true {
                try? await Task.sleep(nanoseconds: 300_000_000)
                guard !Task.isCancelled, let self, self.ownPauseUptime == nil,
                      let current = MediaPlaybackMonitor.shared.playback().last, current.end == nil else { return }
                guard current.isShort(now: ProcessInfo.processInfo.systemUptime) else {
                    self.showOpenMicHeld(AppState.shared.isSessionAwake)
                    return
                }
            }
        }
    }

    private func showOpenMicHeld(_ held: Bool) {
        let state = AppState.shared
        if state.isOpenMicHeldForMedia != held { state.isOpenMicHeldForMedia = held }
        syncDormantWakeBias()
    }

    /// Benson pressed the play/pause key for the user. After a pause, what plays should fall silent now, although the
    /// app may keep its stream open for a while (`OpenMicMediaPolicy.afterOwnPause`).
    func notePlayPauseKeySent(pausing: Bool) {
        onsetsSinceOwnPause = []
        guard pausing else {
            ownPauseUptime = nil
            return
        }
        let at = ProcessInfo.processInfo.systemUptime
        ownPauseUptime = at
        Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: UInt64((OpenMicMediaPolicy.ownPauseQuietSeconds + 0.1) * 1_000_000_000))
            guard let self, self.ownPauseUptime == at, AppState.shared.isOpenMicHeldForMedia,
                  self.effectivePlayback(speechStart: ProcessInfo.processInfo.systemUptime).last?.end != nil else { return }
            self.showOpenMicHeld(false)
        }
    }

    /// Playback as it matters for speech that began at `speechStart`.
    private func effectivePlayback(speechStart: Double) -> [PlaybackInterval] {
        let playback = MediaPlaybackMonitor.shared.playback()
        guard !playback.isEmpty, let ownPauseUptime else { return playback }
        // A click or a key since then may have started it again.
        guard !Self.userTouchedTheMac(since: ownPauseUptime + 0.3) else { return playback }
        return OpenMicMediaPolicy.afterOwnPause(playback, pausedAt: ownPauseUptime, onsets: onsetsSinceOwnPause, speechStart: speechStart)
    }

    /// A mouse click, key press or media key by the user's own hand since `uptime` (no permission needed).
    private nonisolated static func userTouchedTheMac(since uptime: Double) -> Bool {
        let now = ProcessInfo.processInfo.systemUptime
        // 14: NX_SYSDEFINED, the media keys.
        let kinds = [CGEventType.leftMouseDown, .keyDown, CGEventType(rawValue: 14)].compactMap { $0 }
        return kinds.contains { now - CGEventSource.secondsSinceLastEventType(.hidSystemState, eventType: $0) > uptime }
    }

    /// Whether what is being heard, unless it names Benson, may be what the speakers play. `start`: when the speech
    /// began, if the voice detector has heard a newer beginning since.
    private func isSpeechHeldForMedia(since start: Double? = nil) -> Bool {
        let now = ProcessInfo.processInfo.systemUptime
        let speechStart = min(start ?? now, lastVoiceOnsetUptime ?? now, now)
        return OpenMicMediaPolicy.verdict(speechStart: speechStart, now: now, playback: effectivePlayback(speechStart: speechStart)) == .held
    }

    /// The user addressed this capture to Benson: by name, a hotkey, a click or push-to-talk.
    private var isCaptureAddressed: Bool {
        capturedViaWakeWord || capturedViaManualTrigger || capturedViaPushToTalk
    }

    /// The current capture may be what the speakers play: it can only become a local command.
    private var isCaptureHeldForMedia: Bool {
        isCommandActive && !isCaptureAddressed && !isRestOfCommand && isSpeechHeldForMedia(since: captureSpeechStart)
    }

    /// What is said now goes on with a command that was said to Benson by name, and it is the user who says it. It needs no
    /// name of its own then, whatever plays: the pause before it was one in the middle of a sentence.
    private var isRestOfCommand: Bool {
        isCommandActive ? captureIsTheRest && captureContinuesLastCommand : whereUserGoesOn() != nil
    }

    /// While something plays: where in the recording the user went on with the command that was just taken.
    private func whereUserGoesOn() -> Int64? {
        guard let command = lastCommittedCommand, !command.fromOpenSession, let played = command.played,
              let end = command.said.last?.upperBound, JarvisOrchestrator.shared.canMergeContinuation(taskID: command.taskID),
              MediaPlaybackMonitor.shared.playback().last?.isCall != true else { return nil }
        let within = JarvisOrchestrator.shared.isWaitingForMore(taskID: command.taskID) ? .infinity : Self.continuationMergeWindowSeconds
        return OpenMicMediaPolicy.whereUserGoesOn(
            after: requestBox.snapshotAudio(from: end), played: played, usual: command.loudness, withinSeconds: within
        ).map { end + Int64($0) }
    }

    /// Whether what the user says after this pause would be lost: while something plays that is not much quieter than they are,
    /// it needs the name again. Looked at once per pause.
    private func takesNoRest() -> Bool {
        guard MediaPlaybackMonitor.shared.isPlaying else { return false }
        if let known = noRestInPause, known.pause == smartTurnPauseToken { return known.isLost }
        let isLost = playedLoudness(before: requestBox.currentCommandStartCursor()).map {
            !OpenMicMediaPolicy.playsFarBelow(played: $0, usual: SpeechLoudness.of(requestBox.snapshotCommandAudio()))
        } ?? true
        noRestInPause = (smartTurnPauseToken, isLost)
        return isLost
    }

    /// How loud what plays is at the microphone, by the seconds before the command that began at this cursor. Nil when it has
    /// not played for long enough to know. In a call the user talks to others as well, so there the name is always needed.
    /// A command given in those seconds only makes it seem louder.
    private func playedLoudness(before start: Int64) -> Float? {
        guard let playing = MediaPlaybackMonitor.shared.playback().last, playing.end == nil, !playing.isCall else { return nil }
        let began = ProcessInfo.processInfo.systemUptime - Double(requestBox.currentWriteCursor() - start) / 16_000
        let seconds = min(4, began - playing.start)
        guard seconds >= 2, playing.sound.map({ $0.last > began - seconds }) ?? true else { return nil }
        let before = requestBox.snapshotAudio(within: (start - Int64(seconds * 16_000))..<start)
        return before.count >= 32_000 ? SpeechLoudness.of(before) : nil
    }

    /// Whether anything may happen on the words so far: the live preview, the early draft, the screenshot warm-up,
    /// opening a page, typing or scrolling along. Not while something plays, even in a command that began before it, and
    /// not when somebody else is talking.
    private var mayActOnLiveWords: Bool {
        if isCaptureAddressed { return !(capturedViaWakeWord && wakeWordNeedsProof) }
        if isSomebodyElse { return false }
        if isRestOfCommand { return true }
        if let last = effectivePlayback(speechStart: captureSpeechStart).last,
           last.silentSince(now: ProcessInfo.processInfo.systemUptime) == nil { return false }
        return !isSpeechHeldForMedia(since: captureSpeechStart)
    }

    /// The transcript split at the start of the current utterance.
    private func splitAtUtterance(_ fullText: String) -> (before: String, words: String) {
        guard utteranceTextStart > 0, fullText.count >= utteranceTextStart else {
            utteranceTextStart = 0
            return ("", fullText.trimmingCharacters(in: .whitespacesAndNewlines))
        }
        var cut = fullText.index(fullText.startIndex, offsetBy: utteranceTextStart)
        // The recognizer may have rewritten a word since: never start inside one.
        while cut > fullText.startIndex, cut < fullText.endIndex, !fullText[cut].isWhitespace,
              !fullText[fullText.index(before: cut)].isWhitespace {
            cut = fullText.index(before: cut)
        }
        return (String(fullText[..<cut]), String(fullText[cut...]).trimmingCharacters(in: .whitespacesAndNewlines))
    }

    /// Open-mic speech while something plays: nothing leaves the voice loop. A short utterance is captured to see
    /// whether it is a local command, once it ends (`commitHeldSpeech`); anything longer is let go at once.
    private func considerHeldSpeech(_ fullText: String) {
        transcriptHasHeldWords = true
        let (before, words) = splitAtUtterance(fullText)
        let count = words.split(whereSeparator: \.isWhitespace).count
        guard count > 0 else { return }
        guard count <= OpenMicMediaPolicy.maxLocalCommandWords else {
            logHeldSpeech()
            watchHeldSpeechForWakeWord()
            return
        }
        guard AppState.shared.phase == .sleeping, !JarvisOrchestrator.shared.hasRunningTask,
              Self.normalizeForTimerComparison(words) != decidedHeldWords else { return }
        activateCommandCapture(initialCommand: words, asSteering: false, viaWakeWord: false, baseline: before)
    }

    /// Playback turned out to be behind the words of this capture: whatever was started on them is taken back.
    private func withdrawLiveWork() {
        stopLivePreview()
        if hasFiredSpeculativeDraft {
            hasFiredSpeculativeDraft = false
            onSpeculativeDraftCancelled?()
        }
        if isLiveDictating {
            isLiveDictating = false
            liveDictationDeclined = true
            liveDictatedWords = []
            onLiveDictationEnd?()
        }
        if AppState.shared.phase == .listening, !JarvisOrchestrator.shared.hasRunningTask {
            AppState.shared.phase = .sleeping
            AppState.shared.liveStatusText = ""
            StatusPillController.shared.syncNow(appState: AppState.shared)
        }
    }

    /// Lets go of a capture that is not for Benson, and keeps listening for the wake word in the same breath.
    private func dropHeldCapture() {
        silenceTimer?.cancel()
        silenceTimer = nil
        withdrawLiveWork()
        invalidateFinalPass()
        resetSmartTurnPauseState(clearAudio: false)
        isCommandActive = false
        isSteeringCapture = false
        captureContinuesLastCommand = false
        latestCommandText = ""
        lastNormalizedCommand = ""
        hasSentEndAudioFlush = false
        lastAcousticSilenceMs = 0
        transcriptHasHeldWords = true
        syncDormantWakeBias()
        logHeldSpeech()
        watchHeldSpeechForWakeWord()
    }

    /// Over a video or music, Earlybird misses the wake word more often than not. While such speech goes on, the voice
    /// pack hears the last few seconds about once a second, on this Mac, for one thing: a direct "Benson, ...". It stops
    /// when the talking stops. Never while dormant.
    private func watchHeldSpeechForWakeWord() {
        guard heldWakeTask == nil, SpeechLanguagePlan.current.usesVoicePack, ParakeetLocalSTT.isModelDownloaded() else { return }
        heldWakeTask = Task { @MainActor [weak self] in
            defer { self?.heldWakeTask = nil }
            var lastPass: ContinuousClock.Instant?
            var heardUpTo: Int64 = 0
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 80_000_000)
                guard !Task.isCancelled, let self, self.isRunning, AppState.shared.isSessionAwake, AppState.shared.phase != .confirming,
                      !(self.isCommandActive && self.isCaptureAddressed) else { return }
                let quietMs = self.requestBox.commandSpeech().silenceMs
                let newest = self.requestBox.lastSpeechCursor()
                guard newest > heardUpTo + 3_200 else {
                    if quietMs > 1_500 { return }
                    continue
                }
                // Once a second while the talking goes on, and once more when it pauses.
                let sinceLast = lastPass.map { CommandTranscriber.milliseconds(since: $0) } ?? .max
                guard sinceLast >= 1_000 || quietMs >= 250 else { continue }
                lastPass = .now
                heardUpTo = newest
                let generation = self.sessionGeneration
                // Two voices in one stretch: the voice pack writes down the first and often drops the second. From where
                // somebody much louder began there is none of the video in front of the name. Otherwise a short stretch
                // has less of it, and at a pause a longer one is tried too.
                let louder = self.requestBox.recognitionAudioOfLouderVoice(withinSeconds: 4.5)
                let stretches: [Double?] = (louder == nil ? [] : [nil]) + (quietMs >= 250 ? [2.6, 4.5] : [2.6])
                for seconds in stretches {
                    guard let recent = seconds.map(self.requestBox.recentRecognitionAudio(seconds:)) ?? louder,
                          let pass = await ParakeetLocalSTT.shared.transcribeDetailed(pcm16k: recent.samples) else { break }
                    guard !Task.isCancelled, !(self.isCommandActive && self.isCaptureAddressed) else { return }
                    guard self.sessionGeneration == generation else { break }
                    guard let address = WakeWordAudioCut.directAddress(words: pass.words, wakeWord: AppState.shared.wakeWord) else { continue }
                    // A little before the name: the words' times are to the nearest 80 ms.
                    self.wakeFromHeldSpeech(command: address.command, startCursor: recent.start + Int64(max(0, address.startSeconds - 0.16) * 16_000))
                    return
                }
            }
        }
    }

    /// This Mac's pass over a command whose wake word only Earlybird heard, over what plays: with the name in it, or nil
    /// when the voice pack does not hear one. `heardAt`: where in the window Earlybird had just heard it.
    private func withProvenWakeWord(_ local: LocalCommandPass, window: [Int16], heardAt: Int, wakeWord: String) async -> LocalCommandPass? {
        if local.status == .unavailable || local.wakeCutSamples != nil { return local }
        // In another language the voice pack only says whether the name is in it. Without it nobody here can tell.
        let isOtherLanguage = !SpeechLanguagePlan.current.usesVoicePack
        if isOtherLanguage, !ParakeetLocalSTT.isModelDownloaded() { return local }
        // Heard once more from just before the name, without the video's sentence in front of it.
        let start = isOtherLanguage ? max(0, heardAt - 17_600) : heardAt - 17_600
        guard start > 0 || isOtherLanguage, window.count - start >= 8_000 else { return nil }
        let again = await CommandTranscriber.localPass(
            window: Array(window[start...]), viaWakeWord: true, wakeWord: wakeWord, knownWakeCut: nil, appleLocale: nil, appleTerms: []
        )
        guard again.wakeCutSamples != nil else { return nil }
        return isOtherLanguage ? local : again
    }

    /// The wake word was heard over what plays: what follows it is a command like any other.
    private func wakeFromHeldSpeech(command: String, startCursor: Int64) {
        let wakeWord = AppState.shared.wakeWord
        let isMidTask = JarvisOrchestrator.shared.hasRunningTask
        if Self.isDirectSleepCommand(command, wakeWord: wakeWord) {
            onSleepListening?()
            beginRecognitionSession()
            return
        }
        if isMidTask, Self.isExplicitStopIntent(command, wakeWord: wakeWord) {
            lastEmergencyStopAt = CFAbsoluteTimeGetCurrent()
            onEmergencyStop?()
            beginRecognitionSession()
            return
        }
        openMicUsed()
        // The live transcript has no wake word in it: the command is about as many of its last words.
        let live = latestEarlybirdUpdate?.text ?? ""
        let words = live.split(whereSeparator: \.isWhitespace)
        let spoken = command.split(whereSeparator: \.isWhitespace).count
        let before = words.count > spoken ? String(live[..<words[words.count - spoken].startIndex]) : ""
        silenceTimer?.cancel()
        activateCommandCapture(initialCommand: command, asSteering: isMidTask, viaWakeWord: true, baseline: before)
        requestBox.markCommandStart(at: startCursor)
        wakeWordNeedsProof = false
    }

    /// One line each time something starts playing and is talked over, without the words. Not for alert sounds.
    private func logHeldSpeech() {
        guard !hasLoggedHeldSpeech, let current = MediaPlaybackMonitor.shared.playback().last else { return }
        guard !current.isShort(now: ProcessInfo.processInfo.systemUptime) else { return }
        hasLoggedHeldSpeech = true
        AppState.shared.appendLog(
            "Open mic: ignored speech while \(Self.appName(bundleID: current.app)) \(current.isCall ? "is in a call" : "plays sound") (say \"\(AppState.shared.wakeWord)\" first)"
        )
    }

    /// "Brave Browser" for the helper process that plays its sound.
    private static func appName(bundleID: String?) -> String {
        guard let bundleID, !bundleID.isEmpty else { return "another app" }
        let app = bundleID.range(of: ".helper", options: .caseInsensitive).map { String(bundleID[..<$0.lowerBound]) } ?? bundleID
        return NSWorkspace.shared.urlForApplication(withBundleIdentifier: app)?.deletingPathExtension().lastPathComponent ?? app
    }

    /// The end of a short utterance while something plays. The voice pack hears it on this Mac: a local command runs, and
    /// anything else is let go. Then nothing is thrown away or started over: over music the pause may not have been one,
    /// and "Benson" may be in it (`watchHeldSpeechForWakeWord`).
    private func commitHeldSpeech(liveText: String, window: [Int16], windowStart: Int64, voiceIDAudio: [Int16]) {
        let wakeWord = AppState.shared.wakeWord
        let words = liveText.split(whereSeparator: \.isWhitespace).count
        decidedHeldWords = Self.normalizeForTimerComparison(liveText)
        transcriptHasHeldWords = true
        guard words <= OpenMicMediaPolicy.maxLocalCommandWords,
              let localTask = localPassTask(
                startedAtPause: takeFinalPassForCommit(windowSamplesNow: window.count, windowStart: windowStart),
                window: window, windowStart: windowStart, viaWakeWord: false, wakeWord: wakeWord, appleTerms: []
              ) else {
            invalidateFinalPass()
            logHeldSpeech()
            return
        }
        cloudRefineTask?.cancel()
        let refineID = UUID()
        activeCloudRefineID = refineID
        cloudRefineTask = Task { @MainActor [weak self] in
            let local = await localTask.value
            guard let self else { return }
            defer { if self.activeCloudRefineID == refineID { self.cloudRefineTask = nil } }
            guard !Task.isCancelled, self.activeCloudRefineID == refineID else { return }
            let heard = local.status == .unavailable ? liveText : local.text
            let isForGuide = GuideModeController.shared.isActive && GuideOrder(heard, wakeWord: wakeWord) != nil
            guard let command = isForGuide ? heard : MediaPlaybackMonitor.shared.isInCall ? nil : OpenMicMediaPolicy.localCommand(in: heard),
                  !JarvisOrchestrator.shared.hasRunningTask, !(self.isCommandActive && self.isCaptureAddressed) else {
                self.logHeldSpeech()
                // "Benson, ..." that Earlybird missed: the watch finds it, and hears the rest of the sentence out.
                self.watchHeldSpeechForWakeWord()
                return
            }
            if SpeakerVerifierController.shared.isReadyForVerification, !voiceIDAudio.isEmpty,
               SpeakerVerifierController.shouldEnforceOpenMic(
                clipSeconds: Double(voiceIDAudio.count) / 16_000, isPTT: false, isManual: false, isStop: false
               ) {
                let check = await SpeakerVerifierController.shared.check(
                    pcm16k: voiceIDAudio, deviceID: SpeakerVerifierController.currentDefaultInputDeviceUID()
                )
                // Something is playing here, so a word or two do not count for the one who spoke last.
                guard check == nil || check?.answer == .yes, !Task.isCancelled, self.activeCloudRefineID == refineID else { return }
            }
            self.requestBox.markCommandCommitted()
            self.beginRecognitionSession()
            self.openMicUsed()
            AppState.shared.appendLog("STT (\(local.engine.isEmpty ? "live" : local.engine) \(local.latencyMs)ms): \(heard)")
            // Handed over as said to Benson: a local command ("pause") then runs on this Mac, with no model.
            self.dispatchFinalText(command, openSession: false, pttMode: nil, sttBackend: local.engine)
        }
    }

    // MARK: - The words in the bar

    /// While the user speaks a command, hears it so far with the voice pack a few times a second and shows the words
    /// (`LivePreviewText`). Nothing is shown without the voice pack. Dormant, nothing runs.
    private func startLivePreview() {
        stopLivePreview()
        guard SpeechLanguagePlan.current.usesVoicePack, ParakeetLocalSTT.isModelDownloaded() else { return }
        let gen = sessionGeneration
        previewTask = Task { @MainActor [weak self] in
            var lastStart: ContinuousClock.Instant?
            // Where the window starts, past the wake word once it was found and past settled words of a long command.
            var from: Int64?
            var nameEnds: Int64?
            var hasLookedAgain = false
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 40_000_000)
                guard !Task.isCancelled, let self, self.isCommandActive, self.sessionGeneration == gen else { return }
                let speech = self.requestBox.commandSpeech()
                guard !self.isLiveDictating, !self.isLiveScrollingPure,
                      self.mayActOnLiveWords || (self.capturedViaWakeWord && self.wakeWordNeedsProof),
                      LivePreviewPolicy.shouldStart(
                        msSinceLastStart: lastStart.map { CommandTranscriber.milliseconds(since: $0) } ?? .max,
                        showsWords: LiveCaptionState.shared.hasText,
                        silenceMs: speech.silenceMs,
                        speechMs: speech.speechMs,
                        isConstrained: VoicePowerPolicy.current.isConstrained
                      ) else { continue }
                lastStart = .now
                if !self.isCaptureAddressed, !self.captureContinuesLastCommand {
                    let began = self.requestBox.currentCommandStartCursor()
                    self.hearVoice(in: self.requestBox.snapshotCommandAudio(), from: began, seconds: Double(speech.speechMs) / 1_000)
                }
                let window = self.requestBox.currentCommandStartCursor()
                var start = from ?? window
                var clip = self.requestBox.snapshotRecognitionAudio(from: start)
                // Found in half a sentence, the end of the name is not exact enough for the final pass (the owner's word errors
                // went from 1% to 6% with it). So it is looked up once more, for that pass, when enough was said after it.
                let looksAgain = !hasLookedAgain && nameEnds != nil && from == nameEnds && self.utteranceWakeCut == nil
                    && WakeWordAudioCut.isSteady(cut: 0, clipSamples: clip.count)
                if looksAgain {
                    start = window
                    clip = self.requestBox.snapshotRecognitionAudio(from: start)
                }
                guard var pass = await self.hearForPreview(clip), !Task.isCancelled else { continue }
                if looksAgain { hasLookedAgain = true }
                var clipStart = start
                var isCut = start != window
                if !isCut,
                   let cut = WakeWordAudioCut.cutSamples(words: pass.words, wakeWord: AppState.shared.wakeWord,
                                                         clipSamples: clip.count, leadingOnly: !self.capturedViaWakeWord) {
                    self.wakeWordNeedsProof = false
                    if WakeWordAudioCut.isSteady(cut: cut, clipSamples: clip.count), self.isCommandActive, self.sessionGeneration == gen {
                        self.utteranceWakeCut = (window, self.knownWakeCut(cut, heard: pass.text))
                    }
                    // Heard with the name in front, the first word comes out wrong ("switched to Slack").
                    isCut = true
                    clipStart = start + Int64(cut)
                    from = clipStart
                    nameEnds = clipStart
                    clip = Array(clip[cut...])
                    guard self.requestBox.commandSpeech().silenceMs < Self.finalPassStartSilenceMs,
                          let again = await self.hearForPreview(clip) else { continue }
                    pass = again
                }
                guard !Task.isCancelled, self.isCommandActive, self.sessionGeneration == gen, self.mayActOnLiveWords else { continue }
                let seconds = Double(clip.count) / 16_000, before = self.previewText.said
                self.show(self.previewText.add(self.wordsWithoutWakeWord(pass, isCut: isCut), windowSeconds: seconds))
                if self.previewText.said != before { self.liveWordsChangedAt = CFAbsoluteTimeGetCurrent() }
                self.actEarly(on: self.previewText.said)
                self.muteOnceSaid()
                if let dropped = self.previewText.advance(windowSeconds: seconds) {
                    from = clipStart + Int64(dropped * 16_000)
                }
            }
        }
    }

    /// Where the name ends, for the final pass, from a pass over the command so far.
    private func knownWakeCut(_ samples: Int, heard: String) -> KnownWakeCut {
        let wakeWord = AppState.shared.wakeWord
        return KnownWakeCut(
            samples: samples,
            behindTheName: TranscriptHelpers.cleanRefinedTranscript(heard, wakeWord: wakeWord, capturedViaWakeWord: true),
            address: capturedViaWakeWord ? nil : SpokenAddress(openMic: heard, wakeWord: wakeWord)
        )
    }

    private func hearForPreview(_ clip: [Int16]) async -> LocalTranscription? {
        let pass = Task { await ParakeetLocalSTT.shared.transcribeDetailed(pcm16k: clip) }
        previewPass = pass
        return await withTaskCancellationHandler { await pass.value } onCancel: { pass.cancel() }
    }

    /// The pass's words without a wake word the cut did not find (nothing said after it yet, or an odd spelling).
    private func wordsWithoutWakeWord(_ pass: LocalTranscription, isCut: Bool) -> [RecognizedWord] {
        guard !isCut else { return pass.words }
        let cleaned = TranscriptHelpers.cleanRefinedTranscript(
            pass.text, wakeWord: AppState.shared.wakeWord, capturedViaWakeWord: capturedViaWakeWord
        )
        return Array(pass.words.suffix(cleaned.split(whereSeparator: \.isWhitespace).count))
    }

    private func show(_ words: LivePreviewText.Display) {
        LiveCaptionState.shared.update(confirmed: words.confirmed, uncertain: words.uncertain)
    }

    /// A command or a task is over, and its words with it. When the user is already saying the next one, those are the
    /// words in the bar, and they stay.
    private func clearWordsOfFinishedCommand() {
        if !isCommandActive { LiveCaptionState.shared.clear() }
    }

    private func stopLivePreview() {
        previewTask?.cancel()
        previewTask = nil
        previewText = LivePreviewText()
        LiveCaptionState.shared.clear()
    }

    /// What follows Benson's name at the start of open-mic speech, or nil when it does not start with it. While something
    /// plays it takes what wakes a sleeping Benson: a video mentions names in the middle of sentences too.
    nonisolated static func openMicAddress(in text: String, wakeWord: String, isHeldForMedia: Bool) -> String? {
        guard isHeldForMedia else {
            return afterLeadingName(in: text, wakeWord: wakeWord)
        }
        if case .direct(let command) = classifyDormantWake(in: text, wakeWord: wakeWord) { return command }
        return nil
    }

    /// A spoken approval while something plays: "Benson, go ahead", or "allow" with nothing around it. A video that
    /// says "go ahead" approves nothing.
    nonisolated static func approvesWhileMediaPlays(_ text: String, wakeWord: String) -> Bool {
        if let addressed = extractAfterWakeWord(in: text, wakeWord: wakeWord, requireDirectAddress: true) {
            return confirmationAnswer(in: addressed, lexicon: VoiceLexicon.active) == true
        }
        let said = text.lowercased().trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters))
        return confirmWords.contains(said) && !["go ahead", "approved"].contains(said)
    }

    // MARK: - Spoken answers to the confirmation card

    private func cancelConfirmationTasks() {
        confirmationVerifyTask?.cancel()
        confirmationVerifyTask = nil
        plainYesTask?.cancel()
        plainYesTask = nil
        messageAnswerTask?.cancel()
        messageAnswerTask = nil
        messageAnswer = ""
        spokenAnswerTask?.cancel()
        spokenAnswerTask = nil
    }

    /// Allows what the card asks. With Voice ID enrolled, a spoken approval is only accepted from the enrolled voice,
    /// however short it is. A clip too short to verify must be repeated or clicked.
    /// `said`: where the words of the yes are. `voice`: what Voice ID makes of them, where it has looked already.
    private func acceptSpokenApproval(said: [Range<Int64>] = [], voice: SpeakerVerifierController.ApprovalCheck? = nil) {
        cancelConfirmationTasks()
        lastProcessedTranscriptLength = lastTranscriptLength
        guard SpeakerVerifierController.shared.isReadyForVerification else {
            onConfirmationDecision?(true)
            beginRecognitionSession()
            return
        }
        let question = AppState.shared.pendingConfirmation
        confirmationVerifyTask = Task { @MainActor [weak self] in
            if said.isEmpty { await self?.waitForEndOfWord() }
            // People say "allow" again at once when nothing happens. That one is heard from its beginning, not from where the
            // check is over.
            guard let self, !Task.isCancelled else { return }
            let judgedUpTo = self.requestBox.currentWriteCursor(), loudAt = self.requestBox.lastLoudAt()
            var said = said
            if said.isEmpty {
                // The live words come without their times.
                let clip = self.requestBox.snapshotAnswerAudio(maxSeconds: 4)
                said = await self.words(in: clip)?.lastYes { Self.isYes($0, to: question) } ?? []
                if said.isEmpty { said = [clip.start..<clip.start + Int64(clip.samples.count)] }
            }
            let sound = self.requestBox.snapshotAudio(within: said), check: SpeakerVerifierController.ApprovalCheck
            if let voice { check = voice } else { check = await self.whoseYes(sound, to: question) }
            guard !Task.isCancelled, AppState.shared.phase == .confirming, AppState.shared.pendingConfirmation == question else { return }
            self.confirmationVerifyTask = nil
            guard !check.isYes else {
                self.onConfirmationDecision?(true)
                return
            }
            if check == .tooShort { AppState.shared.appendLog("Voice ID could not verify that approval: too short") }
            if check.mayHaveBeenTheUser, let yes = VoiceIDRecording.voice(in: sound) { self.unsureYeses = (self.unsureYeses + [yes.samples]).suffix(2) }
            AppState.shared.soundsLikeYes(false)
            AppState.shared.cardTalk.note = check == .tooShort ? CardTalk.tooShortForVoiceID : CardTalk.notKnownByVoiceID
            self.requestBox.markConfirmationStart(at: judgedUpTo)
            self.hearSpokenAnswer(after: loudAt)
        }
        beginRecognitionSession()
    }

    /// The live words can be there before the last of them is over, and half a word says little about a voice.
    private func waitForEndOfWord() async {
        for _ in 0..<25 where !Task.isCancelled && CFAbsoluteTimeGetCurrent() - requestBox.lastLoudAt() < Double(AnswerPause.hearMs) / 1_000 {
            try? await Task.sleep(for: .milliseconds(20))
        }
    }

    /// Whose voice a yes is in, going also by the ones before it that nobody could be told from.
    private func whoseYes(_ sound: [Int16], to question: PendingConfirmation?) async -> SpeakerVerifierController.ApprovalCheck {
        await SpeakerVerifierController.shared.verifyForApproval(
            pcm16k: sound, before: unsureYeses, deviceID: SpeakerVerifierController.currentDefaultInputDeviceUID(), isMinor: question?.isMinor == true,
            others: { [weak self] seconds in
                guard let self else { return true }
                return self.roomVoices.heardSomeoneElseTalking(since: self.requestBox.currentWriteCursor() - Int64(seconds * 16_000))
            }
        )
    }

    /// What the voice pack hears in a piece of the kept sound, and where in it. Nil without the voice pack.
    private func words(in clip: (start: Int64, samples: [Int16])) async -> HeardAnswer? {
        await ParakeetLocalSTT.shared.transcribeDetailed(pcm16k: clip.samples).map { HeardAnswer($0, start: clip.start, count: clip.samples.count) }
    }

    /// What is said while a card waits shows on the card, word by word, as the words of a command do in the bar: otherwise
    /// nothing tells the user that they are heard before they have finished. The answer itself is taken elsewhere.
    private func showWordsOnCard() {
        cardWordsTask?.cancel()
        LiveCaptionState.shared.clear()
        guard SpeechLanguagePlan.current.usesVoicePack, ParakeetLocalSTT.isModelDownloaded() else { return }
        cardWordsTask = Task { @MainActor [weak self] in
            var text = LivePreviewText()
            var lastStart: ContinuousClock.Instant?
            // Where what is being said begins, and where the last thing said was taken.
            var from: Int64?, taken = self?.requestBox.answerStartCursor() ?? 0
            while true {
                try? await Task.sleep(for: .milliseconds(40))
                guard !Task.isCancelled, let self else { return }
                guard AppState.shared.phase == .confirming else { return self.clearWordsOfFinishedCommand() }
                let speech = self.requestBox.commandSpeech(), start = self.requestBox.answerStartCursor()
                if start != taken || speech.silenceMs > Self.cardWordsStayMs {
                    taken = start
                    from = nil
                    text = LivePreviewText()
                    LiveCaptionState.shared.clear()
                }
                // Neither Benson's own voice nor what a video says.
                guard !self.isOutputSpeechMuted, !DarianTTSPlayer.shared.isSpeaking,
                      LivePreviewPolicy.shouldStart(
                        msSinceLastStart: lastStart.map { CommandTranscriber.milliseconds(since: $0) } ?? .max,
                        showsWords: LiveCaptionState.shared.hasText,
                        silenceMs: speech.silenceMs,
                        speechMs: speech.speechMs,
                        isConstrained: VoicePowerPolicy.current.isConstrained
                      ), !self.isSpeechHeldForMedia() else { continue }
                lastStart = .now
                let began = from ?? max(start, self.requestBox.speechOnsetCursor())
                from = began
                let clip = self.requestBox.snapshotRecognitionAudio(from: began)
                guard let pass = await self.hearForPreview(clip), !Task.isCancelled, AppState.shared.phase == .confirming,
                      self.requestBox.answerStartCursor() == taken else { continue }
                let seconds = Double(clip.count) / 16_000
                self.show(text.add(pass.words, windowSeconds: seconds))
                if let dropped = text.advance(windowSeconds: seconds) { from = began + Int64(dropped * 16_000) }
            }
        }
    }

    /// Words nothing came of go after this long.
    private nonisolated static let cardWordsStayMs = 3_000

    /// The live words come from a small, quick model that is late and often takes a lone "allow" for another word. So as soon
    /// as the voice pauses, all that was said since the question is heard again: by the voice pack, and at a card also as one
    /// of the expected answers (`SpokenAnswer`). A clear yes turns the button green there and then, with Voice ID on as soon
    /// as it knows the voice, and counts once nothing has followed it for a moment. An answer the live words already gave has
    /// closed the card by then. What else is said about a message has its own way (`takeAnswerOnceSaid`).
    /// `loudAt`: the last sound that is answered already.
    private func hearSpokenAnswer(after loudAt: CFAbsoluteTime? = nil) {
        spokenAnswerTask?.cancel()
        let before = loudAt ?? requestBox.lastLoudAt()
        spokenAnswerTask = Task { @MainActor [weak self] in
            var pause = AnswerPause(after: before)
            // Where the yes was said that may still be going on, and what Voice ID makes of it.
            var said: [Range<Int64>] = [], voice: SpeakerVerifierController.ApprovalCheck?
            // The end of what was said before the question is no answer to it.
            if loudAt == nil { try? await Task.sleep(for: .milliseconds(350)) }
            guard !Task.isCancelled, let question = AppState.shared.pendingConfirmation else { return }
            @MainActor func isStillAsked() -> Bool {
                !Task.isCancelled && AppState.shared.phase == .confirming && AppState.shared.pendingConfirmation == question
            }
            while true {
                try? await Task.sleep(for: .milliseconds(pause.isQuiet ? 80 : 20))
                guard isStillAsked(), let self else { return }
                let loudAt = self.requestBox.lastLoudAt(), now = CFAbsoluteTimeGetCurrent()
                // Benson reading its own question out says "allow" too.
                guard !self.isOutputSpeechMuted, !DarianTTSPlayer.shared.isSpeaking else {
                    pause.skip(to: loudAt)
                    AppState.shared.yesIsComing(false)
                    continue
                }
                let wordSeconds = now - (pause.began ?? now) + SpokenAnswer.leadSeconds
                let step = pause.next(now: now, loudAt: loudAt, live: self.messageAnswer)
                switch step {
                case .wait: continue
                case .wentOn: AppState.shared.yesIsComing(false)
                case .countYes: return self.acceptSpokenApproval(said: said, voice: voice)
                case .hear, .count:
                    let isHeldForMedia = self.isSpeechHeldForMedia()
                    let heard = await self.answer(to: question, wordSeconds: wordSeconds, isHeldForMedia: isHeldForMedia, isStillAsked: isStillAsked)
                    guard isStillAsked() else { return }
                    let isYes = Self.isClearYes(heard.text, to: question, isHeldForMedia: isHeldForMedia, wakeWord: AppState.shared.wakeWord)
                    if step == .hear {
                        (said, voice) = (heard.said, nil)
                        guard isYes else {
                            AppState.shared.yesIsComing(false)
                            continue
                        }
                        pause.isYes(after: heard.isSecondHearing && question.isMessage ? AnswerPause.messageMs : AnswerPause.countMs)
                        // With Voice ID on it is a yes only once the voice is known.
                        if SpeakerVerifierController.shared.isReadyForVerification {
                            AppState.shared.soundsLikeYes(true)
                            if !said.isEmpty { voice = await self.whoseYes(self.requestBox.snapshotAudio(within: said), to: question) }
                            guard isStillAsked() else { return }
                            guard voice?.isYes == true else { continue }
                        }
                        if self.requestBox.lastLoudAt() <= loudAt { AppState.shared.yesIsComing(true) }
                    } else if question.isMessage {
                        if isYes, !heard.isSecondHearing { return self.acceptSpokenApproval(said: heard.said) }
                    } else if self.takeSpokenAnswer(heard, isHeldForMedia: isHeldForMedia) {
                        return
                    }
                }
            }
        }
    }

    /// What was said since the question. `wordSeconds`: how far back the last thing said reaches.
    private func answer(to question: PendingConfirmation, wordSeconds: Double, isHeldForMedia: Bool, isStillAsked: @MainActor () -> Bool) async -> HeardAnswer {
        let lexicon = VoiceLexicon.active, wakeWord = AppState.shared.wakeWord
        func isAllow(_ word: [Int16]) async -> Bool {
            await SpokenLeadIn.isAllow(word, lexicon: lexicon, hear: { await ParakeetLocalSTT.shared.transcribeDetailed(pcm16k: $0)?.text })
        }
        func allow(in word: (start: Int64, samples: [Int16]), heardAs first: String) -> HeardAnswer {
            AppState.shared.appendLog("Heard \(Self.answerForLog(first)) at the question, and \"allow\" when it was heard again")
            return HeardAnswer(text: "Allow", said: said(in: word), isSecondHearing: true)
        }
        func said(in word: (start: Int64, samples: [Int16])) -> [Range<Int64>] {
            let end = word.start + Int64(word.samples.count)
            return [max(word.start, end - Int64((wordSeconds - SpokenAnswer.leadSeconds + SpokenAnswer.voiceLeadSeconds) * 16_000))..<end]
        }
        if question.isMessage {
            // Without the voice pack, the live words are all there is.
            guard let heard = await words(in: requestBox.snapshotConfirmationAudio(maxSeconds: 20)) else { return HeardAnswer(text: messageAnswer) }
            // What else is said goes into the message or changes it, so only the strict way of hearing it again counts here.
            let word = requestBox.snapshotAnswerAudio(maxSeconds: wordSeconds), answer = MessageAnswer(heard.text, wakeWord: wakeWord, lexicon: lexicon)
            guard isStillAsked(), !isHeldForMedia, answer != .yes, answer != .no,
                  SpokenLeadIn.mayBeAtAMessage(heard.text, seconds: Double(word.samples.count) / 16_000), await isAllow(word.samples) else { return heard }
            return allow(in: word, heardAs: heard.text)
        }
        // From the question on, so that "I would not" before "allow it" still counts.
        let all = requestBox.snapshotAnswerAudio(maxSeconds: 8), word = requestBox.snapshotAnswerAudio(maxSeconds: wordSeconds)
        let heard = await words(in: all) ?? HeardAnswer()
        guard isStillAsked(), usingEarlybird, !isHeldForMedia, Double(word.samples.count) / 16_000 <= SpokenAnswer.longestSeconds + 1,
              question.button(namedIn: heard.text, wakeWord: wakeWord) == nil,
              Self.confirmationAnswer(in: heard.text, lexicon: lexicon) == nil,
              !Self.isPlainYes(heard.text, wakeWord: wakeWord, lexicon: lexicon),
              let model = await EarlybirdLocalSTT.shared.sharedModel() else { return heard }
        let (text, isAnswer) = await SpokenAnswer.hear(word.samples, model: model, lexicon: lexicon)
        if isAnswer { return HeardAnswer(text: text, said: said(in: word)) }
        guard isStillAsked(), !SpokenLeadIn.agree(text, heard.text), await isAllow(word.samples) else { return heard }
        return allow(in: word, heardAs: heard.text)
    }

    /// "Send it" at a message, "allow" or "go ahead" at a card: a yes that nobody starts another sentence with, as they do
    /// with "yes".
    nonisolated static func isClearYes(
        _ heard: String, to question: PendingConfirmation, isHeldForMedia: Bool, wakeWord: String, lexicon: VoiceLexicon.Resolved = VoiceLexicon.active
    ) -> Bool {
        if question.isMessage { return !isHeldForMedia && MessageAnswer.isGoAhead(heard, wakeWord: wakeWord, lexicon: lexicon) }
        return confirmationAnswer(in: heard, lexicon: lexicon) == true && isClearGoAhead(heard, wakeWord: wakeWord, lexicon: lexicon)
            && (!isHeldForMedia || approvesWhileMediaPlays(heard, wakeWord: wakeWord))
    }

    /// Any words that say yes to it and nothing else.
    private static func isYes(_ said: String, to question: PendingConfirmation?) -> Bool {
        let wakeWord = AppState.shared.wakeWord, lexicon = VoiceLexicon.active
        if question?.isMessage == true { return MessageAnswer(said, wakeWord: wakeWord, lexicon: lexicon) == .yes }
        if let isNamed = question?.button(namedIn: said, wakeWord: wakeWord) { return isNamed }
        return isClearGoAhead(said, wakeWord: wakeWord, lexicon: lexicon) || isPlainYes(said, wakeWord: wakeWord, lexicon: lexicon)
    }

    /// A no leaves out the step that was asked about, and the task goes on. "Stop" ends the task.
    private func decline(_ heard: String) {
        AppState.shared.appendLog("Heard \(Self.answerForLog(heard)) at the question: a no")
        if Self.isExplicitStopIntent(heard, wakeWord: AppState.shared.wakeWord) { onEmergencyStop?() }
        onConfirmationDecision?(false)
    }

    /// Settles the card with what was heard, by the same rules as the live words. True when that ended the question or
    /// began to check whose voice it was.
    private func takeSpokenAnswer(_ answer: HeardAnswer, isHeldForMedia: Bool) -> Bool {
        let heard = answer.text, wakeWord = AppState.shared.wakeWord, lexicon = VoiceLexicon.active
        let question = AppState.shared.pendingConfirmation, named = question?.button(namedIn: heard, wakeWord: wakeWord)
        switch named ?? Self.confirmationAnswer(in: heard, lexicon: lexicon) {
        case false?:
            // "I don't know what that is" has a "not" in it too, and may be a question.
            guard named == false || Self.isPlainNo(heard, wakeWord: wakeWord, lexicon: lexicon, at: question) else {
                takeAnswerOnceSaid(heard)
                return false
            }
            cancelConfirmationTasks()
            lastProcessedTranscriptLength = lastTranscriptLength
            decline(heard)
            beginRecognitionSession()
            return true
        case true? where named == true:
            acceptPlainYesOnceAlone()
            return false
        case true?:
            guard !isHeldForMedia || Self.approvesWhileMediaPlays(heard, wakeWord: wakeWord) else { return false }
            guard Self.isClearGoAhead(heard, wakeWord: wakeWord, lexicon: lexicon) else {
                takeAnswerOnceSaid(heard)
                return false
            }
            acceptSpokenApproval(said: answer.said)
            return true
        case nil:
            guard Self.isPlainYes(heard, wakeWord: wakeWord, lexicon: lexicon) else {
                if heard.contains(where: \.isLetter), !isHeldForMedia {
                    AppState.shared.appendLog("Heard \(Self.answerForLog(heard)) at the question, which is neither allow nor deny")
                    takeAnswerOnceSaid(heard)
                }
                return false
            }
            acceptPlainYesOnceAlone()
            return false
        }
    }

    /// A word or two near a question was meant as its answer; a sentence may be to someone else.
    nonisolated static func answerForLog(_ heard: String) -> String {
        heard.split(whereSeparator: \.isWhitespace).count <= 3 ? "\"\(heard.trimmingCharacters(in: .whitespacesAndNewlines))\"" : "something"
    }

    /// People start sentences with "yes", so it approves only once nothing has followed it, and never while something
    /// plays: a video says "yes" too.
    private func acceptPlainYesOnceAlone() {
        guard plainYesTask == nil else { return }
        let expectedConfirmation = AppState.shared.pendingConfirmation
        let heardAt = CFAbsoluteTimeGetCurrent()
        plainYesTask = Task { @MainActor [weak self] in
            while true {
                try? await Task.sleep(for: .milliseconds(80))
                guard !Task.isCancelled,
                      let self,
                      AppState.shared.phase == .confirming,
                      AppState.shared.pendingConfirmation == expectedConfirmation else {
                    return
                }
                let sinceHeard = Int((CFAbsoluteTimeGetCurrent() - heardAt) * 1000)
                guard min(sinceHeard, self.requestBox.commandSpeech().silenceMs) >= Self.plainYesSilenceMs else { continue }
                self.plainYesTask = nil
                if !self.isSpeechHeldForMedia() { self.acceptSpokenApproval() }
                return
            }
        }
    }

    /// "Make it friendlier", said about a typed message, or "what does that do?" at a card: once it has been said in full,
    /// the voice pack hears it again and it is handed on. A plain yes or no is still just that.
    private func takeAnswerOnceSaid(_ live: String) {
        messageAnswer = live
        guard messageAnswerTask == nil else { return }
        let expectedConfirmation = AppState.shared.pendingConfirmation
        let isMessage = expectedConfirmation?.isMessage == true
        // Said soon after the message was shown, it may be the rest of what the user had to say in it.
        let mayGoOn = isMessage && Date().timeIntervalSince(confirmationArmedAt) < Self.goesOnWithin
        func isStillAsked() -> Bool {
            AppState.shared.phase == .confirming && AppState.shared.pendingConfirmation == expectedConfirmation
        }
        messageAnswerTask = Task { @MainActor [weak self] in
            var lastChange = CFAbsoluteTimeGetCurrent(), seen = "", last = HeardAnswer(), pcm: [Int16] = []
            let wakeWord = AppState.shared.wakeWord, lexicon = VoiceLexicon.active
            // "Yes" and then "but change the time": what is said while the voice pack listens again counts too.
            repeat {
                while true {
                    try? await Task.sleep(for: .milliseconds(40))
                    guard !Task.isCancelled, let self, isStillAsked() else { return }
                    if self.messageAnswer != seen { seen = self.messageAnswer; lastChange = CFAbsoluteTimeGetCurrent() }
                    let unchangedMs = Int((CFAbsoluteTimeGetCurrent() - lastChange) * 1000)
                    let quietMs = min(unchangedMs, self.requestBox.commandSpeech().silenceMs)
                    if quietMs >= Self.messageAnswerSilenceMs { break }
                }
                guard let self else { return }
                let clip = self.requestBox.snapshotConfirmationAudio(maxSeconds: 20)
                pcm = clip.samples
                // Without the voice pack, the live words are all there is.
                last = await self.words(in: clip) ?? HeardAnswer(text: seen)
                guard !Task.isCancelled, isStillAsked() else { return }
            } while self?.messageAnswer != seen
            guard let self else { return }
            let heard = last.text, isHeldForMedia = self.isSpeechHeldForMedia()
            self.messageAnswerTask = nil
            self.messageAnswer = ""
            self.lastProcessedTranscriptLength = self.lastTranscriptLength
            var answer = MessageAnswer(heard, wakeWord: wakeWord, lexicon: lexicon, isHeldForMedia: isHeldForMedia,
                                       filterSideTalk: AppState.shared.useLocalAddresseeFilter, modelTellsSideTalk: !isMessage || mayGoOn,
                                       leaves: expectedConfirmation?.leaves)
            // "Send it" agrees to a message. A card takes only its own words for a yes (`takeSpokenAnswer`).
            if !isMessage, answer == .yes { answer = .words(heard) }
            if answer != .notForBenson, let isNamed = expectedConfirmation?.button(namedIn: heard, wakeWord: wakeWord) { answer = isNamed ? .yes : .no }
            if !isMessage, CardTalk.isOwnVoice(heard, of: expectedConfirmation, answers: AppState.shared.cardTalk.exchanges.map(\.answer)) {
                answer = .notForBenson
            }
            switch answer {
            case .notForBenson:
                AppState.shared.soundsLikeYes(false)
                self.requestBox.markConfirmationStart()
                self.beginRecognitionSession()
            case .no:
                self.decline(heard)
                self.beginRecognitionSession()
            case .yes:
                self.acceptSpokenApproval(said: last.said)
            case .words(let said):
                // Whoever else is talking changes no message and closes no card (`WhoseWords`). With Voice ID on, a yes needs
                // more: a voice that is surely the user's.
                var mayMeanYes = OutboundSendPolicy.mayMeanYes(said), byVoiceID: RoomVoices.Voice?
                if SpeakerVerifierController.shared.isReadyForVerification {
                    let sound = last.said.isEmpty ? pcm : self.requestBox.snapshotAudio(within: last.said)
                    let check = await SpeakerVerifierController.shared.verifyForApproval(
                        pcm16k: sound, deviceID: SpeakerVerifierController.currentDefaultInputDeviceUID())
                    byVoiceID = WhoseWords.voice(check)
                    if check == .tooShort { mayMeanYes = false }
                }
                let voice = self.caller.isKnown && byVoiceID == nil ? await SpeakerVerifierController.shared.hear(pcm) : nil
                guard !Task.isCancelled, isStillAsked() else { return }
                let who = WhoseWords.speaker(voiceID: byVoiceID, hasName: Self.addressingWakeRange(in: heard, wakeWord: wakeWord) != nil) {
                    self.caller.whoSpoke(SpeechLoudness.whoSpoke(SpeechLoudness.of(pcm), usual: self.usualLoudness), voice)
                }
                if who == .somebodyElse {
                    AppState.shared.appendLog(byVoiceID == nil ? "Said at the card by somebody else, by the voice or from further away"
                                                               : "Voice ID: that answer was not your voice")
                    self.requestBox.markConfirmationStart()
                    self.beginRecognitionSession()
                    return
                }
                if isMessage {
                    self.onMessageAnswer?(said, mayMeanYes)
                } else {
                    // The card stays, and what is said next is heard by itself.
                    self.requestBox.markConfirmationStart()
                    self.onCardWords?(said, Self.confirmationAnswer(in: said, lexicon: lexicon) == false)
                }
                self.beginRecognitionSession()
            }
        }
    }

    private nonisolated static let messageAnswerSilenceMs = 800
    /// Whoever stopped to think goes on within this many seconds after the card with the message came up.
    private nonisolated static let goesOnWithin: TimeInterval = 8

    /// Long enough for the words after a short pause to reach the transcript ("yes, but not that one").
    private nonisolated static let plainYesSilenceMs = 700

    // MARK: - Live Transcript Handling

    func handleTranscript(_ fullText: String, isFinal: Bool) {
        guard !isEnrollingSpeaker else { return }
        let lower = fullText.lowercased()
        let appState = AppState.shared

        // Speech without the wake word that may come from the speakers (the session awake; asleep, only the wake word
        // counts anyway).
        let isHeldForMedia = appState.isSessionAwake && !(isCommandActive && isCaptureAddressed)
            && isSpeechHeldForMedia(since: isCommandActive ? captureSpeechStart : nil) && !isRestOfCommand
        if !isHeldForMedia {
            appState.lastHeardPreview = fullText.split(separator: " ").suffix(8).joined(separator: " ")
        }

        if lower.count < lastProcessedTranscriptLength {
            lastProcessedTranscriptLength = 0
        }
        followVoices()
        // While a voice hold is on, tell it what has been said since the speech began. Without one, the first
        // word of fresh speech during a task may start it.
        if JarvisOrchestrator.shared.isVoiceHoldActive {
            var start = voiceHoldTranscriptStart ?? 0
            if lower.count < start { start = 0 }
            voiceHoldTranscriptStart = start
            let from = lower.index(lower.startIndex, offsetBy: min(start, lower.count))
            JarvisOrchestrator.shared.updateVoiceHold(utterance: String(lower[from...]))
        } else {
            voiceHoldTranscriptStart = nil
            startVoiceHoldIfWordsHeard(lower: lower)
        }
        lastTranscriptLength = lower.count
        let tailText: String
        if lower.count > lastProcessedTranscriptLength {
            let idx = lower.index(lower.startIndex, offsetBy: min(lastProcessedTranscriptLength, lower.count))
            tailText = String(lower[idx...]).trimmingCharacters(in: .whitespacesAndNewlines)
        } else {
            tailText = ""
        }

        // 1. Highest priority: verbal confirmation gate (with 350ms post-reset arming delay to defeat stale transcripts)
        if appState.phase == .confirming {
            if Date() < confirmationArmedAt {
                lastProcessedTranscriptLength = lower.count
                return
            }
            if let question = appState.pendingConfirmation, question.isMessage {
                if tailText.contains(where: \.isLetter) {
                    // "Send it" turns the button green as soon as it is said (`hearSpokenAnswer`). A plain "yes" waits for what may
                    // follow, and the button shows that it was heard.
                    let lexicon = VoiceLexicon.active, isYes = MessageAnswer(tailText, wakeWord: appState.wakeWord, lexicon: lexicon) == .yes
                    appState.soundsLikeYes(!isHeldForMedia && isYes && !MessageAnswer.isGoAhead(tailText, wakeWord: appState.wakeWord, lexicon: lexicon))
                    takeAnswerOnceSaid(tailText)
                }
                return
            }
            let named = appState.pendingConfirmation?.button(namedIn: tailText, wakeWord: appState.wakeWord)
            let answer = named ?? Self.confirmationAnswer(in: tailText, lexicon: VoiceLexicon.active)
            if answer == false, named == nil, !Self.isPlainNo(tailText, wakeWord: appState.wakeWord, lexicon: VoiceLexicon.active, at: appState.pendingConfirmation) {
                appState.soundsLikeYes(false)
                plainYesTask?.cancel()
                plainYesTask = nil
                takeAnswerOnceSaid(tailText)
                return
            }
            if answer == false {
                lastProcessedTranscriptLength = lower.count
                cancelConfirmationTasks()
                decline(tailText)
                beginRecognitionSession()
                return
            }
            if named == nil, answer == true, Self.isClearGoAhead(tailText, wakeWord: appState.wakeWord, lexicon: VoiceLexicon.active) {
                guard !isHeldForMedia || Self.approvesWhileMediaPlays(splitAtUtterance(fullText).words, wakeWord: appState.wakeWord) else { return }
                acceptSpokenApproval()
            } else if named == true || Self.isPlainYes(tailText, wakeWord: appState.wakeWord, lexicon: VoiceLexicon.active) {
                if !isHeldForMedia { appState.soundsLikeYes(true) }
                acceptPlainYesOnceAlone()
            } else if tailText.contains(where: \.isLetter) {
                appState.soundsLikeYes(false)
                plainYesTask?.cancel()
                plainYesTask = nil
                takeAnswerOnceSaid(tailText)
            }
            return
        }

        // 1.5 High priority: explicit multi-word sleep phrases ("stop listening", "go to sleep", "go dormant")
        // Checked BEFORE `stopWords` so "stop listening" puts Jarvis truly dormant instead of only cancelling a turn!
        if !isLiveDictating && appState.isSessionAwake && !tailText.isEmpty,
           !isHeldForMedia || splitAtUtterance(fullText).words.split(whereSeparator: \.isWhitespace).count <= OpenMicMediaPolicy.maxLocalCommandWords {
            let cleanTail = tailText.trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters))
            let completingStopListening = (CFAbsoluteTimeGetCurrent() - lastEmergencyStopAt) < 4.5 && cleanTail == "listening"
            if !Self.looksLikeThirdPersonOrHypothetical(fullText) &&
               (Self.matchesUnambiguousSleepPhrase(in: tailText) || completingStopListening) {
                lastProcessedTranscriptLength = lower.count
                lastLiveScrollDirection = nil
                lastLiveScrollAt = 0
                onSleepListening?()
                beginRecognitionSession()
                return
            }
        }

        // 2. High priority: standalone / utterance-final "STOP" / "WAIT" / "CANCEL" / "UNDO" halts or rewinds immediately
        // (Skip during live dictation and never trip on "click the stop button", "don't stop", or "wait for...")
        if let reflex = Self.earlyInterruptReflex(
            for: tailText,
            phase: appState.phase,
            isLiveDictating: isLiveDictating,
            canUndoLastTask: appState.canUndoLastTask,
            wakeWord: appState.wakeWord,
            isFinal: isFinal
        ) {
            lastProcessedTranscriptLength = lower.count
            LiveCaptionState.shared.clear()
            switch reflex {
            case .stop:
                lastEmergencyStopAt = CFAbsoluteTimeGetCurrent()
                onEmergencyStop?()
            case .undo:
                onQuickUndo?()
            }
            beginRecognitionSession()
            return
        }

        // 3. Already capturing an utterance (wake word, Option+Space, or active open session)
        if isCommandActive {
            noticeSomebodyElse()
            transcriptWithName = Self.transcriptWithName(transcriptWithName, then: fullText, wakeWord: appState.wakeWord)
            // If Open-Session passive capture grabbed the first 3 chars of the wake word (e.g. "Ben" -> "Benson"),
            // promote to explicit wake-word capture immediately so the Listening orb pops right up!
            if !isSteeringCapture,
               !capturedViaWakeWord,
               !capturedViaManualTrigger,
               !Self.looksLikeThirdPersonOrHypothetical(fullText),
               let afterWake = Self.openMicAddress(
                   in: isHeldForMedia ? fullText : Self.said(in: fullText, after: baselineTextBeforeCapture),
                   wakeWord: appState.wakeWord, isHeldForMedia: isHeldForMedia
               ),
               !(afterWake.isEmpty && !isHeldForMedia && latestCommandText.split(whereSeparator: { $0.isWhitespace }).count > 2) {
                capturedViaWakeWord = true
                transcriptWithName = fullText
                wakeWordNeedsProof = isHeldForMedia
                wakeHeardCursor = requestBox.currentWriteCursor()
                captureContinuesLastCommand = false
                syncDormantWakeBias()
                if previewTask == nil {
                    onSpeechOnset?()
                    startLivePreview()
                }
                AppState.shared.dismissReplyOnceRead()
                AppState.shared.phase = .listening
                StatusPillController.shared.syncNow(appState: AppState.shared)
                if afterWake.isEmpty {
                    latestCommandText = ""
                    lastNormalizedCommand = ""
                    lastCommandChangedAt = CFAbsoluteTimeGetCurrent()
                    SoundCuePlayer.shared.play(.wake)
                    resetSilenceCommitTimer(ms: UInt64(max(500, VoiceLexicon.active.endpoint.emptyWakeListenMs)))
                    return
                }
            }
            let cmd = Self.extractActiveCommand(
                fullText: fullText,
                wakeWord: appState.wakeWord,
                capturedViaWakeWord: capturedViaWakeWord,
                baseline: baselineTextBeforeCapture
            )
            // A capture that may be the speakers talking: nothing happens on its words. It goes on only while it is short
            // enough to be a local command.
            if !isCaptureAddressed, isCaptureHeldForMedia {
                withdrawLiveWork()
                guard cmd.split(whereSeparator: \.isWhitespace).count <= OpenMicMediaPolicy.maxLocalCommandWords, !isSteeringCapture else {
                    dropHeldCapture()
                    return
                }
                let normalized = Self.normalizeForTimerComparison(cmd)
                if !cmd.isEmpty, normalized != lastNormalizedCommand {
                    latestCommandText = cmd
                    lastNormalizedCommand = normalized
                    lastCommandChangedAt = CFAbsoluteTimeGetCurrent()
                    hasSentEndAudioFlush = false
                    resetSmartTurnPauseState(clearAudio: false)
                    resetSilenceCommitTimer(ms: Self.recommendedSilenceMs(for: cmd))
                }
                return
            }
            let mayAct = mayActOnLiveWords
            checkVoiceWhileTalking()
            if !cmd.isEmpty {
                if !Self.looksLikeThirdPersonOrHypothetical(fullText) && Self.matchesUnambiguousSleepPhrase(in: cmd) {
                    onSleepListening?()
                    beginRecognitionSession()
                    return
                }
                if isSteeringCapture && Self.isExplicitStopIntent(cmd, wakeWord: appState.wakeWord) {
                    lastEmergencyStopAt = CFAbsoluteTimeGetCurrent()
                    onEmergencyStop?()
                    beginRecognitionSession()
                    return
                }
                let normalized = Self.normalizeForTimerComparison(cmd)
                let contentActuallyChanged = (normalized != lastNormalizedCommand)
                latestCommandText = cmd

                // Promote the small open-mic pill to the active Listening orb the instant live speech
                // reads as addressed to Benson, so open-mic follow-ups feel just as snappy as wake word.
                if mayAct,
                   !isSteeringCapture,
                   !capturedViaWakeWord,
                   !capturedViaManualTrigger,
                   !requiresVerificationBeforeLiveActions,
                   appState.phase == .sleeping,
                   !JarvisOrchestrator.shared.hasRunningTask,
                   !Self.isTrivialOpenSessionNoise(cmd, wakeWord: appState.wakeWord),
                   OpenMicAddressee.shouldShowListeningOrb(cmd) {
                    appState.phase = .listening
                    StatusPillController.shared.syncNow(appState: appState)
                }

                if contentActuallyChanged {
                    lastNormalizedCommand = normalized
                    lastCommandChangedAt = CFAbsoluteTimeGetCurrent()
                    // Only clear VAD flush & speculative draft on non-final partials so a flushed `isFinal`
                    // result commits immediately instead of resetting the silence timer!
                    if !isFinal {
                        resetSmartTurnPauseState(clearAudio: false)
                        if hasSentEndAudioFlush {
                            hasSentEndAudioFlush = false
                        }
                        // The final pass stays: it is judged by the audio (`takeFinalPassForCommit`), and the live
                        // transcript often catches up on its last word during the pause.
                        // So does the draft while that pass is out: its words decide, not the ones of the smaller model.
                        if hasFiredSpeculativeDraft,
                           Self.lateWordsDropDraft(finalPassOut: finalPass != nil, draftsOnLiveWordsOnly: shouldUseSpeculativeDraft()) {
                            hasFiredSpeculativeDraft = false
                            onSpeculativeDraftCancelled?()
                        }
                    }
                }

                // On macOS 26 SpeechAnalyzer, intermediate clauses can emit `isFinal == true` mid-sentence;
                // only treat `isFinal` as end-of-utterance when our VAD flush is STILL armed (no new non-final words arrived).
                let effectiveFinal = isFinal && (!usingModernAnalyzer || hasSentEndAudioFlush)

                // Option 1: Skydive-style live streaming dictation ("type in the chat what's up guys" types AS you speak!)
                if mayAct && !isSteeringCapture && !liveDictationDeclined && !requiresVerificationBeforeLiveActions {
                    processLiveDictationPartial(cmd, isFinal: effectiveFinal)
                }

                // Instant 0ms live-partial scrolling ("scroll down ... more ... more ... up") — fires AS you speak!
                // Once the final pass has heard a scroll, late words from the small model add nothing to it.
                let isScrollByFinalPass = finalPass?.text.map {
                    Self.parseLiveScroll(from: $0, lastDirection: scrollFlowAtCapture.direction, inScrollFlow: scrollFlowAtCapture.isOn) != nil
                } ?? false
                // During a task only when that is all that was said: anything more is about the task.
                if mayAct && (!isSteeringCapture || isOnlyScrolling(cmd)) && !isLiveDictating && !requiresVerificationBeforeLiveActions && !isScrollByFinalPass {
                    processLiveScrollPartial(cmd, fullText: fullText)
                }

                // Skydive-style mid-speech pre-launch for apps/websites (only when multi-word continuation is confident)
                if mayAct && !isSteeringCapture && !isLiveDictating && !isLiveScrollingPure && !hasFiredSpeculativeTarget,
                   !requiresVerificationBeforeLiveActions,
                   Self.isEarlybirdConfidentForSpeculativePreOpen(latestEarlybirdUpdate),
                   !isSomebodyElseTalking, let target = Self.targetToPreOpen(in: cmd) {
                    hasFiredSpeculativeTarget = true
                    onSpeculativeTarget?(target)
                }
                if mayAct && !isSteeringCapture && !isLiveDictating && !isLiveScrollingPure { getReadyEarly(for: cmd) }

                // Reset fallback silence timer ONLY on non-final word changes (never while holding Push-to-Talk!)
                if contentActuallyChanged && !effectiveFinal && !capturedViaPushToTalk {
                    resetSilenceCommitTimer(ms: fallbackWaitMs(for: cmd))
                }
            }
            let commitFinal = isFinal && (!usingModernAnalyzer || hasSentEndAudioFlush) && !capturedViaPushToTalk
            if commitFinal && !latestCommandText.isEmpty {
                commitCommand()
            }
            return
        }

        // 4. Wake-word detection (the wake word opens an Active Open Session so it need not be repeated).
        // While dormant, only direct address wakes Benson ("Benson, open ...", "hey Benson"). A mention
        // ("the Benson team", "I told Benson", "Detective Benson") never does.
        let wakeDecision: DormantWakeDecision
        if appState.isSessionAwake {
            // Where the open mic takes in no speech (Benson talks, or still works out the last command), the name anywhere in
            // it gets its attention. Otherwise what was said before the name is part of the sentence.
            let isTakingSpeech = !isCommittingCommand && cloudRefineTask == nil && appState.phase != .confirming
                && !DarianTTSPlayer.shared.isSpeaking
            let addressed = isTakingSpeech || isHeldForMedia
                ? Self.openMicAddress(in: fullText, wakeWord: appState.wakeWord, isHeldForMedia: isHeldForMedia)
                : Self.extractAfterWakeWord(in: fullText, wakeWord: appState.wakeWord, requireDirectAddress: true)
            wakeDecision = addressed.map { DormantWakeDecision.direct(command: $0) } ?? .none
        } else {
            wakeDecision = Self.classifyDormantWake(in: fullText, wakeWord: appState.wakeWord)
        }
        if wakeDecision == .ambiguousBare {
            // "a benson" and nothing more: wake only if no further words arrive.
            if !Self.looksLikeThirdPersonOrHypothetical(fullText) {
                scheduleBareWakeIfQuiet(transcript: fullText)
            }
            return
        }
        cancelPendingBareWake()
        if case .direct(let afterWake) = wakeDecision {
            if Self.looksLikeThirdPersonOrHypothetical(fullText), !JarvisShortcutStore.isOrder(afterWake, wakeWord: appState.wakeWord) {
                if !appState.isSessionAwake {
                    // Stay dormant — ignore third-person/hypothetical talk mentioning the wake word!
                    lastProcessedTranscriptLength = lower.count
                    return
                }
                // When already awake, fall through to open-session capture with the full context intact
            } else {
                // Only treat as steering when Orchestrator actually has a running task (NOT during pending cloud/Parakeet STT refine!)
                let isMidTask = JarvisOrchestrator.shared.hasRunningTask
                if !Self.looksLikeThirdPersonOrHypothetical(fullText) && Self.isDirectSleepCommand(afterWake, wakeWord: appState.wakeWord) {
                    onSleepListening?()
                    beginRecognitionSession()
                    return
                }
                if isMidTask && Self.isExplicitStopIntent(afterWake, wakeWord: appState.wakeWord) {
                    lastEmergencyStopAt = CFAbsoluteTimeGetCurrent()
                    onEmergencyStop?()
                    beginRecognitionSession()
                    return
                }
                let wasAsleep = !appState.isSessionAwake
                appState.isSessionAwake = true
                openMicUsed()
                activateCommandCapture(
                    initialCommand: afterWake,
                    asSteering: isMidTask,
                    viaWakeWord: true,
                    manualTrigger: false,
                    baseline: fullText,
                    wokeBenson: wasAsleep
                )
                return
            }
        }

        // 5. Skydive-style Open Session:
        //    - When idle: captures follow-up commands naturally without repeating the wake word
        //    - When actively working: captures live mid-task clarifications/corrections as steering
        //      WITHOUT cancelling the running job or requiring you to repeat the wake word!
        let cleanOpenTail = tailText.trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters))
        let allowShortScrollCue = isInScrollFlow && cleanOpenTail == "up"
        // "no" and "ok" are two letters: accepted only as answers to a question Benson is showing.
        let allowShortAnswer = ShortAnswerWindow.isOpenNow && ShortAnswerWindow.isShortAnswer(cleanOpenTail)
        if appState.isSessionAwake,
           !isCommittingCommand,
           cloudRefineTask == nil,
           appState.phase != .confirming,
           !DarianTTSPlayer.shared.isSpeaking,
           !tailText.isEmpty {
            if isHeldForMedia {
                considerHeldSpeech(fullText)
                return
            }
            // Words the speakers said earlier in this transcript are not part of the command.
            let (before, spoken) = transcriptHasHeldWords ? splitAtUtterance(fullText) : ("", fullText)
            guard !spoken.isEmpty else { return }
            // An error is over once it is shown: "try again" is a new command.
            if appState.phase == .sleeping || appState.phase == .error, !JarvisOrchestrator.shared.hasRunningTask {
                if tailText.count >= 3 || allowShortScrollCue || allowShortAnswer {
                    activateCommandCapture(
                        initialCommand: spoken,
                        asSteering: false,
                        viaWakeWord: false,
                        baseline: before
                    )
                }
            } else if JarvisOrchestrator.shared.hasRunningTask,
                      (cleanOpenTail.count >= 4 && !Self.isTrivialOpenSessionNoise(cleanOpenTail, wakeWord: appState.wakeWord))
                        // "No", "yes", "the other one": short, but a correction while Benson is holding for it.
                        || (JarvisOrchestrator.shared.isVoiceHoldActive
                            && VoiceHoldPolicy.isShortCorrection(cleanOpenTail, wakeWord: appState.wakeWord)) {
                activateCommandCapture(
                    initialCommand: spoken,
                    asSteering: true,
                    viaWakeWord: false,
                    baseline: before
                )
            }
        }
    }

    /// Fires smooth scroll pulses IMMEDIATELY on live partials (0 ms silence wait!) as the user says
    /// "scroll down", "more", "and more", "up", "a bit more", etc., keeping a 10-second Scroll Flow window.
    private func processLiveScrollPartial(_ cmd: String, fullText: String) {
        guard !Self.looksLikeThirdPersonOrHypothetical(fullText) else {
            isLiveScrollingPure = false
            return
        }
        guard let parsed = Self.parseLiveScroll(
            from: cmd,
            lastDirection: lastLiveScrollDirection,
            inScrollFlow: isInScrollFlow
        ) else {
            isLiveScrollingPure = false
            return
        }

        isLiveScrollingPure = parsed.isPureScroll
        guard parsed.steps.count > liveScrolledStepCount else { return }

        for step in parsed.steps[liveScrolledStepCount...] { liveScroll(step) }
        liveScrolledStepCount = parsed.steps.count
        if AppState.shared.isSessionAwake { openMicUsed() }
    }

    private func isOnlyScrolling(_ cmd: String) -> Bool {
        let isScroll = Self.parseLiveScroll(from: cmd, lastDirection: lastLiveScrollDirection, inScrollFlow: isInScrollFlow)?.isPureScroll == true
        if !isScroll { isLiveScrollingPure = false }
        return isScroll
    }

    /// Something scrolled on request, by whichever way: "more" and "a bit further" go on from there.
    func noteScrolled(_ direction: LiveScrollDirection) {
        lastLiveScrollDirection = direction
        lastLiveScrollAt = CFAbsoluteTimeGetCurrent()
    }

    private func liveScroll(_ step: LiveScrollStep) {
        noteScrolled(step.direction)
        onLiveScroll?(step)
    }

    /// The live words were scrolling and nothing else, and it has been done. The final pass may still be running: a
    /// scroll only it heard is made up for, and something else it heard behind them is carried out.
    private func finishLiveScroll(_ said: String, with pass: Task<LocalCommandPass, Never>?, openSession: Bool, isMidTask: Bool) {
        let scrolled = committedLiveScroll
        committedLiveScroll.done = 0
        if isMidTask { JarvisOrchestrator.shared.scrolledWhileWorking() }
        guard let pass else { return }
        Task { @MainActor [weak self] in
            let heard = await pass.value
            guard let self, heard.status == .text else { return }
            let left = LiveScrollRemainder.of(heard.text, done: scrolled.done, lastDirection: scrolled.direction, inScrollFlow: scrolled.isOn)
            let isScroll = Self.parseLiveScroll(from: heard.text, lastDirection: scrolled.direction, inScrollFlow: scrolled.isOn) != nil
            // "Scroll out" for "scroll up" is the same scroll, heard worse. Several words more are something else.
            let isMore = heard.text.split(separator: " ").count > said.split(separator: " ").count + 1
            guard left.command != nil, isScroll || isMore else {
                for step in left.scrolls { self.liveScroll(step) }
                return
            }
            guard !self.isCommandActive else { return }
            self.committedLiveScroll = scrolled
            AppState.shared.appendLog("STT (after live scrolling): \(heard.text)")
            if isMidTask, JarvisOrchestrator.shared.hasRunningTask {
                self.deliverSteeringNote(heard.text, fromOpenSession: openSession)
            } else {
                self.dispatchFinalText(heard.text, openSession: openSession, pttMode: nil)
            }
        }
    }

    /// Computes the newly ready suffix words for live dictation using common-word-prefix alignment
    /// (with trailing-word anchor fallback), preventing dropped or duplicated words when STT rewrites
    /// contractions mid-sentence (e.g. `"I am going"` -> `"I'm going to"`).
    public nonisolated static func liveDictationSuffixWords(
        committed: [String],
        updated: [String],
        commitLimit: Int
    ) -> (newWords: [String], nextCommitted: [String]) {
        let clampedLimit = min(max(0, commitLimit), updated.count)
        let target = Array(updated.prefix(clampedLimit))
        guard !target.isEmpty else { return ([], committed) }
        guard !committed.isEmpty else { return (target, target) }

        func norm(_ w: String) -> String {
            w.lowercased().filter { $0.isLetter || $0.isNumber || $0 == "'" }
        }

        let normCommitted = committed.map(norm)
        let normTarget = target.map(norm)

        // 1. Exact common-word prefix match
        var prefixLen = 0
        let minLen = min(normCommitted.count, normTarget.count)
        while prefixLen < minLen && normCommitted[prefixLen] == normTarget[prefixLen] {
            prefixLen += 1
        }
        if prefixLen == normCommitted.count {
            let newWords = Array(target[prefixLen...])
            return (newWords, target)
        }

        // 2. Contraction / expansion rewrite: anchor on last 2 committed words (or last 1 word) inside `target`
        let searchMin = max(0, normCommitted.count - 4)
        if normCommitted.count >= 2 {
            let a1 = normCommitted[normCommitted.count - 2]
            let a2 = normCommitted[normCommitted.count - 1]
            if normTarget.count >= 2 {
                var bestEnd: Int?
                var bestDist = Int.max
                for i in searchMin..<(normTarget.count - 1) {
                    if normTarget[i] == a1 && normTarget[i + 1] == a2 {
                        let endIdx = i + 2
                        let dist = abs(endIdx - normCommitted.count)
                        if dist < bestDist {
                            bestDist = dist
                            bestEnd = endIdx
                        }
                    }
                }
                if let endIdx = bestEnd {
                    let newWords = Array(target[endIdx...])
                    return (newWords, newWords.isEmpty ? committed : target)
                }
            }
        }
        if let lastWord = normCommitted.last, !lastWord.isEmpty {
            let singleSearchMin = max(0, normCommitted.count - 3)
            var bestEnd: Int?
            var bestDist = Int.max
            for i in singleSearchMin..<normTarget.count where normTarget[i] == lastWord {
                let endIdx = i + 1
                let dist = abs(endIdx - normCommitted.count)
                if dist < bestDist {
                    bestDist = dist
                    bestEnd = endIdx
                }
            }
            if let endIdx = bestEnd {
                let newWords = Array(target[endIdx...])
                return (newWords, newWords.isEmpty ? committed : target)
            }
        }

        // 3. Fallback: emit only words strictly past `committed.count`
        guard target.count > committed.count else { return ([], committed) }
        let newWords = Array(target[committed.count...])
        return (newWords, target)
    }

    /// Streams newly finalized words directly to `onLiveDictationDelta` while holding back the
    /// currently-mutating final partial word (flushed cleanly on `isFinal` / EOS) to avoid typos.
    private func processLiveDictationPartial(_ cmd: String, isFinal: Bool) {
        guard let match = Self.parseLiveDictation(from: cmd) else { return }

        // Require explicit wake-word, manual trigger, OR an explicit target box ("type in the chat ...")
        // so casual open-mic chatter ("type of thing") never starts typing randomly!
        guard capturedViaWakeWord || capturedViaManualTrigger || match.targetBox != nil else { return }
        let words = match.body.split(whereSeparator: { $0.isWhitespace }).map(String.init)
        guard !words.isEmpty else { return }

        if !isLiveDictating {
            // Wait for at least 2 words (or final) before committing to live dictation stream
            guard words.count >= 2 || isFinal else { return }
            let accepted = onLiveDictationStart?(match.targetBox) ?? false
            if !accepted {
                liveDictationDeclined = true
                return
            }
            isLiveDictating = true
            liveDictatedWords = []
            liveDictationPrefixTyped = false
            AppState.shared.phase = .acting
            StatusPillController.shared.syncNow(appState: AppState.shared)
        }

        // Hold back the final word while still mid-speech so revisions never corrupt text —
        // UNLESS Earlybird-29M already locked the final word with >= 92% probability (−90 ms live typing!).
        let earlybirdFinalConfident: Bool
        if usingEarlybird, let lastW = latestEarlybirdUpdate?.words.last {
            earlybirdFinalConfident = (lastW.confidence >= 0.96 && lastW.text.count >= 3)
        } else {
            earlybirdFinalConfident = false
        }
        let commitLimit = (isFinal || earlybirdFinalConfident) ? words.count : max(0, words.count - 1)
        let diff = Self.liveDictationSuffixWords(committed: liveDictatedWords, updated: words, commitLimit: commitLimit)
        guard !diff.newWords.isEmpty else { return }

        let chunk = (liveDictationPrefixTyped ? " " : "") + diff.newWords.joined(separator: " ")
        liveDictatedWords = diff.nextCommitted
        liveDictationPrefixTyped = true
        onLiveDictationDelta?(chunk)
    }

    private func activateCommandCapture(
        initialCommand: String,
        asSteering: Bool,
        viaWakeWord: Bool,
        manualTrigger: Bool = false,
        baseline: String,
        wokeBenson: Bool = false,
        wasListening: Bool = false
    ) {
        let capturedAt = ProcessInfo.processInfo.systemUptime
        captureSpeechStart = lastVoiceOnsetUptime ?? capturedAt
        // In a noisy room the voice detector may never have closed, and its last onset is older than these words.
        captureWordsBegan = capturedAt - captureSpeechStart <= 2 ? captureSpeechStart : capturedAt
        isCommandActive = true
        callsAlone = 0
        // Never let passive open-session capture cancel an in-flight Parakeet/OpenAI/Earlybird refinement!
        if viaWakeWord || manualTrigger || asSteering {
            cloudRefineTask?.cancel()
            cloudRefineTask = nil
            activeCloudRefineID = UUID()
            isCommittingCommand = false
        }
        isSteeringCapture = asSteering
        capturedViaWakeWord = viaWakeWord
        capturedViaManualTrigger = manualTrigger
        liveVoice.newCapture()
        wakeWordNeedsProof = viaWakeWord && isSpeechHeldForMedia()
        if wakeWordNeedsProof { AppState.shared.appendLog("Voice: something is playing, so nothing starts early until the name was heard for certain") }
        wakeHeardCursor = requestBox.currentWriteCursor()
        lastAcousticSilenceMs = 0
        invalidateFinalPass()
        utteranceWakeCut = nil
        // Speech that began within moments of the last commit, before its task did anything irreversible, may be
        // the rest of that command ("Reply to Mohammed and say thanks, [pause] that works for me"). Benson's name does not
        // change that: it can be part of the sentence ("you didn't mention [pause] Benson wrote this"), and a second command
        // is done along with the first. A hotkey or push-to-talk starts something new instead.
        captureContinuesLastCommand = !manualTrigger
            && speechContinuesLastCommand(onsetUptime: lastVoiceOnsetUptime ?? ProcessInfo.processInfo.systemUptime)
        let goesOnFrom = captureContinuesLastCommand ? whereUserGoesOn() : nil
        captureIsTheRest = captureContinuesLastCommand && lastCommittedCommand?.fromOpenSession == false
            && (goesOnFrom != nil || !isSpeechHeldForMedia())
        continuesFrom = goesOnFrom ?? requestBox.speechOnsetCursor()
        isSomebodyElse = false
        cancelPendingBareWake()
        hasFiredSpeculativeTarget = false
        hasFiredSpeculativeDraft = false
        hasFiredPerceptionWarmup = false
        hasSentEndAudioFlush = false
        resetSmartTurnPauseState(clearAudio: false)
        isLiveDictating = false
        liveDictationDeclined = false
        liveDictatedWords = []
        liveDictationPrefixTyped = false
        liveScrolledStepCount = 0
        isLiveScrollingPure = false
        scrollFlowAtCapture = (lastLiveScrollDirection, isInScrollFlow)
        baselineTextBeforeCapture = baseline
        transcriptWithName = viaWakeWord ? baseline : ""
        captureWokeBenson = wokeBenson
        latestCommandText = initialCommand.trimmingCharacters(in: .whitespacesAndNewlines)
        lastNormalizedCommand = Self.normalizeForTimerComparison(latestCommandText)
        lastCommandChangedAt = CFAbsoluteTimeGetCurrent()

        // Scale audio ring-buffer pre-roll by how many words SpeechAnalyzer already accumulated so Parakeet/OpenAI
        // NEVER clip off the beginning of a sentence ("Open YouTube and find the best video..." -> "on the iPhone 18")!
        let initialWordCount = latestCommandText.split(whereSeparator: { $0.isWhitespace }).count
        let preRoll: Double = initialWordCount == 0
            ? 1.5
            : min(10.0, max(2.2, Double(initialWordCount) * 0.45 + 1.8))
        // While something plays (or has just been talking), the audio before the user's own words is not theirs.
        let isPlaying = MediaPlaybackMonitor.shared.isPlaying || transcriptHasHeldWords
        requestBox.markCommandStart(
            preRollSeconds: preRoll,
            reaching: !isPlaying || manualTrigger ? .speechOrPreRoll : (viaWakeWord ? .preRollOnly : .speechOnly)
        )
        let mayAct = mayActOnLiveWords
        syncDormantWakeBias()

        // Zero-cost TLS 1.3 pre-warming / Parakeet ANE warm-load the instant the user starts talking!
        if mayAct {
            onSpeechOnset?()
            startLivePreview()
        }

        checkVoiceWhileTalking()
        if mayAct, !asSteering, !latestCommandText.isEmpty {
            if !requiresVerificationBeforeLiveActions { processLiveDictationPartial(latestCommandText, isFinal: false) }
            if !isLiveDictating && !requiresVerificationBeforeLiveActions {
                processLiveScrollPartial(latestCommandText, fullText: baseline.isEmpty ? latestCommandText : baseline)
            }
            if !isLiveDictating && !isLiveScrollingPure, !requiresVerificationBeforeLiveActions,
               Self.isEarlybirdConfidentForSpeculativePreOpen(latestEarlybirdUpdate),
               !isSomebodyElseTalking, let target = Self.targetToPreOpen(in: latestCommandText) {
                hasFiredSpeculativeTarget = true
                onSpeculativeTarget?(target)
            }
            if !isLiveDictating && !isLiveScrollingPure { getReadyEarly(for: latestCommandText) }
        }

        // Only play wake chime when explicitly awakened and waiting for a command ("Jarvis" alone or manual trigger)
        if initialCommand.isEmpty && (viaWakeWord || manualTrigger) && !wasListening {
            SoundCuePlayer.shared.play(.wake)
        }

        // Show the status orb INSTANTLY (0ms delay) on explicit wake or manual trigger, and on
        // open-session partials that already read as addressed to Benson, while keeping side chatter silent.
        if !asSteering {
            if viaWakeWord || manualTrigger {
                if viaWakeWord { AppState.shared.dismissReplyOnceRead() }
                AppState.shared.phase = .listening
                StatusPillController.shared.syncNow(appState: AppState.shared)
            } else if mayAct,
                      !latestCommandText.isEmpty,
                      !requiresVerificationBeforeLiveActions,
                      AppState.shared.phase == .sleeping,
                      !JarvisOrchestrator.shared.hasRunningTask,
                      !Self.isTrivialOpenSessionNoise(latestCommandText, wakeWord: AppState.shared.wakeWord),
                      OpenMicAddressee.shouldShowListeningOrb(latestCommandText) {
                AppState.shared.phase = .listening
                StatusPillController.shared.syncNow(appState: AppState.shared)
            }
        }

        let waitMs: UInt64 = latestCommandText.isEmpty
            ? UInt64(max(500, VoiceLexicon.active.endpoint.emptyWakeListenMs))
            : fallbackWaitMs(for: latestCommandText)
        resetSilenceCommitTimer(ms: waitMs)
    }

    /// How often in a row the call was all that could be made out.
    private var callsAlone = 0
    private static let mostCallsAlone = 3

    /// Somebody called Benson, by name or with a key, and the last pass could make out no more than an "um" behind it: the live
    /// words had taken the name for something else ("Vincent"), or the first word was too quiet ("Benson, so"). A noise after such
    /// a call does not end the listening either, except over something that plays.
    private func hasOnlyCalled(_ local: LocalCommandPass, _ final: FinalCommandTranscript, byKey: Bool) -> Bool {
        guard CommandTranscriber.isOnlyHesitation(final.text) else { return false }
        return callsAlone == 0 ? local.isNameAlone || byKey : callsAlone < Self.mostCallsAlone && !isSpeechHeldForMedia()
    }

    /// What was called listens: the next words are for it, as when the name is said alone.
    /// `wasListening`: it showed that already.
    private func listenAfterCall(byKey: Bool, wasListening: Bool, asSteering: Bool) {
        AppState.shared.appendLog(wasListening ? "No words after the call yet: still listening" : "Called by name: listening")
        let said = saidMeanwhile, before = callsAlone
        saidMeanwhile = nil
        if !asSteering { StageTimingRecorder.shared.discardActiveTurn() }
        activateCommandCapture(initialCommand: "", asSteering: asSteering, viaWakeWord: !byKey, manualTrigger: byKey, baseline: "", wasListening: wasListening)
        callsAlone = before + 1
        // That pass has heard the name for certain, and it is not in what follows.
        wakeWordNeedsProof = false
        // The user may have gone on by now.
        if let said, said.wereSaidAfterCommand(heardSpeechSince: requestBox.heardSpeechSinceCommit(), generationNow: EarlybirdLocalSTT.shared.currentGeneration) {
            handleEarlybirdUpdate(said.update)
        }
    }

    private func resetSilenceCommitTimer(ms: UInt64) {
        silenceTimer?.cancel()
        let gen = sessionGeneration
        silenceTimer = Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: ms * 1_000_000)
            guard !Task.isCancelled, let self, self.isCommandActive, self.sessionGeneration == gen else { return }
            if let more = self.fallbackExtensionMs() {
                self.resetSilenceCommitTimer(ms: UInt64(more))
                return
            }
            if !self.latestCommandText.isEmpty {
                AppState.shared.appendLog("Taken as finished: no new word for \(Int((CFAbsoluteTimeGetCurrent() - self.lastCommandChangedAt) * 1000)) ms, last sound \(self.requestBox.commandSpeech().silenceMs) ms ago")
            }
            self.commitCommand()
        }
    }

    /// Whether the fallback timer should stand back because the pause is being heard, or the speaker went on.
    private func fallbackExtensionMs() -> Int? {
        guard !latestCommandText.isEmpty, !hasSentEndAudioFlush, !capturedViaPushToTalk, lastCommandChangedAt > 0 else { return nil }
        let now = CFAbsoluteTimeGetCurrent()
        func ms(since t: CFAbsoluteTime) -> Int { Int((now - t) * 1000) }
        return VoiceEndpointPolicy.fallbackExtensionMs(
            pauseMs: lastAcousticSilenceMs,
            msSincePauseHeard: ms(since: lastSilenceTickAt),
            targetMs: pauseTargetMs,
            msSinceResumed: speechResumedAt >= lastCommandChangedAt ? ms(since: speechResumedAt) : nil,
            msSinceText: ms(since: max(lastCommandChangedAt, liveWordsChangedAt)),
            // The voice in a song or a video never stops. Where it is quiet enough, it is a pause.
            msSinceVoice: isCaptureHeldForMedia || (MediaPlaybackMonitor.shared.isPlaying && !isRestOfCommand) ? nil : requestBox.msSinceVoiceInFront(),
            fallbackMs: Int(fallbackWaitMs(for: latestCommandText))
        )
    }

    private func dispatchFinalText(
        _ text: String,
        openSession: Bool,
        pttMode: PushToTalkMode?,
        sttBackend: String = "live",
        screenEntities: [String] = []
    ) {
        // Both belong to these words only, whether or not they reach a model.
        defer { (lastCommittedAddress, lastHeardSounds) = (nil, []) }
        clearWordsOfFinishedCommand()
        let pending = pendingCommitWindow
        pendingCommitWindow = nil
        if pttMode == .smartDictation {
            StageTimingRecorder.shared.discardActiveTurn()
            let cleaned = SmartDictationCleaner.clean(text)
            if !JarvisOrchestrator.shared.hasRunningTask {
                AppState.shared.phase = .sleeping
                AppState.shared.liveStatusText = ""
            }
            guard !cleaned.isEmpty else { return }
            AppState.shared.appendLog("STT (Smart Dictation): \(cleaned)")
            self.onSmartDictationReady?(cleaned)
            return
        }
        // What the page already did while the words came in is not done again.
        let scrolled = committedLiveScroll
        committedLiveScroll.done = 0
        let left = LiveScrollRemainder.of(text, done: scrolled.done, lastDirection: scrolled.direction, inScrollFlow: scrolled.isOn)
        if scrolled.done > 0 {
            for step in left.scrolls { liveScroll(step) }
            guard let command = left.command else {
                AppState.shared.appendLog("Live scrolled ($0): \(text)")
                StageTimingRecorder.shared.discardActiveTurn()
                resetPhaseToSleepingIfIdle()
                return
            }
            if command != text { AppState.shared.appendLog("Scrolled while listening, left to do: \(command)") }
        }
        // "Open <name>" is compared with everything that exists, so only what was corrected before is put right in it.
        let isOpening = Tier0Phrases.namedTarget(fromCommand: left.command ?? text) != nil
        let text = OwnWords.shared.corrected(left.command ?? text, exactly: isOpening)
        // Pillar 5.3: Fast (<2 ms) deterministic post-ASR screen-entity snapping (works for Earlybird AND Parakeet v2/v3!)
        // "Open <name>" keeps the words as heard: `NameMatcher` compares them with everything that exists.
        let effectiveText: String
        if !screenEntities.isEmpty, Tier0Phrases.namedTarget(fromCommand: text) == nil {
            let snapped = ScreenEntitySnapper.snap(text, entities: screenEntities)
            if snapped.didSnap {
                let desc = snapped.replacements.map { "\"\($0.from)\" -> \"\($0.to)\"" }.joined(separator: ", ")
                AppState.shared.appendLog("ASR entity snap: \(desc)")
            }
            effectiveText = snapped.text
        } else {
            effectiveText = text
        }
        // Local "was that meant for me" check: open-mic speech that never used the wake word and
        // reads as conversation with someone else is dropped here, with no cloud key involved.
        // In Live that is decided for everything that is said (`LiveDecision`), and nothing is done about talk.
        if openSession, !LiveDesk.shared.isOn,
           Self.shouldDropOpenMicCommand(effectiveText, filterEnabled: AppState.shared.useLocalAddresseeFilter, exchangeGoesOn: isExchangeGoingOn) {
            openMicHeardSideTalk()
            AppState.shared.appendLog("Open mic: ignored side conversation (say \"\(AppState.shared.wakeWord)\" to address Benson)")
            StageTimingRecorder.shared.discardActiveTurn()
            resetPhaseToSleepingIfIdle()
            return
        }
        StageTimingRecorder.shared.mark(
            .sttDone,
            backend: sttBackend,
            wordCount: effectiveText.split(whereSeparator: { $0.isWhitespace }).count
        )
        StageTimingRecorder.shared.mark(.dispatch)
        AppState.shared.noteHeardCommand(effectiveText)
        OwnWords.shared.heard(effectiveText)
        ShortAnswerWindow.close()
        if openSession { openMicUsed() } else { openMicStillInUse() }
        lastOwnWords = (effectiveText, lastCommitUptime)
        lastExchangeAt = lastCommitUptime
        othersHeard = nil
        let taskBefore = JarvisOrchestrator.shared.runningTaskID
        JarvisOrchestrator.shared.noteScrolledWhileSpeaking(left.alreadyScrolled, stillMoving: scrolled.done > 0)
        JarvisOrchestrator.shared.withLastWord(at: pending == nil ? nil : lastWordUptime()) {
            self.onCommandReady?(effectiveText, openSession)
        }
        JarvisOrchestrator.shared.noteScrolledWhileSpeaking(0, stillMoving: false)
        // Nothing is being done about it: a lone "yeah" that the live words had taken for more, or something that was over at
        // once. "Thinking" would stay up for good otherwise, and nothing said without the name would be heard.
        if !JarvisOrchestrator.shared.hasRunningTask { resetPhaseToSleepingIfIdle() }
        // A command that was taken: this is how loud the user is, and this is their voice.
        if let pending, pending.loudness > -100, JarvisOrchestrator.shared.runningTaskID != nil {
            if pending.viaWakeWord { userLoudness = [] }
            userLoudness = userLoudness.suffix(4) + [pending.loudness]
            if let voice = pending.voice {
                Task { @MainActor [weak self] in self?.caller.took(await voice.value, called: pending.viaWakeWord) }
            }
        }
        // The command started a task: speech that resumes right after it may still join it.
        if let pending, let taskID = JarvisOrchestrator.shared.runningTaskID, taskID != taskBefore {
            lastCommittedCommand = CommittedCommand(
                text: effectiveText,
                taskID: taskID,
                committedUptime: lastCommitUptime,
                said: [pending.said],
                viaWakeWord: pending.viaWakeWord,
                fromOpenSession: pending.fromOpenSession,
                address: pending.address,
                liveScrolls: scrolled.done,
                loudness: pending.loudness,
                played: pending.played
            )
        } else if pending != nil {
            lastCommittedCommand = nil
        }
    }

    /// Pure decision for the open-mic command filter (answers to Benson's own question always pass).
    nonisolated static func shouldDropOpenMicCommand(
        _ text: String,
        filterEnabled: Bool,
        answerWindowOpen: Bool = ShortAnswerWindow.isOpenNow,
        exchangeGoesOn: Bool = false
    ) -> Bool {
        guard filterEnabled, !exchangeGoesOn else { return false }
        if answerWindowOpen && ShortAnswerWindow.isShortAnswer(text) { return false }
        return OpenMicAddressee.assess(text) == .sideChatter
    }

    /// Mid-task steering from the open mic must read as addressed to Benson, because a stray
    /// sentence from someone else would otherwise halt the running job.
    private func deliverSteeringNote(
        _ said: String, fromOpenSession: Bool, screenEntities: [String] = [], speech: Speech? = nil
    ) {
        defer { lastCommittedAddress = nil }
        clearWordsOfFinishedCommand()
        // What the page already did while the words came in is not done again.
        let scrolled = committedLiveScroll
        committedLiveScroll.done = 0
        let left = LiveScrollRemainder.of(said, done: scrolled.done, lastDirection: scrolled.direction, inScrollFlow: scrolled.isOn)
        for step in left.scrolls { liveScroll(step) }
        guard var note = left.command else {
            AppState.shared.appendLog("Live scrolled ($0): \(said)")
            JarvisOrchestrator.shared.scrolledWhileWorking()
            openMicStillInUse()
            return
        }
        if left.alreadyScrolled > 0 { note += " (the scrolling in this is done)" }
        let effectiveNote: String = {
            let note = OwnWords.shared.corrected(note)
            OwnWords.shared.heard(note)
            guard !screenEntities.isEmpty else { return note }
            let snapped = ScreenEntitySnapper.snap(note, entities: screenEntities)
            if snapped.didSnap {
                let desc = snapped.replacements.map { "\"\($0.from)\" -> \"\($0.to)\"" }.joined(separator: ", ")
                AppState.shared.appendLog("ASR steer entity snap: \(desc)")
            }
            return snapped.text
        }()
        // Counted from when the words began: a long sentence must not be too late because it took long to say.
        let now = ProcessInfo.processInfo.systemUptime
        let speech = speech ?? Speech(began: now, committedAt: now, isTheCaller: false)
        // In Live that is decided for everything that is said (`LiveDecision`).
        if LiveDesk.shared.isOn { return takeSteeringNote(effectiveNote, fromOpenSession: fromOpenSession, committedAt: speech.committedAt) }
        let sinceOwnCommand = lastOwnWords.map { max(0, speech.began - $0.committedAt) }
        let readsLikeOne = !fromOpenSession || !AppState.shared.useLocalAddresseeFilter
            || (sinceOwnCommand.map { Self.isTheRest(gap: $0, isTheCaller: speech.isTheCaller) } ?? false)
            // Once somebody else has spoken in between, what follows is no longer the rest of the user's sentence.
            || OpenMicAddressee.allowsSteering(effectiveNote, secondsSinceOwnCommand: othersHeard == nil ? sinceOwnCommand : nil)
        // "You're going too high", said while Benson works on what the same person asked: the words alone don't tell who is
        // meant, so a small model is asked. Without one they decide, unless Voice ID knows the voice.
        let isCertain = speech.isVoiceCertain
        let settle: @MainActor (Bool?) -> Void = { [weak self] isMeant in
            guard WhoseWords.isNoteTaken(isMeant: isMeant, isVoiceCertain: isCertain) else { self?.leaveSteeringNote(); return }
            self?.takeSteeringNote(effectiveNote, fromOpenSession: true, committedAt: speech.committedAt, isMaybeForOthers: isMeant == nil)
        }
        switch WhoseWords.noteWithoutName(readsLikeOne: readsLikeOne, isVoiceCertain: isCertain, isExchangeGoingOn: lastExchangeAt != nil) {
        case .take: takeSteeringNote(effectiveNote, fromOpenSession: fromOpenSession, committedAt: speech.committedAt)
        case .ask: if !JarvisOrchestrator.shared.askWhetherMeant(effectiveNote, then: settle) { settle(nil) }
        case .leave: leaveSteeringNote()
        }
    }

    private func takeSteeringNote(_ note: String, fromOpenSession: Bool, committedAt: Double, isMaybeForOthers: Bool = false) {
        if fromOpenSession { openMicUsed() } else { openMicStillInUse() }
        lastOwnWords = (note, committedAt)
        othersHeard = nil
        AppState.shared.noteHeardCommand(note)
        onSteeringNote?(note, fromOpenSession, isMaybeForOthers)
    }

    private func leaveSteeringNote() {
        AppState.shared.appendLog("Mid-task: ignored speech not addressed to Benson (say \"\(AppState.shared.wakeWord)\" to steer)")
        openMicHeardSideTalk()
        JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson()
    }

    /// The user's last command or accepted steering note, and when its speech was committed (uptime).
    private var lastOwnWords: (text: String, committedAt: Double)? {
        didSet { if oldValue?.text != lastOwnWords?.text { ownWordsBefore = oldValue } }
    }
    private var ownWordsBefore: (text: String, committedAt: Double)?

    /// What the user asked Benson last, up to two minutes ago. `sentence` itself may be noted already.
    func ownWords(before sentence: String) -> String? {
        let now = ProcessInfo.processInfo.systemUptime, same = Self.normalizeForTimerComparison(sentence)
        return [lastOwnWords, ownWordsBefore].compactMap { $0 }.first {
            now - $0.committedAt < 120 && Self.normalizeForTimerComparison($0.text) != same
        }?.text
    }

    /// When words began and when they were committed (uptime), and whether the voice is known to be the one that called.
    private struct Speech {
        let began: Double
        let committedAt: Double
        var isTheCaller: Bool
        /// Voice ID is on and knows the voice.
        var isVoiceCertain = false
    }

    private func resetPhaseToSleepingIfIdle() {
        clearWordsOfFinishedCommand()
        StageTimingRecorder.shared.discardActiveTurn()
        if !JarvisOrchestrator.shared.hasRunningTask &&
           (AppState.shared.phase == .listening || AppState.shared.phase == .thinking) {
            AppState.shared.phase = .sleeping
            AppState.shared.liveStatusText = ""
        }
    }

    private func currentSafeFrontmostApp() -> (name: String, bundleID: String, pid: pid_t)? {
        guard let front = NSWorkspace.shared.frontmostApplication else { return nil }
        let name = front.localizedName?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        let bundleID = front.bundleIdentifier ?? ""
        guard !name.isEmpty, !PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bundleID) else {
            return nil
        }
        let state = AppState.shared
        if state.enablePrivacyShield,
           PrivacyAppPolicy.isPrivacyBlocked(appName: name, bundleID: bundleID, userExcludedApps: state.excludedAppNameSet()) {
            return nil
        }
        return (name, bundleID, front.processIdentifier)
    }

    private func currentSafeFrontmostAppName() -> String? {
        currentSafeFrontmostApp()?.name
    }

    private func currentSTTContext(wakeWord: String) -> (
        memorySnippet: String?,
        frontmostApp: String?,
        windowTitle: String?,
        extraTerms: [String],
        appleTerms: [String],
        screenEntities: [String]
    ) {
        let memory = JarvisMemoryStore.shared.loadPromptSnippet()
        let front = currentSafeFrontmostApp()
        let app = front?.name
        let state = AppState.shared
        let isPrivacyBlockedFront: Bool = {
            guard let info = front else { return true }
            let excluded = state.enablePrivacyShield ? state.excludedAppNameSet() : Set<String>()
            return PrivacyAppPolicy.isPrivacyBlocked(appName: info.name, bundleID: info.bundleID, userExcludedApps: excluded)
        }()
        let windowTitle: String? = front.flatMap { info in
            guard !isPrivacyBlockedFront else { return nil }
            let raw = AccessibilityEngine.shared.focusedWindowHint(for: info.pid)?
                .title
                .trimmingCharacters(in: .whitespacesAndNewlines)
            return (raw?.isEmpty == false) ? raw : nil
        }
        let extraTerms = ParakeetLocalSTT.extractWindowTitleTerms(from: windowTitle, maxTerms: 10)
        // Names Apple's speech recognition should expect when it transcribes a command in another language.
        let appleTerms = Self.contextualStrings(for: wakeWord) + OwnWords.shared.names.suffix(50) + extraTerms + [app].compactMap { $0 }
        // Visible control labels, the window title and memory names, for snapping a misheard name in the final
        // transcript onto what is on screen (`ScreenEntitySnapper`). The speech engines' own vocabulary is unchanged.
        let visibleAXTitles: [String] = isPrivacyBlockedFront
            ? []
            : AccessibilityEngine.shared.cachedNodes().map { $0.title }
        let screenEntities = ScreenEntitySnapper.extractEntities(
            axTitles: visibleAXTitles,
            windowTitle: windowTitle,
            tabTitles: [],
            memorySnippet: memory,
            maxEntities: 240
        )
        return (memory, app, windowTitle, extraTerms, appleTerms, screenEntities)
    }

    private func awaitSpeakerAcceptance(
        _ task: Task<VoiceCheck?, Never>?,
        finalText: String,
        wakeWord: String
    ) async -> Bool {
        guard let task else { return true }
        if Self.isExplicitStopIntent(finalText, wakeWord: wakeWord) {
            task.cancel()
            return true
        }
        let check = await task.value
        guard !Task.isCancelled else { return false }
        if let check {
            let isAllowed = check.allowsCommand(known: SpeakerVerifierController.shared.secondsSinceKnown)
            AppState.shared.appendLog(check.summary + (check.answer == .unsure && isAllowed ? ", goes on from before" : ""))
            guard isAllowed else {
                // Somebody else talking in the room needs no answer. One that may have been the user does.
                if check.mayHaveBeenTheUser { AppState.shared.showVoiceIDRejection(check.note) }
                openMicHeardSideTalk()
                return false
            }
        }
        AppState.shared.hideVoiceIDRejection()
        return true
    }

    /// Something was said and nothing comes of it: without this the log does not say why. `live`: what the engine that
    /// listens all the time made of it, when the bar showed nothing.
    private func logIgnored(_ why: String, shown: String, live: String = "") {
        let words = shown.isEmpty ? live : shown
        guard !words.isEmpty else { return }
        AppState.shared.appendLog("Ignored, \(why). \(shown.isEmpty ? "Heard live" : "The bar showed"): \(words)")
    }
    private static let nameWasNotCertain = "something plays, and the voice pack heard no name in it"

    private func commitCommand() {
        silenceTimer?.cancel()
        silenceTimer = nil
        // What is heard right after this is the command's own tail, never the start of a voice hold
        // (`VoiceHoldPolicy.commandTailMs`); the speech that made this command can no longer start one.
        lastCommitUptime = ProcessInfo.processInfo.systemUptime
        let wordsBegan = captureWordsBegan
        pendingVoiceOnset = nil
        let heldForMedia = isCaptureHeldForMedia
        resetSmartTurnPauseState(clearAudio: true)
        let address = currentAddress
        isCommandActive = false
        let isVoiceKnown = liveVoice.isKnown
        // Where others were talking before or after the user, only the user's own stretch is the command.
        let commandStart = requestBox.currentCommandStartCursor(), heardUntil = requestBox.currentWriteCursor()
        let usersPart = !SpeakerVerifierController.shared.isReadyForVerification || heardUntil <= commandStart ? nil
            : roomVoices.usersPart(from: commandStart, to: heardUntil)
            .map { RoomVoices.toPauses($0, in: commandStart..<heardUntil, audio: requestBox.snapshotAudio(within:)) }
        let steering = isSteeringCapture
        let wasLiveDictating = isLiveDictating
        let wasPureLiveScroll = isLiveScrollingPure && liveScrolledStepCount > 0
        committedLiveScroll = (liveScrolledStepCount, scrollFlowAtCapture.direction, scrollFlowAtCapture.isOn)
        let wasPTT = capturedViaPushToTalk
        let wasManual = capturedViaManualTrigger
        let activePTTMode: PushToTalkMode? = wasPTT ? pttModeAtCapture : nil
        capturedViaPushToTalk = false
        let fromOpenSession = !capturedViaWakeWord && !wasManual && !wasPTT && AppState.shared.isSessionAwake
        isCommitFromOpenMic = fromOpenSession
        isSteeringCapture = false
        let cmd = latestCommandText.trimmingCharacters(in: .whitespacesAndNewlines)
        latestCommandText = ""
        let shown = previewText.said
        // Stage timings measure from the moment speech actually ended, so the endpoint wait is included.
        let silenceAtCommitMs: Int = {
            if wasPTT { return 0 }
            if lastAcousticSilenceMs > 0 { return lastAcousticSilenceMs }
            guard lastCommandChangedAt > 0 else { return 0 }
            return min(4_000, max(0, Int((CFAbsoluteTimeGetCurrent() - lastCommandChangedAt) * 1000.0)))
        }()
        lastAcousticSilenceMs = 0
        cancelPendingBareWake()

        // Capture audio & Earlybird state BEFORE resetting the recognition session.
        let wasWakeCaptured = capturedViaWakeWord
        let needsWakeProof = wakeWordNeedsProof && wasWakeCaptured
        let wakeHeardAt = Int(wakeHeardCursor - (usersPart?.lowerBound ?? requestBox.currentCommandStartCursor()))
        let capturedBaseline = baselineTextBeforeCapture
        let usedEarlybird = usingEarlybird
        let cachedEarlybirdUpdate = latestEarlybirdUpdate
        let speakerReady = SpeakerVerifierController.shared.isReadyForVerification
        let allowEarlybirdEmptyPTT = usedEarlybird && wasPTT
        let wantsAudio = !wasLiveDictating && (!cmd.isEmpty || allowEarlybirdEmptyPTT)
        // Voice ID hears the processed audio; the speech engines the unprocessed audio of the
        // whole utterance, from its pre-roll to now.
        let pcmSnapshot = !(wantsAudio && speakerReady) ? []
            : usersPart.map(requestBox.snapshotAudio(within:)) ?? requestBox.snapshotCommandAudio()
        let windowStart = usersPart?.lowerBound ?? requestBox.currentCommandStartCursor()
        let recognitionWindow = !wantsAudio ? []
            : usersPart.map(requestBox.snapshotRecognitionAudio(within:)) ?? requestBox.snapshotRecognitionAudio()
        let stretch = usersPart ?? windowStart..<max(windowStart, requestBox.userSpokeUntil())
        if let usersPart {
            // What was heard so far has the others' words in it.
            invalidateFinalPass()
            AppState.shared.appendLog(String(format: "Voice ID: others were talking too, %.1f s are yours", Double(usersPart.count) / 16_000))
        }
        // Speech that began right after the previous command, while it may still take a continuation.
        let isPlaying = MediaPlaybackMonitor.shared.isPlaying
        var continuationOf = captureContinuesLastCommand ? lastCommittedCommand : nil
        captureContinuesLastCommand = false
        let voiceIDDecides = speakerReady && !wasPTT && !wasManual
        if !WhoseWords.mayGoOn(isVoiceIDOn: voiceIDDecides, isVoiceKnown: isVoiceKnown) { continuationOf = nil }
        let wasSomebodyElse = isSomebodyElse
        isSomebodyElse = false
        let check = coveringVoiceCheck(from: continuationOf == nil ? windowStart : continuesFrom)
        let voiceAfter = continuationOf != nil || wasSomebodyElse ? voiceSoFar.flatMap { $0.from == continuesFrom ? $0.heard : nil } : nil
        let voice = check?.heard ?? voiceAfter
        voiceAtPause = nil
        voiceSoFar = nil
        voiceOfThisCommand = check?.task
        let speech = Speech(began: wordsBegan, committedAt: lastCommitUptime, isTheCaller: voiceIDDecides ? isVoiceKnown : caller.isTheCaller(voice),
                            isVoiceCertain: voiceIDDecides && isVoiceKnown)
        let loudness = wasLiveDictating ? SpeechLoudness.nothing
            : SpeechLoudness.of(usersPart.map(requestBox.snapshotAudio(within:)) ?? requestBox.snapshotAudio(from: windowStart))
        var tooQuiet = false
        var maybeSomebodyElse: [Int16]?
        maybeOthers = nil
        // Where Voice ID is on, it judges the whole sentence (`awaitSpeakerAcceptance`). A question from Benson is answered by
        // whoever it was asked.
        if fromOpenSession, !cmd.isEmpty, !wasLiveDictating, !wasPureLiveScroll, !heldForMedia,
           AppState.shared.phase != .confirming, !voiceIDDecides {
            let said = continuationOf == nil ? loudness : SpeechLoudness.of(requestBox.snapshotAudio(from: continuesFrom))
            let name = AppState.shared.wakeWord
            let usual = WhoseWords.loudnessToCompare(continuationOf?.loudness ?? usualLoudness, for: cmd, wakeWord: name)
            let who = whoSpoke(said, usual: usual, voice: voice, began: wordsBegan)
            tooQuiet = SpeechLoudness.isLeftOut(
                who, noticed: wasSomebodyElse, hasName: address != nil,
                stops: Self.isExplicitStopIntent(cmd, wakeWord: name) || Self.isDirectSleepCommand(cmd, wakeWord: name)
            )
            let others = OthersHeard(loudness: said, until: lastWordUptime())
            if tooQuiet {
                othersHeard = others
                leftOutBecause = compared(said, usual: usual, voice: voice)
            } else if who == .maybe {
                maybeOthers = others
            }
            // With the name in it, it is for Benson whoever said it.
            if continuationOf != nil, address == nil, who == .maybe {
                maybeSomebodyElse = requestBox.snapshotRecognitionAudio(from: continuesFrom)
            }
        }
        if tooQuiet {
            if continuationOf != nil { JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson() }
            continuationOf = nil
        } else {
            noteLevel(of: recognitionWindow)
        }
        playedWithThisCommand = fromOpenSession ? nil : playedLoudness(before: windowStart)
        if !heldForMedia { requestBox.markCommandCommitted() }
        stopLivePreview()
        let sttCtx = currentSTTContext(wakeWord: AppState.shared.wakeWord)

        // Helper to reset recognition session safely (synchronous O(1) on Earlybird / macOS 26 SpeechAnalyzer; generation-guarded on legacy)
        func resetSessionSafely() {
            if usingEarlybird || usingModernAnalyzer {
                beginRecognitionSession()
            } else {
                let expectedGen = sessionGeneration
                Task { @MainActor [weak self] in
                    guard let self, self.sessionGeneration == expectedGen, !self.isCommandActive else { return }
                    self.beginRecognitionSession()
                }
            }
        }

        // If instant live-partial scrolling already handled this entire utterance, finish at 0ms ($0, no Parakeet/LLM)!
        if wasPureLiveScroll {
            finishLiveScroll(
                cmd, with: takeFinalPassForCommit(windowSamplesNow: recognitionWindow.count, windowStart: windowStart),
                openSession: fromOpenSession, isMidTask: steering
            )
            if !JarvisOrchestrator.shared.hasRunningTask && AppState.shared.phase == .listening {
                AppState.shared.phase = .sleeping
            }
            AppState.shared.appendLog("Live scrolled ($0): \(cmd)")
            openMicStillInUse()
            resetSessionSafely()
            return
        }

        // If live streaming dictation handled this utterance, flush the final held word and finish ($0, 0ms LLM!)
        if wasLiveDictating {
            invalidateFinalPass()
            if let match = Self.parseLiveDictation(from: cmd) {
                let words = match.body.split(whereSeparator: { $0.isWhitespace }).map(String.init)
                let diff = Self.liveDictationSuffixWords(committed: liveDictatedWords, updated: words, commitLimit: words.count)
                if !diff.newWords.isEmpty {
                    let chunk = (liveDictationPrefixTyped ? " " : "") + diff.newWords.joined(separator: " ")
                    liveDictatedWords = diff.nextCommitted
                    onLiveDictationDelta?(chunk)
                }
            }
            onLiveDictationEnd?()
            isLiveDictating = false
            liveDictatedWords = []
            if !JarvisOrchestrator.shared.hasRunningTask {
                AppState.shared.phase = .sleeping
            }
            AppState.shared.appendLog("Live dictated ($0): \(cmd)")
            openMicUsed()
            resetSessionSafely()
            return
        }

        guard !cmd.isEmpty || allowEarlybirdEmptyPTT else {
            logIgnored("the engine that listens all the time heard no words", shown: shown)
            invalidateFinalPass()
            committedLiveScroll.done = 0
            // NEVER overwrite `.thinking`/`.acting`/`.confirming` of a running task when an idle/empty capture expires!
            if !steering && AppState.shared.phase == .listening && !JarvisOrchestrator.shared.hasRunningTask {
                AppState.shared.phase = .sleeping
                AppState.shared.liveStatusText = ""
            }
            resetSessionSafely()
            return
        }

        // Instant 0ms dormant sleep ("sleep", "go to sleep", "stop listening", "go dormant") — never waits on STT or LLM!
        if !steering && Self.isDirectSleepCommand(cmd, wakeWord: AppState.shared.wakeWord) {
            invalidateFinalPass()
            lastLiveScrollDirection = nil
            lastLiveScrollAt = 0
            onSleepListening?()
            resetSessionSafely()
            return
        }

        // Speech that may be what the speakers play: only a local command gets any further, and nothing it says keeps
        // the open mic open.
        if heldForMedia {
            if hasFiredSpeculativeDraft { onSpeculativeDraftCancelled?() }
            commitHeldSpeech(liveText: steering ? "" : cmd, window: recognitionWindow, windowStart: windowStart,
                             voiceIDAudio: pcmSnapshot)
            resetPhaseToSleepingIfIdle()
            syncDormantWakeBias()
            return
        }

        let wakeWord = AppState.shared.wakeWord

        // Speech that resumed right after the previous command, before anything irreversible ran for it: the two
        // are one command. The joined audio is heard again and the command restarts with all of it.
        if let previous = continuationOf,
           !wasPTT,
           liveWordsAreGuesses || !(fromOpenSession && Self.isTrivialOpenSessionNoise(cmd, wakeWord: wakeWord)),
           JarvisOrchestrator.shared.canMergeContinuation(taskID: previous.taskID) {
            let heardSince = previous.said.last?.upperBound ?? commandStart
            let isElseBetween = stretch.lowerBound > commandStart
                || speakerReady && roomVoices.heardSomeoneElse(since: heardSince, until: commandStart)
            commitContinuation(of: previous, said: stretch, isElseBetween: isElseBetween, isOnlyUsers: usersPart == nil && !isElseBetween && !isPlaying,
                               liveTail: cmd, isNamed: wasWakeCaptured, speech: speech, maybeSomebodyElse: maybeSomebodyElse,
                               appleTerms: sttCtx.appleTerms, screenEntities: sttCtx.screenEntities)
            if usedEarlybird { beginRecognitionSession() }
            return
        }

        if !steering {
            let timingSource = wasPTT ? "ptt" : (wasManual ? "manual" : (wasWakeCaptured ? "wake" : "open"))
            StageTimingRecorder.shared.beginTurn(
                source: timingSource,
                wordCount: cmd.split(whereSeparator: { $0.isWhitespace }).count,
                silenceMsAlreadyElapsed: silenceAtCommitMs
            )
            StageTimingRecorder.shared.mark(.commit)
        }

        let startedAtPause = takeFinalPassForCommit(windowSamplesNow: recognitionWindow.count, windowStart: windowStart)

        // Reset modern SpeechAnalyzer buffer BEFORE dispatching so stale utterance tails never leak into the next turn
        // (Earlybird resets right after `finishCurrentUtterance()` drains any final < 80 ms tail!)
        if usingModernAnalyzer {
            beginRecognitionSession()
        }

        let speakerDeviceUID = (speakerReady && !pcmSnapshot.isEmpty)
            ? SpeakerVerifierController.currentDefaultInputDeviceUID()
            : "default"
        // Once Voice ID is enrolled, every open-mic utterance that can be embedded is verified,
        // short ones included. Push-to-talk and manual triggers are physical, and anyone may say "stop".
        let shouldVerifySpeaker = speakerReady
            && !pcmSnapshot.isEmpty
            && SpeakerVerifierController.shouldEnforceOpenMic(
                clipSeconds: Double(pcmSnapshot.count) / 16_000.0,
                isPTT: wasPTT,
                isManual: wasManual,
                isStop: Self.isExplicitStopIntent(cmd, wakeWord: wakeWord)
            )
        let speakerVerifyTask: Task<VoiceCheck?, Never>? = shouldVerifySpeaker
            ? Task { await SpeakerVerifierController.shared.check(pcm16k: pcmSnapshot, deviceID: speakerDeviceUID, learns: true) }
            : nil
        // Anyone can press a button, and a video may be playing, so only a voice that is surely the same teaches it anything.
        let adaptSpeakerIfEligible: @MainActor () -> Void = {
            guard wasPTT || wasManual, speakerReady, !pcmSnapshot.isEmpty else { return }
            Task { _ = await SpeakerVerifierController.shared.check(pcm16k: pcmSnapshot, deviceID: speakerDeviceUID, learns: true) }
        }
        let languageCode = SpeechLanguagePlan.current.languageCode
        // Earlybird's own confidence, the hybrid's measure when no local engine can run.
        let cachedMinConf = cachedEarlybirdUpdate?.minCommandWordConfidence(
            wakeWord: wakeWord,
            capturedViaWakeWord: wasWakeCaptured
        )
        let liveLabel = usedEarlybird ? "Earlybird" : "Apple live"
        let unavailablePass = LocalCommandPass.unavailable(windowSamples: recognitionWindow.count, audio: recognitionWindow)

        if steering {
            if usedEarlybird { beginRecognitionSession() }
            if fromOpenSession && Self.isNoiseMidTask(cmd, wakeWord: wakeWord) {
                logIgnored("the engine that listens all the time took it for noise", shown: shown)
                startedAtPause?.cancel()
                speakerVerifyTask?.cancel()
                JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson()
                if !usingModernAnalyzer && !usedEarlybird { resetSessionSafely() }
                return
            }
            // The whole steering utterance is always heard again on this Mac (and in the cloud when chosen).
            let localTask = localPassTask(
                startedAtPause: startedAtPause,
                window: recognitionWindow,
                windowStart: windowStart,
                viaWakeWord: wasWakeCaptured,
                wakeWord: wakeWord,
                appleTerms: sttCtx.appleTerms
            )
            steeringRefineTask?.cancel()
            let steeringID = UUID()
            namedSteeringID = address == nil ? nil : steeringID
            steeringRefineTask = Task { @MainActor [weak self] in
                defer {
                    speakerVerifyTask?.cancel()
                    if self?.namedSteeringID == steeringID { self?.namedSteeringID = nil }
                }
                guard let self else { return }
                var local = await self.heard(localTask, or: unavailablePass)
                if needsWakeProof {
                    guard let proven = await self.withProvenWakeWord(local, window: recognitionWindow, heardAt: wakeHeardAt, wakeWord: wakeWord) else {
                        self.logIgnored(Self.nameWasNotCertain, shown: shown, live: cmd)
                        JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson()
                        return
                    }
                    local = proven
                }
                local = await CommandTranscriber.onceMore(local, window: recognitionWindow, live: [shown, cmd], wakeWord: wakeWord, viaWakeWord: wasWakeCaptured)
                let final = await CommandTranscriber.finalize(
                    local: local,
                    fallbackText: cmd,
                    fallbackLabel: liveLabel,
                    fallbackConfidence: cachedMinConf,
                    wakeWord: wakeWord,
                    viaWakeWord: wasWakeCaptured,
                    languageCode: languageCode
                )
                guard !Task.isCancelled else { return }
                if !wasPTT, self.hasOnlyCalled(local, final, byKey: wasManual), !self.isCommandActive,
                   await self.awaitSpeakerAcceptance(speakerVerifyTask, finalText: "", wakeWord: wakeWord), !Task.isCancelled {
                    self.listenAfterCall(byKey: wasManual, wasListening: !fromOpenSession, asSteering: JarvisOrchestrator.shared.hasRunningTask)
                    return
                }
                if final.isSilence {
                    AppState.shared.appendLog("STT (steer · \(final.label) \(final.latencyMs)ms): empty/silence — dropped")
                    self.logIgnored("the last pass heard no words", shown: shown, live: cmd)
                    return JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson()
                }
                let finalNote = final.text.isEmpty ? cmd : final.text
                if fromOpenSession && Self.isNoiseMidTask(finalNote, wakeWord: wakeWord) {
                    return JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson()
                }
                guard await self.awaitSpeakerAcceptance(speakerVerifyTask, finalText: finalNote, wakeWord: wakeWord),
                      !Task.isCancelled else {
                    if !Task.isCancelled { JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson() }
                    return
                }
                let heardAs = address ?? (tooQuiet ? local.address : nil)
                if tooQuiet, heardAs == nil {
                    self.ignoreTooQuiet()
                    return
                }
                AppState.shared.appendLog("STT (steer · \(final.label) \(final.latencyMs)ms): \(finalNote)")
                self.lastCommittedAddress = heardAs
                adaptSpeakerIfEligible()
                var speech = speech
                // A short sentence is often over before the voice is known: the check of all of it knows.
                if (await speakerVerifyTask?.value)?.answer == .yes {
                    speech.isTheCaller = true
                    speech.isVoiceCertain = true
                }
                self.deliverSteeringNote(
                    finalNote, fromOpenSession: fromOpenSession, screenEntities: sttCtx.screenEntities, speech: speech
                )
            }
        } else if usedEarlybird {
            // Earlybird heard the wake word and showed the live preview; the command itself is always heard again
            // on this Mac by the voice pack (or Apple's recognizer), whole, and in the cloud when chosen.
            // Early open-mic filler gate BEFORE perception warmup or any transcription.
            let isTentativeOpenNoise = fromOpenSession
                && !allowEarlybirdEmptyPTT
                && Self.isTrivialOpenSessionNoise(cmd, wakeWord: wakeWord)
            if isTentativeOpenNoise && (cachedMinConf ?? 0) >= 0.90 {
                logIgnored("the engine that listens all the time took it for noise", shown: shown)
                startedAtPause?.cancel()
                speakerVerifyTask?.cancel()
                StageTimingRecorder.shared.discardActiveTurn()
                beginRecognitionSession()
                resetPhaseToSleepingIfIdle()
                return
            }

            // Advance generation & mark `isCommittingCommand` synchronously BEFORE awaiting so trailing
            // Earlybird partials can NEVER re-enter capture or cancel/duplicate `cloudRefineTask`!
            isCommittingCommand = true
            sessionGeneration += 1
            EarlybirdLocalSTT.shared.suppressUpdatesForCurrentGeneration()
            if !isTentativeOpenNoise && !hasFiredPerceptionWarmup && !needsWakeProof && !tooQuiet {
                hasFiredPerceptionWarmup = true
                onPerceptionWarmup?(cmd)
            }
            let promoteOpenSessionThinking = fromOpenSession
                && !shouldVerifySpeaker
                && !isTentativeOpenNoise
                && !tooQuiet
                && !Self.shouldDropOpenMicCommand(cmd, filterEnabled: AppState.shared.useLocalAddresseeFilter, exchangeGoesOn: isExchangeGoingOn)
            if !fromOpenSession || promoteOpenSessionThinking {
                AppState.shared.phase = .thinking
                StatusPillController.shared.syncNow(appState: AppState.shared)
            }
            cloudRefineTask?.cancel()
            let refineID = UUID()
            activeCloudRefineID = refineID
            // Overlaps Earlybird's `finishCurrentUtterance()` tail flush, or was already running since the pause.
            let localTask: Task<LocalCommandPass, Never>? = isTentativeOpenNoise
                ? nil
                : localPassTask(
                    startedAtPause: startedAtPause,
                    window: recognitionWindow,
                    windowStart: windowStart,
                    viaWakeWord: wasWakeCaptured,
                    wakeWord: wakeWord,
                    appleTerms: sttCtx.appleTerms
                )
            cloudRefineTask = Task { @MainActor [weak self] in
                guard let self else { return }
                defer {
                    (localTask ?? startedAtPause)?.cancel()
                    speakerVerifyTask?.cancel()
                    if self.activeCloudRefineID == refineID {
                        self.cloudRefineTask = nil
                        self.isCommittingCommand = false
                        self.hearWhatWasSaidMeanwhile()
                    }
                }

                let finalUpdate = await EarlybirdLocalSTT.shared.finishCurrentUtterance() ?? cachedEarlybirdUpdate
                guard !Task.isCancelled, self.activeCloudRefineID == refineID else { return }
                if !self.isCommandActive && self.usingEarlybird {
                    self.beginRecognitionSession(goesOn: true)
                }

                let resolvedCmd: String
                if let fu = finalUpdate, !fu.text.isEmpty {
                    let extracted = Self.extractActiveCommand(
                        fullText: fu.text,
                        wakeWord: wakeWord,
                        capturedViaWakeWord: wasWakeCaptured,
                        baseline: capturedBaseline
                    )
                    resolvedCmd = extracted.isEmpty ? cmd : extracted
                } else {
                    resolvedCmd = cmd
                }

                let minConf = finalUpdate?.minCommandWordConfidence(
                    wakeWord: wakeWord,
                    capturedViaWakeWord: wasWakeCaptured
                ) ?? 0.0
                let confPct = Int((minConf * 100.0).rounded())

                // Re-check open-mic filler/loop gate after `finishCurrentUtterance()` before any transcription.
                if fromOpenSession && Self.isTrivialOpenSessionNoise(resolvedCmd, wakeWord: wakeWord) {
                    self.logIgnored("the engine that listens all the time took it for noise", shown: shown)
                    if self.activeCloudRefineID == refineID { self.isCommittingCommand = false }
                    self.resetPhaseToSleepingIfIdle()
                    return
                }
                if !self.hasFiredPerceptionWarmup && !resolvedCmd.isEmpty && !needsWakeProof && !tooQuiet {
                    self.hasFiredPerceptionWarmup = true
                    self.onPerceptionWarmup?(resolvedCmd)
                }

                if minConf >= 0.98 && Self.isDirectSleepCommand(resolvedCmd, wakeWord: wakeWord) {
                    if self.activeCloudRefineID == refineID { self.isCommittingCommand = false }
                    self.onSleepListening?()
                    return
                }

                // Open-mic speech that read as noise at first, but not after the flush: hear it now.
                let pendingLocal = localTask ?? self.localPassTask(
                    startedAtPause: startedAtPause,
                    window: recognitionWindow,
                    windowStart: windowStart,
                    viaWakeWord: wasWakeCaptured,
                    wakeWord: wakeWord,
                    appleTerms: sttCtx.appleTerms
                )
                var local = await self.heard(pendingLocal, or: unavailablePass)
                guard !Task.isCancelled, self.activeCloudRefineID == refineID else { return }
                if needsWakeProof {
                    // Something was playing and only Earlybird heard "Benson" in it: it was not said to Benson.
                    let proven = await self.withProvenWakeWord(local, window: recognitionWindow, heardAt: wakeHeardAt, wakeWord: wakeWord)
                    guard !Task.isCancelled, self.activeCloudRefineID == refineID else { return }
                    guard let proven else {
                        self.isCommittingCommand = false
                        self.logIgnored(Self.nameWasNotCertain, shown: shown, live: resolvedCmd)
                        self.resetPhaseToSleepingIfIdle()
                        return
                    }
                    local = proven
                }
                if needsWakeProof, !self.hasFiredPerceptionWarmup {
                    self.hasFiredPerceptionWarmup = true
                    self.onPerceptionWarmup?(resolvedCmd)
                }
                local = await CommandTranscriber.onceMore(local, window: recognitionWindow, live: [shown, resolvedCmd], wakeWord: wakeWord, viaWakeWord: wasWakeCaptured)
                let final = await CommandTranscriber.finalize(
                    local: local,
                    fallbackText: resolvedCmd,
                    fallbackLabel: "Earlybird",
                    fallbackConfidence: finalUpdate == nil ? cachedMinConf : minConf,
                    wakeWord: wakeWord,
                    viaWakeWord: wasWakeCaptured,
                    languageCode: languageCode
                )
                guard !Task.isCancelled, self.activeCloudRefineID == refineID else { return }

                // The engines heard nothing. A confident four-word Earlybird whisper after the wake word or
                // push-to-talk is still kept (soft speech the voice pack can miss).
                let resolvedWordCount = resolvedCmd.split(whereSeparator: { $0.isWhitespace }).count
                let isWhisper = final.isSilence && !self.liveWordsAreGuesses && (wasWakeCaptured || wasPTT) && resolvedWordCount >= 4 && minConf >= 0.90
                if !isWhisper, !wasPTT, self.hasOnlyCalled(local, final, byKey: wasManual),
                   await self.awaitSpeakerAcceptance(speakerVerifyTask, finalText: "", wakeWord: wakeWord) {
                    guard !Task.isCancelled, self.activeCloudRefineID == refineID else { return }
                    self.listenAfterCall(byKey: wasManual, wasListening: !fromOpenSession, asSteering: false)
                    return
                }
                let chosenText: String
                if isWhisper {
                    AppState.shared.appendLog("STT (\(final.label) empty — kept Earlybird whisper \(confPct)%): \(resolvedCmd)")
                    chosenText = resolvedCmd
                } else if final.isSilence {
                    self.isCommittingCommand = false
                    AppState.shared.appendLog("STT (\(final.label) \(final.latencyMs)ms): empty/silence — dropped")
                    self.logIgnored("the last pass heard no words", shown: shown, live: resolvedCmd)
                    self.resetPhaseToSleepingIfIdle()
                    return
                } else {
                    chosenText = final.text
                    AppState.shared.appendLog("STT (\(final.label) \(final.latencyMs)ms): \(chosenText)")
                }
                guard !chosenText.isEmpty else {
                    self.isCommittingCommand = false
                    self.resetPhaseToSleepingIfIdle()
                    return
                }
                if tooQuiet, local.address == nil {
                    self.isCommittingCommand = false
                    self.ignoreTooQuiet()
                    return
                }
                if !(await self.awaitSpeakerAcceptance(speakerVerifyTask, finalText: chosenText, wakeWord: wakeWord)) {
                    if self.activeCloudRefineID == refineID {
                        self.isCommittingCommand = false
                        self.resetPhaseToSleepingIfIdle()
                    }
                    return
                }
                guard !Task.isCancelled, self.activeCloudRefineID == refineID else { return }
                self.isCommittingCommand = false
                if Self.isDirectSleepCommand(chosenText, wakeWord: wakeWord) {
                    self.onSleepListening?()
                    return
                }
                self.lastCommittedAddress = address ?? (fromOpenSession ? local.address : nil)
                self.lastHeardSounds = final.sounds
                adaptSpeakerIfEligible()
                self.notePendingCommit(said: stretch, viaWakeWord: wasWakeCaptured,
                                       fromOpenSession: fromOpenSession, isPTT: wasPTT, loudness: loudness)
                self.dispatchFinalText(
                    chosenText,
                    openSession: fromOpenSession,
                    pttMode: activePTTMode,
                    sttBackend: final.isSilence ? "Earlybird" : final.label,
                    screenEntities: sttCtx.screenEntities
                )
            }
        } else if !recognitionWindow.isEmpty,
                  canTranscribeCommandsLocally || AppState.shared.effectiveTranscriptionMode.sendsAudio {
            // Apple's live transcript (only when Earlybird is missing) is always heard again: by the voice pack, by
            // Apple's recognizer in a language the voice pack does not cover, and in the cloud when chosen.
            // Early open-mic filler gate BEFORE perception warmup or the transcription.
            if fromOpenSession && Self.isTrivialOpenSessionNoise(cmd, wakeWord: wakeWord) {
                startedAtPause?.cancel()
                speakerVerifyTask?.cancel()
                if !usingModernAnalyzer && !usedEarlybird { resetSessionSafely() }
                resetPhaseToSleepingIfIdle()
                return
            }
            // Overlap Turn-1 perception (AX + CDP + Screenshot) IN PARALLEL with the transcription!
            isCommittingCommand = true
            sessionGeneration += 1
            if !hasFiredPerceptionWarmup, !tooQuiet {
                hasFiredPerceptionWarmup = true
                onPerceptionWarmup?(cmd)
            }
            let promoteOpenSessionThinking = fromOpenSession
                && !shouldVerifySpeaker
                && !tooQuiet
                && !Self.shouldDropOpenMicCommand(cmd, filterEnabled: AppState.shared.useLocalAddresseeFilter, exchangeGoesOn: isExchangeGoingOn)
            if !fromOpenSession || promoteOpenSessionThinking {
                AppState.shared.phase = .thinking
                StatusPillController.shared.syncNow(appState: AppState.shared)
            }
            cloudRefineTask?.cancel()
            let refineID = UUID()
            activeCloudRefineID = refineID
            let localTask = localPassTask(
                startedAtPause: startedAtPause,
                window: recognitionWindow,
                windowStart: windowStart,
                viaWakeWord: wasWakeCaptured,
                wakeWord: wakeWord,
                appleTerms: sttCtx.appleTerms
            )
            cloudRefineTask = Task { @MainActor [weak self] in
                guard let self else { return }
                defer {
                    speakerVerifyTask?.cancel()
                    if self.activeCloudRefineID == refineID {
                        self.cloudRefineTask = nil
                        self.isCommittingCommand = false
                    }
                }
                let local = await self.heard(localTask, or: unavailablePass)
                guard !Task.isCancelled, self.activeCloudRefineID == refineID else { return }
                let final = await CommandTranscriber.finalize(
                    local: local,
                    fallbackText: cmd,
                    fallbackLabel: liveLabel,
                    fallbackConfidence: nil,
                    wakeWord: wakeWord,
                    viaWakeWord: wasWakeCaptured,
                    languageCode: languageCode
                )
                guard !Task.isCancelled, self.activeCloudRefineID == refineID else { return }
                if !wasPTT, self.hasOnlyCalled(local, final, byKey: wasManual),
                   await self.awaitSpeakerAcceptance(speakerVerifyTask, finalText: "", wakeWord: wakeWord) {
                    guard !Task.isCancelled, self.activeCloudRefineID == refineID else { return }
                    self.listenAfterCall(byKey: wasManual, wasListening: !fromOpenSession, asSteering: false)
                    return
                }
                if final.isSilence {
                    self.isCommittingCommand = false
                    AppState.shared.appendLog("STT (\(final.label) \(final.latencyMs)ms): empty/silence — dropped")
                    self.resetPhaseToSleepingIfIdle()
                    return
                }
                let finalCmd = final.text.isEmpty ? cmd : final.text
                AppState.shared.appendLog("STT (\(final.label) \(final.latencyMs)ms): \(finalCmd)")
                if tooQuiet, local.address == nil {
                    self.isCommittingCommand = false
                    self.ignoreTooQuiet()
                    return
                }
                if !(await self.awaitSpeakerAcceptance(speakerVerifyTask, finalText: finalCmd, wakeWord: wakeWord)) {
                    if self.activeCloudRefineID == refineID {
                        self.isCommittingCommand = false
                        self.resetPhaseToSleepingIfIdle()
                    }
                    return
                }
                guard !Task.isCancelled, self.activeCloudRefineID == refineID else { return }
                self.isCommittingCommand = false
                self.lastCommittedAddress = address ?? (fromOpenSession ? local.address : nil)
                self.lastHeardSounds = final.sounds
                adaptSpeakerIfEligible()
                self.notePendingCommit(said: stretch, viaWakeWord: wasWakeCaptured,
                                       fromOpenSession: fromOpenSession, isPTT: wasPTT, loudness: loudness)
                self.dispatchFinalText(
                    finalCmd,
                    openSession: fromOpenSession,
                    pttMode: activePTTMode,
                    sttBackend: final.label,
                    screenEntities: sttCtx.screenEntities
                )
            }
        } else if let verifyTask = speakerVerifyTask {
            startedAtPause?.cancel()
            isCommittingCommand = true
            sessionGeneration += 1
            if !fromOpenSession {
                AppState.shared.phase = .thinking
                StatusPillController.shared.syncNow(appState: AppState.shared)
            }
            cloudRefineTask?.cancel()
            let refineID = UUID()
            activeCloudRefineID = refineID
            cloudRefineTask = Task { @MainActor [weak self] in
                guard let self else { return }
                defer {
                    verifyTask.cancel()
                    if self.activeCloudRefineID == refineID {
                        self.cloudRefineTask = nil
                        self.isCommittingCommand = false
                    }
                }
                guard await self.awaitSpeakerAcceptance(verifyTask, finalText: cmd, wakeWord: wakeWord) else {
                    if self.activeCloudRefineID == refineID {
                        self.isCommittingCommand = false
                        self.resetPhaseToSleepingIfIdle()
                    }
                    return
                }
                guard !Task.isCancelled, self.activeCloudRefineID == refineID else { return }
                self.isCommittingCommand = false
                AppState.shared.appendLog("STT (cmd): \(cmd)")
                self.lastCommittedAddress = address
                adaptSpeakerIfEligible()
                self.dispatchFinalText(cmd, openSession: fromOpenSession, pttMode: activePTTMode, screenEntities: sttCtx.screenEntities)
            }
        } else if tooQuiet {
            startedAtPause?.cancel()
            ignoreTooQuiet()
        } else {
            startedAtPause?.cancel()
            AppState.shared.appendLog("STT (cmd): \(cmd)")
            lastCommittedAddress = address
            adaptSpeakerIfEligible()
            notePendingCommit(said: stretch, viaWakeWord: wasWakeCaptured,
                              fromOpenSession: fromOpenSession, isPTT: wasPTT, loudness: loudness)
            self.dispatchFinalText(cmd, openSession: fromOpenSession, pttMode: activePTTMode, screenEntities: sttCtx.screenEntities)
        }

        if !usingModernAnalyzer && !usedEarlybird {
            resetSessionSafely()
        }
    }

    // MARK: - Joining speech that resumes right after a commit

    /// Somebody else began to talk right after the command: they do not go on with it, and it does not wait for them.
    /// Known once enough of it was heard.
    private func noticeSomebodyElse() {
        // Voice ID tells it as they talk (`lookWhoIsTalking`), and joins nothing that is not the user's.
        guard captureContinuesLastCommand, let first = lastCommittedCommand, !isVoiceChecked else { return }
        let said = requestBox.snapshotAudio(from: continuesFrom)
        guard Double(said.count) >= SpeechLoudness.judgeAfterSeconds * 16_000 else { return }
        var voice: CallerVoice.Heard?
        if caller.isKnown, listensForCaller {
            hearVoice(in: said, from: continuesFrom, seconds: Double(said.count) / 16_000)
            guard let known = voiceSoFar, known.from == continuesFrom, known.isDone else { return }
            voice = known.heard
        }
        guard Double(said.count) >= SpeechLoudness.tellRestAfterSeconds * 16_000 else { return }
        let loudness = SpeechLoudness.of(said)
        switch caller.whoSpoke(SpeechLoudness.whoSpoke(loudness, usual: first.loudness), voice) {
        case .user: return
        // Without a voice to go by it is more often the user than not, so it is heard to its end. Then the model gets it as what
        // it is: maybe somebody else's.
        case .maybe where voice == nil || Double(said.count) < SpeechLoudness.maybeSeconds * 16_000: return
        default: break
        }
        captureContinuesLastCommand = false
        isSomebodyElse = true
        AppState.shared.appendLog("Voice: what followed is somebody else's, as far as one can tell (\(compared(loudness, usual: first.loudness, voice: voice)))")
        // What was asked about their words opens and moves nothing any more.
        EarlyOpener.shared.newSentence()
        EarlyArranger.shared.leaveOutThis()
        JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson()
    }

    /// For the log: how much quieter than the user's commands something was, and how like the voice that called.
    private func compared(_ loudness: Float, usual: Float?, voice: CallerVoice.Heard?) -> String {
        let quieter = usual.map { String(format: "%.0f dB quieter", $0 - loudness) }
        return [quieter, caller.likeness(voice).map { String(format: "voice %.2f", $0) }].compactMap { $0 }.joined(separator: ", ")
    }

    /// Open mic: speech without the name that is much quieter than the user's own commands.
    private func ignoreTooQuiet() {
        AppState.shared.appendLog("Open mic: ignored somebody else, by the voice or from further away (\(leftOutBecause); say \"\(AppState.shared.wakeWord)\" to address Benson)")
        openMicHeardSideTalk()
        JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson()
        StageTimingRecorder.shared.discardActiveTurn()
        resetPhaseToSleepingIfIdle()
    }

    /// About to hand a command over: `dispatchFinalText` remembers the task it starts, so speech that resumes within
    /// `continuationMergeWindowSeconds` can join it. Push-to-talk ends where the key is released, so it never does.
    private func notePendingCommit(said: Range<Int64>, viaWakeWord: Bool, fromOpenSession: Bool, isPTT: Bool, loudness: Float) {
        pendingCommitWindow = isPTT ? nil : (said, viaWakeWord, fromOpenSession, lastCommittedAddress, loudness, voiceOfThisCommand, playedWithThisCommand)
        if let played = playedWithThisCommand, played > SpeechLoudness.nothing {
            AppState.shared.appendLog(String(format: "Voice: what plays is %.0f dB quieter than the command", loudness - played))
        }
        voiceOfThisCommand = nil
        if isPTT { lastCommittedCommand = nil }
    }

    private func lastWordUptime() -> Double {
        ProcessInfo.processInfo.systemUptime - requestBox.secondsSinceLastSpeech()
    }

    /// True when speech that begins now still continues the command committed last: within the merge window of
    /// its commit, or while the model waits for the rest of the sentence, and the command's task has done nothing
    /// irreversible (`JarvisOrchestrator.canMergeContinuation`).
    private func speechContinuesLastCommand(onsetUptime: Double) -> Bool {
        guard let previous = lastCommittedCommand else { return false }
        let gap = onsetUptime - previous.committedUptime
        guard gap >= -0.05, gap <= Self.continuationMergeWindowSeconds
                || JarvisOrchestrator.shared.isWaitingForMore(taskID: previous.taskID) else { return false }
        return JarvisOrchestrator.shared.canMergeContinuation(taskID: previous.taskID)
    }

    /// The user's words are still coming in, so nothing they may change should run yet.
    var isStillHearingWords: Bool { isCommandActive && !latestCommandText.isEmpty }

    /// The same, but for words that are the user's as far as anyone can tell: not what a video or somebody else says.
    var isHearingUser: Bool { isStillHearingWords && !isCaptureHeldForMedia && speakerNow != .somebodyElse }

    /// Hears the previous command and its continuation as one utterance (from the previous window's start to now),
    /// and restarts the command with the joined text if nothing irreversible ran meanwhile; otherwise the
    /// continuation goes to the running task as a steering note.
    /// `maybeSomebodyElse`: the audio of what followed, when it may have been somebody else. Then the model decides
    /// whether it belongs to the command.
    /// `isNamed`: Benson's name was in what followed, so the whole is no longer something that may be for somebody else.
    /// `said`: where it was said. `isElseBetween`: Voice ID heard somebody else between the command and that.
    /// `isOnlyUsers`: nobody else was heard, so the live words are the user's as well.
    /// `speech`: of what followed. The person may go on while the two are heard again, and that counts from here.
    private func commitContinuation(of previous: CommittedCommand, said: Range<Int64>, isElseBetween: Bool, isOnlyUsers: Bool,
                                    liveTail: String, isNamed: Bool, speech: Speech,
                                    maybeSomebodyElse: [Int16]?,
                                    appleTerms: [String], screenEntities: [String]) {
        if let maybeSomebodyElse {
            hear(maybeSomebodyElse, after: previous, liveWords: liveTail, appleTerms: appleTerms)
            return
        }
        // Its beginning may no longer be usable (Benson's own sound, or others who talked, came in between).
        let hasBeginning = Self.isWhole(commandStart: previous.windowStart, end: requestBox.currentWriteCursor(),
                                        usableFrom: requestBox.floorCursor, kept: Int64(AudioRequestBox.ringCapacity))
        let heardAgain = RoomVoices.heardAgain(hasBeginning ? previous.said : [], and: said, isElseBetween: isElseBetween)
        let joinedWindow = heardAgain.flatMap(requestBox.snapshotRecognitionAudio(within:))
        if !hasBeginning || heardAgain.count > 1 { invalidateFinalPass() }
        // The live words hold what somebody else said as well.
        let othersTalkedOn = requestBox.othersTalkedOn || !isOnlyUsers
        let fromOpenSession = previous.fromOpenSession && !isNamed
        let wakeWord = AppState.shared.wakeWord
        let languageCode = SpeechLanguagePlan.current.languageCode
        let localTask = localPassTask(
            startedAtPause: takeFinalPassForCommit(windowSamplesNow: joinedWindow.count, windowStart: previous.windowStart),
            window: joinedWindow,
            windowStart: previous.windowStart,
            viaWakeWord: previous.viaWakeWord,
            wakeWord: wakeWord,
            appleTerms: appleTerms
        )
        let guesses = liveWordsAreGuesses || othersTalkedOn
        let fallback = guesses ? previous.text : "\(previous.text) \(liveTail)".trimmingCharacters(in: .whitespacesAndNewlines)
        let scrolls = previous.liveScrolls + committedLiveScroll.done
        committedLiveScroll.done = 0
        steeringRefineTask?.cancel()
        steeringRefineTask = Task { @MainActor [weak self] in
            guard let self else { return }
            let local = await self.heard(localTask, or: .unavailable(windowSamples: joinedWindow.count, audio: joinedWindow))
            let final = await CommandTranscriber.finalize(
                local: local,
                fallbackText: fallback,
                fallbackLabel: "Earlybird",
                fallbackConfidence: nil,
                wakeWord: wakeWord,
                viaWakeWord: previous.viaWakeWord,
                languageCode: languageCode
            )
            guard !Task.isCancelled else { return }
            // Both halves are one command: a pass that lost the first one is not it.
            let isWhole = !final.isSilence && !final.text.isEmpty
                && (othersTalkedOn || !CommandTranscriber.losesWords(final.text, comparedWith: fallback))
            let joined = !hasBeginning && !final.isSilence && !final.text.isEmpty ? "\(previous.text) \(final.text)"
                : isWhole ? final.text : fallback
            // Only a sound after it, or words nobody could make out: the command goes on as it is.
            guard !Self.addsNothing(to: previous.text, joined) else {
                JarvisOrchestrator.shared.noteScrolledWhileSpeaking(0, stillMoving: false)
                JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson()
                return
            }
            JarvisOrchestrator.shared.noteScrolledWhileSpeaking(scrolls, stillMoving: scrolls > 0)
            // The whole sentence is judged again: its second half can change who it was said to.
            (self.lastCommittedAddress, self.lastHeardSounds) = (previous.address, final.sounds)
            defer { (self.lastCommittedAddress, self.lastHeardSounds) = (nil, []) }
            var joinedTask: UUID?
            JarvisOrchestrator.shared.withLastWord(at: self.lastWordUptime()) {
                joinedTask = JarvisOrchestrator.shared.mergeContinuation(
                    taskID: previous.taskID, into: joined, fromOpenSession: fromOpenSession
                )
            }
            if let taskID = joinedTask {
                AppState.shared.appendLog("STT (joined with the command before, \(final.label) \(final.latencyMs)ms): \(joined)")
                self.lastCommittedCommand = CommittedCommand(
                    text: joined,
                    taskID: taskID,
                    committedUptime: speech.committedAt,
                    said: hasBeginning ? heardAgain : previous.said + heardAgain,
                    viaWakeWord: previous.viaWakeWord,
                    fromOpenSession: fromOpenSession,
                    address: previous.address,
                    liveScrolls: scrolls,
                    loudness: previous.loudness,
                    pieces: previous.pieces + 1,
                    played: previous.played
                )
                // One sentence, so its first half is not what was asked before it.
                let before = self.ownWordsBefore
                self.lastOwnWords = (joined, speech.committedAt)
                self.ownWordsBefore = before
                self.lastExchangeAt = speech.committedAt
                self.othersHeard = nil
                // The user went on while the two halves were joined: the new task waits for that too.
                if self.isStillHearingWords {
                    JarvisOrchestrator.shared.beginVoiceHold(continuingCommand: true)
                    JarvisOrchestrator.shared.updateVoiceHold(utterance: self.latestCommandText)
                }
            } else {
                JarvisOrchestrator.shared.noteScrolledWhileSpeaking(0, stillMoving: false)
                // Something ran in the meantime: the continuation steers the task instead.
                AppState.shared.appendLog("STT (steer): \(guesses ? joined : liveTail)")
                self.deliverSteeringNote(
                    guesses ? joined : liveTail, fromOpenSession: fromOpenSession, screenEntities: screenEntities, speech: speech
                )
            }
        }
    }

    /// Starts the command over with the same words and, apart from them, what was heard right after it.
    private func hear(_ audio: [Int16], after first: CommittedCommand, liveWords: String, appleTerms: [String]) {
        invalidateFinalPass()
        committedLiveScroll.done = 0
        let wakeWord = AppState.shared.wakeWord
        let locale = SpeechLanguagePlan.current.appleCommandLocale
        let hearsItself = canTranscribeCommandsLocally && audio.count >= 3_200
        steeringRefineTask?.cancel()
        steeringRefineTask = Task { @MainActor [weak self] in
            let local = hearsItself
                ? await CommandTranscriber.localPass(window: audio, viaWakeWord: false, wakeWord: wakeWord, knownWakeCut: nil,
                                                     appleLocale: locale, appleTerms: appleTerms, picked: SpeechLanguagePlan.current.picked)
                : nil
            guard let self, !Task.isCancelled else { return }
            let words = local.map(\.text).flatMap { $0.isEmpty ? nil : $0 } ?? (self.liveWordsFit ? liveWords : "")
            self.lastCommittedAddress = first.address
            defer { self.lastCommittedAddress = nil }
            var task: UUID?
            if !words.isEmpty {
                JarvisOrchestrator.shared.withLastWord(at: self.lastWordUptime()) {
                    task = JarvisOrchestrator.shared.mergeContinuation(
                        taskID: first.taskID, into: first.text, heardAfter: words, fromOpenSession: first.fromOpenSession
                    )
                }
            }
            if task == nil {
                JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson()
            } else {
                AppState.shared.appendLog("STT (after the command, maybe somebody else): \(words)")
                self.lastCommittedCommand = nil
            }
        }
    }

    /// The live words are English only, and hold what somebody else said after the command as well.
    private var liveWordsFit: Bool { !liveWordsAreGuesses && !requestBox.othersTalkedOn }
    /// The language is not the one the live words are written in.
    private var liveWordsAreGuesses: Bool { !SpeechLanguagePlan.current.liveWordsFit(fromEarlybird: usingEarlybird) }

    private func shouldUseSpeculativeDraft() -> Bool {
        // The live transcript of speech in a language the voice pack does not cover is not the command.
        guard SpeechLanguagePlan.current.usesVoicePack else { return false }
        switch AppState.shared.sttMode {
        case .appleLocal:
            return !ParakeetLocalSTT.isModelDownloaded()
        case .earlybird, .parakeet:
            return !AppState.shared.isParakeetInstalled && liveWordsFit
        }
    }

    public nonisolated static func shouldSkipCloudRefine(for localCmd: String) -> Bool {
        if isDirectSleepCommand(localCmd) { return true }
        if ScreenRecorderEngine.parseCommand(localCmd) != nil { return true }
        if WatchOrder.isStop(localCmd) { return true }
        if JarvisMemoryStore.parseVoiceCommand(localCmd) != nil { return true }
        if parseLiveScroll(from: localCmd, lastDirection: nil, inScrollFlow: false)?.isPureScroll == true {
            return true
        }
        let trimChars = CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn: ".!?,;:"))
        let low = localCmd.lowercased().trimmingCharacters(in: trimChars)
        let trivialLocal: Set<String> = [
            "stop", "abort", "halt", "stop listening", "jarvis stop listening", "go to sleep", "sleep",
            "new session", "clear drawings", "clear screen", "copy", "copy that", "paste", "paste that",
            "undo", "undo that", "undo all of that", "rewind that", "undo what you just did", "undo everything",
            "redo", "redo that", "select all", "save", "save file",
            "new tab", "open new tab", "open a new tab", "open another tab",
            "new terminal tab", "open new terminal tab", "open a new terminal tab", "open another terminal tab",
            "open a new tab in terminal", "open a new terminal tab in the terminal",
            "new window", "open new window", "open a new window", "new terminal window", "open a new terminal window",
            "close tab", "close this tab", "next tab", "previous tab", "reopen tab", "reopen closed tab",
            "zoom in", "zoom out", "reset zoom", "refresh", "reload", "reload page", "go back", "go forward",
            "copy link", "copy url", "new incognito window", "new private window",
            "minimize window", "hide app", "hide window", "tile left", "tile right", "snap left", "snap right", "maximize window",
            "pause video", "resume video", "play video", "pause music", "resume music", "next track", "previous track",
            "skip forward", "rewind", "skip back", "go back 10 seconds", "skip 10 seconds",
            "full screen", "fullscreen", "go full screen", "exit full screen", "captions on", "captions off", "toggle captions",
            "scroll down", "scroll up", "page down", "page up", "volume up", "volume down", "mute", "mute audio", "unmute", "unmute audio",
            "brightness up", "brightness down", "toggle dark mode", "dark mode on", "dark mode off", "light mode", "take a screenshot",
            "voice off", "voice on", "voice system", "voice pico", "voice nano", "voice clear"
        ]
        if trivialLocal.contains(low) || SystemViews.asked(low) != nil || SwitchBackCommand.matches(low) { return true }

        // Also skip Parakeet/OpenAI on crystal-clear single-step open/close commands where the live
        // transcript already matched a known app/site cleanly ("open YouTube", "close WhatsApp", "quit Safari").
        // The safe ones (open, switch, go to) also commit after `instantCommandMs` of silence; see `VoiceEndpointPolicy`.
        let navPrefixes = [
            "open up ", "open ", "go onto ", "go on ", "go to ", "head to ",
            "navigate to ", "take me to ", "switch to ", "pull up ", "bring up ",
            "launch ", "start ", "visit ", "close out of ", "close out ", "close ",
            "quit ", "exit ", "kill "
        ]
        for prefix in navPrefixes where low.hasPrefix(prefix) {
            var target = String(low.dropFirst(prefix.count)).trimmingCharacters(in: trimChars)
            for article in ["the ", "my "] where target.hasPrefix(article) {
                target = String(target.dropFirst(article.count)).trimmingCharacters(in: trimChars)
            }
            for suffix in [" app", " tab", " website", " site"] where target.hasSuffix(suffix) {
                target = String(target.dropLast(suffix.count)).trimmingCharacters(in: trimChars)
            }
            if target.split(separator: " ").count <= 2 && resolveSiteOrAppTarget(for: target) != nil {
                return true
            }
        }
        return false
    }

    /// Multi-word phrases that unambiguously mean "put Jarvis dormant right now" (safe to trigger on live partials).
    public nonisolated static func matchesUnambiguousSleepPhrase(in text: String) -> Bool {
        let low = text.lowercased()
        guard !looksLikeThirdPersonOrHypothetical(low) else { return false }
        return VoiceLexicon.active.sleepPhrases.contains { low.contains($0) }
    }

    /// Recognizes explicit sleep / dormant commands (including standalone "sleep" / "jarvis sleep" / "dormant")
    /// without false-triggering on hypothetical talk or commands like "set mac sleep timer".
    public nonisolated static func isDirectSleepCommand(_ raw: String, wakeWord: String = "jarvis") -> Bool {
        let trimChars = CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters)
        let cleaned = raw.trimmingCharacters(in: trimChars)
        guard !cleaned.isEmpty, !looksLikeThirdPersonOrHypothetical(cleaned) else { return false }

        // Strip optional leading wake word ("Jarvis, sleep", "Hey Jarvis stop listening")
        let strippedLead = stripLeadingWakeWord(in: cleaned, wakeWord: wakeWord) ?? cleaned
        var low = strippedLead.lowercased().trimmingCharacters(in: trimChars)
        guard !low.isEmpty else { return false }

        // Strip polite prefix/suffix words ("okay sleep please", "stop listening jarvis now")
        for prefix in ["okay ", "ok ", "alright ", "all right ", "hey ", "please "] {
            if low.hasPrefix(prefix) {
                low = String(low.dropFirst(prefix.count)).trimmingCharacters(in: trimChars)
            }
        }
        let wakeLower = wakeWord.lowercased().trimmingCharacters(in: .whitespacesAndNewlines)
        for suffix in [" please", " now", " for now", " \(wakeLower)", " jarvis"] {
            if low.hasSuffix(suffix) {
                low = String(low.dropLast(suffix.count)).trimmingCharacters(in: trimChars)
            }
        }
        // Also strip a trailing phonetic wake-word variant ("stop listening elinor", "sleep jovis")
        if let lastSpace = low.lastIndex(of: " ") {
            let tailWord = String(low[low.index(after: lastSpace)...])
            if matchesWakeToken(tailWord, wakeWord: wakeWord) {
                low = String(low[..<lastSpace]).trimmingCharacters(in: trimChars)
            }
        }

        if VoiceLexicon.active.sleepExact.contains(low) { return true }

        let words = low.split(whereSeparator: { $0.isWhitespace })
        if words.count <= 6 && matchesUnambiguousSleepPhrase(in: low) {
            return true
        }
        return false
    }

    // MARK: - Instant Live-Partial Scrolling Parser (Tested)

    /// Parses instant voice scroll commands and chained repeats ("scroll down", "scroll down a little bit",
    /// "scroll down more and more and more", "page up", "scroll to the top", and 10s Scroll-Flow follow-ups
    /// like "more", "again", "a bit more", "up", "way down").
    /// Returns `isPureScroll: false` if non-scroll intent follows (e.g. "scroll down and click the second video")
    /// so Jarvis pre-scrolls live while STILL executing the follow-up goal on commit.
    public nonisolated static func parseLiveScroll(
        from rawCommand: String,
        lastDirection: LiveScrollDirection?,
        inScrollFlow: Bool
    ) -> LiveScrollParseResult? {
        let trimmed = rawCommand.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, !looksLikeThirdPersonOrHypothetical(trimmed) else { return nil }

        let punct = CharacterSet.punctuationCharacters.union(.symbols)
        // As said, with their punctuation; `words` are the same ones bare.
        let spoken: [String] = trimmed
            .split(whereSeparator: { $0.isWhitespace })
            .map(String.init)
            .filter { !$0.trimmingCharacters(in: punct).isEmpty }
        let words = spoken.map { $0.lowercased().trimmingCharacters(in: punct) }
        guard !words.isEmpty else { return nil }

        func match(_ phrase: [String], at idx: Int) -> Int? {
            guard idx + phrase.count <= words.count else { return nil }
            for offset in 0..<phrase.count {
                if words[idx + offset] != phrase[offset] { return nil }
            }
            return idx + phrase.count
        }

        func consumeModifier(at idx: Int) -> (mag: LiveScrollMagnitude, nextIdx: Int)? {
            if let n = match(["all", "the", "way"], at: idx) { return (.extreme, n) }
            if let n = match(["quite", "a", "lot"], at: idx) { return (.large, n) }
            if let n = match(["a", "whole", "lot"], at: idx) { return (.large, n) }
            if let n = match(["quite", "a", "bit"], at: idx) { return (.large, n) }
            if let n = match(["a", "little", "bit"], at: idx) { return (.small, n) }
            if let n = match(["a", "tiny", "bit"], at: idx) { return (.small, n) }
            if let n = match(["a", "little"], at: idx) { return (.small, n) }
            if let n = match(["little", "bit"], at: idx) { return (.small, n) }
            if let n = match(["a", "bit"], at: idx) { return (.small, n) }
            if let n = match(["a", "lot"], at: idx) { return (.large, n) }
            if let n = match(["a", "bunch"], at: idx) { return (.large, n) }
            if let n = match(["a", "ton"], at: idx) { return (.large, n) }
            if let n = match(["so", "much"], at: idx) { return (.large, n) }
            if let n = match(["really", "far"], at: idx) { return (.large, n) }
            if match(["way", "more"], at: idx) != nil { return (.large, idx + 1) } // leave "more" for caller
            guard idx < words.count else { return nil }
            switch words[idx] {
            case "slightly", "little", "bit", "tiny": return (.small, idx + 1)
            case "way", "far", "fast", "much", "lot", "heaps", "tons": return (.large, idx + 1)
            default: return nil
            }
        }

        // Skip optional polite openers ("I want you to", "I need you to", "please", "can you", "would you", "hey", "just")
        var i = 0
        while i < words.count {
            if let n = match(["i", "would", "like", "you", "to"], at: i) { i = n; continue }
            if let n = match(["i", "want", "you", "to"], at: i) { i = n; continue }
            if let n = match(["i", "need", "you", "to"], at: i) { i = n; continue }
            if let n = match(["can", "you"], at: i) { i = n; continue }
            if let n = match(["could", "you"], at: i) { i = n; continue }
            if let n = match(["would", "you"], at: i) { i = n; continue }
            if let n = match(["will", "you"], at: i) { i = n; continue }
            if i < words.count - 1, words[i] == "just" || VoiceLexicon.active.leadInWords.contains(words[i]) {
                i += 1
                continue
            }
            break
        }

        var steps: [LiveScrollStep] = []
        var currentDir: LiveScrollDirection? = inScrollFlow ? lastDirection : nil
        var hasNonScrollRemainder = false

        while i < words.count {
            // Ignore benign chaining connectors between scroll steps
            if !steps.isEmpty && ["and", "then", "please", "now", "just"].contains(words[i]) {
                i += 1
                continue
            }

            // 1. Page down / page up
            if let n = match(["page", "down"], at: i) {
                currentDir = .down
                steps.append(LiveScrollStep(direction: .down, magnitude: .large))
                i = n
                continue
            }
            if let n = match(["page", "up"], at: i) {
                currentDir = .up
                steps.append(LiveScrollStep(direction: .up, magnitude: .large))
                i = n
                continue
            }

            // 2. Explicit "scroll ...". "Keep scrolling" goes on until told otherwise: `SteadyScroll`.
            if words[i] == "scroll" || words[i] == "scrolling" {
                let verbEnd = i + 1
                if let n = match(["to", "the", "top"], at: verbEnd) ?? match(["to", "top"], at: verbEnd) {
                    currentDir = .up
                    steps.append(LiveScrollStep(direction: .up, magnitude: .extreme))
                    i = n
                    continue
                }
                if let n = match(["to", "the", "bottom"], at: verbEnd) ?? match(["to", "bottom"], at: verbEnd) {
                    currentDir = .down
                    steps.append(LiveScrollStep(direction: .down, magnitude: .extreme))
                    i = n
                    continue
                }

                let preMod = consumeModifier(at: verbEnd)
                let dirPos = preMod?.nextIdx ?? verbEnd
                let parsedDir: (dir: LiveScrollDirection, nextIdx: Int)?
                if let n = match(["back", "down"], at: dirPos) ?? match(["down"], at: dirPos) {
                    parsedDir = (.down, n)
                } else if let n = match(["back", "up"], at: dirPos) ?? match(["up"], at: dirPos) {
                    parsedDir = (.up, n)
                } else {
                    parsedDir = nil
                }

                if let d = parsedDir {
                    currentDir = d.dir
                    if let mod = preMod {
                        steps.append(LiveScrollStep(direction: d.dir, magnitude: mod.mag))
                        i = d.nextIdx
                        continue
                    }
                    // Post-direction modifier handling so live partials accelerate smoothly without double-scrolling
                    if let n = match(["to", "the", "bottom"], at: d.nextIdx) ?? match(["to", "bottom"], at: d.nextIdx) {
                        steps.append(LiveScrollStep(direction: .down, magnitude: .normal))
                        steps.append(LiveScrollStep(direction: .down, magnitude: .extreme))
                        i = n
                        continue
                    }
                    if let n = match(["to", "the", "top"], at: d.nextIdx) ?? match(["to", "top"], at: d.nextIdx) {
                        steps.append(LiveScrollStep(direction: .up, magnitude: .normal))
                        steps.append(LiveScrollStep(direction: .up, magnitude: .extreme))
                        i = n
                        continue
                    }
                    if let postMod = consumeModifier(at: d.nextIdx) {
                        let followedByMore = postMod.nextIdx < words.count
                            && ["more", "again", "further"].contains(words[postMod.nextIdx])
                        if followedByMore {
                            // e.g. "scroll down a little bit more" -> step 0 (.normal) now, leave "a little bit more" for step 1!
                            steps.append(LiveScrollStep(direction: d.dir, magnitude: .normal))
                            i = d.nextIdx
                            continue
                        }
                        switch postMod.mag {
                        case .small:
                            steps.append(LiveScrollStep(direction: d.dir, magnitude: .small))
                        case .normal:
                            steps.append(LiveScrollStep(direction: d.dir, magnitude: .normal))
                        case .large:
                            steps.append(LiveScrollStep(direction: d.dir, magnitude: .normal))
                            steps.append(LiveScrollStep(direction: d.dir, magnitude: .large))
                        case .extreme:
                            steps.append(LiveScrollStep(direction: d.dir, magnitude: .normal))
                            steps.append(LiveScrollStep(direction: d.dir, magnitude: .extreme))
                        }
                        i = postMod.nextIdx
                        continue
                    }
                    steps.append(LiveScrollStep(direction: d.dir, magnitude: .normal))
                    i = d.nextIdx
                    continue
                }

                hasNonScrollRemainder = true
                break
            }

            // 3. Continuation & Scroll-Flow short cues (ONLY when already scrolling or within 10s Scroll Flow!)
            guard (inScrollFlow || !steps.isEmpty), let activeDir = currentDir else {
                hasNonScrollRemainder = true
                break
            }

            if let n = match(["to", "the", "top"], at: i) ?? match(["to", "top"], at: i) ?? match(["all", "the", "way", "up"], at: i) {
                currentDir = .up
                steps.append(LiveScrollStep(direction: .up, magnitude: .extreme))
                i = n
                continue
            }
            if let n = match(["to", "the", "bottom"], at: i) ?? match(["to", "bottom"], at: i) ?? match(["all", "the", "way", "down"], at: i) {
                currentDir = .down
                steps.append(LiveScrollStep(direction: .down, magnitude: .extreme))
                i = n
                continue
            }
            if let n = match(["keep", "going"], at: i) ?? match(["continue"], at: i) {
                steps.append(LiveScrollStep(direction: activeDir, magnitude: .normal))
                i = n
                continue
            }
            if let mod = consumeModifier(at: i) {
                if mod.nextIdx < words.count {
                    let nextWord = words[mod.nextIdx]
                    if ["more", "again", "further"].contains(nextWord) {
                        steps.append(LiveScrollStep(direction: activeDir, magnitude: mod.mag))
                        i = mod.nextIdx + 1
                        continue
                    }
                    if nextWord == "down" {
                        currentDir = .down
                        steps.append(LiveScrollStep(direction: .down, magnitude: mod.mag))
                        i = mod.nextIdx + 1
                        continue
                    }
                    if nextWord == "up" {
                        currentDir = .up
                        steps.append(LiveScrollStep(direction: .up, magnitude: mod.mag))
                        i = mod.nextIdx + 1
                        continue
                    }
                }
                if !steps.isEmpty {
                    if mod.mag == .large || mod.mag == .extreme {
                        steps.append(LiveScrollStep(direction: activeDir, magnitude: mod.mag))
                    }
                    i = mod.nextIdx
                    continue
                }
                hasNonScrollRemainder = true
                break
            }
            if ["more", "again", "further"].contains(words[i]) {
                steps.append(LiveScrollStep(direction: activeDir, magnitude: .normal))
                i += 1
                continue
            }
            if let n = match(["back", "up"], at: i) ?? match(["up"], at: i) {
                currentDir = .up
                if let postMod = consumeModifier(at: n), postMod.mag == .small,
                   !(postMod.nextIdx < words.count && ["more", "again", "further"].contains(words[postMod.nextIdx])) {
                    steps.append(LiveScrollStep(direction: .up, magnitude: .small))
                    i = postMod.nextIdx
                } else {
                    steps.append(LiveScrollStep(direction: .up, magnitude: .normal))
                    i = n
                }
                continue
            }
            if let n = match(["back", "down"], at: i) ?? match(["down"], at: i) {
                currentDir = .down
                if let postMod = consumeModifier(at: n), postMod.mag == .small,
                   !(postMod.nextIdx < words.count && ["more", "again", "further"].contains(words[postMod.nextIdx])) {
                    steps.append(LiveScrollStep(direction: .down, magnitude: .small))
                    i = postMod.nextIdx
                } else {
                    steps.append(LiveScrollStep(direction: .down, magnitude: .normal))
                    i = n
                }
                continue
            }

            hasNonScrollRemainder = true
            break
        }

        guard !steps.isEmpty else { return nil }
        // Something of its own follows a comma, a full stop or an "and".
        let standsAlone = hasNonScrollRemainder && i > 0 && i < words.count
            && ([",", ".", ";", "!", "?"].contains(String(spoken[i - 1].suffix(1))) || ["and", "then"].contains(words[i - 1]))
        return LiveScrollParseResult(steps: steps, isPureScroll: !hasNonScrollRemainder,
                                     rest: standsAlone ? spoken[i...].joined(separator: " ") : nil)
    }

    // MARK: - Live Dictation, Speculative Target, Smart Pause & Wake Word Helpers (Tested)

    /// Recognizes Skydive-style live dictation phrases:
    /// - `"type what's up guys"` -> `LiveDictationMatch(targetBox: nil, body: "what's up guys")`
    /// - `"type in the chat what's up guys"` -> `LiveDictationMatch(targetBox: "chat", body: "what's up guys")`
    public nonisolated static func parseLiveDictation(from rawCommand: String) -> LiveDictationMatch? {
        let trimmed = rawCommand.trimmingCharacters(in: .whitespacesAndNewlines)
        guard trimmed.count >= 6 else { return nil }
        let low = trimmed.lowercased()
        guard !looksLikeThirdPersonOrHypothetical(low) else { return nil }

        // Never hijack multi-action commands ("type hello and click send" -> let orchestrator handle both)
        let actionChainingCues = [" and click ", " and press ", " and hit ", " and open ", " then click ", " then press "]
        if actionChainingCues.contains(where: { low.contains($0) }) { return nil }

        // Strip optional polite prefix
        var work = trimmed
        for prefix in ["please ", "can you "] {
            if work.lowercased().hasPrefix(prefix) {
                work = String(work.dropFirst(prefix.count))
                break
            }
        }

        let workLow = work.lowercased()
        // Pattern 1: "type/say/write/dictate in(to) [the] <known box noun> <body...>"
        let targetedLead: String?
        if workLow.hasPrefix("type in ") { targetedLead = "type in " }
        else if workLow.hasPrefix("type into ") { targetedLead = "type into " }
        else if workLow.hasPrefix("write in ") { targetedLead = "write in " }
        else if workLow.hasPrefix("say in ") { targetedLead = "say in " }
        else if workLow.hasPrefix("dictate in ") { targetedLead = "dictate in " }
        else { targetedLead = nil }

        if let lead = targetedLead {
            var afterLead = String(work.dropFirst(lead.count)).trimmingCharacters(in: .whitespaces)
            if afterLead.lowercased().hasPrefix("the ") {
                afterLead = String(afterLead.dropFirst(4))
            }
            let afterLow = afterLead.lowercased()
            // Longest box noun match first ("chat box" before "chat", "search bar" before "search")
            for noun in liveDictationBoxNouns.sorted(by: { $0.count > $1.count }) {
                if afterLow.hasPrefix(noun + " ") {
                    let body = String(afterLead.dropFirst(noun.count + 1))
                        .trimmingCharacters(in: .whitespaces)
                    if !body.isEmpty {
                        return LiveDictationMatch(targetBox: noun, body: body)
                    }
                }
            }
            return nil
        }

        // Pattern 2: plain "type <body...>" or "dictate <body...>"
        for lead in ["type ", "dictate "] {
            if workLow.hasPrefix(lead) {
                let body = String(work.dropFirst(lead.count)).trimmingCharacters(in: .whitespaces)
                if !body.isEmpty {
                    return LiveDictationMatch(targetBox: nil, body: body)
                }
            }
        }
        return nil
    }

    private nonisolated static let appsByName: [String: String] = [
        "whatsapp": "WhatsApp",
        "whats app": "WhatsApp",
        "brave": "Brave Browser",
        "brave browser": "Brave Browser",
        "chrome": "Google Chrome",
        "google chrome": "Google Chrome",
        "safari": "Safari",
        "arc": "Arc",
        "slack": "Slack",
        "discord": "Discord",
        "spotify": "Spotify",
        "notes": "Notes",
        "mail": "Mail",
        "messages": "Messages",
        "imessage": "Messages",
        "finder": "Finder",
        "figma": "Figma",
        "notion": "Notion",
        "telegram": "Telegram",
        "vscode": "Visual Studio Code",
        "vs code": "Visual Studio Code"
    ]
    /// What the apps that open at once are called.
    nonisolated static let instantApps = appsByName.keys.sorted()

    /// Resolve a clean website name, explicit public domain, or app name into a safe `SpeculativeTarget`.
    /// Shared by BOTH mid-speech pre-launch AND Tier-0 `open <site/app>` (~25 ms, $0)!
    public nonisolated static func resolveSiteOrAppTarget(for rawName: String) -> SpeculativeTarget? {
        let edgeTrim = CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn: ".!?,;:"))
        let rawTarget = rawName.lowercased().trimmingCharacters(in: edgeTrim)
        guard !rawTarget.isEmpty else { return nil }

        let urlMap: [String: (String, String)] = [
            "x": ("https://x.com", "X"),
            "twitter": ("https://x.com", "X"),
            "x.com": ("https://x.com", "X"),
            "youtube": ("https://youtube.com", "YouTube"),
            "gmail": ("https://mail.google.com", "Gmail"),
            "github": ("https://github.com", "GitHub"),
            "reddit": ("https://reddit.com", "Reddit"),
            "linkedin": ("https://linkedin.com", "LinkedIn"),
            "chatgpt": ("https://chatgpt.com", "ChatGPT"),
            "claude": ("https://claude.ai", "Claude"),
            "google": ("https://google.com", "Google"),
            "calendar": ("https://calendar.google.com", "Google Calendar"),
            "google calendar": ("https://calendar.google.com", "Google Calendar"),
            "crazygames": ("https://www.crazygames.com", "CrazyGames"),
            "crazy games": ("https://www.crazygames.com", "CrazyGames"),
            "twitch": ("https://www.twitch.tv", "Twitch"),
            "netflix": ("https://www.netflix.com", "Netflix"),
            "amazon": ("https://www.amazon.com", "Amazon"),
            "instagram": ("https://www.instagram.com", "Instagram"),
            "wikipedia": ("https://en.wikipedia.org", "Wikipedia"),
            "linear": ("https://linear.app", "Linear"),
            "vercel": ("https://vercel.com", "Vercel"),
            "stripe": ("https://dashboard.stripe.com", "Stripe"),
            "google docs": ("https://docs.google.com", "Google Docs"),
            "google drive": ("https://drive.google.com", "Google Drive"),
            "google sheets": ("https://sheets.google.com", "Google Sheets")
        ]
        if let hit = urlMap[rawTarget] {
            return .url(hit.0, label: hit.1)
        }

        // Explicit safe public domain names (e.g. "poki.com", "openai.com", "chess dot com")
        let compactDomain = rawTarget
            .replacingOccurrences(of: " dot ", with: ".")
            .replacingOccurrences(of: " ", with: "")
        let safeTLDs = [".com", ".ai", ".io", ".org", ".dev", ".app", ".gg", ".tv", ".co", ".net"]
        if safeTLDs.contains(where: { compactDomain.hasSuffix($0) }),
           compactDomain.allSatisfy({ $0.isLetter || $0.isNumber || $0 == "." || $0 == "-" }),
           let parsed = URL(string: "https://\(compactDomain)"),
           WebSearchEngine.isSafePublicHTTPURL(parsed) {
            return .url("https://\(compactDomain)", label: compactDomain)
        }

        if let appName = appsByName[rawTarget] {
            return .app(appName)
        }
        return nil
    }

    private struct STTRegex: @unchecked Sendable {
        let regex: NSRegularExpression
    }

    private nonisolated static let speculativeMultiRegex: STTRegex? = (try? NSRegularExpression(
        pattern: #"^(?:please\s+|can you\s+|could you\s+|would you\s+|i want you to\s+)?(?:open up|open|go onto|go on|go to|head to|navigate to|take me to|switch to|pull up|bring up|launch|start|visit|get on)\s+(?:the\s+|my\s+)?([a-z0-9 .]{1,24}?)\s+(?:and|then|to|so)\b"#
    )).map(STTRegex.init)
    /// The name may have two words, and the second may still be on its way ("google doc..."): the group never settles for
    /// the first one until a third word has begun.
    private nonisolated static let speculativeDirectRegex: STTRegex? = (try? NSRegularExpression(
        pattern: #"^(?:please\s+|can you\s+|could you\s+|would you\s+|i want you to\s+)?(?:open up|open|go onto|go on|go to|head to|navigate to|take me to|switch to|pull up|bring up|launch|start|visit|get on)\s+(?:the\s+|my\s+)?((?>[a-z0-9.\-]+(?:\s+[a-z0-9.\-]+)?))\s+\S+"#
    )).map(STTRegex.init)

    /// Gates mid-speech speculative pre-opening so low-confidence Earlybird partial drafts (e.g. "no..." -> "Notes")
    /// don't jump focus away before the user finishes speaking. Returns `true` when Earlybird is not active (`nil`).
    public nonisolated static func isEarlybirdConfidentForSpeculativePreOpen(_ update: EarlybirdUpdate?) -> Bool {
        guard let update else { return true }
        let tail = update.words.suffix(2)
        guard tail.count >= 2 else { return false }
        return tail.allSatisfy { $0.confidence >= 0.80 }
    }

    /// What to open while the user is still speaking. "My messages" with a website in front may be that site's own, so
    /// nothing opens until the model has looked.
    private static func targetToPreOpen(in partialCommand: String) -> SpeculativeTarget? {
        // "...then open chess.com" may be a step of the skill the user is describing.
        guard !SkillAssistant.shared.isDescribing(partialCommand) else { return nil }
        // "Switch back to Claude and": an open window that goes by the name comes before the site of that name.
        if let rest = WindowSwitch.rest(of: partialCommand) {
            guard !looksLikeThirdPersonOrHypothetical(partialCommand), let open = OpenWindowsNow.shared.current() else { return nil }
            let front = NSWorkspace.shared.frontmostApplication?.processIdentifier
            if let match = WindowSwitch.window(in: partialCommand, open: open, front: front, isOver: false) {
                // It may be wanted later, which `getReadyEarly` asks about. And a tab may be meant, which is shown at the end.
                let isTab = WindowSwitch.tab(in: partialCommand, besides: match, tabs: OpenWindowsNow.shared.tabs, seen: PreviousApp.shared.seen) != nil
                return match.next == .unclear || isTab ? nil : target(match)
            }
            // It may still be one: "Claude" of "Claude Code".
            if WindowSwitch.window(in: partialCommand, open: open, front: front, isOver: true) != nil { return nil }
            return extractSpeculativeTarget(from: "switch to " + rest)
        }
        guard let target = extractSpeculativeTarget(from: partialCommand) else { return nil }
        let isPartOfPage = SpokenPlaces.partOfPage(in: partialCommand) != nil
            && SafetyGate.isBrowserApp(NSWorkspace.shared.frontmostApplication?.localizedName ?? "")
        return isPartOfPage ? nil : target
    }

    private static func target(_ match: WindowSwitch.Match) -> SpeculativeTarget {
        match.isApp ? .app(match.window.appName) : .window(id: match.window.windowID, name: match.name, app: match.window.appName)
    }

    /// Detects a safe, unambiguous leading navigation phrase while the user is still mid-sentence
    /// (e.g. "open X and check my latest post", "go to YouTube", "open poki.com and play...").
    public nonisolated static func extractSpeculativeTarget(from partialCommand: String) -> SpeculativeTarget? {
        let low = partialCommand.lowercased().trimmingCharacters(in: .whitespacesAndNewlines)
        guard low.count >= 6, !looksLikeThirdPersonOrHypothetical(low) else { return nil }
        let nsLow = low as NSString
        let fullRange = NSRange(location: 0, length: nsLow.length)

        // 1. Multi-clause lead ("open X and ...", "go onto WhatsApp and ...", "pull up YouTube and ...")
        if let rx = Self.speculativeMultiRegex?.regex,
           let match = rx.firstMatch(in: low, range: fullRange),
           match.numberOfRanges >= 2 {
            let rawTarget = nsLow.substring(with: match.range(at: 1))
            if let resolved = resolveSiteOrAppTarget(for: rawTarget) {
                return resolved
            }
        }

        // 2. Also pre-open known site/app ONLY once followed by a continuation word (e.g. "pull up youtube search...")
        // Standalone "open youtube" stays fast via Tier-0 (~25 ms) without prematurely pulling browser focus mid-sentence!
        if let rx = Self.speculativeDirectRegex?.regex,
           let match = rx.firstMatch(in: low, range: fullRange),
           match.numberOfRanges >= 2 {
            let candidate = nsLow.substring(with: match.range(at: 1))
            if let resolved = resolveSiteOrAppTarget(for: candidate) {
                return resolved
            }
            // Try first single word if 2-word phrase wasn't a compound name ("youtube search" -> "youtube"),
            // but skip compound Google sub-products ("google flights" -> don't prematurely open google.com).
            let googleSubProducts: Set<String> = [
                "flights", "maps", "docs", "sheets", "slides", "drive", "calendar",
                "meet", "mail", "translate", "scholar", "news", "photos", "keep",
                "store", "tv", "music", "books", "pay", "cloud", "classroom", "finance"
            ]
            let parts = candidate.split(separator: " ").map(String.init)
            if let firstWord = parts.first,
               !(firstWord == "google" && parts.count >= 2 && googleSubProducts.contains(parts[1])),
               let resolved = resolveSiteOrAppTarget(for: firstWord) {
                return resolved
            }
        }
        return nil
    }

    public nonisolated static func looksLikeThirdPersonOrHypothetical(_ text: String) -> Bool {
        let low = text.lowercased()
        let cues = [
            "if i say", "if you say", "when i say", "when you say",
            "when the user says", "if someone says", "if you tell",
            "if i tell", "when i tell", "like if i", "for example",
            "it will stop", "it stops", "it should stop", "it'll stop",
            "talking about", "telling it to", "suppose i say"
        ]
        return cues.contains { low.contains($0) }
    }

    /// True ONLY when a stop/abort word is standalone (e.g. `"stop"`, `"please stop now"`, `"jarvis abort"`)
    /// or utterance-final — NEVER matching UI target phrases like `"click the stop button"` or negations like `"don't stop"`.
    public nonisolated static func isExplicitStopIntent(_ text: String, wakeWord: String = "jarvis") -> Bool {
        let trimChars = CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters)
        let trimmed = text.trimmingCharacters(in: trimChars)
        guard !trimmed.isEmpty, !looksLikeThirdPersonOrHypothetical(trimmed) else { return false }

        let stripped = stripLeadingWakeWord(in: trimmed, wakeWord: wakeWord) ?? trimmed
        let words = stripped.lowercased()
            .split { !$0.isLetter && $0 != "'" }
            .map(String.init)
            .filter { !$0.isEmpty }
        guard !words.isEmpty else { return false }

        let wakeLow = wakeWord.lowercased().trimmingCharacters(in: .whitespacesAndNewlines)
        let trailingFillers: Set<String> = ["now", "please", "immediately", "right", "it", wakeLow, "jarvis"]
        var core = words
        while let last = core.last, core.count > 1,
              (trailingFillers.contains(last) || matchesWakeToken(last, wakeWord: wakeWord)) {
            core.removeLast()
        }
        guard let finalWord = core.last, stopWords.contains(finalWord) else {
            return false
        }
        if core.count >= 2 {
            let prev = core[core.count - 2]
            let blockedPredecessors: Set<String> = [
                "don't", "dont", "not", "never", "without",
                "the", "a", "that", "this", "click", "press", "hit", "tap", "push"
            ]
            if blockedPredecessors.contains(prev) { return false }
            if core.count >= 3 && core[core.count - 3] == "do" && prev == "not" { return false }
        }
        return true
    }

    /// Fallback silence timer (when ambient room noise keeps VAD open):
    /// 2500 ms where people pause and go on (`VoiceEndpointPolicy.endsOnMidThoughtPause`),
    /// 1100 ms on short 1–3 word clauses, 850 ms on complete sentences.
    public nonisolated static func recommendedSilenceMs(for partialCommand: String) -> UInt64 {
        UInt64(max(0, VoiceEndpointPolicy.fallbackSilenceMs(for: partialCommand)))
    }

    /// Guard against clipped audio buffers: never let a post-VAD Parakeet/OpenAI pass silently discard
    /// the first half of a multi-word command that Apple Speech already captured completely.
    public nonisolated static func selectBestRefinedTranscript(
        apple: String,
        refined: String
    ) -> (text: String, usedRefined: Bool) {
        let trimmedRefined = refined.trimmingCharacters(in: .whitespacesAndNewlines)
        let trimmedApple = apple.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmedRefined.isEmpty else { return (trimmedApple, false) }
        guard !trimmedApple.isEmpty else { return (trimmedRefined, true) }

        let appleWords = trimmedApple.split(whereSeparator: { $0.isWhitespace })
        let refinedWords = trimmedRefined.split(whereSeparator: { $0.isWhitespace })

        // If Apple captured a substantial command (>= 5 words) and refined dropped > 35% of the words,
        // the PCM snapshot almost certainly clipped the beginning of the utterance — keep Apple's full command!
        if appleWords.count >= 5 && Double(refinedWords.count) < Double(appleWords.count) * 0.65 {
            return (trimmedApple, false)
        }
        return (trimmedRefined, true)
    }

    private nonisolated static var trivialOpenNoiseWords: Set<String> { VoiceLexicon.active.fillerWords }

    /// Detects small-model ASR silence/noise repetition loops (e.g. `"But I'm not. I'm not. I'm not. I'm not."`)
    /// so Earlybird noise loops never burn LLM turns. A loop is most of what was heard: somebody who gets stuck on a word
    /// in the middle of a long sentence is no loop.
    public nonisolated static func looksLikeASRHallucinationLoop(_ raw: String) -> Bool {
        let words = raw
            .lowercased()
            .split { !$0.isLetter && !$0.isNumber && $0 != "'" }
            .map(String.init)
            .filter { !$0.isEmpty }
        guard words.count >= 4 else { return false }

        // Check for any 1..4-word n-gram repeating >= 3 times consecutively
        for gramLen in 1...4 {
            let needed = gramLen * ((gramLen == 1) ? 4 : 3)
            var i = 0
            while i + needed <= words.count {
                let slice = words[i..<(i + gramLen)]
                var pos = i + gramLen
                while pos + gramLen <= words.count && words[pos..<(pos + gramLen)].elementsEqual(slice) { pos += gramLen }
                if pos - i >= needed, (pos - i) * 2 >= words.count { return true }
                i += 1
            }
        }
        return false
    }

    /// Filters tiny 1-word open-mic breath/filler noise, bare wake-word fragments, or ASR hallucination loops
    /// locally at $0 so they never burn an LLM turn or falsely steer an active job.
    ///
    /// While one of Benson's own questions is on screen (`allowShortAnswers`), one-word replies such as
    /// "yes", "no" or "okay" are answers and pass through.
    public nonisolated static func isTrivialOpenSessionNoise(
        _ raw: String,
        wakeWord: String = "benson",
        allowShortAnswers: Bool = ShortAnswerWindow.isOpenNow
    ) -> Bool {
        if looksLikeASRHallucinationLoop(raw) { return true }
        if allowShortAnswers && ShortAnswerWindow.isShortAnswer(raw) { return false }
        let trimChars = CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters)
        let cleaned = raw.lowercased().trimmingCharacters(in: trimChars)
        guard !cleaned.isEmpty else { return true }
        let words = cleaned.split(whereSeparator: { $0.isWhitespace }).map(String.init)
        guard !words.isEmpty else { return true }
        if words.count == 1 {
            let w = words[0]
            if w.count <= 2 { return true }
            if trivialOpenNoiseWords.contains(w) { return true }
            if matchesWakeToken(w, wakeWord: wakeWord) { return true }
        }
        if words.allSatisfy({ trivialOpenNoiseWords.contains($0) }) {
            return true
        }
        return false
    }

    /// The same for a running task, where "no", "yes" and "wait" are no noise but an answer or a correction. The name alone
    /// says nothing yet.
    nonisolated static func isNoiseMidTask(_ said: String, wakeWord: String) -> Bool {
        guard isTrivialOpenSessionNoise(said, wakeWord: wakeWord) else { return false }
        let word = said.lowercased().trimmingCharacters(in: .whitespacesAndNewlines.union(.punctuationCharacters))
        return matchesWakeToken(word, wakeWord: wakeWord) || !VoiceHoldPolicy.isShortCorrection(said, wakeWord: wakeWord)
    }

    public nonisolated static func normalizeForTimerComparison(_ text: String) -> String {
        text.lowercased().filter { $0.isLetter || $0.isNumber || $0 == " " }
            .split(separator: " ")
            .joined(separator: " ")
    }

    public nonisolated static func extractActiveCommand(
        fullText: String,
        wakeWord: String,
        capturedViaWakeWord: Bool,
        baseline: String
    ) -> String {
        if capturedViaWakeWord {
            if let afterWake = extractAfterWakeWord(in: fullText, wakeWord: wakeWord) {
                return afterWake
            }
        }
        let delta = said(in: fullText, after: baseline)
        guard !capturedViaWakeWord, let afterName = afterLeadingName(in: delta, wakeWord: wakeWord), !afterName.isEmpty else { return delta }
        return afterName
    }

    /// What was said since the capture began.
    nonisolated static func said(in fullText: String, after baseline: String) -> String {
        let isLonger = !baseline.isEmpty && fullText.lowercased().hasPrefix(baseline.lowercased())
        return (isLonger ? String(fullText.dropFirst(baseline.count)) : fullText)
            .trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters))
    }

    /// What follows Benson's name when it opens the sentence, after no more than a "hey" or "okay". Empty when nothing
    /// follows, nil when the name is not there. A listening Benson takes the name off only here: further in it belongs to
    /// what was said ("tell him Benson wrote this while I was out"), and the model reads all of it.
    nonisolated static func afterLeadingName(in text: String, wakeWord: String) -> String? {
        if let name = addressingWakeRange(in: text, wakeWord: wakeWord, leadingOnly: true) {
            return String(text[name.upperBound...]).trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters))
        }
        return stripLeadingWakeWord(in: text, wakeWord: wakeWord)
    }

    /// Unified canonical wake-word variants shared across Apple Speech, Earlybird, and Cloud STT.
    public nonisolated static func wakeWordVariants(for wakeWord: String) -> [String] {
        let base = wakeWord.lowercased().trimmingCharacters(in: .whitespacesAndNewlines)
        if let curated = VoiceLexicon.active.wake.variants[base] {
            return curated
        }
        guard !base.isEmpty else { return [] }
        return [base]
    }

    /// Extra phonetic near-misses stripped ONLY after a wake-word capture is already confirmed
    /// (shared by Earlybird confidence skipping & Cloud/Parakeet transcript cleanup without causing open-air false wakes).
    public nonisolated static func phoneticWakeNearMisses(for wakeWord: String) -> [String] {
        let base = wakeWord.lowercased().trimmingCharacters(in: .whitespacesAndNewlines)
        return VoiceLexicon.active.wake.nearMisses[base] ?? []
    }

    // MARK: - Universal Phonetic + Fuzzy Wake-Word Matcher (Works for ANY Custom Name!)

    private nonisolated static var fuzzyBlockedCommonWords: Set<String> { VoiceLexicon.active.fuzzyBlockedWords }

    nonisolated static func normalizeWakeLetters(_ raw: String) -> String {
        var s = raw.lowercased().trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters))
        if s.hasSuffix("'s") || s.hasSuffix("’s") {
            s = String(s.dropLast(2))
        }
        return String(s.filter { $0 >= "a" && $0 <= "z" })
    }

    /// Metaphone-inspired English phonetic skeleton (preserves vowel onset, collapses silent/double letters & digraphs)
    /// so any custom wake word matches natural STT misspellings (e.g. `"Eleanor"` <-> `"elinor"`/`"ellenor"`/`"elenore"`,
    /// `"Jarvis"` <-> `"jovis"`/`"gervis"`, `"Alfred"` <-> `"alfrid"`, `"Sophie"` <-> `"sofi"`).
    public nonisolated static func phoneticCode(_ rawWord: String) -> String {
        let word = normalizeWakeLetters(rawWord)
        let chars = Array(word)
        let n = chars.count
        guard n > 0 else { return "" }

        func isVowel(_ ch: Character) -> Bool {
            ch == "a" || ch == "e" || ch == "i" || ch == "o" || ch == "u" || ch == "y"
        }

        var out: [Character] = []
        out.reserveCapacity(n)
        func emit(_ ch: Character) {
            if out.last != ch {
                out.append(ch)
            }
        }

        var i = 0
        if isVowel(chars[0]) {
            emit("a")
            i = 1
        } else if n >= 2 {
            let a = chars[0], b = chars[1]
            if (a == "k" && b == "n") || (a == "g" && b == "n") {
                emit("n"); i = 2
            } else if a == "w" && b == "r" {
                emit("r"); i = 2
            } else if a == "p" && b == "s" {
                emit("s"); i = 2
            }
        }

        while i < n {
            let c = chars[i]
            let next: Character? = (i + 1 < n) ? chars[i + 1] : nil
            let prev: Character? = (i > 0) ? chars[i - 1] : nil
            if isVowel(c) {
                i += 1
                continue
            }
            switch c {
            case "p":
                if next == "h" { emit("f"); i += 2 } else { emit("p"); i += 1 }
            case "c":
                if next == "h" {
                    let afterH: Character? = (i + 2 < n) ? chars[i + 2] : nil
                    if afterH == "l" || afterH == "r" { emit("k") } else { emit("j") }
                    i += 2
                } else if next == "k" {
                    emit("k"); i += 2
                } else if next == "e" || next == "i" || next == "y" {
                    emit("s"); i += 1
                } else {
                    emit("k"); i += 1
                }
            case "s":
                if next == "h" { emit("x"); i += 2 } else { emit("s"); i += 1 }
            case "t":
                if next == "h" { emit("0"); i += 2 } else { emit("t"); i += 1 }
            case "g":
                if next == "h" {
                    i += 2
                } else if next == "e" || next == "i" || next == "y" {
                    emit("j"); i += 1
                } else {
                    emit("g"); i += 1
                }
            case "d":
                if next == "g", i + 2 < n, (chars[i + 2] == "e" || chars[i + 2] == "i" || chars[i + 2] == "y") {
                    emit("j"); i += 2
                } else {
                    emit("d"); i += 1
                }
            case "w":
                if next == "h" {
                    emit("w"); i += 2
                } else if let nx = next, isVowel(nx) {
                    emit("w"); i += 1
                } else {
                    i += 1
                }
            case "h":
                if i == 0 || (prev.map { !isVowel($0) } == true && next.map(isVowel) == true) {
                    emit("h")
                }
                i += 1
            case "z":
                emit("s"); i += 1
            case "q":
                emit("k"); i += 1
            case "x":
                emit("k"); emit("s"); i += 1
            default:
                emit(c); i += 1
            }
        }
        return String(out)
    }

    private nonisolated static func initialSoundClass(_ letters: String) -> Character? {
        let code = phoneticCode(letters)
        guard let first = code.first else { return nil }
        switch first {
        case "b", "p": return "b"
        case "f", "v": return "f"
        case "j", "x": return "j"
        default: return first
        }
    }

    /// Optimal String Alignment (Damerau-Levenshtein) edit distance supporting single-character insertions,
    /// deletions, substitutions, and adjacent transpositions.
    public nonisolated static func damerauLevenshtein(_ lhs: String, _ rhs: String) -> Int {
        let a = Array(lhs)
        let b = Array(rhs)
        let m = a.count
        let n = b.count
        if m == 0 { return n }
        if n == 0 { return m }

        var d = Array(repeating: Array(repeating: 0, count: n + 1), count: m + 1)
        for i in 0...m { d[i][0] = i }
        for j in 0...n { d[0][j] = j }

        for i in 1...m {
            for j in 1...n {
                let cost = (a[i - 1] == b[j - 1]) ? 0 : 1
                var best = min(
                    d[i - 1][j] + 1,
                    min(d[i][j - 1] + 1, d[i - 1][j - 1] + cost)
                )
                if i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1] {
                    best = min(best, d[i - 2][j - 2] + 1)
                }
                d[i][j] = best
            }
        }
        return d[m][n]
    }

    /// Universal single-token wake-word matcher: exact match + curated variants + phonetic skeleton + bounded edit distance.
    /// Safe against common English false positives (`"jar"`, `"service"`, `"nervous"`, `"another"`, `"earlier"`, `"error"`).
    public nonisolated static func matchesWakeToken(
        _ rawCandidate: String,
        wakeWord: String,
        includeNearMisses: Bool = false,
        requireExactPhonetic: Bool = false
    ) -> Bool {
        let trimChars = CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters)
        let candLow = rawCandidate.lowercased().trimmingCharacters(in: trimChars)
        let wakeLow = wakeWord.lowercased().trimmingCharacters(in: trimChars)
        guard !candLow.isEmpty, !wakeLow.isEmpty else { return false }

        if candLow == wakeLow { return true }

        // Curated exact aliases (e.g. "jarvis" variants)
        if wakeWordVariants(for: wakeLow).contains(candLow) {
            return true
        }
        if phoneticWakeNearMisses(for: wakeLow).contains(candLow) {
            return includeNearMisses
        }

        let cand = normalizeWakeLetters(candLow)
        let target = normalizeWakeLetters(wakeLow)
        guard !cand.isEmpty, !target.isEmpty else { return false }
        if cand == target { return true }

        // Require >= 4 letters for fuzzy matching so short wake words ("Hal", "Max") never false-wake on everyday words
        guard target.count >= 4, cand.count >= 3 else { return false }
        if fuzzyBlockedCommonWords.contains(cand) { return false }

        let maxLenDiff = max(2, target.count / 3)
        guard abs(cand.count - target.count) <= maxLenDiff else { return false }

        // Initial sound class must align ("service"/"nervous" never match "jarvis"; "cleaner" never matches "eleanor")
        guard initialSoundClass(cand) == initialSoundClass(target) else { return false }

        let pCand = phoneticCode(cand)
        let pTarget = phoneticCode(target)
        let rawDist = damerauLevenshtein(cand, target)

        // Case 1: Identical phonetic skeleton (e.g. "eleanor" <-> "elinor"/"ellenor"/"elenore", "alfred" <-> "alfrid")
        if pCand == pTarget {
            let maxRaw = (target.count >= 5) ? 3 : 1
            return rawDist <= maxRaw
        }
        if requireExactPhonetic {
            return false
        }

        // Case 2: 1-edit phonetic skeleton on longer names >= 5 letters (e.g. "jarvis" <-> "jovis"/"javis", "athena" <-> "atena")
        if target.count >= 5, pTarget.count >= 3, pCand.count >= 2 {
            let pDist = damerauLevenshtein(pCand, pTarget)
            if pDist == 1 && rawDist <= 2 {
                return true
            }
        }
        return false
    }

    nonisolated static func tokenizeWithRanges(_ text: String) -> [(text: String, range: Range<String.Index>)] {
        var tokens: [(String, Range<String.Index>)] = []
        var idx = text.startIndex
        while idx < text.endIndex {
            while idx < text.endIndex && !(text[idx].isLetter || text[idx].isNumber) {
                idx = text.index(after: idx)
            }
            guard idx < text.endIndex else { break }
            let start = idx
            while idx < text.endIndex {
                let ch = text[idx]
                if ch.isLetter || ch.isNumber {
                    idx = text.index(after: idx)
                } else if (ch == "'" || ch == "’"),
                          text.index(after: idx) < text.endIndex,
                          text[text.index(after: idx)].isLetter {
                    idx = text.index(after: idx)
                } else {
                    break
                }
            }
            tokens.append((String(text[start..<idx]), start..<idx))
        }
        return tokens
    }

    private nonisolated static var wakeVocativeGreetings: Set<String> { VoiceLexicon.active.vocativeGreetings }
    private nonisolated static var wakeCoreActionVerbs: Set<String> { VoiceLexicon.active.coreActionVerbs }
    private nonisolated static var wakePoliteModalStarters: Set<String> { VoiceLexicon.active.politeModalStarters }

    nonisolated static func findWakeMatchRanges(
        in transcript: String,
        wakeWord: String,
        includeNearMisses: Bool = false
    ) -> [Range<String.Index>] {
        let wakeTokens = wakeWord
            .lowercased()
            .split(whereSeparator: { $0.isWhitespace })
            .map(String.init)
            .filter { !$0.isEmpty }
        guard !wakeTokens.isEmpty else { return [] }

        let tokens = tokenizeWithRanges(transcript)
        guard !tokens.isEmpty else { return [] }

        func isInlineGap(_ start: String.Index, _ end: String.Index) -> Bool {
            guard start <= end else { return false }
            return !transcript[start..<end].contains(where: { $0 == "." || $0 == "!" || $0 == "?" || $0 == "\n" || $0 == ";" })
        }

        func hasGatedNearMissContext(startIdx: Int, endIdx: Int) -> Bool {
            if startIdx > 0, isInlineGap(tokens[startIdx - 1].range.upperBound, tokens[startIdx].range.lowerBound) {
                let prevNorm = normalizeWakeLetters(tokens[startIdx - 1].text)
                if wakeVocativeGreetings.contains(prevNorm) {
                    return true
                }
            }
            if endIdx + 1 < tokens.count, isInlineGap(tokens[endIdx].range.upperBound, tokens[endIdx + 1].range.lowerBound) {
                let nextNorm = normalizeWakeLetters(tokens[endIdx + 1].text)
                if wakeCoreActionVerbs.contains(nextNorm) {
                    return true
                }
                if wakePoliteModalStarters.contains(nextNorm),
                   endIdx + 2 < tokens.count,
                   isInlineGap(tokens[endIdx + 1].range.upperBound, tokens[endIdx + 2].range.lowerBound),
                   normalizeWakeLetters(tokens[endIdx + 2].text) == "you" {
                    return true
                }
            }
            return false
        }

        var byStart: [String.Index: Range<String.Index>] = [:]
        func record(_ range: Range<String.Index>) {
            if let existing = byStart[range.lowerBound] {
                if range.upperBound > existing.upperBound {
                    byStart[range.lowerBound] = range
                }
            } else {
                byStart[range.lowerBound] = range
            }
        }

        if wakeTokens.count == 1 {
            let target = wakeTokens[0]
            let targetLetters = normalizeWakeLetters(target)
            for i in 0..<tokens.count {
                let allowNearMiss = includeNearMisses || hasGatedNearMissContext(startIdx: i, endIdx: i)
                if matchesWakeToken(tokens[i].text, wakeWord: target, includeNearMisses: allowNearMiss) {
                    record(tokens[i].range)
                }
                // Split-word STT support for >= 6-letter wake words ("ella nor" -> "Eleanor", "jar vis" -> "Jarvis")
                if i + 1 < tokens.count, targetLetters.count >= 6 {
                    let leftLetters = normalizeWakeLetters(tokens[i].text)
                    let rightLetters = normalizeWakeLetters(tokens[i + 1].text)
                    let gap = transcript[tokens[i].range.upperBound..<tokens[i + 1].range.lowerBound]
                    let gapClean = gap.allSatisfy { $0.isWhitespace || $0 == "-" }
                    if gapClean, leftLetters.count >= 2, rightLetters.count >= 2 {
                        let joined = leftLetters + rightLetters
                        if damerauLevenshtein(joined, targetLetters) <= 2,
                           matchesWakeToken(joined, wakeWord: target, includeNearMisses: false, requireExactPhonetic: true) {
                            record(tokens[i].range.lowerBound..<tokens[i + 1].range.upperBound)
                        }
                    }
                }
            }
        } else {
            // Multi-word custom wake word (e.g. "Hey Eleanor") — match every word phonetically in sequence!
            let k = wakeTokens.count
            if tokens.count >= k {
                for i in 0...(tokens.count - k) {
                    let allowTailNearMiss = includeNearMisses || hasGatedNearMissContext(startIdx: i + k - 1, endIdx: i + k - 1)
                    var allMatch = true
                    for j in 0..<k {
                        let allowTokNearMiss = (j == k - 1) ? allowTailNearMiss : includeNearMisses
                        if !matchesWakeToken(tokens[i + j].text, wakeWord: wakeTokens[j], includeNearMisses: allowTokNearMiss) {
                            allMatch = false
                            break
                        }
                    }
                    if allMatch {
                        record(tokens[i].range.lowerBound..<tokens[i + k - 1].range.upperBound)
                    }
                }
            }
        }

        return byStart.values.sorted { $0.lowerBound < $1.lowerBound }
    }

    /// Strip a wake word ONLY if it appears at the very beginning of `transcript` (e.g. `"Hey Jarvis, open X"`, `"Elinor open Safari"`).
    public nonisolated static func stripLeadingWakeWord(in transcript: String, wakeWord: String) -> String? {
        let trimmed = transcript.trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters))
        guard !trimmed.isEmpty else { return nil }
        // A wake phrase that itself starts with a greeting ("hey benson") must be matched whole first.
        if let first = findWakeMatchRanges(in: trimmed, wakeWord: wakeWord).first, first.lowerBound == trimmed.startIndex {
            return String(trimmed[first.upperBound...])
                .trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters))
        }
        var work = trimmed
        for greeting in ["hey ", "hi ", "ok ", "okay ", "yo "] {
            if work.lowercased().hasPrefix(greeting) {
                work = String(work.dropFirst(greeting.count)).trimmingCharacters(in: .whitespaces)
                break
            }
        }
        let matches = findWakeMatchRanges(in: work, wakeWord: wakeWord)
        if let first = matches.first, first.lowerBound == work.startIndex {
            return String(work[first.upperBound...])
                .trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters))
        }
        return nil
    }

    /// The wake phrase that addresses Benson in a transcript of a wake-word capture, as the text cleanup sees it
    /// (`TranscriptHelpers.cleanRefinedTranscript`): a leading one (after an optional greeting, near misses such as
    /// "Bensen" or "Benes" included because the wake word was already heard), else the last direct address that
    /// still has words after it. Nil when Benson is not addressed, or nothing follows.
    public nonisolated static func addressingWakeRange(
        in transcript: String,
        wakeWord: String,
        leadingOnly: Bool = false
    ) -> Range<String.Index>? {
        let edge = CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters)
        func hasWordsAfter(_ range: Range<String.Index>) -> Bool {
            !transcript[range.upperBound...].trimmingCharacters(in: edge).isEmpty
        }
        let tokens = tokenizeWithRanges(transcript)
        guard let first = tokens.first else { return nil }
        // Near misses ("Bensen", "Benes") only when the wake word was already heard (a wake-word capture).
        let matches = findWakeMatchRanges(in: transcript, wakeWord: wakeWord, includeNearMisses: !leadingOnly)
        if let lead = matches.first(where: { $0.lowerBound == first.range.lowerBound }), hasWordsAfter(lead) {
            return lead
        }
        let greetings: Set<String> = ["hey", "hi", "ok", "okay", "yo", "um", "uh", "oh", "so"]
        if tokens.count >= 2, greetings.contains(first.text.lowercased()),
           let lead = matches.first(where: { $0.lowerBound == tokens[1].range.lowerBound }), hasWordsAfter(lead) {
            return lead
        }
        if leadingOnly { return nil }
        return directAddressWakeRange(in: transcript, wakeWord: wakeWord, requireNonEmptyRemainder: true, wholeUtterance: true)
    }

    /// True when the name at `range` belongs to a command that has already begun ("send Sam a message saying, um,
    /// Benson's working again"): nothing before it is side talk. A new sentence, or a command right after the name,
    /// still addresses Benson.
    nonisolated static func isNamedInsideCommand(_ range: Range<String.Index>, of utterance: String) -> Bool {
        let lexicon = VoiceLexicon.active
        func words(_ s: Substring) -> [String] {
            s.lowercased().split { !$0.isLetter && $0 != "'" && $0 != "\u{2019}" }.map(String.init)
        }
        func beginsCommand(_ said: ArraySlice<String>) -> Bool {
            guard let first = said.first else { return false }
            return lexicon.coreActionVerbs.contains(first)
                || (lexicon.politeModalStarters.contains(first) && said.dropFirst().first == "you")
        }
        let name = utterance[range], after = utterance[range.upperBound...]
        let isPossessive = ["'s", "\u{2019}s"].contains { name.lowercased().hasSuffix($0) || after.lowercased().hasPrefix($0) }
        let sentences = utterance[..<range.lowerBound].split(whereSeparator: ".!?".contains)
        let endsSentence = utterance[..<range.lowerBound].last { !$0.isWhitespace }.map(".!?".contains) ?? false
        let fillers: Set<String> = ["um", "uh", "oh", "so", "ok", "okay", "hey", "and", "then", "now", "just"]
        guard sentences.contains(where: { beginsCommand(words($0).drop(while: fillers.contains)) }) else { return false }
        return isPossessive || (!endsSentence && !beginsCommand(words(after)[...]))
    }

    /// The match `extractAfterWakeWord(requireDirectAddress: true)` cuts after.
    nonisolated static func directAddressWakeRange(
        in transcript: String,
        wakeWord: String,
        requireNonEmptyRemainder: Bool = false,
        wholeUtterance: Bool = false
    ) -> Range<String.Index>? {
        let ordered = findWakeMatchRanges(in: transcript, wakeWord: wakeWord)
        guard !ordered.isEmpty else { return nil }
        let nonAddressPrecedingWords = VoiceLexicon.active.nonAddressPrecedingWords
        let trimChars = CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters)
        func isPrecededDirectlyByNonAddress(_ range: Range<String.Index>) -> Bool {
            guard range.lowerBound > transcript.startIndex else { return false }
            let prefix = transcript[..<range.lowerBound]
            guard let lastChar = prefix.last, lastChar.isWhitespace else { return false }
            let trimmedRight = prefix.reversed().drop(while: { $0.isWhitespace })
            let wordChars = trimmedRight.prefix(while: { $0.isLetter || $0 == "'" || $0 == "’" })
            guard !wordChars.isEmpty else { return false }
            let prevWord = String(wordChars.reversed()).lowercased().replacingOccurrences(of: "’", with: "'")
            return nonAddressPrecedingWords.contains(prevWord)
        }
        let direct = ordered.filter {
            !isPrecededDirectlyByNonAddress($0) && !(wholeUtterance && isNamedInsideCommand($0, of: transcript))
        }
        if let lastNonEmpty = direct.last(where: { !transcript[$0.upperBound...].trimmingCharacters(in: trimChars).isEmpty }) {
            return lastNonEmpty
        }
        return requireNonEmptyRemainder ? nil : direct.last
    }

    /// Picks the **last** wake-word address in `transcript` so stale earlier wake words in a rolling buffer
    /// never trap newer commands, while still preserving noun-modifier references like `"Jarvis, open the Jarvis folder"`.
    /// Supports exact, curated, and universal phonetic fuzzy matching for ANY custom wake word!
    /// `wholeUtterance`: `transcript` is one utterance, not a rolling buffer, so a name inside its command stays.
    public nonisolated static func extractAfterWakeWord(
        in transcript: String,
        wakeWord: String,
        requireDirectAddress: Bool = false,
        wholeUtterance: Bool = false
    ) -> String? {
        let ordered = findWakeMatchRanges(in: transcript, wakeWord: wakeWord)
        guard !ordered.isEmpty else { return nil }

        // Skip matches preceded directly (no punctuation) by a determiner, copula, preposition, or quote verb
        // so noun/self references like "open the Jarvis folder" or "saying Hi, this is Benson" never wipe the command.
        let nonAddressPrecedingWords = VoiceLexicon.active.nonAddressPrecedingWords
        let trimChars = CharacterSet.whitespacesAndNewlines.union(.punctuationCharacters)
        func isPrecededDirectlyByNonAddress(_ range: Range<String.Index>) -> Bool {
            guard range.lowerBound > transcript.startIndex else { return false }
            let prefix = transcript[..<range.lowerBound]
            guard let lastChar = prefix.last, lastChar.isWhitespace else { return false }
            let trimmedRight = prefix.reversed().drop(while: { $0.isWhitespace })
            let wordChars = trimmedRight.prefix(while: { $0.isLetter || $0 == "'" || $0 == "’" })
            guard !wordChars.isEmpty else { return false }
            let prevWord = String(wordChars.reversed()).lowercased().replacingOccurrences(of: "’", with: "'")
            return nonAddressPrecedingWords.contains(prevWord)
        }
        func trimmedRemainder(after range: Range<String.Index>) -> String {
            String(transcript[range.upperBound...]).trimmingCharacters(in: trimChars)
        }

        let directMatches = ordered.filter {
            !isPrecededDirectlyByNonAddress($0) && !(wholeUtterance && isNamedInsideCommand($0, of: transcript))
        }
        let chosen: Range<String.Index>
        if let lastNonEmpty = directMatches.last(where: { !trimmedRemainder(after: $0).isEmpty }) {
            chosen = lastNonEmpty
        } else if let lastDirect = directMatches.last {
            chosen = lastDirect
        } else if requireDirectAddress {
            return nil
        } else {
            chosen = ordered.last!
        }

        return trimmedRemainder(after: chosen)
    }

    /// A spoken answer to the confirmation card: true to allow, false to deny, nil when it is neither. A "not"
    /// anywhere makes it a no ("don't allow that"): asking again is better than doing something unwanted.
    nonisolated static func confirmationAnswer(in text: String, lexicon: VoiceLexicon.Resolved) -> Bool? {
        let low = text.lowercased().replacingOccurrences(of: "\u{2019}", with: "'")
        let isNegated = low.split { !$0.isLetter && $0 != "'" }.contains { word in
            // Speech recognition may leave out the apostrophe ("cant").
            word.hasSuffix("n't") || ["not", "never", "cannot"].contains(word)
                || (word.hasSuffix("nt") && verbsJoinedToNot.contains(String(word.dropLast(2))))
        }
        if isNegated || matchesAnyPhrase(in: low, phrases: lexicon.denyWords) { return false }
        return matchesAnyPhrase(in: low, phrases: lexicon.confirmWords) ? true : nil
    }

    /// "Allow", "yes, go ahead": words that say yes, and nothing else. "What happens if I allow this?" has one of them too.
    nonisolated static func isClearGoAhead(_ text: String, wakeWord: String, lexicon: VoiceLexicon.Resolved) -> Bool {
        confirmationAnswer(in: text, lexicon: lexicon) == true && MessageAnswer(text, wakeWord: wakeWord, lexicon: lexicon) == .yes
    }

    /// "No", "don't do that", "stop", with nothing else in it: it needs no thought.
    nonisolated static func isPlainNo(_ text: String, wakeWord: String, lexicon: VoiceLexicon.Resolved, at card: PendingConfirmation? = nil) -> Bool {
        if let isNamed = card?.button(namedIn: text, wakeWord: wakeWord) { return !isNamed }
        return isExplicitStopIntent(text, wakeWord: wakeWord) || MessageAnswer(text, wakeWord: wakeWord, lexicon: lexicon, leaves: card?.leaves) == .no
    }

    /// "Yes" and nothing else, except "please" and Benson's name. "Okay" and "sure" are left out: people mutter them
    /// while they read.
    nonisolated static func isPlainYes(_ text: String, wakeWord: String, lexicon: VoiceLexicon.Resolved) -> Bool {
        func words(_ s: String) -> [String] { s.lowercased().split { !$0.isLetter }.map(String.init) }
        let said = words(text), around = Set(words(wakeWord) + ["please"])
        return said.contains(where: lexicon.yesWords.contains)
            && said.allSatisfy { lexicon.yesWords.contains($0) || around.contains($0) }
    }

    private nonisolated static let verbsJoinedToNot: Set<String> = [
        "do", "does", "did", "ca", "could", "wo", "would", "should", "must", "is", "are", "was", "were", "has", "have", "had"
    ]

    nonisolated static func matchesAnyPhrase(in text: String, phrases: Set<String>) -> Bool {
        let words = Set(text.split { !$0.isLetter }.map(String.init))
        for phrase in phrases {
            // Multi-word phrases, and words with a hyphen or apostrophe ("vas-y"), match as substrings.
            if phrase.contains(where: { !$0.isLetter }) {
                if text.contains(phrase) { return true }
            } else if words.contains(phrase) {
                return true
            }
        }
        return false
    }
}
