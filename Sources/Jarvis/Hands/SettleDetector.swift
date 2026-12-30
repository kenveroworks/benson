import AppKit
import ApplicationServices
import CoreGraphics
import Foundation
import os

// What moves on screen after a step, for `ScreenWatch`, which decides how long to wait.
//
// Two cheap local signals are combined:
// - accessibility notifications from the frontmost app (value, focus, layout, created and destroyed
//   elements, windows, menus, web page loads), through one AXObserver per app;
// - the frames of the live ScreenCaptureKit stream Benson already keeps (about 1280 px wide, 12 frames a
//   second while acting), compared by the rectangles the compositor reports as changed.
// Changes that are only the pointer moving, or that sit where the screen was already moving before the
// step (a playing video, a spinner), are left out.
//
// `SettleChangeClassifier` is pure and unit-tested; `SettleDetector` feeds it.

// MARK: - When the last input went out

/// Uptime of the last synthetic input Benson sent (a mouse or key event, or an accessibility press), so a
/// settle window starts when the app was actually acted on, not when the step began.
public enum InputClock {
    private static let last = OSAllocatedUnfairLock<Double>(initialState: 0)
    private static let chosen = OSAllocatedUnfairLock<Double>(initialState: 0)

    /// `movesOnly`: the input only moved the pointer or scrolled, which says nothing about which window is meant.
    public static func noteInput(at uptime: Double = ProcessInfo.processInfo.systemUptime, movesOnly: Bool = false) {
        last.withLock { $0 = max($0, uptime) }
        if !movesOnly { noteFrontChosen(at: uptime) }
    }

    public static var lastInputUptime: Double { last.withLock { $0 } }

    /// An app came to the front, or Benson acted in the one that is there.
    public static func noteFrontChosen(at uptime: Double = ProcessInfo.processInfo.systemUptime) {
        chosen.withLock { $0 = max($0, uptime) }
    }

    public static var frontChosenUptime: Double { chosen.withLock { $0 } }
}

// MARK: - Pure rules

/// What kind of change was seen on screen.
public enum SettleSignal {
    public enum Kind: String, Sendable, Equatable {
        /// An accessibility notification from the app, or another app coming to the front.
        case accessibility
        /// Pixels changed somewhere other than under the pointer or where the screen was already moving.
        case pixels
        /// Only the pointer moved (or changed shape) on screen.
        case pointer
        /// Only regions that were already moving before the step changed.
        case background
        /// The compositor confirmed a frame with no change.
        case idle
    }

}

/// Sorts the rectangles of one changed frame into pointer, background and real changes.
public enum SettleChangeClassifier {
    /// Tight pointer footprint (used only when cursor rendering is included in frames).
    /// When `SCStream` captures with `showsCursor = false`, `streamShowsCursor = false` disables
    /// pointer exclusion completely so small checkbox/toggle clicks right under the cursor are never swallowed.
    public static let pointerRadius: CGFloat = 26
    public static let pointerMaxSide: CGFloat = 44
    /// Margin around regions that were moving before the step.
    public static let backgroundMargin: CGFloat = 6

    /// Shaped like a text caret: a thin upright sliver. A changed digit or a progress bar can look the same, so the
    /// shape alone does not make it one (see `isCaret`).
    public static func isSliver(_ rect: CGRect) -> Bool {
        rect.width <= 6 && rect.height >= 6 && rect.height <= 48
    }

    /// A blinking text caret: a sliver in the text field that had the focus before the step, or where one was already
    /// blinking. It blinks twice a second, so it is never a step's effect.
    public static func isCaret(_ rect: CGRect, carets: [CGRect]) -> Bool {
        isSliver(rect) && carets.contains { $0.insetBy(dx: -3, dy: -3).contains(rect) }
    }

    /// How far back slivers are looked at: a caret changes about every half second.
    public static let caretWindowSeconds = 1.3

    /// The slivers that changed in the frames before a step.
    public static func slivers(_ frames: [[CGRect]]) -> [CGRect] {
        Array(Set(frames.flatMap { $0 }.filter(isSliver).map(SliverKey.init)).prefix(16)).map(\.rect)
    }

