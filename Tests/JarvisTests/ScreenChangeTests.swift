import XCTest
@testable import JarvisCore

/// What moves by itself (rule 1.7), what came and went (4.1), and which changes make a request pointless (7). The same
/// examples as in `ScreenWatchTests.cs`.
final class ScreenChangeTests: XCTestCase {
    static func item(_ title: String, _ role: String = "Button", value: String = "", x: Int = 10, y: Int = 10, w: Int = 100, h: Int = 20, expanded: Bool? = nil, control: Bool = true) -> ScreenDigest.Item {
        ScreenDigest.Item(role: role, title: title, value: value, isExpanded: expanded, x: x, y: y, w: w, h: h, isControl: control)
    }

    static func text(_ title: String, x: Int = 10, y: Int = 10, w: Int = 100) -> ScreenDigest.Item { item(title, "StaticText", x: x, y: y, w: w, control: false) }

    static func screen(_ items: [ScreenDigest.Item], app: pid_t = 7, popups: [OpenPopup] = [], partial: Bool = false) -> ScreenDigest {
        var id = 0
        func node(_ item: ScreenDigest.Item) -> AXNodeSnapshot {
            id += 1
            return AXNodeSnapshot(
                id: item.isControl ? id : -id, role: item.role, title: item.title, value: item.value.isEmpty ? nil : item.value,
                x: item.x, y: item.y, w: item.w, h: item.h, isFocused: item.isFocused, isEnabled: item.isEnabled, isSelected: item.isSelected, isExpanded: item.isExpanded
            )
        }
        let controls = items.filter(\.isControl).map(node), popupIDs = zip(controls, items.filter(\.isControl)).filter { $1.inPopup }.map(\.0.id)
        return ScreenDigest(DesktopContextSnapshot(
            appName: "App", bundleID: "x", pid: app, windowTitle: "Window", windowFrame: .zero, screenSize: .zero, elements: controls,
            secureFieldRects: [], elapsedMs: 1, staticAnchors: items.filter { !$0.isControl }.map(node), popupIDs: Set(popupIDs), popups: popups, isPartial: partial
        ))
    }

    private func item(_ title: String, _ role: String = "Button", value: String = "", x: Int = 10, y: Int = 10, w: Int = 100, expanded: Bool? = nil) -> ScreenDigest.Item {
        Self.item(title, role, value: value, x: x, y: y, w: w, expanded: expanded)
    }
    private func text(_ title: String, x: Int = 10, y: Int = 10, w: Int = 100) -> ScreenDigest.Item { Self.text(title, x: x, y: y, w: w) }
    private func screen(_ items: [ScreenDigest.Item], app: pid_t = 7, popups: [OpenPopup] = [], partial: Bool = false) -> ScreenDigest {
        Self.screen(items, app: app, popups: popups, partial: partial)
    }

    // MARK: By itself

    func testACounterThatGetsWiderIsStillThatCounter() {
        var moving = OwnMovement()
        let nine = screen([text("9 seconds", w: 60)]), ten = screen([text("10 seconds", x: 8, y: 11, w: 68)]), eleven = screen([text("11 seconds", x: 8, y: 11, w: 68)])
        moving.note(before: nine, now: ten)
        XCTAssertFalse(moving.movesByItself(text("11 seconds", w: 68)), "once is a change like any other")
        moving.note(before: ten, now: eleven)
        XCTAssertTrue(moving.movesByItself(text("12 seconds", x: 6, y: 9, w: 70)))
        XCTAssertFalse(moving.movesByItself(text("Saved", y: 40)), "another line")
        XCTAssertFalse(moving.movesByItself(text("Saved", x: 60)), "beside it")
        XCTAssertFalse(moving.movesByItself(item("Stop")), "something of another kind")
        moving.note(before: eleven, now: screen([text("Saved")], app: 8))
        XCTAssertFalse(moving.movesByItself(text("12 seconds")), "another app")
    }

    func testScrollingIsNoMovementOfItsOwn() {
        var moving = OwnMovement()
        for step in 0..<4 { moving.note(before: screen([item("One", y: 10 + step * 2)]), now: screen([item("One", y: 12 + step * 2)])) }
        XCTAssertFalse(moving.movesByItself(item("One", y: 18)))
    }

    // MARK: Came and went

