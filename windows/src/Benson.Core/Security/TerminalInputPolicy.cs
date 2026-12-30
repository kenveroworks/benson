namespace Benson.Core.Security;

internal enum TerminalProgramKind
{
    /// <summary>The title does not say. Treated like a shell.</summary>
    Unknown,
    /// <summary>PowerShell, bash and others: typed text is a command.</summary>
    Shell,
    /// <summary>An AI agent or a chat in the terminal: typed text is a message to it.</summary>
    Assistant,
    /// <summary>A language or database prompt (python, node, psql): typed text is code for it.</summary>
    Interpreter
}

/// <param name="Name">What an assistant or a prompt is called, in small letters.</param>
internal readonly record struct TerminalProgram(TerminalProgramKind Kind, string Name = "")
{
    /// <summary>What Enter does with the text typed there: it sends a message to an agent, and runs anything else.</summary>
    /// <param name="folder">The one the agent works in, so that two of them can be told apart.</param>
    public string Sending(string app, string? folder = null) => Kind switch
    {
        TerminalProgramKind.Assistant => $"Send to {char.ToUpperInvariant(Name[0])}{Name[1..]}{(folder is null ? string.Empty : $" in {folder}")}",
        TerminalProgramKind.Interpreter => $"Run in {Name}",
        _ => $"Run {app} input"
    };
}

/// <summary>
/// What typing into a terminal does, by the program in front. The window's title usually names it. The same rules as
/// <c>TerminalInputPolicy</c> on the Mac.
/// </summary>
internal static class TerminalInputPolicy
{
    private static readonly HashSet<string> Shells = new(StringComparer.Ordinal)
    {
        "zsh", "bash", "sh", "fish", "dash", "ksh", "tcsh", "csh", "nu", "nushell", "pwsh", "powershell", "cmd", "login",
        "tmux", "screen", "ssh", "mosh", "sudo", "su"
    };

    private static readonly HashSet<string> Assistants = new(StringComparer.Ordinal)
    {
        "claude", "gemini", "codex", "aider", "opencode", "amp", "goose", "cursor-agent", "copilot", "ollama", "llm",
        "chatgpt", "qwen", "kimi", "grok", "crush", "droid", "cline", "plandex", "mods"
    };

    private static readonly HashSet<string> Interpreters = new(StringComparer.Ordinal)
    {
        "python", "python3", "ipython", "node", "deno", "bun", "ruby", "irb", "pry", "psql", "mysql", "sqlite3",
        "redis-cli", "mongosh", "mongo", "lua", "julia", "ghci", "swift", "scala", "php", "perl", "iex", "erl",
        "clojure", "duckdb"
    };

    private static readonly TerminalProgram Nothing = new(TerminalProgramKind.Unknown);
    private static readonly char[] Digits = [.. "0123456789"];
    private static readonly char[] Dashes = ['\u2014', '\u2013'];
    private static readonly char[] Separators = [' ', '\t', '\u00A0', '(', ')', '[', ']', ':', ',', ';', '|', '\u2726', '\u2733', '*'];

    /// <summary>True for a line that starts one of these programs ("claude", "cd app &amp;&amp; codex"), which only a shell can do.</summary>
    public static bool StartsProgram(string? line) => (line ?? string.Empty).Split('&', '|', ';', '\n')
        .Any(static c => c.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is [var first, ..] && ProgramIn(first).Kind != TerminalProgramKind.Unknown);

    /// <summary>The line is the name of an AI agent or a language prompt and nothing else ("claude"): Enter opens it, no more.</summary>
    public static bool OnlyStartsProgram(string? line)
    {
        string name = (line ?? string.Empty).Trim().ToLowerInvariant();
        return Assistants.Contains(name) || Interpreters.Contains(name);
    }

    /// <summary>The name of the program in front when it is none of those above.</summary>
    public static string? UnknownProgram(string? windowTitle)
    {
        string[] parts = (windowTitle ?? string.Empty).Split(Dashes, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !IsSize(parts[^1]) || ForegroundProgram(windowTitle).Kind != TerminalProgramKind.Unknown) return null;
        return parts[^2].ToLowerInvariant().Split(Separators, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
    }

    /// <summary>
    /// The folder a terminal is in, where its window title says it: "website \u2014 claude \u2014 90\u00D741", and Konsole's
    /// "website : claude \u2014 Konsole".
    /// </summary>
    public static string? Folder(string? windowTitle)
    {
        string[] parts = (windowTitle ?? string.Empty).Split(Dashes, StringSplitOptions.TrimEntries);
        string? folder = parts.Length >= 3 && IsSize(parts[^1]) ? parts[0]
            : parts is [var tab, var app] && app.Equals("Konsole", StringComparison.OrdinalIgnoreCase) && tab.Split(" : ") is [var place, _] ? place.Trim() : null;
        return folder is { Length: > 0 and <= 40 } ? folder : null;
    }

    /// <summary>The program in front, read from the title of the terminal's window.</summary>
    public static TerminalProgram ForegroundProgram(string? windowTitle)
    {
        string[] parts = (windowTitle ?? string.Empty).Split(Dashes, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        // Folder, program, size: the one before the size decides, whatever the folder is called.
        if (parts.Length >= 2 && IsSize(parts[^1]) && Programs(parts[^2]) is [var named, ..] programs)
        {
            // "zsh \u25C2 claude": what an AI agent runs is named before it, and the keys still go to the agent.
            int agent = parts[^2].Contains('\u25C2') ? programs.FindIndex(static p => p.Kind == TerminalProgramKind.Assistant) : -1;
            return agent >= 0 ? programs[agent] : named;
        }
        // Elsewhere ("1. claude (node)", "cmd.exe - gemini") an assistant wins, then a language prompt.
        return parts.SelectMany(p => Programs(p)).DefaultIfEmpty(Nothing).MinBy(p => p.Kind switch
        {
            TerminalProgramKind.Assistant => 0,
            TerminalProgramKind.Interpreter => 1,
            _ => 2
        });
    }

    /// <summary>"90×41"</summary>
    private static bool IsSize(string part) =>
        part.Split('\u00D7', 'x') is [{ Length: > 0 } columns, { Length: > 0 } rows] && columns.All(char.IsNumber) && rows.All(char.IsNumber);

    private static List<TerminalProgram> Programs(string part) =>
        part.Split(Separators, StringSplitOptions.RemoveEmptyEntries).Select(ProgramIn).Where(p => p.Kind != TerminalProgramKind.Unknown).ToList();

    /// <summary>
    /// "-zsh" is zsh, "/usr/bin/python3.12" is python3, "cmd.exe" is cmd. A path says it only when it is a program's: a shell
    /// in the folder "~/work/claude" is a shell.
    /// </summary>
    private static TerminalProgram ProgramIn(string word)
    {
        string[] path = word.ToLowerInvariant().TrimStart('-').Split('/', '\\');
        string name = path[^1];
        bool isProgramFile = name.EndsWith(".exe", StringComparison.Ordinal) || (path.Length > 1 && path[^2] is "bin" or "sbin");
        if (path.Length > 1 && !isProgramFile) return Nothing;
        string plain = name.Split('.')[0];
        foreach (string candidate in new[] { name, plain, plain.TrimEnd(Digits) })
        {
            if (Assistants.Contains(candidate)) return new(TerminalProgramKind.Assistant, candidate);
            if (Interpreters.Contains(candidate)) return new(TerminalProgramKind.Interpreter, candidate);
            if (Shells.Contains(candidate)) return new(TerminalProgramKind.Shell);
        }
        return Nothing;
    }
}
