using System.Runtime.InteropServices;

namespace Benson.Windows.Native;

// UI Automation as Windows itself offers it. The .NET library for it (System.Windows.Automation) must not be used anywhere
// in Benson: as soon as it is loaded it puts its own translators for older apps in front of those of Windows, for the
// whole process, and then a window of LibreOffice takes 3.3 s to read instead of 40 ms.
// Only what Benson calls is declared. `_VtblGapN_M` stands for M methods in between.

[ComImport, Guid("e22ad333-b25f-460c-83d0-0581107395c9")]
internal class CUIAutomation8;

[ComImport, Guid("34723aff-0c9d-49d0-9896-7ab52df8cd8a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomation2
{
    void _VtblGap0_3();
    IUIAutomationElement ElementFromHandle(IntPtr window);
    void _VtblGap1_3();
    IUIAutomationElement ElementFromHandleBuildCache(IntPtr window, IUIAutomationCacheRequest request);
    IUIAutomationElement? ElementFromPointBuildCache(Win32.POINT at, IUIAutomationCacheRequest request);
    IUIAutomationElement? GetFocusedElementBuildCache(IUIAutomationCacheRequest request);
    void _VtblGap2_1();
    IUIAutomationTreeWalker ControlViewWalker { get; }
    void _VtblGap3_2();
    IUIAutomationCondition RawViewCondition { get; }
    IUIAutomationCondition ControlViewCondition { get; }
    void _VtblGap4_1();
    IUIAutomationCacheRequest CreateCacheRequest();
    void _VtblGap5_2();
    IUIAutomationCondition CreatePropertyCondition(int property, object value);
    void _VtblGap6_1();
    IUIAutomationCondition CreateAndCondition(IUIAutomationCondition one, IUIAutomationCondition other);
    void _VtblGap7_2();
    IUIAutomationCondition CreateOrCondition(IUIAutomationCondition one, IUIAutomationCondition other);
    void _VtblGap8_29();
    int AutoSetFocus { get; set; }
    uint ConnectionTimeout { get; set; }
    uint TransactionTimeout { get; set; }
}

[ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationCondition;

[ComImport, Guid("b32a92b5-bc25-4078-9c08-d7ee95c48e03"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationCacheRequest
{
    void AddProperty(int property);
    void AddPattern(int pattern);
    void _VtblGap0_1();
    int TreeScope { get; set; }
    IUIAutomationCondition TreeFilter { get; set; }
}

[ComImport, Guid("4042c624-389c-4afc-a630-9df854a541fc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTreeWalker
{
    void _VtblGap0_6();
    IUIAutomationElement? GetParentElementBuildCache(IUIAutomationElement element, IUIAutomationCacheRequest request);
}

[ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElementArray
{
    int Length { get; }
    IUIAutomationElement GetElement(int index);
}

[ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElement
{
    void SetFocus();
    void _VtblGap0_3();
    IUIAutomationElement? FindFirstBuildCache(int scope, IUIAutomationCondition condition, IUIAutomationCacheRequest request);
    IUIAutomationElementArray? FindAllBuildCache(int scope, IUIAutomationCondition condition, IUIAutomationCacheRequest request);
    IUIAutomationElement BuildUpdatedCache(IUIAutomationCacheRequest request);
    [return: MarshalAs(UnmanagedType.Struct)]
    object? GetCurrentPropertyValue(int property);
    void _VtblGap1_2();
    [return: MarshalAs(UnmanagedType.Struct)]
    object? GetCachedPropertyValueEx(int property, int ignoreDefault);
    void _VtblGap2_2();
    [return: MarshalAs(UnmanagedType.IUnknown)]
    object? GetCurrentPattern(int pattern);
    void _VtblGap3_2();
    IUIAutomationElementArray? GetCachedChildren();
    void _VtblGap4_32();
    int CachedProcessId { get; }
    int CachedControlType { get; }
    string? CachedLocalizedControlType { get; }
    string? CachedName { get; }
    void _VtblGap5_2();
    int CachedHasKeyboardFocus { get; }
    int CachedIsKeyboardFocusable { get; }
    int CachedIsEnabled { get; }
    string? CachedAutomationId { get; }
    string? CachedClassName { get; }
    string? CachedHelpText { get; }
    void _VtblGap6_3();
    int CachedIsPassword { get; }
    IntPtr CachedNativeWindowHandle { get; }
    void _VtblGap7_1();
    int CachedIsOffscreen { get; }
    void _VtblGap8_1();
    string? CachedFrameworkId { get; }
    void _VtblGap9_2();
    Win32.RECT CachedBoundingRectangle { get; }
}

[ComImport, Guid("fb377fbe-8ea6-46d5-9c73-6499642d3059"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationInvokePattern
{
    void Invoke();
}

[ComImport, Guid("94cf8058-9b8d-4ab9-8bfd-4cd0a33c8c70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTogglePattern
{
    void Toggle();
}

[ComImport, Guid("a8efa66a-0fda-421a-9194-38021f3578ea"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationSelectionItemPattern
{
    void Select();
}

[ComImport, Guid("619be086-1f4e-4ee4-bafa-210128738730"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationExpandCollapsePattern
{
    void Expand();
    void Collapse();
}

[ComImport, Guid("a94cd8b1-0844-4cd6-9d2d-640537ab39e9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationValuePattern
{
    void SetValue([MarshalAs(UnmanagedType.BStr)] string value);
    string? CurrentValue { [return: MarshalAs(UnmanagedType.BStr)] get; }
}

[ComImport, Guid("59213f4f-7346-49e5-b120-80555987a148"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationRangeValuePattern
{
    void SetValue(double value);
}

[ComImport, Guid("b488300f-d015-4f19-9c29-bb595e3645ef"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationScrollItemPattern
{
    void ScrollIntoView();
}

[ComImport, Guid("c690fdb2-27a8-423c-812d-429773c9084e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationItemContainerPattern
{
    /// <summary>With property 0 every item will do, so that this goes from one to the next.</summary>
    IUIAutomationElement? FindItemByProperty(IUIAutomationElement? after, int property, [MarshalAs(UnmanagedType.Struct)] object? value);
}

[ComImport, Guid("6ba3d7a6-04cf-4f11-8793-a8d1cde9969f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationVirtualizedItemPattern
{
    void Realize();
}

[ComImport, Guid("414c3cdc-856b-4f5b-8538-3131c6302550"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationGridPattern
{
    IUIAutomationElement? GetItem(int row, int column);
}

[ComImport, Guid("32eba289-3583-42c9-9c59-3b6d9a1e9b6a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTextPattern
{
    void _VtblGap0_2();
    IUIAutomationTextRangeArray? GetSelection();
    void _VtblGap1_1();
    IUIAutomationTextRange? DocumentRange { get; }
}

[ComImport, Guid("ce4ae76a-e717-4c98-81ea-47371d028eb6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTextRangeArray
{
    int Length { get; }
    IUIAutomationTextRange GetElement(int index);
}

[ComImport, Guid("a543cc6a-f4ae-494b-8239-c814481187a8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTextRange
{
    void _VtblGap0_2();
    /// <summary>0 when one end of it is at the same place as one end of the other. An end is 0 for the start and 1 for the end.</summary>
    int CompareEndpoints(int end, IUIAutomationTextRange other, int otherEnd);
    void _VtblGap1_3();
    [return: MarshalAs(UnmanagedType.Struct)]
    object? GetAttributeValue(int attribute);
    /// <summary>Left, top, width and height of each line of it that can be seen.</summary>
    [return: MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_R8)]
    double[]? GetBoundingRectangles();
    void _VtblGap2_1();
    [return: MarshalAs(UnmanagedType.BStr)]
    string? GetText(int maxLength);
    void _VtblGap3_1();
    /// <summary>Moves one end of it and nothing on screen. By how many units it went, which is negative towards the start.</summary>
    int MoveEndpointByUnit(int end, int unit, int count);
}

[ComImport, Guid("828055ad-355b-4435-86d5-3b51c14a9b1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationLegacyIAccessiblePattern
{
    void Select(int flags);
    void DoDefaultAction();
    void SetValue([MarshalAs(UnmanagedType.LPWStr)] string value);
    int CurrentChildId { get; }
    void _VtblGap0_19();
    IAccessible? GetIAccessible();
}

/// <summary>The older way in which apps describe themselves. LibreOffice tells the cells of a sheet and its closed menus only like this.</summary>
[ComImport, Guid("618736e0-3c3d-11cf-810c-00aa00389b71"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IAccessible
{
    [return: MarshalAs(UnmanagedType.IDispatch)] object? get_accParent();
    int get_accChildCount();
    [return: MarshalAs(UnmanagedType.IDispatch)] object? get_accChild(object child);
    [return: MarshalAs(UnmanagedType.BStr)] string? get_accName(object child);
    [return: MarshalAs(UnmanagedType.BStr)] string? get_accValue(object child);
    [return: MarshalAs(UnmanagedType.BStr)] string? get_accDescription(object child);
    object? get_accRole(object child);
    object? get_accState(object child);
    [return: MarshalAs(UnmanagedType.BStr)] string? get_accHelp(object child);
    int get_accHelpTopic([MarshalAs(UnmanagedType.BStr)] out string? file, object child);
    [return: MarshalAs(UnmanagedType.BStr)] string? get_accKeyboardShortcut(object child);
    object? get_accFocus();
    object? get_accSelection();
    [return: MarshalAs(UnmanagedType.BStr)] string? get_accDefaultAction(object child);
    void accSelect(int flags, object child);
    void accLocation(out int left, out int top, out int width, out int height, object child);
    object? accNavigate(int direction, object from);
    object? accHitTest(int left, int top);
    void accDoDefaultAction(object child);
}
