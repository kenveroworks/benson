import XCTest
@testable import JarvisCore

/// "Suggest skills": the same thing three times, and then one question.
@MainActor
final class SkillHabitsTests: XCTestCase {
    private var folder: URL!
    private var habits: SkillHabits!
    private var clock = Date(timeIntervalSince1970: 1_798_000_000)

    override func setUp() async throws {
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("benson-habits-\(UUID().uuidString)")
        habits = SkillHabits(file: folder.appendingPathComponent("skill-habits.json"), isOn: { true })
        habits.now = { self.clock }
    }

    override func tearDown() async throws { try? FileManager.default.removeItem(at: folder) }

    private let morning = [
        SemanticStep(op: "open_app", target: "Slack"), SemanticStep(op: "open_url", url: "https://example.org/today"),
        SemanticStep(op: "arrange_window", layout: "left", app: "Slack"),
    ]

    func testTheThirdTimeIsTheOneToAskAbout() {
        XCTAssertFalse(habits.note(morning))
        XCTAssertFalse(habits.note(morning))
        XCTAssertFalse(habits.note([SemanticStep(op: "open_app", target: "Notes"), SemanticStep(op: "key", key: "cmd+n")]), "something else")
        XCTAssertTrue(habits.note(morning))
        XCTAssertTrue(habits.note(morning), "nobody was asked yet")
        habits.settle(morning)
        XCTAssertFalse(habits.note(morning), "asked once, never again")
        // Also not a long while later.
        clock += 90 * 86_400
        for _ in 0..<4 { XCTAssertFalse(habits.note(morning)) }
    }

    func testSmallDifferencesAreTheSameThing() {
        let nearly = morning + [SemanticStep(op: "wait_for", text: "Today"), SemanticStep(op: "look", note: "it changes")]
        _ = habits.note(morning)
        _ = habits.note(nearly)
        XCTAssertTrue(habits.note([morning[0], morning[1], morning[2], SemanticStep(op: "key", key: "cmd+1")]))
    }

    func testOneStepOrLongAgoIsNoHabit() {
        for _ in 0..<5 { XCTAssertFalse(habits.note([SemanticStep(op: "open_app", target: "Slack")])) }
        _ = habits.note(morning)
        _ = habits.note(morning)
        clock += 31 * 86_400
        XCTAssertFalse(habits.note(morning))
    }

    func testNothingReadableIsKeptAndNothingAtAllWhenOff() throws {
        _ = habits.note(morning + [SemanticStep(op: "type_text", text: "a very private sentence", app: "Notes")])
        let file = folder.appendingPathComponent("skill-habits.json"), text = try String(contentsOf: file, encoding: .utf8)
        for word in ["Slack", "example", "private", "Notes", "open_app"] { XCTAssertFalse(text.localizedCaseInsensitiveContains(word), word) }
        XCTAssertEqual(try FileManager.default.attributesOfItem(atPath: file.path)[.posixPermissions] as? Int, 0o600)
        habits.clear()
        XCTAssertFalse(FileManager.default.fileExists(atPath: file.path))
        let off = SkillHabits(file: file, isOn: { false })
        for _ in 0..<4 { XCTAssertFalse(off.note(morning)) }
        XCTAssertFalse(FileManager.default.fileExists(atPath: file.path))
    }

    // MARK: - The question

    func testBensonAsksOnceAndTheNextWordsAreTheName() async throws {
        let store = SkillStore(fileURL: folder.appendingPathComponent("skills.json"), isOn: { true }), recorder = SkillRecorder(isOn: { true })
        let assistant = SkillAssistant(store: store, recorder: recorder)
        assistant.isInstalledApp = { _ in false }
        assistant.shortcutTriggers = { [] }
        func doIt(canAsk: Bool = true) -> String? {
            recorder.begin(command: "get my morning ready")
            for step in morning { recorder.record(step) }
            recorder.finish(completed: true)
            return assistant.suggestion(canAsk: canAsk, habits: habits)
        }
        XCTAssertNil(doIt())
        XCTAssertNil(doIt())
        XCTAssertNil(doIt(canAsk: false), "something else is being said")
        XCTAssertFalse(assistant.isWaitingForName)
        let asked = try XCTUnwrap(doIt())
        XCTAssertTrue(asked.contains("skill?"), asked)
        XCTAssertTrue(assistant.isWaitingForName)
        let more = await assistant.handle("yes please", run: { _ in "" })
        XCTAssertEqual(more, "What should I call it?")
        let saved = await assistant.handle("call it morning setup", run: { _ in "" })
        XCTAssertTrue(saved?.contains("Saved") == true, saved ?? "nothing")
        XCTAssertEqual(store.allSkills().count, 1)
        XCTAssertNil(doIt())
    }

    func testNoIsNo() async {
        let store = SkillStore(fileURL: folder.appendingPathComponent("skills.json"), isOn: { true }), recorder = SkillRecorder(isOn: { true })
        let assistant = SkillAssistant(store: store, recorder: recorder)
        var asked = 0
        for _ in 0..<6 {
            recorder.begin(command: "get my morning ready")
            for step in morning { recorder.record(step) }
            recorder.finish(completed: true)
            if assistant.suggestion(canAsk: true, habits: habits) != nil {
                asked += 1
                let reply = await assistant.handle("no thanks", run: { _ in "" })
                XCTAssertNotNil(reply)
                XCTAssertFalse(assistant.isWaitingForName)
            }
        }
        XCTAssertEqual(asked, 1)
        XCTAssertTrue(store.allSkills().isEmpty)
    }
}
