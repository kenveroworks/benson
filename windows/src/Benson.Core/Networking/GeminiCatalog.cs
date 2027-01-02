using Benson.Core.Models;

namespace Benson.Core.Networking;

/// <summary>
/// Google's Gemini with the user's own key. Google serves an OpenAI-compatible Chat Completions API next to its own, so
/// requests go through <see cref="CustomOpenAIClient"/>, with the key under its own secret account. Everything here is from
/// Google's documentation of January 2027.
/// </summary>
public static class GeminiCatalog
{
    public const string BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai";
    public const string DefaultModel = "gemini-3.5-flash-lite";
    public const string HeliumModel = "gemini-helium";
    public const string KeyUrl = "https://aistudio.google.com/apikey";
    public const string BillingUrl = "https://aistudio.google.com/billing";
    public const string WhereKeys = "Get a key at aistudio.google.com/apikey.";

    private const string ApiHost = "generativelanguage.googleapis.com";

    /// <summary>Stands wherever a key is asked for: a key is free there, and what that means has to be read before it is pasted.</summary>
    public const string Note =
        "Your requests and screenshots go straight to Google. With a free key, Google may use them to improve its products, people may read them, and " +
        "only so many a day are answered. With billing turned on at Google, they are not used for that.";

    /// <summary>The models that Settings offers.</summary>
    public static IReadOnlyList<string> SuggestedModels { get; } = [DefaultModel, HeliumModel];

    /// <summary>Only Google itself, so nothing meant for it goes to another host that merely has a Gemini model.</summary>
    public static bool IsGeminiEndpoint(Uri? endpointUri) =>
        endpointUri is { IsAbsoluteUri: true } &&
        endpointUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
        endpointUri.Host.Equals(ApiHost, StringComparison.OrdinalIgnoreCase);

    public static string DisplayName(string? modelId) => (modelId ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        DefaultModel or "" => "Gemini 3.5 Flash-Lite",
        HeliumModel => "Gemini Helium",
        var other => OpenRouterCatalog.DisplayName(other)
    };

    /// <summary>
    /// How long it thinks. Gemini always thinks, and told nothing some of its models think long. "minimal" is the shortest;
    /// the models that Settings does not offer may turn it down, and every one takes "low".
    /// </summary>
    public static string Effort(string? modelId, ReasoningEffortLevel level) => level switch
    {
        ReasoningEffortLevel.Lowest => SuggestedModels.Contains((modelId ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase) ? "minimal" : "low",
        ReasoningEffortLevel.Medium => "medium",
        ReasoningEffortLevel.High or ReasoningEffortLevel.Max => "high",
        _ => "low"
    };

    /// <summary>US dollars per million tokens with billing turned on, or null for any other model. A free key costs nothing.</summary>
    public static (double In, double Cached, double Out)? Price(string? modelId) => (modelId ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        DefaultModel => (0.30, 0.03, 2.50),
        HeliumModel => (1.50, 0.075, 7.50),
        _ => null
    };

    /// <summary>
    /// Google answers a wrong key with HTTP 400, like a request it does not understand: "Please pass a valid API key", and
    /// "Invalid Auth key." for the newer kind of key.
    /// </summary>
    public static bool IsKeyProblem(int status, string? body) =>
        status == 400 && body is not null &&
        new[] { "valid api key", "api key not valid", "invalid auth key", "api_key_invalid", "api key expired" }.Any(words => body.Contains(words, StringComparison.OrdinalIgnoreCase));

    /// <summary>Google does not serve Gemini everywhere. That has nothing to do with the request either.</summary>
    public static bool IsPlaceProblem(int status, string? body) =>
        status == 400 && body?.Contains("location is not supported", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The usual reason is a free key, and waiting a few seconds does not help then.</summary>
    public const string LimitReached =
        "Your Gemini key has reached its limit for now. A free key gets only so many requests a minute and a day. Turn on billing at Google, or try again later.";
    public const string NotInThisPlace = "Google doesn\u2019t offer Gemini where you are. Pick another provider in Settings.";
}
