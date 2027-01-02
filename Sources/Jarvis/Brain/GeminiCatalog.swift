import Foundation

/// Google's Gemini with a key of its own. Its API speaks Chat Completions, so requests go through `CustomOpenAIClient`.
/// The same as `GeminiCatalog.cs`.
public enum GeminiCatalog {
    public static let baseURL = "https://generativelanguage.googleapis.com/v1beta/openai"
    public static let defaultModel = "gemini-3.5-flash-lite"
    public static let heliumModel = "gemini-helium"
    public static let keyURL = "https://aistudio.google.com/apikey"
    public static let billingURL = "https://aistudio.google.com/billing"

    /// The models that Settings offers.
    public static let models = [defaultModel, heliumModel]

    /// Stands wherever Gemini is chosen, before a key is pasted.
    public static let note = "Your requests and screenshots go straight to Google. With a free key, Google may use them to improve its products, people may read them, and only so many a day are answered. With billing turned on at Google, they are not used for that."

    /// Only Google itself, so that nothing made for it is sent to another host with a Gemini model.
    public static func isGemini(_ url: URL?) -> Bool {
        url?.scheme?.lowercased() == "https" && url?.host?.lowercased() == "generativelanguage.googleapis.com"
    }

    public static func displayName(_ modelID: String) -> String {
        switch plain(modelID) {
        case defaultModel, "": "Gemini 3.5 Flash-Lite"
        case heliumModel: "Gemini Helium"
        default: MenuBarPanelContent.displayName(forModelID: modelID)
        }
    }

    public struct Price: Equatable, Sendable { public let input, cached, output: Double }

    /// US dollars per million tokens at Google itself (January 2027), or nil for any other model.
    public static func price(_ modelID: String) -> Price? {
        switch plain(modelID) {
        case defaultModel: Price(input: 0.30, cached: 0.03, output: 2.50)
        case heliumModel: Price(input: 1.50, cached: 0.075, output: 7.50)
        default: nil
        }
    }

    /// Thinking can't be switched off here, and told nothing some models think long. So it is always said. Not every model
    /// takes "minimal".
    static func effort(_ effort: ReasoningEffortLevel, modelID: String) -> String {
        switch effort {
        case .lowest, .low: models.contains(plain(modelID)) && effort == .lowest ? "minimal" : "low"
        case .medium: "medium"
        case .high, .max: "high"
        }
    }

    /// Google answers a wrong key with 400, which elsewhere means that something in the request isn't understood.
    static func isRejectedKey(_ body: String) -> Bool {
        let low = body.lowercased()
        return ["valid api key", "invalid auth key", "api key not valid", "api_key_invalid", "api key expired"].contains(where: low.contains)
    }

    /// Google doesn't offer it in every country.
    static func isUnavailableHere(_ body: String) -> Bool { body.lowercased().contains("location is not supported") }

    static let unavailableHere = "Google doesn\u{2019}t offer Gemini where you are. Pick another provider in Settings."
    static let limitReached = "Your Gemini key has reached its limit for now. A free key gets only so many requests a minute and a day. Turn on billing at Google, or try again later."

    /// What a refused request means, where that isn't a request in other words: nil when it may be.
    static func refusal(_ body: String) -> LLMClientError? {
        if isRejectedKey(body) { return .httpError(401, body) }
        return isUnavailableHere(body) ? .httpError(403, body) : nil
    }

    static func plain(_ modelID: String) -> String {
        let id = modelID.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        return id.hasPrefix("models/") ? String(id.dropFirst(7)) : id
    }
}
