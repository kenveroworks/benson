import Foundation

/// TrustedRouter, a gateway that Settings offers as a preset of the custom endpoint. It speaks the same Chat
/// Completions API as the others; only its list of models and its key check have addresses of their own.
public enum TrustedRouter {
    public static let baseURL = "https://api.trustedrouter.com/v1"

    public static func isEndpoint(_ url: URL?) -> Bool {
        url?.scheme?.lowercased() == "https" && url?.host?.lowercased() == "api.trustedrouter.com"
    }

    /// The models that answer in text, in short rows: the whole list is over two megabytes. Anybody may read it.
    public static let modelsURL = URL(string: baseURL + "/models?view=compact&output_modalities=text")

    /// Tells whether a key works. The list of models does not: it answers any key.
    public static let keyURL = URL(string: baseURL + "/key")
}
