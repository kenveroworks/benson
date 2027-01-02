import CoreGraphics
import Foundation

/// An app as the notes name it.
struct ShownApp: Equatable, Sendable {
    var pid: pid_t
    var name: String
    var bundleID = ""
}

/// What is on the screen where the mouse went down.
struct ShownHit: Equatable, Sendable {
    var app: ShownApp
    var role: String
    var title: String
    /// Only a window, a group or the page itself: nothing one would press.
    var isContainer = false

    var hasName: Bool { !title.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && title != "(unlabeled)" }
}

/// The text field that has the keyboard.
struct ShownField: Equatable, Sendable {
    var value: String
    var label: String
}

/// The controls and plain texts of the window in front.
struct ShownControls: Sendable {
    var pid: pid_t
    var elements: [AXNodeSnapshot]
    var anchors: [AXNodeSnapshot] = []
    var popups: [OpenPopup] = []
    var popupIDs: Set<Int> = []
}

/// The screen as Benson reads it while the user shows it a task. The app that is asked may be slow, so nothing here runs on
/// the main thread.
protocol ShownScreen: Sendable {
    func front() async -> ShownApp?
    func at(_ point: CGPoint) async -> ShownHit?
    func isBenson(_ pid: pid_t) -> Bool
    /// An app or a site that Benson does not look at, or one that belongs to the security of the Mac.
    func isHidden(_ app: ShownApp) async -> Bool
    /// The keyboard is in a password field.
    func isPrivateField() async -> Bool
    func field() async -> ShownField?
    /// What stands in the address bar of a browser while the keyboard is in it.
    func addressBar(_ app: ShownApp) async -> String?
    func window(_ app: ShownApp) async -> String
    /// The address of the page in front. Nil when this is no browser.
    func address(_ app: ShownApp) async -> String?
    func controls() async -> ShownControls?
    /// The words on the screen at this point, for an app that does not name what it draws. Nil when there are none.
    func words(at point: CGPoint) async -> String?
}

/// One line of the notes: something the user did, or said meanwhile.
struct ShownLine: Equatable, Sendable {
    var app = ""
    var window = ""
    var page = ""
    /// What was done, as a skill repeats it. Nil for a remark.
    var step: SemanticStep?
    /// So often in a row.
    var times = 1
    var said: String?
    /// What the step alone does not tell: that the end of a text may be missing, what was pasted.
    var note: String?
}

/// The notes of a task that the user shows Benson: each thing they do in one line, with the name of what they pressed and the
/// app and page it was in. There is no video and no picture in them, no key by itself and nothing from a password field: a text
/// is read out of its field once it has been typed. The notes stay in memory until the user has seen them.
///
/// It is told what happens in the order it happens, one thing after the other, and reads the screen in between.
@MainActor
final class ShownTask {
    static let mostLines = 200
    /// After the last key a field has what was typed.
    static let readAfterMs = 60
    /// While somebody types on and on, the field is read now and then: Return may empty it before the next reading.
    static let readEveryMs = 400
    /// What a press brings up has mostly come by then.
    static let lookAfterMs = 300
    /// So long a page may take to show its address.
    static let addressWaitMs = 5_000
    private static let doublePressMs = 500
    private static let sameSpot: CGFloat = 6
    nonisolated private static let longestFill = 200

    private(set) var lines: [ShownLine] = []

    /// The user is typing: what the field held before, and what has been read of it since.
    private struct Typing {
        var before: ShownField?
        var read: ShownField?
        var address: String?
        var readAt = Int.min / 2
        var isPrivate = false
        var isHidden = false
        var app: ShownApp?
    }

    private let screen: any ShownScreen
    private let now: () -> Int
    private var typing: Typing?
    private var lastMoveAt = 0
    private var hasLooked = false
    private var front: ShownApp?
    private var window = "", page = ""
    private var isHidden = false
    private var controls: ShownControls?
    private var field: ShownField?
    private var lastPress: (at: CGPoint, time: Int, line: Int)?
    /// A line whose address is not known yet: the page is still coming.
    private var asked: (line: Int, before: String, until: Int)?
    /// A line that pasted something, and what the field held before.
    private var pasted: (line: Int, before: String)?
    private var start = (app: "", window: "", page: "")

