using Benson.Core.Models;

namespace Benson.Linux.Platform.X11;

/// <summary>A top-level window as the window manager reports it (EWMH).</summary>
internal sealed record X11WindowInfo(nuint Id, int Pid, string Title, string WmInstance, string WmClass, RectD? Frame, bool Hidden);

/// <summary>
/// Window manager queries and requests over EWMH: the active window, the stacking list, activation,
/// closing, maximizing and moving. Works with GNOME (Mutter), KDE (KWin), Xfce, MATE, Cinnamon and others.
/// </summary>
internal sealed class X11Desktop : IDisposable
{
    private readonly X11Connection _conn;

    public X11Desktop(X11Connection conn)
    {
        _conn = conn;
    }

    public X11Connection Connection => _conn;

    public nuint ActiveWindow()
    {
        var active = _conn.GetWindowCardinal(_conn.Root, "_NET_ACTIVE_WINDOW", Xlib.XA_WINDOW);
        if (active is { } a && a != 0) return a;
        lock (_conn.Sync)
        {
            Xlib.XGetInputFocus(_conn.Display, out nuint focus, out _);
            return focus > 1 ? focus : 0;
        }
    }

    public int WindowPid(nuint window)
    {
        if (window == 0) return 0;
        var pid = _conn.GetWindowCardinal(window, "_NET_WM_PID", Xlib.XA_CARDINAL);
        return pid is { } p ? (int)p : 0;
    }

    public X11WindowInfo? Describe(nuint window)
    {
        if (window == 0) return null;
        var (inst, cls) = _conn.GetWmClass(window);
        var states = _conn.GetWindowArrayProperty(window, "_NET_WM_STATE", Xlib.XA_ATOM);
        bool hidden = states.Contains(_conn.Atom("_NET_WM_STATE_HIDDEN"));
        return new X11WindowInfo(window, WindowPid(window), _conn.GetWindowTitle(window), inst, cls, _conn.GetWindowFrameRect(window), hidden);
    }

    /// <summary>Managed top-level windows, bottom to top.</summary>
    public List<nuint> StackingOrder()
    {
        var list = _conn.GetWindowArrayProperty(_conn.Root, "_NET_CLIENT_LIST_STACKING", Xlib.XA_WINDOW);
        if (list.Length == 0) list = _conn.GetWindowArrayProperty(_conn.Root, "_NET_CLIENT_LIST", Xlib.XA_WINDOW);
        return list.ToList();
    }

    /// <summary>
    /// The dialog that lies over a window and has to be answered before anything can be done there, the last one when
    /// there are several. The window itself when there is none.
    /// </summary>
    public nuint DialogOver(nuint window)
    {
        if (window == 0) return window;
        var stack = StackingOrder();
        // A dialog over the dialog comes after it.
        for (int i = stack.IndexOf(window) + 1; i > 0 && i < stack.Count; i++)
        {
            if (_conn.GetWindowCardinal(stack[i], "WM_TRANSIENT_FOR", Xlib.XA_WINDOW) != window) continue;
            var states = _conn.GetWindowArrayProperty(stack[i], "_NET_WM_STATE", Xlib.XA_ATOM);
            if (states.Contains(_conn.Atom("_NET_WM_STATE_MODAL")) && !states.Contains(_conn.Atom("_NET_WM_STATE_HIDDEN")) && IsViewable(stack[i])) window = stack[i];
        }
        return window;
    }

    /// <summary>The top window of an app that it opened for another one, as it does with a dialog. Zero when there is none.</summary>
    public nuint DialogOf(int pid)
    {
        var stack = StackingOrder();
        for (int i = stack.Count - 1; i >= 0; i--)
            if (_conn.GetWindowCardinal(stack[i], "WM_TRANSIENT_FOR", Xlib.XA_WINDOW) is not (null or 0) && WindowPid(stack[i]) == pid && IsViewable(stack[i])) return stack[i];
        return 0;
    }

    /// <summary>Visible windows from top to bottom, optionally filtered.</summary>
    public List<X11WindowInfo> VisibleWindowsTopDown(Func<X11WindowInfo, bool>? filter = null)
    {
        var result = new List<X11WindowInfo>();
        var stack = StackingOrder();
        for (int i = stack.Count - 1; i >= 0; i--)
        {
            var info = Describe(stack[i]);
            if (info is null || info.Hidden || info.Frame is not { Width: > 1, Height: > 1 }) continue;
            if (filter is null || filter(info)) result.Add(info);
        }
        return result;
    }

    /// <summary>The windows a person can go to, from top to bottom, the minimized ones last.</summary>
    public List<X11WindowInfo> WindowsTopDown()
    {
        var found = new List<X11WindowInfo>();
        var stack = StackingOrder();
        for (int i = stack.Count - 1; i >= 0; i--)
        {
            if (_conn.GetWindowArrayProperty(stack[i], "_NET_WM_STATE", Xlib.XA_ATOM).Contains(_conn.Atom("_NET_WM_STATE_SKIP_TASKBAR"))) continue;
            if (Describe(stack[i]) is { } window && (window.Hidden || window.Frame is { Width: > 1, Height: > 1 })) found.Add(window);
        }
        return [.. found.OrderBy(static w => w.Hidden)];
    }

