using System.Runtime.InteropServices;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Windows.Native;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Benson.Windows.Hands;

/// <summary>The windows the user can switch to, and uncovering the desktop.</summary>
public sealed partial class WindowsAccessibilityEngine
{
    public IReadOnlyList<OpenWindow> SwitchableWindows() => WindowsToSwitchTo();

    public OpenWindow? WindowNow(OpenWindow window)
    {
        try
        {
            IntPtr handle = window.App.MainWindowHandle;
            if (!Win32.IsWindow(handle) || Win32.ReadWindowClassName(handle) is "Progman" or "WorkerW" or "Shell_TrayWnd") return null;
            // After a while Windows gives the number of a closed window to another one.
            return ResolveEffectiveWindowProcess(handle).Pid == window.App.Pid ? window with { Title = Win32.ReadWindowText(handle) } : null;
        }
        catch
        {
            return null;
        }
    }

    public double? ScreenCovered(RectD? part = null)
    {
        try
        {
            var frames = new List<RectD>();
            Win32.EnumWindows((window, _) =>
            {
                if (!Win32.IsWindowVisible(window)) return true;
                // The desktop is a window too. What lies behind it cannot be seen, though it is not minimized.
                if (Win32.ReadWindowClassName(window) is "Progman" or "WorkerW") return false;
                if (Win32.IsIconic(window) || Win32.IsWindowCloaked(window) || !IsOfferedByAltTab(window) || !Win32.TryGetVisibleWindowBounds(window, out var r)) return true;
                Win32.GetWindowThreadProcessId(window, out uint pid);
                if (pid != Environment.ProcessId) frames.Add(new RectD(r.Left, r.Top, r.Width, r.Height));
                return true;
            }, IntPtr.Zero);
            var screen = Forms.Screen.FromPoint(Forms.Cursor.Position).Bounds;
            return DesktopCommand.CoveredShare(frames, part ?? new RectD(screen.X, screen.Y, screen.Width, screen.Height));
        }
        catch
        {
            return null;
        }
    }

    public bool ShowDesktop() => Win32.RunOnSta(() =>
    {
        object? shell = null;
        try
        {
            if (Type.GetTypeFromProgID("Shell.Application") is not { } type) return false;
            shell = Activator.CreateInstance(type);
            if (shell is null) return false;
            ((dynamic)shell).ToggleDesktop();
            return true;
        }
        finally
        {
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }, false);

    /// <summary>Task View. Its number in the shell only brings up an error on newer versions of Windows.</summary>
    public IReadOnlyList<string> KeysForAllWindows => ["win", "tab"];

    /// <summary>Task View is a window of the shell's that has the keyboard while it is open.</summary>
    public bool? IsShowingAllWindows() => Win32.ReadWindowClassName(Win32.GetForegroundWindow()) is "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame";

    public bool MinimizeWindows()
    {
        var open = WindowsToSwitchTo().Where(w => !Win32.IsIconic(w.App.MainWindowHandle)).ToList();
        foreach (var window in open) Win32.ShowWindowAsync(window.App.MainWindowHandle, Win32.SW_MINIMIZE);
        return open.Count > 0;
    }

    public void MinimizeOtherApps(int pid)
    {
        foreach (var window in WindowsToSwitchTo().Where(w => w.App.Pid != pid && !Win32.IsIconic(w.App.MainWindowHandle)))
            Win32.ShowWindowAsync(window.App.MainWindowHandle, Win32.SW_MINIMIZE);
    }

    public WindowPlacement? PlacementOf(IntPtr window)
    {
        try
        {
            if (!Win32.IsWindow(window) || !Win32.TryGetVisibleWindowBounds(window, out var r)) return null;
            var screen = Forms.Screen.FromHandle(window);
            Drawing.Rectangle all = screen.Bounds, area = screen.WorkingArea;
            bool isMinimized = Win32.IsIconic(window);
            // A window that fills the whole screen has no title bar left. One that is only maximized keeps it, also over a taskbar that hides itself.
            bool isFullScreen = !isMinimized && r.Left <= all.Left && r.Top <= all.Top && r.Right >= all.Right && r.Bottom >= all.Bottom &&
                (unchecked((uint)Win32.GetWindowLongW(window, Win32.GWL_STYLE)) & Win32.WS_CAPTION) != Win32.WS_CAPTION;
            return new(new RectD(r.Left, r.Top, r.Width, r.Height), new RectD(area.X, area.Y, area.Width, area.Height), isFullScreen, isMinimized);
        }
        catch
        {
            return null;
        }
    }

    public void PlaceWindow(IntPtr window, RectD frame)
    {
        try
        {
            var area = Forms.Screen.FromHandle(window).WorkingArea;
            if (frame == new RectD(area.X, area.Y, area.Width, area.Height))
            {
                Win32.ShowWindow(window, Win32.SW_MAXIMIZE);
                return;
            }
            if (Win32.IsIconic(window) || Win32.IsZoomed(window)) Win32.ShowWindow(window, Win32.SW_RESTORE);

            // Around what is seen of a window lies a border that is not, and it counts as part of it.
            int left = 0, top = 0, right = 0, bottom = 0;
            if (Win32.GetWindowRect(window, out var whole) && Win32.TryGetVisibleWindowBounds(window, out var seen))
            {
                left = Math.Clamp(seen.Left - whole.Left, 0, 24);
                top = Math.Clamp(seen.Top - whole.Top, 0, 24);
                right = Math.Clamp(whole.Right - seen.Right, 0, 24);
                bottom = Math.Clamp(whole.Bottom - seen.Bottom, 0, 24);
            }
            Win32.SetWindowPos(window, IntPtr.Zero, (int)frame.X - left, (int)frame.Y - top, (int)frame.Width + left + right, (int)frame.Height + top + bottom,
                Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        }
        catch
        {
            // Where the window is now is read afterwards.
        }
    }
}
