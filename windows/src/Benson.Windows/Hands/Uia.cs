using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Windows.Native;

namespace Benson.Windows.Hands;

/// <summary>Talks to UI Automation: reads controls with everything about them in one call, and asks them to act.</summary>
internal static partial class Uia
{
    private const int InvokePattern = 10000, ValuePattern = 10002, RangeValuePattern = 10003, ExpandCollapsePattern = 10005, GridPattern = 10006,
        SelectionItemPattern = 10010, TextPattern = 10014, TogglePattern = 10015, ScrollItemPattern = 10017, LegacyPattern = 10018, ItemContainerPattern = 10019,
        VirtualizedItemPattern = 10020;

    private const int CanScroll = 30034, RuntimeId = 30000, ProcessId = 30002, ControlType = 30003, TypeWord = 30004, Name = 30005, HasFocus = 30008, CanFocus = 30009, IsEnabled = 30010,
        AutomationId = 30011, ClassName = 30012, HelpText = 30013, IsPassword = 30019, WindowHandle = 30020, IsOffscreen = 30022, FrameworkId = 30024, AriaProperties = 30102, ProviderDescription = 30107,
        Box = 30001, CanInvoke = 30031, HasText = 30040, Value = 30045, ValueIsReadOnly = 30046, Number = 30047, Smallest = 30049, Largest = 30050, ExpandState = 30070, IsWindowModal = 30077,
        IsSelected = 30079, ToggleState = 30086, OlderState = 30096, ControllerFor = 30104, IsDialog = 30174;

    /// <summary>STATE_SYSTEM_BUSY and STATE_SYSTEM_DEFAULT</summary>
    private const int Busy = 0x800, Default = 0x100;

    /// <summary>Everything that <see cref="Describe"/> takes from a control.</summary>
    private static readonly int[] Properties =
    [
        RuntimeId, ProcessId, ControlType, TypeWord, Name, HasFocus, CanFocus, IsEnabled, AutomationId, ClassName, HelpText, IsPassword, WindowHandle, IsOffscreen, Box,
        CanInvoke, HasText, Value, ValueIsReadOnly, Number, ExpandState, IsWindowModal, IsSelected, ToggleState, IsDialog
    ];

    private const int TextIsReadOnly = 40015;
    private const int ThisOne = 1, OnlyChildren = 2, Inside = 4, Whole = 7;

    /// <summary>UIA_E_ELEMENTNOTAVAILABLE: the control is gone.</summary>
    private const int Gone = unchecked((int)0x80040201);
    private const int NotEnabled = unchecked((int)0x80040200);

    /// <summary>How long an app may take for one answer. A page of thousands of parts needs 0.4 s, and one that is busy may never answer.</summary>
    private const uint AnswerMs = 2500;

    private sealed record Session(IUIAutomation2 Client, IUIAutomationCacheRequest One, IUIAutomationCacheRequest Seen, IUIAutomationCacheRequest SeenWithToolkit, IUIAutomationCacheRequest All, IUIAutomationCacheRequest Raw, IUIAutomationCacheRequest State, IUIAutomationTreeWalker Walker);

    // Made on a thread of the pool. On the thread of a window every answer would have to wait for that window's messages.
    private static readonly Lazy<Session> Open = new(() => Task.Run(Connect).GetAwaiter().GetResult());

    private static Session Connect()
    {
        var client = (IUIAutomation2)new CUIAutomation8();
        client.TransactionTimeout = AnswerMs;
        client.ConnectionTimeout = AnswerMs;
        // Reading must not move the keyboard, and pressing says itself when it should.
        client.AutoSetFocus = 0;
        var seen = client.CreateAndCondition(client.ControlViewCondition, client.CreatePropertyCondition(IsOffscreen, false));
        var state = client.CreateCacheRequest();
        state.AddProperty(OlderState);
        state.AddProperty(AriaProperties);
        return new Session(client, Request(ThisOne, client.ControlViewCondition), Request(Whole, seen), Request(Whole, seen, FrameworkId), Request(Whole, client.ControlViewCondition), Request(Whole, client.RawViewCondition), state, client.ControlViewWalker);

        IUIAutomationCacheRequest Request(int scope, IUIAutomationCondition filter, params int[] more)
        {
            var request = client.CreateCacheRequest();
            foreach (int property in Properties.Concat(more)) request.AddProperty(property);
            request.TreeScope = scope;
            request.TreeFilter = filter;
            return request;
        }
    }

