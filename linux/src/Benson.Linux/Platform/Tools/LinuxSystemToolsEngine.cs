using System.Text;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Browser;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Linux.Platform.Apps;
using Benson.Linux.Platform.AtSpi;
using Benson.Linux.Platform.Audio;
using Benson.Linux.Platform.DBus;
using Tmds.DBus.Protocol;

namespace Benson.Linux.Platform.Tools;

/// <summary>Clipboard access. The desktop app uses Avalonia's clipboard; headless modes use wl-copy, xclip or xsel when present.</summary>
internal interface IClipboardBridge
{
    string? GetText();
    void SetText(string? text);
    /// <summary>True when a password manager marked the clipboard as secret (x-kde-passwordManagerHint).</summary>
    bool IsConcealed();
    /// <summary>What the clipboard can be read as: MIME types, and the names X11 gives plain text.</summary>
    IReadOnlyList<string> Formats();
}

internal sealed class CommandLineClipboard : IClipboardBridge
{
    private readonly bool _wayland;

    public CommandLineClipboard(bool wayland)
    {
        _wayland = wayland;
    }

    public string? GetText()
    {
        var (exe, args) = _wayland && ProcessRunner.FindOnPath("wl-paste") is { } wp
            ? (wp, new[] { "--no-newline" })
            : ProcessRunner.FindOnPath("xclip") is { } xc
                ? (xc, new[] { "-selection", "clipboard", "-o" })
                : ProcessRunner.FindOnPath("xsel") is { } xs ? (xs, new[] { "--clipboard", "--output" }) : (null, Array.Empty<string>());
        if (exe is null) return null;
        var r = ProcessRunner.RunAsync(exe, args, TimeSpan.FromSeconds(2), maxOutputBytes: 64 * 1024).GetAwaiter().GetResult();
        return r.ExitCode == 0 ? r.Stdout : null;
    }

    public void SetText(string? text)
    {
        var (exe, args) = _wayland && ProcessRunner.FindOnPath("wl-copy") is { } wc
            ? (wc, Array.Empty<string>())
            : ProcessRunner.FindOnPath("xclip") is { } xc
                ? (xc, new[] { "-selection", "clipboard", "-i" })
                : ProcessRunner.FindOnPath("xsel") is { } xs ? (xs, new[] { "--clipboard", "--input" }) : (null, Array.Empty<string>());
        if (exe is null) return;
        // These tools stay in the background to hand the text out, and would keep the output open that is waited for here.
        _ = ProcessRunner.RunAsync("/bin/sh", ["-c", "exec \"$0\" \"$@\" >/dev/null 2>&1", exe, .. args], TimeSpan.FromSeconds(2), stdin: text ?? string.Empty)
            .GetAwaiter().GetResult();
    }

    public bool IsConcealed() => Formats().Contains("x-kde-passwordManagerHint");

