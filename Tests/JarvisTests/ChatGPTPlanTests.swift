import Foundation
import os
import XCTest
@testable import JarvisCore

/// Running on a ChatGPT plan: the models and efforts, the shape of a request, and what a refusal means.
final class ChatGPTPlanTests: XCTestCase {
    private let lunaEfforts = ["none", "low", "medium", "high"]
    private let solEfforts = ["low", "medium", "high", "xhigh", "max"]

    // MARK: - Models

    func testCatalogKeepsWhatBensonCanUse() {
        let models = ChatGPTPlanCatalog.parse(Data(#"""
        {"models":[
          {"slug":"gpt-6.2-sol","display_name":"GPT-6.2 Sol","visibility":"list","supported_in_api":true,"input_modalities":["text","image"],
           "supported_reasoning_levels":[{"effort":"low"},{"effort":"xhigh"}],"service_tiers":[{"id":"priority","name":"Fast"}]},
          {"slug":"gpt-6-luna","display_name":"","visibility":"list"},
          {"slug":"hidden","display_name":"Hidden","visibility":"hide"},
          {"slug":"text-only","display_name":"Text","visibility":"list","input_modalities":["text"]},
          {"slug":"app-only","display_name":"App","visibility":"list","supported_in_api":false},
          {"display_name":"Nameless","visibility":"list"}
        ]}
        """#.utf8))
        XCTAssertEqual(models, [
            ChatGPTPlanModel(id: "gpt-6.2-sol", name: "GPT-6.2 Sol", efforts: ["low", "xhigh"], offersFastMode: true),
            ChatGPTPlanModel(id: "gpt-6-luna", name: "GPT-6 Luna")
        ])
        XCTAssertTrue(ChatGPTPlanCatalog.parse(Data("nonsense".utf8)).isEmpty)
    }

    func testSelectionFallsBackToAModelTheAccountHas() {
        let models = ["gpt-6.2-sol", "gpt-6-luna"].map { ChatGPTPlanModel(id: $0, name: $0) }
        XCTAssertEqual(ChatGPTPlanCatalog.selection("gpt-6.2-sol", in: models), "gpt-6.2-sol")
        XCTAssertEqual(ChatGPTPlanCatalog.selection("gone", in: models), "gpt-6-luna")
        XCTAssertEqual(ChatGPTPlanCatalog.selection("gone", in: [models[0]]), "gpt-6.2-sol")
        XCTAssertEqual(ChatGPTPlanCatalog.selection("kept", in: []), "kept", "Nothing is known yet, so nothing is changed")
        XCTAssertEqual(ChatGPTPlanCatalog.selection("", in: []), ChatGPTPlanCatalog.preferredModelID)
    }

    func testTheLastListIsKept() throws {
        let name = "benson-models-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: name))
        defer { defaults.removePersistentDomain(forName: name) }
        let models = [ChatGPTPlanModel(id: "m", name: "M", efforts: ["low"], offersFastMode: true)]
        ChatGPTPlanCatalog.save(models, in: defaults)
        XCTAssertEqual(ChatGPTPlanCatalog.saved(in: defaults), models)
        ChatGPTPlanCatalog.save([], in: defaults)
        XCTAssertTrue(ChatGPTPlanCatalog.saved(in: defaults).isEmpty)
    }

    // MARK: - Effort

    func testBensonsLevelsMapToWhatTheModelTakes() {
        func values(_ offered: [String]) -> [String] {
            ReasoningEffortLevel.allCases.map { ChatGPTEffort.value(for: $0, offered: offered, modelID: "gpt-6-luna") }
        }
        XCTAssertEqual(values(lunaEfforts), ["none", "low", "medium", "high", "high"])
        XCTAssertEqual(values(solEfforts), ["low", "low", "medium", "high", "max"])
        XCTAssertEqual(values(["medium"]), ["medium", "medium", "medium", "medium", "medium"])
        XCTAssertEqual(values(["low", "high"]), ["low", "low", "low", "high", "high"], "Rather lower than higher")
        XCTAssertEqual(values([]), ["none", "low", "medium", "high", "high"], "As with an OpenAI key")
        XCTAssertEqual(values(["low", "surprise"]).last, "low", "A name Benson does not know is only used when picked")
    }

    func testAnExactEffortMovesWithTheTurn() {
        func effort(_ exact: String?, level: ReasoningEffortLevel, asked: ReasoningEffortLevel) -> String {
            ChatGPTPlanOptions(offeredEfforts: solEfforts, exactEffort: exact, level: level).effort(for: asked, modelID: "gpt-6.2-sol")
        }
        XCTAssertEqual(effort("xhigh", level: .high, asked: .high), "xhigh")
        XCTAssertEqual(effort(nil, level: .high, asked: .high), "high")
        XCTAssertEqual(effort("low", level: .lowest, asked: .medium), "medium", "raised after trouble")
        XCTAssertEqual(effort("xhigh", level: .high, asked: .lowest), "low", "a plain answer needs no long thought")
        XCTAssertEqual(effort("gone", level: .medium, asked: .medium), "medium", "not one of this model's")
    }

    func testEffortNames() {
        XCTAssertEqual((solEfforts + ["none"]).map(ChatGPTEffort.title), ["Low", "Medium", "High", "Extra High", "Max", "None"])
        XCTAssertEqual(["none", "low", "medium", "high", "xhigh", "max"].map(ChatGPTEffort.level), [.fast, .fast, .balanced, .thorough, .thorough, .thorough])
    }

    @MainActor
    func testPickingAnEffortKeepsTheMenuBarInStep() {
        let state = AppState.shared
        let (level, models, model, fast) = (state.reasoningEffort, state.chatGPTModels, state.chatGPTModelID, state.chatGPTFastMode)
        defer {
            state.takeChatGPTModels(models)
            state.chatGPTModelID = model
            state.chatGPTFastMode = fast
            state.reasoningEffort = level == .medium ? .high : .medium
            state.reasoningEffort = level
        }
        state.takeChatGPTModels([
            ChatGPTPlanModel(id: "sol", name: "Sol", efforts: solEfforts, offersFastMode: true),
            ChatGPTPlanModel(id: "luna", name: "Luna", efforts: lunaEfforts)
        ])
        state.chatGPTModelID = "sol"
        state.chooseChatGPTEffort("xhigh")
        XCTAssertEqual(state.chatGPTEffortInUse, "xhigh")
        XCTAssertEqual(state.reasoningEffort, .high)
        state.reasoningEffort = .medium
        XCTAssertEqual(state.chatGPTEffortInUse, "medium", "\u{201C}Balanced\u{201D} in the menu bar replaces it")
        state.chooseChatGPTEffort("max")
        state.chatGPTFastMode = true
        XCTAssertTrue(state.chatGPTPlanOptions.fastMode)
        state.chatGPTModelID = "luna"
        XCTAssertNil(state.chatGPTEffort, "Luna has no max")
        XCTAssertEqual(state.chatGPTEffortInUse, "high")
        XCTAssertFalse(state.chatGPTPlanOptions.fastMode, "Luna has no fast mode")
    }

    // MARK: - Request

    private func payload(_ messages: [ConversationMessage]? = nil) -> LLMRequestPayload {
        LLMRequestPayload(
            systemPrompt: "SYSTEM", messages: messages ?? [ConversationMessage(role: .user, text: "open mail")],
            tier: .vision, modelID: "gpt-6-luna", apiKey: "", reasoningEffort: .medium
        )
    }

    func testRequestHasTheShapeThePlanTakes() throws {
        let options = ChatGPTPlanOptions(offeredEfforts: lunaEfforts, level: .medium, fastMode: true)
        let data = try ChatGPTPlanRequest.body(payload(), options: options).data
        let body = try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
        XCTAssertEqual(body["store"] as? Bool, false)
        XCTAssertEqual(body["stream"] as? Bool, true)
        XCTAssertEqual(body["instructions"] as? String, "SYSTEM")
        XCTAssertEqual((body["reasoning"] as? [String: String])?["effort"], "medium")
        XCTAssertEqual(body["service_tier"] as? String, "priority")
        // Refused by this route ("Preview limitations").
        for field in ["max_output_tokens", "temperature", "top_p", "truncation", "metadata", "user", "previous_response_id", "background"] {
            XCTAssertNil(body[field], field)
        }
        let tools = try XCTUnwrap(body["tools"] as? [[String: Any]])
        XCTAssertEqual(tools.count, 1)
        XCTAssertEqual(tools[0]["type"] as? String, "namespace")
        let functions = try XCTUnwrap(tools[0]["tools"] as? [[String: Any]])
        XCTAssertEqual(functions.map { $0["name"] as? String }, ["execute_batch"])
        let schema = try XCTUnwrap(functions[0]["parameters"] as? [String: Any])
        XCTAssertNotNil((schema["properties"] as? [String: Any])?["actions"], "The schema itself, not its placeholder")
        XCTAssertEqual(body["tool_choice"] as? String, "required")

        let plain = try ChatGPTPlanRequest.body(payload(), options: ChatGPTPlanOptions(offeredEfforts: lunaEfforts)).data
        XCTAssertNil(try XCTUnwrap(JSONSerialization.jsonObject(with: plain) as? [String: Any])["service_tier"])
    }

    func testOldPicturesGoWhenTheRequestIsTooLarge() throws {
        func shot(_ letter: String, closeUp: String? = nil) -> ConversationMessage {
            ConversationMessage(role: .user, text: "look \(letter)", imageBase64: String(repeating: letter, count: 300_000), closeUpBase64: closeUp)
        }
        let few = try ChatGPTPlanRequest.body(payload([shot("a"), shot("b")]), options: .init())
        XCTAssertEqual(few.messages.map(\.hasImage), [true, true])

        let many = try ChatGPTPlanRequest.body(payload(["a", "b", "c", "d", "e"].map { shot($0) }), options: .init())
        XCTAssertLessThanOrEqual(many.data.count, ChatGPTPlanRequest.maxBodyBytes)
        XCTAssertEqual(many.messages.map(\.hasImage), [false, false, true, true, true], "The oldest go, and no more than needed")
        XCTAssertEqual(many.messages.map(\.text), ["look a", "look b", "look c", "look d", "look e"], "What was said stays")

        let large = ConversationMessage(
            role: .user, text: "now", imageBase64: String(repeating: "n", count: 800_000), closeUpBase64: String(repeating: "u", count: 400_000)
        )
        let newest = try ChatGPTPlanRequest.body(payload([shot("a"), large]), options: .init())
        XCTAssertEqual(newest.messages.map(\.hasImage), [false, true], "The screen as it is now always goes along")
        XCTAssertNil(newest.messages[1].closeUpBase64)
        XCTAssertLessThanOrEqual(newest.data.count, ChatGPTPlanRequest.maxBodyBytes)
    }

    // MARK: - Client

    private func client(
        desk: ChatGPTSessionTests.Desk,
        replies: @escaping @Sendable (_ token: String) throws -> LLMResponseResult
    ) -> (ChatGPTPlanClient, OSAllocatedUnfairLock<[String]>) {
        let tokens = OSAllocatedUnfairLock<[String]>(initialState: [])
        let client = ChatGPTPlanClient(options: .init(), session: desk.session()) { request, _, _, _ in
            tokens.withLock { $0.append(request.token) }
            return try replies(request.token)
        }
        return (client, tokens)
    }

    func testOnlyTheLongestEffortsGetMinutesToThink() async throws {
        let answer = answer()
        for (effort, isLong) in [("high", false), ("xhigh", true), ("max", true)] {
            let options = ChatGPTPlanOptions(offeredEfforts: solEfforts, exactEffort: effort, level: .medium)
            let desk = ChatGPTSessionTests.Desk(secondsLeft: 3_000)
            let client = ChatGPTPlanClient(options: options, session: desk.session()) { request, _, _, _ in
                XCTAssertEqual(request.thinksLong, isLong, effort)
                return answer
            }
            _ = try await client.executePlan(payload())
        }
    }

    private func answer(_ say: String = "done") -> LLMResponseResult {
        LLMResponseResult(
            plan: ModelPlanResponse(say: say), latencyMs: 1, modelUsed: "gpt-6-luna",
            usage: LLMTokenUsage(inputTokens: 10, cachedReadTokens: 5, outputTokens: 2, estimatedUSD: 0.02)
        )
    }

    func testAnAnswerCostsNothing() async throws {
        let answer = answer()
        let (client, tokens) = client(desk: .init(secondsLeft: 3_000)) { _ in answer }
        let result = try await client.executePlan(payload())
        XCTAssertEqual(result.plan.say, "done")
        XCTAssertEqual(result.usage?.estimatedUSD, 0, "The plan has paid for it")
        XCTAssertEqual(result.usage?.inputTokens, 10)
        XCTAssertEqual(tokens.withLock { $0 }, ["a1"])
    }

    func testARejectedTokenIsReplacedOnceAndTheRequestRepeated() async throws {
        let answer = answer()
        let (client, tokens) = client(desk: .init(secondsLeft: 3_000)) { token in
            guard token == "a2" else { throw LLMClientError.httpError(401, "") }
            return answer
        }
        _ = try await client.executePlan(payload())
        XCTAssertEqual(tokens.withLock { $0 }, ["a1", "a2"])

        let (refused, tries) = self.client(desk: .init(secondsLeft: 3_000)) { _ in throw LLMClientError.httpError(401, "") }
        do {
            _ = try await refused.executePlan(payload())
            XCTFail("Expected a refusal")
        } catch {
            XCTAssertEqual(error as? ChatGPTPlanError, .signInNeeded)
        }
        XCTAssertEqual(tries.withLock { $0.count }, 2, "Never in a loop")
    }

    /// The promise of this provider: a used-up plan stops, and never turns into spending on a key.
    func testAUsedUpPlanIsNotTriedAgainAndGoesNowhereElse() async {
        let (client, tokens) = client(desk: .init(secondsLeft: 3_000)) { _ in
            throw LLMClientError.httpError(429, #"{"error":{"code":"subscription_sharing_usage_limit_exceeded"}}"#)
        }
        let resilient = ResilientLLMClient(primary: client, primaryLabel: "ChatGPT", sleeper: { _ in XCTFail("Nothing to wait for") })
        do {
            _ = try await resilient.executePlan(payload())
            XCTFail("Expected the limit")
        } catch {
            XCTAssertEqual(error as? ChatGPTPlanError, .limitReached)
        }
        XCTAssertEqual(tokens.withLock { $0.count }, 1)
    }

    // MARK: - Refusals

    func testWhatARefusalMeans() {
        func plan(_ error: LLMClientError) -> ChatGPTPlanError? { ChatGPTPlanError.explained(error) as? ChatGPTPlanError }
        func body(_ code: String) -> String { #"{"error":{"code":"\#(code)","message":"No."}}"# }
        XCTAssertEqual(plan(.httpError(429, body("subscription_sharing_usage_limit_exceeded"))), .limitReached)
        XCTAssertEqual(plan(.httpError(429, body("subscription_sharing_workplace_individual_usage_limit_exceeded"))), .limitReached)
        XCTAssertEqual(plan(.serverStreamError(type: "subscription_sharing_usage_limit_exceeded", message: "No.")), .limitReached, "after the answer has begun")
        XCTAssertEqual(plan(.httpError(403, body("subscription_sharing_user_not_eligible"))), .notAllowed)
        XCTAssertEqual(plan(.httpError(403, #"{"detail":"chatpass_v2_scope_not_authorized for this client"}"#)), .notAllowed)
        XCTAssertEqual(plan(.httpError(403, #"{"detail":"Region"}"#)), .notAllowed)
        XCTAssertEqual(plan(.httpError(401, "")), .signInNeeded)
        XCTAssertNil(plan(.httpError(429, "Too many requests")), "An ordinary rate limit passes")
        XCTAssertNil(plan(.httpError(500, "")))
        XCTAssertNil(plan(.httpError(400, body("subscription_sharing_unsupported_capability"))))
    }

    func testOnlyAPassingProblemIsTriedAgain() {
        func isRetried(_ error: LLMClientError) -> Bool { LLMRetryPolicy.isTransient(ChatGPTPlanError.explained(error)) }
        XCTAssertTrue(isRetried(.httpError(503, #"{"error":{"code":"subscription_sharing_usage_unavailable"}}"#)))
        XCTAssertTrue(isRetried(.serverStreamError(type: "subscription_sharing_user_unavailable", message: "")))
        XCTAssertTrue(isRetried(.httpError(503, #"{"detail":"Direct routing is unavailable"}"#)))
        XCTAssertFalse(isRetried(.httpError(429, "subscription_sharing_usage_limit_exceeded")))
        XCTAssertFalse(isRetried(.httpError(400, "subscription_sharing_unsupported_capability")))
        XCTAssertFalse(isRetried(.httpError(403, "")))
    }

    /// The code has to get through the shared stream reader, which gives other codes a common name.
    func testPlanCodesSurviveTheStreamAndTheScrubbing() throws {
        let event = Data(#"{"type":"response.failed","response":{"error":{"code":"subscription_sharing_usage_limit_exceeded","message":"Limit"}}}"#.utf8)
        var reader = ResponsesStreamAccumulator()
        XCTAssertThrowsError(try reader.handleEvent(event, modelID: "m", secretKey: "a1", fastMode: false, onActionReady: { _ in }, onSayDelta: { _ in })) {
            XCTAssertEqual(ChatGPTPlanError.explained($0) as? ChatGPTPlanError, .limitReached)
        }
        let scrubbed = LLMNetworking.scrubErrorBody(#"{"error":{"code":"subscription_sharing_usage_limit_exceeded"}}"#, secretKey: "a1")
        XCTAssertEqual(ChatGPTPlanError.explained(LLMClientError.httpError(429, scrubbed)) as? ChatGPTPlanError, .limitReached)
    }

    func testMessagesOfferTheRightNextStep() {
        func friendly(_ error: ChatGPTPlanError) -> FriendlyError {
            ErrorPresenter.present(classification: LLMErrorClassifier.present(error, provider: "ChatGPT"), provider: .chatGPT)
        }
        XCTAssertEqual(friendly(.limitReached).action, .openURL("https://chatgpt.com/settings/usage"))
        XCTAssertEqual(friendly(.limitReached).actionLabel, "Manage Usage")
        XCTAssertEqual(friendly(.signInNeeded).action, .openSettings)
        XCTAssertEqual(friendly(.signInNeeded).actionLabel, "Sign In")
        XCTAssertEqual(friendly(.notAllowed).action, .openSettings)
        for error in [ChatGPTPlanError.limitReached, .signInNeeded, .notAllowed] {
            let message = friendly(error).message
            XCTAssertFalse(message.lowercased().contains("key"), message)
            XCTAssertFalse(message.contains("\u{2014}"), message)
            XCTAssertFalse(MenuBarPanelContent.isKeyProblem(message), message)
        }
        let raw = ErrorPresenter.present(rawReply: "API error: API HTTP 429: subscription_sharing_usage_limit_exceeded", provider: .chatGPT)
        XCTAssertEqual(raw?.actionLabel, "Manage Usage")
    }
}
