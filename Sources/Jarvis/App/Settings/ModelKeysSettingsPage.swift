import Security
import SwiftUI

/// Provider (Anthropic, OpenAI by key or on a ChatGPT plan, OpenRouter, DeepSeek, or a local or custom endpoint), API keys (saved to
/// the Keychain and checked right away), model and effort. Show advanced holds the click scale for custom models, the one
/// provider-specific option of the provider in use, and the optional helper keys.
struct ModelKeysSettingsPage: View {
    @ObservedObject var appState: AppState
    @EnvironmentObject private var navigator: SettingsNavigator

    enum Field: Hashable {
        case anthropicKey, openAIKey, openRouterKey, deepSeekKey, customBaseURL, customModelID, customKey, jevKey, geminiDecisionKey
    }

    /// Which section last produced a key message, so it shows next to the field that caused it.
    enum NoteContext {
        case main, custom, helpers
    }

    @FocusState private var focusedField: Field?
    @AppStorage(ImageSettings.modelKey) private var imageModel = ""
    @AppStorage(ImageSettings.qualityKey) private var imageQuality = ""
    @AppStorage(ImageSettings.cloudFailoverKey) private var cloudFailover = true
    @AppStorage(ImageSettings.keptKey) private var keptMinutes = ImageSettings.keptDefault
    @State private var openAIInput = ""
    @State private var openRouterInput = ""
    @State private var anthropicInput = ""
    @State private var deepSeekInput = ""
    @State private var customKeyInput = ""
    @State private var jevKeyInput = ""
    @State private var geminiDecisionKeyInput = ""
    @State private var keyStatusNote = ""
    @State private var keyStatusContext: NoteContext = .main
    @State private var keyStatusIsProblem = false
    @State private var isCheckingKey = false
    @State private var verifyKeyGeneration = 0
    @State private var detectedModels: [String] = []
    @State private var detectedModelsBaseURL = ""
    @State private var endpointStatusNote = ""
    @State private var isDetectingModels = false
    @StateObject private var openRouterSignIn = OpenRouterSignInController()
    @StateObject private var chatGPTSignIn = ChatGPTSignInController()

    var body: some View {
        SettingsForm(page: .modelAndKeys) {
            providerSection
            if appState.providerChoice == .custom {
                CustomEndpointSection(
                    appState: appState,
                    focusedField: $focusedField,
                    customKeyInput: $customKeyInput,
                    detectedModels: $detectedModels,
                    detectedModelsBaseURL: $detectedModelsBaseURL,
                    endpointStatusNote: $endpointStatusNote,
                    isDetectingModels: $isDetectingModels,
                    keyStatusNote: keyNote(for: .custom),
                    keyStatusIsWarning: keyNoteIsWarning,
                    isCheckingKey: isCheckingKey && keyStatusContext == .custom,
                    onSaveKey: saveCustomKey,
                    onClearKey: clearCustomKey,
                    onDismissFocus: dismissFocus
                )
            }
            effortSection
            imageSection

            SettingsAdvancedToggle(page: .modelAndKeys)
            if navigator.isAdvancedExpanded(.modelAndKeys) {
                if appState.providerChoice == .custom {
                    clickCoordinatesSection
                }
                providerOptionSection
                helperKeysSection
            }
        }
        .onReceive(NotificationCenter.default.publisher(for: .bensonSettingsWindowClosed)) { _ in
            cancelPendingKeyVerification()
            openRouterSignIn.cancel()
            chatGPTSignIn.cancel()
            openAIInput = ""
            openRouterInput = ""
            anthropicInput = ""
            deepSeekInput = ""
            customKeyInput = ""
            jevKeyInput = ""
            geminiDecisionKeyInput = ""
            keyStatusNote = ""
            detectedModels = []
            detectedModelsBaseURL = ""
            endpointStatusNote = ""
        }
    }

    // MARK: - Key status note

    private func keyNote(for context: NoteContext) -> String? {
        guard !keyStatusNote.isEmpty, keyStatusContext == context else { return nil }
        return keyStatusNote
    }

