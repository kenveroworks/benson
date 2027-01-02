import SwiftUI
import XCTest
@testable import JarvisCore

final class QuestionAnswerTests: XCTestCase {
    private let english = VoiceLexicon.active

    // MARK: "Send it" needs no long wait

    func testOnlyAClearGoAheadIsTakenEarly() {
        func goes(_ said: String) -> Bool { MessageAnswer.isGoAhead(said, wakeWord: "benson", lexicon: english) }
        for said in ["Send", "send it", "Yes, send it.", "Send that please", "Allow", "Go ahead", "post it now", "Benson, send it"] {
            XCTAssertTrue(goes(said), said)
        }
        // People go on after these, or mean something else.
        for said in ["Yes", "yeah", "okay", "send it to Anna instead", "send it but change the time", "don't send it", "not yet", "make it shorter", "send later", ""] {
            XCTAssertFalse(goes(said), said)
        }
    }

    /// Goes through a second and a half in steps of 20 ms. `loud`: when there was speech. Gives back what happened, and when (ms).
    private func steps(loud: [ClosedRange<Int>], live: (Int) -> String = { _ in "" }, after: Int = AnswerPause.countMs, isYes: (Int) -> Bool) -> [String] {
        var pause = AnswerPause(after: 100), happened: [String] = []
        for ms in stride(from: 0, through: 1_500, by: 20) {
            let lastLoud = loud.filter { $0.lowerBound <= ms }.map { min($0.upperBound, ms) }.max()
            switch pause.next(now: 200 + Double(ms) / 1_000, loudAt: lastLoud.map { 200 + Double($0) / 1_000 } ?? 100, live: live(ms)) {
            case .wait: continue
            case .hear:
                happened.append("hear \(ms)")
                if isYes(ms) { pause.isYes(after: after) }
            case .wentOn: happened.append("went on \(ms)")
            case .count: happened.append("count \(ms)")
            case .countYes: happened.append("yes \(ms)")
            }
        }
        return happened
    }

    func testAYesIsHeardAtTheFirstPauseAndCountsAfterALongerOne() {
        XCTAssertEqual(steps(loud: []) { _ in true }, [], "nothing said")
        XCTAssertEqual(steps(loud: [200...500]) { _ in true }, ["hear 600", "yes 860"])
        XCTAssertEqual(steps(loud: [200...500]) { _ in false }, ["hear 600", "count 860"], "what is no clear yes is heard once more")
        // "Send it … but change the time."
        XCTAssertEqual(steps(loud: [200...500, 640...1_000]) { $0 < 700 }, ["hear 600", "went on 800", "hear 1100", "count 1360"])
        // A click of the mouse takes nothing back. The yes counts from there.
        XCTAssertEqual(steps(loud: [200...500, 700...720]) { _ in true }, ["hear 600", "hear 820", "yes 1080"])
        // Late live words: it is heard again before it counts.
        XCTAssertEqual(steps(loud: [200...500], live: { $0 < 700 ? "send" : "send it later" }) { $0 < 650 }, ["hear 600", "hear 700", "count 860"])
    }

    /// "Allow" at a message, first taken for another word: it shows at once, and waits longer for what may still go into the message.
    func testAnAllowOfTheSecondHearingWaitsLongerAtAMessage() {
        XCTAssertEqual(steps(loud: [200...500], after: AnswerPause.messageMs) { _ in true }, ["hear 600", "yes 1200"])
        XCTAssertEqual(steps(loud: [200...500, 1_000...1_300], after: AnswerPause.messageMs) { $0 < 700 }, ["hear 600", "went on 1160", "hear 1400"], "it went on")
    }

    func testAFreshRecognizerSessionLosesNoAnswer() {
        var pause = AnswerPause(after: 100)
        XCTAssertEqual(pause.next(now: 200.1, loudAt: 200, live: ""), .hear)
        pause.isYes()
        // The clock of the last loud moment starts again at zero.
        XCTAssertEqual(pause.next(now: 200.2, loudAt: 0, live: ""), .wait)
        XCTAssertEqual(pause.next(now: 200.36, loudAt: 0, live: ""), .countYes)
        XCTAssertEqual(pause.next(now: 201, loudAt: 0, live: ""), .wait, "it counts once")
    }

