import AppKit
import ApplicationServices
import Foundation

/// Number fields: what they make of a text, and whether the keyboard has gone on to the next one by itself.
extension AccessibilityEngine {
    struct NumberTyped: Sendable {
        /// nil when the field does not tell.
        let took: Bool?
        /// How many characters were typed.
        let count: Int
        /// Behind "typed 2 chars into X" when it took the text, else what the field holds instead.
        let detail: String
        /// The field that took it, which can be the next one of a row, and what that holds.
        let field: AXNodeSnapshot, holds: String
    }

    /// Types into the number field that has the keyboard. nil when something else has it, or the text begins with a Tab.
    func typeNumber(_ text: String, isInPage: Bool, isNamed: Bool, after before: NumberTyping.Before, privacyShieldEnabled: Bool) -> NumberTyped? {
        guard let (field, node) = keyboardField(), TargetResolver.isNumberField(role: node.role) else { return nil }
        // Text for wherever the keyboard is was asked about before.
        if isNamed, case .refused(let why)? = dateTyped(text) { return NumberTyped(took: false, count: 0, detail: why, field: node, holds: "") }
        return typeNumber(text, into: field, node, isInPage: isInPage, isNamed: isNamed, after: before, privacyShieldEnabled: privacyShieldEnabled)
    }

    /// Types into `field`, which has the keyboard, and asks it what it made of that. `node`: the same field. `isNamed`: the
    /// text is for this very field, and not for wherever the keyboard is.
    func typeNumber(
        _ text: String, into field: AXUIElement, _ node: AXNodeSnapshot, isInPage: Bool, overAll: Bool = false, isNamed: Bool,
        after before: NumberTyping.Before = .nothing, privacyShieldEnabled: Bool
    ) -> NumberTyped? {
        guard let (inside, behind) = NumberTyping.split(text) else { return nil }
        // What is secret is never read.
        let isSecret = isSecureField(field, snap: node), row = isSecret ? [field] : row(from: field)
        noteUsed(node)
        let made = NumberTyping(
            text: inside, isInPage: isInPage,
            row: { row.map { isSecret ? nil : self.numberHeld(in: $0, typed: inside) } },
            type: { overAll in
                if overAll {
                    InputInjector.shared.pressHotkey(["cmd", "a"])
                    usleep(20_000)
                }
                // Of several digits that come with one key, a box in a browser takes only the first.
                InputInjector.shared.typeText(inside, keyByKey: true)
            },
            keyboard: { self.focused().map { now in row.firstIndex { CFEqual($0, now) }.map { .box($0) } ?? .elsewhere } ?? .notTold }
        ).run(overAll: overAll, isNamed: isNamed, after: before)
        noteFilled(row[made.box], with: inside, mayPassOn: row.count > 1)
        let on = made.took == false ? (isOn: false, next: nil) : typeOn(behind)
        func safe(_ text: String) -> String { privacyShieldEnabled ? PrivacyRedactor.redactText(text) : text }
        if made.took == false {
            let what = TargetResolver.describe(role: node.role, title: node.title, redactSecrets: privacyShieldEnabled)
            return NumberTyped(took: false, count: inside.count, detail: NumberText.told(inside, what, now: safe(made.holds), behind: !behind.isEmpty), field: node, holds: made.holds)
        }
        let into = made.box > 0 ? fieldNode(row[made.box]) ?? node : node
        if made.box > 0 { noteUsed(into) }
        if let next = on.next, !next.ok {
            let what = TargetResolver.describe(role: into.role, title: into.title, redactSecrets: privacyShieldEnabled)
            return NumberTyped(took: false, count: inside.count, detail: "\(JarvisOrchestrator.typedDetail(charCount: inside.count, focusName: what)). \(next.detail)", field: node, holds: made.holds)
        }
        let more = on.next.map { ". \($0.detail)" } ?? (on.isOn ? ". The Tab was \(StepExpectation.wentOnDetail)" : "")
        return NumberTyped(
            took: made.took, count: inside.count + (on.next != nil ? 0 : on.isOn ? behind.count - 1 : behind.count),
            detail: (made.instead.map { TypedTextPolicy.insteadDetail(safe($0)) } ?? "") + more, field: into, holds: made.holds
        )
    }

