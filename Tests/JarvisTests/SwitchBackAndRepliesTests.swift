import CoreGraphics
import XCTest
@testable import JarvisCore

/// "Switch back", where replies go, and the bar after "sleep".
final class SwitchBackAndRepliesTests: XCTestCase {

    // MARK: Switch back

    func testTheWordsForTheAppBefore() {
        for said in ["Switch back.", "switch back", "Switchback.", "okay, switchback please", "Benson, switch back please", "okay now switch back again", "can you switch back for me",
                     "jump back", "go back to the last app", "switch to the previous app", "take me back to the other app", "Get back to my previous application"] {
            XCTAssertTrue(SwitchBackCommand.matches(said), said)
        }
        for said in ["go back", "switch back to Slack", "switchback to Slack", "show me the switchback", "switch back to my desktop", "switch back to the last tab", "switch to dark mode", "switch",
                     "back", "open the last app I downloaded", "the last app", "switch back and close this", "switch the last app off", "don't switch back"] {
            XCTAssertFalse(SwitchBackCommand.matches(said), said)
        }
    }

    func testTheOrderFollowsWhatCameToFront() {
        var order = AppOrder()
        XCTAssertNil(order.beforeFront)
        order.cameToFront(1)
        XCTAssertNil(order.beforeFront, "Nothing came before the first app")
        order.cameToFront(2)
        order.cameToFront(2)
        XCTAssertEqual(order.beforeFront, 1)
        order.cameToFront(1)
        XCTAssertEqual(order.beforeFront, 2, "Back and forth between two apps")
        order.cameToFront(3)
        order.quit(1)
        XCTAssertEqual(order.beforeFront, 2, "A closed app is not gone back to")
    }

    func testAPageOpenedInTheSameBrowserLeavesItToTheModel() {
        var order = AppOrder()
        order.cameToFront(1)
        order.cameToFront(2)
        order.openedPage(inFront: 1)
        XCTAssertFalse(order.openedPageInFrontApp, "Not the app in front")
        order.openedPage(inFront: 2)
        XCTAssertTrue(order.openedPageInFrontApp)
        order.cameToFront(1)
        XCTAssertFalse(order.openedPageInFrontApp, "Another app since then")
    }

    // MARK: Where replies go

    private let screen = CGSize(width: 1512, height: 982)
    private let card = CGSize(width: 264, height: 120)
    private let home = CGPoint(x: 756, y: 149)

    private func place(_ line: CGRect?) -> CGPoint {
        HUDCanvasView.unanchoredReplyCenter(
            typingLineLocal: line, cardSize: card, screenSize: screen, notchHeight: 32, desiredTop: 89, preferredCenter: home
        )
    }

    private func cardRect(_ center: CGPoint) -> CGRect {
        CGRect(x: center.x - card.width / 2, y: center.y - card.height / 2, width: card.width, height: card.height)
    }

    func testRepliesStayUnderTheBar() {
        XCTAssertEqual(place(nil), home)
        XCTAssertEqual(place(CGRect(x: 760, y: 700, width: 740, height: 16)), home, "A terminal's line lower down")
        XCTAssertEqual(place(CGRect(x: 40, y: 120, width: 300, height: 24)), home, "A field to the side")
        XCTAssertEqual(place(CGRect(x: 756, y: 230, width: 740, height: 16)), home, "Just under the card")
    }

    func testAReplyMovesOnlyAsFarAsItHasTo() {
        // A terminal on the right half with its prompt at the top: a little to the left, at the same height.
        let prompt = CGRect(x: 760, y: 110, width: 740, height: 16)
        let beside = place(prompt)
        XCTAssertEqual(beside.y, home.y)
        XCTAssertLessThan(beside.x, home.x)
        XCTAssertEqual(cardRect(beside).maxX, prompt.minX - 10, accuracy: 0.5)

        // An address bar across the window: below it.
        let address = CGRect(x: 200, y: 80, width: 1100, height: 34)
        let below = place(address)
        XCTAssertEqual(below.x, home.x)
        XCTAssertEqual(cardRect(below).minY, address.maxY + 10, accuracy: 0.5)

        // Every line, wherever it is: never covered, never off the screen.
        for y in stride(from: 40.0, through: 900, by: 20) {
            for (x, width) in [(0.0, 1512.0), (0, 750), (760, 750), (500, 500), (700, 90)] {
                let line = CGRect(x: x, y: y, width: width, height: 18)
                let rect = cardRect(place(line))
                XCTAssertFalse(rect.intersects(line), "\(line)")
                XCTAssertTrue(CGRect(origin: .zero, size: screen).contains(rect), "\(line)")
            }
        }
    }

    func testOnlyTheLineWithTheCursorCounts() {
        let terminal = CGRect(x: 756, y: 60, width: 756, height: 900)
        XCTAssertEqual(TypingLine.line(field: terminal, caret: CGRect(x: 800, y: 500, width: 1, height: 16)), CGRect(x: 756, y: 500, width: 756, height: 16))
        XCTAssertNil(TypingLine.line(field: terminal, caret: nil), "A big field without a readable cursor")
        XCTAssertNil(TypingLine.line(field: terminal, caret: CGRect(x: 800, y: -4000, width: 1, height: 16)), "A cursor scrolled out of sight")
        let field = CGRect(x: 100, y: 100, width: 400, height: 32)
        XCTAssertEqual(TypingLine.line(field: field, caret: nil), field)
        XCTAssertNil(TypingLine.line(field: .zero, caret: nil))
    }

    // MARK: Sleep

