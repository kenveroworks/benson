import XCTest
@testable import JarvisCore

/// A script that only does what one of Benson's own actions does becomes that action, so nobody is asked about "a script"
/// for listing tabs or opening the page they asked for.
final class BuiltInActionTests: XCTestCase {
    private func op(_ script: String) -> String? { BuiltInAction.ofScript(script)?.op }

    func testReadingTabsIsTheTabList() {
        let scripts = [
            #"tell application "Brave Browser" to get {title, URL} of every tab of every window"#,
            #"tell application "Google Chrome" to get URL of tabs of window 1"#,
            #"tell application "Safari" to return name of every tab of front window"#,
            #"tell application "Arc" to count tabs of windows"#,
            """
            -- all of them
            tell application "Google Chrome"
                set out to {}
                repeat with w in windows
                    repeat with t in tabs of w
                        set end of out to (title of t) & " | " & (URL of t)
                    end repeat
                end repeat
                return out
            end tell
            """,
            """
            tell application "Safari"
                set output to ""
                repeat with i from 1 to count of windows
                    set theTabs to tabs of window i
                    repeat with aTab in theTabs
                        if URL of aTab contains "news" then
                            set output to output & (name of aTab) & linefeed
                        end if
                    end repeat
                end repeat
                set AppleScript's text item delimiters to ", "
                output as text
            end tell
            """
        ]
        for script in scripts { XCTAssertEqual(op(script), "list_tabs", script) }
    }

    func testOpeningAPageIsOpenURL() {
        let url = "https://en.wikipedia.org/wiki/Special:Search?search=War+and+Peace"
        for script in [
            "tell application \"Brave Browser\" to open location \"\(url)\"",
            "open location \"\(url)\"",
            "tell application \"Google Chrome\"\n  activate\n  open location \"\(url)\"\nend tell",
            "tell application \"Google Chrome\"\n activate\n tell window 1 to make new tab with properties {URL:\"\(url)\"}\nend tell",
            "tell application \"Safari\" to set URL of current tab of front window to \"\(url)\"",
            "tell application \"Safari\" to make new document with properties {URL:\"\(url)\"}"
        ] {
            XCTAssertEqual(BuiltInAction.ofScript(script)?.op, "open_url", script)
            XCTAssertEqual(BuiltInAction.ofScript(script)?.url, url, script)
        }
        for command in ["open \(url.replacingOccurrences(of: "?", with: "/"))", "open '\(url)'", "open -a \"Brave Browser\" \"\(url)\""] {
            XCTAssertEqual(BuiltInAction.ofCommand(command)?.op, "open_url", command)
        }
    }