    // ---------------- reading ----------------

    /// <summary>Everything on screen in a window, in one call. The windows that belong to it are part of it: menus, lists, dialogs.</summary>
    /// <param name="leaveOut">Windows in it that are not to be read.</param>
    /// <param name="onChromium">Told whether it is built on Chromium. Null when nobody needs to know.</param>
    public static ControlNode Read(IntPtr window, Func<nint, bool>? leaveOut = null, Action<bool>? onChromium = null)
    {
        var s = Open.Value;
        var top = s.Client.ElementFromHandle(window).BuildUpdatedCache(onChromium is null ? s.Seen : s.SeenWithToolkit);
        var root = Tree(top, KeyOf(top) ?? window.ToString(), leaveOut);
        onChromium?.Invoke(IsChromium(top, 3));
        return root;
    }

    /// <summary>Everything in a window, also what is off screen, with the boxes that hold a paragraph or a post together.</summary>
    public static ControlNode ReadWhole(IntPtr window)
    {
        var s = Open.Value;
        var top = s.Client.ElementFromHandle(window).BuildUpdatedCache(s.Raw);
        return Tree(top, KeyOf(top) ?? window.ToString(), null);
    }

    private static bool IsChromium(IUIAutomationElement e, int levels) =>
        e.CachedFrameworkId == "Chrome" || (levels > 0 && Children(e).Any(c => IsChromium(c, levels - 1)));

    private static ControlNode Tree(IUIAutomationElement e, string key, Func<nint, bool>? leaveOut)
    {
        var node = Describe(e, key);
        Dictionary<string, int>? nameless = null;
        foreach (var child in Children(e))
        {
            if (leaveOut is not null && child.CachedNativeWindowHandle is var window && window != IntPtr.Zero && leaveOut(window)) continue;
            string? id = KeyOf(child);
            if (id is null)
            {
                // Parts of older apps have no number. They are known by where they are and what they are called.
                id = $"{key}/{child.CachedControlType - UiaType.Button}:{child.CachedName}";
                nameless ??= [];
                int before = nameless.GetValueOrDefault(id);
                nameless[id] = before + 1;
                if (before > 0) id += "#" + before;
            }
            node.Add(Tree(child, id, leaveOut));
        }
        return node;
    }

    private static IEnumerable<IUIAutomationElement> Children(IUIAutomationElement e) => List(e.GetCachedChildren());

    private static IEnumerable<IUIAutomationElement> List(IUIAutomationElementArray? some)
    {
        for (int i = 0, count = some?.Length ?? 0; i < count; i++) yield return some!.GetElement(i);
    }

    private static string? KeyOf(IUIAutomationElement e) => Get(e, RuntimeId) is int[] { Length: > 0 } id ? string.Join('.', id) : null;

