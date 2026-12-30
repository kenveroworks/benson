using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Accessibility;

/// <summary>What one reading of a window found, for the model and for the loop.</summary>
public sealed record ControlReading(IReadOnlyList<(AXNodeSnapshot Snapshot, ControlNode Node)> Controls)
{
    public IReadOnlyList<RectD> SecureRects { get; init; } = [];
    public IReadOnlyList<OpenDialog> Dialogs { get; init; } = [];
    /// <summary>The web page in the window.</summary>
    public ControlNode? Page { get; init; }
    /// <summary>The cells of a sheet, by address, for apps that tell them one by one.</summary>
    public IReadOnlyDictionary<CellAddress, ControlNode> Cells { get; init; } = new Dictionary<CellAddress, ControlNode>();
    /// <summary>The path of the document, when the app calls it by that.</summary>
    public string? DocumentFile { get; init; }
    public bool PageHasContent { get; init; }
    /// <summary>The lists and menus that are open over the window. One may have to scroll to some of their entries.</summary>
    public IReadOnlyList<ControlNode> OpenLists { get; init; } = [];

    /// <summary>A question to the app for every button takes 0.3 ms.</summary>
    private const int MostAsked = 40;

    /// <summary>With the button marked that Enter presses in the dialog on top. A page has its own forms, and a window without a dialog no such button.</summary>
    public ControlReading WithDefaultButton(Func<ControlNode, bool> isDefault)
    {
        if (Page is not null || Dialogs is not [.., { Frame: var dialog }]) return this;
        int asked = 0;
        return this with
        {
            Controls = [.. Controls.Select(c =>
                c.Snapshot is { Role: "Button", IsCovered: false } button && dialog.Contains(button.Center) && asked++ < MostAsked && isDefault(c.Node) ? (button with { IsDefault = true }, c.Node) : c)]
        };
    }
}

/// <summary>
/// Makes the list of controls out of the tree of a window, as UI Automation gives it: what can be used and is on screen
/// first, then the words between; what lies in an open menu, list or dialog; and what is covered by one.
/// </summary>
public static partial class ControlTree
{
    private const int LongestTitle = 100;
    private const int LongestValue = 80;
    private const int LongestWords = 80;
    private const int LargestButton = 120;

    private enum Use { None, Control, Words }

    /// <summary>A menu, list or dialog that is open over what else is in the window.</summary>
    private sealed class Overlay
    {
        public Overlay? Around;
        public RectD Box;
        public int Z, Order;
        /// <summary>A browser's own bubbles lie over the page, although the page comes after them in the tree.</summary>
        public bool InPage;
        public bool HasControls;
        /// <summary>Its app calls it a window, but does not say that it lies over anything: it can as well be a part beside others.</summary>
        public bool MayBeAPart;
        public bool IsDialog;
        public bool IsAbove(Overlay other) => (Z, InPage ? 0 : 1, Order).CompareTo((other.Z, other.InPage ? 0 : 1, other.Order)) > 0;
    }

    private sealed record Found(ControlNode Node, string Role, Use Use, string Title, string? Value, bool IsSecret, Overlay? In, RectD Box)
    {
        public bool? IsExpanded { get; init; } = Node.IsExpanded;
    }

    /// <summary>Where a control is in the tree.</summary>
    private readonly record struct Place(Overlay? In, ControlNode? Page, ControlNode? Entry, bool InTitleBar, bool InSecretRow = false);

    private sealed class Reader(ControlNode root, IReadOnlyList<nint> windowsFromTop)
    {
        public readonly List<Found> All = [];
        public readonly List<RectD> Secure = [];
        public readonly List<Overlay> Overlays = [];
        public readonly List<ControlNode> Pages = [];
        public readonly List<(ControlNode Node, Overlay? As)> Dialogs = [];

        /// <summary>
        /// The dialog on top that has to be closed first. The controls behind it do not say that they are disabled, only their
        /// window is, and the apps do press them when they are asked to through accessibility. A page can call its own
        /// dialogs modal as well, and what is behind those can often be used.
        /// </summary>
        public (ControlNode Node, Overlay As)? Blocking =>
            Dialogs.Where(d => IsWindowThatBlocks(d.Node)).Select(d => (d.Node, As: d.As!)).OrderByDescending(d => d.As, Comparer<Overlay>.Create((a, b) => a == b ? 0 : a.IsAbove(b) ? 1 : -1)).Cast<(ControlNode, Overlay)?>().FirstOrDefault();

        public bool IsWindowThatBlocks(ControlNode n) => n != root && n is { IsModal: true, Window: not 0 } && ZOf(n.Window) > 0;
        public readonly Dictionary<CellAddress, ControlNode> Cells = [];
        public readonly List<ControlNode> InTitleBar = [];
        /// <summary>Drop-downs that are open while nobody knows where their entries are.</summary>
        public readonly List<ControlNode> Unplaced = [];
        private int _order;

        private int ZOf(nint window)
        {
            for (int i = 0; i < windowsFromTop.Count; i++) if (windowsFromTop[i] == window) return windowsFromTop.Count - i;
            return 0;
        }

        private Overlay Open(RectD box, Place at, int z = 0, bool mayBeAPart = false, bool isDialog = false)
        {
            var open = new Overlay { Around = at.In, Box = box, Z = Math.Max(z, at.In?.Z ?? 0), Order = ++_order, InPage = at.Page is not null, MayBeAPart = mayBeAPart, IsDialog = isDialog };
            Overlays.Add(open);
            return open;
        }

