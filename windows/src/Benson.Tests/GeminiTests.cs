using System.Net;
using System.Text;
using System.Text.Json;
using Benson.Core.Headless;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Gemini with the user's own key at Google: what is sent there, and what Google's answers mean.</summary>
[TestFixture]
public sealed class GeminiTests
{
    private static readonly Uri Endpoint = CustomOpenAIClient.ResolvedEndpointUrl(GeminiCatalog.BaseUrl)!;

    // As Google answered a made-up key on 1 January 2027, one for each kind of key.
    private const string WrongKey = """[{"error":{"code":400,"message":"Please pass a valid API key","status":"INVALID_ARGUMENT"}}]""";
    private const string WrongNewKey = """[{"error":{"code":400,"message":"Invalid Auth key.","status":"INVALID_ARGUMENT"}}]""";
    private const string WrongPlace = """[{"error":{"code":400,"message":"User location is not supported for the API use.","status":"FAILED_PRECONDITION"}}]""";
    private const string NotUnderstood = """[{"error":{"code":400,"message":"Request contains an invalid argument.","status":"INVALID_ARGUMENT"}}]""";
    private const string Limit = """[{"error":{"code":429,"message":"You exceeded your current quota, please check your plan and billing details.","status":"RESOURCE_EXHAUSTED"}}]""";

    private static LLMRequestPayload Payload(ReasoningEffortLevel effort = ReasoningEffortLevel.Lowest, string model = GeminiCatalog.DefaultModel, string baseUrl = GeminiCatalog.BaseUrl) => new(
        SystemPrompt: "sys",
        Messages: [new ConversationMessage(ConversationRole.User, "hello")],
        ModelId: model,
        ApiKey: "made-up",
        Tier: ModelTier.Fast,
        ReasoningEffort: effort,
        CustomBaseUrl: baseUrl);

    private static JsonElement Body(LLMRequestPayload payload, bool stream = false)
    {
        using var request = CustomOpenAIClient.BuildHttpRequest(payload, CustomOpenAIClient.ResolvedEndpointUrl(payload.CustomBaseUrl)!, acceptSse: stream);
        using var doc = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        return doc.RootElement.Clone();
    }

