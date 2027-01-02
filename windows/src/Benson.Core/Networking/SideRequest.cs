using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Networking;

/// <summary>
/// Asks the user's own AI something beside whatever Benson is doing: instructions, a question and pictures go in, plain text
/// comes out. No tools, no more of the screen than the pictures it is given, and the conversation with the user knows nothing
/// of it.
/// </summary>
public sealed record SideRequest(SideRequest.Route Through, string Instructions, string Text, IReadOnlyList<SideRequest.Picture> Pictures)
{
    /// <summary>How the model in use is reached.</summary>
    public enum Api
    {
        Messages,
        Responses,
        Chat,
        /// <summary>OpenAI on the user's ChatGPT plan. Its token is fetched when the question is asked.</summary>
        ChatGPTPlan
    }

    /// <param name="Plan">Who is signed in to ChatGPT, for <see cref="Api.ChatGPTPlan"/>.</param>
    public sealed record Route(Api Api, string ModelId, string Key, string? BaseUrl = null, ChatGPTSession? Plan = null)
    {
        /// <summary>Who is paid for it.</summary>
        public string Label { get; init; } = string.Empty;
    }

    /// <param name="Name">What the AI is told it is.</param>
    public sealed record Picture(string Name, byte[] Jpeg);

    /// <param name="WasCutOff">There was more, but no room for it.</param>
    public sealed record Reply(string Text, LLMTokenUsage? Usage = null, bool WasCutOff = false);

    /// <summary>One side of a talk with the AI.</summary>
    public sealed record Turn(bool IsUser, string Text);

    /// <param name="turns">The last one is what is asked now.</param>
    public SideRequest(Route through, string instructions, IReadOnlyList<Turn> turns) : this(through, instructions, turns[^1].Text, []) => Before = [.. turns.SkipLast(1)];

    /// <summary>What was said before the question.</summary>
    public IReadOnlyList<Turn> Before { get; init; } = [];
    public int MaxTokens { get; init; } = 2_000;
    /// <summary>Off: it answers at once, where the model can.</summary>
    public bool Thinks { get; init; } = true;
    /// <summary>For code: the likeliest next word, so that hardly a slip gets in. Only a model that is known to take it hears of it.</summary>
    public bool IsExact { get; init; }
    /// <summary>What it is counted as with Benson Pro. The same name again is the same command: one that is tried twice, or all that a background task asks.</summary>
    public string Command { get; init; } = BensonPro.NewCommand();

    private const int MostBytes = 2 * 1024 * 1024;
    private static readonly HttpClient Http = LlmNetworking.CreateHardenedClient(TimeSpan.FromSeconds(150));

    public async Task<Reply> SendAsync(CancellationToken ct = default)
    {
        if (Through is { Api: Api.ChatGPTPlan, Key.Length: 0 })
        {
            string token = Through.Plan is { } plan ? await plan.AccessTokenAsync(ct: ct).ConfigureAwait(false) : throw new ChatGPTPlanException(ChatGPTPlanProblem.SignInNeeded);
            return await (this with { Through = Through with { Key = token } }).SendAsync(ct).ConfigureAwait(false);
        }
        using var request = Request(out var url);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw LLMClientException.HttpError((int)response.StatusCode, LlmNetworking.ScrubErrorBody(await LlmNetworking.ReadLimitedErrorBodyAsync(response.Content, 2_000, ct).ConfigureAwait(false), Through.Key));
        return ReplyIn(await LlmNetworking.ReadLimitedStringAsync(response.Content, MostBytes, ct).ConfigureAwait(false), url);
    }

    // ---------------- the request ----------------

    internal HttpRequestMessage Request(out Uri url)
    {
        url = Through.Api switch
        {
            Api.Messages => AnthropicClient.ResolvedEndpointUrl(Through.BaseUrl),
            Api.Chat => CustomOpenAIClient.ResolvedEndpointUrl(Through.BaseUrl),
            _ => OpenAIClient.EndpointUri
        } ?? throw LLMClientException.InvalidEndpoint(PrivacyRedactor.RedactText(Through.BaseUrl ?? "(empty)"));
        if (Through.Api == Api.Chat) CustomOpenAIClient.ValidateEndpointSecurity(url, Through.Key, out _);
        var body = LlmNetworking.CreateSortedJsonContent(Body(url));
        var request = Through.Api switch
        {
            Api.Messages => AnthropicClient.CreateRequest(Through.Key, body, Through.BaseUrl, acceptSse: false, betaHeader: null),
            Api.Chat => CustomOpenAIClient.CreateRequest(url, Through.Key, body, acceptSse: false),
            _ => OpenAIClient.CreateRequest(Through.Key, body, acceptSse: Through.Api == Api.ChatGPTPlan)
        };
        BensonPro.Mark(request, Command, isBeside: false);
        if (Through.Api == Api.ChatGPTPlan) request.Headers.TryAddWithoutValidation(ChatGPTPlanRequest.SessionHeader, ChatGPTPlanRequest.SessionId);
        return request;
    }

