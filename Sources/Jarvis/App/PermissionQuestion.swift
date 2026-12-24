import AppKit
import CoreGraphics

/// Asks for a permission that is turned on in System Settings. macOS shows its own question the first time, with a
/// button that opens the right list. Opening System Settings as well hid that question behind it, and people found
/// it after setup, as if Benson wanted one more permission. So System Settings opens only when macOS shows nothing.
enum PermissionQuestion {
    @MainActor
    static func ask(orOpen settings: URL?, _ request: () -> Void) {
        let before = questionsOnScreen()
        request()
        Task { @MainActor in
            let isShown = await appears(after: before, now: questionsOnScreen) { try? await Task.sleep(for: .milliseconds(100)) }
            if !isShown, let settings { NSWorkspace.shared.open(settings) }
        }
    }

    /// Looks for a new question for a moment: macOS needs a little time to put it up.
    @MainActor
    static func appears(after before: Set<Int>, now: () -> Set<Int>, looks: Int = 15, pause: () async -> Void) async -> Bool {
        for _ in 0..<looks {
            await pause()
            if !now().isSubset(of: before) { return true }
        }
        return false
    }

    /// The windows of the part of macOS that asks about Accessibility, Screen Recording and Input Monitoring.
    private static func questionsOnScreen() -> Set<Int> {
        let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly], kCGNullWindowID) as? [[String: Any]] ?? []
        return Set(windows.compactMap { window in
            window[kCGWindowOwnerName as String] as? String == "universalAccessAuthWarn" ? window[kCGWindowNumber as String] as? Int : nil
        })
    }
}
