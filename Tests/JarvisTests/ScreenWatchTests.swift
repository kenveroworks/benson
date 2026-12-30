import XCTest
@testable import JarvisCore

/// Every wait of a task, with an app that follows a timetable and a clock that needs no waiting. The same examples as in
/// `ScreenWatchTests.cs`.
@MainActor
final class ScreenWatchTests: XCTestCase {
    private typealias App = ScriptedApp
    private var app: ScriptedApp!

    override func setUp() async throws { app = ScriptedApp() }

    private func took(_ what: () async -> Void) async -> Int {
        let start = app.nowMs
        await what()
        return app.nowMs - start
    }

    private func afterAPress(_ interrupted: @escaping () -> Bool = { false }) -> ScreenWatch {
        let watch = app.watch(interrupted: interrupted)
        press(watch, "New")
        return watch
    }

    private func press(_ watch: ScreenWatch, _ name: String? = nil, _ expected: StepExpectation = .change) {
        watch.beforeInput(expected, pressed: name.flatMap { node(watch, $0) }, byPress: expected == .change)
        watch.afterInput()
    }

    private func node(_ watch: ScreenWatch, _ name: String) -> AXNodeSnapshot? { watch.seen?.elements.first { $0.title == name } }

    private func find(_ watch: ScreenWatch, _ name: String, role: String? = nil, near: String? = nil, first: Bool = false) async -> AXNodeSnapshot? {
        if case .one(let match, _) = await watch.find(name, role: role, near: near, orLonger: first).pick { return match.node }
        return nil
    }

    private func names(_ watch: ScreenWatch) -> [String] { ((watch.now?.elements ?? []) + (watch.now?.staticAnchors ?? [])).map(\.title) }