        public void Walk(ControlNode n, Place at)
        {
            _order++;
            if (n.IsPassword)
            {
                if (IsLargeEnough(n.Box)) Secure.Add(n.Box!.Value);
                return;
            }
            bool isSecret = IsSecret(n, at), isSecretRow = SaysASecretBesides(n);
            if ((isSecret || isSecretRow) && IsLargeEnough(n.Box)) Secure.Add(n.Box!.Value);
            // The window's own menu ("move", "size") is in its title bar.
            if (n.Type is UiaType.ScrollBar or UiaType.Thumb or UiaType.Separator or UiaType.ToolTip || (n.Type == UiaType.MenuBar && at.InTitleBar)) return;
            if (n.IsOffscreen && n.Type is not (UiaType.Window or UiaType.Pane or UiaType.ToolBar or UiaType.Tab or UiaType.MenuBar)) return;

            if (n != root)
            {
                if (n.Window != 0 && ShowsAgain(n)) return;
                int z = n.Window == 0 ? 0 : ZOf(n.Window);
                // With a handle, but none of the windows on the desktop: a part of its app's window.
                bool isPart = n.Window != 0 && z == 0 && windowsFromTop.Count > 0;
                if ((n.SaysDialog || z > 0 || (!isPart && n.Type is UiaType.Menu or UiaType.Window)) && IsLargeEnough(n.Box))
                    at = at with { In = Open(n.Box!.Value, at, z, mayBeAPart: n.Type == UiaType.Window && z == 0 && !n.SaysDialog, isDialog: n.SaysDialog) };
            }
            if (n.SaysDialog && IsLargeEnough(n.Box)) Dialogs.Add((n, n == root ? null : at.In));
            if (n.IsPage)
            {
                Pages.Add(n);
                at = at with { Page = at.Page ?? n };
            }
            if (n.Type == UiaType.TitleBar) at = at with { InTitleBar = true };
            if (n.IsEntry && AddressOf(n) is { } address && n.Around().Any(a => a.Type is UiaType.Table or UiaType.DataGrid or UiaType.Custom or UiaType.List))
            {
                Cells[address] = n;
                return;
            }

            if (n != root) List(n, at, isSecret);
            if (n.Type == UiaType.Slider || IsDate(n)) return;
            if (n.IsEntry) at = at with { Entry = n, InSecretRow = isSecretRow || at.InSecretRow };
            var opened = OpenedFrom(n);
            if (n.Type == UiaType.ComboBox && at.Page is not null && opened.Count > 0)
            {
                var list = ListOfPage(n);
                if (list is { } shows ? !opened.TrueForAll(o => shows.Contains(o.Box!.Value.Center)) : ControlTree.EntriesOf(n).Exists(e => e.IsOffscreen))
                {
                    Unplaced.Add(n);
                    Open(list ?? Around(opened), at).HasControls = true;
                    return;
                }
            }
            Overlay? over = opened.Count > 0 ? Open(Around(opened), at) : null;
            // The drop-downs of older apps do not say whether they are open. When their list shows, they are.
            if (over is not null && n is { Type: UiaType.ComboBox, IsExpanded: null } && All.FindLastIndex(f => f.Node == n) is >= 0 and var listed)
                All[listed] = All[listed] with { IsExpanded = true };
            var seenOfList = over?.Box ?? (n.Type is UiaType.List or UiaType.Tree ? n.Box : null);
            foreach (var child in n.Children)
            {
                // Of an entry that is out of view, some apps still tell the words, at the place where they would be.
                if (child is { Type: UiaType.Text or UiaType.Image, Box: { } place } && seenOfList is { } seen && !seen.Contains(place.Center) && n.Box?.Contains(place.Center) != true) continue;
                if (n.Type == UiaType.ComboBox && child.Type is not UiaType.Edit)
                {
                    // Its arrow is called "Open", like the button of a dialog. What is in a closed list is not on screen, or is what the list shows.
                    if (child.Type is UiaType.Button or UiaType.SplitButton || (over is null && !IsAlwaysShown(child, n))) continue;
                }
                Walk(child, over is not null && child.Type is not (UiaType.Edit or UiaType.Text or UiaType.Image) ? at with { In = over } : at);
            }
        }

        private HashSet<string>? _inDropDowns;

        /// <summary>WPF tells the list of an open drop-down twice: in the drop-down, and in the window that shows it.</summary>
        private bool ShowsAgain(ControlNode window)
        {
            _inDropDowns ??= [.. root.All().Where(n => n is { Type: UiaType.ComboBox, IsExpanded: true }).SelectMany(n => n.All().Skip(1)).Select(n => n.Key).Where(k => k.Length > 0)];
            return _inDropDowns.Count > 0 && window.Around().All(a => a.Type != UiaType.ComboBox) && !window.All().Any(n => n.Type == UiaType.ComboBox) && window.All().Any(n => _inDropDowns.Contains(n.Key));
        }

        /// <summary>
        /// The window in which a browser shows the list of a page's drop-down, right under or over it. There is nothing in it,
        /// and of the entries Chromium says where they would be if the list had room for all of them and could not scroll.
        /// </summary>
        private RectD? ListOfPage(ControlNode dropDown)
        {
            const int near = 12;
            var own = dropDown.Box!.Value;
            return root.All().FirstOrDefault(c => c.Window != 0 && c.Box is { } b && Math.Abs(b.Left - own.Left) <= near && (Math.Abs(b.Top - own.Bottom) <= near || Math.Abs(b.Bottom - own.Top) <= near))?.Box;
        }

        /// <summary>The list of fonts in an old dialog stands under its field, without being opened.</summary>
        private static bool IsAlwaysShown(ControlNode list, ControlNode dropDown) =>
            list is { Type: UiaType.List, IsOffscreen: false, Box: { Height: > 30 } box } && dropDown.Box is { } whole && whole.InsetBy(-4, -4).Contains(box.Center) && whole.Height > box.Height;

