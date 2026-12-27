import AppKit
import Foundation

public struct ToolExecResult: Sendable {
    public let ok: Bool
    public let output: String
    /// The command has not ended yet and goes on. `output` is what it has written so far.
    var stillRunning: RunningCommand?
    /// The app was open already, with a window. `wasInFront`: and in front.
    var wasOpen = false, wasInFront = false
}

private final class SendableBox<T>: @unchecked Sendable {
    let value: T
    init(_ value: T) { self.value = value }
}

private final class AtomicFlag: @unchecked Sendable {
    private let lock = NSLock()
    private var flag = false

    func setTrue() {
        lock.withLock { flag = true }
    }

    func isSet() -> Bool {
        lock.withLock { flag }
    }
}

/// Thread-safe TTL cache for default browser detection (30s) and trusted app bundle resolution (60s).
private final class SystemLookupCache: @unchecked Sendable {
    private let lock = NSLock()
    private var defaultBrowser: (name: String, expiresAt: CFAbsoluteTime)?
    private var appURLs: [String: (url: URL, expiresAt: CFAbsoluteTime)] = [:]

    func getBrowserName(loader: () -> String) -> String {
        let now = CFAbsoluteTimeGetCurrent()
        if let cached = lock.withLock({ defaultBrowser }), now < cached.expiresAt {
            return cached.name
        }
        let fresh = loader()
        lock.withLock {
            defaultBrowser = (fresh, now + 30.0)
        }
        return fresh
    }

    func getAppURL(key: String, loader: () -> URL?) -> URL? {
        let now = CFAbsoluteTimeGetCurrent()
        if let cached = lock.withLock({ appURLs[key] }),
           now < cached.expiresAt,
           FileManager.default.fileExists(atPath: cached.url.path) {
            return cached.url
        }
        guard let fresh = loader() else {
            lock.withLock { _ = appURLs.removeValue(forKey: key) }
            return nil
        }
        lock.withLock {
            if appURLs.count > 128 {
                appURLs.removeAll(keepingCapacity: true)
            }
            appURLs[key] = (fresh, now + 60.0)
        }
        return fresh
    }
}

/// An answer from macOS or another app that may never come. The first to arrive counts: the answer or the time limit.
struct Answer<T: Sendable>: Sendable {
    private let once = ResumeOnce<T>()

    func resume(returning value: T) { once.resume(value) }

    static func within(_ seconds: TimeInterval, else fallback: T, _ start: (Answer<T>) -> Void) async -> T {
        let answer = Answer<T>()
        return await withCheckedContinuation { continuation in
            answer.once.set(continuation)
            start(answer)
            DispatchQueue.global(qos: .userInitiated).asyncAfter(deadline: .now() + seconds) {
                answer.once.resume(fallback)
            }
        }
    }
}

enum BrowserControlPermission {
    /// macOS has not had the user's yes or no yet. A plain "no" and "not running" fail at once by themselves.
    static func isUnanswered(_ status: OSStatus) -> Bool {
        status == OSStatus(errAEEventWouldRequireUserConsent)
    }

    fileprivate static func ask(_ bundleID: String, promptingUser: Bool) -> OSStatus {
        let target = NSAppleEventDescriptor(bundleIdentifier: bundleID)
        guard let desc = target.aeDesc else { return noErr }
        return AEDeterminePermissionToAutomateTarget(desc, typeWildCard, typeWildCard, promptingUser)
    }

    fileprivate static func runningProcess(_ bundleID: String) -> pid_t {
        NSRunningApplication.runningApplications(withBundleIdentifier: bundleID).first?.processIdentifier ?? 0
    }
}

/// Whether Benson may control a browser. macOS normally says so within a few milliseconds, but it can also leave the
/// question open for good while the browser itself works. Nobody waits for that: the page opens the plain way.
final class BrowserControlGate: @unchecked Sendable {
    private let patience: TimeInterval
    private let ask: @Sendable (_ bundleID: String, _ promptingUser: Bool) -> OSStatus
    private let runningProcess: @Sendable (_ bundleID: String) -> pid_t
    private let lock = NSLock()
    /// Questions macOS has not answered yet. A browser that was opened again is asked about again.
    private var open: Set<String> = []
    /// Answered with yes, also when that came after the wait. A yes that is taken back later fails at once by itself.
    private var allowed: Set<String> = []
    private var askedUser: Set<String> = []

    init(
        patience: TimeInterval = 0.5,
        ask: @escaping @Sendable (_ bundleID: String, _ promptingUser: Bool) -> OSStatus = BrowserControlPermission.ask,
        runningProcess: @escaping @Sendable (_ bundleID: String) -> pid_t = BrowserControlPermission.runningProcess
    ) {
        self.patience = patience
        self.ask = ask
        self.runningProcess = runningProcess
    }

    /// False while macOS has no answer, or still waits for the user to answer "Benson wants to control Safari" (asked
    /// once, alongside). A script sent then only sits out its whole timeout.
    func mayControl(_ bundleID: String) -> Bool {
        let question = "\(bundleID) \(runningProcess(bundleID))"
        if lock.withLock({ allowed.contains(question) }) { return true }
        guard lock.withLock({ open.insert(question).inserted }) else { return false }
        let answered = DispatchSemaphore(value: 0)
        let answer = StatusBox()
        DispatchQueue.global(qos: .userInitiated).async {
            answer.status = self.ask(bundleID, false)
            self.lock.withLock {
                self.open.remove(question)
                if answer.status == noErr { self.allowed.insert(question) }
            }
            answered.signal()
        }
        guard answered.wait(timeout: .now() + patience) == .success else { return false }
        guard BrowserControlPermission.isUnanswered(answer.status) else { return true }
        if lock.withLock({ askedUser.insert(bundleID).inserted }) {
            DispatchQueue.global(qos: .userInitiated).async { _ = self.ask(bundleID, true) }
        }
        return false
    }

    private final class StatusBox: @unchecked Sendable {
        var status: OSStatus = noErr
    }
}

/// Serialized, precompiled `NSAppleScript` runner for bulk browser tab inspection & O(1) tab actions.
/// Runs exclusively on one dedicated serial queue (AppleScript's Component Manager is not thread-safe)
/// and passes all dynamic arguments strictly out-of-band via `NSAppleEventDescriptor` subroutines.
private final class PrecompiledBrowserAppleScriptRunner: @unchecked Sendable {
    static let shared = PrecompiledBrowserAppleScriptRunner()

    private let queue = DispatchQueue(label: "com.jarvis.applescript", qos: .userInitiated)
    private var compiledCache: [String: NSAppleScript] = [:]
    private let whyLock = NSLock()
    private var why: String?

    /// Why the tabs could not be read the last time, in a few words.
    var whyUnread: String? {
        get { whyLock.withLock { why } }
        set { whyLock.withLock { why = newValue } }
    }

    private init() {}

    struct BulkTabSnapshot: Sendable {
        let windows: [[String]]
        let activeURL: String
        /// Only read for a list of tabs (`withTitles`); empty and 0 otherwise, or when the browser does not say.
        var titles: [[String]] = []
        var activeIndex = 0
    }

    private enum BrowserKind: String {
        case safari = "Safari"
        case chrome = "Google Chrome"
        case brave = "Brave Browser"
        case arc = "Arc"

        var activeTabTerm: String {
            self == .safari ? "current tab" : "active tab"
        }

        var titleTerm: String { self == .safari ? "name" : "title" }

        /// Which tab of the front window is in front, counted from 1.
        var activeIndexTerm: String {
            self == .safari ? "index of current tab of front window" : "active tab index of front window"
        }

        var unminimizeProp: String {
            (self == .chrome || self == .brave) ? "minimized" : "miniaturized"
        }

        var bundleID: String {
            switch self {
            case .safari: "com.apple.Safari"
            case .chrome: "com.google.Chrome"
            case .brave: "com.brave.Browser"
            case .arc: "company.thebrowser.Browser"
            }
        }
    }

    private let gate = BrowserControlGate()

    private func mayControl(_ kind: BrowserKind) -> Bool { gate.mayControl(kind.bundleID) }

    /// Longer than any script here may take by itself (they stop after 2 seconds).
    private static let longest: TimeInterval = 5

    /// Runs `work` on the script queue. When it has not answered in time, the caller goes on with `fallback`.
    private func onQueue<T: Sendable>(_ fallback: T, _ work: @escaping @Sendable (Answer<T>) -> Void) async -> T {
        await Answer.within(Self.longest, else: fallback) { answer in
            self.queue.async { work(answer) }
        }
    }

    private func compiledScript(cacheKey: String, source: String) -> NSAppleScript? {
        if let existing = compiledCache[cacheKey] {
            return existing
        }
        guard let script = NSAppleScript(source: source) else { return nil }
        var compileError: NSDictionary?
        guard script.compileAndReturnError(&compileError) else { return nil }
        compiledCache[cacheKey] = script
        return script
    }

    private func invokeSubroutine(
        script: NSAppleScript,
        lowercaseHandlerName: String,
        arguments: [NSAppleEventDescriptor]
    ) -> NSAppleEventDescriptor? {
        // AppleScript stores compiled subroutine names lowercased (TN2084).
        let event = NSAppleEventDescriptor.appleEvent(
            withEventClass: AEEventClass(0x61736372), // kASAppleScriptSuite ('ascr')
            eventID: AEEventID(0x70736272),           // kASSubroutineEvent ('psbr')
            targetDescriptor: NSAppleEventDescriptor.null(),
            returnID: AEReturnID(-1),                 // kAutoGenerateReturnID
            transactionID: AETransactionID(0)         // kAnyTransactionID
        )
        event.setParam(
            NSAppleEventDescriptor(string: lowercaseHandlerName),
            forKeyword: AEKeyword(0x736E616D)         // keyASSubroutineName ('snam')
        )
        let paramList = NSAppleEventDescriptor.list()
        for (idx, desc) in arguments.enumerated() {
            paramList.insert(desc, at: idx + 1)
        }
        event.setParam(paramList, forKeyword: AEKeyword(0x2D2D2D2D)) // keyDirectObject ('----')

        var errDict: NSDictionary?
        let result = script.executeAppleEvent(event, error: &errDict)
        if errDict != nil {
            return nil
        }
        return result
    }

    /// The addresses of all open tabs. `withTitles` also reads their titles and which one is in front, for a list of them.
    func fetchBulkTabSnapshot(browser: String, withTitles: Bool = false) async -> BulkTabSnapshot? {
        guard let kind = BrowserKind(rawValue: browser) else { return nil }
        whyUnread = "it did not answer in time"
        return await onQueue(BulkTabSnapshot?.none) { cont in
            guard self.mayControl(kind) else {
                self.whyUnread = "macOS has not said yet whether Benson may control it"
                cont.resume(returning: nil)
                return
            }
            let more = withTitles ? """
                    try
                        set allTitles to \(kind.titleTerm) of every tab of every window
                    end try
                    try
                        set activeIndex to \(kind.activeIndexTerm)
                    end try
            """ : ""
            let source = """
            with timeout of 2 seconds
                tell application "\(kind.rawValue)"
                    if (count of windows) = 0 then return {{}, "", {}, 0}
                    set allTitles to {}
                    set activeIndex to 0
                    set allURLs to URL of every tab of every window
                    set activeURL to ""
                    try
                        set activeURL to (URL of \(kind.activeTabTerm) of front window) as text
                    end try
            \(more)
                    return {allURLs, activeURL, allTitles, activeIndex}
                end tell
            end timeout
            """
            guard let script = self.compiledScript(cacheKey: "\(withTitles ? "titles" : "list"):\(kind.rawValue)", source: source) else {
                self.whyUnread = "the question to it could not be prepared"
                cont.resume(returning: nil)
                return
            }
            var errDict: NSDictionary?
            let res = script.executeAndReturnError(&errDict)
            guard errDict == nil, res.numberOfItems >= 2 else {
                self.whyUnread = "error \(errDict?[NSAppleScript.errorNumber] ?? "without a number")"
                cont.resume(returning: nil)
                return
            }
            cont.resume(returning: BulkTabSnapshot(
                windows: Self.textsPerWindow(res.atIndex(1)),
                activeURL: res.atIndex(2)?.stringValue ?? "",
                titles: withTitles ? Self.textsPerWindow(res.atIndex(3)) : [],
                activeIndex: withTitles ? Int(res.atIndex(4)?.int32Value ?? 0) : 0
            ))
        }
    }

    /// A list of windows with one text per tab.
    private static func textsPerWindow(_ list: NSAppleEventDescriptor?) -> [[String]] {
        guard let list, list.numberOfItems > 0 else { return [] }
        return (1...list.numberOfItems).map { w in
            guard let tabs = list.atIndex(w) else { return [] }
            guard tabs.numberOfItems > 0 else { return tabs.stringValue.map { [$0] } ?? [] }
            return (1...tabs.numberOfItems).map { tabs.atIndex($0)?.stringValue ?? "" }
        }
    }

