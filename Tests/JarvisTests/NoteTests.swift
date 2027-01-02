import Foundation
import PDFKit
import XCTest
@testable import JarvisCore

/// Ramble mode and call notes: what starts and ends them, what is written down, and what the card is made of.
@MainActor
final class NoteTests: XCTestCase {
    private struct Examples: Decodable {
        struct Order: Decodable { let said: String, `is`: String? }
        struct Summary: Decodable { let answer: String, words: String?, mine: [String] }
        struct Voices: Decodable { let why: String, lines: [[Double]?], people: [Int] }
        let starts: [String], startsNot: [String], mayStart: [String], mayStartNot: [String], orders: [Order], summaries: [Summary], voices: [Voices]
    }

    private func examples() throws -> Examples {
        let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().appendingPathComponent("Shared/notes.json")
        return try JSONDecoder().decode(Examples.self, from: Data(contentsOf: file))
    }

    func testItStartsWhenAskedInPlainWords() throws {
        let all = try examples()
        for said in all.starts { XCTAssertTrue(NoteOrders.starts(said), said) }
        for said in all.startsNot { XCTAssertFalse(NoteOrders.starts(said), said) }
        for said in all.mayStart { XCTAssertTrue(NoteOrders.mayStart(said), said) }
        for said in all.mayStartNot { XCTAssertFalse(NoteOrders.mayStart(said), said) }
    }

    func testOnlyAnOrderEndsIt() throws {
        for example in try examples().orders { XCTAssertEqual(NoteOrders.read(example.said)?.rawValue, example.is, example.said) }
    }

    func testTheAnswerBecomesTheCard() throws {
        for example in try examples().summaries {
            let summary = NoteSummary.read(example.answer)
            XCTAssertEqual(summary?.inWords(), example.words, example.answer)
            XCTAssertEqual((summary?.plan ?? []).filter { $0.who == nil }.map(\.text), example.mine, example.answer)
        }
    }

    // MARK: - The notes

    private func book(_ lines: (Double, Double, String, String)...) -> NoteBook {
        let book = NoteBook()
        for (from, to, who, text) in lines { book.add(who, text, from: from, to: to) }
        return book
    }

    func testAPauseToThinkIsNoNewLineUntilItIsLong() {
        let book = book((2, 4, "You", " So the launch. "), (7, 9, "You", "It has to be March."), (65, 67, "You", "And the printer."), (70, 71, "You", "  "))
        XCTAssertEqual(book.inWords, "[0:02] So the launch. It has to be March.\n[1:05] And the printer.")
    }

    func testWhatIsWrittenDownLateStillStandsWhereItWasSaid() {
        let book = book((3_600, 3_602, "You", "Can you send the prices?"), (3_606, 3_607, "You", "Great."), (3_603, 3_605, "Others", "Yes, tomorrow."))
        XCTAssertEqual(book.inWords, "[1:00:00] You: Can you send the prices?\n[1:00:03] Others: Yes, tomorrow.\n[1:00:06] You: Great.")
    }

    func testTheOthersAreToldApartByTheirVoicesWhereThatIsClear() throws {
        for example in try examples().voices {
            let lines = example.lines.map { $0.map { CallerVoice.Heard(voice: $0.prefix(3).map(Float.init), seconds: $0[3]) } }
            XCTAssertEqual(NoteVoices.people(lines).map { $0 ?? -1 }, example.people, example.why)
        }
    }

