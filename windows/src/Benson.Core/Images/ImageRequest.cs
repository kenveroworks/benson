using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;

namespace Benson.Core.Images;

public enum ImageKind { Png, Jpeg, Webp }

public enum ImageProblem { NoKey, DailyLimit, NoPicture, NotKept, NoWallpaper }

internal sealed class ImageException(ImageProblem problem) : Exception(problem.ToString())
{
    public ImageProblem Problem => problem;
}

/// <summary>An image as it goes out and comes back.</summary>
/// <param name="Memory">What its maker wants to get back, as it is, when the image is changed.</param>
internal sealed record ImageData(byte[] Bytes, ImageKind Kind, string? Memory = null)
{
    public string FileEnding => Kind switch { ImageKind.Jpeg => "jpg", ImageKind.Webp => "webp", _ => "png" };
    public string Address => $"data:image/{Kind.ToString().ToLowerInvariant()};base64,{Convert.ToBase64String(Bytes)}";

    /// <summary>By what the file begins with, whatever it is called. Null for anything else.</summary>
    public static ImageKind? KindOf(ReadOnlySpan<byte> file) =>
        file.StartsWith<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? ImageKind.Png
        : file.StartsWith<byte>([0xFF, 0xD8, 0xFF]) ? ImageKind.Jpeg
        : file.Length >= 12 && file.StartsWith("RIFF"u8) && file[8..].StartsWith("WEBP"u8) ? ImageKind.Webp
        : null;
}

/// <summary>Has an image made, or one that is there changed. Only the words and that image go out.</summary>
/// <param name="Before">The image to change.</param>
internal sealed record ImageRequest(ImageModel Model, string Key, string Prompt, ImageData? Before = null, ImageQuality? Quality = null)
{
    public sealed record Reply(ImageData Picture, LLMTokenUsage Usage);

    /// <summary>The best ones think for up to two minutes.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);
    private const int MostBytes = 96 * 1024 * 1024;
    private static readonly Lazy<HttpClient> Http = new(static () => LlmNetworking.CreateHardenedClient(Longest));

