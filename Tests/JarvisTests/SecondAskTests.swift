import XCTest
@testable import JarvisCore

/// Replies that are asked for once more before anything of them was used: too long, unreadable, stopped by mistake, or only
/// an explanation. The same examples as in `HowToTests.cs` and `LoopTests.cs`.
final class SecondAskTests: XCTestCase {
    private let tells = ModelPlanResponse(say: "Open the menu, then choose Wide.", actions: [], done: true, tells_how: true)
    private let nothing = ModelPlanResponse(actions: [], done: true)
    private let doesIt = ModelPlanResponse(actions: [ActionStep(op: "press", label: "Wide")], done: true)
    private let tooLong = LLMClientError.invalidResponse("Anthropic response truncated at max_tokens")
    private let unreadable = DecodingError.dataCorrupted(.init(codingPath: [], debugDescription: "no JSON"))

    func testAQuickReplyThatOnlyTellsHowIsThoughtAboutAndThenDone() {
        var ask = SecondAsk()
        XCTAssertTrue(ask.holdsHowTo(at: .lowest))
        XCTAssertNil(ask.plan(of: tells, effort: .lowest, taken: 0))
        XCTAssertFalse(ask.holdsHowTo(at: .medium))
        XCTAssertEqual(ask.plan(of: doesIt, effort: .medium, taken: 1)?.actions.count, 1)
        XCTAssertFalse(HowTo.note.contains("Wide"), "words can come from a page, and here they would sound like Benson")
        XCTAssertTrue(TaskStateLedger.trustedNotes.isSuperset(of: [HowTo.note, TurnReasoningPolicy.cutOffNote]))
    }

    func testWhoWantsToLearnItHearsTheFirstWordsOnce() {
        var ask = SecondAsk()
        XCTAssertNil(ask.plan(of: tells, effort: .low, taken: 0))
        XCTAssertEqual(ask.plan(of: nothing, effort: .medium, taken: 0)?.say, tells.say)
        XCTAssertNil(ask.plan(of: nothing, effort: .lowest, taken: 0)?.say, "a later empty reply is empty")
        XCTAssertEqual(ask.plan(of: tells, effort: .lowest, taken: 0)?.say, tells.say, "once in a task")
    }

    func testWhenTheSecondAnswerBreaksOffTheFirstIsStillGood() {
        var ask = SecondAsk()
        XCTAssertNil(ask.plan(of: tells, effort: .lowest, taken: 0))
        XCTAssertEqual(ask.brokeOff(URLError(.badURL), taken: 0), .useWhatWasTold)
        XCTAssertEqual(ask.plan(of: nil, effort: .medium, taken: 0)?.say, tells.say)
    }

    func testAReplyThatWasThoughtAboutAndAnAnswerAreHeardAtOnce() {
        var ask = SecondAsk()
        XCTAssertEqual(ask.plan(of: tells, effort: .medium, taken: 0)?.say, tells.say)
        let answer = ModelPlanResponse(say: "It is eleven inches.", actions: [], done: true)
        XCTAssertEqual(ask.plan(of: answer, effort: .lowest, taken: 0)?.say, answer.say)
        XCTAssertNotNil(ask.plan(of: tells, effort: .lowest, taken: 2), "its steps were done")
    }

    func testAnAnswerThatIsTooLongIsAskedForOnceMoreWithMoreRoom() {
        var ask = SecondAsk()
        XCTAssertFalse(ask.needsRoom)
        XCTAssertEqual(ask.brokeOff(tooLong, taken: 0), .again(note: TurnReasoningPolicy.cutOffNote))
        XCTAssertTrue(ask.needsRoom)
        XCTAssertEqual(ask.brokeOff(tooLong, taken: 0), .giveUp, "it will not get any shorter")
        var later = SecondAsk()
        _ = later.brokeOff(tooLong, taken: 0)
        _ = later.plan(of: doesIt, effort: .medium, taken: 1)
        XCTAssertEqual(later.brokeOff(tooLong, taken: 0), .again(note: TurnReasoningPolicy.cutOffNote), "there was a good one in between")
    }

    func testAReplyThatCannotBeUsedIsAskedForOnceMore() {
        var ask = SecondAsk()
        XCTAssertEqual(ask.brokeOff(unreadable, taken: 0), .again(note: nil))
        XCTAssertEqual(ask.brokeOff(unreadable, taken: 0), .giveUp)
        for (category, again) in [("reasoning_extraction", true), ("cyber", false), (nil, false)] {
            var ask = SecondAsk()
            XCTAssertEqual(ask.brokeOff(LLMClientError.refusal("no", category: category), taken: 0), again ? .again(note: nil) : .giveUp, category ?? "none")
        }
    }

    func testOnlyWordsThatTellHowAreKeptBackWhileTheyAreWritten() {
        for (reply, holds, heard) in [
            (#"{"tells_how": true, "say":"First this."}"#, true, ""),
            (#"{"tells_how":false,"say":"It is blue."}"#, true, "It is blue."),
            (#"{"actions":[{"tells_how":true}],"say":"It is blue."}"#, true, "It is blue."),
            (#"{"plan":"tells_how","say":"It is blue."}"#, true, "It is blue."),
            (#"{"tells_how":true,"say":"First this."}"#, false, "First this.")
        ] {
            var slow = StreamingSayScanner(holdsHowTo: holds), quick = StreamingSayScanner(holdsHowTo: holds)
            XCTAssertEqual(reply.map { slow.feed(String($0)) }.joined(), heard, reply)
            XCTAssertEqual(quick.feed(reply), heard, reply)
        }
    }
}
