import Foundation

/// Writes out the numbers a voice model stumbles over: "13:49", "1,234", "0.9.0", "87%", "$249", "8GB". What it reads
/// well by itself stays as it is: plain numbers, years, ordinals ("28th") and times with am or pm.
enum NumbersInWords {
    static func written(_ text: String) -> String {
        guard text.contains(where: \.isNumber) else { return text }
        var out = text
        for rule in rules { out = rule.apply(to: out) }
        return out
    }

    private struct Rule: @unchecked Sendable {
        let pattern: NSRegularExpression
        let words: @Sendable ([String]) -> String

        init(_ pattern: String, _ words: @escaping @Sendable ([String]) -> String) {
            self.pattern = try! NSRegularExpression(pattern: pattern, options: .caseInsensitive)
            self.words = words
        }

        func apply(to text: String) -> String {
            let whole = text as NSString
            var out = ""
            var end = 0
            for match in pattern.matches(in: text, range: NSRange(location: 0, length: whole.length)) {
                out += whole.substring(with: NSRange(location: end, length: match.range.location - end))
                out += words((0..<match.numberOfRanges).map {
                    match.range(at: $0).location == NSNotFound ? "" : whole.substring(with: match.range(at: $0))
                })
                end = match.range.location + match.range.length
            }
            return out + whole.substring(from: end)
        }
    }

    private static let number = #"\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?"#

    private static let rules: [Rule] = [
        // "v2.1", "v0.9.0"
        Rule(#"\bv(?=\d)"#) { _ in "version " },
        // Versions and addresses: "0.9.0"
        Rule(#"\d+(?:\.\d+){2,}"#) { $0[0].split(separator: ".").map { spelled(String($0)) }.joined(separator: " point ") },
        // "13:49", "9:05", "16:00", but not "3:30 pm" or "1:02:03"
        Rule(#"(?<![\d:.])([01]?\d|2[0-3]):([0-5]\d)(?![\d:]|\s*[ap]\.?m\b)"#) { time in
            let hour = spelled(String(Int(time[1]) ?? 0))
            if time[2] == "00" { return (Int(time[1]) ?? 0) > 12 ? "\(hour) hundred" : "\(hour) o'clock" }
            return "\(hour) " + (time[2].hasPrefix("0") ? "oh \(spelled(String(time[2].suffix(1))))" : spelled(time[2]))
        },
        Rule("([$€£])\\s?(\(number))") { money in
            let unit = ["$": "dollar", "€": "euro", "£": "pound"][money[1]] ?? ""
            return "\(spelled(money[2])) \(unit)\(money[2] == "1" ? "" : "s")"
        },
        Rule(#"(?<=\d)\s?%"#) { _ in " percent" },
        Rule(#"(?<=\d)\s?°(?:\s?([CF])\b)?"#) { unit in
            " degrees" + (["c": " Celsius", "f": " Fahrenheit"][unit[1].lowercased()] ?? "")
        },
        // "1,234"
        Rule(#"\d{1,3}(?:,\d{3})+(?:\.\d+)?"#) { spelled($0[0]) },
        // "8GB", "M4": letters and digits apart, but not "28th" or "1990s"
        Rule(#"(?<=\d)(?!(?:st|nd|rd|th|s)\b)(?=[a-z])|(?<=[a-z])(?=\d)"#) { _ in " " },
        // "10–20", then "24/7" and "1:02:03"
        Rule(#"(?<=\d)\s?–\s?(?=\d)"#) { _ in " to " },
        Rule(#"(?<=\d)(?:/|:(?!\d\d\s*[ap]\.?m\b))(?=\d)"#) { _ in " " },
        // "GPT-5", "#4521": whatever else a number is stuck to
        Rule(#"(?<=[^\s\d.,:("'])\d+(?:\.\d+)?|\d+(?:\.\d+)?(?=[/\-_+=*#&@])"#) { spelled($0[0]) },
    ]

    /// "249" as "two hundred forty-nine"; "021" digit by digit, as people read such numbers.
    private static func spelled(_ digits: String) -> String {
        if digits.count > 1, digits.hasPrefix("0"), digits.allSatisfy(\.isNumber) {
            return digits.map { spelled(String($0)) }.joined(separator: " ")
        }
        let formatter = NumberFormatter()
        formatter.locale = Locale(identifier: "en_US")
        formatter.numberStyle = .spellOut
        guard let value = Double(digits.replacingOccurrences(of: ",", with: "")) else { return digits }
        return formatter.string(from: NSNumber(value: value)) ?? digits
    }
}
