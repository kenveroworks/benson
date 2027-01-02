using System.Diagnostics;
using System.Text;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Linux.Platform.Apps;
using Benson.Linux.Platform.DBus;
using Benson.Linux.Platform.X11;
using Tmds.DBus.Protocol;

namespace Benson.Linux.Platform.AtSpi;

/// <summary>
/// Reads and drives app controls through AT-SPI, the Linux accessibility bus that GTK, Qt, Chromium,
/// Electron, Firefox and LibreOffice publish to. On X11 the frontmost window comes from the window
/// manager (EWMH); on Wayland it comes from the AT-SPI "active" state.
/// </summary>
internal sealed partial class LinuxAccessibilityEngine : IAccessibilityEngine, IDisposable
{
    private const int MaxChildrenPerNode = 60;

    private readonly LinuxSession _session;
    private readonly X11Desktop? _desktop;
    private readonly Func<IReadOnlyList<DesktopEntry>> _entries;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private AtspiClient? _atspi;
    private long _lastConnectAttemptMs = -100_000;
    private readonly Dictionary<int, (AtspiRef Ref, AXNodeSnapshot Snapshot)> _cache = new();
    private HashSet<string> _excludedApps = new(StringComparer.OrdinalIgnoreCase);
    private (long At, RunningAppInfo App, string Title, AtspiRef? Frame)? _frontCache;
    private (long At, (AtspiRef? Ref, string Role, RectD? Rect, bool Password, bool Editable) Focus)? _focusCache;
    private (long At, List<(string Title, RunningAppInfo App, RectD Frame)> Windows)? _windowsCache;
    /// <summary>The number field that Benson went into last.</summary>
    private AtspiRef? _numberField;
    private bool _disposed;

    public LinuxAccessibilityEngine(LinuxSession session, X11Desktop? desktop, Func<IReadOnlyList<DesktopEntry>> entries)
    {
        _session = session;
        _desktop = desktop;
        _entries = entries;
    }

    /// <summary>When true, Benson turns on the bus flag that makes browsers publish their accessibility trees.</summary>
    public bool EnableToolkitAccessibility { get; set; } = true;

    public bool HasPermission => GetClient(waitMs: 0) is not null;

    public string BackendDescription => _desktop is not null ? "AT-SPI + EWMH" : "AT-SPI";

    public void UpdateExcludedApps(IReadOnlySet<string> excluded)
    {
        lock (_lock) _excludedApps = new HashSet<string>(excluded ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);
    }

    private HashSet<string> Excluded()
    {
        lock (_lock) return _excludedApps;
    }

    /// <summary>
    /// The connection to the accessibility bus. When another thread is just making it, that is waited for: right after the
    /// start several things ask at once, and without it the first look would see no controls.
    /// </summary>
    private AtspiClient? GetClient(int waitMs = 2_000)
    {
        if (_disposed) return null;
        if (_atspi is { } known) return known;
        if (!_connectGate.Wait(waitMs)) return null;
        AtspiClient? c = _atspi;
        try
        {
            long now = Environment.TickCount64;
            if (c is not null || _disposed || now - Interlocked.Read(ref _lastConnectAttemptMs) < 10_000) return c;
            Interlocked.Exchange(ref _lastConnectAttemptMs, now);
            c = Run(() => AtspiClient.ConnectAsync(EnableToolkitAccessibility), TimeSpan.FromSeconds(5));
            if (c is not null && !_session.IsWayland && _desktop is { } desktop) c.Places = new Gtk4Places(w => w != 0 && desktop.IsViewable(w) && desktop.Connection.GetWindowWithoutShadow(w) is { } at ? new PointD(at.X, at.Y) : null);
            _atspi = c;
            return c;
        }
        catch
        {
            return null;
        }
        finally
        {
            _connectGate.Release();
        }
    }

    /// <summary>Runs async AT-SPI work from the synchronous engine interface without capturing the caller's context.</summary>
    private static T? Run<T>(Func<Task<T>> work, TimeSpan timeout)
    {
        try
        {
            return Task.Run(work).WaitAsync(timeout).GetAwaiter().GetResult();
        }
        catch
        {
            return default;
        }
    }

    // ---------------- frontmost app ----------------

    public RunningAppInfo GetFrontmostApp()
    {
        var front = ResolveFront();
        return front.App;
    }

    private (RunningAppInfo App, string Title, AtspiRef? Frame) ResolveFront()
    {
        long now = Environment.TickCount64;
        lock (_lock)
        {
            if (_frontCache is { } fc && now - fc.At < 200) return (fc.App, fc.Title, fc.Frame);
        }

        (RunningAppInfo App, string Title, AtspiRef? Frame) result;
        if (_desktop is not null)
        {
            result = ResolveFrontX11();
        }
        else
        {
            result = Run(ResolveFrontAtspiAsync, TimeSpan.FromSeconds(2));
            if (result.App is null) result = (new RunningAppInfo(0, string.Empty, string.Empty), string.Empty, null);
        }

        lock (_lock) _frontCache = (now, result.App, result.Title, result.Frame);
        return result;
    }

    private (RunningAppInfo, string, AtspiRef?) ResolveFrontX11()
    {
        try
        {
            nuint win = _desktop!.DialogOver(_desktop.ActiveWindow());
            var info = _desktop.Describe(win);
            if (info is null) return (new RunningAppInfo(0, string.Empty, string.Empty), string.Empty, null);
            string proc = AppIdentity.ProcessName(info.Pid);
            string name = AppIdentity.FriendlyName(info.WmInstance, info.WmClass, proc, SafeEntries());
            return (new RunningAppInfo(info.Pid, name, proc.Length > 0 ? proc : info.WmInstance, (IntPtr)(long)win), info.Title, null);
        }
        catch
        {
            return (new RunningAppInfo(0, string.Empty, string.Empty), string.Empty, null);
        }
    }

    /// <summary>
    /// The file dialog of the desktop belongs to another program than the window it lies over, and window managers can leave
    /// the keyboard with that window. It takes no keys as long as the dialog is open.
    /// </summary>
    private void GiveDialogTheKeyboard()
    {
        if (_desktop is null) return;
        nuint active = _desktop.ActiveWindow(), dialog = _desktop.DialogOver(active);
        if (dialog == active) return;
        _withoutKeyboard = _withoutKeyboard.Dialog == dialog ? (dialog, _withoutKeyboard.Asked + 1) : (dialog, 1);
        if (_withoutKeyboard.Asked <= MostAsked) _desktop.Activate(dialog);
    }

    private const int MostAsked = 3;
    private (nuint Dialog, int Asked) _withoutKeyboard;

    private async Task<(RunningAppInfo, string, AtspiRef?)> ResolveFrontAtspiAsync()
    {
        var client = GetClient();
        if (client is null) return (new RunningAppInfo(0, string.Empty, string.Empty), string.Empty, null);
        var apps = await client.GetChildrenAsync(AtspiRef.Desktop).ConfigureAwait(false);
        foreach (var app in apps)
        {
            var frames = await client.GetChildrenAsync(app).ConfigureAwait(false);
            foreach (var frame in frames.Take(12))
            {
                ulong st = await client.GetStatesAsync(frame).ConfigureAwait(false);
                if (!AtspiState.Has(st, AtspiState.Active)) continue;
                int pid = await client.GetProcessIdAsync(app.Bus).ConfigureAwait(false);
                string title = await client.GetNameAsync(frame).ConfigureAwait(false);
                string appName = await client.GetNameAsync(app).ConfigureAwait(false);
                string proc = AppIdentity.ProcessName(pid);
                string friendly = AppIdentity.FriendlyName(appName, appName, proc, SafeEntries());
                return (new RunningAppInfo(pid, friendly, proc.Length > 0 ? proc : appName), title, frame);
            }
        }
        return (new RunningAppInfo(0, string.Empty, string.Empty), string.Empty, null);
    }

    private IReadOnlyList<DesktopEntry> SafeEntries()
    {
        try { return _entries(); }
        catch { return Array.Empty<DesktopEntry>(); }
    }

    public string FocusedWindowHint(int pid)
    {
        var front = ResolveFront();
        if (pid <= 0 || front.App.Pid == pid) return front.Title;
        return string.Empty;
    }

    private bool IsBlocked(RunningAppInfo app, string title)
    {
        var excluded = Excluded();
        return PrivacyAppPolicy.IsSystemSecurityOrSelf(app.ProcessName, app.Pid) ||
               PrivacyAppPolicy.IsPrivacyBlocked(app.AppName, app.ProcessName, excluded) ||
               (!string.IsNullOrEmpty(title) && PrivacyAppPolicy.IsPrivacyBlocked(title, app.ProcessName, excluded));
    }

    /// <summary>The AT-SPI frame for the frontmost window: same process, active state, then matching title.</summary>
    private async Task<AtspiRef?> FindFrontFrameAsync(AtspiClient client, RunningAppInfo app, string title)
    {
        var front = ResolveFront();
        if (front.Frame is { } known) return known;
        if (app.Pid <= 0) return null;

        var apps = await client.GetChildrenAsync(AtspiRef.Desktop).ConfigureAwait(false);
        var candidates = new List<AtspiRef>();
        foreach (var a in apps)
        {
            int pid = await client.GetProcessIdAsync(a.Bus).ConfigureAwait(false);
            if (pid == app.Pid) candidates.Add(a);
        }
        AtspiRef? byTitle = null, firstShowing = null;
        foreach (var a in candidates)
        {
            var frames = await client.GetChildrenAsync(a).ConfigureAwait(false);
            if (await client.GetToolkitAsync(a).ConfigureAwait(false) == Gtk4)
            {
                if (await FindGtk4FrameAsync(client, frames, app, title).ConfigureAwait(false) is { } its) return its;
                continue;
            }
            foreach (var f in frames.Take(20))
            {
                ulong st = await client.GetStatesAsync(f).ConfigureAwait(false);
                if (AtspiState.Has(st, AtspiState.Active)) return f;
                if (!AtspiState.Has(st, AtspiState.Showing)) continue;
                firstShowing ??= f;
                if (byTitle is null && title.Length > 0)
                {
                    string name = await client.GetNameAsync(f).ConfigureAwait(false);
                    if (name.Length > 0 && (title.Contains(name, StringComparison.Ordinal) || name.Contains(title, StringComparison.Ordinal)))
                        byTitle = f;
                }
            }
        }
        return byTitle ?? firstShowing;
    }

    /// <summary>
    /// The window of a GTK 4 app that is in use. Not every dialog of theirs says that it is, and some have no title. Then it
    /// is the one that is as large as the window on screen. Where that is also tells where all of its parts are.
    /// </summary>
    private async Task<AtspiRef?> FindGtk4FrameAsync(AtspiClient client, List<AtspiRef> frames, RunningAppInfo app, string title)
    {
        nuint window = (nuint)(long)app.MainWindowHandle;
        var onScreen = window == 0 ? null : _desktop?.Connection.GetWindowWithoutShadow(window);
        var known = await Task.WhenAll(frames.Take(20).Select(async f =>
        {
            var (states, told, name) = (client.GetStatesAsync(f), client.GetExtentsAsync(f, 1), client.GetNameAsync(f));
            ulong st = await states.ConfigureAwait(false);
            int scale = await told.ConfigureAwait(false) is { } size && onScreen is { } there ? Gtk4Places.ScaleOf(size, there) : 0;
            bool isTitle = title.Length > 0 && await name.ConfigureAwait(false) == title;
            return (Frame: f, Scale: scale, Likely: !AtspiState.Has(st, AtspiState.Showing) ? 0 : 1 + (isTitle ? 1 : 0) + (scale > 0 ? 2 : 0) + (AtspiState.Has(st, AtspiState.Active) ? 4 : 0));
        })).ConfigureAwait(false);
        var front = known.MaxBy(k => k.Likely);
        if (front.Likely == 0) return null;
        if (window != 0) client.Places?.PutFront(front.Frame, new Gtk4Places.Home(window, 0, 0, Math.Max(1, front.Scale)));
        return front.Frame;
    }

