import XCTest
@testable import JarvisCore

final class ConfirmCardTests: XCTestCase {
    private func card(_ summary: String, _ reason: String = "", _ preview: String = "") -> ConfirmCopy {
        ConfirmCopy(summary: summary, reason: reason, preview: preview)
    }

    func testTitlesArePlainQuestions() {
        XCTAssertEqual(card("Run shell: brew upgrade", "", "brew upgrade").title, "Run this command?")
        XCTAssertEqual(card("Click \"Delete\"", "", "Delete").title, "Click “Delete”?")
        XCTAssertEqual(card("Menu \"Empty Trash\"", "", "Empty Trash").title, "Choose “Empty Trash”?")
        XCTAssertEqual(card("Send in Messages", "", "Hello").title, "Send this in Messages?")
        XCTAssertEqual(card("Run Shortcut \"Morning\"", "", "Morning").title, "Run the “Morning” shortcut?")
        XCTAssertEqual(card("MCP linear: get_issue", "", "linear.get_issue({})").title, "Use get_issue from linear?")
        XCTAssertEqual(card("This has cost $2.00 so far. Keep going?").title, "This has cost $2.00 so far. Keep going?")
    }

    func testCommandsAreShownInFullAndNamesAreNotRepeated() {
        let command = card("Run shell: rm -rf ~/x", "", "rm -rf ~/x")
        XCTAssertEqual(command.detail, "rm -rf ~/x")
        XCTAssertTrue(command.detailIsCode)
        XCTAssertEqual(card("Click \"Delete\"", "", "Delete").detail, "")
        XCTAssertFalse(card("Send in Messages", "", "Hello").detailIsCode)
    }

    func testAnUnknownWarningIsShownAsItIs() {
        XCTAssertEqual(card("Anything", "A brand new warning").message, "A brand new warning")
        XCTAssertEqual(card("Anything").message, "")
    }

    /// Real risks from the gate must not reach the card in the gate's own jargon.
    func testRealRisksReadPlainly() throws {
        func step(_ json: String) throws -> ActionStep { try JSONDecoder().decode(ActionStep.self, from: Data(json.utf8)) }
        let jargon = ["tainted", "injection", "privileged", "exfiltrat", "outbound", "metacharacter", "requires confirmation", "cdp", "mcp"]
        let actions = [
            #"{"op":"shell","command":"brew upgrade"}"#, #"{"op":"shell","command":"rm -rf ~/old"}"#,
            #"{"op":"applescript","script":"do shell script \"whoami\""}"#, #"{"op":"run_shortcut","target":"Morning"}"#,
            #"{"op":"move_file","path":"~/Desktop/a.txt","destination":"~/Desktop/b.txt"}"#,
            #"{"op":"mcp_call","server":"linear","tool":"get_issue"}"#, #"{"op":"key","keys":["cmd","shift","delete"]}"#
        ]
        var checked = 0
        for json in actions {
            for tainted in [false, true] {
                guard let risk = SafetyGate.evaluateRisk(for: try step(json), webTainted: tainted), !risk.hardBlocked else { continue }
                let shown = card(risk.summary, risk.reason, risk.preview)
                let words = (shown.title + " " + shown.message).lowercased()
                for word in jargon { XCTAssertFalse(words.contains(word), "\(json): \(words)") }
                checked += 1
            }
        }
        XCTAssertGreaterThan(checked, 8)
    }

    // MARK: - Always allow

