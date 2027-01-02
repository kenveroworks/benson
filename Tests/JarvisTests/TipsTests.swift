import AppKit
import SwiftUI
import XCTest
@testable import JarvisCore

/// When a hint is shown, where it stands and how it goes away.
@MainActor
final class TipsTests: XCTestCase {
    private var memory: UserDefaults!
    private var suite = ""
    private let start = Date(timeIntervalSince1970: 1_800_000_000)

    override func setUp() async throws {
        suite = "tips-\(UUID().uuidString)"
        memory = try XCTUnwrap(UserDefaults(suiteName: suite))
    }

    override func tearDown() async throws {
        memory.removePersistentDomain(forName: suite)
        AppState.shared.dismissReply()
    }

    private func later(days: Double = 0, minutes: Double = 0) -> Date { start.addingTimeInterval(days * Tips.day + minutes * 60) }
    private let lookedUp = TaskEnd(how: .done, seconds: 34, wasOnTheWeb: true)
    private func trouble(_ how: TaskEnd.How = .stopped, onFast: Bool = true) -> TaskEnd { TaskEnd(how: how, wasOnFast: onFast) }

    // MARK: - While the user waits

    func testOneThingADayThatTheUserDoesNotKnowYet() {
        let tips = Tips(memory: memory), all = Set(Tip.allCases)
        tips.wasUsed(.ramble)
        var seen: [Tip] = []
        for day in 0..<40 {
            guard let idea = tips.idea(of: all, at: later(days: Double(day))) else { continue }
            tips.wasShown(idea, at: later(days: Double(day)))
            seen.append(idea)
            XCTAssertNil(tips.idea(of: all, at: later(days: Double(day), minutes: 600)), "one a day")
        }
        XCTAssertFalse(seen.contains { [.ramble, .balanced, .background].contains($0) })
        XCTAssertEqual(Set(seen.prefix(9)).count, 9, "each of them once before one comes again")
        XCTAssertEqual(seen.count, 18, "and each twice at most")
        XCTAssertNil(tips.idea(of: [.ramble], at: later(days: 60)))
    }

    func testAnotherSuggestionCountsAndNoMoreMeansNone() {
        let tips = Tips(memory: memory), all = Set(Tip.allCases)
        memory.set(start, forKey: NotesDesk.offeredKey)
        XCTAssertNil(tips.idea(of: all, at: later(minutes: 600)), "notes were offered in a call today")
        XCTAssertFalse(tips.mayShow(.background, at: later(minutes: 600)))
        XCTAssertEqual(tips.idea(of: all, at: later(days: 1)), .ramble)
        memory.set(false, forKey: Tips.isOnKey)
        XCTAssertNil(tips.idea(of: all, at: later(days: 1)))
        XCTAssertFalse(tips.mayShow(.balanced, at: later(days: 1)), "those under a reply as well")
    }

    func testTheLineIsAsWideAsTheBarAndAtMostThreeLinesHigh() {
        for tip in Tip.allCases where tip.isIdea {
            for width: CGFloat in [187, 264] {
                XCTAssertLessThanOrEqual(TipLine.height(tip.text, button: tip.button, width: width), 60, tip.text)
            }
        }
    }

    // MARK: - When

    func testTheCornerIsNamedOnceTheScreenWasTakenForLong() {
        let tips = Tips(memory: memory)
        XCTAssertNil(tips.tip(after: TaskEnd(how: .done, seconds: 9, wasOnTheWeb: true), at: start), "it was quick")
        XCTAssertNil(tips.tip(after: TaskEnd(how: .done, seconds: 60), at: start), "not on the web")
        XCTAssertNil(tips.tip(after: TaskEnd(how: .stopped, seconds: 60, wasOnTheWeb: true), at: start), "it did not work out")
        XCTAssertEqual(tips.tip(after: lookedUp, at: start), .background)
    }

    func testATipComesTwiceAtMostAndAWeekApart() {
        let tips = Tips(memory: memory)
        tips.wasShown(.background, at: start)
        XCTAssertNil(tips.tip(after: lookedUp, at: later(days: 6.9)))
        // Benson has been started again in between.
        let again = Tips(memory: memory)
        XCTAssertEqual(again.tip(after: lookedUp, at: later(days: 7)), .background)
        again.wasShown(.background, at: later(days: 7))
        XCTAssertNil(again.tip(after: lookedUp, at: later(days: 400)), "whoever has read it twice does not want it")
    }

    func testNobodyIsToldWhatTheyKnow() {
        let tips = Tips(memory: memory)
        tips.wasUsed(.background)
        XCTAssertNil(tips.tip(after: lookedUp, at: start))
        XCTAssertFalse(Tips(memory: memory).mayShow(.background, at: later(days: 30)))
        XCTAssertTrue(tips.mayShow(.balanced, at: start), "that one is about something else")
    }

    func testThereIsNoMoreThanOneADay() {
        let tips = Tips(memory: memory)
        tips.wasShown(.background, at: start)
        _ = tips.tip(after: trouble(), at: later(minutes: 60))
        XCTAssertNil(tips.tip(after: trouble(), at: later(minutes: 61)))
        _ = tips.tip(after: trouble(), at: later(days: 1.1))
        XCTAssertEqual(tips.tip(after: trouble(), at: later(days: 1.1, minutes: 1)), .balanced)
    }

