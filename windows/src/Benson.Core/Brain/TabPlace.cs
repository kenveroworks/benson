using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>
/// "Switch to the second terminal tab", "tab 3", "go to the last tab": a tab called by its place in the row. The same as
/// <c>TabPlace.swift</c> on the Mac.
/// </summary>
/// <param name="Number">Counted from 1. Null for the last one.</param>
/// <param name="App">What else was said: "terminal", "brave". Empty when the app in front is meant.</param>
internal sealed record TabPlace(int? Number, string App)
{
    private static readonly string[] Ordinals = ["first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth"];
    private static readonly string[] Cardinals = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"];
    private static readonly HashSet<string> Small = ["the", "my", "in", "of", "on", "from"];
    /// <summary>Terminals where Alt and a number goes to a tab.</summary>
    private static readonly HashSet<string> ByAlt = new(StringComparer.OrdinalIgnoreCase)
        { "gnome-terminal", "gnome-terminal-server", "gnome terminal", "xfce4-terminal", "mate-terminal" };

    // ---------------- the words ----------------

    /// <summary>The place in "first", "3rd" and "last", which is 0. Null for any other word.</summary>
    private static int? PlaceIn(string word)
    {
        if (word == "last") return 0;
        if (Array.IndexOf(Ordinals, word) is >= 0 and var index) return index + 1;
        return word.Length > 2 && word[^2..] is "st" or "nd" or "rd" or "th" ? Digits(word[..^2]) : null;
    }

    private static int? Digits(string word) => word.Length is 1 or 2 && int.TryParse(word, out int number) && number > 0 ? number : null;

    private static int? Counted(string word) => Array.IndexOf(Cardinals, word) is >= 0 and var index ? index + 1 : Digits(word);

    /// <summary>
    /// Null when <paramref name="command"/> asks for anything else. Every word that is left over names the app: "the Last Week
    /// Tonight tab" is a tab of that name, as no app is called "week tonight".
    /// </summary>
    internal static TabPlace? Asked(string command)
    {
        if (DesktopCommand.BareWords(command) is not { } words) return null;
        bool goesBack = false;
        for (int count = Math.Min(5, words.Count - 1); count >= 1; count--)
        {
            string way = string.Join(' ', words.Take(count));
            if (!DesktopCommand.Ways.Contains(way) && way != "open") continue;
            goesBack = way.Contains("back", StringComparison.Ordinal) || way.StartsWith("return", StringComparison.Ordinal);
            words.RemoveRange(0, count);
            break;
        }
        int tab = words.IndexOf("tab");
        if (tab < 0) return null;
        words.RemoveAt(tab);
        int? place = null;
        // "Tab 3", "tab number three"
        if (tab < words.Count)
        {
            int at = words[tab] == "number" && tab + 1 < words.Count ? tab + 1 : tab;
            if (Counted(words[at]) is { } number)
            {
                place = number;
                words.RemoveRange(tab, at - tab + 1);
            }
        }
        if (place is null && words.FindIndex(static w => PlaceIn(w) is not null) is >= 0 and var named)
        {
            place = PlaceIn(words[named]);
            words.RemoveAt(named);
        }
        // "Second to last" is another place, and "back to the last tab" is the one from before.
        if (place is not { } found || words.Exists(static w => w == "tab" || PlaceIn(w) is not null) || (goesBack && found == 0)) return null;
        return new(found == 0 ? null : found, string.Join(' ', words.Where(static w => !Small.Contains(w))));
    }

    /// <summary>The first of <paramref name="apps"/> that is meant, front to back. Null when none goes by the words that were said.</summary>
    internal RunningAppInfo? AppAmong(IEnumerable<RunningAppInfo> apps)
    {
        if (App.Length == 0) return apps.FirstOrDefault();
        string[] said = App.Split(' ');
        return apps.FirstOrDefault(app =>
        {
            var words = DesktopCommand.Split(app.AppName);
            return words.Take(said.Length).SequenceEqual(said) || words.TakeLast(said.Length).SequenceEqual(said) ||
                (App == "terminal" && SafetyGate.IsTerminalApp(app.AppName, app.ProcessName)) || (App == "browser" && JarvisOrchestrator.IsBrowser(app));
        });
    }

    // ---------------- the keys ----------------

    /// <summary>The keys that go to this tab in <paramref name="app"/>. Null when it has none: 9 is the last tab in a browser, and
    /// only the ones before it are counted.</summary>
    internal string[]? KeysIn(RunningAppInfo app, bool isLinux)
    {
        bool isBrowser = JarvisOrchestrator.IsBrowser(app);
        bool hasLast = isBrowser || !isLinux;
        if (Number is > 9 || (Number is 9 && hasLast) || (Number is null && !hasLast)) return null;
        string key = $"{Number ?? 9}";
        if (isLinux) return isBrowser || ByAlt.Contains(app.ProcessName) || ByAlt.Contains(app.AppName) ? ["alt", key] : null;
        if (isBrowser) return ["ctrl", key];
        return PrivacyAppPolicy.NormalizeProcessName(app.ProcessName).Equals("windowsterminal", StringComparison.OrdinalIgnoreCase) ? ["ctrl", "alt", key] : null;
    }
}
