import Foundation

/// Prompt-cache settings per provider, following each provider's documented mechanism.
///
/// OpenRouter (openrouter.ai/docs/features/prompt-caching, checked December 2026):
/// - Anthropic Claude, Alibaba Qwen and Gemini's explicit cache need `cache_control` breakpoints on content
///   blocks; OpenAI, DeepSeek, Grok, Moonshot, Groq and Gemini's implicit cache work without any.
/// - Gemini uses only the last breakpoint and treats cached system content as fixed, so it gets a single one
///   on the system prompt.
/// - Sticky routing keeps a conversation on the provider that holds its cache. Without a session id it starts
///   only after a cache hit (so the first follow-ups can land on another provider and miss); with
///   `x-session-id` it starts on the first successful request.
///
/// Local and other OpenAI-compatible servers (Ollama, LM Studio, llama.cpp, Groq, Gemini's own endpoint) get
/// none of this: their request body is exactly what it was before.
public enum ProviderCachePolicy {
    public enum ChatBreakpoints: Equatable, Sendable {
        /// Send the body unchanged.
        case none
        /// One breakpoint on the system prompt.
        case systemOnly
        /// The system prompt and the last user message, like the Anthropic client.
        case systemAndLastUser
    }

    /// OpenRouter, or Benson Pro's server, which takes the same words and passes them on there.
    public static func isOpenRouter(_ url: URL?) -> Bool {
        if BensonPro.isServer(url) { return true }
        guard let host = url?.host?.lowercased() else { return false }
        return host == "openrouter.ai" || host.hasSuffix(".openrouter.ai")
    }

    /// Random per launch, so it identifies nothing but this run of Benson. OpenRouter's sticky sessions expire
    /// after 60 idle minutes on their own.
    public static let openRouterSessionID: String = "benson-" + UUID().uuidString.lowercased()

    /// Header OpenRouter reads for sticky routing (the body's `session_id` would take precedence; Benson sends
    /// only the header so the body stays byte-identical across turns).
    public static let sessionHeaderName = "x-session-id"

    /// Header OpenCode reads for the same purpose. OpenCode Go turns down every chat request without it, and asks each
    /// app for a User-Agent of its own (opencode.ai/docs/console/go, checked December 2026).
    static let openCodeSessionHeaderName = "x-opencode-session"

    static func isOpenCode(_ url: URL?) -> Bool {
        guard let host = url?.host?.lowercased() else { return false }
        return host == "opencode.ai" || host.hasSuffix(".opencode.ai")
    }

    /// Says to OpenCode which app this is and which requests belong together. Every other service gets nothing new.
    static func introduce(_ request: inout URLRequest) {
        guard isOpenCode(request.url) else { return }
        let version = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "dev"
        request.setValue("Benson/\(version)", forHTTPHeaderField: "User-Agent")
        request.setValue(openRouterSessionID, forHTTPHeaderField: openCodeSessionHeaderName)
    }

    /// Breakpoints for an OpenAI-compatible Chat Completions request.
    public static func chatBreakpoints(endpointURL: URL?, modelID: String) -> ChatBreakpoints {
        guard isOpenRouter(endpointURL) else { return .none }
        let m = modelID.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if m.hasPrefix("anthropic/") || m.hasPrefix("qwen/") { return .systemAndLastUser }
        if m.hasPrefix("google/gemini") { return .systemOnly }
        return .none
    }

    /// The `cache_control` object for the system-prompt breakpoint. Claude gets the one-hour TTL the Anthropic
    /// client uses (the prompt and tools never change); the others keep their provider's default.
    public static func systemCacheControl(modelID: String) -> [String: Any] {
        modelID.lowercased().hasPrefix("anthropic/")
            ? ["type": "ephemeral", "ttl": "1h"]
            : ["type": "ephemeral"]
    }

    public static var messageCacheControl: [String: Any] { ["type": "ephemeral"] }

    /// Adds the breakpoints to already-built Chat Completions messages. The system message becomes a one-part
    /// content array; the last user message's last text part gets the message breakpoint.
    public static func applyChatBreakpoints(
        _ style: ChatBreakpoints,
        to messages: [[String: Any]],
        modelID: String
    ) -> [[String: Any]] {
        guard style != .none else { return messages }
        var out = messages
        if let sysIdx = out.firstIndex(where: { ($0["role"] as? String) == "system" }),
           let text = out[sysIdx]["content"] as? String {
            out[sysIdx]["content"] = [[
                "type": "text",
                "text": text,
                "cache_control": systemCacheControl(modelID: modelID)
            ]]
        }
        guard style == .systemAndLastUser,
              let userIdx = out.lastIndex(where: { ($0["role"] as? String) == "user" }) else { return out }
        if let text = out[userIdx]["content"] as? String {
            out[userIdx]["content"] = [[
                "type": "text",
                "text": text,
                "cache_control": messageCacheControl
            ]]
        } else if var parts = out[userIdx]["content"] as? [[String: Any]],
                  let textIdx = parts.lastIndex(where: { ($0["type"] as? String) == "text" }) {
            parts[textIdx]["cache_control"] = messageCacheControl
            out[userIdx]["content"] = parts
        }
        return out
    }
}

/// Benson's Lowest effort on OpenRouter's Chat Completions route. Without a reasoning setting a reasoning model
/// thinks at its own default before it calls the tool (a MiMo turn took 5.3 s to its first token), while
/// Lowest means "no thinking" everywhere else (Haiku runs with a forced tool call). OpenRouter's unified
/// `reasoning` object switches it off with `effort: "none"` (openrouter.ai/docs/use-cases/reasoning-tokens);
/// a model whose reasoning is mandatory rejects that, and the client then drops it for that model. The quick pick on the
/// fastest service thinks a little instead (`reasoning_effort: "low"`), which is how it was measured.
public enum OpenRouterReasoning {
    public static var offValue: [String: Any] { ["effort": "none"] }

    public static func disablesReasoning(payload: LLMRequestPayload, endpointURL: URL?, allowed: Bool) -> Bool {
        allowed && payload.reasoningEffort == .lowest && ProviderCachePolicy.isOpenRouter(endpointURL) && !payload.openRouterRouting.fastestFirst
    }
}
