using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class AgentCoreReasoningTests
{
    [Test]
    public void ModelCapabilitiesAndEffortRules_MatchClaude5AndLegacyFamilies()
    {
        Assert.That(TurnReasoningPolicy.RejectsForcedToolChoice("claude-sonnet-5-5-20260701"), Is.True);
        Assert.That(TurnReasoningPolicy.RejectsForcedToolChoice("claude-opus-5.5"), Is.True);
        Assert.That(TurnReasoningPolicy.RejectsForcedToolChoice("claude-sonnet-4-6"), Is.False);

        Assert.That(TurnReasoningPolicy.SupportsPerMessageEffort("claude-haiku-5-5"), Is.True);
        Assert.That(TurnReasoningPolicy.SupportsPerMessageEffort("claude-sonnet-5-5"), Is.True);
        Assert.That(TurnReasoningPolicy.SupportsPerMessageEffort("claude-opus-5"), Is.True);
        Assert.That(TurnReasoningPolicy.SupportsPerMessageEffort("claude-opus-4-6"), Is.False);

        Assert.That(TurnReasoningPolicy.EffortRank("low"), Is.EqualTo(0));
        Assert.That(TurnReasoningPolicy.EffortRank("medium"), Is.EqualTo(1));
        Assert.That(TurnReasoningPolicy.EffortRank("high"), Is.EqualTo(2));
        Assert.That(TurnReasoningPolicy.EffortRank("xhigh"), Is.EqualTo(3));
        Assert.That(TurnReasoningPolicy.EffortRank("max"), Is.EqualTo(4));

        Assert.That(TurnReasoningPolicy.EffortAllowsThinking("low"), Is.False);
        Assert.That(TurnReasoningPolicy.EffortAllowsThinking("medium"), Is.True);
        Assert.That(TurnReasoningPolicy.EffortAllowsThinking("high"), Is.True);

        Assert.That(TurnReasoningPolicy.ShouldUseAutoToolChoice("claude-sonnet-4-6", "low"), Is.False);
        Assert.That(TurnReasoningPolicy.ShouldUseAutoToolChoice("claude-sonnet-4-6", "medium"), Is.True);
        Assert.That(TurnReasoningPolicy.ShouldUseAutoToolChoice("claude-sonnet-5-5", "low"), Is.True);
        Assert.That(TurnReasoningPolicy.ShouldUseAutoToolChoice("claude-haiku-5-5", "low"), Is.True, "Fast may think too, for a moment");
        Assert.That(TurnReasoningPolicy.ShouldUseAutoToolChoice("claude-sonnet-4-6", "low", serverWebSearch: true), Is.True);
        Assert.That(TurnReasoningPolicy.ShouldUseAutoToolChoice("claude-sonnet-4-6", "low", forcedAuto: true), Is.True);
    }

    [TestCase("claude-haiku-5-5", true)]
    [TestCase("anthropic/claude-haiku-5.5", true)]
    [TestCase("claude-sonnet-5-20260630", true)]
    [TestCase("claude-opus-6", true)]
    [TestCase("claude-haiku-4-5-20251001", false)]
    [TestCase("claude-opus-4-8", false)]
    [TestCase("claude-3-5-haiku-20241022", false)]
    [TestCase("deepseek/deepseek-v4.1-flash", false)]
    [TestCase(null, false)]
    public void WhichModelsThinkByThemselves(string? model, bool thinks) => Assert.That(TurnReasoningPolicy.ThinksByItself(model), Is.EqualTo(thinks));

    /// <summary>On Fast a short request is acted on at once, and a long one may be thought about first.</summary>
    [TestCase("play the next song", 1, true)]
    [TestCase("Create a Pivot Table in a new sheet (Sheet2) to count how many times each \"Invoice No.\" appears.", 1, true)]
    [TestCase("play the next song", 5, false, Description = "it goes on for too long to be that simple")]
    [TestCase("Set the background color to yellow for any slide that contains one or more images of real people, and set the title of such a slide to blue and make it larger.", 1, false)]
    [TestCase("\u8bf7\u5e2e\u6211\u628a\u4eca\u5929\u4e0b\u5348\u4e09\u70b9\u7684\u4f1a\u8bae\u6539\u5230\u660e\u5929\u4e0a\u5348\u5341\u70b9", 1, true, Description = "a script without spaces")]
    [TestCase(null, 1, true)]
    public void WhatIsActedOnAtOnce(string? request, int look, bool atOnce) => Assert.That(TurnReasoningPolicy.ActsAtOnce(request, look), Is.EqualTo(atOnce));

    [TestCase("claude-haiku-5-5", "low", true, "tool", 4096)]
    [TestCase("claude-haiku-5-5", "low", false, "auto", 8192)]
    [TestCase("claude-haiku-5-5", "medium", true, "auto", 8192, Description = "Balanced, and Fast after something went wrong")]
    [TestCase("claude-sonnet-5-6", "low", true, "auto", 8192, Description = "takes no forced call")]
    public void ActingAtOnce_IsAForcedCall(string model, string effort, bool atOnce, string choice, int room)
    {
        var body = AnthropicClient.BuildRequestNode(
            new LLMRequestPayload("SYS", [new(ConversationRole.User, "USER COMMAND: open the calendar")], model, "sk-ant-test", ModelTier.Fast, ReasoningEffortLevel.Lowest, ActsAtOnce: atOnce),
            new AnthropicClient.RequestOptions(EffortOverride: effort), stream: true);
        Assert.That(body["tool_choice"]!["type"]!.GetValue<string>(), Is.EqualTo(choice));
        Assert.That(body["max_tokens"]!.GetValue<int>(), Is.EqualTo(room));
    }

    /// <summary>
    /// The policy and the request builder must agree for every model: a model that rejects a forced tool call
    /// gets <c>auto</c> in the body, and one that takes effort per message gets the marker.
    /// </summary>
    [TestCase("claude-sonnet-5-6", true, true)]
    [TestCase("claude-sonnet-5-6-20260915", true, true)]
    [TestCase("anthropic/claude-sonnet-5.6", true, true)]
    [TestCase("claude-opus-5-6", true, true)]
    [TestCase("anthropic/claude-opus-5.6", true, true)]
    [TestCase("claude-sonnet-5-5", true, true)]
    [TestCase("claude-opus-5-5", true, true)]
    [TestCase("claude-fable-5-2", true, true)]
    [TestCase("claude-mythos-5-1", true, true)]
    [TestCase("claude-haiku-5-5", false, true)]
    [TestCase("claude-opus-5", false, true)]
    [TestCase("claude-sonnet-4-6", false, false)]
    [TestCase("claude-opus-4-8", false, false)]
    public void ForcedToolAndPerMessageEffort_ReachTheRequestForEachModel(string model, bool rejectsForced, bool perMessage)
    {
        Assert.That(TurnReasoningPolicy.RejectsForcedToolChoice(model), Is.EqualTo(rejectsForced), "policy, forced tool");
        Assert.That(AnthropicClient.ModelRejectsForcedToolChoice(model), Is.EqualTo(rejectsForced), "client, forced tool");
        Assert.That(TurnReasoningPolicy.SupportsPerMessageEffort(model), Is.EqualTo(perMessage), "policy, effort");
        Assert.That(AnthropicClient.SupportsPerMessageEffort(model), Is.EqualTo(perMessage), "client, effort");

        var messages = new List<ConversationMessage>
        {
            new(ConversationRole.User, "USER COMMAND: open the calendar"),
            new(ConversationRole.Assistant, "Ran: open_app Calendar"),
            new(ConversationRole.User, "OBSERVATION AFTER TURN 1:")
        };
        var routine = AnthropicClient.BuildRequestNode(
            new LLMRequestPayload("SYS", messages, model, "sk-ant-test", ModelTier.Fast, ReasoningEffortLevel.Lowest),
            new AnthropicClient.RequestOptions(EffortOverride: "low"), stream: false);
        Assert.That(routine["tool_choice"]!["type"]!.GetValue<string>(), Is.EqualTo(rejectsForced || TurnReasoningPolicy.ThinksByItself(model) ? "auto" : "tool"));

        messages[2].EffortMarker = "high";
        var harder = AnthropicClient.BuildRequestNode(
            new LLMRequestPayload("SYS", messages, model, "sk-ant-test", ModelTier.Fast, ReasoningEffortLevel.Lowest),
            new AnthropicClient.RequestOptions(), stream: false);
        bool sentMarker = harder["messages"]!.AsArray().Any(m => m!["role"]!.GetValue<string>() == "system");
        Assert.That(sentMarker, Is.EqualTo(perMessage));
    }

    [Test]
    public void AnthropicMaxTokens_ScalesForThinkingBudgets()
    {
        Assert.That(TurnReasoningPolicy.AnthropicMaxTokens("low", thinkingPossible: false), Is.EqualTo(4096));
        Assert.That(TurnReasoningPolicy.AnthropicMaxTokens("high", thinkingPossible: false), Is.EqualTo(4096));

        Assert.That(TurnReasoningPolicy.AnthropicMaxTokens("low", thinkingPossible: true), Is.EqualTo(8192));
        Assert.That(TurnReasoningPolicy.AnthropicMaxTokens("medium", thinkingPossible: true), Is.EqualTo(8192));
        Assert.That(TurnReasoningPolicy.AnthropicMaxTokens("high", thinkingPossible: true), Is.EqualTo(16384));
        Assert.That(TurnReasoningPolicy.AnthropicMaxTokens("max", thinkingPossible: true), Is.EqualTo(32000));
    }

    [Test]
    public void ApplyEffortMarker_PreservesPrefixCacheAndTracksEffectiveEffort()
    {
        var messages = new List<ConversationMessage>
        {
            new(ConversationRole.User, "USER COMMAND: Open Excel"),
            new(ConversationRole.Assistant, "Ran: open_app Excel"),
            new(ConversationRole.User, "OBSERVATION AFTER TURN 1:")
        };

        // Matches baseEffort ("low"): no marker needed.
        Assert.That(TurnReasoningPolicy.ApplyEffortMarker(messages, baseEffort: "low", desired: "low"), Is.False);
        Assert.That(messages[2].EffortMarker, Is.Null);
        Assert.That(TurnReasoningPolicy.EffortInEffect(messages, "low"), Is.EqualTo("low"));

        // Bump to "high" marks ONLY the last user message.
        Assert.That(TurnReasoningPolicy.ApplyEffortMarker(messages, baseEffort: "low", desired: "high"), Is.True);
        Assert.That(messages[0].EffortMarker, Is.Null);
        Assert.That(messages[2].EffortMarker, Is.EqualTo("high"));
        Assert.That(TurnReasoningPolicy.EffortInEffect(messages, "low"), Is.EqualTo("high"));

        // Later turn staying at "high" adds no redundant marker and never alters earlier messages.
        messages.Add(new ConversationMessage(ConversationRole.Assistant, "Ran: click"));
        messages.Add(new ConversationMessage(ConversationRole.User, "OBSERVATION AFTER TURN 2:"));
        Assert.That(TurnReasoningPolicy.ApplyEffortMarker(messages, baseEffort: "low", desired: "high"), Is.False);
        Assert.That(messages[2].EffortMarker, Is.EqualTo("high"));
        Assert.That(messages[4].EffortMarker, Is.Null);
        Assert.That(TurnReasoningPolicy.EffortInEffect(messages, "low"), Is.EqualTo("high"));

        // Stepping back down to "low" sets marker on the newest user message only.
        Assert.That(TurnReasoningPolicy.ApplyEffortMarker(messages, baseEffort: "low", desired: "low"), Is.True);
        Assert.That(messages[2].EffortMarker, Is.EqualTo("high"));
        Assert.That(messages[4].EffortMarker, Is.EqualTo("low"));
        Assert.That(TurnReasoningPolicy.EffortInEffect(messages, "low"), Is.EqualTo("low"));
    }

    [Test]
    public void NudgeAndResolveTurnEffort_BehaveCorrectly()
    {
        Assert.That(TurnReasoningPolicy.ShouldNudgeForToolCall(repliedWithoutTool: true, turn: 1, nudgesSoFar: 0), Is.False);
        Assert.That(TurnReasoningPolicy.ShouldNudgeForToolCall(repliedWithoutTool: true, turn: 2, nudgesSoFar: 0), Is.True);
        Assert.That(TurnReasoningPolicy.ShouldNudgeForToolCall(repliedWithoutTool: true, turn: 2, nudgesSoFar: 1), Is.False);
        Assert.That(TurnReasoningPolicy.ShouldNudgeForToolCall(repliedWithoutTool: false, turn: 3, nudgesSoFar: 0), Is.False);

        Assert.That(TurnReasoningPolicy.ResolveTurnEffort(ReasoningEffortLevel.Low, hadTrouble: false), Is.EqualTo(ReasoningEffortLevel.Low));
        Assert.That(TurnReasoningPolicy.ResolveTurnEffort(ReasoningEffortLevel.Low, hadTrouble: true), Is.EqualTo(ReasoningEffortLevel.Medium));
        Assert.That(TurnReasoningPolicy.ResolveTurnEffort(ReasoningEffortLevel.High, hadTrouble: false), Is.EqualTo(ReasoningEffortLevel.High));
        Assert.That(TurnReasoningPolicy.ResolveTurnEffort(ReasoningEffortLevel.High, hadTrouble: true), Is.EqualTo(ReasoningEffortLevel.High));
    }
}
