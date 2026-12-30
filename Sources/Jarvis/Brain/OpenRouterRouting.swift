import Foundation
import os

/// OpenRouter provider routing that Benson chooses by itself, per model, before each request. There is no
/// setting: the request body's `provider` object asks for private providers wherever that cannot break or slow
/// the model, and stays out otherwise.
///
/// From openrouter.ai/docs/guides/routing/provider-selection, /docs/guides/features/zdr and the OpenAPI
/// `ProviderPreferences` schema (checked December 2026):
/// - `data_collection: "deny"` uses only providers that do not store prompts to train on them.
/// - `zdr: true` routes only to Zero Data Retention endpoints.
/// - `sort: "latency"` tries the provider with the lowest time to first token first and turns off load
///   balancing. Benson's replies are short tool calls, so the first token matters more than tokens per second
///   (`sort: "throughput"`, which the `:nitro` suffix also selects). Benson sends the field and keeps the model ID.
/// - `service_tier: "ultrafast"`, next to `provider`, tries the ultra-fast services of a model first, then the priority
///   ones, then the usual ones (docs/guides/features/service-tiers). `sort` and `:nitro` never reach an ultra-fast one.
/// - Chat Completions and the Anthropic-format Messages API take the same `provider` object.
///
/// The rules, decided from OpenRouter's public lists (`OpenRouterModelPrivacy`), never from a failed request:
/// - Claude: no `provider` object at all, so the request body is exactly what it was. Anthropic does not train on
///   API data, its own endpoints keep prompts for 30 days (so `zdr` would move Claude off them), and any filter
///   that moved Haiku off Anthropic's endpoint could cost it its prompt cache and its speed.
/// - Open-weight models with a ZDR endpoint that calls tools (DeepSeek, Qwen, GLM, Kimi and so on): `zdr` and
///   `data_collection: "deny"`.
/// - Closed models with such an endpoint: `data_collection: "deny"` only, so `zdr` does not push them off their
///   maker's own servers.
/// - Any other model: no `provider` object, OpenRouter's normal routing.
/// - The DeepSeek V4.1 Flash (Dec) quick pick: `service_tier: "ultrafast"`, always with `zdr` and
///   `data_collection: "deny"`, and no `sort`. With the same 36 requests its first step came after 0.91 s, against 1.40 s
///   with `sort: "latency"`, for a third less. Only this one: the ultra-fast services of others cost up to five times as much.
///   `only` keeps it at the American companies of `fastestServices`, because Settings and the README promise that.
/// - A model that already gets a `provider` object asks for the provider that answers first on its fast and
///   vision turns too (`preferringLatency`); a model with no `provider` object, such as Claude, stays without one.
public struct OpenRouterRouting: Equatable, Sendable {
    /// `data_collection: "deny"`.
    public var denyDataCollection: Bool
    /// `zdr: true`.
    public var zeroRetention: Bool
    /// `service_tier: "ultrafast"`: the fastest service that runs the model (the quick pick, every turn).
    public var fastestFirst: Bool
    /// `sort: "latency"` for one request: set on fast and vision turns of a model that already has private
    /// routing (`preferringLatency`). Deep turns keep OpenRouter's normal order.
    public var lowestLatencyFirst: Bool

    public init(
        denyDataCollection: Bool = false,
        zeroRetention: Bool = false,
        fastestFirst: Bool = false,
        lowestLatencyFirst: Bool = false
    ) {
        self.denyDataCollection = denyDataCollection
        self.zeroRetention = zeroRetention
        self.fastestFirst = fastestFirst
        self.lowestLatencyFirst = lowestLatencyFirst
    }

    public static let off = OpenRouterRouting()

    /// The only companies that may run the DeepSeek quick pick. OpenRouter's lists of 25 December 2026 (`GET /providers`,
    /// `GET /endpoints/zdr`) name each of them as American, and as keeping no data. DeepSeek itself is not among them,
    /// and neither is Together: in November 2026 it reported that stored prompts of its customers had been taken.
    public static let fastestServices = ["fireworks", "baseten", "inference-net", "modal", "morph"]

    public var isOff: Bool { !denyDataCollection && !zeroRetention && !fastestFirst && !lowestLatencyFirst }

    /// The same routing asking for the provider that answers first, for short tool-calling turns.
    public var preferringLatency: OpenRouterRouting {
        var copy = self
        copy.lowestLatencyFirst = true
        return copy
    }

