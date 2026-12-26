using System.Text.RegularExpressions;

namespace Benson.Core.Accessibility;

/// <summary>The text of an entry in a classic Windows menu: "Save &amp;As...", a tab, "Ctrl+Shift+S".</summary>
public static partial class MenuText
{
    /// <summary>The name without the mark of the underlined letter, and the shortcut as <c>hotkey</c> takes it.</summary>
    public static (string Name, string? Shortcut) Split(string text)
    {
        int tab = text.IndexOfAny(['\t', '\b']);
        string name = tab >= 0 ? text[..tab] : text;
        // Japanese and Chinese menus have the letter in brackets behind the name: "File(&F)".
        name = LetterInBrackets().Replace(name, string.Empty).Replace("&&", "\0", StringComparison.Ordinal).Replace("&", string.Empty, StringComparison.Ordinal).Replace('\0', '&');
        return (ControlTree.Clean(name), tab >= 0 ? Shortcut(text[(tab + 1)..]) : null);
    }

    /// <summary>"Open Folder... Ctrl+K Ctrl+O" is called "Open Folder...". A name that is nothing but keys stays.</summary>
    public static string WithoutKeys(string name) => KeysAtTheEnd().Replace(name, string.Empty);

    /// <summary>"Ctrl+Shift+S" as "ctrl+shift+s". Null when it is none, or has a key that Benson cannot press.</summary>
    public static string? Shortcut(string? shown)
    {
        string keys = (shown ?? string.Empty).Trim();
        var held = new HashSet<string>();
        // A plus sign at the end is the key itself.
        while (keys.IndexOf('+') is > 0 and var plus && plus < keys.Length - 1)
        {
            string? modifier = keys[..plus].Trim().ToLowerInvariant() switch
            {
                "ctrl" or "control" => "ctrl",
                "alt" => "alt",
                "shift" => "shift",
                "win" or "windows" => "win",
                _ => null
            };
            if (modifier is null) return null;
            held.Add(modifier);
            keys = keys[(plus + 1)..].Trim();
        }
        string? key = keys.ToLowerInvariant() switch
        {
            "del" or "delete" => "delete",
            "ins" or "insert" => "insert",
            "esc" or "escape" => "escape",
            "enter" or "return" => "enter",
            "pgup" or "page up" or "pageup" => "pageup",
            "pgdn" or "pgdown" or "page down" or "pagedown" => "pagedown",
            "backspace" or "bksp" => "backspace",
            "space" or "spacebar" => "space",
            "left" or "left arrow" => "left",
            "right" or "right arrow" => "right",
            "up" or "up arrow" => "up",
            "down" or "down arrow" => "down",
            "tab" or "home" or "end" or "pause" => keys.ToLowerInvariant(),
            { Length: 1 } one when char.IsAsciiLetterOrDigit(one[0]) || "-=[]\\;',./`".Contains(one[0], StringComparison.Ordinal) => one,
            { Length: 2 or 3 } f when f[0] == 'f' && int.TryParse(f.AsSpan(1), out int number) && number is >= 1 and <= 24 => f,
            _ => null
        };
        // A letter alone, or with Alt, is the underlined one. Pressed without the menu it would be typed, or open a menu.
        if (key is null || (key.Length == 1 && !held.Overlaps(["ctrl", "win"]))) return null;
        return string.Join('+', new[] { "ctrl", "alt", "win", "shift" }.Where(held.Contains).Append(key));
    }

    // What is held, in the languages that name it otherwise, then a plus sign and a key. In a sequence the second key can stand alone.
    [GeneratedRegex(@"(?<=\S)(?:\s+(?:(?:Ctrl|Control|Strg|Alt|AltGr|Shift|Umschalt|Maj|Win|Windows|Cmd|Meta|Super)\+)+(?:\+|[^\s+]+)(?:\s+\S)?|\s+F(?:[1-9]|1[0-9]|2[0-4]))+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KeysAtTheEnd();

    [GeneratedRegex(@"\s*\(&\w\)")]
    private static partial Regex LetterInBrackets();
}
