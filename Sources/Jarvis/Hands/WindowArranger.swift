import AppKit
import ApplicationServices
import CoreGraphics
import Foundation

/// Puts one window on a half, in a corner, across the screen or in full screen, and reports what the window did.
///
/// macOS answers "done" to a request to move a full-screen window and then ignores it, and an app may refuse a size or
/// put its window back. So a full-screen window leaves full screen first, and the window's own frame decides whether it
/// worked.
public enum WindowArranger {

    public enum Layout: String, Sendable, Equatable, CaseIterable {
        case left, right, top, bottom, maximize
        case topLeft = "top_left", topRight = "top_right", bottomLeft = "bottom_left", bottomRight = "bottom_right"
        /// macOS's own, on a desktop by itself. `maximize` keeps the window on this one.
        case fullScreen = "full_screen"

        /// "left", "right half", "tile left", "top-left corner", "full": what a model or a saved skill may write. Half without
        /// a side is the left half.
        public init?(_ raw: String) {
            let words = Self.words(raw)
            let isLeft = words.contains("left"), isRight = !isLeft && words.contains("right")
            let isTop = !words.isDisjoint(with: ["top", "upper"]), isBottom = !isTop && !words.isDisjoint(with: ["bottom", "lower"])
            switch (isTop, isBottom) {
            case (true, _): self = isLeft ? .topLeft : isRight ? .topRight : .top
            case (_, true): self = isLeft ? .bottomLeft : isRight ? .bottomRight : .bottom
            default:
                if isLeft { self = .left } else if isRight { self = .right } else if words.contains("half") { self = .left }
                else if Self.isFullScreen(raw) { self = .fullScreen }
                else if !words.isDisjoint(with: ["max", "maximize", "maximise", "full", "fill", "zoom"]) { self = .maximize }
                else { return nil }
            }
        }

        private static func words(_ raw: String) -> Set<String> { Set(raw.lowercased().split { !$0.isLetter }.map(String.init)) }

        /// Nothing but a place, so it names no app or window: "right half" does, "Top stories" doesn't.
        public static func isOnlyAPlace(_ raw: String) -> Bool {
            Layout(raw) != nil && words(raw).isSubset(of: [
                "left", "right", "top", "upper", "bottom", "lower", "half", "side", "corner", "quarter", "tile", "snap", "move", "the", "of", "on", "in", "to", "screen",
                "window", "max", "maximize", "maximise", "full", "fill", "zoom", "fullscreen"
            ])
        }

        /// Whether the words say "full screen" and not only that something should fill it.
        static func isFullScreen(_ said: String) -> Bool {
            let words = said.lowercased().split { !$0.isLetter }
            return (words.contains("fullscreen") || zip(words, words.dropFirst()).contains { $0 == "full" && $1 == "screen" })
                && !words.contains { ["max", "maximize", "maximise", "fill", "zoom"].contains($0) }
        }

        /// The words that name this place. A model may well write a place that nobody has said yet.
        var ownWords: [String] { isWholeScreen ? [] : rawValue.split(separator: "_").map(String.init) }
        var isWholeScreen: Bool { self == .maximize || self == .fullScreen }

        /// How often each word was said.
        static func wordCounts(_ said: String) -> [String: Int] {
            said.lowercased().split { !$0.isLetter }.reduce(into: [:]) { $0[String($1), default: 0] += 1 }
        }

        static func isFull(_ word: String) -> Bool { ["max", "maximize", "maximise", "full", "fill", "zoom", "fullscreen"].contains(word) }

        var isRight: Bool { [.right, .topRight, .bottomRight].contains(self) }
        var isBottom: Bool { [.bottom, .bottomLeft, .bottomRight].contains(self) }
        var isCorner: Bool { [.topLeft, .topRight, .bottomLeft, .bottomRight].contains(self) }

