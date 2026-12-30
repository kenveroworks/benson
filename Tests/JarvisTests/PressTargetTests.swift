import CoreGraphics
import Foundation
import XCTest
@testable import JarvisCore

/// Which control a press is for, where it is, and which app is under the point.
final class PressTargetTests: XCTestCase {

    private func node(
        _ id: Int, _ title: String, role: String = "Button", x: Int = 10, y: Int = 10, w: Int = 80, h: Int = 28,
        enabled: Bool? = nil, context: String? = nil
    ) -> AXNodeSnapshot {
        AXNodeSnapshot(id: id, role: role, title: title, value: nil, x: x, y: y, w: w, h: h, isEnabled: enabled, context: context)
    }

    private func pressed(_ pick: TargetResolver.Pick) -> Int? {
        if case .one(let match, _) = pick { return match.node.id }
        return nil
    }

    private func pick(
        _ label: String, near: String? = nil, in visible: [AXNodeSnapshot], further: [AXNodeSnapshot] = [], anchors: [AXNodeSnapshot] = [], orLonger: Bool = true
    ) -> TargetResolver.Pick {
        TargetResolver.pick(label: label, near: near, in: visible, further: further, anchors: anchors, orLonger: orLonger)
    }

    // MARK: - Names (rule 2.5; the names themselves are in NameMatchingTests)

    func testOnlyTheNameThatWasAskedForIsPressed() {
        let pairs = [
            ("Don't save", "Save"), ("Save", "Don't save"), ("Cancel order", "Order"), ("Order", "Cancel order"), ("Copy link", "Copy"),
            ("Follow", "Unfollow"), ("Order 1001", "Order 1002"), ("Choice 1", "Choice 19"), ("Nicht speichern", "Speichern"),
            ("Close", "Cancel"), ("Settings", "Preferences"), ("Submt", "Submit"), ("the Save button", "Save")
        ]
        for (asked, there) in pairs {
            guard case .none = pick(asked, in: [node(1, there), node(2, "Help", y: 60)]) else { XCTFail("\(asked) pressed \(there)"); continue }
        }
    }

    func testALongerNameNeedsAScreenThatWasJustSeen() {
        let list = [node(1, "Send message")]
        XCTAssertEqual(pressed(pick("Send", in: list)), 1)
        XCTAssertNil(pressed(pick("Send", in: list, orLonger: false)))
        // Two that begin with it are a choice, and the model gets their names.
        guard case .several(let two) = pick("Allow", in: [node(1, "Allow once"), node(2, "Allow always", x: 200)]) else { return XCTFail("no choice") }
        XCTAssertEqual(two.map(\.title), ["Allow once", "Allow always"])
    }

    func testTheExactNameGoesFirstWhereverItIs() {
        let list = [node(1, "Save as\u{2026}"), node(2, "Save", x: 100), node(3, "Don\u{2019}t Save", x: 200)]
        XCTAssertEqual(pressed(pick("Save", in: list)), 2)
        XCTAssertEqual(pressed(pick("Don't save", in: list)), 3)
        // Further down with that very name, before a longer one that shows.
        guard case .one(let match, true) = pick("Submit", in: [node(1, "Submit later")], further: [node(2, "Submit", y: 900)]) else { return XCTFail("not the one further down") }
        XCTAssertEqual(match.node.id, 2)
    }

    /// "Oslo, Norway" was typed into "Add a city", and the app suggests "Oslo, Norway" under it. The field was pressed.
    func testWordsOutsideAFieldGoBeforeWhatTheFieldHolds() {
        func holding(_ title: String, _ value: String, role: String) -> AXNodeSnapshot { AXNodeSnapshot(id: 1, role: role, title: title, value: value, x: 10, y: 10, w: 200, h: 28) }
        let field = holding("Add a city", "Oslo, Norway", role: "TextField"), list = holding("Date", "Choose a date", role: "PopUpButton")
        XCTAssertNil(pressed(pick("Oslo, Norway", in: [field], anchors: [node(2, "Oslo, Norway", role: "StaticText", y: 60)])))
        // The app can tell the words in the field as a text of their own.
        XCTAssertEqual(pressed(pick("Oslo, Norway", in: [field], anchors: [node(2, "Oslo, Norway", role: "StaticText", x: 14, y: 12, h: 20)])), 1)
        XCTAssertEqual(pressed(pick("Oslo, Norway", in: [field])), 1)
        XCTAssertEqual(pressed(pick("Choose a date", in: [list], anchors: [node(2, "Choose a date", role: "StaticText", y: 60)])), 1)
    }

