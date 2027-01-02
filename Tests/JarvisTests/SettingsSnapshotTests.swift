import AppKit
import SwiftUI
import XCTest
@testable import JarvisCore

/// Renders every Settings page and the menu bar panel to PNG, in light and dark mode, with sample
/// state for "setup needed" and "setup done". Opt-in, because it opens off-screen windows:
///
///     BENSON_SETTINGS_SNAPSHOT_DIR=/path/to/folder swift test --filter SettingsSnapshotTests
///
/// BENSON_SETTINGS_SNAPSHOT_WIDTH draws Settings in a narrower or wider window than it opens in.
@MainActor
final class SettingsSnapshotTests: XCTestCase {

    /// A window that draws as if it were key, without activating the test process.
    private final class SnapshotWindow: NSWindow {
        /// As in the app's own Settings window.
        override var titleVisibility: NSWindow.TitleVisibility {
            get { super.titleVisibility }
            set { super.titleVisibility = .hidden }
        }
        override var isKeyWindow: Bool { true }
        override var isMainWindow: Bool { true }
        override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect { frameRect }
    }

    private static let settingsWidth = ProcessInfo.processInfo.environment["BENSON_SETTINGS_SNAPSHOT_WIDTH"].flatMap { Double($0) }.map { CGFloat($0) }
        ?? SettingsWindowController.defaultSize.width

    private struct Saved {
        let providerChoice: LLMProviderChoice
        let hasAnthropicKey: Bool
        let permissions: PermissionStatus
        let hasCompletedOnboarding: Bool
        let sessionTurnCount: Int
        let recentLog: [String]
        let lastHeardCommand: String
        let lastReplyText: String?
        let availableUpdateTag: String?
        let monthlyUsageStats: TokenUsageStats
        let usageStats: TokenUsageStats
        let isParakeetInstalled: Bool
        let isSileroVADInstalled: Bool
        let wakeWord: String
        let voiceReplyChoice: DarianVoiceChoice
        let lastTurnTimingSummary: String
        let customBaseURL: String
        let customModelID: String
        let excludedPrivacyApps: String
    }

