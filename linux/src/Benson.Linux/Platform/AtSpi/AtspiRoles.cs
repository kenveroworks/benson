using Benson.Core.Security;
namespace Benson.Linux.Platform.AtSpi;

/// <summary>How an AT-SPI role is used in Benson's element list.</summary>
public enum AtspiRoleKind
{
    /// <summary>Not listed; children are still walked.</summary>
    Container,
    /// <summary>A control the model can press or type into.</summary>
    Interactive,
    /// <summary>Short visible text or an image, listed when it has a name.</summary>
    ContentLeaf,
    /// <summary>Never listed and never walked (separators, scroll bars, tooltips).</summary>
    Ignored
}

public readonly record struct AtspiRoleInfo(string Role, AtspiRoleKind Kind, bool IsLeaf, bool IsTextInput);

/// <summary>
/// Maps AT-SPI role names (GetRoleName, which is not localized) to the short role names the shared core
/// matches on, the same names the Windows app reports from UI Automation (Button, Edit, CheckBox...).
/// </summary>
public static class AtspiRoles
{
    /// <summary>What Benson calls a button that opens choices. AT-SPI has only "toggle button" for it.</summary>
    public const string MenuButton = "menu button";

    // The roles by their number (GetRole), which never changes.
    private static readonly string[] Names = (
        "invalid|accelerator label|alert|animation|arrow|calendar|canvas|check box|check menu item|color chooser|column header|combo box|date editor|" +
        "desktop icon|desktop frame|dial|dialog|directory pane|drawing area|file chooser|filler|focus traversable|font chooser|frame|glass pane|html container|" +
        "icon|image|internal frame|label|layered pane|list|list item|menu|menu bar|menu item|option pane|page tab|page tab list|panel|password text|popup menu|" +
        "progress bar|push button|radio button|radio menu item|root pane|row header|scroll bar|scroll pane|separator|slider|spin button|split pane|status bar|" +
        "table|table cell|table column header|table row header|tearoff menu item|terminal|text|toggle button|tool bar|tool tip|tree|tree table|unknown|" +
        "viewport|window|extended|header|footer|paragraph|ruler|application|autocomplete|editbar|embedded|entry|chart|caption|document frame|heading|page|" +
        "section|redundant object|form|link|input method window|table row|tree item|document spreadsheet|document presentation|document text|document web|" +
        "document email|comment|list box|grouping|image map|notification|info bar|level bar|title bar|block quote|audio|video|definition|article|landmark|log|" +
        "marquee|math|rating|timer|static|math fraction|math root|subscript|superscript|description list|description term|description value|footnote|" +
        "content deletion|content insertion|mark|suggestion|push button menu|switch").Split('|');

    /// <summary>
    /// The name of the role with this number. GTK 4 has names of its own ("checkbox", "text box"), and only the number says
    /// which field is for a password.
    /// </summary>
    public static string NameOf(uint number) => number < Names.Length ? Names[number] : "unknown";

    public static AtspiRoleInfo Classify(string roleName, bool editable)
    {
        string r = (roleName ?? string.Empty).Trim().ToLowerInvariant();
        switch (r)
        {
            case "push button" or "push button menu" or "toggle button" or "button":
                return new("Button", AtspiRoleKind.Interactive, IsLeaf: true, IsTextInput: false);
            case MenuButton:
                return new("MenuButton", AtspiRoleKind.Interactive, IsLeaf: true, IsTextInput: false);
            case "check box":
                return new("CheckBox", AtspiRoleKind.Interactive, true, false);
            case "switch" or "toggle switch":
                return new("Switch", AtspiRoleKind.Interactive, true, false);
            case "radio button":
                return new("RadioButton", AtspiRoleKind.Interactive, true, false);
            case "check menu item" or "radio menu item" or "menu item" or "tearoff menu item":
                return new("MenuItem", AtspiRoleKind.Interactive, false, false);
            case "menu":
                return new("MenuItem", AtspiRoleKind.Interactive, false, false);
            case "link":
                return new("Hyperlink", AtspiRoleKind.Interactive, true, false);
            case "entry" or "password text" or "editbar":
                return new("Edit", AtspiRoleKind.Interactive, true, true);
            case "spin button":
                return new("Spinner", AtspiRoleKind.Interactive, true, true);
            case "combo box" or "autocomplete":
                return new("ComboBox", AtspiRoleKind.Interactive, false, true);
            case "page tab":
                return new("TabItem", AtspiRoleKind.Interactive, false, false);
            case "list item":
                return new("ListItem", AtspiRoleKind.Interactive, false, false);
            case "tree item":
                return new("TreeItem", AtspiRoleKind.Interactive, false, false);
            case "table row":
                return new("Row", AtspiRoleKind.Interactive, false, false);
            case "table cell":
                return new("Cell", AtspiRoleKind.Interactive, false, false);
            case "slider":
                return new("Slider", AtspiRoleKind.Interactive, true, false);
            case "icon":
                return new("ListItem", AtspiRoleKind.Interactive, true, false);
            case "terminal":
                return new("Document", AtspiRoleKind.Interactive, true, true);
            case "document web" or "document frame" or "document text" or "document email" or "document spreadsheet" or "document presentation":
                return new("Document", AtspiRoleKind.Container, false, editable);
            case "text":
                return editable
                    ? new("Edit", AtspiRoleKind.Interactive, true, true)
                    : new("Text", AtspiRoleKind.ContentLeaf, false, false);
            case "label" or "static" or "heading" or "caption" or "status bar":
                return new("Text", AtspiRoleKind.ContentLeaf, true, false);
            case "image" or "image map":
                return new("Image", AtspiRoleKind.ContentLeaf, true, false);
            case "separator" or "scroll bar" or "tool tip" or "invalid" or "redundant object":
                return new(string.Empty, AtspiRoleKind.Ignored, true, false);
            default:
                // Editable sections (contenteditable editors in browsers) are typing targets.
                if (editable && r is "section" or "paragraph" or "panel" or "grouping")
                    return new("Edit", AtspiRoleKind.Interactive, false, true);
                return new(string.Empty, AtspiRoleKind.Container, false, false);
        }
    }

