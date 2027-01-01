using System.Text;
using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Core.Security;

/// <summary>
/// What a command or a script does, in words for the person who has to allow it. Benson's own code reads it, so a page that
/// makes the model write a harmless explanation cannot change it.
/// </summary>
/// <param name="Effects">As in "Benson wants to ...": "delete “old” for good". The most serious one comes first.</param>
/// <param name="IsClear">False when part of it says nothing that Benson knows.</param>
public sealed record PlainWords(IReadOnlyList<string> Effects, bool IsClear)
{
    /// <summary>The same words mean the same thing, also when another list holds them.</summary>
    public bool Equals(PlainWords? other) => other is not null && IsClear == other.IsClear && Effects.SequenceEqual(other.Effects);
    public override int GetHashCode() => HashCode.Combine(IsClear, Effects.Count);

    /// <summary>Nobody can say what it does: "Benson can’t tell everything this does."</summary>
    internal static readonly PlainWords Unknown = new([], IsClear: false);

    /// <summary>"This will delete “old” for good and get something from example.com. Benson can’t tell everything this does."</summary>
    /// <param name="leavingOut">The effect that the question names already.</param>
    public string Explanation(string? leavingOut = null)
    {
        string[] rest = [.. Effects.Where(e => e != leavingOut).Take(3)];
        string known = rest.Length == 0 ? string.Empty : $"{(leavingOut is null ? "This will" : "It will also")} {CommandFacts.List(rest)}.";
        return string.Join(' ', new[] { known, IsClear ? string.Empty : $"{AssistantName.Current} can\u2019t tell everything this does." }.Where(s => s.Length > 0));
    }
}

/// <summary>
/// Reads what a command or a script touches. It only has to be right about what it says: whatever it does not know leaves
/// <see cref="PlainWords.IsClear"/> false, and the card says so. It only words the question. Whether Benson asks is up to
/// <see cref="SafetyGate"/> alone. The Mac has the same for its own commands.
/// </summary>
public static class CommandFacts
{
    /// <param name="runsNext">What a saved skill runs in the terminal that this step opens.</param>
    public static PlainWords? Of(ActionStep step, string? runsNext = null) => step.Op switch
    {
        "open_app" when !string.IsNullOrEmpty(runsNext) => Shell(runsNext),
        "shell" => Shell(step.Command),
        "applescript" => Shell(step.Script),
        "cdp_eval" => BrowserScript(step.Script),
        _ => null
    };

    /// <summary>
    /// Whether a window may come after the command has ended: it opens something, or it said nothing and runs something
    /// that is not known here. Only for how long to wait, never for what is allowed.
    /// </summary>
    public static bool MayOpenAWindow(ActionStep step, bool saidNothing)
    {
        string text = (step.Op == "applescript" ? step.Script : step.Command) ?? string.Empty;
        bool isWindows = !HostPlatform.IsLinux;
        return saidNothing && Of(step) is not { IsClear: true } ||
               Parts(text, isWindows).Any(part => part.Words.Any(word => Openers.Contains(ProgramName(word, isWindows))));
    }

    private static readonly HashSet<string> Openers = new(StringComparer.Ordinal)
        { "open", "xdg-open", "start", "saps", "start-process", "ii", "invoke-item", "explorer", "gio" };

    internal static string List(IReadOnlyList<string> items) =>
        items.Count < 2 ? string.Concat(items) : $"{string.Join(", ", items.SkipLast(1))} and {items[^1]}";

    private static readonly string[] CodeSigns = ["$(", "${", "$_", "$env:", "&&", "||", "()", "=>", "==", "{", "}", "`", " | ", "://", "::", "/dev/", " --", " -rf"];

    /// <summary>Signs that are in commands and scripts and not in sentences.</summary>
    public static bool LooksLikeCode(string text) =>
        CodeSigns.Any(sign => text.Contains(sign, StringComparison.Ordinal)) || text.StartsWith('/') || text.StartsWith("~/", StringComparison.Ordinal) ||
        text.Contains(":\\", StringComparison.Ordinal);

    // ---------------- commands ----------------

    /// <summary>One simple command: its words without quotes, and where its output goes.</summary>
    internal sealed class Part
    {
        public List<string> Words { get; } = [];
        public List<string> WritesTo { get; } = [];
        /// <summary>It gets what the command before it prints.</summary>
        public bool IsPiped { get; init; }
        /// <summary>PowerShell's "&amp;": the word after it is run, also when it is a variable.</summary>
        public bool IsRun { get; init; }
        /// <summary>PowerShell's "$file.Delete(" and "[IO.File]::Delete(": what it does is not in a table.</summary>
        public bool IsCall { get; set; }
    }