    func testLinesOfOnePersonStandTogetherUnderTheirNameAndTheSummaryIsToldSo() {
        let book = NoteBook()
        let anna = CallerVoice.Heard(voice: [1, 0], seconds: 12), ben = CallerVoice.Heard(voice: [0, 1], seconds: 12)
        book.add("You", "Who does what?", from: 0, to: 2)
        book.add("Others", "I do the slides.", from: 2, to: 14, voice: anna)
        book.add("Others", "By Friday.", from: 15, to: 27, voice: anna)
        book.add("Others", "Then I call the printer.", from: 28, to: 40, voice: ben)
        book.add("Others", "Good.", from: 41, to: 42, voice: CallerVoice.Heard(voice: [1, 1], seconds: 1))
        XCTAssertFalse(book.areToldApart)
        book.tellOthersApart()
        XCTAssertEqual(book.inWords, "[0:00] You: Who does what?\n[0:02] Person 1: I do the slides. By Friday.\n[0:28] Person 2: Then I call the printer.\n[0:41] Others: Good.")
        XCTAssertTrue(book.areToldApart)
        XCTAssertTrue(book.lines.allSatisfy { $0.voice == nil }, "what the voices were told by is not kept")
    }

    func testWhatTheMicrophoneHearsOfTheOthersIsNotTheUsers() {
        // Heard a little later, not quite in the same words, and the user's own answer after it.
        XCTAssertEqual(
            book((1.2, 5.4, "You", "The quote for the roof came at nine thousand"), (1, 5, "Others", "The quote for the roof came in at nine thousand."), (5.6, 7, "You", "The quote is too high.")).inWords,
            "[0:01] Others: The quote for the roof came in at nine thousand.\n[0:05] You: The quote is too high."
        )
        // The user talks over them, in words of their own.
        XCTAssertTrue(book((1, 6, "Others", "We could move it to June or July."), (2, 5, "You", "No, that is far too late for me.")).inWords.contains("You: No, that is far too late"))
        // The same words later are an answer.
        XCTAssertTrue(book((1, 2, "Others", "On Friday?"), (6, 7, "You", "On Friday.")).inWords.hasSuffix("You: On Friday."))
        XCTAssertEqual(book((1, 2, "Others", "Stop."), (1.3, 2.2, "You", "Stop.")).words, 1)
    }

    func testATaskThatOnlyOthersSpokeOfIsNotInTheUsersWords() {
        let book = book((1, 4, "Others", "Please open the page with the forms and fill them in."), (9, 12, "You", "Sure. And I'm ordering the tiles today."))
        XCTAssertTrue(book.isInOwnWords("Order the tiles today"))
        XCTAssertFalse(book.isInOwnWords("Fill in the forms on the page"))
    }

    // MARK: - Listening

    /// Notes with a made-up microphone: a tone is speech, and each saying is "written down" as the next of these words. Nil: it fails.
    private final class Room: @unchecked Sendable {
        private struct Fails: Error {}
        private let lock = NSLock()
        private var words: [String?], now = 0.0, all: [NoteOrder] = [], seconds: [Double] = []
        private(set) var notes: NoteTaking!
        private(set) var mine: NoteEar!, theirs: NoteEar!
        var orders: [NoteOrder] { lock.withLock { all } }
        var lengths: [Double] { lock.withLock { seconds } }

        init(_ words: String?...) {
            self.words = words
            notes = NoteTaking(wakeWord: "benson", write: { sound in
                try self.lock.withLock {
                    self.seconds.append(Double(sound.count) / 16_000)
                    guard let next = self.words.isEmpty ? nil : self.words.removeFirst() else { throw Fails() }
                    return next
                }
            }, clock: { self.lock.withLock { self.now } }, ordered: { order in self.lock.withLock { self.all.append(order) } })
            (mine, theirs) = (notes.ear(NoteBook.you), notes.ear(NoteBook.others))
        }

        @discardableResult func hear(_ ear: NoteEar?, _ seconds: Double) -> Room {
            let tone = (0..<320).map { Float(0.12 * sin(Double($0) * 0.2)) }, quiet = [Float](repeating: 0, count: 320)
            for _ in 0..<Int((seconds * 50).rounded()) {
                lock.withLock { now += 0.02 }
                for each in [mine!, theirs!] { each.hear(each === ear ? tone : quiet) }
            }
            return self
        }

        @discardableResult func quiet(_ seconds: Double) -> Room { hear(nil, seconds) }
    }

