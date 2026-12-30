import AppKit
import ApplicationServices

/// What stands at the cursor of a terminal. A terminal shows all that was ever typed and answered in it, so only the text
/// right before its cursor tells what waits there to be sent.
enum TerminalLine {
    /// So long may the program in it take to show what was typed, and to take it away once it is sent.
    static let arrivesMs = 1_000, leavesMs = 700
    /// What a program shows in place of a long text ("[Pasted text]") counts as arrived once it stays as it is.
    static let restsMs = 120
    static let readsBack = 600

    /// Compared by letters and digits: a line that is too long goes on in the next one, behind a border or an indent.
    private static func letters(_ text: String) -> String { String(text.lowercased().filter { $0.isLetter || $0.isNumber }) }

    static func hasArrived(_ text: String, before cursor: String) -> Bool {
        let typed = letters(text).suffix(40)
        return !typed.isEmpty && letters(cursor).hasSuffix(typed)
    }

    /// It is still in the line with the cursor. On the line below, it may have been sent, and nobody has answered yet.
    static func waits(_ text: String, before cursor: String) -> Bool {
        let behind = cursor.reversed().prefix { !$0.isLetter && !$0.isNumber }
        return hasArrived(text, before: cursor) && !behind.contains(where: \.isNewline)
    }
}

extension AccessibilityEngine {
    /// The text right before the cursor of the terminal in front. nil when it does not tell where its cursor is.
    func textBeforeCursor() -> String? {
        guard let screen = focused(), stringAttr(screen, kAXRoleAttribute) == "AXTextArea" else { return nil }
        var rangeObj: CFTypeRef?, cursor = CFRange()
        guard AXUIElementCopyAttributeValue(screen, kAXSelectedTextRangeAttribute as CFString, &rangeObj) == .success, let rangeObj,
              CFGetTypeID(rangeObj) == AXValueGetTypeID(), AXValueGetValue(rangeObj as! AXValue, .cfRange, &cursor),
              // Selected text says nothing about the cursor.
              cursor.length == 0, cursor.location > 0 else { return nil }
        var back = CFRange(location: max(0, cursor.location - TerminalLine.readsBack), length: min(cursor.location, TerminalLine.readsBack))
        var textObj: CFTypeRef?
        guard let asked = AXValueCreate(.cfRange, &back),
              AXUIElementCopyParameterizedAttributeValue(screen, kAXStringForRangeParameterizedAttribute as CFString, asked, &textObj) == .success else { return nil }
        return textObj as? String
    }

    /// Waits until the program in the terminal shows what was typed. An AI agent that gets Return together with the text takes
    /// it for a part of the text, and the message stays where it is.
    func terminalShows(_ text: String, before: String?) {
        var last = before, since = ProcessInfo.processInfo.systemUptime
        _ = waits(TerminalLine.arrivesMs) {
            guard let now = textBeforeCursor() else { return true }
            if TerminalLine.hasArrived(text, before: now) { return true }
            let time = ProcessInfo.processInfo.systemUptime
            if now != last { (last, since) = (now, time) }
            return now != before && (time - since) * 1_000 >= Double(TerminalLine.restsMs)
        }
    }

    /// Whether a text that was sent is still at the cursor a moment later.
    func terminalStillHolds(_ text: String) -> Bool {
        !waits(TerminalLine.leavesMs) { textBeforeCursor().map { !TerminalLine.waits(text, before: $0) } ?? true }
    }
}
