import Foundation

/// What a step does, in words for the person who has to allow it. Never the command or the script itself.
public struct PlainWords: Sendable, Equatable {
    /// The model's words for it ("Install the update"). Shown, never used to judge anything.
    public var purpose: String?
    /// What Benson's own code reads in it, as in "Benson wants to …": "delete “old” for good". A page can make the model write a
    /// harmless purpose; these stay true.
    public var effects: [String]
    /// False when part of it says nothing that Benson knows.
    public var isClear: Bool

    public init(purpose: String? = nil, effects: [String] = [], isClear: Bool = false) {
        self.purpose = purpose
        self.effects = effects
        self.isClear = isClear
    }

    /// The model's words on one line, without secrets. nil when they are of no use to a person: one word names something and
    /// explains nothing, and signs that only code has are no words. Nor is the beginning of the command itself ("python3 -c").
    static func purpose(of label: String?, for command: String = "") -> String? {
        let line = (label ?? "").split(whereSeparator: \.isWhitespace).joined(separator: " ")
        let text = PrivacyRedactor.redactText(line).trimmingCharacters(in: CharacterSet(charactersIn: " .?!"))
        guard text.contains(" "), text.count <= 120, !CommandFacts.looksLikeCode(text), let first = text.first,
              !command.trimmingCharacters(in: .whitespacesAndNewlines).lowercased().hasPrefix(text.lowercased()) else { return nil }
        return first.uppercased() + text.dropFirst()
    }

    /// "This will delete “old” for good and connect to example.com. Benson can't tell everything it does."
    func explanation(leavingOut said: String? = nil) -> String {
        let rest = effects.filter { $0 != said }
        let known = rest.isEmpty ? "" : "\(said == nil ? "This will" : "It will also") \(CommandFacts.list(Array(rest.prefix(3))))."
        return [known, isClear ? "" : "Benson can’t tell everything this does."].filter { !$0.isEmpty }.joined(separator: " ")
    }
}

/// Reads what a command or a script touches. It only has to be right about what it says: whatever it does not know leaves
/// `isClear` false, and the card says so.
enum CommandFacts {
    static func words(for step: ActionStep, runsNext: String = "") -> PlainWords? {
        var words: PlainWords
        switch step.op {
        case "shell", "type_text", "ax_set_value", "replace_selection": words = shell(step.command ?? step.text ?? "")
        case "open_app", "arrange_window":
            guard !runsNext.isEmpty else { return nil }
            words = shell(runsNext)
        case "applescript": words = appleScript(step.script ?? "")
        case "cdp_eval": words = browserScript(step.script ?? "")
        case "mcp_call": words = PlainWords(isClear: true)
        default: return nil
        }
        if ["shell", "applescript", "cdp_eval", "mcp_call"].contains(step.op) {
            words.purpose = PlainWords.purpose(of: step.label, for: step.command ?? step.script ?? "")
        }
        return words
    }

    static func list(_ items: [String]) -> String {
        guard items.count > 1, let last = items.last else { return items.first ?? "" }
        return items.dropLast().joined(separator: ", ") + " and " + last
    }

    /// Signs that are in commands and scripts and not in sentences.
    static func looksLikeCode(_ text: String) -> Bool {
        ["$(", "${", "&&", "||", "();", "()", "=>", "==", "{", "}", "`", " | ", "://", "/dev/", " --", " -rf"].contains { text.contains($0) }
            || text.hasPrefix("/") || text.hasPrefix("~/") || text.contains(" /") && text.contains("/", after: " /")
    }

    /// The values a tool is given, a line each: "Title: Broken link". No brackets, and nothing that is inside another list.
    static func arguments(_ json: String) -> String {
        guard let object = try? JSONSerialization.jsonObject(with: Data(json.utf8)) as? [String: Any] else { return "" }
        return object.keys.sorted().compactMap { key -> String? in
            let value: String
            switch object[key] {
            case let text as String: value = text
            case let number as NSNumber: value = CFGetTypeID(number) == CFBooleanGetTypeID() ? (number.boolValue ? "yes" : "no") : number.stringValue
            case let texts as [String]: value = texts.joined(separator: ", ")
            case nil: return nil
            default: value = "…"
            }
            let line = value.split(whereSeparator: \.isWhitespace).joined(separator: " ")
            return line.isEmpty ? nil : "\(spaced(key)): \(line)"
        }.joined(separator: "\n")
    }

