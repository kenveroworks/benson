import XCTest
@testable import JarvisCore

/// The app's menus as text for the model (rule 12), and the way back from a name to one command.
final class MenuCommandTests: XCTestCase {
    func testWhatIsSwitchedOnIsTold() {
        let view = [
            MenuCommand(path: ["View", "Rulers"], shortcut: "cmd+r", isOn: true), MenuCommand(path: ["View", "Status Bar"]), MenuCommand(path: ["View", "Zoom In"], isEnabled: false)
        ]
        XCTAssertEqual(MenuCommand.text(view), "View: Rulers (on) cmd+r; Status Bar")
        for asked in ["View > Rulers", "View > Rulers (on) cmd+r", "Rulers (on) cmd+r"] { XCTAssertEqual(MenuCommand.find(asked, in: view), .one(0), "as it stands in the list: \(asked)") }
        guard case .refused(let why) = MenuCommand.find("Zoom In", in: view) else { return XCTFail("greyed out") }
        XCTAssertTrue(why.contains("greyed out") && why.contains("`press` \"View\" and then the command in it"), why)
        XCTAssertEqual(MenuCommand.onDetail(was: true, now: false), ", it is off now")
        XCTAssertEqual(MenuCommand.onDetail(was: false, now: true), ", it is on now")
        XCTAssertEqual(MenuCommand.onDetail(was: true, now: true) + MenuCommand.onDetail(was: false, now: nil), "", "nothing certain, so nothing is said")
    }

    private func command(_ path: String, _ shortcut: String? = nil, enabled: Bool = true, action: String? = nil) -> MenuCommand {
        MenuCommand(path: path.components(separatedBy: " > "), isEnabled: enabled, shortcut: shortcut, action: action)
    }

    // MARK: Shortcuts

    func testShortcutsReadAsHotkeyTakesThem() {
        XCTAssertEqual(MenuCommand.shortcut(character: "S", modifiers: 0, virtualKey: nil), "cmd+s")
        XCTAssertEqual(MenuCommand.shortcut(character: "S", modifiers: 1, virtualKey: nil), "cmd+shift+s")
        XCTAssertEqual(MenuCommand.shortcut(character: "F", modifiers: 4, virtualKey: nil), "cmd+ctrl+f")
        XCTAssertEqual(MenuCommand.shortcut(character: "\t", modifiers: 12, virtualKey: nil), "ctrl+tab")
        XCTAssertEqual(MenuCommand.shortcut(character: "\u{F702}", modifiers: 2, virtualKey: nil), "cmd+option+left")
        XCTAssertEqual(MenuCommand.shortcut(character: nil, modifiers: 0, virtualKey: 51), "cmd+delete")
    }

    func testWhatCannotBeTypedHasNoShortcut() {
        XCTAssertNil(MenuCommand.shortcut(character: nil, modifiers: 0, virtualKey: nil))
        XCTAssertNil(MenuCommand.shortcut(character: "", modifiers: 0, virtualKey: nil))
        XCTAssertNil(MenuCommand.shortcut(character: "F", modifiers: 24, virtualKey: nil), "the globe key")
        XCTAssertNil(MenuCommand.shortcut(character: "S", modifiers: 8, virtualKey: nil), "a bare letter would be typed as text")
    }

    // MARK: Text

    /// The same menus as in the tests for Windows and Linux.
    private var writer: [MenuCommand] {
        [
            command("File"), command("File > New"), command("File > New > Text Document", "ctrl+n"), command("File > New > Spreadsheet"),
            command("File > Open…", "ctrl+o"), command("File > Save As…", "ctrl+shift+s"), command("File > Recent Documents"), command("File > Recent Documents > report.odt"),
            command("File > Export"), command("File > Export > PDF…"), command("File > Print…", "ctrl+p"),
            command("Edit"), command("Edit > Paste", "ctrl+v", enabled: false), command("Edit > Select All", "ctrl+a"),
            command("View"), command("View > Show/Hide Rulers"),
            command("Format"), command("Format > Paragraph…"), command("Format > Spacing"), command("Format > Spacing > Line Spacing: 1.5"),
            command("Format > Lists"), command("Format > Lists > More"), command("Format > Lists > More > Restart Numbering"),
            command("Window"), command("Window > notes.odt - Writer"), command("Window > New Window")
        ]
    }

