using System.Text;
using System.Text.RegularExpressions;

namespace Benson.Core.Security;

/// <summary>
/// A command that does nothing but read pages of the web: which addresses it asks for, and the files among the temporary ones
/// that it keeps them in. When the user has allowed one, the next command that only reads the same page tells the outside
/// nothing new, so it is no second question. The same rules as on the Mac, and PowerShell's own words for it on Windows.
/// <para>
/// It has to be certain. Whatever a shell might read in another way than this does is no <see cref="PageRead"/>, and is asked
/// about.
/// </para>
/// </summary>
internal sealed class PageRead
{
    private readonly HashSet<string> _asks = new(StringComparer.Ordinal), _writes = new(StringComparer.Ordinal), _reads = new(StringComparer.Ordinal);

    /// <summary>The addresses, each with what else goes out with it.</summary>
    public IReadOnlySet<string> Asks => _asks;
    /// <summary>The files it puts something in.</summary>
    public IReadOnlySet<string> Writes => _writes;
    /// <summary>The files it reads and has not written itself.</summary>
    public IReadOnlySet<string> Reads => _reads;

    /// <summary>Null when it does anything else.</summary>
    public static PageRead? Of(string command, bool onWindows, Func<Uri, bool> isPublic)
    {
        if ((onWindows ? PowerShellParts(command) : Parts(command)) is not { } parts) return null;
        var read = new PageRead();
        foreach (var part in parts)
        {
            string program = part.Words[0];
            var words = part.Words.Skip(1).ToList();
            bool isKnown = onWindows ? read.Shell(program.ToLowerInvariant(), words, part.IsPiped, isPublic)
                : program == "curl" ? !part.IsPiped && read.Curl(words, isPublic, onWindows) : read.Picks(program, words, part.IsPiped);
            if (!isKnown || !part.WritesTo.All(read.Keep)) return null;
        }
        return read._asks.Count > 0 || read._reads.Count > 0 ? read : null;
    }

    /// <summary>Whether it does only what was allowed before. A file that is there and is not from such a command stays as it is.</summary>
    public bool IsCoveredBy(PageRead allowed, Func<string, bool>? isNew = null) =>
        _asks.IsSubsetOf(allowed._asks) && _reads.All(file => allowed._reads.Contains(file) || allowed._writes.Contains(file)) &&
        _writes.All(file => allowed._writes.Contains(file) || (isNew ?? IsNew)(file));

    public void Add(PageRead other)
    {
        _asks.UnionWith(other._asks);
        _writes.UnionWith(other._writes);
        _reads.UnionWith(other._reads);
    }

