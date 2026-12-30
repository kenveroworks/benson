import AppKit
import ApplicationServices
import Foundation

/// What a field says about text that was typed into it (rule 2.12).
public enum TypedTextPolicy {
    static let showsMs = 300, silentMs = 100, gaveAwayMs = 1_200, keyboardMs = 250
    /// The same for a field in an app, where a click does no more than that. On a page it could open a list.
    static let bringMs = 120
    /// Asking a long document for its text again and again takes too long.
    static let longestValue = 20_000

    /// Compared by letters and digits only: a field may write "5551234" as "(555) 123-4".
    static func holds(_ value: String?, _ text: String) -> Bool {
        func letters(_ text: String) -> String { String(text.lowercased().filter { $0.isLetter || $0.isNumber }) }
        let typed = letters(text).prefix(40)
        return !typed.isEmpty && letters(value ?? "").contains(typed)
    }

    /// A comma, a space or a new line at the end can make a field take the text at once, as a tag or a message. It is not
    /// lost then.
    /// What was typed stands right before or behind the old text now, without even a space.
    static func isMixed(_ typed: String, with old: String, all: String) -> Bool {
        typed.first?.isWhitespace == false && typed.last?.isWhitespace == false && !old.isEmpty && (all == typed + old || all == old + typed)
    }

    static func staysInField(_ text: String) -> Bool { text.last.map { !$0.isWhitespace && !",;".contains($0) } ?? false }

    /// A step that names no field writes where the last press went. Some browsers take the press and leave the keyboard with
    /// the page, where the keys scroll and the text is lost. `pressed`: where the last press went.
    static func fieldToEnter(isNamed: Bool, pressed: AXNodeSnapshot?, pageHasKeyboard: Bool) -> AXNodeSnapshot? {
        guard !isNamed, pageHasKeyboard, let pressed, TargetResolver.isTextField(role: pressed.role) else { return nil }
        return pressed
    }

    /// Controls that are pressed or set, and never written in.
    static func neverTakesText(role: String) -> Bool {
        ["AXButton", "AXLink", "AXCheckBox", "AXSwitch", "AXRadioButton", "AXPopUpButton", "AXMenuButton", "AXMenuItem", "AXSlider", "AXDisclosureTriangle", "AXTab"].contains(role)
    }

    /// Some lists are fields that can be written in and some are buttons that open one, and both call themselves the same.
    /// Only what one says after the typing tells. nil when it took the text, or does not say what it holds.
    static func listDetail(_ list: String, before: String?, now: String?, text: String) -> String? {
        guard let now, !now.isEmpty, before == now, !holds(now, text) else { return nil }
        return "\(list) took no typed text: it still says \"\(now.prefix(60))\". Choose from its list with `ax_set_value`, or press the option."
    }

    /// One name with an ending, such as "plan.pdf".
    static func isFileName(_ text: String?) -> Bool {
        text?.range(of: "^[^@\\r\\n]{0,200}[\\p{L}\\p{N})\\]_-]\\.(?=[0-9]*[A-Za-z])[A-Za-z0-9]{1,5}$", options: .regularExpression) != nil
    }

    static func insteadDetail(_ old: String) -> String { ", in place of \"\(old)\", which was in the field" }

    static func wentNowhereDetail(charCount: Int) -> String {
        "typed \(charCount) chars, but nothing on screen changed, so no field took them. Click into the right place first."
    }

    static func stillHoldsDetail(field: String, text: String) -> String {
        "\(field) still holds \"\(text.prefix(60))\", so the press before has not used it. Nothing was typed. To replace it use `ax_set_value`."
    }
}

/// Text that a field was seen to hold after it was typed.
public struct FieldText: @unchecked Sendable {
    let element: AXUIElement
    let field: AXNodeSnapshot
    public let text: String
    /// All that the field held then.
    let value: String
    /// For the model: `TextField "Message"`.
    public var fieldName: String { TargetResolver.describe(role: field.role, title: field.title) }
    public var isOneLine: Bool { field.h <= TargetResolver.oneLineHeight }
}

