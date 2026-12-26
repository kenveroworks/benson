import Foundation

/// Where an automatic update stands, as the Updates section shows it.
public enum UpdateStatus: Equatable, Sendable {
    /// Up to date, or nothing found yet.
    case idle
    /// A newer version was found. It is being downloaded and checked.
    case downloading(version: String)
    /// Downloaded and checked. It installs when Benson quits or is not being used, or with "Restart to update".
    case ready(version: String)
    /// Benson is about to quit and come back as the new version.
    case installing(version: String)
    /// The last update failed its signature check. It was thrown away, and no download link is shown for it.
    case refused
    /// This copy cannot update itself (a read-only folder, for example): the download link is shown instead.
    case manual
}

/// When a downloaded update may install and relaunch Benson by itself. Never while it is doing anything.
public enum UpdateInstallPolicy {
    /// How long Benson must have been idle before it relaunches for an update when that would cost something: the
    /// conversation, which lives in memory, or a Settings window left open.
    public static let quietSeconds: TimeInterval = 10 * 60
    /// The same when there is nothing to lose. So opening Benson is enough to get an update that was waiting on GitHub.
    public static let freshQuietSeconds: TimeInterval = 60

    public struct Activity: Equatable, Sendable {
        /// What Esc twice would stop: a task, a question, speech, the open command bar, a guide or a recording.
        public var work: KeyboardAbortPolicy.Activity
        /// The microphone is open for follow-ups.
        public var isSessionAwake: Bool
        /// A screen watcher is running.
        public var isWatching: Bool
        /// Reminders and timers live in memory, so a relaunch would lose them.
        public var hasScheduledItems: Bool
        /// A voice pack or a model is downloading.
        public var isDownloading: Bool
        /// Setup or the menu bar panel is open, or Settings is being used.
        public var isWindowInUse: Bool
        /// Settings is open behind other apps, with nothing half-typed in it.
        public var isSettingsLeftOpen: Bool
        /// Something was said since Benson started.
        public var hasConversation: Bool
        /// The Mac is locked or asleep. A fresh launch would not know that and would open the microphone.
        public var isLocked: Bool

        public init(
            work: KeyboardAbortPolicy.Activity,
            isSessionAwake: Bool = false,
            isWatching: Bool = false,
            hasScheduledItems: Bool = false,
            isDownloading: Bool = false,
            isWindowInUse: Bool = false,
            isSettingsLeftOpen: Bool = false,
            hasConversation: Bool = false,
            isLocked: Bool = false
        ) {
            self.work = work
            self.isSessionAwake = isSessionAwake
            self.isWatching = isWatching
            self.hasScheduledItems = hasScheduledItems
            self.isDownloading = isDownloading
            self.isWindowInUse = isWindowInUse
            self.isSettingsLeftOpen = isSettingsLeftOpen
            self.hasConversation = hasConversation
            self.isLocked = isLocked
        }
    }

    public static func isIdle(_ activity: Activity) -> Bool {
        !KeyboardAbortPolicy.shouldAct(activity.work)
            && !activity.isSessionAwake
            && !activity.isWatching
            && !activity.hasScheduledItems
            && !activity.isDownloading
            && !activity.isWindowInUse
            && !activity.isLocked
    }

    /// How long Benson has to stay like this before it may relaunch. Nil while it may not.
    public static func quietSecondsNeeded(_ activity: Activity) -> TimeInterval? {
        guard isIdle(activity) else { return nil }
        return activity.hasConversation || activity.isSettingsLeftOpen ? quietSeconds : freshQuietSeconds
    }
}

/// The question about automatic updates, asked once: in setup, or the first time someone who already did setup runs a
/// version that has it. It counts as asked from the moment it is shown, so closing it is a no and it does not come back.
public enum UpdateQuestion {
    public static let text = "Keep Benson up to date"
    public static let detail = "Updates are signed and install when you're not using it."
    /// The switch is on already. It counts only once they go on with it.
    public static let goOn = "Continue"

    static let askedKey = "jarvis.updateQuestionAsked"

    /// Whether the question still has to be asked, and makes sense in this copy.
    public static func isOpen(alreadyAsked: Bool, canUpdateItself: Bool, isOn: Bool) -> Bool {
        !alreadyAsked && canUpdateItself && !isOn
    }

