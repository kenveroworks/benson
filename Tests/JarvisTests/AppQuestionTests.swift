import XCTest
@testable import JarvisCore

/// "Leave site? Changes you made may not be saved.": what an app asks before it closes something.
final class AppQuestionTests: XCTestCase {
    private let page = AppQuestion(text: "Leave site?\nChanges you made may not be saved.", buttons: ["Cancel", "Leave"])

    func testWhichButtonGoesOnAndWhichOneStays() {
        for (buttons, goes, stays) in [
            (["Cancel", "Leave"], "Leave", "Cancel"), (["Leave", "Cancel"], "Leave", "Cancel"), (["Stay on Page", "Leave Page"], "Leave Page", "Stay on Page"),
            (["Cancel", "Reload"], "Reload", "Cancel"), (["Cancel", "Terminate"], "Terminate", "Cancel"), (["", "Cancel", "Quit"], "Quit", "Cancel"),
            (["Keep Editing", "Discard"], "Discard", "Keep Editing"),
        ] {
            XCTAssertEqual(AppQuestion(text: "", buttons: buttons).choice, .init(goes: goes, stays: stays), "\(buttons)")
        }
        // Whether to save as well is for the user to say.
        for buttons in [["Delete", "Cancel", "Save"], ["Don’t Save", "Cancel", "Save"], ["Cancel", "Save"], ["OK"], ["Leave"], ["Leave", "Close"], ["Buy", "Cancel"], []] {
            XCTAssertNil(AppQuestion(text: "", buttons: buttons).choice, "\(buttons)")
        }
    }

    func testAWindowThatPicksAFileAsksNothing() {
        XCTAssertTrue(page.isAsked)
        XCTAssertTrue(AppQuestion(text: "You have unsaved changes.", buttons: ["Cancel", "OK"]).isAsked)
        XCTAssertFalse(AppQuestion(text: "Open\nFavourites\nDocuments", buttons: ["Cancel", "Open"]).isAsked)
        XCTAssertFalse(AppQuestion(text: "", buttons: ["Cancel", "OK"]).isAsked)
    }

    func testTheUserIsAskedWhenSomethingWouldBeLost() throws {
        func needsYes(_ question: AppQuestion, _ command: String) throws -> Bool { question.needsYes(try XCTUnwrap(question.choice), command: command) }
        for command in ["close this tab", "Close the tab.", "reload", "go back", "quit brave", ""] { XCTAssertTrue(try needsYes(page, command), command) }
        for command in ["close it without saving", "throw the draft away and close the tab"] { XCTAssertFalse(try needsYes(page, command), command) }

        let terminal = AppQuestion(text: "Do you want to terminate running processes in this window?\nClosing this window will terminate the running processes: node.", buttons: ["Cancel", "Terminate"])
        for command in ["close this window", "quit terminal", ""] { XCTAssertTrue(try needsYes(terminal, command), command) }

        // It only wants to hear once more what it was told.
        let quit = AppQuestion(text: "Are you sure you want to quit?", buttons: ["Cancel", "Quit"])
        XCTAssertFalse(try needsYes(quit, "quit it"))
        XCTAssertTrue(try needsYes(quit, ""), "nobody said so")
        let more = AppQuestion(text: "Quit the player?\nTwo downloads are still going on.", buttons: ["Cancel", "Quit"])
        XCTAssertTrue(try needsYes(more, "quit it"), "there is something they may not know")
    }

    func testTheQuestionInWords() {
        let editor = AppQuestion(text: "Do you want to keep this new document “Plan”?\nYou can choose to save your changes, or delete this document immediately.", buttons: ["Delete", "Cancel", "Save"])
        XCTAssertEqual(editor.inWords, "Do you want to keep this new document “Plan”? Delete, Cancel or Save?")
        XCTAssertEqual(page.parts.question, "Leave site?")
        XCTAssertEqual(page.parts.more, "Changes you made may not be saved.")
        XCTAssertEqual(AppQuestion(text: "", buttons: []).inWords, "")
    }

