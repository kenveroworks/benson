import AppKit
import Carbon
import CoreGraphics
import Foundation
import os

/// Native CGEvent mouse/keyboard injector + global hardware monitor:
/// - Smooth cubic ease-out real-cursor gliding (~85 ms) so clicks look natural & pixel-exact with zero double-cursor lag
/// - Clean Draft.js / React web-editor keyboard handling (explicit modifier release, newline Return, key aliases)
/// - Double-Esc (within 350ms) -> instant emergency abort
/// - The shortcuts the user chose (`KeyCombo`)
/// - Sudden physical human mouse movement during automation -> instant user preemption
public final class InputInjector: @unchecked Sendable {
    public static let shared = InputInjector()

    public var onDoubleEscapeAbort: (@Sendable () -> Void)?
    public var onManualWakeHotkey: (@Sendable () -> Void)?
    /// Turn Benson on or off.
    public var onOnOffHotkey: (@Sendable () -> Void)?
    public var onMuteHotkey: (@Sendable () -> Void)?
    public var onVoiceIDHotkey: (@Sendable () -> Void)?
    var onNotesHotkey: (@Sendable () -> Void)?
    /// Whether macOS gave Benson the key.
    public var onHotkeyRegistration: (@Sendable (KeyCombo.Use, KeyCombo, Bool) -> Void)?
    public var onHumanMouseOverride: (@Sendable () -> Void)?
    /// Fired on every smooth glide step so our luminous custom Jarvis cursor rides in 0ms lockstep.
    public var onCursorGlideFrame: (@Sendable (CGPoint) -> Void)?
    /// C8: Hold-to-Talk Push-to-Talk callbacks (strictly disabled when `pushToTalkTrigger == .off`).
    public var onPushToTalkDown: (@Sendable () -> Void)?
    public var onPushToTalkUp: (@Sendable () -> Void)?
    /// C10: Non-blocking observer for user physical clicks (used by Interactive Guide Mode).
    public var onUserClickObserved: (@Sendable (CGPoint) -> Void)?
    /// Keyboard answer to a pending confirmation card: `true` = confirm (Control+Option+Return),
    /// `false` = cancel (Control+Option+Escape). Only registered while a confirmation is pending.
    public var onConfirmationHotkey: (@Sendable (Bool) -> Void)?

    /// State of the listen-only event tap behind Esc twice, push-to-talk and mouse takeover.
    public enum EventTapHealth: String, Sendable {
        case notStarted
        case running
        /// The system disabled the tap (it is re-enabled on the next event, but may stay off).
        case disabled
        /// The tap could not be created: the app lacks Accessibility and Input Monitoring.
        case failed
    }

    private struct TapState: Sendable {
        var isAgentActing: Bool = false
        var actingGeneration: UInt64 = 0
        var lastSyntheticPoint: CGPoint? = nil
        var lastSyntheticAt: CFAbsoluteTime = 0
        var lastEscapeTime: CFAbsoluteTime = 0
        var hotkeys: [KeyCombo.Use: KeyCombo] = [:]
        /// Those macOS delivers itself. The event tap is there for the others.
        var registered: Set<KeyCombo.Use> = []
        /// The mute key is only Benson's while it is on.
        var isMuteKeyActive = false
        /// And the one for Voice ID once that is set up.
        var isVoiceIDKeyActive = false
        /// While the user presses new keys in Settings, no shortcut does anything.
        var isChoosingKeys = false
        var lastHotkeyAt: [KeyCombo.Use: CFAbsoluteTime] = [:]
        /// What Benson pressed itself lately.
        var ownPresses: [(combo: KeyCombo, at: CFAbsoluteTime)] = []
        var pttTrigger: PushToTalkTrigger = .off
        var pttIsDown: Bool = false
        var rightCmdHeld: Bool = false
        var rightOptionHeld: Bool = false
        /// When Benson last posted a synthetic key event (the confirm hotkey ignores presses near it).
        var lastSyntheticKeyAt: CFAbsoluteTime = 0
        var lastHumanInputAt: Double = 0
        /// When it was last looked whether macOS asks something, and whether a key was held back for that. See `SystemQuestion`.
        var lastQuestionLookAt: CFAbsoluteTime = 0
        var heldBackAt: CFAbsoluteTime = 0
        var hasHeldBackKeys = false
        var tapCreationFailed: Bool = false
    }

    private final class ClipboardRestoreState: @unchecked Sendable {
        private let lock = NSLock()
        private var generation: UInt64 = 0
        private var pendingWorkItem: DispatchWorkItem?
        private var savedOriginalItems: [[(NSPasteboard.PasteboardType, Data)]]?
        private var lastExpectedChangeCount: Int?

        func isOurPendingPaste(changeCount: Int) -> Bool {
            lock.withLock {
                savedOriginalItems != nil && lastExpectedChangeCount == changeCount
            }
        }

        func beginPaste(
            currentChangeCount: Int,
            snapshotLoader: () -> [[(NSPasteboard.PasteboardType, Data)]]
        ) -> UInt64 {
            lock.lock()
            generation &+= 1
            let token = generation
            pendingWorkItem?.cancel()
            pendingWorkItem = nil
            let reuseOriginal = (savedOriginalItems != nil && lastExpectedChangeCount == currentChangeCount)
            lock.unlock()

            if !reuseOriginal {
                let fresh = snapshotLoader()
                lock.lock()
                if generation == token {
                    savedOriginalItems = fresh
                }
                lock.unlock()
            }
            return token
        }

        func scheduleRestore(token: UInt64, expectedChangeCount: Int, delaySeconds: Double) {
            let item = DispatchWorkItem { [weak self] in
                self?.performRestoreIfCurrent(token: token)
            }
            let shouldSchedule: Bool = lock.withLock {
                guard generation == token else { return false }
                lastExpectedChangeCount = expectedChangeCount
                pendingWorkItem?.cancel()
                pendingWorkItem = item
                return true
            }
            if shouldSchedule {
                DispatchQueue.main.asyncAfter(deadline: .now() + max(0, delaySeconds), execute: item)
            }
        }

        private func performRestoreIfCurrent(token: UInt64) {
            let payload: (expected: Int, items: [[(NSPasteboard.PasteboardType, Data)]])? = lock.withLock {
                guard generation == token,
                      let expected = lastExpectedChangeCount,
                      let items = savedOriginalItems else {
                    return nil
                }
                pendingWorkItem = nil
                savedOriginalItems = nil
                lastExpectedChangeCount = nil
                return (expected, items)
            }
            guard let payload else { return }
            let pb = NSPasteboard.general
            guard pb.changeCount == payload.expected else { return }
            pb.clearContents()
            if !payload.items.isEmpty {
                let restored: [NSPasteboardItem] = payload.items.compactMap { pairs in
                    guard !pairs.isEmpty else { return nil }
                    let item = NSPasteboardItem()
                    for (t, d) in pairs {
                        _ = item.setData(d, forType: t)
                    }
                    return item
                }
                if !restored.isEmpty {
                    _ = pb.writeObjects(restored)
                }
            }
        }
    }

    private let tapState = OSAllocatedUnfairLock(initialState: TapState())
    private let lifecycleLock = NSLock()
    private let clipboardRestore = ClipboardRestoreState()
    /// Reused HID event source (avoids repeated `CGEventSourceCreate` allocations across mouse/key bursts).
    /// Zero suppression interval ensures physical user input isn't blocked for 250 ms after synthetic events/warps.
    private let cachedEventSource: CGEventSource? = {
        let src = CGEventSource(stateID: .hidSystemState)
        src?.localEventsSuppressionInterval = 0.0
        return src
    }()
    static let humanOverrideMinDelaySeconds: Double = 0.035
    static let humanOverrideMinDistance: CGFloat = 65
    static let hoverPreservingCursorDelayUs: useconds_t = 140_000
    static let clipboardRestoreDelayUs: useconds_t = 450_000
    public static let inlineTypingMaxLength: Int = 120
    private static let maxClipboardSnapshotBytes: Int = 5 * 1024 * 1024
    public static let chatAppsRequiringShiftReturn: Set<String> = [
        "slack",
        "discord",
        "whatsapp",
        "messages",
        "telegram",
        "chatgpt",
        "microsoft teams",
        "claude",
        "claude desktop",
        "linear",
        "github",
        "github desktop",
        "zoom",
        "zoom.us",
        "google chat",
        "beeper"
    ]

    /// Apps whose text editors / terminals can drop multi-char Unicode bursts when chunks are too large.
    private static let conservativeTypingApps: Set<String> = [
        "terminal", "iterm", "iterm2", "warp", "ghostty", "alacritty", "kitty", "wezterm", "hyper",
        "slack", "discord", "whatsapp", "notion", "visual studio code", "code", "cursor", "claude", "linear", "obsidian"
    ]

    /// Returns `true` when inline newline typing should emit `Shift+Return` instead of raw `Return`
    /// so multiline messages do not prematurely send in native or browser-hosted chat and mail apps.
    public nonisolated static func shouldUseShiftReturnForNewline(
        frontmostAppName: String?,
        windowTitle: String? = nil,
        browserURL: String? = nil,
        isMessagingContext: Bool = false
    ) -> Bool {
        if isMessagingContext { return true }
        guard let raw = frontmostAppName?.trimmingCharacters(in: .whitespacesAndNewlines),
              !raw.isEmpty else {
            return false
        }
        let low = raw.lowercased()
        if chatAppsRequiringShiftReturn.contains(low)
            || chatAppsRequiringShiftReturn.contains(where: { low.hasPrefix($0 + " ") }) {
            return true
        }
        guard SafetyGate.isBrowserApp(raw) else {
            return !SafetyGate.isTerminalApp(raw) && OutboundSendPolicy.isAssistantDestination(app: raw, windowTitle: "", pageHost: "")
        }
        // An AI gets no half of a text either: it goes with a step of its own, which is asked about.
        return SafetyGate.isMessagingContext(
            app: raw,
            windowTitle: windowTitle ?? "",
            browserURL: browserURL ?? ""
        ) || OutboundSendPolicy.isAssistantDestination(app: "", windowTitle: windowTitle ?? "", pageHost: "")
    }
    /// Private magic tag stamped on Jarvis's own synthetic CGEvents so our CGEventTap
    /// NEVER lets Jarvis trigger its own Option+Space Notch Bar or Esc kill-switch.
    static let syntheticEventTag: Int64 = 0x4A52_5653_0001
    private static let modifierTokenSet: Set<String> = [
        "cmd", "command", "meta", "super", "⌘",
        "shift", "⇧",
        "alt", "opt", "option", "⌥",
        "ctrl", "control", "⌃"
    ]
    private var isStartingTap = false
    private var eventTap: CFMachPort?
    private var tapThread: Thread?
    /// Where the tap takes its events in.
    private var hearingLoop: CFRunLoop?
    private var carbonHotKeyHandler: EventHandlerRef?
    private var carbonHotKeyRefs: [KeyCombo.Use: (combo: KeyCombo, ref: EventHotKeyRef)] = [:]
    private var carbonConfirmHotKeyRef: EventHotKeyRef?
    private var carbonCancelHotKeyRef: EventHotKeyRef?
    private static let carbonHotKeySignature: OSType = 0x424E_534E // 'BNSN'
    private static let carbonHotKeyIDs: [KeyCombo.Use: UInt32] = [.talk: 1, .stop: 2, .confirm: 3, .cancel: 4, .onOff: 5, .mute: 6, .voiceID: 7, .notes: 8]
    /// The ones the user can choose.
    static let chosenUses: [KeyCombo.Use] = [.onOff, .mute, .voiceID, .notes, .talk, .stop]
    /// A real key press this soon after one of Benson's own synthetic key events is ignored by the
    /// confirm hotkey, so the agent can never approve its own action.
    static let syntheticKeyGuardSeconds: Double = 0.5

