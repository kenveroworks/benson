import Foundation

/// Pure rules for how much reasoning a turn gets on Anthropic models (testable without the network).
///
/// A forced `execute_batch` call forbids thinking, so models that think by themselves get `tool_choice: auto` at every
/// effort. A turn after trouble raises effort with a per-message `output_config` instead of the top-level value, which keeps
/// the cached prefix intact.
public enum TurnReasoningPolicy {
    /// Beta header for per-message effort (an effort-only `system` message inside `messages`).
    public static let perMessageEffortBeta = "mid-conversation-output-config-2026-07-01"

    /// Models documented to return 400 for `tool_choice` of type `tool` or `any`.
    public static func rejectsForcedToolChoice(modelID: String) -> Bool {
        let m = modelID.lowercased()
        let families = [
            "sonnet-5-5", "sonnet-5.5", "sonnet-5-6", "sonnet-5.6",
            "opus-5-5", "opus-5.5", "opus-5-6", "opus-5.6",
            "fable-5-1", "fable-5.1", "fable-5-2", "fable-5.2",
            "mythos-5-1", "mythos-5.1", "mythos-5-2", "mythos-5.2"
        ]
        return families.contains { m.contains($0) }
    }

    /// Models documented to accept a per-message `output_config.effort`.
    public static func supportsPerMessageEffort(modelID: String) -> Bool {
        let m = modelID.lowercased()
        let families = [
            "haiku-5-5", "haiku-5.5",
            "sonnet-5-5", "sonnet-5.5", "sonnet-5-6", "sonnet-5.6",
            "opus-5-5", "opus-5.5", "opus-5-6", "opus-5.6",
            "fable-5-1", "fable-5.1", "fable-5-2", "fable-5.2",
            "mythos-5-1", "mythos-5.1", "mythos-5-2", "mythos-5.2"
        ]
        if families.contains(where: { m.contains($0) }) { return true }
        // Claude Opus 5 (Opus 5.5 and 5.6 are handled above; 4.x models do not support it).
        return m.hasSuffix("opus-5")
    }

    /// The user's setting, and at least a thought when something went wrong: a quick answer repeats the step that has just
    /// failed. The model is the one that the user picked, at every level.
    public static func turnEffort(configured: ReasoningEffortLevel, hadTrouble: Bool) -> ReasoningEffortLevel {
        switch configured {
        case .lowest, .low: return hadTrouble ? .medium : configured
        case .medium: return .medium
        case .high, .max: return configured
        }
    }

    /// Whether trouble makes the model think harder than the user's setting says. Only then the bar says so.
    static func thinksHarderInTrouble(configured: ReasoningEffortLevel) -> Bool { turnEffort(configured: configured, hadTrouble: true) != configured }

    /// Below the level where a reply is thought about in any case.
    static func isQuick(_ effort: ReasoningEffortLevel) -> Bool { effort == .lowest || effort == .low }

    /// Whether the model is to act at once, without a thought first. On Fast that starts a second and a half sooner. A short
    /// request is as often done right that way (149 runs: 139 against 141), while of the long ones, with several wishes or a
    /// story around them, a third more come out right after a thought (24 of 47 against 32). A short one that still goes on
    /// after some looks was not that simple either. `request`: all that the user has said for this task.
    static func actsAtOnce(_ request: String, look: Int) -> Bool { look <= plainLooks && OnScreenLabelSearch.wordCount(request) <= plainWords }

    static let plainWords = 25, plainLooks = 4

    /// Claude 5 and later think for a moment when they want to, unless a tool call is forced on them. At low effort that takes
    /// a second for each reply. It is worth it for a long request: it needs fewer looks, and is done right more often.
    public static func thinksByItself(modelID: String) -> Bool {
        guard let name = modelID.firstMatch(of: /(?:haiku|sonnet|opus|fable|mythos)-(\d{1,2})(?!\d)/.ignoresCase()) else { return false }
        return Int(name.1).map { $0 >= 5 } ?? false
    }

    private static let effortOrder = ["low", "medium", "high", "xhigh", "max"]

    public static func effortRank(_ token: String) -> Int {
        effortOrder.firstIndex(of: token.lowercased()) ?? 0
    }

    /// Effort levels where a forced tool call would throw away thinking the user asked for (Medium and up).
    public static func effortAllowsThinking(_ token: String) -> Bool {
        effortRank(token) >= effortRank("medium")
    }