    /// <summary>Google, for tests: it answers in turn, the last answer again and again, and keeps what it was asked.</summary>
    private sealed class Google(params (int Status, string Body)[] answers) : HttpMessageHandler
    {
        public List<JsonElement> Asked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Asked.Add(doc.RootElement.Clone());
            var (status, body) = answers[Math.Min(Asked.Count, answers.Length) - 1];
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };
        }
    }

    private static string Call(string id, string plan) =>
        "data: " + JsonSerializer.Serialize(new { choices = new[] { new { delta = new { tool_calls = new[] { new { index = 0, id, function = new { name = "execute_batch", arguments = plan } } } } } } }) + "\n\n";

    private const string Counted = "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":1000,\"completion_tokens\":50,\"total_tokens\":1250,\"prompt_tokens_details\":{\"cached_tokens\":400}}}\n\ndata: [DONE]\n\n";
    private const string Opens = """{"actions":[{"op":"wait_ms","ms":5}],"task_completed":true,"say":"Done."}""";

    // ---------------- its names ----------------

    [Test]
    public void ItIsAProviderOfItsOwn()
    {
        Assert.That(LLMProviderChoice.Gemini.ToWireValue(), Is.EqualTo("gemini"));
        Assert.That(LLMProviderChoice.Gemini.DisplayName(), Is.EqualTo("Gemini"));
        Assert.That(CoreEnumExtensions.FromWireValue(" Gemini "), Is.EqualTo(LLMProviderChoice.Gemini));
        Assert.That(SecretAccount.Gemini.KeyName(), Is.EqualTo("gemini_api_key").And.Not.EqualTo(SecretAccount.GeminiDecision.KeyName()), "the older key is only ever deleted");
        Assert.That(ErrorPresenter.ProviderName(LLMProviderChoice.Gemini), Is.EqualTo("Gemini"));
        Assert.That(ErrorPresenter.BillingUrl(LLMProviderChoice.Gemini), Is.EqualTo(GeminiCatalog.BillingUrl));
        Assert.That(GeminiCatalog.SuggestedModels.Select(GeminiCatalog.DisplayName), Is.EqualTo(new[] { "Gemini 3.5 Flash-Lite", "Gemini Helium" }));
    }

    [TestCase("https://generativelanguage.googleapis.com/v1beta/openai/chat/completions", true)]
    [TestCase("http://generativelanguage.googleapis.com/v1beta/openai/chat/completions", false)]
    [TestCase("https://generativelanguage.googleapis.com.evil.example/v1beta/openai", false)]
    [TestCase("https://openrouter.ai/api/v1/chat/completions", false)]
    public void OnlyGoogleItselfIsGoogle(string url, bool isGoogle) =>
        Assert.That(GeminiCatalog.IsGeminiEndpoint(new Uri(url)), Is.EqualTo(isGoogle));

    // ---------------- what is sent ----------------

    [Test]
    public void ARequestGoesToGoogleWithTheKeyAndRoomToThink()
    {
        Assert.That(Endpoint.AbsoluteUri, Is.EqualTo("https://generativelanguage.googleapis.com/v1beta/openai/chat/completions"));
        using var request = CustomOpenAIClient.BuildHttpRequest(Payload(), Endpoint);
        Assert.That(request.Headers.GetValues("Authorization").Single(), Is.EqualTo("Bearer made-up"));

        var body = Body(Payload(), stream: true);
        Assert.That(body.GetProperty("model").GetString(), Is.EqualTo("gemini-3.5-flash-lite"));
        Assert.That(body.GetProperty("max_tokens").GetInt32(), Is.EqualTo(16384));
        Assert.That(body.GetProperty("stream_options").GetProperty("include_usage").GetBoolean(), Is.True);
        Assert.That(body.TryGetProperty("temperature", out _), Is.False);
        Assert.That(Body(Payload()).TryGetProperty("stream_options", out _), Is.False, "a whole answer has the count anyway");
    }

    [TestCase(ReasoningEffortLevel.Lowest, "minimal")]
    [TestCase(ReasoningEffortLevel.Medium, "medium")]
    [TestCase(ReasoningEffortLevel.High, "high")]
    public void ItIsAlwaysToldHowLongToThink(ReasoningEffortLevel effort, string word)
    {
        foreach (string model in GeminiCatalog.SuggestedModels)
            Assert.That(Body(Payload(effort, model)).GetProperty("reasoning_effort").GetString(), Is.EqualTo(word), model);
    }

    [Test]
    public void AModelOfGooglesThatSettingsDoesNotOfferThinksALittle() =>
        Assert.That(Body(Payload(model: "gemini-3.8-flash")).GetProperty("reasoning_effort").GetString(), Is.EqualTo("low"), "it may turn down \"minimal\"");

    [Test]
    public void AnotherHostGetsNothingThatIsMeantForGoogle()
    {
        var body = Body(Payload(baseUrl: "https://api.example.com/v1"), stream: true);
        Assert.That(body.TryGetProperty("reasoning_effort", out _), Is.False);
        Assert.That(body.TryGetProperty("stream_options", out _), Is.False);
        Assert.That(body.GetProperty("max_tokens").GetInt32(), Is.EqualTo(4096));
    }

    [Test]
    public void AQuestionOnTheSideIsShortButHasRoom()
    {
        SideRequest Side(bool thinks) => new(new SideRequest.Route(SideRequest.Api.Chat, GeminiCatalog.DefaultModel, "made-up", GeminiCatalog.BaseUrl), "Answer.", "Is it done?", []) { Thinks = thinks };
        var body = Side(false).Body(Endpoint);
        Assert.That((string?)body["reasoning_effort"], Is.EqualTo("minimal"));
        Assert.That((int)body["max_tokens"]!, Is.GreaterThanOrEqualTo(4096));
        Assert.That((string?)Side(true).Body(Endpoint)["reasoning_effort"], Is.EqualTo("low"));
    }

    // ---------------- what comes back ----------------

    [Test]
    public async Task AStreamedAnswerIsReadAndCounted()
    {
        var google = new Google((200, Call("one", Opens) + Call("two", """{"actions":[],"say":"Another one."}""") + Counted));
        List<ActionStep> ready = [];
        var result = await new CustomOpenAIClient(new HttpClient(google)).ExecutePlanStreamingAsync(Payload(), ready.Add);
        Assert.That((result.Plan.Say, result.Plan.Actions!.Count, ready.Count), Is.EqualTo(("Done.", 1, 1)), "the first call counts");
        Assert.That((result.Usage.InputTokens, result.Usage.CachedReadTokens, result.Usage.OutputTokens), Is.EqualTo((600, 400, 250)), "what it thought is only in the total");
        Assert.That(result.Usage.EstimatedUsd, Is.EqualTo((600 * 0.30 + 400 * 0.03 + 250 * 2.50) / 1e6).Within(1e-9));
    }

    [TestCase(WrongKey, LlmErrorKind.InvalidKey, "Gemini rejected your API key")]
    [TestCase(WrongNewKey, LlmErrorKind.InvalidKey, "Gemini rejected your API key")]
    [TestCase(WrongPlace, LlmErrorKind.Permission, "Google doesn\u2019t offer Gemini where you are")]
    public async Task WhatIsWrongWithTheKeyIsSaid_AndLaterRequestsLackNothing(string answer, LlmErrorKind kind, string words)
    {
        foreach (bool streams in new[] { true, false })
        {
            var google = new Google((400, answer), (200, streams ? Call("one", Opens) + Counted : "{}"));
            var client = new CustomOpenAIClient(new HttpClient(google));
            Task<LLMResponseResult> Ask() => streams ? client.ExecutePlanStreamingAsync(Payload(), _ => { }) : client.ExecutePlanAsync(Payload());
            var error = Assert.ThrowsAsync<LLMClientException>(Ask)!;
            Assert.That(google.Asked, Has.Count.EqualTo(1), "asking for less would not help");
            Assert.That(LlmErrorClassifier.KindOf(error), Is.EqualTo(kind));
            var said = ErrorPresenter.Present(LlmErrorClassifier.Present(error, "Gemini"), LLMProviderChoice.Gemini);
            Assert.That(said.Message, Does.StartWith(words));
            Assert.That(AppState.IsKeyProblem(said.Message), Is.EqualTo(kind == LlmErrorKind.InvalidKey));

            try { await Ask(); } catch (LLMClientException) { }
            Assert.That(google.Asked[1].GetProperty("tool_choice").ValueKind, Is.EqualTo(JsonValueKind.Object));
            Assert.That(google.Asked[1].GetProperty("reasoning_effort").GetString(), Is.EqualTo("minimal"));
        }
    }

    [Test]
    public async Task ATurnedDownRequestGoesWithoutTheNamedToolFirst()
    {
        var google = new Google((400, NotUnderstood), (200, Call("one", Opens) + Counted));
        var result = await new CustomOpenAIClient(new HttpClient(google)).ExecutePlanStreamingAsync(Payload(), _ => { });
        Assert.That(result.Plan.Say, Is.EqualTo("Done."));
        Assert.That(google.Asked[1].GetProperty("tool_choice").GetString(), Is.EqualTo("auto"));
        Assert.That(google.Asked[1].GetProperty("reasoning_effort").GetString(), Is.EqualTo("minimal"), "told nothing it thinks long");
    }

    [Test]
    public void ALimitIsNoLackOfCredit()
    {
        var error = LLMClientException.HttpError(429, Limit);
        Assert.That(LlmErrorClassifier.KindOf(error), Is.EqualTo(LlmErrorKind.RateLimited));
        var said = ErrorPresenter.Present(LlmErrorClassifier.Present(error, "Gemini"), LLMProviderChoice.Gemini);
        Assert.That((said.Kind, said.Message, said.ActionLabel), Is.EqualTo((FriendlyErrorKind.RateLimited, GeminiCatalog.LimitReached, "Open Billing")));
        Assert.That(said.Action!.Url, Is.EqualTo(GeminiCatalog.BillingUrl));
        Assert.That(ErrorPresenter.Present($"API Error: API HTTP 429: {Limit}", LLMProviderChoice.Gemini)!.Message, Is.EqualTo(GeminiCatalog.LimitReached));
        Assert.That(LlmErrorClassifier.Present(error, "OpenAI").Message, Does.Contain("OpenAI is rate limiting"));
        Assert.That(LlmErrorClassifier.KindOf(LLMClientException.HttpError(402, "[]")), Is.EqualTo(LlmErrorKind.Billing));
    }

    // ---------------- its key ----------------

    [Test]
    public void TheKeyIsCheckedWithoutAskingAModel()
    {
        using var request = ApiKeyValidator.BuildRequest(ApiKeyValidationTarget.Gemini, " made-up ")!;
        Assert.That((request.Method, request.RequestUri!.AbsoluteUri), Is.EqualTo((HttpMethod.Get, "https://generativelanguage.googleapis.com/v1beta/openai/models")));
        Assert.That(request.Headers.GetValues("Authorization").Single(), Is.EqualTo("Bearer made-up"));
        Assert.That(ApiKeyValidator.Interpret(200, "{}", LLMProviderChoice.Gemini).Status, Is.EqualTo(ApiKeyCheckStatus.Valid));
        foreach (string answer in new[] { WrongKey, WrongNewKey })
            Assert.That(ApiKeyValidator.Interpret(400, answer, LLMProviderChoice.Gemini).Status, Is.EqualTo(ApiKeyCheckStatus.Rejected));
        Assert.That(ApiKeyValidator.Interpret(400, NotUnderstood, LLMProviderChoice.Gemini).Status, Is.EqualTo(ApiKeyCheckStatus.Inconclusive));
        Assert.That(ApiKeyValidator.Interpret(400, WrongKey, LLMProviderChoice.OpenAI).Status, Is.EqualTo(ApiKeyCheckStatus.Inconclusive));
    }

    [Test]
    public void AKeyOfTheNewerKindIsHidden()
    {
        string made = "AQ." + new string('x', 40);
        Assert.That(PrivacyRedactor.RedactText($"my key is {made} ok"), Does.Not.Contain(made).And.Contains("my key is"));
        Assert.That(PrivacyRedactor.RedactText("see the FAQ.for-more-information-about-it"), Does.Contain("FAQ.for-more"));
    }

    [Test]
    public void OnlyItsOwnKeyMakesItReady()
    {
        ProviderDiagnosticStatus Status(bool hasKey, string model) => DiagnosticsReport.DiagnoseProvider(
            LLMProviderChoice.Gemini, true, true, true, true, null, null, null, hasDeepSeekKey: true, hasGeminiKey: hasKey, geminiModelId: model);
        Assert.That(Status(false, GeminiCatalog.DefaultModel), Has.Property("IsReady").False.And.Property("ProblemMessage").Contains("Gemini API key"));
        Assert.That(Status(true, " ").IsReady, Is.False);
        Assert.That(Status(true, GeminiCatalog.DefaultModel).Summary, Is.EqualTo("ready (gemini-3.5-flash-lite)"));
        Assert.That(DiagnosticsReport.NeedsProviderSetup(LLMProviderChoice.Gemini, true, true, true, true), Is.True);
        Assert.That(DiagnosticsReport.NeedsProviderSetup(LLMProviderChoice.Gemini, false, false, false, false, hasGeminiKey: true), Is.False);
        Assert.That(DiagnosticsReport.NeedsSetup(LLMProviderChoice.Gemini, true, true, true, true, null, null), Is.True);
        Assert.That(DiagnosticsReport.NeedsSetup(LLMProviderChoice.Gemini, false, false, false, false, null, null, hasGeminiKey: true), Is.False);
    }

    [Test]
    public void AnEnvironmentCanBringIt()
    {
        var env = new Dictionary<string, string> { [HeadlessEnvironment.ProviderVar] = "gemini", [HeadlessEnvironment.ApiKeyVar] = "made-up" };
        Assert.That(HeadlessEnvironment.TryRead(k => env.GetValueOrDefault(k), out var config, out var error), Is.True, error);
        Assert.That((config!.Provider, config.Account), Is.EqualTo((LLMProviderChoice.Gemini, SecretAccount.Gemini)));
    }

    // ---------------- in Settings ----------------

    [Test]
    public void TheModelAndTheProviderAreKept()
    {
        using var folder = new NameCheckTests.TempFolder();
        var secrets = new InMemorySecretStore();
        var state = folder.NewState(secrets);
        Assert.That(state.GeminiModelId, Is.EqualTo(GeminiCatalog.DefaultModel));
        state.ProviderChoice = LLMProviderChoice.Gemini;
        Assert.That((state.HasUsablePrimaryProvider, OpenRouterSignIn.FirstShown(state), OtherModel.InUse(state)), Is.EqualTo((false, LLMProviderChoice.Gemini, (OtherModel?)null)));
        secrets.Save("made-up", SecretAccount.Gemini);
        state.RefreshSecretStatus();
        Assert.That((state.HasGeminiKey, state.HasUsablePrimaryProvider, state.HasAnyPrimaryKey), Is.EqualTo((true, true, true)));
        Assert.That(OtherModel.InUse(state), Is.EqualTo(new OtherModel(OtherModelKind.OwnKey, NeedsSignIn: true)));
        Assert.That(SettingsCards.Source(state), Has.Property("IsThere").True.And.Property("Title").EqualTo("Connected through Gemini"));

        SettingsCards.Models(state)[1].Choose!();
        Assert.That(state.GeminiModelId, Is.EqualTo(GeminiCatalog.HeliumModel));
        var again = folder.NewState(secrets);
        Assert.That((again.ProviderChoice, again.GeminiModelId), Is.EqualTo((LLMProviderChoice.Gemini, GeminiCatalog.HeliumModel)));
    }

    [Test]
    public void WhatAFreeKeyMeansIsSaid()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        state.ProviderChoice = LLMProviderChoice.Gemini;
        Assert.That(SettingsCards.ModelNote(state), Is.EqualTo(GeminiCatalog.Note));
        Assert.That(GeminiCatalog.Note, Does.Contain("free key").And.Contain("improve its products").And.Contain("people may read").And.Contain("billing"));
        Assert.That(GeminiCatalog.KeyUrl, Does.EndWith(GeminiCatalog.WhereKeys.Split(' ')[^1].TrimEnd('.')));
    }
}
