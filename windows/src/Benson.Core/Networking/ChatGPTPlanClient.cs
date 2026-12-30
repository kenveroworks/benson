using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Networking;

public enum ChatGPTPlanProblem
{
    SignInNeeded,
    /// <summary>The plan's own limit, or the one the user has set for Benson. OpenAI does not say which.</summary>
    LimitReached,
    /// <summary>This account, workspace or region may not use its plan in other apps.</summary>
    NotAllowed
}

/// <summary>Why the ChatGPT plan did not answer, where waiting or trying again does not help.</summary>
public sealed partial class ChatGPTPlanException(ChatGPTPlanProblem problem) : Exception(problem switch
{
    ChatGPTPlanProblem.SignInNeeded => "Benson is not signed in to ChatGPT.",
    ChatGPTPlanProblem.LimitReached => "A ChatGPT usage limit was reached.",
    _ => "This ChatGPT account does not allow Benson to use its plan."
})
{
    public ChatGPTPlanProblem Problem { get; } = problem;

    internal static bool IsPlanCode(string code) =>
        code.StartsWith("subscription_sharing_", StringComparison.Ordinal) || code.StartsWith("chatpass_", StringComparison.Ordinal);

    /// <summary>
    /// Replaces a failure of the plan route by what it means. Everything else stays as it is and is handled like the same failure
    /// of any provider.
    /// </summary>
    public static Exception Explained(Exception error)
    {
        int? status;
        string code;
        switch (error)
        {
            case LLMClientException { Kind: LLMClientErrorKind.HttpError } http:
                // {"error":{"code":"..."}}, or a sentence with the code in it under "detail".
                (status, code) = (http.StatusCode, PlanCode().Match(http.Detail ?? string.Empty).Value);
                break;
            case LLMClientException { Kind: LLMClientErrorKind.ServerStreamError } stream:
                (status, code) = (null, stream.ErrorType ?? string.Empty);
                break;
            default:
                return error;
        }
        switch (code)
        {
            case "subscription_sharing_usage_limit_exceeded" or "subscription_sharing_workplace_individual_usage_limit_exceeded":
                return new ChatGPTPlanException(ChatGPTPlanProblem.LimitReached);
            case "subscription_sharing_user_not_eligible" or "chatpass_v2_scope_not_authorized" or "chatpass_v2_invalid_authorization_context":
                return new ChatGPTPlanException(ChatGPTPlanProblem.NotAllowed);
            case "subscription_sharing_invalid_user":
                return new ChatGPTPlanException(ChatGPTPlanProblem.SignInNeeded);
            case "subscription_sharing_usage_unavailable" or "subscription_sharing_user_unavailable":
                // OpenAI could not look it up just now. This is what the retries wait for.
                return LLMClientException.ServerStreamError("overloaded_error", "ChatGPT could not check the plan");
        }
        if (IsPlanCode(code)) return LLMClientException.ServerStreamError("invalid_request_error", code);
        return status switch
        {
            401 => new ChatGPTPlanException(ChatGPTPlanProblem.SignInNeeded),
            403 => new ChatGPTPlanException(ChatGPTPlanProblem.NotAllowed),
            _ => error
        };
    }

    [GeneratedRegex("(?:subscription_sharing|chatpass)_[a-z0-9_]+")]
    private static partial Regex PlanCode();
}

/// <summary>
/// Shapes a request the way the ChatGPT plan route takes it (developers.openai.com/siwc, "Preview limitations", checked December
/// 2026). It is the Responses API with a few fields refused and tools only inside a namespace.
/// </summary>
internal static class ChatGPTPlanRequest
{
    /// <summary>The route turns down bodies over about 1 MB, which a few screenshots reach.</summary>
    public const int MaxBodyBytes = 1_000_000;
    /// <summary>Groups Benson's requests, so that OpenAI finds what it has cached of the last one. New at each start of the app.</summary>
    public static readonly string SessionId = Guid.NewGuid().ToString();
    public const string SessionHeader = "session-id";

    public static (HttpContent Body, long Bytes, IReadOnlyList<ConversationMessage> Messages) Body(LLMRequestPayload payload, ChatGPTPlanOptions options)
    {
        List<ConversationMessage> messages = [.. payload.Messages];
        while (true)
        {
            var content = LlmNetworking.CreateSortedJsonContent(Fields(payload with { Messages = messages }, options));
            long bytes = content.Headers.ContentLength ?? 0;
            if (bytes <= MaxBodyBytes || !DropPictures(messages, bytes - MaxBodyBytes)) return (content, bytes, messages);
            content.Dispose();
        }
    }

    public static JsonObject Fields(LLMRequestPayload payload, ChatGPTPlanOptions options)
    {
        var body = OpenAIClient.BuildRequestNode(payload, options.Effort(payload.ReasoningEffort, payload.ModelId), stream: true, fastMode: false, imageDetailOverride: null);
        body.Remove("max_output_tokens");
        body["prompt_cache_key"] = SessionId;
        var tools = body["tools"];
        body.Remove("tools");
        body["tools"] = new JsonArray(new JsonObject
        {
            ["type"] = "namespace",
            ["name"] = "benson",
            ["description"] = "Act on this computer and answer the user.",
            ["tools"] = tools
        });
        // There is one tool, so this is the same as naming it.
        body["tool_choice"] = "required";
        if (options.FastMode) body["service_tier"] = ChatGPTPlanCatalog.FastServiceTier;
        return body;
    }

