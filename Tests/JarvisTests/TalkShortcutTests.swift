import XCTest
@testable import JarvisCore

/// The shortcut opens the notch for talking. Pressed again it stops, pressed twice it opens the typing bar.
final class TalkShortcutTests: XCTestCase {
    private func act(_ change: (inout TalkShortcut.Situation) -> Void = { _ in }) -> TalkShortcut.Act {
        var now = TalkShortcut.Situation()
        change(&now)
        return TalkShortcut.act(now)
    }

    func testOnePressTalksAndTheNextStops() {
        XCTAssertEqual(act(), .listen)
        XCTAssertEqual(act { $0.isHearingCommand = true }, .stopListening, "nothing was said")
        XCTAssertEqual(act { $0.isHearingCommand = true; $0.hasHeardWords = true }, .finish, "what was said is not thrown away")
        XCTAssertEqual(act { $0.isOpenMicOn = true }, .stopListening, "the microphone on the bar is on")
    }

    func testTwoQuickPressesType() {
        XCTAssertEqual(act { $0.secondsSinceLastPress = 0.2; $0.isHearingCommand = true }, .openTyping)
        XCTAssertEqual(act { $0.secondsSinceLastPress = 0.2; $0.isAsking = true }, .openTyping, "an answer can be typed")
        XCTAssertEqual(act { $0.secondsSinceLastPress = 0.9 }, .listen)
        XCTAssertEqual(act { $0.isTyping = true; $0.secondsSinceLastPress = 3 }, .closeTyping)
    }

    func testWithoutAMicrophoneItTypes() {
        XCTAssertEqual(act { $0.canListen = false }, .openTyping)
        XCTAssertEqual(act { $0.canListen = false; $0.isTyping = true }, .closeTyping)
    }

    func testWhileBensonAsksOrSpeaks() {
        XCTAssertEqual(act { $0.isAsking = true }, .nothing, "it is listening for the answer already")
        XCTAssertEqual(act { $0.isSpeaking = true; $0.isOpenMicOn = true }, .listen, "pressing over a reply is to say something")
    }
}
