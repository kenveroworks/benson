import XCTest
@testable import JarvisCore

/// The first command after an update must not wait for the voice pack to be prepared.
final class VoicePackWaitTests: XCTestCase {
    func testAnAnswerThatIsThereInTimeIsUsed() async {
        let quick = Task<String, Never> { "heard" }
        let value = await quick.value(within: 5)
        XCTAssertEqual(value, "heard")
    }

    func testASlowOneIsNotWaitedForAndGoesOn() async {
        let slow = Task<String, Never> {
            try? await Task<Never, Never>.sleep(nanoseconds: 600_000_000)
            return "prepared"
        }
        let started = ContinuousClock.now
        let value = await slow.value(within: 0.05)
        XCTAssertNil(value)
        XCTAssertLessThan(started.duration(to: .now), .milliseconds(500))
        let later = await slow.value
        XCTAssertEqual(later, "prepared", "it is still there for the next command")
    }

    func testNobodyWaitsForTheModelToBePrepared() {
        XCTAssertLessThan(WakeAndSTTManager.longestWaitForVoicePack(isPreparing: true), 0.5)
        // An ordinary load from disk takes a fraction of a second, and its text is better than the live words.
        XCTAssertGreaterThanOrEqual(WakeAndSTTManager.longestWaitForVoicePack(isPreparing: false), 1.5)
    }

    func testWordsForBensonsQuestionAreNeverSideTalk() {
        func mayIgnore(_ answers: Bool) -> Bool {
            IgnorePolicy.ignoreCouldBeHonored(fromOpenSession: true, turn: 1, untrustedOrigin: false, command: "Tea break.",
                                              wakeWord: "benson", engagedRecently: false, answersBenson: answers)
        }
        XCTAssertTrue(mayIgnore(false))
        XCTAssertFalse(mayIgnore(true))
    }
}
