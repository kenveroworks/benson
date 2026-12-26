import CoreGraphics
import XCTest
@testable import JarvisCore

/// Where a command says to go when the name alone does not settle it: a word that is an app and a part of the page, and
/// a name that was heard wrong.
final class SpokenPlacesTests: XCTestCase {

    // MARK: - A word that is an app and a part of the page

    func testGoingToAnEverydayWordMayMeanThePage() {
        for (said, word) in [
            ("Go to my messages.", "messages"), ("open my messages", "messages"), ("take me to the calendar", "calendar"),
            ("show me my photos", "photos"), ("pull up my notes and read the first one", "notes"), ("Go to messages", "messages"),
            ("navigate to my contacts, then open the first", "contacts"), ("switch to my mail", "mail")
        ] {
            XCTAssertEqual(SpokenPlaces.partOfPage(in: said), word, said)
        }
    }

    /// These name the app or the site, so they stay instant.
    func testNamingTheAppIsNotAPartOfThePage() {
        for said in [
            "Open Notes", "open Messages", "launch Calendar", "start Music", "open iMessage", "go to the Messages app", "open my Notes app",
            "go to YouTube", "open Spotify", "take me to GitHub", "switch to Notes", "close my messages", "what are my messages",
            "go to chess.com", "read my messages"
        ] {
            XCTAssertNil(SpokenPlaces.partOfPage(in: said), said)
        }
    }

    // MARK: - Names

    func testOnlyNamesThatAreNothingAreLookedUp() {
        XCTAssertEqual(SpokenPlaces.unsettledNames(in: "close X and go back to my claw chapter"), ["claw chapter"])
        XCTAssertEqual(SpokenPlaces.unsettledNames(in: "Pause that. Then switch back to the lynn ear window, please"), ["lynn ear window"])
        XCTAssertEqual(SpokenPlaces.unsettledNames(in: "open the bud jet sheet and scroll down"), ["bud jet sheet"])
        for said in [
            "go to YouTube and play some jazz", "go back to my Claude chat", "close that and open the GitHub tab", "go to chess.com and start a game",
            "summarise this page", "scroll down and click the second one", "write back to Anna and say yes", "start a timer and open Notes",
            "go back to my messages"
        ] {
            XCTAssertEqual(SpokenPlaces.unsettledNames(in: said), [], said)
        }
    }

    private func tabs(_ titles: [(String, String)]) -> [NamedThing] { NameCatalog.tabs(titles.map { (title: $0.0, url: $0.1) }) }

    private var open: [NamedThing] {
        tabs([
            ("Claude", "https://claude.ai/chat/1"), ("Trello | Launch board", "https://trello.com/b/1"), ("Asana - Home", "https://app.asana.com/0"),
            ("Grafana", "https://grafana.example.com/d/1"), ("Zillow: Homes for sale", "https://www.zillow.com"),
            ("Household budget - Google Sheets", "https://docs.google.com/spreadsheets/d/1"), ("Hulu", "https://www.hulu.com/home")
        ]) + NameCatalog.windows([
            .init(windowID: 1, pid: 1, appName: "Ghostty", bundleID: "a", title: "zsh", bounds: .zero),
            .init(windowID: 2, pid: 2, appName: "Obsidian", bundleID: "b", title: "Thesis outline - Vault", bounds: .zero),
            .init(windowID: 3, pid: 3, appName: "Blender", bundleID: "c", title: "", bounds: .zero)
        ])
    }

    /// None of these were used to choose the limits.
    func testMisheardNamesFindWhatIsOpen() {
        for (heard, meant) in [
            ("claw chapter", "Claude"), ("clod chat", "Claude"), ("trail oh board", "Trello"), ("tray low tab", "Trello"), ("a sauna page", "Asana"),
            ("graph anna tab", "Grafana"), ("pillow page", "Zillow"), ("who loo tab", "Hulu"), ("goes tea window", "Ghostty"),
            ("of city in window", "Obsidian"), ("obsidian", "Obsidian"), ("lender window", "Blender"), ("house hold budget", "Household budget"),
            ("thesis out line", "Thesis outline")
        ] {
            let found = SpokenPlaces.closest(to: heard, among: open)
            XCTAssertTrue(found.first?.shown.contains(meant) == true, "\(heard): \(found.map(\.shown))")
        }
    }

    func testNothingIsSaidWhenNothingSoundsAlike() {
        for heard in ["photosynthesis", "second paragraph", "previous question", "top comment", "wifi password"] {
            XCTAssertEqual(SpokenPlaces.closest(to: heard, among: open).map(\.shown), [], heard)
        }
    }

    /// A browser window's title can be a page of a hidden site.
    func testABrowserWindowIsNeverNamedByItsPage() {
        let window = NativeOSTools.WindowSummary(windowID: 1, pid: 1, appName: "Google Chrome", bundleID: "a", title: "First National Bank - Accounts", bounds: .zero)
        XCTAssertEqual(NameCatalog.windows([window]).map(\.shown), ["Google Chrome"])
        XCTAssertEqual(SpokenPlaces.closest(to: "first national bank", among: NameCatalog.windows([window])).map(\.shown), [])
    }

    func testTheNoteLeavesTheChoiceToTheModel() {
        let note = SpokenPlaces.misheardNote("claw chapter", closest: Array(SpokenPlaces.closest(to: "claw chapter", among: open).prefix(1)))
        XCTAssertTrue(note.contains("\"Claude\" (open tab)"), note)
        XCTAssertTrue(note.contains("If nothing you see is called"), note)
    }

    // MARK: - Scrolling during a task

    func testOnlyAStepAimedAtTheOldPictureWaits() {
        for step in [ActionStep(op: "click", x: 10, y: 20), ActionStep(op: "zoom", x: 4, y: 4), ActionStep(op: "hover", x: 2, y: 2), ActionStep(op: "drag", x: 1, y: 2)] {
            XCTAssertTrue(MovedPage.aimsAtPicture(step), step.op)
        }
        for step in [
            ActionStep(op: "press", label: "Reply"), ActionStep(op: "ax_press", id: 4), ActionStep(op: "click", id: 4), ActionStep(op: "open_url", url: "https://a.com"), ActionStep(op: "type_text", text: "hi"),
            ActionStep(op: "key", key: "return"), ActionStep(op: "scroll", dy: -6), ActionStep(op: "close_app", target: "Notes")
        ] {
            XCTAssertFalse(MovedPage.aimsAtPicture(step), step.op)
        }
        XCTAssertTrue(MovedPage.wasSkipped(in: ["OK open_url", "ERR click: \(MovedPage.skippedDetail)"]))
        XCTAssertFalse(MovedPage.wasSkipped(in: ["ERR click: missed"]))
    }
}
