import AVFoundation
import XCTest
@testable import JarvisCore

/// Talking over Benson: the parts, on sound made by code. How well it hears real speech is measured by
/// `TalkOverRigTests`.
final class TalkOverTests: XCTestCase {

    /// One made-up room for all of them: making one takes long in a debug build. How it goes in many is measured by
    /// `TalkOverRigTests`.
    private static let room = TalkOverRoom("room", echoLevel: -34, personLevel: -30)

    private func room(echo: Double, person: Double = -30) -> TalkOverRoom {
        var r = Self.room
        r.echoLevel = echo
        r.personLevel = person
        return r
    }

    private func talk(_ name: String, seconds: Double, level: Float = 0.1) -> [Float] {
        var speaker = MadeUpSpeaker(name)
        return TalkOverRoom.atLevel(speaker.talk(seconds: seconds), level)
    }

    private func power(_ x: ArraySlice<Float>) -> Float { 10 * log10(x.reduce(0) { $0 + $1 * $1 } / Float(max(1, x.count)) + 1e-12) }

    // MARK: - Echo

    func testTheFilterTakesBensonOutAndLeavesTheRest() {
        let played = talk("filter", seconds: 8), room = room(echo: -20)
        var plain = room
        plain.drive = 0.01
        plain.hasLimiter = false
        plain.drift = 0
        plain.lag = 0
        let echo = plain.echo(of: played)
        var filter = EchoPathFilter(channels: 1), clean: [Float] = []
        for at in stride(from: 0, to: echo.count - 255, by: 256) {
            clean += filter.process(mic: Array(echo[at..<at + 256]), played: [Array(played[at..<at + 256])]).clean
        }
        let last = (clean.count * 3 / 4)..<clean.count
        XCTAssertGreaterThan(power(echo[last]) - power(clean[last]), 18)
    }

    func testTheDelayIsFoundInALoudRoom() throws {
        for lag in [80, 900, 3_600] {
            let played = talk("delay\(lag)", seconds: 2.2)
            var room = Self.room
            room.lag = lag
            room.drift = 0
            let echo = room.echo(of: played), noise = talk("somebody\(lag)", seconds: 2.2, level: 0.01)
            let n = min(EchoDelayFinder.window, echo.count, noise.count, played.count)
            let mic = zip(TalkOverRoom.atLevel(echo, 0.02), noise).map { $0 + $1 }
            let found = try XCTUnwrap(EchoDelayFinder.find(mic: Array(mic[0..<n]), played: Array(played[0..<n])))
            XCTAssertGreaterThan(found.sharpness, 12, "\(lag)")
            XCTAssertLessThan(abs(found.lag - lag), 160, "\(lag)")
        }
        let one = talk("one", seconds: 2), two = talk("two", seconds: 2), m = min(one.count, two.count, EchoDelayFinder.window)
        let nothing = EchoDelayFinder.find(mic: Array(one[0..<m]), played: Array(two[0..<m]))
        XCTAssertLessThan(nothing?.sharpness ?? 0, 12)
    }

    // MARK: - Hearing a person

    private struct Heard { var events: [(Double, TalkOverSession.Event)] = [] }

    /// Runs a scene the way the app does, without a recognizer: who speaks, not what they say.
    private func run(_ scene: TalkOverScene) throws -> Heard {
        var scene = scene, heard = Heard()
        let weights = try XCTUnwrap(TalkOverDetector.bundled)
        var session = TalkOverSession(weights: weights) { nil }
        for at in stride(from: 0, to: scene.count - 511, by: 512) {
            for event in session.process(mic: scene.mic(at..<at + 512), played: Array(scene.played[at..<at + 512])) {
                heard.events.append((Double(at + 512 - scene.start) / 16_000, event))
                switch event {
                case .lower: scene.setVolume(DarianTTSPlayer.softly, at: at + 512)
                case .raise: scene.setVolume(1, at: at + 512)
                case .hush, .takeOver: scene.setVolume(0, at: at + 512)
                case .quiet, .ignored, .kept: break
                }
            }
        }
        return heard
    }

