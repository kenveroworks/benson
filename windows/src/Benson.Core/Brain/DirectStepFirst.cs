using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>
/// A script that would need the user's yes is turned down when one of Benson's own steps does the same. Nobody should
/// have to judge a script to have a window moved.
///
/// What the script does decides, never what the user said. A script for anything else is turned down once in a task, so
/// that the model looks for a step first, and only then does the user get to see a question about it.
/// </summary>
internal static class DirectStepFirst
{
    internal const string Ways = "Windows and full screen: `arrange_window` (a half, a corner, maximize or full_screen; all others leave full screen). Keys: `key` or `hotkey`. "
        + "Buttons, fields and menus: `press`, `click`, `type_text`, `ax_menu`. Apps and pages: `open_app`, `open_url`";

    /// <summary>Programs that do nothing but press keys, move the mouse or arrange windows.</summary>
    private static readonly HashSet<string> ScreenPrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        "xdotool", "ydotool", "dotool", "kdotool", "wtype", "wmctrl", "xte"
    };

    private static readonly HashSet<string> ClipboardPrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        "set-clipboard", "get-clipboard", "clip", "clip.exe", "xclip", "xsel", "wl-copy", "wl-paste"
    };

    /// <summary>What a PowerShell script calls for the same.</summary>
    private static readonly string[] ScreenCalls =
    [
        "sendkeys", "sendinput", "keybd_event", "mouse_event", "setcursorpos", "appactivate", "setforegroundwindow",
        "showwindow", "movewindow", "setwindowpos", "minimizeall", "toggledesktop", "system.windows.automation"
    ];

    /// <summary>The programs that a command calls, without the folders they are in.</summary>
    private static IEnumerable<string> ProgramsIn(string script) =>
        script.Split([";", "&", "|", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0].Split('/')[^1]);

    /// <summary>The script only works the screen: windows, keys or clicks.</summary>
    internal static bool WorksTheScreen(string script)
    {
        var programs = ProgramsIn(script).Where(program => program != "sleep").ToList();
        if (programs.Count > 0 && programs.All(ScreenPrograms.Contains)) return true;
        // What runs something else reaches past the screen, and stays a question of its own.
        bool Has(string call) => script.Contains(call, StringComparison.OrdinalIgnoreCase);
        return ScreenCalls.Any(Has) && !Has("invoke-") && !Has("start-process");
    }

    /// <summary>A command that copies or reads what was copied. Benson has steps for that, and they need no question.</summary>
    internal static bool UsesClipboard(ActionStep step) => step.Op == "shell" && ProgramsIn(step.Command ?? string.Empty).Any(ClipboardPrograms.Contains);

    /// <summary>Why this step cannot run at all, so that nobody is asked about it.</summary>
    internal static string? CannotRun(ActionStep step, bool commandsAreOn, bool browserScriptsAreOn)
    {
        switch (step.Op)
        {
            case "cdp_eval":
                if (!browserScriptsAreOn)
                    return "not run: browser scripts are switched off in Settings. Read the page with `read_text` and work it with `press`, `click`, `type_text` and `scroll`";
                return string.IsNullOrWhiteSpace(step.Script) ? "not run: `script` is missing" : null;
            case "shell" or "applescript":
                if (!commandsAreOn) return $"not run: commands and scripts are switched off in Settings. {Ways}";
                return string.IsNullOrWhiteSpace(Script(step)) ? $"not run: `{(step.Op == "shell" ? "command" : "script")}` is missing" : null;
            default:
                return null;
        }
    }

    private const string SayWhatItDoes =
        "say in `label` what it does for the user, in their language and without technical words: they read that before they allow it";

    /// <summary>What the model hears instead of the user being asked, or null when the user may be asked.</summary>
    internal static string? Refusal(ActionStep step, bool refusedBefore)
    {
        if (step.Op is not ("shell" or "applescript" or "cdp_eval")) return null;
        if (UsesClipboard(step))
            return "not run, and the user was not asked: `copy_text` copies a passage by its first and last words, `clipboard_set` puts text on the clipboard, `clipboard_get` reads it";
        if (step.Op != "cdp_eval" && WorksTheScreen(Script(step) ?? string.Empty)) return $"not run, and the user was not asked: Benson's own steps do this. {Ways}";
        if (refusedBefore) return null;
        if (step.Op == "applescript")
            return $"not run yet, and the user was not asked: use Benson's own steps if they can do it. {Ways}. Send the script again only if none of them can, and {SayWhatItDoes}";
        // The user is asked in words about what it does for them, so it has to say that.
        return ConfirmCopy.PurposeOf(step.Label) is null ? $"not run yet, and the user was not asked: {SayWhatItDoes}. Then send it again" : null;
    }

    private static string? Script(ActionStep step) => step.Op == "shell" ? step.Command : step.Script;
}
