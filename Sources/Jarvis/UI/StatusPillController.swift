import AppKit
import AVFoundation
import Combine
import QuartzCore
import SwiftUI

/// The user's words while they speak (`LivePreviewText`): agreed words, then a dimmed tail. A card shows them, the bar a wave.
/// Observes ONLY live hearing text so partial speech updates never redraw `AppState` or unrelated bar controls.
@MainActor
public final class LiveCaptionState: ObservableObject {
    public static let shared = LiveCaptionState()

    @Published public private(set) var confirmedText: String = ""
    @Published public private(set) var uncertainText: String = ""

    public var hasText: Bool {
        !confirmedText.isEmpty || !uncertainText.isEmpty
    }

    private init() {}

    public func update(confirmed: String, uncertain: String) {
        let safeConfirmed = confirmed.isEmpty ? "" : PrivacyRedactor.redactText(confirmed)
        let safeUncertain = uncertain.isEmpty ? "" : PrivacyRedactor.redactText(uncertain)
        if confirmedText != safeConfirmed { confirmedText = safeConfirmed }
        if uncertainText != safeUncertain { uncertainText = safeUncertain }
    }

    public func clear() {
        if !confirmedText.isEmpty { confirmedText = "" }
        if !uncertainText.isEmpty { uncertainText = "" }
    }
}

/// Display state of Benson's single unified top floating bar.
public enum UnifiedBarDisplayMode: Equatable, Sendable {
    case hidden
    case ready(isOpenMic: Bool)
    case typing(isSteering: Bool)
    case undoChip
    case working
    /// Benson watches the user do a task. It says so all the while.
    case showing
    /// Benson takes notes, or the user talks with a live model: one line and one button.
    case noting
}

/// Floating panel that stays non-activating and non-key while resting, listening, or working,
/// and dynamically accepts keyboard focus ONLY while inline typing mode is open.
private final class StatusPillPanel: NSPanel {
    var allowsKeyFocus: Bool = false
    var onEscapePressed: (() -> Void)?

    override var canBecomeKey: Bool { allowsKeyFocus }
    override var canBecomeMain: Bool { false }

    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect {
        frameRect
    }

    override func cancelOperation(_ sender: Any?) {
        onEscapePressed?()
    }
}

/// Ensures first-click responsiveness on the non-activating bar (mic button, type box, Stop, Resume, Confirm)
/// even while another application is frontmost.
private final class UnifiedBarHostingView<Content: View>: NSHostingView<Content> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    required init(rootView: Content) {
        super.init(rootView: rootView)
        registerForDraggedTypes(BarDrop.types)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { nil }

    // A file, a picture or some text can be dropped on the bar. The window is larger than what is seen of it.
    private func over(_ drag: NSDraggingInfo) -> NSDragOperation {
        let isOver = StatusPillController.shared.isBar(at: NSEvent.mouseLocation)
        if BarDrop.shared.isOver != isOver { BarDrop.shared.isOver = isOver }
        return isOver ? .copy : []
    }

    override func draggingEntered(_ sender: NSDraggingInfo) -> NSDragOperation { over(sender) }
    override func draggingUpdated(_ sender: NSDraggingInfo) -> NSDragOperation { over(sender) }
    override func draggingExited(_ sender: NSDraggingInfo?) { BarDrop.shared.isOver = false }
    override func draggingEnded(_ sender: NSDraggingInfo) { BarDrop.shared.isOver = false }

    override func performDragOperation(_ sender: NSDraggingInfo) -> Bool {
        BarDrop.shared.isOver = false
        let things = BarDrop.things(on: sender.draggingPasteboard)
        guard things.isEmpty else {
            BarDrop.shared.add(things)
            return true
        }
        return BarDrop.shared.addPromised(on: sender.draggingPasteboard)
    }
}

/// Observable presentation, geometry, and inline command-input state for the unified top bar.
@MainActor
private final class UnifiedBarState: ObservableObject {
    @Published var isVisible: Bool = false
    @Published var isPresented: Bool = false
    @Published var isTyping: Bool = false
    /// The to-do list is under the bar, and its line for a new one has the keyboard.
    @Published var showsToDos: Bool = false
    @Published var isWritingToDo: Bool = false
    /// The line under the bar, and under the list while that shows.
    @Published var tip: Tip?
    @Published var isSteeringMode: Bool = false
    @Published var inputText: String = ""
    @Published var placeholder: String = "Ask \(AssistantName.current) anything…"
    @Published var focusTrigger: Int = 0
    @Published var hotkeyHint: String = "⌥ Space"
    @Published var hotkeySpokenName: String? = "Option + Space"
    @Published var alwaysShowCommandBar: Bool = RestingTypeBarSettings.isEnabled()
    @Published var isNotchDocked: Bool = false
    @Published var notchHeight: CGFloat = 0
    @Published var notchWidth: CGFloat = 0
    @Published var topBleed: CGFloat = 0
    /// Under the notch the bar is exactly as wide as the notch: waiting, listening and working.
    @Published var isNotchWide: Bool = false
    /// How big the bar is drawn: tucked into the notch, a small pill, or the full bar.
    @Published var form: TopBarForm = .full
    /// Distance from the top of the window to the top of the bar (or, when `opensAbove`, from the
    /// bottom of the window to the bottom of the bar).
    @Published var barEdgeInset: CGFloat = 6
    /// The bar sits in the lower half of its display: cards open above it, and it grows upward.
    @Published var opensAbove: Bool = false
    /// Distance from the bar's resting center to the left and right limits of its display, so
    /// wider content (typing, a confirmation) shifts inward instead of running off screen.
    @Published var leftRoom: CGFloat = 100_000
    @Published var rightRoom: CGFloat = 100_000
    @Published var isAtTopCenter: Bool = true

    /// Horizontal shift that keeps something `width` wide, centered on the bar, on screen.
    func offset(forWidth width: CGFloat) -> CGFloat {
        TopBarGeometry.centeringOffset(width: width, leftRoom: leftRoom, rightRoom: rightRoom)
    }
}

/// Unified pure-black top morphing command & status bar:
/// - Ready / Open-Mic: compact always-available input prompt ("Ask Benson…") + live voice indicator
///   inside the bar (Benson's mark: still when asleep, its rings follow the voice when open-mic is active)
/// - Typing / Steering: expands smoothly in place to accept typed commands or live mid-task steering
/// - Working: morphs in place into Benson's mark (it moves with the state) + fixed-vocabulary status
///   verb ("Listening", "Thinking", "Opening YouTube", "Clicking", "Paused") + Stop / Resume / Dismiss
/// - Guide Mode, Undo chip, SafetyGate Confirm popover, and Background Browser Mini-PiP all share the same surface
/// - Live Stealth on Screen Share (`sharingType = .none` while typing or when Stealth is enabled)
@MainActor
public final class StatusPillController: NSObject, NSWindowDelegate {
    public static let shared = StatusPillController()

    private static let syntheticEventTag: Int64 = 0x4A52_5653_0001
    private static let maxHistoryCount = 30
    /// Width of the bar while resting or working, away from the notch (wider only for a notch over 220 pt).
    public nonisolated static let compactBarWidth: CGFloat = 264
    /// What Benson says hangs from the bar and is always this wide, as text needs the room. The bar itself has the notch's
    /// width under the notch, and never changes it for a reply.
    private static let compactPanelWidth: CGFloat = 420
    private static let confirmPanelWidth: CGFloat = 468
    private static let typingPanelWidth: CGFloat = NotchBarLayout.barWidth + NotchBarLayout.sidePadding * 2.0
    private static let compactRowHeight: CGFloat = 36
    private static let floatingCompactRowHeight: CGFloat = 38
    private static let typingRowHeight: CGFloat = 48
    /// Transparent space between the bar and the window edge it hangs from, for the appear animation.
    private static let barEdgePadding: CGFloat = 6
    /// Transparent space on the far side of the bar. Nothing is drawn there: the bar has no shadow.
    private static let barFarPadding: CGFloat = 8
    /// Space the background tab preview needs next to the bar.
    private static let backgroundTabCardExtent: CGFloat = 166
    /// Widths of what can sit next to the bar, so it can be kept on screen.
    nonisolated static let backgroundTabCardWidth: CGFloat = 192
    nonisolated static let pausedRowWidth: CGFloat = 344
    /// How long the pointer rests on the small bar before it opens up.
    private static let hoverDwellNanos: UInt64 = 150_000_000
    /// How long the full bar stays open after the pointer leaves or Benson finishes.
    private static let collapseDelayNanos: UInt64 = 700_000_000
    /// Long enough for the bar's spring to settle before its window shrinks to fit.
    private static let panelShrinkDelay: TimeInterval = 0.36

    /// Where everything in the bar's window went on the last sync, in AppKit screen coordinates.
    private struct BarLayout {
        let screen: TopBarScreen
        /// The full bar at rest, where the user placed it.
        let restFrame: CGRect
        let panelFrame: CGRect
        /// The bar as currently drawn (its size depends on the form and the state).
        let barRect: CGRect
        /// The confirmation card or background tab preview next to the bar, if one is showing.
        let cardRect: CGRect?
        /// The to-do list, which goes on where the bar ends.
        let listRect: CGRect?
        let opensAbove: Bool
        let form: TopBarForm
        /// Where the pointer counts as being on the bar (it keeps the full bar open).
        let hoverZone: CGRect
    }

    /// One press on the bar, from mouse down to mouse up.
    private struct PointerSession {
        let startMouse: CGPoint
        let startBarFrame: CGRect
        let isSynthetic: Bool
        var isMoving = false
        var isReleased = false
        var barFrame: CGRect?
        var screenFrame: CGRect?
    }

    private var panel: StatusPillPanel?
    private let barState = UnifiedBarState()
    /// The bar's width while it is as narrow as the notch.
    var widthAtNotch: CGFloat? { barState.isNotchWide ? barState.notchWidth : nil }
    private var cancellables: Set<AnyCancellable> = []
    private var observers: [(center: NotificationCenter, token: NSObjectProtocol)] = []
    private var hideDebounceTask: Task<Void, Never>?
    private var presentTask: Task<Void, Never>?
    private var panelShrinkTask: Task<Void, Never>?
    private var panelShrinkAllowedAt: Date?
    private var syntheticBackoffTask: Task<Void, Never>?
    private var hoverDwellTask: Task<Void, Never>?
    private var hoverPollTask: Task<Void, Never>?
    private var collapseHoldTask: Task<Void, Never>?
    private var isPointerOverBar = false
    private var wasActiveExpanded = false
    private var isPopoverOpen = false
    private weak var popoverWindow: NSWindow?
    /// Lets the snapshot tests place the bar on a made-up display, and show it as if hovered.
    var snapshotScreenOverride: (screen: TopBarScreen, notchWidth: CGFloat)?
    var snapshotForcesPointerOver = false
    private var visibilityToken: UInt64 = 0
    private var isTemporarilyDodged: Bool = false
    private var isSyntheticBackedOff: Bool = false
    private var pinnedScreenFrame: NSRect?
    private var pointer: PointerSession?
    private var mouseUpMonitor: Any?
    private var layout: BarLayout?
    private var measuredConfirmCard: (pending: PendingConfirmation, reply: String?, canSay: Bool, edited: String?, height: CGFloat)?
    private var measuredUpdateCard: (card: UpdateCard, height: CGFloat)?
    private var measuredToDos: (content: ToDoCard.Content, height: CGFloat)?
    private var measuredTip: (tip: Tip, width: CGFloat, height: CGFloat)?
    private var lastAnnouncedRestFrame: CGRect?
    private var previousApp: NSRunningApplication?
    private var commandHistory: [String] = []
    private var historyIndex: Int?
    private var draftBeforeHistory: String = ""
    private var placeholderIndex: Int = 0
    private var lastKnownAlwaysShow: Bool = RestingTypeBarSettings.isEnabled()

    /// Fixed, transcription-free set of 1-word action labels permitted in the floating status bar during `.acting`.
    public nonisolated static let allowedActingLabels: Set<String> = [
        "Opening", "Closing", "Clicking", "Typing", "Scrolling", "Searching", "Reading", "Waiting", "Working", "Noted", "Loaded",
        PausePolicy.pausedStatusLabel
    ]

    /// The bar never writes it: the wave stands in its place, and VoiceOver reads it.
    public nonisolated static let listeningLabel = "Listening"
    /// The wave shows from the moment Benson listens. In every other line it waits for the first word.
    nonisolated static func showsWave(title: String, hasWords: Bool) -> Bool { hasWords || title == listeningLabel }
    /// Benson is stuck, and its effort is higher than the user's setting until the task is over.
    nonisolated static let thinkingHarderLabel = "Thinking harder"

    /// The whole bar while Benson waits for an answer: a deep amber that white words stay easy to read on.
    nonisolated static let askingFill = Color(red: 0x8A / 255, green: 0x55 / 255, blue: 0)
    /// The whole bar when something went wrong.
    nonisolated static let errorFill = Color(red: 0x7D / 255, green: 0x1B / 255, blue: 0x20 / 255)

    /// A question comes before an old error.
    nonisolated static func barFill(isAsking: Bool, isError: Bool) -> Color {
        isAsking ? askingFill : isError ? errorFill : .black
    }
    nonisolated static func effortLabel(_ level: SimpleEffortLevel) -> String { "Effort: \(level.displayName)" }
    nonisolated static func isEffortLabel(_ text: String) -> Bool { SimpleEffortLevel.allCases.contains { effortLabel($0) == text } }

    /// Resolves the floating status title to a strict fixed-word vocabulary so spoken user transcripts
    /// or arbitrary target strings never flash inside the bar.
    public nonisolated static func resolvedStatusTitle(
        phase: JarvisPhase,
        liveStatusText: String,
        isScreenRecording: Bool,
        recordingCountdown: Int?,
        isGuideActive: Bool,
        guideProgressLabel: String,
        liveStatusTarget: String = "",
        errorLabel: String? = nil,
        isHoldingForVoice: Bool = false,
        isMicrophoneStarting: Bool = false
    ) -> String {
        if let cd = recordingCountdown, cd > 0 {
            return "Recording in \(cd)…"
        }
        if isScreenRecording && phase == .sleeping {
            return "Recording"
        }
        // A recent failure owns the bar until it is dismissed or something new starts.
        if let errorLabel, phase == .error || phase == .sleeping {
            let clean = errorLabel.trimmingCharacters(in: .whitespacesAndNewlines)
            return clean.isEmpty ? "Error" : String(clean.prefix(24))
        }
        // The user is speaking mid-task: Benson waits for them, calmly.
        if isHoldingForVoice && (phase == .thinking || phase == .acting) {
            return listeningLabel
        }
        // The user has just changed it, and the task goes on.
        if phase == .thinking || phase == .acting, isEffortLabel(liveStatusText) { return liveStatusText }
        switch phase {
        case .listening:
            return isMicrophoneStarting ? "Starting" : listeningLabel
        case .thinking:
            return liveStatusText == thinkingHarderLabel ? thinkingHarderLabel : "Thinking"
        case .acting:
            let live = liveStatusText.trimmingCharacters(in: .whitespacesAndNewlines)
            guard allowedActingLabels.contains(live) else { return "Working" }
            // Verb plus a known app or site ("Opening YouTube"). The target only ever comes from
            // Benson's own table of apps and sites, never from the transcript or the screen.
            // "Loaded morning setup" carries the name the user gave that skill.
            if live == "Opening" || live == "Loaded", let target = sanitizedPillTarget(liveStatusTarget) {
                return "\(live) \(target)"
            }
            return live
        case .confirming:
            return "Waiting for you"
        case .error:
            return "Error"
        case .sleeping:
            if isGuideActive {
                return "Guide \(guideProgressLabel)"
            }
            return "Working"
        }
    }

    /// Accepts only short, plain names for the bar ("YouTube", "Google Chrome", "poki.com").
    public nonisolated static func sanitizedPillTarget(_ raw: String) -> String? {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard (2...24).contains(trimmed.count),
              trimmed.allSatisfy({ $0.isLetter || $0.isNumber || $0 == " " || $0 == "." || $0 == "-" }) else {
            return nil
        }
        return trimmed
    }

