import XCTest
@testable import JarvisCore

/// When the screen has answered a step and stands still (rules 1.5 and 1.6). Looks are fed in by hand, 80 ms or so apart.
final class ScreenRestTests: XCTestCase {
    private func node(_ id: Int, _ title: String, role: String = "Button", value: String? = nil, y: Int? = nil, focused: Bool = false, selected: Bool = false) -> AXNodeSnapshot {
        AXNodeSnapshot(id: id, role: role, title: title, value: value, x: 10, y: y ?? id * 30, w: 120, h: 24, isFocused: focused, isSelected: selected)
    }

    private func screen(
        _ nodes: [AXNodeSnapshot], texts: [String] = [], title: String = "Window", app: pid_t = 7, page: Set<Int>? = nil, popup: Set<Int> = []
    ) -> ScreenDigest {
        ScreenDigest(DesktopContextSnapshot(
            appName: "App", bundleID: "x", pid: app, windowTitle: title, windowFrame: .zero, screenSize: .zero, elements: nodes,
            secureFieldRects: [], elapsedMs: 1,
            staticAnchors: texts.enumerated().map { AXNodeSnapshot(id: -1 - $0.offset, role: "StaticText", title: $0.element, value: nil, x: 200, y: 30 * $0.offset, w: 90, h: 18) },
            hasPage: page != nil, pageIDs: page ?? [], popupIDs: popup
        ))
    }

    /// Feeds `looks` (the last one goes on for ever) and says when and how it ended.
    private func run(_ watch: RestWatch, _ looks: [(from: Int, screen: ScreenDigest)], pixelsAt: Int? = nil, page: (Int) -> PageLoad = { _ in .unknown }) -> (end: RestWatch.End, atMs: Int) {
        var watch = watch, now = 0
        while now < 20_000 {
            let screen = looks.last { $0.from <= now }!.screen
            switch watch.next(screen, atMs: now, pixelsAt: pixelsAt.flatMap { $0 <= now ? $0 : nil }, page: page(now)) {
            case .done(let end): return (end, now)
            case .lookAgain(let wait): now += max(1, wait) + 5
            }
        }
        XCTFail("never ends")
        return (.limit, now)
    }

    private var list: [AXNodeSnapshot] { (1...6).map { node($0, "Row \($0)", role: "Row") } }

    func testItEndsSoonAfterTheAnswer() {
        let old = screen(list + [node(9, "Old")]), new = screen(list + [node(9, "New")])
        let result = run(RestWatch(seen: old, before: old, byPress: true), [(0, old), (300, new)])
        XCTAssertEqual(result.end, .still)
        XCTAssertTrue((380...520).contains(result.atMs), "\(result.atMs)")
    }

    func testScrollingToTheControlIsNoAnswer() {
        let old = screen(list), scrolled = screen((20...26).map { node($0, "Row \($0)", role: "Row", y: ($0 - 19) * 30) })
        let new = screen([node(1, "Back"), node(2, "Agree"), node(3, "Decline"), node(4, "Print")], title: "Terms")
        let looks = [(from: 0, screen: scrolled), (from: 400, screen: new)]
        let result = run(RestWatch(seen: old, before: old, byPress: true, scrolled: true), looks)
        XCTAssertEqual(result.end, .still)
        XCTAssertGreaterThanOrEqual(result.atMs, 480)
        XCTAssertEqual(run(RestWatch(seen: old, before: old, byPress: true, scrolled: true), [(0, scrolled)]).end, .nothingChanged)
        // The answer was already there at the first look.
        XCTAssertLessThan(run(RestWatch(seen: old, before: old, byPress: true, scrolled: true), [(0, new)]).atMs, 200)
    }

    func testAWindowReadInPartIsNoRest() {
        let old = screen(list + [node(9, "Old")]), new = screen(list + [node(9, "New")])
        let part = ScreenDigest(DesktopContextSnapshot(
            appName: "App", bundleID: "x", pid: 7, windowTitle: "Window", windowFrame: .zero, screenSize: .zero, elements: [node(1, "Row 1", role: "Row")],
            secureFieldRects: [], elapsedMs: 1, isPartial: true
        ))
        let result = run(RestWatch(seen: old, before: old, byPress: true), [(0, old), (100, part), (900, new)])
        XCTAssertGreaterThanOrEqual(result.atMs, 980)
        XCTAssertEqual(run(RestWatch(seen: old, before: old, byPress: true), [(0, old), (100, part)]).end, .loadingLimit)
    }

