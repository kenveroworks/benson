import XCTest
@testable import JarvisCore

/// Windows that move while the user is still talking. Nothing here asks a model or moves a real window.
@MainActor
final class EarlyArrangeTests: XCTestCase {

    // MARK: The answer

    private func plan(_ answer: String) -> WindowPlan {
        WindowPlan(answer: answer) { name in ["Terminal", "Calculator", "Brave Browser"].first { $0.caseInsensitiveCompare(name) == .orderedSame } }
    }

    func testAnAnswerIsRead() {
        XCTAssertEqual(plan("window: right: Terminal\nwindow: left: Calculator"),
                       WindowPlan(places: [.init(app: "Terminal", layout: .right), .init(app: "Calculator", layout: .left)], isAll: true))
        XCTAssertEqual(plan("- Window: Top right: terminal (in front)\nother: play some jazz"), WindowPlan(places: [.init(app: "Terminal", layout: .topRight)]))
        XCTAssertEqual(plan("window: full: Brave Browser").places, [.init(app: "Brave Browser", layout: .maximize)])
        XCTAssertEqual(plan("none"), WindowPlan())
        XCTAssertEqual(plan(""), WindowPlan())
    }

    /// "Summarise the post at the top" once moved the browser to the top, and the summary was forgotten.
    func testWhatIsSomewhereOnAPageMovesNoWindow() {
        XCTAssertEqual(plan("other: summarise the post at the top"), WindowPlan())
        XCTAssertEqual(plan("other: window: top: Brave Browser"), WindowPlan())
        XCTAssertEqual(plan("top: Brave Browser"), WindowPlan(), "it did not say that this is a window")
    }

    /// Then the model that sees the screen does the command as well.
    func testAnythingInDoubtIsNotAll() {
        for rest in ["other: write a shopping list", "unfinished", "other:", "Then I would open the notes.", "window: over there: Calculator", "window: left: Unknown app"] {
            let some = plan("window: right: Terminal\n\(rest)")
            XCTAssertEqual(some.places, [.init(app: "Terminal", layout: .right)], rest)
            XCTAssertFalse(some.isAll, rest)
        }
        XCTAssertFalse(plan("none").isAll, "nothing to do")
        let site = plan("window: left: chess.com\nwindow: right: Terminal")
        XCTAssertEqual(site.places, [.init(app: "Terminal", layout: .right)])
        XCTAssertFalse(site.isAll, "a site is no app")
        let twice = plan("window: left: Terminal\nwindow: right: Terminal\nwindow: right: Calculator")
        XCTAssertEqual(twice.places, [.init(app: "Calculator", layout: .right)], "two windows of one app")
        XCTAssertFalse(twice.isAll)
    }

    func testItIsKnownWhatWasSaidBeforeEverythingElse() {
        XCTAssertEqual(plan("window: right: Terminal\nother: open X\nwindow: left: Calculator").saidFirst, 1)
        XCTAssertEqual(plan("window: right: Terminal\nwindow: left: x.com").saidFirst, 1, "a site is no app")
        XCTAssertEqual(plan("window: left: x.com\nwindow: right: Terminal").saidFirst, 0)
        XCTAssertEqual(plan("window: left: Terminal\nwindow: right: Terminal\nwindow: right: Calculator").saidFirst, 0, "two windows of one app")
        XCTAssertEqual(plan("window: right: Terminal\nwindow: left: Calculator\nunfinished").saidFirst, 2)
        XCTAssertEqual(plan("window: full: Terminal\nother: play").meant(by: "terminal in full screen and play").saidFirst, 1)
    }

    func testTheQuestionSaysWhatIsOpenAndWhetherTheSentenceGoesOn() {
        XCTAssertEqual(WindowPlan.question("put this left", isFinished: true, open: ["Notes", "Terminal"], front: "Terminal"), "Open apps: Notes, Terminal (in front)\nThey said: \"put this left\"")
        XCTAssertEqual(WindowPlan.question("put this", isFinished: false, open: [], front: nil), "Open apps: none\nThey said so far: \"put this\u{2026}\"")
    }

    /// "Can you move it further left?" right after a question about a file moved the terminal.
    func testTheQuestionSaysWhatTheyTalkedAboutBefore() {
        XCTAssertEqual(WindowPlan.question("move it left", before: ["what is that file", "read it to me"], isFinished: true, open: ["Notes"], front: "Notes"),
                       "Open apps: Notes (in front)\nBefore that they said: \"what is that file\", then \"read it to me\"\nThey said: \"move it left\"")
        XCTAssertTrue(WindowPlan.question("left", before: [String(repeating: "a", count: 300)], isFinished: true, open: [], front: nil).contains("\"\(String(repeating: "a", count: 200))\""))
    }

