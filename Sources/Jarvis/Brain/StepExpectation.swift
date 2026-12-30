import CoreGraphics
import Foundation

/// What a step is expected to do to the screen (rule 1.8). The same as `ExpectedOf` in `JarvisOrchestrator.Steps.cs`.
public enum StepExpectation: Sendable, Equatable {
    /// Typing, pointing, scrolling, keys that move or edit in place, a press inside a text: no wait for an answer.
    case nothing
    case change
    /// Escape, "select all" and going to the start or end of a line: what they do shows right away, and often it is nothing.
    case atOnce
    /// An app was opened: its window has to come first.
    case window
    case page

    static let pressOps: Set<String> = ["click", "double_click", "right_click", "ocr_click", "press", "ax_press"]
    static let typeOps: Set<String> = ["type_text", "replace_selection", "ax_set_value"]
    /// Benson's own ink. The pictures of the screen leave it out.
    static let inkOps: Set<String> = ["annotate", "draw", "animate", "clear_drawings", "move_drawings"]
    private static let otherScreenOps: Set<String> = [
        "drag", "hover", "scroll", "hotkey", "key", "ax_menu", "open_app", "close_app", "open_url", "cdp_eval", "applescript", "shell", "switch_tab", "close_tab", "focus_window",
        "arrange_window", "run_shortcut", "open_system_settings", "reveal_in_finder"
    ]

    /// Steps that change what is on screen, or what a press or key goes to.
    static func touchesScreen(_ op: String) -> Bool { pressOps.contains(op) || typeOps.contains(op) || otherScreenOps.contains(op) }
    static func pressesSomething(_ op: String) -> Bool { pressOps.contains(op) || op == "ax_menu" }

    /// `goesIntoText`: a press on a text field or in an open document, see `isInText`.
    static func of(_ step: ActionStep, goesIntoText: Bool = false) -> Self {
        switch step.op {
        case "open_app": return .window
        case "open_url": return .page
        case "key", "hotkey":
            let keys = keys(step), isMove = keys.last.map(inPlaceKeys.contains) ?? false
            if showsAtOnce(keys) { return .atOnce }
            return staysInPlace(step) || !isMove && worksUnseen(keys: keys.joined(separator: "+")) ? .nothing : .change
        case "open_system_settings": return .window
        case "drag", "ax_menu", "close_app", "switch_tab", "close_tab", "focus_window", "run_shortcut": return .change
        default: return pressOps.contains(step.op) && !goesIntoText ? .change : .nothing
        }
    }

    // MARK: Keys

    private static let inPlaceModifiers: Set<String> = ["shift", "alt", "option"]
    private static let inPlaceKeys: Set<String> = [
        "up", "down", "left", "right", "home", "end", "pageup", "pagedown", "tab", "backspace", "delete", "del", "forwarddelete"
    ]

    /// "cmd+shift+z" and ["cmd", "shift", "z"] are the same.
    static func keys(_ step: ActionStep) -> [String] {
        let tokens: [String] = step.keys ?? step.key.map { [$0] } ?? []
        let single = tokens.flatMap { (token: String) -> [String] in token.count > 1 ? token.split(separator: "+").map(String.init) : [token] }
        return single.map { $0.trimmingCharacters(in: .whitespaces).lowercased().replacingOccurrences(of: "_", with: "") }.filter { !$0.isEmpty }
    }

    /// Keys that move or edit inside what has the keyboard. The app takes the next key after them in order, so nothing is
    /// waited for. With Command or Control they can be commands ("cmd+delete" removes a file, "cmd+left" goes a page back,
    /// "ctrl+left" to another Space). "cmd+shift+left" only marks what is before the cursor in its line.
    static func staysInPlace(_ step: ActionStep) -> Bool {
        let keys = keys(step)
        guard step.op == "key" || step.op == "hotkey", let last = keys.last, inPlaceKeys.contains(last) else { return false }
        return keys.dropLast().allSatisfy(inPlaceModifiers.contains) || isInLine(last) && Set(keys.dropLast().map { $0 == "command" ? "cmd" : $0 }) == ["cmd", "shift"]
    }

    private static func isInLine(_ key: String) -> Bool { key == "left" || key == "right" }

    private static func showsAtOnce(_ keys: [String]) -> Bool {
        if keys.count == 1 { return ["escape", "esc"].contains(keys[0]) }
        guard keys.count == 2, let key = keys.last else { return false }
        return ["cmd", "command", "ctrl", "control"].contains(keys[0]) && key == "a" || ["cmd", "command"].contains(keys[0]) && isInLine(key)
    }

