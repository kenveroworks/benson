@preconcurrency import AVFoundation
import Foundation
import os

/// Splits a reply that is still streaming in into speakable sentences, so speech can start on
/// the first sentence instead of waiting for the whole reply.
public struct StreamingSentenceChunker: Equatable, Sendable {
    /// Raw text already handed out, always a prefix of the reply so far.
    public private(set) var emittedPrefix: String = ""
    /// Sentences shorter than this are held and merged into the next one ("OK." on its own).
    public static let minimumSentenceLength = 8

    public init() {}

    public mutating func reset() {
        emittedPrefix = ""
    }

    /// Returns the sentences newly completed in `fullText`, which grows as the reply streams.
    /// A sentence is complete once its terminator is followed by whitespace, so "3." waiting
    /// for "5" is never cut in half.
    public mutating func feed(_ fullText: String) -> [String] {
        guard fullText.hasPrefix(emittedPrefix) else { return [] }
        let start = fullText.index(fullText.startIndex, offsetBy: emittedPrefix.count)
        let pending = fullText[start...]
        var sentences: [String] = []
        var sentenceStart = pending.startIndex
        var idx = pending.startIndex
        var consumedEnd = pending.startIndex

        while idx < pending.endIndex {
            let ch = pending[idx]
            let next = pending.index(after: idx)
            var isBoundary = false
            if ch == "\n" {
                isBoundary = true
            } else if ch == "." || ch == "!" || ch == "?" {
                // Needs trailing whitespace: more text may still arrive ("3." then "5").
                if next < pending.endIndex, pending[next].isWhitespace {
                    isBoundary = true
                }
            }
            if isBoundary {
                let candidate = pending[sentenceStart..<next].trimmingCharacters(in: .whitespacesAndNewlines)
                if candidate.count >= Self.minimumSentenceLength {
                    sentences.append(candidate)
                    sentenceStart = next
                    consumedEnd = next
                }
            }
            idx = next
        }

        if consumedEnd > pending.startIndex {
            emittedPrefix += String(pending[pending.startIndex..<consumedEnd])
        }
        return sentences
    }

    /// Returns what is left to say once the reply is final. If the final text no longer starts
    /// with what was already spoken, nothing more is said rather than repeating the reply.
    public mutating func finish(_ finalText: String) -> [String] {
        defer { emittedPrefix = "" }
        if emittedPrefix.isEmpty {
            let whole = finalText.trimmingCharacters(in: .whitespacesAndNewlines)
            return whole.isEmpty ? [] : [whole]
        }
        guard finalText.hasPrefix(emittedPrefix) else { return [] }
        let rest = String(finalText.dropFirst(emittedPrefix.count)).trimmingCharacters(in: .whitespacesAndNewlines)
        return rest.isEmpty ? [] : [rest]
    }

    /// Splits a finished reply into sentences for the speech queue.
    public static func splitSentences(_ text: String) -> [String] {
        var chunker = StreamingSentenceChunker()
        var out = chunker.feed(text)
        out.append(contentsOf: chunker.finish(text))
        return out
    }
}

/// Bridges `AVSpeechSynthesizerDelegate` callbacks without main-actor isolation traps.
private final class SystemVoiceDelegateBridge: NSObject, AVSpeechSynthesizerDelegate, @unchecked Sendable {
    let onUtteranceEnded: @Sendable (ObjectIdentifier) -> Void

    init(onUtteranceEnded: @escaping @Sendable (ObjectIdentifier) -> Void) {
        self.onUtteranceEnded = onUtteranceEnded
    }

    func speechSynthesizer(_ synthesizer: AVSpeechSynthesizer, didFinish utterance: AVSpeechUtterance) {
        onUtteranceEnded(ObjectIdentifier(utterance))
    }

    func speechSynthesizer(_ synthesizer: AVSpeechSynthesizer, didCancel utterance: AVSpeechUtterance) {
        onUtteranceEnded(ObjectIdentifier(utterance))
    }
}

/// One sentence of speech as it is made: 24 kHz mono 16-bit samples in order, then whether there was any.
enum ReplyAudioEvent: Sendable {
    case chunk(Data)
    case finished(Bool)
}

/// Turns what `AVSpeechSynthesizer.write` hands over (22 or 24 kHz, 16-bit or float, off the main thread) into
/// `ReplyAudioEvent`s.
private final class SystemVoiceWriter: @unchecked Sendable {
    private static let format = AVAudioFormat(commonFormat: .pcmFormatInt16, sampleRate: 24_000, channels: 1, interleaved: true)!
    private let lock = NSLock()
    private let out: AsyncStream<ReplyAudioEvent>.Continuation
    private var converter: AVAudioConverter?
    private var hasSamples = false
    private var isOver = false

    init(_ out: AsyncStream<ReplyAudioEvent>.Continuation) { self.out = out }

    func take(_ buffer: AVAudioBuffer) {
        lock.withLock {
            guard !isOver, let pcm = buffer as? AVAudioPCMBuffer else { return }
            guard pcm.frameLength > 0 else { return finish() }
            if converter?.inputFormat != pcm.format { converter = AVAudioConverter(from: pcm.format, to: Self.format) }
            if let data = convert(pcm, isLast: false) {
                hasSamples = true
                out.yield(.chunk(data))
            }
        }
    }

