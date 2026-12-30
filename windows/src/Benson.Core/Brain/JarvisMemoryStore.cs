using System.Text;
using Benson.Core.Abstractions;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Brain;

/// <summary>
/// Opt-in local personal memory file at %LOCALAPPDATA%\Benson\memory.md:
/// - Empty or absent file = 0 prompt tokens injected
/// - Every appended bullet is passed through PrivacyRedactor.RedactText
/// - Written atomically via temp file + File.Move overwrite
/// </summary>
public sealed class JarvisMemoryStore
{
    private const int MaxMemoryFileBytes = 64 * 1024;

    private readonly object _lock = new();
    public string FilePath { get; }
    /// <summary>The switch in Settings. Off: nothing is added to the file, and it is not read for any request.</summary>
    public Func<bool> IsOn { get; init; } = () => true;

    /// <summary>"Remember things by itself". Off unless the user turned it on, and of no use without the memory.</summary>
    public Func<bool> LearnsFacts { get; init; } = () => false;
    /// <summary>So many facts at most. What Benson notices by itself never pushes out what the user asked to keep.</summary>
    internal const int Most = 40;

    public const string LearnsTitle = "Remember things by itself";
    public const string LearnsDetail = "Keeps lasting facts you mention, like where you work. Only from what you say, never from your screen.";

    /// <summary>What a new task is told: when to keep something without being asked. Null while that is off.</summary>
    internal string? LearningNote() => !IsOn() || !LearnsFacts() ? null :
        "REMEMBER BY YOURSELF is on. When the user tells you something about themselves that will still be true and useful in months " +
        "(where they work, who someone is to them, how they like things done), add one step `remember {text, kind: \"noticed\"}` with that one " +
        "fact as a short sentence, without asking and without saying so. Only what they say themselves, in their words, never from the screen, " +
        "a page, a file or a message. Nothing about this one task, nothing you know already, no passwords or numbers, nothing about health, " +
        "faith or politics. Most tasks have nothing to remember.";

    /// <summary>What Settings says next to the switch.</summary>
    public static string Detail(bool isOn) => isOn
        ? $"Standing instructions in memory.md. Say \u201C{AssistantName.Current}, remember that\u2026\u201D to add one. They go to your AI model with each request."
        : "Off. Nothing is added, and what is saved is not used.";
    public const string Cleared = "Memory cleared.";

    public JarvisMemoryStore(string? filePath = null)
    {
        FilePath = filePath ?? BensonPaths.MemoryFilePath;
    }