    private var keyNoteIsWarning: Bool {
        keyStatusNote.hasPrefix("Could not save") || keyStatusNote.hasPrefix("Could not remove") || keyStatusIsProblem
    }

    private func setNote(_ note: String, _ context: NoteContext) {
        keyStatusNote = note
        keyStatusContext = context
    }

    @ViewBuilder
    private func keyStatusRow(_ context: NoteContext) -> some View {
        if let note = keyNote(for: context) {
            HStack(spacing: 6) {
                if isCheckingKey {
                    ProgressView().controlSize(.small)
                        .accessibilityLabel("Checking key")
                }
                SettingsNote(
                    text: note,
                    systemImage: keyNoteIsWarning ? "exclamationmark.triangle.fill" : nil,
                    tint: keyNoteIsWarning ? .orange : .secondary
                )
            }
        }
    }

    // MARK: - Provider and key

    private var providerSection: some View {
        Section {
            SettingsNote(text: OpenRouterCatalog.bestInOurTests, systemImage: "star.fill", tint: .accentColor)
            Picker(selection: Binding(get: { appState.providerChoice.listed }, set: { appState.pickProvider($0) })) {
                Text("OpenRouter (recommended)").tag(LLMProviderChoice.openRouter)
                Text("Anthropic").tag(LLMProviderChoice.anthropic)
                Text("OpenAI").tag(LLMProviderChoice.openAI)
                Text("DeepSeek").tag(LLMProviderChoice.deepSeek)
                Text("Local or custom").tag(LLMProviderChoice.custom)
            } label: {
                SettingLabel(
                    title: "Provider",
                    detail: appState.providerChoice == .custom
                        ? "Any OpenAI-compatible server, such as Ollama, LM Studio, MLX or vLLM. Experimental."
                        : nil
                )
            }
            .accessibilityLabel("Provider")
            .settingAnchor(SettingsIndex.provider)
            .onChange(of: appState.providerChoice) { _, _ in
                cancelPendingKeyVerification()
                openRouterSignIn.cancel()
                chatGPTSignIn.cancel()
                keyStatusNote = ""
                openRouterInput = ""
                deepSeekInput = ""
                dismissFocus()
            }

            if appState.providerChoice.listed == .openAI { openAIAccessRow }
            switch appState.providerChoice {
            case .openRouter:
                if !appState.hasOpenRouterKey {
                    openRouterSignInRow
                }
                openRouterKeyRow
                keyStatusRow(.main)
                openRouterQuickPicks
                OpenRouterModelPicker(selection: $appState.openRouterModelID, listHeight: 190)
                    .settingAnchor(SettingsIndex.openRouterModel)
            case .openAI:
                SettingsRow(title: "Model", detail: "The OpenAI model \(AssistantName.current) uses.") {
                    SettingsStatusBadge(text: "GPT-6 Luna", tint: .secondary)
                }
                SettingsKeyRow(
                    title: "OpenAI API key",
                    detail: "Stored in your Keychain and sent only to OpenAI.",
                    placeholder: "sk-...",
                    isSaved: appState.hasOpenAIKey,
                    input: $openAIInput,
                    focus: $focusedField,
                    field: .openAIKey,
                    entry: SettingsIndex.apiKey,
                    onSave: saveOpenAIKey,
                    onClear: {
                        cancelPendingKeyVerification()
                        KeychainStore.delete(.openAI)
                        appState.refreshKeychainStatus()
                        setNote("OpenAI key removed.", .main)
                        dismissFocus()
                    }
                )
                keyStatusRow(.main)
            case .chatGPT:
                ChatGPTPlanRows(appState: appState, signIn: chatGPTSignIn)
            case .deepSeek:
                deepSeekRows
            case .custom:
                EmptyView()
            default:
                SettingsRow(title: "Model", detail: "The Claude model \(AssistantName.current) uses.") {
                    SettingsStatusBadge(text: "Claude Haiku 5.5", tint: .accentColor)
                }
                SettingsKeyRow(
                    title: "Anthropic API key",
                    detail: "Stored in your Keychain and sent only to Anthropic.",
                    placeholder: "sk-ant-...",
                    isSaved: appState.hasAnthropicKey,
                    input: $anthropicInput,
                    focus: $focusedField,
                    field: .anthropicKey,
                    entry: SettingsIndex.apiKey,
                    onSave: saveAnthropicKey,
                    onClear: {
                        cancelPendingKeyVerification()
                        KeychainStore.delete(.anthropic)
                        appState.refreshKeychainStatus()
                        setNote("Anthropic key removed.", .main)
                        dismissFocus()
                    }
                )
                keyStatusRow(.main)
            }
            if showsJevKeyWithProvider { jevKeyRow(note: .main) }
        } header: {
            Text("Provider")
        }
    }

