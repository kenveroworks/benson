import AppKit
import Combine
import Foundation
import os

/// Bank, payment and password manager sites, and the sites the user hides. Pure, so it can be tested.
///
/// The built-in hosts come from `Resources/Shared/privacy-apps.json` (`sensitiveSites`). The user's Hidden apps
/// and sites list in Privacy & Safety is one list: an entry that looks like a host name is a site, anything else
/// names an app.
public enum SensitiveSites {
    /// Built-in hosts, lowercase.
    public static var builtIn: [String] { PrivacyAppList.active.sensitiveSites }

    /// Why a site is hidden.
    public enum Match: Sendable, Equatable {
        /// A bank, payment or password manager site from the built-in list.
        case builtIn
        /// A site the user added to the hidden list.
        case hiddenByUser
    }

    /// The line Benson says or shows instead of looking at or acting on a hidden site.
    public static func refusal(for match: Match) -> String {
        switch match {
        case .builtIn: return "\(AssistantName.current) doesn't work on bank or password manager sites."
        case .hiddenByUser: return "\(AssistantName.current) doesn't work on sites you hide in Privacy."
        }
    }

    private static let hostCharacters = CharacterSet(charactersIn: "abcdefghijklmnopqrstuvwxyz0123456789.-")

    /// Lowercase host name without a trailing dot or a leading "www.", or nil when `raw` is not a plain host name
    /// with at least two labels.
    public static func normalizedHost(_ raw: String) -> String? {
        var host = raw.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        while host.hasSuffix(".") { host.removeLast() }
        if host.hasPrefix("*.") { host.removeFirst(2) }
        while host.hasPrefix(".") { host.removeFirst() }
        if host.hasPrefix("www."), host.dropFirst(4).contains(".") { host.removeFirst(4) }
        guard !host.isEmpty, host.count <= 253, host.contains("."),
              host.unicodeScalars.allSatisfy({ hostCharacters.contains($0) }) else { return nil }
        let labels = host.split(separator: ".", omittingEmptySubsequences: false)
        guard labels.count >= 2, labels.allSatisfy({ label in
            !label.isEmpty && label.count <= 63 && !label.hasPrefix("-") && !label.hasSuffix("-")
        }) else { return nil }
        return host
    }

    /// The host of a web page address (http or https only), normalized.
    public static func host(ofURL raw: String) -> String? {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard let url = URL(string: trimmed),
              let scheme = url.scheme?.lowercased(), scheme == "http" || scheme == "https",
              let host = url.host, !host.isEmpty else { return nil }
        return normalizedHost(host)
    }

    /// True when `host` is `site` or one of its subdomains ("online.chase.com" is on "chase.com",
    /// "notchase.com" is not).
    public static func host(_ host: String, isOn site: String) -> Bool {
        guard let h = normalizedHost(host), let s = normalizedHost(site) else { return false }
        return h == s || h.hasSuffix("." + s)
    }

    /// Top-level labels common enough to tell "app.nordpass.com" (a site) from "me.proton.pass" (a bundle ID).
    private static let commonTopLevelLabels: Set<String> = [
        "com", "org", "net", "io", "app", "dev", "co", "uk", "de", "fr", "jp", "eu", "ai", "me", "ch", "in", "us",
        "ca", "au", "nl", "es", "it", "se", "no", "dk", "fi", "be", "at", "pl", "ru", "br", "mx", "ie", "nz", "sg",
        "hk", "kr", "cn", "tw", "sa", "ae", "il", "tr", "za", "ar", "cl", "pt", "gr", "cz", "hu", "ro", "sbi",
        "gov", "edu", "info", "biz", "tv", "so", "sh", "gg", "ly", "to", "xyz", "online", "site", "store", "tech",
        "cloud", "page", "live", "news", "fm", "bank", "finance", "money", "pay"
    ]

