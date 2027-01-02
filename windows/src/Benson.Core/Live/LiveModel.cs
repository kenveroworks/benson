using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Live;

/// <summary>
/// Who talks with the user in Live. The first two hear the user, see the screen and answer with a voice of their own. With
/// Voxtral Benson answers itself and only its voice is another one. With none of them its answers are only shown. All are
/// reached through OpenRouter with the key for it, and the ones in <see cref="LiveModels.InPro"/> through Benson Pro as well (<see cref="LiveOffer"/>).
/// </summary>
public enum LiveModel { LiveOne, Voxtral, Realtime, Silent }

public static class LiveModels
{
    public const LiveModel Standard = LiveModel.LiveOne;
    public static readonly IReadOnlyList<LiveModel> All = [LiveModel.LiveOne, LiveModel.Voxtral, LiveModel.Realtime, LiveModel.Silent];
    /// <summary>Benson Pro includes these. The others need an OpenRouter key of one's own.</summary>
    public static readonly IReadOnlyList<LiveModel> InPro = [LiveModel.LiveOne, LiveModel.Silent];

    /// <summary>As OpenRouter names it, and as it is saved.</summary>
    public static string Id(this LiveModel model) => model switch
    {
        LiveModel.Voxtral => VoxtralVoice.Model,
        LiveModel.Realtime => "openai/gpt-realtime-2.1",
        LiveModel.Silent => "none",
        _ => "google/gemini-live-1"
    };

    public static LiveModel Parse(string? id) => All.Where(m => m.Id() == id).Cast<LiveModel?>().FirstOrDefault() ?? Standard;

    public static string Name(this LiveModel model) => model switch
    {
        LiveModel.Voxtral => "Voxtral",
        LiveModel.Realtime => "GPT-Realtime 2.1",
        LiveModel.Silent => "No voice",
        _ => "Gemini Live 1"
    };

    /// <summary>It hears the user itself and answers what is only talk.</summary>
    public static bool TalksItself(this LiveModel model) => model is LiveModel.LiveOne or LiveModel.Realtime;

    /// <summary>It ends by itself when nobody has spoken for so long, in seconds. A live model is paid for while it listens.</summary>
    public static double LongestSilence(this LiveModel model) => model.TalksItself() ? 180 : 600;

    public static string Strength(this LiveModel model) => model switch
    {
        LiveModel.Voxtral => "nothing kept, slower to answer",
        LiveModel.Realtime => "nothing kept, costs more",
        LiveModel.Silent => "only shows its answers",
        _ => "recommended"
    };

    /// <summary>The only company that may run it, as OpenRouter names it. OpenAI itself keeps what it hears, Microsoft doesn't.</summary>
    public static string? OnlyAt(this LiveModel model) => model == LiveModel.Realtime ? "azure" : null;

    /// <summary>What becomes of the user's voice and of the pictures, by OpenRouter's list of what each company does with them.</summary>
    public static string Privacy(this LiveModel model, bool isPro = false)
    {
        string way = isPro ? $"{BensonPro.Name} and OpenRouter" : "OpenRouter";
        if (model == LiveModel.Silent) return $"While Live is on, your words go through {way} as text, to decide what to do. They aren\u2019t kept or used for training.";
        if (!model.TalksItself())
            return $"While Live is on, your words and its answers go through {way} as text, to decide what to do and to be spoken. Neither is kept or used for training.";
        bool isRealtime = model == LiveModel.Realtime;
        return $"While Live is on, your voice and pictures of your screen go to {(isRealtime ? "Microsoft" : "Google")} through {way}. Hidden apps and password fields are left out. "
            + (isRealtime ? "Nothing is kept, and nothing is used for training." : "It isn\u2019t used for training. Google keeps it for up to 55 days.")
            + " To decide what to do, your words also go to a small model as text, and that isn\u2019t kept.";
    }

    /// <summary>
    /// Google's model tells what it heard, in words, takes pictures as they come and goes on by itself after a task. OpenAI's
    /// has to be asked to go on, and keeps every picture, so it gets one only when the user begins to speak.
    /// </summary>
    public static bool IsGoogle(this LiveModel model) => model == LiveModel.LiveOne;

    /// <summary>
    /// As measured in talks of two minutes, with a question every 20 s. All that was said before is paid for again with every
    /// answer, so the list prices alone mislead.
    /// </summary>
    public static string Price(this LiveModel model) => model switch
    {
        LiveModel.Voxtral => "About 0.1 cents an answer, on top of what your model costs",
        LiveModel.Realtime => "About 3 to 6 cents a minute, more in long talks",
        LiveModel.Silent => "Almost nothing on top of what your model costs",
        _ => "About 1 cent a minute, more in long talks"
    };

