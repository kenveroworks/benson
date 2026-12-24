using Benson.Core.Audio;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// "My messages" with a website in front can be that site's messages or the Messages app: only the screen tells. It is
/// not decided here. The model gets the one fact it may miss and chooses. The Mac app has the same rule.
/// </summary>
internal static class SpokenPlaces
{
    /// <summary>Ordinary words that name an app or site here and a section of many websites.</summary>
    private static readonly HashSet<string> EverydayWords = new(StringComparer.Ordinal)
    {
        "messages", "mail", "email", "calendar", "notes", "photos", "music", "news", "contacts", "reminders", "books",
        "podcasts", "maps", "files", "tasks", "stocks", "tv", "home"
    };

    /// <summary>Verbs for going somewhere. "Open", "launch" and "start" name an app.</summary>
    private static readonly string[] GoingVerbs =
        ["go onto ", "go on ", "go to ", "head to ", "navigate to ", "take me to ", "visit ", "show me ", "get on "];

    private static readonly string[] OtherVerbs =
        ["open up ", "open ", "switch to ", "pull up ", "bring up ", "launch ", "start "];

    private static readonly string[] StepEnds = [", ", ". ", "; ", "? ", "! ", " and ", " then "];

    /// <summary>
    /// The word when the command goes to "my messages", "the calendar" or just "messages", as its first step. Null for
    /// "open Notes" and "the Messages app", which name the app.
    /// </summary>
    public static string? PartOfPage(string? command)
    {
        string low = (command ?? string.Empty).Trim().ToLowerInvariant();
        foreach (string filler in new[] { "please ", "now ", "okay ", "ok ", "can you ", "could you " })
            if (low.StartsWith(filler, StringComparison.Ordinal)) low = low[filler.Length..];
        foreach (string end in StepEnds)
            if (low.IndexOf(end, StringComparison.Ordinal) is > 0 and var at) low = low[..at];
        string? going = GoingVerbs.FirstOrDefault(v => low.StartsWith(v, StringComparison.Ordinal));
        string? verb = going ?? OtherVerbs.FirstOrDefault(v => low.StartsWith(v, StringComparison.Ordinal));
        if (verb is null) return null;
        string name = low[verb.Length..].Trim(' ', '.', ',', '!', '?', ';', ':');
        bool isTheirs = false;
        foreach (string article in new[] { "my ", "the " })
        {
            if (!name.StartsWith(article, StringComparison.Ordinal)) continue;
            name = name[article.Length..].Trim();
            isTheirs = true;
            break;
        }
        if (name.EndsWith(" please", StringComparison.Ordinal)) name = name[..^7].TrimEnd(' ', ',');
        return EverydayWords.Contains(name) && (going is not null || isTheirs) ? name : null;
    }

    public static string PartOfPageNote(string word) =>
        $"\"{word.ToUpperInvariant()}\": a website is in front. If this site has its own {word}, perhaps under another name, that is what is meant: go there. Otherwise open the app or site called that.";

    /// <summary>
    /// What to open while the user is still speaking. A word that may be a part of the page in front waits for the whole
    /// command.
    /// </summary>
    public static SpeculativeTarget? TargetToPreOpen(string partial) =>
        PartOfPage(partial) is null ? VoiceCommandParsers.ExtractSpeculativeTarget(partial) : null;
}
