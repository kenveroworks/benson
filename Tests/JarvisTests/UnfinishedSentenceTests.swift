import Foundation
import XCTest
@testable import JarvisCore

/// A pause in the middle of a sentence: what is still open, and what counts as the rest of it.
final class UnfinishedSentenceTests: XCTestCase {
    private let open = [
        "the main problem with the design is", "tell Marcus that", "let the team know that", "what I like about it most is that",
        "write to Priya and say that", "my two favourite colours are", "the reason it failed was that", "I moved the meeting because",
        "send Leo a note saying the price includes", "the old one was faster than", "reply saying that we can come unless",
        "the files you need are", "message Dana and mention that", "Ask Claude whether",
        "I'd like a playlist called", "make a new folder and have it named", "there's a book I read titled",
        "what we found out yesterday is that", "how they explained it was that", "what you should know is"
    ]
    private let complete = [
        "what is that", "who is that", "show me where it is", "yes it is", "don't say that", "why did you say that", "explain that",
        "open that", "is that", "what time is it", "tell me what the weather is", "how good is that", "click on that", "send Anna that",
        "I know who they are", "that is what it was", "did he say that", "play the next song", "remind me who these people are",
        "delete that", "what I said", "what is that song called", "tell me how the file is named", "what kind of dog is that", "how they did that", "what it is", "never say that", "are you sure about that", "find out where the nearest cafe is"
    ]

    func testSentencesThatNeedMoreAreOpen() {
        for text in open {
            XCTAssertTrue(UnfinishedSentence.endsOpen(text), text)
            XCTAssertTrue(UnfinishedSentence.endsOpen(text + "."), "a full stop from the recognizer changes nothing: \(text)")
            XCTAssertTrue(UnfinishedSentence.isUnfinished(text), text)
        }
    }

    func testCompleteSentencesAreNot() {
        for text in complete { XCTAssertFalse(UnfinishedSentence.endsOpen(text), text) }
    }

    func testAnOpenSentenceGetsTimeToGoOn() {
        let context = VoiceEndpointPolicy.Context(usingEarlybird: true)
        let done = VoiceEndpointPolicy.targetSilenceMs(for: "tell Marcus the build is ready", context: context)
        for text in open {
            XCTAssertGreaterThan(VoiceEndpointPolicy.targetSilenceMs(for: text, context: context), done, text)
        }
    }

    func testTheRestOfAMessageNeedsNoName() {
        // It reads like talk about someone or something else, because it is what the message says.
        for (said, gap) in [("Send Leo a message saying the demo went well", 2.0), ("tell the group I'm on my way", 2.8),
                            ("the thing I noticed is that", 5.0), ("reply to Priya and", 4.0)] {
            XCTAssertTrue(UnfinishedSentence.isRest(of: said, gap: gap), said)
        }
        XCTAssertFalse(UnfinishedSentence.isRest(of: "open Spotify", gap: 0.5), "a finished command says nothing about what follows")
        XCTAssertFalse(UnfinishedSentence.isRest(of: "tell the group I'm on my way", gap: 12), "too late to be the same sentence")
        XCTAssertFalse(UnfinishedSentence.isRest(of: "the thing I noticed is that", gap: 12))
    }

    func testWhenSpeechMayStillJoinACommand() {
        XCTAssertEqual(UnfinishedSentence.joinWindow(after: "open Spotify"), WakeAndSTTManager.continuationMergeWindowSeconds)
        XCTAssertGreaterThan(UnfinishedSentence.joinWindow(after: "tell Anna I'm late"), UnfinishedSentence.joinWindow(after: "open Spotify"))
        XCTAssertGreaterThan(UnfinishedSentence.joinWindow(after: "tell Anna that"), UnfinishedSentence.joinWindow(after: "tell Anna I'm late"))
    }

    // MARK: - Nothing runs while the user is still talking

    func testALongSentenceHoldsUntilItEnds() {
        let rest = "and then we should look at the second page as well since the numbers there do not match the ones on the first"
        for heldMs in stride(from: 1_000, through: 45_000, by: 4_000) {
            XCTAssertEqual(VoiceHoldPolicy.decide(utterance: rest, heldMs: heldMs, ended: false, continuesCommand: true), .hold, "\(heldMs) ms")
            XCTAssertEqual(VoiceHoldPolicy.decide(utterance: "no wait \(rest)", heldMs: heldMs, ended: false), .hold, "\(heldMs) ms")
            XCTAssertTrue(VoiceHoldPolicy.continuesAfterPause(heldMs: heldMs))
        }
        XCTAssertEqual(VoiceHoldPolicy.decide(utterance: rest, heldMs: 30_000, ended: true, continuesCommand: true), .redirect)
        XCTAssertGreaterThan(VoiceHoldPolicy.openSentenceGraceSeconds, VoiceHoldPolicy.steeringGraceSeconds)
    }
}
