using System.Text.RegularExpressions;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>One command in an app's menus: what the model is told about it, and how it is found again by name.</summary>
/// <param name="Path">"File", "Export", "PDF…"</param>
/// <param name="Shortcut">As <c>hotkey</c> takes it: "ctrl+shift+s".</param>
/// <param name="IsOn">It switches something, and that is on now. False says nothing: some apps tell it only while the menu is open.</param>
public sealed partial record MenuCommand(IReadOnlyList<string> Path, bool IsEnabled = true, string? Shortcut = null, bool IsOn = false)
{
    /// <summary>Stands behind a command that is switched on.</summary>
    public const string OnMark = " (on)";

    /// <summary>About 2,000 tokens, once per app in a task: enough for all that LibreOffice has.</summary>
    public const int TextLimit = 8_000;
    private const int LongestName = 60;

    public string FullPath => string.Join(" > ", Path);
    private string Name => Path.Count > 0 ? Path[^1] : string.Empty;

    // ---------------- the text for the model ----------------

    /// <summary>
    /// The commands, one line for each menu. When not all fit, those right in a menu come before those in a submenu, and
    /// those with a shortcut before the others. Left out: what is greyed out, files and windows (they are things and not
    /// commands), and what is deeper than one submenu.
    /// </summary>
    public static string? Text(IReadOnlyList<MenuCommand> commands, IReadOnlyCollection<string>? windowTitles = null, int limit = TextLimit)
    {
        var parents = commands.Where(c => c.Path.Count > 1).Select(c => string.Join('\n', c.Path.SkipLast(1))).ToHashSet(StringComparer.Ordinal);
        var known = new HashSet<string>(StringComparer.Ordinal);
        var told = Enumerable.Range(0, commands.Count).Where(i =>
        {
            var c = commands[i];
            return c is { IsEnabled: true, Path.Count: 2 or 3 } && c.Name.Length is > 0 and <= LongestName && !parents.Contains(string.Join('\n', c.Path)) &&
                   !IsThing(c.Name, windowTitles) && known.Add(c.FullPath);
        }).ToList();

        string Words(MenuCommand c) => AsTold(c, string.Join(" > ", c.Path.Skip(1)));
        var kept = new HashSet<int>();
        var menus = new HashSet<string>(StringComparer.Ordinal);
        int length = 0;
        foreach (int i in told.OrderBy(i => commands[i].Path.Count).ThenBy(i => commands[i].Shortcut is null ? 1 : 0).ThenBy(i => i))
        {
            var c = commands[i];
            int more = Words(c).Length + 2 + (menus.Contains(c.Path[0]) ? 0 : c.Path[0].Length + 2);
            if (length + more > limit) continue;
            length += more;
            kept.Add(i);
            menus.Add(c.Path[0]);
        }
        if (kept.Count == 0) return null;
        var lines = kept.Order().GroupBy(i => commands[i].Path[0]).Select(menu => $"{menu.Key}: {string.Join("; ", menu.Select(i => Words(commands[i])))}");
        return string.Join("\n", lines);
    }

    private static string AsTold(MenuCommand c, string name) => name + (c.IsOn ? OnMark : string.Empty) + (c.Shortcut is null ? string.Empty : " " + c.Shortcut);

    /// <summary>A file or a window that a menu offers to open, told by how it is written: "report.odt", "~/notes", the title of a window.</summary>
    private static bool IsThing(string name, IReadOnlyCollection<string>? windowTitles)
    {
        if (windowTitles?.Any(t => t.Length > 0 && name.Contains(t, StringComparison.Ordinal)) == true) return true;
        return FileEnding().IsMatch(name) || name.Contains("://", StringComparison.Ordinal) || name.StartsWith("~/", StringComparison.Ordinal) || name.StartsWith('/');
    }

    /// <summary>"report.odt" and "holiday.png-1.0", but not "1.5" and not ".csv".</summary>
    [GeneratedRegex(@"[\p{L}\p{N}]\.(?=[0-9]*[A-Za-z])[A-Za-z0-9]{1,5}(?![A-Za-z0-9])")]
    private static partial Regex FileEnding();

    // ---------------- finding one by name ----------------

