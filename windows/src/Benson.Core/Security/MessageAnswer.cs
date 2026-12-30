using Benson.Core.Audio;

namespace Benson.Core.Security;

public enum MessageAnswerKind
{
    Yes,
    No,
    Words,
    /// <summary>A mutter, a word to someone else, or something that was playing: the question stays.</summary>
    NotForBenson
}

/// <summary>
/// What the user said to "Shall I send this?". A plain yes or no is settled here, at once; anything else goes to the
/// model, which knows the message and can tell "a bit shorter" from "that's perfect". The same rules as
/// <c>MessageAnswer</c> on the Mac.
/// </summary>
/// <param name="Said">The words, for the model. Empty unless <see cref="MessageAnswerKind.Words"/>.</param>
/// <param name="MayMeanYes">The model may take the words as a yes to exactly this message.</param>
public readonly record struct MessageAnswer(MessageAnswerKind Kind, string Said = "", bool MayMeanYes = false)
{
    /// <summary>Words that change neither a yes nor a no.</summary>
    private static readonly string[] Around =
        ["it", "that", "this", "please", "thanks", "thank", "you", "now", "just", "do", "ok", "okay", "and", "then"];

    private static readonly string[] Mutters =
        ["um", "uh", "hm", "hmm", "mm", "mmm", "er", "erm", "ah", "oh", "huh", "eh", "so", "well"];

    private static readonly string[] OpinionLeads = ["that ", "thats ", "it ", "its ", "this ", "looks ", "sounds ", "i like ", "i love "];

    /// <param name="isHeldForMedia">Something plays through the speakers: only words with Benson's name in them count.</param>
    /// <param name="yesNeedsName">
    /// Benson cannot tell whether something plays, so a yes needs its name, except for the words that approve every card.
    /// </param>
    /// <param name="filterSideTalk">Drop what sounds like talk to someone else. Off for what was typed to Benson.</param>
    /// <param name="modelTellsSideTalk">The model is asked what was meant, and says whether it was for Benson at all.</param>
    /// <param name="leaves">
    /// The name of the button that goes on, at a card about leaving something. "Leave it" is no plain no there, "stay" is.
    /// </param>
    public static MessageAnswer Read(
        string? heard,
        string wakeWord,
        VoiceLexicon.Resolved lexicon,
        bool isHeldForMedia = false,
        bool yesNeedsName = false,
        bool filterSideTalk = true,
        bool modelTellsSideTalk = false,
        string? leaves = null)
    {
        string raw = heard ?? string.Empty;
        bool isNamed = VoiceTurnPolicy.ExtractAfterWakeWord(raw, wakeWord, requireDirectAddress: true, lexicon) is not null;
        string said = WakeAndSttController.CleanRefinedTranscript(raw, wakeWord, capturedViaWakeWord: false);
        if (!said.Any(char.IsLetter) || (isHeldForMedia && !isNamed)) return new(MessageAnswerKind.NotForBenson);

        bool isLeaving = Words(leaves).Contains("leave");
        var words = Words(said);
        // "Don't leave" is a plain no. "No, leave" can mean either.
        if (isLeaving) words = [.. words.Where((w, i) => i == 0 || w != "leave" || words[i - 1] is not ("dont" or "not" or "never"))];
        // Benson's own question, heard by the microphone.
        if ($" {string.Join(' ', Words(ConfirmCopy.MessageQuestion))} ".Contains($" {string.Join(' ', words)} ", StringComparison.Ordinal))
            return new(MessageAnswerKind.NotForBenson);
        var yes = lexicon.YesWords.Concat(lexicon.ConfirmWords.SelectMany(Words)).Concat(["send", "post"]).ToHashSet(StringComparer.Ordinal);
        var no = lexicon.DenyWords.SelectMany(Words).Concat(["no", "nope", "nah", "dont", "not"]).Concat(isLeaving ? ["stay", "keep"] : ["leave"])
            .ToHashSet(StringComparer.Ordinal);
        var around = Words(wakeWord).Concat(Around).ToHashSet(StringComparer.Ordinal);
        if (words.Any(no.Contains))
        {
            if (words.All(w => no.Contains(w) || yes.Contains(w) || around.Contains(w) || w == "yet")) return new(MessageAnswerKind.No);
        }
        else if (words.Any(yes.Contains) && words.All(w => yes.Contains(w) || around.Contains(w)))
        {
            bool counts = !yesNeedsName || isNamed || VoiceTurnPolicy.ConfirmationAnswer(said, lexicon) == true;
            return new(counts ? MessageAnswerKind.Yes : MessageAnswerKind.NotForBenson);
        }
        // Right after the question a few words are the answer, whatever they are ("that's perfect", "nice"). A longer
        // sentence without the name has to read as said to Benson, or as being about the message.
        bool isMutter = words.All(Mutters.Contains) || WakeWordMatcher.LooksLikeAsrHallucinationLoop(said);
        string line = string.Join(' ', words) + ' ';
        bool isAboutIt = words.Count <= 4 || (words.Count <= 8 && OpinionLeads.Any(o => line.StartsWith(o, StringComparison.Ordinal)));
        if (isMutter || (!modelTellsSideTalk && !isNamed && !isAboutIt && VoiceTurnPolicy.ShouldDropOpenMicCommand(said, filterSideTalk, answerWindowOpen: true, lexicon)))
        {
            return new(MessageAnswerKind.NotForBenson);
        }
        return new(MessageAnswerKind.Words, said, OutboundSendPolicy.MayMeanYes(said) && (!yesNeedsName || isNamed));
    }

    /// <summary>
    /// "Send it", "allow", "post that": a yes that tells Benson to go, which nobody starts another sentence with as they do
    /// with a plain "yes". It needs no long wait for what may follow.
    /// </summary>
    public static bool IsGoAhead(string? heard, string wakeWord, VoiceLexicon.Resolved lexicon, bool yesNeedsName = false) =>
        Read(heard, wakeWord, lexicon, yesNeedsName: yesNeedsName).Kind == MessageAnswerKind.Yes &&
        VoiceTurnPolicy.MatchesAnyPhrase(heard, lexicon.ConfirmWords.Concat(["send", "post"]).ToHashSet(StringComparer.Ordinal));

    /// <summary>The words in small letters, "don't" as "dont".</summary>
    private static List<string> Words(string? text) =>
        SubmitPolicy.Words((text ?? string.Empty).Replace("\u2019", "'").Replace("'", string.Empty), keepDigits: false);
}
