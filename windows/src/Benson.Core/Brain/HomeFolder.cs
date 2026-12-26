namespace Benson.Core.Brain;

/// <summary>
/// The prompt asks the model to write "~" for the home folder, so that it never guesses a user name. A shell knows that sign,
/// and so do most file dialogs. A field for a folder among an app's settings does not: it keeps "~/Desktop" as the name of a
/// folder that does not exist. There Benson writes the whole path.
/// </summary>
public static class HomeFolder
{
    private static readonly string[] Signs = ["~/", "~\\", "%USERPROFILE%\\", "%USERPROFILE%/"];

    /// <summary>The text with the home folder's own path. Null when it is no path in the home folder, or the user has said it like that.</summary>
    /// <param name="request">What the user asked for, in their words.</param>
    public static string? WrittenOut(string? text, string request, string? home = null)
    {
        string path = (text ?? string.Empty).Trim();
        if (path.Contains('\n') || Signs.FirstOrDefault(s => path.StartsWith(s, StringComparison.OrdinalIgnoreCase)) is not { } sign || request.Contains(sign, StringComparison.OrdinalIgnoreCase)) return null;
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length == 0) return null;
        char separator = home.Contains('\\') ? '\\' : '/';
        return home.TrimEnd('/', '\\') + separator + path[sign.Length..].Replace(separator == '\\' ? '/' : '\\', separator);
    }
}