    func testBensonsOwnVoiceNeverStopsIt() throws {
        for i in 0..<3 {
            let scene = TalkOverScene("own\(i)", kind: .own, before: i == 0 ? nil : talk("before\(i)", seconds: 3.6),
                                      reply: talk("reply\(i)", seconds: Double(2 + i)), over: nil, room: room(echo: -38 + 9 * Double(i)))
            let events = try run(scene).events.map(\.1)
            XCTAssertFalse(events.contains { [.lower, .takeOver, .hush(isStop: true), .hush(isStop: false)].contains($0) }, "scene \(i): \(events)")
        }
    }

    func testBensonSpeaksSoftlyAsSoonAsAPersonDoes() throws {
        var after: [Double] = []
        for i in 0..<3 {
            let scene = TalkOverScene("person\(i)", kind: .said, before: talk("before\(i)", seconds: 3.6), reply: talk("reply\(i)", seconds: 4),
                                      over: talk("person\(i)", seconds: 1.8), at: 0.3, room: room(echo: -38 + 3 * Double(i)))
            let first = try run(scene).events.first { $0.1 == .lower }
            if let first { after.append(first.0) }
        }
        XCTAssertGreaterThanOrEqual(after.count, 2)
        XCTAssertLessThan(after.sorted()[after.count / 2], 0.6)
        XCTAssertGreaterThan(after.min() ?? 0, 0)
    }

    /// The Windows and Linux app runs the same detector in C#: both must give these scores. BENSON_WRITE_SCORES=1 writes
    /// them anew after the detector has changed.
    func testScoresAreTheSharedOnes() throws {
        struct File: Codable { var comment: String; var scenes: [String: [Float]] }
        let shared = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("Resources/Shared/talk-over-scores.json")
        let weights = try XCTUnwrap(TalkOverDetector.bundled)
        var file = File(comment: "Every eighth score of the talk-over detector for the made-up scenes of TalkOverTests (Swift and C#).", scenes: [:])
        for name in ["one", "two", "three"] {
            let scene = TalkOverBuzz.scene(name)
            var listener = TalkOverListener(weights: weights), scores: [Float] = []
            for at in stride(from: 0, to: scene.mic.count - 511, by: 512) {
                scores += listener.process(mic: Array(scene.mic[at..<at + 512]), played: Array(scene.played[at..<at + 512])).scores
            }
            file.scenes[name] = stride(from: 0, to: scores.count - 7, by: 8).map { (scores[$0] * 1_000).rounded() / 1_000 }
            XCTAssertGreaterThan(scores.suffix(60).max() ?? 0, 4, name)
        }
        if ProcessInfo.processInfo.environment["BENSON_WRITE_SCORES"] != nil {
            let coder = JSONEncoder()
            coder.outputFormatting = .sortedKeys
            try coder.encode(file).write(to: shared)
        }
        let expected = try JSONDecoder().decode(File.self, from: Data(contentsOf: shared)).scenes
        XCTAssertEqual(expected.keys.sorted(), file.scenes.keys.sorted())
        for (name, scores) in file.scenes {
            XCTAssertEqual(expected[name]?.count, scores.count)
            for (i, (a, b)) in zip(expected[name] ?? [], scores).enumerated() { XCTAssertEqual(a, b, accuracy: 0.25, "\(name), block \(i * 8)") }
        }
    }

    // MARK: - What the words mean

    private func judge(_ text: String, sure: Float = 0.9, certainty: Float = 6, over: Bool = true, level: Float = -30,
                       _ change: (inout TalkOverPolicy.Context) -> Void = { _ in }) -> TalkOverPolicy.Verdict {
        var context = TalkOverPolicy.Context()
        context.usualLevel = -30
        change(&context)
        let words = text.split(separator: " ").map { EarlybirdWord(text: String($0), confidence: sure) }
        return TalkOverPolicy.judge(.init(words: words, certainty: certainty, isOver: over, level: level), context)
    }

