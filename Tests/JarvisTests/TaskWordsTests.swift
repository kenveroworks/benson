import XCTest
@testable import JarvisCore

final class TaskWordsTests: XCTestCase {
    func testACommandAndWhatIsAddedToItAreTheUsers() {
        var words = TaskWords("ask Claude whether the tests are done")
        XCTAssertFalse(words.areNobodys)
        words.add("and then open Notes")
        XCTAssertEqual(words.theirs, ["ask Claude whether the tests are done", "and then open Notes"])
        XCTAssertEqual(words.all, words.theirs)
    }

    /// Nobody says those words when a watch or a plan begins, so they allow nothing, also not once the user speaks.
    func testWhatWasPlannedStaysNobodysAndWhatIsSaidMeanwhileIsTheUsers() {
        var words = TaskWords("send the report to Sam", plannedAt: Date())
        XCTAssertTrue(words.areNobodys)
        XCTAssertEqual(words.theirs, [])
        words.add("open Notes first")
        XCTAssertFalse(words.areNobodys)
        XCTAssertEqual(words.theirs, ["open Notes first"])
        XCTAssertFalse(words.theirs.contains(where: OutboundSendPolicy.commandAsksToSend), "the planned sending is still asked about")
        words.add("now send it")
        XCTAssertTrue(words.theirs.contains(where: OutboundSendPolicy.commandAsksToSend))
        XCTAssertEqual(words.all, ["send the report to Sam", "open Notes first", "now send it"], "the next round of a watch goes by all of it")
    }

    func testWhatWasSaidBeforeItBeganWasAboutSomethingElse() {
        let began = Date(), before = began.addingTimeInterval(-5), since = began.addingTimeInterval(5)
        let planned = TaskWords("send the report to Sam", plannedAt: began)
        XCTAssertFalse(planned.count(whatWasSaidAt: before))
        XCTAssertTrue(planned.count(whatWasSaidAt: since))
        XCTAssertTrue(TaskWords("close the other one").count(whatWasSaidAt: before), "it may belong to what was said right before")
    }

    func testBeforeTheFirstCommandNothingIsHeldBack() {
        XCTAssertFalse(TaskWords().areNobodys)
        XCTAssertEqual(TaskWords().theirs, [])
    }
}