        private void List(ControlNode n, Place at, bool isSecret)
        {
            var (role, use) = RoleOf(n, at);
            if (use == Use.None || n.Box is not { } box || !IsLargeEnough(box)) return;
            // Of such a row only the name is told, and what can be pressed in it.
            if (at.InSecretRow && (use == Use.Words || role is "Edit" or "ComboBox" or "Spinner" or "Document" or DateField.Role)) return;
            string title = OwnName(n, role);
            if (use == Use.Words)
            {
                if (title.Length is < 2 or > LongestWords) return;
                All.Add(new Found(n, role, use, isSecret ? SensitiveFields.Title : title, null, isSecret, at.In, box));
                return;
            }
            // A row that can be renamed holds its name once more as a field.
            if (role == "Edit" && at.Entry is { } row && !n.HasFocus && Clean(n.Value ?? string.Empty) is { Length: > 0 } same && Clean(row.Name) == same) return;
            if (title.Length == 0) title = NameFor(n, role);
            if (title.Length == 0 && role is not ("Edit" or "ComboBox" or "Document" or "CheckBox" or "RadioButton" or "Switch" or DateField.Role)) return;
            if (!isSecret && role is "Edit" or "ComboBox" or "Spinner" or DateField.Role && SensitiveFields.Suggests(title))
            {
                isSecret = true;
                Secure.Add(box);
            }
            if (at.InTitleBar) InTitleBar.Add(n);
            All.Add(new Found(n, role, use, isSecret ? SensitiveFields.Title : title, isSecret ? null : ValueOf(n, role), isSecret, at.In, box)
            {
                IsExpanded = role is "Edit" or "Spinner" or DateField.Role ? null : n.IsExpanded
            });
            for (var open = at.In; open is not null; open = open.Around) open.HasControls = true;
        }
    }

    /// <param name="atMost">How many controls and words the list may have.</param>
    /// <param name="window">Where the window is. What lies outside is not on screen.</param>
    /// <param name="windowsFromTop">The windows on screen, to tell which menu lies over which.</param>
    public static ControlReading Read(ControlNode root, int atMost, RectD? window = null, IReadOnlyList<nint>? windowsFromTop = null)
    {
        var reader = new Reader(root, windowsFromTop ?? []);
        reader.Walk(root, default);
        var page = reader.Pages.Where(p => IsLargeEnough(p.Box)).MaxBy(p => p.Box!.Value.Area);
        var found = reader.All;

        // What is only partly on the page can be pressed where it can be seen.
        for (int i = 0; i < found.Count; i++)
            if (page?.Box is { } seen && found[i].In is null or { InPage: true } && found[i].Node.Around().Contains(page) && found[i].Box.Intersect(page.Box.Value) is { } part && part != found[i].Box)
                found[i] = found[i] with { Box = part };
        found.RemoveAll(f => !IsLargeEnough(f.Box) || f.Box.Width > 6000 || f.Box.Height > 6000 || (window is { } w && f.In is null && !w.InsetBy(-4, -4).Intersects(f.Box)));
        // Closing the window is one thing, a button of the app that says the same is another.
        found.RemoveAll(f => reader.InTitleBar.Contains(f.Node) && found.Exists(o => o != f && !reader.InTitleBar.Contains(o.Node) && o.Use == Use.Control && o.Title.Equals(f.Title, StringComparison.OrdinalIgnoreCase)));
        NameArrows(found);
        NameFieldsByTheWordsBeside(found, reader.Secure);
        foreach (var part in reader.Overlays.Where(o => o.MayBeAPart))
            part.HasControls &= LiesOverSomething(part);
        // Paint says of its brushes that they are open, always. A button's list is a menu or a window, and there is none.
        if (reader.Overlays.Count == 0)
            for (int i = 0; i < found.Count; i++)
                if (found[i] is { Role: "SplitButton", IsExpanded: true, Node.Children.Count: 0 }) found[i] = found[i] with { IsExpanded = null };

        var controls = WithoutTwins(found.Where(f => f.Use == Use.Control), IsCovered);
        // Words are in the picture anyway, so they only get what room the controls leave.
        var words = WordsNotInControls(found.Where(f => f.Use == Use.Words), controls).Take(Math.Min(atMost, ControlList.Lines) - controls.Count);
        controls = ControlList.Fit(controls, atMost, c => (c.Role, c.Node.IsEnabled, IsInPopup(c) && !IsCovered(c)));
        var blocking = reader.Blocking;
        string? hasToBeClosed = blocking is { } open ? NameOf(open.Node) : null;
        var list = new List<(AXNodeSnapshot, ControlNode)>();
        foreach (var f in controls.Concat(words)) list.Add((Snapshot(f, list.Count + 1, IsInPopup(f), IsCovered(f)) with { Behind = IsBehind(f) ? hasToBeClosed : null }, f.Node));

        return new ControlReading(list)
        {
            SecureRects = [.. reader.Secure.Distinct()],
            // The one on top comes last.
            Dialogs = [.. reader.Dialogs.OrderBy(d => d.As, Comparer<Overlay?>.Create((a, b) => a == b ? 0 : a is null ? -1 : b is null ? 1 : a.IsAbove(b) ? 1 : -1))
                .Select(d => new OpenDialog(NameOf(d.Node), d.Node.Box!.Value) { Blocks = reader.IsWindowThatBlocks(d.Node) }).Distinct()],
            Page = page,
            PageHasContent = page is not null && found.Exists(f => f.Node.Around().Contains(page)),
            Cells = reader.Cells,
            OpenLists = [.. reader.Unplaced, .. controls.Where(f => IsEntryOfAList(f.Node) && f.In is { IsDialog: false, HasControls: true } && !IsCovered(f)).Select(f => ListAround(f.Node)).OfType<ControlNode>().Distinct()],
            DocumentFile = root.All().Where(n => n.Type is UiaType.Document or UiaType.Window && !n.IsPage).Select(n => FileIn(n.Name)).FirstOrDefault(p => p is not null)
        };

        // What only stands beside the rest shares no place with it: the list on the left of Settings has the "Back" button in its corner.
        bool LiesOverSomething(Overlay part)
        {
            var own = found.Where(f => IsIn(f.In, part)).ToList();
            return found.Exists(f => f.Use == Use.Control && part.Box.Contains(f.Box.Center) && !IsIn(f.In, part) && (f.In is null || part.IsAbove(f.In)) && own.Exists(o => o.Box.Intersects(f.Box)));
        }

        bool IsCovered(Found f)
        {
            foreach (var o in reader.Overlays)
            {
                // What is inside a window cannot lie over the window's own title bar.
                if (o.Z == 0 && reader.InTitleBar.Contains(f.Node)) continue;
                if (o.HasControls && o.Box.Contains(f.Box.Center) && (f.In is not { } own || o.IsAbove(own)) && !IsIn(f.In, o)) return true;
            }
            return false;
        }

        // A list that has been opened in the dialog lies over it, in a window of its own.
        bool IsBehind(Found f) => blocking is { } dialog && !IsIn(f.In, dialog.As) && (f.In is null || dialog.As.IsAbove(f.In));

        static string NameOf(ControlNode dialog) => PrivacyRedactor.RedactText(Clean(dialog.Name));

        static bool IsInPopup(Found f)
        {
            for (var up = f.In; up is not null; up = up.Around) if (up.HasControls) return true;
            return false;
        }

        static bool IsIn(Overlay? own, Overlay other)
        {
            for (var up = own; up is not null; up = up.Around) if (up == other) return true;
            return false;
        }
    }

