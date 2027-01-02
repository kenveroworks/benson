import CoreGraphics
import XCTest
@testable import JarvisCore

/// Putting windows side by side: what counts as done is where the window ended up. Nothing here moves a real window;
/// `FakeWindow` behaves like the ones that caused trouble.
@MainActor
final class WindowArrangerTests: XCTestCase {

    /// A 13-inch screen without its menu bar and Dock.
    private let area = CGRect(x: 0, y: 33, width: 1512, height: 868)
    private let screen = CGRect(x: 0, y: 0, width: 1512, height: 982)

    func testAnOrdinaryWindowGoesWhereItWasSent() async {
        for (layout, wanted) in [(WindowArranger.Layout.left, CGRect(x: 0, y: 33, width: 756, height: 868)),
                                 (.right, CGRect(x: 756, y: 33, width: 756, height: 868)), (.maximize, area)] {
            let window = FakeWindow(CGRect(x: 200, y: 150, width: 900, height: 600), area: area)
            let outcome = await WindowArranger.run(layout, on: window)
            XCTAssertEqual(outcome, .arranged(leftFullScreen: false), "\(layout)")
            XCTAssertEqual(window.frame, wanted)
            XCTAssertEqual(window.log, ["place"])
        }
    }

    /// What went wrong on 22 December: every move was accepted, and nothing moved, because the browser was full screen.
    func testAFullScreenWindowLeavesFullScreenBeforeItMoves() async {
        let window = FakeWindow(screen, area: area)
        window.fullScreen = .leavesAfter(polls: 9)
        let outcome = await WindowArranger.run(.left, on: window)
        XCTAssertEqual(outcome, .arranged(leftFullScreen: true))
        XCTAssertEqual(window.log, ["leave", "place"])
        XCTAssertEqual(window.frame, CGRect(x: 0, y: 33, width: 756, height: 868))
        XCTAssertTrue(outcome.detail(.left, app: "Brave Browser").contains("out of full screen"))
    }

    /// Both windows of a Split View say they are in full screen, and so "maximize" and "full screen" did nothing there.
    func testAWindowBesideAnotherComesOutOfTheSplitFirst() async {
        for layout in [WindowArranger.Layout.maximize, .left] {
            let window = FakeWindow(CGRect(x: 0, y: 0, width: 750, height: 982), area: area)
            (window.fullScreen, window.isInSplitView) = (.leavesAfter(polls: 5), true)
            let outcome = await WindowArranger.run(layout, on: window)
            XCTAssertEqual(outcome, .arranged(leftFullScreen: true), "\(layout)")
            XCTAssertEqual(window.frame, layout.frame(in: area))
            XCTAssertEqual(window.log, ["leave", "place"])
        }
        let window = FakeWindow(CGRect(x: 0, y: 0, width: 750, height: 982), area: area)
        (window.fullScreen, window.isInSplitView) = (.leavesAfter(polls: 5), true)
        let outcome = await WindowArranger.run(.fullScreen, on: window)
        XCTAssertEqual(outcome, .arranged(leftFullScreen: false))
        XCTAssertEqual(window.log, ["leave", "enter"])
        let state = await window.state()
        XCTAssertEqual(state?.hasOwnSpace, true)
    }

    func testItAsksAgainWhenTheFirstRequestToLeaveWasIgnored() async {
        let window = FakeWindow(screen, area: area)
        window.fullScreen = .leavesAfter(polls: 4)
        window.ignoresLeaving = 1
        let outcome = await WindowArranger.run(.right, on: window)
        XCTAssertEqual(outcome, .arranged(leftFullScreen: true))
        XCTAssertEqual(window.log, ["leave", "leave", "place"])
    }

    func testAWindowThatStaysFullScreenIsReportedAndNotMoved() async {
        let window = FakeWindow(screen, area: area)
        window.fullScreen = .never
        let outcome = await WindowArranger.run(.left, on: window)
        XCTAssertEqual(outcome, .stillFullScreen)
        XCTAssertFalse(outcome.worked)
        XCTAssertFalse(window.log.contains("place"))
        XCTAssertLessThan(window.waited, 5)
        XCTAssertEqual(outcome.reply(app: "Keynote"), "I couldn't get Keynote out of full screen.")
    }

