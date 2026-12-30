import CoreGraphics
import Foundation
import Network
import XCTest
@testable import JarvisCore

/// Latency instrumentation, OpenRouter caching, sending less, tool-call repair and per-model prompt fit.
final class LatencyAndToolCallTests: XCTestCase {

    // MARK: - Helpers

    private func payload(
        model: String,
        messages: [ConversationMessage],
        baseURL: String? = nil
    ) -> LLMRequestPayload {
        LLMRequestPayload(
            systemPrompt: JarvisPrompts.systemPrompt,
            messages: messages,
            tier: .vision,
            modelID: model,
            apiKey: "test-key",
            customBaseURL: baseURL,
            reasoningEffort: .lowest
        )
    }

    private func node(_ id: Int, _ role: String, _ title: String, x: Int = 10, y: Int = 10, focused: Bool = false) -> AXNodeSnapshot {
        AXNodeSnapshot(id: id, role: role, title: title, value: nil, x: x, y: y, w: 40, h: 20, isFocused: focused)
    }

    private func desktop(_ elements: [AXNodeSnapshot]) -> DesktopContextSnapshot {
        DesktopContextSnapshot(
            appName: "Google Chrome",
            bundleID: "com.google.Chrome",
            pid: 7,
            windowTitle: "Example",
            windowFrame: CGRect(x: 0, y: 0, width: 1440, height: 900),
            screenSize: CGSize(width: 1440, height: 900),
            elements: elements,
            secureFieldRects: [],
            elapsedMs: 1
        )
    }

    private func bodyText(_ body: [String: Any]) throws -> String {
        String(decoding: try LLMNetworking.serializeRequestBody(body), as: UTF8.self)
    }

    // MARK: - OpenRouter caching on the Chat Completions route

    func testOpenRouterBreakpointsFollowEachFamilysDocumentedMechanism() {
        let router = URL(string: "https://openrouter.ai/api/v1/chat/completions")
        XCTAssertEqual(ProviderCachePolicy.chatBreakpoints(endpointURL: router, modelID: "anthropic/claude-haiku-5.5"), .systemAndLastUser)
        XCTAssertEqual(ProviderCachePolicy.chatBreakpoints(endpointURL: router, modelID: "qwen/qwen3-vl-235b"), .systemAndLastUser)
        XCTAssertEqual(ProviderCachePolicy.chatBreakpoints(endpointURL: router, modelID: "google/gemini-2.5-flash"), .systemOnly)
        // Automatic caching: nothing to add.
        XCTAssertEqual(ProviderCachePolicy.chatBreakpoints(endpointURL: router, modelID: "openai/gpt-5.6"), .none)
        XCTAssertEqual(ProviderCachePolicy.chatBreakpoints(endpointURL: router, modelID: "xiaomi/mimo-v2.6-flash"), .none)
        // Other servers never get the fields.
        for host in ["http://localhost:11434/v1/chat/completions", "http://127.0.0.1:1234/v1/chat/completions",
                     "https://api.groq.com/openai/v1/chat/completions"] {
            XCTAssertEqual(ProviderCachePolicy.chatBreakpoints(endpointURL: URL(string: host), modelID: "anthropic/claude-haiku-5.5"), .none, host)
        }
    }

    func testOpenRouterClaudeChatRequestCachesSystemAndLastUserMessage() throws {
        let endpoint = try XCTUnwrap(URL(string: "https://openrouter.ai/api/v1/chat/completions"))
        let msgs = [
            ConversationMessage(role: .user, text: "USER COMMAND: open notes"),
            ConversationMessage(role: .assistant, text: "Ran: open_app Notes"),
            ConversationMessage(role: .user, text: "OBSERVATION AFTER TURN 1:", imageBase64: "AAAA", imageWidth: 10, imageHeight: 10)
        ]
        let body = CustomOpenAIClient.shared.buildRequestBody(
            payload(model: "anthropic/claude-haiku-5.5", messages: msgs),
            endpointURL: endpoint
        )
        let apiMessages = try XCTUnwrap(body["messages"] as? [[String: Any]])
        let system = try XCTUnwrap(apiMessages[0]["content"] as? [[String: Any]])
        XCTAssertEqual(system.count, 1)
        XCTAssertEqual(system[0]["text"] as? String, JarvisPrompts.systemPrompt)
        XCTAssertEqual((system[0]["cache_control"] as? [String: Any])?["ttl"] as? String, "1h")
        // Earlier messages are untouched; only the last user message carries the moving breakpoint.
        XCTAssertEqual(apiMessages[1]["content"] as? String, "USER COMMAND: open notes")
        let last = try XCTUnwrap(apiMessages[3]["content"] as? [[String: Any]])
        XCTAssertNotNil(last.first(where: { ($0["type"] as? String) == "text" })?["cache_control"])
        XCTAssertNil(last.first(where: { ($0["type"] as? String) == "image_url" })?["cache_control"])
    }

    func testGeminiOnOpenRouterGetsOneBreakpointOnTheSystemPrompt() throws {
        let endpoint = URL(string: "https://openrouter.ai/api/v1/chat/completions")
        let body = CustomOpenAIClient.shared.buildRequestBody(
            payload(model: "google/gemini-2.5-flash", messages: [ConversationMessage(role: .user, text: "hi")]),
            endpointURL: endpoint
        )
        let text = try bodyText(body)
        XCTAssertEqual(text.components(separatedBy: "cache_control").count - 1, 1)
        XCTAssertFalse(text.contains("\"ttl\""))
    }

    func testLocalServersGetThePlainBodyWithNoCacheFieldsOrSessionHeader() throws {
        let endpoint = try XCTUnwrap(URL(string: "http://localhost:11434/v1/chat/completions"))
        let p = payload(model: "anthropic/claude-haiku-5.5", messages: [ConversationMessage(role: .user, text: "hi")], baseURL: "http://localhost:11434/v1")
        let body = CustomOpenAIClient.shared.buildRequestBody(p, isLocal: true, endpointURL: endpoint)
        let apiMessages = try XCTUnwrap(body["messages"] as? [[String: Any]])
        XCTAssertEqual(apiMessages[0]["content"] as? String, JarvisPrompts.systemPrompt)
        XCTAssertFalse(try bodyText(body).contains("cache_control"))
        let req = try CustomOpenAIClient.shared.makeURLRequest(payload: p, endpointURL: endpoint, isLocal: true, streaming: true)
        XCTAssertNil(req.value(forHTTPHeaderField: ProviderCachePolicy.sessionHeaderName))
        XCTAssertFalse(String(decoding: req.httpBody ?? Data(), as: UTF8.self).contains("cache_control"))
    }

