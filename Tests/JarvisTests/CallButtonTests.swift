import AppKit
import SwiftUI
import XCTest
@testable import JarvisCore

/// The phone in the bar, and a screen recording that ends however it is said.
@MainActor
final class CallButtonTests: XCTestCase {
    func testThePhoneIsGreenOnlyWhileBensonHearsTheUser() {
        XCTAssertEqual(CallButton.Line.now(isOpenMic: true, isMuted: false, isHeldForMedia: false), .open)
        XCTAssertEqual(CallButton.Line.now(isOpenMic: false, isMuted: false, isHeldForMedia: false), .off)
        XCTAssertEqual(CallButton.Line.now(isOpenMic: true, isMuted: false, isHeldForMedia: true), .off, "something plays, so the name is needed")
        for isOpenMic in [true, false] {
            for isHeld in [true, false] {
                XCTAssertEqual(CallButton.Line.now(isOpenMic: isOpenMic, isMuted: true, isHeldForMedia: isHeld), .muted)
            }
        }
        XCTAssertEqual(CallButton.look(.open, isPointedAt: false), CallButton.Look(symbol: "phone.fill", fill: CallButton.green, ink: .white))
        XCTAssertNotEqual(CallButton.look(.off, isPointedAt: false).fill, CallButton.green)
        XCTAssertEqual(CallButton.look(.muted, isPointedAt: false).symbol, "mic.slash.fill")
    }

    func testUnderThePointerItShowsWhatAClickDoes() {
        XCTAssertEqual(CallButton.look(.open, isPointedAt: true), CallButton.Look(symbol: "phone.down.fill", fill: CallButton.red, ink: .white))
        XCTAssertEqual(CallButton.look(.off, isPointedAt: true), CallButton.Look(symbol: "phone.fill", fill: CallButton.green, ink: .white))
        XCTAssertEqual(CallButton.help(.open), "Hang up")
        for line in CallButton.Line.allCases {
            for isPointedAt in [true, false] {
                let symbol = CallButton.look(line, isPointedAt: isPointedAt).symbol
                XCTAssertNotNil(NSImage(systemSymbolName: symbol, accessibilityDescription: nil), "\(symbol) is on macOS 14 too")
            }
        }
    }

    func testARecordingEndsHoweverItIsSaid() {
        for said in ["Stop. Stop the screen recording.", "stop recording", "Stop the recording, please.", "okay, you can stop the recording now",
                     "end the recording", "I'm done, stop recording", "finish recording my screen", "stop the recording and save it", "save the screen recording"] {
            XCTAssertEqual(ScreenRecorderEngine.parseCommand(said), .stop, said)
        }
        // Another wish beside it, or none at all: for the AI.
        for said in ["stop recording and open it", "don't stop the recording", "did you stop the recording", "stop recording in five seconds",
                     "finish this and stop recording", "stop the music", "when I stop recording, close Safari", "save it"] {
            XCTAssertNil(ScreenRecorderEngine.parseCommand(said), said)
        }
    }

    func testARecordingWithACountdownNeedsNoOtherWord() {
        XCTAssertEqual(ScreenRecorderEngine.parseCommand("Start a recording in five seconds."), .start(countdownSeconds: 5))
        XCTAssertEqual(ScreenRecorderEngine.parseCommand("start recording in 10 seconds"), .start(countdownSeconds: 10))
        XCTAssertEqual(ScreenRecorderEngine.parseCommand("Start a recording in five seconds. Screen recording"), .start(countdownSeconds: 5))
        for said in ["start a recording", "start recording in Zoom in five seconds", "start the timer in five seconds"] {
            XCTAssertNil(ScreenRecorderEngine.parseCommand(said), said)
        }
    }

    func testTheAIKnowsOfTheRecordingAndEndsItWithoutAQuestion() {
        XCTAssertNil(ScreenRecorderEngine.shared.note(), "nothing is recorded")
        XCTAssertTrue(ScreenRecorderEngine.runningNote.contains("`close_app` with `target` `\(ScreenRecorderEngine.name)`"))
        XCTAssertTrue(ScreenRecorderEngine.isMeant(by: " screen recording "))
        XCTAssertFalse(ScreenRecorderEngine.isMeant(by: "Screen Recorder Pro"))
        func risk(_ app: String, said: String, tainted: Bool = false) -> SafetyRisk? {
            SafetyGate.evaluateRisk(
                for: ActionStep(op: "close_app", target: app), frontmostApp: "Safari", webTainted: tainted, outbound: SafetyOutboundContext(userCommand: said)
            )
        }
        XCTAssertNil(risk("Screen Recording", said: "stop it and show me the file"))
        XCTAssertNil(risk("Screen Recording", said: "stop it and show me the file", tainted: true))
        XCTAssertNotNil(risk("Brave Browser", said: "stop it and show me the file"), "any other app as before")
    }

    /// CALL_PICTURES=/a/folder draws every look of it.
    func testPictures() throws {
        guard let folder = ProcessInfo.processInfo.environment["CALL_PICTURES"] else { throw XCTSkip("Set CALL_PICTURES to draw the button.") }
        let all = HStack(spacing: 14) {
            ForEach(Array(CallButton.Line.allCases.enumerated()), id: \.offset) { _, line in
                CallButton.face(CallButton.look(line, isPointedAt: false))
                CallButton.face(CallButton.look(line, isPointedAt: true))
            }
        }
        .padding(12).background(Color.black)
        let renderer = ImageRenderer(content: all)
        renderer.scale = 6
        let picture = try XCTUnwrap(renderer.cgImage)
        try XCTUnwrap(NSBitmapImageRep(cgImage: picture).representation(using: .png, properties: [:]))
            .write(to: URL(fileURLWithPath: folder).appendingPathComponent("call-button.png"))
    }
}
