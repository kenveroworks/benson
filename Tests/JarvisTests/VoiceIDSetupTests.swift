import XCTest
@testable import JarvisCore

/// A microphone and a saved voice for the setup, without either.
@MainActor
final class FakeVoiceIDMicrophone {
    var count: Int
    var hearsVoice: Bool
    var isOn = true
    var isRecording = false
    var result: SpeakerVerifierController.RecordingResult?
    var log: [String] = []
    private var time: Int64 = 0

    init(count: Int = 0, hearsVoice: Bool = true) {
        self.count = count
        self.hearsVoice = hearsVoice
    }

    /// Half a second of quiet, then syllables.
    static func voice(seconds: Double) -> [Int16] {
        let total = Int((seconds + 0.5) * 16_000)
        return (0..<total).map { i in
            guard i > 8_000 else { return Int16(i % 7) }
            let t = Double(i) / 16_000
            return Int16(6_000 * (0.35 + 0.65 * abs(sin(t * 9) * sin(t * 2.3))) * sin(t * 2 * .pi * 170))
        }
    }

    var tools: VoiceIDSetup.Tools {
        VoiceIDSetup.Tools(
            begin: { guard self.isOn else { return false }; self.isRecording = true; return true },
            end: { self.isRecording = false },
            cursor: { self.time += 2_000; return self.time },
            audio: { from in
                let voice = Self.voice(seconds: 4)
                guard self.hearsVoice else { return [Int16](repeating: 2, count: 48_000) }
                // The level asks for the last 60 ms, the button for everything.
                return self.time - from == 960 ? Array(voice[(Int(from) * 7) % 50_000..<(Int(from) * 7) % 50_000 + 960]) : voice
            },
            startOver: { self.log.append("start over"); self.count = 0 },
            forgetUnfinished: { self.log.append("forget") },
            count: { self.count },
            keep: { _ in
                if let result = self.result { return result }
                self.count += 1
                return .kept(self.count)
            },
            finished: { self.log.append("finished") }
        )
    }
}

@MainActor
final class VoiceIDSetupTests: XCTestCase {
    private func direction(_ axis: Int, tilt: Float = 0) -> [Float] {
        var v = [Float](repeating: 0, count: SpeakerVerifierController.embeddingDim)
        v[axis] = 1
        v[200] = tilt
        return v
    }

    private func temporaryFile() -> URL {
        FileManager.default.temporaryDirectory.appendingPathComponent("voice-\(UUID().uuidString).json")
    }

    // MARK: The recording

    func testOnlySpeechIsKept() throws {
        let quiet = [Int16](repeating: 3, count: 32_000)
        let voice = Array(FakeVoiceIDMicrophone.voice(seconds: 3).dropFirst(8_000))
        let speech = try XCTUnwrap(VoiceIDRecording.speech(in: quiet + voice + quiet))
        XCTAssertEqual(Double(speech.count) / 16_000, 3, accuracy: 0.35)
    }

    func testTooLittleSpeechIsNotARecording() {
        let quiet = [Int16](repeating: 3, count: 48_000)
        let word = Array(FakeVoiceIDMicrophone.voice(seconds: 0.6).dropFirst(8_000))
        let click = [Int16](repeating: 20_000, count: 500)
        let steadyNoise = (0..<64_000).map { Int16(900 * sin(Double($0) * 0.7)) }
        XCTAssertNil(VoiceIDRecording.speech(in: []))
        XCTAssertNil(VoiceIDRecording.speech(in: quiet))
        XCTAssertNil(VoiceIDRecording.speech(in: quiet + word + quiet))
        XCTAssertNil(VoiceIDRecording.speech(in: quiet + click + quiet + click))
        XCTAssertNil(VoiceIDRecording.speech(in: steadyNoise))
    }

    func testEveryRecordingHasItsOwnSentence() {
        let sentences = (0..<SpeakerVerifierController.mostRecordings).map { VoiceIDRecording.sentence($0, wakePhrase: "Hey Athena") }
        XCTAssertEqual(Set(sentences).count, SpeakerVerifierController.mostRecordings)
        XCTAssertTrue(sentences[0].hasPrefix("Hey Athena,"))
        let extra = SpeakerVerifierController.fewestRecordings..<SpeakerVerifierController.mostRecordings
        XCTAssertEqual(Set(extra.map(VoiceIDRecording.hint)).count, extra.count)
    }

