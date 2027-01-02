import AppKit
import Combine
import Darwin
import Foundation
import os

public enum LLMProviderChoice: String, CaseIterable, Identifiable, Codable, Sendable {
    case auto = "auto"
    case anthropic = "anthropic"
    case openAI = "openai"
    case openRouter = "openrouter"
    /// The AI is included, and the user signs in to it (`BensonPro`).
    case pro = "pro"
    /// OpenAI on the user's ChatGPT plan, signed in to instead of paid for by key (`ChatGPTPlanClient`).
    case chatGPT = "chatgpt"
    /// DeepSeek itself, by key. The recommended DeepSeek runs through OpenRouter (`DeepSeekCatalog`).
    case deepSeek = "deepseek"
    /// Google itself, by key (`GeminiCatalog`).
    case gemini = "gemini"
    case custom = "custom"

    public var id: String { rawValue }

    public var displayName: String {
        switch self {
        case .auto: return "Auto"
        case .anthropic: return "Anthropic"
        case .openAI: return "OpenAI"
        case .openRouter: return "OpenRouter"
        case .pro: return BensonPro.name
        case .chatGPT: return "ChatGPT"
        case .deepSeek: return "DeepSeek"
        case .gemini: return "Gemini"
        case .custom: return "Custom"
        }
    }

    /// Where it stands in a list of providers: OpenAI is there once, and its API key or the ChatGPT plan is chosen inside.
    public var listed: LLMProviderChoice { self == .chatGPT ? .openAI : self }
}

public enum JarvisPhase: String, Sendable, Equatable {
    case sleeping
    case listening
    case thinking
    case acting
    case confirming
    case error
}

/// On-screen Skydive-style drawing item rendered directly over the desktop.
public struct HUDDrawing: Identifiable, Sendable, Equatable {
    public enum Kind: String, Codable, Sendable {
        case circle
        case box
        case arrow
        case line
        case highlight
        case label
        case ripple
        case underline
        /// A small moving picture (`motion`), with `x`, `y` in its middle.
        case animation
    }

    public let id: UUID
    public internal(set) var kind: Kind
    /// Global macOS screen coordinates (top-left origin).
    public internal(set) var x: Double
    public internal(set) var y: Double
    public internal(set) var endX: Double?
    public internal(set) var endY: Double?
    public internal(set) var width: Double
    public internal(set) var height: Double
    public internal(set) var label: String?
    public let colorHex: String?
    public let persist: Bool
    /// It marks something that was found on the screen, so it stays exactly there.
    var isOnTarget = false
    /// The words of a label fill its width and height, instead of having the usual size.
    var fillsItsSize = false
    /// The picture it is part of: what was drawn together stays together when the user drags it.
    var sheet: UUID?
    /// How far the user has dragged it from where it was laid out.
    var dragged = CGVector.zero
    /// The user has seen how it was drawn: on another display it is there at once.
    var isDrawn = false
    var motion: InkMotion?

    public init(
        id: UUID = UUID(),
        kind: Kind,
        x: Double,
        y: Double,
        endX: Double? = nil,
        endY: Double? = nil,
        width: Double = 48,
        height: Double = 48,
        label: String? = nil,
        colorHex: String? = nil,
        persist: Bool = false
    ) {
        self.id = id
        self.kind = kind
        self.x = x
        self.y = y
        self.endX = endX
        self.endY = endY
        self.width = width
        self.height = height
        self.label = label
        self.colorHex = colorHex
        self.persist = persist
    }
}

public enum PushToTalkTrigger: String, CaseIterable, Identifiable, Codable, Sendable {
    case off = "off"
    case rightCmdOption = "rightCmdOption"
    case rightOption = "rightOption"
    case fnKey = "fnKey"

    public var id: String { rawValue }

    public var displayName: String {
        switch self {
        case .off: return "Off"
        case .rightCmdOption: return "Right ⌘+⌥"
        case .rightOption: return "Right ⌥"
        case .fnKey: return "Fn / Globe"
        }
    }
}

public enum PushToTalkMode: String, CaseIterable, Identifiable, Codable, Sendable {
    case command = "command"
    case smartDictation = "smartDictation"

    public var id: String { rawValue }

    public var displayName: String {
        switch self {
        case .command: return "Voice Command"
        case .smartDictation: return "Smart Dictation"
        }
    }
}

struct CommandBarShortcut {
    /// Nil when the user wants no key for it.
    let selected: KeyCombo?
    /// macOS would not give Benson the key.
    let isFailed: Bool

    var name: String? { isFailed ? nil : selected?.name }
    /// How to type with it. One press is for talking.
    var typingHint: String? { name.map { "\($0) twice" } }
    var placeholder: String { typingHint.map { "Command (or press \($0))" } ?? "Type a command" }

    var warning: String? {
        guard isFailed, let selected else { return nil }
        return "\(AssistantName.current) couldn’t register \(selected.name). Another app may be using it. Choose a different shortcut, or type to \(AssistantName.current) from its menu."
    }
}

/// Where the floating status pill sits along the top of the screen. It can be dragged between
/// the three slots so it never covers what the user is reading.
public enum StatusPillPlacement: String, CaseIterable, Identifiable, Codable, Sendable {
    case topLeft = "topLeft"
    case topCenter = "topCenter"
    case topRight = "topRight"

    public var id: String { rawValue }

    public var displayName: String {
        switch self {
        case .topLeft: return "Top Left"
        case .topCenter: return "Top Center"
        case .topRight: return "Top Right"
        }
    }
}

/// What the card with a question shows of its answer.
enum QuestionAnswer: Equatable {
    case none
    /// It sounded like a yes and is being checked: the button is pressed in.
    case heard
    /// A clear yes was said, and nothing has followed it so far. It looks like `yes` already.
    case coming
    /// The button turns green and a tick is drawn on it.
    case yes(always: Bool)
    case leaving(always: Bool)
    /// The other button turns red, with a cross.
    case no(isLeaving: Bool)

    static let tickSeconds = 0.30
    static let leastTickSeconds = 0.12
    static let leaveSeconds = 0.15

    var isYes: Bool { isYesOnce || isYesAlways }
    var isYesOnce: Bool { self == .coming || self == .yes(always: false) || self == .leaving(always: false) }
    var isYesAlways: Bool { self == .yes(always: true) || self == .leaving(always: true) }
    var isNo: Bool { self == .no(isLeaving: false) || self == .no(isLeaving: true) }
    var isGiven: Bool { (isYes || isNo) && self != .coming }
    var isLeaving: Bool { self == .leaving(always: false) || self == .leaving(always: true) || self == .no(isLeaving: true) }
}

public struct PendingConfirmation: Sendable, Equatable {
    public let summary: String
    public let reason: String
    public let commandPreview: String
    /// Optional global macOS top-left rect highlighted by the pulsing amber Pre-Flight Spotlight (C11a).
    public let targetRect: CGRect?
    public let canAlwaysAllow: Bool
    /// A message that is typed and waits to be sent.
    public let isMessage: Bool
    /// The message holds something that must not go out by accident: Allow and Deny instead of a light question.
    public let isSensitive: Bool
    /// What a command or a script does, in words. The card never shows the command.
    public let plain: PlainWords?
    /// Benson's own question about the message.
    public let question: String?
    /// `SafetyRisk.isMinor`.
    public let isMinor: Bool
    /// The button this is about, when it leaves or closes something. Its name is a yes too: "leave".
    public let leaves: String?
    /// The button that stays, when an app's own question is on the card.
    public let stays: String?
    /// `SafetyRisk.sendsTo`.
    public let sendsTo: SendPlace?
    /// `SafetyRisk.goes`.
    public let goes: String?
    /// A yes opens or reads a page, and nothing is sent, changed or run.
    public var onlyOpens = false

    public init(
        summary: String,
        reason: String,
        commandPreview: String,
        targetRect: CGRect? = nil,
        canAlwaysAllow: Bool = false,
        isMessage: Bool = false,
        isSensitive: Bool = false,
        plain: PlainWords? = nil,
        question: String? = nil,
        isMinor: Bool = false,
        leaves: String? = nil,
        stays: String? = nil,
        sendsTo: SendPlace? = nil,
        goes: String? = nil
    ) {
        self.isMinor = isMinor
        (self.leaves, self.stays, self.sendsTo, self.goes) = (leaves, stays, sendsTo, goes)
        self.summary = summary
        self.reason = reason
        self.commandPreview = commandPreview
        self.targetRect = targetRect
        self.canAlwaysAllow = canAlwaysAllow
        self.isMessage = isMessage
        self.isSensitive = isSensitive
        self.plain = plain
        self.question = question
    }

    /// One of its buttons by its name and nothing else, as "leave" or "yes, leave please": true for the one that goes on, false for
    /// the one that stays.
    func button(namedIn heard: String, wakeWord: String) -> Bool? {
        let said = DialogConsequencePolicy.words(heard), name = DialogConsequencePolicy.words(wakeWord)
        func isNamed(_ button: String?) -> Bool {
            button.map { DialogConsequencePolicy.isName(said, of: DialogConsequencePolicy.words($0), wakeWord: name) } ?? false
        }
        return isNamed(leaves ?? goes) ? true : isNamed(stays) ? false : nil
    }

    /// Whether Benson may say this out loud while the card is open: the microphone may hear it, so no button is named in it.
    func namesNoButton(_ text: String) -> Bool {
        let said = Set(DialogConsequencePolicy.words(text))
        return [leaves ?? goes, stays].compactMap { $0 }.allSatisfy { said.isDisjoint(with: DialogConsequencePolicy.words($0)) }
    }
}

public struct PermissionStatus: Sendable, Equatable {
    public var microphone: Bool = false
    public var speechRecognition: Bool = false
    public var accessibility: Bool = false
    public var screenRecording: Bool = false
    /// Input Monitoring. Only the event-tap shortcuts need it (Esc twice, push-to-talk); the
    /// Carbon hotkeys (command bar, Option+Esc) work without it.
    public var inputMonitoring: Bool = false
}

public struct TokenUsageStats: Codable, Sendable, Equatable {
    public var totalInputTokens: Int = 0
    public var totalCachedReadTokens: Int = 0
    public var totalOutputTokens: Int = 0
    public var totalEstimatedUSD: Double = 0

    public init(
        totalInputTokens: Int = 0,
        totalCachedReadTokens: Int = 0,
        totalOutputTokens: Int = 0,
        totalEstimatedUSD: Double = 0
    ) {
        self.totalInputTokens = totalInputTokens
        self.totalCachedReadTokens = totalCachedReadTokens
        self.totalOutputTokens = totalOutputTokens
        self.totalEstimatedUSD = totalEstimatedUSD
    }

    public var cacheHitPercent: Int {
        let denom = totalInputTokens + totalCachedReadTokens
        guard denom > 0 else { return 0 }
        return Int((Double(totalCachedReadTokens) / Double(denom) * 100.0).rounded())
    }

    public var formattedCost: String { CostParts(totalEstimatedUSD).text }
}

/// A cost the way a price tag shows it: the whole dollars large, the rest beside them. Most commands cost less than a cent,
/// so what is below ten cents is told in cents.
struct CostParts: Equatable {
    var sign = "", whole = "", rest = ""
    var text: String { sign + whole + rest }

    init(_ usd: Double) {
        let usd = usd.isFinite ? max(0, usd) : 0
        let cents = String(format: "%.1f", usd * 100)
        if usd > 0, cents == "0.0" {
            (sign, whole, rest) = ("<", "0.1", "\u{00A2}")
        } else if usd > 0, usd * 100 < 9.95 {
            (whole, rest) = (cents, "\u{00A2}")
        } else {
            let dollars = String(format: "%.2f", usd)
            (sign, whole, rest) = ("$", String(dollars.dropLast(3)), String(dollars.suffix(3)))
        }
    }
}

/// How long the user and Benson are at something: it hears them, thinks, works or waits for a yes. Waiting for the next
/// command is not that.
struct TimeTogether {
    /// A question nobody answers, or a microphone that hears a television, is not time together.
    static let longestWait = 60.0
    private var phase = JarvisPhase.sleeping
    private var since = 0.0
    var isLive = false

    /// The seconds that `phase` lasted before this one.
    mutating func turned(to next: JarvisPhase, at now: Double) -> Double {
        defer { (phase, since) = (next, now) }
        let lasted = max(0, now - since)
        if isLive { return lasted }
        switch phase {
        case .thinking, .acting: return lasted
        case .listening, .confirming: return min(lasted, Self.longestWait)
        case .sleeping, .error: return 0
        }
    }

    static func text(_ seconds: Double) -> String {
        let minutes = Int((seconds / 60).rounded())
        if minutes == 0 { return seconds > 0 ? "< 1 min" : "0 min" }
        return minutes < 60 ? "\(minutes) min" : minutes % 60 == 0 ? "\(minutes / 60) h" : "\(minutes / 60) h \(minutes % 60) min"
    }
}

public struct DailyUsageBucket: Codable, Sendable, Equatable {
    public let dayKey: String
    public var stats: TokenUsageStats
    /// What each provider cost that day. Days that an earlier version kept have none.
    public var usdByProvider: [String: Double]?
    /// How long Benson was talked to or at work that day, and how many commands it got. Nil before that was counted.
    var seconds: Double?
    var commands: Int?

    public init(dayKey: String, stats: TokenUsageStats, usdByProvider: [String: Double]? = nil) {
        self.dayKey = dayKey
        self.stats = stats
        self.usdByProvider = usdByProvider
    }
}

/// Pure, privacy-safe rolling spend ledger (stores ONLY daily token/USD totals, zero prompts or transcripts).
public enum RollingUsageLedger {
    /// How many days are kept. The number in the menu bar is that of the last 30.
    public static let daysKept = 90

    public static func dayKey(for date: Date) -> String {
        let comps = Calendar.current.dateComponents([.year, .month, .day], from: date)
        let y = comps.year ?? 2026
        let m = comps.month ?? 1
        let d = comps.day ?? 1
        return String(format: "%04d-%02d-%02d", y, m, d)
    }

    public static func cutoffDayKey(now: Date = Date(), maxDays: Int = 30) -> String {
        let clamped = max(1, maxDays)
        let cutoff = Calendar.current.date(byAdding: .day, value: -(clamped - 1), to: now) ?? now
        return dayKey(for: cutoff)
    }

    public static func pruned(_ buckets: [DailyUsageBucket], now: Date = Date(), maxDays: Int = daysKept) -> [DailyUsageBucket] {
        let cutoff = cutoffDayKey(now: now, maxDays: maxDays)
        return buckets
            .filter { $0.dayKey >= cutoff }
            .sorted { $0.dayKey < $1.dayKey }
    }

