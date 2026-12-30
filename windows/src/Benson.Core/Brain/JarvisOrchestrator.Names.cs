using System.Diagnostics;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Audio;
using Benson.Core.Browser;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>Going somewhere by a name, before a model is asked: a window that is open, or the one real thing that sounds like what was heard.</summary>
public sealed partial class JarvisOrchestrator
{
    /// <summary>How often each site was opened. Tests and runs that nobody goes on with keep nothing.</summary>
    public OpenedSites OpenedSites { get; set; } = new(null);

    /// <summary>What came close to a name that is nothing, for the model that takes over.</summary>
    private string? _nameNote;

    /// <summary>What is open, front to back, without what is hidden from Benson.</summary>
    internal WindowsNow WindowsNow()
    {
        var excluded = _state.ExcludedAppNameSet();
        return new([.. _ax.SwitchableWindows().Where(w => !IsHidden(w, excluded))], _ax.GetFrontmostApp()) { Seen = _seenInFront };
    }

    /// <summary>The pages and windows that were in front, for a name that two of them go by.</summary>
    private readonly SeenInFront _seenInFront = new();

    /// <summary>The same with the tabs of the browser in front, for the words that are still being said.</summary>
    internal WindowsNow WindowsAndTabsNow()
    {
        var now = WindowsNow();
        NoteFront(now);
        return now with { Tabs = [.. TabsInFront(now, _state.ExcludedAppNameSet()).Tabs.Select(static t => t.Tab)] };
    }

    /// <summary>The page in the browser can be another one since it came to the front.</summary>
    private void NoteFront(WindowsNow now)
    {
        if (now.Open.FirstOrDefault(w => w.App.Pid == now.Front.Pid) is { } window) _seenInFront.Note(now.IsBrowserInFront, window.Title);
    }

    private (AccessibilitySnapshot? Snapshot, List<(BrowserTab Tab, AXNodeSnapshot Node)> Tabs) TabsInFront(WindowsNow now, IReadOnlySet<string> excluded)
    {
        if (!now.IsBrowserInFront || now.Open.FirstOrDefault(w => w.App.Pid == now.Front.Pid) is not { } window) return (null, []);
        var snapshot = _ax.CaptureFrontmostSnapshot(240, ControlDepth, excluded);
        // A page can have tabs of its own.
        return (snapshot, [.. snapshot.Nodes.Where(n => TargetResolver.IsTab(n.Role) && n.Title.Length > 0 && snapshot.PageFrame?.Contains(n.Center) != true)
            .Select(n => (new BrowserTab(n.Title, n.IsSelected ?? window.Title.StartsWith(n.Title, StringComparison.Ordinal)), n))]);
    }

    private List<NamedThing> KnownNames(IReadOnlySet<string> excluded) =>
        [.. MiniApps?.Named ?? [], .. NameCatalog.Apps(_tools.InstalledAppNames(), excluded, _state.EnablePrivacyShield), .. NameCatalog.Sites(OpenedSites.All())];

    // ---------------- switching to a window that is open ----------------

    /// <summary>Whether the window is there now. Nothing that needs a question is done here.</summary>
    private async Task<bool> BringForwardAsync(OpenWindow window, IReadOnlySet<string> excluded, CancellationToken ct)
    {
        if (SafetyGate.EvaluateRisk(new ActionStep { Op = "focus_window", Target = window.Title }, excludedAppNames: excluded, privacyShieldEnabled: _state.EnablePrivacyShield) is not null ||
            !await ComeForwardAsync(window.App, ct).ConfigureAwait(false)) return false;
        lock (_lock) _unsent.OpenedApp();
        _vision.InvalidateBuffer();
        return true;
    }

