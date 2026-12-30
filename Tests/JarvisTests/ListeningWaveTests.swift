import XCTest
@testable import JarvisCore

/// While Benson listens the bar shows the wave from the start, not the word "Listening" until the first word is heard.
final class ListeningWaveTests: XCTestCase {
    private func title(_ phase: JarvisPhase, holding: Bool = false, starting: Bool = false) -> String {
        StatusPillController.resolvedStatusTitle(
            phase: phase, liveStatusText: "Clicking", isScreenRecording: false, recordingCountdown: nil, isGuideActive: false,
            guideProgressLabel: "", isHoldingForVoice: holding, isMicrophoneStarting: starting
        )
    }

    private func waves(_ title: String, hasWords: Bool = false) -> Bool {
        StatusPillController.showsWave(title: title, hasWords: hasWords)
    }

    func testTheWaveIsThereBeforeTheFirstWord() {
        XCTAssertTrue(waves(title(.listening)))
        XCTAssertTrue(waves(title(.acting, holding: true)), "the user speaks during a task")
        XCTAssertTrue(waves(title(.thinking, holding: true)))
    }

    func testEveryOtherLineWaitsForTheFirstWord() {
        XCTAssertFalse(waves(title(.listening, starting: true)), "nothing is heard yet, and the bar says so")
        XCTAssertFalse(waves(title(.acting)))
        XCTAssertFalse(waves("Ask Benson\u{2026}"))
        XCTAssertTrue(waves("Ask Benson\u{2026}", hasWords: true))
    }
}