    private static AXNodeSnapshot Snapshot(Found f, int id, bool inPopup, bool isCovered) => new(
        id, f.Role, Safe(f.Title, LongestTitle), f.Value is { } v ? Safe(v, LongestValue) : null,
        (int)Math.Round(f.Box.X), (int)Math.Round(f.Box.Y), (int)Math.Round(f.Box.Width), (int)Math.Round(f.Box.Height),
        f.Node.HasFocus || (f.Role == DateField.Role && f.Node.All().Any(n => n.HasFocus)), f.Node.IsEnabled, f.Role is "CheckBox" or "Button" ? null : f.Node.IsSelected, f.IsExpanded)
    {
        Key = f.Node.Key, InPopup = inPopup, IsCovered = isCovered, NeedsEnter = f.Role == "Edit" && IsInToolBarList(f.Node),
        Hint = f.IsSecret ? null : HintOf(f.Node, f.Role, f.Title)
    };

    private static string? HintOf(ControlNode n, string role, string title) =>
        role is "Edit" or "ComboBox" or "Spinner" && FieldHint.Of(n.HelpText, title) is { } hint ? Safe(hint, LongestValue) : null;

    /// <summary>The field of a drop-down in a tool bar, such as a font size.</summary>
    private static bool IsInToolBarList(ControlNode n) =>
        (n.Type == UiaType.ComboBox || n.Parent?.Type == UiaType.ComboBox) && n.Around().Any(a => a.Type == UiaType.ToolBar);

    /// <summary>A field without a name is called what a person would call it: by the words that stand beside it, wherever they are in the tree.</summary>
    private static void NameFieldsByTheWordsBeside(List<Found> found, List<RectD> secure)
    {
        if (!found.Exists(IsNameless)) return;
        var all = found.Select((f, i) => Snapshot(f, i, false, false)).ToList();
        for (int i = 0; i < found.Count; i++)
        {
            if (!IsNameless(found[i]) || (LabelBeside.Of(all[i], all) ?? (found[i].Role == "ComboBox" ? found[i].Value : null)) is not { Length: > 0 } label) continue;
            bool isSecret = label == SensitiveFields.Title || SensitiveFields.Suggests(label);
            if (isSecret) secure.Add(found[i].Box);
            found[i] = found[i] with { Title = isSecret ? SensitiveFields.Title : label, Value = isSecret ? null : found[i].Value, IsSecret = isSecret };
        }

        static bool IsNameless(Found f) => f is { Title.Length: 0, Role: "Edit" or "ComboBox" or "Spinner" or "Slider" or DateField.Role };
    }

    /// <summary>A control read again on its own. What only its place in the window tells stays as it was. Null when it is not on screen any more.</summary>
    public static AXNodeSnapshot? ReadAgain(ControlNode n, AXNodeSnapshot before)
    {
        if (n.IsOffscreen || n.Box is not { Width: >= 2, Height: >= 2 } box) return null;
        bool isSecret = n.IsPassword || before.Title == SensitiveFields.Title || SensitiveFields.Hides(before.Role, n.Name, n.AutomationId, n.HelpText);
        string name = OwnName(n, before.Role);
        return before with
        {
            Title = isSecret ? SensitiveFields.Title : name.Length == 0 || before.Title.EndsWith(ArrowMark, StringComparison.Ordinal) ? before.Title : Safe(name, LongestTitle),
            // A row's value is what is in it, and that takes a full reading.
            Value = isSecret ? null : n.IsEntry && n.IsOn is null ? before.Value : ValueOf(n, before.Role) is { } value ? Safe(value, LongestValue) : null,
            Hint = isSecret ? null : HintOf(n, before.Role, before.Title),
            X = (int)Math.Round(box.X), Y = (int)Math.Round(box.Y), W = (int)Math.Round(box.Width), H = (int)Math.Round(box.Height),
            IsFocused = n.HasFocus || (before.Role == DateField.Role && n.All().Any(c => c.HasFocus)),
            IsEnabled = n.IsEnabled,
            IsSelected = before.Role is "CheckBox" or "Button" ? null : n.IsSelected,
            IsExpanded = before.Role is "Edit" or "Spinner" or DateField.Role || before is { Role: "SplitButton", IsExpanded: null } ? null : n.IsExpanded
        };
    }

    /// <summary>The controls of a page that are outside what can be seen of it: those below from top to bottom, then those above, the nearest first.</summary>
    public static List<(AXNodeSnapshot Snapshot, ControlNode Node)> OutsideView(IReadOnlyCollection<ControlNode> hidden, RectD view, int atMostBelow, int atMostAbove)
    {
        var found = new List<(AXNodeSnapshot, ControlNode)>();
        var named = hidden.Where(n => IsLargeEnough(n.Box) && !n.IsPassword).ToList();
        Add(named.Where(n => IsBelow(n.Box!.Value, view)).OrderBy(n => n.Box!.Value.Y).ThenBy(n => n.Box!.Value.X), atMostBelow, isAbove: false);
        Add(named.Where(n => IsAbove(n.Box!.Value, view)).OrderByDescending(n => n.Box!.Value.Bottom).ThenBy(n => n.Box!.Value.X), atMostAbove, isAbove: true);
        return found;

        void Add(IEnumerable<ControlNode> controls, int atMost, bool isAbove)
        {
            int left = atMost;
            foreach (var n in controls)
            {
                if (left == 0) return;
                var (role, use) = RoleOf(n, new Place(null, n, null, false));
                string title = Clean(n.Name, n.Type == UiaType.MenuItem);
                if (use != Use.Control || title.Length == 0 || SensitiveFields.Hides(role, n.Name, n.AutomationId, n.HelpText)) continue;
                found.Add((Snapshot(new Found(n, role, use, title, ValueOf(n, role), false, null, n.Box!.Value), found.Count + 1, false, false) with { IsAbove = isAbove }, n));
                left--;
            }
        }
    }