    func testOnlyALookFromJustNowGoesToTheModel() {
        let reading = ScreenReading(digest: screen(list), startedAt: 10, finishedAt: 10.1, maxElements: 110)
        XCTAssertTrue(reading.isFresh(at: 10.2, lastInput: 9))
        XCTAssertFalse(reading.isFresh(at: 10.3, lastInput: 9))
        XCTAssertFalse(reading.isFresh(at: 10.2, lastInput: 10.05), "something was pressed since")
    }

    func testNoAnswerEndsAfterTheShortLimit() {
        let old = screen(list)
        let result = run(RestWatch(seen: old, before: old, byPress: true), [(0, old)])
        XCTAssertEqual(result.end, .nothingChanged)
        XCTAssertTrue((650...760).contains(result.atMs), "\(result.atMs)")
        XCTAssertLessThan(run(RestWatch(seen: old, before: old, byPress: false, noChangeMs: RestWatch.quietNoChangeMs), [(0, old)]).atMs, 300)
    }

    func testThePressedRowLightingUpIsNoAnswerYet() {
        let old = screen([node(1, "Sound", role: "Row", selected: true), node(2, "Focus", role: "Row"), node(3, "Volume")])
        let lit = screen([node(1, "Sound", role: "Row"), node(2, "Focus", role: "Row", focused: true, selected: true), node(3, "Volume")])
        let new = screen([node(1, "Sound", role: "Row"), node(2, "Focus", role: "Row", focused: true, selected: true), node(3, "Do Not Disturb")])
        let result = run(RestWatch(seen: old, before: old, byPress: true), [(0, old), (20, lit), (420, new)])
        XCTAssertEqual(result.end, .still)
        XCTAssertGreaterThanOrEqual(result.atMs, 500)
        XCTAssertEqual(Set(ScreenChange.highlights(before: old, now: lit).map(\.minY)), [30, 60])
        // After a key it is the answer: the arrow moved the selection.
        XCTAssertLessThan(run(RestWatch(seen: old, before: old, byPress: false), [(0, old), (20, lit)]).atMs, 260)
    }

    func testAFieldThatGetsTheFocusIsAnAnswer() {
        let old = screen([node(1, "Name", role: "TextField"), node(2, "OK")])
        let focused = screen([node(1, "Name", role: "TextField", focused: true), node(2, "OK")])
        XCTAssertLessThan(run(RestWatch(seen: old, before: old, byPress: true), [(0, focused)]).atMs, 200)
    }

    /// An advert that turns makes the page look busy. When it stops and the page is as it was, the press did nothing.
    func testAPressThatChangedNothingIsNoAnswerWhileSomethingElseMoved() {
        let old = screen([node(1, "Copy here"), node(2, "Cancel")])
        var watch = RestWatch(seen: old, before: old, byPress: true), now = 0, end: RestWatch.End?
        while end == nil, now < 5_000 {
            switch watch.next(old, atMs: now, pixelsAt: nil, keepsMoving: (100..<700).contains(now), page: .unknown) {
            case .done(let how): end = how
            case .lookAgain(let ms): now += ms
            }
        }
        XCTAssertEqual(end, .nothingChanged)
    }

    /// "Save" in a form takes the keyboard from the field that was typed into, long before anything is saved.
    func testAFieldThatLosesTheFocusIsNoAnswer() {
        let old = screen([node(1, "Title", role: "TextField", focused: true), node(2, "Save")])
        let pressed = screen([node(1, "Title", role: "TextField"), node(2, "Save", focused: true)])
        let saved = screen([node(3, "New event")], texts: ["Event saved"])
        let result = run(RestWatch(seen: old, before: old, byPress: true, noChangeMs: RestWatch.lastAnswerMs), [(0, old), (20, pressed), (400, saved)])
        XCTAssertEqual(result.end, .still)
        XCTAssertGreaterThanOrEqual(result.atMs, 480)
        XCTAssertEqual(run(RestWatch(seen: old, before: old, byPress: true), [(0, old), (20, pressed)]).end, .nothingChanged)
        // From one field to the next it has gone where the press sent it.
        let two = screen([node(1, "Title", role: "TextField", focused: true), node(2, "Place", role: "TextField")])
        let next = screen([node(1, "Title", role: "TextField"), node(2, "Place", role: "TextField", focused: true)])
        XCTAssertLessThan(run(RestWatch(seen: two, before: two, byPress: true), [(0, next)]).atMs, 200)
    }

