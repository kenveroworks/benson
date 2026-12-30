using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Linux.Platform.AtSpi;

internal sealed partial class LinuxAccessibilityEngine
{
    private const string Chromium = "Chromium", Qt = "Qt", Gecko = "Gecko", Gtk4 = "GTK"; // GTK 3 is "gtk"
    /// <summary>What the apps that have been asked to publish their controls are built with, by their names on the bus.</summary>
    private readonly Dictionary<string, string> _woken = new(StringComparer.Ordinal);
    private (AtspiRef Sheet, int Pid)? _sheet;
    private List<AtspiNode> _pages = [], _inPageOrder = [], _openLists = [];
    /// <summary>What a window of Chromium was made of when it was last read: its uppermost parts, and in its order the page and the controls that show.</summary>
    private sealed record BrowserReading(AtspiRef Window, List<AtspiRef> Top, List<AtspiRef> Shown);
    private BrowserReading? _browser;
    /// <summary>What was last read of a GTK 4 window, and its parts that are listed under another name than they give, with that name.</summary>
    private sealed record Gtk4Reading(long At, int Pid, RectD? Frame, List<AtspiNode> Nodes, List<AtspiNode> OpenOver);
    private Gtk4Reading? _gtk4;
    private Dictionary<string, string> _calls = [];
    /// <summary>A window that a nudge did not help. It is as it says.</summary>
    private (nuint, RectD) _staysHigh;

    private uint Coords => _session.IsWayland ? 1u : 0u;

    /// <summary>Reads the front window with the menus and dialogs that are open over it. Null when there is none.</summary>
    private async Task<(WindowReading Reading, AtspiWindowReader Reader)?> ReadFrontWindowAsync(AtspiClient client, RunningAppInfo app, string title, RectD? windowFrame, bool readSheets = true)
    {
        if (await FindFrontFrameAsync(client, app, title).ConfigureAwait(false) is not { } front) return null;
        await client.WakeAsync(front).ConfigureAwait(false);
        bool justWoken;
        string? toolkit;
        lock (_lock) justWoken = !_woken.TryGetValue(front.Bus, out toolkit);
        if (justWoken)
        {
            toolkit = await client.GetToolkitAsync(front).ConfigureAwait(false);
            lock (_lock)
            {
                if (_woken.Count > 400) _woken.Clear();
                _woken[front.Bus] = toolkit;
            }
        }
        bool chromium = toolkit == Chromium;
        var top = chromium ? await client.GetChildrenAsync(front).ConfigureAwait(false) : [];
        var (over, under) = await OtherWindowsAsync(client, front, chromium).ConfigureAwait(false);
        List<AtspiRef> windows = [front, .. over, .. under];

        var reader = NewReader();
        var reading = await reader.ReadAsync(windows, under.Count, searchable: chromium, justWoken).ConfigureAwait(false);
        if (await FoundItsMenuBarAsync(client, reading, app).ConfigureAwait(false))
        {
            reader = NewReader();
            reading = await reader.ReadAsync(windows, under.Count, searchable: chromium, justWoken: false).ConfigureAwait(false);
        }
        lock (_lock)
        {
            _sheet = reading.Sheet is { } sheet ? (sheet, app.Pid) : null;
            (_pages, _inPageOrder, _openLists) = (reading.Pages, reading.InPageOrder, reading.OpenLists);
            _browser = chromium ? new(front, top, reading.PageAndControls) : null;
        }
        return (reading, reader);

        AtspiWindowReader NewReader()
        {
            var gtk4 = client.Gtk4Of(front.Bus);
            Func<List<(nuint Window, RectD Frame)>>? popups = _session.IsWayland || _desktop is not { } desktop ? null
                : gtk4 is null ? desktop.OpenPopups
                : () => [.. desktop.OpenPopups().Where(p => desktop.WindowPid(p.Window) == app.Pid)];
            return new(client, windowFrame, Coords, readSheets, popups) { IsQt = toolkit == Qt, Gtk4 = gtk4 };
        }
    }