    // MARK: The steps

    func testFiveSentencesOneAfterTheOther() async {
        let microphone = FakeVoiceIDMicrophone()
        let setup = VoiceIDSetup(wakePhrase: "Benson", adding: false, tools: microphone.tools)
        setup.record()
        for spoken in 1...5 {
            XCTAssertEqual(setup.step, .recording)
            XCTAssertTrue(microphone.isRecording)
            await setup.said()
            XCTAssertEqual(setup.count, spoken)
        }
        XCTAssertEqual(setup.step, .finished)
        XCTAssertFalse(microphone.isRecording, "Benson listens again once the setup is done")
        XCTAssertEqual(microphone.log, ["start over", "finished"])
        setup.record()
        await setup.said()
        XCTAssertEqual(setup.count, 6)
        XCTAssertEqual(setup.step, .finished)
        setup.close()
    }

    /// Three were enough once. Adding to such a voice goes on until there are five.
    func testAVoiceWithThreeGoesOnToFive() async {
        let microphone = FakeVoiceIDMicrophone(count: 3)
        let setup = VoiceIDSetup(wakePhrase: "Benson", adding: true, tools: microphone.tools)
        XCTAssertEqual(setup.progress, "4 of 5")
        setup.record()
        await setup.said()
        XCTAssertEqual(setup.step, .recording)
        await setup.said()
        XCTAssertEqual(setup.step, .finished)
        XCTAssertEqual(setup.count, 5)
        XCTAssertEqual(microphone.log, [], "whoever turned Voice ID off finds it off")
        setup.close()
    }

    /// It waits for the person: nothing ends the recording but the button.
    func testARecordingGoesOnUntilTheButton() async throws {
        let microphone = FakeVoiceIDMicrophone()
        let setup = VoiceIDSetup(wakePhrase: "Benson", adding: false, tools: microphone.tools)
        setup.record()
        try await Task.sleep(for: .milliseconds(400))
        XCTAssertEqual(setup.step, .recording)
        XCTAssertEqual(setup.count, 0)
        XCTAssertGreaterThan(setup.levels.max() ?? 0, 0.3, "the level moves with the voice")
        setup.close()
        XCTAssertFalse(microphone.isRecording)
        XCTAssertEqual(microphone.log, ["start over", "forget"])
    }

    func testAProblemKeepsWhatWasRecorded() async {
        let microphone = FakeVoiceIDMicrophone()
        let setup = VoiceIDSetup(wakePhrase: "Benson", adding: false, tools: microphone.tools)
        setup.record()
        await setup.said()
        microphone.hearsVoice = false
        await setup.said()
        guard case .problem = setup.step else { return XCTFail("\(setup.step)") }
        XCTAssertEqual(setup.count, 1)
        XCTAssertFalse(microphone.isRecording)
        microphone.hearsVoice = true
        microphone.result = .differentVoice
        setup.record()
        await setup.said()
        guard case .problem = setup.step else { return XCTFail("\(setup.step)") }
        microphone.result = nil
        setup.record()
        await setup.said()
        XCTAssertEqual(setup.count, 2)
        setup.close()

        microphone.isOn = false
        let deaf = VoiceIDSetup(wakePhrase: "Benson", adding: false, tools: microphone.tools)
        deaf.record()
        guard case .problem = deaf.step else { return XCTFail("\(deaf.step)") }
    }

    // MARK: The saved voice

