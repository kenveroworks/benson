import Foundation

/// Local repair of small, unambiguous mistakes in an `execute_batch` call, so a cheap model's slip costs no
/// extra round trip. It only reshapes what the model wrote: wrong JSON types ("true" for true, "120" for 120,
/// a key string for a key list), a stray wrapper object around the plan, a lone action object where a list was
/// expected, an op name with a typo or the wrong case. It never adds an action, never fills a value the model did
/// not give, and never corrects a misspelling into a high-risk op (shell, AppleScript, page scripts).
///
/// Used only after the strict decode fails, except `correctedOp`, which also runs on decoded steps because
/// any string decodes as an op.
public enum ToolCallRepair {
    /// Every op the executor accepts: the schema's enum, and the other name of `draw`.
    public static let validOps: Set<String> = {
        var ops: Set<String> = ["annotate"]
        if let props = JarvisPrompts.executeBatchJSONSchema["properties"] as? [String: Any],
           let actions = props["actions"] as? [String: Any],
           let items = actions["items"] as? [String: Any],
           let itemProps = items["properties"] as? [String: Any],
           let op = itemProps["op"] as? [String: Any],
           let names = op["enum"] as? [String] {
            ops.formUnion(names)
        }
        return ops
    }()

    /// Ops a typo is never corrected into: the model must name them exactly.
    public static let exactOnlyOps: Set<String> = ["shell", "applescript", "cdp_eval"]

    // MARK: - Op names

    /// "openURL" / "Open-Url" / "open url" -> "open_url". Lowercased snake case.
    static func normalizedOpName(_ raw: String) -> String {
        var out = ""
        var previousWasLower = false
        for ch in raw.trimmingCharacters(in: .whitespacesAndNewlines) {
            if ch.isUppercase {
                if previousWasLower { out.append("_") }
                out.append(Character(ch.lowercased()))
                previousWasLower = false
            } else if ch == "-" || ch == " " || ch == "." {
                out.append("_")
                previousWasLower = false
            } else {
                out.append(ch)
                previousWasLower = ch.isLowercase || ch.isNumber
            }
        }
        while out.contains("__") { out = out.replacingOccurrences(of: "__", with: "_") }
        return out.trimmingCharacters(in: CharacterSet(charactersIn: "_"))
    }

    static func editDistance(_ a: String, _ b: String) -> Int {
        let a = Array(a), b = Array(b)
        if a.isEmpty { return b.count }
        if b.isEmpty { return a.count }
        var prev = Array(0...b.count)
        var cur = Array(repeating: 0, count: b.count + 1)
        for i in 1...a.count {
            cur[0] = i
            for j in 1...b.count {
                let cost = a[i - 1] == b[j - 1] ? 0 : 1
                cur[j] = min(prev[j] + 1, cur[j - 1] + 1, prev[j - 1] + cost)
            }
            swap(&prev, &cur)
        }
        return prev[b.count]
    }

    /// The one valid op `raw` is clearly a spelling of, or nil when `raw` is already valid or no single op is
    /// close enough. Case and separators are normalized first; then one edit is allowed for names up to five
    /// letters and two edits for longer ones, and the closest op must be unique.
    public static func correctedOp(_ raw: String) -> String? {
        if validOps.contains(raw) { return nil }
        let norm = normalizedOpName(raw)
        guard !norm.isEmpty else { return nil }
        if validOps.contains(norm) { return norm }
        guard norm.count >= 3 else { return nil }
        let allowed = norm.count <= 5 ? 1 : 2
        var best: (op: String, d: Int)? = nil
        var tie = false
        for op in validOps where !exactOnlyOps.contains(op) {
            let d = editDistance(norm, op)
            guard d <= allowed else { continue }
            if let b = best {
                if d < b.d { best = (op, d); tie = false } else if d == b.d { tie = true }
            } else {
                best = (op, d)
            }
        }
        guard let best, !tie else { return nil }
        return best.op
    }