    /// The known app or site a command names, resolved through the same fixed table the instant
    /// "open X" commands use. Returns nil for anything that is not in that table.
    public nonisolated static func knownTarget(inCommand command: String) -> String? {
        let edgeTrim = CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn: ".!?,;:"))
        var low = command.lowercased().trimmingCharacters(in: edgeTrim)
        guard !low.isEmpty, !WakeAndSTTManager.looksLikeThirdPersonOrHypothetical(low) else { return nil }
        for polite in ["please ", "can you ", "could you ", "would you "] where low.hasPrefix(polite) {
            low = String(low.dropFirst(polite.count))
            break
        }
        func label(_ target: SpeculativeTarget?) -> String? {
            switch target {
            case .app(let name): return sanitizedPillTarget(name)
            case .url(_, let name), .window(_, let name, _): return sanitizedPillTarget(name)
            case .none: return nil
            }
        }
        if let lead = label(WakeAndSTTManager.extractSpeculativeTarget(from: low)) {
            return lead
        }
        for prefix in VoiceLexicon.active.lexicon.endpoint.instantNavigationPrefixes where low.hasPrefix(prefix) {
            var rest = String(low.dropFirst(prefix.count)).trimmingCharacters(in: edgeTrim)
            for article in ["the ", "my "] where rest.hasPrefix(article) {
                rest = String(rest.dropFirst(article.count))
            }
            if rest.split(separator: " ").count <= 2, let direct = label(WakeAndSTTManager.resolveSiteOrAppTarget(for: rest)) {
                return direct
            }
        }
        return nil
    }

    /// True when the compact undo chip should own the bar instead of the full working row.
    /// An active error, user pause, confirmation, recording or guide always takes priority.
    public nonisolated static func showsUndoChipOnly(
        phase: JarvisPhase,
        canUndoLastTask: Bool,
        hasPendingConfirmation: Bool,
        isScreenRecording: Bool,
        recordingCountdown: Int?,
        isGuideActive: Bool,
        errorPillLabel: String?,
        pausedByUserTakeover: Bool
    ) -> Bool {
        canUndoLastTask
            && phase == .sleeping
            && !hasPendingConfirmation
            && !isScreenRecording
            && (recordingCountdown ?? 0) == 0
            && !isGuideActive
            && errorPillLabel == nil
            && !pausedByUserTakeover
    }

    /// True when any higher-priority bar content (active phase, error, user pause, confirm, undo,
    /// recording or guide) should take the bar instead of the ready/open-mic state.
    public nonisolated static func hasBlockingPillContent(
        phase: JarvisPhase,
        hasPendingConfirmation: Bool,
        isScreenRecording: Bool,
        recordingCountdown: Int?,
        canUndoLastTask: Bool,
        errorPillLabel: String?,
        pausedByUserTakeover: Bool,
        isGuideActive: Bool
    ) -> Bool {
        phase == .listening
            || phase == .thinking
            || phase == .acting
            || phase == .confirming
            || phase == .error
            || hasPendingConfirmation
            || isScreenRecording
            || (recordingCountdown ?? 0) > 0
            || canUndoLastTask
            || errorPillLabel != nil
            || pausedByUserTakeover
            || isGuideActive
    }

    /// True when open-mic follow-up listening is active and no higher-priority content owns the bar.
    public nonisolated static func showsOpenMicIndicator(
        phase: JarvisPhase,
        isSessionAwake: Bool,
        isListeningEnabled: Bool,
        isPausedForLock: Bool,
        hasOtherPillContent: Bool
    ) -> Bool {
        phase == .sleeping && isSessionAwake && isListeningEnabled && !isPausedForLock && !hasOtherPillContent
    }

    /// Pure display-mode resolver for the unified top bar.
    public nonisolated static func resolvedUnifiedBarMode(
        isTyping: Bool,
        isSteeringTyping: Bool,
        alwaysShowCommandBar: Bool,
        phase: JarvisPhase,
        isSessionAwake: Bool,
        isListeningEnabled: Bool,
        isPausedForLock: Bool,
        hasPendingConfirmation: Bool,
        isScreenRecording: Bool,
        recordingCountdown: Int?,
        canUndoLastTask: Bool,
        errorPillLabel: String?,
        pausedByUserTakeover: Bool,
        isGuideActive: Bool,
        isMuted: Bool = false,
        note: String? = nil,
        isBeingShown: Bool = false,
        isNoting: Bool = false,
        isListAskedFor: Bool = false
    ) -> UnifiedBarDisplayMode {
        if isTyping {
            return .typing(isSteering: isSteeringTyping)
        }
        if isBeingShown || isNoting, !hasPendingConfirmation { return isBeingShown ? .showing : .noting }
        if showsUndoChipOnly(
            phase: phase,
            canUndoLastTask: canUndoLastTask,
            hasPendingConfirmation: hasPendingConfirmation,
            isScreenRecording: isScreenRecording,
            recordingCountdown: recordingCountdown,
            isGuideActive: isGuideActive,
            errorPillLabel: errorPillLabel,
            pausedByUserTakeover: pausedByUserTakeover
        ) {
            return .undoChip
        }
        if hasBlockingPillContent(
            phase: phase,
            hasPendingConfirmation: hasPendingConfirmation,
            isScreenRecording: isScreenRecording,
            recordingCountdown: recordingCountdown,
            canUndoLastTask: canUndoLastTask,
            errorPillLabel: errorPillLabel,
            pausedByUserTakeover: pausedByUserTakeover,
            isGuideActive: isGuideActive
        ) {
            return .working
        }
        let openMic = showsOpenMicIndicator(
            phase: phase,
            isSessionAwake: isSessionAwake,
            isListeningEnabled: isListeningEnabled,
            isPausedForLock: isPausedForLock,
            hasOtherPillContent: isMuted
        )
        if openMic {
            return .ready(isOpenMic: true)
        }
        if note != nil || isMuted { return .ready(isOpenMic: false) }
        // Off is off: the bar goes too, unless the user asks for the list under it.
        return isListAskedFor || alwaysShowCommandBar && isListeningEnabled ? .ready(isOpenMic: false) : .hidden
    }

    /// Left edge of the panel for a placement on a given screen.
    public nonisolated static func panelOriginX(
        placement: StatusPillPlacement,
        screenFrame: NSRect,
        panelWidth: CGFloat,
        margin: CGFloat = 8
    ) -> CGFloat {
        switch placement {
        case .topLeft:
            return screenFrame.minX + margin
        case .topCenter:
            return screenFrame.midX - panelWidth / 2.0
        case .topRight:
            return screenFrame.maxX - panelWidth - margin
        }
    }

    /// Width of the full bar at rest: the compact bar width, or wider for a notch over 220 pt.
    public nonisolated static func restingBarWidth(notchWidth: CGFloat) -> CGFloat {
        max(compactBarWidth, notchWidth + 44)
    }

    /// Width of the full bar in a state, for keeping it on screen.
    nonisolated static func fullBarWidth(mode: UnifiedBarDisplayMode, notchWidth: CGFloat, isPaused: Bool, isNotchWide: Bool = false) -> CGFloat {
        let resting = restingBarWidth(notchWidth: notchWidth)
        switch mode {
        case .typing: return NotchBarLayout.barWidth
        case .working where isPaused: return pausedRowWidth
        case .showing: return max(showingRowWidth, resting)
        case .working, .noting, .ready, .hidden, .undoChip: return isNotchWide ? notchWidth : resting
        }
    }

    /// Whether what the bar shows has room at the notch's width. An error, a pause and a guide have more to say or
    /// more buttons.
    nonisolated static func fitsNotch(mode: UnifiedBarDisplayMode, isPaused: Bool, hasError: Bool, isGuiding: Bool) -> Bool {
        switch mode {
        case .noting, .ready, .hidden, .undoChip: return true
        case .working: return !isPaused && !hasError && !isGuiding
        case .typing, .showing: return false
        }
    }

    /// The dot, "Watching, 12 steps" and two buttons.
    nonisolated static let showingRowWidth: CGFloat = 320

    /// The screen the user is working on: the one under the mouse, else the main one.
    public nonisolated static func screenFrameInUse(mouseLocation: NSPoint, screenFrames: [NSRect]) -> NSRect? {
        screenFrames.first(where: { $0.contains(mouseLocation) }) ?? screenFrames.first
    }

    private override init() {
        super.init()
    }

    /// True while inline typing / steering mode is active inside the unified bar.
    public var isCommandBarVisible: Bool {
        barState.isTyping && (panel?.isVisible ?? false)
    }

    /// The keyboard writes to Benson: in its bar, or in a window of its own.
    var isTypedIn: Bool { isCommandBarVisible || NSApplication.shared.keyWindow != nil }

    public func start(appState: AppState) {
        cancellables.removeAll()
        for entry in observers { entry.center.removeObserver(entry.token) }
        observers.removeAll()

        lastKnownAlwaysShow = RestingTypeBarSettings.isEnabled()
        barState.alwaysShowCommandBar = lastKnownAlwaysShow

        appState.$phase
            .combineLatest(
                appState.$pendingConfirmation.combineLatest(appState.$answeredQuestion), appState.$canUndoLastTask, appState.$backgroundPiPThumbnail
            )
            .combineLatest(appState.$isScreenRecording, appState.$screenRecordingCountdown, appState.$cardTalk.removeDuplicates())
            .combineLatest(GuideModeController.shared.$activeSteps)
            .receive(on: RunLoop.main)
            .sink { [weak self] _, _ in
                self?.sync(appState: appState)
            }
            .store(in: &cancellables)

        appState.$isSessionAwake
            .combineLatest(appState.$errorPillLabel, appState.$topBarPositions, appState.$isWakeListeningEnabled)
            .combineLatest(appState.$isListeningPausedForLock, appState.$pausedByUserTakeover, appState.$replyText.map { $0 != nil }.removeDuplicates())
            .receive(on: RunLoop.main)
            .sink { [weak self] _, _, _, _ in
                self?.sync(appState: appState)
            }
            .store(in: &cancellables)

        appState.$isMuted
            .combineLatest(appState.$barNote, appState.$activeWatcherSummary, appState.$updateCard)
            .receive(on: RunLoop.main)
            .sink { [weak self] _, _, _, _ in
                self?.sync(appState: appState)
            }
            .store(in: &cancellables)

        MessageDraft.shared.$words
            .removeDuplicates()
            .dropFirst()
            .receive(on: RunLoop.main)
            .sink { [weak self] words in self?.draftChanged(isOpen: words != nil) }
            .store(in: &cancellables)

        appState.$showing
            .removeDuplicates()
            .combineLatest(appState.$notes.removeDuplicates())
            .receive(on: RunLoop.main)
            .sink { [weak self] _, _ in
                self?.sync(appState: appState)
            }
            .store(in: &cancellables)

        BarDrop.shared.$items
            .combineLatest(BarDrop.shared.$isOver, BarDrop.shared.$inUse)
            .dropFirst()
            .receive(on: RunLoop.main)
            .sink { [weak self] _, _, _ in self?.sync(appState: appState) }
            .store(in: &cancellables)

        // The list changes first and tells afterwards, so this waits for the next turn.
        ToDoList.shared.objectWillChange
            .receive(on: RunLoop.main)
            .sink { [weak self] _ in self?.sync(appState: appState) }
            .store(in: &cancellables)

        appState.$idea
            .removeDuplicates()
            .dropFirst()
            .receive(on: RunLoop.main)
            .sink { [weak self] _ in self?.sync(appState: appState) }
            .store(in: &cancellables)

        // At once when the setup was done before, else at its end.
        if !isRenderingSnapshot {
            appState.$hasCompletedOnboarding
                .removeDuplicates()
                .filter { $0 }
                .receive(on: RunLoop.main)
                .sink { [weak self] _ in self?.greet() }
                .store(in: &cancellables)
        }

        appState.$notchBarHotkey
            .combineLatest(appState.$failedHotkeys)
            .receive(on: RunLoop.main)
            .sink { [weak self] _, _ in
                self?.refreshHotkeyLabels(appState: appState)
            }
            .store(in: &cancellables)

        // C17a: Live Stealth on Screen Share sharingType toggle (typing always stays .none).
        appState.$stealthOnScreenShare
            .receive(on: RunLoop.main)
            .sink { [weak self] stealth in
                guard let self else { return }
                let hideFromCapture = stealth || self.barState.isTyping
                self.panel?.sharingType = hideFromCapture ? .none : .readOnly
            }
            .store(in: &cancellables)

        observe(NotificationCenter.default, UserDefaults.didChangeNotification) { controller in
            let enabled = RestingTypeBarSettings.isEnabled()
            guard enabled != controller.lastKnownAlwaysShow else { return }
            controller.lastKnownAlwaysShow = enabled
            controller.barState.alwaysShowCommandBar = enabled
            controller.sync(appState: appState)
        }

        observe(NSWorkspace.shared.notificationCenter, NSWorkspace.activeSpaceDidChangeNotification) { controller in
            if !controller.barState.isTyping && !controller.hasPillContent(appState: appState) {
                controller.pinnedScreenFrame = nil
            }
            controller.sync(appState: appState)
            if let panel = controller.panel, controller.isActiveState(appState: appState), !controller.isTemporarilyDodged, !controller.isSyntheticBackedOff {
                panel.comeForward()
            }
        }

        observe(NSWorkspace.shared.notificationCenter, NSWorkspace.didActivateApplicationNotification) { controller in
            // While idle on the ready bar, follow the user smoothly when they switch displays.
            if !controller.barState.isTyping && !controller.hasPillContent(appState: appState) {
                controller.pinnedScreenFrame = nil
                controller.sync(appState: appState)
            }
        }

        observe(NotificationCenter.default, NSApplication.didChangeScreenParametersNotification) { controller in
            controller.pinnedScreenFrame = nil
            controller.sync(appState: appState)
        }

        // The menu bar panel drops from Benson's icon on the right of the menu bar. While it is
        // open the bar stays out of its way.
        observe(NotificationCenter.default, NSPopover.willShowNotification) { controller in
            controller.isPopoverOpen = true
            controller.sync(appState: appState)
        }
        let shown = NotificationCenter.default.addObserver(forName: NSPopover.didShowNotification, object: nil, queue: .main) { [weak self] note in
            // Delivered on the main queue.
            nonisolated(unsafe) let object = note.object
            MainActor.assumeIsolated {
                guard let self else { return }
                self.isPopoverOpen = true
                self.popoverWindow = (object as? NSPopover)?.contentViewController?.view.window
                self.sync(appState: appState)
            }
        }
        observers.append((center: NotificationCenter.default, token: shown))
        observe(NotificationCenter.default, NSPopover.didCloseNotification) { controller in
            controller.isPopoverOpen = false
            controller.popoverWindow = nil
            controller.sync(appState: appState)
        }

        refreshHotkeyLabels(appState: appState)
        ensurePanelCreated(appState: appState)
        sync(appState: appState)
    }

    private func observe(
        _ center: NotificationCenter,
        _ name: Notification.Name,
        _ handler: @escaping @MainActor @Sendable (StatusPillController) -> Void
    ) {
        let token = center.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
            Task { @MainActor in
                guard let self else { return }
                handler(self)
            }
        }
        observers.append((center: center, token: token))
    }

    private func refreshHotkeyLabels(appState: AppState) {
        let name = appState.commandShortcut.name
        let hint = name.map { RestingTypeBarLayout.keycapHint(forHotkeyName: $0) } ?? "Type"
        if barState.hotkeySpokenName != name { barState.hotkeySpokenName = name }
        if barState.hotkeyHint != hint { barState.hotkeyHint = hint }
    }

    /// Synchronously show/update the unified bar on the current MainActor turn.
    public func syncNow(appState: AppState = .shared) {
        guard isDisplayEnabled else { return }
        sync(appState: appState)
    }

    /// False in tests that run the voice loop: the bar never appears on the screen of whoever runs them.
    var isDisplayEnabled = true

    // MARK: - Inline Command & Steering Bar API

    public func recordCommandHistory(_ raw: String) {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        AppState.shared.notePillTargetCandidate(fromCommand: trimmed)
        if commandHistory.last != trimmed {
            commandHistory.append(trimmed)
            if commandHistory.count > Self.maxHistoryCount {
                commandHistory.removeFirst(commandHistory.count - Self.maxHistoryCount)
            }
        }
    }

    public func navigateHistoryUp() {
        guard !commandHistory.isEmpty else { return }
        if let idx = historyIndex {
            let nextIdx = max(0, idx - 1)
            historyIndex = nextIdx
            barState.inputText = commandHistory[nextIdx]
        } else {
            draftBeforeHistory = barState.inputText
            let lastIdx = commandHistory.count - 1
            historyIndex = lastIdx
            barState.inputText = commandHistory[lastIdx]
        }
    }

    public func navigateHistoryDown() {
        guard let idx = historyIndex else { return }
        if idx + 1 < commandHistory.count {
            let nextIdx = idx + 1
            historyIndex = nextIdx
            barState.inputText = commandHistory[nextIdx]
        } else {
            historyIndex = nil
            barState.inputText = draftBeforeHistory
        }
    }

    /// The shortcut: press to talk, again to stop, twice quickly to type (`TalkShortcut`).
    public func talkShortcutPressed() {
        let state = AppState.shared
        let now = ProcessInfo.processInfo.systemUptime
        var situation = TalkShortcut.Situation()
        situation.isTyping = isCommandBarVisible
        situation.isBeingShown = ShowingDesk.shared.isOn
        situation.canListen = AudioInputDevices.defaultInputDeviceID() != nil
            && ![.denied, .restricted].contains(AVCaptureDevice.authorizationStatus(for: .audio))
        situation.isAsking = state.phase == .confirming || state.pendingConfirmation != nil
        situation.isSpeaking = DarianTTSPlayer.shared.isSpeaking
        situation.secondsSinceLastPress = now - lastShortcutPress
        WakeAndSTTManager.shared.fillShortcutSituation(&situation)
        let act = TalkShortcut.act(situation)
        // A third press starts over: it is not the second half of another double press.
        lastShortcutPress = act == .openTyping || act == .closeTyping ? -.infinity : now
        switch act {
        case .listen: triggerVoice { WakeAndSTTManager.shared.listenFromShortcut() }
        case .finish: WakeAndSTTManager.shared.finishCaptureFromShortcut()
        case .stopListening: WakeAndSTTManager.shared.stopListeningFromShortcut()
        case .openTyping:
            // The first of two presses had started to listen.
            WakeAndSTTManager.shared.cancelPendingCaptureForExternalCommand()
            if state.phase == .listening { state.phase = .sleeping }
            showCommandBar()
        case .closeTyping: hideCommandBar(restoreFocus: true)
        case .nothing: break
        }
    }

    public func toggleCommandBar() {
        if isCommandBarVisible {
            hideCommandBar(restoreFocus: true)
        } else {
            showCommandBar()
        }
    }

    public func showCommandBar(preferredPreviousApp: NSRunningApplication? = nil) {
        let appState = AppState.shared
        // The keyboard can only be in one of the two.
        MessageDraft.shared.words = nil
        // Remember whatever app the user was working in BEFORE taking keyboard focus to type.
        if let preferredPreviousApp {
            previousApp = preferredPreviousApp
        } else if let front = NSWorkspace.shared.frontmostApplication,
                  front.bundleIdentifier != Bundle.main.bundleIdentifier {
            previousApp = front
        }

        // Pin to the display under the pointer when entering typing mode.
        pinnedScreenFrame = Self.screenFrameInUse(
            mouseLocation: NSEvent.mouseLocation,
            screenFrames: NSScreen.screens.map(\.frame)
        )
        syntheticBackoffTask?.cancel()
        syntheticBackoffTask = nil
        isSyntheticBackedOff = false
        cancelPointerSession()

        barState.isSteeringMode = JarvisOrchestrator.shared.hasRunningTask
        barState.placeholder = ThingsToTry.placeholder(
            forIndex: placeholderIndex, name: WakePhraseChoice.assistantName(wakeWord: AppState.shared.wakeWord))
        placeholderIndex += 1
        barState.inputText = ""
        historyIndex = nil
        draftBeforeHistory = ""
        barState.isTyping = true
        barState.isWritingToDo = false
        barState.focusTrigger += 1

        sync(appState: appState)
        guard let panel, !isRenderingSnapshot else { return }
        panel.allowsKeyFocus = true
        panel.level = NotchCommandBarController.panelWindowLevel
        panel.sharingType = .none
        // `ignoresMouseEvents` is never set on this window, so clicks on its transparent parts
        // pass through to whatever is underneath.
        NSApp.activate(ignoringOtherApps: true)
        panel.comeForward(withKeyboard: true)
        JarvisOrchestrator.shared.prewarmActiveProvider(forSpeech: false)
    }

    private var lastShortcutPress = -Double.infinity
    private var wasDraftOpen = false

    /// Set by the snapshot tests: typing opens without taking keyboard focus.
    var isRenderingSnapshot = false

    public func hideCommandBar(restoreFocus: Bool = false) {
        let appState = AppState.shared
        let wasTyping = barState.isTyping
        barState.isTyping = false
        barState.inputText = ""
        historyIndex = nil
        draftBeforeHistory = ""

        if let panel {
            panel.allowsKeyFocus = false
            panel.level = NSWindow.Level(rawValue: NSWindow.Level.statusBar.rawValue + 1)
            panel.sharingType = appState.stealthOnScreenShare ? .none : .readOnly
        }
        if restoreFocus {
            self.restoreFocus(to: previousApp)
        }

        // The window shrinks once the bar's spring has finished collapsing (see `applyPanelFrame`).
        guard wasTyping else { return }
        sync(appState: appState)
    }

    public func windowDidResignKey(_ notification: Notification) {
        stopWritingToDo(restoreFocus: false)
        guard barState.isTyping else { return }
        hideCommandBar(restoreFocus: false)
    }

    // MARK: - The to-do list under the bar

    /// Whether it shows now. A question, dropped files and news take its place.
    private func showsToDos(_ appState: AppState) -> Bool {
        ToDoList.shared.isShown && appState.questionOnScreen == nil && BarDrop.shared.shown.isEmpty && (appState.updateCard == nil || barState.isTyping)
    }

    private func toDoHeight(width: CGFloat) -> CGFloat {
        let list = ToDoList.shared
        let content = ToDoCard.Content(tasks: list.tasks, isFolded: list.isFolded, isWriting: barState.isWritingToDo, width: width)
        if let measured = measuredToDos, measured.content == content { return measured.height }
        let height = ToDoCard.height(content)
        measuredToDos = (content, height)
        return height
    }

    /// What it is to say now. A question, an answer, news and dropped files come first, and a task that waits for its user is no time to read.
    private func tip(_ appState: AppState) -> Tip? {
        appState.questionOnScreen == nil && appState.replyCardText == nil && appState.updateCard == nil && BarDrop.shared.shown.isEmpty && !appState.pausedByUserTakeover && !barState.isTyping
            ? appState.idea : nil
    }

    /// How far it goes on from what is above it.
    private func tipHeight(_ tip: Tip, width: CGFloat) -> CGFloat {
        if let measured = measuredTip, measured.tip == tip, measured.width == width { return measured.height }
        let height = TipLine.gap + TipLine.height(tip.text, button: tip.button, width: width)
        measuredTip = (tip, width, height)
        return height
    }

    fileprivate func toDoAction(_ action: ToDoCard.Action) {
        if isCurrentEventSynthetic() { return triggerSyntheticClickBackoff() }
        let list = ToDoList.shared
        switch action {
        case .toggle(let id): list.toggle(id)
        case .delete(let id): list.remove(id)
        case .fold(let isFolded):
            stopWritingToDo(restoreFocus: true)
            list.fold(isFolded)
        case .startWriting: writeToDo()
        case .add(let words):
            // Return on an empty line ends the writing. After a line the next one can follow.
            let isAdded = !words.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && list.add(words).isFound
            if !isAdded || list.open >= ToDoList.most { stopWritingToDo(restoreFocus: true) }
        case .stopWriting: stopWritingToDo(restoreFocus: true)
        }
    }

    /// The user clicked into the message on its card, writes there, or leaves it as it was.
    fileprivate func messageEdit(_ edit: MessageEdit) {
        let draft = MessageDraft.shared
        switch edit {
        case .begin:
            // Benson's own clicks never change a message on its card.
            if isCurrentEventSynthetic() { return triggerSyntheticClickBackoff() }
            guard !draft.isOpen, let card = AppState.shared.pendingConfirmation, card.isMessage else { return }
            if barState.isTyping { hideCommandBar(restoreFocus: false) }
            if let front = NSWorkspace.shared.frontmostApplication, front.bundleIdentifier != Bundle.main.bundleIdentifier { previousApp = front }
            draft.words = card.commandPreview
            guard let panel, !isRenderingSnapshot else { return }
            panel.allowsKeyFocus = true
            NSApp.activate(ignoringOtherApps: true)
            panel.comeForward(withKeyboard: true)
        case .change(let words):
            if draft.isOpen { draft.words = words }
        case .leave:
            draft.words = nil
        }
    }

    /// The draft was opened, changed or closed, by whatever closed it: the card gets its new size, and after the end the app
    /// with the message has the keyboard again.
    private func draftChanged(isOpen: Bool) {
        sync(appState: .shared)
        defer { wasDraftOpen = isOpen }
        guard wasDraftOpen, !isOpen, !barState.isTyping, !barState.isWritingToDo else { return }
        let hadKeyboard = panel?.isKeyWindow == true
        panel?.allowsKeyFocus = false
        if hadKeyboard { restoreFocus(to: previousApp) }
    }

    private func writeToDo() {
        guard !barState.isWritingToDo else { return }
        if !barState.isTyping, let front = NSWorkspace.shared.frontmostApplication, front.bundleIdentifier != Bundle.main.bundleIdentifier {
            previousApp = front
        }
        barState.isWritingToDo = true
        sync(appState: .shared)
        guard let panel, !barState.isTyping, !isRenderingSnapshot else { return }
        panel.allowsKeyFocus = true
        NSApp.activate(ignoringOtherApps: true)
        panel.comeForward(withKeyboard: true)
    }

    private func stopWritingToDo(restoreFocus: Bool) {
        guard barState.isWritingToDo else { return }
        barState.isWritingToDo = false
        sync(appState: .shared)
        guard !barState.isTyping else { return }
        panel?.allowsKeyFocus = false
        if restoreFocus { self.restoreFocus(to: previousApp) }
    }

    private func restoreFocus(to app: NSRunningApplication?) {
        guard let app, !app.isTerminated else { return }
        NSApp.yieldActivation(to: app)
        _ = app.activate(options: [])
    }

    fileprivate func submitTypedCommand(_ raw: String) {
        let cmd = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        let prev = previousApp
        let wasSteering = JarvisOrchestrator.shared.hasRunningTask
        hideCommandBar(restoreFocus: false)
        guard !cmd.isEmpty else {
            restoreFocus(to: prev)
            return
        }

        OwnWords.shared.typed(cmd)
        recordCommandHistory(cmd)
        restoreFocus(to: prev)
        if wasSteering {
            JarvisOrchestrator.shared.injectSteeringNote(cmd)
        } else {
            StageTimingRecorder.shared.beginTurn(
                source: "typed",
                wordCount: cmd.split(whereSeparator: { $0.isWhitespace }).count
            )
            StageTimingRecorder.shared.mark(.dispatch)
            Task { @MainActor in
                try? await Task.sleep(nanoseconds: 90_000_000)
                JarvisOrchestrator.shared.handleUserCommand(cmd)
            }
        }
    }

    fileprivate func switchTypingToVoice() {
        let prev = previousApp
        hideCommandBar(restoreFocus: false)
        restoreFocus(to: prev)
        triggerVoiceFromBar()
    }

    fileprivate func handleReadyBarTap() {
        if isCurrentEventSynthetic() {
            triggerSyntheticClickBackoff()
            return
        }
        showCommandBar()
    }

    fileprivate func handleVoiceIndicatorTap(isOpenMic: Bool) {
        if isCurrentEventSynthetic() {
            triggerSyntheticClickBackoff()
            return
        }
        if isOpenMic {
            WakeAndSTTManager.shared.endOpenSessionNow()
        } else {
            triggerVoiceFromBar()
        }
    }

    private func triggerVoiceFromBar() {
        if AppState.shared.isMuted { return OnOff.unmute() }
        triggerVoice { WakeAndSTTManager.shared.triggerManualListen() }
    }

    /// Listens at once. `staysOn`: until it is turned off, not only for as long as Settings says.
    func listen(staysOn: Bool) {
        guard AudioInputDevices.isThereOne else { return showCommandBar() }
        triggerVoice {
            WakeAndSTTManager.shared.listenFromShortcut()
            AppState.shared.staysOn = staysOn
        }
    }

    /// Turns listening on if it was off, then runs `listen`. Without permission it opens Settings instead.
    private func triggerVoice(_ listen: () -> Void) {
        let state = AppState.shared
        // A key or a click that starts it opens the microphone again.
        state.isMuted = false
        if !state.isWakeListeningEnabled {
            let status = AVCaptureDevice.authorizationStatus(for: .audio)
            if status == .authorized {
                state.isListeningPausedForLock = false
                state.isWakeListeningEnabled = true
                WakeAndSTTManager.shared.retryMicrophone()
            } else {
                PopoverMetricsState.shared.onRequestOpenSettingsPopover?()
                return
            }
        }
        listen()
    }

    private func isCurrentEventSynthetic() -> Bool {
        guard let cg = NSApp.currentEvent?.cgEvent else { return false }
        return cg.getIntegerValueField(.eventSourceUserData) == Self.syntheticEventTag
    }

    private func triggerSyntheticClickBackoff() {
        syntheticBackoffTask?.cancel()
        isSyntheticBackedOff = true
        panel?.orderOut(nil)
        syntheticBackoffTask = Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: 2_500_000_000)
            guard !Task.isCancelled, let self else { return }
            self.syntheticBackoffTask = nil
            self.isSyntheticBackedOff = false
            self.sync(appState: AppState.shared)
        }
    }

    // MARK: - Geometry, Hit-Testing & Auto-Dodge

    /// Global macOS top-left rect of the visible bar region (nil when hidden).
    public var visibleCGFrame: CGRect? {
        guard let panel, panel.isVisible, let layout, let primaryH = NSScreen.screens.first?.frame.height else { return nil }
        let appState = AppState.shared
        let rect: CGRect
        if appState.questionOnScreen != nil || appState.updateCard != nil || appState.backgroundPiPThumbnail != nil || barState.isTyping {
            rect = panel.frame
        } else {
            // Just the bar and what lies on it, so clicks beside it never trigger needless dodges.
            let shown = (BarDrop.shared.shown.isEmpty ? layout.barRect : layout.barRect.union(layout.cardRect ?? layout.barRect)).union(layout.listRect ?? layout.barRect)
            rect = shown.insetBy(dx: -8, dy: -7)
        }
        return Self.cgRect(fromAppKit: rect, primaryHeight: primaryH)
    }

    /// True if a global macOS top-left point intersects the currently visible bar panel.
    public func overlapsGlobalPoint(_ pt: CGPoint, padding: CGFloat = 16) -> Bool {
        guard let rect = visibleCGFrame else { return false }
        return rect.insetBy(dx: -padding, dy: -padding).contains(pt)
    }

    private static func cgRect(fromAppKit rect: CGRect, primaryHeight: CGFloat) -> CGRect {
        CGRect(x: rect.minX, y: primaryHeight - rect.maxY, width: rect.width, height: rect.height)
    }

    var isPointerOnCard: Bool { panel?.isVisible == true && layout?.cardRect?.contains(NSEvent.mouseLocation) == true }

    private func computeConfirmationCardCGFrame() -> CGRect? {
        guard let card = layout?.cardRect, let primaryH = NSScreen.screens.first?.frame.height else { return nil }
        return Self.cgRect(fromAppKit: card, primaryHeight: primaryH)
    }

    private func syncConfirmationCardAccessibility(appState: AppState) {
        if appState.pendingConfirmation != nil {
            AccessibilityEngine.setConfirmationCardVisible(true, cgFrame: computeConfirmationCardCGFrame())
        } else {
            AccessibilityEngine.setConfirmationCardVisible(false)
        }
    }

    /// True if a global macOS top-left point lands on (or within `padding` of) an active confirmation card.
    public func overlapsActiveConfirmation(_ pt: CGPoint, padding: CGFloat = 12) -> Bool {
        guard AppState.shared.pendingConfirmation != nil else { return false }
        if panel != nil, let rect = computeConfirmationCardCGFrame() {
            return rect.insetBy(dx: -padding, dy: -padding).contains(pt)
        }
        return AccessibilityEngine.isPointInsideActiveConfirmationCard(pt, padding: padding)
    }

    /// Briefly yields the floating bar panel during a hit-test / click / drag targeting the area
    /// around the bar so it NEVER blocks clicks or trips SafetyGate.
    public func withTemporaryDodge<T>(for point: CGPoint, _ body: @MainActor () async -> T) async -> T {
        guard AppState.shared.pendingConfirmation == nil,
              !barState.isTyping,
              overlapsGlobalPoint(point, padding: 36),
              let panel, panel.isVisible else {
            return await body()
        }
        isTemporarilyDodged = true
        // Ordered out, the panel cannot take the click. (`ignoresMouseEvents` stays unset so the
        // transparent parts of the window keep passing clicks through.)
        panel.orderOut(nil)
        CATransaction.flush()
        try? await Task.sleep(nanoseconds: 25_000_000)
        defer {
            self.isTemporarilyDodged = false
            if !self.isSyntheticBackedOff && self.isActiveState(appState: AppState.shared) {
                panel.comeForward()
            }
        }
        return await body()
    }

    /// Where the bar sits, for anything that follows it (the reply card).
    public struct Anchor: Equatable, Sendable {
        /// The display, in AppKit screen coordinates.
        public let screenFrame: CGRect
        /// The full bar at rest and the to-do list at it, in AppKit screen coordinates.
        public let barFrame: CGRect
        /// The bar is in the lower half of its display, so cards open above it.
        public let opensAbove: Bool
    }

    /// The bar's place on the display it is on, or would appear on. Nil without displays.
    public func currentAnchor(appState: AppState = .shared) -> Anchor? {
        if let layout, panel?.isVisible == true {
            return Anchor(screenFrame: layout.screen.frame, barFrame: layout.listRect.map(layout.restFrame.union) ?? layout.restFrame, opensAbove: layout.opensAbove)
        }
        guard let placement = resolvePlacement(appState: appState, adoptPinned: false) else { return nil }
        let rest = placement.restFrame
        return Anchor(
            screenFrame: placement.screen.frame,
            barFrame: rest,
            opensAbove: TopBarGeometry.cardsOpenAbove(barFrame: rest, on: placement.screen)
        )
    }

    /// Puts the bar back at top center on every display.
    public func moveToTopCenter() {
        cancelPointerSession()
        AppState.shared.resetTopBarPosition()
    }

    public func hide() {
        visibilityToken &+= 1
        hideDebounceTask?.cancel()
        hideDebounceTask = nil
        presentTask?.cancel()
        presentTask = nil
        cancelPanelShrink()
        syntheticBackoffTask?.cancel()
        syntheticBackoffTask = nil
        cancelPointerSession()
        endPointerHover()
        collapseHoldTask?.cancel()
        collapseHoldTask = nil
        // Hidden is finished: what it was showing must not bring the full bar back for a moment.
        wasActiveExpanded = false
        isTemporarilyDodged = false
        isSyntheticBackedOff = false
        barState.isTyping = false
        barState.isPresented = false
        barState.isVisible = false
        if let panel {
            panel.allowsKeyFocus = false
            panel.orderOut(nil)
        }
        AccessibilityEngine.setConfirmationCardVisible(false)
    }

    /// Everything that shows active/blocking bar content (working, error, user pause, confirm, undo, recording, or guide).
    private func hasPillContent(appState: AppState) -> Bool {
        Self.hasBlockingPillContent(
            phase: appState.phase,
            hasPendingConfirmation: appState.pendingConfirmation != nil,
            isScreenRecording: appState.isScreenRecording,
            recordingCountdown: appState.screenRecordingCountdown,
            canUndoLastTask: appState.canUndoLastTask,
            errorPillLabel: appState.errorPillLabel,
            pausedByUserTakeover: appState.pausedByUserTakeover,
            isGuideActive: GuideModeController.shared.isActive
        )
    }

    private func currentDisplayMode(appState: AppState) -> UnifiedBarDisplayMode {
        Self.resolvedUnifiedBarMode(
            isTyping: barState.isTyping,
            isSteeringTyping: barState.isSteeringMode,
            alwaysShowCommandBar: barState.alwaysShowCommandBar,
            phase: appState.phase,
            isSessionAwake: appState.isSessionAwake,
            isListeningEnabled: appState.isWakeListeningEnabled,
            isPausedForLock: appState.isListeningPausedForLock,
            hasPendingConfirmation: appState.pendingConfirmation != nil,
            isScreenRecording: appState.isScreenRecording,
            recordingCountdown: appState.screenRecordingCountdown,
            canUndoLastTask: appState.canUndoLastTask,
            errorPillLabel: appState.errorPillLabel,
            pausedByUserTakeover: appState.pausedByUserTakeover,
            isGuideActive: GuideModeController.shared.isActive,
            isMuted: appState.isMuted,
            note: appState.barNote ?? appState.activeWatcherSummary ?? appState.updateCard?.title ?? BarDrop.shared.items.first?.name,
            isBeingShown: appState.showing != nil,
            isNoting: appState.notes != nil || appState.live != nil,
            isListAskedFor: ToDoList.shared.keepsBar
        )
    }

    private func isActiveState(appState: AppState) -> Bool {
        currentDisplayMode(appState: appState) != .hidden
    }

    private func basePanelWidth(for appState: AppState) -> CGFloat {
        if barState.isTyping {
            return Self.typingPanelWidth
        }
        if appState.questionOnScreen != nil || appState.updateCard != nil {
            return Self.confirmPanelWidth
        }
        return Self.compactPanelWidth
    }

    /// The confirmation card, what was dropped on the bar, the card about an update or the background tab preview, when one shows next to the bar.
    private func cardInfo(for appState: AppState) -> (width: CGFloat, extent: CGFloat)? {
        if let pending = appState.questionOnScreen {
            return (ConfirmCard.width, confirmCardHeight(for: pending) + Self.barFarPadding)
        }
        if !BarDrop.shared.shown.isEmpty {
            let tray = DropTray.size(BarDrop.shared.shown)
            return (tray.width, tray.height + Self.barFarPadding)
        }
        if let update = appState.updateCard, !barState.isTyping {
            return (UpdateCardView.width, updateCardHeight(for: update) + Self.barFarPadding)
        }
        if appState.backgroundPiPThumbnail != nil && !barState.isTyping {
            return (Self.backgroundTabCardWidth, Self.backgroundTabCardExtent)
        }
        return nil
    }

    private func updateCardHeight(for card: UpdateCard) -> CGFloat {
        if let measured = measuredUpdateCard, measured.card == card { return measured.height }
        let height = UpdateCardView.height(card)
        measuredUpdateCard = (card, height)
        return height
    }

    /// Measured once per question and answer.
    private func confirmCardHeight(for pending: PendingConfirmation) -> CGFloat {
        let reply = AppState.shared.cardTalk.words, canSay = AppState.shared.hearsAnswers, edited = pending.isMessage ? MessageDraft.shared.words : nil
        if let measured = measuredConfirmCard, measured.pending == pending, measured.reply == reply, measured.canSay == canSay, measured.edited == edited {
            return measured.height
        }
        let height = ConfirmCard.height(
            copy: ConfirmCopy(pending),
            canSay: canSay,
            canAlwaysAllow: pending.canAlwaysAllow,
            sendsTo: pending.sendsTo,
            reply: reply,
            edited: edited
        )
        measuredConfirmCard = (pending, reply, canSay, edited, height)
        return height
    }

    // MARK: - Placement

    private struct Placement {
        let nsScreen: NSScreen?
        let screen: TopBarScreen
        let notchWidth: CGFloat
        let notchHeight: CGFloat
        let topBleed: CGFloat
        let spot: TopBarSpot
        /// The full bar at rest where the user placed it (or where it is being dragged).
        let restFrame: CGRect
        var hasNotch: Bool { notchHeight > 0 && notchWidth > 0 }
    }

    /// Picks the display (pinned while busy, else the one in use, else the main one) and the
    /// bar's resting frame on it.
    private func resolvePlacement(appState: AppState, adoptPinned: Bool) -> Placement? {
        if let override = snapshotScreenOverride {
            let ts = override.screen
            let notchH = ts.safeAreaTop
            let size = CGSize(width: Self.restingBarWidth(notchWidth: override.notchWidth), height: Self.floatingCompactRowHeight)
            let spot = appState.topBarPositions.spot(forDisplay: ts.key)
            let rest = (pointer?.isMoving == true ? pointer?.barFrame : nil)
                ?? TopBarGeometry.barFrame(for: spot, barSize: size, on: ts)
            return Placement(nsScreen: nil, screen: ts, notchWidth: override.notchWidth, notchHeight: notchH,
                             topBleed: NotchBarLayout.topBleed, spot: spot, restFrame: rest)
        }
        let screens = NSScreen.screens
        let frames = screens.map(\.frame)
        var pinned = pinnedScreenFrame
        if let moving = pointer, moving.isMoving, let frame = moving.screenFrame {
            pinned = frame
        }
        guard let index = TopBarGeometry.screenIndex(pinnedFrame: pinned, mouseLocation: NSEvent.mouseLocation, frames: frames) else {
            return nil
        }
        let screen = screens[index]
        if adoptPinned { pinnedScreenFrame = screen.frame }
        let ts = TopBarDisplay.screen(screen)
        let notchH = screen.safeAreaInsets.top
        let notchW = RestingTypeBarLayout.notchWidth(
            screenWidth: screen.frame.width,
            notchTop: notchH,
            leftAreaWidth: screen.auxiliaryTopLeftArea?.width,
            rightAreaWidth: screen.auxiliaryTopRightArea?.width
        )
        let size = CGSize(width: Self.restingBarWidth(notchWidth: notchW), height: Self.floatingCompactRowHeight)
        let spot = appState.topBarPositions.spot(forDisplay: ts.key)
        let rest: CGRect
        if let moving = pointer, moving.isMoving, let frame = moving.barFrame {
            rest = frame
        } else {
            rest = TopBarGeometry.barFrame(for: spot, barSize: size, on: ts)
        }
        return Placement(
            nsScreen: screen,
            screen: ts,
            notchWidth: notchW,
            notchHeight: notchH,
            topBleed: NotchBarLayout.resolvedTopBleed(screenFrame: screen.frame, otherScreenFrames: frames),
            spot: spot,
            restFrame: rest
        )
    }

    // MARK: - Pointer: click, drag, hover

    /// Mouse down or drag on the bar (a SwiftUI drag gesture with no minimum distance).
    fileprivate func pointerChanged() {
        guard !barState.isTyping else { return }
        let mouse = NSEvent.mouseLocation
        guard var session = pointer, !session.isReleased else {
            guard let layout else { return }
            pointer = PointerSession(
                startMouse: mouse,
                startBarFrame: layout.restFrame,
                isSynthetic: isCurrentEventSynthetic()
            )
            installMouseUpMonitor()
            return
        }
        // Benson's own synthetic drags never move the bar.
        guard !session.isSynthetic else { return }
        let dx = mouse.x - session.startMouse.x
        let dy = mouse.y - session.startMouse.y
        if !session.isMoving {
            guard hypot(dx, dy) >= TopBarGeometry.dragThreshold else { return }
            session.isMoving = true
            endPointerHover()
        }
        let proposed = session.startBarFrame.offsetBy(dx: dx, dy: dy)
        if let override = snapshotScreenOverride {
            session.barFrame = TopBarGeometry.draggedBarFrame(proposed: proposed, on: override.screen)
            session.screenFrame = override.screen.frame
        } else {
            let screens = NSScreen.screens
            guard let index = TopBarGeometry.screenIndex(for: CGPoint(x: proposed.midX, y: proposed.midY), in: screens.map(\.frame)) else { return }
            let screen = screens[index]
            let notchW = RestingTypeBarLayout.notchWidth(
                screenWidth: screen.frame.width,
                notchTop: screen.safeAreaInsets.top,
                leftAreaWidth: screen.auxiliaryTopLeftArea?.width,
                rightAreaWidth: screen.auxiliaryTopRightArea?.width
            )
            // The bar is a little wider on a display with a wide notch.
            let width = Self.restingBarWidth(notchWidth: notchW)
            let sized = CGRect(x: proposed.midX - width / 2, y: proposed.maxY - proposed.height, width: width, height: proposed.height)
            session.barFrame = TopBarGeometry.draggedBarFrame(proposed: sized, on: TopBarDisplay.screen(screen))
            session.screenFrame = screen.frame
            pinnedScreenFrame = screen.frame
        }
        pointer = session
        sync(appState: AppState.shared)
    }

    /// Mouse up on the bar. A press that never moved is a click; a drag is never a click.
    fileprivate func pointerEnded(onClick: () -> Void) {
        finishPointerSession()
        guard let session = pointer else { return }
        pointer = nil
        if session.isSynthetic {
            triggerSyntheticClickBackoff()
            return
        }
        if !session.isMoving {
            onClick()
        }
    }

    /// Mouse up, seen before SwiftUI hands it to the gesture (and even if the view under the
    /// pointer was replaced mid-drag). Commits a drag; leaves a click to `pointerEnded`.
    private func finishPointerSession() {
        removeMouseUpMonitor()
        guard var session = pointer, !session.isReleased else { return }
        session.isReleased = true
        pointer = session
        guard session.isMoving, let frame = session.barFrame else { return }
        let screen: TopBarScreen?
        if let override = snapshotScreenOverride {
            screen = override.screen
        } else {
            screen = NSScreen.screens.first(where: { $0.frame == session.screenFrame }).map(TopBarDisplay.screen)
        }
        // A drag is never a click, and the gesture's own end may never arrive, so it ends here.
        pointer = nil
        if let screen {
            let spot = TopBarGeometry.spot(forBarFrame: frame, on: screen)
            var positions = AppState.shared.topBarPositions
            positions.setSpot(spot, forDisplay: screen.key)
            if snapshotScreenOverride == nil { pinnedScreenFrame = screen.frame }
            if positions != AppState.shared.topBarPositions {
                AppState.shared.topBarPositions = positions
            }
        }
        // The pointer is still on the bar: it stays open until the pointer leaves.
        beginPointerHover()
    }

    private func cancelPointerSession() {
        removeMouseUpMonitor()
        guard pointer != nil else { return }
        pointer = nil
    }

    private func installMouseUpMonitor() {
        removeMouseUpMonitor()
        mouseUpMonitor = NSEvent.addLocalMonitorForEvents(matching: [.leftMouseUp]) { [weak self] event in
            MainActor.assumeIsolated {
                self?.finishPointerSession()
            }
            return event
        }
    }

    private func removeMouseUpMonitor() {
        if let monitor = mouseUpMonitor {
            NSEvent.removeMonitor(monitor)
            mouseUpMonitor = nil
        }
    }

    fileprivate func isBar(at point: NSPoint) -> Bool { layout?.hoverZone.contains(point) ?? false }

    /// The pointer entered the bar. The small bar opens after a short rest, so sweeping across the
    /// top of the screen does not set it off.
    fileprivate func pointerEnteredBar() {
        guard !isPointerOverBar, hoverDwellTask == nil else { return }
        let dwell = (layout?.form ?? .full) == .full ? 0 : Self.hoverDwellNanos
        hoverDwellTask = Task { @MainActor [weak self] in
            if dwell > 0 { try? await Task.sleep(nanoseconds: dwell) }
            guard !Task.isCancelled, let self else { return }
            self.hoverDwellTask = nil
            guard let zone = self.layout?.hoverZone, zone.contains(NSEvent.mouseLocation) else { return }
            self.beginPointerHover()
        }
    }

    private func beginPointerHover() {
        isPointerOverBar = true
        collapseHoldTask?.cancel()
        collapseHoldTask = nil
        sync(appState: AppState.shared)
        // The bar can move away from under the pointer as it opens (out of the notch), so the
        // pointer leaving is checked against the whole area the bar covers, not by SwiftUI.
        hoverPollTask?.cancel()
        hoverPollTask = Task { @MainActor [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 100_000_000)
                guard !Task.isCancelled, let self else { return }
                if self.pointer?.isMoving == true { continue }
                let inside = self.layout?.hoverZone.contains(NSEvent.mouseLocation) ?? false
                guard !inside else { continue }
                self.hoverPollTask = nil
                self.isPointerOverBar = false
                self.startCollapseHold()
                self.sync(appState: AppState.shared)
                return
            }
        }
    }

    private func endPointerHover() {
        hoverDwellTask?.cancel()
        hoverDwellTask = nil
        hoverPollTask?.cancel()
        hoverPollTask = nil
        isPointerOverBar = false
    }

    /// Keeps the full bar open a moment after the pointer leaves or Benson finishes.
    private func startCollapseHold() {
        collapseHoldTask?.cancel()
        collapseHoldTask = Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: Self.collapseDelayNanos)
            guard !Task.isCancelled, let self else { return }
            self.collapseHoldTask = nil
            self.sync(appState: AppState.shared)
        }
    }

    /// The bar shows itself for a moment, when Benson starts and at the end of its setup: at rest it sits in the notch, where
    /// nobody would see that it is there.
    func greet(for seconds: Double = 5) {
        collapseHoldTask?.cancel()
        collapseHoldTask = Task { @MainActor [weak self] in
            // A bar that is only just appearing is not held open, so it comes out of the notch after that.
            for _ in 0..<60 where self?.barState.isPresented == false { try? await Task.sleep(for: .milliseconds(50)) }
            try? await Task.sleep(for: .milliseconds(300))
            guard !Task.isCancelled else { return }
            self?.sync(appState: AppState.shared)
            try? await Task.sleep(for: .seconds(seconds))
            guard !Task.isCancelled, let self else { return }
            self.collapseHoldTask = nil
            self.sync(appState: AppState.shared)
        }
    }

    // MARK: - Window frame

    /// Sets the window frame. When the bar shrinks in place, the window keeps its size until the
    /// bar's spring has settled, so the shrinking bar is never cut off.
    private func applyPanelFrame(_ desired: NSRect, to panel: NSPanel, anchoredAtTop: Bool) {
        let current = panel.frame
        guard current != desired else {
            cancelPanelShrink()
            return
        }
        let sameAnchor = abs(current.midX - desired.midX) < 1
            && (anchoredAtTop ? abs(current.maxY - desired.maxY) < 1 : abs(current.minY - desired.minY) < 1)
        let containsDesired = current.insetBy(dx: -0.5, dy: -0.5).contains(desired)
        let reduceMotion = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        if panel.isVisible, sameAnchor, !reduceMotion, !(pointer?.isMoving ?? false) {
            let grown = current.union(desired)
            if containsDesired || grown != desired {
                if grown != current { panel.setFrame(grown, display: true) }
                let now = Date()
                if let allowed = panelShrinkAllowedAt, now >= allowed {
                    panelShrinkAllowedAt = nil
                    panel.setFrame(desired, display: true)
                    return
                }
                if panelShrinkAllowedAt == nil {
                    panelShrinkAllowedAt = now.addingTimeInterval(Self.panelShrinkDelay)
                    panelShrinkTask?.cancel()
                    panelShrinkTask = Task { @MainActor [weak self] in
                        try? await Task.sleep(nanoseconds: UInt64(Self.panelShrinkDelay * 1_000_000_000) + 10_000_000)
                        guard !Task.isCancelled, let self else { return }
                        self.panelShrinkTask = nil
                        self.sync(appState: AppState.shared)
                    }
                }
                return
            }
        }
        cancelPanelShrink()
        panel.setFrame(desired, display: true)
    }

    private func cancelPanelShrink() {
        panelShrinkTask?.cancel()
        panelShrinkTask = nil
        panelShrinkAllowedAt = nil
    }

    // MARK: - Sync

    private func sync(appState: AppState) {
        let shouldShow = isActiveState(appState: appState) && !isSyntheticBackedOff
        guard shouldShow else {
            pinnedScreenFrame = nil
            AccessibilityEngine.setConfirmationCardVisible(false)
            presentTask?.cancel()
            presentTask = nil
            guard let panel, panel.isVisible else {
                hideDebounceTask?.cancel()
                hideDebounceTask = nil
                if barState.isPresented { barState.isPresented = false }
                if barState.isVisible { barState.isVisible = false }
                return
            }
            guard hideDebounceTask == nil else { return }
            visibilityToken &+= 1
            let token = visibilityToken
            hideDebounceTask = Task { @MainActor [weak self] in
                try? await Task.sleep(nanoseconds: 220_000_000)
                guard !Task.isCancelled, let self, self.visibilityToken == token else { return }
                guard !self.isActiveState(appState: appState) || self.isSyntheticBackedOff else {
                    self.hideDebounceTask = nil
                    return
                }
                let reduceMotion = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
                self.barState.isPresented = false
                if !reduceMotion {
                    try? await Task.sleep(nanoseconds: 160_000_000)
                    guard !Task.isCancelled, self.visibilityToken == token else { return }
                    guard !self.isActiveState(appState: appState) || self.isSyntheticBackedOff else {
                        self.hideDebounceTask = nil
                        return
                    }
                }
                self.hideDebounceTask = nil
                self.barState.isVisible = false
                self.cancelPanelShrink()
                self.panel?.allowsKeyFocus = false
                self.panel?.orderOut(nil)
                AccessibilityEngine.setConfirmationCardVisible(false)
            }
            return
        }

        visibilityToken &+= 1
        let token = visibilityToken
        hideDebounceTask?.cancel()
        hideDebounceTask = nil
        presentTask?.cancel()
        presentTask = nil

        guard var placement = resolvePlacement(appState: appState, adoptPinned: true) else {
            syncConfirmationCardAccessibility(appState: appState)
            return
        }

        let mode = currentDisplayMode(appState: appState)
        let isDragging = pointer?.isMoving == true
        // Benson finishing (or a reply closing) keeps the full bar open a moment before it shrinks.
        var formInputsBase = TopBarFormPolicy.Inputs(
            mode: mode,
            isDragging: isDragging,
            isReplyShowing: appState.replyText != nil,
            spot: placement.spot,
            hasNotch: placement.hasNotch
        )
        let hasToDos = showsToDos(appState), isListOpen = hasToDos && !ToDoList.shared.isFolded
        formInputsBase.hasNote = isListOpen || appState.isMuted || appState.barNote != nil || appState.activeWatcherSummary != nil || appState.updateCard != nil
            || !BarDrop.shared.shown.isEmpty || BarDrop.shared.isOver
        let activeExpanded = TopBarFormPolicy.needsFullBar(formInputsBase)
        if wasActiveExpanded && !activeExpanded && !isPointerOverBar && collapseHoldTask == nil {
            startCollapseHold()
        }
        wasActiveExpanded = activeExpanded
        var formInputs = formInputsBase
        formInputs.isPointerHolding = isPointerOverBar || snapshotForcesPointerOver
        formInputs.isHeldOpen = collapseHoldTask != nil
        formInputs.isMenuBarPanelOpen = isPopoverOpen
        if !barState.isVisible || !barState.isPresented {
            // Appearing: no hold, no hover from an earlier showing.
            formInputs.isHeldOpen = false
        }
        let form = TopBarFormPolicy.form(formInputs)

        let screen = placement.screen
        let area = TopBarGeometry.bounds(on: screen)
        let isPaused = appState.pausedByUserTakeover
        let isResting = appState.phase == .sleeping && appState.pendingConfirmation == nil
        // On a screen with a notch it is as wide as the notch wherever it was moved to.
        let isNotchWide = placement.hasNotch && !isListOpen && Self.fitsNotch(
            mode: mode, isPaused: isPaused,
            hasError: appState.errorPillLabel != nil && (isResting || appState.phase == .error),
            isGuiding: GuideModeController.shared.isActive && isResting
        )
        let fullWidth = Self.fullBarWidth(mode: mode, notchWidth: placement.notchWidth, isPaused: isPaused, isNotchWide: isNotchWide)
        let rowHeight = barState.isTyping ? Self.typingRowHeight : Self.floatingCompactRowHeight
        let card = cardInfo(for: appState)
        // Part of the full bar: in its small forms the list is away too.
        let ownListHeight = hasToDos && form == .full ? toDoHeight(width: fullWidth) : 0
        let tip = form == .full && card == nil ? self.tip(appState) : nil
        // The line with a tip ends what the bar begins: whatever comes next is after it.
        let listHeight = ownListHeight + (tip.map { tipHeight($0, width: fullWidth) } ?? 0)
        if !hasToDos, barState.isWritingToDo { Task { @MainActor [weak self] in self?.stopWritingToDo(restoreFocus: true) } }

        // Tucked into the notch at rest, the bar's window hangs from the very top of the screen,
        // and the full bar drops out of the notch to its usual place below the menu bar.
        var notchLayout = placement.hasNotch && placement.spot == .topCenter && !isDragging
        var opensAbove = notchLayout ? false : TopBarGeometry.cardsOpenAbove(barFrame: placement.restFrame, on: screen)

        // Keep clear of the menu bar panel.
        if isPopoverOpen, let popover = popoverWindow?.frame, form != .notch {
            let size = TopBarFormPolicy.size(
                for: form,
                fullSize: CGSize(width: fullWidth, height: rowHeight),
                notchWidth: placement.notchWidth,
                notchHeight: placement.notchHeight,
                topBleed: placement.topBleed
            )
            let rest = placement.restFrame
            var content = CGRect(
                x: rest.midX - size.width / 2,
                y: opensAbove ? rest.minY : rest.maxY - size.height,
                width: size.width,
                height: size.height + listHeight
            )
            if !opensAbove { content.origin.y -= listHeight }
            if let card {
                content = content.union(CGRect(
                    x: rest.midX - card.width / 2,
                    y: opensAbove ? rest.maxY + listHeight : rest.minY - listHeight - card.extent,
                    width: card.width,
                    height: card.extent
                ))
            }
            if let dx = TopBarGeometry.sidewaysClearance(for: content, avoiding: popover, within: area) {
                if dx != 0 {
                    placement = Placement(
                        nsScreen: placement.nsScreen, screen: screen, notchWidth: placement.notchWidth,
                        notchHeight: placement.notchHeight, topBleed: placement.topBleed, spot: placement.spot,
                        restFrame: placement.restFrame.offsetBy(dx: dx, dy: 0)
                    )
                    notchLayout = false
                    opensAbove = TopBarGeometry.cardsOpenAbove(barFrame: placement.restFrame, on: screen)
                }
            } else {
                // No room beside the panel: step aside until it closes.
                panel?.orderOut(nil)
                return
            }
        }

        let rest = placement.restFrame
        let leftRoom = rest.midX - area.minX
        let rightRoom = area.maxX - rest.midX
        let shellSize = TopBarFormPolicy.size(
            for: form,
            fullSize: CGSize(width: fullWidth, height: rowHeight),
            notchWidth: placement.notchWidth,
            notchHeight: placement.notchHeight,
            topBleed: placement.topBleed
        )
        let barOffset = form == .notch ? 0 : TopBarGeometry.centeringOffset(width: shellSize.width, leftRoom: leftRoom, rightRoom: rightRoom)
        let cardOffset = card.map { TopBarGeometry.centeringOffset(width: $0.width, leftRoom: leftRoom, rightRoom: rightRoom) } ?? 0

        // Panel: centered on the bar, hanging from the top of the screen (notch), from just above
        // the bar (upper half) or from just below it (lower half).
        let panelHalfWidth: CGFloat
        switch form {
        case .notch:
            panelHalfWidth = placement.notchWidth / 2 + 4
        case .compact:
            panelHalfWidth = shellSize.width / 2 + 12
        case .full:
            panelHalfWidth = max(
                basePanelWidth(for: appState) / 2,
                abs(barOffset) + shellSize.width / 2 + 12,
                card.map { abs(cardOffset) + $0.width / 2 + 12 } ?? 0
            )
        }
        // An even width keeps the window centered on the same whole point in every form.
        let panelWidth = ceil(panelHalfWidth) * 2
        let edgeInset: CGFloat
        let panelHeight: CGFloat
        let originY: CGFloat
        let barRect: CGRect
        let cardRect: CGRect?
        let barMidX = rest.midX + barOffset
        if notchLayout {
            let panelTop = screen.frame.maxY + placement.topBleed
            let barTopInset = panelTop - rest.maxY
            if form == .notch {
                edgeInset = 0
                panelHeight = shellSize.height + 4
            } else {
                edgeInset = barTopInset
                panelHeight = barTopInset + shellSize.height + listHeight + Self.barFarPadding + (card.map { 6 + $0.extent } ?? 0)
            }
            originY = panelTop - panelHeight
            barRect = CGRect(x: barMidX - shellSize.width / 2, y: panelTop - edgeInset - shellSize.height,
                             width: shellSize.width, height: shellSize.height)
        } else if opensAbove {
            edgeInset = Self.barEdgePadding
            panelHeight = edgeInset + shellSize.height + listHeight + Self.barFarPadding + (card.map { 6 + $0.extent } ?? 0)
            originY = rest.minY - edgeInset
            barRect = CGRect(x: barMidX - shellSize.width / 2, y: rest.minY, width: shellSize.width, height: shellSize.height)
        } else {
            edgeInset = Self.barEdgePadding
            panelHeight = edgeInset + shellSize.height + listHeight + Self.barFarPadding + (card.map { 6 + $0.extent } ?? 0)
            originY = rest.maxY + edgeInset - panelHeight
            barRect = CGRect(x: barMidX - shellSize.width / 2, y: rest.maxY - shellSize.height, width: shellSize.width, height: shellSize.height)
        }
        let listRect: CGRect? = listHeight == 0 ? nil
            : CGRect(x: barRect.minX, y: opensAbove && !notchLayout ? barRect.maxY : barRect.minY - listHeight, width: barRect.width, height: listHeight)
        if let card {
            let cardMidX = rest.midX + cardOffset
            let cardW = min(card.width + 8, panelWidth)
            if opensAbove && !notchLayout {
                cardRect = CGRect(x: cardMidX - cardW / 2, y: barRect.maxY + listHeight + 6, width: cardW, height: max(80, card.extent - Self.barFarPadding))
            } else {
                let top = barRect.minY - listHeight - 6
                cardRect = CGRect(x: cardMidX - cardW / 2, y: top - max(80, card.extent - Self.barFarPadding), width: cardW, height: max(80, card.extent - Self.barFarPadding))
            }
        } else {
            cardRect = nil
        }

        let frame = NSRect(x: (rest.midX - panelWidth / 2).rounded(), y: originY, width: panelWidth, height: panelHeight)

        // Where the pointer keeps the bar open: the bar and its cards, plus the notch it drops
        // out of, so the pointer resting on the notch does not shut the bar it just opened.
        var hoverZone = barRect
        if let cardRect { hoverZone = hoverZone.union(cardRect) }
        if let listRect { hoverZone = hoverZone.union(listRect) }
        if notchLayout {
            let notchSize = TopBarFormPolicy.size(for: .notch, fullSize: .zero, notchWidth: placement.notchWidth,
                                                  notchHeight: placement.notchHeight, topBleed: placement.topBleed)
            hoverZone = hoverZone.union(CGRect(x: rest.midX - notchSize.width / 2, y: screen.frame.maxY + placement.topBleed - notchSize.height,
                                               width: notchSize.width, height: notchSize.height))
        }
        hoverZone = hoverZone.insetBy(dx: -6, dy: -6)

        // Publish the layout to the view.
        let roundedLeft = leftRoom.rounded()
        let roundedRight = rightRoom.rounded()
        if barState.isNotchDocked { barState.isNotchDocked = false }
        if barState.notchHeight != placement.notchHeight { barState.notchHeight = placement.notchHeight }
        if barState.notchWidth != placement.notchWidth { barState.notchWidth = placement.notchWidth }
        if barState.topBleed != placement.topBleed { barState.topBleed = placement.topBleed }
        if barState.isNotchWide != isNotchWide { barState.isNotchWide = isNotchWide }
        if barState.form != form { barState.form = form }
        if barState.showsToDos != (ownListHeight > 0) { barState.showsToDos = ownListHeight > 0 }
        if barState.tip != tip { barState.tip = tip }
        if barState.barEdgeInset != edgeInset { barState.barEdgeInset = edgeInset }
        if barState.opensAbove != opensAbove { barState.opensAbove = opensAbove }
        if barState.leftRoom != roundedLeft { barState.leftRoom = roundedLeft }
        if barState.rightRoom != roundedRight { barState.rightRoom = roundedRight }
        let atTopCenter = appState.topBarPositions.isTopCenterEverywhere
        if barState.isAtTopCenter != atTopCenter { barState.isAtTopCenter = atTopCenter }

        layout = BarLayout(
            screen: screen,
            restFrame: rest,
            panelFrame: frame,
            barRect: barRect,
            cardRect: cardRect,
            listRect: listRect,
            opensAbove: opensAbove,
            form: form,
            hoverZone: hoverZone
        )

        let existing = ensurePanelCreated(appState: appState, initialFrame: frame)
        existing.sharingType = (appState.stealthOnScreenShare || barState.isTyping) ? .none : .readOnly
        if !barState.isVisible {
            barState.isVisible = true
        }
        if existing.isVisible {
            applyPanelFrame(frame, to: existing, anchoredAtTop: notchLayout || !opensAbove)
        } else {
            cancelPanelShrink()
            if existing.frame != frame { existing.setFrame(frame, display: true) }
        }

        let reduceMotion = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        if !existing.isVisible && !isTemporarilyDodged {
            if reduceMotion {
                barState.isPresented = true
                existing.comeForward()
            } else {
                var snap = Transaction(animation: nil)
                snap.disablesAnimations = true
                withTransaction(snap) {
                    barState.isPresented = false
                }
                existing.comeForward()
                presentTask = Task { @MainActor [weak self] in
                    try? await Task.sleep(nanoseconds: 16_000_000)
                    guard !Task.isCancelled, let self, self.visibilityToken == token, self.barState.isVisible else { return }
                    self.presentTask = nil
                    self.barState.isPresented = true
                }
            }
        } else if !barState.isPresented {
            barState.isPresented = true
        }
        syncConfirmationCardAccessibility(appState: appState)

        let taken = listRect.map(rest.union) ?? rest
        if lastAnnouncedRestFrame != taken {
            lastAnnouncedRestFrame = taken
            HUDOverlayController.shared.topBarDidMove()
            ImageWindow.shared.barDidMove()
            NoteWindow.shared.barDidMove()
        }
    }

    @discardableResult
    private func ensurePanelCreated(appState: AppState, initialFrame: NSRect? = nil) -> StatusPillPanel {
        if let existing = panel { return existing }
        let defaultHeight: CGFloat = 60
        let frame: NSRect
        if let initialFrame {
            frame = initialFrame
        } else if let screen = NSScreen.screens.first ?? NSScreen.main {
            let topInset = max(screen.safeAreaInsets.top, 26)
            frame = NSRect(
                x: screen.frame.midX - Self.compactPanelWidth / 2.0,
                y: screen.frame.maxY - topInset - defaultHeight - 2,
                width: Self.compactPanelWidth,
                height: defaultHeight
            )
        } else {
            frame = NSRect(x: 0, y: 0, width: Self.compactPanelWidth, height: defaultHeight)
        }

        let p = StatusPillPanel(
            contentRect: frame,
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        p.level = NSWindow.Level(rawValue: NSWindow.Level.statusBar.rawValue + 1)
        p.appearance = NSAppearance(named: .darkAqua)
        p.sharingType = appState.stealthOnScreenShare ? .none : .readOnly
        p.backgroundColor = .clear
        p.isOpaque = false
        // No window shadow, and no SwiftUI shadow either: nothing is drawn outside the bar's shape.
        p.hasShadow = false
        p.hidesOnDeactivate = false
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        p.isReleasedWhenClosed = false
        p.delegate = self
        p.onEscapePressed = { [weak self] in
            self?.hideCommandBar(restoreFocus: true)
        }

        let host = UnifiedBarHostingView(
            rootView: UnifiedTopBarView(
                appState: appState,
                barState: barState,
                guideController: GuideModeController.shared
            )
        )
        host.sizingOptions = []
        host.frame = NSRect(origin: .zero, size: frame.size)
        host.autoresizingMask = [.width, .height]
        host.wantsLayer = true
        host.layer?.backgroundColor = .clear
        p.contentView = host
        self.panel = p
        return p
    }

    /// The bar's window, for the snapshot tests.
    var snapshotWindow: NSWindow? { panel }
    /// The bar's current rect inside its window (top-left origin), for the snapshot tests.
    var snapshotBarRectInWindow: CGRect? {
        guard let layout, let panel else { return nil }
        let f = panel.frame
        return CGRect(x: layout.barRect.minX - f.minX, y: f.maxY - layout.barRect.maxY, width: layout.barRect.width, height: layout.barRect.height)
    }
    var snapshotForm: TopBarForm? { layout?.form }
    /// The bar as drawn and its cards, in screen coordinates, for the snapshot tests.
    var snapshotBarRect: CGRect? { layout?.barRect }
    var snapshotCardRect: CGRect? { layout?.cardRect }
    var snapshotListRect: CGRect? { layout?.listRect }
}

