import Foundation

// What the menu bar panel shows, worked out from plain values so it can be tested without a
// window. The view in MenuBarPanelView.swift only lays these out; every decision about which
// rows appear, in what order and with which words lives here.

/// Every row the keyboard can reach, in the order the arrow keys walk through them.
enum MenuBarPanelRow: Hashable {
    case alert(MenuBarPanelAlert)
    case setupModel
    case setupAccessibility
    case setupScreenRecording
    case continueSetup
    case tryDemo
    case stop
    case newSession
    case clearDrawings
    case cancelWatcher
    /// The Fast / Balanced / Thorough control. Left and Right change it.
    case effort
    case model
    /// The AI that makes images, and how much work goes into one.
    case images
    case voiceID
    /// Starts and ends a live talk.
    case live
    case commandBar
    case features
    case activity
    case settings
    case quit
}

/// Something that needs the user's attention, shown as a row near the top.
enum MenuBarPanelAlert: Hashable {
    /// macOS denies Benson the microphone. Opens System Settings.
    case micBlocked(note: String)
    /// The microphone could not start for another reason. Retries it.
    case micFailed(note: String)
    /// Listening is paused while the Mac is locked or the display sleeps. Information only.
    case pausedForLock
    /// Follow-ups need the wake word while media plays through the speakers. Information only.
    case mediaHoldsOpenMic
    /// Permissions macOS stopped applying after an update. Opens Settings on Permissions.
    case permissionsStale([PermissionRepair.Kind])
    /// A newer release exists. Opens the release page.
    case update(tag: String)
    /// An update is downloaded. Restarts Benson for it.
    case updateReady(version: String)

    var isActionable: Bool {
        switch self {
        case .pausedForLock, .mediaHoldsOpenMic: return false
        default: return true
        }
    }

    var symbol: String {
        switch self {
        case .micBlocked, .micFailed: return "mic.slash.fill"
        case .pausedForLock: return "lock.fill"
        case .mediaHoldsOpenMic: return "speaker.wave.2.fill"
        case .permissionsStale: return "exclamationmark.triangle.fill"
        case .update: return "arrow.down"
        case .updateReady: return "arrow.clockwise"
        }
    }

    var title: String {
        switch self {
        case .micBlocked, .micFailed:
            return "\(AssistantName.current) can\u{2019}t hear you"
        case .pausedForLock:
            return "Listening is paused"
        case .mediaHoldsOpenMic:
            return "Say the wake word for follow-ups"
        case .permissionsStale(let kinds):
            return "Allow \(kinds.map(\.title).joined(separator: " and ")) again"
        case .update:
            return "Update available"
        case .updateReady(let version):
            return "Benson \(version) is ready"
        }
    }

    var subtitle: String {
        switch self {
        case .micBlocked:
            return "Allow the microphone in System Settings."
        case .micFailed(let note):
            return note
        case .pausedForLock:
            return "While the Mac is locked or the display sleeps."
        case .mediaHoldsOpenMic:
            return "Something is playing, or you\u{2019}re in a call."
        case .permissionsStale(let kinds):
            return "macOS stopped applying \(kinds.count == 1 ? "it" : "them") after an update."
        case .update(let tag):
            return "Download Benson \(tag)"
        case .updateReady:
            return "Or it installs when you\u{2019}re not using Benson."
        }
    }

    /// The word shown at the end of the row for an action that stays in place.
    var actionTitle: String? {
        switch self {
        case .micFailed: return "Retry"
        case .updateReady: return "Restart"
        default: return nil
        }
    }

    var help: String? {
        switch self {
        case .micBlocked(let note): return note
        case .update: return "Opens the latest Benson release on GitHub. Nothing installs on its own."
        case .permissionsStale: return "Opens Permissions in Settings."
        default: return nil
        }
    }

    var accessibilityHint: String? {
        switch self {
        case .micBlocked: return "Opens Microphone in System Settings"
        case .micFailed: return "Starts the microphone again"
        case .permissionsStale: return "Opens Permissions in Settings"
        case .update: return "Opens the release page in your browser"
        case .updateReady: return "Restarts Benson to install the update"
        case .pausedForLock, .mediaHoldsOpenMic: return nil
        }
    }