    // MARK: One sentence

    @MainActor
    private final class Desk {
        var asked: [String] = [], moved: [String] = []
        var answers: [String: WindowPlan] = [:]
        var works = true, isModelLooking = false
        /// Answers wait here until they are let go.
        var isHeld = false
    }

    private func arranger(_ answers: [String: WindowPlan]) -> (EarlyArranger, Desk) {
        let arranger = EarlyArranger(), desk = Desk()
        desk.answers = answers
        arranger.ask = { words, _ in
            desk.asked.append(words)
            while desk.isHeld { await Task.yield() }
            return desk.answers[words]
        }
        arranger.move = { place in
            desk.moved.append("\(place.app) \(place.layout.rawValue)")
            let worked = desk.works
            return Task { WindowMove(worked: worked, detail: "\(place.app) \(place.layout.place)", reply: "", app: place.app, layout: place.layout) }
        }
        arranger.isModelLooking = { desk.isModelLooking }
        return (arranger, desk)
    }

    private func settle() async { for _ in 0..<50 { await Task.yield() } }

    private let terminal = WindowPlan.Place(app: "Terminal", layout: .right), calculator = WindowPlan.Place(app: "Calculator", layout: .left)

    /// "Move the terminal to the right side of the screen and then open the calculator on the left": the first window moves
    /// before the second is named.
    func testAWindowMovesAsSoonAsItsPlaceWasSaid() async {
        let words = "Move the terminal to the right side of the screen and then open the calculator on the left".split(separator: " ")
        let whole = words.joined(separator: " ")
        let (arranger, desk) = arranger([
            words.prefix(7).joined(separator: " "): WindowPlan(places: [terminal]), whole: WindowPlan(places: [terminal, calculator], isAll: true)
        ])
        for count in 1...words.count {
            let apps = count < 4 ? 0 : count < 17 ? 1 : 2
            arranger.heard(words.prefix(count).joined(separator: " "), apps: apps)
            await settle()
            if count == 7 { XCTAssertEqual(desk.moved, ["Terminal right"]) }
        }
        XCTAssertEqual(desk.asked.first, "Move the terminal to the right side")
        XCTAssertLessThanOrEqual(desk.asked.count, EarlyArranger.mostQuestions)
        arranger.newSentence()
        let end = await arranger.handOver(whole) { true }
        let moves = await end.isAll ? end.moves : end.later?.value ?? []
        XCTAssertEqual(moves.map(\.app), ["Terminal", "Calculator"])
        XCTAssertEqual(desk.moved, ["Terminal right", "Calculator left"], "each window moves once")
    }

    /// The first question came one word before the place, and the next one only after the pause.
    func testItAsksAgainSoonWhenThePlaceWasNotSaidYet() async {
        let words = "Open my terminal and move it to the right and".split(separator: " ")
        let (arranger, desk) = arranger([words.prefix(9).joined(separator: " "): WindowPlan(places: [terminal])])
        for count in 1...words.count {
            arranger.heard(words.prefix(count).joined(separator: " "), apps: count < 4 ? 0 : 1)
            await settle()
        }
        XCTAssertEqual(desk.asked.map { $0.split(separator: " ").count }, [7, 9])
        XCTAssertEqual(desk.moved, ["Terminal right"])
    }

    /// "Open the terminal and move it to ...": the model said "full" once and "left" another time.
    func testAPlaceNobodyHasSaidYetIsAGuess() async {
        let words = "Open the terminal and move it to the right and then open the calculator".split(separator: " ")
        let guess = WindowPlan.Place(app: "Terminal", layout: .maximize), wrong = WindowPlan.Place(app: "Calculator", layout: .right)
        let (arranger, desk) = arranger([
            words.prefix(7).joined(separator: " "): WindowPlan(places: [guess]), words.prefix(9).joined(separator: " "): WindowPlan(places: [terminal]),
            words.joined(separator: " "): WindowPlan(places: [terminal, wrong]),
        ])
        for count in 1...words.count {
            arranger.heard(words.prefix(count).joined(separator: " "), apps: count < 4 ? 0 : 1)
            await settle()
        }
        arranger.paused(words.joined(separator: " "))
        await settle()
        XCTAssertEqual(desk.moved, ["Terminal right"], "one \"right\" is one window")
    }