    init(screen: any ShownScreen, now: @escaping () -> Int) {
        self.screen = screen
        self.now = now
    }

    var count: Int { lines.count(where: { $0.step != nil }) }
    var isFull: Bool { lines.count >= Self.mostLines }

    // MARK: - What comes in

    /// How long nothing has to be looked at. Nil when there is nothing to look at until something happens.
    var nextLookIn: Int? {
        let at = now()
        if let typing {
            return typing.readAt >= lastMoveAt ? nil : max(0, min(lastMoveAt + Self.readAfterMs, typing.readAt + Self.readEveryMs) - at)
        }
        if !hasLooked { return max(0, lastMoveAt + Self.lookAfterMs - at) }
        return asked == nil ? nil : Self.lookAfterMs
    }

    /// Nothing has happened for as long as `nextLookIn` said.
    func look() async {
        if typing != nil { await readTyped() } else { await lookAround() }
    }

    /// The user begins: where they are now.
    func begin() async {
        lastMoveAt = now()
        await lookAround()
        start = isHidden ? ("", "", "") : (front?.name ?? "", window, page)
    }

    func say(_ words: String) {
        let said = PrivacyRedactor.redactText(words.trimmingCharacters(in: .whitespacesAndNewlines))
        if !said.isEmpty { add(ShownLine(said: SkillText.short(said, SkillText.longestWords))) }
    }

    func take(_ move: HandMove) async {
        if move.kind == .typed {
            if typing == nil { typing = Typing(before: hasLooked ? field : nil) }
            lastMoveAt = move.time
            return
        }
        await endTyping()
        switch move.kind {
        case .press, .rightPress: await press(move)
        case .drag: await drag(move)
        case .keys: if !move.keys.isEmpty { press(move.keys) }
        case .scroll: scroll(move.turns)
        case .typed: break
        }
        lastMoveAt = move.time
        hasLooked = false
    }

    /// The user is done: what was typed last still counts.
    func end() async {
        await endTyping()
        if asked != nil { await lookAround() }
        (asked, pasted, controls, field) = (nil, nil, nil, nil)
    }

    // MARK: - The mouse

    private func press(_ move: HandMove) async {
        let hit = await screen.at(move.at)
        if let hit, screen.isBenson(hit.app.pid) { return }
        let isPressHidden = if let hit { await screen.isHidden(hit.app) } else { isHidden }
        if isPressHidden { return addHidden() }
        let isRight = move.kind == .rightPress
        if !isRight, let last = lastPress, move.time - last.time <= Self.doublePressMs, Self.distance(move.at, last.at) <= Self.sameSpot,
           last.line == lines.count - 1, let once = lines[last.line].step {
            // The third press of three marks a paragraph: nothing more to note.
            if once.op == "press" { lines[last.line].step = once.with(op: "double_click") }
            lastPress = (last.at, move.time, last.line)
            return
        }
        let app = hit?.app.name ?? front?.name ?? ""
        let (step, note) = await stepAt(isRight ? "right_click" : "press", move.at, hit, app)
        // In a window that was behind, it is that app from now on.
        let isElsewhere = hit.flatMap { hit in front.map { $0.pid != hit.app.pid } } ?? false
        add(ShownLine(app: app, window: isElsewhere ? "" : window, page: isElsewhere ? "" : page, step: step, note: note))
        lastPress = isRight ? nil : (move.at, move.time, lines.count - 1)
    }

