using Benson.Core.Models;

namespace Benson.Core.Accessibility;

/// <summary>The control types of Windows UI Automation.</summary>
public static class UiaType
{
    public const int Button = 50000, Calendar = 50001, CheckBox = 50002, ComboBox = 50003, Edit = 50004, Hyperlink = 50005, Image = 50006,
        ListItem = 50007, List = 50008, Menu = 50009, MenuBar = 50010, MenuItem = 50011, ProgressBar = 50012, RadioButton = 50013, ScrollBar = 50014,
        Slider = 50015, Spinner = 50016, StatusBar = 50017, Tab = 50018, TabItem = 50019, Text = 50020, ToolBar = 50021, ToolTip = 50022, Tree = 50023,
        TreeItem = 50024, Custom = 50025, Group = 50026, Thumb = 50027, DataGrid = 50028, DataItem = 50029, Document = 50030, SplitButton = 50031,
        Window = 50032, Pane = 50033, Header = 50034, HeaderItem = 50035, Table = 50036, TitleBar = 50037, Separator = 50038;
}

/// <summary>One control as UI Automation describes it, with what is in it. What a control does not say is null.</summary>
public sealed class ControlNode
{
    public ControlNode? Parent { get; private set; }
    public List<ControlNode> Children { get; } = [];

    public int Type { get; init; }
    public string Name { get; init; } = string.Empty;
    public string AutomationId { get; init; } = string.Empty;
    public string ClassName { get; init; } = string.Empty;
    public string HelpText { get; init; } = string.Empty;
    /// <summary>What the control calls its type, in the language of the system.</summary>
    public string TypeWord { get; init; } = string.Empty;
    /// <summary>Null when it is nowhere, or has no size.</summary>
    public RectD? Box { get; init; }
    public bool IsOffscreen { get => _saysOffscreen && !IsInHangingMenu; init => _saysOffscreen = value; }
    private readonly bool _saysOffscreen;
    /// <summary>It is on screen, whatever it says itself, and what the app says to be at its place is what lies under it.</summary>
    public bool IsInHangingMenu { get; set; }
    public bool IsEnabled { get; init; } = true;
    public bool HasFocus { get; init; }
    public bool CanFocus { get; init; }
    public bool IsPassword { get; init; }
    public bool IsDialog { get; init; }
    public bool IsModal { get; init; }
    public string? Value { get; init; }
    /// <summary>Whether <see cref="Value"/> can only be read.</summary>
    public bool? IsReadOnly { get; init; }
    public bool? IsOn { get; init; }
    public bool? IsSelected { get; init; }
    public bool? IsExpanded { get; init; }
    /// <summary>The amount of a slider or number field.</summary>
    public double? Number { get; init; }
    /// <summary>The smallest and the largest number that a number field takes. It is asked for only when somebody wants to know.</summary>
    public (double Min, double Max)? Range => _range ??= AskRange?.Invoke();
    private (double Min, double Max)? _range;
    public Func<(double Min, double Max)?>? AskRange { get; init; }
    public bool CanInvoke { get; init; }
    /// <summary>It gives its text piece by piece, as an editor or a page does.</summary>
    public bool HasText { get; init; }
    /// <summary>The window handle, when this control is a window of its own.</summary>
    public nint Window { get; init; }
    /// <summary>The same at every reading.</summary>
    public string Key { get; init; } = string.Empty;
    /// <summary>What the platform needs to reach the control again.</summary>
    public object? Handle { get; init; }

    public ControlNode Add(ControlNode child)
    {
        child.Parent = this;
        Children.Add(child);
        return this;
    }

    /// <summary>This one and everything in it, in the order of the app.</summary>
    public IEnumerable<ControlNode> All()
    {
        yield return this;
        foreach (var child in Children)
            foreach (var n in child.All()) yield return n;
    }

    public IEnumerable<ControlNode> Around()
    {
        for (var up = Parent; up is not null; up = up.Parent) yield return up;
    }

    public bool IsEntry => Type is UiaType.ListItem or UiaType.TreeItem or UiaType.DataItem;

    /// <summary>A web page. Browsers give its address as the value of the document.</summary>
    public bool IsPage => Type == UiaType.Document && Value is { Length: > 0 } address && (address.IndexOf("://", StringComparison.Ordinal) is > 0 and < 40 || address.StartsWith("about:", StringComparison.OrdinalIgnoreCase));

    /// <summary>A page of a website. Firefox shows its own dialogs as pages too.</summary>
    public bool IsWebPage => IsPage && !(Value!.StartsWith("chrome://", StringComparison.OrdinalIgnoreCase) && Value.Contains(".xhtml", StringComparison.OrdinalIgnoreCase));

    /// <summary>A page's dialog is only a group that is marked as one, and older apps give it just the name of its type.</summary>
    public bool SaysDialog => IsDialog || TypeWord.Contains("dialog", StringComparison.OrdinalIgnoreCase) || (Type == UiaType.Window && (IsModal || ClassName is "#32770" or "ContentDialog"));
}