        /// Where the window belongs in `area`, the screen without the menu bar and the Dock.
        public func frame(in area: CGRect) -> CGRect {
            let halfWidth = (area.width / 2).rounded(.down), halfHeight = (area.height / 2).rounded(.down)
            var frame = area
            if self == .left || self == .right || isCorner {
                frame.size.width = isRight ? area.width - halfWidth : halfWidth
                if isRight { frame.origin.x += halfWidth }
            }
            if self == .top || self == .bottom || isCorner {
                frame.size.height = isBottom ? area.height - halfHeight : halfHeight
                if isBottom { frame.origin.y += halfHeight }
            }
            return frame
        }

        var place: String {
            switch self {
            case .left, .right, .top, .bottom: return "on the \(rawValue) half"
            case .topLeft, .topRight, .bottomLeft, .bottomRight: return "in the \(rawValue.replacingOccurrences(of: "_", with: " ")) corner"
            case .maximize: return "across the screen"
            case .fullScreen: return "in full screen"
            }
        }
    }

    public struct WindowState: Equatable, Sendable {
        /// Top-left display coordinates, like the accessibility interface's own.
        public var frame: CGRect
        /// The window is in macOS full screen, or the screen in front still belongs to a full-screen app.
        public var isFullScreen: Bool
        /// The window is in the Dock.
        public var isMinimized: Bool
        /// It is this window itself that is in macOS full screen.
        public var hasOwnSpace: Bool
        /// It is in full screen beside another window (Split View), so it has only a part of the screen.
        public var isInSplitView: Bool

        public init(frame: CGRect, isFullScreen: Bool = false, isMinimized: Bool = false, hasOwnSpace: Bool = false, isInSplitView: Bool = false) {
            self.frame = frame
            self.isFullScreen = isFullScreen
            self.isMinimized = isMinimized
            self.hasOwnSpace = hasOwnSpace
            self.isInSplitView = isInSplitView
        }
    }

    public enum Outcome: Equatable, Sendable {
        case arranged(leftFullScreen: Bool)
        /// On its side, with a size of its own: wider than the half it was given, or a window that can't grow.
        case ownSize(CGRect)
        case noWindow
        case stillFullScreen
        case didNotMove(CGRect)
        /// It has no full screen, so it was made to fill the screen where it is.
        case onlyFills
        case interrupted

        public var worked: Bool {
            switch self {
            case .arranged, .ownSize, .onlyFills: return true
            case .noWindow, .stillFullScreen, .didNotMove, .interrupted: return false
            }
        }

        /// Said when a spoken "tile left" did not work; nothing is said when it did.
        public func reply(app: String) -> String {
            switch self {
            case .arranged, .ownSize, .interrupted: return ""
            case .noWindow: return "\(app) has no window to move."
            case .stillFullScreen: return "I couldn't get \(app) out of full screen."
            case .didNotMove: return "\(app) didn't let me move its window."
            case .onlyFills: return "\(app) can't go full screen, so its window fills the screen."
            }
        }

        /// The result line a model reads.
        public func detail(_ layout: Layout, app: String) -> String {
            switch self {
            case .arranged(let leftFullScreen):
                return "\(app) is \(layout.place) now (checked)" + (leftFullScreen ? ", out of full screen" : "")
            case .ownSize(let frame):
                return "\(app) is \(layout.place) now (checked), but keeps its own size: \(Int(frame.width))x\(Int(frame.height))"
            case .noWindow: return "\(app) has no window to arrange"
            case .stillFullScreen: return "\(app) did not leave full screen, so its window can't be moved"
            case .didNotMove(let frame):
                return "\(app)'s window did not move: it is still at \(Int(frame.minX)),\(Int(frame.minY)), \(Int(frame.width))x\(Int(frame.height))"
            case .onlyFills: return "\(app) did not go full screen, so its window is across the screen instead"
            case .interrupted: return "stopped before \(app) was arranged"
            }
        }
    }

    /// Benson is only the bar at the top of the screen, so there is nothing of its own to put on a side.
    public static func isBenson(_ target: String) -> Bool {
        ["benson", "benson.app", "jarvis"].contains(target.trimmingCharacters(in: .whitespacesAndNewlines).lowercased())
    }

