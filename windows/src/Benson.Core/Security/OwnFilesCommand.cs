using System.Text;
using System.Text.RegularExpressions;
using Benson.Core.Brain;

namespace Benson.Core.Security;

/// <summary>
/// Commands that open one of the user's own documents, or search their files for what they spoke of, and do nothing else.
/// Nobody has to be asked about them. The same rules as <c>OwnFilesCommand</c> on the Mac, for the shell of each system.
/// </summary>
internal static class OwnFilesCommand
{
    /// <summary>A program and what it is given, as the shell would start it.</summary>
    /// <param name="IsPiped">It reads what the part before it says.</param>
    internal sealed record Part(List<string> Words, bool IsPiped = false);

    /// <summary>What is known of a file or folder on the disk.</summary>
    /// <param name="IsFolder">Null when nothing is there.</param>
    /// <param name="IsFromTheWeb">It was downloaded, or nobody can tell.</param>
    internal sealed record Disk(Func<string, bool?> IsFolder, Func<string, bool> IsFromTheWeb)
    {
        public static readonly Disk Real = new(
            path => Directory.Exists(path) ? true : File.Exists(path) ? !IsHidden(path) ? false : null : null,
            path => !OperatingSystem.IsWindows() || HasMarkOfTheWeb(path));

        private static bool IsHidden(string path)
        {
            try { return OperatingSystem.IsWindows() && (File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0; }
            catch { return true; }
        }

        /// <summary>Windows marks what came from the internet. Only a clear "there is no mark" counts as none.</summary>
        private static bool HasMarkOfTheWeb(string path)
        {
            try
            {
                using var mark = new FileStream(path + ":Zone.Identifier", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch { return true; }
        }
    }

    // ---------------- opening ----------------

    /// <summary>
    /// Pictures, sound, films, plain text and office documents: what an app shows and does not run. The kinds that the Mac
    /// takes for these, without those that hold macros or a program of their own.
    /// </summary>
    private static readonly HashSet<string> ShownOnly = new(StringComparer.OrdinalIgnoreCase)
    {
        "pdf", "txt", "text", "md", "markdown", "log", "csv", "tsv", "json", "rtf", "epub",
        "docx", "dotx", "xls", "xlsx", "xlt", "xltx", "ppt", "pptx", "pps", "ppsx", "pot", "potx",
        "png", "jpg", "jpeg", "jpe", "gif", "bmp", "tif", "tiff", "webp", "heic", "heif", "avif", "ico", "psd", "raw", "dng", "cr2", "nef", "arw", "jxl", "jp2", "tga", "exr",
        "mp3", "m4a", "aac", "wav", "flac", "ogg", "oga", "opus", "wma", "aif", "aiff", "amr", "mid", "midi",
        "mp4", "m4v", "mov", "avi", "mkv", "webm", "wmv", "flv", "mpg", "mpeg", "3gp", "m2ts", "ogv"
    };

    /// <summary>
    /// The system's own command for opening something, with a document or a folder of the user's. It comes up in plain sight,
    /// and nothing runs by it.
    /// </summary>
    public static bool OpensADocument(string command, bool onWindows, string? home = null, Disk? disk = null)
    {
        if (PartsOf(command, onWindows) is not [{ Words: var words }] || Opened(words, onWindows) is not { } raw) return false;
        disk ??= Disk.Real;
        if (OwnPath(raw, onWindows, home, disk) is not { } path) return false;
        if (disk.IsFolder(path) == true) return true;
        string kind = Path.GetExtension(path.Replace('\\', '/')).TrimStart('.');
        // A page can hold a script. One the user made is theirs.
        if (kind.Equals("html", StringComparison.OrdinalIgnoreCase) || kind.Equals("htm", StringComparison.OrdinalIgnoreCase)) return !disk.IsFromTheWeb(path);
        return ShownOnly.Contains(kind);
    }

    /// <summary>What the command opens, or null when it is no command that only opens one thing.</summary>
    private static string? Opened(List<string> words, bool onWindows)
    {
        if (!onWindows) return words switch { ["xdg-open", var it] => it, ["gio", "open", var it] => it, _ => null };
        string program = words[0].ToLowerInvariant();
        string? named = words is [_, var option, _] ? option.ToLowerInvariant() : null;
        string? what = program switch
        {
            // PowerShell writes out "~" for its own commands only.
            "start" or "start-process" when words.Count == 2 || named == "-filepath" => words[^1].StartsWith('~') ? null : words[^1],
            "ii" or "invoke-item" when words.Count == 2 || named is "-path" or "-literalpath" => words[^1],
            // It takes a comma for the end of a name.
            "explorer" or "explorer.exe" when words.Count == 2 => words[1].Contains(',') || words[1].StartsWith('~') ? null : words[1],
            _ => null
        };
        // A star or a bracket is a pattern to some of them, and could mean another file.
        return what?.IndexOfAny(['*', '?', '[', ']', '`']) >= 0 ? null : what;
    }

    // ---------------- searching ----------------

    /// <summary>
    /// A search through folders of the user's for something they spoke of. Reading a file they spoke of is no question either.
    /// </summary>
    /// <param name="said">The user's own words, never those of a page.</param>
    public static bool Searches(string command, string said, bool onWindows, string? home = null, Disk? disk = null)
    {
        if (PartsOf(command, onWindows) is not { } parts) return false;
        bool IsOwn(string place) => OwnPath(place, onWindows, home, disk ?? Disk.Real) is not null;
        return onWindows ? SearchesOnWindows(parts, said, IsOwn) : SearchesWithGrep(parts, said, IsOwn);
    }

    private static bool SearchesWithGrep(List<Part> parts, string said, Func<string, bool> isOwn)
    {
        if (parts[0].Words[0] is not ("grep" or "egrep" or "fgrep") || !parts.Skip(1).All(p => p.IsPiped && LookUpCommand.OnlyPicks(p.Words))) return false;
        string? pattern = null;
        var places = new List<string>();
        var rest = new Queue<string>(parts[0].Words.Skip(1));
        while (rest.TryDequeue(out string? word))
        {
            if (word.StartsWith("--", StringComparison.Ordinal))
            {
                if (!new[] { "--include=", "--exclude=", "--exclude-dir=" }.Any(option => word.StartsWith(option, StringComparison.Ordinal))) return false;
            }
            else if (word.StartsWith('-'))
            {
                // How to look and what to show of it: "-rniE", "-m 5", "-C2". "-f" would read the words from a file.
                string letters = string.Concat(word.Skip(1).TakeWhile(static c => !char.IsAsciiDigit(c))), number = word[(letters.Length + 1)..];
                bool takesNumber = letters.Length > 0 && letters[^1] is 'm' or 'A' or 'B' or 'C';
                if (letters.Length == 0 || !(takesNumber ? letters[..^1] : letters).All("rRniIElLcowFHhsqa".Contains)) return false;
                if (takesNumber)
                {
                    if (!int.TryParse(number.Length > 0 ? number : rest.TryDequeue(out string? next) ? next : string.Empty, out _)) return false;
                }
                else if (number.Length > 0) return false;
            }
            else if (pattern is null) pattern = word;
            else places.Add(word);
        }
        return pattern is not null && places.Count > 0 && places.All(isOwn) && SpeaksOf(pattern, said);
    }

    /// <summary>"findstr", or PowerShell's own "Select-String", alone or behind a list of files.</summary>
    private static bool SearchesOnWindows(List<Part> parts, string said, Func<string, bool> isOwn)
    {
        string program = parts[0].Words[0].ToLowerInvariant();
        // Only the first few of what was found.
        if (parts.Count > 1 && parts[^1].Words is [var select, var first, var count] && select.ToLowerInvariant() is "select-object" or "select" &&
            first.Equals("-first", StringComparison.OrdinalIgnoreCase) && int.TryParse(count, out _)) parts = parts[..^1];
        // A bracket stands for any one of the letters in it, so words in there are none.
        bool Speaks(string pattern) => !pattern.Contains('[') && SpeaksOf(pattern, said);
        bool IsOwnPlace(string place)
        {
            int end = place.LastIndexOfAny(['\\', '/']);
            return place.IndexOfAny(['[', ']', '`']) < 0 && isOwn(end > 2 && place.AsSpan(end).IndexOfAny('*', '?') >= 0 ? place[..end] : place);
        }

        if (program is "findstr" or "findstr.exe")
        {
            if (parts.Count != 1) return false;
            var wanted = new List<string>();
            var others = new List<string>();
            foreach (string word in parts[0].Words.Skip(1))
            {
                // Behind a word with a space in it, a last \ would take the next word along.
                if (word.EndsWith('\\')) return false;
                if (word.StartsWith("/c:", StringComparison.OrdinalIgnoreCase)) wanted.Add(word[3..]);
                else if (word.StartsWith('/'))
                {
                    // Not "/f:" and "/g:", which read more from a file, and not "/v", which shows everything else.
                    if (word.Length == 1 || !word.Skip(1).All(static c => "belrsixnmop".Contains(char.ToLowerInvariant(c)))) return false;
                }
                else others.Add(word);
            }
            if (wanted.Count == 0 && others.Count > 0)
            {
                // Without "/c:" any one of the words is enough.
                wanted.AddRange(others[0].Split(' ', StringSplitOptions.RemoveEmptyEntries));
                others.RemoveAt(0);
            }
            return wanted.Count > 0 && others.Count > 0 && wanted.All(Speaks) && others.All(IsOwnPlace);
        }

        var listed = new List<string>();
        if (program is "get-childitem" or "gci" or "dir" or "ls")
        {
            if (parts.Count != 2 || Read(parts[0], ["-recurse", "-file"], ["-path", "-literalpath", "-filter", "-include", "-erroraction", "-ea"]) is not { } list) return false;
            foreach (var (option, value) in list)
            {
                if (option is "-filter" or "-include") { if (value.IndexOfAny(['\\', '/', ':']) >= 0) return false; }
                else if (option is "-erroraction" or "-ea") { if (value.ToLowerInvariant() is not ("silentlycontinue" or "ignore")) return false; }
                else listed.Add(value);
            }
            if (listed.Count != 1) return false;
            parts = parts[1..];
        }
        if (parts.Count != 1 || parts[0].Words[0].ToLowerInvariant() is not ("select-string" or "sls") ||
            Read(parts[0], ["-simplematch", "-list", "-casesensitive"], ["-pattern", "-path", "-literalpath"]) is not { } search) return false;
        var patterns = search.Where(static s => s.Option == "-pattern").Select(static s => s.Value).ToList();
        var bare = search.Where(static s => s.Option.Length == 0).Select(static s => s.Value).ToList();
        if (patterns.Count == 0 && bare.Count > 0)
        {
            patterns.Add(bare[0]);
            bare.RemoveAt(0);
        }
        var searched = search.Where(static s => s.Option is "-path" or "-literalpath").Select(static s => s.Value).Concat(bare).ToList();
        return patterns.Count == 1 && searched.Count + listed.Count == 1 && searched.Concat(listed).All(IsOwnPlace) && Speaks(patterns[0]);
    }

    /// <summary>The options of a PowerShell command that have a value, and the words without one. Null when it has any other.</summary>
    private static List<(string Option, string Value)>? Read(Part part, string[] plain, string[] withValue)
    {
        var read = new List<(string, string)>();
        for (int i = 1; i < part.Words.Count; i++)
        {
            string word = part.Words[i], low = word.ToLowerInvariant();
            if (!word.StartsWith('-')) read.Add((string.Empty, word));
            else if (withValue.Contains(low) && i + 1 < part.Words.Count) read.Add((low, part.Words[++i]));
            else if (!plain.Contains(low)) return null;
        }
        return read;
    }

    /// <summary>Everything the pattern would find has something of what was said in it: "phone.track|track.*phone" for "phone tracking".</summary>
    internal static bool SpeaksOf(string pattern, string said)
    {
        static List<string> Words(string text) =>
            [.. new string([.. text.ToLowerInvariant().Select(static c => char.IsLetter(c) ? c : ' ')]).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(static w => w.Length > 2)];
        var spoken = Words(said);
        return pattern.Split('|').All(way => Words(way).Any(wanted => spoken.Any(word => word == wanted ||
            Math.Min(word.Length, wanted.Length) > 3 && (word.StartsWith(wanted, StringComparison.Ordinal) || wanted.StartsWith(word, StringComparison.Ordinal)))));
    }

    // ---------------- the files ----------------

    /// <summary>
    /// The full path of something that is there and belongs to the user, or null: not outside their folder, not hidden, not
    /// where keys, mails or settings are kept.
    /// </summary>
    private static string? OwnPath(string raw, bool onWindows, string? home, Disk disk)
    {
        bool isWhole = onWindows ? raw is [_, ':', '\\' or '/', ..] || raw.StartsWith("~\\", StringComparison.Ordinal) || raw.StartsWith("~/", StringComparison.Ordinal)
            : raw.StartsWith('/') || raw.StartsWith('~');
        // Behind a link, ".." is somewhere else than it looks. A second colon names something inside a file.
        if (!isWhole || raw.Split('/', '\\').Contains("..") || (onWindows && raw.LastIndexOf(':') > 1)) return null;
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (FileTools.NormalizedPath(raw, home) is not { } path || disk.IsFolder(path) is null || FileTools.ReadBlockReason(path) is not null) return null;
        string own = (FileTools.NormalizedPath(home) ?? home).TrimEnd('/', '\\');
        if (own.Length == 0 || path.Length <= own.Length + 1 || path[own.Length] is not ('/' or '\\') ||
            !path.StartsWith(own, onWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return null;
        string[] folders = path[(own.Length + 1)..].Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        // What apps keep for themselves is in there.
        return folders.Length == 0 || folders.Any(static f => f.StartsWith('.')) || folders[0].ToLowerInvariant() is "appdata" or "library" or "snap" ? null : path;
    }

    // ---------------- what the shell makes of it ----------------

    /// <summary>
    /// The programs a command line starts, each with its words. Null when the shell would do anything besides: write a file,
    /// run a second command, fill in a star or a name. Output that is thrown away is left out.
    /// </summary>
    internal static List<Part>? PartsOf(string command, bool onWindows) => onWindows ? PowerShellParts(command) : BashParts(command);

    private static readonly Regex ThrownAway = new(@"(?<=\s)(?:[12&]?>\s?/dev/null|2>&1)(?=\s|$)");

    private static List<Part>? BashParts(string command)
    {
        string kept = ThrownAway.Replace(command.Trim(' ', '\t'), " ");
        List<Part> parts = [new([])];
        StringBuilder? word = null;
        char quote = '\0';
        bool isLiteral = false;
        void End()
        {
            if (word is not null) parts[^1].Words.Add(word.ToString());
            word = null;
        }
        foreach (char sign in kept)
        {
            if (sign is '\n' or '\r' or '\0' or '\v' or '\f' or '\u0085' or '\u2028' or '\u2029') return null;
            // In quotes and behind a backslash the shell leaves a tilde as it is, so it would not mean the home folder.
            if ((isLiteral || quote != '\0') && sign == '~' && word is not { Length: > 0 }) return null;
            if (isLiteral)
            {
                (word ??= new()).Append(sign);
                isLiteral = false;
            }
            else if (quote != '\0')
            {
                if (sign == quote) quote = '\0';
                else if (quote == '"' && sign is '$' or '`' or '\\' or '!') return null;
                else word!.Append(sign);
            }
            else
            {
                switch (sign)
                {
                    case ' ' or '\t': End(); break;
                    case '\'' or '"':
                        quote = sign;
                        word ??= new();
                        break;
                    case '\\': isLiteral = true; break;
                    case '|':
                        End();
                        if (parts[^1].Words.Count == 0) return null;
                        parts.Add(new([], IsPiped: true));
                        break;
                    case '~' when word is null: word = new("~"); break;
                    case '=' when word is null: return null;
                    case '~' or '&' or ';' or '>' or '<' or '$' or '`' or '*' or '?' or '(' or ')' or '{' or '}' or '[' or ']' or '!' or '#' or '^' or '%': return null;
                    default: (word ??= new()).Append(sign); break;
                }
            }
        }
        End();
        if (quote != '\0' || isLiteral || parts.Any(static p => p.Words.Count == 0)) return null;
        // Only "~/…" is the user's own folder, "~name" is another one's.
        return parts.Any(static p => p.Words.Any(static w => w.StartsWith('~') && w != "~" && !w.StartsWith("~/", StringComparison.Ordinal))) ? null : parts;
    }

    /// <summary>
    /// PowerShell takes the curly quotes for quotes and long dashes for dashes, and ends a word where a quote that began it
    /// ends. Whatever it might read in another way is turned down. A star it leaves to the program.
    /// </summary>
    private static List<Part>? PowerShellParts(string command)
    {
        string line = command.Trim(' ', '\t');
        List<Part> parts = [new([])];
        for (int i = 0; i < line.Length;)
        {
            char sign = line[i];
            if (sign is ' ' or '\t') { i++; continue; }
            if (sign == '|')
            {
                if (parts[^1].Words.Count == 0) return null;
                parts.Add(new([], IsPiped: true));
                i++;
                continue;
            }
            bool beganQuoted = sign is '\'' or '"';
            var word = new StringBuilder();
            while (i < line.Length && line[i] is not (' ' or '\t' or '|'))
            {
                sign = line[i];
                if (sign is '\'' or '"')
                {
                    int end = line.IndexOf(sign, i + 1);
                    if (end < 0) return null;
                    string inside = line[(i + 1)..end];
                    if (inside.Any(IsReadInAnotherWay) || (sign == '"' && inside.IndexOfAny(['$', '`']) >= 0)) return null;
                    word.Append(inside);
                    i = end + 1;
                    // Two quotes in a row are one that belongs to the text.
                    if (i < line.Length && (line[i] is '\'' or '"' || (beganQuoted && line[i] is not (' ' or '\t' or '|')))) return null;
                }
                else if (IsReadInAnotherWay(sign) || ",;&<>(){}[]@#$%^!=`".Contains(sign)) return null;
                else
                {
                    word.Append(sign);
                    i++;
                }
            }
            parts[^1].Words.Add(word.ToString());
        }
        return parts.Any(static p => p.Words.Count == 0 || p.Words[0].Length == 0) ? null : parts;
    }

    private static bool IsReadInAnotherWay(char sign) =>
        char.IsControl(sign) || (char.IsWhiteSpace(sign) && sign != ' ') || sign is >= '\u2013' and <= '\u2015' or >= '\u2018' and <= '\u201E';
}