    public Task<Reply> SendAsync(CancellationToken ct = default) => SideRequest.WithinAsync(Longest, async end =>
    {
        using var request = Request();
        using var response = await Http.Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, end).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw LLMClientException.HttpError((int)response.StatusCode, LlmNetworking.ScrubErrorBody(await LlmNetworking.ReadLimitedErrorBodyAsync(response.Content, 4_000, end).ConfigureAwait(false), Key));
        return ReplyIn(await LlmNetworking.ReadLimitedStringAsync(response.Content, MostBytes, end).ConfigureAwait(false), Model) ?? throw new ImageException(ImageProblem.NoPicture);
    }, ct);

    // ---------------- the request ----------------

    public Uri Address => new(Model.Provider == ImageProvider.OpenRouter
        ? $"{OpenRouterCatalog.BaseUrlFor(Key)}/images"
        : $"https://api.openai.com/v1/images/{(Before is null ? "generations" : "edits")}");

    public JsonObject Body()
    {
        var body = new JsonObject { ["model"] = Model.Id, ["prompt"] = Prompt };
        if (Model.Provider == ImageProvider.OpenRouter)
        {
            // Only companies that keep nothing.
            body["provider"] = new JsonObject { ["zdr"] = true, ["data_collection"] = "deny" };
            if (Model.HasQualities) body["resolution"] = (Quality ?? ImageQuality.Automatic).Resolution;
            if (Before is null) return body;
            body["input_references"] = new JsonArray(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = Before.Address } });
            if (Before.Memory is { } memory) body["image_edit_details"] = new JsonArray(JsonNode.Parse(memory));
            return body;
        }
        body["size"] = "auto";
        body["quality"] = (Quality ?? ImageQuality.Automatic).Rendering;
        body["output_format"] = "jpeg";
        if (Before is null) return body;
        body["images"] = new JsonArray(new JsonObject { ["image_url"] = Before.Address });
        body["store"] = false;
        if (Before.Memory is { } state) body["encrypted_edit_state"] = state;
        return body;
    }

    public HttpRequestMessage Request()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Address)
        {
            Content = LlmNetworking.CreateSortedJsonContent(Body()), Version = System.Net.HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {Key}");
        if (Model.Provider == ImageProvider.OpenRouter)
        {
            request.Headers.TryAddWithoutValidation("X-Title", OpenRouterCatalog.AppTitle);
            request.Headers.TryAddWithoutValidation("HTTP-Referer", OpenRouterCatalog.AppReferer);
        }
        return request;
    }

    // ---------------- the answer ----------------

    /// <summary>Null when there is no image in it.</summary>
    public static Reply? ReplyIn(string json, ImageModel model)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (Part(root, "data") is not { ValueKind: JsonValueKind.Array } data || data.EnumerateArray().FirstOrDefault() is not { ValueKind: JsonValueKind.Object } item
                || Part(item, "b64_json") is not { ValueKind: JsonValueKind.String } text || !text.TryGetBytesFromBase64(out byte[]? bytes) || ImageData.KindOf(bytes) is not { } kind) return null;
            var usage = Part(root, "usage");
            if (model.Provider == ImageProvider.OpenRouter)
            {
                string? entry = Part(item, "image_edit_details") is { ValueKind: JsonValueKind.Array } details && details.EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Object } first ? first.GetRawText() : null;
                double usd = usage is { } told && OpenRouterCatalog.ReportedCostUsd(told, new Uri("https://openrouter.ai")) is { } cost ? cost : 0;
                return new(new(bytes, kind, entry), new(InputTokens: Count(usage, "prompt_tokens"), OutputTokens: Count(usage, "completion_tokens"), EstimatedUsd: usd));
            }
            int asked = Count(usage, "input_tokens"), made = Count(usage, "output_tokens"), seen = Math.Min(asked, Count(Part(usage, "input_tokens_details"), "image_tokens"));
            string? state = Part(item, "encrypted_edit_state") is { ValueKind: JsonValueKind.String } kept && kept.GetString() is { Length: > 0 } words ? words : null;
            return new(new(bytes, kind, state), new(InputTokens: asked, OutputTokens: made, EstimatedUsd: ((asked - seen) * 5.0 + seen * 8.0 + made * 30.0) / 1_000_000));
        }
        catch (JsonException) { return null; }
    }

    private static JsonElement? Part(JsonElement? owner, string name) => owner is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var part) ? part : null;
    private static int Count(JsonElement? owner, string name) => Part(owner, name) is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out int count) ? Math.Max(0, count) : 0;

    // ---------------- when it does not work ----------------

    /// <summary>For the user, in plain words.</summary>
    public static string Explain(Exception error)
    {
        if (BensonPro.ProblemIn(error) is { } problem) return BensonPro.Text(problem);
        switch (error)
        {
            case ImageException { Problem: ImageProblem.NoKey }: return "Images need an OpenRouter or OpenAI key. Add one in Settings > Model.";
            case ImageException { Problem: ImageProblem.DailyLimit }: return "Today\u2019s spending limit is reached.";
            case ImageException { Problem: ImageProblem.NoPicture }: return "No image came back. Try again, or say it in other words.";
            case ImageException { Problem: ImageProblem.NotKept }: return "The image could not be saved on this computer.";
            case ImageException { Problem: ImageProblem.NoWallpaper }: return "Your wallpaper could not be read. Say what it should show instead.";
            case LLMClientException { Kind: LLMClientErrorKind.HttpError } http:
                string said = (http.Detail ?? string.Empty).ToLowerInvariant();
                bool Says(params string[] words) => words.Any(word => said.Contains(word, StringComparison.Ordinal));
                if (Says("moderation", "content_policy", "content policy", "safety")) return "The AI turned this one down. Say it in other words.";
                if (Says("must be verified")) return "OpenAI makes images only for organizations it has verified. You can do that in your OpenAI account.";
                if (http.StatusCode == 402 || Says("insufficient_quota", "billing_hard_limit")) return "Your AI account has no credit left.";
                if (Says("key_limit")) return "Your OpenRouter key has reached its limit.";
                if (http.StatusCode == 404) return "This image model isn\u2019t available for your key. Pick another one in Settings > Model.";
                break;
        }
        return LlmErrorClassifier.KindOf(error) == LlmErrorKind.Timeout ? "The image took too long. Try again." : SideRequest.Explain(error);
    }
}
