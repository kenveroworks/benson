import XCTest
@testable import JarvisCore

/// The pause that may end a command: the words have to be there when the command is complete.
final class CommandPauseTests: XCTestCase {

    // MARK: - When a pause is one

    func testAPauseBeginsAfterATenthOfASecondWithAnyBufferSize() {
        for step in [0.0107, 0.02, 0.05, 0.0853] {
            var pause = PauseReport()
            // Buffers arrive a little early or late.
            let first = (1...20).lazy.map { Double($0) * step - 0.002 }.first { pause.quiet(for: $0) != nil } ?? 9
            XCTAssertGreaterThanOrEqual(first, 0.09, "\(step)")
            XCTAssertLessThanOrEqual(first, 0.09 + step, "\(step)")
        }
        var pause = PauseReport()
        XCTAssertNil(pause.quiet(for: 0.06), "a gap between two words")
        XCTAssertEqual(pause.quiet(for: 0.0999), 100)
        XCTAssertEqual(WakeAndSTTManager.finalPassStartSilenceMs, 90)
        XCTAssertLessThanOrEqual(VoiceLexicon.builtIn.endpoint.perceptionWarmupMs, WakeAndSTTManager.finalPassStartSilenceMs, "the first look starts with it")
    }

    func testSpeechThatGoesOnAfterAReportedPauseAlwaysSaysSo() {
        var pause = PauseReport()
        XCTAssertNotNil(pause.quiet(for: 0.10))
        XCTAssertTrue(pause.speech(after: 0.12, inCommand: true, now: 10), "shorter than the 160 ms that count without a report")
        XCTAssertFalse(pause.speech(after: 0.02, inCommand: true, now: 10.02), "once is enough")
        XCTAssertNotNil(pause.quiet(for: 0.10))
        XCTAssertTrue(pause.speech(after: 0.12, inCommand: true, now: 10.14), "a second pause right after it is one too")
    }

    func testSpeechThatGoesOnWithoutAReport() {
        var pause = PauseReport()
        XCTAssertFalse(pause.speech(after: 0.08, inCommand: true, now: 10))
        XCTAssertTrue(pause.speech(after: 0.17, inCommand: true, now: 11))
        XCTAssertFalse(pause.speech(after: 0.17, inCommand: true, now: 11.1), "not twice in 150 ms")
        XCTAssertNotNil(pause.quiet(for: 0.3))
        XCTAssertFalse(pause.speech(after: 0.3, inCommand: false, now: 12), "the command is over")
        XCTAssertFalse(pause.speech(after: 0.02, inCommand: true, now: 13), "and the next one knows nothing of that pause")
    }

    // MARK: - What the pass at the pause is good for

    private let pass = FinalPassCover(sessionGen: 7, windowStart: 32_000, windowSamples: 40_000, lastSpeechCursor: 70_000)

    func testTheCommitUsesThePassThatStartedAtThePause() {
        var commit = pass
        XCTAssertTrue(pass.includes(commit))
        commit.windowSamples += 1_800
        commit.lastSpeechCursor += 640
        XCTAssertTrue(pass.includes(commit), "only the quiet at the end of speech came after it")
    }

    /// The "ts" of "sheets" is as quiet as a pause, and comes when the pass has begun.
    func testTheSoftEndOfAWordIsHeardToo() {
        var pass = pass
        XCTAssertFalse(pass.misses(softEnd: 80_000), "where it ends is not known")
        pass.end = 72_000
        XCTAssertFalse(pass.misses(softEnd: 0))
        XCTAssertFalse(pass.misses(softEnd: 72_600))
        XCTAssertTrue(pass.misses(softEnd: 73_600))
        // For the length of a syllable. What is that quiet for longer is somebody else.
        var voice = FrontVoice()
        XCTAssertNil(voice.isSomebodyElse(rms: 0.1, isSpeech: true, pauseBelow: 0.02, now: 10))
        XCTAssertEqual(voice.isSomebodyElse(rms: 0.01, isSpeech: true, pauseBelow: 0.02, now: 10.2), 10)
        XCTAssertTrue(voice.maySoftlyEnd(now: 10.2))
        XCTAssertFalse(voice.maySoftlyEnd(now: 10.4))
    }

