import Foundation

/// A script or a terminal command that only does what one of Benson's own actions does: listing the open tabs, opening
/// a web page, opening an app, closing one tab, an app or its front window. It becomes that action, so nothing the model wrote runs as a script, and the step is
/// judged by what it does. A question about "a script" would tell the user nothing.
///
/// The whole script has to fit. Anything else in it (a click, another app, a file, page JavaScript) leaves it a script,
/// with the rules for scripts.
public enum BuiltInAction {
    public struct Match: Equatable, Sendable {
        public var op: String
        public var url: String?
        public var target: String?
        /// The browser the script names, or nil when it leaves that to the system.
        public var browser: String?
        /// `close_app`: "window" when only its front window closes.
        public var kind: String?
    }

    /// The step as Benson's own action, or nil to leave it as it is. `browser` is the one Benson's own actions use: a
    /// script for another browser stays a script.
    static func step(for step: ActionStep, browser: () -> String = { SystemToolsEngine.preferredBrowserName() }) -> ActionStep? {
        let match: Match?
        switch step.op {
        case "applescript": match = step.script.flatMap(ofScript)
        case "shell": match = step.command.flatMap(ofCommand)
        default: return nil
        }
        guard let match, match.browser == nil || match.browser == browser() else { return nil }
        return ActionStep(op: match.op, target: match.target, url: match.url, kind: match.kind, expect: step.expect, timeout_ms: step.timeout_ms)
    }

    // MARK: - Terminal commands

    /// `open "https://..."`, with or without `-a "Browser"`, or `open -a "App"` and nothing else.
    public static func ofCommand(_ raw: String) -> Match? {
        guard var words = shellWords(raw), words.first == "open" || words.first == "/usr/bin/open" else { return nil }
        words.removeFirst()
        if words.count == 2, words[0] == "-a", let app = appName(words[1]) { return Match(op: "open_app", target: app) }
        if words.count == 1, words[0].hasPrefix("/"), let app = appName(words[0]) { return Match(op: "open_app", target: app) }
        var browser: String?
        if words.first == "-a" {
            guard words.count > 1, let named = browserName(words[1]) else { return nil }
            browser = named
            words.removeFirst(2)
        }
        guard words.count == 1, let url = webURL(words[0]) else { return nil }
        return Match(op: "open_url", url: url, browser: browser)
    }

    /// The words of one plain command, or nil when the shell would do more than run it (chaining, substitution, files).
    private static func shellWords(_ raw: String) -> [String]? {
        var words: [String] = []
        var word = ""
        var hasWord = false
        var quote: Character?
        for ch in raw.trimmingCharacters(in: .whitespacesAndNewlines) {
            if let open = quote {
                if ch == open { quote = nil; continue }
                if ch == "\\" || (open == "\"" && (ch == "$" || ch == "`")) { return nil }
                word.append(ch)
            } else if ch == "\"" || ch == "'" {
                quote = ch
                hasWord = true
            } else if ch == " " || ch == "\t" {
                if hasWord { words.append(word) }
                word = ""
                hasWord = false
            } else if "\\$`|;&<>()*[]{}~!#\n\r".contains(ch) {
                return nil
            } else {
                word.append(ch)
                hasWord = true
            }
        }
        guard quote == nil else { return nil }
        if hasWord { words.append(word) }
        return words
    }

    // MARK: - AppleScript

    private enum Token: Equatable {
        case word(String)
        case text(String)
        case symbol(Character)

        var word: String? { if case .word(let w) = self { return w } else { return nil } }
        var text: String? { if case .text(let t) = self { return t } else { return nil } }
    }

    public static func ofScript(_ raw: String) -> Match? {
        guard raw.count <= 4_000, var lines = statements(raw), !lines.isEmpty else { return nil }
        if let closed = closedApp(lines) { return closed }
        if let opened = openedApp(lines) { return opened }
        var browser: String?
        if let named = tellTarget(lines[0]) {
            guard let known = browserName(named) else { return nil }
            browser = known
            if lines[0].count > 3 {
                // tell application "X" to ...
                guard lines.count == 1, lines[0][3] == .word("to") else { return nil }
                lines = [Array(lines[0].dropFirst(4))]
            } else {
                guard lines.count >= 3, isEndOfTell(lines[lines.count - 1]) else { return nil }
                lines = Array(lines[1..<(lines.count - 1)])
            }
        }
        // Bringing the browser forward and pausing belong to opening a page; the action does its own.
        lines.removeAll { $0 == [.word("activate")] || $0.first == .word("delay") || $0 == [.word("try")] || $0 == [.word("end"), .word("try")] }
        if lines.count == 1 {
            if let url = openedPage(lines[0]) { return Match(op: "open_url", url: url, browser: browser) }
            guard browser != nil else { return nil }
            if let tab = closedTab(lines[0]) { return Match(op: "close_tab", target: tab, browser: browser) }
        }
        guard let browser, readsTabs(lines) else { return nil }
        return Match(op: "list_tabs", browser: browser)
    }