    /// `max_tokens` for one Anthropic request. Thinking counts toward the limit, so a turn where thinking can run gets room for
    /// it; a forced-tool turn never thinks, and only a long text or script needs its room.
    public static func anthropicMaxTokens(effort: String, thinkingPossible: Bool) -> Int {
        guard thinkingPossible else { return 4096 }
        switch effortRank(effort) {
        case 0, 1: return 8192
        case 2: return 16384
        default: return 32000
        }
    }

    /// The effort level a reply to the last message would run at: the latest marker, or the top-level value.
    public static func effortInEffect(messages: [ConversationMessage], base: String) -> String {
        for msg in messages.reversed() {
            if msg.role == .user, let marker = msg.effortMarker, !marker.isEmpty {
                return marker
            }
        }
        return base
    }

    /// Marks the last user message so the reply to it runs at `desired`, or clears its marker when the level
    /// already in effect matches. Earlier messages are never touched, so the cached prefix stays identical.
    /// Returns true when a marker was set.
    @discardableResult
    public static func applyEffortMarker(
        to messages: inout [ConversationMessage],
        base: String,
        desired: String
    ) -> Bool {
        guard let lastIdx = messages.indices.last, messages[lastIdx].role == .user else { return false }
        let before = effortInEffect(messages: Array(messages[..<lastIdx]), base: base)
        if before == desired {
            messages[lastIdx].effortMarker = nil
            return false
        }
        messages[lastIdx].effortMarker = desired
        return true
    }

    /// A reply with no tool call can be a real final answer or a preamble the model forgot to follow with a call.
    /// Mid-task — or on Turn 1 when the user gave an imperative action command rather than pure Q&A —
    /// it gets one nudge to call `execute_batch` before plain text is accepted as the final reply.
    public static func shouldNudgeForToolCall(
        repliedWithoutTool: Bool,
        turn: Int,
        nudgesSoFar: Int,
        isActionCommand: Bool = false
    ) -> Bool {
        guard repliedWithoutTool, nudgesSoFar < 1 else { return false }
        if turn >= 2 { return true }
        return turn == 1 && isActionCommand
    }

    /// True when the user's command asks Benson to perform a UI/OS/browser/file action (as opposed to pure Q&A).
    public static func looksLikeActionCommand(_ command: String) -> Bool {
        let low = command
            .replacingOccurrences(of: "\u{2019}", with: "'")
            .trimmingCharacters(in: .whitespacesAndNewlines)
            .lowercased()
        guard !low.isEmpty else { return false }
        let pureQAPrefixes = [
            "what is ", "what's ", "whats ", "what are ", "who is ", "who's ", "who won ",
            "when is ", "when was ", "when did ", "where is ", "why is ", "why does ", "why did ",
            "how many ", "how much ", "how old ", "how far ", "how does ", "explain ", "define ",
            "tell me about ", "can you explain "
        ]
        if pureQAPrefixes.contains(where: { low.hasPrefix($0) }) && !low.contains(" and ") && !low.contains(" then ") {
            return false
        }
        let actionVerbs: [String] = [
            "open ", "launch ", "go to ", "navigate ", "visit ", "click ", "press ", "tap ",
            "type ", "write ", "draft ", "compose ", "send ", "reply ", "email ", "message ",
            "close ", "quit ", "scroll ", "switch ", "focus ", "select ", "delete ", "remove ",
            "create ", "make ", "add ", "move ", "rename ", "copy ", "paste ", "fill ", "submit ",
            "search ", "find ", "play ", "pause ", "mute ", "unmute ", "turn on ", "turn off ",
            "enable ", "disable ", "schedule ", "remind ", "circle ", "highlight ", "draw ", "box ",
            "drag ", "upload ", "download ", "save ", "book ", "order ", "buy ", "run ", "execute "
        ]
        let padded = " \(low) "
        return actionVerbs.contains { low.hasPrefix($0) || padded.contains(" \($0)") }
    }

    public static let toolCallNudge =
        "Your last reply was plain text with no `execute_batch` call, so nothing ran. Call `execute_batch` now: continue with actions, or set more_steps:false and put the message for the user in `say`."

    static let cutOffNote =
        "Your last reply was longer than one reply can be. It was cut off, and nothing after the cut was done. Reply again and keep it short. Write a long text or script in parts, one in each reply."
}