    func testWordsForBensonGetTheFloor() {
        for text in ["Benson, what time is it?", "wait, the other one", "no, the second one", "open the mail app", "can you say that again",
                     "actually make it shorter", "turn the music down a bit", "what about the week after that"] {
            XCTAssertEqual(judge(text), .takeOver, text)
        }
        for text in ["stop", "Stop.", "Benson, stop", "okay, stop talking", "be quiet", "that's enough"] {
            XCTAssertEqual(judge(text, over: false), .hush, text)
            XCTAssertEqual(judge(text), .quiet, text)
        }
        for text in ["sleep", "go to sleep", "mute", "mute yourself"] {
            XCTAssertEqual(judge(text, over: false), .wait, text)
            XCTAssertEqual(judge(text), .takeOver, text)
            XCTAssertEqual(judge(text, level: -44), .ignore, text)
            XCTAssertEqual(judge(text) { $0.needsWakeWord = true }, .ignore, text)
        }
    }

    func testOtherPeopleAndLeftoversDoNot() {
        // Talk between other people, further away.
        for text in ["she told me it was closed on Monday", "did you get the milk", "I don't think so either", "we could go there in spring"] {
            XCTAssertEqual(judge(text, level: -44), .ignore, text)
        }
        // Words the recognizer is not sure of, and Benson's own.
        XCTAssertEqual(judge("open the store", sure: 0.2), .ignore)
        XCTAssertEqual(judge("open the settings window", certainty: 2.5) { $0.reply = "First open the settings window, then pick a language." }, .ignore)
        XCTAssertEqual(judge("stop there", certainty: 2.5) { $0.reply = "The bus will stop there at nine." }, .ignore)
        XCTAssertEqual(judge("", over: true), .ignore)
        XCTAssertEqual(judge("open", over: false), .wait)
    }

    /// The less the words say, the closer they must come from.
    func testTheNameAndStopNeedLessToBeBelieved() {
        XCTAssertEqual(judge("Benson", sure: 0.15), .takeOver)
        XCTAssertEqual(judge("stop", sure: 0.15), .quiet)
        XCTAssertEqual(judge("open", sure: 0.15), .ignore)
        // Not when it may be Benson itself.
        XCTAssertEqual(judge("Benson", sure: 0.05, certainty: 2), .ignore)
        XCTAssertEqual(judge("stop", sure: 0.05, certainty: 2), .ignore)
    }

    @MainActor
    func testTheNextReplyIsAsLoudAsEver() {
        let voice = DarianTTSPlayer.shared
        voice.speakSoftly(true)
        XCTAssertTrue(voice.isSoft)
        voice.stop()
        XCTAssertFalse(voice.isSoft)
    }

    func testHowNearAVoiceMustBe() {
        for (text, near) in [("open the calendar", 9), ("no, the other tab", 5), ("the week after that one", 2)] as [(String, Float)] {
            XCTAssertEqual(judge(text, level: -30 - near), .takeOver, text)
            XCTAssertEqual(judge(text, level: -30 - near - 2), .ignore, text)
        }
        XCTAssertEqual(judge("Benson, open the calendar", level: -50), .takeOver)
        XCTAssertEqual(judge("stop", level: -50), .quiet)
        // From further away, a command must be heard clearly.
        XCTAssertEqual(judge("open the calendar", sure: 0.5, level: -32), .takeOver)
        XCTAssertEqual(judge("open the calendar", sure: 0.5, level: -36), .ignore)
        // Nobody has said a command yet.
        XCTAssertEqual(judge("open the calendar") { $0.usualLevel = nil }, .takeOver)
        XCTAssertEqual(judge("the week after that one") { $0.usualLevel = nil }, .ignore)
    }

    func testWhileSomethingElsePlaysOnlyTheNameAndStopCount() {
        XCTAssertEqual(judge("open the mail app") { $0.needsWakeWord = true }, .ignore)
        XCTAssertEqual(judge("Benson, open the mail app") { $0.needsWakeWord = true }, .takeOver)
        XCTAssertEqual(judge("stop") { $0.needsWakeWord = true }, .quiet)
    }