    func testWhatIsAClearYesAtAMessageAndAtACard() {
        func isClear(_ said: String, isMessage: Bool, isHeldForMedia: Bool = false) -> Bool {
            let question = PendingConfirmation(summary: "", reason: "", commandPreview: "", isMessage: isMessage)
            return WakeAndSTTManager.isClearYes(said, to: question, isHeldForMedia: isHeldForMedia, wakeWord: "benson", lexicon: english)
        }
        for said in ["Send.", "Send it.", "Yes, send it", "go ahead"] { XCTAssertTrue(isClear(said, isMessage: true), said) }
        for said in ["Yes.", "Send it to Anna instead", "Don't send it", "Sand", ""] { XCTAssertFalse(isClear(said, isMessage: true), said) }
        XCTAssertFalse(isClear("Send it.", isMessage: true, isHeldForMedia: true), "a video says it too")
        for said in ["Allow.", "Yes, go ahead"] { XCTAssertTrue(isClear(said, isMessage: false), said) }
        for said in ["Yes.", "Send it", "What happens if I allow this?", "Hello"] { XCTAssertFalse(isClear(said, isMessage: false), said) }
        XCTAssertTrue(isClear("Allow", isMessage: false, isHeldForMedia: true))
        XCTAssertFalse(isClear("Go ahead", isMessage: false, isHeldForMedia: true))
    }

    // MARK: The card shows the answer

    @MainActor
    func testTheButtonIsGreenBeforeTheYesCountsAndGoesBackWhenMoreFollows() {
        let state = AppState.shared
        defer { state.pendingConfirmation = nil }
        let question = ask("Send to Anna")
        state.yesIsComing(true)
        XCTAssertTrue(state.questionAnswer.isYesOnce)
        XCTAssertFalse(state.questionAnswer.isGiven, "nothing has gone out: the other button still works")
        XCTAssertEqual(state.pendingConfirmation, question)
        // The live words come after it.
        state.soundsLikeYes(true)
        state.soundsLikeYes(false)
        XCTAssertEqual(state.questionAnswer, .coming)
        state.yesIsComing(false)
        XCTAssertEqual(state.questionAnswer, .none)

        // A plain yes that waits is not touched by it.
        state.soundsLikeYes(true)
        state.yesIsComing(false)
        XCTAssertEqual(state.questionAnswer, .heard)

        state.yesIsComing(true)
        state.showYes(always: false)
        state.pendingConfirmation = nil
        XCTAssertTrue(state.questionAnswer.isGiven)
        XCTAssertEqual(state.questionOnScreen, question)
    }

    @MainActor
    private func ask(_ summary: String) -> PendingConfirmation {
        let question = PendingConfirmation(summary: summary, reason: "", commandPreview: "Hi, I'm on my way.", isMessage: true)
        AppState.shared.pendingConfirmation = question
        return question
    }

    @MainActor
    func testTheTickShowsForAMomentAndGoes() async throws {
        let state = AppState.shared
        defer { state.pendingConfirmation = nil }
        let question = ask("Send to Anna")
        XCTAssertEqual(state.questionAnswer, .none)
        state.soundsLikeYes(true)
        XCTAssertEqual(state.questionAnswer, .heard)
        state.soundsLikeYes(false)
        XCTAssertEqual(state.questionAnswer, .none)

        state.showYes(always: false)
        state.pendingConfirmation = nil
        XCTAssertEqual(state.questionOnScreen, question, "the card stays for its tick")
        XCTAssertTrue(state.questionAnswer.isYesOnce)
        // The task is under way: words do not change the answer any more.
        state.soundsLikeYes(false)
        XCTAssertTrue(state.questionAnswer.isYes)
        try await Task.sleep(for: .seconds(QuestionAnswer.tickSeconds + QuestionAnswer.leaveSeconds + 0.4))
        XCTAssertNil(state.questionOnScreen)
        XCTAssertEqual(state.questionAnswer, .none)
    }

    @MainActor
    func testTheNextQuestionTakesThePlaceOfTheTick() async throws {
        let state = AppState.shared
        defer { state.pendingConfirmation = nil }
        _ = ask("Send to Anna")
        state.showYes(always: false)
        state.pendingConfirmation = nil
        let next = ask("Send to Ben")
        XCTAssertEqual(state.questionOnScreen, next)
        XCTAssertEqual(state.questionAnswer, .none)
        try await Task.sleep(for: .seconds(QuestionAnswer.tickSeconds + QuestionAnswer.leaveSeconds + 0.3))
        XCTAssertEqual(state.questionOnScreen, next, "the first tick's end leaves it alone")
    }