    /// OpenAI by key or on the user's own plan. Only the rows of the one that is chosen show below.
    private var openAIAccessRow: some View {
        Picker(selection: $appState.providerChoice) {
            Text("API key").tag(LLMProviderChoice.openAI)
            Text("ChatGPT plan").tag(LLMProviderChoice.chatGPT)
        } label: {
            SettingLabel(
                title: "Use OpenAI with",
                detail: appState.providerChoice == .chatGPT ? "Beta. Counts toward ChatGPT Plus or Pro. No API key. Quite slow, because answers stream slowly on a plan. For speed, pick OpenRouter." : "You pay OpenAI for what \(AssistantName.current) uses."
            )
        }
        .pickerStyle(.segmented)
        .accessibilityLabel("Use OpenAI with")
        .settingAnchor(SettingsIndex.chatGPTSignIn)
    }

    /// The main way to connect OpenRouter: one browser approval instead of copying a key.
    private var openRouterSignInRow: some View {
        SettingsRow(
            title: "Sign in with OpenRouter",
            detail: openRouterSignIn.failureMessage ?? (openRouterSignIn.isWaiting
                ? "Approve Benson in your browser. The new key goes to your Keychain."
                : "Opens OpenRouter in your browser and saves a key for your account to your Keychain."),
            detailTint: openRouterSignIn.failureMessage != nil ? .orange : nil,
            entry: SettingsIndex.openRouterSignIn
        ) {
            if openRouterSignIn.isWaiting {
                ProgressView()
                    .controlSize(.small)
                    .accessibilityLabel("Waiting for the browser")
                Button("Cancel") { openRouterSignIn.cancel() }
            } else {
                Button("Sign In") { startOpenRouterSignIn() }
                    .buttonStyle(.borderedProminent)
            }
        }
    }

    private func startOpenRouterSignIn() {
        cancelPendingKeyVerification()
        keyStatusNote = ""
        openRouterInput = ""
        dismissFocus()
        openRouterSignIn.start { _ in
            setNote("Signed in. OpenRouter key saved.", .main)
        }
    }

    private var openRouterKeyRow: some View {
        SettingsKeyRow(
            title: appState.hasOpenRouterKey ? "OpenRouter API key" : "Or paste a key",
            detail: "Stored in your Keychain and sent only to OpenRouter.",
            placeholder: "sk-or-v1-…",
            isSaved: appState.hasOpenRouterKey,
            input: $openRouterInput,
            focus: $focusedField,
            field: .openRouterKey,
            entry: SettingsIndex.apiKey,
            onSave: {
                let savedKey = openRouterInput.trimmingCharacters(in: .whitespacesAndNewlines)
                guard !savedKey.isEmpty else { return }
                let status = KeychainStore.saveWithStatus(savedKey, for: .openRouter)
                guard status == errSecSuccess else {
                    cancelPendingKeyVerification()
                    setNote("Could not save key: \(KeychainStore.describeError(status))", .main)
                    return
                }
                openRouterInput = ""
                appState.refreshKeychainStatus()
                setNote("OpenRouter key saved.", .main)
                dismissFocus()
                verifySavedKey(savedKey, provider: .openRouter, context: .main)
            },
            onClear: {
                cancelPendingKeyVerification()
                let removed = KeychainStore.delete(.openRouter)
                setNote(removed ? "OpenRouter key removed." : "Could not remove OpenRouter key.", .main)
                appState.refreshKeychainStatus()
                dismissFocus()
            }
        )
    }

    // MARK: - DeepSeek