    // List prices in USD: a minute of listening, a minute of talking, and one picture of the screen.
    public static double PerMinuteHeard(this LiveModel model) => model.IsGoogle() ? 0.005 : model.TalksItself() ? 0.019 : 0;
    public static double PerMinuteSaid(this LiveModel model) => model.IsGoogle() ? 0.018 : model.TalksItself() ? 0.077 : 0;
    public static double PerPicture(this LiveModel model) => model.IsGoogle() ? 0.015 / 60 : model.TalksItself() ? 0.005 : 0;
}

/// <summary>
/// Which voices there are for Live, and what each goes through. With Benson Pro the ones it includes go through that, also when
/// there is an OpenRouter key, so that nobody pays for what is included, and never the other way round when the time is used up.
/// </summary>
/// <param name="IsPro">Benson works with Benson Pro.</param>
/// <param name="HasKey">There is an OpenRouter key.</param>
/// <param name="Picked">What was picked.</param>
public sealed record LiveOffer(bool IsPro, bool HasKey, LiveModel Picked)
{
    public IReadOnlyList<LiveModel> Models => HasKey ? LiveModels.All : IsPro ? LiveModels.InPro : [];
    public bool IsThere => Models.Count > 0;

    /// <summary>Who picked a voice that keeps nothing is not moved to one that does.</summary>
    public LiveModel Model => !IsThere || Models.Contains(Picked) ? Picked : LiveModel.Silent;

    public bool IsIncluded(LiveModel model) => IsPro && LiveModels.InPro.Contains(model);

    /// <param name="time">How much of this month's is used, when that is known.</param>
    public string Price(BensonPro.Share? time = null)
    {
        if (!IsIncluded(Model)) return $"{Model.Price()}. Comes from your OpenRouter credit.";
        if (!Model.TalksItself()) return "Included in Benson Pro. What it does counts as AI commands.";
        return "Included in Benson Pro" + (time is null ? "." : $": {(time.Used + 59) / 60} of {time.Of / 60} minutes used this month.");
    }

    public string Privacy => Model.Privacy(IsIncluded(Model));
}

public enum LivePhase { Connecting, Listening, Speaking }

/// <summary>What the bar shows while Live is on.</summary>
/// <param name="IsWorking">Benson is doing something it was asked for.</param>
/// <param name="Voice">What Benson itself speaks with. Null when a live model does the talking, or nobody.</param>
/// <param name="IsQuiet">What comes of it is seen, so nothing is said while it is done.</param>
public sealed record LiveSign(LivePhase Phase = LivePhase.Connecting, bool IsWorking = false, DarianVoiceChoice? Voice = null, bool IsQuiet = false, bool Tells = false)
{
    public string Text(bool isMuted, string doing)
    {
        if (Phase == LivePhase.Connecting) return "Connecting\u2026";
        if (isMuted) return "Live, muted";
        if (IsWorking && doing.Length > 0) return doing;
        return Phase == LivePhase.Speaking ? "Live, talking" : "Live, listening";
    }
}

/// <summary>"Live mode" and "live mode off". While Live is on it hears everything else itself.</summary>
public static class LiveOrders
{
    private static readonly HashSet<string> Small =
    [
        "hey", "ok", "okay", "so", "now", "please", "can", "could", "you", "let's", "lets", "let", "us", "me", "want", "to", "i", "i'd", "like", "the", "a", "in", "into", "on", "mode", "benson", "thanks"
    ];
    private static readonly HashSet<string> Begins = ["go", "start", "turn", "switch", "begin", "enter", "live", "talk"];
    private static readonly HashSet<string> Closes = ["off", "stop", "end", "exit", "leave", "quit", "close"];
    private static readonly HashSet<string> EndWords = [.. Closes, "turn", "switch", "live"];

    public static bool Starts(string said, string wakeWord) => IsOnly(Words(said, wakeWord), Begins);

    public static bool Ends(string said, string wakeWord)
    {
        var words = Words(said, wakeWord);
        return IsOnly(words, EndWords) && words.Exists(Closes.Contains);
    }

    /// <summary>Nothing is left over: "is the live show on" is something else.</summary>
    private static bool IsOnly(List<string> words, HashSet<string> order) =>
        words.Count is >= 1 and <= 8 && words.Contains("live") && words.TrueForAll(w => Small.Contains(w) || order.Contains(w));

    private static List<string> Words(string said, string wakeWord) =>
        DesktopCommand.Split((WakeWordMatcher.StripLeadingWakeWord(said, wakeWord) ?? said).Replace('\u2019', '\''));
}
