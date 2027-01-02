import FluidAudio
import Foundation

/// The Paradee voice (Kokoro distilled to 8 million parameters, Apache 2.0), run on this Mac by FluidAudio. Downloaded
/// once when it is picked, loaded when a request starts and let go when Benson has not spoken for a while.
///
/// It hands over the same 24 kHz samples as the other voices, so Benson plays them itself and can be talked over.
@MainActor
public final class ParadeeVoiceSpeaker: ObservableObject {
    public static let shared = ParadeeVoiceSpeaker()

    public enum State: Equatable, Sendable {
        case idle
        case downloading
        case ready
        case failed(String)
    }

    @Published public private(set) var state: State = .idle

    private var manager: ParadeeManager?
    private var preparing: (voice: DarianVoiceChoice, task: Task<ParadeeManager, Error>)?
    private var preparedVoices: Set<DarianVoiceChoice> = []
    private var letGoTask: Task<Void, Never>?
    /// How long the voice stays loaded after it was last needed. It takes up to 200 MB while loaded and under half a
    /// second to load, and it loads while the model thinks.
    private nonisolated static let keptLoaded: Duration = .seconds(30)
    /// A sentence that takes longer than this is said by the system voice.
    private nonisolated static let longestWait: Duration = .seconds(6)

    private init() {}

    // MARK: - On disk

