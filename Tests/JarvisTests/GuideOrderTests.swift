import XCTest
@testable import JarvisCore

/// "Next", "back" and "done" while a guide is on screen: they move it at once, and nothing else does.
final class GuideOrderTests: XCTestCase {
    private func order(_ said: String) -> GuideOrder? { GuideOrder(said, wakeWord: "Benson") }

    func testWhatMovesAGuide() {
        for said in ["next", "Next step.", "Benson, next", "next, next", "go to the next one", "Okay, next step please", "continue"] { XCTAssertEqual(order(said), .next, said) }
        for said in ["back", "go back", "Previous step.", "Benson, go back to the previous one"] { XCTAssertEqual(order(said), .back, said) }
        for said in ["done", "I'm done.", "Benson, done"] { XCTAssertEqual(order(said), .done, said) }
    }

    func testWhoeverWantsToBeLedGetsAGuide() {
        for said in ["Guide me through changing my wallpaper", "Can you walk me through how to change my wallpaper?", "yeah, but can you guide me step by step", "take me through it"] {
            XCTAssertTrue(GuideRequest.wantsToBeLed(said), said)
            XCTAssertNotNil(GuideRequest.note(for: said), said)
        }
        // An animation or a mark may do as well, so the model is not told to guide.
        for said in ["show me how a pendulum works", "where is the export button", "teach me chess", "write a recipe for bread step by step"] {
            XCTAssertNil(GuideRequest.note(for: said), said)
            XCTAssertTrue(GuideRequest.mayGuide(said), said)
        }
        for said in ["okay, God me", "open Safari", ""] { XCTAssertFalse(GuideRequest.mayGuide(said), said) }
        var gate = FinishGate()
        XCTAssertNil(gate.leftUnguided("open the settings"))
        XCTAssertEqual(gate.leftUnguided("guide me through the settings"), FinishGate.unguidedNote)
        XCTAssertNil(gate.leftUnguided("guide me through the settings"), "asked about once")
    }

    func testEverythingElseIsSaidToBenson() {
        for said in ["", "Benson", "the next tab", "next song", "go back to Safari", "what's next on my calendar", "next week", "is it done", "next and then done", "open the next email", "step by step"] {
            XCTAssertNil(order(said), said)
        }
    }
}
