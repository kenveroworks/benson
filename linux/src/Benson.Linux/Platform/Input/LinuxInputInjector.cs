using Benson.Core.Abstractions;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Linux.Platform.Tools;

namespace Benson.Linux.Platform.Input;

/// <summary>
/// Benson's hands on Linux. Same behaviour as the Windows injector (eased glides, click bursts,
/// chat-safe newlines, human-takeover detection, Esc twice, push-to-talk) on top of a backend:
/// XTest on X11 or the RemoteDesktop portal on Wayland.
/// </summary>
internal sealed class LinuxInputInjector : IInputInjector
{
    private static readonly uint[] AllModifiers =
    [
        KeySyms.ShiftL, 0xffe2, KeySyms.ControlL, KeySyms.ControlR, KeySyms.AltL, KeySyms.AltR, KeySyms.SuperL, 0xffec, KeySyms.IsoLevel3Shift
    ];

    private readonly IInputBackend _backend;
    private readonly IInputMonitor? _monitor;
    private readonly object _stateLock = new();
    private readonly object _typingLock = new();
    private readonly BorrowedPointer _borrowed;
    private volatile Func<bool> _secureInputProvider = static () => false;
    private volatile Func<(string App, string Process, string Title)>? _frontmostProvider;

    private bool _isAgentActing;
    private ulong _actingGeneration;
    private PointD? _lastSyntheticPoint;
    private long _lastSyntheticTickMs;
    private long _lastEscapeTickMs;
    private bool _monitorStarted;
    private bool _disposed;

    private IReadOnlyDictionary<ShortcutUse, KeyCombo> _shortcuts = new Dictionary<ShortcutUse, KeyCombo>
    {
        [ShortcutUse.Talk] = KeyCombo.CtrlShiftSpace,
        [ShortcutUse.Stop] = KeyCombo.AltEsc
    };
    private readonly object _bindLock = new();
    private bool _isMuteKeyActive;
    private bool _isChoosing;
    /// <summary>Shortcuts do nothing until then. The key that was just chosen is still down, and the new shortcut must not go off at once.</summary>
    private long _quietUntil;
    /// <summary>Shortcuts of Benson's that Benson pressed in an app itself. X11 sends those back to Benson.</summary>
    private readonly List<(KeyCombo Combo, DateTime At)> _ownPresses = [];
    private PushToTalkTrigger _pttTrigger = PushToTalkTrigger.Off;
    private bool _pttIsDown;
    private bool _rightCtrlHeld, _rightAltHeld, _f13Held, _leftCtrlHeld, _leftAltHeld, _superHeld;

    public event Action? DoubleEscapeAbort;
    public event Action<ShortcutUse>? ShortcutPressed;
    public event Action? HumanMouseOverride;
    public event Action<PointD>? CursorGlideFrame;
    public event Action? PushToTalkDown;
    public event Action? PushToTalkUp;
    public event Action<PointD>? UserClickObserved;

    private long _lastHumanInputAt;
    public long LastHumanInputAt => Volatile.Read(ref _lastHumanInputAt);
    private long _lastHumanScrollAt;
    public long LastHumanScrollAt => Volatile.Read(ref _lastHumanScrollAt);
    public long LastInputAt => Math.Max(_monitor?.LastInputAt ?? 0, Math.Max(LastHumanInputAt, LastHumanScrollAt));

    /// <summary>Shortcuts the desktop refused because another app owns them. They still work passively on X11.</summary>
    public IReadOnlyList<ShortcutUse> RefusedHotkeys { get; private set; } = [];
    public event Action? RefusedHotkeysChanged;
    private IReadOnlyList<HotkeyBinding>? _bound;

    public string BackendName => _backend.Name;
    public string? MonitorName => _monitor?.Name;
    public bool HasGlobalMonitor => _monitor?.SeesGlobalInput == true;
    public long? ClipboardChanges => _monitor?.ClipboardChanges;
    public bool IsAvailable => _backend.IsAvailable;

    public bool SeesHands => _monitor?.SeesGlobalInput == true;
    public void WatchHands(Action<Benson.Core.Brain.HandMove>? tell) => _monitor?.WatchHands(tell);