    private struct SliverKey: Hashable {
        let x: CGFloat, y: CGFloat, w: CGFloat, h: CGFloat
        init(_ r: CGRect) { (x, y, w, h) = (r.minX, r.minY, r.width, r.height) }
        var rect: CGRect { CGRect(x: x, y: y, width: w, height: h) }
    }

    /// Shortest distance from `p` to the segment `a`-`b`.
    static func distance(_ p: CGPoint, toSegment a: CGPoint, _ b: CGPoint) -> CGFloat {
        let dx = b.x - a.x, dy = b.y - a.y
        let len2 = dx * dx + dy * dy
        guard len2 > 0 else { return hypot(p.x - a.x, p.y - a.y) }
        let t = max(0, min(1, ((p.x - a.x) * dx + (p.y - a.y) * dy) / len2))
        return hypot(p.x - (a.x + t * dx), p.y - (a.y + t * dy))
    }

    /// True when `rect` is small and sits on the pointer's path (`path` is the pointer's positions in order).
    public static func isPointer(_ rect: CGRect, path: [CGPoint]) -> Bool {
        guard !path.isEmpty, rect.width <= pointerMaxSide, rect.height <= pointerMaxSide else { return false }
        let c = CGPoint(x: rect.midX, y: rect.midY)
        if path.count == 1 { return hypot(c.x - path[0].x, c.y - path[0].y) <= pointerRadius }
        for i in 0..<(path.count - 1) where distance(c, toSegment: path[i], path[i + 1]) <= pointerRadius {
            return true
        }
        return false
    }

    /// How close to where the pointer acted a change still counts when it is outside the app's windows (a
    /// popover or tooltip drawn just past the edge).
    public static let nearActionRadius: CGFloat = 120

    /// `rects` nil means the compositor did not say what changed: counts as a real change. `focus` is the
    /// acting app's windows: changes elsewhere on screen (another app's text streaming in, a clock) are
    /// background. nil or empty means the whole screen counts.
    /// Pass `streamShowsCursor: false` when `SCStream` excludes the cursor so small UI controls under the
    /// pointer (checkboxes, toggles, radios) count as real `.pixels` changes.
    /// `carets` are the places where a caret was before the step.
    public static func classify(
        rects: [CGRect]?,
        pointerPath: [CGPoint],
        background: [CGRect],
        focus: [CGRect]? = nil,
        streamShowsCursor: Bool = true,
        carets: [CGRect] = []
    ) -> SettleSignal.Kind {
        guard let rects else { return .pixels }
        let windows = (focus?.isEmpty ?? true) ? nil : focus
        var sawPointer = false
        var sawBackground = false
        for r in rects where r.width > 0 && r.height > 0 {
            if streamShowsCursor && isPointer(r, path: pointerPath) {
                sawPointer = true
            } else if isCaret(r, carets: carets) {
                sawBackground = true
            } else if background.contains(where: { $0.insetBy(dx: -backgroundMargin, dy: -backgroundMargin).contains(r) }) {
                sawBackground = true
            } else if let windows,
                      !windows.contains(where: { $0.insetBy(dx: -4, dy: -4).intersects(r) }),
                      !(pointerPath.last.map { p in hypot(r.midX - p.x, r.midY - p.y) <= nearActionRadius } ?? false) {
                sawBackground = true
            } else {
                return .pixels
            }
        }
        if sawPointer { return .pointer }
        if sawBackground { return .background }
        return .idle
    }

    /// Frames a region must change in, before a step, to count as already moving (a video or a spinner, not a
    /// list that updated once or twice).
    public static let movingMinFrames = 4

    /// So many changed frames since a step, a third of a second at the pace of the live stream, are more than one answer.
    static let keepsMovingFrames = 4

    /// Whether the screen has kept changing since a step, and still does. `times`: when it changed, in ms after the step.
    public static func keepsMoving(_ times: [Int], nowMs: Int) -> Bool {
        times.count >= keepsMovingFrames && nowMs - (times.last ?? 0) < 250 && zip(times, times.dropFirst()).suffix(keepsMovingFrames - 1).allSatisfy { $1 - $0 < 250 }
    }

