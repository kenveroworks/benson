import AppKit
import ApplicationServices

/// How far something that was marked has moved since: scrolled, or its window dragged.
struct MarkedSpot: Equatable {
    /// Where it was when it was marked.
    let from: CGRect
    /// What its app says.
    private(set) var told = CGVector.zero
    /// How far it has come, with what the user has scrolled and the app has not told yet. A browser is a moment behind.
    private(set) var shift = CGVector.zero
    /// What the drawing itself has been moved by already.
    var settled = CGVector.zero
    /// It stays while the page around it scrolls: a header, a sidebar.
    private var isFixed = false
    private var movedAt: Double?
    private var scrollBegan: Double?
    private var scrolledAt: Double?
    /// Where it has been in the last moment. An app that is behind tells one of these places.
    private var trail: [Step] = []
    /// How far the page can go before it ends. Not known: nil.
    private var reachX: ClosedRange<CGFloat>?
    private var reachY: ClosedRange<CGFloat>?

    private struct Step: Equatable {
        let shift: CGVector
        let at: Double
    }

    /// An app has this long to follow the fingers.
    static let patience = 0.35

    init(from: CGRect) { self.from = from }

    var ahead: CGVector { CGVector(dx: shift.dx - told.dx, dy: shift.dy - told.dy) }
    var place: CGRect { from.offsetBy(dx: shift.dx, dy: shift.dy) }

    func isMoving(now: Double) -> Bool { [movedAt, scrolledAt].contains { $0.map { now - $0 < 0.4 } ?? false } }

    mutating func scrolled(by d: CGVector, now: Double) {
        if scrolledAt.map({ now - $0 > Self.patience }) ?? true {
            scrollBegan = now
            trail = []
        }
        scrolledAt = now
        guard !isFixed else { return }
        if trail.isEmpty { trail = [Step(shift: shift, at: now)] }
        shift = CGVector(dx: Self.step(from: shift.dx, by: d.dx, within: reachX), dy: Self.step(from: shift.dy, by: d.dy, within: reachY))
        trail.append(Step(shift: shift, at: now))
    }

    mutating func looked(at frame: CGRect, now: Double) {
        let new = Self.shift(from: from, to: frame)
        if abs(new.dx - told.dx) >= 0.5 || abs(new.dy - told.dy) >= 0.5 {
            told = new
            movedAt = now
            isFixed = false
        }
        // The last step before that moment is where it was when the moment began.
        if let first = trail.lastIndex(where: { now - $0.at > Self.patience }) { trail.removeFirst(first) }
        guard !wasJustThere else { return }
        // It did not come along: it is fixed, the page has ended, or something else moved it.
        if let began = scrollBegan, (movedAt ?? 0) < began, ahead != .zero { isFixed = true }
        shift = told
        trail = []
    }

    /// The app is only behind. Otherwise what it says is right.
    private var wasJustThere: Bool {
        guard let x = Self.range(trail.map(\.shift.dx)), let y = Self.range(trail.map(\.shift.dy)) else { return false }
        return x.contains(told.dx) && y.contains(told.dy)
    }

    private static func range(_ values: [CGFloat]) -> ClosedRange<CGFloat>? {
        guard let low = values.min(), let high = values.max() else { return nil }
        return (low - 1)...(high + 1)
    }

    /// How far the page can still be scrolled, while it is quiet. Past its end the fingers go on and the page does not.
    mutating func measured(page: CGRect?, in view: CGRect?) {
        (reachX, reachY) = (nil, nil)
        guard let page, let view, !page.isEmpty, !view.isEmpty else { return }
        let right = max(0, view.minX - page.minX), left = max(0, page.maxX - view.maxX)
        reachX = (told.dx - left)...(told.dx + right)
        // As high as what can be seen: something inside it is scrolled, and nothing is known about that.
        guard page.height > view.height + 1 else { return }
        reachY = (told.dy - max(0, page.maxY - view.maxY))...(told.dy + max(0, view.minY - page.minY))
    }

    private static func step(from old: CGFloat, by d: CGFloat, within reach: ClosedRange<CGFloat>?) -> CGFloat {
        guard let reach else { return old + d }
        return d > 0 ? max(old, min(old + d, reach.upperBound)) : min(old, max(old + d, reach.lowerBound))
    }

    /// At the edge of a page only the part in sight is told, so one side stands still there: the other one has moved.
    static func shift(from old: CGRect, to new: CGRect) -> CGVector {
        func further(_ a: CGFloat, _ b: CGFloat) -> CGFloat { abs(a) >= abs(b) ? a : b }
        return CGVector(dx: further(new.minX - old.minX, new.maxX - old.maxX), dy: further(new.minY - old.minY, new.maxY - old.maxY))
    }
}

