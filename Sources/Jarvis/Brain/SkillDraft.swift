import Foundation

/// A skill as it is written by hand in Settings: its name and its steps, each one a kind of step and what the user wrote
/// for it.
///
/// A step that is left as it was keeps everything Benson learned when it did it. A changed or new one gets the same form
/// as a step Benson recorded, through the same checks, so nothing written here can hold a password or skip a question.
public struct SkillDraft: Equatable, Sendable {
    public enum Kind: String, CaseIterable, Sendable {
        case openApp, openSite, words, click, type, keys, arrange, closeApp
        // Only shown for steps Benson recorded.
        case doubleClick, rightClick, fill, waitFor, goToWindow, goToTab, closeTab
        /// It can be moved or removed, but there is nothing in it to write.
        case fixed

        /// The ones a new step can be.
        public static let choices: [Kind] = [.openApp, .openSite, .click, .type, .keys, .arrange, .closeApp, .words]

        public var title: String {
            switch self {
            case .openApp: return "Open app"
            case .openSite: return "Open website"
            case .words: return "In your words"
            case .click: return "Click"
            case .type: return "Type"
            case .keys: return "Press keys"
            case .arrange: return "Put the window"
            case .closeApp: return "Close app"
            case .doubleClick: return "Double-click"
            case .rightClick: return "Right-click"
            case .fill: return "Fill in"
            case .waitFor: return "Wait for"
            case .goToWindow: return "Go to window"
            case .goToTab: return "Go to tab"
            case .closeTab: return "Close tab"
            case .fixed: return "Step"
            }
        }

        /// What the empty field shows.
        public var example: String {
            switch self {
            case .openApp, .closeApp: return "Slack"
            case .openSite: return "chess.com"
            case .words: return "Play the newest video from my subscriptions"
            case .click, .doubleClick, .rightClick: return "Name of the button or link"
            case .type, .fill: return "Text"
            case .keys: return "Command T"
            case .waitFor: return "Text on the screen"
            case .goToWindow, .goToTab, .closeTab: return "Its title"
            case .arrange, .fixed: return ""
            }
        }

        public var hasText: Bool { self != .arrange && self != .fixed }
        /// More than a few words fit in it.
        public var isLong: Bool { [.words, .type, .fill].contains(self) }
    }

    /// Where a window goes. A website can also stay a tab of the window in front.
    public enum Place: String, CaseIterable, Sendable {
        case tab, left, right, full, top, bottom
        case topLeft = "top_left", topRight = "top_right", bottomLeft = "bottom_left", bottomRight = "bottom_right"

        var layout: String? {
            switch self {
            case .tab: return nil
            case .full: return "maximize"
            default: return rawValue
            }
        }

        init(_ layout: String?) {
            let known = layout.flatMap { WindowArranger.Layout($0) }
            self = known == .maximize ? .full : known.flatMap { Place(rawValue: $0.rawValue) } ?? .tab
        }

        /// In the list of places a step can have.
        func title(isSite: Bool) -> String {
            switch self {
            case .tab: return "in a tab"
            case .full: return isSite ? "own window, full" : "across the screen"
            default:
                let side = WindowArranger.Layout(rawValue).map(SkillText.side) ?? rawValue
                return isSite ? "own window, \(rawValue.replacingOccurrences(of: "_", with: " "))" : side
            }
        }
    }

    public struct Step: Identifiable, Equatable, Sendable {
        public let id: UUID
        public var kind: Kind
        public var text: String
        public var place: Place
        /// The saved step this row began as.
        public let saved: SemanticStep?

        public init(_ kind: Kind, _ text: String = "", place: Place? = nil) {
            id = UUID()
            self.kind = kind
            self.text = text
            self.place = place ?? (kind == .arrange ? .left : .tab)
            saved = nil
        }

        public init(_ step: SemanticStep) {
            id = UUID()
            saved = step
            (kind, text, place) = Self.shown(step)
        }

        /// How a saved step looks as a row.
        static func shown(_ step: SemanticStep) -> (Kind, String, Place) {
            func row(_ kind: Kind, _ text: String?, _ place: Place = .tab) -> (Kind, String, Place) {
                text.map { (kind, $0, place) } ?? (.fixed, "", .tab)
            }
            switch step.op {
            case "open_app": return row(.openApp, step.target)
            case "close_app": return row(.closeApp, step.target)
            case "open_url":
                return row(.openSite, step.url.map { $0.hasPrefix("https://") ? String($0.dropFirst(8)) : $0 }, Place(step.layout))
            // "Turn on Wi-Fi" is more than a click, and the only text box in a window has no name to write.
            case "press": return row(.click, step.state == nil ? step.label : nil)
            case "double_click": return row(.doubleClick, step.label)
            case "right_click": return row(.rightClick, step.label)
            case "type_text": return row(.type, step.text)
            case "fill": return row(.fill, step.text)
            case "key": return row(.keys, step.key.map { SkillText.keyNames([$0]) })
            case "hotkey": return row(.keys, step.keys.map(SkillText.keyNames))
            case "wait_for": return row(.waitFor, step.text)
            case "focus_window": return row(.goToWindow, step.target)
            case "switch_tab": return row(.goToTab, step.target)
            case "close_tab": return row(.closeTab, step.target)
            case "arrange_window":
                guard step.target == nil, let layout = step.layout, WindowArranger.Layout(layout) != nil else { return (.fixed, "", .tab) }
                return (.arrange, "", Place(layout))
            // One Benson could not repeat: an empty row that says why and can be put in words.
            case "look": return (.words, step.command ?? "", .tab)
            default: return (.fixed, "", .tab)
            }
        }

