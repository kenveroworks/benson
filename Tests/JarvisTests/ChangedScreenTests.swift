import XCTest
@testable import JarvisCore

/// What a name means after an earlier step of the same reply, and what may not be pressed there yet (rules 2.5 to 2.9). The
/// same examples as in `ScreenWatchTests.cs`.
final class ChangedScreenTests: XCTestCase {
    private var nextID = 0

    private func node(
        _ title: String, _ role: String = "Button", value: String? = nil, x: Int = 10, y: Int = 10, w: Int = 100, h: Int = 24, enabled: Bool = true
    ) -> AXNodeSnapshot {
        nextID += 1
        return AXNodeSnapshot(id: nextID, role: role, title: title, value: value, x: x, y: y, w: w, h: h, isEnabled: enabled)
    }

    private func snapshot(
        _ nodes: [AXNodeSnapshot], texts: [AXNodeSnapshot] = [], further: [AXNodeSnapshot] = [], page: [AXNodeSnapshot]? = nil, popup: [AXNodeSnapshot] = [], popups: [OpenPopup] = []
    ) -> DesktopContextSnapshot {
        DesktopContextSnapshot(
            appName: "App", bundleID: "x", pid: 7, windowTitle: "Window", windowFrame: .zero, screenSize: .zero, elements: nodes, secureFieldRects: [], elapsedMs: 1,
            staticAnchors: texts, further: further, hasPage: page != nil, pageIDs: Set((page ?? []).map(\.id)), popupIDs: Set(popup.map(\.id)), popups: popups
        )
    }

    private func after(
        _ before: [AXNodeSnapshot], further: [AXNodeSnapshot] = [], _ now: [AXNodeSnapshot], texts: [AXNodeSnapshot] = [], page: [AXNodeSnapshot]? = nil,
        popup: [AXNodeSnapshot] = [], mayHaveOpened: Bool = true
    ) -> ChangedScreen {
        let was = ScreenDigest(snapshot(before, further: further))
        return ChangedScreen(now: snapshot(now, texts: texts, page: page, popup: popup), seen: was, before: was, mayHaveOpened: mayHaveOpened)
    }

    private func pressed(_ name: String, _ screen: ChangedScreen, near: String? = nil, orLonger: Bool = false) -> Int? {
        if case .one(let match, _) = screen.pick(label: name, near: near, orLonger: orLonger) { return match.node.id }
        return nil
    }

    // MARK: Which one

    /// The field holds what was typed into it, and the app suggests the same words under it.
    func testWordsUnderAFieldThatHoldsTheSame() {
        let field = AXNodeSnapshot(id: 1, role: "TextField", title: "Add a city", value: "Oslo, Norway", x: 200, y: 100, w: 300, h: 30)
        func text(_ y: Int) -> AXNodeSnapshot { AXNodeSnapshot(id: 9, role: "StaticText", title: "Oslo, Norway", value: nil, x: 206, y: y, w: 90, h: 18) }
        XCTAssertEqual(after([field], [field], texts: [text(105), text(150)]).wordsBesideField("Oslo, Norway")?.y, 150)
        XCTAssertNil(after([field], [field], texts: [text(105)]).wordsBesideField("Oslo, Norway"))
        XCTAssertNil(after([field], [field], texts: [text(150), text(190)]).wordsBesideField("Oslo, Norway"), "two are a choice")
        XCTAssertNil(after([field], [field], texts: [text(150)]).wordsBesideField("Oslo"))
        guard case .none = after([field], [field], texts: [text(150)]).pick(label: "Oslo, Norway", orLonger: true) else { return XCTFail("the field was taken") }
        guard case .one = after([field], [field]).pick(label: "Oslo, Norway", orLonger: true) else { return XCTFail("a field is known by what it holds") }
    }

    /// A program that works turns a small sign in front of its name, and the model has read the name with another one.
    func testANameWithOtherSignsIsMeantWhenNothingIsCalledSo() {
        let tab = node("\u{B7} Fix the menu", "Tab", y: 40), turned = node("* Fix the menu", "Tab", y: 40), notes = node("Notes", "Tab", x: 200, y: 40)
        let screen = after([tab, notes], [turned, notes])
        XCTAssertEqual(pressed("\u{B7} Fix the menu", screen), turned.id)
        XCTAssertEqual(pressed("\u{B7} Fix the men\u{2026}", screen, orLonger: true), turned.id)
        XCTAssertNil(pressed("\u{B7} Fix the men\u{2026}", screen), "in a later step the whole name may still come")
        XCTAssertTrue(screen.isFirm(.init(node: turned, fit: .longer), orLonger: true), "the model had it in front of it")
        XCTAssertFalse(screen.isFirm(.init(node: turned, fit: .longer), orLonger: false))
        guard case .several(let two) = after([], [turned, node("+ Fix the menu", "Tab", x: 400, y: 40)]).pick(label: "Fix the menu", orLonger: false) else { return XCTFail("one of two was taken") }
        XCTAssertEqual(two.count, 2)
    }

