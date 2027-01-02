using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Windows.Native;
using Forms = System.Windows.Forms;

namespace Benson.Windows.Hands;

/// <summary>
/// Win32 <c>SendInput</c> injector and low-level global keyboard/mouse hook monitor
/// (<c>WH_KEYBOARD_LL</c> / <c>WH_MOUSE_LL</c>) running on a dedicated high-priority STA message-pump
/// thread. Every injected event carries <see cref="Win32.ProcessSyntheticEventTag"/> so the hook
/// never reacts to Benson's own synthetic input.
/// </summary>
public sealed class WindowsInputInjector : IInputInjector
{
    private const long MaxClipboardSnapshotBytes = 16L * 1024 * 1024;
    private static readonly IntPtr SyntheticExtraInfo = Win32.ProcessSyntheticEventTag;
    private static readonly int InputSize = Marshal.SizeOf<Win32.INPUT>();

    private static readonly HashSet<string> UnsupportedOrDelayedClipboardFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        Forms.DataFormats.Bitmap,
        Forms.DataFormats.EnhancedMetafile,
        Forms.DataFormats.MetafilePict,
        Forms.DataFormats.Palette,
        Forms.DataFormats.Tiff,
        Forms.DataFormats.WaveAudio,
        Forms.DataFormats.Dib,
        "Format17",
        "OwnerDisplay",
        "FileContents",
        "FileGroupDescriptor",
        "FileGroupDescriptorW",
        "Embedded Object",
        "Embed Source",
        "Link Source",
        "ObjectLink",
        "Native",
        "Biff12",
        "Biff8",
        "Biff5",
        "XML Spreadsheet"
    };

    private static readonly ushort[] AllModifierVks =
    [
        Win32.VK_LSHIFT, Win32.VK_RSHIFT,
        Win32.VK_LCONTROL, Win32.VK_RCONTROL,
        Win32.VK_LMENU, Win32.VK_RMENU,
        Win32.VK_LWIN, Win32.VK_RWIN
    ];

    private readonly object _stateLock = new();
    private readonly object _lifecycleLock = new();
    private readonly BorrowedPointer _borrowed;
    private volatile Func<bool> _secureInputProvider = static () => false;

    /// <summary>Changed only under the lock. Every movement of the mouse, in any app, waits for the hook that reads it.</summary>
    private volatile bool _isAgentActing;
    private ulong _actingGeneration;
    private PointD? _lastSyntheticPoint;
    private long _lastSyntheticTickMs;
    private long _lastEscapeTickMs;

    private Dictionary<ShortcutUse, (ushort Vk, KeyModifiers Modifiers)> _shortcuts = new()
    {
        [ShortcutUse.Talk] = (Win32.VK_SPACE, KeyModifiers.Alt),
        [ShortcutUse.Stop] = (Win32.VK_ESCAPE, KeyModifiers.Alt)
    };
    private bool _isMuteKeyActive;
    private readonly HeldKey _shortcutKey = new();
    /// <summary>Gets the keys while the user chooses some in Settings.</summary>
    private Action<KeyCombo>? _choosing;
    /// <summary>The key that was pressed while choosing. It does nothing until it is up, or the new shortcut would go off at once.</summary>
    private ushort _heldFromChoosing;
    private PushToTalkTrigger _pttTrigger = PushToTalkTrigger.Off;
    private bool _pttIsDown;
    private bool _rightCtrlHeld;
    private bool _rightAltHeld;
    private bool _f13Held;

    // Strong references prevent GC collection while hooks are installed.
    private Win32.LowLevelProc? _kbdProc;
    private Win32.LowLevelProc? _mouseProc;
    private IntPtr _kbdHook;
    private IntPtr _mouseHook;
    private uint _hookThreadId;
    private Thread? _hookThread;
    private bool _isStartingHook;
    private bool _disposed;

    public event Action? DoubleEscapeAbort;
    public event Action<ShortcutUse>? ShortcutPressed;
    public event Action? HumanMouseOverride;
    public event Action<PointD>? CursorGlideFrame;
    public event Action? PushToTalkDown;
    public event Action? PushToTalkUp;
    public event Action<PointD>? UserClickObserved;

    private volatile HandTeller? _hands;
    public bool SeesHands => true;
    public void WatchHands(Action<HandMove>? tell) => _hands = tell is null ? null : new HandTeller(tell);

    private long _lastHumanInputAt;
    public long LastHumanInputAt => Volatile.Read(ref _lastHumanInputAt);
    private long _lastHumanScrollAt;
    public long LastHumanScrollAt => Volatile.Read(ref _lastHumanScrollAt);
    public long LastInputAt
    {
        get
        {
            var info = new Win32.LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<Win32.LASTINPUTINFO>() };
            // Windows counts it in 32 bits, which start over after 49 days.
            return Win32.GetLastInputInfo(ref info) ? Environment.TickCount64 - unchecked((uint)Environment.TickCount - info.dwTime) : Math.Max(LastHumanInputAt, LastHumanScrollAt);
        }
    }
    /// <summary>Whole parts of the wheel at 100 pixels a click, so that nothing is lost by rounding.</summary>
    public int SmallestScrollPixels => 5;

    public WindowsInputInjector()
    {
        // Where a window gets the keyboard as soon as the pointer is over it, going back would send the next keys there.
        _borrowed = new BorrowedPointer(
            static () => !Win32.KeyboardFollowsPointer() && Win32.GetCursorPos(out var pt) ? new PointD(pt.X, pt.Y) : null,
            MoveMouseImmediate);
    }

    public void SetSecureInputProvider(Func<bool> provider)
    {
        _secureInputProvider = provider ?? (static () => false);
    }

    private bool IsSecureInputActive()
    {
        try { return _secureInputProvider(); }
        catch { return true; }
    }

    public bool IsCurrentlyActing
    {
        get
        {
            lock (_stateLock) return _isAgentActing;
        }
    }

    public ulong BeginAgentActing()
    {
        lock (_stateLock)
        {
            _actingGeneration++;
            _isAgentActing = true;
            return _actingGeneration;
        }
    }

    public void EndAgentActing(ulong token)
    {
        lock (_stateLock)
        {
            if (_actingGeneration != token) return;
            _isAgentActing = false;
            _lastSyntheticPoint = null;
        }
    }

    public void SetAgentActing(bool acting)
    {
        lock (_stateLock)
        {
            _actingGeneration++;
            _isAgentActing = acting;
            if (!acting) _lastSyntheticPoint = null;
        }
    }

    public void UpdateHotkeys(IReadOnlyDictionary<ShortcutUse, KeyCombo> shortcuts, PushToTalkTrigger pushToTalk)
    {
        bool emitPttUp = false;
        lock (_stateLock)
        {
            _shortcuts = [];
            foreach (var (use, combo) in shortcuts)
                if (use != ShortcutUse.PushToTalk && KeysOf(combo) is { } keys) _shortcuts[use] = keys;
            _pttTrigger = pushToTalk;
            if (pushToTalk == PushToTalkTrigger.Off && _pttIsDown)
            {
                _pttIsDown = false;
                _rightCtrlHeld = false;
                _rightAltHeld = false;
                _f13Held = false;
                emitPttUp = true;
            }
        }
        if (emitPttUp) DispatchEvent(PushToTalkUp);
    }

    public void SetMuteKeyActive(bool active)
    {
        lock (_stateLock) _isMuteKeyActive = active;
    }

    public bool ChooseKeys(Action<KeyCombo>? pressed)
    {
        lock (_lifecycleLock)
        {
            // Without the hook no key comes here.
            if (pressed is not null && _kbdHook == IntPtr.Zero) return false;
        }
        lock (_stateLock) _choosing = pressed;
        return pressed is not null;
    }

    public bool IsFree(KeyCombo keys)
    {
        if (KeysOf(keys) is not { } wanted) return false;
        uint modifiers = (wanted.Modifiers.HasFlag(KeyModifiers.Alt) ? Win32.MOD_ALT : 0) | (wanted.Modifiers.HasFlag(KeyModifiers.Ctrl) ? Win32.MOD_CONTROL : 0) |
                         (wanted.Modifiers.HasFlag(KeyModifiers.Shift) ? Win32.MOD_SHIFT : 0) | (wanted.Modifiers.HasFlag(KeyModifiers.Win) ? Win32.MOD_WIN : 0);
        const int Id = 0x4A56;
        if (!Win32.RegisterHotKey(IntPtr.Zero, Id, modifiers, wanted.Vk)) return false;
        Win32.UnregisterHotKey(IntPtr.Zero, Id);
        return true;
    }

    private static (ushort Vk, KeyModifiers Modifiers)? KeysOf(KeyCombo? combo)
    {
        if (combo is null) return null;
        ushort vk = 0;
        // Letters and digits have a code of their own. Any other character is wherever this keyboard has it.
        if (combo.Key.Length == 1 && !char.IsAsciiLetterOrDigit(combo.Key[0]))
        {
            short scan = Win32.VkKeyScanExW(char.ToLowerInvariant(combo.Key[0]), Win32.GetKeyboardLayout(0));
            if (scan != -1) vk = (ushort)(scan & 0xFF);
        }
        if (vk == 0 && !TryMapVirtualKey(combo.Key, out vk, out _)) return null;
        return (vk, combo.Modifiers);
    }

    /// <summary>The name of a key, as <see cref="KeyCombo"/> has it. Null for the number pad and for keys that are only held.</summary>
    private static string? NameOf(ushort vk)
    {
        if (vk is >= 'A' and <= 'Z' or >= '0' and <= '9') return ((char)vk).ToString();
        if (vk is >= Win32.VK_F1 and <= Win32.VK_F24) return $"F{vk - Win32.VK_F1 + 1}";
        switch (vk)
        {
            case Win32.VK_SPACE: return "Space";
            case Win32.VK_RETURN: return "Enter";
            case Win32.VK_TAB: return "Tab";
            case Win32.VK_ESCAPE: return "Esc";
            case Win32.VK_BACK: return "Backspace";
            case Win32.VK_DELETE: return "Delete";
            case Win32.VK_INSERT: return "Insert";
            case Win32.VK_HOME: return "Home";
            case Win32.VK_END: return "End";
            case Win32.VK_PRIOR: return "PageUp";
            case Win32.VK_NEXT: return "PageDown";
            case Win32.VK_LEFT: return "Left";
            case Win32.VK_RIGHT: return "Right";
            case Win32.VK_UP: return "Up";
            case Win32.VK_DOWN: return "Down";
            case >= 0x60 and <= 0x6F: return null;
        }
        uint typed = Win32.MapVirtualKeyW(vk, Win32.MAPVK_VK_TO_CHAR) & 0xFFFF;
        return typed > ' ' ? ((char)typed).ToString() : null;
    }

    private static bool IsModifierKey(ushort vk) =>
        vk is Win32.VK_SHIFT or Win32.VK_CONTROL or Win32.VK_MENU or Win32.VK_LWIN or Win32.VK_RWIN or >= Win32.VK_LSHIFT and <= Win32.VK_RMENU or Win32.VK_CAPITAL;

    /// <summary>
    /// While the user chooses keys in Settings they come here before Windows or an app can take them. True when nobody else gets this one.
    /// </summary>
    private bool TakeForChoosing(ushort vk, bool isDown, KeyModifiers held)
    {
        Action<KeyCombo>? pressed;
        lock (_stateLock)
        {
            if (!isDown)
            {
                if (_heldFromChoosing == vk) _heldFromChoosing = 0;
                return false;
            }
            if (_heldFromChoosing == vk) return true;
            pressed = _choosing;
            if (pressed is null || IsModifierKey(vk)) return false;
            _heldFromChoosing = vk;
            // The first Esc ends the choosing, and twice still stops Benson.
            if (vk == Win32.VK_ESCAPE) _lastEscapeTickMs = Environment.TickCount64;
        }
        if (KeyCombo.Of(held, NameOf(vk)) is { } keys) DispatchEvent(() => pressed(keys));
        return true;
    }

    public void StartHardwareMonitor()
    {
        lock (_lifecycleLock)
        {
            if (_disposed || _isStartingHook || _hookThread is not null) return;
            _isStartingHook = true;
            _kbdProc = KeyboardHookCallback;
            _mouseProc = MouseHookCallback;

            var thread = new Thread(RunHookLoop)
            {
                Name = "Benson.InputHook",
                IsBackground = true,
                Priority = ThreadPriority.Highest
            };
            thread.SetApartmentState(ApartmentState.STA);
            _hookThread = thread;
            thread.Start();
        }
    }

    public void StopHardwareMonitor()
    {
        uint tid;
        Thread? thread;
        lock (_lifecycleLock)
        {
            tid = _hookThreadId;
            thread = _hookThread;
            _hookThreadId = 0;
            _hookThread = null;
            _isStartingHook = false;
        }

        if (tid != 0)
        {
            Win32.PostThreadMessage(tid, Win32.WM_QUIT, UIntPtr.Zero, IntPtr.Zero);
        }
        if (thread is not null && thread.IsAlive && thread != Thread.CurrentThread)
        {
            try { thread.Join(500); } catch { }
        }
    }

    public PointD CurrentMouseLocation()
    {
        return Win32.GetCursorPos(out var pt) ? new PointD(pt.X, pt.Y) : PointD.Zero;
    }

    public async Task GlideMouseAsync(PointD target, CancellationToken ct = default)
    {
        await GlideMouseInternalAsync(target, maxDurationMs: 38, ct).ConfigureAwait(false);
    }

    public async Task ClickAsync(PointD point, bool rightClick = false, bool doubleClick = false, CancellationToken ct = default)
    {
        _borrowed.Take();
        try
        {
            await GlideMouseInternalAsync(point, maxDurationMs: 38, ct).ConfigureAwait(false);
            await Task.Delay(6, ct).ConfigureAwait(false);
            await PerformClickBurstAsync(point, rightClick, doubleClick, ct).ConfigureAwait(false);
        }
        finally { _borrowed.GiveBackSoon(point); }
    }

    public async Task ClickPreservingCursorAsync(PointD point, bool rightClick = false, bool doubleClick = false, CancellationToken ct = default)
    {
        PointD saved = CurrentMouseLocation();
        EmitGlideFrame(point);
        MoveMouseImmediate(point);
        await Task.Delay(6, ct).ConfigureAwait(false);
        await PerformClickBurstAsync(point, rightClick, doubleClick, ct).ConfigureAwait(false);
        await Task.Delay(25, ct).ConfigureAwait(false);
        MoveMouseImmediate(saved);
    }

    public async Task HoverAsync(PointD point, bool preserveCursor = false, CancellationToken ct = default)
    {
        if (preserveCursor)
        {
            PointD saved = CurrentMouseLocation();
            EmitGlideFrame(point);
            MoveMouseImmediate(point);
            await Task.Delay(140, ct).ConfigureAwait(false);
            MoveMouseImmediate(saved);
            return;
        }

        // It stays there, for what only shows under it. The next click takes it home.
        _borrowed.Take();
        await GlideMouseInternalAsync(point, maxDurationMs: 38, ct).ConfigureAwait(false);
        _borrowed.Leave(point, stays: true);
    }

    public void ScreenIsAtRest(bool broughtMore = false) => _borrowed.ScreenIsAtRest(broughtMore);

    public async Task DragAsync(PointD start, PointD end, bool preserveCursor = false, CancellationToken ct = default)
    {
        PointD saved = preserveCursor ? CurrentMouseLocation() : PointD.Zero;
        if (preserveCursor)
        {
            EmitGlideFrame(start);
            MoveMouseImmediate(start);
            await Task.Delay(14, ct).ConfigureAwait(false);
        }
        else
        {
            _borrowed.Take();
            await GlideMouseInternalAsync(start, maxDurationMs: 80, ct).ConfigureAwait(false);
            await Task.Delay(18, ct).ConfigureAwait(false);
        }
        LetGoOfHeldKeys();

        PointD lastPoint = start;
        bool leftDown = false;
        try
        {
            RecordSyntheticPoint(start);
            SendMouseButton(start, Win32.MOUSEEVENTF_LEFTDOWN);
            leftDown = true;
            await Task.Delay(45, ct).ConfigureAwait(false);

            const int steps = 14;
            for (int i = 1; i <= steps; i++)
            {
                ct.ThrowIfCancellationRequested();
                double t = (double)i / steps;
                var p = new PointD(start.X + (end.X - start.X) * t, start.Y + (end.Y - start.Y) * t);
                lastPoint = p;
                MoveMouseImmediate(p);
                EmitGlideFrame(p);
                await Task.Delay(12, ct).ConfigureAwait(false);
            }

            lastPoint = end;
            await Task.Delay(35, ct).ConfigureAwait(false);
            RecordSyntheticPoint(end);
            SendMouseButton(end, Win32.MOUSEEVENTF_LEFTUP);
            leftDown = false;
        }
        finally
        {
            if (leftDown)
            {
                try
                {
                    RecordSyntheticPoint(lastPoint);
                    SendMouseButton(lastPoint, Win32.MOUSEEVENTF_LEFTUP);
                }
                catch { }
            }
            if (!preserveCursor) _borrowed.GiveBackSoon(lastPoint);
        }

        if (preserveCursor)
        {
            await Task.Delay(25, ct).ConfigureAwait(false);
            MoveMouseImmediate(saved);
        }
    }

    public void Scroll(int dx, int dy, PointD? at = null, bool preserveCursor = false)
    {
        PointD saved = PointD.Zero;
        bool moved = false;
        if (at is { } pt)
        {
            if (preserveCursor)
            {
                saved = CurrentMouseLocation();
                EmitGlideFrame(pt);
                moved = true;
            }
            else _borrowed.Take();
            MoveMouseImmediate(pt);
            Thread.Sleep(8);
        }

        if (dy != 0)
        {
            int wheelDelta = Math.Sign(dy) * Math.Max(Win32.WHEEL_DELTA, Math.Abs(dy) * 40);
            SendWheel(Win32.MOUSEEVENTF_WHEEL, wheelDelta);
        }
        if (dx != 0)
        {
            int wheelDelta = Math.Sign(dx) * Math.Max(Win32.WHEEL_DELTA, Math.Abs(dx) * 40);
            SendWheel(Win32.MOUSEEVENTF_HWHEEL, wheelDelta);
        }

        if (moved && preserveCursor)
        {
            Thread.Sleep(15);
            MoveMouseImmediate(saved);
        }
        else if (at is { } left) _borrowed.GiveBackSoon(left);
    }

    public Task ScrollSmoothAsync(int dxPixels, int dyPixels, int steps, PointD? at = null, CancellationToken ct = default) =>
        ScrollSmoothAsync(dxPixels, dyPixels, steps, at, preserveCursor: false, ct);

    public async Task ScrollSmoothAsync(int dxPixels, int dyPixels, int steps, PointD? at, bool preserveCursor, CancellationToken ct = default)
    {
        PointD saved = PointD.Zero;
        bool moved = false;
        if (at is { } pt)
        {
            if (preserveCursor)
            {
                saved = CurrentMouseLocation();
                moved = true;
            }
            else _borrowed.Take();
            MoveMouseImmediate(pt);
            try
            {
                await Task.Delay(6, ct).ConfigureAwait(false);
            }
            catch
            {
                if (moved && preserveCursor) MoveMouseImmediate(saved);
                throw;
            }
        }

        int count = Math.Max(1, steps);
        double denom = count * (count + 1) / 2.0;

        // Chrome/Edge map 1 WHEEL_DELTA (120) to ~100 px.
        int totalWheelX = (int)Math.Round(dxPixels * (Win32.WHEEL_DELTA / 100.0));
        int totalWheelY = (int)Math.Round(dyPixels * (Win32.WHEEL_DELTA / 100.0));
        int remX = totalWheelX;
        int remY = totalWheelY;

        try
        {
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                double weight = (count - i) / denom;
                int chunkX = i == count - 1 ? remX : (int)Math.Round(totalWheelX * weight);
                int chunkY = i == count - 1 ? remY : (int)Math.Round(totalWheelY * weight);
                remX -= chunkX;
                remY -= chunkY;

                if (chunkY != 0) SendWheel(Win32.MOUSEEVENTF_WHEEL, chunkY);
                if (chunkX != 0) SendWheel(Win32.MOUSEEVENTF_HWHEEL, chunkX);
                if (i < count - 1) await Task.Delay(11, ct).ConfigureAwait(false);
            }
            if (moved && preserveCursor)
            {
                await Task.Delay(15, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            if (moved && preserveCursor)
            {
                MoveMouseImmediate(saved);
            }
            else if (at is { } left) _borrowed.GiveBackSoon(left);
        }
    }

    public static bool ShouldRemapNewlineToShiftEnter(
        string? appName,
        string? processName,
        string? windowTitle,
        string? browserUrl = "") =>
        ChatNewlinePolicy.ShouldRemapNewlineToShiftEnter(appName, processName, windowTitle, browserUrl);

    private static bool IsForegroundChatContext()
    {
        try
        {
            IntPtr fg = Win32.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            var (_, procName, appName) = WindowsAccessibilityEngine.ResolveEffectiveWindowProcess(fg);
            string title = Win32.ReadWindowText(fg);
            return ShouldRemapNewlineToShiftEnter(appName, procName, title);
        }
        catch
        {
            return false;
        }
    }

    public async Task TypeTextAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (IsSecureInputActive()) return;
        LetGoOfHeldKeys();

        bool hasNewline = text.IndexOfAny(['\n', '\r']) >= 0;
        bool remapNewlines = hasNewline && IsForegroundChatContext();

        if (!remapNewlines &&
            text.Length > 24 &&
            !text.Contains('\0') &&
            !PrivacyRedactor.ContainsSecret(text) &&
            await PastePreservingClipboardAsync(text, ct).ConfigureAwait(false))
        {
            return;
        }

        if (IsSecureInputActive()) return;
        await TypeUnicodeTextAsync(text, remapNewlines, ct).ConfigureAwait(false);
    }

    public async Task TypeByKeysAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(text) || IsSecureInputActive()) return;
        LetGoOfHeldKeys();
        await TypeUnicodeTextAsync(text, remapNewlinesToShiftEnter: false, ct).ConfigureAwait(false);
    }

    public async Task PasteReplacingSelectionAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(text) || text.Contains('\0')) return;
        if (IsSecureInputActive()) return;
        LetGoOfHeldKeys();

        bool hasNewline = text.IndexOfAny(['\n', '\r']) >= 0;
        bool remapNewlines = hasNewline && IsForegroundChatContext();

        if (!remapNewlines &&
            !PrivacyRedactor.ContainsSecret(text) &&
            await PastePreservingClipboardAsync(text, ct).ConfigureAwait(false))
        {
            return;
        }

        if (IsSecureInputActive()) return;
        await TypeUnicodeTextAsync(text, remapNewlines, ct).ConfigureAwait(false);
    }

    public void PressKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        string token = key.Trim().ToLowerInvariant();
        if (token.Contains('+') && token.Length > 1)
        {
            PressHotkey([token]);
            return;
        }

        LetGoOfHeldKeys();
        if (TryMapVirtualKey(token, out ushort vk, out bool extended))
        {
            SendVirtualKey(vk, extended, keyUp: false);
            Thread.Sleep(10);
            SendVirtualKey(vk, extended, keyUp: true);
            return;
        }

        if (key.Length == 1)
        {
            short scan = Win32.VkKeyScanExW(key[0], Win32.GetKeyboardLayout(0));
            if (scan != -1)
            {
                ushort mappedVk = (ushort)(scan & 0xFF);
                int shiftState = (scan >> 8) & 0xFF;
                bool needShift = (shiftState & 1) != 0;
                if (needShift) SendVirtualKey(Win32.VK_LSHIFT, false, keyUp: false);
                SendVirtualKey(mappedVk, false, keyUp: false);
                Thread.Sleep(10);
                SendVirtualKey(mappedVk, false, keyUp: true);
                if (needShift) SendVirtualKey(Win32.VK_LSHIFT, false, keyUp: true);
            }
        }
    }

    public void PressHotkey(IReadOnlyList<string> keys)
    {
        if (keys is null || keys.Count == 0) return;
        var shortcuts = InputChordParser.Shortcuts(keys);
        for (int i = 0; i < shortcuts.Count; i++)
        {
            if (i > 0) Thread.Sleep(60);
            PressShortcut(shortcuts[i]);
        }
    }

    private void PressShortcut(List<string> tokens)
    {

        var mods = new List<(ushort Vk, bool Extended)>(4);
        var regulars = new List<(ushort Vk, bool Extended)>(2);
        var seenMods = new HashSet<ushort>();

        foreach (string token in tokens)
        {
            if (InputChordParser.IsModifier(token))
            {
                if (TryMapModifier(token, out ushort modVk, out bool modExt) && seenMods.Add(modVk))
                {
                    mods.Add((modVk, modExt));
                }
            }
            else if (TryMapVirtualKey(token, out ushort vk, out bool ext))
            {
                regulars.Add((vk, ext));
            }
        }

        LetGoOfHeldKeys();
        foreach (var (vk, ext) in mods)
        {
            SendVirtualKey(vk, ext, keyUp: false);
        }
        if (mods.Count > 0) Thread.Sleep(8);

        foreach (var (vk, ext) in regulars)
        {
            SendVirtualKey(vk, ext, keyUp: false);
            Thread.Sleep(10);
            SendVirtualKey(vk, ext, keyUp: true);
        }

        if (mods.Count > 0) Thread.Sleep(8);
        for (int i = mods.Count - 1; i >= 0; i--)
        {
            SendVirtualKey(mods[i].Vk, mods[i].Extended, keyUp: true);
        }
    }

    public void PostMediaKey(MediaKeyKind kind, int repeat = 1)
    {
        int count = Math.Clamp(repeat, 1, 10);
        if (kind is MediaKeyKind.BrightnessUp or MediaKeyKind.BrightnessDown)
        {
            AdjustBrightness(kind == MediaKeyKind.BrightnessUp ? count * 10 : -count * 10);
            return;
        }

        ushort vk = kind switch
        {
            MediaKeyKind.VolumeUp => Win32.VK_VOLUME_UP,
            MediaKeyKind.VolumeDown => Win32.VK_VOLUME_DOWN,
            MediaKeyKind.VolumeMute => Win32.VK_VOLUME_MUTE,
            MediaKeyKind.PlayPause => Win32.VK_MEDIA_PLAY_PAUSE,
            MediaKeyKind.NextTrack => Win32.VK_MEDIA_NEXT_TRACK,
            MediaKeyKind.PreviousTrack => Win32.VK_MEDIA_PREV_TRACK,
            _ => 0
        };
        if (vk == 0) return;

        for (int i = 0; i < count; i++)
        {
            SendVirtualKey(vk, extended: true, keyUp: false);
            Thread.Sleep(12);
            SendVirtualKey(vk, extended: true, keyUp: true);
            if (i < count - 1) Thread.Sleep(18);
        }
    }

    /// <summary>A Ctrl or Windows key that is still down would turn typed letters into shortcuts and clicks into other clicks.</summary>
    private void LetGoOfHeldKeys()
    {
        if (AllModifierVks.Any(vk => Win32.IsKeyDown(vk))) ReleaseAllModifiers();
    }

    public void ReleaseAllModifiers()
    {
        var inputs = new Win32.INPUT[AllModifierVks.Length];
        for (int i = 0; i < AllModifierVks.Length; i++)
        {
            ushort vk = AllModifierVks[i];
            bool ext = vk is Win32.VK_RCONTROL or Win32.VK_RMENU or Win32.VK_LWIN or Win32.VK_RWIN;
            inputs[i] = BuildKeyInput(vk, ext, keyUp: true);
        }
        _ = Win32.SendInput((uint)inputs.Length, inputs, InputSize);
    }

    private void RunHookLoop()
    {
        uint tid = Win32.GetCurrentThreadId();
        // Ensure this thread's message queue exists before publishing _hookThreadId so
        // StopHardwareMonitor's PostThreadMessage(WM_QUIT) cannot race ahead of queue creation.
        _ = Win32.PeekMessageW(out _, IntPtr.Zero, 0, 0, Win32.PM_NOREMOVE);
        IntPtr hMod = Win32.GetModuleHandleW(null);
        IntPtr kbd = _kbdProc is not null ? Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, _kbdProc, hMod, 0) : IntPtr.Zero;
        IntPtr mouse = _mouseProc is not null ? Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, _mouseProc, hMod, 0) : IntPtr.Zero;

        lock (_lifecycleLock)
        {
            if (_disposed || _hookThread != Thread.CurrentThread)
            {
                if (kbd != IntPtr.Zero) Win32.UnhookWindowsHookEx(kbd);
                if (mouse != IntPtr.Zero) Win32.UnhookWindowsHookEx(mouse);
                _isStartingHook = false;
                return;
            }
            _hookThreadId = tid;
            _kbdHook = kbd;
            _mouseHook = mouse;
            _isStartingHook = false;
        }

        try
        {
            if (kbd == IntPtr.Zero && mouse == IntPtr.Zero) return;
            while (Win32.GetMessage(out Win32.MSG msg, IntPtr.Zero, 0, 0) > 0)
            {
                Win32.TranslateMessage(ref msg);
                Win32.DispatchMessage(ref msg);
            }
        }
        finally
        {
            if (kbd != IntPtr.Zero) Win32.UnhookWindowsHookEx(kbd);
            if (mouse != IntPtr.Zero) Win32.UnhookWindowsHookEx(mouse);
            lock (_lifecycleLock)
            {
                if (_kbdHook == kbd) _kbdHook = IntPtr.Zero;
                if (_mouseHook == mouse) _mouseHook = IntPtr.Zero;
                if (_hookThreadId == tid) _hookThreadId = 0;
                if (_hookThread == Thread.CurrentThread) _hookThread = null;
            }
        }
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && lParam != IntPtr.Zero)
            {
                uint msg = unchecked((uint)wParam.ToInt64());
                if (msg == Win32.WM_MOUSEMOVE)
                {
                    // Nothing to do while Benson leaves the mouse alone, which is nearly always.
                    if (!_isAgentActing) return Win32.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
                    bool acting;
                    PointD? synthPt;
                    long synthAt;
                    lock (_stateLock)
                    {
                        acting = _isAgentActing;
                        synthPt = _lastSyntheticPoint;
                        synthAt = _lastSyntheticTickMs;
                    }

                    if (acting)
                    {
                        var info = Marshal.PtrToStructure<Win32.MSLLHOOKSTRUCT>(lParam);
                        if (info.dwExtraInfo != SyntheticExtraInfo)
                        {
                            long now = Environment.TickCount64;
                            if (now - synthAt > 35 && synthPt is { } sp)
                            {
                                double dist = double.Hypot(info.pt.X - sp.X, info.pt.Y - sp.Y);
                                if (dist > 65.0)
                                {
                                    lock (_stateLock) _isAgentActing = false;
                                    DispatchEvent(HumanMouseOverride);
                                }
                            }
                        }
                    }
                }
                else if (msg is Win32.WM_MOUSEWHEEL or Win32.WM_MOUSEHWHEEL)
                {
                    var turned = Marshal.PtrToStructure<Win32.MSLLHOOKSTRUCT>(lParam);
                    if (turned.dwExtraInfo != SyntheticExtraInfo)
                    {
                        Volatile.Write(ref _lastHumanScrollAt, Environment.TickCount64);
                        if (msg == Win32.WM_MOUSEWHEEL) _hands?.Wheel(TurnsOf(unchecked((short)(turned.mouseData >> 16))), Environment.TickCount64);
                    }
                }
                else if (msg is Win32.WM_LBUTTONDOWN or Win32.WM_RBUTTONDOWN or Win32.WM_MBUTTONDOWN or Win32.WM_XBUTTONDOWN)
                {
                    var info = Marshal.PtrToStructure<Win32.MSLLHOOKSTRUCT>(lParam);
                    if (info.dwExtraInfo != SyntheticExtraInfo)
                    {
                        Volatile.Write(ref _lastHumanInputAt, Environment.TickCount64);
                        var pt = new PointD(info.pt.X, info.pt.Y);
                        if (msg is Win32.WM_LBUTTONDOWN or Win32.WM_RBUTTONDOWN) _hands?.Down(pt, msg == Win32.WM_RBUTTONDOWN, Environment.TickCount64);
                        var handler = msg == Win32.WM_LBUTTONDOWN ? UserClickObserved : null;
                        if (handler is not null)
                        {
                            ThreadPool.UnsafeQueueUserWorkItem(_ =>
                            {
                                try { handler(pt); } catch { }
                            }, null);
                        }
                    }
                }
                else if (msg == Win32.WM_LBUTTONUP && _hands is { } hands)
                {
                    var info = Marshal.PtrToStructure<Win32.MSLLHOOKSTRUCT>(lParam);
                    if (info.dwExtraInfo != SyntheticExtraInfo) hands.Up(new PointD(info.pt.X, info.pt.Y), Environment.TickCount64);
                }
            }
        }
        catch
        {
        }

        return Win32.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private int _wheelRest;
    /// <summary>A touchpad turns the wheel in small parts.</summary>
    private int TurnsOf(int delta)
    {
        int all = Math.Sign(delta) == -Math.Sign(_wheelRest) ? delta : _wheelRest + delta;
        _wheelRest = all % 120;
        return all / 120;
    }

    /// <summary>A key that a person pressed, without telling what it writes.</summary>
    private static HandMove? HandKey(ushort vk, bool ctrl, bool alt, bool shift, bool win, bool isRightAlt, long time)
    {
        const ushort Packet = 0xE7;
        uint typed = Win32.MapVirtualKeyW(vk, Win32.MAPVK_VK_TO_CHAR) & 0x7FFFFFFF;
        bool writes = vk is Win32.VK_BACK or Win32.VK_DELETE or Packet || typed >= ' ';
        // The right Alt key writes the third sign of a key on many keyboards, and Windows holds Ctrl with it.
        bool isThird = isRightAlt && ctrl && writes;
        List<string> command = [];
        if (ctrl && !isThird) command.Add("ctrl");
        if (alt && !isThird) command.Add("alt");
        if (win) command.Add("win");
        string? name = vk switch
        {
            Win32.VK_RETURN => "enter", Win32.VK_TAB => "tab", Win32.VK_ESCAPE => "escape", Win32.VK_SPACE => "space", Win32.VK_BACK => "backspace", Win32.VK_DELETE => "delete",
            Win32.VK_INSERT => "insert", Win32.VK_UP => "up", Win32.VK_DOWN => "down", Win32.VK_LEFT => "left", Win32.VK_RIGHT => "right", Win32.VK_HOME => "home", Win32.VK_END => "end",
            Win32.VK_PRIOR => "pageup", Win32.VK_NEXT => "pagedown", Packet => "text",
            >= Win32.VK_F1 and < Win32.VK_F1 + 24 => $"f{vk - Win32.VK_F1 + 1}",
            _ => typed is >= ' ' and <= 0xFFFF ? char.ToLowerInvariant((char)typed).ToString() : null
        };
        return HandMove.OfKey(name, writes, command, shift, time);
    }

    /// <summary>What these keys are for, under the lock. With Esc, Stop is whatever else is held down.</summary>
    private ShortcutUse? PressedShortcutLocked(ushort vk, KeyModifiers held, bool isRightAltDown)
    {
        foreach (var (use, keys) in _shortcuts)
        {
            if (vk != keys.Vk || (use == ShortcutUse.Mute && !_isMuteKeyActive)) continue;
            if (KeyCombo.AreHeld(keys.Modifiers, held, isRightAltDown)) return use;
        }
        return vk == Win32.VK_ESCAPE && _shortcuts.TryGetValue(ShortcutUse.Stop, out var stop) && stop.Vk == vk && (held & stop.Modifiers) == stop.Modifiers
            ? ShortcutUse.Stop
            : null;
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        bool swallow = false;
        try
        {
            if (nCode >= 0 && lParam != IntPtr.Zero)
            {
                uint msg = unchecked((uint)wParam.ToInt64());
                bool isDown = msg is Win32.WM_KEYDOWN or Win32.WM_SYSKEYDOWN;
                bool isUp = msg is Win32.WM_KEYUP or Win32.WM_SYSKEYUP;

                if (isDown || isUp)
                {
                    var info = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);
                    if (info.dwExtraInfo != SyntheticExtraInfo)
                    {
                        if (isDown) Volatile.Write(ref _lastHumanInputAt, Environment.TickCount64);
                        ushort vk = (ushort)info.vkCode;
                        bool rightAltDown = Win32.IsKeyDown(Win32.VK_RMENU);
                        bool altDown = (info.flags & Win32.LLKHF_ALTDOWN) != 0 || Win32.IsKeyDown(Win32.VK_LMENU) || rightAltDown;
                        bool ctrlDown = Win32.IsKeyDown(Win32.VK_LCONTROL) || Win32.IsKeyDown(Win32.VK_RCONTROL);
                        bool shiftDown = Win32.IsKeyDown(Win32.VK_LSHIFT) || Win32.IsKeyDown(Win32.VK_RSHIFT);
                        bool winDown = Win32.IsKeyDown(Win32.VK_LWIN) || Win32.IsKeyDown(Win32.VK_RWIN);
                        var held = (ctrlDown ? KeyModifiers.Ctrl : 0) | (altDown ? KeyModifiers.Alt : 0) | (shiftDown ? KeyModifiers.Shift : 0) | (winDown ? KeyModifiers.Win : 0);
                        if (TakeForChoosing(vk, isDown, held)) return (IntPtr)1;

                        // Push-to-Talk state transitions
                        int pttTransition = 0;
                        bool triggerAbort = false;
                        ShortcutUse? use = null;

                        lock (_stateLock)
                        {
                            if (isUp) _shortcutKey.Up(vk);
                            else if (_shortcutKey.Repeats(vk, Environment.TickCount64)) swallow = true;
                            else if ((use = PressedShortcutLocked(vk, held, rightAltDown)) is not null) _shortcutKey.Down(vk, Environment.TickCount64);

                            if (vk == Win32.VK_RCONTROL) _rightCtrlHeld = isDown;
                            if (vk == Win32.VK_RMENU) _rightAltHeld = isDown;
                            if (vk == Win32.VK_F13) _f13Held = isDown;

                            if (_pttTrigger != PushToTalkTrigger.Off)
                            {
                                bool desired = _choosing is null && _pttTrigger switch
                                {
                                    PushToTalkTrigger.RightAlt => _rightAltHeld && !_rightCtrlHeld && !winDown,
                                    PushToTalkTrigger.RightCtrlAlt => _rightCtrlHeld && _rightAltHeld,
                                    PushToTalkTrigger.F13Key => _f13Held,
                                    _ => false
                                };
                                if (desired && !_pttIsDown)
                                {
                                    _pttIsDown = true;
                                    pttTransition = 1;
                                }
                                else if (!desired && _pttIsDown)
                                {
                                    _pttIsDown = false;
                                    pttTransition = -1;
                                }
                            }

                            if (use == ShortcutUse.Stop)
                            {
                                triggerAbort = true;
                                _lastEscapeTickMs = 0;
                                swallow = true;
                            }
                            else if (isDown && vk == Win32.VK_ESCAPE && use is null && !swallow)
                            {
                                long now = Environment.TickCount64;
                                long prev = _lastEscapeTickMs;
                                _lastEscapeTickMs = now;
                                if (prev > 0 && now - prev < 350)
                                {
                                    triggerAbort = true;
                                    _lastEscapeTickMs = 0;
                                }
                            }
                        }

                        if (pttTransition == 1) DispatchEvent(PushToTalkDown);
                        else if (pttTransition == -1) DispatchEvent(PushToTalkUp);

                        if (triggerAbort)
                        {
                            ThreadPool.UnsafeQueueUserWorkItem(_ =>
                            {
                                try { ReleaseAllModifiers(); } catch { }
                                try { DoubleEscapeAbort?.Invoke(); } catch { }
                            }, null);
                        }
                        else if (use is { } pressed)
                        {
                            swallow = true;
                            DispatchEvent(() => ShortcutPressed?.Invoke(pressed));
                        }
                        if (isDown && !swallow && _hands is { } hands) hands.Tell(HandKey(vk, ctrlDown, altDown, shiftDown, winDown, rightAltDown, Environment.TickCount64));
                    }
                }
            }
        }
        catch
        {
            swallow = false;
        }

        return swallow ? (IntPtr)1 : Win32.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private async Task GlideMouseInternalAsync(PointD target, int maxDurationMs, CancellationToken ct)
    {
        PointD start = CurrentMouseLocation();
        double dist = start.DistanceTo(target);
        int durationMs = ScaledGlideDurationMs(dist, maxDurationMs);
        if (durationMs <= 0)
        {
            MoveMouseImmediate(target);
            EmitGlideFrame(target);
            return;
        }

        int steps = Math.Clamp((int)(dist / 130.0) + 3, 3, 9);
        int stepMs = Math.Max(3, durationMs / steps);
        for (int i = 1; i <= steps; i++)
        {
            ct.ThrowIfCancellationRequested();
            double t = (double)i / steps;
            double u = 1.0 - t;
            double eased = 1.0 - (u * u * u);
            var pt = new PointD(start.X + (target.X - start.X) * eased, start.Y + (target.Y - start.Y) * eased);
            MoveMouseImmediate(pt);
            EmitGlideFrame(pt);
            if (i < steps) await ShortPause.For(stepMs, ct).ConfigureAwait(false);
        }
    }

    private static int ScaledGlideDurationMs(double distance, int maxDurationMs)
    {
        if (distance < 18.0 || maxDurationMs <= 0) return 0;
        int floorMs = Math.Min(12, maxDurationMs);
        double frac = Math.Clamp((distance - 18.0) / 560.0, 0.0, 1.0);
        int scaled = (int)Math.Round(floorMs + frac * (maxDurationMs - floorMs));
        return Math.Clamp(scaled, floorMs, maxDurationMs);
    }

    private async Task PerformClickBurstAsync(PointD point, bool rightClick, bool doubleClick, CancellationToken ct)
    {
        uint downFlag = rightClick ? Win32.MOUSEEVENTF_RIGHTDOWN : Win32.MOUSEEVENTF_LEFTDOWN;
        uint upFlag = rightClick ? Win32.MOUSEEVENTF_RIGHTUP : Win32.MOUSEEVENTF_LEFTUP;
        int clicks = doubleClick ? 2 : 1;
        LetGoOfHeldKeys();

        for (int i = 0; i < clicks; i++)
        {
            ct.ThrowIfCancellationRequested();
            RecordSyntheticPoint(point);
            SendMouseButton(point, downFlag);
            // Not stopped in between: the button would stay down.
            await ShortPause.For(28, CancellationToken.None).ConfigureAwait(false);
            SendMouseButton(point, upFlag);
            if (i < clicks - 1) await Task.Delay(24, ct).ConfigureAwait(false);
        }
    }

    private void MoveMouseImmediate(PointD point)
    {
        RecordSyntheticPoint(point);
        var (ax, ay) = Win32.ToAbsoluteVirtualDesktop(point.X, point.Y);
        var input = new[]
        {
            new Win32.INPUT
            {
                type = Win32.INPUT_MOUSE,
                u = new Win32.INPUTUNION
                {
                    mi = new Win32.MOUSEINPUT
                    {
                        dx = ax,
                        dy = ay,
                        dwFlags = Win32.MOUSEEVENTF_MOVE | Win32.MOUSEEVENTF_ABSOLUTE | Win32.MOUSEEVENTF_VIRTUALDESK | Win32.MOUSEEVENTF_MOVE_NOCOALESCE,
                        dwExtraInfo = SyntheticExtraInfo
                    }
                }
            }
        };
        _ = Win32.SendInput(1, input, InputSize);
    }

    private static void SendMouseButton(PointD point, uint buttonFlag)
    {
        var (ax, ay) = Win32.ToAbsoluteVirtualDesktop(point.X, point.Y);
        var input = new[]
        {
            new Win32.INPUT
            {
                type = Win32.INPUT_MOUSE,
                u = new Win32.INPUTUNION
                {
                    mi = new Win32.MOUSEINPUT
                    {
                        dx = ax,
                        dy = ay,
                        dwFlags = Win32.MOUSEEVENTF_ABSOLUTE | Win32.MOUSEEVENTF_VIRTUALDESK | buttonFlag,
                        dwExtraInfo = SyntheticExtraInfo
                    }
                }
            }
        };
        _ = Win32.SendInput(1, input, InputSize);
    }

    private static void SendWheel(uint wheelFlag, int delta)
    {
        var input = new[]
        {
            new Win32.INPUT
            {
                type = Win32.INPUT_MOUSE,
                u = new Win32.INPUTUNION
                {
                    mi = new Win32.MOUSEINPUT
                    {
                        mouseData = unchecked((uint)delta),
                        dwFlags = wheelFlag,
                        dwExtraInfo = SyntheticExtraInfo
                    }
                }
            }
        };
        _ = Win32.SendInput(1, input, InputSize);
    }

    private static Win32.INPUT BuildKeyInput(ushort vk, bool extended, bool keyUp)
    {
        uint flags = (extended ? Win32.KEYEVENTF_EXTENDEDKEY : 0u) | (keyUp ? Win32.KEYEVENTF_KEYUP : 0u);
        ushort scan = (ushort)Win32.MapVirtualKeyW(vk, Win32.MAPVK_VK_TO_VSC);
        return new Win32.INPUT
        {
            type = Win32.INPUT_KEYBOARD,
            u = new Win32.INPUTUNION
            {
                ki = new Win32.KEYBDINPUT
                {
                    wVk = vk,
                    wScan = scan,
                    dwFlags = flags,
                    dwExtraInfo = SyntheticExtraInfo
                }
            }
        };
    }

    private static void SendVirtualKey(ushort vk, bool extended, bool keyUp)
    {
        var input = new[] { BuildKeyInput(vk, extended, keyUp) };
        _ = Win32.SendInput(1, input, InputSize);
    }

    private async Task TypeUnicodeTextAsync(string text, bool remapNewlinesToShiftEnter, CancellationToken ct)
    {
        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = normalized.Split('\n');

        for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
        {
            ct.ThrowIfCancellationRequested();
            string line = lines[lineIdx];
            if (line.Length > 0)
            {
                if (remapNewlinesToShiftEnter &&
                    line.Length > 24 &&
                    !line.Contains('\0') &&
                    !PrivacyRedactor.ContainsSecret(line) &&
                    await PastePreservingClipboardAsync(line, ct).ConfigureAwait(false))
                {
                    // Pasted this line safely without raw newline characters.
                }
                else
                {
                    foreach (string chunk in InputChordParser.Utf16SafeChunks(line, 20))
                    {
                        ct.ThrowIfCancellationRequested();
                        SendUnicodeChunk(chunk);
                        await Task.Delay(3, ct).ConfigureAwait(false);
                    }
                }
            }
            if (lineIdx < lines.Length - 1)
            {
                if (remapNewlinesToShiftEnter)
                {
                    PressHotkey(["shift", "return"]);
                }
                else
                {
                    PressKey("return");
                }
                await Task.Delay(20, ct).ConfigureAwait(false);
            }
        }
    }

    private static void SendUnicodeChunk(string chunk)
    {
        if (chunk.Length == 0) return;
        var inputs = new Win32.INPUT[chunk.Length * 2];
        int idx = 0;
        foreach (char ch in chunk)
        {
            inputs[idx++] = new Win32.INPUT
            {
                type = Win32.INPUT_KEYBOARD,
                u = new Win32.INPUTUNION
                {
                    ki = new Win32.KEYBDINPUT
                    {
                        wVk = 0,
                        wScan = ch,
                        dwFlags = Win32.KEYEVENTF_UNICODE,
                        dwExtraInfo = SyntheticExtraInfo
                    }
                }
            };
            inputs[idx++] = new Win32.INPUT
            {
                type = Win32.INPUT_KEYBOARD,
                u = new Win32.INPUTUNION
                {
                    ki = new Win32.KEYBDINPUT
                    {
                        wVk = 0,
                        wScan = ch,
                        dwFlags = Win32.KEYEVENTF_UNICODE | Win32.KEYEVENTF_KEYUP,
                        dwExtraInfo = SyntheticExtraInfo
                    }
                }
            };
        }
        _ = Win32.SendInput((uint)inputs.Length, inputs, InputSize);
    }

    /// <summary>
    /// The old console window hands Ctrl+V to a program that reads the keys itself, such as an AI in a terminal, and pastes nothing.
    /// Typed keys arrive in every program there. Windows Terminal pastes by itself.
    /// </summary>
    private static bool IsConsoleInFront() => Win32.ReadWindowClassName(Win32.GetForegroundWindow()) == "ConsoleWindowClass";

    private async Task<bool> PastePreservingClipboardAsync(string text, CancellationToken ct)
    {
        if (IsSecureInputActive() || IsConsoleInFront()) return false;

        var prep = Win32.RunOnSta<(bool Ok, List<(string Format, object Data)> Saved, uint Seq)>(() =>
        {
            uint seqBefore = Win32.GetClipboardSequenceNumber();
            if (Win32.IsClipboardConcealedNative())
            {
                return (false, [], 0u);
            }
            if (Win32.GetClipboardSequenceNumber() != seqBefore)
            {
                return (false, [], 0u);
            }

            if (!TrySnapshotClipboardSta(out var saved))
            {
                return (false, [], 0u);
            }

            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (Win32.GetClipboardSequenceNumber() != seqBefore)
                {
                    return (false, [], 0u);
                }
                try
                {
                    var obj = new Forms.DataObject();
                    obj.SetData(Forms.DataFormats.UnicodeText, true, text);
                    obj.SetData(Forms.DataFormats.Text, true, text);
                    obj.SetData("ExcludeClipboardContentFromMonitorProcessing", false, new MemoryStream([0, 0, 0, 0]));
                    obj.SetData("CanIncludeInClipboardHistory", false, new MemoryStream([0, 0, 0, 0]));
                    obj.SetData("CanUploadToCloudClipboard", false, new MemoryStream([0, 0, 0, 0]));
                    Forms.Clipboard.SetDataObject(obj, copy: true, retryTimes: 2, retryDelay: 15);
                    return (true, saved, Win32.GetClipboardSequenceNumber());
                }
                catch
                {
                    Thread.Sleep(15);
                }
            }
            return (false, [], 0u);
        }, (false, [], 0u));

        if (!prep.Ok) return false;

        try
        {
            await Task.Delay(12, ct).ConfigureAwait(false);
            if (IsSecureInputActive()) return false;
            PressHotkey(["ctrl", "v"]);
            await Task.Delay(180, ct).ConfigureAwait(false);
            return true;
        }
        finally
        {
            uint expectedSeq = prep.Seq;
            var saved = prep.Saved;
            Win32.RunOnSta(() =>
            {
                if (Win32.GetClipboardSequenceNumber() != expectedSeq) return;
                RestoreClipboardSta(saved);
            });
        }
    }

    private static bool TrySnapshotClipboardSta(out List<(string Format, object Data)> items)
    {
        items = new List<(string, object)>();
        long totalBytes = 0;
        try
        {
            var current = Forms.Clipboard.GetDataObject();
            if (current is null) return false;

            string[]? formats = current.GetFormats(autoConvert: false);
            if (formats is null) return false;
            if (formats.Length == 0) return true;

            foreach (string fmt in formats)
            {
                if (string.IsNullOrEmpty(fmt) || UnsupportedOrDelayedClipboardFormats.Contains(fmt))
                {
                    items.Clear();
                    return false;
                }

                object? data;
                try
                {
                    data = current.GetData(fmt, autoConvert: false);
                }
                catch
                {
                    items.Clear();
                    return false;
                }

                // Null payload indicates delayed-render or unrenderable format; abort without overwriting clipboard.
                if (data is null)
                {
                    items.Clear();
                    return false;
                }

                long entryBytes;
                object copied;
                if (data is string s)
                {
                    entryBytes = (long)s.Length * sizeof(char);
                    if (entryBytes > MaxClipboardSnapshotBytes - totalBytes) { items.Clear(); return false; }
                    copied = s;
                }
                else if (data is byte[] b)
                {
                    entryBytes = b.LongLength;
                    if (entryBytes > MaxClipboardSnapshotBytes - totalBytes) { items.Clear(); return false; }
                    copied = (byte[])b.Clone();
                }
                else if (data is MemoryStream ms)
                {
                    entryBytes = ms.Length;
                    if (entryBytes > MaxClipboardSnapshotBytes - totalBytes) { items.Clear(); return false; }
                    copied = ms.ToArray();
                }
                else if (data is StringCollection sc)
                {
                    var copy = new StringCollection();
                    entryBytes = 0;
                    foreach (string? entry in sc)
                    {
                        if (entry is null) continue;
                        long len = (long)entry.Length * sizeof(char);
                        if (len > MaxClipboardSnapshotBytes - totalBytes - entryBytes) { items.Clear(); return false; }
                        entryBytes += len;
                        copy.Add(entry);
                    }
                    copied = copy;
                }
                else if (data is string[] arr)
                {
                    var copy = new string[arr.Length];
                    entryBytes = 0;
                    for (int i = 0; i < arr.Length; i++)
                    {
                        string entry = arr[i] ?? string.Empty;
                        long len = (long)entry.Length * sizeof(char);
                        if (len > MaxClipboardSnapshotBytes - totalBytes - entryBytes) { items.Clear(); return false; }
                        entryBytes += len;
                        copy[i] = entry;
                    }
                    copied = copy;
                }
                else
                {
                    // Unsupported format (e.g. GDI image, metafile, COM/OLE object); fall back to Unicode typing.
                    items.Clear();
                    return false;
                }

                totalBytes += entryBytes;
                items.Add((fmt, copied));
            }
            return true;
        }
        catch
        {
            items.Clear();
            return false;
        }
    }

    private static void RestoreClipboardSta(List<(string Format, object Data)> saved)
    {
        try
        {
            if (saved.Count == 0)
            {
                Forms.Clipboard.Clear();
                return;
            }
            var obj = new Forms.DataObject();
            foreach (var (fmt, data) in saved)
            {
                try
                {
                    if (data is byte[] bytes)
                        obj.SetData(fmt, false, new MemoryStream(bytes));
                    else
                        obj.SetData(fmt, false, data);
                }
                catch
                {
                }
            }
            Forms.Clipboard.SetDataObject(obj, copy: true, retryTimes: 2, retryDelay: 15);
        }
        catch
        {
        }
    }

    private static bool TryMapModifier(string token, out ushort vk, out bool extended)
    {
        extended = false;
        switch (token.Trim().ToLowerInvariant())
        {
            // Map cmd/command/macOS symbol to Ctrl on Windows so cross-platform shortcuts remain safe.
            case "ctrl" or "control" or "⌃" or "cmd" or "command" or "⌘":
                vk = Win32.VK_LCONTROL;
                return true;
            case "alt" or "opt" or "option" or "⌥":
                vk = Win32.VK_LMENU;
                return true;
            case "shift" or "⇧":
                vk = Win32.VK_LSHIFT;
                return true;
            case "win" or "windows" or "meta" or "super":
                vk = Win32.VK_LWIN;
                extended = true;
                return true;
            default:
                vk = 0;
                return false;
        }
    }

    private static bool TryMapVirtualKey(string token, out ushort vk, out bool extended)
    {
        extended = false;
        string t = token.Trim().ToLowerInvariant();
        if (t.Length == 1)
        {
            char c = t[0];
            if (c is >= 'a' and <= 'z') { vk = (ushort)('A' + (c - 'a')); return true; }
            if (c is >= '0' and <= '9') { vk = c; return true; }
        }

        if (t.Length is >= 2 and <= 3 && t[0] == 'f' && int.TryParse(t.AsSpan(1), out int fNum) && fNum is >= 1 and <= 24)
        {
            vk = (ushort)(Win32.VK_F1 + (fNum - 1));
            return true;
        }

        switch (t)
        {
            case "enter" or "return": vk = Win32.VK_RETURN; return true;
            case "tab": vk = Win32.VK_TAB; return true;
            case "space" or "spacebar" or " ": vk = Win32.VK_SPACE; return true;
            case "backspace" or "bksp": vk = Win32.VK_BACK; return true;
            case "delete" or "del" or "forwarddelete": vk = Win32.VK_DELETE; extended = true; return true;
            case "escape" or "esc": vk = Win32.VK_ESCAPE; return true;
            case "up" or "arrowup": vk = Win32.VK_UP; extended = true; return true;
            case "down" or "arrowdown": vk = Win32.VK_DOWN; extended = true; return true;
            case "left" or "arrowleft": vk = Win32.VK_LEFT; extended = true; return true;
            case "right" or "arrowright": vk = Win32.VK_RIGHT; extended = true; return true;
            case "home": vk = Win32.VK_HOME; extended = true; return true;
            case "end": vk = Win32.VK_END; extended = true; return true;
            case "pageup" or "pgup": vk = Win32.VK_PRIOR; extended = true; return true;
            case "pagedown" or "pgdn": vk = Win32.VK_NEXT; extended = true; return true;
            case "insert" or "ins": vk = Win32.VK_INSERT; extended = true; return true;
            case "printscreen" or "prtsc" or "prtscn": vk = Win32.VK_SNAPSHOT; extended = true; return true;
            case "capslock" or "caps": vk = Win32.VK_CAPITAL; return true;
            case "pause" or "break": vk = Win32.VK_PAUSE; return true;
            case "-" or "minus": vk = Win32.VK_OEM_MINUS; return true;
            case "=" or "equal" or "equals": vk = Win32.VK_OEM_PLUS; return true;
            case "[" or "lbracket": vk = Win32.VK_OEM_4; return true;
            case "]" or "rbracket": vk = Win32.VK_OEM_6; return true;
            case "\\" or "backslash": vk = Win32.VK_OEM_5; return true;
            case ";" or "semicolon": vk = Win32.VK_OEM_1; return true;
            case "'" or "quote" or "apostrophe": vk = Win32.VK_OEM_7; return true;
            case "," or "comma": vk = Win32.VK_OEM_COMMA; return true;
            case "." or "period" or "dot": vk = Win32.VK_OEM_PERIOD; return true;
            case "/" or "slash": vk = Win32.VK_OEM_2; return true;
            case "`" or "grave" or "backtick" or "tilde": vk = Win32.VK_OEM_3; return true;
            default:
                return TryMapModifier(t, out vk, out extended);
        }
    }

    private static void AdjustBrightness(int deltaPercent)
    {
        // Try DDC/CI first for external monitors; fall back asynchronously to WMI WmiMonitorBrightnessMethods on laptops.
        bool changedDdc = false;
        try
        {
            IntPtr hMon = Win32.MonitorFromWindow(Win32.GetForegroundWindow(), Win32.MONITOR_DEFAULTTONEAREST);
            if (hMon != IntPtr.Zero &&
                Win32.GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint count) &&
                count > 0 && count <= 8)
            {
                var monitors = new Win32.PHYSICAL_MONITOR[count];
                if (Win32.GetPhysicalMonitorsFromHMONITOR(hMon, count, monitors))
                {
                    try
                    {
                        for (int i = 0; i < count; i++)
                        {
                            if (Win32.GetMonitorBrightness(monitors[i].hPhysicalMonitor, out uint min, out uint cur, out uint max) && max > min)
                            {
                                long step = (long)Math.Round((max - min) * (deltaPercent / 100.0));
                                uint next = (uint)Math.Clamp((long)cur + step, min, max);
                                if (Win32.SetMonitorBrightness(monitors[i].hPhysicalMonitor, next))
                                {
                                    changedDdc = true;
                                }
                            }
                        }
                    }
                    finally
                    {
                        Win32.DestroyPhysicalMonitors(count, monitors);
                    }
                }
            }
        }
        catch
        {
        }

        if (changedDdc) return;

        int clampedDelta = Math.Clamp(deltaPercent, -100, 100);
        string deltaInvariant = clampedDelta.ToString(CultureInfo.InvariantCulture);
        string sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (string.IsNullOrEmpty(sysDir)) sysDir = @"C:\Windows\System32";
        string psExe = Path.Combine(sysDir, @"WindowsPowerShell\v1.0\powershell.exe");
        string script = $"$b=(Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightness -ErrorAction SilentlyContinue | Select-Object -First 1).CurrentBrightness; " +
                        $"if($null -ne $b){{$n=[Math]::Max(0,[Math]::Min(100,$b+({deltaInvariant}))); " +
                        $"(Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightnessMethods) | Invoke-CimMethod -MethodName WmiSetBrightness -Arguments @{{Timeout=1;Brightness=[byte]$n}} | Out-Null}}";
        _ = Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = psExe,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-NonInteractive");
                psi.ArgumentList.Add("-Command");
                psi.ArgumentList.Add(script);
                using var p = Process.Start(psi);
                if (p is not null && !p.WaitForExit(3000))
                {
                    try { p.Kill(entireProcessTree: true); } catch { }
                }
            }
            catch
            {
            }
        });
    }

    private void RecordSyntheticPoint(PointD pt)
    {
        lock (_stateLock)
        {
            // Only while Benson acts. An older point would make the user's next move look like taking over.
            _lastSyntheticPoint = _isAgentActing ? pt : null;
            _lastSyntheticTickMs = Environment.TickCount64;
        }
    }

    private void EmitGlideFrame(PointD pt)
    {
        var handler = CursorGlideFrame;
        if (handler is null) return;
        try { handler(pt); } catch { }
    }

    private static void DispatchEvent(Action? handler)
    {
        if (handler is null) return;
        ThreadPool.UnsafeQueueUserWorkItem(_ =>
        {
            try { handler(); } catch { }
        }, null);
    }

    public void Dispose()
    {
        lock (_lifecycleLock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        StopHardwareMonitor();
    }
}