    // ---------------- snapshot ----------------

    // How deep to look is not the caller's to say: web pages start where other windows end. Time is what limits a reading.
    public AccessibilitySnapshot CaptureFrontmostSnapshot(int maxElements = 90, int maxDepth = 9, IReadOnlySet<string>? excludedAppNames = null) =>
        Capture(maxElements, excludedAppNames, last: null);

    private AccessibilitySnapshot Capture(int maxElements, IReadOnlySet<string>? excludedAppNames, AccessibilitySnapshot? last)
    {
        int cap = Math.Clamp(maxElements, 1, ControlList.Most);
        GiveDialogTheKeyboard();
        var (app, title, _) = ResolveFront();
        RectD? windowFrame = null;
        if (_desktop is not null && app.MainWindowHandle != IntPtr.Zero)
            windowFrame = _desktop.Connection.GetWindowFrameRect((nuint)(long)app.MainWindowHandle);

        var excluded = excludedAppNames is not null ? new HashSet<string>(excludedAppNames, StringComparer.OrdinalIgnoreCase) : Excluded();
        if (app.Pid <= 0)
            return Publish(new AccessibilitySnapshot(app.Pid, app.AppName, app.ProcessName, title, windowFrame, [], [], false, false), new());

        if (PrivacyAppPolicy.IsSystemSecurityOrSelf(app.ProcessName, app.Pid) ||
            PrivacyAppPolicy.IsPrivacyBlocked(app.AppName, app.ProcessName, excluded) ||
            (!string.IsNullOrEmpty(title) && PrivacyAppPolicy.IsPrivacyBlocked(title, app.ProcessName, excluded)))
        {
            return Publish(new AccessibilitySnapshot(app.Pid, app.AppName, app.ProcessName, string.Empty, windowFrame, [], [], IsPrivacyBlocked: true), new());
        }

        var client = GetClient();
        if (client is null)
            return Publish(new AccessibilitySnapshot(app.Pid, app.AppName, app.ProcessName, title, windowFrame, [], [], false, false), new());

        var result = Run(() => BuildSnapshotAsync(client, app, title, windowFrame, cap, last), TimeSpan.FromMilliseconds(3000));
        if (result.Snapshot is null)
            return Publish(new AccessibilitySnapshot(app.Pid, app.AppName, app.ProcessName, title, windowFrame, [], []) { IsIncomplete = true }, new());
        return Publish(result.Snapshot, result.Cache ?? new());
    }

    private static bool IsUsable(AtspiNode n) => n.Is(AtspiState.Enabled) || n.Is(AtspiState.Sensitive) || n.IsDrawn;

    private AccessibilitySnapshot Publish(AccessibilitySnapshot snap, Dictionary<int, (AtspiRef, AXNodeSnapshot)> cache)
    {
        lock (_lock)
        {
            _cache.Clear();
            foreach (var kv in cache) _cache[kv.Key] = kv.Value;
        }
        return snap;
    }