    func testAGreyedOutControlIsNotReplacedByAnother() {
        guard case .greyedOut(let grey) = pick("Save", in: [node(1, "Save", enabled: false), node(2, "Save as\u{2026}", x: 100)]) else { return XCTFail("not greyed out") }
        XCTAssertEqual(grey.id, 1)
        XCTAssertEqual(pressed(pick("Save", in: [node(1, "Save", enabled: false), node(2, "Save", y: 300)])), 2)
    }

    func testARefusalNamesWhatThereIsInstead() {
        let list = [node(1, "Don't Save"), node(2, "Cancel", x: 90), node(3, "Save changes?", role: "StaticText", y: 40)]
        XCTAssertEqual(TargetResolver.similarNames("Save", in: list), ["Don't Save"])
        let detail = PressTargetPolicy.notThereDetail(asked: "Save", similar: ["Don't Save"])
        XCTAssertTrue(PressTargetPolicy.isRefusal(detail) && detail.contains("Don't Save"), detail)
        XCTAssertTrue(PressTargetPolicy.isRefusal(PressTargetPolicy.greyedOutDetail("Button \"Save\"")))
    }

    // MARK: - Several with one name

    func testFourManageButtonsPressNothingAndAreNamed() {
        let rows = ["Netflix", "Spotify", "Dropbox", "Notion"]
        // The button stands at the far end of its row, as in the lists people keep of their subscriptions.
        let buttons = rows.indices.map { node($0 + 1, "Manage", x: 620, y: 100 + $0 * 44) }
        let labels = rows.enumerated().map { node(-($0.offset + 1), $0.element, role: "StaticText", x: 20, y: 100 + $0.offset * 44) }
            + [node(-9, "Your plans", role: "Heading", x: 20, y: 60, w: 1_160)]
        let pick = TargetResolver.pick(label: "Manage", in: buttons, anchors: labels, orLonger: true)
        guard case .several(let several) = pick else { return XCTFail("\(pick)") }
        XCTAssertEqual(several.map(\.id), [1, 2, 3, 4])
        let detail = TargetResolver.severalDetail(label: "Manage", controls: several, elements: buttons, anchors: labels)
        XCTAssertTrue(PressTargetPolicy.isRefusal(detail), detail)
        for row in rows { XCTAssertTrue(detail.contains(row), "\(row) missing in: \(detail)") }
        XCTAssertFalse(detail.contains("Your plans"), detail)
        // `near` settles it.
        XCTAssertEqual(pressed(TargetResolver.pick(label: "Manage", near: "Dropbox", in: buttons, anchors: labels, orLonger: true)), 3)
        // Text that is not there does not.
        XCTAssertNil(pressed(TargetResolver.pick(label: "Manage", near: "Zoom", in: buttons, anchors: labels, orLonger: true)))
    }

    func testAtMostSixAreNamed() {
        let detail = PressTargetPolicy.severalDetail(asked: "Edit", controls: (1...9).map { ("button \"Edit \($0)\"", nil) })
        XCTAssertTrue(detail.contains("Edit 6"))
        XCTAssertFalse(detail.contains("Edit 7"))
        XCTAssertTrue(detail.contains("and 3 more"))
    }

    func testOneControlListedTwiceIsNotTwo() {
        // A row and the link inside it.
        let list = [node(1, "Sound", role: "Row", x: 10, y: 100, w: 200, h: 30), node(2, "Sound", role: "Cell", x: 12, y: 102, w: 190, h: 26)]
        XCTAssertNotNil(pressed(TargetResolver.pick(label: "Sound", in: list, orLonger: true)))
    }

    func testLinksWithOneNameAndOneAddressAreOneChoice() {
        let list = [node(1, "Pricing", role: "Link", y: 10), node(2, "Pricing", role: "Link", y: 900)]
        XCTAssertNil(pressed(TargetResolver.pick(label: "Pricing", in: list, orLonger: true)))
        XCTAssertNotNil(pressed(TargetResolver.pick(label: "Pricing", in: list, orLonger: true, address: { _ in "https://example.com/pricing" })))
        XCTAssertNil(pressed(TargetResolver.pick(label: "Pricing", in: list, orLonger: true, address: { "https://example.com/\($0)" })))
    }