    enum Tone { case warning, info, accent }

    var tone: Tone {
        switch self {
        case .micBlocked, .micFailed, .permissionsStale: return .warning
        case .pausedForLock, .mediaHoldsOpenMic: return .info
        case .update, .updateReady: return .accent
        }
    }
}

/// Plain values the panel is built from. `MenuBarPanelView` fills it from `AppState`.
struct MenuBarPanelInputs: Equatable {
    var isListeningEnabled = true
    var isMuted = false
    var hasMicPermission = true
    /// True when macOS denies or restricts the microphone (so the fix is in System Settings).
    var isMicAccessDenied = false
    var micFailureNote: String? = nil
    var isPausedForLock = false
    var isOpenMicHeldForMedia = false
    var phase: JarvisPhase = .sleeping
    var isSessionAwake = false
    var errorLabel: String? = nil
    /// The wake phrase as the user sees it ("Hey Benson").
    var wakePhrase = "Benson"
    var isSetupNeeded = false
    var hasModel = true
    var hasAccessibility = true
    var hasScreenRecording = true
    var hasCompletedOnboarding = true
    var canContinueSetup = true
    var canTryDemo = true
    var sessionTurnCount = 0
    var remembersEarlier = false
    var hasDrawings = false
    var watcherSummary: String? = nil
    /// The heard command while it still belongs to the task in progress.
    var currentTaskCommand: String? = nil
    var lastHeardCommandAt: Date? = nil
    var lastError: String? = nil
    var lastErrorAt: Date? = nil
    var updateTag: String? = nil
    var updateStatus: UpdateStatus = .idle
    var monthlySpendUSD: Double = 0
    var hasMonthlyUsage = false
    /// What is left of Benson Pro's month, while Benson works with it. Its requests cost nothing more.
    var proPlan: BensonPro.Plan? = nil
    var sessionSpendUSD: Double = 0
    /// The command bar shortcut in menu glyphs ("⌥Space"), or nil when it could not be registered.
    var commandBarShortcut: String? = nil
    var hasCommandBar = true
    var isVoiceIDSupported = false
    /// There is a voice to tell apart, and the model for it.
    var isVoiceIDReady = false
    var isVoiceIDOn = false
    var voiceIDShortcut: String? = nil
    /// Switched on in Settings, with a key for it.
    var usesLive = false
    var isLive = false
    var effort: SimpleEffortLevel = .fast
    var providerChoice: LLMProviderChoice = .anthropic
    var hasAnthropicKey = true
    var hasOpenAIKey = false
    var hasOpenRouterKey = false
    var hasPro = false
    var proModelID = OpenRouterCatalog.defaultModel
    var hasCustomKey = false
    var anthropicModelID = "claude-haiku-5-5"
    var openAIModelID = "gpt-6-luna"
    var openRouterModelID = OpenRouterCatalog.defaultModel
    var hasChatGPTSignIn = false
    var chatGPTModelID = ChatGPTPlanCatalog.preferredModelID
    var chatGPTModels: [ChatGPTPlanModel] = []
    var hasDeepSeekKey = false
    var deepSeekModelID = DeepSeekCatalog.defaultModel
    var hasGeminiKey = false
    var geminiModelID = GeminiCatalog.defaultModel
    var customBaseURL = ""
    var customModelID = ""
    var imageModelID = ""
    var imageQuality = ImageQuality.automatic
    var now = Date()
}

struct MenuBarPanelContent: Equatable {
    struct Setup: Equatable {
        var hasModel: Bool
        var hasAccessibility: Bool
        var hasScreenRecording: Bool
        var canContinue: Bool
        var canTryDemo: Bool
    }

    struct Session: Equatable {
        /// "Fresh session" or "3 turns".
        var stateLabel: String
        var hasHistory: Bool
        var showsStop: Bool
        var showsClearDrawings: Bool
        var watcherSummary: String?
    }

