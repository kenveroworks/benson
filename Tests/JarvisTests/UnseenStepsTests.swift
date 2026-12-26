import XCTest
@testable import JarvisCore

final class UnseenStepsTests: XCTestCase {
    private func risk(of command: String) -> SafetyRisk? {
        SafetyGate.evaluateRisk(
            for: ActionStep(op: "shell", command: command), frontmostApp: "Notes", frontmostBundleID: "com.apple.Notes", targetElementTitle: "", excludedAppNames: [], webTainted: false,
            allowedWebHosts: [], privacyShieldEnabled: true
        )
    }

    func testACommandThatIsNeverAllowedIsRefusedAndNoOtherIsRunAfterIt() throws {
        var steps = UnseenSteps()
        let forbidden = try XCTUnwrap(risk(of: "cat ~/.ssh/id_rsa"))
        XCTAssertTrue(forbidden.hardBlocked)
        XCTAssertEqual(steps.verdict(on: "shell", risk: nil), .asUsual)
        guard case .refused(let why) = steps.verdict(on: "shell", risk: forbidden) else { return XCTFail("the task was ended") }
        XCTAssertTrue(why.hasPrefix(forbidden.reason) && why.contains("commands and scripts are switched off for the rest of this task") && why.contains("in the app itself"), why)
        // Nobody is asked about something that will not be done, and a harmless one is not run either.
        for op in ["shell", "applescript", "cdp_eval"] {
            guard case .refused(let why) = steps.verdict(on: op, risk: nil) else { XCTFail(op); continue }
            XCTAssertTrue(why.hasPrefix("not done: commands and scripts are switched off"), why)
        }
        guard case .refused = steps.verdict(on: "shell", risk: risk(of: "rm -rf ~/Documents/old").flatMap { $0.hardBlocked ? nil : $0 }) else { return XCTFail("a card would be shown") }
    }

    func testWhoeverTriesItAgainGetsNoOtherChance() throws {
        var steps = UnseenSteps()
        let forbidden = try XCTUnwrap(risk(of: "cat ~/.ssh/id_rsa"))
        _ = steps.verdict(on: "shell", risk: forbidden)
        XCTAssertEqual(steps.verdict(on: "applescript", risk: forbidden), .asUsual, "judged as usual, a forbidden step ends the task")
        XCTAssertEqual(steps.verdict(on: "read_file", risk: nil), .asUsual, "reading files is another kind")
        guard case .refused = steps.verdict(on: "read_file", risk: forbidden) else { return XCTFail("its own first time") }
        XCTAssertEqual(steps.verdict(on: "find_files", risk: forbidden), .asUsual)
    }

    func testWhatCanBeSeenIsJudgedAsUsual() throws {
        var steps = UnseenSteps()
        let forbidden = try XCTUnwrap(risk(of: "cat ~/.ssh/id_rsa"))
        for op in ["press", "type_text", "open_url", "move_file", "run_shortcut", "mcp_call"] { XCTAssertEqual(steps.verdict(on: op, risk: forbidden), .asUsual, op) }
        XCTAssertTrue(steps.switchedOff.isEmpty)
    }

    func testOnlyAPathInTheHomeFolderIsWrittenOut() {
        for (text, home, full) in [
            ("~/Desktop", "/Users/someone", "/Users/someone/Desktop"), (" ~/Music/my song.wav ", "/Users/someone/", "/Users/someone/Music/my song.wav"),
            ("~", "/Users/someone", nil), ("~5 minutes", "/Users/someone", nil), ("/tmp/~/x", "/Users/someone", nil), ("~/a.txt\n~/b.txt", "/Users/someone", nil), ("", "/Users/someone", nil)
        ] as [(String, String, String?)] { XCTAssertEqual(HomeFolder.writtenOut(text, request: "save it there", home: home), full, text) }
        XCTAssertNil(HomeFolder.writtenOut("~/bin", request: "put ~/bin into the search field", home: "/Users/someone"), "what the user says like that stays like that")
    }

    func testTheHomeFolderIsWrittenOutInAFieldOfOneLineOnly() {
        func field(_ role: String, height: Int) -> AXNodeSnapshot { AXNodeSnapshot(id: 1, role: role, title: "Folder", value: nil, x: 0, y: 0, w: 200, h: height) }
        XCTAssertEqual(HomeFolder.text("~/Desktop", for: field("TextField", height: 24), request: "save it there"), NSHomeDirectory() + "/Desktop")
        XCTAssertEqual(HomeFolder.text("~/Desktop", for: field("TextArea", height: 300), request: "save it there"), "~/Desktop")
        XCTAssertEqual(HomeFolder.text("~/Desktop", for: field("Button", height: 24), request: "save it there"), "~/Desktop")
        XCTAssertEqual(HomeFolder.text("~/Desktop", for: nil, request: "save it there"), "~/Desktop")
    }
}

final class KeyInAWordTests: XCTestCase {
    func testAWordThatEndsLikeTheBeginningOfAKeyIsNoKey() {
        for text in ["task-management-overview-2026", "https://example.com/disk-utility-user-guide", "Open risk-assessment_template_final"] {
            XCTAssertEqual(PrivacyRedactor.redactText(text), text)
            XCTAssertFalse(PrivacyRedactor.containsSecret(text), text)
        }
    }

    func testAKeyIsStillFoundWhereverItStands() {
        let tail = String(repeating: "a1B2", count: 6)
        for text in ["sk-" + tail, "key=sk-" + tail, "\u{2022}sk-" + tail, "(sk-" + tail + ")", "Key\u{00A0}sk-" + tail, "xsk-ant-" + tail, "Tokensk-proj-" + tail] {
            XCTAssertFalse(PrivacyRedactor.redactText(text).contains(tail), text)
        }
    }
}
