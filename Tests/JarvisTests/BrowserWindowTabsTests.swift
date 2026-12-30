import XCTest
@testable import JarvisCore

/// Tabs as the browser's window shows them: titles without addresses (macOS may never say whether Benson may ask the browser).
final class BrowserWindowTabsTests: XCTestCase {
    private typealias Strip = BrowserWindowTabs.Strip

    func testFullScreenShowsTheSameTabsTwice() {
        let strip = Strip(titles: ["Home / X", "Inbox"], active: 0)
        XCTAssertEqual(BrowserWindowTabs.withoutRepeats([strip, strip, Strip(titles: [], active: -1)], strip: { $0 }), [strip])
        let other = Strip(titles: ["Inbox", "Home / X"], active: 0)
        XCTAssertEqual(BrowserWindowTabs.withoutRepeats([strip, other], strip: { $0 }).count, 2)
    }

    func testATabListedTwiceInItsOwnWindowCountsOnce() {
        XCTAssertEqual(BrowserWindowTabs.once([1, 2, 1, 2], isSame: ==), [1, 2])
        XCTAssertEqual(BrowserWindowTabs.once([1, 2, 3], isSame: ==), [1, 2, 3])
    }

    func testTabsAreNumberedAndOnlyTheFrontOneIsActive() {
        let tabs = BrowserWindowTabs.tabs([Strip(titles: ["Home / X", "Inbox"], active: 1), Strip(titles: ["News"], active: 0)])
        XCTAssertEqual(tabs.map(\.title), ["Home / X", "Inbox", "News"])
        XCTAssertEqual(tabs.map(\.window), [1, 1, 2])
        XCTAssertEqual(tabs.map(\.index), [1, 2, 1])
        XCTAssertEqual(tabs.map(\.isActive), [false, true, false])
        XCTAssertTrue(tabs.allSatisfy(\.isFromWindow))
    }

    func testATabIsOnlyClosedWhenItIsGone() {
        let before = [Strip(titles: ["Home / X", "Home / X", "Inbox"], active: 0)]
        XCTAssertTrue(BrowserWindowTabs.isClosed("Home / X", before: before, after: [Strip(titles: ["Home / X", "Inbox"], active: 0)]))
        XCTAssertFalse(BrowserWindowTabs.isClosed("Home / X", before: before, after: before))
        // Another tab went, or the title only changed.
        XCTAssertFalse(BrowserWindowTabs.isClosed("Home / X", before: before, after: [Strip(titles: ["Home / X", "Home / X"], active: 0)]))
        XCTAssertFalse(BrowserWindowTabs.isClosed("Home / X", before: before, after: [Strip(titles: ["Home / X", "Chat", "Inbox"], active: 0)]))
    }

    /// Where a tab has no close button. The menus can be in any language, the shortcut is the same.
    func testOnlyTheCommandForOneTabClosesIt() {
        XCTAssertTrue(BrowserWindowTabs.isCloseTab(character: "W", modifiers: 0))
        XCTAssertFalse(BrowserWindowTabs.isCloseTab(character: "W", modifiers: 1), "Shift: the whole window")
        XCTAssertFalse(BrowserWindowTabs.isCloseTab(character: "W", modifiers: 2), "Option: every other tab")
        XCTAssertFalse(BrowserWindowTabs.isCloseTab(character: "W", modifiers: nil))
        XCTAssertFalse(BrowserWindowTabs.isCloseTab(character: "Q", modifiers: 0))
        XCTAssertFalse(BrowserWindowTabs.isCloseTab(character: nil, modifiers: 0))
    }

    func testASiteIsKnownByTheTitle() {
        func tab(_ title: String, url: String = "") -> BrowserTab { BrowserTab(window: 1, index: 1, url: url, title: title, isActive: false) }
        XCTAssertTrue(BrowserTabs.isOn(tab("Home / X"), site: "x.com"))
        XCTAssertTrue(BrowserTabs.isOn(tab("Lo-fi mix - YouTube"), site: "youtube.com"))
        XCTAssertTrue(BrowserTabs.isOn(tab("Play Chess Online - Chess.com"), site: "www.chess.com"))
        XCTAssertFalse(BrowserTabs.isOn(tab("Xbox news"), site: "x.com"))
        XCTAssertFalse(BrowserTabs.isOn(tab("Inbox"), site: "x.com"))
        XCTAssertTrue(BrowserTabs.isOn(tab("(5) YouTube"), site: "youtube.com"))
        // The name among other words is what a page is about, not where it is.
        XCTAssertFalse(BrowserTabs.isOn(tab("Generation X explained - YouTube"), site: "x.com"))
        XCTAssertFalse(BrowserTabs.isOn(tab("X explained | Example News"), site: "x.com"))
        // A site at an address that nobody says out loud is known by what the user calls it.
        XCTAssertTrue(BrowserTabs.isOn(tab("Plan - Google Docs"), site: "docs.google.com", called: "google docs"))
        XCTAssertTrue(BrowserTabs.isOn(tab("Inbox (3) - sam@example.org - Gmail"), site: "mail.google.com", called: "Gmail"))
        XCTAssertFalse(BrowserTabs.isOn(tab("Plan - Google Docs"), site: "mail.google.com", called: "gmail"))
        // With an address, only the address counts.
        XCTAssertFalse(BrowserTabs.isOn(tab("All about X", url: "https://example.com/x"), site: "x.com"))
        XCTAssertTrue(BrowserTabs.isOn(tab("", url: "https://www.x.com/home"), site: "x.com"))
    }
}
