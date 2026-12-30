import Foundation

/// Reads what the dialog around a control says. Works on any tree of controls, so the rules can be tested without
/// opening a window; `AccessibilityEngine` gives it the live one.
struct DialogReader<Node> {
    struct Traits {
        var role = ""
        var subrole = ""
        var title = ""
        /// The spoken description.
        var label = ""
        var value = ""
        var isModal = false
    }

    var traits: (Node) -> Traits
    var parent: (Node) -> Node?
    var children: (Node) -> [Node]
    /// The button a window or sheet names as the one Return presses.
    var defaultButton: (Node) -> Node?
    /// True once reading has taken long enough.
    var isOutOfTime: () -> Bool = { false }

    static var maxDepth: Int { 40 }
    static var maxNodes: Int { 200 }
    static var maxTextLength: Int { 1_600 }

    private static var dialogRoles: Set<String> { ["AXSheet", "AXPopover"] }
    private static var dialogSubroles: Set<String> {
        ["AXDialog", "AXSystemDialog", "AXApplicationDialog", "AXApplicationAlertDialog", "AXWebDialog"]
    }
    /// Controls and long lists: their texts are names or content, not what the dialog says.
    private static var skippedRoles: Set<String> {
        ["AXButton", "AXLink", "AXTextField", "AXTextArea", "AXSearchField", "AXComboBox", "AXPopUpButton", "AXMenuButton", "AXCheckBox", "AXRadioButton",
         "AXMenu", "AXMenuBar", "AXTable", "AXOutline", "AXBrowser", "AXScrollBar", "AXToolbar", "AXSlider", "AXImage"]
    }

    static func isDialog(_ t: Traits) -> Bool {
        dialogRoles.contains(t.role) || dialogSubroles.contains(t.subrole) || (t.isModal && t.role == "AXWindow")
    }

    /// The nearest dialog, sheet, popover or web dialog that holds `node` (or is it).
    func dialog(around node: Node) -> Node? {
        var current: Node? = node
        for _ in 0..<Self.maxDepth {
            guard let here = current, !isOutOfTime() else { return nil }
            if Self.isDialog(traits(here)) { return here }
            current = parent(here)
        }
        return nil
    }

    /// The dialog that has the keyboard: the one around the focus, else a sheet on the window in front, else that
    /// window itself.
    func frontDialog(focused: Node?, window: Node?) -> Node? {
        if let focused, let found = dialog(around: focused) { return found }
        guard let window, !isOutOfTime() else { return nil }
        if let sheet = children(window).last(where: { traits($0).role == "AXSheet" }) { return sheet }
        return Self.isDialog(traits(window)) ? window : nil
    }

    private static var windowButtons: Set<String> { ["AXCloseButton", "AXMinimizeButton", "AXZoomButton", "AXFullScreenButton"] }

    /// The buttons in it and their names, in their order.
    func buttons(in dialog: Node) -> [(name: String, node: Node)] {
        var found: [(name: String, node: Node)] = [], visited = 0
        func walk(_ node: Node, depth: Int) {
            guard depth < Self.maxDepth else { return }
            for child in children(node) {
                guard visited < Self.maxNodes, !isOutOfTime() else { return }
                visited += 1
                let t = traits(child)
                if t.role == "AXButton" {
                    if !Self.windowButtons.contains(t.subrole) { found.append(([t.title, t.label, t.value].first { !$0.isEmpty } ?? "", child)) }
                } else if !Self.isDialog(t), !Self.skippedRoles.contains(t.role) {
                    walk(child, depth: depth + 1)
                }
            }
        }
        walk(dialog, depth: 0)
        return found
    }

    /// The sheet on a window, or the window itself when it has to be answered before anything else.
    func question(on window: Node) -> Node? {
        let own = traits(window).isModal ? window : nil
        for child in children(window).reversed() where !isOutOfTime() && traits(child).role == "AXSheet" { return child }
        return own
    }

    /// `focused`: the control with the keyboard focus. Return presses it when it is a button and the dialog names no
    /// other. `pressesFocused`: Space, which always presses the focused one.
    func read(_ dialog: Node, focused: Node? = nil, pressesFocused: Bool = false) -> DialogFacts {
        var lines: [String] = [], visited = 0
        func add(_ raw: String, joined: Bool) {
            let text = raw.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !text.isEmpty, !lines.contains(text) else { return }
            // A sentence on a web page comes in pieces when a part of it is bold or a link.
            if joined, let last = lines.last, !(last.last.map { ".!?:".contains($0) } ?? true) {
                lines[lines.count - 1] = last + " " + text
            } else {
                lines.append(text)
            }
        }
        func walk(_ node: Node, isRoot: Bool, depth: Int) {
            guard depth < Self.maxDepth else { return }
            var afterText = false
            for child in children(node) {
                guard visited < Self.maxNodes, !isOutOfTime(), lines.reduce(0, { $0 + $1.count }) < Self.maxTextLength else { return }
                visited += 1
                let t = traits(child)
                if t.role == "AXStaticText" {
                    add([t.value, t.title, t.label].first { !$0.isEmpty } ?? "", joined: afterText && !isRoot)
                    afterText = true
                    continue
                }
                if Self.isDialog(t) || Self.skippedRoles.contains(t.role) {
                    // A link in the middle of a sentence is part of it.
                    if t.role == "AXLink", afterText { add(t.title.isEmpty ? t.label : t.title, joined: !isRoot) } else { afterText = false }
                    continue
                }
                if t.role == "AXHeading" { add(t.title.isEmpty ? t.label : t.title, joined: false) }
                afterText = false
                walk(child, isRoot: false, depth: depth + 1)
            }
        }
        let own = traits(dialog)
        add(own.title, joined: false)
        add(own.label, joined: false)
        walk(dialog, isRoot: true, depth: 0)

        var button = pressesFocused ? nil : defaultButton(dialog).map(traits)
        if button == nil, let focused {
            let t = traits(focused)
            if t.role == "AXButton" { button = t }
        }
        let name = button.map { [$0.title, $0.label, $0.value].first { !$0.isEmpty } ?? "" } ?? ""
        return DialogFacts(text: String(lines.joined(separator: "\n").prefix(Self.maxTextLength)), defaultButton: name)
    }
}
