import AppKit
import Foundation
import IOKit.pwr_mgt

// Apple TV, HBO Max and the like go black while anything captures the screen, and come back once nothing does. So captures
// stop as soon as a video is found playing, and Benson works from the accessibility list, the browser extension and the
// keyboard. It looks at the screen again once the video has stopped.

/// The services whose video does not play while the screen is captured.
enum ProtectedPlayer {
    /// Mac apps, by bundle identifier or name, in lower case. An app made from the site has the name too.
    static let apps: Set = [
        "com.apple.tv", "apple tv", "netflix", "disney+", "com.amazon.aiv.aivapp", "prime video", "amazon prime video", "hbo max", "hulu",
        "peacock", "peacock tv", "paramount+", "f1 tv", "espn", "dazn", "crunchyroll", "youtube tv", "mubi",
    ]
    /// Hosts, which count with everything under them. "host/path" counts only below that path.
    static let sites = [
        "tv.apple.com", "netflix.com", "disneyplus.com", "primevideo.com", "amazon.com/gp/video", "amazon.co.uk/gp/video",
        "amazon.de/gp/video", "amazon.co.jp/gp/video", "max.com", "hbomax.com", "hulu.com", "peacocktv.com", "paramountplus.com",
        "f1tv.formula1.com", "espn.com/watch", "dazn.com", "crunchyroll.com", "tv.youtube.com", "mubi.com",
    ]

    /// Those of them that do not come back: the video has to be started again.
    static let unforgivingApps: Set = ["com.amazon.aiv.aivapp", "prime video", "amazon prime video"]

    static func isApp(bundleID: String?, name: String?, in apps: Set<String> = apps) -> Bool {
        [bundleID, name].contains { apps.contains($0?.lowercased() ?? "") }
    }

    static func isPage(_ address: String) -> Bool {
        guard let url = URL(string: address), let host = url.host?.lowercased() else { return false }
        // The dot and the slashes keep "notnetflix.com" and "amazon.com/gp/videogames" out.
        return sites.contains { site in
            let parts = site.split(separator: "/", maxSplits: 1).map(String.init)
            return ".\(host)".hasSuffix(".\(parts[0])") && (parts.count == 1 || "\(url.path.lowercased())/".hasPrefix("/\(parts[1])/"))
        }
    }
}

/// Whether the screen may be captured right now. Every capture asks `blocksCapture()` first.
public final class ProtectedPlayback: @unchecked Sendable {
    public static let shared = ProtectedPlayback()
    /// Posted when captures stop or may run again.
    public static let didChange = Notification.Name("ProtectedPlaybackDidChange")

    struct State {
        /// The app with the player: the one in front, or one whose video goes on elsewhere.
        var player: pid_t?
        /// The last one there was. Its video may go on later, also from another app: "resume video".
        var lastPlayer: pid_t?
        /// No pictures until then: something plays there, or just did.
        var quietUntil = 0.0
        var checkedAt = -Double.infinity
        /// What was last told to the rest of Benson.
        var wasBlocking = false

        func blocks(at now: Double) -> Bool { now < quietUntil }

        /// Takes in what a look that began at `began` found.
        mutating func apply(_ found: pid_t?, plays: Bool, began: Double, at now: Double) {
            // Another look has answered since this one began.
            guard began >= checkedAt else { return }
            checkedAt = now
            if found != player { quietUntil = 0 }
            player = found
            lastPlayer = found ?? lastPlayer
            if plays { quietUntil = now + ProtectedPlayback.gapSeconds }
        }
    }

    private let lock = NSLock()
    private var state = State()

    private init() {}

    static let maxAge = 0.7
    /// More often than that, so that a picture hardly ever waits for a look.
    static let checkEvery = 0.4
    /// A video that loads or changes to the next one is still the same video.
    static let gapSeconds = 8.0

    private static func now() -> Double { ProcessInfo.processInfo.systemUptime }

    /// The last known answer.
    public var isOn: Bool { lock.withLock { state.blocks(at: Self.now()) } }