    private async Task<(AccessibilitySnapshot? Snapshot, Dictionary<int, (AtspiRef, AXNodeSnapshot)>? Cache)> BuildSnapshotAsync(
        AtspiClient client, RunningAppInfo app, string title, RectD? windowFrame, int cap, AccessibilitySnapshot? last)
    {
        long began = Environment.TickCount64;
        if (await ReadFrontWindowAsync(client, app, title, windowFrame, readSheets: last?.Grid is null).ConfigureAwait(false) is not { } read)
            return (new AccessibilitySnapshot(app.Pid, app.AppName, app.ProcessName, title, windowFrame, [], [], false, false), new());
        var (reading, reader) = read;
        var visited = reading.Nodes;
        bool screenCoords = !_session.IsWayland;

        // Candidates: listed roles with a name or input role, skipping the window itself.
        var candidates = new List<(AtspiNode Node, AtspiRoleInfo Info, bool Sensitive)>();
        var passwordNodes = new List<AtspiNode>();
        foreach (var n in visited)
        {
            if (n.Depth == 0 || n.IsPopover) continue;
            bool editable = AtspiState.Has(n.States, AtspiState.Editable);
            if (AtspiRoles.IsPasswordRole(n.RoleName))
            {
                passwordNodes.Add(n);
                continue;
            }
            var info = AtspiRoles.Classify(n.RoleName, editable);
            if (info.Kind is AtspiRoleKind.Container or AtspiRoleKind.Ignored)
            {
                if (!(info.Role == "Document" && info.IsTextInput)) continue;
            }
            if (!AtspiState.Has(n.States, AtspiState.Showing)) continue;
            bool sensitive = SensitiveFields.Hides(info.Role, n.Name);
            if (info.Kind == AtspiRoleKind.ContentLeaf && (n.Name.Trim().Length < 2 || n.Name.Length > 80 || AtspiWindowReader.IsSaidAround(n))) continue;
            if (info.Kind == AtspiRoleKind.Interactive && n.Name.Trim().Length == 0 && !info.IsTextInput && n.Says is null && info.Role is not ("CheckBox" or "Switch" or "RadioButton")) continue;
            if (sensitive && info.IsTextInput) passwordNodes.Add(n);
            candidates.Add((n, info, sensitive));
        }

        // Interactive first, then content, in tree order; more than are listed, since some are off screen or go later. Words
        // are in the picture anyway, so they only get what room the controls leave.
        var ordered = candidates.Where(c => c.Info.Kind == AtspiRoleKind.Interactive || c.Info.Role == "Document").ToList();
        ordered.AddRange(candidates.Where(c => c.Info.Kind == AtspiRoleKind.ContentLeaf).Take(ControlList.Lines * 2 - ordered.Count));

        await reader.BoxesAsync(ordered.Select(c => c.Node).Concat(reading.Dialogs).Concat(reading.OpenOver).Concat(ordered.SelectMany(c => reader.ScrollsIn(c.Node)))
            .Concat(ordered.Select(c => c.Node.Parent).OfType<AtspiNode>().Where(p => p.RoleName == "menu bar")).Distinct().ToList()).ConfigureAwait(false);
        var hidden = reader.CutToWhatShows([.. ordered.Select(c => c.Node)]);
        ordered.RemoveAll(c => hidden.Contains(c.Node));
        AtspiWindowReader.CutToTheLineAbove([.. ordered.Select(c => c.Node)]);
        AtspiWindowReader.NameArrows(ordered.Select(c => c.Node));
        var shownTwice = AtspiWindowReader.ShownTwice(ordered.Select(c => c.Node));
        shownTwice.UnionWith(AtspiWindowReader.UnseenMenuBar(ordered.Select(c => c.Node)));
        ordered = [.. ordered.Where(c => !shownTwice.Contains(c.Node)).Select(c => c.Node.RoleName == AtspiRoles.MenuButton ? c with { Info = AtspiRoles.Classify(c.Node.RoleName, editable: false) } : c)];
        // A window with nothing in it that the user could use is no menu or dialog, whatever it calls itself.
        var openOver = reading.OpenOver.Where(w => w.Box is { Width: > 0, Height: > 0 } && (w.IsListOfPage || ordered.Exists(c => c.Node.Layer == w.Layer))).ToList();

        var openMenus = AtspiWindowReader.OpenMenus(ordered.Select(c => c.Node));
        var blocking = AtspiWindowReader.Blocking(reading.Dialogs);

        // The chosen option of a closed drop-down is what the drop-down says, not a control of its own.
        var chosen = new Dictionary<AtspiNode, string>();
        foreach (var combo in ordered.Where(c => c.Info.Role == "ComboBox" && c.Node.Box is not null).Select(c => c.Node).ToList())
        {
            foreach (var option in ordered.Where(c => (c.Info.Role == "MenuItem" || (c.Info.Role == "ListItem" && c.Node.IsIn(combo))) && c.Node.Layer == combo.Layer && c.Node.Box is { } b && combo.Box!.Value.InsetBy(-2, -2).Contains(b.Center) && b.Height <= combo.Box.Value.Height + 4).ToList())
            {
                if (option.Node.Is(AtspiState.Selected) || !chosen.ContainsKey(combo)) chosen[combo] = option.Node.Name;
                ordered.Remove(option);
            }
        }

        var secureRects = new List<RectD>();
        var passwordExtents = await Task.WhenAll(passwordNodes.Take(12).Select(p => client.GetExtentsAsync(p.Ref, screenCoords ? 0u : 1u))).ConfigureAwait(false);
        foreach (var pr in passwordExtents)
        {
            if (pr is { Width: >= 4, Height: >= 4 } r)
                secureRects.Add(OffsetIfWindowRelative(r, windowFrame, screenCoords));
        }

        var found = new List<(AtspiNode Node, AtspiRoleInfo Info, bool Sensitive, RectD At, bool IsCovered, bool InPopup)>(ordered.Count);
        var cache = new Dictionary<int, (AtspiRef, AXNodeSnapshot)>();
        var calls = new Dictionary<string, string>(StringComparer.Ordinal);
        int nextId = 1;
        List<(int Index, AtspiNode Node)> textReads = [], toggles = [];
        foreach (var (n, info, sensitive) in ordered)
        {
            if (n.Box is not { Width: >= 4, Height: >= 4 } raw) continue;
            var r = OffsetIfWindowRelative(raw, windowFrame, screenCoords);
            // A list can hang out of the window that it has opened over. What is outside of its own has been scrolled away.
            if (openOver.Find(w => w.Layer == n.Layer && w.Layer > 0) is { } own ? !own.Box!.Value.InsetBy(-4, -4).Contains(raw.Center) : windowFrame is { } wf && !wf.InsetBy(-4, -4).Intersects(r)) continue;
            if (r.Width > 6000 || r.Height > 6000) continue;

            bool isCovered = n.Covered || openOver.Exists(w => w.Layer > n.Layer && w.Box!.Value.Contains(raw.Center)) || openMenus.Exists(m => m.At.Contains(raw.Center) && !n.IsIn(m.Menu));
            // Some windows are published twice, and so is everything in them. The copy on top is the one that counts.
            int twin = found.FindIndex(o => o.Info.Role == info.Role && Math.Abs(o.At.X - r.X) + Math.Abs(o.At.Y - r.Y) <= 6 && Math.Abs(o.At.Width - r.Width) + Math.Abs(o.At.Height - r.Height) <= 8 && o.Node.Name == n.Name);
            if (twin >= 0)
            {
                if (found[twin].IsCovered && !isCovered) found[twin] = found[twin] with { IsCovered = false, InPopup = n.InPopup };
                continue;
            }
            // The same command above the page and in the side bar: one button stands for both.
            if (n.Around("tool bar") is { } bar && found.Exists(o => o.Node.Name == n.Name && o.Node.RoleName == n.RoleName && !o.IsCovered && IsUsable(o.Node) == IsUsable(n) && o.Node.Around("tool bar") is { } other && other != bar)) continue;
            found.Add((n, info, sensitive, r, isCovered, n.InPopup));
        }
        int controls = found.Count(f => f.Info.Kind != AtspiRoleKind.ContentLeaf);
        if (found.Count > ControlList.Lines) found.RemoveRange(Math.Max(ControlList.Lines, controls), found.Count - Math.Max(ControlList.Lines, controls));

        var nodes = new List<AXNodeSnapshot>(Math.Min(cap, found.Count));
        foreach (var (n, info, sensitive, r, isCovered, inPopup) in ControlList.Fit(found, cap, c => (c.Info.Role, IsUsable(c.Node), c.InPopup && !c.IsCovered && c.Info.Kind == AtspiRoleKind.Interactive)))
        {
            string safeTitle = sensitive ? "[Sensitive Field]" : PrivacyRedactor.RedactText(n.Name.Trim());
            if (safeTitle.Length > 100) safeTitle = safeTitle[..100];
            string? value = null;
            if (OnOff(n, info.Role) is { } state)
                value = state;
            else if (chosen.TryGetValue(n, out var option) || (option = n.Says) is not null)
                value = PrivacyRedactor.RedactText(option.Trim());

            bool? selected = IsChosen(n);
            bool? enabled = IsUsable(n);

            int id = nextId++;
            var snap = new AXNodeSnapshot(
                id,
                info.Role,
                safeTitle,
                value,
                (int)Math.Round(r.X),
                (int)Math.Round(r.Y),
                (int)Math.Round(r.Width),
                (int)Math.Round(r.Height),
                AtspiState.Has(n.States, AtspiState.Focused),
                enabled,
                selected,
                IsOpen(n, info.Role)) { Key = n.Ref.Bus + n.Ref.Path, InPopup = inPopup, IsCovered = isCovered, Behind = blocking is not null && n.Layer < blocking.Layer ? PrivacyRedactor.RedactText(blocking.Name.Trim()) : null, NeedsEnter = n.PartOf is not null && info.Role == "Edit" && n.IsIn("tool bar"), IsDefault = info.Role == "Button" && n.Is(AtspiState.IsDefault), Within = n.Within is { } within ? OffsetIfWindowRelative(within, windowFrame, screenCoords) : null, OpensMenu = info.Role == "MenuItem" && (n.RoleName == "menu" || n.Is(AtspiState.HasPopup)), IsOnSlide = n.RoleName == "panel" && (n.IsIn("document presentation") || n.IsIn("document frame")) };
            nodes.Add(snap);
            cache[id] = (n.Ref, snap);
            if (n.Told is { } told && reader.Gtk4 is { } version)
            {
                if (Gtk4Names.HoldsField(n)) calls[snap.Key!] = string.Empty;
                else if (Gtk4Names.Clean(told, version) is { Length: > 0 } own && own != n.Name) calls[snap.Key!] = own;
            }
            if (info.IsTextInput && !sensitive && value is null && info.Role is "Edit" or "ComboBox" or "Spinner")
                textReads.Add((nodes.Count - 1, n));
            if (n.RoleName == "toggle button" && !sensitive && safeTitle.Length > 0) toggles.Add((nodes.Count - 1, n));
        }

        // Current text of input fields (short, redacted), like the Windows value pattern.
        if (textReads.Count > 0)
        {
            const int most = 20;
            foreach (var (idx, _) in textReads.Skip(most))
            {
                nodes[idx] = nodes[idx] with { IsValueLeftOut = true };
                cache[nodes[idx].Id] = (cache[nodes[idx].Id].Item1, nodes[idx]);
            }
            var values = await Task.WhenAll(textReads.Take(most).Select(async t => (t.Index, Holds: await TextOfAsync(client, t.Node).ConfigureAwait(false)))).ConfigureAwait(false);
            foreach (var (idx, (text, hint)) in values)
            {
                if (text is null && hint is null) continue;
                var updated = nodes[idx] with { Value = text, Hint = hint };
                nodes[idx] = updated;
                cache[updated.Id] = (cache[updated.Id].Item1, updated);
            }
        }

        // A button that opens a choice and shows what is chosen has that for its name: "Black". What it is for stands beside
        // it, and the app knows that the two belong together.
        var labels = await Task.WhenAll(toggles.Where(t => LabelBeside.Of(nodes[t.Index], nodes) is not null).Take(20)
            .Select(async t => (t.Index, t.Node, Label: (await client.GetLabelAsync(t.Node.Ref).ConfigureAwait(false)).Trim()))).ConfigureAwait(false);
        // To GTK 4 the words on a button are its label.
        foreach (var (idx, n, label) in labels.Where(l => l.Label.Length > 0 && l.Label != nodes[l.Index].Title))
        {
            nodes[idx] = nodes[idx] with { Role = "MenuButton", Title = PrivacyRedactor.RedactText(label), Value = nodes[idx].Title, IsExpanded = IsOpen(n, "MenuButton") };
            cache[nodes[idx].Id] = (cache[nodes[idx].Id].Item1, nodes[idx]);
        }

        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i] is not { Title.Length: 0, Role: "Edit" or "ComboBox" or "Spinner" or "Slider" or DateField.Role } nameless) continue;
            Call(i, LabelBeside.Of(nameless, nodes) ?? (nameless.Role == "ComboBox" ? nameless.Value : null));
        }
        // With no words beside it, those that stand in a field while it is empty say what it is for.
        var hints = await Task.WhenAll(nodes.Where(n => n is { Title.Length: 0, Role: "Edit", H: <= 60 }).Take(8)
            .Select(async n => (Index: nodes.IndexOf(n), Attributes: await client.GetAttributesAsync(cache[n.Id].Item1).ConfigureAwait(false)))).ConfigureAwait(false);
        foreach (var (index, attributes) in hints) Call(index, PrivacyRedactor.RedactText(attributes.GetValueOrDefault("placeholder-text", string.Empty).Trim()));

        void Call(int index, string? label)
        {
            if (string.IsNullOrEmpty(label)) return;
            // "PIN" beside a field is as good as a name.
            bool isSecret = label == SensitiveFields.Title || SensitiveFields.Suggests(label);
            if (isSecret) secureRects.Add(nodes[index].Frame);
            nodes[index] = isSecret ? nodes[index] with { Title = SensitiveFields.Title, Value = null, Hint = null } : nodes[index] with { Title = label, Hint = FieldHint.Of(nodes[index].Hint, label) };
            cache[nodes[index].Id] = (cache[nodes[index].Id].Item1, nodes[index]);
        }

        lock (_lock) (_calls, _gtk4) = (calls, reader.Gtk4 is null ? null : new Gtk4Reading(began, app.Pid, windowFrame, visited, openOver));
        bool secureInput = visited.Any(v => AtspiState.Has(v.States, AtspiState.Focused) && AtspiRoles.IsPasswordRole(v.RoleName));
        var snapshot = new AccessibilitySnapshot(app.Pid, app.AppName, app.ProcessName, title, windowFrame, nodes, secureRects, false, secureInput)
        {
            Dialogs = reading.Dialogs.Where(d => d.Box is { Width: > 0, Height: > 0 }).OrderBy(d => d.Layer) // the one on top comes last
                .Select(d => new OpenDialog(PrivacyRedactor.RedactText(d.Name.Trim()), OffsetIfWindowRelative(d.Box!.Value, windowFrame, screenCoords)) { Blocks = d.Blocks })
                .Distinct().ToList(), // Chrome lists its bubbles twice
            PageFrame = reading.Pages.FirstOrDefault()?.Box is { Width: > 40, Height: > 40 } page ? OffsetIfWindowRelative(page, windowFrame, screenCoords) : null,
            IsPageLoading = reading.Pages.FirstOrDefault() is { } first && IsStillArriving(first, title),
            DocumentFile = visited.Select(v => FileIn(v.Name)).FirstOrDefault(p => p is not null) ?? _recent.NamedIn(title),
            Grid = reading.Grid is { } grid ? PrivacyRedactor.RedactText(grid) : reading.Sheet is not null && last?.Pid == app.Pid ? last.Grid : null,
            IsIncomplete = reading.Incomplete
        };
        return (snapshot, cache);
    }

    private readonly RecentFiles _recent = new();

    /// <summary>LibreOffice calls a document by its address: "file:///home/anna/my%20list.xlsx - LibreOffice Spreadsheets".</summary>
    internal static string? FileIn(string name)
    {
        if (!name.StartsWith("file:///", StringComparison.Ordinal)) return null;
        int end = name.LastIndexOf(" - ", StringComparison.Ordinal);
        return Uri.TryCreate(end > 0 ? name[..end] : name, UriKind.Absolute, out var address) && address.IsFile ? address.LocalPath : null;
    }

    /// <summary>The one that is chosen of several. Choosing it again does not undo it, so it is not called "on".</summary>
    private static bool? IsChosen(AtspiNode n) =>
        n.RoleName == "radio menu item" ? n.Is(AtspiState.Checked) : n.Is(AtspiState.Selectable) ? n.Is(AtspiState.Selected) : null;

    /// <summary>Whether what a control opens is open. A button that opens choices is down for as long as they are there.</summary>
    private static bool? IsOpen(AtspiNode n, string role) =>
        role == "MenuButton" || (role == "ComboBox" && n.RoleName is "push button" or "toggle button") ? n.Is(AtspiState.Checked) || n.Is(AtspiState.Pressed) : n.Is(AtspiState.Expandable) ? n.Is(AtspiState.Expanded) : null;

    /// <summary>"on" or "off" for what can be switched. A menu item of Qt says only when it is on.</summary>
    private static string? OnOff(AtspiNode n, string role)
    {
        bool isOn = n.Is(AtspiState.Checked) || n.Is(AtspiState.Pressed);
        return role is "CheckBox" or "Switch" or "RadioButton" || n.RoleName is "toggle button" or "check menu item" ? isOn ? "on" : "off"
            : n.RoleName == "menu item" && n.Is(AtspiState.Checked) ? "on"
            : null;
    }

    /// <summary>
    /// What a field or drop-down holds, short and without secrets. Null when it is empty or does not say. An empty field then
    /// tells what it shows in grey.
    /// </summary>
    private static async Task<(string? Text, string? Hint)> TextOfAsync(AtspiClient client, AtspiNode node)
    {
        int count = await client.GetCharacterCountAsync(node.Ref).ConfigureAwait(false);
        string raw = count > 0 ? await client.GetTextAsync(node.Ref, 0, Math.Min(count, 120)).ConfigureAwait(false)
            // A drop-down that takes no typing says what is chosen through its list.
            : node.RoleName == "combo box" && await client.GetSelectedChildAsync(node.Ref).ConfigureAwait(false) is { } chosen ? await client.GetNameAsync(chosen).ConfigureAwait(false)
            : string.Empty;
        // U+FFFC stands for a part inside the text, such as the list of a drop-down.
        string text = raw.Replace("\uFFFC", string.Empty).Trim();
        // Only a field that is empty, or could be, is asked for more.
        bool isField = node.RoleName != "combo box" || node.Is(AtspiState.Editable);
        if (!isField || (text.Length > 0 && text != node.Name.Trim())) return (Safe(text), null);
        return Holds(text, node.Name, await client.GetAttributesAsync(node.Ref).ConfigureAwait(false));
    }

    /// <summary>
    /// A Chromium browser gives what an empty field shows in grey for its text, when that is its name too. One box of a week
    /// has no text there: it tells its number and its hint as attributes.
    /// </summary>
    internal static (string? Text, string? Hint) Holds(string text, string name, IReadOnlyDictionary<string, string> attributes)
    {
        string? shown = attributes.GetValueOrDefault("placeholder") ?? attributes.GetValueOrDefault("placeholder-text"), number = attributes.GetValueOrDefault("valuetext");
        if (text.Length > 0) return (attributes.GetValueOrDefault("name-from") == "placeholder" ? null : Safe(text), null);
        return Safe(FieldHint.IsEmpty(number, shown) ? null : number?.Trim()) is { } holds ? (holds, null) : (null, Safe(FieldHint.Of(shown, name)));
    }

    private static string? Safe(string? text) => string.IsNullOrEmpty(text) || PrivacyRedactor.RedactText(text) is not { } safe ? null : safe.Length > 80 ? safe[..80] : safe;

    /// <summary>
    /// Until a page has arrived, a Chromium browser publishes it without a name, and as nothing that can have the
    /// keyboard. Firefox calls it busy. An empty page is the same for good, and is known by its address.
    /// </summary>
    internal static bool IsStillArriving(AtspiNode page, string windowTitle) =>
        page.Is(AtspiState.Busy) || (page.Name.Trim().Length == 0 && page.Is(AtspiState.Showing) && !page.Is(AtspiState.Focusable) && !windowTitle.StartsWith("about:blank", StringComparison.Ordinal));

    private static RectD OffsetIfWindowRelative(RectD r, RectD? windowFrame, bool screenCoords) =>
        screenCoords || windowFrame is not { } wf ? r : new RectD(r.X + wf.X, r.Y + wf.Y, r.Width, r.Height);

    public AXNodeSnapshot? CachedNode(int id)
    {
        AtspiRef r;
        AXNodeSnapshot snap;
        lock (_lock)
        {
            if (!_cache.TryGetValue(id, out var entry)) return null;
            (r, snap) = entry;
        }
        var client = GetClient();
        if (client is null || _session.IsWayland) return snap;
        var fresh = Run(() => client.GetExtentsAsync(r, 0), TimeSpan.FromMilliseconds(600));
        if (fresh is { Width: >= 2, Height: >= 2 } f)
        {
            var refreshed = snap with { X = (int)Math.Round(f.X), Y = (int)Math.Round(f.Y), W = (int)Math.Round(f.Width), H = (int)Math.Round(f.Height) };
            lock (_lock)
            {
                if (_cache.TryGetValue(id, out var cur) && cur.Ref == r) _cache[id] = (r, refreshed);
            }
            return refreshed;
        }
        return snap;
    }

    // ---------------- focus, hit testing and selection ----------------

    private (AtspiRef? Ref, string Role, RectD? Rect, bool Password, bool Editable) FocusedElement(bool isFresh = false)
    {
        long now = Environment.TickCount64;
        lock (_lock)
        {
            if (!isFresh && _focusCache is { } fc && now - fc.At < 300) return fc.Focus;
        }
        var client = GetClient();
        if (client is null) return (null, string.Empty, null, false, false);
        var (app, title, _) = ResolveFront();
        var result = Run(async () =>
        {
            if (await FindFocusAsync(client, app, title).ConfigureAwait(false) is not { } node) return default;
            bool isEditable = node.Is(AtspiState.Editable);
            // What stands beside a field can say that it is secret when the field itself does not.
            bool secret = AtspiRoles.IsPasswordRole(node.RoleName) || (isEditable && (SensitiveFields.Suggests(node.Name) || TitleOf(node.Ref) == SensitiveFields.Title));
            var rect = await client.GetExtentsAsync(node.Ref, _session.IsWayland ? 1u : 0u).ConfigureAwait(false);
            return (Ref: (AtspiRef?)node.Ref, Role: node.RoleName, Rect: rect, Password: secret, Editable: isEditable);
        }, TimeSpan.FromSeconds(2));
        result.Role ??= string.Empty;
        lock (_lock) _focusCache = (now, result);
        return result;
    }

    public bool IsSecureInputEnabled()
    {
        try { return FocusedElement().Password; }
        catch { return false; }
    }

    public bool IsFocusedElementTextInput()
    {
        var f = FocusedElement();
        if (f.Ref is null) return false;
        if (f.Password) return true;
        var info = AtspiRoles.Classify(f.Role, editable: true);
        return info.IsTextInput;
    }

    public RectD? GetFocusedElementBounds(IReadOnlySet<string>? excludedAppNames = null, bool privacyShieldEnabled = true)
    {
        var (app, title, _) = ResolveFront();
        if (app.Pid <= 0) return null;
        if (PrivacyAppPolicy.IsSystemSecurityOrSelf(app.ProcessName, app.Pid)) return null;
        var excluded = excludedAppNames ?? Excluded();
        if (privacyShieldEnabled && PrivacyAppPolicy.IsPrivacyBlocked(app.AppName, app.ProcessName, excluded)) return null;
        var f = FocusedElement();
        // An editor that draws its own text has the keyboard in a box of one pixel at the cursor.
        if (f.Rect is not { IsEmpty: false } r) return null;
        if (_session.IsWayland && _desktop is null) return null;
        return r;
    }

    public string? ReadSelectedTextIfSafe()
    {
        var f = FocusedElement();
        if (f.Ref is not { } node || f.Password) return null;
        var (app, title, _) = ResolveFront();
        if (IsBlocked(app, title)) return null;
        var client = GetClient();
        if (client is null) return null;
        var text = Run(async () =>
        {
            var sel = await client.GetSelectionAsync(node).ConfigureAwait(false);
            if (sel is not { } s || s.End <= s.Start) return null;
            return await client.GetTextAsync(node, s.Start, Math.Min(s.End, s.Start + 6000)).ConfigureAwait(false);
        }, TimeSpan.FromSeconds(1));
        if (string.IsNullOrWhiteSpace(text)) return null;
        string cleaned = PrivacyRedactor.RedactText(text.Trim());
        return cleaned.Length <= 4000 ? cleaned : cleaned[..4000];
    }

    /// <summary>
    /// The terminals of GTK count their text and their cursor alike. Konsole counts the cursor from the top of its window and
    /// the text from the first line it remembers, so what it hands over there is another line.
    /// </summary>
    public string? TextBeforeCursor()
    {
        var f = FocusedElement(isFresh: true);
        if (f.Ref is not { } node || f.Password || f.Role != "terminal") return null;
        var (app, title, _) = ResolveFront();
        if (IsBlocked(app, title) || GetClient() is not { } client) return null;
        return Run(async () =>
        {
            if (!TellsItsCursor(await client.GetToolkitAsync(node).ConfigureAwait(false))) return null;
            if (await client.GetCaretOffsetAsync(node).ConfigureAwait(false) is not (> 0 and var end)) return null;
            string text = await client.GetTextAsync(node, Math.Max(0, end - TerminalLine.ReadsBack), end).ConfigureAwait(false);
            return text.Length > 0 ? text : null;
        }, TimeSpan.FromSeconds(1));
    }

    internal static bool TellsItsCursor(string toolkit) => toolkit.Equals(Gtk4, StringComparison.OrdinalIgnoreCase);

    public AddressField? ReadAddressBar()
    {
        var f = FocusedElement(isFresh: true);
        if (f.Ref is not { } node || f.Password || !f.Editable) return null;
        var (app, title, _) = ResolveFront();
        if (IsBlocked(app, title) || GetClient() is not { } client) return null;
        return Run(async () =>
        {
            AtspiRef? above = await client.GetParentAsync(node).ConfigureAwait(false);
            for (int i = 0; i < 40 && above is { } parent; i++)
            {
                if (await client.GetRoleNameAsync(parent).ConfigureAwait(false) is "document web" or "document frame") return null;
                above = await client.GetParentAsync(parent).ConfigureAwait(false);
            }
            int count = await client.GetCharacterCountAsync(node).ConfigureAwait(false);
            string value = count > 0 ? await client.GetTextAsync(node, 0, Math.Min(count, MaxFieldChars)).ConfigureAwait(false) : string.Empty;
            string selected = string.Empty;
            if (count <= MaxFieldChars && await client.GetSelectionAsync(node).ConfigureAwait(false) is { } marked && marked.End == count && marked.Start < count)
                selected = await client.GetTextAsync(node, marked.Start, count).ConfigureAwait(false);
            return new AddressField(value, selected);
        }, TimeSpan.FromSeconds(1));
    }

    public FocusedField? ReadFocusedField()
    {
        // The field may have changed a moment ago: Tab, then Enter.
        var f = FocusedElement(isFresh: true);
        if (f.Ref is not { } node || f.Password) return null;
        var (app, title, _) = ResolveFront();
        if (IsBlocked(app, title)) return null;
        var client = GetClient();
        if (client is null) return null;
        return Run(async () =>
        {
            if (!AtspiState.Has(await client.GetStatesAsync(node).ConfigureAwait(false), AtspiState.Editable)) return null;
            var value = new StringBuilder();
            int calls = MaxFieldParts;
            await AppendTextAsync(node).ConfigureAwait(false);
            string label = await client.GetNameAsync(node).ConfigureAwait(false);
            var attributes = await client.GetAttributesAsync(node).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(label)) label = attributes.GetValueOrDefault("placeholder-text", string.Empty);
            if (string.IsNullOrWhiteSpace(label)) label = await client.GetDescriptionAsync(node).ConfigureAwait(false);
            bool isSearch = attributes.GetValueOrDefault("xml-roles", string.Empty).Contains("searchbox", StringComparison.Ordinal) ||
                            attributes.GetValueOrDefault("text-input-type", string.Empty) == "search";
            return new FocusedField(value.ToString(), label ?? string.Empty, isSearch);

            // In a rich text field each paragraph is an element of its own, and the text has a placeholder for it.
            async Task AppendTextAsync(AtspiRef at)
            {
                if (calls-- <= 0) return;
                int count = await client.GetCharacterCountAsync(at).ConfigureAwait(false);
                string text = count > 0 ? await client.GetTextAsync(at, 0, Math.Min(count, MaxFieldChars)).ConfigureAwait(false) : string.Empty;
                if (!text.Contains(EmbeddedElement))
                {
                    value.Append(text);
                    return;
                }
                var children = await client.GetFewChildrenAsync(at).ConfigureAwait(false);
                int next = 0;
                foreach (char c in text)
                {
                    if (c != EmbeddedElement) value.Append(c);
                    else if (next < children.Count)
                    {
                        if (value.Length > 0 && value[^1] != '\n') value.Append('\n');
                        await AppendTextAsync(children[next++]).ConfigureAwait(false);
                    }
                }
            }
        }, TimeSpan.FromMilliseconds(600));
    }

    private const char EmbeddedElement = '\uFFFC';
    private const int MaxFieldChars = 20_000;
    private const int MaxFieldParts = 60;

    public HitTestResult? HitTestElement(PointD globalPoint)
    {
        var client = GetClient();
        if (client is null || _session.IsWayland) return null;
        var (app, title, _) = ResolveFront();
        if (app.Pid <= 0) return null;
        return Run(async () =>
        {
            if (await FindAtPointAsync(client, app, title, globalPoint).ConfigureAwait(false) is not { } current) return null;
            string role = await client.GetRoleNameAsync(current).ConfigureAwait(false);
            // What a thing calls itself in GTK 4 is seldom what it is called: an entry of a menu has only a label.
            var read = client.Gtk4Of(current.Bus) is not null ? ReadAt(app, globalPoint) : null;
            string name = read is null ? await client.GetNameAsync(current).ConfigureAwait(false) : TitleOf(current) ?? read.Name;
            var rect = read is { IsSheet: true } or { IsPopover: true } ? read.Box : await client.GetExtentsAsync(current, 0).ConfigureAwait(false);
            bool pwd = AtspiRoles.IsPasswordRole(role);
            var info = AtspiRoles.Classify(role, false);
            return new HitTestResult(app.Pid, app.AppName, app.ProcessName, info.Role.Length > 0 ? info.Role : role, pwd ? "[Sensitive Field]" : PrivacyRedactor.RedactText(name), rect, pwd)
            {
                IsContainer = info.Kind is AtspiRoleKind.Container or AtspiRoleKind.Ignored && !pwd
            };
        }, TimeSpan.FromSeconds(1.5));
    }

    private async Task<AtspiRef?> FindAtPointAsync(AtspiClient client, RunningAppInfo app, string title, PointD point)
    {
        if (await FindFrontFrameAsync(client, app, title).ConfigureAwait(false) is not { } root) return null;
        if (client.Gtk4Of(root.Bus) is not null) return ReadAt(app, point)?.Ref;
        AtspiRef current = root;
        // Descend: GetAccessibleAtPoint answers one level at a time in most toolkits.
        for (int i = 0; i < 24; i++)
        {
            var hit = await client.GetAccessibleAtPointAsync(current, (int)Math.Round(point.X), (int)Math.Round(point.Y), 0).ConfigureAwait(false);
            if (hit is not { } h || h == current) break;
            // GTK names the page of a tab as what is there, wherever that page is.
            if (await client.GetExtentsAsync(h, 0).ConfigureAwait(false) is { Width: > 1, Height: > 1 } box && !box.InsetBy(-1, -1).Contains(point)) break;
            current = h;
        }
        return current == root ? null : current;
    }

    /// <summary>
    /// What the last reading of a GTK 4 window found at a point: the smallest control of those on top, or the menu or dialog
    /// that lies there. Asked itself, such an app names things that are scrolled away, or none of what is in an open menu.
    /// Null when nothing is there, or when the window is another one now or somewhere else.
    /// </summary>
    private AtspiNode? ReadAt(RunningAppInfo app, PointD point)
    {
        Gtk4Reading? read;
        lock (_lock) read = _gtk4;
        if (read is null || read.Pid != app.Pid || _desktop?.Connection.GetWindowFrameRect((nuint)(long)app.MainWindowHandle) != read.Frame) return null;
        var onTop = read.OpenOver.Where(w => w.Box!.Value.Contains(point)).MaxBy(w => w.Layer);
        return read.Nodes.Where(n => (onTop is null || n.Layer >= onTop.Layer) && n.Box is { IsEmpty: false } box && box.Contains(point) && AtspiRoles.Classify(n.RoleName, n.Is(AtspiState.Editable)).Kind is AtspiRoleKind.Interactive or AtspiRoleKind.ContentLeaf)
            .OrderByDescending(n => n.Layer).ThenBy(n => n.Box!.Value.Area).FirstOrDefault() ?? onTop;
    }

    /// <summary>What a control was called when the window was last read.</summary>
    private string? TitleOf(AtspiRef r)
    {
        lock (_lock) return _cache.Values.FirstOrDefault(c => c.Ref == r).Snapshot?.Title;
    }

    // ---------------- dialogs ----------------

    private sealed class DialogNode(AtspiRef at)
    {
        public AtspiRef At { get; } = at;
        public (DialogPart Part, string Text)? Description;
        public bool IsDefault;
    }

    public DialogFacts? DialogAt(PointD globalPoint)
    {
        var client = GetClient();
        if (client is null || _session.IsWayland) return null;
        var (app, title, _) = ResolveFront();
        if (app.Pid <= 0 || IsBlocked(app, title)) return null;
        if (Run(() => FindAtPointAsync(client, app, title, globalPoint), TimeSpan.FromSeconds(1)) is not { } hit) return null;
        return ReadDialog(client, app, title, hit, Around, Around);

        static DialogFacts? Around<T>(DialogReader<T> reader, T node) where T : class => reader.DialogAround(node) is { } dialog ? reader.Read(dialog) : null;
    }

    public DialogFacts? DialogWithKeyboard(bool bySpace = false)
    {
        var client = GetClient();
        if (client is null) return null;
        var (app, title, _) = ResolveFront();
        if (app.Pid <= 0 || IsBlocked(app, title)) return null;
        var focus = FocusedElement();
        return focus is { Ref: { } node, Password: false } ? ReadDialog(client, app, title, node, (reader, n) => reader.ReadFocused(n, bySpace), (reader, n) => reader.ReadFocused(n, bySpace)) : null;
    }

    /// <summary>
    /// A window of GTK 4 is read as a whole, which asks for everything at once. One after the other, the hundreds of parts of a
    /// file dialog take longer than there is time for, and a question at its end would be missed.
    /// </summary>
    private T? ReadDialog<T>(AtspiClient client, RunningAppInfo app, string title, AtspiRef at, Func<DialogReader<AtspiNode>, AtspiNode, T?> readWhole, Func<DialogReader<DialogNode>, DialogNode, T?> read, int atMostMs = 600) where T : class
    {
        if (client.Gtk4Of(at.Bus) is not null)
        {
            Gtk4Reading? last;
            lock (_lock) last = _gtk4;
            var nodes = last is not null && last.Pid == app.Pid && Environment.TickCount64 - last.At < StillNewMs ? last.Nodes
                : Run(() => ReadFrontWindowAsync(client, app, title, null, readSheets: false), TimeSpan.FromSeconds(2))?.Reading.Nodes;
            if (nodes?.Find(n => n.Ref == at) is { } node)
                return readWhole(new DialogReader<AtspiNode>(n => (AtspiRoles.DialogPartOf(n.RoleName, n.Is(AtspiState.Editable), n.Is(AtspiState.MultiLine)), AtspiRoles.IsPasswordRole(n.RoleName) ? string.Empty : n.Name), n => n.Parent, n => n.Parts), node);
        }
        return read(LiveDialogReader(client, atMostMs), new DialogNode(at));
    }

    private const int StillNewMs = 150;

    /// <summary>Reads live dialogs. A slow app gets 600 ms in all, unless there is more time.</summary>
    private static DialogReader<DialogNode> LiveDialogReader(AtspiClient client, int atMostMs = 600)
    {
        var clock = Stopwatch.StartNew();
        var call = TimeSpan.FromMilliseconds(300);
        var buttons = new List<DialogNode>();

        (DialogPart, string) Describe(DialogNode node)
        {
            if (node.Description is { } known) return known;
            var (role, states, name) = Run(async () =>
            {
                var r = client.GetRoleNameAsync(node.At);
                var st = client.GetStatesAsync(node.At);
                var n = client.GetNameAsync(node.At);
                return (await r.ConfigureAwait(false), await st.ConfigureAwait(false), await n.ConfigureAwait(false));
            }, call);
            // Some dialogs of GTK 4 are told as windows that have to be answered.
            if (AtspiState.Has(states, AtspiState.Modal) && client.Gtk4Of(node.At.Bus) is not null) role = "dialog";
            var part = AtspiRoles.DialogPartOf(role ?? string.Empty, AtspiState.Has(states, AtspiState.Editable), AtspiState.Has(states, AtspiState.MultiLine));
            node.IsDefault = AtspiState.Has(states, AtspiState.IsDefault);
            if (part == DialogPart.Button) buttons.Add(node);
            string text = AtspiRoles.IsPasswordRole(role ?? string.Empty) ? string.Empty : name ?? string.Empty;
            // The words of a paragraph in a web page are its text, not its name, and it may have no parts to walk.
            if (part == DialogPart.Group && role is "paragraph" or "section" && Run(() => client.GetChildCountAsync(node.At), call) == 0)
                part = DialogPart.Text;
            if (part == DialogPart.Text && text.Length == 0)
                text = Run(() => client.GetTextAsync(node.At, 0, 400), call) ?? string.Empty;
            node.Description = (part, text.Replace("\uFFFC", " "));
            return node.Description.Value;
        }

        return new DialogReader<DialogNode>(
            Describe,
            node => Run(() => client.GetParentAsync(node.At), call) is { } up ? new DialogNode(up) : null,
            node => (Run(() => client.GetFewChildrenAsync(node.At), call) ?? []).Take(MaxChildrenPerNode).Select(c => new DialogNode(c)).ToList(),
            // Known once the dialog has been read.
            _ => buttons.FirstOrDefault(b => b.IsDefault),
            () => clock.ElapsedMilliseconds > atMostMs);
    }

    /// <summary>A slow app gets 300 ms in all.</summary>
    public string? SendButtonBesideField(string text, bool isEnterAlone)
    {
        if (FocusedElement(isFresh: true) is not { Ref: { } node, Password: false } || GetClient() is not { } client) return null;
        var (app, title, _) = ResolveFront();
        if (IsBlocked(app, title)) return null;
        var call = TimeSpan.FromMilliseconds(150);
        var clock = Stopwatch.StartNew();
        var field = new DialogNode(node);
        if (Run(() => client.GetExtentsAsync(node, Coords), call) is not { IsEmpty: false } frame || isEnterAlone && !SendButtonReader<DialogNode>.EnterSends(frame, text)) return null;
        return new SendButtonReader<DialogNode>(
            n => Run(async () =>
            {
                var role = client.GetRoleNameAsync(n.At);
                var name = client.GetNameAsync(n.At);
                var at = client.GetExtentsAsync(n.At, Coords);
                return (AtspiRoles.DialogPartOf(await role.ConfigureAwait(false) ?? string.Empty, false, false) == DialogPart.Button, await name.ConfigureAwait(false) ?? string.Empty, await at.ConfigureAwait(false));
            }, call),
            n => Run(() => client.GetParentAsync(n.At), call) is { IsNull: false } up ? new DialogNode(up) : null,
            n => (Run(() => client.GetFewChildrenAsync(n.At), call) ?? []).Select(c => new DialogNode(c)).ToList(),
            static (a, b) => a.At == b.At,
            isOutOfTime: () => clock.ElapsedMilliseconds > 300).NameBeside(field, SafetyGate.SendsWhatIsTyped);
    }

    // ---------------- actions ----------------

    /// <summary>
    /// Presses once. When the app does not confirm it, looks for a sign that it worked. Runs on the calling thread,
    /// so that a wait which runs out can never be taken for "not pressed".
    /// </summary>
    private PressOutcome PressOnce(AtspiClient client, AtspiRef r, int action)
    {
        var app = Run(() => client.GetApplicationAsync(r), TimeSpan.FromSeconds(1));
        return PressCheck.Attempt(
            // Null when the whole call ran out of time after it was sent.
            () => Run<PressOutcome?>(async () => await client.DoActionAsync(r, action).ConfigureAwait(false), TimeSpan.FromSeconds(3)) ?? PressOutcome.Uncertain,
            () => Run(() => client.PressFactsAsync(r, app), TimeSpan.FromSeconds(3)) ?? []);
    }

    /// <summary>
    /// The control's press action, or null when it has none. Qt only turns a button on or off when asked to toggle it, and
    /// does not tell its app that it was clicked: the button lights up and its page does not open.
    /// </summary>
    private static async Task<int?> PressActionAsync(AtspiClient client, AtspiRef r, bool isEntry = false, string? toolkit = null)
    {
        int n = await client.GetActionCountAsync(r).ConfigureAwait(false);
        if (n <= 0) return null;
        var names = new List<string>();
        for (int i = 0; i < Math.Min(n, 8); i++) names.Add(await client.GetActionNameAsync(r, i).ConfigureAwait(false));
        int idx = AtspiRoles.PickPressAction(names, isEntry, isExact: toolkit == Gtk4);
        return idx >= 0 && !(toolkit == Qt && string.Equals(names[idx], "toggle", StringComparison.OrdinalIgnoreCase)) ? idx : null;
    }

    public ToolExecResult Press(int id, bool backgroundOnly = false)
    {
        (AtspiRef Ref, AXNodeSnapshot Snapshot) entry;
        lock (_lock)
        {
            if (!_cache.TryGetValue(id, out entry)) return new ToolExecResult(false, $"Element {id} is no longer available; re-read the screen.");
        }
        return Press(entry.Ref, entry.Snapshot);
    }

    private ToolExecResult Press(AtspiRef r, AXNodeSnapshot snap)
    {
        var client = GetClient();
        if (client is null) return new ToolExecResult(false, "Accessibility bus unavailable");
        var (app, title, _) = ResolveFront();
        if (IsBlocked(app, title)) return new ToolExecResult(false, "Blocked by Privacy Shield");

        var what = $"Pressed {snap.Role} \"{snap.Title}\"";
        bool isField = snap.Role is "Edit" or "Document" or "Spinner";
        string? toolkit;
        lock (_lock)
        {
            _focusCache = null;
            _woken.TryGetValue(r.Bus, out toolkit);
        }
        bool chromium = toolkit == Chromium;
        if (chromium && snap is { InPopup: false, IsOutOfView: false } && OpenDropDown(r.Bus) is { } open && open != r) Run(() => CloseDropDownAsync(client, open), TimeSpan.FromSeconds(1));
        // "Attach" has a menu behind its arrow. A click on it opens the files, while its action opens that menu.
        if (toolkit == Gecko && snap.Role == "Button" && Run(() => client.GetStatesAsync(r), TimeSpan.FromSeconds(1)) is var states && AtspiState.Has(states, AtspiState.HasPopup))
            return new ToolExecResult(false, $"{snap.Role} \"{snap.Title}\" has to be clicked");
        // A dialog that LibreOffice opens because it was asked to press a button keeps it from answering anything until that
        // dialog is closed. After a click it answers. Three dots say that a button opens one, and the button that Enter
        // presses can bring a question, as "Save" does. Where nobody knows the place of a window, a click would go wrong.
        if (toolkit is not (Chromium or Qt or Gecko or Gtk4) && !_session.IsWayland && snap is { Role: "Button", IsCovered: false } && (snap.IsDefault || snap.Title.EndsWith('…') || snap.Title.EndsWith("...", StringComparison.Ordinal)))
            return new ToolExecResult(false, $"{snap.Role} \"{snap.Title}\" has to be clicked");
        // A button of GTK 4 that was asked to press itself is shown held down for a quarter of a second before its app hears
        // of it. A click is heard at once.
        if (toolkit == Gtk4 && !_session.IsWayland && snap is { Role: "Button" or "MenuButton" or "ComboBox" or "TabItem", IsCovered: false } && !(snap.Role == "Button" && IsWritingInDialog()))
            return new ToolExecResult(false, $"{snap.Role} \"{snap.Title}\" has to be clicked");
        if (snap.Role == DateField.Role) return PressDate(client, r, snap);
        if (snap.IsOutOfView)
        {
            // The "activate" of an entry in a long list chooses the one that has the keyboard. Without that, it closes the list as it was.
            if (AtspiRoles.IsEntryOfAList(snap.Role)) Run(() => client.GrabFocusAsync(r), TimeSpan.FromSeconds(1));
            var chosen = Run(() => PressActionAsync(client, r), TimeSpan.FromSeconds(1)) is { } choose ? PressOnce(client, r, choose) : PressOutcome.NotPressed;
            if (chosen == PressOutcome.NotPressed) return new ToolExecResult(false, $"{snap.Role} \"{snap.Title}\" cannot be chosen that way");
            if (chromium) Run(() => CloseListOfAsync(client, r), TimeSpan.FromSeconds(1));
            return chosen == PressOutcome.Pressed ? new ToolExecResult(true, what) : PressCheck.Uncertain(what);
        }
        // The sheet goes to a cell by itself. That is exact, while LibreOffice tells its place wrongly until the first click.
        if (snap.Role == "Cell" && CellAddress.Parse(snap.Title) is not null && Run(() => GoToCellAsync(client, r), TimeSpan.FromSeconds(3)))
            return new ToolExecResult(true, $"Went to cell {snap.Title}");
        // A field is pressed to write in it. Its action only says which field of the page is meant, while the keyboard can
        // still be in a bubble over it, and in other apps the action of a field is Enter.
        // Text on a slide or a page takes the keyboard this way too, but a slide's "Click to add Title" only goes away for a click.
        if (isField && !chromium && Run(() => client.GetRoleNameAsync(r), TimeSpan.FromSeconds(1)) == "paragraph")
            return new ToolExecResult(false, $"{snap.Role} \"{snap.Title}\" has to be clicked");
        // GTK 4 gives nothing the keyboard when it is asked to.
        bool hasKeyboard = isField && toolkit != Gtk4 && Run(() => client.GrabFocusAsync(r), TimeSpan.FromSeconds(3));
        if (hasKeyboard && !chromium)
        {
            if (snap.Role == "Spinner") _numberField = r;
            return new ToolExecResult(true, what);
        }
        if (isField && !chromium) return new ToolExecResult(false, $"{snap.Role} \"{snap.Title}\" does not take the keyboard this way");

        if (Run(() => PressActionAsync(client, r, AtspiRoles.IsEntryOfAList(snap.Role), toolkit), TimeSpan.FromSeconds(3)) is { } action)
        {
            // What is typed into a number field counts once the keyboard leaves it. A click on a button takes it away, a press does not.
            if (snap.Role == "Button" && _numberField is { } field && toolkit is not (Chromium or Qt or Gecko or Gtk4))
            {
                _numberField = null;
                if (field.Bus == r.Bus && AtspiState.Has(Run(() => client.GetStatesAsync(field), TimeSpan.FromSeconds(1)), AtspiState.Focused)) Run(() => client.GrabFocusAsync(r), TimeSpan.FromSeconds(1));
            }
            switch (PressOnce(client, r, action))
            {
                case PressOutcome.Pressed:
                    if (chromium && snap is { Role: "MenuItem", InPopup: true }) Run(() => CloseListOfAsync(client, r), TimeSpan.FromSeconds(1));
                    return new ToolExecResult(true, what);
                case PressOutcome.Uncertain when !hasKeyboard: return PressCheck.Uncertain(what);
            }
        }
        return hasKeyboard || (snap.Role == "ComboBox" && toolkit != Gtk4 && Run(() => client.GrabFocusAsync(r), TimeSpan.FromSeconds(3)))
            ? new ToolExecResult(true, what)
            : new ToolExecResult(false, $"{snap.Role} \"{snap.Title}\" has no press action");
    }

    /// <summary>
    /// Whether a field in a dialog of GTK 4 has the keyboard. A click on a button takes it away from there, and "Open" in
    /// GTK's file dialog then goes by its list, where nothing is chosen, and not by the path in that field: nothing happens.
    /// A number that was typed only counts once the keyboard has left its field.
    /// </summary>
    private bool IsWritingInDialog()
    {
        Gtk4Reading? last;
        lock (_lock) last = _gtk4;
        return last is not null && last.Nodes.Exists(n => n.Blocks) && FocusedElement(isFresh: true) is { Editable: true, Ref: { } at } &&
            last.Nodes.Find(n => n.Ref == at) is { RoleName: not "spin button" } field && !field.IsIn("spin button");
    }

    /// <summary>
    /// Closes the drop-down that an entry belongs to when it is open. Chromium leaves it open after an entry was chosen for
    /// the app, and tells the page of the choice only when it closes.
    /// </summary>
    private static async Task<bool> CloseListOfAsync(AtspiClient client, AtspiRef entry)
    {
        AtspiRef? part = entry;
        // entry, group, menu, drop-down
        for (int up = 0; up < 5 && part is { } at; up++)
        {
            if (await client.GetRoleNameAsync(at).ConfigureAwait(false) == "combo box")
                return AtspiState.Has(await client.GetStatesAsync(at).ConfigureAwait(false), AtspiState.Expanded) &&
                    await PressActionAsync(client, at).ConfigureAwait(false) is { } close && await client.DoActionAsync(at, close).ConfigureAwait(false) == PressOutcome.Pressed;
            part = await client.GetParentAsync(at).ConfigureAwait(false);
        }
        return false;
    }

    private AtspiRef? OpenDropDown(string bus)
    {
        lock (_lock) return _cache.Values.Where(c => c.Item1.Bus == bus && c.Item2 is { Role: "ComboBox", IsExpanded: true }).Select(c => (AtspiRef?)c.Item1).FirstOrDefault();
    }

    /// <summary>
    /// Closes the list of a page's drop-down before something else is pressed. The click of a person does that by itself, while
    /// it stays open over the page when the app is asked to press. A search field with suggestions has no menu in it.
    /// </summary>
    private static async Task<bool> CloseDropDownAsync(AtspiClient client, AtspiRef dropDown)
    {
        foreach (var part in await client.GetFewChildrenAsync(dropDown, 4).ConfigureAwait(false))
            if (await client.GetRoleNameAsync(part).ConfigureAwait(false) == "menu") return await CloseListOfAsync(client, dropDown).ConfigureAwait(false);
        return false;
    }

    /// <summary>With several cells marked, LibreOffice says that it went to the cell, and stays where it is.</summary>
    private static async Task<bool> GoToCellAsync(AtspiClient client, AtspiRef cell)
    {
        if (await client.GetParentAsync(cell).ConfigureAwait(false) is { } sheet) await client.ClearSelectionAsync(sheet).ConfigureAwait(false);
        return await client.GrabFocusAsync(cell).ConfigureAwait(false);
    }

    public ToolExecResult SetValue(int id, string value, bool backgroundOnly = false)
    {
        (AtspiRef Ref, AXNodeSnapshot Snapshot) entry;
        lock (_lock)
        {
            if (!_cache.TryGetValue(id, out entry)) return new ToolExecResult(false, $"Element {id} is no longer available; re-read the screen.");
        }
        return SetValue(entry.Ref, entry.Snapshot, value, backgroundOnly);
    }

    private ToolExecResult SetValue(AtspiRef r, AXNodeSnapshot snap, string value, bool backgroundOnly)
    {
        if (snap.Title == "[Sensitive Field]") return new ToolExecResult(false, "Blocked: sensitive field");
        // Its boxes are typed into one by one, which takes the keyboard.
        if (snap.Role == DateField.Role) return new ToolExecResult(false, DateField.InFrontOnly($"{snap.Role} \"{snap.Title}\""));
        var client = GetClient();
        if (client is null) return new ToolExecResult(false, "Accessibility bus unavailable");
        // Firefox and Thunderbird show the text, but their page is not told of it: a contact is saved without it.
        string? toolkit = backgroundOnly ? null : ToolkitOf(r);
        if (toolkit == Gecko) return new ToolExecResult(false, $"{snap.Role} \"{snap.Title}\" has to be typed into");
        // Neither is one in Chrome that has made a number field itself, and the boxes of a week say yes and stay as they were.
        if (toolkit == Chromium && snap.Role == "Spinner" && Run(() => client.GetAttributesAsync(r), TimeSpan.FromSeconds(1))?.GetValueOrDefault("tag") != "input")
            return new ToolExecResult(false, $"{snap.Role} \"{snap.Title}\" has to be typed into");
        var (app, title, _) = ResolveFront();
        if (IsBlocked(app, title)) return new ToolExecResult(false, "Blocked by Privacy Shield");

        bool ok = Run(async () =>
        {
            var ifaces = await client.GetInterfacesAsync(r).ConfigureAwait(false);
            // The number of a spin field counts at once. Its text counts only once the field has been left.
            if (snap.Role == "Spinner" && ifaces.Contains("org.a11y.atspi.Value") && NumberFor(value, snap.Value) is { } number && await client.SetCurrentValueAsync(r, number).ConfigureAwait(false))
                return true;
            if (ifaces.Contains("org.a11y.atspi.EditableText") && await client.SetTextContentsAsync(r, value ?? string.Empty).ConfigureAwait(false))
                return true;
            if (ifaces.Contains("org.a11y.atspi.Value") && double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d))
                return await client.SetCurrentValueAsync(r, d).ConfigureAwait(false);
            return false;
        }, TimeSpan.FromSeconds(3));
        return ok
            ? new ToolExecResult(true, $"Set {snap.Role} \"{snap.Title}\"")
            : new ToolExecResult(false, $"{snap.Role} \"{snap.Title}\" does not accept a value");
    }

    /// <summary>
    /// The file dialog of GTK 4 completes the folders of a path while it is typed, and a piece of a folder's name stays behind
    /// the whole path: "note.txt" becomes "note.txte/".
    /// </summary>
    public void KeepOnlyTyped(AXNodeSnapshot field, string text)
    {
        if (RefOf(field) is not { } at || ToolkitOf(at) != Gtk4 || field.Title == SensitiveFields.Title || GetClient() is not { } client) return;
        int typed = text.EnumerateRunes().Count();
        Run(async () =>
        {
            int all = await client.GetCharacterCountAsync(at).ConfigureAwait(false);
            return all > typed && await client.GetTextAsync(at, 0, typed).ConfigureAwait(false) == text &&
                await client.GetSelectionAsync(at).ConfigureAwait(false) is null && await client.DeleteTextAsync(at, typed, all).ConfigureAwait(false);
        }, TimeSpan.FromSeconds(1));
    }

    /// <summary>The number that a field is to show, such as 0.5" or 80 %. Null for anything else, and with another unit than the field has.</summary>
    internal static double? NumberFor(string? value, string? shown)
    {
        var (number, unit) = Parts(value);
        if (unit.Length > 0 && !string.Equals(unit, Parts(shown).Unit, StringComparison.OrdinalIgnoreCase)) return null;
        return double.TryParse(number, System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out double n) ? n : null;

        static (string Number, string Unit) Parts(string? text)
        {
            text = (text ?? string.Empty).Trim();
            int end = 0;
            while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] is '.' or ',' or '-' or '+')) end++;
            return (text[..end], text[end..].Trim());
        }
    }

    public PressOutcome BackgroundPress(PointD globalPoint)
    {
        var client = GetClient();
        if (client is null || _session.IsWayland) return PressOutcome.NotPressed;
        var (app, title, _) = ResolveFront();
        if (app.Pid <= 0 || IsBlocked(app, title)) return PressOutcome.NotPressed;
        var found = Run<(AtspiRef Ref, int Action)?>(async () =>
        {
            var frame = await FindFrontFrameAsync(client, app, title).ConfigureAwait(false);
            if (frame is not { } root) return null;
            AtspiRef current = client.Gtk4Of(root.Bus) is not null && ReadAt(app, globalPoint) is { } known ? known.Ref : root;
            for (int i = 0; i < 24 && client.Gtk4Of(root.Bus) is null; i++)
            {
                var hit = await client.GetAccessibleAtPointAsync(current, (int)Math.Round(globalPoint.X), (int)Math.Round(globalPoint.Y), 0).ConfigureAwait(false);
                if (hit is not { } h || h == current) break;
                current = h;
            }
            if (current == root) return null;
            string role = await client.GetRoleNameAsync(current).ConfigureAwait(false);
            if (AtspiRoles.IsPasswordRole(role)) return null;
            string? toolkit;
            lock (_lock) _woken.TryGetValue(current.Bus, out toolkit);
            return await PressActionAsync(client, current, toolkit: toolkit).ConfigureAwait(false) is { } action ? (current, action) : null;
        }, TimeSpan.FromSeconds(2));
        return found is { } target ? PressOnce(client, target.Ref, target.Action) : PressOutcome.NotPressed;
    }

    public AXNodeSnapshot? FindBestMatch(string query, AccessibilitySnapshot? snapshot = null)
    {
        string q = (query ?? string.Empty).Trim();
        if (q.Length == 0) return null;
        var snap = snapshot ?? CaptureFrontmostSnapshot(maxElements: 100, maxDepth: 12);
        if (snap.IsPrivacyBlocked || snap.Nodes.Count == 0) return null;
        return snap.Nodes.FirstOrDefault(n => n.Title.Equals(q, StringComparison.OrdinalIgnoreCase))
               ?? snap.Nodes.FirstOrDefault(n => n.Title.StartsWith(q, StringComparison.OrdinalIgnoreCase))
               ?? snap.Nodes.FirstOrDefault(n => n.Title.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    public AXNodeSnapshot? FindBestTextField(string query, AccessibilitySnapshot? snapshot = null)
    {
        string q = (query ?? string.Empty).Trim();
        var snap = snapshot ?? CaptureFrontmostSnapshot(maxElements: 90, maxDepth: 12);
        if (snap.IsPrivacyBlocked) return null;
        var inputs = snap.Nodes.Where(n => n.Role is "Edit" or "Document" or "ComboBox" or "Spinner").ToList();
        if (inputs.Count == 0) return null;
        if (q.Length == 0) return inputs.FirstOrDefault(n => n.IsFocused) ?? inputs[0];
        return inputs.FirstOrDefault(n => n.Title.Contains(q, StringComparison.OrdinalIgnoreCase))
               ?? inputs.FirstOrDefault(n => (n.Value ?? string.Empty).Contains(q, StringComparison.OrdinalIgnoreCase))
               ?? inputs.FirstOrDefault(n => n.IsFocused)
               ?? inputs[0];
    }

    // ---------------- windows ----------------

    public string? WhyWindowsStay =>
        _desktop is null || _session.IsWayland && GetFrontmostApp().MainWindowHandle == IntPtr.Zero ? "Windows can only be moved here with Super + Left or Right, because this is a Wayland session" : null;

    /// <summary>A film, a call or a presentation, for example. False where the desktop doesn't tell.</summary>
    public bool HasFullScreenAppInFront => _desktop is { } desktop && desktop.ActiveWindow() is var front and not 0 && desktop.IsFullScreen(front);

    public WindowPlacement? PlacementOf(IntPtr window)
    {
        nuint id = (nuint)(long)window;
        if (_desktop is null || _desktop.Describe(id) is not { Frame: { } frame } about || WorkAreaFor(id) is not { IsEmpty: false } area) return null;
        return new(frame, area, _desktop.IsFullScreen(id), about.Hidden);
    }

    public void PlaceWindow(IntPtr window, RectD frame)
    {
        nuint id = (nuint)(long)window;
        if (WorkAreaFor(id) == frame) _desktop?.SetMaximized(id, true);
        else _desktop?.MoveResize(id, frame);
    }

    public bool LeaveFullScreen(IntPtr window)
    {
        _desktop?.SetFullScreen((nuint)(long)window, false);
        return _desktop is not null;
    }

    public bool EnterFullScreen(IntPtr window)
    {
        _desktop?.SetFullScreen((nuint)(long)window, true);
        return _desktop is not null;
    }

    private RectD? WorkAreaFor(nuint window)
    {
        if (_desktop is null) return null;
        var monitors = _desktop.Connection.Monitors();
        var frame = _desktop.Connection.GetWindowFrameRect(window);
        RectD monitor = monitors[0].Bounds;
        if (frame is { } f)
        {
            var center = f.Center;
            foreach (var (b, _) in monitors)
                if (b.Contains(center)) { monitor = b; break; }
        }
        var work = _desktop.WorkArea();
        // _NET_WORKAREA spans all monitors; intersect it with the window's monitor.
        if (work is { } w)
        {
            var inter = w.Intersect(monitor);
            if (!inter.IsEmpty) return inter;
        }
        return monitor;
    }

    public bool FillFrontmostWindowIfCompact(int pid)
    {
        if (_desktop is null) return false;
        var (app, title, _) = ResolveFront();
        if (app.Pid <= 0 || (pid > 0 && app.Pid != pid) || app.MainWindowHandle == IntPtr.Zero) return false;
        if (IsBlocked(app, title)) return false;
        nuint win = (nuint)(long)app.MainWindowHandle;
        if (_desktop.IsMaximized(win)) return false;
        var frame = _desktop.Connection.GetWindowFrameRect(win);
        var work = WorkAreaFor(win);
        if (frame is not { } f || work is not { } wa) return false;
        if (f.Width >= wa.Width * 0.72 && f.Height >= wa.Height * 0.72) return false;
        _desktop.SetMaximized(win, true);
        return true;
    }

    public void ActivateWindow(IntPtr hwnd, string? processName = null)
    {
        if (_desktop is null) return;
        try
        {
            if (hwnd != IntPtr.Zero)
            {
                _desktop.Activate((nuint)(long)hwnd);
                return;
            }
            if (string.IsNullOrWhiteSpace(processName)) return;
            string want = PrivacyAppPolicy.NormalizeProcessName(processName);
            foreach (var w in _desktop.VisibleWindowsTopDown())
            {
                string proc = PrivacyAppPolicy.NormalizeProcessName(AppIdentity.ProcessName(w.Pid));
                if (proc == want || proc.StartsWith(want, StringComparison.Ordinal) ||
                    w.WmInstance.Equals(want, StringComparison.OrdinalIgnoreCase) || w.WmClass.Equals(want, StringComparison.OrdinalIgnoreCase))
                {
                    _desktop.Activate(w.Id);
                    return;
                }
            }
        }
        catch
        {
        }
    }

    /// <summary>Brings the foremost window of a process forward that has <paramref name="title"/> in its title. False when it has none.</summary>
    internal bool BringForward(int pid, string title)
    {
        if (_desktop is null || pid <= 0) return false;
        try
        {
            if (_desktop.WindowsTopDown().Find(w => w.Pid == pid && w.Title.Contains(title, StringComparison.OrdinalIgnoreCase)) is not { } window) return false;
            if (_desktop.ActiveWindow() != window.Id) _desktop.Activate(window.Id);
            return true;
        }
        catch
        {
            // The list of windows can change while it is read.
            return false;
        }
    }

    /// <summary>
    /// The windows of an installed app, or with no app those that have the title <paramref name="title"/>, from front to
    /// back and the minimized ones last.
    /// </summary>
    internal List<OpenWindow> WindowsOf(DesktopEntry? entry, string title)
    {
        var found = new List<OpenWindow>();
        if (_desktop is null) return found;
        try
        {
            var entries = SafeEntries();
            foreach (var w in _desktop.WindowsTopDown())
            {
                string process = AppIdentity.ProcessName(w.Pid);
                bool isMeant = entry is null ? OpenWindows.IsTitle(w.Title, title) : AppIdentity.IsWindowOf(entry, w.WmInstance, w.WmClass, process, entries);
                if (!isMeant) continue;
                found.Add(new OpenWindow(w.Title, AppOf(w, process, entries)));
            }
        }
        catch
        {
            // The list of windows can change while it is read: then the app is started, as if none were open.
        }
        return found;
    }

    public IReadOnlyList<OpenWindow> SwitchableWindows()
    {
        // On Wayland the list lacks every app that does not go through X11, so its order would be wrong.
        if (_desktop is null || _session.IsWayland) return [];
        try
        {
            var entries = SafeEntries();
            return [.. _desktop.WindowsTopDown()
                .Where(w => w.Pid != Environment.ProcessId && _desktop.IsOfApp(w.Id))
                .Select(w => new OpenWindow(w.Title, AppOf(w, AppIdentity.ProcessName(w.Pid), entries)))];
        }
        catch
        {
            return [];
        }
    }

    public OpenWindow? WindowNow(OpenWindow window)
    {
        nuint id = (nuint)(long)window.App.MainWindowHandle;
        if (_desktop is null || id == 0) return null;
        try
        {
            // A closed window has no frame any more.
            return _desktop.Describe(id) is { Frame: not null } now && now.Pid == window.App.Pid && _desktop.IsOfApp(id) ? window with { Title = now.Title } : null;
        }
        catch
        {
            return null;
        }
    }

    public double? ScreenCovered(RectD? part = null)
    {
        if (_desktop is null) return null;
        try
        {
            if (_desktop.IsShowingDesktop()) return 0;
            if (_session.IsWayland) return null;
            var pointer = _desktop.Connection.PointerPosition(out _);
            var monitors = _desktop.Connection.Monitors();
            var screen = monitors.Select(static m => m.Bounds).FirstOrDefault(b => b.Contains(pointer), monitors[0].Bounds);
            return DesktopCommand.CoveredShare(
                _desktop.VisibleWindowsTopDown(w => w.Pid != Environment.ProcessId && _desktop.IsOfApp(w.Id) && _desktop.IsOnThisWorkspace(w.Id)).Select(static w => w.Frame!.Value),
                part ?? screen);
        }
        catch
        {
            return null;
        }
    }

    public bool ShowDesktop() => _desktop?.ShowDesktop() == true;

    // GNOME's overview. What other desktops have in its place cannot be asked for in a way they share.
    private const string Shell = "org.gnome.Shell", ShellPath = "/org/gnome/Shell", IsInOverview = "OverviewActive";
    private static readonly TimeSpan ShellAnswers = TimeSpan.FromMilliseconds(700);

    public bool ShowAllWindows() => PutOverview(true);

    public bool LeaveAllWindows() => PutOverview(false);

    private static bool PutOverview(bool isOn) => AskShell(async bus =>
    {
        await bus.SetBoolPropertyAsync(Shell, ShellPath, Shell, IsInOverview, isOn, ShellAnswers).ConfigureAwait(false);
        return true;
    }) == true;

    public bool? IsShowingAllWindows() => AskShell(async bus =>
        await bus.GetPropertyAsync(Shell, ShellPath, Shell, IsInOverview, ShellAnswers).ConfigureAwait(false) is { Type: VariantValueType.Bool } on ? on.GetBool() : null);

    private static bool? AskShell(Func<DBusConnection, Task<bool?>> ask)
    {
        try
        {
            return Task.Run(async () =>
            {
                using var bus = await DBusConnection.ConnectSessionAsync().ConfigureAwait(false);
                return bus is null || !await bus.NameHasOwnerAsync(Shell, ShellAnswers).ConfigureAwait(false) ? null : await ask(bus).ConfigureAwait(false);
            }).GetAwaiter().GetResult();
        }
        catch
        {
            return null;
        }
    }

    public bool MinimizeWindows()
    {
        if (_desktop is null) return false;
        var open = _desktop.WindowsTopDown().Where(w => !w.Hidden && w.Pid != Environment.ProcessId && _desktop.IsOfApp(w.Id) && _desktop.IsOnThisWorkspace(w.Id)).ToList();
        foreach (var window in open) _desktop.Minimize(window.Id);
        return open.Count > 0;
    }

    public void MinimizeOtherApps(int pid)
    {
        if (_desktop is null) return;
        foreach (var window in _desktop.WindowsTopDown().Where(w => w.Pid != pid && !w.Hidden && w.Pid != Environment.ProcessId && _desktop.IsOfApp(w.Id) && _desktop.IsOnThisWorkspace(w.Id)).ToList())
            _desktop.Minimize(window.Id);
    }

    private static RunningAppInfo AppOf(X11WindowInfo window, string process, IReadOnlyList<DesktopEntry> entries) =>
        new(window.Pid, AppIdentity.FriendlyName(window.WmInstance, window.WmClass, process, entries), process.Length > 0 ? process : window.WmInstance, (IntPtr)(long)window.Id);

    /// <summary>Every visible window as (title, app, frame), for the Privacy Shield and the window text reader.</summary>
    public List<(string Title, RunningAppInfo App, RectD Frame)> VisibleWindows()
    {
        // The live frame buffer asks for this on every frame; the window list rarely changes faster than this.
        lock (_lock)
        {
            if (_windowsCache is { } wc && Environment.TickCount64 - wc.At < 300) return wc.Windows;
        }
        var list = new List<(string, RunningAppInfo, RectD)>();
        if (_desktop is null) return list;
        try
        {
            var entries = SafeEntries();
            foreach (var w in _desktop.VisibleWindowsTopDown())
            {
                string proc = AppIdentity.ProcessName(w.Pid);
                string name = AppIdentity.FriendlyName(w.WmInstance, w.WmClass, proc, entries);
                list.Add((w.Title, new RunningAppInfo(w.Pid, name, proc.Length > 0 ? proc : w.WmInstance, (IntPtr)(long)w.Id), w.Frame!.Value));
            }
        }
        catch
        {
        }
        lock (_lock) _windowsCache = (Environment.TickCount64, list);
        return list;
    }

    /// <summary>
    /// The address of the page in the front window of browser <paramref name="app"/>, for
    /// <see cref="SensitiveSiteGuard"/>: the "DocURL" (Firefox) or "URI" (Chromium) attribute of the window's web
    /// document over AT-SPI. Reads only the address, never the page. Unknown when AT-SPI cannot tell.
    /// </summary>
    public BrowserTabAddress ReadFrontTabAddress(RunningAppInfo app)
    {
        var client = GetClient();
        if (client is null || app.Pid <= 0) return BrowserTabAddress.Unknown;
        return Run(() => ReadFrontTabAddressAsync(client, app), TimeSpan.FromMilliseconds(1500));
    }

    /// <summary>The address of the page that one window of a browser shows, also when it is not in front.</summary>
    public BrowserTabAddress ReadTabAddress(OpenWindow window)
    {
        if (GetClient() is not { } client || window.App.Pid <= 0) return BrowserTabAddress.Unknown;
        if (_desktop is null)
        {
            var frame = WindowsWithoutPlace().Find(w => w.Window.App.MainWindowHandle == window.App.MainWindowHandle).Frame;
            return frame.IsNull ? BrowserTabAddress.Unknown : Run(() => ReadTabAddressAsync(client, frame), TimeSpan.FromMilliseconds(1500));
        }
        return Run(async () => await FindFrameAsync(client, window).ConfigureAwait(false) is { } frame
            ? await ReadTabAddressAsync(client, frame).ConfigureAwait(false) : BrowserTabAddress.Unknown, TimeSpan.FromMilliseconds(1500));
    }

    /// <summary>A window of an app, by its title. Of several that have the same one it is the one that is where the window is.</summary>
    private async Task<AtspiRef?> FindFrameAsync(AtspiClient client, OpenWindow window)
    {
        if (ResolveFront().App.MainWindowHandle == window.App.MainWindowHandle) return await FindFrontFrameAsync(client, window.App, window.Title).ConfigureAwait(false);
        var named = new List<AtspiRef>();
        foreach (var app in await client.GetChildrenAsync(AtspiRef.Desktop).ConfigureAwait(false))
        {
            if (await client.GetProcessIdAsync(app.Bus).ConfigureAwait(false) != window.App.Pid) continue;
            foreach (var frame in (await client.GetChildrenAsync(app).ConfigureAwait(false)).Take(20))
                if (await client.GetNameAsync(frame).ConfigureAwait(false) == window.Title) named.Add(frame);
        }
        if (named.Count < 2 || _desktop?.Connection.GetWindowFrameRect((nuint)(long)window.App.MainWindowHandle) is not { } there) return named.Count > 0 ? named[0] : null;
        AtspiRef? nearest = null;
        double least = double.MaxValue;
        foreach (var frame in named)
        {
            if (await client.GetExtentsAsync(frame, 0).ConfigureAwait(false) is not { } at) continue;
            double distance = Math.Abs(at.X - there.X) + Math.Abs(at.Y - there.Y) + Math.Abs(at.Width - there.Width) + Math.Abs(at.Height - there.Height);
            if (distance < least) (nearest, least) = (frame, distance);
        }
        return nearest;
    }

    private async Task<BrowserTabAddress> ReadFrontTabAddressAsync(AtspiClient client, RunningAppInfo app)
    {
        var front = ResolveFront();
        string title = front.App.Pid == app.Pid ? front.Title : string.Empty;
        return await FindFrontFrameAsync(client, app, title).ConfigureAwait(false) is { } frame
            ? await ReadTabAddressAsync(client, frame).ConfigureAwait(false) : BrowserTabAddress.Unknown;
    }

    private static async Task<BrowserTabAddress> ReadTabAddressAsync(AtspiClient client, AtspiRef root)
    {
        var sw = Stopwatch.StartNew();
        var queue = new Queue<(AtspiRef Node, int Depth)>();
        queue.Enqueue((root, 0));
        int visited = 0;
        while (queue.Count > 0 && visited < 400 && sw.ElapsedMilliseconds < 1000)
        {
            var (node, depth) = queue.Dequeue();
            visited++;
            string role = await client.GetRoleNameAsync(node).ConfigureAwait(false);
            if (role is "document web" or "document frame")
            {
                if (depth > 0)
                {
                    ulong st = await client.GetStatesAsync(node).ConfigureAwait(false);
                    if (!AtspiState.Has(st, AtspiState.Showing)) continue;
                }
                foreach (var name in new[] { "DocURL", "URI" })
                {
                    string url = (await client.GetDocumentAttributeAsync(node, name).ConfigureAwait(false)).Trim();
                    if (url.Length > 0) return new BrowserTabAddress(url, Known: true);
                }
                // The browser shows the page but not its address: keep looking (a frame may be first).
                continue;
            }
            if (depth < 14)
            {
                foreach (var child in (await client.GetFewChildrenAsync(node).ConfigureAwait(false)).Take(40))
                    queue.Enqueue((child, depth + 1));
            }
        }
        return BrowserTabAddress.Unknown;
    }

    /// <summary>All the text of the window in front, also what is off screen. Null when it must not be read.</summary>
    public async Task<Benson.Core.Brain.TextPassage.Node?> ReadPassagesAsync(CancellationToken ct)
    {
        if (GetClient() is not { } client) return null;
        var (app, title, _) = ResolveFront();
        if (app.Pid <= 0 || IsBlocked(app, title) || await FindFrontFrameAsync(client, app, title).ConfigureAwait(false) is not { } frame) return null;
        return await new AtspiPassageReader(client, ct).ReadAsync(frame).ConfigureAwait(false);
    }

    /// <summary>Text of the frontmost window's document or focused text area, for read_text.</summary>
    public async Task<string?> ReadFrontmostDocumentTextAsync(int maxChars, CancellationToken ct)
    {
        var client = GetClient();
        if (client is null) return null;
        var (app, title, _) = ResolveFront();
        if (app.Pid <= 0 || IsBlocked(app, title)) return null;
        var frame = await FindFrontFrameAsync(client, app, title).ConfigureAwait(false);
        if (frame is not { } root) return null;

        var sw = Stopwatch.StartNew();
        var queue = new Queue<(AtspiRef, int)>();
        queue.Enqueue((root, 0));
        var parts = new List<string>();
        int total = 0;
        int visited = 0;
        while (queue.Count > 0 && visited < 1500 && sw.ElapsedMilliseconds < 2500 && total < maxChars)
        {
            ct.ThrowIfCancellationRequested();
            var (node, depth) = queue.Dequeue();
            visited++;
            var roleT = client.GetRoleNameAsync(node);
            var stateT = client.GetStatesAsync(node);
            await Task.WhenAll(roleT, stateT).ConfigureAwait(false);
            string role = roleT.Result;
            ulong st = stateT.Result;
            if (depth > 0 && !AtspiState.Has(st, AtspiState.Showing)) continue;
            if (AtspiRoles.IsPasswordRole(role)) continue;
            // A row of GTK 4 is called by all that is in it, also by what a field there does not show. Its words come with its parts.
            bool isMadeOfParts = role is "list item" or "table cell" && client.Gtk4Of(node.Bus) is not null;
            if (!isMadeOfParts && role is "text" or "paragraph" or "heading" or "label" or "static" or "link" or "list item" or "table cell" or "terminal" or "entry")
            {
                int count = await client.GetCharacterCountAsync(node).ConfigureAwait(false);
                string text = count > 0
                    ? await client.GetTextAsync(node, 0, Math.Min(count, maxChars - total)).ConfigureAwait(false)
                    : await client.GetNameAsync(node).ConfigureAwait(false);
                // Remove the object-replacement characters that stand for embedded children.
                text = text.Replace("\uFFFC", string.Empty, StringComparison.Ordinal).Trim();
                if (text.Length > 0 && !(role == "entry" && SensitiveFields.Suggests(text)))
                {
                    parts.Add(text);
                    total += text.Length + 1;
                }
                if (role is "terminal" or "entry") continue;
            }
            if (depth < 40)
                foreach (var c in (await client.GetFewChildrenAsync(node).ConfigureAwait(false)).Take(200))
                    queue.Enqueue((c, depth + 1));
        }
        if (parts.Count == 0) return null;
        string joined = string.Join("\n", parts);
        return joined.Length > maxChars ? joined[..maxChars] : joined;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _atspi?.Dispose(); } catch { }
    }
}
