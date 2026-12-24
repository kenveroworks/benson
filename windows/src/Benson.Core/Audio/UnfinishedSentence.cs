namespace Benson.Core.Audio;

/// <summary>
/// Tells a sentence that has stopped from one that has only paused, and whether what is said next is the rest of it.
/// People stop to think in the middle of a sentence, most of all when they say what a message should say. The rest then
/// arrives as speech of its own, and it reads like conversation, not like a command. It is judged by the sentence it
/// follows and by how soon it began, never by what it sounds like. The Mac has the same rules.
/// </summary>
public static class UnfinishedSentence
{
    private static readonly HashSet<string> BeForms = ["is", "are", "was", "were"];
    private static readonly HashSet<string> Pronouns = ["it", "this", "that", "these", "those", "he", "she", "they", "i", "you", "we"];
    /// <summary>Something has to follow these.</summary>
    private static readonly HashSet<string> Openers =
        ["because", "while", "until", "unless", "than", "whether", "without", "between", "including", "include", "includes", "called", "named", "titled"];
    private static readonly HashSet<string> SayForms =
        ["say", "says", "said", "saying", "tell", "tells", "told", "telling", "mention", "mentions", "mentioned", "mentioning"];
    private static readonly HashSet<string> AskingWords = ["what", "what's", "whats", "how", "how's", "why", "whatever"];
    /// <summary>These ask at the start or after a word like "me" ("show me where it is"), and link two halves elsewhere.</summary>
    private static readonly HashSet<string> LinkingWords = ["where", "where's", "who", "who's", "when", "which"];
    private static readonly HashSet<string> BeforeAQuestion =
        ["me", "us", "know", "see", "out", "show", "check", "explain", "ask", "understand", "remember", "and", "so", "of", "about"];
    private static readonly HashSet<string> QuestionStarts =
        ["is", "are", "was", "were", "do", "does", "did", "can", "could", "would", "should", "will", "has", "have"];
    private static readonly HashSet<string> HoldWords = ["don't", "dont", "not", "never", "didn't", "didnt"];
    /// <summary>Commands that carry words to pass on.</summary>
    private static readonly HashSet<string> Carriers =
        ["say", "saying", "tell", "telling", "ask", "asking", "write", "writing", "type", "typing", "reply", "replying",
         "respond", "responding", "send", "sending", "dictate", "post", "tweet"];

    /// <summary>Speech that begins this many seconds after a command that carries words may still be part of it.</summary>
    public const double PauseWhileDictating = 3.0;
    /// <summary>The same after a sentence that plainly had not ended.</summary>
    public const double PauseMidSentence = 6.0;

    private static string[] Words(string? text) =>
        new string((text ?? string.Empty).ToLowerInvariant().Replace('\u2019', '\'')
                .Select(c => char.IsLetterOrDigit(c) || c == '\'' ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// True when the last words need something after them: "one of the issues is that", "tell Anna that", "the problem
    /// is", "I like it because". Questions and answers that end the same way are complete: "what is that", "show me
    /// where it is", "yes it is", "don't say that".
    /// </summary>
    public static bool EndsOpen(string? text)
    {
        string[] ws = Words(text);
        if (ws.Length < 2) return false;
        string last = ws[^1], previous = ws[^2];
        // "What I like is ..." tells something. "What is ..." and "how good is ..." ask.
        bool tells = ws.Length >= 3 && AskingWords.Contains(ws[0]) && Pronouns.Contains(ws[1]);
        for (int i = 0; i < ws.Length - 1; i++)
        {
            if ((AskingWords.Contains(ws[i]) && !(i == 0 && tells)) || (LinkingWords.Contains(ws[i]) && (i == 0 || BeforeAQuestion.Contains(ws[i - 1])))) return false;
        }
        if (Openers.Contains(last)) return true;
        if (BeForms.Contains(last)) return !Pronouns.Contains(previous);
        if (last != "that" || QuestionStarts.Contains(ws[0])) return false;
        if (BeForms.Contains(previous)) return ws.Length >= 4;
        string[] near = ws[Math.Max(0, ws.Length - 5)..^1];
        if (near.Any(HoldWords.Contains)) return false;
        return near.TakeLast(3).Any(SayForms.Contains) || (previous == "know" && near.Contains("let"));
    }

    /// <summary>The sentence stopped before its end, by its last word, by its punctuation or by what it still needs.</summary>
    public static bool IsUnfinished(string? text) =>
        VoiceEndpointPolicy.HasTrailingContinuationWord(text) || VoiceEndpointPolicy.EndsOnMidThoughtPause(text);

    /// <summary>The command passes words on, so what follows it is what to say, whatever it sounds like.</summary>
    public static bool CarriesWords(string? text)
    {
        string[] ws = Words(text);
        if (ws.Any(Carriers.Contains)) return true;
        int lets = Array.IndexOf(ws, "let");
        return lets >= 0 && Array.IndexOf(ws, "know", lets) >= 0;
    }

    /// <summary>
    /// Whether speech that began <paramref name="gap"/> seconds after the user's own <paramref name="previous"/> words is
    /// plainly the rest of them. It needs no "Benson", and it is not judged by whether it reads like a command.
    /// </summary>
    public static bool IsRest(string? previous, double gap) =>
        IsUnfinished(previous) ? gap <= PauseMidSentence : CarriesWords(previous) && gap <= PauseWhileDictating;
}
