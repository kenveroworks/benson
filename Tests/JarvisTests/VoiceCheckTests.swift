import XCTest
@testable import JarvisCore

@MainActor
final class VoiceCheckTests: XCTestCase {
    private let base = SpeakerVerifierController.defaultSimilarityThreshold

    private func judge(_ score: Float?, _ seconds: Double?) -> VoiceCheck.Answer {
        VoiceCheck.judge(score: score, speechSeconds: seconds, base: base).answer
    }

    private func direction(_ axis: Int, tilt: Float = 0) -> [Float] {
        var v = [Float](repeating: 0, count: SpeakerVerifierController.embeddingDim)
        v[axis] = 1
        v[200] = tilt
        return v
    }

    func testTheLimitGoesByHowMuchWasSaid() {
        XCTAssertEqual(judge(0.53, 3), .yes)
        XCTAssertEqual(judge(0.48, 3), .no)
        XCTAssertEqual(judge(0.48, 0.8), .yes, "a short command scores lower in the same voice")
        XCTAssertEqual(judge(0.40, 0.8), .no)
        XCTAssertEqual(judge(0.48, nil), .yes, "speech and noise could not be told apart")
        XCTAssertEqual(judge(0.40, nil), .no)
    }

    func testAWordOrTwoCanBeTooLittleToTell() {
        XCTAssertEqual(judge(0.47, 0.4), .yes)
        XCTAssertEqual(judge(0.35, 0.4), .unsure)
        XCTAssertEqual(judge(0.10, 0.4), .no, "surely someone else, however short")
        XCTAssertEqual(judge(0.35, 0.7), .no, "that is enough to tell")
        XCTAssertEqual(judge(nil, 2), .failed)
        XCTAssertEqual(judge(.nan, 2), .failed)
    }

    func testAWordOrTwoCountRightAfterTheVoiceWasKnown() {
        let short = VoiceCheck(answer: .unsure, score: 0.35, speechSeconds: 0.4)
        XCTAssertTrue(short.allowsCommand(known: 5))
        XCTAssertFalse(short.allowsCommand(known: 60))
        XCTAssertFalse(short.allowsCommand(known: nil))
        XCTAssertTrue(VoiceCheck(answer: .yes).allowsCommand(known: nil))
        XCTAssertFalse(VoiceCheck(answer: .no).allowsCommand(known: 1), "someone else in the middle of a conversation")
        XCTAssertFalse(VoiceCheck(answer: .failed).allowsCommand(known: 1), "nobody gets through because the check does not run")
    }

    func testOnlyAClearYesAllowsWhatACardAsks() {
        XCTAssertEqual(SpeakerVerifierController.approval(.init(answer: .yes, score: 0.6)), .accepted(score: 0.6))
        XCTAssertEqual(SpeakerVerifierController.approval(.init(answer: .no, score: 0.1)), .rejected(score: 0.1))
        XCTAssertEqual(SpeakerVerifierController.approval(.init(answer: .unsure, score: 0.4)), .tooShort)
        XCTAssertEqual(SpeakerVerifierController.approval(.init(answer: .failed)), .tooShort)
    }

    /// One "allow" says little about a voice. What was said before at the same question is judged with it, by the same limits.
    func testTriesAtOneQuestionAreJudgedTogether() {
        XCTAssertEqual(SpeakerVerifierController.together([7], with: []), [])
        XCTAssertEqual(SpeakerVerifierController.together([7], with: [[5]]), [[5, 7]])
        XCTAssertEqual(SpeakerVerifierController.together([7], with: [[3], [5]]), [[5, 7], [3, 5, 7]])
        XCTAssertTrue(SpeakerVerifierController.ApprovalCheck.tooShort.mayHaveBeenTheUser)
        XCTAssertTrue(SpeakerVerifierController.ApprovalCheck.rejected(score: 0.40).mayHaveBeenTheUser)
        XCTAssertFalse(SpeakerVerifierController.ApprovalCheck.rejected(score: 0.10).mayHaveBeenTheUser, "it helps nobody else that the user was heard before")
        XCTAssertTrue(SpeakerVerifierController.ApprovalCheck.accepted(score: 0.5).isYes)
        XCTAssertTrue(SpeakerVerifierController.ApprovalCheck.unavailable.isYes)
        XCTAssertFalse(SpeakerVerifierController.ApprovalCheck.tooShort.isYes)
        XCTAssertFalse(SpeakerVerifierController.ApprovalCheck.rejected(score: 0.9).isYes)
    }