    func testEachSayingIsWrittenDownAlsoTheOneUnderWayAtTheEnd() async {
        let room = Room("First the hall.", "Then the printer.")
        room.quiet(1).hear(room.mine, 2).quiet(6).hear(room.mine, 1.5)
        let words = await room.notes.end().inWords
        XCTAssertEqual(words, "[0:00] First the hall.\n[0:08] Then the printer.")
        XCTAssertLessThan(abs((room.lengths.first ?? 0) - 3), 0.1, "a little before it, and the pause that ended it")
        room.hear(room.mine, 2)
        XCTAssertEqual(room.lengths.count, 2, "it hears no more")
    }

    func testWhoeverTalksWithoutAPauseIsCutAtTheNextBreathAndLosesNothing() async {
        let room = Room("one", "two", "three", "four")
        room.hear(room.mine, 13).quiet(0.4).hear(room.mine, 40).quiet(1)
        let words = await room.notes.end().inWords
        XCTAssertEqual(words, "[0:00] one two three four")
        XCTAssertGreaterThan(room.lengths.reduce(0, +), 53.39)
        XCTAssertLessThan(room.lengths.max() ?? 99, NoteEar.longest + 0.1)
    }

    func testAClickIsNoSaying() async {
        let room = Room()
        room.quiet(1).hear(room.mine, 0.06).quiet(2)
        let isEmpty = await room.notes.end().isEmpty
        XCTAssertTrue(isEmpty)
    }

    func testTheOrderToEndIsNoNoteAndSomebodyElseCannotGiveIt() async {
        let room = Room("stop", "Benson, what time is it?", "We are nearly there.", "Ramble mode off.")
        room.hear(room.theirs, 1).quiet(5).hear(room.mine, 1).quiet(5).hear(room.mine, 1).quiet(5).hear(room.mine, 1).quiet(1)
        let words = await room.notes.end().inWords
        XCTAssertEqual(words, "[0:00] Others: stop\n[0:11] You: We are nearly there.")
        XCTAssertEqual(room.orders, [.done])
    }

    func testWhatCouldNotBeWrittenDownIsTriedAgainAndThenLeavesAMark() async {
        let room = Room(nil, "Second time lucky.", nil, nil)
        room.hear(room.mine, 1).quiet(6).hear(room.mine, 1).quiet(1)
        let words = await room.notes.end().inWords
        XCTAssertEqual(words, "[0:00] Second time lucky.\n[0:06] \(NoteTaking.unclear)")
    }

    // MARK: - From "ramble mode" to the card

    private static let launch = NoteSummary(title: "Launch", summary: "It moves to March.", plan: [NoteTask(text: "Tell the printer"), NoteTask(text: "Send the prices", who: "Anna")], questions: [])

    /// A desk with a made-up microphone, Mac and model.
    @MainActor private final class Desk {
        let desk = NotesDesk(), state = AppState.shared
        var microphone: NotesDesk.Hears?, mac: NotesDesk.Hears?
        var asked: [(notes: String, isCall: Bool)] = [], told: [String] = [], needsName: [Bool] = []
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("benson-notes-\(UUID().uuidString)")

        init(_ words: [String], answer: NoteSummary? = NoteTests.launch, macIsHeard: Bool = true) {
            (state.isWakeListeningEnabled, state.isMuted, state.noteCard, state.notes, state.replyText) = (true, false, nil, nil, nil)
            (state.takesNotesInCalls, state.suggestsCallNotes, state.offersNotes, state.hasCompletedOnboarding) = (false, true, false, true)
            state.pendingConfirmation = nil
            desk.offeredAt = nil
            desk.isScreenWatched = { false }
            desk.isBusy = { false }
            let left = Left(words)
            desk.hearMicrophone = { [weak self] hears in
                self?.microphone = hears
                return { self?.microphone = nil }
            }
            desk.hearMac = { [weak self] hears in
                self?.mac = hears
                return NotesDesk.MacSound(hasCarriedSound: { macIsHeard }, stop: { self?.mac = nil })
            }
            desk.canWrite = { true }
            desk.write = { _ in await left.next() }
            desk.isInCall = { false }
            desk.voiceOf = { _ in nil }
            desk.sumUp = { [weak self] notes, isCall, _ in
                self?.asked.append((notes, isCall))
                return answer
            }
            desk.tellModel = { [weak self] _, did in self?.told.append(did) }
            desk.keepListening = {}
            desk.needsName = { [weak self] in self?.needsName.append($0) }
            try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            desk.list = ToDoList(file: folder.appendingPathComponent("list.json"))
            desk.folder = folder
        }

