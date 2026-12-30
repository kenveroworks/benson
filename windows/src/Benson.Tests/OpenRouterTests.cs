using System.Net;
using System.Text;
using System.Text.Json;
using Benson.Core.Models;
using Benson.Core.Networking;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class OpenRouterTests
{
    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(handler(request));
        }
    }

    [SetUp]
    public void SetUp()
    {
        AnthropicClient.ResetRuntimeFlagsForTesting();
    }

    [Test]
    public void CatalogFiltersVisionToolModelsDeduplicatesSortsAndSearches()
    {
        const string json = """
        {"data":[
            {"id":"vendor/zebra", "name":"Zebra Vision", "architecture":{"input_modalities":["text","image"],"output_modalities":["text"]}, "supported_parameters":["tools"]},
            {"id":"vendor/bright", "name":"Alpha Vision Plus", "architecture":{"input_modalities":["text","image"],"output_modalities":["text"]}, "supported_parameters":["tools"]},
            {"id":"vendor/bright", "architecture":{"input_modalities":["image"],"output_modalities":["text"]}, "supported_parameters":["tools"]},
            {"id":"vendor/bright:batch", "name":"Batch Model", "architecture":{"input_modalities":["image"],"output_modalities":["text"]}, "supported_parameters":["tools"]},
            {"id":"vendor/no-name", "architecture":{"input_modalities":["image"],"output_modalities":["text"]}, "supported_parameters":["tools"]},
            {"id":"", "name":"Empty Id", "architecture":{"input_modalities":["image"],"output_modalities":["text"]}, "supported_parameters":["tools"]},
            {"id":"chat", "architecture":{"input_modalities":["text"],"output_modalities":["text"]}, "supported_parameters":["tools"]},
            {"id":"draw", "architecture":{"input_modalities":["image"],"output_modalities":["image"]}, "supported_parameters":["tools"]},
            {"id":"vision", "architecture":{"input_modalities":["image"],"output_modalities":["text"]}, "supported_parameters":[]},
            {"id":"incomplete"}
        ]}
        """;

        var models = OpenRouterCatalog.ParseModels(Encoding.UTF8.GetBytes(json));

        Assert.That(models.Select(m => m.Id).ToArray(), Is.EqualTo(new[] { "vendor/bright", "vendor/no-name", "vendor/zebra" }));
        Assert.That(models[0].Name, Is.EqualTo("Alpha Vision Plus"));
        Assert.That(models[1].Name, Is.EqualTo("vendor/no-name"));
        Assert.That(models[0].Matches(""), Is.True);
        Assert.That(models[0].Matches("VISION"), Is.True);
        Assert.That(models[0].Matches("vendor/BRIGHT"), Is.True);
        Assert.That(models[0].Matches("other"), Is.False);
    }

    [TestCase("claude-haiku-5-5", "Claude Haiku 5.5")]
    [TestCase("anthropic/claude-haiku-5.5", "Claude Haiku 5.5")]
    [TestCase("claude-sonnet-4-5-20250929", "Claude Sonnet 4.5")]
    [TestCase("gpt-6-luna", "GPT-6 Luna")]
    [TestCase("openai/gpt-6.1-terra", "GPT-6.1 Terra")]
    [TestCase("openai/gpt-4o", "GPT-4o")]
    [TestCase("google/gemini-3-flash", "Gemini 3 Flash")]
    [TestCase("qwen/qwen3.5-72b:free", "Qwen3.5 72B")]
    [TestCase("deepseek/deepseek-v4.1-flash-1214", "DeepSeek V4.1 Flash")]
    [TestCase("", "")]
    public void AModelHasANameToRead(string id, string name) => Assert.That(OpenRouterCatalog.DisplayName(id), Is.EqualTo(name));

    [Test]
    public void ConstantsAndAnthropicMessagesApiRoutingDetection()
    {
        Assert.That(OpenRouterCatalog.BaseUrl, Is.EqualTo("https://openrouter.ai/api/v1"));
        Assert.That(OpenRouterCatalog.DefaultModel, Is.EqualTo("deepseek/deepseek-v4.1-flash-1214").And.EqualTo(OpenRouterCatalog.QuickPicks[0].Id));
        Assert.That(OpenRouterCatalog.QuickPicks[0].Title, Does.Contain("recommended"));
        Assert.That(OpenRouterCatalog.HaikuModel, Is.EqualTo("anthropic/claude-haiku-5.5"));
        Assert.That(OpenRouterCatalog.AppTitle, Is.EqualTo("Benson"));
        Assert.That(OpenRouterCatalog.AppReferer, Is.EqualTo("https://github.com/kenveroworks/benson"));

        Assert.That(OpenRouterCatalog.UsesAnthropicMessagesApi("anthropic/claude-haiku-5.5"), Is.True);
        Assert.That(OpenRouterCatalog.UsesAnthropicMessagesApi("  ANTHROPIC/claude-sonnet-5.5  "), Is.True);
        Assert.That(OpenRouterCatalog.UsesAnthropicMessagesApi("openai/gpt-5"), Is.False);
        Assert.That(OpenRouterCatalog.UsesAnthropicMessagesApi("google/gemini-2.5-pro"), Is.False);
        Assert.That(OpenRouterCatalog.UsesAnthropicMessagesApi(""), Is.False);
        Assert.That(OpenRouterCatalog.UsesAnthropicMessagesApi(null), Is.False);
    }

    [Test]
    public async Task FetchAsyncSendsRankingHeadersAndNeverSendsAuthorization()
    {
        const string catalogJson = """
        {"data":[
            {"id":"anthropic/claude-haiku-5.5","name":"Claude Haiku 5.5","architecture":{"input_modalities":["text","image"],"output_modalities":["text"]},"supported_parameters":["tools"]}
        ]}
        """;

        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(catalogJson, Encoding.UTF8, "application/json")
        });
        using var http = new HttpClient(handler);

        var models = await OpenRouterCatalog.FetchAsync(http);

        Assert.That(models.Count, Is.EqualTo(1));
        Assert.That(models[0].Id, Is.EqualTo("anthropic/claude-haiku-5.5"));
        Assert.That(handler.Requests.Count, Is.EqualTo(1));

        var req = handler.Requests[0];
        Assert.That(req.Method, Is.EqualTo(HttpMethod.Get));
        Assert.That(req.RequestUri?.AbsoluteUri, Is.EqualTo("https://openrouter.ai/api/v1/models"));
        Assert.That(req.Headers.Contains("Authorization"), Is.False);
        Assert.That(req.Headers.Contains("x-api-key"), Is.False);
        Assert.That(req.Headers.GetValues("X-Title").Single(), Is.EqualTo("Benson"));
        Assert.That(req.Headers.GetValues("HTTP-Referer").Single(), Is.EqualTo("https://github.com/kenveroworks/benson"));
    }

    [Test]
    public void AnthropicClientOpenRouterRoutingHeadersHttpsGuardAndNoServerWebSearch()
    {
        Assert.That(AnthropicClient.ResolvedEndpointUrl(null)?.AbsoluteUri, Is.EqualTo("https://api.anthropic.com/v1/messages"));
        Assert.That(AnthropicClient.ResolvedEndpointUrl("  ")?.AbsoluteUri, Is.EqualTo("https://api.anthropic.com/v1/messages"));
        Assert.That(AnthropicClient.ResolvedEndpointUrl(OpenRouterCatalog.BaseUrl)?.AbsoluteUri, Is.EqualTo("https://openrouter.ai/api/v1/messages"));
        Assert.That(AnthropicClient.ResolvedEndpointUrl("https://openrouter.ai/api/v1/messages")?.AbsoluteUri, Is.EqualTo("https://openrouter.ai/api/v1/messages"));

        // Strict HTTPS guard on custom/OpenRouter Messages API endpoints.
        Assert.That(AnthropicClient.ResolvedEndpointUrl("http://openrouter.ai/api/v1"), Is.Null);
        Assert.That(AnthropicClient.ResolvedEndpointUrl("http://localhost:8080/v1"), Is.Null);
        Assert.That(AnthropicClient.ResolvedEndpointUrl(new UriBuilder("https://openrouter.ai/api/v1") { UserName = "user", Password = "pass" }.ToString()), Is.Null);
        Assert.That(AnthropicClient.ResolvedEndpointUrl("https://openrouter.ai/api/v1?foo=bar"), Is.Null);
        Assert.That(AnthropicClient.ResolvedEndpointUrl("https://openrouter.ai/api/v1#frag"), Is.Null);

        var openRouterPayload = new LLMRequestPayload(
            SystemPrompt: "sys",
            Messages: [new ConversationMessage(ConversationRole.User, "USER COMMAND: check weather")],
            ModelId: OpenRouterCatalog.HaikuModel,
            ApiKey: "sk-or-v1-secret",
            Tier: ModelTier.Fast,
            ReasoningEffort: ReasoningEffortLevel.Lowest,
            CustomBaseUrl: OpenRouterCatalog.BaseUrl,
            EnableWebSearch: true);

        using var orReq = AnthropicClient.BuildHttpRequest(openRouterPayload, stream: true);
        Assert.That(orReq.RequestUri?.AbsoluteUri, Is.EqualTo("https://openrouter.ai/api/v1/messages"));
        Assert.That(orReq.Headers.GetValues("Authorization").Single(), Is.EqualTo("Bearer sk-or-v1-secret"));
        Assert.That(orReq.Headers.Contains("x-api-key"), Is.False);
        Assert.That(orReq.Headers.GetValues("anthropic-version").Single(), Is.EqualTo("2023-06-01"));
        Assert.That(orReq.Headers.GetValues("X-Title").Single(), Is.EqualTo("Benson"));
        Assert.That(orReq.Headers.GetValues("HTTP-Referer").Single(), Is.EqualTo("https://github.com/kenveroworks/benson"));

        string orBody = orReq.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        using (var doc = JsonDocument.Parse(orBody))
        {
            var tools = doc.RootElement.GetProperty("tools");
            Assert.That(tools.GetArrayLength(), Is.EqualTo(1), "Direct Anthropic web_search tool must NEVER be attached to OpenRouter");
            Assert.That(tools[0].GetProperty("name").GetString(), Is.EqualTo("execute_batch"));
        }

        // Direct Anthropic attaches x-api-key and web_search_20250305 when EnableWebSearch is true.
        var directPayload = openRouterPayload with { CustomBaseUrl = null, ModelId = "claude-haiku-5-5", ApiKey = "sk-ant-secret" };
        using var directReq = AnthropicClient.BuildHttpRequest(directPayload, stream: false);
        Assert.That(directReq.RequestUri?.AbsoluteUri, Is.EqualTo("https://api.anthropic.com/v1/messages"));
        Assert.That(directReq.Headers.GetValues("x-api-key").Single(), Is.EqualTo("sk-ant-secret"));
        Assert.That(directReq.Headers.Contains("Authorization"), Is.False);
        Assert.That(directReq.Headers.Contains("X-Title"), Is.False);
        Assert.That(directReq.Headers.Contains("HTTP-Referer"), Is.False);

        string directBody = directReq.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        using (var doc = JsonDocument.Parse(directBody))
        {
            var tools = doc.RootElement.GetProperty("tools");
            Assert.That(tools.GetArrayLength(), Is.EqualTo(2));
            Assert.That(tools[1].GetProperty("type").GetString(), Is.EqualTo(AnthropicClient.ServerWebSearchToolType));
            Assert.That(tools[1].GetProperty("name").GetString(), Is.EqualTo("web_search"));
        }
    }

    [Test]
    public void CustomOpenAIClientOpenRouterHeadersAndEndpoint()
    {
        var uri = CustomOpenAIClient.ResolvedEndpointUrl(OpenRouterCatalog.BaseUrl);
        Assert.That(uri?.AbsoluteUri, Is.EqualTo("https://openrouter.ai/api/v1/chat/completions"));

        var payload = new LLMRequestPayload(
            SystemPrompt: "sys",
            Messages: [new ConversationMessage(ConversationRole.User, "hi")],
            ModelId: "openai/gpt-5",
            ApiKey: "sk-or-v1-test",
            Tier: ModelTier.Fast,
            ReasoningEffort: ReasoningEffortLevel.Lowest,
            CustomBaseUrl: OpenRouterCatalog.BaseUrl);

        using var req = CustomOpenAIClient.BuildHttpRequest(payload, uri!, acceptSse: true);
        Assert.That(req.Headers.GetValues("Authorization").Single(), Is.EqualTo("Bearer sk-or-v1-test"));
        Assert.That(req.Headers.GetValues("X-Title").Single(), Is.EqualTo("Benson"));
        Assert.That(req.Headers.GetValues("HTTP-Referer").Single(), Is.EqualTo("https://github.com/kenveroworks/benson"));
    }

    [Test]
    public void OpenRouterHearsWhichRequestsBelongTogether_AndNobodyElseDoes()
    {
        var payload = new LLMRequestPayload(
            SystemPrompt: "sys",
            Messages: [new ConversationMessage(ConversationRole.User, "hi")],
            ModelId: OpenRouterCatalog.DeepSeekFlashModel,
            ApiKey: "sk-or-v1-test",
            Tier: ModelTier.Fast,
            ReasoningEffort: ReasoningEffortLevel.Lowest,
            CustomBaseUrl: OpenRouterCatalog.BaseUrl);
        static string? Session(HttpRequestMessage r) => r.Headers.TryGetValues(OpenRouterCatalog.SessionHeader, out var v) ? v.Single() : null;
        string Chat(string baseUrl, out string? session)
        {
            using var r = CustomOpenAIClient.BuildHttpRequest(payload with { CustomBaseUrl = baseUrl }, CustomOpenAIClient.ResolvedEndpointUrl(baseUrl)!, acceptSse: true);
            session = Session(r);
            return r.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        }

        string first = Chat(OpenRouterCatalog.BaseUrl, out string? one), second = Chat(OpenRouterCatalog.BaseUrl, out string? two);
        Assert.That(one, Does.Match("^benson-[0-9a-f-]{36}$"));
        Assert.That(two, Is.EqualTo(one), "the same for as long as Benson runs");
        Assert.That(second, Is.EqualTo(first));
        Assert.That(first, Does.Not.Contain(one!), "only in the header: the body has to stay the same for the cache");

        using var messages = AnthropicClient.BuildHttpRequest(payload with { ModelId = OpenRouterCatalog.HaikuModel }, stream: true);
        Assert.That(Session(messages), Is.EqualTo(one));

        foreach (string other in new[] { "http://localhost:11434/v1", "https://ai-gateway.vercel.sh/v1", "https://openrouter.ai.example.com/v1" })
        {
            Chat(other, out string? session);
            Assert.That(session, Is.Null, other);
        }
        using var direct = AnthropicClient.BuildHttpRequest(payload with { CustomBaseUrl = null, ModelId = "claude-haiku-5-5" }, stream: true);
        Assert.That(Session(direct), Is.Null);
    }

    [Test]
    public void OpenCodeHearsWhichAppThisIsAndWhichRequestsBelongTogether_AndNobodyElseDoes()
    {
        const string go = "https://opencode.ai/inference/go/openai/v1";
        static string? Header(HttpRequestMessage r, string name) => r.Headers.TryGetValues(name, out var v) ? string.Join(' ', v) : null;
        HttpRequestMessage Task(string baseUrl) => CustomOpenAIClient.BuildHttpRequest(
            new LLMRequestPayload("sys", [new ConversationMessage(ConversationRole.User, "hi")], "deepseek-v4.1-flash", "k", ModelTier.Fast, ReasoningEffortLevel.Lowest, CustomBaseUrl: baseUrl),
            CustomOpenAIClient.ResolvedEndpointUrl(baseUrl)!, acceptSse: true);
        HttpRequestMessage Aside(string baseUrl) => new SideRequest(new(SideRequest.Api.Chat, "deepseek-v4.1-flash", "k", baseUrl), "sys", "hi", []).Request(out _);

        using var first = Task(go);
        string? session = Header(first, CustomOpenAIClient.OpenCodeSessionHeader);
        Assert.That(session, Is.EqualTo(OpenRouterCatalog.SessionId));
        foreach (var build in new[] { Task, Aside })
        {
            using var request = build(go);
            Assert.That(request.RequestUri!.AbsoluteUri, Is.EqualTo($"{go}/chat/completions"));
            Assert.That(Header(request, CustomOpenAIClient.OpenCodeSessionHeader), Is.EqualTo(session), "the same for as long as Benson runs");
            Assert.That(Header(request, "User-Agent"), Does.Match(@"^Benson/(dev|\d+\.\d+\.\d+)$"));
            foreach (string other in new[] { "http://localhost:11434/v1", OpenRouterCatalog.BaseUrl, "https://opencode.ai.example.com/v1", "https://notopencode.ai/v1" })
            {
                using var elsewhere = build(other);
                Assert.That(Header(elsewhere, CustomOpenAIClient.OpenCodeSessionHeader), Is.Null, other);
                Assert.That(Header(elsewhere, "User-Agent"), Is.Null, other);
            }
        }
    }

    private static JsonElement ChatRequest(string model, ReasoningEffortLevel effort, string baseUrl = OpenRouterCatalog.BaseUrl)
    {
        var payload = new LLMRequestPayload(
            SystemPrompt: "sys",
            Messages: [new ConversationMessage(ConversationRole.User, "hi")],
            ModelId: model,
            ApiKey: "sk-or-v1-test",
            Tier: ModelTier.Fast,
            ReasoningEffort: effort,
            CustomBaseUrl: baseUrl);
        using var req = CustomOpenAIClient.BuildHttpRequest(payload, CustomOpenAIClient.ResolvedEndpointUrl(baseUrl)!, acceptSse: true);
        return JsonDocument.Parse(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult()).RootElement;
    }

    [TestCase(ReasoningEffortLevel.Lowest, "low")]
    [TestCase(ReasoningEffortLevel.Medium, "medium")]
    [TestCase(ReasoningEffortLevel.High, "high")]
    public void DeepSeekFromTheQuickPick_AsksForTheFastestServiceThatKeepsNoData(ReasoningEffortLevel effort, string word)
    {
        var body = ChatRequest(OpenRouterCatalog.DeepSeekFlashModel, effort);
        Assert.That(body.GetProperty("service_tier").GetString(), Is.EqualTo("ultrafast"));
        Assert.That(body.GetProperty("provider").GetProperty("zdr").GetBoolean(), Is.True);
        Assert.That(body.GetProperty("provider").GetProperty("data_collection").GetString(), Is.EqualTo("deny"));
        var only = body.GetProperty("provider").GetProperty("only").EnumerateArray().Select(s => s.GetString()).ToList();
        Assert.That(only, Is.EqualTo(OpenRouterCatalog.FastestServices).And.Contains("fireworks").And.Not.Contains("deepseek").And.Not.Contains("together"));
        Assert.That(body.GetProperty("provider").TryGetProperty("allow_fallbacks", out _), Is.False, "another service takes over when the fastest has no room");
        Assert.That(body.GetProperty("reasoning_effort").GetString(), Is.EqualTo(word));
        Assert.That(body.GetProperty("max_tokens").GetInt32(), Is.EqualTo(16384));
    }

    [TestCase("openai/gpt-6-luna")]
    [TestCase("google/gemini-3.8-flash")]
    [TestCase("deepseek/deepseek-v4.1-flash-1017")]
    public void AnotherOpenRouterModel_GoesTheUsualWay_AndThinksLittleOnFast(string model)
    {
        var body = ChatRequest(model, ReasoningEffortLevel.Lowest);
        Assert.That(body.TryGetProperty("service_tier", out _), Is.False, "the fastest service can cost many times more");
        Assert.That(body.TryGetProperty("provider", out _), Is.False);
        Assert.That(body.GetProperty("reasoning_effort").GetString(), Is.EqualTo("low"));
        Assert.That(body.GetProperty("max_tokens").GetInt32(), Is.EqualTo(4096));
    }

    [Test]
    public void AnotherEndpoint_GetsNoneOfOpenRoutersFields()
    {
        var body = ChatRequest(OpenRouterCatalog.DeepSeekFlashModel, ReasoningEffortLevel.Lowest, "https://llm.example.com/v1");
        foreach (string field in new[] { "service_tier", "provider", "reasoning_effort" })
            Assert.That(body.TryGetProperty(field, out _), Is.False, field);
        Assert.That(body.GetProperty("max_tokens").GetInt32(), Is.EqualTo(4096));
    }

    /// <summary>Another model costs something else and sends what they say somewhere else, so nobody's changes by an update.</summary>
    [Test]
    public void ANewSetupStartsOnDeepSeek_AndASavedModelStays()
    {
        using var folder = new NameCheckTests.TempFolder();
        string file = Path.Combine(folder.Path, "settings.json");
        Assert.That(SettingsStore.Load(file).OpenRouterModelId, Is.EqualTo("deepseek/deepseek-v4.1-flash-1214"));
        foreach (string saved in new[] { "anthropic/claude-haiku-5.5", "z-ai/glm-5.4" })
        {
            SettingsStore.Save(new AppSettings { OpenRouterModelId = saved }, file);
            Assert.That(SettingsStore.Load(file).OpenRouterModelId, Is.EqualTo(saved));
        }
    }

    [Test]
    public void OpenRouterSecretAccountAndReadinessAreDistinctFromCustom()
    {
        Assert.That(SecretAccount.OpenRouter, Is.Not.EqualTo(SecretAccount.Custom));
        Assert.That(SecretAccount.OpenRouter.KeyName(), Is.EqualTo("openrouter_api_key"));

        Assert.That(
            DiagnosticsReport.NeedsProviderSetup(
                LLMProviderChoice.OpenRouter,
                hasAnthropicKey: true,
                hasOpenAIKey: true,
                hasOpenRouterKey: false,
                hasCustomKey: true,
                openRouterModelId: OpenRouterCatalog.DefaultModel,
                customBaseUrl: "http://localhost:11434/v1",
                customModelId: "local"),
            Is.True);

        Assert.That(
            DiagnosticsReport.NeedsProviderSetup(
                LLMProviderChoice.OpenRouter,
                hasAnthropicKey: false,
                hasOpenAIKey: false,
                hasOpenRouterKey: true,
                hasCustomKey: false,
                openRouterModelId: OpenRouterCatalog.DefaultModel),
            Is.False);

        var missingModel = DiagnosticsReport.DiagnoseProvider(
            LLMProviderChoice.OpenRouter,
            hasAnthropicKey: false,
            hasOpenAIKey: false,
            hasOpenRouterKey: true,
            hasCustomKey: false,
            openRouterModelId: "  ",
            customBaseUrl: null,
            customModelId: null);
        Assert.That(missingModel.IsReady, Is.False);
        Assert.That(missingModel.Summary, Is.EqualTo("missing model"));
    }

    [Test]
    public void ThePriceOfAQuickPickIsThatOfTheServiceItRunsOn()
    {
        const string json = """
        {"data":[
            {"id":"deepseek/deepseek-v4.1-flash-1214","name":"DeepSeek V4.1 Flash","architecture":{"input_modalities":["text","image"],"output_modalities":["text"]},"supported_parameters":["tools"],"pricing":{"prompt":"0.00000002","completion":"0.0000001"}},
            {"id":"deepseek/deepseek-v4.1","name":"DeepSeek V4.1","architecture":{"input_modalities":["text","image"],"output_modalities":["text"]},"supported_parameters":["tools"],"pricing":{"prompt":"0.0000000983","completion":"0.0000004"}}
        ]}
        """;
        var models = OpenRouterCatalog.ParseCatalog(json).ChatModels;

        Assert.That(models.Single(m => m.Id == OpenRouterCatalog.DeepSeekFlashModel).ChatPriceLabel, Is.EqualTo("$0.375/$1.50 /M"));
        Assert.That(models.Single(m => m.Id == "deepseek/deepseek-v4.1").ChatPriceLabel, Is.EqualTo("$0.10/$0.40 /M"));
        Assert.That(OpenRouterCatalog.QuickPicks.Where(p => p.OnFastestService).All(p => p.FastestPrice is not null), Is.True);
    }

    [Test]
    public void CatalogParsesPricingAndChatModels()
    {
        const string json = """
        {"data":[
            {"id":"anthropic/claude-haiku-5.5","name":"Claude Haiku 5.5","architecture":{"input_modalities":["text","image"],"output_modalities":["text"]},"supported_parameters":["tools"],"pricing":{"prompt":"0.0000001","completion":"0.0000005"}},
            {"id":"openrouter/auto","name":"Auto Router","architecture":{"input_modalities":["text","image"],"output_modalities":["text"]},"supported_parameters":["tools"],"pricing":{"prompt":"-1","completion":"-1"}},
            {"id":"free/vision","name":"Free Vision","architecture":{"input_modalities":["text","image"],"output_modalities":["text"]},"supported_parameters":["tools"],"pricing":{"prompt":"0","completion":"0"}},
            {"id":"google/gemini-image","name":"Gemini Image","architecture":{"input_modalities":["text","image"],"output_modalities":["text","image"]},"supported_parameters":["tools"],"pricing":{"prompt":"0.0000003","completion":"0.00003","image":"0"}},
            {"id":"bfl/flux-pro","name":"Flux Pro","architecture":{"input_modalities":["text"],"output_modalities":["image"]},"supported_parameters":[],"pricing":{"image":"0.04"}},
            {"id":"bfl/flux-pro:batch","name":"Flux Batch","architecture":{"input_modalities":["text"],"output_modalities":["image"]},"supported_parameters":[],"pricing":{"image":"0.02"}}
        ]}
        """;

        var catalog = OpenRouterCatalog.ParseCatalog(json);
        var haiku = catalog.ChatModels.Single(m => m.Id == "anthropic/claude-haiku-5.5");
        Assert.That(haiku.ChatPriceLabel, Is.EqualTo("$0.10/$0.50 /M"));

        var autoRouter = catalog.ChatModels.Single(m => m.Id == "openrouter/auto");
        Assert.That(autoRouter.ChatPriceLabel, Is.Null);

        var freeVision = catalog.ChatModels.Single(m => m.Id == "free/vision");
        Assert.That(freeVision.ChatPriceLabel, Is.EqualTo("Free"));

        // Only models that see images, reply in text and call tools are listed; image-only models are not.
        Assert.That(
            catalog.ChatModels.Select(m => m.Id).ToArray(),
            Is.EqualTo(new[] { "openrouter/auto", "anthropic/claude-haiku-5.5", "free/vision", "google/gemini-image" }));
    }
}