    func testTheModelGetsOneLineForEachMenu() {
        XCTAssertEqual(MenuCommand.text(writer, windowTitles: ["notes.odt - Writer"]), """
            File: New > Text Document ctrl+n; New > Spreadsheet; Open… ctrl+o; Save As… ctrl+shift+s; Export > PDF…; Print… ctrl+p
            Edit: Select All ctrl+a
            View: Show/Hide Rulers
            Format: Paragraph…; Spacing > Line Spacing: 1.5
            Window: New Window
            """)
        XCTAssertNil(MenuCommand.text([]))
        XCTAssertNil(MenuCommand.text([command("File")]))
    }

    func testWhenNotAllFitsWhatIsRightInAMenuAndHasKeysComesFirst() {
        let text = MenuCommand.text(writer, limit: 90) ?? ""
        XCTAssertLessThanOrEqual(text.count, 90)
        for told in ["Open… ctrl+o", "Print… ctrl+p", "Select All ctrl+a"] { XCTAssertTrue(text.contains(told), text) }
        for left in ["Spreadsheet", "Rulers"] { XCTAssertFalse(text.contains(left), text) }
        XCTAssertEqual(MenuCommand.textLimit, 8_000)
    }

    func testFilesAndAddressesAreNoCommands() {
        for name in ["report.odt", "my plan.odt - Writer", "3: holiday.png-1.0", "~/notes", "/home/anna/list", "https://example.com"] {
            XCTAssertNil(MenuCommand.text([command("File"), command("File > \(name)")]), name)
        }
        for name in ["Save As…", "Line Spacing: 1.5", "Export as .csv", "100%"] {
            XCTAssertEqual(MenuCommand.text([command("File"), command("File > \(name)")]), "File: \(name)")
        }
    }

    func testListsOfThingsAndWindowsAreLeftOut() {
        let recent = (1...5).map { command("File > Open Recent > Letter \($0)", action: "openRecent:") }
        let text = MenuCommand.text(recent + [
            command("File > Print…", action: "print:"), command("Window > My letter — Edited", action: "front:"), command("Format > Font > Kern > Tighter", "cmd+k")
        ], windowTitles: ["My letter"])
        XCTAssertEqual(text, "File: Print…")
    }

    func testFavouritesAreAListAndCommandsWithOneActionAreNot() {
        let favourites = (1...4).map { command("Bookmarks > Favourites > Site \($0)", "cmd+option+\($0)", action: "go:") }
        let text = MenuCommand.text(favourites + [
            command("Tab > New Tab", "cmd+t", action: "dispatch:"), command("Tab > Pin Tab", action: "dispatch:"), command("Tab > Mute Site", action: "dispatch:"),
            command("View > Basic", "cmd+1", action: "mode:"), command("View > Scientific", "cmd+2", action: "mode:"), command("View > Programmer", "cmd+3", action: "mode:"),
            command("Profile > Edit", action: "dispatch:"), command("Profile > Add", action: "dispatch:"), command("Profile > Leave", action: "dispatch:")
        ])
        XCTAssertEqual(text, "Tab: New Tab cmd+t; Pin Tab; Mute Site\nView: Basic cmd+1; Scientific cmd+2; Programmer cmd+3\nProfile: Edit; Add; Leave")
    }

    func testTheSameCommandTwiceCountsOnce() {
        let twice = [command("File > Save As…", "cmd+s", action: "a"), command("File > Save As…", "cmd+shift+s", action: "b")]
        XCTAssertEqual(MenuCommand.text(twice), "File: Save As… cmd+s")
        XCTAssertEqual(MenuCommand.find("Save As", in: twice), .one(0))
        XCTAssertEqual(MenuCommand.find("Save As", in: [command("File > Save As…", enabled: false)] + twice), .one(1))
    }

    // MARK: Finding

    private func refusal(_ asked: String, in menus: [MenuCommand]? = nil) -> String {
        guard case .refused(let why) = MenuCommand.find(asked, in: menus ?? writer) else { XCTFail("\(asked) found one"); return "" }
        return why
    }

    func testTheNameOfTheAppIsNoCommand() {
        let menus = [command("Writer > Settings…"), command("File > New", enabled: false), command("File > Print…"), command("Help > Writer")]
        guard case .refused(let why) = MenuCommand.find("Writer", in: Array(menus.dropLast()), app: "Writer") else { return XCTFail("it is no command") }
        XCTAssertTrue(why.contains("is the app") && why.contains("\"File > Print…\"") && why.contains(PressTargetPolicy.refusedMark), why)
        XCTAssertEqual(MenuCommand.find("Writer", in: menus, app: "Writer"), .one(3), "one that is called like the app is one")
        guard case .refused(let other) = MenuCommand.find("Writer", in: Array(menus.dropLast()), app: "Mail") else { return XCTFail("it is a menu") }
        XCTAssertTrue(other.contains("Settings…"), other)
    }

