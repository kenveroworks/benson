import AppKit
import Foundation

/// Small, pure decisions used by the app delegate. Kept apart from AppKit wiring so they can be tested.

/// Esc twice (and the abort hotkey) should only do something when Benson is doing something.
/// Pressing Esc twice in another app while Benson is idle used to play the abort chime and hide
/// the undo chip.
public enum KeyboardAbortPolicy {
    public struct Activity: Equatable, Sendable {
        public var phase: JarvisPhase
        public var hasRunningTask: Bool
        public var hasPendingConfirmation: Bool
        public var isSpeaking: Bool
        public var isCommandBarVisible: Bool
        public var isGuideActive: Bool
        public var isRecording: Bool
        public var isReplyStreaming: Bool

        public init(
            phase: JarvisPhase,
            hasRunningTask: Bool = false,
            hasPendingConfirmation: Bool = false,
            isSpeaking: Bool = false,
            isCommandBarVisible: Bool = false,
            isGuideActive: Bool = false,
            isRecording: Bool = false,
            isReplyStreaming: Bool = false
        ) {
            self.phase = phase
            self.hasRunningTask = hasRunningTask
            self.hasPendingConfirmation = hasPendingConfirmation
            self.isSpeaking = isSpeaking
            self.isCommandBarVisible = isCommandBarVisible
            self.isGuideActive = isGuideActive
            self.isRecording = isRecording
            self.isReplyStreaming = isReplyStreaming
        }
    }

    public static func shouldAct(_ activity: Activity) -> Bool {
        if activity.hasRunningTask || activity.hasPendingConfirmation { return true }
        if activity.isSpeaking || activity.isCommandBarVisible || activity.isGuideActive { return true }
        if activity.isRecording || activity.isReplyStreaming { return true }
        switch activity.phase {
        case .listening, .thinking, .acting, .confirming:
            return true
        case .sleeping, .error:
            return false
        }
    }
}

/// When the refining speech model (about 600 MB) is loaded. It used to unload the moment the
/// session slept, so the first command after any pause waited for a reload. It now lingers for a
/// few minutes, unless the Mac is in Low Power Mode or under thermal pressure.
public enum ParakeetResidency {
    public enum Decision: Equatable, Sendable {
        case load
        case unloadNow
        case unloadAfter(seconds: Double)
    }

    /// `needsPreparing`: this version of Benson has not loaded the model yet, and the first time takes many seconds.
    public static func decide(isSessionAwake: Bool, modeUsesParakeet: Bool, power: VoicePowerPolicy, needsPreparing: Bool = false) -> Decision {
        guard modeUsesParakeet else { return .unloadNow }
        if isSessionAwake || needsPreparing { return .load }
        let linger = power.parakeetLingerSeconds
        return linger > 0 ? .unloadAfter(seconds: linger) : .unloadNow
    }
}

/// When the live screen stream runs (and with it the macOS recording indicator). It used to keep running for up to
/// five minutes after Benson went dormant, with OCR on every changed frame. Now:
/// - Dormant: stopped at once.
/// - Awake and listening, thinking, acting or asking: running, and preparing changed frames (OCR for the privacy
///   mask) so the first screenshot is ready.
/// - Awake but idle: kept warm for at most `warmSeconds`, with no background OCR, then stopped until Benson is
///   needed again.
public enum ScreenCaptureResidency {
    public static let warmSeconds: Double = 30

    public enum Decision: Equatable, Sendable {
        /// Run the stream and prepare changed frames in the background.
        case run
        /// Keep a running stream (no background OCR) for at most this long, and start none.
        case warmFor(seconds: Double)
        case stopNow
    }

    public static func decide(isSessionAwake: Bool, phase: JarvisPhase, hasRunningTask: Bool) -> Decision {
        if hasRunningTask { return .run }
        switch phase {
        case .listening, .thinking, .acting, .confirming:
            // Working (a typed command while dormant included).
            return .run
        case .sleeping, .error:
            return isSessionAwake ? .warmFor(seconds: warmSeconds) : .stopNow
        }
    }

    /// Whether the live picture runs at its fast pace in this phase. A command raises it when it begins, and it has to last
    /// while the AI thinks: what moves on screen by itself can only be told at that pace, right before a step. nil: as it was.
    static func isFast(_ phase: JarvisPhase) -> Bool? {
        switch phase {
        case .acting: return true
        case .thinking, .confirming: return nil
        case .sleeping, .listening, .error: return false
        }
    }
}

/// Ad-hoc signed builds get a new code identity on every update, so the Accessibility and Screen
/// Recording switches in System Settings still look on but no longer apply to the new copy.
/// Nothing in the app used to explain that.
public enum PermissionRepair {
    public enum Kind: String, CaseIterable, Sendable {
        case accessibility
        case screenRecording