    /// How far an edge may be off: terminals round to whole characters, and tiled windows may keep a margin.
    static let tolerance: CGFloat = 24
    /// Leaving full screen, or going into it, is an animation of about a second.
    static let leaveFullScreenSeconds = 4.0
    static let tries = 3

    static func fits(_ frame: CGRect, _ wanted: CGRect) -> Bool {
        abs(frame.minX - wanted.minX) <= tolerance && abs(frame.maxX - wanted.maxX) <= tolerance
            && abs(frame.minY - wanted.minY) <= tolerance && abs(frame.maxY - wanted.maxY) <= tolerance
    }

    /// On the side it was asked to be on, whatever its size.
    static func isInPlace(_ frame: CGRect, _ layout: Layout, area: CGRect) -> Bool {
        let wanted = layout.frame(in: area)
        let isAcross = layout.isRight
            ? abs(frame.maxX - area.maxX) <= tolerance || (abs(frame.minX - wanted.minX) <= tolerance && frame.maxX <= area.maxX + tolerance)
            : abs(frame.minX - area.minX) <= tolerance
        let isDown = layout.isBottom
            ? abs(frame.maxY - area.maxY) <= tolerance || (abs(frame.minY - wanted.minY) <= tolerance && frame.maxY <= area.maxY + tolerance)
            : abs(frame.minY - area.minY) <= tolerance
        return isAcross && isDown
    }

    @MainActor
    public static func run(_ layout: Layout, on window: WindowActing) async -> Outcome {
        guard var now = await window.state() else { return .noWindow }
        if now.isMinimized {
            // In the Dock it takes a new frame without showing it, so it comes out first.
            await window.bringBack()
            for _ in 0..<20 where now.isMinimized {
                await window.pause(seconds: 0.1)
                if window.isInterrupted() { return .interrupted }
                now = await window.state() ?? now
            }
        }
        // Beside another window it has only its part of the screen, so it comes out of there first.
        if layout == .fullScreen, !now.isInSplitView { return now.hasOwnSpace ? .arranged(leftFullScreen: false) : await goFullScreen(window) }
        let wasFullScreen = now.isFullScreen
        if wasFullScreen {
            guard await window.leaveFullScreen() else { return .stillFullScreen }
            var polls = 0
            while now.isFullScreen {
                guard Double(polls) * 0.1 < leaveFullScreenSeconds else { return .stillFullScreen }
                await window.pause(seconds: 0.1)
                polls += 1
                if window.isInterrupted() { return .interrupted }
                // Asked while macOS was still sliding to the window's Space, it is ignored: ask again.
                if polls % 15 == 0 { _ = await window.leaveFullScreen() }
                guard let next = await window.state() else { continue }
                now = next
            }
        }
        if layout == .fullScreen { return await goFullScreen(window) }

        // Only now: a full-screen Space has another visible area.
        let area = await window.visibleArea()
        let wanted = layout.frame(in: area)
        for attempt in 1...tries {
            if window.isInterrupted() { return .interrupted }
            if attempt == tries, !layout.isCorner { await window.tileWithSystem(layout) } else { await window.place(wanted) }
            guard let settled = await settle(layout, in: area, window: window) else { return .noWindow }
            now = settled
            if fits(now.frame, wanted) { return .arranged(leftFullScreen: wasFullScreen) }
            // One that went to the edge for its size was asked for the right size there as well.
            let isAtTheEdge = corner(of: now.frame.size, layout, in: area) != wanted.origin
            if isInPlace(now.frame, layout, area: area), attempt > 1 || isAtTheEdge { return .ownSize(now.frame) }
        }
        return .didNotMove(now.frame)
    }