/// Keeps marks (a circle, an arrow) on what they mark while the page is scrolled or the window moved. A picture that Benson
/// drew lies on the screen, not on a page: it stays.
@MainActor final class MarkFollower: ObservableObject {
    static let shared = MarkFollower()

    /// Where to show them until the drawings themselves are moved, once it is quiet.
    @Published private(set) var shifts: [UUID: CGVector] = [:]
    /// Scrolled out of what can be seen of the page. They come back with it.
    @Published private(set) var away: Set<UUID> = []

    private struct Target: @unchecked Sendable {
        let element: AXUIElement
        /// What scrolls it.
        let view: AXUIElement?
        let window: AXUIElement?
    }
    private struct Look: Sendable {
        var frame: CGRect?
        var view: CGRect?
        /// All of what scrolls in there. Only asked while it is quiet.
        var page: CGRect?
        var isQuiet = false
    }

    private var targets: [UUID: Target] = [:]
    private var spots: [UUID: MarkedSpot] = [:]
    private var views: [UUID: CGRect] = [:]
    private var misses: [UUID: Int] = [:]
    private var watch: Task<Void, Never>?
    private var nap: Task<Void, Never>?
    private var monitor: Any?
    private nonisolated static let isRunningTests = NSClassFromString("XCTestCase") != nil

    func follow(_ items: [HUDDrawing], in pid: pid_t?) {
        guard let pid, !Self.isRunningTests else { return }
        let points = items.filter { $0.isOnTarget && targets[$0.id] == nil }.map { ($0.id, Self.spot(of: $0.placed)) }
        guard !points.isEmpty else { return }
        Task { [weak self] in
            let found = await Task.detached(priority: .userInitiated) { Self.find(points, in: pid) }.value
            guard let self else { return }
            let present = Set(AppState.shared.drawings.map(\.id))
            for (id, target, frame) in found where present.contains(id) {
                self.targets[id] = target
                self.spots[id] = MarkedSpot(from: frame)
            }
            self.begin()
        }
    }

    /// The point that a mark is about: an arrow's tip, the middle of anything else.
    static func spot(of item: HUDDrawing) -> CGPoint {
        if item.kind == .arrow, let x = item.endX, let y = item.endY { return CGPoint(x: x, y: y) }
        let box = DrawingsOnScreen.bounds([item])
        return CGPoint(x: box.midX, y: box.midY)
    }

    private func begin() {
        guard watch == nil, !targets.isEmpty else { return }
        monitor = NSEvent.addGlobalMonitorForEvents(matching: .scrollWheel) { [weak self] event in
            // A wheel that counts lines says nothing about how far a page goes: then only the app tells.
            let d = event.hasPreciseScrollingDeltas ? CGVector(dx: event.scrollingDeltaX, dy: event.scrollingDeltaY) : .zero
            MainActor.assumeIsolated { self?.scrolled(by: d, at: CGEvent(source: nil)?.location) }
        }
        watch = Task { [weak self] in
            var isMoving = false
            while let self, !Task.isCancelled {
                self.forget()
                guard !self.targets.isEmpty else { break }
                let targets = self.targets, isQuiet = !isMoving
                let looks = await Task.detached(priority: .userInteractive) { targets.mapValues { Self.look($0, isQuiet: isQuiet) } }.value
                self.looked(looks)
                let now = ProcessInfo.processInfo.systemUptime
                isMoving = self.spots.values.contains { $0.isMoving(now: now) }
                if !isMoving { self.settle() }
                let pause: UInt64 = isMoving ? 12_000_000 : 250_000_000
                let nap = Task { _ = try? await Task.sleep(nanoseconds: pause) }
                self.nap = nap
                await nap.value
            }
            self?.end()
        }
    }

    private func end() {
        if let monitor { NSEvent.removeMonitor(monitor) }
        (monitor, watch, nap) = (nil, nil, nil)
        (targets, spots, views, misses) = ([:], [:], [:], [:])
        if !shifts.isEmpty { shifts = [:] }
        if !away.isEmpty { away = [] }
    }

    /// Marks that are gone are not followed.
    private func forget() {
        let present = Set(AppState.shared.drawings.map(\.id))
        for id in targets.keys where !present.contains(id) { drop(id) }
    }

    private func drop(_ id: UUID) {
        (targets[id], spots[id], views[id], misses[id]) = (nil, nil, nil, nil)
        if shifts[id] != nil { shifts[id] = nil }
        if away.contains(id) { away.remove(id) }
    }

    private func scrolled(by d: CGVector, at mouse: CGPoint?) {
        let now = ProcessInfo.processInfo.systemUptime
        for id in spots.keys where mouse.map({ views[id]?.contains($0) ?? false }) ?? false { spots[id]?.scrolled(by: d, now: now) }
        show()
        nap?.cancel()
    }

