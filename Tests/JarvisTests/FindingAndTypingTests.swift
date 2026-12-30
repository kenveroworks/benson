import XCTest
@testable import JarvisCore

/// Small rules about finding a control, pressing it and typing, each with an example on both sides. The same examples as on
/// Windows and Linux, as far as they apply to a Mac.
@MainActor
final class FindingAndTypingTests: XCTestCase {
    private func node(_ id: Int, _ role: String, _ title: String, _ frame: CGRect, value: String? = nil) -> AXNodeSnapshot {
        AXNodeSnapshot(id: id, role: role, title: title, value: value, x: Int(frame.minX), y: Int(frame.minY), w: Int(frame.width), h: Int(frame.height))
    }

    // MARK: Which one is meant

    func testOfSeveralWithOneNameTheOneWrittenExactlySoIsMeant() {
        let nodes = [node(1, "Button", "Line Color", CGRect(x: 10, y: 10, width: 80, height: 20)), node(2, "PopUpButton", "Line color:", CGRect(x: 10, y: 50, width: 80, height: 20))]
        XCTAssertEqual(TargetResolver.bestMatch(label: "Line Color", in: nodes)?.node.id, 1)
        XCTAssertEqual(TargetResolver.bestMatch(label: "Line color:", in: nodes)?.node.id, 2)
        XCTAssertEqual(TargetResolver.bestMatch(label: "line color", in: nodes)?.ties, 1, "nobody can tell")
    }

    func testAControlIsNeverTakenForAnotherOneThatWasListedBesideIt() {
        let ofPanel = node(1, "Button", "Close", CGRect(x: 300, y: 100, width: 20, height: 20)), ofWindow = node(2, "Button", "Close", CGRect(x: 10, y: 10, width: 20, height: 20))
        let others = PressTargetPolicy.namesakes(of: ofPanel, in: [ofPanel, ofWindow, node(3, "Button", "Open", CGRect(x: 60, y: 10, width: 20, height: 20))])
        XCTAssertEqual(others.map(\.id), [2])
        // The panel is being drawn anew, so the only "Close" left is that of the window.
        XCTAssertNil(PressTargetPolicy.refind(ofPanel, in: [ofWindow]) { new in others.contains { PressTargetPolicy.samePlace($0.frame, new.frame) } })
        XCTAssertEqual(PressTargetPolicy.refind(ofPanel, in: [node(9, "Button", "Close", CGRect(x: 340, y: 100, width: 20, height: 20))]) { _ in false }?.id, 9)
    }

    func testTheKeysBehindANameAreNoPartOfIt() {
        for (asked, name, fit) in [
            ("Settings", "Settings Ctrl+Comma", .part), ("Keyboard Shortcuts", "Keyboard Shortcuts [Ctrl+K Ctrl+S]", .part), ("Save All", "Save All Ctrl+K S", .part),
            ("Explorer", "Explorer (\u{21E7}\u{2318}E)", .part), ("Settings", "Settings \u{2318},", .part), ("Save", "Save \u{2318}S", .part), ("Settings Ctrl+Comma", "Settings Ctrl+Comma", .same),
            ("Save", "Save All Ctrl+K S", .longer), ("Save", "Save All \u{2318}S", .longer), ("Notes", "Notes C++", .longer), ("Google", "Google+ Photos", .longer), ("Total", "Total A+B", .longer)
        ] as [(String, String, NameFit)] { XCTAssertEqual(NameMatching.fit(asked, name), fit, name) }
    }

    func testWhatOnlyOpensSomethingIsPressedWhateverItIsCalled() {
        for role in ["PopUpButton", "MenuButton", "DisclosureTriangle", "OutlineRow"] { XCTAssertTrue(TargetResolver.onlyOpens(role: role), role) }
        for role in ["Button", "MenuItem", "Link"] { XCTAssertFalse(TargetResolver.onlyOpens(role: role), role) }
    }