    func testAWindowThatIgnoresTheMoveIsNeverReportedAsDone() async {
        let window = FakeWindow(CGRect(x: 200, y: 150, width: 900, height: 600), area: area)
        window.obeys = false
        let outcome = await WindowArranger.run(.left, on: window)
        XCTAssertEqual(outcome, .didNotMove(CGRect(x: 200, y: 150, width: 900, height: 600)))
        XCTAssertFalse(outcome.worked)
        XCTAssertEqual(window.log, ["place", "place", "system"])
    }

    func testTheMacsOwnTilingIsTriedLast() async {
        let window = FakeWindow(CGRect(x: 200, y: 150, width: 900, height: 600), area: area)
        window.obeys = false
        // With macOS's margins between tiles.
        window.system = { $0.insetBy(dx: 8, dy: 8) }
        let outcome = await WindowArranger.run(.right, on: window)
        XCTAssertEqual(outcome, .arranged(leftFullScreen: false))
        XCTAssertEqual(window.log.last, "system")
    }

    func testAWindowThatIsPutBackOnceIsMovedAgain() async {
        let window = FakeWindow(CGRect(x: 200, y: 150, width: 900, height: 600), area: area)
        window.putsBack = 1
        let outcome = await WindowArranger.run(.left, on: window)
        XCTAssertEqual(outcome, .arranged(leftFullScreen: false))
        XCTAssertEqual(window.log, ["place", "place"])
    }

    /// Slack, Spotify and others don't go below a width: on the right they stay on the screen.
    func testAWindowWithASmallestWidthStaysOnTheScreen() async {
        for layout in [WindowArranger.Layout.left, .right] {
            let window = FakeWindow(CGRect(x: 100, y: 100, width: 1200, height: 700), area: area)
            window.smallest = CGSize(width: 940, height: 560)
            let outcome = await WindowArranger.run(layout, on: window)
            let x: CGFloat = layout == .left ? 0 : 1512 - 940
            XCTAssertEqual(outcome, .ownSize(CGRect(x: x, y: 33, width: 940, height: 868)), "\(layout)")
            XCTAssertTrue(outcome.worked)
            XCTAssertTrue(outcome.detail(layout, app: "Slack").contains("940x868"))
        }
    }

    /// WhatsApp needs a bit more than half of a small screen. It goes to the edge once, and stays there.
    func testAWindowThatIsTooWideDoesNotJump() async {
        let window = FakeWindow(CGRect(x: 100, y: 100, width: 900, height: 700), area: area)
        window.smallest = CGSize(width: 800, height: 560)
        let outcome = await WindowArranger.run(.right, on: window)
        XCTAssertEqual(outcome, .ownSize(CGRect(x: 1512 - 800, y: 33, width: 800, height: 868)))
        XCTAssertEqual(window.log, ["place", "place"])
        XCTAssertLessThan(window.waited, 0.4)

        // So little that it counts as half, and still nothing of it is beyond the screen.
        window.smallest.width = 770
        let next = await WindowArranger.run(.right, on: window)
        XCTAssertEqual(next, .arranged(leftFullScreen: false))
        XCTAssertEqual(window.frame.maxX, area.maxX)
    }

    /// One that takes its new size a moment later has no gap beside it in the end.
    func testAWindowThatTakesItsSizeLateEndsWhereItBelongs() async {
        for layout in [WindowArranger.Layout.right, .bottomRight] {
            let window = FakeWindow(CGRect(x: 100, y: 100, width: 1200, height: 700), area: area)
            window.takesSizeAfter = 3
            let outcome = await WindowArranger.run(layout, on: window)
            XCTAssertEqual(outcome, .arranged(leftFullScreen: false), "\(layout)")
            XCTAssertEqual(window.frame, layout.frame(in: area), "\(layout)")
        }
    }

    /// System Settings and Calculator don't grow.
    func testAWindowThatCantGrowStillGoesToItsSide() async {
        for (layout, x) in [(WindowArranger.Layout.left, CGFloat(0)), (.right, 756)] {
            let window = FakeWindow(CGRect(x: 400, y: 200, width: 715, height: 600), area: area)
            window.largest = CGSize(width: 715, height: 868)
            let outcome = await WindowArranger.run(layout, on: window)
            XCTAssertTrue(outcome.worked, "\(layout)")
            XCTAssertEqual(window.frame.minX, x)
        }
    }

