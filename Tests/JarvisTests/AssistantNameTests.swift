import XCTest
@testable import JarvisCore

/// The name someone gives their Benson shows wherever it speaks of itself, and the model knows it too.
@MainActor
final class AssistantNameTests: XCTestCase {
    private var before = ""

    override func setUp() async throws { before = AppState.shared.wakeWord }
    override func tearDown() async throws { AssistantName.follow(wakeWord: before) }

    func testTheNameIsTheWakePhraseWithoutItsHey() {
        for (phrase, name) in [("athena", "Athena"), ("hey athena", "Athena"), ("benson", "Benson"), ("hey benson", "Benson"), ("", "Benson")] {
            AssistantName.follow(wakeWord: phrase)
            XCTAssertEqual(AssistantName.current, name, phrase)
        }
    }

    func testItSpeaksOfItselfByThatName() {
        AssistantName.follow(wakeWord: "athena")
        let texts = [
            ThingsToTry.howToStop, ThingsToTry.examples.map { "\($0.phrase) \($0.note)" }.joined(separator: "\n"), CardTalk.tooShortForVoiceID, CardTalk.notKnownByVoiceID,
            SensitiveSites.refusal(for: .builtIn), KeyCombo.Use.talk.label, KeyCombo.Use.onOff.label
        ]
        for text in texts {
            XCTAssertTrue(text.contains("Athena"), text)
            XCTAssertFalse(text.contains("Benson"), text)
        }
        AssistantName.follow(wakeWord: "benson")
        XCTAssertTrue(ThingsToTry.howToStop.contains("Benson"), "it is not written down once and for all")
    }

    func testTheSettingsAreFoundUnderThatName() {
        AssistantName.follow(wakeWord: "athena")
        let titles = SettingsIndex.all.map(\.title)
        XCTAssertTrue(titles.contains { $0.contains("Athena") })
        XCTAssertFalse(titles.contains { $0.contains("Benson") }, "\(titles.filter { $0.contains("Benson") })")
    }

    func testTheModelKnowsBothNames() {
        for space in [ModelCoordinateSpace.pixels, .normalized1000, .normalized1] {
            let prompt = JarvisPrompts.systemPrompt(for: space, name: "Athena")
            XCTAssertTrue(prompt.hasPrefix("You are Athena (the name the user chose; the app is called Benson), a fast hands-free assistant"), String(prompt.prefix(120)))
            XCTAssertEqual(prompt.components(separatedBy: "Benson").count, 2, "the other name is there once, to explain it")
            XCTAssertTrue(prompt.contains("kenveroworks/benson/main/README.md"), "the address stays as it is")
            XCTAssertTrue(prompt.contains("side talk not meant for Athena"))
        }
        AssistantName.follow(wakeWord: "athena")
        XCTAssertTrue(CardTalk.prompt.hasPrefix("An assistant named Athena (the name the user chose; the app is called Benson)"))
        XCTAssertEqual(CardTalk.prompt.components(separatedBy: "Benson").count, 2)
        XCTAssertEqual(JarvisPrompts.systemPrompt(for: .pixels), JarvisPrompts.systemPrompt, "nothing changes for a Benson called Benson")
        XCTAssertEqual(JarvisPrompts.systemPrompt(for: .pixels, name: "Benson"), JarvisPrompts.systemPrompt)
    }
}