    /// Control+Option+Return confirms and Control+Option+Escape cancels a pending confirmation card.
    static let confirmHotKey = KeyCombo([.control, .option], kVK_Return)
    static let cancelConfirmHotKey = KeyCombo([.control, .option], kVK_Escape)

    /// Pure guard for the keyboard confirm: the card must have been up long enough to read, and
    /// the press must not follow one of Benson's own key events.
    public static func shouldAcceptConfirmHotkey(
        now: CFAbsoluteTime,
        lastSyntheticKeyAt: CFAbsoluteTime,
        secondsSinceCardAppeared: Double?
    ) -> Bool {
        guard let shown = secondsSinceCardAppeared, shown >= 0.30 else { return false }
        if lastSyntheticKeyAt > 0 && (now - lastSyntheticKeyAt) < syntheticKeyGuardSeconds { return false }
        return true
    }

    /// Time of Benson's last synthetic key event (0 if none yet).
    public var lastSyntheticKeyEventAt: CFAbsoluteTime {
        tapState.withLock { $0.lastSyntheticKeyAt }
    }

    /// Whether the event tap behind Esc twice and push-to-talk is alive.
    public var eventTapHealth: EventTapHealth {
        let tap = lifecycleLock.withLock { eventTap }
        guard let tap else {
            return tapState.withLock { $0.tapCreationFailed } ? .failed : .notStarted
        }
        return CGEvent.tapIsEnabled(tap: tap) ? .running : .disabled
    }

    /// True when macOS lets this app listen to keyboard events (Input Monitoring).
    public static func hasInputMonitoringAccess() -> Bool {
        CGPreflightListenEventAccess()
    }

    /// Shows the system Input Monitoring prompt once (user-initiated only).
    @discardableResult
    public static func requestInputMonitoringAccess() -> Bool {
        CGRequestListenEventAccess()
    }

    /// Pure summary for the permissions card: do the tap-based shortcuts work right now?
    public static func tapShortcutsWork(health: EventTapHealth, hasListenAccess: Bool, hasAccessibility: Bool) -> Bool {
        health == .running && (hasListenAccess || hasAccessibility)
    }

    private init() {}

    var eventSourceSuppressionInterval: CFTimeInterval? {
        cachedEventSource?.localEventsSuppressionInterval
    }

    static func shouldTriggerHumanMouseOverride(sinceSynthetic: Double, distance: CGFloat) -> Bool {
        sinceSynthetic > humanOverrideMinDelaySeconds && distance > humanOverrideMinDistance
    }

    /// Current acting flag (thread-safe, testable).
    public var isCurrentlyActing: Bool {
        tapState.withLock { $0.isAgentActing }
    }

    /// Begin a token-gated acting burst; pair with `endAgentActing(token:)` so an older/cancelled task
    /// can NEVER prematurely clear `isAgentActing` for a newer burst.
    @discardableResult
    public func beginAgentActing() -> UInt64 {
        tapState.withLock { state in
            state.actingGeneration &+= 1
            state.isAgentActing = true
            return state.actingGeneration
        }
    }

    public func endAgentActing(token: UInt64) {
        tapState.withLock { state in
            guard state.actingGeneration == token else { return }
            state.isAgentActing = false
            state.lastSyntheticPoint = nil
        }
    }

    public func setAgentActing(_ acting: Bool) {
        tapState.withLock { state in
            state.actingGeneration &+= 1
            state.isAgentActing = acting
            if !acting { state.lastSyntheticPoint = nil }
        }
    }

    /// The shortcuts the user chose, and the push-to-talk key. Without a key, that shortcut is off.
    public func updateHotkeys(_ hotkeys: [KeyCombo.Use: KeyCombo], pushToTalk: PushToTalkTrigger) {
        let shouldEmitUp: Bool = tapState.withLock { state in
            state.hotkeys = hotkeys
            let wasDown = state.pttIsDown
            state.pttTrigger = pushToTalk
            if pushToTalk == .off {
                state.pttIsDown = false
                state.rightCmdHeld = false
                state.rightOptionHeld = false
                return wasDown
            }
            return false
        }
        if shouldEmitUp {
            onPushToTalkUp?()
        }
        registerHotKeys()
    }

    /// Takes the mute key from other apps while Benson is on, and gives it back after.
    public func setMuteKeyActive(_ active: Bool) {
        let changed = tapState.withLock { state in
            defer { state.isMuteKeyActive = active }
            return state.isMuteKeyActive != active
        }
        if changed { registerHotKeys() }
    }

    /// The same for the key of Voice ID: other apps have it until there is a voice to tell apart.
    func setVoiceIDKeyActive(_ active: Bool) {
        let changed = tapState.withLock { state in
            defer { state.isVoiceIDKeyActive = active }
            return state.isVoiceIDKeyActive != active
        }
        if changed { registerHotKeys() }
    }

    /// While the user presses new keys in Settings: they are a choice then, not a shortcut.
    func setChoosingKeys(_ choosing: Bool) {
        tapState.withLock { $0.isChoosingKeys = choosing }
        registerHotKeys()
    }

    /// Whether macOS would give Benson these keys now.
    @MainActor
    func isFree(_ combo: KeyCombo) -> Bool {
        lifecycleLock.lock()
        defer { lifecycleLock.unlock() }
        installCarbonHandlerIfNeededLocked()
        // An ID that no shortcut has: a press in between does nothing.
        guard let ref = registerCarbonHotKeyLocked(id: 99, combo) else { return false }
        UnregisterEventHotKey(ref)
        return true
    }

    /// The shortcuts that work now.
    private static func active(_ state: TapState) -> [KeyCombo.Use: KeyCombo] {
        guard !state.isChoosingKeys else { return [:] }
        return state.hotkeys.filter { use, _ in
            switch use {
            case .mute: return state.isMuteKeyActive
            case .voiceID: return state.isVoiceIDKeyActive
            default: return chosenUses.contains(use)
            }
        }
    }

    /// Keys that Benson presses itself are for the app it works in, never for Benson.
    static func isOwnPress(_ combo: KeyCombo, at now: CFAbsoluteTime, presses: inout [(combo: KeyCombo, at: CFAbsoluteTime)]) -> Bool {
        presses.removeAll { now - $0.at > syntheticKeyGuardSeconds }
        guard let index = presses.firstIndex(where: { $0.combo == combo }) else { return false }
        presses.remove(at: index)
        return true
    }

    /// One press can arrive twice within milliseconds, from macOS and from the event tap. A quick second press is meant.
    private func hotkeyPressed(_ use: KeyCombo.Use) {
        let now = CFAbsoluteTimeGetCurrent()
        let isMeant: Bool = tapState.withLock { state in
            guard let combo = Self.active(state)[use] else { return false }
            if Self.isOwnPress(combo, at: now, presses: &state.ownPresses) { return false }
            if now - (state.lastHotkeyAt[use] ?? 0) < (use == .stop ? 0.18 : 0.06) { return false }
            state.lastHotkeyAt[use] = now
            return true
        }
        guard isMeant else { return }
        switch use {
        case .onOff: onOnOffHotkey?()
        case .mute: onMuteHotkey?()
        case .voiceID: onVoiceIDHotkey?()
        case .notes: onNotesHotkey?()
        case .talk: onManualWakeHotkey?()
        case .stop:
            releaseAllModifiers()
            onDoubleEscapeAbort?()
        case .confirm, .cancel: break
        }
    }

    private func handleConfirmationHotKey(approved: Bool) {
        onConfirmationHotkey?(approved)
    }

    /// Installs the shared Carbon hot-key handler once. Must run on the main thread with `lifecycleLock` held.
    private func installCarbonHandlerIfNeededLocked() {
        guard carbonHotKeyHandler == nil else { return }
        var eventSpec = EventTypeSpec(
            eventClass: OSType(kEventClassKeyboard),
            eventKind: UInt32(kEventHotKeyPressed)
        )
        let selfPtr = Unmanaged.passUnretained(self).toOpaque()
        var handlerRef: EventHandlerRef?
        let installStatus = InstallEventHandler(
            GetApplicationEventTarget(),
            { _, event, userInfo -> OSStatus in
                guard let userInfo, let event else { return OSStatus(eventNotHandledErr) }
                var hkID = EventHotKeyID()
                let status = GetEventParameter(
                    event,
                    EventParamName(kEventParamDirectObject),
                    EventParamType(typeEventHotKeyID),
                    nil,
                    MemoryLayout<EventHotKeyID>.size,
                    nil,
                    &hkID
                )
                guard status == noErr, hkID.signature == InputInjector.carbonHotKeySignature else {
                    return OSStatus(eventNotHandledErr)
                }
                let injector = Unmanaged<InputInjector>.fromOpaque(userInfo).takeUnretainedValue()
                guard let use = InputInjector.carbonHotKeyIDs.first(where: { $0.value == hkID.id })?.key else {
                    return OSStatus(eventNotHandledErr)
                }
                switch use {
                case .confirm: injector.handleConfirmationHotKey(approved: true)
                case .cancel: injector.handleConfirmationHotKey(approved: false)
                default: injector.hotkeyPressed(use)
                }
                return noErr
            },
            1,
            &eventSpec,
            selfPtr,
            &handlerRef
        )
        if installStatus == noErr {
            carbonHotKeyHandler = handlerRef
        }
    }