    /// "Save!" is another control than "Save" where both are there.
    func testANameWithOtherSignsIsNotMeantInPlaceOfTheOneThatHasGone() {
        let save = node("Save", x: 100), loud = node("Save!", x: 300)
        XCTAssertEqual(pressed("Save!", after([save, loud], [save, loud])), loud.id)
        XCTAssertNil(pressed("Save!", after([save, loud], [save])), "the model saw both and means the one that has gone")
        XCTAssertEqual(pressed("Save!", after([], [save])), save.id)
        let below = ChangedScreen(now: snapshot([save], further: [loud]), seen: nil, before: nil, mayHaveOpened: false)
        guard case .one(let match, needsScroll: true) = below.pick(label: "Save!", orLonger: false) else { return XCTFail("the very name goes first, also where one has to scroll to it") }
        XCTAssertEqual(match.node.id, loud.id)
        guard case .greyedOut = after([], [node("Save", enabled: false)]).pick(label: "Save!", orLonger: false) else { return XCTFail("it cannot be pressed yet") }
        // Whether it may be pressed unseen is judged by the name that it really has.
        XCTAssertNotNil(after([], [loud]).refusal(toPress: loud, isCalled: loud.title, asked: "Save", used: []))
        XCTAssertNil(after([], [save]).refusal(toPress: save, isCalled: save.title, asked: "Save", used: []))
    }

    func testWhatAMenuOffersIsMeantBeforeThePageBehindIt() {
        let behind = node("Oslo", "Link", y: 300), trigger = node("City", "PopUpButton")
        let option = node("Oslo", "MenuItem", y: 60), other = node("Bergen", "MenuItem", y: 90)
        XCTAssertEqual(pressed("Oslo", after([behind, trigger], [behind, trigger, option, other], popup: [option, other])), option.id)
        XCTAssertEqual(pressed("Oslo", after([behind, trigger], [behind, trigger, option], popup: [option], mayHaveOpened: false)), option.id, "in front, all the same")
    }

    /// The entries that do not show have only the place of their list. A row of the page behind can have the same words.
    func testAnEntryThatDoesNotShowIsMeantBeforeThePageBehindTheList() {
        func unseen(_ title: String) -> AXNodeSnapshot {
            var entry = node(title, "MenuItem", y: 40, w: 100, h: 300)
            entry.isOutOfView = true
            return entry
        }
        let behind = node("Vanuatu", "Row", x: 400, y: 300), country = node("Country", "PopUpButton", value: "Choose"), shown = node("Albania", "MenuItem", y: 60)
        let far = unseen("Vanuatu"), room = unseen("Room 1 (window)"), twice = [unseen("Other"), unseen("Other")]
        func open(_ mayHaveOpened: Bool, _ hidden: [AXNodeSnapshot]? = nil) -> ChangedScreen {
            let was = ScreenDigest(snapshot([behind, country]))
            return ChangedScreen(now: snapshot([behind, country, shown], further: hidden ?? [far, room] + twice, popup: [shown]), seen: was, before: was, mayHaveOpened: mayHaveOpened)
        }
        XCTAssertEqual(pressed("Vanuatu", open(true)), far.id, "in the reply that opened it")
        XCTAssertEqual(pressed("Vanuatu", open(false)), far.id, "after a look at it")
        XCTAssertEqual(pressed("Vanuatu", open(false), near: "Country"), far.id, "the list hangs on it")
        XCTAssertEqual(pressed("Vanuatu", open(true, [room])), behind.id, "the list has none")
        XCTAssertEqual(pressed("Albania", open(true)), shown.id)
        XCTAssertEqual(pressed("Room 1", open(true)), room.id, "nobody knows the exact words of a list that was closed")
        guard case .several(let rivals) = open(true).pick(label: "Other", orLonger: true) else { return XCTFail("one of two was taken") }
        XCTAssertEqual(rivals.count, 2)
    }