    public IReadOnlyList<string> Formats()
    {
        string? exe = _wayland ? ProcessRunner.FindOnPath("wl-paste") : ProcessRunner.FindOnPath("xclip");
        if (exe is null) return [];
        var args = _wayland ? new[] { "--list-types" } : new[] { "-selection", "clipboard", "-t", "TARGETS", "-o" };
        var r = ProcessRunner.RunAsync(exe, args, TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        return r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}

/// <summary>
/// Apps, URLs, shell commands, clipboard, dark mode and the loopback browser bridge on Linux.
/// Apps come from freedesktop .desktop files (system, user, Flatpak and Snap) and start detached.
/// </summary>
internal sealed class LinuxSystemToolsEngine : ISystemToolsEngine, IDisposable
{
    private static readonly HashSet<string> ProtectedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "gnome-shell", "plasmashell", "kwin_x11", "kwin_wayland", "xfwm4", "xfce4-panel", "xfdesktop", "mutter", "marco", "muffin",
        "cinnamon", "mate-panel", "systemd", "xorg", "xwayland", "gnome-session-binary", "ksmserver", "dbus-daemon", "pipewire",
        "pulseaudio", "wireplumber", "gdm", "sddm", "lightdm", "benson", "polkitd"
    };

    private static readonly HashSet<string> AllowedEditorExtensions = new(StringComparer.OrdinalIgnoreCase) { ".md", ".txt" };

    private readonly LinuxSession _session;
    private readonly LinuxAccessibilityEngine _ax;
    private readonly IInputInjector _input;
    private readonly CdpBrowserClient _cdp = new();
    private readonly AppCatalog _catalog;
    private (long At, string Name)? _browserCache;
    private bool _disposed;

    public LinuxSystemToolsEngine(LinuxSession session, AppCatalog catalog, LinuxAccessibilityEngine ax, IInputInjector input, IClipboardBridge clipboard)
    {
        _session = session;
        _catalog = catalog;
        _ax = ax;
        _input = input;
        Clipboard = clipboard;
    }

    public IClipboardBridge Clipboard { get; set; }

    public Func<IReadOnlyList<RectD>>? ScreenRectsProvider { get; set; }

    /// <summary>Installed apps, refreshed at most once a minute.</summary>
    public IReadOnlyList<DesktopEntry> DesktopEntries => _catalog.Entries;

    public string DefaultBrowserName()
    {
        if (_browserCache is { } c && Environment.TickCount64 - c.At < 30_000) return c.Name;
        string name = "Firefox";
        try
        {
            string? xdgSettings = ProcessRunner.FindOnPath("xdg-settings");
            if (xdgSettings is not null)
            {
                var r = ProcessRunner.RunAsync(xdgSettings, ["get", "default-web-browser"], TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                string id = r.Stdout.Trim();
                if (id.Length > 0) name = BrowserNameForDesktopId(id, DesktopEntries);
            }
        }
        catch
        {
        }
        _browserCache = (Environment.TickCount64, name);
        return name;
    }

    public static string BrowserNameForDesktopId(string desktopId, IReadOnlyList<DesktopEntry> entries)
    {
        string low = desktopId.ToLowerInvariant();
        if (low.Contains("chrome", StringComparison.Ordinal) && !low.Contains("chromium", StringComparison.Ordinal)) return "Google Chrome";
        if (low.Contains("chromium", StringComparison.Ordinal)) return "Chromium";
        if (low.Contains("firefox", StringComparison.Ordinal)) return "Firefox";
        if (low.Contains("brave", StringComparison.Ordinal)) return "Brave Browser";
        if (low.Contains("edge", StringComparison.Ordinal)) return "Microsoft Edge";
        if (low.Contains("vivaldi", StringComparison.Ordinal)) return "Vivaldi";
        if (low.Contains("opera", StringComparison.Ordinal)) return "Opera";
        var entry = entries.FirstOrDefault(e => string.Equals(e.Id, desktopId, StringComparison.Ordinal));
        return entry?.Name ?? "Web browser";
    }

    /// <summary>Resolves a spoken or typed app name to an installed app.</summary>
    public DesktopEntry? ResolveApp(string nameOrPath)
    {
        var entries = DesktopEntries;
        string query = (nameOrPath ?? string.Empty).Trim();
        if (query.Length == 0) return null;
        switch (Apps.DesktopEntries.AliasCategory(query))
        {
            case "terminal":
                return Apps.DesktopEntries.FindTerminal(entries, _session.Desktop);
            case "files":
                return entries.FirstOrDefault(e => e.Id is "org.gnome.Nautilus.desktop" or "org.kde.dolphin.desktop" or "thunar.desktop" or "nemo.desktop" or "caja.desktop" or "pcmanfm.desktop")
                       ?? entries.FirstOrDefault(e => !e.NoDisplay && e.Categories.Contains("FileManager"));
            case "settings":
                return entries.FirstOrDefault(e => e.Id is "org.gnome.Settings.desktop" or "gnome-control-center.desktop" or "systemsettings.desktop" or "xfce-settings-manager.desktop" or "cinnamon-settings.desktop")
                       ?? entries.FirstOrDefault(e => !e.NoDisplay && e.Categories.Contains("Settings") && e.Categories.Contains("DesktopSettings"));
            case "browser":
                return Apps.DesktopEntries.FindBest(entries, DefaultBrowserName());
            case "editor":
                return entries.FirstOrDefault(e => e.Id is "org.gnome.TextEditor.desktop" or "org.gnome.gedit.desktop" or "org.kde.kate.desktop" or "org.xfce.mousepad.desktop" or "pluma.desktop" or "xed.desktop")
                       ?? entries.FirstOrDefault(e => !e.NoDisplay && e.Categories.Contains("TextEditor"));
            case "calculator":
                return entries.FirstOrDefault(e => e.Id is "org.gnome.Calculator.desktop" or "org.kde.kcalc.desktop" or "galculator.desktop" or "mate-calc.desktop")
                       ?? Apps.DesktopEntries.FindBest(entries, "calculator");
        }
        return Apps.DesktopEntries.FindBest(entries, query);
    }

    public IReadOnlyList<string> InstalledAppNames() => [.. DesktopEntries.Where(static e => !e.NoDisplay).Select(static e => e.Name.Trim())];

    /// <summary>"Terminal" and "files" stay what they are: each desktop has its own app for them.</summary>
    public string? InstalledApp(string name) =>
        ResolveApp(name) is not { Terminal: false } entry ? null : Apps.DesktopEntries.AliasCategory(name.Trim()) is null ? entry.Name.Trim() : name.Trim();

    public Task<ToolExecResult> OpenAppAsync(string nameOrPath, IReadOnlySet<string>? excludedAppNames = null, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            string raw = (nameOrPath ?? string.Empty).Trim();
            if (raw.Length == 0 || raw.Contains('\0') || raw.Length > 200) return new ToolExecResult(false, "Missing app name");
            var excluded = excludedAppNames ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var entry = ResolveApp(raw);
            // It may have been installed a moment ago.
            if (!IsCalled(entry, raw) && _catalog.Renew()) entry = ResolveApp(raw);
            if (!IsCalled(entry, raw))
            {
                // The title of an open window is as good as the name of its app.
                var titled = _ax.WindowsOf(null, raw).FirstOrDefault(w => !OpenWindows.IsPrivate(w.Title, w.App, excluded));
                if (titled is not null) return BringForward(titled.Title, titled.App);
            }
            if (entry is null) return new ToolExecResult(false, $"No installed app matches \"{raw}\"") { IsMissing = true };

            string exe = entry.ExecutableName;
            if (PrivacyAppPolicy.IsSystemSecurityOrSelf(exe) ||
                PrivacyAppPolicy.IsPrivacyBlocked(entry.Name, exe, excluded) ||
                PrivacyAppPolicy.IsPrivacyBlocked(raw, raw, excluded))
                return new ToolExecResult(false, "Blocked by Privacy Shield");
            if (entry.Terminal) return new ToolExecResult(false, $"{entry.Name} runs in a terminal; open a terminal instead");

            // Already running: bring its window forward instead of starting a second copy.
            var open = _ax.WindowsOf(entry, string.Empty);
            if (open.Count > 0) return BringForward(entry.Name, open[0].App, OpenWindows.TitlesToTell(open.Skip(1), excluded));

            return Launch(entry);
        }, ct);
    }

