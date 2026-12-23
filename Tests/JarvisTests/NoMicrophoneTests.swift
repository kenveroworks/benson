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

    /// Runs only where there is no microphone. Starting to listen there used to end the app.
    func testListeningWithoutAMicrophoneDoesNotEndTheApp() async throws {
        try XCTSkipIf(AudioInputDevices.defaultInputDeviceID() != nil, "This Mac has a microphone")
        let manager = WakeAndSTTManager.shared
        let wasOn = AppState.shared.isWakeListeningEnabled
        AppState.shared.isWakeListeningEnabled = true
        defer { AppState.shared.isWakeListeningEnabled = wasOn }
        manager.startListening()
        for _ in 0..<80 where AppState.shared.micFailureNote == nil { try await Task.sleep(for: .milliseconds(100)) }
        XCTAssertEqual(AppState.shared.micFailureNote?.hasPrefix("No microphone is connected."), true)
        manager.retryMicrophone()
        manager.stopListening()
        AppState.shared.micFailureNote = nil
    }
}
