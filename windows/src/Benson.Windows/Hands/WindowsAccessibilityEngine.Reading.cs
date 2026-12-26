using System.Diagnostics;
using System.Runtime.InteropServices;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Windows.Native;

namespace Benson.Windows.Hands;

// Reading the window in front, and single controls again.
public sealed partial class WindowsAccessibilityEngine
{
    /// <summary>A browser tells what is on its page only once somebody has asked, and needs about half a second for that the first time.</summary>
    private const int FirstPageMs = 700;
    /// <summary>How long a reading may take. An app that is busy may never answer.</summary>
    private const int ReadingMs = 3000;
    /// <summary>
    /// A control that was listed stays known for so long. While a model thinks, the window is read many times, and what it
    /// chooses then may be off screen or gone by now.
    /// </summary>
    private const int KnownMs = 180_000;
    private const int MostKnown = 4000;

    /// <summary>The controls of the newest list, by their number in it.</summary>
    private readonly Dictionary<int, (ControlNode Node, AXNodeSnapshot Snapshot)> _listed = [];
    /// <summary>The controls that were listed lately, by key, and when each was seen last.</summary>
    private readonly Dictionary<string, (ControlNode Node, long At)> _known = new(StringComparer.Ordinal);
    private long _forgotAt;
    /// <summary>Apps that have been read before.</summary>
    private readonly HashSet<int> _woken = [];
    private ControlNode? _page;
    private IReadOnlyList<ControlNode> _openLists = [];
    /// <summary>What is open on a page and may have a list somewhere else on it.</summary>
    private IReadOnlyList<ControlNode> _openers = [];

    public AccessibilitySnapshot CaptureFrontmostSnapshot(int maxElements = 90, int maxDepth = 9, IReadOnlySet<string>? excludedAppNames = null) =>
        Capture(maxElements, excludedAppNames, null);

    public AccessibilitySnapshot Reread(AccessibilitySnapshot last, int maxElements = 90, IReadOnlySet<string>? excludedAppNames = null) =>
        Capture(maxElements, excludedAppNames, last);

    private AccessibilitySnapshot Capture(int maxElements, IReadOnlySet<string>? excludedAppNames, AccessibilitySnapshot? last)
    {
        int cap = Math.Clamp(maxElements, 1, ControlList.Most);
        var front = GetFrontmostApp();
        IntPtr window = front.MainWindowHandle;
        RectD? frame = window != IntPtr.Zero && Win32.TryGetVisibleWindowBounds(window, out var r) ? new RectD(r.Left, r.Top, r.Width, r.Height) : null;
        if (front.Pid <= 0 || window == IntPtr.Zero)
            return Publish(new AccessibilitySnapshot(front.Pid, front.AppName, front.ProcessName, string.Empty, frame, [], [], false, IsSecureInputEnabled()), null);

        string title = Win32.ReadWindowText(window);
        if (IsBlocked(front.AppName, front.ProcessName, front.Pid, title, excludedAppNames ?? GetLiveExcludedApps()))
            return Publish(new AccessibilitySnapshot(front.Pid, front.AppName, front.ProcessName, string.Empty, frame, [], [], IsPrivacyBlocked: true, IsSecureInput: IsSecureInputEnabled()), null);

        var empty = new AccessibilitySnapshot(front.Pid, front.AppName, front.ProcessName, title, frame, [], []) { IsIncomplete = true };
        // An app that Windows calls hung does not answer this either.
        if (Win32.IsHungAppWindow(window)) return Publish(empty, null);
        return InTime(() => Build(front, title, frame, cap, last), ReadingMs, (Snapshot: empty, Reading: null)) is var (snapshot, reading) && reading is not null
            ? Publish(snapshot, reading)
            : Publish(empty, null);
    }

    private (AccessibilitySnapshot Snapshot, ControlReading? Reading) Build(RunningAppInfo front, string title, RectD? frame, int cap, AccessibilitySnapshot? last)
    {
        try
        {
            var focused = Quietly(Uia.Focused);
            bool isSecure = focused is not null && IsSecretField(focused);
            var (root, reading) = ReadWindow(front, frame, cap, focused);
            reading = reading.WithDefaultButton(Uia.IsDefault);
            var secure = reading.SecureRects;
            // Only its own window tells of it, when the app keeps it out of the tree.
            if (isSecure && focused!.Box is { Width: >= 4, Height: >= 4 } box && !secure.Contains(box) && AppOf(focused).Pid == front.Pid) secure = [.. secure, box];

            string? grid = last is { Grid: not null } && last.Pid == front.Pid ? last.Grid : ReadSheet(root, reading, front.Pid);
            return (new AccessibilitySnapshot(front.Pid, front.AppName, front.ProcessName, title, frame, [.. reading.Controls.Select(c => c.Snapshot)], secure, false, isSecure)
            {
                Dialogs = reading.Dialogs,
                Grid = grid,
                PageFrame = reading.Page?.Box,
                IsPageLoading = IsLoading(reading.Page, front.MainWindowHandle, frame),
                DocumentFile = reading.DocumentFile
            }, reading);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException or TimeoutException)
        {
            return default;
        }
    }

