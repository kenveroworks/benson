import XCTest
@testable import JarvisCore

/// A Mac mini, Mac Studio or Mac Pro has no microphone of its own.
@MainActor
final class NoMicrophoneTests: XCTestCase {
    /// Headphones that connected while Benson was muted opened the microphone again, and it answered what it heard. The same
    /// with the screen locked.
    func testAnAudioChangeDoesNotOpenAMicrophoneThatIsMutedOrPaused() throws {
        let manager = WakeAndSTTManager.shared
        let state = AppState.shared
        try XCTSkipIf(manager.isRunning, "Another test is listening")
        let (wasOn, microphone) = (state.isWakeListeningEnabled, manager.hasMicrophone)
        var asked = 0
        state.isWakeListeningEnabled = true
        manager.hasMicrophone = { asked += 1; return false }
        defer {
            state.isMuted = false
            state.isListeningPausedForLock = false
            manager.stopListening()
            manager.hasMicrophone = microphone
            state.isWakeListeningEnabled = wasOn
        }
        state.isMuted = true
        manager.handleAudioConfigurationChange()
        XCTAssertEqual(asked, 0, "muted")

        state.isMuted = false
        state.isListeningPausedForLock = true
        manager.handleAudioConfigurationChange()
        XCTAssertEqual(asked, 0, "locked")

        state.isListeningPausedForLock = false
        manager.handleAudioConfigurationChange()
        XCTAssertEqual(asked, 1, "listening: it looks for the microphone again")
    }

    /// Setup asks to listen twice a second while it is open. That used to start the search over each time, so
    /// Benson never said that there is no microphone.
    func testAskingAgainAndAgainStillEndsWithNoMicrophone() async throws {
        let manager = WakeAndSTTManager.shared
        let state = AppState.shared
        try XCTSkipIf(manager.isRunning, "Another test is listening")
        let (wasOn, microphone) = (state.isWakeListeningEnabled, manager.hasMicrophone)
        state.isWakeListeningEnabled = true
        manager.hasMicrophone = { false }
        defer {
            manager.stopListening()
            manager.hasMicrophone = microphone
            state.isWakeListeningEnabled = wasOn
            state.micFailureNote = nil
            state.dismissReply()
        }
        manager.retryMicrophone()
        for _ in 0..<80 where state.micFailureNote == nil {
            manager.startListening()
            try await Task.sleep(for: .milliseconds(100))
        }
        XCTAssertEqual(state.micFailureNote?.hasPrefix("No microphone is connected."), true)
        XCTAssertFalse(manager.isRunning)

        let before = state.recentLog
        for _ in 0..<5 { manager.startListening() }
        XCTAssertEqual(state.recentLog, before, "once it is said, asking again does nothing")
    }
}