    /// <summary>
    /// LibreOffice forgets the menu bar when it says where the rest of its window is, until the mouse moves over it. All
    /// it says is too high by that much: a row and a half of a sheet. True when it was so and is right now.
    /// </summary>
    private async Task<bool> FoundItsMenuBarAsync(AtspiClient client, WindowReading reading, RunningAppInfo app)
    {
        if (_session.IsWayland || _desktop is null || app.MainWindowHandle == IntPtr.Zero) return false;
        if (reading.Nodes.Find(n => n.RoleName == "root pane") is not { } inside) return false;
        nuint handle = (nuint)(long)app.MainWindowHandle;
        if (_desktop.Connection.GetWindowRootRect(handle) is not { } window || _staysHigh == (handle, window)) return false;
        if (await client.GetExtentsAsync(inside.Ref, Coords).ConfigureAwait(false) is not { } says || !ForgetsItsMenuBar(says, window)) return false;
        _desktop.Connection.NudgePointer(window);
        for (int i = 0; i < 12; i++)
        {
            await Task.Delay(10).ConfigureAwait(false);
            if (await client.GetExtentsAsync(inside.Ref, Coords).ConfigureAwait(false) is { } now && now.Y > says.Y) return true;
        }
        _staysHigh = (handle, window);
        return false;
    }

    /// <summary>What is under the menu bar says that it starts where the window does, and is shorter by the height of a menu bar.</summary>
    internal static bool ForgetsItsMenuBar(RectD inside, RectD window) =>
        Math.Abs(inside.X - window.X) <= 1 && Math.Abs(inside.Y - window.Y) <= 1 && Math.Abs(inside.Width - window.Width) <= 1 && window.Height - inside.Height is >= 12 and <= 80;

    /// <summary>
    /// The app's menus, lists and dialogs that are windows of their own. When a dialog is in use, the app's other dialogs
    /// are those it was opened from, and lie under it. Only a menu or a list can be open over it.
    /// </summary>
    private async Task<(List<AtspiRef> Over, List<AtspiRef> Under)> OtherWindowsAsync(AtspiClient client, AtspiRef front, bool chromium)
    {
        if (await client.GetApplicationAsync(front).ConfigureAwait(false) is not { } app) return ([], []);
        if (client.Gtk4Of(front.Bus) is not null) return await OtherGtk4WindowsAsync(client, app, front).ConfigureAwait(false);
        bool isDialog = AtspiWindowReader.IsDialogRole(await client.GetRoleNameAsync(front).ConfigureAwait(false));
        var others = (await client.GetChildrenAsync(app).ConfigureAwait(false)).Where(w => w != front).Take(24).ToList();
        var open = await Task.WhenAll(others.Select(async w =>
        {
            var role = client.GetRoleNameAsync(w);
            var states = client.GetStatesAsync(w);
            string r = await role.ConfigureAwait(false);
            if (!AtspiState.Has(await states.ConfigureAwait(false), AtspiState.Showing)) return 0;
            if (chromium && r == "frame") return await IsPopupAsync(client, w).ConfigureAwait(false) ? 1 : 0;
            return AtspiWindowReader.IsMenuOrList(r) ? 1 : !AtspiWindowReader.IsDialogRole(r) ? 0 : isDialog ? -1 : 1;
        })).ConfigureAwait(false);
        return (others.Where((_, i) => open[i] > 0).ToList(), others.Where((_, i) => open[i] < 0).ToList());
    }

    /// <summary>The other dialogs of a GTK 4 app. Of each it has to be known which window on screen it is, or nobody can tell where its parts are.</summary>
    private async Task<(List<AtspiRef> Over, List<AtspiRef> Under)> OtherGtk4WindowsAsync(AtspiClient client, AtspiRef app, AtspiRef front)
    {
        if (client.Places is not { } places || _desktop is not { } desktop) return ([], []);
        async Task<bool> IsDialogAsync(AtspiRef w) =>
            await client.GetStatesAsync(w).ConfigureAwait(false) is var states && AtspiState.Has(states, AtspiState.Showing) &&
            (AtspiState.Has(states, AtspiState.Modal) || AtspiWindowReader.IsDialogRole(await client.GetRoleNameAsync(w).ConfigureAwait(false)));

        var dialogs = new List<AtspiRef>();
        var taken = new HashSet<nuint>();
        if (places.HomeOf(front) is { } home) taken.Add(home.Window);
        foreach (var w in (await client.GetChildrenAsync(app).ConfigureAwait(false)).Where(w => w != front).Take(24))
        {
            if (!await IsDialogAsync(w).ConfigureAwait(false) || await client.GetExtentsAsync(w, 1).ConfigureAwait(false) is not { } told) continue;
            string name = await client.GetNameAsync(w).ConfigureAwait(false);
            var pid = await client.GetProcessIdAsync(w.Bus).ConfigureAwait(false);
            foreach (var on in VisibleWindows().Where(v => v.App.Pid == pid && (name.Length == 0 || v.Title == name)))
            {
                nuint window = (nuint)(long)on.App.MainWindowHandle;
                int scale = desktop.Connection.GetWindowWithoutShadow(window) is { } there ? Gtk4Places.ScaleOf(told, there) : 0;
                if (scale == 0 || !taken.Add(window)) continue;
                places.Put(w, new Gtk4Places.Home(window, 0, 0, scale));
                dialogs.Add(w);
                break;
            }
        }
        return dialogs.Count > 0 && await IsDialogAsync(front).ConfigureAwait(false) ? ([], dialogs) : (dialogs, []);
    }