    func testWhatCameAndWentIsToldByName() {
        let before = screen([item("Back"), item("Sound", "CheckBox", value: "off", y: 40), text("Two songs", y: 70), item("Old", y: 100)])
        let now = screen([item("Back", y: 12), item("Sound", "CheckBox", value: "on", y: 44), text("Three songs", y: 74), item("New", y: 200), item("Newer", y: 104), item("New", y: 300)])
        let change = ScreenChange.between(before, now)
        XCTAssertEqual(change.appeared.map(\.title), ["Newer", "New"], "from top to bottom, each once")
        XCTAssertEqual(change.gone.map(\.title), ["Old"])
        XCTAssertEqual(change.newText, ["Three songs"])
        XCTAssertEqual(change.goneText, ["Two songs"])
        XCTAssertEqual(change.updated.map(\.title), ["Sound"])
        XCTAssertTrue(ScreenChange.between(before, before).isEmpty)
        var moving = OwnMovement()
        for n in 1..<3 { moving.note(before: screen([text("\(n) songs", y: 70)]), now: screen([text("\(n + 1) songs", y: 70)])) }
        XCTAssertEqual(ScreenChange.between(before, now, ignoring: moving).newText, [])
    }

    /// Safari says it of everything in a page, and then it means nothing.
    func testClosedCountsOnlyWhereItMeansSomething() {
        func node(_ id: Int, _ role: String, _ isExpanded: Bool?) -> AXNodeSnapshot {
            AXNodeSnapshot(id: id, role: role, title: "\(id)", value: nil, x: 0, y: id * 30, w: 50, h: 20, isExpanded: isExpanded)
        }
        func states(_ nodes: [AXNodeSnapshot]) -> [Bool?] {
            var nodes = nodes
            TargetResolver.leaveOutEmptyStates(&nodes, inPage: [1, 2, 3, 4])
            return nodes.map(\.isExpanded)
        }
        let around = node(9, "MenuButton", nil), tree = node(8, "Row", false)
        XCTAssertEqual(states([around, tree, node(1, "CheckBox", false), node(2, "Button", true), node(3, "ComboBox", false), node(4, "StaticText", false)]), [nil, false, nil, true, false, nil])
        XCTAssertEqual(states([around, node(1, "Button", false), node(2, "Button", nil)]), [nil, false, nil], "a page that says it only of some means it")
    }

    private func closes(_ before: ScreenDigest, _ now: ScreenDigest) -> Bool { ScreenChange.onlyClosed(before: before, now: now) }

    func testWhatOnlyClosedIsHalfAnAnswer() {
        let menu = screen([item("File", "MenuButton", expanded: true), item("Back"), item("Print", "MenuItem", y: 60)]), closed = screen([item("File", "MenuButton", expanded: false), item("Back")])
        XCTAssertTrue(closes(menu, closed))
        XCTAssertFalse(closes(closed, menu))
        XCTAssertFalse(closes(menu, screen([item("File", "MenuButton", expanded: false), item("Back"), item("Print now", y: 200)])))
        // What says that it is closed was not open before, so a tick or another choice there is the answer.
        XCTAssertFalse(closes(screen([item("Mon", "CheckBox", value: "off", expanded: false)]), screen([item("Mon", "CheckBox", value: "on", expanded: false)])))
        XCTAssertFalse(closes(screen([item("Size", "PopUpButton", value: "S", expanded: false)]), screen([item("Size", "PopUpButton", value: "M", expanded: false)])))
        XCTAssertFalse(closes(menu, screen([item("File", "MenuButton", value: "Print"), item("Back")])), "the button says something else")
        XCTAssertFalse(closes(menu, menu))
        let rows = (1...7).map { item("Row \($0)", y: 60 + $0 * 30) }
        XCTAssertFalse(closes(screen(rows), screen(Array(rows.prefix(3)))), "others of the list stayed: it is shorter now")
        XCTAssertTrue(closes(screen(rows + [item("Back", w: 60)]), screen([item("Back", w: 60)])), "the whole list is gone, so something may still come there")
    }

    // MARK: Outdated

    private func isOutdated(_ seen: [ScreenDigest.Item], _ now: [ScreenDigest.Item], sinceInputMs: Int = 1_000) -> Bool {
        ScreenChange.makesOutdated(seen: screen(seen), now: screen(now), ignoring: OwnMovement(), sinceInputMs: sinceInputMs)
    }