    /// The step with its op and its fields corrected, or as Benson's own action when it is a script that only does what one
    /// of those does (`BuiltInAction`). Nil when the step stays as it is.
    public static func correctedStep(_ step: ActionStep) -> ActionStep? {
        let op = correctedOp(step.op), text = textWithoutOwnName(step.text, op: op ?? step.op)
        let named = op == nil && text == nil ? nil : step.retargeted(op: op ?? step.op, x: step.x, y: step.y, text: text)
        let meant = withFieldsAsMeant(named ?? step) ?? named
        return BuiltInAction.step(for: meant ?? step) ?? meant
    }

    /// "Where do things stand?type_text": a model that writes fast lets the name of its step run on into the words. They
    /// would be typed and sent like that. Nil when the text stays as it is.
    static func textWithoutOwnName(_ text: String?, op: String) -> String? {
        guard let text, op.contains("_"), text.hasSuffix(op) else { return nil }
        let words = text.dropLast(op.count)
        // On its own, or as a word of its own, it is meant.
        guard let last = words.last, !last.isWhitespace else { return nil }
        return String(words)
    }

    /// The model mixes up the fields that hold a script, a command or a name, although what it means is clear. It is put
    /// right before anything looks at the step, so what is checked and shown to the user is what runs. The same as `AsMeant`
    /// in `JarvisPrompts.cs`.
    private static func withFieldsAsMeant(_ step: ActionStep) -> ActionStep? {
        func words(_ field: String?) -> String? { field.flatMap { $0.contains { !$0.isWhitespace } ? $0 : nil } }
        switch step.op {
        case "shell" where words(step.command) == nil:
            return (words(step.script) ?? words(step.text)).map { step.holding(command: $0) }
        case "applescript" where words(step.script) == nil, "cdp_eval" where words(step.script) == nil:
            return (words(step.command) ?? words(step.text)).map { step.holding(script: $0) }
        case "ax_menu" where words(step.target) == nil:
            return [step.query, step.command, step.path, step.text, step.key].lazy.compactMap(words).first.map { step.holding(target: $0) }
        // It named the app, and the command stands in another field.
        case "ax_menu" where !MenuCommand.isWay(step.target ?? ""):
            return [step.query, step.command, step.path, step.text, step.label].lazy.compactMap(words).first(where: MenuCommand.isWay).map { step.holding(target: $0) }
        case "press" where words(step.target) == nil && words(step.label) == nil && step.id == nil && step.x == nil:
            if let key = words(step.key) { return ActionStep(op: "key", key: key, expect: step.expect) }
            return step.keys.flatMap { $0.isEmpty ? nil : ActionStep(op: "hotkey", keys: $0, expect: step.expect) }
        case "key" where words(step.key) == nil && step.keys?.isEmpty != false, "hotkey" where words(step.key) == nil && step.keys?.isEmpty != false:
            let keys = [step.text, step.target, step.label].lazy.compactMap { $0.flatMap(InputInjector.keys) }.first
            return keys.map { ActionStep(op: "hotkey", keys: $0, expect: step.expect) }
        // A site is no app, and its address would be taken for a path on this Mac.
        case "open_app" where step.target.map(isWebAddress) == true:
            return ActionStep(op: "open_url", url: step.target, expect: step.expect)
        // A line break alone is the key, for whatever has the keyboard.
        case "type_text" where ["\n", "\r\n", "\r"].contains(step.text) && words(step.target) == nil && words(step.label) == nil && step.id == nil && step.x == nil:
            return ActionStep(op: "key", key: "return", expect: step.expect)
        default: return nil
        }
    }

    /// "https://x.com" or "x.com/home". A name with a dot alone is left: "draw.io" is an app.
    private static func isWebAddress(_ target: String) -> Bool {
        let text = target.trimmingCharacters(in: .whitespaces), low = text.lowercased()
        guard !text.contains(where: \.isWhitespace) else { return false }
        if low.hasPrefix("https://") || low.hasPrefix("http://") { return true }
        guard let slash = text.firstIndex(of: "/"), !text.contains("://"), !text.contains("..") else { return false }
        let host = text[..<slash]
        return !host.lowercased().hasSuffix(".app") && NameMatcher.isAddress(String(host)) && host.allSatisfy { $0.isLetter || $0.isNumber || $0 == "." || $0 == "-" }
    }