    /// "get_issue", "searchFiles" as words: "Get issue", "Search files".
    static func spaced(_ name: String) -> String {
        var words = ""
        for ch in name {
            if ch == "_" || ch == "-" || ch == "." { words += " " } else if ch.isUppercase, words.last?.isLowercase == true { words += " " + ch.lowercased() } else { words.append(ch) }
        }
        let text = words.split(separator: " ").joined(separator: " ")
        return (text.first?.uppercased() ?? "") + text.dropFirst()
    }

    // MARK: - Commands

    /// One simple command: its words without quotes, and where its output goes.
    struct Part: Equatable {
        var words: [String] = []
        var writesTo: [String] = []
        /// It gets what the command before it prints.
        var isPiped = false
    }

    static func parts(_ command: String) -> [Part] {
        var parts: [Part] = [], part = Part(), word = "", hasWord = false
        var target = false, quote: Character?
        let chars = Array(command)
        func endWord() {
            guard hasWord else { return }
            if target { part.writesTo.append(word) } else { part.words.append(word) }
            (word, hasWord, target) = ("", false, false)
        }
        func endPart(piped: Bool = false) {
            endWord()
            target = false
            if !part.words.isEmpty || !part.writesTo.isEmpty { parts.append(part) }
            part = Part(isPiped: piped)
        }
        var i = 0
        while i < chars.count {
            let ch = chars[i], next = i + 1 < chars.count ? chars[i + 1] : nil
            i += 1
            if ch == "\\", quote != "'" {
                if let next {
                    if next != "\n" { word.append(next); hasWord = true }
                    i += 1
                }
                continue
            }
            // A command inside a word is a command of its own, also between double quotes.
            if quote != "'", ch == "`" || (ch == "$" && next == "(") {
                if ch == "$" { i += 1 }
                hasWord = true
                word.append("$")
                let isLast = quote
                quote = nil
                endPart()
                if isLast != nil { quote = nil }
                continue
            }
            if let open = quote {
                if ch == open { quote = nil } else { word.append(ch) }
                continue
            }
            switch ch {
            case "'", "\"":
                (quote, hasWord) = (ch, true)
            case " ", "\t":
                endWord()
            case ";", "\n", "\r", "(", ")", "{", "}":
                endPart()
            case "&":
                if next == ">" { continue }
                endPart()
            case "|":
                if next == "|" { i += 1; endPart() } else { endPart(piped: true) }
            case ">":
                if !word.isEmpty, word.allSatisfy(\.isNumber) { (word, hasWord) = ("", false) }
                endWord()
                if next == ">" || next == "|" { i += 1 }
                if i < chars.count, chars[i] == "&" { i += 2 } else if i < chars.count, chars[i] == "(" { continue } else { target = true }
            case "<":
                endWord()
                if next == "(" { i += 1; endPart() }
            default:
                word.append(ch)
                hasWord = true
            }
        }
        endPart()
        return parts
    }

    /// Words that stand in front of a command and change nothing about what it does.
    private static let wrappers: Set<String> = [
        "command", "builtin", "nohup", "time", "exec", "nice", "then", "do", "else", "if", "while", "until", "!", "caffeinate", "arch"
    ]
    /// They read or print, and change nothing.
    private static let harmless: Set<String> = [
        "ls", "pwd", "date", "uptime", "cal", "df", "du", "sw_vers", "whoami", "id", "echo", "printf", "wc", "which", "pgrep", "ps", "top", "lsof", "head",
        "tail", "grep", "egrep", "rg", "less", "more", "sort", "uniq", "cut", "tr", "file", "stat", "mdfind", "mdls", "uname", "hostname", "ifconfig",
        "true", "false", "sleep", "test", "[", "[[", "cd", "read", "jq", "basename", "dirname", "realpath", "man", "type", "system_profiler", "sysctl",
        "done", "fi", "for", "in", "exit", "set", "wait", "return", "say", "tree", "diff", "cmp", "md5", "shasum", "seq", "tput", "clear", "export"
    ]
    private static let interpreters: Set<String> = ["sh", "bash", "zsh", "dash", "ksh", "fish", "python", "python3", "perl", "ruby", "node", "swift", "php", "osascript"]
    private static let downloaders: Set<String> = ["curl", "wget", "nscurl", "http", "https", "aria2c"]
    private static let installers: Set<String> = [
        "brew", "npm", "pnpm", "yarn", "bun", "npx", "pip", "pip3", "pipx", "uv", "gem", "cargo", "go", "apt", "apt-get", "port", "mas", "softwareupdate", "installer"
    ]
    private static let settings: Set<String> = [
        "launchctl", "crontab", "systemsetup", "networksetup", "scutil", "pmset", "nvram", "csrutil", "spctl", "tccutil", "dscl", "chsh", "visudo", "profiles"
    ]