    public AppPresence PresenceOf(string name)
    {
        if (ResolveApp(name) is not { } entry) return AppPresence.NotOpen;
        var front = _ax.GetFrontmostApp();
        return MatchesEntry(entry, front.ProcessName, front.AppName) ? AppPresence.InFront : _ax.WindowsOf(entry, string.Empty).Count > 0 ? AppPresence.Open : AppPresence.NotOpen;
    }

    public Task<ToolExecResult> StartInBackgroundAsync(string name, IReadOnlySet<string> excludedAppNames, CancellationToken ct = default) => Task.Run(() =>
    {
        // On Wayland nothing tells which apps are open, and a second window would be one too many.
        if (_session.IsWayland) return new ToolExecResult(false, "Wayland does not tell which apps are open");
        if (ResolveApp(name) is not { Terminal: false } entry || !IsCalled(entry, name)) return new ToolExecResult(false, $"No installed app matches \"{name}\"");
        if (PrivacyAppPolicy.IsSystemSecurityOrSelf(entry.ExecutableName) || PrivacyAppPolicy.IsPrivacyBlocked(entry.Name, entry.ExecutableName, excludedAppNames))
            return new ToolExecResult(false, "Blocked by Privacy Shield");
        if (PresenceOf(name) != AppPresence.NotOpen) return new ToolExecResult(true, $"{entry.Name} is open");
        return Launch(entry, comesForward: false);
    }, ct);

