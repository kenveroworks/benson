import XCTest
@testable import JarvisCore

/// A message is typed where it goes; then Benson asks, and sends it only when the user is happy with it.
final class MessageAnswerTests: XCTestCase {
    private let english = VoiceLexicon.active

    private func answer(_ said: String, held: Bool = false) -> MessageAnswer {
        MessageAnswer(said, wakeWord: "benson", lexicon: english, isHeldForMedia: held)
    }

    private func risk(_ typed: String, app: String = "Messages", title: String = "Anna", button: String? = nil, said: String, tainted: Bool = false, host: String = "") -> SafetyRisk? {
        let step = button.map { ActionStep(op: "press", label: $0) } ?? ActionStep(op: "key", key: "return")
        return SafetyGate.evaluateRisk(
            for: step, frontmostApp: app, targetElementTitle: button ?? "", webTainted: tainted,
            outbound: SafetyOutboundContext(recentTypedText: typed, windowTitle: title, userDictation: said, destinationRequested: true, pageHost: host)
        )
    }

    // MARK: - When Benson asks

    func testEveryMessageToAPersonIsAskedAboutFirst() throws {
        let said = "message Anna in Messages that I will be there at noon"
        for typed in ["I will be there at noon", "Hi Anna! I will be there at noon, see you soon."] {
            for tainted in [false, true] {
                XCTAssertEqual(try XCTUnwrap(risk(typed, said: said, tainted: tainted)).message, typed)
            }
        }
        XCTAssertNotNil(try XCTUnwrap(risk("See you at noon", app: "Google Chrome", title: "Inbox - Gmail", button: "Send", said: said)).message)
        XCTAssertNotNil(try XCTUnwrap(risk("Shipping today", app: "Google Chrome", title: "Home / X", button: "Post", said: "post shipping today on X")).message)
        XCTAssertNotNil(try XCTUnwrap(risk("Shipping today", app: "Google Chrome", title: "Home / X", button: "Post all", said: "post shipping today on X")).message)
    }

    /// Every message gets Allow and Deny. What is special about one is said first.
    func testWhatTheCardSaysAboutAMessage() throws {
        let said = "message Anna in Messages that I will be there at noon", usual = "Every message needs your OK first."
        func reason(_ typed: String, said: String = said, app: String = "Messages", button: String? = nil, tainted: Bool = true) throws -> String {
            let asked = try XCTUnwrap(risk(typed, app: app, button: button, said: said, tainted: tainted))
            XCTAssertTrue(asked.isSensitive, typed)
            return asked.reason
        }
        XCTAssertEqual(try reason("I will be there at noon"), usual)
        XCTAssertEqual(try reason("See you at 12:30, bus 45 or 101"), usual)
        XCTAssertTrue(try reason("the code is 482913").contains("private"))
        XCTAssertEqual(try reason("the code is 482913", said: "tell Anna the code is 482913"), usual, "their own number")
        XCTAssertTrue(try reason("my card is 4111 1111 1111 1111").contains("private"))
        XCTAssertTrue(try reason("Shipping today", said: "post shipping today on X", app: "Google Chrome", button: "Post").contains("Everyone"))

        // Nobody asked for a message, or for this app.
        func afterAPage(asked: Bool) -> String? {
            var context = SafetyOutboundContext(recentTypedText: "Hello", windowTitle: "Anna")
            context.askedToSend = asked
            return SafetyGate.evaluateRisk(for: ActionStep(op: "key", key: "return"), frontmostApp: "Messages", webTainted: true, outbound: context)?.reason
        }
        XCTAssertNotEqual(afterAPage(asked: false), usual)
        XCTAssertEqual(afterAPage(asked: true), usual)

        // The model can ask for more care, never for less.
        var step = ActionStep(op: "key", key: "return")
        func marked(_ mark: Bool, _ typed: String) -> Bool? {
            step.sensitive = mark
            return SafetyGate.evaluateRisk(for: step, frontmostApp: "Messages", outbound: SafetyOutboundContext(recentTypedText: typed, windowTitle: "Anna"))?.isSensitive
        }
        XCTAssertEqual(marked(true, "I have to see a doctor"), true)
        XCTAssertEqual(marked(false, "the code is 482913"), true)
    }

