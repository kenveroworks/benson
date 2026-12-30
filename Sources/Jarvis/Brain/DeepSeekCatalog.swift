import Foundation

/// DeepSeek with a key of its own. Its API speaks Chat Completions, so requests go through `CustomOpenAIClient`. The quick pick
/// on OpenRouter is another way to the same model: that one never reaches DeepSeek itself.
public enum DeepSeekCatalog {
    public static let baseURL = "https://api.deepseek.com"
    public static let defaultModel = "deepseek-flash"
    public static let proModel = "deepseek-v4-pro"
    public static let keyURL = "https://platform.deepseek.com/api_keys"
    public static let billingURL = "https://platform.deepseek.com/top_up"

    /// The models that Settings offers.
    public static let models = [defaultModel, proModel]

    /// Stands wherever DeepSeek is chosen with its own key.
    public static let note = "Your requests and screenshots go straight to DeepSeek. Its privacy policy says that data is stored in China and may be used to train its models. The DeepSeek quick pick through OpenRouter is ultrafast, and runs only at American companies that OpenRouter lists as zero data retention."

    /// Thinking is always off here (see `CustomOpenAIClient`), and that is most of what Effort changes.
    public static let effortNote = "With your own DeepSeek key the model answers without thinking first, so this changes little."

    /// Only DeepSeek itself, so that nothing made for it is sent to another host with a DeepSeek model.
    public static func isDeepSeek(_ url: URL?) -> Bool {
        url?.scheme?.lowercased() == "https" && url?.host?.lowercased() == "api.deepseek.com"
    }

    /// V4 Pro reads text only.
    public static func acceptsImages(_ modelID: String) -> Bool { plain(modelID) != proModel }

    /// The model that reads the screen: the chosen one when it can see.
    public static func visionModel(for modelID: String) -> String {
        plain(modelID).isEmpty || !acceptsImages(modelID) ? defaultModel : modelID.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    /// DeepSeek calls the newest Flash only "deepseek-flash".
    public static func displayName(_ modelID: String) -> String {
        switch plain(modelID) {
        case defaultModel, "": "DeepSeek V4.1 Flash"
        case proModel: "DeepSeek V4 Pro"
        default: MenuBarPanelContent.displayName(forModelID: modelID)
        }
    }

    /// What Settings says about the chosen model.
    public static func modelNote(_ modelID: String) -> String {
        acceptsImages(modelID) ? note : "\(displayName(modelID)) can\u{2019}t see pictures, so \(displayName(defaultModel)) reads your screen. \(note)"
    }

    public struct Price: Equatable, Sendable { public let input, cached, output: Double }

    /// US dollars per million tokens at DeepSeek itself (December 2026), or nil for any other model. They double at its peak
    /// hours: 01:00 to 04:00 and 06:00 to 10:00 UTC, Monday to Friday.
    public static func price(_ modelID: String, at date: Date) -> Price? {
        var utc = Calendar(identifier: .gregorian)
        utc.timeZone = TimeZone(secondsFromGMT: 0) ?? .current
        let hour = utc.component(.hour, from: date), isWeekend = [1, 7].contains(utc.component(.weekday, from: date))
        let times: Double = !isWeekend && ((1..<4).contains(hour) || (6..<10).contains(hour)) ? 2 : 1
        switch plain(modelID) {
        case defaultModel: return Price(input: 0.15 * times, cached: 0.003 * times, output: 0.60 * times)
        case proModel: return Price(input: 0.66 * times, cached: 0.022 * times, output: 1.98 * times)
        default: return nil
        }
    }

    private static func plain(_ modelID: String) -> String { modelID.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() }
}