    /// Key presses that work without anything to see.
    private static let silentKeys: Set<String> = [
        "cmd+c", "ctrl+c", "cmd+shift+3", "cmd+shift+4", "cmd+shift+5", "ctrl+cmd+q", "cmd+ctrl+q"
    ]
    /// Keys that do nothing at the end of a page or a list, and the media keys.
    private static let silentSingleKeys: Set<String> = [
        "up", "down", "left", "right", "pageup", "pagedown", "home", "end", "volumeup", "volumedown", "mute", "play",
        "pause", "playpause", "next", "previous", "brightnessup", "brightnessdown", "shift", "cmd", "ctrl", "option", "alt"
    ]

    static func worksUnseen(keys: String) -> Bool {
        let combo = keys.lowercased().replacingOccurrences(of: "command", with: "cmd").replacingOccurrences(of: "control", with: "ctrl")
            .filter { !$0.isWhitespace && $0 != "_" }
        if silentKeys.contains(combo) { return true }
        guard let last = combo.split(separator: "+").last.map(String.init) else { return false }
        return silentSingleKeys.contains(last)
    }

    /// Enter, also with Control or Command, uses what was typed. With Shift it only begins a new line.
    static func isEnter(_ step: ActionStep) -> Bool {
        let keys = keys(step)
        guard step.op == "key" || step.op == "hotkey", let last = keys.last else { return false }
        return (last == "enter" || last == "return") && !keys.contains("shift")
    }

    /// Tab, or the right arrow, which goes to the next box of a date or a code.
    static func goesToTheNextField(_ step: ActionStep) -> Bool {
        guard step.op == "key" || step.op == "hotkey", case let keys = keys(step), keys.count == 1 else { return false }
        return ["tab", "right", "arrowright", "rightarrow"].contains(keys[0])
    }

    static let wentOnDetail = "not pressed, because the keyboard had gone on to the next field by itself"

    /// Closes a tab, a window or an app: what shows next is what was behind it.
    static func closes(_ step: ActionStep) -> Bool {
        if step.op == "close_tab" || step.op == "close_app" { return true }
        guard step.op == "key" || step.op == "hotkey", case let keys = keys(step), let last = keys.last else { return false }
        return (last == "w" || last == "q") && keys.contains { $0 == "cmd" || $0 == "command" }
    }

    /// Says itself which window or page it is about, whatever is in front.
    static func goesToAWindow(_ op: String) -> Bool { ["focus_window", "switch_tab", "open_app", "open_url"].contains(op) }

    /// Goes to a tab or a window that is open already.
    static func goesToAnother(_ step: ActionStep, control: AXNodeSnapshot?) -> Bool {
        step.op == "switch_tab" || step.op == "focus_window" || pressesSomething(step.op) && control.map { TargetResolver.isTab(role: $0.role) } == true
    }

    /// Keys that go on to another cell, or empty the chosen one.
    static func staysInCells(_ step: ActionStep) -> Bool {
        guard step.op == "key" || step.op == "hotkey", case let keys = keys(step).filter({ $0 != "shift" }), keys.count == 1 else { return false }
        return ["enter", "return", "tab", "up", "down", "left", "right", "delete", "backspace", "forwarddelete", "escape", "esc"].contains(keys[0])
    }

    /// The step is for wherever the cursor is. Enter is not: it can be for what the last press opens.
    static func goesToTheCursor(_ step: ActionStep) -> Bool {
        step.op == "key" || step.op == "hotkey" ? !isEnter(step) : step.op == "type_text" && step.id == nil && name(step).isEmpty
    }

    /// The keys that save in every app, or the command and button that the app itself gives these keys. `command`: its name.
    static func saves(_ step: ActionStep, command: String?) -> Bool {
        if step.op == "key" || step.op == "hotkey" {
            let keys = keys(step)
            return keys.count == 2 && (keys[0] == "cmd" || keys[0] == "command") && keys[1] == "s"
        }
        guard let command, step.op == "press" || step.op == "ax_menu", let said = name(step).split(separator: ">").last else { return false }
        return NameMatching.fit(String(said), command) == .same
    }

    // MARK: Places

    /// In a browser a "document" is the page itself. Anywhere else a text area is a letter that is being written.
    static func isInText(_ node: AXNodeSnapshot?, at point: CGPoint? = nil, in elements: [AXNodeSnapshot] = []) -> Bool {
        if let node { return TargetResolver.isTextField(role: node.role) }
        guard let point else { return false }
        return elements.contains { $0.frame.contains(point) && TargetResolver.isTextField(role: $0.role) }
    }

    static func name(_ step: ActionStep) -> String { (step.target ?? step.label ?? "").trimmingCharacters(in: .whitespacesAndNewlines) }