    func testOpenRouterRequestsCarryAStableSessionHeaderOnBothRoutes() throws {
        let chatEndpoint = try XCTUnwrap(URL(string: "https://openrouter.ai/api/v1/chat/completions"))
        let p = payload(model: "openai/gpt-5.6", messages: [ConversationMessage(role: .user, text: "hi")], baseURL: OpenRouterCatalog.baseURL)
        let a = try CustomOpenAIClient.shared.makeURLRequest(payload: p, endpointURL: chatEndpoint, streaming: true)
        let b = try CustomOpenAIClient.shared.makeURLRequest(payload: p, endpointURL: chatEndpoint, streaming: true)
        let header = try XCTUnwrap(a.value(forHTTPHeaderField: ProviderCachePolicy.sessionHeaderName))
        XCTAssertTrue(header.hasPrefix("benson-"))
        XCTAssertEqual(header, b.value(forHTTPHeaderField: ProviderCachePolicy.sessionHeaderName))
        XCTAssertEqual(a.httpBody, b.httpBody, "same payload must serialize byte-identically")

        let msgBody = AnthropicClient.shared.buildRequestBody(payload(model: "anthropic/claude-haiku-5.5", messages: [ConversationMessage(role: .user, text: "hi")], baseURL: OpenRouterCatalog.baseURL))
        let routerReq = try AnthropicClient.shared.makeRequest(body: msgBody, apiKey: "k", customBaseURL: OpenRouterCatalog.baseURL, streaming: true)
        XCTAssertEqual(routerReq.value(forHTTPHeaderField: ProviderCachePolicy.sessionHeaderName), header)
        let directReq = try AnthropicClient.shared.makeRequest(body: msgBody, apiKey: "k", customBaseURL: nil, streaming: true)
        XCTAssertNil(directReq.value(forHTTPHeaderField: ProviderCachePolicy.sessionHeaderName))
    }

    func testOpenCodeHearsWhichAppThisIsAndWhichRequestsBelongTogetherAndNobodyElseDoes() throws {
        let go = "https://opencode.ai/inference/go/openai/v1", session = ProviderCachePolicy.openCodeSessionHeaderName
        func task(_ base: String) throws -> URLRequest {
            let url = try XCTUnwrap(CustomOpenAIClient.resolvedEndpointURL(from: base))
            return try CustomOpenAIClient.shared.makeURLRequest(
                payload: payload(model: "deepseek-v4.1-flash", messages: [ConversationMessage(role: .user, text: "hi")], baseURL: base), endpointURL: url, streaming: true
            )
        }
        func aside(_ base: String) throws -> URLRequest {
            try SideRequest(route: .init(api: .chat, modelID: "deepseek-v4.1-flash", key: "k", baseURL: base), instructions: "sys", turns: [.init(isUser: true, text: "hi")]).request(token: "k")
        }
        let id = try XCTUnwrap(task(go).value(forHTTPHeaderField: session))
        XCTAssertTrue(id.hasPrefix("benson-"))
        for build in [task, aside] {
            let request = try build(go)
            XCTAssertEqual(request.url?.absoluteString, go + "/chat/completions")
            XCTAssertEqual(request.value(forHTTPHeaderField: session), id, "the same for as long as Benson runs")
            XCTAssertTrue(request.value(forHTTPHeaderField: "User-Agent")?.hasPrefix("Benson/") == true)
            for other in ["http://localhost:11434/v1", OpenRouterCatalog.baseURL, "https://opencode.ai.example.com/v1", "https://notopencode.ai/v1"] {
                let elsewhere = try build(other)
                XCTAssertNil(elsewhere.value(forHTTPHeaderField: session), other)
                XCTAssertNil(elsewhere.value(forHTTPHeaderField: "User-Agent"), other)
            }
        }
    }

    func testStaticPrefixStaysByteIdenticalAcrossTurns() throws {
        let endpoint = URL(string: "https://openrouter.ai/api/v1/chat/completions")
        let turn1 = [ConversationMessage(role: .user, text: "USER COMMAND: open notes")]
        let turn2 = turn1 + [
            ConversationMessage(role: .assistant, text: "Ran: open_app Notes"),
            ConversationMessage(role: .user, text: "OBSERVATION AFTER TURN 1:")
        ]
        func systemAndTools(_ msgs: [ConversationMessage]) throws -> String {
            var body = CustomOpenAIClient.shared.buildRequestBody(payload(model: "anthropic/claude-haiku-5.5", messages: msgs), endpointURL: endpoint)
            let apiMessages = try XCTUnwrap(body["messages"] as? [[String: Any]])
            body["messages"] = [apiMessages[0]]
            return try bodyText(body)
        }
        XCTAssertEqual(try systemAndTools(turn1), try systemAndTools(turn2))
    }

    func testLowestEffortSwitchesOpenRouterReasoningOffOnlyThere() throws {
        let router = URL(string: "https://openrouter.ai/api/v1/chat/completions")
        let local = URL(string: "http://localhost:11434/v1/chat/completions")
        var p = payload(model: "xiaomi/mimo-v2.6-flash", messages: [ConversationMessage(role: .user, text: "hi")])
        XCTAssertTrue(OpenRouterReasoning.disablesReasoning(payload: p, endpointURL: router, allowed: true))
        XCTAssertFalse(OpenRouterReasoning.disablesReasoning(payload: p, endpointURL: router, allowed: false), "dropped after a 400")
        XCTAssertFalse(OpenRouterReasoning.disablesReasoning(payload: p, endpointURL: local, allowed: true))
        let body = CustomOpenAIClient.shared.buildRequestBody(p, endpointURL: router, disableReasoning: true)
        XCTAssertEqual((body["reasoning"] as? [String: Any])?["effort"] as? String, "none")
        XCTAssertNil(body["reasoning_effort"])
        p = LLMRequestPayload(systemPrompt: "s", messages: p.messages, tier: .vision, modelID: p.modelID, apiKey: "k", reasoningEffort: .low)
        XCTAssertFalse(OpenRouterReasoning.disablesReasoning(payload: p, endpointURL: router, allowed: true), "a chosen effort is left to the model")
        XCTAssertNil(CustomOpenAIClient.shared.buildRequestBody(p, endpointURL: router)["reasoning"])
    }