    /// "Done" is said within a second, and what comes meanwhile is heard right after it instead of being lost.
    func testWordsThatDoNotStopBensonAreHeardOnceItHasFinished() {
        func waits(_ text: String, certainty: Float = 6, level: Float = -30, _ change: (inout TalkOverPolicy.Context) -> Void = { _ in }) -> Bool {
            var context = TalkOverPolicy.Context()
            context.usualLevel = -30
            change(&context)
            let words = text.split(separator: " ").map { EarlybirdWord(text: String($0), confidence: 0.5) }
            return TalkOverPolicy.mayWait(.init(words: words, certainty: certainty, isOver: true, level: level), context)
        }
        for text in ["that's still not it", "it's a bit further down", "I meant the other one"] {
            XCTAssertNotEqual(judge(text, sure: 0.5, level: -34), .takeOver, text)
            XCTAssertTrue(waits(text, level: -34), text)
        }
        // Benson's own voice, somebody across the room, a cough, a question on the card, and a video.
        XCTAssertFalse(waits("that's still not it", certainty: 3))
        XCTAssertFalse(waits("that's still not it", level: -45))
        XCTAssertFalse(waits("hm"))
        XCTAssertFalse(waits("that's still not it") { $0.isConfirming = true })
        XCTAssertFalse(waits("that's still not it") { $0.needsWakeWord = true })
    }

    /// "Allow", said before Benson has finished asking, counts. The words are heard again before they approve anything.
    func testAnAnswerMayBeSaidOverTheQuestion() {
        func answer(_ text: String, asking: String = "How does that look?", certainty: Float = 6, over: Bool = true, level: Float = -30,
                    _ change: (inout TalkOverPolicy.Context) -> Void = { _ in }) -> TalkOverPolicy.Verdict {
            judge(text, certainty: certainty, over: over, level: level) {
                $0.isConfirming = true
                $0.reply = asking
                change(&$0)
            }
        }
        for text in ["allow", "yes", "go ahead", "no", "deny"] { XCTAssertEqual(answer(text), .takeOver, text) }
        XCTAssertEqual(answer("allow", asking: "Open Terminal?"), .takeOver)
        // Benson's own voice, somebody further away, a sentence that goes on, or a longer one.
        XCTAssertEqual(answer("allow", certainty: 2), .ignore)
        XCTAssertEqual(answer("allow", level: -60), .ignore)
        XCTAssertNotEqual(answer("yes", over: false), .takeOver)
        XCTAssertEqual(answer("yes I told her that yesterday already"), .ignore)
        // Something else is playing, or the question itself holds a word that approves.
        XCTAssertEqual(answer("allow") { $0.needsWakeWord = true }, .ignore)
        XCTAssertEqual(answer("allow", asking: "Say yes to allow it."), .ignore)
        XCTAssertEqual(answer("allow", asking: ""), .ignore)
        XCTAssertEqual(answer("no", asking: "Say yes to allow it."), .takeOver)
    }

    @MainActor
    func testWhatWasSaidBeforeAQuestionDoesNotAnswerIt() {
        let manager = WakeAndSTTManager.shared, state = AppState.shared, monitor = TalkOverMonitor.shared
        let question = PendingConfirmation(summary: "Send it to Sam", reason: "", commandPreview: "See you at six", isMessage: true)
        let phase = state.phase
        defer {
            state.pendingConfirmation = nil
            state.phase = phase
            monitor.listen { nil } onEvent: { _ in }
            monitor.stop()
            manager.setOutputSpeechMuted(false)
        }
        state.phase = .confirming
        state.pendingConfirmation = question
        manager.setOutputSpeechMuted(true)
        manager.handleTalkOver(.takeOver, over: nil)
        XCTAssertFalse(monitor.isGivingFloor)
        XCTAssertTrue(manager.isOutputSpeechMuted)
        manager.handleTalkOver(.takeOver, over: question)
        XCTAssertTrue(monitor.isGivingFloor)
    }