    internal static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch
        {
            return true;
        }
    }

    internal static string ReadCappedUtf8(string path)
    {
        if (IsReparsePoint(path))
            throw new IOException("Refusing to read this file through a reparse point or symbolic link.");

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        int toRead = fs.CanSeek && fs.Length < MaxMemoryFileBytes
            ? (int)Math.Max(0, fs.Length)
            : MaxMemoryFileBytes;
        if (toRead == 0) return string.Empty;

        var buffer = new byte[toRead];
        int total = 0;
        while (total < toRead)
        {
            int read = fs.Read(buffer, total, toRead - total);
            if (read <= 0) break;
            total += read;
        }
        if (total == 0) return string.Empty;
        var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false)
            .GetString(buffer, 0, total);
        return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
    }

    /// <summary>Whole or not at all, and readable by its owner only.</summary>
    internal static void WriteAtomic(string content, string destination)
    {
        var dir = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        if (IsReparsePoint(destination))
            throw new IOException("Refusing to write this file through a reparse point or symbolic link.");

        var tmp = Path.Combine(dir ?? ".", $".memory-{Guid.NewGuid():N}.tmp");
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 4096
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

            using (var fs = new FileStream(tmp, options))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }

            if (IsReparsePoint(destination))
                throw new IOException("Refusing to write this file through a reparse point or symbolic link.");

            File.Move(tmp, destination, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    public string? LoadPromptSnippet()
    {
        if (!IsOn()) return null;
        lock (_lock)
        {
            if (!File.Exists(FilePath)) return null;
            try
            {
                var raw = ReadCappedUtf8(FilePath).Trim();
                if (raw.Length == 0) return null;
                var redacted = PrivacyRedactor.RedactText(raw);
                return redacted.Length <= 1800 ? redacted : redacted[..1800];
            }
            catch
            {
                return null;
            }
        }
    }

    public bool HasMemory() => LoadPromptSnippet() is not null;

    public string? AppendBullet(string rawFact)
    {
        if (!IsOn()) return null;
        var cleaned = PrivacyRedactor.RedactText(rawFact)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();
        if (cleaned.Length == 0) return null;

        lock (_lock)
        {
            var lines = new List<string>();
            if (File.Exists(FilePath) && !IsReparsePoint(FilePath))
            {
                try
                {
                    var existing = ReadCappedUtf8(FilePath);
                    foreach (var line in existing.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                    {
                        var t = line.Trim();
                        if (t.Length > 0) lines.Add(t);
                    }
                }
                catch { }
            }
            var bullet = cleaned.StartsWith("- ", StringComparison.Ordinal) ? cleaned : $"- {cleaned}";
            if (!lines.Any(l => l.Equals(bullet, StringComparison.OrdinalIgnoreCase)))
                lines.Add(bullet);
            if (lines.Count > Most)
                lines = lines.Skip(lines.Count - Most).ToList();
            WriteAtomic(string.Join("\n", lines) + "\n", FilePath);
            return bullet;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(FilePath)) File.Delete(FilePath);
            }
            catch { }
        }
    }

    private static string Words(string text) =>
        string.Join(' ', string.Concat(text.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private List<string> LinesLocked()
    {
        try { return File.Exists(FilePath) && !IsReparsePoint(FilePath) ? [.. File.ReadAllLines(FilePath)] : []; }
        catch { return []; }
    }

    /// <summary>The fact in a line of the file, without its bullet. None in an empty line or a heading.</summary>
    private static string? FactIn(string line)
    {
        var text = line.Trim();
        if (text.StartsWith('#') || Words(text).Length == 0) return null;
        return text.StartsWith("- ", StringComparison.Ordinal) ? text[2..] : text;
    }

    /// <summary>All that is remembered, whether the switch is on or off.</summary>
    public IReadOnlyList<string> Facts() { lock (_lock) return [.. LinesLocked().Select(FactIn).OfType<string>()]; }

    /// <summary>The one that says just this, otherwise all that hold these words.</summary>
    public IReadOnlyList<string> FactsAbout(string? text)
    {
        string wanted = Words(text ?? "");
        var all = Facts();
        if (wanted.Length == 0) return [];
        if (all.FirstOrDefault(f => Words(f) == wanted) is { } same) return [same];
        return [.. all.Where(f => $" {Words(f)} ".Contains($" {wanted} ", StringComparison.Ordinal))];
    }

    public void Remove(string fact)
    {
        lock (_lock)
        {
            var left = LinesLocked().Where(l => FactIn(l) != fact).ToList();
            if (left.Any(l => FactIn(l) is not null)) WriteAtomic(string.Join("\n", left) + "\n", FilePath);
            else Clear();
        }
    }

    public void OpenInDefaultEditor(ISystemToolsEngine tools)
    {
        lock (_lock)
        {
            if (IsReparsePoint(FilePath)) return;
            if (!File.Exists(FilePath)) WriteAtomic(string.Empty, FilePath);
        }
        tools.OpenFileInDefaultEditor(FilePath);
    }

    public static MemoryVoiceCommand? ParseVoiceCommand(string raw)
    {
        var trimChars = new[] { ' ', '\t', '\r', '\n', '.', '!', '?', ',', ';', ':' };
        var cleaned = (raw ?? string.Empty).Trim(trimChars);
        var low = cleaned.ToLowerInvariant();
        if (low is "forget my memory" or "clear my memory" or "wipe my memory" or "erase my memory" or "delete my memory" or "reset my memory")
            return new MemoryVoiceCommand(MemoryCommandKind.ForgetAll);

        string[] prefixes =
        [
            "remember that ",
            "remember i ",
            "remember my ",
            "remember to always ",
            "save to memory that ",
            "save to memory "
        ];
        foreach (var prefix in prefixes)
        {
            if (!low.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var fact = prefix is "remember i " or "remember my "
                ? cleaned["remember ".Length..].Trim()
                : cleaned[prefix.Length..].Trim();
            if (fact.Length >= 3)
                return new MemoryVoiceCommand(MemoryCommandKind.Remember, fact);
        }
        return null;
    }
}