    private static ControlNode Describe(IUIAutomationElement e, string? key = null)
    {
        int type = e.CachedControlType;
        var box = e.CachedBoundingRectangle;
        return new ControlNode
        {
            Type = type,
            Name = e.CachedName ?? string.Empty,
            AutomationId = e.CachedAutomationId ?? string.Empty,
            ClassName = e.CachedClassName ?? string.Empty,
            HelpText = e.CachedHelpText ?? string.Empty,
            TypeWord = type is UiaType.Window or UiaType.Pane or UiaType.Group or UiaType.Custom or UiaType.Edit ? e.CachedLocalizedControlType ?? string.Empty : string.Empty,
            Box = box is { Width: > 0, Height: > 0 } ? new RectD(box.Left, box.Top, box.Width, box.Height) : null,
            IsOffscreen = e.CachedIsOffscreen != 0,
            IsEnabled = e.CachedIsEnabled != 0,
            HasFocus = e.CachedHasKeyboardFocus != 0,
            CanFocus = e.CachedIsKeyboardFocusable != 0,
            IsPassword = e.CachedIsPassword != 0,
            IsDialog = Get(e, IsDialog) is true,
            IsModal = type == UiaType.Window && Get(e, IsWindowModal) is true,
            Value = Get(e, Value) as string,
            IsReadOnly = Get(e, ValueIsReadOnly) as bool?,
            IsOn = Get(e, ToggleState) is int toggle and (0 or 1) ? toggle == 1 : null,
            IsSelected = Get(e, IsSelected) as bool?,
            IsExpanded = Get(e, ExpandState) is int state and >= 0 and <= 2 ? state != 0 : null,
            Number = Get(e, Number) as double?,
            AskRange = type == UiaType.Spinner ? () => RangeOf(e) : null,
            CanInvoke = Get(e, CanInvoke) is true,
            HasText = Get(e, HasText) is true,
            Window = e.CachedNativeWindowHandle,
            Key = key ?? KeyOf(e) ?? string.Empty,
            Handle = e
        };
    }

    private static (double Min, double Max)? RangeOf(IUIAutomationElement e)
    {
        try { return e.GetCurrentPropertyValue(Smallest) is double min && e.GetCurrentPropertyValue(Largest) is double max && double.IsFinite(min) && double.IsFinite(max) ? (min, max) : null; }
        catch { return null; } // the window is read without it
    }

    /// <summary>Null when the control does not say. Without asking like this, one that cannot be switched would read as neither on nor off.</summary>
    private static object? Get(IUIAutomationElement e, int property)
    {
        object? value = e.GetCachedPropertyValueEx(property, 1);
        return value is string or bool or int or double or int[] ? value : null;
    }

    private static IUIAutomationElement Element(ControlNode n) => (IUIAutomationElement)n.Handle!;

    /// <summary>An entry that nobody has seen yet knows only what its list told of it. It belongs to the app of the list.</summary>
    public static int PidOf(ControlNode n)
    {
        try { return Element(n).CachedProcessId; }
        catch (Exception) when (n is { IsEntry: true, Parent: not null }) { return PidOf(n.Parent); }
    }

    /// <summary>Something in it can be scrolled.</summary>
    public static bool Scrolls(ControlNode n)
    {
        try { return Element(n).GetCurrentPropertyValue(CanScroll) as bool? == true; }
        catch (COMException) { return false; }
    }

    /// <summary>The control as it is now, without what is in it. Null when it is gone.</summary>
    public static ControlNode? ReadAgain(ControlNode n)
    {
        try
        {
            var now = Describe(Element(n).BuildUpdatedCache(Open.Value.One), n.Key);
            now.IsInHangingMenu = n.IsInHangingMenu;
            return now;
        }
        catch (COMException ex) when (ex.HResult == Gone) { return null; }
    }

    /// <summary>The same with what is on screen of what is in it: some drop-downs say what is chosen only there.</summary>
    public static ControlNode? ReadAgainWithParts(ControlNode n)
    {
        try { return Tree(Element(n).BuildUpdatedCache(Open.Value.Seen), n.Key, null); }
        catch (COMException ex) when (ex.HResult == Gone) { return null; }
    }

    /// <summary>Whether Enter presses this button. Controls tell it only in the older way.</summary>
    public static bool IsDefault(ControlNode button)
    {
        try { return Element(button).BuildUpdatedCache(Open.Value.State).GetCachedPropertyValueEx(OlderState, 1) is int state && (state & Default) != 0; }
        catch (COMException) { return false; }
    }

