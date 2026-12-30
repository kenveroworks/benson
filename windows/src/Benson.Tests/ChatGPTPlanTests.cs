using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Running on a ChatGPT plan: the models and efforts, the shape of a request, and what a refusal means.</summary>
[TestFixture]
public sealed class ChatGPTPlanTests
{
    private static readonly string[] LunaEfforts = ["none", "low", "medium", "high"];
    private static readonly string[] SolEfforts = ["low", "medium", "high", "xhigh", "max"];
    private string _path = string.Empty;

    [SetUp] public void SetUp() => _path = Path.Combine(Path.GetTempPath(), $"benson-plan-{Guid.NewGuid():N}.json");
    [TearDown] public void TearDown() => File.Delete(_path);

    private AppState State(ISecretStore? secrets = null) => new(secrets ?? new InMemorySecretStore(), settingsPath: _path, eventsLogPath: _path + ".log");

    // ---------------- models ----------------

    [Test]
    public void TheCatalogKeepsWhatBensonCanUse()
    {
        var models = ChatGPTPlanCatalog.Parse("""
            {"models":[
              {"slug":"gpt-6.2-sol","display_name":"GPT-6.2 Sol","visibility":"list","supported_in_api":true,"input_modalities":["text","image"],
               "supported_reasoning_levels":[{"effort":"low"},{"effort":"xhigh"}],"service_tiers":[{"id":"priority","name":"Fast"}]},
              {"slug":"gpt-6-luna","display_name":"","visibility":"list"},
              {"slug":"hidden","display_name":"Hidden","visibility":"hide"},
              {"slug":"text-only","display_name":"Text","visibility":"list","input_modalities":["text"]},
              {"slug":"app-only","display_name":"App","visibility":"list","supported_in_api":false},
              {"display_name":"Nameless","visibility":"list"}
            ]}
            """);
        Assert.That(models, Is.EqualTo(new[]
        {
            new ChatGPTPlanModel("gpt-6.2-sol", "GPT-6.2 Sol", ["low", "xhigh"], OffersFastMode: true),
            new ChatGPTPlanModel("gpt-6-luna", "GPT-6 Luna")
        }));
        Assert.That(ChatGPTPlanCatalog.Parse("nonsense"), Is.Empty);
    }

    [Test]
    public void SelectionFallsBackToAModelTheAccountHas()
    {
        ChatGPTPlanModel[] models = [new("gpt-6.2-sol", "a"), new("gpt-6-luna", "b")];
        Assert.That(ChatGPTPlanCatalog.Selection("gpt-6.2-sol", models), Is.EqualTo("gpt-6.2-sol"));
        Assert.That(ChatGPTPlanCatalog.Selection("gone", models), Is.EqualTo("gpt-6-luna"));
        Assert.That(ChatGPTPlanCatalog.Selection("gone", models[..1]), Is.EqualTo("gpt-6.2-sol"));
        Assert.That(ChatGPTPlanCatalog.Selection("kept", []), Is.EqualTo("kept"), "nothing is known yet, so nothing is changed");
        Assert.That(ChatGPTPlanCatalog.Selection(string.Empty, []), Is.EqualTo(ChatGPTPlanCatalog.PreferredModelId));
    }

    [Test]
    public void TheLastListAndTheChoiceAreKept()
    {
        ChatGPTPlanModel[] models = [new("m", "M", ["low"], OffersFastMode: true)];
        var state = State();
        state.TakeChatGPTModels(models);
        state.ChatGPTFastMode = true;
        var next = State();
        Assert.That(next.ChatGPTModels, Is.EqualTo(models));
        Assert.That((next.ChatGPTModelId, next.ChatGPTFastMode), Is.EqualTo(("m", true)), "the account has no other");
        next.TakeChatGPTModels([]);
        Assert.That(State().ChatGPTModels, Is.Empty);
        Assert.That(File.ReadAllText(_path), Does.Not.Contain("Token"), "tokens go to the secret store alone");
    }

    // ---------------- effort ----------------