    /// The same for the windows of the app in front. What moves beside them, such as a terminal at work, says nothing about
    /// the step, and nor does what moved in them before it. `frames`: `rects` is nil when the compositor did not say where.
    static func keepsMoving(_ frames: [(ms: Int, rects: [CGRect]?)], in windows: @autoclosure () -> [CGRect], movingBefore: [CGRect], nowMs: Int) -> Bool {
        guard frames.count >= keepsMovingFrames, case let windows = windows(), !windows.isEmpty, !movingBefore.contains(where: { touches($0, windows) }) else { return false }
        return keepsMoving(frames.filter { $0.rects?.contains { touches($0, windows) } ?? true }.map(\.ms), nowMs: nowMs)
    }

    /// A page goes on for a moment after the wheel, whoever turned it, and that is no movement of its own.
    static func stillGlides(secondsSinceWheel: Double) -> Bool { secondsSinceWheel < 1.2 }

    /// Whether what moves by itself takes up less than half of the windows, so that a page that scrolls shows beside it.
    static func leaveRoom(_ moving: [CGRect], in windows: [CGRect]) -> Bool {
        func area(_ rects: [CGRect]) -> CGFloat { rects.reduce(0) { $0 + $1.width * $1.height } }
        return area(windows.flatMap { window in moving.map { $0.intersection(window) }.filter { !$0.isNull } }) < area(windows) / 2
    }

    /// Two windows side by side share an edge, and that is no overlap.
    static func touches(_ rect: CGRect, _ windows: [CGRect]) -> Bool {
        windows.contains {
            let shared = $0.intersection(rect)
            return shared.width > 1 && shared.height > 1
        }
    }

    /// Merges the changed rectangles of frames before a step into the few regions that kept moving.
    public static func movingRegions(_ frames: [[CGRect]], pointerPath: [CGPoint], maxRegions: Int = 8,
                                     minFrames: Int = movingMinFrames) -> [CGRect] {
        var regions: [(rect: CGRect, frames: Int, lastFrame: Int)] = []
        for (f, rects) in frames.enumerated() {
            for r in rects where r.width > 0 && r.height > 0 && !isPointer(r, path: pointerPath) && !isSliver(r) {
                if let i = regions.firstIndex(where: { $0.rect.insetBy(dx: -24, dy: -24).intersects(r) }) {
                    regions[i].rect = regions[i].rect.union(r)
                    if regions[i].lastFrame != f {
                        regions[i].frames += 1
                        regions[i].lastFrame = f
                    }
                } else {
                    regions.append((r, 1, f))
                }
            }
        }
        let moving = regions.filter { $0.frames >= minFrames }.map(\.rect)
        if moving.count > maxRegions {
            // Too much movement to describe: treat the union as moving.
            return [moving.dropFirst().reduce(moving[0]) { $0.union($1) }]
        }
        return moving
    }
}

// MARK: - Accessibility notifications

/// Accessibility notifications from one app at a time, on a thread of its own.
final class AXChangeObserver: @unchecked Sendable {
    static let notifications: [String] = [
        kAXFocusedUIElementChangedNotification, kAXFocusedWindowChangedNotification, kAXMainWindowChangedNotification,
        kAXValueChangedNotification, kAXCreatedNotification, kAXUIElementDestroyedNotification,
        kAXWindowCreatedNotification, kAXWindowMiniaturizedNotification, kAXSelectedTextChangedNotification,
        kAXSelectedChildrenChangedNotification, kAXSelectedRowsChangedNotification, kAXTitleChangedNotification,
        kAXMenuOpenedNotification, kAXMenuClosedNotification, kAXLayoutChangedNotification, kAXRowCountChangedNotification,
        kAXSheetCreatedNotification, kAXDrawerCreatedNotification,
        "AXExpandedChanged", "AXLoadComplete", "AXLayoutComplete", "AXElementBusyChanged"
    ]

    private struct Entry {
        let observer: AXObserver
        let app: AXUIElement
        var registered: Int
        var lastUsed: Double
    }