    /// <summary>Nothing can be done with a control of which no more than this many points show.</summary>
    private const int Edge = 6;

    public static bool IsBelow(RectD box, RectD view) => box.Y >= view.Bottom - Edge;

    /// <summary>Links that only a screen reader finds are often kept far to the left, and no scrolling brings those into view.</summary>
    public static bool IsAbove(RectD box, RectD view) => box.Bottom <= view.Y + Edge && box.Right > view.X && box.X < view.Right;

    // ---------------- what is told to nobody ----------------

    private static bool SoundsSecret(ControlNode n) => SensitiveFields.Suggests(n.Name, n.AutomationId, n.HelpText);

    /// <summary>
    /// Whether this holds what its name speaks of, so that not even the name is told. What is only pressed keeps its name,
    /// with the words on it, and the title of a window or a page says nothing about each thing in there.
    /// </summary>
    public static bool IsSecret(ControlNode n) => IsSecret(n, default);

    private static bool IsSecret(ControlNode n, Place at)
    {
        if (n.IsPassword) return true;
        if (!SoundsSecret(n) || n.Type == UiaType.Window || n.IsPage) return false;
        // A line of a list on a page that nobody can press is text.
        string role = n is { IsEntry: true, IsSelected: null, IsExpanded: null, CanInvoke: false, CanFocus: false } ? "Text" : RoleOf(n, at).Role;
        return SensitiveFields.Hides(role, n.Name, n.AutomationId, n.HelpText) && !n.Around().Take(3).Any(a => TellsTheWords(a, n));
    }

    /// <summary>Whether these words are part of the name of what they stand on, and that name is told.</summary>
    public static bool TellsTheWords(ControlNode control, ControlNode words) =>
        words.Type is UiaType.Text or UiaType.Image && Clean(words.Name) is { Length: > 0 } said && IsControl(control) &&
        !SensitiveFields.Hides(RoleOf(control), control.Name, control.AutomationId, control.HelpText) && Clean(control.Name).Contains(said, StringComparison.Ordinal);

    /// <summary>A row that sounds like a secret keeps its name, but what stands in it besides can be just that: "Wi-Fi password | hunter2".</summary>
    public static bool SaysASecretBesides(ControlNode n) => n.IsEntry && SoundsSecret(n) && RowWords(n) is not null;

    // ---------------- what a control is ----------------

    /// <summary>The role under which a control is listed, for what is done with a control outside of a full reading.</summary>
    public static string RoleOf(ControlNode n) => RoleOf(n, default).Role is { Length: > 0 } role ? role : n.Type == UiaType.Window ? "Window" : "Pane";

    /// <summary>A control that can be pressed. A page, a pane or a group is none.</summary>
    public static bool IsControl(ControlNode n) => RoleOf(n, default).Use == Use.Control;

    /// <summary>A page, a pane or a group: neither a control nor words or a picture, only what holds them.</summary>
    public static bool IsContainer(ControlNode n) => RoleOf(n, default).Use == Use.None;

    /// <summary>What it is to the reader of dialogs, see <see cref="DialogReader{TNode}"/>.</summary>
    public static DialogPart DialogPartOf(ControlNode n) => n.SaysDialog ? DialogPart.Dialog : n.Type switch
    {
        UiaType.Text => DialogPart.Text,
        UiaType.Button or UiaType.SplitButton => DialogPart.Button,
        UiaType.Hyperlink => DialogPart.Link,
        UiaType.Window or UiaType.Pane or UiaType.Group or UiaType.Custom or UiaType.List or UiaType.ListItem => DialogPart.Group,
        // A page holds the dialog's texts; an editor is a field of several lines.
        UiaType.Document => n.IsReadOnly == false ? DialogPart.LongText : DialogPart.Group,
        _ => DialogPart.Other
    };

