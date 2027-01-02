import AVFoundation
import os
import XCTest
@testable import JarvisCore

/// When a turn ends: the end of speech counted from the audio, and the fallback timer.
final class TurnEndTests: XCTestCase {

    /// Where the rest could not be added any more, the end of a sentence is judged less hastily, and still never more slowly
    /// than by the words alone.
    func testTheEndIsJudgedLessHastilyWhereTheRestWouldBeLost() {
        func wait(_ base: Int, atLeast: Int) -> Int {
            SmartTurnController.targetSilenceMs(baseMs: base, probability: 0.95, partial: "search youtube for lofi beats", atLeastMs: atLeast)
        }
        XCTAssertEqual(wait(460, atLeast: 340), 340)
        XCTAssertEqual(wait(300, atLeast: 340), 300)
        XCTAssertEqual(wait(460, atLeast: 0), 160)
    }

    func testTheWindowsAndLinuxLexiconIsTheSame() throws {
        let windows = VoiceLexicon.repoSharedDirectory.deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("windows/resources/Shared/voice-lexicon.json")
        XCTAssertEqual(try Data(contentsOf: VoiceLexicon.repoSharedDirectory.appendingPathComponent("voice-lexicon.json")),
                       try Data(contentsOf: windows))
    }

    // MARK: - Fallback timer

    func testTheFallbackTimerStandsBackWhilePausesAreHeard() {
        func more(pause: Int = 0, heard: Int = 9_999, target: Int = 460, resumed: Int? = nil, text: Int = 850, fallback: Int = 850) -> Int? {
            VoiceEndpointPolicy.fallbackExtensionMs(
                pauseMs: pause, msSincePauseHeard: heard, targetMs: target, msSinceResumed: resumed, msSinceText: text, fallbackMs: fallback)
        }
        XCTAssertEqual(more(pause: 360, heard: 20), 200, "a pause that is still too short runs on")
        XCTAssertEqual(more(resumed: 100), 750, "the speaker went on and the words are not here yet")
        XCTAssertNil(more(), "a loud room: no pause was ever heard")
        XCTAssertNil(more(pause: 470, heard: 20), "the pause is long enough")
        XCTAssertNil(more(resumed: 900, text: 1_700), "a noise, not words")
        XCTAssertNil(more(pause: 200, heard: 20, text: 1_900), "sounds that come and go never hold a command for long")
        XCTAssertEqual(more(pause: 1_000, heard: 20, target: 2_200, text: 2_500, fallback: 850), 1_300, "words that must go on keep their wait")
    }

    func testWhoeverIsStillTalkingIsNotCutByTheTimer() {
        func more(voice: Int?, text: Int = 850) -> Int? {
            VoiceEndpointPolicy.fallbackExtensionMs(
                pauseMs: 0, msSincePauseHeard: 9_999, targetMs: 460, msSinceResumed: nil, msSinceText: text, msSinceVoice: voice, fallbackMs: 850)
        }
        XCTAssertEqual(more(voice: 40), 200, "a word the live transcript does not get")
        XCTAssertEqual(more(voice: 40, text: 3_000), 200)
        XCTAssertNil(more(voice: 40, text: 5_000), "a noise that never stops")
        XCTAssertNil(more(voice: 400), "a loud room in which nobody goes on")
        XCTAssertNil(more(voice: nil))
    }

    func testARequestThatWentOnTwiceGetsMoreTimeAtItsNextPauses() {
        func target(_ ms: Int = 460, pieces: Int, words: Int) -> Int {
            VoiceEndpointPolicy.targetSilenceMs(ms, goesOnAfter: pieces, words: words)
        }
        XCTAssertEqual(target(pieces: 1, words: 30), 460)
        XCTAssertEqual(target(pieces: 2, words: 12), 700)
        XCTAssertEqual(target(pieces: 3, words: 8), 460, "short orders one after the other")
        XCTAssertEqual(target(1_200, pieces: 3, words: 30), 1_200)
    }

    func testSomebodyWhoGetsStuckOnAWordIsNoLoop() {
        XCTAssertFalse(WakeAndSTTManager.looksLikeASRHallucinationLoop("Write that I am speaking for all the cooks in in in in all the kitchens here"))
        XCTAssertTrue(WakeAndSTTManager.looksLikeASRHallucinationLoop("so the the the the"))
        XCTAssertTrue(WakeAndSTTManager.looksLikeASRHallucinationLoop("But I'm not. I'm not. I'm not. I'm not."))
    }