extension AccessibilityEngine {
    /// The text field that has the keyboard. nil when none has, or the app does not say.
    func keyboardField() -> (element: AXUIElement, node: AXNodeSnapshot)? {
        guard let field = focused(), let node = fieldNode(field) else { return nil }
        return (field, node)
    }

    /// nil when it is no field to write in.
    func fieldNode(_ field: AXUIElement) -> AXNodeSnapshot? {
        let raw = multiAttrs(field, [
            kAXRoleAttribute, kAXSubroleAttribute, kAXPositionAttribute, kAXSizeAttribute, kAXTitleAttribute, kAXDescriptionAttribute, "AXPlaceholderValue"
        ] as CFArray, count: 7)
        let role = [raw[0] as? String ?? "", raw[1] as? String ?? ""].filter { !$0.isEmpty }.map { $0.hasPrefix("AX") ? String($0.dropFirst(2)) : $0 }.joined(separator: "/")
        guard TargetResolver.isTextField(role: role) || TargetResolver.isNumberField(role: role) || role.hasPrefix("ComboBox"), !role.contains("Secure") else { return nil }
        let frame = Self.extractFrame(posRaw: raw[2], sizeRaw: raw[3]) ?? .zero
        return AXNodeSnapshot(
            id: 0, role: role, title: Self.firstNonEmptyStrings(raw[4], raw[5], raw[6], nil) ?? "", value: nil,
            x: Int(frame.minX), y: Int(frame.minY), w: Int(frame.width), h: Int(frame.height)
        )
    }

