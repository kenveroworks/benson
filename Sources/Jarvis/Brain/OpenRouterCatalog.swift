import Foundation

public enum OpenRouterCatalog {
    public static let baseURL = "https://openrouter.ai/api/v1"
    /// Where a request with this key goes: one of Benson Pro only ever to our own server, any other only to OpenRouter.
    static func baseURL(for key: String) -> String { BensonPro.isKey(key) ? BensonPro.place.api : baseURL }
    /// For everybody who sets up OpenRouter: the fastest, and only at services that keep nothing.
    public static let defaultModel = deepSeekFlashDecModel
    public static let haikuModel = "anthropic/claude-haiku-5.5"
    public static let appTitle = "Benson"
    public static let appReferer = "https://github.com/kenveroworks/benson"
    private static let cacheURL = URL.cachesDirectory.appending(path: "Benson/openrouter-models-v1.json")
    /// DeepSeek V4.1 Flash, 14 December 2026 version. Takes images and calls tools.
    public static let deepSeekFlashDecModel = "deepseek/deepseek-v4.1-flash-1214"

    /// A one-click model choice in Settings.
    public struct QuickPick: Identifiable, Equatable, Sendable {
        public let id: String
        public let name: String
        /// What it is best at, in one word.
        public let badge: String
        /// The same in a sentence, for Settings.
        public let note: String
        /// OpenRouter is asked for the fastest service that runs the model, which costs more, and only among those that
        /// keep no data.
        public let prefersFastestProvider: Bool
        /// What that service takes. OpenRouter's list of models has the price of the cheapest one.
        public let fastestPrice: Pricing?

        public var title: String { "\(name) (\(badge.lowercased()))" }

        public init(id: String, name: String, badge: String, note: String, prefersFastestProvider: Bool = false, fastestPrice: Pricing? = nil) {
            self.id = id
            self.name = name
            self.badge = badge
            self.note = note
            self.prefersFastestProvider = prefersFastestProvider
            self.fastestPrice = fastestPrice
        }
    }

    /// Stands above the choice of the model, whatever is chosen.
    static let bestInOurTests = "Recommended: DeepSeek V4.1 Flash through OpenRouter. It is ultrafast and got the most right in our tests, ahead of Claude Haiku 5.5."

    public static let quickPicks: [QuickPick] = [
        QuickPick(
            id: deepSeekFlashDecModel,
            name: "DeepSeek V4.1 Flash", badge: "Recommended", note: "Ultrafast, and got the most right in our tests.",
            prefersFastestProvider: true,
            fastestPrice: Pricing(promptPerToken: 0.375e-6, completionPerToken: 1.50e-6)
        ),
        QuickPick(id: haikuModel, name: "Claude Haiku 5.5", badge: "Cheapest", note: "Came second in our tests.")
    ]
    static let quickPickNote = "DeepSeek runs only at American companies that OpenRouter lists as zero data retention, never at DeepSeek itself. Its ultrafast tier costs a little more per task."

    /// The model at the start. Haiku was the default until 1.1.1, and whoever worked with it without ever choosing keeps it:
    /// another model costs something else and sends what they say somewhere else.
    static func startingModel(saved: String?, workedWithOpenRouter: Bool) -> String { saved ?? (workedWithOpenRouter ? haikuModel : defaultModel) }

    static func isHaiku(_ modelID: String) -> Bool { modelID.lowercased().contains("claude-haiku") }

    /// The one that everybody new gets, and that whoever works with another is asked about once.
    static func isRecommended(_ modelID: String) -> Bool {
        modelID.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() == defaultModel
    }

    public static func usesAnthropicMessagesAPI(modelID: String) -> Bool {
        modelID.trimmingCharacters(in: .whitespacesAndNewlines).lowercased().hasPrefix("anthropic/")
    }

    public struct Pricing: Equatable, Sendable, Codable {
        public let promptPerToken: Double?
        public let completionPerToken: Double?

        public init(promptPerToken: Double? = nil, completionPerToken: Double? = nil) {
            self.promptPerToken = promptPerToken
            self.completionPerToken = completionPerToken
        }

        /// Compact chat price tag for selector rows (e.g. "$0.10/$0.50 /M" or "Free").
        /// Returns nil for dynamic routers (-1) or missing/invalid pricing.
        public var chatPriceLabel: String? {
            guard let p = promptPerToken, let c = completionPerToken, p >= 0, c >= 0 else {
                return nil
            }
            if p == 0 && c == 0 {
                return "Free"
            }
            let inM = Self.formatUSD(p * 1_000_000.0)
            let outM = Self.formatUSD(c * 1_000_000.0)
            return "\(inM)/\(outM) /M"
        }

        public var chatPriceDetail: String? {
            guard let p = promptPerToken, let c = completionPerToken, p >= 0, c >= 0 else {
                return nil
            }
            if p == 0 && c == 0 { return "Free" }
            return "\(Self.formatUSD(p * 1_000_000.0)) input / \(Self.formatUSD(c * 1_000_000.0)) output per 1M tokens"
        }