    /// The model Benson uses right now and whether it can answer.
    struct Model: Equatable {
        enum Status: Equatable {
            case ready
            /// The provider needs a key and none is saved.
            case missingKey
            /// The ChatGPT plan, with nobody signed in.
            case signedOut
            /// A custom endpoint without an address or a model name.
            case notSetUp
            /// The provider turned the key down on the last request.
            case keyRejected
        }

        /// One entry in the model menu.
        struct Choice: Equatable {
            let id: String
            let name: String
            let isCurrent: Bool
        }

        var name: String
        /// Where it runs: "Anthropic", "OpenRouter", "Local", or the endpoint's host.
        var place: String
        /// "Claude Haiku 5.5 · OpenRouter", or "Local: qwen3.5:9b".
        var title: String
        var provider: LLMProviderChoice
        var status: Status
        var choices: [Choice]

        var statusLabel: String? {
            switch status {
            case .ready: return nil
            case .missingKey: return "No API key"
            case .signedOut: return "Not signed in"
            case .notSetUp: return "Finish setting it up"
            case .keyRejected: return "Key rejected"
            }
        }

        /// The action word at the end of the row when something is wrong.
        var actionTitle: String? {
            switch status {
            case .ready: return nil
            case .missingKey: return "Add Key"
            case .signedOut: return "Sign In"
            case .notSetUp: return "Set Up"
            case .keyRejected: return "Fix Key"
            }
        }
    }

    /// Who makes images, and how well.
    struct Images: Equatable {
        /// "Images: Automatic", or what the user picked: "Images: Nano Banana 3, Best".
        var title: String
        var models: [Model.Choice]
        /// None for a model that has only one.
        var qualities: [Model.Choice]
    }

    struct VoiceID: Equatable {
        /// False: the row opens the window to set it up.
        var isReady: Bool
        var isOn: Bool
        var shortcut: String?
        static let detail = "Only acts on your voice"
        /// It can be wrong about a voice.
        static let limits = "Experimental: it can miss you, or let someone else through."
    }

    struct Controls: Equatable {
        var effort: SimpleEffortLevel
        var model: Model
        /// Nil without a key that makes images.
        var images: Images?
    }

    var statusLine: String
    var alerts: [MenuBarPanelAlert]
    var setup: Setup?
    var session: Session?
    /// Effort and model. Hidden while no model is connected (the setup checklist covers that).
    var controls: Controls?
    var voiceID: VoiceID?
    /// Whether a live talk is on. Nil while Live is not switched on in Settings.
    var isLive: Bool?
    var hasCommandBar: Bool
    var commandBarShortcut: String?
    /// What stands beside "Usage": the 30-day spend ("$0.57 in 30 days"), or what is left of the plan. Nil when there is nothing to say.
    var spendLabel: String?
    var spendHelp: String?