    /// What has the keyboard in the app in front, or its window with `kAXFocusedWindowAttribute`.
    func focused(_ attribute: String = kAXFocusedUIElementAttribute) -> AXUIElement? {
        guard isTrusted(prompt: false), let front = NSWorkspace.shared.frontmostApplication else { return nil }
        let app = AXUIElementCreateApplication(front.processIdentifier)
        AXUIElementSetMessagingTimeout(app, 0.1)
        var focusObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, attribute as CFString, &focusObj) == .success, let focused = Self.asAXElement(focusObj) else { return nil }
        AXUIElementSetMessagingTimeout(focused, 0.1)
        return focused
    }

    func focusFrame() -> CGRect? { focused().flatMap(frameAttr) }

    /// How long the text is in what has the keyboard.
    func lengthOfText() -> Int? {
        guard let field = focused() else { return nil }
        var countObj: CFTypeRef?
        return AXUIElementCopyAttributeValue(field, kAXNumberOfCharactersAttribute as CFString, &countObj) == .success ? countObj as? Int : nil
    }

    /// What the field holds, or nil when it does not tell, is gone or holds a long document.
    private func text(in field: AXUIElement) -> String? {
        var countObj: CFTypeRef?
        if AXUIElementCopyAttributeValue(field, kAXNumberOfCharactersAttribute as CFString, &countObj) == .success, let count = countObj as? Int, count > TypedTextPolicy.longestValue { return nil }
        return stringAttr(field, kAXValueAttribute)
    }

    func waits(_ ms: Int, for holds: () -> Bool) -> Bool {
        let end = ProcessInfo.processInfo.systemUptime + Double(ms) / 1000
        while !holds() {
            guard ProcessInfo.processInfo.systemUptime < end else { return false }
            usleep(15_000)
        }
        return true
    }

    /// The text field that has the keyboard, without its number. nil when none has, or the app does not say.
    func fieldWithKeyboard() -> AXNodeSnapshot? { keyboardField()?.node }

    /// The page as a whole has the keyboard, and no field in it.
    func pageHasKeyboard() -> Bool {
        !isFocusedElementTextInput() && focused().flatMap { stringAttr($0, kAXRoleAttribute) } == "AXWebArea"
    }

    /// Something in the app has the keyboard that is no text field, such as the keys of a calculator, so the app reads every
    /// key by itself. Not in a web page, where a single letter can be a command.
    func keyboardReadsSingleKeys() -> Bool {
        guard !isFocusedElementTextInput(), let focused = focused() else { return false }
        var el = focused
        for _ in 0..<40 {
            guard let role = stringAttr(el, kAXRoleAttribute), role != "AXWebArea" else { return false }
            if role == kAXWindowRole as String || role == kAXApplicationRole as String { return true }
            var parentObj: CFTypeRef?
            guard AXUIElementCopyAttributeValue(el, kAXParentAttribute as CFString, &parentObj) == .success, let parent = Self.asAXElement(parentObj) else { return false }
            AXUIElementSetMessagingTimeout(parent, 0.1)
            el = parent
        }
        return false
    }

    /// Whether what has the keyboard takes text. False only when it certainly does not, like a button or a link: typing
    /// would press things there. nil for lists, canvases, pages and apps that do not say.
    func keyboardTakesText() -> Bool? {
        if isFocusedElementTextInput() { return true }
        guard let focused = focused() else { return nil }
        return TypedTextPolicy.neverTakesText(role: stringAttr(focused, kAXRoleAttribute) ?? "") ? false : nil
    }

    /// Right after `text` was typed: waits until the field that has the keyboard shows it. Keys and presses reach an app by
    /// different ways, so a press right after the last key could overtake it. nil when the field does not tell what it
    /// holds, or takes such a text away by itself.
    @discardableResult
    public func showsTyped(_ text: String, without old: String? = nil) -> FieldText? {
        guard let (field, node) = keyboardField() else { return nil }
        noteUsed(node)
        let isSilent = self.text(in: field) == nil
        let shown = waits(isSilent ? TypedTextPolicy.silentMs : TypedTextPolicy.showsMs) {
            let all = self.text(in: field)
            return TypedTextPolicy.holds(all, text) && !(old.map { TypedTextPolicy.isMixed(text, with: $0, all: all ?? "") } ?? false)
        }
        return shown && TypedTextPolicy.staysInField(text) ? FieldText(element: field, field: node, text: text, value: self.text(in: field) ?? text) : nil
    }

    /// The list with a value that has the keyboard, and what it says. nil for a plain text field.
    func listWithKeyboard() -> (name: String, says: String?)? {
        guard let (field, node) = keyboardField(), !TargetResolver.isTextField(role: node.role), !TargetResolver.isNumberField(role: node.role) else { return nil }
        return (TargetResolver.describe(role: node.role, title: node.title), text(in: field))
    }

    /// Before more is typed into a field whose text a press or Enter was to use: waits until the field has given it away,
    /// as after "Add" or "Send". False when it still holds it, so the press has not done its work.
    public func gaveAway(_ typed: FieldText) -> Bool {
        waits(TypedTextPolicy.gaveAwayMs) { !TypedTextPolicy.holds(self.text(in: typed.element), typed.text) }
    }

    /// Whether the keyboard is in the field that `typed` went into.
    public func hasKeyboard(_ typed: FieldText) -> Bool { keyboardField().map { CFEqual($0.element, typed.element) || PressTargetPolicy.samePlace($0.node.frame, typed.field.frame) } ?? false }

    /// Before the step that would use it: the page has drawn itself anew over the text. The same place holds an empty field
    /// now, and the text is nowhere in the window.
    public func lostText(_ typed: FieldText, excludedAppNames: Set<String> = [], privacyShieldEnabled: Bool = true) -> Bool {
        if TypedTextPolicy.holds(text(in: typed.element), typed.text) { return false }
        let now = readFrontmost(maxElements: 140, excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled, aside: AsideList())
        let nodes = now.elements + now.alsoVisible + now.staticAnchors
        guard let field = nodes.first(where: { TargetResolver.isTextField(role: $0.role) && PressTargetPolicy.samePlace($0.frame, typed.field.frame) }),
              (field.value ?? "").trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return false }
        return !nodes.contains { TypedTextPolicy.holds($0.value, typed.text) || NameMatching.fit(typed.text, $0.title) != .none }
    }

    /// What a field holds: empty when nothing is in it, and nil when it does not tell.
    private func held(in field: AXUIElement) -> String? {
        var raw: CFTypeRef?
        let error = AXUIElementCopyAttributeValue(field, kAXValueAttribute as CFString, &raw)
        if error == .noValue { return "" }
        guard error == .success else { return nil }
        return raw as? String ?? (raw as? NSNumber)?.stringValue
    }

    /// Marks everything in a field, deletes it and says what is left. Anywhere else these keys would delete all files of a
    /// folder or all mails of a list, so nothing is pressed until the field itself has the keyboard.
    func empty(_ field: AXUIElement, what: String, isNumber: Bool, isSecret: Bool) -> (ok: Bool, detail: String) {
        func hasKeyboard() -> Bool {
            guard isFocusedElementTextInput() || keyboardField() != nil, let focused = focused() else { return false }
            if CFEqual(focused, field) { return true }
            // Some fields are made of several parts, and one of those has it.
            var (mine, its): (pid_t, pid_t) = (0, 0)
            guard AXUIElementGetPid(field, &mine) == .success, AXUIElementGetPid(focused, &its) == .success, mine == its, let place = frameAttr(field), let at = frameAttr(focused) else { return false }
            return place.insetBy(dx: -4, dy: -4).contains(at)
        }
        guard waits(TypedTextPolicy.keyboardMs, for: hasKeyboard) else { return (false, "\(what) did not get the keyboard, so nothing was deleted.") }
        if InputInjector.shared.isSecureInputActive() { return (false, "Paused: macOS Secure Input active") }
        let was = isSecret ? nil : held(in: field)
        InputInjector.shared.pressHotkey(["cmd", "a"])
        usleep(20_000)
        InputInjector.shared.pressHotkey(["delete"])
        var left: String?
        // What is secret is never read.
        if !isSecret {
            _ = waits(EmptiedField.waitMs) {
                left = self.held(in: field)
                return !EmptiedField.isOld(left ?? "", was: was, isNumber: isNumber)
            }
        }
        return EmptiedField.told(what, was: was, left: left, isNumber: isNumber)
    }

    /// Gives field `id` the keyboard: the app is asked first, and when that does not do it the field is clicked. The
    /// reason when it has not got it.
    public func enterField(id: Int, backgroundOnly: Bool = false, privacyShieldEnabled: Bool = true, excludedAppNames: Set<String> = []) -> String? {
        let node: AXNodeSnapshot
        switch makeReady(id: id, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) {
        case .ready(let found): node = found
        case .refused(let why): return why
        }
        func hasIt() -> Bool {
            if let field = keyboardField() { return field.node.frame.intersects(node.frame) }
            // Editors in web pages and password fields are no plain text fields.
            return isFocusedElementTextInput() && focusFrame()?.intersects(node.frame) == true
        }
        let notThere = "\(TargetResolver.describe(role: node.role, title: node.title, redactSecrets: privacyShieldEnabled)) did not get the keyboard, so nothing was typed."
        noteUsed(node)
        if hasIt() { return nil }
        if let element = lock.withLock({ elementCache[id] }) {
            if let reason = blockedAppReason(for: element, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) { return reason }
            InputClock.noteInput()
            AXUIElementSetMessagingTimeout(element, 0.3)
            if AXUIElementSetAttributeValue(element, kAXFocusedAttribute as CFString, kCFBooleanTrue) == .success, waits(isInPage(id: id) ? TypedTextPolicy.keyboardMs : TypedTextPolicy.bringMs, for: hasIt) { return nil }
            // A click on two arrows without a text beside them would change the number.
            var length: CFTypeRef?
            if TargetResolver.isNumberField(role: node.role), !isInPage(id: id),
               AXUIElementCopyAttributeValue(element, kAXNumberOfCharactersAttribute as CFString, &length) == .attributeUnsupported { return notThere }
        }
        // A box that holds no text yet is only selected by one click, and opened for writing by two.
        let isBox = lock.withLock({ elementCache[id] }).map { stringAttr($0, kAXRoleAttribute) == kAXUnknownRole as String } == true
        let clicked = click(controlAt: node.center, id: id, backgroundOnly: backgroundOnly, clickCount: isBox ? 2 : 1)
        guard clicked.ok else { return clicked.detail }
        return waits(TypedTextPolicy.gaveAwayMs, for: hasIt) ? nil : notThere
    }
}