    func testWhatMakesARequestPointless() {
        let seen = [item("Back"), item("Mail", y: 40), text("Two letters", y: 70)]
        XCTAssertTrue(isOutdated(seen, seen + [item("Reply", y: 100)]))
        XCTAssertTrue(isOutdated(seen, [seen[0], seen[2]]))
        XCTAssertTrue(isOutdated(seen, seen + [text("From Ana", y: 100), text("See you at six", y: 130)]), "a page that fills up")
        XCTAssertFalse(isOutdated(seen, seen + [text("Sent", y: 100)]), "one message")
        XCTAssertFalse(isOutdated(seen, [seen[0], seen[1], text("Three letters", y: 70)]))
        XCTAssertFalse(isOutdated(seen, seen))
        let open = ScreenChange.makesOutdated(seen: screen(seen), now: screen(seen, popups: [OpenPopup(name: "", frame: .zero)]), ignoring: OwnMovement(), sinceInputMs: 0)
        XCTAssertTrue(open, "a dialog that holds nothing yet")
        XCTAssertTrue(ScreenChange.makesOutdated(seen: screen(seen), now: screen(seen, app: 8), ignoring: OwnMovement(), sinceInputMs: 0))
        XCTAssertFalse(ScreenChange.makesOutdated(seen: screen(seen), now: screen([], partial: true), ignoring: OwnMovement(), sinceInputMs: 0), "read in part, that says nothing")
    }

    /// The mark in the title of a terminal turns while a program works in it. Nothing else has happened.
    func testAnotherSignWithTheSameWordsIsNoNewScreen() {
        func terminal(_ sign: String, _ words: String = "Fix the bug") -> [ScreenDigest.Item] {
            [item("~/code — \(sign) \(words)", "RadioButton"), item("~/notes — \(sign) Notes", "RadioButton", x: 200), text("code — \(sign) \(words) — 80×24", y: 40)]
        }
        for (was, now) in [("◐", "◑"), ("⠂", "✳"), ("", "•"), ("|", "/")] {
            for ms in [500, 9_000] { XCTAssertFalse(isOutdated(terminal(was), terminal(now), sinceInputMs: ms), "\(was) \(now)") }
        }
        XCTAssertTrue(isOutdated(terminal("◐"), terminal("◑", "Write the tests")), "other words")
        XCTAssertFalse(ScreenChange.saysTheSame("+", "-"), "without words the sign is the name")
        XCTAssertFalse(ScreenChange.between(screen([item("☆ Star")]), screen([item("★ Star")])).isEmpty, "the model is still told of it")
        XCTAssertTrue(ScreenChange.saysTheSame("letter.txt", "• letter.txt"))
        XCTAssertFalse(ScreenChange.saysTheSame("Inbox (2)", "Inbox (3)"))
        XCTAssertFalse(ScreenChange.saysTheSame("", "•"))
    }

    /// The button for a new tab is there only while the pointer is over the tabs.
    func testAButtonThatComesBesideTheTabsIsNoNewScreen() {
        let seen = [item("Notes", "RadioButton/TabButton"), item("Code", "RadioButton/TabButton", x: 200), item("Run", y: 60)], plus = item("new tab", x: 400)
        XCTAssertFalse(isOutdated(seen, seen + [plus]))
        XCTAssertFalse(isOutdated(seen + [plus], seen))
        XCTAssertTrue(isOutdated(seen, seen + [item("Stop", x: 400, y: 60)]), "not beside the tabs")
        XCTAssertTrue(isOutdated(seen, seen + [plus, item("Stop", x: 400, y: 60)]), "more than that")
        XCTAssertTrue(isOutdated(seen, seen + [item("Logs", "RadioButton/TabButton", x: 400)]), "another tab")
        XCTAssertTrue(isOutdated([seen[2]], [seen[2], plus]), "no tabs there")
    }

    func testATabThatIsRenamedIsNoNewScreen() {
        let seen = [item("Weather", "RadioButton"), item("Back", y: 40), text("Sunny", y: 70)]
        XCTAssertFalse(isOutdated(seen, [item("Weather, 120 MB", "RadioButton"), seen[1], seen[2]]))
        XCTAssertTrue(isOutdated(seen, [item("Weather, 120 MB", "RadioButton"), seen[1], text("Rain", y: 70)]), "words changed as well")
        XCTAssertFalse(isOutdated(seen, [item("Weather, 120 MB", "RadioButton", w: 130), seen[1], text("Rain", y: 70)], sinceInputMs: 5_000), "nobody did anything: an advert")
        XCTAssertTrue(isOutdated(seen, [item("Weather, 120 MB", "RadioButton", y: 200), seen[1], seen[2]], sinceInputMs: 5_000), "elsewhere")
        let three = (0..<3).map { item("Advert \($0)", y: 100 + $0 * 40) }, others = (0..<3).map { item("Offer \($0)", y: 100 + $0 * 40) }
        XCTAssertTrue(isOutdated(three, others, sinceInputMs: 5_000), "three are too many")
    }
}