    init(_ input: MenuBarPanelInputs) {
        statusLine = Self.statusLine(input)
        alerts = Self.alerts(input)

        setup = input.isSetupNeeded
            ? Setup(
                hasModel: input.hasModel,
                hasAccessibility: input.hasAccessibility,
                hasScreenRecording: input.hasScreenRecording,
                canContinue: input.canContinueSetup,
                canTryDemo: input.canTryDemo
            )
            : nil

        let watcher = input.watcherSummary?.trimmingCharacters(in: .whitespacesAndNewlines)
        let activeWatcher = (watcher?.isEmpty ?? true) ? nil : watcher
        let hasSessionContent = input.sessionTurnCount > 0 || input.hasDrawings || activeWatcher != nil
        let isWorking = input.phase == .acting || input.phase == .thinking
        if !input.isSetupNeeded || hasSessionContent || isWorking {
            let turns = max(1, input.sessionTurnCount / 2)
            session = Session(
                stateLabel: input.sessionTurnCount > 0 ? "\(turns) \(turns == 1 ? "turn" : "turns")"
                    : input.remembersEarlier ? "Last session" : "Fresh session",
                hasHistory: input.sessionTurnCount > 0 || input.remembersEarlier,
                showsStop: isWorking,
                showsClearDrawings: input.hasDrawings,
                watcherSummary: activeWatcher
            )
        } else {
            session = nil
        }

        controls = (!input.isSetupNeeded || input.hasModel)
            ? Controls(effort: input.effort, model: Self.model(input), images: Self.images(input))
            : nil

        isLive = input.usesLive && (input.hasOpenRouterKey || input.providerChoice == .pro && input.hasPro) && !input.isSetupNeeded ? input.isLive : nil
        voiceID = input.isVoiceIDSupported && !input.isSetupNeeded
            ? VoiceID(isReady: input.isVoiceIDReady, isOn: input.isVoiceIDReady && input.isVoiceIDOn, shortcut: input.isVoiceIDReady ? input.voiceIDShortcut : nil)
            : nil

        hasCommandBar = input.hasCommandBar
        commandBarShortcut = input.hasCommandBar ? input.commandBarShortcut : nil
        if input.providerChoice == .pro && input.hasPro {
            let plan = input.proPlan.flatMap { $0.active ? $0 : nil }
            spendLabel = plan?.leftInWords
            spendHelp = plan.map { [$0.inWords, $0.untilInWords].compactMap(\.self).joined(separator: " ") }
        } else if input.hasMonthlyUsage {
            spendLabel = "\(Self.dollars(input.monthlySpendUSD)) in 30 days"
            spendHelp = "Spent on model calls in the last 30 days: \(Self.dollars(input.monthlySpendUSD)). This session: \(Self.dollars(input.sessionSpendUSD))."
        } else {
            spendLabel = nil
            spendHelp = nil
        }
    }

    /// The rows the keyboard reaches, in display order.
    var interactiveRows: [MenuBarPanelRow] {
        var rows: [MenuBarPanelRow] = alerts.filter(\.isActionable).map { .alert($0) }
        if let setup {
            if !setup.hasModel { rows.append(.setupModel) }
            if !setup.hasAccessibility { rows.append(.setupAccessibility) }
            if !setup.hasScreenRecording { rows.append(.setupScreenRecording) }
            if setup.canContinue { rows.append(.continueSetup) }
            if setup.canTryDemo { rows.append(.tryDemo) }
        }
        if let session {
            if session.showsStop { rows.append(.stop) }
            rows.append(.newSession)
            if session.showsClearDrawings { rows.append(.clearDrawings) }
            if session.watcherSummary != nil { rows.append(.cancelWatcher) }
        }
        if let controls {
            rows.append(contentsOf: [.effort, .model])
            if controls.images != nil { rows.append(.images) }
        }
        if isLive != nil { rows.append(.live) }
        if voiceID != nil { rows.append(.voiceID) }
        if hasCommandBar { rows.append(.commandBar) }
        rows.append(contentsOf: [.features, .activity, .settings, .quit])
        return rows
    }

    // MARK: - Status line

    static func statusLine(_ input: MenuBarPanelInputs) -> String {
        switch input.phase {
        case .listening:
            return "Listening\u{2026}"
        case .thinking, .acting:
            if let task = input.currentTaskCommand.flatMap({ shortTask($0) }) {
                return "Working: \(task)"
            }
            return "Working\u{2026}"
        case .confirming:
            return "Waiting for you to confirm"
        case .error:
            let label = input.errorLabel?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            return label.isEmpty ? "Something went wrong" : label
        case .sleeping:
            if !input.isListeningEnabled { return "Listening is off" }
            if input.isMuted { return "Microphone muted" }
            if !input.hasMicPermission || input.micFailureNote != nil { return "Mic is off" }
            if input.isPausedForLock { return "Paused" }
            if input.isSessionAwake { return "Listening for follow-ups" }
            return "Listening for \u{201C}\(input.wakePhrase)\u{201D}"
        }
    }

    /// A command cut to a few words for the status line ("summarize this page and…").
    static func shortTask(_ command: String, maxLength: Int = 34) -> String? {
        let clean = command
            .replacingOccurrences(of: "\n", with: " ")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        guard !clean.isEmpty else { return nil }
        guard clean.count > maxLength else { return clean }
        let cut = clean.prefix(maxLength)
        let wordEnd = cut.lastIndex(of: " ").map { cut[..<$0] } ?? cut
        let trimmed = wordEnd.trimmingCharacters(in: CharacterSet.whitespaces.union(.punctuationCharacters))
        return (trimmed.isEmpty ? String(cut) : trimmed) + "\u{2026}"
    }