    private let lock = NSLock()
    private var entries: [pid_t: Entry] = [:]
    private var runLoop: CFRunLoop?
    private let ready = DispatchSemaphore(value: 0)
    private var thread: Thread?
    let onNotification: @Sendable (pid_t, String) -> Void

    init(onNotification: @escaping @Sendable (pid_t, String) -> Void) {
        self.onNotification = onNotification
    }

    private func startThreadIfNeeded() -> CFRunLoop? {
        lock.lock()
        if let runLoop { lock.unlock(); return runLoop }
        if thread == nil {
            let t = Thread { [weak self] in
                guard let self else { return }
                let rl = CFRunLoopGetCurrent()
                self.lock.lock()
                self.runLoop = rl
                self.lock.unlock()
                self.ready.signal()
                // A timer far in the future keeps the run loop alive while no observer is attached.
                let keepAlive = CFRunLoopTimerCreateWithHandler(nil, CFAbsoluteTimeGetCurrent() + 1e9, 1e9, 0, 0) { _ in }
                CFRunLoopAddTimer(rl, keepAlive, .defaultMode)
                while true {
                    CFRunLoopRunInMode(.defaultMode, 1e9, false)
                }
            }
            t.name = "com.kenveroworks.benson.settle.ax"
            t.qualityOfService = .userInteractive
            thread = t
            lock.unlock()
            t.start()
        } else {
            lock.unlock()
        }
        _ = ready.wait(timeout: .now() + 0.5)
        lock.lock()
        defer { lock.unlock() }
        return runLoop
    }

    /// Whether notifications from `pid` are being received. Registers on first use (a few ms).
    @discardableResult
    func ensureObserving(pid: pid_t) -> Bool {
        guard pid > 0, pid != ProcessInfo.processInfo.processIdentifier, AXIsProcessTrusted() else { return false }
        let now = ProcessInfo.processInfo.systemUptime
        lock.lock()
        if var e = entries[pid] {
            e.lastUsed = now
            entries[pid] = e
            lock.unlock()
            return e.registered > 0
        }
        lock.unlock()
        guard let rl = startThreadIfNeeded() else { return false }

        var observer: AXObserver?
        let callback: AXObserverCallback = { _, _, name, refcon in
            guard let refcon else { return }
            let box = Unmanaged<PIDBox>.fromOpaque(refcon).takeUnretainedValue()
            box.owner?.onNotification(box.pid, name as String)
        }
        guard AXObserverCreate(pid, callback, &observer) == .success, let observer else { return false }
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.2)
        // Retained for good: a callback may still be running on the observer thread when an entry is dropped.
        // One small object per app observed.
        let box = PIDBox(pid: pid, owner: self)
        let refcon = Unmanaged.passRetained(box).toOpaque()
        var registered = 0
        for name in Self.notifications {
            let err = AXObserverAddNotification(observer, app, name as CFString, refcon)
            if err == .success || err == .notificationAlreadyRegistered { registered += 1 }
            // An app that does not answer would cost the messaging timeout for every name.
            if err == .cannotComplete { break }
        }
        CFRunLoopAddSource(rl, AXObserverGetRunLoopSource(observer), .defaultMode)
        CFRunLoopWakeUp(rl)
        lock.lock()
        entries[pid] = Entry(observer: observer, app: app, registered: registered, lastUsed: now)
        // Keep the four most recent apps.
        if entries.count > 4, let oldest = entries.min(by: { $0.value.lastUsed < $1.value.lastUsed })?.key {
            if let e = entries.removeValue(forKey: oldest) {
                CFRunLoopRemoveSource(rl, AXObserverGetRunLoopSource(e.observer), .defaultMode)
            }
        }
        lock.unlock()
        return registered > 0
    }

    /// Drops the observer for an app that quit.
    func forget(pid: pid_t) {
        lock.lock()
        let e = entries.removeValue(forKey: pid)
        let rl = runLoop
        lock.unlock()
        if let e, let rl {
            CFRunLoopRemoveSource(rl, AXObserverGetRunLoopSource(e.observer), .defaultMode)
        }
    }

    private final class PIDBox {
        let pid: pid_t
        weak var owner: AXChangeObserver?
        init(pid: pid_t, owner: AXChangeObserver) {
            self.pid = pid
            self.owner = owner
        }
    }
}

