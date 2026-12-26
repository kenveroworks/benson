using Benson.Core.Accessibility;

namespace Benson.Linux.Platform.AtSpi;

/// <summary>
/// What the parts of a GTK 4 window are called, and which of them are worth telling. One control is often several there, one
/// in the other, and its words are labels of their own. A name can be missing, be said twice, be the name of a class, or be
/// made of everything that is in the control.
/// </summary>
internal static class Gtk4Names
{
    // Before this version a thing without a name is called after its class. Later its name is made of the words in it.
    private static readonly Version NamesFromWords = new(4, 14);
    // What goes over to the control inside when the one around it is not told.
    private static readonly int[] Shared = [AtspiState.Selected, AtspiState.Selectable, AtspiState.Checked, AtspiState.Expandable, AtspiState.Expanded];

    /// <summary>The name without what GTK adds by itself: the name of a class, or the label once more with the mark for its key, as in "Con_nect Connect".</summary>
    public static string Clean(string told, Version version)
    {
        string name = told.Trim();
        if (version < NamesFromWords && name.Length > 3 && (name.StartsWith("Gtk", StringComparison.Ordinal) || name.StartsWith("Adw", StringComparison.Ordinal)) && char.IsUpper(name[3]) && name.All(char.IsLetterOrDigit)) return string.Empty;
        int length = (name.Length - 2) / 2;
        if (name.Length < 4 || name.Length % 2 != 0 || name[length + 1] != ' ') return name;
        string marked = name[..(length + 1)], plain = name[(length + 2)..];
        return marked.IndexOf('_') is >= 0 and var mark && marked.Remove(mark, 1) == plain ? plain : name;
    }

    /// <summary>All that is in it, without what has opened over the window from there.</summary>
    public static IEnumerable<AtspiNode> In(AtspiNode n)
    {
        foreach (var part in n.Parts)
        {
            if (part.IsPopover) continue;
            yield return part;
            foreach (var inner in In(part)) yield return inner;
        }
    }

    private static AtspiRoleKind KindOf(AtspiNode n) => AtspiRoles.Classify(n.RoleName, n.Is(AtspiState.Editable)).Kind;
    private static bool IsControl(AtspiNode n) => KindOf(n) == AtspiRoleKind.Interactive;
    private static bool NeedsLabel(AtspiNode n) => AtspiRoles.Classify(n.RoleName, n.Is(AtspiState.Editable)) is { IsTextInput: true } or { Role: "CheckBox" or "Switch" or "RadioButton" or "Slider" };
    private static bool IsButton(AtspiNode n) => n.RoleName is "push button" or "toggle button" or AtspiRoles.MenuButton;

    /// <summary>The controls that are told of those in it, but not what is in these.</summary>
    private static IEnumerable<AtspiNode> ControlsIn(AtspiNode n) =>
        n.Parts.Where(p => !p.IsPopover).SelectMany(p => IsControl(p) && !p.IsLeftOut ? [p] : ControlsIn(p));

    /// <summary>The words and pictures in it that belong to no other control.</summary>
    private static IEnumerable<AtspiNode> ContentIn(AtspiNode n) =>
        n.Parts.Where(p => !p.IsPopover && !IsControl(p)).SelectMany(p => KindOf(p) == AtspiRoleKind.ContentLeaf ? [p] : ContentIn(p));

    private static List<string> WordsIn(AtspiNode n) =>
        [.. ContentIn(n).Where(p => p.RoleName != "image").Select(p => p.Name.Trim()).Where(w => w.Length > 0)];

    /// <summary>Whether something can be written in it. Its name is made of all that is in it, so what someone typed there is part of that.</summary>
    public static bool HoldsField(AtspiNode n) => In(n).Any(p => AtspiRoles.IsPasswordRole(p.RoleName) || AtspiRoles.Classify(p.RoleName, p.Is(AtspiState.Editable)).IsTextInput);

    /// <summary>Whether it has neither a name nor words of its own, so that only its label or its tooltip can say what it is.</summary>
    public static bool IsNameless(AtspiNode n) => IsControl(n) && n.Name.Trim().Length == 0 && !ControlsIn(n).Any() && WordsIn(n).Count == 0;

    /// <summary>Takes the names away that are only the class of an app's own part.</summary>
    public static void DropClasses(IEnumerable<AtspiNode> nodes, Version version)
    {
        if (version >= NamesFromWords) return;
        foreach (var n in nodes.Where(n => IsControl(n) && LooksLikeAClass(n.Name) && !WordsIn(n).Contains(n.Name))) n.Name = string.Empty;
    }

    /// <param name="nodes">What holds something comes before it, as in the walk.</param>
    public static void Name(IReadOnlyList<AtspiNode> nodes)
    {
        for (int i = nodes.Count - 1; i >= 0; i--)
            if (IsControl(nodes[i])) NameControl(nodes[i]);
        // The closest thing around the two is the one that has a name.
        foreach (var group in nodes.Where(n => n.RoleName is "grouping" or "panel").Reverse()) NameArrow(group);
    }

