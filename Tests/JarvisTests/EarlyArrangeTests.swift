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

    func testTheQuestionSaysWhatIsOpenAndWhetherTheSentenceGoesOn() {
        XCTAssertEqual(WindowPlan.question("put this left", isFinished: true, open: ["Notes", "Terminal"], front: "Terminal"), "Open apps: Notes, Terminal (in front)\nThey said: \"put this left\"")
        XCTAssertEqual(WindowPlan.question("put this", isFinished: false, open: [], front: nil), "Open apps: none\nThey said so far: \"put this\u{2026}\"")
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
        let (arranger, desk) = arranger(["a": WindowPlan(places: [terminal]), "b": WindowPlan(places: [terminal], isAll: true)])
        desk.isModelLooking = true
        arranger.paused("a")
        await settle()
        XCTAssertEqual(desk.moved, [])
        arranger.paused("b")
        await settle()
        XCTAssertEqual(desk.moved, ["Terminal right"])
    }

    func testAWindowThatDidNotMoveIsNotDone() async {
        let (arranger, desk) = arranger(["a": WindowPlan(places: [terminal], isAll: true)])
        desk.works = false
        arranger.paused("a")
        await settle()
        let end = await arranger.handOver("a") { true }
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
        let (arranger, desk) = arranger(["a": WindowPlan(places: [terminal], isAll: true)])
        desk.isHeld = true
        arranger.paused("a")
        await settle()
        arranger.drop()
        desk.isHeld = false
        await settle()
        XCTAssertEqual(desk.moved, [])
    }

    /// "On the left. No, on the right": the last word counts.
    func testAChangeOfMindMovesItAgain() async {
        let (arranger, desk) = arranger(["a": WindowPlan(places: [.init(app: "Terminal", layout: .left)]), "b": WindowPlan(places: [terminal], isAll: true)])
        arranger.paused("a")
        await settle()
        arranger.paused("b")
        await settle()
        XCTAssertEqual(desk.moved, ["Terminal left", "Terminal right"])
        let end = await arranger.handOver("b") { true }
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