    func testAPromptToAnAssistantIsAMessageToo_AndOrdinaryButtonsAreNot() {
        let prompt = risk("Explain the tides", app: "Google Chrome", title: "Gemini", button: "Send message", said: "ask Gemini to explain the tides", host: "gemini.google.com")
        XCTAssertEqual(prompt?.message, "Explain the tides")
        XCTAssertEqual(prompt?.isSensitive, false, "in their own words, it says nothing but what goes where")
        XCTAssertEqual(prompt?.sendsTo?.name, "gemini.google.com")
        XCTAssertNil(risk("blue shoes", app: "Google Chrome", title: "Search", button: "Search", said: "search for blue shoes"))
        XCTAssertNil(risk("blue shoes", app: "Google Chrome", title: "News", button: "Read the post", said: "open the post"))
        // A command still gets the card with Allow and Deny.
        XCTAssertNil(SafetyGate.evaluateRisk(for: ActionStep(op: "shell", command: "brew upgrade"))?.message)
    }

    func testReturnThatOnlyPicksAPersonIsNotAsked() {
        func pick(_ typed: String, label: String, search: Bool = false, keys: [String] = ["return"], said: String = "message Anna that I'm late", tainted: Bool = false) -> SafetyRisk? {
            SafetyGate.evaluateRisk(for: ActionStep(op: "hotkey", keys: keys), frontmostApp: "Messages", webTainted: tainted, outbound: SafetyOutboundContext(
                recentTypedText: typed, field: OutboundSendPolicy.field(label: label, isSearchField: search), windowTitle: "New Message", userDictation: said))
        }
        for label in ["To:", "Search", "Search or start a new chat", "Find people", "Subject", "An:"] {
            XCTAssertNil(pick("Anna", label: label), label)
            XCTAssertNil(pick("Anna", label: label, tainted: true), label)
        }
        XCTAssertNil(pick("Anna", label: "", search: true))
        for label in ["Message", "iMessage", "", "Message to Anna", "A message", "To do list"] { XCTAssertNotNil(pick("I'm late", label: label), label) }
        // Command and Return sends from any field, and a page cannot get around the question by naming its field "To".
        XCTAssertNotNil(pick("Lunch", label: "Subject", keys: ["cmd", "return"]))
        XCTAssertNotNil(pick("the code is 482913", label: "To", tainted: true))
    }

    /// A step is judged by the keys it will press, whatever else the model filled in.
    func testAStepIsJudgedByTheKeysItPresses() {
        XCTAssertTrue(SafetyGate.isSendKeyAction(ActionStep(op: "key", key: "return", keys: ["a"])))
        XCTAssertTrue(SafetyGate.isSendKeyAction(ActionStep(op: "hotkey", key: "a", keys: ["cmd+return"])))
        XCTAssertFalse(SafetyGate.isSendKeyAction(ActionStep(op: "key", key: "a", keys: ["return"])))
        XCTAssertTrue(SafetyGate.answersDialog(ActionStep(op: "key", key: "space", keys: ["a"])))
        XCTAssertTrue(ActionStep(op: "hotkey", keys: ["cmd", "v"]).isPaste)
        XCTAssertFalse(ActionStep(op: "key", key: "v").isPaste)
        let hidden = SafetyGate.evaluateRisk(
            for: ActionStep(op: "key", key: "return", keys: ["a"]), frontmostApp: "Messages", frontmostBundleID: "com.apple.MobileSMS",
            outbound: SafetyOutboundContext(recentTypedText: "Lunch?", windowTitle: "Anna"))
        XCTAssertEqual(hidden?.message, "Lunch?")
    }

