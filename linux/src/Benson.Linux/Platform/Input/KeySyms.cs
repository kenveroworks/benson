using Benson.Core.Abstractions;

namespace Benson.Linux.Platform.Input;

/// <summary>
/// Maps Benson's key names (the same names the Windows app accepts) to X keysyms. Pure and unit-tested;
/// the X11 and portal input backends both type through keysyms.
/// </summary>
public static class KeySyms
{
    public const uint ShiftL = 0xffe1;
    public const uint ControlL = 0xffe3;
    public const uint AltL = 0xffe9;
    public const uint SuperL = 0xffeb;
    public const uint ControlR = 0xffe4;
    public const uint AltR = 0xffea;
    public const uint IsoLevel3Shift = 0xfe03;
    public const uint Return = 0xff0d;
    public const uint Escape = 0xff1b;
    public const uint Space = 0x0020;
    public const uint CapsLock = 0xffe5;
    public const uint F13 = 0xffca;

    public const uint XF86AudioLowerVolume = 0x1008FF11;
    public const uint XF86AudioMute = 0x1008FF12;
    public const uint XF86AudioRaiseVolume = 0x1008FF13;
    public const uint XF86AudioPlay = 0x1008FF14;
    public const uint XF86AudioPrev = 0x1008FF16;
    public const uint XF86AudioNext = 0x1008FF17;
    public const uint XF86MonBrightnessUp = 0x1008FF02;
    public const uint XF86MonBrightnessDown = 0x1008FF03;

