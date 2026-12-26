import Foundation

/// A number the way a cell of a sheet shows it: 0.0910384615384615 with the look "0.00%" is 9.10%. The same as `AsShown` in
/// `OfficeText.cs` on Windows and Linux.
enum CellNumber {
    static func shown(_ value: String, format: String?) -> String {
        guard let n = Double(value), n.isFinite else { return value }
        if let format, let shown = shown(n, format: format) { return shown }
        // Without a look of its own a cell shows up to 11 digits, and long whole numbers are often no amounts but names of something.
        guard value.contains(where: { ".eE".contains($0) }) else { return value }
        guard (1e-4..<1e11).contains(abs(n)) || n == 0 else { return String(format: "%.11G", n) }
        return digits(abs(n), leastWhole: 1, leastAfter: 0, mostAfter: 10).map { (n < 0 && $0 != "0" ? "-" : "") + $0 } ?? value
    }

    /// The looks that Excel knows by number only. Those of a country (5 to 8, 41 to 44) are kept without its currency.
    static func builtIn(_ format: Int) -> String? {
        switch format {
        case 1: "0"
        case 2: "0.00"
        case 3, 5, 6, 37, 38, 41, 42: "#,##0"
        case 4, 7, 8, 39, 40, 43, 44: "#,##0.00"
        case 9: "0%"
        case 10: "0.00%"
        case 14...22, 45...47: "yyyy-mm-dd"
        default: nil
        }
    }

    private enum Piece { case words(String), digit(Character), point, comma, percent, power(least: Int, showsPlus: Bool) }

    /// nil for looks that are left alone, such as fractions and conditions: the number then stands as it is.
    private static func shown(_ n: Double, format: String) -> String? {
        guard let parts = pieces(format), parts.joined().contains(where: { if case .digit = $0 { true } else { false } }) else { return nil }
        // One look for what is above zero, one for what is below and one for zero, when there are so many.
        if n == 0 { return written(0, parts.count > 2 ? parts[2] : parts[0])?.trimmingCharacters(in: .whitespaces) }
        if n < 0, parts.count > 1, !parts[1].isEmpty { return written(-n, parts[1])?.trimmingCharacters(in: .whitespaces) }
        guard let words = written(abs(n), parts[0])?.trimmingCharacters(in: .whitespaces) else { return nil }
        return n < 0 && words.contains { ("1"..."9").contains($0) } ? "-" + words : words
    }

    private static func pieces(_ format: String) -> [[Piece]]? {
        var all: [[Piece]] = [[]], rest = Substring(format)
        reading: while let c = rest.popFirst() {
            var next: Piece?
            switch c {
            case "\"":
                guard let end = rest.firstIndex(of: "\"") else { return nil }
                next = .words(String(rest[..<end]))
                rest = rest[rest.index(after: end)...]
            case "\\": next = rest.popFirst().map { .words(String($0)) }
            // Room as wide as the next character, or that character repeated until the cell is full.
            case "_", "*": _ = rest.popFirst()
            case "[":
                guard let end = rest.firstIndex(of: "]"), let first = rest.first, !"<>=".contains(first) else { return nil }
                // [$€-407] is a currency, everything else a colour or a country.
                if first == "$" { next = .words(String(rest[..<end].dropFirst().prefix { $0 != "-" })) }
                rest = rest[rest.index(after: end)...]
            case ";":
                // The fourth look is the one of words.
                if all.count == 3 { break reading }
                all.append([])
            case "/", "@": return nil
            case "0", "#", "?": next = .digit(c)
            case ".": next = .point
            case ",": next = .comma
            case "%": next = .percent
            case "E" where rest.first == "+" || rest.first == "-", "e" where rest.first == "+" || rest.first == "-":
                let sign = rest.removeFirst(), zeros = rest.prefix { $0 == "0" }.count
                rest = rest.dropFirst(zeros)
                next = .power(least: zeros, showsPlus: sign == "+")
            default: next = .words(String(c))
            }
            if let next { all[all.count - 1].append(next) }
        }
        return all
    }