    @ViewBuilder
    private var deepSeekRows: some View {
        Picker(selection: $appState.deepSeekModelID) {
            ForEach(DeepSeekCatalog.models, id: \.self) { Text(DeepSeekCatalog.displayName($0)).tag($0) }
        } label: {
            SettingLabel(title: "Model", detail: DeepSeekCatalog.modelNote(appState.deepSeekModelID))
        }
        .accessibilityLabel("DeepSeek model")
        .settingAnchor(SettingsIndex.deepSeekModel)
        SettingsKeyRow(
            title: "DeepSeek API key",
            detail: "Stored in your Keychain and sent only to DeepSeek.",
            placeholder: "sk-...",
            isSaved: appState.hasDeepSeekKey,
            input: $deepSeekInput,
            focus: $focusedField,
            field: .deepSeekKey,
            entry: SettingsIndex.apiKey,
            onSave: saveDeepSeekKey,
            onClear: {
                cancelPendingKeyVerification()
                let removed = KeychainStore.delete(.deepSeek)
                setNote(removed ? "DeepSeek key removed." : "Could not remove DeepSeek key.", .main)
                appState.refreshKeychainStatus()
                dismissFocus()
            }
        )
        keyStatusRow(.main)
        if !appState.hasDeepSeekKey, let url = URL(string: DeepSeekCatalog.keyURL) {
            Link("Get a DeepSeek key", destination: url)
        }
    }

    private func saveDeepSeekKey() {
        let savedKey = deepSeekInput.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !savedKey.isEmpty else { return }
        let status = KeychainStore.saveWithStatus(savedKey, for: .deepSeek)
        guard status == errSecSuccess else {
            cancelPendingKeyVerification()
            setNote("Could not save key: \(KeychainStore.describeError(status))", .main)
            return
        }
        deepSeekInput = ""
        appState.refreshKeychainStatus()
        setNote("DeepSeek key saved.", .main)
        dismissFocus()
        verifySavedKey(savedKey, provider: .deepSeek, context: .main)
    }

    // MARK: - OpenRouter quick picks

    private var openRouterQuickPicks: some View {
        LabeledContent {
            HStack(spacing: 5) {
                ForEach(OpenRouterCatalog.quickPicks) { pick in
                    let isSelected = appState.openRouterModelID.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() == pick.id
                    Button(pick.title) {
                        appState.openRouterModelID = pick.id
                        dismissFocus()
                    }
                    .font(.system(size: 11, weight: isSelected ? .semibold : .regular))
                    .buttonStyle(.bordered)
                    .tint(isSelected ? Color.accentColor : nil)
                    .controlSize(.small)
                    .help(pick.prefersFastestProvider ? "\(pick.id), on the fastest provider" : pick.id)
                    .accessibilityAddTraits(isSelected ? .isSelected : [])
                }
            }
        } label: {
            SettingLabel(title: "Quick pick", detail: "DeepSeek runs on OpenRouter\u{2019}s ultrafast tier, so it is the fastest and costs a little more per task. It runs only at American companies that OpenRouter lists as zero data retention, never at DeepSeek itself.")
        }
    }

    private func saveOpenAIKey() {
        let savedKey = openAIInput
        let status = KeychainStore.saveWithStatus(openAIInput, for: .openAI)
        if status == errSecSuccess {
            openAIInput = ""
            appState.refreshKeychainStatus()
            setNote("OpenAI key saved.", .main)
            dismissFocus()
            verifySavedKey(savedKey, provider: .openAI, context: .main)
        } else {
            cancelPendingKeyVerification()
            setNote("Could not save key: \(KeychainStore.describeError(status))", .main)
        }
    }

    private func saveAnthropicKey() {
        let savedKey = anthropicInput
        let status = KeychainStore.saveWithStatus(anthropicInput, for: .anthropic)
        if status == errSecSuccess {
            anthropicInput = ""
            appState.refreshKeychainStatus()
            setNote("Anthropic key saved.", .main)
            dismissFocus()
            verifySavedKey(savedKey, provider: .anthropic, context: .main)
        } else {
            cancelPendingKeyVerification()
            setNote("Could not save key: \(KeychainStore.describeError(status))", .main)
        }
    }