    static func shell(_ command: String) -> PlainWords {
        var found: [(rank: Int, text: String)] = [], isClear = true
        func add(_ rank: Int, _ text: String) { if !found.contains(where: { $0.text == text }) { found.append((rank, text)) } }
        let parts = parts(command)
        var download: String?
        for part in parts {
            var words = part.words
            while let first = words.first {
                let name = first.split(separator: "/").last.map { $0.lowercased() } ?? ""
                if name == "sudo" || name == "doas" {
                    add(2, "run with full control of your Mac")
                    words.removeFirst()
                    while words.first?.hasPrefix("-") == true { words.removeFirst() }
                } else if wrappers.contains(name) || (first.contains("=") && !first.hasPrefix("-")) || name == "env" && words.count > 1 || name == "xargs" {
                    words.removeFirst()
                    while words.first?.hasPrefix("-") == true { words.removeFirst() }
                } else { break }
            }
            for path in part.writesTo where !path.hasPrefix("/dev/") { add(5, "write to \(named([path]))") }
            guard let program = words.first?.split(separator: "/").last.map({ $0.lowercased() }) else { continue }
            let rest = Array(words.dropFirst()), values = rest.filter { !$0.hasPrefix("-") }, flags = rest.filter { $0.hasPrefix("-") }
            let sub = values.first?.lowercased() ?? ""
            switch program {
            case "rm", "unlink", "shred", "srm": add(1, "delete \(named(values)) for good")
            case "rmdir": add(1, "delete \(values.count > 1 ? "empty folders" : "an empty folder")")
            case "trash": add(4, "move \(named(values)) to the Trash")
            case "find":
                if rest.contains("-delete") || (rest.contains { $0.hasPrefix("-exec") || $0 == "-ok" } && rest.contains("rm")) {
                    add(1, "delete files in \(named(Array(values.prefix(1)))) for good")
                } else if rest.contains(where: { $0.hasPrefix("-exec") || $0 == "-ok" }) { isClear = false }
            case "mv":
                if values.last?.contains(".Trash") == true { add(4, "move \(named(Array(values.dropLast()))) to the Trash") } else { add(5, "move or rename \(named(Array(values.dropLast())))") }
            case "cp", "ditto", "ln": add(6, "copy \(named(Array(values.dropLast())))")
            case "mkdir": add(7, "make a folder called \(named(values))")
            case "touch": add(7, "make \(named(values))")
            case "tee": add(5, "write to \(named(values))")
            case "truncate": add(1, "empty \(named(values))")
            case "dd", "mkfs", "newfs_apfs", "newfs_hfs": add(1, "overwrite a disk or a file")
            case "diskutil":
                if ["list", "info"].contains(sub) { break }
                add(1, sub.contains("erase") || sub.contains("partition") || sub.contains("delete") ? "erase a disk" : "change a disk")
            case "chmod", "chown", "chflags", "chgrp", "xattr": add(4, "change who may use \(named(Array(values.dropFirst())))")
            case "curl", "wget", "nscurl", "http", "https", "aria2c":
                let host = Self.site(in: rest)
                download = host ?? "the internet"
                let sends = flags.contains { flag in
                    ["-d", "-F", "-T", "--data", "--form", "--upload-file", "--json", "--post-data", "--post-file", "--url-query"].contains { flag == $0 || ($0.count > 2 && flag.hasPrefix($0)) }
                        || (flag.count > 2 && !flag.hasPrefix("--") && ["-d", "-F", "-T"].contains { flag.hasPrefix($0) })
                } || rest.contains { ["post", "put", "patch", "delete"].contains($0.lowercased()) } || part.isPiped || rest.contains { $0.contains("$") }
                add(sends ? 3 : 6, sends ? "send something to \(download ?? "the internet")" : "get something from \(download ?? "the internet")")
                if words.contains("|") { isClear = false }
            case "nc", "ncat", "netcat", "telnet", "ftp", "sftp", "tftp": add(3, "connect to \(Self.site(in: rest) ?? "another computer") and may send something")
            case "ssh", "mosh": add(3, "work on another computer (\(named(Array(values.prefix(1)))))"); isClear = false
            case "scp", "rsync":
                if values.last?.contains(":") == true { add(3, "send \(named(Array(values.dropLast()))) to another computer") } else { add(6, "copy \(named(Array(values.dropLast())))") }
                if program == "rsync", flags.contains(where: { $0.hasPrefix("--delete") }) { add(1, "delete files that are not in the original") }
            case "git":
                switch sub {
                case "status", "log", "diff", "branch", "show", "remote", "rev-parse", "blame", "": break
                case "push": add(3, "send your code changes to the internet")
                case "reset", "restore", "clean", "checkout", "switch": add(3, "switch or throw away code changes")
                case "clone", "pull", "fetch": add(6, "get code from the internet")
                default: add(7, "save or change your code history")
                }
            case _ where installers.contains(program):
                if ["install", "i", "add", "upgrade", "update", "get", "ci", "tool", "sync", "-i", "--install", "reinstall"].contains(sub) || flags.contains("-i") || flags.contains("--install") {
                    add(4, "install or update software")
                } else if ["uninstall", "remove", "rm", "un", "autoremove", "cleanup"].contains(sub) {
                    add(3, "remove software")
                } else if !["list", "ls", "info", "search", "view", "outdated", "doctor", "--version", "-v", "config"].contains(sub), !(values.isEmpty && !flags.isEmpty) {
                    isClear = false
                }
            case "defaults":
                if !["read", "read-type", "domains", "find", "help"].contains(sub) { add(4, "change settings on your Mac") }
            case _ where settings.contains(program): add(4, "change settings on your Mac")
            case "killall", "pkill": add(3, "force \(named(values)) to close")
            case "kill": add(3, "force a program to close")
            case "shutdown", "reboot", "halt": add(1, "shut down or restart your Mac")
            case "open":
                if let host = Self.site(in: rest, needsScheme: true) { add(6, "open \(host)") } else {
                    let app = rest.firstIndex(of: "-a").flatMap { $0 + 1 < rest.count ? rest[$0 + 1] : nil }
                    add(7, "open \(named(app.map { [$0] } ?? values))")
                }
            case "osascript":
                guard let at = rest.firstIndex(of: "-e") else { isClear = false; break }
                let script = rest.indices.filter { $0 > at && rest[$0 - 1] == "-e" }.map { rest[$0] }.joined(separator: "\n")
                let inner = appleScript(script)
                inner.effects.forEach { add(4, $0) }
                isClear = isClear && inner.isClear
            case "pbcopy": add(7, "replace what you last copied")
            case "pbpaste": add(5, "read what you last copied")
            case "cat", "awk", "sed", "nl", "strings", "xxd", "hexdump":
                if program == "sed", flags.contains(where: { $0.hasPrefix("-i") }) { add(3, "change what is in \(named(Array(values.suffix(1))))") } else if program == "awk" { isClear = false } else if !part.isPiped, !values.isEmpty {
                    add(7, "read \(named(program == "sed" ? Array(values.dropFirst()) : values))")
                }
            case "screencapture": add(5, "take a picture of your screen")
            case "tar", "zip", "unzip", "gzip", "gunzip", "bsdtar": add(6, "pack or unpack files")
            case "hdiutil": add(6, "open or change a disk image")
            case "env", "printenv": add(5, "read the settings of your command line")
            case "afplay": add(8, "play a sound")
            case _ where harmless.contains(program): break
            default:
                // What a downloaded text does is nobody's guess.
                if interpreters.contains(program), let download { add(0, "run something it gets from \(download)") }
                isClear = false
            }
        }
        // "bash -c", an unknown program, or nothing at all: there is nothing to say about it.
        return PlainWords(effects: found.sorted { $0.rank < $1.rank }.map(\.text), isClear: isClear && !parts.isEmpty)
    }