    internal JsonObject Body(Uri url)
    {
        JsonObject[] said = [.. Before.Select(turn => new JsonObject { ["role"] = turn.IsUser ? "user" : "assistant", ["content"] = Content(turn) }), new JsonObject { ["role"] = "user", ["content"] = Content() }];
        var body = new JsonObject { ["model"] = Through.ModelId };
        switch (Through.Api)
        {
            case Api.Messages:
                body["max_tokens"] = MaxTokens;
                body["output_config"] = new JsonObject { ["effort"] = "low" };
                body["system"] = Instructions;
                body["messages"] = new JsonArray([.. said]);
                break;
            case Api.Chat:
                body["max_tokens"] = MaxTokens;
                body["messages"] = new JsonArray([new JsonObject { ["role"] = "system", ["content"] = Instructions }, .. said]);
                if (OpenRouterCatalog.IsOpenRouter(url))
                {
                    OpenRouterRouting.For(Through.ModelId).AddTo(body);
                    bool isQuickPick = body.ContainsKey("service_tier");
                    // A model that is told nothing thinks as long as its maker chose, and the answer has to fit in as well.
                    if (Thinks || IsExact && !isQuickPick) body["reasoning_effort"] = "low";
                    else body["reasoning"] = new JsonObject { ["effort"] = "none" };
                    if (IsExact && isQuickPick) body["temperature"] = 0.2;
                }
                // It always thinks, and that counts toward the limit as well.
                if (GeminiCatalog.IsGeminiEndpoint(url))
                {
                    body["max_tokens"] = MaxTokens + 4096;
                    body["reasoning_effort"] = GeminiCatalog.Effort(Through.ModelId, Thinks ? ReasoningEffortLevel.Low : ReasoningEffortLevel.Lowest);
                }
                // Told nothing, it thinks at high effort.
                if (DeepSeekCatalog.IsDeepSeekEndpoint(url))
                {
                    body["thinking"] = new JsonObject { ["type"] = "disabled" };
                    if (IsExact) body["temperature"] = 0.2;
                }
                break;
            default:
                // The plan takes no limit, and only answers in pieces.
                if (Through.Api == Api.Responses) body["max_output_tokens"] = MaxTokens;
                else body["stream"] = true;
                body["instructions"] = Instructions;
                body["input"] = new JsonArray([.. said]);
                body["reasoning"] = new JsonObject { ["effort"] = "low" };
                body["store"] = false;
                break;
        }
        return body;
    }

    private JsonNode Content(Turn turn) =>
        Through.Api is Api.Responses or Api.ChatGPTPlan ? new JsonArray(new JsonObject { ["type"] = turn.IsUser ? "input_text" : "output_text", ["text"] = turn.Text }) : JsonValue.Create(turn.Text)!;

