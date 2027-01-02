import Security
import SwiftUI

/// What Benson thinks with: the model, where it comes from and how hard it thinks, as cards. Behind the Advanced card are the
/// provider (OpenRouter, Anthropic, OpenAI by key or on a ChatGPT plan, DeepSeek, Gemini, or a local or custom endpoint), the keys (saved
/// to the Keychain and checked right away), the one option of the provider in use, and the optional helper key.
struct ModelKeysSettingsPage: View {
    @ObservedObject var appState: AppState
    @EnvironmentObject private var navigator: SettingsNavigator

    enum Field: Hashable {
        case anthropicKey, openAIKey, openRouterKey, deepSeekKey, geminiKey, customBaseURL, customModelID, customKey, jevKey
    }

    /// Which section last produced a key message, so it shows next to the field that caused it.
    enum NoteContext {
        case main, custom, helpers
    }

    @FocusState private var focusedField: Field?
    @State private var isChoosingModel = false
    @State private var openAIInput = ""
    @State private var openRouterInput = ""
    @State private var anthropicInput = ""
    @State private var deepSeekInput = ""
    @State private var geminiInput = ""
    @State private var customKeyInput = ""
    @State private var jevKeyInput = ""
    @State private var keyStatusNote = ""
    @State private var keyStatusContext: NoteContext = .main
    @State private var keyStatusIsProblem = false
    @State private var isCheckingKey = false
    @State private var verifyKeyGeneration = 0
    /// The provider whose key was just checked and works.
    @State private var provedProvider: LLMProviderChoice?
    @State private var detectedModels: [String] = []
    @State private var detectedModelsBaseURL = ""
    @State private var endpointStatusNote = ""
    @State private var isDetectingModels = false
    @StateObject private var openRouterSignIn = OpenRouterSignInController()
    @StateObject private var chatGPTSignIn = ChatGPTSignInController()

    var body: some View {
        Group {
            if navigator.isAdvancedExpanded(.modelAndKeys) { advanced } else { cards }
        }
        .onReceive(NotificationCenter.default.publisher(for: .bensonSettingsWindowClosed)) { _ in
            cancelPendingKeyVerification()
            openRouterSignIn.cancel()
            chatGPTSignIn.cancel()
            openAIInput = ""
            openRouterInput = ""
            anthropicInput = ""
            deepSeekInput = ""
            geminiInput = ""
            customKeyInput = ""
            jevKeyInput = ""
            keyStatusNote = ""
            detectedModels = []
            detectedModelsBaseURL = ""
            endpointStatusNote = ""
        }
    }

    private var cards: some View {
        SettingsCardPage(page: .modelAndKeys) {
            // Without it nothing else here matters.
            if !connection.isThere { connectionCard }
            CardHeading("Which AI")
            modelCards
            if appState.providerChoice == .deepSeek { SettingsNote(text: DeepSeekCatalog.modelNote(appState.deepSeekModelID), systemImage: "info.circle") }
            if appState.providerChoice == .gemini { SettingsNote(text: GeminiCatalog.note, systemImage: "info.circle") }
            if connection.isThere { connectionCard }
            if offersPro { BensonProCard(appState: appState) }
            CardHeading("How hard it thinks")
            effortCards
            if appState.providerChoice == .deepSeek { SettingsNote(text: DeepSeekCatalog.effortNote, systemImage: "info.circle") }
            AdvancedCard(page: .modelAndKeys)
        }
        .sheet(isPresented: $isChoosingModel) { OpenRouterModelPicker(selection: $appState.openRouterModelID) }
    }

    private var advanced: some View {
        SettingsForm(page: .modelAndKeys, isAdvanced: true) {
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
            providerOptionSection
            if !showsJevKeyWithProvider,
               SettingsIndex.isVisible(SettingsIndex.jevKey, provider: appState.providerChoice, openRouterModelID: "", hasJevKey: appState.hasJevKey) {
                helperKeysSection
            }
        }
    }

    /// Who uses it has it as the connection, and nobody hears of it before it can be had.
    private var offersPro: Bool { appState.providerChoice != .pro && BensonPro.isOffered }

    // MARK: - Which AI

    private struct ModelPick: Identifiable {
        let id: String, name: String, detail: String, isChosen: Bool
        var icon = "model"
        var badge: String?
        let choose: () -> Void
    }

    /// The models of the provider in use, and at the end the way to all the others.
    private var modelCards: some View {
        CardGrid(minimum: 206) {
            ForEach(modelPicks) { pick in
                PickCard(title: pick.name, badge: pick.badge, detail: pick.detail, isChosen: pick.isChosen, onChoose: pick.choose) {
                    SettingsIcon(id: pick.icon, size: 36)
                }
                .help(pick.id)
            }
            if appState.providerChoice != .pro { anotherOne }
        }
    }