// MARK: - Inline Voice Wave (Isolated from AppState)

/// While Benson listens the bar shows a wave that follows the voice, not the words, and otherwise its own text.
private struct HearingLine: View {
    let usual: String
    let color: Color
    let weight: Font.Weight

    @ObservedObject private var caption = LiveCaptionState.shared

    var body: some View {
        if StatusPillController.showsWave(title: usual, hasWords: caption.hasText) {
            VoiceWave(isWide: true)
                .accessibilityHidden(false)
                .accessibilityElement(children: .ignore)
                .accessibilityLabel(caption.hasText ? "Hearing: \(caption.confirmedText) \(caption.uncertainText)" : usual)
        } else {
            Text(usual)
                .font(.system(size: 12.5, weight: weight))
                .foregroundStyle(color)
                .lineLimit(1)
                .minimumScaleFactor(0.85)
                .truncationMode(.tail)
        }
    }
}

// MARK: - Voice Button (Benson's Mark Inside the Ready / Open-Mic Bar)

/// Benson's mark as the button that starts or stops listening. Its rings follow the voice while the
/// microphone is open, and it dims while the microphone is off.
private struct UnifiedVoiceIndicatorButton: View {
    let isOpenMic: Bool
    let isListeningEnabled: Bool
    let isPausedForLock: Bool
    let isMuted: Bool
    let isBarVisible: Bool
    /// The words beside it say what it works on, so the sign alone has to say that it is muted.
    var isWorking = false
    var isSmiling = false
    let onTap: () -> Void