    func testAPlaceInOtherWordsNeedsTwoAnswers() {
        let left = WindowPlan(places: [calculator]), said = "put the calculator beside it"
        XCTAssertEqual(left.surePlaces(said: said, before: []), [])
        XCTAssertEqual(left.surePlaces(said: said, before: [calculator]), [calculator])
        XCTAssertEqual(left.surePlaces(said: "the calculator on the LEFT, please", before: []), [calculator])
        let full = WindowPlan(places: [.init(app: "Terminal", layout: .maximize)])
        XCTAssertEqual(full.surePlaces(said: "make the terminal full screen", before: []), full.places)
        XCTAssertEqual(full.surePlaces(said: "open the terminal and move it to", before: []), [])
        let corner = WindowPlan(places: [.init(app: "Terminal", layout: .topRight)])
        XCTAssertEqual(corner.surePlaces(said: "terminal in the top right corner", before: []), corner.places)
        XCTAssertEqual(corner.surePlaces(said: "terminal on the right", before: []), [])
    }

    /// The question to the model has one word for both.
    func testFullScreenIsNotTheSameAsFillingTheScreen() {
        let full = WindowPlan(places: [.init(app: "Terminal", layout: .maximize), calculator], isAll: true)
        let own = WindowPlan(places: [.init(app: "Terminal", layout: .fullScreen), calculator], isAll: true)
        XCTAssertEqual(full.meant(by: "calculator on the left and the terminal in full screen"), own)
        XCTAssertEqual(full.meant(by: "calculator on the left and the terminal should fill the screen"), full)
        XCTAssertEqual(own.surePlaces(said: "calculator on the left and the terminal in full screen", before: []), own.places)
    }

    /// "Make it full screen" was done with a key. The answer that came right after it undid that.
    func testNothingMovesForWhatWasDoneInAnotherWay() async {
        let (arranger, desk) = arranger(["terminal right": WindowPlan(places: [terminal], isAll: true), "calculator left": WindowPlan(places: [calculator], isAll: true)])
        desk.isHeld = true
        let end = await arranger.handOver("terminal right") { true }
        arranger.wasDoneOtherwise()
        arranger.newSentence()
        arranger.paused("calculator left")
        desk.isHeld = false
        let late = await end.later?.value
        await settle()
        XCTAssertNil(late)
        XCTAssertEqual(desk.moved, ["Calculator left"], "the next sentence keeps its windows")
    }

    /// "Open my terminal and move it to the right and ... | then open the calculator": the pause was not the end.
    func testAWindowDoesNotWaitForTheEndWhenTheUserGoesOn() async {
        let said = "open my terminal and move it to the right and"
        let (arranger, desk) = arranger([said: WindowPlan(places: [terminal])])
        desk.isModelLooking = true
        arranger.goesOn()
        _ = await arranger.handOver(said) { true }
        await settle()
        XCTAssertEqual(desk.moved, [], "the model looks at the screen, and nobody goes on yet")
        arranger.newSentence()
        arranger.goesOn()
        XCTAssertEqual(desk.moved, ["Terminal right"])
        arranger.goesOn()
        XCTAssertEqual(desk.moved, ["Terminal right"], "once")
    }

    func testASentenceWithoutAnAppAsksOnlyWhenItIsOver() async {
        let (arranger, desk) = arranger(["put that on the right side": WindowPlan(places: [terminal], isAll: true)])
        for words in ["put that on", "put that on the right side"] { arranger.heard(words, apps: 0) }
        await settle()
        XCTAssertEqual(desk.asked, [])
        arranger.paused("put that on the right side")
        await settle()
        XCTAssertEqual(desk.moved, ["Terminal right"])
        let end = await arranger.handOver("Put that on the right side.") { true }
        XCTAssertTrue(end.isAll)
        XCTAssertEqual(desk.asked.count, 1, "the same words are not asked about again")
    }

    /// "Can you move it | further left?": the model guessed a place at the pause, and the terminal was made large.
    func testAPauseMovesOnlyWhatWasSaid() async {
        let guess = WindowPlan(places: [.init(app: "Terminal", layout: .maximize)], isAll: true)
        let (arranger, desk) = arranger(["can you move it": guess, "can you move it further left": WindowPlan()])
        arranger.paused("can you move it")
        await settle()
        XCTAssertEqual(desk.moved, [])
        let end = await arranger.handOver("can you move it further left") { true }
        _ = await end.later?.value
        XCTAssertFalse(end.isAll)
        XCTAssertEqual(desk.moved, [], "the guess is not taken up later either")
    }

