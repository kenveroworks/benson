using System.Runtime.InteropServices;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Linux.Platform.Input;

namespace Benson.Linux.Platform.X11;

/// <summary>
/// Watches global input on X11. XInput2 raw events arrive at the root window for every app, so Benson
/// sees keys and mouse movement without grabbing them. Raw events from the XTEST devices are Benson's
/// own synthetic input and are ignored. Shortcuts are grabbed with XGrabKey so they reach only Benson.
/// </summary>
internal sealed unsafe class X11InputMonitor : IInputMonitor
{
    private readonly object _lifecycle = new();
    private X11Connection? _conn;
    private Thread? _thread;
    private volatile bool _running;
    private int _xiOpcode = -1;
    private int _clipboardEvent = -1;
    private long _clipboardChanges;
    private readonly HashSet<int> _xtestDevices = new();
    private readonly Dictionary<byte, MonitorKey> _keycodeRoles = new();
    private List<HotkeyBinding> _bindings = new();
    /// <summary>Replaced as a whole when the shortcuts change, because the thread that hears the keys reads them.</summary>
    private volatile IReadOnlyList<(int Keycode, uint Mods, HotkeyBinding Binding)> _grabbed = [];
    private volatile IReadOnlyList<HotkeyBinding> _passive = [];
    private readonly HeldKey _shortcutKey = new();
    private readonly HashSet<int> _downKeycodes = new();
    private int _wakePipeRead = -1;
    private int _wakePipeWrite = -1;

    public string Name => "X11 (XInput2)";
    public bool SeesGlobalInput => true;
    public bool ReportPointerMotion { get; set; }

    public event Action<MonitorKey, bool>? KeyChanged;
    public event Action<PointD>? HumanPointerMoved;
    public event Action<PointD>? HumanButtonPressed;
    public event Action? HumanWheelTurned;
    private long _lastInputAt;
    public long LastInputAt => Volatile.Read(ref _lastInputAt);
    public long? ClipboardChanges => _running && _clipboardEvent >= 0 ? Volatile.Read(ref _clipboardChanges) : null;
    public event Action<ShortcutUse>? HotkeyPressed;
    private volatile HandTeller? _hands;
    public bool WatchHands(Action<HandMove>? tell)
    {
        _hands = tell is null ? null : new HandTeller(tell);
        return true;
    }

    public void Start()
    {
        lock (_lifecycle)
        {
            if (_running) return;
            _conn = X11Connection.TryOpen();
            if (_conn is null) return;
            if (!InitXInput2(_conn))
            {
                _conn.Dispose();
                _conn = null;
                return;
            }
            WatchClipboard(_conn);
            LoadKeycodeRoles(_conn);
            ApplyGrabsLocked();
            CreateWakePipe();
            _running = true;
            _thread = new Thread(EventLoop) { Name = "Benson.X11Input", IsBackground = true };
            _thread.Start();
        }
    }

    public void Stop()
    {
        Thread? t;
        lock (_lifecycle)
        {
            if (!_running) return;
            _running = false;
            t = _thread;
            _thread = null;
            Wake();
        }
        bool exited = t is null || t == Thread.CurrentThread || t.Join(1500);
        lock (_lifecycle)
        {
            if (_conn is not null)
            {
                UngrabAllLocked(_conn);
                // Closing the display under a thread that still uses it would crash; leave it to process exit then.
                if (exited) _conn.Dispose();
                _conn = null;
            }
            if (exited) ClosePipe();
        }
    }

    public IReadOnlyList<ShortcutUse> SetHotkeys(IReadOnlyList<HotkeyBinding> bindings)
    {
        lock (_lifecycle)
        {
            _bindings = bindings.ToList();
            if (_conn is null) return Array.Empty<ShortcutUse>();
            return ApplyGrabsLocked();
        }
    }