    /// <summary>Modifier names map to the left-hand keys. cmd and command mean Ctrl, as on Windows, so Mac-style shortcuts stay safe.</summary>
    public static bool TryMapModifier(string token, out uint keysym)
    {
        switch ((token ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "ctrl" or "control" or "⌃" or "cmd" or "command" or "⌘":
                keysym = ControlL; return true;
            case "alt" or "opt" or "option" or "⌥":
                keysym = AltL; return true;
            case "shift" or "⇧":
                keysym = ShiftL; return true;
            case "win" or "windows" or "meta" or "super":
                keysym = SuperL; return true;
            default:
                keysym = 0; return false;
        }
    }

    /// <summary>Named keys and single characters. Letters map to their lowercase keysym.</summary>
    public static bool TryMapKey(string token, out uint keysym)
    {
        keysym = 0;
        if (string.IsNullOrEmpty(token)) return false;
        string raw = token.Trim();
        if (raw.Length == 0)
        {
            // A literal space token.
            if (token.Length > 0 && token[0] == ' ') { keysym = Space; return true; }
            return false;
        }
        string t = raw.ToLowerInvariant();

        if (t.Length is >= 2 and <= 3 && t[0] == 'f' && int.TryParse(t.AsSpan(1), out int fNum) && fNum is >= 1 and <= 24)
        {
            keysym = 0xffbe + (uint)(fNum - 1);
            return true;
        }

        switch (t)
        {
            case "enter" or "return": keysym = Return; return true;
            case "tab": keysym = 0xff09; return true;
            case "space" or "spacebar": keysym = Space; return true;
            case "backspace" or "bksp": keysym = 0xff08; return true;
            case "delete" or "del" or "forwarddelete": keysym = 0xffff; return true;
            case "escape" or "esc": keysym = Escape; return true;
            case "up" or "arrowup": keysym = 0xff52; return true;
            case "down" or "arrowdown": keysym = 0xff54; return true;
            case "left" or "arrowleft": keysym = 0xff51; return true;
            case "right" or "arrowright": keysym = 0xff53; return true;
            case "home": keysym = 0xff50; return true;
            case "end": keysym = 0xff57; return true;
            case "pageup" or "pgup": keysym = 0xff55; return true;
            case "pagedown" or "pgdn": keysym = 0xff56; return true;
            case "insert" or "ins": keysym = 0xff63; return true;
            case "printscreen" or "prtsc" or "prtscn" or "print": keysym = 0xff61; return true;
            case "capslock" or "caps": keysym = CapsLock; return true;
            case "pause" or "break": keysym = 0xff13; return true;
            case "menu" or "contextmenu" or "apps": keysym = 0xff67; return true;
            case "minus": keysym = '-'; return true;
            case "equal" or "equals": keysym = '='; return true;
            case "plus": keysym = '+'; return true;
            case "lbracket": keysym = '['; return true;
            case "rbracket": keysym = ']'; return true;
            case "backslash": keysym = '\\'; return true;
            case "semicolon": keysym = ';'; return true;
            case "quote" or "apostrophe": keysym = '\''; return true;
            case "comma": keysym = ','; return true;
            case "period" or "dot": keysym = '.'; return true;
            case "slash": keysym = '/'; return true;
            case "grave" or "backtick": keysym = '`'; return true;
            case "tilde": keysym = '~'; return true;
            case "volumeup": keysym = XF86AudioRaiseVolume; return true;
            case "volumedown": keysym = XF86AudioLowerVolume; return true;
            case "volumemute" or "mute": keysym = XF86AudioMute; return true;
            case "playpause" or "play": keysym = XF86AudioPlay; return true;
            case "nexttrack": keysym = XF86AudioNext; return true;
            case "prevtrack" or "previoustrack": keysym = XF86AudioPrev; return true;
        }

        if (TryMapModifier(t, out keysym)) return true;

        // Single character (letters lowercased so chords like ctrl+C do not add Shift).
        if (raw.Length == 1 || (raw.Length == 2 && char.IsSurrogatePair(raw[0], raw[1])))
        {
            int cp = char.ConvertToUtf32(raw, 0);
            if (cp is >= 'A' and <= 'Z') cp += 'a' - 'A';
            keysym = ForCodePoint(cp);
            return keysym != 0;
        }
        return false;
    }

    /// <summary>What a key stands for, by the first sign on it: its name in the words of <see cref="TryMapKey"/>, and whether it writes something. Null for one that says nothing.</summary>
    /// <param name="numLock">The number pad writes digits then, and moves the cursor otherwise.</param>
    public static (string Name, bool Writes)? Meaning(uint keysym, bool numLock)
    {
        // The number pad has keysyms of its own for the same keys.
        if (keysym is >= 0xff95 and <= 0xff9f)
        {
            if (numLock) return ("digit", true);
            keysym = keysym switch { 0xff95 => 0xff50, 0xff96 => 0xff51, 0xff97 => 0xff52, 0xff98 => 0xff53, 0xff99 => 0xff54, 0xff9a => 0xff55, 0xff9b => 0xff56, 0xff9c => 0xff57, 0xff9e => 0xff63, 0xff9f => 0xffff, _ => 0 };
        }
        if (keysym is >= 0xffbe and <= 0xffd5) return ($"f{keysym - 0xffbe + 1}", false);
        return keysym switch
        {
            Return or 0xff8d => ("enter", false),
            0xff09 or 0xfe20 => ("tab", false),
            Escape => ("escape", false),
            0xff50 => ("home", false), 0xff57 => ("end", false), 0xff55 => ("pageup", false), 0xff56 => ("pagedown", false),
            0xff51 => ("left", false), 0xff52 => ("up", false), 0xff53 => ("right", false), 0xff54 => ("down", false), 0xff63 => ("insert", false),
            0xff08 => ("backspace", true), 0xffff => ("delete", true), Space => ("space", true),
            >= 'A' and <= 'Z' => (((char)(keysym + 32)).ToString(), true),
            > 0x20 and < 0x7f or >= 0xa0 and <= 0xff => (((char)keysym).ToString(), true),
            // Dead keys, the signs of the number pad, and every other alphabet.
            >= 0xfe50 and <= 0xfe93 or >= 0xff80 and <= 0xffbd or > 0xff and < 0xfd00 or >= 0x01000100 and <= 0x0110ffff => ("sign", true),
            _ => null
        };
    }

    /// <summary>The name that X and the desktop portal have for a key, such as "F5", "Page_Up" or "semicolon".</summary>
    public static string XkbName(uint keysym) => keysym switch
    {
        >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' => ((char)keysym).ToString(),
        >= 0xffbe and <= 0xffd5 => $"F{keysym - 0xffbe + 1}",
        Space => "space",
        Escape => "Escape",
        Return => "Return",
        0xff09 => "Tab",
        0xff08 => "BackSpace",
        0xffff => "Delete",
        0xff63 => "Insert",
        0xff50 => "Home",
        0xff57 => "End",
        0xff55 => "Page_Up",
        0xff56 => "Page_Down",
        0xff51 => "Left",
        0xff52 => "Up",
        0xff53 => "Right",
        0xff54 => "Down",
        '-' => "minus",
        '=' => "equal",
        '[' => "bracketleft",
        ']' => "bracketright",
        '\\' => "backslash",
        ';' => "semicolon",
        '\'' => "apostrophe",
        ',' => "comma",
        '.' => "period",
        '/' => "slash",
        '`' => "grave",
        _ => $"U{(keysym >= 0x01000000 ? keysym - 0x01000000 : keysym):X4}"
    };

    /// <summary>
    /// Keysym for a Unicode code point: Latin-1 printable characters use their code point,
    /// newline and tab use Return and Tab, everything else uses the Unicode keysym range (0x01000000 + code point).
    /// </summary>
    public static uint ForCodePoint(int codePoint)
    {
        if (codePoint == '\n' || codePoint == '\r') return Return;
        if (codePoint == '\t') return 0xff09;
        if (codePoint == 0x08) return 0xff08;
        if (codePoint < 0x20 || codePoint == 0x7f) return 0;
        if (codePoint <= 0x7e) return (uint)codePoint;
        if (codePoint is >= 0xa0 and <= 0xff) return (uint)codePoint;
        if (codePoint > 0x10ffff) return 0;
        return 0x01000000u + (uint)codePoint;
    }

    /// <summary>
    /// Splits a chord such as ["ctrl+shift+t"] into modifier keysyms and key keysyms, using the shared chord parser.
    /// Unknown tokens are skipped.
    /// </summary>
    public static (List<uint> Modifiers, List<uint> Keys) ParseChord(IReadOnlyList<string> keys)
    {
        var mods = new List<uint>(4);
        var regular = new List<uint>(2);
        if (keys is null || keys.Count == 0) return (mods, regular);
        foreach (string token in InputChordParser.ParseChordTokens(keys))
        {
            if (InputChordParser.IsModifier(token))
            {
                if (TryMapModifier(token, out uint m) && !mods.Contains(m)) mods.Add(m);
            }
            else if (TryMapKey(token, out uint k))
            {
                regular.Add(k);
            }
        }
        return (mods, regular);
    }

    /// <summary>Keysyms Benson uses for each media key on Linux.</summary>
    public static uint ForMediaKey(MediaKeyKind kind) => kind switch
    {
        MediaKeyKind.VolumeUp => XF86AudioRaiseVolume,
        MediaKeyKind.VolumeDown => XF86AudioLowerVolume,
        MediaKeyKind.VolumeMute => XF86AudioMute,
        MediaKeyKind.PlayPause => XF86AudioPlay,
        MediaKeyKind.NextTrack => XF86AudioNext,
        MediaKeyKind.PreviousTrack => XF86AudioPrev,
        MediaKeyKind.BrightnessUp => XF86MonBrightnessUp,
        MediaKeyKind.BrightnessDown => XF86MonBrightnessDown,
        _ => 0
    };

    /// <summary>Text split into code points (surrogate pairs kept together), with CRLF and CR normalized to LF.</summary>
    public static IEnumerable<int> CodePoints(string text)
    {
        if (string.IsNullOrEmpty(text)) yield break;
        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        for (int i = 0; i < normalized.Length; i++)
        {
            char c = normalized[i];
            if (char.IsHighSurrogate(c) && i + 1 < normalized.Length && char.IsLowSurrogate(normalized[i + 1]))
            {
                yield return char.ConvertToUtf32(c, normalized[i + 1]);
                i++;
            }
            else if (!char.IsSurrogate(c))
            {
                yield return c;
            }
        }
    }
}