    internal static List<Part> Parts(string command, bool isPowerShell)
    {
        var parts = new List<Part>();
        var part = new Part();
        var word = new StringBuilder();
        bool hasWord = false, toFile = false;
        char? quote = null;
        char escape = isPowerShell ? '`' : '\\';

        void EndWord()
        {
            if (!hasWord) return;
            (toFile ? part.WritesTo : part.Words).Add(word.ToString());
            word.Clear();
            hasWord = toFile = false;
        }
        void EndPart(bool isPiped = false, bool isRun = false)
        {
            EndWord();
            toFile = false;
            if (part.Words.Count > 0 || part.WritesTo.Count > 0) parts.Add(part);
            part = new Part { IsPiped = isPiped, IsRun = isRun };
        }

        for (int i = 0; i < command.Length; i++)
        {
            char c = command[i], next = i + 1 < command.Length ? command[i + 1] : '\0';
            if (c == escape && quote != '\'')
            {
                if (next is not ('\0' or '\n' or '\r'))
                {
                    word.Append(next);
                    hasWord = true;
                }
                i++;
                continue;
            }
            // A command inside a word is a command of its own, also between double quotes.
            if (quote != '\'' && (c == '`' || (c == '$' && next == '(')))
            {
                if (c == '$') i++;
                hasWord = true;
                word.Append('$');
                quote = null;
                EndPart();
                continue;
            }
            if (quote is { } open)
            {
                if (c == open) quote = null;
                else word.Append(c);
                continue;
            }
            switch (c)
            {
                case '\'' or '"':
                    quote = c;
                    hasWord = true;
                    break;
                case ' ' or '\t':
                    EndWord();
                    break;
                case ',' when isPowerShell:
                    EndWord();
                    break;
                case '(':
                    if (isPowerShell && hasWord) part.IsCall = true;
                    EndPart();
                    break;
                case ';' or '\n' or '\r' or ')' or '{' or '}':
                    EndPart();
                    break;
                case '&':
                    if (next == '>') break;
                    if (next == '&') i++;
                    EndPart(isRun: isPowerShell && next != '&');
                    break;
                case '|':
                    if (next == '|') i++;
                    EndPart(isPiped: next != '|');
                    break;
                case '>':
                    // "2>" and "*>" name what is written, and are no words.
                    if (hasWord && word.ToString() is var stream && (stream == "*" || stream.All(char.IsAsciiDigit)))
                    {
                        word.Clear();
                        hasWord = false;
                    }
                    EndWord();
                    if (next is '>' or '|') i++;
                    next = i + 1 < command.Length ? command[i + 1] : '\0';
                    if (next == '&') i += 2;
                    else if (next != '(') toFile = true;
                    break;
                case '<':
                    EndWord();
                    if (next == '(')
                    {
                        i++;
                        EndPart();
                    }
                    break;
                default:
                    word.Append(c);
                    hasWord = true;
                    break;
            }
        }
        EndPart();
        return parts;
    }

    /// <summary>Words that stand in front of a command and change nothing about what it does.</summary>
    private static readonly HashSet<string> Wrappers = new(StringComparer.Ordinal)
    {
        "command", "builtin", "nohup", "time", "exec", "nice", "then", "do", "else", "elseif", "if", "while", "until", "try", "catch", "finally", "!", "setsid",
        "stdbuf", "xargs"
    };

    /// <summary>They read or print, and change nothing on the computer.</summary>
    private static readonly HashSet<string> Harmless = new(StringComparer.Ordinal)
    {
        "ls", "pwd", "date", "uptime", "cal", "df", "du", "free", "whoami", "id", "echo", "printf", "wc", "which", "pgrep", "ps", "top", "lsof", "head",
        "tail", "grep", "egrep", "rg", "less", "more", "sort", "uniq", "cut", "tr", "file", "stat", "locate", "uname", "hostname", "type",
        "true", "false", "sleep", "test", "[", "[[", "cd", "read", "jq", "basename", "dirname", "realpath", "readlink", "man", "lscpu", "lsblk", "lsusb", "lspci",
        "done", "fi", "for", "in", "exit", "set", "wait", "return", "tree", "diff", "cmp", "md5sum", "sha256sum", "seq", "tput", "clear", "journalctl",
        "dir", "ver", "where", "find", "findstr", "systeminfo", "tasklist", "ipconfig", "gci", "gi", "gp", "gl", "gps", "gsv", "gcm",
        "gm", "gv", "sl", "chdir", "pushd", "popd", "select", "sort-object", "measure", "group", "foreach", "foreach-object", "where-object", "%", "?", "ft", "fl",
        "fw", "sls", "oh", "write", "cls", "param", "begin", "process", "end", "break", "continue", "rvpa", "set-location", "push-location", "pop-location",
        "set-strictmode", "start-sleep", "out-null", "out-string", "out-host"
    };

