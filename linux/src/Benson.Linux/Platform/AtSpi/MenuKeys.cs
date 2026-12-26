using Benson.Linux.Platform.Input;

namespace Benson.Linux.Platform.AtSpi;

/// <summary>Turns the shortcut that an app publishes for a menu command into the words that Benson presses keys by.</summary>
public static class MenuKeys
{
    private static readonly Dictionary<string, string> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Page_Up"] = "pageup", ["Page_Down"] = "pagedown", ["Prior"] = "pageup", ["Next"] = "pagedown", ["BackSpace"] = "backspace",
        ["bracketleft"] = "[", ["bracketright"] = "]", ["equal"] = "=", ["minus"] = "-", ["slash"] = "/", ["comma"] = ",", ["period"] = ".", ["asciitilde"] = "tilde", ["Esc"] = "escape", ["Ins"] = "insert", ["Del"] = "delete",
        ["PgUp"] = "pageup", ["PgDown"] = "pagedown", ["Enter"] = "return", ["KP_Enter"] = "return"
    };

    /// <summary>
    /// GTK, LibreOffice and Qt give "mnemonic;path;shortcut", of which only the last part works without opening the menu:
    /// "s;&lt;Alt&gt;f:a;&lt;Primary&gt;s" is Ctrl + S. Null when there is none, or a key that Benson cannot press.
    /// LibreOffice puts the underlined letter in place of a key that it has no word for ("p;&lt;Alt&gt;ip;&lt;Control&gt;p" where
    /// Ctrl + Return is meant), so a shortcut with that letter is not told either.
    /// </summary>
    public static string? Shortcut(string? published)
    {
        if (string.IsNullOrWhiteSpace(published)) return null;
        var parts = published.Split(';');
        string keys = parts[^1].Trim();
        if (keys.Length == 0) return null;

        var held = new List<string>();
        while (keys.StartsWith('<') && keys.IndexOf('>') is > 0 and var end)
        {
            if (!Hold(keys[1..end])) return null;
            keys = keys[(end + 1)..];
        }
        // Qt writes "Ctrl+Shift+O". A plus sign at the end is the key itself.
        while (keys.IndexOf('+') is > 0 and var plus && plus < keys.Length - 1)
        {
            if (!Hold(keys[..plus])) return null;
            keys = keys[(plus + 1)..];
        }
        string key = Named.TryGetValue(keys, out string? name) ? name : keys.ToLowerInvariant();
        if (!KeySyms.TryMapKey(key, out _)) return null;
        if (parts.Length > 1 && string.Equals(key, parts[0].Trim(), StringComparison.OrdinalIgnoreCase)) return null;
        // A letter alone is the one underlined in the menu. Pressed without the menu it would be typed.
        if (held.Count == 0 && key.Length == 1) return null;
        // Qt tells the underlined letter as "Alt+F" when a command has no shortcut of its own. That opens a menu.
        if (held is ["alt"] && key.Length == 1) return null;
        return string.Join('+', new[] { "ctrl", "alt", "super", "shift" }.Where(held.Contains).Append(key));

        bool Hold(string modifier)
        {
            string? known = modifier.Trim().ToLowerInvariant() switch
            {
                "primary" or "control" or "ctrl" or "ctl" => "ctrl",
                "alt" or "mod1" => "alt",
                "shift" => "shift",
                "super" or "meta" => "super",
                _ => null
            };
            if (known is null) return false;
            held.Add(known);
            return true;
        }
    }
}
