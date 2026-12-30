namespace Benson.Core.Networking;

/// <summary>
/// DeepSeek endpoint and model metadata. DeepSeek serves an OpenAI-compatible Chat Completions API, so requests
/// go through <see cref="CustomOpenAIClient"/> with the key stored under its own secret account.
/// </summary>
public static class DeepSeekCatalog
{
    public const string BaseUrl = "https://api.deepseek.com";
    public const string DefaultModel = "deepseek-flash";
    public const string ProModel = "deepseek-v4-pro";
    public const string KeyUrl = "https://platform.deepseek.com/api_keys";
    public const string BillingUrl = "https://platform.deepseek.com/top_up";

    private const string ApiHost = "api.deepseek.com";

    /// <summary>
    /// Stands wherever DeepSeek is chosen with its own key. The quick pick on OpenRouter is another way to the same model: that
    /// one never reaches DeepSeek itself.
    /// </summary>
    public const string Note =
        "Your requests and screenshots go straight to DeepSeek. Its privacy policy says that data is stored in China and may be used to train its models. " +
        "The DeepSeek quick pick through OpenRouter is ultrafast, and runs only at American companies that OpenRouter lists as zero data retention.";

    /// <summary>Thinking is always off here (see <see cref="CustomOpenAIClient"/>), and that is most of what Effort changes.</summary>
    public const string EffortNote = "With your own DeepSeek key the model answers without thinking first, so this changes little.";

    /// <summary>The models that Settings offers.</summary>
    public static IReadOnlyList<string> SuggestedModels { get; } = [DefaultModel, ProModel];

    /// <summary>
    /// Returns <see langword="true"/> only for <c>https://api.deepseek.com</c>, so DeepSeek-specific request
    /// options are never sent to another host that merely hosts a DeepSeek model.
    /// </summary>
    public static bool IsDeepSeekEndpoint(Uri? endpointUri) =>
        endpointUri is { IsAbsoluteUri: true } &&
        endpointUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
        endpointUri.Host.Equals(ApiHost, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Returns <see langword="true"/> when the model accepts screenshots. <c>deepseek-v4-pro</c> is text-only,
    /// so screen reading always uses <see cref="DefaultModel"/> regardless of the model chosen for planning.
    /// </summary>
    public static bool AcceptsImages(string? modelId) =>
        !string.Equals((modelId ?? string.Empty).Trim(), ProModel, StringComparison.OrdinalIgnoreCase);

    /// <summary>The model that reads the screen: the chosen model when it accepts images, else the default.</summary>
    public static string ResolveVisionModelId(string? modelId)
    {
        string trimmed = (modelId ?? string.Empty).Trim();
        return trimmed.Length > 0 && AcceptsImages(trimmed) ? trimmed : DefaultModel;
    }

    /// <summary>DeepSeek calls the newest Flash only "deepseek-flash".</summary>
    public static string DisplayName(string? modelId) => (modelId ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        DefaultModel or "" => "DeepSeek V4.1 Flash",
        ProModel => "DeepSeek V4 Pro",
        var other => OpenRouterCatalog.DisplayName(other)
    };

    /// <summary>What Settings says about the chosen model.</summary>
    public static string NoteFor(string? modelId) =>
        AcceptsImages(modelId) ? Note : $"{DisplayName(modelId)} can\u2019t see pictures, so {DisplayName(DefaultModel)} reads your screen. {Note}";

    /// <summary>
    /// US dollars per million tokens at DeepSeek itself (December 2026), or null for any other model. They double at its peak
    /// hours: 01:00 to 04:00 and 06:00 to 10:00 UTC, Monday to Friday.
    /// </summary>
    public static (double In, double Cached, double Out)? Price(string? modelId, DateTime utc)
    {
        double times = utc.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && utc.Hour is (>= 1 and < 4) or (>= 6 and < 10) ? 2 : 1;
        return (modelId ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            DefaultModel => (0.15 * times, 0.003 * times, 0.60 * times),
            ProModel => (0.66 * times, 0.022 * times, 1.98 * times),
            _ => null
        };
    }
}