    /// The `provider` object for a request to `endpointURL`, or nil when there is nothing to ask for or the
    /// endpoint is not OpenRouter (local servers, Vercel and direct Anthropic never get it).
    public func providerObject(endpointURL: URL?) -> [String: Any]? {
        guard !isOff, ProviderCachePolicy.isOpenRouter(endpointURL) else { return nil }
        var provider: [String: Any] = [:]
        if zeroRetention { provider["zdr"] = true }
        if denyDataCollection { provider["data_collection"] = "deny" }
        if fastestFirst { provider["only"] = Self.fastestServices }
        // Sorting would lead away from the fastest service.
        if lowestLatencyFirst, !fastestFirst { provider["sort"] = "latency" }
        return provider.isEmpty ? nil : provider
    }

    /// The `service_tier` for a request to `endpointURL`, or nil for the usual service.
    public func serviceTier(endpointURL: URL?) -> String? {
        fastestFirst && ProviderCachePolicy.isOpenRouter(endpointURL) ? "ultrafast" : nil
    }

    /// The routing for `modelID`. `privacy` is what OpenRouter's lists said at the last refresh.
    public static func automatic(modelID: String, privacy: OpenRouterModelPrivacy?) -> OpenRouterRouting {
        let model = modelID.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !model.isEmpty, !OpenRouterCatalog.usesAnthropicMessagesAPI(modelID: model) else { return .off }
        // Settings says of this one that it runs only where no data is kept, whatever the lists say.
        if OpenRouterCatalog.quickPicks.contains(where: { $0.id == model && $0.prefersFastestProvider }) {
            return OpenRouterRouting(denyDataCollection: true, zeroRetention: true, fastestFirst: true)
        }
        guard let privacy, privacy.zeroRetentionModelIDs.contains(model) else { return .off }
        return OpenRouterRouting(denyDataCollection: true, zeroRetention: privacy.openWeightModelIDs.contains(model))
    }

    /// True for OpenRouter's "no provider fits the routing" failures: a 404 such as "No endpoints found matching
    /// your data policy", "No allowed providers are available for the selected model", or the documented 503
    /// "no available model provider that meets your routing requirements".
    public static func isNoMatchingProviderError(_ text: String) -> Bool {
        let low = text.lowercased()
        let cues = [
            "data policy",
            "no allowed providers",
            "routing requirements",
            "guardrail restriction",
            "zero data retention",
            "zdr"
        ]
        return cues.contains { low.contains($0) }
    }

    /// One plain sentence for that failure. With Benson's own routing in play it says the private providers are
    /// busy or gone; otherwise the user's OpenRouter account settings are the likely cause.
    public static func noMatchingProviderMessage(routing: OpenRouterRouting) -> String {
        if routing.zeroRetention {
            return "No OpenRouter provider that keeps no data is serving this model right now. Try again in a few minutes, or pick another model."
        }
        if routing.denyDataCollection {
            return "No OpenRouter provider that skips training on your data is serving this model right now. Try again in a few minutes, or pick another model."
        }
        return "OpenRouter has no provider for this model that fits your account's privacy settings. Check them on openrouter.ai, or pick another model."
    }
}

/// What OpenRouter's public lists say about each model's providers, saved between launches.
public struct OpenRouterModelPrivacy: Codable, Equatable, Sendable {
    /// Models with at least one Zero Data Retention endpoint that calls tools (`GET /endpoints/zdr`).
    public var zeroRetentionModelIDs: Set<String>
    /// Models with open weights (`is_open_weight` in `GET /models`).
    public var openWeightModelIDs: Set<String>
    public var fetchedAt: Date

    public init(zeroRetentionModelIDs: Set<String>, openWeightModelIDs: Set<String>, fetchedAt: Date) {
        self.zeroRetentionModelIDs = zeroRetentionModelIDs
        self.openWeightModelIDs = openWeightModelIDs
        self.fetchedAt = fetchedAt
    }

    private struct ZDRList: Decodable {
        struct Endpoint: Decodable {
            let modelId: String?
            let supportedParameters: [String]?
        }

        let data: [Endpoint]
    }

    private struct ModelList: Decodable {
        struct Model: Decodable {
            let id: String
            let isOpenWeight: Bool?
        }

        let data: [Model]
    }

    private static func decoder() -> JSONDecoder {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return decoder
    }

    /// Models that have a ZDR endpoint able to call tools (Benson always sends its `execute_batch` tool).
    public static func zeroRetentionModelIDs(fromZDRList data: Data) throws -> Set<String> {
        let endpoints = try decoder().decode(ZDRList.self, from: data).data
        return Set(endpoints.compactMap { endpoint -> String? in
            guard let id = endpoint.modelId?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased(), !id.isEmpty,
                  endpoint.supportedParameters?.contains("tools") == true else { return nil }
            return id
        })
    }

