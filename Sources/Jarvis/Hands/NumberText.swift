import Foundation

/// Numbers the way number fields show them: "07", "28 pt", "0,5". The same as `NumberText.cs` on Windows and Linux.
enum NumberText {
    /// A number and nothing else: "3", "-2.5", "1,234.50". A date is none.
    static func isPlain(_ text: String?) -> Bool {
        text.map(trimmed)?.wholeMatch(of: /(?=.*\d)[\u{2212}-]?(?:\d{1,3}(?:[.,]\d{3})+|\d*)(?:[.,]\d+)?/) != nil
    }

    /// Whether a field that shows `shown` holds what was typed. A number counts as a number, so "07" and "7 pt" hold 7, and
    /// "27" does not.
    static func holds(_ shown: String?, _ typed: String) -> Bool {
        let shown = shown ?? ""
        if let asked = one(typed), let now = one(shown) {
            if !asked.unit.isEmpty, !now.unit.isEmpty, asked.unit.lowercased() != now.unit.lowercased() { return false }
            // Where a field shows no comma any more, the "1,234" that was typed can have been a decimal.
            return now.number == asked.number || now.thousands == asked.number || (now.number == asked.thousands && shown.contains(trimmed(typed)))
        }
        // A word, a date or a time: there is no one number to compare.
        let there = parts(shown), wanted = parts(typed)
        return !wanted.isEmpty && there.indices.contains { at in
            there.count - at >= wanted.count && zip(wanted, there[at...]).allSatisfy { $0 == $1 || ($0.first?.isLetter == true && $1.hasPrefix($0)) }
        }
    }

    /// Whether a number field took what was typed into it. It takes what it likes: a word does nothing in most of them, and
    /// "31" is a 3 in a month. It can show the name of a month for its number, and an app reckons "1 cm" over into inches.
    /// `was` and `now`: what it held before and holds now. nil when it does not tell now.
    static func took(_ typed: String, was: String?, now: String?, isInPage: Bool) -> Bool? {
        guard let now else { return nil }
        if holds(now, typed) { return true }
        if now == was ?? "" { return false }
        let digits = digits(now)
        return isPlain(typed) ? digits.isEmpty && now.contains(where: \.isLetter) : !isInPage && !digits.isEmpty && digits != Self.digits(typed)
    }

    /// What was typed stands in the old number now, before it, behind it or in it: "3" made "23" of "2".
    static func isMixed(_ typed: String, was: String?, now: String?) -> Bool {
        let more = digits(typed), old = digits(was ?? ""), all = digits(now ?? "")
        return !more.isEmpty && !old.isEmpty && (0...old.count).contains { old.prefix($0) + more + old.dropFirst($0) == all }
    }

    /// Which of the boxes in a row the last part of a text went into: "27/2027" and "272027" go through the boxes of a week.
    /// nil when they do not hold all of it, one part after the other.
    static func lastPart(of typed: String, in boxes: [String?]) -> Int? {
        guard isPlain(typed) else { return boxes.indices.dropFirst().first { holds(boxes[...$0].map { $0 ?? "" }.joined(separator: " "), typed) } }
        var rest = digits(typed)[...], last = -1
        guard trimmed(typed).count == rest.count else { return nil }
        // A code has a box for each digit. No date or time has so many boxes that hold only one.
        if rest.count > 3, rest.count <= boxes.count, zip(rest, boxes).allSatisfy({ digits($1 ?? "") == String($0) }) { return rest.count - 1 }
        // Nothing stands between the parts, so each has all its digits. A "31" that became a March and a 1 was one number.
        while !rest.isEmpty {
            last += 1
            guard last < boxes.count, let box = boxes[last], !box.isEmpty else { return nil }
            let number = digits(box).drop { $0 == "0" }, part = rest.prefix(max(2, number.count))
            guard part.count >= 2, part.drop(while: { $0 == "0" }) == number else { return nil }
            rest = rest.dropFirst(part.count)
        }
        return last > 0 ? last : nil
    }

    /// `now`: what the field holds instead. `behind`: a Tab or a line break was to follow, and was not typed.
    static func told(_ typed: String, _ field: String, now: String, behind: Bool = false) -> String {
        "typed \"\(typed.prefix(60))\", but \(field) \(trimmed(now).isEmpty ? "is empty" : "shows \"\(trimmed(now).prefix(60))\"")\(behind ? ", so what comes behind it was not typed" : "")"
    }

    /// The only number in a text, the same number if its signs stand between thousands, and what is written around it.
    private static func one(_ text: String) -> (number: String, thousands: String?, unit: String)? {
        guard let found = text.wholeMatch(of: /([^\d.,\u{2212}-]*)([\u{2212}-]?)([.,]?\d(?:[\d.,'\u{2019}\p{Zs}]*\d)?)(\D*)/) else { return nil }
        let minus = found.2.isEmpty ? "" : "-", number = found.3, isSign: (Character) -> Bool = { $0 == "." || $0 == "," }
        let unit = String((found.1 + found.4).filter { !$0.isWhitespace && !isSign($0) })
        let thousands = number.wholeMatch(of: /[1-9]\d{0,2}(?:(?:\.\d{3})+|(?:,\d{3})+)/) == nil ? nil : "\(minus)\(digits(number))."
        let last = number.lastIndex(where: isSign) ?? number.endIndex
        // Only one sign can stand before the decimals, so one that comes twice stands between thousands.
        if last < number.endIndex, number[..<last].contains(number[last]) { return thousands.map { ($0, nil, unit) } }
        let whole = digits(number[..<last]).drop { $0 == "0" }, rest = String(digits(number[last...]).reversed().drop { $0 == "0" }.reversed())
        return ("\(minus)\(whole).\(rest)", thousands, unit)
    }

    /// The numbers and words of a text, one by one: "02:30 PM" has a 2, a 30 and a "pm".
    private static func parts(_ text: String) -> [String] {
        text.matches(of: /\d+|\p{L}+/).map { part in
            let number = digits(part.output)
            return number.isEmpty ? part.output.lowercased() : number.allSatisfy { $0 == "0" } ? "0" : String(number.drop { $0 == "0" })
        }
    }

    private static func digits(_ text: some StringProtocol) -> String {
        text.compactMap { $0.unicodeScalars.first?.properties.numericType == .decimal ? $0.wholeNumberValue.map(String.init) : nil }.joined()
    }

    private static func trimmed(_ text: String) -> String { text.trimmingCharacters(in: .whitespacesAndNewlines) }
}