    func testACommandIsFoundByItsNameOrTheWayToIt() {
        for (asked, path) in [
            ("Paragraph", "Format > Paragraph…"), ("Format > Paragraph…", "Format > Paragraph…"), ("file \u{2192} export \u{2192} pdf", "File > Export > PDF…"),
            ("File > PDF", "File > Export > PDF…"), ("File/Export/PDF", "File > Export > PDF…"), ("Show/Hide Rulers", "View > Show/Hide Rulers"),
            ("File \u{203A} Print", "File > Print…"), ("save as", "File > Save As…")
        ] {
            guard case .one(let index) = MenuCommand.find(asked, in: writer) else { XCTFail(refusal(asked)); continue }
            XCTAssertEqual(writer[index].fullPath, path)
        }
    }

    func testAnotherOneIsNeverChosenInItsPlace() {
        for (asked, why) in [
            ("Save", "There is: \"File > Save As…\""), ("Edit > Paste", "greyed out"), ("Edit > Paragraf", "no menu item is called \"Edit > Paragraf\""),
            ("Export > Paste", "greyed out"), ("Turn into a boat", "no menu item is called \"Turn into a boat\""), ("Don't print", "\"File > Print…\"")
        ] {
            let told = refusal(asked)
            XCTAssertTrue(told.contains(why), told)
            XCTAssertTrue(PressTargetPolicy.isRefusal(told), told)
        }
        _ = refusal(" > ")
    }

    /// The model often gives the app or a menu as the target and the command in another field, and calls the app what everybody
    /// calls it: "Quit Brave Browser" stands as "Quit Brave" in the menu "Brave".
    func testAStepThatNamesItsCommandInAnotherWay() {
        let brave = ["Brave > Settings\u{2026}", "Brave > Hide Brave", "Brave > Hide Others", "Brave > Show All", "Brave > Warn Before Quitting (\u{2318}Q)", "Brave > Quit Brave", "File > New Tab", "File > Print\u{2026}"].map { command($0) }
        func way(_ target: String, label: String? = nil, command: String? = nil, query: String? = nil, in menus: [MenuCommand]? = nil, app: String = "Brave Browser") -> String? {
            MenuCommand.way(meantBy: ActionStep(op: "ax_menu", target: target, query: query, command: command, label: label), in: menus ?? brave, app: app)
        }
        for app in ["Brave Browser", "Brave"] {
            XCTAssertEqual(way(app, label: "Quit Brave"), "Brave > Quit Brave", app)
            XCTAssertEqual(way(app, command: "Quit Brave Browser"), "Brave > Quit Brave", app)
            XCTAssertEqual(way(app, query: "Quit"), "Brave > Quit Brave", app)
            XCTAssertNil(way(app), "nothing says which command")
            XCTAssertNil(way(app, label: "close it for good"), "no command is called that")
        }
        for asked in ["Quit Brave Browser", "Quit", "Brave > Quit", "Brave Browser > Quit Brave Browser"] { XCTAssertEqual(way(asked), "Brave > Quit Brave", asked) }
        XCTAssertEqual(way("Hide"), "Brave > Hide Brave", "never the others")
        XCTAssertNil(way("Quit Chrome"), "that is another app")
        XCTAssertEqual(way("File", label: "Print"), "File > Print\u{2026}")
        XCTAssertNil(way("Quit Brave", label: "Print"), "the target is a command already")
        XCTAssertEqual(way("Quit Chrome", in: [command("Chrome > Hide Google Chrome"), command("Chrome > Quit Google Chrome")], app: "Google Chrome"), "Chrome > Quit Google Chrome")
        XCTAssertEqual(way("Quit", in: [command("Terminal > Quit Terminal"), command("Terminal > Quit and Keep Windows")], app: "Terminal"), "Terminal > Quit Terminal")
        // Two of that name: the model has to say which.
        XCTAssertNil(way("Format", label: "Bold", in: [command("Format > Font > Bold"), command("Format > Text > Bold")], app: "Notes"))
    }