    /// The rest of a sentence is noticed at once, however short the pause was that Benson took for its end: the command that
    /// was handed over there waits for it.
    func testTheVoiceThatGoesOnAfterACommandIsNoticedAtOnce() async throws {
        let onsets = OSAllocatedUnfairLock(initialState: 0), before = WakeAndSTTManager.voiceOnsetHook.withLock { $0 }
        WakeAndSTTManager.voiceOnsetHook.withLock { $0 = { onsets.withLock { $0 += 1 } } }
        defer { WakeAndSTTManager.voiceOnsetHook.withLock { $0 = before } }
        let ears = AudioRequestBox(), format = try XCTUnwrap(AVAudioFormat(standardFormatWithSampleRate: 16_000, channels: 1))
        let nothing = AudioTapCallbacks(onLevel: { _ in }, onAcousticSilence: { _ in }, onSpeechResumed: {}, onEarlybirdIdleSilence: {})
        func hear(_ sound: [Int16]) async throws {
            for start in stride(from: 0, to: sound.count, by: 320) {
                let buffer = try XCTUnwrap(AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 320))
                buffer.frameLength = 320
                for i in 0..<320 { buffer.floatChannelData?[0][i] = Float(sound[start + i]) / 32_768 }
                ears.append(buffer, at: ProcessInfo.processInfo.systemUptime, callbacks: nothing)
                try await Task.sleep(for: .milliseconds(20))
            }
        }
        ears.beginRecording()
        try await hear(SpeechLoudnessTests.speech(0.4, 6_000))
        XCTAssertEqual(onsets.withLock { $0 }, 1)
        ears.markCommandCommitted()
        try await hear(SpeechLoudnessTests.speech(0.2, 0))
        XCTAssertEqual(onsets.withLock { $0 }, 1, "a quiet room is nobody")
        try await hear(SpeechLoudnessTests.speech(0.2, 6_000))
        XCTAssertEqual(onsets.withLock { $0 }, 2)
    }

    // MARK: - Speech during the hand-over

    func testWhatWasSaidDuringTheHandOverIsHeardToo() {
        func start(muted: Int64 = 0, committed: Int64 = 48_000, speech: Int64) -> Int64? {
            WakeAndSTTManager.startOfWhatFollowed(mutedUntil: muted, committedUntil: committed, lastSpeech: speech)
        }
        XCTAssertEqual(start(speech: 52_800), 48_000, "went on while the command was handed over")
        XCTAssertEqual(start(muted: 50_000, speech: 52_800), 50_000, "Benson's own sound is left out")
        XCTAssertNil(start(speech: 48_000))
        XCTAssertNil(start(speech: 31_000))
        XCTAssertNil(start(muted: 60_000, speech: 52_800))
    }

    func testASoundAfterTheCommandAddsNothing() {
        XCTAssertTrue(WakeAndSTTManager.addsNothing(to: "Open het bericht.", "open het bericht"))
        XCTAssertTrue(WakeAndSTTManager.addsNothing(to: "¿Qué hora es?", "Qué hora es"))
        XCTAssertFalse(WakeAndSTTManager.addsNothing(to: "Open het bericht.", "Open het bericht van de school."))
        XCTAssertFalse(WakeAndSTTManager.addsNothing(to: "Remind me", "Remind Lee"))
    }

    func testTheBeginningIsHeardAgainOnlyWhenItIsStillThere() {
        func whole(end: Int64 = 90_000, usableFrom: Int64 = 0) -> Bool {
            WakeAndSTTManager.isWhole(commandStart: 1_000, end: end, usableFrom: usableFrom, kept: 262_144)
        }
        XCTAssertTrue(whole())
        XCTAssertTrue(whole(usableFrom: 1_000))
        XCTAssertFalse(whole(usableFrom: 40_000), "Benson's own sound, or others who talked, came in between")
        XCTAssertFalse(whole(end: 300_000), "too long ago")
    }

    // MARK: - End of speech from the audio

    func testQuietAudioEndsSpeechBeforeSileroSaysSo() {
        func quiet(_ rms: Float, after seconds: Double, probability: Float = 0.99, blockEndedAfter block: Double = 0.05) -> Bool {
            WakeAndSTTManager.hasGoneQuiet(
                rms: rms, hold: 0.002, lastLoudAt: 100, now: 100 + seconds,
                silero: .init(isReady: true, isVoiceActive: true, probability: probability, updatedAt: 100 + block))
        }
        XCTAssertTrue(quiet(0.0005, after: 0.16), "Silero's block still holds the last word")
        XCTAssertTrue(quiet(0.0005, after: 0.10), "a pause begins")
        XCTAssertFalse(quiet(0.0005, after: 0.06), "a gap between two words")
        XCTAssertFalse(quiet(0.0100, after: 0.16), "loud again")
        XCTAssertFalse(quiet(0.0005, after: 0.40, probability: 0.9, blockEndedAfter: 0.38), "a soft voice that Silero still hears")
        XCTAssertTrue(quiet(0.0005, after: 0.40, probability: 0.05, blockEndedAfter: 0.38))
        XCTAssertFalse(WakeAndSTTManager.hasGoneQuiet(
            rms: 0, hold: 0.002, lastLoudAt: 0, now: 100, silero: .init(isReady: true, isVoiceActive: true, probability: 1, updatedAt: 100)))
    }
}