    /// Three quick answers were refused in a row on 26 December, for closing the Calculator.
    func testAQuickYesIsEnoughForASmallQuestion() {
        let quick = VoiceCheck(answer: .unsure, score: 0.31, speechSeconds: 0.4)
        func result(_ check: VoiceCheck, minor: Bool = true, known: Double? = 12, others: Bool = false) -> SpeakerVerifierController.ApprovalCheck {
            SpeakerVerifierController.approval(check, isMinor: minor, known: known, others: others)
        }
        XCTAssertEqual(result(quick), .accepted(score: 0.31))
        XCTAssertEqual(result(quick, minor: false), .tooShort, "sending, paying and deleting need a clear voice or a click")
        XCTAssertEqual(result(quick, others: true), .tooShort, "someone else was heard since")
        XCTAssertEqual(result(quick, known: 61), .tooShort)
        XCTAssertEqual(result(quick, known: nil), .tooShort)
        XCTAssertEqual(result(.init(answer: .no, score: 0.1, speechSeconds: 0.4)), .rejected(score: 0.1), "plainly another voice")
        XCTAssertEqual(result(.init(answer: .failed)), .tooShort, "nobody gets through because the check does not run")
    }

    func testOnlyWhatIsEasyToTakeBackIsASmallQuestion() {
        func risk(_ step: ActionStep, _ context: SafetyOutboundContext = .init()) -> SafetyRisk? {
            SafetyGate.evaluateRisk(for: step, frontmostApp: "Brave Browser", webTainted: true, outbound: context)
        }
        XCTAssertEqual(risk(ActionStep(op: "close_app", target: "Safari"))?.isMinor, true)
        XCTAssertEqual(risk(ActionStep(op: "close_app", target: "Safari"))?.withTargetRect(.zero).isMinor, true)
        var runs = SafetyOutboundContext()
        runs.runsNext = "npm run deploy"
        for (step, context) in [(ActionStep(op: "open_app", target: "Terminal"), runs), (ActionStep(op: "shell", command: "rm -rf Documents"), .init()),
                                (ActionStep(op: "schedule", label: "x", then_command: "email the report to them", delay_s: 600), .init()),
                                (ActionStep(op: "applescript", script: "tell application \"Finder\" to empty trash"), .init())] {
            XCTAssertEqual(risk(step, context)?.isMinor, false, step.op)
        }
    }

    func testOnlyALongClearSentenceTeachesItAnything() {
        XCTAssertTrue(VoiceCheck(answer: .yes, score: 0.7, speechSeconds: 2).isWorthLearning)
        XCTAssertFalse(VoiceCheck(answer: .yes, score: 0.55, speechSeconds: 2).isWorthLearning)
        XCTAssertFalse(VoiceCheck(answer: .yes, score: 0.7, speechSeconds: 0.8).isWorthLearning)
        XCTAssertFalse(VoiceCheck(answer: .yes, score: 0.7).isWorthLearning)
    }

