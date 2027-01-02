import Foundation
import os

/// Listens and writes down what is said, from the start of the notes to their end. The sound stays in memory only until its
/// words are written down, and nothing is said or done about them meanwhile, however long the user pauses.
final class NoteTaking: Sendable {
    static let unclear = "(something I couldn\u{2019}t make out)"

    /// Speech recognition on the Mac.
    typealias WriteDown = @Sendable ([Float]) async throws -> String

    /// Whose voice it is, to tell the others in a call apart.
    typealias VoiceOf = @Sendable ([Float]) async -> CallerVoice.Heard?

    private struct Saying: Sendable {
        let who: String, sound: [Float], from: Double, to: Double
    }

    let book = NoteBook()
    let isCall: Bool
    private let clock: @Sendable () -> Double
    private let toWrite: AsyncStream<Saying>.Continuation
    private let writing: Task<Void, Never>
    private let ticking: Task<Void, Never>
    private let ears: OSAllocatedUnfairLock<[NoteEar]>

    /// - Parameters:
    ///   - clock: For how many seconds the notes have been going on.
    ///   - ordered: The user has said that it ends. Called from the writing, so it must not wait for the end.
    init(isCall: Bool = false, wakeWord: String, write: @escaping WriteDown, voiceOf: @escaping VoiceOf = { _ in nil }, clock: @escaping @Sendable () -> Double,
         ordered: @escaping @Sendable (NoteOrder) -> Void) {
        let (sayings, toWrite) = AsyncStream.makeStream(of: Saying.self), book = book
        let ears = OSAllocatedUnfairLock(initialState: [NoteEar]())
        (self.isCall, self.clock, self.toWrite, self.ears) = (isCall, clock, toWrite, ears)
        writing = Task.detached(priority: .utility) {
            for await saying in sayings {
                let text = await Self.text(of: saying.sound, write)
                // Only the user gives orders: somebody in the call who says "stop" does not end the notes.
                if saying.who == NoteBook.you {
                    let isToBenson = WakeAndSTTManager.stripLeadingWakeWord(in: text, wakeWord: wakeWord) != nil
                    // In a call "stop" is said to the others, or it is one of them through the loudspeaker.
                    if isToBenson || !isCall, let order = NoteOrders.read(text, wakeWord: wakeWord) {
                        ordered(order)
                        continue
                    }
                    // Said to Benson, which answers it as always. It is no part of what the user thinks aloud.
                    if isToBenson { continue }
                }
                let voice = saying.who == NoteBook.others ? await voiceOf(saying.sound) : nil
                book.add(saying.who, text, from: saying.from, to: saying.to, voice: voice)
            }
        }
        // Where nothing is played no sound comes in at all, and a saying would stay open until the next one.
        ticking = Task.detached(priority: .utility) {
            while !Task.isCancelled {
                try? await Task.sleep(for: .milliseconds(250))
                for ear in ears.withLock({ $0 }) { ear.tick() }
            }
        }
    }

    /// An ear for one source of sound: the microphone, or what the Mac plays.
    func ear(_ who: String) -> NoteEar {
        let ear = NoteEar(clock: clock) { [toWrite] sound, from, to in toWrite.yield(Saying(who: who, sound: sound, from: from, to: to)) }
        ears.withLock { $0.append(ear) }
        return ear
    }

    /// Hears no more, and comes back once everything that was said until now is written down.
    func end() async -> NoteBook {
        ticking.cancel()
        for ear in ears.withLock({ $0 }) { ear.end() }
        toWrite.finish()
        await writing.value
        book.tellOthersApart()
        return book
    }

    private static func text(of sound: [Float], _ write: WriteDown) async -> String {
        for _ in 0..<2 {
            if let text = try? await write(sound) { return text }
        }
        // A gap in the notes has to be seen.
        return unclear
    }
}