        private actor Left {
            private var words: [String]
            init(_ words: [String]) { self.words = words }
            func next() -> String { words.isEmpty ? "" : words.removeFirst() }
        }

        /// One saying: the end of the notes closes it, so nobody has to wait for a pause.
        func talk(_ hears: NotesDesk.Hears?) { hears?((0..<16_000).map { Float(0.12 * sin(Double($0) * 0.2)) }) }

        func until(_ isSo: () -> Bool) async {
            for _ in 0..<400 where !isSo() { try? await Task.sleep(nanoseconds: 10_000_000) }
        }
    }

    func testItListensQuietlyAndThenShowsTheSummaryWithTheUsersTasksOnTheirList() async throws {
        let d = Desk(["So it has to be March."])
        XCTAssertEqual(d.desk.take("ramble mode")?.hasPrefix("I\u{2019}m listening"), true)
        XCTAssertEqual(d.state.notes?.text(isMuted: false), "Taking notes")
        XCTAssertEqual(d.state.notes?.text(isMuted: true), "Muted, no notes")
        d.talk(d.microphone)
        XCTAssertNil(d.desk.take("what time is it"), "said to Benson by name, it is a command as always")
        XCTAssertEqual(d.desk.take("I'm done"), "")
        await d.until { d.state.noteCard != nil }
        let card = try XCTUnwrap(d.state.noteCard)
        XCTAssertEqual(card.words, "# Launch\n\nIt moves to March.\n\n## To do\n\n- Tell the printer\n- Anna: Send the prices\n")
        XCTAssertTrue(card.whole.contains("## What was said\n\n[0:00] So it has to be March."))
        XCTAssertEqual(d.desk.list.copy.map(\.text), ["Tell the printer"], "Anna's task is not the user's")
        XCTAssertEqual(card.foot, "1 task is on your to-do list. The notes are deleted in 4 hours unless you save them.")
        XCTAssertEqual(d.asked.map(\.notes), ["[0:00] So it has to be March."])
        XCTAssertNil(d.state.notes)
        XCTAssertNil(d.microphone, "nobody listens for the notes any more")
        XCTAssertEqual(d.needsName, [true, false])
        XCTAssertEqual(d.told.count, 1)
        d.state.noteCard = nil
    }

    func testWithoutTheModelTheNotesThemselvesAreShown() async {
        let d = Desk(["So it has to be March."], answer: nil)
        _ = d.desk.take("take notes while I talk")
        d.talk(d.microphone)
        d.desk.tell(.done)
        await d.until { d.state.noteCard != nil }
        XCTAssertEqual(d.state.noteCard?.words, "[0:00] So it has to be March.")
        XCTAssertEqual(d.state.noteCard?.parts.count, 3)
        d.state.noteCard = nil
    }

    func testThrownAwayMeansGoneAndNothingLeavesTheMac() async {
        let d = Desk(["So it has to be March."])
        _ = d.desk.take("ramble mode")
        d.talk(d.microphone)
        _ = d.desk.take("cancel")
        await d.until { d.state.notes == nil }
        XCTAssertTrue(d.asked.isEmpty)
        XCTAssertNil(d.state.noteCard)
        XCTAssertEqual(d.state.replyText, "OK, I threw the notes away.")
    }

