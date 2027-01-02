using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Benson.Core.Models;

/// <summary>
/// What Benson saves in settings.json. Settings that became automatic or were removed are not here: a value an
/// older version saved for one (SttMode, ParakeetModelChoice, EnablePrivacyShield, ConfirmSends and the rest) is
/// ignored when the file loads, so it can never switch an automatic behaviour back (see <c>AppState</c>).
/// </summary>
public sealed class AppSettings
{
    public const string DefaultExcludedApps = "1Password, Bitwarden, KeePass, KeePassXC, Dashlane, LastPass, Proton Pass, Signal, Windows Security";

    public const string TunedOpenAIModel = "gpt-6-luna";
    public const string TunedAnthropicModel = "claude-haiku-5-5";

    public LLMProviderChoice ProviderChoice { get; set; } = LLMProviderChoice.Anthropic;
    /// <summary>Fast, Balanced or Thorough (Lowest, Medium or High). A saved Low reads as Lowest and Max as High. Fast until someone chooses.</summary>
    public ReasoningEffortLevel ReasoningEffort { get; set; } = ReasoningEffortLevel.Lowest;
    public string WakeWord { get; set; } = "benson";
    /// <summary>How long Benson keeps listening after it was last used: see <c>OpenMicWindow</c>.</summary>
    public int OpenMicMinutes { get; set; } = 5;
    /// <summary>The name of a <c>Persona</c>. Kept as text, so a choice from a later version cannot spoil the file.</summary>
    public string Persona { get; set; } = "None";
    /// <summary>What Benson calls the person; empty for nothing.</summary>
    public string CallMe { get; set; } = "";
    /// <summary>Names Benson should hear right: see <c>OwnWords</c>.</summary>
    public List<Benson.Core.Audio.OwnWord> OwnWords { get; set; } = [];
    /// <summary>Off: nothing is added to memory.md, and it goes to no model.</summary>
    public bool UsesMemory { get; set; } = true;
    /// <summary>"Remember things by itself". Off until someone turns it on.</summary>
    public bool LearnsFacts { get; set; }
    /// <summary>The language picked because Benson did not understand it well. Empty: the computer's own (<c>SpokenLanguageSetup</c>).</summary>
    public string SpokenLanguage { get; set; } = "";
    /// <summary>The language Benson has asked about, once (<c>LanguageOffer</c>).</summary>
    public string LanguageAskedAbout { get; set; } = "";
    /// <summary>Off until someone turns them on. A reminder sounds all the same (<c>ISoundCuePlayer.Play</c>).</summary>
    public bool EnableChimes { get; set; } = false;
    /// <summary>Voice ID: only the voice that was set up is acted on.</summary>
    public bool UseVoiceId { get; set; }
    /// <summary>Where the cards of the background tasks are (<c>ErrandSpot.Written</c>).</summary>
    public string BackgroundTaskCard { get; set; } = "";
    /// <summary>The web view whose seal was tried and held (<c>OwnWebViews</c>). Not a setting.</summary>
    public string MiniAppSealHeld { get; set; } = "";
    /// <summary>The microphone was muted when Benson last ran. Not a setting: see <c>AppState.IsMuted</c>.</summary>
    public bool IsMuted { get; set; }
    /// <summary>Which of the changes that are made once to saved settings have been made: see <see cref="SettingsStore"/>. Not a setting.</summary>
    public int SettingsVersion { get; set; } = 0;
    /// <summary>These were last saved when Benson still had a Google helper model: its key goes, once (<c>AppState</c>).</summary>
    [JsonIgnore] internal bool HasRetiredKeys { get; set; }
    /// <summary>
    /// "Update automatically": install new releases on quit or when idle. Off until the user says yes; Benson then only
    /// announces them.
    /// </summary>
    public bool UpdatesAutomatically { get; set; } = false;
    /// <summary>Benson has asked about it (<c>UpdateText.Question</c>), which it does once. Not a setting.</summary>
    public bool UpdateQuestionAsked { get; set; } = false;
    /// <summary>The version that was started last. Not a setting.</summary>
    public string LastRunVersion { get; set; } = "";
    /// <summary>What <c>UpdateNews</c> keeps over a restart. Not a setting.</summary>
    public Benson.Core.Updates.UpdateCardMemory? UpdateCards { get; set; }
    /// <summary>What <c>Tips</c> keeps over a restart. Not a setting.</summary>
    public Dictionary<string, Benson.Core.State.TipMemory>? Tips { get; set; }
    public bool ShowsTips { get; set; } = true;
    public DarianVoiceChoice VoiceReplyChoice { get; set; } = DarianVoiceChoice.Off;
    public ReplyVoiceSpeed ReplyVoiceSpeed { get; set; } = ReplyVoiceSpeed.Normal;
    /// <summary>The voice "voice on" brings back. Not a setting.</summary>
    public DarianVoiceChoice LastReplyVoice { get; set; } = DarianVoiceChoice.Off;
    /// <summary>The Hidden apps and sites list: app names and site hosts, comma separated.</summary>
    public string ExcludedPrivacyApps { get; set; } = DefaultExcludedApps;
    /// <summary>Confirm before risky actions. Sending a message follows it too.</summary>
    public bool RequireVoiceConfirmation { get; set; } = true;
    /// <summary>Where messages go without a question ("Don't ask again" on the card).</summary>
    public List<Security.SendPermission> SendPermissions { get; set; } = [];
    public bool HasCompletedOnboarding { get; set; } = false;
    /// <summary>Setup finished before the voice pack did; the download resumes after a relaunch.</summary>
    public bool VoicePackPendingFromSetup { get; set; } = false;
    public PushToTalkTrigger PushToTalkTrigger { get; set; } = PushToTalkTrigger.Off;
    public PushToTalkMode PushToTalkMode { get; set; } = PushToTalkMode.Command;
    /// <summary>Whether paired phones may use Benson, how they get here, and the port that is in their address.</summary>
    public bool PhoneRemoteOn { get; set; }
    /// <summary>Off until the user switches it on: the others in a call have to know.</summary>
    public bool TakesNotesInCalls { get; set; }
    /// <summary>While they are off, they are offered now and then in a call (<c>CallOffer</c>).</summary>
    public bool SuggestsCallNotes { get; set; } = true;
    public bool UsesLive { get; set; }
    /// <summary>Who talks in Live, as OpenRouter names it. Null: the recommended one.</summary>
    public string? LiveModel { get; set; }
    public DateTimeOffset? CallNotesOfferedAt { get; set; }
    public PhoneWay PhoneWay { get; set; }
    public int PhonePort { get; set; }
    public bool StealthOnScreenShare { get; set; } = false;
    /// <summary>Keeps the conversation over a restart (<c>ConversationMemory</c>). Off deletes what was kept.</summary>
    public bool RemembersConversation { get; set; } = true;
    public bool UsesSkills { get; set; } = true;
    /// <summary>"Suggest skills" (<c>SkillHabits</c>). Off until someone turns it on.</summary>
    public bool SuggestsSkills { get; set; }
    /// <summary>The keys to talk and to stop, as <see cref="KeyCombo.Text"/>. Null: the usual ones.</summary>
    [JsonConverter(typeof(SavedKeysConverter))] public string? CommandBarHotkey { get; set; }
    [JsonConverter(typeof(SavedKeysConverter))] public string? AbortHotkey { get; set; }
    [JsonConverter(typeof(SavedKeysConverter))] public string? OnOffHotkey { get; set; }
    [JsonConverter(typeof(SavedKeysConverter))] public string? MuteHotkey { get; set; }
    [JsonConverter(typeof(SavedKeysConverter))] public string? NotesHotkey { get; set; }
    [JsonConverter(typeof(SavedKeysConverter))] public string? VoiceIdHotkey { get; set; }

