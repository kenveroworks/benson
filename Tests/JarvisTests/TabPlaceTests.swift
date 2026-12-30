import XCTest
@testable import JarvisCore

/// A tab called by its place: "the second terminal tab". The same sentences as in `TabPlaceTests.cs`.
final class TabPlaceTests: XCTestCase {
    private func asked(_ command: String) -> String? {
        TabPlace.asked(command).map { asked in
            let place = switch asked.place { case .number(let number): "\(number)"; case .last: "last" }
            return asked.app.isEmpty ? place : "\(place) \(asked.app)"
        }
    }

    func testAPlaceIsUnderstoodInAnyWording() {
        for (said, place) in [
            ("Switch to first terminal tab.", "1 terminal"), ("switch to my second terminal tab", "2 terminal"), ("go to the third tab", "3"),
            ("Benson, can you go to tab 3 please", "3"), ("tab three", "3"), ("tab number 4", "4"), ("the 12th tab", "12"), ("second tab", "2"),
            ("open the 2nd tab in Brave", "2 brave"), ("go back to the first tab", "1"), ("jump to the last tab", "last"), ("last tab", "last"),
            ("show me the fourth tab in my terminal", "4 terminal"), ("take me to the last tab in google chrome", "last google chrome")
        ] { XCTAssertEqual(asked(said), place, said) }
    }

    func testAnythingElseIsLeftAlone() {
        for said in [
            "next tab", "new tab", "close tab", "close the second tab", "move the first tab to the end", "go back to the last tab", "switch to the second to last tab",
            "go to the first tab in the second window", "first tabs", "switch to the first window", "tab 0", "tab 300", "press tab three times and then enter", ""
        ] {
            // What is left over is the name of an app, and none is called that.
            let app = TabPlace.asked(said)?.app(among: ["Terminal", "Brave Browser"]) { $0 }
            XCTAssertNil(app, said)
        }
        XCTAssertNil(TabPlace.asked("switch to the Last Week Tonight tab")?.app(among: ["Terminal", "Brave Browser"]) { $0 })
    }

    func testTheAppThatWasNamed() {
        let apps = ["Slack", "iTerm2", "Terminal", "Brave Browser", "Google Chrome"]
        func meant(_ command: String) -> String? { TabPlace.asked(command)?.app(among: apps) { $0 } }
        XCTAssertEqual(meant("second tab"), "Slack", "the one in front")
        XCTAssertEqual(meant("second terminal tab"), "iTerm2", "any terminal, the one used last")
        XCTAssertEqual(meant("second browser tab"), "Brave Browser")
        XCTAssertEqual(meant("second tab in Brave"), "Brave Browser")
        XCTAssertEqual(meant("second Chrome tab"), "Google Chrome")
        XCTAssertNil(meant("second Safari tab"))
    }

    func testATabThatIsNotThere() {
        XCTAssertEqual(TabPlace.Place.number(3).index(among: 3), 2)
        XCTAssertNil(TabPlace.Place.number(4).index(among: 3))
        XCTAssertEqual(TabPlace.Place.last.index(among: 3), 2)
        XCTAssertNil(TabPlace.Place.last.index(among: 0))
        XCTAssertEqual(TabPlace.Outcome.only(3).reply, "There are only 3 tabs.")
        XCTAssertEqual(TabPlace.Outcome.only(1).reply, "There is only one tab.")
        XCTAssertNil(TabPlace.Outcome.unknown.reply, "the model looks")
    }

    func testGoingThereByName() {
        for said in ["go to Claude", "Benson, take me to Claude", "switch to Claude"] { XCTAssertTrue(WindowSwitch.goesThere(said), said) }
        for said in ["open Claude", "Claude", "launch Claude", "start Claude", ""] { XCTAssertFalse(WindowSwitch.goesThere(said), said) }
    }
}
