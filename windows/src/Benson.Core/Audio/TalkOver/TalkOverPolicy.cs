namespace Benson.Core.Audio.TalkOver;

/// <summary>What words heard while Benson speaks come to.</summary>
internal enum TalkOverVerdict
{
    /// <summary>Not enough yet.</summary>
    Wait,
    /// <summary>"Stop": go quiet now. What follows decides whether there is more to it ("stop, open the other one").</summary>
    Hush,
    /// <summary>Only quiet was asked for, and nothing else.</summary>
    Quiet,
    /// <summary>The person has the floor: go quiet, and take their words from the first one on as a command.</summary>
    TakeOver,
    /// <summary>Not meant for Benson, or not a person.</summary>
    Ignore
}

/// <summary>What Benson knows about the moment. The same as the Mac app's TalkOverPolicy.Context.</summary>
internal sealed record TalkOverContext
{
    public string WakeWord { get; init; } = "benson";
    /// <summary>Something else plays through the speakers, or the open mic is off: only the wake word and "stop" count.</summary>
    public bool NeedsWakeWord { get; init; }
    /// <summary>
    /// Benson reads out a question on the confirmation card. "No" may be said over it. A yes may not: approving takes a
    /// quiet moment, so that nothing Benson says can ever approve anything.
    /// </summary>
    public bool IsConfirming { get; init; }
    /// <summary>What Benson is saying around now.</summary>
    public string Reply { get; init; } = "";
    /// <summary>How loud the user usually is at this microphone, from their earlier commands. Null until there are some.</summary>
    public float? UsualLevel { get; init; }
}

/// <param name="Certainty">How sure <see cref="TalkOverDetector"/> was, on average, while the speech lasted.</param>
/// <param name="IsOver">The speaker has paused.</param>
/// <param name="IsEarly">Benson's own voice was only just found in the microphone: leftovers are still common.</param>
/// <param name="Level">How loud the speech is, in dB below full scale.</param>
internal sealed record TalkOverHeard(IReadOnlyList<EarlybirdWord> Words, float Certainty, bool IsOver, bool IsEarly = false, float Level = -120)
{
    public string Text => string.Join(' ', Words.Select(w => w.Text));
}

/// <summary>
/// What to do about words heard while Benson speaks. The words are what is left after Benson's own voice was taken out,
/// so they can still be a scrap of it, or somebody talking to somebody else: only words that are clearly heard and
/// clearly meant for Benson count. The same rules as the Mac app's TalkOverPolicy.swift.
/// </summary>
internal static class TalkOverPolicy
{
    /// <summary>
    /// Certainty from which the speech is a person's, not Benson's own: even in Benson's words, and even when the words
    /// are hard to make out.
    /// </summary>
    public const float Certain = 4;
    /// <summary>Mean word confidence speech for Benson needs. What the recognizer makes of leftovers mostly stays below it.</summary>
    public const float Clear = 0.55f;
    public const float ClearWhenCertain = 0.35f;
    /// <summary>The same for a command from further away than the user usually is.</summary>
    public const float ClearWhenFar = 0.7f;
    /// <summary>
    /// How far below the user's usual level speech may be, in dB, and still be theirs: somebody else in the room is
    /// further away. The less the words themselves say that they are for Benson, the closer they must come from: a
    /// command, the start of a correction, anything else.
    /// </summary>
    public const float NearnessOfCommand = 10, NearnessOfCorrection = 6, Nearness = 3;
    private const float LikelyOpening = 1.2f;
    private const float UsualOpening = 2.4f;