    /// <summary>What PowerShell names after one of these only looks something up, puts it in order or shows it.</summary>
    private static readonly HashSet<string> LookingVerbs = new(StringComparer.Ordinal)
    {
        "get", "test", "measure", "format", "select", "compare", "resolve", "join", "split", "convertto", "convertfrom", "group", "find", "show", "read", "write", "wait"
    };

    /// <summary>What "new", "add", "stop" and "remove" change when they stand before one of these is how the computer is set up.</summary>
    private static readonly HashSet<string> SettingNouns = new(StringComparer.Ordinal)
    {
        "service", "scheduledtask", "netfirewallrule", "netfirewallprofile", "localuser", "localgroup", "localgroupmember", "mppreference", "smbshare", "itemproperty",
        "netipaddress"
    };

    private static readonly HashSet<string> Interpreters = new(StringComparer.Ordinal)
    {
        "sh", "bash", "zsh", "dash", "ksh", "fish", "python", "python3", "py", "perl", "ruby", "node", "php", "powershell", "pwsh", "cmd", "wsl", "eval", "source", ".",
        "iex", "invoke-expression", "invoke-command", "icm", "cscript", "wscript", "mshta", "rundll32", "regsvr32"
    };

    private static readonly HashSet<string> Installers = new(StringComparer.Ordinal)
    {
        "apt", "apt-get", "aptitude", "dnf", "yum", "zypper", "snap", "flatpak", "pacman", "yay", "dpkg", "rpm", "brew", "npm", "pnpm", "yarn", "bun", "npx", "pip", "pip3",
        "pipx", "uv", "gem", "cargo", "go", "winget", "choco", "scoop", "msiexec"
    };

    private static readonly HashSet<string> Settings = new(StringComparer.Ordinal)
    {
        "systemctl", "service", "crontab", "gsettings", "dconf", "nmcli", "timedatectl", "hostnamectl", "localectl", "loginctl", "ufw", "iptables", "sysctl", "modprobe",
        "useradd", "userdel", "usermod", "adduser", "deluser", "groupadd", "gpasswd", "passwd", "chsh", "visudo", "xrandr", "xdg-settings", "update-alternatives",
        "kwriteconfig5", "kwriteconfig6", "reg", "regedit", "net", "net1", "netsh", "schtasks", "sc", "bcdedit", "powercfg", "setx", "assoc", "ftype", "wmic", "sp", "rp",
        "new-itemproperty", "remove-itemproperty"
    };

    /// <summary>A command that can change settings, and here only shows them.</summary>
    private static bool OnlyShows(string program, string sub, List<string> flags) => program switch
    {
        "crontab" => flags.Contains("-l"),
        "sysctl" => flags.Contains("-a"),
        "iptables" => flags.Contains("-L"),
        "schtasks" or "powercfg" => flags.Any(f => f.ToLowerInvariant() is "/query" or "/list" or "/l"),
        "systemctl" or "gsettings" or "dconf" or "timedatectl" or "hostnamectl" or "localectl" or "loginctl" or "ufw" or "reg" or "sc" or "xdg-settings" =>
            sub is "status" or "list" or "show" or "get" or "query" or "read" or "dump" or "cat" or "is-active" or "is-enabled" || sub.StartsWith("list-", StringComparison.Ordinal),
        _ => false
    };

    /// <summary>In PowerShell "sc" also writes to a file.</summary>
    private static bool IsServiceCommand(string sub) =>
        sub is "config" or "create" or "delete" or "start" or "stop" or "failure" or "query" or "queryex" or "qc" or "description" or "sdset";

    /// <summary>PowerShell's options whose value is not what the command works on.</summary>
    private static readonly HashSet<string> OptionsWithAValue = new(StringComparer.Ordinal)
    {
        "-erroraction", "-ea", "-warningaction", "-itemtype", "-type", "-filter", "-include", "-exclude", "-encoding", "-value", "-method", "-headers", "-contenttype",
        "-outfile", "-body", "-infile", "-form", "-verb", "-argumentlist", "-args", "-windowstyle", "-workingdirectory", "-depth", "-credential", "-useragent"
    };