    /// What it finds goes through the same checks as a command that was named right.
    func testAGreyedOutCommandIsFoundAndRefused() throws {
        let edit = [command("Notes > Quit Notes"), command("Edit > Paste", enabled: false)]
        let way = try XCTUnwrap(MenuCommand.way(meantBy: ActionStep(op: "ax_menu", target: "Edit", label: "Paste"), in: edit, app: "Notes"))
        XCTAssertEqual(way, "Edit > Paste")
        XCTAssertTrue(refusal(way, in: edit).contains("greyed out"))
    }

    func testOfTwoWithOneNameTheMenuDecides() {
        let menus = [command("Row > Insert"), command("Column > Insert"), command("Column > Delete", enabled: false), command("Row > Delete")]
        XCTAssertTrue(refusal("Insert", in: menus).hasPrefix("2 menu items are called \"Insert\": \"Row > Insert\", \"Column > Insert\""))
        XCTAssertEqual(MenuCommand.find("Column > Insert", in: menus), .one(1))
        XCTAssertEqual(MenuCommand.find("Delete", in: menus), .one(3), "the only one that can be used")
    }

    func testAKnownCommandIsAskedAgainWhateverItWasThen() {
        let menus = [command("Edit > Paste", enabled: false), command("Row > Insert"), command("Column > Insert")]
        XCTAssertEqual(MenuCommand.known("Paste", in: menus), 0, "greyed out then, maybe not now")
        XCTAssertNil(MenuCommand.known("Insert", in: menus), "which one only the user or a new reading can say")
        XCTAssertNil(MenuCommand.known("Copy", in: menus))
        XCTAssertTrue(PressTargetPolicy.isRefusal(MenuCommand.closedDetail(app: "Mail")))
    }
}

/// The menus are told once per app in a task, and never held up for.
@MainActor
final class MenuTellerTests: XCTestCase {
    private final class App: @unchecked Sendable {
        private let lock = NSLock()
        private var answers: [[MenuCommand]]
        private var asked = 0
        init(_ answers: [[MenuCommand]]) { self.answers = answers }
        var timesRead: Int { lock.withLock { asked } }
        func read(_ pid: pid_t) -> [MenuCommand] {
            lock.withLock {
                asked += 1
                return answers.count > 1 ? answers.removeFirst() : answers[0]
            }
        }
    }

    private let print = [MenuCommand(path: ["File", "Print…"], shortcut: "cmd+p"), MenuCommand(path: ["Window", "My letter"])]

    func testTheyAreToldOnceAndAgainWhenTheRequestWasDropped() async {
        let app = App([print]), teller = MenuTeller(reader: app.read)
        XCTAssertNil(teller.tell(7, name: "Letters", windowTitles: []), "not asked for yet")
        teller.read(7)
        XCTAssertNil(teller.tell(7, name: "Letters", windowTitles: []), "no request waits for them")
        teller.read(7)
        await teller.finishReading()
        XCTAssertEqual(teller.tell(7, name: "Letters", windowTitles: ["My letter", "nt"]), "MENU COMMANDS of Letters, for `ax_menu`:\nFile: Print… cmd+p")
        XCTAssertNil(teller.tell(7, name: "Letters", windowTitles: []), "the model has them")
        teller.takeBack(7)
        XCTAssertNotNil(teller.tell(7, name: "Letters", windowTitles: []))
        teller.read(7)
        XCTAssertEqual(app.timesRead, 1)
        XCTAssertNil(teller.tell(8, name: "Other", windowTitles: []))
    }

    func testTheNameOfTheCommandWithSomeKeys() async {
        let app = App([print]), teller = MenuTeller(reader: app.read)
        teller.read(7)
        XCTAssertNil(teller.name(of: "cmd+p", in: 7), "not read yet")
        await teller.finishReading()
        XCTAssertEqual(teller.name(of: "cmd+p", in: 7), "Print…")
        XCTAssertNil(teller.name(of: "cmd+s", in: 7))
        XCTAssertNil(teller.name(of: "cmd+p", in: 8))
    }

