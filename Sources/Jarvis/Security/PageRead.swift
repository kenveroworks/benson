import Foundation

/// A command that does nothing but read pages of the web: which addresses it asks for, and the files among the temporary
/// ones that it keeps them in. When the user has allowed one, the next command that only reads the same page tells the
/// outside nothing new, so it is no second question.
///
/// It has to be certain. Whatever a shell might read in another way than this does is no `PageRead`, and is asked about.
struct PageRead: Equatable, Sendable {
    /// The addresses, each with what else goes out with it.
    private(set) var asks: Set<String> = []
    /// The files it puts something in.
    private(set) var writes: Set<String> = []
    /// The files it reads and has not written itself.
    private(set) var reads: Set<String> = []

    init() {}

    /// Nil when it does anything else.
    init?(_ command: String, isPublic: (URL) -> Bool) {
        guard let parts = Self.parts(command) else { return nil }
        for part in parts {
            guard let program = part.words.first else { return nil }
            let words = Array(part.words.dropFirst())
            guard program == "curl" ? !part.isPiped && curl(words, isPublic) : picks(program, words, isPiped: part.isPiped) else { return nil }
            for path in part.writesTo { guard keep(path) else { return nil } }
        }
        guard !asks.isEmpty || !reads.isEmpty else { return nil }
    }

    /// Whether it does only what was allowed before. A file that is there and is not from such a command stays as it is.
    func isCovered(by allowed: PageRead, isNew: (String) -> Bool = Self.isNew) -> Bool {
        asks.isSubset(of: allowed.asks) && reads.isSubset(of: allowed.reads.union(allowed.writes))
            && writes.allSatisfy { allowed.writes.contains($0) || isNew($0) }
    }

    mutating func add(_ other: PageRead) {
        asks.formUnion(other.asks)
        writes.formUnion(other.writes)
        reads.formUnion(other.reads)
    }

    static func isNew(_ path: String) -> Bool { (try? FileManager.default.attributesOfItem(atPath: path)) == nil }

    // MARK: - What the parts of it do