    /// <summary>Chromium's menus and lists are windows without a title that the window manager does not know.</summary>
    private async Task<bool> IsPopupAsync(AtspiClient client, AtspiRef frame)
    {
        if ((await client.GetNameAsync(frame).ConfigureAwait(false)).Trim().Length > 0) return false;
        if (_session.IsWayland || await client.GetExtentsAsync(frame, Coords).ConfigureAwait(false) is not { } box) return true;
        bool IsHere(RectD? at) => at is { } r && Math.Abs(r.X - box.X) + Math.Abs(r.Y - box.Y) <= 8 && Math.Abs(r.Width - box.Width) + Math.Abs(r.Height - box.Height) <= 8;
        // A window that draws its own shadow says that it is as large as that.
        return !VisibleWindows().Exists(w => IsHere(w.Frame) || IsHere(_desktop?.Connection.GetWindowRootRect((nuint)(long)w.App.MainWindowHandle)));
    }

    public AccessibilitySnapshot Reread(AccessibilitySnapshot last, int maxElements = 90, IReadOnlySet<string>? excludedAppNames = null) =>
        Capture(maxElements, excludedAppNames, last);

    /// <summary>The object that has the keyboard: the deepest one that says so, because what it is in may say it too.</summary>
    private async Task<AtspiNode?> FindFocusAsync(AtspiClient client, RunningAppInfo app, string title)
    {
        if (await FocusInGtk4Async(client, app).ConfigureAwait(false) is { } known) return known;
        if (await FindFrontFrameAsync(client, app, title).ConfigureAwait(false) is not { } front) return null;
        string? toolkit;
        lock (_lock) _woken.TryGetValue(front.Bus, out toolkit);
        if (toolkit == Chromium)
        {
            if (await FocusInBrowserAsync(client, front).ConfigureAwait(false) is not { } at) return null;
            var node = new AtspiNode { Ref = at };
            await new AtspiWindowReader(client, null, Coords).DescribeAsync([node], withChildCount: false).ConfigureAwait(false);
            return node;
        }
        return await ReadFrontWindowAsync(client, app, title, null, readSheets: false).ConfigureAwait(false) is { } read
            ? read.Reading.Nodes.Where(n => n.Is(AtspiState.Focused) && n.RoleName.Length > 0).MaxBy(n => n.Depth)
            : null;
    }

    private async Task<AtspiRef?> FocusInBrowserAsync(AtspiClient client, AtspiRef front)
    {
        var top = await client.GetChildrenAsync(front).ConfigureAwait(false);
        BrowserReading? read;
        lock (_lock) read = _browser;
        // A dialog of the page takes its place in the window, and what is behind it says what it said before.
        bool isTheSame = read is not null && read.Window == front && read.Top.SequenceEqual(top);
        return await KeyboardInBrowserAsync(front, top, isTheSame ? read!.Shown : [], client.GetStatesAsync,
            async part => AtspiWindowReader.IsDialogRole(await client.GetRoleNameAsync(part).ConfigureAwait(false)),
            (part, atMost) => client.FindAsync(part, [], AtspiState.Focused, inState: true, atMost)).ConfigureAwait(false);
    }

