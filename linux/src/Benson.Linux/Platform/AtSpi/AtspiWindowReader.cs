using System.Diagnostics;
using Benson.Core.Accessibility;
using Benson.Core.Models;

namespace Benson.Linux.Platform.AtSpi;

/// <summary>One control as its app describes it.</summary>
internal sealed class AtspiNode
{
    public AtspiRef Ref;
    public AtspiNode? Parent;
    /// <summary>The hidden drop-down whose visible part this is. It knows the name.</summary>
    public AtspiNode? PartOf;
    public int Depth;
    public string RoleName = string.Empty;
    public string Name = string.Empty;
    public ulong States;
    public int ChildCount;
    public bool InPopup;
    /// <summary>The window it is in, counted from the back: 0 is the one the user works in, those above opened over it, and those below 0 lie under it.</summary>
    public int Layer;
    /// <summary>An open menu or dialog in the same window lies over it.</summary>
    public bool Covered;
    /// <summary>It is open, but neither it nor what is in it says so.</summary>
    public bool OpenUnsaid;
    /// <summary>The window in which a browser shows the list of a page's drop-down. It says nothing of what is in it.</summary>
    public bool IsListOfPage;
    /// <summary>What a drop-down is set to, when the app gave that as its name.</summary>
    public string? Says;
    public RectD? Box;
    /// <summary>The part of the window that it scrolls in.</summary>
    public RectD? Within;
    /// <summary>The program draws it itself, see <see cref="AtspiRoles.IsDrawnEntry"/>.</summary>
    public bool IsDrawn;

    // The rest is only known of the parts of GTK 4 windows.

    /// <summary>What is in it, in the order of the app.</summary>
    public List<AtspiNode> Parts = NoParts;
    private static readonly List<AtspiNode> NoParts = [];
    /// <summary>The name as the app told it. What it is listed under can be another.</summary>
    public string? Told;
    /// <summary>An open menu or list, which is a window of its own on screen.</summary>
    public bool IsPopover;
    /// <summary>A menu or list is open that belongs to it.</summary>
    public bool HasPopover;
    /// <summary>A dialog that is drawn in the window and lies over all of it.</summary>
    public bool IsSheet;
    /// <summary>Something else in the list already says it.</summary>
    public bool IsLeftOut;
    /// <summary>Where in the window its parts can be seen.</summary>
    public RectD? Area;
    /// <summary>The window it is in, and how far it lies there from where it says to be.</summary>
    public Gtk4Places.Home? Home;
    /// <summary>What it keeps free around its parts, which their places leave out, and how much that can be.</summary>
    public PointD Room;
    public double MostRoom;

    /// <summary>A dialog that lets nothing behind it be used until it is closed. A page only paints its own over itself.</summary>
    public bool Blocks => Is(AtspiState.Modal) && (Depth == 0 || IsSheet);

    public bool Is(int state) => AtspiState.Has(States, state);

    /// <summary>Whether something around it has this role.</summary>
    public bool IsIn(string roleName) => Around(roleName) is not null;

    public bool IsIn(AtspiNode other)
    {
        var up = Parent;
        while (up is not null && up != other) up = up.Parent;
        return up is not null;
    }

    /// <summary>The closest thing around it that has this role.</summary>
    public AtspiNode? Around(string roleName)
    {
        var up = Parent;
        while (up is not null && up.RoleName != roleName) up = up.Parent;
        return up;
    }
}

/// <summary>What one reading of a window found.</summary>
internal sealed class WindowReading
{
    public List<AtspiNode> Nodes { get; } = new(256);
    public List<AtspiNode> Dialogs { get; } = [];
    public List<AtspiNode> Pages { get; } = [];

    /// <summary>The app's own windows that are open over the front one: menus, lists, bubbles, dialogs.</summary>
    public List<AtspiNode> OpenOver { get; } = [];
    /// <summary>Of those the menus and lists.</summary>
    public List<AtspiNode> OpenLists { get; } = [];

    /// <summary>The spreadsheet in the window, if there is one, and its visible cells as text.</summary>
    public AtspiRef? Sheet { get; set; }
    public string? Grid { get; set; }

    /// <summary>The app did not answer everything in time.</summary>
    public bool Incomplete { get; set; }
}

/// <summary>
/// Reads the controls of one window. An ordinary window is walked level by level. A web page, and everything in a
/// Chromium app, is searched by the app itself in one call, because pages are deep and have thousands of parts. Of a
/// long list or a spreadsheet only the part on screen is read: an app makes an object for every child it is asked for,
/// and a sheet has a billion.
/// </summary>
internal sealed partial class AtspiWindowReader(AtspiClient client, RectD? window, uint coords, bool readSheets = true, Func<List<(nuint Window, RectD Frame)>>? openPopups = null)
{
    /// <summary>
    /// Qt calls a drop-down by its value, and gives the label only when asked what the drop-down is labelled by. What
    /// scrolls has no name of its own there, only that of any group.
    /// </summary>
    public bool IsQt { get; init; }

    private const int MaxNodes = 1500;
    private const int MaxDepth = 40;
    private List<(nuint Window, RectD Frame)>? _popups;
    // So many children of one thing are read one after the other. A list with more is read where it shows, and one that
    // makes an object for every child it is asked for from fewer on.
    private const int LongList = 200;
    private const int MadeOnDemand = 60;
    private const int MostOneByOne = 600;
    private const int DeadlineMs = 900;
    // An app answers everything that is waiting each time it looks at the bus, so many questions at once cost a
    // twentieth of what they cost one after another.
    private const int AtOnce = 80;

    public static readonly int[] PageControls = [7, 8, 11, 26, 32, 33, 35, 37, 40, 43, 44, 45, 51, 52, 56, 61, 62, 76, 77, 79, 88, 91, 129];
    private static readonly int[] PageWords = [29, 54, 81, 83, 116];
    private static readonly int[] PageParagraphs = [73];
    private static readonly int[] PagePopups = [2, 16, 33, 41, 98];
    private const int WebPage = 95;