    /// Whether to ask someone who already did setup now: only while Benson does nothing else, and never over an answer.
    public static func shouldAskNow(isOpen: Bool, setupDone: Bool, isIdle: Bool, phase: JarvisPhase, isReplyVisible: Bool) -> Bool {
        isOpen && setupDone && isIdle && phase == .sleeping && !isReplyVisible
    }

    @MainActor static var isOpen: Bool {
        isOpen(
            alreadyAsked: UserDefaults.standard.bool(forKey: askedKey),
            canUpdateItself: AppUpdater.isConfigured(Bundle.main.infoDictionary),
            isOn: AppState.shared.updatesAutomatically
        )
    }

    @MainActor static func markAsked() { UserDefaults.standard.set(true, forKey: askedKey) }
}

/// How long Benson has been idle without a break. Anything it does starts the count again.
public struct UpdateQuietClock: Sendable {
    private var quietSince: Date?

    public init() {}

    public mutating func noteActivity() { quietSince = nil }

    /// Records one look at Benson. True once it has been idle at every look for `seconds`.
    public mutating func isQuiet(idle: Bool, now: Date, for seconds: TimeInterval) -> Bool {
        guard idle else {
            quietSince = nil
            return false
        }
        // A clock set back must not leave the start in the future.
        guard let since = quietSince, since <= now else {
            quietSince = now
            return seconds <= 0
        }
        return now.timeIntervalSince(since) >= seconds
    }
}

/// The message after an update, and the memory of one that did not work.
public enum UpdateHistory {
    static let lastRunKey = "jarvis.lastRunVersion"
    static let triedKey = "jarvis.updateTriedVersion"

    /// Whether this is the first start of a newer version. Versions before this one did not write down what they were,
    /// so for them a finished setup says that Benson was here before.
    public static func isFirstRunAfterUpdate(current: String, lastRun: String?, setupDone: Bool) -> Bool {
        guard setupDone else { return false }
        guard let lastRun else { return true }
        return UpdateChecker.isNewerVersion(latest: current, current: lastRun)
    }

    /// Whether Benson already restarted for this version and came back as the old one. It does not try again by itself
    /// then, or it would restart over and over.
    public static func alreadyFailed(_ version: String, tried: String?) -> Bool { version == tried }

    public static func message(version: String) -> String { "Benson is now on \(version)." }
}

/// The wording of the Updates section.
public enum UpdateText {
    public static let switchTitle = "Update automatically"
    public static let switchDetail = "Downloads new releases from GitHub and installs them when you're not using Benson, or when you quit. Never while it is listening or working."
    public static let restart = "Restart to update"

    /// - Parameter updatedTo: the version this copy was just updated to, until it is started again.
    public static func statusTitle(_ status: UpdateStatus, automatic: Bool, updatedTo: String? = nil) -> String {
        guard automatic else { return "Update check" }
        switch status {
        case .downloading(let version): return "Downloading Benson \(version)\u{2026}"
        case .ready(let version): return "Benson \(version) is ready to install"
        case .installing(let version): return "Restarting for Benson \(version)\u{2026}"
        case .refused: return "Update refused"
        case .idle: return updatedTo.map { "Updated to Benson \($0)" } ?? "Update check"
        case .manual: return "Update check"
        }
    }

    /// - Parameters:
    ///   - current: the version that is running, which an update line leaves no other room for.
    ///   - hasReminders: reminders and timers live in memory, so a restart ends them.
    public static func statusDetail(
        _ status: UpdateStatus, automatic: Bool, current: String = "", hasReminders: Bool = false
    ) -> String {
        let have = current.isEmpty ? "" : "You have \(current). "
        guard automatic else { return "Benson looks for a newer release every hour and tells you here. It installs nothing." }
        switch status {
        case .downloading: return "\(have)You can keep using Benson."
        case .ready where hasReminders:
            return "\(have)Restarting now ends the reminders and timers you set. It installs by itself once they are done."
        case .ready: return "\(have)It also installs by itself when you're not using Benson, or when you quit."
        case .installing: return "Benson will be back in a few seconds."
        case .refused: return "The last update did not pass its signature check, so Benson did not install it."
        case .manual: return "This copy of Benson cannot update itself. New releases are shown here with a link."
        case .idle: return "Benson looks for a newer release every hour."
        }
    }
}
