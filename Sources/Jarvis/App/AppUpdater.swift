import AppKit
import Sparkle

/// Installs new releases by itself, with Sparkle and no windows of its own.
///
/// Only after the user has said yes (`UpdateQuestion`): before that, and with the switch off, Sparkle is not even
/// started. Then, once an hour, it reads the signed feed attached to the latest GitHub release, downloads a newer version
/// in the background and checks it. The update installs when Benson quits, when the user presses "Restart to update"
/// (`installNow`), or by itself once Benson is not being used (`UpdateInstallPolicy.quietSecondsNeeded`).
/// "Update now" (`updateNow`) does the same for one version, whatever the switch says.
///
/// Safety: build_app.sh writes Sparkle's strictest settings into Info.plist. The feed and the archive must both carry
/// a valid signature from the key in Resources/update-public-key.txt, no other check can stand in for it, and an
/// older version is refused. A build without the key never updates itself.
///
/// Privacy: the requests carry the user agent "Benson" and nothing about the Mac, the app version or the user.
@MainActor
public final class AppUpdater: NSObject {
    public static let shared = AppUpdater()

    /// What the updater needs from the app around it.
    public struct Host {
        /// How long Benson has to stay idle, as it is now, before it may relaunch. Nil while it may not.
        public var quietSecondsNeeded: @MainActor () -> TimeInterval?
        /// Benson is in the middle of something that even "Update now" waits for.
        public var isWorking: @MainActor () -> Bool
        public var statusChanged: @MainActor (UpdateStatus) -> Void
        /// Automatic updating did not work out: look for a release the old way and show the link.
        public var showDownloadLink: @MainActor () -> Void
        /// "Update now" came to nothing, and whether that was because the update failed a safety check.
        public var updateNowFailed: @MainActor (_ wasRefused: Bool) -> Void
        public var log: @MainActor (String) -> Void
        public var pollSeconds: TimeInterval

        public init(
            quietSecondsNeeded: @escaping @MainActor () -> TimeInterval?,
            isWorking: @escaping @MainActor () -> Bool = { false },
            statusChanged: @escaping @MainActor (UpdateStatus) -> Void,
            showDownloadLink: @escaping @MainActor () -> Void,
            updateNowFailed: @escaping @MainActor (_ wasRefused: Bool) -> Void = { _ in },
            log: @escaping @MainActor (String) -> Void,
            pollSeconds: TimeInterval = 10
        ) {
            self.quietSecondsNeeded = quietSecondsNeeded
            self.isWorking = isWorking
            self.statusChanged = statusChanged
            self.showDownloadLink = showDownloadLink
            self.updateNowFailed = updateNowFailed
            self.log = log
            self.pollSeconds = pollSeconds
        }
    }

    public private(set) var status: UpdateStatus = .idle {
        didSet { if status != oldValue { host?.statusChanged(status) } }
    }

    /// True while Sparkle looks after updates, so the plain hourly check has nothing to do.
    public var isHandlingUpdates: Bool { updater != nil && isAutomatic && status != .manual }

    private var host: Host?
    private var isAutomatic = false
    /// The user said "Update now" and it is not installed yet.
    private var isUpdatingNow = false
    private var mayUpdate: Bool { isAutomatic || isUpdatingNow }
    private var isInstalling: Bool { if case .installing = status { true } else { false } }
    private var updater: SPUUpdater?
    private let driver = SilentUpdateDriver()
    /// Installs the waiting update and relaunches. Set once an update is downloaded and checked.
    private var installAndRelaunch: (() -> Void)?
    /// The relaunch was asked for and Benson has not quit yet.
    private var relaunchRequestedAt: Date?
    /// The switch was turned off with an update waiting. See `discardWaitingUpdate`.
    private var isDiscarding = false
    /// "Restart to update" was pressed for an update that waits in an installer from an earlier run.
    private var isInstallingWaiting = false
    /// The version Benson last restarted for by itself, if that did not work. See `UpdateHistory.alreadyFailed`.
    private var triedVersion: String?
    private var clock = UpdateQuietClock()
    private var pollTask: Task<Void, Never>?
    private var retryTask: Task<Void, Never>?
    private static let maxRetries = 3
    private var retriesLeft = maxRetries

    /// Whether this copy carries a feed and a public key. A build made before the key is set has neither.
    public nonisolated static func isConfigured(_ info: [String: Any]?) -> Bool {
        guard let key = info?["SUPublicEDKey"] as? String, Data(base64Encoded: key)?.count == 32,
              let feed = info?["SUFeedURL"] as? String, !feed.isEmpty else { return false }
        return true
    }

    // MARK: - Starting and the switch