    public static func record(
        into buckets: [DailyUsageBucket],
        inputTokens: Int,
        cachedReadTokens: Int,
        outputTokens: Int,
        estimatedUSD: Double,
        provider: String,
        now: Date = Date(),
        maxDays: Int = daysKept
    ) -> [DailyUsageBucket] {
        var next = pruned(buckets, now: now, maxDays: maxDays)
        let today = dayKey(for: now)
        let paid = estimatedUSD > 0 && !provider.isEmpty ? [provider: estimatedUSD] : nil
        if let idx = next.firstIndex(where: { $0.dayKey == today }) {
            if let paid { next[idx].usdByProvider = (next[idx].usdByProvider ?? [:]).merging(paid, uniquingKeysWith: +) }
            next[idx].stats.totalInputTokens += inputTokens
            next[idx].stats.totalCachedReadTokens += cachedReadTokens
            next[idx].stats.totalOutputTokens += outputTokens
            next[idx].stats.totalEstimatedUSD += estimatedUSD
        } else {
            next.append(DailyUsageBucket(
                dayKey: today,
                stats: TokenUsageStats(
                    totalInputTokens: inputTokens,
                    totalCachedReadTokens: cachedReadTokens,
                    totalOutputTokens: outputTokens,
                    totalEstimatedUSD: estimatedUSD
                ),
                usdByProvider: paid
            ))
        }
        return next
    }

    /// Anthropic and OpenAI stand in for each other when one of them is overloaded: the model that answered says who is paid.
    static func paid(_ label: String, model: String) -> String {
        guard label == "Anthropic" || label == "OpenAI" else { return label }
        return model.lowercased().hasPrefix("claude") ? "Anthropic" : "OpenAI"
    }

    /// Stands for what an earlier version counted without saying who was paid.
    static let notSplit = "Before this update"

    /// What each provider cost, the most first, and what nobody can split up any more at the end. Empty when nothing is known.
    static func byProvider(_ buckets: [DailyUsageBucket], now: Date = Date(), maxDays: Int = 30) -> [(name: String, usd: Double)] {
        var sums: [String: Double] = [:], rest = 0.0
        for bucket in pruned(buckets, now: now, maxDays: maxDays) {
            let named = bucket.usdByProvider ?? [:]
            sums.merge(named, uniquingKeysWith: +)
            rest += bucket.stats.totalEstimatedUSD - named.values.reduce(0, +)
        }
        guard !sums.isEmpty else { return [] }
        let list = sums.map { (name: $0.key, usd: $0.value) }.sorted { ($1.usd, $0.name) < ($0.usd, $1.name) }
        return rest < 0.0005 ? list : list + [(notSplit, rest)]
    }

    static func recordTime(into buckets: [DailyUsageBucket], seconds: Double = 0, commands: Int = 0, now: Date = Date()) -> [DailyUsageBucket] {
        var next = pruned(buckets, now: now)
        let today = dayKey(for: now)
        let at = next.firstIndex { $0.dayKey == today } ?? next.count
        if at == next.count { next.append(DailyUsageBucket(dayKey: today, stats: TokenUsageStats())) }
        next[at].seconds = (next[at].seconds ?? 0) + seconds
        next[at].commands = (next[at].commands ?? 0) + commands
        return next
    }

    static func time(in buckets: [DailyUsageBucket], days: Int, now: Date = Date()) -> (seconds: Double, commands: Int) {
        pruned(buckets, now: now, maxDays: days).reduce((0, 0)) { ($0.0 + ($1.seconds ?? 0), $0.1 + ($1.commands ?? 0)) }
    }

    /// Estimated spend recorded for one day (`dayKey`), or 0.
    public static func spend(onDay dayKey: String, in buckets: [DailyUsageBucket]) -> Double {
        buckets.first(where: { $0.dayKey == dayKey })?.stats.totalEstimatedUSD ?? 0
    }

    public static func aggregate(_ buckets: [DailyUsageBucket], now: Date = Date(), maxDays: Int = 30) -> TokenUsageStats {
        var total = TokenUsageStats()
        for bucket in pruned(buckets, now: now, maxDays: maxDays) {
            total.totalInputTokens += bucket.stats.totalInputTokens
            total.totalCachedReadTokens += bucket.stats.totalCachedReadTokens
            total.totalOutputTokens += bucket.stats.totalOutputTokens
            total.totalEstimatedUSD += bucket.stats.totalEstimatedUSD
        }
        return total
    }
}

/// Isolated high-frequency popover metrics (`micLevel`, `lastHeardPreview`, `memoryMB`) updated ONLY while
/// the menu-bar popover / Settings view is actually visible — eliminates 24/7 idle SwiftUI invalidations.
@MainActor
public final class PopoverMetricsState: ObservableObject {
    public static let shared = PopoverMetricsState()

    @Published public var micLevel: Float = 0
    @Published public var lastHeardPreview: String = ""
    @Published public var memoryMB: Int = 0

    private nonisolated static let visibilityLock = OSAllocatedUnfairLock(initialState: false)
    private nonisolated static let popoverFrameLock = OSAllocatedUnfairLock<CGRect?>(initialState: nil)
    private var visibleRefCount: Int = 0
    private var bufferedHeardPreview: String = ""

    /// Callback wired by `JarvisAppDelegate` to dismiss the Settings popover and yield focus back to the user's app.
    public var onRequestCloseSettingsPopover: (() -> Void)?
    /// Callback wired by `JarvisAppDelegate` to open the menu-bar popover (e.g. from the pill).
    public var onRequestOpenSettingsPopover: (() -> Void)?
    /// Callback wired by `JarvisAppDelegate` to open the Settings window on a page (e.g. Model & Keys
    /// from a reply-card "Add Key" chip).
    public var onRequestOpenSettingsWindow: ((SettingsPage) -> Void)?

    /// Opens the Settings window on `page`, or the popover when the window is not wired (tests).
    public func openSettings(page: SettingsPage) {
        if let open = onRequestOpenSettingsWindow {
            open(page)
        } else {
            onRequestOpenSettingsPopover?()
        }
    }

    private init() {}

    /// Thread-safe ~4 ns visibility check for the real-time CoreAudio input tap thread (avoids idle `@MainActor` tasks).
    public nonisolated static var isVisibleForAudioTap: Bool {
        visibilityLock.withLock { $0 }
    }

    /// Thread-safe ~6 ns geometric check for Accessibility hit-testing: returns `true` ONLY when Benson's Settings
    /// popover is genuinely open AND `point` falls inside it (or frame is not yet known).
    public nonisolated static func isPointInsideOpenSettingsPopover(_ point: CGPoint, padding: CGFloat = 12) -> Bool {
        guard visibilityLock.withLock({ $0 }) else { return false }
        guard let rect = popoverFrameLock.withLock({ $0 }) else { return true }
        return rect.insetBy(dx: -padding, dy: -padding).contains(point)
    }

    public var isVisible: Bool {
        visibleRefCount > 0
    }

    public var currentHeardPreview: String {
        bufferedHeardPreview
    }

    /// Authoritative popover open/close state update (immune to SwiftUI `.onDisappear` non-firing on reused NSPopover views).
    public func setPopoverVisible(_ visible: Bool, cgFrame: CGRect? = nil) {
        visibleRefCount = visible ? 1 : 0
        Self.visibilityLock.withLock { $0 = visible }
        Self.popoverFrameLock.withLock { $0 = visible ? cgFrame : nil }
        if visible {
            if lastHeardPreview != bufferedHeardPreview {
                lastHeardPreview = bufferedHeardPreview
            }
        } else if micLevel != 0 {
            micLevel = 0
        }
    }

    public func retainVisibility() {
        visibleRefCount += 1
        Self.visibilityLock.withLock { $0 = true }
        if lastHeardPreview != bufferedHeardPreview {
            lastHeardPreview = bufferedHeardPreview
        }
    }

    public func releaseVisibility() {
        visibleRefCount = max(0, visibleRefCount - 1)
        if visibleRefCount == 0 {
            Self.visibilityLock.withLock { $0 = false }
            Self.popoverFrameLock.withLock { $0 = nil }
            if micLevel != 0 {
                micLevel = 0
            }
        }
    }

    public func updateMicLevelIfVisible(_ level: Float) {
        guard isVisible else { return }
        if abs(micLevel - level) > 0.002 || (level == 0 && micLevel != 0) {
            micLevel = level
        }
    }

    public func updateHeardPreviewIfVisible(_ preview: String) {
        bufferedHeardPreview = preview
        guard isVisible else { return }
        if lastHeardPreview != preview {
            lastHeardPreview = preview
        }
    }
}

/// Isolated high-frequency cursor overlay state so 60 Hz cursor glides redraw ONLY the tiny cursor layer,
/// never invalidating `AppState` (SettingsView, StatusPill, HUD drawings, or reply pills).
@MainActor
public final class CursorOverlayState: ObservableObject {
    public static let shared = CursorOverlayState()

    @Published public var agentCursorPoint: CGPoint? = nil
    @Published public var agentCursorClickTick: Int = 0

    private init() {}
}

/// Isolated ~20 Hz listening voice-level state so following the voice moves ONLY the rings of Benson's mark
/// while `phase == .listening`, and the wave on a card that waits for an answer (0% idle cost when sleeping, thinking, or acting).
@MainActor
public final class VoiceMeterState: ObservableObject {
    public static let shared = VoiceMeterState()

    @Published public var level: Float = 0
    /// The last few levels, the newest first: a wave shows them side by side.
    private(set) var recent = VoiceMeterState.silence
    static let silence = [Float](repeating: 0, count: 7)

    private init() {}

    public func update(_ raw: Float) {
        let clamped: Float = raw.isFinite ? min(1, max(0, raw)) : 0
        recent = clamped == 0 ? Self.silence : [clamped] + recent.dropLast()
        if abs(level - clamped) > 0.002 || (clamped == 0 && level != 0) || (clamped == 1 && level != 1) {
            level = clamped
        }
    }
}

@MainActor
public final class AppState: ObservableObject {
    public static let shared = AppState()

    // Live runtime state
    @Published public var phase: JarvisPhase = .sleeping {
        didSet { if oldValue != phase { handlePhaseChanged(from: oldValue) } }
    }
    /// Listening without the name. `OpenMicWindow` says for how long.
    @Published public var isSessionAwake: Bool = false {
        didSet { if !isSessionAwake { staysOn = false } }
    }
    /// Turned on with its key: `isSessionAwake` until it is turned off, however long that is (`OnOff`).
    var staysOn = false
    /// The microphone is off, but Benson is on: a task goes on, and you can type. Saved, so that a restart, such as the one
    /// for an update, does not open the microphone again.
    @Published public var isMuted: Bool {
        didSet {
            if oldValue != isMuted { UserDefaults.standard.set(isMuted, forKey: Self.mutedKey) }
            if oldValue, !isMuted { WakeAndSTTManager.shared.microphoneIsWantedAgain() }
        }
    }
    nonisolated static let mutedKey = "jarvis.isMuted"
    /// Said by the bar for a moment, where it would otherwise be gone.
    @Published var barNote: String?
    private var barNoteTask: Task<Void, Never>?
    /// Benson is watching the user do a task (`ShowingDesk`).
    @Published var showing: ShowingSign?
    /// Benson is taking notes (`NotesDesk`), and what came of them.
    @Published var notes: NoteSign?
    /// The user talks with a live model (`LiveDesk`).
    @Published private(set) var liveSign: LiveSign?
    var live: LiveSign? {
        get { liveSign }
        set { if liveSign != newValue { liveSign = newValue } }
    }
    @Published var noteCard: NoteCard?
    /// The user is in a call, and a card asks whether Benson should take notes of it (`CallOffer`).
    @Published var offersNotes = false
    /// The Mac's own language, while a card asks whether Benson should learn it (`LanguageOffer`).
    @Published var offeredLanguage: SpokenLanguages.Language?
    /// The mascot is glad for a moment, because a task went well.
    @Published private(set) var isSmiling = false
    private var smileTask: Task<Void, Never>?
    /// The master listening switch. Persisted, so turning it off survives a relaunch or login.
    @Published public var isWakeListeningEnabled: Bool {
        didSet {
            UserDefaults.standard.set(isWakeListeningEnabled, forKey: "jarvis.wakeListeningEnabled")
            // Off is off, and on starts with the microphone on.
            if oldValue != isWakeListeningEnabled { isMuted = false; OnOff.comesBackMuted = false }
            if oldValue, !isWakeListeningEnabled { ToDoList.shared.barGoes() }
        }
    }
    /// macOS is taking its time to open the microphone, so nothing said now is heard.
    @Published var isMicrophoneStarting = false
    /// Set while the microphone cannot be started, so the failure is visible instead of only logged.
    @Published public var micFailureNote: String? = nil
    /// Plain-language summary of the most recent failure, shown in the menu-bar tooltip.
    @Published public var lastErrorSummary: String? = nil
    public private(set) var lastErrorAt: Date? = nil
    /// Short label for the pill's error state ("Key rejected", "Offline"); cleared when the pill hides.
    @Published public var errorPillLabel: String? = nil
    /// The most recent voice command as heard, shown when hovering the status pill. RAM only.
    @Published public var lastHeardCommand: String = ""
    public private(set) var lastHeardCommandAt: Date? = nil
    /// One-line stage timings for the last finished turn (endpoint, STT, first token, first action, done).
    @Published public var lastTurnTimingSummary: String = ""
    /// 0...1 while the voice pack is downloading; nil otherwise.
    @Published public var parakeetDownloadFraction: Double? = nil
    /// True while listening is paused because the Mac is locked or the display is asleep.
    @Published public var isListeningPausedForLock: Bool = false
    /// True when open-mic follow-ups are being held back because media is playing through the speakers.
    @Published public var isOpenMicHeldForMedia: Bool = false
    /// Voice ID has just taken what was said for someone else's voice. The bar says so, or it would look as if Benson
    /// had stopped working.
    @Published public private(set) var isVoiceIDRejectionShown = false
    private(set) var voiceIDRejectionNote = ""

    /// Backwards-compatible accessors routed to isolated `PopoverMetricsState` (zero `AppState` invalidations!).
    public var lastHeardPreview: String {
        get { PopoverMetricsState.shared.currentHeardPreview }
        set { PopoverMetricsState.shared.updateHeardPreviewIfVisible(newValue) }
    }
    public var micLevel: Float {
        get { PopoverMetricsState.shared.micLevel }
        set { PopoverMetricsState.shared.updateMicLevelIfVisible(newValue) }
    }

