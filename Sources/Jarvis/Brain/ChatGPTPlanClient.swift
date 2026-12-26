import Foundation

/// Why the ChatGPT plan did not answer, where waiting or trying again does not help.
public enum ChatGPTPlanError: Error, Equatable, LocalizedError {
    case signInNeeded
    /// The plan's own limit, or the one the user has set for Benson. OpenAI does not say which.
    case limitReached
    /// This account, workspace or region may not use its plan in other apps.
    case notAllowed

    public var errorDescription: String? {
        switch self {
        case .signInNeeded: return "Benson is not signed in to ChatGPT."
        case .limitReached: return "A ChatGPT usage limit was reached."
        case .notAllowed: return "This ChatGPT account does not allow Benson to use its plan."
        }
    }

    static func isPlanCode(_ code: String) -> Bool {
        code.hasPrefix("subscription_sharing_") || code.hasPrefix("chatpass_")
    }

    /// Replaces a failure of the plan route by what it means. Everything else stays as it is and is handled like the same
    /// failure of any provider.
    static func explained(_ error: Error) -> Error {
        let status: Int?, code: String
        switch error as? LLMClientError {
        case .httpError(let httpStatus, let body): (status, code) = (httpStatus, planCode(in: body))
        case .serverStreamError(let type, _): (status, code) = (nil, type)
        default: return error
        }
        switch code {
        case "subscription_sharing_usage_limit_exceeded", "subscription_sharing_workplace_individual_usage_limit_exceeded":
            return ChatGPTPlanError.limitReached
        case "subscription_sharing_user_not_eligible", "chatpass_v2_scope_not_authorized", "chatpass_v2_invalid_authorization_context":
            return ChatGPTPlanError.notAllowed
        case "subscription_sharing_invalid_user":
            return ChatGPTPlanError.signInNeeded
        case "subscription_sharing_usage_unavailable", "subscription_sharing_user_unavailable":
            // OpenAI could not look it up just now. This is what the retries wait for.
            return LLMClientError.serverStreamError(type: "overloaded_error", message: "ChatGPT could not check the plan")
        case _ where isPlanCode(code):
            return LLMClientError.serverStreamError(type: "invalid_request_error", message: code)
        default:
            switch status {
            case 401: return ChatGPTPlanError.signInNeeded
            case 403: return ChatGPTPlanError.notAllowed
            default: return error
            }
        }
    }

    /// `{"error":{"code":"..."}}`, or a sentence with the code in it under `detail`.
    private static func planCode(in body: String) -> String {
        body.firstMatch(of: /(?:subscription_sharing|chatpass)_[a-z0-9_]+/).map { String($0.output) } ?? ""
    }
}

/// Shapes a request the way the ChatGPT plan route takes it (developers.openai.com/siwc, "Preview limitations", checked
/// December 2026). It is the Responses API with a few fields refused and tools only inside a namespace.
enum ChatGPTPlanRequest {
    /// The route turns down bodies over about 1 MB, which a few screenshots reach.
    static let maxBodyBytes = 1_000_000
    /// Groups Benson's requests, so that OpenAI finds what it has cached of the last one. New at each start of the app.
    static let sessionID = UUID().uuidString.lowercased()

    static func body(_ payload: LLMRequestPayload, options: ChatGPTPlanOptions) throws -> (data: Data, messages: [ConversationMessage]) {
        var messages = payload.messages
        while true {
            let data = try LLMNetworking.serializeRequestBody(fields(payload, messages: messages, options: options))
            guard data.count > maxBodyBytes, dropPictures(from: &messages, bytes: data.count - maxBodyBytes) else { return (data, messages) }
        }
    }

    static func fields(_ payload: LLMRequestPayload, messages: [ConversationMessage], options: ChatGPTPlanOptions) -> [String: Any] {
        var body = OpenAIClient.shared.buildRequestBody(
            messages: messages,
            systemPrompt: payload.systemPrompt,
            modelID: payload.modelID,
            tier: payload.tier,
            reasoningEffort: payload.reasoningEffort,
            moreRoom: payload.moreRoom,
            effortOverride: options.effort(for: payload.reasoningEffort, modelID: payload.modelID),
            imageDetailOverride: nil,
            fastModeOverride: false
        )
        body["stream"] = true
        body["max_output_tokens"] = nil
        body["prompt_cache_key"] = sessionID
        body["tools"] = [[
            "type": "namespace",
            "name": "benson",
            "description": "Act on this Mac and answer the user.",
            "tools": body["tools"] ?? []
        ] as [String: Any]]
        // There is one tool, so this is the same as naming it.
        body["tool_choice"] = "required"
        if options.fastMode { body["service_tier"] = ChatGPTPlanCatalog.fastServiceTier }
        return body
    }

    /// Takes out the oldest pictures until `bytes` are gone, but never the newest: that is the screen as it is now.
    /// False when nothing is left to take.
    static func dropPictures(from messages: inout [ConversationMessage], bytes: Int) -> Bool {
        let withPictures = messages.indices.filter { messages[$0].hasImage }
        guard let newest = withPictures.last else { return false }
        var gone = 0
        for index in withPictures.dropLast() where gone < bytes {
            gone += messages[index].picturesBase64.reduce(0) { $0 + $1.utf8.count }
            messages[index].clearImage()
        }
        if gone == 0, messages[newest].closeUpBase64 != nil {
            messages[newest].closeUpBase64 = nil
            return true
        }
        return gone > 0
    }
}

