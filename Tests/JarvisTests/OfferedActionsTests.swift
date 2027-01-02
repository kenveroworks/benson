import XCTest
@testable import JarvisCore

final class OfferedActionsTests: XCTestCase {
    private func operations(_ schema: [String: Any]) throws -> [String] {
        let step = try step(schema)
        return try XCTUnwrap((step["op"] as? [String: Any])?["enum"] as? [String])
    }

    private func step(_ schema: [String: Any]) throws -> [String: Any] {
        let plan = try XCTUnwrap(schema["properties"] as? [String: Any])
        let actions = try XCTUnwrap(plan["actions"] as? [String: Any])
        let items = try XCTUnwrap(actions["items"] as? [String: Any])
        return try XCTUnwrap(items["properties"] as? [String: Any])
    }

    func testWhatIsSwitchedOffIsNotMentionedAnywhere() throws {
        let off = OfferedActions.switchedOff(commandsAreOn: false, browserScriptsAreOn: false, hasServers: false)
        XCTAssertEqual(off, ["shell", "applescript", "cdp_eval", "mcp_call"])
        let text = OfferedActions.schemaJSON(without: off)
        for word in ["cdp_eval", "applescript", "AppleScript", "`shell`", "\"shell\"", "mcp_call", "MCP", "\"script\"", "\"command\":", "\"server\""] {
            XCTAssertFalse(text.contains(word), word)
        }
        XCTAssertFalse(text.contains("``"))
        XCTAssertNoThrow(try JSONSerialization.jsonObject(with: Data(text.utf8)))
        XCTAssertTrue(try operations(JarvisPrompts.executeBatchSchema(without: off)).contains("save_screenshot"))
    }

    func testOnlyWhatIsOffIsLeftOut() throws {
        let off = OfferedActions.switchedOff(commandsAreOn: true, browserScriptsAreOn: false, hasServers: false)
        XCTAssertEqual(off, ["cdp_eval", "mcp_call"])
        let schema = JarvisPrompts.executeBatchSchema(without: off)
        let all = try operations(JarvisPrompts.executeBatchJSONSchema)
        XCTAssertEqual(try operations(schema), all.filter { !off.contains($0) })
        let fields = try step(schema)
        XCTAssertNotNil(fields["script"])
        XCTAssertNotNil(fields["command"])
        XCTAssertNil(fields["server"])
        let told = try XCTUnwrap((fields["op"] as? [String: Any])?["description"] as? String)
        XCTAssertTrue(told.contains("`applescript` and `shell` are only for what that cannot do"), told)
    }

    func testEverythingOnIsTheWholeSchemaAndStaysTheSame() {
        XCTAssertEqual(OfferedActions.schemaJSON(without: []), JarvisPrompts.executeBatchSchemaOrderedJSON)
        XCTAssertEqual(OfferedActions.schemaJSON(without: ["cdp_eval"]), OfferedActions.schemaJSON(without: ["cdp_eval"]))
        XCTAssertLessThan(OfferedActions.schemaJSON(without: ["cdp_eval", "mcp_call"]).utf8.count, JarvisPrompts.executeBatchSchemaOrderedJSON.utf8.count)
    }

    func testTheSettingsDecide() throws {
        let name = "offered-actions-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: name))
        defer { defaults.removePersistentDomain(forName: name) }
        XCTAssertTrue(OfferedActions.switchedOff(in: defaults).contains("cdp_eval"))
        XCTAssertFalse(OfferedActions.switchedOff(in: defaults).contains("shell"))
        defaults.set(true, forKey: "jarvis.enableCDP")
        defaults.set(false, forKey: "jarvis.allowShellCommands")
        XCTAssertFalse(OfferedActions.switchedOff(in: defaults).contains("cdp_eval"))
        XCTAssertTrue(OfferedActions.switchedOff(in: defaults).isSuperset(of: ["shell", "applescript"]))
    }

    // MARK: A picture of the screen