    /// <summary>Whether the page itself says that it is still loading.</summary>
    public static bool IsBusy(ControlNode page)
    {
        try
        {
            var says = Element(page).BuildUpdatedCache(Open.Value.State);
            // Firefox says it the older way, Chromium in a list: "busy=true;readonly=true".
            return (says.GetCachedPropertyValueEx(OlderState, 1) is int state && (state & Busy) != 0) ||
                   (says.GetCachedPropertyValueEx(AriaProperties, 1) is string all && all.Split(';').Contains("busy=true"));
        }
        catch (COMException)
        {
            return false;
        }
    }

    /// <summary>
    /// The controls of a page that are outside what can be seen of it. Goes down through the page and stops when there are
    /// enough, because a long page has thousands. Then it goes up from where the visible part begins.
    /// </summary>
    public static List<ControlNode> OutsideView(ControlNode page, RectD view, int atMostBelow, int atMostAbove, int atMostMs)
    {
        List<ControlNode> below = [], above = [];
        var passed = new Stack<(ControlNode Node, int Depth)>();
        long end = Environment.TickCount64 + atMostMs;
        Down(page, 0);
        while (passed.TryPop(out var last) && above.Count < atMostAbove && Environment.TickCount64 <= end) Up(last.Node, last.Depth);
        return [.. below, .. above];

        void Down(ControlNode around, int depth)
        {
            if (depth > 60) return;
            foreach (var child in ChildrenOf(around))
            {
                if (below.Count >= atMostBelow || Environment.TickCount64 > end) return;
                // Above what can be seen, and so is all that is in it.
                if (child.Box is { } box && box.Bottom <= view.Y) passed.Push((child, depth + 1));
                else if (child is { IsOffscreen: true, Box: { } at } && ControlTree.IsBelow(at, view) && ControlTree.IsControl(child)) below.Add(child);
                else if (HasParts(child)) Down(child, depth + 1);
            }
        }

        void Up(ControlNode node, int depth)
        {
            if (above.Count >= atMostAbove || Environment.TickCount64 > end) return;
            if (ControlTree.IsControl(node)) above.Add(node);
            else if (HasParts(node) && depth <= 60)
                foreach (var child in Enumerable.Reverse(ChildrenOf(node))) Up(child, depth + 1);
        }

        static bool HasParts(ControlNode n) => n.Type is not (UiaType.Text or UiaType.Image or UiaType.Button or UiaType.Edit);
    }

    /// <summary>
    /// All entries of a list or menu, also those that nobody sees. Some lists make an entry only when it comes into view, and
    /// tell of the others one by one. IsWhole is false when there was no time to hear of them all.
    /// </summary>
    public static (List<ControlNode> Entries, bool IsWhole) EntriesOf(ControlNode list, int atMost, int atMostMs)
    {
        long end = Environment.TickCount64 + atMostMs;
        // Such a list tells of all. To read what is in it takes longer than that, the more of it there is.
        if (Pattern<IUIAutomationItemContainerPattern>(list, ItemContainerPattern) is { } all && Told(all, Describe(Element(list).BuildUpdatedCache(Open.Value.One), list.Key), null) is { Entries.Count: > 0 } direct) return direct;

        var whole = Tree(Element(list).BuildUpdatedCache(Open.Value.All), list.Key, null);
        var entries = ControlTree.EntriesOf(whole);
        bool isWhole = true;
        foreach (var holder in whole.All().Skip(1).Where(n => n.Type is UiaType.List or UiaType.Tree or UiaType.DataGrid && !n.Around().Any(ControlTree.IsEntryOfAList)).ToList())
        {
            if (Pattern<IUIAutomationItemContainerPattern>(holder, ItemContainerPattern) is not { } container) continue;
            var told = Told(container, holder, entries.ToDictionary(e => e.Key));
            if (told.Entries.Count > entries.Count) entries = told.Entries;
            isWhole &= told.IsWhole;
        }
        return (entries, isWhole);

        (List<ControlNode> Entries, bool IsWhole) Told(IUIAutomationItemContainerPattern container, ControlNode holder, Dictionary<string, ControlNode>? known)
        {
            var told = new List<ControlNode>();
            try
            {
                IUIAutomationElement? at = null;
                while (told.Count < atMost && Environment.TickCount64 < end)
                {
                    if ((at = container.FindItemByProperty(at, 0, null)) is null) return (told, true);
                    // One that is not made yet has little more than a name, and to ask for everything takes three times as long.
                    string key = at.GetCurrentPropertyValue(RuntimeId) is int[] { Length: > 0 } id ? string.Join('.', id) : $"{holder.Key}/{told.Count}";
                    if (known is null || !known.TryGetValue(key, out var item))
                        holder.Add(item = new ControlNode { Type = UiaType.ListItem, Name = at.GetCurrentPropertyValue(Name) as string ?? string.Empty, IsSelected = Selected(at), Key = key, IsOffscreen = true, Handle = at });
                    told.Add(item);
                }
            }
            catch (COMException) { }
            return (told, false);
        }

        static bool? Selected(IUIAutomationElement e)
        {
            try { return e.GetCurrentPropertyValue(IsSelected) as bool?; }
            catch (COMException) { return null; }
        }
    }