    // MARK: - Further down

    func testWhatTheOpenListLeavesOutIsToldWholeAndHasNoPlaceForAClick() {
        let entries = (1...250).map { number in
            var entry = AXNodeSnapshot(id: 100 + number, role: "MenuItem", title: "Zone \(number)", value: nil, x: 100, y: 0, w: 200, h: 600)
            entry.isOutOfView = true
            return entry
        }
        func told(_ further: [AXNodeSnapshot]) -> String {
            DesktopContextSnapshot(
                appName: "Clock", bundleID: "x", pid: 1, windowTitle: "Zones", windowFrame: CGRect(x: 0, y: 0, width: 800, height: 600), screenSize: CGSize(width: 800, height: 600),
                elements: [node(1, "Zone 251")], secureFieldRects: [], elapsedMs: 0, further: further
            ).compactPromptSummary()
        }
        let text = told(entries)
        XCTAssertTrue(text.contains("MORE IN THE OPEN LIST, by name only (250 entries; `press` chooses one, also when it is out of view): Zone 1, Zone 2,") && text.contains("Zone 250"), text)
        XCTAssertFalse(text.contains("Further down"), "nobody scrolls the page behind an open list")
        XCTAssertFalse(told([node(2, "Submit", y: 900)]).contains("OPEN LIST"))
        guard case .one(let match, true) = pick("Zone 200", in: [node(1, "Zone 251")], further: entries) else { return XCTFail("not found") }
        XCTAssertTrue(match.node.isOutOfView && match.node.with(frame: .zero).isOutOfView)
        let refused = PressTargetPolicy.furtherInListDetail("MenuItem \"Zone 200\"")
        XCTAssertTrue(PressTargetPolicy.isFinal(refused) && refused.contains("`press` with its name"), refused)
    }

    func testTheEntryUnderTheArrowOfALongListDoesNotShow() {
        let list = CGRect(x: 183, y: 6, width: 99, height: 330)
        XCTAssertTrue(PlacePolicy.isUnderArrow(CGRect(x: 183, y: 1, width: 99, height: 22), in: list), "only its lower part is in the list")
        XCTAssertTrue(PlacePolicy.isUnderArrow(CGRect(x: 183, y: 320, width: 99, height: 22), in: list))
        XCTAssertFalse(PlacePolicy.isUnderArrow(CGRect(x: 183, y: 23, width: 99, height: 22), in: list))
        XCTAssertFalse(PlacePolicy.isUnderArrow(CGRect(x: 183, y: 5, width: 99, height: 22), in: list), "a rounding")
    }

    func testAControlFurtherDownIsFoundAndMarked() {
        let pick = TargetResolver.pick(label: "Focus", in: [node(1, "Wi-Fi")], further: [node(2, "Focus", y: 900)], orLonger: true)
        guard case .one(let match, let needsScroll) = pick else { return XCTFail("\(pick)") }
        XCTAssertEqual(match.node.id, 2)
        XCTAssertTrue(needsScroll)
    }

    func testAVisibleControlGoesBeforeOneFurtherDown() {
        guard case .one(let near, false) = pick("Submit", in: [node(1, "Submit")], further: [node(2, "Submit", y: 900)]) else { return XCTFail("not the visible one") }
        XCTAssertEqual(near.node.id, 1)
    }

    // MARK: - Where a control is

    private let view = CGRect(x: 0, y: 100, width: 200, height: 600)

    func testPlaceInTheWindow() {
        XCTAssertEqual(PlacePolicy.place(of: CGRect(x: 10, y: 300, width: 180, height: 32), in: view), .visible)
        XCTAssertEqual(PlacePolicy.place(of: CGRect(x: 10, y: 722, width: 180, height: 32), in: view), .below)
        XCTAssertEqual(PlacePolicy.place(of: CGRect(x: 10, y: 20, width: 180, height: 32), in: view), .above)
        XCTAssertEqual(PlacePolicy.place(of: CGRect(x: 400, y: 300, width: 180, height: 32), in: view), .beside)
        // Its middle is below the edge: a press there would land in whatever is behind.
        XCTAssertEqual(PlacePolicy.place(of: CGRect(x: 10, y: 690, width: 180, height: 32), in: view), .below)
    }