    /// <summary>
    /// "Switch back to Claude", at the start of <paramref name="command"/> or all of it: brings the open window forward that
    /// goes by that name, or that clearly sounds like it. There is none when no window does, or when it is not the kind that
    /// is asked for. It may also be wanted later ("after I have sent this"): then nothing moves, and the note tells the model
    /// of the window.
    /// </summary>
    private async Task<(WindowMatch? There, string? Note)> SwitchWindowAsync(string command, IReadOnlySet<string> excluded, CancellationToken ct, Func<WindowMatch, bool>? only = null)
    {
        if (!WindowSwitch.Begins(command)) return default;
        long began = Stopwatch.GetTimestamp();
        var now = WindowsNow();
        var (open, front) = now;
        var match = WindowSwitch.Window(command, open, front.Pid, isOver: true) ?? WindowSwitch.Closest(command, open, front.Pid, KnownNames(excluded));
        if (match is null || only?.Invoke(match) == false) return default;
        string app = match.Window.App.AppName;
        if (match.Next == AfterSwitch.Unclear)
        {
            _state.AppendLog($"An open window of {app} goes by that name, the model decides when it is wanted");
            return (null, WindowSwitch.Note(match));
        }
        if (!match.IsApp && now.IsBrowserInFront)
        {
            var (snapshot, tabs) = TabsInFront(now, excluded);
            if (WindowSwitch.Tab(command, match, [.. tabs.Select(static t => t.Tab)], _seenInFront) is { } at &&
                await OpenedAsync(new(match.Name, NamePlace.OnScreen, new(NamedTargetKind.Element, string.Empty, tabs[at].Node.Id)), snapshot!, excluded, ct).ConfigureAwait(false))
            {
                _vision.InvalidateBuffer();
                _state.AppendLog($"Went to a tab of {front.AppName} by its name, which a window of {app} has too ({Stopwatch.GetElapsedTime(began).TotalMilliseconds:0} ms)");
                return (match with { Window = open.First(w => w.App.Pid == front.Pid) }, null);
            }
        }
        if (!await BringForwardAsync(match.Window, excluded, ct).ConfigureAwait(false)) return default;
        _state.AppendLog($"Switched to a window of {app} by its name ({Stopwatch.GetElapsedTime(began).TotalMilliseconds:0} ms)");
        return (match, null);
    }

    /// <summary>"Switch back to Claude", which runs in a terminal window, when that is all that was said.</summary>
    private async Task<bool> SwitchedToWindowAsync(string command, IReadOnlySet<string> excluded, CancellationToken ct)
    {
        if (!WindowSwitch.Begins(command)) return false;
        (SpeculativeTarget Target, DateTimeOffset Timestamp, Task<PreOpened?> Task)? opened;
        lock (_lock) opened = _lastSpeculativePreOpen;
        string? name;
        if (opened is { } before && (DateTimeOffset.UtcNow - before.Timestamp).TotalSeconds < 12)
        {
            // It came forward while the user was still talking. Looked for again, the next one of that name would come.
            if (before.Target.Kind != SpeculativeTargetKind.Window || !WindowSwitch.IsAll(command, before.Target.Value) || await before.Task.WaitAsync(ct).ConfigureAwait(false) is null) return false;
            name = before.Target.Value;
        }
        else name = (await SwitchWindowAsync(command, excluded, ct, static m => m is { IsAll: true, IsApp: false }).ConfigureAwait(false)).There?.Name;
        if (name is null) return false;
        lock (_lock) _lastSpeculativePreOpen = null;
        RecordTier0(command, $"focus_window {name}", new() { Op = "focus_window", Target = name });
        return true;
    }

    // ---------------- a name that was heard wrong ----------------

    /// <summary>Names in a longer command that are no site or app, compared with what is open. There are nearly always none, and nothing is read then.</summary>
    private string? MisheardNote(string command)
    {
        if (SpokenPlaces.UnsettledNames(command) is not { Count: > 0 } names) return null;
        var open = NameCatalog.Windows(WindowsNow().Open);
        var found = names.Select(n => (Name: n, Closest: SpokenPlaces.Closest(n, open))).Where(static f => f.Closest.Count > 0).ToList();
        if (found.Count == 0) return null;
        _state.AppendLog($"Names that are no app or site: {found.Count}, the model gets what is open and sounds like them");
        return string.Join('\n', found.Select(static f => SpokenPlaces.MisheardNote(f.Name, f.Closest)));
    }