    /// <param name="isPowerShell">How it is read: as PowerShell on Windows, as a Linux shell on Linux. Null: this computer's own.</param>
    public static PlainWords Shell(string? command, bool? isPowerShell = null)
    {
        string text = command ?? string.Empty;
        bool isWindows = isPowerShell ?? !HostPlatform.IsLinux;
        var found = new List<(int Rank, string Text)>();
        // In a Linux shell inside Windows a backtick starts a command, and here it was read as something else.
        bool isClear = !isWindows || text.Replace("`\r", string.Empty).Replace("`\n", string.Empty).IndexOf('`') < 0;
        void Add(int rank, string effect)
        {
            if (found.All(f => f.Text != effect)) found.Add((rank, effect));
        }
        string Named(IEnumerable<string> paths) => CommandFacts.Named(paths, isWindows);

        var parts = Parts(text, isWindows);
        string? download = null;
        bool waitsForText = false;
        foreach (var part in parts)
        {
            if (part.IsCall) isClear = false;
            foreach (string path in part.WritesTo)
            {
                if (path.ToLowerInvariant() is "$null" or "nul" or "/dev/null" or "/dev/stdout" or "/dev/stderr" or "/dev/tty" || path.StartsWith("/dev/fd/", StringComparison.Ordinal)) continue;
                // bash opens a connection for these, and what is written there is sent.
                if (path.StartsWith("/dev/tcp/", StringComparison.Ordinal) || path.StartsWith("/dev/udp/", StringComparison.Ordinal))
                    Add(3, $"connect to {Host(path["/dev/tcp/".Length..]) ?? "another computer"} and may send something");
                else if (path.StartsWith("/dev/", StringComparison.Ordinal)) Add(1, "overwrite a disk or a file");
                else Add(5, $"write to {Named([path])}");
            }

            var words = part.Words.ToList();
            while (words.Count > 0)
            {
                string name = ProgramName(words[0], isWindows);
                if (name is "sudo" or "doas" or "pkexec" or "runas" or "gsudo")
                    Add(2, "run with full control of your computer");
                else if (isWindows && words.Count > 1 && words[0].StartsWith('$') && words[1] is "=" or "+=" or "in")
                {
                    if (words[0].Equals("$env:path", StringComparison.OrdinalIgnoreCase)) isClear = false;
                    words.RemoveAt(0);
                }
                else if (words[0].Contains('=') && !words[0].StartsWith('-'))
                {
                    // "PATH=/tmp ls" can run another "ls" than the one everyone knows.
                    if (words.Count > 1 || words[0].StartsWith("PATH=", StringComparison.Ordinal)) isClear = false;
                }
                else if (!Wrappers.Contains(name) && !(name == "env" && words.Count > 1))
                    break;
                words.RemoveAt(0);
                while (words.Count > 0 && words[0].StartsWith('-')) words.RemoveAt(0);
            }
            if (words.Count == 0 || words[0].Length == 0) continue;
            // A value that is only read or shown.
            if (isWindows && words[0].StartsWith('$') && !part.IsRun) continue;

            string program = ProgramName(words[0], isWindows);
            var rest = words.Skip(1).ToList();
            var (values, flags) = Split(rest, isWindows);
            string sub = values.FirstOrDefault()?.ToLowerInvariant() ?? string.Empty;
            bool isRegistry = isWindows && values.Any(v => v.StartsWith("hk", StringComparison.OrdinalIgnoreCase) && v.Contains(':'));
            bool isWaiting = waitsForText;
            waitsForText = false;

            switch (program)
            {
                case "remove-item" or "ri" or "new-item" or "ni" or "set-item" or "set-itemproperty" when isRegistry || program == "set-itemproperty":
                    Add(4, "change settings on your computer");
                    break;
                case "rm" or "unlink" or "shred" or "del" or "erase" or "rd" or "ri" or "remove-item":
                    Add(1, $"delete {Named(values)} for good");
                    break;
                case "rmdir":
                    // On Windows it takes along what is in the folder.
                    Add(1, isWindows ? $"delete {Named(values)} for good" : $"delete {(values.Count > 1 ? "empty folders" : "an empty folder")}");
                    break;
                case "trash" or "trash-put":
                    Add(4, $"move {Named(values)} to the {Bin}");
                    break;
                case "gio" when sub is "trash" or "remove" or "open":
                    Add(sub == "remove" ? 1 : 4, sub switch
                    {
                        "remove" => $"delete {Named(values.Skip(1))} for good",
                        "open" => $"open {Site(rest, needsScheme: true) ?? Named(values.Skip(1))}",
                        _ => $"move {Named(values.Skip(1))} to the {Bin}"
                    });
                    break;
                case "clear-recyclebin" or "trash-empty":
                    Add(1, $"empty the {Bin}");
                    break;
                case "find" when !isWindows && rest.Any(w => w is "-delete" or "-ok" || w.StartsWith("-exec", StringComparison.Ordinal)):
                    if (rest.Contains("-delete") || rest.Contains("rm")) Add(1, $"delete files in {Named(values.Take(1))} for good");
                    else isClear = false;
                    break;
                case "mv" or "move" or "mi" or "move-item" or "ren" or "rni" or "rename-item":
                    Add(5, $"move or rename {Named(values.Count > 1 ? values.SkipLast(1) : values)}");
                    break;
                case "cp" or "copy" or "cpi" or "copy-item" or "xcopy" or "ln" or "robocopy":
                    Add(6, $"copy {Named(program == "robocopy" ? values.Take(1) : values.Count > 1 ? values.SkipLast(1) : values)}");
                    if (program == "robocopy" && flags.Any(f => f.ToLowerInvariant() is "/mir" or "/purge")) Add(1, "delete files that are not in the original");
                    break;
                case "mkdir" or "md":
                    Add(7, $"make a folder called {Named(values)}");
                    break;
                case "new-item" or "ni":
                    Add(7, rest.Any(w => w.ToLowerInvariant() is "directory") ? $"make a folder called {Named(values.TakeLast(1))}" : $"make {Named(values.TakeLast(1))}");
                    break;
                case "touch":
                    Add(7, $"make {Named(values)}");
                    break;
                case "tee":
                    Add(5, $"write to {Named(values)}");
                    break;
                case "sc" when isWindows && !IsServiceCommand(sub):
                case "set-content" or "add-content" or "ac" or "out-file" or "tee-object" or "export-csv" or "export-clixml":
                    Add(5, $"write to {Named(values.Take(1))}");
                    break;
                case "truncate" or "clear-content" or "clc":
                    Add(1, $"empty {Named(values.TakeLast(1))}");
                    break;
                case "dd" or "wipefs":
                case { } when program.StartsWith("mkfs", StringComparison.Ordinal):
                    Add(1, "overwrite a disk or a file");
                    break;
                case "format" or "diskpart" or "format-volume" or "clear-disk" or "initialize-disk" or "remove-partition" or "fdisk" or "parted" or "gdisk":
                    Add(1, "erase or change a disk");
                    break;
                case "chmod" or "chown" or "chgrp" or "chattr" or "setfacl":
                    Add(4, $"change who may use {Named(values.Skip(1))}");
                    break;
                case "icacls" or "takeown" or "attrib" or "cacls" or "set-acl":
                    Add(4, $"change who may use {Named(values.Take(1))}");
                    break;
                case "curl" or "wget" or "http" or "https" or "aria2c" or "invoke-webrequest" or "iwr" or "invoke-restmethod" or "irm" or "start-bitstransfer" or "bitsadmin":
                    download = Site(rest) ?? "the internet";
                    bool sends = part.IsPiped || flags.Any(f => SendsAlong(program, f)) ||
                                 rest.Any(w => w.Contains('$') || w.ToLowerInvariant() is "post" or "put" or "patch" or "delete" || (program is "http" or "https" && w.Contains('=')));
                    Add(sends ? 3 : 6, $"{(sends ? "send something to" : "get something from")} {download}");
                    if (isWaiting) Add(0, $"run something it gets from {download}");
                    break;
                case "nc" or "ncat" or "netcat" or "telnet" or "ftp" or "sftp" or "tftp":
                    Add(3, $"connect to {Site(rest) ?? "another computer"} and may send something");
                    break;
                case "ssh" or "mosh":
                    Add(3, $"work on another computer ({Named(values.Take(1))})");
                    isClear = false;
                    break;
                case "scp" or "rsync":
                    // "server:folder", and not "C:\folder".
                    if (values.LastOrDefault()?.IndexOf(':') > 1) Add(3, $"send {Named(values.SkipLast(1))} to another computer");
                    else Add(6, $"copy {Named(values.SkipLast(1))}");
                    if (flags.Any(f => f.StartsWith("--delete", StringComparison.Ordinal))) Add(1, "delete files that are not in the original");
                    break;
                case "git":
                    if (sub is "push") Add(3, "send your code changes to the internet");
                    else if (sub is "reset" or "restore" or "clean" or "checkout" or "switch") Add(3, "switch or throw away code changes");
                    else if (sub is "clone" or "pull" or "fetch") Add(6, "get code from the internet");
                    else if (sub is not ("status" or "log" or "diff" or "branch" or "show" or "remote" or "rev-parse" or "blame" or "")) Add(7, "save or change your code history");
                    break;
                case "taskkill" or "killall" or "pkill" or "stop-process" or "spps" or "kill":
                    Add(3, program is not "kill" && values.Count > 0 && !values.Any(v => v.StartsWith('$') || v.All(char.IsAsciiDigit)) ? $"force {Named(values)} to close" : "force a program to close");
                    break;
                case "shutdown" or "reboot" or "poweroff" or "halt" or "logoff" or "restart-computer" or "stop-computer":
                    Add(1, "shut down, restart or log out of your computer");
                    break;
                case "open" or "xdg-open" or "start" or "saps" or "start-process" or "ii" or "invoke-item" or "explorer":
                    Add(6, $"open {Site(rest, needsScheme: true) ?? Named(values.Take(1))}");
                    if (rest.Any(w => w.Equals("runas", StringComparison.OrdinalIgnoreCase))) Add(2, "run with full control of your computer");
                    // What a program does with what it is given is not known here.
                    if (values.Count > 1 || flags.Any(f => f.ToLowerInvariant() is "-argumentlist" or "-args") || Interpreters.Contains(ProgramName(sub, isWindows))) isClear = false;
                    break;
                case "xclip" or "xsel" when flags.Any(f => f is "-o" or "-out" or "--output"):
                case "wl-paste" or "get-clipboard" or "gcb":
                    Add(5, "read what you last copied");
                    break;
                case "xclip" or "xsel" or "wl-copy" or "clip" or "set-clipboard" or "scb":
                    Add(7, "replace what you last copied");
                    break;
                case "type" when isWindows:
                case "cat" or "sed" or "nl" or "strings" or "xxd" or "hexdump" or "get-content" or "gc":
                    if (program == "sed" && flags.Any(f => f.StartsWith("-i", StringComparison.Ordinal))) Add(3, $"change what is in {Named(values.TakeLast(1))}");
                    else if (!part.IsPiped && values.Count > 0) Add(7, $"read {Named(program == "sed" ? values.Skip(1) : values)}");
                    break;
                case "gnome-screenshot" or "scrot" or "grim" or "maim" or "spectacle":
                    Add(5, "take a picture of your screen");
                    break;
                case "tar" or "zip" or "unzip" or "gzip" or "gunzip" or "7z" or "compress-archive" or "expand-archive":
                    Add(6, "pack or unpack files");
                    break;
                case "env" or "printenv":
                    Add(5, "read the settings of your command line");
                    break;
                // "% Delete" calls something on everything it is given.
                case "%" or "foreach-object" when values.Count > 0:
                // From here on a name can stand for another command.
                case "set-alias" or "new-alias" or "sal" or "set-variable" or "sv":
                    isClear = false;
                    break;
                case "notify-send" or "msg":
                    Add(8, "show you a message");
                    break;
                case "amixer" or "pactl" or "wpctl":
                    Add(8, "change the volume or the sound");
                    break;
                case "aplay" or "paplay" or "pw-play":
                    Add(8, "play a sound");
                    break;
                default:
                    if (Installers.Contains(program)) isClear &= AddSoftware(program, sub, flags, Add);
                    else if (Settings.Contains(program))
                    {
                        if (!OnlyShows(program, sub, flags)) Add(4, "change settings on your computer");
                    }
                    else if (Harmless.Contains(program)) break;
                    else if (Interpreters.Contains(program))
                    {
                        // What a downloaded text does is nobody's guess. It can stand before the download: "iex (irm example.com)".
                        if (download is not null) Add(0, $"run something it gets from {download}");
                        waitsForText = values.All(v => v == "$");
                        isClear = false;
                    }
                    else isClear &= isWindows && AddCmdlet(program, Add);
                    break;
            }
        }
        // An unknown program, or nothing at all: there is nothing to say about it.
        return new PlainWords([.. found.OrderBy(f => f.Rank).Select(f => f.Text)], isClear && parts.Count > 0);
    }

