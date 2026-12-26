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

    // MARK: The card shows the answer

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
    func testANoClosesTheCardAtOnce() async {
        let state = AppState.shared
        let risk = SafetyRisk(reason: "test", summary: "Delete a file", preview: "notes.txt", ignoresGlobalToggle: true)
        let before = SafetyGate.shared.yeses
        defer { XCTAssertEqual(SafetyGate.shared.yeses, before + 1, "the model hears of the yes, and of no other answer") }
        for approves in [false, true] {
            let asked = Task { await SafetyGate.shared.requestVerbalConfirmation(for: risk) }
            while state.pendingConfirmation == nil { await Task.yield() }
            SafetyGate.shared.resolveConfirmation(approved: approves)
            XCTAssertNil(state.pendingConfirmation)
            XCTAssertEqual(state.questionOnScreen != nil, approves)
            let answer = await asked.value
            XCTAssertEqual(answer, approves)
        }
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
            for (name, answer) in [("1-asked", QuestionAnswer.none), ("2-heard", .heard), ("3-yes", .yes(always: false)), ("4-always", .yes(always: true)), ("5-answered", .none), ("6-thinking", .none)] {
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