    // Where these are in XWindowAttributes on 64 bits. It begins with x, y, width and height.
    private const int SizeOfAttributes = 192, Depth = 20, MapState = 92, OverrideRedirect = 120, Viewable = 2;

    /// <summary>Whether a window is on screen now. One that is minimized or has just closed is not.</summary>
    public unsafe bool IsViewable(nuint window)
    {
        lock (_conn.Sync)
        {
            byte* about = stackalloc byte[SizeOfAttributes];
            return Xlib.XGetWindowAttributes(_conn.Display, window, about) != 0 && *(int*)(about + MapState) == Viewable;
        }
    }

    /// <summary>
    /// Whether nothing of what is behind a window shows through it. A window with 32 bits a pixel can be see-through, and says
    /// where it is not.
    /// </summary>
    public unsafe bool HidesWhatIsBehind(nuint window)
    {
        byte* about = stackalloc byte[SizeOfAttributes];
        lock (_conn.Sync)
        {
            if (Xlib.XGetWindowAttributes(_conn.Display, window, about) == 0 || *(int*)(about + MapState) != Viewable) return false;
        }
        if (!IsOnThisWorkspace(window)) return false;
        const uint opaque = 0xFFFFFFFF;
        if (_conn.GetWindowCardinal(window, "_NET_WM_WINDOW_OPACITY", Xlib.XA_CARDINAL) is { } opacity && (uint)opacity != opaque) return false;
        if (*(int*)(about + Depth) != 32) return true;
        var solid = _conn.GetWindowArrayProperty(window, "_NET_WM_OPAQUE_REGION", Xlib.XA_CARDINAL);
        double area = 0;
        for (int i = 0; i + 3 < solid.Length; i += 4) area += (double)(uint)solid[i + 2] * (uint)solid[i + 3];
        // Round corners are missing from it.
        return _conn.GetWindowWithoutShadow(window) is { } size && area >= size.Width * size.Height * 0.97;
    }

    /// <summary>The window itself, or what the window manager has put it in to draw a title bar round it.</summary>
    public nuint OutermostOf(nuint window)
    {
        lock (_conn.Sync)
        {
            for (int depth = 0; depth < 8; depth++)
            {
                if (Xlib.XQueryTree(_conn.Display, window, out _, out nuint parent, out IntPtr children, out _) == 0) break;
                if (children != IntPtr.Zero) Xlib.XFree(children);
                if (parent == 0 || parent == _conn.Root) break;
                window = parent;
            }
            return window;
        }
    }

    /// <summary>
    /// Menus, lists and tooltips that are open now, the one on top last. They are windows that the window manager has no
    /// part in, so they are in none of its lists.
    /// </summary>
    public unsafe List<(nuint Window, RectD Frame)> OpenPopups()
    {
        var found = new List<(nuint, RectD)>();
        lock (_conn.Sync)
        {
            if (Xlib.XQueryTree(_conn.Display, _conn.Root, out _, out _, out IntPtr children, out uint count) == 0 || children == IntPtr.Zero) return found;
            byte* about = stackalloc byte[SizeOfAttributes];
            var windows = (nuint*)children;
            for (uint i = 0; i < Math.Min(count, 600); i++)
            {
                if (Xlib.XGetWindowAttributes(_conn.Display, windows[i], about) == 0 || *(int*)(about + MapState) != Viewable || *(int*)(about + OverrideRedirect) == 0) continue;
                var at = (int*)about;
                if (at[2] > 20 && at[3] > 10) found.Add((windows[i], new RectD(at[0], at[1], at[2], at[3])));
            }
            Xlib.XFree(children);
        }
        return found;
    }

    /// <summary>Whether a window is one that people work in, and not a panel or the desktop itself.</summary>
    public bool IsOfApp(nuint window)
    {
        var types = _conn.GetWindowArrayProperty(window, "_NET_WM_WINDOW_TYPE", Xlib.XA_ATOM);
        return !types.Contains(_conn.Atom("_NET_WM_WINDOW_TYPE_DOCK")) && !types.Contains(_conn.Atom("_NET_WM_WINDOW_TYPE_DESKTOP"));
    }

    /// <summary>Whether a window is on the workspace that is in front. A window can be on all of them.</summary>
    public bool IsOnThisWorkspace(nuint window)
    {
        const uint all = 0xFFFFFFFF;
        var on = _conn.GetWindowCardinal(window, "_NET_WM_DESKTOP", Xlib.XA_CARDINAL);
        return on is null || (uint)on.Value == all || on == _conn.GetWindowCardinal(_conn.Root, "_NET_CURRENT_DESKTOP", Xlib.XA_CARDINAL);
    }

    /// <summary>Whether the desktop has been uncovered. The windows need not count as minimized then.</summary>
    public bool IsShowingDesktop() => _conn.GetWindowCardinal(_conn.Root, "_NET_SHOWING_DESKTOP", Xlib.XA_CARDINAL) == 1;