    /// Registers one Carbon hot key. Must run on the main thread with `lifecycleLock` held.
    private func registerCarbonHotKeyLocked(id: UInt32, _ combo: KeyCombo) -> EventHotKeyRef? {
        guard carbonHotKeyHandler != nil else { return nil }
        let hkID = EventHotKeyID(signature: Self.carbonHotKeySignature, id: id)
        var ref: EventHotKeyRef?
        let status = RegisterEventHotKey(UInt32(combo.key), combo.carbonModifiers, hkID, GetApplicationEventTarget(), 0, &ref)
        return (status == noErr) ? ref : nil
    }

    private func runOnMain(_ work: @escaping @Sendable () -> Void) {
        if Thread.isMainThread {
            work()
        } else {
            DispatchQueue.main.async(execute: work)
        }
    }

    /// Registers the shortcuts through Carbon: they work everywhere without Input Monitoring, and the app in front does not
    /// get the keys. Esc twice still relies on the event tap.
    private func registerHotKeys() {
        runOnMain { [weak self] in
            guard let self else { return }
            let active = self.tapState.withLock { Self.active($0) }
            self.lifecycleLock.lock()
            for (use, key) in self.carbonHotKeyRefs where active[use] != key.combo {
                UnregisterEventHotKey(key.ref)
                self.carbonHotKeyRefs[use] = nil
            }
            self.installCarbonHandlerIfNeededLocked()
            for (use, combo) in active where self.carbonHotKeyRefs[use] == nil {
                guard let id = Self.carbonHotKeyIDs[use], let ref = self.registerCarbonHotKeyLocked(id: id, combo) else { continue }
                self.carbonHotKeyRefs[use] = (combo, ref)
            }
            let registered = Set(self.carbonHotKeyRefs.keys)
            self.lifecycleLock.unlock()
            self.tapState.withLock { $0.registered = registered }
            for (use, combo) in active { self.onHotkeyRegistration?(use, combo, registered.contains(use)) }
        }
    }

    /// Registers Control+Option+Return (confirm) and Control+Option+Escape (cancel) only while a
    /// confirmation card is pending, and removes them the moment it resolves, so the chord is
    /// never taken from other apps at any other time.
    public func setConfirmationHotkeysActive(_ active: Bool) {
        runOnMain { [weak self] in
            guard let self else { return }
            self.lifecycleLock.lock()
            if let existing = self.carbonConfirmHotKeyRef {
                UnregisterEventHotKey(existing)
                self.carbonConfirmHotKeyRef = nil
            }
            if let existing = self.carbonCancelHotKeyRef {
                UnregisterEventHotKey(existing)
                self.carbonCancelHotKeyRef = nil
            }
            if active {
                self.installCarbonHandlerIfNeededLocked()
                self.carbonConfirmHotKeyRef = self.registerCarbonHotKeyLocked(
                    id: Self.carbonHotKeyIDs[.confirm] ?? 0, Self.confirmHotKey
                )
                self.carbonCancelHotKeyRef = self.registerCarbonHotKeyLocked(
                    id: Self.carbonHotKeyIDs[.cancel] ?? 0, Self.cancelConfirmHotKey
                )
            }
            self.lifecycleLock.unlock()
        }
    }

    /// Current live cursor position in global macOS top-left logical coordinates (matches CGEvent & ScreenCaptureKit).
    public func currentMouseLocation() -> CGPoint {
        CGEvent(source: nil)?.location ?? .zero
    }

    /// True when macOS Secure Event Input is active (password fields, sudo, Keychain prompts),
    /// where the kernel blocks synthetic keystrokes.
    public func isSecureInputActive() -> Bool {
        IsSecureEventInputEnabled()
    }

    // MARK: - Global Hardware Kill-Switch & Preemption Monitor

    /// When a person last pressed a key or a mouse button, in seconds since the Mac started. Benson's own events do not count.
    /// It is only known while the event tap runs (`eventTapHealth`).
    var lastHumanInputAt: Double { tapState.withLock { $0.lastHumanInputAt } }

    private func noteHumanInput() {
        let now = ProcessInfo.processInfo.systemUptime
        tapState.withLock { $0.lastHumanInputAt = now }
    }

    public func startHardwareMonitor() {
        registerHotKeys()
        // Without either permission macOS would ask about "keystrokes from any application" here, before setup has said
        // a word. Setup, Settings and every command call this again once one of them is given.
        guard Self.hasInputMonitoringAccess() || AXIsProcessTrusted() else { return }

        lifecycleLock.lock()
        if eventTap != nil || isStartingTap {
            lifecycleLock.unlock()
            return
        }
        isStartingTap = true
        lifecycleLock.unlock()

        let thread = Thread { [weak self] in
            self?.runEventTapLoop()
        }
        thread.name = "com.jarvis.eventtap"
        thread.qualityOfService = .userInteractive
        lifecycleLock.lock()
        self.tapThread = thread
        lifecycleLock.unlock()
        thread.start()
    }