    private func stepAt(_ op: String, _ at: CGPoint, _ hit: ShownHit?, _ app: String) async -> (SemanticStep, String?) {
        var note: String?
        var context = SkillStepBuilder.Context(app: app)
        let list = controls.flatMap { list in hit.map { $0.app.pid == list.pid } ?? true ? list : nil }
        let node = list.flatMap { PressTargetPolicy.listedControl(at: at, in: $0.elements, popups: $0.popups, inPopup: $0.popupIDs) }
        var isNamed = false
        // A page that has gone on already leaves nothing there: then it is what was there before the press.
        if let hit, !hit.isContainer, hit.hasName {
            isNamed = true
            context.label = hit.title.trimmingCharacters(in: .whitespacesAndNewlines)
            context.role = hit.role.isEmpty ? node?.role : hit.role
        } else if let node, !node.title.isEmpty, node.title != "(unlabeled)" {
            isNamed = true
            context.label = node.title
            context.role = node.role
        }
        if isNamed {
            if let list, case .several = SkillTargetFinder.find(SkillTarget(label: context.label, role: context.role), in: list.elements, anchors: list.anchors) {
                let near = node.flatMap { SkillTargetFinder.neighbour(of: $0, in: list.elements, anchors: list.anchors) }
                context.near = near
                context.ambiguous = near == nil
                note = node.flatMap { Self.row($0, list.elements + list.anchors) }
            }
        } else if let hit, !hit.isContainer, SkillStepBuilder.isField(hit.role) {
            context.role = hit.role
        } else if let words = await screen.words(at: at), !words.isEmpty {
            // Apps that draw their own buttons name nothing: the words on the button are then its name, as in a skill's replay.
            context.label = words
            context.role = "text"
        }
        return (Self.built(ActionStep(op: op), context), note)
    }

    /// What stands beside one of several buttons of the same name: which order, whose message.
    private static func row(_ node: AXNodeSnapshot, _ elements: [AXNodeSnapshot]) -> String? {
        func plain(_ text: String) -> String { text.trimmingCharacters(in: .whitespacesAndNewlines) }
        let own = plain(node.title)
        var beside: [String] = []
        let inRow = elements.filter { n in
            (1...80).contains(n.title.count) && n.w > 0 && n.h > 0 && Double(n.h) <= Double(node.h) * 2.5 && plain(n.title) != own
                && n.title != "(unlabeled)" && abs(n.center.y - node.center.y) <= CGFloat(node.h) / 2
        }
        for text in inRow.sorted(by: { $0.x < $1.x }).map({ PrivacyRedactor.redactText(plain($0.title)) }) where !beside.contains(text) {
            beside.append(text)
        }
        return beside.isEmpty ? nil : "in the row " + beside.prefix(6).map { quoted($0, "") }.joined(separator: ", ")
    }

    private static func built(_ action: ActionStep, _ context: SkillStepBuilder.Context) -> SemanticStep {
        switch SkillStepBuilder.build(action, context: context) {
        case .step(let step): step
        case .look(let why): SemanticStep(op: "look", app: context.app, note: why)
        case .nothing: SemanticStep(op: "look", app: context.app, note: "it has no name")
        }
    }

    private func drag(_ move: HandMove) async {
        guard let from = lastPress, from.line == lines.count - 1, Self.distance(from.at, move.at) <= Self.sameSpot else { return }
        lastPress = nil
        let begun = lines[from.line]
        let end = await screen.at(move.to)
        if let end, await screen.isHidden(end.app) { return }
        let what = begun.step?.label
        let place = end.flatMap { !$0.isContainer && $0.hasName ? $0.title.trimmingCharacters(in: .whitespacesAndNewlines) : nil }
        let isText = end.map { end in
            (SkillStepBuilder.isField(end.role) || Self.textRoles.contains(TargetResolver.normalizedRole(end.role)))
                && (place == nil || place == what || begun.step?.role == end.role)
        } ?? false
        let words = isText
            ? "select text in \(Self.quoted(what ?? place, "the page"))"
            : "drag \(Self.quoted(what, "something")) to \(Self.quoted(place, end.map { $0.app.name.isEmpty ? "another place" : "an empty place in \($0.app.name)" } ?? "another place"))"
        lines[from.line].step = SemanticStep(op: "look", app: begun.app, command: PrivacyRedactor.redactText(words))
    }

    private static let textRoles: Set<String> = ["document", "text", "statictext", "paragraph"]