    func testRenderSettingsSnapshots() throws {
        guard let outDir = ProcessInfo.processInfo.environment["BENSON_SETTINGS_SNAPSHOT_DIR"], !outDir.isEmpty else {
            throw XCTSkip("Set BENSON_SETTINGS_SNAPSHOT_DIR to render Settings snapshots.")
        }
        let folder = URL(fileURLWithPath: outDir, isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)

        _ = NSApplication.shared
        NSApp.setActivationPolicy(.accessory)
        let repoRoot = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        if let icon = NSImage(contentsOf: repoRoot.appendingPathComponent("Resources/AppIcon.icns")) {
            NSApp.applicationIconImage = icon
        }

        let state = AppState.shared
        let saved = Saved(
            providerChoice: state.providerChoice,
            hasAnthropicKey: state.hasAnthropicKey,
            permissions: state.permissions,
            hasCompletedOnboarding: state.hasCompletedOnboarding,
            sessionTurnCount: state.sessionTurnCount,
            recentLog: state.recentLog,
            lastHeardCommand: state.lastHeardCommand,
            lastReplyText: state.lastReplyText,
            availableUpdateTag: state.availableUpdateTag,
            monthlyUsageStats: state.monthlyUsageStats,
            usageStats: state.usageStats,
            isParakeetInstalled: state.isParakeetInstalled,
            isSileroVADInstalled: state.isSileroVADInstalled,
            wakeWord: state.wakeWord,
            voiceReplyChoice: state.voiceReplyChoice,
            lastTurnTimingSummary: state.lastTurnTimingSummary,
            customBaseURL: state.customBaseURL,
            customModelID: state.customModelID,
            excludedPrivacyApps: state.excludedPrivacyApps
        )
        SettingsActions.isRenderingSnapshot = true
        defer {
            SettingsActions.isRenderingSnapshot = false
            restore(saved)
        }

        let scheduler = LocalScheduler.shared, soon = Date().addingTimeInterval(3 * 3600)
        scheduler.schedule(label: "Run morning setup", command: "run morning setup", fireAt: soon, repeats: .days([2, 3, 4, 5, 6], hour: 9, minute: 0))
        scheduler.schedule(label: "Open X on the left", command: "open X on the left", fireAt: soon)
        if case .success(let paused) = scheduler.schedule(label: "Stretch", command: "", fireAt: soon, repeats: .every(seconds: 3600)) {
            scheduler.setPaused(true, id: paused.id)
        }
        defer { scheduler.cancel() }

        for appearance in [NSAppearance.Name.aqua, .darkAqua] {
            let mode = appearance == .aqua ? "light" : "dark"
            for (name, item) in [("new", nil), ("edit", scheduler.items.last)] {
                let editor = NSHostingView(rootView: ScheduleEditorView(item.map { ScheduleDraft($0) } ?? ScheduleDraft()) {})
                try render(editor, size: editor.fittingSize, appearance: appearance, to: folder.appendingPathComponent("schedule-\(name)-\(mode).png"))
            }

            applySetupDone()
            try renderPanel(to: folder.appendingPathComponent("popover-setup-done-\(mode).png"), appearance: appearance)
            applySetupNeeded()
            try renderPanel(to: folder.appendingPathComponent("popover-setup-needed-\(mode).png"), appearance: appearance)

            applySetupDone()
            for page in SettingsPage.allCases {
                try renderSettings(page: page, advanced: false, appearance: appearance,
                                   to: folder.appendingPathComponent("settings-\(page.rawValue)-\(mode).png"))
                if !page.advanced.isEmpty {
                    try renderSettings(page: page, advanced: true, appearance: appearance,
                                       to: folder.appendingPathComponent("settings-\(page.rawValue)-advanced-\(mode).png"))
                }
            }
            for feature in SettingsFeature.allCases {
                try renderSettings(page: .features, feature: feature, advanced: false, appearance: appearance,
                                   to: folder.appendingPathComponent("settings-features-\(feature.id)-\(mode).png"))
            }
            AppState.shared.providerChoice = .custom
            AppState.shared.customBaseURL = "http://localhost:11434/v1"
            AppState.shared.customModelID = "qwen3.5:9b"
            try renderSettings(page: .modelAndKeys, advanced: true, appearance: appearance,
                               to: folder.appendingPathComponent("settings-modelAndKeys-custom-endpoint-\(mode).png"))
            AppState.shared.providerChoice = .openAI
            try renderSettings(page: .modelAndKeys, advanced: true, appearance: appearance,
                               to: folder.appendingPathComponent("settings-modelAndKeys-openai-advanced-\(mode).png"))
            AppState.shared.providerChoice = .openRouter
            let hadRouterKey = AppState.shared.hasOpenRouterKey
            AppState.shared.hasOpenRouterKey = false
            try renderSettings(page: .modelAndKeys, advanced: false, appearance: appearance,
                               to: folder.appendingPathComponent("settings-modelAndKeys-openrouter-sign-in-\(mode).png"))
            // Live is there with a key only.
            let usedLive = AppState.shared.usesLive
            (AppState.shared.hasOpenRouterKey, AppState.shared.usesLive) = (true, true)
            try renderSettings(page: .features, advanced: false, appearance: appearance,
                               to: folder.appendingPathComponent("settings-features-with-live-\(mode).png"))
            try renderSettings(page: .features, feature: .live, advanced: false, appearance: appearance,
                               to: folder.appendingPathComponent("settings-features-live-on-\(mode).png"))
            try renderPanel(to: folder.appendingPathComponent("popover-with-live-\(mode).png"), appearance: appearance)
            AppState.shared.usesLive = usedLive
            AppState.shared.hasOpenRouterKey = hadRouterKey
            try renderChatGPTPlan(to: folder, mode: mode, appearance: appearance)
            AppState.shared.providerChoice = .anthropic

            applySetupNeeded()
            try renderSettings(page: .privacy, advanced: false, appearance: appearance,
                               to: folder.appendingPathComponent("settings-privacy-setup-needed-\(mode).png"))
            try renderSettings(page: .general, advanced: false, appearance: appearance, search: "mic",
                               to: folder.appendingPathComponent("settings-search-\(mode).png"))
        }
    }