    /// <summary>The list that a control on a page has opened, wherever it is on the page. Null when it does not say.</summary>
    public static ControlNode? ListOpenedBy(ControlNode control) =>
        Element(control).GetCurrentPropertyValue(ControllerFor) is IUIAutomationElementArray opened
            ? List(opened).Select(e => Describe(e.BuildUpdatedCache(Open.Value.One))).FirstOrDefault(n => n.Type is UiaType.List or UiaType.Menu or UiaType.Tree) : null;

    public static ControlNode? Focused() => Open.Value.Client.GetFocusedElementBuildCache(Open.Value.One) is { } e ? Describe(e) : null;

    public static ControlNode? At(PointD at) =>
        Open.Value.Client.ElementFromPointBuildCache(new Win32.POINT((int)Math.Round(at.X), (int)Math.Round(at.Y)), Open.Value.One) is { } e ? Describe(e) : null;

    public static ControlNode? Window(IntPtr window) => Describe(Open.Value.Client.ElementFromHandle(window).BuildUpdatedCache(Open.Value.One));

    public static ControlNode? ParentOf(ControlNode n) => Open.Value.Walker.GetParentElementBuildCache(Element(n), Open.Value.One) is { } e ? Describe(e) : null;

    /// <summary>The control, what it is in, and so on up to the window.</summary>
    public static IEnumerable<ControlNode> Upwards(ControlNode from)
    {
        for (var n = from; n is not null; n = ParentOf(n)) yield return n;
    }

    public static List<ControlNode> ChildrenOf(ControlNode n) => [.. List(Element(n).FindAllBuildCache(OnlyChildren, Open.Value.Client.ControlViewCondition, Open.Value.One)).Select(e => Describe(e))];

    /// <summary>All controls of some types in another one.</summary>
    public static List<ControlNode> Find(ControlNode within, params ReadOnlySpan<int> types)
    {
        var client = Open.Value.Client;
        IUIAutomationCondition? any = null;
        foreach (int type in types)
        {
            var one = client.CreatePropertyCondition(ControlType, type);
            any = any is null ? one : client.CreateOrCondition(any, one);
        }
        return any is null ? [] : [.. List(Element(within).FindAllBuildCache(Inside, any, Open.Value.One)).Select(e => Describe(e))];
    }

    /// <summary>The first control that has one of these marks, for finding a known part of a window.</summary>
    public static ControlNode? FindFirst(ControlNode within, int type, string? className = null, params ReadOnlySpan<string> automationIds)
    {
        var client = Open.Value.Client;
        IUIAutomationCondition? marks = className is null ? null : client.CreatePropertyCondition(ClassName, className);
        foreach (string id in automationIds)
        {
            var one = client.CreatePropertyCondition(AutomationId, id);
            marks = marks is null ? one : client.CreateOrCondition(marks, one);
        }
        var wanted = client.CreatePropertyCondition(ControlType, type);
        return Element(within).FindFirstBuildCache(Inside, marks is null ? wanted : client.CreateAndCondition(wanted, marks), Open.Value.One) is { } e ? Describe(e) : null;
    }