    [Test]
    public void BensonsLevelsMapToWhatTheModelTakes()
    {
        static string[] Values(params string[] offered) =>
            [.. Enum.GetValues<ReasoningEffortLevel>().Select(level => ChatGPTEffort.Value(level, offered, "gpt-6-luna"))];
        Assert.That(Values(LunaEfforts), Is.EqualTo(new[] { "none", "low", "medium", "high", "high" }));
        Assert.That(Values(SolEfforts), Is.EqualTo(new[] { "low", "low", "medium", "high", "high" }), "never the ones that think for minutes");
        Assert.That(Values("medium"), Is.EqualTo(new[] { "medium", "medium", "medium", "medium", "medium" }));
        Assert.That(Values("low", "high"), Is.EqualTo(new[] { "low", "low", "low", "high", "high" }), "rather lower than higher");
        Assert.That(Values(), Is.EqualTo(new[] { "none", "low", "medium", "high", "high" }), "as with an OpenAI key");
        Assert.That(Values("low", "surprise")[^1], Is.EqualTo("low"), "a name Benson does not know is not used");
    }

    [Test]
    public void FastModeIsOnlyForAModelThatHasIt()
    {
        var state = State();
        state.TakeChatGPTModels([new("sol", "Sol", SolEfforts, OffersFastMode: true), new("luna", "Luna", LunaEfforts)]);
        state.ChatGPTModelId = "sol";
        state.ChatGPTFastMode = true;
        Assert.That(state.ChatGPTPlanOptions.FastMode, Is.True);
        state.ChatGPTModelId = "luna";
        Assert.That(state.ChatGPTPlanOptions.FastMode, Is.False, "Luna has no fast mode");
    }

    // ---------------- one OpenAI ----------------

    /// <summary>OpenAI stands in a list of providers once, and comes back the way it was used last.</summary>
    [Test]
    public void OpenAIIsPickedOnceAndComesBackAsItWasUsed()
    {
        Assert.That(Enum.GetValues<LLMProviderChoice>().Where(static c => c.Listed() == LLMProviderChoice.OpenAI), Is.EqualTo(new[] { LLMProviderChoice.OpenAI, LLMProviderChoice.ChatGPT }));
        foreach (var (plan, saved, meant) in ((bool, bool, LLMProviderChoice)[])
            [(false, false, LLMProviderChoice.OpenAI), (true, false, LLMProviderChoice.ChatGPT), (false, true, LLMProviderChoice.OpenAI), (true, true, LLMProviderChoice.OpenAI)])
        {
            File.Delete(_path);
            var secrets = new InMemorySecretStore();
            if (plan) secrets.Save("{}", SecretAccount.ChatGPT);
            if (saved) secrets.Save("test-key", SecretAccount.OpenAI);
            var state = State(secrets);
            state.PickProvider(LLMProviderChoice.OpenAI);
            Assert.That(state.ProviderChoice, Is.EqualTo(meant), $"never used: sign-in {plan}, key {saved}");
        }
        foreach (var used in (LLMProviderChoice[])[LLMProviderChoice.ChatGPT, LLMProviderChoice.OpenAI])
        {
            var state = State();
            state.ProviderChoice = used;
            state.PickProvider(LLMProviderChoice.Anthropic);
            Assert.That(state.ProviderChoice, Is.EqualTo(LLMProviderChoice.Anthropic));
            state.PickProvider(LLMProviderChoice.OpenAI);
            Assert.That(state.ProviderChoice, Is.EqualTo(used));
        }
    }