    /// The dialog was open when the model looked, and what it lists is only text with a picture in front of it.
    func testWhatAnOpenDialogListsIsMeantBeforeTheRowBehindIt() {
        let row = node("Invoices", "Row", y: 200, w: 600), listed = node("🗂 Invoices", "StaticText", y: 320), go = node("Copy here", y: 400)
        let all = [row, listed, go]
        XCTAssertEqual(pressed("Invoices", after(all, all, popup: [listed, go], mayHaveOpened: false)), listed.id)
        XCTAssertEqual(pressed("Invoices", after(all, all, mayHaveOpened: false)), row.id, "no dialog is open")
        let other = node("Old invoices", "StaticText", y: 320)
        XCTAssertEqual(pressed("Invoices", after([row, other], [row, other], popup: [other], mayHaveOpened: false)), row.id, "something else is in front")
    }

    func testAnOptionOfAListThatHasJustOpenedMayBeCalledSomethingLonger() {
        let trigger = node("Guests", "PopUpButton")
        let options = ["2 guests", "4 guests", "14 guests"].enumerated().map { node($0.element, "MenuItem", y: 60 + $0.offset * 30) }
        XCTAssertEqual(pressed("4", after([trigger], [trigger] + options, popup: options)), options[1].id)
        let days = ["January 11", "January 12"].enumerated().map { node($0.element, y: 60 + $0.offset * 30) }
        XCTAssertEqual(pressed("12", after([trigger], [trigger] + days, popup: days)), days[1].id, "a number may stand anywhere")
        let sound = node("Turn off sound", "MenuItem", y: 60)
        XCTAssertNil(pressed("Sound", after([trigger], [trigger, sound], popup: [sound])), "words may not")
        XCTAssertNil(pressed("4", after([trigger] + options, [trigger] + options, popup: options, mayHaveOpened: false)), "it was open before")
    }

    func testTwoOptionsThatAnswerAreAChoiceUnlessNearTells() {
        let trigger = node("Menu", "MenuButton"), one = node("Large", "MenuItem", y: 60), two = node("Large", "MenuItem", y: 160), size = node("Shirt", "StaticText", y: 158)
        let screen = after([trigger], [trigger, one, two], texts: [size], popup: [one, two])
        guard case .several(let rivals) = screen.pick(label: "Large", orLonger: false) else { return XCTFail("one of two was taken") }
        XCTAssertEqual(rivals.count, 2)
        XCTAssertEqual(pressed("Large", screen, near: "Shirt"), two.id)
    }

    func testOfSeveralWithOneNameTheOneInFrontIsMeant() {
        let row = node("Delete", y: 100), inDialog = node("Delete", y: 400), cancel = node("Cancel", y: 430)
        XCTAssertEqual(pressed("Delete", after([row], [row, inDialog, cancel], popup: [inDialog, cancel])), inDialog.id)
        XCTAssertEqual(pressed("Delete", after([row], [row, inDialog, cancel])), inDialog.id, "no dialog says so, but it has just come")
        let tab = node("Close"), onPage = node("Close", y: 300)
        XCTAssertEqual(pressed("Close", after([tab, onPage], [tab, onPage], page: [onPage])), onPage.id, "not the tab of the browser")
        XCTAssertNil(pressed("Delete", after([row, inDialog], [row, inDialog])), "nothing tells them apart")
    }

    func testWhatHasJustComeMayBeCalledSomethingLongerAndWhatWasThereMayNot() {
        let old = node("Continue", y: 10), new = node("Options for Oslo, Norway", y: 60)
        XCTAssertEqual(pressed("Options for Oslo", after([old], [old, new])), new.id)
        XCTAssertNil(pressed("Options for Oslo", after([old, new], [old, new])))
        XCTAssertNil(pressed("Bold", after([old], [old, node("Bold italic", y: 60)])), "it only begins with it")
        let grey = node("Continue, step 2 of 3", y: 60, enabled: false)
        guard case .greyedOut = after([node("Back")], [grey]).pick(label: "Continue", orLonger: false) else { return XCTFail() }
    }

    func testWordsInsideAControlMeanThatControl() {
        let list = node("Date", "PopUpButton", y: 100, w: 300, h: 40), words = node("Choose a date", "StaticText", x: 20, y: 110, w: 120, h: 16)
        XCTAssertEqual(pressed("Choose a date", after([], [list], texts: [words])), list.id)
        let row = node("Mail from Ana", "Row", y: 100, w: 600, h: 60), text = node("Lunch on Friday", "StaticText", x: 20, y: 120, h: 16)
        XCTAssertNil(pressed("Lunch on Friday", after([], [row], texts: [text])), "a row holds more than one thing")
        let page = node("Body", "TextArea", y: 100, w: 600, h: 300)
        XCTAssertNil(pressed("Lunch on Friday", after([], [page], texts: [text])))
    }

