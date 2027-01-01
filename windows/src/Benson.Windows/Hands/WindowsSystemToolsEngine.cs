using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Speech.Recognition;
using System.Text;
using System.Text.Json;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Browser;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Windows.Native;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Forms = System.Windows.Forms;

namespace Benson.Windows.Hands;

/// <summary>
/// Windows OS automation, browser tab management, clipboard safety, File Explorer inspection,
/// sanitized PowerShell execution, theme toggle, permission checks, and hardened loopback CDP bridge.
/// </summary>
public sealed class WindowsSystemToolsEngine : ISystemToolsEngine, IDisposable
{
    private const long BrowserCacheTtlMs = 30_000;
    private const long AppPathCacheTtlMs = 60_000;
    private const int ComesForwardMs = 700;

    private static readonly HashSet<string> ProtectedCloseProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "benson", "benson.windows", "jarvis", "csrss", "lsass", "smss", "services", "wininit", "svchost", "dwm",
        "applicationframehost", "msmpeng", "taskmgr", "sihost", "ctfmon", "conhost", "lsaiso", "audiodg", "spoolsv",
        "runtimebroker", "searchhost", "startmenuexperiencehost", "shellexperiencehost", "fontdrvhost", "system", "registry"
    };

    private static readonly HashSet<string> AllowedEditorExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".txt", ".log", ".json"
    };

    private static readonly HashSet<string> KnownAddressBarAutomationIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "urlbar-input", "addressEditBox", "view_1012", "view_1022"
    };

    private static readonly HashSet<string> BrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "brave", "msedge", "firefox", "opera", "vivaldi", "arc"
    };

    private static readonly Dictionary<string, string> BuiltInAppAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["wt"] = "wt.exe",
        ["windows terminal"] = "wt.exe",
        ["terminal"] = "wt.exe",
        ["notepad"] = "notepad.exe",
        ["calc"] = "calc.exe",
        ["calculator"] = "calc.exe",
        ["mspaint"] = "mspaint.exe",
        ["paint"] = "mspaint.exe",
        ["explorer"] = "explorer.exe",
        ["file explorer"] = "explorer.exe",
        ["windows explorer"] = "explorer.exe",
        ["cmd"] = "cmd.exe",
        ["command prompt"] = "cmd.exe",
        ["powershell"] = "powershell.exe",
        ["pwsh"] = "pwsh.exe",
        ["task manager"] = "taskmgr.exe",
        ["snipping tool"] = "snippingtool.exe"
    };

    private readonly IAccessibilityEngine _ax;
    private readonly IInputInjector _input;
    private readonly CdpBrowserClient _cdp = new();
    private readonly object _cacheLock = new();
    private (string Name, long ExpiresAt)? _defaultBrowserCache;
    private readonly Dictionary<string, (string Target, long ExpiresAt)> _appPathCache = new(StringComparer.OrdinalIgnoreCase);
    private (List<(string Name, string Id)> Apps, long ExpiresAt)? _installedAppsCache;
    private bool _disposed;

    public WindowsSystemToolsEngine(IAccessibilityEngine ax, IInputInjector input)
    {
        _ax = ax ?? throw new ArgumentNullException(nameof(ax));
        _input = input ?? throw new ArgumentNullException(nameof(input));
    }

    public string DefaultBrowserName()
    {
        long now = Environment.TickCount64;
        lock (_cacheLock)
        {
            if (_defaultBrowserCache is { } cached && now < cached.ExpiresAt)
            {
                return cached.Name;
            }
        }

        string resolved = "Microsoft Edge";
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\http\UserChoice");
            string? progId = key?.GetValue("ProgId") as string;
            if (!string.IsNullOrWhiteSpace(progId))
            {
                resolved = progId switch
                {
                    var p when p.StartsWith("ChromeHTML", StringComparison.OrdinalIgnoreCase) => "Google Chrome",
                    var p when p.StartsWith("BraveHTML", StringComparison.OrdinalIgnoreCase) => "Brave Browser",
                    var p when p.StartsWith("MSEdgeHTM", StringComparison.OrdinalIgnoreCase) => "Microsoft Edge",
                    var p when p.StartsWith("FirefoxURL", StringComparison.OrdinalIgnoreCase) => "Mozilla Firefox",
                    var p when p.StartsWith("Opera", StringComparison.OrdinalIgnoreCase) => "Opera",
                    var p when p.StartsWith("Vivaldi", StringComparison.OrdinalIgnoreCase) => "Vivaldi",
                    var p when p.StartsWith("Arc", StringComparison.OrdinalIgnoreCase) => "Arc",
                    _ => resolved
                };
            }
        }
        catch
        {
        }

        lock (_cacheLock)
        {
            _defaultBrowserCache = (resolved, now + BrowserCacheTtlMs);
        }
        return resolved;
    }

    public Task<ToolExecResult> OpenAppAsync(
        string nameOrPath,
        IReadOnlySet<string>? excludedAppNames = null,
        CancellationToken ct = default) =>
        Task.Run(() => OpenApp(nameOrPath, excludedAppNames ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase), ct), ct);

    public AppPresence PresenceOf(string name)
    {
        var open = OpenWindows.Of(new AppToOpen(NamesOf(name, BrowserUrlHelpers.CanonicalAppName(name)), string.Empty), WindowsAccessibilityEngine.WindowsToSwitchTo(), WindowApp.NameOf);
        return open.Count == 0 ? AppPresence.NotOpen : open.Any(static w => Win32.IsInFront(w.App.MainWindowHandle)) ? AppPresence.InFront : AppPresence.Open;
    }

    public Task<ToolExecResult> StartInBackgroundAsync(string name, IReadOnlySet<string> excludedAppNames, CancellationToken ct = default) =>
        Task.Run(() => PresenceOf(name) == AppPresence.NotOpen ? OpenApp(name, excludedAppNames, ct, comesForward: false) : new ToolExecResult(true, $"{name} is open"), ct);

    /// <param name="comesForward">Without the right to the place in front, Windows opens the window of a new program behind the others.</param>
    private ToolExecResult OpenApp(string nameOrPath, IReadOnlySet<string> excluded, CancellationToken ct, bool comesForward = true)
    {
        string raw = (nameOrPath ?? string.Empty).Trim().Trim('"').Trim();
        if (raw.Length == 0 || raw.Contains('\0') || raw.Any(char.IsControl))
        {
            return new ToolExecResult(false, "Invalid application name");
        }

        string canonical = BrowserUrlHelpers.CanonicalAppName(raw);
        var windows = WindowsAccessibilityEngine.WindowsToSwitchTo();
        // The title of an open window is as good as the name of an app. It is only compared, so it may look like a path.
        var titled = windows.FirstOrDefault(w =>
            OpenWindows.IsTitle(w.Title, raw) && !IsOfUnknownApp(w) && !OpenWindows.IsPrivate(w.Title, w.App, excluded));
        if (titled is not null && !IsNameOfApp(raw, canonical)) return BringForward(titled.Title, titled);

        if (raw.StartsWith('-') || raw.Contains("..", StringComparison.Ordinal))
        {
            return new ToolExecResult(false, "Rejected unsafe application path");
        }

        // Dedicated hardcoded exception for Windows Settings before rejecting URI schemes / colons.
        if (raw.Equals("settings", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("windows settings", StringComparison.OrdinalIgnoreCase))
        {
            if (PrivacyAppPolicy.IsPrivacyBlocked(canonical, raw, excluded))
            {
                return new ToolExecResult(false, $"Blocked by Privacy Shield: {canonical}");
            }
            if (SwitchToOpen(new AppToOpen([raw, canonical], string.Empty), canonical, windows, excluded) is { } settings) return settings;
            ct.ThrowIfCancellationRequested();
            if (comesForward) Win32.EarnTheForeground();
            try
            {
                using var proc = Process.Start(new ProcessStartInfo("ms-settings:") { UseShellExecute = true });
                return new ToolExecResult(true, "Opened Settings");
            }
            catch (Exception ex)
            {
                return new ToolExecResult(false, $"Could not open 'Settings': {ex.Message}");
            }
        }

        bool isRooted = Path.IsPathRooted(raw);
        if (isRooted || raw.Contains(':') || raw.Contains('\\') || raw.Contains('/'))
        {
            if (!isRooted || !IsAllowedTrustedExePath(raw, out _))
            {
                return new ToolExecResult(false, "Rejected unsafe application path");
            }
        }

        string rawStem;
        try
        {
            rawStem = Path.GetFileNameWithoutExtension(raw);
        }
        catch
        {
            return new ToolExecResult(false, "Invalid application name");
        }

        if (PrivacyAppPolicy.IsSystemSecurityOrSelf(raw) ||
            PrivacyAppPolicy.IsSystemSecurityOrSelf(rawStem) ||
            PrivacyAppPolicy.IsSystemSecurityOrSelf(canonical) ||
            PrivacyAppPolicy.IsPrivacyBlocked(canonical, raw, excluded) ||
            PrivacyAppPolicy.IsPrivacyBlocked(rawStem, rawStem, excluded))
        {
            return new ToolExecResult(false, $"Blocked by Privacy Shield: {canonical}");
        }

        ct.ThrowIfCancellationRequested();
        if (comesForward) Win32.EarnTheForeground(); // A program that is started now may then open its window in front.
        string? resolved = ResolveApplicationTarget(raw, canonical);
        if (resolved is null)
        {
            if (!isRooted && (StartedFromStartMenu(raw, canonical, windows, excluded) is { } started || TryLaunchStoreApp(raw, canonical, windows, excluded, out started)))
            {
                return started;
            }
            return new ToolExecResult(false, $"Application not found: {canonical}") { IsMissing = true };
        }

        string launchTarget;
        bool allowedExe = isRooted
            ? IsAllowedTrustedExePath(resolved, out launchTarget)
            : IsAllowedLaunchExePath(resolved, out launchTarget);
        if (!allowedExe)
        {
            return new ToolExecResult(false, $"Rejected untrusted application target: {canonical}");
        }

        string fileDesc = string.Empty;
        try
        {
            string fileNameOnly = Path.GetFileNameWithoutExtension(launchTarget);
            try
            {
                fileDesc = FileVersionInfo.GetVersionInfo(launchTarget).FileDescription?.Trim() ?? string.Empty;
            }
            catch
            {
            }
            if (string.IsNullOrWhiteSpace(fileNameOnly) ||
                PrivacyAppPolicy.IsSystemSecurityOrSelf(fileNameOnly) ||
                PrivacyAppPolicy.IsPrivacyBlocked(fileNameOnly, fileNameOnly, excluded) ||
                (!string.IsNullOrEmpty(fileDesc) &&
                 (PrivacyAppPolicy.IsSystemSecurityOrSelf(fileDesc) ||
                  PrivacyAppPolicy.IsPrivacyBlocked(fileDesc, fileNameOnly, excluded))))
            {
                return new ToolExecResult(false, $"Blocked by Privacy Shield: {canonical}");
            }
        }
        catch
        {
            // Fail closed if policy validation on the resolved target fails.
            return new ToolExecResult(false, $"Blocked: could not verify application target '{canonical}'");
        }

        // Already open: its window comes forward, instead of a second one.
        if (SwitchToOpen(new AppToOpen(NamesOf(raw, canonical, fileDesc), launchTarget), canonical, windows, excluded) is { } switched) return switched;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = launchTarget,
                UseShellExecute = false
            };
            using var proc = Process.Start(psi);
            return proc is not null
                ? new ToolExecResult(true, $"Opened {canonical}")
                : new ToolExecResult(false, $"Could not open '{canonical}'");
        }
        catch (Exception ex)
        {
            return new ToolExecResult(false, $"Could not open '{canonical}': {ex.Message}");
        }
    }

    /// <summary>Whether the user names an app, and not the window of one.</summary>
    private bool IsNameOfApp(string raw, string canonical)
    {
        if (Path.IsPathRooted(raw) || BuiltInAppAliases.ContainsKey(raw) || !canonical.Equals(raw, StringComparison.OrdinalIgnoreCase)) return true;
        var app = new AppToOpen(NamesOf(raw, canonical), string.Empty);
        // Read again before the answer is no: an app that was installed a moment ago often has a web page of its name open.
        return InstalledApps().Any(a => app.IsNamed(a.Name)) || InstalledApps(fresh: true).Any(a => app.IsNamed(a.Name));
    }

    /// <summary>The names of an app, with and without the maker's name that the Start menu leaves out ("Word", "Terminal").</summary>
    private static List<string> NamesOf(params ReadOnlySpan<string> names)
    {
        var all = new List<string>();
        foreach (string name in names)
        {
            if (name.Length == 0) continue;
            all.Add(name);
            foreach (string maker in (ReadOnlySpan<string>)["Microsoft ", "Windows "])
            {
                if (name.StartsWith(maker, StringComparison.OrdinalIgnoreCase)) all.Add(name[maker.Length..]);
            }
        }
        return all;
    }

    /// <summary>The frame of a store app that sleeps does not tell which app is in it, so nothing tells whether it is private.</summary>
    private static bool IsOfUnknownApp(OpenWindow window) =>
        PrivacyAppPolicy.NormalizeProcessName(window.App.ProcessName) is "" or "applicationframehost";

    private ToolExecResult? SwitchToOpen(AppToOpen app, string name, List<OpenWindow> windows, IReadOnlySet<string> excluded)
    {
        var open = OpenWindows.Of(app, windows, WindowApp.NameOf);
        return open.Count == 0 ? null : BringForward(name, open[0], OpenWindows.TitlesToTell(open.Skip(1).Where(w => !IsOfUnknownApp(w)), excluded));
    }

    private ToolExecResult BringForward(string name, OpenWindow open, IReadOnlyList<string>? otherTitles = null)
    {
        IntPtr window = open.App.MainWindowHandle;
        bool wasInFront = Win32.IsInFront(window);
        if (!wasInFront)
        {
            // A window that waits for its dialog cannot take the keyboard, the dialog can.
            IntPtr dialog = Win32.IsIconic(window) ? IntPtr.Zero : Win32.GetLastActivePopup(window);
            _ax.ActivateWindow(dialog != IntPtr.Zero && Win32.IsWindowVisible(dialog) ? dialog : window);
            if (!SpinWait.SpinUntil(() => Win32.IsInFront(window), ComesForwardMs))
            {
                return new ToolExecResult(false, $"{name} is open, but Windows did not bring its window forward");
            }
        }
        return OpenWindows.CameForward(name, wasInFront, otherTitles);
    }

    public async Task<ToolExecResult> CloseAppAsync(
        string name,
        IReadOnlySet<string>? excludedAppNames = null,
        CancellationToken ct = default)
    {
        string raw = (name ?? string.Empty).Trim();
        if (raw.Length == 0 || raw.Contains('\0'))
        {
            return new ToolExecResult(false, "Invalid application name");
        }

        string canonical = BrowserUrlHelpers.CanonicalAppName(raw);
        string normRaw = PrivacyAppPolicy.NormalizeProcessName(raw);
        string normCan = PrivacyAppPolicy.NormalizeProcessName(canonical);
        var excluded = excludedAppNames ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (ProtectedCloseProcesses.Contains(normRaw) || ProtectedCloseProcesses.Contains(normCan) ||
            normRaw is "file explorer" or "windows explorer" ||
            PrivacyAppPolicy.IsSystemSecurityOrSelf(normRaw) ||
            PrivacyAppPolicy.IsPrivacyBlocked(canonical, normRaw, excluded))
        {
            return new ToolExecResult(false, $"Refused to close protected application: {canonical}");
        }

        var aliases = ExpandProcessAliases(normRaw, normCan);
        var matches = new List<Process>();
        var processes = Process.GetProcesses();
        try
        {
            for (int i = 0; i < processes.Length; i++)
            {
                var p = processes[i];
                bool keep = false;
                try
                {
                    string pn = PrivacyAppPolicy.NormalizeProcessName(p.ProcessName);
                    if (aliases.Contains(pn) && !ProtectedCloseProcesses.Contains(pn) &&
                        !PrivacyAppPolicy.IsSystemSecurityOrSelf(pn, p.Id) &&
                        !PrivacyAppPolicy.IsPrivacyBlocked(pn, pn, excluded))
                    {
                        string? fileDesc = null;
                        try { fileDesc = p.MainModule?.FileVersionInfo.FileDescription?.Trim(); }
                        catch { }

                        bool descBlocked = !string.IsNullOrEmpty(fileDesc) &&
                                           (PrivacyAppPolicy.IsSystemSecurityOrSelf(fileDesc) ||
                                            PrivacyAppPolicy.IsPrivacyBlocked(fileDesc, pn, excluded));
                        if (!descBlocked)
                        {
                            keep = true;
                        }
                    }
                }
                catch { }

                if (keep)
                {
                    matches.Add(p);
                    processes[i] = null!;
                }
            }
        }
        finally
        {
            foreach (var p in processes) p?.Dispose();
        }

        if (matches.Count == 0)
        {
            return new ToolExecResult(false, $"{canonical} is not running");
        }

        int requested = 0;
        int exited = 0;
        int? closedIn = null;
        try
        {
            // It takes no close while it asks something. Then the user has to know what that is.
            if (matches.Find(p => _ax.IsAsking(p.Id)) is { } asks) return ToolExecResult.AskedFirst(canonical, canonical, asks.Id);

            foreach (var p in matches)
            {
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow())
                    {
                        requested++;
                        closedIn ??= p.Id;
                    }
                }
                catch { }
            }

            // Most apps are gone long before that. One that asks something, or saves first, stays.
            for (long until = Environment.TickCount64 + 550; requested > 0 && Environment.TickCount64 < until && !matches.TrueForAll(SafeHasExited);)
            {
                await Task.Delay(25, ct).ConfigureAwait(false);
            }

            foreach (var p in matches)
            {
                if (SafeHasExited(p)) exited++;
            }
        }
        finally
        {
            foreach (var p in matches) p.Dispose();
        }

        if (exited > 0 && exited == matches.Count)
        {
            return new ToolExecResult(true, $"Closed {canonical}");
        }
        if (requested > 0 || exited > 0)
        {
            return new ToolExecResult(true, $"Requested close for {canonical}") { ClosedIn = closedIn };
        }
        return new ToolExecResult(false, $"Could not gracefully close {canonical}");
    }

    public async Task<(bool Ok, string Detail, bool ReusedTab)> OpenUrlAsync(
        string url,
        bool activateBrowser = true,
        bool allowTabReuse = true,
        int? cdpPort = null,
        CancellationToken ct = default)
    {
        if (PrivacyRedactor.ContainsSecret(url))
        {
            return (false, "Blocked URL containing a detected secret", false);
        }
        if (!TryNormalizeHttpUrl(url, out string normalized, out string host))
        {
            return (false, "Only http:// and https:// URLs without embedded credentials are allowed", false);
        }

        // 1. CDP exact-host tab reuse on root navigation.
        if (allowTabReuse && cdpPort is { } port && BrowserUrlHelpers.IsRootNavigation(normalized))
        {
            var tabs = await ListCdpTabsAsync(port, ct).ConfigureAwait(false);
            var match = tabs.FirstOrDefault(t => BrowserUrlHelpers.TabUrlMatchesHost(t.Url, normalized));
            if (match is not null && await CdpFocusTabAsync(port, match.Id, ct).ConfigureAwait(false))
            {
                return (true, $"Switched to existing tab: {PrivacyRedactor.RedactText(match.Title)}", true);
            }
        }

        // 2. UIA tab-bar / address-bar check on running browsers.
        if (allowTabReuse && TryReuseBrowserTabViaUia(normalized, host, activateBrowser, out string detail))
        {
            return (true, detail, true);
        }

        // 3. Default OS shell launch.
        try
        {
            var psi = new ProcessStartInfo(normalized) { UseShellExecute = true };
            using var proc = Process.Start(psi);
            return (true, $"Opened {BrowserUrlHelpers.SanitizedTabUrl(normalized)}", false);
        }
        catch (Exception ex)
        {
            return (false, $"Failed to open URL: {ex.Message}", false);
        }
    }

    public async Task<ToolExecResult> CloseBrowserTabAsync(
        string urlOrHost,
        bool allowScriptReuse = true,
        int? cdpPort = null,
        CancellationToken ct = default)
    {
        string target = (urlOrHost ?? string.Empty).Trim();
        if (target.Length == 0) return new ToolExecResult(false, "Missing URL or host");

        if (cdpPort is { } port)
        {
            int safePort = ClampPort(port);
            var tabs = await ListCdpTabsAsync(safePort, ct).ConfigureAwait(false);
            var match = tabs.FirstOrDefault(t =>
                BrowserUrlHelpers.TabUrlMatchesHost(t.Url, target) ||
                t.Title.Contains(target, StringComparison.OrdinalIgnoreCase));
            if (match is not null && BrowserUrlHelpers.IsValidCdpTabId(match.Id) &&
                await _cdp.CloseTabAsync(safePort, match.Id, ct).ConfigureAwait(false))
            {
                var front = _ax.GetFrontmostApp();
                return new ToolExecResult(true, $"Closed tab: {PrivacyRedactor.RedactText(match.Title)}")
                {
                    ClosedIn = BrowserProcessNames.Contains(PrivacyAppPolicy.NormalizeProcessName(front.ProcessName)) ? front.Pid : null
                };
            }
        }

        return (allowScriptReuse ? CloseTabInItsWindow(target) : null) ?? new ToolExecResult(false, $"No matching open browser tab found for '{target}'");
    }

    public string? GetClipboardIfSafe(bool redactSecrets = true)
    {
        string? text = ClipboardText();
        if (string.IsNullOrEmpty(text)) return null;
        string cleaned = redactSecrets ? PrivacyRedactor.RedactText(text) : text;
        cleaned = cleaned.Trim();
        if (cleaned.Length == 0) return null;
        return cleaned.Length <= 2000 ? cleaned : cleaned[..2000];
    }

    public string? ClipboardMark() => Win32.GetClipboardSequenceNumber() is not 0 and var number ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;

    public string? ClipboardText() =>
        Win32.RunOnSta<string?>(() =>
        {
            for (int i = 0; i < 3; i++)
            {
                try
                {
                    uint seqBefore = Win32.GetClipboardSequenceNumber();
                    if (Win32.IsClipboardConcealedNative()) return null;
                    if (Win32.GetClipboardSequenceNumber() != seqBefore) continue;
                    if (!Forms.Clipboard.ContainsText()) return null;
                    string value = Forms.Clipboard.GetText(Forms.TextDataFormat.UnicodeText);
                    if (Win32.GetClipboardSequenceNumber() != seqBefore) return null;
                    return value;
                }
                catch
                {
                    Thread.Sleep(15);
                }
            }
            return null;
        }, null);

    public void SetClipboard(string? text)
    {
        Win32.RunOnSta(() =>
        {
            for (int i = 0; i < 3; i++)
            {
                try
                {
                    if (string.IsNullOrEmpty(text))
                        Forms.Clipboard.Clear();
                    else
                        Forms.Clipboard.SetText(text, Forms.TextDataFormat.UnicodeText);
                    return;
                }
                catch
                {
                    Thread.Sleep(15);
                }
            }
        });
    }

    public bool IsClipboardConcealed() => Win32.IsClipboardConcealedNative();

    public IReadOnlyList<string> GetExplorerSelectedPaths(bool redactSecrets = true)
    {
        return Win32.RunOnSta<IReadOnlyList<string>>(() =>
        {
            var results = new List<string>(12);
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string winRoot = !string.IsNullOrEmpty(winDir)
                ? Path.GetFullPath(winDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar
                : string.Empty;
            if (winRoot.Length == 0) return results;

            object? shellObj = null;
            object? windowsObj = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType is null) return results;
                shellObj = Activator.CreateInstance(shellType);
                if (shellObj is null) return results;
                windowsObj = ((dynamic)shellObj).Windows();
                if (windowsObj is null) return results;
                int count = (int)((dynamic)windowsObj).Count;
                for (int i = 0; i < count && results.Count < 12; i++)
                {
                    object? winObj = null;
                    object? docObj = null;
                    object? selectedObj = null;
                    try
                    {
                        winObj = ((dynamic)windowsObj).Item(i);
                        if (winObj is null) continue;
                        string? fullName = ((dynamic)winObj).FullName as string;
                        if (string.IsNullOrWhiteSpace(fullName) ||
                            !Path.IsPathFullyQualified(fullName) ||
                            !Path.GetFileName(fullName).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) ||
                            !Path.GetFullPath(fullName).StartsWith(winRoot, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        docObj = ((dynamic)winObj).Document;
                        if (docObj is null) continue;
                        selectedObj = ((dynamic)docObj).SelectedItems();
                        if (selectedObj is null) continue;
                        int selCount = (int)((dynamic)selectedObj).Count;
                        for (int j = 0; j < selCount && results.Count < 12; j++)
                        {
                            object? itemObj = null;
                            try
                            {
                                itemObj = ((dynamic)selectedObj).Item(j);
                                if (itemObj is null) continue;
                                string? path = ((dynamic)itemObj).Path as string;
                                if (string.IsNullOrWhiteSpace(path)) continue;
                                string safe = redactSecrets ? PrivacyRedactor.RedactText(path) : path;
                                if (!results.Contains(safe, StringComparer.OrdinalIgnoreCase))
                                {
                                    results.Add(safe);
                                }
                            }
                            finally
                            {
                                ReleaseComObjectSafe(itemObj);
                            }
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        ReleaseComObjectSafe(selectedObj);
                        ReleaseComObjectSafe(docObj);
                        ReleaseComObjectSafe(winObj);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseComObjectSafe(windowsObj);
                ReleaseComObjectSafe(shellObj);
            }
            return results;
        }, [], timeoutMs: 1200);
    }

    public async Task<ToolExecResult> RunShellAsync(
        string command,
        int timeoutSeconds = 15,
        bool sanitizedEnvironment = true,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(command) || command.Contains('\0'))
        {
            return new ToolExecResult(false, "Empty or invalid shell command");
        }

        int timeout = Math.Clamp(timeoutSeconds, 1, 120);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pwshPath = !string.IsNullOrEmpty(programFiles)
            ? Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe")
            : string.Empty;
        string sysFolder = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (string.IsNullOrEmpty(sysFolder)) sysFolder = @"C:\Windows\System32";
        string winPsPath = Path.Combine(sysFolder, @"WindowsPowerShell\v1.0\powershell.exe");
        string shellExe = !string.IsNullOrEmpty(pwshPath) && File.Exists(pwshPath) ? pwshPath : winPsPath;
        // Not in the folder of Benson, where the next update would delete what a command has put there.
        var psi = new ProcessStartInfo(shellExe) { WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
        foreach (string argument in WindowsShell.Arguments(command)) psi.ArgumentList.Add(argument);

        if (sanitizedEnvironment)
        {
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows) is { Length: > 2 } dir ? dir.TrimEnd('\\') : @"C:\Windows";
            // As they are now, not as they were when Benson started: something may have been installed since.
            var env = WindowsShell.Environment(Environment.GetEnvironmentVariable, winDir, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Path.GetTempPath(),
                Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine), Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User));
            psi.Environment.Clear();
            foreach (var (name, value) in env) psi.Environment[name] = value;
        }

        return await CommandRun.RunAsync(psi, TimeSpan.FromSeconds(timeout), ct, CommandJob.Of).ConfigureAwait(false);
    }

    public Task<ToolExecResult> RunScriptAsync(string script, int timeoutSeconds = 8, CancellationToken ct = default) =>
        RunShellAsync(script, timeoutSeconds, sanitizedEnvironment: true, ct);

    public Task<ToolExecResult> SetDarkModeAsync(bool? enable, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: true)
                                ?? Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: true);
                if (key is null) return new ToolExecResult(false, "Could not open Personalize registry key");

                int currentLight = key.GetValue("AppsUseLightTheme") is int v ? v : 1;
                bool targetDark = enable ?? (currentLight != 0);
                int dword = targetDark ? 0 : 1;

                key.SetValue("AppsUseLightTheme", dword, RegistryValueKind.DWord);
                key.SetValue("SystemUsesLightTheme", dword, RegistryValueKind.DWord);

                _ = Win32.SendMessageTimeoutW(
                    Win32.HWND_BROADCAST,
                    Win32.WM_SETTINGCHANGE,
                    UIntPtr.Zero,
                    "ImmersiveColorSet",
                    Win32.SMTO_ABORTIFHUNG,
                    500,
                    out _);

                return new ToolExecResult(true, targetDark ? "Dark mode enabled" : "Light mode enabled");
            }
            catch (Exception ex)
            {
                return new ToolExecResult(false, $"Failed to update theme: {ex.Message}");
            }
        }, ct);
    }

    public Task<IReadOnlyList<CdpTabInfo>> ListCdpTabsAsync(int port, CancellationToken ct = default) =>
        _cdp.ListTabsAsync(port, ct);

    public Task<string?> CdpSummaryAsync(int port, CancellationToken ct = default) =>
        _cdp.SummaryAsync(port, ct);

    public Task<string?> CaptureCdpInteractiveDomAsync(int port, int maxElements = 40, CancellationToken ct = default) =>
        _cdp.CaptureInteractiveDomAsync(port, _ax.FocusedWindowHint(_ax.GetFrontmostApp().Pid), maxElements, ct);

    public Task<ToolExecResult> BrowserEvalJsAsync(string script, int? cdpPort = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(script) || script.Contains('\0') || cdpPort is null)
        {
            return _cdp.EvalJsAsync(script, cdpPort, preferredTitle: null, ct);
        }
        return _cdp.EvalJsAsync(script, cdpPort, _ax.FocusedWindowHint(_ax.GetFrontmostApp().Pid), ct);
    }

    public Task<byte[]?> CdpCaptureScreenshotAsync(int port, string? tabId = null, CancellationToken ct = default) =>
        _cdp.CaptureScreenshotAsync(port, tabId, _ax.FocusedWindowHint(_ax.GetFrontmostApp().Pid), ct);

    public Task<bool> CdpDispatchClickAsync(
        int port,
        string tabId,
        double x,
        double y,
        bool doubleClick = false,
        bool rightClick = false,
        CancellationToken ct = default) =>
        _cdp.DispatchClickAsync(port, tabId, x, y, doubleClick, rightClick, ct);

    public Task<bool> CdpInsertTextAsync(int port, string tabId, string text, CancellationToken ct = default) =>
        _cdp.InsertTextAsync(port, tabId, text, ct);

    public Task<bool> CdpDispatchKeyAsync(int port, string tabId, string key, CancellationToken ct = default) =>
        _cdp.DispatchKeyAsync(port, tabId, key, ct);

    public async Task<bool> CdpFocusTabAsync(int port, string tabId, CancellationToken ct = default)
    {
        try
        {
            if (!await _cdp.ActivateTabAsync(port, tabId, ct).ConfigureAwait(false)) return false;

            string browser = DefaultBrowserName();
            string procAlias = browser switch
            {
                "Google Chrome" => "chrome",
                "Brave Browser" => "brave",
                "Microsoft Edge" => "msedge",
                "Mozilla Firefox" => "firefox",
                "Opera" => "opera",
                "Vivaldi" => "vivaldi",
                "Arc" => "arc",
                _ => "msedge"
            };
            _ax.ActivateWindow(IntPtr.Zero, procAlias);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void OpenFileInDefaultEditor(string path)
    {
        string trimmed = (path ?? string.Empty).Trim().Trim('"').Trim();
        if (trimmed.Length == 0 || trimmed.Contains('\0') || trimmed.Any(char.IsControl)) return;
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal)) return;
        if (trimmed.Contains("..", StringComparison.Ordinal)) return;
        if (!Path.IsPathFullyQualified(trimmed)) return;
        if (trimmed.IndexOf(':', 2) >= 0) return;
        if (trimmed.Length < 4 || !char.IsAsciiLetter(trimmed[0]) || trimmed[1] != ':' || (trimmed[2] != '\\' && trimmed[2] != '/')) return;

        try
        {
            string full = Path.GetFullPath(trimmed);
            if (full.StartsWith(@"\\", StringComparison.Ordinal) || full.IndexOf(':', 2) >= 0) return;
            string ext = Path.GetExtension(full);
            if (!AllowedEditorExtensions.Contains(ext)) return;
            if (!File.Exists(full)) return;
            var attrs = File.GetAttributes(full);
            if ((attrs & FileAttributes.Directory) != 0) return;
            using var _ = Process.Start(new ProcessStartInfo(full) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    public void OpenWindowsMicrophonePrivacySettings()
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo("ms-settings:privacy-microphone") { UseShellExecute = true });
        }
        catch
        {
        }
    }

    public Task<ToolExecResult> OpenSettingsAsync(SettingsPage page, CancellationToken ct = default)
    {
        string name = page switch
        {
            SettingsPage.Wifi => "network-wifi",
            SettingsPage.Bluetooth => "bluetooth",
            SettingsPage.Network => "network-status",
            SettingsPage.Sound => "sound",
            SettingsPage.Display => "display",
            SettingsPage.Notifications => "notifications",
            SettingsPage.Focus => "quiethours",
            SettingsPage.Appearance => "personalization-colors",
            SettingsPage.Battery => "powersleep",
            SettingsPage.Keyboard => "typing",
            SettingsPage.Touchpad => "devices-touchpad",
            SettingsPage.Mouse => "mousetouchpad",
            SettingsPage.SoftwareUpdate => "windowsupdate",
            SettingsPage.Privacy => "privacy",
            SettingsPage.Security => "windowsdefender",
            SettingsPage.Accessibility => "easeofaccess-display",
            SettingsPage.ScreenRecording => "privacy-graphicscaptureprogrammatic",
            SettingsPage.Microphone => "privacy-microphone",
            SettingsPage.Camera => "privacy-webcam",
            SettingsPage.Wallpaper => "personalization-background",
            SettingsPage.Desktop => "taskbar",
            SettingsPage.Users => "otherusers",
            _ => string.Empty
        };
        Win32.EarnTheForeground();
        try
        {
            using var proc = Process.Start(new ProcessStartInfo("ms-settings:" + name) { UseShellExecute = true });
            return Task.FromResult(new ToolExecResult(true, "Opened Settings"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ToolExecResult(false, $"Could not open 'Settings': {ex.Message}"));
        }
    }

    public Task<bool> ShowInFolderAsync(string path, CancellationToken ct = default)
    {
        if (path.Contains('"')) return Task.FromResult(false);
        try
        {
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            using var shown = Process.Start(new ProcessStartInfo(explorer, $"/select,\"{path}\"") { UseShellExecute = false });
            return Task.FromResult(shown is not null);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    public void OpenUrlExternal(string url)
    {
        if (!TryNormalizeHttpUrl(url, out string normalized, out _)) return;
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(normalized) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    /// <summary>The sound is off or all the way down, or there is nothing to play it.</summary>
    public static bool IsSoundOff()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return true;
            using var output = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return output.AudioEndpointVolume.Mute || output.AudioEndpointVolume.MasterVolumeLevelScalar < 0.01f;
        }
        catch
        {
            return false;
        }
    }

    public PermissionStatus CheckPermissions()
    {
        bool hasMicDevice = false;
        try
        {
            if (WaveInEvent.DeviceCount > 0)
            {
                hasMicDevice = true;
            }
            else
            {
                using var enumerator = new MMDeviceEnumerator();
                hasMicDevice = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Count > 0;
            }
        }
        catch
        {
        }

        bool micConsentAllowed = true;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone");
            if (key is not null)
            {
                if (string.Equals(key.GetValue("Value") as string, "Deny", StringComparison.OrdinalIgnoreCase))
                {
                    micConsentAllowed = false;
                }
                else
                {
                    using var nonPkg = key.OpenSubKey("NonPackaged");
                    if (string.Equals(nonPkg?.GetValue("Value") as string, "Deny", StringComparison.OrdinalIgnoreCase))
                    {
                        micConsentAllowed = false;
                    }
                }
            }
        }
        catch
        {
        }

        bool speechAvailable = false;
        try
        {
            speechAvailable = SpeechRecognitionEngine.InstalledRecognizers().Count > 0;
        }
        catch
        {
        }

        return new PermissionStatus(
            Microphone: hasMicDevice && micConsentAllowed,
            SpeechRecognition: speechAvailable,
            Accessibility: true,
            ScreenRecording: true);
    }

    private bool TryReuseBrowserTabViaUia(string normalizedUrl, string host, bool activateBrowser, out string detail)
    {
        detail = string.Empty;
        bool isRoot = BrowserUrlHelpers.IsRootNavigation(normalizedUrl);
        string normHost = host.Trim().ToLowerInvariant();
        if (normHost.StartsWith("www.", StringComparison.Ordinal) && normHost.IndexOf('.', 4) >= 0)
            normHost = normHost[4..];
        else if (normHost.StartsWith("m.", StringComparison.Ordinal) && normHost.IndexOf('.', 2) >= 0)
            normHost = normHost[2..];
        bool isBareGoogle = normHost == "google.com";
        string[] googleSubAppTitles =
        [
            "gmail", "google mail", "google docs", "google sheets", "google slides", "google meet",
            "google drive", "google calendar", "google maps", "google cloud", "google photos",
            "google keep", "google translate", "google analytics", "google classroom", "google forms",
            "google chat", "google news", "google finance", "google scholar", "google colab", "google play"
        ];
        string hostBrand = normHost.Split('.')[0];

        var processes = Process.GetProcesses();
        try
        {
            foreach (var proc in processes)
            {
                try
                {
                    string pn = PrivacyAppPolicy.NormalizeProcessName(proc.ProcessName);
                    if (!BrowserProcessNames.Contains(pn)) continue;
                    IntPtr hwnd = proc.MainWindowHandle != IntPtr.Zero
                        ? proc.MainWindowHandle
                        : WindowsAccessibilityEngine.FindPrimaryWindowForPid(proc.Id);
                    if (hwnd == IntPtr.Zero) continue;

                    if (Uia.Window(hwnd) is not { } root) continue;

                    // Match existing tab item by host/brand name when navigating to root URL.
                    if (isRoot && hostBrand.Length >= 3)
                    {
                        foreach (var tab in Uia.Find(root, UiaType.TabItem).Take(40))
                        {
                            string name = tab.Name.Trim();
                            if (isBareGoogle && googleSubAppTitles.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase)))
                                continue;
                            if (name.Contains(normHost, StringComparison.OrdinalIgnoreCase) ||
                                (hostBrand.Length >= 4 && name.Contains(hostBrand, StringComparison.OrdinalIgnoreCase)))
                            {
                                if (WindowsAccessibilityEngine.TryInvokeElement(tab))
                                {
                                    if (activateBrowser) _ax.ActivateWindow(hwnd);
                                    detail = $"Switched to existing tab: {PrivacyRedactor.RedactText(name)}";
                                    return true;
                                }
                            }
                        }
                    }

                    // If frontmost window is this browser and the top-chrome address bar is on a disposable tab, navigate in place.
                    if (activateBrowser && Win32.GetForegroundWindow() == hwnd)
                    {
                        if (root.Box is not { } winRect) continue;
                        foreach (var edit in Uia.Find(root, UiaType.Edit).Take(10))
                        {
                            if (edit.IsPassword || edit.Box is not { } eRect || eRect.Top < winRect.Top || eRect.Top > winRect.Top + 140.0)
                                continue;

                            string name = edit.Name.ToLowerInvariant();
                            string autoId = edit.AutomationId.Trim();
                            string className = edit.ClassName.Trim();
                            bool isKnownBrowserBar = KnownAddressBarAutomationIds.Contains(autoId) ||
                                                     className.Equals("OmniboxViewViews", StringComparison.OrdinalIgnoreCase);
                            if (!isKnownBrowserBar &&
                                !name.Contains("address", StringComparison.Ordinal) &&
                                !name.Contains("url", StringComparison.Ordinal))
                            {
                                continue;
                            }

                            if (edit.IsReadOnly == false)
                            {
                                string curUrl = (edit.Value ?? string.Empty).Trim();
                                bool isExplicitDisposable = curUrl.Length > 0 && BrowserUrlHelpers.IsDisposableBrowserTabUrl(curUrl);
                                if ((isKnownBrowserBar && BrowserUrlHelpers.IsDisposableBrowserTabUrl(curUrl)) || isExplicitDisposable)
                                {
                                    Uia.SetText(edit, normalizedUrl);
                                    try { Uia.SetFocus(edit); } catch { }
                                    _input.PressKey("enter");
                                    detail = $"Navigated active tab to {BrowserUrlHelpers.SanitizedTabUrl(normalizedUrl)}";
                                    return true;
                                }
                            }
                        }
                    }
                }
                catch
                {
                }
            }
        }
        finally
        {
            foreach (var proc in processes) proc.Dispose();
        }
        return false;
    }

    private ToolExecResult? CloseTabInItsWindow(string target)
    {
        string needle = target.Replace("https://", string.Empty, StringComparison.OrdinalIgnoreCase)
                              .Replace("http://", string.Empty, StringComparison.OrdinalIgnoreCase)
                              .Trim('/');
        string brand = needle.Split('/')[0].Replace("www.", string.Empty, StringComparison.OrdinalIgnoreCase);
        if (brand.Length < 3) return null;

        var processes = Process.GetProcesses();
        try
        {
            foreach (var proc in processes)
            {
                try
                {
                    string pn = PrivacyAppPolicy.NormalizeProcessName(proc.ProcessName);
                    if (!BrowserProcessNames.Contains(pn)) continue;
                    IntPtr hwnd = proc.MainWindowHandle != IntPtr.Zero
                        ? proc.MainWindowHandle
                        : WindowsAccessibilityEngine.FindPrimaryWindowForPid(proc.Id);
                    if (hwnd == IntPtr.Zero) continue;

                    if (Uia.Window(hwnd) is not { } root) continue;
                    foreach (var tab in Uia.Find(root, UiaType.TabItem).Take(40))
                    {
                        string name = tab.Name.Trim();
                        if (!name.Contains(target, StringComparison.OrdinalIgnoreCase) &&
                            !name.Contains(brand, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (Uia.Find(tab, UiaType.Button).Find(b => b.Name == "Close") is not { } closeBtn) continue;
                        string title = PrivacyRedactor.RedactText(name);
                        // Told to close once more while it asks, a browser may close the page with all that was written there.
                        if (_ax.IsAsking(proc.Id)) return ToolExecResult.AskedFirst($"\"{title}\"", BrowserUrlHelpers.CanonicalAppName(pn), proc.Id);
                        if (WindowsAccessibilityEngine.TryInvokeElement(closeBtn)) return new ToolExecResult(true, $"Closed tab: {title}") { ClosedIn = proc.Id };
                    }
                }
                catch
                {
                }
            }
        }
        finally
        {
            foreach (var proc in processes) proc.Dispose();
        }
        return null;
    }

    private string? ResolveApplicationTarget(string raw, string canonical)
    {
        if (Path.IsPathRooted(raw))
        {
            return IsAllowedTrustedExePath(raw, out string trustedRooted) ? trustedRooted : null;
        }

        string key = canonical.ToLowerInvariant();
        long now = Environment.TickCount64;
        lock (_cacheLock)
        {
            if (_appPathCache.TryGetValue(key, out var cached) && now < cached.ExpiresAt)
            {
                if (IsAllowedLaunchExePath(cached.Target, out string cachedFull))
                {
                    return cachedFull;
                }
            }
        }

        string? found = FindInBuiltInAliases(raw, canonical);
        // What the Start menu calls exactly that is what is meant.
        var listed = found is null ? StartMenuApp(raw, canonical, inFull: true) : null;
        if (listed is { StartsItself: false } && IsAllowedTrustedExePath(listed.Program, out string named)) found = named;
        found ??= FindInAppPathsRegistry(raw, canonical);
        if (found is null && listed is { StartsItself: true }) return null;
        found ??= FindInStartMenu(raw, canonical);
        if (found is null && StartMenuApp(raw, canonical, inFull: false) is { StartsItself: true }) return null;
        found ??= FindInProgramDirs(raw, canonical) ?? FindInSystem32(raw, canonical);

        if (found is not null && IsAllowedLaunchExePath(found, out string verified))
        {
            CacheAppTarget(key, verified, now);
            return verified;
        }
        return null;
    }

    private void CacheAppTarget(string key, string target, long now)
    {
        lock (_cacheLock)
        {
            if (_appPathCache.Count >= 128) _appPathCache.Clear();
            _appPathCache[key] = (target, now + AppPathCacheTtlMs);
        }
    }

    private static string? FindInBuiltInAliases(string raw, string canonical)
    {
        if (!BuiltInAppAliases.TryGetValue(raw, out string? exeName) &&
            !BuiltInAppAliases.TryGetValue(canonical, out exeName))
        {
            return null;
        }
        if (string.IsNullOrEmpty(exeName)) return null;

        string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string windowsApps = string.IsNullOrEmpty(localAppData)
            ? string.Empty
            : Path.Combine(localAppData, "Microsoft", "WindowsApps");
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        var candidates = new List<string>(3);
        if (exeName.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(winDir)) candidates.Add(Path.Combine(winDir, "explorer.exe"));
        }
        else if (exeName.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(sys32)) candidates.Add(Path.Combine(sys32, @"WindowsPowerShell\v1.0\powershell.exe"));
        }
        else if (exeName.Equals("pwsh.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(programFiles)) candidates.Add(Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe"));
        }
        else if (exeName.Equals("wt.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrEmpty(windowsApps)) candidates.Add(Path.Combine(windowsApps, "wt.exe"));
            if (!string.IsNullOrEmpty(sys32)) candidates.Add(Path.Combine(sys32, "wt.exe"));
        }
        else
        {
            if (!string.IsNullOrEmpty(sys32)) candidates.Add(Path.Combine(sys32, exeName));
            if (!string.IsNullOrEmpty(windowsApps)) candidates.Add(Path.Combine(windowsApps, exeName));
        }

        foreach (string candidate in candidates)
        {
            if (IsAllowedLaunchExePath(candidate, out string full))
            {
                return full;
            }
        }
        return null;
    }

    private static string? FindInAppPathsRegistry(string raw, string canonical)
    {
        var candidates = ExpandExeCandidates(raw, canonical);
        RegistryKey[] roots = [Registry.CurrentUser, Registry.LocalMachine];
        foreach (var root in roots)
        {
            try
            {
                using var appPaths = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
                if (appPaths is null) continue;
                foreach (string exe in candidates)
                {
                    using var sub = appPaths.OpenSubKey(exe);
                    string? val = (sub?.GetValue(null) as string)?.Trim().Trim('"');
                    if (IsAllowedTrustedExePath(val, out string full))
                    {
                        return full;
                    }
                }
            }
            catch
            {
            }
        }
        return null;
    }

    private static string? FindInStartMenu(string raw, string canonical)
    {
        string commonStart = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
        string[] dirs =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            string.IsNullOrEmpty(commonStart) ? string.Empty : Path.Combine(commonStart, "Programs")
        ];
        string normRaw = raw.Trim().ToLowerInvariant();
        string normCan = canonical.Trim().ToLowerInvariant();
        string? prefixMatchTarget = null;

        foreach (string dir in dirs)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            foreach (string lnk in EnumerateFilesBounded(dir, "*.lnk", maxDepth: 3))
            {
                string stem = Path.GetFileNameWithoutExtension(lnk).Trim().ToLowerInvariant();
                if (stem.Contains("uninstall", StringComparison.Ordinal)) continue;
                bool isExact = stem == normCan || stem == normRaw;
                bool isPrefix = !isExact && prefixMatchTarget is null &&
                                ((normCan.Length >= 3 && stem.StartsWith(normCan, StringComparison.Ordinal)) ||
                                 (normRaw.Length >= 3 && stem.StartsWith(normRaw, StringComparison.Ordinal)));
                if (!isExact && !isPrefix) continue;

                string? target = ResolveShortcutTarget(lnk);
                if (!IsAllowedTrustedExePath(target, out string fullTarget))
                {
                    continue;
                }
                if (isExact) return fullTarget;
                prefixMatchTarget = fullTarget;
            }
        }
        return prefixMatchTarget;
    }

    private static string? ResolveShortcutTarget(string lnkPath)
    {
        return Win32.RunOnSta<string?>(() =>
        {
            object? shellObj = null;
            object? shortcutObj = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType is null) return null;
                shellObj = Activator.CreateInstance(shellType);
                if (shellObj is null) return null;
                shortcutObj = ((dynamic)shellObj).CreateShortcut(lnkPath);
                if (shortcutObj is null) return null;
                string? target = ((dynamic)shortcutObj).TargetPath as string;
                return string.IsNullOrWhiteSpace(target) ? null : target.Trim().Trim('"').Trim();
            }
            catch
            {
                return null;
            }
            finally
            {
                ReleaseComObjectSafe(shortcutObj);
                ReleaseComObjectSafe(shellObj);
            }
        }, null, timeoutMs: 1500);
    }

    private static string? FindInProgramDirs(string raw, string canonical)
    {
        var exeSet = new HashSet<string>(ExpandExeCandidates(raw, canonical), StringComparer.OrdinalIgnoreCase);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            string windowsApps = Path.Combine(localAppData, "Microsoft", "WindowsApps");
            if (Directory.Exists(windowsApps))
            {
                foreach (string exePath in EnumerateFilesBounded(windowsApps, "*.exe", maxDepth: 0))
                {
                    string fileName = Path.GetFileName(exePath);
                    if (exeSet.Contains(fileName) && IsAllowedTrustedExePath(exePath, out string full))
                    {
                        return full;
                    }
                }
            }
        }
        string[] dirs =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            string.IsNullOrEmpty(localAppData) ? string.Empty : Path.Combine(localAppData, "Programs")
        ];

        foreach (string dir in dirs)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
            foreach (string exePath in EnumerateFilesBounded(dir, "*.exe", maxDepth: 2))
            {
                string fileName = Path.GetFileName(exePath);
                if (fileName.StartsWith("unins", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Equals("update.exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (exeSet.Contains(fileName) && IsAllowedTrustedExePath(exePath, out string full))
                {
                    return full;
                }
            }
        }
        return null;
    }

    private static string? FindInSystem32(string raw, string canonical)
    {
        string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (string.IsNullOrEmpty(sys32)) return null;
        foreach (string exe in ExpandExeCandidates(raw, canonical))
        {
            if (exe.Contains(Path.DirectorySeparatorChar) || exe.Contains(Path.AltDirectorySeparatorChar) || exe.Contains(':'))
                continue;
            string candidate = Path.Combine(sys32, exe);
            if (IsAllowedTrustedExePath(candidate, out string full)) return full;
        }
        return null;
    }

    private static bool IsAllowedLaunchExePath(string? candidate, out string fullPath) =>
        IsAllowedTrustedExePath(candidate, out fullPath) || IsWindowsExplorerPath(candidate, out fullPath);

    private static bool IsWindowsExplorerPath(string? candidate, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        string p = candidate.Trim().Trim('"').Trim();
        if (p.Length < 4 || p.Contains('\0') || p.Any(char.IsControl) || p.Contains("..", StringComparison.Ordinal) || p.IndexOf(':', 2) >= 0)
            return false;
        if (!Path.IsPathFullyQualified(p)) return false;
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrEmpty(winDir)) return false;
        try
        {
            string expected = Path.GetFullPath(Path.Combine(winDir, "explorer.exe"));
            string resolved = Path.GetFullPath(p);
            if (resolved.Equals(expected, StringComparison.OrdinalIgnoreCase) && File.Exists(resolved))
            {
                fullPath = resolved;
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    private static bool IsAllowedTrustedExePath(string? candidate, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        string p = candidate.Trim().Trim('"').Trim();
        if (p.Length < 4 || p.Contains('\0') || p.Any(char.IsControl)) return false;
        if (p.StartsWith(@"\\", StringComparison.Ordinal) || p.StartsWith("//", StringComparison.Ordinal)) return false;
        if (p.Contains("..", StringComparison.Ordinal)) return false;
        if (!Path.IsPathFullyQualified(p)) return false;
        if (p.IndexOf(':', 2) >= 0) return false;
        if (!char.IsAsciiLetter(p[0]) || p[1] != ':' || (p[2] != '\\' && p[2] != '/')) return false;

        string resolved;
        try
        {
            resolved = Path.GetFullPath(p);
        }
        catch
        {
            return false;
        }

        if (resolved.IndexOf(':', 2) >= 0) return false;
        if (!resolved.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;

        bool inTrustedRoot = false;
        foreach (string root in GetTrustedAppRoots())
        {
            if (resolved.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                inTrustedRoot = true;
                break;
            }
        }
        if (!inTrustedRoot || !File.Exists(resolved)) return false;

        fullPath = resolved;
        return true;
    }

    private static List<string> GetTrustedAppRoots()
    {
        var roots = new List<string>(5);
        static void AddRoot(List<string> list, string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                string full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                list.Add(full);
            }
            catch
            {
            }
        }

        AddRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        AddRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            AddRoot(roots, Path.Combine(localAppData, "Programs"));
            AddRoot(roots, Path.Combine(localAppData, "Microsoft", "WindowsApps"));
        }
        AddRoot(roots, Environment.GetFolderPath(Environment.SpecialFolder.System));
        return roots;
    }

    private static void ReleaseComObjectSafe(object? comObj)
    {
        if (comObj is null) return;
        try
        {
            if (Marshal.IsComObject(comObj))
            {
                Marshal.FinalReleaseComObject(comObj);
            }
        }
        catch
        {
        }
    }

    private static IEnumerable<string> EnumerateFilesBounded(string root, string pattern, int maxDepth)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));
        while (queue.Count > 0)
        {
            var (dir, depth) = queue.Dequeue();
            string[] files;
            try { files = Directory.GetFiles(dir, pattern); }
            catch { continue; }

            foreach (string f in files) yield return f;
            if (depth >= maxDepth) continue;

            string[] subDirs;
            try { subDirs = Directory.GetDirectories(dir); }
            catch { continue; }

            foreach (string sd in subDirs) queue.Enqueue((sd, depth + 1));
        }
    }

    /// <summary>An app as the Start menu has it.</summary>
    /// <param name="Program">Empty for an app of the store.</param>
    /// <param name="StartsItself">The Start menu has to start it: its program alone would do nothing or something else, or is in the user's own folder.</param>
    private sealed record ListedApp(string Name, string Id, string Program, string Arguments, bool StartsItself);

    /// <summary>
    /// The app that the Start menu calls this. Many apps are installed for one user only, in that user's own folder, and some
    /// are started by way of another program that is told which one ("Update.exe --processStart Chat.exe", a page installed as an app).
    /// </summary>
    private ListedApp? StartMenuApp(string raw, string canonical, bool inFull, bool fresh = false)
    {
        if (BrowserUrlHelpers.SelectStartMenuApp(InstalledApps(fresh), raw, canonical, inFull) is not { } app) return null;
        if (BrowserUrlHelpers.TryValidateStoreAppUserModelId(app.Id, out _)) return new(app.Name, app.Id, string.Empty, string.Empty, StartsItself: true);
        var (program, arguments) = Win32.RunOnSta(() => WindowApp.StartOf(app.Id), null, timeoutMs: 1500) ?? (string.Empty, string.Empty);
        bool isTrusted = IsAllowedTrustedExePath(program, out _);
        // The Control Panel and the like are a place of Windows itself.
        bool isPlace = program.StartsWith("::{", StringComparison.Ordinal) && Guid.TryParse(program[2..], out _);
        return new(app.Name, app.Id, program, arguments, StartsItself: isTrusted ? arguments.Length > 0 : isPlace || IsInstalledProgram(program));
    }

    /// <summary>
    /// A program outside the folders that only an administrator can write to. In the Start menu it was put by the user or by what
    /// they installed: Benson itself can write nothing there. What still has the mark of a download was not installed.
    /// </summary>
    private static bool IsInstalledProgram(string program)
    {
        if (program.Length < 4 || program.Any(char.IsControl) || program.Contains("..", StringComparison.Ordinal) || !Path.IsPathFullyQualified(program) ||
            !char.IsAsciiLetter(program[0]) || program[1] != ':' || program.IndexOf(':', 2) >= 0 || !program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        // A letter can also stand for a folder on the network, or for a stick.
        try { if (new DriveInfo(program[..1]).DriveType != DriveType.Fixed) return false; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return windows.Length > 0 && !program.StartsWith(windows + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(program) && !FileTools.IsFromTheWeb(program);
    }

    /// <summary>Does what a click on it in the Start menu does. Null when there is no such app there, or it is one of the store.</summary>
    private ToolExecResult? StartedFromStartMenu(string raw, string canonical, List<OpenWindow> windows, IReadOnlySet<string> excluded)
    {
        // An app that was installed a moment ago is not in the list yet.
        if ((StartMenuApp(raw, canonical, inFull: false) ?? StartMenuApp(raw, canonical, inFull: false, fresh: true)) is not { StartsItself: true, Program.Length: > 0 } app) return null;
        string stem = Path.GetFileNameWithoutExtension(app.Program), described = string.Empty;
        try { described = FileVersionInfo.GetVersionInfo(app.Program).FileDescription?.Trim() ?? string.Empty; }
        catch { }
        foreach (string name in new[] { app.Name, stem, described })
        {
            if (name.Length > 0 && (PrivacyAppPolicy.IsSystemSecurityOrSelf(name) || PrivacyAppPolicy.IsPrivacyBlocked(name, stem, excluded)))
                return new ToolExecResult(false, $"Blocked by Privacy Shield: {canonical}");
        }
        // A program that starts others has nothing to do with the windows of those.
        bool isIt = app.Arguments.Length == 0;
        if (SwitchToOpen(new AppToOpen(NamesOf(raw, canonical, app.Name, isIt ? described : string.Empty), isIt ? app.Program : string.Empty, app.Id), app.Name, windows, excluded) is { } switched) return switched;
        try
        {
            using var started = Process.Start(new ProcessStartInfo($"shell:AppsFolder\\{app.Id}") { UseShellExecute = true });
            return new ToolExecResult(true, $"Opened {app.Name}");
        }
        catch (Exception ex)
        {
            return new ToolExecResult(false, $"Could not open '{app.Name}': {ex.Message}");
        }
    }

    private bool TryLaunchStoreApp(
        string raw,
        string canonical,
        List<OpenWindow> windows,
        IReadOnlySet<string> excluded,
        out ToolExecResult result)
    {
        result = default!;
        var match = BrowserUrlHelpers.SelectBestStoreAppAumid(InstalledApps(), raw, canonical)
                    ?? BrowserUrlHelpers.SelectBestStoreAppAumid(InstalledApps(fresh: true), raw, canonical);
        if (match is null) return false;

        var (displayName, aumid) = match.Value;
        string pkgPrefix = aumid.Split('!')[0];
        if (PrivacyAppPolicy.IsSystemSecurityOrSelf(displayName) ||
            PrivacyAppPolicy.IsSystemSecurityOrSelf(pkgPrefix) ||
            PrivacyAppPolicy.IsPrivacyBlocked(displayName, pkgPrefix, excluded) ||
            PrivacyAppPolicy.IsPrivacyBlocked(canonical, pkgPrefix, excluded))
        {
            result = new ToolExecResult(false, $"Blocked by Privacy Shield: {canonical}");
            return true;
        }
        if (SwitchToOpen(new AppToOpen([displayName], string.Empty, aumid), displayName, windows, excluded) is { } switched)
        {
            result = switched;
            return true;
        }

        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string explorerCandidate = string.IsNullOrEmpty(winDir) ? string.Empty : Path.Combine(winDir, "explorer.exe");
        if (!IsWindowsExplorerPath(explorerCandidate, out string explorerPath))
        {
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = explorerPath,
                UseShellExecute = false
            };
            psi.ArgumentList.Add($"shell:AppsFolder\\{aumid}");
            using var proc = Process.Start(psi);
            result = proc is not null
                ? new ToolExecResult(true, $"Opened {displayName}")
                : new ToolExecResult(false, $"Could not open '{canonical}'");
            return true;
        }
        catch (Exception ex)
        {
            result = new ToolExecResult(false, $"Could not open '{canonical}': {ex.Message}");
            return true;
        }
    }

    public IReadOnlyList<string> InstalledAppNames() =>
        [.. InstalledApps().Where(static a => BrowserUrlHelpers.IsStartMenuApp(a.Name, a.Id)).Select(static a => a.Name.Trim())];

    public string? InstalledApp(string name)
    {
        string raw = name.Trim(), canonical = BrowserUrlHelpers.CanonicalAppName(raw);
        if (raw.Length == 0 || Path.IsPathRooted(raw)) return null;
        var app = new AppToOpen(NamesOf(raw, canonical), string.Empty);
        return InstalledApps().Where(a => app.IsNamed(a.Name)).Select(static a => a.Name.Trim()).FirstOrDefault() ??
            BrowserUrlHelpers.SelectStartMenuApp(InstalledApps(), raw, canonical)?.Name ??
            (ResolveApplicationTarget(raw, canonical) is null ? null : canonical);
    }

    /// <summary>The apps in the Start menu, by name and AppUserModelID.</summary>
    private List<(string Name, string Id)> InstalledApps(bool fresh = false)
    {
        long now = Environment.TickCount64;
        lock (_cacheLock)
        {
            if (!fresh && _installedAppsCache is { } cached && now < cached.ExpiresAt) return cached.Apps;
        }

        var apps = Win32.RunOnSta(WindowApp.All, [], timeoutMs: 2000);
        if (apps.Count > 0)
        {
            lock (_cacheLock) _installedAppsCache = (apps, now + AppPathCacheTtlMs);
        }
        return apps;
    }

    private static List<string> ExpandExeCandidates(string raw, string canonical)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string s)
        {
            string t = s.Trim();
            if (t.Length == 0) return;
            set.Add(t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? t : t + ".exe");
        }

        Add(raw);
        Add(canonical);
        Add(canonical.Replace(" ", string.Empty, StringComparison.Ordinal));
        switch (canonical.ToLowerInvariant())
        {
            case "google chrome": Add("chrome"); break;
            case "brave browser": Add("brave"); break;
            case "microsoft edge": Add("msedge"); break;
            case "firefox" or "mozilla firefox": Add("firefox"); break;
            case "visual studio code": Add("code"); break;
            case "microsoft word": Add("winword"); break;
            case "microsoft excel": Add("excel"); break;
            case "microsoft powerpoint": Add("powerpnt"); break;
            case "microsoft outlook": Add("outlook"); Add("olk"); break;
            case "microsoft teams": Add("ms-teams"); Add("teams"); break;
            case "windows terminal": Add("wt"); break;
            case "whatsapp": Add("whatsapp"); break;
            case "spotify": Add("spotify"); break;
            case "discord": Add("discord"); break;
            case "telegram": Add("telegram"); break;
        }
        return [.. set];
    }

    private static HashSet<string> ExpandProcessAliases(string normRaw, string normCan)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { normRaw, normCan };
        foreach (string exe in ExpandExeCandidates(normRaw, normCan))
        {
            set.Add(PrivacyAppPolicy.NormalizeProcessName(exe));
        }
        return set;
    }

    private static bool TryNormalizeHttpUrl(string raw, out string normalized, out string host)
    {
        normalized = string.Empty;
        host = string.Empty;
        string s = (raw ?? string.Empty).Trim();
        if (s.Length == 0 || s.Contains('\0') || s.Any(char.IsControl) || s.Any(char.IsWhiteSpace))
        {
            return false;
        }
        if (!s.Contains("://", StringComparison.Ordinal))
        {
            if (s.Contains(':')) return false; // Reject non-HTTP schemes like javascript:, file:, ms-settings:.
            s = "https://" + s;
        }
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host)) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
        if (PrivacyRedactor.ContainsSecret(s) || PrivacyRedactor.ContainsSecret(uri.AbsoluteUri)) return false;
        normalized = uri.AbsoluteUri;
        host = uri.Host.ToLowerInvariant();
        return true;
    }

    private static string GetJsonString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? (el.GetString() ?? string.Empty) : string.Empty;

    private static int ClampPort(int port) => Math.Clamp(port, 1024, 65535);

    private static bool SafeHasExited(Process p)
    {
        try { return p.HasExited; }
        catch { return true; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cdp.Dispose();
    }
}
