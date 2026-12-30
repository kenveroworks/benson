import Foundation

/// What is left in a field that was emptied. The same as `EmptiedField.cs` on Windows and Linux.
enum EmptiedField {
    /// An app shows within this time what the keys have done.
    static let waitMs = 500

    /// Whether that is the old text or a part of it. An editor can say what it is for once it is empty, and a counter goes
    /// back to zero.
    static func isOld(_ left: String, was: String?, isNumber: Bool) -> Bool {
        let left = visible(left)
        guard !left.isEmpty, was?.contains(left) == true else { return false }
        return !isNumber || left.contains { ($0.wholeNumberValue ?? 0) > 0 }
    }

    /// `left`: what the field says now, nil when it does not tell.
    static func told(_ field: String, was: String?, left: String?, isNumber: Bool) -> (ok: Bool, detail: String) {
        guard let left = left.map(visible) else { return (true, "emptied \(field). What is in it now cannot be read") }
        if left.isEmpty { return (true, "\(field) is empty now") }
        let shows = "\"\(left.prefix(60))\""
        return isOld(left, was: was, isNumber: isNumber) ? (false, "\(field) still holds \(shows)") : (true, "emptied \(field), which shows \(shows) now")
    }

    /// Editors in web pages keep a sign without any width where nothing is written.
    private static func visible(_ text: String) -> String {
        text.trimmingCharacters(in: .whitespacesAndNewlines.union(.controlCharacters).union(.init(charactersIn: "\u{FFFC}")))
    }
}