    // MARK: - A step that only says or draws something

    static func isSaying(_ step: ActionStep) -> Bool { step.op == "say" }

    /// Models like to answer with a step, and then leave the field for it empty. What such a step says is the answer, and it
    /// is nothing to do on the screen. Alone and without words it stays, so that the model hears of it.
    static func withWhatItSays(_ plan: ModelPlanResponse) -> ModelPlanResponse {
        let others = plan.actions.filter { !isSaying($0) }
        guard others.count < plan.actions.count else { return plan }
        func words(_ text: String?) -> String { (text ?? "").trimmingCharacters(in: .whitespacesAndNewlines) }
        let said = words(plan.say).isEmpty ? plan.actions.filter(isSaying).map { words($0.text) }.filter { !$0.isEmpty }.joined(separator: " ") : plan.say ?? ""
        return said.isEmpty && others.isEmpty ? plan : plan.with(say: said, actions: others)
    }

    /// A shape, which is drawn together with the others of the reply. One that says neither where it goes nor what it is about
    /// stays a step, so that the model hears of it.
    static func isDrawing(_ step: ActionStep) -> Bool {
        guard step.op == "draw" || step.op == "annotate" else { return false }
        let shape = PlanAnnotation(step: step)
        return shape.hasPlace || shape.hasTarget
    }

    /// A drawing is one thing, however it is written. Shape by shape, each would be moved onto the words next to it and get
    /// an ink of its own. What a later step clears away is not drawn first.
    static func withWhatItDraws(_ plan: ModelPlanResponse) -> ModelPlanResponse {
        guard plan.actions.contains(where: isDrawing) else { return plan }
        let cleared = plan.actions.lastIndex { $0.op == "clear_drawings" }.map { plan.actions[$0...].filter(isDrawing) } ?? []
        let shapes = (cleared.isEmpty ? plan.actions.filter(isDrawing) : cleared).map(PlanAnnotation.init(step:))
        return plan.with(say: plan.say, actions: plan.actions.filter { !isDrawing($0) }, annotate: shapes + (plan.annotate ?? []))
    }

    /// The plan with every correctable op fixed, plus a repair note per fix.
    public static func correctingOps(in plan: ModelPlanResponse) -> (plan: ModelPlanResponse, repairs: [String]) {
        var repairs: [String] = []
        let fixed = plan.actions.map { step -> ActionStep in
            if let c = correctedStep(step) {
                repairs.append(c.op == step.op ? "\(c.op): its fields put right" : "op \(step.op.prefix(24)) -> \(c.op)")
                return c
            }
            return step
        }
        guard !repairs.isEmpty else { return (plan, []) }
        return (plan.with(say: plan.say, actions: fixed), repairs)
    }

    // MARK: - JSON shape and types

    private static let planKeys: Set<String> = [
        "actions", "done", "say", "ignore", "annotate", "need_screenshot",
        "sleep_listening", "more_steps", "tells_how", "expect"
    ]
    private static let wrapperKeys: [String] = [
        "execute_batch", "arguments", "parameters", "input", "args", "plan", "tool_input", "function", "params"
    ]
    private static let planBoolKeys: Set<String> = ["ignore", "sleep_listening", "done", "more_steps", "tells_how", "need_screenshot"]
    private static let planStringKeys: Set<String> = ["say", "plan", "expect"]

    private static let actionDoubleKeys: Set<String> = ["x", "y", "end_x", "end_y", "width", "height"]
    /// Integer fields where rounding a fractional value cannot change what is targeted.
    private static let actionRoundableIntKeys: Set<String> = ["dx", "dy", "ms", "timeout_ms", "delay_s", "seconds"]
    /// Integer fields that name something: only whole numbers are accepted.
    private static let actionExactIntKeys: Set<String> = ["id", "ax_id"]
    private static let actionBoolKeys: Set<String> = ["persist"]
    private static let actionStringKeys: Set<String> = [
        "text", "key", "target", "url", "query", "script", "command", "label", "condition", "then_command",
        "kind", "color", "asked_color", "target_text", "end_target_text", "role", "near", "expect", "path", "at"
    ]
    private static let opAliasKeys: [String] = ["action", "type", "name", "tool", "operation"]