    /// Shown ONLY when Jarvis asks a clarifying question, answers a factual question, explains a drawing, or hits an error.
    @Published public var replyText: String? = nil {
        didSet { if replyText != oldValue { replyTip = nil } }
    }
    /// What stands small under the reply (`Tip`), and goes with it.
    @Published private(set) var replyTip: String?
    /// The button on the reply belongs to a tip, so nothing is lost when the reply goes.
    var isReplyButtonATips: Bool { replyTip != nil || Tip.allCases.contains { $0.text == replyText } }
    /// The reply is heard and not shown as well (`SpokenReplyPolicy`).
    @Published public private(set) var isReplyOnlySpoken = false
    /// The reply as the card shows it.
    var replyCardText: String? { isReplyOnlySpoken ? nil : replyText }
    /// Optional global macOS top-left coordinate to anchor the reply card beside a drawing or target.
    @Published public var replyAnchorPoint: CGPoint? = nil
    /// Optional global macOS top-left rect (focused input, modal, or last target) the unanchored reply card should avoid covering.
    @Published public var replyAvoidRect: CGRect? = nil
    /// True when the screen region behind the reply card is dark (inverts to crisp white card with black text).
    @Published public var replyUseLightSurface: Bool = false
    /// True while `replyText` is actively receiving live SSE deltas (prevents resetting the typewriter reveal).
    @Published public var isReplyStreaming: Bool = false
    /// Optional compact single-action button shown inside the reply card (e.g. "Show", "Focus", "Add Key").
    @Published public var replyActionLabel: String? = nil
    public var replyAction: (@MainActor () -> Void)? = nil
    /// RAM-only copy of the most recent reply for quick recall/copy from the menu bar (never written to disk).
    @Published public var lastReplyText: String? = nil
    @Published public var drawings: [HUDDrawing] = []
    private var drawingsOwnerPID: pid_t? = nil
    /// The Space they were drawn on.
    private var drawingsSpace: Int? = nil
    /// The user is on another desktop now: the drawings wait on theirs, out of sight.
    @Published var areDrawingsAway = false
    var drawingsInSight: [HUDDrawing] { areDrawingsAway ? [] : drawings }
    /// What is drawn now belongs to this picture.
    private var drawingsSheet = UUID()
    /// The user has hold of them: they don't go away in the middle of it.
    var isDraggingDrawings = false

    /// Backwards-compatible accessors routed to isolated `CursorOverlayState` (60 Hz glides never invalidate `AppState`!).
    public var agentCursorPoint: CGPoint? {
        get { CursorOverlayState.shared.agentCursorPoint }
        set { CursorOverlayState.shared.agentCursorPoint = newValue }
    }
    public var agentCursorClickTick: Int {
        get { CursorOverlayState.shared.agentCursorClickTick }
        set { CursorOverlayState.shared.agentCursorClickTick = newValue }
    }

    @Published public var pendingConfirmation: PendingConfirmation? {
        didSet {
            if pendingConfirmation != oldValue {
                if MessageDraft.shared.isOpen { MessageDraft.shared.words = nil }
                AwayNotes.shared.asked(pendingConfirmation)
            }
            guard pendingConfirmation != nil, pendingConfirmation != oldValue else { return }
            answeredQuestion = nil
            questionAnswer = .none
            cardTalk = CardTalk.State()
        }
    }
    /// What the user asked about the open card, and the answers. They stand below it.
    @Published var cardTalk = CardTalk.State()
    /// The question that was just answered, while its card shows the tick or the cross. The task goes on meanwhile.
    @Published private(set) var answeredQuestion: PendingConfirmation?
    @Published private(set) var questionAnswer: QuestionAnswer = .none
    /// The question whose card is on the screen, answered or not.
    var questionOnScreen: PendingConfirmation? { pendingConfirmation ?? answeredQuestion }
    /// The bar is on screen although there is nothing to do.
    var barRests: Bool { isMuted || isWakeListeningEnabled && (isSessionAwake || RestingTypeBarSettings.isEnabled()) }
    /// An answer said out loud is heard: the microphone is on.
    var hearsAnswers: Bool { isWakeListeningEnabled && !isMuted && !isListeningPausedForLock }

    /// The live words sound like a yes, or no longer do. The button shows it at once, before it is certain.
    func soundsLikeYes(_ does: Bool) {
        let answer: QuestionAnswer = does ? .heard : .none
        // The live words come late: a clear yes may have turned the button green already.
        guard pendingConfirmation != nil, questionAnswer != answer, questionAnswer != .coming else { return }
        questionAnswer = answer
    }

    /// A clear yes was said: the button turns green at once, a moment before the yes counts. It goes back when more follows.
    func yesIsComing(_ does: Bool) {
        guard pendingConfirmation != nil, (questionAnswer == .coming) != does else { return }
        questionAnswer = does ? .coming : .none
        greenSince = does ? .now : nil
    }
    private var greenSince: ContinuousClock.Instant?

    /// Call these before the question goes, so that its card never blinks.
    func showYes(always: Bool) { show(.yes(always: always), then: .leaving(always: always)) }
    func showNo() { show(.no(isLeaving: false), then: .no(isLeaving: true)) }
    /// The card of this question comes back for the tick, unless another question is open.
    func showYesTo(_ question: PendingConfirmation) {
        if pendingConfirmation == nil { show(.yes(always: false), then: .leaving(always: false), to: question) }
    }

    private func show(_ answer: QuestionAnswer, then leaving: QuestionAnswer, to about: PendingConfirmation? = nil) {
        guard let question = about ?? pendingConfirmation else { return }
        // The tick is there already when the yes was seen coming.
        let shown = questionAnswer == .coming ? greenSince.map { (ContinuousClock.now - $0) / .seconds(1) } ?? 0 : 0
        let rest = max(QuestionAnswer.leastTickSeconds, QuestionAnswer.tickSeconds - shown)
        questionAnswer = answer
        answeredQuestion = question
        Task { @MainActor [weak self] in
            for (seconds, next) in [(rest, leaving), (QuestionAnswer.leaveSeconds, .none)] {
                try? await Task.sleep(for: .seconds(seconds))
                // Another question has taken its place.
                guard let self, self.pendingConfirmation == nil, self.answeredQuestion == question else { return }
                if next == .none { self.answeredQuestion = nil }
                self.questionAnswer = next
            }
        }
    }
    /// C16a: Deterministic single-line status narration shown inside the top pill (0 extra tokens).
    @Published public var liveStatusText: String = "" {
        didSet {
            guard liveStatusText != oldValue else { return }
            if phase == .acting, !liveStatusText.isEmpty,
               liveStatusText != "Noted", liveStatusText != "Thinking", liveStatusText != StatusPillController.thinkingHarderLabel,
               !StatusPillController.isEffortLabel(liveStatusText) {
                StageTimingRecorder.shared.mark(.firstAction)
            }
            // "Opening" gets the known app or site the command named, once. Every other verb is shown bare.
            if liveStatusText == "Opening", !pendingPillTarget.isEmpty {
                liveStatusTarget = pendingPillTarget
                pendingPillTarget = ""
            } else if !liveStatusTarget.isEmpty {
                liveStatusTarget = ""
            }
        }
    }
    /// Known app or site named by the current command, waiting for the first "Opening" step.
    private var pendingPillTarget: String = ""

    /// Looks for a known app or site in a user command, for the pill's "Opening YouTube".
    public func notePillTargetCandidate(fromCommand command: String) {
        pendingPillTarget = StatusPillController.knownTarget(inCommand: command) ?? ""
    }
    /// Optional known target for the pill's verb ("YouTube" in "Opening YouTube"). Only ever an app
    /// or site name Benson resolved itself, never transcript or on-screen text.
    @Published public var liveStatusTarget: String = ""
    /// Brief (~1 s) emerald stroke flash on the status pill acknowledging a live steering note.
    @Published public var steeringNotedFlash: Bool = false
    /// Benson stopped starting new actions because the user is speaking (see `VoiceHoldPolicy`).
    @Published public var isHoldingForVoice: Bool = false
    /// True while a task is paused because the user took the mouse (the status pill shows a Resume button).
    @Published public var pausedByUserTakeover: Bool = false
    /// C13: Compact clickable Mini-PiP preview of background CDP browser actions.
    @Published public var backgroundPiPThumbnail: Data? = nil
    @Published public var backgroundPiPTabID: String? = nil
    @Published public var backgroundPiPTabTitle: String = ""
    /// C11b: Brief 4s `↩ Undo` chip shown right after completing reversible actions.
    @Published public var canUndoLastTask: Bool = false
    @Published public var lastTaskUndoSummary: String = ""
    @Published public var undoChipDuration: Double = 4.2
    @Published public var undoChipStartedAt: Date? = nil
    /// The undo chip after its press: held in while things are taken back, then a tick.
    @Published private(set) var undoAnswer: QuestionAnswer = .none
    @Published public var isUndoHoverPaused: Bool = false
    /// What Benson keeps an eye on (`WatchDesk`). nil when nothing.
    @Published public var activeWatcherSummary: String? = nil
    /// Voice screen recording state + optional countdown seconds.
    @Published public var isScreenRecording: Bool = false
    @Published public var screenRecordingCountdown: Int? = nil
    @Published public var recentLog: [String] = []
    @Published public var permissions = PermissionStatus()

    public var memoryMB: Int {
        get { PopoverMetricsState.shared.memoryMB }
        set { PopoverMetricsState.shared.memoryMB = newValue }
    }
    @Published public var lastLatencyMs: Int = 0 {
        didSet {
            // Instant local commands from the open mic never change `phase`, so the task-latency
            // update is their "done" signal for stage timings.
            if phase == .sleeping { finishStageTimingIfDispatched() }
        }
    }
    @Published public var sessionTurnCount: Int = 0
    /// This session goes on from the one before Benson was closed.
    @Published public var remembersEarlierConversation = false
    @Published public var usageStats = TokenUsageStats()
    @Published public var monthlyUsageStats = TokenUsageStats()
    /// Benson stops before the next paid model call once today's spend reaches this (see `SpendingGuard`).
    @Published public var dailySpendLimitUSD: Double = SpendingGuard.defaultDailyLimitUSD {
        didSet { UserDefaults.standard.set(dailySpendLimitUSD, forKey: "jarvis.dailySpendLimitUSD") }
    }
    private static let extraSpendingKey = "jarvis.extraSpendingToday"
    private var extraSpending = ExtraSpendingToday()
    /// The daily limit plus what the person allowed on top of it today.
    public var spendLimitTodayUSD: Double {
        dailySpendLimitUSD + extraSpending.usd(on: RollingUsageLedger.dayKey(for: Date()))
    }
    /// The person said yes at the limit: as much again, for today only. Kept over a restart.
    public func allowMoreSpendingToday() {
        let amount = SpendingGuard.amountToAllow(
            moreUSD: dailySpendLimitUSD,
            todaySpendUSD: todaySpendUSD,
            limitTodayUSD: spendLimitTodayUSD
        )
        extraSpending = extraSpending.allowing(amount, on: RollingUsageLedger.dayKey(for: Date()))
        if let data = try? JSONEncoder().encode(extraSpending) {
            UserDefaults.standard.set(data, forKey: Self.extraSpendingKey)
        }
        appendLog("Spending limit for today raised to \(SpendingGuard.formatUSD(spendLimitTodayUSD))")
    }
    @Published public var lastRedactionCount: Int = 0
    @Published public var jevCallsCount: Int = 0
    @Published public var isParakeetInstalled: Bool = false
    @Published public var isParakeetDownloading: Bool = false
    @Published public var isParakeetLoadedInRAM: Bool = false
    @Published public var parakeetStatusNote: String = ""
    @Published public var isEarlybirdAvailable: Bool = false
    @Published public var isEarlybirdLoadedInRAM: Bool = false
    @Published public var isSileroVADInstalled: Bool = false
    @Published public var isSileroVADLoaded: Bool = false
    @Published public var isSileroVADDownloading: Bool = false
    /// Smart Turn ships with the app and is always on; this says whether it is loaded right now.
    @Published public var isSmartTurnLoaded: Bool = false
    @Published public var isSpeakerModelInstalled: Bool = false
    @Published public var isSpeakerEnrolled: Bool = false
    @Published public var isSpeakerDownloading: Bool = false
    @Published public var speakerStatusNote: String = ""
    /// Recordings of the voice for the microphone in use.
    @Published public var voiceIDRecordings: Int = 0
    @Published public var isEnhancerModelInstalled: Bool = false
    @Published public var isEnhancerDownloading: Bool = false
    @Published public var enhancerStatusNote: String = ""
    /// Newer stable GitHub release tag (e.g. "v0.6") when available; nil when up to date or unchecked.
    @Published public var availableUpdateTag: String? = nil
    /// Where an automatic update stands (see `AppUpdater`).
    @Published public var updateStatus: UpdateStatus = .idle
    /// The version Benson was updated to right before this start.
    @Published public var updatedToVersion: String?
    /// The card about an update, under the bar (`UpdateNews`).
    @Published var updateCard: UpdateCard?
    /// "Update automatically": install new releases on quit or when idle. Off until the user says yes; Benson then only
    /// tells them about new releases.
    @Published public var updatesAutomatically: Bool {
        didSet { UserDefaults.standard.set(updatesAutomatically, forKey: "jarvis.updatesAutomatically") }
    }

    // Persisted preferences (non-secret)
    @Published public var providerChoice: LLMProviderChoice {
        didSet {
            UserDefaults.standard.set(providerChoice.rawValue, forKey: "jarvis.providerChoice")
            if providerChoice.listed == .openAI { UserDefaults.standard.set(providerChoice == .chatGPT, forKey: Self.openAIUsesPlanKey) }
            // The model goes with the choice. Without this, the next start took somebody new for somebody who had always
            // worked with Haiku, and changed their model.
            if providerChoice == .openRouter { UserDefaults.standard.set(openRouterModelID, forKey: "jarvis.openRouter.modelID") }
            if oldValue == .openRouter, providerChoice != .openRouter { leftRecommendedModel(openRouterModelID) }
            if oldValue != providerChoice { forgetKeyProblem() }
        }
    }
    private static let openAIUsesPlanKey = "jarvis.openAI.usesPlan"
    /// Takes a provider from a list that has OpenAI once. How OpenAI was used last, by key or on the plan, comes back.
    public func pickProvider(_ picked: LLMProviderChoice) {
        let usedPlan = UserDefaults.standard.object(forKey: Self.openAIUsesPlanKey) as? Bool
        providerChoice = picked == .openAI && (usedPlan ?? (hasChatGPTSignIn && !hasOpenAIKey)) ? .chatGPT : picked
    }
    /// Fast, Balanced or Thorough (stored as Lowest, Medium or High). Any other level is folded into the nearest
    /// of the three, so an old saved value or a spoken "max effort" can never select a level with no setting.
    @Published public var reasoningEffort: ReasoningEffortLevel {
        didSet {
            // Assigning here does not run this observer again.
            let folded = SimpleEffortLevel(effort: reasoningEffort).effort
            if folded != reasoningEffort {
                reasoningEffort = folded
            }
            UserDefaults.standard.set(reasoningEffort.rawValue, forKey: "jarvis.reasoningEffort")
            if SimpleEffortLevel(effort: oldValue) == .fast, reasoningEffort != oldValue { Tips.shared.wasUsed(.balanced) }
        }
    }
    @Published public var wakeWord: String {
        didSet {
            UserDefaults.standard.set(wakeWord, forKey: "jarvis.wakeWord")
            AssistantName.follow(wakeWord: wakeWord)
        }
    }
    /// "Personal memory" and "Skills" in Settings. Off means nothing new is saved and nothing saved is used or sent.
    @Published public var usesMemory: Bool {
        didSet { UserDefaults.standard.set(usesMemory, forKey: JarvisMemoryStore.isOnKey) }
    }
    /// "Remember things by itself" and "Suggest skills". Both are off unless the user turns them on.
    @Published public var learnsFacts: Bool {
        didSet { UserDefaults.standard.set(learnsFacts, forKey: JarvisMemoryStore.learnsKey) }
    }
    /// "Take notes in calls". Off unless the user turns it on.
    @Published var usesLive: Bool { didSet { UserDefaults.standard.set(usesLive, forKey: "jarvis.usesLive") } }
    @Published public var takesNotesInCalls: Bool {
        didSet { UserDefaults.standard.set(takesNotesInCalls, forKey: "jarvis.takesNotesInCalls") }
    }
    /// "Suggest notes in calls". On until the user says "never again".
    @Published var suggestsCallNotes: Bool {
        didSet { UserDefaults.standard.set(suggestsCallNotes, forKey: "jarvis.suggestsCallNotes") }
    }
    /// The tips, those under a reply as well. Off once the user has said "No more tips".
    @Published var showsTips: Bool {
        didSet {
            UserDefaults.standard.set(showsTips, forKey: Tips.isOnKey)
            if !showsTips { idea = nil }
        }
    }
    /// The line under the bar while Benson works. It goes when the task ends, and is never spoken.
    @Published var idea: Tip?

