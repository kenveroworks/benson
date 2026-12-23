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

    /// <summary>Model IDs offered as suggestions in Settings. Any other ID can still be typed in.</summary>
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
}
