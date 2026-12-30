import Foundation

/// How the name of a control compares with the name that was asked for.
public enum NameFit: Int, Comparable, Sendable {
    case none
    /// The control's name is only a part of what was asked for ("Save" for "Don't save").
    case partOfAsked
    /// The words asked for are somewhere in it ("Don't save" for "Save").
    case inside
    /// It begins with the words asked for and goes on ("Save as…" for "Save").
    case longer
    /// One whole part of a name that an app has put together says just that ("Dates: Choose dates" for "Choose dates"), or its
    /// first few parts do ("Oslo - Maps - 512 MB" for "Oslo - Maps").
    case part
    case same

    public static func < (a: Self, b: Self) -> Bool { a.rawValue < b.rawValue }
}

/// Compares names by their letters only. What a longer or a different name means is for the model to judge: it knows
/// that "Don't save" is not "Save", in every language, and a list of words in here never would. So only the same name is
/// pressed outright, see `TargetResolver.bestMatch`. The same rules as `NameMatching.cs` on Windows and Linux.
public enum NameMatching {
    public static func fit(_ asked: String?, _ name: String?) -> NameFit {
        let want = Array(plain(asked)), have = Array(plain(name))
        guard !want.isEmpty, !have.isEmpty else { return .none }
        if isSame(want, have) { return .same }
        if let name, case let bare = withoutKeys(name), bare.count < name.count, isSame(want, Array(plain(bare))) { return .part }
        let parts = parts(of: Array(name ?? ""))
        if parts.count > 1, parts.contains(where: { isSame(want, $0) }) { return .part }
        if have.starts(with: want), isWordEdge(have, want.count) {
            let name = Array(name ?? "")
            return ends(in: name).contains { Array(plain(String(name[..<$0]))) == want } ? .part : .longer
        }
        if holds(want, in: have) { return .inside }
        return holds(have, in: want) ? .partOfAsked : .none
    }

    /// Whether words that describe a control name this one: "Open Pulse Mini" names "Pulse Mini, $59, 4.1 stars". One part of
    /// the name has to stand in them. A number alone names nothing.
    static func mentions(_ description: String?, _ name: String?) -> Bool {
        if fit(description, name) != .none { return true }
        let words = Array(plain(description))
        return !words.isEmpty && parts(of: Array(name ?? "")).contains { $0.count >= 3 && $0.contains(where: \.isLetter) && holds($0, in: words) }
    }

    /// A name without the keys that some programs read out behind it: "Settings ⌘,", "Explorer (⇧⌘E)", "Save All Ctrl+K S".
    static func withoutKeys(_ name: String) -> String {
        guard name.contains(where: { "+⌃⌥⇧⌘".contains($0) }), let found = name.wholeMatch(of: keysBehind) else { return name }
        return String(found.1)
    }

    /// On every desktop a command whose name ends in an ellipsis does nothing yet: it opens a dialog that asks for more.
    static func asksForMore(_ name: String?) -> Bool {
        let end = withoutKeys((name ?? "").trimmingCharacters(in: .whitespacesAndNewlines)).trimmingCharacters(in: CharacterSet(charactersIn: " '\""))
        return end.hasSuffix("\u{2026}") || end.hasSuffix("...")
    }

    // MARK: Names that change by themselves

    /// The same letters and digits, only the signs are others. Some programs turn a small sign in front of a name while they
    /// work: "* Fix the menu" is "· Fix the menu" a moment later. Only for a name that nothing fits as it stands, because
    /// "Save!" is another control than "Save" where both are there. Short names stay out of it: "1" is not the "1)" of a list.
    static func differsOnlyInSigns(_ asked: String?, _ name: String?) -> Bool {
        let want = withoutSigns(asked)
        return saysEnough(want) && want == withoutSigns(name)
    }

    /// The name that was asked for was cut off at its end, also in the middle of a word, and this is how the whole one goes on:
    /// "Fix the men…" for "Fix the menu". A single word with dots behind it is a command: "Delete…" is not the beginning of
    /// "Deleted items". And a number is not the beginning of a longer one.
    static func isCutOff(_ asked: String?, from name: String?) -> Bool {
        guard asksForMore(asked), plain(asked).split(whereSeparator: { !isOfWord($0) }).count > 1 else { return false }
        let want = withoutSigns(asked), have = withoutSigns(name)
        guard saysEnough(want), have.count > want.count, have.starts(with: want) else { return false }
        return !want[want.count - 1].isNumber || have[want.count].isLetter
    }

    /// The model is told only the beginning of a long name (`NamesOnly.short`), so that is how it asks for it, with the dots at
    /// its end or without them.
    static func isAsTold(_ asked: String?, _ name: String?) -> Bool {
        guard let name, name.count > NamesOnly.maxNameLength, case let want = plain(asked), !want.isEmpty else { return false }
        return [name, oneSpaced(name)].contains { $0.count > NamesOnly.maxNameLength && want == plain(NamesOnly.short($0)) }
    }

    /// Like `fit`, for looking a control up by its name: one that was cut off stands for the whole.
    static func fits(_ asked: String, _ name: String, _ wanted: NameFit) -> Bool {
        fit(asked, name) == wanted || wanted == .same && isAsTold(asked, name) || wanted == .longer && isCutOff(asked, from: name)
    }

    private static func saysEnough(_ letters: [Character]) -> Bool { letters.contains(where: \.isLetter) && letters.count(where: isOfWord) >= 3 }

    private static func isOfWord(_ c: Character) -> Bool { c.isLetter || c.isNumber }