/// Runs Benson on the user's ChatGPT plan instead of an API key: OpenAI's Responses API, with the token of "Continue with
/// ChatGPT". Nothing here ever turns to an API key, so a used-up plan costs nothing.
struct ChatGPTPlanClient: JarvisLLMClient {
    typealias Send = @Sendable (
        _ request: Request, _ payload: LLMRequestPayload, _ trace: LLMRequestTrace, _ callbacks: Callbacks
    ) async throws -> LLMResponseResult

    struct Request: Sendable {
        let body: Data
        let token: String
        let thinksLong: Bool
    }

    struct Callbacks: Sendable {
        let onActionReady: @Sendable (ActionStep) -> Void
        let onSayDelta: @Sendable (String) -> Void
        let onIgnoreKnown: @Sendable (Bool) -> Void
    }

    let options: ChatGPTPlanOptions
    var session = ChatGPTSession.shared
    var send: Send = Self.sendToOpenAI

    /// Opens the connection and replaces a token that is about to run out, while the user is still talking.
    static func prewarm() {
        OpenAIClient.shared.prewarmConnection()
        Task.detached(priority: .utility) { _ = try? await ChatGPTSession.shared.accessToken(margin: ChatGPTSession.idleMargin) }
    }

    func executePlan(_ payload: LLMRequestPayload) async throws -> LLMResponseResult {
        // The route only streams.
        try await executePlanStreaming(payload, onActionReady: { _ in }, onSayDelta: { _ in })
    }

    func executePlanStreaming(
        _ payload: LLMRequestPayload,
        onActionReady: @escaping @Sendable (ActionStep) -> Void
    ) async throws -> LLMResponseResult {
        try await executePlanStreaming(payload, onActionReady: onActionReady, onSayDelta: { _ in })
    }

    func executePlanStreaming(
        _ payload: LLMRequestPayload,
        onActionReady: @escaping @Sendable (ActionStep) -> Void,
        onSayDelta: @escaping @Sendable (String) -> Void
    ) async throws -> LLMResponseResult {
        try await executePlanStreaming(payload, onActionReady: onActionReady, onSayDelta: onSayDelta, onIgnoreKnown: { _ in })
    }

    func executePlanStreaming(
        _ payload: LLMRequestPayload,
        onActionReady: @escaping @Sendable (ActionStep) -> Void,
        onSayDelta: @escaping @Sendable (String) -> Void,
        onIgnoreKnown: @escaping @Sendable (Bool) -> Void
    ) async throws -> LLMResponseResult {
        let callbacks = Callbacks(onActionReady: onActionReady, onSayDelta: onSayDelta, onIgnoreKnown: onIgnoreKnown)
        do {
            let token = try await session.accessToken()
            do {
                return try await attempt(payload, token: token, callbacks: callbacks)
            } catch LLMClientError.httpError(401, _) {
                // Turned down before its time, for example after the user signed out everywhere. One new token, one more try.
                return try await attempt(payload, token: session.accessToken(insteadOf: token), callbacks: callbacks)
            }
        } catch {
            throw ChatGPTPlanError.explained(error)
        }
    }

    private func attempt(_ payload: LLMRequestPayload, token: String, callbacks: Callbacks) async throws -> LLMResponseResult {
        let trace = LLMRequestTrace(provider: "ChatGPT", api: "responses", model: payload.modelID, streaming: true, perception: payload.perception)
        let (body, messages) = try ChatGPTPlanRequest.body(payload, options: options)
        trace.markBuilt(bodyBytes: body.count, messages: messages)
        let effort = options.effort(for: payload.reasoningEffort, modelID: payload.modelID)
        let request = Request(body: body, token: token, thinksLong: ChatGPTEffort.thinksLong(effort))
        return try await send(request, payload, trace, callbacks).coveredByPlan()
    }

    private static let sendToOpenAI: Send = { request, payload, trace, callbacks in
        let clock = ContinuousClock()
        return try await OpenAIClient.shared.streamResponses(
            httpBody: request.body,
            bearerToken: request.token,
            headers: ["session-id": ChatGPTPlanRequest.sessionID],
            thinksLong: request.thinksLong,
            payload: payload,
            trace: trace,
            fastMode: false,
            start: clock.now,
            clock: clock,
            onActionReady: callbacks.onActionReady,
            onSayDelta: callbacks.onSayDelta,
            onIgnoreKnown: callbacks.onIgnoreKnown
        )
    }
}

private extension LLMResponseResult {
    /// The same answer at no cost: the plan has paid for it, so it counts neither as spending nor toward the daily limit.
    func coveredByPlan() -> LLMResponseResult {
        var copy = LLMResponseResult(
            plan: plan,
            latencyMs: latencyMs,
            modelUsed: modelUsed,
            usage: usage.map {
                LLMTokenUsage(
                    inputTokens: $0.inputTokens, cachedReadTokens: $0.cachedReadTokens, cacheWriteTokens: $0.cacheWriteTokens,
                    outputTokens: $0.outputTokens, estimatedUSD: 0
                )
            }
        )
        copy.repliedWithoutTool = repliedWithoutTool
        copy.serverWebSearches = serverWebSearches
        copy.trace = trace
        return copy
    }
}
