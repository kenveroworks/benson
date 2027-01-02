import XCTest
@testable import JarvisCore

/// Google's Gemini with a key of its own. The same as `GeminiTests.cs`.
final class GeminiTests: XCTestCase {
    private let own = CustomOpenAIClient.resolvedEndpointURL(from: GeminiCatalog.baseURL)
    private let other = CustomOpenAIClient.resolvedEndpointURL(from: "https://api.example.com/v1")
    /// What Google answers, as it comes: in a list.
    private let wrongKey = #"[{"error":{"code":400,"message":"Please pass a valid API key","status":"INVALID_ARGUMENT"}}]"#
    private let wrongPlace = #"[{"error":{"code":400,"message":"User location is not supported for the API use.","status":"FAILED_PRECONDITION"}}]"#

    private func payload(_ model: String = GeminiCatalog.defaultModel, _ effort: ReasoningEffortLevel = .lowest) -> LLMRequestPayload {
        LLMRequestPayload(
            systemPrompt: "sys", messages: [ConversationMessage(role: .user, text: "what is this?", imageBase64: "AAAA", imageWidth: 4, imageHeight: 4)],
            tier: .fast, modelID: model, apiKey: "test", customBaseURL: GeminiCatalog.baseURL, reasoningEffort: effort
        )
    }

    private func body(_ payload: LLMRequestPayload, to url: URL?) -> [String: Any] { CustomOpenAIClient.shared.buildRequestBody(payload, endpointURL: url) }

    func testOnlyGoogleItselfIsGemini() {
        XCTAssertEqual(own?.absoluteString, "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions")
        XCTAssertTrue(GeminiCatalog.isGemini(own))
        XCTAssertTrue(GeminiCatalog.isGemini(URL(string: "https://GenerativeLanguage.googleapis.com/v1beta/openai/models")))
        for address in ["http://generativelanguage.googleapis.com/x", "https://generativelanguage.googleapis.com.evil.example/x", "https://openrouter.ai/api/v1/chat/completions"] {
            XCTAssertFalse(GeminiCatalog.isGemini(URL(string: address)), address)
        }
        XCTAssertFalse(GeminiCatalog.isGemini(nil))
    }

    /// It can't be switched off, and told nothing some models think long.
    func testItIsAlwaysToldHowHardToThink() {
        let said: [(ReasoningEffortLevel, String)] = [(.lowest, "minimal"), (.medium, "medium"), (.high, "high")]
        for model in GeminiCatalog.models {
            for (effort, word) in said { XCTAssertEqual(body(payload(model, effort), to: own)["reasoning_effort"] as? String, word, model) }
        }
        XCTAssertEqual(body(payload("gemini-3.8-pro"), to: own)["reasoning_effort"] as? String, "low", "some refuse \"minimal\"")
        XCTAssertNil(body(payload(), to: other)["reasoning_effort"])
        XCTAssertEqual(body(payload(), to: own)["max_tokens"] as? Int, 16_384)
        XCTAssertEqual(SimpleEffortLevel.allCases.map { GeminiCatalog.effort($0.effort, modelID: GeminiCatalog.heliumModel) }, ["minimal", "medium", "high"])
    }

    func testItSaysWhatARequestTook() throws {
        func sent(_ base: String) throws -> [String: Any] {
            let url = try XCTUnwrap(CustomOpenAIClient.resolvedEndpointURL(from: base))
            let request = try CustomOpenAIClient.shared.makeURLRequest(payload: payload(), endpointURL: url, streaming: true)
            return try XCTUnwrap(JSONSerialization.jsonObject(with: try XCTUnwrap(request.httpBody)) as? [String: Any])
        }
        XCTAssertEqual(try sent(GeminiCatalog.baseURL)["stream_options"] as? [String: Bool], ["include_usage": true])
        XCTAssertNil(try sent("https://api.example.com/v1")["stream_options"])
        // The thoughts are only in the total.
        let root: [String: Any] = ["usage": ["prompt_tokens": 1_000, "completion_tokens": 100, "total_tokens": 1_400]]
        func output(_ url: URL?) -> Int? { CustomOpenAIClient.parseUsage(from: root, modelID: GeminiCatalog.defaultModel, isLocalEndpoint: false, endpointURL: url)?.outputTokens }
        XCTAssertEqual(output(own), 400)
        XCTAssertEqual(output(other), 100)
    }