    /// What macOS does with the green button. A window that has no full screen fills the screen where it is.
    @MainActor
    private static func goFullScreen(_ window: WindowActing) async -> Outcome {
        func isThere() async -> Bool { await window.state().map { $0.hasOwnSpace || $0.isInSplitView } ?? false }
        if await window.enterFullScreen() {
            for poll in 1...Int(leaveFullScreenSeconds / 0.1) {
                await window.pause(seconds: 0.1)
                if window.isInterrupted() { return .interrupted }
                if await isThere() { return .arranged(leftFullScreen: false) }
                // Asked while macOS was still sliding to the window's Space, it is ignored: ask again.
                if poll % 15 == 0 { _ = await window.enterFullScreen() }
            }
        }
        let filled = await run(.maximize, on: window)
        return filled.worked ? .onlyFills : filled
    }

    /// Where a window of this size begins. One that does not get smaller ends at the edge of its side, not beyond the screen.
    private static func corner(of size: CGSize, _ layout: Layout, in area: CGRect) -> CGPoint {
        let wanted = layout.frame(in: area)
        return CGPoint(
            x: layout.isRight && size.width > wanted.width + 1 ? max(area.minX, area.maxX - size.width) : wanted.minX,
            y: layout.isBottom && size.height > wanted.height + 1 ? max(area.minY, area.maxY - size.height) : wanted.minY
        )
    }

    /// Reads the frame until it fits, and once more a moment later: some apps put their window back. Meanwhile the place follows
    /// the size that the window takes.
    @MainActor
    private static func settle(_ layout: Layout, in area: CGRect, window: WindowActing) async -> WindowState? {
        let wanted = layout.frame(in: area)
        var asked = wanted.origin
        var last = await window.state()
        for _ in 0..<6 {
            if let state = last {
                let corner = corner(of: state.frame.size, layout, in: area)
                if abs(corner.x - asked.x) > 1 || abs(corner.y - asked.y) > 1 {
                    await window.place(CGRect(origin: corner, size: wanted.size))
                    asked = corner
                } else if fits(state.frame, wanted) {
                    await window.pause(seconds: 0.12)
                    guard let again = await window.state() else { return state }
                    if fits(again.frame, wanted) { return again }
                    last = again
                }
            }
            await window.pause(seconds: 0.05)
            last = await window.state() ?? last
        }
        return last
    }
}

/// The window being arranged, and what can be done to it.
@MainActor
public protocol WindowActing {
    func state() async -> WindowArranger.WindowState?
    /// Out of the Dock.
    func bringBack() async
    func leaveFullScreen() async -> Bool
    /// False when the window has no full screen.
    func enterFullScreen() async -> Bool
    func visibleArea() async -> CGRect
    func place(_ frame: CGRect) async
    /// macOS's own tiling, for a window that ignores a direct move.
    func tileWithSystem(_ layout: WindowArranger.Layout) async
    func isInterrupted() -> Bool
    func pause(seconds: Double) async
}

/// A real window, held on to while it leaves full screen and changes Space.
@MainActor
struct LiveWindow: WindowActing {
    private let app: Element
    private let window: Element
    private let pid: pid_t

    /// Accessibility elements are safe to use from any thread.
    private struct Element: @unchecked Sendable { let value: AXUIElement }

    /// The same, once the app has a window: one that was just opened may take a few seconds.
    static func waitFor(pid: pid_t, title: String? = nil, seconds: Double) async -> LiveWindow? {
        for _ in 0...Int(seconds / 0.1) {
            if let window = await find(pid: pid, title: title) { return window }
            if Task.isCancelled { return nil }
            try? await Task.sleep(nanoseconds: 100_000_000)
        }
        return nil
    }

