import Foundation

/// How a command ended, whenever that is.
final class CommandEnd: @unchecked Sendable {
    private let lock = NSLock()
    private var ended: ToolExecResult?
    private var waiting: [UUID: CheckedContinuation<ToolExecResult?, Never>] = [:]

    /// nil while it goes on.
    var result: ToolExecResult? { lock.withLock { ended } }

    func set(_ result: ToolExecResult) {
        let all = lock.withLock {
            guard ended == nil else { return [CheckedContinuation<ToolExecResult?, Never>]() }
            ended = result
            defer { waiting = [:] }
            return Array(waiting.values)
        }
        all.forEach { $0.resume(returning: result) }
    }

    /// The result, or nil when it has not ended after so many seconds or the waiting task was cancelled.
    func wait(seconds: Double) async -> ToolExecResult? {
        let id = UUID()
        return await withTaskCancellationHandler {
            await withCheckedContinuation { waiter in
                let known: ToolExecResult?? = lock.withLock {
                    if let ended { return .some(ended) }
                    if Task.isCancelled { return .some(nil) }
                    waiting[id] = waiter
                    return .none
                }
                if let known { return waiter.resume(returning: known) }
                DispatchQueue.global(qos: .userInitiated).asyncAfter(deadline: .now() + seconds) { self.giveUp(id) }
            }
        } onCancel: { giveUp(id) }
    }

    private func giveUp(_ id: UUID) { lock.withLock { waiting.removeValue(forKey: id) }?.resume(returning: nil) }
}

/// A command that goes on by itself.
struct RunningCommand: Sendable {
    let end: CommandEnd
    /// What it has written until now.
    let soFar: @Sendable () -> String
    /// Ends it and everything it has started.
    let stop: @Sendable () -> Void
    /// Whether an app is this command, or was started by it.
    var owns: @Sendable (pid_t) -> Bool = { _ in false }
}

/// Runs a command of the model and says what came of it, or that it goes on. The same as `CommandRun.cs`.
enum CommandRun {
    /// What a command has written is there soon after it has ended. When it goes on longer, a program that the command
    /// started holds its output, and that may stay open for hours.
    private static let restOfOutputSeconds = 0.5
    /// A program that is asked to stop has this long to do it.
    private static let stopSeconds = 0.5

    /// What is told of a command that worked and wrote nothing.
    static let nothing = "OK"

    /// The result once the command has ended. After `limitSeconds` it is what it has written so far, and `stillRunning`:
    /// nothing is stopped here because it takes long. `environment`: nil for Benson's own.
    static func run(_ executable: String, _ arguments: [String], environment: [String: String]?, limitSeconds: Double) async -> ToolExecResult {
        let process = Process(), out = Pipe(), err = Pipe()
        process.executableURL = URL(fileURLWithPath: executable)
        process.arguments = arguments
        if let environment { process.environment = environment }
        // Nobody answers questions there.
        process.standardInput = FileHandle.nullDevice
        (process.standardOutput, process.standardError) = (out, err)

        let output = CappedOutput(first: 4_000, last: 2_000), errors = CappedOutput(first: 700, last: 1_300)
        @Sendable func text() -> String {
            let said = output.text.trimmingCharacters(in: .whitespacesAndNewlines), wrong = errors.text.trimmingCharacters(in: .whitespacesAndNewlines)
            return [said, wrong.isEmpty ? "" : "stderr: \(wrong)"].filter { !$0.isEmpty }.joined(separator: "\n")
        }

        let read = DispatchGroup(), end = CommandEnd()
        process.terminationHandler = { ended in
            let code = ended.terminationStatus, isOk = code == 0 && ended.terminationReason == .exit
            DispatchQueue.global(qos: .userInitiated).async {
                _ = read.wait(timeout: .now() + restOfOutputSeconds)
                let written = text()
                end.set(ToolExecResult(ok: isOk, output: !written.isEmpty ? written : isOk ? nothing : "it ended with exit code \(code) and wrote nothing"))
            }
        }
        // All of it is read, also when nobody waits for it any more: a program whose output nobody takes stops.
        for (pipe, to) in [(out, output), (err, errors)] {
            read.enter()
            pipe.fileHandleForReading.readabilityHandler = { from in
                let bytes = from.availableData
                guard bytes.isEmpty else { return to.add(bytes) }
                from.readabilityHandler = nil
                // Keeps the pipe open until here.
                withExtendedLifetime(pipe) { read.leave() }
            }
        }
        do { try process.run() } catch {
            for pipe in [out, err] { pipe.fileHandleForReading.readabilityHandler = nil }
            read.leave()
            read.leave()
            return ToolExecResult(ok: false, output: error.localizedDescription)
        }

        // Everything that a command starts stays in its group, unless it was made to leave it.
        let leader = process.processIdentifier, isGroup = getpgid(leader) == leader
        let command = RunningCommand(
            end: end, soFar: text,
            stop: {
                guard process.isRunning else { return }
                func send(_ signal: Int32) { _ = isGroup ? killpg(leader, signal) : kill(leader, signal) }
                send(SIGTERM)
                DispatchQueue.global().asyncAfter(deadline: .now() + stopSeconds) { if process.isRunning { send(SIGKILL) } }
            },
            owns: { pid in pid == leader || isGroup && getpgid(pid) == leader }
        )
        if let result = await end.wait(seconds: limitSeconds) { return result }
        return ToolExecResult(ok: true, output: text(), stillRunning: command)
    }
}

