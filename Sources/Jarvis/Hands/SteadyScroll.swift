import AppKit
import CoreGraphics
import Foundation
import os

/// "Keep scrolling": the page moves on at one pace, as under a resting hand, until the user says something, uses the mouse
/// or the keyboard themselves, or the page ends.
struct SteadyScroll: Sendable {
    enum End: String, Sendable {
        case words = "kept scrolling until the user spoke"
        case hand = "kept scrolling until the user took over"
        case pageEnd = "kept scrolling to the end of the page"
        case otherApp = "kept scrolling until another app came to the front"
        case longEnough = "kept scrolling for ten minutes"
        case cancelled = "stopped scrolling"
    }

    /// Lines a second. A window shows about 30 lines, so this goes through one in seven seconds.
    static let usualLines = 4
    static let longestSeconds = 600.0
    /// Nothing on the screen moved for this long: the page ended. A feed takes a moment to load more.
    static let stillSeconds = 3.0
    private static let pixelsPerLine = 28.0

    /// Positive goes up, as in every scroll event.
    let pixelsPerSecond: Double

    init(lines: Int) {
        let pace = Double(min(20, max(1, abs(lines))))
        pixelsPerSecond = (lines > 0 ? 1 : -1) * pace * Self.pixelsPerLine
    }

    /// Whole pixels for the time that went by; the rest is kept for the next time.
    func pixels(after seconds: Double, rest: inout Double) -> Int32 {
        rest += pixelsPerSecond * min(seconds, 0.1)
        let whole = rest.rounded(.towardZero)
        rest -= whole
        return Int32(whole)
    }

    /// "Keep scrolling", with a direction or without: nothing in it is left for the model.
    static func asked(_ command: String, last: LiveScrollDirection?) -> LiveScrollDirection? {
        let words = VoiceHoldPolicy.words(command).filter { !["please", "just", "now", "okay", "ok", "and", "then", "for", "me", "on"].contains($0) }
        guard words.starts(with: ["keep", "scrolling"]) else { return nil }
        switch words.dropFirst(2).filter({ $0 != "back" }) {
        case ["down"]: return .down
        case ["up"]: return .up
        case []: return last ?? .down
        default: return nil
        }
    }

    /// `isHeld`: the user is saying something that may be for Benson, so the page rests. `ended`: why to stop, if so.
    @MainActor
    func run(
        startingAt point: CGPoint?, window: CGRect?, frontPID: pid_t,
        isHeld: @escaping @MainActor () -> Bool, ended: @escaping @MainActor () -> End?
    ) async -> End {
        let wheel = Wheel(self)
        if let point { await Self.put(pointerAt: point) }
        let hand = Hand(), own = SettleDetector.shared.movingByItself()
        let turning = Task.detached(priority: .userInitiated) { await wheel.turn() }
        defer { turning.cancel() }

        let began = ProcessInfo.processInfo.systemUptime
        var movedAt = began, lookedAt = began, placedAt = began, hasMoved = false
        var places = point == nil ? window.map { Self.otherPlaces(in: $0, pointer: InputInjector.shared.currentMouseLocation()) } ?? [] : []
        while true {
            try? await Task.sleep(nanoseconds: 80_000_000)
            if Task.isCancelled { return .cancelled }
            if let end = ended() { return end }
            if hand.isUsed(besides: wheel.count) { return .hand }
            if NSWorkspace.shared.frontmostApplication?.processIdentifier != frontPID { return .otherApp }
            let now = ProcessInfo.processInfo.systemUptime
            if now - began > Self.longestSeconds { return .longEnough }
            let held = isHeld()
            wheel.isHeld = held
            if held { movedAt = now; lookedAt = now; continue }
            guard now - lookedAt >= 0.5 else { continue }
            // Without a live picture there is no telling, so it goes on.
            let canSee = SettleDetector.shared.pixelsAvailable(at: nil)
            let moved = canSee ? await SettleDetector.shared.waitForChange(since: lookedAt, timeoutMs: 0, besides: own) : true
            if moved {
                movedAt = now
                hasMoved = true
            }
            lookedAt = now
            // The pointer rests on something that does not scroll, such as a tab.
            if !hasMoved, !places.isEmpty, now - placedAt > 0.9 {
                placedAt = now
                await Self.put(pointerAt: places.removeFirst())
            }
            if now - movedAt >= Self.stillSeconds { return .pageEnd }
        }
    }

    /// Where else to scroll in a window when nothing moves under the pointer: its middle, then the side away from the pointer.
    static func otherPlaces(in window: CGRect, pointer: CGPoint) -> [CGPoint] {
        [CGPoint(x: window.midX, y: window.midY), CGPoint(x: window.minX + window.width * (pointer.x < window.midX ? 0.75 : 0.25), y: window.midY)]
    }

    private static func put(pointerAt point: CGPoint) async {
        await Task.detached(priority: .high) { InputInjector.shared.glideMouse(to: point, durationMs: 60) }.value
    }

    /// Turns the wheel a few pixels at a time, off the main thread so that nothing there makes the page stutter.
    private final class Wheel: Sendable {
        private let scroll: SteadyScroll
        private let state = OSAllocatedUnfairLock(initialState: (held: false, count: UInt32(0)))

        init(_ scroll: SteadyScroll) { self.scroll = scroll }

        var isHeld: Bool {
            get { state.withLock { $0.held } }
            set { state.withLock { $0.held = newValue } }
        }
        /// How many scrolls were sent.
        var count: UInt32 { state.withLock { $0.count } }

        func turn() async {
            var rest = 0.0, last = ProcessInfo.processInfo.systemUptime
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 16_000_000)
                let now = ProcessInfo.processInfo.systemUptime
                defer { last = now }
                guard !Task.isCancelled, !isHeld else { continue }
                let pixels = scroll.pixels(after: now - last, rest: &rest)
                guard pixels != 0 else { continue }
                state.withLock { $0.count &+= 1 }
                InputInjector.shared.scrollSmooth(totalPixelsY: pixels, steps: 1)
            }
        }
    }

    /// macOS counts every click, key and scroll. What Benson did not send came from the user's hand.
    private struct Hand {
        private static let kinds: [CGEventType] = [.leftMouseDown, .rightMouseDown, .keyDown]
        private let before = Self.kinds.map(Self.count)
        private let scrolls = Self.count(.scrollWheel)

        private static func count(_ kind: CGEventType) -> UInt32 { CGEventSource.counterForEventType(.hidSystemState, eventType: kind) }

        @MainActor func isUsed(besides own: @autoclosure () -> UInt32) -> Bool {
            if Self.kinds.map(Self.count) != before { return true }
            // Counted before asking how many were Benson's, so one sent in between is not taken for the user's.
            let all = Self.count(.scrollWheel) &- scrolls, mine = own()
            return all > mine + 2
        }
    }
}