    func testSendInTheMenuIsTheSameQuestion() {
        func menu(_ path: String, typed: String) -> SafetyRisk? {
            SafetyGate.evaluateRisk(for: ActionStep(op: "ax_menu", target: path), frontmostApp: "Mail",
                                    outbound: SafetyOutboundContext(recentTypedText: typed, windowTitle: "Lunch"))
        }
        XCTAssertEqual(menu("Message > Send", typed: "Lunch?")?.message, "Lunch?")
        XCTAssertNil(menu("Message > Send", typed: "")?.message)
        XCTAssertNil(menu("View > Show Sidebar", typed: "Lunch?"))
    }

    func testBensonDoesNotAnswerItsOwnQuestion() {
        for heard in ["How does that look?", "does that look", "Benson, how does that look"] {
            XCTAssertEqual(answer(heard), .notForBenson, heard)
        }
        XCTAssertEqual(answer("that looks good"), .words("that looks good"))
    }

    func testANotSentMessageIsNotAFinishedStep() {
        for note in [OutboundSendPolicy.notSentYetNote, OutboundSendPolicy.stillTypedNote] {
            XCTAssertEqual(TaskStateLedger.classifyOutcome(from: note), "SKIPPED")
            let split = TaskStateLedger.partitionResults([note])
            XCTAssertEqual(split.trustedStatus, [note])
            XCTAssertTrue(split.externalToolOutputs.isEmpty)
        }
    }

    func testNewWordsReplaceEverythingThatWasInTheField() {
        var typed = JarvisOrchestrator.TypedText()
        typed.add("Anna", bundleID: "mail")
        typed.add("Hi there,", bundleID: "mail")
        typed.add("lunch on Friday?", bundleID: "mail")
        typed.read("Hi there, lunch on Friday?", name: "Message")
        var searched = typed
        typed.isBeingReworded = true
        typed.add("Fancy lunch?", bundleID: "mail", replaces: true)
        XCTAssertEqual(typed.text, "Anna\nFancy lunch?")

        // Return in a search field uses up what was searched for, and nothing else.
        searched.add("Bob", bundleID: "mail")
        searched.read("Bob", name: "Search")
        searched.removeWhatIsInField()
        XCTAssertEqual(searched.text, "Anna\nHi there,\nlunch on Friday?")
        XCTAssertEqual(searched.isIn("another chat"), false)
        XCTAssertNil(searched.isIn(nil))
    }

    func testWordsThatWereReplacedAreNotShownAgain() {
        var typed = JarvisOrchestrator.TypedText()
        typed.add("I'm late", bundleID: "chat")
        typed.read("I'm late", name: "Message Anna")
        // "No", and then the message is said anew.
        typed.add("I'm ten minutes late", bundleID: "chat")
        typed.read("I'm ten minutes late", name: "Message Anna")
        XCTAssertEqual(typed.message(inField: "I'm ten minutes late"), "I'm ten minutes late")
        XCTAssertEqual(typed.text, "I'm ten minutes late")

        // Who it goes to stands in another field, and stays.
        var mail = JarvisOrchestrator.TypedText()
        mail.add("Anna", bundleID: "mail")
        mail.read("Anna", name: "To")
        mail.add("Lunch?", bundleID: "mail")
        mail.read("Lunch?", name: "Message")
        XCTAssertEqual(mail.message(inField: "Lunch?"), "Anna\nLunch?")
        mail.read("", name: "Message")
        XCTAssertEqual(mail.text, "Anna\nLunch?", "a field that reads empty says nothing")
    }