    func testUpToTenRecordings() {
        let file = temporaryFile()
        defer { try? FileManager.default.removeItem(at: file) }
        let verifier = SpeakerVerifierController(profilesURL: file)
        XCTAssertEqual(verifier.keep(direction(0), deviceID: "mic"), .failed, "nothing was started")
        verifier.startOver(deviceID: "mic")
        XCTAssertEqual(verifier.keep(direction(0), deviceID: "mic"), .kept(1))
        XCTAssertEqual(verifier.keep(direction(0, tilt: 0.4), deviceID: "mic"), .kept(2))
        XCTAssertEqual(verifier.keep(direction(0, tilt: -0.4), deviceID: "mic"), .kept(3))
        XCTAssertEqual(verifier.keep(direction(1), deviceID: "mic"), .differentVoice, "already before it is complete")
        XCTAssertEqual(verifier.keep(direction(0, tilt: 0.2), deviceID: "mic"), .kept(4))
        XCTAssertFalse(verifier.isEnrolled)
        XCTAssertEqual(verifier.keep(direction(0, tilt: -0.2), deviceID: "mic"), .kept(5))
        XCTAssertTrue(verifier.isEnrolled)
        XCTAssertEqual(verifier.keep(direction(1), deviceID: "mic"), .differentVoice)
        XCTAssertEqual(verifier.recordingCount(deviceID: "mic"), 5)
        for count in 6...10 { XCTAssertEqual(verifier.keep(direction(0, tilt: 0.5), deviceID: "mic"), .kept(count)) }
        XCTAssertEqual(verifier.keep(direction(0), deviceID: "mic"), .failed)
        XCTAssertEqual(SpeakerVerifierController(profilesURL: file).recordingCount(deviceID: "mic"), 10)
        XCTAssertEqual(verifier.recordingCount(deviceID: "another mic"), 0)
    }

    func testTheOldVoiceStaysUntilTheNewOneIsComplete() {
        let file = temporaryFile()
        defer { try? FileManager.default.removeItem(at: file) }
        let verifier = SpeakerVerifierController(profilesURL: file)
        verifier.startOver()
        for _ in 0..<5 { _ = verifier.keep(direction(0)) }
        verifier.startOver()
        XCTAssertEqual(verifier.keep(direction(5)), .kept(1))
        verifier.forgetUnfinishedSetup()
        XCTAssertEqual(verifier.recordingCount(), 5)
        XCTAssertEqual(verifier.keep(direction(5)), .differentVoice, "the old voice is still the saved one")
        verifier.startOver()
        for _ in 0..<5 { _ = verifier.keep(direction(5)) }
        XCTAssertEqual(verifier.keep(direction(5)), .kept(6))
        XCTAssertEqual(verifier.keep(direction(0)), .differentVoice)
    }

    /// Push-to-talk and the microphone button teach Benson the voice, whoever presses them.
    func testOnlyTheSameVoiceIsLearnedFrom() throws {
        let mine = direction(0)
        XCTAssertNil(SpeakerVerifierController.adapted(mine, by: direction(1), threshold: 0.52))
        let learned = try XCTUnwrap(SpeakerVerifierController.adapted(mine, by: direction(0, tilt: 0.5), threshold: 0.52))
        XCTAssertGreaterThan(learned[200], 0)
        XCTAssertGreaterThan(SpeakerVerifierController.cosineSimilarity(learned, mine), 0.99)
    }

    /// Never a silent no: the bar says that Voice ID let the words go.
    func testTheBarSaysWhenVoiceIDSaysNo() {
        let state = AppState.shared
        state.showVoiceIDRejection()
        XCTAssertTrue(state.isVoiceIDRejectionShown)
        state.hideVoiceIDRejection()
        XCTAssertFalse(state.isVoiceIDRejectionShown)
    }

    func testAVoiceSavedBeforeHasThreeRecordings() throws {
        let file = temporaryFile()
        defer { try? FileManager.default.removeItem(at: file) }
        let numbers = direction(0).map { String($0) }.joined(separator: ",")
        try Data("""
        {"version":1,"embeddingDim":256,"profiles":{"mic":{"centroid":[\(numbers)],"sampleCount":41,"updatedAt":780000000}}}
        """.utf8).write(to: file)
        let verifier = SpeakerVerifierController(profilesURL: file)
        XCTAssertEqual(verifier.recordingCount(deviceID: "mic"), 3)
        XCTAssertEqual(verifier.keep(direction(0), deviceID: "mic"), .kept(4))
    }
}