    func testAPressAimsAtThePartThatShows() throws {
        let part = try XCTUnwrap(PlacePolicy.visiblePart(of: CGRect(x: 10, y: 400, width: 180, height: 2_000), in: view))
        XCTAssertEqual(part, CGRect(x: 10, y: 400, width: 180, height: 300))
        XCTAssertTrue(view.contains(CGPoint(x: part.midX, y: part.midY)))
    }

    func testWhatShowsIsInsideEveryBoxAround() {
        let screen = CGRect(x: 0, y: 0, width: 1_440, height: 900)
        let clip = PlacePolicy.clip(of: [CGRect(x: 0, y: 200, width: 300, height: 2_000), CGRect(x: 0, y: 100, width: 800, height: 500)], screen: screen)
        XCTAssertEqual(clip, CGRect(x: 0, y: 200, width: 300, height: 400))
        let apart = PlacePolicy.clip(of: [CGRect(x: 0, y: 0, width: 100, height: 100), CGRect(x: 500, y: 500, width: 100, height: 100)], screen: screen)
        XCTAssertNil(PlacePolicy.visiblePart(of: CGRect(x: 10, y: 10, width: 50, height: 20), in: apart))
    }

    /// A list of `length` points in `view`, scrolled by its bar, as the live side does it.
    private func scrolled(rowAt offset: CGFloat, length: CGFloat, from start: Double = 0) -> (midY: CGFloat, turns: Int) {
        let hidden = length - view.height
        func midY(_ value: Double) -> CGFloat { view.minY + offset - CGFloat(value) * hidden }
        var value = start, measured: CGFloat?, turns = 0
        while turns < 5, abs(midY(value) - view.midY) > view.height / 2 - 10 {
            let next = measured.map { PlacePolicy.scrollValue(now: value, midY: midY(value), view: view, hidden: $0) }
                ?? PlacePolicy.probeValue(now: value, midY: midY(value), view: view)
            measured = PlacePolicy.hiddenLength(from: (value, midY(value)), to: (next, midY(next))) ?? measured
            value = next
            turns += 1
        }
        return (midY(value), turns)
    }

    func testTheScrollBarBringsARowIntoView() {
        for (offset, length, start) in [(620, 1_095, 0.0), (1_080, 1_095, 0.0), (9_000, 40_000, 0.0), (39_980, 40_000, 0.2), (30, 5_000, 1.0)] as [(CGFloat, CGFloat, Double)] {
            let end = scrolled(rowAt: offset, length: length, from: start)
            XCTAssertTrue(view.insetBy(dx: 0, dy: 10).contains(CGPoint(x: 10, y: end.midY)), "row at \(offset) of \(length) ended at \(end.midY)")
            XCTAssertLessThanOrEqual(end.turns, 3)
        }
    }

    func testWhatABrowserSqueezesAgainstTheEdgeIsFurtherDown() {
        let page = CGRect(x: 22, y: 139, width: 1_200, height: 565)
        XCTAssertEqual(PlacePolicy.squeezed(CGRect(x: 30, y: 703, width: 77, height: 1), in: page), .below)
        XCTAssertEqual(PlacePolicy.squeezed(CGRect(x: 30, y: 139, width: 77, height: 1), in: page), .above)
        // On a Retina screen that one pixel reads as nothing.
        XCTAssertEqual(PlacePolicy.squeezed(CGRect(x: 30, y: 704, width: 77, height: 0), in: page), .below)
        XCTAssertNil(PlacePolicy.squeezed(CGRect(x: 30, y: 400, width: 77, height: 0), in: page))
        // A line in the page, a hidden one-point control, an ordinary button.
        XCTAssertNil(PlacePolicy.squeezed(CGRect(x: 30, y: 400, width: 77, height: 1), in: page))
        XCTAssertNil(PlacePolicy.squeezed(CGRect(x: 30, y: 703, width: 1, height: 1), in: page))
        XCTAssertNil(PlacePolicy.squeezed(CGRect(x: 30, y: 682, width: 77, height: 22), in: page))
    }

    func testReadingGoesOutwardsFromTheVisiblePart() {
        var queue = FurtherQueue<String>()
        queue.add(["up1", "up2", "up3"], .above)
        queue.add(["down1"], .below)
        queue.add(["down2", "down3"], .below)
        var order: [String] = []
        while let item = queue.next() {
            order.append(item)
            if item == "down1" { queue.add(["down1a", "down1b"], .below) }
        }
        XCTAssertEqual(order.filter { $0.hasPrefix("down") }, ["down1", "down1a", "down1b", "down2", "down3"])
        XCTAssertEqual(order.filter { $0.hasPrefix("up") }, ["up3", "up2", "up1"])
        XCTAssertEqual(order.prefix(3), ["down1", "down1a", "up3"])
    }