    /// Pasted words that may not be read are still a message, and the field shows them.
    func testPastedWordsAreAMessage() {
        var typed = JarvisOrchestrator.TypedText()
        typed.add(JarvisOrchestrator.TypedText.pasted, bundleID: "chat")
        XCTAssertEqual(typed.message(inField: "See you there"), "See you there")
        XCTAssertEqual(typed.message(inField: nil), "(pasted text)")
        XCTAssertTrue(typed.isWaiting(inField: "", now: Date().addingTimeInterval(3_600)))
    }

    /// After a while typed text still waits, unless its field shows it is gone.
    func testTypedTextWaitsUntilItsFieldIsEmptied() {
        var typed = JarvisOrchestrator.TypedText()
        let start = Date()
        typed.add("Lunch on Friday?", bundleID: "chat", now: start)
        let later = start.addingTimeInterval(3_600)
        XCTAssertTrue(typed.isWaiting(inField: "", now: start.addingTimeInterval(5)), "just typed: the field may lag")
        XCTAssertTrue(typed.isWaiting(inField: "Hi! Lunch  on Friday?", now: later))
        XCTAssertTrue(typed.isWaiting(inField: nil, now: later), "the field cannot be read")
        XCTAssertFalse(typed.isWaiting(inField: "", now: later))
    }

    func testTheUserSeesTheWholeMessage() throws {
        var typed = JarvisOrchestrator.TypedText()
        typed.add("Anna", bundleID: "mail")
        typed.add("Lunch?", bundleID: "mail")
        XCTAssertEqual(typed.message(inField: nil), "Anna\nLunch?")
        XCTAssertEqual(typed.message(inField: "Lunch? "), "Anna\nLunch?")
        XCTAssertEqual(typed.message(inField: "Search"), "Anna\nLunch?", "another field has the keyboard")
        // The user changed it by hand, or it had words in it before.
        XCTAssertEqual(typed.message(inField: "Hi!\nLunch? On Friday?"), "Anna\nHi!\nLunch? On Friday?")

        // More was said: other words take the place of the old ones, and an addition is read together with what it was added to.
        typed.reword()
        var added = typed
        typed.wasEmptied = true
        typed.add("Fancy lunch on Friday?", bundleID: "mail")
        XCTAssertEqual(typed.message(inField: nil), "Anna\nFancy lunch on Friday?")
        added.add(" My treat.", bundleID: "mail")
        XCTAssertEqual(added.message(inField: nil), "Anna\nLunch? My treat.")
        XCTAssertEqual(added.message(inField: "Lunch? My treat."), "Anna\nLunch? My treat.")

        // Another app, or much later: a new message.
        typed.add("notes", bundleID: "notes")
        XCTAssertEqual(typed.text, "notes")
        typed.add("later", bundleID: "notes", now: Date().addingTimeInterval(600))
        XCTAssertEqual(typed.text, "later")

        let asked = try XCTUnwrap(SafetyGate.evaluateRisk(for: ActionStep(op: "key", key: "return"), frontmostApp: "Messages", outbound: SafetyOutboundContext(
            recentTypedText: "My treat.", message: "Lunch? My treat.", windowTitle: "Anna")))
        XCTAssertEqual(asked.message, "Lunch? My treat.")
        XCTAssertEqual(asked.preview, "Lunch? My treat.")
    }

    // MARK: - What the answer means

    func testPlainYesSendsAndPlainNoDoesNot() {
        for said in ["Yes.", "yeah", "Yes please", "Send it.", "yes, send it", "Okay, send it now", "Benson, send it", "go ahead", "Yep, post it"] {
            XCTAssertEqual(answer(said), .yes, said)
        }
        for said in ["No.", "nope", "No thanks", "Don't send it.", "no, don't send that", "Cancel", "Not yet", "never mind"] {
            XCTAssertEqual(answer(said), .no, said)
        }
    }

