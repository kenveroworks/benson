using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Networking;

namespace Benson.Core.Brain;

/// <summary>
/// A yes or no from the user's own model about a sentence that is still being said. A no costs nothing but the head start,
/// so everything that goes wrong is a no. The words are those of the Mac app, where they were tried on many sentences.
/// </summary>
internal enum EarlyQuestion
{
    /// <summary>Opening it is where the request begins.</summary>
    IsFirstStep,
    /// <summary>The request goes on in this app.</summary>
    IsNeeded,
    /// <summary>The words that were written down are another command that was heard wrong (<see cref="SystemViews"/>).</summary>
    WasHeardWrong
}

internal static class EarlyQuestions
{
    private const int LongestSentence = 300;

    public static string Instructions(this EarlyQuestion question) => (question == EarlyQuestion.WasHeardWrong
        ? """
          Speech recognition wrote down what someone said to the assistant on their computer, and it can mishear a word. Did they most likely say the other sentence?
          No if the words make sense as they are and ask for something else, such as an app, a file or a setting of that name, or sharing, closing or sorting something. No if you doubt it.
          Answer with one word: yes or no.
          """
        : question == EarlyQuestion.IsFirstStep
        ? """
          Someone is talking to the assistant on their computer. The sentence is not finished, so you hear only its beginning. To save time, the assistant can open the named app or site now. Would that be the first step of what the person asks for?
          No if the first step is something else, such as answering, drawing, writing or typing, or making something about it. No if they only mention it, ask about it, want it closed or left alone, want it later, or are passing words on for someone else.
          Answer with one word: yes or no.
          """
        : """
          You hear the beginning of what someone says to the assistant on their computer; the rest is still to come. Will the assistant have to work in the named app itself to do what is asked so far? If so, it can start that app in the background now.
          No if the name is only something to search for, read about, write or type, if it is only mentioned or asked about, if it is to be closed or left alone, or if you doubt it.
          Answer with one word: yes or no.
          """).ReplaceLineEndings("\n");

    public static string Words(this EarlyQuestion question, string name, string said) => question == EarlyQuestion.WasHeardWrong
        ? $"Written down: \"{said}\"\nThe other sentence: \"{name}\""
        : $"{(question == EarlyQuestion.IsFirstStep ? "App or site" : "App")}: {name}\nWords so far: \"{(said.Length > LongestSentence ? said[..LongestSentence] : said)}\u2026\"";

    /// <summary>Only a clear yes is one.</summary>
    public static bool IsYes(string answer)
    {
        int from = 0;
        while (from < answer.Length && !char.IsLetter(answer[from])) from++;
        int to = from;
        while (to < answer.Length && char.IsLetter(answer[to])) to++;
        return answer[from..to].Equals("yes", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>An answer as it was written, and what it cost.</summary>
internal readonly record struct EarlyReply(string Text, int InputTokens, int OutputTokens, double CostUsd);

/// <summary>Sends a short question through OpenRouter, for any model there.</summary>
internal sealed class EarlyQuestionClient(HttpClient? http = null)
{
    public static readonly Uri Url = new($"{OpenRouterCatalog.BaseUrl}/chat/completions");
    public static Uri UrlFor(string key) => new($"{OpenRouterCatalog.BaseUrlFor(key)}/chat/completions");
    /// <summary>For a yes or no.</summary>
    public const int YesOrNoTokens = 20;
    private const int WaitsMs = 4_000;

    private readonly HttpClient _http = http ?? LlmNetworking.CreateHardenedClient(TimeSpan.FromSeconds(6));

    /// <param name="effort">How much it thinks first. Null: not at all.</param>
    public static JsonObject Body(string instructions, string words, int maxTokens, string modelId, string? effort = null)
    {
        var body = new JsonObject
        {
            ["model"] = modelId,
            ["max_tokens"] = maxTokens,
            ["reasoning"] = new JsonObject { ["enabled"] = false },
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = instructions },
                new JsonObject { ["role"] = "user", ["content"] = words }
            }
        };
        if (effort is not null)
        {
            body.Remove("reasoning");
            body["reasoning_effort"] = effort;
        }
        // Claude is asked the way it was tried, without it.
        else if (!OpenRouterCatalog.UsesAnthropicMessagesApi(modelId)) body["temperature"] = 0;
        OpenRouterRouting.For(modelId).PreferringLatency.AddTo(body);
        return body;
    }

    public static EarlyReply? ReplyFrom(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() is not { } text) return null;
            if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return new(text, 0, 0, 0);
            int Tokens(string name) => usage.TryGetProperty(name, out var value) && value.TryGetInt32(out int count) ? count : 0;
            return new(text, Tokens("prompt_tokens"), Tokens("completion_tokens"), OpenRouterCatalog.ReportedCostUsd(usage, Url) ?? 0);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Null when nothing came back in time.</summary>
    public async Task<EarlyReply?> AskAsync(string instructions, string words, int maxTokens, string modelId, string key, string? effort = null)
    {
        using var stop = new CancellationTokenSource(WaitsMs);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, UrlFor(key))
            {
                Content = new StringContent(Body(instructions, words, maxTokens, modelId, effort).ToJsonString(LlmNetworking.JsonOptions), Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            request.Headers.TryAddWithoutValidation("X-Title", OpenRouterCatalog.AppTitle);
            request.Headers.TryAddWithoutValidation("HTTP-Referer", OpenRouterCatalog.AppReferer);
            Security.BensonPro.Mark(request, command: null, isBeside: true);
            using var response = await _http.SendAsync(request, stop.Token).ConfigureAwait(false);
            return response.StatusCode == System.Net.HttpStatusCode.OK ? ReplyFrom(await response.Content.ReadAsStringAsync(stop.Token).ConfigureAwait(false)) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or FormatException)
        {
            return null;
        }
    }
}