    // MARK: Things that lie over each other

    func testAPressGoesToThePartOfAControlThatIsFree() throws {
        let box = CGRect(x: 100, y: 100, width: 400, height: 100), picture = CGRect(x: 200, y: 80, width: 200, height: 150), middle = CGPoint(x: 300, y: 150)
        XCTAssertTrue(PressTargetPolicy.liesOver(picture, box))
        XCTAssertFalse(PressTargetPolicy.liesOver(CGRect(x: 280, y: 130, width: 30, height: 30), box), "an icon is a part of its button")
        XCTAssertFalse(PressTargetPolicy.liesOver(CGRect(x: 0, y: 0, width: 900, height: 700), box), "the app names the panel around it")
        let free = try XCTUnwrap(PressTargetPolicy.freePlace(on: box, near: middle) { picture.contains($0) ? picture : box })
        XCTAssertTrue(box.contains(free) && !picture.contains(free), "\(free)")
        XCTAssertEqual(free, CGPoint(x: 400, y: 150), "the nearest one")
        XCTAssertNil(PressTargetPolicy.freePlace(on: box, near: middle) { _ in picture }, "nothing of it is free")
        XCTAssertNil(PressTargetPolicy.freePlace(on: box, near: middle) { _ in nil }, "the app does not say")
    }

    func testThePointInTheMiddleOfAControlMeansTheControl() {
        let box = node(1, "TextArea", "Title", CGRect(x: 100, y: 100, width: 400, height: 100)), button = node(2, "Button", "Go", box.frame)
        XCTAssertTrue(PressTargetPolicy.meansTheControl(CGPoint(x: 302, y: 149), button, isDouble: false, inPage: false))
        XCTAssertFalse(PressTargetPolicy.meansTheControl(CGPoint(x: 340, y: 149), button, isDouble: false, inPage: false), "that very spot is meant")
        XCTAssertTrue(PressTargetPolicy.meansTheControl(CGPoint(x: 340, y: 149), box, isDouble: true, inPage: false), "to write in it, any place will do")
        XCTAssertFalse(PressTargetPolicy.meansTheControl(CGPoint(x: 340, y: 149), box, isDouble: true, inPage: true), "in a page it marks the word there")
    }

    // MARK: What was typed and set

    func testWhatIsTypedIsNotMixedWithATextThatNobodyHadSeen() {
        XCTAssertTrue(TypedTextPolicy.isMixed("Robin Vale", with: "R. Vale", all: "Robin ValeR. Vale"))
        XCTAssertTrue(TypedTextPolicy.isMixed("Robin Vale", with: "R. Vale", all: "R. ValeRobin Vale"))
        XCTAssertFalse(TypedTextPolicy.isMixed("Robin Vale", with: "R. Vale", all: "Robin Vale"), "the app had marked the old text")
        XCTAssertFalse(TypedTextPolicy.isMixed(" (home)", with: "R. Vale", all: "R. Vale (home)"), "what begins with a space is meant to be added")
        XCTAssertFalse(TypedTextPolicy.isMixed("Dr. ", with: "R. Vale", all: "Dr. R. Vale"))
        XCTAssertFalse(TypedTextPolicy.isMixed("Robin", with: "R. Vale", all: "R. RobinVale"), "it was written into the middle on purpose")
    }

    func testAValueThatIsGoneAfterEnterWasNotTaken() {
        let gone = EnteredValue.told("Font size", was: "11", written: "20", reads: "")
        XCTAssertFalse(gone.ok)
        XCTAssertTrue(gone.detail.contains("shows nothing now"), gone.detail)
        XCTAssertTrue(EnteredValue.told("Search", was: "", written: "cats", reads: "").ok, "a field that was empty before says nothing about it")
        XCTAssertTrue(EnteredValue.told("Font size", was: "11", written: "20", reads: "20 pt").ok)
    }