    /// "“old”", "“a.txt” and “b.txt”", "“a.txt” and 4 more": the last part of each path, as in Finder.
    static func named(_ paths: [String]) -> String {
        let names = paths.compactMap { path -> String? in
            var parts = path.split(separator: "/").map(String.init)
            var isAll = false
            if let last = parts.last, last.contains(where: { "*?[".contains($0) }) { isAll = true; parts.removeLast() }
            guard let name = parts.last ?? (path.hasPrefix("/") ? "your whole disk" : isAll ? "this folder" : nil) else { return nil }
            if name == "~" || name == "$HOME" { return isAll ? "everything in your home folder" : "your home folder" }
            if name == "." || name == ".." || name == "this folder" { return isAll ? "everything in this folder" : "this folder" }
            if name == "your whole disk" { return isAll ? "everything on your disk" : name }
            // A name that is only known when it runs.
            guard !name.contains(where: { "$`{}\"\\".contains($0) }) else { return "something" }
            let short = PrivacyRedactor.redactText(name.count > 32 ? String(name.prefix(31)) + "…" : name)
            return isAll ? "files in “\(short)”" : "“\(short)”"
        }
        switch names.count {
        case 0: return "something"
        case 1, 2: return names.joined(separator: " and ")
        default: return "\(names[0]) and \(names.count - 1) more"
        }
    }