    /// "Mute" right behind a command counts at once, though the pass hears both together.
    func testWhatWasSaidBehindACommandIsKnown() {
        func mutes(_ heard: String, _ command: String) -> Bool {
            FinalPassCover.words(in: heard, behind: command).map { MuteOrder($0, wakeWord: "benson") == .alone } ?? false
        }
        XCTAssertTrue(mutes("Open my calendar. Mute.", "open my calendar"))
        XCTAssertTrue(mutes("Open my calendar mute", "Open my calendar."))
        XCTAssertFalse(mutes("Play the video on mute.", "Play the video"), "part of that command")
        XCTAssertFalse(mutes("Open my calendar.", "open my calendar"), "nothing came behind it")
        XCTAssertFalse(mutes("Mute.", "open my calendar"), "the command itself was not heard")
        XCTAssertEqual(FinalPassCover.words(in: "Open my calendar and mute yourself", behind: "open my calendar"), "and mute yourself")
    }

    func testAPassThatMissedSomethingIsNotUsed() {
        func commit(_ change: (inout FinalPassCover) -> Void) -> Bool {
            var commit = pass
            change(&commit)
            return pass.includes(commit)
        }
        XCTAssertFalse(commit { $0.lastSpeechCursor += 1_600 }, "a word came after it")
        XCTAssertFalse(commit { $0.windowStart -= 16_000 }, "it is joined to the command before")
        XCTAssertFalse(commit { $0.windowSamples += 64_000 }, "seconds of something after it")
        // Why the pass has to be taken before the commit raises the generation: for a while no command used the pass of its own
        // pause, and each waited for a second one.
        XCTAssertFalse(commit { $0.sessionGen += 1 }, "another command")
    }

    // MARK: - Where the name ends, known before the pause

    func testTheEndOfTheNameCountsOnceEnoughWasSaidAfterIt() {
        func words(_ said: String, from start: Double) -> [RecognizedWord] {
            said.split(separator: " ").enumerated().map {
                RecognizedWord(text: String($0.element), start: start + Double($0.offset) * 0.3, end: start + Double($0.offset) * 0.3 + 0.25, confidence: 0.9)
            }
        }
        let said = words("Benson, dim the lamp over the piano", from: 0.7)
        func isSteady(after seconds: Double) throws -> Bool {
            let clip = Int(seconds * 16_000)
            let cut = try XCTUnwrap(WakeWordAudioCut.cutSamples(words: said.filter { $0.end <= seconds }, wakeWord: "benson", clipSamples: clip))
            return WakeWordAudioCut.isSteady(cut: cut, clipSamples: clip)
        }
        XCTAssertFalse(try isSteady(after: 1.6), "\"Benson, dim the\": the name's end still moves")
        XCTAssertTrue(try isSteady(after: 2.2))
    }

    func testAWordThatWasHeardBeforeIsNotLostWithTheName() {
        // The pass behind the name is held against what was heard behind it before, which is only the beginning.
        XCTAssertFalse(CommandTranscriber.losesWords("Dim the lamp over the piano.", comparedWith: "dim the lamp"))
        XCTAssertFalse(CommandTranscriber.losesWords("Dim the lamp over the piano.", comparedWith: "dimmed the lam"), "the name in front changed the first word")
        XCTAssertTrue(CommandTranscriber.losesWords("The lamp over the piano.", comparedWith: "dim the lamp"))
        XCTAssertTrue(CommandTranscriber.losesWords("Yeah.", comparedWith: "dim the lamp"))
    }

    /// The commit raises the session's generation in several places, and none may come before the pass is taken.
    func testThePassIsTakenBeforeTheGenerationIsRaised() throws {
        let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("Sources/Jarvis/Audio/WakeAndSTTManager.swift")
        let source = try String(contentsOf: file, encoding: .utf8)
        let from = try XCTUnwrap(source.range(of: "    private func commitCommand() {"))
        let to = try XCTUnwrap(source.range(of: "\n    }\n", range: from.upperBound..<source.endIndex))
        let commit = source[from.upperBound..<to.lowerBound]
        let taken = try XCTUnwrap(commit.range(of: "let startedAtPause = takeFinalPassForCommit("))
        XCTAssertNotNil(commit.range(of: "sessionGeneration += 1", range: taken.upperBound..<commit.endIndex))
        XCTAssertNil(commit.range(of: "sessionGeneration += 1", range: commit.startIndex..<taken.lowerBound))
        XCTAssertNil(commit.range(of: "takeFinalPassForCommit(", range: taken.upperBound..<commit.endIndex))
    }
}