    /// <summary>Asks the window manager to uncover the desktop. False when it does not offer that.</summary>
    public bool ShowDesktop()
    {
        if (!_conn.GetWindowArrayProperty(_conn.Root, "_NET_SUPPORTED", Xlib.XA_ATOM).Contains(_conn.Atom("_NET_SHOWING_DESKTOP"))) return false;
        _conn.SendClientMessage(_conn.Root, "_NET_SHOWING_DESKTOP", 1);
        return true;
    }

    public void Minimize(nuint window)
    {
        const nint iconic = 3;
        _conn.SendClientMessage(window, "WM_CHANGE_STATE", iconic);
    }

    public void Activate(nuint window)
    {
        if (window == 0) return;
        // Un-minimize first, then ask the window manager to focus it (source 2 = pager, which WMs honour).
        _conn.SendClientMessage(window, "_NET_WM_STATE", 0, (nint)_conn.Atom("_NET_WM_STATE_HIDDEN"), 0, 2);
        _conn.SendClientMessage(window, "_NET_ACTIVE_WINDOW", 2, 0, 0);
    }

    public void Close(nuint window)
    {
        if (window == 0) return;
        _conn.SendClientMessage(window, "_NET_CLOSE_WINDOW", 0, 2);
    }

    public void SetMaximized(nuint window, bool maximized)
    {
        if (window == 0) return;
        nint action = maximized ? 1 : 0; // _NET_WM_STATE_ADD / _REMOVE
        _conn.SendClientMessage(window, "_NET_WM_STATE", action,
            (nint)_conn.Atom("_NET_WM_STATE_MAXIMIZED_VERT"), (nint)_conn.Atom("_NET_WM_STATE_MAXIMIZED_HORZ"), 2);
    }

    public bool IsMaximized(nuint window)
    {
        var states = _conn.GetWindowArrayProperty(window, "_NET_WM_STATE", Xlib.XA_ATOM);
        return states.Contains(_conn.Atom("_NET_WM_STATE_MAXIMIZED_VERT")) && states.Contains(_conn.Atom("_NET_WM_STATE_MAXIMIZED_HORZ"));
    }

    public bool IsFullScreen(nuint window) =>
        _conn.GetWindowArrayProperty(window, "_NET_WM_STATE", Xlib.XA_ATOM).Contains(_conn.Atom("_NET_WM_STATE_FULLSCREEN"));

    public void SetFullScreen(nuint window, bool isFullScreen)
    {
        if (window != 0) _conn.SendClientMessage(window, "_NET_WM_STATE", isFullScreen ? 1 : 0, (nint)_conn.Atom("_NET_WM_STATE_FULLSCREEN"), 0, 2);
    }

    /// <summary>Moves and resizes a window, so that what the user sees of it, title bar and all, fills <paramref name="frame"/>.</summary>
    public void MoveResize(nuint window, RectD frame)
    {
        if (window == 0) return;
        SetMaximized(window, false);
        // The size asked for is that of the program's own part. The title bar of the window manager is not in it, and a shadow that the program draws itself is.
        if (_conn.GetWindowRootRect(window) is { } own && _conn.GetWindowFrameRect(window) is { } seen)
            frame = new RectD(frame.X - Math.Max(0, seen.X - own.X), frame.Y - Math.Max(0, seen.Y - own.Y), frame.Width - (seen.Width - own.Width), frame.Height - (seen.Height - own.Height));
        // flags: x, y, width, height present (bits 8-11), gravity NorthWest (1), source indication pager (2 << 12).
        nint flags = 1 | (1 << 8) | (1 << 9) | (1 << 10) | (1 << 11) | (2 << 12);
        _conn.SendClientMessage(window, "_NET_MOVERESIZE_WINDOW", flags,
            (nint)Math.Round(frame.X), (nint)Math.Round(frame.Y), (nint)Math.Round(frame.Width), (nint)Math.Round(frame.Height));
    }

    /// <summary>Usable desktop area (excludes panels and docks) for the current desktop.</summary>
    public RectD? WorkArea()
    {
        var area = _conn.GetWindowArrayProperty(_conn.Root, "_NET_WORKAREA", Xlib.XA_CARDINAL);
        if (area.Length < 4) return null;
        var current = _conn.GetWindowCardinal(_conn.Root, "_NET_CURRENT_DESKTOP", Xlib.XA_CARDINAL) ?? 0;
        int idx = (int)Math.Min(current, (nuint)(area.Length / 4 - 1)) * 4;
        return new RectD((long)area[idx], (long)area[idx + 1], (long)area[idx + 2], (long)area[idx + 3]);
    }

    public string? WindowManagerName()
    {
        var check = _conn.GetWindowCardinal(_conn.Root, "_NET_SUPPORTING_WM_CHECK", Xlib.XA_WINDOW);
        return check is { } w && w != 0 ? _conn.GetWindowString(w, "_NET_WM_NAME", utf8: true) : null;
    }

    public void Dispose() => _conn.Dispose();
}