    /// A hidden-list entry as a site host, or nil when the entry names an app. "mybank.com",
    /// "online.mybank.com" and "https://online.mybank.com/login" are sites; "1Password", "Keychain Access" and
    /// bundle IDs such as "com.agilebits.onepassword" are not.
    public static func siteHost(fromEntry raw: String) -> String? {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }
        let lower = trimmed.lowercased()
        if lower.hasPrefix("http://") || lower.hasPrefix("https://") {
            return host(ofURL: trimmed)
        }
        guard !trimmed.contains(where: { $0.isWhitespace }) else { return nil }
        // "mybank.com/login" or "mybank.com:443" keep only the host.
        let beforePath = lower.split(whereSeparator: { $0 == "/" || $0 == "?" || $0 == "#" }).first.map(String.init) ?? ""
        let hostPart = beforePath.split(separator: ":").first.map(String.init) ?? ""
        guard let host = normalizedHost(hostPart) else { return nil }
        let labels = host.split(separator: ".").map(String.init)
        guard let first = labels.first, let last = labels.last,
              last.count >= 2, last.allSatisfy({ $0.isLetter }) else { return nil }
        // A reverse-DNS bundle ID starts with a top-level label and ends with an app's name.
        if commonTopLevelLabels.contains(first) && !commonTopLevelLabels.contains(last) {
            return nil
        }
        return host
    }

    /// What an entry the user types into the hidden list is stored as: an address becomes its host
    /// ("https://www.mybank.com/login" becomes "mybank.com"); an app name stays as typed.
    public static func storedEntry(_ raw: String) -> String {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        return siteHost(fromEntry: trimmed) ?? trimmed
    }

    /// The sites in the user's hidden list, normalized and without repeats.
    public static func userSites<S: Sequence>(from entries: S) -> [String] where S.Element == String {
        var seen = Set<String>()
        var out: [String] = []
        for entry in entries {
            guard let host = siteHost(fromEntry: entry), seen.insert(host).inserted else { continue }
            out.append(host)
        }
        return out
    }

    /// Why `host` is hidden, or nil when it is not. The user's own entries win over the built-in list, so the line
    /// Benson says names the reason the user knows about.
    public static func match(host: String, userSites: [String], builtIn: [String] = SensitiveSites.builtIn) -> Match? {
        guard let host = normalizedHost(host) else { return nil }
        if userSites.contains(where: { Self.host(host, isOn: $0) }) { return .hiddenByUser }
        if builtIn.contains(where: { Self.host(host, isOn: $0) }) { return .builtIn }
        return nil
    }

    /// The hosts sent to the browser extension in `hello` (`sensitiveHosts`): the built-in list plus the user's
    /// sites. The extension adds them to its own list and refuses to read or act on those pages.
    public static func extensionHosts(userSites: [String], builtIn: [String] = SensitiveSites.builtIn) -> [String] {
        var seen = Set<String>()
        return (builtIn + userSites).filter { seen.insert($0).inserted }
    }
}

/// Which browsers are hidden right now because the tab in their front window shows a sensitive site. While one
/// is, Privacy Shield treats that browser like a hidden app: its windows are left out of screenshots, its page is
/// not read and nothing in it is clicked or typed into (`PrivacyAppPolicy.isPrivacyBlocked` asks this guard). A
/// command given while it is in front gets a short line instead (see `refusalForFrontmostApp`).
///
/// A page beside the app in use is in a picture of the screen too, so every browser of which a window shows is checked.
/// In the browser in use, another window with such a page is painted over instead (`partsToPaintOver`), and the browser
/// stays in use.
///
/// The tab's address comes from Benson's browser extension when it is connected in that browser, otherwise from
/// accessibility (the web area's URL). It is checked when a browser comes to the front, when the session wakes,
/// about once a second while Benson is awake or working (or while the live screen buffer still runs after it went
/// to sleep), and before every command that looks at or acts on the screen. The MCP server checks before every look and step.
public final class SensitiveSiteGuard: @unchecked Sendable {
    public static let shared = SensitiveSiteGuard()

    /// A browser hidden because of the site in front.
    public struct HiddenBrowser: Sendable, Equatable {
        public let pid: pid_t
        public let appName: String
        public let bundleID: String
        public let match: SensitiveSites.Match
    }