    private func runEventTapLoop() {
        let mask: CGEventMask =
            (1 << CGEventType.keyDown.rawValue) |
            (1 << CGEventType.flagsChanged.rawValue) |
            (1 << CGEventType.leftMouseDown.rawValue) |
            (1 << CGEventType.rightMouseDown.rawValue) |
            (1 << CGEventType.otherMouseDown.rawValue) |
            (1 << CGEventType.mouseMoved.rawValue)

        let selfPtr = Unmanaged.passUnretained(self).toOpaque()
        guard let tap = CGEvent.tapCreate(
            tap: .cgSessionEventTap,
            place: .headInsertEventTap,
            options: .listenOnly,
            eventsOfInterest: mask,
            callback: { _, type, event, userInfo in
                guard let userInfo else { return Unmanaged.passUnretained(event) }
                let injector = Unmanaged<InputInjector>.fromOpaque(userInfo).takeUnretainedValue()
                injector.handleTapEvent(type: type, event: event)
                return Unmanaged.passUnretained(event)
            },
            userInfo: selfPtr
        ) else {
            lifecycleLock.lock()
            self.isStartingTap = false
            self.tapThread = nil
            lifecycleLock.unlock()
            tapState.withLock { $0.tapCreationFailed = true }
            return
        }

        lifecycleLock.lock()
        self.eventTap = tap
        self.hearingLoop = CFRunLoopGetCurrent()
        self.isStartingTap = false
        lifecycleLock.unlock()
        tapState.withLock { $0.tapCreationFailed = false }

        let source = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, tap, 0)
        CFRunLoopAddSource(CFRunLoopGetCurrent(), source, .commonModes)
        CGEvent.tapEnable(tap: tap, enable: true)
        CFRunLoopRun()
    }

    /// Tells `take` what the user's hands do, until `HandWatch.end`. False when macOS does not let Benson see them.
    @MainActor
    func watchHands(_ take: @escaping HandWatch.Taker) -> Bool {
        guard let loop = lifecycleLock.withLock({ hearingLoop }) else { return false }
        return HandWatch.shared.begin(on: loop, take)
    }

    private func handleTapEvent(type: CGEventType, event: CGEvent) {
        // Ultra-fast idle mouseMoved path: single ~4 ns unfair-lock read, zero Date()/event.location calls!
        if type == .mouseMoved {
            let snap: (acting: Bool, synthPt: CGPoint?, synthAt: CFAbsoluteTime) = tapState.withLock { state in
                guard state.isAgentActing else { return (false, nil, 0) }
                return (true, state.lastSyntheticPoint, state.lastSyntheticAt)
            }
            guard snap.acting else { return }
            if event.getIntegerValueField(.eventSourceUserData) == Self.syntheticEventTag {
                return
            }
            let sinceSynth = CFAbsoluteTimeGetCurrent() - snap.synthAt
            guard sinceSynth > Self.humanOverrideMinDelaySeconds, let synthPt = snap.synthPt else { return }
            let loc = event.location
            let dist = hypot(loc.x - synthPt.x, loc.y - synthPt.y)
            if Self.shouldTriggerHumanMouseOverride(sinceSynthetic: sinceSynth, distance: dist) {
                tapState.withLock { $0.isAgentActing = false }
                onHumanMouseOverride?()
            }
            return
        }

        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            let tap = lifecycleLock.withLock { eventTap }
            if let tap {
                CGEvent.tapEnable(tap: tap, enable: true)
            }
            return
        }

        // Ignore our own synthetic CGEvents to prevent self-hijacking hotkeys.
        if event.getIntegerValueField(.eventSourceUserData) == Self.syntheticEventTag {
            return
        }

        if type == .keyDown || type == .leftMouseDown || type == .rightMouseDown || type == .otherMouseDown { noteHumanInput() }
        if type == .rightMouseDown { HandWatch.shared.pressed(event, isRight: true) }
        if type == .rightMouseDown || type == .otherMouseDown { return }

        // C10: Observe physical user clicks non-blockingly for Interactive Guide Mode
        if type == .leftMouseDown {
            HandWatch.shared.pressed(event, isRight: false)
            if let obs = onUserClickObserved {
                obs(event.location)
            }
            return
        }

        // C8: Hold-to-Talk Push-to-Talk modifier edge detection (strictly no-op when trigger == .off!)
        if type == .flagsChanged {
            let keyCode = Int(event.getIntegerValueField(.keyboardEventKeycode))
            let flags = event.flags
            let transition: Int = tapState.withLock { state in
                guard state.pttTrigger != .off else { return 0 }
                if keyCode == kVK_RightOption {
                    state.rightOptionHeld = flags.contains(.maskAlternate)
                } else if !flags.contains(.maskAlternate) {
                    state.rightOptionHeld = false
                }
                if keyCode == kVK_RightCommand {
                    state.rightCmdHeld = flags.contains(.maskCommand)
                } else if !flags.contains(.maskCommand) {
                    state.rightCmdHeld = false
                }

                let desiredDown: Bool
                switch state.pttTrigger {
                case .off:
                    desiredDown = false
                case .rightOption:
                    desiredDown = state.rightOptionHeld && !flags.contains(.maskCommand) && !flags.contains(.maskControl)
                case .rightCmdOption:
                    desiredDown = state.rightCmdHeld && state.rightOptionHeld
                case .fnKey:
                    desiredDown = flags.contains(.maskSecondaryFn)
                }

                if desiredDown && !state.pttIsDown {
                    state.pttIsDown = true
                    return 1
                } else if !desiredDown && state.pttIsDown {
                    state.pttIsDown = false
                    return -1
                }
                return 0
            }
            if transition == 1 {
                onPushToTalkDown?()
            } else if transition == -1 {
                onPushToTalkUp?()
            }
            return
        }

        if type == .keyDown {
            let keyCode = event.getIntegerValueField(.keyboardEventKeycode)
            let flags = event.flags
            // macOS delivers the shortcuts (no Input Monitoring needed); the tap is there for those it would not give us.
            let (hotkeys, registered) = tapState.withLock { (Self.active($0), $0.registered) }
            if let use = hotkeys.first(where: { $0.value.matches(keyCode: keyCode, flags: flags) })?.key {
                if !registered.contains(use), event.getIntegerValueField(.keyboardEventAutorepeat) == 0 { hotkeyPressed(use) }
                return
            }

            if keyCode == Int64(kVK_Escape) {
                // Double-Escape within 350ms -> instant hard abort (always active across all abort modes)
                let now = CFAbsoluteTimeGetCurrent()
                let delta = tapState.withLock { state -> CFAbsoluteTime in
                    let prev = state.lastEscapeTime
                    state.lastEscapeTime = now
                    return prev > 0 ? (now - prev) : 999.0
                }
                if delta < 0.35 {
                    releaseAllModifiers()
                    onDoubleEscapeAbort?()
                    return
                }
            }
            HandWatch.shared.keyed(event)
        }
    }

    /// Whether a key was held back since the last call, because macOS itself was asking the user something.
    func takeHeldBackKeys() -> Bool {
        tapState.withLock { state in
            defer { (state.hasHeldBackKeys, state.heldBackAt) = (false, 0) }
            return state.hasHeldBackKeys
        }
    }

    private func isHeldBack(_ event: CGEvent) -> Bool {
        let key = Int(event.getIntegerValueField(.keyboardEventKeycode)), now = CFAbsoluteTimeGetCurrent()
        let last = tapState.withLock { (lookAt: $0.lastQuestionLookAt, heldAt: $0.heldBackAt) }
        let hasModifiers = !event.flags.intersection([.maskCommand, .maskControl, .maskAlternate]).isEmpty
        // What is left of a text does not go on in the middle either, once the question is answered.
        let isRest = now - last.heldAt < SystemQuestion.restOfTextFor
        guard isRest || SystemQuestion.needsNewLook(key: key, hasModifiers: hasModifiers, lastLookAge: now - last.lookAt) else { return false }
        let isHeld = isRest || SystemQuestion.takesKeysNow()
        tapState.withLock {
            $0.lastQuestionLookAt = CFAbsoluteTimeGetCurrent()
            if isHeld { ($0.hasHeldBackKeys, $0.heldBackAt) = (true, CFAbsoluteTimeGetCurrent()) }
        }
        return isHeld
    }

    /// A click that the user made on a drawing goes on to the app below. It was counted as theirs already.
    func passOn(_ event: CGEvent?) {
        event?.setIntegerValueField(.eventSourceUserData, value: Self.syntheticEventTag)
        event?.post(tap: .cghidEventTap)
    }

    private func tagAndPost(_ event: CGEvent?) {
        guard let event else { return }
        if event.type == .keyDown, isHeldBack(event) { return }
        event.setIntegerValueField(.eventSourceUserData, value: Self.syntheticEventTag)
        if event.type == .keyDown || event.type == .keyUp || event.type == .flagsChanged {
            let now = CFAbsoluteTimeGetCurrent()
            let pressed = event.type == .keyDown
                ? KeyCombo(KeyCombo.Modifiers(event.flags), Int(event.getIntegerValueField(.keyboardEventKeycode))) : nil
            tapState.withLock {
                $0.lastSyntheticKeyAt = now
                if let pressed, $0.hotkeys.values.contains(pressed) { $0.ownPresses.append((pressed, now)) }
            }
        }
        event.post(tap: .cghidEventTap)
        let movesOnly = event.type == .mouseMoved || event.type == .scrollWheel
        if event.type == .mouseMoved { PointerHand.shared.noteOwnMove() }
        InputClock.noteInput(movesOnly: movesOnly)
    }

    // MARK: - Mouse Actions (Distance-Scaled Real-Cursor Glide)

    public func moveMouse(to point: CGPoint) {
        recordSyntheticPoint(point)
        if let ev = CGEvent(mouseEventSource: cachedEventSource, mouseType: .mouseMoved, mouseCursorPosition: point, mouseButton: .left) {
            ev.flags = []
            tagAndPost(ev)
        }
    }

    /// Distance-scaled glide duration: tiny hops (<18 px) are 0 ms, short hops take 6–10 ms,
    /// long across-screen hops smoothly ramp up to `maxDurationMs`.
    public static func scaledGlideDurationMs(distance: CGFloat, maxDurationMs: Int) -> Int {
        guard distance >= 18, maxDurationMs > 0 else { return 0 }
        let floorMs = min(6, maxDurationMs)
        let frac = min(1.0, max(0.0, Double(distance - 18.0) / 560.0))
        let scaled = Int((Double(floorMs) + frac * Double(maxDurationMs - floorMs)).rounded())
        return min(maxDurationMs, max(floorMs, scaled))
    }

    /// Glides the real macOS cursor smoothly along an ease-out curve (snappy 6–10 ms default) right onto
    /// the target before clicking — crisp, instant-feeling, and locked 1:1 with the custom Jarvis cursor.
    public func glideMouse(to target: CGPoint, durationMs: Int = 10) {
        let start = currentMouseLocation()
        let dist = hypot(target.x - start.x, target.y - start.y)
        let effectiveDurationMs = Self.scaledGlideDurationMs(distance: dist, maxDurationMs: durationMs)
        guard effectiveDurationMs > 0 else {
            moveMouse(to: target)
            onCursorGlideFrame?(target)
            return
        }
        let steps = min(5, max(2, Int(dist / 220) + 2))
        let stepSleepUs = useconds_t(max(2_000, (effectiveDurationMs * 1000) / steps))
        for i in 1...steps {
            let t = CGFloat(i) / CGFloat(steps)
            let u = 1.0 - t
            let eased = 1.0 - (u * u * u)
            let pt = CGPoint(
                x: start.x + (target.x - start.x) * eased,
                y: start.y + (target.y - start.y) * eased
            )
            moveMouse(to: pt)
            onCursorGlideFrame?(pt)
            if i < steps {
                usleep(stepSleepUs)
            }
        }
    }

    private let borrowed = OSAllocatedUnfairLock(initialState: BorrowedPointer())

    private func takePointer() { borrowed.withLock { $0.take(now: currentMouseLocation()) } }

    /// Puts the pointer back where the user had it, without holding anything up: when the screen has come to rest
    /// (`screenIsAtRest`), or a little later where nobody looks at the screen.
    private func givePointerBack(from point: CGPoint) {
        let number = borrowed.withLock { $0.leave(at: point) }
        DispatchQueue.global(qos: .userInitiated).asyncAfter(deadline: .now() + BorrowedPointer.latest) { [self] in
            borrowed.withLock { if let home = $0.giveBack(number, now: currentMouseLocation()) { warpRestorePhysicalCursor(to: home) } }
        }
    }

    /// The app has dealt with the last click, so the pointer can go home. `broughtMore`: the click brought up controls that
    /// may only be there while the pointer is over them.
    func screenIsAtRest(broughtMore: Bool = false) {
        if broughtMore { return borrowed.withLock { $0.keep() } }
        borrowed.withLock { if let home = $0.giveBack(now: currentMouseLocation()) { warpRestorePhysicalCursor(to: home) } }
    }

    /// Moves the pointer to `point` and leaves it there, for what only shows under it. The next click takes it home.
    public func hover(at point: CGPoint) {
        takePointer()
        glideMouse(to: point, durationMs: 35)
        _ = borrowed.withLock { $0.leave(at: point, stays: true) }
    }

    public func click(at point: CGPoint, clickCount: Int = 1, rightButton: Bool = false) {
        let downType: CGEventType = rightButton ? .rightMouseDown : .leftMouseDown
        let upType: CGEventType = rightButton ? .rightMouseUp : .leftMouseUp
        let button: CGMouseButton = rightButton ? .right : .left

        takePointer()
        defer { givePointerBack(from: point) }
        glideMouse(to: point, durationMs: 10)
        usleep(2_000)

        for n in 1...max(1, clickCount) {
            recordSyntheticPoint(point)
            if let down = CGEvent(mouseEventSource: cachedEventSource, mouseType: downType, mouseCursorPosition: point, mouseButton: button),
               let up = CGEvent(mouseEventSource: cachedEventSource, mouseType: upType, mouseCursorPosition: point, mouseButton: button) {
                down.flags = []
                up.flags = []
                down.setIntegerValueField(.mouseEventClickState, value: Int64(n))
                up.setIntegerValueField(.mouseEventClickState, value: Int64(n))
                tagAndPost(down)
                usleep(12_000)
                tagAndPost(up)
                if n < clickCount { usleep(14_000) }
            }
        }
    }

    /// Smoothly restores the physical OS pointer via `CGWarpMouseCursorPosition` (suppresses extraneous
    /// hover-exit events and prevents false human-override preemption).
    private func warpRestorePhysicalCursor(to point: CGPoint) {
        recordSyntheticPoint(point)
        CGWarpMouseCursorPosition(point)
        CGAssociateMouseAndMouseCursorPosition(boolean_t(1))
    }

    /// Background Mode non-hijacking click: NEVER calls `glideMouse` on the user's physical mouse.
    /// Animates only Jarvis's HUD cursor, fires a snappy 12 ms click at `point`, waits 10 ms post-up
    /// so target apps register the click, and smoothly restores the physical pointer via `CGWarpMouseCursorPosition`.
    public func clickPreservingCursor(at point: CGPoint, clickCount: Int = 1, rightButton: Bool = false) {
        let savedCursor = currentMouseLocation()
        let downType: CGEventType = rightButton ? .rightMouseDown : .leftMouseDown
        let upType: CGEventType = rightButton ? .rightMouseUp : .leftMouseUp
        let button: CGMouseButton = rightButton ? .right : .left

        onCursorGlideFrame?(point)
        moveMouse(to: point)
        usleep(2_000)
        for n in 1...max(1, clickCount) {
            recordSyntheticPoint(point)
            if let down = CGEvent(mouseEventSource: cachedEventSource, mouseType: downType, mouseCursorPosition: point, mouseButton: button),
               let up = CGEvent(mouseEventSource: cachedEventSource, mouseType: upType, mouseCursorPosition: point, mouseButton: button) {
                down.flags = []
                up.flags = []
                down.setIntegerValueField(.mouseEventClickState, value: Int64(n))
                up.setIntegerValueField(.mouseEventClickState, value: Int64(n))
                tagAndPost(down)
                usleep(12_000)
                tagAndPost(up)
                if n < clickCount { usleep(14_000) }
            }
        }
        usleep(10_000)
        warpRestorePhysicalCursor(to: savedCursor)
    }

    /// Background Mode non-hijacking hover: animates Jarvis's custom HUD cursor and triggers hover at `point`
    /// without gliding the user's OS mouse. Pass `restoreCursor: false` to keep the pointer parked over
    /// hover-revealed controls until the next screenshot turn.
    public func hoverPreservingCursor(at point: CGPoint, restoreCursor: Bool = true) {
        let savedCursor = restoreCursor ? currentMouseLocation() : nil
        onCursorGlideFrame?(point)
        moveMouse(to: point)
        usleep(Self.hoverPreservingCursorDelayUs)
        if let savedCursor {
            warpRestorePhysicalCursor(to: savedCursor)
        }
    }

    /// C4: Reliable HTML5/Canvas/Game drag (Chess.com, Figma, native macOS):
    /// sets clickState=1 & pressure=1.0, holds 45 ms on mouseDown before moving, stamps per-step
    /// deltaX/deltaY on `.leftMouseDragged`, and holds 35 ms at `end` before `.leftMouseUp`.
    public func drag(from start: CGPoint, to end: CGPoint) {
        takePointer()
        defer { givePointerBack(from: end) }
        glideMouse(to: start, durationMs: 80)
        usleep(18_000)
        recordSyntheticPoint(start)
        if let down = CGEvent(mouseEventSource: cachedEventSource, mouseType: .leftMouseDown, mouseCursorPosition: start, mouseButton: .left) {
            down.flags = []
            down.setIntegerValueField(.mouseEventClickState, value: 1)
            down.setDoubleValueField(.mouseEventPressure, value: 1.0)
            tagAndPost(down)
        }
        usleep(45_000)

        let steps = 14
        var prev = start
        for i in 1...steps {
            let t = CGFloat(i) / CGFloat(steps)
            let p = CGPoint(x: start.x + (end.x - start.x) * t, y: start.y + (end.y - start.y) * t)
            recordSyntheticPoint(p)
            if let dragEv = CGEvent(mouseEventSource: cachedEventSource, mouseType: .leftMouseDragged, mouseCursorPosition: p, mouseButton: .left) {
                dragEv.flags = []
                dragEv.setIntegerValueField(.mouseEventDeltaX, value: Int64((p.x - prev.x).rounded()))
                dragEv.setIntegerValueField(.mouseEventDeltaY, value: Int64((p.y - prev.y).rounded()))
                dragEv.setDoubleValueField(.mouseEventPressure, value: 1.0)
                tagAndPost(dragEv)
            }
            prev = p
            onCursorGlideFrame?(p)
            usleep(12_000)
        }
        usleep(35_000)
        if let up = CGEvent(mouseEventSource: cachedEventSource, mouseType: .leftMouseUp, mouseCursorPosition: end, mouseButton: .left) {
            up.flags = []
            up.setIntegerValueField(.mouseEventClickState, value: 1)
            tagAndPost(up)
        }
    }

    /// Background Mode drag: HTML5/canvas-safe drag without gliding physical cursor, restoring via `CGWarpMouseCursorPosition`.
    public func dragPreservingCursor(from start: CGPoint, to end: CGPoint) {
        let savedCursor = currentMouseLocation()
        onCursorGlideFrame?(start)
        moveMouse(to: start)
        usleep(14_000)
        recordSyntheticPoint(start)
        if let down = CGEvent(mouseEventSource: cachedEventSource, mouseType: .leftMouseDown, mouseCursorPosition: start, mouseButton: .left) {
            down.flags = []
            down.setIntegerValueField(.mouseEventClickState, value: 1)
            down.setDoubleValueField(.mouseEventPressure, value: 1.0)
            tagAndPost(down)
        }
        usleep(45_000)

        let steps = 14
        var prev = start
        for i in 1...steps {
            let t = CGFloat(i) / CGFloat(steps)
            let p = CGPoint(x: start.x + (end.x - start.x) * t, y: start.y + (end.y - start.y) * t)
            recordSyntheticPoint(p)
            if let dragEv = CGEvent(mouseEventSource: cachedEventSource, mouseType: .leftMouseDragged, mouseCursorPosition: p, mouseButton: .left) {
                dragEv.flags = []
                dragEv.setIntegerValueField(.mouseEventDeltaX, value: Int64((p.x - prev.x).rounded()))
                dragEv.setIntegerValueField(.mouseEventDeltaY, value: Int64((p.y - prev.y).rounded()))
                dragEv.setDoubleValueField(.mouseEventPressure, value: 1.0)
                tagAndPost(dragEv)
            }
            prev = p
            onCursorGlideFrame?(p)
            usleep(12_000)
        }
        usleep(35_000)
        if let up = CGEvent(mouseEventSource: cachedEventSource, mouseType: .leftMouseUp, mouseCursorPosition: end, mouseButton: .left) {
            up.flags = []
            up.setIntegerValueField(.mouseEventClickState, value: 1)
            tagAndPost(up)
        }
        usleep(25_000)
        warpRestorePhysicalCursor(to: savedCursor)
    }

    public func scroll(deltaY: Int32, deltaX: Int32 = 0, at point: CGPoint? = nil, preserveCursor: Bool = false) {
        guard deltaY != 0 || deltaX != 0 else { return }
        // Route through stepped `scrollSmooth` (~28 px per line tick) instead of a single giant discrete `.line`
        // event so Chromium, Electron, and native scroll views respond smoothly and predictably.
        let pixelsPerLine: Int64 = 28
        let totalY = Int32(clamping: Int64(deltaY) * pixelsPerLine)
        let totalX = Int32(clamping: Int64(deltaX) * pixelsPerLine)
        let mag = max(abs(Int(deltaY)), abs(Int(deltaX)))
        let steps = min(8, max(3, mag))
        let stepDelayUs: useconds_t = mag >= 10 ? 9_000 : 11_000
        scrollSmooth(
            totalPixelsY: totalY,
            steps: steps,
            stepDelayUs: stepDelayUs,
            at: point,
            preserveCursor: preserveCursor,
            totalPixelsX: totalX
        )
    }

    /// Silky trackpad-style ease-out pixel scroll burst (~45–110 ms) for instant live voice scrolling
    /// (front-loaded so motion starts on millisecond 0 and glides smoothly without blocking MainActor).
    /// When `point` is supplied (e.g. cursor parked on the menu bar/Dock), temporarily scrolls there and restores the pointer.
    public func scrollSmooth(
        totalPixelsY: Int32,
        steps: Int = 6,
        stepDelayUs: useconds_t = 11_000,
        at point: CGPoint? = nil,
        preserveCursor: Bool = true,
        totalPixelsX: Int32 = 0
    ) {
        let savedCursor: CGPoint?
        if let point {
            if preserveCursor {
                savedCursor = currentMouseLocation()
                onCursorGlideFrame?(point)
                moveMouse(to: point)
                usleep(8_000)
            } else {
                savedCursor = nil
                takePointer()
                glideMouse(to: point, durationMs: 38)
                usleep(8_000)
            }
        } else {
            savedCursor = nil
        }
        defer {
            if let savedCursor {
                usleep(12_000)
                warpRestorePhysicalCursor(to: savedCursor)
            } else if let point {
                givePointerBack(from: point)
            }
        }
        let count = max(1, steps)
        let denom = Double(count * (count + 1)) / 2.0
        var remainingY = totalPixelsY
        var remainingX = totalPixelsX
        for i in 0..<count {
            let chunkY: Int32
            let chunkX: Int32
            if i == count - 1 {
                chunkY = remainingY
                chunkX = remainingX
            } else {
                let weight = Double(count - i) / denom
                chunkY = Int32((Double(totalPixelsY) * weight).rounded())
                chunkX = Int32((Double(totalPixelsX) * weight).rounded())
                remainingY &-= chunkY
                remainingX &-= chunkX
            }
            if chunkY != 0 || chunkX != 0 {
                if let scrollEv = CGEvent(scrollWheelEvent2Source: cachedEventSource, units: .pixel, wheelCount: 2, wheel1: chunkY, wheel2: chunkX, wheel3: 0) {
                    scrollEv.flags = []
                    tagAndPost(scrollEv)
                }
            }
            if i < count - 1 {
                usleep(stepDelayUs)
            }
        }
    }

    // MARK: - Keyboard Actions (Draft.js / React & Native macOS Safe)

    /// Splits `text` into UTF-16 code-unit chunks of at most `maxUnits` WITHOUT ever splitting a surrogate pair
    /// (keeping emoji and supplementary Unicode characters intact across `keyboardSetUnicodeString` events).
    public static func utf16SafeChunks(_ text: String, maxUnits: Int = 20) -> [[UInt16]] {
        let utf16 = Array(text.utf16)
        guard !utf16.isEmpty else { return [] }
        let cap = max(2, maxUnits)
        var chunks: [[UInt16]] = []
        var offset = 0
        while offset < utf16.count {
            var end = min(offset + cap, utf16.count)
            if end < utf16.count && end > offset {
                let lastUnit = utf16[end - 1]
                // High surrogate (0xD800...0xDBFF) must stay paired with its trailing low surrogate
                if lastUnit >= 0xD800 && lastUnit <= 0xDBFF {
                    end -= 1
                    if end == offset {
                        end = min(offset + 2, utf16.count)
                    }
                }
            }
            chunks.append(Array(utf16[offset..<end]))
            offset = end
        }
        return chunks
    }

    /// Snapshots lightweight, materialized pasteboard items while skipping lazy/promised items, redundant
    /// TIFF representations (when PNG exists), heavy media types, and items exceeding 5 MB.
    private static func snapshotPasteboardSafely(_ pb: NSPasteboard) -> [[(NSPasteboard.PasteboardType, Data)]] {
        guard let items = pb.pasteboardItems, !items.isEmpty else { return [] }
        let maxBytes = maxClipboardSnapshotBytes
        let skippedHeavyTypes: Set<String> = [
            "public.movie", "public.audio", "public.mpeg-4", "com.apple.quicktime-movie"
        ]
        var totalBytes = 0
        var saved: [[(NSPasteboard.PasteboardType, Data)]] = []
        saved.reserveCapacity(min(items.count, 16))

        for item in items.prefix(16) {
            guard totalBytes < maxBytes else { break }
            let types = item.types
            let lowerTypes = Set(types.map { $0.rawValue.lowercased() })
            // Never trigger synchronous fulfillment of lazy/promised pasteboard items.
            if lowerTypes.contains(where: { $0.contains("promise") }) {
                continue
            }
            let hasPNG = lowerTypes.contains("public.png")
            var pairs: [(NSPasteboard.PasteboardType, Data)] = []
            var itemBytes = 0
            var itemTooLarge = false
            for type in types {
                let low = type.rawValue.lowercased()
                if hasPNG && low == "public.tiff" { continue }
                if skippedHeavyTypes.contains(low) { continue }
                if low.contains("concealedtype") || low.contains("transienttype") || low.contains("autogeneratedtype") {
                    continue
                }
                guard let data = item.data(forType: type) else { continue }
                if data.count > maxBytes || itemBytes + data.count > maxBytes || totalBytes + itemBytes + data.count > maxBytes {
                    itemTooLarge = true
                    break
                }
                itemBytes += data.count
                pairs.append((type, data))
            }
            if !itemTooLarge && !pairs.isEmpty {
                totalBytes += itemBytes
                saved.append(pairs)
            }
        }
        return saved
    }

    /// Pasteboard-preserving Cmd+V fast path for text that `isPasted`; waits ~30 ms synchronously
    /// for `Cmd+V` dispatch and restores the user's prior pasteboard asynchronously after 180 ms via a
    /// lock-protected, `changeCount`-guarded, cancellable token (preserving the original snapshot across rapid back-to-back pastes).
    private func pastePreservingClipboard(_ text: String) -> Bool {
        let pb = NSPasteboard.general
        let initialChangeCount = pb.changeCount
        let isOwnPending = clipboardRestore.isOurPendingPaste(changeCount: initialChangeCount)
        if !isOwnPending && SystemToolsEngine.isPasteboardConcealed(pb.types ?? []) {
            return false
        }
        let transientItem = NSPasteboardItem()
        guard transientItem.setString(text, forType: .string) else { return false }
        _ = transientItem.setData(Data(), forType: NSPasteboard.PasteboardType("org.nspasteboard.TransientType"))

        let token = clipboardRestore.beginPaste(currentChangeCount: initialChangeCount) {
            Self.snapshotPasteboardSafely(pb)
        }
        pb.clearContents()
        guard pb.writeObjects([transientItem]) else {
            clipboardRestore.scheduleRestore(token: token, expectedChangeCount: pb.changeCount, delaySeconds: 0)
            return false
        }
        let expectedChangeCount = pb.changeCount

        usleep(12_000)
        let ok = pressHotkey(["cmd", "v"])
        usleep(30_000)
        clipboardRestore.scheduleRestore(
            token: token,
            expectedChangeCount: expectedChangeCount,
            delaySeconds: Double(Self.clipboardRestoreDelayUs) / 1_000_000.0
        )
        return ok
    }

    /// C6: Replace the currently selected text cleanly via pasteboard-preserving `Cmd+V` (or unicode typing fallback
    /// if a concealed password manager pasteboard item is active). Refuses execution during Secure Input.
    @discardableResult
    public func pasteReplacingSelection(_ text: String) -> Bool {
        guard !text.isEmpty, !isSecureInputActive(), !text.contains("\0") else { return false }
        if !PrivacyRedactor.containsSecret(text), pastePreservingClipboard(text) {
            return true
        }
        typeText(text)
        return true
    }

    /// Text of several lines is pasted, because editors add indents, bullets and closing brackets of their own to typed
    /// lines. In a terminal every line would run either way, so it is typed there as before.
    static func isPasted(_ text: String, into app: String) -> Bool {
        text.count > inlineTypingMaxLength || !SafetyGate.isTerminalOrScriptingApp(app) && text.trimmingCharacters(in: .whitespacesAndNewlines).contains(where: \.isNewline)
    }

    /// The keyboard is in the address bar or a search field of this browser. A page can have the name of an AI in its title and
    /// be no chat with it ("claude - Google Search").
    private static func isSearching(in pid: pid_t) -> Bool {
        if AddressBar.hasKeyboard(pid) { return true }
        guard let field = AccessibilityEngine.shared.focusedTextInputState(privacyShieldEnabled: false) else { return false }
        return field.isSearchField || field.isComboBox || OutboundSendPolicy.field(label: field.label, isSearchField: false) != .message
    }

    /// What goes into one key event each. A text field takes many characters at once. An app that reads the keys by itself
    /// takes only the first one of each event, so there every character is a key of its own.
    static func pieces(of line: String, upTo most: Int, readsKeys: Bool) -> [[UInt16]] {
        readsKeys ? line.map { Array(String($0).utf16) } : utf16SafeChunks(line, maxUnits: line.unicodeScalars.contains { !$0.isASCII } ? min(most, 6) : most)
    }

    /// `keyByKey`: what has the keyboard is known to read every key by itself.
    public func typeText(_ text: String, isMessagingContext: Bool = false, keyByKey: Bool = false) {
        guard !text.isEmpty else { return }

        // Fast pasteboard-preserving Cmd+V path for long or several lines of safe text when Secure Input is inactive
        if !keyByKey, Self.isPasted(text, into: NSWorkspace.shared.frontmostApplication?.localizedName ?? ""),
           !isSecureInputActive(),
           !text.contains("\0"),
           !PrivacyRedactor.containsSecret(text),
           pastePreservingClipboard(text) {
            return
        }

        // Split on newlines and send real Return (or Shift+Return in native or browser-hosted chat/mail apps)
        // so web editors (X/Draft.js, Slack, WhatsApp Web, Discord Web, Notion) never drop line breaks
        // or prematurely send messages.
        let normalized = text.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n")
        let lines = normalized.split(separator: "\n", omittingEmptySubsequences: false)
        let useShiftReturn: Bool
        if lines.count > 1 {
            if isMessagingContext {
                useShiftReturn = true
            } else {
                let frontApp = NSWorkspace.shared.frontmostApplication
                let frontName = frontApp?.localizedName
                if Self.shouldUseShiftReturnForNewline(frontmostAppName: frontName) {
                    useShiftReturn = true
                } else if let frontName,
                          SafetyGate.isBrowserApp(frontName),
                          let pid = frontApp?.processIdentifier,
                          pid > 0 {
                    let windowTitle = AccessibilityEngine.shared.focusedWindowHint(for: pid)?.title
                    useShiftReturn = Self.shouldUseShiftReturnForNewline(
                        frontmostAppName: frontName,
                        windowTitle: windowTitle
                    ) && (SafetyGate.isMessagingContext(app: frontName, windowTitle: windowTitle ?? "") || !Self.isSearching(in: pid))
                } else {
                    useShiftReturn = false
                }
            }
        } else {
            useShiftReturn = false
        }
        let src = cachedEventSource ?? CGEventSource(stateID: .hidSystemState)
        let frontLow = (NSWorkspace.shared.frontmostApplication?.localizedName ?? "").lowercased()
        let isConservativeApp = Self.conservativeTypingApps.contains(frontLow)
        let chunkCap = isConservativeApp ? 8 : 16
        let postDownUs: useconds_t = isConservativeApp ? 3_500 : 2_000
        let interChunkUs: useconds_t = isConservativeApp ? 5_000 : 3_000
        let readsKeys = keyByKey || AccessibilityEngine.shared.keyboardReadsSingleKeys()

        for (lineIdx, lineSub) in lines.enumerated() {
            if !lineSub.isEmpty {
                for chunk in Self.pieces(of: String(lineSub), upTo: chunkCap, readsKeys: readsKeys) {
                    var slice = chunk
                    if let down = CGEvent(keyboardEventSource: src, virtualKey: 0, keyDown: true),
                       let up = CGEvent(keyboardEventSource: src, virtualKey: 0, keyDown: false) {
                        down.flags = []
                        up.flags = []
                        down.keyboardSetUnicodeString(stringLength: slice.count, unicodeString: &slice)
                        up.keyboardSetUnicodeString(stringLength: slice.count, unicodeString: &slice)
                        tagAndPost(down)
                        usleep(postDownUs)
                        tagAndPost(up)
                    }
                    usleep(interChunkUs)
                }
            }
            if lineIdx < lines.count - 1 {
                if useShiftReturn {
                    _ = pressKey("return", modifiers: ["shift"])
                } else {
                    _ = pressKey("return")
                }
                usleep(20_000)
            }
        }
    }

    /// Parses hotkey chord arrays / strings cleanly, preserving literal `"+"` keys in chords like `"cmd++"` or `"cmd+shift++"`.
    public static func parseChordTokens(_ keys: [String]) -> [String] {
        var out: [String] = []
        for raw in keys {
            let token = raw.trimmingCharacters(in: .whitespaces)
            guard !token.isEmpty else { continue }
            if token == "+" {
                out.append("+")
            } else if token.hasSuffix("++") {
                let prefix = String(token.dropLast(2))
                if !prefix.isEmpty {
                    out.append(contentsOf: prefix.split(separator: "+").map { String($0).trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty })
                }
                out.append("+")
            } else if token.contains("+") && token.count > 1 {
                out.append(contentsOf: token.split(separator: "+").map { String($0).trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty })
            } else {
                out.append(token)
            }
        }
        return out
    }

    @discardableResult
    public func pressKey(_ keyName: String, modifiers: [String] = []) -> Bool {
        // Support combined chord strings like "cmd+a" or "cmd++" if a model passes them into `key`
        let trimmedKey = keyName.trimmingCharacters(in: .whitespaces)
        if modifiers.isEmpty && trimmedKey.contains("+") && trimmedKey.count > 1 {
            return pressHotkey([trimmedKey])
        }

        let keyLow = trimmedKey.lowercased()
        guard let code = Self.keyCode(for: keyLow) else { return false }

        var flags: CGEventFlags = []
        var modEntries: [(code: CGKeyCode, flag: CGEventFlags)] = []
        for m in modifiers {
            switch m.lowercased().trimmingCharacters(in: .whitespaces) {
            case "cmd", "command", "meta", "super", "⌘":
                if !flags.contains(.maskCommand) {
                    flags.insert(.maskCommand)
                    modEntries.append((CGKeyCode(kVK_Command), .maskCommand))
                }
            case "shift", "⇧":
                if !flags.contains(.maskShift) {
                    flags.insert(.maskShift)
                    modEntries.append((CGKeyCode(kVK_Shift), .maskShift))
                }
            case "alt", "opt", "option", "⌥":
                if !flags.contains(.maskAlternate) {
                    flags.insert(.maskAlternate)
                    modEntries.append((CGKeyCode(kVK_Option), .maskAlternate))
                }
            case "ctrl", "control", "⌃":
                if !flags.contains(.maskControl) {
                    flags.insert(.maskControl)
                    modEntries.append((CGKeyCode(kVK_Control), .maskControl))
                }
            default:
                break
            }
        }

        // Literal "+" / "plus" requires Shift on ANSI keyboards (`Shift + =`)
        if (keyLow == "+" || keyLow == "plus") && !flags.contains(.maskShift) {
            flags.insert(.maskShift)
            modEntries.append((CGKeyCode(kVK_Shift), .maskShift))
        }

        let src = cachedEventSource ?? CGEventSource(stateID: .hidSystemState)
        // Emit proper `.flagsChanged` events for modifier transitions so Chromium / Electron / native apps
        // track modifier state cleanly without stuck flags!
        var activeFlags: CGEventFlags = []
        for entry in modEntries {
            activeFlags.insert(entry.flag)
            if let modDown = CGEvent(keyboardEventSource: src, virtualKey: entry.code, keyDown: true) {
                modDown.type = .flagsChanged
                modDown.flags = activeFlags
                tagAndPost(modDown)
            }
        }
        if !modEntries.isEmpty { usleep(4_000) }

        let holdUs: useconds_t = 12_000
        if let down = CGEvent(keyboardEventSource: src, virtualKey: code, keyDown: true),
           let up = CGEvent(keyboardEventSource: src, virtualKey: code, keyDown: false) {
            let sent = flags.union(Self.keyboardFlags(for: code))
            down.flags = sent
            up.flags = sent
            tagAndPost(down)
            usleep(holdUs)
            tagAndPost(up)
        }

        if !modEntries.isEmpty {
            usleep(4_000)
            for entry in modEntries.reversed() {
                activeFlags.remove(entry.flag)
                if let modUp = CGEvent(keyboardEventSource: src, virtualKey: entry.code, keyDown: false) {
                    modUp.type = .flagsChanged
                    modUp.flags = activeFlags
                    tagAndPost(modUp)
                }
            }
        }
        return true
    }

    /// What a keyboard sends along with these keys by itself. macOS compares it when it looks for one of its own shortcuts:
    /// without it Control-Up opens no Mission Control and Control-Right changes no desktop.
    static func keyboardFlags(for code: CGKeyCode) -> CGEventFlags {
        switch Int(code) {
        case kVK_UpArrow, kVK_DownArrow, kVK_LeftArrow, kVK_RightArrow: [.maskSecondaryFn, .maskNumericPad]
        case kVK_Home, kVK_End, kVK_PageUp, kVK_PageDown, kVK_ForwardDelete, kVK_F1, kVK_F2, kVK_F3, kVK_F4, kVK_F5, kVK_F6,
             kVK_F7, kVK_F8, kVK_F9, kVK_F10, kVK_F11, kVK_F12: .maskSecondaryFn
        default: []
        }
    }

    /// The shortcuts in `keys`, one after the other: "ctrl+x ctrl+s" is two. A modifier behind a finished shortcut begins the
    /// next one, and so does anything behind a shortcut that was written in one piece, as in ["cmd+k", "s"].
    static func shortcuts(in keys: [String]) -> [[String]] {
        func isModifier(_ token: String) -> Bool { modifierTokenSet.contains(token.lowercased()) }
        func isFinished(_ tokens: [String]) -> Bool { tokens.contains(where: isModifier) && !tokens.allSatisfy(isModifier) }
        var all: [[String]] = [], now: [String] = [], isWhole = false
        for piece in keys.flatMap(shortcutPieces) {
            let tokens = parseChordTokens([piece])
            if isFinished(now), isWhole || tokens.contains(where: isModifier) {
                all.append(now)
                now = []
            }
            now += tokens
            isWhole = isFinished(tokens)
        }
        // A modifier on its own at the end belongs to what stands before it: ["cmd", "a", "shift"].
        if let last = all.indices.last, now.allSatisfy(isModifier) { all[last] += now } else if !now.isEmpty { all.append(now) }
        return all
    }

    /// "ctrl+x, ctrl+s" in two. "cmd+page down" and "cmd+," stay whole.
    private static func shortcutPieces(of text: String) -> [String] {
        text.split(whereSeparator: \.isWhitespace).reduce(into: []) { pieces, word in
            let begins = word.dropFirst().firstIndex(of: "+").map { modifierTokenSet.contains(word[..<$0].lowercased()) } ?? false
            guard let last = pieces.last else { return pieces.append(String(word)) }
            guard begins else { return pieces[pieces.count - 1] += " " + word }
            if last.hasSuffix(","), !last.hasSuffix("+,") { pieces[pieces.count - 1].removeLast() }
            pieces.append(String(word))
        }
    }

    /// Several shortcuts are pressed one after the other, as "Cmd-K Cmd-S" is by hand.
    @discardableResult
    public func pressHotkey(_ keys: [String]) -> Bool {
        let shortcuts = Self.shortcuts(in: keys)
        guard shortcuts.count > 1 else { return pressShortcut(shortcuts.first ?? []) }
        for (index, shortcut) in shortcuts.enumerated() {
            if index > 0 { usleep(60_000) }
            guard pressShortcut(shortcut) else { return false }
        }
        return true
    }

    private func pressShortcut(_ keys: [String]) -> Bool {
        let flatKeys = Self.parseChordTokens(keys)
        guard !flatKeys.isEmpty else { return false }
        let mods = flatKeys.filter { Self.modifierTokenSet.contains($0.lowercased()) }
        if let mainKey = flatKeys.last(where: { !Self.modifierTokenSet.contains($0.lowercased()) }) {
            return pressKey(mainKey, modifiers: mods)
        }
        return false
    }

    /// macOS's own window tiling (macOS 15 and later): Globe-Control with an arrow, or with F to fill the screen. It has no keys
    /// for the corners.
    public func pressTilingShortcut(_ layout: WindowArranger.Layout) {
        let key: (code: Int, flags: CGEventFlags)
        switch layout {
        case .left: key = (kVK_LeftArrow, [.maskControl, .maskSecondaryFn, .maskNumericPad])
        case .right: key = (kVK_RightArrow, [.maskControl, .maskSecondaryFn, .maskNumericPad])
        case .top: key = (kVK_UpArrow, [.maskControl, .maskSecondaryFn, .maskNumericPad])
        case .bottom: key = (kVK_DownArrow, [.maskControl, .maskSecondaryFn, .maskNumericPad])
        case .maximize: key = (kVK_ANSI_F, [.maskControl, .maskSecondaryFn])
        case .topLeft, .topRight, .bottomLeft, .bottomRight, .fullScreen: return
        }
        let source = cachedEventSource ?? CGEventSource(stateID: .hidSystemState)
        guard let down = CGEvent(keyboardEventSource: source, virtualKey: CGKeyCode(key.code), keyDown: true),
              let up = CGEvent(keyboardEventSource: source, virtualKey: CGKeyCode(key.code), keyDown: false) else { return }
        down.flags = key.flags
        up.flags = key.flags
        tagAndPost(down)
        usleep(12_000)
        tagAndPost(up)
    }

    /// Native macOS HID system-defined media/hardware keys (<1 ms, zero subprocesses):
    /// `0=soundUp, 1=soundDown, 2=brightnessUp, 3=brightnessDown, 7=mute, 16=playPause, 17=nextTrack, 18=prevTrack`.
    public func postMediaKey(_ keyType: Int32, repeatCount: Int = 1) {
        let count = max(1, min(repeatCount, 6))
        for i in 0..<count {
            let downData1 = (Int(keyType) << 16) | (0xa << 8)
            let upData1 = (Int(keyType) << 16) | (0xb << 8)
            if let down = NSEvent.otherEvent(
                with: .systemDefined,
                location: .zero,
                modifierFlags: NSEvent.ModifierFlags(rawValue: 0xa00),
                timestamp: 0,
                windowNumber: 0,
                context: nil,
                subtype: 8,
                data1: downData1,
                data2: -1
            )?.cgEvent {
                tagAndPost(down)
            }
            usleep(12_000)
            if let up = NSEvent.otherEvent(
                with: .systemDefined,
                location: .zero,
                modifierFlags: NSEvent.ModifierFlags(rawValue: 0xb00),
                timestamp: 0,
                windowNumber: 0,
                context: nil,
                subtype: 8,
                data1: upData1,
                data2: -1
            )?.cgEvent {
                tagAndPost(up)
            }
            if i < count - 1 { usleep(20_000) }
        }
    }

    public func releaseAllModifiers() {
        let src = cachedEventSource ?? CGEventSource(stateID: .hidSystemState)
        let modCodes: [CGKeyCode] = [
            CGKeyCode(kVK_Command), CGKeyCode(kVK_RightCommand),
            CGKeyCode(kVK_Shift), CGKeyCode(kVK_RightShift),
            CGKeyCode(kVK_Option), CGKeyCode(kVK_RightOption),
            CGKeyCode(kVK_Control), CGKeyCode(kVK_RightControl)
        ]
        for code in modCodes {
            if let ev = CGEvent(keyboardEventSource: src, virtualKey: code, keyDown: false) {
                ev.type = .flagsChanged
                ev.flags = []
                tagAndPost(ev)
            }
        }
    }

    private func recordSyntheticPoint(_ pt: CGPoint) {
        let now = CFAbsoluteTimeGetCurrent()
        tapState.withLock { state in
            state.lastSyntheticPoint = pt
            state.lastSyntheticAt = now
        }
    }

    /// Caches virtual keycode lookup per active macOS keyboard input source via `TISCopyCurrentKeyboardLayoutInputSource`
    /// and `UCKeyTranslate`, fixing non-QWERTY layouts (AZERTY `Cmd+A` never hits `Cmd+Q`, QWERTZ `Cmd+Z` works).
    /// All Carbon HIToolbox / TIS API calls run EXCLUSIVELY on the main thread so background hotkey/key threads
    /// (`Task.detached` / `DispatchQueue.global`) never hit macOS 14+ `dispatch_assert_queue_fail` (`SIGTRAP`).
    private final class KeyboardLayoutCache: @unchecked Sendable {
        static let shared = KeyboardLayoutCache()
        private let lock = NSLock()
        private var cachedSourceID: String?
        private var charToKeyCode: [String: CGKeyCode] = [:]
        private var hasLoaded: Bool = false
        private var observer: NSObjectProtocol?

        private init() {
            observer = DistributedNotificationCenter.default().addObserver(
                forName: NSNotification.Name(kTISNotifySelectedKeyboardInputSourceChanged as String),
                object: nil,
                queue: .main
            ) { [weak self] _ in
                self?.refreshOnMain()
            }
            if Thread.isMainThread {
                refreshOnMain()
            } else {
                DispatchQueue.main.async { [weak self] in
                    self?.refreshOnMain()
                }
            }
        }

        private func refreshOnMain() {
            guard Thread.isMainThread else {
                DispatchQueue.main.async { [weak self] in
                    self?.refreshOnMain()
                }
                return
            }
            guard let source = TISCopyCurrentKeyboardLayoutInputSource()?.takeRetainedValue() else {
                return
            }
            let sourceID: String = {
                guard let ptr = TISGetInputSourceProperty(source, kTISPropertyInputSourceID) else { return "" }
                return Unmanaged<CFString>.fromOpaque(ptr).takeUnretainedValue() as String
            }()
            if !sourceID.isEmpty, lock.withLock({ hasLoaded && cachedSourceID == sourceID }) {
                return
            }
            guard let layoutDataPtr = TISGetInputSourceProperty(source, kTISPropertyUnicodeKeyLayoutData) else {
                return
            }
            let cfData = Unmanaged<CFData>.fromOpaque(layoutDataPtr).takeUnretainedValue()
            let table = Self.buildMapOnMain(from: cfData)
            guard !table.isEmpty else { return }
            lock.withLock {
                cachedSourceID = sourceID
                charToKeyCode = table
                hasLoaded = true
            }
        }

        func keyCode(forSingleCharacter ch: String) -> CGKeyCode? {
            let low = ch.lowercased()
            guard low.count == 1 else { return nil }

            let snap: (loaded: Bool, code: CGKeyCode?) = lock.withLock {
                (hasLoaded, charToKeyCode[low])
            }
            if snap.loaded {
                return snap.code
            }
            if Thread.isMainThread {
                refreshOnMain()
                return lock.withLock { charToKeyCode[low] }
            }
            // Never call Carbon TIS off-main-thread; schedule main-thread prime and let caller fall back to ANSI once.
            DispatchQueue.main.async { [weak self] in
                self?.refreshOnMain()
            }
            return nil
        }

        static func buildMapOnMain(from layoutData: CFData) -> [String: CGKeyCode] {
            guard Thread.isMainThread, let rawPtr = CFDataGetBytePtr(layoutData) else { return [:] }
            let layoutPtr = UnsafeRawPointer(rawPtr).assumingMemoryBound(to: UCKeyboardLayout.self)
            let keyboardType = UInt32(LMGetKbdType())
            var map: [String: CGKeyCode] = [:]
            // Scan standard printable virtual keycodes (0...50 covers all letters, digits, punctuation on ANSI/ISO/JIS).
            for code in UInt16(0)...UInt16(50) {
                var deadKeyState: UInt32 = 0
                var chars = [UniChar](repeating: 0, count: 4)
                var actualLen: Int = 0
                let status = UCKeyTranslate(
                    layoutPtr,
                    code,
                    UInt16(kUCKeyActionDisplay),
                    0, // no modifiers (unshifted base layer)
                    keyboardType,
                    OptionBits(kUCKeyTranslateNoDeadKeysBit),
                    &deadKeyState,
                    chars.count,
                    &actualLen,
                    &chars
                )
                if status == noErr && actualLen == 1 {
                    let s = String(utf16CodeUnits: chars, count: 1).lowercased()
                    if map[s] == nil {
                        map[s] = CGKeyCode(code)
                    }
                }
            }
            return map
        }
    }

    public static func keyCode(for name: String) -> CGKeyCode? {
        let trimmed = name.lowercased().trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.count == 1,
           let ch = trimmed.first,
           ch.isASCII,
           (ch.isLetter || ch.isNumber || "-=[];'`\\/,.".contains(ch)),
           let layoutCode = KeyboardLayoutCache.shared.keyCode(forSingleCharacter: trimmed) {
            return layoutCode
        }
        return ansiKeyCode(for: trimmed)
    }

    /// The keys when the text is nothing but keys, such as "Cmd+Left".
    static func keys(_ text: String) -> [String]? {
        let keys = text.split(separator: "+").map { $0.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() }
        guard let last = keys.last, ansiKeyCode(for: last) != nil, keys.dropLast().allSatisfy(modifierTokenSet.contains) else { return nil }
        return keys
    }

    public static func ansiKeyCode(for name: String) -> CGKeyCode? {
        switch name.lowercased().trimmingCharacters(in: .whitespacesAndNewlines) {
        case "return", "enter", "kp_enter": return CGKeyCode(kVK_Return)
        case "tab": return CGKeyCode(kVK_Tab)
        case "space", "spacebar", " ": return CGKeyCode(kVK_Space)
        case "delete", "backspace", "del", "bksp", "back", "back_space": return CGKeyCode(kVK_Delete)
        case "forwarddelete", "forward_delete", "fn+delete": return CGKeyCode(kVK_ForwardDelete)
        case "escape", "esc": return CGKeyCode(kVK_Escape)
        case "up", "uparrow", "arrowup", "arrow_up": return CGKeyCode(kVK_UpArrow)
        case "down", "downarrow", "arrowdown", "arrow_down": return CGKeyCode(kVK_DownArrow)
        case "left", "leftarrow", "arrowleft", "arrow_left": return CGKeyCode(kVK_LeftArrow)
        case "right", "rightarrow", "arrowright", "arrow_right": return CGKeyCode(kVK_RightArrow)
        case "home": return CGKeyCode(kVK_Home)
        case "end": return CGKeyCode(kVK_End)
        case "pageup", "page_up": return CGKeyCode(kVK_PageUp)
        case "pagedown", "page_down": return CGKeyCode(kVK_PageDown)
        case "a": return CGKeyCode(kVK_ANSI_A)
        case "b": return CGKeyCode(kVK_ANSI_B)
        case "c": return CGKeyCode(kVK_ANSI_C)
        case "d": return CGKeyCode(kVK_ANSI_D)
        case "e": return CGKeyCode(kVK_ANSI_E)
        case "f": return CGKeyCode(kVK_ANSI_F)
        case "g": return CGKeyCode(kVK_ANSI_G)
        case "h": return CGKeyCode(kVK_ANSI_H)
        case "i": return CGKeyCode(kVK_ANSI_I)
        case "j": return CGKeyCode(kVK_ANSI_J)
        case "k": return CGKeyCode(kVK_ANSI_K)
        case "l": return CGKeyCode(kVK_ANSI_L)
        case "m": return CGKeyCode(kVK_ANSI_M)
        case "n": return CGKeyCode(kVK_ANSI_N)
        case "o": return CGKeyCode(kVK_ANSI_O)
        case "p": return CGKeyCode(kVK_ANSI_P)
        case "q": return CGKeyCode(kVK_ANSI_Q)
        case "r": return CGKeyCode(kVK_ANSI_R)
        case "s": return CGKeyCode(kVK_ANSI_S)
        case "t": return CGKeyCode(kVK_ANSI_T)
        case "u": return CGKeyCode(kVK_ANSI_U)
        case "v": return CGKeyCode(kVK_ANSI_V)
        case "w": return CGKeyCode(kVK_ANSI_W)
        case "x": return CGKeyCode(kVK_ANSI_X)
        case "y": return CGKeyCode(kVK_ANSI_Y)
        case "z": return CGKeyCode(kVK_ANSI_Z)
        case "0": return CGKeyCode(kVK_ANSI_0)
        case "1": return CGKeyCode(kVK_ANSI_1)
        case "2": return CGKeyCode(kVK_ANSI_2)
        case "3": return CGKeyCode(kVK_ANSI_3)
        case "4": return CGKeyCode(kVK_ANSI_4)
        case "5": return CGKeyCode(kVK_ANSI_5)
        case "6": return CGKeyCode(kVK_ANSI_6)
        case "7": return CGKeyCode(kVK_ANSI_7)
        case "8": return CGKeyCode(kVK_ANSI_8)
        case "9": return CGKeyCode(kVK_ANSI_9)
        case "-", "minus": return CGKeyCode(kVK_ANSI_Minus)
        case "=", "equal", "plus", "+": return CGKeyCode(kVK_ANSI_Equal)
        case "[", "leftbracket": return CGKeyCode(kVK_ANSI_LeftBracket)
        case "]", "rightbracket": return CGKeyCode(kVK_ANSI_RightBracket)
        case ";", "semicolon": return CGKeyCode(kVK_ANSI_Semicolon)
        case "'", "quote", "apostrophe": return CGKeyCode(kVK_ANSI_Quote)
        case "`", "grave", "backtick": return CGKeyCode(kVK_ANSI_Grave)
        case "\\", "backslash": return CGKeyCode(kVK_ANSI_Backslash)
        case "/", "slash": return CGKeyCode(kVK_ANSI_Slash)
        case ".", "period": return CGKeyCode(kVK_ANSI_Period)
        case ",", "comma": return CGKeyCode(kVK_ANSI_Comma)
        case "f1": return CGKeyCode(kVK_F1)
        case "f2": return CGKeyCode(kVK_F2)
        case "f3": return CGKeyCode(kVK_F3)
        case "f4": return CGKeyCode(kVK_F4)
        case "f5": return CGKeyCode(kVK_F5)
        case "f6": return CGKeyCode(kVK_F6)
        case "f7": return CGKeyCode(kVK_F7)
        case "f8": return CGKeyCode(kVK_F8)
        case "f9": return CGKeyCode(kVK_F9)
        case "f10": return CGKeyCode(kVK_F10)
        case "f11": return CGKeyCode(kVK_F11)
        case "f12": return CGKeyCode(kVK_F12)
        default: return nil
        }
    }
}