    func testANameBesideWordsOfTheDialogMeansTheOneInTheDialog() {
        let row = node("Taxes", "Row", y: 156), folder = node("📁 Taxes", "StaticText", y: 352), title = node("Move to", "StaticText", y: 320), files = node("My files", "StaticText", y: 100)
        let now = [row, folder, title, files], screen = after(now, now, popup: [folder, title], mayHaveOpened: false)
        XCTAssertEqual(pressed("Taxes", screen, orLonger: true), folder.id)
        XCTAssertEqual(pressed("Taxes", screen, near: "Move to", orLonger: true), folder.id)
        XCTAssertEqual(pressed("Taxes", screen, near: "My files", orLonger: true), row.id, "that is on the page behind it")
    }

    // MARK: Buttons nobody has looked at

    private func refusal(_ asked: String, _ screen: ChangedScreen, isCalled: String? = nil, texts: [String] = [], used: [AXNodeSnapshot] = []) -> String? {
        let found = screen.now.elements.first { $0.title == (isCalled ?? asked) }
        return screen.refusal(toPress: found, isCalled: isCalled ?? asked, asked: asked, pictureTexts: texts, used: used)
    }

    func testAButtonThatSettlesSomethingIsLookedAtFirst() {
        let start = [node("Write", y: 10)]
        let form = [node("To", "TextField", y: 60), node("Send", y: 100), node("Next", y: 130)]
        XCTAssertEqual(
            refusal("Send", after(start, form)),
            "nothing was pressed yet: \"Send\" came on a screen you had not seen. Now you see it: if this is what the user asked for, press it without asking."
        )
        XCTAssertNil(refusal("Next", after(start, form)), "it only goes on")
        XCTAssertNil(refusal("Send", after(start + [node("Send", y: 400)], form)), "the model has seen it")
        XCTAssertNil(refusal("Send", after(start, further: [node("Send", y: 900)], form)), "it was told as further down")
        XCTAssertNil(refusal("Send", after(start, form), texts: ["Send"]), "it was in the picture")
        XCTAssertTrue(PressTargetPolicy.isFinal(refusal("Send", after(start, form)) ?? ""))
    }

    func testASwitchATabOrAFieldSettlesNothing() {
        let now = [node("Delete old mail", "CheckBox/Switch", value: "off", y: 60), node("Save", "RadioButton/TabButton", y: 100), node("Add a comment", "TextArea", y: 140)]
        for title in now.map(\.title) { XCTAssertNil(refusal(title, after([node("Mail")], now))) }
    }

    func testAddingAndSavingIsAllowedWhereNothingIsLeftToChoose() {
        let start = [node("New folder", y: 10)]
        let name = node("Name", "TextField", y: 60), create = node("Create", y: 100), cancel = node("Cancel", y: 130)
        XCTAssertNil(refusal("Create", after(start, [create, cancel])), "one other button leads out")
        XCTAssertEqual(refusal("Create", after(start, [name, create, cancel])), "nothing was pressed: \"Create\" is on a new screen, which also has \"Name\". Set what the request needs first.")
        XCTAssertNil(refusal("Create", after(start, [name, create, cancel]), used: [name]), "the reply has filled it in")
        XCTAssertNotNil(refusal("Create", after(start, [create, cancel, node("Choose a place", y: 160)])), "two more buttons")
        XCTAssertNotNil(refusal("Save", after(start, [node("Save and send", y: 60)]), isCalled: "Save and send"), "it is called something else")
        XCTAssertNotNil(refusal("Pay", after(start, [node("Pay", y: 60)])))
        XCTAssertNil(refusal("Create", after(start, [create, node("Name", "TextField", y: 60, enabled: false)])), "greyed out, so nothing to set")
    }

    func testTheSameButtonAgainWaitsForAPageWithAChoice() {
        let start = [node("Next", y: 300)], cable = node("Cable", "RadioButton", value: "off", y: 100)
        func again(_ now: [AXNodeSnapshot], after last: AXNodeSnapshot?, used: [AXNodeSnapshot] = []) -> String? { after(start, now).refusal(toPressAgain: now[0], after: last, used: used) }
        XCTAssertEqual(again([start[0], cable], after: start[0]), "nothing was pressed a second time: the page before \"Next\" has \"Cable\". Now you see it: set what the request needs, then press it.")
        XCTAssertNil(again([start[0], cable], after: start[0], used: [cable]))
        XCTAssertNil(again([start[0], cable], after: node("Back", y: 300)), "another button before it")
        XCTAssertNil(again([start[0], node("Skip", y: 100), node("Help", y: 130)], after: start[0]), "buttons are no choice to make")
        XCTAssertNil(again([start[0], cable], after: nil))
    }

