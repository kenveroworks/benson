using System.Globalization;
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
    private const int MostTitles = 8;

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

    /// <summary>What is said once a window has come forward.</summary>
    public static ToolExecResult CameForward(string name, bool wasInFront, IReadOnlyList<string>? otherTitles = null)
    {
        string others = otherTitles is { Count: > 0 }
            ? $". It has more windows, `open_app` with the title brings one forward: {string.Join(", ", otherTitles.Select(static t => $"'{t}'"))}"
            : string.Empty;
        return new ToolExecResult(true, (wasInFront ? $"{name} is open and in front" : $"Switched to {name}") + others) { WasOpen = true, WasInFront = wasInFront };
    }
}