    /// The control of the list the model saw that a pressing step is for. `at`: its point on screen.
    static func seenControl(_ step: ActionStep, seen: [AXNodeSnapshot], at: CGPoint?) -> AXNodeSnapshot? {
        guard pressOps.contains(step.op) else { return nil }
        if let id = step.id { return seen.first { $0.id == id } }
        if step.x != nil { return at.flatMap { PressTargetPolicy.listedControl(at: $0, in: seen) } }
        let match = TargetResolver.bestMatch(label: name(step), role: step.role, near: step.near, in: seen)
        return match.flatMap { $0.ties == 0 ? $0.node : nil }
    }

    /// The step types, or presses into a field to type there next. After a press that was not into a field the screen has to
    /// come to rest first (rule 1.9), because the text belongs to the page that the press leads to. So has Enter, which
    /// belongs to the question that it opens. And so has a list: opened too early, it closes again when the page draws itself
    /// anew for the last press.
    static func needsRestAfterPress(_ step: ActionStep, seen: [AXNodeSnapshot], at: CGPoint? = nil) -> Bool {
        typeOps.contains(step.op) || isEnter(step) || seenControl(step, seen: seen, at: at).map { TargetResolver.isTextField(role: $0.role) || TargetResolver.opensAList($0) } ?? false
    }

    /// The control the step is for, when the model saw it and pressing it early does no harm (rule 9): then it need not wait
    /// for what the last press shows, as with the keys of a calculator. nil when it has to wait. `last`: what was pressed
    /// before. The caller still checks that it is in its place (300 ms at most).
    static func knownNext(_ step: ActionStep, after last: AXNodeSnapshot?, seen: [AXNodeSnapshot], at: CGPoint? = nil) -> AXNodeSnapshot? {
        guard ["press", "ax_press", "click"].contains(step.op), let next = seenControl(step, seen: seen, at: at) else { return nil }
        // A list that opens over the window can hold the same name, and a field can be another one on the next page.
        guard next.isEnabled != false, TargetResolver.isInteractive(role: next.role), !TargetResolver.isTextField(role: next.role), !(last.map(TargetResolver.opensAList) ?? false), !TargetResolver.opensAList(next),
              !DialogConsequencePolicy.saysItCommits(next.title), !DialogConsequencePolicy.saysItCommits(name(step)) else { return nil }
        return next
    }

    // MARK: Repeated presses

    static let doneFirstDetail = "that window was put there before the first step, because the user said it first"

    static func isSame(_ a: ActionStep, _ b: ActionStep) -> Bool {
        a.op == b.op && a.id == b.id && a.target == b.target && a.label == b.label && a.role == b.role && a.near == b.near && a.x == b.x && a.y == b.y
    }

    /// "Next month" twice and then "9 March": models often count one too many (rule 5.4). The step that comes after the
    /// repeated ones, when `step` repeats the last one that worked and that goal was not on the screen the model saw. When it
    /// is there now (`ChangedScreen.isThere`, once the screen is at rest), one more press would take it away again.
    static func goalOfRepeat(_ step: ActionStep, after last: ActionStep?, next: [ActionStep], wasShown: (String) -> Bool) -> ActionStep? {
        guard pressOps.contains(step.op), let last, isSame(last, step), let goal = next.first(where: { !isSame($0, step) }),
              pressOps.contains(goal.op), !name(goal).isEmpty, !wasShown(name(goal)) else { return nil }
        return goal
    }

    /// `type_text "Return"` right after a field was filled means the key: nobody wants "LemonsReturn" in it.
    static func meantAsKey(_ step: ActionStep, after last: ActionStep?) -> ActionStep? {
        guard step.op == "type_text", step.id == nil, name(step).isEmpty, let last, typeOps.contains(last.op) || last.op == "ax_set_value",
              let key = step.text?.trimmingCharacters(in: .whitespacesAndNewlines), ["Return", "Enter", "Tab"].contains(key) else { return nil }
        return ActionStep(op: "key", key: key)
    }

    /// A press by number or by point that has neither, only a name, is a press by name.
    static func meantByName(_ step: ActionStep) -> ActionStep? {
        guard step.op == "click" || step.op == "ax_press", step.id == nil, step.x == nil || step.y == nil, !name(step).isEmpty else { return nil }
        return step.retargeted(op: "press", x: nil, y: nil)
    }

    static func dialogStaysDetail(_ dialog: String) -> String {
        "not pressed: Enter did not close the dialog\(dialog.isEmpty ? "" : " \"\(dialog.prefix(60))\""), and this lies behind it. Use a button in the dialog first"
    }
    static let nothingAskedDetail = "not pressed: the app asked nothing after saving, so it would have gone into the document"
    static let savedWithoutAskingDetail = "not needed: the file is saved, and the app asked nothing"

    static func leftOutDetail(_ step: ActionStep, goal: ActionStep) -> String {
        "\(name(step).isEmpty ? "it" : "\"\(name(step).prefix(60))\"") was not pressed again, because \"\(name(goal).prefix(60))\" was there after the press before"
    }
}