    private static func quoted(_ name: String?, _ without: String) -> String {
        guard let name, !name.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return without }
        return "\u{201C}\(SkillText.short(name, 60))\u{201D}"
    }

    private static func distance(_ a: CGPoint, _ b: CGPoint) -> CGFloat { hypot(a.x - b.x, a.y - b.y) }

    private func scroll(_ turns: Int) {
        guard !isHidden, turns != 0 else { return }
        if let before = lines.last?.step, before.op == "scroll", (before.dy ?? 0).signum() == turns.signum() {
            lines[lines.count - 1].step?.dy = min(30, max(-30, (before.dy ?? 0) + turns))
        } else {
            add(here(SemanticStep(op: "scroll", app: front?.name, dy: min(30, max(-30, turns)))))
        }
    }

    // MARK: - The keyboard

    private static let pastes: Set<[String]> = [["cmd", "v"], ["cmd", "shift", "v"], ["cmd", "alt", "shift", "v"], ["ctrl", "v"]]

    private func press(_ keys: [String]) {
        // Return in the address bar is part of going there.
        if asked != nil, keys == ["enter"] { return }
        if let given = asked, keys == ["escape"] {
            lines.remove(at: given.line)
            asked = nil
            return
        }
        if isHidden { return addHidden() }
        let action = keys.count == 1 ? ActionStep(op: "key", key: keys[0]) : ActionStep(op: "hotkey", keys: keys)
        let step = Self.built(action, SkillStepBuilder.Context(app: front?.name))
        if let before = lines.last?.step, before.op == step.op, before.key == step.key, (before.keys ?? []) == (step.keys ?? []) {
            lines[lines.count - 1].times += 1
            return
        }
        add(here(step))
        if Self.pastes.contains(keys) { pasted = (lines.count - 1, hasLooked ? field?.value ?? "" : "") }
    }

    private func readTyped() async {
        guard var typing else { return }
        let at = now()
        let app = await screen.front()
        typing.app = app
        defer {
            typing.readAt = at
            self.typing = typing
        }
        guard let app, !screen.isBenson(app.pid), !typing.isPrivate, !typing.isHidden else { return }
        if await screen.isHidden(app) {
            typing.isHidden = true
        } else if await screen.isPrivateField() {
            (typing.isPrivate, typing.read, typing.address) = (true, nil, nil)
        } else if let bar = await screen.addressBar(app) {
            (typing.address, typing.read) = (bar, nil)
        } else if let field = await screen.field() {
            (typing.read, typing.address) = (field, nil)
        }
    }

    /// The user has gone on to something else: what they typed is one line.
    private func endTyping() async {
        guard var typing else { return }
        var isWhole = typing.readAt >= lastMoveAt + Self.readAfterMs / 2
        if !isWhole {
            // Too fast for the last reading. Whatever ended it may have emptied the field already: only a longer text counts.
            let (read, address) = (typing.read, typing.address)
            await readTyped()
            typing = self.typing ?? typing
            let old = read?.value ?? address, fresh = typing.read?.value ?? typing.address
            isWhole = if let fresh, !fresh.isEmpty { old.map { fresh.count > $0.count && fresh.hasPrefix(Self.withoutLastLines($0)) } ?? true } else { false }
            if !isWhole, old != nil, !typing.isPrivate, !typing.isHidden { (typing.read, typing.address) = (read, address) }
        }
        self.typing = nil
        let front = typing.app ?? front
        if let front, screen.isBenson(front.pid) { return }
        if typing.isHidden || (typing.app == nil && isHidden) { return addHidden() }
        let app = front?.name
        let note = isWhole ? nil : "the last letters may be missing"
        if typing.isPrivate { return add(here(SemanticStep(op: "secret", app: app))) }
        if let typed = typing.address, !typed.isEmpty {
            var line = here(Self.going(typed.trimmingCharacters(in: .whitespacesAndNewlines), app))
            line.note = note
            add(line)
            asked = (lines.count - 1, page, now() + Self.addressWaitMs)
            return
        }
        // The press that chose the field may know its name when the field itself does not.
        let pressed = lines.last?.step.flatMap { SkillStepBuilder.isField($0.role) ? $0.label : nil }
        guard let field = typing.read else {
            let why = pressed == nil ? "it typed something that Benson can't read there" : "it typed something in \(Self.quoted(pressed, "a field")) that Benson can't read"
            return add(here(SemanticStep(op: "look", app: app, note: why)))
        }
        let own = field.label.trimmingCharacters(in: .whitespacesAndNewlines)
        let label = own.isEmpty ? pressed ?? "" : own
        let (text, isAll) = Self.written(before: typing.before, after: field)
        if text.isEmpty {
            if field.value.allSatisfy(\.isWhitespace), typing.before?.value.isEmpty == false {
                add(here(SemanticStep(op: "look", app: app, command: "empty \(Self.quoted(label, "the text box"))")))
            }
            return
        }
        let action = isAll && !label.isEmpty ? ActionStep(op: "ax_set_value", text: text, label: label) : ActionStep(op: "type_text", text: text)
        var line = here(Self.built(action, SkillStepBuilder.Context(label: label.isEmpty ? nil : label, role: "field", app: app, hadTextFocus: true)))
        line.note = note
        add(line)
    }

    nonisolated private static func withoutLastLines(_ text: String) -> String {
        var text = text[...]
        while text.last?.isNewline == true { text.removeLast() }
        return String(text)
    }

    /// What was typed into a field, and whether that is all it holds now.
    nonisolated static func written(before: ShownField?, after: ShownField) -> (text: String, isAll: Bool) {
        func plain(_ s: String) -> String { s.replacingOccurrences(of: "\r\n", with: "\n") }
        let text = plain(after.value), body = withoutLastLines(text)
        let isShort = text.count <= longestFill && !body.contains("\n")
        let newlines = CharacterSet(charactersIn: "\n")
        if before == nil, !isShort {
            // Nobody knows what stood in this long text before. The line at its end is the likeliest.
            return ((body.split(separator: "\n", omittingEmptySubsequences: false).last.map(String.init) ?? "").trimmingCharacters(in: .whitespacesAndNewlines), false)
        }
        let old = before.map { $0.label == after.label ? plain($0.value) : "" } ?? ""
        if old.allSatisfy(\.isWhitespace) { return (text.trimmingCharacters(in: newlines), isShort) }
        let a = Array(old), b = Array(text)
        let most = min(a.count, b.count)
        var start = 0
        while start < most, a[start] == b[start] { start += 1 }
        var end = 0
        while end < most - start, a[a.count - 1 - end] == b[b.count - 1 - end] { end += 1 }
        // Nearly all of a short value is new: it was written over.
        if text.count <= longestFill, !text.contains("\n"), start + end < a.count { return (text.trimmingCharacters(in: .whitespacesAndNewlines), true) }
        return (String(b[start..<(b.count - end)]).trimmingCharacters(in: newlines), false)
    }

    private static func going(_ typed: String, _ app: String?) -> SemanticStep {
        let isAddress = !typed.contains(where: \.isWhitespace) && (typed.contains(".") || typed.contains("://") || typed.hasPrefix("localhost"))
        return isAddress ? built(ActionStep(op: "open_url", url: typed), SkillStepBuilder.Context(app: app, siteWasAsked: true))
            : SemanticStep(op: "look", app: app, command: "search the web for \(quoted(PrivacyRedactor.redactText(typed), "something"))")
    }

    // MARK: - Looking around

    private func lookAround() async {
        hasLooked = true
        guard let front = await screen.front(), !screen.isBenson(front.pid) else { return }
        let isNew = self.front.map { $0.pid != front.pid } ?? false
        self.front = front
        isHidden = await screen.isHidden(front)
        (controls, field) = (nil, nil)
        if isHidden {
            (window, page, asked, pasted) = ("", "", nil, nil)
            return
        }
        let page = await screen.address(front).flatMap { SkillSecrets.withoutSecrets(url: $0) } ?? ""
        if let waits = asked {
            if !page.isEmpty, page != waits.before {
                lines[waits.line].step = Self.built(ActionStep(op: "open_url", url: page), SkillStepBuilder.Context(app: front.name, siteWasAsked: true))
                lines[waits.line].note = nil
                asked = nil
            } else if now() >= waits.until {
                asked = nil
            }
        }
        window = PrivacyRedactor.redactText(await screen.window(front))
        self.page = page
        // A press in the Dock, a shortcut or something outside brought it to the front.
        if isNew, let last = lines.last(where: { $0.step != nil }), last.app.caseInsensitiveCompare(front.name) != .orderedSame {
            add(here(Self.built(ActionStep(op: "open_app", target: front.name), SkillStepBuilder.Context(app: front.name))))
        }
        controls = await screen.controls()
        field = await screen.isPrivateField() ? nil : screen.field()
        if let paste = pasted {
            pasted = nil
            if let holds = field, !SkillSecrets.mentionsSecret(holds.label) {
                let text = Self.written(before: ShownField(value: paste.before, label: holds.label), after: holds).text
                if !text.isEmpty, PrivacyRedactor.redactText(text) == text {
                    lines[paste.line].note = "this put in \u{201C}\(SkillText.short(text, 200))\u{201D}"
                }
            }
        }
    }

    private func here(_ step: SemanticStep) -> ShownLine { ShownLine(app: step.app ?? front?.name ?? "", window: window, page: page, step: step) }

    private static let hidden = "something was done where Benson does not look"

    private func addHidden() {
        if lines.last?.step?.op == "look", lines.last?.step?.note == Self.hidden { return }
        add(ShownLine(step: SemanticStep(op: "look", note: Self.hidden)))
    }

    private func add(_ line: ShownLine) {
        if !isFull { lines.append(line) }
    }

    // MARK: - The notes

    /// What was done, as a skill that repeats exactly that would hold it.
    var steps: [SemanticStep] { SkillRecorder.tidied(lines.flatMap { line in line.step.map { Array(repeating: $0, count: line.times) } ?? [] }) }

    /// What the user said meanwhile.
    var remarks: [String] { lines.compactMap(\.said) }

    /// The notes in plain words. The user reads them before they go anywhere.
    func inWords() -> String {
        var text: [String] = []
        var app = ""
        var number = 0
        for line in lines {
            if let said = line.said {
                text.append("You said: \u{201C}\(said)\u{201D}")
                continue
            }
            guard let step = line.step else { continue }
            if !line.app.isEmpty, line.app != app {
                app = line.app
                text.append("In \(app):")
            }
            number += 1
            var words = SkillText.describe(step)
            if step.op == "look", let why = step.note { words = why.prefix(1).uppercased() + why.dropFirst() }
            if line.times > 1 { words += " (\(line.times) times)" }
            if let note = line.note { words += " (\(note))" }
            text.append("\(number). \(words)")
        }
        return text.joined(separator: "\n")
    }

    private static let longestForModel = 24_000

    /// The notes for the model: each step in the form that it sends back, and where it was done.
    func forModel() -> String {
        var (app, window, page) = start
        var text = "It began in \(Self.place(app, window, page)).\n"
        var number = 0
        for line in lines {
            if text.count > Self.longestForModel { break }
            if let said = line.said {
                text += "the user said: \(SkillMaker.json(said))\n"
                continue
            }
            guard let step = line.step else { continue }
            if !line.app.isEmpty, line.app != app || (!line.window.isEmpty && line.window != window) || (!line.page.isEmpty && line.page != page) {
                (app, window, page) = (line.app, line.window.isEmpty ? window : line.window, line.page)
                text += "(in \(Self.place(line.app, line.window, line.page)))\n"
            }
            number += 1
            text += "\(number). \(SkillMaker.json([step]).dropFirst().dropLast())"
            if line.times > 1 { text += " x\(line.times)" }
            if let note = line.note { text += " (\(note))" }
            text += "\n"
        }
        return JarvisOrchestrator.sanitizeUntrustedPayload(text.trimmingCharacters(in: .whitespacesAndNewlines))
    }

    private static func place(_ app: String, _ window: String, _ page: String) -> String {
        (app.isEmpty ? "an app that Benson does not look at" : app)
            + (!window.isEmpty && window != app ? ", window \(SkillMaker.json(SkillText.short(window, 80)))" : "")
            + (page.isEmpty ? "" : ", page \(SkillText.short(page, 200))")
    }
}
