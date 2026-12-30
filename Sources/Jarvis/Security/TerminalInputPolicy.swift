import Foundation

/// What typing into a terminal does, by the program in front (pure, testable).
///
/// In a shell, typed text is a command line, so characters that chain, redirect or substitute commands need a
/// confirmation. Sentence punctuation ("?", "!", ".", ",") does not: "How long will this take?" typed into a
/// shell runs nothing harmful. When an AI agent (Claude Code, Gemini CLI, Codex, aider) or a language prompt
/// runs in the terminal, typed text is input for that program, not a shell command. Terminal window titles
/// usually name the active process: Terminal shows the folder, the process and the window size, separated by
/// long dashes.
public enum TerminalInputPolicy {
    public enum Program: Equatable, Sendable {
        /// zsh, bash, fish and other shells: typed text is a command line.
        case shell
        /// An AI agent or chat running in the terminal: typed text is a prompt for it.
        case assistant(String)
        /// A language or database prompt (python, node, psql): typed text is code for it.
        case interpreter(String)
        /// The title does not say. Treated like a shell.
        case unknown

        public var isAssistant: Bool {
            if case .assistant = self { return true }
            return false
        }

        /// What Return does with the text typed there: it sends a prompt to an agent, and runs anything else. `folder`: the
        /// one the agent works in, so that two of them can be told apart.
        func sending(in app: String, folder: String? = nil) -> String {
            switch self {
            case .assistant(let name): return "Send to \(name.prefix(1).uppercased() + name.dropFirst())" + (folder.map { " in \($0)" } ?? "")
            case .interpreter(let name): return "Run in \(name)"
            case .shell, .unknown: return "Run \(app) input"
            }
        }
    }

    static let shells: Set<String> = [
        "zsh", "bash", "sh", "fish", "dash", "ksh", "tcsh", "csh", "nu", "nushell", "pwsh", "powershell", "login",
        "tmux", "screen", "ssh", "mosh", "sudo", "su"
    ]

    static let assistants: Set<String> = [
        "claude", "gemini", "codex", "aider", "opencode", "amp", "goose", "cursor-agent", "copilot", "ollama", "llm",
        "chatgpt", "qwen", "kimi", "grok", "crush", "droid", "cline", "plandex", "mods"
    ]

    static let interpreters: Set<String> = [
        "python", "python3", "ipython", "node", "deno", "bun", "ruby", "irb", "pry", "psql", "mysql", "sqlite3",
        "redis-cli", "mongosh", "mongo", "lua", "julia", "ghci", "swift", "scala", "php", "perl", "iex", "erl",
        "clojure", "duckdb"
    ]

    private static func isSizeToken(_ s: String) -> Bool {
        let parts = s.split { $0 == "×" || $0 == "x" }
        return parts.count == 2 && parts.allSatisfy { !$0.isEmpty && $0.allSatisfy(\.isNumber) }
    }

    /// Program names a title segment holds: "-zsh" is zsh, "/usr/bin/python3.12" is python3.
    private static func names(in segment: String) -> [String] {
        segment.split { $0.isWhitespace || "()[]:,;|\u{2726}\u{2733}*".contains($0) }.map { raw -> String in
            var token = String(raw).lowercased()
            while token.hasPrefix("-") { token.removeFirst() }
            if let slash = token.lastIndex(of: "/") { token = String(token[token.index(after: slash)...]) }
            return token
        }.filter { !$0.isEmpty }
    }

    private static func kind(of name: String) -> Program? {
        let base = String(name.prefix { $0 != "." })
        let unversioned = String(base.reversed().drop { $0.isNumber }.reversed())
        for candidate in [name, base, unversioned] where !candidate.isEmpty {
            if assistants.contains(candidate) { return .assistant(candidate) }
            if interpreters.contains(candidate) { return .interpreter(candidate) }
            if shells.contains(candidate) { return .shell }
        }
        return nil
    }

