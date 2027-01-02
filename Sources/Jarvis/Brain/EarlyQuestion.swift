import Foundation

/// A yes or no from the user's own model about a sentence that is still being said. A no costs nothing but the head start,
/// so everything that goes wrong is a no.
///
/// The words were chosen on 91 sentences and then tried on new ones: `isFirstStep` 42 of 46 right with DeepSeek V4.1 Flash
/// and 41 with Claude Haiku 5.5, `isNeeded` 23 of 24. An answer takes about half a second.
enum EarlyQuestion: Sendable {
    /// Opening it is where the request begins.
    case isFirstStep
    /// The request goes on in this app.
    case isNeeded
    /// The words that were written down are another command that was heard wrong (`SystemViews`).
    case wasHeardWrong

    var instructions: String {
        switch self {
        case .isFirstStep:
            return """
            Someone is talking to the assistant on their computer. The sentence is not finished, so you hear only its beginning. To save time, the assistant can open the named app or site now. Would that be the first step of what the person asks for?
            No if the first step is something else, such as answering, drawing, writing or typing, or making something about it. No if they only mention it, ask about it, want it closed or left alone, want it later, or are passing words on for someone else.
            Answer with one word: yes or no.
            """
        case .isNeeded:
            return """
            You hear the beginning of what someone says to the assistant on their computer; the rest is still to come. Will the assistant have to work in the named app itself to do what is asked so far? If so, it can start that app in the background now.
            No if the name is only something to search for, read about, write or type, if it is only mentioned or asked about, if it is to be closed or left alone, or if you doubt it.
            Answer with one word: yes or no.
            """
        case .wasHeardWrong:
            return """
            Speech recognition wrote down what someone said to the assistant on their computer, and it can mishear a word. Did they most likely say the other sentence?
            No if the words make sense as they are and ask for something else, such as an app, a file or a setting of that name, or sharing, closing or sorting something. No if you doubt it.
            Answer with one word: yes or no.
            """
        }
    }

    func words(name: String, said: String) -> String {
        if self == .wasHeardWrong { return "Written down: \"\(said)\"\nThe other sentence: \"\(name)\"" }
        return "\(self == .isFirstStep ? "App or site" : "App"): \(name)\nWords so far: \"\(said.prefix(300))\u{2026}\""
    }

    static func isYes(_ answer: String) -> Bool { answer.lowercased().split { !$0.isLetter }.first == "yes" }
}

/// Sends it through OpenRouter, for any model there.
final class EarlyQuestionClient: Sendable {
    static let shared = EarlyQuestionClient()

    struct Answer: Sendable, Equatable {
        let isYes: Bool
        let inputTokens: Int
        let outputTokens: Int
        let costUSD: Double
    }

    private let session: URLSession
    static let url = URL(string: OpenRouterCatalog.baseURL + "/chat/completions")!
    static func url(for key: String) -> URL { URL(string: OpenRouterCatalog.baseURL(for: key) + "/chat/completions")! }

    init(session: URLSession = LLMNetworking.makeHardenedSession(requestTimeout: 3, resourceTimeout: 4)) { self.session = session }

    static func body(_ question: EarlyQuestion, name: String, said: String, modelID: String, routing: OpenRouterRouting) -> [String: Any] {
        body(instructions: question.instructions, words: question.words(name: name, said: said), maxTokens: 20, modelID: modelID, routing: routing)
    }

    /// `effort`: how much it thinks first. nil: not at all.
    static func body(instructions: String, words: String, maxTokens: Int, modelID: String, routing: OpenRouterRouting, effort: String? = nil) -> [String: Any] {
        var body: [String: Any] = [
            "model": modelID, "max_tokens": maxTokens, "reasoning": ["enabled": false],
            "messages": [["role": "system", "content": instructions], ["role": "user", "content": words]]
        ]
        body["provider"] = routing.preferringLatency.providerObject(endpointURL: url)
        if routing.isOff { body["provider"] = nil }
        if let effort {
            body["reasoning"] = nil
            body["reasoning_effort"] = effort
        // Claude is asked the way it was tried, without it.
        } else if !OpenRouterCatalog.usesAnthropicMessagesAPI(modelID: modelID) { body["temperature"] = 0 }
        body["service_tier"] = routing.serviceTier(endpointURL: url)
        return body
    }

    /// The answer as it was written, and what it cost.
    struct Reply: Sendable, Equatable {
        let text: String
        let inputTokens: Int
        let outputTokens: Int
        let costUSD: Double
    }

    static func answer(from data: Data) -> Answer? {
        reply(from: data).map { Answer(isYes: EarlyQuestion.isYes($0.text), inputTokens: $0.inputTokens, outputTokens: $0.outputTokens, costUSD: $0.costUSD) }
    }

    static func reply(from data: Data) -> Reply? {
        guard let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let message = (root["choices"] as? [[String: Any]])?.first?["message"] as? [String: Any], let text = message["content"] as? String else { return nil }
        let usage = root["usage"] as? [String: Any] ?? [:]
        return Reply(
            text: text, inputTokens: usage["prompt_tokens"] as? Int ?? 0, outputTokens: usage["completion_tokens"] as? Int ?? 0,
            costUSD: LLMTokenUsage.openRouterCost(in: usage, endpointURL: url) ?? 0
        )
    }

    func ask(_ question: EarlyQuestion, name: String, said: String, modelID: String, key: String, routing: OpenRouterRouting) async -> Answer? {
        await send(Self.body(question, name: name, said: said, modelID: modelID, routing: routing), key: key).flatMap(Self.answer)
    }

    func write(instructions: String, words: String, maxTokens: Int, modelID: String, key: String, routing: OpenRouterRouting, effort: String? = nil) async -> Reply? {
        await send(Self.body(instructions: instructions, words: words, maxTokens: maxTokens, modelID: modelID, routing: routing, effort: effort), key: key).flatMap(Self.reply)
    }

    private func send(_ body: [String: Any], key: String) async -> Data? {
        var request = URLRequest(url: Self.url(for: key))
        request.httpMethod = "POST"
        request.setValue("Bearer \(key)", forHTTPHeaderField: "Authorization")
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.setValue(OpenRouterCatalog.appTitle, forHTTPHeaderField: "X-Title")
        request.setValue(OpenRouterCatalog.appReferer, forHTTPHeaderField: "HTTP-Referer")
        BensonPro.name(&request, command: nil, isBeside: true)
        request.httpBody = try? JSONSerialization.data(withJSONObject: body)
        guard let (data, response) = try? await session.data(for: request), (response as? HTTPURLResponse)?.statusCode == 200 else { return nil }
        return data
    }
}
