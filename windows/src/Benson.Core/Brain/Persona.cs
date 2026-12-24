using System.Text;
using System.Text.RegularExpressions;
using Benson.Core.Abstractions;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>
/// How Benson words its replies: a personality, and what it calls the person. Both are empty unless chosen, and then
/// nothing is added to any request. Neither changes what Benson does or when it asks.
/// </summary>
public enum Persona
{
    None,
    Butler,
    Cheerful,
    Blunt,
    /// <summary>The person's own text, in persona.md.</summary>
    Own
}

public static partial class Personas
{
    public const int LongestName = 40;
    private const int LongestStyle = 1_200;

    public const string Heading = "HOW TO TALK (the user's choice; it changes only the wording of `say`: same actions, same questions, same length, and `say` stays empty where it would be):";

    public static IReadOnlyList<Persona> All { get; } = [Persona.None, Persona.Butler, Persona.Cheerful, Persona.Blunt, Persona.Own];

    public static string DisplayName(this Persona persona) => persona == Persona.Own ? "My own" : persona.ToString();

    /// <summary>Ready-made styles; null for none and for the person's own.</summary>
    public static string? Style(this Persona persona) => persona switch
    {
        Persona.Butler => "Speak like an unflappable English butler: courteous, precise and quietly witty.",
        Persona.Cheerful => "Speak like an upbeat friend: warm and lively, without gushing.",
        Persona.Blunt => "Speak bluntly: no pleasantries, the plainest words that answer, dry humour welcome.",
        _ => null
    };

    /// <summary>A saved choice; one this version does not know is none.</summary>
    public static Persona Parse(string? saved) =>
        Enum.TryParse<Persona>(saved, ignoreCase: true, out var persona) && Enum.IsDefined(persona) ? persona : Persona.None;

    /// <summary>One short line, whatever was typed or pasted.</summary>
    public static string CleanName(string? typed)
    {
        string oneLine = Breaks().Replace(typed ?? string.Empty, " ").Replace("\"", string.Empty, StringComparison.Ordinal).Trim();
        return Shortened(oneLine, LongestName).Trim();
    }

    /// <summary>What goes with the first message of a request, or null when nothing was chosen.</summary>
    public static string? Prompt(Persona persona, string? callMe, Func<string?> ownStyle)
    {
        var lines = new List<string>();
        string name = CleanName(callMe);
        if (name.Length > 0) lines.Add($"Call the user \"{name}\" where it sounds natural, not in every reply.");
        string style = (persona == Persona.Own ? ownStyle() : persona.Style())?.Trim() ?? string.Empty;
        if (style.Length > 0) lines.Add(Shortened(style, LongestStyle));
        return lines.Count == 0 ? null : string.Join("\n", lines.Prepend(Heading));
    }

    private static string Shortened(string text, int length)
    {
        if (text.Length <= length) return text;
        return text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
    }

    [GeneratedRegex(@"[\s\p{C}]+")]
    private static partial Regex Breaks();
}

/// <summary><c>persona.md</c>, beside memory.md: the person's own personality for Benson. Read only while "My own" is chosen.</summary>
public sealed partial class PersonaFile(string? path = null)
{
    private const int MostBytes = 64 * 1024;

    public string FilePath { get; } = path ?? BensonPaths.PersonaFilePath;

    /// <summary>Written to a new file. Notes in &lt;!-- --&gt; are for the person and are never sent.</summary>
    public const string Starter = """
        <!-- How should Benson talk? Write it below in plain words, for example:
        Speak like a calm ship's computer from an old film. Now and then, a dry joke.
        It changes only how Benson words its replies, never what it does. -->

        """;

    public string? Style()
    {
        try
        {
            using var file = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bytes = new byte[(int)Math.Min(file.Length, MostBytes)];
            int read = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            string text = Notes().Replace(Encoding.UTF8.GetString(bytes, 0, read).TrimStart('\uFEFF'), string.Empty).Trim();
            return text.Length == 0 ? null : PrivacyRedactor.RedactText(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Makes the file, readable only by its owner, if there is none.</summary>
    public void CreateIfMissing()
    {
        try
        {
            if (Path.GetDirectoryName(FilePath) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var file = new FileStream(FilePath, options);
            file.Write(Encoding.UTF8.GetBytes(Starter));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void OpenInDefaultEditor(ISystemToolsEngine tools)
    {
        CreateIfMissing();
        tools.OpenFileInDefaultEditor(FilePath);
    }

    [GeneratedRegex(@"<!--[\s\S]*?(-->|\z)")]
    private static partial Regex Notes();
}