    func giveUpIfSilent() {
        lock.withLock { if !hasSamples && !isOver { finish() } }
    }

    private func finish() {
        isOver = true
        if hasSamples, let tail = convert(nil, isLast: true) { out.yield(.chunk(tail)) }
        out.yield(.finished(hasSamples))
        out.finish()
    }

    private func convert(_ pcm: AVAudioPCMBuffer?, isLast: Bool) -> Data? {
        guard let converter else { return nil }
        let ratio = Self.format.sampleRate / max(1, converter.inputFormat.sampleRate)
        let room = AVAudioFrameCount(Double(pcm?.frameLength ?? 0) * ratio) + 1_024
        guard let to = AVAudioPCMBuffer(pcmFormat: Self.format, frameCapacity: room) else { return nil }
        let given = OSAllocatedUnfairLock(initialState: false)
        nonisolated(unsafe) let input = pcm
        var error: NSError?
        converter.convert(to: to, error: &error) { _, status in
            if let input, !given.withLock({ let was = $0; $0 = true; return was }) {
                status.pointee = .haveData
                return input
            }
            status.pointee = isLast ? .endOfStream : .noDataNow
            return nil
        }
        guard error == nil, to.frameLength > 0, let samples = to.int16ChannelData?[0] else { return nil }
        return Data(bytes: samples, count: Int(to.frameLength) * MemoryLayout<Int16>.size)
    }
}

/// The zero-download voice: macOS's own speech synthesizer. It is the fallback whenever a Darian
/// voice is selected but its binary is not bundled, and it can be selected directly ("System").
/// It prefers an Enhanced or Premium voice for the user's language when one is installed.
@MainActor
public final class SystemVoiceSpeaker {
    private var synthesizer: AVSpeechSynthesizer?
    /// Kept while it renders: letting go of it would end the sentence.
    private var renderer: AVSpeechSynthesizer?
    private var bridge: SystemVoiceDelegateBridge?
    /// Utterances handed to the synthesizer and not yet finished. Tracked by identity so a late
    /// cancel callback from an interrupted reply can never finish the reply that replaced it.
    private var activeUtterances: Set<ObjectIdentifier> = []
    private var onSentenceFinished: (@MainActor () -> Void)?
    private var cachedVoiceLanguage: String?
    private var cachedVoiceIdentifier: String?
    private var hasResolvedVoice: Bool = false

    public init() {}

    public var isSpeaking: Bool {
        !activeUtterances.isEmpty || (synthesizer?.isSpeaking ?? false)
    }

    /// A voice candidate reduced to the fields the picker needs (testable without AVFoundation voices).
    public struct VoiceCandidate: Equatable, Sendable {
        public let identifier: String
        public let language: String
        /// 1 = default (compact), 2 = enhanced, 3 = premium.
        public let quality: Int

        public init(identifier: String, language: String, quality: Int) {
            self.identifier = identifier
            self.language = language
            self.quality = quality
        }
    }

    /// Picks the best installed voice for `preferredLanguage` ("en-GB"): exact region first, then
    /// the same language, highest quality first. Novelty voices are never picked.
    public nonisolated static func pickVoiceIdentifier(
        from candidates: [VoiceCandidate],
        preferredLanguage: String
    ) -> String? {
        let wanted = preferredLanguage.replacingOccurrences(of: "_", with: "-").lowercased()
        let wantedLang = String(wanted.prefix(2))
        let natural = candidates.filter { cand in
            let id = cand.identifier.lowercased()
            // Modern voices carry a quality tier or are Siri or Personal voices; the old novelty
            // voices ("Bad News", "Bells") use the legacy `speech.synthesis.voice` prefix.
            return id.contains(".compact.") || id.contains(".enhanced.") || id.contains(".premium.")
                || id.contains("siri") || id.contains("personalvoice") || id.contains(".super-compact.")
        }
        let pool = natural.filter { String($0.language.lowercased().prefix(2)) == wantedLang }
        guard !pool.isEmpty else { return nil }
        let ranked = pool.sorted { lhs, rhs in
            let lExact = lhs.language.lowercased() == wanted
            let rExact = rhs.language.lowercased() == wanted
            if lExact != rExact { return lExact }
            if lhs.quality != rhs.quality { return lhs.quality > rhs.quality }
            return lhs.identifier < rhs.identifier
        }
        return ranked.first?.identifier
    }

    private static func currentCandidates() -> [VoiceCandidate] {
        AVSpeechSynthesisVoice.speechVoices().map { voice in
            let quality: Int
            switch voice.quality {
            case .premium: quality = 3
            case .enhanced: quality = 2
            default: quality = 1
            }
            return VoiceCandidate(identifier: voice.identifier, language: voice.language, quality: quality)
        }
    }

