using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Updates;

namespace Benson.Core.State;

/// <summary>What a card on a page of Settings says: a name and one short line below its icon.</summary>
/// <param name="Icon">Its name in <c>settings.json</c>.</param>
/// <param name="IsProblem">The line says what is wrong, so it stands out.</param>
public sealed record CardText(string Icon, string Title, string Detail, string? Badge = null, bool IsProblem = false);

/// <summary>What a click on a model does when it does not choose it.</summary>
public enum PickOpens { Nothing, List, Advanced }

/// <summary>One of the models to choose from.</summary>
public sealed record ModelPick(string Id, string Icon, string Name, string? Badge, string Detail, bool IsChosen, Action? Choose = null, PickOpens Opens = PickOpens.Nothing);

/// <summary>Where the model comes from, and what the first button does about it.</summary>
public sealed record ModelSource(bool IsThere, string Title, string Detail, string Button);

/// <summary>
/// The cards on the pages of Settings, the same on Windows and Linux as on the Mac: their words, how many stand beside each
/// other, and what their small pictures show. How they are drawn is up to each app.
/// </summary>
public static class SettingsCards
{
    /// <summary>Between two cards.</summary>
    public const double Gap = 11;
    /// <summary>The pages grow no wider, and stay in the middle.</summary>
    public const double Widest = 744;
    /// <summary>The window gets no narrower.</summary>
    public const double NarrowestWindow = 840;

    /// <summary>How narrow a card may get. There are fewer beside each other then.</summary>
    public const double Usual = 146, OfFeature = 184, OfModel = 206, OfPermission = 158, OfQuestion = 300, OfPrivacy = 200, OfSpending = 240;

    /// <summary>How many cards stand beside each other, so that the rows come out even where they can.</summary>
    public static int Columns(int count, double width, double narrowest)
    {
        if (count <= 1 || !double.IsFinite(width)) return Math.Max(1, count);
        int fit = Math.Max(1, (int)((width + Gap) / (narrowest + Gap)));
        if (count <= fit) return count;
        int even = Enumerable.Range(1, fit).Last(n => count % n == 0);
        return even == 1 ? fit : even;
    }

    // MARK: General

    public const string Shortcuts = "Shortcuts";
    public static string You => $"You and {AssistantName.Current}";
    public const string ShowBar = "Show the bar";
    public static string ShowBarDetail => $"While {AssistantName.Current} rests. It always comes when you talk or type.";
    /// <summary>What the bar in the picture says, and the tip below it.</summary>
    public static string Bar => $"Ask {AssistantName.Current}\u2026";
    public const string TipInPicture = "Say \u201Cshow desktop\u201D.";

    /// <summary>The shortcuts that have a card. The others are behind Advanced.</summary>
    public static readonly IReadOnlyList<(ShortcutUse Use, string Title, string Detail)> ShortcutCards =
    [
        (ShortcutUse.Talk, "Talk or type", "Once to talk, twice to type."),
        (ShortcutUse.OnOff, "On or off", "The microphone goes with it."),
        (ShortcutUse.Stop, "Stop", "Esc twice works too.")
    ];

    public const string PressKeys = "Press the keys\u2026", LeavesKeys = "Esc leaves it as it was.", ClickToChange = "Click to change it.", NoKey = "No key", NoKeyForThis = "No key for this";

    public static readonly CardText CallsYou = new("name", "Calls you", "Anything you like.");
    public static readonly CardText Personality = new("persona", "Personality", "How it talks.");
    public const string WriteIt = "Write it\u2026";
    public static readonly CardText OpenAtLogin = new("login", "Open at login", "Ready when you are.");
    public static readonly CardText UpdateItself = new("update", "Update itself", "Never while it works.");

    /// <summary>The same card while there is something to say about an update.</summary>
    public static CardText UpdateNow(UpdateStatus status) => status.State switch
    {
        UpdateState.Downloading => UpdateItself with { Detail = "It is downloading." },
        UpdateState.Ready => UpdateItself with { Detail = $"{status.Version} is ready." },
        UpdateState.Installing => UpdateItself with { Detail = "It is restarting." },
        _ => UpdateItself
    };

    // MARK: Model

    public const string WhichAI = "Which AI", HowHard = "How hard it thinks";
    public const string PasteKey = "Paste a key\u2026", SignIn = "Sign in", Change = "Change\u2026";
    public const string TurnedDown = "The key was turned down. Try another one.", Approve = "Approve Benson in your browser.", Works = "Works";

