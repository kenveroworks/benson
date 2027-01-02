import XCTest
@testable import JarvisCore

final class OwnFeaturesTests: XCTestCase {
    private func note(_ said: String, callNotes: Bool = false) -> String? {
        OwnFeatures.note(for: said, isOn: [.phone: false, .callNotes: callNotes, .voiceID: false, .memory: true])
    }

    func testTheModelHearsThatItIsBensonsOwn() throws {
        for said in ["turn on call notes", "Turn on call notes.", "can you please switch the notes in my calls on", "is call notes on?"] {
            let note = try XCTUnwrap(note(said), said)
            XCTAssertTrue(note.hasPrefix("YOUR OWN FEATURE: Call notes, off now."), note)
            XCTAssertTrue(note.contains("only they can do that"), note)
        }
        XCTAssertEqual(note("turn on call notes", callNotes: true)?.contains("Call notes, on now."), true)
        XCTAssertEqual(note("turn off your memory")?.contains("Memory, on now."), true)
        XCTAssertEqual(note("switch Voice ID on")?.contains("Voice ID, off now."), true)
    }

    /// A switch that is on says nothing about whether it listens at this moment.
    func testSwitchedOnIsNotRunning() throws {
        func live(_ on: Bool, _ runs: Bool) throws -> String { try XCTUnwrap(OwnFeatures.note(for: "Are you in live mode", isOn: [.live: on], isRunning: [.live: runs])) }
        XCTAssertTrue(try live(true, false).contains("Live, switched on in Settings, but NOT running now"))
        XCTAssertTrue(try live(true, true).contains("Live, switched on, and running now."))
        XCTAssertTrue(try live(false, false).contains("Live, off now."))
    }

    func testOtherWordsGetNoNote() {
        for said in ["open notes", "call the dentist", "turn on dark mode", "what does my voice sound like", "",
                     "write an email to the team about the call we had today and add the notes from the last meeting"] {
            XCTAssertNil(note(said), said)
        }
    }

    /// Only what has a switch can be switched, and the words say so.
    func testItNeverTellsTheModelToSwitchAnything() throws {
        let note = try XCTUnwrap(note("turn on call notes"))
        XCTAssertTrue(note.contains("take no step"))
        XCTAssertTrue(note.contains("If they mean something else by these words, ignore this."))
    }
}