    private static ToolExecResult Launch(DesktopEntry entry, bool comesForward = true)
    {
        // The time in this name is when the user asked for the app. With 0 the desktop leaves the window in front where it is.
        var environment = comesForward ? null : new Dictionary<string, string> { ["DESKTOP_STARTUP_ID"] = $"benson-{Environment.TickCount64}_TIME0" };
        string? gio = ProcessRunner.Find("/usr/bin/gio", "/bin/gio");
        bool ok = ProcessRunner.LaunchDetached(gio is not null && File.Exists(entry.Path) ? [gio, "launch", entry.Path] : Apps.DesktopEntries.ParseExec(entry.Exec), environment);
        return ok ? new ToolExecResult(true, $"Opened {entry.Name}") : new ToolExecResult(false, $"Could not start {entry.Name}");
    }

    private static bool IsCalled(DesktopEntry? entry, string name) => entry is not null && Apps.DesktopEntries.Normalize(entry.Name) == Apps.DesktopEntries.Normalize(name);

    private ToolExecResult BringForward(string name, RunningAppInfo app, IReadOnlyList<string>? otherTitles = null)
    {
        bool isInFront = _ax.GetFrontmostApp().MainWindowHandle == app.MainWindowHandle;
        if (!isInFront) _ax.ActivateWindow(app.MainWindowHandle);
        return OpenWindows.CameForward(name, isInFront, otherTitles);
    }

    private static bool MatchesEntry(DesktopEntry entry, string processName, string appName)
    {
        string proc = Apps.DesktopEntries.Normalize(PrivacyAppPolicy.NormalizeProcessName(processName));
        string exe = Apps.DesktopEntries.Normalize(entry.ExecutableName);
        if (proc.Length > 0 && exe.Length > 0 && (proc == exe || proc.StartsWith(exe, StringComparison.Ordinal))) return true;
        return Apps.DesktopEntries.Normalize(appName) == Apps.DesktopEntries.Normalize(entry.Name);
    }