    /// Whether a picture of the screen would disturb a video. Looks again unless it has just done so.
    public func blocksCapture() async -> Bool {
        if lock.withLock({ Self.now() - state.checkedAt > Self.maxAge }) { await refresh() }
        return isOn
    }

    // MARK: - Watching

    /// Captures only run while Benson is awake or working, so only then does it matter what plays.
    @MainActor
    public func startMonitoring() {
        Task.detached(priority: .utility) { [self] in
            var known: pid_t?
            while !Task.isCancelled {
                guard await SensitiveSiteGuard.isWatching else {
                    try? await Task.sleep(nanoseconds: 1_000_000_000)
                    continue
                }
                // The picture is black until captures stop, so a video that begins in front does not wait for the next look.
                let playing = NSWorkspace.shared.frontmostApplication.flatMap { Self.needsQuiet($0) ? $0.processIdentifier : nil }
                if playing != known || lock.withLock({ Self.now() - state.checkedAt >= Self.checkEvery }) { await refresh() }
                known = playing
                try? await Task.sleep(nanoseconds: 250_000_000)
            }
        }
    }

    private func refresh() async {
        let began = Self.now()
        let (before, last, isBlocking) = lock.withLock { (state.player, state.lastPlayer, state.blocks(at: began)) }
        // The address of a page is only read when it matters: most people never watch such a video.
        let (found, plays) = await Self.look(before, last: last, isHeld: isBlocking, readsAddress: isBlocking)
        change { $0.apply(found, plays: plays, began: began, at: Self.now()) }
    }

    private func change(_ body: (inout State) -> Void) {
        let (was, isNow) = lock.withLock { () -> (Bool, Bool) in
            let was = state.wasBlocking
            body(&state)
            state.wasBlocking = state.blocks(at: Self.now())
            return (was, state.wasBlocking)
        }
        // Not only at the change: the stream may have been about to start then.
        if isNow, ScreenVisionEngine.shared.isLiveBufferRunning { ScreenVisionEngine.shared.stopLiveBuffer() }
        if was != isNow { NotificationCenter.default.post(name: Self.didChange, object: nil) }
    }

    // MARK: - What is up

    /// The player in front, or the one from before while its video goes on elsewhere, and whether it needs quiet.
    /// `isHeld`: that one just did.
    private static func look(_ before: pid_t?, last: pid_t?, isHeld: Bool, readsAddress: Bool) async -> (pid_t?, plays: Bool) {
        // It may have begun while Benson slept, or go on after a pause. Another browser is only looked at in front: that
        // reads its address.
        let earlier = before.flatMap { NSRunningApplication(processIdentifier: $0) }
            ?? NSWorkspace.shared.runningApplications.first { (isPlayerApp($0) || $0.processIdentifier == last) && isPlaying($0) }
        var front = NSWorkspace.shared.frontmostApplication
        // Benson's own window came to the front, over whatever is there.
        if front?.processIdentifier == ProcessInfo.processInfo.processIdentifier { front = earlier }
        var inFront: pid_t?
        if let front {
            let plays = needsQuiet(front)
            if await hasPlayer(front, before: before, readsAddress: readsAddress || plays) { inFront = front.processIdentifier }
            if inFront != nil, plays { return (inFront, true) }
        }
        // Another app or tab is in front.
        if let earlier {
            let pid = earlier.processIdentifier, plays = isPlaying(earlier)
            // A small window that is paused may play again: it is only forgotten once it is gone.
            if plays || inFront == nil, before != nil, hasSmallWindow(pid) { return (pid, plays) }
            // Behind, minimized or on another Space, the video would still be lost.
            if plays || (isHeld && inFront == nil), pid != front?.processIdentifier,
               await hasPlayer(earlier, before: before, readsAddress: true) { return (pid, plays) }
        }
        return (inFront, false)
    }

    private static func isPlayerApp(_ app: NSRunningApplication) -> Bool {
        ProtectedPlayer.isApp(bundleID: app.bundleIdentifier, name: app.localizedName)
    }

    /// It plays something, or is one that must not see a capture at all.
    private static func needsQuiet(_ app: NSRunningApplication) -> Bool {
        ProtectedPlayer.isApp(bundleID: app.bundleIdentifier, name: app.localizedName, in: ProtectedPlayer.unforgivingApps)
            || (isPlayerApp(app) || isBrowser(app)) && isPlaying(app)
    }