    /// The first site in these words. In "-o file.zip https://example.com" two could be one, so a whole address goes first.
    private static func site(in words: [String], needsScheme: Bool = false) -> String? {
        let whole = words.filter { $0.contains("://") }
        return (needsScheme ? whole : whole + words).lazy.compactMap(host).first
    }

    /// The site in a word such as "https://example.com/x" or "example.com/x.sh".
    static func host(_ word: String) -> String? {
        let text = word.drop { "@'\"".contains($0) }
        // After a backslash, one program reads another site than the next.
        guard let first = text.first, !"-/.~$".contains(first), !text.contains("\\") else { return nil }
        let rest = text.range(of: "://").map { text[$0.upperBound...] } ?? text
        var host = rest.prefix { !"/?# ".contains($0) }.lowercased()
        // What stands before the last "@" is a name to sign in with, also when it looks like a site.
        if let at = host.lastIndex(of: "@") { host = String(host[host.index(after: at)...]) }
        if let port = host.firstIndex(of: ":") { host = String(host[..<port]) }
        if host.hasPrefix("www.") { host.removeFirst(4) }
        let isAddress = text.contains("://") || (host.contains(".") && host.split(separator: ".").last.map { $0.count >= 2 && $0.allSatisfy(\.isLetter) } == true)
        guard isAddress, !host.isEmpty, host.count <= 60, host.allSatisfy({ $0.isLetter || $0.isNumber || ".-".contains($0) }) else { return nil }
        return host
    }

    // MARK: - Scripts