    public func start(automatic: Bool, host: Host) {
        self.host = host
        driver.choose = { [weak self] item, state in self?.choice(for: item, state: state) ?? .dismiss }
        guard Self.isConfigured(Bundle.main.infoDictionary) else {
            status = .manual
            return
        }
        triedVersion = UserDefaults.standard.string(forKey: UpdateHistory.triedKey)
        setAutomatic(automatic)
    }

    /// The user moved the switch.
    public func switchChanged(to on: Bool) {
        setAutomatic(on)
        if on, !isDiscarding, let updater, !updater.sessionInProgress { updater.checkForUpdatesInBackground() }
    }

    private func setAutomatic(_ on: Bool) {
        guard host != nil, Self.isConfigured(Bundle.main.infoDictionary) else { return }
        isAutomatic = on
        // The user asked for this one, so it goes on. Only what comes after it is up to the switch.
        guard !isUpdatingNow else { return }
        status = .idle
        if on {
            startUpdater()
        } else {
            retryTask?.cancel()
            pollTask?.cancel()
            relaunchRequestedAt = nil
            updater?.automaticallyChecksForUpdates = false
            updater?.automaticallyDownloadsUpdates = false
            if let waiting = installAndRelaunch { discardWaitingUpdate(waiting) }
        }
    }

    private func startUpdater() {
        let updater = self.updater ?? SPUUpdater(
            hostBundle: .main, applicationBundle: .main, userDriver: driver, delegate: self
        )
        updater.userAgentString = "Benson"
        updater.sendsSystemProfile = false
        // Sparkle downloads without a question of its own only while it also looks by itself.
        updater.automaticallyChecksForUpdates = mayUpdate
        updater.automaticallyDownloadsUpdates = mayUpdate
        guard self.updater == nil else { return }
        do {
            try updater.start()
            self.updater = updater
        } catch {
            host?.log("Automatic updates are off: \(error.localizedDescription)")
            status = .manual
            host?.showDownloadLink()
        }
    }

    /// Cancels the installer that waits for Benson to quit. Sparkle has no call for that. So: ask it to install and
    /// refuse the relaunch (`updaterShouldRelaunchApplication`), which only ends the session. Then look for updates
    /// again, which finds the waiting installer, and decline it (`choice`).
    private func discardWaitingUpdate(_ install: @escaping () -> Void) {
        isDiscarding = true
        installAndRelaunch = nil
        install()
    }

    private func choice(for item: SUAppcastItem, state: SPUUserUpdateState) -> SPUUserUpdateChoice {
        if isDiscarding {
            guard state.stage != .notDownloaded else { return .dismiss }
            host?.log("Update \(item.displayVersionString) discarded: automatic updates were turned off.")
            return .skip
        }
        if state.stage == .installing {
            // "Update now" starts one that waits since an earlier run. One of this run waits for the end of the task.
            if isInstallingWaiting || (isUpdatingNow && installAndRelaunch == nil) {
                isInstallingWaiting = false
                return .install
            }
            // It already waits for Benson to quit.
            if isAutomatic { status = .ready(version: item.displayVersionString) }
            return .dismiss
        }
        // Sparkle asks only when it cannot install silently, such as when the folder needs an administrator.
        if mayUpdate {
            host?.log("Update \(item.displayVersionString) needs a manual download.")
            status = .manual
            updateNowFailed()
            if isAutomatic { host?.showDownloadLink() }
        }
        return .dismiss
    }

    // MARK: - Installing when idle

    /// Benson did something: the idle time starts again.
    public func noteActivity() { clock.noteActivity() }

    /// Whether this copy can replace itself, as far as anybody knows before it tried.
    public var canUpdate: Bool { host != nil && status != .manual && Self.isConfigured(Bundle.main.infoDictionary) }

    /// The user said "Update now": what waits is installed at once, and what is not there yet as soon as it is downloaded,
    /// checked and Benson has nothing to do. False when this copy cannot replace itself.
    public func updateNow() -> Bool {
        guard canUpdate, !isDiscarding else { return false }
        isUpdatingNow = true
        if case .ready = status {
            installNow()
            return true
        }
        startUpdater()
        guard let updater else {
            isUpdatingNow = false
            return false
        }
        if !updater.sessionInProgress { updater.checkForUpdatesInBackground() }
        return true
    }

    private func updateNowFailed(wasRefused: Bool = false) {
        guard isUpdatingNow else { return }
        isUpdatingNow = false
        updater?.automaticallyChecksForUpdates = isAutomatic
        updater?.automaticallyDownloadsUpdates = isAutomatic
        host?.updateNowFailed(wasRefused)
    }

