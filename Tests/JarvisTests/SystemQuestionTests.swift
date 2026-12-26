import XCTest
@testable import JarvisCore

/// Return answers a question of macOS with "Allow", so no key may go out while one is up.
final class SystemQuestionTests: XCTestCase {
    private typealias Window = SystemQuestion.Window

    func testAQuestionThatLiesOverTheApps() {
        let editor = Window(bundleID: "com.apple.TextEdit"), bar = Window(bundleID: "com.apple.controlcenter", layer: 25)
        XCTAssertFalse(SystemQuestion.isUp([bar, editor]))
        XCTAssertFalse(SystemQuestion.isUp([]))
        XCTAssertTrue(SystemQuestion.isUp([bar, Window(bundleID: "com.apple.UserNotificationCenter", layer: 8), editor]), "may this app control that one")
        XCTAssertTrue(SystemQuestion.isUp([Window(bundleID: "com.apple.SecurityAgent", layer: 1000), bar, editor]), "an administrator's password")
        XCTAssertFalse(SystemQuestion.isUp([Window(bundleID: "com.apple.UserNotificationCenter", layer: 8, isVisible: false), editor]), "nothing to see, nothing asked")
        XCTAssertFalse(SystemQuestion.isUp([Window(bundleID: "", layer: 8), editor]), "a window of nobody known")
    }

    func testOfTheNormalWindowsOnlyTheFirstCounts() {
        let editor = Window(bundleID: "com.apple.TextEdit"), keys = Window(bundleID: "com.apple.keychainaccess"), open = Window(bundleID: "com.apple.CoreServicesUIAgent")
        XCTAssertTrue(SystemQuestion.isUp([open, editor]))
        XCTAssertFalse(SystemQuestion.isUp([editor, keys]), "it stands open behind the app that is used")
        XCTAssertTrue(SystemQuestion.isUp([Window(bundleID: "com.apple.TextEdit", isVisible: false), keys, editor]))
    }

    func testAQuestionThatIsLeftOpenDoesNotHoldUpTheAppThatIsUsed() {
        XCTAssertTrue(SystemQuestion.takesKeys(isUp: true, keyboardApp: "com.apple.UserNotificationCenter"))
        XCTAssertTrue(SystemQuestion.takesKeys(isUp: true, keyboardApp: nil), "macOS does not say who has the keyboard")
        XCTAssertFalse(SystemQuestion.takesKeys(isUp: true, keyboardApp: "com.apple.TextEdit"))
        XCTAssertFalse(SystemQuestion.takesKeys(isUp: false, keyboardApp: nil))
    }

    /// Seen with a real model: the click into the document was refused because "TextEdit is in front of UserNotificationCenter".
    func testAClickIntoTheAppBehindAQuestionIsNotRefused() {
        XCTAssertTrue(SystemQuestion.isNoStepFor("com.apple.UserNotificationCenter", isOwn: false))
        XCTAssertFalse(SystemQuestion.isNoStepFor("com.apple.TextEdit", isOwn: false))
        XCTAssertFalse(SystemQuestion.isNoStepFor(nil, isOwn: false))
        XCTAssertFalse(SystemQuestion.isNoStepFor("com.kenveroworks.benson", isOwn: true))
    }

    func testTheKeysThatAnswerAreLookedAtEachTime() {
        for key in [36, 76, 49, 53] { XCTAssertTrue(SystemQuestion.needsNewLook(key: key, hasModifiers: false, lastLookAge: 0)) }
        XCTAssertTrue(SystemQuestion.needsNewLook(key: 9, hasModifiers: true, lastLookAge: 0), "Command V")
        XCTAssertFalse(SystemQuestion.needsNewLook(key: 0, hasModifiers: false, lastLookAge: 0.01), "the letters of a text")
        XCTAssertTrue(SystemQuestion.needsNewLook(key: 0, hasModifiers: false, lastLookAge: 0.05))
    }

    func testTheStepSaysWhyNothingWasTyped() {
        XCTAssertTrue(SystemQuestion.keysHeldBackDetail.contains("Only the user can answer it"))
        XCTAssertFalse(InputInjector.shared.takeHeldBackKeys())
    }

    /// Seen with a real model: it tried to press "Allow" twice before it told the user.
    func testEachLookSaysThatOnlyTheUserMayAnswer() {
        func text(turn: Int, asks: Bool, inPicture: Bool = false) -> String {
            var frame = CapturedFrame(
                jpegData: Data([1]), logicalBounds: CGRect(x: 0, y: 0, width: 1_000, height: 800), encodedSize: CGSize(width: 1_000, height: 800),
                dHash: 0, captureMs: 1, isWindowCrop: false, redactedCount: 0, cursorInImage: nil
            )
            frame.showsSystemQuestion = inPicture
            return JarvisOrchestrator.composeTurnText(
                command: turn == 1 ? "write the list" : nil, preOpenedNote: nil, turn: turn, defaultBrowser: "Safari",
                desktop: DesktopContextSnapshot(
                    appName: "TextEdit", bundleID: "com.apple.TextEdit", pid: 1, windowTitle: "", windowFrame: .zero,
                    screenSize: CGSize(width: 1_000, height: 800), elements: [], secureFieldRects: [], elapsedMs: 0),
                cdpSummary: nil, frame: frame, cursorGlobal: .zero, previousResults: [], liveSteering: [], unchangedStreak: 0,
                repetitionHint: nil, shellAllowed: false, backgroundMode: false, privacyEnabled: true, macAsksUser: asks
            )
        }
        for turn in [1, 2] {
            XCTAssertTrue(text(turn: turn, asks: true).contains(SystemQuestion.noteForModel))
            XCTAssertFalse(text(turn: turn, asks: false).contains("MACOS ASKS"))
            XCTAssertFalse(text(turn: turn, asks: false).contains(SystemQuestion.goneNote))
            // The user has answered it, and the picture still shows it: a model then looked for its "Allow".
            XCTAssertTrue(text(turn: turn, asks: false, inPicture: true).contains(SystemQuestion.goneNote))
            XCTAssertFalse(text(turn: turn, asks: true, inPicture: true).contains(SystemQuestion.goneNote), "still open")
        }
    }

    /// Otherwise "undo" would take back something of the user's own.
    @MainActor
    func testAStepWhoseKeysWereHeldBackCannotBeUndone() {
        let journal = ActionJournal()
        journal.beginTask(command: "write the list", priorFrontmostBundleID: "com.apple.TextEdit", priorFrontmostName: "TextEdit")
        let before = journal.entryCount
        journal.record(.typedText(charCount: 3, bundleID: "com.apple.TextEdit"))
        journal.forget(after: before)
        XCTAssertNil(journal.finishTask(), "nothing was typed")
        journal.beginTask(command: "write the list", priorFrontmostBundleID: "com.apple.TextEdit", priorFrontmostName: "TextEdit")
        journal.record(.typedText(charCount: 3, bundleID: "com.apple.TextEdit"))
        let second = journal.entryCount
        journal.record(.typedText(charCount: 9, bundleID: "com.apple.TextEdit"))
        journal.forget(after: second)
        XCTAssertNotNil(journal.finishTask(), "the step before it was typed")
    }
}