    private static string Bin => HostPlatform.IsLinux ? "Trash" : "Recycle Bin";

    /// <summary>An option of a download tool that takes something of the user's along.</summary>
    private static bool SendsAlong(string program, string flag) =>
        flag.StartsWith("--data", StringComparison.Ordinal) || flag.StartsWith("--form", StringComparison.Ordinal) || flag.StartsWith("--post", StringComparison.Ordinal) ||
        flag.StartsWith("--body", StringComparison.Ordinal) || flag is "--upload-file" or "--json" or "--url-query" || flag.ToLowerInvariant() is "-body" or "-infile" or "-form" ||
        // One dash and several letters are several options: "-sd".
        (program == "curl" && !flag.StartsWith("--", StringComparison.Ordinal) && flag.IndexOfAny(['d', 'F', 'T']) > 0);

    /// <summary>False when it says nothing that Benson knows.</summary>
    private static bool AddSoftware(string program, string sub, List<string> flags, Action<int, string> add)
    {
        // "pacman -S", "dpkg -i", "rpm -e" and "msiexec /x" say it with an option.
        string option = program is "pacman" or "yay" or "dpkg" or "rpm" or "msiexec" ? flags.FirstOrDefault() ?? string.Empty : string.Empty;
        if (option.StartsWith("-Q", StringComparison.Ordinal) || option.StartsWith("-Ss", StringComparison.Ordinal) || option is "-Si" or "-l" or "-L" || option.StartsWith("-q", StringComparison.Ordinal)) return true;
        if (option.StartsWith("-R", StringComparison.Ordinal) || option is "-r" or "-P" or "-e" or "--remove" or "--purge" || option.StartsWith("/x", StringComparison.OrdinalIgnoreCase) ||
            sub is "uninstall" or "remove" or "rm" or "un" or "autoremove" or "cleanup" or "purge")
        {
            add(3, "remove software");
            return true;
        }
        if (option.Length > 0 || sub is "install" or "i" or "add" or "upgrade" or "update" or "get" or "ci" or "tool" or "sync" or "reinstall" or "full-upgrade" or "dist-upgrade")
        {
            add(4, "install or update software");
            return true;
        }
        return sub is "list" or "ls" or "info" or "search" or "view" or "show" or "outdated" or "config";
    }