    private struct State {
        var hidden: [pid_t: HiddenBrowser] = [:]
        var generation: UInt64 = 0
        var userSites: [String] = []
        /// The user's whole list, apps and sites, in lower case.
        var userEntries: Set<String> = []
        /// System uptime of the last check, per browser.
        var checkedAt: [pid_t: TimeInterval] = [:]
        /// Windows of the browser in use, other than the one in use, in which a hidden site shows.
        var windowsBeside: Set<CGWindowID> = []
    }

    private let state = OSAllocatedUnfairLock(initialState: State())

    init() {}

    // MARK: - Reads (any thread)

    /// True when `appName` / `bundleID` is a browser hidden for the site it shows.
    public func isHiding(appName: String, bundleID: String) -> Bool {
        let hidden = state.withLock { $0.hidden }
        guard !hidden.isEmpty else { return false }
        return hidden.values.contains { Self.matches($0, appName: appName, bundleID: bundleID) }
    }

    static func matches(_ browser: HiddenBrowser, appName: String, bundleID: String) -> Bool {
        let bid = normalizedIdentifier(bundleID)
        let ownBid = normalizedIdentifier(browser.bundleID)
        if !bid.isEmpty, !ownBid.isEmpty, bid == ownBid || bid.hasPrefix(ownBid + ".") { return true }
        let name = normalizedIdentifier(appName)
        let ownName = normalizedIdentifier(browser.appName)
        return !name.isEmpty && !ownName.isEmpty && name == ownName
    }

    private static func normalizedIdentifier(_ raw: String) -> String {
        var s = raw.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if s.hasSuffix(".app") { s = String(s.dropLast(4)) }
        return s
    }

    /// Changes whenever a browser is hidden or shown again, so cached screenshots taken before stop matching.
    public var generation: UInt64 { state.withLock { $0.generation } }

    /// The browsers hidden right now.
    public var hiddenBrowsers: [HiddenBrowser] { state.withLock { Array($0.hidden.values) } }

    /// Why the browser `pid` is hidden, or nil when it is not.
    public func hiddenMatch(pid: pid_t) -> SensitiveSites.Match? {
        state.withLock { $0.hidden[pid]?.match }
    }

    /// What to paint over in a picture of the screen, wherever those windows are by now.
    public func partsToPaintOver() -> [CGRect] {
        let windows = state.withLock { $0.windowsBeside }
        return windows.isEmpty ? [] : windowsShowing().filter { windows.contains($0.id) }.flatMap(\.parts)
    }

