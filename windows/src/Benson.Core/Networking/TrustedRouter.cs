namespace Benson.Core.Networking;

/// <summary>
/// TrustedRouter, a gateway that Settings offers as a preset of the custom endpoint. It speaks the same Chat Completions API
/// as the others; only its list of models and its key check have addresses of their own.
/// </summary>
public static class TrustedRouter
{
    public const string BaseUrl = "https://api.trustedrouter.com/v1";

    /// <summary>The models that answer in text, in short rows: the whole list is over two megabytes. Anybody may read it.</summary>
    public static Uri ModelsUri { get; } = new($"{BaseUrl}/models?view=compact&output_modalities=text");

    /// <summary>Tells whether a key works. The list of models does not: it answers any key.</summary>
    public static Uri KeyUri { get; } = new($"{BaseUrl}/key");

    public static bool IsEndpoint(Uri? uri) =>
        uri is { IsAbsoluteUri: true } && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("api.trustedrouter.com", StringComparison.OrdinalIgnoreCase);
}