    private func ensureSynthesizer() -> AVSpeechSynthesizer {
        if let synthesizer { return synthesizer }
        let synth = AVSpeechSynthesizer()
        let speakerID = SystemVoiceSpeakerRegistry.register(self)
        let bridge = SystemVoiceDelegateBridge { utteranceID in
            Task { @MainActor in
                SystemVoiceSpeakerRegistry.speaker(for: speakerID)?.handleUtteranceEnded(utteranceID)
            }
        }
        synth.delegate = bridge
        self.bridge = bridge
        self.synthesizer = synth
        return synth
    }

    private func resolvedVoice(for preferredLanguage: String) -> AVSpeechSynthesisVoice? {
        if !hasResolvedVoice || cachedVoiceLanguage != preferredLanguage {
            cachedVoiceLanguage = preferredLanguage
            cachedVoiceIdentifier = Self.pickVoiceIdentifier(
                from: Self.currentCandidates(),
                preferredLanguage: preferredLanguage
            )
            hasResolvedVoice = true
        }
        if let id = cachedVoiceIdentifier, let voice = AVSpeechSynthesisVoice(identifier: id) {
            return voice
        }
        return AVSpeechSynthesisVoice(language: preferredLanguage)
    }

    private func makeUtterance(_ text: String, language: String? = nil) -> AVSpeechUtterance {
        let utterance = AVSpeechUtterance(string: text)
        if let voice = resolvedVoice(for: language ?? Locale.preferredLanguages.first ?? "en-US") {
            utterance.voice = voice
        }
        utterance.rate = AVSpeechUtteranceDefaultSpeechRate * AppState.shared.replyVoiceSpeed.systemRate
        utterance.volume = 0.92
        utterance.preUtteranceDelay = 0
        utterance.postUtteranceDelay = 0
        return utterance
    }

    /// Speaks one sentence straight to the speakers, for a voice that gives no samples. `onFinished` runs when it ends
    /// naturally (not when `stop()` cut it off).
    public func speak(_ sentence: String, onFinished: @escaping @MainActor () -> Void) {
        let text = sentence.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else {
            onFinished()
            return
        }
        let synth = ensureSynthesizer()
        let utterance = makeUtterance(text)
        onSentenceFinished = onFinished
        activeUtterances.insert(ObjectIdentifier(utterance))
        synth.speak(utterance)
    }

    /// Speaks one sentence into samples instead of the speakers: 24 kHz mono 16-bit pieces, in order, as fast as the
    /// voice makes them. Benson plays them itself, so it knows exactly what the microphone will hear of its own voice.
    /// Ends with `.finished(false)` when the voice gives nothing.
    func render(_ sentence: String, language: String? = nil) -> AsyncStream<ReplyAudioEvent> {
        let utterance = makeUtterance(sentence, language: language)
        let synth = AVSpeechSynthesizer()
        renderer = synth
        return AsyncStream(bufferingPolicy: .unbounded) { cont in
            let writer = SystemVoiceWriter(cont)
            let take: @Sendable (AVAudioBuffer) -> Void = { writer.take($0) }
            synth.write(utterance, toBufferCallback: take)
            // A voice that says nothing for this long is not going to.
            DispatchQueue.global(qos: .utility).asyncAfter(deadline: .now() + Self.firstSampleTimeout) { writer.giveUpIfSilent() }
        }
    }

    private nonisolated static let firstSampleTimeout = 3.0

    fileprivate func handleUtteranceEnded(_ utteranceID: ObjectIdentifier) {
        guard activeUtterances.remove(utteranceID) != nil, activeUtterances.isEmpty else { return }
        let callback = onSentenceFinished
        onSentenceFinished = nil
        callback?()
    }

    /// Cuts speech off immediately. The pending `onFinished` is dropped, not called.
    public func stop() {
        onSentenceFinished = nil
        activeUtterances.removeAll()
        renderer?.stopSpeaking(at: .immediate)
        renderer = nil
        if let synthesizer, synthesizer.isSpeaking {
            synthesizer.stopSpeaking(at: .immediate)
        }
    }
}

/// Weak reference box so the nonisolated delegate bridge can reach the speaker on the
/// main actor without creating a strong retain cycle or capturing it in a `@Sendable` closure.
@MainActor
private final class WeakSystemVoiceSpeakerBox {
    weak var speaker: SystemVoiceSpeaker?
    init(_ speaker: SystemVoiceSpeaker) {
        self.speaker = speaker
    }
}

@MainActor
private enum SystemVoiceSpeakerRegistry {
    private static var speakers: [ObjectIdentifier: WeakSystemVoiceSpeakerBox] = [:]

    static func register(_ speaker: SystemVoiceSpeaker) -> ObjectIdentifier {
        let id = ObjectIdentifier(speaker)
        speakers = speakers.filter { $0.value.speaker != nil }
        speakers[id] = WeakSystemVoiceSpeakerBox(speaker)
        return id
    }

    static func speaker(for id: ObjectIdentifier) -> SystemVoiceSpeaker? {
        guard let box = speakers[id] else { return nil }
        guard let speaker = box.speaker else {
            speakers.removeValue(forKey: id)
            return nil
        }
        return speaker
    }
}
