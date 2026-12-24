using Benson.Core.Audio;
using Benson.Core.Models;

namespace Benson.Core.Security;

/// <summary>
/// Whether the user's own words ask to close an app. Text on a page can ask for that too, so only these words settle it.
/// Names are often misheard ("close what's up"), so any request to close something that is not a tab or a page will do:
/// closing is gentle, and the app asks about unsaved work itself. A browser can hold many pages, so it has to be named or
/// in front. The Mac app has the same rule.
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

    /// <param name="command">The user's current words, never page content.</param>
    /// <param name="front">The names of the app in front as the step runs.</param>
    public static bool Asks(string? command, string app, params string[] front)
    {
        var words = Words(command);
        // "Not that one, close it": the "not" belongs to the words before the comma.
        bool asks = false, isApp = false, pointsAtIt = false;
        foreach (string clause in (command ?? string.Empty).Split([',', '.', ';', '!', '?', ':', '\n']))
        {
            var said = Words(clause);
            for (int i = 0; i < said.Count; i++)
            {
                if (!Closing.Contains(said[i]) && !(said[i] == "rid" && i > 0 && said[i - 1] is "get" or "getting")) continue;
                if (SubmitPolicy.IsHeldBack(said, i)) return false;
                asks = true;
                var what = said.Skip(i + 1).Take(3).ToList();
                if (what.Count == 0 || what.Any(PageWords.Contains)) continue;
                if (what.Any(Pointing.Contains)) pointsAtIt = true;
                else if (said[i] is not ("leave" or "remove")) isApp = true; // "Leave a comment" closes nothing.
            }
        }
        if (!asks) return false;
        if (Names(app, words)) return true;
        bool isInFront = front.Any(name => name.Length > 0 && Joined(name) == Joined(app));
        return (pointsAtIt && isInFront) || (isApp && !SafetyGate.IsBrowserApp(app));
    }

    private static bool Names(string app, List<string> words)
    {
        if (Words(app).Any(part => part.Length > 2 && !CommonParts.Contains(part) && words.Contains(part))) return true;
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
