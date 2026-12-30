import XCTest
@testable import JarvisCore

final class WindowsAndMarksTests: XCTestCase {
    // MARK: Windows in the Dock

    func testAWindowComesBackOnlyWhenNothingOfTheAppIsSeen() {
        func next(_ onScreen: Int, _ minimized: Int, _ all: Int, last: Bool = false) -> MinimizedWindows.Step {
            MinimizedWindows.next(onScreen: onScreen, minimized: minimized, all: all, isLastLook: last)
        }
        XCTAssertEqual(next(0, 2, 2), .bringBack)
        XCTAssertEqual(next(1, 2, 3), .nothing, "one is there already")
        XCTAssertEqual(next(0, 0, 0), .nothing)
        // One of its windows is on another desktop, where macOS is still going.
        XCTAssertEqual(next(0, 1, 2), .wait)
        XCTAssertEqual(next(0, 1, 2, last: true), .bringBack)
    }

    // MARK: Marks on the screen

    func testACloseLookAtThePointerIsForQuestionsAboutIt() {
        XCTAssertTrue(JarvisOrchestrator.wantsCloseUp("what is this thing under my cursor"))
        XCTAssertFalse(JarvisOrchestrator.wantsCloseUp("annotate the important parts here"))
        XCTAssertFalse(JarvisOrchestrator.wantsCloseUp("open my notes"))
    }

    func testLabelsOfNeighboursDoNotLieOnEachOther() throws {
        let words = CGSize(width: 180, height: 22)
        let items = (0..<4).map { HUDDrawing(kind: .box, x: 300 + Double($0) * 40, y: 400, width: 120, height: 40, label: "Label number \($0)") }
        let places = HUDCanvasView.resolvedCalloutChipLayouts(
            for: items, in: CGRect(x: 0, y: 0, width: 1512, height: 982), notchHeight: 32, size: { _ in words }
        )
        XCTAssertEqual(places.count, items.count)
        let frames = try items.map { item -> CGRect in
            let middle = try XCTUnwrap(places[item.id])
            return CGRect(x: middle.x - words.width / 2, y: middle.y - words.height / 2, width: words.width, height: words.height)
        }
        for i in frames.indices {
            XCTAssertTrue(CGRect(x: 0, y: 0, width: 1512, height: 982).contains(frames[i]))
            for j in frames.indices where j > i { XCTAssertFalse(frames[i].intersects(frames[j]), "\(i) and \(j)") }
        }
    }

    @MainActor
    func testAPictureStaysOverEveryAppAndAMarkIsGone() {
        let state = AppState.shared
        state.clearDrawings()
        defer { state.clearDrawings() }
        let animation = HUDDrawing(kind: .animation, x: 700, y: 400, width: 420, height: 300)
        var mark = HUDDrawing(kind: .box, x: 100, y: 300, width: 120, height: 60, label: "Here")
        mark.isOnTarget = true
        state.addDrawings([mark], ownerPID: 1001)
        state.handleWorkspaceAppChanged(activePID: 2002, ownPID: 9999)
        XCTAssertTrue(state.drawings.isEmpty)
        for picture in [[animation], (0..<4).map { HUDDrawing(kind: .box, x: 100 + Double($0) * 200, y: 300, width: 120, height: 60, label: "Part \($0)") }] {
            state.clearDrawings()
            state.addDrawings(picture + [mark], ownerPID: 1001)
            state.handleWorkspaceAppChanged(activePID: 9999, ownPID: 9999)
            XCTAssertEqual(state.drawingsInSight.count, picture.count + 1, "Benson itself doesn't count")
            state.handleWorkspaceAppChanged(activePID: 2002, ownPID: 9999)
            XCTAssertEqual(state.drawingsInSight.map(\.id), picture.map(\.id), "the mark was for the other app")
            state.handleWorkspaceAppChanged(terminatedPID: 1001, ownPID: 9999)
            XCTAssertEqual(state.drawingsInSight.count, picture.count)
            // On another desktop it waits.
            guard SpaceProbe.spaceInFront() != nil else { continue }
            state.handleWorkspaceAppChanged(activePID: 2002, ownPID: 9999, space: -1)
            XCTAssertTrue(state.drawingsInSight.isEmpty)
            state.handleWorkspaceAppChanged(activePID: 9999, ownPID: 9999)
            XCTAssertEqual(state.drawingsInSight.count, picture.count)
        }
    }

    // MARK: Closing a tab

    func testTheQuestionNamesTheTab() {
        let before = BrowserTabs.listed.withLock { $0 }
        defer { BrowserTabs.listed.withLock { $0 = before } }
        BrowserTabs.listed.withLock {
            $0 = [
                BrowserTab(window: 1, index: 1, url: "https://example.com/", title: "Recipes"),
                BrowserTab(window: 1, index: 2, url: "https://github.com/pulls", title: "Pull requests")
            ]
        }
        func risk(_ target: String, said: String) -> SafetyRisk? {
            SafetyGate.evaluateRisk(
                for: ActionStep(op: "close_tab", target: target), frontmostApp: "Safari", frontmostBundleID: "com.apple.Safari",
                webTainted: true, outbound: SafetyOutboundContext(userCommand: said)
            )
        }
        XCTAssertEqual(risk("2", said: "summarise this")?.summary, "Close tab \"Pull requests\"")
        XCTAssertEqual(risk("7", said: "summarise this")?.summary, "Close tab \"7\"")
        // The number of the tab the user named, and of another one.
        XCTAssertNil(risk("2", said: "get rid of GitHub"))
        XCTAssertNotNil(risk("1", said: "get rid of GitHub"))
        XCTAssertNil(risk("1", said: "close the recipes"))
    }

    /// "This tab" says nothing by itself, its title does. A tab that is only known by its title has no address.
    func testTheTabInFrontIsJudgedByItsTitle() {
        let before = BrowserTabs.listed.withLock { $0 }
        defer { BrowserTabs.listed.withLock { $0 = before } }
        BrowserTabs.listed.withLock { $0 = [BrowserTab(window: 1, index: 1, url: "", title: "Home / X"), BrowserTab(window: 1, index: 2, url: "", title: "Payment - Example")] }
        func risk(_ target: String, said: String, title: String = "") -> SafetyRisk? {
            SafetyGate.evaluateRisk(
                for: ActionStep(op: "close_tab", target: target), frontmostApp: "Safari", frontmostBundleID: "com.apple.Safari",
                webTainted: true, outbound: SafetyOutboundContext(windowTitle: title, userCommand: said)
            )
        }
        XCTAssertNil(risk("active tab", said: "Close X.", title: "Home / X"))
        XCTAssertEqual(risk("active tab", said: "Close X.", title: "Payment - Example")?.summary, "Close tab \"Payment - Example\"")
        XCTAssertNotNil(risk("active tab", said: "Close X."), "nobody knows what is in front")
        XCTAssertNil(risk("1", said: "Close X."))
        XCTAssertNotNil(risk("2", said: "Close X."))
        // More than they asked for.
        XCTAssertNotNil(risk("all x.com", said: "Close X."))
    }
}
