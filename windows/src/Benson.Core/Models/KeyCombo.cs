using Benson.Core.Audio;
using Benson.Core.State;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Benson.Core.Models;

[Flags]
public enum KeyModifiers
{
    None = 0,
    Ctrl = 1,
    Alt = 2,
    Shift = 4,
    /// <summary>The Windows key, or Super on Linux.</summary>
    Win = 8
}

/// <summary>What Benson's shortcuts are for.</summary>
public enum ShortcutUse
{
    OnOff,
    /// <summary>Benson's only while Benson is on, else other apps get the key.</summary>
    Mute,
    /// <summary>Notes of the call there is, and again for the summary.</summary>
    Notes,
    /// <summary>Benson's only once Voice ID is set up, else other apps get the key.</summary>
    VoiceId,
    Talk,
    Stop,
    /// <summary>The key to hold while talking. It is picked from a list of its own.</summary>
    PushToTalk
}

/// <summary>
/// A key with Ctrl, Alt, Shift or the Windows key held down, or a function key alone: what the user chose for one of Benson's
/// shortcuts. Saved as text ("Alt+J"). <paramref name="Key"/> is what the key types, or its name, so a letter stays that letter
/// whatever the keyboard.
/// </summary>
public sealed record KeyCombo(KeyModifiers Modifiers, string Key)
{
    public static readonly KeyCombo AltSpace = new(KeyModifiers.Alt, "Space");
    public static readonly KeyCombo CtrlShiftSpace = new(KeyModifiers.Ctrl | KeyModifiers.Shift, "Space");
    public static readonly KeyCombo AltEsc = new(KeyModifiers.Alt, "Esc");
    public static readonly KeyCombo CtrlEsc = new(KeyModifiers.Ctrl, "Esc");

    /// <summary>
    /// The usual one. Alt + Space and Alt + Esc belong to the desktop on Linux, and Alt with a letter opens a menu in many
    /// apps on both systems.
    /// </summary>
    public static KeyCombo? Standard(ShortcutUse use) => use switch
    {
        ShortcutUse.OnOff => new(KeyModifiers.Ctrl | KeyModifiers.Alt, "B"),
        ShortcutUse.Mute => new(KeyModifiers.Ctrl | KeyModifiers.Alt, "M"),
        // Not Ctrl + Alt + N: with the right Alt key that types a letter on some keyboards ("\u0144").
        ShortcutUse.Notes => new(KeyModifiers.Alt | KeyModifiers.Shift, "N"),
        ShortcutUse.VoiceId => new(KeyModifiers.Alt | KeyModifiers.Shift, "V"),
        ShortcutUse.Talk => HostPlatform.IsLinux ? CtrlShiftSpace : AltSpace,
        ShortcutUse.Stop => HostPlatform.IsLinux ? CtrlEsc : AltEsc,
        _ => null
    };

    // ---------------- saved ----------------

    /// <summary>Saved for "no key". The second is from the list for stopping there was before.</summary>
    public const string None = "None";
    private const string OldNone = "DoubleEscOnly";