    /// What comes behind a number or a date. A Tab is a key of its own, and the next field can be a box that reads every key by
    /// itself. When it is for a date, it gets the rest as one. `isOn`: the keyboard had gone on without the first Tab, which
    /// would have skipped a field. `next`: what came of the date behind it.
    func typeOn(_ text: String) -> (isOn: Bool, next: (ok: Bool, detail: String)?) {
        var rest = text[...], isOn = false
        while !rest.isEmpty {
            if rest.first == "\t" {
                let was = focused(), isFirst = rest.startIndex == text.startIndex
                rest = rest.dropFirst()
                var isNext = wentOn()
                if isNext { isOn = isOn || isFirst } else {
                    InputInjector.shared.pressHotkey(["tab"])
                    isNext = DateField.mayBeTyped(String(rest)) && waits(DateField.keyboardMs) { self.focused().map { now in was.map { !CFEqual(now, $0) } ?? true } ?? false }
                }
                if isNext, let date = typeDate(String(rest), isSure: true) { return (isOn, (date.ok, date.detail)) }
            }
            let part = rest.prefix { $0 != "\t" }
            if !part.isEmpty {
                forgetFilledBox()
                InputInjector.shared.typeText(String(part), keyByKey: true)
            }
            rest = rest[part.endIndex...]
        }
        return (isOn, nil)
    }

    /// Whether the keyboard has gone on by itself from the number field that the last step typed into. The boxes of a week or a
    /// code pass it on once no further digit fits in. To be asked once, by the step right behind that one.
    func wentOn() -> Bool {
        let filled = lock.withLock { replySteps.filled }
        forgetFilledBox()
        guard let filled, filled.mayPassOn else { return false }
        return waits(NumberTyping.passOnMs) { self.keyboardField().map { !CFEqual($0.element, filled.box) } ?? false }
    }

    /// `mayPassOn`: there are others behind it in its row.
    func noteFilled(_ box: AXUIElement, with text: String, mayPassOn: Bool) { lock.withLock { replySteps.filled = (box, text, mayPassOn) } }

    /// Something else was done since.
    func forgetFilledBox() { lock.withLock { replySteps.filled = nil } }

    /// A number field and those behind it in its row.
    private func row(from field: AXUIElement) -> [AXUIElement] {
        var around = field
        // Each box of a code can stand in a frame of its own.
        for levels in 1...2 {
            guard let outer = parent(of: around) else { break }
            AXUIElementSetMessagingTimeout(outer, 0.1)
            let all = boxes(of: outer, levels: levels)
            if let at = all.firstIndex(where: { CFEqual($0, field) }) {
                let row = NumberTyping.row(of: at, in: all.map { frameAttr($0) ?? .null })
                if row.count > 1 { return row.drop { $0 != at }.map { all[$0] } }
            }
            around = outer
        }
        return [field]
    }

    /// What a number field holds, to be compared with `typed`: empty when nothing is in it, and nil when it does not tell.
    private func numberHeld(in field: AXUIElement, typed: String) -> String? {
        var raw: CFTypeRef?
        let error = AXUIElementCopyAttributeValue(field, kAXValueAttribute as CFString, &raw)
        if error == .noValue { return "" }
        guard error == .success else { return nil }
        guard let number = (raw as? NSNumber)?.doubleValue else { return raw as? String }
        if FieldHint.isEmpty(number: number == 0 ? "0" : nil, shown: stringAttr(field, "AXPlaceholderValue")) { return "" }
        // A box can show a word for its number, such as the name of a month.
        if let says = stringAttr(field, kAXValueDescriptionAttribute), says.contains(where: \.isLetter), NumberText.holds(says, typed) { return says }
        return NumberTyping.text(number, typed: typed)
    }
}
