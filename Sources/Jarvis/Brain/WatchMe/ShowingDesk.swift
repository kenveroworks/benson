import AppKit
import Foundation

/// Benson is watching the user do a task: how many steps it has noted, and whether it looks away for the moment.
struct ShowingSign: Equatable, Sendable {
    var steps = 0
    var isPaused = false

    /// What the bar says all the while.
    var text: String {
        if isPaused { return "Not watching" }
        return steps == 0 ? "Watching you" : steps == 1 ? "Watching, 1 step" : "Watching, \(steps) steps"
    }
}

/// "Watch me do this": the user does a task, Benson notes the steps, and the model makes a skill of them. It watches only after the
/// user has asked for it, shows all the time that it does, and the user reads the notes before anything leaves the Mac.
@MainActor
final class ShowingDesk {
    static let shared = ShowingDesk()

    private var showing: Showing?
    /// What the user said to start it.
    private var began = ""

    // Replaced in tests.
    var makeScreen: @MainActor () -> any ShownScreen = { MacShownScreen() }
    /// Starts to listen to the hands. False when macOS does not let Benson.
    var watchHands: @MainActor (@escaping HandWatch.Taker) -> Bool = { InputInjector.shared.watchHands($0) }
    var leaveHands: @MainActor () -> Void = { HandWatch.shared.end() }
    /// The mouse or the keyboard was for Benson itself. Asked at once: its bar may be gone a moment later.
    var isForBenson: @MainActor (HandMove) -> Bool = { move in
        switch move.kind {
        case .typed, .keys: StatusPillController.shared.isTypedIn
        case .press, .rightPress, .drag: OwnWindows.isUnder(move.at)
        case .scroll: false
        }
    }
    var confirm: @MainActor (SafetyRisk) async -> Bool = { await SafetyGate.shared.requestVerbalConfirmation(for: $0) }
    var keepListening: @MainActor () -> Void = { WakeAndSTTManager.shared.openMicUsed() }
    var skills = SkillAssistant.shared
    /// Hands the notes over to the model: a command of the user's.
    var learn: @MainActor (String) -> Void = { JarvisOrchestrator.shared.handleUserCommand($0) }

    init() {}

    var isOn: Bool { showing != nil }

    /// The user's words while Benson watches: an order about the watching or a remark about the task, never a command.
    func take(_ said: String) {
        guard let showing else { return }
        let state = AppState.shared
        keepListening()
        if let order = ShowingOrders.read(said, wakeWord: state.wakeWord) {
            tell(order)
        } else if !showing.isPaused {
            showing.say(WakeAndSTTManager.stripLeadingWakeWord(in: said, wakeWord: state.wakeWord) ?? said)
            state.showBarNote("Noted")
        }
    }

    /// Begins to watch. What Benson says about it.
    func begin(_ said: String) -> String {
        guard skills.store.isOn() else { return SkillAssistant.off }
        guard !isOn else { return "I'm watching already." }
        guard !skills.store.isFull else { return "You have \(SkillStore.maxSkills) skills, the most I can keep. Delete one first." }
        let task = ShownTask(screen: makeScreen(), now: { Int(ProcessInfo.processInfo.systemUptime * 1000) })
        let hears = watchHands { [weak self] move in
            guard let self, !self.isForBenson(move) else { return }
            self.showing?.take(move)
        }
        guard hears else { return "I can't see your mouse and keyboard. Allow Accessibility for \(AssistantName.current) in System Settings, then try again." }
        let state = AppState.shared
        showing = Showing(task, changed: { [weak self] in self?.show(steps: $0) }, forgotten: { [weak self] in self?.tell(.done) })
        began = said
        skills.stopTalking()
        skills.isBeingShown = true
        state.showing = ShowingSign()
        Tips.shared.wasUsed(.watch)
        state.isSessionAwake = true
        keepListening()
        state.appendLog("Watching the user do a task.")
        return "I'm watching. Do it as you always do, tell me what matters, and say \u{201C}done\u{201D} at the end."
    }

    private func show(steps: Int) {
        guard isOn else { return }
        // Whoever works for minutes without a word still wants "done" to be heard.
        keepListening()
        AppState.shared.showing?.steps = steps
    }

    private func say(_ reply: String) {
        AppState.shared.appendLog("Jarvis: \(reply)")
        AppState.shared.showReply(reply)
    }

    /// One of the buttons on the bar, or the same in words.
    func tell(_ order: ShowingOrder) {
        guard let showing else { return }
        switch order {
        case .pause, .goOn:
            showing.isPaused = order == .pause
            AppState.shared.showing?.isPaused = showing.isPaused
        case .done: Task { await finish() }
        case .drop:
            Task { if await end() != nil { say("OK, I threw the notes away.") } }
        case .again:
            Task {
                guard await end() != nil else { return }
                let reply = begin(began)
                say(isOn ? "OK, from the beginning. I'm watching." : reply)
            }
        }
    }

    /// Benson no longer watches. Nil when it did not.
    private func end() async -> ShownTask? {
        guard let showing else { return nil }
        self.showing = nil
        skills.isBeingShown = false
        leaveHands()
        let shown = await showing.end()
        AppState.shared.showing = nil
        return shown
    }

