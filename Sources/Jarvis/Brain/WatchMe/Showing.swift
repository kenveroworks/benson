import Foundation

/// Benson watches while the user shows it a task: takes what their hands do in the order they do it, and reads the screen in
/// the quiet moments between. Nothing is read while it is paused.
@MainActor
final class Showing {
    /// So long without anything, and the user has forgotten it.
    static let idleMs = 10 * 60_000

    private enum Coming {
        case move(HandMove), words(String), breakBegins, breakEnds
    }

    private let task: ShownTask
    private let changed: (Int) -> Void
    private let forgotten: () -> Void
    private var queue: [Coming] = []
    private var isOver = false
    private var sleeper: Task<Void, Never>?
    private var reader: Task<Void, Never>?

    /// - `changed`: the user has done or said something, and there are so many steps now.
    /// - `forgotten`: nothing has happened for long, or the notes are full: it should end.
    init(_ task: ShownTask, changed: @escaping (Int) -> Void, forgotten: @escaping () -> Void) {
        self.task = task
        self.changed = changed
        self.forgotten = forgotten
        reader = Task { await self.read() }
    }

    var isPaused = false {
        didSet { if isPaused != oldValue { come(isPaused ? .breakBegins : .breakEnds) } }
    }

    func take(_ move: HandMove) {
        if !isPaused { come(.move(move)) }
    }

    func say(_ words: String) {
        if !isPaused { come(.words(words)) }
    }

    /// Ends it. What has come so far is still noted.
    func end() async -> ShownTask {
        isOver = true
        sleeper?.cancel()
        await reader?.value
        return task
    }

    private func come(_ what: Coming) {
        guard !isOver else { return }
        queue.append(what)
        sleeper?.cancel()
    }

    /// Waits for the next thing. Nil when nothing came in that time, or nothing comes any more.
    private func next(within ms: Int) async -> Coming? {
        if queue.isEmpty, !isOver {
            // `come` and `end` run on this actor too, so nothing gets in between here and the wait.
            let wait = Task { _ = try? await Task.sleep(for: .milliseconds(ms)) }
            sleeper = wait
            await wait.value
            sleeper = nil
        }
        return queue.isEmpty ? nil : queue.removeFirst()
    }

    private func read() async {
        await task.begin()
        var isOut = false, isTold = false, count = 0
        while true {
            let look = isOut ? nil : task.nextLookIn
            let came = await next(within: look ?? Self.idleMs)
            switch came {
            case .move(let move)?: await task.take(move)
            case .words(let words)?: task.say(words)
            case .breakBegins?:
                await task.end()
                isOut = true
            case .breakEnds?:
                await task.begin()
                isOut = false
            case nil where isOver: break
            case nil where look != nil: await task.look()
            case nil where !isTold:
                isTold = true
                forgotten()
            case nil: break
            }
            if came == nil, isOver { break }
            if came != nil || task.count != count {
                count = task.count
                changed(count)
            }
            if task.isFull, !isTold {
                isTold = true
                forgotten()
            }
        }
        if !isOut { await task.end() }
    }
}