    /// A terminal's size is a whole number of characters.
    func testATerminalsRoundedSizeCounts() async {
        let window = FakeWindow(CGRect(x: 100, y: 100, width: 800, height: 500), area: area)
        window.step = CGSize(width: 7, height: 16)
        let outcome = await WindowArranger.run(.left, on: window)
        XCTAssertEqual(outcome, .arranged(leftFullScreen: false))
    }

    func testAnAppWithoutAWindow() async {
        let window = FakeWindow(.zero, area: area)
        window.exists = false
        let outcome = await WindowArranger.run(.left, on: window)
        XCTAssertEqual(outcome, .noWindow)
        XCTAssertEqual(outcome.detail(.left, app: "Mail"), "Mail has no window to arrange")
    }

    func testStopEndsIt() async {
        let window = FakeWindow(screen, area: area)
        window.fullScreen = .leavesAfter(polls: 20)
        window.stopsAfter = 0.5
        let outcome = await WindowArranger.run(.left, on: window)
        XCTAssertEqual(outcome, .interrupted)
        XCTAssertFalse(window.log.contains("place"))
    }

    // MARK: - Full screen

    func testAWindowGoesIntoFullScreenAndStaysThere() async {
        let window = FakeWindow(CGRect(x: 200, y: 150, width: 900, height: 600), area: area)
        window.goesFullAfter = 7
        let outcome = await WindowArranger.run(.fullScreen, on: window)
        XCTAssertEqual(outcome, .arranged(leftFullScreen: false))
        XCTAssertEqual(outcome.detail(.fullScreen, app: "Preview"), "Preview is in full screen now (checked)")
        XCTAssertEqual(window.log, ["enter"])
        // Asked for once more, it is not taken out of it.
        let again = await WindowArranger.run(.fullScreen, on: window)
        XCTAssertEqual(again, .arranged(leftFullScreen: false))
        XCTAssertEqual(window.log, ["enter"])
    }

    func testItAsksAgainWhenTheFirstRequestForFullScreenWasIgnored() async {
        let window = FakeWindow(CGRect(x: 200, y: 150, width: 900, height: 600), area: area)
        window.goesFullAfter = 2
        window.ignoresEntering = 1
        let outcome = await WindowArranger.run(.fullScreen, on: window)
        XCTAssertEqual(outcome, .arranged(leftFullScreen: false))
        XCTAssertEqual(window.log, ["enter", "enter"])
    }

    /// The Calculator has no full screen.
    func testAWindowWithoutFullScreenFillsTheScreenAndSaysSo() async {
        let window = FakeWindow(CGRect(x: 200, y: 150, width: 900, height: 600), area: area)
        window.hasFullScreen = false
        let outcome = await WindowArranger.run(.fullScreen, on: window)
        XCTAssertEqual(outcome, .onlyFills)
        XCTAssertTrue(outcome.worked)
        XCTAssertEqual(window.frame, area)
        XCTAssertEqual(outcome.reply(app: "Notes"), "Notes can't go full screen, so its window fills the screen.")
        let stuck = FakeWindow(CGRect(x: 200, y: 150, width: 900, height: 600), area: area)
        (stuck.hasFullScreen, stuck.obeys) = (false, false)
        let none = await WindowArranger.run(.fullScreen, on: stuck)
        XCTAssertFalse(none.worked)
    }

    func testOnlyTheWordsFullScreenMeanFullScreen() {
        for said in ["full screen", "full_screen", "Full-Screen", "fullscreen", "make it full screen", "you didn't make it full screen"] {
            XCTAssertTrue(WindowArranger.Layout.isFullScreen(said), said)
        }
        for said in ["fill the screen", "make it full", "maximize it", "not full screen, just maximize it", "the screen is full", "zoom it to full screen size"] {
            XCTAssertFalse(WindowArranger.Layout.isFullScreen(said), said)
        }
    }

    // MARK: - In the Dock

