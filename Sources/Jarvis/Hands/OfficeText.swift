import Compression
import Foundation

/// The words in a Word, Excel, PowerPoint or OpenDocument file. Such a file is a zip of XML, so no office program is needed.
/// Pictures and formulas are left out, each row of a table is one line with tabs in it, and a number reads the way the
/// sheet shows it. The same as
/// `OfficeText.cs` on Windows and Linux. Older Word files are read by macOS itself.
enum OfficeText {
    /// So much XML is unpacked at most. A small file can unpack to any size.
    private static let mostXML = 48 * 1024 * 1024
    /// A table can say that an empty cell or row is repeated a million times.
    private static let mostRepeats = 64

    static func isKnown(_ ext: String) -> Bool {
        ["docx", "docm", "dotx", "xlsx", "xlsm", "pptx", "pptm", "ppsx", "odt", "ods", "odp", "ott", "ots", "otp"].contains(ext.lowercased())
    }

    /// nil when the file is none of these, is locked with a password or is broken. Reading stops soon after `most` characters.
    static func read(_ file: Data, most: Int) -> String? {
        guard let from = Zip(file, mostOutput: mostXML) else { return nil }
        let text = Lines(most: most)
        do {
            if from.has("content.xml") { try readOpenDocument(from, text) }
            else if from.has("word/document.xml") { try readParts(from, text, ["word/document.xml"], each: nil) }
            else if from.has("xl/workbook.xml") { try readWorkbook(from, text) }
            else if from.has("ppt/presentation.xml") { try readParts(from, text, listed(from, main: "ppt/presentation.xml", element: "sldId").map(\.path), each: "Slide") }
            else { return nil }
        } catch { return nil }
        return text.end()
    }

    // MARK: Word and PowerPoint

    /// Both call a paragraph "p", a piece of text "t", a table row "tr" and a cell "tc".
    private static func readParts(_ from: Zip, _ text: Lines, _ parts: [String], each: String?) throws {
        for (at, part) in parts.enumerated() {
            if let each { text.heading("\(each) \(at + 1)") }
            var cells = 0, isText = false
            try from.walk(part) { node in
                switch node {
                // Word keeps the text of a drawing twice, the second time for programs that cannot show the first.
                case .start("Fallback", _, _): return .skip
                case .start("t", _, _): isText = true
                case .end("t"): isText = false
                case .text(let words): if isText { text.add(words) }
                case .start("tab", let its, _) where its.isEmpty: text.add("\t")
                case .start("br", _, _), .start("cr", _, _): text.add(cells > 0 ? " " : "\n")
                case .start("tc", _, _): cells += 1
                case .end("tc"): cells -= 1; text.endCell()
                case .end("tr"): text.endRow()
                case .end("p"): if cells > 0 { text.add(" ") } else { text.endLine() }
                default: break
                }
                return text.isFull ? .stop : .goOn
            }
        }
    }

    // MARK: OpenDocument

    private static func readOpenDocument(_ from: Zip, _ text: Lines) throws {
        var cells: [Int] = [], paragraphs = 0, page = 0, row = 0, rows = 1, isSheets = false
        func repeats(_ its: [String: String], _ name: String) -> Int { min(max(its[name].flatMap(Int.init) ?? 1, 1), mostRepeats) }
        try from.walk("content.xml") { node in
            switch node {
            case .text(let words): if paragraphs > 0 { text.add(words) }
            case .start("tracked-changes", _, _), .start("annotation", _, _), .start("forms", _, _): return .skip
            case .start("page", _, "draw"): page += 1; text.heading("Slide \(page)")
            case .start("spreadsheet", _, _): isSheets = true
            case .start("table", let its, _): if isSheets, let name = its["name"] { text.heading(name); row = 0 }
            case .start("p", _, _), .start("h", _, _): paragraphs += 1
            case .end("p"), .end("h"): paragraphs -= 1; if !cells.isEmpty { text.add(" ") } else { text.endLine() }
            case .start("s", let its, _): text.add(String(repeating: " ", count: repeats(its, "c")))
            case .start("tab", _, _): text.add("\t")
            case .start("line-break", _, _): text.add(cells.isEmpty ? "\n" : " ")
            case .start("table-cell", let its, _), .start("covered-table-cell", let its, _): cells.append(repeats(its, "number-columns-repeated"))
            case .end("table-cell"), .end("covered-table-cell"): text.endCell(times: cells.popLast() ?? 1)
            case .start("table-row", let its, _):
                guard isSheets else { break }
                rows = max(its["number-rows-repeated"].flatMap(Int.init) ?? 1, 1)
                text.add("\(row + 1)")
                text.endCell()
            case .end("table-row"):
                text.endRow(number: isSheets ? "\(row + 1)" : nil)
                row &+= rows
            default: break
            }
            return text.isFull ? .stop : .goOn
        }
    }

