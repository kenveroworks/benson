import XCTest
@testable import JarvisCore

final class ControlPermissionTests: XCTestCase {
    private func on(_ major: Int, _ minor: Int) -> ControlPermission {
        ControlPermission(version: OperatingSystemVersion(majorVersion: major, minorVersion: minor, patchVersion: 0))
    }

    func testTheNameFollowsTheMacOSVersion() {
        for old in [on(14, 0), on(26, 6), on(27, 2)] {
            XCTAssertEqual(old.systemName, "Accessibility")
            XCTAssertEqual(old.title, "Accessibility")
            XCTAssertEqual(old.detail(usual: "Clicks for you."), "Clicks for you.")
        }
        for new in [on(27, 3), on(27, 10), on(28, 0)] {
            XCTAssertEqual(new.systemName, "System & App Protection Override")
            XCTAssertEqual(new.title, "Control your Mac")
            XCTAssertTrue(new.detail(usual: "Clicks for you.").contains(new.systemName))
        }
    }

    /// System Settings on top of macOS's own question hid it, and people met it after setup.
    @MainActor
    func testSystemSettingsStaysClosedWhileMacOSAsks() async {
        var looks = 0
        let late = await PermissionQuestion.appears(after: [7], now: { looks += 1; return looks < 4 ? [7] : [7, 45] }, pause: {})
        XCTAssertTrue(late, "a new question, a moment later")
        let old = await PermissionQuestion.appears(after: [7], now: { [7] }, pause: {})
        XCTAssertFalse(old, "a question that was already open is not the answer to this one")
        let none = await PermissionQuestion.appears(after: [], now: { [] }, pause: {})
        XCTAssertFalse(none, "macOS asks once: after that, System Settings opens")
    }
}
