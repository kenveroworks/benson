using System.Text.Json.Serialization;

namespace Benson.Core.Models;

public enum ConversationRole
{
    User,
    Assistant
}

public sealed class ConversationMessage
{
    private byte[]? _imageJpeg;

    public ConversationRole Role { get; set; }
    public string Text { get; set; }

    public byte[]? ImageJpeg
    {
        get => _imageJpeg;
        set
        {
            _imageJpeg = value;
            if (value is null) ImageBase64 = CloseUpBase64 = null;
        }
    }

    public string? ImageBase64 { get; set; }
    public int? ImageWidth { get; set; }
    public int? ImageHeight { get; set; }

    /// <summary>A part of the picture once more and larger, see <see cref="Brain.CloseUp"/>.</summary>
    public string? CloseUpBase64 { get; set; }

    /// <summary>
    /// Anthropic per-message effort marker: when set on a user message, an effort-only <c>system</c> message with this
    /// <c>output_config.effort</c> value is sent right after it on this request and every later one so the level
    /// changes from this turn on while the cached prefix stays byte-identical.
    /// </summary>
    public string? EffortMarker { get; set; }

    public ConversationMessage(
        ConversationRole role,
        string text,
        byte[]? imageJpeg = null,
        string? imageBase64 = null,
        int? imageWidth = null,
        int? imageHeight = null,
        string? effortMarker = null)
    {
        Role = role;
        Text = text;
        _imageJpeg = imageJpeg;
        ImageBase64 = imageBase64 ?? (imageJpeg is not null ? Convert.ToBase64String(imageJpeg) : null);
        ImageWidth = imageWidth;
        ImageHeight = imageHeight;
        EffortMarker = effortMarker;
    }

    public bool HasImage => ImageBase64 is not null || _imageJpeg is not null;

    public void ClearImage()
    {
        _imageJpeg = null;
        ImageBase64 = CloseUpBase64 = null;
    }

    public string? ResolvedImageBase64() => ImageBase64 ?? (_imageJpeg is not null ? Convert.ToBase64String(_imageJpeg) : null);

    /// <summary>The pictures in the order they are shown in.</summary>
    public IEnumerable<string> PicturesBase64() => new[] { ResolvedImageBase64(), CloseUpBase64 }.OfType<string>().Where(p => p.Length > 0);

    public ConversationMessage Clone() => new(Role, Text, null, ResolvedImageBase64(), ImageWidth, ImageHeight, EffortMarker) { CloseUpBase64 = CloseUpBase64 };
}

public sealed record PlanAnnotation(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("x")] double? X = null,
    [property: JsonPropertyName("y")] double? Y = null,
    [property: JsonPropertyName("end_x")] double? EndX = null,
    [property: JsonPropertyName("end_y")] double? EndY = null,
    [property: JsonPropertyName("width")] double? Width = null,
    [property: JsonPropertyName("height")] double? Height = null,
    [property: JsonPropertyName("label")] string? Label = null,
    [property: JsonPropertyName("color")] string? Color = null,
    [property: JsonPropertyName("persist")] bool? Persist = null,
    [property: JsonPropertyName("ax_id")] int? AxId = null,
    [property: JsonPropertyName("target_text")] string? TargetText = null,
    [property: JsonPropertyName("end_target_text")] string? EndTargetText = null)
{
    /// <summary>It says where it goes. Without that it goes where the control or the words are that it names.</summary>
    [JsonIgnore] public bool HasPlace => X is { } x && Y is { } y && double.IsFinite(x) && double.IsFinite(y);

    /// <summary>It names a control or words on the screen.</summary>
    [JsonIgnore] public bool HasTarget => AxId is not null || !string.IsNullOrWhiteSpace(TargetText) || !string.IsNullOrWhiteSpace(EndTargetText);
}

public sealed record GuideStepSpec(
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("width")] double? Width = null,
    [property: JsonPropertyName("height")] double? Height = null);