    // ---------------- text ----------------

    /// <summary>The text of an editor or page, from its start. Null when it has none to give.</summary>
    public static string? TextOf(ControlNode n, int atMost) => Pattern<IUIAutomationTextPattern>(n, TextPattern)?.DocumentRange?.GetText(atMost);

    /// <summary>It has a value, and that is empty.</summary>
    public static bool IsEmptyField(ControlNode n) => Pattern<IUIAutomationValuePattern>(n, ValuePattern) is { } field && string.IsNullOrWhiteSpace(field.CurrentValue);

    /// <summary>Whether the text can only be read. Null when it does not say.</summary>
    public static bool? IsTextReadOnly(ControlNode n) => Pattern<IUIAutomationTextPattern>(n, TextPattern)?.DocumentRange?.GetAttributeValue(TextIsReadOnly) as bool?;

    public static string? SelectedText(ControlNode n, int atMost) => Selection(n)?.GetText(atMost);

    /// <summary>Where the cursor is, or the first line that is selected. Null when it does not say.</summary>
    public static RectD? CursorOf(ControlNode n) =>
        Selection(n)?.GetBoundingRectangles() is [var left, var top, var width, var height, ..] && width > 0 && height > 0 ? new RectD(left, top, width, height) : null;

    /// <summary>The text before the cursor. Null when text is selected, and when it does not say where its cursor is.</summary>
    public static string? TextBeforeCursor(ControlNode n, int atMost)
    {
        const int start = 0, end = 1, character = 0, all = -1;
        if (Selection(n) is not { } cursor || cursor.CompareEndpoints(start, cursor, end) != 0) return null;
        // Line breaks come on top of the characters that were counted, and the last ones matter most.
        return cursor.MoveEndpointByUnit(start, character, -atMost) < 0 ? cursor.GetText(all) : null;
    }

    private static IUIAutomationTextRange? Selection(ControlNode n) =>
        Pattern<IUIAutomationTextPattern>(n, TextPattern)?.GetSelection() is { Length: > 0 } ranges ? ranges.GetElement(0) : null;

    // ---------------- acting ----------------

    private static T? Pattern<T>(ControlNode n, int pattern) where T : class => Element(n).GetCurrentPattern(pattern) as T;

    public static void SetFocus(ControlNode n) => Element(n).SetFocus();

    public static bool ScrollIntoView(ControlNode n) => Do(Pattern<IUIAutomationScrollItemPattern>(n, ScrollItemPattern), p => p.ScrollIntoView());

    private const int ScrolledMs = 300;

    /// <summary>
    /// Has an entry made that is not in view, and scrolls to it when its list is open. Some lists scroll a moment later, and
    /// until then it is gone again each time.
    /// </summary>
    public static bool BringIntoView(ControlNode entry)
    {
        var dropDown = entry.Around().FirstOrDefault(a => a.Type == UiaType.ComboBox);
        for (long end = Environment.TickCount64 + ScrolledMs; ; Thread.Sleep(15))
        {
            Do(Pattern<IUIAutomationVirtualizedItemPattern>(entry, VirtualizedItemPattern), p => p.Realize());
            bool scrolled = ScrollIntoView(entry);
            if (IsThere(entry) || Environment.TickCount64 >= end || (dropDown is not null && ReadAgain(dropDown)?.IsExpanded == false)) return scrolled;
        }
    }

    private static bool IsThere(ControlNode n)
    {
        try { return ReadAgain(n) is not null; }
        catch (COMException) { return false; }
    }

    public static string? ToolkitOf(ControlNode n) => Element(n).GetCurrentPropertyValue(FrameworkId) as string;