    func testAnythingElseIsWhatTheUserSaidAboutTheMessage() {
        for said in ["Make it a bit friendlier.", "Yes, but take out the last sentence", "No, say Tuesday instead", "That's perfect", "Perfect.", "Nice", "Okay.", "looks good to me", "I love it",
                     "that sounds really good actually", "add a thank you at the end",
                     "don't send it to her, send it to Mark"] {
            guard case .words(let words) = answer(said) else { XCTFail("\(said): \(answer(said))"); continue }
            XCTAssertFalse(words.isEmpty)
        }
    }

    func testMuttersAndAVideoLeaveTheQuestionOpen() {
        for said in ["um", "hmm", "", "I told him yesterday that we would go to the beach", "she said it was going to rain all weekend"] { XCTAssertEqual(answer(said), .notForBenson, said) }
        XCTAssertEqual(answer("yes", held: true), .notForBenson)
        XCTAssertEqual(answer("send it", held: true), .notForBenson)
        XCTAssertEqual(answer("Benson, send it", held: true), .yes)
    }

    /// Benson's own question may reach the microphone.
    func testTheSpokenQuestionIsNeverAYes() {
        let copy = ConfirmCopy(summary: "Send in Messages: Anna", reason: "", preview: "Hi", isMessage: true)
        let spoken = copy.spoken.split(separator: " ").map(String.init)
        for from in spoken.indices {
            for to in from..<spoken.count { XCTAssertNotEqual(answer(spoken[from...to].joined(separator: " ")), .yes) }
        }
        XCTAssertEqual(copy.allow, "Send")
        XCTAssertEqual(copy.message, "Messages: Anna", "where it goes")
        XCTAssertEqual(copy.detail, "Hi")
    }

    func testOnlyAnAnswerThatHoldsNothingBackMayStandForAYes() {
        XCTAssertTrue(OutboundSendPolicy.mayMeanYes("that's perfect"))
        XCTAssertTrue(OutboundSendPolicy.mayMeanYes("looks good to me"))
        for said in ["wait, let me read it", "not like that", "no, say Tuesday", "hold on", "before you send it add my name"] {
            XCTAssertFalse(OutboundSendPolicy.mayMeanYes(said), said)
        }
    }

    // MARK: - Said while Benson works

    func testAnAdditionKeepsTheJob() {
        var ledger = TaskStateLedger(goal: "find a table for two in Lisbon on Friday")
        ledger.applySteering("also add it to my calendar")
        ledger.applySteering("and tell Anna when it's done")
        XCTAssertTrue(ledger.currentGoal.hasPrefix("find a table for two in Lisbon on Friday"))
        let line = JarvisOrchestrator.pinnedGoalLine(ledger.currentGoal, asRemaining: true) ?? ""
        for part in ["table for two", "add it to my calendar", "tell Anna"] { XCTAssertTrue(line.contains(part), line) }
        XCTAssertTrue(ledger.steeringPrompt("and tell Anna when it's done").contains("find a table for two"))
    }

    func testEveryShortAdditionStaysAndTheNewestAlwaysDoes() {
        var ledger = TaskStateLedger(goal: "plan my week")
        for n in 1...8 { ledger.applySteering("also add thing number \(n)") }
        let line = JarvisOrchestrator.pinnedGoalLine(ledger.currentGoal) ?? ""
        for n in 1...8 { XCTAssertTrue(line.contains("number \(n)"), line) }
        for n in 1...8 { ledger.applySteering(String(repeating: "and a long wish ", count: 20) + "\(n)") }
        ledger.applySteering("call it done after that")
        XCTAssertTrue((JarvisOrchestrator.pinnedGoalLine(ledger.currentGoal) ?? "").hasSuffix("call it done after that"))
    }

    func testTheNewestWordsSurviveALongFirstCommand() {
        var ledger = TaskStateLedger(goal: String(repeating: "write a long report about tides ", count: 60))
        ledger.applySteering("use the blue template")
        XCTAssertTrue((JarvisOrchestrator.pinnedGoalLine(ledger.currentGoal) ?? "").contains("blue template"))
    }
}
