import XCTest
@testable import JarvisCore

final class TypedAddressTests: XCTestCase {
    private func field(_ own: String, _ added: String) -> AddressBar.Field {
        .init(value: own + added, selection: NSRange(location: (own as NSString).length, length: (added as NSString).length))
    }

    func testWhatTheBrowserAddedIsFound() {
        XCTAssertTrue(AddressBar.hasAddition(field("https://example.com", "/someone/status/12345"), typed: "https://example.com"))
        XCTAssertTrue(AddressBar.hasAddition(field("example.com", "/news"), typed: "https://example.com"))
        XCTAssertTrue(AddressBar.hasAddition(field("Weather", " in Oslo"), typed: "weather"))
    }

    func testOtherSelectionsStay() {
        XCTAssertFalse(AddressBar.hasAddition(field("https://example.com", ""), typed: "https://example.com"))
        // Everything selected, as after Cmd+L: nothing was typed yet.
        XCTAssertFalse(AddressBar.hasAddition(.init(value: "https://example.com", selection: NSRange(location: 0, length: 19)), typed: "example.org"))
        // Selected in the middle.
        XCTAssertFalse(AddressBar.hasAddition(.init(value: "https://example.com/a/b", selection: NSRange(location: 8, length: 7)), typed: "https://"))
        // Not the words that were typed.
        XCTAssertFalse(AddressBar.hasAddition(field("somewhere.else", "/page"), typed: "example.com"))
        XCTAssertFalse(AddressBar.hasAddition(field("example.com", "/news"), typed: " "))
    }

    func testAStartingAppIsWaitedForButNotForever() {
        func waits(_ waited: Double, _ launched: Double?) -> Bool {
            FirstWindow.isWorthWaiting(waited: waited, sinceLaunched: launched, longest: 15, longestOnceLaunched: 4)
        }
        XCTAssertTrue(waits(0, nil))
        XCTAssertTrue(waits(9, nil), "a big app on a small Mac")
        XCTAssertTrue(waits(9, 3))
        XCTAssertFalse(waits(9, 4), "started, and it shows no window")
        XCTAssertFalse(waits(15, nil))
    }

    func testTheCheckIsToldWhatWasAskedBefore() throws {
        let with = JevClient.openRouterAddresseeBody("Those are from April.", after: "Move the March invoices", wakeWord: "Benson", frontmostApp: "Finder")
        XCTAssertEqual(with["state"] as? String, """
        Assistant name: Benson
        Active macOS app: Finder
        What the speaker asked the assistant just before: Move the March invoices
        Transcript: Those are from April.
        """)
        let long = JevClient.openRouterAddresseeBody("No", after: String(repeating: "a", count: 2_000), wakeWord: "Benson", frontmostApp: "Finder")
        XCTAssertLessThan(try XCTUnwrap(long["state"] as? String).count, 500)
    }

    func testAfterANewSessionTheModelKnowsIt() {
        let desktop = DesktopContextSnapshot(
            appName: "Notes", bundleID: "com.apple.Notes", pid: 42, windowTitle: "Notes",
            windowFrame: CGRect(x: 0, y: 0, width: 1512, height: 982), screenSize: CGSize(width: 1512, height: 982), elements: [],
            secureFieldRects: [], elapsedMs: 1
        )
        func text(_ isNew: Bool) -> String {
            JarvisOrchestrator.composeTurnText(
                command: "what did you just say", preOpenedNote: nil, turn: 1, defaultBrowser: "Safari", desktop: desktop,
                cdpSummary: nil, frame: nil, cursorGlobal: .zero, previousResults: [], liveSteering: [], unchangedStreak: 0, repetitionHint: nil,
                shellAllowed: false, backgroundMode: false, privacyEnabled: false, isNewSession: isNew
            )
        }
        XCTAssertTrue(text(true).contains(JarvisOrchestrator.newSessionFact))
        XCTAssertFalse(text(false).contains("NEW SESSION"))
    }
}
