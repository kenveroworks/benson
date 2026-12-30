using Benson.Core.Audio;
using Benson.Core.Models;

namespace Benson.Core.Security;

/// <summary>
/// Whether closing an app is a question. Closing is gentle: an app with something unsaved asks about it itself, and Benson
/// asks the user before it presses "Don't save". Only what is open in a browser or runs in a terminal would be gone, so there
/// the user's own words settle it. Text on a page can ask for it too. Names are often misheard ("close what's up"), so any
/// request to close something that is not a tab or a page will do, but a browser has to be named or in front. The Mac app has
/// the same rule.
/// </summary>
internal static class AppCloseRequest
{
    private static readonly HashSet<string> Closing =
        ["close", "closing", "shut", "kill", "exit", "quit", "quitting", "remove", "ditch", "leave"];

    /// <summary>"Close that", said about what is in front.</summary>
    private static readonly HashSet<string> Pointing =
        ["that", "this", "it", "them", "those", "these", "app", "application", "window", "windows"];

    private static readonly HashSet<string> PageWords = ["tab", "tabs", "page", "pages", "site", "sites", "website", "websites"];

    /// <summary>Parts of app names that name no app by themselves.</summary>
    private static readonly HashSet<string> CommonParts =
        ["app", "browser", "desktop", "google", "microsoft", "windows", "adobe", "studio", "visual", "the", "for", "pro", "text"];

    /// <summary><paramref name="said"/> and <paramref name="front"/> as in <see cref="Asks"/>.</summary>
    /// <param name="process">The program of that app, where it is known.</param>
    public static bool NeedsYes(string? said, string app, string? process, params string[] front) =>
        !Asks(said, app, front) && (HoldsMuch(app) || HoldsMuch(process) || (app + process).Trim().Length == 0 || SpeaksAgainst(said ?? string.Empty));

    /// <summary>A browser or a terminal, also one that is on no list but says so in its name ("Console", "Xfce Terminal").</summary>
    private static bool HoldsMuch(string? app) =>
        SafetyGate.IsBrowserApp(app) || SafetyGate.IsTerminalApp(app) || Words(app).Any(static word => word is "browser" or "terminal" or "console");

    /// <summary>"Don't close Notes", "wait before you close it", "let me close it".</summary>
    private static bool SpeaksAgainst(string said) => LastAboutClosing(said) is { } last && last.Split(Clauses).Select(Words)
        .Any(static words => Enumerable.Range(0, words.Count).Any(i => Closing.Contains(words[i]) && SubmitPolicy.IsHeldBack(words, i)));

    private static readonly char[] Clauses = [',', '.', ';', '!', '?', ':', '\n'];

    /// <param name="said">The user's own words, never page content, a line for each time they spoke. The last one about closing counts.</param>
    /// <param name="front">The names of the app in front as the step runs.</param>
    public static bool Asks(string? said, string app, params string[] front) =>
        LastAboutClosing(said ?? string.Empty) is { } last && AsksNow(last, app, front);

    /// <summary>The last line that speaks of closing something, with what was said after it: that may say what was meant.</summary>
    private static string? LastAboutClosing(string said)
    {
        string[] lines = said.Split('\n');
        int at = Array.FindLastIndex(lines, line => Words(line).Any(Closing.Contains) || line.Contains(" rid of ", StringComparison.OrdinalIgnoreCase));
        return at < 0 ? null : string.Join(". ", lines[at..]);
    }

    private static bool AsksNow(string command, string app, string[] front)
    {
        var words = Words(command);
        // "Not that one, close it": the "not" belongs to the words before the comma.
        bool asks = false, isApp = false, pointsAtIt = false;
        var things = new List<string>();
        foreach (string clause in command.Split(Clauses))
        {
            var said = Words(clause);
            for (int i = 0; i < said.Count; i++)
            {
                if (!Closing.Contains(said[i]) && !(said[i] == "rid" && i > 0 && said[i - 1] is "get" or "getting")) continue;
                if (SubmitPolicy.IsHeldBack(said, i, alsoWhenTheyDoIt: false)) return false;
                asks = true;
                // "Okay, close Notes" can be heard as "I could close Notes". The app's name settles it, "it" does not.
                if (SubmitPolicy.IsHeldBack(said, i)) continue;
                var what = said.Skip(i + 1).Take(3).ToList();
                if (what.Count == 0 || what.Any(PageWords.Contains)) continue;
                if (what.Any(Pointing.Contains)) pointsAtIt = true;
                else if (said[i] is not ("leave" or "remove")) // "Leave a comment" closes nothing.
                {
                    isApp = true;
                    things.AddRange(what);
                }
            }
        }
        if (!asks) return false;
        if (Names(app, words)) return true;
        bool isInFront = front.Any(name => name.Length > 0 && Joined(name) == Joined(app));
        return (pointsAtIt && isInFront) || (isApp && (!SafetyGate.IsBrowserApp(app) || (isInFront && SoundsLike(app, things))));
    }

    /// <summary>"Quit bread", heard for "quit Brave", which is in front. Those two are 0.63 alike, other words less than half.</summary>
    private static bool SoundsLike(string app, List<string> things)
    {
        var names = Words(app).Where(part => part.Length > 2 && !CommonParts.Contains(part)).ToList();
        return things.Any(heard => names.Any(name => Likeness(heard, name) >= 0.6));
    }

    /// <summary>Sound and spelling together: sound alone misses names that English rules misread.</summary>
    private static double Likeness(string heard, string name)
    {
        double sound = SoundMatch.Likeness(heard, name);
        double spelling = 1 - (double)WakeWordMatcher.DamerauLevenshtein(heard, name) / Math.Max(heard.Length, name.Length);
        return Math.Max(sound, (sound + spelling) / 2);
    }

    private static bool Names(string app, List<string> words)
    {
        if (Words(app).Any(part => part.Length > 2 && !CommonParts.Contains(part) && words.Contains(part))) return true;
        return HoldsWholeName(words, app);
    }

    /// <summary>Whether the user spoke of this app by its whole name or by what people call it, and not only by a part of it.</summary>
    internal static bool HoldsWholeName(string? said, string app) => HoldsWholeName(Words(said), app);

    private static bool HoldsWholeName(List<string> words, string app)
    {
        // What people call it: "VS Code", "WhatsApp" heard as two words.
        for (int i = 0; i < words.Count; i++)
        {
            for (int count = 1; count <= 2 && i + count <= words.Count; count++)
            {
                string said = string.Join(' ', words.Skip(i).Take(count));
                if (Joined(said) == Joined(app)) return true;
                if (VoiceCommandParsers.ResolveSiteOrAppTarget(said) is { Kind: SpeculativeTargetKind.App } known && Joined(known.Value) == Joined(app)) return true;
            }
        }
        return false;
    }

    private static List<string> Words(string? text) =>
        SubmitPolicy.Words((text ?? string.Empty).Replace("\u2019", "'").Replace("'", string.Empty).ToLowerInvariant(), keepDigits: true);

    private static string Joined(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
}