    [Test]
    public void SetupKnowsWhetherThePlanCanBeUsed()
    {
        var secrets = new InMemorySecretStore();
        secrets.Save("test-key", SecretAccount.OpenAI);
        var state = State(secrets);
        state.ProviderChoice = LLMProviderChoice.ChatGPT;
        Assert.That(state.HasUsablePrimaryProvider, Is.False, "a key is no plan");
        secrets.Save("{}", SecretAccount.ChatGPT);
        state.RefreshSecretStatus();
        Assert.That(state.HasUsablePrimaryProvider, Is.True);
        foreach (bool isSignedIn in (bool[])[true, false])
        {
            Assert.That(DiagnosticsReport.ProviderReadinessSummary(LLMProviderChoice.ChatGPT, true, true, true, true, null, null, null, hasChatGPTSignIn: isSignedIn), Is.EqualTo(isSignedIn ? "ready" : "not signed in"));
            Assert.That(DiagnosticsReport.NeedsSetup(LLMProviderChoice.ChatGPT, true, true, true, true, null, null, hasChatGPTSignIn: isSignedIn), Is.EqualTo(!isSignedIn));
        }
        Assert.That(CoreEnumExtensions.FromWireValue("chatgpt"), Is.EqualTo(LLMProviderChoice.ChatGPT));
        Assert.That(LLMProviderChoice.ChatGPT.ToWireValue(), Is.EqualTo("chatgpt"));
        Assert.That(AboutBenson.Computer("1", "Linux", LLMProviderChoice.ChatGPT, string.Empty), Does.EndWith("ChatGPT plan"));
    }

    // ---------------- request ----------------

    private static LLMRequestPayload Payload(params ConversationMessage[] messages) => new(
        "SYSTEM", messages.Length > 0 ? messages : [new ConversationMessage(ConversationRole.User, "open mail")],
        "gpt-6-luna", string.Empty, ModelTier.Vision, ReasoningEffortLevel.Medium);

    private static async Task<JsonObject> Body(ChatGPTPlanOptions options) =>
        JsonNode.Parse(await ChatGPTPlanRequest.Body(Payload(), options).Body.ReadAsStringAsync())!.AsObject();

    [Test]
    public async Task TheRequestHasTheShapeThePlanTakes()
    {
        var body = await Body(new ChatGPTPlanOptions(LunaEfforts, FastMode: true));
        Assert.That((bool)body["store"]!, Is.False);
        Assert.That((bool)body["stream"]!, Is.True);
        Assert.That((string)body["instructions"]!, Is.EqualTo("SYSTEM"));
        Assert.That((string)body["reasoning"]!["effort"]!, Is.EqualTo("medium"));
        Assert.That((string)body["service_tier"]!, Is.EqualTo("priority"));
        // Refused by this route ("Preview limitations").
        foreach (string field in (string[])["max_output_tokens", "temperature", "top_p", "truncation", "metadata", "user", "previous_response_id", "background"])
            Assert.That(body.ContainsKey(field), Is.False, field);
        var tools = body["tools"]!.AsArray();
        Assert.That(tools, Has.Count.EqualTo(1));
        Assert.That((string)tools[0]!["type"]!, Is.EqualTo("namespace"));
        Assert.That(tools[0]!["tools"]!.AsArray().Select(static t => (string)t!["name"]!), Is.EqualTo(new[] { "execute_batch" }));
        Assert.That(tools[0]!["tools"]![0]!["parameters"]!["properties"]!["actions"], Is.Not.Null);
        Assert.That((string)body["tool_choice"]!, Is.EqualTo("required"));
        Assert.That((await Body(new ChatGPTPlanOptions(LunaEfforts))).ContainsKey("service_tier"), Is.False);
    }

    [Test]
    public void OldPicturesGoWhenTheRequestIsTooLarge()
    {
        static ConversationMessage Shot(char letter) => new(ConversationRole.User, $"look {letter}", imageBase64: new string(letter, 300_000));
        static bool[] Kept(IReadOnlyList<ConversationMessage> messages) => [.. messages.Select(static m => m.HasImage)];
        Assert.That(Kept(ChatGPTPlanRequest.Body(Payload(Shot('a'), Shot('b')), new()).Messages), Is.EqualTo(new[] { true, true }));

        ConversationMessage[] five = [.. "abcde".Select(Shot)];
        var many = ChatGPTPlanRequest.Body(Payload(five), new());
        Assert.That(many.Bytes, Is.LessThanOrEqualTo(ChatGPTPlanRequest.MaxBodyBytes).And.GreaterThan(900_000));
        Assert.That(Kept(many.Messages), Is.EqualTo(new[] { false, false, true, true, true }), "the oldest go, and no more than needed");
        Assert.That(many.Messages.Select(static m => m.Text), Is.EqualTo(new[] { "look a", "look b", "look c", "look d", "look e" }), "what was said stays");
        Assert.That(Kept(five), Is.All.True, "the conversation itself keeps its pictures");

        var large = new ConversationMessage(ConversationRole.User, "now", imageBase64: new string('n', 800_000)) { CloseUpBase64 = new string('u', 400_000) };
        var newest = ChatGPTPlanRequest.Body(Payload(Shot('a'), large), new());
        Assert.That(Kept(newest.Messages), Is.EqualTo(new[] { false, true }), "the screen as it is now always goes along");
        Assert.That(newest.Messages[1].CloseUpBase64, Is.Null);
        Assert.That(large.CloseUpBase64, Is.Not.Null);
        Assert.That(newest.Bytes, Is.LessThanOrEqualTo(ChatGPTPlanRequest.MaxBodyBytes));
    }