    /// <summary>A command of PowerShell that has no line of its own: its first word says what kind it is. False: nothing is known.</summary>
    private static bool AddCmdlet(string program, Action<int, string> add)
    {
        int dash = program.IndexOf('-');
        if (dash <= 0) return false;
        string verb = program[..dash];
        if (LookingVerbs.Contains(verb)) return true;
        if (verb == "install") add(4, "install or update software");
        else if (verb == "uninstall") add(3, "remove software");
        else if (verb is "set" or "enable" or "disable" or "reset" || SettingNouns.Contains(program[(dash + 1)..])) add(4, "change settings on your computer");
        return false;
    }

    /// <summary>"/usr/bin/rm" and "C:\Windows\System32\taskkill.exe" by the name everyone calls them.</summary>
    private static string ProgramName(string word, bool isWindows)
    {
        string name = (isWindows ? word.Replace('\\', '/') : word).Split('/')[^1].ToLowerInvariant();
        return name.EndsWith(".exe", StringComparison.Ordinal) ? name[..^4] : name.Length == 0 ? word : name;
    }

    /// <summary>What a command works on, and its options. Where something goes comes last, as it does without its option.</summary>
    private static (List<string> Values, List<string> Flags) Split(List<string> rest, bool isWindows)
    {
        var values = new List<string>();
        var flags = new List<string>();
        string? destination = null;
        for (int i = 0; i < rest.Count; i++)
        {
            string word = rest[i];
            bool isFlag = word.StartsWith('-') || (isWindows && word.Length > 1 && word.StartsWith('/') && word.LastIndexOf('/') == 0);
            if (!isFlag)
            {
                values.Add(word);
                continue;
            }
            flags.Add(word);
            string option = word.ToLowerInvariant();
            if (!isWindows || i + 1 >= rest.Count) continue;
            if (option == "-destination") destination = rest[++i];
            else if (OptionsWithAValue.Contains(option)) i++;
        }
        if (destination is not null) values.Add(destination);
        return (values, flags);
    }