    @State private var isHovered: Bool = false
    @AppStorage(MascotSettings.defaultsKey) private var showsMascot: Bool = MascotSettings.defaultValue

    var body: some View {
        let micAvailable = isListeningEnabled && !isPausedForLock && !isMuted
        let look = BensonMark.restingLook(isOpenMic: isOpenMic, isListening: isListeningEnabled && !isPausedForLock, isMuted: isMuted, isSmiling: isSmiling)
        Button(action: onTap) {
            if isMuted, isWorking || !showsMascot {
                Image(systemName: "mic.slash.fill")
                    .font(.system(size: 13, weight: .semibold))
                    .foregroundStyle(Color.white.opacity(isHovered ? 1 : 0.85))
                    .frame(width: UnifiedTopBarView.markSize, height: UnifiedTopBarView.markSize)
                    .contentShape(Rectangle())
            } else {
                BensonMark(
                    size: UnifiedTopBarView.markSize,
                    palette: look.palette,
                    motion: isBarVisible ? look.motion : .still,
                    strength: isOpenMic || isHovered ? 1 : 0.92
                )
                .contentShape(Rectangle())
            }
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .help(
            isOpenMic
                ? "Listening for follow-ups. Click to sleep."
                : (isMuted ? "The microphone is muted. Click to turn it on."
                    : micAvailable ? "Click to speak to \(AssistantName.current)" : "Microphone listening is off. Click to enable.")
        )
        .accessibilityLabel(
            isOpenMic
                ? "Listening for follow-ups"
                : (isMuted ? "Microphone muted" : micAvailable ? "Start voice command" : "Microphone off")
        )
        .accessibilityHint(isOpenMic ? "Stops open-mic listening" : "Starts listening immediately")
    }
}

/// 1.5 pt bottom hairline progress bar that pauses cleanly at 0% CPU when hovered or hidden.
private struct DrainingHairlineBar: View {
    let startedAt: Date?
    let duration: Double
    let isPaused: Bool
    let color: Color

