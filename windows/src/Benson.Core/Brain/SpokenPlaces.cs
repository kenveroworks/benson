using System.Text.RegularExpressions;
using Benson.Core.Audio;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// Where a command says to go, when the name alone does not settle it. "My messages" with a website in front can be that
/// site's messages or the Messages app: only the screen tells. "Go back to my claw chapter" names nothing at all: it was
/// heard wrong, and means something that is open. Neither is decided here. The model gets the one fact it cannot see and
/// chooses. The Mac app has the same rules.
/// </summary>
internal static partial class SpokenPlaces
{
    // ---------------- a word that is an app and, as often, a part of the page in front ----------------

    /// <summary>Ordinary words that name an app or site here and a section of many websites.</summary>
    internal static readonly HashSet<string> EverydayWords = new(StringComparer.Ordinal)
    {
        "messages", "mail", "email", "calendar", "notes", "photos", "music", "news", "contacts", "reminders", "books",
        "podcasts", "maps", "files", "tasks", "stocks", "tv", "home"
    };

    /// <summary>Verbs for going somewhere. "Open", "launch" and "start" name an app.</summary>
    private static readonly string[] GoingVerbs =
        ["go onto ", "go on ", "go to ", "head to ", "navigate to ", "take me to ", "visit ", "show me ", "get on "];

    /// <summary>
    /// The word when the command goes to "my messages", "the calendar" or just "messages", as its first step. Null for
    /// "open Notes" and "the Messages app", which name the app.
    /// </summary>
    public static string? PartOfPage(string? command)
    {
        if (Steps(command ?? string.Empty).FirstOrDefault()?.ToLowerInvariant() is not { } first ||
            OpenPhrases.Prefixes.FirstOrDefault(p => first.StartsWith(p, StringComparison.Ordinal)) is not { } verb ||
            OpenPhrases.Target(first) is not { } target || !EverydayWords.Contains(target)) return null;
        string rest = first[verb.Length..];
        if (DesktopCommand.Split(rest).Any(static w => w is "app" or "application")) return null;
        return GoingVerbs.Contains(verb) || rest.StartsWith("my ", StringComparison.Ordinal) || rest.StartsWith("the ", StringComparison.Ordinal) ? target : null;
    }

