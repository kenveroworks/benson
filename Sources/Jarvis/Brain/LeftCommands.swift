import Foundation

/// How far a command had got when the waiting for it was over.
enum CommandState: Sendable, Equatable { case ended, showsWindow, goesOn }

/// The commands that had not ended when it was time to look again: an installation, a server, a program with a window. They
/// go on by themselves, and the model hears how each of them ended as soon as it has. The same as `LeftCommands.cs`.
@MainActor
final class LeftCommands {
    private static let most = 6, mostWritten = 300
    /// A command has this long before anything else is looked at. Nearly all of them have ended by then.
    static let aloneSeconds = 1.0
    /// So long the next look waits for a command. What takes longer goes on by itself.
    static let limitMs = 15_000

    private struct Left {
        let name: String, command: RunningCommand, task: UUID, hasWindow: Bool, since: Double
        var seconds: Int { Int(LeftCommands.now - since) }
    }

    private var left: [Left] = []
    private nonisolated static var now: Double { ProcessInfo.processInfo.systemUptime }

    /// `ranMs`: how long it had been running by then.
    func add(_ name: String, _ command: RunningCommand, task: UUID, hasWindow: Bool, ranMs: Int) {
        left.append(Left(name: name, command: command, task: task, hasWindow: hasWindow, since: Self.now - Double(ranMs) / 1000))
        if left.count > Self.most { left.removeFirst() }
    }

    /// One line for each that has ended. It is told once.
    func takeEnded() -> [String] {
        defer { left.removeAll { $0.command.end.result != nil } }
        return left.compactMap { one in
            one.command.end.result.map { BatchExecutionPolicy.resultLine(op: one.name, detail: "it has ended, after \(one.seconds) s: \($0.output)", failed: !$0.ok) }
        }
    }

    /// One line for each that goes on. A program whose window is open can be seen.
    func goingOn() -> [String] {
        left.filter { !$0.hasWindow && $0.command.end.result == nil }.map { "\($0.name): still running after \($0.seconds) s.\(Self.written($0.command))" }
    }

    /// The end of what it has written so far, for the model.
    static func written(_ command: RunningCommand) -> String {
        let all = command.soFar()
        return all.isEmpty ? " It has written nothing yet" : " Written so far: \(all.count <= mostWritten ? all : "\u{2026} " + all.suffix(mostWritten))"
    }

    func stop(of task: UUID) {
        let stopped = left.filter { $0.task == task }
        left.removeAll { $0.task == task }
        stopped.forEach { $0.command.stop() }
    }

    // MARK: - Steps

    /// Waits for the end of a command. When that does not come in time, the command goes on and the model is told so. It
    /// hears of the end with the first look after it.
    func follow(_ step: ActionStep, _ begun: ToolExecResult, watch: ScreenWatch, task: UUID, limitMs: Int = limitMs) async -> StepResult {
        guard let command = begun.stillRunning else { return StepResult(ok: begun.ok, detail: begun.output) }
        let began = Self.now, aloneMs = Int(Self.aloneSeconds * 1000)
        let state = await watch.awaitEnd(atMostMs: limitMs - aloneMs, owns: command.owns) { command.end.result != nil }
        if let result = command.end.result { return StepResult(ok: result.ok, detail: result.output) }
        if Task.isCancelled {
            command.stop()
            return StepResult(ok: false, detail: "Command cancelled")
        }
        let ranMs = aloneMs + Int((Self.now - began) * 1000)
        add(Self.name(step), command, task: task, hasWindow: state == .showsWindow, ranMs: ranMs)
        if state == .showsWindow { return StepResult(ok: true, detail: "it goes on, and its window is open") }
        return StepResult(
            ok: true,
            detail: "it has not ended after \(ranMs / 1000) s and goes on by itself.\(Self.written(command))\nGo on with what does not need it, or wait for its end with `pause` and the seconds it may still take",
            isUnfinished: true
        )
    }

    /// A wait while a command of this task goes on is a wait for its end. nil when none does that will end by itself.
    func awaitOne(of task: UUID, seconds: Int, watch: ScreenWatch) async -> StepResult? {
        let ends = left.filter { $0.task == task && !$0.hasWindow }.map(\.command.end)
        guard !ends.isEmpty else { return nil }
        let hasEnded = { ends.contains { $0.result != nil } }
        return await watch.awaitEnd(atMostMs: seconds * 1000, hasEnded: hasEnded) == .ended
            ? StepResult(ok: true, detail: "the command has ended", awaitedCommand: true)
            : StepResult(ok: true, detail: "the command has not ended yet", isUnfinished: true, awaitedCommand: true)
    }

    static func name(_ step: ActionStep) -> String {
        let label = (step.label ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        return "\(step.op) \(String((label.isEmpty ? step.command ?? step.script ?? "" : label).split(whereSeparator: \.isWhitespace).joined(separator: " ").prefix(80)))"
    }
}
