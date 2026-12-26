using System.Diagnostics;
using System.Runtime.InteropServices;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Browser;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Windows.Native;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Benson.Windows.Hands;

/// <summary>
/// The controls of Windows apps through UI Automation (<see cref="Uia"/>): what is in the front window, what is at a
/// point, what has the keyboard, and pressing without the mouse. Reading a window is in the part called Reading, menus
/// and sheets have parts of their own. Also arranges windows.
/// </summary>
public sealed partial class WindowsAccessibilityEngine : IAccessibilityEngine
{
    private const int MaxSelectedTextChars = 2500;
    private const int MaxFieldChars = 20_000;
    private const long ProcessCacheTtlMs = 5_000;

    private static readonly object ProcessCacheLock = new();
    private static readonly Dictionary<int, (string ProcessName, string AppName, long ExpiresAt)> ProcessCache = [];

    private readonly PopoverMetricsState _metrics;
    private readonly object _lock = new();
    private IReadOnlySet<string> _liveExcludedApps = PrivacyAppPolicy.ParseExcludedAppNames(AppSettings.DefaultExcludedApps);

    public WindowsAccessibilityEngine(PopoverMetricsState metrics)
    {
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
    }

    public bool HasPermission => true;

    public void UpdateExcludedApps(IReadOnlySet<string> excluded)
    {
        var copy = excluded is null
            ? PrivacyAppPolicy.ParseExcludedAppNames(AppSettings.DefaultExcludedApps)
            : new HashSet<string>(excluded, StringComparer.OrdinalIgnoreCase);

        lock (_lock)
        {
            _liveExcludedApps = copy;
            _menus = null;
            _sheet = null;
            _listed.Clear();
            _known.Clear();
        }
    }

    private IReadOnlySet<string> GetLiveExcludedApps()
    {
        lock (_lock) return _liveExcludedApps;
    }

    // ---------------- the app in front ----------------

    /// <summary>
    /// The window that the user works in. A menu or list can be the front window by itself, as in Paint; then it is the
    /// window that it belongs to, and the menu is read as a part of that.
    /// </summary>
    private static IntPtr FrontWindow()
    {
        IntPtr window = Win32.GetForegroundWindow();
        for (int i = 0; i < 6 && window != IntPtr.Zero && !HasCaption(window); i++)
        {
            IntPtr owner = Win32.GetWindow(window, Win32.GW_OWNER);
            if (owner == IntPtr.Zero || !Win32.IsWindowVisible(owner)) break;
            window = owner;
        }
        return window;
    }

    private static bool HasCaption(IntPtr window) => (unchecked((uint)Win32.GetWindowLongW(window, Win32.GWL_STYLE)) & Win32.WS_CAPTION) == Win32.WS_CAPTION;

    public RunningAppInfo GetFrontmostApp()
    {
        IntPtr hwnd = FrontWindow();
        if (hwnd == IntPtr.Zero)
        {
            return new RunningAppInfo(0, string.Empty, string.Empty, IntPtr.Zero);
        }

        var (pid, procName, appName) = ResolveEffectiveWindowProcess(hwnd);
        if (pid <= 0)
        {
            return new RunningAppInfo(0, string.Empty, string.Empty, hwnd);
        }

        return new RunningAppInfo(pid, appName, procName, hwnd);
    }

    public string FocusedWindowHint(int pid)
    {
        IntPtr fg = FrontWindow();
        if (fg != IntPtr.Zero)
        {
            var (fgPid, _, _) = ResolveEffectiveWindowProcess(fg);
            _ = Win32.GetWindowThreadProcessId(fg, out uint rawFgPid);
            if (pid <= 0 || fgPid == pid || (int)rawFgPid == pid)
            {
                string title = Win32.ReadWindowText(fg);
                if (!string.IsNullOrEmpty(title)) return title;
            }
        }

        if (pid <= 0) return string.Empty;
        IntPtr hwnd = FindPrimaryWindowForPid(pid);
        return hwnd != IntPtr.Zero ? Win32.ReadWindowText(hwnd) : string.Empty;
    }

    private static bool IsBlocked(string appName, string processName, int pid, string title, IReadOnlySet<string> excluded) =>
        PrivacyAppPolicy.IsSystemSecurityOrSelf(processName, pid) ||
        PrivacyAppPolicy.IsPrivacyBlocked(appName, processName, excluded) ||
        (title.Length > 0 && PrivacyAppPolicy.IsPrivacyBlocked(title, processName, excluded));

    // ---------------- what has the keyboard ----------------

