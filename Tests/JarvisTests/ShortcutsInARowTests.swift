import XCTest
@testable import JarvisCore

/// "Ctrl-X Ctrl-S": shortcuts of two parts, as in Emacs, VS Code and Claude Code. The same as in `ShortcutsInARowTests.cs`.
final class ShortcutsInARowTests: XCTestCase {
    func testShortcutsAreTakenApart() {
        let cases: [([String], [String])] = [
            (["ctrl+x", "ctrl+s"], ["ctrl+x", "ctrl+s"]),
            (["ctrl+x ctrl+s"], ["ctrl+x", "ctrl+s"]),
            (["ctrl+x, ctrl+s"], ["ctrl+x", "ctrl+s"]),
            (["ctrl", "x", "ctrl", "s"], ["ctrl+x", "ctrl+s"]),
            (["cmd+k", "s"], ["cmd+k", "s"]),
            (["cmd+a", "return"], ["cmd+a", "return"]),
            (["cmd", "t"], ["cmd+t"]),
            (["cmd+shift", "t"], ["cmd+shift+t"]),
            (["cmd shift+t"], ["cmd+shift+t"]),
            (["cmd", "a", "shift"], ["cmd+a+shift"]),
            (["a", "cmd"], ["a+cmd"]),
            (["cmd+,"], ["cmd+,"]),
            (["cmd", ","], ["cmd+,"]),
            (["cmd + k"], ["cmd+k"]),
            (["f5"], ["f5"]),
            (["return"], ["return"]),
            ([], [])
        ]
        for (keys, wanted) in cases { XCTAssertEqual(InputInjector.shortcuts(in: keys).map { $0.joined(separator: "+") }, wanted, "\(keys)") }
        XCTAssertEqual(InputInjector.shortcuts(in: ["cmd++"]), [["cmd", "+"]])
        XCTAssertEqual(InputInjector.shortcuts(in: ["cmd", "+"]), [["cmd", "+"]])
    }

    /// What one of them would have asked about on its own is asked about in a row too.
    func testEachIsJudged() {
        func risk(_ keys: [String]) -> SafetyRisk? {
            SafetyGate.evaluateRisk(
                for: ActionStep(op: "hotkey", keys: keys), frontmostApp: "Slack", frontmostBundleID: "com.tinyspeck.slackmacgap",
                outbound: SafetyOutboundContext(recentTypedText: "See you at 5pm")
            )
        }
        XCTAssertNil(risk(["cmd+k", "cmd+a"]))
        XCTAssertNotNil(risk(["return"]), "sends")
        XCTAssertEqual(risk(["cmd+a", "return"])?.reason, risk(["return"])?.reason)
        XCTAssertEqual(risk(["cmd+return", "cmd+return"])?.hardBlocked, true, "one question is about one thing")
        XCTAssertTrue(SafetyGate.isSendKeyAction(ActionStep(op: "hotkey", keys: ["cmd+a", "return"])))
        XCTAssertFalse(SafetyGate.isSendKeyAction(ActionStep(op: "hotkey", keys: ["ctrl+x", "ctrl+s"])))
    }
}