    func testACounterDoesNotHoldItUp() {
        func at(_ n: Int, _ rest: String) -> ScreenDigest { screen(list + [node(9, rest)], texts: ["\(n) seconds"]) }
        let looks = (0..<60).map { i in (from: i * 60, screen: at(i, i < 4 ? "Old" : "New")) }
        let result = run(RestWatch(seen: at(0, "Old"), before: at(0, "Old"), byPress: true), looks)
        XCTAssertEqual(result.end, .still)
        XCTAssertLessThan(result.atMs, 700)
        // What kept moving between the look and the step is known from the start, so it is no answer either.
        let seen = at(0, "Old"), before = at(5, "Old")
        var moving = OwnMovement()
        moving.note(before: seen, now: at(3, "Old"))
        moving.note(before: at(3, "Old"), now: before)
        let quiet = run(RestWatch(seen: seen, before: before, moving: moving, byPress: true), [(0, at(6, "Old")), (300, at(7, "Old"))])
        XCTAssertEqual(quiet.end, .nothingChanged)
    }

    /// The heading of a form changes with every step, and more than once with some. That is what the step did.
    func testAHeadingThatChangesWithEveryStepIsNotAClock() {
        func step(_ words: String, _ buttons: [AXNodeSnapshot]) -> ScreenDigest { screen(buttons, texts: [words], page: Set(buttons.map(\.id))) }
        let form = step("Step 3 of 3", [node(1, "Back"), node(2, "Finish")])
        let looks = [(from: 0, screen: form), (from: 200, screen: step("Setting up", [])), (from: 900, screen: step("Your printer is ready", []))]
        // It has changed once by itself before, when the page came.
        var moving = OwnMovement()
        moving.note(before: step("One moment", [node(1, "Back")]), now: form)
        let result = run(RestWatch(seen: form, before: form, moving: moving, byPress: true, noChangeMs: RestWatch.lastAnswerMs), looks)
        XCTAssertEqual(result.end, .still)
        XCTAssertLessThan(result.atMs, 1_100)
    }

    func testAScreenThatNeverStopsEndsAtTheLimit() {
        let looks = (0..<400).map { i in (from: i * 60, screen: screen([node(1, "Row", y: i * 7), node(2, "Card", y: 900 - i * 7)])) }
        let result = run(RestWatch(seen: looks[0].screen, before: looks[0].screen, byPress: true), looks)
        XCTAssertEqual(result.end, .limit)
        XCTAssertTrue((1_800...1_950).contains(result.atMs), "\(result.atMs)")
    }

    func testOnlyThePictureChanged() {
        let old = screen([node(1, "Canvas")])
        let result = run(RestWatch(seen: old, before: old, byPress: true), [(0, old)], pixelsAt: 200)
        XCTAssertEqual(result.end, .still)
        XCTAssertTrue((320...460).contains(result.atMs), "\(result.atMs)")
    }

    // MARK: - Still loading

    func testControlsGoneAndNothingNewIsStillLoading() {
        let old = screen(list + [node(9, "A"), node(10, "B"), node(11, "C")]), bare = screen(list), new = screen(list + [node(9, "D")])
        XCTAssertTrue(ScreenChange.isStillLoading(seen: old, now: bare))
        XCTAssertFalse(ScreenChange.isStillLoading(seen: old, now: new))
        XCTAssertFalse(ScreenChange.isStillLoading(seen: old, now: screen(list, texts: ["Nothing found"])), "new text came")
        XCTAssertFalse(ScreenChange.isStillLoading(seen: old, now: screen(list + [node(9, "A"), node(10, "B")])), "one gone of nine")
        XCTAssertFalse(ScreenChange.isStillLoading(seen: old, now: old))
        let result = run(RestWatch(seen: old, before: old, byPress: true), [(0, old), (50, bare), (1_400, new)])
        XCTAssertEqual(result.end, .still)
        XCTAssertTrue((1_480...1_700).contains(result.atMs), "\(result.atMs)")
        XCTAssertEqual(run(RestWatch(seen: old, before: old, byPress: true), [(0, bare)]).end, .loadingLimit)
    }

    func testAMenuOrDialogThatClosedIsNotLoading() {
        let open = screen(list + [node(9, "Copy"), node(10, "Paste"), node(11, "Delete")], popup: [9, 10, 11])
        XCTAssertFalse(ScreenChange.isStillLoading(seen: open, now: screen(list)))
    }

    func testInABrowserOnlyThePageCounts() {
        let tabs = [node(1, "Back"), node(2, "Reload"), node(3, "Tab one", role: "RadioButton")]
        let old = screen(tabs + [node(9, "Link one", role: "Link"), node(10, "Link two", role: "Link")], page: [9, 10])
        XCTAssertTrue(ScreenChange.isStillLoading(seen: old, now: screen(tabs + [node(4, "Stop")], page: [])), "the page is empty")
        XCTAssertFalse(ScreenChange.isStillLoading(seen: old, now: screen(tabs + [node(9, "Other", role: "Link")], page: [9])))
    }