    func testChatUsageReadsOpenRouterCacheWriteTokens() throws {
        let data = Data("""
        {"choices":[{"message":{"tool_calls":[{"function":{"name":"execute_batch","arguments":"{\\"ignore\\":false,\\"actions\\":[],\\"done\\":true,\\"need_screenshot\\":false,\\"escalate_deep\\":false}"}}]}}],
         "usage":{"prompt_tokens":3000,"completion_tokens":40,"prompt_tokens_details":{"cached_tokens":2500,"cache_write_tokens":300}}}
        """.utf8)
        let parsed = try CustomOpenAIClient.shared.parseChatCompletionsResponseDetailed(data, modelID: "qwen/qwen3", endpointURL: URL(string: "https://openrouter.ai/api/v1/chat/completions"))
        XCTAssertEqual(parsed.usage?.cachedReadTokens, 2500)
        XCTAssertEqual(parsed.usage?.cacheWriteTokens, 300)
        XCTAssertEqual(parsed.usage?.inputTokens, 500)
        XCTAssertEqual(parsed.outcome, .valid)
    }

    /// Static prompt plus tool schema, measured locally: roughly 4 characters per token for prose and about 3
    /// for JSON. Guards against the cached prefix silently growing. 16,152 bytes since the model is told that a browser's
    /// own pages have no address, which it had tried in 95% of such tasks. 17,042 since it can copy text, scroll until something
    /// shows, keep a screenshot and start a new session. 17,151 since it can say that a sentence is not finished yet.
    func testStaticPrefixSize() {
        let promptChars = JarvisPrompts.systemPrompt.utf8.count
        let schemaChars = JarvisPrompts.executeBatchSchemaOrderedJSON.utf8.count
        print("STATIC PREFIX: system prompt \(promptChars) bytes (~\(promptChars / 4) tokens), tool schema \(schemaChars) bytes (~\(schemaChars / 3) tokens)")
        // It went up by 300 for commands that repeat and for muting itself, by 400 for mini apps, by 600 for tasks in the
        // background, by 500 for keeping an eye on a window, and by 100 for waiting for the rest of a sentence
        // (`keep_listening`), by 350 for the voice of its replies and for deleting what it keeps, and by 300 for remembering something and for
        // sites with short names. The provider caches it, so this costs a request nothing it can feel. It went down by 1,650
        // when drawing became a step, and up by 350 for animations and for images, and up by 433 for the four setup kinds of
        // images: a local model brought a choice and a fetch (spec §5.9 of DESIGN-local-images), and up by 140 for the
        // download's live state — asking how a download is going must not become a watch or a shell (spec §5.11).
        XCTAssertLessThan(promptChars + schemaChars, 19_400)
    }

    // MARK: - Request trace and latency log

    func testTraceMeasuresEachStageAndTheBreakdownLineReadsCleanly() throws {
        final class Clock: @unchecked Sendable {
            var t = 100.0
        }
        let clock = Clock()
        let trace = LLMRequestTrace(
            provider: "OpenRouter",
            api: "messages",
            model: "anthropic/claude-haiku-5.5",
            streaming: true,
            perception: LLMPerceptionTiming(turn: 1, perceptionMs: 310, captureMs: 180, jpegEncodeMs: 22, axShown: 40, axTotal: 64),
            now: { clock.t }
        )
        clock.t = 100.004
        trace.markBuilt(bodyBytes: 217_000, messages: [
            ConversationMessage(role: .user, text: "x", imageBase64: String(repeating: "A", count: 192_000), imageWidth: 1024, imageHeight: 665)
        ])
        trace.markSent()
        clock.t = 100.650; trace.markHeaders(status: 200); trace.markFirstEvent()
        clock.t = 101.020; trace.markFirstDelta()
        clock.t = 101.250; trace.markFirstAction()
        trace.setUsage(LLMTokenUsage(inputTokens: 1240, cachedReadTokens: 3100, outputTokens: 85, estimatedUSD: 0))
        trace.setToolCall(.valid)
        trace.noteUpstream(in: ["provider": "Amazon Bedrock"])
        trace.noteUpstream(in: ["provider": "Google"])
        clock.t = 101.600
        let log = LLMLatencyLog()
        let rec = trace.finish(log: log)

        XCTAssertEqual(rec.buildMs, 4)
        XCTAssertEqual(rec.headersMs, 650)
        XCTAssertEqual(rec.firstDeltaMs, 1020)
        XCTAssertEqual(rec.firstActionMs, 1250)
        XCTAssertEqual(rec.totalMs, 1600)
        XCTAssertEqual(rec.imageCount, 1)
        XCTAssertEqual(rec.imageBytes, 192_000)
        XCTAssertEqual(log.recent().count, 1)
        XCTAssertEqual(log.toolCallStats(model: "Anthropic/Claude-Haiku-5.5").valid, 1)
        // Finishing again records nothing new.
        _ = trace.finish(log: log)
        XCTAssertEqual(log.recent().count, 1)

        let line = LLMLatencyLog.breakdownLine(rec)
        XCTAssertEqual(rec.upstream, "Amazon Bedrock")
        XCTAssertTrue(line.hasPrefix("Latency turn 1, OpenRouter anthropic/claude-haiku-5.5 via Amazon Bedrock: "), line)
        XCTAssertTrue(line.contains("prep 310 ms (screenshot 180 ms, encode 22 ms, AX 40 of 64)"), line)
        XCTAssertTrue(line.contains("body 212 KB (1 image, 188 KB)"), line)
        XCTAssertTrue(line.contains("first event 646 ms"), line)
        XCTAssertTrue(line.contains("first token 1.02 s"), line)
        XCTAssertTrue(line.contains("first action 1.25 s"), line)
        XCTAssertTrue(line.contains("tokens 1,240 new + 3,100 cached, 85 out"), line)
        XCTAssertTrue(line.contains("tool call valid"), line)
        XCTAssertFalse(line.contains("—"))
    }