    private static func written(_ n: Double, _ pieces: [Piece]) -> String? {
        var whole: [Character] = [], after: [Character] = [], isAfter = false, hundreds = 0, commas = 0, inThousands = 0, thousands = false, power: (least: Int, showsPlus: Bool)?
        var hasWordsInside = false, wordsSinceDigit = false
        for piece in pieces {
            switch piece {
            case .digit(let c):
                if wordsSinceDigit, !whole.isEmpty { hasWordsInside = true }
                if commas > 0, !isAfter { thousands = true }
                commas = 0
                if isAfter { after.append(c) } else { whole.append(c) }
                wordsSinceDigit = false
            case .words: wordsSinceDigit = true
            case .point: (isAfter, inThousands, commas) = (true, inThousands + commas, 0)
            // Between digits it stands for the thousands, behind them for "in thousands".
            case .comma: if !whole.isEmpty || !after.isEmpty { commas += 1 }
            case .percent: hundreds += 1
            case .power(let least, let plus): power = (least, plus)
            }
        }
        var n = n * pow(100, Double(hundreds)) / pow(1_000, Double(inThousands + commas))
        let leastWhole = whole.filter { $0 == "0" }.count, leastAfter = after.filter { $0 == "0" }.count

        var exponent = ""
        if let power {
            guard whole.count == 1, !hasWordsInside else { return nil }
            let e = n == 0 ? 0 : Int(floor(log10(n)))
            n /= pow(10, Double(e))
            exponent = "E" + (e < 0 ? "-" : power.showsPlus ? "+" : "") + String(repeating: "0", count: max(0, power.least - String(abs(e)).count)) + String(abs(e))
        }
        guard var number = digits(n, leastWhole: leastWhole, leastAfter: leastAfter, mostAfter: after.count) else { return nil }
        if thousands { number = grouped(number) }

        if hasWordsInside {
            // "000-00-0000": the digits are laid into their places from the right.
            guard !isAfter, !thousands else { return nil }
            var left = Array(number), out = "", places = whole.count
            for piece in pieces.reversed() {
                switch piece {
                case .digit(let c):
                    places -= 1
                    if places == 0 { out = String(left) + (left.isEmpty && c == "0" ? "0" : "") + out; left = [] }
                    else if let last = left.popLast() { out = String(last) + out }
                    else if c == "0" { out = "0" + out }
                case .words(let words): out = words + out
                case .percent: out = "%" + out
                default: break
                }
            }
            return out
        }
        var out = "", isWritten = whole.isEmpty && after.isEmpty
        for piece in pieces {
            switch piece {
            case .digit, .point: if !isWritten { out += number; isWritten = true }
            case .words(let words): out += words
            case .percent: out += "%"
            case .power: out += exponent
            case .comma: break
            }
        }
        return out
    }

    /// Rounded as a sheet does it: from the 15 digits it knows, and a five goes up.
    private static func digits(_ n: Double, leastWhole: Int, leastAfter: Int, mostAfter: Int) -> String? {
        guard n < 1e30, var exact = Decimal(string: String(format: "%.15g", n), locale: Locale(identifier: "en_US_POSIX")) else { return nil }
        var rounded = Decimal()
        NSDecimalRound(&rounded, &exact, mostAfter, .plain)
        let parts = "\(rounded)".split(separator: ".", omittingEmptySubsequences: false)
        var whole = parts[0] == "0" ? "" : String(parts[0]), after = parts.count > 1 ? String(parts[1]) : ""
        while after.count > leastAfter, after.hasSuffix("0") { after.removeLast() }
        whole = String(repeating: "0", count: max(0, leastWhole - whole.count)) + whole
        after += String(repeating: "0", count: max(0, leastAfter - after.count))
        return after.isEmpty ? whole : "\(whole).\(after)"
    }

    private static func grouped(_ number: String) -> String {
        let end = number.firstIndex(of: ".") ?? number.endIndex, whole = Array(number[..<end])
        return whole.enumerated().map { ($0.offset > 0 && (whole.count - $0.offset) % 3 == 0 ? "," : "") + String($0.element) }.joined() + number[end...]
    }
}
