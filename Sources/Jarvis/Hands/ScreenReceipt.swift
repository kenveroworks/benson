import Foundation

/// Tells the model what its last steps did, as seen by Benson: what came, what came and went again, what is gone (rule 4).
/// Without it the model has to find out by comparing two pictures, and a message that has gone again it never sees at all.
/// The same words as in `ScreenReceipt.cs` on Windows and Linux.
enum ScreenReceipt {
    static let heading = "WHAT CHANGED ON SCREEN AFTER THOSE STEPS (seen by Benson): "

    /// `flashed`: names and texts that were there at some moment in between and are not there now. `title`: what the window was
    /// called and is called now. That is told when it is all that has changed, as after saving in some editors.
    static func write(_ change: ScreenDifference, flashed: [String] = [], title: (was: String, now: String) = ("", "")) -> String {
        // What a person would notice first: words on screen, then the buttons that came with them.
        let appeared = unique(change.newText + change.appeared.map(name)), gone = unique(change.gone.map(name) + change.goneText)
        var parts: [String] = []
        if !appeared.isEmpty { parts.append("appeared: " + quoted(appeared, 6)) }
        if !flashed.isEmpty { parts.append("appeared and went away again: " + quoted(flashed, 3)) }
        if !gone.isEmpty { parts.append("gone: " + quoted(gone, 4)) }
        let updated = unique(change.updated.map(state)).prefix(3)
        if !updated.isEmpty { parts.append("changed: " + updated.joined(separator: ", ")) }
        let cells = change.cells.sorted { ($0.key.row, $0.key.column) < ($1.key.row, $1.key.column) }
        if !cells.isEmpty {
            parts.append("cells: " + cells.prefix(8).map { "\($0.key) is now \($0.value.isEmpty ? "empty" : "\"\(cut($0.value))\"")" }.joined(separator: ", ") + (cells.count > 8 ? " and \(cells.count - 8) more" : ""))
        }
        if parts.isEmpty, title.was != title.now, hasWords(title.now) { parts.append("only the window's title: it was \"\(cut(title.was))\" and is \"\(cut(title.now))\" now") }
        return heading + (parts.isEmpty ? "nothing yet" : parts.joined(separator: "; "))
    }

    /// The same without its heading, for the log.
    static func short(_ change: ScreenDifference) -> String { String(write(change).dropFirst(heading.count)) }

    /// What to call a control: its name, or what it holds.
    static func name(_ item: ScreenDigest.Item) -> String {
        let title = item.title.trimmingCharacters(in: .whitespacesAndNewlines)
        return title.isEmpty || title == "(unlabeled)" ? item.value.trimmingCharacters(in: .whitespacesAndNewlines) : title
    }

    static func hasWords(_ text: String) -> Bool { text.contains { $0.isLetter || $0.isNumber } }

    private static func state(_ item: ScreenDigest.Item) -> String {
        let name = name(item)
        guard hasWords(name) else { return "" }
        if !item.value.isEmpty, item.value != name {
            let isSwitch = TargetResolver.onOrOff(item.value) != nil && item.value.count > 1
            return "'\(cut(name))' is now \(isSwitch ? item.value : "\"\(cut(item.value))\"")"
        }
        return "'\(cut(name))' is now \(item.isSelected ? "selected" : item.isExpanded == true ? "open" : item.isEnabled ? "available" : "greyed out")"
    }

    private static func unique(_ names: [String]) -> [String] {
        var had: Set<String> = []
        return names.filter { hasWords($0) && had.insert($0).inserted }
    }

    private static func quoted(_ names: [String], _ limit: Int) -> String {
        names.prefix(limit).map { "'\(cut($0))'" }.joined(separator: ", ") + (names.count > limit ? " and \(names.count - limit) more" : "")
    }

    private static func cut(_ text: String) -> String { NamesOnly.short(text.split(whereSeparator: \.isWhitespace).joined(separator: " ")) }
}