    // MARK: Excel

    private static func readWorkbook(_ from: Zip, _ text: Lines) throws {
        var shared: [String] = [], one = "", isText = false
        try from.walk("xl/sharedStrings.xml") { node in
            switch node {
            case .start("rPh", _, _): return .skip
            case .start("t", _, _): isText = true
            case .end("t"): isText = false
            case .text(let words): if isText { one += words }
            case .end("si"): shared.append(one); one = ""
            default: break
            }
            return .goOn
        }
        let formats = try numberFormats(from)
        for sheet in try listed(from, main: "xl/workbook.xml", element: "sheet") {
            text.heading(sheet.name)
            var kind = "", value = "", column = 0, at = 0, row = 0, style = 0, isValue = false
            try from.walk(sheet.path) { node in
                switch node {
                case .start("row", let its, _):
                    at = 0
                    row = its["r"].flatMap(Int.init) ?? row &+ 1
                    text.add("\(row)")
                    text.endCell()
                case .start("c", let its, _):
                    column = columnOf(its["r"]) ?? at + 1
                    (kind, value) = (its["t"] ?? "", "")
                    style = its["s"].flatMap(Int.init) ?? 0
                case .start("v", _, _), .start("t", _, _): isValue = true
                case .end("v"), .end("t"): isValue = false
                case .text(let words): if isValue { value += words }
                case .end("c") where !value.isEmpty:
                    if column - at > 1 { text.endCell(times: min(column - at - 1, mostRepeats)) }
                    at = column
                    switch kind {
                    case "s": text.add(Int(value).flatMap { shared.indices.contains($0) ? shared[$0] : nil } ?? value)
                    case "b": text.add(value == "1" ? "TRUE" : "FALSE")
                    case "", "n": text.add(asShown(value, formats.indices.contains(style) ? formats[style] : nil))
                    default: text.add(value)
                    }
                    text.endCell()
                case .end("row"): text.endRow(number: "\(row)")
                default: break
                }
                return text.isFull ? .stop : .goOn
            }
        }
    }

    private static func columnOf(_ cell: String?) -> Int? {
        var column = 0
        for c in (cell ?? "").utf8.prefix(4) {
            guard (65...90).contains(c) else { break }
            column = column * 26 + Int(c) - 64
        }
        return (1...16_384).contains(column) ? column : nil
    }

    /// How each style of a cell shows a number: "0.00%", "yyyy-mm-dd" or nothing special. A date is kept as the number of days
    /// since 1900 and a share of 9.1% as 0.0910384615384615, so only the style says what the user sees.
    private static func numberFormats(_ from: Zip) throws -> [String?] {
        var own: [Int: String] = [:], found: [String?] = [], isInCells = false
        try from.walk("xl/styles.xml") { node in
            switch node {
            case .start("cellXfs", _, _): isInCells = true
            case .end("cellXfs"): isInCells = false
            case .start("numFmt", let its, _): if let id = its["numFmtId"].flatMap(Int.init) { own[id] = its["formatCode"] }
            case .start("xf", let its, _) where isInCells: found.append(its["numFmtId"].flatMap(Int.init).flatMap { own[$0] ?? CellNumber.builtIn($0) })
            default: break
            }
            return .goOn
        }
        return found
    }

    private static func asShown(_ value: String, _ format: String?) -> String {
        format.map(isDateFormat) == true ? asDate(value) : CellNumber.shown(value, format: format)
    }

    private static func isDateFormat(_ code: String) -> Bool {
        var isQuoted = false, isBracketed = false, isEscaped = false
        for c in code.lowercased() {
            if isEscaped { isEscaped = false; continue }
            switch c {
            case "\\": isEscaped = true
            case "\"": isQuoted.toggle()
            case "[": isBracketed = true
            case "]": isBracketed = false
            case "y", "m", "d", "h": if !isQuoted, !isBracketed { return true }
            default: break
            }
        }
        return false
    }