    /// The button on that line.
    func followIdea() {
        guard let tip = idea, tip.button != nil else { return }
        idea = nil
        Tips.shared.wasUsed(tip)
        if tip == .phone { SettingsWindowController.shared.show(SettingsIndex.phone) }
    }

    @Published public var suggestsSkills: Bool {
        didSet {
            UserDefaults.standard.set(suggestsSkills, forKey: SkillHabits.isOnKey)
            if !suggestsSkills { SkillHabits.shared.clear() }
        }
    }
    /// How Benson words its replies, and what it calls the person. Nothing unless chosen.
    @Published public var persona: Persona {
        didSet { UserDefaults.standard.set(persona.rawValue, forKey: Persona.choiceKey) }
    }
    @Published public var callMe: String {
        didSet { UserDefaults.standard.set(callMe, forKey: Persona.callMeKey) }
    }
    @Published public var usesSkills: Bool {
        didSet {
            UserDefaults.standard.set(usesSkills, forKey: SkillStore.isOnKey)
            if !usesSkills {
                SkillRecorder.shared.clear()
                SkillHabits.shared.clear()
            }
        }
    }
    /// "Keep listening for", in minutes since Benson was last used: one of `OpenMicWindow.choices`.
    @Published public var openMicMinutes: Int {
        didSet { UserDefaults.standard.set(openMicMinutes, forKey: "jarvis.openMicMinutes") }
    }
    @Published public var enableChimes: Bool {
        didSet { UserDefaults.standard.set(enableChimes, forKey: "jarvis.enableChimes") }
    }
    /// Spoken replies: Off, the macOS system voice, a Paradee voice or a local Darian voice.
    @Published public var voiceReplyChoice: DarianVoiceChoice {
        didSet {
            UserDefaults.standard.set(voiceReplyChoice.rawValue, forKey: "jarvis.voiceReplyChoice")
            if voiceReplyChoice == .off {
                DarianTTSPlayer.shared.stop()
                // "voice on" brings back the voice that was turned off.
                if oldValue != .off { UserDefaults.standard.set(oldValue.rawValue, forKey: Self.lastReplyVoiceKey) }
            }
            ParadeeVoiceSpeaker.shared.warmUp(voiceReplyChoice)
        }
    }
    @Published public var replyVoiceSpeed: ReplyVoiceSpeed {
        didSet { UserDefaults.standard.set(replyVoiceSpeed.rawValue, forKey: "jarvis.replyVoiceSpeed") }
    }
    private static let lastReplyVoiceKey = "jarvis.lastReplyVoice"
    /// The voice "voice on" turns on: the last one used, otherwise the best one there is.
    var replyVoiceToTurnOn: DarianVoiceChoice {
        let last = UserDefaults.standard.string(forKey: Self.lastReplyVoiceKey).flatMap(DarianVoiceChoice.init(rawValue:))
        return last ?? DarianTTSPlayer.bestAvailableVoice()
    }
    /// The voice pack Benson uses, picked from the speech language (see `SpeechLanguagePlan`). Not a setting.
    @Published public var parakeetModelChoice: ParakeetModelChoice
    /// The Hidden apps and sites list: app names and site hosts, comma separated. Privacy Shield is always on, so
    /// the list always applies; its sites are also hidden in the browser (see `SensitiveSiteGuard`).
    @Published public var excludedPrivacyApps: String {
        didSet {
            guard excludedPrivacyApps != oldValue else { return }
            UserDefaults.standard.set(excludedPrivacyApps, forKey: "jarvis.excludedPrivacyApps")
            if SensitiveSiteGuard.shared.updateUserEntries(excludedAppNamesList()) {
                BrowserBridge.shared.resendSensitiveHosts()
                Task { @MainActor in await SensitiveSiteGuard.shared.refresh() }
            }
        }
    }
    @Published public var requireVoiceConfirmation: Bool {
        didSet { UserDefaults.standard.set(requireVoiceConfirmation, forKey: "jarvis.confirmDestructive") }
    }
    /// Tracks whether the user has finished the first-run setup / voice-pack window.
    @Published public var hasCompletedOnboarding: Bool {
        didSet { UserDefaults.standard.set(hasCompletedOnboarding, forKey: "jarvis.hasCompletedOnboarding") }
    }
    /// Opt-in on-device CoreML `wespeaker_v2` speaker verification (macOS 15+, default OFF).
    @Published public var useSpeakerVerification: Bool {
        didSet { UserDefaults.standard.set(useSpeakerVerification, forKey: "jarvis.useSpeakerVerification") }
    }
    /// Opt-in on-device CoreML `LocalVQE` acoustic echo cancellation via Core Audio Process Tap (macOS 14.2+, default OFF).
    @Published public var useSpeechEnhancement: Bool {
        didSet { UserDefaults.standard.set(useSpeechEnhancement, forKey: "jarvis.useSpeechEnhancement") }
    }
    /// Voice > Transcription: where commands are turned into text (default on this Mac). The wake word and the
    /// live preview are always heard on this Mac.
    @Published public var transcriptionMode: TranscriptionMode {
        didSet { UserDefaults.standard.set(transcriptionMode.rawValue, forKey: TranscriptionMode.defaultsKey) }
    }
    /// C8: Hold-to-Talk push-to-talk trigger (strictly OFF by default so existing Right Option scripts are untouched).
    @Published public var pushToTalkTrigger: PushToTalkTrigger {
        didSet { UserDefaults.standard.set(pushToTalkTrigger.rawValue, forKey: "jarvis.pushToTalkTrigger") }
    }
    @Published public var pushToTalkMode: PushToTalkMode {
        didSet { UserDefaults.standard.set(pushToTalkMode.rawValue, forKey: "jarvis.pushToTalkMode") }
    }
    /// C17a: Hide Jarvis status pill & HUD overlay from Zoom/Meet/Discord screen shares (`sharingType = .none`).
    @Published public var stealthOnScreenShare: Bool {
        didSet { UserDefaults.standard.set(stealthOnScreenShare, forKey: "jarvis.stealthOnScreenShare") }
    }
    /// Keeps the conversation over a restart (`ConversationMemory`). Off deletes what was kept.
    @Published public var remembersConversation: Bool {
        didSet {
            UserDefaults.standard.set(remembersConversation, forKey: ConversationMemory.isOnKey)
            if !remembersConversation { ConversationMemory.shared.forget() }
        }
    }
    /// The shortcuts. Nil: the user wants no key for it.
    @Published public var notchBarHotkey: KeyCombo? { didSet { Self.save(notchBarHotkey, .talk) } }
    @Published public var abortHotkey: KeyCombo? { didSet { Self.save(abortHotkey, .stop) } }
    @Published public var onOffHotkey: KeyCombo? { didSet { Self.save(onOffHotkey, .onOff) } }
    @Published public var muteHotkey: KeyCombo? { didSet { Self.save(muteHotkey, .mute) } }
    @Published var voiceIDHotkey: KeyCombo? { didSet { Self.save(voiceIDHotkey, .voiceID) } }
    @Published var notesHotkey: KeyCombo? { didSet { Self.save(notesHotkey, .notes) } }
    /// The ones macOS would not give Benson.
    @Published var failedHotkeys: Set<KeyCombo.Use> = []
    var commandShortcut: CommandBarShortcut {
        CommandBarShortcut(selected: notchBarHotkey, isFailed: failedHotkeys.contains(.talk))
    }
    var hotkeys: [KeyCombo.Use: KeyCombo] {
        var all: [KeyCombo.Use: KeyCombo] = [.confirm: InputInjector.confirmHotKey, .cancel: InputInjector.cancelConfirmHotKey]
        for use in InputInjector.chosenUses { all[use] = hotkey(for: use) }
        return all
    }
    func hotkey(for use: KeyCombo.Use) -> KeyCombo? {
        switch use {
        case .onOff: return onOffHotkey
        case .mute: return muteHotkey
        case .voiceID: return voiceIDHotkey
        case .notes: return notesHotkey
        case .talk: return notchBarHotkey
        case .stop: return abortHotkey
        case .confirm, .cancel: return nil
        }
    }
    func setHotkey(_ combo: KeyCombo?, for use: KeyCombo.Use) {
        switch use {
        case .onOff: onOffHotkey = combo
        case .mute: muteHotkey = combo
        case .voiceID: voiceIDHotkey = combo
        case .notes: notesHotkey = combo
        case .talk: notchBarHotkey = combo
        case .stop: abortHotkey = combo
        case .confirm, .cancel: break
        }
    }
    static func standardHotkey(for use: KeyCombo.Use) -> KeyCombo {
        switch use {
        case .onOff: return KeyCombo(.option, KeyboardLayout.key(typing: "b", else: 11))
        case .mute: return KeyCombo(.option, KeyboardLayout.key(typing: "m", else: 46))
        case .voiceID: return KeyCombo(.option, KeyboardLayout.key(typing: "v", else: 9))
        // With Shift: Option + N alone is how "ñ" and "~" are typed on many keyboards.
        case .notes: return KeyCombo([.option, .shift], KeyboardLayout.key(typing: "n", else: 45))
        case .talk: return .optionSpace
        case .stop: return .optionEsc
        case .confirm: return InputInjector.confirmHotKey
        case .cancel: return InputInjector.cancelConfirmHotKey
        }
    }
    static func hotkeyDefaultsKey(_ use: KeyCombo.Use) -> String {
        switch use {
        case .talk: return "jarvis.notchBarHotkey"
        case .stop: return "jarvis.abortHotkey"
        default: return "jarvis.hotkey.\(use.rawValue)"
        }
    }
    private static func save(_ combo: KeyCombo?, _ use: KeyCombo.Use) {
        UserDefaults.standard.set(combo?.text ?? KeyCombo.none, forKey: hotkeyDefaultsKey(use))
    }
    static func savedHotkey(_ use: KeyCombo.Use, in defaults: UserDefaults) -> KeyCombo? {
        KeyCombo.saved(defaults.string(forKey: hotkeyDefaultsKey(use)), else: standardHotkey(for: use))
    }
    /// A key that came later: its usual one may be somebody's own choice for something else, and stays that.
    static func savedLaterHotkey(_ use: KeyCombo.Use, in defaults: UserDefaults, others: [KeyCombo?]) -> KeyCombo? {
        savedHotkey(use, in: defaults).flatMap { others.contains($0) ? nil : $0 }
    }

    func smile(seconds: Double = 1.6) {
        smileTask?.cancel()
        isSmiling = true
        smileTask = Task { @MainActor [weak self] in
            try? await Task.sleep(for: .seconds(seconds))
            guard !Task.isCancelled else { return }
            self?.isSmiling = false
        }
    }

    func showBarNote(_ text: String, seconds: Double = 1.4) {
        barNoteTask?.cancel()
        barNote = text
        barNoteTask = Task { @MainActor [weak self] in
            try? await Task.sleep(for: .seconds(seconds))
            guard !Task.isCancelled else { return }
            self?.barNote = nil
        }
    }
    /// Core Audio UID of the microphone to listen on; empty follows the macOS default input.
    @Published public var preferredInputDeviceUID: String {
        didSet { UserDefaults.standard.set(preferredInputDeviceUID, forKey: "jarvis.preferredInputDeviceUID") }
    }
    /// Where the top bar sits on each display (default top center). Dragging the bar sets it;
    /// the old left, center or right setting is migrated on first read.
    @Published public var topBarPositions: TopBarPositions {
        didSet {
            guard topBarPositions != oldValue else { return }
            topBarPositions.save(to: .standard)
        }
    }

    /// Puts the top bar back at top center on every display.
    public func resetTopBarPosition() {
        topBarPositions = .standard
    }

    // Verified Dec 2026 model IDs + Custom OpenAI-compatible provider (OpenRouter, Gemini, Groq, Ollama/MLX)
    @Published public var openAIFastModel: String {
        didSet { UserDefaults.standard.set(openAIFastModel, forKey: "jarvis.openai.fast") }
    }
    @Published public var openAIVisionModel: String {
        didSet { UserDefaults.standard.set(openAIVisionModel, forKey: "jarvis.openai.vision") }
    }
    @Published public var openAIDeepModel: String {
        didSet { UserDefaults.standard.set(openAIDeepModel, forKey: "jarvis.openai.deep") }
    }
    @Published public var anthropicFastModel: String {
        didSet { UserDefaults.standard.set(anthropicFastModel, forKey: "jarvis.anthropic.fast") }
    }
    @Published public var anthropicDeepModel: String {
        didSet { UserDefaults.standard.set(anthropicDeepModel, forKey: "jarvis.anthropic.deep") }
    }
    @Published public var openRouterModelID: String {
        didSet {
            UserDefaults.standard.set(openRouterModelID, forKey: "jarvis.openRouter.modelID")
            if providerChoice == .openRouter, openRouterModelID != oldValue { leftRecommendedModel(oldValue) }
        }
    }
    /// They worked with this model and went to another one by themselves. When it was the one Benson does best with, nobody
    /// needs to ask them about it any more.
    private func leftRecommendedModel(_ modelID: String) {
        guard hasOpenRouterKey, OpenRouterCatalog.isRecommended(modelID) else { return }
        UserDefaults.standard.set(true, forKey: UpdateNews.modelIsDecidedKey)
    }
    /// What they work with, when it is not the model Benson does best with.
    var otherModel: OtherModel? {
        OtherModel.inUse(.init(
            provider: providerChoice, openRouterModelID: openRouterModelID,
            hasOpenRouterKey: hasOpenRouterKey, hasAnthropicKey: hasAnthropicKey, hasOpenAIKey: hasOpenAIKey, hasChatGPTSignIn: hasChatGPTSignIn,
            hasDeepSeekKey: hasDeepSeekKey, hasGeminiKey: hasGeminiKey, hasCustomKey: hasCustomKey,
            hasOwnComputer: !customModelID.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
                && CustomOpenAIClient.resolvedEndpointURL(from: customBaseURL).map(CustomOpenAIClient.isLocalEndpoint) == true
        ))
    }
    @Published public var deepSeekModelID: String {
        didSet { UserDefaults.standard.set(deepSeekModelID, forKey: "jarvis.deepSeek.modelID") }
    }
    @Published public var geminiModelID: String {
        didSet { UserDefaults.standard.set(geminiModelID, forKey: "jarvis.gemini.modelID") }
    }
    /// OpenRouter routing Benson picks for the selected model (no setting: see `OpenRouterRouting`). Off when
    /// another provider is in use.
    public var activeOpenRouterRouting: OpenRouterRouting {
        switch providerChoice {
        case .openRouter: OpenRouterPrivacyStore.shared.routing(forModel: openRouterModelID)
        case .pro: OpenRouterPrivacyStore.shared.routing(forModel: BensonPro.modelID)
        default: .off
        }
    }
    /// The model on the user's ChatGPT plan, one of `chatGPTModels`.
    @Published public var chatGPTModelID: String {
        didSet { UserDefaults.standard.set(chatGPTModelID, forKey: "jarvis.chatGPT.modelID") }
    }
    /// Sooner answers that use more of the plan. Only some models have it.
    @Published public var chatGPTFastMode: Bool {
        didSet { UserDefaults.standard.set(chatGPTFastMode, forKey: "jarvis.chatGPT.fastMode") }
    }
    /// What the signed-in account may use, from the last time OpenAI was asked.
    @Published public internal(set) var chatGPTModels: [ChatGPTPlanModel]
    public var chatGPTModel: ChatGPTPlanModel? { chatGPTModels.first { $0.id == chatGPTModelID } }

