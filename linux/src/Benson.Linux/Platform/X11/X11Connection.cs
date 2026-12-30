using System.Runtime.InteropServices;
using System.Text;
using Benson.Core.Models;

namespace Benson.Linux.Platform.X11;

/// <summary>
/// One Xlib connection guarded by a lock. Each subsystem (capture, input, window queries, event monitor)
/// opens its own connection so a slow call in one never blocks another.
/// </summary>
internal sealed unsafe class X11Connection : IDisposable
{
    private static readonly object InitLock = new();
    private static bool s_threadsInitialized;
    private static Xlib.XErrorHandler? s_handler;
    private static volatile int s_lastErrorCode;
    private static volatile int s_lastRequestCode;

    private readonly Dictionary<string, nuint> _atoms = new(StringComparer.Ordinal);
    private bool _disposed;

    public IntPtr Display { get; }
    public nuint Root { get; }
    public int Screen { get; }
    public object Sync { get; } = new();

    private X11Connection(IntPtr display)
    {
        Display = display;
        Screen = Xlib.XDefaultScreen(display);
        Root = Xlib.XDefaultRootWindow(display);
    }

    /// <summary>Opens a connection to $DISPLAY, or returns null when there is no X server (or XWayland).</summary>
    public static X11Connection? TryOpen()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return null;
        try
        {
            EnsureThreadsAndErrorHandler();
            IntPtr d = Xlib.XOpenDisplay(null);
            return d == IntPtr.Zero ? null : new X11Connection(d);
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Initializes Xlib threading early, before Avalonia or any engine opens a display. No-op without $DISPLAY.</summary>
    public static void EnsureThreadsAndErrorHandlerIfDisplay()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return;
        try { EnsureThreadsAndErrorHandler(); }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    /// <summary>
    /// Xlib needs XInitThreads before any other call when several threads use it, and its default error
    /// handler exits the process. Benson's handler records the error instead. Avalonia installs a similar
    /// recording handler of its own when the UI starts.
    /// </summary>
    public static void EnsureThreadsAndErrorHandler()
    {
        lock (InitLock)
        {
            if (s_threadsInitialized) return;
            _ = Xlib.XInitThreads();
            s_handler = OnXError;
            _ = Xlib.XSetErrorHandler(s_handler);
            s_threadsInitialized = true;
        }
    }

    /// <summary>GTK puts an error handler in when it starts, which ends the process. The one from before goes back in its place.</summary>
    public static void KeepErrorHandler(Action start)
    {
        EnsureThreadsAndErrorHandler();
        IntPtr before = Xlib.XSetErrorHandler(s_handler);
        try { start(); }
        finally { Xlib.XSetErrorHandlerPtr(before); }
    }

    private static int OnXError(IntPtr display, ref Xlib.XErrorEvent error)
    {
        s_lastErrorCode = error.error_code;
        s_lastRequestCode = error.request_code;
        return 0;
    }

    /// <summary>Runs an X request with Benson's handler installed and reports the first error code it caused (0 = none).</summary>
    public int CheckedCall(Action call)
    {
        lock (Sync)
        {
            IntPtr previous = IntPtr.Zero;
            bool swapped = false;
            if (s_handler is not null)
            {
                previous = Xlib.XSetErrorHandler(s_handler);
                swapped = true;
            }
            try
            {
                Xlib.XSync(Display, 0);
                s_lastErrorCode = 0;
                call();
                Xlib.XSync(Display, 0);
                return s_lastErrorCode;
            }
            finally
            {
                if (swapped && previous != IntPtr.Zero && previous != Marshal.GetFunctionPointerForDelegate(s_handler!))
                    Xlib.XSetErrorHandlerPtr(previous);
            }
        }
    }

    public nuint Atom(string name)
    {
        lock (Sync)
        {
            if (_atoms.TryGetValue(name, out var a)) return a;
            a = Xlib.XInternAtom(Display, name, 0);
            _atoms[name] = a;
            return a;
        }
    }

    /// <summary>Whether a compositor puts the screen together from pictures of the windows.</summary>
    public bool HasCompositor()
    {
        lock (Sync) return Xlib.XGetSelectionOwner(Display, Atom($"_NET_WM_CM_S{Screen}")) != 0;
    }

    public (int Width, int Height) ScreenSize()
    {
        lock (Sync) return (Xlib.XDisplayWidth(Display, Screen), Xlib.XDisplayHeight(Display, Screen));
    }

    /// <summary>Monitor rectangles in root coordinates, primary first. Falls back to the whole screen.</summary>
    public List<(RectD Bounds, bool Primary)> Monitors()
    {
        var result = new List<(RectD, bool)>();
        lock (Sync)
        {
            try
            {
                IntPtr mons = Xlib.XRRGetMonitors(Display, Root, 1, out int n);
                if (mons != IntPtr.Zero)
                {
                    try
                    {
                        var arr = (Xlib.XRRMonitorInfo*)mons;
                        for (int i = 0; i < n; i++)
                        {
                            var m = arr[i];
                            if (m.width > 0 && m.height > 0)
                                result.Add((new RectD(m.x, m.y, m.width, m.height), m.primary != 0));
                        }
                    }
                    finally
                    {
                        Xlib.XRRFreeMonitors(mons);
                    }
                }
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
        if (result.Count == 0)
        {
            var (w, h) = ScreenSize();
            result.Add((new RectD(0, 0, w, h), true));
        }
        result.Sort((a, b) => b.Item2.CompareTo(a.Item2));
        return result;
    }

    public PointD PointerPosition(out uint modifierMask)
    {
        lock (Sync)
        {
            Xlib.XQueryPointer(Display, Root, out _, out _, out int rx, out int ry, out _, out _, out modifierMask);
            return new PointD(rx, ry);
        }
    }

    /// <summary>
    /// Moves the pointer inside this area and back at once, by one pixel when it is there already. An app that only takes
    /// note of where its window is when the mouse moves over it has done so then.
    /// </summary>
    public void NudgePointer(RectD area)
    {
        lock (Sync)
        {
            Xlib.XQueryPointer(Display, Root, out _, out _, out int x, out int y, out _, out _, out _);
            var (nearX, nearY) = area.InsetBy(2, 2).Contains(new PointD(x, y)) ? (x + 1, y) : ((int)area.Center.X, (int)area.Center.Y);
            Xlib.XWarpPointer(Display, 0, Root, 0, 0, 0, 0, nearX, nearY);
            Xlib.XWarpPointer(Display, 0, Root, 0, 0, 0, 0, x, y);
            Xlib.XSync(Display, 0);
        }
    }

    public nuint[] GetWindowArrayProperty(nuint window, string property, nuint type)
    {
        lock (Sync)
        {
            int rc = Xlib.XGetWindowProperty(Display, window, Atom(property), 0, 4096, 0, type,
                out nuint actualType, out int format, out nuint nItems, out _, out IntPtr prop);
            if (rc != Xlib.Success || prop == IntPtr.Zero) return [];
            try
            {
                if (format != 32 || nItems == 0) return [];
                var result = new nuint[(int)nItems];
                var p = (nuint*)prop; // format 32 items are stored as C longs
                for (int i = 0; i < result.Length; i++) result[i] = p[i];
                return result;
            }
            finally
            {
                Xlib.XFree(prop);
            }
        }
    }

    public nuint? GetWindowCardinal(nuint window, string property, nuint type)
    {
        var arr = GetWindowArrayProperty(window, property, type);
        return arr.Length > 0 ? arr[0] : null;
    }

    public string? GetWindowString(nuint window, string property, bool utf8)
    {
        lock (Sync)
        {
            nuint type = utf8 ? Atom("UTF8_STRING") : Xlib.XA_STRING;
            int rc = Xlib.XGetWindowProperty(Display, window, Atom(property), 0, 1024, 0, type,
                out _, out int format, out nuint nItems, out _, out IntPtr prop);
            if (rc != Xlib.Success || prop == IntPtr.Zero) return null;
            try
            {
                if (format != 8 || nItems == 0) return null;
                var bytes = new ReadOnlySpan<byte>((void*)prop, (int)nItems);
                return utf8 ? Encoding.UTF8.GetString(bytes) : Encoding.Latin1.GetString(bytes);
            }
            finally
            {
                Xlib.XFree(prop);
            }
        }
    }

    /// <summary>WM_CLASS as (instance, class), for example ("gnome-terminal-server", "Gnome-terminal").</summary>
    public (string Instance, string Class) GetWmClass(nuint window)
    {
        string? raw = GetWindowString(window, "WM_CLASS", utf8: false);
        if (string.IsNullOrEmpty(raw)) return (string.Empty, string.Empty);
        var parts = raw.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return (parts.Length > 0 ? parts[0] : string.Empty, parts.Length > 1 ? parts[1] : string.Empty);
    }

    public string GetWindowTitle(nuint window) =>
        GetWindowString(window, "_NET_WM_NAME", utf8: true) ?? GetWindowString(window, "WM_NAME", utf8: false) ?? string.Empty;

    /// <summary>Window frame in root coordinates (client area, without decorations).</summary>
    public RectD? GetWindowRootRect(nuint window)
    {
        lock (Sync)
        {
            if (Xlib.XGetGeometry(Display, window, out _, out _, out _, out uint w, out uint h, out _, out _) == 0) return null;
            if (Xlib.XTranslateCoordinates(Display, window, Root, 0, 0, out int x, out int y, out _) == 0) return null;
            return new RectD(x, y, w, h);
        }
    }

    /// <summary>The window's frame as the user sees it: with the decorations of the window manager, and without a shadow.</summary>
    public RectD? GetWindowFrameRect(nuint window) =>
        GetWindowWithoutShadow(window) is not { } r ? null
        : Margins(window, "_NET_FRAME_EXTENTS") is { } m ? new RectD(r.X - m.Left, r.Y - m.Top, r.Width + m.Left + m.Right, r.Height + m.Top + m.Bottom)
        : r;

    /// <summary>
    /// The window without the shadow that a program draws round it when it draws its own title bar. To X the shadow is a
    /// part of the window.
    /// </summary>
    public RectD? GetWindowWithoutShadow(nuint window) =>
        GetWindowRootRect(window) is { } r && Margins(window, "_GTK_FRAME_EXTENTS") is { } m && m.Left + m.Right < r.Width && m.Top + m.Bottom < r.Height
            ? new RectD(r.X + m.Left, r.Y + m.Top, r.Width - m.Left - m.Right, r.Height - m.Top - m.Bottom)
            : GetWindowRootRect(window);

    private (double Left, double Right, double Top, double Bottom)? Margins(nuint window, string property)
    {
        var m = Array.ConvertAll(GetWindowArrayProperty(window, property, Xlib.XA_CARDINAL), static v => (double)(long)v);
        return m.Length == 4 && Array.TrueForAll(m, static v => v is >= 0 and < 200) ? (m[0], m[1], m[2], m[3]) : null;
    }

    public void SendClientMessage(nuint window, string messageType, nint l0 = 0, nint l1 = 0, nint l2 = 0, nint l3 = 0, nint l4 = 0)
    {
        lock (Sync)
        {
            var ev = new Xlib.XClientMessageEvent
            {
                type = Xlib.ClientMessage,
                send_event = 1,
                display = Display,
                window = window,
                message_type = Atom(messageType),
                format = 32,
                l0 = l0,
                l1 = l1,
                l2 = l2,
                l3 = l3,
                l4 = l4
            };
            Xlib.XSendEvent(Display, Root, 0, (nint)(Xlib.SubstructureRedirectMask | Xlib.SubstructureNotifyMask), ref ev);
            Xlib.XFlush(Display);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (Sync)
        {
            try { Xlib.XCloseDisplay(Display); } catch { }
        }
    }
}