    private func finish() async {
        guard let shown = await end() else { return }
        let words = began
        AppState.shared.appendLog("Watched \(shown.count) steps.")
        guard shown.count > 0 else { return say("I didn't see you do anything, so there is nothing to learn.") }
        let notes = shown.inWords()
        var risk = SafetyRisk(
            reason: "This is what I noted. It goes to your AI model, which makes a skill of it. Then the notes are deleted.",
            summary: "Learn this task?", preview: notes, fullPayload: notes, ignoresGlobalToggle: true
        )
        (risk.goes, risk.stays) = ("Learn it", "Throw away")
        guard await confirm(risk) else { return say("OK, I threw the notes away.") }
        skills.learn(shown, began: words)
        Task { [skills] in
            try? await Task.sleep(for: .seconds(SkillAssistant.lessonSeconds + 5))
            skills.dropOldLesson()
        }
        learn(SkillAssistant.learnCommand)
    }

    /// Goes with words that may ask for it in a way Benson does not know for sure.
    func note(for words: String) -> String? {
        !isOn && skills.store.isOn() && !skills.hasLesson && ShowingOrders.mayStart(words, wakeWord: AppState.shared.wakeWord) ? SkillAssistant.watchNote : nil
    }
}

/// The screen of this Mac, for the notes.
struct MacShownScreen: ShownScreen {
    private static let wordsWaitMs = 1_500
    private static let wordsReach: CGFloat = 8
    private static let containers: Set<String> = [
        "AXApplication", "AXWindow", "AXSheet", "AXDrawer", "AXGroup", "AXWebArea", "AXScrollArea", "AXSplitGroup", "AXSplitter", "AXLayoutArea", "AXToolbar",
        "AXTabGroup", "AXList", "AXTable", "AXOutline", "AXBrowser", "AXGrid", "AXUnknown", ""
    ]

    private func away<T: Sendable>(_ read: @escaping @Sendable () -> T) async -> T { await Task.detached(priority: .userInitiated, operation: read).value }

    @MainActor private func shield() -> (isOn: Bool, apps: Set<String>) {
        let isOn = AppState.shared.enablePrivacyShield
        return (isOn, isOn ? AppState.shared.excludedAppNameSet() : [])
    }

    func front() async -> ShownApp? {
        await MainActor.run {
            NSWorkspace.shared.frontmostApplication.map { ShownApp(pid: $0.processIdentifier, name: $0.localizedName ?? "", bundleID: $0.bundleIdentifier ?? "") }
        }
    }

    func at(_ point: CGPoint) async -> ShownHit? {
        await away {
            AccessibilityEngine.shared.hitTestElementDetailed(at: point).map { hit in
                // A field without a name of its own is told with what stands in it, and that is no name.
                let title = SkillStepBuilder.isField(hit.role) ? "" : hit.title
                return ShownHit(app: ShownApp(pid: hit.pid, name: hit.appName, bundleID: hit.bundleID), role: hit.role, title: title,
                                isContainer: Self.containers.contains(hit.role))
            }
        }
    }

    func isBenson(_ pid: pid_t) -> Bool { pid == getpid() }

    func isHidden(_ app: ShownApp) async -> Bool {
        let shield = await shield()
        if PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: app.bundleID) { return true }
        guard shield.isOn else { return false }
        if SafetyGate.isBrowserApp(app.name) { await SensitiveSiteGuard.shared.refresh() }
        return SensitiveSiteGuard.shared.hiddenMatch(pid: app.pid) != nil
            || PrivacyAppPolicy.isPrivacyBlocked(appName: app.name, bundleID: app.bundleID, userExcludedApps: shield.apps)
    }

    func isPrivateField() async -> Bool { await away { AccessibilityEngine.shared.isFocusInSecureField() } }

    func field() async -> ShownField? {
        let shield = await shield()
        return await away {
            AccessibilityEngine.shared.focusedTextInputState(privacyShieldEnabled: shield.isOn, excludedAppNames: shield.apps).map { ShownField(value: $0.value, label: $0.label) }
        }
    }

    func addressBar(_ app: ShownApp) async -> String? {
        guard SafetyGate.isBrowserApp(app.name) else { return nil }
        return await away { AddressBar.typed(app.pid) }
    }

    func window(_ app: ShownApp) async -> String { await away { AccessibilityEngine.shared.focusedWindowHint(for: app.pid)?.title ?? "" } }

    func address(_ app: ShownApp) async -> String? {
        guard SafetyGate.isBrowserApp(app.name) else { return nil }
        return await away { AccessibilityEngine.shared.focusedPageURL(pid: app.pid) }
    }

    func controls() async -> ShownControls? {
        let shield = await shield()
        return await away {
            let seen = AccessibilityEngine.shared.captureFrontmostSnapshot(
                maxElements: JarvisOrchestrator.lookLimit(), excludedAppNames: shield.apps, privacyShieldEnabled: shield.isOn, keepingSeen: true
            )
            return ShownControls(pid: seen.pid, elements: seen.elements, anchors: seen.staticAnchors, popups: seen.popups, popupIDs: seen.popupIDs)
        }
    }

    func words(at point: CGPoint) async -> String? {
        let shield = await shield()
        let reading = Task.detached(priority: .userInitiated) { () -> String? in
            guard let frame = try? await ScreenVisionEngine.shared.captureActiveContext(
                cursorGlobalPoint: point, privacyShieldEnabled: shield.isOn, excludedAppNames: shield.apps
            ) else { return nil }
            return ScreenVisionEngine.shared.textLineRects(for: frame, privacyShieldEnabled: shield.isOn)
                .filter { $0.frame.insetBy(dx: -Self.wordsReach, dy: -Self.wordsReach).contains(point) }
                .min { $0.frame.width * $0.frame.height < $1.frame.width * $1.frame.height }?
                .text.trimmingCharacters(in: .whitespacesAndNewlines)
        }
        return await JarvisOrchestrator.first(of: reading, withinMs: Self.wordsWaitMs) ?? nil
    }
}