    func testHiddenLengthNeedsAMoveThatFits() throws {
        XCTAssertEqual(try XCTUnwrap(PlacePolicy.hiddenLength(from: (0, 737), to: (0.5, 449))), 576, accuracy: 0.001)
        XCTAssertNil(PlacePolicy.hiddenLength(from: (0, 737), to: (0.5, 737)))
        XCTAssertNil(PlacePolicy.hiddenLength(from: (0.5, 737), to: (0.5, 449)))
        XCTAssertNil(PlacePolicy.hiddenLength(from: (0, 449), to: (0.5, 737)))
    }

    func testTheNearestFurtherDownComeFirstAndNoMoreThanAsked() {
        let below = (0..<50).map { node($0 + 1, "Row \($0)", role: "Link", y: 5_000 - $0 * 40) }
        let above = [node(90, "Top", role: "Link", y: -4_000)]
        let near = PlacePolicy.nearest(above + below, view: view, limit: 30)
        XCTAssertEqual(near.count, 30)
        XCTAssertEqual(near.first?.title, "Row 49")
        XCTAssertFalse(near.contains { $0.title == "Top" })
        XCTAssertEqual(PlacePolicy.nearest(below.prefix(2) + [node(91, "Up", role: "Link", y: 20)], view: view, limit: 30).first?.title, "Up")
        // The same row read twice, and a cell inside it.
        let row = node(1, "Mouse", role: "Row", y: 900, w: 198, h: 32)
        XCTAssertEqual(PlacePolicy.nearest([row, node(2, "Mouse", role: "Row", y: 900, w: 198, h: 32), node(3, "Mouse", role: "Cell", x: 20, y: 900, w: 178, h: 32)], view: view, limit: 30).count, 1)
        XCTAssertEqual(PlacePolicy.nearest([row, node(3, "Mouse", role: "Cell", x: 0, y: 1_400, w: 178, h: 32)], view: view, limit: 30).map(\.id), [3])
    }

    // MARK: - Which app is under the point

    func testTheAppUnderAPoint() {
        XCTAssertEqual(PressTargetPolicy.owner(PointReading(elementPID: 7, windowPID: 7), wanted: 7), .wanted)
        XCTAssertEqual(PressTargetPolicy.owner(PointReading(elementPID: 9, windowPID: 9), wanted: 7), .other(9))
        XCTAssertEqual(PressTargetPolicy.owner(PointReading(elementPID: nil, windowPID: 9), wanted: 7), .other(9))
        XCTAssertEqual(PressTargetPolicy.owner(PointReading(elementPID: nil, windowPID: nil), wanted: 7), .unknown)
        // Web content drawn by a helper into its browser's window, and a save panel with a window of its own.
        XCTAssertEqual(PressTargetPolicy.owner(PointReading(elementPID: 70, elementIsHelper: true, windowPID: 7), wanted: 7), .wanted)
        XCTAssertEqual(PressTargetPolicy.owner(PointReading(elementPID: 70, elementIsHelper: true, windowPID: 70), wanted: 7), .wanted)
        XCTAssertEqual(PressTargetPolicy.owner(PointReading(elementPID: 70, elementIsHelper: true, windowPID: 9), wanted: 7), .other(9))
    }

    func testTheAppAStepIsFor() {
        XCTAssertEqual(PressTargetPolicy.stepApp(seen: 7, front: 9, screenChangedByStep: false), 7)
        XCTAssertEqual(PressTargetPolicy.stepApp(seen: 7, front: 9, screenChangedByStep: true), 9)
        XCTAssertEqual(PressTargetPolicy.stepApp(seen: 0, front: 9, screenChangedByStep: false), 9)
        // A click on a Dock icon seen in the picture is for the Dock.
        XCTAssertEqual(PressTargetPolicy.clickApp(listedControl: false, seen: 7, thereThen: 3), 3)
        XCTAssertEqual(PressTargetPolicy.clickApp(listedControl: true, seen: 7, thereThen: 3), 7)
    }