    @MainActor
    func testTheBarDoesNotComeBackAfterSleep() {
        _ = NSApplication.shared
        let state = AppState.shared
        let bar = StatusPillController.shared
        let saved = (state.isSessionAwake, state.phase, state.isWakeListeningEnabled, state.topBarPositions)
        let frame = CGRect(x: -9_000, y: 4_000, width: 1512, height: 982)
        bar.isRenderingSnapshot = true
        bar.snapshotScreenOverride = (TopBarScreen(key: "sleep-test", frame: frame, visibleFrame: CGRect(x: frame.minX, y: frame.minY + 81, width: 1512, height: 862)), 185)
        defer {
            (state.isSessionAwake, state.phase, state.isWakeListeningEnabled, state.topBarPositions) = saved
            bar.hide()
            bar.snapshotScreenOverride = nil
            bar.isRenderingSnapshot = false
        }
        state.topBarPositions = .standard
        state.isWakeListeningEnabled = true
        state.isSessionAwake = true
        bar.start(appState: state)
        bar.syncNow(appState: state)
        bar.syncNow(appState: state)
        XCTAssertEqual(bar.snapshotForm, .full, "Listening")

        state.isSessionAwake = false
        state.phase = .sleeping
        bar.hide()
        for _ in 0..<3 {
            bar.syncNow(appState: state)
            RunLoop.main.run(until: Date().addingTimeInterval(0.05))
            XCTAssertNotEqual(bar.snapshotForm, .full, "Asleep: straight to the resting bar")
        }
        // From here on it follows every test that comes after, on the real screen.
        XCTAssertEqual(bar.snapshotWindow?.alphaValue, 0, "nobody who runs the tests gets to see a second bar")
    }

    /// At rest it sits in the notch, where nobody would see that Benson has started.
    @MainActor
    func testTheBarShowsItselfForAMomentWhenBensonStarts() async throws {
        _ = NSApplication.shared
        let state = AppState.shared
        let bar = StatusPillController.shared
        let saved = (state.isSessionAwake, state.phase, state.isWakeListeningEnabled, state.topBarPositions)
        let frame = CGRect(x: -9_000, y: 4_000, width: 1512, height: 982)
        bar.isRenderingSnapshot = true
        bar.snapshotScreenOverride = (TopBarScreen(key: "greeting-test", frame: frame, visibleFrame: CGRect(x: frame.minX, y: frame.minY + 81, width: 1512, height: 868), safeAreaTop: 32), 185)
        defer {
            (state.isSessionAwake, state.phase, state.isWakeListeningEnabled, state.topBarPositions) = saved
            bar.hide()
            bar.snapshotScreenOverride = nil
            bar.isRenderingSnapshot = false
        }
        state.topBarPositions = .standard
        state.isWakeListeningEnabled = true
        state.isSessionAwake = false
        state.phase = .sleeping
        bar.hide()
        bar.start(appState: state)
        bar.syncNow(appState: state)
        XCTAssertEqual(bar.snapshotForm, .notch, "it rests in the notch")

        bar.greet(for: 0.5)
        try await until("it opens by itself") { bar.snapshotForm == .full }
        try await until("it goes back into the notch") { bar.snapshotForm == .notch }
        XCTAssertEqual(bar.snapshotWindow?.alphaValue, 0, "nobody who runs the tests gets to see a second bar")
    }

    @MainActor
    private func until(_ what: String, _ isDone: () -> Bool) async throws {
        for _ in 0..<400 {
            if isDone() { return }
            try await Task.sleep(for: .milliseconds(25))
        }
        XCTFail("never happened: \(what)")
    }

    // MARK: Telling and asking

    func testTellingWhatWasMeantIsNotAQuestion() {
        for said in ["What I mean is, like, when you click an empty spot the windows move out to the side", "what I want is the other folder",
                     "how I like it is with the sidebar on the left", "where we left off was the second chapter"] {
            XCTAssertEqual(QuickAnswerPolicy.classify(said), .task, said)
        }
        for asked in ["what am I supposed to say in an interview", "how do I get better at chess", "what you can do?", "why do we dream"] {
            XCTAssertEqual(QuickAnswerPolicy.classify(asked), .answer, asked)
        }
    }

    func testAskingWhatIsBeingDoneReachesBensonWhileItWorks() {
        for said in ["What did you just do?", "what are you doing", "wait, why are you doing that", "okay what have you done", "Why did you do that"] {
            XCTAssertTrue(OpenMicAddressee.allowsSteering(said), said)
        }
        for said in ["how are you doing", "did you do the dishes", "what did you think of the film", "what do they do there", "she knows what you do"] {
            XCTAssertFalse(OpenMicAddressee.allowsSteering(said), said)
        }
    }

    func testGoingBackToAnAppByItsName() {
        for said in ["Go back to my terminal.", "switch back to Terminal", "back to the terminal", "go back to the terminal app"] {
            XCTAssertTrue(SwitchBackCommand.goesBack(to: "Terminal", in: said), said)
        }
        XCTAssertTrue(SwitchBackCommand.goesBack(to: "Visual Studio Code", in: "go back to Visual Studio Code"))
        // Another place, a part of a name, more than one step, and going forward.
        for said in ["go back to the first one", "go back to my terminal and scroll up", "go back", "go back to terminal settings", "go to terminal"] {
            XCTAssertFalse(SwitchBackCommand.goesBack(to: "Terminal", in: said), said)
        }
        XCTAssertFalse(SwitchBackCommand.goesBack(to: "Visual Studio Code", in: "go back to the code"))
    }
}