    /// The recording always begins a second or two before the words. Only the words count.
    func testSilenceAroundAWordIsNotSpeech() throws {
        let word = Array(FakeVoiceIDMicrophone.voice(seconds: 0.4).suffix(6_400))
        let clip = [Int16](repeating: 3, count: 24_000) + word + [Int16](repeating: 3, count: 14_000)
        let found = try XCTUnwrap(VoiceIDRecording.voice(in: clip))
        XCTAssertLessThan(found.seconds, VoiceCheck.enoughSeconds)
        XCTAssertGreaterThan(found.seconds, 0.2)
        XCTAssertLessThan(found.samples.count, 12_000)
        XCTAssertNil(VoiceIDRecording.voice(in: [Int16](repeating: 3, count: 24_000)))
    }

    /// It used to let everybody through on a microphone it had not been set up with.
    func testAnotherMicrophoneIsComparedWithTheVoiceItKnows() throws {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("voice-\(UUID().uuidString).json")
        defer { try? FileManager.default.removeItem(at: file) }
        let verifier = SpeakerVerifierController(profilesURL: file)
        XCTAssertNil(verifier.likeness(of: direction(0), deviceID: "desk"))
        verifier.startOver(deviceID: "desk")
        for _ in 0..<3 { _ = verifier.keep(direction(0), deviceID: "desk") }
        XCTAssertEqual(try XCTUnwrap(verifier.likeness(of: direction(0), deviceID: "headphones")), 1, accuracy: 0.001)
        XCTAssertEqual(try XCTUnwrap(verifier.likeness(of: direction(1), deviceID: "headphones")), 0, accuracy: 0.001)
        // Once it was set up here too, only that counts.
        verifier.startOver(deviceID: "headphones")
        for _ in 0..<3 { _ = verifier.keep(direction(1), deviceID: "headphones") }
        XCTAssertEqual(try XCTUnwrap(verifier.likeness(of: direction(0), deviceID: "headphones")), 0, accuracy: 0.001)
        XCTAssertNil(verifier.likeness(of: [1, 0], deviceID: "desk"))
    }

    func testTheVoiceIsKnownWhileTheWordsAreStillBeingSaid() {
        var voice = LiveVoice()
        voice.newCapture()
        XCTAssertFalse(voice.isKnown)
        XCTAssertTrue(voice.begin(at: 10))
        XCTAssertFalse(voice.begin(at: 11), "one look at a time")
        voice.finish(.init(answer: .unsure), capture: voice.capture)
        XCTAssertFalse(voice.isKnown, "a word or two wait for the end of the sentence")
        XCTAssertFalse(voice.begin(at: 10.1))
        XCTAssertTrue(voice.begin(at: 10.5))
        voice.finish(.init(answer: .no), capture: voice.capture)
        XCTAssertTrue(voice.begin(at: 11))
        voice.finish(.init(answer: .yes), capture: voice.capture)
        XCTAssertTrue(voice.isKnown)
        XCTAssertFalse(voice.begin(at: 20), "known is known")
    }

    func testAnAnswerForTheSentenceBeforeCountsForNothing() {
        var voice = LiveVoice()
        voice.newCapture()
        let before = voice.capture
        XCTAssertTrue(voice.begin(at: 10))
        voice.newCapture()
        voice.finish(.init(answer: .yes), capture: before)
        XCTAssertFalse(voice.isKnown)
        XCTAssertTrue(voice.begin(at: 10.1))
    }

    func testTheLogHasNumbersAndNoWords() {
        XCTAssertEqual(VoiceCheck(answer: .no, score: 0.312, speechSeconds: 1.24).summary,
                       "Voice ID: not your voice, score 0.31, 1.2 s of speech")
        XCTAssertEqual(VoiceCheck(answer: .failed).summary, "Voice ID: could not check")
    }

    func testTheBarSaysWhy() {
        let state = AppState.shared
        defer { state.hideVoiceIDRejection() }
        state.showVoiceIDRejection(VoiceCheck(answer: .unsure).note)
        XCTAssertEqual(state.voiceIDRejectionNote, "Voice ID: say a bit more")
        state.showVoiceIDRejection()
        XCTAssertEqual(state.voiceIDRejectionNote, VoiceCheck(answer: .no).note)
    }
}
