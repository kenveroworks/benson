import Foundation

/// A model the signed-in ChatGPT account may use.
public struct ChatGPTPlanModel: Codable, Equatable, Identifiable, Sendable {
    /// What a request names, such as "gpt-6-luna".
    public let id: String
    public let name: String
    /// The `reasoning.effort` values it takes, in OpenAI's order. Empty when OpenAI does not say.
    public let efforts: [String]
    /// Answers sooner and uses more of the plan (`service_tier: "priority"`).
    public let offersFastMode: Bool

    public init(id: String, name: String, efforts: [String] = [], offersFastMode: Bool = false) {
        self.id = id
        self.name = name
        self.efforts = efforts
        self.offersFastMode = offersFastMode
    }
}

/// The models of the signed-in account: `GET /v1/models` answers a ChatGPT token with that account's own list.
public enum ChatGPTPlanCatalog {
    /// The one Benson uses with an OpenAI key too.
    static let preferredModelID = "gpt-6-luna"
    static let fastServiceTier = "priority"
    private static let defaultsKey = "jarvis.chatGPT.models"
    private static let endpoint = URL(string: "https://api.openai.com/v1/models")!

    /// Models meant to be shown that can look at a screenshot, in OpenAI's order.
    public static func parse(_ data: Data) -> [ChatGPTPlanModel] {
        let root = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any]
        return (root?["models"] as? [[String: Any]] ?? []).compactMap { model in
            guard let id = model["slug"] as? String, !id.isEmpty,
                  model["visibility"] as? String == "list",
                  model["supported_in_api"] as? Bool != false,
                  (model["input_modalities"] as? [String])?.contains("image") != false else { return nil }
            let levels = model["supported_reasoning_levels"] as? [[String: Any]] ?? []
            let tiers = model["service_tiers"] as? [[String: Any]] ?? []
            return ChatGPTPlanModel(
                id: id,
                name: (model["display_name"] as? String).flatMap { $0.isEmpty ? nil : $0 } ?? MenuBarPanelContent.displayName(forModelID: id),
                efforts: levels.compactMap { $0["effort"] as? String },
                offersFastMode: tiers.contains { $0["id"] as? String == fastServiceTier }
            )
        }
    }

    static func fetch(from session: ChatGPTSession = .shared, urlSession: URLSession) async throws -> [ChatGPTPlanModel] {
        var request = URLRequest(url: endpoint)
        request.setValue("Bearer \(try await session.accessToken())", forHTTPHeaderField: "Authorization")
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        request.cachePolicy = .reloadIgnoringLocalCacheData
        let (data, response) = try await urlSession.data(for: request)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        guard (200..<300).contains(status) else {
            throw ChatGPTPlanError.explained(LLMClientError.httpError(status, String(decoding: data.prefix(2048), as: UTF8.self)))
        }
        let models = parse(data)
        guard !models.isEmpty else { throw LLMClientError.invalidResponse("No models in the ChatGPT list") }
        return models
    }

    // MARK: - Last known list

    static func saved(in defaults: UserDefaults = .standard) -> [ChatGPTPlanModel] {
        defaults.data(forKey: defaultsKey).flatMap { try? JSONDecoder().decode([ChatGPTPlanModel].self, from: $0) } ?? []
    }

    static func save(_ models: [ChatGPTPlanModel], in defaults: UserDefaults = .standard) {
        defaults.set(models.isEmpty ? nil : try? JSONEncoder().encode(models), forKey: defaultsKey)
    }

    /// The chosen model while the account still has it, otherwise the best one to start with.
    static func selection(_ chosen: String, in models: [ChatGPTPlanModel]) -> String {
        guard !models.isEmpty else { return chosen.isEmpty ? preferredModelID : chosen }
        if models.contains(where: { $0.id == chosen }) { return chosen }
        return (models.first { $0.id == preferredModelID } ?? models.first { $0.id.contains("luna") } ?? models[0]).id
    }
}

/// OpenAI's names for how long a model thinks, and how Benson's levels map to them.
public enum ChatGPTEffort {
    private static let order = ["none", "minimal", "low", "medium", "high", "xhigh", "max"]

    static func title(_ effort: String) -> String {
        switch effort {
        case "xhigh": return "Extra High"
        default: return effort.prefix(1).uppercased() + effort.dropFirst()
        }
    }

    /// Where an exact effort sits on Fast, Balanced and Thorough, which the menu bar and the spoken commands use.
    static func level(of effort: String) -> SimpleEffortLevel {
        switch effort {
        case "none", "minimal", "low": return .fast
        case "medium": return .balanced
        default: return .thorough
        }
    }

    /// The effort of one of Benson's levels on a model: the nearest one it takes, rather a lower than a higher one.
    static func value(for level: ReasoningEffortLevel, offered: [String], modelID: String) -> String {
        let known = offered.filter(order.contains).sorted { rank($0) < rank($1) }
        guard let lowest = known.first, let highest = known.last else { return level.openAIValue(modelID: modelID, tier: .fast) }
        let wanted: String
        switch level {
        case .lowest: wanted = "none"
        case .low: wanted = "low"
        case .medium: wanted = "medium"
        case .high: wanted = "high"
        case .max: return highest
        }
        return known.last { rank($0) <= rank(wanted) } ?? lowest
    }

    static func rank(_ effort: String) -> Int { order.firstIndex(of: effort) ?? order.count }

    /// Above High a model may be silent for longer than Benson usually waits.
    static func thinksLong(_ effort: String) -> Bool { rank(effort) > rank("high") }
}

/// What the user chose for their ChatGPT plan, taken along with each request.
struct ChatGPTPlanOptions: Equatable, Sendable {
    /// The efforts the model takes.
    var offeredEfforts: [String] = []
    /// Picked in Settings by its own name, in place of what `level` maps to.
    var exactEffort: String?
    /// The level in Settings.
    var level: ReasoningEffortLevel = .medium
    var fastMode = false

    /// `asked` is the level for this turn. Benson raises it after trouble and lowers it for a plain answer, and an exact
    /// choice moves with it: it is never undercut by a raise, nor exceeded by a cut.
    func effort(for asked: ReasoningEffortLevel, modelID: String) -> String {
        let mapped = ChatGPTEffort.value(for: asked, offered: offeredEfforts, modelID: modelID)
        guard let exactEffort, offeredEfforts.contains(exactEffort) else { return mapped }
        let all = ReasoningEffortLevel.allCases
        let (from, to) = (all.firstIndex(of: level) ?? 0, all.firstIndex(of: asked) ?? 0)
        if from == to { return exactEffort }
        let isHigher = ChatGPTEffort.rank(mapped) > ChatGPTEffort.rank(exactEffort)
        return (to > from) == isHigher ? mapped : exactEffort
    }
}
