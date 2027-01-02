import XCTest
@testable import JarvisCore

/// Commands that take long go on, and the model hears how they ended (`CommandRun`, `LeftCommands`). The same examples as in
/// `CommandTests.cs`.
@MainActor
final class CommandTests: XCTestCase {
    private typealias App = ScriptedApp

    /// A command whose end the test decides.
    private final class LongCommand: @unchecked Sendable {
        let end = CommandEnd()
        private(set) var isStopped = false
        func begin(_ written: String, app: pid_t? = nil) -> ToolExecResult {
            ToolExecResult(ok: true, output: written, stillRunning: RunningCommand(end: end, soFar: { written }, stop: { self.isStopped = true }, owns: { $0 == app }))
        }
        func ends(_ output: String, ok: Bool = true, afterMs: Int = 0) {
            DispatchQueue.main.asyncAfter(deadline: .now() + .milliseconds(afterMs)) { self.end.set(ToolExecResult(ok: ok, output: output)) }
        }
    }

    private static let build = ActionStep(op: "shell", command: "make book", label: "Build the book")
    private static let finished = LoopTests.Reply(pieces: [], done: true)
    private static func reply(_ steps: ActionStep..., done: Bool = false) -> LoopTests.Reply { LoopTests.Reply(pieces: [(0, steps)], done: done) }
    private static func press(_ name: String) -> ActionStep { ActionStep(op: "press", label: name) }

    // MARK: In a task

