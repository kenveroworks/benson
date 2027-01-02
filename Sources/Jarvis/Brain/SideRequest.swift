import Foundation

/// Asks the user's own AI something beside whatever Benson is doing: instructions and what was said so far go in, plain text
/// comes out. No tools, no more of the screen than the pictures it is given, and the conversation with the user knows nothing
/// of it.
struct SideRequest: Sendable {
    /// How the model in use is reached.
    enum API: Sendable, Equatable { case messages, responses, chat, chatGPTPlan }

    struct Route: Sendable {
        /// Who is paid for it.
        var label = ""
        let api: API
        let modelID: String
        let key: String
        var baseURL: String?
        var routing: OpenRouterRouting = .off
    }

    struct Picture: Sendable, Equatable {
        /// What the AI is told it is.
        let name: String
        let jpeg: Data
    }

    struct Turn: Sendable, Equatable {
        let isUser: Bool
        var text: String
        /// They come before the text.
        var pictures: [Picture] = []
    }

    struct Reply: Sendable, Equatable {
        var text = ""
        var wasCutOff = false
        var usage: LLMTokenUsage?
    }

    let route: Route
    let instructions: String
    let turns: [Turn]
    var maxTokens = 2_000
    /// Off: it answers at once, where the model can.
    var thinks = true
    /// For code: the likeliest next word, so that hardly a slip gets in. Only a model that is known to take it hears of it.
    var isExact = false
    /// What it is counted as with Benson Pro. The same name again is the same command: one that is tried twice, or all that a background task asks.
    var command = BensonPro.newCommand()

    func send() async throws -> Reply {
        let token = route.api == .chatGPTPlan ? try await ChatGPTSession.shared.accessToken() : route.key
        let request = try request(token: token)
        let (data, response) = try await Self.session.data(for: request)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        guard (200..<300).contains(status), let url = request.url else {
            throw LLMClientError.httpError(status, LLMNetworking.scrubErrorBody(String(decoding: data.prefix(2_000), as: UTF8.self), secretKey: token))
        }
        return Self.reply(from: data, route: route, url: url)
    }

    // MARK: - The request

    static func url(_ route: Route) -> URL? {
        switch route.api {
        case .messages: return AnthropicClient.resolvedEndpointURL(from: route.baseURL)
        case .chat: return CustomOpenAIClient.resolvedEndpointURL(from: route.baseURL)
        case .responses, .chatGPTPlan: return OpenAIClient.endpointURL
        }
    }

    func body(url: URL) -> [String: Any] {
        var body: [String: Any] = ["model": route.modelID]
        let said = turns.map { ["role": $0.isUser ? "user" : "assistant", "content": content(of: $0)] as [String: Any] }
        switch route.api {
        case .messages:
            body["max_tokens"] = maxTokens
            body["output_config"] = ["effort": "low"]
            body["system"] = instructions
            body["messages"] = said
            body["provider"] = route.routing.providerObject(endpointURL: url)
        case .chat:
            body["max_tokens"] = maxTokens
            body["messages"] = [["role": "system", "content": instructions]] + said
            body["provider"] = route.routing.providerObject(endpointURL: url)
            if let tier = route.routing.serviceTier(endpointURL: url) {
                body["service_tier"] = tier
                if thinks { body["reasoning_effort"] = "low" } else { body["reasoning"] = OpenRouterReasoning.offValue }
            }
            // Told nothing, it thinks at high effort.
            if DeepSeekCatalog.isDeepSeek(url) { body["thinking"] = ["type": "disabled"] }
            // Told nothing, some of its models think long, and the thoughts take up room as well.
            if GeminiCatalog.isGemini(url) {
                body["reasoning_effort"] = GeminiCatalog.effort(thinks ? .low : .lowest, modelID: route.modelID)
                body["max_tokens"] = maxTokens + (thinks ? 4_096 : 1_024)
            }
            if isExact, body["service_tier"] != nil || DeepSeekCatalog.isDeepSeek(url) { body["temperature"] = 0.2 }
        case .responses, .chatGPTPlan:
            body["instructions"] = instructions
            body["input"] = said
            body["reasoning"] = ["effort": "low"]
            body["store"] = false
            // The plan takes no limit, and only answers in pieces.
            if route.api == .responses { body["max_output_tokens"] = maxTokens } else { body["stream"] = true }
        }
        return body
    }

    /// Text alone stays text. Each picture stands behind its name.
    private func content(of turn: Turn) -> Any {
        let isResponses = route.api == .responses || route.api == .chatGPTPlan
        func words(_ text: String) -> [String: Any] { ["type": isResponses ? (turn.isUser ? "input_text" : "output_text") : "text", "text": text] }
        guard isResponses || !turn.pictures.isEmpty else { return turn.text }
        return turn.pictures.flatMap { picture -> [[String: Any]] in
            let data = picture.jpeg.base64EncodedString(), address = "data:image/jpeg;base64,\(data)"
            switch route.api {
            case .messages: return [words("\(picture.name):"), ["type": "image", "source": ["type": "base64", "media_type": "image/jpeg", "data": data]]]
            case .chat: return [words("\(picture.name):"), ["type": "image_url", "image_url": ["url": address]]]
            case .responses, .chatGPTPlan: return [words("\(picture.name):"), ["type": "input_image", "image_url": address]]
            }
        } + [words(turn.text)]
    }