    func focusTab(
        browser: String,
        windowIndex: Int,
        tabIndex: Int,
        targetURL: String,
        keepPath: Bool,
        activateBrowser: Bool
    ) async -> Bool {
        guard let kind = BrowserKind(rawValue: browser) else { return false }
        return await onQueue(false) { cont in
            let selectBody: String
            switch kind {
            case .safari:
                selectBody = """
                    set w to window wIdx
                    set t to tab tIdx of w
                    set current tab of w to t
                    if keepPath is 0 then
                        if ((URL of t) as text) is not targetURL then
                            set URL of t to targetURL
                        end if
                    end if
                """
            case .arc:
                selectBody = """
                    set w to window wIdx
                    set t to tab tIdx of w
                    select t
                    if keepPath is 0 then
                        if ((URL of t) as text) is not targetURL then
                            set URL of t to targetURL
                        end if
                    end if
                """
            case .chrome, .brave:
                selectBody = """
                    set w to window wIdx
                    set active tab index of w to tIdx
                    if keepPath is 0 then
                        if ((URL of tab tIdx of w) as text) is not targetURL then
                            set URL of tab tIdx of w to targetURL
                        end if
                    end if
                """
            }
            let source = """
            on focustab(wIdx, tIdx, targetURL, keepPath, shouldActivate)
                with timeout of 2 seconds
                    tell application "\(kind.rawValue)"
                        \(selectBody)
                        if shouldActivate is 1 then
                            try
                                set \(kind.unminimizeProp) of w to false
                            end try
                            set index of w to 1
                            activate
                        end if
                        return "REUSED"
                    end tell
                end timeout
            end focustab
            """
            guard let script = self.compiledScript(cacheKey: "focus:\(kind.rawValue)", source: source) else {
                cont.resume(returning: false)
                return
            }
            let out = self.invokeSubroutine(
                script: script,
                lowercaseHandlerName: "focustab",
                arguments: [
                    NSAppleEventDescriptor(int32: Int32(windowIndex)),
                    NSAppleEventDescriptor(int32: Int32(tabIndex)),
                    NSAppleEventDescriptor(string: targetURL),
                    NSAppleEventDescriptor(int32: keepPath ? 1 : 0),
                    NSAppleEventDescriptor(int32: activateBrowser ? 1 : 0)
                ]
            )
            cont.resume(returning: out?.stringValue == "REUSED")
        }
    }

    func replaceActiveTab(browser: String, targetURL: String, activateBrowser: Bool) async -> Bool {
        guard let kind = BrowserKind(rawValue: browser) else { return false }
        return await onQueue(false) { cont in
            let source = """
            on replaceactivetab(targetURL, shouldActivate)
                with timeout of 2 seconds
                    tell application "\(kind.rawValue)"
                        set URL of \(kind.activeTabTerm) of front window to targetURL
                        if shouldActivate is 1 then
                            try
                                set \(kind.unminimizeProp) of front window to false
                            end try
                            activate
                        end if
                        return "REPLACED"
                    end tell
                end timeout
            end replaceactivetab
            """
            guard let script = self.compiledScript(cacheKey: "replace:\(kind.rawValue)", source: source) else {
                cont.resume(returning: false)
                return
            }
            let out = self.invokeSubroutine(
                script: script,
                lowercaseHandlerName: "replaceactivetab",
                arguments: [
                    NSAppleEventDescriptor(string: targetURL),
                    NSAppleEventDescriptor(int32: activateBrowser ? 1 : 0)
                ]
            )
            cont.resume(returning: out?.stringValue == "REPLACED")
        }
    }

    /// `ownWindow`: in a new window instead, even when the browser has one.
    func openNewTabInExistingWindow(browser: String, targetURL: String, activateBrowser: Bool, ownWindow: Bool = false) async -> Bool {
        guard let kind = BrowserKind(rawValue: browser) else { return false }
        return await onQueue(false) { cont in
            guard self.mayControl(kind) else {
                cont.resume(returning: false)
                return
            }
            let makeTabBody: String
            switch kind {
            case .safari:
                makeTabBody = """
                    set newTab to (make new tab at end of tabs of w with properties {URL:targetURL})
                    set current tab of w to newTab
                """
            case .arc:
                makeTabBody = """
                    tell w
                        make new tab with properties {URL:targetURL}
                    end tell
                """
            case .chrome, .brave:
                makeTabBody = """
                    make new tab at end of tabs of w with properties {URL:targetURL}
                    set active tab index of w to (count of tabs of w)
                """
            }
            let zeroWindowBody: String
            switch kind {
            case .safari:
                zeroWindowBody = """
                    make new document with properties {URL:targetURL}
                    if shouldActivate is 1 then
                        activate
                    end if
                    return "OPENED_IN_EXISTING"
                """
            case .chrome, .brave:
                zeroWindowBody = """
                    make new window
                    set w to front window
                    set URL of active tab of w to targetURL
                    if shouldActivate is 1 then
                        set index of w to 1
                        activate
                    end if
                    return "OPENED_IN_EXISTING"
                """
            case .arc:
                zeroWindowBody = """
                    return "NO_WINDOW"
                """
            }
            let source = """
            on openinexisting(targetURL, shouldActivate, ownWindow)
                with timeout of 2 seconds
                    tell application "\(kind.rawValue)"
                        if ownWindow is 1 or (count of windows) is 0 then
                            \(zeroWindowBody)
                        end if
                        set w to front window
                        if shouldActivate is 1 then
                            try
                                set \(kind.unminimizeProp) of w to false
                            end try
                        end if
                        \(makeTabBody)
                        if shouldActivate is 1 then
                            set index of w to 1
                            activate
                        end if
                        return "OPENED_IN_EXISTING"
                    end tell
                end timeout
            end openinexisting
            """
            guard let script = self.compiledScript(cacheKey: "newtab:\(kind.rawValue)", source: source) else {
                cont.resume(returning: false)
                return
            }
            let out = self.invokeSubroutine(
                script: script,
                lowercaseHandlerName: "openinexisting",
                arguments: [
                    NSAppleEventDescriptor(string: targetURL),
                    NSAppleEventDescriptor(int32: activateBrowser ? 1 : 0),
                    NSAppleEventDescriptor(int32: ownWindow ? 1 : 0)
                ]
            )
            cont.resume(returning: out?.stringValue == "OPENED_IN_EXISTING")
        }
    }

    func closeTab(browser: String, windowIndex: Int, tabIndex: Int) async -> Bool {
        guard let kind = BrowserKind(rawValue: browser) else { return false }
        return await onQueue(false) { cont in
            let source = """
            on closetab(wIdx, tIdx)
                with timeout of 2 seconds
                    tell application "\(kind.rawValue)"
                        close tab tIdx of window wIdx
                        return "CLOSED"
                    end tell
                end timeout
            end closetab
            """
            guard let script = self.compiledScript(cacheKey: "close:\(kind.rawValue)", source: source) else {
                cont.resume(returning: false)
                return
            }
            let out = self.invokeSubroutine(
                script: script,
                lowercaseHandlerName: "closetab",
                arguments: [
                    NSAppleEventDescriptor(int32: Int32(windowIndex)),
                    NSAppleEventDescriptor(int32: Int32(tabIndex))
                ]
            )
            cont.resume(returning: out?.stringValue == "CLOSED")
        }
    }
}