    /// <summary>"“old”", "“a.txt” and “b.txt”", "“a.txt” and 4 more": the last part of each path, as in a file window.</summary>
    internal static string Named(IEnumerable<string> paths, bool isWindows)
    {
        string[] names = [.. paths.Select(p => Name(p, isWindows)).OfType<string>()];
        return names.Length switch
        {
            0 => "something",
            1 => names[0],
            2 => $"{names[0]} and {names[1]}",
            _ => $"{names[0]} and {names.Length - 1} more"
        };
    }

    private static string? Name(string path, bool isWindows)
    {
        string at = isWindows ? path.Replace('\\', '/') : path;
        var parts = at.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        bool isAll = parts.Count > 0 && parts[^1].IndexOfAny(['*', '?', '[']) >= 0;
        if (isAll) parts.RemoveAt(parts.Count - 1);
        if (parts.Count == 0 ? at.StartsWith('/') : isWindows && parts is [[_, ':']]) return isAll ? "everything on your disk" : "your whole disk";
        string? name = parts.Count > 0 ? parts[^1] : isAll ? "." : null;
        switch (name?.ToLowerInvariant())
        {
            case null: return null;
            case "~" or "$home" or "$env:userprofile" or "%userprofile%": return isAll ? "everything in your home folder" : "your home folder";
            case ".": return isAll ? "everything in this folder" : "this folder";
            case "..": return isAll ? "everything in the folder around this one" : "the folder around this one";
        }
        // A name that is only known when it runs.
        if (name!.IndexOfAny(['$', '`', '{', '}', '"', '%', '\\']) >= 0) return "something";
        string shown = PrivacyRedactor.RedactText(name.Length > 32 ? name[..31] + "\u2026" : name);
        return isAll ? $"files in \u201C{shown}\u201D" : $"\u201C{shown}\u201D";
    }

