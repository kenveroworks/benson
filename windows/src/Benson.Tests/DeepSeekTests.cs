using System.Text.Json;
using Benson.Core.Headless;
using Benson.Core.Models;
using Benson.Core.Networking;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class DeepSeekTests
{
    private static LLMRequestPayload Payload(string model = DeepSeekCatalog.DefaultModel) => new(
        SystemPrompt: "sys",
        Messages: [new ConversationMessage(ConversationRole.User, "hello")],
        ModelId: model,
        ApiKey: "sk-test",
        Tier: ModelTier.Fast,
        ReasoningEffort: ReasoningEffortLevel.Medium);

    private static JsonDocument RequestBody(Uri endpoint)
    {
        using var req = CustomOpenAIClient.BuildHttpRequest(Payload(), endpoint);
        return JsonDocument.Parse(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
    }

    [Test]
    public void ProviderWireValueDisplayNameAndSecretKeyRoundTrip()
    {
        Assert.That(LLMProviderChoice.DeepSeek.ToWireValue(), Is.EqualTo("deepseek"));
        Assert.That(LLMProviderChoice.DeepSeek.DisplayName(), Is.EqualTo("DeepSeek"));
        Assert.That(CoreEnumExtensions.FromWireValue(" DeepSeek "), Is.EqualTo(LLMProviderChoice.DeepSeek));
        Assert.That(SecretAccount.DeepSeek.KeyName(), Is.EqualTo("deepseek_api_key"));
        Assert.That(ErrorPresenter.ProviderName(LLMProviderChoice.DeepSeek), Is.EqualTo("DeepSeek"));
        Assert.That(ErrorPresenter.BillingUrl(LLMProviderChoice.DeepSeek), Is.EqualTo(DeepSeekCatalog.BillingUrl));
    }

    [Test]
    public void EndpointDetectionAcceptsOnlyHttpsDeepSeekHost()
    {
        Assert.That(DeepSeekCatalog.IsDeepSeekEndpoint(new Uri("https://api.deepseek.com/chat/completions")), Is.True);
        Assert.That(DeepSeekCatalog.IsDeepSeekEndpoint(new Uri("https://API.DEEPSEEK.COM/chat/completions")), Is.True);
        Assert.That(DeepSeekCatalog.IsDeepSeekEndpoint(new Uri("http://api.deepseek.com/chat/completions")), Is.False);
        Assert.That(DeepSeekCatalog.IsDeepSeekEndpoint(new Uri("https://api.deepseek.com.evil.example/chat/completions")), Is.False);
        Assert.That(DeepSeekCatalog.IsDeepSeekEndpoint(new Uri("https://openrouter.ai/api/v1/chat/completions")), Is.False);
        Assert.That(DeepSeekCatalog.IsDeepSeekEndpoint(null), Is.False);
    }

    [Test]
    public void VisionModelFallsBackToFlashForTextOnlyModels()
    {
        Assert.That(DeepSeekCatalog.AcceptsImages(DeepSeekCatalog.DefaultModel), Is.True);
        Assert.That(DeepSeekCatalog.AcceptsImages(" DeepSeek-V4-Pro "), Is.False);
        Assert.That(DeepSeekCatalog.ResolveVisionModelId(DeepSeekCatalog.ProModel), Is.EqualTo(DeepSeekCatalog.DefaultModel));
        Assert.That(DeepSeekCatalog.ResolveVisionModelId("  "), Is.EqualTo(DeepSeekCatalog.DefaultModel));
        Assert.That(DeepSeekCatalog.ResolveVisionModelId(" deepseek-flash "), Is.EqualTo("deepseek-flash"));
    }

    [Test]
    public void RequestToDeepSeekDisablesThinkingAndAuthenticatesWithBearerKey()
    {
        var endpoint = CustomOpenAIClient.ResolvedEndpointUrl(DeepSeekCatalog.BaseUrl)!;
        Assert.That(endpoint.AbsoluteUri, Is.EqualTo("https://api.deepseek.com/chat/completions"));

        using var req = CustomOpenAIClient.BuildHttpRequest(Payload(), endpoint);
        Assert.That(req.Headers.GetValues("Authorization").Single(), Is.EqualTo("Bearer sk-test"));

        using var doc = RequestBody(endpoint);
        var root = doc.RootElement;
        Assert.That(root.GetProperty("model").GetString(), Is.EqualTo("deepseek-flash"));
        Assert.That(root.GetProperty("thinking").GetProperty("type").GetString(), Is.EqualTo("disabled"));
    }

    [Test]
    public void RequestToOtherEndpointsNeverCarriesTheDeepSeekThinkingOption()
    {
        foreach (var url in new[] { "https://openrouter.ai/api/v1", "https://api.example.com/v1", "http://127.0.0.1:11434/v1" })
        {
            using var doc = RequestBody(CustomOpenAIClient.ResolvedEndpointUrl(url)!);
            Assert.That(doc.RootElement.TryGetProperty("thinking", out _), Is.False, url);
        }
    }

    [Test]
    public void KeyValidationUsesReadOnlyModelsEndpointWithoutOpenRouterHeaders()
    {
        using var req = ApiKeyValidator.BuildRequest(ApiKeyValidationTarget.DeepSeek, " sk-test ");
        Assert.That(req, Is.Not.Null);
        Assert.That(req!.Method, Is.EqualTo(HttpMethod.Get));
        Assert.That(req.RequestUri?.AbsoluteUri, Is.EqualTo("https://api.deepseek.com/models"));
        Assert.That(req.Headers.GetValues("Authorization").Single(), Is.EqualTo("Bearer sk-test"));
        Assert.That(req.Headers.Contains("X-Title"), Is.False);
        Assert.That(req.Content, Is.Null);

        Assert.That(ApiKeyValidator.BuildRequest(ApiKeyValidationTarget.DeepSeek, "   "), Is.Null);
    }

    [Test]
    public void KeyValidationMapsRejectedAndInsufficientBalance()
    {
        Assert.That(ApiKeyValidator.Interpret(200, "{}", LLMProviderChoice.DeepSeek).Status, Is.EqualTo(ApiKeyCheckStatus.Valid));
        Assert.That(ApiKeyValidator.Interpret(401, "{}", LLMProviderChoice.DeepSeek).Status, Is.EqualTo(ApiKeyCheckStatus.Rejected));
        Assert.That(ApiKeyValidator.Interpret(402, "{}", LLMProviderChoice.DeepSeek).Status, Is.EqualTo(ApiKeyCheckStatus.NoCredits));
    }

    [Test]
    public void ProviderDiagnosticsRequireKeyAndModel()
    {
        var noKey = DiagnosticsReport.DiagnoseProvider(
            LLMProviderChoice.DeepSeek, false, false, false, false, null, null, null,
            hasDeepSeekKey: false, deepSeekModelId: "deepseek-flash");
        Assert.That(noKey.IsReady, Is.False);
        Assert.That(noKey.ProblemMessage, Does.Contain("DeepSeek API key"));

        var noModel = DiagnosticsReport.DiagnoseProvider(
            LLMProviderChoice.DeepSeek, false, false, false, false, null, null, null,
            hasDeepSeekKey: true, deepSeekModelId: " ");
        Assert.That(noModel.IsReady, Is.False);

        var ready = DiagnosticsReport.DiagnoseProvider(
            LLMProviderChoice.DeepSeek, false, false, false, false, null, null, null,
            hasDeepSeekKey: true, deepSeekModelId: "deepseek-flash");
        Assert.That(ready.IsReady, Is.True);
        Assert.That(ready.Summary, Is.EqualTo("ready (deepseek-flash)"));
    }

    [Test]
    public void OtherProvidersKeysDoNotSatisfyDeepSeekSetup()
    {
        Assert.That(DiagnosticsReport.NeedsProviderSetup(
            LLMProviderChoice.DeepSeek, true, true, true, true, hasDeepSeekKey: false), Is.True);
        Assert.That(DiagnosticsReport.NeedsProviderSetup(
            LLMProviderChoice.DeepSeek, false, false, false, false, hasDeepSeekKey: true), Is.False);

        Assert.That(DiagnosticsReport.NeedsSetup(
            LLMProviderChoice.DeepSeek, true, true, true, true, null, null), Is.True);
        Assert.That(DiagnosticsReport.NeedsSetup(
            LLMProviderChoice.DeepSeek, false, false, false, false, null, null, hasDeepSeekKey: true), Is.False);
    }

    [Test]
    public void HeadlessRunReadsDeepSeekProviderIntoItsOwnSecretAccount()
    {
        var env = new Dictionary<string, string>
        {
            [HeadlessEnvironment.ProviderVar] = "deepseek",
            [HeadlessEnvironment.ApiKeyVar] = "sk-test"
        };
        Assert.That(HeadlessEnvironment.TryRead(k => env.GetValueOrDefault(k), out var config, out var error), Is.True, error);
        Assert.That(config!.Provider, Is.EqualTo(LLMProviderChoice.DeepSeek));
        Assert.That(config.Account, Is.EqualTo(SecretAccount.DeepSeek));
    }
}