    public LinuxInputInjector(IInputBackend backend, IInputMonitor? monitor)
    {
        _backend = backend;
        _monitor = monitor;
        _borrowed = new BorrowedPointer(() => _backend.PointerPosition(), home =>
        {
            if (_backend.MayGoBackTo(home)) MoveMouseImmediate(home);
        });
        if (_monitor is not null)
        {
            _monitor.KeyChanged += OnKeyChanged;
            _monitor.HumanPointerMoved += OnHumanPointerMoved;
            _monitor.HumanButtonPressed += OnHumanButton;
            _monitor.HumanWheelTurned += OnHumanWheel;
            _monitor.HotkeyPressed += OnHotkey;
            _monitor.Refused += OnRefused;
        }
    }

    public void SetSecureInputProvider(Func<bool> provider) => _secureInputProvider = provider ?? (static () => false);

    /// <summary>For text of several lines, see <see cref="PasteLinesAsync"/>. Without it everything is typed.</summary>
    public Func<IClipboardBridge>? Clipboard { get; set; }

    /// <summary>True when the keyboard is in a terminal, where a new line means "run this".</summary>
    public Func<bool>? IsInTerminal { get; set; }

    public void SetFrontmostProvider(Func<(string App, string Process, string Title)> provider) => _frontmostProvider = provider;

    private bool IsSecureInputActive()
    {
        try { return _secureInputProvider(); }
        catch { return true; }
    }

    public bool IsCurrentlyActing
    {
        get { lock (_stateLock) return _isAgentActing; }
    }

    public ulong BeginAgentActing()
    {
        lock (_stateLock)
        {
            _actingGeneration++;
            _isAgentActing = true;
            if (_monitor is not null) _monitor.ReportPointerMotion = true;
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
            if (_monitor is not null) _monitor.ReportPointerMotion = false;
        }
    }

    public void SetAgentActing(bool acting)
    {
        lock (_stateLock)
        {
            _actingGeneration++;
            _isAgentActing = acting;
            if (!acting) _lastSyntheticPoint = null;
            if (_monitor is not null) _monitor.ReportPointerMotion = acting;
        }
    }

    public void UpdateHotkeys(IReadOnlyDictionary<ShortcutUse, KeyCombo> shortcuts, PushToTalkTrigger pushToTalk)
    {
        bool emitPttUp = false;
        lock (_stateLock)
        {
            _shortcuts = shortcuts;
            _pttTrigger = pushToTalk;
            if (pushToTalk == PushToTalkTrigger.Off && _pttIsDown)
            {
                _pttIsDown = false;
                emitPttUp = true;
            }
        }
        if (emitPttUp) Dispatch(PushToTalkUp);
        BindHotkeys();
    }

    public void SetMuteKeyActive(bool active)
    {
        lock (_stateLock)
        {
            if (_isMuteKeyActive == active) return;
            _isMuteKeyActive = active;
        }
        // Whoever says so may be in the middle of something, and X answers when it likes.
        if (HasGlobalMonitor) ThreadPool.UnsafeQueueUserWorkItem(_ => { try { BindHotkeys(); } catch { } }, null);
    }

    /// <summary>
    /// None while the user chooses keys: what they press then is for the window. The mute key goes to other apps while Benson
    /// is off, except on Wayland: there the desktop keeps the keys, and may ask the user each time they change.
    /// </summary>
    private void BindHotkeys()
    {
        if (_monitor is null || !_monitorStarted) return;
        lock (_bindLock)
        {
            IReadOnlyList<HotkeyBinding> bindings;
            lock (_stateLock) bindings = _isChoosing && HasGlobalMonitor ? [] : HotkeyBindingsFor(_shortcuts, _isMuteKeyActive || !HasGlobalMonitor);
            if (!HasGlobalMonitor && _bound?.SequenceEqual(bindings) == true) return;
            _bound = bindings;
            OnRefused(_monitor.SetHotkeys(bindings));
        }
    }

    private void OnRefused(IReadOnlyList<ShortcutUse> refused)
    {
        if (RefusedHotkeys.SequenceEqual(refused)) return;
        RefusedHotkeys = refused;
        Dispatch(RefusedHotkeysChanged);
    }

