using Benson.Core.Audio;

namespace Benson.Core.Brain;

/// <summary>What the user makes of the offer to take notes of a call.</summary>
public enum OfferAnswer { TakeNotes, NotNow, NeverAgain }

/// <summary>
/// The offer to take notes, for whoever has not switched them on: in the first call, and after that at most once a week. It is
/// only a card, because the others in the call would hear a question. Before the yes nothing is listened to for it.
/// </summary>
public sealed class CallOffer
{
    /// <summary>A call this young may be an app that only tries out the microphone.</summary>
    internal static readonly TimeSpan After = TimeSpan.FromSeconds(20);
    /// <summary>The card goes by itself after this. No answer is "not now".</summary>
    internal static readonly TimeSpan Shows = TimeSpan.FromMinutes(1);
    internal static readonly TimeSpan Again = TimeSpan.FromDays(7);
    /// <summary>How often it looks for a call to offer it in. Nearly always there is none.</summary>
    internal static readonly TimeSpan Look = TimeSpan.FromSeconds(10);

    public const string Question = "You\u2019re in a call. Want me to take notes?";
    public const string Detail = "You get a summary and your tasks when it ends, and no sound is kept. Tell the others first: in many places they have to agree.";
    public const string Yes = "Take notes", NotNow = "Not now", Never = "Never again";
    /// <summary>On the card with the summary.</summary>
    public const string Always = "Do this in every call", IsAlways = "On for every call";

    /// <summary>In the settings.</summary>
    public const string Title = "Suggest notes in calls";
    public static string SettingDetail => $"{State.AssistantName.Current} asks now and then during a call, at most once a week.";

    private TimeSpan? _since, _lastSeen, _shownAt;

    public static bool IsDue(DateTimeOffset? last, DateTimeOffset now) => last is not { } at || (now - at).Duration() >= Again;

    /// <summary>True: show the card. False: put it away. Null: leave it as it is.</summary>
    /// <param name="isPossible">Benson could take notes now, and has nothing else to show.</param>
    public bool? Turn(bool isInCall, bool isPossible, TimeSpan now)
    {
        if (isInCall) (_since, _lastSeen) = (_since ?? now, now);
        else if (_lastSeen is { } seen && now - seen >= JarvisOrchestrator.HungUp) (_since, _lastSeen) = (null, null);
        if (_shownAt is { } shown)
        {
            if (isPossible && _since is not null && now - shown < Shows) return null;
            _shownAt = null;
            return false;
        }
        if (!isInCall || !isPossible || now - _since < After) return null;
        _shownAt = now;
        return true;
    }

    /// <summary>What these words say to the card. In a call only Benson's name brings them here, so a "yes" to the others never does.</summary>
    public static OfferAnswer? Read(string said, string wakeWord, VoiceLexicon.Resolved lexicon)
    {
        string words = NameMatcher.Joined(WakeWordMatcher.StripLeadingWakeWord(said, wakeWord) ?? said);
        foreach (var (label, answer) in new[] { (Yes, OfferAnswer.TakeNotes), (NotNow, OfferAnswer.NotNow), (Never, OfferAnswer.NeverAgain) })
            if (words == NameMatcher.Joined(label)) return answer;
        if (VoiceTurnPolicy.IsPlainYes(said, wakeWord, lexicon) || VoiceTurnPolicy.IsClearGoAhead(said, wakeWord, lexicon)) return OfferAnswer.TakeNotes;
        return VoiceTurnPolicy.IsPlainNo(said, wakeWord, lexicon) ? OfferAnswer.NotNow : null;
    }
}