    func testMutedItHearsNothingSoItDoesNotStart() {
        let d = Desk([])
        d.state.isMuted = true
        XCTAssertEqual(d.desk.take("ramble mode")?.hasPrefix("I\u{2019}m muted"), true)
        XCTAssertFalse(d.desk.isOn)
        XCTAssertNil(d.microphone)
        d.state.isMuted = false
    }

    func testSwitchedOffItIsDone() async {
        let d = Desk(["So it has to be March."])
        _ = d.desk.take("ramble mode")
        d.talk(d.microphone)
        d.state.isWakeListeningEnabled = false
        await d.until { d.state.noteCard != nil }
        XCTAssertEqual(d.state.noteCard?.title, "Launch")
        XCTAssertFalse(d.desk.isOn)
        (d.state.noteCard, d.state.isWakeListeningEnabled) = (nil, true)
    }

    func testTheModelBeginsItOnlyWhenTheUsersWordsAskForIt() async {
        let d = Desk([])
        XCTAssertEqual(d.desk.note(for: "I want to think out loud for a bit, just listen"), NotesDesk.hint)
        XCTAssertNil(d.desk.note(for: "what does the page say"))
        let refused = await d.desk.run(kind: "ramble", "the launch", said: ["what does the page say"])
        XCTAssertFalse(refused.isDone)
        let begun = await d.desk.run(kind: "ramble", "the launch", said: ["I want to think out loud for a bit, just listen"])
        XCTAssertTrue(begun.isDone && d.desk.isOn)
        d.desk.tell(.drop)
        await d.until { d.state.notes == nil }
    }

    func testTheModelKnowsWhatStandsOnTheCardAndCanSaveAndCloseIt() async throws {
        let d = Desk([])
        d.state.noteCard = NoteCard(summary: Self.launch, notes: "[0:00] So.")
        XCTAssertEqual(d.desk.note()?.text.contains("It moves to March."), true)
        XCTAssertEqual(d.desk.note()?.holdsOthersWords, false)
        let saved = await d.desk.run(kind: "notes", "save", said: [])
        XCTAssertTrue(saved.isDone, saved.text)
        let file = try XCTUnwrap(d.state.noteCard?.savedAs)
        XCTAssertEqual(file.pathExtension, "pdf")
        XCTAssertEqual(d.state.noteCard?.foot, "Saved as \u{201C}\(file.lastPathComponent)\u{201D}.")
        let closed = await d.desk.run(kind: "notes", "close", said: [])
        XCTAssertTrue(closed.isDone)
        XCTAssertNil(d.state.noteCard)
        XCTAssertNil(d.desk.note())
        try? FileManager.default.removeItem(at: d.folder)
    }

    // MARK: - The file

    func testAFileIsNeverWrittenOverAndItsNameStaysInTheFolder() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("benson-notes-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        let day = try XCTUnwrap(Calendar(identifier: .gregorian).date(from: DateComponents(year: 2026, month: 12, day: 31, hour: 12)))
        let card = NoteCard(summary: NoteSummary(title: "../../a: b?", summary: "Short.", plan: [], questions: []), notes: "[0:00] Hello.", madeAt: day)
        let files = (0..<2).compactMap { _ in NoteFile.save(card, in: folder, pdf: { _ in nil }) }
        XCTAssertEqual(files.map(\.lastPathComponent), ["a b, 31 Dec 2026.md", "a b, 31 Dec 2026 2.md"])
        XCTAssertEqual(files.map { $0.deletingLastPathComponent().standardizedFileURL.path }, [folder, folder].map { $0.standardizedFileURL.path })
        XCTAssertEqual(try String(contentsOf: files[0], encoding: .utf8), "# ../../a: b?\n\nShort.\n\n## What was said\n\n[0:00] Hello.\n")
    }