    private nonisolated static var modelsFolder: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("FluidAudio", isDirectory: true)
            .appendingPathComponent("Models", isDirectory: true)
    }

    /// Everything `voice` needs is on this Mac. The word lists come last, so they mark a finished download.
    public nonisolated static func isDownloaded(_ voice: DarianVoiceChoice) -> Bool {
        guard let paradee = voice.paradeeVoice else { return false }
        let wordList = paradee.isBritish ? "gb_lexicon_cache.json" : "us_lexicon_cache.json"
        let needed = [
            Repo.paradeeV13Int8.folderName + "/" + ModelNames.Paradee.acousticFile,
            Repo.paradeeV13Int8.folderName + "/" + ModelNames.Paradee.vocabFile,
            Repo.paradeeV13G2P.folderName + "/" + ModelNames.Paradee.g2pDataFile,
            Repo.kokoro.folderName + "/" + wordList,
        ]
        return needed.allSatisfy {
            FileManager.default.fileExists(atPath: modelsFolder.appendingPathComponent($0).path)
        }
    }

    // MARK: - Loading

    /// Downloads the voice if needed and loads it, so that the first sentence does not wait for it.
    public func warmUp(_ voice: DarianVoiceChoice) {
        guard voice.paradeeVoice != nil else { return }
        letGoLater()
        guard !preparedVoices.contains(voice) else { return }
        Task { _ = try? await prepared(voice) }
    }

    /// Says `sample` in this very voice, after the download if it is still going on.
    public func preview(_ sample: String, voice: DarianVoiceChoice) {
        Task {
            guard (try? await prepared(voice)) != nil else { return }
            DarianTTSPlayer.shared.speak(sample, voice: voice)
        }
    }

    private func prepared(_ voice: DarianVoiceChoice) async throws -> ParadeeManager {
        if let manager, preparedVoices.contains(voice) { return manager }
        if let preparing, preparing.voice == voice { return try await preparing.task.value }
        guard let paradee = voice.paradeeVoice else { throw ParadeeError.notInitialized }
        let isNew = !Self.isDownloaded(voice)
        if isNew { state = .downloading }
        let manager = self.manager ?? ParadeeManager(directory: Self.modelsFolder)
        self.manager = manager
        let task = Task.detached(priority: .userInitiated) {
            try await manager.initialize(voices: [paradee])
            // Fetches and reads the word list of the voice, and compiles the graphs for this Mac.
            _ = try await manager.synthesize(text: "Ready.", voice: paradee)
            return manager
        }
        preparing = (voice, task)
        defer { if preparing?.task == task { preparing = nil } }
        do {
            _ = try await task.value
            preparedVoices.insert(voice)
            state = .ready
            if isNew { AppState.shared.appendLog("Voice \(voice.displayName) downloaded") }
            letGoLater()
            return manager
        } catch {
            state = .failed(error.localizedDescription)
            AppState.shared.appendLog("Voice \(voice.displayName) could not be loaded: \(error.localizedDescription)")
            throw error
        }
    }

    private func letGoLater() {
        letGoTask?.cancel()
        letGoTask = Task { [weak self] in
            try? await Task.sleep(for: Self.keptLoaded)
            guard !Task.isCancelled, let self else { return }
            guard self.preparing == nil, !DarianTTSPlayer.shared.isSpeaking else { return self.letGoLater() }
            self.manager = nil
            self.preparedVoices = []
            if self.state == .ready { self.state = .idle }
        }
    }

    // MARK: - Speaking

    /// One sentence as samples. Ends with `.finished(false)` when the voice is not there yet or gives nothing, and the
    /// system voice then says it.
    func render(_ sentence: String, voice: DarianVoiceChoice) -> AsyncStream<ReplyAudioEvent> {
        let (stream, out) = AsyncStream<ReplyAudioEvent>.makeStream(bufferingPolicy: .unbounded)
        guard let paradee = voice.paradeeVoice, Self.isDownloaded(voice) else {
            warmUp(voice)
            out.yield(.finished(false))
            out.finish()
            return stream
        }
        letGoLater()
        let work = Task {
            do {
                let started = ContinuousClock.now
                let manager = try await prepared(voice)
                let loaded = ContinuousClock.now
                let sounds = EnglishSounds.withWeakForms(try await manager.phonemes(for: NumbersInWords.written(sentence), voice: paradee))
                let raw = try await manager.synthesize(
                    phonemes: sounds, voice: paradee, speed: paradee.normalSpeed * AppState.shared.replyVoiceSpeed.factor
                )
                let samples = Self.readyToPlay(raw, gain: paradee.gain)
                try Task.checkCancellation()
                let made = ContinuousClock.now
                let speech = Double(samples.count) / Double(ParadeeConstants.sampleRate)
                AppState.shared.appendLog(
                    "\(voice.displayName): \(Self.milliseconds(loaded - started)) ms to load, "
                        + "\(Self.milliseconds(made - loaded)) ms for \(String(format: "%.1f", speech)) s of speech"
                )
                if !samples.isEmpty { out.yield(.chunk(Self.sixteenBit(samples))) }
                out.yield(.finished(!samples.isEmpty))
            } catch {
                out.yield(.finished(false))
            }
            out.finish()
        }
        let watchdog = Task {
            try? await Task.sleep(for: Self.longestWait)
            guard !Task.isCancelled else { return }
            out.yield(.finished(false))
            out.finish()
        }
        out.onTermination = { _ in
            work.cancel()
            watchdog.cancel()
        }
        return stream
    }

    private nonisolated static func milliseconds(_ duration: Duration) -> Int {
        Int(duration.components.seconds) * 1_000 + Int(duration.components.attoseconds / 1_000_000_000_000_000)
    }

    /// The model starts every sentence with about 0.3 s of silence and ends it with up to 0.9 s. Most of it goes, so that
    /// Benson answers sooner and speaks on without a gap; the voices are also made equally loud.
    nonisolated static func readyToPlay(_ samples: [Float], gain: Float) -> [Float] {
        let audible: Float = 0.004
        guard let first = samples.firstIndex(where: { abs($0) > audible }),
              let last = samples.lastIndex(where: { abs($0) > audible }) else { return [] }
        let before = ParadeeConstants.sampleRate * 40 / 1_000
        let after = ParadeeConstants.sampleRate * 220 / 1_000
        return samples[max(0, first - before)...min(samples.count - 1, last + after)].map { $0 * gain }
    }

    /// 24 kHz samples between -1 and 1 as the 16-bit little-endian ones Benson plays.
    nonisolated static func sixteenBit(_ samples: [Float]) -> Data {
        var data = Data(capacity: samples.count * 2)
        for sample in samples {
            let value = sample.isFinite ? Int16((max(-1, min(1, sample)) * 32_767).rounded()) : 0
            withUnsafeBytes(of: value.littleEndian) { data.append(contentsOf: $0) }
        }
        return data
    }
}

private extension ParadeeVoice {
    /// Brings the voices to one loudness; measured over ten sentences each.
    var gain: Float {
        switch self {
        case .afHeart: return 1.8
        case .bmFable: return 1.7
        case .amPuck: return 1.15
        default: return 1.1
        }
    }
}

extension ParadeeVoice {
    /// Brings the voices to one pace, about 215 words a minute; measured over ten sentences each. Fable is slow by itself.
    var normalSpeed: Float {
        switch self {
        case .bmFable: return 1.25
        case .afHeart: return 1.06
        case .bfIsabella: return 1.075
        default: return 1
        }
    }
}

extension DarianVoiceChoice {
    /// The Paradee voice behind this choice, if it is one.
    var paradeeVoice: ParadeeVoice? {
        switch self {
        case .off, .system, .pico, .nano, .clear, .oliver, .jane, .paul: return nil
        case .heart: return .afHeart
        case .puck: return .amPuck
        case .isabella: return .bfIsabella
        case .fable: return .bmFable
        }
    }

    public var isParadee: Bool { paradeeVoice != nil }
}