public sealed record ActionStep
{
    [JsonPropertyName("op")] public string Op { get; init; } = string.Empty;
    [JsonPropertyName("id")] public int? Id { get; init; }
    [JsonPropertyName("x")] public double? X { get; init; }
    [JsonPropertyName("y")] public double? Y { get; init; }
    [JsonPropertyName("end_x")] public double? EndX { get; init; }
    [JsonPropertyName("end_y")] public double? EndY { get; init; }
    [JsonPropertyName("width")] public double? Width { get; init; }
    [JsonPropertyName("height")] public double? Height { get; init; }
    [JsonPropertyName("dx")] public int? Dx { get; init; }
    [JsonPropertyName("dy")] public int? Dy { get; init; }
    [JsonPropertyName("keep")] public bool? Keep { get; init; }
    [JsonPropertyName("text")] public string? Text { get; init; }
    [JsonPropertyName("until")] public string? Until { get; init; }
    [JsonPropertyName("key")] public string? Key { get; init; }
    [JsonPropertyName("keys")] public List<string>? Keys { get; init; }
    [JsonPropertyName("target")] public string? Target { get; init; }
    [JsonPropertyName("url")] public string? Url { get; init; }
    [JsonPropertyName("query")] public string? Query { get; init; }
    [JsonPropertyName("script")] public string? Script { get; init; }
    [JsonPropertyName("command")] public string? Command { get; init; }
    [JsonPropertyName("ms")] public int? Ms { get; init; }
    [JsonPropertyName("label")] public string? Label { get; init; }
    /// <summary>The model asks for more care with a message it is about to send. It can never ask for less.</summary>
    [JsonPropertyName("sensitive")] public bool? Sensitive { get; init; }
    [JsonPropertyName("kind")] public string? Kind { get; init; }
    [JsonPropertyName("color")] public string? Color { get; init; }
    /// <summary>`draw`: the color the user named. Called just "color", models fill it in unasked.</summary>
    [JsonPropertyName("asked_color")] public string? AskedColor { get; init; }
    [JsonPropertyName("persist")] public bool? Persist { get; init; }
    [JsonPropertyName("ax_id")] public int? AxId { get; init; }
    [JsonPropertyName("target_text")] public string? TargetText { get; init; }
    [JsonPropertyName("end_target_text")] public string? EndTargetText { get; init; }
    [JsonPropertyName("role")] public string? Role { get; init; }
    [JsonPropertyName("near")] public string? Near { get; init; }
    [JsonPropertyName("expect")] public string? Expect { get; init; }
    [JsonPropertyName("timeout_ms")] public int? TimeoutMs { get; init; }
    [JsonPropertyName("path")] public string? Path { get; init; }
    [JsonPropertyName("destination")] public string? Destination { get; init; }
    /// <summary>`arrange_window`, `open_url`: "left", "top_right", "maximize".</summary>
    [JsonPropertyName("layout")] public string? Layout { get; init; }
    [JsonPropertyName("delay_s")] public int? DelaySeconds { get; init; }
    [JsonPropertyName("at")] public string? At { get; init; }
    /// <summary><c>schedule</c>: comes back on these days, or every <c>delay_s</c> (<c>ScheduleRepeat</c>).</summary>
    [JsonPropertyName("repeats")] public string? Repeats { get; init; }
    [JsonPropertyName("seconds")] public int? Seconds { get; init; }
    [JsonPropertyName("steps")] public List<GuideStepSpec>? Steps { get; init; }
    [JsonPropertyName("condition")] public string? Condition { get; init; }
    [JsonPropertyName("then_command")] public string? ThenCommand { get; init; }
    /// <summary><c>save_skill</c>: its steps, as a list in JSON.</summary>
    [JsonPropertyName("arguments_json")] public string? ArgumentsJson { get; init; }

    public ActionStep Retargeted(string newOp, double? newX, double? newY) =>
        this with { Op = newOp, X = newX, Y = newY };
}

