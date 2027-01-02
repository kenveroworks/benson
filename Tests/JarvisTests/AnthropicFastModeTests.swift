import XCTest
@testable import JarvisCore

final class AnthropicFastModeTests: XCTestCase {
    func testOnlyASavedModelOnOfferIsRestored() {
        XCTAssertEqual(AnthropicCatalog.startingModel(saved: nil), "claude-haiku-5-5")
        XCTAssertEqual(AnthropicCatalog.startingModel(saved: "claude-opus-4-8"), "claude-haiku-5-5")
        XCTAssertEqual(AnthropicCatalog.startingModel(saved: "claude-opus-5-5"), "claude-opus-5-5")
        XCTAssertEqual(AnthropicCatalog.displayName("claude-opus-5-5"), "Claude Opus 5.5 Fast")
    }

    func testFastModeCostsTwiceAsMuch() {
        func usd(isFast: Bool) -> Double {
            JarvisPrompts.estimateCostUSD(modelID: "claude-opus-5-5", uncachedInput: 1_000_000, cachedRead: 1_000_000, cacheWrite: 1_000_000, output: 1_000_000, isFast: isFast)
        }
        XCTAssertEqual(usd(isFast: false), 29.2, accuracy: 0.001)
        XCTAssertEqual(usd(isFast: true), 58.4, accuracy: 0.001)
    }

    private func payload(_ modelID: String, baseURL: String? = nil) -> LLMRequestPayload {
        LLMRequestPayload(
            systemPrompt: "sys", messages: [ConversationMessage(role: .user, text: "open Safari")], tier: .fast,
            modelID: modelID, apiKey: "k", customBaseURL: baseURL
        )
    }

    func testOnlyOpusAtAnthropicItselfAsksForFastMode() {
        AnthropicClient.resetRuntimeFlagsForTesting()
        let client = AnthropicClient.shared
        XCTAssertEqual(client.buildRequestBody(payload("claude-opus-5-5"))["speed"] as? String, "fast")
        XCTAssertNil(client.buildRequestBody(payload("claude-haiku-5-5"))["speed"])
        XCTAssertNil(client.buildRequestBody(payload("claude-opus-5-5", baseURL: "https://example.com/v1"))["speed"])
        XCTAssertNil(client.buildRequestBody(payload("claude-opus-5-5"), options: .init(fastMode: false))["speed"])
    }

    func testARefusedFastModeIsDroppedAndOnlyA400IsRemembered() {
        AnthropicClient.resetRuntimeFlagsForTesting()
        defer { AnthropicClient.resetRuntimeFlagsForTesting() }
        let opus = payload("claude-opus-5-5"), options = AnthropicClient.RequestOptions()
        func drops(_ status: Int, _ body: String) -> Bool {
            AnthropicClient.shouldDropFastMode(status: status, body: body, payload: opus, options: options)
        }
        XCTAssertFalse(drops(400, "messages: too long"))
        XCTAssertFalse(drops(429, "billing_error"))
        XCTAssertTrue(drops(429, "rate_limit_error"))
        XCTAssertTrue(AnthropicClient.usesFastMode(opus, options: options))
        XCTAssertTrue(drops(400, "speed: not supported"))
        XCTAssertFalse(AnthropicClient.usesFastMode(opus, options: options))
    }
}