    /// <summary>What a control is to <see cref="DialogReader{TNode}"/>.</summary>
    public static DialogPart DialogPartOf(string roleName, bool editable, bool multiLine)
    {
        string r = (roleName ?? string.Empty).Trim().ToLowerInvariant();
        if (r is "dialog" or "alert") return DialogPart.Dialog;
        if (editable) return multiLine ? DialogPart.LongText : DialogPart.Other;
        if (r == "heading") return DialogPart.Heading;
        if (r is "table" or "tree" or "tree table" or "menu bar" or "tool bar") return DialogPart.Other;
        // A browser names a paragraph after its text only in its pieces, so it is walked like any other container.
        return Classify(r, editable: false) switch
        {
            { Role: "Button" } => DialogPart.Button,
            { Role: "Hyperlink" } => DialogPart.Link,
            { Role: "Text" } => DialogPart.Text,
            { Kind: AtspiRoleKind.Container } => DialogPart.Group,
            _ => DialogPart.Other
        };
    }

    public static bool IsPasswordRole(string roleName) =>
        string.Equals((roleName ?? string.Empty).Trim(), "password text", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Something the program draws itself, such as a slide in the side bar of a presentation or a file among its icons. The
    /// program has no word for what it is, but it has a name and nothing in it, and it can be chosen: an entry of a list.
    /// </summary>
    public static bool IsDrawnEntry(string roleName, string name, int parts, bool canBeChosen) =>
        canBeChosen && parts == 0 && name.Trim().Length > 0 && IsDrawn(roleName);

    /// <summary>Of such a thing the program does not say either whether it can be used: a file in the bin is not greyed out.</summary>
    public static bool IsDrawn(string roleName) => roleName is "panel" or "canvas" or "drawing area" or "filler" or "grouping" or "section" or "unknown" or "extended";

    /// <summary>Action names that mean "activate this", in order of preference.</summary>
    public static readonly string[] PressActionNames = ["click", "press", "activate", "jump", "toggle", "open", "select", "expand or contract", "switch"];

    /// <summary>
    /// A row, a cell or an entry of a list. To press it is to choose it, as with one click. Its "activate" or "open" is the
    /// double click: it opens the file, or closes a list without choosing anything.
    /// </summary>
    public static bool IsEntryOfAList(string role) => role is "Cell" or "Row" or "ListItem" or "TreeItem";

    /// <summary>
    /// Whether this is something to choose in a menu or list, and not a part around several of them. A menu inside a menu is a
    /// submenu, while one inside anything else is the list itself.
    /// </summary>
    public static bool IsEntry(string roleName, string around) =>
        roleName is "menu item" or "check menu item" or "radio menu item" or "list item" or "tree item" or "table cell" || (roleName == "menu" && around is "menu" or "popup menu");

    /// <summary>
    /// Index of the best press action, or 0 when none of the names match but actions exist. For an entry of a list only what
    /// is one click, else -1. That is also the answer without a match when <paramref name="isExact"/> is set, for apps that
    /// give all kinds of commands beside the press: "clipboard.cut", "listitem.scroll-to".
    /// </summary>
    public static int PickPressAction(IReadOnlyList<string> actionNames, bool isEntry = false, bool isExact = false)
    {
        if (actionNames.Count == 0) return -1;
        foreach (var preferred in PressActionNames)
        {
            if (isEntry && preferred is "activate" or "open" or "expand or contract") continue;
            for (int i = 0; i < actionNames.Count; i++)
            {
                if (string.Equals(actionNames[i]?.Trim(), preferred, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
        }
        return isEntry || isExact ? -1 : 0;
    }
}