    private static (string Role, Use Use) RoleOf(ControlNode n, Place at)
    {
        if (IsDate(n)) return (DateField.Role, Use.Control);
        bool canBeWritten = n.IsReadOnly == false && n.Value is not null;
        switch (n.Type)
        {
            case UiaType.Button: return ("Button", Use.Control);
            case UiaType.CheckBox: return ("CheckBox", Use.Control);
            case UiaType.RadioButton: return ("RadioButton", Use.Control);
            case UiaType.Hyperlink: return ("Hyperlink", Use.Control);
            case UiaType.TabItem: return ("TabItem", Use.Control);
            case UiaType.MenuItem: return ("MenuItem", Use.Control);
            case UiaType.Slider: return ("Slider", Use.Control);
            case UiaType.SplitButton: return ("SplitButton", Use.Control);
            // The part that is written in stands for the whole. Then text typed there replaces what it held.
            case UiaType.Edit:
                if (at.Entry is not null && n.IsReadOnly != false) return (string.Empty, Use.None);
                // Nothing can be written in it: it only shows what the drop-down around it is set to.
                if (n is { IsReadOnly: true, Parent.Type: UiaType.ComboBox }) return (string.Empty, Use.None);
                return (n.Parent?.Type == UiaType.Spinner ? "Spinner" : "Edit", Use.Control);
            case UiaType.ComboBox:
                if (n.Children.Exists(c => c.Type == UiaType.Edit && c.IsReadOnly != true)) return (string.Empty, Use.None);
                // A list to choose from can be set as well. Only a field that suggests something has text in it that can be edited.
                return (canBeWritten && n.HasText ? "Edit" : "ComboBox", Use.Control);
            case UiaType.Spinner:
                if (n.Children.Exists(c => c.Type == UiaType.Edit)) return (string.Empty, Use.None);
                return n.Value is null && n.Number is null ? (string.Empty, Use.None) : ("Spinner", Use.Control);
            case UiaType.Document:
                if (n.IsPage) return (string.Empty, Use.None);
                if (canBeWritten) return ("Edit", Use.Control);
                return n.CanFocus && !n.Children.Exists(c => c.Children.Count > 0) ? ("Document", Use.Control) : (string.Empty, Use.None);
            case UiaType.ListItem or UiaType.TreeItem or UiaType.DataItem:
                // On a page every line of a list and every cell of a table is one, also when it is only text.
                if (at.Page is not null && n is { IsSelected: null, IsExpanded: null, CanInvoke: false, CanFocus: false }) return n.Children.Count == 0 ? ("Text", Use.Words) : (string.Empty, Use.None);
                return (n.Type == UiaType.TreeItem ? "TreeItem" : "ListItem", Use.Control);
            case UiaType.HeaderItem: return n.CanInvoke ? ("Button", Use.Control) : ("Text", Use.Words);
            case UiaType.Text: return ("Text", Use.Words);
            case UiaType.Image: return n is { CanInvoke: true, CanFocus: true } ? ("Button", Use.Control) : ("Image", Use.Words);
            case UiaType.Group or UiaType.Custom or UiaType.Pane:
                if (canBeWritten && n.CanFocus) return ("Edit", Use.Control);
                // Made by the app itself, and it does say what can be done with it.
                if (n is { CanFocus: true, Name.Length: > 0, Box.Height: <= LargestButton } && (n.CanInvoke || n.IsOn is not null || n.IsSelected is not null) && !n.All().Skip(1).Any(c => c.CanInvoke || c.IsOn is not null || c.Type == UiaType.Edit))
                    return (n.IsSelected is not null ? "ListItem" : "Button", Use.Control);
                return (string.Empty, Use.None);
            default: return (string.Empty, Use.None);
        }
    }

    private static string? ValueOf(ControlNode n, string role)
    {
        if (role == "RadioButton") return (n.IsOn ?? n.IsSelected) is { } chosen ? chosen ? "on" : "off" : null;
        if (role == DateField.Role) return DateOf(n) is { } date ? DateField.Shown(date) : null;
        if (role != "Edit" && n.IsOn is { } on) return on ? "on" : "off";
        // The number of an empty field is a zero all the same.
        if (role == "Spinner" && (n.HasText ? n.Value?.Trim() is "" : FieldHint.IsEmpty(n.Value, n.HelpText))) return null;
        string? says = role switch
        {
            "Edit" or "Spinner" or "Slider" => Text(n.Value) ?? n.Number?.ToString("0.####", CultureInfo.InvariantCulture),
            "ComboBox" => Text(n.Value) ?? Text(n.Children.Find(c => c is { Type: UiaType.Edit, IsReadOnly: true })?.Value) ?? n.All().FirstOrDefault(c => c is { Type: UiaType.ListItem, IsSelected: true })?.Name ?? n.Children.Find(c => c.Type is UiaType.Text or UiaType.ListItem)?.Name,
            "ListItem" or "TreeItem" => SoundsSecret(n) ? null : RowWords(n),
            _ => null
        };
        return Text(says);

        static string? Text(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string text = Clean(raw.Length > 400 ? raw[..400] : raw);
            return text.Length > 0 ? text : null;
        }
    }

    /// <summary>What a row says besides its name: the date, the size, the sender.</summary>
    private static string? RowWords(ControlNode row)
    {
        var said = new List<string>();
        void Add(ControlNode n)
        {
            foreach (var c in n.Children)
            {
                if (c.IsEntry || c.IsPassword || c.IsOffscreen || SensitiveFields.Suggests(c.Name, c.AutomationId, c.HelpText)) continue;
                string? words = c.Type == UiaType.Edit && c.IsReadOnly != false ? c.Value : c.Type == UiaType.Text ? c.Name : null;
                if (words is not null && Clean(words) is { Length: > 1 } text && !row.Name.Contains(text, StringComparison.OrdinalIgnoreCase) && !said.Contains(text)) said.Add(text);
                if (said.Count >= 5) return;
                Add(c);
            }
        }
        Add(row);
        return said.Count > 0 ? string.Join(" | ", said) : null;
    }

    // ---------------- names ----------------

    private static string OwnName(ControlNode n, string role)
    {
        string name = Clean(n.Name, n.Type == UiaType.MenuItem);
        if (name.Length == 0) return name;
        // A menu that a page draws reads the keys out with the command: "Save As... Ctrl+Shift+S".
        if (n.Type == UiaType.MenuItem || n is { Type: UiaType.CheckBox or UiaType.RadioButton, Parent.Type: UiaType.Menu }) return MenuText.WithoutKeys(name);
        // Some apps call a field by what is in it. That is no name: it changes with every letter.
        if (role is "Edit" or "ComboBox" && n.Value is { Length: > 0 and < 400 } value && Clean(value) == name) return string.Empty;
        // A glyph says less than its tooltip.
        return n.HelpText.Length > 0 && role == "Button" && !name.Any(char.IsLetterOrDigit) && Clean(FirstLine(n.HelpText)) is { Length: > 0 } help ? help : name;
    }

    /// <summary>A name for a control that has none of its own: its tooltip, what is written in it or next to it, or how its maker calls it.</summary>
    private static string NameFor(ControlNode n, string role)
    {
        if (Clean(FirstLine(n.HelpText)) is { Length: > 0 } help) return help;
        if (n.Parent is { Type: UiaType.ComboBox or UiaType.Spinner } whole && Clean(whole.Name) is { Length: > 0 } name && name != Clean(n.Value ?? string.Empty)) return name;
        if (n.Parent is { Type: UiaType.ComboBox or UiaType.Spinner } part && NameFor(part, "ComboBox") is { Length: > 0 } around) return around;
        bool isField = role is "Edit" or "ComboBox" or "Spinner" or "Slider" or "Document" or DateField.Role;
        if (!isField && n.All().Skip(1).Where(c => c.Type is UiaType.Text or UiaType.Image).Select(c => Clean(c.Name)).FirstOrDefault(t => t.Length > 0) is { } inside) return inside;
        if (isField && LabelOf(n) is { Length: > 0 } label) return label;
        return MakersName().IsMatch(n.AutomationId) ? n.AutomationId : string.Empty;
    }