    func testThePDFHoldsEverythingAsText() throws {
        let lines = (0..<90).map { "[\($0):00] Line number \($0) of what was said, long enough to need a second line on the page, so that there are several pages." }
        let card = NoteCard(summary: NoteSummary(title: "Launch", summary: "It moves to March.", plan: [NoteTask(text: "Pay", who: "Anna")], questions: ["Who?"]), notes: lines.joined(separator: "\n"))
        let data = try XCTUnwrap(NotePaper.pdf(card)), pages = try XCTUnwrap(PDFDocument(data: data))
        XCTAssertGreaterThan(pages.pageCount, 3)
        let text = (pages.string ?? "").split(whereSeparator: \.isWhitespace).joined(separator: " ")
        for words in ["Launch", "It moves to March.", "To do", "Anna: Pay", "Still open", "Who?", "What was said", "Line number 0 of", "Line number 89 of"] {
            XCTAssertTrue(text.contains(words), words)
        }
    }

    // MARK: - Calls

    func testACallsNotesBeginAndEndWithItAndAnInterruptionIsNoEnd() {
        var calls = CallTurns()
        let looks: [(at: Double, isInCall: Bool, isNoting: Bool, turn: CallTurn)] = [
            (0, false, false, .none), (4, true, false, .begin), (6, true, true, .none),
            (8, false, true, .none), (12, true, true, .none), // Maybe only the network.
            (14, false, true, .none), (20, false, true, .end), (24, true, false, .begin), (26, true, true, .none),
            (28, true, false, .none) // The user has ended them, so they stay ended.
        ]
        for look in looks { XCTAssertEqual(calls.turn(isInCall: look.isInCall, isNoting: look.isNoting, now: look.at), look.turn, "at \(look.at)") }
    }

    func testInACallBothSidesAreWrittenDownStopIsNoOrderAndTheEndShowsTheSummary() async throws {
        let d = Desk(["Stop. I will tell the printer myself, by five today.", "Fine. Anna sends the prices tomorrow, and the hall is still open."])
        d.desk.look(isInCall: true, now: 1)
        XCTAssertFalse(d.desk.isOn, "without the setting a call is left alone")
        d.state.takesNotesInCalls = true
        d.desk.look(isInCall: true, now: 5)
        XCTAssertEqual(d.state.notes?.isCall, true)
        XCTAssertNil(d.state.replyText, "nothing is said in the call")
        d.talk(d.microphone)
        try await Task.sleep(nanoseconds: 1_300_000_000)
        d.talk(d.mac)
        XCTAssertTrue(d.desk.isOn)
        d.desk.look(isInCall: false, now: 14)
        await d.until { d.state.noteCard != nil }
        let asked = try XCTUnwrap(d.asked.first)
        XCTAssertTrue(asked.isCall)
        XCTAssertEqual(asked.notes.components(separatedBy: "\n").map { $0.drop { $0 != " " } }, [" You: Stop. I will tell the printer myself, by five today.", " Others: Fine. Anna sends the prices tomorrow, and the hall is still open."])
        XCTAssertEqual(d.desk.list.copy.map(\.text), ["Tell the printer"])
        XCTAssertNil(d.mac, "the Mac's sound is let go")
        XCTAssertTrue(d.told.isEmpty, "what others said is not kept among the user's own words")
        XCTAssertEqual(d.desk.note()?.holdsOthersWords, true)
        (d.state.noteCard, d.state.takesNotesInCalls) = (nil, false)
    }

    func testAMacThatMayNotHearTheOthersSaysSo() async {
        let d = Desk([String(repeating: "word ", count: 15)], macIsHeard: false)
        d.state.takesNotesInCalls = true
        d.desk.look(isInCall: true, now: 5)
        d.talk(d.microphone)
        d.desk.tell(.done)
        await d.until { d.state.noteCard != nil }
        XCTAssertEqual(d.state.noteCard?.foot.hasPrefix("I couldn\u{2019}t hear the others."), true)
        (d.state.noteCard, d.state.takesNotesInCalls) = (nil, false)
    }

    // MARK: - The offer in a call

