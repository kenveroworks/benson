import XCTest
@testable import JarvisCore

/// What is said right after Benson did something belongs to it, and a scroll goes where it was meant to go.
final class ExchangeAndScrollTests: XCTestCase {

    // MARK: - The exchange goes on

    func testWordsRightAfterAnExchangeAreNotJudgedByHowTheyBegin() {
        for text in ["Hello, I just explained it to you", "I said you can send it", "I think we are nearly there", "It's far too long like that"] {
            XCTAssertTrue(WakeAndSTTManager.shouldDropOpenMicCommand(text, filterEnabled: true, answerWindowOpen: false, exchangeGoesOn: false), text)
            XCTAssertFalse(WakeAndSTTManager.shouldDropOpenMicCommand(text, filterEnabled: true, answerWindowOpen: false, exchangeGoesOn: true), text)
        }
    }

    func testAnExchangeEnds() {
        let limit = WakeAndSTTManager.exchangeGoesOnFor
        XCTAssertFalse(WakeAndSTTManager.isExchangeGoingOn(last: nil, now: 100))
        XCTAssertTrue(WakeAndSTTManager.isExchangeGoingOn(last: 100, now: 100 + limit - 1))
        XCTAssertFalse(WakeAndSTTManager.isExchangeGoingOn(last: 100, now: 100 + limit + 1))
    }

    /// The model may still say that words in an exchange were for somebody else, when they read like it.
    func testTheModelMayStillLeaveChatterAlone() {
        func couldIgnore(_ command: String) -> Bool {
            IgnorePolicy.ignoreCouldBeHonored(
                fromOpenSession: true, turn: 1, untrustedOrigin: false, command: command, wakeWord: "benson", engagedRecently: true
            )
        }
        XCTAssertTrue(couldIgnore("I think we should leave at six"))
        XCTAssertFalse(couldIgnore("the second one"))
    }

    /// "You didn't mention", a breath, "Benson wrote this": the first half tells who the second is for.
    func testTheNameIsJudgedWithTheWordsJustBeforeIt() {
        let address = SpokenAddress(live: "benson wrote this", wakeWord: "benson", wokeBenson: false)
        XCTAssertEqual(address.following("That's good but you didn't mention").sentence(command: "wrote this for me"),
                       "That's good but you didn't mention Benson wrote this for me")
        let long = address.following((1...30).map { "w\($0)" }.joined(separator: " "))
        XCTAssertEqual(long.lead.split(separator: " ").count, SpokenAddress.maxLeadWords)
        XCTAssertTrue(long.lead.hasSuffix("w30"))
    }

    func testAskingBensonWhyIsAboutWhatItDid() {
        for text in ["why aren't you doing it?", "Why aren't you doing what I asked?", "why can't you see it", "why did you go to the top"] {
            XCTAssertNotEqual(QuickAnswerPolicy.classify(text), .answer, text)
        }
        XCTAssertEqual(QuickAnswerPolicy.classify("why is the sky blue?"), .answer)
        XCTAssertEqual(QuickAnswerPolicy.classify("why do cats purr"), .answer)
    }

    // MARK: - Where a scroll goes

    func testTheWindowInFrontIsScrolledUnlessTheHandWentElsewhereSince() {
        XCTAssertTrue(ScrollAim.followsPointer(handMovedAt: 20, frontChosenAt: 10))
        XCTAssertFalse(ScrollAim.followsPointer(handMovedAt: 5, frontChosenAt: 10))
    }

    func testBensonsOwnMovesAreNotTheHand() {
        let hand = PointerHand()
        XCTAssertEqual(hand.movedAt(lastMove: 10), 10)
        hand.noteOwnMove(at: 20)
        XCTAssertEqual(hand.movedAt(lastMove: 20.01), 10, "Benson moved it: the hand's last move is still the one before")
        XCTAssertEqual(hand.movedAt(lastMove: 25), 25)
    }

    func testATabBarDoesNotScroll() {
        XCTAssertEqual(ScrollAim.canScroll(roles: ["AXRadioButton", "AXTabGroup", "AXWindow"]), false)
        XCTAssertEqual(ScrollAim.canScroll(roles: ["AXButton", "AXToolbar", "AXWindow"]), false)
        XCTAssertEqual(ScrollAim.canScroll(roles: ["AXStaticText", "AXGroup", "AXWebArea"]), true)
        XCTAssertEqual(ScrollAim.canScroll(roles: ["AXTextArea"]), true)
        // An app that draws its own content does not say.
        XCTAssertNil(ScrollAim.canScroll(roles: ["AXGroup", "AXWindow"]))
        XCTAssertNil(ScrollAim.canScroll(roles: ["AXButton", "AXGroup"]))
        XCTAssertNil(ScrollAim.canScroll(roles: []))
    }

    // MARK: - Getting somewhere by scrolling

    private func scroll(_ dy: Int, expect: String? = nil) -> ActionStep { ActionStep(op: "scroll", dy: dy, expect: expect) }