// MARK: - The detector

/// Watches accessibility notifications and screen frames, and answers "has the screen settled since this
/// step?" without polling.
public final class SettleDetector: @unchecked Sendable {
    public static let shared = SettleDetector()

    /// Where and when a step began.
    public struct Mark: Sendable {
        public let uptime: Double
        public let pid: pid_t
        public let pointer: CGPoint
        /// Where a pointer step sends the real pointer (nil for keys and accessibility presses).
        public let actionPoint: CGPoint?
        public let moving: [CGRect]
        /// Where a caret was when the step began.
        public let carets: [CGRect]
        public let pixelsAvailable: Bool
        public let accessibilityAvailable: Bool
        /// When the step finished. A step that sends no input of its own (opening a page or an app) is timed
        /// from here, also when the wait for it comes later.
        public var actedAt: Double?
    }

    private struct PixelRecord {
        let uptime: Double
        /// Changed rectangles in global points; nil when the compositor did not say.
        let rects: [CGRect]?
        let idle: Bool
    }

    private struct AXRecord {
        let uptime: Double
        let pid: pid_t
        let name: String
    }

    private let lock = NSLock()
    private var pixels: [PixelRecord] = []
    private var axEvents: [AXRecord] = []
    private var listenerID: UUID?
    private var waiters: [UUID: CheckedContinuation<Void, Never>] = [:]
    private var activations: [(uptime: Double, pid: pid_t)] = []
    private var activationObserver: NSObjectProtocol?
    private lazy var ax = AXChangeObserver { [weak self] pid, name in self?.recordAX(pid: pid, name: name) }

    /// Kept for about this long.
    private static let historySeconds: Double = 8
    /// Frames before a step that define the regions already moving.
    private static let movingWindowSeconds: Double = 0.7

    private init() {}

    static func now() -> Double { ProcessInfo.processInfo.systemUptime }

    /// Starts listening to the live screen stream and app switches. Cheap, safe to call repeatedly.
    public func start() {
        lock.lock()
        let needsListener = listenerID == nil
        let needsActivation = activationObserver == nil
        lock.unlock()
        if needsListener {
            let id = ScreenVisionEngine.shared.addFrameListener { [weak self] change in
                self?.recordFrame(change)
            }
            lock.lock()
            listenerID = id
            lock.unlock()
        }
        if needsActivation {
            let obs = NSWorkspace.shared.notificationCenter.addObserver(
                forName: NSWorkspace.didActivateApplicationNotification,
                object: nil,
                queue: nil
            ) { [weak self] note in
                let pid = (note.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication)?.processIdentifier ?? 0
                self?.recordActivation(pid: pid)
            }
            lock.lock()
            activationObserver = obs
            lock.unlock()
        }
    }

    private func trim(_ now: Double) {
        let cutoff = now - Self.historySeconds
        if let first = pixels.first, first.uptime < cutoff { pixels.removeAll { $0.uptime < cutoff } }
        if let first = axEvents.first, first.uptime < cutoff { axEvents.removeAll { $0.uptime < cutoff } }
        if let first = activations.first, first.uptime < cutoff { activations.removeAll { $0.uptime < cutoff } }
        if axEvents.count > 2000 { axEvents.removeFirst(axEvents.count - 2000) }
    }

    private func wakeWaiters() {
        lock.lock()
        let w = Array(waiters.values)
        waiters.removeAll()
        lock.unlock()
        for c in w { c.resume() }
    }

    private func recordFrame(_ change: LiveFrameChange) {
        let now = Self.now()
        lock.lock()
        pixels.append(PixelRecord(uptime: change.uptime, rects: change.changedRects, idle: change.isIdle))
        trim(now)
        lock.unlock()
        wakeWaiters()
    }

    private func recordAX(pid: pid_t, name: String) {
        let now = Self.now()
        lock.lock()
        axEvents.append(AXRecord(uptime: now, pid: pid, name: name))
        trim(now)
        lock.unlock()
        wakeWaiters()
    }