    /// A plain file right among the temporary ones, by its name.
    private static func file(_ path: String) -> String? {
        guard path.range(of: #"^/(private/)?tmp/[A-Za-z0-9][A-Za-z0-9_-]{0,80}(\.(html?|txt|json|xml|md|csv))?$"#, options: .regularExpression) != nil else { return nil }
        return path.hasPrefix("/private") ? String(path.dropFirst("/private".count)) : path
    }

    /// Output that goes nowhere, or into such a file.
    private mutating func keep(_ path: String) -> Bool {
        if path == "/dev/null" { return true }
        guard let file = Self.file(path) else { return false }
        writes.insert(file)
        return true
    }

    private mutating func curl(_ words: [String], _ isPublic: (URL) -> Bool) -> Bool {
        var address: String?, sent: [String] = [], rest = words[...]
        while let word = rest.popFirst() {
            guard word.hasPrefix("-") else {
                guard address == nil, word.range(of: #"^https?://[^\s\[\]{}\\]+$"#, options: .regularExpression) != nil,
                      let url = URL(string: word), url.user == nil, isPublic(url) else { return false }
                address = word.hasSuffix("/") ? String(word.dropLast()) : word
                continue
            }
            var option = word, value: String?
            switch word {
            case "--silent", "--show-error", "--location", "--fail", "--compressed", "--include", "--head", "--verbose": continue
            case "--output": option = "-o"
            case "--max-time", "--connect-timeout": option = "-m"
            case "--user-agent": option = "-A"
            case "--header": option = "-H"
            case "--write-out": option = "-w"
            default:
                // Letters may stand together, and the last of them may have its value right behind it.
                var letters = word.dropFirst()
                while let letter = letters.first, "sSLfiIvg".contains(letter) { letters.removeFirst() }
                guard let letter = letters.popFirst() else { if word.count > 1 { continue } else { return false } }
                option = "-\(letter)"
                if !letters.isEmpty { value = String(letters) }
            }
            guard let value = value ?? rest.popFirst() else { return false }
            switch option {
            case "-o": guard value == "-" || keep(value) else { return false }
            case "-m": guard Self.isNumber(value) else { return false }
            // What browsers call themselves, and nothing more, says nothing.
            case "-A": if value != "Mozilla/5.0" { sent.append("A \(value)") }
            case "-H":
                guard !value.hasPrefix("@") else { return false }
                sent.append("H \(value)")
            case "-w": guard value.range(of: #"^(%\{[a-z_]+\}|[ :]|\\n)*$"#, options: .regularExpression) != nil else { return false }
            default: return false
            }
        }
        guard let address else { return false }
        asks.insert(([address] + sent.sorted()).joined(separator: "\n"))
        return true
    }

    /// What picks from a page: the letters that stand alone, and those that a value belongs to.
    private static let pickers: [String: (alone: String, withValue: String)] = [
        "grep": ("ivcnowxEFqPahH", "ABCme"), "head": ("", "nc"), "tail": ("", "nc"), "wc": ("lwmc", ""), "cat": ("n", ""), "sort": ("nruhf", ""),
        "uniq": ("cdiu", ""), "cut": ("s", "dfcb"), "tr": ("dsc", ""), "sed": ("nE", ""), "echo": ("", "")
    ]

    private mutating func picks(_ program: String, _ words: [String], isPiped: Bool) -> Bool {
        guard let letters = Self.pickers[program] else { return false }
        var others: [String] = [], hasPattern = false, rest = words[...]
        while let word = rest.popFirst() {
            guard word.hasPrefix("-"), word != "-", program != "echo" else {
                others.append(word)
                continue
            }
            var options = word.dropFirst()
            if ["head", "tail", "grep"].contains(program), Self.isNumber(String(options)) { continue }
            while let letter = options.popFirst() {
                if letters.alone.contains(letter) { continue }
                guard letters.withValue.contains(letter), let value = options.isEmpty ? rest.popFirst() : String(options) else { return false }
                if letter == "e" { hasPattern = true } else if program != "cut", value.range(of: #"^\+?[0-9]+$"#, options: .regularExpression) == nil { return false }
                break
            }
        }
        switch program {
        case "echo": return true
        case "tr": return isPiped
        case "grep" where !hasPattern, "sed":
            guard let first = others.first, program != "sed" || first.range(of: #"^[0-9]+(,([0-9]+|\$))?p$"#, options: .regularExpression) != nil else { return false }
            others.removeFirst()
        // The second one would be written to.
        case "uniq": guard others.count <= 1 else { return false }
        default: break
        }
        guard isPiped || !others.isEmpty else { return false }
        for path in others {
            guard let file = Self.file(path) else { return false }
            if !writes.contains(file) { reads.insert(file) }
        }
        return true
    }

    private static func isNumber(_ text: String) -> Bool { !text.isEmpty && text.utf8.allSatisfy { (48...57).contains($0) } }

    // MARK: - The words of it

    private struct Part {
        var words: [String] = []
        var writesTo: [String] = []
        /// It gets what the command before it says.
        var isPiped = false
    }

    /// Bare words of plain signs, words in quotes that hold nothing for the shell, and what joins commands or sends their
    /// output to a file. Nil for anything else.
    private static func parts(_ command: String) -> [Part]? {
        // Not by letters: a mark that joins the sign before it would hide a quote from this and not from the shell.
        let signs = Array(command.trimmingCharacters(in: .whitespaces).unicodeScalars)
        guard !signs.contains(where: { $0.value < 32 && $0 != "\t" || $0.value == 127 }) else { return nil }
        var parts: [Part] = [], part = Part(), word = String.UnicodeScalarView(), hasWord = false, isBare = true, toFile = false
        func endWord() {
            guard hasWord else { return }
            if toFile { part.writesTo.append(String(word)) } else { part.words.append(String(word)) }
            (word, hasWord, isBare, toFile) = (String.UnicodeScalarView(), false, true, false)
        }
        /// False when there is nothing before what ends it, or no file behind a `>`.
        func endPart(isPiped: Bool = false) -> Bool {
            endWord()
            guard !toFile, !part.words.isEmpty else { return false }
            parts.append(part)
            part = Part(isPiped: isPiped)
            return true
        }
        var i = 0
        func next(_ ahead: Int = 0) -> Unicode.Scalar? { i + ahead < signs.count ? signs[i + ahead] : nil }
        while let sign = next() {
            i += 1
            switch sign {
            case " ", "\t": endWord()
            case "'":
                (hasWord, isBare) = (true, false)
                guard let end = signs[i...].firstIndex(of: "'") else { return nil }
                word.append(contentsOf: signs[i..<end])
                i = end + 1
            case "\"":
                (hasWord, isBare) = (true, false)
                while true {
                    guard let inside = next() else { return nil }
                    i += 1
                    if inside == "\"" { break }
                    if inside == "`" || inside == "$" && next() != "\"" { return nil }
                    if inside == "\\" {
                        guard let hidden = next(), hidden != "$", hidden != "`" else { return nil }
                        i += 1
                        if hidden != "\"", hidden != "\\" { word.append(inside) }
                        word.append(hidden)
                    } else { word.append(inside) }
                }
            case ";": guard endPart() else { return nil }
            case "&":
                guard next() == "&" else { return nil }
                i += 1
                guard endPart() else { return nil }
            case "|":
                if next() == "|" { i += 1; guard endPart() else { return nil } } else { guard next() != "&", endPart(isPiped: true) else { return nil } }
            case ">":
                if hasWord {
                    guard isBare, !toFile, word.count == 1, word.first == "1" || word.first == "2" else { return nil }
                    (word, hasWord) = (String.UnicodeScalarView(), false)
                }
                guard !toFile else { return nil }
                if next() == "&" {
                    guard next(1) == "1", next(2) == nil || " \t;|&".unicodeScalars.contains(next(2)!) else { return nil }
                    i += 2
                } else {
                    guard next() != ">", next() != "|" else { return nil }
                    toFile = true
                }
            case "a"..."z", "A"..."Z", "0"..."9", "_", ".", "/", ":", ",", "@", "+", "-", "%":
                hasWord = true
                word.append(sign)
            case "=" where hasWord: word.append(sign)
            default: return nil
            }
        }
        // A `;` at the very end is fine, and an open pipe is not.
        if part.words.isEmpty, !hasWord, part.writesTo.isEmpty, !toFile, !part.isPiped { return parts.isEmpty ? nil : parts }
        return endPart() ? parts : nil
    }
}