    func testBalancedIsNamedWhenFastGoesWrongTwice() {
        let tips = Tips(memory: memory)
        XCTAssertNil(tips.tip(after: trouble(), at: start), "once is no sign of anything")
        XCTAssertNil(tips.tip(after: TaskEnd(how: .done, seconds: 4, wasOnFast: true), at: later(minutes: 1)))
        XCTAssertEqual(tips.tip(after: trouble(.stuck), at: later(minutes: 5)), .balanced)

        let slow = Tips(memory: memory)
        XCTAssertNil(slow.tip(after: trouble(), at: start))
        XCTAssertNil(slow.tip(after: trouble(), at: later(minutes: 11)), "too long ago to belong together")
        XCTAssertEqual(slow.tip(after: trouble(), at: later(minutes: 12)), .balanced)
    }

    func testWhoeverGetsNowhereIsToldSoonerAgain() {
        let tips = Tips(memory: memory)
        /// What comes after each of five tasks that go wrong.
        func five(day: Double, apart: Double = 12) -> [Tip?] {
            (0..<5).map { tips.tip(after: trouble(), at: later(days: day, minutes: Double($0) * apart)) }
        }
        tips.wasShown(.balanced, at: start)
        XCTAssertEqual(five(day: 1.5), [nil, nil, nil, nil, nil], "two days apart even then")
        XCTAssertEqual(five(day: 3), [nil, nil, nil, nil, .balanced])
        tips.wasShown(.balanced, at: later(days: 3))
        XCTAssertEqual(five(day: 6, apart: 20), [nil, nil, nil, nil, nil], "not that many within an hour")
        for day in [7.0, 10] {
            XCTAssertEqual(five(day: day).last, .balanced)
            tips.wasShown(.balanced, at: later(days: day))
        }
        XCTAssertEqual(five(day: 20), [nil, nil, nil, nil, nil], "four times is enough for anybody")
    }

    func testItSaysNothingToThoseWhoAreNotOnFast() {
        let tips = Tips(memory: memory)
        for minute in 0..<4 { XCTAssertNil(tips.tip(after: trouble(onFast: false), at: later(minutes: Double(minute)))) }
        XCTAssertNil(tips.tip(after: trouble(), at: later(minutes: 5)))
        XCTAssertNil(tips.tip(after: trouble(onFast: false), at: later(minutes: 6)))
        XCTAssertNil(tips.tip(after: trouble(), at: later(minutes: 7)), "what went wrong before has nothing to do with Fast")
    }

    // MARK: - What the task was

    func testLookingSomethingUpGoesFromASearchToOtherSites() {
        var trail = WebTrail()
        trail.sawAnApp()
        trail.saw(page: "https://www.example.org/search?q=pancakes")
        trail.saw(page: "https://recipes.example.com/pancakes")
        XCTAssertFalse(trail.isAllThereWas, "two pages are no trouble to anybody")
        trail.saw(page: "https://recipes.example.com/pancakes#comments")
        XCTAssertEqual(trail.pages.count, 2, "a place on the same page")
        trail.saw(page: "https://recipes.example.com/pancakes/fluffy")
        XCTAssertTrue(trail.isAllThereWas, "what was in front before it went to the web does not count")
        trail.sawAnApp()
        XCTAssertFalse(trail.isAllThereWas, "it had something to do in an app as well")
    }

    func testATaskOnOneSiteIsNot() {
        var trail = WebTrail()
        for page in 1...6 { trail.saw(page: "https://mail.example.com/inbox/\(page)") }
        trail.saw(page: "chrome://settings")
        trail.saw(page: "")
        XCTAssertEqual(trail.sites.count, 1)
        XCTAssertFalse(trail.isAllThereWas, "that is mostly where the user is signed in")
    }

    // MARK: - Where it stands

    func testItHangsOnTheReplyAndGoesWithIt() {
        let state = AppState.shared
        state.showReply("The next launch is on Tuesday at 21:40.", autoHideAfter: 6, speak: false)
        XCTAssertTrue(state.show(.background))
        XCTAssertEqual(state.replyText, "The next launch is on Tuesday at 21:40.")
        XCTAssertEqual(state.replyTip, Tip.background.text)
        XCTAssertNil(state.replyActionLabel)
        state.showReply("Something else.", autoHideAfter: 6, speak: false)
        XCTAssertNil(state.replyTip, "the next reply has nothing to do with it")
        XCTAssertTrue(state.show(.background))
        state.dismissReply()
        XCTAssertNil(state.replyTip)
    }

    func testAReplyWithAButtonOfItsOwnIsLeftAlone() {
        let state = AppState.shared
        state.showReply("The key was refused.", autoHideAfter: 6, speak: false, actionLabel: "Open Settings") {}
        XCTAssertFalse(state.show(.balanced))
        XCTAssertEqual(state.replyActionLabel, "Open Settings")
        XCTAssertNil(state.replyTip)
        XCTAssertFalse(state.isReplyButtonATips, "that one stays while the next command runs")
    }