    private func assertIn(_ value: Int, _ range: ClosedRange<Int>, _ why: String = "", line: UInt = #line) { XCTAssertTrue(range.contains(value), "\(value) is not in \(range). \(why)", line: line) }

    // MARK: A step that did nothing

    /// An app of that name is not there, so no window of it comes either.
    func testNothingIsWaitedForAfterAStepThatFoundNothing() async {
        let watch = app.watch()
        watch.beforeInput(.window)
        watch.didNothing()
        watch.afterInput()
        assertIn(await took { await watch.effect() }, 0...0)
        assertIn(await took { await watch.settle() }, 0...300)
        // Without it, a window is waited for.
        watch.beforeInput(.window)
        watch.afterInput()
        assertIn(await took { await watch.settle() }, 2_000...10_000)
    }

    /// What the step before it does may still be on its way.
    func testAStepThatFoundNothingLeavesTheStepBeforeItAsItWas() async {
        let watch = afterAPress()
        app.in(400) { self.app.add(App.text("Ready", 100, 300)) }
        watch.beforeInput(.window)
        watch.didNothing()
        watch.afterInput()
        assertIn(await took { await watch.effect() }, 400...560)
        XCTAssertEqual(watch.answered, true)
        // It can be taken back once, and never after the step has done something.
        press(watch, "Open")
        watch.didNothing()
        app.in(300) { self.app.add(App.text("Open", 100, 340)) }
        assertIn(await took { await watch.effect() }, 300...460)
    }

    // MARK: Enter, Escape and the keyboard

    func testEnterWaitsUntilItsButtonCanBePressed() async {
        let frame = CGRect(x: 300, y: 300, width: 80, height: 24)
        var w = app.watch()
        app.enterStandsFor = EnterButton(frame: frame, isEnabled: false)
        app.in(400) { self.app.enterStandsFor = EnterButton(frame: frame, isEnabled: true) }
        assertIn(await took { await w.beforeEnter(hasTyped: false) }, 400...480)
        app.enterStandsFor = EnterButton(frame: frame, isEnabled: false)
        assertIn(await took { await w.beforeEnter(hasTyped: false) }, 1_000...1_080, "it stays grey")
        app.hasPage = true
        w = app.watch()
        var ms = await took { await w.beforeEnter(hasTyped: false) }
        XCTAssertEqual(ms, 0, "a page sends its form by itself")
        app.hasPage = false
        app.enterStandsFor = nil
        w = app.watch()
        ms = await took { await w.beforeEnter(hasTyped: false) }
        XCTAssertEqual(ms, 0)
    }

    func testEnterInALetterOnlyBeginsANewLine() async {
        app.length = 20
        var w = app.watch()
        await w.beforeEnter(hasTyped: true)
        w.beforeInput(.change)
        w.afterInput()
        app.in(30) { self.app.length = 21 }
        assertIn(await took { await w.effect() }, 60...250)
        XCTAssertTrue(w.beganNewLine)

        // The page adds the line and sends the message right after.
        app.length = 20
        w = app.watch()
        await w.beforeEnter(hasTyped: true)
        w.beforeInput(.change)
        w.afterInput()
        app.in(30) { self.app.length = 21 }
        app.in(80) { self.app.length = 0; self.app.add(App.text("Sent", 300, 300)) }
        _ = await took { await w.effect() }
        XCTAssertFalse(w.beganNewLine)
    }

    func testKeysThatOftenShowNothingDoNotHoldUp() async {
        for step in [ActionStep(op: "key", key: "escape"), ActionStep(op: "hotkey", keys: ["cmd", "a"])] { XCTAssertEqual(StepExpectation.of(step), .atOnce) }
        XCTAssertEqual(StepExpectation.of(ActionStep(op: "hotkey", keys: ["cmd", "n"])), .change)
        var w = app.watch()
        w.beforeInput(.atOnce)
        w.afterInput()
        assertIn(await took { await w.effect() }, 290...420)
        // A dialog on its way out moves first and is gone later.
        app.add(App.button("Cancel", 300, 300))
        w = app.watch()
        w.beforeInput(.atOnce)
        w.afterInput()
        for at in stride(from: 100, to: 600, by: 60) { app.in(at) { self.app.picture += 1 } }
        app.in(600) { self.app.remove("Cancel") }
        assertIn(await took { await w.effect() }, 600...800)
    }

    func testANoticeInTheCornerIsNotInTheWayOfTheKeyboard() async {
        app.popups = [OpenPopup(name: "Install the helper for this language?", frame: CGRect(x: 700, y: 600, width: 280, height: 120))]
        app.add(App.button("Install", 720, 680, popup: true))
        app.keyboardAt = CGRect(x: 200, y: 100, width: 1, height: 20)
        let w = app.watch()
        press(w)
        var inTheWay = await w.dialogInTheWay()
        XCTAssertNil(inTheWay)
        let ms = await took { await w.leaveDialog() }
        XCTAssertEqual(ms, 0)
        app.keyboardAt = CGRect(x: 720, y: 680, width: 80, height: 24)
        inTheWay = await w.dialogInTheWay()
        XCTAssertNotNil(inTheWay, "the keyboard is in it")
        app.keyboardAt = nil
        inTheWay = await w.dialogInTheWay()
        XCTAssertNotNil(inTheWay, "the app does not say where the keyboard is")
    }

    func testWhatAFieldCameWithIsKnownOnlyWhenTheModelHasNotSeenIt() {
        let old = App.field("Display name", 100, 200, value: "R. Vale", focused: true).node
        var w = app.watch()
        XCTAssertEqual(w.cameWith(old, used: []), "R. Vale")
        XCTAssertNil(w.cameWith(old, used: [old]), "a step has been in it")
        XCTAssertNil(w.cameWith(App.field("Display name", 100, 200, value: " ", focused: true).node, used: []))
        XCTAssertNil(w.cameWith(AXNodeSnapshot(id: 0, role: "TextArea", title: "Letter", value: "Dear Ann", x: 100, y: 200, w: 400, h: 300), used: []), "a letter is added to")
        app.add(App.field("Display name", 100, 200, value: "R. Vale", focused: true))
        w = app.watch()
        XCTAssertNil(w.cameWith(old, used: []), "the model saw it")
    }

    // MARK: A named control

    func testAfterAPressInAMenuANameIsMeantForWhatIsOpenThere() async {
        app.popups = [OpenPopup(name: "", frame: CGRect(x: 300, y: 100, width: 200, height: 300))]
        app.add(App.button("Columns", 10, 60), App.button("Layout", 310, 120, popup: true), App.button("Columns: 2", 310, 150, popup: true))
        var w = app.watch()
        press(w, "Layout")
        var found = await find(w, "Columns")
        XCTAssertEqual(found?.title, "Columns: 2")
        w = app.watch()
        press(w, "New")
        found = await find(w, "Columns")
        XCTAssertEqual(found?.title, "Columns")
    }

    func testAPointIsForTheListThatTheLastStepHasOpenedThere() async {
        app.add(App.button("Border", 300, 60, role: "PopUpButton"), App.button("Chart", 310, 150))
        let spot = CGPoint(x: 350, y: 162), menu = OpenPopup(name: "", frame: CGRect(x: 300, y: 90, width: 200, height: 300))
        func opens(_ name: String, _ popup: OpenPopup, _ words: String) async -> Bool {
            app.popups = []
            app.remove("Dashed")
            let w = app.watch()
            press(w, name)
            app.popups = [popup]
            app.add(App.button("Dashed", 310, 150, popup: true))
            _ = await w.find("Dashed", orLonger: false)
            return w.isForWhatIsThereNow(spot, called: words)
        }
        var isForTheList = await opens("Border", menu, "")
        XCTAssertTrue(isForTheList)
        isForTheList = await opens("Border", menu, "Chart")
        XCTAssertFalse(isForTheList, "the step names what the model saw there")
        let dialog = OpenPopup(name: "Update", frame: menu.frame)
        isForTheList = await opens("New", dialog, "")
        XCTAssertFalse(isForTheList, "nobody reckons with a dialog")
        isForTheList = await opens("New", dialog, "Dashed")
        XCTAssertTrue(isForTheList)
        app.popups = []
        app.remove("Dashed")
        let w = app.watch()
        XCTAssertFalse(w.isForWhatIsThereNow(spot, called: ""), "no step has done anything")
    }

    /// "Character…" asks for a dialog, so the points that come after it in the same reply are for what is in there.
    func testPointsAfterACommandThatAsksForMoreAreForItsDialog() async {
        let slide = App.button("Slide 1", 100, 100, w: 300, h: 300, role: "TextArea"), frame = CGRect(x: 200, y: 200, width: 300, height: 200)
        let tab = App.button("Font Effects", 220, 220, popup: true), color = App.button("Colour", 220, 300, popup: true)
        app.set(slide)
        let w = app.watch(), first = CGPoint(x: 230, y: 230), second = CGPoint(x: 230, y: 310)
        press(w)
        w.dialogAsks()
        app.in(700) {
            self.app.popups = [OpenPopup(name: "Character", frame: frame)]
            self.app.set(slide, tab, color)
        }
        await w.effect()
        var isForIt = await w.isForDialogAskedFor(first)
        XCTAssertTrue(isForIt)
        XCTAssertEqual(w.control(at: first)?.title, "Font Effects")
        press(w)
        isForIt = await w.isForDialogAskedFor(second)
        XCTAssertTrue(isForIt, "it is still the same dialog")
        XCTAssertEqual(w.control(at: second)?.title, "Colour")
        press(w)
        app.popups = []
        app.set(slide)
        _ = await w.settle()
        isForIt = await w.isForDialogAskedFor(first)
        XCTAssertFalse(isForIt, "it has closed")
        press(w)
        app.popups = [OpenPopup(name: "Keep the format?", frame: frame)]
        app.set(slide, App.button("Keep", 220, 220, popup: true))
        _ = await w.settle()
        isForIt = await w.isForDialogAskedFor(first)
        XCTAssertFalse(isForIt, "nobody asked for this one")
    }

    func testAPointInADialogThatIsClosedByNowIsForWhatLayBehindIt() async {
        app.popups = [OpenPopup(name: "Color", frame: CGRect(x: 280, y: 100, width: 300, height: 300))]
        app.add(App.button("OK", 310, 150, popup: true))
        let w = app.watch(), spot = CGPoint(x: 350, y: 162)
        press(w, "OK")
        XCTAssertFalse(w.isForWhatIsThereNow(spot, called: ""), "it is still open")
        app.popups = []
        app.remove("OK")
        app.add(App.button("Slide 2", 310, 150))
        _ = await w.find("Slide 2", orLonger: false)
        XCTAssertTrue(w.isForWhatIsThereNow(spot, called: "") && w.isForWhatIsThereNow(spot, called: "Slide 2"))
        XCTAssertFalse(w.isForWhatIsThereNow(spot, called: "OK"), "it means the button of that dialog")
    }

    func testWordsThatHaveJustComeMayOnlyBeTheNameOfAControl() async {
        var w = afterAPress()
        app.in(200) { self.app.add(App.button("Width", 300, 300, role: "StaticText")) }
        app.in(500) { self.app.add(App.field("Width", 400, 300)) }
        var found = await find(w, "Width")
        XCTAssertEqual(found?.role, "TextField")
        w = app.watch()
        press(w, "New")
        app.in(200) { self.app.add(App.button("Newest first", 300, 400, role: "StaticText")) }
        assertIn(await took { found = await find(w, "Newest first") }, 700...1_000, "only words, and nothing else comes")
        XCTAssertEqual(found?.role, "StaticText")
    }

    func testStepsThatWaitedForAControlGoOnOnceUntilSomethingElseIsDone() async {
        let w = afterAPress()
        func comesAndGoes() async -> Bool {
            app.remove("Everyone")
            _ = await w.find("Everyone", orLonger: false)
            app.add(App.button("Everyone", 100, 240))
            _ = await w.isOutdated()
            return w.hasCome
        }
        var hasCome = await comesAndGoes()
        XCTAssertTrue(hasCome)
        w.goesOn()
        hasCome = await comesAndGoes()
        XCTAssertFalse(hasCome, "round and round")
        press(w, "Open")
        hasCome = await comesAndGoes()
        XCTAssertTrue(hasCome)
    }

    func testAControlThatIsThereIsFoundAtOnce() async {
        let w = app.watch()
        let ms = await took { let found = await find(w, "Open", first: true); XCTAssertEqual(found?.title, "Open") }
        XCTAssertLessThan(ms, 60)
    }

    func testAControlThatComesLaterIsWaitedForAndNoLonger() async {
        let w = afterAPress()
        app.in(300) { self.app.add(App.text("Preparing", 300, 160)) }
        app.in(700) { self.app.add(App.button("Export", 300, 200)) }
        assertIn(await took { let found = await find(w, "Export"); XCTAssertEqual(found?.title, "Export") }, 700...960)
    }

    func testWhenNothingMovesAnyMoreAControlThatIsNotThereIsGivenUp() async {
        let w = afterAPress()
        app.in(200) { self.app.add(App.text("All your files", 300, 160)) }
        assertIn(await took {
            let found = await w.find("Export", orLonger: false)
            guard case .none = found.pick else { return XCTFail("found something") }
            XCTAssertTrue(found.mayStillCome)
        }, 650...950)

        XCTAssertFalse(w.hasCome)
        app.add(App.button("Export", 300, 200, enabled: false))
        _ = await w.isOutdated()
        XCTAssertFalse(w.hasCome, "greyed out, it is not there yet")
        app.change("Export", enabled: true)
        _ = await w.isOutdated()
        XCTAssertTrue(w.hasCome)
        press(w)
        XCTAssertFalse(w.hasCome, "another step was taken, so nobody waits for it any more")
    }

    func testWhileSomethingTurnsTheAppIsAtWorkAndTheControlIsWaitedFor() async {
        let w = afterAPress()
        for i in 1..<42 { app.in(40 + i * 40) { self.app.picture = i } }
        app.in(1_700) { self.app.add(App.button("Export", 300, 200)) }
        let found = await find(w, "Export")
        XCTAssertEqual(found?.title, "Export")
    }

    func testAVideoThatWasPlayingAlreadySaysNothingAboutTheApp() async {
        for i in 1..<200 { app.at(i * 40) { self.app.picture = i } }
        await app.sleep(600)
        let w = afterAPress()
        assertIn(await took { let found = await w.find("Export", orLonger: false); XCTAssertTrue(found.mayStillCome) }, 400...900)
    }

    func testOfSeveralWithOneNameTheOneThatHasJustComeIsMeant() async {
        for i in 0..<3 { app.add(App.button("Reply", 600, 100 + i * 60)) }
        let w = afterAPress()
        app.in(100) { self.app.add(App.button("Reply", 600, 190)) }
        await w.effect()
        let found = await find(w, "Reply")
        XCTAssertEqual(found?.y, 190)
    }

    func testADoubleThatIsGoneAMomentLaterIsNoChoice() async {
        app.add(App.button("Edit", 300, 100))
        let w = app.watch()
        app.add(App.button("Edit", 300, 140))
        app.in(80) { self.app.nodes.removeLast() }
        let found = await find(w, "Edit")
        XCTAssertEqual(found?.y, 100)
        app.add(App.button("Edit", 300, 180))
        let two = await app.watch().find("Edit", orLonger: false)
        guard case .several(let rivals) = two.pick else { return XCTFail("one of two was taken") }
        XCTAssertEqual(rivals.count, 2)
    }

    func testAnOptionOfAListThatHasJustOpened() async {
        app.add(App.text("12", 500, 500), App.button("4 stars", 500, 540))
        let w = afterAPress()
        app.in(180) {
            for i in 10..<15 { self.app.add(App.button("January \(i)", 300, 100 + i * 24, role: "MenuItem", popup: true)) }
            for i in 1..<6 { self.app.add(App.button("\(i) guests", 500, 100 + i * 24, role: "MenuItem", popup: true)) }
        }
        let day = await find(w, "12"), guests = await find(w, "4")
        XCTAssertEqual(day?.title, "January 12", "the page has a 12 as well, but the list was just opened for this")
        XCTAssertEqual(guests?.title, "4 guests")
    }

    func testInADialogThatHasJustOpenedAFieldIsMeantAndNotTheWordsInFrontOfIt() async {
        let w = afterAPress()
        app.add(App.text("Width:", 300, 100, popup: true), App.field("Width:", 360, 100, popup: true), App.button("Width:", 600, 100, popup: true))
        let value = await find(w, "Width", role: TargetResolver.roleWithValue), button = await find(w, "Width", role: "button"), any = await find(w, "Width")
        XCTAssertEqual(value?.role, "TextField")
        XCTAssertEqual(button?.role, "Button")
        XCTAssertNil(any, "a field and a button of one name are a choice")
    }

    func testWhatComesUpWhileTypingIsNotMeant() async {
        app.add(App.button("Search", 500, 40), App.field("Find", 100, 40))
        let w = app.watch()
        press(w, "Find", .nothing)
        app.add(App.button("Search engines", 100, 70, popup: true), App.button("Search party", 100, 94, popup: true))
        let found = await find(w, "Search")
        XCTAssertEqual(found?.title, "Search")
    }

    func testALongerNameIsTakenOnlyOnceTheVeryNameCanNoLongerCome() async {
        let w = afterAPress()
        app.in(60) { self.app.add(App.button("Bold italic", 300, 100)) }
        app.in(170) { self.app.add(App.button("Bold", 300, 130)) }
        let found = await find(w, "Bold", first: true)
        XCTAssertEqual(found?.title, "Bold", "the user said \"bold\", so a longer name would do as well")
    }

    func testWhatHasJustComeMayBeCalledSomethingLongerAndWhatWasThereMayNot() async {
        app.add(App.button("Options for Rome, Italy", 700, 100))
        let w = afterAPress()
        app.in(120) { self.app.add(App.button("Options for Oslo, Norway", 700, 140)) }
        let oslo = await find(w, "Options for Oslo"), rome = await find(w, "Options for Rome")
        XCTAssertEqual(oslo?.title, "Options for Oslo, Norway")
        XCTAssertNil(rome, "the model had that name in front of it and chose another one")
    }

    func testAControlThatSlidesInIsPressedOnlyOnceItStands() async {
        let w = afterAPress()
        for i in 0...10 { app.in(100 + i * 60) { self.app.remove("Share"); self.app.add(App.button("Share", 300, 400 - i * 20)) } }
        let found = await find(w, "Share")
        XCTAssertEqual(found?.y, 200)
    }

    func testAGreyedOutControlIsWaitedForAndNothingElseTakesItsPlace() async {
        app.add(App.button("Send", 300, 100, enabled: false), App.button("Send later", 400, 100))
        let w = afterAPress()
        app.in(900) { self.app.change("Send", enabled: true) }
        let found = await find(w, "Send")
        XCTAssertEqual(found?.title, "Send")
        app.change("Send", enabled: false)
        await app.sleep(150)
        assertIn(await took {
            guard case .greyedOut(let grey) = await w.find("Send", orLonger: true).pick else { return XCTFail("something was taken") }
            XCTAssertEqual(grey.title, "Send")
        }, ScreenWatch.nameMs...ScreenWatch.nameMs + 200)
    }

    func testPausingEndsEveryWait() async {
        var paused = false
        let w = afterAPress { paused }
        app.in(200) { paused = true }
        assertIn(await took { _ = await find(w, "Export") }, 200...380)
    }

    func testAControlTheModelSawMayTurnUpAgain() async {
        let w = afterAPress()
        var tries = 0
        app.in(300) { self.app.add(App.text("Loading", 300, 300)) }
        let found = await w.waitUntilReady { tries += 1; return self.app.nowMs > 1_450 ? .ready(self.app.nodes[1].node) : .refused("gone") }
        guard case .ready = found else { return XCTFail("given up after \(tries) tries") }
        let gone = await w.waitUntilReady { .refused("gone") }
        guard case .refused = gone else { return XCTFail() }
    }

    // MARK: What a press does

    func testTheNextStepStartsOnceThePressShows() async {
        let w = app.watch()
        press(w, "New")
        app.in(300) { self.app.add(App.button("Blank page", 10, 60)) }
        assertIn(await took { await w.effect() }, 300...500)
        XCTAssertEqual(w.answered, true)
    }

    func testAPressThatShowsNothingDoesNotHoldUpForLong() async {
        let w = app.watch()
        press(w, "New")
        assertIn(await took { await w.effect() }, 1_150...1_380)
        XCTAssertEqual(w.answered, false)
        press(w, "New")
        assertIn(await took { await w.effect(next: node(w, "Open")) }, ScreenWatch.knownNextMs...ScreenWatch.knownNextMs + 100, "the next button is known and in its place")
        press(w, "New")
        assertIn(await took { await w.effect(next: node(w, "New")) }, 1_150...1_380, "the same button again: \"Next\", \"Next\"")
        press(w, nil, .nothing)
        let ms = await took { await w.effect() }
        XCTAssertEqual(ms, 0)
    }

    /// As with the tabs of a page: what was pressed is out of view, and the page answers at once.
    func testAnAnswerAtOnceIsSeenAfterScrollingToTheControl() async {
        func scrollsAndPresses(_ answers: Bool) async -> (rest: RestOutcome, ms: Int) {
            app = ScriptedApp()
            app.hasPage = true
            app.set((1...6).map { App.button("Row \($0)", 10, $0 * 40) } + [App.button("Form", 10, -300)])
            let w = app.watch(), form = node(w, "Form")!
            _ = await w.waitUntilReady {
                self.app.set((1...6).map { App.button("Row \($0)", 10, $0 * 40 + 340) } + [App.button("Form", 10, 40)])
                self.app.scrolledAt = self.app.nowMs + 1
                return .ready(form)
            }
            w.beforeInput(.change, pressed: node(w, "Form"), byPress: true)
            if answers { app.set([App.button("Form", 10, 40), App.field("First name", 10, 100), App.field("Last name", 10, 140), App.button("Send", 10, 180)]) }
            w.afterInput()
            let start = app.nowMs, rest = await w.settle()
            return (rest, app.nowMs - start)
        }
        let answered = await scrollsAndPresses(true), nothing = await scrollsAndPresses(false)
        XCTAssertEqual(answered.rest.end, .still)
        XCTAssertLessThan(answered.ms, 300)
        XCTAssertEqual(nothing.rest.end, .nothingChanged, "scrolling alone is no answer")
        XCTAssertGreaterThanOrEqual(nothing.ms, RestWatch.noChangeMs)
    }

    func testWhatOnlyTheEyeCanSeeCountsOnceItIsAtRest() async {
        let w = app.watch()
        press(w)
        app.in(100) { self.app.picture = 1 }
        app.in(200) { self.app.picture = 2 }
        assertIn(await took { await w.effect() }, 300...560)
    }

    func testAButtonThatLightsUpUnderThePointerHasDoneNothingYet() async {
        app.add(App.button("Draw", 300, 200, w: 90, h: 90))
        let w = app.watch()
        press(w, "Draw")
        app.in(30) { self.app.picture = 1 }
        let ms = await took { await w.effect() }
        XCTAssertGreaterThan(ms, 1_100)
    }

    func testAnAppThatStartsIsWaitedFor() async {
        let w = app.watch()
        press(w, nil, .window)
        app.in(2_000) { self.app.app = 9; self.app.title = "Paint is starting"; self.app.set([]) }
        app.in(2_600) { self.app.title = "Paint"; self.app.set(App.button("Brush", 10, 10), App.button("Fill", 10, 40)) }
        assertIn(await took { await w.settle() }, 2_600...3_200)
        XCTAssertEqual(w.now?.elements.count, 2)
    }

    // MARK: Before the next look

    func testTheNextLookComesSoonAfterTheScreenIsAtRest() async {
        let w = app.watch()
        press(w, "New")
        app.in(150) { self.app.add(App.button("Blank page", 10, 60)) }
        app.in(210) { self.app.add(App.button("From template", 10, 90)) }
        assertIn(await took { await w.settle() }, 290...560)
        XCTAssertTrue(names(w).contains("From template"))
    }

    private func inPage(_ nodes: [App.Node]) -> [App.Node] { nodes.map { var one = $0; one.inPage = true; return one } }

    func testAPageThatHasEmptiedIsStillLoading() async {
        app.hasPage = true
        app.set((0..<6).map { inPage([App.button("Product \($0)", 100, 100 + $0 * 40)])[0] })
        let w = app.watch()
        press(w, "Product 3")
        app.in(100) { self.app.set([]); self.app.title = "Product 1" }
        app.in(1_500) { self.app.set(self.inPage([App.button("Add to basket", 100, 200)])) }
        assertIn(await took { await w.settle() }, 1_500...1_900)
        XCTAssertTrue(names(w).contains("Add to basket"))
    }

    /// `emptyMs`: how long the list is empty until the shorter one is there. nil: it is shorter at once.
    func testAFilterHasAnsweredOnceItsShorterListIsThere() async {
        for (emptyMs, range) in [(nil, 30...300), (130, 160...420), (430, 460...700), (1_200, 1_230...1_500)] as [(Int?, ClosedRange<Int>)] {
            app = ScriptedApp()
            app.hasPage = true
            func rows(_ from: Int, up: Int = 0) -> [App.Node] {
                inPage((from...7).flatMap { [App.text("\($0)0:00 to \($0)2:00", 300, 100 + $0 * 40 - up), App.button("Select \($0)0:00", 800, 100 + $0 * 40 - up)] })
            }
            let around = [App.button("Flights", 20, 10, role: "RadioButton/TabButton")]
            app.set(around + inPage([App.box("Direct only", 60, 100)]) + rows(1))
            let w = app.watch()
            press(w, "Direct only")
            app.in(20) { self.app.change("Direct only", value: "on") }
            if emptyMs != nil { app.in(30) { self.app.nodes.removeAll { $0.node.x >= 300 } } }
            // Nothing in the shorter list is new: all of it was in the long one.
            app.in(30 + (emptyMs ?? 0)) { self.app.nodes.removeAll { $0.node.x >= 300 }; self.app.nodes += rows(5, up: 160) }
            assertIn(await took { await w.settle() }, range, "empty for \(emptyMs ?? 0) ms")
            XCTAssertEqual(names(w).filter { $0.hasPrefix("Select") }.count, 3)
        }
    }

    func testWhatChangesAroundAPageIsNoAnswerFromThePage() async {
        app.hasPage = true
        let tab = { (title: String) in App.button(title, 20, 10, w: 160, role: "RadioButton/TabButton") }
        app.set([tab("Table for four"), App.button("Update the browser", 900, 40)] + inPage([App.button("Book", 400, 300)]))
        let w = app.watch()
        press(w, "Book")
        app.in(40) { self.app.set([tab("Table for four, loading")] + self.inPage([App.button("Book", 400, 300)])) }
        app.in(450) { self.app.set([tab("Table for four")] + self.inPage([App.text("You are booked in", 400, 200)])) }
        assertIn(await took { await w.settle() }, 450...700)
        XCTAssertTrue(names(w).contains("You are booked in"))
    }

    func testABoxThatOnlyShowsItsTickHasAnswered() async {
        app.hasPage = true
        app.set(inPage((1...5).map { App.box("Option \($0)", 60, 100 + $0 * 30) }))
        let w = app.watch()
        press(w, "Option 3")
        app.in(20) { self.app.change("Option 3", value: "on") }
        let ms = await took { await w.settle() }
        XCTAssertLessThan(ms, 300)
    }

    func testAMenuIsMoreThanWasThereAndAnotherPageIsNot() async {
        app.add(App.button("Open menu", 10, 60), App.button("Search", 10, 90))
        let w = app.watch()
        press(w, "Open menu")
        app.in(60) {
            self.app.remove("Open menu")
            self.app.add(App.button("Close menu", 10, 60), App.button("Rename", 10, 120), App.button("Delete", 10, 150))
        }
        _ = await w.settle()
        XCTAssertTrue(w.broughtMore)
        press(w, "Rename")
        app.in(60) { self.app.remove("Rename"); self.app.remove("Delete") }
        _ = await w.settle()
        XCTAssertFalse(w.broughtMore, "it has closed")
        press(w, "Search")
        app.in(60) { self.app.set((0..<5).map { App.button("Result \($0)", 100, 100 + $0 * 40) }) }
        _ = await w.settle()
        XCTAssertFalse(w.broughtMore, "another page")
        press(w, "Result 1")
        app.in(60) { self.app.title = "Result 1"; self.app.add(App.button("Back", 10, 10)) }
        _ = await w.settle()
        XCTAssertFalse(w.broughtMore, "another window")
    }

    /// Straight from one open menu to the next one. The first closes with all it held, and the page is there as before.
    func testTheNextMenuTakesThePlaceOfTheOneBeforeIt() async {
        let first = ["Save", "Print", "Share", "Export"], second = ["Undo", "Copy", "Paste"]
        for looksBetween in [false, true] {
            app.set(App.button("File", 10, 60), App.button("Edit", 100, 60), App.button("Search", 10, 700), App.button("Help", 100, 700))
            let w = app.watch()
            press(w, "File")
            app.in(60) { for (i, name) in first.enumerated() { self.app.add(App.button(name, 10, 90 + i * 30)) } }
            _ = await w.settle()
            XCTAssertTrue(w.broughtMore)
            if looksBetween { w.show(app.snapshot(), limit: 120) }
            press(w, "Edit")
            app.in(60) {
                for name in first { self.app.remove(name) }
                for (i, name) in second.enumerated() { self.app.add(App.button(name, 100, 90 + i * 30)) }
            }
            _ = await w.settle()
            XCTAssertTrue(w.broughtMore, "looks between: \(looksBetween)")
            if looksBetween { w.show(app.snapshot(), limit: 120) }
            press(w, "Copy")
            app.in(60) { self.app.set((0..<5).map { App.button("Result \($0)", 100, 100 + $0 * 40) }) }
            _ = await w.settle()
            XCTAssertFalse(w.broughtMore, "another page, looks between: \(looksBetween)")
        }
    }

    /// A day chosen in a calendar closes it, and what comes then does not need the pointer.
    func testWhatWasChosenInAMenuIsNoOtherMenu() async {
        app.set(App.button("Date", 10, 60), App.button("Search", 10, 700), App.button("Help", 100, 700))
        let w = app.watch()
        press(w, "Date")
        app.in(60) { for day in 1...5 { self.app.add(App.button("\(day) June", 10, 90 + day * 30)) } }
        _ = await w.settle()
        XCTAssertTrue(w.broughtMore)
        w.show(app.snapshot(), limit: 120)
        press(w, "3 June")
        app.in(60) {
            for day in 1...5 { self.app.remove("\(day) June") }
            self.app.add(App.button("Clear the date", 200, 60))
        }
        _ = await w.settle()
        XCTAssertFalse(w.broughtMore)
    }

    func testWhatAnUnfinishedReadingLeavesOutIsNotTakenForGone() async {
        app.set((0..<6).map { App.button("Row \($0)", 10, 60 + $0 * 40) })
        let w = app.watch()
        press(w, "Row 0")
        app.in(60) {
            for row in 2..<6 { self.app.remove("Row \(row)") }
            self.app.add(App.button("Rename", 200, 60), App.button("Delete", 200, 90))
            self.app.isPartial = true
        }
        _ = await w.settle()
        XCTAssertTrue(w.broughtMore)
    }

    func testAMenuThatClosesIsHalfAnAnswer() async {
        app.add(App.button("Delete note", 300, 100, role: "MenuItem", popup: true))
        let w = afterAPress()
        app.in(60) { self.app.remove("Delete note") }
        app.in(330) { self.app.add(App.text("Delete this note?", 400, 300), App.button("Yes", 400, 340)) }
        assertIn(await took { await w.settle() }, 330...680)
        XCTAssertTrue(names(w).contains("Delete this note?"))
    }

    func testWithoutAnyChangeTheLookComesAfterAMoment() async {
        let w = app.watch()
        press(w, "New")
        assertIn(await took { await w.settle() }, RestWatch.noChangeMs...RestWatch.noChangeMs + 150)
        XCTAssertEqual(w.answered, false)
        press(w, nil, .nothing)
        let ms = await took { await w.settle(isEnd: true) }
        XCTAssertLessThan(ms, 400, "keys that copy show nothing")
    }

    func testAtTheEndAnAnswerThatTakesASecondIsWaitedFor() async {
        let w = app.watch()
        press(w, "New")
        app.in(1_200) { self.app.add(App.button("Try again", 300, 300)) }
        assertIn(await took { await w.settle(isEnd: true) }, 1_200...1_560)
        XCTAssertTrue(names(w).contains("Try again"))
        press(w, "New")
        assertIn(await took { await w.settle(isEnd: true) }, RestWatch.lastAnswerMs...RestWatch.lastAnswerMs + 200, "and no longer than that")
    }

    func testAListThatThePressBeforeHasOpenedIsKnownToBeOpen() async {
        app.set(App.button("Size", 100, 100), App.button("Colour", 100, 200))
        let w = app.watch()
        press(w, "Size")
        app.add(App.button("Large", 100, 130))
        await w.effect()
        press(w, "Size", .nothing)
        let size = app.nodes[0].node
        XCTAssertEqual(w.namesBeforeOpening(size)?["\(size.role)\u{1F}Size"], 1)
        XCTAssertNil(w.namesBeforeOpening(size)?["\(size.role)\u{1F}Large"], "that has come with the press")
        XCTAssertNil(w.namesBeforeOpening(app.nodes[1].node), "another control")
        press(w, "Colour", .nothing)
        XCTAssertNil(w.namesBeforeOpening(size), "the press before that")
    }

    /// The menu of the step before fades, or the button gets a mark around it: the page has not saved yet.
    func testAtTheEndSomethingThatOnlyMovesInThePictureIsNoAnswerYet() async {
        app.set(App.button("Save", 300, 400), App.button("Cancel", 200, 400))
        let w = app.watch()
        press(w, "Save")
        app.in(40) { self.app.picture += 1 }
        app.in(400) { self.app.add(App.text("That time is taken", 300, 300)) }
        assertIn(await took { await w.settle(isEnd: true) }, 400...760)
        XCTAssertTrue(names(w).contains("That time is taken"))
        press(w, "Save")
        app.in(40) { self.app.picture += 1 }
        let next = await took { await w.settle() }
        XCTAssertLessThan(next, 500, "before the next look, a turn follows that sees what is late")
        press(w, "Save")
        app.in(40) { self.app.picture += 1 }
        assertIn(await took { await w.settle(isEnd: true) }, RestWatch.lastAnswerMs...RestWatch.lastAnswerMs + 200, "nothing more comes")
        XCTAssertNotEqual(w.answered, false, "it is no missed press either: the picture did change")
    }

    func testAtTheEndThePictureIsEnoughWhereTheAppListsNothing() async {
        app.set(App.button("Close", 10, 10))
        let w = app.watch()
        w.beforeInput(.change, at: CGPoint(x: 600, y: 500), byPress: true)
        w.afterInput()
        app.in(40) { self.app.picture += 1 }
        let ms = await took { await w.settle(isEnd: true) }
        XCTAssertLessThan(ms, 500)
    }

    func testAPauseThatNobodyAskedForEndsWhenItsReasonDoes() async {
        var w = afterAPress(), hasCome = false
        app.in(1_400) { [app = app!] in app.add(App.button("Continue", 300, 300)) }
        var ms = await took { hasCome = await w.awaitSomething(atMostMs: 5_000) }
        XCTAssertTrue((1_400...1_800).contains(ms), "\(ms) ms")
        XCTAssertTrue(hasCome)
        w = afterAPress()
        ms = await took { hasCome = await w.awaitSomething(atMostMs: 3_000) }
        XCTAssertTrue((2_800...3_300).contains(ms), "\(ms) ms")
        XCTAssertFalse(hasCome)
    }

    func testAtTheEndADialogThatIsGreyedOutIsNoAnswerYet() async {
        app.title = "Export image"
        app.set(App.field("Name:", 100, 100, value: "cat.png"), App.button("Export", 300, 400), App.button("Cancel", 200, 400))
        let w = app.watch()
        press(w, "Export")
        app.in(60) { for name in ["Name:", "Export", "Cancel"] { self.app.change(name, enabled: false) } }
        app.in(640) { self.app.add(App.text("Export image as PNG", 400, 100), App.button("Save defaults", 400, 200)) }
        assertIn(await took { await w.settle(isEnd: true) }, 640...1_000)
        XCTAssertTrue(names(w).contains("Save defaults"))
    }

    func testAtTheEndTheWindowBehindAClosedDialogIsNoAnswerYet() async {
        var page = app.nodes
        let w = app.watch()
        func saveInTheDialog(_ comes: @escaping @MainActor () -> Void) async -> Int {
            app.title = "Save as"
            app.set(App.field("Name:", 100, 100, value: "letter"), App.button("Save", 300, 400))
            w.show(app.snapshot(), limit: 120)
            press(w, "Save")
            let behind = page
            app.in(80) { self.app.title = "Window"; self.app.set(behind) }
            app.in(700, comes)
            return await took { await w.settle(isEnd: true) }
        }
        assertIn(await saveInTheDialog { self.app.title = "Keep the format?"; self.app.set(App.button("Keep", 300, 400), App.button("Change", 200, 400)) }, 700...1_060)
        XCTAssertEqual(w.now?.windowTitle, "Keep the format?")
        app.title = "Window"
        app.set(page)
        w.show(app.snapshot(), limit: 120)
        assertIn(await saveInTheDialog {}, RestWatch.lastAnswerMs...RestWatch.lastAnswerMs + 200, "nothing more comes")
        page.append(App.text("letter was saved", 10, 740))
        let ms = await saveInTheDialog {}
        XCTAssertLessThan(ms, 500, "the window says what came of it")
    }

    func testWhatBensonWroteItselfIsNoAnswerToTheNextPress() async {
        app.add(App.field("Name:", 100, 100, value: "cat.png"), App.button("Export", 500, 400))
        let w = app.watch()
        app.change("Name:", value: "dog.png")
        w.learn(node(w, "Name:")!, holds: "dog.png")
        press(w, "Export")
        app.in(700) { self.app.add(App.button("Save defaults", 400, 300)) }
        assertIn(await took { await w.settle(isEnd: true) }, 700...1_060)
        XCTAssertTrue(w.receipt(app.snapshot()).contains("dog.png"), "the model is still told")
    }

    // MARK: While the model thinks

    private func outdated(_ watch: ScreenWatch, within ms: Int) async -> Bool {
        let end = app.nowMs + ms
        let task = Task { @MainActor in await watch.becomesOutdated() }
        while app.nowMs < end { await app.sleep(10); await Task.yield() }
        task.cancel()
        return await task.value
    }

    func testADialogThatOpensMakesTheAnswerUseless() async {
        let w = app.watch()
        app.in(500) { self.app.add(App.button("Restart now", 400, 300)); self.app.popups = [OpenPopup(name: "Update", frame: CGRect(x: 300, y: 200, width: 300, height: 200))] }
        let changed = await outdated(w, within: 3_000)
        XCTAssertTrue(changed)
    }

    func testAClockThatTicksDoesNot() async {
        app.add(App.text("10:00:00", 900, 10))
        for i in 1..<20 { app.at(i * 400) { self.app.nodes[2] = App.text("10:00:0\(i % 10)", 900, 10); self.app.picture = i } }
        let w = app.watch()
        let changed = await outdated(w, within: 3_000)
        XCTAssertFalse(changed)
        XCTAssertFalse(w.receipt(app.snapshot()).contains("10:00"), "and it is no news either")
    }

    func testAControlThatWasWaitedForEndsTheWaitForTheAnswer() async {
        let w = afterAPress()
        _ = await w.find("Export", orLonger: false)
        w.show(app.snapshot(), limit: 120)
        let before = w.hasCome
        XCTAssertFalse(before)
        app.in(400) { self.app.add(App.button("Export", 300, 200)) }
        let changed = await outdated(w, within: 2_000)
        XCTAssertTrue(changed)
    }

    /// The sign in front of a terminal's name turns while something runs in it, and the model was given that name cut off at its end.
    func testAControlWhoseNameChangesByItselfIsFound() async {
        for (asked, one, other) in [
            ("\u{2802} Fix the men\u{2026}", "\u{2802}", "\u{2810}"), ("\u{B7} Fix the men\u{2026}", "\u{B7}", "*"), ("\u{B7} Fix the menu", "\u{B7}", "*")
        ] {
            app = ScriptedApp()
            func tab(_ i: Int) -> App.Node { App.button("\(i % 2 == 0 ? one : other) Fix the menu", 300, 40, role: "Tab") }
            app.set(tab(0), App.button("Notes", 500, 40, role: "Tab"))
            for i in 1..<60 { app.in(i * 30) { self.app.nodes[0] = tab(i) } }
            let w = app.watch()
            var found: AXNodeSnapshot?
            let ms = await took { found = await find(w, asked, first: true) }
            XCTAssertEqual(found?.x, 300, asked)
            XCTAssertLessThan(ms, 500, asked)
        }
    }

    // MARK: What the model is told

    func testWordsOnACardAreNotTheEntryOfTheListThatIsOpening() async {
        let card = [App.button("Slow search", 100, 100, w: 200, h: 60, role: "Link"), App.text("Priya", 110, 130), App.button("Assignee", 500, 100, role: "ComboBox", value: "Nobody")]
        app.set(card)
        let w = app.watch(), box = app.snapshot().elements[1]
        w.beforeInput(.change, pressed: box, byPress: true)
        app.in(200) { [app = app!] in
            app.set(card + [App.button("Priya", 500, 130, role: "MenuItem", popup: true), App.button("Tom", 500, 160, role: "MenuItem", popup: true)])
            app.popups = [OpenPopup(name: "", frame: CGRect(x: 500, y: 125, width: 100, height: 70))]
        }
        w.afterInput()
        guard case .one(let match, _) = await w.find("Priya", orLonger: false).pick else { return XCTFail("nothing") }
        XCTAssertEqual(match.node.role, "MenuItem")
        // The page has closed the list again: nothing is pressed, and the model looks. Without a list, the card is meant.
        app.set(card)
        app.popups = []
        w.beforeInput(.change, pressed: box, byPress: true)
        w.afterInput()
        guard case .none = await w.find("Priya", orLonger: false).pick else { return XCTFail("the card was taken") }
        w.show(app.snapshot(), limit: 120)
        XCTAssertFalse(w.hasCome, "and the step that was left does not go on with the card")
        guard case .one(let card, _) = await app.watch().find("Priya", orLonger: true).pick else { return XCTFail("nothing") }
        XCTAssertEqual(card.node.title, "Slow search")
    }

    // MARK: A click with words

    func testAClickThatNamesTheNextOneInTheListIsNotTakenUnlessItIsMeant() {
        app.set(App.button("Pine desk, 90 euros", 100, 100), App.button("Oak desk, 140 euros", 100, 200))
        let w = app.watch(), pine = CGPoint(x: 140, y: 112)
        XCTAssertEqual(w.doubt(aClickAt: pine, called: "Open the Oak desk"), "not clicked: \"Pine desk, 90 euros\" is at that spot, and not what you called it. Press \"Oak desk, 140 euros\" by its name if that is the one")
        XCTAssertNil(w.doubt(aClickAt: pine, called: "Open the Oak desk"), "asked for once more, so it is meant like that")
        XCTAssertNil(w.doubt(aClickAt: CGPoint(x: 600, y: 600), called: "Open the Oak desk"))
        for (words, there, other) in [
            ("Remove Oak desk", "Remove", "Oak desk"), ("The first result", "Pine desk", "Oak desk"), ("Pine desk", "Pine desk, 90 euros", "Oak desk, 140 euros"), ("", "Pine desk", "Oak desk")
        ] {
            app.set(App.button(there, 100, 100), App.button(other, 100, 200))
            XCTAssertNil(app.watch().doubt(aClickAt: pine, called: words), "\(words): \(there)")
        }
    }

    // MARK: Writing

    func testAfterAClickOnNoControlAKeyboardThatTakesTextIsEnough() async {
        for (takes, within) in [(true, 300...420), (nil, ScreenWatch.effectMs...1_400)] as [(Bool?, ClosedRange<Int>)] {
            app = ScriptedApp()
            app.keyboardTakes = takes
            let w = app.watch()
            press(w)
            assertIn(await took { await w.effect(typesNext: true) }, within)
            XCTAssertEqual(w.isAtCursor, takes == true)
        }
        app = ScriptedApp()
        app.keyboardTakes = true
        let w = afterAPress()
        assertIn(await took { await w.effect(typesNext: true) }, ScreenWatch.effectMs...1_400, "a button that was pressed has something to bring")
        XCTAssertFalse(w.isAtCursor)
    }

    /// It is no text field, so an app need not tell of it.
    func testAPressOnANumberFieldOnlyPutsTheCursorUnlessItChangesTheNumber() async {
        for (takes, changes, within, isAtCursor) in [
            (true, false, 300...420, true), (nil, false, 300...420, true), (false, false, ScreenWatch.effectMs...1_400, false), (true, true, 60...299, false),
        ] as [(Bool?, Bool, ClosedRange<Int>, Bool)] {
            app = ScriptedApp()
            app.keyboardTakes = takes
            app.set(App.button("Copies", 100, 100, role: "Incrementor", value: "1"))
            let w = app.watch()
            press(w, "Copies")
            if changes { app.in(60) { self.app.change("Copies", value: "2") } }
            assertIn(await took { await w.effect(typesNext: true) }, within)
            XCTAssertEqual(w.isAtCursor, isAtCursor)
        }
    }

    /// The picture of the test changes at 300, 200. A date was typed at a list that takes no text while a bubble closed.
    func testABubbleThatClosesMeanwhileIsNoTextThatWasTaken() async {
        for isItsPlace in [true, false] {
            app = ScriptedApp()
            app.set(App.button("Reload", 20, 20), App.button("Date", 100, 300), App.text("Update the browser", 300, 190, popup: true))
            app.popups = [OpenPopup(name: "", frame: CGRect(x: isItsPlace ? 280 : 700, y: 180, width: 200, height: 120))]
            let w = app.watch()
            w.beforeTyping()
            app.in(100) { self.app.remove("Update the browser"); self.app.popups = []; self.app.picture = 3 }
            let took = await w.tookText()
            XCTAssertEqual(took, !isItsPlace)
        }
    }

    func testTextThatChangedNothingWentNowhere() async {
        var w = app.watch()
        w.beforeTyping()
        var isTaken = true
        assertIn(await took { isTaken = await w.tookText() }, RestWatch.noChangeMs...800)
        XCTAssertFalse(isTaken)

        w.beforeTyping()
        app.in(100) { [app] in app!.picture = 1 }
        assertIn(await took { isTaken = await w.tookText() }, 0...300)
        XCTAssertTrue(isTaken, "a canvas shows it in its picture only")

        app = ScriptedApp()
        w = app.watch()
        w.beforeTyping()
        app.in(100) { [app] in app!.add(App.text("Our plan", 100, 300)) }
        isTaken = await w.tookText()
        XCTAssertTrue(isTaken)

        app = ScriptedApp()
        w = app.watch()
        app.keyboardTakes = true
        w.beforeTyping()
        assertIn(await took { isTaken = await w.tookText() }, 0...50)
        XCTAssertTrue(isTaken, "a field that has the keyboard took it")
    }

    // MARK: The document's file

    func testTheFileSaysWhenTheDocumentIsSaved() async {
        app.document = OpenDocument(path: "/Users/anna/plan.txt", written: Date(timeIntervalSince1970: 1_000), size: 10)
        let w = app.watch()
        XCTAssertEqual(w.document?.name, "plan.txt")
        XCTAssertFalse(w.isSaved)

        press(w)
        app.in(300) { [app] in app!.saves() }
        assertIn(await took { await w.settle(isEnd: true, saves: true) }, 300...600)
        XCTAssertTrue(w.isSaved)

        w.show(app.snapshot(), limit: 120)
        XCTAssertFalse(w.isSaved, "not since this look")
        press(w)
        app.in(100) { [app] in app!.picture = 1 }
        assertIn(await took { await w.settle(saves: true) }, RestWatch.lastAnswerMs...RestWatch.lastAnswerMs + 400, "an icon that lights up does not say that the file was saved")

        press(w)
        app.in(200) { [app] in app!.add(App.button("Keep the format", 300, 300)) }
        let ms = await took { await w.settle(saves: true) }
        XCTAssertLessThan(ms, 600, "a question comes before the file")
    }

    func testAFileIsSavedWhenItChangesOrIsNewerThanTheLook() throws {
        let look = Date(timeIntervalSince1970: 5_000)
        func file(_ name: String = "a.txt", at seconds: Double = 1_000, size: Int64 = 10) -> OpenDocument { OpenDocument(path: "/x/\(name)", written: Date(timeIntervalSince1970: seconds), size: size) }
        XCTAssertFalse(file().isSaved(since: file(), lookedAt: look))
        XCTAssertTrue(file(at: 1_001).isSaved(since: file(), lookedAt: look), "a clock that is behind does not matter")
        XCTAssertTrue(file(size: 11).isSaved(since: file(), lookedAt: look))
        XCTAssertFalse(file("b.txt").isSaved(since: file(), lookedAt: look), "only another document in front")
        XCTAssertTrue(file("b.txt", at: 5_001).isSaved(since: file(), lookedAt: look), "saved under a new name")
        XCTAssertTrue(file(at: 5_001).isSaved(since: nil, lookedAt: look), "it has only just got its name")

        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("open-document-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder.appendingPathComponent("letter.rtfd"), withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        let note = folder.appendingPathComponent("my note.txt")
        try Data("one".utf8).write(to: note)
        let first = try XCTUnwrap(OpenDocument(address: note.absoluteString))
        XCTAssertEqual(first.name, "my note.txt")
        XCTAssertEqual(OpenDocument(path: note.path), first)
        try Data("three".utf8).write(to: note)
        XCTAssertEqual(OpenDocument(path: note.path)?.isSaved(since: first, lookedAt: Date()), true)
        XCTAssertNil(OpenDocument(path: folder.path), "the Finder shows a folder in its window, which nobody saves")
        XCTAssertNotNil(OpenDocument(address: folder.appendingPathComponent("letter.rtfd") as Any), "some documents are folders on disk")
        XCTAssertNil(OpenDocument(address: "https://example.com/a.txt"))
        XCTAssertNil(OpenDocument(address: "file:///no/such/file.txt"))
        XCTAssertNil(OpenDocument(address: nil))
    }

    func testAMessageThatWentAwayAgainIsStillTold() async {
        let w = app.watch()
        press(w, "New")
        app.in(100) { self.app.add(App.text("Saved to Documents", 300, 700), App.button("Done", 300, 300)) }
        app.in(260) { self.app.remove("Saved to Documents") }
        await w.effect()
        await w.settle()
        let told = w.receipt(app.snapshot())
        XCTAssertTrue(told.hasPrefix(ScreenReceipt.heading), told)
        XCTAssertTrue(told.contains("appeared: 'Done'"), told)
        XCTAssertTrue(told.contains("appeared and went away again: 'Saved to Documents'"), told)
    }

    func testWhatHappenedBeforeADroppedAnswerIsToldWithTheNextOne() async {
        let w = app.watch()
        app.remove("New")
        w.show(app.snapshot(), limit: 120)
        app.add(App.button("Later", 300, 300))
        w.takeBack()
        let told = w.receipt(app.snapshot())
        XCTAssertTrue(told.contains("appeared: 'Later'") && told.contains("gone: 'New'"), told)
    }

    func testWhatASlowAppSaysNothingOfIsNotCalledGone() {
        app.add(App.button("Send", 10, 140))
        let w = app.watch()
        app.remove("New")
        app.add(App.button("Later", 300, 300))
        app.isPartial = true
        XCTAssertEqual(w.receipt(app.snapshot()), ScreenReceipt.heading + "appeared: 'Later'")
        XCTAssertTrue(app.snapshot().compactPromptSummary().contains(DesktopContextSnapshot.unfinishedLine))
        app.isPartial = false
        XCTAssertTrue(w.receipt(app.snapshot()).contains("gone: 'New'"))
        XCTAssertFalse(app.snapshot().compactPromptSummary().contains(DesktopContextSnapshot.unfinishedLine))
        app.set()
        XCTAssertFalse(w.receipt(app.snapshot()).contains("gone"), "an app that does not answer at all")
    }

    func testATitleThatIsAllThatChangedIsTold() {
        app.title = "\u{25CF} Notes"
        let w = app.watch()
        app.title = "Notes"
        XCTAssertEqual(w.receipt(app.snapshot()), ScreenReceipt.heading + "only the window's title: it was \"\u{25CF} Notes\" and is \"Notes\" now")
        app.add(App.button("Later", 300, 300))
        XCTAssertEqual(w.receipt(app.snapshot()), ScreenReceipt.heading + "appeared: 'Later'", "the window line in the list says the rest")
    }

    func testTheReceiptNamesWhatChangedInAFewWords() {
        app.add(App.box("Wrap lines", 10, 100), App.button("Send", 10, 140, enabled: false))
        let w = app.watch()
        XCTAssertEqual(w.receipt(app.snapshot()), ScreenReceipt.heading + "nothing yet")
        app.change("Wrap lines", value: "on")
        app.change("Send", enabled: true)
        for i in 0..<8 { app.add(App.text("Line \(i)", 300, 100 + i * 20)) }
        let told = w.receipt(app.snapshot())
        XCTAssertTrue(told.contains("'Line 5' and 2 more"), told)
        XCTAssertTrue(told.contains("changed: 'Wrap lines' is now on, 'Send' is now available"), told)
    }

    func testWhatWasNotReadForAnAnswerIsNotCalledNew() {
        let w = app.watch(), few = JarvisOrchestrator.lookLimit(isAnswer: true)
        w.show(app.snapshot().listing(atMost: 1), limit: few)
        XCTAssertEqual(w.receipt(app.snapshot()), ScreenReceipt.heading + "nothing yet", "'Open' was there all the time")
        w.show(app.snapshot(), limit: JarvisOrchestrator.lookLimit())
        app.add(App.button("Later", 300, 300))
        XCTAssertEqual(w.receipt(app.snapshot()), ScreenReceipt.heading + "appeared: 'Later'")
    }
}
