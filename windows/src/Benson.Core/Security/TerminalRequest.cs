namespace Benson.Core.Security;

/// <summary>
/// Whether the user's own command names the terminal a step would open. After web content Benson asks before it opens
/// one, because a page could be behind it; when the user just said "put my terminal on the right", they are. Only opening
/// is settled here: what is typed into the terminal is judged by its own rules.
/// </summary>
internal static class TerminalRequest
{
    /// <summary>Names of terminals, and what people call each.</summary>
    private static readonly Dictionary<string, string[]> SpokenNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cmd"] = ["command prompt", "cmd"],
        ["command prompt"] = ["command prompt", "cmd"],
        ["powershell"] = ["powershell", "power shell"],
        ["powershell 7"] = ["powershell", "power shell"],
        ["pwsh"] = ["powershell", "power shell"],
        ["windows powershell"] = ["powershell", "power shell"],
        ["windowspowershell"] = ["powershell", "power shell"],
        ["git bash"] = ["git bash", "bash"],
        ["terminal"] = [], ["windowsterminal"] = [], ["windows terminal"] = [], ["wt"] = [], ["wsl"] = ["wsl"], ["ubuntu"] = ["ubuntu"],
        ["iterm"] = ["iterm"], ["iterm2"] = ["iterm"], ["warp"] = ["warp"], ["ghostty"] = ["ghostty"], ["alacritty"] = ["alacritty"],
        ["kitty"] = ["kitty"], ["hyper"] = ["hyper"], ["wezterm"] = ["wezterm"], ["tabby"] = ["tabby"],
        ["gnome-terminal"] = [], ["gnome terminal"] = [], ["konsole"] = ["konsole", "console"], ["xterm"] = ["xterm"],
        ["tilix"] = ["tilix"], ["terminator"] = ["terminator"], ["xfce4-terminal"] = [], ["mate-terminal"] = [],
        ["lxterminal"] = [], ["qterminal"] = [], ["guake"] = ["guake"], ["yakuake"] = ["yakuake"], ["kgx"] = ["console"],
        ["ptyxis"] = ["ptyxis"], ["x-terminal-emulator"] = []
    };

    /// <param name="command">The user's current words, never page content.</param>
    public static bool IsNamed(string? command, string app)
    {
        if (string.IsNullOrWhiteSpace(command) || !SpokenNames.TryGetValue(app.Trim(), out var names)) return false;
        var words = SubmitPolicy.Words(command.Replace("\u2019", "'").Replace("'", string.Empty), keepDigits: true);
        bool named = false;
        foreach (string name in names.Append("terminal"))
        {
            string[] parts = name.Split(' ');
            for (int i = 0; i + parts.Length <= words.Count; i++)
            {
                if (!words.Skip(i).Take(parts.Length).SequenceEqual(parts)) continue;
                if (SubmitPolicy.IsHeldBack(words, i)) return false;
                named = true;
            }
        }
        return named;
    }
}