    /// Gemini before and after its key is saved: Settings, the menu bar panel and the setup step.
    func testRenderGemini() throws {
        guard let outDir = ProcessInfo.processInfo.environment["BENSON_SETTINGS_SNAPSHOT_DIR"], !outDir.isEmpty else {
            throw XCTSkip("Set BENSON_SETTINGS_SNAPSHOT_DIR to render Settings snapshots.")
        }
        let folder = URL(fileURLWithPath: outDir, isDirectory: true), state = AppState.shared
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        _ = NSApplication.shared
        NSApp.setActivationPolicy(.accessory)
        let (provider, hadKey, permissions) = (state.providerChoice, state.hasGeminiKey, state.permissions)
        SettingsActions.isRenderingSnapshot = true
        defer {
            SettingsActions.isRenderingSnapshot = false
            (state.providerChoice, state.hasGeminiKey, state.permissions) = (provider, hadKey, permissions)
        }
        applySetupDone()
        state.providerChoice = .gemini
        for appearance in [NSAppearance.Name.aqua, .darkAqua] {
            let mode = appearance == .aqua ? "light" : "dark"
            for (name, isIn) in [("without-key", false), ("with-key", true)] {
                state.hasGeminiKey = isIn
                for advanced in [false, true] {
                    try renderSettings(page: .modelAndKeys, advanced: advanced, appearance: appearance,
                                       to: folder.appendingPathComponent("gemini-settings\(advanced ? "-advanced" : "")-\(name)-\(mode).png"))
                }
                try renderPanel(to: folder.appendingPathComponent("gemini-menu-\(name)-\(mode).png"), appearance: appearance)
                let setup = NSHostingView(rootView: OnboardingRootView(appState: state, initialStep: 0, openingStep: 1, asksAboutUpdates: false, onClose: {}))
                setup.sizingOptions = []
                try render(setup, size: NSSize(width: 460, height: 536), appearance: appearance, to: folder.appendingPathComponent("gemini-setup-\(name)-\(mode).png"))
            }
        }
    }

    /// Benson Pro before signing in, signed in, beside another provider, and after this Mac was signed out on the account page.
    func testRenderBensonPro() throws {
        guard let outDir = ProcessInfo.processInfo.environment["BENSON_SETTINGS_SNAPSHOT_DIR"], !outDir.isEmpty else {
            throw XCTSkip("Set BENSON_SETTINGS_SNAPSHOT_DIR to render Settings snapshots.")
        }
        let folder = URL(fileURLWithPath: outDir, isDirectory: true), state = AppState.shared, account = BensonProAccount.shared
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        _ = NSApplication.shared
        NSApp.setActivationPolicy(.accessory)
        let (provider, hadPro, hadKey, permissions) = (state.providerChoice, state.hasPro, state.hasOpenRouterKey, state.permissions)
        let arguments = UserDefaults.standard.volatileDomain(forName: UserDefaults.argumentDomain)
        // Only for this run, never saved.
        UserDefaults.standard.setVolatileDomain(arguments.merging([BensonPro.isShownKey: true]) { $1 }, forName: UserDefaults.argumentDomain)
        SettingsActions.isRenderingSnapshot = true
        defer {
            SettingsActions.isRenderingSnapshot = false
            UserDefaults.standard.setVolatileDomain(arguments, forName: UserDefaults.argumentDomain)
            (state.providerChoice, state.hasPro, state.hasOpenRouterKey, state.permissions) = (provider, hadPro, hadKey, permissions)
            (account.phase, account.plan, account.problem, account.isSignedOut) = (.idle, nil, nil, false)
        }
        applySetupDone()
        state.hasOpenRouterKey = true
        let plan = BensonPro.Plan(active: true, commands: .init(used: 412, of: 1_800), images: .init(used: 7, of: 25), extra: 1_000, model: nil)
        for appearance in [NSAppearance.Name.aqua, .darkAqua] {
            let mode = appearance == .aqua ? "light" : "dark"
            for (name, choice, isIn, isOut) in [("offer", LLMProviderChoice.openRouter, false, false), ("signed-in", .pro, true, false), ("beside", .openRouter, true, false), ("signed-out", .pro, true, true)] {
                (state.providerChoice, state.hasPro) = (choice, isIn)
                (account.plan, account.problem, account.isSignedOut) = (isIn && !isOut ? plan : nil, isOut ? "This Mac was signed out. Sign in again to go on." : nil, isOut)
                for advanced in [false, true] {
                    try renderSettings(page: .modelAndKeys, advanced: advanced, appearance: appearance,
                                       to: folder.appendingPathComponent("pro-settings\(advanced ? "-advanced" : "")-\(name)-\(mode).png"))
                }
                try renderPanel(to: folder.appendingPathComponent("pro-menu-\(name)-\(mode).png"), appearance: appearance)
            }
            state.providerChoice = .pro
            for isIn in [false, true] {
                state.hasPro = isIn
                let setup = NSHostingView(rootView: OnboardingRootView(appState: state, initialStep: 0, openingStep: 1, asksAboutUpdates: false, onClose: {}))
                setup.sizingOptions = []
                try render(setup, size: NSSize(width: 460, height: 536), appearance: appearance, to: folder.appendingPathComponent("pro-setup\(isIn ? "-signed-in" : "")-\(mode).png"))
            }
        }
    }