    func testItCostsWhatGoogleTakesForIt() {
        XCTAssertEqual(GeminiCatalog.price("gemini-3.5-flash-lite"), .init(input: 0.30, cached: 0.03, output: 2.50))
        XCTAssertEqual(GeminiCatalog.price(" models/gemini-helium "), .init(input: 1.50, cached: 0.075, output: 7.50))
        XCTAssertNil(GeminiCatalog.price("google/gemini-helium"), "OpenRouter has prices of its own")
        XCTAssertEqual(JarvisPrompts.estimateCostUSD(modelID: "gemini-helium", uncachedInput: 1_000_000, cachedRead: 1_000_000, output: 1_000_000), 9.075, accuracy: 0.0001)
    }

    func testAQuestionOnTheSideHasRoomForItsThoughts() throws {
        func side(_ base: String, thinks: Bool) throws -> [String: Any] {
            var side = SideRequest(route: .init(api: .chat, modelID: GeminiCatalog.defaultModel, key: "k", baseURL: base), instructions: "Answer.", turns: [.init(isUser: true, text: "Is it done?")])
            side.thinks = thinks
            return side.body(url: try XCTUnwrap(SideRequest.url(side.route)))
        }
        XCTAssertEqual(try side(GeminiCatalog.baseURL, thinks: true)["reasoning_effort"] as? String, "low")
        XCTAssertEqual(try side(GeminiCatalog.baseURL, thinks: false)["reasoning_effort"] as? String, "minimal")
        XCTAssertGreaterThan(try XCTUnwrap(side(GeminiCatalog.baseURL, thinks: true)["max_tokens"] as? Int), 2_000)
        XCTAssertNil(try side("https://api.example.com/v1", thinks: true)["reasoning_effort"])
    }