    /// The question before a message goes out, asked the way the app asks it.
    @MainActor
    func testAMessageWaitsWhateverWasSaidBeforeTheQuestion() async throws {
        let gate = SafetyGate.shared, state = AppState.shared, manager = WakeAndSTTManager.shared
        let saved = (state.phase, state.voiceReplyChoice, state.requireVoiceConfirmation)
        defer {
            (state.phase, state.voiceReplyChoice, state.requireVoiceConfirmation) = saved
            manager.setOutputSpeechMuted(false)
        }
        (state.voiceReplyChoice, state.requireVoiceConfirmation) = (.off, true)
        let risk = SafetyRisk(reason: "Sends a message", summary: "Send it to Sam", preview: "See you at six", message: "See you at six")
        let answer = Task { @MainActor in await gate.requestVerbalConfirmation(for: risk) }
        for _ in 0..<200 where state.pendingConfirmation == nil { try await Task.sleep(for: .milliseconds(10)) }
        XCTAssertEqual(state.phase, .confirming)
        XCTAssertEqual(state.pendingConfirmation?.isMessage, true)
        manager.setOutputSpeechMuted(true)
        manager.handleTalkOver(.takeOver, over: nil)
        XCTAssertFalse(TalkOverMonitor.shared.isGivingFloor)
        XCTAssertNotNil(state.pendingConfirmation, "still waiting for an answer")
        gate.resolveConfirmation(approved: false)
        let isSent = await answer.value
        XCTAssertFalse(isSent)
    }

    // MARK: - Handing over

    func testTheFloorIsHandedOverWithoutLosingOrRepeatingASample() throws {
        XCTAssertNotNil(TalkOverDetector.bundled)
        let monitor = TalkOverMonitor()
        let scene = TalkOverScene("floor", kind: .said, before: talk("before", seconds: 5), reply: talk("reply", seconds: 6),
                                  over: talk("person", seconds: 3), at: 0.3, room: room(echo: -45, person: -26))
        final class Box: @unchecked Sendable { var samples: [Float] = []; var soft = false }
        let taken = Box(), events = Box()
        monitor.listen { nil } onEvent: { if $0 == .lower { events.soft = true } }
        let start = 1_000.0
        var claimed: Int?
        for at in stride(from: 0, to: scene.count - 511, by: 512) {
            let seconds = start + Double(at) / 16_000
            // Benson falls silent once the floor is taken.
            monitor.played(claimed == nil ? Array(scene.played[at..<at + 512]) : [Float](repeating: 0, count: 512), at: seconds)
            let mic = claimed == nil ? scene.mic(at..<at + 512) : Array(scene.others[at..<at + 512])
            if !monitor.hear(mic, at: seconds), claimed != nil { taken.samples += mic }
            monitor.finishWork()
            if claimed == nil, events.soft {
                claimed = at + 512
                monitor.claimFloor()
                monitor.giveFloor { taken.samples += $0 }
                monitor.finishWork()
            }
        }
        let from = try XCTUnwrap(claimed)
        XCTAssertFalse(monitor.isOn)
        // Everything since shortly before the person's first word, in one piece.
        let end = (scene.count / 512) * 512, begins = end - taken.samples.count
        XCTAssertLessThan(begins, scene.start)
        XCTAssertGreaterThan(begins, scene.start - 16_000)
        XCTAssertGreaterThan(from, scene.start)
        let there = Array(scene.others[scene.start..<scene.end]), here = Array(taken.samples[(scene.start - begins)..<(scene.end - begins)])
        let both = zip(there, here).reduce(Float(0)) { $0 + $1.0 * $1.1 }
        let size = (there.reduce(Float(0)) { $0 + $1 * $1 } * here.reduce(Float(0)) { $0 + $1 * $1 }).squareRoot()
        XCTAssertGreaterThan(both / size, 0.8)
    }