    func testTheTopWindow() {
        let display = CGRect(x: 0, y: 0, width: 1_440, height: 900)
        let windows: [BrowserPageAgent.ScreenWindow] = [
            .init(ownerPID: 1, layer: 101, bounds: CGRect(x: 600, y: 0, width: 200, height: 60)),
            .init(ownerPID: 2, layer: 25, bounds: display),
            .init(ownerPID: 3, layer: 0, bounds: CGRect(x: 0, y: 0, width: 400, height: 400), alpha: 0),
            .init(ownerPID: 4, layer: 0, bounds: CGRect(x: 0, y: 500, width: 400, height: 300)),
            .init(ownerPID: 5, layer: 0, bounds: CGRect(x: 0, y: 0, width: 800, height: 700))
        ]
        func top(_ x: CGFloat, _ y: CGFloat) -> pid_t? {
            PressTargetPolicy.topWindow(at: CGPoint(x: x, y: y), in: windows, own: 1, displays: [display])
        }
        XCTAssertEqual(top(650, 30), 5, "Benson's own window and the see-through one are skipped")
        XCTAssertEqual(top(100, 100), 5, "an invisible window is skipped")
        XCTAssertEqual(top(100, 600), 4)
        XCTAssertNil(top(1_000, 800))
    }

    // MARK: - The same control again

    func testARowPushedDownByAnAdvertIsFollowed() throws {
        let seen = node(5, "Open", x: 400, y: 200, context: "Invoice March")
        let fresh = [
            node(1, "Open", x: 400, y: 200, context: "Sponsored"), node(2, "Open", x: 400, y: 290, context: "Invoice March"),
            node(3, "Open", x: 400, y: 350, context: "Invoice April")
        ]
        let found = try XCTUnwrap(PressTargetPolicy.refind(seen, in: fresh))
        XCTAssertEqual(found.id, 2)
        XCTAssertEqual(PressTargetPolicy.movedPoint(CGPoint(x: 410, y: 206), from: seen.frame, to: found.frame), CGPoint(x: 410, y: 296))
    }

    func testAControlThatWentAwayOrIsNotClearIsNotReplaced() {
        XCTAssertNil(PressTargetPolicy.refind(node(5, "Buy now"), in: [node(1, "Buy later")]))
        XCTAssertNil(PressTargetPolicy.refind(node(5, "Open"), in: [node(1, "Open", y: 10), node(2, "Open", y: 50)]))
        XCTAssertNil(PressTargetPolicy.refind(node(5, "Reply"), in: [node(1, "Reply", role: "StaticText")]))
    }

    func testASignInTheNameMayTurn() {
        let tab = node(5, "\u{B7} Fix the menu")
        XCTAssertEqual(PressTargetPolicy.refind(tab, in: [node(1, "* Fix the menu"), node(2, "Notes")])?.id, 1)
        XCTAssertNil(PressTargetPolicy.refind(tab, in: [node(1, "* Fix the menu"), node(2, "| Fix the menu", y: 60)]), "two could be meant")
        // The one that was listed beside it is another one, and that is told apart by its element.
        XCTAssertEqual(PressTargetPolicy.namesakes(of: node(5, "Save!"), in: [node(5, "Save!"), node(6, "Save"), node(7, "Open")]).map(\.id), [6])
    }

    func testACounterInTheNameMayChange() {
        XCTAssertTrue(PressTargetPolicy.takesAPressUnseen(role: "RadioButton/TabButton", isInPage: false), "a browser hides its tabs in full screen")
        XCTAssertFalse(PressTargetPolicy.takesAPressUnseen(role: "RadioButton/TabButton", isInPage: true))
        XCTAssertFalse(PressTargetPolicy.takesAPressUnseen(role: "Button", isInPage: false))
        XCTAssertTrue(PressTargetPolicy.sameName("Inbox (3)", "Inbox (4)"))
        XCTAssertFalse(PressTargetPolicy.sameName("Inbox", "Outbox"))
        XCTAssertFalse(PressTargetPolicy.sameName("Order 1001", "Order 1002"))
    }

    func testAMovedPointStaysInsideAResizedControl() {
        let moved = PressTargetPolicy.movedPoint(CGPoint(x: 190, y: 20), from: CGRect(x: 0, y: 0, width: 200, height: 40), to: CGRect(x: 50, y: 100, width: 100, height: 40))
        XCTAssertEqual(moved, CGPoint(x: 145, y: 120))
    }

