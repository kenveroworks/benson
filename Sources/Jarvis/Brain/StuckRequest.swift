import Foundation

/// How long an AI usually takes to begin its answer, for each model since Benson was started.
final class UsualWait: @unchecked Sendable {
    static let shared = UsualWait()
    static let leastSeconds = 5.0, mostSeconds = 20.0, unknownSeconds = 8.0
    private let lock = NSLock()
    private var waits: [String: [Double]] = [:]

    func note(_ seconds: Double, model: String) {
        lock.withLock { waits[model] = Array(((waits[model] ?? []) + [seconds]).suffix(15)) }
    }

    /// Nothing for this long is not slow any more, it is stuck. A model that thinks for long gets more time.
    func limit(model: String) -> Double {
        let known = lock.withLock { waits[model] ?? [] }.sorted()
        guard known.count >= 3 else { return Self.unknownSeconds }
        return min(max(Self.leastSeconds, known[known.count / 2] * 3), Self.mostSeconds)
    }
}

/// Sends a request once more when no answer has begun after a while, and goes on with the one that answers first. One of many
/// requests gets stuck at a server, and used to keep Benson thinking until it timed out.
final class StuckRequest: @unchecked Sendable {
    typealias Answer = (statusCode: Int, stream: AsyncThrowingStream<Data, Error>)

    private let lock = NSLock()
    private let open: @Sendable (_ isSecond: Bool) async throws -> Answer
    private let out: AsyncThrowingStream<Data, Error>
    private let passOn: AsyncThrowingStream<Data, Error>.Continuation
    private var status: CheckedContinuation<Answer, Error>?
    private var hasStatus = false, isOver = false
    /// The one whose answer has begun. Only what it says is passed on.
    private var chosen: Int?
    private var running: [Int: Task<Void, Never>] = [:]
    private var timer: Task<Void, Never>?
    private let began = ProcessInfo.processInfo.systemUptime
    private let onBegun: @Sendable (_ seconds: Double, _ isSecond: Bool) -> Void

    private init(open: @escaping @Sendable (Bool) async throws -> Answer, onBegun: @escaping @Sendable (Double, Bool) -> Void) {
        (self.open, self.onBegun) = (open, onBegun)
        (out, passOn) = AsyncThrowingStream<Data, Error>.makeStream(bufferingPolicy: .unbounded)
    }

    /// A server on this Mac is not stuck, it is loading the model, and would do the same work twice.
    static func canGetStuck(_ request: URLRequest) -> Bool { request.url.map(CustomOpenAIClient.isLocalEndpoint) != true }

    static func ask(
        after limit: Double,
        open: @escaping @Sendable (_ isSecond: Bool) async throws -> Answer,
        onBegun: @escaping @Sendable (_ seconds: Double, _ isSecond: Bool) -> Void = { _, _ in }
    ) async throws -> Answer {
        let both = StuckRequest(open: open, onBegun: onBegun)
        both.passOn.onTermination = { [weak both] _ in both?.end() }
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { both.start($0, limit: limit) }
        } onCancel: {
            both.fail(CancellationError())
        }
    }

    private func start(_ status: CheckedContinuation<Answer, Error>, limit: Double) {
        let isLate: Bool = lock.withLock {
            guard !isOver else { return true }
            self.status = status
            running[0] = Task { await self.run(0) }
            timer = Task { [weak self] in
                try? await Task.sleep(for: .seconds(limit))
                guard !Task.isCancelled else { return }
                self?.startSecond()
            }
            return false
        }
        if isLate { status.resume(throwing: CancellationError()) }
    }

    private func startSecond() {
        lock.withLock {
            guard !isOver, chosen == nil, running[0] != nil else { return }
            running[1] = Task { await self.run(1) }
        }
    }

    private func run(_ me: Int) async {
        do {
            let answer = try await open(me == 1)
            guard has(me, status: answer.statusCode) else { return }
            for try await piece in answer.stream { guard takes(piece, from: me) else { return } }
            leaves(me, nil)
        } catch {
            leaves(me, error)
        }
    }

    /// False when this one is no longer needed. What the first one refuses is the answer. A refusal of the second only means
    /// that the first has to do, and after a good status of either no other can be told.
    private func has(_ me: Int, status code: Int) -> Bool {
        let isRefused = !(200..<300).contains(code)
        if isRefused, lock.withLock({ hasStatus || (me == 1 && running[0] != nil) }) {
            leaves(me, URLError(.badServerResponse))
            return false
        }
        if isRefused { choose(me) }
        let waiting: CheckedContinuation<Answer, Error>? = lock.withLock {
            guard !isOver, chosen == nil || chosen == me else { return nil }
            hasStatus = true
            defer { status = nil }
            return status
        }
        waiting?.resume(returning: (code, out))
        return lock.withLock { !isOver && (chosen == nil || chosen == me) }
    }

    /// Servers send a comment (": …") now and then while nothing happens. That is no beginning.
    static func isBeginning(_ piece: Data) -> Bool {
        piece.split(whereSeparator: { $0 == 0x0A || $0 == 0x0D }).contains { $0.first != UInt8(ascii: ":") }
    }

    private func takes(_ piece: Data, from me: Int) -> Bool {
        if lock.withLock({ chosen == nil }), Self.isBeginning(piece), choose(me) { onBegun(ProcessInfo.processInfo.systemUptime - began, me == 1) }
        let (isMine, goesOn) = lock.withLock { (chosen == me, !isOver && (chosen == nil || chosen == me)) }
        if isMine { passOn.yield(piece) }
        return goesOn
    }

    @discardableResult
    private func choose(_ me: Int) -> Bool {
        let other: Task<Void, Never>?? = lock.withLock {
            guard chosen == nil, !isOver else { return nil }
            chosen = me
            timer?.cancel()
            return .some(running.removeValue(forKey: 1 - me))
        }
        guard let other else { return false }
        other?.cancel()
        return true
    }

    /// One has ended. The other may still answer.
    private func leaves(_ me: Int, _ error: Error?) {
        let isLast: Bool = lock.withLock {
            running[me] = nil
            return !isOver && (chosen == me || (chosen == nil && running.isEmpty))
        }
        guard isLast else { return }
        if let error { fail(error) } else { passOn.finish() }
    }

    private func fail(_ error: Error) {
        let waiting: CheckedContinuation<Answer, Error>? = lock.withLock {
            defer { status = nil }
            return status
        }
        end()
        waiting?.resume(throwing: error)
        passOn.finish(throwing: error)
    }

    private func end() {
        let left: [Task<Void, Never>] = lock.withLock {
            isOver = true
            defer { running = [:] }
            timer?.cancel()
            return Array(running.values)
        }
        left.forEach { $0.cancel() }
    }
}
