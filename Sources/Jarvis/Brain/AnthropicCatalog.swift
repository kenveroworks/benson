import Foundation

/// The Claude models that Settings offers with the user's own Anthropic key.
public enum AnthropicCatalog {
    public static let defaultModel = "claude-haiku-5-5"
    /// Always asked for in fast mode at Anthropic itself (`speed: "fast"`): the same model, up to 2.5 times as quick, at twice the price.
    public static let fastOpusModel = "claude-opus-5-5"

    public static let models = [defaultModel, fastOpusModel]

    static func offersFastMode(_ modelID: String) -> Bool {
        modelID.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() == fastOpusModel
    }

    /// The saved model, when it is one of those on offer.
    static func startingModel(saved: String?) -> String { saved.flatMap { models.contains($0) ? $0 : nil } ?? defaultModel }

    static func displayName(_ modelID: String) -> String {
        MenuBarPanelContent.displayName(forModelID: modelID) + (offersFastMode(modelID) ? " Fast" : "")
    }

    static func modelNote(_ modelID: String) -> String {
        offersFastMode(modelID) ? "Fast mode. Much smarter, and costs about 80 times as much as Haiku." : "Straight from Anthropic."
    }
}
