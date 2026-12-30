namespace Benson.Linux.Platform.Tools;

/// <summary>The folder for downloads, which has another name in other languages and may lie anywhere.</summary>
internal static class DownloadsFolder
{
    public static string Find()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } own ? own : Path.Combine(home, ".config");
        try { return Named(File.ReadLines(Path.Combine(config, "user-dirs.dirs")), home) ?? Path.Combine(home, "Downloads"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Path.Combine(home, "Downloads"); }
    }

    /// <summary>From the lines of user-dirs.dirs. Null when they name none, or the home folder itself, which stands for "none".</summary>
    internal static string? Named(IEnumerable<string> lines, string home)
    {
        const string key = "XDG_DOWNLOAD_DIR=";
        if (lines.LastOrDefault(static line => line.TrimStart().StartsWith(key, StringComparison.Ordinal)) is not { } line) return null;
        string folder = line.Trim()[key.Length..].Trim('"').Replace("$HOME", home, StringComparison.Ordinal).TrimEnd('/');
        return folder.StartsWith('/') && folder != home.TrimEnd('/') ? folder : null;
    }
}