    /// True for a line that starts one of these programs ("claude", "cd app && codex"), which only a shell can do.
    static func startsProgram(_ line: String) -> Bool {
        line.split { "&|;\n".contains($0) }.contains { command in
            command.split(separator: " ").first.flatMap { kind(of: $0.lowercased()) } != nil
        }
    }

    /// The line is the name of an AI agent or a language prompt and nothing else ("claude"): Return opens it, no more.
    static func onlyStartsProgram(_ line: String) -> Bool {
        let name = line.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        return assistants.contains(name) || interpreters.contains(name)
    }

    /// The name of the program in front when it is none of those above.
    static func unknownProgram(windowTitle: String) -> String? {
        let segments = windowTitle.components(separatedBy: CharacterSet(charactersIn: "\u{2014}\u{2013}")).map { $0.trimmingCharacters(in: .whitespaces) }
        guard segments.count >= 2, let last = segments.last, isSizeToken(last), foregroundProgram(windowTitle: windowTitle) == .unknown else { return nil }
        return names(in: segments[segments.count - 2]).first
    }

    /// The folder a terminal is in, where its window title starts with it: "website \u{2014} claude \u{2014} 90\u{00D7}41".
    static func folder(windowTitle: String) -> String? {
        let segments = windowTitle.components(separatedBy: CharacterSet(charactersIn: "\u{2014}\u{2013}")).map { $0.trimmingCharacters(in: .whitespaces) }
        guard segments.count >= 3, let first = segments.first, let last = segments.last, isSizeToken(last), !first.isEmpty, first.count <= 40 else { return nil }
        return first
    }

    /// The program in front, read from the terminal's window title.
    public static func foregroundProgram(windowTitle: String) -> Program {
        let title = windowTitle.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !title.isEmpty else { return .unknown }
        let segments = title
            .components(separatedBy: CharacterSet(charactersIn: "\u{2014}\u{2013}"))
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }
        // Terminal: folder, process, size. The segment before the size is the process and decides.
        if segments.count >= 2, let last = segments.last, isSizeToken(last) {
            let programs = names(in: segments[segments.count - 2]).compactMap(kind)
            // "zsh \u{25C2} claude": what an AI agent runs is named before it, and the keys still go to the agent.
            if segments[segments.count - 2].contains("\u{25C2}"), let agent = programs.first(where: \.isAssistant) { return agent }
            if let program = programs.first { return program }
        }
        // Elsewhere ("1. claude (node)", "Gemini CLI"), an assistant named anywhere wins, then a language prompt.
        let all = segments.flatMap { names(in: $0) }
        var found: [Program] = []
        for name in all {
            if let program = kind(of: name) { found.append(program) }
        }
        if let assistant = found.first(where: { if case .assistant = $0 { return true } else { return false } }) {
            return assistant
        }
        if let interpreter = found.first(where: { if case .interpreter = $0 { return true } else { return false } }) {
            return interpreter
        }
        return found.contains(.shell) ? .shell : .unknown
    }

    /// True when shell text chains, redirects or substitutes commands, ends a line, expands history ("!!",
    /// "!rm") or uses a glob wildcard ("*", "file?.txt"): ; | & > < ` $( ${ and newlines. Sentence punctuation is
    /// not among them: a question mark or exclamation mark that ends a word ("how long will this take?").
    public static func hasShellControl(_ text: String) -> Bool {
        let chars = Array(text)
        let endsWord: (Character?) -> Bool = { next in
            guard let next else { return true }
            return next.isWhitespace || "!?\"')".contains(next)
        }
        for (i, c) in chars.enumerated() {
            let next: Character? = i + 1 < chars.count ? chars[i + 1] : nil
            switch c {
            case "\n", "\r", ";", "|", "&", ">", "<", "`", "*":
                return true
            case "$":
                if next == "(" || next == "{" { return true }
            case "?":
                if !endsWord(next) { return true }
            case "!":
                if !endsWord(next) || next == "!" { return true }
            default:
                continue
            }
        }
        return false
    }
}