    // MARK: - Effort

    private var simpleEffortBinding: Binding<SimpleEffortLevel> {
        Binding(
            get: { SimpleEffortLevel(effort: appState.reasoningEffort) },
            set: { appState.reasoningEffort = $0.effort }
        )
    }

    private var effortSection: some View {
        Section("Thinking") {
            Picker(selection: simpleEffortBinding) {
                ForEach(SimpleEffortLevel.allCases) { level in
                    Text(level.displayName).tag(level)
                }
            } label: {
                SettingLabel(
                    title: "Effort",
                    detail: appState.providerChoice == .deepSeek ? DeepSeekCatalog.effortNote : SimpleEffortLevel(effort: appState.reasoningEffort).detail
                )
            }
            .pickerStyle(.segmented)
            .accessibilityLabel("Effort")
            .help("How hard the model thinks before acting. You can also say it, for example \u{201C}thorough effort\u{201D}.")
            .settingAnchor(SettingsIndex.effort)
        }
    }

    // MARK: - Images

    private var localImageUnavailableReason: String? {
        let minimum = LocalImageModel.klein4B.minimumRAMGB
        if LocalImageDisk.physicalMemoryGB() < minimum { return "Needs a \(minimum) GB Mac." }
        if appState.isLocalImageDownloading { return "Downloading…" }
        return LocalImageEngine.isModelReady() ? nil : "Download in Settings > On this Mac."
    }

    private var imageSection: some View {
        Section {
            Picker(selection: $imageModel) {
                Text("Automatic").tag("")
                ForEach(ImageModels.all.filter { $0.provider != .local }) { model in
                    Text("\(model.name) (\(model.provider.rawValue))").tag(model.id)
                }
                Section("On this Mac") {
                    ForEach(ImageModels.all.filter { $0.provider == .local }) { model in
                        if let reason = localImageUnavailableReason {
                            Text("\(model.name) — \(reason)").tag(model.id).disabled(true)
                        } else {
                            Text("\(model.name) (\(model.provider.rawValue))").tag(model.id)
                        }
                    }
                }
            } label: {
                SettingLabel(title: "Image model", detail: "Say \u{201C}make an image of\u{2026}\u{201D} and it appears under the bar. Cloud models need an OpenRouter or OpenAI key.")
            }
            .settingAnchor(SettingsIndex.imageModel)
            SettingsNote(text: "Local models run on this Mac — nothing leaves it, no key, no cost.", systemImage: "desktopcomputer", tint: .secondary)
            // Only where a local model exists to fail over from (spec §5.10).
            if appState.isLocalImageInstalled || LocalImageEngine.isModelReady() {
                SettingsToggle(
                    title: "Cloud failover",
                    detail: "When this Mac cannot make an image, a cloud model can instead. The words and the image go to that provider.",
                    isOn: $cloudFailover,
                    entry: SettingsIndex.imageCloudFailover
                )
            }
            Picker(selection: $imageQuality) {
                ForEach(ImageQuality.allCases, id: \.rawValue) { Text($0.name).tag($0.rawValue) }
            } label: {
                SettingLabel(title: "Image quality", detail: "Best shows more detail, takes longer and costs more. Fast is the cheapest.")
            }
            .settingAnchor(SettingsIndex.imageQuality)
            Picker(selection: $keptMinutes) {
                ForEach(ImageSettings.kept, id: \.minutes) { Text($0.name).tag($0.minutes) }
            } label: {
                SettingLabel(title: "Keep images", detail: "The ones you save go to Downloads and stay there.")
            }
            .settingAnchor(SettingsIndex.keepImages)
            .onChange(of: keptMinutes) { ImageDesk.shared.deleteOld() }
        } header: {
            Text("Images")
        }
    }

    // MARK: - Advanced

    private var coordinateDetail: String {
        if appState.customCoordinateSpace == .auto {
            let resolved = appState.customCoordinateSpace.resolved(
                modelID: appState.customModelID,
                baseURL: appState.customBaseURL
            )
            return "The scale the model answers clicks in. Auto is using \(resolved.shortLabel) for this model."
        }
        return "The scale the model answers clicks in."
    }