    /// <summary>
    /// The command called <paramref name="asked"/>: its name, or its menu and name ("File > Export > PDF"). Only that very
    /// name, because the safety check has judged the name that was asked for. Without one, why not in words for the model.
    /// </summary>
    /// <param name="app">The app that the commands are from. The model gives its name now and then in place of a command.</param>
    public static (int Index, string? Problem) Find(string asked, IReadOnlyList<MenuCommand> commands, string app = "")
    {
        var want = PathOf(asked);
        if (want.Count == 0) return (-1, "missing `target`");
        var all = Answering(want);
        // "File/Save As". Not tried first, because names have it as well: "Show/Hide".
        if (all.Count == 0 && Split(asked, ['>', '\u2192', '\u25B8', '\u203A', '/']) is { Count: > 0 } finer && finer.Count > want.Count) all = Answering(want = finer);
        // The right item under the wrong menu, or behind the app's name, when only one has that name.
        if (all.Count == 0 && want.Count > 1 && Answering([want[^1]]) is { Count: > 0 } same && same.Select(i => commands[i].FullPath).Distinct(StringComparer.Ordinal).Count() == 1) all = same;
        var usable = all.Where(i => commands[i].IsEnabled).ToList();
        var found = usable.Count > 0 ? usable : all;
        // The same name in the same menu, such as "Save As…" with one more key held: no answer could tell them apart.
        if (found.Count > 0 && found.TrueForAll(i => commands[i].FullPath == commands[found[0]].FullPath))
            return usable.Count > 0 ? (found[0], null) : (-1, $"'{commands[found[0]].FullPath}' is greyed out, so it was not chosen. Some apps only find out when the menu opens: if it should work now, press '{commands[found[0]].Path[0]}' and then the command in it");

        string List(IEnumerable<int> some) => string.Join(", ", some.Select(i => $"'{commands[i].FullPath}'").Distinct(StringComparer.Ordinal).Take(6));
        if (found.Count > 1) return (-1, $"{found.Count} menu commands are called '{want[^1]}': {List(found)}. None was chosen. Give the menu too");

        if (want.Count == 1 && app.Length > 0 && NameMatching.Fit(want[0], app) == NameFit.Same)
        {
            var example = commands.FirstOrDefault(c => c.IsEnabled && c.Path.Count > 1 && NameMatching.Fit(app, c.Path[0]) != NameFit.Same);
            return (-1, $"'{(app.Length > LongestName ? app[..LongestName] : app)}' is the app and no menu command, so none was chosen. Put the command in `target`, with its menu" + (example is null ? string.Empty : $", as in '{example.FullPath}'"));
        }

        // A submenu, or names that share its words.
        var near = Where(c => c.Path.SkipLast(1).Any(m => NameMatching.Fit(want[^1], m) == NameFit.Same));
        if (near.Count == 0) near = Where(c => NameMatching.Fit(want[^1], c.Name) != NameFit.None);
        return (-1, $"no menu command is called '{(asked.Length > LongestName ? asked[..LongestName] : asked)}', so none was chosen" + (near.Count == 0 ? string.Empty : $". There is: {List(near)}"));

        List<int> Where(Func<MenuCommand, bool> fits) => [.. Enumerable.Range(0, commands.Count).Where(i => fits(commands[i]))];

        List<int> Answering(List<string> path) => Where(c =>
        {
            // As it stands in the list that the model gets, with the shortcut or "(on)" behind the name, is right as well.
            if (NameMatching.Fit(path[^1], c.Name) != NameFit.Same && !string.Equals(path[^1], AsTold(c, c.Name), StringComparison.OrdinalIgnoreCase)) return false;
            // The menus it names have to be on the way to it, in that order.
            int at = 0;
            foreach (string menu in path.SkipLast(1))
            {
                while (at < c.Path.Count - 1 && NameMatching.Fit(menu, c.Path[at]) != NameFit.Same) at++;
                if (at++ >= c.Path.Count - 1) return false;
            }
            return true;
        });
    }

    /// <summary>A menu and what is in it: "File > Print".</summary>
    public static bool IsWay(string? text) => PathOf(text ?? string.Empty).Count > 1;

    /// <summary>"File > Attach > File…", menu by menu.</summary>
    public static List<string> PathOf(string asked) => Split(asked, ['>', '\u2192', '\u25B8', '\u203A']);

    private static List<string> Split(string text, char[] by) => [.. text.Split(by, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
