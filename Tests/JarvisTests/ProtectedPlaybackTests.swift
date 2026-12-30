import XCTest
@testable import JarvisCore

final class ProtectedPlaybackTests: XCTestCase {
    private typealias Playback = ProtectedPlayback

    func testPlayers() {
        XCTAssertTrue(ProtectedPlayer.isApp(bundleID: "com.apple.TV", name: "TV"))
        XCTAssertTrue(ProtectedPlayer.isApp(bundleID: "com.apple.Safari.WebApp.1", name: "Netflix"))
        XCTAssertFalse(ProtectedPlayer.isApp(bundleID: "com.cycling74.Max", name: "Max"))
        XCTAssertFalse(ProtectedPlayer.isApp(bundleID: nil, name: nil))
        XCTAssertTrue(ProtectedPlayer.unforgivingApps.isSubset(of: ProtectedPlayer.apps))
        XCTAssertFalse(ProtectedPlayer.isApp(bundleID: "com.apple.TV", name: "TV", in: ProtectedPlayer.unforgivingApps))
        for (page, isPlayer) in [
            ("https://www.netflix.com/watch/81", true), ("https://netflix.com", true), ("https://www.espn.com/watch", true),
            ("https://www.amazon.com/gp/video/detail/X", true), ("https://www.amazon.com/gp/videogames", false),
            ("https://notnetflix.com", false), ("https://example.com/www.netflix.com/watch/1", false), ("https://example.com/watch/1", false),
        ] {
            XCTAssertEqual(ProtectedPlayer.isPage(page), isPlayer, page)
        }
    }

    func testPlayingPausingAndLeaving() {
        var state = Playback.State()
        state.apply(1, plays: false, began: 0, at: 0)
        XCTAssertFalse(state.blocks(at: 0), "looking for something to watch")
        for second in [0.0, 50, 100] { state.apply(1, plays: true, began: second, at: second) }
        state.apply(1, plays: false, began: 101, at: 101)
        XCTAssertTrue(state.blocks(at: 107), "the next episode may be loading")
        XCTAssertFalse(state.blocks(at: 108))

        state.apply(1, plays: true, began: 110, at: 110)
        state.apply(nil, plays: false, began: 111, at: 111)
        XCTAssertFalse(state.blocks(at: 111))
        XCTAssertEqual(state.lastPlayer, 1, "it may go on from another app")
    }

    func testLooksThatOverlap() {
        var state = Playback.State()
        state.apply(1, plays: true, began: 1, at: 2)
        state.apply(nil, plays: false, began: 0, at: 3)
        XCTAssertTrue(state.blocks(at: 3), "began before the video was found")
    }

    func testWhatSaysAVideoPlays() {
        func plays(_ type: String, _ name: String, owner: pid_t = 10, for pid: pid_t? = nil, browser: Bool = true, safari: Bool = false) -> Bool {
            Playback.saysItPlays(type: type, name: name, owner: owner, onBehalfOf: pid, player: 10, isBrowser: browser, isSafari: safari)
        }
        XCTAssertTrue(plays("NoDisplaySleepAssertion", "Video Wake Lock"))
        XCTAssertTrue(plays("PreventUserIdleDisplaySleep", "com.apple.WebCore: HTMLMediaElement playback", owner: 20, safari: true))
        XCTAssertTrue(plays("PreventUserIdleSystemSleep", "com.apple.audio.context", owner: 20, for: 10, browser: false))
        // A video in another app or browser, the sound of any tab, and a picture taken of a page.
        XCTAssertFalse(plays("PreventUserIdleDisplaySleep", "com.apple.WebCore: HTMLMediaElement playback", owner: 20))
        XCTAssertFalse(plays("PreventUserIdleSystemSleep", "com.apple.audio.context", owner: 20, for: 10))
        XCTAssertFalse(plays("NoDisplaySleepAssertion", "Capturing"))
    }
}