    private static func asDate(_ days: String) -> String {
        guard let n = Double(days), (0...2_958_465).contains(n) else { return days }
        let format = DateFormatter()
        format.locale = Locale(identifier: "en_US_POSIX")
        format.timeZone = TimeZone(identifier: "UTC")
        format.dateFormat = n < 1 ? "HH:mm:ss" : abs(n - n.rounded()) < 1e-9 ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss"
        // Day 0 is 30 December 1899.
        return format.string(from: Date(timeIntervalSince1970: ((n - 25_569) * 86_400).rounded()))
    }

    // MARK: What they have in common

    /// The sheets or slides in the order the user sees them. The main part names them and a second one says where each is.
    private static func listed(_ from: Zip, main: String, element: String) throws -> [(name: String, path: String)] {
        let cut = main.lastIndex(of: "/").map(main.index(after:)) ?? main.startIndex, folder = String(main[..<cut])
        var places: [String: String] = [:], found: [(String, String)] = []
        try from.walk("\(folder)_rels/\(main[cut...]).rels") { node in
            if case .start("Relationship", let its, _) = node, let id = its["Id"], let target = its["Target"] { places[id] = target.hasPrefix("/") ? String(target.dropFirst()) : folder + target }
            return .goOn
        }
        try from.walk(main, keepsPrefixes: true) { node in
            if case .start(element, let its, _) = node, let path = its["r:id"].flatMap({ places[$0] }) { found.append((its["name"] ?? "", path)) }
            return .goOn
        }
        return found
    }

    /// The text line by line, with a tab behind each cell.
    private final class Lines {
        private var all = ""
        private var line = ""
        private var length = 0
        private let most: Int
        init(most: Int) { self.most = most }

        var isFull: Bool { length > most }

        func add(_ text: String) { line += text; length += text.count }

        func heading(_ name: String) {
            endLine()
            while all.hasSuffix("\n") { all.removeLast() }
            all += (all.isEmpty ? "" : "\n\n") + "[\(name.trimmingCharacters(in: .whitespacesAndNewlines))]\n"
        }

        /// Each cell begins where the one before it ended, so what a cell says is without the spaces around it.
        func endCell(times: Int = 1) {
            while line.hasSuffix(" ") { line.removeLast() }
            let cell = line.lastIndex(of: "\t").map { String(line[line.index(after: $0)...]) } ?? line
            line += "\t" + String(repeating: cell + "\t", count: max(0, times - 1))
            length += (cell.count + 1) * times
        }

        /// `number`: of the row, which stands in front of it. A row with nothing else in it is left out.
        func endRow(number: String? = nil) {
            if let number, line.trimmingCharacters(in: .whitespacesAndNewlines) == number { line = "" } else { endLine() }
        }

        func endLine() {
            while line.last?.isWhitespace == true { line.removeLast() }
            // Two empty lines say no more than one.
            if !line.isEmpty || !all.isEmpty && !all.hasSuffix("\n\n") { all += line + "\n" }
            line = ""
        }

        func end() -> String {
            endLine()
            return all.trimmingCharacters(in: .whitespacesAndNewlines)
        }
    }

    // MARK: The zip

    enum Node { case start(String, [String: String], String), end(String), text(String) }
    enum Next { case goOn, skip, stop }
    private struct Broken: Error {}

    /// The parts of a zip file, unpacked one at a time.
    private final class Zip {
        private let file: [UInt8]
        private var parts: [String: (at: Int, packed: Int, isPacked: Bool)] = [:]
        private var left: Int

        init?(_ data: Data, mostOutput: Int) {
            file = [UInt8](data)
            left = mostOutput
            // The list of the parts is at the end of the file, before a comment of any length.
            guard file.count >= 22, let end = stride(from: file.count - 22, through: max(0, file.count - 65_557), by: -1).first(where: { number($0, 4) == 0x0605_4B50 }),
                  let count = number(end + 10, 2), var at = number(end + 16, 4) else { return nil }
            for _ in 0..<count {
                guard number(at, 4) == 0x0201_4B50, let flags = number(at + 8, 2), let method = number(at + 10, 2), let packed = number(at + 20, 4), let name = number(at + 28, 2),
                      let extra = number(at + 30, 2), let comment = number(at + 32, 2), let start = number(at + 42, 4), at + 46 + name <= file.count else { return nil }
                // Locked with a password, or packed in a way that office programs do not use.
                if flags & 1 == 0, method == 0 || method == 8 { parts[String(decoding: file[(at + 46)..<(at + 46 + name)], as: UTF8.self)] = (start, packed, method == 8) }
                at += 46 + name + extra + comment
            }
        }