    /// The user pressed "Restart to update". Nothing has to be idle for that.
    public func installNow() {
        guard mayUpdate, !isDiscarding, case .ready(let version) = status, let updater else { return }
        host?.log("Update \(version): restarting now.")
        pollTask?.cancel()
        relaunchRequestedAt = nil
        status = .installing(version: version)
        if let installAndRelaunch {
            installAndRelaunch()
        } else {
            // Looking again finds the waiting installer, and `choice` starts it.
            isInstallingWaiting = true
            updater.checkForUpdates()
        }
    }

    /// Ends Benson and opens it again, with the update that waits, if there is one.
    public func reopen() {
        if case .ready = status, mayUpdate { return installNow() }
        let opener = Process()
        opener.executableURL = URL(fileURLWithPath: "/bin/sh")
        // Not for longer than 10 seconds: should this quit be refused, a later one is meant to end Benson.
        opener.arguments = [
            "-c", "for i in $(seq 100); do sleep 0.1; kill -0 \(getpid()) 2>/dev/null || { sleep 0.5; exec /usr/bin/open \"$0\"; }; done",
            Bundle.main.bundlePath
        ]
        do {
            try opener.run()
            NSApplication.shared.terminate(nil)
        } catch {
            host?.log("Could not open Benson again: \(error.localizedDescription)")
        }
    }

    private func pollUntilIdle(for version: String) {
        pollTask?.cancel()
        clock.noteActivity()
        guard isUpdatingNow || !UpdateHistory.alreadyFailed(version, tried: triedVersion) else { return }
        pollTask = Task { @MainActor [weak self] in
            while !Task.isCancelled {
                guard let self, let host = self.host, self.installAndRelaunch != nil else { return }
                let needed = self.isUpdatingNow ? (host.isWorking() ? nil : 0) : host.quietSecondsNeeded()
                if self.clock.isQuiet(idle: needed != nil, now: Date(), for: needed ?? 0) {
                    self.clock.noteActivity()
                    self.relaunchRequestedAt = Date()
                    UserDefaults.standard.set(version, forKey: UpdateHistory.triedKey)
                    self.installAndRelaunch?()
                }
                try? await Task.sleep(for: .seconds(host.pollSeconds))
            }
        }
    }

    /// Asked before Benson quits. Refuses only a quit that Sparkle asked for, when Benson has become busy in the
    /// moment since. The update then waits for the next idle time, or for the user to quit.
    public func mayQuitNow(userAsked: Bool) -> Bool {
        guard let requestedAt = relaunchRequestedAt else { return true }
        relaunchRequestedAt = nil
        guard !userAsked, Date().timeIntervalSince(requestedAt) < 60, let host else { return true }
        guard isUpdatingNow ? !host.isWorking() : host.quietSecondsNeeded() != nil else {
            host.log("Update postponed: Benson is busy.")
            // It was never installed, so it did not fail either.
            UserDefaults.standard.removeObject(forKey: UpdateHistory.triedKey)
            return false
        }
        return true
    }

    // MARK: - Failures

    /// Whether an error means that the feed or the archive failed a safety check, so nothing should point to it.
    public nonisolated static func isRefusal(_ error: Error) -> Bool {
        var next: NSError? = error as NSError
        while let current = next {
            if current.domain == SUSparkleErrorDomain {
                let refusals: [SUError] = [.appcastParseError, .signatureError, .validationError, .downgradeError]
                if refusals.contains(where: { Int($0.rawValue) == current.code }) { return true }
            }
            next = current.userInfo[NSUnderlyingErrorKey] as? NSError
        }
        return false
    }

    /// Offline, most likely (a Mac that has just started has no network yet): try again in an hour, a few times, then
    /// leave it to the next hourly check.
    private func retryLater() {
        guard retriesLeft > 0 else {
            retriesLeft = Self.maxRetries
            host?.showDownloadLink()
            return
        }
        retriesLeft -= 1
        retryTask?.cancel()
        retryTask = Task { @MainActor [weak self] in
            try? await Task.sleep(for: .seconds(60 * 60))
            guard !Task.isCancelled, let self, self.isAutomatic, let updater = self.updater, !updater.sessionInProgress
            else { return }
            updater.checkForUpdatesInBackground()
        }
    }
}

// MARK: - Sparkle

extension AppUpdater: SPUUpdaterDelegate {
    public func allowedSystemProfileKeys(for updater: SPUUpdater) -> [String]? { [] }

    public func updater(_ updater: SPUUpdater, willDownloadUpdate item: SUAppcastItem, with request: NSMutableURLRequest) {
        guard mayUpdate, !isDiscarding else { return }
        status = .downloading(version: item.displayVersionString)
    }

    public func updater(
        _ updater: SPUUpdater,
        willInstallUpdateOnQuit item: SUAppcastItem,
        immediateInstallationBlock immediateInstallHandler: @escaping () -> Void
    ) -> Bool {
        let version = item.displayVersionString
        host?.log("Update \(version) downloaded and checked. It installs on quit or when idle.")
        guard mayUpdate else {
            // Turned off during the download.
            discardWaitingUpdate(immediateInstallHandler)
            return true
        }
        installAndRelaunch = immediateInstallHandler
        status = .ready(version: version)
        pollUntilIdle(for: version)
        return true
    }