    /// <summary>What Benson has already stays grabbed, so changing one shortcut never loses a press of another.</summary>
    private List<ShortcutUse> ApplyGrabsLocked()
    {
        var refused = new List<ShortcutUse>();
        if (_conn is null) return refused;
        lock (_conn.Sync)
        {
            foreach (var (code, mods, _) in _grabbed.Where(g => !_bindings.Contains(g.Binding)))
                Xlib.XUngrabKey(_conn.Display, code, mods, _conn.Root);
        }
        var grabbed = _grabbed.Where(g => _bindings.Contains(g.Binding)).ToList();
        var passive = new List<HotkeyBinding>();
        foreach (var b in _bindings.Except(grabbed.Select(g => g.Binding)))
        {
            byte keycode;
            lock (_conn.Sync) keycode = Xlib.XKeysymToKeycode(_conn.Display, b.Keysym);
            if (keycode == 0) { refused.Add(b.Use); continue; }
            uint mods = (b.Ctrl ? Xlib.ControlMask : 0) | (b.Alt ? Xlib.Mod1Mask : 0) | (b.Shift ? Xlib.ShiftMask : 0) | (b.Super ? Xlib.Mod4Mask : 0);
            bool failed = false;
            var added = new List<(int, uint, HotkeyBinding)>();
            // Grab with every combination of NumLock and CapsLock so the shortcut works whatever their state.
            foreach (uint extra in new uint[] { 0, Xlib.LockMask, Xlib.Mod2Mask, Xlib.LockMask | Xlib.Mod2Mask })
            {
                uint m = mods | extra;
                int err = _conn.CheckedCall(() => Xlib.XGrabKey(_conn.Display, keycode, m, _conn.Root, 1, Xlib.GrabModeAsync, Xlib.GrabModeAsync));
                if (err != 0) { failed = true; break; }
                added.Add((keycode, m, b));
            }
            if (failed)
            {
                foreach (var (code, m, _) in added)
                    lock (_conn.Sync) Xlib.XUngrabKey(_conn.Display, code, m, _conn.Root);
                // Another app owns the shortcut. Watch for it passively so it still works (both apps will see it).
                passive.Add(b);
                refused.Add(b.Use);
            }
            else
            {
                grabbed.AddRange(added);
            }
        }
        (_grabbed, _passive) = (grabbed, passive);
        lock (_conn.Sync)
        {
            Xlib.XSelectInput(_conn.Display, _conn.Root, (nint)Xlib.KeyPressMask);
            Xlib.XFlush(_conn.Display);
        }
        return refused;
    }

    private void UngrabAllLocked(X11Connection conn)
    {
        lock (conn.Sync)
        {
            foreach (var (code, mods, _) in _grabbed)
                Xlib.XUngrabKey(conn.Display, code, mods, conn.Root);
            Xlib.XFlush(conn.Display);
        }
        _grabbed = [];
    }

    private bool InitXInput2(X11Connection conn)
    {
        lock (conn.Sync)
        {
            if (Xlib.XQueryExtension(conn.Display, "XInputExtension", out int opcode, out _, out _) == 0) return false;
            int major = 2, minor = 2;
            try
            {
                if (Xlib.XIQueryVersion(conn.Display, ref major, ref minor) != Xlib.Success) return false;
            }
            catch (DllNotFoundException) { return false; }
            _xiOpcode = opcode;

            IntPtr devices = Xlib.XIQueryDevice(conn.Display, Xlib.XIAllDevices, out int n);
            if (devices != IntPtr.Zero)
            {
                var arr = (Xlib.XIDeviceInfo*)devices;
                for (int i = 0; i < n; i++)
                {
                    string name = Marshal.PtrToStringUTF8(arr[i].name) ?? string.Empty;
                    if (name.Contains("XTEST", StringComparison.OrdinalIgnoreCase))
                        _xtestDevices.Add(arr[i].deviceid);
                }
                Xlib.XIFreeDeviceInfo(devices);
            }

            byte* mask = stackalloc byte[4];
            for (int i = 0; i < 4; i++) mask[i] = 0;
            SetBit(mask, Xlib.XI_RawKeyPress);
            SetBit(mask, Xlib.XI_RawKeyRelease);
            SetBit(mask, Xlib.XI_RawButtonPress);
            SetBit(mask, Xlib.XI_RawButtonRelease);
            SetBit(mask, Xlib.XI_RawMotion);
            var em = new Xlib.XIEventMask { deviceid = Xlib.XIAllMasterDevices, mask_len = 4, mask = mask };
            Xlib.XISelectEvents(conn.Display, conn.Root, &em, 1);
            Xlib.XFlush(conn.Display);
        }
        return true;
    }