        var isAsSaved: Bool {
            guard let saved else { return false }
            let (kind, text, place) = Self.shown(saved)
            return kind == self.kind && text == self.text && place == self.place
        }

        /// The kind it was saved as, so an edit keeps the app it belongs to.
        var savedKind: Kind? { saved.map { Self.shown($0).0 } }

        /// Changing the kind starts a new step in this row.
        public mutating func become(_ new: Kind) {
            guard new != kind else { return }
            if let saved, Self.shown(saved).0 == new {
                (kind, text, place) = Self.shown(saved)
                return
            }
            place = new == .arrange ? .left : .tab
            if !new.hasText || kind == .keys || new == .keys { text = "" }
            kind = new
        }
    }

    public struct Problem: Error, Equatable, Sendable {
        /// The row it is about.
        public let step: UUID?
        public let text: String
    }

    public var name: String
    public var steps: [Step]
    /// The skill being changed, nil for a new one.
    public let id: UUID?

    public init() {
        name = ""
        steps = [Step(.openApp)]
        id = nil
    }

    public init(_ skill: BensonSkill) {
        name = skill.name
        steps = skill.steps.map(Step.init)
        id = skill.id
    }

    public var isFull: Bool { steps.count >= SkillRecorder.maxSteps }

    public mutating func move(_ id: UUID, by offset: Int) {
        guard let from = steps.firstIndex(where: { $0.id == id }), steps.indices.contains(from + offset) else { return }
        steps.swapAt(from, from + offset)
    }

    /// For each row, the app its step belongs to (when Benson knows one) and the app the rows before it leave in front.
    private func places(browser: String, appName: (String) -> String) -> [(app: String?, front: String?)] {
        var out: [(app: String?, front: String?)] = []
        var front: String?
        /// "Open Slack" became "Open Discord": what was done in Slack after it belongs in Discord now.
        var instead: [String: String] = [:]
        for row in steps {
            var app = row.kind == row.savedKind ? row.saved?.app : nil
            if let was = app { app = instead[was.lowercased()] ?? was }
            out.append((app, front))
            switch row.kind {
            case .openApp:
                front = appName(row.text.trimmingCharacters(in: .whitespacesAndNewlines))
                if let old = row.savedKind == .openApp ? row.saved?.target : nil {
                    instead[old.lowercased()] = front.flatMap { $0.isEmpty || $0.caseInsensitiveCompare(old) == .orderedSame ? nil : $0 }
                }
            case .openSite: front = browser
            default: front = app ?? front
            }
        }
        return out
    }

    /// The app a row happens in when that is not the one the rows before it leave in front, so the list never hides it.
    public func elsewhere(browser: String, appName: (String) -> String = { $0 }) -> [UUID: String] {
        var out: [UUID: String] = [:]
        for (row, place) in zip(steps, places(browser: browser, appName: appName)) {
            guard let app = place.app, !app.isEmpty, !(place.front.map { Self.isSame(app, $0) } ?? false) else { continue }
            out[row.id] = app
        }
        return out
    }

    /// Pages open in the default browser, which may be another one by now.
    private static func isSame(_ a: String, _ b: String) -> Bool {
        a.caseInsensitiveCompare(b) == .orderedSame || (SafetyGate.isBrowserApp(a) && SafetyGate.isBrowserApp(b))
    }

    // MARK: - Saving

