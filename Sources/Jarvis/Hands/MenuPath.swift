import Foundation

/// Finds a menu item by the way to it, such as "File > Export > PDF".
enum MenuPath {
    static func lastItem(of path: String) -> String {
        path.split(separator: ">").last.map { $0.trimmingCharacters(in: .whitespacesAndNewlines) } ?? path
    }

    static func find(_ query: String, in items: [(title: String, path: String)]) -> Int? {
        let wanted = plain(query)
        guard !wanted.isEmpty else { return nil }
        let titles = items.map { plain($0.title) }, paths = items.map { plain($0.path) }
        if let i = paths.firstIndex(of: wanted) ?? titles.firstIndex(of: wanted)
            ?? titles.firstIndex(where: { $0.hasPrefix(wanted) })
            ?? paths.firstIndex(where: { $0.hasSuffix("> \(wanted)") })
            ?? items.indices.first(where: { titles[$0].contains(wanted) || paths[$0].contains(wanted) }) { return i }
        // The right item under the wrong menu ("File > Empty Trash" is under Finder), when only one item has that name.
        let last = lastItem(of: wanted), same = titles.indices.filter { titles[$0] == last }
        return last != wanted && same.count == 1 ? same[0] : nil
    }

    private static func plain(_ text: String) -> String {
        text.lowercased().replacingOccurrences(of: "\u{2026}", with: "").replacingOccurrences(of: "...", with: "")
            .split(separator: ">", omittingEmptySubsequences: false).map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }.joined(separator: " > ")
    }
}