    private static let annotationDoubleKeys: Set<String> = ["x", "y", "end_x", "end_y", "width", "height"]
    private static let annotationStringKeys: Set<String> = ["kind", "label", "color", "target_text", "end_target_text"]

    private static func isBool(_ v: Any) -> Bool {
        guard let n = v as? NSNumber else { return false }
        return CFGetTypeID(n) == CFBooleanGetTypeID()
    }

    private static func parseJSONText(_ s: String) -> Any? {
        let t = s.trimmingCharacters(in: .whitespacesAndNewlines)
        guard let first = t.first, first == "{" || first == "[" else { return nil }
        return try? JSONSerialization.jsonObject(with: Data(t.utf8), options: [.fragmentsAllowed])
    }

    private static func asBool(_ v: Any) -> Bool? {
        if isBool(v) { return (v as? NSNumber)?.boolValue }
        if let n = v as? NSNumber {
            if n.doubleValue == 0 { return false }
            if n.doubleValue == 1 { return true }
            return nil
        }
        if let s = v as? String {
            switch s.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() {
            case "true", "yes", "1": return true
            case "false", "no", "0", "": return false
            default: return nil
            }
        }
        return nil
    }

    private static func asDouble(_ v: Any) -> Double? {
        if isBool(v) { return nil }
        if let n = v as? NSNumber { return n.doubleValue }
        if let s = v as? String {
            let t = s.trimmingCharacters(in: .whitespacesAndNewlines)
            if let d = Double(t), d.isFinite { return d }
        }
        return nil
    }

    private static func fixBool(_ dict: inout [String: Any], key: String, repairs: inout [String]) {
        guard let v = dict[key], !(v is NSNull), !isBool(v) else {
            if dict[key] is NSNull { dict.removeValue(forKey: key) }
            return
        }
        if let b = asBool(v) {
            dict[key] = b
            repairs.append("\(key) as boolean")
        }
    }

    private static func fixString(_ dict: inout [String: Any], key: String, repairs: inout [String]) {
        guard let v = dict[key] else { return }
        if v is NSNull { dict.removeValue(forKey: key); return }
        if v is String { return }
        if let n = v as? NSNumber, !isBool(n) {
            let d = n.doubleValue
            dict[key] = (d.rounded() == d && abs(d) < 1e15) ? String(Int64(d)) : n.stringValue
            repairs.append("\(key) as text")
        }
    }

    private static func fixDouble(_ dict: inout [String: Any], key: String, repairs: inout [String]) {
        guard let v = dict[key] else { return }
        if v is NSNull { dict.removeValue(forKey: key); return }
        if let n = v as? NSNumber, !isBool(n) { return }
        if let d = asDouble(v) {
            dict[key] = d
            repairs.append("\(key) as number")
        }
    }

    private static func fixInt(_ dict: inout [String: Any], key: String, roundable: Bool, repairs: inout [String]) {
        guard let v = dict[key] else { return }
        if v is NSNull { dict.removeValue(forKey: key); return }
        if let n = v as? NSNumber, !isBool(n), !CFNumberIsFloatType(n) { return }
        guard let d = asDouble(v) else { return }
        let isWhole = d.rounded() == d
        guard isWhole || roundable, abs(d) < 1e12 else { return }
        dict[key] = Int(d.rounded())
        repairs.append("\(key) as integer")
    }

