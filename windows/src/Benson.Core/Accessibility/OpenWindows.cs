using System.Globalization;
using Benson.Core.Abstractions;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Accessibility;

/// <summary>A window that the user could switch to.</summary>
/// <param name="AppId">The app that the taskbar shows the window under (on Windows its AppUserModelID); empty when nothing says so.</param>
public sealed record OpenWindow(string Title, RunningAppInfo App, string AppId = "");

/// <summary>An app that is to be opened.</summary>
/// <param name="Names">All the names it goes by.</param>
/// <param name="Program">The program that starts it, with or without its path; empty when only its id is known.</param>
/// <param name="Id">Its id, when that is known.</param>
public sealed record AppToOpen(IReadOnlyCollection<string> Names, string Program, string Id = "")
{
    public bool IsNamed(string name) => Names.Any(n => n.Trim().Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether one of its names is how <paramref name="name"/> begins ("Zoom" for "Zoom Workplace").</summary>
    internal bool IsShortFor(string name) => Names.Any(n => n.Trim() is { Length: > 0 } s && name.StartsWith(s + " ", StringComparison.OrdinalIgnoreCase));
}

/// <summary>Which of the open windows is meant when an app is to be opened, so that it comes forward instead of being started again.</summary>
public static class OpenWindows
{
    private const int MostTitles = 8, MostListed = 24;

    /// <summary>
    /// The windows of an app. The id of a window says best whose it is: the parts of an office suite all run in one
    /// program, and so do a browser and the web pages that were installed as apps.
    /// </summary>
    /// <param name="nameOf">What the Start menu calls the app with an id; empty when it has none with it.</param>
    public static List<OpenWindow> Of(AppToOpen app, IEnumerable<OpenWindow> windows, Func<string, string> nameOf)
    {
        string program = PrivacyAppPolicy.NormalizeProcessName(app.Program);
        return [.. windows.Where(w =>
        {
            if (w.AppId.Length > 0)
            {
                if (w.AppId.Equals(app.Id, StringComparison.OrdinalIgnoreCase)) return true;
                string name = nameOf(w.AppId);
                if (app.IsNamed(name)) return true;
                if (name.Length > 0 && !app.IsShortFor(name)) return false;
            }
            return program.Length > 0 && PrivacyAppPolicy.NormalizeProcessName(w.App.ProcessName) == program || app.IsNamed(w.App.AppName);
        })];
    }

    /// <summary>
    /// Whether <paramref name="name"/> names a window by its title: all of it, or what comes before the app's name in it
    /// ("plan.odt" for "plan.odt - LibreOffice Writer"). Many apps put a mark before it while the file is not saved.
    /// </summary>
    public static bool IsTitle(string title, string name)
    {
        title = title.Trim();
        name = name.Trim();
        if (name.Length == 0) return false;
        if (!title.StartsWith(name, StringComparison.OrdinalIgnoreCase)) title = title[title.TakeWhile(static c => !char.IsLetterOrDigit(c)).Count()..];
        if (!title.StartsWith(name, StringComparison.OrdinalIgnoreCase)) return false;
        string rest = title[name.Length..].TrimStart();
        return rest.Length == 0 || char.IsWhiteSpace(title[name.Length]) && char.GetUnicodeCategory(rest[0]) == UnicodeCategory.DashPunctuation;
    }

    /// <summary>The window that <paramref name="name"/> means: by its title or its app, whole, then in part, then by the words alone. Null when there is none.</summary>
    public static OpenWindow? Named(string name, IReadOnlyList<OpenWindow> windows) => AllNamed(name, windows).FirstOrDefault();

