namespace Benson.Core.Audio;

public enum VoiceHoldStep
{
    Hold,
    /// <summary>Carry on with the task.</summary>
    Release,
    /// <summary>A correction, an answer or a new instruction: it is waited for, and the model plans again with it.</summary>
    Redirect
}

public readonly record struct VoiceHoldDecision(VoiceHoldStep Step, string Why = "")
{
    public static readonly VoiceHoldDecision Hold = new(VoiceHoldStep.Hold), Redirect = new(VoiceHoldStep.Redirect);
    public static VoiceHoldDecision Release(string why) => new(VoiceHoldStep.Release, why);
}

/// <summary>
/// "Wait" and "no" while a task runs. As soon as the recognizer writes the user's first word, Benson begins nothing new.
/// When the words turn out to be a correction, an answer or a new instruction, it waits for the sentence to end and plans
/// again with it. When they were not meant for Benson, it carries on within about a second. Sound without words (noise, a
/// cough, the TV, the end of the command's own last word) holds nothing. The Mac has the same rules.
/// </summary>
public static class VoiceHoldPolicy
{
    /// <summary>The recognizer took the words back, so only fillers or nothing is left: carry on.</summary>
    public const int NoWordsReleaseMs = 900;
    /// <summary>
    /// Speech that begins this soon after a command is still its tail: the last syllable, a breath, a "please". It starts a
    /// hold only when it opens a correction.
    /// </summary>
    public const int CommandTailMs = 700;
    /// <summary>This many words that start neither like a correction nor like an instruction: someone else.</summary>
    public const int ReleaseAfterWords = 3;
    /// <summary>The longest hold for speech that is neither.</summary>
    public const int MaxHoldMs = 3_000;
    /// <summary>
    /// The longest hold for a correction, an instruction or the rest of a command. Nothing runs while the user talks to
    /// Benson, however long the sentence is, so this only ends a hold that something else keeps open.
    /// </summary>
    public const int MaxCorrectionHoldMs = 60_000;
    /// <summary>No new words for this long: the speaker is done.</summary>
    public const int EndOfSpeechMs = 800;
    /// <summary>After a correction or an instruction has ended, how long it may take until it arrives in writing.</summary>
    public const int SteeringGraceMs = 2_000;
    /// <summary>The same while the microphone still has the sentence open: the speaker is thinking, not done.</summary>
    public const int OpenSentenceGraceMs = 8_000;

    /// <summary>Words that open a correction to what Benson is doing.</summary>
    internal static readonly HashSet<string> LeadWords =
        ["no", "nope", "nah", "not", "wait", "actually", "instead", "wrong", "undo", "cancel", "different", "other", "another", "oops", "nevermind"];

    /// <summary>Answers. People also fill a conversation with them ("yeah, so anyway"), so they count only when little else is said.</summary>
    private static readonly HashSet<string> AnswerWords = ["yes", "yeah", "yep", "yup", "sure", "ok", "okay", "correct", "right", "exactly"];
    private const int MaxAnswerWords = 2;

    private static readonly HashSet<string> LeadPhrases =
    [
        "hold on", "hang on", "one sec", "one second", "just a", "go back", "never mind", "the other", "that one", "this one", "the first",
        "the second", "the third", "the last", "the next", "the top", "the bottom", "the left", "the right", "not that", "not this", "do it",
        "go ahead", "try again", "the blue", "the red", "the green", "the big", "the small"
    ];

    /// <summary>Sounds that mean nothing at the start of a sentence.</summary>
    internal static readonly HashSet<string> Fillers = ["um", "umm", "uhm", "uh", "uhh", "er", "erm", "ah", "oh", "hm", "hmm", "mm", "mhm"];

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

    /// <summary>
    /// Whether <paramref name="text"/> starts the way a correction or an answer to Benson does ("no", "wait", "not that one",
    /// "yes"), or names Benson first.
    /// </summary>
    public static bool StartsLikeCorrection(string text, string wakeWord = "benson")
    {
        var words = Words(text).SkipWhile(Fillers.Contains).ToList();
        if (words.Count == 0) return false;
        return LeadWords.Contains(words[0]) || (words.Count <= MaxAnswerWords && AnswerWords.Contains(words[0]))
            || (words.Count >= 2 && LeadPhrases.Contains(words[0] + " " + words[1])) || AddressesBenson(text, wakeWord);
    }

