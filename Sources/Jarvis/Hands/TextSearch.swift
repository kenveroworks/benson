import Foundation

/// The places in a long text that a question is about, with the lines around them. No list of small words is needed: a word
/// counts for more the fewer lines have it. The same as `TextSearch.cs` on Windows and Linux.
enum TextSearch {
    private static let linesAround = 2
    /// A paragraph can be one long line. In parts it can be told without telling all of it.
    private static let longestLine = 400

    /// nil when no word of the question is in the text.
    static func around(_ text: String, about question: String, most: Int) -> String? {
        let lines = lines(of: text)
        var worth = [Double](repeating: 0, count: lines.count)
        for word in Set(question.lowercased().split { !$0.isLetter && !$0.isNumber }) {
            let at = Set(lines.indices.filter { lines[$0].range(of: word, options: .caseInsensitive) != nil })
            guard !at.isEmpty else { continue }
            let each = log(1 + Double(lines.count) / Double(at.count))
            // A sentence goes on in the next line, so a word there counts too, but only half.
            for i in Set(at.flatMap { [$0 - 1, $0, $0 + 1] }) where lines.indices.contains(i) { worth[i] += at.contains(i) ? each : each / 2 }
        }
        guard let best = worth.max(), best > 0 else { return nil }

        var told = Set<Int>(), length = 0
        for line in lines.indices.filter({ worth[$0] >= best / 2 }).sorted(by: { (-worth[$0], $0) < (-worth[$1], $1) }) {
            var part = Set((line - linesAround)...(line + linesAround)).filter { lines.indices.contains($0) }
            if let heading = heading(of: line, in: lines) { part.insert(heading) }
            part.subtract(told)
            let more = part.reduce(0) { $0 + lines[$1].count + 3 }
            if !told.isEmpty, length + more > most { break }
            length += more
            told.formUnion(part)
        }

        var found = "", last = -1
        for i in told.sorted() {
            if i > last + 1 { found += "\u{2026}\n" }
            found += lines[i] + "\n"
            last = i
        }
        return last < lines.count - 1 ? found + "\u{2026}" : String(found.dropLast())
    }

    /// The page, slide or sheet that a line is on. Our own readers write it as a line in brackets.
    private static func heading(of line: Int, in lines: [String]) -> Int? { lines[...line].lastIndex { $0.hasPrefix("[") && $0.hasSuffix("]") } }

    private static func lines(of text: String) -> [String] {
        var all: [String] = []
        for whole in text.split(whereSeparator: \.isNewline) {
            var line = whole[...]
            while line.last?.isWhitespace == true { line.removeLast() }
            while line.count > longestLine {
                let part = line.prefix(longestLine + 1), cut = part.lastIndex(of: " ").flatMap { $0 > line.startIndex ? $0 : nil } ?? line.index(line.startIndex, offsetBy: longestLine)
                all.append(String(line[..<cut]))
                line = line[cut...].drop { $0.isWhitespace }
            }
            if !line.isEmpty { all.append(String(line)) }
        }
        return all
    }
}