    private func recordActivation(pid: pid_t) {
        let now = Self.now()
        lock.lock()
        activations.append((now, pid))
        lock.unlock()
        wakeWaiters()
    }

    /// Whether the live stream is running for the display that holds `point`. (A still screen sends few
    /// frames, so a quiet stream is not a stopped one.)
    public func pixelsAvailable(at point: CGPoint?) -> Bool {
        let status = ScreenVisionEngine.shared.liveStreamStatus()
        guard status.running, !status.bounds.isEmpty else { return false }
        if let point, !status.bounds.contains(point) { return false }
        return true
    }

    /// Notes the start of a step: the frontmost app is observed from here on, and the regions moving right
    /// now are remembered so they do not count as the step's effect.
    /// `trackMoving: false` counts every change, also where the screen is moving right now (a page that is
    /// still painting).
    public func mark(actionPoint: CGPoint? = nil, trackMoving: Bool = true) -> Mark {
        start()
        let now = Self.now()
        let front = NSWorkspace.shared.frontmostApplication?.processIdentifier ?? 0
        let axOK = ax.ensureObserving(pid: front)
        let pointer = CGEvent(source: nil)?.location ?? .zero
        let pixelsOK = pixelsAvailable(at: actionPoint ?? pointer)
        var moving: [CGRect] = []
        lock.lock()
        let blinking = pixels.filter { !$0.idle && $0.uptime >= now - SettleChangeClassifier.caretWindowSeconds && $0.uptime <= now }
        lock.unlock()
        if trackMoving { moving = Self.moving(in: blinking, at: now, pointer: pointer) }
        let carets = SettleChangeClassifier.slivers(blinking.compactMap(\.rects))
            + (AccessibilityEngine.shared.focusedTextFrame(pid: front).map { [$0] } ?? [])
        return Mark(uptime: now, pid: front, pointer: pointer, actionPoint: actionPoint, moving: moving, carets: carets,
                    pixelsAvailable: pixelsOK, accessibilityAvailable: axOK, actedAt: nil)
    }

    private static func moving(in frames: [PixelRecord], at now: Double, pointer: CGPoint) -> [CGRect] {
        SettleChangeClassifier.movingRegions(frames.filter { !$0.idle && $0.uptime >= now - movingWindowSeconds && $0.uptime <= now }.compactMap(\.rects), pointerPath: [pointer])
    }

    /// What moves by itself right now in the app in front, such as a video beside a text, for `waitForChange`. Empty when that is
    /// most of its windows: then a page that scrolls could not be told from it.
    func movingByItself() -> [CGRect] {
        guard !SettleChangeClassifier.stillGlides(secondsSinceWheel: CGEventSource.secondsSinceLastEventType(.hidSystemState, eventType: .scrollWheel)) else { return [] }
        let now = Self.now(), pointer = CGEvent(source: nil)?.location ?? .zero
        let moving = Self.moving(in: lock.withLock { pixels }, at: now, pointer: pointer)
        guard !moving.isEmpty else { return [] }
        return SettleChangeClassifier.leaveRoom(moving, in: Self.windowFrames(of: [NSWorkspace.shared.frontmostApplication?.processIdentifier ?? 0])) ? moving : []
    }

    /// The windows of the app in front stood still when the step at `mark` began, so that no movement in them means that the
    /// step did nothing.
    func wasStill(before mark: Mark) -> Bool {
        guard !mark.moving.isEmpty else { return true }
        let windows = Self.frontWindows(since: mark)
        return !windows.isEmpty && !mark.moving.contains { SettleChangeClassifier.touches($0, windows) }
    }

    private static func frontWindows(since mark: Mark) -> [CGRect] { windowFrames(of: [NSWorkspace.shared.frontmostApplication?.processIdentifier ?? mark.pid]) }

