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

    func testTheSecondScreenQuestionComesUpOnceAfterAllow() throws {
        let name = "ControlPermissionTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: name))
        defer { defaults.removePersistentDomain(forName: name) }
        // Someone who allowed it long ago is left alone.
        XCTAssertFalse(ScreenVisionEngine.takeSecondQuestion(from: defaults, isAllowed: true))
        defaults.set(true, forKey: "jarvis.screenQuestionPending")
        XCTAssertFalse(ScreenVisionEngine.takeSecondQuestion(from: defaults, isAllowed: false), "not allowed yet")
        XCTAssertTrue(ScreenVisionEngine.takeSecondQuestion(from: defaults, isAllowed: true))
        XCTAssertFalse(ScreenVisionEngine.takeSecondQuestion(from: defaults, isAllowed: true), "only once")
    }
}