    var chatGPTPlanOptions: ChatGPTPlanOptions {
        ChatGPTPlanOptions(
            offeredEfforts: chatGPTModel?.efforts ?? [],
            fastMode: chatGPTFastMode && chatGPTModel?.offersFastMode == true
        )
    }
    /// Takes over a new list, and another model when the chosen one is no longer on it.
    func takeChatGPTModels(_ models: [ChatGPTPlanModel]) {
        chatGPTModels = models
        ChatGPTPlanCatalog.save(models)
        chatGPTModelID = ChatGPTPlanCatalog.selection(chatGPTModelID, in: models)
    }

    @Published public var customBaseURL: String {
        didSet { UserDefaults.standard.set(customBaseURL, forKey: "jarvis.custom.baseURL") }
    }
    @Published public var customModelID: String {
        didSet { UserDefaults.standard.set(customModelID, forKey: "jarvis.custom.modelID") }
    }

    // Keychain presence flags (actual secrets stay strictly in Keychain)
    @Published public var hasOpenAIKey: Bool = false
    @Published public var hasAnthropicKey: Bool = false
    @Published public var hasCustomKey: Bool = false
    @Published public var hasOpenRouterKey: Bool = false
    @Published public var hasPro: Bool = false
    /// Benson works on the plan now.
    var usesPro: Bool { providerChoice == .pro && hasPro }
    @Published public var hasDeepSeekKey: Bool = false
    @Published public var hasGeminiKey: Bool = false
    @Published public var hasChatGPTSignIn: Bool = false
    @Published public var hasJevKey: Bool = false
    /// Who judges whether a sentence with Benson's name in it was said to Benson (`JevClient`). An OpenRouter key is
    /// used only while Benson's model runs on OpenRouter too, so the words go nowhere they were not going already.
    var nameCheckAccess: JevClient.Access? {
        if hasJevKey, let key = KeychainStore.load(.jev) { return .typeSafe(key: key) }
        guard let key = usesPro ? KeychainStore.load(.pro) : providerChoice == .openRouter ? KeychainStore.load(.openRouter) : nil else { return nil }
        return .openRouter(key: key)
    }

    /// A Groq key saved by an earlier version (it has no field in Settings any more).
    @Published public var hasGroqKey: Bool = false

    /// The cloud speech-to-text service the saved keys unlock (OpenRouter first, then OpenAI, then Groq), or nil.
    public var cloudTranscriptionProvider: CloudTranscriptionProvider? {
        CloudTranscriptionPolicy.provider(hasOpenRouterKey: hasOpenRouterKey, hasOpenAIKey: hasOpenAIKey, hasGroqKey: hasGroqKey)
    }

    /// The mode actually in effect: without any cloud key, speech stays on this Mac.
    public var effectiveTranscriptionMode: TranscriptionMode {
        cloudTranscriptionProvider == nil ? .local : transcriptionMode
    }

    private var replyHideTask: Task<Void, Never>?
    private var drawingFadeTask: Task<Void, Never>?
    private var drawingsFadeAt: Date?
    /// The request the drawings on screen were made for.
    private(set) var drawingsMadeBy: UUID?
    private var cursorHideTask: Task<Void, Never>?
    /// Where Benson's pointer is on its way to, and whether something was pressed there in the meantime.
    private var pointerJourney: (to: CGPoint, wasPressed: Bool)?
    private var undoChipHideTask: Task<Void, Never>?
    private var undoChipRemainingSeconds: Double = 4.2
    private var steeringNotedTask: Task<Void, Never>?
    private var voiceIDRejectionTask: Task<Void, Never>?
    private var logFlushTask: Task<Void, Never>?
    private var hasPendingLogFlush: Bool = false
    private var monthlyUsageBuckets: [DailyUsageBucket] = []
    private static let monthlyUsageKey = "jarvis.monthlyUsageBuckets"

    private init() {
        let defaults = UserDefaults.standard
        // Settings that became automatic or were removed: their saved values go, so none can come back.
        SettingsMigration.run(defaults)
        self.isWakeListeningEnabled = defaults.object(forKey: "jarvis.wakeListeningEnabled") as? Bool ?? true
        self.isMuted = defaults.bool(forKey: Self.mutedKey)
        let savedProvider = LLMProviderChoice(rawValue: defaults.string(forKey: "jarvis.providerChoice") ?? "")
        self.providerChoice = (savedProvider == nil || savedProvider == .auto) ? .anthropic : savedProvider!
        self.reasoningEffort = SimpleEffortLevel.startingEffort(saved: defaults.string(forKey: "jarvis.reasoningEffort"))
        let wakeWord = defaults.string(forKey: "jarvis.wakeWord") ?? "benson"
        self.wakeWord = wakeWord
        AssistantName.follow(wakeWord: wakeWord)
        self.openMicMinutes = OpenMicWindow.choice(
            closestTo: defaults.object(forKey: "jarvis.openMicMinutes") as? Int ?? OpenMicWindow.defaultMinutes
        )
        self.enableChimes = defaults.object(forKey: "jarvis.enableChimes") as? Bool ?? SoundCuePlayer.areOnByDefault
        self.updatesAutomatically = defaults.bool(forKey: "jarvis.updatesAutomatically")
        self.usesMemory = defaults.object(forKey: JarvisMemoryStore.isOnKey) as? Bool ?? true
        self.learnsFacts = defaults.bool(forKey: JarvisMemoryStore.learnsKey)
        self.usesLive = defaults.bool(forKey: "jarvis.usesLive")
        self.takesNotesInCalls = defaults.bool(forKey: "jarvis.takesNotesInCalls")
        self.suggestsCallNotes = defaults.object(forKey: "jarvis.suggestsCallNotes") as? Bool ?? true
        self.showsTips = defaults.object(forKey: Tips.isOnKey) as? Bool ?? true
        self.suggestsSkills = defaults.bool(forKey: SkillHabits.isOnKey)
        self.persona = Persona(rawValue: defaults.string(forKey: Persona.choiceKey) ?? "") ?? .none
        self.callMe = defaults.string(forKey: Persona.callMeKey) ?? ""
        self.usesSkills = defaults.object(forKey: SkillStore.isOnKey) as? Bool ?? true
        // Tests never speak aloud, whatever an interrupted one left behind.
        self.voiceReplyChoice = Self.isRunningTests ? .off : DarianVoiceChoice(rawValue: defaults.string(forKey: "jarvis.voiceReplyChoice") ?? "") ?? .off
        self.replyVoiceSpeed = ReplyVoiceSpeed(rawValue: defaults.string(forKey: "jarvis.replyVoiceSpeed") ?? "") ?? .normal
        self.isEarlybirdAvailable = EarlybirdLocalSTT.isAvailableOnDisk()
        self.excludedPrivacyApps = defaults.string(forKey: "jarvis.excludedPrivacyApps") ?? AppState.defaultHiddenApps
        self.requireVoiceConfirmation = defaults.object(forKey: "jarvis.confirmDestructive") as? Bool ?? true
        self.hasCompletedOnboarding = defaults.object(forKey: "jarvis.hasCompletedOnboarding") as? Bool ?? false
        self.useSpeakerVerification = defaults.object(forKey: "jarvis.useSpeakerVerification") as? Bool ?? false
        self.useSpeechEnhancement = defaults.object(forKey: "jarvis.useSpeechEnhancement") as? Bool ?? false
        self.transcriptionMode = TranscriptionMode(saved: defaults.string(forKey: TranscriptionMode.defaultsKey))
        self.pushToTalkTrigger = PushToTalkTrigger(rawValue: defaults.string(forKey: "jarvis.pushToTalkTrigger") ?? "") ?? .off
        self.pushToTalkMode = PushToTalkMode(rawValue: defaults.string(forKey: "jarvis.pushToTalkMode") ?? "") ?? .command
        self.stealthOnScreenShare = defaults.object(forKey: "jarvis.stealthOnScreenShare") as? Bool ?? false
        self.remembersConversation = defaults.object(forKey: ConversationMemory.isOnKey) as? Bool ?? true
        self.notchBarHotkey = Self.savedHotkey(.talk, in: defaults)
        self.abortHotkey = Self.savedHotkey(.stop, in: defaults)
        self.onOffHotkey = Self.savedHotkey(.onOff, in: defaults)
        self.muteHotkey = Self.savedHotkey(.mute, in: defaults)
        let firstHotkeys = [KeyCombo.Use.talk, .stop, .onOff, .mute].map { Self.savedHotkey($0, in: defaults) }
        let voiceIDHotkey = Self.savedLaterHotkey(.voiceID, in: defaults, others: firstHotkeys)
        self.voiceIDHotkey = voiceIDHotkey
        self.notesHotkey = Self.savedLaterHotkey(.notes, in: defaults, others: firstHotkeys + [voiceIDHotkey])
        self.preferredInputDeviceUID = defaults.string(forKey: "jarvis.preferredInputDeviceUID") ?? ""
        self.topBarPositions = TopBarPositions.load(from: defaults)

        self.openAIFastModel = "gpt-6-luna"
        self.openAIVisionModel = "gpt-6-luna"
        self.openAIDeepModel = "gpt-6.1-sol"
        self.anthropicFastModel = AnthropicCatalog.startingModel(saved: defaults.string(forKey: "jarvis.anthropic.fast"))
        self.anthropicDeepModel = "claude-sonnet-5-6"
        let routerModel = OpenRouterCatalog.startingModel(
            saved: defaults.string(forKey: "jarvis.openRouter.modelID"),
            workedWithOpenRouter: savedProvider == .openRouter && defaults.bool(forKey: "jarvis.hasCompletedOnboarding")
        )
        self.openRouterModelID = routerModel
        if savedProvider == .openRouter { defaults.set(routerModel, forKey: "jarvis.openRouter.modelID") }
        self.deepSeekModelID = defaults.string(forKey: "jarvis.deepSeek.modelID") ?? DeepSeekCatalog.defaultModel
        self.geminiModelID = defaults.string(forKey: "jarvis.gemini.modelID") ?? GeminiCatalog.defaultModel
        self.chatGPTModels = ChatGPTPlanCatalog.saved(in: defaults)
        self.chatGPTModelID = defaults.string(forKey: "jarvis.chatGPT.modelID") ?? ChatGPTPlanCatalog.preferredModelID
        self.chatGPTFastMode = defaults.bool(forKey: "jarvis.chatGPT.fastMode")
        self.customBaseURL = defaults.string(forKey: "jarvis.custom.baseURL") ?? "https://openrouter.ai/api/v1"
        self.customModelID = defaults.string(forKey: "jarvis.custom.modelID") ?? "anthropic/claude-haiku-5-5"

        // The voice pack follows the first preferred language: English (v2) for English, whatever else is listed,
        // Multilingual (Ultra) for the other languages it covers. An English speaker who only has Ultra keeps it
        // until v2 has downloaded in the background (`ParakeetLocalSTT.upgradeToPlannedModelIfNeeded`).
        let hasV2 = ParakeetLocalSTT.isModelDownloaded(.englishV2)
        let hasUltra = ParakeetLocalSTT.isModelDownloaded(.multilingualUltra)
        let plannedParakeet = SpeechLanguagePlan.ofTheMac.parakeetChoice(hasV2Cached: hasV2, hasUltraCached: hasUltra)
        let resolvedParakeet = SpeechLanguagePlan.ofTheMac.stopgapChoice(hasV2Cached: hasV2, hasUltraCached: hasUltra)
            ?? plannedParakeet
        ParakeetLocalSTT.setActiveChoice(resolvedParakeet)
        self.parakeetModelChoice = resolvedParakeet

        refreshKeychainStatus()
        self.isParakeetInstalled = ParakeetLocalSTT.isModelDownloaded(resolvedParakeet)
        self.isSileroVADInstalled = SileroVADController.isModelCachedOnDisk()
        self.isSpeakerModelInstalled = SpeakerVerifierController.isModelCachedOnDisk()
        self.isSpeakerEnrolled = SpeakerVerifierController.shared.isEnrolled
        self.isEnhancerModelInstalled = SpeechEnhancerController.isModelCachedOnDisk()
        if let raw = defaults.data(forKey: Self.monthlyUsageKey),
           let decoded = try? JSONDecoder().decode([DailyUsageBucket].self, from: raw) {
            let pruned = RollingUsageLedger.pruned(decoded)
            self.monthlyUsageBuckets = pruned
            self.monthlyUsageStats = RollingUsageLedger.aggregate(pruned)
        }
        self.dailySpendLimitUSD = SpendingGuard.sanitizedDailyLimit(defaults.object(forKey: "jarvis.dailySpendLimitUSD") as? Double)
        if let data = defaults.data(forKey: Self.extraSpendingKey),
           let saved = try? JSONDecoder().decode(ExtraSpendingToday.self, from: data) {
            self.extraSpending = saved
        }
        SensitiveSiteGuard.shared.updateUserEntries(excludedAppNamesList())
    }

    /// The Hidden apps and sites list on a fresh install.
    public nonisolated static let defaultHiddenApps = "1Password, Passwords, Keychain Access, Bitwarden, Signal"

    /// Estimated paid-model spend so far today (local models count as $0).
    public var todaySpendUSD: Double {
        RollingUsageLedger.spend(onDay: RollingUsageLedger.dayKey(for: Date()), in: monthlyUsageBuckets)
    }

    // MARK: - Phase changes (stage timings, error presentation, VoiceOver)

    private var errorPillTask: Task<Void, Never>?
    /// How long the pill stays up in its error state before hiding again.
    public nonisolated static let errorPillSeconds: Double = 7.0

    private func finishStageTimingIfDispatched() {
        guard StageTimingRecorder.shared.hasDispatchedTurn,
              let timing = StageTimingRecorder.shared.finishTurn() else { return }
        let line = StageTimingRecorder.summaryLine(timing)
        lastTurnTimingSummary = line
        appendLog("Timing: \(line)")
    }