    /// <summary>How long a window that had a page may be without one and still count as loading.</summary>
    private const int BetweenPagesMs = 10_000;
    private (IntPtr Window, long At) _pageSeen;

    private bool IsLoading(ControlNode? page, IntPtr window, RectD? frame)
    {
        long now = Environment.TickCount64;
        if (page is not null)
        {
            // Only a browser: other apps have a page in some corner that comes and goes.
            if (frame is { } whole && page.Box is { } box && box.Area * 2 > whole.Area) lock (_lock) _pageSeen = (window, now);
            return Uia.IsBusy(page);
        }
        // The old page is gone, and nothing of the new one has come.
        lock (_lock) return _pageSeen.Window == window && now - _pageSeen.At < BetweenPagesMs;
    }

    /// <summary>The time in which a page draws itself once, and then tells its new places.</summary>
    private const int PageFrameMs = 16;
    private (IntPtr Window, RectD Box) _pageAt;

    /// <summary>
    /// Chrome and Edge do not tell when something has finished sliding in: a panel keeps the place that it had when the
    /// slide began, often outside the window, and so is missing until something changes. Asked what is at a point, the
    /// page looks where everything is now. False when there is no page there.
    /// </summary>
    private bool AskThePage(IntPtr window)
    {
        (IntPtr Window, RectD Box) page;
        lock (_lock) page = _pageAt;
        if (page.Window != window || page.Box.IsEmpty) return false;
        Quietly(() => Uia.At(page.Box.Center));
        return true;
    }

    private (ControlNode Root, ControlReading Reading) ReadWindow(RunningAppInfo front, RectD? frame, int cap, ControlNode? focused = null)
    {
        IntPtr window = front.MainWindowHandle;
        bool isNew;
        lock (_lock) isNew = !_woken.Contains(front.Pid);
        var clock = Stopwatch.StartNew();
        bool hasAsked = AskThePage(window);
        while (true)
        {
            var windows = TopWindows();
            bool isChromium = false;
            var root = Uia.Read(window, w => IsOwnOverlay(w), isNew ? c => isChromium = c : null);
            foreach (var popup in PopupsOver(window, windows, root)) root.Add(popup);
            if (focused is { Type: UiaType.Menu or UiaType.MenuItem or UiaType.CheckBox or UiaType.RadioButton } && root.All().Any(n => n.IsPage))
                Quietly(() => HangingMenu.Complete(root, Uia.Upwards(focused), frame, m => Quietly(() => Uia.ChildrenOf(m)) ?? []) ? root : null);
            var reading = ControlTree.Read(root, cap, frame, [.. windows.Select(w => (nint)w.Handle)]);
            if (isNew && isChromium && !reading.PageHasContent && clock.ElapsedMilliseconds < FirstPageMs)
            {
                Thread.Sleep(60);
                continue;
            }
            lock (_lock)
            {
                if (_woken.Count > 400) _woken.Clear();
                _woken.Add(front.Pid);
                _pageAt = (window, reading.Page?.Box ?? default);
            }
            // The first time that this page is seen, or in this place.
            if (!hasAsked && AskThePage(window))
            {
                hasAsked = true;
                continue;
            }
            return (root, reading);
        }
    }

    /// <summary>Benson's own windows, and those that let every click through: labels and shadows that some apps put over themselves.</summary>
    private static bool IsOwnOverlay(IntPtr window)
    {
        _ = Win32.GetWindowThreadProcessId(window, out uint pid);
        // Of a window in a window, this style only says when it is drawn.
        return pid == (uint)Environment.ProcessId || (IsClickThrough(window) && Win32.GetAncestor(window, Win32.GA_ROOT) == window);
    }

    /// <summary>Menus and lists of the app that lie over its window without belonging to it, so that they are not in its tree.</summary>
    private static List<ControlNode> PopupsOver(IntPtr window, List<TopWindow> windows, ControlNode root)
    {
        int at = windows.FindIndex(w => w.Handle == window);
        if (at <= 0) return [];
        _ = Win32.GetWindowThreadProcessId(window, out uint pid);
        var over = windows.Take(at).Where(w => w.Pid == pid && !HasCaption(w.Handle) && !IsOwnOverlay(w.Handle)).ToList();
        if (over.Count == 0) return [];
        var inTree = root.All().Where(n => n.Window != IntPtr.Zero).Select(n => (IntPtr)n.Window).ToHashSet();
        var popups = new List<ControlNode>();
        foreach (var w in over.Where(w => !inTree.Contains(w.Handle)).Take(6))
            if (Quietly(() => Uia.Read(w.Handle, IsOwnOverlay)) is { } popup) popups.Add(popup);
        return popups;
    }