    private static void NameControl(AtspiNode n)
    {
        var words = WordsIn(n);
        var inside = ControlsIn(n).ToList();
        bool isEntry = n.RoleName is "list item" or "tree item" or "table row" or "table cell" or "page tab";
        n.Name = n.RoleName != "combo box" && HoldsField(n) ? string.Empty : n.Name.Trim();

        if (n.RoleName == "combo box") NameDropDown(n, words, inside);
        else if (n.RoleName == "table row" && inside.Count(c => c.RoleName == "table cell") > 1) JoinCells(n, inside);
        else if (n.RoleName == "table row" && n.Parts.Count > 0 && n.Parts.All(p => p.RoleName == "filler"))
        {
            // The line above a list, with the names of its columns. Each of them is a place to click, and the line is none.
            n.IsLeftOut = true;
            return;
        }
        else if (words.Count > 0)
        {
            // What a row, a cell or a tab shows says more than the name that the app gives it: "Home", not "Open Personal Folder".
            bool isToldTwice = n.Name == words[0] + " " + words[0] || (inside.Count > 0 && n.Name.StartsWith(words[0] + " ", StringComparison.Ordinal));
            if (isEntry || isToldTwice) n.Name = words[0];
            else if (n.Name.Length == 0) n.Name = string.Join(' ', words);
        }
        foreach (var said in ContentIn(n).Where(c => n.Name.Contains(c.Name.Trim(), StringComparison.Ordinal) || n.Says == c.Name.Trim())) said.IsLeftOut = true;

        // Until 4.10 a button that stays pressed is told like any other.
        if (n.RoleName == "push button" && n.Is(AtspiState.Pressed)) n.RoleName = "toggle button";
        // GTK 4 says that something is chosen, but not of the others that they could be.
        if (n.Is(AtspiState.Selected)) n.States |= 1UL << AtspiState.Selectable;
        if (inside.Count != 1 || n.RoleName == "combo box") return;
        var inner = inside[0];
        if (IsButton(n) && IsButton(inner) && words.Count == 0)
        {
            // A button that opens a menu is a button in a button.
            if (inner.Name.Length == 0) inner.Name = n.Name;
            inner.RoleName = AtspiRoles.MenuButton;
        }
        // The words of a row are the name of the switch or the field in it.
        else if (isEntry && inner.Name.Length == 0 && n.Name.Length > 0 && NeedsLabel(inner)) inner.Name = n.Name;
        else if (!(n.RoleName == "table row" && inner.RoleName == "table cell") && (inner.Name != n.Name || n.Name.Length == 0)) return;
        inner.States |= n.States & Shared.Aggregate(0UL, static (all, s) => all | (1UL << s));
        if (n.Is(AtspiState.Focused) && !AtspiRoles.Classify(inner.RoleName, inner.Is(AtspiState.Editable)).IsTextInput) inner.States |= 1UL << AtspiState.Focused;
        n.IsLeftOut = true;
    }

    /// <summary>A drop-down holds a button, or a list with one entry, that shows what is chosen, and is often called after that itself.</summary>
    private static void NameDropDown(AtspiNode n, List<string> words, List<AtspiNode> inside)
    {
        var shows = inside.FirstOrDefault();
        n.Says = shows?.Name ?? (words.Count == 0 ? n.Name : words[^1]);
        if (n.Name == n.Says) n.Name = string.Empty;
        if (n.Name.Length == 0 && words.Count > 0 && words[0] != n.Says) n.Name = words[0];
        n.States |= 1UL << AtspiState.Expandable;
        if (n.HasPopover || inside.Exists(c => c.Is(AtspiState.Pressed) || c.Is(AtspiState.Checked))) n.States |= 1UL << AtspiState.Expanded;
        // Only the button in it can be pressed through the app.
        if (shows is not null && IsButton(shows)) (n.Ref, n.Told) = (shows.Ref, shows.Told);
        foreach (var part in inside) part.IsLeftOut = true;
    }

    /// <summary>A line of a table is one thing to choose. Its cells are what it says, and a button in one stays a button.</summary>
    private static void JoinCells(AtspiNode row, List<AtspiNode> inside)
    {
        var cells = inside.Where(c => c.RoleName == "table cell").ToList();
        var says = cells.Select(c => string.Join(' ', WordsIn(c))).Where(w => w.Length > 0).ToList();
        if (says.Count > 0) row.Name = string.Join(AtspiWindowReader.Column, says);
        foreach (var cell in cells)
        {
            cell.IsLeftOut = true;
            foreach (var said in ContentIn(cell)) said.IsLeftOut = true;
        }
    }

    /// <summary>A button and the narrow one beside it that opens more choices of the same. See <see cref="AtspiWindowReader.NameArrows"/>.</summary>
    private static void NameArrow(AtspiNode group)
    {
        if (ControlsIn(group).Take(3).ToList() is not [{ RoleName: "push button" or "toggle button", Box: { } at } main, { RoleName: AtspiRoles.MenuButton, Box: { } beside } arrow]) return;
        if (Math.Abs(at.Right - beside.X) > 6 || beside.Width >= at.Width || (arrow.Name.Length > 0 && arrow.Name != main.Name)) return;
        if (group.Name.Trim() is { Length: > 0 } name && name != main.Name) main.Name = name;
        else if (main.Name.Length > 0) arrow.Name = main.Name + ControlTree.ArrowMark;
    }

    /// <summary>One word with capitals inside, such as "EditorSidebar". A name that people read is seldom like that, and then its tooltip or label says it too.</summary>
    private static bool LooksLikeAClass(string name)
    {
        if (name.Length < 4 || !char.IsUpper(name[0]) || !name.All(char.IsAsciiLetterOrDigit)) return false;
        for (int i = 1; i < name.Length - 1; i++)
            if (char.IsUpper(name[i]) && char.IsLower(name[i + 1]) && char.IsLower(name[i - 1])) return true;
        return false;
    }
}