    private readonly SemaphoreSlim _gate = new(AtOnce);
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private bool OutOfTime => _clock.ElapsedMilliseconds >= DeadlineMs;

    public static bool IsDialogRole(string role) => role is "dialog" or "alert" or "file chooser" or "color chooser" or "font chooser" or "option pane";

    public static bool IsMenuOrList(string role) => role is "menu" or "popup menu" or "list box" or "window";

    private static bool OpensOverTheWindow(string role) => IsDialogRole(role) || IsMenuOrList(role);

    /// <summary>
    /// A menu, a list or suggestions of a Chromium app: a window without a title, smaller than the one that the user works in.
    /// To Chromium they are all "frames".
    /// </summary>
    internal static bool IsPopupFrame(AtspiNode w, RectD? window) =>
        w.RoleName == "frame" && w.Name.Trim().Length == 0 && (w.Layer > 0 || (window is { } main && w.Box is { Width: > 0, Height: > 0 } box && (box.Width < main.Width - 40 || box.Height < main.Height - 40)));

    /// <summary>The first window is the one in use. The last ones lie under it, and the later one of two opened later.</summary>
    internal static int LayerOf(int index, int windows, int under) => index < windows - under ? index : index - windows;

    /// <param name="under">How many of the windows, counted from the last, lie under the first.</param>
    /// <param name="searchable">The app can search its own windows quickly, so nothing needs to be walked.</param>
    /// <param name="justWoken">The app has only now been told to publish its controls and needs a moment for it.</param>
    public async Task<WindowReading> ReadAsync(IReadOnlyList<AtspiRef> windows, int under, bool searchable, bool justWoken)
    {
        if (Gtk4 is { } version) return await ReadGtk4Async(windows, under, version).ConfigureAwait(false);
        var reading = new WindowReading();
        var longLists = new List<AtspiNode>();
        var level = windows.Select((w, i) => new AtspiNode { Ref = w, Layer = LayerOf(i, windows.Count, under) }).ToList();
        reading.OpenOver.AddRange(under > 0 ? level : level.Skip(1));
        if (searchable)
        {
            await Task.WhenAll(DescribeAsync(level, withChildCount: false), BoxesAsync(level)).ConfigureAwait(false);
            reading.Nodes.AddRange(level);
            if (IsPopupFrame(level[0], window)) LayOnTop(reading, level);
            foreach (var w in level)
            {
                if (IsDialogRole(w.RoleName)) reading.Dialogs.Add(w);
                bool isPopup = IsPopupFrame(w, window);
                w.InPopup = isPopup;
                int before = reading.Nodes.Count;
                await SearchAsync(reading, w, justWoken && w == level[0]).ConfigureAwait(false);
                if (isPopup) KeepWhatShows(reading, w, before);
            }
            foreach (var w in level.Where(w => w.InPopup && !reading.OpenLists.Contains(w))) PlaceEntries(reading, w);
            await NameFromTooltipOrLabelAsync(reading.Nodes).ConfigureAwait(false);
            return reading;
        }

        while (level.Count > 0 && reading.Nodes.Count < MaxNodes)
        {
            if (level.Count > MaxNodes - reading.Nodes.Count) level = level[..(MaxNodes - reading.Nodes.Count)];
            if (!await InTimeAsync(DescribeAsync(level, withChildCount: true)).ConfigureAwait(false))
            {
                reading.Incomplete = true;
                break;
            }
            foreach (var n in level)
            {
                if (n.OpenUnsaid) n.States |= 1UL << AtspiState.Showing;
                if (!n.Is(AtspiState.Editable) && AtspiRoles.IsDrawnEntry(n.RoleName, n.Name, n.ChildCount, n.Is(AtspiState.Selectable) || n.Is(AtspiState.Focusable))) (n.RoleName, n.IsDrawn) = ("list item", true);
            }
            await FindOpenMenusAsync(level).ConfigureAwait(false);
            if (level[0].Depth == 0)
            {
                if (IsMenuOrList(level[0].RoleName)) LayOnTop(reading, level);
                reading.OpenLists.AddRange(level.Where(w => IsMenuOrList(w.RoleName)));
            }
            reading.Nodes.AddRange(level);
            // Every object has a role. One without gave no answer: the app is busy, or the object has just gone.
            if (level.Count(n => n.RoleName.Length == 0) * 4 > level.Count) reading.Incomplete = true;

            var parents = new List<AtspiNode>();
            foreach (var n in level)
            {
                if (IsDialogRole(n.RoleName) && n.Is(AtspiState.Showing)) reading.Dialogs.Add(n);
                if (!HasPartsToRead(n)) continue;
                if (n.RoleName == "document web") reading.Pages.Add(n);
                else if (n.ChildCount > LongList || (n.Is(AtspiState.ManagesDescendants) && n.ChildCount > MadeOnDemand)) longLists.Add(n);
                else parents.Add(n);
            }

            var children = Task.WhenAll(parents.Select(p => LimitedAsync(() => ChildrenAsync(p, justWoken && p.Depth == 0))));
            if (!await InTimeAsync(children).ConfigureAwait(false))
            {
                reading.Incomplete = true;
                break;
            }
            level = [];
            for (int i = 0; i < parents.Count; i++)
            {
                var p = parents[i];
                bool popup = p.InPopup || OpensOverTheWindow(p.RoleName);
                foreach (var child in children.Result[i].Take(LongList))
                    level.Add(new AtspiNode { Ref = child, Parent = p, Depth = p.Depth + 1, InPopup = popup, Layer = p.Layer, OpenUnsaid = p.OpenUnsaid && p.RoleName == "popup menu" });
            }
        }

        foreach (var page in reading.Pages.Take(4).ToList()) await SearchAsync(reading, page, justWoken).ConfigureAwait(false);
        foreach (var list in longLists.Take(3)) await ReadLongListAsync(reading, list).ConfigureAwait(false);
        JoinDropDowns(reading.Nodes);
        if (IsQt)
            foreach (var list in reading.Nodes.Where(n => n.RoleName == "combo box" && n.Name.Length > 0)) (list.Says, list.Name) = (list.Name, string.Empty);
        await NameFromTooltipOrLabelAsync(reading.Nodes).ConfigureAwait(false);
        NameRows(reading.Nodes);
        return reading;
    }

