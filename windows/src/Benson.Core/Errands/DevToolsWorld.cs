using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Benson.Core.Errands;

/// <summary>
/// Benson's own scripts in a page of a web view from the family of Chromium: in a world of their own, which the scripts of the
/// page can't reach, and only in its main frame. It speaks the protocol of the developer tools, as other programs that drive
/// a browser do.
/// </summary>
/// <param name="call">Calls a method with its parameters and gives back its result, both as JSON.</param>
/// <param name="script">What <see cref="IWebPages.Make"/> was given. It runs once in every page, at the latest before anything is asked there.</param>
public sealed class DevToolsWorld(Func<string, string, Task<string>> call, string script)
{
    private const string Name = "benson";
    private const string IsIn = "globalThis.__bensonIsIn === true";
    /// <summary>In a function, so that two that come at once still run it only once.</summary>
    private readonly string _enter = $"(() => {{ if ({IsIn}) return; globalThis.__bensonIsIn = true;\n{script}\n}})()";

    /// <summary>When a page is there.</summary>
    public Task EnterAsync() => WorldAsync();

    /// <summary>See <see cref="IWebPage.RunAsync"/>.</summary>
    public async Task<string?> RunAsync(string body) => await AskAsync(await WorldAsync().ConfigureAwait(false), $"(async () => {{\n{body}\n}})()").ConfigureAwait(false);

    /// <summary>A picture of what the page shows now, as a JPEG. Null when there is none.</summary>
    public async Task<byte[]?> PictureAsync()
    {
        // Without a part to show: that would be counted from the top of the page, not from where it is scrolled to.
        try { return (string?)(await CallAsync("Page.captureScreenshot", new JsonObject { ["format"] = "jpeg", ["quality"] = 70 }).ConfigureAwait(false))["data"] is { Length: > 0 } data ? Convert.FromBase64String(data) : null; }
        catch (Exception ex) when (ex is WebPageException or FormatException) { return null; }
    }

    /// <summary>The world of the page that is there now. The same one as before when it is still the same page.</summary>
    private async Task<long> WorldAsync()
    {
        var tree = await CallAsync("Page.getFrameTree", []).ConfigureAwait(false);
        if ((string?)tree["frameTree"]?["frame"]?["id"] is not { } frame) throw new WebPageException("the page is not ready");
        var made = await CallAsync("Page.createIsolatedWorld", new JsonObject { ["frameId"] = frame, ["worldName"] = Name }).ConfigureAwait(false);
        if (made["executionContextId"] is not JsonValue number || !number.TryGetValue(out long world)) throw new WebPageException("the page is not ready");
        // The script is long, so it is only sent where it is missing.
        if (await AskAsync(world, $"String({IsIn})").ConfigureAwait(false) != "true") await AskAsync(world, _enter).ConfigureAwait(false);
        return world;
    }

    private async Task<string?> AskAsync(long world, string expression)
    {
        var answer = await CallAsync("Runtime.evaluate", new JsonObject
        {
            // As if the user had asked for it, which is so. Without that a link for a new window does nothing.
            ["expression"] = expression, ["contextId"] = world, ["awaitPromise"] = true, ["returnByValue"] = true, ["userGesture"] = true
        }).ConfigureAwait(false);
        if (answer["exceptionDetails"] is JsonObject wrong) throw new WebPageException(Words(wrong));
        return answer["result"]?["value"] switch
        {
            null => null,
            JsonValue value when value.TryGetValue(out string? text) => text,
            JsonValue value when value.TryGetValue(out double number) => number.ToString(CultureInfo.InvariantCulture),
            var other => other.ToJsonString()
        };
    }

    /// <summary>What went wrong, without where in the script.</summary>
    private static string Words(JsonObject wrong)
    {
        string said = (string?)wrong["exception"]?["description"] ?? wrong["exception"]?["value"]?.ToString() ?? (string?)wrong["text"] ?? string.Empty;
        string first = said.Split('\n')[0].Trim();
        return first.Length > 0 ? first : "that did not work";
    }

    private async Task<JsonObject> CallAsync(string method, JsonObject told)
    {
        string answer;
        // The page went elsewhere, or its browser is gone.
        try { answer = await call(method, told.ToJsonString()).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not (WebPageException or OperationCanceledException or OutOfMemoryException)) { throw new WebPageException("the page is not ready"); }
        try { return JsonNode.Parse(answer) as JsonObject ?? throw new WebPageException("the page did not answer"); }
        catch (JsonException) { throw new WebPageException("the page did not answer"); }
    }
}