    // ---------------- client ----------------

    private const string Answer = """
        data: {"type":"response.function_call_arguments.delta","item_id":"i","delta":"{\"say\":\"done\",\"actions\":[]}"}

        data: {"type":"response.completed","response":{"usage":{"input_tokens":15,"input_tokens_details":{"cached_tokens":5},"output_tokens":2}}}


        """;

    /// <summary>A plan whose model answers with <paramref name="reply"/> to a token. The tokens it was sent come along.</summary>
    private static (ChatGPTPlanClient Client, List<string> Tokens) Client(Func<string, (int, string)> reply, Action<HttpRequestMessage>? look = null)
    {
        var tokens = new List<string>();
        var http = new HttpClient(new ChatGPTServer((path, _, request) =>
        {
            Assert.That(path, Is.EqualTo("/v1/responses"));
            look?.Invoke(request);
            string token = request.Headers.Authorization!.Parameter!;
            tokens.Add(token);
            return reply(token);
        }));
        return (new ChatGPTPlanClient(new ChatGPTDesk(3_000).Session(), new ChatGPTPlanOptions(), new OpenAIClient(http)), tokens);
    }

    [Test]
    public async Task AnAnswerCostsNothing()
    {
        var (client, tokens) = Client(static _ => (200, Answer), static request =>
            Assert.That(request.Headers.GetValues("session-id"), Is.EqualTo(new[] { ChatGPTPlanRequest.SessionId })));
        var result = await client.ExecutePlanAsync(Payload());
        Assert.That(result.Plan.Say, Is.EqualTo("done"));
        Assert.That(result.Usage.EstimatedUsd, Is.Zero, "the plan has paid for it");
        Assert.That((result.Usage.InputTokens, result.Usage.CachedReadTokens, result.Usage.OutputTokens), Is.EqualTo((10, 5, 2)));
        Assert.That(tokens, Is.EqualTo(new[] { "a1" }));
    }

    private static async Task<ChatGPTPlanProblem?> Problem(Task<LLMResponseResult> asked)
    {
        try { await asked; }
        catch (ChatGPTPlanException ex) { return ex.Problem; }
        return null;
    }

    [Test]
    public async Task ARejectedTokenIsReplacedOnceAndTheRequestRepeated()
    {
        var (client, tokens) = Client(static token => token == "a2" ? (200, Answer) : (401, string.Empty));
        Assert.That((await client.ExecutePlanAsync(Payload())).Plan.Say, Is.EqualTo("done"));
        Assert.That(tokens, Is.EqualTo(new[] { "a1", "a2" }));

        var (refused, tries) = Client(static _ => (401, string.Empty));
        Assert.That(await Problem(refused.ExecutePlanAsync(Payload())), Is.EqualTo(ChatGPTPlanProblem.SignInNeeded));
        Assert.That(tries, Has.Count.EqualTo(2), "never in a loop");
    }