    private var modelPicks: [ModelPick] {
        switch appState.providerChoice {
        case .openRouter:
            let chosen = appState.openRouterModelID.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            return OpenRouterCatalog.quickPicks.enumerated().map { place, pick in
                ModelPick(id: pick.id, name: pick.name, detail: place == 0 ? "Very fast, and best in our tests." : pick.note, isChosen: chosen == pick.id,
                          icon: place == 0 ? "fast" : "model", badge: place == 0 ? "Best" : nil) { appState.openRouterModelID = pick.id }
            }
        case .pro:
            return [ModelPick(id: BensonPro.modelID, name: MenuBarPanelContent.displayName(forModelID: BensonPro.modelID), detail: "Very fast, and best in our tests. When a better one comes, you get it.",
                              isChosen: true, icon: "fast", badge: "Included") {}]
        case .deepSeek:
            return DeepSeekCatalog.models.map { id in
                ModelPick(id: id, name: DeepSeekCatalog.displayName(id), detail: DeepSeekCatalog.acceptsImages(id) ? "Sees your screen itself." : "Can\u{2019}t see pictures.",
                          isChosen: DeepSeekCatalog.plain(appState.deepSeekModelID) == id, icon: DeepSeekCatalog.acceptsImages(id) ? "fast" : "model") { appState.deepSeekModelID = id }
            }
        case .gemini:
            return GeminiCatalog.models.map { id in
                let isQuick = id == GeminiCatalog.defaultModel
                return ModelPick(id: id, name: GeminiCatalog.displayName(id), detail: isQuick ? "Quick and cheap." : "Thinks more. Slower, and costs more.",
                                 isChosen: GeminiCatalog.plain(appState.geminiModelID) == id, icon: isQuick ? "fast" : "model") { appState.geminiModelID = id }
            }
        case .chatGPT:
            let current = appState.chatGPTModel?.id ?? appState.chatGPTModelID
            let models = appState.chatGPTModels.isEmpty ? [ChatGPTPlanModel(id: current, name: MenuBarPanelContent.displayName(forModelID: current))] : appState.chatGPTModels
            return models.map { model in
                ModelPick(id: model.id, name: model.name, detail: "On your ChatGPT plan.", isChosen: model.id == current) { appState.chatGPTModelID = model.id }
            }
        case .openAI:
            return [ModelPick(id: appState.openAIFastModel, name: MenuBarPanelContent.displayName(forModelID: appState.openAIFastModel), detail: "Straight from OpenAI.", isChosen: true) {}]
        case .custom:
            let id = appState.customModelID.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !id.isEmpty else { return [] }
            return [ModelPick(id: id, name: id, detail: "Your own model.", isChosen: true) { openAdvanced() }]
        case .anthropic, .auto:
            return AnthropicCatalog.models.map { id in
                ModelPick(id: id, name: AnthropicCatalog.displayName(id), detail: AnthropicCatalog.modelNote(id),
                          isChosen: appState.anthropicFastModel == id) { appState.anthropicFastModel = id }
            }
        }
    }

    /// Through OpenRouter the whole list. Everything else is chosen by its provider. A model that is not one of the picks stands here itself.
    @ViewBuilder
    private var anotherOne: some View {
        let isRouter = appState.providerChoice == .openRouter
        let chosen = isRouter ? appState.openRouterModelID.trimmingCharacters(in: .whitespacesAndNewlines) : ""
        let isOwn = !chosen.isEmpty && !OpenRouterCatalog.quickPicks.contains { $0.id == chosen.lowercased() }
        PickCard(title: isOwn ? MenuBarPanelContent.displayName(forModelID: chosen) : "Another one\u{2026}",
                 detail: isOwn ? "Click to pick another one." : isRouter ? "Pick from the whole list." : "DeepSeek through OpenRouter did best in our tests.",
                 isChosen: isOwn, entry: isRouter ? SettingsIndex.openRouterModel : nil, onChoose: { isRouter ? isChoosingModel = true : openAdvanced() }) {
            SettingsIcon(id: "features", size: 36)
        }
        .help(isOwn ? chosen : "")
    }

    private func openAdvanced(_ field: Field? = nil) {
        navigator.setAdvancedExpanded(.modelAndKeys, true)
        guard let field else { return }
        // The field has to be there first.
        Task { @MainActor in
            try? await Task.sleep(nanoseconds: 150_000_000)
            focusedField = field
        }
    }

