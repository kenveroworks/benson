import AppKit
import ApplicationServices

/// "Open my terminal", with every window of it in the Dock: macOS then only puts the app's name in the menu bar, and the
/// user sees nothing happen. Benson brings the window that was used last back.
enum MinimizedWindows {
    enum Step: Equatable, Sendable { case bringBack, wait, nothing }

    /// `onScreen`: windows of the app the user can see. `minimized`: those in the Dock. `all`: every window it has, those on
    /// other desktops too, which macOS moves to by itself a moment after the app comes to the front.
    static func next(onScreen: Int, minimized: Int, all: Int, isLastLook: Bool) -> Step {
        guard onScreen == 0, minimized > 0 else { return .nothing }
        return all > minimized && !isLastLook ? .wait : .bringBack
    }

    /// Whether a window came back.
    static func bringBackOne(of pid: pid_t) async -> Bool {
        let looks = 8
        for look in 1...looks {
            let (step, window) = await Task.detached(priority: .userInitiated) { () -> (Step, Window?) in
                let minimized = inDock(pid)
                guard let first = minimized.first else { return (.nothing, nil) }
                let step = next(onScreen: count(pid, .optionOnScreenOnly), minimized: minimized.count, all: count(pid, .optionAll), isLastLook: look == looks)
                return (step, first)
            }.value
            switch step {
            case .nothing: return false
            case .wait: try? await Task.sleep(nanoseconds: 100_000_000)
            case .bringBack:
                guard let window else { return false }
                return await Task.detached(priority: .userInitiated) {
                    let isBack = AXUIElementSetAttributeValue(window.element, kAXMinimizedAttribute as CFString, kCFBooleanFalse) == .success
                    AXUIElementPerformAction(window.element, kAXRaiseAction as CFString)
                    return isBack
                }.value
            }
        }
        return false
    }

    static func showsOne(_ pid: pid_t) -> Bool { count(pid, .optionOnScreenOnly) > 0 }

    private struct Window: @unchecked Sendable { let element: AXUIElement }

    private static func inDock(_ pid: pid_t) -> [Window] {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.5)
        var value: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXWindowsAttribute as CFString, &value) == .success else { return [] }
        return (value as? [AXUIElement] ?? []).filter { window in
            var isMinimized: CFTypeRef?
            return AXUIElementCopyAttributeValue(window, kAXMinimizedAttribute as CFString, &isMinimized) == .success
                && (isMinimized as? NSNumber)?.boolValue == true
        }.map(Window.init)
    }

    /// Ordinary windows; the small ones are parts of the app that nobody would call its window.
    private static func count(_ pid: pid_t, _ which: CGWindowListOption) -> Int {
        let list = CGWindowListCopyWindowInfo([which, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] ?? []
        return list.count { window in
            guard window[kCGWindowOwnerPID as String] as? pid_t == pid, window[kCGWindowLayer as String] as? Int == 0,
                  let bounds = window[kCGWindowBounds as String] as? [String: Any] else { return false }
            return (bounds["Width"] as? Double ?? 0) > 120 && (bounds["Height"] as? Double ?? 0) > 90
        }
    }
}
