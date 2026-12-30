import XCTest
@testable import JarvisCore

/// DeepSeek with a key of its own. The same as `DeepSeekTests.cs`.
final class DeepSeekTests: XCTestCase {
    private let own = CustomOpenAIClient.resolvedEndpointURL(from: DeepSeekCatalog.baseURL)
    private let other = CustomOpenAIClient.resolvedEndpointURL(from: "https://api.example.com/v1")

    private func payload(_ model: String = DeepSeekCatalog.defaultModel) -> LLMRequestPayload {
        LLMRequestPayload(
            systemPrompt: "sys",
            messages: [
                ConversationMessage(role: .user, text: "what is this?", imageBase64: "AAAA", imageWidth: 4, imageHeight: 4),
                ConversationMessage(role: .user, text: "and now?")
            ],
            tier: .fast, modelID: model, apiKey: "sk-test", customBaseURL: DeepSeekCatalog.baseURL, reasoningEffort: .medium
        )
    }

    private func text(_ body: [String: Any]) throws -> String {
        String(decoding: try JSONSerialization.data(withJSONObject: body, options: [.sortedKeys]), as: UTF8.self)
    }

    func testOnlyDeepSeekItselfIsDeepSeek() {
        XCTAssertEqual(own?.absoluteString, "https://api.deepseek.com/chat/completions")
        for address in ["https://api.deepseek.com/chat/completions", "https://API.DEEPSEEK.COM/models"] {
            XCTAssertTrue(DeepSeekCatalog.isDeepSeek(URL(string: address)), address)
        }
        for address in ["http://api.deepseek.com/models", "https://api.deepseek.com.evil.example/models", "https://openrouter.ai/api/v1/chat/completions"] {
            XCTAssertFalse(DeepSeekCatalog.isDeepSeek(URL(string: address)), address)
        }
        XCTAssertFalse(DeepSeekCatalog.isDeepSeek(nil))
    }

    func testItAnswersWithoutThinkingAndNobodyElseIsToldSo() throws {
        let body = CustomOpenAIClient.shared.buildRequestBody(payload(), endpointURL: own)
        XCTAssertEqual((body["thinking"] as? [String: String])?["type"], "disabled")
        XCTAssertNil(body["reasoning_effort"])
        let elsewhere = CustomOpenAIClient.shared.buildRequestBody(payload(), endpointURL: other)
        XCTAssertNil(elsewhere["thinking"])
        XCTAssertNotNil(elsewhere["reasoning_effort"])
    }

    func testAnEarlierPictureOnlyGoesToAModelThatSees() throws {
        XCTAssertTrue(try text(CustomOpenAIClient.shared.buildRequestBody(payload(), endpointURL: own)).contains("image_url"))
        let pro = try text(CustomOpenAIClient.shared.buildRequestBody(payload(DeepSeekCatalog.proModel), endpointURL: own))
        XCTAssertFalse(pro.contains("image_url"))
        XCTAssertTrue(pro.contains("what is this?"))
        // Another host may serve another model by that name.
        XCTAssertTrue(try text(CustomOpenAIClient.shared.buildRequestBody(payload(DeepSeekCatalog.proModel), endpointURL: other)).contains("image_url"))
        XCTAssertEqual(DeepSeekCatalog.visionModel(for: DeepSeekCatalog.proModel), DeepSeekCatalog.defaultModel)
        XCTAssertEqual(DeepSeekCatalog.visionModel(for: " deepseek-flash "), "deepseek-flash")
    }

    func testAQuestionOnTheSideDoesNotThinkEither() throws {
        func body(_ base: String) throws -> [String: Any] {
            let side = SideRequest(route: .init(api: .chat, modelID: DeepSeekCatalog.defaultModel, key: "k", baseURL: base), instructions: "Answer.", turns: [.init(isUser: true, text: "Is it done?")])
            return side.body(url: try XCTUnwrap(SideRequest.url(side.route)))
        }
        XCTAssertEqual((try body(DeepSeekCatalog.baseURL)["thinking"] as? [String: String])?["type"], "disabled")
        XCTAssertNil(try body("https://api.example.com/v1")["thinking"])
    }

    func testTheNoteSaysWhereTheDataGoes() {
        for model in DeepSeekCatalog.models {
            for words in ["straight to DeepSeek", "China", "train its models", "OpenRouter", "only at American companies", "zero data retention"] {
                XCTAssertTrue(DeepSeekCatalog.modelNote(model).contains(words), "\(model): \(words)")
            }
        }
        XCTAssertTrue(DeepSeekCatalog.modelNote(DeepSeekCatalog.proModel).hasPrefix("DeepSeek V4 Pro can\u{2019}t see pictures, so DeepSeek V4.1 Flash reads your screen."))
    }