        public static func formatUSD(_ value: Double) -> String {
            guard value.isFinite, value >= 0 else { return "$0" }
            if value == 0 { return "$0" }
            if value < 0.001 {
                return String(format: "$%.4f", value)
            }
            if value < 0.01 {
                return String(format: "$%.3f", value)
            }
            if value < 10.0 {
                let rounded = (value * 100.0).rounded() / 100.0
                if abs(rounded - rounded.rounded()) < 0.0001 {
                    return String(format: "$%.0f", rounded)
                }
                return String(format: "$%.2f", rounded)
            }
            let rounded = (value * 10.0).rounded() / 10.0
            if abs(rounded - rounded.rounded()) < 0.0001 {
                return String(format: "$%.0f", rounded)
            }
            return String(format: "$%.1f", rounded)
        }
    }

    public struct Model: Identifiable, Equatable, Sendable, Codable {
        public let id: String
        public let name: String
        public let pricing: Pricing?

        public init(id: String, name: String, pricing: Pricing? = nil) {
            self.id = id
            self.name = name
            self.pricing = pricing
        }

        public var chatPriceLabel: String? { pricing?.chatPriceLabel }

        public func matches(_ query: String) -> Bool {
            query.isEmpty || name.localizedCaseInsensitiveContains(query) || id.localizedCaseInsensitiveContains(query)
        }
    }

    public struct Catalog: Equatable, Sendable {
        public let chatModels: [Model]

        public init(chatModels: [Model]) {
            self.chatModels = chatModels
        }
    }

    private struct Response: Decodable {
        struct Entry: Decodable {
            struct Architecture: Decodable {
                let inputModalities: [String]?
                let outputModalities: [String]?
            }

            struct RawPricing: Decodable {
                let prompt: String?
                let completion: String?
            }

            let id: String
            let name: String?
            let architecture: Architecture?
            let supportedParameters: [String]?
            let pricing: RawPricing?
        }

        let data: [Entry]
    }

    private static func parseDouble(_ raw: String?) -> Double? {
        guard let trimmed = raw?.trimmingCharacters(in: .whitespacesAndNewlines),
              !trimmed.isEmpty,
              let val = Double(trimmed),
              val.isFinite else {
            return nil
        }
        return val
    }

    private static func parsePricing(_ raw: Response.Entry.RawPricing?) -> Pricing? {
        guard let raw else { return nil }
        let p = parseDouble(raw.prompt)
        let c = parseDouble(raw.completion)
        if p == nil && c == nil {
            return nil
        }
        return Pricing(promptPerToken: p, completionPerToken: c)
    }

    public static func catalog(from data: Data) throws -> Catalog {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        let entries = try decoder.decode(Response.self, from: data).data

        var seenChat = Set<String>()
        var chat: [Model] = []

        for entry in entries {
            guard !entry.id.isEmpty, !entry.id.hasSuffix(":batch") else { continue }
            let inMods = entry.architecture?.inputModalities ?? []
            let outMods = entry.architecture?.outputModalities ?? []
            let params = entry.supportedParameters ?? []
            let pricing = quickPicks.first { $0.prefersFastestProvider && $0.id == entry.id }?.fastestPrice ?? parsePricing(entry.pricing)
            let displayName = (entry.name?.isEmpty == false ? entry.name! : entry.id)

            if inMods.contains("image"),
               outMods.contains("text"),
               params.contains("tools"),
               seenChat.insert(entry.id).inserted {
                chat.append(Model(id: entry.id, name: displayName, pricing: pricing))
            }
        }

        chat.sort { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
        return Catalog(chatModels: chat)
    }

    public static func models(from data: Data) throws -> [Model] {
        try catalog(from: data).chatModels
    }

    /// The last list that loaded, so the picker still works offline. Empty when there is none or it can't be trusted.
    @concurrent
    static func cachedModels(at url: URL = cacheURL) async -> [Model] {
        guard let data = try? Data(contentsOf: url),
              let catalog = try? JSONDecoder().decode([Model].self, from: data),
              catalog.allSatisfy({ !$0.id.isEmpty && !$0.id.hasSuffix(":batch") }),
              Set(catalog.map(\.id)).count == catalog.count else { return [] }
        return catalog
    }

    /// Saves names, IDs and prices only. A bad response throws and leaves the last good list in place.
    static func updateCache(from data: Data, at url: URL) throws -> [Model] {
        let models = try models(from: data)
        guard !models.isEmpty else { throw URLError(.cannotParseResponse) }
        do {
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try JSONEncoder().encode(models).write(to: url, options: .atomic)
        } catch {
            // A read-only or full cache directory must not hide a valid live catalog.
        }
        return models
    }

    public static func fetchCatalog() async throws -> Catalog {
        guard let url = URL(string: baseURL + "/models") else { throw URLError(.badURL) }
        var req = URLRequest(url: url)
        req.setValue(appTitle, forHTTPHeaderField: "X-Title")
        req.setValue(appReferer, forHTTPHeaderField: "HTTP-Referer")
        let session = LLMNetworking.makeHardenedSession(requestTimeout: 12, resourceTimeout: 20)
        defer { session.finishTasksAndInvalidate() }
        let (data, response) = try await session.data(for: req)
        guard (response as? HTTPURLResponse)?.statusCode == 200 else { throw URLError(.badServerResponse) }
        try Task.checkCancellation()
        return Catalog(chatModels: try updateCache(from: data, at: cacheURL))
    }

    public static func fetch() async throws -> [Model] {
        try await fetchCatalog().chatModels
    }
}
