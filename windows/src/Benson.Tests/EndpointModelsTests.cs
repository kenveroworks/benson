using System.Net;
using System.Text;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>"Detect Models" in Settings asks the server that the user set, or looks for Ollama, and sends that one no key.</summary>
[TestFixture]
public sealed class EndpointModelsTests
{
    private sealed class Server(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public Uri? Asked { get; private set; }
        public string? Key { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = request.RequestUri;
            Key = request.Headers.TryGetValues("Authorization", out var values) ? values.Single() : null;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private const string TwoModels = """{ "data": [ { "id": "qwen3.5:9b" }, { "id": "" }, { "name": "x" }, { "id": "holo3" } ] }""";

    private static InMemorySecretStore WithKey()
    {
        var secrets = new InMemorySecretStore();
        secrets.Save("the-key", SecretAccount.Custom);
        return secrets;
    }

    [Test]
    public void ItLooksForOllamaUnlessAServerIsSet()
    {
        foreach (var untouched in new[] { null, "", "   ", "https://openrouter.ai/api/v1", "https://OpenRouter.ai/api/v1/" })
        {
            Assert.That(EndpointModels.Target(untouched), Is.EqualTo((EndpointModels.OllamaBaseUrl, true)), $"[{untouched}]");
            Assert.That(EndpointModels.ButtonTitle(untouched), Is.EqualTo("Detect Ollama"));
        }
        foreach (var configured in new[] { "http://127.0.0.1:8000/v1", "http://localhost:1234/v1", "https://ai-gateway.vercel.sh/v1" })
        {
            Assert.That(EndpointModels.Target($" {configured} "), Is.EqualTo((configured, false)));
            Assert.That(EndpointModels.ButtonTitle(configured), Is.EqualTo("Detect Models"));
        }
        Assert.That(EndpointModels.Target("https://notopenrouter.ai/v1").IsFallback, Is.False, "a lookalike is not the default");
    }

    [Test]
    public void TheListIsNextToTheChat()
    {
        Assert.That(EndpointModels.ListUri("http://127.0.0.1:8000/v1")?.AbsoluteUri, Is.EqualTo("http://127.0.0.1:8000/v1/models"));
        Assert.That(EndpointModels.ListUri("http://localhost:11434/v1/")?.AbsoluteUri, Is.EqualTo("http://localhost:11434/v1/models"));
        Assert.That(EndpointModels.ListUri("http://127.0.0.1:8000/v1/chat/completions")?.AbsoluteUri, Is.EqualTo("http://127.0.0.1:8000/v1/models"));
        foreach (var none in new[] { null, "   ", "/", "ftp://localhost/v1", "qwen" }) Assert.That(EndpointModels.ListUri(none), Is.Null, $"[{none}]");
    }

    [Test]
    public async Task TheKeyGoesOnlyToTheServerThatTheUserSet()
    {
        var set = new Server(HttpStatusCode.OK, TwoModels);
        var found = await EndpointModels.FindAsync("http://127.0.0.1:8000/v1", WithKey(), set);
        Assert.That(found.Models, Is.EqualTo(new[] { "qwen3.5:9b", "holo3" }));
        Assert.That(found.Note, Is.EqualTo("Found 2 model(s) on 127.0.0.1"));
        Assert.That(set.Key, Is.EqualTo("Bearer the-key"));

        var ollama = new Server(HttpStatusCode.OK, TwoModels);
        await EndpointModels.FindAsync("", WithKey(), ollama);
        Assert.That(ollama.Asked?.AbsoluteUri, Is.EqualTo("http://127.0.0.1:11434/v1/models"));
        Assert.That(ollama.Key, Is.Null);

        var elsewhere = new Server(HttpStatusCode.OK, TwoModels);
        await EndpointModels.FindAsync("http://192.168.1.50:8000/v1", WithKey(), elsewhere);
        Assert.That(elsewhere.Key, Is.Null, "never in plaintext to another machine");
    }

    [Test]
    public async Task TrustedRouterListsOnlyModelsThatTakeScreenshotsAndCallTools()
    {
        const string list = """
            { "data": [
              { "id": "a/sees", "architecture": { "input_modalities": ["text", "image"], "output_modalities": ["text"] }, "supported_parameters": ["tools"] },
              { "id": "b/blind", "architecture": { "input_modalities": ["text"], "output_modalities": ["text"] }, "supported_parameters": ["tools"] },
              { "id": "c/no-tools", "architecture": { "input_modalities": ["text", "image"], "output_modalities": ["text"] }, "supported_parameters": [] }
            ] }
            """;
        var preset = EndpointModels.Presets.Single(p => p.Title == "TrustedRouter");
        var server = new Server(HttpStatusCode.OK, list);
        var found = await EndpointModels.FindAsync(preset.BaseUrl, WithKey(), server);
        Assert.That(found.Models, Is.EqualTo(new[] { "a/sees" }));
        Assert.That(server.Asked?.AbsoluteUri, Is.EqualTo("https://api.trustedrouter.com/v1/models?view=compact&output_modalities=text"));
        Assert.That(server.Key, Is.Null, "the list is public, and the saved key can be the one of another preset");
        Assert.That((await EndpointModels.FindAsync(preset.BaseUrl, WithKey(), new Server(HttpStatusCode.OK, "{}"))).Note,
            Is.EqualTo("Server responded, but no OpenAI-style model list"));

        // Other servers say only what a model is called, and a lookalike is another server.
        var lookalike = new Server(HttpStatusCode.OK, list);
        found = await EndpointModels.FindAsync("https://api.trustedrouter.com.example.com/v1", WithKey(), lookalike);
        Assert.That(found.Models, Is.EqualTo(new[] { "a/sees", "b/blind", "c/no-tools" }));
        Assert.That(lookalike.Asked?.AbsoluteUri, Is.EqualTo("https://api.trustedrouter.com.example.com/v1/models"));
    }

    [Test]
    public async Task ItSaysWhatIsWrong()
    {
        async Task<string> Note(HttpStatusCode status, string body, ISecretStore? secrets = null) =>
            (await EndpointModels.FindAsync("http://localhost:1234/v1", secrets ?? new InMemorySecretStore(), new Server(status, body))).Note;

        Assert.That(await Note(HttpStatusCode.Unauthorized, ""), Does.Contain("needs an API key"));
        Assert.That(await Note(HttpStatusCode.Forbidden, "", WithKey()), Does.Contain("rejected the saved API key"));
        Assert.That(await Note(HttpStatusCode.InternalServerError, ""), Is.EqualTo("Server responded HTTP 500"));
        Assert.That(await Note(HttpStatusCode.OK, "<html>"), Is.EqualTo("Server responded, but no OpenAI-style model list"));
        Assert.That(await Note(HttpStatusCode.OK, """{ "data": [] }"""), Is.EqualTo("Server is running, but no models are loaded yet"));
        Assert.That((await EndpointModels.FindAsync("nonsense", new InMemorySecretStore())).Note, Is.EqualTo("Enter a valid Base URL first"));
    }

    [Test]
    public void AnOllamaThatWasFoundIsUsed()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        state.CustomModelId = "not-there";
        var ollama = new EndpointModels.Found(["a", "b"], EndpointModels.OllamaBaseUrl, true, "");
        ollama.Apply(state);
        Assert.That((state.CustomBaseUrl, state.CustomModelId), Is.EqualTo((EndpointModels.OllamaBaseUrl, "a")));
        Assert.That(ollama.Choose(state, "b"), Is.EqualTo("Selected model: b"));
        Assert.That(state.CustomModelId, Is.EqualTo("b"));
        ollama.Apply(state);
        Assert.That(state.CustomModelId, Is.EqualTo("b"), "a model that is there stays");

        new EndpointModels.Found(["c"], "http://localhost:1234/v1", false, "").Apply(state);
        Assert.That((state.CustomBaseUrl, state.CustomModelId), Is.EqualTo((EndpointModels.OllamaBaseUrl, "b")), "a server that the user set changes nothing by itself");
    }
}