    @State private var frozenFraction: CGFloat? = nil

    private func fraction(at now: Date) -> CGFloat {
        guard let startedAt, duration > 0 else { return 0 }
        let elapsed = now.timeIntervalSince(startedAt)
        let rem = 1.0 - (elapsed / duration)
        return CGFloat(min(1.0, max(0.0, rem)))
    }

    var body: some View {
        TimelineView(.animation(minimumInterval: 1.0 / 30.0, paused: isPaused || startedAt == nil)) { context in
            let f = isPaused ? (frozenFraction ?? fraction(at: context.date)) : fraction(at: context.date)
            GeometryReader { geo in
                Rectangle()
                    .fill(color)
                    .frame(width: geo.size.width * f, height: 1.5)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
        .frame(height: 1.5)
        .allowsHitTesting(false)
        .onChange(of: isPaused) { _, paused in
            frozenFraction = paused ? fraction(at: Date()) : nil
        }
        .onChange(of: startedAt) { _, _ in
            if isPaused {
                frozenFraction = fraction(at: Date())
            }
        }
    }
}

// MARK: - Unified Top Morphing Bar View

private struct UnifiedTopBarView: View {
    @ObservedObject var appState: AppState
    @ObservedObject var barState: UnifiedBarState
    @ObservedObject var guideController: GuideModeController
    @ObservedObject private var drop = BarDrop.shared
    @ObservedObject private var toDos = ToDoList.shared
    @ObservedObject private var draft = MessageDraft.shared

    @FocusState private var isFieldFocused: Bool
    @State private var isHoveringReady: Bool = false
    @State private var isHoveringStop: Bool = false
    @State private var confirmArmedAt: Date? = nil
    @State private var confirmReady: Bool = false

    private var displayMode: UnifiedBarDisplayMode {
        StatusPillController.resolvedUnifiedBarMode(
            isTyping: barState.isTyping,
            isSteeringTyping: barState.isSteeringMode,
            alwaysShowCommandBar: barState.alwaysShowCommandBar,
            phase: appState.phase,
            isSessionAwake: appState.isSessionAwake,
            isListeningEnabled: appState.isWakeListeningEnabled,
            isPausedForLock: appState.isListeningPausedForLock,
            hasPendingConfirmation: appState.pendingConfirmation != nil,
            isScreenRecording: appState.isScreenRecording,
            recordingCountdown: appState.screenRecordingCountdown,
            canUndoLastTask: appState.canUndoLastTask,
            errorPillLabel: appState.errorPillLabel,
            pausedByUserTakeover: appState.pausedByUserTakeover,
            isGuideActive: guideController.isActive,
            isMuted: appState.isMuted,
            note: appState.barNote ?? appState.activeWatcherSummary ?? appState.updateCard?.title ?? BarDrop.shared.items.first?.name,
            isBeingShown: appState.showing != nil,
            isNoting: appState.notes != nil || appState.live != nil,
            isListAskedFor: toDos.keepsBar
        )
    }

    private var statusTitle: String {
        StatusPillController.resolvedStatusTitle(
            phase: appState.phase,
            liveStatusText: appState.liveStatusText,
            isScreenRecording: appState.isScreenRecording,
            recordingCountdown: appState.screenRecordingCountdown,
            isGuideActive: guideController.isActive,
            guideProgressLabel: guideController.stepProgressLabel,
            liveStatusTarget: appState.liveStatusTarget,
            errorLabel: appState.errorPillLabel,
            isHoldingForVoice: appState.isHoldingForVoice,
            isMicrophoneStarting: appState.isMicrophoneStarting
        )
    }

    private var isErrorState: Bool {
        appState.errorPillLabel != nil && (appState.phase == .error || appState.phase == .sleeping)
    }

    private var pillHoverText: String {
        if isErrorState {
            return appState.lastErrorSummary ?? "Something went wrong. Click for details."
        }
        if let heard = appState.recentHeardCommand() {
            return "Heard: \"\(heard)\""
        }
        if appState.phase == .thinking || appState.phase == .acting {
            return "Click to steer \(AssistantName.current). Drag to move the bar."
        }
        return "Drag to move the bar anywhere. Right-click to move it back."
    }

    private var barCornerRadius: CGFloat {
        switch barState.form {
        case .notch: return TopBarFormPolicy.notchCornerRadius
        case .compact: return TopBarFormPolicy.compactSize.height / 2
        case .full: return barState.isTyping ? NotchBarLayout.cornerRadius : 19
        }
    }

    /// The bar's outline in every form. Tucked into the notch its top corners are square, so it
    /// meets the top of the screen like the notch does; elsewhere it is a rounded pill. The radii
    /// animate, so the notch shape morphs into the pill.
    private var barShape: UnevenRoundedRectangle {
        // The to-do list goes on where the bar ends: together they have the round corners.
        let top: CGFloat = barState.form == .notch || (barState.showsToDos && barState.opensAbove) ? 0 : barCornerRadius
        let bottom: CGFloat = barState.showsToDos && !barState.opensAbove ? 0 : barCornerRadius
        return UnevenRoundedRectangle(
            topLeadingRadius: top,
            bottomLeadingRadius: bottom,
            bottomTrailingRadius: bottom,
            topTrailingRadius: top,
            style: .continuous
        )
    }

    private var shellSize: CGSize? {
        switch barState.form {
        case .full:
            return nil
        case .compact:
            return TopBarFormPolicy.compactSize
        case .notch:
            return TopBarFormPolicy.size(
                for: .notch,
                fullSize: .zero,
                notchWidth: barState.notchWidth,
                notchHeight: barState.notchHeight,
                topBleed: barState.topBleed
            )
        }
    }

    private var currentFullBarWidth: CGFloat {
        StatusPillController.fullBarWidth(
            mode: displayMode,
            notchWidth: barState.notchWidth,
            isPaused: appState.pausedByUserTakeover,
            isNotchWide: barState.isNotchWide
        )
    }

    private var barOffsetX: CGFloat {
        switch barState.form {
        case .notch: return 0
        case .compact: return barState.offset(forWidth: TopBarFormPolicy.compactSize.width)
        case .full: return barState.offset(forWidth: currentFullBarWidth)
        }
    }

    private var barAnimation: Animation? {
        NSWorkspace.shared.accessibilityDisplayShouldReduceMotion ? nil : .spring(response: 0.3, dampingFraction: 0.86)
    }

    private var borderStrokeColor: Color {
        if appState.steeringNotedFlash {
            return Color(red: 0.30, green: 0.86, blue: 0.54).opacity(0.85)
        }
        if case .ready(let isOpenMic) = displayMode {
            if isOpenMic {
                return Color(red: 0.36, green: 0.78, blue: 1.0).opacity(isHoveringReady ? 0.44 : 0.30)
            }
            return Color.white.opacity(isHoveringReady ? 0.18 : 0.11)
        }
        if isErrorState {
            return Color(red: 1.0, green: 0.38, blue: 0.38).opacity(0.45)
        }
        if appState.pausedByUserTakeover {
            return Color(red: 1.0, green: 0.72, blue: 0.30).opacity(0.45)
        }
        return Color.white.opacity(0.12)
    }

    /// Black at rest and at work. The whole bar turns amber while Benson waits for an answer and red when something went
    /// wrong. Around the notch it stays black, so the colour comes out below it.
    @ViewBuilder
    private var shellFill: some View {
        let fill = StatusPillController.barFill(
            isAsking: displayMode == .working && appState.pendingConfirmation != nil,
            isError: displayMode == .working && isErrorState
        )
        VStack(spacing: 0) {
            Color.black.frame(height: topSpacerHeight)
            if topSpacerHeight > 0 {
                LinearGradient(colors: [.black, fill], startPoint: .top, endPoint: .bottom).frame(height: 8)
            }
            fill
        }
        .accessibilityHidden(true)
    }

    private var topSpacerHeight: CGFloat {
        guard barState.isNotchDocked else { return 0 }
        return barState.notchHeight + barState.topBleed
    }

    fileprivate static let markSize: CGFloat = 30

    /// The mark keeps the same gap to the bar's end as above and below it.
    private var markInset: CGFloat { (targetRowHeight - Self.markSize) / 2 }

    private var targetRowHeight: CGFloat {
        if barState.isTyping { return 48 }
        return barState.isNotchDocked ? 36 : 38
    }

    private var readyBarWidth: CGFloat {
        max(StatusPillController.compactBarWidth, barState.notchWidth + 44)
    }

    private func isConfirmationCooldownElapsed() -> Bool {
        guard let armedAt = confirmArmedAt else { return false }
        let now = Date()
        if let gateStarted = SafetyGate.shared.confirmationStartedAt,
           now.timeIntervalSince(gateStarted) < 0.30 {
            return false
        }
        return now.timeIntervalSince(armedAt) >= 0.30
    }

    var body: some View {
        let reduceMotion = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        let above = barState.opensAbove
        ZStack(alignment: above ? .bottom : .top) {
            if barState.isTyping {
                // Clicks outside the expanded typing bar dismiss typing and restore focus.
                Color.clear
                    .contentShape(Rectangle())
                    .onTapGesture {
                        StatusPillController.shared.hideCommandBar(restoreFocus: true)
                    }
            }

            // In the lower half of the screen the cards open above the bar instead of below it.
            VStack(spacing: 6) {
                if above {
                    barCards
                }
                VStack(spacing: 0) {
                    if above {
                        tipLine
                        toDoList
                    }
                    unifiedBarShell
                    if !above {
                        toDoList
                        tipLine
                    }
                }
                    .offset(x: barOffsetX)
                    .padding(above ? .bottom : .top, barState.barEdgeInset)
                    .animation(barAnimation, value: displayMode)
                    .animation(barAnimation, value: barState.form)
                    .animation(barAnimation, value: barState.isNotchWide)
                    .animation(barAnimation, value: toDoContent)
                    .animation(barAnimation, value: barState.showsToDos)
                    .animation(barAnimation, value: barState.tip)
                if !above {
                    barCards
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: above ? .bottom : .top)
            .opacity(barState.isPresented ? 1.0 : 0.0)
            .scaleEffect(barState.isPresented ? 1.0 : 0.92, anchor: above ? .bottom : .top)
            .offset(y: barState.isPresented ? 0 : (above ? 10 : -10))
            .animation(
                reduceMotion
                    ? nil
                    : (barState.isPresented
                       ? .spring(response: 0.28, dampingFraction: 0.84)
                       : .easeOut(duration: 0.16)),
                value: barState.isPresented
            )
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        .task(id: barState.focusTrigger) {
            guard barState.isTyping else { return }
            try? await Task.sleep(nanoseconds: 30_000_000)
            guard !Task.isCancelled, barState.isTyping else { return }
            isFieldFocused = true
        }
        .onChange(of: barState.isTyping) { _, typing in
            if !typing {
                isFieldFocused = false
            }
        }
        .task(id: appState.pendingConfirmation) {
            guard appState.pendingConfirmation != nil else {
                confirmArmedAt = nil
                confirmReady = false
                return
            }
            confirmArmedAt = Date()
            confirmReady = false
            try? await Task.sleep(nanoseconds: 300_000_000)
            guard !Task.isCancelled else { return }
            confirmReady = true
        }
        .onExitCommand {
            if draft.isOpen {
                StatusPillController.shared.messageEdit(.leave)
            } else if barState.isTyping {
                StatusPillController.shared.hideCommandBar(restoreFocus: true)
            }
        }
        .environment(\.colorScheme, .dark)
    }

    /// The confirmation card, what was dropped on the bar, the card about an update and the background tab preview, next to the bar.
    @ViewBuilder
    private var barCards: some View {
        // SafetyGate Confirm popover unfolds cleanly next to the unified bar.
        if let pending = appState.questionOnScreen {
            confirmPill(pending)
                .offset(x: barState.offset(forWidth: ConfirmCard.width))
        } else if !drop.shown.isEmpty {
            DropTray(items: drop.shown, isInUse: drop.items.isEmpty)
                .offset(x: barState.offset(forWidth: DropTray.size(drop.shown).width))
                .transition(.opacity)
        } else if let update = appState.updateCard, !barState.isTyping {
            UpdateCardView(card: update, onAnswer: { UpdateNews.shared.answer(yes: $0) }, onLink: { UpdateNews.shared.openPage() })
                .offset(x: barState.offset(forWidth: UpdateCardView.width))
                .onAppear { Self.postVoiceOverAnnouncement(update.title) }
        }

        // Background Browser Mini-PiP tucked cleanly next to the bar.
        if !barState.isTyping,
           appState.questionOnScreen == nil, drop.shown.isEmpty, appState.updateCard == nil,
           let thumbData = appState.backgroundPiPThumbnail,
           let nsImage = NSImage(data: thumbData) {
            backgroundPiPCard(
                image: nsImage,
                title: appState.backgroundPiPTabTitle,
                tabID: appState.backgroundPiPTabID
            )
            .offset(x: barState.offset(forWidth: StatusPillController.backgroundTabCardWidth))
        }
    }

    private var toDoContent: ToDoCard.Content {
        ToDoCard.Content(tasks: toDos.tasks, isFolded: toDos.isFolded, isWriting: barState.isWritingToDo, width: currentFullBarWidth)
    }

    @ViewBuilder
    private var toDoList: some View {
        if barState.showsToDos {
            ToDoCard(content: toDoContent, radius: barCornerRadius, opensAbove: barState.opensAbove) { StatusPillController.shared.toDoAction($0) }
                .gesture(barPointerGesture {})
                .transition(.opacity)
        }
    }

    @ViewBuilder
    private var tipLine: some View {
        if let tip = barState.tip {
            TipLine(
                text: tip.text, button: tip.button, width: currentFullBarWidth,
                close: { AppState.shared.idea = nil }, press: { AppState.shared.followIdea() }, stopAll: { AppState.shared.showsTips = false }
            )
            .padding(barState.opensAbove ? .bottom : .top, TipLine.gap)
            .transition(.opacity)
        }
    }

    // MARK: - Single Pure-Black Morphing Bar Shell

    /// The bar itself. Solid black inside its rounded shape and nothing outside it: no shadow, no
    /// backdrop. (A SwiftUI shadow here used to be cut off by the window's top edge, which drew a
    /// faint sharp-cornered rectangle behind the bar.)
    private var unifiedBarShell: some View {
        let isFull = barState.form == .full
        return ZStack {
            switch barState.form {
            case .full:
                barContentRow
                    .frame(height: targetRowHeight)
                    .padding(.top, topSpacerHeight)
                    .transition(.opacity)
            case .compact:
                compactRestingGlyph
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
                    .contentShape(Rectangle())
                    .contextMenu { moveToTopCenterMenuItem }
                    .transition(.opacity)
            case .notch:
                // Nothing inside: it reads as part of the notch.
                Color.clear
                    .contentShape(Rectangle())
                    .contextMenu { moveToTopCenterMenuItem }
                    .accessibilityElement()
                    .accessibilityLabel("Ask \(assistantName)")
                    .accessibilityAddTraits(.isButton)
                    .accessibilityAction { StatusPillController.shared.showCommandBar() }
            }
        }
        .frame(width: shellSize?.width, height: shellSize?.height)
        .background(shellFill)
        .overlay(alignment: .bottom) {
            if isFull && displayMode == .undoChip && appState.undoAnswer == .none {
                DrainingHairlineBar(
                    startedAt: appState.undoChipStartedAt,
                    duration: appState.undoChipDuration,
                    isPaused: appState.isUndoHoverPaused || !barState.isVisible,
                    color: Color.white.opacity(0.55)
                )
            }
        }
        .overlay {
            barShape
                .strokeBorder(borderStrokeColor.opacity(barState.form == .notch ? 0 : 1), lineWidth: appState.steeringNotedFlash ? 1.15 : 0.85)
                // No line between the bar and its list: it lies outside and is cut off.
                .padding(barState.showsToDos ? (barState.opensAbove ? .top : .bottom) : [], -2)
                .allowsHitTesting(false)
        }
        .clipShape(barShape)
        .contentShape(barShape)
        .onHover { hovering in
            if hovering { StatusPillController.shared.pointerEnteredBar() }
        }
        // At rest the whole small bar is the click and drag target; the full bar's rows have
        // their own (its buttons and text field must keep working).
        .gesture(
            barPointerGesture { StatusPillController.shared.handleReadyBarTap() },
            including: barState.form == .full ? .subviews : .all
        )
    }

    /// Right-click menu on the bar (never on the text field while typing).
    @ViewBuilder
    private var moveToTopCenterMenuItem: some View {
        Button("Move to Top Center") {
            StatusPillController.shared.moveToTopCenter()
        }
        .disabled(barState.isAtTopCenter)
    }

    /// A press on the bar: a click if it never moves, otherwise it drags the bar.
    private func barPointerGesture(onClick: @escaping @MainActor () -> Void) -> some Gesture {
        DragGesture(minimumDistance: 0, coordinateSpace: .global)
            .onChanged { _ in StatusPillController.shared.pointerChanged() }
            .onEnded { _ in StatusPillController.shared.pointerEnded(onClick: onClick) }
    }

    /// The compact resting pill shows only a small, still mark.
    private var compactRestingGlyph: some View {
        let micAvailable = appState.isWakeListeningEnabled && !appState.isListeningPausedForLock && !appState.isMuted
        return BensonMark(size: 18, palette: micAvailable ? .blue : .softBlue, strength: 0.92)
            .accessibilityElement()
            .accessibilityLabel("Ask \(assistantName)")
            .accessibilityHint(barState.hotkeySpokenName.map { "Opens inline typing. Shortcut: \($0)." } ?? "Opens inline typing")
            .accessibilityAddTraits(.isButton)
            .accessibilityAction { StatusPillController.shared.showCommandBar() }
    }

    @ViewBuilder
    private var barContentRow: some View {
        switch displayMode {
        case .hidden:
            EmptyView()
        case .ready(let isOpenMic):
            readyRow(isOpenMic: isOpenMic)
        case .typing(let isSteering):
            typingRow(isSteering: isSteering)
        case .undoChip:
            undoRow
        case .showing:
            showingRow(appState.showing ?? ShowingSign())
        case .noting:
            if let notes = appState.notes { notesRow(notes) } else { liveRow(appState.live ?? LiveSign()) }
        case .working:
            if guideController.isActive && appState.phase == .sleeping && appState.pendingConfirmation == nil && !isErrorState {
                guideModeRow
            } else {
                workingRow
            }
        }
    }

    // MARK: - Mode 1: Ready / Open-Mic Row

    /// The name people chose for it in Settings, "Benson" until they do.
    private var assistantName: String { WakePhraseChoice.assistantName(wakeWord: appState.wakeWord) }

    private var askAboutIt: String? { drop.items.isEmpty ? nil : "Ask about it…" }

    /// Why Benson let the last words go, when it did.
    private var readyText: String {
        if drop.isOver { return "Drop it here" }
        if let note = appState.barNote { return note }
        // At the notch's width there is room for its first word. The rest is in the tooltip and in the menu.
        if let watching = appState.activeWatcherSummary { return barState.isNotchWide ? watching.prefix { $0.isLetter } + "…" : watching }
        if appState.isMuted { return "Muted" }
        if appState.isVoiceIDRejectionShown { return appState.voiceIDRejectionNote }
        if let askAboutIt { return askAboutIt }
        // Follow-ups need the wake word while something plays.
        guard appState.isOpenMicHeldForMedia else { return "Ask \(assistantName)…" }
        return "Say \(appState.wakeWord.capitalized)" + (barState.isNotchWide ? "" : " first")
    }

    /// What turns the microphone on again.
    private var unmuteKey: String? {
        guard appState.isMuted, appState.barNote == nil, appState.activeWatcherSummary == nil else { return nil }
        return appState.muteHotkey?.name
    }

    private var readyHelp: String {
        if let watching = appState.activeWatcherSummary { return watching }
        let name = AssistantName.current
        if appState.isMuted { return "Click to type to \(name)." + (unmuteKey.map { " \($0) turns the microphone on." } ?? "") + " Drag to move the bar." }
        return barState.hotkeySpokenName.map { "Click to type to \(name), or press \($0) to talk. Drag to move the bar." } ?? "Click to type to \(name). Drag to move the bar."
    }

    private func keycap(_ keys: String) -> some View {
        Text(keys)
            .font(.system(size: 10, weight: .semibold, design: .rounded))
            .foregroundStyle(Color.white.opacity(isHoveringReady ? 0.56 : 0.42))
            .lineLimit(1)
            .fixedSize()
            .padding(.horizontal, 6.5)
            .padding(.vertical, 2.5)
            .background(Color.white.opacity(0.08), in: Capsule())
            .transition(.opacity)
    }

    /// A note needs its place.
    private var showsCallButton: Bool { appState.activeWatcherSummary == nil && appState.barNote == nil && !appState.isVoiceIDRejectionShown }

    private func readyRow(isOpenMic: Bool) -> some View {
        let line = CallButton.Line.now(isOpenMic: isOpenMic, isMuted: appState.isMuted, isHeldForMedia: appState.isOpenMicHeldForMedia)
        return HStack(spacing: 8) {
            UnifiedVoiceIndicatorButton(
                isOpenMic: isOpenMic,
                isListeningEnabled: appState.isWakeListeningEnabled,
                isPausedForLock: appState.isListeningPausedForLock,
                isMuted: appState.isMuted,
                isBarVisible: barState.isVisible,
                isSmiling: appState.isSmiling,
                onTap: {
                    StatusPillController.shared.handleVoiceIndicatorTap(isOpenMic: isOpenMic)
                }
            )
            .padding(.trailing, 1)

            HStack(spacing: 6) {
                if isOpenMic, !drop.isOver {
                    HearingLine(usual: readyText, color: Color.white.opacity(isHoveringReady ? 0.88 : 0.58), weight: .medium)
                } else {
                    Text(drop.isOver || !drop.items.isEmpty || appState.isVoiceIDRejectionShown || appState.isMuted || appState.barNote != nil || appState.activeWatcherSummary != nil ? readyText : "Ask \(assistantName)…")
                        .font(.system(size: 12.5, weight: .medium))
                        .foregroundStyle(Color.white.opacity(isHoveringReady ? 0.88 : 0.58))
                        .lineLimit(1)
                        .minimumScaleFactor(0.85)
                }

                if let unmuteKey, !drop.isOver { keycap(RestingTypeBarLayout.keycapHint(forHotkeyName: unmuteKey)).padding(.leading, 2) }

                Spacer(minLength: 6)

                // No room for both at the notch's width; the shortcut is also in the tooltip. A note needs the room, and there may be no key.
                if !barState.isNotchWide, !drop.isOver, !appState.isMuted, appState.barNote == nil, appState.activeWatcherSummary == nil, !barState.hotkeyHint.isEmpty {
                    keycap(barState.hotkeyHint)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .contentShape(Rectangle())
            // One gesture for both: a press that never moves is a click (type), one that moves
            // drags the bar. A drag never counts as a click.
            .gesture(barPointerGesture { StatusPillController.shared.handleReadyBarTap() })
            .help(readyHelp)
            .accessibilityLabel("Ask \(assistantName)")
            .accessibilityHint("Opens inline typing")
            .accessibilityAddTraits(.isButton)
            .accessibilityAction { StatusPillController.shared.showCommandBar() }

            if appState.activeWatcherSummary != nil {
                Button { WatchDesk.stopNow() } label: {
                    CallButton.face(CallButton.cross)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel("Stop watching")
                .help("Stop watching")
            } else if showsCallButton {
                CallButton(line: line) { StatusPillController.shared.handleVoiceIndicatorTap(isOpenMic: line == .open) }
            }
        }
        .padding(.leading, markInset)
        .padding(.trailing, appState.activeWatcherSummary == nil && !showsCallButton ? 10 : 5)
        .frame(width: barState.isNotchWide ? barState.notchWidth : readyBarWidth)
        .onHover { isHoveringReady = $0 }
        .contextMenu { moveToTopCenterMenuItem }
    }

    // MARK: - Mode 2: Inline Typing / Steering Row

    private func typingRow(isSteering: Bool) -> some View {
        let trimmedEmpty = barState.inputText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        return HStack(spacing: 10) {
            // The same mark as in every other state.
            BensonMark(size: Self.markSize, palette: .blue, motion: .still)
                .accessibilityHidden(true)

            TextField(isSteering ? "Steer \(assistantName)…" : askAboutIt ?? barState.placeholder, text: $barState.inputText)
                .accessibilityLabel(isSteering ? "Steer \(assistantName)" : "Command for \(assistantName)")
                .textFieldStyle(.plain)
                .font(.system(size: 14, weight: .medium))
                .foregroundStyle(Color.white)
                .focused($isFieldFocused)
                .onSubmit {
                    StatusPillController.shared.submitTypedCommand(barState.inputText)
                }
                .onKeyPress(.upArrow) {
                    StatusPillController.shared.navigateHistoryUp()
                    return .handled
                }
                .onKeyPress(.downArrow) {
                    StatusPillController.shared.navigateHistoryDown()
                    return .handled
                }

            Button {
                StatusPillController.shared.switchTypingToVoice()
            } label: {
                Image(systemName: "mic.fill")
                    .font(.system(size: 11.5, weight: .medium))
                    .foregroundStyle(Color.white.opacity(0.72))
                    .frame(width: 28, height: 28)
                    .background(Color.white.opacity(0.09), in: Circle())
            }
            .buttonStyle(.plain)
            .help("Switch to voice listening")
            .accessibilityLabel("Switch to voice")

            Button {
                StatusPillController.shared.submitTypedCommand(barState.inputText)
            } label: {
                Image(systemName: "arrow.up")
                    .font(.system(size: 12, weight: .bold))
                    .foregroundStyle(.black)
                    .frame(width: 28, height: 28)
                    .background(trimmedEmpty ? Color.white.opacity(0.30) : Color.white, in: Circle())
            }
            .buttonStyle(.plain)
            .disabled(trimmedEmpty)
            .accessibilityLabel("Send command")
        }
        .padding(.leading, markInset)
        .padding(.trailing, 10)
        .frame(width: NotchBarLayout.barWidth)
        .onTapGesture { isFieldFocused = true }
    }

    // MARK: - Mode 3: Working Row (Mark + Status Verb + Stop/Resume/Dismiss)

    private var workingRow: some View {
        let isRecActive = appState.isScreenRecording || (appState.screenRecordingCountdown ?? 0) > 0
        let canSteer = (appState.phase == .thinking || appState.phase == .acting)
        let reduceMotion = NSWorkspace.shared.accessibilityDisplayShouldReduceMotion
        let isNarrow = barState.isNotchWide && !appState.pausedByUserTakeover
        let rowWidth: CGFloat = appState.pausedByUserTakeover ? 344 : isNarrow ? barState.notchWidth : readyBarWidth
        let look = BensonMark.look(
            phase: appState.phase,
            isRecording: isRecActive,
            isError: isErrorState,
            isPaused: appState.pausedByUserTakeover
        )

        return HStack(spacing: 8) {
            if appState.isMuted, !isErrorState, !isRecActive {
                // The task goes on, but nothing is heard: the same sign as while it waits.
                UnifiedVoiceIndicatorButton(
                    isOpenMic: false, isListeningEnabled: true, isPausedForLock: false, isMuted: true, isBarVisible: barState.isVisible, isWorking: true
                ) { OnOff.unmute() }
                .padding(.trailing, 1)
            } else {
                BensonMark(
                    size: Self.markSize,
                    palette: look.palette,
                    motion: barState.isVisible && displayMode == .working ? look.motion : .still,
                    strength: look.palette == .amber && look.motion == .still ? 0.75 : 1
                )
                .padding(.trailing, 1)
                .accessibilityHidden(true)
            }

            HStack(spacing: 6) {
                if isRecActive {
                    Circle()
                        .fill(Color(red: 1.0, green: 0.30, blue: 0.30))
                        .frame(width: 7, height: 7)
                }

                if (appState.phase == .listening || appState.isHoldingForVoice) && !isRecActive && !isErrorState {
                    HearingLine(usual: statusTitle, color: .white, weight: .semibold)
                        .fixedSize(horizontal: false, vertical: true)
                } else {
                    Text(statusTitle)
                        .font(.system(size: 12.5, weight: .semibold))
                        .foregroundStyle(isErrorState ? Color(red: 1.0, green: 0.72, blue: 0.72) : Color.white)
                        .lineLimit(1)
                        .minimumScaleFactor(isNarrow ? 0.85 : 1)
                        .truncationMode(.tail)
                        .fixedSize(horizontal: false, vertical: true)
                        .contentTransition(.numericText())
                        .animation(reduceMotion ? nil : .snappy(duration: 0.2), value: statusTitle)
                }

                if !isNarrow { Spacer(minLength: 4) }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
            .contentShape(Rectangle())
            // The words may come up to the visible edge of the button.
            .padding(.trailing, isNarrow ? -6 : 0)
            .gesture(barPointerGesture {
                if isErrorState {
                    PopoverMetricsState.shared.onRequestOpenSettingsPopover?()
                } else if canSteer {
                    StatusPillController.shared.showCommandBar()
                }
            })
            .help(pillHoverText)
            .accessibilityElement(children: .combine)
            .accessibilityLabel("\(AssistantName.current) status: \(statusTitle)")

            PauseResumeButton(appState: appState)

            if isErrorState {
                Button {
                    appState.errorPillLabel = nil
                    if appState.phase == .error {
                        appState.phase = .sleeping
                    }
                    StatusPillController.shared.syncNow(appState: appState)
                } label: {
                    CallButton.face(CallButton.cross)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel("Dismiss error")
                .help("Dismiss")
            } else if appState.phase == .listening, !isRecActive, !appState.pausedByUserTakeover {
                CallButton(line: .open, isRinging: appState.isMicrophoneStarting) {
                    JarvisOrchestrator.shared.sleepListening(reason: "Hung up in the bar.")
                }
            } else {
                Button {
                    if isRecActive && !JarvisOrchestrator.shared.hasRunningTask {
                        Task { await ScreenRecorderEngine.shared.stopRecording() }
                    } else {
                        JarvisOrchestrator.shared.emergencyStop(reason: "Stopped via status bar.")
                    }
                } label: {
                    ZStack {
                        Circle()
                            .fill(isHoveringStop ? Color.white : Color.white.opacity(0.94))
                        RoundedRectangle(cornerRadius: 2.6, style: .continuous)
                            .fill(Color(red: 0.08, green: 0.09, blue: 0.12))
                            .frame(width: 9.5, height: 9.5)
                    }
                    .frame(width: CallButton.side, height: CallButton.side)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .onHover { hovering in isHoveringStop = hovering }
                .accessibilityLabel(isRecActive ? "Stop screen recording" : "Stop \(AssistantName.current) immediately")
                .help(isRecActive ? "Stop screen recording" : "Stop \(AssistantName.current) immediately")
            }
        }
        .padding(.leading, markInset)
        .padding(.trailing, 5)
        .frame(width: rowWidth)
        .contextMenu { moveToTopCenterMenuItem }
    }

    // MARK: - Mode 4: Undo Row

    private var undoRow: some View {
        Button {
            JarvisOrchestrator.shared.undoLastTask()
        } label: {
            HStack(spacing: 6) {
                Text("↩ Undo")
                    .font(.system(size: 12.5, weight: .semibold))
                    .foregroundStyle(Color.white)
                if !appState.lastTaskUndoSummary.isEmpty {
                    Text("·")
                        .foregroundStyle(Color.white.opacity(0.45))
                    Text(appState.lastTaskUndoSummary)
                        .font(.system(size: 11.5, weight: .medium))
                        .foregroundStyle(Color.white.opacity(0.72))
                        .lineLimit(1)
                        .minimumScaleFactor(0.85)
                }
            }
            .opacity(appState.undoAnswer.isYes ? 0 : appState.undoAnswer == .heard ? 0.6 : 1)
            .overlay { TickBadge(isTicked: appState.undoAnswer.isYes) }
            .padding(.horizontal, 12)
            .frame(width: currentFullBarWidth)
            .frame(maxHeight: .infinity)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hovering in
            appState.setUndoHoverPaused(hovering)
        }
        .contextMenu { moveToTopCenterMenuItem }
        .help("Rewind \(AssistantName.current)'s last reversible actions")
        .accessibilityLabel(appState.lastTaskUndoSummary.isEmpty ? "Undo last task" : "Undo: \(appState.lastTaskUndoSummary)")
    }

    // MARK: - Benson Watches

    private func showingRow(_ sign: ShowingSign) -> some View {
        HStack(spacing: 8) {
            Circle()
                .fill(sign.isPaused ? Color.white.opacity(0.5) : Color(red: 1.0, green: 0.35, blue: 0.31))
                .frame(width: 8, height: 8)
                .accessibilityHidden(true)
            Text(appState.barNote ?? sign.text)
                .font(.system(size: 12.5, weight: .semibold))
                .foregroundStyle(Color.white.opacity(0.92))
                .lineLimit(1)
                .contentShape(Rectangle())
                .onTapGesture { StatusPillController.shared.showCommandBar() }
                .help("Click to type a remark")
            Spacer(minLength: 6)
            showingButton(sign.isPaused ? "Continue" : "Pause", isMain: false) { ShowingDesk.shared.tell(sign.isPaused ? .goOn : .pause) }
            showingButton("Done", isMain: true) { ShowingDesk.shared.tell(.done) }
        }
        .padding(.horizontal, 14)
        .frame(width: max(StatusPillController.showingRowWidth, StatusPillController.restingBarWidth(notchWidth: barState.notchWidth)))
        .contextMenu { moveToTopCenterMenuItem }
    }

    /// The same line while Benson takes notes. Mute is their pause.
    private func notesRow(_ sign: NoteSign) -> some View {
        let isOn = !appState.isMuted || sign.isSummingUp
        return notingRow(sign.text(isMuted: appState.isMuted), icon: BarIcon(isOn ? "pencil.line" : "mic.slash.fill", isOn: isOn)) {
            if !sign.isSummingUp { showingButton("Done", isMain: true) { NotesDesk.shared.tell(.done) } }
        }
    }

    /// The same line while the user talks with a live model.
    private func liveRow(_ sign: LiveSign) -> some View {
        let isOn = sign.phase != .connecting && !appState.isMuted
        return notingRow(sign.text(isMuted: appState.isMuted, doing: appState.liveStatusText), icon: BarIcon(appState.isMuted ? "mic.slash.fill" : "waveform", isOn: isOn, isMoving: isOn)) {
            showingButton("End", isMain: true) { LiveDesk.shared.end() }
        }
    }

    /// As wide as the bar always is: the notch, or its usual width without one.
    private func notingRow(_ words: String, icon: BarIcon, @ViewBuilder button: () -> some View) -> some View {
        HStack(spacing: 7) {
            icon
            Text(appState.barNote ?? words)
                .font(.system(size: 12.5, weight: .semibold))
                .foregroundStyle(Color.white.opacity(0.92))
                .lineLimit(1)
                .minimumScaleFactor(barState.isNotchWide ? 0.85 : 1)
                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
                .contentShape(Rectangle())
                .onTapGesture { StatusPillController.shared.showCommandBar() }
                .help(appState.barNote ?? words)
            button()
        }
        .padding(.leading, 14)
        .padding(.trailing, 8)
        .frame(width: currentFullBarWidth)
        .contextMenu { moveToTopCenterMenuItem }
    }

    private func showingButton(_ title: String, isMain: Bool, act: @escaping () -> Void) -> some View {
        Button(action: act) {
            Text(title)
                .font(.system(size: 11.5, weight: .semibold))
                .foregroundStyle(isMain ? Color.black : Color.white.opacity(0.86))
                .padding(.horizontal, 10)
                .padding(.vertical, 3.5)
                .background(isMain ? Color.white : Color.white.opacity(0.14), in: Capsule())
        }
        .buttonStyle(.plain)
    }

    // MARK: - Mode 5: Guide Mode Row

    private var guideModeRow: some View {
        HStack(spacing: 8) {
            Text("Step \(guideController.stepProgressLabel)")
                .font(.system(size: 12.5, weight: .semibold))
                .foregroundStyle(Color(red: 0.39, green: 0.70, blue: 1.0))

            Button {
                guideController.advanceStep()
            } label: {
                Text("Next")
                    .font(.system(size: 11.5, weight: .semibold))
                    .foregroundStyle(Color.black)
                    .padding(.horizontal, 10)
                    .padding(.vertical, 3.5)
                    .background(Color.white, in: Capsule())
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Next guide step")

            Button {
                guideController.stop(completed: false, dismissedByUser: true)
            } label: {
                Text("Done")
                    .font(.system(size: 11.5, weight: .semibold))
                    .foregroundStyle(Color.white.opacity(0.86))
                    .padding(.horizontal, 10)
                    .padding(.vertical, 3.5)
                    .background(Color.white.opacity(0.14), in: Capsule())
            }
            .buttonStyle(.plain)
            .accessibilityLabel("End guide")
        }
        .padding(.horizontal, 14)
        .frame(minWidth: max(224, barState.notchWidth + 28))
        .contextMenu { moveToTopCenterMenuItem }
    }

    // MARK: - Secondary Cards Below Bar (Background Mini-PiP & SafetyGate Confirm)

    private func backgroundPiPCard(image: NSImage, title: String, tabID: String?) -> some View {
        Button {
            if let tabID {
                let port = AppState.shared.cdpPort
                Task {
                    await SystemToolsEngine.shared.cdpFocusTab(port: port, tabID: tabID)
                }
            }
        } label: {
            VStack(spacing: 0) {
                HStack(spacing: 5) {
                    Circle()
                        .fill(Color(red: 0.36, green: 0.88, blue: 0.54))
                        .frame(width: 6, height: 6)
                    Text(title.isEmpty ? "Background Tab" : title)
                        .font(.system(size: 10.5, weight: .semibold))
                        .foregroundStyle(Color.white.opacity(0.88))
                        .lineLimit(1)
                        .truncationMode(.tail)
                    Spacer()
                    Image(systemName: "arrow.up.right.square")
                        .font(.system(size: 10, weight: .semibold))
                        .foregroundStyle(Color.white.opacity(0.6))
                }
                .padding(.horizontal, 8)
                .padding(.vertical, 4)
                .background(Color.black)

                Image(nsImage: image)
                    .resizable()
                    .aspectRatio(contentMode: .fill)
                    .frame(width: 192, height: 100)
                    .clipped()
            }
            .frame(width: 192)
            .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
            .overlay(
                RoundedRectangle(cornerRadius: 12, style: .continuous)
                    .strokeBorder(Color.white.opacity(0.16), lineWidth: 0.8)
            )
        }
        .buttonStyle(.plain)
        .help("Click to focus background browser tab")
        .accessibilityLabel("Background browser tab\(title.isEmpty ? "" : ": \(title)"). Focus it")
    }

    private func confirmPill(_ pending: PendingConfirmation) -> some View {
        let copy = ConfirmCopy(pending)
        return ConfirmCard(
            copy: copy,
            isReady: confirmReady || appState.questionAnswer.isGiven,
            canSay: appState.hearsAnswers,
            answer: appState.questionAnswer,
            reply: appState.cardTalk.words,
            onDeny: { SafetyGate.shared.answer(approved: false, with: "a click") },
            onAllow: { approveConfirmation(always: false) },
            onAlwaysAllow: pending.canAlwaysAllow ? { approveConfirmation(always: true) } : nil,
            sendsTo: pending.sendsTo,
            onSendUnasked: { onlyToday in
                guard confirmReady && isConfirmationCooldownElapsed() else { return }
                SafetyGate.shared.sendUnasked(onlyToday: onlyToday)
            },
            edited: pending.isMessage && appState.pendingConfirmation != nil ? draft.words : nil,
            onEdit: { StatusPillController.shared.messageEdit($0) }
        )
        .accessibilityElement(children: .contain)
        .accessibilityAddTraits(.isModal)
        .accessibilityLabel("Confirmation required. \(copy.title)")
        .onAppear {
            Self.postVoiceOverAnnouncement("\(AssistantName.current) needs confirmation: \(copy.title)")
        }
        .onChange(of: copy) { _, newValue in
            Self.postVoiceOverAnnouncement("\(AssistantName.current) needs confirmation: \(newValue.title)")
        }
    }

    private func approveConfirmation(always: Bool) {
        guard confirmReady && isConfirmationCooldownElapsed() else { return }
        SafetyGate.shared.resolveConfirmation(approved: true, always: always)
    }

    private static func postVoiceOverAnnouncement(_ message: String) {
        guard let app = NSApp else { return }
        NSAccessibility.post(
            element: app,
            notification: .announcementRequested,
            userInfo: [
                .announcement: message,
                .priority: NSNumber(value: NSAccessibilityPriorityLevel.high.rawValue)
            ]
        )
    }
}
