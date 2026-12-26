import Foundation

/// The prompt asks the model to write "~" for the home folder, so that it never guesses a user name. A shell knows that sign.
/// A field for a folder among an app's settings may not: it keeps "~/Desktop" as the name of a folder that does not exist.
/// There Benson writes the whole path. For the dialogs that open and save files see `FileDialog`.
enum HomeFolder {
    private static let sign = "~/"

    /// The text with the home folder's own path. nil when it is no path in the home folder, or the user has said it like that.
    /// `request`: what the user asked for, in their words.
    static func writtenOut(_ text: String?, request: String, home: String = NSHomeDirectory()) -> String? {
        let path = (text ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        guard path.hasPrefix(sign), !path.contains(where: \.isNewline), !request.contains(sign), !home.isEmpty else { return nil }
        return (home.hasSuffix("/") ? home : home + "/") + path.dropFirst(sign.count)
    }

    /// Only in a field of one line. What someone writes in a text stays as it is.
    static func text(_ text: String, for field: AXNodeSnapshot?, request: String) -> String {
        guard let field, field.h <= TargetResolver.oneLineHeight, TargetResolver.isTextField(role: field.role) else { return text }
        return writtenOut(text, request: request) ?? text
    }
}
