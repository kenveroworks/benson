import Foundation

/// Makes a skill out of what the user says it should do, without doing any of it.
///
/// The model turns the description into steps (`save_skill`); everything else happens here: each step gets the same form
/// as one Benson recorded while doing a task, and Benson itself says what was saved, so it never claims more than there is.
@MainActor
public enum SkillMaker {
    public enum Problem: Error, Equatable, Sendable {
        case unreadable
        case noSteps

        /// For the model, so that it sends the steps again.
        public var detail: String {
            switch self {
            case .unreadable: return "not saved: `arguments_json` must be a JSON array of steps, each like an entry of `actions`"
            case .noSteps: return "not saved: there are no steps. Ask what the skill should do."
            }
        }
    }

    public static let maxSteps = SkillRecorder.maxSteps

    // MARK: - From the model

    /// The steps the model wrote, as a skill repeats them. `old`: the steps of the skill that is being changed, which
    /// keep what Benson learned about them when it did them.
    static func steps(
        fromJSON json: String, keeping old: [SemanticStep] = [], said: [String] = [], browser: String,
        appName: (String) -> String = { $0 }
    ) -> Result<[SemanticStep], Problem> {
        guard let data = json.data(using: .utf8), let parsed = try? JSONSerialization.jsonObject(with: data, options: .fragmentsAllowed) else {
            return .failure(.unreadable)
        }
        let list: [Any]
        switch parsed {
        case let array as [Any]: list = array
        case let object as [String: Any]: list = (object["steps"] ?? object["actions"]) as? [Any] ?? [object]
        default: return .failure(.unreadable)
        }

        var steps: [SemanticStep] = []
        /// What is in front at this point of the skill, as far as its steps say.
        var front: String?
        for item in list.prefix(maxSteps) {
            guard var raw = item as? [String: Any], let op = (raw["op"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) else {
                return .failure(.unreadable)
            }
            if op == "look" {
                let words = (raw["text"] ?? raw["label"] ?? raw["target"]) as? String ?? ""
                guard !words.isEmpty, PrivacyRedactor.redactText(words) == words else { continue }
                steps.append(old.first { inWords($0) == words } ?? SemanticStep(op: "look", app: front, command: SkillText.short(words, SkillText.longestWords)))
                continue
            }
            raw["op"] = op
            guard let one = try? JSONSerialization.data(withJSONObject: raw), let action = try? JarvisPrompts.decodeActionStep(from: one),
                  action.op != "save_skill" else { return .failure(.unreadable) }

            var context = SkillStepBuilder.Context(app: front, command: said.joined(separator: " "))
            switch action.op {
            case "open_app":
                front = action.target.map(appName) ?? front
            case "open_url":
                front = browser
                context.siteWasAsked = isAsked(action.url ?? action.target, said: said)
            case "arrange_window":
                if let target = action.target, !target.isEmpty, !WindowArranger.Layout.isOnlyAPlace(target) {
                    front = DesktopCommand.isDesktopTarget(target) ? "Desktop" : appName(target)
                    context.app = front
                }
            case "press", "double_click", "right_click", "hover", "ax_set_value":
                context.label = action.label ?? action.target
                // Without a kind, it may also be found by reading the screen.
                context.role = action.role ?? (action.op == "press" ? "text" : nil)
            default: break
            }
            switch SkillStepBuilder.build(action, context: context) {
            case .step(var step):
                if step.op == "open_app" || step.op == "close_app", let target = step.target { step = step.with(target: appName(target)) }
                steps.append(old.first { isSame($0, step) } ?? step)
            case .look(let why):
                steps.append(old.first { $0.op == "look" && $0.note == why } ?? SemanticStep(op: "look", app: front, note: why))
            case .nothing: break
            }
        }
        steps = SkillRecorder.tidied(steps)
        return steps.isEmpty ? .failure(.noSteps) : .success(steps)
    }

    /// The same step apart from what only doing it can tell (its app, its row, how a switch was left).
    private static func isSame(_ a: SemanticStep, _ b: SemanticStep) -> Bool {
        func plain(_ s: String?) -> String { (s ?? "").lowercased() }
        return a.op == b.op && plain(a.target) == plain(b.target) && a.url == b.url && plain(a.label) == plain(b.label) && a.text == b.text
            && a.key == b.key && a.keys == b.keys && plain(a.layout) == plain(b.layout) && a.command == b.command && a.script == b.script
            && a.dy == b.dy && a.dx == b.dx && a.tool == b.tool && a.arguments == b.arguments
            && (a.op != "arrange_window" || plain(a.app) == plain(b.app))
    }

    /// The user named this site, or it is just a site's front page, which can carry nothing out.
    private static func isAsked(_ url: String?, said: [String]) -> Bool {
        guard let url, let host = SkillRunner.host(url) else { return false }
        let words = Set(said.flatMap(SkillText.words))
        if host.split(separator: ".").dropLast().contains(where: { $0 != "www" && words.contains(String($0)) }) { return true }
        guard let parts = URLComponents(string: url.contains("://") ? url : "https://\(url)") else { return false }
        return parts.query == nil && parts.fragment == nil && parts.path.count <= 1 && host.count <= 40
    }

    // MARK: - For the model

    /// A step that is not an action of its own, in words: one Benson looks at the screen for, or a built-in command.
    private static func inWords(_ step: SemanticStep) -> String? {
        switch step.op {
        case "look", "instant": return step.command ?? step.note ?? "look at the screen"
        case "secret": return "the user types something private"
        default: return nil
        }
    }

    /// A text in quotation marks, with what is special in it marked.
    static func json(_ text: String) -> String {
        guard let data = try? JSONSerialization.data(withJSONObject: text, options: [.fragmentsAllowed, .withoutEscapingSlashes]) else { return "\"\"" }
        return String(decoding: data, as: UTF8.self)
    }

    /// The steps in the form the model sends them, so that it can change them.
    static func json(_ steps: [SemanticStep]) -> String {
        let list = steps.map { step -> [String: Any] in
            if let words = inWords(step) { return ["op": "look", "text": words] }
            // `fill` is what a saved skill calls it; the model's action has another name.
            var out: [String: Any] = ["op": step.op == "fill" ? "ax_set_value" : step.op]
            out["target"] = step.op == "arrange_window" ? step.target ?? step.app : step.target
            out["url"] = step.url
            out["label"] = step.label
            out["role"] = step.role == "text" ? nil : step.role
            out["near"] = step.near
            out["text"] = step.text
            out["key"] = step.key
            out["keys"] = step.keys
            out["layout"] = step.layout
            out["dy"] = step.dy
            out["dx"] = step.dx
            out["command"] = step.command
            out["script"] = step.script
            out["server"] = step.server
            out["tool"] = step.tool
            out["arguments_json"] = step.arguments
            return out.compactMapValues { $0 }
        }
        guard let data = try? JSONSerialization.data(withJSONObject: list, options: [.sortedKeys, .withoutEscapingSlashes]) else { return "[]" }
        return String(decoding: data, as: UTF8.self)
    }

    /// Goes with what the user says while they talk about a skill.
    /// `namesOnly`: they have just shown how it is done. What an older skill does would only get mixed up with it.
    static func note(skills: [BensonSkill], name: String? = nil, namesOnly: Bool = false) -> String {
        var text = """
        SKILLS: the user is talking about a skill: steps Benson repeats later when its name is said. Telling you what it does or should do \
        ("you open X, then you...") is no order to do it now: run none of it. As soon as you know its name and steps, send one `save_skill`, \
        and again with all its steps after each change. If its name or steps are missing, or you can't tell what they mean, ask. Nothing is \
        saved without `save_skill`, so never say that it is. Leave `say` empty with it: Benson reads out what was saved. What has to be found, \
        picked or judged each time it runs ("the newest message", "that song from the film") is one `look` step that says what to do in full, \
        with what you know about it: never a guessed address, nor their words as a search. Pages open as tabs of one window; one that goes \
        beside another gets its own: `open_url` with `layout`. A plain request to do something now is done as usual.
        """
        if let name { text += "\nThe user gave the new skill's name: \"\(name)\"." }
        if skills.isEmpty {
            text += "\nSAVED SKILLS: none."
        } else if namesOnly {
            text += "\nNAMES OF THE SAVED SKILLS: \(skills.suffix(40).map { "\"\($0.name)\"" }.joined(separator: ", "))."
        } else {
            // The newest ones are the likeliest to be changed.
            let shown = skills.suffix(12).map { "\"\($0.name)\": \(SkillText.short(json($0.steps), 1_200))" }
            text += "\nSAVED SKILLS:\n" + shown.joined(separator: "\n")
        }
        return text
    }

    /// Whether the user said this name themselves, however it was written down ("morning set up").
    static func isNamed(_ name: String, in said: [String]) -> Bool {
        func letters(_ s: String) -> String { s.lowercased().filter { $0.isLetter || $0.isNumber } }
        let wanted = letters(name)
        return !wanted.isEmpty && said.contains { letters($0).contains(wanted) }
    }
}

extension SemanticStep {
    /// The same with another target. With another op it no longer says what a switch was set to.
    func with(op newOp: String? = nil, target newTarget: String? = nil) -> SemanticStep {
        SemanticStep(op: newOp ?? op, label: label, role: role, near: near, target: newTarget ?? target, url: url, text: text, key: key, keys: keys, expect: expect,
                     layout: layout, app: app, asked: asked, state: newOp == nil ? state : nil, dx: dx, dy: dy, command: command, script: script, server: server,
                     tool: tool, arguments: arguments, needsFocus: needsFocus, note: note)
    }
}