/// Blazing-fast, security-hardened Tier-1 OS & Browser hands:
/// - App launching strictly scoped to trusted system/user Applications directories (60s TTL cache)
/// - URL opening restricted strictly to `http://` and `https://`
/// - Precompiled bulk `NSAppleScript` tab inspection on a dedicated serial queue with out-of-band AppleEvent params
/// - Sanitized `/bin/zsh -f -c` execution (no `~/.zshrc` secrets, concurrent pipe draining, safe UTF-8 decoding)
/// - Hardened Chrome/Arc/Brave CDP WebSocket bridge (loopback-only WS validation, stripped query tokens)
public actor SystemToolsEngine {
    /// The tabs as the model last saw them, which is what a tab's number refers to.
    private var listedTabs: [BrowserTab] = [] {
        didSet { BrowserTabs.listed.withLock { [listedTabs] in $0 = listedTabs } }
    }
    public static let shared = SystemToolsEngine()
    private static let lookupCache = SystemLookupCache()

    private struct CDPPoolKey: Hashable, Sendable {
        let port: Int
        let tabID: String
    }

    private struct PooledCDPWebSocket {
        let tab: CDPTab
        let wsURL: URL
        let task: URLSessionWebSocketTask
        var lastUsedAt: CFAbsoluteTime
    }

    private static let cdpSocketIdleTimeoutSeconds: CFAbsoluteTime = 30.0
    private static let cdpSocketPoolMaxEntries: Int = 12
    private static let supportedBrowsers: [String] = [
        "Safari",
        "Google Chrome",
        "Brave Browser",
        "Arc",
        "Microsoft Edge",
        "Firefox",
        "Orion"
    ]

    private let noRedirectDelegate = LocalCDPNoRedirectDelegate()
    private let session: URLSession
    private var isolatedTabID: String?
    private var nextCDPRequestID: Int = 0
    private var cdpSocketPool: [CDPPoolKey: PooledCDPWebSocket] = [:]
    private var cdpIdleSweepTask: Task<Void, Never>?
    private var cdpBrowserCache: [Int: (name: String, expiresAt: CFAbsoluteTime)] = [:]

    private init() {
        let cfg = URLSessionConfiguration.ephemeral
        cfg.timeoutIntervalForRequest = 4.0
        cfg.timeoutIntervalForResource = 8.0
        cfg.httpShouldSetCookies = false
        cfg.httpCookieStorage = nil
        cfg.urlCache = nil
        self.session = URLSession(configuration: cfg, delegate: noRedirectDelegate, delegateQueue: nil)
    }

    // MARK: - App, URL, Browser Detection & Clipboard

    public nonisolated static func defaultBrowserName() -> String {
        lookupCache.getBrowserName {
            guard let probeURL = URL(string: "https://example.com"),
                  let appURL = NSWorkspace.shared.urlForApplication(toOpen: probeURL) else {
                return "Safari"
            }
            return appURL.deletingPathExtension().lastPathComponent
        }
    }

    /// Maps an application name or bundle identifier to its canonical supported browser name, if recognized.
    public nonisolated static func canonicalSupportedBrowserName(appName: String?, bundleID: String? = nil) -> String? {
        let bid = bundleID?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() ?? ""
        switch bid {
        case "com.apple.safari":
            return "Safari"
        case "com.google.chrome", "com.google.chrome.beta", "com.google.chrome.canary", "com.google.chrome.dev":
            return "Google Chrome"
        case "com.brave.browser", "com.brave.browser.beta", "com.brave.browser.nightly":
            return "Brave Browser"
        case "company.thebrowser.browser":
            return "Arc"
        case "com.microsoft.edgemac", "com.microsoft.edgemac.beta", "com.microsoft.edgemac.dev", "com.microsoft.edgemac.canary":
            return "Microsoft Edge"
        case "org.mozilla.firefox", "org.mozilla.firefoxdeveloperedition", "org.mozilla.nightly":
            return "Firefox"
        case "com.kagi.kagimacos":
            return "Orion"
        default:
            break
        }
        let name = appName?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        guard !name.isEmpty else { return nil }
        if let exact = supportedBrowsers.first(where: { $0.caseInsensitiveCompare(name) == .orderedSame }) {
            return exact
        }
        let low = name.lowercased()
        return supportedBrowsers.first(where: { low.hasPrefix($0.lowercased() + " ") })
    }

    /// Prefers the frontmost supported browser over `defaultBrowserName()`.
    public nonisolated static func preferredBrowserName() -> String {
        if DedicatedHelium.isEnabled { return DedicatedHelium.displayName }
        if let front = NSWorkspace.shared.frontmostApplication,
           let matched = canonicalSupportedBrowserName(appName: front.localizedName, bundleID: front.bundleIdentifier) {
            return matched
        }
        return defaultBrowserName()
    }

    /// Resolve and launch an installed macOS app strictly from trusted Applications directories
    /// (never executes arbitrary paths in ~/Downloads or /tmp and never passes `-` flags to `/usr/bin/open`).
    public func openApp(
        _ name: String,
        excludedAppNames: Set<String> = [],
        privacyShieldEnabled: Bool = true
    ) async -> ToolExecResult {
        var trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return ToolExecResult(ok: false, output: "Empty app name") }
        // Accept standard macOS system bundle paths like "/System/Applications/Utilities/Terminal.app"
        // by normalizing them to their clean app name (still strictly scoped to trusted Applications dirs).
        if (trimmed.hasPrefix("/Applications/") || trimmed.hasPrefix("/System/Applications/")),
           trimmed.hasSuffix(".app"),
           !trimmed.contains(".."),
           !trimmed.contains("\\"),
           !trimmed.contains("\0") {
            trimmed = URL(fileURLWithPath: trimmed).deletingPathExtension().lastPathComponent
        }
        if trimmed.hasPrefix("-")
            || trimmed.contains("/")
            || trimmed.contains("\\")
            || trimmed.contains("..")
            || trimmed.contains("\0") {
            return ToolExecResult(ok: false, output: "Blocked unsafe app target: \(trimmed)")
        }

        if DedicatedHelium.isEnabled && DedicatedHelium.matches(appName: trimmed) {
            let ready = await DedicatedHelium.shared.port() != nil
            return ToolExecResult(ok: ready, output: ready ? "Opened \(DedicatedHelium.displayName) in the background" : Self.isolatedBrowserUnavailable)
        }
        if privacyShieldEnabled && PrivacyAppPolicy.isPrivacyBlocked(appName: trimmed, bundleID: "", userExcludedApps: excludedAppNames) {
            return ToolExecResult(ok: false, output: "Blocked launching Privacy Shield hidden app: \(trimmed)")
        }

        guard let appURL = Self.resolveTrustedAppURL(named: trimmed) else {
            // The title of an open window is as good as the name of its app.
            let title = trimmed
            if let window = await Task.detached(priority: .high, operation: { AccessibilityEngine.shared.bringForward(windowCalled: title, excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled) }).value { return window }
            return ToolExecResult(ok: false, output: Self.appNotFound(trimmed, excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled))
        }

        let displayName = appURL.deletingPathExtension().lastPathComponent
        let bid = Bundle(url: appURL)?.bundleIdentifier ?? ""
        if PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bid)
            || (privacyShieldEnabled && PrivacyAppPolicy.isPrivacyBlocked(appName: displayName, bundleID: bid, userExcludedApps: excludedAppNames)) {
            return ToolExecResult(ok: false, output: "Blocked launching protected app: \(trimmed)")
        }

        let front = NSWorkspace.shared.frontmostApplication
        let running = bid.isEmpty ? nil : NSRunningApplication.runningApplications(withBundleIdentifier: bid).first
        // Asked again while it is still starting, an app makes a second, empty window.
        if let running, FirstWindow.isStarting(running), await FirstWindow.wait(for: running) {
            running.activate()
            return ToolExecResult(ok: true, output: "Opened \(displayName)")
        }
        let hadWindow = await Task.detached(priority: .high) { running.map { AccessibilityEngine.shared.windows(of: $0.processIdentifier).contains { !$0.isMinimized } } ?? false }.value
        var opened = await Self.launchTrustedApp(at: appURL, displayName: displayName)
        guard opened.ok else { return opened }
        guard let running else {
            if let app = NSRunningApplication.runningApplications(withBundleIdentifier: bid).first { await FirstWindow.wait(for: app) }
            return opened
        }
        guard hadWindow else {
            guard await MinimizedWindows.bringBackOne(of: running.processIdentifier) else { return opened }
            return ToolExecResult(ok: true, output: "Opened \(displayName): its window was in the Dock and is back")
        }
        let others = await Task.detached(priority: .high) { AccessibilityEngine.shared.otherTitles(of: running, excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled) }.value
        (opened.wasOpen, opened.wasInFront) = (true, front?.processIdentifier == running.processIdentifier)
        return ToolExecResult(ok: true, output: OpenWindows.told(displayName, wasInFront: opened.wasInFront, others: others), wasOpen: true, wasInFront: opened.wasInFront)
    }

    /// Not a dead end: what the name sounds like, among apps and sites that exist.
    nonisolated static let notFound = "App not found in Applications: "

    private nonisolated static func appNotFound(_ name: String, excludedAppNames: Set<String>, privacyShieldEnabled: Bool) -> String {
        let real = NameCatalog.installedApps(excluding: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled) + NameCatalog.sites(opened: OpenedSites.all())
        let closest = NameMatcher.match(name, among: real).closest
        return "\(notFound)\(name)." + (closest.isEmpty ? "" : " It sounds like: \(NameCatalog.list(closest)).")
    }

    /// A big app may take this long to start. macOS that never answers must not hold up the next command.
    private nonisolated static let openPatience: TimeInterval = 20

    /// Starts an app and leaves what is in front where it is, for a sentence that will need it (`EarlyOpen`). It takes the
    /// apps that `openApp` takes, and no others.
    func startInBackground(_ name: String, excludedAppNames: Set<String>, privacyShieldEnabled: Bool) async {
        if DedicatedHelium.isEnabled && DedicatedHelium.matches(appName: name) {
            _ = await DedicatedHelium.shared.port()
            return
        }
        guard let appURL = Self.resolveTrustedAppURL(named: name) else { return }
        let displayName = appURL.deletingPathExtension().lastPathComponent, bid = Bundle(url: appURL)?.bundleIdentifier ?? ""
        guard !PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bid), !privacyShieldEnabled || ![name, displayName].contains(where: {
            PrivacyAppPolicy.isPrivacyBlocked(appName: $0, bundleID: bid, userExcludedApps: excludedAppNames)
        }) else { return }
        _ = await Self.launchTrustedApp(at: appURL, displayName: displayName, comesForward: false)
    }

    private nonisolated static func launchTrustedApp(at appURL: URL, displayName: String, comesForward: Bool = true) async -> ToolExecResult {
        await Answer.within(openPatience, else: ToolExecResult(ok: false, output: "\(displayName) did not open: macOS gave no answer")) { cont in
            let config = NSWorkspace.OpenConfiguration()
            config.activates = comesForward
            NSWorkspace.shared.openApplication(at: appURL, configuration: config) { _, error in
                if let error {
                    cont.resume(returning: ToolExecResult(ok: false, output: "Could not open \(displayName): \(error.localizedDescription)"))
                } else {
                    cont.resume(returning: ToolExecResult(ok: true, output: "Opened \(displayName)"))
                }
            }
        }
    }

    nonisolated static func resolveTrustedAppURL(named rawName: String) -> URL? {
        let cacheKey = rawName.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !cacheKey.isEmpty else { return nil }
        return lookupCache.getAppURL(key: cacheKey) {
            let fm = FileManager.default
            let searchRoots: [URL] = [
                URL(fileURLWithPath: "/Applications", isDirectory: true),
                URL(fileURLWithPath: "/Applications/Utilities", isDirectory: true),
                URL(fileURLWithPath: "/System/Applications", isDirectory: true),
                URL(fileURLWithPath: "/System/Applications/Utilities", isDirectory: true),
                URL(fileURLWithPath: "/System/Library/CoreServices/Applications", isDirectory: true),
                fm.homeDirectoryForCurrentUser.appendingPathComponent("Applications", isDirectory: true)
            ]
            return resolveAppBundleURL(named: rawName, inRoots: searchRoots) ?? runningSystemApp(named: rawName, among: NSWorkspace.shared.runningApplications.map {
                (name: $0.localizedName ?? "", url: $0.bundleURL, hasDockIcon: $0.activationPolicy == .regular)
            })
        }
    }

    /// An app that macOS keeps outside the Applications folders and that is running with an icon in the Dock, such as the
    /// Finder. The helpers next to it there have no such icon.
    nonisolated static func runningSystemApp(named rawName: String, among running: [(name: String, url: URL?, hasDockIcon: Bool)]) -> URL? {
        let name = rawName.hasSuffix(".app") ? String(rawName.dropLast(4)) : rawName
        return running.first { app in
            guard app.hasDockIcon, let url = app.url, url.path.hasPrefix("/System/Library/CoreServices/") else { return false }
            return [app.name, url.deletingPathExtension().lastPathComponent].contains { $0.caseInsensitiveCompare(name) == .orderedSame }
        }?.url
    }

    /// Resolves an `.app` bundle across trusted application roots, including depth-2 nested folders
    /// such as `/Applications/Utilities`, `/Applications/Adobe ...`, and JetBrains Toolbox directories.
    public nonisolated static func resolveAppBundleURL(named rawName: String, inRoots searchRoots: [URL]) -> URL? {
        let baseName = rawName.hasSuffix(".app") ? String(rawName.dropLast(4)) : rawName
        guard !baseName.isEmpty else { return nil }
        let fm = FileManager.default
        let targetLow = "\(baseName.lowercased()).app"

        // 1. Exact depth-1 bundle match in trusted roots
        for root in searchRoots {
            let candidate = root.appendingPathComponent("\(baseName).app", isDirectory: true)
            if fm.fileExists(atPath: candidate.path) {
                return candidate
            }
        }

        // 2. Case-insensitive depth-1 direct child match in trusted roots
        for root in searchRoots {
            if let entries = try? fm.contentsOfDirectory(at: root, includingPropertiesForKeys: [.isDirectoryKey], options: [.skipsHiddenFiles]) {
                if let match = entries.first(where: { $0.lastPathComponent.lowercased() == targetLow }) {
                    return match
                }
            }
        }

        // 3. Depth-2 scan for nested `.app` bundles inside non-`.app` subdirectories (Utilities, Adobe, JetBrains, etc.)
        for root in searchRoots {
            guard let entries = try? fm.contentsOfDirectory(at: root, includingPropertiesForKeys: [.isDirectoryKey], options: [.skipsHiddenFiles]) else {
                continue
            }
            for entry in entries {
                if entry.pathExtension.lowercased() == "app" { continue }
                let isDir = (try? entry.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) ?? false
                guard isDir else { continue }

                let exactNested = entry.appendingPathComponent("\(baseName).app", isDirectory: true)
                if fm.fileExists(atPath: exactNested.path) {
                    return exactNested
                }
                if let subEntries = try? fm.contentsOfDirectory(at: entry, includingPropertiesForKeys: nil, options: [.skipsHiddenFiles]),
                   let nestedMatch = subEntries.first(where: { $0.lastPathComponent.lowercased() == targetLow }) {
                    return nestedMatch
                }
            }
        }

        return nil
    }

    private nonisolated static func openURLWithConfiguration(
        _ url: URL,
        activates: Bool,
        preferredBrowser: String? = nil
    ) async -> Bool {
        let isRunning = isBrowserRunning(named: preferredBrowser ?? defaultBrowserName())
        return await Answer.within(isRunning ? 5 : openPatience, else: false) { cont in
            let config = NSWorkspace.OpenConfiguration()
            config.activates = activates
            if let preferredBrowser,
               preferredBrowser.caseInsensitiveCompare(defaultBrowserName()) != .orderedSame,
               let appURL = resolveTrustedAppURL(named: preferredBrowser) {
                NSWorkspace.shared.open([url], withApplicationAt: appURL, configuration: config) { _, error in
                    cont.resume(returning: error == nil)
                }
                return
            }
            NSWorkspace.shared.open(url, configuration: config) { _, error in
                cont.resume(returning: error == nil)
            }
        }
    }

    /// Opens a public HTTP(S) URL in the frontmost supported browser (falling back to the default browser) —
    /// reusing & navigating an existing tab on the same domain via fast CDP (~3 ms, independent of AppleScript toggle)
    /// or bounded AppleScript.
    public func openURL(
        _ raw: String,
        allowTabReuse: Bool = true,
        activateBrowser: Bool = true,
        cdpPort: Int? = nil
    ) async -> ToolExecResult {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        let normalized = trimmed.contains("://") ? trimmed : "https://\(trimmed)"
        guard let url = URL(string: normalized),
              let scheme = url.scheme?.lowercased(),
              scheme == "http" || scheme == "https" else {
            return ToolExecResult(ok: false, output: "Blocked unsafe URL scheme: \(raw)")
        }

        if DedicatedHelium.isEnabled {
            return await openInIsolatedHelium(url, reuse: allowTabReuse)
        }
        OpenedSites.record(normalized, isHidden: SensitiveSiteGuard.shared.isHiddenSite(url: normalized))
        if activateBrowser { await PreviousApp.shared.willOpenPage() }
        let browser = Self.preferredBrowserName()
        if let rawHost = url.host?.lowercased(), !rawHost.isEmpty {
            let cleanHost = rawHost.hasPrefix("www.") ? String(rawHost.dropFirst(4)) : rawHost
            let isRootNav = (url.path.isEmpty || url.path == "/") && url.query == nil && url.fragment == nil

            // Fast-path 0: Benson's extension in that browser reuses a tab on the same site or opens a new one.
            if let opened = await BrowserPageAgent.shared.openURL(
                normalized,
                inBrowserNamed: browser,
                activate: activateBrowser,
                keepPathIfRoot: isRootNav
            ) {
                return ToolExecResult(ok: true, output: opened)
            }

            // Fast-path 1: Instant loopback CDP tab activation & navigation (both root and non-root paths,
            // independent of the AppleScript toggle), activating whichever browser actually serves `cdpPort`.
            if let port = cdpPort {
                if let outcome = await activateOrNavigateCDPTab(
                    matchingHost: cleanHost,
                    targetURL: normalized,
                    keepExistingPathIfRoot: isRootNav,
                    port: port,
                    fallbackBrowserName: browser,
                    activateBrowser: activateBrowser
                ) {
                    return ToolExecResult(
                        ok: true,
                        output: outcome.navigated
                            ? "Navigated existing \(cleanHost) tab to \(normalized) in \(outcome.browserName)"
                            : "Focused existing \(cleanHost) tab in \(outcome.browserName) (reused, no duplicate tab)"
                    )
                }
            }

            // Cold-start Brave/Chrome cleanly BEFORE navigating so macOS `NSWorkspace.open(url)` never races
            // Chromium's startup `New tab` window (which otherwise spawns 2 windows with YouTube buried behind!).
            if activateBrowser, !Self.isBrowserRunning(named: browser) {
                // Its first window is up when this returns.
                let launched = await openApp(browser)
                if launched.ok, allowTabReuse, browser == "Brave Browser" || browser == "Google Chrome" {
                    for _ in 0..<14 {
                        try? await Task.sleep(nanoseconds: 150_000_000)
                        if let snap = await PrecompiledBrowserAppleScriptRunner.shared.fetchBulkTabSnapshot(browser: browser),
                           !snap.windows.isEmpty {
                            break
                        }
                    }
                }
            }

            // Fast-path 2: AppleScript tab reuse ONLY when AppleScript/Shell is enabled and browser is running
            if allowTabReuse,
               Self.isBrowserRunning(named: browser),
               (browser == "Brave Browser" || browser == "Google Chrome" || browser == "Safari" || browser == "Arc") {
                let reuseResult = await focusOrReuseExistingTab(
                    browser: browser,
                    host: cleanHost,
                    targetURL: normalized,
                    keepExistingPathIfRoot: isRootNav,
                    activateBrowser: activateBrowser
                )
                if reuseResult == .focusedOrNavigatedSameHost {
                    return ToolExecResult(
                        ok: true,
                        output: isRootNav
                            ? "Focused existing \(cleanHost) tab in \(browser) (reused, no duplicate tab)"
                            : "Navigated existing \(cleanHost) tab to \(normalized) in \(browser)"
                    )
                } else if reuseResult == .replacedDisposableTab {
                    return ToolExecResult(
                        ok: true,
                        output: "Navigated active search/new tab to \(normalized) in \(browser) (no extra tab)"
                    )
                }
                // Always open a new tab inside the existing browser window instead of letting NSWorkspace spawn a 2nd window!
                if await PrecompiledBrowserAppleScriptRunner.shared.openNewTabInExistingWindow(
                    browser: browser,
                    targetURL: normalized,
                    activateBrowser: activateBrowser
                ) {
                    return ToolExecResult(
                        ok: true,
                        output: "Opened \(normalized) in existing \(browser) window"
                    )
                }
            }
        }

        let ok = await Self.openURLWithConfiguration(url, activates: activateBrowser, preferredBrowser: browser)
        return ToolExecResult(ok: ok, output: ok ? "Opened \(normalized)" : "Failed to open \(normalized)")
    }

    private nonisolated static let isolatedBrowserUnavailable = "Benson’s Helium profile is unavailable. Check that the separate Benson Browser is installed."

    private func openInIsolatedHelium(_ url: URL, reuse: Bool) async -> ToolExecResult {
        guard let host = url.host, !host.isEmpty, url.user == nil, url.password == nil,
              !SensitiveSiteGuard.shared.isHiddenSite(url: url.absoluteString) else {
            return ToolExecResult(ok: false, output: "Privacy Shield blocked opening this page in Benson’s Helium profile.")
        }
        guard let port = await DedicatedHelium.shared.port() else {
            return ToolExecResult(ok: false, output: Self.isolatedBrowserUnavailable)
        }
        let pages = await listCDPTabs(port: port)
        let existing = reuse ? (pages.first { Self.tabURLMatchesHost($0.url, targetHost: host) }
                                ?? pages.first { Self.isDisposableBrowserTabURL($0.url) }) : nil
        let tabID: String
        if let existing {
            tabID = existing.id
        } else {
            var request = URLRequest(url: URL(string: "http://127.0.0.1:\(port)/json/new?about:blank")!)
            request.httpMethod = "PUT"
            guard let (data, response) = try? await session.data(for: request),
                  let http = response as? HTTPURLResponse, http.statusCode == 200,
                  let tab = try? JSONDecoder().decode(CDPTab.self, from: data) else {
                return ToolExecResult(ok: false, output: Self.isolatedBrowserUnavailable)
            }
            tabID = tab.id
        }
        let result = await sendCDPCommand(method: "Page.navigate", params: ["url": url.absoluteString],
                                          port: port, tabID: tabID, timeoutSeconds: 4)
        guard result.ok, (result.rawJSON?["result"] as? [String: Any])?["errorText"] == nil else {
            return ToolExecResult(ok: false, output: "Benson’s Helium profile could not navigate to \(host).")
        }
        isolatedTabID = tabID
        OpenedSites.record(url.absoluteString, isHidden: false)
        return ToolExecResult(ok: true, output: "Opened \(Self.sanitizedTabURL(url.absoluteString)) in \(DedicatedHelium.displayName) in the background")
    }

    /// Opens a page in a new browser window of its own, so that it can sit beside the ones that are open.
    /// `newWindow` asks the browser in front for an empty window, for browsers that can't be told directly.
    public func openURLInOwnWindow(_ raw: String, newWindow: @Sendable () async -> Void) async -> ToolExecResult {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        let normalized = trimmed.contains("://") ? trimmed : "https://\(trimmed)"
        guard let url = URL(string: normalized), let scheme = url.scheme?.lowercased(), scheme == "http" || scheme == "https" else {
            return ToolExecResult(ok: false, output: "Blocked unsafe URL scheme: \(raw)")
        }
        if DedicatedHelium.isEnabled { return await openInIsolatedHelium(url, reuse: false) }
        OpenedSites.record(normalized, isHidden: SensitiveSiteGuard.shared.isHiddenSite(url: normalized))
        await PreviousApp.shared.willOpenPage()
        let browser = Self.preferredBrowserName()
        if !Self.isBrowserRunning(named: browser) {
            // The window it starts with takes the page.
            _ = await openApp(browser)
        } else {
            if await PrecompiledBrowserAppleScriptRunner.shared.openNewTabInExistingWindow(
                browser: browser, targetURL: normalized, activateBrowser: true, ownWindow: true
            ) {
                return ToolExecResult(ok: true, output: "Opened \(normalized) in its own \(browser) window")
            }
            // The page then opens in the window in front, which is the new one.
            if await openApp(browser).ok { await newWindow() }
        }
        let ok = await Self.openURLWithConfiguration(url, activates: true, preferredBrowser: browser)
        return ToolExecResult(ok: ok, output: ok ? "Opened \(normalized) in its own \(browser) window" : "Failed to open \(normalized)")
    }

    /// Gracefully terminates a running macOS app (<5 ms, $0) via `NSRunningApplication.terminate()`,
    /// refusing to terminate Jarvis itself or Privacy Shield protected apps.
    /// `onlyFrontWindow` presses that window's close button instead, so the app's other windows stay.
    public nonisolated func closeApp(
        _ appName: String,
        onlyFrontWindow: Bool = false,
        excludedAppNames: Set<String> = [],
        privacyShieldEnabled: Bool = true
    ) -> ToolExecResult {
        let trimmed = appName.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, !trimmed.contains("/"), !trimmed.contains("\\"), !trimmed.hasPrefix("-") else {
            return ToolExecResult(ok: false, output: "Invalid app name: \(appName)")
        }
        let low = trimmed.lowercased()
        if low == "jarvis" || low == "benson" {
            return ToolExecResult(ok: false, output: "Blocked closing protected system/self app: \(trimmed)")
        }
        if Self.closesOnlyItsWindows(trimmed), let finder = NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.finder").first {
            let closed = Self.closeWindows(pid: finder.processIdentifier, onlyFront: onlyFrontWindow)
            return ToolExecResult(ok: true, output: closed == 0 ? "Finder has no window open on this desktop" : "Closed \(closed) Finder window\(closed == 1 ? "" : "s")")
        }
        if privacyShieldEnabled && PrivacyAppPolicy.isPrivacyBlocked(appName: trimmed, bundleID: "", userExcludedApps: excludedAppNames) {
            return ToolExecResult(ok: false, output: "Blocked closing Privacy Shield app: \(trimmed)")
        }

        let running = NSWorkspace.shared.runningApplications
        guard let target = running.first(where: { app in
            let name = app.localizedName ?? ""
            let bundleBase = app.bundleURL?.deletingPathExtension().lastPathComponent ?? ""
            return name.caseInsensitiveCompare(trimmed) == .orderedSame
                || bundleBase.caseInsensitiveCompare(trimmed) == .orderedSame
        }) else {
            return ToolExecResult(ok: false, output: "\(trimmed) is not running")
        }

        let bid = target.bundleIdentifier ?? ""
        if PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bid)
            || (privacyShieldEnabled && PrivacyAppPolicy.isPrivacyBlocked(appName: target.localizedName ?? trimmed, bundleID: bid, userExcludedApps: excludedAppNames)) {
            return ToolExecResult(ok: false, output: "Blocked closing protected app: \(trimmed)")
        }

        let display = target.localizedName ?? trimmed
        if onlyFrontWindow {
            let isClosed = Self.closeFrontWindow(pid: target.processIdentifier)
            return ToolExecResult(ok: isClosed, output: isClosed ? "Closed the \(display) window"
                : "\(display) is still open: it has no window on this desktop to close. To quit the app, leave out `kind`.")
        }
        let ok = target.terminate()
        return ToolExecResult(ok: ok, output: ok ? "Closed \(display)" : "Could not close \(display)")
    }

    /// Finder cannot be quit. Closing it means its windows, and those in the Dock stay there.
    nonisolated static func closesOnlyItsWindows(_ appName: String) -> Bool { appName.lowercased() == "finder" }

    /// Presses the close button of the windows on this desktop; how many had one.
    private nonisolated static func closeWindows(pid: pid_t, onlyFront: Bool) -> Int {
        if onlyFront { return closeFrontWindow(pid: pid) ? 1 : 0 }
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 1)
        func value(_ element: AXUIElement, _ attribute: String) -> CFTypeRef? {
            var out: CFTypeRef?
            return AXUIElementCopyAttributeValue(element, attribute as CFString, &out) == .success ? out : nil
        }
        return (value(app, kAXWindowsAttribute) as? [AXUIElement] ?? []).count { window in
            guard (value(window, kAXMinimizedAttribute) as? NSNumber)?.boolValue != true,
                  let button = value(window, kAXCloseButtonAttribute), CFGetTypeID(button) == AXUIElementGetTypeID() else { return false }
            return AXUIElementPerformAction(button as! AXUIElement, kAXPressAction as CFString) == .success
        }
    }

    private nonisolated static func closeFrontWindow(pid: pid_t) -> Bool {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 1)
        func element(_ attribute: String, of parent: AXUIElement) -> AXUIElement? {
            var value: CFTypeRef?
            guard AXUIElementCopyAttributeValue(parent, attribute as CFString, &value) == .success, let value,
                  CFGetTypeID(value) == AXUIElementGetTypeID() else { return nil }
            return (value as! AXUIElement)
        }
        guard let window = element(kAXFocusedWindowAttribute, of: app) ?? element(kAXMainWindowAttribute, of: app),
              let button = element(kAXCloseButtonAttribute, of: window) else { return false }
        return AXUIElementPerformAction(button, kAXPressAction as CFString) == .success
    }

    /// Deterministic list of open browser tabs (CDP fast path, falling back to precompiled AppleScript).
    public func listBrowserTabs(allowAppleScript: Bool = true, cdpPort: Int? = nil) async -> ToolExecResult {
        let browser = Self.preferredBrowserName()
        guard let tabs = await tabsNow(browser: browser, allowAppleScript: allowAppleScript, cdpPort: cdpPort, again: true) else {
            return Self.tabsUnread(browser)
        }
        listedTabs = tabs
        guard !tabs.isEmpty else { return ToolExecResult(ok: true, output: "No open tabs in \(browser).") }
        return ToolExecResult(ok: true, output: "OPEN TABS in \(browser) (\(tabs.count)); close_tab and switch_tab take the number:\n" + Self.tabLines(tabs, of: tabs))
    }

    private nonisolated static func tabsUnread(_ browser: String) -> ToolExecResult {
        let why = PrecompiledBrowserAppleScriptRunner.shared.whyUnread.map { " (\($0))" } ?? ""
        return ToolExecResult(ok: false, output: "Could not read tabs from \(browser)\(why).")
    }

    /// The tabs open now, or nil when the browser cannot be read. Bank, password manager and hidden sites are left out.
    /// `again`: a browser that is busy opening or closing a page is asked a second time a moment later. `mayShow`: the browser
    /// may come to the front for it, as the step is about to change its tabs.
    private func tabsNow(browser: String, allowAppleScript: Bool, cdpPort: Int?, again: Bool = false, mayShow: Bool = false) async -> [BrowserTab]? {
        if DedicatedHelium.isEnabled {
            guard let port = await DedicatedHelium.shared.port() else { return nil }
            return await listCDPTabs(port: port).enumerated().map { index, tab in
                BrowserTab(window: 0, index: index + 1, url: tab.url, title: tab.title,
                           isActive: tab.id == isolatedTabID, portID: tab.id)
            }
        }
        if let port = cdpPort {
            let tabs = await listCDPTabs(port: Self.clampedPort(port))
            if !tabs.isEmpty {
                return tabs.enumerated().map { BrowserTab(window: 0, index: $0 + 1, url: $1.url, title: $1.title, portID: $1.id) }
            }
        }
        let runner = PrecompiledBrowserAppleScriptRunner.shared
        guard Self.isBrowserRunning(named: browser) else {
            runner.whyUnread = "it is not open"
            return nil
        }
        let mayAsk = allowAppleScript && Self.isScriptable(browser)
        if !mayAsk { runner.whyUnread = allowAppleScript ? "it does not let other apps read its tabs" : "scripts are switched off" }
        var read = mayAsk ? await runner.fetchBulkTabSnapshot(browser: browser, withTitles: true) : nil
        if read == nil, let bundleID = Self.browserBundleID(browser) {
            // Its window shows the tabs too, whatever macOS says about controlling the browser.
            let shown = await BrowserWindowTabs.read(bundleID, showing: mayShow)
            if !shown.isEmpty { return shown }
        }
        if read == nil, mayAsk, again {
            try? await Task.sleep(nanoseconds: 400_000_000)
            read = await runner.fetchBulkTabSnapshot(browser: browser, withTitles: true)
        }
        guard let snap = read else { return nil }
        return BrowserTabs.list(windows: snap.windows, titles: snap.titles, activeURL: snap.activeURL, activeIndex: snap.activeIndex) {
            SensitiveSiteGuard.shared.isHiddenSite(url: $0)
        }
    }

    private nonisolated static func isScriptable(_ browser: String) -> Bool {
        ["Brave Browser", "Google Chrome", "Safari", "Arc"].contains(browser)
    }

    /// `tabs` as lines, each with its number in `list`.
    private nonisolated static func tabLines(_ tabs: [BrowserTab], of list: [BrowserTab]) -> String {
        tabs.prefix(30).compactMap { tab in
            list.firstIndex(of: tab).map { BrowserTabs.line(tab, number: $0 + 1, showsWindow: tab.window > 0) }
        }.joined(separator: "\n")
    }

    /// Open tabs in the default browser as title and address. Hidden sites are left out.
    public func openTabs(allowAppleScript: Bool, cdpPort: Int?) async -> [(title: String, url: String)] {
        let tabs = await tabsNow(browser: Self.preferredBrowserName(), allowAppleScript: allowAppleScript, cdpPort: cdpPort) ?? []
        return tabs.prefix(80).map { ($0.title, $0.url) }
    }

    /// Switches to the open tab `query` means: its number in the last list, its place, its site or its title.
    public func switchBrowserTab(
        matching query: String,
        allowAppleScript: Bool = true,
        cdpPort: Int? = nil
    ) async -> ToolExecResult {
        let browser = Self.preferredBrowserName()
        guard let tabs = await tabsNow(browser: browser, allowAppleScript: allowAppleScript, cdpPort: cdpPort, again: true, mayShow: true) else {
            return Self.tabsUnread(browser)
        }
        let target: BrowserTab
        switch BrowserTabs.pick(query, now: tabs, listed: listedTabs) {
        case .none: return ToolExecResult(ok: false, output: "No open tab matching \"\(query.prefix(60))\" in \(browser).")
        case .one(let tab): target = tab
        // Showing the wrong one costs nothing, so the first one will do.
        case .several(let several): target = several[0]
        }
        if DedicatedHelium.isEnabled {
            guard let id = target.portID, await cdpTabCommand("activate", id: id, port: cdpPort ?? 0) else {
                return ToolExecResult(ok: false, output: Self.isolatedBrowserUnavailable)
            }
            isolatedTabID = id
            return ToolExecResult(ok: true, output: "Switched tabs in \(DedicatedHelium.displayName)")
        }
        if let id = target.portID, let port = cdpPort {
            let safePort = Self.clampedPort(port)
            guard await cdpTabCommand("activate", id: id, port: safePort) else {
                return ToolExecResult(ok: false, output: "Failed to focus matching tab in \(browser)")
            }
            let serving = await resolveCDPBrowserName(port: safePort, fallback: browser)
            Self.activateRunningBrowser(named: serving)
            return ToolExecResult(ok: true, output: "Switched to tab \"\(target.title.prefix(60))\" in \(serving)")
        }
        if target.isFromWindow, let bundleID = Self.browserBundleID(browser) {
            let isShown = await BrowserWindowTabs.select(target, in: bundleID) == .done
            return ToolExecResult(ok: isShown, output: isShown ? "Switched to tab \"\(target.title.prefix(60))\" in \(browser)" : "Failed to focus matching tab in \(browser)")
        }
        let ok = await PrecompiledBrowserAppleScriptRunner.shared.focusTab(
            browser: browser,
            windowIndex: target.window,
            tabIndex: target.index,
            targetURL: target.url,
            keepPath: true,
            activateBrowser: true
        )
        return ToolExecResult(
            ok: ok,
            output: ok ? "Switched to tab \(Self.sanitizedTabURL(target.url)) in \(browser)" : "Failed to focus matching tab in \(browser)"
        )
    }

    /// Closes the open tab `query` means: its number in the last list, its place, its site or its title. When several
    /// fit it closes none and says which ones they are, as a closed tab can take unsent text with it.
    public func closeBrowserTabMatching(
        query: String,
        allowAppleScript: Bool = true,
        cdpPort: Int? = nil
    ) async -> ToolExecResult {
        let browser = Self.preferredBrowserName()
        guard let tabs = await tabsNow(browser: browser, allowAppleScript: allowAppleScript, cdpPort: cdpPort, again: true, mayShow: true) else {
            return Self.tabsUnread(browser)
        }
        if let all = BrowserTabs.pickAll(query, now: tabs), !all.isEmpty {
            var results: [ToolExecResult] = []
            for tab in all { results.append(await close(tab, browser: browser, cdpPort: cdpPort)) }
            return ToolExecResult(ok: results.allSatisfy(\.ok), output: results.map(\.output).joined(separator: "\n"))
        }
        let site = query.contains("://") ? URL(string: query)?.host ?? query : query
        var pick = BrowserTabs.pick(query, now: tabs, listed: listedTabs)
        if pick == .none, site != query { pick = BrowserTabs.pick(site, now: tabs, listed: listedTabs) }
        switch pick {
        case .none:
            return ToolExecResult(ok: false, output: "No open tab matching \"\(query.prefix(60))\" found in \(browser).")
        case .several(let several):
            listedTabs = tabs
            return ToolExecResult(ok: false, output: "\(several.count) open tabs match, none closed. Send `close_tab` again with the number of the one that is meant as `target`, or 'all \(query.prefix(40))' for every one:\n" + Self.tabLines(several, of: tabs))
        case .one(let tab):
            return await close(tab, browser: browser, cdpPort: cdpPort)
        }
    }

    private func close(_ tab: BrowserTab, browser: String, cdpPort: Int?) async -> ToolExecResult {
        let closed: Bool
        if DedicatedHelium.isEnabled {
            guard let id = tab.portID, await cdpTabCommand("close", id: id, port: cdpPort ?? 0) else {
                return ToolExecResult(ok: false, output: Self.isolatedBrowserUnavailable)
            }
            if isolatedTabID == id { isolatedTabID = nil }
            return ToolExecResult(ok: true, output: "Closed tab in \(DedicatedHelium.displayName)")
        }
        if let id = tab.portID, let port = cdpPort {
            let safePort = Self.clampedPort(port)
            closed = await cdpTabCommand("close", id: id, port: safePort)
            if closed { evictPooledCDPSocket(port: safePort, tabID: id) }
        } else if tab.isFromWindow, let bundleID = Self.browserBundleID(browser) {
            switch await BrowserWindowTabs.close(tab, in: bundleID) {
            case .done: return ToolExecResult(ok: true, output: "Closed tab \"\(tab.title.prefix(60))\" in \(browser)")
            case .stillOpen: return ToolExecResult(ok: false, output: "Pressed close on \"\(tab.title.prefix(60))\", but the tab is still open. The page may be asking whether to leave.")
            case .notFound: return ToolExecResult(ok: false, output: "Failed to close tab in \(browser)")
            }
        } else {
            closed = await PrecompiledBrowserAppleScriptRunner.shared.closeTab(browser: browser, windowIndex: tab.window, tabIndex: tab.index)
        }
        let name = tab.title.isEmpty ? Self.sanitizedTabURL(tab.url) : "\"\(tab.title.prefix(60))\" (\(Self.sanitizedTabURL(tab.url)))"
        return ToolExecResult(ok: closed, output: closed ? "Closed tab \(name) in \(browser)" : "Failed to close tab in \(browser)")
    }

    /// Asks the debugging port to show or close one tab.
    private func cdpTabCommand(_ command: String, id: String, port: Int) async -> Bool {
        guard let port = await browserPort(port), Self.isValidCDPTabID(id),
              let url = URL(string: "http://127.0.0.1:\(port)/json/\(command)/\(id)"),
              let (_, response) = try? await session.data(from: url), let http = response as? HTTPURLResponse else { return false }
        return (200..<300).contains(http.statusCode)
    }

    /// Closes an open browser tab matching a website's exact domain (CDP fast-path or timeout-bounded AppleScript).
    /// `onlyOther`: "the other X tab", so the one in front stays and a single other one has to fit.
    public func closeBrowserTab(
        matchingURL raw: String,
        onlyOther: Bool = false,
        allowAppleScript: Bool = true,
        cdpPort: Int? = nil
    ) async -> ToolExecResult {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        let normalized = trimmed.contains("://") ? trimmed : "https://\(trimmed)"
        guard let url = URL(string: normalized),
              let rawHost = url.host?.lowercased(), !rawHost.isEmpty else {
            return ToolExecResult(ok: false, output: "Invalid URL for tab close: \(raw)")
        }
        let cleanHost = rawHost.hasPrefix("www.") ? String(rawHost.dropFirst(4)) : rawHost
        let browser = Self.preferredBrowserName()

        if onlyOther {
            let tabs = await tabsNow(browser: browser, allowAppleScript: allowAppleScript, cdpPort: cdpPort, mayShow: true) ?? []
            let others = tabs.filter { !$0.isActive && BrowserTabs.isOn($0, site: cleanHost) }
            guard others.count == 1, tabs.contains(where: \.isActive) else {
                return ToolExecResult(ok: false, output: "\(others.count) other \(cleanHost) tabs in \(browser)")
            }
            return await close(others[0], browser: browser, cdpPort: cdpPort)
        }

        if DedicatedHelium.isEnabled {
            guard let tabs = await tabsNow(browser: browser, allowAppleScript: false, cdpPort: cdpPort),
                  let tab = tabs.first(where: { BrowserTabs.isOn($0, site: cleanHost) }) else {
                return ToolExecResult(ok: false, output: "No open \(cleanHost) tab in \(DedicatedHelium.displayName)")
            }
            return await close(tab, browser: browser, cdpPort: cdpPort)
        }
        // Fast-path 1: Loopback CDP tab close (~3 ms)
        if let port = cdpPort {
            let safePort = Self.clampedPort(port)
            let tabs = await listCDPTabs(port: safePort)
            if let match = tabs.first(where: { Self.tabURLMatchesHost($0.url, targetHost: cleanHost) }),
               Self.isValidCDPTabID(match.id),
               let closeURL = URL(string: "http://127.0.0.1:\(safePort)/json/close/\(match.id)") {
                if let (_, resp) = try? await session.data(from: closeURL),
                   let http = resp as? HTTPURLResponse,
                   (200..<300).contains(http.statusCode) {
                    evictPooledCDPSocket(port: safePort, tabID: match.id)
                    let cdpBrowser = await resolveCDPBrowserName(port: safePort, fallback: browser)
                    return ToolExecResult(ok: true, output: "Closed \(cleanHost) tab in \(cdpBrowser)")
                }
            }
        }

        // Fast-path 2: Bulk precompiled NSAppleScript tab scan + exact-hostname close (~8 ms, zero process fork)
        if allowAppleScript, Self.isBrowserRunning(named: browser), Self.isScriptable(browser),
           let snap = await PrecompiledBrowserAppleScriptRunner.shared.fetchBulkTabSnapshot(browser: browser) {
            for (wZeroIdx, tabs) in snap.windows.enumerated() {
                for tZeroIdx in stride(from: tabs.count - 1, through: 0, by: -1) {
                    if Self.tabURLMatchesHost(tabs[tZeroIdx], targetHost: cleanHost) {
                        let closed = await PrecompiledBrowserAppleScriptRunner.shared.closeTab(
                            browser: browser,
                            windowIndex: wZeroIdx + 1,
                            tabIndex: tZeroIdx + 1
                        )
                        return ToolExecResult(
                            ok: closed,
                            output: closed ? "Closed \(cleanHost) tab in \(browser)" : "No open \(cleanHost) tab found in \(browser)"
                        )
                    }
                }
            }
            return ToolExecResult(ok: false, output: "No open \(cleanHost) tab found in \(browser)")
        }
        // The browser could not be asked: its window shows the tabs too. Which of several is meant, the model finds out.
        if let bundleID = Self.browserBundleID(browser) {
            let shown = await BrowserWindowTabs.read(bundleID, showing: true).filter { BrowserTabs.isOn($0, site: cleanHost) }
            if shown.count == 1 { return await close(shown[0], browser: browser, cdpPort: nil) }
        }
        return ToolExecResult(ok: false, output: "No open \(cleanHost) tab found in \(browser)")
    }

    private nonisolated static func browserBundleID(_ browser: String) -> String? {
        switch browser {
        case "Brave Browser": "com.brave.Browser"
        case "Google Chrome": "com.google.Chrome"
        case "Safari": "com.apple.Safari"
        case "Arc": "company.thebrowser.Browser"
        case "Microsoft Edge": "com.microsoft.edgemac"
        case "Firefox": "org.mozilla.firefox"
        case "Orion": "com.kagi.kagimacOS"
        default: nil
        }
    }

    private nonisolated static func isBrowserRunning(named browser: String) -> Bool {
        if let bid = browserBundleID(browser) {
            return !NSRunningApplication.runningApplications(withBundleIdentifier: bid).isEmpty
        }
        return NSWorkspace.shared.runningApplications.contains {
            $0.localizedName == browser
                || canonicalSupportedBrowserName(appName: $0.localizedName, bundleID: $0.bundleIdentifier) == browser
        }
    }

    private nonisolated static func activateRunningBrowser(named browserName: String) {
        for app in NSWorkspace.shared.runningApplications {
            if app.localizedName == browserName
                || canonicalSupportedBrowserName(appName: app.localizedName, bundleID: app.bundleIdentifier) == browserName {
                app.activate()
                break
            }
        }
    }

    /// Identifies which browser actually serves loopback CDP `port` via `/json/version` (15 s cache),
    /// falling back gracefully to a running Chromium browser or `fallback`.
    private func resolveCDPBrowserName(port: Int, fallback: String) async -> String {
        let safePort = Self.clampedPort(port)
        let now = CFAbsoluteTimeGetCurrent()
        if let cached = cdpBrowserCache[safePort], now < cached.expiresAt {
            return cached.name
        }
        let chromiumOrder = ["Brave Browser", "Google Chrome", "Arc", "Microsoft Edge"]
        var resolved: String? = nil
        if let versionURL = URL(string: "http://127.0.0.1:\(safePort)/json/version"),
           let (data, resp) = try? await session.data(from: versionURL),
           let http = resp as? HTTPURLResponse,
           (200..<300).contains(http.statusCode),
           let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
            let browserField = (obj["Browser"] as? String ?? "").lowercased()
            let uaField = (obj["User-Agent"] as? String ?? "").lowercased()
            let combined = "\(browserField) \(uaField)"
            if combined.contains("brave") {
                resolved = "Brave Browser"
            } else if combined.contains("edg/") || combined.contains("edge") {
                resolved = "Microsoft Edge"
            } else if combined.contains("arc/") || browserField.hasPrefix("arc ") || browserField == "arc" {
                resolved = "Arc"
            } else if combined.contains("chrome") || combined.contains("chromium") {
                // Brave and Arc often mask their CDP Browser/User-Agent strings as Chrome;
                // prefer `fallback` if it is a running Chromium browser, else the first running Chromium browser.
                if chromiumOrder.contains(fallback) && Self.isBrowserRunning(named: fallback) {
                    resolved = fallback
                } else {
                    resolved = chromiumOrder.first(where: { Self.isBrowserRunning(named: $0) }) ?? "Google Chrome"
                }
            }
        }
        let finalName = resolved
            ?? (chromiumOrder.contains(fallback) && Self.isBrowserRunning(named: fallback) ? fallback : nil)
            ?? chromiumOrder.first(where: { Self.isBrowserRunning(named: $0) })
            ?? fallback
        cdpBrowserCache[safePort] = (finalName, now + 15.0)
        return finalName
    }

    private func activateOrNavigateCDPTab(
        matchingHost cleanHost: String,
        targetURL: String,
        keepExistingPathIfRoot: Bool,
        port: Int,
        fallbackBrowserName: String,
        activateBrowser: Bool
    ) async -> (navigated: Bool, browserName: String)? {
        let safePort = Self.clampedPort(port)
        let tabs = await listCDPTabs(port: safePort)
        guard let match = tabs.first(where: { Self.tabURLMatchesHost($0.url, targetHost: cleanHost) }),
              Self.isValidCDPTabID(match.id),
              let activateURL = URL(string: "http://127.0.0.1:\(safePort)/json/activate/\(match.id)") else {
            return nil
        }

        let needsNavigate = !keepExistingPathIfRoot && match.url != targetURL
        var didNavigate = false
        if needsNavigate {
            let navResp = await sendCDPCommand(
                method: "Page.navigate",
                params: ["url": targetURL],
                port: safePort,
                tabID: match.id,
                timeoutSeconds: 2.5
            )
            guard navResp.ok else { return nil }
            didNavigate = true
        }

        do {
            let (_, resp) = try await session.data(from: activateURL)
            guard let http = resp as? HTTPURLResponse, (200..<300).contains(http.statusCode) else { return nil }
            let servingBrowser = await resolveCDPBrowserName(port: safePort, fallback: fallbackBrowserName)
            if activateBrowser {
                Self.activateRunningBrowser(named: servingBrowser)
            }
            return (didNavigate, servingBrowser)
        } catch {
            return nil
        }
    }

    private enum TabReuseOutcome: Sendable {
        case miss
        case focusedOrNavigatedSameHost
        case replacedDisposableTab
    }

    /// Exact normalized hostname match (strips optional leading `www.` or `m.` —
    /// prevents `"google.com"` from hijacking `"mail.google.com"` / `"docs.google.com"` and `"x.com"` from `"netflix.com"`).
    public nonisolated static func tabURLMatchesHost(_ rawURL: String, targetHost: String) -> Bool {
        func normalizeHost(_ host: String) -> String {
            var low = host.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            if low.hasPrefix("www.") {
                let rest = low.dropFirst(4)
                if rest.contains(".") { low = String(rest) }
            } else if low.hasPrefix("m.") {
                let rest = low.dropFirst(2)
                if rest.contains(".") { low = String(rest) }
            }
            return low
        }
        let normTarget = normalizeHost(targetHost)
        guard !normTarget.isEmpty,
              let url = URL(string: rawURL.trimmingCharacters(in: .whitespacesAndNewlines)),
              let rawHost = url.host,
              !rawHost.isEmpty else {
            return false
        }
        return normalizeHost(rawHost) == normTarget
    }

    /// True for search-results pages and blank New Tab pages that `open_url` should navigate in place
    /// instead of leaving behind an orphaned Google Search / blank tab.
    public nonisolated static func isDisposableBrowserTabURL(_ rawURL: String) -> Bool {
        let low = rawURL.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if low.isEmpty { return true }
        let blankPrefixes = ["chrome://newtab", "brave://newtab", "about:blank", "favorites://", "arc://newtab"]
        if blankPrefixes.contains(where: { low.hasPrefix($0) }) { return true }
        let searchMarkers = ["google.com/search", "bing.com/search", "duckduckgo.com/?q=", "search.brave.com/search"]
        return searchMarkers.contains(where: { low.contains($0) })
    }

    private func focusOrReuseExistingTab(
        browser: String,
        host: String,
        targetURL: String,
        keepExistingPathIfRoot: Bool,
        activateBrowser: Bool
    ) async -> TabReuseOutcome {
        // Bulk 1-IPC `URL of every tab of every window` via precompiled NSAppleScript on serial queue,
        // pure-Swift exact hostname boundary matching, then O(1) out-of-band AppleEvent subroutine call!
        guard let snap = await PrecompiledBrowserAppleScriptRunner.shared.fetchBulkTabSnapshot(browser: browser),
              !snap.windows.isEmpty else {
            return .miss
        }

        // 1. Always check the FRONT window (window 1) first so multi-window users stay in the window they're looking at!
        if let frontTabs = snap.windows.first {
            for (tZeroIdx, tabURL) in frontTabs.enumerated() {
                if Self.tabURLMatchesHost(tabURL, targetHost: host) {
                    let ok = await PrecompiledBrowserAppleScriptRunner.shared.focusTab(
                        browser: browser,
                        windowIndex: 1,
                        tabIndex: tZeroIdx + 1,
                        targetURL: targetURL,
                        keepPath: keepExistingPathIfRoot,
                        activateBrowser: activateBrowser
                    )
                    return ok ? .focusedOrNavigatedSameHost : .miss
                }
            }
        }

        // 2. If the front window's active tab is a blank New Tab or search page, navigate it in place
        // instead of jumping away to a different background browser window!
        if Self.isDisposableBrowserTabURL(snap.activeURL) {
            let ok = await PrecompiledBrowserAppleScriptRunner.shared.replaceActiveTab(
                browser: browser,
                targetURL: targetURL,
                activateBrowser: activateBrowser
            )
            return ok ? .replacedDisposableTab : .miss
        }

        // 3. If the user is ALREADY actively inside this browser, stay in their front window (open a new tab there
        // via `openNewTabInExistingWindow`) instead of silently opening/focusing a tab in a different browser window!
        let frontAppName = NSWorkspace.shared.frontmostApplication?.localizedName ?? ""
        if frontAppName.caseInsensitiveCompare(browser) == .orderedSame {
            return .miss
        }

        // 4. Otherwise (browser was in the background), reuse a matching tab in any other open window.
        for wZeroIdx in 1..<snap.windows.count {
            for (tZeroIdx, tabURL) in snap.windows[wZeroIdx].enumerated() {
                if Self.tabURLMatchesHost(tabURL, targetHost: host) {
                    let ok = await PrecompiledBrowserAppleScriptRunner.shared.focusTab(
                        browser: browser,
                        windowIndex: wZeroIdx + 1,
                        tabIndex: tZeroIdx + 1,
                        targetURL: targetURL,
                        keepPath: keepExistingPathIfRoot,
                        activateBrowser: activateBrowser
                    )
                    return ok ? .focusedOrNavigatedSameHost : .miss
                }
            }
        }
        return .miss
    }

    @MainActor
    public func setClipboard(_ text: String) -> ToolExecResult {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
        return ToolExecResult(ok: true, output: "Copied \(text.count) chars to clipboard")
    }

    @MainActor
    public func getClipboard() -> String {
        String((NSPasteboard.general.string(forType: .string) ?? "").prefix(2000))
    }

    /// C6 Privacy Guard: strictly detects concealed / transient / auto-generated / 1Password pasteboard markers
    /// so password-manager secrets are NEVER read or forwarded!
    public nonisolated static func isPasteboardConcealed(_ types: [NSPasteboard.PasteboardType]) -> Bool {
        let forbiddenExact: Set<String> = [
            "org.nspasteboard.concealedtype",
            "org.nspasteboard.transienttype",
            "org.nspasteboard.autogeneratedtype",
            "com.agilebits.onepassword"
        ]
        for t in types {
            let low = t.rawValue.lowercased()
            if forbiddenExact.contains(low) || low.contains("onepassword") || low.contains("concealedtype") {
                return true
            }
        }
        return false
    }

    /// C6: On-demand safe clipboard read — strictly skips concealed/password-manager items and redacts secrets.
    @MainActor
    public func getClipboardIfSafe() -> String? {
        let pb = NSPasteboard.general
        guard !Self.isPasteboardConcealed(pb.types ?? []) else { return nil }
        guard let raw = pb.string(forType: .string) else { return nil }
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }
        return String(PrivacyRedactor.redactText(trimmed).prefix(2000))
    }

    /// C6: On-demand Finder selected file/folder paths (only called when Finder is frontmost and user mentions files/selection).
    public func getFinderSelectedPaths() async -> [String] {
        let script = """
        with timeout of 2 seconds
            tell application "Finder"
                set sel to selection
                set outList to {}
                repeat with itemRef in sel
                    try
                        set end of outList to POSIX path of (itemRef as alias)
                    end try
                end repeat
                set AppleScript's text item delimiters to linefeed
                return outList as text
            end tell
        end timeout
        """
        let res = await runAppleScript(script, timeoutSeconds: 2.5, sanitizedEnvironment: true)
        guard res.ok, !res.output.isEmpty, res.output != "OK" else { return [] }
        return res.output
            .split(separator: "\n", omittingEmptySubsequences: true)
            .map { PrivacyRedactor.redactText(String($0).trimmingCharacters(in: .whitespacesAndNewlines)) }
            .filter { !$0.isEmpty }
            .prefix(12)
            .map { $0 }
    }

    // MARK: - AppleScript & Sanitized Shell (Timeout + Output Capped, No RC Secret Inheritance)

    public func runAppleScript(
        _ script: String,
        arguments: [String] = [],
        timeoutSeconds: Double = 8.0,
        sanitizedEnvironment: Bool = true,
        mayGoOn: Bool = false
    ) async -> ToolExecResult {
        var args = ["-e", script]
        if !arguments.isEmpty {
            args.append("--")
            args.append(contentsOf: arguments)
        }
        return await runProcess(
            executable: "/usr/bin/osascript",
            arguments: args,
            timeoutSeconds: timeoutSeconds,
            sanitizedEnvironment: sanitizedEnvironment,
            mayGoOn: mayGoOn
        )
    }

    /// Runs `/bin/zsh -f -c` (`-f` skips ~/.zshrc & ~/.zprofile so user API/cloud env secrets are NEVER inherited).
    /// `mayGoOn`: after the time it is not stopped, and the result says that it is `stillRunning`.
    public func runShell(_ command: String, timeoutSeconds: Double = 15.0, mayGoOn: Bool = false) async -> ToolExecResult {
        await runProcess(
            executable: "/bin/zsh",
            arguments: ["-f", "-c", command],
            timeoutSeconds: timeoutSeconds,
            sanitizedEnvironment: true,
            mayGoOn: mayGoOn
        )
    }

    private nonisolated func runProcess(
        executable: String,
        arguments: [String],
        timeoutSeconds: Double,
        sanitizedEnvironment: Bool = false,
        mayGoOn: Bool = false
    ) async -> ToolExecResult {
        // System tools come first, so a read-only command name always runs the system's own binary; Homebrew's tools are
        // still found after them.
        let environment = sanitizedEnvironment ? [
            "PATH": "/usr/bin:/bin:/usr/sbin:/sbin:/opt/homebrew/bin:/usr/local/bin",
            "HOME": FileManager.default.homeDirectoryForCurrentUser.path,
            "LANG": "en_US.UTF-8",
            "TERM": "dumb"
        ] : nil
        let result = await CommandRun.run(executable, arguments, environment: environment, limitSeconds: timeoutSeconds)
        guard let command = result.stillRunning, !mayGoOn || Task.isCancelled else { return result }
        command.stop()
        return ToolExecResult(ok: false, output: Task.isCancelled ? "Command cancelled" : "Timed out after \(Int(timeoutSeconds))s")
    }

    // MARK: - Hardened Chrome / Arc / Brave CDP Bridge

    public struct CDPTab: Sendable, Decodable {
        public let id: String
        public let title: String
        public let url: String
        public let type: String
        public let webSocketDebuggerUrl: String?
    }

    private nonisolated static func clampedPort(_ port: Int) -> Int {
        min(max(port, 1024), 65535)
    }

    public nonisolated static func isValidLocalCDPWebSocketURL(_ url: URL, expectedPort: Int) -> Bool {
        guard url.scheme?.lowercased() == "ws",
              let host = url.host?.lowercased(),
              host == "127.0.0.1" || host == "localhost" || host == "::1",
              url.port == clampedPort(expectedPort),
              url.path.hasPrefix("/devtools/page/") else {
            return false
        }
        return true
    }

    /// Strip query strings & fragments from tab URLs so OAuth codes / magic links never leak to the LLM.
    public nonisolated static func sanitizedTabURL(_ raw: String) -> String {
        guard var comps = URLComponents(string: raw) else {
            return String(raw.prefix(60))
        }
        comps.query = nil
        comps.fragment = nil
        comps.user = nil
        comps.password = nil
        return String((comps.string ?? raw).prefix(70))
    }

    private func browserPort(_ port: Int) async -> Int? {
        if DedicatedHelium.isEnabled { return await DedicatedHelium.shared.port() }
        return Self.clampedPort(port)
    }

    public func listCDPTabs(port: Int = 9222) async -> [CDPTab] {
        guard let safePort = await browserPort(port) else { return [] }
        guard let url = URL(string: "http://127.0.0.1:\(safePort)/json") else { return [] }
        do {
            let (data, response) = try await session.data(from: url)
            let status = (response as? HTTPURLResponse)?.statusCode ?? 0
            guard (200..<300).contains(status) else { return [] }
            let tabs = try JSONDecoder().decode([CDPTab].self, from: data)
            // Bank, payment and password manager tabs (and sites the user hides) are never listed or read.
            return tabs.filter { $0.type == "page" && !SensitiveSiteGuard.shared.isHiddenSite(url: $0.url) }
        } catch {
            return []
        }
    }

    public func cdpSummary(port: Int = 9222) async -> String? {
        guard let safePort = await browserPort(port) else { return nil }
        let tabs = await listCDPTabs(port: safePort)
        guard !tabs.isEmpty else { return nil }
        let lines = tabs.prefix(12).enumerated().map { idx, t in
            "  Tab \(idx + 1): \"\(t.title.prefix(50))\" (\(Self.sanitizedTabURL(t.url)))"
        }
        let label = DedicatedHelium.isEnabled ? DedicatedHelium.displayName : "Browser CDP"
        return "\(label) tabs:\n" + lines.joined(separator: "\n")
    }

    /// Select the most relevant active browser page tab (matching focused window title if available,
    /// then preferring real HTTP(S) web pages over `devtools://` or `chrome-extension://` tabs).
    public nonisolated static func selectBestCDPTab(
        from tabs: [CDPTab],
        expectedPort: Int,
        preferredTitle: String? = nil
    ) -> CDPTab? {
        let validPages = tabs.filter { tab in
            guard tab.type == "page",
                  let wsRaw = tab.webSocketDebuggerUrl,
                  let wsURL = URL(string: wsRaw),
                  isValidLocalCDPWebSocketURL(wsURL, expectedPort: expectedPort) else {
                return false
            }
            return true
        }
        guard !validPages.isEmpty else { return nil }

        if let pref = preferredTitle?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased(), !pref.isEmpty {
            if let exact = validPages.first(where: { !$0.title.isEmpty && $0.title.lowercased() == pref }) {
                return exact
            }
            if let matched = validPages.first(where: {
                let t = $0.title.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
                return !t.isEmpty && (pref.contains(t) || t.contains(pref))
            }) {
                return matched
            }
        }

        if let webTab = validPages.first(where: { tab in
            let low = tab.url.lowercased()
            return low.hasPrefix("https://") || low.hasPrefix("http://")
        }) {
            return webTab
        }
        return validPages.first
    }

    /// Match a CDP WebSocket JSON-RPC response strictly by `id` (returning `nil` for unsolicited CDP events).
    public nonisolated static func extractCDPResponse(
        from rawText: String,
        expectedID: Int,
        maxOutputChars: Int = 3000
    ) -> (ok: Bool, output: String)? {
        guard let data = rawText.data(using: .utf8),
              let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let msgID = (obj["id"] as? NSNumber)?.intValue,
              msgID == expectedID else {
            return nil
        }
        if let errObj = obj["error"] as? [String: Any] {
            let msg = (errObj["message"] as? String) ?? String(rawText.prefix(500))
            return (false, "CDP error: \(msg)")
        }
        if let resObj = obj["result"] as? [String: Any],
           let exc = resObj["exceptionDetails"] as? [String: Any] {
            let excText = (exc["text"] as? String) ?? String(rawText.prefix(500))
            return (false, "JS exception: \(excText)")
        }
        let capped = max(256, maxOutputChars)
        return (true, rawText.count > capped ? String(rawText.prefix(capped)) : rawText)
    }

    private struct CDPEvalOutcome: Sendable {
        let result: ToolExecResult?
        let keepAlive: Bool
        /// The browser has the request, so it may have been carried out even without an answer.
        var sent = true
    }

    private nonisolated static func runCDPWebSocketEval(
        taskBox: SendableBox<URLSessionWebSocketTask>,
        payloadString: String,
        expectedID: Int,
        timeoutSeconds: Double = 3.0,
        maxOutputChars: Int = 3000,
        closeOnExit: Bool = true,
        alreadyResumed: Bool = false
    ) async -> CDPEvalOutcome {
        // Default URLSessionWebSocketTask max message size is 1 MB; allow up to 8 MB for base64 viewport screenshots.
        taskBox.value.maximumMessageSize = max(taskBox.value.maximumMessageSize, 8 * 1024 * 1024)
        let timedOut = AtomicFlag()
        if !alreadyResumed {
            taskBox.value.resume()
        }
        defer {
            if closeOnExit {
                taskBox.value.cancel(with: .normalClosure, reason: nil)
            }
        }

        return await withTaskGroup(of: CDPEvalOutcome?.self) { group in
            group.addTask {
                var sent = false
                do {
                    try await taskBox.value.send(.string(payloadString))
                    sent = true
                    while !Task.isCancelled {
                        let msg = try await taskBox.value.receive()
                        let rawText: String
                        switch msg {
                        case .string(let s):
                            rawText = s
                        case .data(let d):
                            rawText = String(decoding: d, as: UTF8.self)
                        @unknown default:
                            continue
                        }
                        if let matched = Self.extractCDPResponse(
                            from: rawText,
                            expectedID: expectedID,
                            maxOutputChars: maxOutputChars
                        ) {
                            return CDPEvalOutcome(
                                result: ToolExecResult(ok: matched.ok, output: matched.output),
                                keepAlive: !closeOnExit
                            )
                        }
                    }
                } catch {
                    if timedOut.isSet() {
                        return CDPEvalOutcome(
                            result: ToolExecResult(ok: false, output: "CDP eval timed out after \(Int(timeoutSeconds))s"),
                            keepAlive: false
                        )
                    }
                    return CDPEvalOutcome(result: nil, keepAlive: false, sent: sent)
                }
                return CDPEvalOutcome(result: nil, keepAlive: false, sent: sent)
            }
            group.addTask {
                try? await Task.sleep(nanoseconds: UInt64(timeoutSeconds * 1_000_000_000))
                guard !Task.isCancelled else { return nil }
                timedOut.setTrue()
                taskBox.value.cancel(with: .goingAway, reason: nil)
                return CDPEvalOutcome(
                    result: ToolExecResult(ok: false, output: "CDP eval timed out after \(Int(timeoutSeconds))s"),
                    keepAlive: false
                )
            }

            while let next = await group.next() {
                if let outcome = next {
                    group.cancelAll()
                    return outcome
                }
            }
            group.cancelAll()
            return CDPEvalOutcome(result: nil, keepAlive: false)
        }
    }

    private func pruneExpiredCDPSockets() {
        let now = CFAbsoluteTimeGetCurrent()
        var expiredKeys: [CDPPoolKey] = []
        for (key, entry) in cdpSocketPool {
            if (now - entry.lastUsedAt) >= Self.cdpSocketIdleTimeoutSeconds
                || entry.task.state == .canceling
                || entry.task.state == .completed {
                expiredKeys.append(key)
            }
        }
        for key in expiredKeys {
            if let removed = cdpSocketPool.removeValue(forKey: key) {
                removed.task.cancel(with: .normalClosure, reason: nil)
            }
        }
        if cdpSocketPool.isEmpty {
            cdpIdleSweepTask?.cancel()
            cdpIdleSweepTask = nil
        }
    }

    private func scheduleCDPIdleSweepIfNeeded() {
        guard !cdpSocketPool.isEmpty, cdpIdleSweepTask == nil else { return }
        cdpIdleSweepTask = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 31_000_000_000)
                guard !Task.isCancelled, let self else { break }
                let hasRemaining = await self.sweepCDPPoolAndCheckRemaining()
                if !hasRemaining { break }
            }
        }
    }

    private func sweepCDPPoolAndCheckRemaining() -> Bool {
        pruneExpiredCDPSockets()
        if cdpSocketPool.isEmpty {
            cdpIdleSweepTask = nil
            return false
        }
        return true
    }

    private func evictPooledCDPSocket(port: Int, tabID: String) {
        let key = CDPPoolKey(port: port, tabID: tabID)
        if let removed = cdpSocketPool.removeValue(forKey: key) {
            removed.task.cancel(with: .normalClosure, reason: nil)
        }
        if cdpSocketPool.isEmpty {
            cdpIdleSweepTask?.cancel()
            cdpIdleSweepTask = nil
        }
    }

    private func returnPooledCDPSocket(key: CDPPoolKey, tab: CDPTab, wsURL: URL, task: URLSessionWebSocketTask) {
        guard task.state == .running else {
            task.cancel(with: .goingAway, reason: nil)
            return
        }
        if let displaced = cdpSocketPool.removeValue(forKey: key), displaced.task !== task {
            displaced.task.cancel(with: .normalClosure, reason: nil)
        }
        if cdpSocketPool.count >= Self.cdpSocketPoolMaxEntries,
           let oldestKey = cdpSocketPool.min(by: { $0.value.lastUsedAt < $1.value.lastUsedAt })?.key,
           let evicted = cdpSocketPool.removeValue(forKey: oldestKey) {
            evicted.task.cancel(with: .normalClosure, reason: nil)
        }
        cdpSocketPool[key] = PooledCDPWebSocket(tab: tab, wsURL: wsURL, task: task, lastUsedAt: CFAbsoluteTimeGetCurrent())
        scheduleCDPIdleSweepIfNeeded()
    }

    /// Executes a CDP JSON-RPC command over a checked-out persistent WebSocket for `(port, tab.id)`,
    /// avoiding concurrent `receive()` contention and reconnecting once automatically if a pooled socket dropped.
    ///
    /// `repeatable` is false for anything that acts on the page (a click, a script that may press or send). That is
    /// never sent twice: it gets a new connection, so that a kept one that has gone stale cannot leave it in doubt,
    /// and an answer that never came is reported as such.
    private func executePooledCDPRequest(
        port: Int,
        tab: CDPTab,
        wsURL: URL,
        payloadString: String,
        expectedID: Int,
        timeoutSeconds: Double,
        maxOutputChars: Int,
        repeatable: Bool,
        allowReconnectRetry: Bool = true
    ) async -> ToolExecResult? {
        pruneExpiredCDPSockets()
        if !repeatable { evictPooledCDPSocket(port: port, tabID: tab.id) }
        let key = CDPPoolKey(port: port, tabID: tab.id)
        let task: URLSessionWebSocketTask
        let wasReused: Bool

        if let existing = cdpSocketPool.removeValue(forKey: key),
           existing.wsURL == wsURL,
           existing.task.state == .running {
            task = existing.task
            wasReused = true
        } else {
            task = session.webSocketTask(with: wsURL)
            task.maximumMessageSize = max(task.maximumMessageSize, 8 * 1024 * 1024)
            task.resume()
            wasReused = false
        }

        let taskBox = SendableBox(task)
        let outcome = await Self.runCDPWebSocketEval(
            taskBox: taskBox,
            payloadString: payloadString,
            expectedID: expectedID,
            timeoutSeconds: timeoutSeconds,
            maxOutputChars: maxOutputChars,
            closeOnExit: false,
            alreadyResumed: true
        )
        if outcome.keepAlive && taskBox.value.state == .running && !Task.isCancelled {
            returnPooledCDPSocket(key: key, tab: tab, wsURL: wsURL, task: taskBox.value)
            return outcome.result
        }

        taskBox.value.cancel(with: .goingAway, reason: nil)
        if !repeatable && outcome.sent {
            return ToolExecResult(ok: false, output: "The browser did not answer: \(PressCheck.uncertainNote)")
        }
        if wasReused && allowReconnectRetry && outcome.result == nil && !Task.isCancelled {
            return await executePooledCDPRequest(
                port: port,
                tab: tab,
                wsURL: wsURL,
                payloadString: payloadString,
                expectedID: expectedID,
                timeoutSeconds: timeoutSeconds,
                maxOutputChars: maxOutputChars,
                repeatable: repeatable,
                allowReconnectRetry: false
            )
        }
        return outcome.result
    }

    /// Evaluate JavaScript in the active browser tab via validated loopback CDP WebSocket
    /// (with active-tab matching, strict JSON-RPC `id` filtering, 3s timeout, and optional AppleScript fallback).
    /// Unless the script `onlyReads`, it is run at most once.
    public func browserEvalJS(
        _ js: String,
        port: Int = 9222,
        allowAppleScriptFallback: Bool = false,
        preferredWindowTitle: String? = nil,
        onlyReads: Bool = false
    ) async -> ToolExecResult {
        guard !js.contains("\0") else {
            return ToolExecResult(ok: false, output: "Blocked JS containing NUL byte")
        }

        guard let safePort = await browserPort(port) else { return ToolExecResult(ok: false, output: Self.isolatedBrowserUnavailable) }
        let tabs = await listCDPTabs(port: safePort)
        let selected: CDPTab?
        if DedicatedHelium.isEnabled, let isolatedTabID {
            selected = tabs.first { $0.id == isolatedTabID }
        } else {
            selected = Self.selectBestCDPTab(from: tabs, expectedPort: safePort, preferredTitle: preferredWindowTitle)
        }
        if let targetTab = selected,
           let wsRaw = targetTab.webSocketDebuggerUrl,
           let wsURL = URL(string: wsRaw) {
            nextCDPRequestID = (nextCDPRequestID % 900_000) + 1
            let reqID = nextCDPRequestID
            let payload: [String: Any] = [
                "id": reqID,
                "method": "Runtime.evaluate",
                "params": ["expression": js, "returnByValue": true, "awaitPromise": true]
            ]
            if let data = try? JSONSerialization.data(withJSONObject: payload),
               let str = String(data: data, encoding: .utf8) {
                if let res = await executePooledCDPRequest(
                    port: safePort,
                    tab: targetTab,
                    wsURL: wsURL,
                    payloadString: str,
                    expectedID: reqID,
                    timeoutSeconds: 3.0,
                    maxOutputChars: 3000,
                    repeatable: onlyReads
                ) {
                    return res
                }
            }
        }

        guard allowAppleScriptFallback, !DedicatedHelium.isEnabled else {
            return ToolExecResult(ok: false, output: "The background page is unavailable.")
        }

        // Pass `js` strictly out-of-band via `on run argv` — completely immune to AppleScript string/quote injection!
        let script = """
        on run argv
            set jsCode to item 1 of argv
            tell application "System Events" to set frontApp to name of first application process whose frontmost is true
            if frontApp is "Google Chrome" or frontApp is "Arc" or frontApp is "Brave Browser" then
                tell application frontApp to execute front window's active tab javascript jsCode
            else if frontApp is "Safari" then
                tell application "Safari" to do JavaScript jsCode in current tab of front window
            else
                error "No supported frontmost browser (or enable Chrome --remote-debugging-port=9222)"
            end if
        end run
        """
        return await runAppleScript(script, arguments: [js])
    }

    // MARK: - C13: Zero-Hijack Background CDP Worker

    /// Reading the page, taking a picture of it or loading an address twice does no harm. Input and scripts might.
    static func isRepeatableCDPMethod(_ method: String) -> Bool {
        !method.hasPrefix("Input.") && !method.hasPrefix("Runtime.")
    }

    private func sendCDPCommand(
        method: String,
        params: [String: Any],
        port: Int = 9222,
        tabID: String? = nil,
        preferredWindowTitle: String? = nil,
        timeoutSeconds: Double = 3.0
    ) async -> (ok: Bool, rawJSON: [String: Any]?, rawOutput: String, tab: CDPTab?) {
        guard let safePort = await browserPort(port) else { return (false, nil, Self.isolatedBrowserUnavailable, nil) }
        let tabID = tabID ?? (DedicatedHelium.isEnabled ? isolatedTabID : nil)
        pruneExpiredCDPSockets()

        nextCDPRequestID = (nextCDPRequestID % 900_000) + 1
        let reqID = nextCDPRequestID
        let payload: [String: Any] = [
            "id": reqID,
            "method": method,
            "params": params
        ]
        guard let data = try? JSONSerialization.data(withJSONObject: payload),
              let str = String(data: data, encoding: .utf8) else {
            return (false, nil, "Failed to encode CDP command", nil)
        }

        // Fast-path: reuse cached WebSocket target metadata for an explicit `tabID` without an extra `/json` GET.
        if !DedicatedHelium.isEnabled, let tabID, !tabID.isEmpty,
           let pooled = cdpSocketPool[CDPPoolKey(port: safePort, tabID: tabID)],
           pooled.task.state == .running,
           Self.isValidLocalCDPWebSocketURL(pooled.wsURL, expectedPort: safePort) {
            if let res = await executePooledCDPRequest(
                port: safePort,
                tab: pooled.tab,
                wsURL: pooled.wsURL,
                payloadString: str,
                expectedID: reqID,
                timeoutSeconds: timeoutSeconds,
                maxOutputChars: 6_000_000,
                repeatable: Self.isRepeatableCDPMethod(method)
            ) {
                let json = res.output.data(using: .utf8).flatMap { try? JSONSerialization.jsonObject(with: $0) as? [String: Any] }
                return (res.ok, json, String(res.output.prefix(3000)), pooled.tab)
            }
        }

        let tabs = await listCDPTabs(port: safePort)
        let targetTab: CDPTab?
        if let tabID, !tabID.isEmpty,
           let matched = tabs.first(where: {
               $0.id == tabID && $0.webSocketDebuggerUrl.flatMap(URL.init(string:)).map({ Self.isValidLocalCDPWebSocketURL($0, expectedPort: safePort) }) == true
           }) {
            targetTab = matched
        } else if DedicatedHelium.isEnabled && tabID != nil {
            targetTab = nil
        } else {
            targetTab = Self.selectBestCDPTab(from: tabs, expectedPort: safePort, preferredTitle: preferredWindowTitle)
        }
        guard let tab = targetTab,
              let wsRaw = tab.webSocketDebuggerUrl,
              let wsURL = URL(string: wsRaw),
              Self.isValidLocalCDPWebSocketURL(wsURL, expectedPort: safePort) else {
            return (false, nil, "No local CDP tab available", nil)
        }

        // Parse full JSON up to 6 MB (so base64 Page.captureScreenshot and DOM snapshots don't truncate mid-JSON).
        guard let res = await executePooledCDPRequest(
            port: safePort,
            tab: tab,
            wsURL: wsURL,
            payloadString: str,
            expectedID: reqID,
            timeoutSeconds: timeoutSeconds,
            maxOutputChars: 6_000_000,
            repeatable: Self.isRepeatableCDPMethod(method)
        ) else {
            return (false, nil, "CDP command failed", tab)
        }
        let json = res.output.data(using: .utf8).flatMap { try? JSONSerialization.jsonObject(with: $0) as? [String: Any] }
        return (res.ok, json, String(res.output.prefix(3000)), tab)
    }

    /// C13: Zero-hijack background browser screenshot via CDP `Page.captureScreenshot` (no focus steal!).
    public func cdpCaptureScreenshot(
        port: Int = 9222,
        tabID: String? = nil,
        preferredWindowTitle: String? = nil
    ) async -> (jpegData: Data, tabID: String, tabTitle: String)? {
        let resp = await sendCDPCommand(
            method: "Page.captureScreenshot",
            params: ["format": "jpeg", "quality": 58],
            port: port,
            tabID: tabID,
            preferredWindowTitle: preferredWindowTitle,
            timeoutSeconds: 2.5
        )
        guard resp.ok,
              let tab = resp.tab,
              let resObj = resp.rawJSON?["result"] as? [String: Any],
              let b64 = resObj["data"] as? String,
              let jpeg = Data(base64Encoded: b64) else {
            return nil
        }
        return (jpeg, tab.id, tab.title)
    }

    /// C13: Zero-hijack background browser click via CDP `Input.dispatchMouseEvent` (zero cursor movement, zero focus steal!).
    public func cdpDispatchClick(
        port: Int = 9222,
        tabID: String? = nil,
        x: Double,
        y: Double,
        doubleClick: Bool = false
    ) async -> ToolExecResult {
        let clicks = doubleClick ? 2 : 1
        _ = await sendCDPCommand(
            method: "Input.dispatchMouseEvent",
            params: ["type": "mouseMoved", "x": x, "y": y],
            port: port,
            tabID: tabID,
            timeoutSeconds: 2.0
        )
        for n in 1...clicks {
            let down = await sendCDPCommand(
                method: "Input.dispatchMouseEvent",
                params: ["type": "mousePressed", "x": x, "y": y, "button": "left", "clickCount": n],
                port: port,
                tabID: tabID,
                timeoutSeconds: 2.0
            )
            guard down.ok else { return ToolExecResult(ok: false, output: down.rawOutput) }
            let up = await sendCDPCommand(
                method: "Input.dispatchMouseEvent",
                params: ["type": "mouseReleased", "x": x, "y": y, "button": "left", "clickCount": n],
                port: port,
                tabID: tabID,
                timeoutSeconds: 2.0
            )
            guard up.ok else { return ToolExecResult(ok: false, output: up.rawOutput) }
        }
        return ToolExecResult(ok: true, output: "CDP background click (\(Int(x)),\(Int(y)))")
    }

    /// C13: Zero-hijack background browser text insertion via CDP `Input.insertText`.
    public func cdpInsertText(
        port: Int = 9222,
        tabID: String? = nil,
        text: String
    ) async -> ToolExecResult {
        let resp = await sendCDPCommand(
            method: "Input.insertText",
            params: ["text": text],
            port: port,
            tabID: tabID,
            timeoutSeconds: 2.0
        )
        return ToolExecResult(ok: resp.ok, output: resp.ok ? "CDP background inserted \(text.count) chars" : resp.rawOutput)
    }

    /// Normalized CDP `Input.dispatchKeyEvent` descriptor.
    public struct CDPKeyEventSpec: Sendable, Equatable {
        public let key: String
        public let code: String
        public let windowsVirtualKeyCode: Int
        public let text: String?

        public init(key: String, code: String, windowsVirtualKeyCode: Int, text: String?) {
            self.key = key
            self.code = code
            self.windowsVirtualKeyCode = windowsVirtualKeyCode
            self.text = text
        }
    }

    /// Maps a key name (e.g. `"Return"`, `"Tab"`, `"Escape"`, `"a"`, `" "`) to its CDP `Input.dispatchKeyEvent`
    /// fields (including `text: "\r"` for Enter so `keypress`-based forms submit cleanly).
    public nonisolated static func cdpKeyEventSpec(for rawKey: String) -> CDPKeyEventSpec {
        if rawKey == " " {
            return CDPKeyEventSpec(key: " ", code: "Space", windowsVirtualKeyCode: 32, text: " ")
        }
        let trimmed = rawKey.trimmingCharacters(in: .whitespacesAndNewlines)
        switch trimmed.lowercased() {
        case "return", "enter", "kp_enter":
            return CDPKeyEventSpec(key: "Enter", code: "Enter", windowsVirtualKeyCode: 13, text: "\r")
        case "escape", "esc":
            return CDPKeyEventSpec(key: "Escape", code: "Escape", windowsVirtualKeyCode: 27, text: nil)
        case "tab":
            return CDPKeyEventSpec(key: "Tab", code: "Tab", windowsVirtualKeyCode: 9, text: nil)
        case "backspace", "delete", "del", "bksp":
            return CDPKeyEventSpec(key: "Backspace", code: "Backspace", windowsVirtualKeyCode: 8, text: nil)
        case "forwarddelete", "forward_delete":
            return CDPKeyEventSpec(key: "Delete", code: "Delete", windowsVirtualKeyCode: 46, text: nil)
        case "space", "spacebar":
            return CDPKeyEventSpec(key: " ", code: "Space", windowsVirtualKeyCode: 32, text: " ")
        case "up", "arrowup", "arrow_up":
            return CDPKeyEventSpec(key: "ArrowUp", code: "ArrowUp", windowsVirtualKeyCode: 38, text: nil)
        case "down", "arrowdown", "arrow_down":
            return CDPKeyEventSpec(key: "ArrowDown", code: "ArrowDown", windowsVirtualKeyCode: 40, text: nil)
        case "left", "arrowleft", "arrow_left":
            return CDPKeyEventSpec(key: "ArrowLeft", code: "ArrowLeft", windowsVirtualKeyCode: 37, text: nil)
        case "right", "arrowright", "arrow_right":
            return CDPKeyEventSpec(key: "ArrowRight", code: "ArrowRight", windowsVirtualKeyCode: 39, text: nil)
        case "home":
            return CDPKeyEventSpec(key: "Home", code: "Home", windowsVirtualKeyCode: 36, text: nil)
        case "end":
            return CDPKeyEventSpec(key: "End", code: "End", windowsVirtualKeyCode: 35, text: nil)
        case "pageup", "page_up":
            return CDPKeyEventSpec(key: "PageUp", code: "PageUp", windowsVirtualKeyCode: 33, text: nil)
        case "pagedown", "page_down":
            return CDPKeyEventSpec(key: "PageDown", code: "PageDown", windowsVirtualKeyCode: 34, text: nil)
        default:
            break
        }
        if rawKey.count == 1, let ch = rawKey.first, let scalar = ch.unicodeScalars.first, !scalar.properties.isDefaultIgnorableCodePoint {
            if let ascii = ch.asciiValue {
                if (ascii >= 65 && ascii <= 90) || (ascii >= 97 && ascii <= 122) {
                    let upper = Character(rawKey.uppercased())
                    let vk = Int(upper.asciiValue ?? ascii)
                    return CDPKeyEventSpec(key: rawKey, code: "Key\(upper)", windowsVirtualKeyCode: vk, text: rawKey)
                }
                if ascii >= 48 && ascii <= 57 {
                    return CDPKeyEventSpec(key: rawKey, code: "Digit\(rawKey)", windowsVirtualKeyCode: Int(ascii), text: rawKey)
                }
                if ascii >= 32 && ascii <= 126 {
                    return CDPKeyEventSpec(key: rawKey, code: "", windowsVirtualKeyCode: Int(ascii), text: rawKey)
                }
            }
            if rawKey.unicodeScalars.allSatisfy({ $0.value >= 32 }) {
                return CDPKeyEventSpec(key: rawKey, code: "", windowsVirtualKeyCode: 0, text: rawKey)
            }
        }
        return CDPKeyEventSpec(key: rawKey, code: "", windowsVirtualKeyCode: 0, text: nil)
    }

    /// Builds the `Input.dispatchKeyEvent` params dictionary for `type` (`"keyDown"` or `"keyUp"`).
    /// Includes `"text"` / `"unmodifiedText"` strictly on `"keyDown"`.
    public nonisolated static func cdpDispatchKeyParams(for key: String, type: String = "keyDown") -> [String: Any] {
        let spec = cdpKeyEventSpec(for: key)
        var params: [String: Any] = [
            "type": type,
            "key": spec.key,
            "windowsVirtualKeyCode": spec.windowsVirtualKeyCode
        ]
        if !spec.code.isEmpty {
            params["code"] = spec.code
        }
        if type == "keyDown", let text = spec.text {
            params["text"] = text
            params["unmodifiedText"] = text
        }
        return params
    }

    /// C13: Zero-hijack background browser key dispatch via CDP `Input.dispatchKeyEvent`.
    public func cdpDispatchKey(
        port: Int = 9222,
        tabID: String? = nil,
        key: String
    ) async -> ToolExecResult {
        let spec = Self.cdpKeyEventSpec(for: key)
        let down = await sendCDPCommand(
            method: "Input.dispatchKeyEvent",
            params: Self.cdpDispatchKeyParams(for: key, type: "keyDown"),
            port: port,
            tabID: tabID,
            timeoutSeconds: 2.0
        )
        guard down.ok else { return ToolExecResult(ok: false, output: down.rawOutput) }
        let up = await sendCDPCommand(
            method: "Input.dispatchKeyEvent",
            params: Self.cdpDispatchKeyParams(for: key, type: "keyUp"),
            port: port,
            tabID: tabID,
            timeoutSeconds: 2.0
        )
        return ToolExecResult(ok: up.ok, output: up.ok ? "CDP background key '\(spec.key)'" : up.rawOutput)
    }

    private nonisolated static func isValidCDPTabID(_ tabID: String) -> Bool {
        guard !tabID.isEmpty, tabID.count <= 128 else { return false }
        return tabID.allSatisfy { $0.isASCII && ($0.isLetter || $0.isNumber || $0 == "_" || $0 == "-") }
    }

    /// C13: Focus a specific CDP tab by `tabID` (invoked when clicking the Mini-PiP preview!).
    public func cdpFocusTab(port: Int = 9222, tabID: String) async -> Bool {
        if DedicatedHelium.isEnabled {
            guard await cdpTabCommand("activate", id: tabID, port: port) else { return false }
            isolatedTabID = tabID
            return true
        }
        let safePort = Self.clampedPort(port)
        guard Self.isValidCDPTabID(tabID),
              let activateURL = URL(string: "http://127.0.0.1:\(safePort)/json/activate/\(tabID)") else {
            return false
        }
        do {
            let (_, resp) = try await session.data(from: activateURL)
            guard let http = resp as? HTTPURLResponse, (200..<300).contains(http.statusCode) else { return false }
            let browser = await resolveCDPBrowserName(port: safePort, fallback: Self.preferredBrowserName())
            Self.activateRunningBrowser(named: browser)
            return true
        } catch {
            return false
        }
    }
}