    private func windowsShowing() -> [WindowsInView.Window] {
        let entries = state.withLock { $0.userEntries }
        return WindowsInView.onScreen { pid in
            guard let app = NSRunningApplication(processIdentifier: pid) else { return true }
            let bundleID = app.bundleIdentifier ?? ""
            return PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bundleID)
                || PrivacyAppPolicy.isPrivacyBlocked(appName: app.localizedName ?? "", bundleID: bundleID, userExcludedApps: entries)
        }
    }

    /// The hosts to send the browser extension: the built-in list plus the user's sites.
    public var extensionHosts: [String] {
        SensitiveSites.extensionHosts(userSites: state.withLock { $0.userSites })
    }

    /// True when a page address is on a hidden site (built-in or the user's), for paths that list or read tabs
    /// directly, such as background browser control over the debugging port.
    public func isHiddenSite(url: String) -> Bool {
        guard let host = SensitiveSites.host(ofURL: url) else { return false }
        return SensitiveSites.match(host: host, userSites: state.withLock { $0.userSites }) != nil
    }

    // MARK: - The user's sites

    /// Takes the sites from the user's hidden list. Returns true when they changed.
    @discardableResult
    public func updateUserEntries(_ entries: [String]) -> Bool {
        let sites = SensitiveSites.userSites(from: entries), all = Set(entries.map { $0.lowercased() })
        return state.withLock { s in
            s.userEntries = all
            guard s.userSites != sites else { return false }
            s.userSites = sites
            // Every browser is checked again against the new list.
            s.checkedAt.removeAll()
            return true
        }
    }

    // MARK: - Testing hook

    /// Sets the hidden browsers directly (tests only).
    func setHiddenForTesting(_ browsers: [HiddenBrowser]) {
        state.withLock { s in
            s.hidden = Dictionary(uniqueKeysWithValues: browsers.map { ($0.pid, $0) })
            s.generation &+= 1
        }
    }

    // MARK: - Checks (main actor)

    @MainActor private var refreshTask: Task<Void, Never>?
    @MainActor private var monitorTask: Task<Void, Never>?
    /// The app's activity log. The MCP server, a program of its own, has none.
    @MainActor private var log: (String) -> Void = { _ in }
    @MainActor private var observers: [NSObjectProtocol] = []
    @MainActor private var cancellables = Set<AnyCancellable>()

    /// Starts watching while Benson is awake or working, or while the screen buffer still runs after it sleeps: a
    /// browser coming to the front, the session waking, and a check about once a second with a browser in front
    /// (or a browser hidden).
    @MainActor
    public func startMonitoring() {
        guard monitorTask == nil else { return }
        log = { AppState.shared.appendLog($0) }
        let center = NSWorkspace.shared.notificationCenter
        // Only while Benson is awake or working, or while the live screen buffer still captures after it went to
        // sleep (it lingers a few minutes to start fast): otherwise nothing is captured, and every command checks
        // the front tab before it looks at the screen anyway.
        observers.append(center.addObserver(forName: NSWorkspace.didActivateApplicationNotification, object: nil, queue: .main) { _ in
            Task { @MainActor in
                guard Self.isWatching || !SensitiveSiteGuard.shared.hiddenBrowsers.isEmpty else { return }
                await SensitiveSiteGuard.shared.refresh()
            }
        })
        observers.append(center.addObserver(forName: NSWorkspace.didTerminateApplicationNotification, object: nil, queue: .main) { note in
            let pid = (note.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication)?.processIdentifier ?? 0
            Task { @MainActor in SensitiveSiteGuard.shared.forget(pid: pid) }
        })
        AppState.shared.$isSessionAwake
            .removeDuplicates()
            .filter { $0 }
            .receive(on: RunLoop.main)
            .sink { _ in Task { @MainActor in await SensitiveSiteGuard.shared.refresh() } }
            .store(in: &cancellables)
        monitorTask = Task { @MainActor in
            var seconds = 0
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 1_000_000_000)
                guard !Task.isCancelled else { return }
                seconds += 1
                // A page beside another app hardly ever changes by itself.
                guard Self.isWatching, seconds.isMultiple(of: Int(Self.besideMaxAge)) || Self.frontmostBrowser() != nil
                        || !SensitiveSiteGuard.shared.hiddenBrowsers.isEmpty else { continue }
                await SensitiveSiteGuard.shared.refresh()
            }
        }
    }

    /// True while front tabs need checking: Benson is awake or working, or the live screen buffer still runs.
    @MainActor
    static var isWatching: Bool {
        let state = AppState.shared
        return state.isSessionAwake || state.phase != .sleeping || ScreenVisionEngine.shared.isLiveBufferRunning
    }

    /// How old a check of a browser beside the app in use may be, in seconds.
    static let besideMaxAge: TimeInterval = 5

    /// The line to show instead of running a command while a hidden site is in the front browser tab, or nil.
    /// Checks the tab first unless it was checked in the last `maxAge` seconds.
    @MainActor
    public func refusalForFrontmostApp(maxAge: TimeInterval = 0.75) async -> String? {
        guard let front = Self.frontmostBrowser() else {
            // Nothing to refuse, but a page beside this app must be left out of the picture.
            let now = ProcessInfo.processInfo.systemUptime, checked = state.withLock { $0.checkedAt }
            if browsersShowing().contains(where: { now - (checked[$0.key] ?? 0) > Self.besideMaxAge }) { await refresh() }
            return nil
        }
        let pid = front.processIdentifier
        let asked = ProcessInfo.processInfo.systemUptime
        // A check already under way may have started before this browser came to the front: then run another.
        for _ in 0..<2 {
            let last = state.withLock { $0.checkedAt[pid] } ?? 0
            if last >= asked - maxAge { break }
            await refresh()
        }
        return hiddenMatch(pid: pid).map(SensitiveSites.refusal(for:))
    }

    /// True when the frontmost app is a browser hidden for its site (no check, the last known state).
    public func isFrontmostHidden() -> Bool {
        guard let front = NSWorkspace.shared.frontmostApplication else { return false }
        return hiddenMatch(pid: front.processIdentifier) != nil
    }

    /// Checks the front tab of the frontmost browser and of every browser already hidden. Overlapping calls share
    /// one check.
    @MainActor
    public func refresh() async {
        if let running = refreshTask {
            await running.value
            return
        }
        let task = Task { @MainActor in await self.performRefresh() }
        refreshTask = task
        await task.value
        refreshTask = nil
    }

    @MainActor
    private func forget(pid: pid_t) {
        guard pid > 0 else { return }
        let removed: HiddenBrowser? = state.withLock { s in
            s.checkedAt[pid] = nil
            guard let gone = s.hidden.removeValue(forKey: pid) else { return nil }
            s.generation &+= 1
            return gone
        }
        if removed != nil {
            ScreenVisionEngine.shared.privacyFilterChanged()
        }
    }

    /// The frontmost app when it is a browser Benson knows.
    @MainActor
    static func frontmostBrowser() -> NSRunningApplication? {
        guard let front = NSWorkspace.shared.frontmostApplication,
              front.processIdentifier != ProcessInfo.processInfo.processIdentifier,
              SystemToolsEngine.canonicalSupportedBrowserName(appName: front.localizedName, bundleID: front.bundleIdentifier) != nil
        else { return nil }
        return front
    }

    /// Whether a browser can be seen at all.
    @MainActor
    var isABrowserShowing: Bool { !browsersShowing().isEmpty }

    /// The windows that show of each running browser.
    @MainActor
    private func browsersShowing() -> [pid_t: [WindowsInView.Window]] {
        Dictionary(grouping: windowsShowing(), by: \.pid).filter { pid, _ in
            guard pid != getpid(), let app = NSRunningApplication(processIdentifier: pid) else { return false }
            return SystemToolsEngine.canonicalSupportedBrowserName(appName: app.localizedName, bundleID: app.bundleIdentifier) != nil
        }
    }

    /// What to do about a browser: leave it out as a whole, or paint over some of its windows.
    /// - Parameters:
    ///   - page: why the page in its front window is hidden, if it is.
    ///   - others: the same for its other windows that show.
    static func verdict(
        isInUse: Bool, page: SensitiveSites.Match?, others: [CGWindowID: SensitiveSites.Match]
    ) -> (hide: SensitiveSites.Match?, paintOver: Set<CGWindowID>) {
        if let page { return (page, []) }
        return isInUse ? (nil, Set(others.keys)) : (others.values.first, [])
    }

    @MainActor
    private func performRefresh() async {
        var candidates: [NSRunningApplication] = []
        let inUse = Self.frontmostBrowser(), showing = browsersShowing()
        if let inUse { candidates.append(inUse) }
        for pid in showing.keys where pid != inUse?.processIdentifier {
            if let app = NSRunningApplication(processIdentifier: pid) { candidates.append(app) }
        }
        for hidden in hiddenBrowsers where !candidates.contains(where: { $0.processIdentifier == hidden.pid }) {
            if let app = NSRunningApplication(processIdentifier: hidden.pid), !app.isTerminated {
                candidates.append(app)
            } else {
                forget(pid: hidden.pid)
            }
        }
        guard !candidates.isEmpty else {
            state.withLock { $0.windowsBeside = [] }
            return
        }
        let userSites = state.withLock { $0.userSites }
        var results: [(app: NSRunningApplication, match: SensitiveSites.Match?, known: Bool)] = []
        var beside: Set<CGWindowID> = []
        for app in candidates {
            let pid = app.processIdentifier
            let address = await Self.frontTabAddress(pid: pid)
            var match: SensitiveSites.Match? = address.host.flatMap { SensitiveSites.match(host: $0, userSites: userSites) }
            if match == nil, address.extensionRefused { match = .builtIn }
            var others: [CGWindowID: SensitiveSites.Match] = [:]
            if match == nil, let windows = showing[pid], windows.count > 1 {
                let frames = windows.map(\.frame)
                for page in await Task.detached(priority: .userInitiated, operation: { AccessibilityEngine.shared.pageURLs(pid: pid, at: frames) }).value {
                    guard let host = SensitiveSites.host(ofURL: page.url), let why = SensitiveSites.match(host: host, userSites: userSites) else { continue }
                    for window in windows where window.frame == page.frame { others[window.id] = why }
                }
            }
            let verdict = Self.verdict(isInUse: pid == inUse?.processIdentifier, page: match, others: others)
            beside.formUnion(verdict.paintOver)
            results.append((app, verdict.hide, address.known))
        }
        let now = ProcessInfo.processInfo.systemUptime
        // Plain values only cross into the lock.
        let checks: [(pid: pid_t, browser: HiddenBrowser?, known: Bool)] = results.map { result in
            let pid = result.app.processIdentifier
            let browser = result.match.map {
                HiddenBrowser(pid: pid, appName: result.app.localizedName ?? "", bundleID: result.app.bundleIdentifier ?? "", match: $0)
            }
            return (pid, browser, result.known)
        }
        let paintsOver = beside
        let (added, removed, morePainted): ([HiddenBrowser], [HiddenBrowser], Bool) = state.withLock { s in
            var added: [HiddenBrowser] = []
            var removed: [HiddenBrowser] = []
            let morePainted = !paintsOver.isSubset(of: s.windowsBeside)
            s.windowsBeside = paintsOver
            // A picture from before shows that page.
            if morePainted { s.generation &+= 1 }
            for check in checks {
                s.checkedAt[check.pid] = now
                // An address that could not be read leaves a hidden browser hidden: it may still show the site.
                if let browser = check.browser {
                    if s.hidden[check.pid] != browser {
                        if s.hidden[check.pid] == nil { added.append(browser) }
                        s.hidden[check.pid] = browser
                        s.generation &+= 1
                    }
                } else if check.known, let gone = s.hidden.removeValue(forKey: check.pid) {
                    removed.append(gone)
                    s.generation &+= 1
                }
            }
            return (added, removed, morePainted)
        }
        if morePainted { log("Privacy: another browser window shows a site that Benson leaves alone, so it is painted over") }
        guard !added.isEmpty || !removed.isEmpty || morePainted else { return }
        ScreenVisionEngine.shared.privacyFilterChanged()
        if !added.isEmpty {
            BrowserPageAgent.shared.replace(with: nil)
        }
        for browser in added {
            let kind = browser.match == .builtIn ? "a bank or password manager site" : "a site you hide"
            log("Privacy: \(browser.appName) shows \(kind), so Benson leaves that browser alone")
        }
        for browser in removed {
            log("Privacy: \(browser.appName) left the hidden site")
        }
    }

    /// The address of the tab in the front window of browser `pid`: through the extension when it is connected
    /// there, otherwise the web area's URL from accessibility. `known` is false when neither could tell.
    @MainActor
    static func frontTabAddress(pid: pid_t) async -> (host: String?, extensionRefused: Bool, known: Bool) {
        if BrowserBridge.shared.hasConnection(forBrowserPID: pid),
           let tab = await BrowserPageAgent.shared.frontTabAddress(browserPID: pid) {
            let host = SensitiveSites.host(ofURL: tab.url)
            return (host, tab.refused, true)
        }
        let url = await Task.detached(priority: .userInitiated) {
            AccessibilityEngine.shared.focusedPageURL(pid: pid)
        }.value
        guard let url else { return (nil, false, false) }
        // A browser page (a new tab, settings) has no web host: known, and not a site.
        return (SensitiveSites.host(ofURL: url), false, true)
    }
}
