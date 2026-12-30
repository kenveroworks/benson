import Foundation

/// Controls the model gets by name only: the visible ones past the list's limit, and those further down. One line each
/// way, so a page with hundreds of links costs little.
enum NamesOnly {
    static let maxCharacters = 1_200
    /// No button of the window in front is left out.
    static let maxCharactersOfTheWindow = 5_000
    static let maxNameLength = 60

    /// A name as it is told to the model. A long one ends in "…", so that it can be seen that it goes on, and so that a press
    /// by it finds the control (`NameMatching.isCutOff`).
    static func short(_ name: String) -> String { cut(name, at: maxNameLength) }

    private static func cut(_ name: String, at most: Int) -> String { name.count > most ? name.prefix(most - 1) + "\u{2026}" : name }

    /// Names to choose between. Where the beginning does not tell them apart, the model gets more of them.
    static func toChoose(_ names: [String]) -> [String] {
        let told = names.map(short)
        return Set(told).count == Set(names).count ? told : names.map { cut($0, at: 3 * maxNameLength) }
    }

    /// "heading: Edit x3, Save as..., Sound". Names the command mentions come first. nil when there is no name.
    static func line(
        _ heading: String, _ nodes: [AXNodeSnapshot], command: String? = nil, redactSecrets: Bool, limit: Int = maxCharacters
    ) -> String? {
        var order: [String] = []
        var count: [String: Int] = [:]
        for node in nodes {
            let title = node.title.split(whereSeparator: \.isWhitespace).joined(separator: " ")
            guard title != "(unlabeled)", title.contains(where: { $0.isLetter || $0.isNumber }) else { continue }
            if count[title] == nil { order.append(title) }
            count[title, default: 0] += 1
        }
        func words(of text: String) -> [String] { text.lowercased().split { !$0.isLetter && !$0.isNumber }.map(String.init) }
        let spoken = Set(words(of: command ?? "").filter { $0.count >= 3 })
        if !spoken.isEmpty {
            func isNamed(_ title: String) -> Bool { !spoken.isDisjoint(with: words(of: title)) }
            order = order.filter(isNamed) + order.filter { !isNamed($0) }
        }
        var names: [String] = []
        var used = 0
        for title in order {
            let safe = redactSecrets ? PrivacyRedactor.redactText(title) : title
            let times = count[title, default: 1]
            let name = times > 1 ? "\(short(safe)) x\(times)" : short(safe)
            guard used + name.count + 2 <= limit else { break }
            names.append(name)
            used += name.count + 2
        }
        guard !names.isEmpty else { return nil }
        let left = order.count - names.count
        return "\(heading): \(names.joined(separator: ", "))\(left > 0 ? ", and \(left) more" : "")"
    }
}
