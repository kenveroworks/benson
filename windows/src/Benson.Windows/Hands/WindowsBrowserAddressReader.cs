using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Windows.Native;

namespace Benson.Windows.Hands;

/// <summary>
/// Reads the address of the page in a browser's front window for <see cref="SensitiveSiteGuard"/>, through UI
/// Automation: the page document's value (Chromium browsers and Firefox expose the page's URL there), else the
/// address bar. Reads only the address, never the page.
/// </summary>
internal static class WindowsBrowserAddressReader
{
    private static readonly string[] AddressBarAutomationIds = ["urlbar-input", "addressEditBox", "view_1012", "view_1022"];

    /// <summary>The front tab's address in browser <paramref name="app"/>, or unknown when UI Automation cannot tell.</summary>
    public static BrowserTabAddress Read(RunningAppInfo app)
    {
        try
        {
            IntPtr hwnd = WindowFor(app);
            if (hwnd == IntPtr.Zero) return BrowserTabAddress.Unknown;
            if (Uia.Window(hwnd) is not { } root) return BrowserTabAddress.Unknown;

            // 1. The page itself: its document's value is the address actually shown.
            if (Uia.FindFirst(root, UiaType.Document) is { } document &&
                ValueOf(document) is { } docValue &&
                docValue.Contains("://", StringComparison.Ordinal))
            {
                return new BrowserTabAddress(docValue, Known: true);
            }

            // 2. The address bar. While the person types in it, the text is not the page's address: a site typed
            //    there still hides the browser, anything else leaves it as it was.
            if (Uia.FindFirst(root, UiaType.Edit, "OmniboxViewViews", AddressBarAutomationIds) is { } bar && ValueOf(bar) is { } barValue)
                return new BrowserTabAddress(barValue, Known: !bar.HasFocus);
        }
        catch
        {
            // The window closed or UI Automation is busy: unknown, so a hidden browser stays hidden.
        }
        return BrowserTabAddress.Unknown;
    }

    private static IntPtr WindowFor(RunningAppInfo app)
    {
        IntPtr fg = Win32.GetForegroundWindow();
        if (fg != IntPtr.Zero)
        {
            var (fgPid, _, _) = WindowsAccessibilityEngine.ResolveEffectiveWindowProcess(fg);
            if (fgPid == app.Pid) return fg;
        }
        if (app.MainWindowHandle != IntPtr.Zero) return app.MainWindowHandle;
        return WindowsAccessibilityEngine.FindPrimaryWindowForPid(app.Pid);
    }

    private static string? ValueOf(ControlNode element) =>
        element.Value?.Trim() is { Length: > 0 and <= 4096 } text ? text : null;
}