    /// <summary>Benson is spoken to ("Benson, the other one"), not spoken about ("I told Benson").</summary>
    public static bool AddressesBenson(string text, string wakeWord = "benson") => VoiceTurnPolicy.ClassifyDormantWake(text, wakeWord).IsDirect;

    /// <summary>
    /// Whether speech during a task starts a hold. That sound began never does, only a word that was written down.
    /// </summary>
    /// <param name="heard">The text since the speech began.</param>
    /// <param name="msAfterCommand">How long after the last command the speech began. Null when there was none.</param>
    /// <param name="needsName">Open mic is off, so only speech that names Benson counts.</param>
    /// <param name="continuesCommand">
    /// The speech began moments after the command, which has done nothing yet, so it may be the rest of it. It holds until it
    /// ends.
    /// </param>
    public static bool ShouldStartHold(string heard, int? msAfterCommand, string wakeWord = "benson", bool needsName = false, bool continuesCommand = false)
    {
        var spoken = Words(heard).Where(w => !Fillers.Contains(w)).ToList();
        // A recognizer makes single letters out of noise.
        if (!spoken.Any(w => w.Length >= 2)) return false;
        if (needsName && VoiceTurnPolicy.ClassifyDormantWake(heard, wakeWord).IsNone) return false;
        if (continuesCommand || StartsLikeCorrection(heard, wakeWord)) return true;
        if (msAfterCommand < CommandTailMs) return false;
        // The hold would end at once.
        return spoken.Count < ReleaseAfterWords || OpenMicAddressee.OpeningOf(heard) != OpenMicAddressee.Opening.Other;
    }

    /// <summary>A whole sentence that is short enough to be an answer or a correction by itself: "no", "yes", "not that".</summary>
    public static bool IsShortCorrection(string text, string wakeWord = "benson") =>
        Words(text).Count is > 0 and <= 4 && StartsLikeCorrection(text, wakeWord);

    /// <summary>Whether new words after a pause that counted as the end ("open the ... settings page") keep the hold going.</summary>
    public static bool ContinuesAfterPause(long heldMs) => heldMs < MaxCorrectionHoldMs;

    /// <summary>What to do with what was heard so far.</summary>
    /// <param name="hasEnded">The speaker has paused long enough to count as done.</param>
    public static VoiceHoldDecision Decide(string heard, long heldMs, bool hasEnded, string wakeWord = "benson", bool needsName = false, bool continuesCommand = false)
    {
        var words = Words(heard).Where(w => !Fillers.Contains(w)).ToList();
        if (words.Count == 0) return hasEnded || heldMs >= NoWordsReleaseMs ? VoiceHoldDecision.Release("no words") : VoiceHoldDecision.Hold;
        if (continuesCommand) return hasEnded || heldMs >= MaxCorrectionHoldMs ? VoiceHoldDecision.Redirect : VoiceHoldDecision.Hold;
        if (WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(heard)) return VoiceHoldDecision.Release("not meant for Benson");

        var tooLong = VoiceHoldDecision.Release("held too long");
        bool namesBenson = AddressesBenson(heard, wakeWord);
        if (namesBenson || (!needsName && StartsLikeCorrection(heard, wakeWord)))
        {
            if (hasEnded) return VoiceHoldDecision.Redirect;
            // "Yes" or "okay" so far: an answer if it stops here, small talk if it goes on.
            if (!namesBenson && AnswerWords.Contains(words[0])) return heldMs >= MaxHoldMs ? tooLong : VoiceHoldDecision.Hold;
            return heldMs >= MaxCorrectionHoldMs ? VoiceHoldDecision.Redirect : VoiceHoldDecision.Hold;
        }
        // An instruction is taken once it ends, so nothing may run between its third word and that.
        var opening = needsName ? OpenMicAddressee.Opening.Other : OpenMicAddressee.OpeningOf(heard);
        if (opening == OpenMicAddressee.Opening.Instruction)
        {
            if (hasEnded) return VoiceHoldDecision.Redirect;
            return heldMs >= MaxCorrectionHoldMs ? tooLong : VoiceHoldDecision.Hold;
        }
        if (hasEnded || (words.Count >= ReleaseAfterWords && opening == OpenMicAddressee.Opening.Other)) return VoiceHoldDecision.Release("not a correction");
        return heldMs >= MaxHoldMs ? tooLong : VoiceHoldDecision.Hold;
    }
}