/// Cuts sound into sayings, at the pauses.
final class NoteEar: Sendable {
    private static let rate = 16_000.0
    /// Loudness is looked at in pieces of this many samples, 20 ms.
    private static let piece = 320
    /// Quiet that ends a saying.
    static let pause = 0.7
    /// One that has gone on for this long ends at the next breath, and at `longest` in any case: recognition gets worse with more.
    static let long = 12.0, breath = 0.25, longest = 18.0
    /// What was heard just before the first loud moment belongs to it.
    private static let before = 0.3
    /// Less than this is a click or a cough.
    private static let shortest = 0.16

    typealias Said = @Sendable (_ sound: [Float], _ from: Double, _ to: Double) -> Void

    private struct Hearing {
        var level = SpeechLevel()
        var sound: [Float] = []
        var isSaying = false, hasEnded = false
        var spokeAt = 0.0, spoke = 0.0, heardAt = 0.0

        mutating func cut(at now: Double) -> (sound: [Float], from: Double)? {
            defer { (sound, isSaying, spoke) = ([], false, 0) }
            return spoke >= NoteEar.shortest ? (sound, max(0, now - Double(sound.count) / NoteEar.rate)) : nil
        }
    }

    private let clock: @Sendable () -> Double
    private let said: Said
    private let hearing = OSAllocatedUnfairLock(initialState: Hearing())

    init(clock: @escaping @Sendable () -> Double, said: @escaping Said) {
        (self.clock, self.said) = (clock, said)
    }

    /// The next bit of sound, mono at 16 kHz.
    func hear(_ sound: [Float]) {
        let end = clock()
        hearing.withLock { hearing in
            guard !hearing.hasEnded else { return }
            for from in stride(from: 0, to: sound.count, by: Self.piece) {
                let piece = sound[from..<min(from + Self.piece, sound.count)]
                hear(piece, at: end - Double(sound.count - piece.endIndex) / Self.rate, &hearing)
            }
        }
    }

    private func hear(_ piece: ArraySlice<Float>, at now: Double, _ hearing: inout Hearing) {
        hearing.heardAt = now
        let isSpeech = hearing.level.isSpeech((piece.reduce(0) { $0 + $1 * $1 } / Float(piece.count)).squareRoot(), at: now)
        hearing.sound += piece
        if isSpeech {
            (hearing.isSaying, hearing.spokeAt) = (true, now)
            hearing.spoke += Double(piece.count) / Self.rate
        }
        guard hearing.isSaying else {
            hearing.sound.removeFirst(max(0, hearing.sound.count - Int(Self.before * Self.rate)))
            return
        }
        let length = Double(hearing.sound.count) / Self.rate, quiet = now - hearing.spokeAt
        if quiet >= Self.pause || (length >= Self.long && quiet >= Self.breath) || length >= Self.longest { cut(at: now, &hearing) }
    }

    /// Time goes by without sound.
    func tick() {
        let now = clock()
        hearing.withLock { hearing in
            if hearing.isSaying, !hearing.hasEnded, now - hearing.heardAt >= Self.pause { cut(at: hearing.heardAt, &hearing) }
        }
    }

    /// What is being said at this moment is a saying too.
    func end() {
        let now = clock()
        hearing.withLock { hearing in
            guard !hearing.hasEnded else { return }
            if hearing.isSaying { cut(at: now, &hearing) }
            (hearing.hasEnded, hearing.sound) = (true, [])
        }
    }

    private func cut(at now: Double, _ hearing: inout Hearing) {
        if let saying = hearing.cut(at: now) { said(saying.sound, saying.from, now) }
    }

    /// Whether somebody speaks, by how loud it is against what is always there.
    private struct SpeechLevel {
        private var ambient: Float = 0.0012
        private var isActive = false
        private var spokeAt = 0.0

        mutating func isSpeech(_ level: Float, at now: Double) -> Bool {
            let (onset, hold) = WakeAndSTTManager.vadThresholds(ambientFloorRMS: ambient)
            if level > (isActive ? hold : onset) {
                (isActive, spokeAt) = (true, now)
                return true
            }
            ambient = WakeAndSTTManager.updatedAmbientFloorRMS(current: ambient, sampleRMS: level, speechActive: isActive)
            if now - spokeAt > 3 { isActive = false }
            return false
        }
    }
}
