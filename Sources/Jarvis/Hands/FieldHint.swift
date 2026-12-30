import Foundation

/// What a field shows in grey while nothing is in it: "dd/mm/yyyy", "0.00", "such as Oslo". Who knows it writes "04" where it
/// says "mm", and not "April". It is told as a hint and never as what the field holds. The same as `FieldHint.cs` on Windows
/// and Linux.
enum FieldHint {
    /// What is longer explains something, and does not show how it is written.
    private static let longest = 40

    /// The hint as the model is told it. nil when it says nothing, or no more than the name of the field.
    static func of(_ shown: String?, name: String) -> String? {
        let hint = (shown ?? "").split(whereSeparator: \.isWhitespace).joined(separator: " ")
        guard !hint.isEmpty, hint.count <= longest, !hint.contains("\""), hint.contains(where: { $0.isLetter || $0.isNumber }), NameMatching.fit(hint, name) < .inside else { return nil }
        return hint
    }

    /// Whether a number field that says 0 has nothing in it, as one box of a week in a browser does. Its hint then has one
    /// sign for each digit, in any language: "mm", "yyyy", "--". "Children" beside a counter is no such hint.
    static func isEmpty(number: String?, shown: String?) -> Bool {
        guard number == "0", let mask = shown?.trimmingCharacters(in: .whitespaces).lowercased(), let first = mask.first else { return false }
        return mask.count <= 5 && !first.isNumber && mask.allSatisfy { $0 == first }
    }
}
