import AppKit

/// What somebody works with when it is not DeepSeek V4.1 Flash over OpenRouter, the model Benson does best with, and what
/// they read when that one is offered to them (`UpdateCard.Kind.otherModel`).
struct OtherModel: Equatable, Sendable {
    enum Kind: Equatable, Sendable, CaseIterable {
        /// It was the default once.
        case haiku
        /// Another one over OpenRouter.
        case onOpenRouter
        /// Somewhere else, with a key of their own.
        case ownKey
        case chatGPTPlan
        /// DeepSeek at DeepSeek itself, with a key from there.
        case deepSeekItself
        /// A model that runs on this computer.
        case ownComputer
    }

    var kind: Kind
    /// They have no key for OpenRouter, so a yes leads to the browser first.
    var needsSignIn = false

    var title: String { kind == .deepSeekItself ? "Switch to OpenRouter?" : "Switch to DeepSeek?" }

    var message: String {
        let pays = needsSignIn ? "It needs an account at OpenRouter, where you pay per use" : "You pay OpenRouter per use"
        let runs = "It runs only at American companies with zero data retention."
        switch kind {
        case .haiku:
            return "DeepSeek V4.1 Flash is ultrafast through OpenRouter and gets more right than Haiku in our tests. It costs a bit more per task, and runs only at American companies with zero data retention."
        case .onOpenRouter:
            return "DeepSeek V4.1 Flash is what we recommend for Benson, and is ultrafast through OpenRouter. \(runs)"
        case .ownKey:
            return "DeepSeek V4.1 Flash is what we recommend for Benson, and is ultrafast through OpenRouter. \(pays). \(runs)"
        case .chatGPTPlan:
            return "DeepSeek V4.1 Flash is what we recommend for Benson, and is ultrafast through OpenRouter. \(pays), on top of your ChatGPT plan. \(runs)"
        case .deepSeekItself:
            return "DeepSeek V4.1 Flash is ultrafast there and costs more. \(pays). It runs only at American companies with zero data retention, never at DeepSeek itself."
        case .ownComputer:
            return "DeepSeek V4.1 Flash is what we recommend for Benson, and is ultrafast through OpenRouter. But your requests and screenshots then leave this computer. \(pays). \(runs)"
        }
    }

    var yes: String { needsSignIn ? "Sign in" : "Switch" }

    var no: String {
        switch kind {
        case .haiku: "Keep Haiku"
        case .chatGPTPlan: "Keep my plan"
        case .deepSeekItself: "Keep my key"
        case .onOpenRouter, .ownKey, .ownComputer: "Keep my model"
        }
    }

    /// What is set up, as far as it matters here.
    struct Setup: Equatable, Sendable {
        var provider: LLMProviderChoice
        var openRouterModelID = OpenRouterCatalog.defaultModel
        var hasOpenRouterKey = false, hasAnthropicKey = false, hasOpenAIKey = false, hasChatGPTSignIn = false, hasDeepSeekKey = false, hasGeminiKey = false, hasCustomKey = false
        /// A model on this computer is entered under Custom.
        var hasOwnComputer = false
    }

    /// Nil when they work with DeepSeek over OpenRouter already, and when nothing works yet: there is nothing to change then.
    static func inUse(_ setup: Setup) -> OtherModel? {
        switch setup.provider {
        case .openRouter:
            guard setup.hasOpenRouterKey, !OpenRouterCatalog.isRecommended(setup.openRouterModelID) else { return nil }
            return OtherModel(kind: OpenRouterCatalog.isHaiku(setup.openRouterModelID) ? .haiku : .onOpenRouter)
        case .pro:
            return nil
        case .chatGPT:
            return setup.hasChatGPTSignIn ? OtherModel(kind: .chatGPTPlan, needsSignIn: !setup.hasOpenRouterKey) : nil
        case .deepSeek:
            return setup.hasDeepSeekKey ? OtherModel(kind: .deepSeekItself, needsSignIn: !setup.hasOpenRouterKey) : nil
        case .gemini:
            return setup.hasGeminiKey ? OtherModel(kind: .ownKey, needsSignIn: !setup.hasOpenRouterKey) : nil
        case .anthropic, .openAI, .custom, .auto:
            // One of these stands in for another that has no key.
            let hasKey = setup.hasAnthropicKey || setup.hasOpenAIKey
            guard hasKey || setup.hasCustomKey || setup.hasOwnComputer else { return nil }
            let isOwn = setup.hasOwnComputer && (setup.provider == .custom || !hasKey)
            return OtherModel(kind: isOwn ? .ownComputer : .ownKey, needsSignIn: !setup.hasOpenRouterKey)
        }
    }
}

