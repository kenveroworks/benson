using System.Text.Json.Serialization;
using Benson.Core.Audio;

namespace Benson.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LLMProviderChoice
{
    Auto,
    Anthropic,
    OpenAI,
    Custom,
    OpenRouter,
    /// <summary>OpenAI on the user's ChatGPT plan, signed in to instead of paid for by key (<see cref="Networking.ChatGPTPlanClient"/>).</summary>
    ChatGPT,
    /// <summary>DeepSeek itself, with the user's own key there (<see cref="Networking.DeepSeekCatalog"/>).</summary>
    DeepSeek,
    /// <summary>Google's Gemini, with the user's own key there (<see cref="Networking.GeminiCatalog"/>).</summary>
    Gemini,
    /// <summary>The AI is included, and the user signs in to it (<see cref="Security.BensonPro"/>).</summary>
    Pro
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum JarvisPhase
{
    Sleeping,
    Listening,
    Thinking,
    Acting,
    Confirming,
    Error,
    Paused
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HUDDrawingKind
{
    Circle,
    Box,
    Arrow,
    Line,
    Highlight,
    Label,
    Ripple,
    Underline,
    /// <summary>A small moving picture (<see cref="HUDDrawing.Motion"/>), with X, Y in its middle.</summary>
    Animation
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PushToTalkTrigger
{
    Off,
    RightCtrlAlt,
    RightAlt,
    F13Key
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PushToTalkMode
{
    Command,
    SmartDictation
}

/// <summary>
/// The speech engine in use. Not a setting: Benson picks it (see <c>AppState.SttMode</c>). Earlybird hears the
/// wake phrase and the Parakeet voice pack transcribes commands; the system engine is used only when the
/// Earlybird weights are missing.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum STTProviderMode
{
    WindowsLocal,
    Earlybird,
    Parakeet
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ParakeetModelChoice
{
    EnglishV2,
    MultilingualV3
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DarianVoiceChoice
{
    Off,
    /// <summary>The voice of the system. Pico, Nano and Clear speak with their own only where their helper is installed.</summary>
    Pico,
    Nano,
    Clear,
    /// <summary>These four come with Benson: see ParadeeVoice.</summary>
    Heart,
    Puck,
    Isabella,
    Fable,
    /// <summary>These three speak through OpenRouter: see VoxtralVoice.</summary>
    Oliver,
    Jane,
    Paul
}

/// <summary>How fast Benson speaks its replies.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ReplyVoiceSpeed
{
    Slower,
    Normal,
    Faster
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModelTier
{
    Fast,
    Vision
}

/// <summary>
/// Reasoning effort. Settings offer three levels, Fast, Balanced and Thorough (Lowest, Medium and High); Low and
/// Max stay only so an old saved value or a spoken "max effort" still reads, and are folded into the nearest of
/// the three (see <see cref="CoreEnumExtensions.Folded"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ReasoningEffortLevel
{
    Lowest,
    Low,
    Medium,
    High,
    Max
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModelCoordinateSpace
{
    Auto,
    Pixels,
    Normalized1000,
    Normalized1
}

public enum WindowTileLayout
{
    LeftHalf,
    RightHalf,
    TopHalf,
    BottomHalf,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
    Maximize,
    /// <summary>Without its title bar and over the taskbar. <see cref="Maximize"/> keeps both.</summary>
    FullScreen
}

public enum SoundCue
{
    Wake,
    Done,
    Confirm,
    Abort,
    /// <summary>Benson went on standby by itself: its name is needed again.</summary>
    SessionClosed
}

/// <summary>How the user's phone gets to this computer.</summary>
public enum PhoneWay { Wifi, Tailscale }

public enum SecretAccount
{
    OpenAI,
    Anthropic,
    Custom,
    Jev,
    /// <summary>Saved by earlier versions. Only ever deleted.</summary>
    GeminiDecision,
    OpenRouter,
    DeepSeek,
    /// <summary>The tokens of "Continue with ChatGPT".</summary>
    ChatGPT,
    /// <summary>Benson's registration with the user's ChatGPT account.</summary>
    ChatGPTRegistration,
    /// <summary>The phones that may use Benson, with their keys.</summary>
    Phones,
    Gemini,
    /// <summary>The sign-in of Benson Pro on this computer.</summary>
    Pro
}

public enum ScrollDirection
{
    Up,
    Down,
    Left,
    Right
}

public enum ScrollMagnitude
{
    Small,
    Normal,
    Large,
    Extreme
}

public static class CoreEnumExtensions
{
    public static string DisplayName(this LLMProviderChoice choice) => choice switch
    {
        LLMProviderChoice.Auto => "Auto",
        LLMProviderChoice.Anthropic => "Anthropic",
        LLMProviderChoice.OpenAI => "OpenAI",
        LLMProviderChoice.OpenRouter => "OpenRouter",
        LLMProviderChoice.ChatGPT => "ChatGPT",
        LLMProviderChoice.DeepSeek => "DeepSeek",
        LLMProviderChoice.Gemini => "Gemini",
        LLMProviderChoice.Pro => Security.BensonPro.Name,
        LLMProviderChoice.Custom => "Custom",
        _ => choice.ToString()
    };

    /// <summary>Where it stands in a list of providers: OpenAI is there once, and its API key or the ChatGPT plan is chosen inside.</summary>
    public static LLMProviderChoice Listed(this LLMProviderChoice choice) => choice == LLMProviderChoice.ChatGPT ? LLMProviderChoice.OpenAI : choice;

    public static string ToWireValue(this LLMProviderChoice choice) => choice switch
    {
        LLMProviderChoice.Auto => "auto",
        LLMProviderChoice.Anthropic => "anthropic",
        LLMProviderChoice.OpenAI => "openai",
        LLMProviderChoice.OpenRouter => "openrouter",
        LLMProviderChoice.ChatGPT => "chatgpt",
        LLMProviderChoice.DeepSeek => "deepseek",
        LLMProviderChoice.Gemini => "gemini",
        LLMProviderChoice.Pro => "pro",
        LLMProviderChoice.Custom => "custom",
        _ => choice.ToString().ToLowerInvariant()
    };

    public static LLMProviderChoice? FromWireValue(string? value) =>
        (value ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "auto" => LLMProviderChoice.Auto,
            "anthropic" => LLMProviderChoice.Anthropic,
            "openai" => LLMProviderChoice.OpenAI,
            "openrouter" => LLMProviderChoice.OpenRouter,
            "chatgpt" => LLMProviderChoice.ChatGPT,
            "deepseek" => LLMProviderChoice.DeepSeek,
            "gemini" => LLMProviderChoice.Gemini,
            "pro" => LLMProviderChoice.Pro,
            "custom" => LLMProviderChoice.Custom,
            _ => null
        };

    public static string DisplayName(this PushToTalkTrigger trigger) => trigger switch
    {
        PushToTalkTrigger.Off => "Off",
        PushToTalkTrigger.RightCtrlAlt => "Right Ctrl + Alt",
        PushToTalkTrigger.RightAlt => "Right Alt",
        PushToTalkTrigger.F13Key => "F13 / Copilot Key",
        _ => trigger.ToString()
    };

    public static string DisplayName(this PushToTalkMode mode) => mode switch
    {
        PushToTalkMode.Command => "Voice Command",
        PushToTalkMode.SmartDictation => "Smart Dictation",
        _ => mode.ToString()
    };

    public static string ShortLabel(this STTProviderMode mode) => mode switch
    {
        STTProviderMode.WindowsLocal => "Windows",
        STTProviderMode.Earlybird => "Earlybird",
        STTProviderMode.Parakeet => "Parakeet",
        _ => mode.ToString()
    };

    public static bool RequiresParakeet(this STTProviderMode mode) =>
        mode is STTProviderMode.Earlybird or STTProviderMode.Parakeet;

    public static bool UsesEarlybirdTriggerWhenAvailable(this STTProviderMode mode) =>
        mode != STTProviderMode.WindowsLocal;

    public static string DisplayName(this ParakeetModelChoice choice) => choice switch
    {
        ParakeetModelChoice.EnglishV2 => "English (v2)",
        ParakeetModelChoice.MultilingualV3 => "Multilingual (v3)",
        _ => choice.ToString()
    };

    public static string ShortName(this ParakeetModelChoice choice) => choice switch
    {
        ParakeetModelChoice.EnglishV2 => "Parakeet v2",
        ParakeetModelChoice.MultilingualV3 => "Parakeet v3",
        _ => "Parakeet"
    };

    public static string ArchiveDirectoryName(this ParakeetModelChoice choice) => choice switch
    {
        ParakeetModelChoice.EnglishV2 => "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8",
        ParakeetModelChoice.MultilingualV3 => "sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8",
        _ => "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8"
    };

    public static string ApproxDownloadLabel(this ParakeetModelChoice choice) =>
        $"~{Math.Round(VoicePackFiles.For(choice).Sum(f => f.Bytes) / 1048576.0 / 10) * 10:F0} MB";

    public static string DisplayName(this DarianVoiceChoice voice) => voice switch
    {
        DarianVoiceChoice.Off => "Off",
        DarianVoiceChoice.Pico => "System",
        DarianVoiceChoice.Nano => "Nano",
        DarianVoiceChoice.Clear => "Clear",
        DarianVoiceChoice.Heart => "Heart (American)",
        DarianVoiceChoice.Puck => "Puck (American)",
        DarianVoiceChoice.Isabella => "Isabella (British)",
        DarianVoiceChoice.Fable => "Fable (British)",
        DarianVoiceChoice.Oliver => "Oliver (Voxtral, British)",
        DarianVoiceChoice.Jane => "Jane (Voxtral, British)",
        DarianVoiceChoice.Paul => "Paul (Voxtral, American)",
        _ => voice.ToString()
    };

    /// <summary>One of the four voices that come with Benson.</summary>
    public static bool IsParadee(this DarianVoiceChoice voice) =>
        voice is DarianVoiceChoice.Heart or DarianVoiceChoice.Puck or DarianVoiceChoice.Isabella or DarianVoiceChoice.Fable;

    /// <summary>Times the normal pace.</summary>
    public static float Factor(this ReplyVoiceSpeed speed) => speed switch
    {
        ReplyVoiceSpeed.Slower => 0.85f,
        ReplyVoiceSpeed.Faster => 1.2f,
        _ => 1f
    };

    /// <summary>Brings Benson's own voices to one pace, about 215 words a minute. Fable is slow by itself.</summary>
    public static float NormalSpeed(this DarianVoiceChoice voice) => voice switch
    {
        DarianVoiceChoice.Fable => 1.25f,
        DarianVoiceChoice.Heart => 1.06f,
        DarianVoiceChoice.Isabella => 1.075f,
        _ => 1f
    };

    public static bool IsBritish(this DarianVoiceChoice voice) => voice is DarianVoiceChoice.Isabella or DarianVoiceChoice.Fable;

    /// <summary>What Settings offer, in order.</summary>
    public static readonly DarianVoiceChoice[] OfferedVoices =
        [DarianVoiceChoice.Off, DarianVoiceChoice.Pico, DarianVoiceChoice.Heart, DarianVoiceChoice.Fable];

    /// <summary>The same with those that need a key for OpenRouter. Without it only <paramref name="chosen"/> stays.</summary>
    public static DarianVoiceChoice[] VoicesOffered(bool hasOpenRouterKey, DarianVoiceChoice chosen = DarianVoiceChoice.Off) =>
        hasOpenRouterKey ? [.. OfferedVoices, DarianVoiceChoice.Oliver, DarianVoiceChoice.Jane, DarianVoiceChoice.Paul] : chosen.IsVoxtral() ? [.. OfferedVoices, chosen] : OfferedVoices;

    /// <summary>How Voxtral calls the voice. Null for the voices that speak on the computer.</summary>
    public static string? VoxtralName(this DarianVoiceChoice voice) => voice switch
    {
        DarianVoiceChoice.Oliver => "gb_oliver_neutral",
        DarianVoiceChoice.Jane => "gb_jane_neutral",
        DarianVoiceChoice.Paul => "en_paul_neutral",
        _ => null
    };

    public static bool IsVoxtral(this DarianVoiceChoice voice) => voice.VoxtralName() is not null;

    /// <summary>The one that Live speaks with: the chosen one, or the one that is most like it.</summary>
    public static DarianVoiceChoice NearestVoxtral(this DarianVoiceChoice voice) => voice switch
    {
        DarianVoiceChoice.Oliver or DarianVoiceChoice.Jane or DarianVoiceChoice.Paul => voice,
        DarianVoiceChoice.Heart or DarianVoiceChoice.Isabella => DarianVoiceChoice.Jane,
        DarianVoiceChoice.Puck => DarianVoiceChoice.Paul,
        _ => DarianVoiceChoice.Oliver
    };

    /// <summary>"Fable" of "Fable (British)".</summary>
    public static string ShortName(this DarianVoiceChoice voice) => voice.DisplayName().Split(' ')[0];

    /// <summary>The voice that was asked for: <c>off</c>, <c>on</c> (the one used last) or one by its name.</summary>
    public static DarianVoiceChoice? AskedVoice(string? text, DarianVoiceChoice usedLast, IReadOnlyList<DarianVoiceChoice> offered)
    {
        var words = string.Concat((text ?? "").Select(c => char.IsLetter(c) ? char.ToLowerInvariant(c) : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words is ["on"]) return usedLast;
        foreach (var voice in offered)
            if (words.Contains(voice.ShortName().ToLowerInvariant())) return voice;
        return null;
    }

    public static string? HelperBinaryName(this DarianVoiceChoice voice) => voice switch
    {
        DarianVoiceChoice.Off => null,
        DarianVoiceChoice.Pico => "darian-pico.exe",
        DarianVoiceChoice.Nano => "darian-nano.exe",
        DarianVoiceChoice.Clear => "darian-clear.exe",
        _ => null
    };

    /// <summary>The three levels Settings offer, in order: Fast, Balanced, Thorough.</summary>
    public static readonly ReasoningEffortLevel[] SettingLevels =
        [ReasoningEffortLevel.Lowest, ReasoningEffortLevel.Medium, ReasoningEffortLevel.High];

    /// <summary>
    /// The level as one of the three Settings offer: Low (the same as Lowest) becomes Lowest, Max becomes High,
    /// and an undefined value becomes Lowest.
    /// </summary>
    public static ReasoningEffortLevel Folded(this ReasoningEffortLevel level) => level switch
    {
        ReasoningEffortLevel.Medium => ReasoningEffortLevel.Medium,
        ReasoningEffortLevel.High or ReasoningEffortLevel.Max => ReasoningEffortLevel.High,
        _ => ReasoningEffortLevel.Lowest
    };

    public static string ShortLabel(this ReasoningEffortLevel level) => level.DisplayName();

    public static string DisplayName(this ReasoningEffortLevel level) => level.Folded() switch
    {
        ReasoningEffortLevel.Medium => "Balanced",
        ReasoningEffortLevel.High => "Thorough",
        _ => "Fast"
    };

    /// <summary>Moves up or down among Fast, Balanced and Thorough.</summary>
    public static ReasoningEffortLevel Stepped(this ReasoningEffortLevel level, int delta)
    {
        int idx = Array.IndexOf(SettingLevels, level.Folded());
        return SettingLevels[Math.Clamp(idx + delta, 0, SettingLevels.Length - 1)];
    }

    public static string AnthropicValue(this ReasoningEffortLevel level) => level switch
    {
        ReasoningEffortLevel.Medium => "medium",
        ReasoningEffortLevel.High => "high",
        ReasoningEffortLevel.Max => "max",
        _ => "low"
    };

    public static string OpenAIValue(this ReasoningEffortLevel level, string modelId)
    {
        var m = (modelId ?? string.Empty).ToLowerInvariant();
        if (m.Contains("terra"))
        {
            return level switch
            {
                ReasoningEffortLevel.Lowest => "none",
                ReasoningEffortLevel.Low => "low",
                ReasoningEffortLevel.Medium => "medium",
                ReasoningEffortLevel.High => "high",
                ReasoningEffortLevel.Max => "xhigh",
                _ => "low"
            };
        }
        if (m.Contains("luna"))
        {
            return level switch
            {
                ReasoningEffortLevel.Lowest => "none",
                ReasoningEffortLevel.Low => "low",
                ReasoningEffortLevel.Medium => "medium",
                ReasoningEffortLevel.High or ReasoningEffortLevel.Max => "high",
                _ => "low"
            };
        }
        return level switch
        {
            ReasoningEffortLevel.Medium => "medium",
            ReasoningEffortLevel.High => "high",
            ReasoningEffortLevel.Max => "xhigh",
            _ => "low"
        };
    }

    public static string? CustomOpenAIValue(this ReasoningEffortLevel level, bool isLocal)
    {
        _ = isLocal;
        return level switch
        {
            ReasoningEffortLevel.Lowest => null,
            ReasoningEffortLevel.Low => "low",
            ReasoningEffortLevel.Medium => "medium",
            ReasoningEffortLevel.High => "high",
            ReasoningEffortLevel.Max => "high",
            _ => "low"
        };
    }

    public static ModelCoordinateSpace Resolve(this ModelCoordinateSpace space, string? modelId, string? baseUrl = null)
    {
        if (space != ModelCoordinateSpace.Auto) return space;
        var m = (modelId ?? string.Empty).ToLowerInvariant();
        var u = (baseUrl ?? string.Empty).ToLowerInvariant();
        if (m.Contains("moondream", StringComparison.Ordinal))
            return ModelCoordinateSpace.Normalized1;
        bool is1000 = m.Contains("gemini", StringComparison.Ordinal)
            || u.Contains("googleapis.com", StringComparison.Ordinal)
            || u.Contains("gemini", StringComparison.Ordinal)
            || m.Contains("qwen3", StringComparison.Ordinal)
            || m.Contains("qwen-3", StringComparison.Ordinal)
            || m.Contains("qwen-ui", StringComparison.Ordinal)
            || m.Contains("holo1", StringComparison.Ordinal)
            || m.Contains("holo2", StringComparison.Ordinal)
            || m.Contains("holo3", StringComparison.Ordinal)
            || m.Contains("holo4", StringComparison.Ordinal)
            || m.Contains("hcompany/holo", StringComparison.Ordinal)
            || m.Contains("gui-owl", StringComparison.Ordinal)
            || m.Contains("mai-ui", StringComparison.Ordinal)
            || m.Contains("ui-venus", StringComparison.Ordinal);
        return is1000 ? ModelCoordinateSpace.Normalized1000 : ModelCoordinateSpace.Pixels;
    }

    public static bool SupportsThinkingToggle(string? modelId)
    {
        var m = (modelId ?? string.Empty).ToLowerInvariant();
        return m.Contains("qwen3", StringComparison.Ordinal)
            || m.Contains("qwen-3", StringComparison.Ordinal)
            || m.Contains("holo3", StringComparison.Ordinal)
            || m.Contains("holo4", StringComparison.Ordinal);
    }

    public static string KeyName(this SecretAccount account) => account switch
    {
        SecretAccount.OpenAI => "openai_api_key",
        SecretAccount.Anthropic => "anthropic_api_key",
        SecretAccount.Custom => "custom_api_key",
        SecretAccount.OpenRouter => "openrouter_api_key",
        SecretAccount.DeepSeek => "deepseek_api_key",
        SecretAccount.Gemini => "gemini_api_key",
        SecretAccount.Pro => "benson_pro",
        SecretAccount.Jev => "jev_api_key",
        SecretAccount.Phones => "paired_phones",
        SecretAccount.GeminiDecision => "gemini_decision_api_key",
        SecretAccount.ChatGPT => "chatgpt_credential",
        SecretAccount.ChatGPTRegistration => "chatgpt_registration",
        _ => account.ToString().ToLowerInvariant()
    };
}