/// The beginning and the end of what a command writes. A long output has its columns named at the beginning, and what went
/// wrong is mostly told at the end.
final class CappedOutput: @unchecked Sendable {
    /// So much of a line is given up for a cut between two lines, which leaves no half words or numbers.
    private static let mostGivenUp = 400
    private static let lineEnd: Unicode.Scalar = "\n", lineAgain: Unicode.Scalar = "\r"

    private let first: Int, last: Int
    private let lock = NSLock()
    private var begin: [Unicode.Scalar] = [], end: [Unicode.Scalar] = [], line: [Unicode.Scalar] = []
    /// A character of which only the first bytes have come.
    private var half = Data()
    private var left = 0, again = false

    init(first: Int, last: Int) { (self.first, self.last) = (first, last) }

    func add(_ bytes: Data) {
        lock.withLock {
            let all = half + bytes, whole = all.count - Self.unfinished(all)
            half = Data(all.suffix(all.count - whole))
            for c in String(decoding: all.prefix(whole), as: UTF8.self).unicodeScalars {
                // A line that is written over again, as progress is, counts only as it was last.
                if again, c != Self.lineEnd { line.removeAll(keepingCapacity: true) }
                again = c == Self.lineAgain
                if again { continue }
                line.append(c)
                if c == Self.lineEnd || line.count >= first { keep() }
            }
        }
    }

    /// How many bytes at the end are the beginning of a character.
    private static func unfinished(_ bytes: Data) -> Int {
        for (back, byte) in bytes.suffix(4).reversed().enumerated() where byte & 0xC0 != 0x80 {
            let needs = byte >= 0xF0 ? 4 : byte >= 0xE0 ? 3 : byte >= 0xC0 ? 2 : 1
            return needs > back + 1 ? back + 1 : 0
        }
        return 0
    }

    private func keep() {
        let fits = min(line.count, first - begin.count)
        begin += line.prefix(fits)
        end += line.dropFirst(fits)
        line.removeAll(keepingCapacity: true)
        guard end.count > 4 * last else { return }
        let cut = end.count - 2 * last
        left += cut
        end.removeFirst(cut)
    }

    var text: String {
        lock.withLock {
            func string(_ part: some Sequence<Unicode.Scalar>) -> String { String(String.UnicodeScalarView(part)) }
            let tail = end + line
            if left == 0, begin.count + tail.count <= first + last { return string(begin + tail) }
            var cut = max(0, tail.count - last)
            if let next = tail[cut...].firstIndex(of: Self.lineEnd), next - cut < Self.mostGivenUp { cut = next + 1 }
            let keep = begin.lastIndex(of: Self.lineEnd).flatMap { begin.count - $0 <= Self.mostGivenUp ? $0 + 1 : nil } ?? begin.count
            var head = begin.prefix(keep)
            while head.last == Self.lineEnd { head.removeLast() }
            return "\(string(head))\n\u{2026} \(left + cut + begin.count - keep) characters left out \u{2026}\n\(string(tail[cut...]))"
        }
    }
}