    /// `tell application "Notes" to quit`, `quit app "Notes"`, or closing its front window. Which app has to be named, and
    /// "saving no" throws work away, so it stays a script.
    private static func closedApp(_ lines: [[Token]]) -> Match? {
        var name: String?
        var said: [Token] = []
        if let app = tellTarget(lines[0]) {
            name = app
            if lines[0].count > 3 {
                guard lines.count == 1, lines[0][3] == .word("to") else { return nil }
                said = Array(lines[0].dropFirst(4))
            } else {
                guard lines.count == 3, isEndOfTell(lines[2]) else { return nil }
                said = lines[1]
            }
        } else if lines.count == 1, lines[0].count == 3, lines[0][0] == .word("quit"), lines[0][1] == .word("application") || lines[0][1] == .word("app") {
            name = lines[0][2].text
            said = [.word("quit")]
        }
        guard let name = name?.trimmingCharacters(in: .whitespacesAndNewlines), !name.isEmpty, !name.contains("/"), !name.hasPrefix("com.") else { return nil }
        let words = said.compactMap(\.word)
        guard words.count == said.count else { return nil }
        if words == ["quit"] { return Match(op: "close_app", target: name) }
        // A browser's window can hold many tabs: that stays a script.
        if browserName(name) == nil, [["close", "window", "1"], ["close", "front", "window"], ["close", "first", "window"]].contains(words) {
            return Match(op: "close_app", target: name, kind: "window")
        }
        return nil
    }

    /// `tell application "Mission Control" to launch`, or `activate`: opening an app and nothing else.
    private static func openedApp(_ lines: [[Token]]) -> Match? {
        guard let name = tellTarget(lines[0]).flatMap(appName) else { return nil }
        let said: [[Token]]
        if lines[0].count > 3 {
            guard lines.count == 1, lines[0][3] == .word("to") else { return nil }
            said = [Array(lines[0].dropFirst(4))]
        } else {
            guard lines.count >= 3, isEndOfTell(lines[lines.count - 1]) else { return nil }
            said = Array(lines[1..<(lines.count - 1)])
        }
        let opens: [[Token]] = [[.word("activate")], [.word("launch")], [.word("reopen")]]
        return said.allSatisfy(opens.contains) ? Match(op: "open_app", target: name) : nil
    }

    /// The name `open_app` takes: a plain name, or an app in the Applications folders. Anywhere else a program may lie
    /// that nobody has installed, and that stays a question.
    private static func appName(_ raw: String) -> String? {
        let name = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty, !name.hasPrefix("-"), !name.hasPrefix("com."), !name.contains(".."), !name.contains("\\") else { return nil }
        guard name.contains("/") else { return name }
        guard name.hasSuffix(".app"), name.hasPrefix("/Applications/") || name.hasPrefix("/System/Applications/") else { return nil }
        return name
    }

    private static func tellTarget(_ line: [Token]) -> String? {
        guard line.count >= 3, line[0] == .word("tell"), line[1] == .word("application") || line[1] == .word("app") else { return nil }
        return line[2].text
    }

    private static func isEndOfTell(_ line: [Token]) -> Bool {
        line == [.word("end"), .word("tell")] || line == [.word("end")]
    }

    /// `open location "..."`, a new tab with that address, or that address set on the tab in front.
    private static func openedPage(_ line: [Token]) -> String? {
        let texts = line.compactMap(\.text)
        guard texts.count == 1, let url = webURL(texts[0]) else { return nil }
        let words = line.compactMap(\.word)
        if words == ["open", "location"] { return url }
        let newTab: Set<String> = [
            "tell", "to", "make", "new", "tab", "tabs", "at", "end", "of", "in", "front", "first", "window", "1", "with", "properties", "url", "document"
        ]
        if words.contains("make"), words.contains("new"), words.contains("tab") || words.contains("document"), words.contains("url"),
           words.allSatisfy(newTab.contains) {
            return url
        }
        let ofFrontWindow = [["front", "window"], ["window", "1"], ["first", "window"]]
        for tab in ["active", "current"] where ofFrontWindow.contains(where: { words == ["set", "url", "of", tab, "tab", "of"] + $0 + ["to"] }) {
            return url
        }
        return nil
    }

    /// `close tab 2 of window 1`, `close active tab of front window`: one tab, by its place.
    private static func closedTab(_ line: [Token]) -> String? {
        let words = line.compactMap(\.word)
        guard words.count == line.count, words.count >= 5, words[0] == "close" || words[0] == "delete" else { return nil }
        let window: Int
        switch Array(words.suffix(3)) {
        case ["of", "front", "window"], ["of", "first", "window"]: window = 1
        case let tail where tail[0] == "of" && tail[1] == "window":
            guard let n = Int(tail[2]), n >= 1 else { return nil }
            window = n
        default: return nil
        }
        switch Array(words[1..<(words.count - 3)]) {
        case ["active", "tab"], ["current", "tab"]: return window == 1 ? BrowserTabs.activeTarget : nil
        case let tab where tab.count == 2 && tab[0] == "tab":
            guard let n = Int(tab[1]), n >= 1 else { return nil }
            return BrowserTabs.place(window: window, index: n)
        default: return nil
        }
    }