    func testAfterWhichStepsAnAppMayAsk() throws {
        func step(_ json: String) throws -> ActionStep { try JSONDecoder().decode(ActionStep.self, from: Data(json.utf8)) }
        for json in [#"{"op":"hotkey","keys":["cmd","w"]}"#, #"{"op":"hotkey","keys":["cmd","shift","w"]}"#, #"{"op":"hotkey","keys":["cmd","q"]}"#, #"{"op":"hotkey","keys":["cmd","r"]}"#,
                     #"{"op":"hotkey","keys":["cmd","["]}"#, #"{"op":"ax_menu","label":"File > Close Tab"}"#, #"{"op":"press","label":"Close Tab"}"#, #"{"op":"press","label":"Reload"}"#] {
            XCTAssertTrue(AppQuestion.mayFollow(try step(json)), json)
        }
        for json in [#"{"op":"hotkey","keys":["cmd","t"]}"#, #"{"op":"hotkey","keys":["ctrl","w"]}"#, #"{"op":"key","key":"w"}"#, #"{"op":"press","label":"Post"}"#, #"{"op":"type_text","text":"close"}"#, #"{"op":"ax_menu","label":"File > New Tab"}"#] {
            XCTAssertFalse(AppQuestion.mayFollow(try step(json)), json)
        }
        XCTAssertTrue(AppQuestion.mayFollow(try step(#"{"op":"press","mark":4}"#), control: "Quit"))
    }

    // MARK: The card

    @MainActor
    func testTheCardHasTheAppsWordsAndButtons() throws {
        func card(_ question: AppQuestion) throws -> PendingConfirmation {
            let risk = question.risk(try XCTUnwrap(question.choice))
            XCTAssertFalse(risk.canAlwaysAllow || risk.hardBlocked)
            return PendingConfirmation(summary: risk.summary, reason: risk.reason, commandPreview: risk.preview, canAlwaysAllow: risk.canAlwaysAllow, leaves: risk.control, stays: risk.stays)
        }
        let leave = try card(page), copy = ConfirmCopy(leave)
        XCTAssertEqual(copy.title, "Leave site?")
        XCTAssertEqual(copy.message, "Changes you made may not be saved.")
        XCTAssertEqual(copy.detail, "")
        XCTAssertEqual([copy.deny, copy.allow], ["Cancel", "Leave"])
        XCTAssertEqual(copy.hint, "Say “leave” or “cancel”, or ask me about it.")
        let safari = ConfirmCopy(try card(AppQuestion(text: "Are you sure you want to leave this page?\nInformation you’ve entered may not be saved.", buttons: ["Stay on Page", "Leave Page"])))
        XCTAssertEqual([safari.deny, safari.allow], ["Stay on Page", "Leave Page"])
        XCTAssertEqual(safari.hint, "Say “leave” or “stay”, or ask me about it.", "it has one line")
        XCTAssertEqual(ConfirmCopy(try card(AppQuestion(text: "Discard the draft?", buttons: ["Keep Editing", "Discard"]))).hint, "Say “discard” or “keep editing”.")
        // No room for them.
        let long = ConfirmCopy(try card(AppQuestion(text: "Quit?\nYour changes will be lost.", buttons: ["Cancel and go back to it", "Quit Anyway"])))
        XCTAssertEqual([long.deny, long.allow], ["Deny", "Go ahead"])
        XCTAssertEqual(long.hint, "Say “go ahead” or “allow”, or ask me about it.")
        XCTAssertEqual(long.message, "Your changes will be lost.\n“Go ahead” presses “Quit Anyway”.")
        XCTAssertEqual(ConfirmCopy(try card(AppQuestion(text: "You have unsaved changes.", buttons: ["Cancel", "Leave"]))).title, "You have unsaved changes.")

        // What Benson reads out answers nothing when the microphone hears it.
        let lexicon = VoiceLexicon.active
        for card in [leave, try card(AppQuestion(text: "Quit?\nTwo downloads go on.", buttons: ["Cancel", "Quit"]))] {
            let spoken = ConfirmCopy(card).spoken
            XCTAssertTrue(CardTalk.maySayOutLoud(spoken, lexicon: lexicon), spoken)
            XCTAssertTrue(card.namesNoButton(spoken), spoken)
            for from in spoken.split(separator: " ").indices {
                let piece = spoken.split(separator: " ")[from...].joined(separator: " ")
                XCTAssertNil(card.button(namedIn: piece, wakeWord: "benson"), piece)
                XCTAssertFalse(WakeAndSTTManager.isPlainYes(piece, wakeWord: "benson", lexicon: lexicon), piece)
            }
        }
        XCTAssertTrue(leave.namesNoButton("The text in the form would be gone."))
        XCTAssertFalse(leave.namesNoButton("If you leave, the text is gone."))
    }

    func testTheNameOfTheButtonIsTheAnswer() {
        let card = PendingConfirmation(summary: "Leave site?", reason: "", commandPreview: "Changes you made may not be saved.", leaves: "Leave", stays: "Cancel")
        func named(_ said: String, _ card: PendingConfirmation) -> Bool? { card.button(namedIn: said, wakeWord: "benson") }
        for said in ["Leave.", "leave", "Yes, leave.", "Leave please", "Benson, leave", "leave the page", "Leave this site.", "yes, leave it", "leave anyway"] { XCTAssertEqual(named(said, card), true, said) }
        for said in ["Cancel.", "cancel please", "Benson, cancel"] { XCTAssertEqual(named(said, card), false, said) }
        // The Mac reading the question out, the opposite, or something else.
        for said in ["Leave site?", "Leave site? Changes you made may not be saved.", "leave it", "don't leave", "do not leave", "leave it open", "leave and open the news", "should I leave", "believe", "yes", ""] {
            XCTAssertNil(named(said, card), said)
        }
        let safari = PendingConfirmation(summary: "", reason: "", commandPreview: "", leaves: "Leave Page", stays: "Stay on Page")
        for said in ["Leave page", "leave", "leave the page"] { XCTAssertEqual(named(said, safari), true, said) }
        for said in ["Stay on page", "stay", "stay on this page"] { XCTAssertEqual(named(said, safari), false, said) }
        XCTAssertNil(named("leave", PendingConfirmation(summary: "", reason: "", commandPreview: "")), "no other card has it")
        XCTAssertEqual(PendingConfirmation(summary: "", reason: "", commandPreview: "", leaves: "Leave").button(namedIn: "Athena, leave", wakeWord: "Athena"), true)
    }

    func testLeaveIsNoNoAtACardAboutLeaving() {
        let lexicon = VoiceLexicon.active
        let leave = PendingConfirmation(summary: "Leave site?", reason: "", commandPreview: "", leaves: "Leave", stays: "Cancel")
        let trash = PendingConfirmation(summary: "Move notes.txt to the Trash", reason: "", commandPreview: "notes.txt")
        func isNo(_ said: String, _ card: PendingConfirmation) -> Bool { WakeAndSTTManager.isPlainNo(said, wakeWord: "benson", lexicon: lexicon, at: card) }
        for said in ["leave", "Leave it.", "yes, leave it", "leave the page", "no, leave", "no, leave it"] { XCTAssertFalse(isNo(said, leave), said) }
        for said in ["no", "don't", "Cancel.", "no, don't leave", "do not leave", "stay", "Stay, please.", "keep it", "never mind", "stop"] { XCTAssertTrue(isNo(said, leave), said) }
        for said in ["Leave it.", "leave that"] { XCTAssertTrue(isNo(said, trash), said) }
        XCTAssertFalse(isNo("stay", trash))
        XCTAssertEqual(MessageAnswer("leave it", wakeWord: "benson", lexicon: lexicon, leaves: "Leave"), .words("leave it"), "that can mean either")
        XCTAssertEqual(MessageAnswer("leave it", wakeWord: "benson", lexicon: lexicon), .no)
        // Typed and spoken, the name of the button is never one of the words that count at once.
        XCTAssertFalse(WakeAndSTTManager.isClearYes("leave", to: leave, isHeldForMedia: false, wakeWord: "benson", lexicon: lexicon))
        XCTAssertTrue(WakeAndSTTManager.isClearYes("allow", to: leave, isHeldForMedia: false, wakeWord: "benson", lexicon: lexicon))
    }

    /// A card can go without an answer. That is not the user's no.
    @MainActor
    func testOnlyTheUsersOwnNoIsOne() async {
        let gate = SafetyGate.shared, state = AppState.shared
        let before = (state.phase, state.requireVoiceConfirmation)
        defer { gate.forgetAgreement(); (state.phase, state.requireVoiceConfirmation) = before }
        state.requireVoiceConfirmation = true
        let risk = SafetyRisk(reason: "", summary: "Leave site?", preview: "")
        func ask(_ answer: @escaping @MainActor () -> Void) async -> Bool? {
            let user = Task { @MainActor in
                for _ in 0..<200 where state.pendingConfirmation == nil { try? await Task.sleep(for: .milliseconds(10)) }
                answer()
            }
            let told = await gate.askForApp(risk)
            await user.value
            return told
        }
        var told = await ask { gate.answer(approved: false) }
        XCTAssertEqual(told, false)
        told = await ask { gate.resolveConfirmation(approved: true) }
        XCTAssertEqual(told, true)
        told = await ask { gate.resolveConfirmation(approved: false) }
        XCTAssertNil(told, "it was stopped")
        told = await ask { gate.answerWithSomethingElse() }
        XCTAssertNil(told)

        var next: Task<Bool, Never>?
        told = await ask { next = Task { await gate.requestVerbalConfirmation(for: SafetyRisk(reason: "", summary: "Run shell: x", preview: "x")) } }
        XCTAssertNil(told, "another card took its place")
        gate.answer(approved: false)
        let isAllowed = await next?.value
        XCTAssertEqual(isAllowed, false)
    }

    func testOverBensonsVoiceTheNameCountsOnlyWhenItSaysNoName() {
        func verdict(_ said: String, reply: String) -> TalkOverPolicy.Verdict {
            var context = TalkOverPolicy.Context()
            (context.isConfirming, context.reply) = (true, reply)
            context.card = PendingConfirmation(summary: "Leave site?", reason: "", commandPreview: "", leaves: "Leave", stays: "Cancel")
            let heard = TalkOverPolicy.Heard(words: said.split(separator: " ").map { EarlybirdWord(text: String($0), confidence: 0.95) }, certainty: 9, isOver: true, level: -30)
            return TalkOverPolicy.judge(heard, context)
        }
        XCTAssertEqual(verdict("leave", reply: "Something there may get lost. What should I do?"), .takeOver)
        XCTAssertEqual(verdict("leave", reply: "Shall I leave the page?"), .ignore)
        XCTAssertEqual(verdict("cancel", reply: "Shall I leave the page?"), .takeOver)
        XCTAssertEqual(verdict("leave it open", reply: "Something there may get lost. What should I do?"), .ignore)
    }
}

/// The look for such a question beside whatever comes next.
@MainActor
final class QuestionLookTests: XCTestCase {
    private static let page = AppQuestion(text: "Leave site?\nChanges you made may not be saved.", buttons: ["Cancel", "Leave"])
    private static let editor = AppQuestion(text: "Do you want to keep this new document “Plan”?", buttons: ["Delete", "Cancel", "Save"])

    /// An app, the user and a clock.
    @MainActor
    private final class Desk {
        /// What the app asks one after the other. The first comes `after` so many seconds.
        var questions: [AppQuestion] = []
        var after = 0.3
        var time = 0.0
        var isBusyUntil = 0.0
        var lastAsked: Double?
        var hasCards = true
        /// What the user says to each card. None: the card stays.
        var answers: [Bool?] = []
        /// The user presses a button in the app itself.
        var answersItself: Double?
        var isDeaf = false

        private(set) var cards: [SafetyRisk] = []
        private(set) var pressed: [String] = []
        private(set) var said: [String] = []
        private(set) var notes: [String] = []
        private(set) var looks = 0
        private(set) var dropped = 0
        private var card: CheckedContinuation<Bool?, Never>?

        private(set) lazy var look = makeLook()

        private func makeLook() -> QuestionLook { QuestionLook(QuestionLook.Means(
            question: { [unowned self] _ in
                self.looks += 1
                if let at = self.answersItself, self.time >= at, !self.questions.isEmpty { self.questions.removeFirst(); self.answersItself = nil }
                return self.time >= self.after ? self.questions.first : nil
            },
            press: { [unowned self] button, asked, _ in
                self.pressed.append(button)
                guard !self.isDeaf, self.questions.first == asked else { return false }
                self.questions.removeFirst()
                return true
            },
            isFree: { [unowned self] in self.time >= self.isBusyUntil },
            lastAsked: { [unowned self] in self.lastAsked.map(Date.init(timeIntervalSinceReferenceDate:)) },
            asksOnCards: { [unowned self] in self.hasCards },
            ask: { [unowned self] risk in
                self.cards.append(risk)
                if !self.answers.isEmpty { return self.answers.removeFirst() }
                return await withTaskCancellationHandler {
                    await withCheckedContinuation { self.card = $0 }
                } onCancel: {
                    Task { @MainActor in self.answerCard(false) }
                }
            },
            dropCard: { [unowned self] in self.dropped += 1; self.answerCard(false) },
            say: { [unowned self] in self.said.append($0) },
            note: { [unowned self] in self.notes.append($0) },
            now: { [unowned self] in Date(timeIntervalSinceReferenceDate: self.time) },
            sleep: { [unowned self] seconds in self.time += seconds; await Task.yield() }
        )) }

        func answerCard(_ isYes: Bool?) {
            card?.resume(returning: isYes)
            card = nil
        }

        /// Everything that goes on beside this has gone as far as it can.
        func settle() async { for _ in 0..<600 { await Task.yield() } }

        func close(_ command: String = "close this tab") async {
            look.begin(in: 7, command: command)
            await settle()
        }
    }

    func testYesPressesTheOneAndNoTheOther() async {
        for (isYes, button) in [(true, "Leave"), (false, "Cancel")] {
            let desk = Desk()
            (desk.questions, desk.answers) = ([Self.page], [isYes])
            await desk.close()
            XCTAssertEqual(desk.cards.map(\.summary), ["Leave site?"])
            XCTAssertEqual(desk.cards.first?.preview, "Changes you made may not be saved.")
            XCTAssertEqual(desk.pressed, [button])
            XCTAssertEqual(desk.notes, ["\"Leave site?\": Benson pressed \"\(button)\", because the user said \(isYes ? "yes" : "no")"])
            XCTAssertEqual(desk.said, [])
        }
    }

    func testNothingHappensWithoutAQuestion() async {
        let desk = Desk()
        await desk.close()
        XCTAssertEqual(desk.cards.count + desk.pressed.count + desk.said.count + desk.notes.count, 0)
        XCTAssertGreaterThanOrEqual(desk.time, QuestionLook.seconds)
        XCTAssertLessThan(desk.looks, 30)
        let looks = desk.looks
        await desk.settle()
        XCTAssertEqual(desk.looks, looks, "it has ended")
        // One that comes much later has nothing to do with it.
        let late = Desk()
        (late.questions, late.after) = ([Self.page], 5)
        await late.close()
        XCTAssertEqual(late.cards.count, 0)
    }

    func testTheNextCommandEndsIt() async {
        let desk = Desk()
        desk.questions = [Self.page]
        await desk.close()
        XCTAssertEqual(desk.cards.count, 1, "it waits for the user")
        desk.look.end()
        await desk.settle()
        XCTAssertEqual(desk.pressed, [], "what the app asks stays for the user")
        XCTAssertEqual(desk.questions, [Self.page])
        XCTAssertEqual(desk.notes, [])

        let early = Desk()
        early.questions = [Self.page]
        early.look.begin(in: 7, command: "close this tab")
        early.look.end()
        await early.settle()
        XCTAssertEqual(early.cards.count, 0)
    }

    func testSomethingElseInsteadLeavesTheQuestionAlone() async {
        let desk = Desk()
        (desk.questions, desk.answers) = ([Self.page], [nil])
        await desk.close()
        XCTAssertEqual(desk.cards.count, 1)
        XCTAssertEqual(desk.pressed, [])
        XCTAssertEqual(desk.questions, [Self.page])
    }

    func testTheCardGoesWhenTheUserAnswersInTheAppItself() async {
        let desk = Desk()
        (desk.questions, desk.answersItself) = ([Self.page], 2)
        await desk.close()
        XCTAssertEqual(desk.cards.count, 1)
        XCTAssertEqual(desk.dropped, 1)
        XCTAssertEqual(desk.pressed, [], "nothing is pressed for them")
        XCTAssertEqual(desk.notes, [])
    }

    func testMoreThanTwoWaysAreAskedInWords() async {
        let desk = Desk()
        desk.questions = [Self.editor]
        await desk.close("close this window")
        XCTAssertEqual(desk.said, ["Do you want to keep this new document “Plan”? Delete, Cancel or Save?"])
        XCTAssertEqual(desk.cards.count + desk.pressed.count, 0)
    }

    func testWithCardsSwitchedOffNothingIsLostWithoutAWord() async {
        let desk = Desk()
        (desk.questions, desk.hasCards) = ([Self.page], false)
        await desk.close()
        XCTAssertEqual(desk.said, ["Leave site? Cancel or Leave?"])
        XCTAssertEqual(desk.pressed, [])
    }

    func testWhatTheyAskedForIsNotAskedTwice() async {
        let desk = Desk()
        desk.questions = [Self.page]
        await desk.close("close it without saving")
        XCTAssertEqual(desk.pressed, ["Leave"])
        XCTAssertEqual(desk.cards.count, 0)
        XCTAssertEqual(desk.notes, ["\"Leave site?\": Benson pressed \"Leave\", as the user had asked"])
    }

    /// To quit, a browser asks for one page after the other, all in the same words.
    func testEveryPageHasItsOwnQuestion() async {
        let desk = Desk()
        (desk.questions, desk.answers) = ([Self.page, Self.page, Self.page], [true, true, false])
        await desk.close("quit brave")
        XCTAssertEqual(desk.cards.count, 3)
        XCTAssertEqual(desk.pressed, ["Leave", "Leave", "Cancel"])
        await desk.settle()
        XCTAssertEqual(desk.cards.count, 3, "after a no nothing more is looked for")
    }

    func testItWaitsForItsTurn() async {
        let desk = Desk()
        (desk.questions, desk.answers, desk.isBusyUntil) = ([Self.page], [true], 9)
        await desk.close()
        XCTAssertEqual(desk.pressed, ["Leave"])
        XCTAssertGreaterThanOrEqual(desk.time, 9)
        // The task that went on has answered it.
        let answered = Desk()
        (answered.questions, answered.isBusyUntil, answered.answersItself) = ([Self.page], 9, 4)
        await answered.close()
        XCTAssertEqual(answered.cards.count, 0)
        // Or it has asked the user already, in its own words.
        let asked = Desk()
        (asked.questions, asked.isBusyUntil, asked.lastAsked) = ([Self.page], 2, 1)
        await asked.close()
        XCTAssertEqual(asked.cards.count, 0)
        // A question from before has nothing to do with this.
        let before = Desk()
        (before.time, before.after, before.questions, before.answers, before.lastAsked) = (50, 50.3, [Self.page], [true], 40)
        await before.close()
        XCTAssertEqual(before.pressed, ["Leave"])
    }

    func testAnAppThatDoesNotTakeThePressIsNoted() async {
        let desk = Desk()
        (desk.questions, desk.answers, desk.isDeaf) = ([Self.page], [true], true)
        await desk.close()
        XCTAssertEqual(desk.pressed, ["Leave"], "it is pressed once")
        XCTAssertEqual(desk.notes, ["\"Leave site?\": the app did not take a press on \"Leave\", because the user said yes"])
    }
}