    func testAPageThatWasAskedForIsWaitedFor() {
        let old = screen([node(9, "Next", role: "Link")], page: [9]), new = screen([node(9, "Only on next")], page: [9])
        let result = run(RestWatch(seen: old, before: old, byPress: true), [(0, old), (1_100, new)]) { (35..<1_150).contains($0) ? .loading : .loaded }
        XCTAssertEqual(result.end, .still)
        XCTAssertTrue((1_200...1_500).contains(result.atMs), "\(result.atMs)")
        XCTAssertEqual(run(RestWatch(seen: old, before: old, byPress: true), [(0, old)]) { _ in .loading }.end, .loadingLimit)
    }

    func testABrowserThatShowsItIsBusyIsWaitedFor() {
        let old = screen([node(9, "Next", role: "Link")], page: [9]), new = screen([node(9, "Only on next")], page: [9])
        func ends(_ page: PageLoad, _ old: ScreenDigest) -> (RestWatch.End, Int) {
            var watch = RestWatch(seen: old, before: old, byPress: true), now = 0
            while true {
                switch watch.next(now < 1_100 ? old : new, atMs: now, pixelsAt: nil, keepsMoving: now >= 400 && !(700..<950).contains(now), page: page) {
                case .done(let end): return (end, now)
                case .lookAgain(let wait): now += wait + 5
                }
            }
        }
        let busy = ends(.unknown, old)
        XCTAssertEqual(busy.0, .still)
        XCTAssertTrue((1_180...1_400).contains(busy.1), "\(busy.1)")
    }

    /// Feeds looks with something that turns between `from` and `until`.
    private func turning(_ watch: RestWatch, _ looks: [(from: Int, screen: ScreenDigest)], from: Int = 100, until: Int) -> (end: RestWatch.End, atMs: Int) {
        var watch = watch, now = 0
        while true {
            let turns = (from..<until).contains(now)
            switch watch.next(looks.last { $0.from <= now }!.screen, atMs: now, pixelsAt: now < from ? nil : min(now, until), keepsMoving: turns, page: .loaded) {
            case .done(let end): return (end, now)
            case .lookAgain(let wait): now += wait + 5
            }
        }
    }

    func testSomethingThatTurnsWhileAllElseIsTheSameMeansNoAnswerYet() {
        let old = screen(list + [node(9, "Book")]), new = screen(list + [node(9, "Booked")])
        let late = turning(RestWatch(seen: old, before: old, byPress: true), [(0, old), (2_000, new)], until: 2_000)
        XCTAssertEqual(late.end, .still)
        XCTAssertTrue((2_080...2_300).contains(late.atMs), "\(late.atMs)")
        let film = turning(RestWatch(seen: old, before: old, byPress: true), [(0, old)], until: .max)
        XCTAssertEqual(film.end, .loadingLimit)
        XCTAssertTrue((3_100...3_300).contains(film.atMs), "\(film.atMs)")
        XCTAssertLessThan(turning(RestWatch(seen: old, before: old, byPress: true), [(0, old), (60, new)], until: 3_000).atMs, 300, "the answer is there, whatever turns")
        let hover = turning(RestWatch(seen: old, before: old, byPress: false, noChangeMs: RestWatch.quietNoChangeMs), [(0, old)], until: .max)
        XCTAssertLessThan(hover.atMs, 1_950, "a film that plays under the pointer")
    }

    func testWhatOnlyClosedIsWaitedOnFor() {
        let menu = screen(list + [node(20, "Export"), node(21, "Print")], popup: [20, 21]), closed = screen(list)
        let dialog = screen(list + [node(30, "Save as", role: "TextField"), node(31, "Cancel")], popup: [30, 31])
        let result = run(RestWatch(seen: menu, before: menu, byPress: true), [(0, menu), (60, closed), (450, dialog)])
        XCTAssertEqual(result.end, .still)
        XCTAssertTrue((530...680).contains(result.atMs), "\(result.atMs)")
        // A command that shows nothing: it was an answer all the same.
        let quiet = run(RestWatch(seen: menu, before: menu, byPress: true), [(0, menu), (60, closed)], pixelsAt: 70)
        XCTAssertEqual(quiet.end, .still)
        XCTAssertTrue((650...760).contains(quiet.atMs), "\(quiet.atMs)")
    }