    /// Only for a local or custom model: Auto already picks the scale by model family.
    private var clickCoordinatesSection: some View {
        Section("Local or custom model") {
            Picker(selection: $appState.customCoordinateSpace) {
                ForEach(ModelCoordinateSpace.allCases) { space in
                    Text(space.shortLabel).tag(space)
                }
            } label: {
                SettingLabel(title: "Click coordinates", detail: coordinateDetail)
            }
            .pickerStyle(.segmented)
            .help("Click coordinate scale for custom models. Auto picks 0-1000 for Gemini, Qwen3+, Holo, and GUI-Owl; 0-1 for Moondream; exact pixels otherwise.")
            .accessibilityLabel("Click coordinates")
            .settingAnchor(SettingsIndex.clickCoordinates)
        }
    }

    /// The one option that only matters for the provider in use, shown only for it.
    @ViewBuilder
    private var providerOptionSection: some View {
        switch appState.providerChoice {
        case .openAI:
            Section("OpenAI") {
                SettingsToggle(
                    title: "GPT-6.1 Terra for screenshots",
                    detail: "Stronger vision on steps with a screenshot, at about 10 times the token price of GPT-6 Luna.",
                    isOn: $appState.openAIUseTerraForVision,
                    entry: SettingsIndex.openAITerra
                )
            }
        case .anthropic, .auto:
            Section("Anthropic") {
                SettingsToggle(
                    title: "Server-side web search",
                    detail: "Experimental. Search results arrive in the same reply for $10 per 1,000 searches on top of tokens. \(AssistantName.current)'s own search works without it.",
                    isOn: $appState.anthropicServerWebSearch,
                    entry: SettingsIndex.serverWebSearch
                )
            }
        case .openRouter, .custom:
            if SettingsIndex.usesNonClaudeModel(provider: appState.providerChoice, openRouterModelID: appState.openRouterModelID) {
                Section("Models other than Claude") {
                    SettingsToggle(
                        title: "Numbered marks",
                        detail: "Experimental. Labels controls on screenshots so this model can click by number.",
                        isOn: $appState.numberedMarksForCustomModels,
                        entry: SettingsIndex.numberedMarks
                    )
                }
            }
        case .deepSeek:
            EmptyView()
        case .chatGPT:
            if let model = appState.chatGPTModel, model.offersFastMode {
                Section("ChatGPT plan") {
                    SettingsToggle(
                        title: "Fast mode",
                        detail: "\(model.name) answers sooner and uses your plan faster.",
                        isOn: $appState.chatGPTFastMode,
                        entry: SettingsIndex.chatGPTFastMode
                    )
                }
            }
        }
    }

    private var helperKeysSection: some View {
        Section {
            SettingsKeyRow(
                title: "Gemini Decision 2",
                detail: appState.hasGeminiDecisionKey
                    ? "On: ~140 ms side-talk filter, faster button picking and an injection guard" + (appState.geminiDecisionCallsCount > 0 ? " (\(appState.geminiDecisionCallsCount) calls)." : ".")
                    : "Optional. Filters background chatter, picks buttons faster and checks for prompt injection.",
                placeholder: "Google AI Studio key",
                isSaved: appState.hasGeminiDecisionKey,
                input: $geminiDecisionKeyInput,
                focus: $focusedField,
                field: .geminiDecisionKey,
                entry: SettingsIndex.helperKeys,
                onSave: {
                    cancelPendingKeyVerification()
                    let status = KeychainStore.saveWithStatus(geminiDecisionKeyInput, for: .geminiDecision)
                    if status == errSecSuccess {
                        geminiDecisionKeyInput = ""
                        appState.refreshKeychainStatus()
                        setNote("Gemini Decision 2 key saved.", .helpers)
                        dismissFocus()
                    } else {
                        setNote("Could not save key: \(KeychainStore.describeError(status))", .helpers)
                    }
                },
                onClear: {
                    cancelPendingKeyVerification()
                    KeychainStore.delete(.geminiDecision)
                    appState.refreshKeychainStatus()
                    setNote("Gemini Decision 2 key removed.", .helpers)
                    dismissFocus()
                }
            )
            if !showsJevKeyWithProvider { jevKeyRow(note: .helpers) }
            keyStatusRow(.helpers)
        } header: {
            Text("Helper keys")
        } footer: {
            Text("Optional keys that make \(AssistantName.current) faster and more accurate. With one saved, \(AssistantName.current) also starts the model while it checks open-mic speech. Each key stays in your Keychain.")
                .foregroundStyle(.secondary)
        }
    }