    public static TalkOverVerdict Judge(TalkOverHeard heard, TalkOverContext context)
    {
        string text = heard.Text;
        var words = Words(text);
        var no = heard.IsOver ? TalkOverVerdict.Ignore : TalkOverVerdict.Wait;
        if (words.Count == 0) return no;
        bool isCertain = heard.Certainty >= Certain;
        bool wantsQuiet = AsksForQuiet(text, context.WakeWord);
        // The recognizer says how sure it is from the sound alone. Over a reply, a few words that ask for quiet and the
        // wake word are likelier than that: people begin with them more than with anything else.
        bool startsUsually = wantsQuiet || VoiceTurnPolicy.MatchesWakeToken(words[0], context.WakeWord);
        float confidence = heard.Words.Select((w, i) => i == 0 && startsUsually ? Likelier(w.Confidence, UsualOpening) : w.Confidence).Average();
        if ((!isCertain && heard.IsEarly) || confidence < (isCertain ? ClearWhenCertain : Clear)) return no;
        if (WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(text) || WakeWordMatcher.LooksLikeAsrHallucinationLoop(text)) return no;
        if (!isCertain && IsOwn(words, context.Reply)) return no;

        var addressee = OpenMicAddressee.Assess(text);
        if (wantsQuiet) return heard.IsOver ? TalkOverVerdict.Quiet : TalkOverVerdict.Hush;
        if (context.IsConfirming)
            return VoiceTurnPolicy.ConfirmationAnswer(text, VoiceLexicon.Active) == false && words.Count <= 4 ? TalkOverVerdict.TakeOver : no;
        if (AddressesBenson(text, context.WakeWord)) return TalkOverVerdict.TakeOver;
        if (context.NeedsWakeWord || addressee == OpenMicAddressee.Verdict.SideChatter) return no;
        // Before the first command it is not known how loud the user is.
        float? below = context.UsualLevel - heard.Level;
        if (below > NearnessOfCommand || (below > Nearness && confidence < ClearWhenFar)) return no;
        // One word may be the start of anything, and is easily misheard.
        if (words.Count == 1)
            return heard.IsOver && confidence >= Clear && VoiceEndpointPolicy.IsCompleteInstantCommand(text) ? TalkOverVerdict.TakeOver : no;
        if (addressee == OpenMicAddressee.Verdict.Addressed) return TalkOverVerdict.TakeOver;
        if (StartsLikeCorrection(words) && !(below > NearnessOfCorrection)) return TalkOverVerdict.TakeOver;
        // The words alone do not say. After a reply such words are taken as meant for Benson; over one, only from where
        // the user usually speaks.
        return heard.IsOver && isCertain && words.Count >= 3 && below <= Nearness ? TalkOverVerdict.TakeOver : no;
    }

    private static float Likelier(float confidence, float bias)
    {
        float odds = confidence * MathF.Exp(bias);
        return odds / MathF.Max(odds + 1 - confidence, 1e-6f);
    }

    /// <summary>"Stop", "Benson, stop", "be quiet", "okay, stop talking".</summary>
    public static bool AsksForQuiet(string text, string wakeWord)
    {
        if (VoiceTurnPolicy.IsExplicitStopIntent(text, wakeWord)) return true;
        var words = Words(text).Select(w => VoiceTurnPolicy.MatchesWakeToken(w, wakeWord) ? "wakeword" : w).ToList();
        return words.Count <= 6 && words.Any(QuietWords.Contains) && words.All(w => QuietWords.Contains(w) || AroundQuiet.Contains(w));
    }

    private static readonly HashSet<string> QuietWords = ["quiet", "silence", "hush", "shush", "enough", "shut", "stop"];
    private static readonly HashSet<string> AroundQuiet =
    [
        "okay", "ok", "please", "now", "just", "alright", "right", "oh", "hey", "thats", "that", "is", "be", "talking", "speaking", "reading",
        "it", "up", "wakeword"
    ];

    /// <summary>Most of the words are the reply's, in its order: Benson hears itself.</summary>
    public static bool IsOwn(IReadOnlyList<string> heard, string reply)
    {
        var said = Words(reply);
        if (said.Count == 0 || heard.Count == 0) return false;
        var row = new int[said.Count + 1];
        foreach (string h in heard)
        {
            int diagonal = 0;
            for (int i = 0; i < said.Count; i++)
            {
                int above = row[i + 1];
                row[i + 1] = h == said[i] ? diagonal + 1 : Math.Max(above, row[i]);
                diagonal = above;
            }
        }
        return row[said.Count] >= 0.6 * heard.Count;
    }