    func testInADialogOnlyTheDialogCounts() {
        let start = [node("New folder", y: 10)], create = node("Create", y: 100), size = node("Size", "PopUpButton", y: 500)
        XCTAssertNil(refusal("Create", after(start, [create, size], popup: [create])))
        XCTAssertNotNil(refusal("Create", after(start, [create, size])))
    }

    /// The window has a "Save" of its own, and the model has seen that one. The dialog asks for a name first.
    func testASaveButtonInTheWindowSaysNothingAboutTheOneInADialogThatHasJustOpened() {
        let own = node("Save", x: 700, y: 20), name = node("Name", "TextField", value: "Untitled", x: 300, y: 300), save = node("Save", x: 500, y: 400), cancel = node("Cancel", x: 300, y: 400)
        func pressing(_ popup: [AXNodeSnapshot], used: [AXNodeSnapshot] = []) -> String? {
            after([own], [own] + popup, popup: popup).refusal(toPress: save, isCalled: "Save", asked: "Save", pictureTexts: ["Save"], used: used)
        }
        XCTAssertEqual(pressing([name, cancel, save])?.contains("which also has \"Name\""), true)
        XCTAssertNil(pressing([name, cancel, save], used: [name]), "the reply has filled it in")
        XCTAssertNil(pressing([cancel, save]), "nothing to write or to choose there")
    }

    // MARK: Fields and switches

    func testAFieldIsFoundByAnyFitWhenOnlyOneFits() {
        let album = node("New album name", "TextField", y: 60), search = node("Search", "TextField/SearchField", y: 100), button = node("Album name", y: 140)
        XCTAssertEqual(TargetResolver.field(called: "Album name", in: [album, search, button])?.id, album.id)
        XCTAssertEqual(TargetResolver.field(called: "Search", in: [album, search])?.id, search.id)
        XCTAssertNil(TargetResolver.field(called: "Album name", in: [album, node("The album name", "TextField", y: 200)]))
        XCTAssertNil(TargetResolver.field(called: "Message", in: [album, search]))
    }

    func testWhatIsASwitch() {
        XCTAssertTrue(TargetResolver.isSwitch(node("Wi-Fi", "CheckBox/Switch", value: "1")))
        XCTAssertTrue(TargetResolver.isSwitch(node("Bold", "Button", value: "off")), "an app that lists it as a button")
        XCTAssertFalse(TargetResolver.isSwitch(node("Bold", "Button")))
        XCTAssertFalse(TargetResolver.isSwitch(node("Volume", "Slider", value: "1")))
        XCTAssertTrue(TargetResolver.holdsAChoice(node("Volume", "Slider")))
        XCTAssertFalse(TargetResolver.holdsAChoice(node("Next")))
        XCTAssertTrue(TargetResolver.isInteractive(role: "CheckBox/Switch"))
        XCTAssertNil(TargetResolver.onOrOff("mixed"))
    }

    func testASwitchSaysWhetherThePressWorked() {
        func detail(_ now: Bool?, opened: Bool = false) -> String { let said = SwitchPolicy.detail(was: false, now: now, opened: opened); return "\(said.worked)\(said.words)" }
        XCTAssertEqual(detail(true), "true, it is on now")
        XCTAssertEqual(detail(false), "false, but it is still off")
        XCTAssertEqual(detail(false, opened: true), "true. Something opened that comes first, it is still off")
        XCTAssertEqual(detail(nil), "true", "the app does not say")
    }

    // MARK: Words that settle something

    func testButtonsThatSettleSomethingAreKnownByTheirOwnWords() {
        for name in ["Send", "Add to basket", "Pay $20.00", "Save & close", "Place order", "Remove"] { XCTAssertTrue(DialogConsequencePolicy.saysItCommits(name), name) }
        for name in ["Next", "Address", "Settings", "Bookmarks", ""] { XCTAssertFalse(DialogConsequencePolicy.saysItCommits(name), name) }
        for name in ["Add to basket", "Save", "Create folder", "Next"] { XCTAssertTrue(DialogConsequencePolicy.canBeTakenBack(name), name) }
        for name in ["Send", "Pay $20.00", "Save and send", "Delete", "Book now", "Confirm", "Cancel subscription"] { XCTAssertFalse(DialogConsequencePolicy.canBeTakenBack(name), name) }
    }
}