    /// The window of `pid` with `title`, or the one it is using.
    static func find(pid: pid_t, title: String? = nil) async -> LiveWindow? {
        await Task.detached(priority: .userInitiated) { () -> (Element, Element)? in
            let app = AXUIElementCreateApplication(pid)
            AXUIElementSetMessagingTimeout(app, 0.5)
            func windows() -> [AXUIElement] {
                var ref: CFTypeRef?
                guard AXUIElementCopyAttributeValue(app, kAXWindowsAttribute as CFString, &ref) == .success else { return [] }
                return (ref as? [AXUIElement]) ?? []
            }
            if let title, !title.isEmpty,
               let named = windows().first(where: { text($0, kAXTitleAttribute).caseInsensitiveCompare(title) == .orderedSame }) {
                return (Element(value: app), Element(value: named))
            }
            for attribute in [kAXFocusedWindowAttribute, kAXMainWindowAttribute] {
                var ref: CFTypeRef?
                if AXUIElementCopyAttributeValue(app, attribute as CFString, &ref) == .success,
                   let ref, CFGetTypeID(ref) == AXUIElementGetTypeID() {
                    let element = ref as! AXUIElement
                    if text(element, kAXRoleAttribute) == kAXWindowRole { return (Element(value: app), Element(value: element)) }
                }
            }
            // With every window in the Dock, the app has no window in use, and theirs may not count as standard ones.
            let all = windows()
            return (all.first { text($0, kAXSubroleAttribute) == kAXStandardWindowSubrole } ?? all.first { isOn($0, kAXMinimizedAttribute) })
                .map { (Element(value: app), Element(value: $0)) }
        }.value.map { LiveWindow(app: $0.0, window: $0.1, pid: pid) }
    }

    func state() async -> WindowArranger.WindowState? {
        let window = self.window
        return await Task.detached(priority: .userInitiated) { () -> WindowArranger.WindowState? in
            AXUIElementSetMessagingTimeout(window.value, 0.4)
            guard let frame = Self.frame(window.value) else { return nil }
            let full = Self.isOn(window.value, "AXFullScreen")
            // Both windows of a Split View say that they are in full screen. Only their width tells.
            let isBesideAnother = full && Self.screenWidth(at: frame).map { frame.width < $0 - WindowArranger.tolerance } ?? false
            return .init(
                frame: frame, isFullScreen: full || SpaceProbe.isFullScreenSpaceInFront(), isMinimized: Self.isOn(window.value, kAXMinimizedAttribute),
                hasOwnSpace: full && !isBesideAnother, isInSplitView: isBesideAnother
            )
        }.value
    }

    private nonisolated static func screenWidth(at frame: CGRect) -> CGFloat? {
        var display = CGDirectDisplayID(), count: UInt32 = 0
        guard CGGetDisplaysWithPoint(CGPoint(x: frame.midX, y: frame.midY), 1, &display, &count) == .success, count > 0 else { return nil }
        return CGDisplayBounds(display).width
    }

    func bringBack() async {
        let window = self.window
        await Task.detached(priority: .userInitiated) {
            _ = AXUIElementSetAttributeValue(window.value, kAXMinimizedAttribute as CFString, kCFBooleanFalse)
            _ = AXUIElementPerformAction(window.value, kAXRaiseAction as CFString)
        }.value
    }

    func leaveFullScreen() async -> Bool {
        let window = self.window
        return await Task.detached(priority: .userInitiated) {
            // Another app's full-screen Space may be in front while this window is an ordinary one.
            if Self.isOn(window.value, "AXFullScreen") {
                return AXUIElementSetAttributeValue(window.value, "AXFullScreen" as CFString, kCFBooleanFalse) == .success
            }
            return AXUIElementPerformAction(window.value, kAXRaiseAction as CFString) == .success
        }.value
    }

    func enterFullScreen() async -> Bool {
        let window = self.window
        return await Task.detached(priority: .userInitiated) {
            var canBeSet: DarwinBoolean = false
            guard AXUIElementIsAttributeSettable(window.value, "AXFullScreen" as CFString, &canBeSet) == .success, canBeSet.boolValue else { return false }
            return AXUIElementSetAttributeValue(window.value, "AXFullScreen" as CFString, kCFBooleanTrue) == .success
        }.value
    }