    /// <summary>The promise of this provider: a used-up plan stops, and never turns into spending on a key.</summary>
    [Test]
    public async Task AUsedUpPlanIsNotTriedAgainAndGoesNowhereElse()
    {
        var (client, tokens) = Client(static _ => (429, """{"error":{"code":"subscription_sharing_usage_limit_exceeded"}}"""));
        var resilient = new ResilientLlmClient(client, ChatGPTPlanClient.Label, sleeper: static (_, _) => throw new AssertionException("Nothing to wait for"));
        Assert.That(await Problem(resilient.ExecutePlanAsync(Payload())), Is.EqualTo(ChatGPTPlanProblem.LimitReached));
        Assert.That(tokens, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task AQuestionOnTheSideGoesThroughThePlanToo()
    {
        var route = new SideRequest.Route(SideRequest.Api.ChatGPTPlan, "gpt-6-luna", string.Empty, Plan: new ChatGPTDesk(3_000).Session());
        var asked = new SideRequest(route with { Key = "a1" }, "Say what it is.", "What is it?", [new SideRequest.Picture("Window", [1, 2, 3])]);
        using var request = asked.Request(out var url);
        Assert.That(url, Is.EqualTo(OpenAIClient.EndpointUri));
        Assert.That(request.Headers.Authorization!.Parameter, Is.EqualTo("a1"));
        Assert.That(request.Headers.Contains("session-id"), Is.True);
        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync())!.AsObject();
        Assert.That(body.ContainsKey("max_output_tokens"), Is.False);
        Assert.That((bool)body["stream"]!, Is.True);
        Assert.That((string)body["input"]![0]!["content"]![1]!["type"]!, Is.EqualTo("input_image"));
        var reply = asked.ReplyIn("event: x\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"A \"}\n\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"cat.\"}\n\ndata: [DONE]\n", url);
        Assert.That(reply, Is.EqualTo(new SideRequest.Reply("A cat.")), "and it costs nothing");
        var cutOff = asked.ReplyIn("data: {\"type\":\"response.output_text.delta\",\"delta\":\"<p>\"}\ndata: 1\ndata: {\"type\":\"response.incomplete\",\"response\":{\"status\":\"incomplete\"}}\n", url);
        Assert.That(cutOff, Is.EqualTo(new SideRequest.Reply("<p>", WasCutOff: true)), "half a mini app is none");
        Assert.That(SideRequest.Explain(new ChatGPTPlanException(ChatGPTPlanProblem.LimitReached)), Is.EqualTo("A ChatGPT usage limit was reached."));
        Assert.That(async () => await new SideRequest(route with { Plan = new ChatGPTDesk(null).Session() }, string.Empty, string.Empty, []).SendAsync(),
            Throws.InstanceOf<ChatGPTPlanException>(), "nobody is signed in, so nothing is sent");
    }

    // ---------------- refusals ----------------

    private static ChatGPTPlanProblem? Meaning(LLMClientException error) => (ChatGPTPlanException.Explained(error) as ChatGPTPlanException)?.Problem;
    private static string Refusal(string code) => $$$"""{"error":{"code":"{{{code}}}","message":"No."}}""";

    [Test]
    public void WhatARefusalMeans()
    {
        Assert.That(Meaning(LLMClientException.HttpError(429, Refusal("subscription_sharing_usage_limit_exceeded"))), Is.EqualTo(ChatGPTPlanProblem.LimitReached));
        Assert.That(Meaning(LLMClientException.HttpError(429, Refusal("subscription_sharing_workplace_individual_usage_limit_exceeded"))), Is.EqualTo(ChatGPTPlanProblem.LimitReached));
        Assert.That(Meaning(LLMClientException.ServerStreamError("subscription_sharing_usage_limit_exceeded", "No.")), Is.EqualTo(ChatGPTPlanProblem.LimitReached), "after the answer has begun");
        Assert.That(Meaning(LLMClientException.HttpError(403, Refusal("subscription_sharing_user_not_eligible"))), Is.EqualTo(ChatGPTPlanProblem.NotAllowed));
        Assert.That(Meaning(LLMClientException.HttpError(403, """{"detail":"chatpass_v2_scope_not_authorized for this client"}""")), Is.EqualTo(ChatGPTPlanProblem.NotAllowed));
        Assert.That(Meaning(LLMClientException.HttpError(403, """{"detail":"Region"}""")), Is.EqualTo(ChatGPTPlanProblem.NotAllowed));
        Assert.That(Meaning(LLMClientException.HttpError(401, string.Empty)), Is.EqualTo(ChatGPTPlanProblem.SignInNeeded));
        Assert.That(Meaning(LLMClientException.HttpError(429, "Too many requests")), Is.Null, "an ordinary rate limit passes");
        Assert.That(Meaning(LLMClientException.HttpError(500, string.Empty)), Is.Null);
        Assert.That(Meaning(LLMClientException.HttpError(400, Refusal("subscription_sharing_unsupported_capability"))), Is.Null);
    }

    [Test]
    public void OnlyAPassingProblemIsTriedAgain()
    {
        static bool IsRetried(LLMClientException error) => LlmRetryPolicy.IsTransient(ChatGPTPlanException.Explained(error));
        Assert.That(IsRetried(LLMClientException.HttpError(503, Refusal("subscription_sharing_usage_unavailable"))), Is.True);
        Assert.That(IsRetried(LLMClientException.ServerStreamError("subscription_sharing_user_unavailable", string.Empty)), Is.True);
        Assert.That(IsRetried(LLMClientException.HttpError(503, """{"detail":"Direct routing is unavailable"}""")), Is.True);
        Assert.That(IsRetried(LLMClientException.HttpError(429, "subscription_sharing_usage_limit_exceeded")), Is.False);
        Assert.That(IsRetried(LLMClientException.HttpError(400, "subscription_sharing_unsupported_capability")), Is.False);
        Assert.That(IsRetried(LLMClientException.HttpError(403, string.Empty)), Is.False);
    }

    /// <summary>The code has to get through the shared stream reader, which gives other codes a common name.</summary>
    [Test]
    public async Task PlanCodesSurviveTheStreamAndTheScrubbing()
    {
        var (client, _) = Client(static _ => (200,
            "data: {\"type\":\"response.failed\",\"response\":{\"error\":{\"code\":\"subscription_sharing_usage_limit_exceeded\",\"message\":\"Limit\"}}}\n\n"));
        Assert.That(await Problem(client.ExecutePlanAsync(Payload())), Is.EqualTo(ChatGPTPlanProblem.LimitReached));
        string scrubbed = LlmNetworking.ScrubErrorBody(Refusal("subscription_sharing_usage_limit_exceeded"), "a1");
        Assert.That(Meaning(LLMClientException.HttpError(429, scrubbed)), Is.EqualTo(ChatGPTPlanProblem.LimitReached));
    }

    [Test]
    public void MessagesOfferTheRightNextStep()
    {
        static FriendlyError Friendly(ChatGPTPlanProblem problem) =>
            ErrorPresenter.Present(LlmErrorClassifier.Present(new ChatGPTPlanException(problem), "ChatGPT"), LLMProviderChoice.ChatGPT);
        Assert.That(Friendly(ChatGPTPlanProblem.LimitReached).Action, Is.EqualTo(FriendlyErrorAction.OpenUrl("https://chatgpt.com/settings/usage")));
        Assert.That(Friendly(ChatGPTPlanProblem.LimitReached).ActionLabel, Is.EqualTo("Manage Usage"));
        Assert.That(Friendly(ChatGPTPlanProblem.SignInNeeded).Action, Is.EqualTo(FriendlyErrorAction.OpenSettings()));
        Assert.That(Friendly(ChatGPTPlanProblem.SignInNeeded).ActionLabel, Is.EqualTo("Sign In"));
        Assert.That(Friendly(ChatGPTPlanProblem.NotAllowed).Action, Is.EqualTo(FriendlyErrorAction.OpenSettings()));
        foreach (var problem in Enum.GetValues<ChatGPTPlanProblem>())
            Assert.That(Friendly(problem).Message.ToLowerInvariant(), Does.Not.Contain("key").And.Not.Contain("\u2014"));
        var raw = ErrorPresenter.Present("API error: API HTTP 429: subscription_sharing_usage_limit_exceeded", LLMProviderChoice.ChatGPT);
        Assert.That(raw!.ActionLabel, Is.EqualTo("Manage Usage"));
    }
}