/// Takes somebody to DeepSeek V4.1 Flash over OpenRouter once they said yes to it. What they work with stays in use until
/// the new one has answered: a key may be old, and a new account at OpenRouter has no credit yet.
@MainActor
final class ModelSwitch {
    static let shared = ModelSwitch(.live)

    /// What it needs from the app around it. Tests have their own.
    struct Means {
        /// What they work with now.
        var inUse: @MainActor () -> OtherModel?
        var key: @MainActor () -> String?
        /// Sign-in in the browser. The new key, or nil when it came to nothing.
        var signIn: @MainActor () async -> String?
        /// Asks DeepSeek for a word. Nothing of the user's goes along.
        var ask: @MainActor (_ key: String) async throws -> Void
        var use: @MainActor () -> Void
        var say: @MainActor (Said) -> Void
    }

    enum Said: Equatable, Sendable {
        case done, noSignIn, noCredit, keyRefused, noAnswer

        var text: String {
            switch self {
            case .done: "Benson now works with DeepSeek V4.1 Flash."
            case .noSignIn: "The sign-in did not finish, so you keep your model. You can switch in Settings, under Model."
            case .noCredit: "Your OpenRouter account has no credit yet, so you keep your model. Add some there, then switch in Settings, under Model."
            case .keyRefused: "OpenRouter did not take your key, so you keep your model. You can sign in again in Settings, under Model."
            case .noAnswer: "DeepSeek did not answer, so you keep your model. You can switch in Settings, under Model."
            }
        }

        static func problem(_ error: any Error) -> Said {
            switch error {
            case LLMClientError.httpError(402, _): .noCredit
            case LLMClientError.httpError(401, _), LLMClientError.httpError(403, _): .keyRefused
            default: .noAnswer
            }
        }
    }

    private let means: Means
    private var isRunning = false

    init(_ means: Means) { self.means = means }

    func start() {
        Task { await run() }
    }

    func run() async {
        guard !isRunning, let was = means.inUse() else { return }
        isRunning = true
        defer { isRunning = false }
        // Their account and its credit are in use already.
        if was.kind == .haiku || was.kind == .onOpenRouter { return means.use() }
        var saved = means.key()
        if saved == nil { saved = await means.signIn() }
        guard let key = saved else { return means.say(.noSignIn) }
        do { try await means.ask(key) } catch {
            return means.say(.problem(error))
        }
        // They may have picked something else in the meantime.
        guard means.inUse()?.kind == was.kind else { return }
        means.use()
        means.say(.done)
    }
}

extension ModelSwitch.Means {
    private static let creditPage = URL(string: "https://openrouter.ai/settings/credits")

    @MainActor static var live: ModelSwitch.Means {
        let signIn = OpenRouterSignInController()
        return ModelSwitch.Means(
            inUse: { AppState.shared.otherModel },
            key: { KeychainStore.load(.openRouter).flatMap { $0.isEmpty ? nil : $0 } },
            signIn: { await signIn.key() },
            ask: { key in
                let model = OpenRouterCatalog.defaultModel
                let route = SideRequest.Route(
                    api: .chat, modelID: model, key: key, baseURL: OpenRouterCatalog.baseURL,
                    routing: OpenRouterPrivacyStore.shared.routing(forModel: model)
                )
                _ = try await SideRequest(
                    route: route, instructions: "Answer with one word.", turns: [.init(isUser: true, text: "Are you there?")], maxTokens: 64
                ).sendPatiently(limit: .seconds(15))
            },
            use: {
                AppState.shared.openRouterModelID = OpenRouterCatalog.defaultModel
                AppState.shared.providerChoice = .openRouter
            },
            say: { said in
                AppState.shared.appendLog("Switch to DeepSeek: \(said)")
                let page = said == .noCredit ? creditPage : nil
                AppState.shared.showReply(
                    said.text, autoHideAfter: 9, speak: false, actionLabel: said == .done ? nil : page == nil ? "Open Settings" : "Add credit",
                    isError: said != .done
                ) {
                    if let page { NSWorkspace.shared.open(page) } else { PopoverMetricsState.shared.openSettings(page: .modelAndKeys) }
                }
            }
        )
    }
}