    public static IReadOnlyList<HotkeyBinding> HotkeyBindingsFor(IReadOnlyDictionary<ShortcutUse, KeyCombo> shortcuts, bool isMuteActive) =>
        [.. shortcuts.Where(s => s.Key != ShortcutUse.PushToTalk && (s.Key != ShortcutUse.Mute || isMuteActive))
            .OrderBy(s => s.Key).Select(s => BindingFor(s.Key, s.Value)).OfType<HotkeyBinding>()];

    /// <summary>Null for a key this keyboard system has no code for.</summary>
    public static HotkeyBinding? BindingFor(ShortcutUse id, KeyCombo combo) =>
        KeySyms.TryMapKey(combo.Key.ToLowerInvariant(), out uint keysym)
            ? new HotkeyBinding(id, keysym, combo.Modifiers.HasFlag(KeyModifiers.Ctrl), combo.Modifiers.HasFlag(KeyModifiers.Alt),
                combo.Modifiers.HasFlag(KeyModifiers.Shift), combo.Modifiers.HasFlag(KeyModifiers.Win))
            : null;

    /// <summary>The window has the keyboard and hears the keys itself. On Wayland the desktop keeps the shortcuts, and is not asked again and again.</summary>
    public bool ChooseKeys(Action<KeyCombo>? pressed)
    {
        bool isChoosing = pressed is not null;
        lock (_stateLock)
        {
            if (_isChoosing == isChoosing) return false;
            _isChoosing = isChoosing;
            // A key that is held down starts to repeat within this time.
            _quietUntil = Environment.TickCount64 + 700;
        }
        if (HasGlobalMonitor) BindHotkeys();
        return false;
    }

    public bool IsFree(KeyCombo keys)
    {
        if (!HasGlobalMonitor || !_monitorStarted) return true;
        if (BindingFor(ShortcutUse.Stop, keys) is not { } wanted) return false;
        lock (_bindLock)
        {
            bool isFree = _monitor!.SetHotkeys([wanted]).Count == 0;
            BindHotkeys();
            return isFree;
        }
    }

    public void StartHardwareMonitor()
    {
        if (_monitor is null || _disposed) return;
        lock (_stateLock)
        {
            if (_monitorStarted) return;
            _monitorStarted = true;
        }
        try
        {
            _monitor.Start();
            lock (_bindLock) _bound = null;
            BindHotkeys();
        }
        catch
        {
            lock (_stateLock) _monitorStarted = false;
        }
    }

    public void StopHardwareMonitor()
    {
        if (_monitor is null) return;
        lock (_stateLock)
        {
            if (!_monitorStarted) return;
            _monitorStarted = false;
        }
        try { _monitor.Stop(); } catch { }
    }

    public PointD CurrentMouseLocation()
    {
        try { return _backend.PointerPosition(); }
        catch { return PointD.Zero; }
    }