    func testAtTheEndALateQuestionIsWaitedFor() {
        let old = screen(list), question = screen(list + [node(30, "Delete 3 photos")])
        let looks = [(from: 0, screen: old), (from: 1_300, screen: question)]
        XCTAssertEqual(run(RestWatch(seen: old, before: old, byPress: true), looks).end, .nothingChanged)
        XCTAssertEqual(run(RestWatch(seen: old, before: old, byPress: true, noChangeMs: RestWatch.lastAnswerMs), looks).end, .still)
    }

    func testACounterThatStartsWithThePressIsItsAnswer() {
        func at(_ n: Int) -> ScreenDigest { screen(list, texts: ["0:0\(n)"]) }
        let looks = (0..<9).map { i in (from: i * 90, screen: at(i)) }
        XCTAssertEqual(run(RestWatch(seen: at(0), before: at(0), byPress: true), looks).end, .still, "the stopwatch runs")
    }

    func testKeepsMoving() {
        XCTAssertTrue(SettleChangeClassifier.keepsMoving([96, 179, 264, 348], nowMs: 400))
        XCTAssertFalse(SettleChangeClassifier.keepsMoving([96, 179, 264], nowMs: 400), "a button that lit up")
        XCTAssertFalse(SettleChangeClassifier.keepsMoving([96, 179, 264, 348], nowMs: 700), "it has stopped")
        XCTAssertFalse(SettleChangeClassifier.keepsMoving([20, 90, 600, 660], nowMs: 700), "twice a little")
    }

    /// A terminal at work next to the browser: it changes in nearly every picture, and says nothing about a step in the browser.
    func testWhatMovesBesideTheAppInFrontIsNoAnswer() {
        let browser = CGRect(x: 0, y: 33, width: 756, height: 862), terminal = CGRect(x: 768, y: 33, width: 758, height: 844)
        let lines = CGRect(x: 768, y: 733, width: 744, height: 78), sign = CGRect(x: 60, y: 44, width: 16, height: 16)
        func moves(_ rects: [CGRect]?, in windows: [CGRect], before: [CGRect] = []) -> Bool {
            SettleChangeClassifier.keepsMoving([96, 179, 264, 348].map { ($0, rects) }, in: windows, movingBefore: before, nowMs: 400)
        }
        XCTAssertFalse(moves([lines], in: [browser]))
        XCTAssertTrue(moves([lines], in: [terminal]))
        XCTAssertTrue(moves([lines, sign], in: [browser], before: [terminal]), "the sign in the browser's own tab still counts")
        XCTAssertFalse(moves([sign], in: [browser], before: [sign]), "it was turning before the step")
        XCTAssertTrue(moves(nil, in: [browser]), "the compositor did not say where")
        XCTAssertFalse(moves([lines], in: []), "an app without a window")
        XCTAssertFalse(SettleChangeClassifier.touches(CGRect(x: 756, y: 33, width: 12, height: 862), [browser]), "side by side")
    }

    func testAnAppThatOpensNeedsSomethingInItsWindow() {
        let old = screen(list), empty = screen([], title: "", app: 8), new = screen([node(1, "New document")], title: "Untitled", app: 8)
        let result = run(RestWatch(seen: old, before: old, byPress: false), [(0, old), (100, empty), (600, new)])
        XCTAssertEqual(result.end, .still)
        XCTAssertTrue((680...900).contains(result.atMs), "\(result.atMs)")
        // A window with nothing to press, such as a game: not for ever.
        XCTAssertLessThan(run(RestWatch(seen: old, before: old, byPress: false), [(0, empty)]).atMs, 1_300)
    }

    func testWhatTheBrowserSays() {
        XCTAssertEqual(PageLoad.browserSays(identifier: "BrowserView?IsPageLoaded=false&WebViewProcessID=10315"), false)
        XCTAssertEqual(PageLoad.browserSays(identifier: "BrowserView?IsPageLoaded=true&WebViewProcessID=10315"), true)
        XCTAssertNil(PageLoad.browserSays(identifier: "ReloadButton"))
        XCTAssertEqual(PageLoad.state(browserSays: false, areaLoaded: true, finishedSinceStep: nil), .loading, "the old page is still there")
        XCTAssertEqual(PageLoad.state(browserSays: true, areaLoaded: false, finishedSinceStep: nil), .loading)
        XCTAssertEqual(PageLoad.state(browserSays: true, areaLoaded: true, finishedSinceStep: false), .loaded)
        XCTAssertEqual(PageLoad.state(browserSays: nil, areaLoaded: true, finishedSinceStep: false), .unknown)
        XCTAssertEqual(PageLoad.state(browserSays: nil, areaLoaded: true, finishedSinceStep: true), .loaded)
        XCTAssertEqual(PageLoad.state(browserSays: nil, areaLoaded: nil, finishedSinceStep: nil), .unknown)
    }
}
