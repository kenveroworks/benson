import XCTest
@testable import JarvisCore

/// "Mission Control" and a "show desktop" that was heard wrong. Nothing here opens Mission Control; `FakeScreen` stands in
/// for the Mac.
final class SystemViewTests: XCTestCase {

    // MARK: - The words

    func testAllWindowsAreAskedForByName() {
        for said in ["Mission control.", "mission control", "Benson, open Mission Control please", "show me mission control", "go to the task view", "task view", "open activities"] {
            XCTAssertEqual(SystemViews.asked(said), .allWindows, said)
        }
        for said in [
            "activities", "show my activities on Strava", "what is mission control", "close mission control", "open mission control settings",
            "a mission control room on YouTube"
        ] {
            XCTAssertNil(SystemViews.asked(said), said)
        }
        XCTAssertEqual(SystemViews.asked("show desktop"), .desktop)
        XCTAssertEqual(SystemViews.target("Mission Control"), .allWindows)
        XCTAssertEqual(SystemViews.target("Desktop"), .desktop)
        XCTAssertNil(SystemViews.target("Notes"))
    }

    func testAWordHeardWrongStillSoundsLikeIt() {
        for said in ["Mission controls", "missing control", "emission control", "mission can troll"] {
            XCTAssertEqual(SystemViews.soundsLike(said), .init(view: .allWindows, words: "mission control", isSure: true), said)
        }
        for said in ["Shroud desktop.", "shrewd desktop", "sure desktop", "share desktop"] {
            XCTAssertEqual(SystemViews.soundsLike(said), .init(view: .desktop, words: "show desktop", isSure: false), said)
        }
        for said in ["version control", "permission control", "vision control", "volume control", "remote control", "open docker desktop", "open notes", "show desktop", "mission control"] {
            XCTAssertNil(SystemViews.soundsLike(said), said)
        }
    }

    func testTheyAreTakenAsSoonAsTheyAreSaid() {
        for said in ["show desktop", "mission control", "open mission control"] {
            XCTAssertTrue(VoiceEndpointPolicy.isCompleteInstantCommand(said), said)
            XCTAssertTrue(WakeAndSTTManager.shouldSkipCloudRefine(for: said), said)
        }
    }

    func testTheModelIsAskedAboutBothSentences() {
        let words = EarlyQuestion.wasHeardWrong.words(name: "show desktop", said: "Shroud desktop.")
        XCTAssertEqual(words, "Written down: \"Shroud desktop.\"\nThe other sentence: \"show desktop\"")
        XCTAssertTrue(EarlyQuestion.isFirstStep.words(name: "X", said: "open").hasPrefix("App or site: X"))
    }

    // MARK: - Opening it

    @MainActor
    func testItIsOpenOnceTheDockDrawsIt() async {
        let screen = FakeScreen(.init(panes: 1, picture: 7), shows: [.app: .init(panes: 4, picture: 7)])
        let outcome = await AllWindows.run(on: screen)
        XCTAssertTrue(outcome.worked)
        XCTAssertEqual(outcome.way, .app)
        XCTAssertEqual(screen.tried, [.app])
        XCTAssertEqual(screen.waited, 0)
    }

    @MainActor
    func testAPictureThatChangedIsEnough() async {
        let screen = FakeScreen(.init(panes: 1, picture: 0xFFFF), shows: [.app: .init(panes: 1, picture: 0xFFFF_0000)])
        let outcome = await AllWindows.run(on: screen)
        XCTAssertEqual(outcome.way, .app)
        XCTAssertTrue(outcome.worked)
    }

    /// It is a switch: asked for twice, it closes.
    @MainActor
    func testTheSecondWayIsOnlyTriedWhenNothingChanged() async {
        let still = FakeScreen(.init(panes: 1, picture: 7), shows: [.dock: .init(panes: 4, picture: 9)])
        let second = await AllWindows.run(on: still)
        XCTAssertEqual(second.way, .dock)
        XCTAssertEqual(still.tried, [.app, .dock])

        let unread = FakeScreen(.init(panes: nil), shows: [:])
        let unknown = await AllWindows.run(on: unread)
        XCTAssertTrue(unknown.worked)
        XCTAssertEqual(unread.tried, [.app])
    }

    @MainActor
    func testWhatDidNotOpenIsNotCalledDone() async {
        let nothing = await AllWindows.run(on: FakeScreen(.init(panes: 1, picture: 7), shows: [:]))
        XCTAssertFalse(nothing.worked)
        let missing = await AllWindows.run(on: FakeScreen(.init(panes: 1, picture: 7), shows: [:], unavailable: [.app, .dock]))
        XCTAssertFalse(missing.worked)
    }
}

@MainActor
private final class FakeScreen: AllWindowsShowing {
    private var now: AllWindows.Look
    private let shows: [AllWindows.Way: AllWindows.Look]
    private let unavailable: Set<AllWindows.Way>
    private(set) var tried: [AllWindows.Way] = []
    private(set) var waited = 0.0

    init(_ now: AllWindows.Look, shows: [AllWindows.Way: AllWindows.Look], unavailable: Set<AllWindows.Way> = []) {
        self.now = now
        self.shows = shows
        self.unavailable = unavailable
    }

    func look() async -> AllWindows.Look { now }
    func show(_ way: AllWindows.Way) async -> Bool {
        guard !unavailable.contains(way) else { return false }
        tried.append(way)
        if let after = shows[way] { now = after }
        return true
    }
    func pause(seconds: Double) async { waited += seconds }
}