    func testItCostsWhatDeepSeekTakesForIt() {
        let noon = Date(timeIntervalSince1970: 1_798_459_200) // Monday, 28 December 2026, 12:00 UTC
        XCTAssertEqual(DeepSeekCatalog.price("deepseek-flash", at: noon), .init(input: 0.15, cached: 0.003, output: 0.60))
        XCTAssertEqual(DeepSeekCatalog.price("deepseek-flash", at: noon.addingTimeInterval(-10 * 3_600)), .init(input: 0.30, cached: 0.006, output: 1.20))
        XCTAssertEqual(DeepSeekCatalog.price("deepseek-flash", at: noon.addingTimeInterval(-34 * 3_600)), .init(input: 0.15, cached: 0.003, output: 0.60), "Sunday")
        XCTAssertEqual(DeepSeekCatalog.price("deepseek-v4-pro", at: noon), .init(input: 0.66, cached: 0.022, output: 1.98))
        XCTAssertNil(DeepSeekCatalog.price(OpenRouterCatalog.deepSeekFlashDecModel, at: noon), "OpenRouter has prices of its own")
    }

    func testTheKeyIsCheckedWithoutSendingAnythingElse() throws {
        let request = try XCTUnwrap(APIKeyValidator.makeRequest(provider: .deepSeek, key: " sk-test "))
        XCTAssertEqual(request.url?.absoluteString, "https://api.deepseek.com/models")
        XCTAssertEqual(request.httpMethod, "GET")
        XCTAssertEqual(request.value(forHTTPHeaderField: "Authorization"), "Bearer sk-test")
        XCTAssertNil(request.httpBody)
        XCTAssertNil(APIKeyValidator.makeRequest(provider: .deepSeek, key: "  "))
        XCTAssertEqual(APIKeyValidator.interpret(statusCode: 402, body: "{}", provider: .deepSeek), .noCredits)
    }

    func testItNeedsItsOwnKeyAndNoOtherKeyStandsIn() {
        func needsSetup(own: Bool, others: Bool) -> Bool {
            JarvisAppDelegate.needsSetup(
                providerChoice: .deepSeek, hasAnthropicKey: others, hasOpenAIKey: others, hasCustomKey: others, hasOpenRouterKey: others,
                hasDeepSeekKey: own, customBaseURL: "", customModelID: "", hasAccessibility: true, hasScreenRecording: true
            )
        }
        XCTAssertTrue(needsSetup(own: false, others: true))
        XCTAssertFalse(needsSetup(own: true, others: false))
        XCTAssertEqual(KeychainStore.Account.deepSeek.rawValue, "deepseek_api_key")
        XCTAssertEqual(LLMProviderChoice(rawValue: "deepseek"), .deepSeek)
    }

    @MainActor
    func testTheMenuOffersBothModelsAndSaysWhoseTheyAre() {
        var input = MenuBarPanelInputs()
        input.providerChoice = .deepSeek
        input.deepSeekModelID = DeepSeekCatalog.proModel
        let missing = MenuBarPanelContent.model(input)
        XCTAssertEqual(missing.status, .missingKey, "The Anthropic key does not stand in")
        XCTAssertEqual(missing.title, "DeepSeek V4 Pro \u{00B7} DeepSeek")
        input.hasDeepSeekKey = true
        let ready = MenuBarPanelContent.model(input)
        XCTAssertEqual(ready.status, .ready)
        XCTAssertEqual(ready.choices.map(\.name), ["DeepSeek V4.1 Flash", "DeepSeek V4 Pro"])
        XCTAssertEqual(ready.choices.first(where: \.isCurrent)?.id, DeepSeekCatalog.proModel)
    }

    func testItsRowsInSettingsShowOnlyForIt() {
        func visible(_ provider: LLMProviderChoice) -> [SettingsSearchEntry] {
            SettingsIndex.visibleEntries(provider: provider, openRouterModelID: OpenRouterCatalog.defaultModel)
        }
        XCTAssertTrue(visible(.deepSeek).contains(SettingsIndex.deepSeekModel))
        XCTAssertTrue(visible(.deepSeek).contains(SettingsIndex.apiKey))
        XCTAssertFalse(visible(.openRouter).contains(SettingsIndex.deepSeekModel))
        XCTAssertTrue(SettingsSearch.results(for: "deepseek", in: visible(.anthropic)).contains(SettingsIndex.provider), "How to find it at first")
    }
}