    public static func openWeightModelIDs(fromModelList data: Data) throws -> Set<String> {
        let models = try decoder().decode(ModelList.self, from: data).data
        return Set(models.compactMap { $0.isOpenWeight == true ? $0.id.lowercased() : nil })
    }
}

/// Keeps `OpenRouterModelPrivacy` fresh in the background. Requests only read the saved copy, so routing never
/// waits on the network. Both lists are public: fetching them sends no key and nothing about the user.
public final class OpenRouterPrivacyStore: @unchecked Sendable {
    public static let shared = OpenRouterPrivacyStore()

    /// How old the saved lists may get before a routing decision asks for new ones.
    public static let maxAge: TimeInterval = 24 * 60 * 60
    static let defaultsKey = "jarvis.openRouter.modelPrivacy"

    public typealias Fetcher = @Sendable () async throws -> OpenRouterModelPrivacy

    private struct State {
        var privacy: OpenRouterModelPrivacy?
        var refreshing = false
    }

    private let state: OSAllocatedUnfairLock<State>
    private let defaults: UserDefaults
    private let fetcher: Fetcher

    public init(defaults: UserDefaults = .standard, fetcher: Fetcher? = nil) {
        self.defaults = defaults
        self.fetcher = fetcher ?? { try await OpenRouterPrivacyStore.fetchFromOpenRouter() }
        let saved = defaults.data(forKey: Self.defaultsKey).flatMap { try? JSONDecoder().decode(OpenRouterModelPrivacy.self, from: $0) }
        self.state = OSAllocatedUnfairLock(initialState: State(privacy: saved))
    }

    public var privacy: OpenRouterModelPrivacy? { state.withLock { $0.privacy } }

    public func routing(forModel modelID: String) -> OpenRouterRouting {
        OpenRouterRouting.automatic(modelID: modelID, privacy: privacy)
    }

    /// Starts a background refresh when the saved lists are missing or older than `maxAge`.
    @discardableResult
    public func refreshIfStale(maxAge: TimeInterval = OpenRouterPrivacyStore.maxAge, now: Date = Date()) -> Task<Void, Never>? {
        let stale = state.withLock { s -> Bool in
            guard let fetched = s.privacy?.fetchedAt else { return true }
            return now.timeIntervalSince(fetched) > maxAge
        }
        return stale ? refresh() : nil
    }

    /// Starts a background refresh unless one is already running. A failed fetch keeps the saved lists.
    @discardableResult
    public func refresh() -> Task<Void, Never>? {
        let start = state.withLock { s -> Bool in
            guard !s.refreshing else { return false }
            s.refreshing = true
            return true
        }
        guard start else { return nil }
        let fetcher = self.fetcher
        return Task.detached(priority: .utility) { [weak self] in
            let fresh = try? await fetcher()
            self?.finishRefresh(with: fresh)
        }
    }

    private func finishRefresh(with fresh: OpenRouterModelPrivacy?) {
        state.withLock { s in
            s.refreshing = false
            if let fresh { s.privacy = fresh }
        }
        if let fresh, let data = try? JSONEncoder().encode(fresh) {
            defaults.set(data, forKey: Self.defaultsKey)
        }
    }

    public static func fetchFromOpenRouter() async throws -> OpenRouterModelPrivacy {
        async let zdr = getPublic(path: "/endpoints/zdr")
        async let models = getPublic(path: "/models")
        let zeroRetention = try OpenRouterModelPrivacy.zeroRetentionModelIDs(fromZDRList: try await zdr)
        let openWeight = try OpenRouterModelPrivacy.openWeightModelIDs(fromModelList: try await models)
        guard !zeroRetention.isEmpty, !openWeight.isEmpty else { throw URLError(.cannotParseResponse) }
        return OpenRouterModelPrivacy(zeroRetentionModelIDs: zeroRetention, openWeightModelIDs: openWeight, fetchedAt: Date())
    }

    private static func getPublic(path: String) async throws -> Data {
        guard let url = URL(string: OpenRouterCatalog.baseURL + path) else { throw URLError(.badURL) }
        var req = URLRequest(url: url)
        req.setValue(OpenRouterCatalog.appTitle, forHTTPHeaderField: "X-Title")
        req.setValue(OpenRouterCatalog.appReferer, forHTTPHeaderField: "HTTP-Referer")
        let session = LLMNetworking.makeHardenedSession(requestTimeout: 15, resourceTimeout: 30)
        defer { session.finishTasksAndInvalidate() }
        let (data, response) = try await session.data(for: req)
        guard (response as? HTTPURLResponse)?.statusCode == 200 else { throw URLError(.badServerResponse) }
        return data
    }
}