    /// <summary>The models of the provider in use, and at the end the way to all the others.</summary>
    /// <param name="shown">The provider a first setup starts with, before it is the one in use.</param>
    public static IReadOnlyList<ModelPick> Models(AppState state, LLMProviderChoice? shown = null)
    {
        List<ModelPick> picks = [];
        var provider = shown ?? state.ProviderChoice;
        switch (provider)
        {
            case LLMProviderChoice.OpenRouter:
                string router = state.OpenRouterModelId.Trim();
                foreach (var pick in OpenRouterCatalog.QuickPicks)
                {
                    bool isBest = picks.Count == 0;
                    picks.Add(new(pick.Id, isBest ? "fast" : "model", pick.Name, isBest ? "Best" : null, isBest ? "Very fast, and best in our tests." : pick.Note,
                        Is(pick.Id, router), () => state.OpenRouterModelId = pick.Id));
                }
                // One that is not among them stands here itself.
                picks.Add(router.Length > 0 && !picks.Exists(static p => p.IsChosen)
                    ? new(router, "features", OpenRouterCatalog.DisplayName(router), null, "Click to pick another one.", true, Opens: PickOpens.List)
                    : new(string.Empty, "features", AnotherOne, null, "Pick from the whole list.", false, Opens: PickOpens.List));
                return picks;
            case LLMProviderChoice.Pro:
                return [new(state.ProModelId, "fast", OpenRouterCatalog.DisplayName(state.ProModelId), "Included", "Very fast, and best in our tests. When a better one comes, you get it.", true)];
            case LLMProviderChoice.DeepSeek:
                foreach (string id in DeepSeekCatalog.SuggestedModels)
                {
                    bool sees = DeepSeekCatalog.AcceptsImages(id);
                    picks.Add(new(id, sees ? "fast" : "model", DeepSeekCatalog.DisplayName(id), null, sees ? "Sees your screen itself." : "Can\u2019t see pictures.",
                        Is(id, state.DeepSeekModelId), () => state.DeepSeekModelId = id));
                }
                break;
            case LLMProviderChoice.Gemini:
                foreach (string id in GeminiCatalog.SuggestedModels)
                {
                    bool isBest = picks.Count == 0;
                    picks.Add(new(id, isBest ? "fast" : "model", GeminiCatalog.DisplayName(id), null, isBest ? "Quick and cheap." : "Thinks more. Slower, and costs more.",
                        Is(id, state.GeminiModelId), () => state.GeminiModelId = id));
                }
                break;
            case LLMProviderChoice.ChatGPT:
                string plan = state.ChatGPTModel?.Id ?? state.ChatGPTModelId;
                var models = state.ChatGPTModels is { Count: > 0 } known ? known : [new ChatGPTPlanModel(plan, OpenRouterCatalog.DisplayName(plan))];
                foreach (var model in models)
                    picks.Add(new(model.Id, "model", model.Name, null, "On your ChatGPT plan.", model.Id == plan, () => state.ChatGPTModelId = model.Id));
                break;
            case LLMProviderChoice.Custom:
                if (state.CustomModelId.Trim() is { Length: > 0 } own) picks.Add(new(own, "model", own, null, "Your own model.", true, Opens: PickOpens.Advanced));
                break;
            case LLMProviderChoice.OpenAI:
                picks.Add(new(state.OpenAIFastModel, "model", OpenRouterCatalog.DisplayName(state.OpenAIFastModel), null, "Straight from OpenAI.", true));
                break;
            default:
                picks.Add(new(state.AnthropicFastModel, "model", OpenRouterCatalog.DisplayName(state.AnthropicFastModel), null, "Straight from Anthropic.", true));
                break;
        }
        picks.Add(new(string.Empty, "features", AnotherOne, null, "DeepSeek through OpenRouter did best in our tests.", false, Opens: PickOpens.Advanced));
        return picks;

        static bool Is(string id, string chosen) => id.Equals(chosen.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private const string AnotherOne = "Another one\u2026";

    public static string ProTitle(AppState state) => state.UsesPro ? "Connected through Benson Pro" : Security.BensonPro.Name;

    /// <param name="shown">The provider the page shows, when nobody picked one yet.</param>
    public static ModelSource Source(AppState state, LLMProviderChoice? shown = null)
    {
        return (shown ?? state.ProviderChoice) switch
        {
            LLMProviderChoice.OpenRouter => state.HasOpenRouterKey ? Key(true, "OpenRouter") : new(false, "Connect OpenRouter", "Sign in with your browser, or paste a key.", SignIn),
            LLMProviderChoice.Pro => state.HasPro ? new(true, ProTitle(state), Security.BensonPro.SignedIn, Security.BensonPro.Account) : new(false, Security.BensonPro.Name, Security.BensonPro.Offer, Security.BensonPro.Get),
            LLMProviderChoice.DeepSeek => Key(state.HasDeepSeekKey, "DeepSeek"),
            LLMProviderChoice.Gemini => Key(state.HasGeminiKey, "Gemini"),
            LLMProviderChoice.OpenAI => Key(state.HasOpenAIKey, "OpenAI"),
            LLMProviderChoice.ChatGPT => state.HasChatGPTSignIn
                ? new(true, "Connected through ChatGPT", "It counts toward your plan.", Change)
                : new(false, "Connect ChatGPT", "Sign in with your browser.", $"{SignIn}\u2026"),
            LLMProviderChoice.Custom => CustomOpenAIClient.ResolvedEndpointUrl(state.CustomBaseUrl)?.Host is { Length: > 0 } host && state.CustomModelId.Trim().Length > 0
                ? new(true, $"Connected to {host}", "Your own model.", Change)
                : new(false, "Connect your own model", "It needs an address and a name.", "Set it up\u2026"),
            _ => Key(state.HasAnthropicKey, "Anthropic")
        };

        static ModelSource Key(bool isSaved, string name) => isSaved
            ? new(true, $"Connected through {name}", "Your key is saved on this computer.", Change)
            : new(false, $"Connect {name}", $"{AssistantName.Current} needs your key to think.", "Add key\u2026");
    }

    /// <summary>One more line below the models, and one below the effort.</summary>
    public static string? ModelNote(AppState state) => state.ProviderChoice switch
    {
        LLMProviderChoice.DeepSeek => DeepSeekCatalog.NoteFor(state.DeepSeekModelId),
        LLMProviderChoice.Gemini => GeminiCatalog.Note,
        _ => null
    };
    public static string? EffortNote(AppState state) => state.ProviderChoice == LLMProviderChoice.DeepSeek ? DeepSeekCatalog.EffortNote : null;

    /// <summary>On its card.</summary>
    public static string ShortDetail(this SimpleEffortLevel level) => level switch
    {
        SimpleEffortLevel.Fast => "Acts right away.",
        SimpleEffortLevel.Balanced => "Thinks a little first.",
        _ => "For hard tasks. Costs more."
    };

    public const string Speed = "Speed", Care = "Care";
    /// <summary>How quick and how careful it is, out of five: the bars on its card.</summary>
    public static int SpeedOf(SimpleEffortLevel level) => level switch { SimpleEffortLevel.Fast => 5, SimpleEffortLevel.Balanced => 4, _ => 2 };
    public static int CareOf(SimpleEffortLevel level) => level switch { SimpleEffortLevel.Fast => 2, SimpleEffortLevel.Balanced => 4, _ => 5 };
    public static string EffortHelp(SimpleEffortLevel level) => $"{level.Detail()} You can also say it, for example \u201C{level.ToString().ToLowerInvariant()} effort\u201D.";

    // MARK: Voice

    public const string YouSay = "You say", ItListens = "It listens", ItAnswers = "It answers", Sound = "Sound";
    public const string AnotherName = "Another name\u2026", ForExample = "for example: Athena", ItsName = "Its name", Done = "Done.", TextOnly = "Text only";

    /// <summary>What is missing to understand anything well, or null.</summary>
    public static CardText? MissingVoicePack(AppState state) => !AppState.NeedsVoicePack(state.NeedsParakeet, state.IsParakeetInstalled, state.IsSileroVadInstalled) ? null
        : new("voice", "The voice pack is missing", state.IsParakeetDownloading || state.IsSileroVadDownloading ? "It is downloading." : $"{AssistantName.Current} needs it to understand you well.", IsProblem: true);

    /// <param name="isOwn">It has a name the user gave it, or is about to get one.</param>
    public static (string Title, string Detail) Says(string wakeWord, bool isOwn)
    {
        bool hasHey = wakeWord.TrimStart().StartsWith("hey ", StringComparison.OrdinalIgnoreCase);
        return (hasHey ? "\u201CHey\u201D and its name" : ItsName,
            isOwn ? "Two or more syllables you don\u2019t say often." : hasHey ? "Harder to set off by accident." : $"\u201CHey {AssistantName.Current}\u201D works too.");
    }

    public static (string Title, string Detail) Listens(int minutes) => ($"For {OpenMicWindow.Label(minutes)}", "Then say its name again.");
    public static string ListensHelp => $"Counted from the last time you used {AssistantName.Current}. \u201CSleep\u201D ends it at once.";

    public static (string Title, string Detail) Answers(bool aloud) => aloud ? ("Out loud", "Text only when there is something to read.") : ("In text", "Or pick a voice to hear it.");

    public static (string Title, string Detail, bool IsProblem) Answers(DarianVoiceChoice voice, bool hasOpenRouterKey)
    {
        var (title, detail) = Answers(voice != DarianVoiceChoice.Off);
        return !voice.IsVoxtral() ? (title, detail, false)
            : hasOpenRouterKey ? (title, "Its text goes through OpenRouter to be spoken. Nothing is kept.", false)
            : (title, "This voice needs an OpenRouter key. The computer\u2019s own speaks.", true);
    }

    /// <summary>How fast Voxtral speaks cannot be chosen.</summary>
    public static bool HasSpeed(DarianVoiceChoice voice) => voice != DarianVoiceChoice.Off && !voice.IsVoxtral();

    /// <summary>How much of the ring is filled. The choices go from 1 to 60: by the root a minute is still seen.</summary>
    public static double RingShare(int minutes) => Math.Clamp(Math.Sqrt(minutes / 60.0), 0.06, 1);
    public static string RingText(int minutes) => minutes >= 60 ? $"{minutes / 60}h" : $"{minutes}m";

    /// <summary>The bars beside the microphone.</summary>
    public static readonly IReadOnlyList<double> MicShape = [0.3, 0.5, 0.8, 0.6, 1, 0.7, 0.95, 0.6, 0.4, 0.55, 0.75, 0.45, 0.3];
    public const double MicBarWide = 3.2, MicBarGap = 2.5, MicBarsHigh = 28;
    public static double MicBarHigh(double share, bool isListening, double level) => 6 + 20 * share * (isListening ? 0.25 + 0.75 * Math.Clamp(level, 0, 1) : 0.4);

    /// <param name="failure">Why it hears nothing, or null.</param>
    public static CardText Microphone(AppState state, string? failure) => failure is not null
        ? new("mic", "Microphone", failure, IsProblem: true)
        : new("mic", "Microphone", state.HearsAnswers ? "It hears you now." : state.IsMuted ? "Muted." : state.IsWakeListeningEnabled ? "Which one it listens on." : "It is switched off.");

    public static readonly CardText Chimes = new("chime", "Chimes", "A soft sound when it wakes, is done or asks.");
    public const string ChimesHelp = "Reminders always make a sound.";
    public static readonly CardText Names = new("names", "Names to know", "So it spells them right.");
    public const string Add = "Add\u2026", NameOrWord = "A name or a word";
    public static readonly CardText VoiceSpeed = new("fast", "Speed", "How fast it speaks.");

    // MARK: Privacy

    public const string WhatItCanDo = "What it can do", WhenItAsks = "When it asks", NeverLooksAt = "What it never looks at", Allowed = "Allowed";
    public static readonly CardText HearsYou = new("mic", "Hear you", "It stays on this computer.");
    public static readonly CardText SeesScreen = new("see", "See your screen", "Only when a task needs it.");
    public static readonly CardText Clicks = new("click", "Click and type", "For you, in your apps.");
    public static readonly CardText Keys = new("keys", "Keyboard shortcuts", "Esc twice, and push to talk.");

    public static readonly CardText AsksFirst = new("privacy", "Ask me first", "Before it sends, deletes or runs commands.");
    public const string AsksFirstHelp = "You allow it with a click, or say \u201Cgo ahead\u201D. After reading a page or a message it also asks before opening a site you did not name.";
    /// <summary>The question in the picture.</summary>
    public const string Question = "Send this message?", QuestionText = "\u201CRunning 10 minutes late\u201D", Deny = "Deny", Yes = "Send";

    public const string ToldNotToAsk = "You told it not to ask";
    public static string SendingIn(string place) => $"Sending in {place}";

    public const string HideExample = "WhatsApp, or mybank.com", Hide = "Hide";
    public const string HiddenAlready = "Banks and password sites are hidden already. Keys, card numbers and password fields are covered before a picture of the screen leaves this computer.";
    public static string StopHiding(string name) => $"Stop hiding {name}";
    /// <summary>What stands on the tile of a hidden app. A site has a globe.</summary>
    public static string FirstLetter(string name) => name.Trim() is { Length: > 0 } text ? System.Globalization.StringInfo.GetNextTextElement(text).ToUpperInvariant() : "?";

    public static CardText HidesInShares => new("share", "Hide in screen shares", $"The others don\u2019t see {AssistantName.Current}.");
    public const string HidesInSharesHelp = "Keeps the bar and drawings out of Zoom, Meet and Discord shares.";
    public static readonly CardText Remembers = new("keep", "Remember our talks", "Carries on after a restart. Kept on this computer.");
    public static string RemembersHelp => $"Your last 200 requests and what {AssistantName.Current} did, as text. \u201CNew session\u201D clears them.";

    // MARK: Usage

    public const string WhatItCosts = "What it costs", WhatItDid = "What it did";
    public const string ThisSession = "This session", ThisSessionDetail = "Since it began.", Days30 = "Last 30 days", Days30Detail = "Models on this computer are free.",
        Days90 = "Last 90 days", Days90Detail = "As far back as it was counted.";
    public const string ProMonth = "Benson Pro this month", OwnKeys = "Your own keys";
    /// <summary>The plan is paid for, so dollars are only there for who pays somebody else, too.</summary>
    public static bool ShowsCosts(AppState state) => !state.UsesPro || PaidTo(state).Count > 0;
    public static List<(string Name, double Usd)> PaidTo(AppState state) => [.. state.CostByProvider.Where(static paid => paid.Name != Security.BensonPro.Name)];
    /// <summary>What a plan holds, in the order of the cards.</summary>
    public static readonly (string Title, Func<Security.BensonPro.Plan, Security.BensonPro.Share?> Of, bool IsTime)[] InPlan =
        [("AI commands", static plan => plan.Commands, false), ("Images", static plan => plan.Images, false), ("Live", static plan => plan.Live, true)];
    public const string UsedThisMonth = "Used this month.";
    public static (string Text, bool IsLarge)[] UsedOf(Security.BensonPro.Share share, bool isTime) => isTime
        ? [(((share.Used + 59) / 60).ToString("N0"), true), ($" of {share.Of / 60:N0} min", false)]
        : [(share.Used.ToString("N0"), true), ($" of {share.Of:N0}", false)];
    public static CardText DailyLimit => new("limit", "Daily limit", $"{AssistantName.Current} asks before it spends more.");
    /// <summary>How much of the limit is used today, and from where on the bar turns orange.</summary>
    public static double ShareOfLimit(double today, double limit) => limit > 0 ? Math.Clamp(today / limit, 0, 1) : 0;
    public const double NearLimit = 0.8;
    public static string SpentToday(double today, double limit) => $"{CostParts.Of(today).Text} of {Benson.Core.Brain.SpendingGuard.FormatUsd(limit)} today";

    public static string TimeWith => $"Time with {AssistantName.Current}";
    public const string Today = "Today";
    public static string Commands(int count) => count == 1 ? "1 command" : $"{count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} commands";
    public const string TimeHelp = "Talking to it, and the time it works for you. Counted on this computer, for you only.";

    public static readonly CardText WhoWasPaid = new("usage", "Who was paid", "In the last 30 days.");
    public static readonly CardText ActivityLog = new("log", "Activity log", "The newest at the bottom.");
    public const string NothingYet = "Nothing yet.";
    /// <summary>With more lines than this the log scrolls by itself.</summary>
    public const int LinesInFull = 12;
    public static readonly CardText SomethingWrong = new("report", "Something wrong?", "A report for us: timings, settings and the log. No keys, and what you said only as word counts.");
    public const string CopyReport = "Copy report", Copied = "Copied!";
    /// <summary>On the card of this session.</summary>
    public const string NewSession = "New session", NewSessionHelp = "Forgets the conversation so far.";
}