    /// <summary>The first site in these words. In "-o file.zip https://example.com" two could be one, so a whole address goes first.</summary>
    private static string? Site(List<string> words, bool needsScheme = false)
    {
        var whole = words.Where(w => w.Contains("://", StringComparison.Ordinal));
        return (needsScheme ? whole : whole.Concat(words)).Select(Host).FirstOrDefault(h => h is not null);
    }

    /// <summary>The site in a word such as "https://example.com/x" or "example.com/x.sh".</summary>
    internal static string? Host(string word)
    {
        string text = word.TrimStart('@', '\'', '"');
        // After a backslash, one program reads another site than the next.
        if (text.Length == 0 || text[0] is '-' or '/' or '.' or '~' or '$' || text.Contains('\\')) return null;
        int scheme = text.IndexOf("://", StringComparison.Ordinal);
        string host = scheme < 0 ? text : text[(scheme + 3)..];
        int end = host.IndexOfAny(['/', '?', '#', ' ']);
        if (end >= 0) host = host[..end];
        // What stands before the last "@" is a name to sign in with, also when it looks like a site.
        host = host[(host.LastIndexOf('@') + 1)..].ToLowerInvariant();
        int port = host.IndexOf(':');
        if (port >= 0) host = host[..port];
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        string last = host[(host.LastIndexOf('.') + 1)..];
        bool isAddress = scheme >= 0 || (last.Length < host.Length && last.Length >= 2 && last.All(char.IsLetter));
        return isAddress && host.Length is > 0 and <= 60 && host.All(c => char.IsLetterOrDigit(c) || c is '.' or '-') ? host : null;
    }

    // ---------------- scripts on a page ----------------

    public static PlainWords BrowserScript(string? script)
    {
        string low = (script ?? string.Empty).ToLowerInvariant();
        bool Has(params ReadOnlySpan<string> words)
        {
            foreach (string word in words)
                if (low.Contains(word, StringComparison.Ordinal)) return true;
            return false;
        }
        var effects = new List<string>();
        if (Has("submit(", "requestsubmit")) effects.Add("send a form on this page");
        if (Has("fetch(", "fetch`", "xmlhttprequest", "sendbeacon", "websocket", "new image", "importscripts", "import(")) effects.Add("send or get something over the internet");
        if (Has("cookie", "localstorage", "sessionstorage", "indexeddb", "password", "credential")) effects.Add("read what this site keeps about you, such as your sign-in");
        if (Has("clipboard", "execcommand")) effects.Add("use what you last copied");
        if (Has("click(", "dispatchevent")) effects.Add("press buttons on this page");
        if (Has(".value=", ".value =")) effects.Add("fill in something on this page");
        if (Has("location.href=", "location.href =", "location=", "location =", "location.assign", "location.replace", "window.open")) effects.Add("go to another page");
        if (Has(".remove(", "innerhtml", "document.write", "removechild")) effects.Add("change what this page shows");
        bool isClear = !Has("eval(", "eval`", "function(", "new function", "fromcharcode", "atob(", "createelement(script", "createelement('script", "createelement(\"script", "globalthis", "worker");
        if (effects.Count == 0 && isClear) effects.Add("read what is on this page");
        return new PlainWords(effects, isClear);
    }
}