    private static func isBrowser(_ app: NSRunningApplication) -> Bool {
        SystemToolsEngine.canonicalSupportedBrowserName(appName: app.localizedName, bundleID: app.bundleIdentifier) != nil
    }

    private static func hasPlayer(_ app: NSRunningApplication, before: pid_t?, readsAddress: Bool) async -> Bool {
        if isPlayerApp(app) { return true }
        guard isBrowser(app) else { return false }
        let pid = app.processIdentifier
        var address: String?
        if readsAddress, BrowserBridge.shared.hasConnection(forBrowserPID: pid) { address = await BrowserPageAgent.shared.frontTabAddress(browserPID: pid)?.url }
        if readsAddress, address == nil {
            address = await Task.detached(priority: .userInitiated) { AccessibilityEngine.shared.focusedPageURL(pid: pid) }.value
        }
        // Not read, or hidden by a video that fills the screen: then it is still the page from before.
        return address.map(ProtectedPlayer.isPage) ?? (before == pid)
    }

    /// Whether a picture-in-picture window is up: Safari's belongs to macOS, and Chrome and Firefox float their own.
    private static func hasSmallWindow(_ pid: pid_t) -> Bool {
        let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] ?? []
        return windows.contains {
            $0[kCGWindowOwnerName as String] as? String == "PIPAgent"
                || $0[kCGWindowOwnerPID as String] as? pid_t == pid && $0[kCGWindowLayer as String] as? Int == Int(CGWindowLevelForKey(.floatingWindow))
        }
    }

    private static func isPlaying(_ app: NSRunningApplication) -> Bool {
        var byProcess: Unmanaged<CFDictionary>?
        guard IOPMCopyAssertionsByProcess(&byProcess) == kIOReturnSuccess,
              let processes = byProcess?.takeRetainedValue() as? [NSNumber: [[String: Any]]] else { return false }
        let isBrowser = isBrowser(app)
        let isSafari = app.bundleIdentifier?.lowercased().hasPrefix("com.apple.safari") == true
        return processes.contains { owner, assertions in
            assertions.contains {
                saysItPlays(
                    type: $0[kIOPMAssertionTypeKey] as? String ?? "", name: $0[kIOPMAssertionNameKey] as? String ?? "", owner: owner.int32Value,
                    onBehalfOf: ($0["AssertionOnBehalfOfPID"] as? NSNumber)?.int32Value, player: app.processIdentifier, isBrowser: isBrowser, isSafari: isSafari
                )
            }
        }
    }

    /// Whether what keeps the Mac awake is a video of the player. A player keeps the display awake, and the audio system
    /// the Mac on its behalf, only while it plays.
    static func saysItPlays(type: String, name: String, owner: pid_t, onBehalfOf: pid_t?, player: pid_t, isBrowser: Bool, isSafari: Bool) -> Bool {
        // In a browser that may be the sound of any tab.
        if onBehalfOf == player { return !isBrowser }
        // Chrome says "Capturing" while a picture is taken of one of its pages.
        guard type == "PreventUserIdleDisplaySleep" || type == "NoDisplaySleepAssertion", name != "Capturing" else { return false }
        // Safari's video may belong to a helper process, which only the name gives away.
        return owner == player || (isSafari && ["webkit", "webcore"].contains(where: name.lowercased().contains))
    }

    static let noteForModel = """
    NO SCREENSHOTS NOW: protected video goes black while the screen is captured. Do not ask for a screenshot (also where the \
    list below says to) or `zoom`, and do not guess coordinates. Work from the controls listed below: `press` by name, `click` \
    by `id`, `scroll`, the keyboard (Tab and Return, arrows, Cmd+F for search, Space to play or pause) and the menu bar. A control that is not listed cannot be pressed: use its key instead. \
    When asked to play something, finish as soon as it plays (the list shows Pause, or the player's \
    controls), with no `actions` and `more_steps` false: do not press Space again to check. If the player asks to sign in, subscribe or buy, leave that to the user and say so.
    """
}
