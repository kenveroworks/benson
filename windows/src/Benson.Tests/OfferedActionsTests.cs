using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Models;
using Benson.Core.Networking;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>What is switched off is not offered to the model.</summary>
[TestFixture]
public sealed class OfferedActionsTests
{
    private static JsonNode Fields(IReadOnlySet<string>? off) =>
        JarvisPrompts.GetExecuteBatchSchemaNode(off)["properties"]!["actions"]!["items"]!["properties"]!;

    private static List<string> Ops(IReadOnlySet<string>? off) => [.. Fields(off)["op"]!["enum"]!.AsArray().Select(op => (string)op!)];

    [Test]
    public void WhatIsSwitchedOffIsNotMentionedAnywhere()
    {
        var off = OfferedActions.SwitchedOff(commandsAreOn: false, browserScriptsAreOn: false);
        Assert.That(off, Is.EquivalentTo(new[] { "shell", "applescript", "cdp_eval" }));
        // As it is written in the model's request, without the escapes JSON puts around the marks.
        string text = JarvisPrompts.GetExecuteBatchSchemaNode(off).ToJsonString(LlmNetworking.JsonOptions);
        foreach (string word in new[] { "cdp_eval", "applescript", "`shell`", "\"shell\"", "\"script\"", "\"command\":", "``", "For , " })
            Assert.That(text, Does.Not.Contain(word));
        Assert.That(() => JsonDocument.Parse(text).Dispose(), Throws.Nothing);
        Assert.That((string)Fields(off)["label"]!["description"]!, Does.StartWith("The name of the button or action"));
        Assert.That((string)Fields(off)["at"]!["description"]!, Does.EndWith("Whatever the user wants later goes there."));
        Assert.That(Ops(off), Does.Contain("press").And.Contain("type_text"));
    }

    [Test]
    public void OnlyWhatIsOffIsLeftOut()
    {
        var off = OfferedActions.SwitchedOff(commandsAreOn: true, browserScriptsAreOn: false);
        Assert.That(off, Is.EquivalentTo(new[] { "cdp_eval" }));
        Assert.That(Ops(off), Is.EqualTo(Ops(null).Where(op => op != "cdp_eval")));
        var fields = Fields(off);
        Assert.That(fields["script"], Is.Not.Null);
        Assert.That(fields["command"], Is.Not.Null);
        Assert.That((string)fields["op"]!["description"]!, Does.Contain("`applescript` and `shell` are only for what that cannot do"));
        Assert.That((string)fields["label"]!["description"]!, Does.StartWith("For `shell` and `applescript`, always: what it does"));
    }

    [Test]
    public void EverythingOnIsTheWholeSchema_AndItStaysTheSame()
    {
        Assert.That(OfferedActions.SwitchedOff(commandsAreOn: true, browserScriptsAreOn: true), Is.Empty);
        string whole = JarvisPrompts.GetExecuteBatchSchemaNode().ToJsonString();
        Assert.That((string)Fields(null)["op"]!["description"]!, Does.Contain(OfferedActions.ScriptNote(new HashSet<string>())));
        Assert.That((string)Fields(null)["label"]!["description"]!, Does.StartWith(OfferedActions.LabelNote(new HashSet<string>())));
        Assert.That((string)Fields(null)["at"]!["description"]!, Does.Contain(OfferedActions.LaterNote(new HashSet<string>())));
        string Without() => JarvisPrompts.GetExecuteBatchSchemaNode(new HashSet<string> { "cdp_eval" }).ToJsonString();
        Assert.That(Without(), Is.EqualTo(Without()).And.Length.LessThan(whole.Length));
        Assert.That(JarvisPrompts.GetExecuteBatchSchemaNode().ToJsonString(), Is.EqualTo(whole), "leaving something out changes only the copy");
    }

    [Test]
    public void WithoutSkillsNothingIsSaidAboutSavingOne()
    {
        var off = OfferedActions.SwitchedOff(commandsAreOn: true, browserScriptsAreOn: true, skillsAreOn: false);
        Assert.That(off, Is.EquivalentTo(new[] { "save_skill" }));
        string text = JarvisPrompts.GetExecuteBatchSchemaNode(off).ToJsonString(LlmNetworking.JsonOptions);
        Assert.That(text, Does.Not.Contain("save_skill").And.Not.Contain("arguments_json"));
        Assert.That(Ops(null), Does.Contain("save_skill"));
        Assert.That(Fields(null)["arguments_json"], Is.Not.Null);
    }

    [Test]
    public void EveryProviderIsToldTheSame()
    {
        var payload = new LLMRequestPayload("SYS", [new(ConversationRole.User, "hi")], "claude-haiku-5-5", "sk-ant-test", ModelTier.Fast, ReasoningEffortLevel.Lowest,
            SwitchedOff: OfferedActions.SwitchedOff(commandsAreOn: false, browserScriptsAreOn: false));
        foreach (string request in new[] { AnthropicClient.BuildRequestJson(payload), OpenAIClient.BuildRequestJson(payload), CustomOpenAIClient.BuildRequestJson(payload) })
        {
            Assert.That(request, Does.Contain("replace_selection"));
            Assert.That(request, Does.Not.Contain("cdp_eval"));
        }
    }
}