    /// <summary>All that <paramref name="name"/> names equally well.</summary>
    private static List<OpenWindow> AllNamed(string name, IReadOnlyList<OpenWindow> windows)
    {
        name = name.Trim();
        if (name.Length == 0) return [];
        bool Has(string text) => text.Contains(name, StringComparison.OrdinalIgnoreCase);
        // A title can hold a sign that moves (that of a terminal shows a program at work), and a model may put the app behind the title.
        var wanted = Words(name);
        Func<OpenWindow, bool>[] ways =
        [
            w => w.Title.Trim().Equals(name, StringComparison.OrdinalIgnoreCase) || w.App.AppName.Equals(name, StringComparison.OrdinalIgnoreCase),
            w => Has(w.Title),
            w => Has(w.App.AppName),
            w => Has($"{w.App.AppName} {w.Title}"),
            w => wanted.Length > 0 && wanted.All(Words($"{w.App.AppName} {w.Title}").Contains)
        ];
        return ways.Select(way => windows.Where(way).ToList()).FirstOrDefault(static fit => fit.Count > 0) ?? [];

        static string[] Words(string text) =>
            string.Concat(text.ToLowerInvariant().Select(static c => char.IsLetterOrDigit(c) ? c : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>
    /// The window that <paramref name="name"/> means, and the others of that app which it can mean just as well. One that shows
    /// behind the app in front was used last, so there is no doubt. Nor is there about the windows of an app that was named itself.
    /// </summary>
    /// <param name="windows">Front to back.</param>
    /// <param name="isMinimized">Whether the window with that handle does not show at all.</param>
    public static (OpenWindow Window, List<OpenWindow> Others)? Meant(string name, IReadOnlyList<OpenWindow> windows, IntPtr front, Func<IntPtr, bool> isMinimized)
    {
        if (AllNamed(name, windows) is not [var window, .. var rest]) return null;
        bool Has(string text) => text.Contains(name.Trim(), StringComparison.OrdinalIgnoreCase);
        bool isApp = window.App.AppName.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase) || Has(window.App.AppName) && !Has(window.Title);
        bool showsBehind = window.App.MainWindowHandle != front && !isMinimized(window.App.MainWindowHandle);
        return (window, isApp || showsBehind ? [] : [.. rest.Where(w => w.App.AppName.Equals(window.App.AppName, StringComparison.OrdinalIgnoreCase))]);
    }

    /// <summary>What is said when a name fits other windows as well. Which pages are open in those is nobody's business.</summary>
    public static string FitAsWell(IReadOnlyCollection<OpenWindow> others, IReadOnlySet<string> excluded)
    {
        var told = others.Where(w => !IsPrivate(w.Title, w.App, excluded)).Take(MostTitles)
            .Select(static w => w.Title.Trim() is { Length: > 0 } title && !SensitiveSiteGuard.IsBrowser(w.App) ? $"\"{(title.Length > 80 ? title[..80] : title)}\"" : $"a window of {w.App.AppName}").ToList();
        return told.Count == 0 ? "Another one has the same name" : $"The name fits these as well: {string.Join(", ", told)}";
    }

    public static bool IsPrivate(string title, RunningAppInfo app, IReadOnlySet<string> excluded) =>
        PrivacyAppPolicy.IsSystemSecurityOrSelf(app.ProcessName, app.Pid) ||
        PrivacyAppPolicy.IsPrivacyBlocked(app.AppName, app.ProcessName, excluded) ||
        PrivacyAppPolicy.IsPrivacyBlocked(title, app.ProcessName, excluded);

    /// <summary>
    /// The titles of an app's other windows that may be told. Which pages are open behind the others is nobody's
    /// business: only their address would tell whether one is private.
    /// </summary>
    public static List<string> TitlesToTell(IEnumerable<OpenWindow> others, IReadOnlySet<string> excluded) =>
        [.. others.Where(w => w.Title.Length > 0 && !SensitiveSiteGuard.IsBrowser(w.App) && !IsPrivate(w.Title, w.App, excluded)).Select(static w => w.Title).Take(MostTitles)];

    /// <summary>
    /// The windows for the model, a line each. Of a browser only the one in front says which page it shows, as with
    /// <see cref="TitlesToTell"/>.
    /// </summary>
    /// <param name="placementOf">Where a window is; null when the system does not say.</param>
    public static string Listed(IReadOnlyList<OpenWindow> windows, IntPtr front, Func<IntPtr, WindowPlacement?> placementOf)
    {
        if (windows.Count == 0) return "No visible application windows found.";
        var lines = windows.Take(MostListed).Select((w, i) =>
        {
            string title = w.App.MainWindowHandle != front && SensitiveSiteGuard.IsBrowser(w.App) ? "(a page)"
                : w.Title.Trim() is { Length: > 0 } named ? $"\"{(named.Length > 80 ? named[..80] : named)}\"" : "\"(untitled)\"";
            string size = placementOf(w.App.MainWindowHandle) is not { } at ? string.Empty
                : at.IsMinimized ? " (minimized)" : $" ({(int)at.Frame.Width}x{(int)at.Frame.Height})";
            return $"{i + 1}. {w.App.AppName}: {title}{size}{(w.App.MainWindowHandle == front ? " *in front" : "")}";
        });
        return $"OPEN WINDOWS ({windows.Count}), `focus_window` brings one forward:\n{string.Join('\n', lines)}";
    }

    /// <summary>What is said once a window has come forward.</summary>
    public static ToolExecResult CameForward(string name, bool wasInFront, IReadOnlyList<string>? otherTitles = null)
    {
        string others = otherTitles is { Count: > 0 }
            ? $". It has more windows, `open_app` with the title brings one forward: {string.Join(", ", otherTitles.Select(static t => $"'{t}'"))}"
            : string.Empty;
        return new ToolExecResult(true, (wasInFront ? $"{name} is open and in front" : $"Switched to {name}") + others) { WasOpen = true, WasInFront = wasInFront };
    }
}