    func visibleArea() async -> CGRect {
        let window = self.window
        let frame = await Task.detached(priority: .userInitiated) { Self.frame(window.value) }.value
        let screens = NSScreen.screens
        let primaryHeight = screens.first?.frame.height ?? 900
        func topLeft(_ r: CGRect) -> CGRect { CGRect(x: r.minX, y: primaryHeight - r.maxY, width: r.width, height: r.height) }
        let center = frame.map { CGPoint(x: $0.midX, y: $0.midY) }
        let screen = center.flatMap { c in screens.first { topLeft($0.frame).contains(c) } } ?? NSScreen.main ?? screens.first
        return screen.map { topLeft($0.visibleFrame) } ?? CGRect(x: 0, y: 25, width: 1440, height: 875)
    }

    func place(_ frame: CGRect) async {
        let app = self.app, window = self.window
        await Task.detached(priority: .userInitiated) { Self.set(frame, window: window.value, app: app.value) }.value
    }

    nonisolated static func set(_ frame: CGRect, window: AXUIElement, app: AXUIElement) {
        var origin = frame.origin
        var size = frame.size
        guard let position = AXValueCreate(.cgPoint, &origin), let extent = AXValueCreate(.cgSize, &size) else { return }
        // While this is on, Chromium and Electron animate towards the new frame, or fight it.
        let enhanced = "AXEnhancedUserInterface" as CFString
        var ref: CFTypeRef?
        let wasEnhanced = AXUIElementCopyAttributeValue(app, enhanced, &ref) == .success && (ref as? Bool) == true
        if wasEnhanced { _ = AXUIElementSetAttributeValue(app, enhanced, kCFBooleanFalse) }
        _ = AXUIElementSetAttributeValue(window, kAXPositionAttribute as CFString, position)
        _ = AXUIElementSetAttributeValue(window, kAXSizeAttribute as CFString, extent)
        // Again: near the edge of the screen the size may have been cut to what fitted before the move.
        _ = AXUIElementSetAttributeValue(window, kAXPositionAttribute as CFString, position)
        _ = AXUIElementSetAttributeValue(window, kAXSizeAttribute as CFString, extent)
        if wasEnhanced { _ = AXUIElementSetAttributeValue(app, enhanced, kCFBooleanTrue) }
    }

    func tileWithSystem(_ layout: WindowArranger.Layout) async {
        // The shortcut goes to the app in front.
        guard NSWorkspace.shared.frontmostApplication?.processIdentifier == pid else { return }
        await Task.detached(priority: .userInitiated) { InputInjector.shared.pressTilingShortcut(layout) }.value
    }

    func isInterrupted() -> Bool { Task.isCancelled }

    func pause(seconds: Double) async {
        try? await Task.sleep(nanoseconds: UInt64(seconds * 1_000_000_000))
    }

    private nonisolated static func text(_ element: AXUIElement, _ attribute: String) -> String {
        var ref: CFTypeRef?
        return AXUIElementCopyAttributeValue(element, attribute as CFString, &ref) == .success ? (ref as? String ?? "") : ""
    }

    private nonisolated static func isOn(_ element: AXUIElement, _ attribute: String) -> Bool {
        var ref: CFTypeRef?
        return AXUIElementCopyAttributeValue(element, attribute as CFString, &ref) == .success && (ref as? Bool) == true
    }

    private nonisolated static func frame(_ window: AXUIElement) -> CGRect? {
        var positionRef: CFTypeRef?
        var sizeRef: CFTypeRef?
        guard AXUIElementCopyAttributeValue(window, kAXPositionAttribute as CFString, &positionRef) == .success,
              AXUIElementCopyAttributeValue(window, kAXSizeAttribute as CFString, &sizeRef) == .success,
              let positionRef, let sizeRef,
              CFGetTypeID(positionRef) == AXValueGetTypeID(), CFGetTypeID(sizeRef) == AXValueGetTypeID() else { return nil }
        var origin = CGPoint.zero
        var size = CGSize.zero
        guard AXValueGetValue(positionRef as! AXValue, .cgPoint, &origin), AXValueGetValue(sizeRef as! AXValue, .cgSize, &size) else { return nil }
        return CGRect(origin: origin, size: size)
    }
}