    /// <summary>The words right in front of a field, or right above it.</summary>
    private static string LabelOf(ControlNode n)
    {
        if (n.Box is not { } box) return string.Empty;
        var up = n.Parent;
        for (int i = 0; i < 2 && up is not null; i++, up = up.Parent)
        {
            var label = up.Children.Where(c => c.Type == UiaType.Text && c.Box is not null && Clean(c.Name).Length is > 1 and <= 60)
                .Select(c => (c, Distance: Distance(c.Box!.Value))).Where(c => c.Distance < double.MaxValue).OrderBy(c => c.Distance).FirstOrDefault().c;
            if (label is not null) return Clean(label.Name);
        }
        return string.Empty;

        double Distance(RectD words)
        {
            bool isBeside = words.Center.Y > box.Top && words.Center.Y < box.Bottom && words.Right <= box.Left + 6;
            bool isAbove = words.Bottom <= box.Top + 6 && words.Left < box.Right && words.Right > box.Left;
            double far = isBeside ? box.Left - words.Right : isAbove ? box.Top - words.Bottom : double.MaxValue;
            return far <= (isBeside ? 250 : 40) ? far : double.MaxValue;
        }
    }

    private static string FirstLine(string text)
    {
        int end = text.IndexOfAny(['\r', '\n']);
        return end > 0 ? text[..end] : text;
    }

    /// <summary>
    /// A name in one line, without the glyphs of icon fonts, which sit in Unicode's private area and say nothing, and without
    /// the invisible marks that Windows puts into dates.
    /// </summary>
    /// <param name="isMenu">An old menu has its shortcut in the name, after a tab.</param>
    public static string Clean(string name, bool isMenu = false)
    {
        if (isMenu && name.IndexOf('\t') is > 0 and var tab) name = name[..tab];
        int from = 0;
        while (from < name.Length && !IsUnusual(name[from])) from++;
        if (from == name.Length) return name.Trim();
        var text = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (c is >= '\uE000' and <= '\uF8FF' or '\uFFFC' || char.GetUnicodeCategory(c) == UnicodeCategory.Format) continue;
            text.Append(char.IsControl(c) ? ' ' : c);
        }
        return text.ToString().Trim();