    func testTheChosenOneOfAGroupStaysChosen() {
        let color = SwitchPolicy.detail(was: true, now: true, opened: false, role: "Button")
        XCTAssertTrue(color.worked)
        XCTAssertEqual(color.words, ", it was on before and still is")
        XCTAssertFalse(SwitchPolicy.detail(was: true, now: true, opened: false, role: "CheckBox").worked, "a box that stays on did not take the press")
        XCTAssertFalse(SwitchPolicy.detail(was: false, now: false, opened: false, role: "Button").worked)
    }

    func testAFieldOfAStepThatWasMixedUpIsPutRight() {
        func meant(_ step: ActionStep) -> ActionStep { ToolCallRepair.correctedStep(step) ?? step }
        XCTAssertEqual(meant(ActionStep(op: "ax_menu", query: "File > Print")).target, "File > Print")
        XCTAssertEqual(meant(ActionStep(op: "ax_menu", target: "File > Print", query: "Print")).target, "File > Print")
        XCTAssertEqual(meant(ActionStep(op: "ax_menu", command: "File > Print")).target, "File > Print")
        XCTAssertEqual(meant(ActionStep(op: "ax_menu", command: "File > Print", label: "Open the print dialog")).target, "File > Print")
        XCTAssertEqual(meant(ActionStep(op: "ax_menu", path: "File > Print")).target, "File > Print")
        XCTAssertNil(meant(ActionStep(op: "ax_menu", label: "Print")).target, "the label alone is read as the item")
        XCTAssertEqual(meant(ActionStep(op: "ax_menu", target: "Writer", query: "File > Print")).target, "File > Print", "it named the app")
        XCTAssertEqual(meant(ActionStep(op: "ax_menu", target: "Writer", label: "File \u{2192} Print")).target, "File \u{2192} Print")
        XCTAssertEqual(meant(ActionStep(op: "ax_menu", target: "Print", label: "Open the print dialog")).target, "Print")
        XCTAssertEqual(meant(ActionStep(op: "ax_menu", target: "File > Print", label: "Edit > Copy")).target, "File > Print")
        let tab = meant(ActionStep(op: "press", key: "Tab"))
        XCTAssertEqual([tab.op, tab.key], ["key", "Tab"])
        let save = meant(ActionStep(op: "press", keys: ["cmd", "s"]))
        XCTAssertEqual([save.op] + (save.keys ?? []), ["hotkey", "cmd", "s"])
        XCTAssertEqual(meant(ActionStep(op: "press", key: "Tab", target: "Tab")).op, "press", "a button of that name")
        for step in [ActionStep(op: "hotkey", target: "Cmd+Left"), ActionStep(op: "hotkey", text: "cmd + left"), ActionStep(op: "key", label: "Cmd+Left")] {
            XCTAssertEqual([meant(step).op] + (meant(step).keys ?? []), ["hotkey", "cmd", "left"])
        }
        XCTAssertNil(meant(ActionStep(op: "hotkey", label: "Save the letter")).keys, "it only says what for")
        XCTAssertEqual(meant(ActionStep(op: "hotkey", keys: ["cmd", "s"], label: "Escape")).keys, ["cmd", "s"])
        for address in ["https://x.com", "x.com/home", "HTTP://example.org/a"] {
            let site = meant(ActionStep(op: "open_app", target: address))
            XCTAssertEqual([site.op, site.url], ["open_url", address])
        }
        for app in ["Notes", "draw.io", "Notes.app", "/Applications/Notes.app", "../Notes.app", "~/x.app/a", "Foo.app/Contents", "file:///etc/hosts", "my notes/x.com", "-a x.com/b"] {
            XCTAssertEqual(meant(ActionStep(op: "open_app", target: app)).op, "open_app", "\(app) goes to the check as it is")
        }
        for line in ["\n", "\r\n"] {
            let enter = meant(ActionStep(op: "type_text", text: line))
            XCTAssertEqual([enter.op, enter.key], ["key", "return"])
        }
        XCTAssertEqual(meant(ActionStep(op: "type_text", text: "\n", target: "Notes")).op, "type_text", "a line in that field")
        XCTAssertEqual(meant(ActionStep(op: "type_text", text: "Hi\n")).op, "type_text")
    }

