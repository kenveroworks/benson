import XCTest
@testable import JarvisCore

/// How long Benson keeps listening after it was last used, and what counts as use.
final class OpenMicWindowTests: XCTestCase {

    // MARK: - The rules

    func testItEndsAfterTheChosenTimeWithoutUse() {
        for minutes in OpenMicWindow.choices {
            var window = OpenMicWindow(startedAt: 1_000)
            window.used(at: 1_000)
            XCTAssertNil(window.ending(at: 1_000 + Double(minutes) * 60 - 1, minutes: minutes))
            XCTAssertEqual(window.ending(at: 1_000 + Double(minutes) * 60, minutes: minutes), .silence)
        }
    }

    func testEveryUseStartsTheTimeAgain() {
        var window = OpenMicWindow(startedAt: 0)
        for now in stride(from: 0.0, through: 3_600, by: 290) {
            XCTAssertNil(window.ending(at: now, minutes: 5))
            window.used(at: now)
        }
    }

    func testTalkWithSomeoneElseDoesNotKeepItOn() {
        var window = OpenMicWindow(startedAt: 0)
        window.used(at: 0)
        window.heardSideTalk()
        window.heardSideTalk()
        XCTAssertNil(window.ending(at: 299, minutes: 5))
        XCTAssertEqual(window.ending(at: 300, minutes: 5), .silence)
    }

    func testAConversationEndsItSoonerButNeverInTheFirstMinute() {
        var window = OpenMicWindow(startedAt: 0)
        window.used(at: 0)
        for _ in 0..<20 { window.heardSideTalk() }
        XCTAssertNil(window.ending(at: 59, minutes: 60))
        XCTAssertEqual(window.ending(at: 60, minutes: 60), .conversation)
    }

    func testOneThingSaidToBensonIsNoLongerAConversation() {
        var window = OpenMicWindow(startedAt: 0)
        for _ in 0..<5 { window.heardSideTalk() }
        window.used(at: 100)
        window.heardSideTalk()
        window.heardSideTalk()
        XCTAssertNil(window.ending(at: 399, minutes: 5))
    }

    func testWordsThatWereForSomeoneElseAfterAllAreNoUse() {
        var window = OpenMicWindow(startedAt: 0)
        window.used(at: 0)
        window.used(at: 200)
        window.stillInUse(at: 204)
        window.takeBackUse()
        XCTAssertEqual(window.ending(at: 300, minutes: 5), .silence)

        // The command before it still counts, and three taken back in a row are a conversation.
        window = OpenMicWindow(startedAt: 0)
        window.used(at: 100)
        for now in [110.0, 120, 130] {
            window.used(at: now)
            window.takeBackUse()
        }
        XCTAssertNil(window.ending(at: 159, minutes: 5))
        XCTAssertEqual(window.ending(at: 160, minutes: 5), .conversation)
    }

    func testASavedNumberBecomesTheClosestChoice() {
        for (saved, choice) in [(-3, 1), (0, 1), (3, 2), (5, 5), (7, 5), (9, 10), (59, 60), (9_999, 60)] {
            XCTAssertEqual(OpenMicWindow.choice(closestTo: saved), choice, "\(saved)")
        }
        XCTAssertTrue(OpenMicWindow.choices.contains(OpenMicWindow.defaultMinutes))
        XCTAssertEqual(OpenMicWindow.choices.max(), 60)
        XCTAssertEqual([1, 5, 60].map(OpenMicWindow.label(minutes:)), ["1 minute", "5 minutes", "1 hour"])
    }

    // MARK: - In the app