    // The tuned Anthropic and OpenAI models: never read from or written to disk, so a model typed into an older
    // version can never replace them. A headless run may still set them for itself.
    [JsonIgnore] public string OpenAIFastModel { get; set; } = TunedOpenAIModel;
    [JsonIgnore] public string OpenAIVisionModel { get; set; } = TunedOpenAIModel;
    [JsonIgnore] public string AnthropicFastModel { get; set; } = TunedAnthropicModel;
    public string OpenRouterModelId { get; set; } = Networking.OpenRouterCatalog.DefaultModel;
    public string DeepSeekModelId { get; set; } = Networking.DeepSeekCatalog.DefaultModel;
    public string GeminiModelId { get; set; } = Networking.GeminiCatalog.DefaultModel;
    /// <summary>What Benson Pro's server said it works with.</summary>
    public string? ProModelId { get; set; }
    /// <summary>How OpenAI was used last: on the ChatGPT plan, or with a key. Null: never yet.</summary>
    public bool? OpenAIUsesPlan { get; set; }
    public string ChatGPTModelId { get; set; } = Networking.ChatGPTPlanCatalog.PreferredModelId;
    public bool ChatGPTFastMode { get; set; }
    /// <summary>What the signed-in account may use, from the last time OpenAI was asked.</summary>
    public List<Networking.ChatGPTPlanModel> ChatGPTModels { get; set; } = [];
    /// <summary>What OpenAI is told about this computer: a random name.</summary>
    public string? ChatGPTHostId { get; set; }
    /// <summary>The first ChatGPT sign-in has been explained.</summary>
    public bool ChatGPTWelcomed { get; set; }
    public string CustomBaseUrl { get; set; } = "https://openrouter.ai/api/v1";
    public string CustomModelId { get; set; } = "anthropic/claude-haiku-5-5";