    /// Google answers a wrong key with 400, which elsewhere means that something in the request isn't understood.
    func testAWrongKeyIsCalledThat() throws {
        for body in [wrongKey, #"{"error":{"code":400,"message":"Invalid Auth key."}}"#, #"{"error":{"message":"API key not valid. Please pass a valid API key."}}"#] {
            XCTAssertEqual(APIKeyValidator.interpret(statusCode: 400, body: body, provider: .gemini), .rejected, body)
            let refused = try XCTUnwrap(GeminiCatalog.refusal(body))
            XCTAssertEqual(LLMErrorClassifier.kind(of: refused), .invalidKey)
            XCTAssertEqual(ErrorPresenter.present(classification: LLMErrorClassifier.present(refused, provider: "Gemini"), provider: .gemini).kind, .rejectedKey)
        }
        XCTAssertNil(GeminiCatalog.refusal(#"[{"error":{"code":400,"message":"Invalid value at 'reasoning_effort'"}}]"#), "asked in other words, that may work")
        XCTAssertEqual(LLMErrorClassifier.parseErrorBody(wrongKey).message, "Please pass a valid API key")
        XCTAssertNotEqual(APIKeyValidator.interpret(statusCode: 400, body: wrongKey, provider: .openAI), .rejected)
    }

    func testWhereItIsNotOfferedItSaysSo() throws {
        let refused = try XCTUnwrap(GeminiCatalog.refusal(wrongPlace))
        let said = ErrorPresenter.present(classification: LLMErrorClassifier.present(refused, provider: "Gemini"), provider: .gemini)
        XCTAssertEqual(said.message, "Google doesn\u{2019}t offer Gemini where you are. Pick another provider in Settings.")
        XCTAssertEqual(said.action, .openSettings)
        XCTAssertFalse(APIKeyValidator.interpret(statusCode: 400, body: wrongPlace, provider: .gemini).isProblem, "the key itself may be fine")
    }

    func testAUsedUpFreeKeyIsNotCalledOutOfCredits() throws {
        let body = #"[{"error":{"code":429,"message":"You exceeded your current quota, please check your plan and billing details."}}]"#
        let said = [ErrorPresenter.present(classification: LLMErrorClassifier.present(LLMClientError.httpError(429, body), provider: "Gemini"), provider: .gemini),
                    try XCTUnwrap(ErrorPresenter.present(rawReply: "API error: API HTTP 429: \(body)", provider: .gemini))]
        for one in said {
            XCTAssertTrue(one.message.hasPrefix("Your Gemini key has reached its limit for now."), one.message)
            XCTAssertEqual(one.action, .openURL("https://aistudio.google.com/billing"))
        }
    }

    func testTheKeyIsCheckedAtGoogle() throws {
        let request = try XCTUnwrap(APIKeyValidator.makeRequest(provider: .gemini, key: " test "))
        XCTAssertEqual(request.url?.absoluteString, "https://generativelanguage.googleapis.com/v1beta/openai/models")
        XCTAssertEqual(request.value(forHTTPHeaderField: "Authorization"), "Bearer test")
        XCTAssertNil(request.url?.query, "a key never stands in an address")
        XCTAssertNil(APIKeyValidator.makeRequest(provider: .gemini, key: "  "))
    }

    func testOnlyItsOwnKeyCounts() {
        func needs(own: Bool, others: Bool) -> Bool {
            JarvisAppDelegate.needsSetup(
                providerChoice: .gemini, hasAnthropicKey: others, hasOpenAIKey: others, hasCustomKey: others, hasOpenRouterKey: others,
                hasDeepSeekKey: others, hasGeminiKey: own, customBaseURL: "", customModelID: "", hasAccessibility: true, hasScreenRecording: true
            )
        }
        XCTAssertFalse(needs(own: true, others: false))
        XCTAssertTrue(needs(own: false, others: true))
        XCTAssertEqual(KeychainStore.Account.gemini.rawValue, "gemini_api_key")
        XCTAssertEqual(LLMProviderChoice(rawValue: "gemini"), .gemini)
        XCTAssertEqual(OtherModel.inUse(.init(provider: .gemini, hasGeminiKey: true)), OtherModel(kind: .ownKey, needsSignIn: true))
        XCTAssertNil(OtherModel.inUse(.init(provider: .gemini)))
    }

    func testTheMenuOffersBothModels() {
        var input = MenuBarPanelInputs()
        input.providerChoice = .gemini
        XCTAssertEqual(MenuBarPanelContent.model(input).status, .missingKey)
        input.hasGeminiKey = true
        input.geminiModelID = GeminiCatalog.heliumModel
        let model = MenuBarPanelContent.model(input)
        XCTAssertEqual(model.status, .ready)
        XCTAssertEqual(model.title, "Gemini Helium \u{00B7} Google")
        XCTAssertEqual(model.choices.map(\.name), ["Gemini 3.5 Flash-Lite", "Gemini Helium"])
        XCTAssertEqual(model.choices.first(where: \.isCurrent)?.id, GeminiCatalog.heliumModel)
    }

    func testSettingsSaysWhoReadsIt() {
        for words in ["straight to Google", "free key", "improve its products", "people may read them", "billing turned on"] {
            XCTAssertTrue(GeminiCatalog.note.contains(words), words)
        }
        func visible(_ provider: LLMProviderChoice) -> [SettingsSearchEntry] { SettingsIndex.visibleEntries(provider: provider, openRouterModelID: "") }
        XCTAssertTrue(visible(.gemini).contains(SettingsIndex.geminiModel))
        XCTAssertTrue(visible(.gemini).contains(SettingsIndex.apiKey))
        XCTAssertFalse(visible(.openRouter).contains(SettingsIndex.geminiModel))
    }

    /// Google counts places on a picture from 0 to 1,000.
    func testItPointsTheWayGoogleCounts() {
        for model in GeminiCatalog.models { XCTAssertEqual(ModelCoordinateSpace.auto.resolved(modelID: model, baseURL: GeminiCatalog.baseURL), .normalized1000) }
    }

    func testBothKindsOfKeysAreHidden() {
        for start in ["AIza", "AQ."] {
            let key = start + String(repeating: "aB3_", count: 9)
            XCTAssertFalse(PrivacyRedactor.redactText("the key is \(key) here").contains(key), start)
        }
        XCTAssertEqual(PrivacyRedactor.redactText("See the FAQ. It answers that."), "See the FAQ. It answers that.")
    }
}
