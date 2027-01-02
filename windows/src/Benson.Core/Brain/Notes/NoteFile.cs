using System.Globalization;
using System.Net;
using System.Text;
using Benson.Core.State;

namespace Benson.Core.Brain;

/// <summary>The notes as a file of the user's, once they press Save.</summary>
public static class NoteFile
{
    private const int LongestTitle = 60;

    /// <summary>As a PDF, which every computer and phone shows as it is meant. As text where none can be made.</summary>
    /// <param name="print">Makes a PDF of the card at a path. The app has it, each system in its own way.</param>
    /// <returns>The path, or null when nothing could be written.</returns>
    public static async Task<string?> SaveAsync(NoteCard card, Func<NoteCard, string, Task<bool>>? print, string? folder = null)
    {
        if (print is not null && Free(card, ".pdf", folder) is { } path)
        {
            try
            {
                if (await print(card, path).ConfigureAwait(false) && File.Exists(path)) return path;
            }
            catch (Exception e) when (e is not OutOfMemoryException) { }
        }
        return Save(card, folder);
    }

    /// <summary>The page for whoever prints it with a browser.</summary>
    public static string Html(NoteCard card)
    {
        var page = new StringBuilder("<!doctype html><meta charset=\"utf-8\"><style>@page{margin:20mm 18mm}body{font:11pt/1.5 'Segoe UI',system-ui,sans-serif;color:#15161a;margin:0}")
            .Append("h1{font-size:20pt;line-height:1.25;margin:0}h2{font-size:10pt;font-weight:600;color:#6b6f7a;margin:16pt 0 4pt;break-after:avoid}h1+h2{margin-top:3pt;font-weight:400}p{margin:0 0 6pt}ul{margin:0;padding-left:16pt}li{margin:0 0 3pt}</style>");
        bool isInList = false;
        foreach (var part in card.Page())
        {
            if (isInList != (part.Kind == NotePartKind.Point)) page.Append((isInList = !isInList) ? "<ul>" : "</ul>");
            string tag = part.Kind switch { NotePartKind.Title => "h1", NotePartKind.Head => "h2", NotePartKind.Point => "li", _ => "p" };
            page.Append($"<{tag}>{WebUtility.HtmlEncode(part.Text)}</{tag}>");
        }
        return page.ToString();
    }

    /// <summary>A name in the folder that nobody has.</summary>
    private static string? Free(NoteCard card, string ending, string? folder)
    {
        try
        {
            folder = Folder(folder);
            Directory.CreateDirectory(folder);
            string name = $"{Plain(card.Title)}, {card.MadeAt.LocalDateTime.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}";
            return Enumerable.Range(1, 99).Select(n => Path.Combine(folder, n == 1 ? name + ending : $"{name} {n}{ending}")).FirstOrDefault(static path => !File.Exists(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { return null; }
    }

    private static string Folder(string? folder) => folder ?? (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) is { Length: > 0 } documents ? documents : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <returns>The path, or null when it could not be written.</returns>
    public static string? Save(NoteCard card, string? folder = null)
    {
        if (Free(card, ".md", folder) is not { } path) return null;
        try
        {
            // A file of that name is somebody's, and never written over.
            using var file = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write));
            file.Write(card.Whole);
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { }
        return null;
    }

    /// <summary>The model chose the title, so nothing in it may lead to another folder.</summary>
    private static string Plain(string title)
    {
        string plain = string.Join(' ', new string([.. title.Select(static c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c) ? ' ' : c)]).Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
        if (plain.Length > LongestTitle) plain = plain[..LongestTitle].TrimEnd();
        return plain.Length == 0 ? "Notes" : plain;
    }
}