    /// Runs with Benson on, last used `ago` seconds before `now`, and puts everything back.
    @MainActor
    private func whileOn(minutes: Int = 5, lastUsed ago: Double, _ body: (AppState, WakeAndSTTManager, _ now: Double) throws -> Void) rethrows {
        let state = AppState.shared, manager = WakeAndSTTManager.shared
        let before = (state.isSessionAwake, state.openMicMinutes, state.phase, state.enableChimes, state.replyText)
        defer {
            state.isSessionAwake = before.0
            state.openMicMinutes = before.1
            state.phase = before.2
            state.enableChimes = before.3
            state.replyText = before.4
        }
        state.enableChimes = false
        state.isSessionAwake = true
        state.openMicMinutes = minutes
        state.phase = .sleeping
        state.replyText = nil
        let now = ProcessInfo.processInfo.systemUptime + 100_000
        manager.openMicUsed()
        manager.openMicWindow = OpenMicWindow(startedAt: now - ago)
        try body(state, manager, now)
    }

    @MainActor
    func testStandbyComesAfterTheTimeInSettings() {
        whileOn(minutes: 5, lastUsed: 299) { state, manager, now in
            XCTAssertFalse(manager.closeOpenMicIfUnused(at: now))
            XCTAssertTrue(state.isSessionAwake)
            // A change in Settings counts at once.
            state.openMicMinutes = 2
            XCTAssertTrue(manager.closeOpenMicIfUnused(at: now))
            XCTAssertFalse(state.isSessionAwake)
        }
        whileOn(minutes: 60, lastUsed: 3_599) { state, manager, now in
            XCTAssertFalse(manager.closeOpenMicIfUnused(at: now))
            XCTAssertTrue(manager.closeOpenMicIfUnused(at: now + 1))
            XCTAssertFalse(state.isSessionAwake)
        }
    }

    @MainActor
    func testNeverWhileBensonWorksAsksOrAnswersAndTheTimeStartsAfterThat() {
        for phase in [JarvisPhase.thinking, .acting, .confirming] {
            whileOn(lastUsed: 10_000) { state, manager, now in
                state.phase = phase
                XCTAssertFalse(manager.closeOpenMicIfUnused(at: now), "\(phase)")
                state.phase = .sleeping
                XCTAssertFalse(manager.closeOpenMicIfUnused(at: now + 299), "\(phase)")
                XCTAssertTrue(manager.closeOpenMicIfUnused(at: now + 300), "\(phase)")
            }
        }
        whileOn(lastUsed: 10_000) { state, manager, now in
            state.replyText = "Shall I go on?"
            XCTAssertFalse(manager.closeOpenMicIfUnused(at: now))
        }
        // Words that are being heard are heard out, but do not count as use by themselves.
        whileOn(lastUsed: 10_000) { state, manager, now in
            state.phase = .listening
            XCTAssertFalse(manager.closeOpenMicIfUnused(at: now))
            state.phase = .sleeping
            XCTAssertTrue(manager.closeOpenMicIfUnused(at: now))
        }
    }

    @MainActor
    func testATaskThatEndsInIgnoredWordsDoesNotKeepItOn() {
        whileOn(lastUsed: 290) { state, manager, now in
            manager.openMicWindow.used(at: now)
            state.phase = .thinking
            XCTAssertFalse(manager.closeOpenMicIfUnused(at: now + 2))
            state.phase = .sleeping
            manager.resetTranscriptBufferForIdle()
            manager.takeBackOpenMicUse()
            XCTAssertTrue(manager.closeOpenMicIfUnused(at: now + 10))
            XCTAssertFalse(state.isSessionAwake)
        }
    }

    /// A task ended while the user was already saying the next thing, and the bar went back to "Listening".
    @MainActor
    func testTheEndOfATaskLeavesTheWordsThatAreBeingSaid() {
        whileOn(lastUsed: 0) { _, manager, _ in
            let words = LiveCaptionState.shared
            defer { manager.isCommandActive = false; words.clear() }
            manager.isCommandActive = true
            words.update(confirmed: "now open the", uncertain: "calendar")
            manager.resetTranscriptBufferForIdle()
            XCTAssertEqual([words.confirmedText, words.uncertainText], ["now open the", "calendar"])
            manager.isCommandActive = false
            manager.resetTranscriptBufferForIdle()
            XCTAssertFalse(words.hasText, "nobody is speaking")
        }
    }
}
