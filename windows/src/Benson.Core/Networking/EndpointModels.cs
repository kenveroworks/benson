using System.Net;
using System.Text.Json;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Networking;

/// <summary>For Settings: known local and custom servers, and which models the chosen one serves.</summary>
public static class EndpointModels
{
    public const string OllamaBaseUrl = "http://127.0.0.1:11434/v1";
    public static string PickAVisionModel => $"{AssistantName.Current} sends screenshots, so pick a vision model (for example Qwen-VL, GLM-4V or Pixtral).";
    public const string CoordinatesNote =
        "Click coordinate scale for custom models. Auto picks 0-1000 for Gemini, Qwen3+, Holo, and GUI-Owl; 0-1 for Moondream; exact pixels otherwise.";
    private const int MaxResponseBytes = 1024 * 1024;

    /// <summary>A server that Settings fills in with one press.</summary>
    public sealed record Preset(string Title, string BaseUrl, string ModelId, string? Tip = null)
    {
        public bool IsChosen(AppState state) => (state.CustomBaseUrl ?? string.Empty).Trim() == BaseUrl;

        public void Use(AppState state)
        {
            state.ProviderChoice = LLMProviderChoice.Custom;
            state.CustomBaseUrl = BaseUrl;
            state.CustomModelId = ModelId;
        }
    }

    public static IReadOnlyList<Preset> Presets { get; } =
    [
        new("Vercel DeepSeek 1k/s", "https://ai-gateway.vercel.sh/v1", "deepseek/deepseek-v4.1-flash-1017-ultrafast",
            "Vercel AI Gateway: deepseek-v4.1-flash-1017-ultrafast (~1,000 tok/s, needs a Vercel AI Gateway API key)"),
        new("Ollama", OllamaBaseUrl, "qwen3.5:9b"),
        new("LM Studio", "http://localhost:1234/v1", "local-model"),
        new("vLLM", "http://localhost:8000/v1", "Qwen/Qwen3.8-27B",
            "Local or SSH-tunneled vLLM / SGLang server (e.g. Qwen/Qwen3.8-27B or Hcompany/Holo3.1-35B-A3B)"),
        new("TrustedRouter", TrustedRouter.BaseUrl, OpenRouterCatalog.DeepSeekFlashModel,
            "Encrypted gateway to many models. Detect Models lists those that take screenshots (needs a TrustedRouter API key)")
    ];

    /// <summary>
    /// The server to ask. With none set, or the untouched default (OpenRouter, which has its own model list), it is Ollama on
    /// this computer. The user did not point Benson at that one, so the saved key never goes to it.
    /// </summary>
    public static (string BaseUrl, bool IsFallback) Target(string? configured)
    {
        string trimmed = (configured ?? string.Empty).Trim();
        if (trimmed.Length == 0) return (OllamaBaseUrl, true);
        bool isOpenRouter = Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Host.Equals("openrouter.ai", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".openrouter.ai", StringComparison.OrdinalIgnoreCase));
        return isOpenRouter ? (OllamaBaseUrl, true) : (trimmed, false);
    }

    /// <summary>Named for what it will do.</summary>
    public static string ButtonTitle(string? configured) => Target(configured).IsFallback ? "Detect Ollama" : "Detect Models";

    /// <summary>Null when that is no address of a server. A full address of its chat works too.</summary>
    public static Uri? ListUri(string? baseUrl)
    {
        const string chat = "/chat/completions";
        string trimmed = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (trimmed.EndsWith(chat, StringComparison.Ordinal)) trimmed = trimmed[..^chat.Length];
        return trimmed.Length > 0 && Uri.TryCreate($"{trimmed}/models", UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0
            ? TrustedRouter.IsEndpoint(uri) ? TrustedRouter.ModelsUri : uri
            : null;
    }

    /// <param name="Models">Empty when there is nothing to choose from; the note says why.</param>
    public sealed record Found(IReadOnlyList<string> Models, string BaseUrl, bool IsFallback, string Note)
    {
        /// <summary>Points Benson at an Ollama that was found, and fills in a model where none is set.</summary>
        public void Apply(AppState state)
        {
            if (Models.Count == 0) return;
            string current = (state.CustomModelId ?? string.Empty).Trim();
            if (IsFallback)
            {
                state.CustomBaseUrl = BaseUrl;
                if (!Models.Contains(current)) state.CustomModelId = Models[0];
            }
            else if (current.Length == 0)
            {
                state.CustomModelId = Models[0];
            }
        }

        /// <summary>The user picked one. Returns what to say about it.</summary>
        public string Choose(AppState state, string model)
        {
            state.CustomBaseUrl = BaseUrl;
            state.CustomModelId = model;
            return $"Selected model: {model}";
        }
    }

    public static async Task<Found> FindAsync(string? configured, ISecretStore secrets, HttpMessageHandler? handler = null)
    {
        var (baseUrl, isFallback) = Target(configured);
        Found Nothing(string note) => new([], baseUrl, isFallback, note);
        if (ListUri(baseUrl) is not { } uri) return Nothing("Enter a valid Base URL first");

        bool isLocal = CustomOpenAIClient.IsLocalEndpoint(uri);
        bool isTrustedRouter = TrustedRouter.IsEndpoint(uri);
        using var client = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = !isLocal })
        {
            Timeout = TimeSpan.FromSeconds(3),
            MaxResponseContentBufferSize = MaxResponseBytes
        };
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            // TrustedRouter's list is public, and the saved key can still be the one of another preset.
            string? key = isFallback || isTrustedRouter ? null : secrets.Load(SecretAccount.Custom);
            bool sendsKey = CustomOpenAIClient.ShouldAttachBearerKey(key, uri);
            if (sendsKey) request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {key}");
            using var response = await client.SendAsync(request).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return Nothing(sendsKey
                    ? $"The server at {uri.Host} rejected the saved API key. Save the correct key."
                    : $"The server at {uri.Host} needs an API key. Save it first.");
            if (!response.IsSuccessStatusCode) return Nothing($"Server responded HTTP {(int)response.StatusCode}");
            string list = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (Names(list) is not { } names)
                return Nothing("Server responded, but no OpenAI-style model list");
            // It says what each model can do: only those that take screenshots and call tools, as in the OpenRouter picker.
            if (isTrustedRouter) names = [.. OpenRouterCatalog.ParseModels(list).Select(model => model.Id)];
            return names.Count == 0
                ? Nothing("Server is running, but no models are loaded yet")
                : new Found(names, baseUrl, isFallback, $"Found {names.Count} model(s) on {uri.Host}");
        }
        // The last one: a server that names a character set nobody knows.
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException)
        {
            return Nothing(isFallback
                ? "No Ollama on localhost:11434. Set a Base URL to check another server."
                : $"No server reachable at {baseUrl}");
        }
    }

    /// <summary>Null when it is no list of models.</summary>
    internal static IReadOnlyList<string>? Names(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return null;
            var names = new List<string>();
            foreach (var model in data.EnumerateArray())
            {
                if (model.ValueKind == JsonValueKind.Object && model.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                    && id.GetString() is { Length: > 0 } name) names.Add(name);
            }
            return names;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