    /// The Calculator took "17.5*23=" for "1".
    func testAnAppThatReadsKeysGetsOneCharacterAtATime() {
        func pieces(_ text: String, readsKeys: Bool) -> [String] { InputInjector.pieces(of: text, upTo: 16, readsKeys: readsKeys).map { String(decoding: $0, as: UTF16.self) } }
        XCTAssertEqual(pieces("17.5*23=", readsKeys: true), ["1", "7", ".", "5", "*", "2", "3", "="])
        XCTAssertEqual(pieces("17.5*23=", readsKeys: false), ["17.5*23="])
        XCTAssertEqual(pieces("a\u{1F468}\u{200D}\u{1F469}\u{200D}\u{1F467}", readsKeys: true).count, 2)
        XCTAssertEqual(pieces("\u{e9}t\u{e9} \u{e0} Paris", readsKeys: false).first?.count, 6)
    }

    /// What a name ends in says the same in every language.
    func testACommandThatEndsInAnEllipsisAsksForMore() {
        for (name, asks) in [
            ("Format > Character...", true), ("Speichern unter\u{2026}", true), ("Menu 'Bild > Gr\u{f6}\u{df}e \u{e4}ndern\u{2026}'", true), ("Character", false), ("Loading... 3 of 5", false), ("", false), (nil, false)
        ] as [(String?, Bool)] { XCTAssertEqual(NameMatching.asksForMore(name), asks, name ?? "nil") }
        let done = StepResult(ok: true, detail: "Menu 'Format > Character\u{2026}' invoked")
        XCTAssertTrue(StepTaker.asksForMore(ActionStep(op: "ax_menu", target: "Character"), done))
        XCTAssertFalse(StepTaker.asksForMore(ActionStep(op: "ax_menu", target: "Bold"), StepResult(ok: true, detail: "Menu 'Format > Bold' invoked")))
    }

    /// Chromium first says once more what was at the place it was asked for before, and then the words in the button.
    func testABrowserIsAskedTwiceWhatIsAtAPlace() {
        var asked = 0, waited = 0
        func top(_ answers: [String?], isPage: Bool) -> String? {
            (asked, waited) = (0, 0)
            return AccessibilityEngine.secondAnswer(ask: { defer { asked += 1 }; return answers[min(asked, answers.count - 1)] }, isOfPage: { _ in isPage }, wait: { waited += 1 },
                                                    isPartOf: { ["the words Delete": "a group", "a group": "Delete", "a paragraph": "the page"][$0] }, isControl: { $0 == "Delete" })
        }
        XCTAssertEqual(top(["Row 3", "Delete"], isPage: true), "Delete")
        XCTAssertEqual(top(["Row 3", "the words Delete"], isPage: true), "Delete")
        XCTAssertEqual(top(["Row 3", "a paragraph"], isPage: true), "a paragraph", "in no button")
        XCTAssertEqual(top(["Row 3", nil], isPage: true), "Row 3", "it does not answer again")
        XCTAssertEqual(top(["Save", "Other"], isPage: false), "Save")
        XCTAssertEqual([asked, waited], [1, 0], "other apps are asked once")
        XCTAssertNil(top([nil], isPage: true))
    }