    private static bool IsNew(string path)
    {
        // A link that leads nowhere is there too.
        try { return !File.Exists(path) && !Directory.Exists(path) && new FileInfo(path).LinkTarget is null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // ---------------- what the parts of it do ----------------

    private static readonly Regex TemporaryFile = new(@"\A/tmp/[A-Za-z0-9][A-Za-z0-9_-]{0,80}(\.(html?|txt|json|xml|md|csv))?\z");
    private static readonly Regex AddressOfAPage = new(@"\Ahttps?://[^\s\[\]{}\\""]+\z");
    private static readonly Regex WhatToTell = new(@"\A(%\{[a-z_]+\}|[ :]|\\n)*\z");
    private static readonly Regex Amount = new(@"\A\+?[0-9]+\z");
    private static readonly Regex Lines = new(@"\A[0-9]+(,([0-9]+|\$))?p\z");

    /// <summary>Output that goes nowhere, or into a plain file right among the temporary ones.</summary>
    private bool Keep(string path)
    {
        if (path == "/dev/null") return true;
        if (!TemporaryFile.IsMatch(path)) return false;
        _writes.Add(path);
        return true;
    }

    private static string? PageAt(string word, Func<Uri, bool> isPublic) =>
        AddressOfAPage.IsMatch(word) && Uri.TryCreate(word, UriKind.Absolute, out var url) && url.UserInfo.Length == 0 && isPublic(url)
            ? word.EndsWith('/') ? word[..^1] : word : null;

    private void Ask(string address, List<string> sent) => _asks.Add(string.Join('\n', [address, .. sent.Order(StringComparer.Ordinal)]));

    private bool Curl(List<string> words, Func<Uri, bool> isPublic, bool onWindows)
    {
        string? address = null;
        var sent = new List<string>();
        for (int i = 0; i < words.Count; i++)
        {
            string word = words[i];
            if (!word.StartsWith('-'))
            {
                if (address is not null || PageAt(word, isPublic) is not { } page) return false;
                address = page;
                continue;
            }
            char option;
            string? value = null;
            switch (word)
            {
                case "--silent" or "--show-error" or "--location" or "--fail" or "--compressed" or "--include" or "--head" or "--verbose": continue;
                case "--output": option = 'o'; break;
                case "--max-time" or "--connect-timeout": option = 'm'; break;
                case "--user-agent": option = 'A'; break;
                case "--header": option = 'H'; break;
                case "--write-out": option = 'w'; break;
                default:
                    // Letters may stand together, and the last of them may have its value right behind it.
                    string letters = word[1..].TrimStart('s', 'S', 'L', 'f', 'i', 'I', 'v', 'g');
                    if (letters.Length == 0)
                    {
                        if (word.Length > 1) continue;
                        return false;
                    }
                    option = letters[0];
                    if (letters.Length > 1) value = letters[1..];
                    break;
            }
            if (value is null && ++i < words.Count) value = words[i];
            if (value is null) return false;
            switch (option)
            {
                case 'o' when value == "-" || !onWindows && Keep(value): break;
                case 'm' when value.Length > 0 && value.All(char.IsAsciiDigit): break;
                // What browsers call themselves, and nothing more, says nothing.
                case 'A': if (value != "Mozilla/5.0") sent.Add("A " + value); break;
                case 'H' when !value.StartsWith('@'): sent.Add("H " + value); break;
                case 'w' when WhatToTell.IsMatch(value): break;
                default: return false;
            }
        }
        if (address is null) return false;
        Ask(address, sent);
        return true;
    }

    /// <summary>What picks from a page: the letters that stand alone, and those that a value belongs to.</summary>
    private static readonly Dictionary<string, (string Alone, string WithValue)> Pickers = new(StringComparer.Ordinal)
    {
        ["grep"] = ("ivcnowxEFqPahH", "ABCme"), ["head"] = ("", "nc"), ["tail"] = ("", "nc"), ["wc"] = ("lwmc", ""), ["cat"] = ("n", ""), ["sort"] = ("nruhf", ""),
        ["uniq"] = ("cdiu", ""), ["cut"] = ("s", "dfcb"), ["tr"] = ("dsc", ""), ["sed"] = ("nE", ""), ["echo"] = ("", "")
    };

    private bool Picks(string program, List<string> words, bool isPiped)
    {
        if (!Pickers.TryGetValue(program, out var letters)) return false;
        var others = new List<string>();
        bool hasPattern = false;
        for (int i = 0; i < words.Count; i++)
        {
            string word = words[i];
            if (!word.StartsWith('-') || word == "-" || program == "echo")
            {
                others.Add(word);
                continue;
            }
            if (program is "head" or "tail" or "grep" && word.Skip(1).All(char.IsAsciiDigit)) continue;
            for (int at = 1; at < word.Length; at++)
            {
                char letter = word[at];
                if (letters.Alone.Contains(letter)) continue;
                if (!letters.WithValue.Contains(letter)) return false;
                string? value = at + 1 < word.Length ? word[(at + 1)..] : ++i < words.Count ? words[i] : null;
                if (value is null) return false;
                if (letter == 'e') hasPattern = true;
                else if (program != "cut" && !Amount.IsMatch(value)) return false;
                break;
            }
        }
        if (program == "echo") return true;
        if (program == "tr") return isPiped;
        if (program == "sed" || program == "grep" && !hasPattern)
        {
            if (others.Count == 0 || program == "sed" && !Lines.IsMatch(others[0])) return false;
            others.RemoveAt(0);
        }
        // The second one would be written to.
        if (program == "uniq" && others.Count > 1 || !isPiped && others.Count == 0) return false;
        foreach (string file in others)
        {
            if (!TemporaryFile.IsMatch(file)) return false;
            if (!_writes.Contains(file)) _reads.Add(file);
        }
        return true;
    }

    // ---------------- PowerShell's own ----------------

    private bool Shell(string program, List<string> words, bool isPiped, Func<Uri, bool> isPublic)
    {
        // A quote inside a word does not reach a program as it stands there.
        if (program == "curl.exe") return !isPiped && !words.Any(static w => w.Contains('"') || w.Contains('\\')) && Curl(words, isPublic, onWindows: true);
        bool asks = program is "invoke-webrequest" or "iwr" or "invoke-restmethod" or "irm";
        if (!asks && (!isPiped || program is not ("select-object" or "select" or "select-string" or "sls" or "out-string" or "measure-object" or "measure"))) return false;
        string? address = null;
        var sent = new List<string>();
        int others = 0;
        for (int i = 0; i < words.Count; i++)
        {
            string word = words[i], option = word.ToLowerInvariant();
            if (!word.StartsWith('-'))
            {
                if (asks && address is null) { if ((address = PageAt(word, isPublic)) is null) return false; }
                // The words to look for. A second one would be a file.
                else if (asks || program is not ("select-string" or "sls") || ++others > 1) return false;
                continue;
            }
            if ((asks ? option is "-usebasicparsing" : program switch
                {
                    "select-string" or "sls" => option is "-allmatches" or "-simplematch" or "-casesensitive",
                    "out-string" => option is "-stream",
                    "measure-object" or "measure" => option is "-line" or "-word" or "-character",
                    _ => false
                })) continue;
            if (++i >= words.Count) return false;
            string value = words[i];
            if (value.StartsWith('-')) return false;
            bool isKnown = asks ? option switch
                {
                    "-uri" => address is null && (address = PageAt(value, isPublic)) is not null,
                    "-timeoutsec" => value.All(char.IsAsciiDigit),
                    "-method" => value.Equals("get", StringComparison.OrdinalIgnoreCase),
                    "-useragent" => true,
                    _ => false
                }
                : program switch
                {
                    "select-object" or "select" => option is "-first" or "-last" or "-skip" && value.All(char.IsAsciiDigit) || option is "-expandproperty" && value.All(char.IsAsciiLetter),
                    "select-string" or "sls" => option is "-pattern" && ++others == 1 || option is "-context" && value.All(char.IsAsciiDigit),
                    "out-string" => option is "-width" && value.All(char.IsAsciiDigit),
                    _ => false
                };
            if (!isKnown) return false;
            if (option == "-useragent" && value != "Mozilla/5.0") sent.Add("A " + value);
        }
        if (!asks) return true;
        if (isPiped || address is null) return false;
        Ask(address, sent);
        return true;
    }

    // ---------------- the words of it ----------------

    private sealed class Part
    {
        public List<string> Words { get; } = [];
        public List<string> WritesTo { get; } = [];
        /// <summary>It gets what the command before it says.</summary>
        public bool IsPiped { get; init; }
    }

    private static bool IsPlain(char c) => char.IsAsciiLetterOrDigit(c) || "_./:,@+-%".Contains(c);

    /// <summary>
    /// Bare words of plain signs, words in quotes that hold nothing for the shell, and what joins commands or sends their output
    /// to a file. Null for anything else.
    /// </summary>
    private static List<Part>? Parts(string command)
    {
        command = command.Trim(' ');
        if (command.Any(static c => c < ' ' && c != '\t' || c == '\x7f')) return null;
        var parts = new List<Part>();
        var part = new Part();
        var word = new StringBuilder();
        bool hasWord = false, isBare = true, toFile = false;
        void EndWord()
        {
            if (!hasWord) return;
            (toFile ? part.WritesTo : part.Words).Add(word.ToString());
            word.Clear();
            (hasWord, isBare, toFile) = (false, true, false);
        }
        // False when there is nothing before what ends it, or no file behind a ">".
        bool EndPart(bool isPiped = false)
        {
            EndWord();
            if (toFile || part.Words.Count == 0) return false;
            parts.Add(part);
            part = new Part { IsPiped = isPiped };
            return true;
        }
        int i = 0;
        char Next(int ahead = 0) => i + ahead < command.Length ? command[i + ahead] : '\0';
        while (i < command.Length)
        {
            char c = command[i++];
            switch (c)
            {
                case ' ' or '\t': EndWord(); break;
                case '\'':
                    int end = command.IndexOf('\'', i);
                    if (end < 0) return null;
                    word.Append(command, i, end - i);
                    (hasWord, isBare, i) = (true, false, end + 1);
                    break;
                case '"':
                    (hasWord, isBare) = (true, false);
                    while (true)
                    {
                        if (i >= command.Length) return null;
                        char inside = command[i++];
                        if (inside == '"') break;
                        if (inside == '`' || inside == '$' && Next() != '"') return null;
                        if (inside == '\\')
                        {
                            char hidden = Next();
                            if (hidden is '\0' or '$' or '`') return null;
                            i++;
                            if (hidden is not ('"' or '\\')) word.Append(inside);
                            word.Append(hidden);
                        }
                        else word.Append(inside);
                    }
                    break;
                case ';': if (!EndPart()) return null; break;
                case '&':
                    if (Next() != '&') return null;
                    i++;
                    if (!EndPart()) return null;
                    break;
                case '|':
                    bool isPipe = Next() != '|';
                    if (!isPipe) i++;
                    if (isPipe && Next() == '&' || !EndPart(isPipe)) return null;
                    break;
                case '>':
                    if (hasWord)
                    {
                        if (!isBare || toFile || word.ToString() is not ("1" or "2")) return null;
                        word.Clear();
                        hasWord = false;
                    }
                    if (toFile) return null;
                    if (Next() == '&')
                    {
                        if (Next(1) != '1' || !"\0 \t;|&".Contains(Next(2))) return null;
                        i += 2;
                    }
                    else if (Next() is '>' or '|') return null;
                    else toFile = true;
                    break;
                default:
                    if (!IsPlain(c) && !(c == '=' && hasWord)) return null;
                    hasWord = true;
                    word.Append(c);
                    break;
            }
        }
        // A ";" at the very end is fine, and an open pipe is not.
        if (part.Words.Count == 0 && !hasWord && part.WritesTo.Count == 0 && !toFile && !part.IsPiped) return parts.Count == 0 ? null : parts;
        return EndPart() ? parts : null;
    }

    /// <summary>"(iwr https://…).Content" is what is asked for, and then one part of the answer.</summary>
    private static readonly Regex OneOfItsParts = new(@"\A\((?<ask>(?:[^()'""]|'[^']*'|""[^""]*"")+)\)\.(?<part>Content|RawContent|Links|StatusCode)(?=\s*(?:[|;]|\z))", RegexOptions.IgnoreCase);

    private static List<Part>? PowerShellParts(string command)
    {
        command = OneOfItsParts.Replace(command.Trim(' '), "${ask} | Select-Object -ExpandProperty ${part}");
        // PowerShell takes the quotes and dashes of a book for its own.
        if (command.Any(static c => c < ' ' && c != '\t' || c == '\x7f' || c is >= '\u2010' and <= '\u201f')) return null;
        var parts = new List<Part>();
        var part = new Part();
        for (int i = 0; i < command.Length;)
        {
            char c = command[i];
            if (c is ' ' or '\t') i++;
            else if (c is ';' or '|')
            {
                if (part.Words.Count == 0 || i + 1 < command.Length && command[i + 1] == '|') return null;
                parts.Add(part);
                part = new Part { IsPiped = c == '|' };
                i++;
            }
            else if (c is '\'' or '"')
            {
                int end = command.IndexOf(c, i + 1);
                if (end < 0) return null;
                string inside = command[(i + 1)..end];
                // A program in quotes is only words, and what touches a quote is read in ways of its own.
                if (part.Words.Count == 0 || c == '"' && inside.AsSpan().ContainsAny('$', '`') || end + 1 < command.Length && command[end + 1] is not (' ' or '\t' or ';' or '|')) return null;
                part.Words.Add(inside);
                i = end + 1;
            }
            else
            {
                int start = i;
                while (i < command.Length && (IsPlain(command[i]) && command[i] is not (',' or '@') || command[i] == '=' && i > start)) i++;
                if (i == start || i < command.Length && command[i] is not (' ' or '\t' or ';' or '|')) return null;
                part.Words.Add(command[start..i]);
            }
        }
        if (part.Words.Count > 0) parts.Add(part);
        else if (part.IsPiped) return null;
        return parts.Count == 0 ? null : parts;
    }
}