    private func handlePhaseChanged(from old: JarvisPhase) {
        if phase == .sleeping || phase == .error {
            finishStageTimingIfDispatched()
        }
        if phase != .acting, !liveStatusTarget.isEmpty {
            liveStatusTarget = ""
        }
        addTime(together.turned(to: phase, at: ProcessInfo.processInfo.systemUptime))
        // The voice loads while the model thinks, so the reply does not wait for it.
        if phase == .thinking {
            ParadeeVoiceSpeaker.shared.warmUp(spokenVoice)
            VoxtralVoice.shared.warmUp(spokenVoice)
        }
        if phase == .error {
            SoundCuePlayer.shared.play(.error)
            if errorPillLabel == nil { errorPillLabel = "Error" }
            errorPillTask?.cancel()
            errorPillTask = Task { @MainActor [weak self] in
                try? await Task.sleep(nanoseconds: UInt64(Self.errorPillSeconds * 1_000_000_000))
                guard !Task.isCancelled, let self else { return }
                self.errorPillLabel = nil
                self.errorPillTask = nil
                if self.phase == .error {
                    self.phase = .sleeping
                }
                StatusPillController.shared.syncNow(appState: self)
            }
        } else if old == .error || errorPillLabel != nil {
            // Any new activity or manual error dismissal replaces the error state.
            if phase != .sleeping || old != .error || errorPillLabel == nil {
                errorPillTask?.cancel()
                errorPillTask = nil
                errorPillLabel = nil
            }
        }
        AccessibilityAnnouncer.phaseChanged(from: old, to: phase)
    }

    /// Records the most recent failure for the menu-bar tooltip and diagnostics.
    public func recordError(_ summary: String) {
        let trimmed = summary.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        lastErrorSummary = trimmed
        lastErrorAt = Date()
    }

    public func clearLastError() {
        lastErrorSummary = nil
        lastErrorAt = nil
    }

    /// The key that was turned down is not the one in use any more.
    func forgetKeyProblem() {
        if let lastErrorSummary, MenuBarPanelContent.isKeyProblem(lastErrorSummary) { clearLastError() }
    }

    /// Remembers what was heard for the pill's hover text and activity log.
    public func noteHeardCommand(_ text: String) {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        lastHeardCommand = PrivacyRedactor.redactText(trimmed)
        lastHeardCommandAt = Date()
    }

    /// The heard command, if it is recent enough to belong to the reply being shown.
    public func recentHeardCommand(within seconds: Double = 90, now: Date = Date()) -> String? {
        guard let at = lastHeardCommandAt, now.timeIntervalSince(at) <= seconds, !lastHeardCommand.isEmpty else {
            return nil
        }
        return lastHeardCommand
    }

    /// Appends a "Heard: ..." line to error and question cards so a mis-hearing is visible at a glance.
    public nonisolated static func replyWithHeardLine(_ reply: String, heard: String?) -> String {
        guard let heard = heard?.trimmingCharacters(in: .whitespacesAndNewlines), !heard.isEmpty,
              !reply.contains("\nHeard: \"") else { return reply }
        let clipped = heard.count > 80 ? String(heard.prefix(79)) + "…" : heard
        return "\(reply)\nHeard: \"\(clipped)\""
    }

    public func excludedAppNameSet() -> Set<String> {
        Set(
            excludedPrivacyApps
                .split(separator: ",")
                .map { $0.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() }
                .filter { !$0.isEmpty }
        )
    }