    private AccessibilitySnapshot Publish(AccessibilitySnapshot snapshot, ControlReading? reading)
    {
        lock (_lock)
        {
            _listed.Clear();
            _page = reading?.Page;
            _openLists = reading?.OpenLists ?? [];
            _openers = reading?.Page is null ? [] : [.. reading.Controls.Where(c => c.Snapshot is { IsExpanded: true, IsCovered: false } && c.Node.Type is UiaType.ComboBox or UiaType.Button or UiaType.Edit && !_openLists.Contains(c.Node)).Select(c => c.Node).Take(3)];
            if (reading is null) return snapshot;
            foreach (var (control, node) in reading.Controls) _listed[control.Id] = (node, control);
            Remember(reading.Controls.Select(c => c.Node));
        }
        return snapshot;
    }

    private void Remember(IEnumerable<ControlNode> nodes)
    {
        long now = Environment.TickCount64;
        foreach (var n in nodes) _known[n.Key] = (n, now);
        if (_known.Count <= MostKnown && now - _forgotAt < KnownMs / 10) return;
        _forgotAt = now;
        int keep = _known.Count > MostKnown ? KnownMs / 10 : KnownMs;
        foreach (string old in _known.Where(k => now - k.Value.At > keep).Select(k => k.Key).ToList()) _known.Remove(old);
    }

    private ControlNode? NodeOf(AXNodeSnapshot node)
    {
        if (node.Key is not { } key) return null;
        lock (_lock) return _known.TryGetValue(key, out var known) ? known.Node : null;
    }

    // ---------------- one control again ----------------

    public AXNodeSnapshot? CachedNode(int id)
    {
        (ControlNode Node, AXNodeSnapshot Snapshot) listed;
        lock (_lock)
        {
            if (!_listed.TryGetValue(id, out listed)) return null;
        }
        // So that a click follows a control that has moved since.
        try { return Again(listed.Node, listed.Snapshot) ?? listed.Snapshot; }
        catch { return listed.Snapshot; }
    }

    private AXNodeSnapshot? Again(ControlNode known, AXNodeSnapshot node)
    {
        (IntPtr Window, RectD Box) page;
        lock (_lock) page = _pageAt;
        if (page.Box.Contains(node.Center) && AskThePage(page.Window)) Thread.Sleep(PageFrameMs);
        var now = node.Role == "ComboBox" ? Uia.ReadAgainWithParts(known) : Uia.ReadAgain(known);
        return now is null ? null : ControlTree.ReadAgain(now, node);
    }

    public ControlNow Refresh(AXNodeSnapshot node)
    {
        if (NodeOf(node) is not { } known) return ControlNow.Unknown;
        try
        {
            return Again(known, node) is { } fresh ? new ControlNow(true, fresh) : ControlNow.Gone;
        }
        catch
        {
            return ControlNow.Unknown;
        }
    }

    /// <summary>The text has to be fetched to be counted, so that of a whole book is not.</summary>
    private const int MostCounted = 20_000;

    public int? TextLength(AXNodeSnapshot field)
    {
        // An empty field on a web page gives its label as its text, which is longer than many a message that was just sent.
        try { return NodeOf(field) is { } known && Uia.TextOf(known, MostCounted) is { Length: > 0 and < MostCounted } text && !Uia.IsEmptyField(known) ? text.Length : null; }
        catch { return null; }
    }

    public bool ScrollIntoView(AXNodeSnapshot node)
    {
        try { return NodeOf(node) is { } known && Uia.ScrollIntoView(known); }
        catch { return false; }
    }

    // ---------------- what one would have to scroll to ----------------

    /// <summary>How long looking below the visible part may take.</summary>
    private const int BelowMs = 400;
    private const int EntriesMs = 700, MostEntries = 1000;

    public IReadOnlyList<AXNodeSnapshot> FurtherDown(int atMost = 60)
    {
        ControlNode? page;
        IReadOnlyList<ControlNode> lists, openers;
        HashSet<string> shown;
        lock (_lock)
        {
            (page, lists, openers) = (_page, _openLists, _openers);
            shown = [.. _listed.Values.Select(l => l.Snapshot.Key).OfType<string>()];
        }
        if (lists.Count + openers.Count > 0 && InTime(() => RestOf([.. lists, .. openers.Select(o => Quietly(() => Uia.ListOpenedBy(o))).OfType<ControlNode>()], shown), EntriesMs, []) is { Count: > 0 } rest) return rest;
        if (page?.Box is not { Height: > 40 } seen) return [];
        try
        {
            double bottom = Math.Min(seen.Bottom, System.Windows.Forms.Screen.AllScreens.Max(s => s.Bounds.Bottom));
            var found = ControlTree.Below(Uia.Below(page, bottom, atMost, BelowMs), bottom, atMost);
            lock (_lock) Remember(found.Select(f => f.Node));
            return found.ConvertAll(f => f.Snapshot);
        }
        catch
        {
            return [];
        }
    }