    func testAlwaysAllowIsOnlyForShortcutsAndLookUps() throws {
        func risk(_ json: String, tainted: Bool = false) throws -> SafetyRisk {
            try XCTUnwrap(SafetyGate.evaluateRisk(for: JSONDecoder().decode(ActionStep.self, from: Data(json.utf8)), webTainted: tainted), json)
        }
        let shortcut = #"{"op":"run_shortcut","target":"Morning"}"#
        XCTAssertTrue(try risk(shortcut).canAlwaysAllow)
        XCTAssertFalse(try risk(shortcut, tainted: true).canAlwaysAllow, "never right after reading a page")
        XCTAssertTrue(try risk(#"{"op":"mcp_call","server":"linear","tool":"get_issue"}"#).canAlwaysAllow)
        for tool in ["delete_issue", "send_email", "getaway_booking", "merge", "issue_list"] {
            XCTAssertFalse(try risk(#"{"op":"mcp_call","server":"linear","tool":"\#(tool)"}"#).canAlwaysAllow, tool)
        }
        for other in [#"{"op":"shell","command":"brew upgrade"}"#, #"{"op":"key","keys":["cmd","shift","delete"]}"#] {
            XCTAssertFalse(try risk(other).canAlwaysAllow, other)
        }
        let delete = try XCTUnwrap(SafetyGate.evaluateRisk(
            for: JSONDecoder().decode(ActionStep.self, from: Data(#"{"op":"click","x":10,"y":10}"#.utf8)),
            targetElementTitle: "Delete", webTainted: false))
        XCTAssertFalse(delete.canAlwaysAllow, "one Delete button must not stand for every Delete button")
    }

    func testLookUpToolNames() {
        for name in ["get_issue", "searchFiles", "list-repos", "_read_page", "Fetch"] { XCTAssertTrue(SafetyGate.isLookUpTool(name), name) }
        for name in ["", "123", "create_issue", "getaway", "readdress_mail", "update_list"] { XCTAssertFalse(SafetyGate.isLookUpTool(name), name) }
    }

    @MainActor
    func testAlwaysAllowedIsKeptUntilRemoved() throws {
        let suite = "benson.tests.alwaysAllowed"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = AlwaysAllowedStore(defaults: defaults)
        store.add(id: "a", title: "Run the “Morning” shortcut")
        store.add(id: "a", title: "Again")
        XCTAssertEqual(AlwaysAllowedStore(defaults: defaults).items.map(\.title), ["Run the “Morning” shortcut"])
        store.remove(id: "a")
        XCTAssertTrue(AlwaysAllowedStore(defaults: defaults).items.isEmpty)
    }

    // MARK: - Spoken answers

    func testSpokenAnswers() {
        let lexicon = VoiceLexicon.active
        for yes in ["allow", "Allow it", "confirm", "yes, go ahead", "approve", "I want you to allow this"] {
            XCTAssertEqual(WakeAndSTTManager.confirmationAnswer(in: yes, lexicon: lexicon), true, yes)
        }
        for no in ["deny", "cancel", "don't allow", "don’t confirm that", "do not approve", "dont allow it", "I would never allow that", "you can't go ahead", "please don't", "cant allow that", "wont approve", "we shouldnt confirm it"] {
            XCTAssertEqual(WakeAndSTTManager.confirmationAnswer(in: no, lexicon: lexicon), false, no)
        }
        for neither in ["", "what does it do", "allowance", "the weather"] {
            XCTAssertNil(WakeAndSTTManager.confirmationAnswer(in: neither, lexicon: lexicon), neither)
        }
    }

    func testPlainYes() {
        let lexicon = VoiceLexicon.Resolved(.builtIn, preferredLanguages: ["en-US"])
        for yes in ["Yes.", "yeah", "Yep, yep", "yes please", "Benson, yes", "yup, please, Benson"] {
            XCTAssertTrue(WakeAndSTTManager.isPlainYes(yes, wakeWord: "benson", lexicon: lexicon), yes)
        }
        for other in ["okay", "sure", "right", "yes but the other one", "yeah I was thinking about lunch", "Benson", "please", "yesterday", ""] {
            XCTAssertFalse(WakeAndSTTManager.isPlainYes(other, wakeWord: "benson", lexicon: lexicon), other)
        }
        XCTAssertFalse(WakeAndSTTManager.isPlainYes("oui", wakeWord: "benson", lexicon: lexicon))
        let french = VoiceLexicon.Resolved(.builtIn, preferredLanguages: ["fr-FR"])
        XCTAssertTrue(WakeAndSTTManager.isPlainYes("Oui", wakeWord: "benson", lexicon: french))
    }

    /// A plain "yes" approves once it turns out to be the whole answer.
    @MainActor
    func testPlainYesWaitsForTheRestOfTheSentence() async throws {
        let manager = WakeAndSTTManager.shared, state = AppState.shared
        let before = (manager.onConfirmationDecision, state.phase, state.isSessionAwake)
        defer { (manager.onConfirmationDecision, state.phase, state.isSessionAwake) = before }
        var answers: [Bool] = []
        manager.onConfirmationDecision = { answers.append($0) }

        func answersAfter(_ transcripts: [(text: String, waitMs: Int)]) async throws -> [Bool] {
            answers = []
            manager.handleTranscript("", isFinal: false)
            state.phase = .confirming
            manager.resetForConfirmation()
            try await Task.sleep(for: .milliseconds(400))
            for t in transcripts {
                manager.handleTranscript(t.text, isFinal: false)
                try await Task.sleep(for: .milliseconds(t.waitMs))
            }
            return answers
        }
        let early = try await answersAfter([("Yes", 300)])
        XCTAssertEqual(early, [], "more may follow")
        let alone = try await answersAfter([("Yes", 1_500)])
        XCTAssertEqual(alone, [true])
        let goesOn = try await answersAfter([("Yes", 200), ("Yes, but the other one", 1_300)])
        XCTAssertEqual(goesOn, [], "a yes that goes on is no answer")
        let takenBack = try await answersAfter([("Yes", 200), ("Yes no cancel", 1_300)])
        XCTAssertEqual(takenBack, [false])
        let allowed = try await answersAfter([("Yes", 200), ("Yes allow it", 1_300)])
        XCTAssertEqual(allowed, [true], "once, not twice")
    }

    @MainActor
    func testCardGrowsWithItsText() {
        let short = ConfirmCard.height(copy: card("Click \"Delete\"", "", "Delete"), canSay: true, canAlwaysAllow: false)
        let long = ConfirmCard.height(copy: card("Run shell: x", String(repeating: "Long warning. ", count: 20), String(repeating: "mv a b && ", count: 60)),
                                      canSay: true, canAlwaysAllow: true)
        XCTAssertGreaterThan(short, 120)
        XCTAssertGreaterThan(long, short)
        XCTAssertLessThan(long, 390, "must fit under RestingTypeBarLayout.pillTallestPanelHeight")
    }

    /// After web content Benson asks before it opens a terminal, unless the user's own command names it.
    func testATerminalTheUserNamedOpensWithoutAQuestion() {
        func asks(_ command: String, _ app: String = "Terminal", op: String = "open_app") -> Bool {
            SafetyGate.evaluateRisk(
                for: ActionStep(op: op, target: app), webTainted: true, outbound: SafetyOutboundContext(userCommand: command)
            ) != nil
        }
        XCTAssertFalse(asks("put Brave on the left and my terminal on the right"))
        XCTAssertFalse(asks("put Brave on the left and my terminal on the right", op: "arrange_window"))
        XCTAssertFalse(asks("open Terminal", "/System/Applications/Utilities/Terminal.app"))
        XCTAssertFalse(asks("open the terminal", "iTerm2"), "whichever terminal they use")
        XCTAssertFalse(asks("bring up iTerm", "iTerm2"))
        XCTAssertTrue(asks("read me this page"))
        XCTAssertTrue(asks(""), "a page or a timer asked for it")
        XCTAssertTrue(asks("don't open the terminal"))
        XCTAssertTrue(asks("open the script editor", "Script Editor"), "only terminals")
        // What is typed there is still judged by itself.
        XCTAssertNotNil(SafetyGate.evaluateRisk(
            for: ActionStep(op: "type_text", text: "rm -rf ~/Documents\n"), frontmostApp: "Terminal", webTainted: true,
            outbound: SafetyOutboundContext(userCommand: "open the terminal")
        ))
    }

    /// Heard once more with the expected words in mind, only the answer itself counts.
    func testOnlyAnAnswerAndNothingElse() {
        let english = VoiceLexicon.Resolved(.builtIn, preferredLanguages: ["en-US"])
        for said in ["Allow.", "allow it", "Deny that, please.", "Cancel, cancel", "Confirm"] {
            XCTAssertTrue(SpokenAnswer.isOnlyAnAnswer(said, lexicon: english), said)
        }
        for said in ["Allow me", "Allowed", "Hello.", "No", "", "Alone", "allow my kids to play"] {
            XCTAssertFalse(SpokenAnswer.isOnlyAnAnswer(said, lexicon: english), said)
        }
        func isAnswer(_ word: String, _ confidence: Float) -> Bool {
            SpokenAnswer.isAnswer(EarlybirdUpdate(time: 0, text: word, words: [EarlybirdWord(text: word, confidence: confidence)], guess: []), lexicon: english)
        }
        XCTAssertTrue(isAnswer("Allow", 0.1))
        XCTAssertFalse(isAnswer("Allow", 0.004), "a guess approves nothing")
        XCTAssertTrue(isAnswer("Deny", 0.004), "a guess may well refuse")
        XCTAssertTrue(SpokenAnswer.words(english).isSuperset(of: ["allow", "deny", "confirm", "cancel"]))
        XCTAssertTrue(SpokenAnswer.words(english).isDisjoint(with: ["yes", "no", "go ahead", "never mind"]))
    }

    func testOnlyShortAnswersAreWrittenToTheLog() {
        XCTAssertEqual(WakeAndSTTManager.answerForLog("Hello. "), "\"Hello.\"")
        XCTAssertEqual(WakeAndSTTManager.answerForLog("I was telling her about lunch"), "something")
    }
}