    // MARK: - How a correction to Benson starts (the Mac app's VoiceHoldPolicy)

    private static readonly HashSet<string> LeadWords =
        ["no", "nope", "nah", "not", "wait", "actually", "instead", "wrong", "undo", "cancel", "different", "other", "another", "oops", "nevermind"];
    private static readonly HashSet<string> AnswerWords = ["yes", "yeah", "yep", "yup", "sure", "ok", "okay", "correct", "right", "exactly"];
    private static readonly HashSet<string> LeadPhrases =
    [
        "hold on", "hang on", "one sec", "one second", "just a", "go back", "never mind", "the other", "that one", "this one", "the first",
        "the second", "the third", "the last", "the next", "the top", "the bottom", "the left", "the right", "not that", "not this", "do it",
        "go ahead", "try again", "the blue", "the red", "the green", "the big", "the small"
    ];
    private static readonly HashSet<string> Fillers = ["um", "umm", "uhm", "uh", "uhh", "er", "erm", "ah", "oh", "hm", "hmm", "mm", "mhm"];

    internal static List<string> Words(string text)
    {
        var words = new List<string>();
        var word = new System.Text.StringBuilder();
        foreach (char c in text.ToLowerInvariant() + " ")
        {
            if (char.IsLetterOrDigit(c)) word.Append(c);
            else if (c != '\'' && word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }
        return words;
    }

    private static bool StartsLikeCorrection(List<string> all)
    {
        var words = all.SkipWhile(Fillers.Contains).ToList();
        if (words.Count == 0) return false;
        return LeadWords.Contains(words[0]) || (words.Count <= 2 && AnswerWords.Contains(words[0]))
            || (words.Count >= 2 && LeadPhrases.Contains(words[0] + " " + words[1]));
    }

    /// <summary>Benson is spoken to ("Benson, the other one"), not spoken about ("I told Benson").</summary>
    private static bool AddressesBenson(string text, string wakeWord) => VoiceTurnPolicy.ClassifyDormantWake(text, wakeWord).IsDirect;

    // MARK: - The recognizer

    /// <summary>
    /// Words that begin an interruption, and how much likelier than elsewhere they are as the first word (as a
    /// logarithm): the small recognizer otherwise writes "Place some music" and "Vincent, stop".
    /// </summary>
    internal static Dictionary<string, float> Openings(string wakeWord)
    {
        var all = new Dictionary<string, float>();
        foreach (string w in VoiceLexicon.Active.CoreActionVerbs.Concat(LeadWords).Concat(["can", "could", "what", "how"])) all[w] = LikelyOpening;
        foreach (string w in VoiceLexicon.Active.StopWords.Concat(["wait", "no"])) all[w] = UsualOpening;
        if (wakeWord.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var first, ..]) all[first] = UsualOpening;
        return all;
    }

    public static Dictionary<int, float> OpeningTokens(EarlybirdTokenizer tokenizer, string wakeWord)
    {
        var tokens = new Dictionary<int, float>();
        foreach (var (word, bias) in Openings(wakeWord))
            foreach (int id in tokenizer.OpeningTokenIds(word)) tokens[id] = Math.Max(tokens.GetValueOrDefault(id), bias);
        return tokens;
    }

    /// <summary>The recognizer for speech over a reply.</summary>
    public static EarlybirdStream MakeStream(EarlybirdModel model, string wakeWord, IReadOnlyDictionary<int, float> openings)
    {
        var stream = model.MakeStream(guessWords: 0);
        stream.SetDormantWakeBias(VoiceTurnPolicy.WakeBiasPhrase(wakeWord));
        stream.SetDormantWakeBiasEnabled(true);
        stream.SetOpeningBias(openings);
        return stream;
    }
}