    public Task GlideMouseAsync(PointD target, CancellationToken ct = default) =>
        GlideMouseInternalAsync(target, maxDurationMs: 38, ct);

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
            _backend.Button(1, true);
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
            _backend.Button(1, false);
            leftDown = false;
        }
        finally
        {
            if (leftDown)
            {
                try
                {
                    RecordSyntheticPoint(lastPoint);
                    _backend.Button(1, false);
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

    /// <summary>Line counts become wheel clicks: one click is about three lines in GTK, Qt and Chromium.</summary>
    public static int LinesToWheelClicks(int lines) =>
        lines == 0 ? 0 : Math.Sign(lines) * Math.Max(1, (int)Math.Round(Math.Abs(lines) / 3.0));

    /// <summary>One wheel click scrolls roughly 50 px in GTK and Chromium on Linux.</summary>
    public const double PixelsPerWheelClick = 50.0;
    /// <summary>There is nothing between two clicks of the wheel.</summary>
    public int SmallestScrollPixels => (int)PixelsPerWheelClick;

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

        _backend.Scroll(LinesToWheelClicks(dy), LinesToWheelClicks(dx));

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
            await Task.Delay(6, ct).ConfigureAwait(false);
        }

        int totalX = (int)Math.Round(dxPixels / PixelsPerWheelClick);
        int totalY = (int)Math.Round(dyPixels / PixelsPerWheelClick);
        if (totalX == 0 && dxPixels != 0) totalX = Math.Sign(dxPixels);
        if (totalY == 0 && dyPixels != 0) totalY = Math.Sign(dyPixels);
        var plan = WheelPlan(totalX, totalY, Math.Max(1, steps));

        try
        {
            for (int i = 0; i < plan.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (cx, cy) = plan[i];
                if (cx != 0 || cy != 0) _backend.Scroll(cy, cx);
                if (i < plan.Count - 1) await Task.Delay(11, ct).ConfigureAwait(false);
            }
            if (moved && preserveCursor) await Task.Delay(15, ct).ConfigureAwait(false);
        }
        finally
        {
            if (moved && preserveCursor) MoveMouseImmediate(saved);
            else if (at is { } left) _borrowed.GiveBackSoon(left);
        }
    }

    /// <summary>Front-loaded split of wheel clicks across steps (larger first, like a flick), summing exactly to the totals.</summary>
    public static List<(int X, int Y)> WheelPlan(int totalX, int totalY, int steps)
    {
        int count = Math.Clamp(steps, 1, 60);
        double denom = count * (count + 1) / 2.0;
        int remX = totalX, remY = totalY;
        var plan = new List<(int, int)>(count);
        for (int i = 0; i < count; i++)
        {
            double weight = (count - i) / denom;
            int cx = i == count - 1 ? remX : (int)Math.Round(totalX * weight);
            int cy = i == count - 1 ? remY : (int)Math.Round(totalY * weight);
            remX -= cx;
            remY -= cy;
            plan.Add((cx, cy));
        }
        return plan;
    }

    public async Task TypeTextAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(text) || text.Contains('\0')) return;
        if (IsSecureInputActive()) return;
        bool remapNewlines = text.IndexOfAny(['\n', '\r']) >= 0 && IsForegroundChatContext();
        if (!remapNewlines && text.TrimEnd().Contains('\n') && await PasteLinesAsync(text, ct).ConfigureAwait(false)) return;
        await TypeCoreAsync(text, remapNewlines, ct).ConfigureAwait(false);
    }

    public async Task TypeByKeysAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(text) || text.Contains('\0') || IsSecureInputActive()) return;
        await TypeCoreAsync(text, remapNewlinesToShiftEnter: false, ct).ConfigureAwait(false);
    }

    private const int PasteMs = 300;

    /// <summary>
    /// Pastes text of several lines and gives the clipboard back. An editor adds its own indent to each typed line, so
    /// typed code moves further right with every line. False when it has to be typed: in a terminal, or when the clipboard
    /// holds files, a picture or a secret and could not be put back. Copied text comes back without its formatting.
    /// </summary>
    private async Task<bool> PasteLinesAsync(string text, CancellationToken ct)
    {
        if (Clipboard?.Invoke() is not { } clipboard || PrivacyRedactor.ContainsSecret(text) || IsInTerminal?.Invoke() == true) return false;
        var formats = clipboard.Formats();
        string? before = formats.Count == 0 ? null : clipboard.GetText();
        if (formats.Count > 0 && before is null || before?.Length > MaxKeptClipboard || formats.Any(CannotBePutBack)) return false;
        clipboard.SetText(text);
        try
        {
            for (int i = 0; clipboard.GetText() != text; i++)
            {
                if (i == 10) return false;
                await Task.Delay(20, ct).ConfigureAwait(false);
            }
            if (IsSecureInputActive()) return false;
            PressHotkey(["ctrl", "v"]);
            // The app fetches the text itself, some time after the keys.
            await Task.Delay(PasteMs, ct).ConfigureAwait(false);
            return true;
        }
        finally
        {
            if (clipboard.GetText() == text) clipboard.SetText(before);
        }
    }

    private const int MaxKeptClipboard = 30_000;

    private static bool CannotBePutBack(string format) =>
        format.StartsWith("image/", StringComparison.Ordinal) || format is "text/uri-list" or "x-special/gnome-copied-files" or "FileNames" or "x-kde-passwordManagerHint";

    /// <summary>Typing over a selection replaces it in every toolkit, so this types rather than pasting.</summary>
    public Task PasteReplacingSelectionAsync(string text, CancellationToken ct = default) => TypeTextAsync(text, ct);

    private async Task TypeCoreAsync(string text, bool remapNewlinesToShiftEnter, CancellationToken ct)
    {
        await Task.Run(() =>
        {
            lock (_typingLock)
            {
                bool capsWasOn = false;
                try
                {
                    LetGoOfHeldKeys();
                    capsWasOn = _backend.IsCapsLockOn();
                    if (capsWasOn) TapKeysym(KeySyms.CapsLock);
                    int n = 0;
                    foreach (int cp in KeySyms.CodePoints(text))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (IsSecureInputActive()) return;
                        if (cp == '\n')
                        {
                            _backend.EndTyping();
                            if (remapNewlinesToShiftEnter) PressHotkey(["shift", "return"]);
                            else TapKeysym(KeySyms.Return);
                            Thread.Sleep(20);
                            continue;
                        }
                        _backend.TypeCodePoint(cp);
                        if (++n % 20 == 0) Thread.Sleep(3);
                    }
                }
                finally
                {
                    try { _backend.EndTyping(); } catch { }
                    if (capsWasOn)
                    {
                        try { TapKeysym(KeySyms.CapsLock); } catch { }
                    }
                }
            }
        }, ct).ConfigureAwait(false);
    }

    private bool IsForegroundChatContext()
    {
        try
        {
            var front = _frontmostProvider?.Invoke();
            if (front is not { } f) return false;
            return ChatNewlinePolicy.ShouldRemapNewlineToShiftEnter(f.App, f.Process, f.Title);
        }
        catch
        {
            return false;
        }
    }

    private void TapKeysym(uint keysym)
    {
        _backend.Key(keysym, true);
        Thread.Sleep(8);
        _backend.Key(keysym, false);
        _backend.EndTyping();
    }

    public void PressKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) && key != " ") return;
        string token = key.Trim();
        if (token.Contains('+') && token.Length > 1)
        {
            PressHotkey([token]);
            return;
        }
        LetGoOfHeldKeys();
        if (KeySyms.TryMapKey(key, out uint keysym))
        {
            NoteOwnPress([], keysym);
            _backend.Key(keysym, true);
            Thread.Sleep(10);
            _backend.Key(keysym, false);
            _backend.EndTyping();
            return;
        }
        if (key.Length == 1)
        {
            _backend.TypeCodePoint(key[0]);
            _backend.EndTyping();
        }
    }

    public void PressHotkey(IReadOnlyList<string> keys)
    {
        var shortcuts = InputChordParser.Shortcuts(keys ?? []);
        for (int i = 0; i < shortcuts.Count; i++)
        {
            if (i > 0) Thread.Sleep(60);
            PressShortcut(shortcuts[i]);
        }
    }

    private void PressShortcut(List<string> keys)
    {
        var (mods, regulars) = KeySyms.ParseChord(keys);
        if (mods.Count == 0 && regulars.Count == 0) return;
        LetGoOfHeldKeys();
        try
        {
            foreach (uint m in mods) _backend.Key(m, true);
            if (mods.Count > 0) Thread.Sleep(8);
            foreach (uint k in regulars)
            {
                NoteOwnPress(mods, k);
                _backend.Key(k, true);
                Thread.Sleep(10);
                _backend.Key(k, false);
            }
            if (mods.Count > 0) Thread.Sleep(8);
        }
        finally
        {
            for (int i = mods.Count - 1; i >= 0; i--) _backend.Key(mods[i], false);
            _backend.EndTyping();
        }
    }

    public void PostMediaKey(MediaKeyKind kind, int repeat = 1)
    {
        uint keysym = KeySyms.ForMediaKey(kind);
        if (keysym == 0) return;
        int count = Math.Clamp(repeat, 1, 10);
        for (int i = 0; i < count; i++)
        {
            _backend.Key(keysym, true);
            Thread.Sleep(12);
            _backend.Key(keysym, false);
            if (i < count - 1) Thread.Sleep(18);
        }
        _backend.EndTyping();
    }

    /// <summary>A Ctrl or Super that is still down would turn typed letters into shortcuts and clicks into other clicks.</summary>
    private void LetGoOfHeldKeys()
    {
        try
        {
            if (_backend.HoldsModifier()) ReleaseAllModifiers();
        }
        catch { }
    }

    public void ReleaseAllModifiers()
    {
        foreach (uint m in AllModifiers)
        {
            try { _backend.Key(m, false); } catch { }
        }
        try { _backend.Flush(); } catch { }
    }

    // ---- monitor events ----

    private void OnKeyChanged(MonitorKey key, bool down)
    {
        if (down) Volatile.Write(ref _lastHumanInputAt, Environment.TickCount64);
        int pttTransition = 0;
        bool triggerAbort = false;
        lock (_stateLock)
        {
            switch (key)
            {
                case MonitorKey.ControlRight: _rightCtrlHeld = down; break;
                case MonitorKey.ControlLeft: _leftCtrlHeld = down; break;
                case MonitorKey.AltRight: _rightAltHeld = down; break;
                case MonitorKey.AltLeft: _leftAltHeld = down; break;
                case MonitorKey.SuperLeft or MonitorKey.SuperRight: _superHeld = down; break;
                case MonitorKey.F13: _f13Held = down; break;
            }

            if (_pttTrigger != PushToTalkTrigger.Off)
            {
                bool desired = !_isChoosing && _pttTrigger switch
                {
                    PushToTalkTrigger.RightAlt => _rightAltHeld && !_rightCtrlHeld && !_superHeld,
                    PushToTalkTrigger.RightCtrlAlt => _rightCtrlHeld && _rightAltHeld,
                    PushToTalkTrigger.F13Key => _f13Held,
                    _ => false
                };
                if (desired && !_pttIsDown) { _pttIsDown = true; pttTransition = 1; }
                else if (!desired && _pttIsDown) { _pttIsDown = false; pttTransition = -1; }
            }

            if (down && key == MonitorKey.Escape)
            {
                bool modified = _leftAltHeld || _rightAltHeld || _leftCtrlHeld || _rightCtrlHeld;
                if (!modified)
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
        }

        if (pttTransition == 1) Dispatch(PushToTalkDown);
        else if (pttTransition == -1) Dispatch(PushToTalkUp);
        if (triggerAbort) FireAbort();
    }

    /// <summary>Remembers a shortcut of Benson's that Benson itself is about to press, for the app in front.</summary>
    private void NoteOwnPress(List<uint> modifiers, uint keysym)
    {
        lock (_stateLock)
        {
            foreach (var (use, combo) in _shortcuts)
                if (use != ShortcutUse.PushToTalk && BindingFor(use, combo) is { } b && b.Keysym == keysym && b.Ctrl == modifiers.Contains(KeySyms.ControlL) &&
                    b.Alt == modifiers.Contains(KeySyms.AltL) && b.Shift == modifiers.Contains(KeySyms.ShiftL) && b.Super == modifiers.Contains(KeySyms.SuperL))
                    _ownPresses.Add((combo, DateTime.UtcNow));
        }
    }

    /// <summary>False for a key that Benson pressed, while the user chooses keys, and while the chosen key is still held down.</summary>
    private bool IsMeant(ShortcutUse use)
    {
        lock (_stateLock)
        {
            if (_shortcuts.TryGetValue(use, out var combo) && KeyCombo.IsOwnPress(combo, DateTime.UtcNow, _ownPresses)) return false;
            if (_isChoosing) return false;
            long now = Environment.TickCount64;
            if (now >= _quietUntil) return true;
            // It repeats many times a second, which is faster than anyone presses a key.
            _quietUntil = Math.Max(_quietUntil, now + 120);
            return false;
        }
    }

    private void OnHotkey(ShortcutUse use)
    {
        if (!IsMeant(use)) return;
        if (use != ShortcutUse.Stop)
        {
            Dispatch(() => ShortcutPressed?.Invoke(use));
            return;
        }
        lock (_stateLock) _lastEscapeTickMs = 0;
        FireAbort();
    }

    private void FireAbort()
    {
        ThreadPool.UnsafeQueueUserWorkItem(_ =>
        {
            try { ReleaseAllModifiers(); } catch { }
            try { DoubleEscapeAbort?.Invoke(); } catch { }
        }, null);
    }

    private void OnHumanPointerMoved(PointD pt)
    {
        bool fire = false;
        lock (_stateLock)
        {
            if (!_isAgentActing) return;
            long now = Environment.TickCount64;
            if (now - _lastSyntheticTickMs > 35 && _lastSyntheticPoint is { } sp && pt.DistanceTo(sp) > 65.0)
            {
                _isAgentActing = false;
                if (_monitor is not null) _monitor.ReportPointerMotion = false;
                fire = true;
            }
        }
        if (fire) Dispatch(HumanMouseOverride);
    }

    private void OnHumanButton(PointD pt)
    {
        Volatile.Write(ref _lastHumanInputAt, Environment.TickCount64);
        var handler = UserClickObserved;
        if (handler is null) return;
        ThreadPool.UnsafeQueueUserWorkItem(_ => { try { handler(pt); } catch { } }, null);
    }

    private void OnHumanWheel() => Volatile.Write(ref _lastHumanScrollAt, Environment.TickCount64);

    /// <summary>A click with another button than the left one, made on a drawing, goes on to the app below. It was counted as the user's already.</summary>
    public void PassOnClick(int button)
    {
        if (!_backend.IsAvailable) return;
        _backend.Button(button, true);
        Thread.Sleep(HoldMs);
        _backend.Button(button, false);
        _backend.Flush();
    }

    public void PassOnScroll(int vertical, int horizontal)
    {
        if (!_backend.IsAvailable) return;
        _backend.Scroll(vertical, horizontal);
        _backend.Flush();
    }

    // ---- pointer helpers ----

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
            if (i < steps) await Task.Delay(stepMs, ct).ConfigureAwait(false);
        }
    }

    public static int ScaledGlideDurationMs(double distance, int maxDurationMs)
    {
        if (distance < 18.0 || maxDurationMs <= 0) return 0;
        int floorMs = Math.Min(12, maxDurationMs);
        double frac = Math.Clamp((distance - 18.0) / 560.0, 0.0, 1.0);
        int scaled = (int)Math.Round(floorMs + frac * (maxDurationMs - floorMs));
        return Math.Clamp(scaled, floorMs, maxDurationMs);
    }

    /// <summary>
    /// How long the button stays down. Less than the screen takes to change: in GTK 4 the press on an entry of a list can move
    /// the page, and the list with it, and a button that is let go after that chooses the entry next to it, or none.
    /// </summary>
    private const int HoldMs = 10;

    private async Task PerformClickBurstAsync(PointD point, bool rightClick, bool doubleClick, CancellationToken ct)
    {
        int button = rightClick ? 3 : 1;
        int clicks = doubleClick ? 2 : 1;
        LetGoOfHeldKeys();
        // The last bit of the way is made right before the press. Without it GTK 4 can hand the press to a list that has closed.
        RecordSyntheticPoint(point);
        _backend.MovePointer(point with { X = point.X >= 1 ? point.X - 1 : point.X + 1 });
        _backend.MovePointer(point);
        for (int i = 0; i < clicks; i++)
        {
            ct.ThrowIfCancellationRequested();
            RecordSyntheticPoint(point);
            _backend.Button(button, true);
            // Not stopped in between: the button would stay down.
            await Task.Delay(HoldMs, CancellationToken.None).ConfigureAwait(false);
            _backend.Button(button, false);
            if (i < clicks - 1) await Task.Delay(24, ct).ConfigureAwait(false);
        }
    }

    private void MoveMouseImmediate(PointD point)
    {
        RecordSyntheticPoint(point);
        _backend.MovePointer(point);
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

    private static void Dispatch(Action? handler)
    {
        if (handler is null) return;
        ThreadPool.UnsafeQueueUserWorkItem(_ => { try { handler(); } catch { } }, null);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_monitor is not null)
        {
            _monitor.KeyChanged -= OnKeyChanged;
            _monitor.HumanPointerMoved -= OnHumanPointerMoved;
            _monitor.HumanButtonPressed -= OnHumanButton;
            _monitor.HumanWheelTurned -= OnHumanWheel;
            _monitor.HotkeyPressed -= OnHotkey;
            _monitor.Refused -= OnRefused;
            try { _monitor.Dispose(); } catch { }
        }
        try { _backend.Dispose(); } catch { }
    }
}
