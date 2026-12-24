import Foundation
import XCTest
@testable import JarvisCore

/// A yes to "Empty the Trash?" also covers the app's own "are you sure?" about it, and nothing beyond it.
final class OneQuestionTests: XCTestCase {

    private let finder = "Are you sure you want to permanently erase the items in the Trash?\nYou can’t undo this action."
    private func allowed(_ name: String, app: String = "com.apple.finder", steps: Int = 1, ago: TimeInterval = 3) -> AllowedChoice {
        AllowedChoice(name: name, app: app, at: Date().addingTimeInterval(-ago), steps: steps)
    }

    func testTheAppsOwnQuestionIsNotASecondOne() {
        XCTAssertTrue(allowed("Empty Trash").answers("Empty Trash", app: "com.apple.finder", dialogText: finder))
        XCTAssertTrue(allowed("Empty Trash…").answers("OK", app: "com.apple.finder", dialogText: finder))
        XCTAssertTrue(allowed("Delete note", app: "n").answers("Delete note", app: "n", dialogText: "Delete this note?\nThis can’t be undone."))
        XCTAssertTrue(allowed("Restart", app: "n").answers("Restart", app: "n", dialogText: "Are you sure you want to restart your computer now?"))
    }

    func testOnlyRightAfterwardsAndInTheSameApp() {
        XCTAssertFalse(allowed("Empty Trash", steps: 2).answers("Empty Trash", app: "com.apple.finder", dialogText: finder))
        XCTAssertFalse(allowed("Empty Trash", ago: 40).answers("Empty Trash", app: "com.apple.finder", dialogText: finder))
        XCTAssertFalse(allowed("Empty Trash").answers("Empty Trash", app: "com.apple.Notes", dialogText: finder))
    }

    func testWhatTheUserHasNotHeardAboutIsAsked() {
        for (choice, button, dialog) in [
            ("Delete", "Delete", "Delete “Holiday plan”?\nThis can’t be undone."),
            ("Delete", "Delete", "Delete 3 photos?\nThey will be removed from all your devices."),
            ("Delete", "Delete", "All your files will be erased."),
            ("Delete note", "OK", "Your account will be deleted."),
            ("Subscribe", "Subscribe", "You will be charged $49.99 today."),
            ("Delete", "OK", "You will be charged $49.99 today."),
            ("Send", "Send", "Your message will be sent to 240 people."),
            ("Empty Trash", "Erase All Content and Settings", finder),
            ("Empty Trash", "Empty Trash", "Welcome back, Sam!"),
            ("", "OK", finder),
        ] {
            XCTAssertFalse(allowed(choice, app: "a").answers(button, app: "a", dialogText: dialog), "\(choice) > \(button): \(dialog)")
        }
    }

    func testTheCardSaysWhatHappens() throws {
        let finder = try XCTUnwrap(SafetyGate.evaluateRisk(for: ActionStep(op: "hotkey", keys: ["cmd", "shift", "delete"]), frontmostApp: "Finder"))
        XCTAssertEqual(finder.summary, "Empty the Trash")
        XCTAssertEqual(finder.control, "Empty Trash")
        let other = try XCTUnwrap(SafetyGate.evaluateRisk(for: ActionStep(op: "hotkey", keys: ["cmd", "shift", "delete"]), frontmostApp: "Notes"))
        XCTAssertNil(other.control)
        let menu = try XCTUnwrap(SafetyGate.evaluateRisk(for: ActionStep(op: "ax_menu", label: "Finder > Empty Trash…"), frontmostApp: "Finder"))
        XCTAssertEqual(menu.control, "Empty Trash…")
    }

    // MARK: - Menus

    private let menus = ["Finder > About Finder", "Finder > Empty Trash…", "File > New Folder", "File > Export > PDF…", "File > Close", "Window > Close",
                         "Edit > Copy", "View > as List"].map { (title: MenuPath.lastItem(of: $0), path: $0) }

    private func found(_ query: String) -> String? { MenuPath.find(query, in: menus).map { menus[$0].path } }

    func testMenuItemsAreFoundByTheirPath() {
        XCTAssertEqual(found("Finder > Empty Trash"), "Finder > Empty Trash…")
        XCTAssertEqual(found("file>export>pdf"), "File > Export > PDF…")
        XCTAssertEqual(found("New Folder"), "File > New Folder")
        XCTAssertEqual(found("Window > Close"), "Window > Close")
    }

    func testTheRightItemUnderTheWrongMenuIsFound() {
        XCTAssertEqual(found("File > Empty Trash"), "Finder > Empty Trash…")
        XCTAssertEqual(found("Edit > as List"), "View > as List")
        XCTAssertNil(found("Edit > Close"), "two items have that name")
        XCTAssertNil(found("File > Burn to Disc"))
        XCTAssertNil(found(" "))
    }
}