    /// The ChatGPT plan before and after signing in: Settings, the menu bar panel and the setup step.
    private func renderChatGPTPlan(to folder: URL, mode: String, appearance: NSAppearance.Name) throws {
        let state = AppState.shared
        let (signedIn, models, model, fast) = (state.hasChatGPTSignIn, state.chatGPTModels, state.chatGPTModelID, state.chatGPTFastMode)
        defer {
            state.takeChatGPTModels(models)
            state.chatGPTModelID = model
            state.chatGPTFastMode = fast
            state.hasChatGPTSignIn = signedIn
        }
        state.providerChoice = .chatGPT
        state.takeChatGPTModels([
            ChatGPTPlanModel(id: "gpt-6-luna", name: "GPT-6 Luna", efforts: ["none", "low", "medium", "high"]),
            ChatGPTPlanModel(id: "gpt-6.2-sol", name: "GPT-6.2 Sol", efforts: ["low", "medium", "high", "xhigh"], offersFastMode: true)
        ])
        state.chatGPTModelID = "gpt-6.2-sol"
        for (name, isIn) in [("signed-out", false), ("signed-in", true)] {
            state.hasChatGPTSignIn = isIn
            try renderSettings(page: .modelAndKeys, advanced: isIn, appearance: appearance,
                               to: folder.appendingPathComponent("settings-modelAndKeys-chatgpt-\(name)-\(mode).png"))
            try renderPanel(to: folder.appendingPathComponent("popover-chatgpt-\(name)-\(mode).png"), appearance: appearance)
            let setup = NSHostingView(rootView: OnboardingRootView(
                appState: state, initialStep: 0, openingStep: 1, asksAboutUpdates: false, onClose: {}
            ))
            setup.sizingOptions = []
            try render(setup, size: NSSize(width: 460, height: 536), appearance: appearance,
                       to: folder.appendingPathComponent("setup-chatgpt-\(name)-\(mode).png"))
        }
    }