    func testAMinimizedWindowComesBackBeforeItIsArranged() async {
        let window = FakeWindow(CGRect(x: 300, y: 200, width: 700, height: 500), area: area)
        window.minimized = true
        window.comesBackAfter = 4
        let outcome = await WindowArranger.run(.right, on: window)
        XCTAssertEqual(outcome, .arranged(leftFullScreen: false))
        XCTAssertEqual(window.log.first, "bring back")
        XCTAssertEqual(window.frame, WindowArranger.Layout.right.frame(in: area))
        let open = FakeWindow(CGRect(x: 300, y: 200, width: 700, height: 500), area: area)
        _ = await WindowArranger.run(.right, on: open)
        XCTAssertFalse(open.log.contains("bring back"))
    }

    // MARK: - The names

    func testTheSideMayBeWrittenInAnyUsualWay() {
        for said in ["left", "Left half", "left_half", "tile left", " LEFT ", "left side", "half", "half screen"] { XCTAssertEqual(WindowArranger.Layout(said), .left, said) }
        for said in ["right", "right_half", "snap right"] { XCTAssertEqual(WindowArranger.Layout(said), .right, said) }
        for said in ["maximize", "maximise", "full", "fill", "fill the screen"] { XCTAssertEqual(WindowArranger.Layout(said), .maximize, said) }
        for said in ["full_screen", "full screen", "Fullscreen"] { XCTAssertEqual(WindowArranger.Layout(said), .fullScreen, said) }
        for said in ["top", "top half", "upper half"] { XCTAssertEqual(WindowArranger.Layout(said), .top, said) }
        for said in ["bottom", "lower half", "bottom_half"] { XCTAssertEqual(WindowArranger.Layout(said), .bottom, said) }
        for (said, corner) in [("top left", WindowArranger.Layout.topLeft), ("top_right", .topRight), ("Bottom-left corner", .bottomLeft), ("the lower right quarter", .bottomRight), ("right top", .topRight)] {
            XCTAssertEqual(WindowArranger.Layout(said), corner, said)
        }
        for said in ["", "Slack", "desktop", "leftover", "stop"] { XCTAssertNil(WindowArranger.Layout(said), said) }
        for layout in WindowArranger.Layout.allCases { XCTAssertEqual(WindowArranger.Layout(layout.rawValue), layout) }
    }

    /// The name of an app or a page may have such a word in it.
    func testANameWithAPlaceInItIsAName() {
        for place in ["left", "right_half", "top right corner", "the bottom of the screen", "maximize", "fullscreen", "full_screen"] { XCTAssertTrue(WindowArranger.Layout.isOnlyAPlace(place), place) }
        for name in ["Top stories", "Left 4 Dead", "1Password right", "Full Moon", "Slack", ""] { XCTAssertFalse(WindowArranger.Layout.isOnlyAPlace(name), name) }
        XCTAssertEqual(SafetyGate.evaluateRisk(for: ActionStep(op: "arrange_window", target: "1Password right"), webTainted: false) == nil, false)
    }

    // MARK: - Top, bottom and corners

    func testHalvesAndCornersFillTheScreenWithoutAGap() {
        func frame(_ layout: WindowArranger.Layout) -> CGRect { layout.frame(in: area) }
        XCTAssertEqual(frame(.top), CGRect(x: 0, y: 33, width: 1512, height: 434))
        XCTAssertEqual(frame(.bottom), CGRect(x: 0, y: 467, width: 1512, height: 434))
        XCTAssertEqual(frame(.topLeft), CGRect(x: 0, y: 33, width: 756, height: 434))
        XCTAssertEqual(frame(.bottomRight), CGRect(x: 756, y: 467, width: 756, height: 434))
        XCTAssertEqual(frame(.topRight).union(frame(.bottomRight)), frame(.right))
        XCTAssertEqual(frame(.topLeft).union(frame(.topRight)), frame(.top))
    }