    func testAnAppThatHasNoMenusYetIsAskedAFewTimes() async {
        let app = App([[], print]), teller = MenuTeller(reader: app.read)
        teller.read(7)
        await teller.finishReading()
        XCTAssertNil(teller.tell(7, name: "Letters", windowTitles: []))
        teller.read(7)
        await teller.finishReading()
        XCTAssertNotNil(teller.tell(7, name: "Letters", windowTitles: []))

        let none = App([[]]), other = MenuTeller(reader: none.read)
        for _ in 0..<6 {
            other.read(9)
            await other.finishReading()
        }
        XCTAssertEqual(none.timesRead, MenuTeller.maxTries)
        other.wereTold(10)
        other.read(10)
        XCTAssertEqual(none.timesRead, MenuTeller.maxTries)
    }
}

/// When the picture has to be sharper (rule 10).
final class SharpPictureTests: XCTestCase {
    private func desktop(controls: Int, texts: Int = 0, page: Set<Int>? = nil) -> DesktopContextSnapshot {
        DesktopContextSnapshot(
            appName: "App", bundleID: "x", pid: 1, windowTitle: "W", windowFrame: .zero, screenSize: .zero,
            elements: (0..<controls).map { AXNodeSnapshot(id: $0 + 1, role: "Button", title: "B\($0)", value: nil, x: 0, y: $0 * 20, w: 40, h: 18) },
            secureFieldRects: [], elapsedMs: 1,
            staticAnchors: (0..<texts).map { AXNodeSnapshot(id: -1 - $0, role: "StaticText", title: "T\($0)", value: nil, x: 0, y: $0 * 20, w: 40, h: 18) },
            hasPage: page != nil, pageIDs: page ?? []
        )
    }

    func testAThinListNeedsIt() {
        XCTAssertTrue(ScreenshotPolicy.needsSharpPicture(desktop(controls: 0, texts: 40), missedClick: false))
        XCTAssertTrue(ScreenshotPolicy.needsSharpPicture(desktop(controls: 7), missedClick: false))
        XCTAssertFalse(ScreenshotPolicy.needsSharpPicture(desktop(controls: 8), missedClick: false))
    }

    func testInABrowserOnlyThePageCounts() {
        XCTAssertTrue(ScreenshotPolicy.needsSharpPicture(desktop(controls: 30, page: [1, 2]), missedClick: false))
        XCTAssertFalse(ScreenshotPolicy.needsSharpPicture(desktop(controls: 30, page: Set(1...12)), missedClick: false))
    }

    func testAMissedClickNeedsIt() {
        XCTAssertTrue(ScreenshotPolicy.needsSharpPicture(desktop(controls: 60), missedClick: true))
    }

    func testModelsThatShrinkItAgainDoNotGetIt() {
        XCTAssertTrue(ScreenshotPolicy.takesSharpPicture(usesAnthropicClient: false, modelID: "any"))
        XCTAssertFalse(ScreenshotPolicy.takesSharpPicture(usesAnthropicClient: true, modelID: "claude-haiku-4-5"))
        XCTAssertTrue(ScreenshotPolicy.takesSharpPicture(usesAnthropicClient: true, modelID: "claude-opus-5-6"))
    }

    func testItComesFromTheRealPixels() {
        let sharp = ScreenVisionEngine.aspectPreservingPixelSize(
            logicalSize: CGSize(width: 1440, height: 900), pointPixelScale: 2, maxWidth: 1920, maxLongEdge: 1920
        )
        XCTAssertEqual(sharp.width, 1920)
        XCTAssertEqual(sharp.height, 1200)
    }
}

/// Apps outside the Applications folders.
final class RunningSystemAppTests: XCTestCase {
    private let finder = URL(fileURLWithPath: "/System/Library/CoreServices/Finder.app")
    private let helper = URL(fileURLWithPath: "/System/Library/CoreServices/ControlCenter.app")

    func testAnAppWithADockIconIsFound() {
        let running: [(name: String, url: URL?, hasDockIcon: Bool)] = [("Control Center", helper, false), ("Suchen", finder, true)]
        for name in ["Finder", "finder", "Finder.app", "Suchen"] {
            XCTAssertEqual(SystemToolsEngine.runningSystemApp(named: name, among: running), finder, name)
        }
        XCTAssertNil(SystemToolsEngine.runningSystemApp(named: "Control Center", among: running))
        XCTAssertNil(SystemToolsEngine.runningSystemApp(named: "Find", among: running))
    }

    func testAnAppFromAnywhereElseIsNot() {
        let other = URL(fileURLWithPath: "/Volumes/Disk/Finder.app")
        XCTAssertNil(SystemToolsEngine.runningSystemApp(named: "Finder", among: [("Finder", other, true)]))
    }
}