    /// The letters and digits of a name, and the few signs without which it would say something else.
    private static func withoutSigns(_ name: String?) -> [Character] {
        let text = plain(name).map { "\u{2013}\u{2014}\u{2212}".contains($0) ? "-" : $0 }
        var kept: [Character] = [], left: [Character] = []
        for i in text.indices {
            guard isOfWord(text[i]) || saysSomething(text, at: i) else { left.append(text[i]); continue }
            // "1.5" is not "15", and nor is "1 - 5".
            if text[i].isNumber, kept.last?.isNumber == true { kept += left }
            kept.append(text[i])
            left = []
        }
        return kept
    }

    /// "5 €", "50 %", "Volume +", "C++", "Volume -", "Level -1", "> 5 km" and "C#".
    private static func saysSomething(_ text: [Character], at i: Int) -> Bool {
        let before = i > 0 ? text[i - 1] : " ", rest = text[(i + 1)...]
        return switch text[i] {
        case "+": rest.isEmpty || isOfWord(before) || rest.first { $0 != " " }?.isNumber == true
        case "-": rest.isEmpty || !isOfWord(before) && rest.first?.isNumber == true
        case "<", ">", "\u{2264}", "\u{2265}": rest.first { $0 != " " }?.isNumber == true
        case "#": before.isLetter
        case "%", "\u{2030}": true
        default: text[i].isCurrencySymbol
        }
    }

    // MARK: Parts of a comparison

    nonisolated(unsafe) private static let keysBehind = #/(.*?\S)\s+[\[(]?(?:(?:\p{L}{2,}\+)+|[⌃⌥⇧⌘]+)\S{1,12}(?:\s(?:(?:\p{L}{2,}\+)*|[⌃⌥⇧⌘]*)\S{1,12})?/#

    private static func isSame(_ want: [Character], _ have: [Character]) -> Bool { want == have || joined(want) == joined(have) }

    /// Apps read a label, a value and a state out as one name. What stands between them is a colon, a comma, a bar, a
    /// bracket or a dash with room around it, the same in every language.
    private static func parts(of name: [Character]) -> [[Character]] {
        var from = 0
        return ends(in: name).compactMap { end in
            defer { from = end + 1 }
            let part = Array(plain(String(name[from..<end])))
            return part.isEmpty ? nil : part
        }
    }

    /// Where each of its parts ends.
    private static func ends(in name: [Character]) -> [Int] {
        (0...name.count).filter { i in
            let before = i == 0 || name[i - 1].isWhitespace, after = i + 1 >= name.count || name[i + 1].isWhitespace
            return if i == name.count { true } else {
                switch name[i] {
                case ";", "|", "\u{2022}", "\u{00B7}", "(", ")", "[", "]", "\n", "\r\n", "\u{FF1A}", "\u{3001}", "\u{FF0C}": true
                case ":", ",": after
                case "-", "\u{2013}", "\u{2014}": before && after
                default: false
                }
            }
        }
    }

    /// A name without what belongs to its drawing: capitals, icons, quotation marks, the sign in front of a channel or a
    /// person, double spaces, and the dots or colon at its end. A name that is only a symbol ("+", "★") stays as it is.
    static func plain(_ name: String?) -> String {
        guard let name else { return "" }
        let text = name.precomposedStringWithCanonicalMapping.lowercased().replacingOccurrences(of: "\u{2019}", with: "'")
        var kept = String.UnicodeScalarView()
        for scalar in text.unicodeScalars {
            let isDrawing: Bool = switch scalar.properties.generalCategory {
            case .otherSymbol, .privateUse, .format, .control: true
            default: (0xFE00...0xFE0F).contains(scalar.value) || "\"\u{201C}\u{201D}\u{201E}\u{AB}\u{BB}".unicodeScalars.contains(scalar)
            }
            kept.append(isDrawing || scalar.properties.isWhitespace ? " " : scalar)
        }
        let letters = Array(String(kept))
        let unsigned = letters.indices.filter { i in
            !("#@".contains(letters[i]) && i + 1 < letters.count && letters[i + 1].isLetter && (i == 0 || letters[i - 1] == " "))
        }.map { letters[$0] }
        let bare = oneSpaced(String(unsigned)).trimmingCharacters(in: CharacterSet(charactersIn: " .:\u{2026}"))
        return bare.isEmpty ? oneSpaced(text) : bare
    }

    private static func oneSpaced(_ text: String) -> String { text.split(whereSeparator: \.isWhitespace).joined(separator: " ") }

    /// "log in" and "login", "wi-fi" and "wifi" are one name. "A+" and "A-", "1.5" and "15" are not.
    private static func joined(_ name: [Character]) -> [Character] {
        name.indices.filter { i in
            !(" -'.".contains(name[i]) && i > 0 && i + 1 < name.count && name[i - 1].isLetter && name[i + 1].isLetter)
        }.map { name[$0] }
    }

    private static func holds(_ words: [Character], in text: [Character]) -> Bool {
        guard text.count >= words.count else { return false }
        return (0...(text.count - words.count)).contains { at in
            text[at..<(at + words.count)].elementsEqual(words) && isWordEdge(text, at) && isWordEdge(text, at + words.count)
        }
    }

    /// Whether a word can begin or end at `index`. Scripts without spaces have no such places, so any will do.
    private static func isWordEdge(_ text: [Character], _ index: Int) -> Bool {
        guard index > 0, index < text.count else { return true }
        let before = text[index - 1], after = text[index]
        guard before.isLetter || before.isNumber, after.isLetter || after.isNumber else { return true }
        return isUnspacedScript(before) || isUnspacedScript(after)
    }

    private static func isUnspacedScript(_ c: Character) -> Bool {
        guard let value = c.unicodeScalars.first?.value else { return false }
        return (0x0E00...0x0EFF).contains(value) || (0x3040...0x30FF).contains(value) || (0x3400...0x9FFF).contains(value)
    }
}
