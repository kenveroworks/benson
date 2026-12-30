using System.Text.RegularExpressions;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// Pure rules for reasoning effort, thinking-aware token budgets, mid-conversation effort markers,
/// and escalation reruns on Anthropic and reasoning-capable models.
/// </summary>
public static partial class TurnReasoningPolicy
{
    /// <summary>
    /// Beta header for per-message effort (an effort-only <c>system</c> message inside <c>messages</c>).
    /// </summary>
    public const string PerMessageEffortBeta = "mid-conversation-output-config-2026-07-01";

    public const string ToolCallNudge =
        "Your last reply was plain text with no `execute_batch` call, so nothing ran. Call `execute_batch` now: continue with actions, or set more_steps:false and put the message for the user in `say`.";

    public const string CutOffNote =
        "Your last reply was longer than one reply can be. It was cut off, and nothing after the cut was done. Reply again and keep it short. Write a long text or script in parts, one in each reply.";

    public const string UnansweredNote =
        "NOT DONE YET: the user asked something and has heard no answer. Words from an earlier reply were not shown to them. Give the answer in `say`. If the screen shows it, or there is nothing to tell, reply more_steps:false with no actions.";

    public const string NoStepsNote =
        "Your last reply had a `plan` and no steps in `actions`, so nothing has been done. Send the steps now, or tell the user in `say` why there is nothing to do.";

    private static readonly string[] RejectForcedToolFamilies =
    [
        "sonnet-5-5", "sonnet-5.5", "sonnet-5-6", "sonnet-5.6",
        "opus-5-5", "opus-5.5", "opus-5-6", "opus-5.6",
        "fable-5-1", "fable-5.1", "fable-5-2", "fable-5.2",
        "mythos-5-1", "mythos-5.1", "mythos-5-2", "mythos-5.2"
    ];

    private static readonly string[] PerMessageEffortFamilies =
    [
        "haiku-5-5", "haiku-5.5",
        "sonnet-5-5", "sonnet-5.5", "sonnet-5-6", "sonnet-5.6",
        "opus-5-5", "opus-5.5", "opus-5-6", "opus-5.6",
        "fable-5-1", "fable-5.1", "fable-5-2", "fable-5.2",
        "mythos-5-1", "mythos-5.1", "mythos-5-2", "mythos-5.2"
    ];

    private static readonly string[] EffortOrder = ["low", "medium", "high", "xhigh", "max"];