    func testAPointBelongsToTheSmallestControlThere() {
        let list = [node(1, "Row", x: 0, y: 0, w: 600, h: 60), node(2, "Delete", x: 500, y: 10, w: 60, h: 30)]
        XCTAssertEqual(PressTargetPolicy.listedControl(at: CGPoint(x: 520, y: 20), in: list)?.id, 2)
        XCTAssertEqual(PressTargetPolicy.listedControl(at: CGPoint(x: 100, y: 20), in: list)?.id, 1)
        XCTAssertNil(PressTargetPolicy.listedControl(at: CGPoint(x: 100, y: 200), in: list))
    }

    func testEveryRefusalIsRecognised() {
        for detail in [
            PressTargetPolicy.otherAppDetail(wanted: "Notes", there: "Calculator"), PressTargetPolicy.goneDetail("button \"Send\""),
            PressTargetPolicy.outOfReachDetail(""), PressTargetPolicy.notThereDetail(asked: "Don't save", similar: ["Save"]),
            PressTargetPolicy.severalPlacesDetail(asked: "Edit", count: 3), PressTargetPolicy.severalDetail(asked: "Edit", controls: [("a", nil), ("b", nil)])
        ] {
            XCTAssertTrue(PressTargetPolicy.isRefusal(detail), detail)
            XCTAssertTrue(PressCheck.didNotWork(detail), detail)
        }
        XCTAssertFalse(PressTargetPolicy.isRefusal("click (10, 20)"))
        // Only a control that went away is looked for once more.
        XCTAssertFalse(PressTargetPolicy.isFinal(PressTargetPolicy.goneDetail("button \"Send\"")))
        XCTAssertTrue(PressTargetPolicy.isFinal(PressTargetPolicy.otherAppDetail(wanted: "Notes", there: "Calculator")))
        XCTAssertTrue(PressTargetPolicy.isFinal(PressTargetPolicy.outOfReachDetail("cell \"Sound\"")))
        XCTAssertFalse(PressTargetPolicy.isFinal("AXPress #3 failed"))
    }

    // MARK: - Names for the model

    func testNamesPastTheLimitAreShort() throws {
        let nodes = (0..<200).map { node($0 + 1, "Story number \($0)", role: "Link") } + [node(300, "Edit"), node(301, "Edit"), node(302, "(unlabeled)")]
        let line = try XCTUnwrap(NamesOnly.line("Also visible", nodes, command: "open story number 150 and edit it", redactSecrets: false))
        XCTAssertLessThan(line.count, NamesOnly.maxCharacters + 60)
        XCTAssertTrue(line.contains("more"))
        XCTAssertFalse(line.contains("unlabeled"))
        let few = try XCTUnwrap(NamesOnly.line("Further down", [node(1, "Edit"), node(2, "Focus"), node(3, "Edit")], redactSecrets: false))
        XCTAssertEqual(few, "Further down: Edit x2, Focus")
        XCTAssertNil(NamesOnly.line("Further down", [], redactSecrets: false))
    }

    func testTheSummaryKeepsVisibleAndFurtherApart() {
        let snap = DesktopContextSnapshot(
            appName: "Settings", bundleID: "x", pid: 1, windowTitle: "General", windowFrame: CGRect(x: 0, y: 0, width: 700, height: 600),
            screenSize: CGSize(width: 1_440, height: 900), elements: [node(1, "Wi-Fi")], secureFieldRects: [], elapsedMs: 1,
            alsoVisible: [node(2, "Bluetooth")], further: [node(3, "Sound", y: 722), node(4, "Search", y: -80)]
        )
        let lines = snap.compactPromptSummary(redactSecrets: false).split(separator: "\n").map(String.init)
        XCTAssertTrue(lines.contains { $0.hasPrefix("Also visible") && $0.hasSuffix(": Bluetooth") })
        XCTAssertTrue(lines.contains { $0.hasPrefix("Further down") && $0.hasSuffix(": Sound") })
        // At the end of a page nothing is further down, so this line has to say by itself what it means.
        XCTAssertTrue(lines.contains { $0.hasPrefix("Further up, not on screen (press by name scrolls to it)") && $0.hasSuffix(": Search") })
        XCTAssertFalse(lines.contains { $0.contains("#3") || $0.contains("(10,722") })
    }
}