    func testAnItemOfACollectionViewIsListedAsARow() {
        XCTAssertEqual(AccessibilityEngine.roleInList("AXGroup", "", isInSection: true), "AXRow")
        XCTAssertEqual(AccessibilityEngine.roleInList("AXGroup", "", isInSection: false), "AXGroup")
        XCTAssertEqual(AccessibilityEngine.roleInList("AXTextField", "", isInSection: false, inColumns: true), "AXRow", "a file in the dialog for opening")
        XCTAssertEqual(AccessibilityEngine.roleInList("AXTextField", "", isInSection: false), "AXTextField")
        XCTAssertEqual(AccessibilityEngine.roleInList("AXButton", "", isInSection: true), "AXButton", "what has a kind of its own keeps it")
        XCTAssertEqual(AccessibilityEngine.roleInList("AXButton", "AXSearchField", isInSection: false), "AXButton/AXSearchField")
        XCTAssertTrue(TargetResolver.isInteractive(role: "Row"))
    }

    func testWhatAnAppHasNoKindForIsListedWhenItHasANameAndCanBeSelected() {
        func isPicked(_ role: String, _ name: String, _ isSelected: Bool?) -> Bool { AccessibilityEngine.isPicked(role: role, name: name, isSelected: isSelected) }
        XCTAssertTrue(isPicked("AXUnknown", "Second", false), "a slide beside the one that is open")
        XCTAssertTrue(isPicked("AXUnknown", "Second", true))
        XCTAssertFalse(isPicked("AXUnknown", "Second", nil), "the app does not say that it can be selected")
        XCTAssertFalse(isPicked("AXUnknown", " ", false))
        for role in ["AXImage", "AXHeading", "AXGroup", "AXScrollBar", "AXWindow"] { XCTAssertFalse(isPicked(role, "beach.jpg", false), "\(role): Finder and web pages say this of most things") }
    }

    // MARK: Windows

    func testAWindowIsNamedByItsTitle() {
        for (title, name, isIt) in [
            ("plan.txt", "plan.txt", true), ("plan.txt \u{2014} Edited", "Plan.txt", true), ("\u{2022} plan.txt - TextEdit", "plan.txt", true), ("plan.txt copy", "plan.txt", false),
            ("plan.txt.bak", "plan.txt", false), ("My plan.txt", "plan.txt", false), ("plan-b.txt", "plan", false), ("plan.txt", " ", false)
        ] { XCTAssertEqual(OpenWindows.isTitle(title, name), isIt, "\(title) for \(name)") }
    }

    func testWhichOtherWindowsAnAppHasIsTold() {
        XCTAssertEqual(OpenWindows.told("TextEdit", wasInFront: true, others: []), "TextEdit is open and in front")
        let told = OpenWindows.told("TextEdit", wasInFront: false, others: (1...12).map { "\($0).txt" })
        XCTAssertTrue(told.hasPrefix("Switched to TextEdit. It has more windows, `open_app` with the title brings one forward: \"1.txt\", \"2.txt\""), told)
        XCTAssertTrue(told.hasSuffix("\"8.txt\""), told)
    }

    // MARK: Privacy Shield

    func testACardNumberIsHiddenWhateverStandsAroundIt() {
        for card in [
            "4532015112830366", "4532 0151 1283 0366", "4532-0151-1283-0366", "4532\u{A0}0151\u{A0}1283\u{A0}0366", "45320151 12830366", "4 5 3 2 0 1 5 1 1 2 8 3 0 3 6 6",
            "3782 822463 10005", "378282246310005", "2223 0031 2200 3222", "4532 0151 1283 0", "6200000000000005"
        ] {
            for around in ["{0}", "Card: {0}", "3 {0}", "17 {0}", "1. {0}", "John,{0},123", "12,{0}", "{0} 12/27 123", "Visa {0} (12 27)", "A2={0} | B2=Ann"] {
                let text = around.replacingOccurrences(of: "{0}", with: card), clean = PrivacyRedactor.redactText(text)
                XCTAssertTrue(clean.contains("[REDACTED_CARD]") && !clean.contains(card.suffix(4)), "\(text) became \(clean)")
                XCTAssertTrue(PrivacyRedactor.containsSecret(text), text)
            }
        }
    }