    public Task<ToolExecResult> CloseAppAsync(string name, IReadOnlySet<string>? excludedAppNames = null, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            string raw = (name ?? string.Empty).Trim();
            if (raw.Length == 0) return new ToolExecResult(false, "Missing app name");
            var excluded = excludedAppNames ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var entry = ResolveApp(raw);
            string want = Apps.DesktopEntries.Normalize(raw);
            string label = entry?.Name ?? raw;
            int requested = 0;
            int? closedIn = null;
            foreach (var (title, app, _) in _ax.VisibleWindows())
            {
                string proc = PrivacyAppPolicy.NormalizeProcessName(app.ProcessName);
                if (ProtectedProcesses.Contains(proc) || PrivacyAppPolicy.IsSystemSecurityOrSelf(app.ProcessName, app.Pid)) continue;
                bool match = entry is not null
                    ? MatchesEntry(entry, app.ProcessName, app.AppName)
                    : Apps.DesktopEntries.Normalize(app.AppName) == want || Apps.DesktopEntries.Normalize(proc) == want;
                if (!match) continue;
                if (PrivacyAppPolicy.IsPrivacyBlocked(app.AppName, app.ProcessName, excluded)) return new ToolExecResult(false, "Blocked by Privacy Shield");
                if (_ax is { } && app.MainWindowHandle != IntPtr.Zero)
                {
                    // Told to close once more while it asks something, an app may close with all that was not saved.
                    if (closedIn is null && _ax.IsAsking(app.Pid)) return ToolExecResult.AskedFirst(label, label, app.Pid);
                    _closer?.Invoke(app.MainWindowHandle);
                    closedIn ??= app.Pid;
                    requested++;
                }
            }
            return requested > 0
                ? new ToolExecResult(true, $"Requested close for {label}") { ClosedIn = closedIn }
                : new ToolExecResult(false, $"{label} has no open windows");
        }, ct);
    }

    private Action<IntPtr>? _closer;

    /// <summary>How to close a window (the X11 backend sends _NET_CLOSE_WINDOW).</summary>
    public void SetWindowCloser(Action<IntPtr> closer) => _closer = closer;

    public async Task<(bool Ok, string Detail, bool ReusedTab)> OpenUrlAsync(string url, bool activateBrowser = true, bool allowTabReuse = true, int? cdpPort = null, CancellationToken ct = default)
    {
        if (PrivacyRedactor.ContainsSecret(url)) return (false, "Blocked URL containing a detected secret", false);
        if (!TryNormalizeHttpUrl(url, out string normalized)) return (false, "Only http:// and https:// URLs without embedded credentials are allowed", false);

        if (allowTabReuse && cdpPort is { } port && BrowserUrlHelpers.IsRootNavigation(normalized))
        {
            var tabs = await _cdp.ListTabsAsync(port, ct).ConfigureAwait(false);
            var match = tabs.FirstOrDefault(t => BrowserUrlHelpers.TabUrlMatchesHost(t.Url, normalized));
            if (match is not null && await CdpFocusTabAsync(port, match.Id, ct).ConfigureAwait(false))
                return (true, $"Switched to existing tab: {PrivacyRedactor.RedactText(match.Title)}", true);
        }

        string? xdgOpen = ProcessRunner.FindOnPath("xdg-open");
        bool ok = xdgOpen is not null && ProcessRunner.LaunchDetached([xdgOpen, normalized]);
        if (!ok)
        {
            var browser = ResolveApp("browser");
            if (browser is not null)
            {
                var argv = Apps.DesktopEntries.ParseExec(browser.Exec);
                argv.Add(normalized);
                ok = ProcessRunner.LaunchDetached(argv);
            }
        }
        return ok ? (true, $"Opened {BrowserUrlHelpers.SanitizedTabUrl(normalized)}", false) : (false, "No browser could be started (xdg-open missing)", false);
    }

    public async Task<ToolExecResult> CloseBrowserTabAsync(string urlOrHost, bool allowScriptReuse = true, int? cdpPort = null, CancellationToken ct = default)
    {
        string target = (urlOrHost ?? string.Empty).Trim();
        if (target.Length == 0) return new ToolExecResult(false, "Missing URL or host");
        if (cdpPort is { } port)
        {
            var tabs = await _cdp.ListTabsAsync(port, ct).ConfigureAwait(false);
            var match = tabs.FirstOrDefault(t => BrowserUrlHelpers.TabUrlMatchesHost(t.Url, target) || t.Title.Contains(target, StringComparison.OrdinalIgnoreCase));
            if (match is not null && await _cdp.CloseTabAsync(port, match.Id, ct).ConfigureAwait(false))
            {
                var browser = _ax.GetFrontmostApp();
                return new ToolExecResult(true, $"Closed tab: {PrivacyRedactor.RedactText(match.Title)}") { ClosedIn = SafetyGate.IsBrowserApp(browser.AppName) ? browser.Pid : null };
            }
        }
        if (allowScriptReuse)
        {
            var front = _ax.GetFrontmostApp();
            string title = _ax.FocusedWindowHint(front.Pid);
            if (SafetyGate.IsBrowserApp(front.AppName) && title.Contains(target.Replace("https://", string.Empty).Replace("http://", string.Empty).Split('/')[0], StringComparison.OrdinalIgnoreCase))
            {
                string tab = PrivacyRedactor.RedactText(title);
                // Told to close once more while it asks, a browser may close the page with all that was written there.
                if (_ax.IsAsking(front.Pid)) return ToolExecResult.AskedFirst($"\"{tab}\"", front.AppName, front.Pid);
                _input.PressHotkey(["ctrl", "w"]);
                return new ToolExecResult(true, $"Closed tab: {tab}") { ClosedIn = front.Pid };
            }
        }
        return new ToolExecResult(false, $"No matching open browser tab found for '{target}'");
    }

    public string? GetClipboardIfSafe(bool redactSecrets = true)
    {
        string? text = ClipboardText();
        if (string.IsNullOrEmpty(text)) return null;
        string cleaned = (redactSecrets ? PrivacyRedactor.RedactText(text) : text).Trim();
        if (cleaned.Length == 0) return null;
        return cleaned.Length <= 2000 ? cleaned : cleaned[..2000];
    }

    public string? ClipboardText()
    {
        try { return Clipboard.IsConcealed() ? null : Clipboard.GetText(); }
        catch { return null; }
    }

    public Func<long?>? ClipboardChanges { get; set; }

    public string? ClipboardMark() => ClipboardChanges?.Invoke()?.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public void SetClipboard(string? text)
    {
        try { Clipboard.SetText(text); } catch { }
    }

    public bool IsClipboardConcealed()
    {
        try { return Clipboard.IsConcealed(); }
        catch { return false; }
    }

    /// <summary>File-manager selection is not exposed on Linux; Benson asks for paths instead.</summary>
    public IReadOnlyList<string> GetExplorerSelectedPaths(bool redactSecrets = true) => Array.Empty<string>();

    /// <summary>The environment a shell command gets: enough for desktop tools to work, never Benson's keys.</summary>
    public static Dictionary<string, string> SanitizedShellEnvironment(Func<string, string?> env)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PATH"] = "/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin:/snap/bin",
            ["TERM"] = "dumb",
            ["LANG"] = env("LANG") is { Length: > 0 } lang ? lang : "C.UTF-8"
        };
        foreach (var key in new[] { "HOME", "USER", "LOGNAME", "SHELL", "LC_ALL", "LANGUAGE", "DISPLAY", "WAYLAND_DISPLAY", "XDG_RUNTIME_DIR",
                     "XDG_SESSION_TYPE", "XDG_CURRENT_DESKTOP", "XDG_DATA_DIRS", "XDG_CONFIG_DIRS", "DBUS_SESSION_BUS_ADDRESS", "TMPDIR", "XAUTHORITY" })
        {
            if (env(key) is { Length: > 0 } v) result[key] = v;
        }
        return result;
    }

    public async Task<ToolExecResult> RunShellAsync(string command, int timeoutSeconds = 15, bool sanitizedEnvironment = true, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(command) || command.Contains('\0')) return new ToolExecResult(false, "Empty or invalid shell command");
        int timeout = Math.Clamp(timeoutSeconds, 1, 120);
        string? shell = ProcessRunner.Find("/bin/bash", "/usr/bin/bash", "/bin/sh");
        if (shell is null) return new ToolExecResult(false, "No shell found");
        var env = sanitizedEnvironment ? SanitizedShellEnvironment(Environment.GetEnvironmentVariable) : null;
        return await CommandRun.RunAsync(ProcessRunner.ForCommand(shell, command, env), TimeSpan.FromSeconds(timeout), ct).ConfigureAwait(false);
    }

    public Task<ToolExecResult> RunScriptAsync(string script, int timeoutSeconds = 8, CancellationToken ct = default) =>
        RunShellAsync(script, timeoutSeconds, sanitizedEnvironment: true, ct);

    public async Task<ToolExecResult> SetDarkModeAsync(bool? enable, CancellationToken ct = default)
    {
        string? gsettings = ProcessRunner.FindOnPath("gsettings");
        if (_session.IsKde && ProcessRunner.FindOnPath("plasma-apply-colorscheme") is { } apply)
        {
            bool dark = enable ?? true;
            var r = await ProcessRunner.RunAsync(apply, [dark ? "BreezeDark" : "BreezeLight"], TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            return new ToolExecResult(r.ExitCode == 0, r.ExitCode == 0 ? (dark ? "Dark mode enabled" : "Light mode enabled") : "Could not change the color scheme");
        }
        if (gsettings is null) return new ToolExecResult(false, "This desktop does not support switching dark mode from Benson");

        bool targetDark;
        if (enable is { } e)
        {
            targetDark = e;
        }
        else
        {
            var cur = await ProcessRunner.RunAsync(gsettings, ["get", "org.gnome.desktop.interface", "color-scheme"], TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            targetDark = !cur.Stdout.Contains("dark", StringComparison.OrdinalIgnoreCase);
        }
        var set = await ProcessRunner.RunAsync(gsettings, ["set", "org.gnome.desktop.interface", "color-scheme", targetDark ? "prefer-dark" : "default"], TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        // Older GTK apps follow the theme name rather than color-scheme.
        var theme = await ProcessRunner.RunAsync(gsettings, ["get", "org.gnome.desktop.interface", "gtk-theme"], TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        string themeName = theme.Stdout.Trim().Trim('\'');
        if (themeName.StartsWith("Adwaita", StringComparison.Ordinal) || themeName.StartsWith("Yaru", StringComparison.Ordinal))
        {
            string baseName = themeName.Replace("-dark", string.Empty, StringComparison.Ordinal);
            await ProcessRunner.RunAsync(gsettings, ["set", "org.gnome.desktop.interface", "gtk-theme", targetDark ? baseName + "-dark" : baseName], TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        }
        return set.ExitCode == 0
            ? new ToolExecResult(true, targetDark ? "Dark mode enabled" : "Light mode enabled")
            : new ToolExecResult(false, "Could not change the color scheme");
    }

    public Task<IReadOnlyList<CdpTabInfo>> ListCdpTabsAsync(int port, CancellationToken ct = default) => _cdp.ListTabsAsync(port, ct);
    public Task<string?> CdpSummaryAsync(int port, CancellationToken ct = default) => _cdp.SummaryAsync(port, ct);

    public Task<string?> CaptureCdpInteractiveDomAsync(int port, int maxElements = 40, CancellationToken ct = default) =>
        _cdp.CaptureInteractiveDomAsync(port, _ax.FocusedWindowHint(_ax.GetFrontmostApp().Pid), maxElements, ct);

    public Task<ToolExecResult> BrowserEvalJsAsync(string script, int? cdpPort = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(script) || script.Contains('\0') || cdpPort is null)
            return _cdp.EvalJsAsync(script, cdpPort, preferredTitle: null, ct);
        return _cdp.EvalJsAsync(script, cdpPort, _ax.FocusedWindowHint(_ax.GetFrontmostApp().Pid), ct);
    }

    public Task<byte[]?> CdpCaptureScreenshotAsync(int port, string? tabId = null, CancellationToken ct = default) =>
        _cdp.CaptureScreenshotAsync(port, tabId, _ax.FocusedWindowHint(_ax.GetFrontmostApp().Pid), ct);

    public Task<bool> CdpDispatchClickAsync(int port, string tabId, double x, double y, bool doubleClick = false, bool rightClick = false, CancellationToken ct = default) =>
        _cdp.DispatchClickAsync(port, tabId, x, y, doubleClick, rightClick, ct);

    public Task<bool> CdpInsertTextAsync(int port, string tabId, string text, CancellationToken ct = default) => _cdp.InsertTextAsync(port, tabId, text, ct);

    public Task<bool> CdpDispatchKeyAsync(int port, string tabId, string key, CancellationToken ct = default) => _cdp.DispatchKeyAsync(port, tabId, key, ct);

    public async Task<bool> CdpFocusTabAsync(int port, string tabId, CancellationToken ct = default)
    {
        if (!await _cdp.ActivateTabAsync(port, tabId, ct).ConfigureAwait(false)) return false;
        string browser = DefaultBrowserName();
        string alias = browser switch
        {
            "Google Chrome" => "chrome",
            "Chromium" => "chromium",
            "Brave Browser" => "brave",
            "Microsoft Edge" => "msedge",
            "Vivaldi" => "vivaldi",
            "Opera" => "opera",
            _ => "chrome"
        };
        _ax.ActivateWindow(IntPtr.Zero, alias);
        return true;
    }

    public void OpenFileInDefaultEditor(string path)
    {
        string trimmed = (path ?? string.Empty).Trim().Trim('"');
        if (trimmed.Length == 0 || trimmed.Any(char.IsControl) || trimmed.Contains("..", StringComparison.Ordinal)) return;
        if (!Path.IsPathFullyQualified(trimmed)) return;
        try
        {
            string full = Path.GetFullPath(trimmed);
            if (!AllowedEditorExtensions.Contains(Path.GetExtension(full)) || !File.Exists(full)) return;
            if (ProcessRunner.FindOnPath("xdg-open") is { } xdg) ProcessRunner.LaunchDetached([xdg, full]);
        }
        catch
        {
        }
    }

    public Task<ToolExecResult> OpenSettingsAsync(SettingsPage page, CancellationToken ct = default)
    {
        // The page, and the program that shows it. Desktops without either open their settings as a whole.
        string? program = _session.IsKde ? ProcessRunner.FindOnPath("systemsettings") ?? ProcessRunner.FindOnPath("systemsettings5")
            : _session.IsGnome ? ProcessRunner.FindOnPath("gnome-control-center") : null;
        if (program is null) return OpenAppAsync("settings", null, ct);
        string name = _session.IsKde ? KdeSettings(page) : GnomeSettings(page);
        return Task.FromResult(ProcessRunner.LaunchDetached(name.Length > 0 ? [program, name] : [program])
            ? new ToolExecResult(true, "Opened Settings")
            : new ToolExecResult(false, "Could not open the settings"));
    }

    private static string GnomeSettings(SettingsPage page) => page switch
    {
        SettingsPage.Wifi => "wifi",
        SettingsPage.Bluetooth => "bluetooth",
        SettingsPage.Network => "network",
        SettingsPage.Sound => "sound",
        SettingsPage.Display => "display",
        SettingsPage.Notifications or SettingsPage.Focus => "notifications",
        SettingsPage.Appearance or SettingsPage.Wallpaper => "background",
        SettingsPage.Battery => "power",
        SettingsPage.Keyboard => "keyboard",
        SettingsPage.Mouse or SettingsPage.Touchpad => "mouse",
        SettingsPage.Privacy or SettingsPage.Security or SettingsPage.ScreenRecording or SettingsPage.Microphone or SettingsPage.Camera => "privacy",
        SettingsPage.Accessibility => "universal-access",
        SettingsPage.Users => "user-accounts",
        _ => string.Empty
    };

    private static string KdeSettings(SettingsPage page) => page switch
    {
        SettingsPage.Wifi or SettingsPage.Network => "kcm_networkmanagement",
        SettingsPage.Bluetooth => "kcm_bluetooth",
        SettingsPage.Sound => "kcm_pulseaudio",
        SettingsPage.Display => "kcm_kscreen",
        SettingsPage.Notifications or SettingsPage.Focus => "kcm_notifications",
        SettingsPage.Appearance => "kcm_lookandfeel",
        SettingsPage.Battery => "kcm_powerdevilprofilesconfig",
        SettingsPage.Keyboard => "kcm_keyboard",
        SettingsPage.Touchpad => "kcm_touchpad",
        SettingsPage.Mouse => "kcm_mouse",
        SettingsPage.SoftwareUpdate => "kcm_updates",
        SettingsPage.Accessibility => "kcm_access",
        SettingsPage.Users => "kcm_users",
        _ => string.Empty
    };

    public async Task<bool> ShowInFolderAsync(string path, CancellationToken ct = default)
    {
        const string FileManager = "org.freedesktop.FileManager1";
        string address = new Uri(path).AbsoluteUri;
        using var bus = await DBusConnection.ConnectSessionAsync().ConfigureAwait(false);
        if (bus is not null)
        {
            try
            {
                await bus.CallVoidAsync(FileManager, "/org/freedesktop/FileManager1", FileManager, "ShowItems", "ass",
                    (ref MessageWriter w) => { w.WriteArray(new[] { address }); w.WriteString(string.Empty); }, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                // The desktop leaves a window behind the app in front when it was not opened from there.
                if (Path.GetFileName(Path.GetDirectoryName(path)) is { Length: > 0 } title)
                {
                    int pid = await bus.GetConnectionPidAsync(FileManager).ConfigureAwait(false);
                    for (int i = 0; i < 15 && pid > 0 && !_ax.BringForward(pid, title); i++) await Task.Delay(100, ct).ConfigureAwait(false);
                }
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // No file manager that can point at a file. Its folder alone will do.
            }
        }
        return Path.GetDirectoryName(path) is { Length: > 0 } folder && ProcessRunner.FindOnPath("xdg-open") is { } xdg && ProcessRunner.LaunchDetached([xdg, folder]);
    }

    public void OpenUrlExternal(string url)
    {
        if (!TryNormalizeHttpUrl(url, out string normalized)) return;
        if (ProcessRunner.FindOnPath("xdg-open") is { } xdg) ProcessRunner.LaunchDetached([xdg, normalized]);
    }

    public PermissionStatus CheckPermissions()
    {
        bool mic = PulseSimple.IsLibraryPresent() && (PulseAudioDevices.PactlBinary is null || new PulseAudioDevices().GetInputDevices().Count > 0);
        return new PermissionStatus(Microphone: mic, SpeechRecognition: true, Accessibility: _ax.HasPermission, ScreenRecording: true);
    }

    public Func<string?, int, bool, IReadOnlyCollection<string>, CancellationToken, Task<string?>>? WindowTextReader { get; set; }

    public Task<string?> ReadFocusedWindowTextAsync(string? scope, int maxChars, bool privacyShieldEnabled, IReadOnlyCollection<string> excludedApps, CancellationToken ct = default) =>
        WindowTextReader?.Invoke(scope, maxChars, privacyShieldEnabled, excludedApps, ct) ?? Task.FromResult<string?>(null);

    /// <summary>http(s) only, no embedded credentials, no control characters.</summary>
    public static bool TryNormalizeHttpUrl(string raw, out string normalized)
    {
        normalized = string.Empty;
        string s = (raw ?? string.Empty).Trim();
        if (s.Length == 0 || s.Length > 4096 || s.Any(char.IsControl)) return false;
        if (!s.Contains("://", StringComparison.Ordinal)) s = "https://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
        if (string.IsNullOrEmpty(uri.Host)) return false;
        normalized = uri.AbsoluteUri;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cdp.Dispose();
    }
}