    /// <summary>
    /// What has the keyboard in a window of Chromium, where several things can say so. A field of the page does while the
    /// address bar has it, and a button of a note such as "Restore pages?" does while the page has it. The browser's own bars
    /// come first in the window and its notes last, and a dialog that is in use says that it is active.
    /// </summary>
    /// <param name="shown">
    /// What showed of the window at the last look, in its order. To ask these takes a few milliseconds, to search a long page a
    /// fifth of a second and more.
    /// </param>
    /// <param name="focusedIn">What says in there that it has the keyboard, in the order of the window, at most so many.</param>
    internal static async Task<AtspiRef?> KeyboardInBrowserAsync(AtspiRef window, IReadOnlyList<AtspiRef> top, IReadOnlyList<AtspiRef> shown,
        Func<AtspiRef, Task<ulong>> statesOf, Func<AtspiRef, Task<bool>> isDialog, Func<AtspiRef, int, Task<List<AtspiRef>?>> focusedIn)
    {
        foreach (var (part, states) in top.Zip(await StatesOfAsync(top).ConfigureAwait(false)))
            if (AtspiState.Has(states, AtspiState.Active) && await isDialog(part).ConfigureAwait(false))
                return await focusedIn(part, 12).ConfigureAwait(false) is { Count: > 0 } inIt ? inIt[^1] : part;
        int first = Array.FindIndex(await StatesOfAsync(shown).ConfigureAwait(false), s => AtspiState.Has(s, AtspiState.Focused));
        if (first >= 0) return shown[first];
        return await focusedIn(window, 1).ConfigureAwait(false) is [var found, ..] ? found : null;

        Task<ulong[]> StatesOfAsync(IEnumerable<AtspiRef> some) => Task.WhenAll(some.Select(statesOf));
    }

    /// <summary>
    /// What has the keyboard in a GTK 4 window, when the last reading has seen it. Only one thing says so there, and to ask
    /// those that can have it takes a fraction of a reading. Null when it is something new, or in another window.
    /// </summary>
    private async Task<AtspiNode?> FocusInGtk4Async(AtspiClient client, RunningAppInfo app)
    {
        Gtk4Reading? read;
        lock (_lock) read = _gtk4;
        if (read is null || read.Pid != app.Pid) return null;
        // Most often it is still where it was.
        foreach (var some in read.Nodes.Where(n => n.Is(AtspiState.Focused) || AtspiRoles.Classify(n.RoleName, n.Is(AtspiState.Editable)).Kind == AtspiRoleKind.Interactive).GroupBy(n => n.Is(AtspiState.Focused)).OrderByDescending(g => g.Key))
        {
            var states = await Task.WhenAll(some.Select(n => client.GetStatesAsync(n.Ref))).ConfigureAwait(false);
            foreach (var (n, now) in some.Zip(states).Where(s => AtspiState.Has(s.Second, AtspiState.Focused)))
                return new AtspiNode { Ref = n.Ref, Name = n.Name, States = now, RoleName = await client.GetRoleNameAsync(n.Ref).ConfigureAwait(false) };
        }
        return null;
    }

    public bool? KeyboardTakesText()
    {
        // Asked while a press is moving the keyboard, so what was true a moment ago is of no use.
        var focus = FocusedElement(isFresh: true);
        if (focus.Ref is null || focus.Role.Length == 0) return null;
        if (focus.Password) return true;
        // A page that has the keyboard itself, and not a field in it, does nothing with typed text.
        if (focus.Role == "document web") return false;
        var info = AtspiRoles.Classify(focus.Role, editable: false);
        if (info.IsTextInput || (focus.Editable && focus.Role is "text" or "paragraph")) return true;
        return info.Role is "Button" or "CheckBox" or "RadioButton" or "Switch" or "Hyperlink" or "MenuItem" or "TabItem" or "Slider" or "Image" ||
               KeyTargetPolicy.IsFileManager(GetFrontmostApp()) ? false : null;
    }

    /// <summary>The AT-SPI role of what has the keyboard, empty when that is unknown.</summary>
    public string KeyboardRole() => FocusedElement(isFresh: true).Role;

    /// <summary>What the app of a control is built with, once one of its windows has been read.</summary>
    private string? ToolkitOf(AtspiRef r)
    {
        lock (_lock) return _woken.GetValueOrDefault(r.Bus);
    }

    private static AtspiRef? RefOf(AXNodeSnapshot node)
    {
        int slash = node.Key?.IndexOf('/') ?? -1;
        return slash > 0 ? new AtspiRef(node.Key![..slash], node.Key[slash..]) : null;
    }