    func testAWindowGoesToAnyHalfOrCorner() async {
        for layout in WindowArranger.Layout.allCases where layout != .fullScreen {
            let window = FakeWindow(CGRect(x: 200, y: 150, width: 900, height: 600), area: area)
            let outcome = await WindowArranger.run(layout, on: window)
            XCTAssertEqual(outcome, .arranged(leftFullScreen: false), "\(layout)")
            XCTAssertEqual(window.frame, layout.frame(in: area), "\(layout)")
        }
        XCTAssertEqual(WindowArranger.Outcome.arranged(leftFullScreen: false).detail(.topRight, app: "Notes"), "Notes is in the top right corner now (checked)")
    }

    /// A window that is too big for a corner stays on the screen, against both edges.
    func testAWindowTooBigForItsCornerStaysOnTheScreen() async {
        let window = FakeWindow(CGRect(x: 100, y: 100, width: 1200, height: 700), area: area)
        window.smallest = CGSize(width: 940, height: 560)
        let outcome = await WindowArranger.run(.bottomRight, on: window)
        XCTAssertEqual(outcome, .ownSize(CGRect(x: 1512 - 940, y: 901 - 560, width: 940, height: 560)))
    }

    /// The Calculator keeps its size.
    func testASmallWindowGoesToItsCorner() async {
        for layout in [WindowArranger.Layout.topLeft, .topRight, .bottomLeft, .bottomRight, .top, .bottom] {
            let window = FakeWindow(CGRect(x: 600, y: 300, width: 230, height: 408), area: area)
            window.largest = CGSize(width: 230, height: 408)
            let outcome = await WindowArranger.run(layout, on: window)
            XCTAssertTrue(outcome.worked, "\(layout)")
            XCTAssertTrue(layout.frame(in: area).contains(window.frame), "\(layout)")
        }
    }

    /// macOS has no keys for the corners.
    func testACornerIsNotAskedOfTheMac() async {
        let window = FakeWindow(CGRect(x: 200, y: 150, width: 900, height: 600), area: area)
        window.obeys = false
        let outcome = await WindowArranger.run(.topLeft, on: window)
        XCTAssertFalse(outcome.worked)
        XCTAssertEqual(window.log, ["place", "place", "place"])
    }

    func testAWindowIsFoundByItsTitleOrItsApp() {
        func window(_ app: String, _ title: String) -> NativeOSTools.WindowSummary {
            .init(windowID: 1, pid: 1, appName: app, bundleID: "", title: title, bounds: area)
        }
        let open = [window("Brave Browser", "Lo-fi mix - YouTube"), window("Slack", "general - Kenvero"), window("Preview", "Invoice 12.pdf")]
        XCTAssertEqual(NativeOSTools.bestWindow(matching: "YouTube", in: open)?.appName, "Brave Browser")
        XCTAssertEqual(NativeOSTools.bestWindow(matching: "the invoice", in: open)?.appName, nil)
        XCTAssertEqual(NativeOSTools.bestWindow(matching: "invoice", in: open)?.appName, "Preview")
        XCTAssertEqual(NativeOSTools.bestWindow(matching: "slack", in: open)?.appName, "Slack")
        XCTAssertNil(NativeOSTools.bestWindow(matching: "Figma", in: open))
        XCTAssertNil(NativeOSTools.bestWindow(matching: " ", in: open))
        // The sign in Terminal's title moved on, and the app was put behind the title.
        let terminal = [window("Slack", "general"), window("Terminal", "benson — ◐ Tidy the garden shed — claude")]
        XCTAssertEqual(NativeOSTools.bestWindow(matching: "benson — ◑ Tidy the garden shed", in: terminal)?.appName, "Terminal")
        // "Switch to Claude" with no app of that name.
        XCTAssertTrue(NativeOSTools.isInATitle("Claude", of: terminal))
        XCTAssertTrue(NativeOSTools.isInATitle("garden shed", of: terminal))
        for name in ["Claudette", "shed garden", "Terminal", "ch", ""] { XCTAssertFalse(NativeOSTools.isInATitle(name, of: terminal), name) }
        XCTAssertEqual(NativeOSTools.bestWindow(matching: "Tidy the garden shed — , Terminal", in: terminal)?.appName, "Terminal")
        XCTAssertNil(NativeOSTools.bestWindow(matching: "Tidy the garden house", in: terminal))
    }