    /// <summary>The choices of the lists there were before.</summary>
    private static readonly Dictionary<string, KeyCombo> Old = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AltSpace"] = AltSpace,
        ["CtrlShiftSpace"] = CtrlShiftSpace,
        ["CtrlSpace"] = new(KeyModifiers.Ctrl, "Space"),
        ["AltJ"] = new(KeyModifiers.Alt, "J"),
        ["AltEsc"] = AltEsc,
        ["CtrlEsc"] = CtrlEsc
    };

    private static readonly (KeyModifiers One, string Name)[] All =
        [(KeyModifiers.Ctrl, "Ctrl"), (KeyModifiers.Alt, "Alt"), (KeyModifiers.Shift, "Shift"), (KeyModifiers.Win, "Win")];

    public string Text => string.Join('+', All.Where(m => Modifiers.HasFlag(m.One)).Select(m => m.Name).Append(Key));

    public static KeyCombo? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        if (Old.TryGetValue(text, out var old)) return old;
        var modifiers = KeyModifiers.None;
        string rest = text;
        while (true)
        {
            int index = Array.FindIndex(All, m => rest.StartsWith(m.Name + "+", StringComparison.OrdinalIgnoreCase));
            if (index < 0) break;
            modifiers |= All[index].One;
            rest = rest[(All[index].Name.Length + 1)..];
        }
        return Of(modifiers, rest) is { IsAllowed: true } combo ? combo : null;
    }

    /// <summary>These keys, or null when the key is not one that Benson knows by name.</summary>
    public static KeyCombo? Of(KeyModifiers modifiers, string? key) => KnownKey(key) is { } known ? new KeyCombo(modifiers, known) : null;

    /// <summary>Null when the user wants no key for this.</summary>
    public static KeyCombo? Saved(string? text, ShortcutUse use) =>
        text is not null && (text.Equals(None, StringComparison.OrdinalIgnoreCase) || text.Equals(OldNone, StringComparison.OrdinalIgnoreCase))
            ? null
            : Parse(text) ?? Standard(use);

    // ---------------- shown ----------------

    /// <summary>The keys that type nothing, by the names that both systems press them by, and as they are shown.</summary>
    private static readonly (string Key, string Label)[] Named =
    [
        ("Space", "Space"), ("Enter", "Enter"), ("Tab", "Tab"), ("Esc", "Esc"), ("Backspace", "Backspace"), ("Delete", "Delete"), ("Insert", "Insert"),
        ("Home", "Home"), ("End", "End"), ("PageUp", "Page Up"), ("PageDown", "Page Down"), ("Left", "\u2190"), ("Right", "\u2192"), ("Up", "\u2191"), ("Down", "\u2193")
    ];

    private static string? KnownKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        int named = Array.FindIndex(Named, n => n.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (named >= 0) return Named[named].Key;
        if (IsFunction(key)) return key.ToUpperInvariant();
        return key.Length == 1 && !char.IsWhiteSpace(key[0]) && !char.IsControl(key[0]) && !char.IsSurrogate(key[0]) ? key.ToUpperInvariant() : null;
    }

    private static bool IsFunction(string key) =>
        key.Length is 2 or 3 && key[0] is 'F' or 'f' && key[1] != '0' && int.TryParse(key.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number is >= 1 and <= 24;

    /// <summary>One by one, as they stand on the keyboard: "Alt", "J".</summary>
    public IReadOnlyList<string> Caps => [.. All.Where(m => Modifiers.HasFlag(m.One))
        .Select(m => m.One == KeyModifiers.Win && HostPlatform.IsLinux ? "Super" : m.Name)
        .Append(Array.Find(Named, n => n.Key == Key).Label ?? Key)];

    /// <summary>In words: "Alt + J".</summary>
    public string Name => string.Join(" + ", Caps);

    /// <summary>How to stop Benson. Esc twice always works.</summary>
    public static string StopName(KeyCombo? stop) => stop is null ? "Esc\u00d72" : $"{stop.Name} / Esc\u00d72";

    // ---------------- allowed ----------------

    public bool IsFunctionKey => IsFunction(Key);

    /// <summary>Without one of these the key could not be typed with any more.</summary>
    public bool IsAllowed => IsFunctionKey || (Modifiers & (KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Win)) != 0;

    private static readonly HashSet<KeyCombo> KeptByWindows =
    [
        new(KeyModifiers.Alt, "Tab"), new(KeyModifiers.Alt | KeyModifiers.Shift, "Tab"), new(KeyModifiers.Alt | KeyModifiers.Ctrl, "Tab"),
        new(KeyModifiers.Alt, "F4"), new(KeyModifiers.Ctrl | KeyModifiers.Shift, "Esc"), new(KeyModifiers.Ctrl | KeyModifiers.Alt, "Delete")
    ];

    /// <summary>Windows keeps these, and every key with the Windows key. On Linux the desktop answers when it is asked for the key.</summary>
    public bool IsUsedBySystem => !HostPlatform.IsLinux && (Modifiers.HasFlag(KeyModifiers.Win) || KeptByWindows.Contains(this));

    /// <summary>Allowed, but apps have such keys themselves, or they type something.</summary>
    public string? Warning =>
        Modifiers == KeyModifiers.Ctrl && !IsFunctionKey && Key != "Esc"
            ? $"Apps use keys like {Name} themselves. They will not get this one while {AssistantName.Current} is open."
        : null;

    public static string Label(ShortcutUse use) => use switch
    {
        ShortcutUse.OnOff => $"Turn {AssistantName.Current} on or off",
        ShortcutUse.Mute => "Mute the microphone",
        ShortcutUse.Notes => "Take notes",
        ShortcutUse.VoiceId => VoiceIdText.KeyTitle,
        ShortcutUse.Talk => $"Talk to {AssistantName.Current}",
        ShortcutUse.Stop => "Stop",
        _ => "Push to talk"
    };

    /// <summary>Why this cannot be the key for <paramref name="use"/>, or null. The keys there were stay then.</summary>
    public string? ProblemFor(ShortcutUse use, IReadOnlyDictionary<ShortcutUse, KeyCombo> others, Func<KeyCombo, bool> isFree)
    {
        if (!IsAllowed) return "Hold Ctrl or Alt as well, or choose a function key.";
        foreach (var (other, combo) in others)
            if (other != use && combo == this) return $"{Name} is already the key for \u201c{Label(other)}\u201d.";
        if (IsUsedBySystem) return $"Windows uses {Name} itself. Choose another one.";
        return others.GetValueOrDefault(use) == this || isFree(this) ? null : TakenText;
    }

    public string TakenText => $"Another app has {Name}. Choose another one.";

    // ---------------- pressed ----------------

    /// <summary>
    /// These modifiers and no others are held. On many keyboards the right Alt key is AltGr, which Windows reports as Ctrl and
    /// Alt together: it is there to type characters.
    /// </summary>
    public static bool AreHeld(KeyModifiers wanted, KeyModifiers held, bool isRightAltDown) =>
        held == wanted && !(isRightAltDown && held.HasFlag(KeyModifiers.Ctrl | KeyModifiers.Alt));

    // ---------------- pressed by Benson ----------------

    private static readonly TimeSpan OwnPressLasts = TimeSpan.FromSeconds(0.5);

    /// <summary>
    /// Keys that Benson just pressed in an app are not for Benson. <paramref name="presses"/> has what it pressed, and each one counts once.
    /// </summary>
    public static bool IsOwnPress(KeyCombo combo, DateTime now, List<(KeyCombo Combo, DateTime At)> presses)
    {
        presses.RemoveAll(p => now - p.At > OwnPressLasts);
        int index = presses.FindIndex(p => p.Combo == combo);
        if (index < 0) return false;
        presses.RemoveAt(index);
        return true;
    }
}

/// <summary>
/// A shortcut's key that is held down: the system repeats it as if it were pressed again and again, and that is one press.
/// </summary>
public sealed class HeldKey
{
    /// <summary>The longest pause before the first repeat that a system can be set to, and some. After it, the release was missed.</summary>
    public const long LongestPauseMs = 1_500;
    private int _key = -1;
    private long _at;

    public void Down(int key, long nowMs) => (_key, _at) = (key, nowMs);

    public void Up(int key)
    {
        if (key == _key) _key = -1;
    }

    public bool Repeats(int key, long nowMs)
    {
        if (key != _key || nowMs - _at > LongestPauseMs) return false;
        _at = nowMs;
        return true;
    }
}

/// <summary>A shortcut in the settings file. Anything that is not text reads as "not chosen".</summary>
internal sealed class SavedKeysConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return reader.GetString();
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}
