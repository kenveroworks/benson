import XCTest
@testable import JarvisCore

/// A Mac mini, Mac Studio or Mac Pro has no microphone of its own.
@MainActor
final class NoMicrophoneTests: XCTestCase {
    func testTheDeviceDecidesWhetherThereIsAMicrophone() {
        // What macOS reports with nothing connected.
        XCTAssertNil(WakeAndSTTManager.listeningFormat(node: (44_100, 2), device: (0, 0)))
        XCTAssertNil(WakeAndSTTManager.listeningFormat(node: (0, 0), device: (0, 0)))
        XCTAssertEqual(WakeAndSTTManager.listeningFormat(node: (48_000, 1), device: (48_000, 1)), .node)
        XCTAssertEqual(WakeAndSTTManager.listeningFormat(node: (0, 0), device: (48_000, 1)), .device)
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
