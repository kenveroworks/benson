using System.Net.Http.Headers;
using System.Text.Json;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Networking;

/// <summary>A model the signed-in ChatGPT account may use.</summary>
/// <param name="Id">What a request names, such as "gpt-6-luna".</param>
/// <param name="Efforts">The <c>reasoning.effort</c> values it takes, in OpenAI's order. Empty when OpenAI does not say.</param>
/// <param name="OffersFastMode">Answers sooner and uses more of the plan (<c>service_tier: "priority"</c>).</param>
public sealed record ChatGPTPlanModel(string Id, string Name, IReadOnlyList<string>? Efforts = null, bool OffersFastMode = false)
{
    public IReadOnlyList<string> Efforts { get; init; } = Efforts ?? [];

    public bool Equals(ChatGPTPlanModel? other) =>
        other is not null && Id == other.Id && Name == other.Name && OffersFastMode == other.OffersFastMode && Efforts.SequenceEqual(other.Efforts);

    public override int GetHashCode() => HashCode.Combine(Id, Name, OffersFastMode, Efforts.Count);
}

/// <summary>The models of the signed-in account: <c>GET /v1/models</c> answers a ChatGPT token with that account's own list.</summary>
public static class ChatGPTPlanCatalog
{
    /// <summary>The one Benson uses with an OpenAI key too.</summary>
    public const string PreferredModelId = "gpt-6-luna";
    internal const string FastServiceTier = "priority";
    private const string Endpoint = "https://api.openai.com/v1/models";
    private const int LargestList = 4 * 1024 * 1024;
    private static readonly Lazy<HttpClient> SharedHttp = new(static () => LlmNetworking.CreateHardenedClient(TimeSpan.FromSeconds(15)));

    /// <summary>Models meant to be shown that can look at a screenshot, in OpenAI's order.</summary>
    public static IReadOnlyList<ChatGPTPlanModel> Parse(string json)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch (JsonException) { return []; }
        using (document)
        {
            var found = new List<ChatGPTPlanModel>();
            foreach (var model in Items(document.RootElement, "models"))
            {
                if (Text(model, "slug") is not { Length: > 0 } id || Text(model, "visibility") != "list") continue;
                if (Field(model, "supported_in_api") is { ValueKind: JsonValueKind.False }) continue;
                if (Field(model, "input_modalities") is { ValueKind: JsonValueKind.Array } sees
                    && !sees.EnumerateArray().Any(static kind => kind.ValueKind == JsonValueKind.String && kind.GetString() == "image")) continue;
                found.Add(new ChatGPTPlanModel(
                    id,
                    Text(model, "display_name") is { Length: > 0 } name ? name : OpenRouterCatalog.DisplayName(id),
                    [.. Items(model, "supported_reasoning_levels").Select(static level => Text(level, "effort")).OfType<string>()],
                    Items(model, "service_tiers").Any(static tier => Text(tier, "id") == FastServiceTier)));
            }
            return found;
        }
    }

    public static async Task<IReadOnlyList<ChatGPTPlanModel>> FetchAsync(ChatGPTSession session, HttpClient? http = null, CancellationToken ct = default)
    {
        string token = await session.AccessTokenAsync(ct: ct).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await (http ?? SharedHttp.Value).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string refusal = await LlmNetworking.ReadLimitedErrorBodyAsync(response.Content, 2048, ct).ConfigureAwait(false);
            throw ChatGPTPlanException.Explained(LLMClientException.HttpError((int)response.StatusCode, LlmNetworking.ScrubErrorBody(refusal, token)));
        }
        var models = Parse(await LlmNetworking.ReadLimitedStringAsync(response.Content, LargestList, ct).ConfigureAwait(false));
        return models.Count > 0 ? models : throw LLMClientException.InvalidResponse("No models in the ChatGPT list");
    }

    /// <summary>The chosen model while the account still has it, otherwise the best one to start with.</summary>
    public static string Selection(string chosen, IReadOnlyList<ChatGPTPlanModel> models)
    {
        if (models.Count == 0) return chosen.Length == 0 ? PreferredModelId : chosen;
        if (models.Any(model => model.Id == chosen)) return chosen;
        return (models.FirstOrDefault(static model => model.Id == PreferredModelId)
            ?? models.FirstOrDefault(static model => model.Id.Contains("luna", StringComparison.Ordinal)) ?? models[0]).Id;
    }

    private static JsonElement? Field(JsonElement owner, string name) =>
        owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out var value) ? value : null;

    private static string? Text(JsonElement owner, string name) => Field(owner, name) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    private static IEnumerable<JsonElement> Items(JsonElement owner, string name) =>
        Field(owner, name) is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray() : [];
}

/// <summary>How Benson's levels map to OpenAI's names for how long a model thinks.</summary>
public static class ChatGPTEffort
{
    private static readonly string[] Order = ["none", "minimal", "low", "medium", "high", "xhigh", "max"];

    /// <summary>The effort of one of Benson's levels on a model: the nearest one it takes, rather a lower than a higher one.</summary>
    public static string Value(ReasoningEffortLevel level, IReadOnlyList<string> offered, string modelId)
    {
        List<string> known = [.. offered.Where(Order.Contains).OrderBy(Rank)];
        if (known.Count == 0) return level.OpenAIValue(modelId);
        int wanted = Rank(level switch
        {
            ReasoningEffortLevel.Lowest => "none",
            ReasoningEffortLevel.Low => "low",
            ReasoningEffortLevel.Medium => "medium",
            _ => "high"
        });
        return known.LastOrDefault(effort => Rank(effort) <= wanted) ?? known[0];
    }

    private static int Rank(string effort) => Array.IndexOf(Order, effort);
}

/// <summary>What the user chose for their ChatGPT plan, taken along with each request.</summary>
/// <param name="OfferedEfforts">The efforts the model takes.</param>
public sealed record ChatGPTPlanOptions(IReadOnlyList<string>? OfferedEfforts = null, bool FastMode = false)
{
    public string Effort(ReasoningEffortLevel asked, string modelId) => ChatGPTEffort.Value(asked, OfferedEfforts ?? [], modelId);
}