    /// <param name="app">The installed app that it can mean.</param>
    public static string PartOfPageNote(string word, string? app = null) =>
        $"\"{word.ToUpperInvariant()}\": a website is in front. If this site has its own {word}, perhaps under another name, that is what is meant: go there. Otherwise open the app or site called that{(app is null ? "" : $", here the app \"{NameCatalog.Short(app)}\"")}.";

    /// <summary>
    /// What a sentence begins with, when it can be opened while the user is still talking. Null while a window or a part of
    /// the page in front may be meant.
    /// </summary>
    /// <param name="now">What is open. Null while that is not known.</param>
    public static SpeculativeTarget? TargetToPreOpen(string partialCommand, WindowsNow? now)
    {
        // "Switch back to Claude and": an open window that goes by the name comes before the site of that name.
        if (WindowSwitch.Rest(partialCommand) is { } rest)
        {
            if (now is null || WakeWordMatcher.LooksLikeThirdPersonOrHypothetical(partialCommand)) return null;
            // It may be wanted later, which only the model can tell. And a tab may be meant, which is shown at the end.
            if (WindowSwitch.Window(partialCommand, now.Open, now.Front.Pid, isOver: false) is { } match)
                return match.Next == AfterSwitch.Unclear || WindowSwitch.Tab(partialCommand, match, now.Tabs, now.Seen) is not null ? null : match.Target;
            // It may still be one: "Claude" of "Claude Code".
            return WindowSwitch.Window(partialCommand, now.Open, now.Front.Pid, isOver: true) is null ? VoiceCommandParsers.ExtractSpeculativeTarget("switch to " + rest) : null;
        }
        if (VoiceCommandParsers.ExtractSpeculativeTarget(partialCommand) is not { } target) return null;
        return PartOfPage(partialCommand) is not null && now?.IsBrowserInFront != false ? null : target;
    }

    // ---------------- a name that is nothing ----------------

    private static readonly string[] Returning =
        ["go back to ", "going back to ", "get back to ", "switch back to ", "take me back to ", "bring back ", "back to ", "return to "];

    /// <summary>What people put behind a name: "my Claude chat", "the GitHub tab".</summary>
    internal static readonly string[] Kinds = ["chat", "tab", "page", "window", "app", "site", "website", "conversation", "thread", "document"];
    private static readonly string[] Fillers = ["and ", "then ", "please ", "now ", "just ", "also ", "so ", "ok ", "okay ", "can you ", "could you "];
    private static readonly char[] Edges = [.. " \t\r\n.!?,;:"];

    /// <summary>
    /// The names a longer command goes to, as heard, without the ones that are plainly a site or an app. A command that is
    /// one name and nothing else is settled by <see cref="NameMatcher"/> before a model is asked.
    /// </summary>
    public static List<string> UnsettledNames(string command) =>
        [.. Steps(command).Select(PlaceIn).OfType<string>().Where(static n => !IsKnownName(n) && !IsKnownName(WithoutKind(n))).Distinct().Take(2)];

    private static string? PlaceIn(string step)
    {
        bool Starts(string lead) => step.StartsWith(lead, StringComparison.OrdinalIgnoreCase);
        string? lead = Returning.FirstOrDefault(Starts) ?? (OpenPhrases.Prefixes.FirstOrDefault(Starts) is { } verb and not ("start " or "show me " or "go on ") ? verb : null);
        if (lead is null) return null;
        string name = step[lead.Length..].Trim(Edges);
        foreach (string article in new[] { "the ", "my ", "that ", "our " })
            if (name.StartsWith(article, StringComparison.OrdinalIgnoreCase)) name = name[article.Length..].Trim(Edges);
        return name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length is >= 1 and <= 4 && NameMatcher.Joined(name).Length >= 3 ? name : null;
    }

    internal static string WithoutKind(string name) =>
        Kinds.FirstOrDefault(k => name.EndsWith(" " + k, StringComparison.OrdinalIgnoreCase)) is { } kind ? name[..^(kind.Length + 1)] : name;

    internal static bool IsKnownName(string name) => VoiceCommandParsers.ResolveSiteOrAppTarget(name) is not null;

    /// <summary>The command's steps: "close that and go back to my chat" is two. The dot inside "chess.com" ends nothing.</summary>
    internal static List<string> Steps(string command) => [.. StepEnd().Split($" {command} ").Select(static part =>
    {
        string step = part.Trim(Edges);
        while (Fillers.FirstOrDefault(f => step.StartsWith(f, StringComparison.OrdinalIgnoreCase)) is { } filler) step = step[filler.Length..];
        return step;
    }).Where(static s => s.Length > 0)];

    [GeneratedRegex(@"[.?!,;] |\n| and then | and | then ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StepEnd();

    /// <summary>Below this nothing open sounds enough like it to be worth saying.</summary>
    private const double WorthSaying = 0.62;

    /// <summary>
    /// What is open now and sounds most like <paramref name="heard"/>. The word behind a name is misheard with it ("claw
    /// chapter" for "Claude chat"), so each open thing is compared with those words behind it too.
    /// </summary>
    public static List<NamedThing> Closest(string heard, IEnumerable<NamedThing> open)
    {
        string said = NameMatcher.Joined(heard);
        if (said.Length is 0 or > 40) return [];
        var sounds = SoundMatch.Pronunciations(heard);
        var best = new List<(NamedThing Thing, double Score)>();
        foreach (var thing in open)
        {
            double score = Kinds.Select(k => $"{thing.Name} {k}").Prepend(thing.Name).Max(n => NameMatcher.Likeness(said, sounds, n));
            if (score < WorthSaying) continue;
            int at = best.FindIndex(b => b.Thing.Shown == thing.Shown || NameMatcher.Joined(b.Thing.Name) == NameMatcher.Joined(thing.Name));
            if (at < 0) best.Add((thing, score));
            else if (score > best[at].Score) best[at] = (thing, score);
        }
        double top = best.Select(static b => b.Score).DefaultIfEmpty().Max();
        return [.. best.OrderByDescending(static b => b.Score).Where(b => top - b.Score <= 0.12).Take(3).Select(static b => b.Thing)];
    }

    public static string MisheardNote(string heard, IEnumerable<NamedThing> closest)
    {
        heard = NameCatalog.Short(heard);
        return $"OPEN NOW AND SOUNDING LIKE \"{heard}\": {NameCatalog.List(closest)}. If nothing you see is called \"{heard}\", it was heard wrong and means one of these: go there. Do not search files or the web for it.";
    }
}