    /// <summary>
    /// What a control that was listed as <paramref name="like"/> is called now. A tooltip or label stands in for a name that
    /// it does not have itself, a row is called by all its columns and knows only the first of them, and some drop-downs
    /// give their value, as does a button that shows what is chosen.
    /// </summary>
    internal static string NameNow(string own, AXNodeSnapshot like)
    {
        if (own.Trim().Length == 0 || like.Role is "ComboBox" or "MenuButton" || SensitiveFields.Hides(like.Role, own)) return like.Title;
        string now = PrivacyRedactor.RedactText(own.Trim());
        return like.Title.StartsWith(now + AtspiWindowReader.Column, StringComparison.Ordinal) ? like.Title : now.Length > 100 ? now[..100] : now;
    }

    private AXNodeSnapshot? Describe(AtspiNode n, AXNodeSnapshot like)
    {
        if (n.RoleName.Length == 0 || n.Is(AtspiState.Defunct) || n.Box is not { Width: >= 2, Height: >= 2 } box) return null;
        if (like.Within is { } within && !within.Contains(box.Center) && (box = box.Intersect(within)) is not { Width: >= AtspiWindowReader.LeastToPress, Height: >= AtspiWindowReader.LeastToPress }) return null;
        if (like is { Role: "Button", IsExpanded: true } && box.Height > like.H) box = box with { Height = like.H };
        var info = AtspiRoles.Classify(n.RoleName, n.Is(AtspiState.Editable));
        return like with
        {
            Title = NameNow(n.Name, like),
            // The visible part of a drop-down is a button that can be down or not, which is not what the drop-down says.
            Value = like.Role is "ComboBox" or "MenuButton" ? like.Value : OnOff(n, info.Role) ?? like.Value,
            X = (int)Math.Round(box.X),
            Y = (int)Math.Round(box.Y),
            W = (int)Math.Round(box.Width),
            H = (int)Math.Round(box.Height),
            IsFocused = n.Is(AtspiState.Focused),
            IsEnabled = IsUsable(n) || (like.Role == "ListItem" && AtspiRoles.IsDrawn(n.RoleName)),
            IsSelected = IsChosen(n),
            IsExpanded = IsOpen(n, like.Role)
        };
    }

    public ControlNow Refresh(AXNodeSnapshot node)
    {
        // On Wayland a control's place is known only inside its window, which a single control does not tell.
        if (RefOf(node) is not { } at || GetClient() is not { } client || _session.IsWayland) return ControlNow.Unknown;
        var now = new AtspiNode { Ref = at };
        bool read = Run(async () =>
        {
            var reader = new AtspiWindowReader(client, null, Coords);
            await Task.WhenAll(reader.DescribeAsync([now], withChildCount: false), reader.BoxesAsync([now])).ConfigureAwait(false);
            // A drop-down's list says more about it than it does itself, so that is left to a full reading.
            if (node.Role is "Edit" or "Spinner" && node.Title != "[Sensitive Field]" && !AtspiRoles.IsPasswordRole(now.RoleName) && await TextOfAsync(client, now).ConfigureAwait(false) is var (text, hint))
                node = node with { Value = text, Hint = FieldHint.Of(hint, node.Title), IsValueLeftOut = false };
            if (DateField.IsOne(node.Role) && node.Title != SensitiveFields.Title && await AtspiDates.ReadAsync(client, at).ConfigureAwait(false) is { } date)
            {
                node = node with { Value = DateField.Shown(date) };
                if (date.Boxes.Any(b => b.HasKeyboard)) now.States |= 1UL << AtspiState.Focused;
            }
            return true;
        }, TimeSpan.FromMilliseconds(500));
        if (!read) return ControlNow.Unknown;
        if (client.Gtk4Of(at.Bus) is not null)
        {
            lock (_lock)
                if (node.Key is { } key && _calls.TryGetValue(key, out var own) && (own.Length == 0 || own == now.Name.Trim())) now.Name = string.Empty;
            // Until 4.10 only a button that is down can be told from others.
            if (now.RoleName == "push button" && (now.Is(AtspiState.Pressed) || node.Value is "on" or "off")) now.RoleName = "toggle button";
        }
        return now.Is(AtspiState.Showing) && Describe(now, node) is { } fresh ? new ControlNow(true, fresh) : ControlNow.Gone;
    }