    /// Numbers as they stand in sheets. Each of these passes the check of a card by chance.
    func testTheNumbersOfATableAreLeftAlone() {
        for text in [
            "0.4532015112830366", "D=63.4532015112830366 | E=74.0414802363728", "-0.4532015112830366", "2 811 9 5,453 2 015 1 1283 0,366", "231 9 361 6 317 18",
            "4 53 2 01 51 12 83 03 66", "2019 2020 2021 2020", "0123 4000 5000 1", "order_4532015112830366"
        ] { XCTAssertEqual(PrivacyRedactor.redactText(text), text) }
    }

    func testTheWordBlockedIsNotSaidTwice() {
        XCTAssertEqual(SafetyRisk(reason: "Blocked reading a key", summary: "", preview: "", hardBlocked: true).refusal, "Blocked reading a key")
        XCTAssertEqual(SafetyRisk(reason: "Sends a message", summary: "", preview: "").refusal, "Blocked: Sends a message")
    }
}

/// A path that is written into the name of a file is taken for a name by macOS.
final class FileDialogTests: XCTestCase {
    func testWhatIsAPath() {
        for (text, path) in [
            ("~/Desktop/groceries", "/Users/someone/Desktop/groceries"), (" /tmp/a b.txt ", "/tmp/a b.txt"), ("groceries", nil), ("plan 1/2", nil), ("~", nil), ("/", nil), ("/a\n/b", nil), ("", nil)
        ] as [(String, String?)] { XCTAssertEqual(FileDialog.path(text, home: "/Users/someone"), path, text) }
    }

    func testWhereToGoAndWhatToWrite() {
        func parts(_ path: String, _ place: FileDialog.Place) -> [String?] {
            let parts = FileDialog.parts(of: path, in: place) { $0 == "/Users/someone/Desktop" }
            return [parts.folder, parts.name]
        }
        XCTAssertEqual(parts("/Users/someone/Desktop/groceries", .name), ["/Users/someone/Desktop/", "groceries"])
        XCTAssertEqual(parts("/Users/someone/Desktop", .name), ["/Users/someone/Desktop/", nil], "only a folder, so the name stays")
        XCTAssertEqual(parts("/Users/someone/New/", .name), ["/Users/someone/New/", nil])
        XCTAssertEqual(parts("/plan.txt", .name), ["/", "plan.txt"])
        XCTAssertEqual(parts("/Users/someone/Desktop/plan.txt", .files), ["/Users/someone/Desktop/plan.txt", nil], "a file to open is chosen by its whole path")
    }

    func testWhereTheKeyboardIs() {
        XCTAssertEqual(FileDialog.place([FileDialog.nameField, "", "save-panel", "_NS:34"], isText: true), .name)
        XCTAssertEqual(FileDialog.place(["", "", "save-panel", "_NS:34"], isText: true), .other, "the field for tags takes what is typed")
        XCTAssertEqual(FileDialog.place(["PathTextField", "GoToWindow", "save-panel", "_NS:34"], isText: true), .path)
        XCTAssertEqual(FileDialog.place(["ColumnView", "open-panel"], isText: false), .files)
        XCTAssertEqual(FileDialog.place(["", "open-panel"], isText: true), .other, "its search")
        XCTAssertNil(FileDialog.place(["First Text View", "_NS:8", "_NS:34"], isText: true))
    }

    func testTheModelDoesNotReadTheUsersName() {
        XCTAssertEqual(FileDialog.detail(folder: "/Users/someone/Desktop/", name: "groceries", home: "/Users/someone"), "the dialog is at \"~/Desktop/\" now, and the name is \"groceries\"")
        XCTAssertEqual(FileDialog.noFolderDetail("/Users/someone/New/", home: "/Users/someone"), "the dialog does not go to \"~/New/\", so nothing was written. Does it exist?")
    }
}
