using System.Text.RegularExpressions;

namespace Benson.Linux.Platform.AtSpi;

/// <summary>
/// Where the document in a window is on disk, for apps that show only its name. Most Linux apps note what they open in
/// one list, so the name in the title and that list together give the file.
/// </summary>
internal sealed partial class RecentFiles(string? list = null)
{
    private const long LargestList = 8_000_000;
    private readonly string _list = list ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "recently-used.xbel");
    private readonly object _lock = new();
    private DateTime _readAt;
    /// <summary>The newest last.</summary>
    private List<string> _paths = [];

    /// <summary>The file that <paramref name="title"/> names: "beds.pptx - LibreOffice Impress". Null when none in the list has a name that stands there.</summary>
    public string? NamedIn(string title)
    {
        // A name has an ending. Without one it could be any word.
        if (!title.Contains('.')) return null;
        lock (_lock)
        {
            Read();
            return _paths.FindLast(p => Path.GetFileName(p) is { Length: >= 4 } name && name.LastIndexOf('.') > 0 && Stands(name, title));
        }
    }

    /// <summary>"a.txt" is not in "data.txt - Editor".</summary>
    private static bool Stands(string name, string title)
    {
        int at = title.IndexOf(name, StringComparison.Ordinal);
        return at >= 0 && (at == 0 || !char.IsLetterOrDigit(title[at - 1])) && (at + name.Length == title.Length || !char.IsLetterOrDigit(title[at + name.Length]));
    }

    private void Read()
    {
        try
        {
            var file = new FileInfo(_list);
            if (!file.Exists || file.Length > LargestList || file.LastWriteTimeUtc == _readAt) return;
            _readAt = file.LastWriteTimeUtc;
            _paths = [.. Bookmark().Matches(File.ReadAllText(_list))
                .Select(m => (Path: Uri.TryCreate(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value), UriKind.Absolute, out var a) && a.IsFile ? a.LocalPath : null, At: m.Groups[2].Value))
                .Where(m => m.Path is not null).OrderBy(m => m.At, StringComparer.Ordinal).Select(m => m.Path!)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [GeneratedRegex("<bookmark href=\"(file://[^\"]+)\"[^>]*?(?:visited|modified)=\"([^\"]+)\"")]
    private static partial Regex Bookmark();
}