    /// <summary>
    /// Models documented to return HTTP 400 for <c>tool_choice</c> of type <c>tool</c> or <c>any</c>.
    /// </summary>
    public static bool RejectsForcedToolChoice(string? modelId)
    {
        var m = (modelId ?? string.Empty).Trim().ToLowerInvariant();
        foreach (var fam in RejectForcedToolFamilies)
        {
            if (m.Contains(fam, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Models documented to accept a per-message <c>output_config.effort</c>.
    /// </summary>
    public static bool SupportsPerMessageEffort(string? modelId)
    {
        var m = (modelId ?? string.Empty).Trim().ToLowerInvariant();
        foreach (var fam in PerMessageEffortFamilies)
        {
            if (m.Contains(fam, StringComparison.Ordinal))
                return true;
        }
        // Claude Opus 5 (Opus 5.5 and 5.6 are handled above; 4.x models do not support it).
        return m.EndsWith("opus-5", StringComparison.Ordinal);
    }

    public static int EffortRank(string? token)
    {
        var low = (token ?? string.Empty).Trim().ToLowerInvariant();
        for (int i = 0; i < EffortOrder.Length; i++)
        {
            if (EffortOrder[i] == low)
                return i;
        }
        return 0;
    }

    [GeneratedRegex(@"(?:haiku|sonnet|opus|fable|mythos)-(\d{1,2})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex Generation();

    /// <summary>
    /// Claude 5 and later think for a moment when they want to, unless a tool call is forced on them. At low effort that
    /// takes a second for each reply. It is worth it: the task needs fewer looks, and is done right more often.
    /// </summary>
    public static bool ThinksByItself(string? modelId) => Generation().Match(modelId ?? string.Empty) is { Success: true } m && int.Parse(m.Groups[1].ValueSpan) >= 5;

    /// <summary>
    /// Whether the model is to act at once, without a thought first. On Fast that starts a second and a half sooner. A short
    /// request is as often done right that way (149 runs: 139 against 141), while of the long ones, with several wishes or a
    /// story around them, a third more come out right after a thought (24 of 47 against 32). A short one that still goes on
    /// after some looks was not that simple either.
    /// </summary>
    /// <param name="request">All that the user has said for this task.</param>
    public static bool ActsAtOnce(string? request, int look) => look <= PlainLooks && Vision.OnScreenLabelSearch.WordCount(request) <= PlainWords;

    public const int PlainWords = 25;
    public const int PlainLooks = 4;

    /// <summary>
    /// Effort levels where a forced tool call would throw away thinking the user asked for (Medium and up).
    /// </summary>
    public static bool EffortAllowsThinking(string? token) =>
        EffortRank(token) >= EffortRank("medium");

    /// <summary>
    /// Whether the request should use <c>tool_choice: auto</c> instead of a forced <c>execute_batch</c> call.
    /// </summary>
    public static bool ShouldUseAutoToolChoice(
        string? modelId,
        string? effectiveEffortToken,
        bool forcedAuto = false,
        bool serverWebSearch = false,
        bool actsAtOnce = false) =>
        forcedAuto
        || serverWebSearch
        || RejectsForcedToolChoice(modelId)
        || (ThinksByItself(modelId) && !actsAtOnce)
        || EffortAllowsThinking(effectiveEffortToken);

    /// <summary>
    /// <c>max_tokens</c> for one Anthropic request. Thinking counts toward the limit, so a turn where thinking
    /// can run gets room for it; a forced-tool turn never thinks, and only a long text or script needs its room.
    /// </summary>
    public static int AnthropicMaxTokens(string? effort, bool thinkingPossible)
    {
        if (!thinkingPossible) return 4096;
        return EffortRank(effort) switch
        {
            0 or 1 => 8192,
            2 => 16384,
            _ => 32000
        };
    }

    /// <summary>
    /// The effort level a reply to the last message would run at: the latest marker, or the top-level value.
    /// </summary>
    public static string EffortInEffect(IReadOnlyList<ConversationMessage> messages, string baseEffort)
    {
        if (messages is not null)
        {
            for (int i = messages.Count - 1; i >= 0; i--)
            {
                var msg = messages[i];
                if (msg.Role == ConversationRole.User && !string.IsNullOrEmpty(msg.EffortMarker))
                    return msg.EffortMarker;
            }
        }
        return baseEffort;
    }

    /// <summary>
    /// Marks the last user message so the reply to it runs at <paramref name="desired"/>, or clears its marker
    /// when the level already in effect matches. Earlier messages are never touched so the cached prefix stays identical.
    /// Returns true when a marker was set.
    /// </summary>
    public static bool ApplyEffortMarker(
        IList<ConversationMessage> messages,
        string baseEffort,
        string desired)
    {
        if (messages is null || messages.Count == 0)
            return false;

        int lastIdx = messages.Count - 1;
        if (messages[lastIdx].Role != ConversationRole.User)
            return false;

        string before = baseEffort;
        for (int i = lastIdx - 1; i >= 0; i--)
        {
            var msg = messages[i];
            if (msg.Role == ConversationRole.User && !string.IsNullOrEmpty(msg.EffortMarker))
            {
                before = msg.EffortMarker;
                break;
            }
        }

        if (string.Equals(before, desired, StringComparison.Ordinal))
        {
            messages[lastIdx].EffortMarker = null;
            return false;
        }

        messages[lastIdx].EffortMarker = desired;
        return true;
    }

    /// <summary>
    /// A reply with no tool call can be a real final answer or a preamble the model forgot to follow with a call.
    /// Mid-task it gets one nudge to call the tool before it is accepted as the final reply.
    /// </summary>
    public static bool ShouldNudgeForToolCall(bool repliedWithoutTool, int turn, int nudgesSoFar) =>
        repliedWithoutTool && turn >= 2 && nudgesSoFar < 1;

    /// <summary>The user's setting, and at least a thought when something went wrong.</summary>
    public static ReasoningEffortLevel ResolveTurnEffort(ReasoningEffortLevel configured, bool hadTrouble) =>
        hadTrouble && configured < ReasoningEffortLevel.Medium ? ReasoningEffortLevel.Medium : configured;

    /// <summary>Whether trouble makes the model think harder than the user's setting says. Only then the bar says so.</summary>
    public static bool ThinksHarderInTrouble(ReasoningEffortLevel configured) => ResolveTurnEffort(configured, hadTrouble: true) != configured;
}