        private func number(_ at: Int, _ length: Int) -> Int? {
            guard at >= 0, at + length <= file.count else { return nil }
            return (0..<length).reduce(0) { $0 | Int(file[at + $1]) << (8 * $1) }
        }

        func has(_ name: String) -> Bool { parts[name] != nil }

        private func open(_ name: String) throws -> Data? {
            guard let part = parts[name] else { return nil }
            guard number(part.at, 4) == 0x0403_4B50, let nameLength = number(part.at + 26, 2), let extra = number(part.at + 28, 2) else { throw Broken() }
            let start = part.at + 30 + nameLength + extra
            guard start + part.packed <= file.count else { throw Broken() }
            let data = part.isPacked ? try inflate(start..<(start + part.packed)) : Data(file[start..<(start + part.packed)])
            left -= data.count
            guard left >= 0 else { throw Broken() }
            return data
        }

        /// What the zip says about the size can be a lie, so it is counted.
        private func inflate(_ range: Range<Int>) throws -> Data {
            var out = Data()
            var at = range.lowerBound
            let packed = file
            let reader = try InputFilter(.decompress, using: .zlib) { (length: Int) -> Data? in
                guard at < range.upperBound else { return nil }
                let end = min(at + length, range.upperBound)
                defer { at = end }
                return Data(packed[at..<end])
            }
            while let piece = try reader.readData(ofLength: 81_920), !piece.isEmpty {
                out.append(piece)
                guard out.count <= left else { throw Broken() }
            }
            return out
        }

        /// Goes through the elements and the text of a part. Nothing outside the file is ever read, and a part that names
        /// things of its own (a DOCTYPE) is refused. `keepsPrefixes`: attributes are called "r:id" and not "id".
        func walk(_ name: String, keepsPrefixes: Bool = false, _ each: @escaping (Node) -> Next) throws {
            guard let data = try open(name) else { return }
            guard data.prefix(4_096).range(of: Data("<!DOCTYPE".utf8)) == nil else { throw Broken() }
            let walker = Walker(keepsPrefixes: keepsPrefixes, each), parser = XMLParser(data: data)
            parser.shouldResolveExternalEntities = false
            parser.delegate = walker
            guard parser.parse() || walker.hasStopped else { throw Broken() }
        }
    }

    private final class Walker: NSObject, XMLParserDelegate {
        private let each: (Node) -> Next, keepsPrefixes: Bool
        private var skipped = 0
        private(set) var hasStopped = false
        init(keepsPrefixes: Bool, _ each: @escaping (Node) -> Next) { (self.keepsPrefixes, self.each) = (keepsPrefixes, each) }

        private func split(_ name: String) -> (prefix: String, name: String) {
            guard let colon = name.firstIndex(of: ":") else { return ("", name) }
            return (String(name[..<colon]), String(name[name.index(after: colon)...]))
        }

        private func tell(_ node: Node, _ parser: XMLParser) {
            guard !hasStopped else { return }
            switch each(node) {
            case .goOn: break
            case .skip: skipped = 1
            case .stop: hasStopped = true; parser.abortParsing()
            }
        }

        func parser(_ parser: XMLParser, didStartElement name: String, namespaceURI: String?, qualifiedName: String?, attributes: [String: String]) {
            if skipped > 0 { skipped += 1; return }
            let its = keepsPrefixes ? attributes : Dictionary(attributes.filter { !$0.key.hasPrefix("xmlns") }.map { (split($0.key).name, $0.value) }) { a, _ in a }
            let (prefix, local) = split(name)
            tell(.start(local, its, prefix), parser)
        }

        func parser(_ parser: XMLParser, didEndElement name: String, namespaceURI: String?, qualifiedName: String?) {
            if skipped > 0 { skipped -= 1; return }
            tell(.end(split(name).name), parser)
        }

        func parser(_ parser: XMLParser, foundCharacters string: String) { if skipped == 0 { tell(.text(string), parser) } }
        func parser(_ parser: XMLParser, foundCDATA block: Data) { if skipped == 0 { tell(.text(String(decoding: block, as: UTF8.self)), parser) } }
    }
}
