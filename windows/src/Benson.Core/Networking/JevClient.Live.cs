using System.Text.Json.Nodes;

namespace Benson.Core.Networking;

/// <summary>What the model says about something heard in Live.</summary>
public sealed record JevLiveAnswer(double NeedsDoing, double WantsWords, double IsOver, int InputTokens, int LatencyMs, double? CostUsd);

public sealed partial class JevClient
{
    /// <summary>Word for word as on the Mac: right on 55 of 55 sentences made up for it, in three languages, for the first question, and on 54 for the second.</summary>
    internal static JsonObject LiveQuestions() => new()
    {
        ["needs_doing"] = new JsonObject
        {
            ["type"] = "noul",
            ["instructions"] = "The speaker is in a live talk with an assistant on their computer. Determine whether the assistant now has to do something on the computer for them: open, close, click, type, scroll, play, change, find, save, send, set, remind, draw on the screen (circle, underline, highlight or point at something there), or look something up on the web or in their files, mail, calendar or apps. It is false when talking is enough: a question that general knowledge or a look at what is on the screen answers, an opinion, small talk, thinking aloud, or something they only might do later."
        },
        ["wants_words"] = new JsonObject
        {
            ["type"] = "noul",
            ["instructions"] = "The speaker is in a live talk with an assistant on their computer. Determine whether they expect to hear something back: they ask a question, want an opinion, an explanation or an idea, or are chatting. It is false when they only give an order whose result they will see on the screen, or are talking to somebody else."
        },
        ["is_over"] = new JsonObject
        {
            ["type"] = "noul",
            ["instructions"] = "The speaker is in a live talk with an assistant on their computer. Determine whether they now want the assistant itself to stop listening and this talk to end: they tell it to sleep, to go away, to switch itself off or to end the talk, or say goodbye to it, also when they stumble over the words. It is false when something else is to stop, close, pause or end, such as a video, a timer, an app, a call or what it is doing just now, when it is only to be quiet, when they only thank it, and when they say goodbye to somebody else."
        }
    };

    /// <param name="before">What the speaker asked for just before, and what they were answered.</param>
    internal static string BuildLiveRequestJson(string said, string? before, string? reply, string name, string frontmostApp, bool viaOpenRouter)
    {
        string state = $"Assistant name: {name}\nActive {HostPlatform.OsName} app: {frontmostApp}\n";
        if (before is not null) state += $"What the speaker asked the assistant just before: {before[..Math.Min(before.Length, 300)]}\n";
        if (reply is not null) state += $"What the assistant said last: {reply[Math.Max(0, reply.Length - 300)..]}\n";
        var body = new JsonObject { ["model"] = viaOpenRouter ? OpenRouterModelId : LatestModelId, ["state"] = state + $"Transcript: {said}", ["questions"] = LiveQuestions() };
        // Only a place that stores nothing may answer.
        if (viaOpenRouter) body["provider"] = new JsonObject { ["data_collection"] = "deny", ["zdr"] = true };
        return body.ToJsonString(LlmNetworking.JsonOptions);
    }

    internal async Task<JevLiveAnswer?> DecideLiveAsync(string said, string? before, string? reply, string name, string frontmostApp, JevAccess access, CancellationToken ct = default)
    {
        string json = BuildLiveRequestJson(said, before, reply, name, frontmostApp, access.ViaOpenRouter);
        return await SendRawJsonAsync(json, includeVisionHeader: false, access, ct).ConfigureAwait(false) is { } came
            && ExtractNoul(came.Answers, "needs_doing") is { } needsDoing && ExtractNoul(came.Answers, "wants_words") is { } wantsWords
            ? new(needsDoing, wantsWords, ExtractNoul(came.Answers, "is_over") ?? 0, came.InputTokens, came.LatencyMs, came.CostUsd) : null;
    }
}
