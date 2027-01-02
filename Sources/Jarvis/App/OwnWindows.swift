import AppKit

/// Benson has no Dock icon, and macOS leaves such an app in front when its last window closes. Nothing has the keyboard
/// then, and the next command would find Benson itself in front, which no step may touch. So the app that was there before
/// gets the screen back.
@MainActor
enum OwnWindows {
    /// The panel under the menu bar icon.
    static weak var popover: NSPopover?
    private static var observers: [NSObjectProtocol] = []

    /// Once, when Benson starts.
    static func watch() {
        guard observers.isEmpty else { return }
        observers = [NSWindow.willCloseNotification, NSWindow.didMiniaturizeNotification].map { name in
            NotificationCenter.default.addObserver(forName: name, object: nil, queue: .main) { _ in
                // The window still counts as open while this is sent, and another one may open in its place.
                Task { @MainActor in giveScreenBack() }
            }
        }
    }

    /// Whether the user can be busy in something of Benson's that needs it in front. The bar, the cards and the mini apps
    /// work without that.
    static var isOneInUse: Bool {
        let app = NSApplication.shared
        return app.modalWindow != nil || popover?.isShown == true || StatusPillController.shared.isCommandBarVisible
            || RunLoop.main.currentMode == .eventTracking // a menu is open
            || app.windows.contains { $0.canBecomeMain && $0.isVisible && !$0.isMiniaturized && $0.isOnActiveSpace }
    }

    /// Whether something of Benson's own is under the pointer: its bar and cards, a mini app, one of its windows.
    /// - Parameter point: from the top left corner of the first screen, as events have it.
    static func isUnder(_ point: CGPoint) -> Bool {
        if StatusPillController.shared.overlapsGlobalPoint(point, padding: 0) { return true }
        guard let height = NSScreen.screens.first?.frame.height else { return false }
        let here = NSPoint(x: point.x, y: height - point.y)
        let number = NSWindow.windowNumber(at: here, belowWindowWithWindowNumber: 0)
        return NSApplication.shared.windows.contains { $0.windowNumber == number && !$0.ignoresMouseEvents }
    }

    /// "Close your settings": every window of Benson's own with a close button. The bar and the mini apps stay, and Benson
    /// goes on. Pressing and typing in these windows stays off limits for the model.
    static func close() -> (closed: Int, stillOpen: [String]) {
        var closed = 0
        if let popover, popover.isShown {
            popover.performClose(nil)
            closed += 1
        }
        let open = NSApplication.shared.windows.filter { $0.canBecomeMain && ($0.isVisible || $0.isMiniaturized) && $0.styleMask.contains(.closable) }
        for window in open { window.performClose(nil) }
        // One with a question or an editor in front of it does not close.
        let left = open.filter { $0.isVisible || $0.isMiniaturized }
        return (closed + open.count - left.count, left.map(\.title))
    }

    nonisolated static func told(closed: Int, stillOpen: [String]) -> (text: String, failed: Bool) {
        guard stillOpen.isEmpty else {
            return ("your own window \"\(stillOpen[0])\" is still open: something in front of it has to be finished first, and only the user can do that", true)
        }
        return closed == 0 ? ("you have no window of your own open", true) : ("closed your own window\(closed == 1 ? "" : "s")", false)
    }

    /// False when there is nothing to give back.
    @discardableResult
    static func giveScreenBack() -> Bool {
        let own = NSApplication.shared
        guard own.isActive, !isOneInUse, let app = PreviousApp.shared.lastInFront else { return false }
        // `deactivate()` leaves Benson in front.
        own.yieldActivation(to: app)
        return app.activate(options: [])
    }

    /// The same before a command looks at the screen: back once macOS has changed over, which took 22 ms when measured.
    static func settle() async {
        func isInFront() -> Bool { NSWorkspace.shared.frontmostApplication?.processIdentifier == getpid() }
        guard isInFront(), giveScreenBack() || !NSApplication.shared.isActive else { return }
        for _ in 0..<30 where isInFront() { try? await Task.sleep(nanoseconds: 10_000_000) }
    }
}