    // MARK: - Alerts

    static func alerts(_ input: MenuBarPanelInputs) -> [MenuBarPanelAlert] {
        var alerts: [MenuBarPanelAlert] = []
        if let note = input.micFailureNote?.trimmingCharacters(in: .whitespacesAndNewlines) {
            alerts.append(input.isMicAccessDenied ? .micBlocked(note: note) : .micFailed(note: note))
        } else if input.isPausedForLock {
            alerts.append(.pausedForLock)
        } else if input.isOpenMicHeldForMedia {
            alerts.append(.mediaHoldsOpenMic)
        }
        let stale = PermissionRepair.staleKinds(
            hasCompletedOnboarding: input.hasCompletedOnboarding,
            accessibility: input.hasAccessibility,
            screenRecording: input.hasScreenRecording
        )
        if !stale.isEmpty {
            alerts.append(.permissionsStale(stale))
        }
        if let tag = input.updateTag?.trimmingCharacters(in: .whitespacesAndNewlines), !tag.isEmpty {
            alerts.append(.update(tag: tag))
        } else if case .ready(let version) = input.updateStatus {
            alerts.append(.updateReady(version: version))
        }
        return alerts
    }

    // MARK: - Model

    /// The model the next command goes to. Follows the same order as the orchestrator's provider
    /// route: the chosen provider first, then the other configured ones (OpenRouter, the ChatGPT plan,
    /// DeepSeek and Gemini never fall back to another provider).
    static func model(_ input: MenuBarPanelInputs) -> Model {
        let customEndpoint = CustomOpenAIClient.resolvedEndpointURL(from: input.customBaseURL)
        let customModel = input.customModelID.trimmingCharacters(in: .whitespacesAndNewlines)
        let customIsLocal = customEndpoint.map(CustomOpenAIClient.isLocalEndpoint) ?? false
        let customReady = customEndpoint != nil && !customModel.isEmpty && (customIsLocal || input.hasCustomKey)

        func anthropic(_ status: Model.Status) -> Model {
            let name = AnthropicCatalog.displayName(input.anthropicModelID)
            return Model(name: name, place: "Anthropic", title: "\(name) \u{00B7} Anthropic", provider: .anthropic, status: status,
                         choices: AnthropicCatalog.models.map { Model.Choice(id: $0, name: AnthropicCatalog.displayName($0), isCurrent: $0 == input.anthropicModelID) })
        }
        func openAI(_ status: Model.Status) -> Model {
            let name = displayName(forModelID: input.openAIModelID)
            return Model(name: name, place: "OpenAI", title: "\(name) \u{00B7} OpenAI", provider: .openAI, status: status,
                         choices: [Model.Choice(id: input.openAIModelID, name: name, isCurrent: true)])
        }
        func custom(_ status: Model.Status) -> Model {
            let name = customModel.isEmpty ? "Custom model" : customModel
            let host = customEndpoint?.host ?? ""
            let place = customIsLocal ? "Local" : (host.isEmpty ? "Custom endpoint" : host)
            let title = customIsLocal ? "Local: \(name)" : "\(name) \u{00B7} \(place)"
            return Model(name: name, place: place, title: title, provider: .custom, status: status,
                         choices: [Model.Choice(id: customModel, name: name, isCurrent: true)])
        }

        var model: Model
        switch input.providerChoice {
        case .openRouter:
            let id = input.openRouterModelID.trimmingCharacters(in: .whitespacesAndNewlines)
            let name = id.isEmpty ? "No model chosen" : displayName(forModelID: id)
            // The quick picks are always there, with what each is best at, as in Settings.
            var choices = OpenRouterCatalog.quickPicks.map {
                Model.Choice(id: $0.id, name: $0.title, isCurrent: $0.id == id.lowercased())
            }
            if !choices.contains(where: \.isCurrent) { choices.insert(Model.Choice(id: id, name: name, isCurrent: true), at: 0) }
            model = Model(
                name: name, place: "OpenRouter", title: "\(name) \u{00B7} OpenRouter", provider: .openRouter,
                status: !input.hasOpenRouterKey ? .missingKey : (id.isEmpty ? .notSetUp : .ready),
                choices: id.isEmpty ? [] : choices
            )
        case .pro:
            let name = displayName(forModelID: input.proModelID)
            model = Model(
                name: name, place: BensonPro.name, title: BensonPro.name, provider: .pro, status: input.hasPro ? .ready : .signedOut,
                choices: [Model.Choice(id: input.proModelID, name: name, isCurrent: true)]
            )
        case .chatGPT:
            let id = ChatGPTPlanCatalog.selection(input.chatGPTModelID, in: input.chatGPTModels)
            var choices = input.chatGPTModels.map { Model.Choice(id: $0.id, name: $0.name, isCurrent: $0.id == id) }
            if choices.isEmpty { choices = [Model.Choice(id: id, name: displayName(forModelID: id), isCurrent: true)] }
            let name = choices.first(where: \.isCurrent)?.name ?? displayName(forModelID: id)
            model = Model(
                name: name, place: "ChatGPT plan", title: "\(name) \u{00B7} ChatGPT plan", provider: .chatGPT,
                status: input.hasChatGPTSignIn ? .ready : .signedOut, choices: choices
            )
        case .deepSeek:
            let name = DeepSeekCatalog.displayName(input.deepSeekModelID)
            model = Model(
                name: name, place: "DeepSeek", title: "\(name) \u{00B7} DeepSeek", provider: .deepSeek,
                status: input.hasDeepSeekKey ? .ready : .missingKey,
                choices: DeepSeekCatalog.models.map { Model.Choice(id: $0, name: DeepSeekCatalog.displayName($0), isCurrent: $0 == input.deepSeekModelID) }
            )
        case .gemini:
            let name = GeminiCatalog.displayName(input.geminiModelID)
            model = Model(
                name: name, place: "Google", title: "\(name) \u{00B7} Google", provider: .gemini,
                status: input.hasGeminiKey ? .ready : .missingKey,
                choices: GeminiCatalog.models.map { Model.Choice(id: $0, name: GeminiCatalog.displayName($0), isCurrent: $0 == input.geminiModelID) }
            )
        case .openAI:
            if input.hasOpenAIKey { model = openAI(.ready) }
            else if input.hasAnthropicKey { model = anthropic(.ready) }
            else if customReady { model = custom(.ready) }
            else { model = openAI(.missingKey) }
        case .custom:
            if customReady { model = custom(.ready) }
            else if input.hasAnthropicKey { model = anthropic(.ready) }
            else if input.hasOpenAIKey { model = openAI(.ready) }
            else { model = custom(customEndpoint == nil || customModel.isEmpty ? .notSetUp : .missingKey) }
        case .anthropic, .auto:
            if input.hasAnthropicKey { model = anthropic(.ready) }
            else if input.hasOpenAIKey { model = openAI(.ready) }
            else if customReady { model = custom(.ready) }
            else { model = anthropic(.missingKey) }
        }

        if model.status == .ready, hasRecentKeyProblem(input) {
            model.status = .keyRejected
        }
        return model
    }