    public static bool IsGecko(ControlNode n) => Element(n).GetCurrentPropertyValue(FrameworkId) is "Gecko";

    public static bool SetText(ControlNode n, string text) => Do(Pattern<IUIAutomationValuePattern>(n, ValuePattern), p => p.SetValue(text));

    public static bool SetNumber(ControlNode n, double number) => Do(Pattern<IUIAutomationRangeValuePattern>(n, RangeValuePattern), p => p.SetValue(number));

    public static ControlNode? Cell(ControlNode sheet, int row, int column) =>
        Pattern<IUIAutomationGridPattern>(sheet, GridPattern)?.GetItem(row, column)?.BuildUpdatedCache(Open.Value.One) is { } e ? Describe(e) : null;

    /// <summary>The control in the older way of describing it.</summary>
    public static IAccessible? Older(ControlNode n) => Pattern<IUIAutomationLegacyIAccessiblePattern>(n, LegacyPattern)?.GetIAccessible();

    private static bool Do<T>(T? pattern, Action<T> act) where T : class
    {
        if (pattern is null) return false;
        act(pattern);
        return true;
    }

    /// <summary>
    /// Asks a control to do what a click on it does. <see cref="PressOutcome.NotPressed"/> only when it is certain that
    /// nothing happened.
    /// </summary>
    public static PressOutcome Press(ControlNode n)
    {
        // Set just before the control is asked to act; an error before that proves that nothing happened.
        bool asked = false;
        try
        {
            // Some apps, WinForms above all, do everything that a press leads to before they answer. When that is a question to
            // the user, UI Automation gets nothing out of the app until it is closed: it can neither be read nor answered. A
            // button that is a window can be sent a click, which does not wait. For the rest there is the way of older apps,
            // see WaysToPress, or the mouse.
            if (n.Window != 0 && Win32.IsButton(n.Window))
                return Win32.IsWindowEnabled(n.Window) && Win32.PostMessageW(n.Window, Win32.BM_CLICK, UIntPtr.Zero, IntPtr.Zero) ? PressOutcome.Pressed : PressOutcome.NotPressed;
            if (Element(n).GetCurrentPropertyValue(FrameworkId) is "WinForm" && n is { IsEntry: false, Type: not (UiaType.ComboBox or UiaType.TabItem) }) return PressOutcome.NotPressed;
            // Where Windows speaks for the app, an entry that is selected looks selected, and often the app does not notice:
            // LibreOffice sorted by the old column, and a save dialog stayed in the old folder. It hears of a click.
            if (n.IsEntry && IsSpokenFor(n) && !IsGecko(n)) return PressOutcome.NotPressed;
            foreach (var way in WaysToPress(n))
            {
                if (way() is not { } act) continue;
                asked = true;
                act();
                return PressOutcome.Pressed;
            }
            return PressOutcome.NotPressed;
        }
        catch (Exception ex)
        {
            // Documented answers of a control that cannot do it: disabled, or no such action in its present state.
            bool refused = ex is InvalidOperationException or NotSupportedException or NotImplementedException || ex.HResult == NotEnabled;
            // A drop-down that is closed makes only the entries next to the one it is set to. Any other is gone before it can be chosen.
            refused |= ex.HResult == Gone && n is { IsEntry: true, IsOffscreen: true } && n.Around().Any(a => a.Type == UiaType.ComboBox);
            // A timeout, a lost connection, or the control going away while it was pressed: it may have acted.
            return asked && !refused ? PressOutcome.Uncertain : PressOutcome.NotPressed;
        }
    }

    /// <summary>An older app, for which UI Automation translates. Asked through it, the app is deaf while it is busy with the press; asked directly it is not.</summary>
    private static bool IsBridged(ControlNode n) => Element(n).GetCurrentPropertyValue(ProviderDescription) is string who && who.Contains("MSAA Proxy", StringComparison.Ordinal);