    @MainActor
    func testTheAnswerIsGivenAtOnceAndShowsOnTheCard() async {
        let state = AppState.shared
        let risk = SafetyRisk(reason: "test", summary: "Delete a file", preview: "notes.txt", ignoresGlobalToggle: true)
        let before = SafetyGate.shared.yeses
        defer { XCTAssertEqual(SafetyGate.shared.yeses, before + 1, "the model hears of the yes, and of no other answer") }
        for approves in [false, true] {
            let asked = Task { await SafetyGate.shared.requestVerbalConfirmation(for: risk) }
            while state.pendingConfirmation == nil { await Task.yield() }
            SafetyGate.shared.answer(approved: approves)
            XCTAssertNil(state.pendingConfirmation)
            XCTAssertNotNil(state.questionOnScreen, "the card stays for its tick or cross")
            XCTAssertEqual(state.questionAnswer, approves ? .yes(always: false) : .no(isLeaving: false))
            let answer = await asked.value
            XCTAssertEqual(answer, approves)
        }
        // "Stop" is no answer to the question: its card just goes.
        let asked = Task { await SafetyGate.shared.requestVerbalConfirmation(for: risk) }
        while state.pendingConfirmation == nil { await Task.yield() }
        SafetyGate.shared.resolveConfirmation(approved: false)
        XCTAssertNil(state.questionOnScreen)
        let answer = await asked.value
        XCTAssertFalse(answer)
        state.phase = .sleeping
    }

    @MainActor
    func testUndoIsTickedOffOnlyWhenSomethingWasTakenBack() async throws {
        let state = AppState.shared
        defer { state.hideUndoChip() }
        for tookBack in [true, false] {
            state.showUndoChip(summary: "typed text")
            let result = await state.undoing {
                XCTAssertEqual(state.undoAnswer, .heard)
                XCTAssertTrue(state.canUndoLastTask, "the chip stays while it works")
                let second = await state.undoing { XCTFail("one undo at a time"); return .init(said: "", tookBack: true) }
                XCTAssertNil(second)
                return .init(said: "done", tookBack: tookBack)
            }
            XCTAssertEqual(result?.said, "done")
            XCTAssertEqual(state.undoAnswer.isYes, tookBack)
            XCTAssertEqual(state.canUndoLastTask, tookBack, "no tick, no chip")
        }
        state.showUndoChip(summary: "typed text")
        _ = await state.undoing { .init(said: "done", tookBack: true) }
        try await Task.sleep(for: .seconds(QuestionAnswer.tickSeconds + QuestionAnswer.leaveSeconds + 0.3))
        XCTAssertFalse(state.canUndoLastTask)
        XCTAssertEqual(state.undoAnswer, .none)
    }

    /// `BENSON_ANSWER_SNAPSHOT_DIR=<folder>` writes a picture of the card in each state.
    @MainActor
    func testPicturesOfTheCard() throws {
        guard let folder = ProcessInfo.processInfo.environment["BENSON_ANSWER_SNAPSHOT_DIR"] else { throw XCTSkip("only on request") }
        for isMessage in [true, false] {
            let question = PendingConfirmation(
                summary: isMessage ? "Send to Messages: Anna" : "Move notes.txt to the Trash", reason: "Deleting a file",
                commandPreview: isMessage ? "Hi Anna, I'm running ten minutes late." : "notes.txt", canAlwaysAllow: !isMessage, isMessage: isMessage
            )
            for (name, answer) in [("1-asked", QuestionAnswer.none), ("2-heard", .heard), ("3-yes", .yes(always: false)), ("4-always", .yes(always: true)), ("7-no", .no(isLeaving: false)), ("5-answered", .none), ("6-thinking", .none), ("8-hearing", .none)] {
                defer { LiveCaptionState.shared.clear(); VoiceMeterState.shared.update(0) }
                if name == "8-hearing" {
                    LiveCaptionState.shared.update(confirmed: isMessage ? "make it ten" : "what is in that file", uncertain: isMessage ? "minutes" : "before you")
                    for level: Float in [0.35, 0.12, 0.28] { VoiceMeterState.shared.update(level) }
                }
                let reply = name == "5-answered" ? "It goes to the Trash, so you can still get it back until you empty that." : name == "6-thinking" ? CardTalk.State(isThinking: true).words : nil
                let card = ConfirmCard(copy: ConfirmCopy(question), isReady: true, canSay: true, answer: answer, reply: reply, onDeny: {}, onAllow: {},
                                       onAlwaysAllow: isMessage ? nil : {})
                let renderer = ImageRenderer(content: card.padding(10).background(.white))
                renderer.scale = 2
                let image = try XCTUnwrap(renderer.cgImage)
                let data = try XCTUnwrap(NSBitmapImageRep(cgImage: image).representation(using: .png, properties: [:]))
                try data.write(to: URL(fileURLWithPath: folder).appendingPathComponent("\(isMessage ? "message" : "file")-\(name).png"))
            }
        }
    }
}