    /// <summary>Text alone stays text. Each picture stands behind its name, and all of them before the question.</summary>
    private JsonNode Content()
    {
        bool isResponses = Through.Api is Api.Responses or Api.ChatGPTPlan;
        if (!isResponses && Pictures.Count == 0) return JsonValue.Create(Text)!;
        JsonObject Words(string text) => new() { ["type"] = isResponses ? "input_text" : "text", ["text"] = text };
        var parts = new JsonArray();
        foreach (var (name, jpeg) in Pictures)
        {
            string data = Convert.ToBase64String(jpeg), address = $"data:image/jpeg;base64,{data}";
            parts.Add(Words($"{name}:"));
            parts.Add(Through.Api switch
            {
                Api.Messages => new JsonObject { ["type"] = "image", ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/jpeg", ["data"] = data } },
                Api.Chat => new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = address } },
                _ => new JsonObject { ["type"] = "input_image", ["image_url"] = address }
            });
        }
        parts.Add(Words(Text));
        return parts;
    }

    // ---------------- the answer ----------------

    internal Reply ReplyIn(string json, Uri url)
    {
        if (Through.Api == Api.ChatGPTPlan) return Streamed(json);
        using var document = ParseOrNull(json);
        if (document?.RootElement is not { ValueKind: JsonValueKind.Object } root) return new(string.Empty);
        switch (Through.Api)
        {
            case Api.Messages:
                return new(TextOf(Items(root, "content"), "text"), AnthropicClient.ParseUsage(root, Through.ModelId, serverWebSearches: 0, url), TextIn(root, "stop_reason") == "max_tokens");
            case Api.Chat:
                string text = Items(root, "choices").Select(static c => c.ValueKind == JsonValueKind.Object && c.TryGetProperty("message", out var m) ? TextIn(m, "content") : null).FirstOrDefault() ?? string.Empty;
                return new(text, CustomOpenAIClient.ParseUsage(root, Through.ModelId, CustomOpenAIClient.IsLocalEndpoint(url), url), Items(root, "choices").Take(1).Any(static c => TextIn(c, "finish_reason") == "length"));
            default:
                return new(TextOf(Items(root, "output").SelectMany(static o => Items(o, "content")), "output_text"), OpenAIClient.ParseUsage(root, Through.ModelId), TextIn(root, "status") == "incomplete");
        }
    }

    /// <summary>What the plan answered, put together from its pieces. The plan has paid for it, so it costs nothing.</summary>
    private static Reply Streamed(string events)
    {
        var text = new StringBuilder();
        bool wasCutOff = false;
        foreach (string line in events.Split('\n').Where(static line => line.StartsWith("data:", StringComparison.Ordinal)))
        {
            using var document = ParseOrNull(line[5..]);
            if (document?.RootElement is not { ValueKind: JsonValueKind.Object } told) continue;
            if (TextIn(told, "type") == "response.output_text.delta") text.Append(TextIn(told, "delta"));
            wasCutOff |= told.TryGetProperty("response", out var response) && TextIn(response, "status") == "incomplete";
        }
        return new(text.ToString(), WasCutOff: wasCutOff);
    }

    private static JsonDocument? ParseOrNull(string json)
    {
        try { return JsonDocument.Parse(json); }
        catch (JsonException) { return null; }
    }

    private static IEnumerable<JsonElement> Items(JsonElement owner, string name) =>
        owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];

    private static string? TextIn(JsonElement owner, string name) =>
        owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;

    private static string TextOf(IEnumerable<JsonElement> parts, string kind) =>
        string.Concat(parts.Where(p => TextIn(p, "type") == kind).Select(static p => TextIn(p, "text")));

    // ---------------- when it does not work ----------------

    /// <summary>The AI was only busy, or the connection is gone for the moment.</summary>
    public static bool MayPass(Exception error) => LlmErrorClassifier.KindOf(error) is
        LlmErrorKind.RateLimited or LlmErrorKind.Overloaded or LlmErrorKind.ServerError or LlmErrorKind.Timeout or LlmErrorKind.Network or LlmErrorKind.Offline;

    /// <summary>Tries again when the AI was only busy, the connection dropped, or no answer came within <paramref name="longest"/>.</summary>
    /// <param name="waits">How long to wait before each new try.</param>
    public static async Task<Reply> PatientlyAsync(Func<CancellationToken, Task<Reply>> ask, TimeSpan? longest = null, IReadOnlyList<TimeSpan>? waits = null, CancellationToken ct = default)
    {
        Task<Reply> Once() => longest is { } limit ? WithinAsync(limit, ask, ct) : ask(ct);
        foreach (var wait in waits ?? [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(6)])
        {
            try { return await Once().ConfigureAwait(false); }
            catch (Exception ex) when (!ct.IsCancellationRequested && MayPass(ex) && LlmErrorClassifier.KindOf(ex) != LlmErrorKind.Offline) { }
            await Task.Delay(wait, ct).ConfigureAwait(false);
        }
        return await Once().ConfigureAwait(false);
    }

    /// <summary>What <paramref name="work"/> gives, or a timeout. <paramref name="work"/> ends then.</summary>
    internal static async Task<T> WithinAsync<T>(TimeSpan limit, Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        using var end = CancellationTokenSource.CreateLinkedTokenSource(ct);
        end.CancelAfter(limit);
        try { return await work(end.Token).WaitAsync(end.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("No answer came in time."); }
    }

    /// <summary>For the user, in plain words.</summary>
    public static string Explain(Exception error) => BensonPro.ProblemIn(error) is { } problem ? BensonPro.Text(problem) : LlmErrorClassifier.KindOf(error) switch
    {
        LlmErrorKind.InvalidKey or LlmErrorKind.Permission => "Your AI provider turned the key down.",
        LlmErrorKind.Billing => "Your AI account has no credit left.",
        LlmErrorKind.RateLimited or LlmErrorKind.Overloaded => "Your AI is busy. Try again in a moment.",
        LlmErrorKind.MissingKey => "No AI is set up.",
        LlmErrorKind.SignInNeeded or LlmErrorKind.PlanLimit or LlmErrorKind.PlanNotAllowed => error.Message,
        LlmErrorKind.Offline => "There is no internet connection.",
        _ => "Your AI did not answer. Try again."
    };
}
