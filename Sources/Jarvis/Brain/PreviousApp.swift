import AppKit

/// "Switch back": the words that mean the app that was in front before this one, and nothing else.
public enum SwitchBackCommand {
    static let turning: Set<String> = ["switch", "swap", "flip", "jump"]
    private static let earlier: Set<String> = ["previous", "last", "other"]
    private static let apps: Set<String> = ["app", "application", "program"]

    /// True when `command`, whole, asks for the app before this one: "switch back", "go back to the last app". A name
    /// ("switch back to Slack") is an ordinary request to open it, and a plain "go back" is the page before.
    public static func matches(_ command: String) -> Bool {
        guard let words = DesktopCommand.bareWords(of: command) else { return false }
        // Speech recognition also writes it as one word: "Switchback."
        if turning.contains(where: { words.joined() == $0 + "back" }) { return true }
        guard words.count >= 4, let last = words.last, apps.contains(last), earlier.contains(words[words.count - 2]) else { return false }
        var way = Array(words.dropLast(2))
        if ["the", "my"].contains(way.last) { way.removeLast() }
        return DesktopCommand.ways.contains(way.joined(separator: " "))
    }

    /// Whether `command`, whole, asks to go back to the app called `app`: "go back to my terminal", "switch back to Slack".
    public static func goesBack(to app: String, in command: String) -> Bool {
        guard let words = DesktopCommand.bareWords(of: command), let name = DesktopCommand.bareWords(of: app), !name.isEmpty else { return false }
        var way = words
        if let last = way.last, apps.contains(last), name.last != last { way.removeLast() }
        guard way.count > name.count, Array(way.suffix(name.count)) == name else { return false }
        way.removeLast(name.count)
        if ["the", "my"].contains(way.last) { way.removeLast() }
        return (way.contains("back") || way.first == "return") && DesktopCommand.ways.contains(way.joined(separator: " "))
    }
}

/// The apps in the order they were last in front, newest first, as Command-Tab has them.
struct AppOrder: Equatable, Sendable {
    private(set) var pids: [pid_t] = []
    /// Benson opened a page in the browser that was already in front. "Switch back" could then mean the page before.
    private(set) var openedPageInFrontApp = false

    mutating func cameToFront(_ pid: pid_t) {
        guard pids.first != pid else { return }
        pids.removeAll { $0 == pid }
        pids.insert(pid, at: 0)
        openedPageInFrontApp = false
    }

    mutating func quit(_ pid: pid_t) { pids.removeAll { $0 == pid } }

    mutating func openedPage(inFront pid: pid_t?) {
        if let pid, pid == pids.first { openedPageInFrontApp = true }
    }

    var beforeFront: pid_t? { pids.dropFirst().first }
    var earlier: ArraySlice<pid_t> { pids.dropFirst() }
}

/// Remembers which app was in front before the one that is now, from what macOS reports.
@MainActor
public final class PreviousApp {
    public static let shared = PreviousApp()
    private var order = AppOrder()
    /// The pages and windows that were in front, for a name that two of them go by.
    private(set) var seen = SeenInFront()

    private init() {
        note(NSWorkspace.shared.frontmostApplication)
    }

    public func cameToFront(_ app: NSRunningApplication?) { note(app) }

    public func quit(_ app: NSRunningApplication?) {
        if let app { order.quit(app.processIdentifier) }
    }

    /// Called before Benson opens a page, while the app that was in front still is.
    public func willOpenPage() {
        guard let front = NSWorkspace.shared.frontmostApplication, SafetyGate.isBrowserApp(front.localizedName ?? "") else { return }
        order.openedPage(inFront: front.processIdentifier)
    }

    private func note(_ app: NSRunningApplication?) {
        // Benson's own windows and helpers without a Dock icon are not apps the user was in.
        guard let app, app.activationPolicy == .regular, app.processIdentifier != ProcessInfo.processInfo.processIdentifier else { return }
        let left = order.pids.first
        order.cameToFront(app.processIdentifier)
        noteTitles(of: left == app.processIdentifier ? [app.processIdentifier] : [left, app.processIdentifier].compactMap { $0 })
    }

    /// The page in the browser can be another one since it came to the front.
    func noteFront() { note(NSWorkspace.shared.frontmostApplication) }

    private func noteTitles(of pids: [pid_t]) {
        Task {
            let titles = await Task.detached(priority: .utility) { pids.map { AccessibilityEngine.shared.focusedWindow(for: $0)?.title ?? "" } }.value
            for (pid, title) in zip(pids, titles) { seen.note(app: NSRunningApplication(processIdentifier: pid)?.localizedName ?? "", title: title) }
        }
    }

    /// The app that was last in front and can be again. Benson itself never counts.
    var lastInFront: NSRunningApplication? {
        order.pids.lazy.compactMap { NSRunningApplication(processIdentifier: $0) }.first { !$0.isTerminated && !$0.isHidden }
    }

    /// The app before this one, or nil when there is none or it is hidden from Benson.
    public func app(excludedAppNames: Set<String>, privacyShieldEnabled: Bool) -> NSRunningApplication? {
        order.beforeFront.flatMap { allowed($0, excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled) }
    }

    /// The app that `command` asks to go back to by name, out of those that were in front earlier. With a website in
    /// front only the last one: "go back to messages" can be a part of that site.
    public func app(namedIn command: String, excludedAppNames: Set<String>, privacyShieldEnabled: Bool) -> NSRunningApplication? {
        let isWebsiteInFront = SafetyGate.isBrowserApp(NSWorkspace.shared.frontmostApplication?.localizedName ?? "")
        return order.earlier.prefix(isWebsiteInFront ? 1 : order.pids.count).lazy.compactMap {
            self.allowed($0, excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled)
        }.first { SwitchBackCommand.goesBack(to: $0.localizedName ?? "", in: command) }
    }

    private func allowed(_ pid: pid_t, excludedAppNames: Set<String>, privacyShieldEnabled: Bool) -> NSRunningApplication? {
        guard let app = NSRunningApplication(processIdentifier: pid), !app.isTerminated, let name = app.localizedName else { return nil }
        let bundleID = app.bundleIdentifier ?? ""
        if PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bundleID) { return nil }
        if privacyShieldEnabled, PrivacyAppPolicy.isPrivacyBlocked(appName: name, bundleID: bundleID, userExcludedApps: excludedAppNames) { return nil }
        return app
    }

    /// Whether "switch back" can only mean that app.
    public var isPlain: Bool { !order.openedPageInFrontApp }
}