    /// What Settings and the menu bar panel say while an update downloads, waits, installs, and right after it.
    func testRenderUpdateStates() throws {
        guard let outDir = ProcessInfo.processInfo.environment["BENSON_SETTINGS_SNAPSHOT_DIR"], !outDir.isEmpty else {
            throw XCTSkip("Set BENSON_SETTINGS_SNAPSHOT_DIR to render Settings snapshots.")
        }
        let folder = URL(fileURLWithPath: outDir, isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        _ = NSApplication.shared
        NSApp.setActivationPolicy(.accessory)
        let state = AppState.shared
        let (automatic, status, updated, tag, asked) = (
            state.updatesAutomatically, state.updateStatus, state.updatedToVersion, state.availableUpdateTag,
            UserDefaults.standard.object(forKey: UpdateQuestion.askedKey)
        )
        SettingsActions.isRenderingSnapshot = true
        defer {
            SettingsActions.isRenderingSnapshot = false
            (state.updatesAutomatically, state.updateStatus, state.updatedToVersion, state.availableUpdateTag) = (automatic, status, updated, tag)
            UserDefaults.standard.set(asked, forKey: UpdateQuestion.askedKey)
        }
        applySetupDone()
        state.updatesAutomatically = true
        let states: [(String, UpdateStatus, String?)] = [
            ("downloading", .downloading(version: "9.9.9"), nil), ("ready", .ready(version: "9.9.9"), nil),
            ("installing", .installing(version: "9.9.9"), nil), ("updated", .idle, "9.9.9")
        ]
        for (name, update, updatedTo) in states {
            state.updateStatus = update
            state.updatedToVersion = updatedTo
            try renderSettings(page: .about, advanced: false, appearance: .aqua,
                               to: folder.appendingPathComponent("update-\(name).png"))
        }
        state.updateStatus = .ready(version: "9.9.9")
        state.updatedToVersion = nil
        try renderPanel(to: folder.appendingPathComponent("update-ready-panel.png"), appearance: .darkAqua)
    }

    /// The question about automatic updates, as a step in setup and as the panel for people who did setup before.
    func testRenderUpdateQuestionSnapshots() throws {
        guard let outDir = ProcessInfo.processInfo.environment["BENSON_SETTINGS_SNAPSHOT_DIR"], !outDir.isEmpty else {
            throw XCTSkip("Set BENSON_SETTINGS_SNAPSHOT_DIR to render Settings snapshots.")
        }
        let folder = URL(fileURLWithPath: outDir, isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        _ = NSApplication.shared
        NSApp.setActivationPolicy(.accessory)
        let asked = UserDefaults.standard.object(forKey: UpdateQuestion.askedKey)
        defer { UserDefaults.standard.set(asked, forKey: UpdateQuestion.askedKey) }

        for appearance in [NSAppearance.Name.aqua, .darkAqua] {
            let mode = appearance == .aqua ? "light" : "dark"
            let setup = OnboardingRootView(
                appState: AppState.shared, initialStep: 0, openingStep: OnboardingStep.updates, asksAboutUpdates: true, onClose: {}
            )
            let hosting = NSHostingView(rootView: setup)
            hosting.sizingOptions = []
            try render(hosting, size: NSSize(width: 460, height: 536), appearance: appearance,
                       to: folder.appendingPathComponent("update-question-setup-\(mode).png"))
            for (name, major, minor) in [("26", 26, 0), ("27.3", 27, 3)] {
                let version = OperatingSystemVersion(majorVersion: major, minorVersion: minor, patchVersion: 0)
                let permissions = NSHostingView(rootView: OnboardingRootView(
                    appState: AppState.shared, initialStep: 0, openingStep: 2, asksAboutUpdates: false,
                    control: ControlPermission(version: version), onClose: {}
                ))
                permissions.sizingOptions = []
                try render(permissions, size: NSSize(width: 460, height: 536), appearance: appearance,
                           to: folder.appendingPathComponent("setup-permissions-macos-\(name)-\(mode).png"))
            }
            let voice = NSHostingView(rootView: OnboardingRootView(
                appState: AppState.shared, initialStep: 0, openingStep: OnboardingStep.voicePack, asksAboutUpdates: false, onClose: {}
            ))
            voice.sizingOptions = []
            try render(voice, size: NSSize(width: 460, height: 536), appearance: appearance,
                       to: folder.appendingPathComponent("setup-voice-\(mode).png"))
            let done = NSHostingView(rootView: OnboardingRootView(
                appState: AppState.shared, initialStep: 0, openingStep: OnboardingStep.done, asksAboutUpdates: false, onClose: {}
            ))
            done.sizingOptions = []
            try render(done, size: NSSize(width: 460, height: 536), appearance: appearance,
                       to: folder.appendingPathComponent("setup-done-\(mode).png"))
            try render(UpdateQuestionWindowController.contentView { _ in }, size: UpdateQuestionWindowController.size, appearance: appearance,
                       to: folder.appendingPathComponent("update-question-panel-\(mode).png"))
        }
    }

    /// The Voice ID setup: reading, a recording that did not work, and done.
    func testRenderVoiceIDSetupSnapshots() async throws {
        guard let outDir = ProcessInfo.processInfo.environment["BENSON_SETTINGS_SNAPSHOT_DIR"], !outDir.isEmpty else {
            throw XCTSkip("Set BENSON_SETTINGS_SNAPSHOT_DIR to render Settings snapshots.")
        }
        let folder = URL(fileURLWithPath: outDir, isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        _ = NSApplication.shared
        NSApp.setActivationPolicy(.accessory)
        for appearance in [NSAppearance.Name.aqua, .darkAqua] {
            let mode = appearance == .aqua ? "light" : "dark"
            for (name, kept, voiced) in [("reading", 0, true), ("problem", 1, false), ("done", 2, true), ("extra", 4, true)] {
                let microphone = FakeVoiceIDMicrophone(count: kept, hearsVoice: voiced)
                let setup = VoiceIDSetup(wakePhrase: "Hey Benson", adding: true, tools: microphone.tools)
                setup.record()
                try await Task.sleep(for: .milliseconds(2_100))
                if name == "problem" || name == "done" { await setup.said() }
                let hosting = NSHostingView(rootView: VoiceIDSetupView(setup: setup, onClose: {}))
                let size = hosting.fittingSize
                hosting.sizingOptions = []
                try render(hosting, size: size, appearance: appearance, to: folder.appendingPathComponent("voice-id-\(name)-\(mode).png"))
                setup.close()
            }
        }
    }

    private func render(_ view: NSView, size: NSSize, appearance: NSAppearance.Name, to url: URL) throws {
        let window = makeWindow(size: size, appearance: appearance, titled: true)
        window.titlebarAppearsTransparent = true
        window.titleVisibility = .hidden
        window.contentView = view
        window.setContentSize(size)
        try capture(window, to: url)
    }

    // MARK: - Sample state

    private func applyCommon() {
        let state = AppState.shared
        state.providerChoice = .anthropic
        state.excludedPrivacyApps = "1Password, Passwords, Keychain Access, Bitwarden, Signal, mybank.com"
        state.wakeWord = "hey benson"
        state.voiceReplyChoice = .system
        state.isParakeetInstalled = true
        state.isSileroVADInstalled = true
        state.isEarlybirdAvailable = true
        state.monthlyUsageStats = TokenUsageStats(totalInputTokens: 182_000, totalCachedReadTokens: 410_000, totalOutputTokens: 21_000, totalEstimatedUSD: 1.284)
        state.usageStats = TokenUsageStats(totalInputTokens: 9_000, totalCachedReadTokens: 22_000, totalOutputTokens: 1_100, totalEstimatedUSD: 0.061)
        state.lastTurnTimingSummary = "commit 0 · stt 212 · first token 640 · first action 910 · done 1480 ms"
        state.recentLog = [
            "[09:41:02] User: open youtube",
            "[09:41:02] Instant: opened YouTube in Safari",
            "[09:41:03] Timing: stt 212 ms, done 480 ms",
            "[09:42:15] User: summarize this page",
            "[09:42:18] Jarvis: The article compares three standing desks and recommends the cheapest.",
            "[09:42:18] Timing: stt 190 ms, first token 640 ms, done 2950 ms"
        ]
        PopoverMetricsState.shared.memoryMB = 212
    }

    private func applySetupDone() {
        applyCommon()
        let state = AppState.shared
        state.hasAnthropicKey = true
        state.permissions = PermissionStatus(microphone: true, speechRecognition: true, accessibility: true, screenRecording: true, inputMonitoring: true)
        state.hasCompletedOnboarding = true
        state.sessionTurnCount = 6
        state.lastHeardCommand = "summarize this page"
        state.lastReplyText = "The article compares three standing desks and recommends the cheapest."
        state.availableUpdateTag = nil
    }

    private func applySetupNeeded() {
        applyCommon()
        let state = AppState.shared
        state.hasAnthropicKey = false
        state.hasOpenAIKey = false
        state.hasOpenRouterKey = false
        state.hasCustomKey = false
        state.permissions = PermissionStatus(microphone: true, speechRecognition: false, accessibility: false, screenRecording: false, inputMonitoring: false)
        state.hasCompletedOnboarding = false
        state.sessionTurnCount = 0
        state.lastHeardCommand = ""
        state.lastReplyText = nil
        state.recentLog = []
        state.availableUpdateTag = "v0.6.0"
    }

    private func restore(_ saved: Saved) {
        let state = AppState.shared
        state.providerChoice = saved.providerChoice
        state.hasAnthropicKey = saved.hasAnthropicKey
        state.permissions = saved.permissions
        state.hasCompletedOnboarding = saved.hasCompletedOnboarding
        state.sessionTurnCount = saved.sessionTurnCount
        state.recentLog = saved.recentLog
        state.lastHeardCommand = saved.lastHeardCommand
        state.lastReplyText = saved.lastReplyText
        state.availableUpdateTag = saved.availableUpdateTag
        state.monthlyUsageStats = saved.monthlyUsageStats
        state.usageStats = saved.usageStats
        state.isParakeetInstalled = saved.isParakeetInstalled
        state.isSileroVADInstalled = saved.isSileroVADInstalled
        state.wakeWord = saved.wakeWord
        state.voiceReplyChoice = saved.voiceReplyChoice
        state.lastTurnTimingSummary = saved.lastTurnTimingSummary
        state.customBaseURL = saved.customBaseURL
        state.customModelID = saved.customModelID
        state.excludedPrivacyApps = saved.excludedPrivacyApps
    }

    // MARK: - Rendering

    private func renderPanel(to url: URL, appearance: NSAppearance.Name) throws {
        let root = MenuBarPanelView(
            appState: AppState.shared,
            onOpenNotchBar: {},
            onOpenSettings: { _ in },
            onRerunSetup: {},
            onQuit: {}
        )
        .background(PopoverBackdrop())
        .environment(\.controlActiveState, .key)
        let host = NSHostingController(rootView: root)
        host.sizingOptions = [.preferredContentSize]
        let fitting = host.sizeThatFits(in: NSSize(width: MenuBarPanelView.width, height: 2_000))
        let size = NSSize(width: MenuBarPanelView.width, height: ceil(fitting.height))
        let window = makeWindow(size: size, appearance: appearance, titled: false)
        window.contentViewController = host
        window.setContentSize(size)
        try capture(window, to: url)
    }

    private func renderSettings(page: SettingsPage, feature: SettingsFeature? = nil, advanced: Bool, appearance: NSAppearance.Name, search: String = "", to url: URL) throws {
        let navigator = SettingsNavigator()
        navigator.show(page)
        if let feature { navigator.open(feature) }
        navigator.setAdvancedExpanded(page, advanced)
        navigator.searchText = search
        let root = SettingsRootView(appState: AppState.shared, navigator: navigator, onRerunSetup: {})
            .environment(\.controlActiveState, .key)
        let host = NSHostingController(rootView: root)
        host.sceneBridgingOptions = [.toolbars, .title]
        // Tall enough for the whole page; the capture is trimmed to the content afterwards.
        let height: CGFloat = search.isEmpty ? 2_800 : SettingsWindowController.defaultSize.height
        let window = makeWindow(size: NSSize(width: Self.settingsWidth, height: height), appearance: appearance, titled: true)
        window.contentViewController = host
        window.titleVisibility = .hidden
        window.titlebarSeparatorStyle = .none
        window.setContentSize(NSSize(width: Self.settingsWidth, height: height))
        try capture(window, to: url, trimToContent: search.isEmpty)
    }

    private func makeWindow(size: NSSize, appearance: NSAppearance.Name, titled: Bool) -> NSWindow {
        let style: NSWindow.StyleMask = titled
            ? [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView]
            : [.borderless]
        let window = SnapshotWindow(contentRect: NSRect(origin: .zero, size: size), styleMask: style, backing: .buffered, defer: false)
        window.appearance = NSAppearance(named: appearance)
        window.isReleasedWhenClosed = false
        if titled {
            window.toolbarStyle = .unified
            window.title = "Benson Settings"
        } else {
            window.isOpaque = false
            window.backgroundColor = .clear
        }
        return window
    }

    private func capture(_ window: NSWindow, to url: URL, trimToContent: Bool = false) throws {
        window.setFrameOrigin(NSPoint(x: -6_000, y: -6_000))
        window.orderFrontRegardless()
        defer {
            window.orderOut(nil)
            window.contentViewController = nil
        }
        RunLoop.main.run(until: Date().addingTimeInterval(1.2))
        window.contentView?.layoutSubtreeIfNeeded()
        window.displayIfNeeded()
        RunLoop.main.run(until: Date().addingTimeInterval(0.4))
        guard let captured = SnapshotCapture.image(of: window) else {
            XCTFail("Could not capture \(url.lastPathComponent)")
            return
        }
        let scale = CGFloat(captured.width) / window.frame.width
        let image = trimToContent
            ? SnapshotCapture.trimmedToContent(captured, minHeight: Int(SettingsWindowController.defaultSize.height * scale), margin: Int(28 * scale))
            : captured
        let rep = NSBitmapImageRep(cgImage: image)
        guard let data = rep.representation(using: .png, properties: [:]) else {
            XCTFail("Could not encode \(url.lastPathComponent)")
            return
        }
        try data.write(to: url)
    }
}

/// Stands in for the popover's material in a plain window.
private struct PopoverBackdrop: View {
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        RoundedRectangle(cornerRadius: 14, style: .continuous)
            .fill(colorScheme == .dark ? Color(white: 0.17) : Color(white: 0.93))
            .overlay(
                RoundedRectangle(cornerRadius: 14, style: .continuous)
                    .strokeBorder(colorScheme == .dark ? Color.white.opacity(0.12) : Color.black.opacity(0.12), lineWidth: 0.75)
            )
    }
}

private enum SnapshotCapture {
    static func image(of window: NSWindow) -> CGImage? {
        CGWindowListCreateImage(.null, .optionIncludingWindow, CGWindowID(window.windowNumber), [.boundsIgnoreFraming, .bestResolution])
    }

    /// Cuts the empty space below the last row of the detail column (never shorter than `minHeight`).
    static func trimmedToContent(_ image: CGImage, minHeight: Int, margin: Int) -> CGImage {
        let width = image.width
        let height = image.height
        var pixels = [UInt8](repeating: 0, count: width * height * 4)
        guard let context = CGContext(
            data: &pixels, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
            space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ) else { return image }
        context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
        // Rows are stored top to bottom in the buffer. Compare the detail column with the
        // background colour found near the bottom of the window.
        let x0 = width * 35 / 100
        let x1 = width * 95 / 100
        func pixel(_ x: Int, _ y: Int) -> (Int, Int, Int) {
            let i = (y * width + x) * 4
            return (Int(pixels[i]), Int(pixels[i + 1]), Int(pixels[i + 2]))
        }
        let background = pixel((x0 + x1) / 2, height - 40)
        var lastContentRow = 0
        for y in stride(from: height - 40, through: 0, by: -1) {
            var differs = false
            for x in stride(from: x0, to: x1, by: 3) {
                let p = pixel(x, y)
                if abs(p.0 - background.0) + abs(p.1 - background.1) + abs(p.2 - background.2) > 12 {
                    differs = true
                    break
                }
            }
            if differs {
                lastContentRow = y
                break
            }
        }
        let cropHeight = min(height, max(minHeight, lastContentRow + margin))
        return image.cropping(to: CGRect(x: 0, y: 0, width: width, height: cropHeight)) ?? image
    }
}
