import AppKit
import ApplicationServices

/// The one line the user is typing on, so a reply does not cover it. A terminal or an editor is a text field as big as
/// its window: only the line with the cursor counts.
public enum TypingLine {
    /// A field without a readable cursor counts whole when it is about one line high, and not at all when it is bigger.
    static let oneLineHeight: CGFloat = 60
    private static let textRoles: Set<String> = [kAXTextFieldRole, kAXTextAreaRole, kAXComboBoxRole]

    /// `field` and `caret` in the same coordinates.
    public static func line(field: CGRect, caret: CGRect?) -> CGRect? {
        guard field.width >= 16, field.height >= 12 else { return nil }
        if let caret, caret.height >= 4, caret.height <= 120, caret.minY >= field.minY - 4, caret.maxY <= field.maxY + 4 {
            return CGRect(x: field.minX, y: caret.minY, width: field.width, height: caret.height)
        }
        return field.height <= oneLineHeight ? field : nil
    }

    /// In global coordinates from the top left, or nil when nothing is being typed on.
    @MainActor
    public static func frame(excludedAppNames: Set<String>, privacyShieldEnabled: Bool) -> CGRect? {
        guard let front = NSWorkspace.shared.frontmostApplication else { return nil }
        let bundleID = front.bundleIdentifier ?? ""
        if PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bundleID) { return nil }
        if privacyShieldEnabled, PrivacyAppPolicy.isPrivacyBlocked(
            appName: front.localizedName ?? "", bundleID: bundleID, userExcludedApps: excludedAppNames
        ) { return nil }

        let app = AXUIElementCreateApplication(front.processIdentifier)
        AXUIElementSetMessagingTimeout(app, 0.05)
        guard let focused = attribute(kAXFocusedUIElementAttribute, of: app), CFGetTypeID(focused) == AXUIElementGetTypeID() else { return nil }
        let field = focused as! AXUIElement
        AXUIElementSetMessagingTimeout(field, 0.05)
        guard let role = attribute(kAXRoleAttribute, of: field) as? String, textRoles.contains(role),
              let origin: CGPoint = value(attribute(kAXPositionAttribute, of: field), .cgPoint, .zero),
              let size: CGSize = value(attribute(kAXSizeAttribute, of: field), .cgSize, .zero) else { return nil }
        return line(field: CGRect(origin: origin, size: size), caret: caret(in: field))
    }

    private static func caret(in field: AXUIElement) -> CGRect? {
        guard let selected: CFRange = value(attribute(kAXSelectedTextRangeAttribute, of: field), .cfRange, CFRange()) else { return nil }
        // Some apps give no place for an empty selection, but do for the letter before it.
        for range in [CFRange(location: selected.location, length: 0), CFRange(location: max(0, selected.location - 1), length: 1)] {
            var wanted = range
            guard let parameter = AXValueCreate(.cfRange, &wanted) else { continue }
            var found: CFTypeRef?
            guard AXUIElementCopyParameterizedAttributeValue(
                field, kAXBoundsForRangeParameterizedAttribute as CFString, parameter, &found
            ) == .success, let bounds: CGRect = value(found, .cgRect, .zero), bounds.height > 0 else { continue }
            return bounds
        }
        return nil
    }

    private static func attribute(_ name: String, of element: AXUIElement) -> CFTypeRef? {
        var found: CFTypeRef?
        return AXUIElementCopyAttributeValue(element, name as CFString, &found) == .success ? found : nil
    }

    private static func value<T>(_ raw: CFTypeRef?, _ type: AXValueType, _ empty: T) -> T? {
        guard let raw, CFGetTypeID(raw) == AXValueGetTypeID() else { return nil }
        var out = empty
        return AXValueGetValue(raw as! AXValue, type, &out) ? out : nil
    }
}
