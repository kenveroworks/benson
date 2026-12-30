import AppKit

/// Takes a press of the left mouse button before any app gets it, where `take` says so, and follows it until the button is
/// let go. What `release` has no use for then goes on to the app as the click it was. Everything else passes by: the wheel,
/// other buttons.
/// It has a thread of its own: while Benson is busy, a press goes to the app at once and no click is ever lost.
final class PressCatcher: @unchecked Sendable {
    /// Points have their origin at the top left of the main display.
    struct Handler: Sendable {
        /// The button went down there. True when the press is ours.
        let take: @MainActor @Sendable (CGPoint) -> Bool
        let move: @MainActor @Sendable (CGPoint) -> Void
        /// True when nothing is left for the app.
        let release: @MainActor @Sendable (CGPoint) -> Bool
    }

    /// For so many seconds a press waits for the answer. Nobody notices that.
    private static let patience = 0.05

    private let handler: Handler
    private let lock = NSLock()
    private var port: CFMachPort?, loop: CFRunLoop?, isStopped = false
    /// The press that is ours. Only the thread of the tap uses it.
    private var pressed: CGEvent?

    init(_ handler: Handler) {
        self.handler = handler
        let thread = Thread { [self] in run() }
        thread.name = "com.jarvis.presses"
        thread.qualityOfService = .userInteractive
        thread.start()
    }

    func stop() {
        lock.withLock {
            isStopped = true
            if let port { CGEvent.tapEnable(tap: port, enable: false) }
            guard let loop else { return }
            // Said to the loop itself: it may not have begun yet.
            CFRunLoopPerformBlock(loop, CFRunLoopMode.commonModes.rawValue) { CFRunLoopStop(CFRunLoopGetCurrent()) }
            CFRunLoopWakeUp(loop)
        }
    }

    private func run() {
        let kinds: [CGEventType] = [.leftMouseDown, .leftMouseDragged, .leftMouseUp]
        guard let port = CGEvent.tapCreate(
            tap: .cgSessionEventTap, place: .tailAppendEventTap, options: .defaultTap,
            eventsOfInterest: kinds.reduce(0) { $0 | 1 << CGEventMask($1.rawValue) },
            callback: { _, type, event, catcher in
                guard let catcher else { return Unmanaged.passUnretained(event) }
                return Unmanaged<PressCatcher>.fromOpaque(catcher).takeUnretainedValue().goesOn(type, event) ? Unmanaged.passUnretained(event) : nil
            },
            userInfo: Unmanaged.passUnretained(self).toOpaque())
        else { return }
        let isWanted = lock.withLock {
            guard !isStopped else { return false }
            (self.port, loop) = (port, CFRunLoopGetCurrent())
            return true
        }
        if isWanted {
            CFRunLoopAddSource(CFRunLoopGetCurrent(), CFMachPortCreateRunLoopSource(nil, port, 0), .commonModes)
            CFRunLoopRun()
        }
        CFMachPortInvalidate(port)
    }

    private func goesOn(_ type: CGEventType, _ event: CGEvent) -> Bool {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            lock.withLock { if let port, !isStopped { CGEvent.tapEnable(tap: port, enable: true) } }
            // The button may have been let go meanwhile.
            if pressed != nil, !CGEventSource.buttonState(.combinedSessionState, button: .left) { letGo(at: CGEvent(source: nil)?.location ?? .zero, up: nil) }
            return true
        }
        // Benson's own clicks, and those that it passes on.
        guard event.getIntegerValueField(.eventSourceUserData) != InputInjector.syntheticEventTag else { return true }
        let p = event.location, handler = handler
        switch type {
        case .leftMouseDown:
            pressed = nil
            guard LateAnswer.of(within: Self.patience, { handler.take(p) }) == true else { return true }
            pressed = event.copy()
            return false
        case .leftMouseDragged where pressed != nil:
            DispatchQueue.main.async { MainActor.assumeIsolated { handler.move(p) } }
            return false
        case .leftMouseUp where pressed != nil:
            letGo(at: p, up: event.copy())
            return false
        default:
            return true
        }
    }

    private func letGo(at p: CGPoint, up: CGEvent?) {
        nonisolated(unsafe) let click = up == nil ? [] : [pressed, up]
        pressed = nil
        let handler = handler
        DispatchQueue.main.async {
            MainActor.assumeIsolated {
                guard !handler.release(p) else { return }
                for event in click { InputInjector.shared.passOn(event) }
            }
        }
    }
}

/// What the main thread answers, when it does so in time.
final class LateAnswer: @unchecked Sendable {
    private let condition = NSCondition()
    private var isTooLate = false, value: Bool?

    /// nil when it took too long. The question is not even asked then.
    static func of(within seconds: Double, _ question: @escaping @MainActor @Sendable () -> Bool) -> Bool? {
        let answer = LateAnswer()
        DispatchQueue.main.async { MainActor.assumeIsolated { answer.give(question) } }
        return answer.wait(until: Date().addingTimeInterval(seconds))
    }

    @MainActor private func give(_ question: @MainActor () -> Bool) {
        condition.lock()
        defer { condition.unlock() }
        guard !isTooLate else { return }
        value = question()
        condition.signal()
    }

    private func wait(until end: Date) -> Bool? {
        condition.lock()
        defer { condition.unlock() }
        while value == nil, condition.wait(until: end) {}
        isTooLate = value == nil
        return value
    }
}