        static bool IsUnusual(char c) => c < ' ' || (c > '\u007E' && (c is >= '\uE000' and <= '\uF8FF' or '\uFFFC' || char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format));
    }

    private static string Safe(string text, int atMost)
    {
        string safe = PrivacyRedactor.RedactText(text);
        return safe.Length > atMost ? safe[..atMost] : safe;
    }

    /// <summary>What the arrow beside a button is called: "Paste options".</summary>
    public const string ArrowMark = " options";

    /// <summary>"Paste" and the arrow beside it carry the same name. The narrow one opens the choices.</summary>
    private static void NameArrows(List<Found> found)
    {
        for (int i = 0; i < found.Count; i++)
        {
            var arrow = found[i];
            if (arrow.Role is not ("SplitButton" or "Button") || arrow.IsSecret) continue;
            var main = found.Find(o => o != arrow && o.Role is "SplitButton" or "Button" && o.Node.Parent == arrow.Node.Parent && o.Title == arrow.Title && Touches(o.Box, arrow.Box) && o.Box.Area > arrow.Box.Area);
            if (main is not null) found[i] = arrow with { Title = arrow.Title + ArrowMark };
        }

        static bool Touches(RectD a, RectD b) => a.InsetBy(-3, -3).Intersects(b);
    }

    // ---------------- what is there twice ----------------

    /// <summary>Some controls are told twice, one in the other. The one that can be reached counts.</summary>
    private static List<Found> WithoutTwins(IEnumerable<Found> all, Func<Found, bool> isCovered)
    {
        var kept = new List<Found>();
        foreach (var f in all)
        {
            int twin = kept.FindIndex(o => o.Role == f.Role && o.Title == f.Title && Math.Abs(o.Box.X - f.Box.X) + Math.Abs(o.Box.Y - f.Box.Y) <= 6 && Math.Abs(o.Box.Width - f.Box.Width) + Math.Abs(o.Box.Height - f.Box.Height) <= 8);
            if (twin < 0) kept.Add(f);
            else if (isCovered(kept[twin]) && !isCovered(f)) kept[twin] = f;
        }
        return kept;
    }

    /// <summary>
    /// The words that do not just repeat a control: what the one around them is called or holds, or the name of the one that
    /// they are the label of.
    /// </summary>
    private static List<Found> WordsNotInControls(IEnumerable<Found> words, List<Found> controls)
    {
        var said = new HashSet<(string, int)>();
        return [.. words.Where(w =>
            !controls.Exists(c => c.Box.Contains(w.Box.Center) && (c.Title.Contains(w.Title, StringComparison.OrdinalIgnoreCase) || c.Value?.Contains(w.Title, StringComparison.OrdinalIgnoreCase) == true)) &&
            !controls.Exists(c => c.Title == w.Title.TrimEnd(':', '*', ' ') && IsLabelOf(w.Box, c.Box)) &&
            said.Add((w.Title, (int)(w.Box.Center.Y / 12))))];

        static bool IsLabelOf(RectD words, RectD control)
        {
            bool sameLine = words.Center.Y >= control.Top - 4 && words.Center.Y <= control.Bottom + 4;
            return sameLine || (words.Bottom <= control.Top + 6 && control.Top - words.Bottom <= 40 && words.Left < control.Right && words.Right > control.Left);
        }
    }

    // ---------------- lists, menus and sheets ----------------

    /// <summary>The options of a drop-down or the commands of a menu that are open outside of it. They have no window of their own in the tree.</summary>
    private static List<ControlNode> OpenedFrom(ControlNode n)
    {
        if (n.Box is not { } own) return [];
        var options = n.Type switch
        {
            UiaType.ComboBox when n.IsExpanded != false => n.All().Skip(1).Where(c => c.Type == UiaType.ListItem),
            UiaType.MenuItem or UiaType.SplitButton => n.Children.Where(c => c.Type is UiaType.MenuItem or UiaType.CheckBox or UiaType.RadioButton),
            _ => []
        };
        return [.. options.Where(o => !o.IsOffscreen && IsLargeEnough(o.Box) && !own.InsetBy(-2, -2).Contains(o.Box!.Value.Center))];
    }

    /// <summary>Something to choose in a list or menu.</summary>
    public static bool IsEntryOfAList(ControlNode n) => n.IsEntry || n.Type == UiaType.MenuItem || n is { Type: UiaType.CheckBox or UiaType.RadioButton, Parent.Type: UiaType.Menu };

    /// <summary>The drop-down that an entry belongs to, else the list or menu that it is in.</summary>
    private static ControlNode? ListAround(ControlNode entry) =>
        entry.Around().TakeWhile(a => !a.IsPage).FirstOrDefault(a => a.Type == UiaType.ComboBox) ??
        entry.Around().FirstOrDefault(a => a.Type is UiaType.List or UiaType.Menu or UiaType.Tree or UiaType.DataGrid);

    /// <summary>The entries of a list, also those that nobody sees. A submenu is one of them, and what is in it is not.</summary>
    public static List<ControlNode> EntriesOf(ControlNode list)
    {
        var entries = new List<ControlNode>();
        Walk(list);
        return entries;

        void Walk(ControlNode around)
        {
            foreach (var n in around.Children)
                if (IsEntryOfAList(n)) entries.Add(n);
                else if (n.Type is not (UiaType.Edit or UiaType.Button or UiaType.ScrollBar)) Walk(n);
        }
    }

    /// <summary>What can be chosen of these without being on screen. There is no place where it could be clicked, so it has that of its list.</summary>
    public static List<(AXNodeSnapshot Snapshot, ControlNode Node)> Unseen(IEnumerable<ControlNode> entries, RectD list)
    {
        var unseen = new List<(AXNodeSnapshot, ControlNode)>();
        foreach (var n in entries)
        {
            string role = n.Type == UiaType.MenuItem ? "MenuItem" : n.Type == UiaType.TreeItem ? "TreeItem" : n.Type switch { UiaType.CheckBox => "CheckBox", UiaType.RadioButton => "RadioButton", _ => "ListItem" };
            string title = OwnName(n, role);
            if (title.Length == 0) title = NameFor(n, role);
            if (title.Length == 0 || SensitiveFields.Hides(role, n.Name, n.AutomationId, n.HelpText)) continue;
            unseen.Add((new AXNodeSnapshot(0, role, Safe(title, LongestTitle), null, (int)Math.Round(list.X), (int)Math.Round(list.Y), (int)Math.Round(list.Width), (int)Math.Round(list.Height),
                IsEnabled: n.IsEnabled, IsSelected: n.IsSelected) { Key = n.Key, InPopup = true, IsOutOfView = true }, n));
        }
        return unseen;
    }

    private static RectD Around(List<ControlNode> some)
    {
        double left = some.Min(o => o.Box!.Value.Left), top = some.Min(o => o.Box!.Value.Top);
        return new RectD(left, top, some.Max(o => o.Box!.Value.Right) - left, some.Max(o => o.Box!.Value.Bottom) - top);
    }

    private static CellAddress? AddressOf(ControlNode n) => CellAddress.Parse(n.AutomationId) ?? CellAddress.Parse(n.Name);

    /// <summary>The cells of a sheet as text. Null when these are too few to be one: a row can be called "A4" as well.</summary>
    public static string? Sheet(string name, IReadOnlyDictionary<CellAddress, ControlNode> cells, string? chosenCells = null)
    {
        if (cells.Count < 12) return null;
        var rows = cells.Keys.Select(c => c.Row).Distinct().Order().ToList();
        var columns = cells.Keys.Select(c => c.Column).Distinct().Order().ToList();
        if (rows.Count < 2 || columns.Count < 2) return null;
        var lines = cells.Where(c => !string.IsNullOrWhiteSpace(c.Value.Value)).GroupBy(c => c.Key.Row).OrderBy(g => g.Key)
            .Select(g => (g.Key, g.OrderBy(c => c.Key.Column).Select(c => (c.Key.Column, Clean(c.Value.Value!))).ToList())).ToList();
        if (chosenCells is null && cells.FirstOrDefault(c => c.Value.HasFocus || c.Value.IsSelected == true) is { Value: not null } chosen) chosenCells = chosen.Key.ToString();
        return SheetText.Write(name, rows, columns, chosenCells ?? string.Empty, lines);
    }

    /// <summary>The field over a sheet that says which cells are chosen. The cells themselves do not always know.</summary>
    public static ControlNode? NameBox(ControlNode root, ControlNode table) => root.All().FirstOrDefault(n =>
        n.Type is UiaType.Edit or UiaType.ComboBox && CellAddress.Chosen(n.Value) is not null && n.Box is { } box && table.Box is { } sheet && box.Bottom <= sheet.Y + 2);

    /// <summary>LibreOffice calls a document by its address: "file:///home/anna/my%20list.xlsx - LibreOffice Spreadsheets".</summary>
    public static string? FileIn(string name)
    {
        if (!name.StartsWith("file:///", StringComparison.Ordinal)) return null;
        int end = name.LastIndexOf(" - ", StringComparison.Ordinal);
        return Uri.TryCreate(end > 0 ? name[..end] : name, UriKind.Absolute, out var address) && address.IsFile ? address.LocalPath : null;
    }

    private static bool IsLargeEnough(RectD? box) => box is { Width: >= 4, Height: >= 4 };

    /// <summary>"SearchBox" says something, "view_1007" and "40965" do not.</summary>
    [GeneratedRegex("^[A-Za-z][A-Za-z ]{2,40}$")]
    private static partial Regex MakersName();
}