    /// <summary>A list that has opened can have the keyboard, and then it is the first of the windows. It still lies over the others.</summary>
    private static void LayOnTop(WindowReading reading, List<AtspiNode> windows)
    {
        windows[0].Layer = windows.Count;
        reading.OpenOver.Add(windows[0]);
    }

    /// <summary>
    /// Leaves of a menu or list what can be seen of it. Its window is wider than that, by a shadow and by the field that the
    /// suggestions are for. One that holds only words, such as a tooltip or the address of a link, is no list and covers nothing.
    /// </summary>
    internal static void KeepWhatShows(WindowReading reading, AtspiNode popup, int before)
    {
        var parts = reading.Nodes[before..];
        reading.Nodes.RemoveRange(before, parts.Count);
        if (popup.Box is { Width: > 0, Height: > 0 } window) parts.RemoveAll(n => n.Box is not { } box || !window.Contains(box.Center));
        var controls = parts.Where(n => n.Name.Trim().Length > 0 && AtspiRoles.Classify(n.RoleName, n.Is(AtspiState.Editable)).Kind == AtspiRoleKind.Interactive).ToList();
        if (controls.Count == 0) return;
        popup.Box = controls.Select(n => n.Box!.Value).Aggregate((a, b) => a.Union(b));
        reading.OpenLists.Add(popup);
        reading.Nodes.AddRange(parts);
    }

    /// <summary>
    /// Chromium says of the entries of a page's drop-down where they would be if its list had room for all of them and could
    /// not scroll. When it has not, nobody knows where they are, and they are told by their names only.
    /// </summary>
    internal static void PlaceEntries(WindowReading reading, AtspiNode popup)
    {
        if (popup.Box is not { Width: > 0, Height: > 0 } window) return;
        var entries = reading.Nodes.Where(n => n.InPopup && n.Layer < popup.Layer && n.RoleName == "menu item" && n.Box is { } b && b.Center.X >= window.X && b.Center.X <= window.X + window.Width).ToList();
        bool Shows(AtspiNode n) => window.Contains(n.Box!.Value.Center);
        if (!entries.Exists(Shows)) return;
        popup.IsListOfPage = true;
        if (!entries.TrueForAll(Shows)) reading.Nodes.RemoveAll(entries.Contains);
        else foreach (var n in entries) n.Layer = popup.Layer;
    }

    internal static bool HasPartsToRead(AtspiNode n)
    {
        if (n.Depth >= MaxDepth || n.ChildCount <= 0 || n.Is(AtspiState.Defunct)) return false;
        if (n.Depth > 0 && !n.Is(AtspiState.Showing)) return false;
        if (AtspiRoles.IsPasswordRole(n.RoleName)) return false;
        var info = AtspiRoles.Classify(n.RoleName, n.Is(AtspiState.Editable));
        // A label can hold the box that it is for, and a status bar its buttons.
        if ((info.IsLeaf && info.Kind != AtspiRoleKind.ContentLeaf && !HasUnfolded(n)) || info.Kind == AtspiRoleKind.Ignored) return false;
        // Closed menus and drop-downs list every item; walk them only when open. A menu of Qt holds one pop-up, see below.
        return info.Role is not ("MenuItem" or "ComboBox") || n.Is(AtspiState.Expanded) || n.Depth == 0 || (info.Role == "MenuItem" && n.ChildCount == 1) || IsOpenInGtk(n);
    }

    /// <summary>GTK says of an open menu only that it is selected. The menu of a right click is alone in a window of its own.</summary>
    private static bool IsOpenInGtk(AtspiNode n) => n.RoleName == "menu" && (n.Is(AtspiState.Selected) || n.Parent is { RoleName: "window" });

    /// <summary>A part of a window that folds away is told as a button, and what has unfolded under it as something in that button.</summary>
    private static bool HasUnfolded(AtspiNode n) => n.RoleName is "toggle button" or "push button" && n.Is(AtspiState.Expanded);