    /// The first answer is still on its way when the user has said the rest.
    func testALateGuessFromThePauseMovesNothing() async {
        let guess = WindowPlan(places: [.init(app: "Terminal", layout: .maximize)], isAll: true)
        let (arranger, desk) = arranger(["can you move it": guess, "can you move it further left": WindowPlan()])
        desk.isHeld = true
        arranger.paused("can you move it")
        await settle()
        let end = await arranger.handOver("can you move it further left") { true }
        desk.isHeld = false
        _ = await end.later?.value
        await settle()
        XCTAssertEqual(desk.moved, [])
    }

    /// The model's word counts once the sentence is over, also for a place said in other words.
    func testAPlaceInOtherWordsMovesAtTheEnd() async {
        let said = "das Terminal bitte nach rechts"
        let (arranger, desk) = arranger([said: WindowPlan(places: [terminal], isAll: true)])
        arranger.paused(said)
        await settle()
        XCTAssertEqual(desk.moved, [])
        let end = await arranger.handOver(said) { true }
        XCTAssertTrue(end.isAll)
        XCTAssertEqual(desk.moved, ["Terminal right"])
        XCTAssertEqual(desk.asked.count, 1)
    }

    func testWhatElseWasAskedForGoesToTheModel() async {
        let (arranger, desk) = arranger(["terminal right and tell me the time": WindowPlan(places: [terminal])])
        arranger.paused("terminal right and tell me the time")
        await settle()
        let end = await arranger.handOver("terminal right and tell me the time") { true }
        XCTAssertFalse(end.isAll)
        XCTAssertNil(end.later)
        XCTAssertEqual(end.moves.map(\.app), ["Terminal"], "the model is told")
        XCTAssertEqual(desk.moved, ["Terminal right"])
    }

    /// Its picture of the screen would be wrong.
    func testNothingMovesUnderTheModelUnlessThatIsAll() async {
        let (arranger, desk) = arranger(["terminal right and": WindowPlan(places: [terminal]), "terminal right": WindowPlan(places: [terminal], isAll: true)])
        desk.isModelLooking = true
        arranger.paused("terminal right and")
        await settle()
        XCTAssertEqual(desk.moved, [])
        arranger.paused("terminal right")
        await settle()
        XCTAssertEqual(desk.moved, ["Terminal right"])
    }

    /// "Open terminal on the right and open X on the left": the answer about the windows came while the model was looking, and
    /// the model wrote X first.
    func testWhatWasSaidFirstGoesBeforeTheFirstStep() async {
        let said = "open terminal on the right and open X on the left", notes = WindowPlan.Place(app: "Notes", layout: .top)
        func begun(_ plan: WindowPlan, before app: String? = nil, isWanted: Bool = true, words: String = said, twice: Bool = false) async -> [String] {
            let (arranger, desk) = arranger([words: plan])
            desk.isModelLooking = true
            _ = await arranger.handOver(words) { isWanted }
            await settle()
            XCTAssertEqual(desk.moved, [], "not under the model")
            var began: [String] = []
            for _ in 0..<(twice ? 2 : 1) {
                _ = arranger.beginWhatWasSaidFirst(before: app) { place in
                    began.append(place.app)
                    return Task { WindowMove(worked: true, detail: "", reply: "", app: place.app, layout: place.layout) }
                }
            }
            return began
        }
        var some = await begun(WindowPlan(places: [terminal], saidFirst: 1), twice: true)
        XCTAssertEqual(some, ["Terminal"], "once")
        some = await begun(WindowPlan(places: [terminal], saidFirst: 0))
        XCTAssertEqual(some, [], "X was said first")
        some = await begun(WindowPlan(places: [terminal], saidFirst: 1), before: "terminal")
        XCTAssertEqual(some, [], "the first step is about it")
        some = await begun(WindowPlan(places: [terminal, calculator, notes], saidFirst: 3), before: "Calculator", words: "terminal right calculator left notes top")
        XCTAssertEqual(some, ["Terminal"], "only what was said before the step's own app")
        some = await begun(WindowPlan(places: [notes, terminal], saidFirst: 2))
        XCTAssertEqual(some, [], "nobody said top, so that is a guess, and the next one was not first")
        some = await begun(WindowPlan(places: [terminal], saidFirst: 1), isWanted: false)
        XCTAssertEqual(some, [], "the user has said something else")
    }