    public func excludedAppNamesList() -> [String] {
        excludedPrivacyApps
            .split(separator: ",")
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty }
    }

    /// Adds an app or a site to the hidden list. A web address is stored as its host ("https://www.mybank.com/login"
    /// becomes "mybank.com").
    public func addExcludedApp(_ name: String) {
        let trimmed = SensitiveSites.storedEntry(name.replacingOccurrences(of: ",", with: " "))
        guard !trimmed.isEmpty else { return }
        var list = excludedAppNamesList()
        if !list.contains(where: { $0.caseInsensitiveCompare(trimmed) == .orderedSame }) {
            list.append(trimmed)
            excludedPrivacyApps = list.joined(separator: ", ")
        }
    }

    public func removeExcludedApp(_ name: String) {
        let list = excludedAppNamesList().filter { $0.caseInsensitiveCompare(name) != .orderedSame }
        excludedPrivacyApps = list.joined(separator: ", ")
    }

    public func refreshKeychainStatus() {
        hasOpenAIKey = KeychainStore.exists(.openAI)
        hasAnthropicKey = KeychainStore.exists(.anthropic)
        hasCustomKey = KeychainStore.exists(.custom)
        hasOpenRouterKey = KeychainStore.exists(.openRouter)
        hasPro = KeychainStore.exists(.pro)
        hasDeepSeekKey = KeychainStore.exists(.deepSeek)
        hasGeminiKey = KeychainStore.exists(.gemini)
        hasChatGPTSignIn = KeychainStore.exists(.chatGPT)
        hasJevKey = KeychainStore.exists(.jev)
        hasGroqKey = KeychainStore.exists(.groq)
    }

    // MARK: - Time with Benson

    private var together = TimeTogether()

    private func addTime(_ seconds: Double) {
        guard seconds > 0 else { return }
        monthlyUsageBuckets = RollingUsageLedger.recordTime(into: monthlyUsageBuckets, seconds: seconds)
        keepUsage()
    }

    /// What Benson speaks with. In Live there is one voice: with a live model it is not this one, and what Benson asks stands
    /// on its card.
    var spokenVoice: DarianVoiceChoice { live.map { $0.voice ?? .off } ?? voiceReplyChoice }
    /// Whether it may speak now.
    var speaksAloud: Bool { spokenVoice != .off && live?.isQuiet != true }
    /// A reply is heard, from Benson or from the live model, and need not be read as well.
    private var hasVoice: Bool { spokenVoice != .off || live?.tells == true }

    /// All of a live talk is time together.
    func beginLive(tells: Bool = false) {
        addTime(together.turned(to: phase, at: ProcessInfo.processInfo.systemUptime))
        together.isLive = true
        live = LiveSign(tells: tells)
    }

    func endLive() {
        addTime(together.turned(to: phase, at: ProcessInfo.processInfo.systemUptime))
        together.isLive = false
        live = nil
    }

    func countCommand() {
        monthlyUsageBuckets = RollingUsageLedger.recordTime(into: monthlyUsageBuckets, commands: 1)
        keepUsage()
    }

    func timeTogether(days: Int) -> (seconds: Double, commands: Int) { RollingUsageLedger.time(in: monthlyUsageBuckets, days: days) }

    private func keepUsage() {
        if let encoded = try? JSONEncoder().encode(monthlyUsageBuckets) { UserDefaults.standard.set(encoded, forKey: Self.monthlyUsageKey) }
    }

    /// What all the days that are kept cost.
    var costOf90Days: Double { RollingUsageLedger.aggregate(monthlyUsageBuckets, maxDays: RollingUsageLedger.daysKept).totalEstimatedUSD }

    /// Whether a model of this provider answered today, so that its key is known to work.
    func hasAnsweredToday(_ provider: LLMProviderChoice) -> Bool {
        let name = switch provider {
        case .openRouter: "OpenRouter"
        case .openAI: "OpenAI"
        case .deepSeek: "DeepSeek"
        case .gemini: "Gemini"
        case .anthropic, .auto: "Anthropic"
        // Those cost nothing here, so there is no record of them.
        case .chatGPT, .pro, .custom: ""
        }
        guard let today = monthlyUsageBuckets.first(where: { $0.dayKey == RollingUsageLedger.dayKey(for: Date()) }) else { return false }
        return (today.usdByProvider?[name] ?? 0) > 0
    }

    /// What each provider cost in the last 30 days, the dearest first. Empty when nothing is known.
    var costByProvider: [(name: String, usd: Double)] { RollingUsageLedger.byProvider(monthlyUsageBuckets) }

    /// - Parameter provider: who is paid for it.
    public func recordUsage(inputTokens: Int, cachedReadTokens: Int, outputTokens: Int, estimatedUSD: Double, provider: String) {
        // The plan has paid for it already, whatever it may have cost.
        let estimatedUSD = provider == BensonPro.name ? 0 : estimatedUSD
        usageStats.totalInputTokens += inputTokens
        usageStats.totalCachedReadTokens += cachedReadTokens
        usageStats.totalOutputTokens += outputTokens
        usageStats.totalEstimatedUSD += estimatedUSD

        monthlyUsageBuckets = RollingUsageLedger.record(
            into: monthlyUsageBuckets,
            inputTokens: inputTokens,
            cachedReadTokens: cachedReadTokens,
            outputTokens: outputTokens,
            estimatedUSD: estimatedUSD,
            provider: provider
        )
        monthlyUsageStats = RollingUsageLedger.aggregate(monthlyUsageBuckets)
        keepUsage()
    }

    private static let logWriteQueue = DispatchQueue(label: "com.kenveroworks.benson.eventlog", qos: .utility)

    /// True inside a test run, which must never replace the log of the Benson installed on this Mac.
    private nonisolated static let isRunningTests = NSClassFromString("XCTestCase") != nil

    /// Test versions (four numbers, 0.8.2.10) keep the log of the whole session, and the one before it, so that what
    /// went wrong can still be found. Public versions keep the last 80 lines.
    nonisolated static func logLines(version: String?) -> Int {
        (version ?? "").split(separator: ".").count > 3 ? 2_000 : 80
    }
    private nonisolated static let logLines = logLines(version: Bundle.main.infoDictionary?["CFBundleVersion"] as? String)

    /// Runs once, before the first write of a session.
    private nonisolated static let previousLogKept: Void = {
        guard logLines > 80 else { return }
        let dir = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Logs/Benson", isDirectory: true)
        _ = Darwin.rename(dir.appendingPathComponent("events.log").path, dir.appendingPathComponent("events-previous.log").path)
    }()

    private nonisolated static func writeLogSnapshotToDisk(_ snapshot: String) {
        guard !isRunningTests else { return }
        _ = previousLogKept
        let fm = FileManager.default
        let logDir = fm.homeDirectoryForCurrentUser.appendingPathComponent("Library/Logs/Benson", isDirectory: true)
        try? fm.createDirectory(at: logDir, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        try? fm.setAttributes([.posixPermissions: 0o700], ofItemAtPath: logDir.path)

        let logURL = logDir.appendingPathComponent("events.log")
        let tempURL = logDir.appendingPathComponent(".events-\(UUID().uuidString).tmp")
        let data = Data(snapshot.utf8)

        // Create strictly 0600 file atomically via POSIX O_EXCL | O_NOFOLLOW (zero 0644 TOCTOU window).
        let fd = Darwin.open(tempURL.path, O_WRONLY | O_CREAT | O_EXCL | O_NOFOLLOW, 0o600)
        if fd >= 0 {
            data.withUnsafeBytes { rawBuf in
                if let base = rawBuf.baseAddress {
                    _ = Darwin.write(fd, base, rawBuf.count)
                }
            }
            _ = Darwin.close(fd)
            _ = Darwin.rename(tempURL.path, logURL.path)
        }
    }

    public func appendLog(_ entry: String) {
        let safeEntry = PrivacyRedactor.redactText(entry)
        let ts = Self.timeFormatter.string(from: Date())
        recentLog.append("[\(ts)] \(safeEntry)")
        if recentLog.count > Self.logLines {
            recentLog.removeFirst(recentLog.count - Self.logLines)
        }
        hasPendingLogFlush = true
        // Coalesce disk writes every 250 ms so bursty agent logs perform 1 atomic write instead of N!
        if logFlushTask == nil {
            logFlushTask = Task { @MainActor [weak self] in
                try? await Task.sleep(nanoseconds: 250_000_000)
                guard !Task.isCancelled, let self else { return }
                self.flushLogsAsync()
            }
        }
    }

    private func flushLogsAsync() {
        logFlushTask = nil
        guard hasPendingLogFlush else { return }
        hasPendingLogFlush = false
        let snapshot = recentLog.joined(separator: "\n")
        Self.logWriteQueue.async {
            Self.writeLogSnapshotToDisk(snapshot)
        }
    }

    /// Synchronously flushes any coalesced log lines to disk (called on clean app quit).
    public func flushLogsNow() {
        logFlushTask?.cancel()
        logFlushTask = nil
        guard hasPendingLogFlush else { return }
        hasPendingLogFlush = false
        let snapshot = recentLog.joined(separator: "\n")
        Self.logWriteQueue.sync {
            Self.writeLogSnapshotToDisk(snapshot)
        }
    }

    /// Clears the in-memory activity log and truncates `~/Library/Logs/Benson/events.log`.
    public func clearLogs() {
        logFlushTask?.cancel()
        logFlushTask = nil
        hasPendingLogFlush = false
        recentLog.removeAll()
        Self.logWriteQueue.async {
            Self.writeLogSnapshotToDisk("")
            let previous = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Logs/Benson/events-previous.log")
            if !Self.isRunningTests { try? FileManager.default.removeItem(at: previous) }
        }
    }

    /// Pure contrast threshold: invert to a crisp light card with black text whenever the underlying region is dark.
    public nonisolated static func shouldUseLightReplyCard(backgroundLuminance: Double) -> Bool {
        backgroundLuminance < 0.44
    }

    private static func replySamplingRect(for anchor: CGPoint?) -> CGRect? {
        guard let primary = NSScreen.screens.first ?? NSScreen.main else { return nil }
        let primaryH = primary.frame.height
        if let anchor {
            // Find the display containing `anchor` (in CG global top-left coordinates)
            let match = NSScreen.screens.first { s in
                let cg = CGRect(
                    x: s.frame.origin.x,
                    y: primaryH - s.frame.origin.y - s.frame.height,
                    width: s.frame.width,
                    height: s.frame.height
                )
                return cg.contains(anchor)
            } ?? primary
            let cg = CGRect(
                x: match.frame.origin.x,
                y: primaryH - match.frame.origin.y - match.frame.height,
                width: match.frame.width,
                height: match.frame.height
            )
            let localX = anchor.x - cg.minX
            let preferredCenterX = localX < cg.width * 0.5 ? (anchor.x + 195) : (anchor.x - 195)
            let cx = min(max(preferredCenterX, cg.minX + 160), max(cg.minX + 160, cg.maxX - 160))
            let cy = min(max(anchor.y, cg.minY + 120), max(cg.minY + 120, cg.maxY - 110))
            return CGRect(x: cx - 150, y: cy - 55, width: 300, height: 110)
        }
        let notchH = max(primary.safeAreaInsets.top, 24)
        return CGRect(
            x: primary.frame.width * 0.5 - 160,
            y: notchH + 92,
            width: 320,
            height: 110
        )
    }

    /// Incrementally update the reply card while SSE tokens stream in (no TTS, no auto-hide until finalized).
    public func updateStreamingReply(_ text: String, anchor: CGPoint? = nil, avoidRect: CGRect? = nil) {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        let isNew = replyText == nil || !isReplyStreaming
        // An answer to older words does not come up while the user is saying newer ones.
        if isNew, JarvisOrchestrator.shared.isHearingNewerWords { return }
        // Once shown, a reply stays shown while the rest of it comes in.
        if isNew || isReplyOnlySpoken {
            isReplyOnlySpoken = hasVoice && !SpokenReplyPolicy.needsText(
                trimmed, hasButton: false, isError: false, isMacSilent: isNew && AudioOutputProbe.isMacSilent()
            )
        }
        if isNew {
            mouseWhenReplyCame = NSEvent.mouseLocation
            isReplyHoverPaused = false
            if let rect = Self.replySamplingRect(for: anchor),
               let luma = ScreenVisionEngine.shared.regionLuminance(in: rect) {
                self.replyUseLightSurface = Self.shouldUseLightReplyCard(backgroundLuminance: luma)
            } else {
                self.replyUseLightSurface = (NSApp?.effectiveAppearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua)
            }
            self.replyAvoidRect = avoidRect
        } else if let avoidRect {
            self.replyAvoidRect = avoidRect
        }
        replyHideTask?.cancel()
        replyHideTask = nil
        self.replyAnchorPoint = anchor
        self.replyActionLabel = nil
        self.replyAction = nil
        self.isReplyStreaming = true
        BarDrop.shared.answered()
        if self.replyText != trimmed {
            self.replyText = trimmed
        }
        // Speak each sentence as soon as it is complete instead of waiting for the whole reply.
        if speaksAloud {
            DarianTTSPlayer.shared.speakStreamingSnapshot(trimmed, voice: spokenVoice)
        }
    }

    private var isReplyHoverPaused: Bool = false
    /// Where the mouse was when the reply came up. A mouse that has not moved since does not hold it.
    private var mouseWhenReplyCame = CGPoint.zero
    nonisolated static func holdsReply(mouse: CGPoint, whenReplyCame: CGPoint) -> Bool {
        hypot(mouse.x - whenReplyCame.x, mouse.y - whenReplyCame.y) > 4
    }
    /// Until when somebody may still be reading the reply.
    private var replyReadUntil: Date?
    private var demoTourTask: Task<Void, Never>?
    private var demoDrawingIDs: Set<UUID> = []

    /// Re-sample dark/light reply-card polarity directly behind the card's actual rendered rect
    /// (called by `HUDOverlayController` after repositioning outside drawings).
    public func refreshReplySurfaceLuminance(in globalRect: CGRect) {
        guard globalRect.width >= 8, globalRect.height >= 8 else { return }
        if let luma = ScreenVisionEngine.shared.regionLuminance(in: globalRect) {
            let useLight = Self.shouldUseLightReplyCard(backgroundLuminance: luma)
            if self.replyUseLightSurface != useLight {
                self.replyUseLightSurface = useLight
            }
        }
    }

    /// Pause or resume the reply card's auto-hide timer while the user hovers over it to read, scroll, or copy.
    public func setReplyHoverPaused(_ paused: Bool) {
        guard isReplyHoverPaused != paused,
              !paused || Self.holdsReply(mouse: NSEvent.mouseLocation, whenReplyCame: mouseWhenReplyCame) else { return }
        isReplyHoverPaused = paused
        if paused {
            replyHideTask?.cancel()
            replyHideTask = nil
        } else if !isReplyStreaming, replyText != nil {
            scheduleReplyAutoHide(after: max(3.5, replyReadUntil?.timeIntervalSinceNow ?? 0))
        }
    }

    private func scheduleReplyAutoHide(after seconds: Double) {
        replyHideTask?.cancel()
        replyHideTask = Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: UInt64(max(1.0, seconds) * 1_000_000_000))
            // Not before Benson has finished saying it.
            while !Task.isCancelled, DarianTTSPlayer.shared.isSpeaking { try? await Task.sleep(for: .milliseconds(300)) }
            guard !Task.isCancelled, let self else { return }
            if self.pendingConfirmation == nil && !self.isReplyHoverPaused {
                self.replyText = nil
                self.replyAnchorPoint = nil
                self.replyAvoidRect = nil
                self.replyActionLabel = nil
                self.replyAction = nil
                ShortAnswerWindow.close()
            }
        }
    }

    public func stopOfflineDemoTour() {
        let wasRunning = (demoTourTask != nil)
        demoTourTask?.cancel()
        demoTourTask = nil
        guard wasRunning else { return }
        hideAgentCursor()
        if !demoDrawingIDs.isEmpty {
            let ids = demoDrawingIDs
            demoDrawingIDs.removeAll()
            drawings.removeAll { ids.contains($0.id) }
        }
        VoiceMeterState.shared.update(0)
        if liveStatusText == "Working" {
            liveStatusText = ""
        }
    }

    /// Keyless, zero-permission offline visual tour showcasing Benson's bar, cursor arc, hand-drawn overlay, and reply card.
    public func playOfflineDemoTour() {
        guard phase == .sleeping, pendingConfirmation == nil else { return }
        demoTourTask?.cancel()
        demoTourTask = Task { @MainActor [weak self] in
            guard let self else { return }
            defer {
                self.demoTourTask = nil
                VoiceMeterState.shared.update(0)
            }
            let primary = NSScreen.screens.first ?? NSScreen.main
            let w = Double(primary?.frame.width ?? 1440)
            let h = Double(primary?.frame.height ?? 900)

            // Clamp safely for 13" displays while leaving open right-hand space for the adaptive reply card.
            let boxW = min(300.0, max(190.0, w * 0.23))
            let boxH = min(92.0, max(68.0, h * 0.11))
            let boxLeft = min(max(170.0, w * 0.28 - boxW * 0.5), max(170.0, w - boxW - 40.0))
            let boxTop = min(max(190.0, h * 0.42 - boxH * 0.5), max(190.0, h - boxH - 180.0))
            let boxCenter = CGPoint(x: boxLeft + boxW * 0.5, y: boxTop + boxH * 0.5)
            let circleCX = max(64.0, boxLeft - 96.0)
            let circleCY = min(max(190.0, Double(boxCenter.y) - 10.0), max(190.0, h - 160.0))

            self.liveStatusText = ""
            self.phase = .listening
            SoundCuePlayer.shared.play(.wake)
            let demoLevels: [Float] = [0.22, 0.48, 0.66, 0.38, 0.58, 0.30, 0.12, 0.0]
            for lvl in demoLevels {
                guard !Task.isCancelled, self.phase == .listening else { return }
                VoiceMeterState.shared.update(lvl)
                try? await Task.sleep(nanoseconds: 110_000_000)
            }
            guard !Task.isCancelled, self.phase == .listening else { return }

            self.phase = .thinking
            SoundCuePlayer.shared.play(.noted)
            try? await Task.sleep(nanoseconds: 680_000_000)
            guard !Task.isCancelled, self.phase == .thinking else { return }

            self.liveStatusText = "Working"
            self.phase = .acting
            let startPt = CGPoint(x: circleCX, y: circleCY)
            let ctrlPt = CGPoint(x: (startPt.x + boxCenter.x) * 0.5, y: min(startPt.y, boxCenter.y) - 48)
            let steps = 16
            for i in 1...steps {
                guard !Task.isCancelled, self.phase == .acting else { return }
                let t = CGFloat(i) / CGFloat(steps)
                let ease = t * t * (3 - 2 * t)
                let inv = 1 - ease
                let px = inv * inv * startPt.x + 2 * inv * ease * ctrlPt.x + ease * ease * boxCenter.x
                let py = inv * inv * startPt.y + 2 * inv * ease * ctrlPt.y + ease * ease * boxCenter.y
                self.moveAgentCursor(
                    to: CGPoint(x: px, y: py),
                    clicked: i == steps,
                    autoHideAfter: i == steps ? 0.9 : 0.4
                )
                try? await Task.sleep(nanoseconds: 22_000_000)
            }
            guard !Task.isCancelled, self.phase == .acting else { return }

            let arrowStartX = circleCX + 32.0
            let arrowEndX = max(arrowStartX + 24.0, boxLeft - 10.0)
            let circle = HUDDrawing(
                kind: .circle,
                x: circleCX,
                y: circleCY,
                width: 48,
                height: 48,
                label: "Start",
                colorHex: "green",
                persist: false
            )
            let arrow = HUDDrawing(
                kind: .arrow,
                x: arrowStartX,
                y: circleCY,
                endX: arrowEndX,
                endY: Double(boxCenter.y),
                colorHex: "amber",
                persist: false
            )
            let box = HUDDrawing(
                kind: .box,
                x: boxLeft,
                y: boxTop,
                width: boxW,
                height: boxH,
                label: "Hand-drawn highlight",
                colorHex: "blue",
                persist: false
            )
            // Marks, so that they go by themselves.
            let demoItems = [circle, arrow, box].map { item in
                var item = item
                item.isOnTarget = true
                return item
            }
            self.demoDrawingIDs = Set(demoItems.map(\.id))
            self.addDrawings(demoItems, fadeAfter: 9)

            SoundCuePlayer.shared.play(.done)
            self.phase = .sleeping
            self.liveStatusText = ""
            self.showReply(
                "Offline Demo\n\(AssistantName.current) listens **100% locally**, draws right over your screen, and pauses this card while you hover to copy or scroll. Add an API key (or local Ollama) whenever you're ready!",
                autoHideAfter: 6.0,
                speak: false,
                anchor: boxCenter
            )
        }
    }

    public func showReply(
        _ text: String,
        autoHideAfter seconds: Double? = 0,
        speak: Bool = true,
        anchor: CGPoint? = nil,
        avoidRect: CGRect? = nil,
        actionLabel: String? = nil,
        isError: Bool = false,
        action: (@MainActor () -> Void)? = nil
    ) {
        let rawTrimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !rawTrimmed.isEmpty else { return }

        // Raw provider failures become one plain sentence with one action; the detail stays in the log.
        var spokenText = rawTrimmed
        var resolvedActionLabel = actionLabel
        var resolvedAction = action
        var minimumSeconds: Double = 0
        let friendly = isError ? nil : ErrorPresenter.present(
            rawReply: rawTrimmed,
            provider: providerChoice,
            openRouterRouting: activeOpenRouterRouting
        )
        let isErrorReply = isError || friendly != nil
        if let friendly {
            spokenText = friendly.message
            recordError(friendly.message)
            if phase == .error { errorPillLabel = friendly.pillLabel }
            if let target = friendly.action, let label = friendly.actionLabel, resolvedAction == nil || friendly.kind != .missingKey {
                resolvedActionLabel = label
                resolvedAction = { ErrorPresenter.perform(target) }
            }
            minimumSeconds = 9.0
        } else if isError || phase == .error {
            recordError(rawTrimmed)
            if isError {
                minimumSeconds = resolvedAction != nil ? 9.0 : 6.5
                if phase == .error && errorPillLabel == nil {
                    errorPillLabel = "Error"
                }
            }
        }
        // Keep every reply card as one unified text block (what was heard stays in the log and pill hover text).
        let invitesAnswer = ShortAnswerWindow.replyInvitesAnswer(spokenText)
        let isHeard = speak && hasVoice
        let speak = speak && !LiveDesk.shared.tells(spokenText, isProblem: isErrorReply)
        let trimmed = spokenText

        let isStreamContinuation = isReplyStreaming
            || (replyText.map { !$0.isEmpty && (trimmed.hasPrefix($0) || $0.hasPrefix(trimmed)) } ?? false)
        if !isStreamContinuation {
            mouseWhenReplyCame = NSEvent.mouseLocation
            isReplyHoverPaused = false
            if let rect = Self.replySamplingRect(for: anchor),
               let luma = ScreenVisionEngine.shared.regionLuminance(in: rect) {
                self.replyUseLightSurface = Self.shouldUseLightReplyCard(backgroundLuminance: luma)
            } else {
                self.replyUseLightSurface = (NSApp?.effectiveAppearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua)
            }
        }
        let cleanedActionLabel = resolvedActionLabel?.trimmingCharacters(in: .whitespacesAndNewlines)
        let hasValidAction = (cleanedActionLabel?.isEmpty == false) && resolvedAction != nil
        self.replyAnchorPoint = anchor
        self.replyAvoidRect = avoidRect
        self.replyActionLabel = hasValidAction ? cleanedActionLabel : nil
        self.replyAction = hasValidAction ? resolvedAction : nil
        self.isReplyOnlySpoken = isHeard
            && (isReplyOnlySpoken || !isStreamContinuation)
            && !SpokenReplyPolicy.needsText(
                trimmed, hasButton: hasValidAction, isError: isErrorReply, isMacSilent: AudioOutputProbe.isMacSilent()
            )
        self.isReplyStreaming = false
        BarDrop.shared.answered()
        self.replyText = trimmed
        self.lastReplyText = trimmed
        AwayNotes.shared.replied(trimmed, isError: isErrorReply)
        if speak && spokenVoice != .off {
            // Continues a reply that was already being spoken sentence by sentence while it streamed.
            DarianTTSPlayer.shared.finishStreamingReply(spokenText, voice: spokenVoice)
        } else {
            DarianTTSPlayer.shared.endStreamingReplySilently()
            // With no spoken voice, VoiceOver users still need to hear the reply.
            AccessibilityAnnouncer.announce(spokenText, highPriority: isErrorReply)
        }
        // While Benson's own question is on screen, a one-word answer is an answer, not noise.
        if invitesAnswer, !isErrorReply {
            ShortAnswerWindow.open(forSeconds: max(seconds ?? 20.0, 12.0))
        } else {
            ShortAnswerWindow.close()
        }
        replyHideTask?.cancel()
        if let rawSeconds = seconds {
            let seconds = max(rawSeconds, minimumSeconds)
            // `seconds` is the least a reply gets: the words themselves say how long they take to read.
            let reading = ReadingTime.seconds(for: trimmed), readTime = max(seconds, reading)
            self.replyReadUntil = Date().addingTimeInterval(reading)
            // Keep any active non-persistent annotations visible for the full duration of the reply card
            if drawings.contains(where: { !$0.persist }) {
                scheduleEphemeralDrawingFade(after: readTime + 1.0)
            }
            if !isReplyHoverPaused {
                scheduleReplyAutoHide(after: readTime)
            }
        }
    }

    /// Hangs a hint on the reply that is showing. Without one it comes up by itself. False when there is no place for it.
    func show(_ tip: Tip) -> Bool {
        guard questionOnScreen == nil, !isReplyStreaming else { return false }
        var follow: (@MainActor () -> Void)?
        if tip == .balanced {
            follow = { [weak self] in
                self?.reasoningEffort = SimpleEffortLevel.balanced.effort
                self?.appendLog("Effort: Balanced, from the tip")
            }
        }
        guard let reply = replyText else {
            // It is no answer, so "say that again" does not mean it.
            let last = lastReplyText
            showReply(tip.text, autoHideAfter: 12, speak: false, actionLabel: tip.button, action: follow)
            lastReplyText = last
            return true
        }
        // One button is enough, and a reply that is only heard has no card.
        guard replyCardText != nil, replyActionLabel == nil else { return false }
        replyAction = follow
        replyActionLabel = tip.button
        replyTip = tip.text
        AccessibilityAnnouncer.announce(tip.text)
        let reading = ReadingTime.seconds(for: "\(reply)\n\(tip.text)")
        replyReadUntil = Date().addingTimeInterval(reading)
        if !isReplyHoverPaused { scheduleReplyAutoHide(after: reading + (tip.button == nil ? 0 : 3)) }
        return true
    }

    public func clearLastReply() {
        lastReplyText = nil
    }

    /// Shows the last reply again, or says it again when spoken replies are on.
    public func recallLastReply(aloud: Bool = false) {
        guard let last = lastReplyText, !last.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return }
        showReply(last, speak: aloud)
    }

    /// The user says something new. A reply that there was no time to read yet stays until there was, or until the next
    /// reply takes its place.
    public func dismissReplyOnceRead() {
        guard replyText != nil, !isReplyStreaming, let left = replyReadUntil?.timeIntervalSinceNow, left > 0.5 else { return dismissReply() }
        ShortAnswerWindow.close()
        DarianTTSPlayer.shared.stop()
        if !isReplyHoverPaused { scheduleReplyAutoHide(after: left) }
    }

    public func dismissReply() {
        replyHideTask?.cancel()
        replyReadUntil = nil
        isReplyHoverPaused = false
        isReplyStreaming = false
        replyText = nil
        replyAnchorPoint = nil
        replyAvoidRect = nil
        replyActionLabel = nil
        replyAction = nil
        ShortAnswerWindow.close()
        DarianTTSPlayer.shared.stop()
    }

    /// New drawings for a request. What was on screen stays when they add to it.
    func draw(_ items: [HUDDrawing], for request: UUID?) {
        let isSameTask = request != nil && request == drawingsMadeBy
        let kept = DrawingsOnScreen.kept(drawings, adding: items, sameTask: isSameTask)
        drawingsSheet = DrawingsOnScreen.sheet(for: items, among: kept, sameTask: isSameTask) ?? UUID()
        if kept.isEmpty { clearDrawings() } else { drawings = kept }
        drawingsMadeBy = request
        addDrawings(items)
    }

    public func addDrawings(_ items: [HUDDrawing], fadeAfter seconds: Double? = nil, ownerPID: pid_t? = nil) {
        guard !items.isEmpty else { return }
        let ownPID = ProcessInfo.processInfo.processIdentifier
        let resolvedOwner = ownerPID ?? NSWorkspace.shared.frontmostApplication?.processIdentifier
        if let resolvedOwner, resolvedOwner != ownPID {
            drawingsOwnerPID = resolvedOwner
        }
        drawingsSpace = SpaceProbe.spaceInFront()
        areDrawingsAway = false
        drawings.append(contentsOf: items.map { $0.on(sheet: drawingsSheet) })
        if items.contains(where: { !$0.persist }) {
            scheduleEphemeralDrawingFade(after: seconds ?? DrawingsOnScreen.secondsToLook(at: drawings))
        }
        MarkFollower.shared.follow(items, in: drawingsOwnerPID)
    }

    /// What they mark has moved, so they have too. Nobody has touched them: their time goes on.
    func shiftMarks(_ shifts: [UUID: CGVector]) {
        drawings = drawings.map { item in shifts[item.id].map(item.dragged) ?? item }
    }

    /// Only ever later than it was: a short reply beside a mark does not take it away sooner.
    private func scheduleEphemeralDrawingFade(after seconds: Double) {
        guard !DrawingsOnScreen.passing(drawings).isEmpty else { return }
        drawingFadeTask?.cancel()
        drawingsFadeAt = max(drawingsFadeAt ?? .distantPast, Date().addingTimeInterval(max(1, seconds)))
        drawingFadeTask = Task { @MainActor [weak self] in
            while let self, let end = self.drawingsFadeAt {
                let left = end.timeIntervalSinceNow
                // Something is being done, maybe to the drawing: it doesn't go in the middle of that.
                let isBusy = [.thinking, .acting, .confirming].contains(self.phase) || self.isDraggingDrawings
                if left <= 0, !isBusy { break }
                try? await Task.sleep(nanoseconds: UInt64(max(left, isBusy ? 2 : 0.05) * 1_000_000_000))
                if Task.isCancelled { return }
            }
            self?.clearEphemeralDrawings()
        }
    }

    /// How long the drawings that go by themselves still have.
    var secondsUntilDrawingsFade: Double? { drawingsFadeAt?.timeIntervalSinceNow }

    public func clearDrawings() {
        drawingFadeTask?.cancel()
        drawingFadeTask = nil
        drawingsFadeAt = nil
        drawingsOwnerPID = nil
        drawingsMadeBy = nil
        areDrawingsAway = false
        drawings.removeAll()
    }

    /// The user or Benson has just done something with them, so somebody looks at them: the time starts again.
    func keepDrawings() { scheduleEphemeralDrawingFade(after: DrawingsOnScreen.secondsToLook(at: drawings)) }

    /// The user has clicked these away.
    func removeDrawings(_ ids: Set<UUID>) {
        let left = drawings.filter { !ids.contains($0.id) }
        if left.isEmpty { clearDrawings() } else { drawings = left }
    }

    func moveDrawings(by d: CGVector) {
        drawings = drawings.map { $0.moved(by: d) }
        keepDrawings()
    }

    /// The user has dragged some of them. `display`: onto another one, where they are laid out anew.
    func dragDrawings(_ ids: Set<UUID>, by d: CGVector, onto display: CGRect? = nil) {
        let shift = display.map { display in
            let items = drawings.filter { ids.contains($0.id) }, box = DrawingsOnScreen.bounds(items)
            return DrawingsOnScreen.shift(items, to: CGPoint(x: box.midX + d.dx, y: box.midY + d.dy), displays: [display])
        }
        drawings = drawings.map { item in
            guard ids.contains(item.id) else { return item }
            guard let shift else { return item.dragged(by: d) }
            var there = item.moved(by: shift)
            there.isDrawn = true
            return there
        }
        keepDrawings()
    }

    public func clearEphemeralDrawings() {
        drawingFadeTask?.cancel()
        drawingFadeTask = nil
        drawingsFadeAt = nil
        let passing = Set(DrawingsOnScreen.passing(drawings).map(\.id))
        if !passing.isEmpty { drawings.removeAll { passing.contains($0.id) } }
        if drawings.isEmpty {
            drawingsOwnerPID = nil
            drawingsMadeBy = nil
            areDrawingsAway = false
        }
    }

    /// A mark or two points at something in an app, and is gone when the user leaves that. A picture stays over every app, but
    /// only on the desktop it was made on: it waits there for them.
    /// `activePID`: the app in front now, nil when only the desktop changed. Benson itself doesn't count.
    public func handleWorkspaceAppChanged(
        activePID: pid_t? = nil,
        terminatedPID: pid_t? = nil,
        ownPID: pid_t = ProcessInfo.processInfo.processIdentifier,
        space given: Int? = nil
    ) {
        guard !drawings.isEmpty, let owner = drawingsOwnerPID else { return }
        func leave() {
            guard DrawingsOnScreen.isPicture(drawings) else { return clearDrawings() }
            let marks = Set(drawings.filter(\.isOnTarget).map(\.id))
            if !marks.isEmpty { removeDrawings(marks) }
        }
        if let terminatedPID {
            if terminatedPID == owner { leave() }
            return
        }
        guard let front = activePID ?? NSWorkspace.shared.frontmostApplication?.processIdentifier else { return }
        let space = given ?? SpaceProbe.spaceInFront()
        let isOtherSpace = space != nil && drawingsSpace != nil && space != drawingsSpace
        if isOtherSpace || (front != ownPID && front != owner) { leave() }
        if !drawings.isEmpty, areDrawingsAway != isOtherSpace { areDrawingsAway = isOtherSpace }
    }

    /// Benson's pointer sets off to a point, for everyone to see, from where it is, else from where the user's own is.
    /// Nothing waits for it, and a press that comes before it does shows once it is there. `still`: the user has asked the
    /// system for less movement.
    func sendAgentCursor(
        to point: CGPoint, from start: CGPoint? = nil, autoHideAfter seconds: Double = 0.75, still: Bool = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
    ) {
        if let there = pointerJourney?.to, PointerJourney.distance(there, point) < PointerJourney.near { return }
        let start = agentCursorPoint ?? start ?? CGEvent(source: nil)?.location ?? point
        let takes = PointerJourney.duration(from: start, to: point, still: still)
        pointerJourney = nil
        guard takes > 0 else { return moveAgentCursor(to: point, autoHideAfter: seconds) }
        cursorHideTask?.cancel()
        pointerJourney = (point, false)
        agentCursorPoint = start
        let began = ProcessInfo.processInfo.systemUptime
        cursorHideTask = Task { @MainActor [weak self] in
            while true {
                try? await Task.sleep(nanoseconds: 12_000_000)
                guard !Task.isCancelled, let self else { return }
                let part = (ProcessInfo.processInfo.systemUptime - began) / takes
                guard part < 1 else { break }
                agentCursorPoint = PointerJourney.at(start, point, part: part)
            }
            guard let self else { return }
            let wasPressed = pointerJourney?.wasPressed ?? false
            pointerJourney = nil
            moveAgentCursor(to: point, clicked: wasPressed, autoHideAfter: seconds)
        }
    }

    public func moveAgentCursor(to point: CGPoint, clicked: Bool = false, autoHideAfter seconds: Double = 0.55) {
        if let there = pointerJourney?.to, PointerJourney.distance(there, point) < PointerJourney.near {
            if clicked { pointerJourney?.wasPressed = true }
            return
        }
        pointerJourney = nil
        agentCursorPoint = point
        if clicked {
            agentCursorClickTick += 1
        }
        cursorHideTask?.cancel()
        cursorHideTask = Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: UInt64(seconds * 1_000_000_000))
            guard !Task.isCancelled, let self else { return }
            self.agentCursorPoint = nil
        }
    }

    public func hideAgentCursor() {
        cursorHideTask?.cancel()
        pointerJourney = nil
        agentCursorPoint = nil
    }

    static let voiceIDRejectionSeconds = 6.0

    func showVoiceIDRejection(_ note: String = "Voice ID: not you?") {
        voiceIDRejectionTask?.cancel()
        voiceIDRejectionNote = note
        isVoiceIDRejectionShown = true
        voiceIDRejectionTask = Task { @MainActor [weak self] in
            try? await Task.sleep(for: .seconds(Self.voiceIDRejectionSeconds))
            guard !Task.isCancelled else { return }
            self?.isVoiceIDRejectionShown = false
        }
    }

    func hideVoiceIDRejection() {
        voiceIDRejectionTask?.cancel()
        if isVoiceIDRejectionShown { isVoiceIDRejectionShown = false }
    }

    /// Briefly acknowledge a live steering note on the status pill with an emerald rim flash and `"Noted"` label, or `text`.
    public func flashSteeringNoted(_ text: String = "Noted", seconds: Double = 1) {
        steeringNotedTask?.cancel()
        steeringNotedFlash = true
        liveStatusText = text
        steeringNotedTask = Task { @MainActor [weak self] in
            try? await Task.sleep(for: .seconds(seconds))
            guard !Task.isCancelled, let self else { return }
            self.steeringNotedFlash = false
            if self.liveStatusText == text {
                self.liveStatusText = ""
            }
            self.steeringNotedTask = nil
        }
    }

    public func showUndoChip(summary: String, durationSeconds: Double = 4.2) {
        let dur = max(0.5, durationSeconds, ReadingTime.seconds(for: summary))
        undoChipHideTask?.cancel()
        undoChipHideTask = nil
        lastTaskUndoSummary = summary
        undoAnswer = .none
        undoChipDuration = dur
        undoChipRemainingSeconds = dur
        isUndoHoverPaused = false
        undoChipStartedAt = Date()
        canUndoLastTask = true
        StatusPillController.shared.syncNow(appState: self)
        scheduleUndoChipAutoHide(after: dur)
    }

    private func scheduleUndoChipAutoHide(after seconds: Double) {
        undoChipHideTask?.cancel()
        let clamped = max(0.25, seconds)
        undoChipHideTask = Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: UInt64(clamped * 1_000_000_000))
            guard !Task.isCancelled, let self, !self.isUndoHoverPaused else { return }
            self.undoChipHideTask = nil
            self.canUndoLastTask = false
            self.lastTaskUndoSummary = ""
            self.undoChipStartedAt = nil
            StatusPillController.shared.syncNow(appState: self)
        }
    }

    public func setUndoHoverPaused(_ paused: Bool) {
        guard isUndoHoverPaused != paused, undoAnswer == .none else { return }
        isUndoHoverPaused = paused
        if paused {
            undoChipHideTask?.cancel()
            undoChipHideTask = nil
            if let started = undoChipStartedAt {
                let elapsed = max(0, Date().timeIntervalSince(started))
                undoChipRemainingSeconds = max(0.8, undoChipDuration - elapsed)
            }
        } else if canUndoLastTask {
            let resumed = min(undoChipDuration, max(1.2, undoChipRemainingSeconds))
            undoChipRemainingSeconds = resumed
            undoChipStartedAt = Date().addingTimeInterval(-(undoChipDuration - resumed))
            scheduleUndoChipAutoHide(after: resumed)
        }
    }

    /// Keeps the chip there while things are taken back, and ticks it off when something was. What there is to say is said
    /// at once: the tick holds nothing up. Nil when an undo is under way already.
    func undoing(_ takeBack: () async -> ActionJournal.Rewound) async -> ActionJournal.Rewound? {
        guard undoAnswer == .none else { return nil }
        undoChipHideTask?.cancel()
        undoChipHideTask = nil
        undoAnswer = .heard
        let result = await takeBack()
        // A new command has put the chip away.
        guard undoAnswer == .heard else { return result }
        guard result.tookBack, canUndoLastTask else { hideUndoChip(); return result }
        undoAnswer = .yes(always: false)
        undoChipHideTask = Task { @MainActor [weak self] in
            try? await Task.sleep(for: .seconds(QuestionAnswer.tickSeconds + QuestionAnswer.leaveSeconds))
            guard !Task.isCancelled, let self else { return }
            self.hideUndoChip()
            StatusPillController.shared.syncNow(appState: self)
        }
        return result
    }

    public func hideUndoChip() {
        undoChipHideTask?.cancel()
        undoChipHideTask = nil
        undoAnswer = .none
        canUndoLastTask = false
        lastTaskUndoSummary = ""
        undoChipStartedAt = nil
        isUndoHoverPaused = false
    }

    public func updateBackgroundPiP(jpegData: Data, tabID: String, tabTitle: String) {
        backgroundPiPThumbnail = jpegData
        backgroundPiPTabID = tabID
        backgroundPiPTabTitle = tabTitle
        StatusPillController.shared.syncNow(appState: self)
    }

    public func clearBackgroundPiP() {
        backgroundPiPThumbnail = nil
        backgroundPiPTabID = nil
        backgroundPiPTabTitle = ""
    }

    public func refreshMemoryUsage() {
        var info = task_vm_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout<task_vm_info_data_t>.size) / 4
        let kerr: kern_return_t = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count)
            }
        }
        if kerr == KERN_SUCCESS {
            self.memoryMB = Int(info.phys_footprint / (1024 * 1024))
        }
    }

    private static let timeFormatter: DateFormatter = {
        let df = DateFormatter()
        df.dateFormat = "HH:mm:ss"
        return df
    }()
}
