import XCTest
@testable import JarvisCore

/// A request that gets stuck is sent once more, and the first answer that begins is the one that counts.
final class StuckRequestTests: XCTestCase {
    /// A server that is made up. Each request gets its own script.
    private struct Script: Sendable {
        var status = 200, statusAfter = 0.0
        /// Each piece with the seconds before it.
        var pieces: [(after: Double, text: String)] = []
        var fails = false, neverEnds = false
    }

    private final class Log: @unchecked Sendable {
        private let lock = NSLock()
        private var _asked: [Bool] = [], _begun: [Bool] = [], _cancelled = 0
        var asked: [Bool] { lock.withLock { _asked } }
        var begun: [Bool] { lock.withLock { _begun } }
        var cancelled: Int { lock.withLock { _cancelled } }
        func ask(_ second: Bool) { lock.withLock { _asked.append(second) } }
        func begin(_ second: Bool) { lock.withLock { _begun.append(second) } }
        func cancel() { lock.withLock { _cancelled += 1 } }
    }

    private static func ask(_ first: Script, _ second: Script = Script(), after limit: Double = 0.1, log: Log) async throws -> (Int, String) {
        let answer = try await StuckRequest.ask(after: limit, open: { isSecond in
            log.ask(isSecond)
            let script = isSecond ? second : first
            do { try await Task.sleep(for: .seconds(script.statusAfter)) } catch { log.cancel(); throw error }
            if script.fails, script.pieces.isEmpty { throw URLError(.networkConnectionLost) }
            let (stream, to) = AsyncThrowingStream<Data, Error>.makeStream()
            let work = Task {
                for piece in script.pieces {
                    try? await Task.sleep(for: .seconds(piece.after))
                    to.yield(Data(piece.text.utf8))
                }
                if script.fails { to.finish(throwing: URLError(.networkConnectionLost)) } else if !script.neverEnds { to.finish() }
            }
            to.onTermination = { if case .cancelled = $0 { log.cancel() }; work.cancel() }
            return (script.status, stream)
        }, onBegun: { _, isSecond in log.begin(isSecond) })
        var all = ""
        for try await piece in answer.stream { all += String(decoding: piece, as: UTF8.self) }
        return (answer.statusCode, all)
    }

    func testAnAnswerInTimeIsAskedForOnce() async throws {
        let log = Log()
        let (status, text) = try await Self.ask(Script(pieces: [(0, "data: a\n"), (0.2, "data: b\n")]), log: log)
        XCTAssertEqual(status, 200)
        XCTAssertEqual(text, "data: a\ndata: b\n", "a pause in the middle is no reason to ask again")
        XCTAssertEqual(log.asked, [false])
        XCTAssertEqual(log.begun, [false])
    }

    func testAStuckRequestIsAskedAgainAndTheFirstIsDropped() async throws {
        for stuck in [Script(statusAfter: 30), Script(neverEnds: true), Script(pieces: [(0, ": PROCESSING\n\n"), (0.05, ": PROCESSING\n\n")], neverEnds: true)] {
            let log = Log(), began = Date()
            let (status, text) = try await Self.ask(stuck, Script(pieces: [(0.02, "data: b\n")]), log: log)
            XCTAssertEqual(status, 200)
            XCTAssertEqual(text, "data: b\n")
            XCTAssertEqual(log.asked, [false, true])
            XCTAssertEqual(log.begun, [true])
            XCTAssertLessThan(Date().timeIntervalSince(began), 5)
            try await Task.sleep(for: .milliseconds(50))
            XCTAssertEqual(log.cancelled, 1, "it costs nothing more")
        }
    }

    func testTheFirstCanStillWinAndNothingIsSaidTwice() async throws {
        let log = Log()
        let (_, text) = try await Self.ask(Script(pieces: [(0.2, "data: a\n"), (0.1, "data: a2\n")]), Script(pieces: [(0.4, "data: b\n")]), log: log)
        XCTAssertEqual(text, "data: a\ndata: a2\n")
        XCTAssertEqual(log.begun, [false])
    }

    func testARefusalIsPassedOnAndOneOfTheSecondIsNot() async throws {
        let log = Log()
        let refused = try await Self.ask(Script(status: 429, pieces: [(0, "too many")]), log: log)
        XCTAssertEqual(refused.0, 429)
        XCTAssertEqual(refused.1, "too many")
        let late = try await Self.ask(Script(statusAfter: 0.3, pieces: [(0, "data: a\n")]), Script(status: 500, pieces: [(0, "broken")]), log: Log())
        XCTAssertEqual(late.0, 200)
        XCTAssertEqual(late.1, "data: a\n")
        let mixed = try await Self.ask(Script(status: 500, statusAfter: 0.2, pieces: [(0, "broken")]), Script(pieces: [(0.3, "data: b\n")]), log: Log())
        XCTAssertEqual(mixed.0, 200)
        XCTAssertEqual(mixed.1, "data: b\n", "the words of an error are never taken for an answer")
    }

    func testWhenOneFailsTheOtherIsWaitedFor() async throws {
        let (_, text) = try await Self.ask(Script(statusAfter: 0.15, fails: true), Script(pieces: [(0.2, "data: b\n")]), log: Log())
        XCTAssertEqual(text, "data: b\n")
        do {
            _ = try await Self.ask(Script(fails: true), log: Log())
            XCTFail("nobody answers")
        } catch { XCTAssertEqual((error as? URLError)?.code, .networkConnectionLost) }
        do {
            _ = try await Self.ask(Script(statusAfter: 0.2, fails: true), Script(fails: true), log: Log())
            XCTFail("neither answers")
        } catch { XCTAssertTrue(error is URLError) }
    }

    func testStopEndsBoth() async throws {
        let log = Log()
        let work = Task.detached { @Sendable () async throws -> Int in
            try await StuckRequestTests.ask(Script(statusAfter: 30), Script(statusAfter: 30), after: 0.1, log: log).0
        }
        try await Task.sleep(for: .milliseconds(250))
        XCTAssertEqual(log.asked, [false, true])
        work.cancel()
        do { _ = try await work.value; XCTFail("it was stopped") } catch {}
        try await Task.sleep(for: .milliseconds(50))
        XCTAssertEqual(log.cancelled, 2)
    }

    func testAServerOnThisMacIsAskedOnce() throws {
        for (address, can) in [("http://localhost:11434/v1/chat/completions", false), ("http://127.0.0.1:1234/v1/chat/completions", false), ("https://models.example.org/v1/chat/completions", true)] {
            XCTAssertEqual(StuckRequest.canGetStuck(URLRequest(url: try XCTUnwrap(URL(string: address)))), can, address)
        }
    }

    func testHowLongIsTooLongDependsOnTheModel() {
        let waits = UsualWait()
        XCTAssertEqual(waits.limit(model: "new"), UsualWait.unknownSeconds)
        for _ in 0..<5 { waits.note(0.9, model: "quick"); waits.note(4, model: "slow"); waits.note(30, model: "slowest") }
        XCTAssertEqual(waits.limit(model: "quick"), UsualWait.leastSeconds)
        XCTAssertEqual(waits.limit(model: "slow"), 12)
        XCTAssertEqual(waits.limit(model: "slowest"), UsualWait.mostSeconds)
    }
}