    func testAWindowThatDidNotMoveIsNotDone() async {
        let (arranger, desk) = arranger(["terminal right": WindowPlan(places: [terminal], isAll: true)])
        desk.works = false
        arranger.paused("terminal right")
        await settle()
        let end = await arranger.handOver("terminal right") { true }
        XCTAssertFalse(end.isAll)
    }

    func testALateAnswerCountsOnlyWhileItIsStillWanted() async {
        for isWanted in [true, false] {
            let (arranger, desk) = arranger(["a": WindowPlan(places: [terminal], isAll: true)])
            desk.isHeld = true
            let end = await arranger.handOver("a") { isWanted }
            XCTAssertFalse(end.isAll)
            desk.isHeld = false
            let late = await end.later?.value
            XCTAssertEqual(late?.map(\.app), isWanted ? ["Terminal"] : nil)
            XCTAssertEqual(desk.moved, isWanted ? ["Terminal right"] : [])
        }
    }

    func testStopEndsIt() async {
        let (arranger, desk) = arranger(["terminal right": WindowPlan(places: [terminal], isAll: true)])
        desk.isHeld = true
        arranger.paused("terminal right")
        await settle()
        arranger.drop()
        desk.isHeld = false
        await settle()
        XCTAssertEqual(desk.moved, [])
    }

    /// Somebody else talks right after the command: nothing moves for them, and the command keeps its windows.
    func testNothingMovesForSomebodyElse() async {
        let (arranger, desk) = arranger(["terminal right": WindowPlan(places: [terminal], isAll: true), "calculator left": WindowPlan(places: [calculator], isAll: true)])
        arranger.paused("terminal right")
        await settle()
        arranger.newSentence()
        desk.isHeld = true
        arranger.paused("calculator left")
        await settle()
        arranger.leaveOutThis()
        desk.isHeld = false
        await settle()
        XCTAssertEqual(desk.moved, ["Terminal right"])
        let end = await arranger.handOver("terminal right") { true }
        XCTAssertTrue(end.isAll)
        XCTAssertEqual(end.moves.map(\.app), ["Terminal"])
    }

    /// Side talk is known for it only when it is over, and the next sentence may have begun.
    func testNothingMovesForSideTalk() async {
        for hasNextBegun in [false, true] {
            let (arranger, desk) = arranger(["terminal right": WindowPlan(places: [terminal], isAll: true)])
            desk.isHeld = true
            arranger.paused("terminal right")
            await settle()
            if hasNextBegun { arranger.newSentence() }
            arranger.leaveOutUntaken()
            desk.isHeld = false
            await settle()
            XCTAssertEqual(desk.moved, [])
        }
    }

    func testSideTalkTakesNothingFromARunningCommand() async {
        let (arranger, desk) = arranger(["a": WindowPlan(places: [terminal], isAll: true)])
        desk.isHeld = true
        let end = await arranger.handOver("a") { true }
        arranger.newSentence()
        arranger.leaveOutUntaken()
        desk.isHeld = false
        let late = await end.later?.value
        XCTAssertEqual(late?.map(\.app), ["Terminal"])
    }

    /// "On the left. No, on the right": the last word counts.
    func testAChangeOfMindMovesItAgain() async {
        let first = "terminal on the left", both = "terminal on the left no on the right"
        let (arranger, desk) = arranger([first: WindowPlan(places: [.init(app: "Terminal", layout: .left)]), both: WindowPlan(places: [terminal], isAll: true)])
        arranger.paused(first)
        await settle()
        arranger.paused(both)
        await settle()
        XCTAssertEqual(desk.moved, ["Terminal left", "Terminal right"])
        let end = await arranger.handOver(both) { true }
        XCTAssertTrue(end.isAll)
        XCTAssertEqual(end.moves.map(\.layout), [.right])
    }

    func testAStoryFullOfNamesAsksNoMoreThanAFewTimes() async {
        let (arranger, desk) = arranger([:])
        for count in 1...80 { arranger.heard(Array(repeating: "word", count: count).joined(separator: " ") + "\(count)", apps: count / 3) }
        await settle()
        XCTAssertEqual(desk.asked.count, EarlyArranger.mostQuestions)
    }
}
