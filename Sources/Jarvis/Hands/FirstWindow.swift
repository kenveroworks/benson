import AppKit

/// An app that was just started has no window for a while, on a small Mac for many seconds. Opening something in it, or
/// opening it again, before that gives a second, empty window on top.
enum FirstWindow {
    /// How long to go on waiting. `sinceLaunched` counts from when macOS called the app started; some apps never show a window.
    static func isWorthWaiting(waited: TimeInterval, sinceLaunched: TimeInterval?, longest: TimeInterval, longestOnceLaunched: TimeInterval) -> Bool {
        waited < longest && (sinceLaunched ?? 0) < longestOnceLaunched
    }

    static func isStarting(_ app: NSRunningApplication) -> Bool {
        guard !MinimizedWindows.showsOne(app.processIdentifier) else { return false }
        return !app.isFinishedLaunching || (app.launchDate.map { Date().timeIntervalSince($0) < 20 } ?? false)
    }

    /// Whether the app shows a window by the end of the wait.
    @discardableResult
    static func wait(for app: NSRunningApplication, longest: TimeInterval = 15, longestOnceLaunched: TimeInterval = 4) async -> Bool {
        let began = ProcessInfo.processInfo.systemUptime
        var launchedAt: Double?
        while !app.isTerminated, !Task.isCancelled {
            if MinimizedWindows.showsOne(app.processIdentifier) { return true }
            let now = ProcessInfo.processInfo.systemUptime
            if launchedAt == nil, app.isFinishedLaunching { launchedAt = now }
            // One that lives in the menu bar has none.
            if launchedAt != nil, app.activationPolicy != .regular { return false }
            guard isWorthWaiting(waited: now - began, sinceLaunched: launchedAt.map { now - $0 }, longest: longest, longestOnceLaunched: longestOnceLaunched) else { return false }
            try? await Task.sleep(nanoseconds: 80_000_000)
        }
        return false
    }
}