        public var title: String {
            switch self {
            case .accessibility: return ControlPermission.thisMac.systemName
            case .screenRecording: return "Screen Recording"
            }
        }

        /// The service name `tccutil` expects.
        public var tccService: String {
            switch self {
            case .accessibility: return "Accessibility"
            case .screenRecording: return "ScreenCapture"
            }
        }

        public var settingsURL: String {
            switch self {
            case .accessibility:
                return "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility"
            case .screenRecording:
                return "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture"
            }
        }
    }

    /// Permissions that were granted during setup but are no longer in effect: the signature of
    /// a stale grant. Before setup is complete, a missing permission is just not granted yet.
    public static func staleKinds(
        hasCompletedOnboarding: Bool,
        accessibility: Bool,
        screenRecording: Bool
    ) -> [Kind] {
        guard hasCompletedOnboarding else { return [] }
        var kinds: [Kind] = []
        if !accessibility { kinds.append(.accessibility) }
        if !screenRecording { kinds.append(.screenRecording) }
        return kinds
    }

    public static let explanation =
        "macOS ties these permissions to the exact copy of Benson that asked for them. After an update the switch can still look on in System Settings while it no longer applies. Remove Benson from the list (select it and click the minus button), then turn it on again."

    /// Arguments for `/usr/bin/tccutil`, which clears this app's old entry so macOS asks afresh.
    /// Returns nil for a bundle identifier that is not a plain reverse-DNS name.
    public static func tccutilArguments(kind: Kind, bundleID: String) -> [String]? {
        let trimmed = bundleID.trimmingCharacters(in: .whitespacesAndNewlines)
        let allowed = CharacterSet.alphanumerics.union(CharacterSet(charactersIn: ".-"))
        guard !trimmed.isEmpty,
              trimmed.contains("."),
              trimmed.unicodeScalars.allSatisfy({ allowed.contains($0) }) else {
            return nil
        }
        return ["reset", kind.tccService, trimmed]
    }

    /// Clears Benson's own stale entry for `kind` (user-initiated). Returns true when `tccutil` succeeded.
    @discardableResult
    public static func resetOwnEntry(kind: Kind, bundleID: String? = Bundle.main.bundleIdentifier) -> Bool {
        guard let bundleID, let args = tccutilArguments(kind: kind, bundleID: bundleID) else { return false }
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/tccutil")
        process.arguments = args
        process.standardOutput = Pipe()
        process.standardError = Pipe()
        do {
            try process.run()
            process.waitUntilExit()
            return process.terminationStatus == 0
        } catch {
            return false
        }
    }
}

/// Example commands shown in onboarding, Settings and the command bar placeholder.
public enum ThingsToTry {
    public struct Example: Equatable, Identifiable, Sendable {
        public let phrase: String
        public let note: String
        public var id: String { phrase }
    }

    public static var examples: [Example] { [
        Example(phrase: "\(AssistantName.current), open YouTube", note: "Instant, handled on your Mac"),
        Example(phrase: "What is this?", note: "Explains what is under your cursor"),
        Example(phrase: "Summarize this page", note: "Reads the screen and answers in a card"),
        Example(phrase: "In the background, find out when the next SpaceX launch is", note: "Works in the corner while you carry on"),
        Example(phrase: "Tell me when this download is done", note: "Keeps an eye on it for you"),
        Example(phrase: "Every weekday at 9, open my mail", note: "Does it by itself from then on"),
        Example(phrase: "Make me a small pomodoro timer", note: "An app of your own, in its own window"),
        Example(phrase: "Reply to the last email and say thanks", note: "A multi-step task across apps"),
        Example(phrase: "Type in the chat: running late", note: "Types as you speak"),
        Example(phrase: "Scroll down... more... up", note: "Keeps going without the wake word"),
        Example(phrase: "Undo that", note: "Rewinds \(AssistantName.current)'s last reversible actions"),
        Example(phrase: "Remember that I use Apple Mail for email", note: "Saved to memory.md on your Mac"),
        Example(phrase: "When I say good morning, open Mail then open Calendar", note: "Creates a voice shortcut")
    ] }

    /// How to stop Benson, in one line. Shown wherever examples are shown.
    public static var howToStop: String { "To stop \(AssistantName.current): press Esc twice, say \"stop\", or click the square on the pill." }

    /// Short typed examples that rotate in the command bar placeholder.
    public static func commandBarPlaceholders(name: String) -> [String] { [
        "Ask \(name) anything…",
        "Try: open YouTube",
        "Try: summarize this page",
        "Try: what is this?",
        "Try: reply to the last email and say thanks",
        "Try: when I say good morning, open Mail"
    ] }

    public static func placeholder(forIndex index: Int, name: String) -> String {
        let all = commandBarPlaceholders(name: name)
        return all[((index % all.count) + all.count) % all.count]
    }
}