    /// Repairs one action object. Returns the object unchanged (and no repairs) when nothing applied.
    static func repairAction(_ input: [String: Any], repairs: inout [String]) -> [String: Any] {
        var a = input
        if a["op"] == nil || a["op"] is NSNull {
            for alias in opAliasKeys {
                guard let s = a[alias] as? String else { continue }
                let norm = normalizedOpName(s)
                if validOps.contains(s) || validOps.contains(norm) {
                    a["op"] = validOps.contains(s) ? s : norm
                    a.removeValue(forKey: alias)
                    repairs.append("op from \(alias)")
                    break
                }
            }
        }
        if let op = a["op"] as? String, let fixed = correctedOp(op) {
            a["op"] = fixed
            repairs.append("op \(op.prefix(24)) -> \(fixed)")
        }
        // Computer-use style coordinates when x and y are absent.
        if a["x"] == nil && a["y"] == nil {
            for key in ["coordinate", "coordinates", "point", "position"] {
                if let arr = a[key] as? [Any], arr.count == 2, let x = asDouble(arr[0]), let y = asDouble(arr[1]) {
                    a["x"] = x; a["y"] = y; a.removeValue(forKey: key)
                    repairs.append("x,y from \(key)")
                    break
                }
                if let pt = a[key] as? [String: Any], let xv = pt["x"], let yv = pt["y"],
                   let x = asDouble(xv), let y = asDouble(yv) {
                    a["x"] = x; a["y"] = y; a.removeValue(forKey: key)
                    repairs.append("x,y from \(key)")
                    break
                }
            }
        }
        for key in actionDoubleKeys { fixDouble(&a, key: key, repairs: &repairs) }
        for key in actionRoundableIntKeys { fixInt(&a, key: key, roundable: true, repairs: &repairs) }
        for key in actionExactIntKeys { fixInt(&a, key: key, roundable: false, repairs: &repairs) }
        for key in actionBoolKeys { fixBool(&a, key: key, repairs: &repairs) }
        for key in actionStringKeys { fixString(&a, key: key, repairs: &repairs) }
        if let v = a["keys"] {
            if v is NSNull {
                a.removeValue(forKey: "keys")
            } else if let s = v as? String {
                let parts = s.split(whereSeparator: { $0 == "+" || $0 == "," })
                    .map { $0.trimmingCharacters(in: .whitespaces) }
                    .filter { !$0.isEmpty }
                if !parts.isEmpty {
                    a["keys"] = parts
                    repairs.append("keys as list")
                }
            } else if let arr = v as? [Any], arr.contains(where: { !($0 is String) }) {
                let strings = arr.compactMap { item -> String? in
                    if let s = item as? String { return s }
                    if let n = item as? NSNumber, !isBool(n) { return n.stringValue }
                    return nil
                }
                if strings.count == arr.count {
                    a["keys"] = strings
                    repairs.append("keys as text")
                }
            }
        }
        if let steps = a["steps"] as? [Any] {
            a["steps"] = steps.map { item -> Any in
                guard var s = item as? [String: Any] else { return item }
                for key in ["x", "y", "width", "height"] { fixDouble(&s, key: key, repairs: &repairs) }
                fixString(&s, key: "label", repairs: &repairs)
                return s
            }
        }
        return a
    }

    static func repairAnnotation(_ input: [String: Any], repairs: inout [String]) -> [String: Any] {
        var a = input
        for key in annotationDoubleKeys { fixDouble(&a, key: key, repairs: &repairs) }
        for key in annotationStringKeys { fixString(&a, key: key, repairs: &repairs) }
        fixBool(&a, key: "persist", repairs: &repairs)
        fixInt(&a, key: "ax_id", roundable: false, repairs: &repairs)
        return a
    }

    /// Finds the plan object inside a stray wrapper (`{"execute_batch": {...}}`, `{"name": ..., "arguments": "..."}`,
    /// a one-element array, or JSON encoded twice). Follows only known wrapper keys, at most three levels deep.
    static func unwrapPlan(_ value: Any, depth: Int = 0, repairs: inout [String]) -> [String: Any]? {
        guard depth <= 3 else { return nil }
        if let s = value as? String, let parsed = parseJSONText(s) {
            repairs.append("decoded JSON text")
            return unwrapPlan(parsed, depth: depth + 1, repairs: &repairs)
        }
        if let arr = value as? [Any], arr.count == 1 {
            repairs.append("unwrapped list")
            return unwrapPlan(arr[0], depth: depth + 1, repairs: &repairs)
        }
        guard let dict = value as? [String: Any] else { return nil }
        if !planKeys.isDisjoint(with: dict.keys) { return dict }
        for key in wrapperKeys {
            guard let inner = dict[key] else { continue }
            if let found = unwrapPlan(inner, depth: depth + 1, repairs: &repairs) {
                repairs.append("unwrapped \(key)")
                return found
            }
        }
        return nil
    }