    func testAScreenshotGoesOnTheDesktopAndNeverOverAnotherFile() throws {
        let home = FileManager.default.temporaryDirectory.appendingPathComponent("shot-\(UUID().uuidString)").path
        try FileManager.default.createDirectory(atPath: home + "/Desktop", withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(atPath: home) }
        let camera: (String) -> Bool = { FileManager.default.createFile(atPath: $0, contents: Data([1])) }
        let time = Date(timeIntervalSince1970: 0)

        XCTAssertTrue(FileTools.saveScreenshot(named: "My page", homeDirectory: home, at: time, take: camera).ok)
        XCTAssertTrue(FileTools.saveScreenshot(named: "My page.png", homeDirectory: home, at: time, take: camera).ok)
        XCTAssertTrue(FileTools.saveScreenshot(named: "../../etc/x", homeDirectory: home, at: time, take: camera).ok)
        XCTAssertTrue(FileTools.saveScreenshot(named: nil, homeDirectory: home, at: time, take: camera).ok)
        let files = try FileManager.default.contentsOfDirectory(atPath: home + "/Desktop").sorted()
        XCTAssertEqual(files.count, 4)
        XCTAssertTrue(files.contains("My page.png"))
        XCTAssertTrue(files.contains("My page 2.png"))
        XCTAssertTrue(files.contains { $0.hasPrefix("Screenshot 19") }, "\(files)")
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: home), ["Desktop"])
    }

    func testAPictureThatWasNotSavedIsNotCalledSaved() {
        XCTAssertFalse(FileTools.saveScreenshot(named: nil, homeDirectory: "/nowhere", take: { _ in true }).ok)
        XCTAssertFalse(FileTools.saveScreenshot(named: nil, homeDirectory: "/nowhere", take: { _ in false }).ok)
    }

    func testAScreenshotNeedsNoQuestion() {
        XCTAssertNil(SafetyGate.evaluateRisk(for: ActionStep(op: "save_screenshot"), frontmostApp: "Safari", frontmostBundleID: "com.apple.Safari"))
    }

    // MARK: A new session, asked for in any words

    func testANewSessionCanBeAskedFor() throws {
        XCTAssertTrue(try operations(JarvisPrompts.executeBatchJSONSchema).contains("new_session"))
        XCTAssertNil(SafetyGate.evaluateRisk(for: ActionStep(op: "new_session"), frontmostApp: "Finder", frontmostBundleID: "com.apple.finder"))
        // It is about Benson and never a step of a saved skill.
        guard case .nothing = SkillStepBuilder.build(ActionStep(op: "new_session")) else { return XCTFail("a step of a skill") }
    }

    // MARK: The voice of its replies, asked for in any words

    func testTheVoiceOfItsRepliesIsNotItsMicrophone() throws {
        XCTAssertTrue(try operations(JarvisPrompts.executeBatchJSONSchema).contains("reply_voice"))
        XCTAssertNil(SafetyGate.evaluateRisk(for: ActionStep(op: "reply_voice", text: "off"), frontmostApp: "Finder", frontmostBundleID: "com.apple.finder"))
        guard case .nothing = SkillStepBuilder.build(ActionStep(op: "reply_voice", text: "off")) else { return XCTFail("a step of a skill") }
    }

    func testAVoiceIsAskedForByItsName() {
        let offered = DarianVoiceChoice.offered(hasOpenRouterKey: false) { _ in false }
        func asked(_ text: String) -> DarianVoiceChoice? { .asked(text, usedLast: .heart, offered: offered) }
        XCTAssertEqual(offered, [.off, .system, .heart, .fable])
        XCTAssertEqual(asked("off"), .off)
        XCTAssertEqual(asked("On"), .heart, "the one used last")
        XCTAssertEqual(asked("Fable"), .fable)
        XCTAssertEqual(asked("Fable (British)"), .fable)
        XCTAssertEqual(asked("system"), .system)
        XCTAssertNil(asked("Nano"), "not in this build")
        XCTAssertNil(asked(""))
        // Voxtral speaks through OpenRouter.
        XCTAssertNil(asked("Jane"))
        let all = DarianVoiceChoice.offered(hasOpenRouterKey: true) { _ in false }
        XCTAssertEqual(all, [.off, .system, .heart, .fable, .oliver, .jane, .paul])
        XCTAssertEqual(DarianVoiceChoice.asked("Jane", usedLast: .heart, offered: all), .jane)
        // The model can only name the voices that it is told of.
        for voice in offered {
            let name = voice == .off ? "off" : voice.shortName
            XCTAssertNotNil(JarvisPrompts.executeBatchSchemaOrderedJSON.range(of: "`reply_voice \\{text: [^}]*\\b\(name)\\b", options: .regularExpression), name)
        }
    }

    // MARK: Muting itself, asked for in any words

    func testMutingItselfIsNotTheSoundOfTheMac() throws {
        XCTAssertTrue(try operations(JarvisPrompts.executeBatchJSONSchema).contains("mute_self"))
        XCTAssertNil(SafetyGate.evaluateRisk(for: ActionStep(op: "mute_self"), frontmostApp: "Finder", frontmostBundleID: "com.apple.finder"))
        guard case .nothing = SkillStepBuilder.build(ActionStep(op: "mute_self")) else { return XCTFail("a step of a skill") }
        // No list decides it: going to sleep would end the task, and Benson would still listen for its name.
        for words in ["mute yourself", "benson, mute yourself", "mute your microphone for a bit"] {
            XCTAssertFalse(WakeAndSTTManager.isDirectSleepCommand(words, wakeWord: "benson"), words)
        }
        XCTAssertTrue(WakeAndSTTManager.isDirectSleepCommand("benson, stop listening", wakeWord: "benson"))
    }

    // MARK: The name of a step in its own text

    func testTheNameOfTheStepIsNotTyped() throws {
        func typed(_ text: String, op: String = "type_text") -> String? {
            let step = ActionStep(op: op, text: text)
            return (ToolCallRepair.correctedStep(step) ?? step).text
        }
        XCTAssertEqual(typed("How is it going?type_text"), "How is it going?")
        XCTAssertEqual(typed("See you theretype_text"), "See you there")
        XCTAssertEqual(typed("The function is called type_text"), "The function is called type_text")
        XCTAssertEqual(typed("type_text"), "type_text")
        XCTAssertEqual(typed("How is it going?"), "How is it going?")
        XCTAssertEqual(typed("Copy this?copy_text"), "Copy this?copy_text", "only its own name")
        let step = try XCTUnwrap(ToolCallRepair.correctedStep(ActionStep(op: "type_text", text: "Hi!type_text", label: "greeting", expect: "Hi!")))
        XCTAssertEqual(step.op, "type_text")
        XCTAssertEqual(step.label, "greeting")
        XCTAssertEqual(step.expect, "Hi!")
    }
}