    /// <summary>X11 tells when an app takes the clipboard, also when it had it already.</summary>
    private void WatchClipboard(X11Connection conn)
    {
        try
        {
            lock (conn.Sync)
            {
                if (Xlib.XFixesQueryExtension(conn.Display, out int first, out _) == 0) return;
                Xlib.XFixesSelectSelectionInput(conn.Display, conn.Root, Xlib.XInternAtom(conn.Display, "CLIPBOARD", 0), Xlib.XFixesSetSelectionOwnerNotifyMask);
                Xlib.XFlush(conn.Display);
                _clipboardEvent = first;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    private static void SetBit(byte* mask, int ev) => mask[ev >> 3] |= (byte)(1 << (ev & 7));

    private void LoadKeycodeRoles(X11Connection conn)
    {
        (uint Sym, MonitorKey Role)[] roles =
        [
            (KeySyms.Escape, MonitorKey.Escape),
            (KeySyms.ControlL, MonitorKey.ControlLeft),
            (KeySyms.ControlR, MonitorKey.ControlRight),
            (KeySyms.AltL, MonitorKey.AltLeft),
            (KeySyms.AltR, MonitorKey.AltRight),
            (KeySyms.IsoLevel3Shift, MonitorKey.AltRight),
            (KeySyms.ShiftL, MonitorKey.ShiftLeft),
            (0xffe2, MonitorKey.ShiftRight),
            (KeySyms.SuperL, MonitorKey.SuperLeft),
            (0xffec, MonitorKey.SuperRight),
            (KeySyms.F13, MonitorKey.F13),
            (0x1008FFB2, MonitorKey.F13) // XF86AudioMicMute is sent by some "Copilot"-style keys
        ];
        lock (conn.Sync)
        {
            foreach (var (sym, role) in roles)
            {
                byte code = Xlib.XKeysymToKeycode(conn.Display, sym);
                if (code != 0 && !_keycodeRoles.ContainsKey(code)) _keycodeRoles[code] = role;
            }
        }
    }

    private void EventLoop()
    {
        var conn = _conn;
        if (conn is null) return;
        int fd = Xlib.XConnectionNumber(conn.Display);
        while (_running)
        {
            bool hasEvent;
            lock (conn.Sync) hasEvent = Xlib.XPending(conn.Display) > 0;
            if (!hasEvent)
            {
                WaitReadable(fd, _wakePipeRead, 250);
                continue;
            }

            Xlib.XEvent ev;
            lock (conn.Sync) Xlib.XNextEvent(conn.Display, out ev);
            try
            {
                if (ev.type == Xlib.GenericEvent)
                    HandleGeneric(conn, ref ev);
                else if (ev.type == Xlib.KeyPress)
                    HandleGrabbedKey(conn, ref ev);
                else if (ev.type == _clipboardEvent)
                    Interlocked.Increment(ref _clipboardChanges);
            }
            catch
            {
            }
        }
    }

    private void HandleGrabbedKey(X11Connection conn, ref Xlib.XEvent ev)
    {
        Xlib.XKeyEvent key;
        fixed (Xlib.XEvent* p = &ev) key = *(Xlib.XKeyEvent*)p;
        uint mods = key.state & (Xlib.ControlMask | Xlib.Mod1Mask | Xlib.ShiftMask | Xlib.Mod4Mask);
        foreach (var (code, m, binding) in _grabbed)
        {
            if (code == (int)key.keycode && (m & (Xlib.ControlMask | Xlib.Mod1Mask | Xlib.ShiftMask | Xlib.Mod4Mask)) == mods)
            {
                // Held down, X sends it again and again.
                if (_shortcutKey.Repeats(code, Environment.TickCount64)) return;
                _shortcutKey.Down(code, Environment.TickCount64);
                Dispatch(() => HotkeyPressed?.Invoke(binding.Use));
                return;
            }
        }
    }

    private void HandleGeneric(X11Connection conn, ref Xlib.XEvent ev)
    {
        Xlib.XGenericEventCookie cookie;
        fixed (Xlib.XEvent* p = &ev) cookie = *(Xlib.XGenericEventCookie*)p;
        if (cookie.extension != _xiOpcode) return;

        bool got;
        lock (conn.Sync) got = Xlib.XGetEventData(conn.Display, ref cookie) != 0;
        if (!got) return;
        Volatile.Write(ref _lastInputAt, Environment.TickCount64);
        try
        {
            var raw = (Xlib.XIRawEvent*)cookie.data;
            bool synthetic = _xtestDevices.Contains(raw->sourceid);
            switch (cookie.evtype)
            {
                case Xlib.XI_RawKeyPress:
                case Xlib.XI_RawKeyRelease:
                {
                    bool down = cookie.evtype == Xlib.XI_RawKeyPress;
                    int code = raw->detail;
                    if (!down) _shortcutKey.Up(code);
                    if (synthetic) return;
                    if (down && !_downKeycodes.Add(code)) return; // auto-repeat
                    if (!down) _downKeycodes.Remove(code);
                    var role = _keycodeRoles.TryGetValue((byte)code, out var r) ? r : MonitorKey.Other;
                    Dispatch(() => KeyChanged?.Invoke(role, down));
                    if (down) CheckPassiveHotkeys(conn, code);
                    if (down && role is MonitorKey.Other or MonitorKey.Escape or MonitorKey.F13 && _hands is { } hands) TellKey(conn, hands, code);
                    break;
                }
                case Xlib.XI_RawButtonPress:
                {
                    if (synthetic) return;
                    int button = raw->detail;
                    if (button is 1 or 2 or 3)
                    {
                        var pt = conn.PointerPosition(out _);
                        if (button is 1 or 3) _hands?.Down(pt, button == 3, Environment.TickCount64);
                        Dispatch(() => HumanButtonPressed?.Invoke(pt));
                    }
                    // Four to seven are the wheel, turned up, down, left and right.
                    else if (button is >= 4 and <= 7)
                    {
                        HumanWheelTurned?.Invoke();
                        if (button is 4 or 5) _hands?.Wheel(button == 4 ? 1 : -1, Environment.TickCount64);
                    }
                    break;
                }
                case Xlib.XI_RawButtonRelease:
                {
                    if (!synthetic && raw->detail == 1) _hands?.Up(conn.PointerPosition(out _), Environment.TickCount64);
                    break;
                }
                case Xlib.XI_RawMotion:
                {
                    if (synthetic || !ReportPointerMotion) return;
                    var pt = conn.PointerPosition(out _);
                    HumanPointerMoved?.Invoke(pt);
                    break;
                }
            }
        }
        finally
        {
            lock (conn.Sync) Xlib.XFreeEventData(conn.Display, ref cookie);
        }
    }

    /// <summary>A key that a person pressed, without telling what it writes. Benson's own shortcuts are no part of a task.</summary>
    private void TellKey(X11Connection conn, HandTeller hands, int keycode)
    {
        var (ctrl, alt, shift, super) = HeldModifiers(out bool isThird);
        uint mods = (ctrl ? Xlib.ControlMask : 0) | (alt ? Xlib.Mod1Mask : 0) | (shift ? Xlib.ShiftMask : 0) | (super ? Xlib.Mod4Mask : 0);
        if (_grabbed.Any(g => g.Keycode == keycode && (g.Mods & (Xlib.ControlMask | Xlib.Mod1Mask | Xlib.ShiftMask | Xlib.Mod4Mask)) == mods)) return;
        nuint sym;
        lock (conn.Sync) sym = Xlib.XkbKeycodeToKeysym(conn.Display, (byte)keycode, 0, 0);
        conn.PointerPosition(out uint state);
        if (KeySyms.Meaning((uint)sym, (state & Xlib.Mod2Mask) != 0) is not { } key) return;
        List<string> command = [];
        if (ctrl) command.Add("ctrl");
        // On many keyboards the right Alt key writes the third sign of a key.
        if (alt && !(isThird && key.Writes)) command.Add("alt");
        if (super) command.Add("win");
        hands.Tell(HandMove.OfKey(key.Name, key.Writes, command, shift, Environment.TickCount64));
    }

    private (bool Ctrl, bool Alt, bool Shift, bool Super) HeldModifiers(out bool isRightAlt)
    {
        bool ctrl = false, shift = false, super = false, right = false, left = false;
        foreach (int code in _downKeycodes)
        {
            if (!_keycodeRoles.TryGetValue((byte)code, out var role)) continue;
            ctrl |= role is MonitorKey.ControlLeft or MonitorKey.ControlRight;
            left |= role is MonitorKey.AltLeft;
            right |= role is MonitorKey.AltRight;
            shift |= role is MonitorKey.ShiftLeft or MonitorKey.ShiftRight;
            super |= role is MonitorKey.SuperLeft or MonitorKey.SuperRight;
        }
        isRightAlt = right && !left;
        return (ctrl, left || right, shift, super);
    }

    private void CheckPassiveHotkeys(X11Connection conn, int keycode)
    {
        if (_passive.Count == 0) return;
        bool ctrl = false, alt = false, shift = false, super = false;
        foreach (int code in _downKeycodes)
        {
            if (!_keycodeRoles.TryGetValue((byte)code, out var role)) continue;
            switch (role)
            {
                case MonitorKey.ControlLeft or MonitorKey.ControlRight: ctrl = true; break;
                case MonitorKey.AltLeft or MonitorKey.AltRight: alt = true; break;
                case MonitorKey.ShiftLeft or MonitorKey.ShiftRight: shift = true; break;
                case MonitorKey.SuperLeft or MonitorKey.SuperRight: super = true; break;
            }
        }
        foreach (var b in _passive)
        {
            byte code;
            lock (conn.Sync) code = Xlib.XKeysymToKeycode(conn.Display, b.Keysym);
            if (code == keycode && b.Ctrl == ctrl && b.Alt == alt && b.Shift == shift && b.Super == super)
            {
                var id = b.Use;
                Dispatch(() => HotkeyPressed?.Invoke(id));
            }
        }
    }

    private static void Dispatch(Action a) =>
        ThreadPool.UnsafeQueueUserWorkItem(_ => { try { a(); } catch { } }, null);

    // ---- wake pipe so Stop() interrupts poll() promptly ----

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int fd;
        public short events;
        public short revents;
    }

    [DllImport("libc", SetLastError = true)] private static extern int poll(PollFd* fds, nuint nfds, int timeout);
    [DllImport("libc", SetLastError = true)] private static extern int pipe(int* fds);
    [DllImport("libc", SetLastError = true)] private static extern nint write(int fd, byte* buf, nuint count);
    [DllImport("libc", SetLastError = true)] private static extern nint read(int fd, byte* buf, nuint count);
    [DllImport("libc", SetLastError = true)] private static extern int close(int fd);

    private void CreateWakePipe()
    {
        int* fds = stackalloc int[2];
        if (pipe(fds) == 0)
        {
            _wakePipeRead = fds[0];
            _wakePipeWrite = fds[1];
        }
    }

    private void Wake()
    {
        if (_wakePipeWrite < 0) return;
        byte b = 1;
        _ = write(_wakePipeWrite, &b, 1);
    }

    private void ClosePipe()
    {
        if (_wakePipeRead >= 0) close(_wakePipeRead);
        if (_wakePipeWrite >= 0) close(_wakePipeWrite);
        _wakePipeRead = _wakePipeWrite = -1;
    }

    private static void WaitReadable(int xfd, int wakeFd, int timeoutMs)
    {
        PollFd* fds = stackalloc PollFd[2];
        fds[0] = new PollFd { fd = xfd, events = 1 };
        int n = 1;
        if (wakeFd >= 0)
        {
            fds[1] = new PollFd { fd = wakeFd, events = 1 };
            n = 2;
        }
        int rc = poll(fds, (nuint)n, timeoutMs);
        if (rc > 0 && n == 2 && (fds[1].revents & 1) != 0)
        {
            byte* buf = stackalloc byte[16];
            _ = read(wakeFd, buf, 16);
        }
    }

    public void Dispose() => Stop();
}