    /// OpenRouter has the same small model with its own key, and a server of the user's own is meant to stay by itself.
    private var showsJevKeyWithProvider: Bool { ![.openRouter, .custom].contains(appState.providerChoice) }

    private func jevKeyRow(note: NoteContext) -> some View {
        SettingsKeyRow(
            title: "Jev key",
            detail: appState.hasJevKey
                ? "On: tells when you mean \(AssistantName.current) and finds icons faster" + (appState.jevCallsCount > 0 ? " (\(appState.jevCallsCount) calls)." : ".")
                : (showsJevKeyWithProvider ? "Recommended" : "Optional") + ". Helps \(AssistantName.current) tell when you mean it while other people talk. From typesafe.ai.",
            placeholder: "TypeSafe Jev key",
            isSaved: appState.hasJevKey,
            input: $jevKeyInput,
            focus: $focusedField,
            field: .jevKey,
            entry: SettingsIndex.jevKey,
            onSave: {
                cancelPendingKeyVerification()
                let status = KeychainStore.saveWithStatus(jevKeyInput, for: .jev)
                if status == errSecSuccess {
                    jevKeyInput = ""
                    appState.refreshKeychainStatus()
                    setNote("Jev key saved.", note)
                    dismissFocus()
                } else {
                    setNote("Could not save key: \(KeychainStore.describeError(status))", note)
                }
            },
            onClear: {
                cancelPendingKeyVerification()
                KeychainStore.delete(.jev)
                appState.refreshKeychainStatus()
                setNote("Jev key removed.", note)
                dismissFocus()
            }
        )
    }

    // MARK: - Custom endpoint key handlers

    private func saveCustomKey() {
        let savedKey = customKeyInput.trimmingCharacters(in: .whitespacesAndNewlines)
        let status = KeychainStore.saveWithStatus(savedKey, for: .custom)
        if status == errSecSuccess {
            customKeyInput = ""
            appState.refreshKeychainStatus()
            setNote("Custom key saved.", .custom)
            dismissFocus()
            if !savedKey.isEmpty,
               !appState.customBaseURL.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                verifySavedKey(savedKey, provider: .custom(baseURL: appState.customBaseURL), context: .custom)
            } else {
                cancelPendingKeyVerification()
            }
        } else {
            cancelPendingKeyVerification()
            setNote("Could not save key: \(KeychainStore.describeError(status))", .custom)
        }
    }

    private func clearCustomKey() {
        cancelPendingKeyVerification()
        KeychainStore.delete(.custom)
        appState.refreshKeychainStatus()
        setNote("Custom key removed.", .custom)
        dismissFocus()
    }

    // MARK: - Verification

    private func cancelPendingKeyVerification() {
        verifyKeyGeneration &+= 1
        isCheckingKey = false
        keyStatusIsProblem = false
    }

    /// Checks a freshly saved key with one read-only request, so a typo or an empty
    /// account shows up now instead of on the first real command.
    private func verifySavedKey(_ key: String, provider: APIKeyValidator.Provider, context: NoteContext) {
        verifyKeyGeneration &+= 1
        let generation = verifyKeyGeneration
        isCheckingKey = true
        keyStatusIsProblem = false
        setNote("Key saved. Checking it…", context)
        Task { @MainActor in
            let result = await APIKeyValidator.validate(provider: provider, key: key)
            guard verifyKeyGeneration == generation else { return }
            isCheckingKey = false
            keyStatusIsProblem = result.isProblem
            setNote(result.note, context)
        }
    }

    private func dismissFocus() {
        focusedField = nil
        SettingsActions.dismissFocus()
    }
}