    public int? TextLength(AXNodeSnapshot field) =>
        RefOf(field) is { } at && GetClient() is { } client && Run(() => client.GetCharacterCountAsync(at), TimeSpan.FromMilliseconds(300)) is > 0 and var count ? count : null;

    public ToolExecResult Press(AXNodeSnapshot node, bool backgroundOnly = false) =>
        RefOf(node) is { } at ? Press(at, node) : Press(node.Id, backgroundOnly);

    public ToolExecResult SetValue(AXNodeSnapshot node, string value, bool backgroundOnly = false) =>
        RefOf(node) is { } at ? SetValue(at, node, value, backgroundOnly) : SetValue(node.Id, value, backgroundOnly);

    public bool ScrollIntoView(AXNodeSnapshot node) =>
        RefOf(node) is { } at && GetClient() is { } client && Run(() => client.ScrollIntoViewAsync(at), TimeSpan.FromSeconds(1));

    public IReadOnlyList<AXNodeSnapshot> FurtherDown(int atMost = 60)
    {
        List<AtspiNode> pages, inPageOrder, lists;
        List<AXNodeSnapshot> shown;
        AXNodeSnapshot? unfolded;
        lock (_lock)
        {
            (pages, inPageOrder, lists, shown) = (_pages, _inPageOrder, _openLists, [.. _cache.Values.Select(c => c.Snapshot).Where(n => n.InPopup)]);
            unfolded = _cache.Values.Select(c => c.Snapshot).FirstOrDefault(n => n is { Role: "ComboBox", IsExpanded: true, InPopup: false });
        }
        var (app, title, _) = ResolveFront();
        if (pages.Count + lists.Count == 0 || GetClient() is not { } client || IsBlocked(app, title)) return [];
        if (lists.Count > 0 && Run(() => RestOfAsync(client, lists, shown), TimeSpan.FromMilliseconds(700)) is { Count: > 0 } rest) return rest;
        // The window in which Chromium shows a page's drop-down has nothing in it. Its entries are all below the drop-down.
        if (unfolded is not null && OptionsOf(unfolded).Where(o => !shown.Exists(n => n.Key == o.Key)).ToList() is { Count: > 0 } options) return options;
        // The first page is the one the window shows; the others are frames inside it.
        return pages.Count == 0 ? [] : Run(() => OutsideViewAsync(client, pages[0], inPageOrder, atMost), TimeSpan.FromMilliseconds(700)) ?? [];
    }

    /// <summary>The entries of the lists that are open which one would have to scroll to.</summary>
    private static async Task<List<AXNodeSnapshot>> RestOfAsync(AtspiClient client, IReadOnlyList<AtspiNode> lists, IReadOnlyList<AXNodeSnapshot> shown)
    {
        // Some apps make a new object for an entry each time they are asked for it. Then it is known by its name.
        var known = shown.Select(n => n.Key).Concat(shown.Select(n => n.Title)).ToHashSet(StringComparer.Ordinal);
        var rest = new List<AXNodeSnapshot>();
        foreach (var list in lists.Where(l => l.Box is { Width: > 0, Height: > 0 }))
            rest.AddRange((await EntriesOfAsync(client, list).ConfigureAwait(false)).Select(n => Unseen(n, list.Box!.Value)).Where(n => !known.Contains(n.Key!) && !known.Contains(n.Title)));
        return rest;
    }

    /// <summary>
    /// The menu of a closed drop-down. GTK and Chromium choose from it when they are asked to, and the app or page hears of
    /// it as it does of a click. LibreOffice fills its lists only when they open.
    /// </summary>
    public IReadOnlyList<AXNodeSnapshot> OptionsOf(AXNodeSnapshot dropDown)
    {
        if (dropDown.Role != "ComboBox" || RefOf(dropDown) is not { } at || ToolkitOf(at) is Qt or Gecko || GetClient() is not { } client) return [];
        var (app, title, _) = ResolveFront();
        if (IsBlocked(app, title)) return [];
        return Run(async () =>
        {
            foreach (var part in await client.GetFewChildrenAsync(at, 8).ConfigureAwait(false))
                if (await client.GetRoleNameAsync(part).ConfigureAwait(false) == "menu")
                    return (await EntriesOfAsync(client, new AtspiNode { Ref = part, RoleName = "menu" }).ConfigureAwait(false)).Select(n => Unseen(n, dropDown.Frame)).ToList();
            return [];
        }, TimeSpan.FromMilliseconds(700)) ?? [];
    }