    private func looked(_ looks: [UUID: Look]) {
        let now = ProcessInfo.processInfo.systemUptime
        for (id, look) in looks where spots[id] != nil {
            views[id] = look.view
            guard let frame = look.frame, frame.width > 0, frame.height > 0 else {
                // It is no longer there. A long list takes away what is out of sight.
                misses[id, default: 0] += 1
                if misses[id] == 3 {
                    let hasMoved = spots[id]?.shift != .zero
                    drop(id)
                    if hasMoved { AppState.shared.removeDrawings([id]) }
                }
                continue
            }
            misses[id] = 0
            spots[id]?.looked(at: frame, now: now)
            // One that was scrolled meanwhile is measured the next time.
            if look.isQuiet, spots[id]?.isMoving(now: now) == false { spots[id]?.measured(page: look.page, in: look.view) }
        }
        show()
    }

    private func show() {
        var new: [UUID: CGVector] = [:], out: Set<UUID> = []
        for (id, spot) in spots {
            let d = CGVector(dx: spot.shift.dx - spot.settled.dx, dy: spot.shift.dy - spot.settled.dy)
            if d != .zero { new[id] = d }
            if spot.shift != .zero, let view = views[id], !view.contains(CGPoint(x: spot.place.midX, y: spot.place.midY)) { out.insert(id) }
        }
        if new != shifts { shifts = new }
        if out != away { away = out }
    }

    /// Quiet again: the drawings are where they are shown, for the model and for a click on them too.
    private func settle() {
        guard !shifts.isEmpty else { return }
        AppState.shared.shiftMarks(shifts)
        for id in shifts.keys { if let shift = spots[id]?.shift { spots[id]?.settled = shift } }
        shifts = [:]
    }

    // MARK: - Asking the app

    private nonisolated static func attribute(_ name: String, of element: AXUIElement) -> CFTypeRef? {
        var value: CFTypeRef?
        return AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success ? value : nil
    }

    private nonisolated static func find(_ points: [(UUID, CGPoint)], in pid: pid_t) -> [(UUID, Target, CGRect)] {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.2)
        return points.compactMap { id, point in
            guard let element = AccessibilityEngine.topmost(in: app, at: point) else { return nil }
            AXUIElementSetMessagingTimeout(element, 0.1)
            guard let frame = AccessibilityEngine.shared.frameAttr(element) else { return nil }
            var view: AXUIElement?, page: AXUIElement?, up: AXUIElement? = element
            for _ in 0..<60 {
                guard let here = up else { break }
                let role = attribute(kAXRoleAttribute, of: here) as? String
                if role == "AXScrollArea" { view = here; break }
                if role == "AXWebArea" { page = page ?? here }
                if role == "AXWindow" { break }
                up = AccessibilityEngine.asAXElement(attribute(kAXParentAttribute, of: here))
            }
            let window = AccessibilityEngine.asAXElement(attribute(kAXWindowAttribute, of: element))
            for part in [view, page, window].compactMap({ $0 }) { AXUIElementSetMessagingTimeout(part, 0.1) }
            return (id, Target(element: element, view: view ?? page, window: window), frame)
        }
    }

    private nonisolated static func look(_ target: Target, isQuiet: Bool) -> Look {
        let engine = AccessibilityEngine.shared
        let window = target.window.flatMap { engine.frameAttr($0) }, view = target.view.flatMap { engine.frameAttr($0) }
        let seen = window.map { window in view.map { $0.intersection(window) } ?? window } ?? view
        return Look(frame: engine.frameAttr(target.element), view: seen,
                    page: isQuiet ? target.view.flatMap { page(in: $0, seen: seen) } : nil, isQuiet: isQuiet)
    }

    /// What lies in a scroll area or on a web page, from its first part to its last. What is hidden far beside it doesn't count.
    private nonisolated static func page(in view: AXUIElement, seen: CGRect?) -> CGRect? {
        guard let seen, let parts = attribute(kAXChildrenAttribute, of: view) as? [AXUIElement] else { return nil }
        let some = parts.count > 16 ? Array(parts.prefix(8) + parts.suffix(8)) : parts
        let frames = some.compactMap { part -> CGRect? in
            guard attribute(kAXRoleAttribute, of: part) as? String != "AXScrollBar", let frame = AccessibilityEngine.shared.frameAttr(part) else { return nil }
            return frame.width > 1 && frame.height > 1 && frame.maxX > seen.minX && frame.minX < seen.maxX ? frame : nil
        }
        return frames.isEmpty ? nil : frames.reduce(CGRect.null) { $0.union($1) }
    }
}