    /// A tab behind another is a window that is somewhere else. A message typed after a switch must not go to the wrong one.
    func testANameThatFitsSeveralTabsIsInDoubt() {
        func window(_ id: UInt32, _ app: String, _ title: String) -> NativeOSTools.WindowSummary {
            .init(windowID: id, pid: pid_t(app.utf8.count), appName: app, bundleID: "", title: title, bounds: area)
        }
        func meant(_ name: String, _ here: [NativeOSTools.WindowSummary], _ elsewhere: [NativeOSTools.WindowSummary]) -> [UInt32] {
            NativeOSTools.meant(by: name, here: here, elsewhere: elsewhere).map { [$0.window.windowID] + $0.others.map(\.windowID) } ?? []
        }
        let browser = window(1, "Firefox", "Weather in Oslo"), shell = window(2, "Terminal", "recipes — -zsh"), menu = window(3, "Terminal", "atlas — Fix the menu — claude")
        let map = window(4, "Terminal", "atlas — Draw the map — claude"), twin = window(5, "Terminal", "atlas — Draw the map — claude"), sketch = window(6, "Krita", "map of the atlas.kra")
        XCTAssertEqual(meant("atlas", [browser, shell], [menu, map, sketch]), [3, 4], "neither shows, and both fit")
        XCTAssertEqual(meant("atlas — Draw the map — claude", [browser, shell], [menu, map]), [4], "the whole title")
        XCTAssertEqual(meant("atlas — Draw the map — claude", [browser, shell], [menu, map, twin]), [4, 5], "two chats of one name")
        XCTAssertEqual(meant("atlas", [browser, map], [menu]), [4], "it shows behind the browser, so it was used last")
        XCTAssertEqual(meant("atlas", [map, browser], [menu]), [4, 3], "asked for while it is in front already: the other one may be meant")
        XCTAssertEqual(meant("Terminal", [map, browser], [menu, shell]), [4], "the app itself")
        XCTAssertEqual(meant("fix the menu", [browser, shell], [map, menu]), [3])
        XCTAssertEqual(meant("kitchen", [browser, shell], [map, menu]), [])
    }

    // MARK: - Safety

    /// Naming an app opens it, so what can't be opened can't be arranged either.
    func testArrangingAnAppFollowsTheRulesForOpeningIt() {
        func risk(_ target: String?, web: Bool = false, layout: String? = "left") -> SafetyRisk? {
            SafetyGate.evaluateRisk(for: ActionStep(op: "arrange_window", target: target, layout: layout), webTainted: web)
        }
        for target in [nil, "", "Slack", "Brave Browser", "YouTube", "Desktop", "my desktop", "Benson"] {
            XCTAssertNil(risk(target), target ?? "none")
        }
        XCTAssertNil(risk("right", layout: nil))
        XCTAssertEqual(risk("1Password")?.hardBlocked, true)
        XCTAssertEqual(risk("Keychain Access")?.hardBlocked, true)
        XCTAssertEqual(risk("../../evil.app")?.hardBlocked, true)
        XCTAssertNil(risk("Terminal", web: true))
        XCTAssertEqual(risk("1Password", web: true)?.hardBlocked, true)
    }

    // MARK: - Skills

    func testASkillKeepsTheAppAndTheSide() {
        func step(_ action: ActionStep, app: String?) -> SemanticStep? {
            var context = SkillStepBuilder.Context()
            context.app = app
            guard case .step(let step) = SkillStepBuilder.build(action, context: context) else { return nil }
            return step
        }
        let slack = step(ActionStep(op: "arrange_window", target: "slack", layout: "right"), app: "Slack")
        XCTAssertEqual(slack?.app, "Slack")
        XCTAssertEqual(slack?.layout, "right")
        XCTAssertNil(slack?.target)
        // The page was named, the browser is what moved.
        let page = step(ActionStep(op: "arrange_window", target: "YouTube", layout: "left"), app: "Brave Browser")
        XCTAssertEqual(page?.app, "Brave Browser")
        // Said without a layout.
        XCTAssertEqual(step(ActionStep(op: "arrange_window", target: "left"), app: "Notes")?.layout, "left")
        XCTAssertEqual(step(ActionStep(op: "arrange_window", target: "Notes"), app: "Notes")?.layout, "maximize")
        let desktop = step(ActionStep(op: "arrange_window", target: "my desktop", layout: "right"), app: "Desktop")
        XCTAssertNil(desktop?.app)
        XCTAssertEqual(desktop?.target, "Desktop")
        XCTAssertEqual(desktop.map(SkillText.describe), "Show the desktop on the right")
    }
}