    static func appleScript(_ script: String) -> PlainWords {
        let low = script.lowercased()
        var effects: [String] = [], isClear = true
        func add(_ text: String) { if !effects.contains(text) { effects.append(text) } }
        func has(_ words: String...) -> Bool { words.contains { low.contains($0) } }
        func says(_ words: String...) -> Bool {
            words.contains { low.range(of: "\\b\($0)\\b", options: .regularExpression) != nil }
        }
        let apps = quoted(after: "application", in: script).filter { !["system events", "finder"].contains($0.lowercased()) }
        let place = apps.first.map { " in \($0.prefix(32))" } ?? ""

        if has("empty the trash", "empty trash") { add("empty the Trash") } else if says("delete") { add("delete something\(place)") }
        if has("administrator privileges") { add("run with full control of your Mac") }
        if has("do shell script") {
            for command in quoted(after: "do shell script", in: script) {
                let inner = shell(command)
                inner.effects.forEach(add)
                isClear = isClear && inner.isClear
            }
            // Put together from pieces: only part of it can be read.
            if has("do shell script (") || script.range(of: "do shell script [^\n]*\" ?&", options: .regularExpression) != nil
                || script.range(of: "do shell script [a-zA-Z]", options: .regularExpression) != nil { isClear = false }
        }
        if says("send") { add(has("\"messages\"", "\"mail\"", "whatsapp") ? "send a message\(place)" : "send something\(place)") }
        if has("shut down", "log out") || (says("restart") && !has("\"restart\"")) { add("shut down, restart or log out of your Mac") }
        if has("keystroke", "key code", "perform action") || (says("click") && has("system events")) { add("press keys or buttons for you") }
        if says("quit") { add("close \(apps.first ?? "an app")") }
        if says("close") { add("close windows or tabs\(place)") }
        if says("move", "duplicate") { add("move or copy something\(place)") }
        if has("make new") { add("make something new\(place)") }
        if has("open location") { add("open \(quoted(after: "open location", in: script).lazy.compactMap(host).first ?? "a website")") }
        if has("set the clipboard") { add("replace what you last copied") } else if has("the clipboard") { add("read what you last copied") }
        if has("set volume") { add("change the volume") }
        if has("display dialog", "display alert", "display notification") { add("show you a message") }
        if has("do javascript", "execute javascript", " javascript ") { add("work on a web page\(place)"); isClear = false }
        if has("run script", "load script", "store script", "use framework", "current application", "read file", "open for access", "write ") { isClear = false }
        if effects.isEmpty, let app = apps.first { add("work in \(app)"); isClear = false }
        return PlainWords(effects: effects, isClear: isClear && !effects.isEmpty)
    }

    static func browserScript(_ script: String) -> PlainWords {
        let low = script.lowercased()
        var effects: [String] = [], isClear = true
        func has(_ words: String...) -> Bool { words.contains { low.contains($0) } }
        if has("submit(", "requestsubmit") { effects.append("send a form on this page") }
        if has("fetch(", "fetch`", "xmlhttprequest", "sendbeacon", "websocket", "new image", "importscripts", "import(") { effects.append("send or get something over the internet") }
        if has("cookie", "localstorage", "sessionstorage", "indexeddb", "password", "credential") { effects.append("read what this site keeps about you, such as your sign-in") }
        if has("clipboard", "execcommand") { effects.append("use what you last copied") }
        if has("click(", "dispatchevent") { effects.append("press buttons on this page") }
        if has(".value=", ".value =") { effects.append("fill in something on this page") }
        if has("location.href=", "location.href =", "location=", "location =", "location.assign", "location.replace", "window.open") { effects.append("go to another page") }
        if has(".remove(", "innerhtml", "document.write", "removechild") { effects.append("change what this page shows") }
        if has("eval(", "eval`", "function(", "new function", "fromcharcode", "atob(", "createelement(script", "createelement('script", "createelement(\"script", "globalthis", "worker") { isClear = false }
        if effects.isEmpty, isClear { effects.append("read what is on this page") }
        return PlainWords(effects: effects, isClear: isClear)
    }

    /// The texts in quotes that follow a word: the app after `application`, the command after `do shell script`.
    private static func quoted(after word: String, in script: String) -> [String] {
        guard let pattern = try? NSRegularExpression(pattern: "\(NSRegularExpression.escapedPattern(for: word))\\s*\\(?\\s*\"((?:[^\"\\\\]|\\\\.)*)\"", options: [.caseInsensitive]) else { return [] }
        var found: [String] = []
        pattern.enumerateMatches(in: script, range: NSRange(script.startIndex..., in: script)) { match, _, _ in
            guard let match, let range = Range(match.range(at: 1), in: script) else { return }
            let text = script[range].replacingOccurrences(of: "\\\"", with: "\"").replacingOccurrences(of: "\\\\", with: "\\")
            if !found.contains(text) { found.append(text) }
        }
        return found
    }
}

private extension String {
    /// Whether a sign comes after the first place where some text stands.
    func contains(_ sign: Character, after text: String) -> Bool {
        range(of: text).map { self[$0.upperBound...].contains(sign) } ?? false
    }
}