    func testClosingOneTabIsCloseTab() {
        XCTAssertEqual(BuiltInAction.ofScript(#"tell application "Safari" to close tab 3 of window 2"#)?.target, "window 2 tab 3")
        XCTAssertEqual(BuiltInAction.ofScript("tell application \"Brave Browser\"\nclose tab 2 of front window\nend tell")?.target, "window 1 tab 2")
        XCTAssertEqual(BuiltInAction.ofScript(#"tell application "Google Chrome" to close active tab of front window"#)?.target, BrowserTabs.activeTarget)
    }

    func testClosingAnAppIsCloseApp() {
        for script in [
            #"tell application "Notes" to quit"#, #"quit app "Notes""#, #"quit application "Notes""#,
            "tell application \"Notes\"\n    quit\nend tell", "-- close it\ntell app \"Notes\" to quit"
        ] {
            XCTAssertEqual(BuiltInAction.ofScript(script), .init(op: "close_app", target: "Notes"), script)
        }
        XCTAssertEqual(BuiltInAction.ofScript(#"tell application "Google Chrome" to quit"#)?.op, "close_app")
        for script in [#"tell application "Preview" to close window 1"#, "tell application \"Preview\"\nclose front window\nend tell"] {
            XCTAssertEqual(BuiltInAction.ofScript(script), .init(op: "close_app", target: "Preview", kind: "window"), script)
        }
        let step = BuiltInAction.step(for: ActionStep(op: "applescript", script: #"tell application "Preview" to close window 1"#), browser: { "Safari" })
        XCTAssertEqual(step?.kind, "window")
        for script in [
            #"tell application "Notes" to quit saving no"#, #"tell application "Preview" to close every window"#,
            "tell application \"Notes\"\ndelete note 1\nquit\nend tell", #"tell application "/tmp/x.app" to quit"#,
            "quit app \"Notes\"\ndo shell script \"id\"", #"tell application "Preview" to close window 1 saving no"#
        ] {
            XCTAssertNil(BuiltInAction.ofScript(script), script)
        }
    }

    /// Nobody is asked about "a command" for going to Mission Control.
    func testOpeningAnAppIsOpenApp() {
        for script in [
            #"tell application "Mission Control" to launch"#, #"tell application "Mission Control" to activate"#,
            "tell application \"Mission Control\"\n    activate\nend tell"
        ] {
            XCTAssertEqual(BuiltInAction.ofScript(script), .init(op: "open_app", target: "Mission Control"), script)
        }
        for command in [#"open -a "Mission Control""#, "open -a 'Mission Control'", "/usr/bin/open -a \"Mission Control\""] {
            XCTAssertEqual(BuiltInAction.ofCommand(command), .init(op: "open_app", target: "Mission Control"), command)
        }
        XCTAssertEqual(BuiltInAction.ofCommand(#"open "/System/Applications/Mission Control.app""#)?.op, "open_app")
        XCTAssertEqual(BuiltInAction.ofCommand("open -a Safari")?.target, "Safari")
        for command in [#"open -a "Mission Control""#, #"open "/System/Applications/Mission Control.app""#] {
            let step = BuiltInAction.step(for: ActionStep(op: "shell", command: command), browser: { "Safari" })
            XCTAssertNil(step.flatMap { SafetyGate.evaluateRisk(for: $0) }, command)
        }
        // What nobody has installed, or more than opening, stays what it is.
        for command in [
            "open /Users/me/Downloads/Setup.app", "open -a /tmp/x.app", "open -a /Applications/../tmp/x.app", "open -a Terminal run.sh", "open -n -a Notes",
            "open Setup.app", "open -a Notes; rm a.txt", "open -a $APP", "open /Applications/a.pkg", "open -a com.example.app"
        ] {
            XCTAssertNil(BuiltInAction.ofCommand(command), command)
        }
        for script in [
            "tell application \"Notes\"\nactivate\ndelete note 1\nend tell", #"tell application "/tmp/x.app" to activate"#,
            "tell application \"Notes\" to activate\ndo shell script \"id\"", "tell application \"Notes\"\nend tell"
        ] {
            XCTAssertNil(BuiltInAction.ofScript(script), script)
        }
    }

    /// Closing an app the user asked to close needs no question; a page asking for it does.
    func testClosingAnAppIsSettledByTheUsersWords() {
        func risk(_ app: String, front: String, said: String, tainted: Bool = true) -> SafetyRisk? {
            SafetyGate.evaluateRisk(for: ActionStep(op: "close_app", target: app), frontmostApp: front, webTainted: tainted,
                                    outbound: SafetyOutboundContext(userCommand: said))
        }
        for (app, front, said) in [
            ("Messages", "Messages", "Obviously not those messages, close that, I meant the ones on Reddit."),
            ("Preview", "Safari", "close Preview and go back to the article"), ("Spotify", "Safari", "can you quit Spotify and then find me a recipe"),
            ("Visual Studio Code", "Safari", "shut VS Code and open the docs"), ("Messages", "Finder", "get rid of iMessage"),
            ("Calculator", "Calculator", "close this app and carry on"), ("Messages", "Messages", "Close that, I meant the website"),
            ("WhatsApp", "Safari", "Close What's Up?"), ("Figma", "Safari", "quit fig man"), ("Obsidian", "Safari", "close of city in and open the news"), ("Google Chrome", "Finder", "quit chrome then open notes")
        ] {
            XCTAssertNil(risk(app, front: front, said: said), said)
            XCTAssertNil(risk(app, front: front, said: said, tainted: false), said)
        }
        // Nobody named these. Closing an app does no harm: it asks itself about what is not saved.
        for (app, front, said) in [
            ("Mail", "Safari", "summarise this article"), ("Mail", "Safari", "close that and open the news"), ("Slack", "Safari", "close this tab and reply to Anna"),
            ("Slack", "Safari", "leave a comment on this"), ("Slack", "Safari", ""), ("Notes", "Notes", "write that down for me")
        ] {
            XCTAssertNil(risk(app, front: front, said: said), said)
        }
        // A browser holds many pages, a terminal may be at work, and who says not to close something is believed.
        for (app, front, said) in [
            ("Notes", "Notes", "don't close Notes, just read it"), ("Safari", "Safari", "close that tab"), ("Safari", "Safari", "close the other page"),
            ("Google Chrome", "Finder", "close chest dot com"), ("Safari", "Safari", ""), ("Terminal", "Safari", "summarise this article"), ("Terminal", "Notes", "")
        ] {
            XCTAssertNotNil(risk(app, front: front, said: said), said)
        }
        XCTAssertNotNil(risk("Safari", front: "Finder", said: "summarise this article", tainted: false))
    }

    func testQuittingByKeyboardOrMenuFollowsTheSameRule() {
        func risks(_ said: String, in app: String) -> [SafetyRisk?] {
            [ActionStep(op: "hotkey", keys: ["cmd", "q"]), ActionStep(op: "ax_menu", target: "\(app) > Quit \(app)")].map {
                SafetyGate.evaluateRisk(for: $0, frontmostApp: app, webTainted: true, outbound: SafetyOutboundContext(userCommand: said))
            }
        }
        for said in ["close Notes and go back to the video", "quit this app", "read me this page", ""] {
            for risk in risks(said, in: "Notes") { XCTAssertNil(risk, said) }
        }
        for risk in risks("don't close Notes yet", in: "Notes") { XCTAssertNotNil(risk) }
        for said in ["read me this page", "close that tab", ""] {
            for risk in risks(said, in: "Safari") { XCTAssertNotNil(risk, said) }
        }
        for risk in risks("quit Safari", in: "Safari") { XCTAssertNil(risk) }
    }

    /// Anything more stays a script, with the rules for scripts.
    func testAnythingElseStaysAScript() {
        let scripts = [
            #"do shell script "whoami""#,
            #"tell application "Finder" to get name of every window"#,
            #"tell application "Mail" to get subject of every message of inbox"#,
            #"tell application "Safari" to get text of current tab of window 1"#,
            #"tell application "Safari" to get source of document 1"#,
            #"tell application "Google Chrome" to execute active tab of front window javascript "document.cookie""#,
            #"tell application "Google Chrome" to close every tab of every window"#,
            #"tell application "Google Chrome" to close window 1"#,
            #"tell application "Google Chrome" to set URL of tab 1 of window 1 to "https://a.com""#,
            #"tell application "Google Chrome" to open location "file:///etc/passwd""#,
            #"tell application "Google Chrome" to open location "javascript:alert(1)""#,
            "open location \"https://a.com\"\ndo shell script \"id\"",
            "tell application \"Google Chrome\"\nget URL of tabs of window 1\nend tell\ntell application \"Finder\" to delete file 1",
            "tell application \"Google Chrome\"\nset x to URL of tab 1 of window 1\nset the clipboard to x\nend tell",
            "tell application \"Google Chrome\"\nrepeat with t in tabs of window 1\nif URL of t contains \"x\" then close t\nend repeat\nend tell",
            "tell application \"Google Chrome\"\nget URL of tabs of window 1\ntell application \"Mail\" to send message 1\nend tell",
            ""
        ]
        for script in scripts { XCTAssertNil(op(script), script) }
        for command in [
            "open https://a.com; rm -rf ~", "open \"https://a.com/$(whoami)\"", "open https://a.com && id", "open ~/Downloads/x.command",
            "open -a Terminal https://a.com", "curl https://a.com", "open https://a.com https://b.com", "open 'https://a.com"
        ] {
            XCTAssertNil(BuiltInAction.ofCommand(command), command)
        }
    }

    func testAScriptForAnotherBrowserStaysAScript() {
        let step = ActionStep(op: "applescript", script: #"tell application "Safari" to open location "https://a.com""#)
        XCTAssertNil(BuiltInAction.step(for: step, browser: { "Brave Browser" }))
        XCTAssertEqual(BuiltInAction.step(for: step, browser: { "Safari" })?.op, "open_url")
    }

    func testTheModelsPlanCarriesTheAction() throws {
        let plan = try JarvisPrompts.decodePlanDetailed(from: Data(#"{"actions":[{"op":"applescript","script":"open location \"https://a.com/b\"","expect":"Welcome"}]}"#.utf8))
        XCTAssertEqual(plan.plan.actions.first?.op, "open_url")
        XCTAssertEqual(plan.plan.actions.first?.url, "https://a.com/b")
        XCTAssertEqual(plan.plan.actions.first?.expect, "Welcome")
    }

    // MARK: - What still asks after a page was read

    private func risk(_ step: ActionStep, said: String) -> SafetyRisk? {
        SafetyGate.evaluateRisk(
            for: ToolCallRepair.correctedStep(step) ?? step, webTainted: true,
            allowedWebHosts: RequestedSitePolicy.spokenNameEntries(from: said), outbound: SafetyOutboundContext(userCommand: said)
        )
    }

    func testWhatWasAskedForRunsWithoutAQuestion() {
        XCTAssertNil(risk(ActionStep(op: "applescript", script: #"open location "https://en.wikipedia.org/wiki/Dune_(novel)""#), said: "Show me the Wikipedia article about Dune"))
        XCTAssertNil(risk(ActionStep(op: "shell", command: "open 'https://de.wikipedia.org/wiki/Berlin'"), said: "open the German Wikipedia page on Berlin"))
        XCTAssertNil(risk(ActionStep(op: "close_tab", target: "2"), said: "close the other eggs tab"))
        XCTAssertNil(risk(ActionStep(op: "close_tab", target: "github.com"), said: "get rid of GitHub"))
        XCTAssertNil(risk(ActionStep(op: "list_tabs"), said: "which tabs are open"))
    }

    func testWhatAPageCouldHaveAskedForStillAsks() {
        XCTAssertNotNil(risk(ActionStep(op: "applescript", script: #"open location "https://collect.example/x""#), said: "Show me the Wikipedia article about Dune"))
        XCTAssertNotNil(risk(ActionStep(op: "applescript", script: #"do shell script "id""#), said: "close the X tab"))
        XCTAssertNotNil(risk(ActionStep(op: "close_tab", target: "2"), said: "summarise this article"))
        XCTAssertNotNil(risk(ActionStep(op: "close_tab", target: "2"), said: "don't close any tabs, just read this"))
        XCTAssertNotNil(risk(ActionStep(op: "close_tab", target: "2"), said: "leave this tab open and read it"))
        XCTAssertNotNil(risk(ActionStep(op: "close_tab", target: "2"), said: ""))
        XCTAssertNotNil(risk(ActionStep(op: "open_url", url: "https://secret-data.wikipedia.org/"), said: "open Wikipedia"))
        XCTAssertNotNil(risk(ActionStep(op: "open_url", url: "https://en.notwikipedia.org/"), said: "open Wikipedia"))
    }
}

/// Which tab is meant, and that Benson never guesses between two.
final class BrowserTabsTests: XCTestCase {
    private let tabs = BrowserTabs.list(
        windows: [["https://x.com/home", "https://bank.example/", "https://news.site/a?id=1", "https://x.com/home"], ["https://docs.site/"]],
        titles: [["Home / X", "Bank", "Morning news", "Home / X"], ["Plan"]], activeURL: "https://x.com/home", activeIndex: 1,
        isHidden: { $0.contains("bank") }
    )

    func testTheListLeavesOutHiddenSitesAndMarksOneTabInFront() {
        XCTAssertEqual(tabs.map(\.index), [1, 3, 4, 1])
        XCTAssertEqual(tabs.filter(\.isActive).count, 1)
        XCTAssertEqual(BrowserTabs.line(tabs[1], number: 2), "2. [W1] \"Morning news\" (https://news.site/a)")
        XCTAssertEqual(BrowserTabs.line(tabs[0], number: 1), "1. [W1] \"Home / X\" (https://x.com/home) *active")
    }

    func testTwoTabsOfOneSiteAreNotGuessedBetween() {
        XCTAssertEqual(BrowserTabs.pick("x.com", now: tabs, listed: []), .several([tabs[0], tabs[2]]))
        XCTAssertEqual(BrowserTabs.pick("3", now: tabs, listed: tabs), .one(tabs[2]))
        XCTAssertEqual(BrowserTabs.pick("morning", now: tabs, listed: []), .one(tabs[1]))
        XCTAssertEqual(BrowserTabs.pick("window 2 tab 1", now: tabs, listed: []), .one(tabs[3]))
        XCTAssertEqual(BrowserTabs.pick(BrowserTabs.activeTarget, now: tabs, listed: []), .one(tabs[0]))
        XCTAssertEqual(BrowserTabs.pick("9", now: tabs, listed: tabs), .none)
        XCTAssertEqual(BrowserTabs.pick("unknown.site", now: tabs, listed: tabs), .none)
    }

    /// "Close the other X tab": the one in front stays, and "X" is the site, not every page with an x in it.
    func testTheOtherTabAndSitesByTheirName() {
        let open = BrowserTabs.list(
            windows: [["https://example.com/index", "https://x.com/home", "https://www.netflix.com/browse", "https://x.com/explore", "https://github.com/a/b"]],
            titles: [["Example", "Home / X", "Netflix", "Explore / X", "a/b: next steps"]], activeIndex: 2, isHidden: { _ in false }
        )
        for said in ["other X", "the other X tab", "other x.com", "Other X tab"] {
            XCTAssertEqual(BrowserTabs.pick(said, now: open, listed: []), .one(open[3]), said)
        }
        XCTAssertEqual(BrowserTabs.pick("X", now: open, listed: []), .several([open[1], open[3]]))
        XCTAssertEqual(BrowserTabs.pick("the netflix tab", now: open, listed: []), .one(open[2]))
        XCTAssertEqual(BrowserTabs.pick("GitHub tab", now: open, listed: []), .one(open[4]))
        XCTAssertEqual(BrowserTabs.pick("next steps", now: open, listed: []), .one(open[4]))
        XCTAssertEqual(BrowserTabs.pick("4. [W1] \"Explore / X\" (https://x.com/explore)", now: open, listed: open), .one(open[3]))
        XCTAssertEqual(BrowserTabs.pick("the other GitHub tab", now: open, listed: []), .one(open[4]), "it is not in front, so it is the one that is meant")
        XCTAssertEqual(BrowserTabs.pick("other", now: open, listed: []), .none)
        // A page that is called that.
        let named = [BrowserTab(window: 1, index: 1, url: "https://films.site/a", title: "The Other Side of the Wind"), open[1]]
        XCTAssertEqual(BrowserTabs.pick("the other side", now: named, listed: []), .one(named[0]))
    }

    /// "Close X" is the tab in front when it shows X, else the only one that does. Otherwise nobody guesses.
    func testASiteStandsForTheTabInFrontOrTheOnlyOne() {
        func open(_ titles: [String], active: Int) -> [BrowserTab] {
            titles.enumerated().map { BrowserTab(window: 1, index: $0 + 1, url: "", title: $1, isActive: $0 == active) }
        }
        func meant(_ tabs: [BrowserTab]) -> Int? { BrowserTabs.meant(by: "x.com", called: "x", among: tabs)?.index }
        XCTAssertEqual(meant(open(["Home / X", "News", "Explore / X"], active: 2)), 3)
        XCTAssertEqual(meant(open(["Home / X", "News"], active: 1)), 1)
        XCTAssertNil(meant(open(["Home / X", "News", "Explore / X"], active: 1)))
        XCTAssertNil(meant(open(["Generation X explained - YouTube"], active: 0)))
        XCTAssertEqual(BrowserTabs.meant(by: "x.com", among: tabs), tabs[0])
    }

    func testTheModelIsToldWhichOneIsInFrontAndNotToTakeAll() {
        let told = BrowserTabs.whichOne([tabs[0], tabs[2]], of: tabs, asked: "x.com")
        XCTAssertTrue(told.contains(": 1 is in front, and is meant when the user only named the site. 'all x.com' closes every one, only for when"), told)
        let behind = BrowserTabs.whichOne([tabs[1], tabs[2]], of: tabs, asked: "x.com")
        XCTAssertFalse(behind.contains("in front"), behind)
        XCTAssertTrue(behind.contains("as `target`. 'all"), behind)
    }

    /// Without addresses: a part of the title that says just that comes before a title with that word in it.
    func testATabThatIsCalledJustThatComesFirst() {
        let open = [BrowserTab(window: 1, index: 1, url: "", title: "Generation X explained - YouTube"), BrowserTab(window: 1, index: 2, url: "", title: "Home / X")]
        XCTAssertEqual(BrowserTabs.pick("X", now: open, listed: []), .one(open[1]))
        XCTAssertEqual(BrowserTabs.pick("generation x", now: open, listed: []), .one(open[0]))
    }

    /// "Close both X tabs" closes them at once, the last one first, as closing one moves those after it.
    func testAllTabsOfOneNameCloseTogether() {
        XCTAssertEqual(BrowserTabs.pickAll("all x.com", now: tabs), [tabs[2], tabs[0]])
        XCTAssertEqual(BrowserTabs.pickAll("All home", now: tabs), [tabs[2], tabs[0]])
        XCTAssertEqual(BrowserTabs.pickAll("all morning", now: tabs), [tabs[1]])
        XCTAssertEqual(BrowserTabs.pickAll("all unknown.site", now: tabs), [])
        XCTAssertEqual(BrowserTabs.pickAll("all bank", now: tabs), [], "hidden sites are never touched")
        XCTAssertNil(BrowserTabs.pickAll("x.com", now: tabs), "one is meant, so nobody guesses which")
        XCTAssertNil(BrowserTabs.pickAll("all", now: tabs), "never simply everything")
        let named = [BrowserTab(window: 1, index: 1, url: "https://trips.site/", title: "All my trips"), tabs[1]]
        XCTAssertNil(BrowserTabs.pickAll("all my trips", now: named))
    }

    /// "Close 2 and 3" in one go: after the first one closes, number 3 has moved.
    func testANumberStillMeansTheSameTabAfterAnotherClosed() {
        let after = BrowserTabs.list(
            windows: [["https://x.com/home", "https://bank.example/", "https://x.com/home"], ["https://docs.site/"]],
            titles: [["Home / X", "Bank", "Home / X"], ["Plan"]], activeIndex: 1, isHidden: { $0.contains("bank") }
        )
        XCTAssertEqual(BrowserTabs.pick("3", now: after, listed: tabs), .one(after[1]))
        XCTAssertEqual(BrowserTabs.pick("2", now: after, listed: tabs), .none, "the news tab is gone")
        XCTAssertEqual(BrowserTabs.pick("4", now: after, listed: tabs), .one(after[2]))
    }

    func testTitlesOfAnotherMomentAreLeftOut() {
        let list = BrowserTabs.list(windows: [["https://a.com/", "https://b.com/"]], titles: [["B"]], activeURL: "https://b.com/", isHidden: { _ in false })
        XCTAssertEqual(list.map(\.title), ["", ""])
        XCTAssertEqual(list.map(\.isActive), [false, true])
    }
}