    /// <summary>
    /// "Terminal and script commands": PowerShell or bash commands and scripts the model runs. Benson's own instant
    /// app and tab shortcuts never depend on it.
    /// </summary>
    public bool AllowShellCommands { get; set; } = true;
    public string? SelectedAudioInputDeviceId { get; set; } = null;
    public bool ListeningEnabled { get; set; } = true;
    /// <summary>The bar's slot on every display that it was not moved on.</summary>
    public string StatusPillPlacement { get; set; } = "topCenter";
    /// <summary>Where the bar was dragged to, by display (see <c>TopBarSpot.Written</c>).</summary>
    public Dictionary<string, string> TopBarSpots { get; set; } = new();
    public bool AlwaysShowCommandBar { get; set; } = true;
    public bool ShowsMascot { get; set; } = true;
    /// <summary>The AI that makes images, by its id. Empty: see <c>ImageModels.InUse</c>.</summary>
    public string ImageModel { get; set; } = "";
    /// <summary>How much work goes into an image, by the id in <c>ImageQuality</c>. Empty: automatic.</summary>
    public string ImageQuality { get; set; } = "";
    /// <summary>How long images stay. 0: until the user deletes them.</summary>
    public int ImagesKeptMinutes { get; set; } = Benson.Core.Images.ImageKeeping.DefaultMinutes;

    public List<DailyUsageBucket> MonthlyUsageBuckets { get; set; } = [];
    /// <summary>Benson stops before the next paid model call once today's spend reaches this (see <c>SpendingGuard</c>).</summary>
    public double DailySpendLimitUsd { get; set; } = Benson.Core.Brain.SpendingGuard.DefaultDailyLimitUsd;
    /// <summary>What was allowed on top of the daily limit, and the one day it counts for.</summary>
    public double ExtraSpendUsd { get; set; } = 0;
    public string ExtraSpendDay { get; set; } = string.Empty;
}

/// <summary>
/// Reads enum settings by name, ignoring case. A name this version does not know (or a number out of range) reads
/// as the enum's first value, which is each setting's default, so one stale value never stops the rest of the
/// file from loading. Writes the name.
/// </summary>
internal sealed class TolerantEnumConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(TolerantEnumConverter<>).MakeGenericType(typeToConvert))!;

    private sealed class TolerantEnumConverter<T> : JsonConverter<T> where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.String:
                {
                    string raw = (reader.GetString() ?? string.Empty).Trim();
                    bool numeric = raw.Length > 0 && (char.IsAsciiDigit(raw[0]) || raw[0] is '-' or '+');
                    return !numeric && Enum.TryParse<T>(raw, ignoreCase: true, out var named) && Enum.IsDefined(named)
                        ? named
                        : default;
                }
                case JsonTokenType.Number:
                {
                    if (reader.TryGetInt32(out int n))
                    {
                        var value = (T)Enum.ToObject(typeof(T), n);
                        if (Enum.IsDefined(value)) return value;
                    }
                    return default;
                }
                case JsonTokenType.StartObject:
                case JsonTokenType.StartArray:
                    reader.Skip();
                    return default;
                default:
                    return default;
            }
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }
}

