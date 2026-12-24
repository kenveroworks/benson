namespace Benson.Core.Networking;

/// <summary>
/// Hosted OpenAI-compatible gateways offered as one-click presets for the Local / Custom endpoint.
/// A preset only fills in the Base URL and Model ID; the key, the request and the key check go
/// through <see cref="CustomOpenAIClient"/> and <see cref="ApiKeyValidator"/> like any custom URL.
/// </summary>
public static class CustomEndpointPresets
{
    /// <summary>AI/ML API (aimlapi.com), an OpenAI-compatible gateway. Keys: https://aimlapi.com/app/keys</summary>
    public const string AimlApiBaseUrl = "https://api.aimlapi.com/v1";

    /// <summary>Claude Haiku 5.5 through AI/ML API: vision, tool calling and streaming on chat/completions.</summary>
    public const string AimlApiModelId = "anthropic/claude-haiku-5.5";
}