    static func images(_ input: MenuBarPanelInputs) -> Images? {
        let isPro = input.providerChoice == .pro && input.hasPro
        let there = ImageModels.there(hasOpenRouterKey: input.hasOpenRouterKey, hasOpenAIKey: input.hasOpenAIKey, isPro: isPro)
        guard let used = ImageModels.inUse(
            picked: input.imageModelID, prefersOpenAI: input.providerChoice == .openAI, hasOpenRouterKey: input.hasOpenRouterKey, hasOpenAIKey: input.hasOpenAIKey, isPro: isPro
        ) else { return nil }
        let isPicked = used.id == input.imageModelID, quality = used.hasQualities ? input.imageQuality : .automatic
        let chosen = [isPicked ? used.name : nil, quality == .automatic ? nil : quality.name].compactMap { $0 }
        return Images(
            title: "Images: \(chosen.isEmpty ? "Automatic" : chosen.joined(separator: ", "))",
            models: [Model.Choice(id: "", name: "Automatic", isCurrent: !isPicked)] + there.map { Model.Choice(id: $0.id, name: $0.name, isCurrent: isPicked && $0.id == used.id) },
            qualities: used.hasQualities ? ImageQuality.allCases.map { Model.Choice(id: $0.rawValue, name: $0.name, isCurrent: $0 == quality) } : []
        )
    }