    /// Words a script can use to read tabs and put what it read in a list. None of them changes anything.
    private static let readingWords: Set<String> = [
        "tell", "end", "to", "get", "return", "set", "copy", "repeat", "with", "in", "from", "through", "thru", "by", "if", "then", "else", "error",
        "on", "of", "every", "each", "some", "whose", "where", "that", "contains", "contain", "does", "is", "are", "not", "and", "or", "equals", "equal",
        "starts", "ends", "begins", "exists", "as", "text", "string", "list", "record", "integer", "number", "count", "length", "my", "the", "a", "its",
        "it", "me", "first", "last", "front", "current", "active", "item", "items", "delimiters", "applescript", "tab", "tabs", "window", "windows",
        "title", "titles", "name", "names", "url", "urls", "index", "id", "linefeed", "space", "quote", "missing", "value", "true", "false", "timeout",
        "seconds", "second", "considering", "ignoring", "case", "visible", "s"
    ]

    private static func readsTabs(_ lines: [[Token]]) -> Bool {
        var names = Set<String>()
        for line in lines {
            guard let first = line.first?.word else { return false }
            let words = line.map { $0.word ?? "" }
            if first == "set" {
                // Only into the script's own variables: "set URL of tab 1 to ..." would change the browser.
                if words.count > 2, words[1] == "end", words[2] == "of" { continue }
                guard let to = words.firstIndex(of: "to") else { return false }
                let assigned = line[1..<to].compactMap(\.word)
                guard !assigned.isEmpty, !assigned.contains(where: { readingWords.contains($0) && $0 != "applescript" && $0 != "s" && $0 != "text" && $0 != "item" && $0 != "delimiters" })
                else { return false }
                names.formUnion(assigned)
            } else if first == "repeat", words.count > 3, words[1] == "with", !words[2].isEmpty {
                names.insert(words[2])
            } else if first == "on", words.count > 2, words[1] == "error" {
                names.formUnion(words[2...].filter { !$0.isEmpty })
            }
        }
        var seesTabs = false
        for line in lines {
            for (i, token) in line.enumerated() {
                guard let word = token.word else { continue }
                if word == "tab" || word == "tabs" { seesTabs = true }
                if names.contains(word) || word.allSatisfy(\.isNumber) { continue }
                guard readingWords.contains(word) else { return false }
                // "text of current tab" is the page itself, which the list of tabs does not hold.
                if word == "text", i + 1 < line.count, line[i + 1] == .word("of") { return false }
            }
        }
        return seesTabs
    }

    /// One array of tokens per statement, without comments, or nil when the text is not a script this can read.
    private static func statements(_ raw: String) -> [[Token]]? {
        var lines: [[Token]] = [[]]
        let chars = Array(raw)
        var i = 0
        func next(_ offset: Int) -> Character? { i + offset < chars.count ? chars[i + offset] : nil }
        while i < chars.count {
            let ch = chars[i]
            if ch == "\"" || ch == "\u{201C}" || ch == "\u{201D}" {
                var text = ""
                i += 1
                while i < chars.count, chars[i] != "\"", chars[i] != "\u{201C}", chars[i] != "\u{201D}" {
                    if chars[i] == "\\", i + 1 < chars.count { i += 1 }
                    text.append(chars[i])
                    i += 1
                }
                guard i < chars.count else { return nil }
                lines[lines.count - 1].append(.text(text))
                i += 1
            } else if ch == "¬" {
                // The statement goes on after the line break.
                i += 1
                while i < chars.count, chars[i].isWhitespace {
                    let wasBreak = chars[i].isNewline
                    i += 1
                    if wasBreak { break }
                }
            } else if ch.isNewline {
                if !lines[lines.count - 1].isEmpty { lines.append([]) }
                i += 1
            } else if ch.isWhitespace {
                i += 1
            } else if ch == "#" || (ch == "-" && next(1) == "-") {
                while i < chars.count, !chars[i].isNewline { i += 1 }
            } else if ch == "(" && next(1) == "*" {
                i += 2
                while i < chars.count, !(chars[i] == "*" && next(1) == ")") { i += 1 }
                guard i < chars.count else { return nil }
                i += 2
            } else if ch.isLetter || ch.isNumber || ch == "_" {
                var word = ""
                while i < chars.count, chars[i].isLetter || chars[i].isNumber || chars[i] == "_" {
                    word.append(chars[i])
                    i += 1
                }
                lines[lines.count - 1].append(.word(word.lowercased()))
            } else if "{}(),:&=+-<>≠≤≥/*'’.".contains(ch) {
                lines[lines.count - 1].append(.symbol(ch))
                i += 1
            } else {
                return nil
            }
        }
        if lines.last?.isEmpty == true { lines.removeLast() }
        return lines
    }

    // MARK: - Shared

    private static func browserName(_ raw: String) -> String? {
        SystemToolsEngine.canonicalSupportedBrowserName(appName: raw)
    }

    private static func webURL(_ raw: String) -> String? {
        let url = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        let low = url.lowercased()
        guard low.hasPrefix("https://") || low.hasPrefix("http://"), SafetyGate.tryNormalizeHTTPURL(url) != nil else { return nil }
        return url
    }
}