    public RectD? GetFocusedElementBounds(IReadOnlySet<string>? excludedAppNames = null, bool privacyShieldEnabled = true)
    {
        try
        {
            var front = GetFrontmostApp();
            if (front.Pid <= 0 || front.MainWindowHandle == IntPtr.Zero) return null;
            if (PrivacyAppPolicy.IsSystemSecurityOrSelf(front.ProcessName, front.Pid)) return null;
            var excluded = excludedAppNames ?? GetLiveExcludedApps();
            if (privacyShieldEnabled && PrivacyAppPolicy.IsPrivacyBlocked(front.AppName, front.ProcessName, excluded))
                return null;

            var sw = Stopwatch.StartNew();
            if (Uia.Focused() is not { } focused) return null;
            // In a dialog the whole dialog counts.
            var current = focused;
            for (int i = 0; i < 5 && sw.ElapsedMilliseconds < 60; i++)
            {
                if (Uia.ParentOf(current) is not { } parent || parent.Window == front.MainWindowHandle) break;
                if ((parent.Type == UiaType.Window || parent.SaysDialog) && parent.Box is { Width: >= 120 and <= 1400, Height: >= 80 and <= 1200 } dialog) return dialog;
                current = parent;
            }
            // An editor that draws its own text has the keyboard in a box of one pixel at the cursor, or in one without any
            // size, as VS Code does. The boxes around that one are of no use: they reach under whatever lies over the editor.
            return focused.Box is { IsEmpty: false } box ? box : Uia.CursorOf(focused);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSecret(ControlNode n) => ControlTree.IsSecret(n);

    private static bool IsSecretField(ControlNode n) =>
        n.IsPassword || (n.Type is UiaType.Edit or UiaType.Document or UiaType.ComboBox or UiaType.Custom && IsSecret(n));

    public bool IsSecureInputEnabled()
    {
        try
        {
            return Uia.Focused() is { } focused && IsSecretField(focused);
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>What has the keyboard, unless it is a password field or in a protected or hidden app.</summary>
    private ControlNode? FocusedElementIfReadable() =>
        Uia.Focused() is { } focused && !IsSecret(focused) && IsElementAllowed(focused, out _) ? focused : null;

    public FocusedField? ReadFocusedField()
    {
        try
        {
            if (FocusedElementIfReadable() is not { } focused || focused.IsReadOnly == true) return null;
            string? value = focused.Value;
            // A rich text field may keep its text only here. Without a value the text itself says whether it can be
            // changed: a web page cannot.
            if (string.IsNullOrEmpty(value) && (value is not null || Uia.IsTextReadOnly(focused) == false)) value = Uia.TextOf(focused, MaxFieldChars) ?? value;
            if (value is null) return null;
            string label = new[] { focused.Name, focused.HelpText }.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? string.Empty;
            bool isSearch = OutboundSendPolicy.Field(focused.TypeWord, isSearchField: false) == MessageField.Search;
            return new FocusedField(value.Length <= MaxFieldChars ? value : value[^MaxFieldChars..], label, isSearch);
        }
        catch
        {
            return null;
        }
    }

    public string? ReadSelectedTextIfSafe()
    {
        try
        {
            if (FocusedElementIfReadable() is not { } focused || Uia.SelectedText(focused, MaxSelectedTextChars + 256) is not { Length: > 0 } raw) return null;
            string redacted = PrivacyRedactor.RedactText(raw).Trim();
            if (redacted.Length == 0) return null;
            return redacted.Length <= MaxSelectedTextChars ? redacted : redacted[..MaxSelectedTextChars];
        }
        catch
        {
            return null;
        }
    }

    public bool IsFocusedElementTextInput()
    {
        try
        {
            return Uia.Focused() is { } focused &&
                (focused.IsPassword || focused.Type is UiaType.Edit or UiaType.Document or UiaType.ComboBox || focused.IsReadOnly == false);
        }
        catch
        {
            return false;
        }
    }

    public bool? KeyboardTakesText()
    {
        try
        {
            if (Uia.Focused() is not { } focused) return null;
            if (focused.IsPassword) return true;
            // A page that has the keyboard itself, and not a field in it, does nothing with typed text.
            if (focused.IsPage) return false;
            return ControlTree.RoleOf(focused) switch
            {
                "Edit" or "Spinner" or "ComboBox" => true,
                "Document" => Uia.IsTextReadOnly(focused) is { } fixedText ? !fixedText : null,
                "Button" or "SplitButton" or "CheckBox" or "RadioButton" or "Hyperlink" or "MenuItem" or "TabItem" or "Slider" or "Image" => false,
                _ => null
            };
        }
        catch
        {
            return null;
        }
    }

    // ---------------- what is at a point ----------------

    /// <summary>The control at a point, looking through Benson's own overlays.</summary>
    private (ControlNode Element, int Pid)? ElementAt(PointD globalPoint)
    {
        if (Uia.At(globalPoint) is not { } el) return null;
        int pid = Uia.PidOf(el);
        if (InHangingMenu(globalPoint) is { } command && Uia.PidOf(command) == pid) return (command, pid);
        if (pid == Environment.ProcessId && ShouldPierceSelfWindow(el, globalPoint))
        {
            // Pierce click-through transparent HUD overlays only; never pierce interactive self windows.
            var front = GetFrontmostApp();
            if (front.Pid > 0 && front.Pid != Environment.ProcessId && front.MainWindowHandle != IntPtr.Zero &&
                FindDeepestElementAtPoint(front.MainWindowHandle, globalPoint) is { } under)
            {
                return (under, front.Pid);
            }
        }
        return (el, pid);
    }

    private ControlNode? InHangingMenu(PointD at)
    {
        ControlNode? listed;
        lock (_lock) listed = _listed.OrderBy(l => l.Key).Select(l => l.Value.Node).LastOrDefault(n => n.IsInHangingMenu && n.Box?.Contains(at) == true);
        return listed is not null && Quietly(() => Uia.ReadAgain(listed)) is { } now && now.Box?.Contains(at) == true ? now : null;
    }

    private static ControlNode? FindDeepestElementAtPoint(IntPtr rootHwnd, PointD globalPoint)
    {
        try
        {
            var best = Uia.Read(rootHwnd);
            if (best.Box?.Contains(globalPoint) != true) return null;
            while (best.Children.Find(c => c.Box?.Contains(globalPoint) == true) is { } next) best = next;
            return best;
        }
        catch
        {
            return null;
        }
    }

    private bool ShouldPierceSelfWindow(ControlNode el, PointD globalPoint)
    {
        if (_metrics.IsPointInsideOpenSettingsPopover(globalPoint))
        {
            return false;
        }

        // Fail closed: never pierce our own window unless we can confirm it is click-through.
        IntPtr root = WindowAround(el);
        if (root == IntPtr.Zero) return false;
        _ = Win32.GetWindowThreadProcessId(root, out uint ownerPid);
        return (int)ownerPid == Environment.ProcessId && IsClickThrough(root);
    }

    private static bool IsClickThrough(IntPtr window) => (unchecked((uint)Win32.GetWindowLongW(window, Win32.GWL_EXSTYLE)) & Win32.WS_EX_TRANSPARENT) != 0;

    /// <summary>The top-level window that a control is in, or zero.</summary>
    private static IntPtr WindowAround(ControlNode el)
    {
        try
        {
            ControlNode? cur = el;
            for (int hop = 0; hop < 16 && cur is not null; hop++)
            {
                if (cur.Window != IntPtr.Zero)
                {
                    IntPtr root = Win32.GetAncestor(cur.Window, Win32.GA_ROOT);
                    return root != IntPtr.Zero ? root : cur.Window;
                }
                cur = Uia.ParentOf(cur);
            }
        }
        catch
        {
        }
        return IntPtr.Zero;
    }

    /// <summary>The app that a control belongs to. Apps from the store live in a window of another process.</summary>
    private static (int Pid, string ProcessName, string AppName) AppOf(ControlNode el)
    {
        int pid = Uia.PidOf(el);
        var (procName, appName) = ResolveProcessInfo(pid);
        if (PrivacyAppPolicy.NormalizeProcessName(procName).Equals("applicationframehost", StringComparison.Ordinal) && WindowAround(el) is var root && root != IntPtr.Zero)
            return ResolveEffectiveWindowProcess(root);
        return (pid, procName, appName);
    }

    private bool IsElementAllowed(ControlNode el, out string blockReason)
    {
        try
        {
            var (pid, procName, appName) = AppOf(el);
            blockReason = PrivacyAppPolicy.IsSystemSecurityOrSelf(procName, pid) ? "Blocked: protected system or Benson UI element"
                : PrivacyAppPolicy.IsPrivacyBlocked(appName, procName, GetLiveExcludedApps()) ? "Blocked by Privacy Shield"
                : string.Empty;
            return blockReason.Length == 0;
        }
        catch
        {
            blockReason = "UI element is no longer available";
            return false;
        }
    }

    public HitTestResult? HitTestElement(PointD globalPoint)
    {
        try
        {
            if (ElementAt(globalPoint) is not { } found) return null;
            var el = found.Element;
            var (pid, procName, appName) = Uia.PidOf(el) == found.Pid ? AppOf(el) : (found.Pid, ResolveProcessInfo(found.Pid).ProcessName, ResolveProcessInfo(found.Pid).AppName);
            bool isSecret = IsSecret(el);
            var shown = el;
            // An icon or a word inside a button stands for the button.
            var up = el;
            for (int hop = 0; hop < 2 && !el.IsPassword && !ControlTree.IsControl(shown); hop++)
            {
                if (Uia.ParentOf(up) is not { } parent || parent.Type == UiaType.Window || Uia.PidOf(parent) != Uia.PidOf(el)) break;
                isSecret = IsSecret(parent) || (isSecret && !ControlTree.TellsTheWords(parent, el));
                if (ControlTree.IsControl(parent) && (parent.Name.Trim().Length > 0 || el.Name.Trim().Length == 0)) shown = parent;
                up = parent;
            }

            string name = new[] { shown.Name, el.Name, shown.HelpText, shown.AutomationId }.Select(n => ControlTree.Clean(n)).FirstOrDefault(n => n.Length > 0) ?? string.Empty;
            string title = isSecret ? SensitiveFields.Title : PrivacyRedactor.RedactText(name);
            if (title.Length > 120) title = title[..120];
            return new HitTestResult(pid, appName, procName, ControlTree.RoleOf(shown), title, shown.Box, isSecret) 
            {
                IsContainer = !isSecret && ControlTree.IsContainer(shown),
                Behind = BlockerAt(globalPoint, el)
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>The dialog that keeps the window at this point from taking a click. Its controls do not say that they are disabled.</summary>
    private static string? BlockerAt(PointD at, ControlNode el)
    {
        // The way up from a control to its window takes a while, and mostly no window there is blocked.
        if (!TopWindows().Exists(w => !Win32.IsWindowEnabled(w.Handle) && Win32.TryGetVisibleWindowBounds(w.Handle, out var r) && new RectD(r.Left, r.Top, r.Width, r.Height).Contains(at))) return null;
        IntPtr window = WindowAround(el);
        if (window == IntPtr.Zero || Win32.IsWindowEnabled(window)) return null;
        IntPtr open = Win32.GetLastActivePopup(window);
        return open == window ? string.Empty : PrivacyRedactor.RedactText(Win32.ReadWindowText(open).Trim());
    }

    // ---------------- dialogs ----------------

    public DialogFacts? DialogAt(PointD globalPoint)
    {
        try
        {
            if (ElementAt(globalPoint) is not { } found || !IsElementAllowed(found.Element, out _)) return null;
            var reader = LiveDialogReader();
            return reader.DialogAround(found.Element) is { } dialog ? reader.Read(dialog) : null;
        }
        catch
        {
            return null;
        }
    }

    public DialogFacts? DialogWithKeyboard(bool bySpace = false)
    {
        try
        {
            return Uia.Focused() is { } focused && IsElementAllowed(focused, out _) ? LiveDialogReader().ReadFocused(focused, bySpace) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Reads live dialogs. A slow app gets 350 ms in all.</summary>
    private static DialogReader<ControlNode> LiveDialogReader()
    {
        var clock = Stopwatch.StartNew();
        return new DialogReader<ControlNode>(
            el => (ControlTree.DialogPartOf(el), el.IsPassword ? string.Empty : el.Name),
            el => Quietly(() => Uia.ParentOf(el)),
            el => Quietly(() => Uia.ChildrenOf(el).Take(80).ToList()) ?? [],
            dialog => Quietly(() => Win32.DefaultDialogButton(dialog.Window) is var button && button != IntPtr.Zero ? Uia.Window(button) : null),
            () => clock.ElapsedMilliseconds > 350);
    }

    private static T? Quietly<T>(Func<T?> ask) where T : class
    {
        try { return ask(); }
        catch { return null; }
    }

    // ---------------- pressing ----------------

    /// <summary>How long an app may take to say that it was pressed. After that nobody knows.</summary>
    private const int PressMs = 3000;

    /// <summary>Presses once. When the app does not confirm it, looks for a sign that it worked.</summary>
    private static PressOutcome PressOnce(ControlNode el)
    {
        int pid = 0;
        try { pid = Uia.PidOf(el); } catch { }
        return PressCheck.Attempt(() => InTime(() => Uia.Press(el), PressMs, PressOutcome.Uncertain), () => PressFacts(el, pid));
    }

    /// <summary>Does something that an app may never answer. Then <paramref name="late"/> counts, and nobody waits any longer.</summary>
    private static T InTime<T>(Func<T> work, int atMostMs, T late)
    {
        var working = Task.Run(work);
        return Task.WaitAny([working], atMostMs) == 0 ? working.GetAwaiter().GetResult() : late;
    }

    /// <summary>What shows that a press did something: the control, the focus and the app's windows. For comparison only.</summary>
    private static Dictionary<string, string> PressFacts(ControlNode el, int pid)
    {
        // Read first: this works while the app is busy, and the rest asks the app.
        var facts = WindowFacts(pid);
        try
        {
            var now = Uia.ReadAgain(el);
            facts["control"] = now is null ? "gone" : $"{now.Name}|{now.IsEnabled}|{now.IsOn}|{now.IsSelected}|{now.IsExpanded}";
        }
        catch
        {
        }
        try
        {
            // The focus of this app only: the user may be moving about in another one.
            if (Uia.Focused() is { } focused && Uia.PidOf(focused) == pid) facts["focus"] = $"{focused.Key}|{focused.Type}|{focused.Name}";
        }
        catch
        {
        }
        return facts;
    }

    /// <summary>The app's windows as Windows lists them.</summary>
    private static Dictionary<string, string> WindowFacts(int pid)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (pid <= 0) return facts;
        var open = new List<string>();
        Win32.EnumWindows((hwnd, _) =>
        {
            Win32.GetWindowThreadProcessId(hwnd, out uint owner);
            if (owner == (uint)pid && Win32.IsWindowVisible(hwnd)) open.Add(hwnd.ToString());
            return true;
        }, IntPtr.Zero);
        open.Sort(StringComparer.Ordinal);
        facts["windows"] = string.Join(",", open);
        return facts;
    }

    internal static bool TryInvokeElement(ControlNode el) => Uia.Press(el) == PressOutcome.Pressed;

    public PressOutcome BackgroundPress(PointD globalPoint)
    {
        bool pressing = false;
        try
        {
            if (Uia.At(globalPoint) is not { } el) return PressOutcome.NotPressed;
            if (Uia.PidOf(el) == Environment.ProcessId)
            {
                if (!ShouldPierceSelfWindow(el, globalPoint)) return PressOutcome.NotPressed;
                var front = GetFrontmostApp();
                if (front.Pid <= 0 || front.Pid == Environment.ProcessId || front.MainWindowHandle == IntPtr.Zero ||
                    FindDeepestElementAtPoint(front.MainWindowHandle, globalPoint) is not { } under)
                {
                    return PressOutcome.NotPressed;
                }
                el = under;
            }
            if (!IsElementAllowed(el, out _)) return PressOutcome.NotPressed;

            ControlNode? current = el;
            for (int hop = 0; hop < 4 && current is not null; hop++)
            {
                // Where in it matters, or it takes text: that needs a real click.
                if (current.Type is UiaType.Window or UiaType.Slider or UiaType.ScrollBar or UiaType.Edit or UiaType.Document or UiaType.ComboBox or UiaType.Thumb or UiaType.Spinner) break;
                if (current.Type is UiaType.Button or UiaType.CheckBox or UiaType.RadioButton or UiaType.Hyperlink or UiaType.TabItem or UiaType.MenuItem or UiaType.ListItem or UiaType.TreeItem)
                {
                    if (current.Box is { } r && (r.Width > 360 || r.Height > 120)) return PressOutcome.NotPressed;
                    // On to what contains it only when this control was certainly not pressed: a row often does
                    // the same as the button in it.
                    pressing = true;
                    var outcome = PressOnce(current);
                    if (outcome != PressOutcome.NotPressed) return outcome;
                    pressing = false;
                }
                current = Uia.ParentOf(current);
            }
            return PressOutcome.NotPressed;
        }
        catch
        {
            return pressing ? PressOutcome.Uncertain : PressOutcome.NotPressed;
        }
    }

    // ---------------- windows ----------------

    public ToolExecResult ArrangeFrontmostWindow(WindowTileLayout layout)
    {
        var front = GetFrontmostApp();
        IntPtr hwnd = front.MainWindowHandle;
        if (hwnd == IntPtr.Zero) return new ToolExecResult(false, "No active window");

        var excluded = GetLiveExcludedApps();
        string title = Win32.ReadWindowText(hwnd);
        if (PrivacyAppPolicy.IsSystemSecurityOrSelf(front.ProcessName, front.Pid) ||
            PrivacyAppPolicy.IsPrivacyBlocked(front.AppName, front.ProcessName, excluded) ||
            (!string.IsNullOrEmpty(title) && PrivacyAppPolicy.IsPrivacyBlocked(title, front.ProcessName, excluded)))
        {
            return new ToolExecResult(false, "Refused to resize protected or Benson window");
        }

        try
        {
            Drawing.Rectangle work = Forms.Screen.FromHandle(hwnd).WorkingArea;
            if (work.Width <= 0 || work.Height <= 0)
            {
                return new ToolExecResult(false, "Unable to determine screen working area");
            }

            if (Win32.IsIconic(hwnd) || Win32.IsZoomed(hwnd))
            {
                Win32.ShowWindow(hwnd, Win32.SW_RESTORE);
            }

            int halfW = work.Width / 2;
            Drawing.Rectangle target = layout switch
            {
                WindowTileLayout.LeftHalf => new Drawing.Rectangle(work.Left, work.Top, halfW, work.Height),
                WindowTileLayout.RightHalf => new Drawing.Rectangle(work.Left + halfW, work.Top, work.Width - halfW, work.Height),
                WindowTileLayout.Maximize => work,
                _ => work
            };

            int padL = 0, padT = 0, padR = 0, padB = 0;
            if (Win32.GetWindowRect(hwnd, out var wr) &&
                Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, out Win32.RECT ext, Marshal.SizeOf<Win32.RECT>()) == 0)
            {
                padL = Math.Clamp(ext.Left - wr.Left, 0, 24);
                padT = Math.Clamp(ext.Top - wr.Top, 0, 24);
                padR = Math.Clamp(wr.Right - ext.Right, 0, 24);
                padB = Math.Clamp(wr.Bottom - ext.Bottom, 0, 24);
            }

            bool ok = Win32.SetWindowPos(
                hwnd,
                IntPtr.Zero,
                target.Left - padL,
                target.Top - padT,
                target.Width + padL + padR,
                target.Height + padT + padB,
                Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);

            if (!ok && layout == WindowTileLayout.Maximize)
            {
                ok = Win32.ShowWindow(hwnd, Win32.SW_MAXIMIZE);
            }

            return ok
                ? new ToolExecResult(true, $"Arranged window: {layout}")
                : new ToolExecResult(false, $"Failed to arrange window: {layout}");
        }
        catch (Exception ex)
        {
            return new ToolExecResult(false, $"Arrange window failed: {ex.Message}");
        }
    }

    public bool FillFrontmostWindowIfCompact(int pid)
    {
        IntPtr hwnd = FrontWindow();
        if (hwnd == IntPtr.Zero && pid > 0)
        {
            hwnd = FindPrimaryWindowForPid(pid);
        }
        if (hwnd == IntPtr.Zero) return false;

        var (actualPid, procName, appName) = ResolveEffectiveWindowProcess(hwnd);
        var excluded = GetLiveExcludedApps();
        string title = Win32.ReadWindowText(hwnd);
        if (PrivacyAppPolicy.IsSystemSecurityOrSelf(procName, actualPid) ||
            PrivacyAppPolicy.IsPrivacyBlocked(appName, procName, excluded) ||
            (!string.IsNullOrEmpty(title) && PrivacyAppPolicy.IsPrivacyBlocked(title, procName, excluded)))
        {
            return false;
        }
        if (Win32.IsIconic(hwnd) || Win32.IsZoomed(hwnd)) return false;

        try
        {
            Drawing.Rectangle work = Forms.Screen.FromHandle(hwnd).WorkingArea;
            if (work.Width <= 0 || work.Height <= 0) return false;
            if (Win32.TryGetVisibleWindowBounds(hwnd, out var rect))
            {
                if (rect.Width >= work.Width * 0.85 && rect.Height >= work.Height * 0.85)
                {
                    return false;
                }
            }
            return Win32.ShowWindow(hwnd, Win32.SW_MAXIMIZE);
        }
        catch
        {
            return false;
        }
    }

    public void ActivateWindow(IntPtr hwnd, string? processName = null)
    {
        try
        {
            if (hwnd == IntPtr.Zero && !string.IsNullOrWhiteSpace(processName))
            {
                string norm = PrivacyAppPolicy.NormalizeProcessName(processName);
                var processes = Process.GetProcesses();
                try
                {
                    foreach (var p in processes)
                    {
                        try
                        {
                            if (PrivacyAppPolicy.NormalizeProcessName(p.ProcessName) == norm)
                            {
                                IntPtr candidate = p.MainWindowHandle != IntPtr.Zero ? p.MainWindowHandle : FindPrimaryWindowForPid(p.Id);
                                if (candidate != IntPtr.Zero)
                                {
                                    hwnd = candidate;
                                    break;
                                }
                            }
                        }
                        catch { }
                    }
                }
                finally
                {
                    foreach (var p in processes) p.Dispose();
                }
            }

            if (hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd)) return;

            if (Win32.IsIconic(hwnd))
            {
                Win32.ShowWindow(hwnd, Win32.SW_RESTORE);
            }

            Win32.EarnTheForeground();
            if (Win32.SetForegroundWindow(hwnd) && Win32.IsInFront(hwnd)) return;

            uint curTid = Win32.GetCurrentThreadId();
            IntPtr fg = Win32.GetForegroundWindow();
            uint fgTid = fg != IntPtr.Zero ? Win32.GetWindowThreadProcessId(fg, out _) : 0;
            uint targetTid = Win32.GetWindowThreadProcessId(hwnd, out _);

            bool attachedFg = fgTid != 0 && fgTid != curTid && Win32.AttachThreadInput(curTid, fgTid, true);
            bool attachedTarget = targetTid != 0 && targetTid != curTid && targetTid != fgTid && Win32.AttachThreadInput(curTid, targetTid, true);
            try
            {
                Win32.AllowSetForegroundWindow(Win32.ASFW_ANY);
                Win32.BringWindowToTop(hwnd);
                Win32.ShowWindow(hwnd, Win32.SW_SHOW);
                Win32.SetForegroundWindow(hwnd);
            }
            finally
            {
                if (attachedTarget) Win32.AttachThreadInput(curTid, targetTid, false);
                if (attachedFg) Win32.AttachThreadInput(curTid, fgTid, false);
            }
        }
        catch
        {
        }
    }

    public PointD? ResolveScrollFallbackPoint(PointD cursor)
    {
        if (!double.IsFinite(cursor.X) || !double.IsFinite(cursor.Y)) return null;
        try
        {
            IntPtr fg = Win32.GetForegroundWindow();
            if (fg == IntPtr.Zero || Win32.IsIconic(fg)) return null;

            string fgClass = Win32.ReadWindowClassName(fg);
            if (IsShellNonScrollableClass(fgClass)) return null;

            var (fgPid, fgProc, fgApp) = ResolveEffectiveWindowProcess(fg);
            var excluded = GetLiveExcludedApps();
            string fgTitle = Win32.ReadWindowText(fg);
            if (PrivacyAppPolicy.IsSystemSecurityOrSelf(fgProc, fgPid) ||
                PrivacyAppPolicy.IsPrivacyBlocked(fgApp, fgProc, excluded) ||
                (!string.IsNullOrEmpty(fgTitle) && PrivacyAppPolicy.IsPrivacyBlocked(fgTitle, fgProc, excluded)))
            {
                return null;
            }

            if (!Win32.TryGetVisibleWindowBounds(fg, out var fgRect) || fgRect.Width < 40 || fgRect.Height < 40)
                return null;

            var pt = new Win32.POINT((int)Math.Round(cursor.X), (int)Math.Round(cursor.Y));
            var work = Forms.Screen.FromPoint(new Drawing.Point(pt.X, pt.Y)).WorkingArea;
            bool needsFallback = !work.IsEmpty && !work.Contains(pt.X, pt.Y);

            if (!needsFallback)
            {
                IntPtr hitHwnd = Win32.WindowFromPoint(pt);
                if (hitHwnd == IntPtr.Zero)
                {
                    needsFallback = true;
                }
                else
                {
                    IntPtr rootHwnd = Win32.GetAncestor(hitHwnd, Win32.GA_ROOT);
                    if (rootHwnd == IntPtr.Zero) rootHwnd = hitHwnd;

                    string hitClass = Win32.ReadWindowClassName(hitHwnd);
                    string rootClass = rootHwnd == hitHwnd ? hitClass : Win32.ReadWindowClassName(rootHwnd);
                    if (IsShellNonScrollableClass(hitClass) || IsShellNonScrollableClass(rootClass))
                    {
                        needsFallback = true;
                    }
                    else
                    {
                        _ = Win32.GetWindowThreadProcessId(rootHwnd, out uint rootPid);
                        if (rootPid == (uint)Environment.ProcessId)
                        {
                            needsFallback = true;
                        }
                        else
                        {
                            IntPtr lParam = unchecked((IntPtr)(((pt.Y & 0xFFFF) << 16) | (pt.X & 0xFFFF)));
                            IntPtr sent = Win32.SendMessageTimeoutW(
                                rootHwnd,
                                Win32.WM_NCHITTEST,
                                UIntPtr.Zero,
                                lParam,
                                Win32.SMTO_ABORTIFHUNG,
                                35,
                                out UIntPtr htResult);
                            if (sent != IntPtr.Zero)
                            {
                                int ht = unchecked((int)htResult.ToUInt64());
                                if (ht is Win32.HTCAPTION or Win32.HTSYSMENU or Win32.HTMINBUTTON or Win32.HTMAXBUTTON or Win32.HTCLOSE)
                                {
                                    needsFallback = true;
                                }
                            }
                            if (!needsFallback && rootHwnd == fg && pt.Y >= fgRect.Top && pt.Y < fgRect.Top + 42)
                            {
                                needsFallback = true;
                            }
                        }
                    }
                }
            }

            if (!needsFallback) return null;

            double centerX = fgRect.Left + fgRect.Width * 0.5;
            double centerY = fgRect.Height > 120
                ? Math.Max(fgRect.Top + 64.0, fgRect.Top + fgRect.Height * 0.5)
                : fgRect.Top + fgRect.Height * 0.5;
            return new PointD(centerX, centerY);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsShellNonScrollableClass(string className) =>
        className.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
        className.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase) ||
        className.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
        className.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
        className.Equals("SHELLDLL_DefView", StringComparison.OrdinalIgnoreCase);

    private bool IsPointAllowedForRawInput(PointD globalPoint, out string blockReason)
    {
        try
        {
            IntPtr hwnd = Win32.WindowFromPoint(new Win32.POINT((int)Math.Round(globalPoint.X), (int)Math.Round(globalPoint.Y)));
            if (hwnd != IntPtr.Zero)
            {
                IntPtr root = Win32.GetAncestor(hwnd, Win32.GA_ROOT);
                IntPtr target = root != IntPtr.Zero ? root : hwnd;
                var (pid, procName, appName) = ResolveEffectiveWindowProcess(target);
                string title = Win32.ReadWindowText(target);
                var excluded = GetLiveExcludedApps();
                if (PrivacyAppPolicy.IsSystemSecurityOrSelf(procName, pid))
                {
                    blockReason = "Blocked: protected system or Benson window at target";
                    return false;
                }
                if (PrivacyAppPolicy.IsPrivacyBlocked(appName, procName, excluded) ||
                    (!string.IsNullOrEmpty(title) && PrivacyAppPolicy.IsPrivacyBlocked(title, procName, excluded)))
                {
                    blockReason = "Blocked by Privacy Shield";
                    return false;
                }
            }
            blockReason = string.Empty;
            return true;
        }
        catch
        {
            blockReason = "Unable to verify target window";
            return false;
        }
    }

    internal static (int Pid, string ProcessName, string AppName) ResolveEffectiveWindowProcess(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return (0, string.Empty, string.Empty);
        _ = Win32.GetWindowThreadProcessId(hwnd, out uint pidU);
        int pid = (int)pidU;
        if (pid <= 0) return (0, string.Empty, string.Empty);

        var (procName, appName) = ResolveProcessInfo(pid);
        if (!PrivacyAppPolicy.NormalizeProcessName(procName).Equals("applicationframehost", StringComparison.Ordinal))
        {
            return (pid, procName, appName);
        }

        int coreWindowPid = 0;
        int otherChildPid = 0;
        Win32.EnumChildWindows(hwnd, (childHwnd, _) =>
        {
            Win32.GetWindowThreadProcessId(childHwnd, out uint childPidU);
            int childPid = (int)childPidU;
            if (childPid <= 0 || childPid == pid) return true;

            string cls = Win32.ReadWindowClassName(childHwnd);
            if (cls.Equals("Windows.UI.Core.CoreWindow", StringComparison.Ordinal))
            {
                coreWindowPid = childPid;
                return false;
            }
            if (otherChildPid == 0)
            {
                otherChildPid = childPid;
            }
            return true;
        }, IntPtr.Zero);

        int effectivePid = coreWindowPid != 0 ? coreWindowPid : otherChildPid;
        if (effectivePid > 0)
        {
            var (effProc, effApp) = ResolveProcessInfo(effectivePid);
            return (effectivePid, effProc, effApp);
        }

        return (pid, procName, appName);
    }

    internal static IntPtr FindPrimaryWindowForPid(int pid)
    {
        IntPtr found = IntPtr.Zero;
        long bestArea = -1;
        Win32.EnumWindows((hwnd, _) =>
        {
            if (!Win32.IsWindowVisible(hwnd) || Win32.IsWindowCloaked(hwnd)) return true;
            Win32.GetWindowThreadProcessId(hwnd, out uint wPid);
            if ((int)wPid != pid && ResolveEffectiveWindowProcess(hwnd).Pid != pid) return true;
            if (Win32.TryGetVisibleWindowBounds(hwnd, out var r))
            {
                long area = (long)r.Width * r.Height;
                if (area > bestArea)
                {
                    bestArea = area;
                    found = hwnd;
                }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    internal static (string ProcessName, string AppName) ResolveProcessInfo(int pid)
    {
        if (pid <= 0) return (string.Empty, string.Empty);
        long now = Environment.TickCount64;

        lock (ProcessCacheLock)
        {
            if (ProcessCache.TryGetValue(pid, out var cached) && now < cached.ExpiresAt)
            {
                return (cached.ProcessName, cached.AppName);
            }
        }

        string procName = string.Empty;
        string appName = string.Empty;
        try
        {
            using var proc = Process.GetProcessById(pid);
            procName = proc.ProcessName ?? string.Empty;
            appName = BrowserUrlHelpers.CanonicalAppName(procName);
            if (string.Equals(appName, procName, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string? desc = proc.MainModule?.FileVersionInfo.FileDescription?.Trim();
                    if (!string.IsNullOrEmpty(desc) && desc.Length <= 64)
                    {
                        appName = desc;
                    }
                }
                catch
                {
                    // Elevated or protected process; fall back to process name.
                }
            }
        }
        catch
        {
        }

        lock (ProcessCacheLock)
        {
            if (ProcessCache.Count > 256) ProcessCache.Clear();
            ProcessCache[pid] = (procName, appName, now + ProcessCacheTtlMs);
        }
        return (procName, appName);
    }

    internal static List<Drawing.Rectangle> EnumerateExcludedWindowRects(
        IReadOnlySet<string> excludedAppNames,
        bool includePrivacyBlocked,
        bool skipSelfProcess = true)
    {
        var rects = new List<Drawing.Rectangle>();
        int selfPid = Environment.ProcessId;

        Win32.EnumWindows((hwnd, _) =>
        {
            if (!Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd) || Win32.IsWindowCloaked(hwnd))
            {
                return true;
            }

            var (pid, procName, appName) = ResolveEffectiveWindowProcess(hwnd);
            if (pid <= 0) return true;
            if (pid == selfPid)
            {
                if (skipSelfProcess) return true;
                if (Win32.GetWindowDisplayAffinity(hwnd, out uint affinity) &&
                    affinity == Win32.WDA_EXCLUDEFROMCAPTURE)
                {
                    return true;
                }
                // Keep full-monitor click-through transparent HUD overlays unmasked when stealth is off,
                // while still masking SettingsWindow and the non-stealth StatusPillWindow (the top bar).
                uint exStyle = unchecked((uint)Win32.GetWindowLongW(hwnd, Win32.GWL_EXSTYLE));
                if ((exStyle & (Win32.WS_EX_TRANSPARENT | Win32.WS_EX_LAYERED | Win32.WS_EX_NOACTIVATE)) ==
                    (Win32.WS_EX_TRANSPARENT | Win32.WS_EX_LAYERED | Win32.WS_EX_NOACTIVATE))
                {
                    return true;
                }
            }

            bool blocked = PrivacyAppPolicy.IsSystemSecurityOrSelf(procName, pid);
            if (!blocked && includePrivacyBlocked)
            {
                blocked = PrivacyAppPolicy.IsPrivacyBlocked(appName, procName, excludedAppNames);
                if (!blocked)
                {
                    string title = Win32.ReadWindowText(hwnd);
                    if (!string.IsNullOrEmpty(title))
                    {
                        blocked = PrivacyAppPolicy.IsPrivacyBlocked(title, procName, excludedAppNames);
                    }
                }
            }

            if (blocked && Win32.TryGetVisibleWindowBounds(hwnd, out var r) && r.Width > 0 && r.Height > 0)
            {
                rects.Add(new Drawing.Rectangle(r.Left, r.Top, r.Width, r.Height));
            }
            return true;
        }, IntPtr.Zero);

        return rects;
    }
}