    /// The steps as the skill keeps them, or the first thing that has to be put right.
    public func built(
        browser: String, appName: (String) -> String = { $0 }, hasApp: (String) -> Bool = { _ in true }
    ) -> Result<[SemanticStep], Problem> {
        guard !steps.isEmpty else { return .failure(Problem(step: nil, text: "Add at least one step.")) }
        var out: [SemanticStep] = []
        let places = places(browser: browser, appName: appName)
        for (i, row) in steps.enumerated() {
            func wrong(_ text: String) -> Result<[SemanticStep], Problem> { .failure(Problem(step: row.id, text: "Step \(i + 1) \(text)")) }
            let words = row.text.trimmingCharacters(in: .whitespacesAndNewlines)
            let app = places[i].app ?? places[i].front

            if row.isAsSaved, var step = row.saved {
                step.app = places[i].app
                out.append(step)
                continue
            }
            if row.kind.hasText, words.isEmpty { return wrong("is empty. Fill it in or remove it.") }

            var action = ActionStep(op: "press")
            var context = SkillStepBuilder.Context(app: app)
            switch row.kind {
            case .openApp, .closeApp:
                let app = appName(words)
                guard hasApp(app) else {
                    return wrong("needs an app on this Mac: there is none called \u{201C}\(SkillText.short(words, 30))\u{201D}. For a site, choose \u{201C}\(Kind.openSite.title)\u{201D}.")
                }
                action = ActionStep(op: row.kind == .openApp ? "open_app" : "close_app", target: app)
            case .openSite:
                guard let url = Self.address(words) else { return wrong("needs a web address, such as chess.com.") }
                action = ActionStep(op: "open_url", url: url, layout: row.place.layout)
                context.siteWasAsked = true
            case .words:
                guard PrivacyRedactor.redactText(words) == words else { return wrong(Self.isPrivate) }
                guard words.count <= SkillText.longestWords else { return wrong("is too long. Split it into two steps.") }
                out.append(SemanticStep(op: "look", app: app, command: words))
                continue
            case .click, .doubleClick, .rightClick:
                action = ActionStep(op: row.kind == .click ? "press" : row.kind == .doubleClick ? "double_click" : "right_click", label: words)
                context.label = words
                // It may also be found by reading the screen.
                context.role = row.kind == .click ? "text" : nil
            case .type:
                action = ActionStep(op: "type_text", text: row.text)
                context.hadTextFocus = row.savedKind == .type ? row.saved?.needsFocus : nil
            case .fill:
                action = ActionStep(op: "ax_set_value", text: row.text, label: row.saved?.label)
                context.label = row.saved?.label
                context.near = row.saved?.near
            case .keys:
                guard let keys = Self.keys(words) else { return wrong("needs a key or a shortcut, such as Return or Command T.") }
                action = keys.count == 1 ? ActionStep(op: "key", key: keys[0]) : ActionStep(op: "hotkey", keys: keys)
            case .waitFor: action = ActionStep(op: "wait_for", text: words)
            case .goToWindow: action = ActionStep(op: "focus_window", target: words)
            case .goToTab: action = ActionStep(op: "switch_tab", target: words)
            case .closeTab: action = ActionStep(op: "close_tab", target: words)
            case .arrange: action = ActionStep(op: "arrange_window", layout: row.place.layout ?? "maximize")
            case .fixed: continue
            }
            guard case .step(let step) = SkillStepBuilder.build(action, context: context), step.op != "secret" else { return wrong(Self.isPrivate) }
            out.append(step)
        }
        return .success(out)
    }

    private static let isPrivate = "looks private, such as a password or a code, and those are never saved. Remove it."

    /// "chess.com" as a full address, nil when it is none.
    static func address(_ text: String) -> String? {
        guard !text.contains(where: \.isWhitespace) else { return nil }
        let full = text.contains("://") ? text : "https://\(text)"
        guard let parts = URLComponents(string: full), let scheme = parts.scheme?.lowercased(), ["http", "https"].contains(scheme),
              let host = parts.host, host == "localhost" || (host.contains(".") && !host.hasPrefix(".") && !host.hasSuffix(".")) else { return nil }
        return full
    }

    /// "Command Shift T", "cmd+t" or "⌘T" as the keys Benson presses: the held ones first, then the one key. Nil when it is no shortcut.
    static func keys(_ text: String) -> [String]? {
        let held: [String: String] = [
            "command": "cmd", "cmd": "cmd", "⌘": "cmd", "shift": "shift", "⇧": "shift", "option": "option", "opt": "option", "alt": "option",
            "⌥": "option", "control": "ctrl", "ctrl": "ctrl", "⌃": "ctrl"
        ]
        var spaced = text.lowercased()
        for symbol in ["⌘", "⇧", "⌥", "⌃"] { spaced = spaced.replacingOccurrences(of: symbol, with: " \(symbol) ") }
        for (said, key) in [("page up", "pageup"), ("page down", "pagedown"), ("up arrow", "up"), ("down arrow", "down"),
                            ("left arrow", "left"), ("right arrow", "right"), ("arrow up", "up"), ("arrow down", "down"),
                            ("arrow left", "left"), ("arrow right", "right"), ("space bar", "space")] {
            spaced = spaced.replacingOccurrences(of: said, with: key)
        }
        var parts: [String] = []
        for word in spaced.split(whereSeparator: \.isWhitespace).map(String.init) {
            guard word.count > 1 else { parts.append(word); continue }
            parts += word.split { $0 == "+" || $0 == "-" }.map(String.init)
            // "cmd++" and "cmd+-": the last sign is the key.
            if let last = word.last, "+-".contains(last) { parts.append(String(last)) }
        }
        var modifiers: [String] = []
        var key: String?
        for (i, part) in parts.enumerated() {
            if part == "key" || (i < parts.count - 1 && ["and", "plus", "+", "-"].contains(part)) { continue }
            if let modifier = held[part] {
                if !modifiers.contains(modifier) { modifiers.append(modifier) }
            } else {
                guard key == nil, InputInjector.keyCode(for: part) != nil else { return nil }
                key = part
            }
        }
        return key.map { modifiers + [$0] }
    }
}