    /// <summary>The entries of the lists that are open which one would have to scroll to.</summary>
    private List<AXNodeSnapshot> RestOf(IReadOnlyList<ControlNode> lists, HashSet<string> shown)
    {
        var rest = new List<AXNodeSnapshot>();
        foreach (var list in lists)
            if (EntriesOf(list) is ({ } entries, _))
                rest.AddRange(Known(ControlTree.Unseen(entries.Where(e => !shown.Contains(e.Key)), list.Box ?? default)));
        return rest;
    }

    private IEnumerable<AXNodeSnapshot> Known(List<(AXNodeSnapshot Snapshot, ControlNode Node)> found)
    {
        lock (_lock) Remember(found.Select(f => f.Node));
        return found.Select(f => f.Snapshot);
    }

    public IReadOnlyList<AXNodeSnapshot> OptionsOf(AXNodeSnapshot dropDown)
    {
        if (dropDown.Role != "ComboBox" || NodeOf(dropDown) is not { } known || !IsElementAllowed(known, out _)) return [];
        // Half a list is worse than none: what is not in it would count as not offered.
        return InTime(() => EntriesOf(known) is ({ } entries, true) ? [.. Known(ControlTree.Unseen(entries, dropDown.Frame))] : [], EntriesMs, new List<AXNodeSnapshot>());
    }

    private static (List<ControlNode>? Entries, bool IsWhole) EntriesOf(ControlNode list)
    {
        try { return Uia.EntriesOf(list, MostEntries, EntriesMs * 2 / 3); }
        catch { return (null, false); }
    }

    // ---------------- the windows on screen ----------------

    private readonly record struct TopWindow(IntPtr Handle, uint Pid, RectD Frame);

    /// <summary>The windows that can be seen, the top one first.</summary>
    private static List<TopWindow> TopWindows()
    {
        var windows = new List<TopWindow>();
        Win32.EnumWindows((window, _) =>
        {
            if (Win32.IsWindowVisible(window) && !Win32.IsIconic(window) && !Win32.IsWindowCloaked(window) &&
                Win32.TryGetVisibleWindowBounds(window, out var r) && r is { Width: > 1, Height: > 1 })
            {
                Win32.GetWindowThreadProcessId(window, out uint pid);
                windows.Add(new TopWindow(window, pid, new RectD(r.Left, r.Top, r.Width, r.Height)));
            }
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    public IReadOnlyList<WindowOnScreen> WindowsFromTop()
    {
        try
        {
            return [.. TopWindows().Where(w => !IsClickThrough(w.Handle)).Select(w =>
            {
                var (pid, process, app) = ResolveEffectiveWindowProcess(w.Handle);
                return new WindowOnScreen(new RunningAppInfo(pid, app, process, w.Handle), w.Frame);
            })];
        }
        catch
        {
            return [];
        }
    }

    /// <summary>The windows that Alt+Tab offers, the top one first and the minimized ones last.</summary>
    internal static List<OpenWindow> WindowsToSwitchTo()
    {
        var shown = new List<OpenWindow>();
        var minimized = new List<OpenWindow>();
        try
        {
            Win32.EnumWindows((window, _) =>
            {
                if (!Win32.IsWindowVisible(window) || Win32.IsWindowCloaked(window) || !IsOfferedByAltTab(window)) return true;
                var (pid, process, app) = ResolveEffectiveWindowProcess(window);
                if (pid == Environment.ProcessId) return true;
                (Win32.IsIconic(window) ? minimized : shown)
                    .Add(new OpenWindow(Win32.ReadWindowText(window), new RunningAppInfo(pid, app, process, window), WindowApp.IdOf(window, pid)));
                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // The app is started then, as if none were open.
        }
        return [.. shown, .. minimized];
    }

    private static bool IsOfferedByAltTab(IntPtr window)
    {
        uint style = unchecked((uint)Win32.GetWindowLongW(window, Win32.GWL_EXSTYLE));
        if ((style & Win32.WS_EX_APPWINDOW) != 0) return true;
        if ((style & (Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE)) != 0) return false;
        IntPtr owner = Win32.GetWindow(window, Win32.GW_OWNER);
        return owner == IntPtr.Zero || !Win32.IsWindowVisible(owner);
    }
}