    func testNotesAreOfferedOnceACallGoesOnAndTheCardGoesByItselfOrWithTheCall() {
        func turns(_ looks: (at: Int, isInCall: Bool, isPossible: Bool)...) -> [String] {
            var offer = CallOffer()
            return looks.compactMap { look in offer.turn(isInCall: look.isInCall, isPossible: look.isPossible, now: Double(look.at)).map { "\(look.at):\($0)" } }
        }
        XCTAssertEqual(turns((0, true, true), (10, true, true), (21, true, true), (30, true, true), (80, true, true), (82, true, true)), ["21:true", "82:false"], "after a minute it goes")
        XCTAssertEqual(turns((0, true, true), (21, true, true), (30, false, true), (32, false, true)), ["21:true", "30:false"], "with the call")
        XCTAssertEqual(turns((0, true, true), (10, false, true), (20, true, true), (31, true, true), (41, true, true)), ["41:true"], "the microphone was only tried out")
        XCTAssertEqual(turns((0, true, true), (14, true, true), (18, false, true), (22, true, true)), ["22:true"], "only the network")
        XCTAssertEqual(turns((0, true, true), (21, true, false), (30, true, true)), ["30:true"], "it waits until Benson has nothing else to show")
        XCTAssertEqual(turns((0, true, true), (21, true, true), (23, true, false)), ["21:true", "23:false"], "muted")
        let now = Date()
        XCTAssertEqual([nil, -6, -7, 30].map { (days: Double?) in CallOffer.isDue(last: days.map { now.addingTimeInterval($0 * 86_400) }, now: now) }, [true, false, true, true])
    }

    func testWhatIsSaidToTheOffer() {
        for (said, answer) in [
            ("Benson, take notes", .takeNotes), ("yes please", .takeNotes), ("not now", .notNow), ("Benson, no thanks", .notNow), ("Never again.", .neverAgain),
            ("what does yes mean in this contract", nil), ("open the calendar", nil)
        ] as [(String, OfferAnswer?)] { XCTAssertEqual(CallOffer.read(said, wakeWord: "benson"), answer, said) }
    }

    func testTheShortcutTakesNotesOfThisCallOnlyAndNobodyHearsIt() async {
        let d = Desk(["We moved the launch to March and I will tell the printer today."])
        d.desk.isInCall = { true }
        await d.desk.shortcutPressed()
        XCTAssertEqual(d.state.notes?.isCall, true)
        XCTAssertNotNil(d.mac, "both sides are heard")
        XCTAssertNil(d.state.replyText, "the bar shows it, and nothing is said")
        XCTAssertFalse(d.state.takesNotesInCalls, "for this call only")
        d.talk(d.microphone)
        await d.desk.shortcutPressed()
        XCTAssertFalse(d.desk.isOn)
        await d.until { d.state.noteCard != nil }
        XCTAssertEqual(d.state.noteCard?.isCall, true, "the second press brings the summary")
        d.state.noteCard = nil
        // Begun with the key, they end with the call like any others.
        await d.desk.shortcutPressed()
        d.desk.look(isInCall: true, now: 100)
        d.desk.look(isInCall: false, now: 102)
        d.desk.look(isInCall: false, now: 110)
        XCTAssertFalse(d.desk.isOn)
        await d.until { d.state.notes == nil }
        d.state.isMuted = true
        await d.desk.shortcutPressed()
        XCTAssertFalse(d.desk.isOn)
        XCTAssertNotNil(d.state.replyText, "a key that does nothing says why")
        (d.state.isMuted, d.state.replyText) = (false, nil)
    }

    func testOutsideACallTheShortcutIsRambleMode() async {
        let d = Desk([])
        await d.desk.shortcutPressed()
        XCTAssertEqual(d.state.notes?.isCall, false)
        XCTAssertNil(d.mac, "the Mac's own sound is nobody's business then")
        XCTAssertEqual(d.state.replyText, NotesDesk.start)
        await d.desk.shortcutPressed()
        await d.until { d.state.notes == nil }
        d.state.replyText = nil
    }