    /// True while the last request was turned down for its key and nothing was asked since.
    static func hasRecentKeyProblem(_ input: MenuBarPanelInputs) -> Bool {
        guard let error = input.lastError, isKeyProblem(error), let at = input.lastErrorAt else { return false }
        let age = input.now.timeIntervalSince(at)
        guard age >= -60, age < 3_600 else { return false }
        if let asked = input.lastHeardCommandAt, asked > at { return false }
        return true
    }

    /// Whether a recorded failure says the provider rejected the key (the wording ErrorPresenter
    /// and LLMErrorClassifier use).
    static func isKeyProblem(_ message: String) -> Bool {
        let low = message.lowercased()
        if low.contains(ErrorPresenter.customKeyRejectedMessage.lowercased()) { return true }
        return ["rejected your api key", "api key was rejected", "key is not allowed"].contains { low.contains($0) }
    }

    /// A readable name for a model ID: "claude-haiku-5-5" → "Claude Haiku 5.5",
    /// "openai/gpt-6.1-terra" → "GPT-6.1 Terra".
    static func displayName(forModelID raw: String) -> String {
        var id = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if let slash = id.lastIndex(of: "/") {
            id = String(id[id.index(after: slash)...])
        }
        if let colon = id.firstIndex(of: ":") {
            id = String(id[..<colon])
        }
        guard !id.isEmpty else { return raw }
        let tokens = id.split(whereSeparator: { $0 == "-" || $0 == "_" || $0 == " " }).map(String.init)
        var words: [String] = []
        for token in tokens {
            let isNumber = token.allSatisfy { $0.isNumber || $0 == "." } && token.first?.isNumber == true
            // Dated snapshots ("20250929", "1214" for 14 December) say nothing to a person.
            if token.count >= 6 && token.allSatisfy(\.isNumber) { continue }
            if token.count == 4, words.count > 1, let day = Int(token), (1...12).contains(day / 100), (1...31).contains(day % 100) { continue }
            if let last = words.last, last == "GPT", token.first?.isNumber == true {
                words[words.count - 1] = "GPT-\(token)"
                continue
            }
            if isNumber, let last = words.last {
                if last.allSatisfy({ $0.isNumber || $0 == "." }), !last.contains("."), token.count <= 2, last.count <= 2 {
                    words[words.count - 1] = "\(last).\(token)"
                    continue
                }
            }
            if token.lowercased() == "gpt" {
                words.append("GPT")
            } else if token.first?.isNumber == true, token.last?.lowercased() == "b" {
                // Parameter counts: "72b" → "72B".
                words.append(token.uppercased())
            } else if token.first?.isNumber == true {
                words.append(token)
            } else {
                words.append(token.lowercased() == "deepseek" ? "DeepSeek" : token.prefix(1).uppercased() + token.dropFirst())
            }
        }
        return words.isEmpty ? raw : words.joined(separator: " ")
    }

    // MARK: - Formatting

    /// Dollars with two decimals; a tiny non-zero amount reads "<$0.01" instead of "$0.00".
    static func dollars(_ usd: Double) -> String {
        guard usd.isFinite, usd > 0 else { return "$0.00" }
        if usd < 0.005 { return "<$0.01" }
        return String(format: "$%.2f", usd)
    }
}

extension SimpleEffortLevel {
    /// The next level left (-1) or right (+1), stopping at the ends.
    func stepped(by step: Int) -> SimpleEffortLevel {
        let all = Self.allCases
        guard let index = all.firstIndex(of: self) else { return self }
        return all[min(max(index + step, 0), all.count - 1)]
    }
}