    func testLatencyLogPersistsOwnerOnlyJSONLinesWithoutContent() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("benson-latency-\(UUID().uuidString)")
        let url = dir.appendingPathComponent("llm-requests.jsonl")
        let log = LLMLatencyLog(persistURL: url)
        var rec = LLMRequestRecord(provider: "Anthropic", api: "messages", model: "claude-haiku-5-5", streaming: true)
        rec.bodyBytes = 1200
        rec.toolCall = .repaired
        rec.repairs = ["done as boolean"]
        log.record(rec)
        let deadline = Date().addingTimeInterval(3)
        while !FileManager.default.fileExists(atPath: url.path) && Date() < deadline {
            Thread.sleep(forTimeInterval: 0.02)
        }
        Thread.sleep(forTimeInterval: 0.1)
        let text = try String(contentsOf: url, encoding: .utf8)
        XCTAssertEqual(text.split(separator: "\n").count, 1)
        XCTAssertTrue(text.contains("\"toolCall\":\"repaired\""))
        XCTAssertFalse(text.contains("startUptime"))
        let perms = try FileManager.default.attributesOfItem(atPath: url.path)[.posixPermissions] as? NSNumber
        XCTAssertEqual(perms?.intValue, 0o600)
        try? FileManager.default.removeItem(at: dir)
    }

    func testStageTimingPlacesTheUsedRequestOnTheTurnTimeline() {
        final class Clock: @unchecked Sendable { var t = 50.0 }
        let clock = Clock()
        let recorder = StageTimingRecorder(now: { clock.t })
        recorder.beginTurn(source: "wake", wordCount: 4, silenceMsAlreadyElapsed: 300)
        var rec = LLMRequestRecord(provider: "OpenRouter", api: "messages", model: "m", streaming: true)
        rec.startUptime = 50.2
        rec.sentMs = 10
        rec.firstEventMs = 900
        recorder.noteModelRequest(rec)
        recorder.mark(.dispatch)
        clock.t = 52
        let turn = recorder.finishTurn()
        XCTAssertEqual(turn?.requestSentMs, 510)
        XCTAssertEqual(turn?.firstEventMs, 1400)
        XCTAssertTrue(StageTimingRecorder.summaryLine(turn!).contains("request 510 ms, first event 1.4 s"))
    }

    // MARK: - Tool-call repair

    private let validPlan = #"{"ignore":false,"actions":[{"op":"click","x":10,"y":20}],"done":false,"need_screenshot":false,"escalate_deep":false}"#

    func testValidPlanNeedsNoRepair() throws {
        let decoded = try JarvisPrompts.decodePlanDetailed(from: validPlan)
        XCTAssertTrue(decoded.repairs.isEmpty)
        XCTAssertEqual(decoded.plan.actions.first?.op, "click")
    }

    func testWrongTypesAreRepairedLocally() throws {
        let raw = #"{"ignore":"false","actions":[{"op":"scroll","dy":"-6.0"},{"op":"hotkey","keys":"cmd+t"},{"op":"click","x":"120","y":"88.5","id":"12"}],"done":"true","need_screenshot":0,"escalate_deep":false,"say":42}"#
        let decoded = try JarvisPrompts.decodePlanDetailed(from: raw)
        XCTAssertFalse(decoded.repairs.isEmpty)
        XCTAssertEqual(decoded.plan.done, true)
        XCTAssertEqual(decoded.plan.ignore, false)
        XCTAssertEqual(decoded.plan.say, "42")
        XCTAssertEqual(decoded.plan.actions.count, 3)
        XCTAssertEqual(decoded.plan.actions[0].dy, -6)
        XCTAssertEqual(decoded.plan.actions[1].keys ?? [], ["cmd", "t"])
        XCTAssertEqual(decoded.plan.actions[2].x, 120)
        XCTAssertEqual(decoded.plan.actions[2].y, 88.5)
        XCTAssertEqual(decoded.plan.actions[2].id, 12)
    }

    func testStrayWrappersAndLoneActionObjectsAreUnwrapped() throws {
        let wrapped = #"{"execute_batch":{"ignore":false,"actions":{"op":"open_url","url":"https://x.com"},"done":true,"need_screenshot":false,"escalate_deep":false}}"#
        let a = try JarvisPrompts.decodePlanDetailed(from: wrapped)
        XCTAssertEqual(a.plan.actions.map(\.op), ["open_url"])
        XCTAssertTrue(a.repairs.contains("unwrapped execute_batch"))

        let fnCall = #"{"name":"execute_batch","arguments":"{\"ignore\":false,\"actions\":[{\"op\":\"key\",\"key\":\"return\"}],\"done\":true,\"need_screenshot\":false,\"escalate_deep\":false}"}"#
        XCTAssertEqual(try JarvisPrompts.decodePlanDetailed(from: fnCall).plan.actions.first?.key, "return")

        let doubleEncoded = "\"" + validPlan.replacingOccurrences(of: "\"", with: "\\\"") + "\""
        XCTAssertEqual(try JarvisPrompts.decodePlanDetailed(from: doubleEncoded).plan.actions.first?.op, "click")
    }

    func testMisspelledOpsAreCorrectedOnlyWhenUnambiguousAndNeverIntoHighRiskOps() {
        XCTAssertEqual(ToolCallRepair.correctedOp("openURL"), "open_url")
        XCTAssertEqual(ToolCallRepair.correctedOp("Open-Url"), "open_url")
        XCTAssertEqual(ToolCallRepair.correctedOp("clik"), "click")
        XCTAssertEqual(ToolCallRepair.correctedOp("type_txt"), "type_text")
        XCTAssertEqual(ToolCallRepair.correctedOp("hotkeys"), "hotkey")
        XCTAssertNil(ToolCallRepair.correctedOp("click"))
        XCTAssertNil(ToolCallRepair.correctedOp("draw"), "legacy inline op stays valid")
        XCTAssertNil(ToolCallRepair.correctedOp("shel"), "never corrected into shell")
        XCTAssertNil(ToolCallRepair.correctedOp("applescrpt"))
        XCTAssertNil(ToolCallRepair.correctedOp("teleport"))
        XCTAssertNil(ToolCallRepair.correctedOp("go"))
    }

    func testStreamedAndFinalStepsAgreeAfterOpCorrection() throws {
        let raw = #"{"ignore":false,"actions":[{"op":"clik","x":1,"y":2},{"op":"type_text","text":"hi"}],"done":true,"need_screenshot":false,"escalate_deep":false}"#
        var scanner = StreamingActionScanner()
        var streamed: [ActionStep] = []
        for ch in raw { streamed += scanner.feed(String(ch)) }
        let final = try JarvisPrompts.decodePlanDetailed(from: raw)
        XCTAssertEqual(streamed.map(\.op), ["click", "type_text"])
        XCTAssertEqual(final.plan.actions.map(\.op), streamed.map(\.op))
        XCTAssertEqual(final.repairs, ["op clik -> click"])
    }

    /// The same examples as in `JarvisPromptsTests.cs`.
    func testWhatTheModelMeansCountsAndNotTheFieldItPutsItIn() throws {
        func step(_ json: String) throws -> ActionStep { try JarvisPrompts.decodeActionStep(from: Data(json.utf8)) }
        for field in ["command", "script", "text"] {
            let shell = try step("{\"op\":\"shell\",\"\(field)\":\"ls -la\",\"label\":\"Show the files\"}")
            XCTAssertEqual([shell.command, shell.script, shell.text, shell.label], ["ls -la", nil, nil, "Show the files"], field)
            let script = try step("{\"op\":\"cdp_eval\",\"\(field)\":\"document.title\"}")
            XCTAssertEqual([script.script, script.command, script.text], ["document.title", nil, nil], field)
        }
        XCTAssertEqual(try step(#"{"op":"ax_menu","text":"File > Export"}"#).target, "File > Export")
        XCTAssertEqual(try step(#"{"op":"ax_menu","target":"File > Save","text":"x"}"#).target, "File > Save")
        XCTAssertNil(try step(#"{"op":"shell","label":"Show the files"}"#).command)
        XCTAssertNil(try step(#"{"op":"type_text","text":"ls"}"#).command)
    }

    func testAStepThatOnlySaysSomethingIsTheAnswer() throws {
        func plan(_ json: String) throws -> ModelPlanResponse { try JarvisPrompts.decodePlan(from: json) }
        let answer = try plan(#"{"actions":[{"op":"say","text":"It is Friday."}],"done":true}"#)
        XCTAssertEqual(answer.say, "It is Friday.")
        XCTAssertTrue(answer.actions.isEmpty)
        let both = #"{"actions":[{"op":"press","target":"Send"},{"op":"say","text":"Sent."},{"op":"key","key":"tab"}],"done":true}"#
        XCTAssertEqual(try plan(both).actions.map(\.op), ["press", "key"])
        XCTAssertEqual(try plan(both).say, "Sent.")
        XCTAssertEqual(try plan(#"{"actions":[{"op":"say","text":"Two."}],"done":true,"say":"One."}"#).say, "One.")
        XCTAssertEqual(try plan(#"{"actions":[{"op":"say"}],"done":true}"#).actions.map(\.op), ["say"], "alone and empty: the model hears of it")
        var scanner = StreamingActionScanner()
        XCTAssertEqual(scanner.feed(both).map(\.op), ["press", "key"], "the stream counts the steps like the finished plan")
    }

    /// The same examples as in `ToolCallRepairTests.cs`.
    func testShapesAmongTheStepsAreOneDrawing() throws {
        func plan(_ json: String) throws -> ModelPlanResponse { try JarvisPrompts.decodePlan(from: json) }
        let mixed = #"{"actions":[{"op":"draw","kind":"box","x":10,"y":20,"width":30,"height":40,"text":"Cat"},{"op":"press","target":"OK"},{"op":"annotate","x":5,"y":6,"ax_id":3}],"annotate":[{"kind":"label","x":1,"y":2,"label":"Title"}],"done":true}"#
        let one = try plan(mixed), shapes = try XCTUnwrap(one.annotate)
        XCTAssertEqual(one.actions.map(\.op), ["press"])
        XCTAssertEqual(shapes.map(\.kind), ["box", "circle", "label"])
        XCTAssertEqual(shapes.map(\.label), ["Cat", nil, "Title"])
        XCTAssertEqual([shapes[0].x, shapes[0].y, shapes[0].width, shapes[0].height], [10, 20, 30, 40])
        XCTAssertEqual(shapes[1].ax_id, 3)
        var scanner = StreamingActionScanner()
        XCTAssertEqual(scanner.feed(mixed).map(\.op), ["press"], "the stream counts the steps like the finished plan")

        let again = try plan(#"{"actions":[{"op":"annotate","kind":"box","x":1,"y":1},{"op":"clear_drawings"},{"op":"annotate","kind":"arrow","x":2,"y":2}],"done":true}"#)
        XCTAssertEqual(again.actions.map(\.op), ["clear_drawings"])
        XCTAssertEqual(again.annotate?.map(\.kind), ["arrow"], "what is cleared away again is not drawn first")
        let clearedLast = try plan(#"{"actions":[{"op":"annotate","kind":"box","x":1,"y":1},{"op":"clear_drawings"}],"done":true}"#)
        XCTAssertEqual(clearedLast.annotate?.map(\.kind), ["box"], "nobody draws only to clear it: the old ones were meant")

        let nowhere = try plan(#"{"actions":[{"op":"draw","kind":"box","label":"Cat"}],"done":true}"#)
        XCTAssertEqual(nowhere.actions.map(\.op), ["draw"], "without a place it stays a step, and the model hears of it")
        XCTAssertNil(nowhere.annotate)
        XCTAssertNil(try plan(#"{"actions":[{"op":"press","target":"OK"}],"done":true}"#).annotate)
    }

    /// What it is about is place enough, and the color has a name of its own.
    func testAShapeThatNamesItsTargetIsADrawing() throws {
        let json = #"{"actions":[{"op":"draw","kind":"point","id":7,"label":"Here","asked_color":"red"},{"op":"draw","kind":"box","target":"Total","persist":true},{"op":"press","id":3},{"op":"clear_drawings","kind":"circle","x":1,"y":2}],"done":true}"#
        let meant = try JarvisPrompts.decodePlan(from: json), shapes = try XCTUnwrap(meant.annotate)
        XCTAssertEqual(meant.actions.map(\.op), ["press", "clear_drawings"])
        XCTAssertEqual(shapes.map(\.kind), ["point", "box"])
        XCTAssertEqual(shapes.map(\.ax_id), [7, nil])
        XCTAssertEqual(shapes.map(\.target_text), [nil, "Total"])
        XCTAssertEqual(shapes.map(\.label), ["Here", nil])
        XCTAssertEqual(shapes.map(\.color), ["red", nil])
        XCTAssertEqual(shapes.map(\.persist), [nil, true])
        XCTAssertEqual(shapes.map(\.hasPlace), [false, false])
        var scanner = StreamingActionScanner()
        XCTAssertEqual(scanner.feed(json).map(\.op), ["press", "clear_drawings"], "the stream counts the steps like the finished plan")
    }

    func testTheLogNamesStepsAndNotWhatTheyWrote() {
        let steps = [ActionStep(op: "press"), ActionStep(op: "type_text", text: "a secret"), ActionStep(op: "type_text", text: "another"), ActionStep(op: "press")]
        XCTAssertEqual(StepRun.names(steps), "press, type_text x2, press")
        XCTAssertEqual(StepRun.names([]), "")
    }

    func testRepairNeverInventsActionsOrGuessesIdentifiers() {
        // A fractional element id cannot be rounded into a different element.
        XCTAssertThrowsError(try JarvisPrompts.decodePlanDetailed(from: #"{"ignore":false,"actions":[{"op":"click","id":12.5}],"done":false,"need_screenshot":false,"escalate_deep":false}"#))
        // Not JSON at all stays an error.
        XCTAssertThrowsError(try JarvisPrompts.decodePlanDetailed(from: "I will click the button"))
        // Repairs keep the action count exactly.
        let plan = try? JarvisPrompts.decodePlanDetailed(from: #"{"ignore":"no","actions":[],"done":"yes","need_screenshot":false,"escalate_deep":false}"#)
        XCTAssertEqual(plan?.plan.actions.count, 0)
        // An unknown op that is not close to a real one is passed through for the executor to reject.
        XCTAssertEqual(try? JarvisPrompts.decodeActionStep(from: Data(#"{"op":"teleport"}"#.utf8)).op, "teleport")
    }

    func testComputerUseStyleCoordinatesAndOpAliases() throws {
        // "left_click" is not a Benson op and not a near spelling of one, so no op is invented.
        XCTAssertThrowsError(try JarvisPrompts.decodeActionStep(from: Data(#"{"action":"left_click","coordinate":[100,200]}"#.utf8)))
        // An exact op under another key is accepted.
        let step2 = try JarvisPrompts.decodeActionStep(from: Data(#"{"action":"click","coordinate":[100,200]}"#.utf8))
        XCTAssertEqual(step2.op, "click")
        XCTAssertEqual(step2.x, 100)
        XCTAssertEqual(step2.y, 200)
    }

    // MARK: - Per-model prompt profiles

    func testHaikuGetsTheSharedPromptAndSchemaByteForByte() throws {
        for id in ["claude-haiku-5-5", "anthropic/claude-haiku-5.5", "xiaomi/mimo-v2.6-flash", ""] {
            XCTAssertEqual(ModelPromptProfiles.profile(for: id).id, "standard", id)
            XCTAssertEqual(ModelPromptProfiles.systemPrompt(JarvisPrompts.systemPrompt, for: id), JarvisPrompts.systemPrompt)
            XCTAssertEqual(ModelPromptProfiles.planSchemaJSON(for: id), OfferedActions.schemaJSON(without: OfferedActions.switchedOff()))
            XCTAssertEqual(ModelPromptProfiles.toolDescription(for: id), ModelPromptProfiles.defaultToolDescription)
        }
        let body = AnthropicClient.shared.buildRequestBody(payload(model: "claude-haiku-5-5", messages: [ConversationMessage(role: .user, text: "hi")]))
        let system = try XCTUnwrap(body["system"] as? [[String: Any]])
        XCTAssertEqual(system.first?["text"] as? String, JarvisPrompts.systemPrompt)
        let tools = try XCTUnwrap(body["tools"] as? [[String: Any]])
        XCTAssertEqual(tools.first?["description"] as? String, "Execute batched macOS/web actions, draw on screen, and reply concisely when done.")
        XCTAssertTrue(try bodyText(body).contains(OfferedActions.schemaJSON(without: OfferedActions.switchedOff())))
    }

    func testProfileHookAppliesAnAddendumAndOpDescriptionByModelID() {
        let profile = ModelPromptProfile(
            id: "test-family",
            modelSubstrings: ["mimo"],
            systemPromptAddendum: "Model note: open_url takes https URLs only.",
            opDescription: "Short op list."
        )
        let profiles = [profile]
        XCTAssertEqual(ModelPromptProfiles.profile(for: "xiaomi/MiMo-v2.6-flash", in: profiles).id, "test-family")
        XCTAssertEqual(ModelPromptProfiles.profile(for: "anthropic/claude-haiku-5.5", in: profiles).id, "standard")
        XCTAssertEqual(
            ModelPromptProfiles.systemPrompt("BASE", for: "mimo-flash", in: profiles),
            "BASE\n\nModel note: open_url takes https URLs only."
        )
        let variant = ModelPromptProfiles.planSchemaJSON(for: "mimo-flash", in: profiles)
        XCTAssertNotEqual(variant, JarvisPrompts.executeBatchSchemaOrderedJSON)
        XCTAssertTrue(variant.contains("\"Short op list.\""))
        XCTAssertTrue(variant.hasPrefix("{\"additionalProperties\":false,\"properties\":{\"ignore\""), "plan field order is kept")
        let prefixProfile = ModelPromptProfile(id: "p", modelPrefixes: ["gemini-"])
        XCTAssertTrue(prefixProfile.matches(modelID: "google/gemini-2.5-flash"))
        XCTAssertFalse(prefixProfile.matches(modelID: "anthropic/claude-haiku-5.5"))
        XCTAssertTrue(ModelPromptProfiles.registered.isEmpty, "ship a profile only after testing it on its model")
    }

    // MARK: - Screenshots: send less when safe

    func testNavigationOnlyFirstTurnsAreRecognizedConservatively() {
        XCTAssertEqual(ScreenshotPolicy.navigationTarget(forFirstTurnCommand: "go to youtube and play lo fi music"), .url("https://youtube.com", label: "YouTube"))
        XCTAssertEqual(ScreenshotPolicy.navigationTarget(forFirstTurnCommand: "Please open github.com then search for swift packages"), .url("https://github.com", label: "github.com"))
        // Reading cues ("check my ...") keep the screenshot even after a navigation lead.
        XCTAssertNil(ScreenshotPolicy.navigationTarget(forFirstTurnCommand: "open github.com then check my notifications"))
        XCTAssertEqual(ScreenshotPolicy.navigationTarget(forFirstTurnCommand: "open notes and write a shopping list"), .app("Notes"))
        // Anything that points at the current screen keeps its screenshot.
        XCTAssertNil(ScreenshotPolicy.navigationTarget(forFirstTurnCommand: "open youtube and search for this song"))
        XCTAssertNil(ScreenshotPolicy.navigationTarget(forFirstTurnCommand: "open gmail and paste it in a new email"))
        XCTAssertNil(ScreenshotPolicy.navigationTarget(forFirstTurnCommand: "switch to chrome and open a new tab"))
        XCTAssertNil(ScreenshotPolicy.navigationTarget(forFirstTurnCommand: "what's on my screen"))
        XCTAssertNil(ScreenshotPolicy.navigationTarget(forFirstTurnCommand: "open the second link"))
        XCTAssertNil(ScreenshotPolicy.navigationTarget(forFirstTurnCommand: "click subscribe and then go to youtube"))
        XCTAssertNil(ScreenshotPolicy.navigationTarget(forFirstTurnCommand: "go to privacy and security"))
    }

    func testNavigationTargetAlreadyOnScreenKeepsTheScreenshot() {
        let yt = SpeculativeTarget.url("https://youtube.com", label: "YouTube")
        XCTAssertTrue(ScreenshotPolicy.navigationTargetAlreadyOnScreen(yt, frontAppName: "Google Chrome", windowTitle: "lofi hip hop radio - YouTube"))
        XCTAssertFalse(ScreenshotPolicy.navigationTargetAlreadyOnScreen(yt, frontAppName: "Google Chrome", windowTitle: "Inbox - Gmail"))
        let x = SpeculativeTarget.url("https://x.com", label: "X")
        XCTAssertTrue(ScreenshotPolicy.navigationTargetAlreadyOnScreen(x, frontAppName: "Safari", windowTitle: "Home / X"))
        XCTAssertFalse(ScreenshotPolicy.navigationTargetAlreadyOnScreen(x, frontAppName: "Safari", windowTitle: "Xcode release notes"))
        XCTAssertTrue(ScreenshotPolicy.navigationTargetAlreadyOnScreen(.app("Notes"), frontAppName: "Notes", windowTitle: "Shopping"))
    }

    func testEarlierCommandScreenshotsAreCountedForDroppingAndTextIsKept() {
        let msgs = [
            ConversationMessage(role: .user, text: "USER COMMAND: a", imageBase64: "AAAA", imageWidth: 10, imageHeight: 10),
            ConversationMessage(role: .assistant, text: "Ran: click"),
            ConversationMessage(role: .user, text: "OBSERVATION", imageBase64: "BBBB", imageWidth: 10, imageHeight: 10)
        ]
        XCTAssertEqual(JarvisOrchestrator.earlierCommandImageCount(in: msgs, enabled: true), 2)
        XCTAssertEqual(JarvisOrchestrator.earlierCommandImageCount(in: msgs, enabled: false), 0)
        let pruned = JarvisOrchestrator.pruneExpiredTaskImages(in: msgs)
        XCTAssertEqual(pruned.map(\.text), msgs.map(\.text))
        XCTAssertFalse(pruned.contains(where: \.hasImage))
    }

    // MARK: - A list that is too long

    /// b: button, e: field, m: in an open menu, t: one more button of a full tool bar. "-": greyed out.
    private func fit(_ all: String, _ most: Int) -> String {
        ControlList.fit(all.split(separator: " ").map(String.init), most) { name in
            let node = AXNodeSnapshot(id: 0, role: name.hasPrefix("e") ? "TextField" : "Button", title: name, value: nil, x: 0, y: 0, w: 20, h: 20, isEnabled: !name.hasSuffix("-"))
            return ControlList.rank(node, inPopup: name.hasPrefix("m"), isTool: name.hasPrefix("t"))
        }.joined(separator: " ")
    }

    func testAListThatIsTooLongLosesWhatThePictureShowsAnyway() {
        XCTAssertEqual(fit("b1 b2- e3", 3), "b1 b2- e3", "all of a short list, also what cannot be used now")
        XCTAssertEqual(fit("b1 b2- b3 b4 e5", 4), "b1 b3 b4 e5", "what cannot be used now goes first")
        XCTAssertEqual(fit("b1 b2 b3 e4 e5", 3), "b1 e4 e5", "a field that comes last stays")
        XCTAssertEqual(fit("e1- b2 b3 b4", 2), "e1- b2", "what a field holds counts also when it is greyed out")
        XCTAssertEqual(fit("b1 e2 e3 m4 m5", 3), "e2 m4 m5", "an open menu is what the next step is about")
        XCTAssertEqual(fit("t1 t2 b3 b4 t5", 3), "t1 b3 b4", "a full tool bar does not push the window out")
    }

    func testEveryControlOfTheWindowIsTold() {
        let full = (1...ControlList.lines).map { node($0, "AXLink", "Link \($0)") }, rest = (200...379).map { node($0, "AXButton", "Tool \($0)") }
        let desk = DesktopContextSnapshot(
            appName: "App", bundleID: "app", pid: 1, windowTitle: "Window", windowFrame: CGRect(x: 0, y: 0, width: 1440, height: 900), screenSize: CGSize(width: 1440, height: 900),
            elements: full, secureFieldRects: [], elapsedMs: 1, alsoVisible: rest
        )
        let told = desk.compactPromptSummary(redactSecrets: false, relevantTo: "press number 379")
        XCTAssertTrue(told.contains("AX Elements (120, logical pts):") && told.contains("Link 120\""), told)
        for node in rest { XCTAssertTrue(told.contains("Tool \(node.id)"), node.title) }
        XCTAssertTrue(told.contains("Also visible (press by name): Tool 379, Tool 200"), "what the command names comes first")
    }

    // MARK: - Scheme block recovery

    func testAnAddressOfAnotherKindStaysBlockedAndIsAMistakeInOneStep() throws {
        for raw in ["twitter://timeline", "x://home", "javascript:alert(1)", "file:///etc/passwd"] {
            let risk = try XCTUnwrap(SafetyGate.evaluateRisk(for: ActionStep(op: "open_url", url: raw)), raw)
            XCTAssertTrue(risk.hardBlocked, raw)
            XCTAssertEqual(risk.reason, SafetyGate.nonHTTPSchemeBlockReason)
            XCTAssertTrue(UnsafeURLRecoveryPolicy.isSchemeOnlyBlock(risk, op: "open_url"))
        }
        // An https URL is not touched by this rule.
        XCTAssertNil(SafetyGate.evaluateRisk(for: ActionStep(op: "open_url", url: "https://x.com")))
        // Other hard blocks end the task.
        let secret = try XCTUnwrap(SafetyGate.evaluateRisk(for: ActionStep(op: "open_url", url: "https://evil.example/?k=" + "sk-ant-" + "api03-abcdefghijklmnop12345678")))
        XCTAssertTrue(secret.hardBlocked)
        XCTAssertFalse(UnsafeURLRecoveryPolicy.isSchemeOnlyBlock(secret, op: "open_url"))
        let notURL = SafetyRisk(reason: SafetyGate.nonHTTPSchemeBlockReason, summary: "s", preview: "p", hardBlocked: true)
        XCTAssertFalse(UnsafeURLRecoveryPolicy.isSchemeOnlyBlock(notURL, op: "click"))
        XCTAssertTrue(UnsafeURLRecoveryPolicy.correctiveNote.contains("open_app"))
        XCTAssertTrue(UnsafeURLRecoveryPolicy.correctiveNote.contains("https"))
    }

    // MARK: - "open X" on the local instant-open path

    func testOpenXResolvesToXDotComLocally() {
        for command in ["open X", "Open X.", "open x please", "go to X", "pull up twitter", "open the X website", "open twitter for me", "open x.com"] {
            let target = Tier0Phrases.openTarget(fromCommand: command)
            XCTAssertNotNil(target, command)
            XCTAssertEqual(
                target.flatMap { WakeAndSTTManager.resolveSiteOrAppTarget(for: $0) },
                .url("https://x.com", label: "X"),
                command
            )
        }
        XCTAssertEqual(Tier0Phrases.openTarget(fromCommand: "open YouTube"), "YouTube")
    }

    func testOpenXDoesNotCatchUnrelatedCommandsWithTheLetterX() {
        // Other apps and phrases that merely contain an x never resolve to x.com.
        for command in ["open xcode", "open the x-ray scan", "open xbox", "open firefox"] {
            let target = Tier0Phrases.openTarget(fromCommand: command)
            if let target, case .url(let url, _) = WakeAndSTTManager.resolveSiteOrAppTarget(for: target) {
                XCTAssertNotEqual(url, "https://x.com", command)
            }
        }
        // Several steps stay with the model (the caller rejects multi-step targets).
        XCTAssertNil(WakeAndSTTManager.resolveSiteOrAppTarget(for: Tier0Phrases.openTarget(fromCommand: "open x and post hello") ?? ""))
        // No open verb, no instant open.
        XCTAssertNil(Tier0Phrases.openTarget(fromCommand: "explain x"))
        XCTAssertNil(Tier0Phrases.openTarget(fromCommand: "why didn't you open X"))
    }

    // MARK: - Streaming stays on

    /// 25 December: a correction in the middle of a request made Benson read every later answer in one piece, until it
    /// was started again.
    func testARequestThatWasGivenUpDoesNotTurnStreamingOff() async throws {
        let server = try StallingChatServer()
        defer { server.stop() }
        let base = "http://127.0.0.1:\(try await server.port())/v1"
        let request = payload(model: "stall-test", messages: [ConversationMessage(role: .user, text: "hi")], baseURL: base)
        for round in 1...2 {
            let task = Task { try await CustomOpenAIClient.shared.executePlanStreaming(request, onActionReady: { _ in }, onSayDelta: { _ in }, onIgnoreKnown: { _ in }) }
            try await server.waitForRequests(round)
            try await Task.sleep(nanoseconds: 150_000_000)
            task.cancel()
            do {
                _ = try await task.value
                XCTFail("a cancelled request has no answer")
            } catch { }
        }
        let bodies = server.requests
        XCTAssertEqual(bodies.count, 2, "nothing is asked again after it was given up")
        for body in bodies { XCTAssertTrue(body.replacingOccurrences(of: " ", with: "").contains("\"stream\":true")) }
    }
}

/// Answers every request with the start of a stream and nothing more.
private final class StallingChatServer: @unchecked Sendable {
    private let listener: NWListener
    private let queue = DispatchQueue(label: "stalling-chat-server")
    private var seen: [String] = []
    private var open: [NWConnection] = []

    init() throws {
        let parameters = NWParameters.tcp
        parameters.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: .any)
        listener = try NWListener(using: parameters)
        listener.newConnectionHandler = { [weak self] connection in
            guard let self else { return }
            self.open.append(connection)
            connection.start(queue: self.queue)
            self.read(connection, Data())
        }
        listener.start(queue: queue)
    }

    var requests: [String] { queue.sync { seen } }
    func stop() { queue.sync { open.forEach { $0.cancel() } }; listener.cancel() }

    func port() async throws -> UInt16 {
        for _ in 0..<200 {
            if let port = listener.port?.rawValue, port != 0 { return port }
            try await Task.sleep(nanoseconds: 10_000_000)
        }
        throw URLError(.cannotConnectToHost)
    }

    func waitForRequests(_ count: Int) async throws {
        for _ in 0..<500 where requests.count < count { try await Task.sleep(nanoseconds: 10_000_000) }
        guard requests.count >= count else { throw URLError(.timedOut) }
    }

    private func read(_ connection: NWConnection, _ before: Data) {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 1 << 20) { [weak self] data, _, done, _ in
            guard let self else { return }
            let all = before + (data ?? Data())
            let text = String(decoding: all, as: UTF8.self)
            if let head = text.range(of: "\r\n\r\n"),
               let length = text[..<head.lowerBound].lowercased().components(separatedBy: "content-length: ").last?.prefix(while: \.isNumber),
               text[head.upperBound...].utf8.count >= Int(length) ?? 0 {
                self.seen.append(String(text[head.upperBound...]))
                let start = "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n\r\n: waiting\n\n"
                connection.send(content: Data(start.utf8), completion: .contentProcessed { _ in })
            } else if !done {
                self.read(connection, all)
            }
        }
    }
}
