using Benson.Core.Models;

namespace Benson.Linux.Platform.Input;

/// <summary>Low-level synthetic input. X11 uses XTest; Wayland uses the RemoteDesktop portal.</summary>
internal interface IInputBackend : IDisposable
{
    string Name { get; }
    bool IsAvailable { get; }
    PointD PointerPosition();
    /// <summary>
    /// Whether the pointer may go back there after a click. Never on Wayland, where nobody tells Benson where it was.
    /// </summary>
    bool MayGoBackTo(PointD home) => false;
    void MovePointer(PointD point);
    /// <summary>1 = left, 2 = middle, 3 = right.</summary>
    void Button(int button, bool down);
    /// <summary>Wheel clicks. Positive vertical scrolls up, positive horizontal scrolls left (the Windows convention).</summary>
    void Scroll(int verticalClicks, int horizontalClicks);
    void Key(uint keysym, bool down);
    /// <summary>Types one character, adding Shift or a temporary key mapping when the layout needs it.</summary>
    void TypeCodePoint(int codePoint);
    /// <summary>Called after a burst of typing so temporary key mappings can be restored.</summary>
    void EndTyping();
    void Flush();
    bool IsCapsLockOn();
    /// <summary>Shift, Ctrl, Alt or Super is down. A program that presses keys can leave one behind, and then an "s" locks the screen.</summary>
    bool HoldsModifier() => false;
}

/// <summary>Global input observation: hotkeys, Esc twice, push-to-talk and human mouse movement.</summary>
internal interface IInputMonitor : IDisposable
{
    string Name { get; }
    /// <summary>True when the monitor sees input from every app (X11), false when only some events arrive (Wayland).</summary>
    bool SeesGlobalInput { get; }
    /// <summary>Pointer movement is only reported while this is true (it is only needed while Benson acts).</summary>
    bool ReportPointerMotion { get; set; }
    event Action<MonitorKey, bool>? KeyChanged;
    event Action<PointD>? HumanPointerMoved;
    event Action<PointD>? HumanButtonPressed;
    /// <summary>A person turned the wheel. Not every desktop tells.</summary>
    event Action? HumanWheelTurned { add { } remove { } }
    /// <summary>While the user shows Benson a task: everything a person does, in order. Null ends it. False on a desktop that does not tell.</summary>
    bool WatchHands(Action<Benson.Core.Brain.HandMove>? tell) => false;
    /// <summary>When a key, a button, the wheel or the pointer last moved, by a person or a program, in the time of <see cref="Environment.TickCount64"/>. 0 when nothing was seen.</summary>
    long LastInputAt => 0;
    /// <summary>How many times something was put on the clipboard. Null when the desktop does not tell.</summary>
    long? ClipboardChanges => null;
    event Action<ShortcutUse>? HotkeyPressed;
    void Start();
    void Stop();
    /// <summary>Registers the global shortcuts. Returns the ones the desktop refused (taken by another app).</summary>
    IReadOnlyList<ShortcutUse> SetHotkeys(IReadOnlyList<HotkeyBinding> bindings);
    /// <summary>What the desktop refused, when it only answers later: it asks the user first.</summary>
    event Action<IReadOnlyList<ShortcutUse>>? Refused { add { } remove { } }
}

internal enum MonitorKey
{
    Other,
    Escape,
    ControlLeft,
    ControlRight,
    AltLeft,
    AltRight,
    ShiftLeft,
    ShiftRight,
    SuperLeft,
    SuperRight,
    F13
}

/// <summary>A global shortcut: one key plus exact modifiers.</summary>
internal sealed record HotkeyBinding(ShortcutUse Use, uint Keysym, bool Ctrl, bool Alt, bool Shift, bool Super)
{
    public string Display
    {
        get
        {
            var parts = new List<string>(4);
            if (Ctrl) parts.Add("Ctrl");
            if (Alt) parts.Add("Alt");
            if (Shift) parts.Add("Shift");
            if (Super) parts.Add("Super");
            parts.Add(Keysym switch
            {
                KeySyms.Space => "Space",
                KeySyms.Escape => "Esc",
                _ => Keysym is >= 0x20 and <= 0x7e ? ((char)Keysym).ToString().ToUpperInvariant() : KeySyms.XkbName(Keysym)
            });
            return string.Join(" + ", parts);
        }
    }
}