public static class BensonPaths
{
    public static string DataDirectory
    {
        get
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local))
                local = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(local))
                local = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(local))
                throw new InvalidOperationException("Unable to resolve a private user data directory.");
            return Path.Combine(local, "Benson");
        }
    }

    public static string SettingsFilePath => Path.Combine(DataDirectory, "settings.json");
    public static string MemoryFilePath => Path.Combine(DataDirectory, "memory.md");
    public static string ToDoFilePath => Path.Combine(DataDirectory, "to-do.json");
    public static string PhonesFilePath => Path.Combine(DataDirectory, "phones.json");
    /// <summary>What the user's voice is like, in numbers (<see cref="Audio.VoiceId"/>).</summary>
    public static string VoiceIdFilePath => Path.Combine(DataDirectory, "voice-id.json");
    public static string ConversationFilePath => Path.Combine(DataDirectory, "conversation.json");
    public static string OpenedSitesFilePath => Path.Combine(DataDirectory, "opened_sites.json");
    public static string PersonaFilePath => Path.Combine(DataDirectory, "persona.md");
    public static string ShortcutsFilePath => Path.Combine(DataDirectory, "shortcuts.md");
    public static string SkillsFilePath => Path.Combine(DataDirectory, "skills.json");
    public static string SkillHabitsFilePath => Path.Combine(DataDirectory, "skill-habits.json");
    /// <summary>Everything of the background browser: its cookies, and where the user signed in.</summary>
    public static string BrowserDirectory => Path.Combine(DataDirectory, "Browser");
    public static string MiniAppsDirectory => Path.Combine(DataDirectory, "Mini Apps");
    public static string ImagesDirectory => Path.Combine(DataDirectory, "Images");
    public static string WallpapersDirectory => Path.Combine(DataDirectory, "Wallpapers");
    /// <summary>What the web view makes of the rules that seal off the mini apps. Made anew when it is gone.</summary>
    public static string WebFiltersDirectory => Path.Combine(DataDirectory, "Web Filters");
    public static string LogsDirectory => Path.Combine(DataDirectory, "Logs");
    public static string EventsLogPath => Path.Combine(LogsDirectory, "events.log");
    public static string ModelsDirectory => Path.Combine(DataDirectory, "Models");
    public static string LanguagesDirectory => Path.Combine(ModelsDirectory, "languages");
    public static string VoiceModelPath => Path.Combine(ModelsDirectory, "voice-model", "wespeaker_resnet34_lm.onnx");
    public static string SileroVadModelPath => Path.Combine(ModelsDirectory, "silero-vad", "silero_vad.onnx");
    public static readonly string[] ParakeetRequiredFiles =
    [
        "encoder.int8.onnx",
        "decoder.int8.onnx",
        "joiner.int8.onnx",
        "tokens.txt"
    ];

    public static string ParakeetModelDirectoryFor(ParakeetModelChoice choice) =>
        Path.Combine(ModelsDirectory, choice.ArchiveDirectoryName());

    public static string ParakeetModelDirectory =>
        ParakeetModelDirectoryFor(ParakeetModelChoice.MultilingualV3);

    public static bool IsParakeetModelInstalled(ParakeetModelChoice choice)
    {
        try
        {
            string dir = ParakeetModelDirectoryFor(choice);
            if (!Directory.Exists(dir)) return false;
            foreach (string file in ParakeetRequiredFiles)
            {
                var fi = new FileInfo(Path.Combine(dir, file));
                if (!fi.Exists || fi.Length == 0) return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
    public static string DesktopDirectory
    {
        get
        {
            var d = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            return string.IsNullOrEmpty(d) ? DataDirectory : d;
        }
    }
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new TolerantEnumConverterFactory() }
    };

    private static readonly object Sync = new();

    public static AppSettings Load(string? path = null)
    {
        var file = path ?? BensonPaths.SettingsFilePath;
        lock (Sync)
        {
            try
            {
                if (!File.Exists(file)) return Fresh();
                var json = File.ReadAllText(file);
                var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
                Migrate(parsed);
                Normalize(parsed);
                return parsed;
            }
            catch
            {
                return Fresh();
            }
        }
    }

    public static void Save(AppSettings settings, string? path = null)
    {
        var file = path ?? BensonPaths.SettingsFilePath;
        lock (Sync)
        {
            string? tmp = null;
            try
            {
                var dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var destInfo = new FileInfo(file);
                if ((destInfo.Exists && (destInfo.Attributes & FileAttributes.ReparsePoint) != 0) ||
                    destInfo.LinkTarget is not null)
                    return;

                tmp = $"{file}.{Guid.NewGuid():N}.tmp";
                var json = JsonSerializer.Serialize(settings, JsonOptions);
                var bytes = Encoding.UTF8.GetBytes(json);

                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    PreallocationSize = bytes.Length
                };
                if (!OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }

                using (var fs = new FileStream(tmp, options))
                {
                    fs.Write(bytes, 0, bytes.Length);
                }

                File.Move(tmp, file, overwrite: true);
            }
            catch
            {
                if (tmp is not null)
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
                // Non-fatal persistence error
            }
        }
    }

    /// <summary>The same number as <c>SettingsMigration.currentVersion</c> on the Mac.</summary>
    internal const int CurrentVersion = 4;

    private static AppSettings Fresh() => new() { SettingsVersion = CurrentVersion };

    /// <summary>Changes that are made once to settings from before.</summary>
    private static void Migrate(AppSettings s)
    {
        // Chimes were on until someone turned them off. They are off now, for everyone once: whoever likes them turns them on.
        if (s.SettingsVersion < 2) s.EnableChimes = false;
        s.HasRetiredKeys = s.SettingsVersion < 4;
        s.SettingsVersion = Math.Max(s.SettingsVersion, CurrentVersion);
    }

    private static void Normalize(AppSettings s)
    {
        if (s.ProviderChoice == LLMProviderChoice.Auto || !Enum.IsDefined(s.ProviderChoice)) s.ProviderChoice = LLMProviderChoice.Anthropic;
        // Effort has three levels: Low (the same as Lowest) becomes Fast, Max becomes Thorough.
        s.ReasoningEffort = s.ReasoningEffort.Folded();
        if (string.IsNullOrWhiteSpace(s.WakeWord)) s.WakeWord = "benson";
        s.ExcludedPrivacyApps ??= AppSettings.DefaultExcludedApps;
        if (string.IsNullOrWhiteSpace(s.OpenRouterModelId)) s.OpenRouterModelId = Networking.OpenRouterCatalog.DefaultModel;
        if (string.IsNullOrWhiteSpace(s.DeepSeekModelId)) s.DeepSeekModelId = Networking.DeepSeekCatalog.DefaultModel;
        if (string.IsNullOrWhiteSpace(s.GeminiModelId)) s.GeminiModelId = Networking.GeminiCatalog.DefaultModel;
        if (string.IsNullOrWhiteSpace(s.ChatGPTModelId)) s.ChatGPTModelId = Networking.ChatGPTPlanCatalog.PreferredModelId;
        s.ChatGPTModels = [.. (s.ChatGPTModels ?? []).Where(model => !string.IsNullOrWhiteSpace(model?.Id))];
        if (string.IsNullOrWhiteSpace(s.CustomBaseUrl)) s.CustomBaseUrl = "https://openrouter.ai/api/v1";
        if (string.IsNullOrWhiteSpace(s.CustomModelId)) s.CustomModelId = "anthropic/claude-haiku-5-5";
        if (string.IsNullOrWhiteSpace(s.SelectedAudioInputDeviceId)) s.SelectedAudioInputDeviceId = null;
        if (string.IsNullOrWhiteSpace(s.StatusPillPlacement)) s.StatusPillPlacement = "topCenter";
        s.TopBarSpots ??= new();
        s.MonthlyUsageBuckets = RollingUsageLedger.Pruned(s.MonthlyUsageBuckets ?? []);
        s.DailySpendLimitUsd = Benson.Core.Brain.SpendingGuard.SanitizedDailyLimit(s.DailySpendLimitUsd);
    }
}