    // MARK: - Where it comes from

    private var connection: (isThere: Bool, title: String, detail: String) {
        func key(_ isSaved: Bool, _ name: String) -> (Bool, String, String) {
            isSaved ? (true, "Connected through \(name)", "Your key is saved on this Mac.") : (false, "Connect \(name)", "\(AssistantName.current) needs your key to think.")
        }
        switch appState.providerChoice {
        case .openRouter:
            return appState.hasOpenRouterKey ? key(true, "OpenRouter") : (false, "Connect OpenRouter", "Sign in with your browser, or paste a key.")
        case .pro: return (appState.hasPro, BensonPro.name, "")
        case .deepSeek: return key(appState.hasDeepSeekKey, "DeepSeek")
        case .gemini: return key(appState.hasGeminiKey, "Gemini")
        case .openAI: return key(appState.hasOpenAIKey, "OpenAI")
        case .chatGPT:
            return appState.hasChatGPTSignIn ? (true, "Connected through ChatGPT", "It counts toward your plan.") : (false, "Connect ChatGPT", "Sign in with your browser.")
        case .custom:
            let host = CustomOpenAIClient.resolvedEndpointURL(from: appState.customBaseURL)?.host
            guard let host, !appState.customModelID.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
                return (false, "Connect your own model", "It needs an address and a name.")
            }
            return (true, "Connected to \(host)", "Your own model.")
        case .anthropic, .auto: return key(appState.hasAnthropicKey, "Anthropic")
        }
    }

    /// Turned down by the provider a moment ago.
    private var isKeyRejected: Bool {
        var recent = MenuBarPanelInputs()
        recent.lastError = appState.lastErrorSummary
        recent.lastErrorAt = appState.lastErrorAt
        recent.lastHeardCommandAt = appState.lastHeardCommandAt
        recent.now = Date()
        return MenuBarPanelContent.hasRecentKeyProblem(recent) || keyStatusIsProblem && keyStatusContext == .main
    }

    @ViewBuilder
    private var connectionCard: some View {
        if appState.providerChoice == .pro { BensonProCard(appState: appState) } else { keyCard }
    }

    private var keyCard: some View {
        let link = connection, isRouter = appState.providerChoice == .openRouter
        let isRejected = link.isThere && isKeyRejected
        let failure = isRouter && !link.isThere ? openRouterSignIn.failureMessage : nil
        let isWaiting = isRouter && openRouterSignIn.isWaiting
        return HStack(spacing: 12) {
            SettingsIcon(id: "privacy", size: 36)
            CardWords(title: link.title,
                      detail: isRejected ? "The key was turned down. Try another one." : failure ?? (isWaiting ? "Approve Benson in your browser." : link.detail),
                      detailTint: isRejected || failure != nil ? .orange : nil)
            Spacer(minLength: 8)
            if isCheckingKey {
                ProgressView().controlSize(.small).accessibilityLabel("Checking key")
            } else if link.isThere, !isRejected, provedProvider == appState.providerChoice || appState.hasAnsweredToday(appState.providerChoice) {
                SettingsStatusBadge(text: "Works", systemImage: "checkmark")
            }
            if isWaiting {
                ProgressView().controlSize(.small).accessibilityLabel("Waiting for the browser")
                Button("Cancel") { openRouterSignIn.cancel() }
            } else if link.isThere {
                Button("Change\u{2026}") { openAdvanced() }
            } else if isRouter {
                Button("Paste a Key\u{2026}") { openAdvanced(.openRouterKey) }
                Button("Sign In") { startOpenRouterSignIn() }.buttonStyle(.borderedProminent)
            } else {
                Button(appState.providerChoice == .chatGPT ? "Sign In\u{2026}" : appState.providerChoice == .custom ? "Set It Up\u{2026}" : "Add Key\u{2026}") { openAdvanced() }
                    .buttonStyle(.borderedProminent)
            }
        }
        .settingsCard()
        .fixedSize(horizontal: false, vertical: true)
    }

    // MARK: - How hard it thinks

    private var effortCards: some View {
        CardGrid {
            ForEach(SimpleEffortLevel.allCases) { level in
                PickCard(title: level.displayName, detail: level.shortDetail, isChosen: SimpleEffortLevel(effort: appState.reasoningEffort) == level,
                         onChoose: { appState.reasoningEffort = level.effort }) {
                    VStack(alignment: .leading, spacing: 6) {
                        FiveBars(title: "Speed", filled: level.speed, tint: .green)
                        FiveBars(title: "Care", filled: level.care, tint: .accentColor)
                    }
                    .padding(.top, 2)
                }
                .help("\(level.detail) You can also say it, for example \u{201C}\(level.displayName.lowercased()) effort\u{201D}.")
            }
        }
        .id(SettingsIndex.effort.id)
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
            Picker(selection: Binding(get: { appState.providerChoice.listed }, set: { appState.pickProvider($0) })) {
                if BensonPro.isOffered || appState.providerChoice == .pro { Text(BensonPro.name).tag(LLMProviderChoice.pro) }
                Text("OpenRouter").tag(LLMProviderChoice.openRouter)
                Text("Anthropic").tag(LLMProviderChoice.anthropic)
                Text("OpenAI").tag(LLMProviderChoice.openAI)
                Text("DeepSeek").tag(LLMProviderChoice.deepSeek)
                Text("Gemini").tag(LLMProviderChoice.gemini)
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
                geminiInput = ""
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
            case .pro:
                BensonProRow(appState: appState)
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
            case .gemini:
                geminiRows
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
        } footer: {
            if appState.providerChoice != .pro {
                SettingsFooter(appState.providerChoice == .openRouter ? OpenRouterCatalog.quickPickNote : OpenRouterCatalog.bestInOurTests)
            }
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
            appState.forgetKeyProblem()
            setNote("Signed in. OpenRouter key saved.", .main)
        }
    }

    private var openRouterKeyRow: some View {
        SettingsKeyRow(
            title: appState.hasOpenRouterKey ? "API key" : "Or paste a key",
            detail: appState.hasOpenRouterKey ? nil : "Stored in your Keychain and sent only to OpenRouter.",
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

    // MARK: - Gemini

    @ViewBuilder
    private var geminiRows: some View {
        Picker(selection: $appState.geminiModelID) {
            ForEach(GeminiCatalog.models, id: \.self) { Text(GeminiCatalog.displayName($0)).tag($0) }
        } label: {
            SettingLabel(title: "Model", detail: GeminiCatalog.note)
        }
        .accessibilityLabel("Gemini model")
        .settingAnchor(SettingsIndex.geminiModel)
        SettingsKeyRow(
            title: "Gemini API key",
            detail: "Stored in your Keychain and sent only to Google.",
            placeholder: "From Google AI Studio",
            isSaved: appState.hasGeminiKey,
            input: $geminiInput,
            focus: $focusedField,
            field: .geminiKey,
            entry: SettingsIndex.apiKey,
            onSave: saveGeminiKey,
            onClear: {
                cancelPendingKeyVerification()
                let removed = KeychainStore.delete(.gemini)
                setNote(removed ? "Gemini key removed." : "Could not remove Gemini key.", .main)
                appState.refreshKeychainStatus()
                dismissFocus()
            }
        )
        keyStatusRow(.main)
        if !appState.hasGeminiKey, let url = URL(string: GeminiCatalog.keyURL) {
            Link("Get a Gemini key", destination: url)
        }
    }

    private func saveGeminiKey() {
        let savedKey = geminiInput.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !savedKey.isEmpty else { return }
        let status = KeychainStore.saveWithStatus(savedKey, for: .gemini)
        guard status == errSecSuccess else {
            cancelPendingKeyVerification()
            setNote("Could not save key: \(KeychainStore.describeError(status))", .main)
            return
        }
        geminiInput = ""
        appState.refreshKeychainStatus()
        setNote("Gemini key saved.", .main)
        dismissFocus()
        verifySavedKey(savedKey, provider: .gemini, context: .main)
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

    // MARK: - Advanced

    /// The one option that only matters for the provider in use, shown only for it.
    @ViewBuilder
    private var providerOptionSection: some View {
        if appState.providerChoice == .chatGPT {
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
            jevKeyRow(note: .helpers)
            keyStatusRow(.helpers)
        } header: {
            Text("Extra key")
        }
    }

    /// OpenRouter has the same small model with its own key, and a server of the user's own is meant to stay by itself.
    private var showsJevKeyWithProvider: Bool { ![.openRouter, .pro, .custom].contains(appState.providerChoice) }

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
        appState.forgetKeyProblem()
        setNote("Key saved. Checking it…", context)
        Task { @MainActor in
            let result = await APIKeyValidator.validate(provider: provider, key: key)
            guard verifyKeyGeneration == generation else { return }
            isCheckingKey = false
            keyStatusIsProblem = result.isProblem
            provedProvider = result.isProblem || context != .main ? nil : appState.providerChoice
            setNote(result.note, context)
        }
    }

    private func dismissFocus() {
        focusedField = nil
        SettingsActions.dismissFocus()
    }
}