    /// On-screen windows of `pids` (global points, top-left origin). Menus and popovers count: they are windows
    /// of the app too. The desktop is left out.
    public static func windowFrames(of pids: Set<pid_t>) -> [CGRect] {
        let pids = pids.filter { $0 > 0 }
        guard !pids.isEmpty,
              let info = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] else {
            return []
        }
        return info.compactMap { w in
            guard let pid = (w[kCGWindowOwnerPID as String] as? NSNumber)?.int32Value, pids.contains(pid),
                  let bounds = w[kCGWindowBounds as String] as? NSDictionary,
                  let r = CGRect(dictionaryRepresentation: bounds as CFDictionary),
                  r.width > 4, r.height > 4 else { return nil }
            return r
        }
    }

    /// When the step acted: its last input after the mark, else when it finished, else `fallback`.
    public static func actionUptime(for mark: Mark, fallback: Double) -> Double {
        let input = InputClock.lastInputUptime
        if input >= mark.uptime { return input }
        return max(mark.uptime, mark.actedAt ?? fallback)
    }

    /// Waits for the next frame or notification, or `timeoutMs`.
    public func nextEvent(timeoutMs: Int) async {
        guard timeoutMs > 0, !Task.isCancelled else { return }
        let id = UUID()
        await withTaskCancellationHandler {
            await withCheckedContinuation { (c: CheckedContinuation<Void, Never>) in
                lock.lock()
                waiters[id] = c
                lock.unlock()
                Task.detached(priority: .userInitiated) { [weak self] in
                    try? await Task.sleep(nanoseconds: UInt64(timeoutMs) * 1_000_000)
                    self?.resume(id)
                }
            }
        } onCancel: {
            self.resume(id)
        }
    }

    private func resume(_ id: UUID) {
        lock.lock()
        let c = waiters.removeValue(forKey: id)
        lock.unlock()
        c?.resume()
    }

    /// Waits until something relevant changes after `since` (a notification from the frontmost app, or
    /// pixels away from the pointer), or `timeoutMs`. For polling loops such as `wait_for`, so they look
    /// again as soon as the screen changes instead of on a fixed beat.
    @discardableResult
    public func waitForChange(since: Double, timeoutMs: Int, besides: [CGRect] = []) async -> Bool {
        let deadline = Self.now() + Double(timeoutMs) / 1000
        let pid = NSWorkspace.shared.frontmostApplication?.processIdentifier ?? 0
        ax.ensureObserving(pid: pid)
        let pointer = CGEvent(source: nil)?.location ?? .zero
        while !Task.isCancelled {
            let focus = Self.windowFrames(of: [pid])
            if changedSince(since, pid: pid, pointer: pointer, focus: focus, besides: besides) { return true }
            let left = Int(((deadline - Self.now()) * 1000).rounded())
            if left <= 0 { return false }
            await nextEvent(timeoutMs: left)
        }
        return false
    }

    /// `besides`: what moves by itself. It may tell of itself in accessibility events too, so those say nothing then.
    private func changedSince(_ since: Double, pid: pid_t, pointer: CGPoint, focus: [CGRect], besides: [CGRect] = []) -> Bool {
        lock.lock()
        defer { lock.unlock() }
        return besides.isEmpty && axEvents.contains { $0.uptime > since && $0.pid == pid }
            || activations.contains { $0.uptime > since }
            || pixels.contains { r in
                r.uptime > since && !r.idle
                    && SettleChangeClassifier.classify(rects: r.rects, pointerPath: [pointer], background: besides, focus: focus, streamShowsCursor: false) == .pixels
            }
    }

    /// When the screen last changed after `since`, leaving out `quiet`, what was moving before the step at `mark`, and
    /// what has kept moving since (a video). nil when it did not, or when the stream is not running.
    public func lastPixelChange(after mark: Mark, since: Double, quiet: [CGRect]) -> Double? {
        let focus = Self.frontWindows(since: mark)
        let frames = lock.withLock { pixels.filter { !$0.idle && $0.uptime > since } }
        let playing = SettleChangeClassifier.movingRegions(frames.compactMap(\.rects), pointerPath: [], minFrames: 6)
        return frames.last {
            SettleChangeClassifier.classify(
                rects: $0.rects, pointerPath: [], background: mark.moving + playing + quiet, focus: focus, streamShowsCursor: false, carets: mark.carets
            ) == .pixels
        }?.uptime
    }

    /// Whether the app in front has kept changing since the step at `mark` and was still before it. A browser turns a sign in
    /// the tab while it waits for a page. Where in the window it is cannot be told: macOS often reports large areas as changed.
    public func keepsMoving(after mark: Mark, since: Double) -> Bool {
        let frames = lock.withLock { pixels.filter { !$0.idle && $0.uptime > since && $0.rects?.isEmpty != true }.map { (ms: Int((($0.uptime - since) * 1000).rounded()), rects: $0.rects) } }
        return SettleChangeClassifier.keepsMoving(frames, in: Self.frontWindows(since: mark), movingBefore: mark.moving, nowMs: Int(((Self.now() - since) * 1000).rounded()))
    }

    /// What was opened is at rest when the screen has been still for so long, and is given so long for its first change.
    static let stillMs = 160, noChangeMs = 650

    /// How much longer, in seconds, what was opened at `opened` needs until it counts as at rest. `changed`: when the screen
    /// last changed since then. Where nothing says that it is there, its first change is waited for.
    static func restLeft(now: Double, opened: Double, changed: Double?, isThere: Bool) -> Double {
        let still = Double(stillMs) / 1000, noChange = Double(noChangeMs) / 1000
        return max(0, (changed.map { $0 + still } ?? opened + (isThere ? still : noChange)) - now)
    }

    /// Waits until what was opened at `opened` is at rest, `timeoutMs` at most. The time before this call counts too, so what
    /// has long been there is not waited for.
    func waitForRest(openedAt opened: Double, isThere: Bool, timeoutMs: Int) async {
        ScreenVisionEngine.shared.beginSettleBoost()
        defer { ScreenVisionEngine.shared.endSettleBoost() }
        let mark = mark(trackMoving: false), deadline = Self.now() + Double(timeoutMs) / 1000
        while !Task.isCancelled {
            let now = Self.now()
            // What has changed in one place all through the last second is a video or a spinner, and does not count.
            let changed = lastPixelChange(after: mark, since: max(opened, now - 1), quiet: [])
            let left = min(deadline - now, Self.restLeft(now: now, opened: opened, changed: changed, isThere: isThere))
            guard left > 0 else { return }
            await nextEvent(timeoutMs: max(1, Int((left * 1000).rounded(.up))))
        }
    }

    /// Whether the app in front came there after `since`, and has a window.
    func hasComeForward(since: Double) -> Bool {
        guard let front = NSWorkspace.shared.frontmostApplication?.processIdentifier else { return false }
        return lock.withLock { activations.contains { $0.uptime > since && $0.pid == front } } && !Self.windowFrames(of: [front]).isEmpty
    }

    /// Starts receiving notifications from `pid` (a few ms the first time).
    public func observe(pid: pid_t) {
        start()
        ax.ensureObserving(pid: pid)
    }

    /// Waits for a "page loaded" notification from `pid` after `since`, or `timeoutMs`. True when one came.
    public func waitForPageLoadNotice(since: Double, pid: pid_t, timeoutMs: Int) async -> Bool {
        let deadline = Self.now() + Double(timeoutMs) / 1000
        while !Task.isCancelled {
            if sawPageLoad(since: since, pid: pid) { return true }
            let left = Int(((deadline - Self.now()) * 1000).rounded())
            if left <= 0 { return false }
            await nextEvent(timeoutMs: left)
        }
        return false
    }

    /// Whether a web page in the frontmost app reported it finished loading after `since`.
    public func sawPageLoad(since: Double, pid: pid_t) -> Bool {
        lock.lock()
        defer { lock.unlock() }
        return axEvents.contains { $0.uptime > since && $0.pid == pid && $0.name == "AXLoadComplete" }
    }
}

/// One frame of the live stream, as the settle detector sees it.
public struct LiveFrameChange: Sendable {
    /// When the frame was shown (uptime seconds).
    public let uptime: Double
    /// Changed rectangles in global points (top-left origin); nil when the compositor did not say.
    public let changedRects: [CGRect]?
    /// The compositor confirmed nothing changed.
    public let isIdle: Bool

    public init(uptime: Double, changedRects: [CGRect]?, isIdle: Bool) {
        self.uptime = uptime
        self.changedRects = changedRects
        self.isIdle = isIdle
    }
}