    /// Benson falls silent while somebody is speaking and nobody knows yet what they want.
    func testNothingUndecidedReachesAnOpenQuestion() throws {
        XCTAssertNotNil(TalkOverDetector.bundled)
        let scene = TalkOverScene("floor", kind: .said, before: talk("before", seconds: 5), reply: talk("reply", seconds: 6),
                                  over: talk("person", seconds: 3), at: 0.3, room: room(echo: -45, person: -26))
        for isConfirming in [false, true] {
            let monitor = TalkOverMonitor()
            monitor.listen { nil } onEvent: { _ in }
            for at in stride(from: 0, to: scene.count - 511, by: 512) where !monitor.isUndecided {
                monitor.played(Array(scene.played[at..<at + 512]), at: 1_000 + Double(at) / 16_000)
                _ = monitor.hear(scene.mic(at..<at + 512), at: 1_000 + Double(at) / 16_000)
                monitor.finishWork()
            }
            XCTAssertTrue(monitor.isUndecided)
            XCTAssertEqual(monitor.endReply(isConfirming: isConfirming), !isConfirming)
            XCTAssertEqual(monitor.isGivingFloor, !isConfirming)
            // Whoever was recognized as answering it is heard out.
            monitor.claimFloor()
            XCTAssertTrue(monitor.endReply(isConfirming: true))
        }
    }

    func testPlayedSoundIsFoundAtItsTime() {
        var reference = ReplyReference()
        let a = (0..<480).map { Float($0) }, at = ReplyReference.position(10)
        reference.write(a, at: at)
        // The same stream, a few samples off by the clock: no gap and no overlap.
        reference.write(a, at: at + 480 + 7)
        XCTAssertEqual(reference.end, at + 960)
        XCTAssertEqual(reference.read(from: at + 479, count: 2), [479, 0])
        // After a pause there is silence.
        reference.write(a, at: at + 5_000)
        XCTAssertEqual(reference.read(from: at + 960, count: 3), [0, 0, 0])
        XCTAssertEqual(reference.read(from: at + 5_001, count: 2), [1, 2])
        XCTAssertEqual(reference.read(from: at + 9_000, count: 1), [0])
    }

    /// The samples Benson compares the microphone with are taken after the volume is turned down, or a softer voice
    /// would look like a person's.
    func testTheVolumeOfTheVoiceIsInTheReference() throws {
        let engine = AVAudioEngine(), node = AVAudioPlayerNode()
        let format = AVAudioFormat(standardFormatWithSampleRate: 24_000, channels: 1)!
        engine.attach(node)
        engine.connect(node, to: engine.mainMixerNode, format: format)
        try engine.enableManualRenderingMode(.offline, format: format, maximumFrameCount: 1_024)
        final class Box: @unchecked Sendable { let lock = NSLock(); var samples: [Float] = [] }
        let box = Box()
        engine.mainMixerNode.installTap(onBus: 0, bufferSize: 1_024, format: nil) { buffer, _ in
            box.lock.withLock { box.samples += Array(UnsafeBufferPointer(start: buffer.floatChannelData![0], count: Int(buffer.frameLength))) }
        }
        try engine.start()
        let sound = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 48_000)!
        sound.frameLength = 48_000
        for i in 0..<48_000 { sound.floatChannelData![0][i] = sin(Float(i) * 0.1) * 0.5 }
        node.scheduleBuffer(sound)
        node.play()
        let out = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 1_024)!
        for i in 0..<40 {
            if i == 20 { node.volume = DarianTTSPlayer.softly }
            XCTAssertEqual(try engine.renderOffline(1_024, to: out), .success)
        }
        engine.stop()
        // The tap hands them over on a thread of its own.
        for _ in 0..<40 where box.lock.withLock({ box.samples.count < 30_000 }) { Thread.sleep(forTimeInterval: 0.05) }
        let samples = box.lock.withLock { box.samples }
        try XCTSkipIf(samples.count < 30_000, "No tap in offline rendering on this system")
        XCTAssertEqual(power(samples[8_000..<16_000]) - power(samples[24_000..<30_000]), -20 * log10(DarianTTSPlayer.softly), accuracy: 1.5)
    }
}
