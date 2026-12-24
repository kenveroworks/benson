import Foundation

/// With spoken replies on, an answer is heard and not shown as well. It is shown only when hearing it is not enough.
enum SpokenReplyPolicy {
    static func needsText(_ reply: String, hasButton: Bool, isError: Bool, isMacSilent: Bool) -> Bool {
        hasButton || isError || isMacSilent || hasSomethingToRead(reply)
    }

    /// Links and code to copy, lists and tables to look through, and more than the voice says out loud.
    static func hasSomethingToRead(_ reply: String) -> Bool {
        if reply.count > DarianTTSPlayer.maxSpokenCharsPerReply || reply.contains("://") || reply.contains("`") { return true }
        let lines = reply.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }
        return lines.filter { isListItem($0) || $0.hasPrefix("|") }.count > 1
    }

    /// "- milk", "• milk", "2. milk", "2) milk"
    private static func isListItem(_ line: String) -> Bool {
        guard let gap = line.firstIndex(of: " ") else { return false }
        let mark = line[..<gap]
        if ["-", "*", "•", "+"].contains(mark) { return true }
        return mark.count <= 3 && (mark.last == "." || mark.last == ")") && !mark.dropLast().isEmpty
            && mark.dropLast().allSatisfy(\.isNumber)
    }
}
