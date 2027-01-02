@preconcurrency import AVFoundation
import Foundation

/// The voice of a live session.
@MainActor
protocol LiveSpeaking: AnyObject {
    /// It begins to be heard, or has finished.
    var onTurn: @MainActor (_ speaks: Bool) -> Void { get set }
    func play(_ samples: Data)
    /// All of the answer is here.
    func answerEnded()
    /// Quiet at once. What was still to come of this answer is gone.
    func hush()
    func close()
}

/// Collects the voice as it comes in over the network, so that a slow moment is not heard, and after one begins again only
/// when there is enough to go on with.
struct LiveBuffer {
    private static let second = LiveMessage.rate * 2
    /// Before the first sound, and after the network was too slow: seconds.
    static let first = 0.2, again = 0.4

    private var held = Data()
    private var isFlowing = false
    private var needs = first
    /// All of the answer is here.
    private(set) var isWhole = true

    /// What can be played now, in whole samples.
    mutating func add(_ samples: Data) -> Data? {
        if isWhole { (isWhole, isFlowing, needs) = (false, false, Self.first) }
        held += samples
        guard isFlowing || Double(held.count) >= needs * Double(Self.second) else { return nil }
        isFlowing = true
        return take()
    }

    /// The rest, however little it is.
    mutating func end() -> Data? {
        isWhole = true
        return take()
    }

    /// Everything has been played, and there is more to come.
    mutating func ranDry() { (isFlowing, needs) = (false, Self.again) }

    private mutating func take() -> Data? {
        let whole = held.count / 2 * 2
        guard whole > 0 else { return nil }
        defer { held = Data(held.dropFirst(whole)) }
        return Data(held.prefix(whole))
    }
}

/// Plays it as it comes in, and passes on every sample that goes to the speakers, so that it can be told from a person.
@MainActor
final class LiveSpeaker: LiveSpeaking {
    /// So long it still counts as speaking while the network is slow: the microphone stays closed, or it would hear the rest
    /// of its own answer and take that for the user.
    private static let waitsForMore = 2.0

    var onTurn: @MainActor (Bool) -> Void = { _ in }
    private let played: @Sendable ([Float], Double) -> Void
    private var engine: AVAudioEngine?
    private var player: AVAudioPlayerNode?
    private var buffer = LiveBuffer()
    private var pieces = 0
    private var dryAt: Double?
    private var turn = 0
    private var isSpeaking = false

    init(played: @escaping @Sendable ([Float], Double) -> Void) { self.played = played }

    func play(_ samples: Data) {
        if let now = buffer.add(samples) { release(now) }
    }

    func answerEnded() {
        if let rest = buffer.end() { release(rest) } else if pieces == 0 { finish() }
    }

    func hush() {
        buffer = LiveBuffer()
        turn += 1
        (pieces, dryAt) = (0, nil)
        player?.stop()
        finish()
    }

    func close() {
        hush()
        engine?.mainMixerNode.removeTap(onBus: 0)
        engine?.stop()
        (engine, player) = (nil, nil)
    }

    private func release(_ samples: Data) {
        guard let buffer = DarianTTSPlayer.makeFloatPCMBuffer(fromInt16LE: samples), let player = ready() else { return }
        if let dryAt {
            self.dryAt = nil
            AppState.shared.appendLog("Live: its voice waited \(Int((ProcessInfo.processInfo.systemUptime - dryAt) * 1_000)) ms for the network")
        }
        pieces += 1
        let turn = turn
        player.scheduleBuffer(buffer, completionCallbackType: .dataPlayedBack) { _ in
            Task { @MainActor [weak self] in self?.pieceEnded(turn) }
        }
        if !isSpeaking {
            isSpeaking = true
            onTurn(true)
        }
        if !player.isPlaying { player.play() }
    }

    private func pieceEnded(_ turn: Int) {
        guard turn == self.turn else { return }
        pieces -= 1
        guard pieces == 0 else { return }
        guard !buffer.isWhole else { return finish() }
        // The next words are only late.
        buffer.ranDry()
        let since = ProcessInfo.processInfo.systemUptime
        dryAt = since
        Task {
            try? await Task.sleep(for: .seconds(Self.waitsForMore))
            if turn == self.turn, pieces == 0, dryAt == since { finish() }
        }
    }

    private func finish() {
        guard isSpeaking else { return }
        (isSpeaking, dryAt) = (false, nil)
        onTurn(false)
    }

    private func ready() -> AVAudioPlayerNode? {
        if let engine, let player, engine.isRunning { return player }
        // The first time, or the headphones were taken off: the engine stops for a new output.
        engine?.mainMixerNode.removeTap(onBus: 0)
        let engine = AVAudioEngine(), player = AVAudioPlayerNode(), sixteen = SixteenKilohertz()
        engine.attach(player)
        engine.connect(player, to: engine.mainMixerNode, format: DarianTTSPlayer.playbackFormat)
        engine.connect(engine.mainMixerNode, to: engine.outputNode, format: nil)
        Self.listen(to: engine.mainMixerNode, sixteen, played)
        engine.prepare()
        guard (try? engine.start()) != nil else { return nil }
        (self.engine, self.player) = (engine, player)
        return player
    }

    /// Not on the main actor: the tap is called on a thread of its own.
    private nonisolated static func listen(to mixer: AVAudioMixerNode, _ sixteen: SixteenKilohertz, _ played: @escaping @Sendable ([Float], Double) -> Void) {
        mixer.installTap(onBus: 0, bufferSize: 1_024, format: nil) { played(sixteen.samples(of: $0), SixteenKilohertz.seconds($1)) }
    }
}