    /// <summary>All entries of a menu or list, also those that nobody sees. A submenu is one of them, and what is in it is not.</summary>
    private static async Task<List<AtspiNode>> EntriesOfAsync(AtspiClient client, AtspiNode list)
    {
        const int deepest = 8, most = 1000;
        var reader = new AtspiWindowReader(client, null, 0);
        var entries = new List<AtspiNode>();
        List<AtspiNode> level = [list];
        for (int depth = 0; depth < deepest && level.Count > 0 && entries.Count < most; depth++)
        {
            var parts = await Task.WhenAll(level.Take(80).Select(p => client.GetFewChildrenAsync(p.Ref, most))).ConfigureAwait(false);
            level = [.. parts.SelectMany((children, i) => children.Select(r => new AtspiNode { Ref = r, Parent = level[i] }))];
            await reader.DescribeAsync(level, withChildCount: false).ConfigureAwait(false);
            entries.AddRange(level.Where(n => AtspiRoles.IsEntry(n.RoleName, n.Parent!.RoleName) && n.Name.Trim().Length > 0));
            level.RemoveAll(n => AtspiRoles.IsEntry(n.RoleName, n.Parent!.RoleName) || AtspiRoles.Classify(n.RoleName, editable: false).IsLeaf);
        }
        return entries;
    }

    /// <summary>An entry without a place of its own. It has that of its list.</summary>
    private static AXNodeSnapshot Unseen(AtspiNode n, RectD list)
    {
        string title = PrivacyRedactor.RedactText(n.Name.Trim());
        return new AXNodeSnapshot(0, AtspiRoles.Classify(n.RoleName, editable: false).Role, title.Length > 100 ? title[..100] : title, null, (int)Math.Round(list.X), (int)Math.Round(list.Y),
            (int)Math.Round(list.Width), (int)Math.Round(list.Height), IsEnabled: IsUsable(n), IsSelected: IsChosen(n)) { Key = n.Ref.Bus + n.Ref.Path, InPopup = true, IsOutOfView = true };
    }

    public AXNodeSnapshot? FindCell(string address)
    {
        (AtspiRef Sheet, int Pid)? sheet;
        lock (_lock) sheet = _sheet;
        if (sheet is not { } s || CellAddress.Parse(address) is not { } at || GetClient() is not { } client || ResolveFront().App.Pid != s.Pid) return null;
        return Run(async () =>
        {
            if (await client.GetTableCellAsync(s.Sheet, at.Row, at.Column).ConfigureAwait(false) is not { } cell) return null;
            var box = client.GetExtentsAsync(cell, Coords);
            var frame = client.GetExtentsAsync(s.Sheet, Coords);
            var text = client.GetTextAsync(cell, 0, -1);
            if (await box.ConfigureAwait(false) is not { Width: >= 2, Height: >= 2 } b || await frame.ConfigureAwait(false) is not { } f || !f.Contains(b.Center)) return null;
            string says = PrivacyRedactor.RedactText((await text.ConfigureAwait(false)).Trim());
            return new AXNodeSnapshot(0, "Cell", at.ToString(), says.Length > 80 ? says[..80] : says, (int)Math.Round(b.X), (int)Math.Round(b.Y), (int)Math.Round(b.Width), (int)Math.Round(b.Height), IsEnabled: true) { Key = cell.Bus + cell.Path };
        }, TimeSpan.FromSeconds(1));
    }

    public bool? IsCellChosen()
    {
        (AtspiRef Sheet, int Pid)? sheet;
        lock (_lock) sheet = _sheet;
        if (sheet is not { } s || ResolveFront().App.Pid != s.Pid) return false;
        // The sheet itself has the keyboard then. While something is written in a cell, a paragraph in it does.
        return KeyboardRole() switch { "table" => true, "paragraph" or "" => null, _ => false };
    }

    public IReadOnlyList<WindowOnScreen> WindowsFromTop() =>
        [.. VisibleWindows().Select(w => new WindowOnScreen(w.App, w.Frame, w.Title, _desktop?.HidesWhatIsBehind((nuint)(long)w.App.MainWindowHandle) == true))];
}