public sealed record ModelPlanResponse
{
    [JsonPropertyName("say")] public string? Say { get; init; }
    [JsonPropertyName("ignore")] public bool Ignore { get; init; }
    [JsonPropertyName("sleep_listening")] public bool SleepListening { get; init; }
    [JsonPropertyName("done")] public bool Done { get; init; }
    /// <summary>
    /// The same the other way round, and this is what the model is asked. "Is it done?" it tends to deny while it has not
    /// seen what its steps did, and then a whole reply goes into saying that nothing is left.
    /// </summary>
    [JsonPropertyName("more_steps"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? MoreSteps { get => null; init { if (value is { } more) Done = !more; } }
    /// <summary>What is said tells how something is done, and Benson does not do it. See <see cref="Brain.HowTo"/>.</summary>
    [JsonPropertyName("tells_how")] public bool TellsHow { get; init; }
    [JsonPropertyName("need_screenshot")] public bool NeedScreenshot { get; init; }
    /// <summary>What is still to be done and where, in the model's own words. It is written before the steps, so that they follow from it.</summary>
    [JsonPropertyName("plan")] public string? Outline { get; init; }
    [JsonPropertyName("annotate")] public List<PlanAnnotation>? Annotate { get; init; }
    [JsonPropertyName("actions")] public List<ActionStep> Actions { get; init; } = [];
}

public sealed record LLMTokenUsage(
    int InputTokens = 0,
    int CachedReadTokens = 0,
    int CacheWriteTokens = 0,
    int OutputTokens = 0,
    double EstimatedUsd = 0);

public sealed record LLMRequestPayload(
    string SystemPrompt,
    IReadOnlyList<ConversationMessage> Messages,
    string ModelId,
    string ApiKey,
    ModelTier Tier,
    ReasoningEffortLevel ReasoningEffort,
    string? CustomBaseUrl = null,
    bool IsLocalEndpoint = false,
    bool EnableWebSearch = false,
    bool? ToolChoiceAuto = null,
    string? TopLevelEffortToken = null,
    Action? OnServerSearchStarted = null,
    Action<bool>? OnIgnoreKnown = null,
    bool HoldsHowTo = false,
    bool MoreRoom = false,
    bool ActsAtOnce = false,
    IReadOnlySet<string>? SwitchedOff = null,
    Action<double>? OnAskedAgain = null,
    // The command it belongs to, and whether it is only an early try or a check beside one. Only Benson Pro hears of it.
    string? Command = null,
    bool IsBeside = false)
{
    /// <summary>How long the reply may be: twice as long as usual after one that was cut off.</summary>
    public int Room(int tokens) => MoreRoom ? tokens * 2 : tokens;
}

public sealed record LLMResponseResult(
    ModelPlanResponse Plan,
    int LatencyMs,
    string ModelUsed,
    LLMTokenUsage Usage,
    bool RepliedWithoutTool = false,
    int ServerWebSearches = 0);

public enum LLMClientErrorKind
{
    MissingApiKey,
    InvalidEndpoint,
    InvalidResponse,
    HttpError,
    ServerStreamError,
    Refusal
}

public sealed class LLMClientException : Exception
{
    public LLMClientErrorKind Kind { get; }
    public int? StatusCode { get; }
    public string? Detail { get; }
    public string? ErrorType { get; }

    public LLMClientException(
        LLMClientErrorKind kind,
        string message,
        int? statusCode = null,
        string? detail = null,
        string? errorType = null)
        : base(message)
    {
        Kind = kind;
        StatusCode = statusCode;
        Detail = detail;
        ErrorType = errorType;
    }

    public static LLMClientException MissingApiKey() => new(LLMClientErrorKind.MissingApiKey, "Missing API key.");
    public static LLMClientException InvalidEndpoint(string detail) => new(LLMClientErrorKind.InvalidEndpoint, $"Invalid endpoint: {detail}", detail: detail);
    public static LLMClientException InvalidResponse(string detail) => new(LLMClientErrorKind.InvalidResponse, $"Invalid response: {detail}", detail: detail);
    public static LLMClientException HttpError(int status, string body) => new(LLMClientErrorKind.HttpError, $"HTTP {status}: {body}", status, body);

    public static LLMClientException ServerStreamError(string errorType, string message)
    {
        string type = string.IsNullOrWhiteSpace(errorType) ? "api_error" : errorType.Trim();
        string msg = message ?? string.Empty;
        string truncated = msg.Length > 240 ? msg[..240] : msg;
        return new(LLMClientErrorKind.ServerStreamError, $"API stream error ({type}): {truncated}", detail: msg, errorType: type);
    }

    /// <param name="category">What the provider's filter says it is about, when it does.</param>
    public static LLMClientException Refusal(string? explanation = null, string? category = null)
    {
        string exp = (explanation ?? string.Empty).Trim();
        string truncated = exp.Length > 240 ? exp[..240] : exp;
        string msg = exp.Length == 0
            ? "The model declined this request."
            : $"The model declined this request: {truncated}";
        return new(LLMClientErrorKind.Refusal, msg, detail: exp, errorType: category);
    }
}

public interface IJarvisLLMClient
{
    void PrewarmConnection(string? customBaseUrl = null);
    Task<LLMResponseResult> ExecutePlanAsync(LLMRequestPayload payload, CancellationToken ct = default);
    Task<LLMResponseResult> ExecutePlanStreamingAsync(LLMRequestPayload payload, Action<ActionStep> onActionReady, CancellationToken ct = default);
    Task<LLMResponseResult> ExecutePlanStreamingAsync(LLMRequestPayload payload, Action<ActionStep> onActionReady, Action<string>? onSayDelta, CancellationToken ct = default) =>
        ExecutePlanStreamingAsync(payload, onActionReady, ct);
    Task<LLMResponseResult> ExecutePlanStreamingAsync(
        LLMRequestPayload payload,
        Action<ActionStep> onActionReady,
        Action<string>? onSayDelta,
        Action<bool>? onIgnoreKnown,
        CancellationToken ct = default) =>
        ExecutePlanStreamingAsync(payload, onActionReady, onSayDelta, ct);
}