    public func updaterShouldRelaunchApplication(_ updater: SPUUpdater) -> Bool { !isDiscarding }

    public func updater(_ updater: SPUUpdater, didFinishUpdateCycleFor updateCheck: SPUUpdateCheck, error: (any Error)?) {
        // It is over, and nothing waits to be installed.
        if isUpdatingNow, installAndRelaunch == nil, !isInstalling { updateNowFailed(wasRefused: error.map(Self.isRefusal) ?? false) }
        guard isDiscarding else { return }
        guard updateCheck == .updates else {
            updater.checkForUpdates()
            return
        }
        isDiscarding = false
        // Declining also hides that version for good. Forget that, so turning the switch on brings it back.
        for key in ["SUSkippedVersion", "SUSkippedMajorVersion", "SUSkippedMajorSubreleaseVersion"] {
            UserDefaults.standard.removeObject(forKey: key)
        }
        // The switch may be on again by now.
        if isAutomatic { Task { @MainActor in updater.checkForUpdatesInBackground() } }
    }

    public func updater(_ updater: SPUUpdater, didAbortWithError error: any Error) {
        guard mayUpdate, !isDiscarding else { return }
        // Whatever stopped it, nothing is being downloaded or installed any more.
        switch status {
        case .downloading, .installing: status = .idle
        default: break
        }
        isInstallingWaiting = false
        let code = (error as NSError).code
        if code != Int(SUError.installationCanceledError.rawValue) { updateNowFailed(wasRefused: Self.isRefusal(error)) }
        guard isAutomatic else {
            if Self.isRefusal(error) { status = .refused }
            installAndRelaunch = nil
            host?.log("Update failed: \(error.localizedDescription)")
            return
        }
        if code == Int(SUError.noUpdateError.rawValue) {
            retriesLeft = Self.maxRetries
            status = .idle
            return
        }
        guard code != Int(SUError.installationCanceledError.rawValue) else { return }
        installAndRelaunch = nil
        if Self.isRefusal(error) {
            host?.log("Update refused: \(error.localizedDescription)")
            status = .refused
        } else if code == Int(SUError.downloadError.rawValue) {
            retryLater()
        } else {
            host?.log("Update failed: \(error.localizedDescription)")
            status = .manual
            host?.showDownloadLink()
        }
    }
}

/// Sparkle's window layer, without the windows. Every question goes to `AppUpdater`; nothing is ever shown.
@MainActor
private final class SilentUpdateDriver: NSObject, SPUUserDriver {
    var choose: ((SUAppcastItem, SPUUserUpdateState) -> SPUUserUpdateChoice)?

    func show(_ request: SPUUpdatePermissionRequest, reply: @escaping (SUUpdatePermissionResponse) -> Void) {
        reply(SUUpdatePermissionResponse(automaticUpdateChecks: false, sendSystemProfile: false))
    }

    func showUpdateFound(
        with appcastItem: SUAppcastItem, state: SPUUserUpdateState, reply: @escaping (SPUUserUpdateChoice) -> Void
    ) {
        reply(choose?(appcastItem, state) ?? .dismiss)
    }

    func showReady(toInstallAndRelaunch reply: @escaping (SPUUserUpdateChoice) -> Void) { reply(.dismiss) }
    func showUpdateNotFoundWithError(_ error: any Error, acknowledgement: @escaping () -> Void) { acknowledgement() }
    func showUpdaterError(_ error: any Error, acknowledgement: @escaping () -> Void) { acknowledgement() }
    func showUpdateInstalledAndRelaunched(_ relaunched: Bool, acknowledgement: @escaping () -> Void) { acknowledgement() }

    func showUserInitiatedUpdateCheck(cancellation: @escaping () -> Void) {}
    func showUpdateReleaseNotes(with downloadData: SPUDownloadData) {}
    func showUpdateReleaseNotesFailedToDownloadWithError(_ error: any Error) {}
    func showDownloadInitiated(cancellation: @escaping () -> Void) {}
    func showDownloadDidReceiveExpectedContentLength(_ expectedContentLength: UInt64) {}
    func showDownloadDidReceiveData(ofLength length: UInt64) {}
    func showDownloadDidStartExtractingUpdate() {}
    func showExtractionReceivedProgress(_ progress: Double) {}
    func showInstallingUpdate(
        withApplicationTerminated applicationTerminated: Bool, retryTerminatingApplication: @escaping () -> Void
    ) {}
    func dismissUpdateInstallation() {}
}