    /// <summary>
    /// "Open critter" with Krita installed, "go to Canvero Works" with a link to github.com/kenveroworks on screen: opens the
    /// one real thing that clearly sounds like it. With no clear winner the closest ones go to the model.
    /// </summary>
    /// <param name="request">The command without what only leads into it.</param>
    private async Task<bool> OpenedClosestNameAsync(string heard, string command, string request, IReadOnlySet<string> excluded, CancellationToken ct)
    {
        long began = Stopwatch.GetTimestamp();
        bool withArticle = new[] { " the ", " my ", " a ", " an " }.Any(a => request.Contains(a + heard, StringComparison.OrdinalIgnoreCase));
        var snapshot = _ax.CaptureFrontmostSnapshot(240, ControlDepth, excluded);
        // "Go to Claude", which runs in a terminal window. A page is found by its tab.
        List<OpenWindow> windows = [];
        if (WindowSwitch.GoesThere(request))
        {
            var (open, front) = WindowsNow();
            windows = [.. open.Where(w => w.App.Pid != front.Pid && !NameCatalog.IsBrowser(w))];
        }
        var verdict = NameMatcher.Match(heard, [.. NameCatalog.OnScreen(snapshot.Nodes), .. NameCatalog.Windows(windows), .. KnownNames(excluded)], withArticle);
        double ms = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
        if (verdict.One is not { } thing)
        {
            if (verdict.Closest.Count == 0) return false;
            lock (_lock) _nameNote = NameCatalog.NotFound(heard, verdict.Closest);
            _state.AppendLog($"No clear match for \"{heard}\" ({ms:0} ms): the model gets {verdict.Closest.Count} close names");
            return false;
        }
        if (!await OpenedAsync(thing, snapshot, excluded, ct).ConfigureAwait(false))
        {
            lock (_lock) _nameNote = NameCatalog.NotFound(heard, [thing]);
            return false;
        }
        string called = NameCatalog.List([thing]);
        _state.AppendLog($"Heard \"{heard}\": opened the closest name, {called} ({ms:0} ms)");
        _vision.InvalidateBuffer();
        RecordTier0(command, $"opened {called}, the closest name to \"{heard}\"", thing.Target.Kind switch
        {
            NamedTargetKind.Site => new() { Op = "open_url", Url = thing.Target.Value },
            NamedTargetKind.App => new() { Op = "open_app", Target = BrowserUrlHelpers.CanonicalAppName(thing.Target.Value) },
            NamedTargetKind.MiniApp => new() { Op = "mini_app", Label = thing.Name },
            NamedTargetKind.Window => new() { Op = "focus_window", Target = thing.Name },
            _ => snapshot.Nodes.FirstOrDefault(n => n.Id == thing.Target.Id) is { } node ? new ActionStep { Op = "press", Label = node.Title, Role = node.Role } : null
        });
        return true;
    }