    /// <summary>An older app or an old control, which does not speak for itself: Windows has a stand-in for each kind.</summary>
    private static bool IsSpokenFor(ControlNode n) => Element(n).GetCurrentPropertyValue(ProviderDescription) is string who && StandIn().IsMatch(who);

    [GeneratedRegex(@"\bMain\b[^:]*:\s*Microsoft: [^;\]]*\bProxy\b")]
    private static partial Regex StandIn();

    private static Action? OlderPress(ControlNode n)
    {
        if (Pattern<IUIAutomationInvokePattern>(n, InvokePattern) is null || Pattern<IUIAutomationLegacyIAccessiblePattern>(n, LegacyPattern) is not { } pattern || pattern.GetIAccessible() is not { } older) return null;
        int self = pattern.CurrentChildId;
        return () => older.accDoDefaultAction(self);
    }

    /// <summary>The combo box that comes with Windows, also under the name that WinForms gives it.</summary>
    private static bool IsOldDropDown(string className) => className.Contains("COMBOBOX", StringComparison.OrdinalIgnoreCase);

    /// <summary>Closes the list of a drop-down without choosing from it.</summary>
    public static void CloseList(ControlNode dropDown)
    {
        if (dropDown.Window != 0 && IsOldDropDown(dropDown.ClassName) && Pattern<IUIAutomationExpandCollapsePattern>(dropDown, ExpandCollapsePattern) is null)
            Win32.SendMessageTimeoutW(dropDown.Window, Win32.CB_SHOWDROPDOWN, UIntPtr.Zero, IntPtr.Zero, Win32.SMTO_ABORTIFHUNG, 200, out _);
        else Close(dropDown, looks: 1);
    }

    /// <summary>Closes a list in which the choice is made, when it does not close by itself: those of web pages stay.</summary>
    public static void Close(ControlNode dropDown, int looks = 4)
    {
        try
        {
            for (int i = 0; i < looks; i++)
            {
                if (ReadAgain(dropDown)?.IsExpanded != true) return;
                Thread.Sleep(15);
            }
            Pattern<IUIAutomationExpandCollapsePattern>(dropDown, ExpandCollapsePattern)?.Collapse();
        }
        catch
        {
        }
    }

    private static IEnumerable<Func<Action?>> WaysToPress(ControlNode n)
    {
        Func<Action?> invoke = () => IsBridged(n) ? OlderPress(n) : Pattern<IUIAutomationInvokePattern>(n, InvokePattern) is { } p ? p.Invoke : null;
        Func<Action?> toggle = () => Pattern<IUIAutomationTogglePattern>(n, TogglePattern) is { } p ? p.Toggle : null;
        Func<Action?> select = () => Pattern<IUIAutomationSelectionItemPattern>(n, SelectionItemPattern) is { } p ? p.Select : null;
        Func<Action?> open = () => n.IsExpanded is not null && Pattern<IUIAutomationExpandCollapsePattern>(n, ExpandCollapsePattern) is { } p ? n.IsExpanded == true ? p.Collapse : p.Expand : null;
        // An option of an open drop-down: with a click it is chosen, and the list closes.
        if (n.IsEntry && n.Around().FirstOrDefault(a => a.Type == UiaType.ComboBox) is { } dropDown)
            return [() => (n.CanInvoke ? invoke() : select() ?? invoke()) is { } choose ? () => { choose(); Close(dropDown); } : null];
        return n.Type switch
        {
            // To press an entry of a list is to choose it, as with one click. Its "invoke" is the double click that opens it.
            UiaType.ListItem or UiaType.TreeItem or UiaType.DataItem => n.IsSelected is not null ? [select] : n.CanInvoke ? [invoke] : [toggle, open],
            UiaType.TabItem or UiaType.RadioButton => [select, invoke, toggle],
            UiaType.CheckBox => [toggle, invoke],
            UiaType.ComboBox => [open, invoke],
            _ => [invoke, toggle, select, open]
        };
    }
}
