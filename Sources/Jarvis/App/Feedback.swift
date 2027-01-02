import AppKit

/// "Report a Bug" and "Send Feedback" open a form on Benson's GitHub page in the browser. Only what the form shows is filled
/// in, the user sees it before anything is sent, and nothing of what they said to Benson goes along.
enum Feedback: String, CaseIterable {
    case bug, feedback

    static func system(version: String, macOS: OperatingSystemVersion, model: String) -> String {
        "Benson \(version), macOS \(macOS.majorVersion).\(macOS.minorVersion), \(model)"
    }

    /// The name of a model of the user's own can say something about them.
    static func modelName(_ provider: LLMProviderChoice, openRouterModelID: String) -> String {
        switch provider {
        case .openRouter: "\(MenuBarPanelContent.displayName(forModelID: openRouterModelID)) on OpenRouter"
        case .pro: BensonPro.name
        case .openAI: "OpenAI"
        case .chatGPT: "ChatGPT plan"
        case .deepSeek: "DeepSeek"
        case .gemini: "Gemini"
        case .custom: "local or custom model"
        case .anthropic, .auto: "Anthropic"
        }
    }

    static let address = "support@usebenson.com"
    /// Where people leave their address to hear of big updates, and take it off again. Benson itself passes nothing on.
    static let emailList = URL(string: "https://usebenson.com/#email-list")!

    /// An empty mail to the people behind Benson. Only the version is in it, in the subject.
    static func mail(about version: String) -> URL {
        var mail = URLComponents()
        (mail.scheme, mail.path) = ("mailto", address)
        mail.queryItems = [URLQueryItem(name: "subject", value: "Benson \(version)")]
        return mail.url!
    }

    func url(system: String) -> URL {
        var form = URLComponents(string: "https://github.com/kenveroworks/benson/issues/new")!
        form.queryItems = [URLQueryItem(name: "template", value: "\(rawValue).yml"), URLQueryItem(name: "system", value: system)]
        return form.url!
    }

    @MainActor func open() {
        let state = AppState.shared, version = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "dev"
        NSWorkspace.shared.open(url(system: Self.system(
            version: version, macOS: ProcessInfo.processInfo.operatingSystemVersion, model: Self.modelName(state.providerChoice, openRouterModelID: state.openRouterModelID)
        )))
    }
}
