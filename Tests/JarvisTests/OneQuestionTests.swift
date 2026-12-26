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

    // MARK: - One deletion in several steps

    private let menu = CGRect(x: 400, y: 300, width: 160, height: 24), bin = CGRect(x: 380, y: 780, width: 30, height: 30)
    private let said = "can you delete that video for everyone and then send the text without it"

    private func deletion(_ name: String = "Delete", steps: Int = 1, twin: Bool = false, covered: Int = 0) -> AllowedChoice {
        AllowedChoice(name: name, app: "w", at: Date(), steps: steps, place: menu, hadTwin: twin, covered: covered)
    }

    func testOneYesCoversADeletionInSeveralSteps() {
        XCTAssertTrue(deletion().goesOn(with: "\u{200E}Delete", app: "w", at: bin, said: said, dialogText: nil))
        XCTAssertTrue(deletion(covered: 1).goesOn(with: "Delete for everyone", app: "w", at: bin, said: said, dialogText: nil))
        XCTAssertTrue(deletion(covered: 1).goesOn(with: "Delete for everyone", app: "w", at: bin, said: said, dialogText: "Delete message?"))
    }

    func testAnotherDeletionIsAskedAbout() {
        XCTAssertFalse(deletion().goesOn(with: "Delete", app: "w", at: menu, said: said, dialogText: nil), "the same button, for the next thing")
        XCTAssertFalse(deletion(twin: true).goesOn(with: "Delete", app: "w", at: bin, said: said, dialogText: nil), "one for each row")
        XCTAssertFalse(deletion(steps: 2).goesOn(with: "Delete", app: "w", at: bin, said: said, dialogText: nil), "something else was done in between")
        XCTAssertFalse(deletion(covered: 2).goesOn(with: "Delete", app: "w", at: bin, said: said, dialogText: nil))
        XCTAssertFalse(deletion().goesOn(with: "Delete", app: "other", at: bin, said: said, dialogText: nil))
        XCTAssertFalse(deletion().goesOn(with: "Delete", app: "w", at: nil, said: said, dialogText: nil), "nobody knows where it is")
    }

    func testWhatADeletionAddsIsAskedAbout() {
        XCTAssertFalse(deletion().goesOn(with: "Delete for everyone", app: "w", at: bin, said: "delete that video", dialogText: nil))
        XCTAssertFalse(deletion().goesOn(with: "Delete all chats", app: "w", at: bin, said: said, dialogText: nil))
        for dialog in ["Delete 3 messages?", "Delete “Holiday plan”?", "Delete and pay $5?", "All your files will be erased."] {
            XCTAssertFalse(deletion().goesOn(with: "Delete", app: "w", at: bin, said: said, dialogText: dialog), dialog)
        }
        XCTAssertFalse(deletion().goesOn(with: "Delete for everyone", app: "w", at: bin, said: said, dialogText: "Delete 3 messages?"))
        XCTAssertFalse(deletion("Approve").goesOn(with: "Approve", app: "w", at: bin, said: "approve it", dialogText: nil), "only for deleting")
    }

    func testAButtonForEachRowIsSeen() {
        XCTAssertFalse(AllowedChoice.hasTwin("Delete", at: menu, in: [("Delete", menu), ("Reply", bin)]))
        XCTAssertTrue(AllowedChoice.hasTwin("Delete", at: menu, in: [("Delete", menu), ("delete", bin)]))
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
                         "Edit > Copy", "View > as List"].map { MenuCommand(path: $0.components(separatedBy: " > "), shortcut: nil, action: nil) }

    private func found(_ query: String) -> String? {
        guard case .one(let index) = MenuCommand.find(query, in: menus) else { return nil }
        return menus[index].fullPath
    }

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
