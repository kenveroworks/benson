using System.Text.RegularExpressions;
using Benson.Core.Networking;

namespace Benson.Core.Audio;

/// <summary>What is left of a short order to Benson without its name, politeness and the small words around it.</summary>
internal static partial class ShortOrder
{
    private static readonly string[] Leads =
    [
        "by the way", "btw", "actually", "just", "oh", "alright", "all right", "now", "uh", "um", "umm", "er", "erm", "ah", "hmm", "so", "okay", "ok",
        "hey", "well"
    ];
    private static readonly string[] Ends = [" please", " now", " again", " thanks", " thank you"];

    /// <summary>Null when it is about somebody else, or only might be. The first one is empty when nothing is left.</summary>
    internal static string[]? Words(string said, string wakeWord)
    {
        if (WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(said)) return null;
        var names = WakePhraseChoice.Names(wakeWord);
        string text = Trim(said), before;
        do
        {
            before = text;
            text = Trim(WakeWordMatcher.StripPoliteLead(text));
            foreach (string lead in Leads)
                if (text.Length > lead.Length && text.StartsWith(lead, StringComparison.OrdinalIgnoreCase) && !char.IsLetter(text[lead.Length])) text = Trim(text[lead.Length..]);
            foreach (string name in names) text = WakeWordMatcher.StripLeadingWakeWord(text, name) ?? text;
            foreach (string end in Ends)
                if (text.EndsWith(end, StringComparison.OrdinalIgnoreCase)) text = Trim(text[..^end.Length]);
            foreach (string name in names)
                if (VoiceTurnPolicy.FindWakeMatchRanges(text, name) is [.., var last] && last.Start > 0 && last.End == text.Length) text = Trim(text[..last.Start]);
        } while (text != before);
        return NoLetters().Split(text.ToLowerInvariant());
    }

    private static string Trim(string text) => WakeWordMatcher.TrimWhitespaceAndPunctuation(text);

    [GeneratedRegex(@"[^\p{L}]+")]
    private static partial Regex NoLetters();
}
