import XCTest
@testable import JarvisCore

/// Which windows show in a picture of the screen, and what Benson does about a browser that has a bank page in one of them.
final class WindowsInViewTests: XCTestCase {
    private typealias Window = WindowsInView.Window

    private func window(_ id: CGWindowID, _ frame: CGRect, covers: Bool = true) -> Window {
        Window(id: id, pid: pid_t(id), frame: frame, covers: covers)
    }

    private func area(_ window: Window?) -> CGFloat {
        window?.parts.reduce(0) { $0 + $1.width * $1.height } ?? 0
    }

    private let screen = CGRect(x: 0, y: 0, width: 1500, height: 900)

    // MARK: - What shows

    func testAWindowBehindAnotherDoesNotShow() {
        let shown = WindowsInView.showing([window(1, screen), window(2, CGRect(x: 100, y: 100, width: 500, height: 500))])
        XCTAssertEqual(shown.map(\.id), [1])
    }

    func testWindowsSideBySideBothShow() {
        let left = CGRect(x: 0, y: 0, width: 750, height: 900), right = CGRect(x: 750, y: 0, width: 750, height: 900)
        let shown = WindowsInView.showing([window(1, left), window(2, right)])
        XCTAssertEqual(shown.map(\.id), [1, 2])
        XCTAssertEqual(shown[1].parts, [right])
    }

    func testOnlyThePartThatShowsCounts() {
        let front = CGRect(x: 200, y: 200, width: 400, height: 300)
        let shown = WindowsInView.showing([window(1, front), window(2, screen)])
        XCTAssertEqual(shown.count, 2)
        XCTAssertEqual(area(shown[1]), 1500 * 900 - 400 * 300)
        XCTAssertFalse(shown[1].parts.contains { $0.intersects(front) }, "what is painted over must not reach into the window in front")
    }

    func testTwoWindowsTogetherCanHideAThird() {
        let left = CGRect(x: 0, y: 0, width: 800, height: 900), right = CGRect(x: 700, y: 0, width: 800, height: 900)
        XCTAssertEqual(WindowsInView.showing([window(1, left), window(2, right), window(3, screen)]).map(\.id), [1, 2])
    }

    /// An app that is left out of pictures hides nothing in them: what lies behind it is what the picture shows.
    func testAWindowThatIsLeftOutHidesNothing() {
        let shown = WindowsInView.showing([window(1, screen, covers: false), window(2, screen)])
        XCTAssertEqual(shown.map(\.id), [1, 2])
        XCTAssertEqual(area(shown[1]), 1500 * 900)
    }

    // MARK: - What happens to the browser

    func testABrowserInUseStaysInUseWhenOnlyItsOtherWindowShowsABank() {
        let verdict = SensitiveSiteGuard.verdict(isInUse: true, page: nil, others: [7: .builtIn])
        XCTAssertNil(verdict.hide)
        XCTAssertEqual(verdict.paintOver, [7])
    }

    func testABrowserBesideTheAppInUseIsLeftOut() {
        for others: [CGWindowID: SensitiveSites.Match] in [[:], [7: .builtIn]] {
            let verdict = SensitiveSiteGuard.verdict(isInUse: false, page: .builtIn, others: others)
            XCTAssertEqual(verdict.hide, .builtIn)
            XCTAssertTrue(verdict.paintOver.isEmpty)
        }
        XCTAssertEqual(SensitiveSiteGuard.verdict(isInUse: false, page: nil, others: [7: .hiddenByUser]).hide, .hiddenByUser)
    }

    func testABrowserWithNothingToHideIsLeftAlone() {
        for isInUse in [true, false] {
            let verdict = SensitiveSiteGuard.verdict(isInUse: isInUse, page: nil, others: [:])
            XCTAssertNil(verdict.hide)
            XCTAssertTrue(verdict.paintOver.isEmpty)
        }
    }

    /// Every tool that another AI can use looks for such pages first, unless it has nothing to do with the screen.
    func testOnlyToolsForTheWebSkipTheLookForHiddenPages() {
        let tools = Set(JarvisMCPServer.toolDefinitions.compactMap { $0["name"] as? String }.map(JarvisMCPServer.canonicalToolName))
        XCTAssertTrue(JarvisMCPServer.offScreenToolNames.isSubset(of: tools), "a tool was renamed")
        for tool in ["benson_screenshot", "benson_desktop_context", "benson_click", "benson_type", "benson_hotkey", "benson_scroll"] {
            XCTAssertTrue(tools.contains(tool), tool)
            XCTAssertFalse(JarvisMCPServer.offScreenToolNames.contains(tool), tool)
        }
    }

    // MARK: - The Desktop

    func testWhatLiesOnTheDesktopCanBePressedButNotTheDesktopItself() {
        XCTAssertTrue(PressTargetPolicy.isDesktopItem(role: "AXImage"))
        XCTAssertTrue(PressTargetPolicy.isDesktopItem(role: "AXTextField"))
        for role in ["AXScrollArea", "AXGroup", "AXList", "AXWindow", "AXApplication", "", nil] {
            XCTAssertFalse(PressTargetPolicy.isDesktopItem(role: role), role ?? "none")
        }
    }

    /// Terminal was in front, a file on the Desktop showed beside it, and a control of Terminal was listed at that place.
    func testAListedControlIsNotWhatShowsWhereAFileLiesOnTheDesktop() {
        func showed(_ then: pid_t?, onDesktop: Bool) -> Bool {
            PressTargetPolicy.showedListedApp(seen: 10, thereThen: then, isSystemPanel: { $0 == 30 }, isOnDesktop: { onDesktop })
        }
        XCTAssertFalse(showed(nil, onDesktop: true), "the file is what showed")
        XCTAssertTrue(showed(nil, onDesktop: false))
        XCTAssertTrue(showed(10, onDesktop: true), "its own window was there")
        XCTAssertTrue(showed(30, onDesktop: false), "an open panel")
        XCTAssertFalse(showed(20, onDesktop: false), "another app's window")
    }

    // MARK: - Instant commands in the conversation

    func testAnInstantCommandIsRememberedInTheWordsOfTheUser() {
        XCTAssertEqual(JarvisOrchestrator.instantSummary("Close this tab.", app: "Brave Browser"), "\"Close this tab\" in Brave Browser")
        XCTAssertEqual(JarvisOrchestrator.instantSummary(" volume up ", app: nil), "\"volume up\"")
        XCTAssertLessThan(JarvisOrchestrator.instantSummary(String(repeating: "a ", count: 400), app: "Notes").count, 150)
    }
}