    func testTheOfferIsMadeOnceAWeekAndTheYesIsForThisCallOnly() async {
        let d = Desk([])
        func isOffered(from start: Double) -> Bool {
            // The last call is over, and this one goes on.
            for at in [start - 40, start - 20] { d.desk.look(isInCall: false, now: at) }
            for at in [start, start + 21] { d.desk.look(isInCall: true, now: at) }
            return d.state.offersNotes
        }
        XCTAssertTrue(isOffered(from: 100))
        XCTAssertNil(d.microphone, "nothing is listened to before the yes")
        XCTAssertNil(d.state.replyText, "the others would hear it")
        XCTAssertEqual(d.desk.take("yes"), "")
        XCTAssertEqual(d.state.notes?.isCall, true)
        XCTAssertFalse(d.state.offersNotes)
        XCTAssertFalse(d.state.takesNotesInCalls, "for this call only")
        d.desk.look(isInCall: true, now: 123)
        d.desk.look(isInCall: false, now: 125)
        d.desk.look(isInCall: false, now: 133)
        await d.until { d.state.notes == nil }
        XCTAssertFalse(d.desk.isOn, "the notes end with the call")
        XCTAssertFalse(isOffered(from: 200), "not again so soon")
        d.desk.offeredAt = Date().addingTimeInterval(-8 * 86_400)
        d.desk.isScreenWatched = { true }
        XCTAssertFalse(isOffered(from: 300), "the others would see it")
        d.desk.isScreenWatched = { false }
        XCTAssertTrue(isOffered(from: 400))
        // Benson looks at the screen itself when somebody answers by voice.
        d.desk.isScreenWatched = { true }
        d.desk.look(isInCall: true, now: 423)
        XCTAssertTrue(d.state.offersNotes)
        d.desk.isScreenWatched = { false }
        d.desk.look(isInCall: true, now: 425)
        d.desk.isScreenWatched = { true }
        d.desk.look(isInCall: true, now: 427)
        XCTAssertTrue(d.state.offersNotes, "not two in a row")
        d.desk.look(isInCall: true, now: 429)
        XCTAssertFalse(d.state.offersNotes, "now somebody else sees it")
        d.desk.isScreenWatched = { false }
        XCTAssertTrue(isOffered(from: 450), "nobody could answer, so it did not count")
        d.desk.answer(.neverAgain)
        d.desk.offeredAt = nil
        XCTAssertFalse(isOffered(from: 500))
        d.state.suggestsCallNotes = true
        XCTAssertTrue(isOffered(from: 600), "the settings take it back")
        d.state.isMuted = true
        d.desk.look(isInCall: true, now: 623)
        XCTAssertFalse(d.state.offersNotes)
        (d.state.isMuted, d.desk.offeredAt) = (false, nil)
    }

    func testWhileNotesAreTakenOnlyTheNameCountsAsInACall() {
        let monitor = MediaPlaybackMonitor(look: { .init(playing: false) }), now = ProcessInfo.processInfo.systemUptime
        XCTAssertFalse(monitor.isPlaying || monitor.isInCall)
        monitor.notesAreTaken(true, now: now - 10)
        XCTAssertTrue(monitor.isPlaying && monitor.isInCall)
        XCTAssertEqual(OpenMicMediaPolicy.verdict(speechStart: now - 1, now: now, playback: monitor.playback()), .held)
        monitor.notesAreTaken(false, now: now - 2)
        XCTAssertFalse(monitor.isPlaying || monitor.isInCall)
        // What was said while they were taken belongs to them, and what comes after is for Benson again.
        XCTAssertEqual(OpenMicMediaPolicy.verdict(speechStart: now - 3, now: now, playback: monitor.playback()), .held)
        XCTAssertEqual(OpenMicMediaPolicy.verdict(speechStart: now - 1, now: now, playback: monitor.playback()), .open)
    }
}