    func request(token: String) throws -> URLRequest {
        guard let url = Self.url(route) else { throw LLMClientError.invalidEndpoint(route.baseURL ?? "") }
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if route.api == .messages, route.baseURL == nil {
            request.setValue(token, forHTTPHeaderField: "x-api-key")
        } else if !token.isEmpty {
            request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        if route.api == .messages { request.setValue("2023-06-01", forHTTPHeaderField: "anthropic-version") }
        if route.api == .chatGPTPlan { request.setValue(ChatGPTPlanRequest.sessionID, forHTTPHeaderField: "session-id") }
        if ProviderCachePolicy.isOpenRouter(url) {
            request.setValue(OpenRouterCatalog.appTitle, forHTTPHeaderField: "X-Title")
            request.setValue(OpenRouterCatalog.appReferer, forHTTPHeaderField: "HTTP-Referer")
        }
        ProviderCachePolicy.introduce(&request)
        BensonPro.name(&request, command: command, isBeside: false)
        request.httpBody = try LLMNetworking.serializeRequestBody(body(url: url))
        return request
    }

    // MARK: - The answer

    static func reply(from data: Data, route: Route, url: URL) -> Reply {
        if route.api == .chatGPTPlan {
            // The last event holds the whole answer. A plan has paid for it, so it costs nothing.
            var reply = Reply()
            for line in String(decoding: data, as: UTF8.self).split(separator: "\n") where line.hasPrefix("data:") {
                guard let event = (try? JSONSerialization.jsonObject(with: Data(line.dropFirst(5).utf8))) as? [String: Any] else { continue }
                if event["type"] as? String == "response.output_text.delta" { reply.text += event["delta"] as? String ?? "" }
                if let response = event["response"] as? [String: Any], response["status"] as? String == "incomplete" { reply.wasCutOff = true }
            }
            return reply
        }
        guard let root = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else { return Reply() }
        switch route.api {
        case .messages:
            let text = (root["content"] as? [[String: Any]] ?? []).compactMap { $0["type"] as? String == "text" ? $0["text"] as? String : nil }.joined()
            return Reply(text: text, wasCutOff: root["stop_reason"] as? String == "max_tokens", usage: AnthropicClient.parseUsage(from: root, modelID: route.modelID, serverWebSearches: 0, endpointURL: url))
        case .chat:
            let choice = (root["choices"] as? [[String: Any]])?.first
            return Reply(
                text: (choice?["message"] as? [String: Any])?["content"] as? String ?? "", wasCutOff: choice?["finish_reason"] as? String == "length",
                usage: CustomOpenAIClient.parseUsage(from: root, modelID: route.modelID, isLocalEndpoint: CustomOpenAIClient.isLocalEndpoint(url), endpointURL: url)
            )
        case .responses, .chatGPTPlan:
            let parts = (root["output"] as? [[String: Any]] ?? []).flatMap { $0["content"] as? [[String: Any]] ?? [] }
            return Reply(
                text: parts.compactMap { $0["type"] as? String == "output_text" ? $0["text"] as? String : nil }.joined(),
                wasCutOff: root["status"] as? String == "incomplete", usage: OpenAIClient.parseUsage(from: root, modelID: route.modelID)
            )
        }
    }

    /// Tries again when the AI was only busy, the connection dropped, or no answer came within `limit`.
    func sendPatiently(waits: [Duration] = [.seconds(2), .seconds(6)], limit: Duration? = nil) async throws -> Reply {
        for wait in waits {
            do { return try await send(within: limit) } catch {
                guard Self.mayPass(error) else { throw error }
                try await Task.sleep(for: wait)
            }
        }
        return try await send(within: limit)
    }

    private func send(within limit: Duration?) async throws -> Reply {
        guard let limit else { return try await send() }
        return try await Self.within(limit) { try await send() }
    }

    /// What `work` gives, or a timeout. `work` ends then.
    static func within<T: Sendable>(_ limit: Duration, _ work: @escaping @Sendable () async throws -> T) async throws -> T {
        try await withThrowingTaskGroup(of: T.self) { group in
            group.addTask { try await work() }
            group.addTask {
                try await Task.sleep(for: limit)
                throw URLError(.timedOut)
            }
            defer { group.cancelAll() }
            guard let first = try await group.next() else { throw URLError(.timedOut) }
            return first
        }
    }

    static func mayPass(_ error: any Error) -> Bool {
        switch error {
        case LLMClientError.httpError(let status, _): return [408, 429].contains(status) || (500..<600).contains(status)
        case let url as URLError: return [.timedOut, .networkConnectionLost, .cannotConnectToHost].contains(url.code)
        default: return false
        }
    }

    /// Writing a whole page takes longer than any answer of Benson's.
    private static let session = LLMNetworking.makeHardenedSession(requestTimeout: 150, resourceTimeout: 240)

    /// For the user, in plain words.
    static func explain(_ error: any Error) -> String {
        if let problem = BensonPro.problem(error) { return problem.text }
        switch error {
        case let plan as ChatGPTPlanError: return plan.errorDescription ?? "ChatGPT did not answer."
        case LLMClientError.httpError(401, _), LLMClientError.httpError(403, _): return "Your AI provider turned the key down."
        case LLMClientError.httpError(402, _): return "Your AI account has no credit left."
        case LLMClientError.httpError(429, _): return "Your AI is busy. Try again in a moment."
        case LLMClientError.missingAPIKey: return "No AI is set up."
        case let url as URLError where url.code == .notConnectedToInternet: return "There is no internet connection."
        default: return "Your AI did not answer. Try again."
        }
    }
}