    static func repairPlanObject(_ root: Any, repairs: inout [String]) -> [String: Any]? {
        guard var plan = unwrapPlan(root, repairs: &repairs) else { return nil }
        for key in planBoolKeys { fixBool(&plan, key: key, repairs: &repairs) }
        for key in planStringKeys { fixString(&plan, key: key, repairs: &repairs) }
        for listKey in ["actions", "annotate"] {
            guard var v = plan[listKey] else { continue }
            if v is NSNull {
                plan.removeValue(forKey: listKey)
                continue
            }
            if let s = v as? String {
                if let parsed = parseJSONText(s) {
                    v = parsed
                    repairs.append("\(listKey) from JSON text")
                } else if s.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                    plan.removeValue(forKey: listKey)
                    repairs.append("empty \(listKey)")
                    continue
                }
            }
            if let one = v as? [String: Any] {
                v = [one]
                repairs.append("\(listKey) as list")
            }
            if let arr = v as? [Any] {
                plan[listKey] = arr.map { item -> Any in
                    guard let obj = item as? [String: Any] else { return item }
                    return listKey == "actions"
                        ? repairAction(obj, repairs: &repairs)
                        : repairAnnotation(obj, repairs: &repairs)
                }
            }
        }
        return plan
    }

    /// True when the JSON object has none of the plan's fields at its top level (a wrapper or another shape).
    public static func lacksTopLevelPlanFields(_ data: Data) -> Bool {
        guard let dict = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else { return false }
        return planKeys.isDisjoint(with: dict.keys)
    }

    /// Plan JSON after repair, with the repairs made, or nil when it is not JSON or nothing could be done.
    public static func repairedPlanData(_ data: Data) -> (data: Data, repairs: [String])? {
        guard let root = try? JSONSerialization.jsonObject(with: data, options: [.fragmentsAllowed]) else { return nil }
        var repairs: [String] = []
        guard let plan = repairPlanObject(root, repairs: &repairs), !repairs.isEmpty,
              let out = try? JSONSerialization.data(withJSONObject: plan) else { return nil }
        return (out, dedupe(repairs))
    }

    /// Action JSON after repair, or nil when nothing could be done.
    public static func repairedActionData(_ data: Data) -> (data: Data, repairs: [String])? {
        guard let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else { return nil }
        var repairs: [String] = []
        let fixed = repairAction(obj, repairs: &repairs)
        guard !repairs.isEmpty, let out = try? JSONSerialization.data(withJSONObject: fixed) else { return nil }
        return (out, dedupe(repairs))
    }

    static func dedupe(_ repairs: [String]) -> [String] {
        var seen = Set<String>()
        return repairs.filter { seen.insert($0).inserted }
    }
}

extension ModelPlanResponse {
    func with(say: String?, actions: [ActionStep], annotate: [PlanAnnotation]? = nil) -> ModelPlanResponse {
        ModelPlanResponse(
            say: say, annotate: annotate ?? self.annotate, actions: actions, done: done, need_screenshot: need_screenshot, ignore: ignore,
            sleep_listening: sleep_listening, outline: outline, tells_how: tells_how, expect: expect
        )
    }
}

extension PlanAnnotation {
    /// The shape that a step draws.
    init(step: ActionStep) {
        self.init(
            kind: step.kind.flatMap { $0.isEmpty ? nil : $0 } ?? "circle", x: step.x, y: step.y, end_x: step.end_x, end_y: step.end_y,
            width: step.width, height: step.height, label: step.label ?? step.text, color: step.asked_color ?? step.color, persist: step.persist,
            ax_id: step.ax_id ?? step.id, target_text: step.target_text ?? step.target, end_target_text: step.end_target_text
        )
    }
}

extension ActionStep {
    /// The step with these words in the field they belong to, and in no other.
    func holding(target: String? = nil, script: String? = nil, command: String? = nil) -> ActionStep {
        ActionStep(
            op: op, id: id, x: x, y: y, keys: keys, target: target ?? self.target, url: url, script: script, command: command, label: label, role: role, near: near, expect: expect,
            timeout_ms: timeout_ms
        )
    }
}