    func testWhatTakesLongIsNotStoppedAndItsEndIsTold() async {
        let book = LongCommand()
        let desk = LoopTests.Desk { n in
            switch n {
            case 1: return Self.reply(Self.build, Self.press("Save"), done: true)
            case 2:
                book.ends("book.pdf, 50 pages", afterMs: 700)
                return Self.reply(ActionStep(op: "pause", seconds: 20), done: true)
            default: return Self.finished
            }
        }
        desk.app.set(App.button("Save", 100, 100))
        desk.whenRun = { _ in book.begin("10 of 50 pages") }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, [], "it was meant for when the book is made")
        XCTAssertEqual(desk.asked.count, 3, desk.asked.description)
        XCTAssertTrue(desk.asked[1].contains("OK shell: it has not ended after 1 s and goes on by itself. Written so far: 10 of 50 pages"), desk.asked[1])
        XCTAssertTrue(desk.asked[1].contains("ERR press: not executed: the command before it has not ended yet"), desk.asked[1])
        XCTAssertNotNil(desk.asked[1].range(of: "shell Build the book: still running after [0-9]+ s\\. Written so far: 10 of 50 pages", options: .regularExpression), desk.asked[1])
        XCTAssertTrue(desk.asked[2].contains("OK pause: the command has ended"), desk.asked[2])
        XCTAssertNotNil(desk.asked[2].range(of: "OK shell Build the book: it has ended, after [0-9]+ s: book.pdf, 50 pages", options: .regularExpression), desk.asked[2])
        XCTAssertFalse(book.isStopped)
        XCTAssertTrue(desk.isFinished)
        XCTAssertEqual(desk.thoughtAbout, [2], "a wait for a command is no trouble")
    }

    func testWhatEndsInTimeIsWaitedForAndTheNextStepsGoOn() async {
        let book = LongCommand()
        let desk = LoopTests.Desk { $0 == 1 ? Self.reply(Self.build, Self.press("Save")) : Self.finished }
        desk.app.set(App.button("Save", 100, 100))
        desk.commandMs = 8_000
        desk.whenRun = { _ in
            book.ends("book.pdf, 50 pages", afterMs: 600)
            return book.begin("10 of 50 pages")
        }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Save"])
        XCTAssertTrue(desk.asked[1].contains("OK shell: book.pdf, 50 pages") && !desk.asked[1].contains("10 of 50"), desk.asked[1])
    }

    func testOnlyWhatACommandWroteIsReadBeforeTheEnd() async {
        for (written, looks) in [(CommandRun.nothing, 1), ("report.pdf: 3 pages", 2)] {
            let desk = LoopTests.Desk { $0 == 1 ? Self.reply(Self.build, done: true) : Self.finished }
            desk.whenRun = { _ in ToolExecResult(ok: true, output: written) }
            await desk.do()
            XCTAssertEqual(desk.asked.count, looks, written)
            XCTAssertTrue(desk.isFinished)
        }
    }

    func testAProgramWithAWindowIsNotWaitedForButAScriptThatShowsAnotherAppIs() async {
        for isItsOwn in [true, false] {
            let notes = LongCommand(), app = App()
            let watch = app.watch(), commands = LeftCommands()
            app.in(400) { app.app = 9; app.title = "Notes"; app.set(App.button("New note", 100, 100)) }
            let start = app.nowMs
            let result = await commands.follow(ActionStep(op: "shell", command: "notes today.txt"), notes.begin("", app: isItsOwn ? 9 : nil), watch: watch, task: UUID(), limitMs: 12_000)
            XCTAssertTrue(result.ok)
            XCTAssertEqual(result.isUnfinished, !isItsOwn, result.detail)
            XCTAssertEqual(commands.goingOn().isEmpty, isItsOwn)
            if isItsOwn { XCTAssertLessThan(app.nowMs - start, 3_000) } else { XCTAssertGreaterThan(app.nowMs - start, 10_900) }
            XCTAssertFalse(notes.isStopped)
        }
    }

    func testEachEndIsToldOnceAndAProgramWithAWindowOnlyWhenItEnds() async {
        let commands = LeftCommands(), book = LongCommand(), notes = LongCommand(), mine = UUID(), app = App()
        commands.add("shell Build the book", book.begin("10 of 50 pages").stillRunning!, task: mine, hasWindow: false, ranMs: 15_000)
        commands.add("shell Open the notes", notes.begin("").stillRunning!, task: mine, hasWindow: true, ranMs: 2_000)
        XCTAssertEqual(commands.goingOn(), ["shell Build the book: still running after 15 s. Written so far: 10 of 50 pages"])
        XCTAssertEqual(commands.takeEnded(), [])
        let ofMine = await commands.awaitOne(of: mine, seconds: 1, watch: app.watch()), ofAnother = await commands.awaitOne(of: UUID(), seconds: 1, watch: app.watch())
        XCTAssertEqual(ofMine?.isUnfinished, true)
        XCTAssertNil(ofAnother, "another task does not wait for it")
        book.end.set(ToolExecResult(ok: false, output: "page 11 is missing"))
        notes.end.set(ToolExecResult(ok: false, output: "it broke"))
        XCTAssertEqual(commands.takeEnded(), ["ERR shell Build the book: it has ended, after 15 s: page 11 is missing", "ERR shell Open the notes: it has ended, after 2 s: it broke"])
        XCTAssertEqual(commands.takeEnded(), [])
        XCTAssertEqual(commands.goingOn(), [])
    }

    func testStopEndsOnlyTheCommandsOfItsTask() {
        let commands = LeftCommands(), mine = LongCommand(), other = LongCommand(), task = UUID()
        commands.add("shell a", mine.begin("").stillRunning!, task: task, hasWindow: false, ranMs: 0)
        commands.add("shell b", other.begin("").stillRunning!, task: UUID(), hasWindow: false, ranMs: 0)
        commands.stop(of: task)
        XCTAssertTrue(mine.isStopped)
        XCTAssertFalse(other.isStopped)
        XCTAssertEqual(commands.goingOn().count, 1)
    }

    func testWhatGoesOnIsNeitherDoneNorFailed() {
        var ledger = TaskStateLedger(goal: "make the book")
        ledger.recordExecution(actions: [Self.press("Save"), Self.build], resultLines: ["OK press: pressed", "OK shell: it has not ended after 15 s and goes on by itself."], goingOn: 1, stateFingerprint: "", turn: 1)
        XCTAssertEqual(ledger.completedSteps.map(\.op), ["press"])
        XCTAssertTrue(ledger.failedAttempts.isEmpty)
    }

    // MARK: Real commands

    private func run(_ command: String, seconds: Double = 5) async -> ToolExecResult {
        await SystemToolsEngine.shared.runShell(command, timeoutSeconds: seconds, mayGoOn: true)
    }

    func testWhatCameOfIt() async {
        for (command, ok, output) in [
            ("echo one; echo two", true, "one\ntwo"), ("true", true, CommandRun.nothing), ("exit 3", false, "it ended with exit code 3 and wrote nothing"),
            ("echo said; echo wrong >&2; exit 1", false, "said\nstderr: wrong"), ("cat", true, CommandRun.nothing)
        ] {
            let result = await run(command)
            XCTAssertEqual(result.ok, ok, command)
            XCTAssertEqual(result.output, output, command)
            XCTAssertNil(result.stillRunning, command)
        }
    }

    func testAProgramLeftInTheBackgroundHoldsNothingUpAndLivesOn() async throws {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("benson-command-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: file) }
        let start = Date(), result = await run("(sleep 2; echo more; echo still here > '\(file.path)') & echo begun")
        XCTAssertEqual(result.output, "begun")
        XCTAssertLessThan(Date().timeIntervalSince(start), 1.8)
        try await Task.sleep(nanoseconds: 2_500_000_000)
        XCTAssertEqual(try? String(contentsOf: file, encoding: .utf8), "still here\n", "it was ended by its own output")
    }

    func testARealCommandThatTakesLongGoesOn() async throws {
        let result = await run("echo begun; sleep 1.5; echo ready", seconds: 0.5)
        XCTAssertEqual(result.output, "begun")
        let command = try XCTUnwrap(result.stillRunning), end = await command.end.wait(seconds: 5)
        XCTAssertEqual(end?.ok, true)
        XCTAssertEqual(end?.output, "begun\nready")
        XCTAssertEqual(command.soFar().trimmingCharacters(in: .newlines), "begun\nready")
    }

    func testStopEndsEverythingItStarted() async throws {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("benson-command-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: file) }
        let result = await run("(while true; do echo x >> '\(file.path)'; sleep 0.1; done); echo never", seconds: 0.5)
        let command = try XCTUnwrap(result.stillRunning)
        command.stop()
        let end = await command.end.wait(seconds: 5)
        XCTAssertEqual(end?.ok, false)
        func size() -> Int { (try? Data(contentsOf: file))?.count ?? 0 }
        try await Task.sleep(nanoseconds: 300_000_000)
        let then = size()
        XCTAssertGreaterThan(then, 0)
        try await Task.sleep(nanoseconds: 500_000_000)
        XCTAssertEqual(size(), then)
    }

    func testItKnowsWhatItHasStarted() async throws {
        let result = await run("sleep 20 & echo $!; wait", seconds: 0.5), command = try XCTUnwrap(result.stillRunning)
        defer { command.stop() }
        let child = try XCTUnwrap(pid_t(command.soFar().trimmingCharacters(in: .whitespacesAndNewlines)))
        XCTAssertTrue(command.owns(child))
        XCTAssertFalse(command.owns(getpid()))
        XCTAssertFalse(command.owns(1))
    }

    func testWhereNobodyFollowsItIsStoppedAtItsLimit() async {
        let start = Date(), result = await SystemToolsEngine.shared.runShell("sleep 20; echo never", timeoutSeconds: 0.5)
        XCTAssertFalse(result.ok)
        XCTAssertTrue(result.output.hasPrefix("Timed out"), result.output)
        XCTAssertLessThan(Date().timeIntervalSince(start), 3)
    }

    func testACommandOfAStoppedTaskIsStopped() async {
        let start = Date(), task = Task { await self.run("sleep 20; echo never") }
        try? await Task.sleep(nanoseconds: 300_000_000)
        task.cancel()
        let result = await task.value
        XCTAssertFalse(result.ok)
        XCTAssertEqual(result.output, "Command cancelled")
        XCTAssertLessThan(Date().timeIntervalSince(start), 3)
    }

    // MARK: What it writes

    private func output(_ text: String, first: Int = 200, last: Int = 100, piece: Int = 7) -> String {
        let output = CappedOutput(first: first, last: last)
        var left = Data(text.utf8)
        while !left.isEmpty { output.add(Data(left.prefix(piece))); left = Data(left.dropFirst(piece)) }
        return output.text
    }

    func testAShortOutputIsKeptButNotWhatWasWrittenOver() {
        for (written, kept) in [
            ("one\ntwo\n", "one\ntwo\n"), ("no line end", "no line end"), ("a\r\nb\r\n", "a\nb\n"), ("10%\r55%\r100%\nready", "100%\nready"), ("1 of 9\r2 of 9", "2 of 9"), ("", ""),
            ("Gr\u{00FC}\u{00DF}e \u{65E5}\u{672C}\u{8A9E} \u{1F44B}\n", "Gr\u{00FC}\u{00DF}e \u{65E5}\u{672C}\u{8A9E} \u{1F44B}\n")
        ] {
            for piece in [1, 2, 3, 7, 100] { XCTAssertEqual(output(written, piece: piece), kept) }
        }
    }

    func testALongOutputKeepsItsBeginningAndItsEndInWholeLines() {
        let lines = output((1...5_000).map { "row \($0) \u{00E9}\n" }.joined(), first: 4_000, last: 2_000, piece: 1_000).split(separator: "\n").map(String.init)
        XCTAssertEqual(lines.first, "row 1 \u{00E9}")
        XCTAssertEqual(lines.last, "row 5000 \u{00E9}")
        let rows = lines.filter { !$0.hasPrefix("\u{2026}") }, cuts = lines.filter { $0.hasPrefix("\u{2026}") }
        XCTAssertTrue(rows.allSatisfy { $0.range(of: "^row [0-9]+ \u{00E9}$", options: .regularExpression) != nil })
        XCTAssertEqual(cuts.count, 1)
        XCTAssertNotNil(cuts.first?.range(of: "^\u{2026} [0-9]+ characters left out \u{2026}$", options: .regularExpression))
        XCTAssertTrue((5_000...6_100).contains(lines.map { $0.count + 1 }.reduce(0, +)))
    }

    func testOneLongLineIsCutInItsMiddle() {
        let kept = output("begin" + String(repeating: "x", count: 100_000) + "end", piece: 8_192)
        XCTAssertTrue(kept.hasPrefix("beginxxx") && kept.hasSuffix("xxxend") && kept.contains("\u{2026} 99708 characters left out \u{2026}"), kept)
        XCTAssertLessThan(kept.count, 350)
    }
}