    func testAfterAStopItComesUpByItselfAndItsButtonSwitches() {
        let state = AppState.shared, defaults = UserDefaults.standard
        let effort = state.reasoningEffort, last = state.lastReplyText, used = Tips.usedKey(.balanced), wasUsed = defaults.bool(forKey: used)
        defer {
            state.reasoningEffort = effort
            state.lastReplyText = last
            defaults.set(wasUsed, forKey: used)
        }
        state.reasoningEffort = SimpleEffortLevel.fast.effort
        defaults.set(false, forKey: used)
        state.dismissReply()
        state.lastReplyText = "Done, both are closed."
        XCTAssertTrue(state.show(.balanced))
        XCTAssertEqual(state.replyText, Tip.balanced.text)
        XCTAssertEqual(state.replyActionLabel, "Switch to Balanced")
        XCTAssertTrue(state.isReplyButtonATips, "it goes when the next command comes")
        XCTAssertEqual(state.lastReplyText, "Done, both are closed.", "\u{201C}say that again\u{201D} means the answer")
        state.replyAction?()
        XCTAssertEqual(SimpleEffortLevel(effort: state.reasoningEffort), .balanced)
        XCTAssertFalse(Tips.shared.mayShow(.balanced), "whoever has switched knows how")
    }

    func testTheTipsAreShortAndCallNothingByItsInnerName() {
        for tip in Tip.allCases {
            XCTAssertLessThanOrEqual(tip.text.count, 120, tip.text)
            if tip.isIdea {
                XCTAssertLessThanOrEqual(tip.text.count, 62, "two lines under the bar")
            } else {
                XCTAssertTrue(tip.text.hasPrefix("Tip: "), "so nobody takes it for a part of the answer")
            }
            XCTAssertFalse(tip.text.contains("\u{2014}"))
        }
    }

    // MARK: - The card

    private func card(_ text: String, tip: String?, button: String? = nil, light: Bool = false) -> NSHostingView<some View> {
        let view = TypewriterReplyCardView(fullText: text, useLightSurface: light, tip: tip, actionLabel: button, onAction: button == nil ? nil : {})
        let host = NSHostingView(rootView: view.fixedSize(horizontal: false, vertical: true).padding(24).background(light ? Color.gray : Color(white: 0.9)))
        host.frame = CGRect(origin: .zero, size: host.fittingSize)
        return host
    }

    /// The window is made in this size before the card has been measured.
    func testTheCardIsAsHighAsItIsThoughtToBe() {
        let long = Array(repeating: "The river began as a line of wet stones under the pines, too thin to float a leaf.", count: 12).joined(separator: " ")
        for (text, tip, button) in [
            ("Tuesday at 21:40.", Tip.background.text, nil), ("I stopped halfway.", Tip.balanced.text, "Switch to Balanced"), (long, Tip.balanced.text, "Switch to Balanced"), ("Tuesday at 21:40.", nil, nil),
        ] as [(String, String?, String?)] {
            let real = card(text, tip: tip, button: button).fittingSize.height - 48
            let thought = HUDOverlayController.estimatedReplyCardSize(for: text, hasAction: button != nil, tip: tip).height
            XCTAssertEqual(real, thought, accuracy: 8, "\(text.prefix(30)), tip: \(tip != nil), button: \(button != nil)")
        }
    }

    /// `BENSON_REPLY_SNAPSHOT_DIR=<folder>` writes pictures of the card with a tip.
    func testPictures() throws {
        guard let folder = ProcessInfo.processInfo.environment["BENSON_REPLY_SNAPSHOT_DIR"] else { throw XCTSkip("Set BENSON_REPLY_SNAPSHOT_DIR to look at the cards.") }
        let launch = "The next SpaceX launch is a Starlink mission from Florida on Tuesday at 21:40 your time. You can watch it live on their site."
        for (name, text, tip, button, light) in [
            ("tip-dark", launch, Tip.background.text, nil, false), ("tip-light", launch, Tip.background.text, nil, true),
            ("tip-button", "I\u{2019}m not making progress here. Tell me what to try next.", Tip.balanced.text, "Switch to Balanced", false),
            ("tip-alone", Tip.balanced.text, nil, "Switch to Balanced", true),
        ] as [(String, String, String?, String?, Bool)] {
            let host = card(text, tip: tip, button: button, light: light)
            let window = NSWindow(contentRect: host.frame, styleMask: .borderless, backing: .buffered, defer: false)
            window.isReleasedWhenClosed = false
            window.contentView = host
            window.setFrameOrigin(NSPoint(x: -6_000, y: -6_000))
            window.orderFrontRegardless()
            RunLoop.main.run(until: Date().addingTimeInterval(1.6))
            let picture = try XCTUnwrap(host.bitmapImageRepForCachingDisplay(in: host.bounds))
            host.cacheDisplay(in: host.bounds, to: picture)
            try picture.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: folder).appendingPathComponent("\(name).png"))
            window.close()
        }
    }
}