    /// <summary>Opens one matched thing if no rule asks for a confirmation first. Otherwise, and when it did not work, the model takes over.</summary>
    private async Task<bool> OpenedAsync(NamedThing thing, AccessibilitySnapshot snapshot, IReadOnlySet<string> excluded, CancellationToken ct)
    {
        var front = _ax.GetFrontmostApp();
        bool IsAllowed(ActionStep step)
        {
            var (tainted, allowed) = SnapshotWebTaint();
            return SafetyGate.EvaluateRisk(step, front.AppName, front.ProcessName, excludedAppNames: excluded, webTainted: tainted, allowedWebHosts: allowed,
                frontmostPid: front.Pid, privacyShieldEnabled: _state.EnablePrivacyShield) is null;
        }
        switch (thing.Target.Kind)
        {
            case NamedTargetKind.Element when snapshot.Nodes.FirstOrDefault(n => n.Id == thing.Target.Id) is { } node:
                if (_ax.HitTestElement(node.Center) is { } there && IsAppProtectedOrPrivacyBlocked(there.AppName, there.ProcessName, there.Pid, excluded)) return false;
                return await ClickIfHarmlessAsync(node.Title, node.Title, node.Center, excluded, ct).ConfigureAwait(false) is { Ok: true } pressed && !PressCheck.IsUncertain(pressed.Output);
            case NamedTargetKind.Window:
                return WindowsNow().Open.FirstOrDefault(w => NameCatalog.Windows([w]).Exists(n => n.Target == thing.Target)) is { } window &&
                    await BringForwardAsync(window, excluded, ct).ConfigureAwait(false);
            case NamedTargetKind.MiniApp:
                if (MiniApps?.Find(thing.Target.Value) is not { } own) return false;
                MiniApps.Show(own);
                return true;
            case NamedTargetKind.App:
                string app = BrowserUrlHelpers.CanonicalAppName(thing.Target.Value);
                if (IsAppProtectedOrPrivacyBlocked(app, app, 0, excluded) || !IsAllowed(new ActionStep { Op = "open_app", Target = app })) return false;
                return (await _tools.OpenAppAsync(thing.Target.Value, excluded, ct).ConfigureAwait(false)).Ok;
            case NamedTargetKind.Site:
                // Named by the user, as with "open YouTube": asked for before the guard looks.
                lock (_lock) _allowedWebHosts.Add(NameCatalog.HostOf(thing.Target.Value));
                if (!IsAllowed(new ActionStep { Op = "open_url", Url = thing.Target.Value })) return false;
                lock (_lock) _sessionWebTainted = true;
                WillOpenPage();
                return (await OpenPageAsync(thing.Target.Value, ct).ConfigureAwait(false)).Ok;
            default:
                return false;
        }
    }

    /// <summary>Clicks where a name was found, unless one of the names there needs a question first. Null when nothing was clicked.</summary>
    private async Task<SingleExecResult?> ClickIfHarmlessAsync(string said, string? found, PointD at, IReadOnlySet<string> excluded, CancellationToken ct)
    {
        var there = _ax.HitTestElement(at);
        var front = _ax.GetFrontmostApp();
        var (tainted, allowed) = SnapshotWebTaint();
        foreach (string? name in new[] { said, found, there?.Title })
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (SafetyGate.EvaluateRisk(
                new ActionStep { Op = "click", X = at.X, Y = at.Y, Label = name },
                front.AppName,
                front.ProcessName,
                name,
                there?.AppName ?? string.Empty,
                there?.ProcessName ?? string.Empty,
                excluded,
                webTainted: tainted,
                allowedWebHosts: allowed,
                frontmostPid: front.Pid,
                targetPid: there?.Pid ?? 0,
                privacyShieldEnabled: _state.EnablePrivacyShield,
                outbound: SnapshotOutboundContext(front, null)) is not null) return null;
        }
        return await ClickLogicalAsync(at, false, false, _state.BackgroundModeEnabled, ct).ConfigureAwait(false);
    }

    /// <summary>Opens a page for the user's own words, in a tab that shows it already if there is one.</summary>
    private async Task<(bool Ok, string Detail, bool ReusedTab)> OpenPageAsync(string url, CancellationToken ct)
    {
        var opened = await _tools.OpenUrlAsync(url, !_state.BackgroundModeEnabled, allowTabReuse: true, _state.EnableBrowserCdp ? _state.CdpPort : null, ct).ConfigureAwait(false);
        if (opened.Ok) OpenedSites.Record(url, isHidden: SensitiveSites.Match(SensitiveSites.HostOfUrl(url), SensitiveSiteGuard.Shared.UserSites) is not null);
        return opened;
    }
}