    /// <summary>
    /// Takes out the oldest pictures until <paramref name="bytes"/> are gone, but never the newest: that is the screen as it is
    /// now. False when nothing is left to take. The messages themselves stay as they are, for the conversation goes on with them.
    /// </summary>
    private static bool DropPictures(List<ConversationMessage> messages, long bytes)
    {
        List<int> withPictures = [.. Enumerable.Range(0, messages.Count).Where(index => messages[index].HasImage)];
        if (withPictures.Count == 0) return false;
        long gone = 0;
        foreach (int index in withPictures[..^1])
        {
            if (gone >= bytes) break;
            gone += messages[index].PicturesBase64().Sum(picture => (long)picture.Length);
            messages[index] = messages[index].Clone();
            messages[index].ClearImage();
        }
        int newest = withPictures[^1];
        if (gone > 0 || messages[newest].CloseUpBase64 is null) return gone > 0;
        messages[newest] = messages[newest].Clone();
        messages[newest].CloseUpBase64 = null;
        return true;
    }
}

/// <summary>
/// Runs Benson on the user's ChatGPT plan instead of an API key: OpenAI's Responses API, with the token of "Continue with
/// ChatGPT". Nothing here ever turns to an API key, so a used-up plan costs nothing.
/// </summary>
public sealed class ChatGPTPlanClient(ChatGPTSession session, ChatGPTPlanOptions options, OpenAIClient? openAI = null) : IJarvisLLMClient
{
    public const string Label = "ChatGPT";

    private readonly OpenAIClient _openAI = openAI ?? OpenAIClient.Shared;

    /// <summary>Opens the connection and replaces a token that is about to run out, while the user is still talking.</summary>
    public void PrewarmConnection(string? customBaseUrl = null)
    {
        _openAI.PrewarmConnection();
        _ = Task.Run(session.KeepFreshAsync);
    }

    /// <summary>The route only streams.</summary>
    public Task<LLMResponseResult> ExecutePlanAsync(LLMRequestPayload payload, CancellationToken ct = default) =>
        ExecutePlanStreamingAsync(payload, static _ => { }, onSayDelta: null, onIgnoreKnown: null, ct);

    public Task<LLMResponseResult> ExecutePlanStreamingAsync(LLMRequestPayload payload, Action<ActionStep> onActionReady, CancellationToken ct = default) =>
        ExecutePlanStreamingAsync(payload, onActionReady, onSayDelta: null, onIgnoreKnown: null, ct);

    public Task<LLMResponseResult> ExecutePlanStreamingAsync(
        LLMRequestPayload payload, Action<ActionStep> onActionReady, Action<string>? onSayDelta, CancellationToken ct = default) =>
        ExecutePlanStreamingAsync(payload, onActionReady, onSayDelta, onIgnoreKnown: null, ct);

    public async Task<LLMResponseResult> ExecutePlanStreamingAsync(
        LLMRequestPayload payload, Action<ActionStep> onActionReady, Action<string>? onSayDelta, Action<bool>? onIgnoreKnown, CancellationToken ct = default)
    {
        Task<LLMResponseResult> Attempt(string token) => AttemptAsync(payload, token, onActionReady, onSayDelta, onIgnoreKnown, ct);
        try
        {
            string token = await session.AccessTokenAsync(ct: ct).ConfigureAwait(false);
            try { return await Attempt(token).ConfigureAwait(false); }
            catch (LLMClientException ex) when (ex is { Kind: LLMClientErrorKind.HttpError, StatusCode: 401 })
            {
                // Turned down before its time, for example after the user signed out everywhere. One new token, one more try.
                token = await session.AccessTokenInsteadOfAsync(token, ct).ConfigureAwait(false);
            }
            return await Attempt(token).ConfigureAwait(false);
        }
        catch (LLMClientException ex) when (ChatGPTPlanException.Explained(ex) is var meant && !ReferenceEquals(meant, ex))
        {
            throw meant;
        }
    }

    private async Task<LLMResponseResult> AttemptAsync(
        LLMRequestPayload payload, string token, Action<ActionStep> onActionReady, Action<string>? onSayDelta, Action<bool>? onIgnoreKnown, CancellationToken ct)
    {
        long start = Stopwatch.GetTimestamp();
        var (body, _, _) = ChatGPTPlanRequest.Body(payload, options);
        using var request = OpenAIClient.CreateRequest(token, body, acceptSse: true);
        request.Headers.TryAddWithoutValidation(ChatGPTPlanRequest.SessionHeader, ChatGPTPlanRequest.SessionId);
        var result = await _openAI.StreamResponsesAsync(
            request, payload with { ApiKey = token }, fastMode: false, start, onActionReady, onSayDelta, onIgnoreKnown, ct).ConfigureAwait(false);
        // The plan has paid for it, so it counts neither as spending nor toward the daily limit.
        return result with { Usage = result.Usage with { EstimatedUsd = 0 } };
    }
}
