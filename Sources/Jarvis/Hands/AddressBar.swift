import AppKit
import ApplicationServices

/// A browser finishes an address while it is being typed, from what the user visited before, and Return then opens that:
/// "x.com" went to a post seen last week. Benson takes the added part away, so what it typed is what opens.
enum AddressBar {
    struct Field: Equatable, Sendable {
        var value: String
        /// In UTF-16 units, as accessibility counts.
        var selection: NSRange
    }

    /// The browser's addition stands selected behind the typed words, up to the end of the field.
    static func hasAddition(_ field: Field, typed: String) -> Bool { addition(field, typed: typed) != nil }

    /// What stands selected behind the typed words.
    static func addition(_ field: Field, typed: String) -> String? {
        let whole = field.value as NSString
        guard field.selection.length > 0, field.selection.location > 0, NSMaxRange(field.selection) == whole.length else { return nil }
        let own = whole.substring(to: field.selection.location).lowercased()
        let typed = typed.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        // Some browsers leave out "https://" while it is typed.
        return !own.isEmpty && !typed.isEmpty && (typed.hasSuffix(own) || own.hasSuffix(typed)) ? whole.substring(with: field.selection) : nil
    }

    /// The same for any field in front. It is only told and not taken away: behind a name it can be the address that is wanted.
    static func added(to typed: String) -> String? {
        NSWorkspace.shared.frontmostApplication.flatMap { read($0.processIdentifier, alsoInPages: true) }.flatMap { addition($0, typed: typed) }
    }

    static func addedDetail(_ added: String) -> String {
        "; the app has added \"\(added.prefix(60))\" behind it by itself, still marked (Return keeps it, `forwarddelete` takes it away)"
    }

    /// Waits for the typed words to arrive in the address bar in front and takes away what the browser added. Nothing
    /// happens in any other field.
    static func keepOnly(_ typed: String) async {
        guard let app = NSWorkspace.shared.frontmostApplication, SafetyGate.isBrowserApp(app.localizedName ?? "") else { return }
        let pid = app.processIdentifier
        for look in 0..<8 {
            guard let field = await Task.detached(priority: .userInitiated, operation: { read(pid) }).value else { return }
            if hasAddition(field, typed: typed) {
                _ = InputInjector.shared.pressKey("forwarddelete")
                try? await Task.sleep(nanoseconds: 40_000_000)
                return
            }
            // It comes with the last letter or a moment after it.
            if look >= 3, field.value.lowercased().hasSuffix(typed.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()) { return }
            try? await Task.sleep(nanoseconds: 30_000_000)
        }
    }

    /// The keyboard is in a field of the browser `pid` itself, where Return opens what is typed and sends nothing.
    static func hasKeyboard(_ pid: pid_t) -> Bool { read(pid) != nil }

    /// The text field that has the focus, when it belongs to the browser itself and not to a page.
    private static func read(_ pid: pid_t, alsoInPages: Bool = false) -> Field? {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.15)
        guard let focused = element(app, kAXFocusedUIElementAttribute) else { return nil }
        guard ["AXTextField", "AXComboBox", "AXSearchField"].contains(text(focused, kAXRoleAttribute) ?? ""), alsoInPages || !isInPage(focused),
              let value = text(focused, kAXValueAttribute) else { return nil }
        var raw: CFTypeRef?
        var range = CFRange(location: (value as NSString).length, length: 0)
        if AXUIElementCopyAttributeValue(focused, kAXSelectedTextRangeAttribute as CFString, &raw) == .success,
           let raw, CFGetTypeID(raw) == AXValueGetTypeID() {
            AXValueGetValue(raw as! AXValue, .cfRange, &range)
        }
        return Field(value: value, selection: NSRange(location: range.location, length: range.length))
    }

    /// What stands in the browser's own field while it has the keyboard, for the notes of a task the user shows.
    static func typed(_ pid: pid_t) -> String? { read(pid)?.value }

    private static func isInPage(_ element: AXUIElement) -> Bool {
        var next = self.element(element, kAXParentAttribute)
        for _ in 0..<40 {
            guard let parent = next else { return false }
            if text(parent, kAXRoleAttribute) == "AXWebArea" { return true }
            next = self.element(parent, kAXParentAttribute)
        }
        return true
    }

    private static func element(_ of: AXUIElement, _ name: String) -> AXUIElement? {
        var raw: CFTypeRef?
        guard AXUIElementCopyAttributeValue(of, name as CFString, &raw) == .success, let raw, CFGetTypeID(raw) == AXUIElementGetTypeID() else { return nil }
        return (raw as! AXUIElement)
    }

    private static func text(_ of: AXUIElement, _ name: String) -> String? {
        var raw: CFTypeRef?
        guard AXUIElementCopyAttributeValue(of, name as CFString, &raw) == .success else { return nil }
        return raw as? String
    }
}