    /// <summary>Words that only repeat a part of those they stand in.</summary>
    internal static bool IsSaidAround(AtspiNode words)
    {
        string text = words.Name.Trim();
        for (var up = words.Parent; up is not null && AtspiRoles.Classify(up.RoleName, up.Is(AtspiState.Editable)).Kind == AtspiRoleKind.ContentLeaf; up = up.Parent)
            if (up.Name.Contains(text, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// Qt never says that a menu is open. Then there is a window on screen where its first command says to be, and as wide.
    /// </summary>
    private async Task FindOpenMenusAsync(List<AtspiNode> level)
    {
        if (openPopups is null) return;
        var silent = level.Where(n => n.RoleName == "popup menu" && n.ChildCount > 0 && n.Depth > 0 && !n.Is(AtspiState.Showing)).ToList();
        if (silent.Count == 0 || (_popups ??= openPopups()) is not { Count: > 0 } open) return;
        await Task.WhenAll(silent.Select(n => LimitedAsync(async () =>
        {
            if ((await client.GetFewChildrenAsync(n.Ref).ConfigureAwait(false)).FirstOrDefault() is { Path: not null } first && await client.GetExtentsAsync(first, coords).ConfigureAwait(false) is { Width: > 0 } box &&
                open.Exists(p => Math.Abs(p.Frame.X - box.X) <= 8 && Math.Abs(p.Frame.Y - box.Y) <= 12 && Math.Abs(p.Frame.Width - box.Width) <= 16))
            {
                n.OpenUnsaid = true;
                n.States |= 1UL << AtspiState.Showing;
            }
            return true;
        }))).ConfigureAwait(false);
    }

    private async Task<List<AtspiRef>> ChildrenAsync(AtspiNode parent, bool wait)
    {
        var children = await client.GetChildrenAsync(parent.Ref).ConfigureAwait(false);
        // An app that has just been told to publish its controls needs a moment to do it.
        while (wait && children.Count == 0 && _clock.ElapsedMilliseconds < DeadlineMs / 2)
        {
            await Task.Delay(15).ConfigureAwait(false);
            children = await client.GetChildrenAsync(parent.Ref).ConfigureAwait(false);
        }
        return children;
    }

    /// <summary>Everything on screen below a window or page, found by the app itself.</summary>
    private async Task SearchAsync(WindowReading reading, AtspiNode top, bool wait)
    {
        List<AtspiRef>? controls, words, pages;
        while (true)
        {
            var c = client.FindAsync(top.Ref, PageControls, AtspiState.Showing, inState: true, 260);
            var w = client.FindAsync(top.Ref, PageWords, AtspiState.Showing, inState: true, 160);
            var p = client.FindAsync(top.Ref, [WebPage], AtspiState.Showing, inState: true, 6);
            controls = await c.ConfigureAwait(false);
            words = await w.ConfigureAwait(false);
            pages = await p.ConfigureAwait(false);
            if (!wait || controls is null || OutOfTime) break;
            // The browser's own buttons are there at once, what is on the page comes later.
            var page = pages is { Count: > 0 } ? pages[0] : top.Ref;
            if (await client.FindAsync(page, [.. PageControls, .. PageWords], AtspiState.Showing, inState: true, 1).ConfigureAwait(false) is { Count: > 0 }) break;
            await Task.Delay(25).ConfigureAwait(false);
            if (_clock.ElapsedMilliseconds > DeadlineMs / 2) break;
        }
        if (controls is null)
        {
            reading.Incomplete = true;
            return;
        }
        var shown = (pages ?? []).Select(p => new AtspiNode { Ref = p, Depth = top.Depth + 1, RoleName = "document web", States = 1UL << AtspiState.Showing }).ToList();
        if (top.RoleName != "document web") reading.Pages.AddRange(shown);
        // Firefox keeps the words in the paragraph instead of in parts of their own.
        if (words is null or { Count: 0 }) words = await client.FindAsync(top.Ref, PageParagraphs, AtspiState.Showing, inState: true, 60).ConfigureAwait(false) ?? [];
        var popups = await client.FindAsync(top.Ref, PagePopups, AtspiState.Showing, inState: true, 12).ConfigureAwait(false) ?? [];

        bool inPopup = top.InPopup || OpensOverTheWindow(top.RoleName);
        var parts = controls.Select(r => new AtspiNode { Ref = r, Depth = top.Depth + 1, InPopup = inPopup, Layer = top.Layer }).ToList();
        var over = popups.Select(r => new AtspiNode { Ref = r, Depth = top.Depth + 1 }).ToList();
        var texts = words.Select(r => new AtspiNode { Ref = r, Depth = top.Depth + 1, InPopup = inPopup, Layer = top.Layer, RoleName = "static", States = 1UL << AtspiState.Showing | 1UL << AtspiState.Enabled }).ToList();
        // What is in an open menu or dialog is asked for: what lies behind it is in the same place.
        var within = Task.WhenAll(over.Select(o => LimitedAsync(async () =>
            await client.FindAsync(o.Ref, [.. PageControls, .. PageWords, .. PageParagraphs], AtspiState.Showing, inState: true, 260).ConfigureAwait(false) is { } inside ? inside.ToHashSet() : null)));
        var described = Task.WhenAll(
            within,
            DescribeAsync(parts, withChildCount: false),
            DescribeAsync(over, withChildCount: false),
            BoxesAsync(parts),
            BoxesAsync(over),
            DescribeAsync(shown.Take(1).ToList(), withChildCount: false),
            BoxesAsync(shown.Take(1).ToList()),
            Task.WhenAll(texts.Select(t => LimitedAsync(async () =>
            {
                t.Name = WithoutIcons(await client.GetNameAsync(t.Ref).ConfigureAwait(false));
                if (t.Name.Length == 0) t.Name = WithoutIcons(await client.GetTextAsync(t.Ref, 0, -1).ConfigureAwait(false));
                t.Box = await client.GetExtentsAsync(t.Ref, coords).ConfigureAwait(false);
                return true;
            }))));
        if (!await InTimeAsync(described, 300).ConfigureAwait(false))
        {
            reading.Incomplete = true;
            return;
        }

        reading.Dialogs.AddRange(over.Where(o => IsDialogRole(o.RoleName)));
        var sets = within.Result;
        foreach (var part in parts.Concat(texts))
        {
            if (part.Box is not { } box) continue;
            int inside = -1, above = -1;
            for (int i = 0; i < over.Count; i++)
            {
                bool isThere = over[i].Box is { } f && f.Contains(box.Center);
                if (sets[i]?.Contains(part.Ref) ?? isThere) inside = i;
                // A region for messages can be as large as the page and let everything through.
                else if (isThere && over[i].RoleName != "alert") above = i;
            }
            if (inside >= 0) part.InPopup = true;
            part.Covered = above > inside;
        }
        reading.Nodes.AddRange(parts);
        reading.Nodes.AddRange(WordsNotInControls(texts, parts));
    }

    /// <summary>The words that are not just the name of a button or link they sit in.</summary>
    internal static IEnumerable<AtspiNode> WordsNotInControls(IEnumerable<AtspiNode> words, IReadOnlyList<AtspiNode> controls)
    {
        var said = new HashSet<string>(StringComparer.Ordinal);
        foreach (var w in words)
        {
            string text = w.Name.Trim();
            if (text.Length == 0 || w.Box is not { } box) continue;
            if (controls.Any(c => c.Box is { } f && f.Contains(box.Center) && c.Name.Contains(text, StringComparison.OrdinalIgnoreCase))) continue;
            // A heading and the words in it are two objects with one text in one place.
            if (!said.Add($"{text}|{(int)(box.Center.Y / 12)}")) continue;
            yield return w;
        }
    }

    /// <summary>
    /// The part of a long list or spreadsheet that is on screen, found by asking what is under points along its left
    /// edge and along its first row.
    /// </summary>
    private async Task ReadLongListAsync(WindowReading reading, AtspiNode list)
    {
        if (!readSheets && list.ChildCount > 1_000_000)
        {
            reading.Sheet = list.Ref;
            return;
        }
        if (OutOfTime || await client.GetExtentsAsync(list.Ref, coords).ConfigureAwait(false) is not { Width: >= 20, Height: >= 20 } whole) return;
        double left = whole.X, top = whole.Y, right = whole.X + whole.Width, bottom = whole.Y + whole.Height;
        // One that has opened can hang out of the window that it belongs to.
        var itsWindow = list;
        while (itsWindow.Parent is { } up) itsWindow = up;
        if (itsWindow.Layer > 0) await BoxesAsync([itsWindow]).ConfigureAwait(false);
        if ((itsWindow.Layer > 0 ? itsWindow.Box : window) is { Width: > 0, Height: > 0 } w)
        {
            left = Math.Max(left, w.X);
            top = Math.Max(top, w.Y);
            right = Math.Min(right, w.X + w.Width);
            bottom = Math.Min(bottom, w.Y + w.Height);
        }
        if (right - left < 20 || bottom - top < 20) return;

        var down = await AlongAsync(list.Ref, Points(top + 5, bottom - 2, 9).Select(y => (left + 10, y))).ConfigureAwait(false);
        List<AtspiNode> across = [];
        if (down.Count == 0)
        {
            // LibreOffice's palettes and folders of icons do not say what lies under a point.
            if (list.ChildCount > MostOneByOne) return;
            down = await EntriesInAsync(list, new RectD(left, top, right - left, bottom - top)).ConfigureAwait(false);
        }
        else
        {
            double firstRow = down[0].Box?.Center.Y ?? top + 8;
            across = await AlongAsync(list.Ref, Points(left + 5, right - 2, 16).Select(x => (x, firstRow))).ConfigureAwait(false);
            var rows = down.Select(n => CellAddress.Parse(n.Name)?.Row).ToList();
            var columns = across.Select(n => CellAddress.Parse(n.Name)?.Column).ToList();
            if (rows.TrueForAll(r => r is not null) && columns.Count > 0 && columns.TrueForAll(c => c is not null))
            {
                reading.Sheet = list.Ref;
                reading.Grid = await SheetTextAsync(list, rows.Select(r => r!.Value).ToList(), columns.Select(c => c!.Value).ToList()).ConfigureAwait(false);
                return;
            }
        }

        var entries = await ListRowsAsync(list, down, across).ConfigureAwait(false);
        // They lie where their list lies: in front of the window when that has opened over it.
        foreach (var n in entries) (n.Parent, n.Layer, n.InPopup) = (list, list.Layer, list.InPopup);
        reading.Nodes.AddRange(entries);
    }

    /// <summary>The entries that lie in the part of a list that is on screen, asked for one by one.</summary>
    private async Task<List<AtspiNode>> EntriesInAsync(AtspiNode list, RectD shown)
    {
        var entries = (await client.GetChildrenAsync(list.Ref).ConfigureAwait(false)).Select(r => new AtspiNode { Ref = r }).ToList();
        await BoxesAsync(entries).ConfigureAwait(false);
        entries.RemoveAll(n => n.Box is not { } box || !shown.Contains(box.Center));
        await DescribeAsync(entries, withChildCount: false).ConfigureAwait(false);
        return entries;
    }

    private static IEnumerable<double> Points(double from, double to, double step)
    {
        for (double at = from; at <= to; at += step) yield return at;
    }

    /// <summary>
    /// The different cells under a line of points, in order, with their names and boxes. Told apart by those, because
    /// some apps make a new object for a cell each time they are asked for it.
    /// </summary>
    private async Task<List<AtspiNode>> AlongAsync(AtspiRef list, IEnumerable<(double X, double Y)> points)
    {
        var hits = await Task.WhenAll(points.Take(140).Select(p => LimitedAsync(() =>
            client.GetAccessibleAtPointAsync(list, (int)Math.Round(p.X), (int)Math.Round(p.Y), coords)))).ConfigureAwait(false);
        var cells = hits.Where(h => h is { } r && r != list).Select(h => h!.Value).Distinct().Select(r => new AtspiNode { Ref = r }).ToList();
        await Task.WhenAll(DescribeAsync(cells, withChildCount: false), BoxesAsync(cells)).ConfigureAwait(false);
        return cells.DistinctBy(c => (c.Name, c.Box)).ToList();
    }

    private async Task<string> SheetTextAsync(AtspiNode sheet, List<int> rows, List<int> columns)
    {
        const int rowsAtOnce = 6, budgetMs = 350;
        var from = Stopwatch.StartNew();
        var lines = new List<(int Row, List<(int Column, string Text)> Cells)>();
        for (int at = 0, empty = 0; at < rows.Count && empty < 2 && from.ElapsedMilliseconds < budgetMs; at += rowsAtOnce)
        {
            var some = rows.Skip(at).Take(rowsAtOnce).ToList();
            var texts = await Task.WhenAll(some.SelectMany(r => columns.Select(c => (Row: r, Column: c))).Select(cell => LimitedAsync(async () =>
            {
                if (await client.GetTableCellAsync(sheet.Ref, cell.Row, cell.Column).ConfigureAwait(false) is not { } at) return (cell.Row, cell.Column, Text: string.Empty);
                return (cell.Row, cell.Column, Text: await client.GetTextAsync(at, 0, -1).ConfigureAwait(false));
            }))).ConfigureAwait(false);
            var filled = texts.Where(t => !string.IsNullOrWhiteSpace(t.Text)).GroupBy(t => t.Row).Select(g => (g.Key, g.Select(t => (t.Column, t.Text.Trim())).ToList())).ToList();
            empty = filled.Count == 0 ? empty + 1 : 0;
            lines.AddRange(filled);
        }
        var chosen = await client.GetSelectedChildAsync(sheet.Ref).ConfigureAwait(false);
        string here = chosen is { } c ? await client.GetNameAsync(c).ConfigureAwait(false) : string.Empty;
        return SheetText.Write(sheet.Name, rows, columns, here, lines);
    }

    /// <summary>Between the columns in the name of a row.</summary>
    internal const string Column = " | ";

    /// <summary>One item per visible row of a file, message or track list, named by everything the row says.</summary>
    private async Task<List<AtspiNode>> ListRowsAsync(AtspiNode list, List<AtspiNode> down, List<AtspiNode> across)
    {
        var columns = new List<int>();
        foreach (var head in across.Take(8))
        {
            if (await client.GetIndexInParentAsync(head.Ref).ConfigureAwait(false) is { } i && await client.GetColumnAtIndexAsync(list.Ref, i).ConfigureAwait(false) is { } c && c >= 0 && !columns.Contains(c)) columns.Add(c);
        }
        await Task.WhenAll(down.Select(cell => LimitedAsync(async () =>
        {
            if (columns.Count < 2 || await client.GetIndexInParentAsync(cell.Ref).ConfigureAwait(false) is not { } i || await client.GetRowAtIndexAsync(list.Ref, i).ConfigureAwait(false) is not { } row || row < 0) return false;
            var said = new List<string>();
            foreach (int column in columns)
            {
                if (await client.GetTableCellAsync(list.Ref, row, column).ConfigureAwait(false) is { } at && WithoutIcons((await client.GetNameAsync(at).ConfigureAwait(false)).Trim()) is { Length: > 0 } text) said.Add(text);
            }
            if (said.Count > 0) cell.Name = string.Join(Column, said);
            return true;
        }))).ConfigureAwait(false);
        foreach (var cell in down)
        {
            cell.Depth = list.Depth + 1;
            cell.InPopup = list.InPopup;
            if (AtspiRoles.Classify(cell.RoleName, false).Kind != AtspiRoleKind.Interactive) cell.RoleName = "table row";
            cell.States |= 1UL << AtspiState.Showing;
        }
        return down;
    }

    /// <summary>
    /// LibreOffice makes a drop-down of a nameless button or field, and next to it lies the drop-down that the app says it
    /// is, which is nowhere on screen. They are one, and the hidden one has the label.
    /// </summary>
    internal static void JoinDropDowns(List<AtspiNode> nodes)
    {
        foreach (var hidden in nodes.Where(n => n.RoleName == "combo box" && !n.Is(AtspiState.Showing) && n.Parent?.Is(AtspiState.Showing) == true).ToList())
        {
            var beside = nodes.Where(n => n.Parent == hidden.Parent && n.Name.Trim().Length == 0 && n.Is(AtspiState.Showing)).ToList();
            // With a field to type in, the button next to it is only its arrow.
            if (beside.Find(n => n.RoleName is "text" or "entry") is { } field) field.PartOf = hidden;
            else if (beside.Find(n => n.RoleName == "toggle button") is { } button) (button.PartOf, button.RoleName) = (hidden, "combo box");
        }
    }

    /// <summary>
    /// A button and the narrow one beside it that opens its choices, as "Font Color" and the arrow for the palette. The two
    /// fill a group of their own, and every arrow is called "Menu". It is told as what it is: the options of that button.
    /// </summary>
    internal static void NameArrows(IEnumerable<AtspiNode> controls)
    {
        foreach (var group in controls.Where(n => n.Parent is { ChildCount: 2 }).GroupBy(n => n.Parent).Where(g => g.Count() == 2))
        {
            if (group.FirstOrDefault(n => n.RoleName == "toggle button") is not { Box: { } at } arrow || group.FirstOrDefault(n => n.RoleName == "push button") is not { Box: { } beside } main || main.Name.Trim().Length == 0) continue;
            bool isBeside = Math.Abs(at.X - beside.Right) <= 3 || Math.Abs(beside.X - at.Right) <= 3;
            if (isBeside && at.Width < beside.Width && Math.Abs(at.Y - beside.Y) <= 2 && Math.Abs(at.Height - beside.Height) <= 2) (arrow.Name, arrow.RoleName) = (main.Name.Trim() + ControlTree.ArrowMark, AtspiRoles.MenuButton);
        }
    }

    /// <summary>
    /// The row of a list often has no name, only words in it, as in the settings of GNOME. The first words are its name
    /// then, so that it can be told from the same words elsewhere and says that it is chosen. In a row with controls of
    /// its own the words are the label of one of these.
    /// </summary>
    internal static void NameRows(List<AtspiNode> nodes)
    {
        static bool IsRow(AtspiNode n) => n.RoleName is "list item" or "tree item" or "table row";
        static AtspiNode? RowAround(AtspiNode n)
        {
            var up = n.Parent;
            while (up is not null && !IsRow(up)) up = up.Parent;
            return up;
        }
        var parts = nodes.Where(n => !IsRow(n) && n.Is(AtspiState.Showing)).Select(n => (Node: n, Row: RowAround(n), AtspiRoles.Classify(n.RoleName, n.Is(AtspiState.Editable)).Kind))
            .Where(p => p.Row is not null && p.Row.Is(AtspiState.Showing) && p.Row.Name.Trim().Length == 0).ToList();
        foreach (var row in parts.GroupBy(p => p.Row!).ToList())
        {
            if (row.Any(p => p.Kind == AtspiRoleKind.Interactive) || row.FirstOrDefault(p => p.Kind == AtspiRoleKind.ContentLeaf && p.Node.RoleName is not "image" && p.Node.Name.Trim().Length >= 2).Node is not { } words) continue;
            row.Key.Name = words.Name.Trim();
            nodes.Remove(words);
        }
    }

    /// <summary>What a control scrolls in: outside of all of these it cannot be seen.</summary>
    public IEnumerable<AtspiNode> ScrollsIn(AtspiNode n)
    {
        for (var up = n.Parent; up is { Depth: > 0, IsPopover: false } && !(OpensOverTheWindow(up.RoleName) && up.RoleName != "list box"); up = up.Parent)
            if (up.RoleName is "scroll pane" or "viewport" or "tree" or "tree table" or "list" or "list box" or "table" || (IsQt && up.RoleName == "filler")) yield return up;
    }

    /// <summary>
    /// An app gives a row or a box that is half scrolled away with its whole frame, and the middle of that can be under the
    /// scroll bar or outside. What is left to see of it counts then. Returns those of which nothing is.
    /// </summary>
    public HashSet<AtspiNode> CutToWhatShows(IReadOnlyCollection<AtspiNode> controls)
    {
        var around = controls.SelectMany(c => ScrollsIn(c).Select(s => (Control: c, Place: s))).Where(p => p is { Control.Box: { IsEmpty: false }, Place.Box: { IsEmpty: false } }).ToList();
        // One that holds nothing of what is in it tells its place wrongly.
        var isRight = around.GroupBy(p => p.Place).Where(g => g.Any(p => g.Key.Box!.Value.Contains(p.Control.Box!.Value.Center))).Select(g => g.Key).ToHashSet();
        var hidden = new HashSet<AtspiNode>();
        foreach (var g in around.Where(p => isRight.Contains(p.Place)).GroupBy(p => p.Control))
        {
            var (control, box) = (g.Key, g.Key.Box!.Value);
            var within = g.Select(p => p.Place.Box!.Value).Aggregate((a, b) => a.Intersect(b));
            control.Within = within;
            if (within.Contains(box.Center)) continue;
            if (box.Intersect(within) is { Width: >= LeastToPress, Height: >= LeastToPress } rest) control.Box = rest;
            else hidden.Add(control);
        }
        return hidden;
    }

    /// <summary>The frame of what has unfolded goes round all that is in it. The button is only the line above that.</summary>
    public static void CutToTheLineAbove(IReadOnlyCollection<AtspiNode> controls)
    {
        static AtspiNode? ButtonAround(AtspiNode n)
        {
            var up = n.Parent;
            while (up is not null && !HasUnfolded(up)) up = up.Parent;
            return up;
        }
        foreach (var parts in controls.Where(c => c.Box is { IsEmpty: false }).GroupBy(ButtonAround))
            if (parts.Key is { Box: { } all } button && parts.Min(p => p.Box!.Value.Y) - all.Y is >= LeastToPress and var height && height < all.Height) button.Box = all with { Height = height };
    }

    /// <summary>Less than this of a control is no place to click.</summary>
    internal const int LeastToPress = 4;

    /// <summary>
    /// LibreOffice has its menu bar twice. The first in its tree is nowhere on screen, and pressing something in it opens a
    /// menu that does not say what is in it. Of one of the two it says that it is lower than it is, by the height of a menu bar.
    /// </summary>
    internal static HashSet<AtspiNode> UnseenMenuBar(IEnumerable<AtspiNode> controls)
    {
        var unseen = new HashSet<AtspiNode>();
        foreach (var same in controls.Where(n => n is { Parent.RoleName: "menu bar", Box: not null }).GroupBy(n => n.Name))
        {
            var seen = same.MaxBy(n => n.Parent!.Box is { Width: > 1, Height: > 1 })!;
            seen.Box = seen.Box!.Value with { Y = same.Min(n => n.Box!.Value.Y) };
            unseen.UnionWith(same.Where(n => n.Parent != seen.Parent));
        }
        return unseen;
    }

    /// <summary>
    /// Where the menus are open that the app lists in the window itself, each with the menu. They lie over everything else.
    /// </summary>
    internal static List<(AtspiNode Menu, RectD At)> OpenMenus(IEnumerable<AtspiNode> controls) =>
        [.. controls.Where(n => n is { Parent.RoleName: "menu" or "popup menu", Box: { Width: >= LeastToPress, Height: >= LeastToPress } }).GroupBy(n => n.Parent!)
            .Select(g => (g.Key, g.Select(n => n.Box!.Value).Aggregate((a, b) => a.Union(b))))];

    /// <summary>The dialog on top that lets nothing behind it be used until it is closed.</summary>
    internal static AtspiNode? Blocking(IEnumerable<AtspiNode> dialogs) => dialogs.Where(d => d.Blocks && d.Box is { Width: > 0, Height: > 0 }).MaxBy(d => d.Layer);

    /// <summary>
    /// A palette shows what was used last a second time, beside the whole of it: a colour, a symbol. The one in the longer
    /// list is enough, and then its name says which is meant. Numbers stay: the 5 of the hours is not the 5 of the minutes.
    /// </summary>
    internal static HashSet<AtspiNode> ShownTwice(IEnumerable<AtspiNode> controls)
    {
        const int largestTile = 96;
        var twice = new HashSet<AtspiNode>();
        var there = new HashSet<(string, int, int)>();
        var tiles = controls.Where(n => n is { InPopup: true, RoleName: "list item", Parent: not null, Box: { Width: <= largestTile, Height: <= largestTile } } && (n.Name.Any(char.IsLetter) || !n.Name.Any(char.IsDigit)));
        foreach (var list in tiles.GroupBy(n => n.Parent).OrderByDescending(g => g.Count()))
        {
            twice.UnionWith(list.Where(n => there.Contains(LooksOf(n))));
            there.UnionWith(list.Select(LooksOf));
        }
        return twice;

        static (string, int, int) LooksOf(AtspiNode n) => (n.Name, (int)n.Box!.Value.Width, (int)n.Box.Value.Height);
    }

    /// <summary>The closest group around a control that has a name, and nothing else in it that would need that name.</summary>
    private static string GroupName(AtspiNode n)
    {
        var up = n.Parent?.Parent;
        for (int i = 0; i < 3 && up is not null; i++, up = up.Parent)
            if (up.Name.Trim().Length > 0) return up.RoleName is "panel" or "filler" or "grouping" ? up.Name : string.Empty;
        return string.Empty;
    }

    private async Task<string> NameOfDropDownAsync(AtspiNode part, AtspiNode dropDown)
    {
        if (dropDown.Name.Trim().Length > 0) return dropDown.Name;
        string name = await client.GetLabelAsync(dropDown.Ref).ConfigureAwait(false);
        if (name.Length == 0) name = GroupName(part);
        if (name.Length == 0) name = await client.GetDescriptionAsync(dropDown.Ref).ConfigureAwait(false);
        return name.Length > 0 ? name : await TooltipAroundAsync(part).ConfigureAwait(false);
    }

    /// <summary>
    /// LibreOffice gives the tooltip to what lies around the field: "Font Name. The current font is Arial. Type a font name
    /// or …", and in its side bar one further out.
    /// </summary>
    private async Task<string> TooltipAroundAsync(AtspiNode field)
    {
        var up = field.Parent;
        for (int i = 0; i < 3 && up is not null && up.RoleName is "panel" or "filler" or "grouping"; i++, up = up.Parent)
        {
            string says = up.Name.Trim().Length > 0 ? up.Name : await client.GetDescriptionAsync(up.Ref).ConfigureAwait(false);
            if (says.Trim().Length > 0) return says.IndexOf(". ", StringComparison.Ordinal) is > 0 and var sentence ? says[..sentence] : says;
        }
        return string.Empty;
    }

    /// <summary>Icon buttons often have no name, only a tooltip, and a field's name is often a label beside it. In GTK 4 the words of a menu's entry are such a label.</summary>
    private async Task NameFromTooltipOrLabelAsync(IEnumerable<AtspiNode> nodes)
    {
        var nameless = nodes.Where(n => n.Name.Trim().Length == 0 && n.Is(AtspiState.Showing) && AtspiRoles.Classify(n.RoleName, n.Is(AtspiState.Editable)).Kind == AtspiRoleKind.Interactive).Take(60).ToList();
        if (nameless.Count == 0) return;
        await InTimeAsync(Task.WhenAll(nameless.Select(n => LimitedAsync(async () =>
        {
            bool isInput = AtspiRoles.Classify(n.RoleName, n.Is(AtspiState.Editable)).IsTextInput;
            string name = n.PartOf is { } dropDown ? await NameOfDropDownAsync(n, dropDown).ConfigureAwait(false) : isInput || n.Says is not null || Gtk4 is not null ? await client.GetLabelAsync(n.Ref).ConfigureAwait(false) : string.Empty;
            if (name.Length == 0) name = await client.GetDescriptionAsync(n.Ref).ConfigureAwait(false);
            if (name.Length == 0 && isInput) name = await TooltipAroundAsync(n).ConfigureAwait(false);
            int end = name.IndexOf('\n');
            n.Name = (end > 0 ? name[..end] : name).Trim();
            return true;
        }))), 200).ConfigureAwait(false);
    }

    /// <summary>A name without the glyphs of icon fonts, which sit in Unicode's private area and say nothing.</summary>
    internal static string WithoutIcons(string name) =>
        name.Any(IsIcon) ? new string(name.Where(c => !IsIcon(c)).ToArray()).Trim() : name;

    private static bool IsIcon(char c) => c is >= '\uE000' and <= '\uF8FF' or '\uFFFC';

    public async Task DescribeAsync(IReadOnlyList<AtspiNode> nodes, bool withChildCount) =>
        await Task.WhenAll(nodes.Select(n => LimitedAsync(async () =>
        {
            var role = client.GetRoleNameAsync(n.Ref);
            var name = client.GetNameAsync(n.Ref);
            var states = client.GetStatesAsync(n.Ref);
            var count = withChildCount ? client.GetChildCountAsync(n.Ref) : Task.FromResult(0);
            await Task.WhenAll(role, name, states, count).ConfigureAwait(false);
            n.RoleName = role.Result;
            n.Name = WithoutIcons(name.Result);
            n.States = states.Result;
            n.ChildCount = count.Result;
            return true;
        }))).ConfigureAwait(false);

    public async Task BoxesAsync(IReadOnlyList<AtspiNode> nodes) =>
        await Task.WhenAll(nodes.Where(n => n.Box is null).Select(n => LimitedAsync(async () =>
        {
            n.Box = await client.GetExtentsAsync(n.Ref, coords).ConfigureAwait(false);
            return true;
        }))).ConfigureAwait(false);

    private async Task<T> LimitedAsync<T>(Func<Task<T>> work)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { return await work().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    /// <summary>False when the work is not done by the deadline. It may still finish later; nobody waits for it.</summary>
    private async Task<bool> InTimeAsync(Task work, int extraMs = 0)
    {
        long left = DeadlineMs + extraMs - _clock.ElapsedMilliseconds;
        if (work.IsCompletedSuccessfully) return true;
        if (left <= 0) return false;
        return await Task.WhenAny(work, Task.Delay((int)left)).ConfigureAwait(false) == work && work.IsCompletedSuccessfully;
    }
}
