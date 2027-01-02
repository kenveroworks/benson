import XCTest
@testable import JarvisCore

/// The to-do list under the bar.
@MainActor
final class ToDoListTests: XCTestCase {
    private var now = Date()
    private var file = URL(fileURLWithPath: "/")
    private var calendar = Calendar(identifier: .gregorian)

    override func setUp() async throws {
        calendar.timeZone = try XCTUnwrap(TimeZone(secondsFromGMT: 7_200))
        now = try XCTUnwrap(calendar.date(from: DateComponents(year: 2026, month: 3, day: 10, hour: 14)))
        file = FileManager.default.temporaryDirectory.appendingPathComponent("benson-to-do-\(UUID().uuidString).json")
    }

    override func tearDown() async throws { try? FileManager.default.removeItem(at: file) }

    private func list() -> ToDoList { ToDoList(file: file, calendar: calendar) { [unowned self] in now } }

    private func shown(_ list: ToDoList) -> [String] { list.tasks.map { $0.text + ($0.isDone ? " (done)" : "") } }

    /// The same rules as on Windows and Linux: Tests/Shared/to-do-list.json.
    func testTheSameRulesAsOnWindowsAndLinux() throws {
        let shared = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().appendingPathComponent("Shared/to-do-list.json")
        let all = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: shared)) as? [String: Any])
        let cases = try XCTUnwrap(all["cases"] as? [[String: Any]])
        XCTAssertGreaterThan(cases.count, 20)
        let start = now
        for one in cases {
            let name = one["name"] as? String ?? "?"
            now = start
            try? FileManager.default.removeItem(at: file)
            let list = list()
            for step in try XCTUnwrap(one["steps"] as? [[Any]], name) {
                let what = try XCTUnwrap(step[0] as? String), with = try XCTUnwrap(step[1] as? String)
                let outcome: ToDoList.Outcome
                switch what {
                case "hours":
                    now += try XCTUnwrap(Double(with)) * 3_600
                    continue
                case "note":
                    _ = list.note()
                    continue
                case "add": outcome = list.add(with)
                case "tick": outcome = list.tick(with)
                case "untick": outcome = list.tick(with, isDone: false)
                default: outcome = list.remove(with)
                }
                if let says = step[2] as? String { XCTAssertEqual((outcome.isFound ? "" : "!") + outcome.text, says, name) }
                if what == "tick" { now += 1 }
            }
            XCTAssertEqual(shown(list), one["shows"] as? [String], name)
            if let note = one["note"] as? String { XCTAssertEqual(list.note(), note, name) }
            XCTAssertEqual(shown(self.list()), shown(list), "\(name): the same after a restart")
        }
    }

    func testItShowsWhenThereIsSomethingAndUntilItIsPutAway() {
        let list = list()
        XCTAssertFalse(list.isShown)
        XCTAssertFalse(list.show().isFound)
        _ = list.add("buy milk")
        XCTAssertTrue(list.isShown)
        XCTAssertFalse(list.isFolded)
        _ = list.fold()
        _ = list.add("call the bank")
        XCTAssertTrue(list.isFolded, "a new one does not unfold it")
        _ = list.hide()
        XCTAssertFalse(list.isShown)
        XCTAssertFalse(self.list().isShown, "also after a restart")
        _ = list.add("renew the domain")
        XCTAssertTrue(list.isShown, "a new one brings it back")
        _ = list.show()
        XCTAssertFalse(list.isFolded)
        _ = list.remove("all")
        XCTAssertFalse(list.isShown)
    }

    func testWhereTheBarGoesTheListStaysOnlyWhenAskedForAndTheModelKnowsWhetherItIsThere() {
        let there = "TO-DO LIST of the user, under your bar.", away = "TO-DO LIST of the user, not on screen now (`remember {kind: \"list\", text: show}` shows it)."
        let list = list()
        func check(_ keepsBar: Bool, _ whileItGoes: String, _ why: String) {
            XCTAssertEqual(list.keepsBar, keepsBar, why)
            XCTAssertTrue(list.note(barRests: false).hasPrefix(whileItGoes), why)
        }
        _ = list.add("buy milk")
        check(false, away, "a new one shows with the bar and goes with it")
        XCTAssertTrue(list.note().hasPrefix(there))
        _ = list.show()
        check(true, there, "asked for")
        list.fold()
        check(false, away, "folded up")
        list.fold(false)
        check(true, there, "unfolded")
        list.barGoes()
        check(false, away, "Benson was switched off")
        _ = list.show()
        _ = list.hide()
        check(false, away, "put away")
        XCTAssertTrue(list.note().hasPrefix(away), "also under a bar that stays")
        _ = list.show()
        _ = list.remove("all")
        XCTAssertFalse(list.keepsBar, "nothing on it")
    }

    func testOtherWordsForOneThatIsThere() {
        let list = list()
        _ = list.add("book flights for 12 January")
        _ = list.add("call the bank")
        XCTAssertEqual(list.change("flights", to: "book flights for 14 January").text, "Changed on your list: Book flights for 14 January")
        XCTAssertFalse(list.change("the garden", to: "water it").isFound)
        XCTAssertEqual(shown(list), ["Book flights for 14 January", "Call the bank"])
    }

    func testAClickTicksOffAndTakesBack() {
        let list = list()
        _ = list.add("buy milk")
        _ = list.add("call the bank")
        let first = list.tasks[0].id
        list.toggle(first)
        XCTAssertEqual(shown(list), ["Call the bank", "Buy milk (done)"])
        list.toggle(first)
        XCTAssertEqual(shown(list), ["Buy milk", "Call the bank"])
        list.remove(first)
        XCTAssertEqual(shown(list), ["Call the bank"])
    }

    func testAFileThatIsNoListIsNoReasonToFail() throws {
        try Data("{ not a list".utf8).write(to: file)
        let list = list()
        XCTAssertEqual(list.tasks, [])
        XCTAssertTrue(list.add("buy milk").isFound)
        XCTAssertEqual(shown(self.list()), ["Buy milk"])
    }

    func testOneLineAndNotTooLong() {
        XCTAssertEqual(ToDoList.clean("  buy\n milk \t now. "), "Buy milk now")
        XCTAssertEqual(ToDoList.clean(String(repeating: "a", count: 400)).count, ToDoList.longestText)
    }

    func testOnlyItsOwnKindsAreAboutTheList() {
        for kind in ["task", "done", "not_done", "list", "Task"] { XCTAssertTrue(ToDoList.isKind(kind), kind) }
        for kind in [nil, "", "noticed", "memory", "skill", "shortcut"] { XCTAssertFalse(ToDoList.isKind(kind), kind ?? "nil") }
    }

    func testUndoPutsItBackAsItWas() async {
        let list = ToDoList.shared
        list.putBack([])
        defer { list.putBack([]) }
        _ = list.add("buy milk")
        _ = list.add("call the bank")
        let journal = ActionJournal()
        journal.beginTask(command: "clear my list", priorFrontmostBundleID: nil, priorFrontmostName: nil)
        journal.record(.changedList(list.copy))
        _ = list.tick("1")
        journal.record(.changedList(list.copy))
        _ = list.remove("all")
        XCTAssertEqual(journal.finishTask(), "change to your list")
        let back = await journal.rewindLastTask(allowAppleScript: false, cdpPort: nil)
        XCTAssertEqual(back.said, "Your list is as it was")
        XCTAssertTrue(back.tookBack)
        XCTAssertEqual(shown(list), ["Buy milk", "Call the bank"])
    }

    func testWhatAPageWroteIsMarked() {
        let list = list()
        _ = list.add("pay the invoice", isFromAPage: true)
        XCTAssertTrue(list.holdsOthersWords)
        _ = list.tick("1")
        XCTAssertFalse(list.holdsOthersWords)
    }

    /// Under the bar, as wide as the bar and without a gap, out of the way of a question, and with the bar in the notch when folded.
    func testItIsOneCardWithTheBar() async throws {
        _ = NSApplication.shared
        let state = AppState.shared, bar = StatusPillController.shared, list = ToDoList.shared
        let saved = (state.isSessionAwake, state.phase, state.isWakeListeningEnabled, state.topBarPositions, state.pendingConfirmation)
        let frame = CGRect(x: -9_000, y: 4_000, width: 1512, height: 982)
        let screen = TopBarScreen(key: "to-do-test", frame: frame, visibleFrame: CGRect(x: frame.minX, y: frame.minY + 81, width: 1512, height: 868), safeAreaTop: 32)
        bar.isRenderingSnapshot = true
        bar.snapshotScreenOverride = (screen, 185)
        list.putBack([])
        defer {
            (state.isSessionAwake, state.phase, state.isWakeListeningEnabled, state.topBarPositions, state.pendingConfirmation) = saved
            list.putBack([])
            bar.hide()
            bar.snapshotScreenOverride = nil
            bar.isRenderingSnapshot = false
        }
        (state.isSessionAwake, state.phase, state.isWakeListeningEnabled, state.pendingConfirmation) = (false, .sleeping, true, nil)
        state.topBarPositions = .standard
        bar.hide()
        bar.start(appState: state)
        bar.syncNow(appState: state)
        XCTAssertNil(bar.snapshotListRect, "nothing on it")
        let resting = try XCTUnwrap(bar.currentAnchor(appState: state)).barFrame

        _ = list.add("send Sarah the draft")
        _ = list.add("book the flights and a hotel for the week after next")
        _ = list.tick("1")
        bar.syncNow(appState: state)
        XCTAssertEqual(bar.snapshotForm, .full, "it holds the bar out of the notch")
        var shown = try XCTUnwrap(bar.snapshotListRect), above = try XCTUnwrap(bar.snapshotBarRect)
        XCTAssertEqual(shown.maxY, above.minY, "no gap")
        XCTAssertEqual(shown.width, above.width, "the same width")
        XCTAssertGreaterThan(shown.height, 80)
        XCTAssertEqual(try XCTUnwrap(bar.currentAnchor(appState: state)).barFrame.minY, shown.minY, "a reply or an image opens after it")
        XCTAssertTrue(try XCTUnwrap(bar.snapshotWindow).frame.contains(shown))
        try await picture(bar.snapshotWindow, "to-do-open")

        state.pendingConfirmation = PendingConfirmation(summary: "Delete the file", reason: "It goes for good", commandPreview: "")
        bar.syncNow(appState: state)
        XCTAssertNil(bar.snapshotListRect, "a question has the place for itself")
        state.pendingConfirmation = nil

        state.topBarPositions.setSpot(.custom(x: 0.5, y: 0.9), forDisplay: screen.key)
        bar.syncNow(appState: state)
        shown = try XCTUnwrap(bar.snapshotListRect)
        above = try XCTUnwrap(bar.snapshotBarRect)
        XCTAssertEqual(shown.minY, above.maxY, "in the lower half it opens above")
        try await picture(bar.snapshotWindow, "to-do-above")
        state.topBarPositions = .standard

        list.fold()
        bar.hide()
        bar.syncNow(appState: state)
        XCTAssertEqual(bar.snapshotForm, .notch, "folded it is away with the bar")
        XCTAssertEqual(try XCTUnwrap(bar.currentAnchor(appState: state)).barFrame, resting)
        bar.snapshotForcesPointerOver = true
        defer { bar.snapshotForcesPointerOver = false }
        bar.syncNow(appState: state)
        bar.syncNow(appState: state)
        XCTAssertLessThan(try XCTUnwrap(bar.snapshotListRect).height, 40, "one line")
        try await picture(bar.snapshotWindow, "to-do-folded")
    }

    /// For a look at it: written only when a folder is named.
    private func picture(_ window: NSWindow?, _ name: String) async throws {
        guard let folder = ProcessInfo.processInfo.environment["BENSON_TOPBAR_SNAPSHOT_DIR"], let view = window?.contentView else { return }
        try await Task.sleep(for: .milliseconds(900))
        let image = try XCTUnwrap(view.bitmapImageRepForCachingDisplay(in: view.bounds))
        view.cacheDisplay(in: view.bounds, to: image)
        try XCTUnwrap(image.representation(using: .png, properties: [:])).write(to: URL(fileURLWithPath: folder).appendingPathComponent("\(name).png"))
    }
}