@MainActor
private final class FakeWindow: WindowActing {
    enum FullScreen { case no, leavesAfter(polls: Int), never }

    private(set) var frame: CGRect
    private let area: CGRect
    var exists = true
    var fullScreen = FullScreen.no
    var isInSplitView = false
    var ignoresLeaving = 0
    var obeys = true
    var putsBack = 0
    /// How many looks it takes until the window has the size it was asked for. The place it takes at once.
    var takesSizeAfter = 0
    private var comingSize: (size: CGSize, looks: Int)?
    var smallest = CGSize.zero
    var largest = CGSize(width: 10_000, height: 10_000)
    var step = CGSize(width: 1, height: 1)
    var system: ((CGRect) -> CGRect)?
    var stopsAfter = Double.infinity
    /// In the Dock, and how many polls it takes to come out of it.
    var minimized = false
    var comesBackAfter = 0
    private var comingBack = false
    var hasFullScreen = true
    /// How many polls it takes to go into full screen, and how many requests for it are lost.
    var goesFullAfter = 0
    var ignoresEntering = 0
    private var entering = false
    private(set) var log: [String] = []
    private(set) var waited = 0.0
    private var leaving = false
    private var pollsSinceLeaving = 0
    private var before: CGRect?

    init(_ frame: CGRect, area: CGRect) {
        self.frame = frame
        self.area = area
    }

    func state() async -> WindowArranger.WindowState? {
        guard exists else { return nil }
        var isFull = true
        switch fullScreen {
        case .no: isFull = false
        case .never: break
        case .leavesAfter(let polls):
            if leaving { pollsSinceLeaving += 1 }
            if pollsSinceLeaving > polls { isFull = false }
        }
        if let coming = comingSize {
            comingSize = coming.looks > 1 ? (coming.size, coming.looks - 1) : nil
            if comingSize == nil { frame.size = coming.size }
        }
        if comingBack { if comesBackAfter > 0 { comesBackAfter -= 1 } else { minimized = false } }
        if entering { goesFullAfter -= 1 }
        let hasOwnSpace = entering && goesFullAfter < 0
        return .init(frame: frame, isFullScreen: isFull || hasOwnSpace, isMinimized: minimized, hasOwnSpace: hasOwnSpace, isInSplitView: isInSplitView && isFull)
    }

    func enterFullScreen() async -> Bool {
        log.append("enter")
        guard hasFullScreen else { return false }
        if ignoresEntering > 0 { ignoresEntering -= 1 } else { entering = true }
        return true
    }

    func bringBack() async {
        log.append("bring back")
        comingBack = true
    }

    func leaveFullScreen() async -> Bool {
        log.append("leave")
        if ignoresLeaving > 0 { ignoresLeaving -= 1 } else { leaving = true }
        return true
    }

    func visibleArea() async -> CGRect { area }

    func place(_ wanted: CGRect) async {
        log.append("place")
        guard obeys, !minimized else { return }
        let was = frame
        let width = min(largest.width, max(smallest.width, (wanted.width / step.width).rounded(.down) * step.width))
        let height = min(largest.height, max(smallest.height, (wanted.height / step.height).rounded(.down) * step.height))
        let size = CGSize(width: width, height: height)
        if takesSizeAfter > 0, frame.size != size {
            frame.origin = wanted.origin
            if comingSize?.size != size { comingSize = (size, takesSizeAfter) }
        } else {
            frame = CGRect(origin: wanted.origin, size: size)
        }
        if putsBack > 0 { putsBack -= 1; before = was }
    }

    func tileWithSystem(_ layout: WindowArranger.Layout) async {
        log.append("system")
        if let system { frame = system(layout.frame(in: area)) }
    }

    func isInterrupted() -> Bool { waited >= stopsAfter }

    func pause(seconds: Double) async {
        waited += seconds
        if let was = before { frame = was; before = nil }
    }
}