    func testScrollingOnIsNotBeingStuckWhileTheViewMoves() {
        let moved = "OK scroll: " + ScrollAim.result(moved: true), still = "OK scroll: " + ScrollAim.result(moved: false)
        XCTAssertTrue(ScrollAim.isScrollingOn(actions: [scroll(18)], results: [moved]))
        XCTAssertFalse(ScrollAim.isScrollingOn(actions: [scroll(18)], results: [still]))
        XCTAssertFalse(ScrollAim.isScrollingOn(actions: [scroll(18), ActionStep(op: "key", key: "return")], results: [moved]))
        XCTAssertFalse(ScrollAim.isScrollingOn(actions: [], results: []))
        XCTAssertGreaterThan(ScrollAim.mostInARow, 3)
    }

    func testAScrollThatHadToGetSomewhereIsLookedAt() {
        func looks(_ command: String, _ actions: [ActionStep], expect: String? = nil) -> Bool {
            TurnEffectPolicy.scrolledUnseen(actions: actions, expect: expect, command: command)
        }
        XCTAssertTrue(looks("scroll up to the beginning of the last answer", [scroll(18)]))
        XCTAssertTrue(looks("go back to where the recipe starts", [scroll(12)]))
        XCTAssertFalse(looks("scroll up a bit", [scroll(6)]))
        XCTAssertFalse(looks("scroll to the prices", [scroll(-18)], expect: "Prices"))
        XCTAssertFalse(looks("open the second one", [ActionStep(op: "click", x: 1, y: 1)]))
    }

    func testAWordInFrontOfAScrollChangesNothing() {
        for text in ["now scroll up a bit", "but scroll down", "okay now scroll down a little", "no, scroll up"] {
            XCTAssertEqual(WakeAndSTTManager.parseLiveScroll(from: text, lastDirection: nil, inScrollFlow: false)?.isPureScroll, true, text)
        }
        for text in ["now", "no", "right"] {
            XCTAssertNil(WakeAndSTTManager.parseLiveScroll(from: text, lastDirection: nil, inScrollFlow: false), text)
        }
    }

    // MARK: - No question about what is there already

    func testTheTerminalInFrontNeedsNoQuestion() {
        var context = SafetyOutboundContext()
        context.runsNext = "npm run deploy"
        func risk(front: String) -> SafetyRisk? {
            SafetyGate.evaluateRisk(for: ActionStep(op: "open_app", target: "Terminal"), frontmostApp: front, webTainted: true, outbound: context)
        }
        XCTAssertNil(risk(front: "Terminal"), "it is open already, so the line is asked about when it is typed")
        XCTAssertNotNil(risk(front: "Brave Browser"))
    }

    /// A terminal with a spinner in it never stands still: that must not hold up every scroll and every app switch.
    func testASpinnerDoesNotHoldUpTheNextStep() {
        let window = CGRect(x: 0, y: 32, width: 1_500, height: 900)
        let spinner = CGRect(x: 20, y: 800, width: 260, height: 18), counter = CGRect(x: 1_300, y: 860, width: 120, height: 18)
        func again(_ rects: [CGRect]?, seen: [CGRect]) -> Bool {
            SettleChangeClassifier.onlyPatchesAgain(rects, seen: seen, windows: [window])
        }
        XCTAssertTrue(again([spinner], seen: [spinner]))
        XCTAssertTrue(again([spinner, counter], seen: [counter, spinner]))
        // The scroll itself, a menu that opens, and a frame that says nothing about what changed.
        XCTAssertFalse(again([window], seen: [spinner, window]))
        XCTAssertFalse(again([spinner, CGRect(x: 600, y: 300, width: 200, height: 160)], seen: [spinner]))
        XCTAssertFalse(again(nil, seen: [spinner]))
        XCTAssertFalse(again([spinner], seen: []))
        // Where a spinner means "still loading", it is waited out as before.
        for op in ["click", "press", "key", "hotkey", "open_url"] { XCTAssertEqual(SettleProfile.forOp(op)?.patchesMayMove, false, op) }
        for op in ["scroll", "type_text", "open_app"] { XCTAssertEqual(SettleProfile.forOp(op)?.patchesMayMove, true, op) }
    }

    func testSmallWordsSoundAsInsideASentence() {
        XCTAssertEqual(EnglishSounds.withWeakForms("ˈOpᵊn ði wˈɪndO"), "ˈOpᵊn ðə wˈɪndO")
        XCTAssertEqual(EnglishSounds.withWeakForms("ði ˈæp"), "ði ˈæp")
        XCTAssertEqual(EnglishSounds.withWeakForms("A pˈAʤ tu ɹˈid"), "ɐ pˈAʤ tə ɹˈid")
        XCTAssertEqual(EnglishSounds.withWeakForms("ði ˈA pˈi ˈI kˈi"), "ði ˈA pˈi ˈI kˈi", "the API key")
        XCTAssertEqual(EnglishSounds.withWeakForms("wˌʌt tu"), "wˌʌt tu", "at the end it stays as it is")
    }
}
