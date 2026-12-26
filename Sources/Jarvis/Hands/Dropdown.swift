import AppKit
import ApplicationServices

/// Choosing in a dropdown: which option is meant, and what may be said about it afterwards.
public enum DropdownPolicy {
    /// How the words for a chosen option begin. `StepTaker` knows by them that it needs no press any more.
    static let chose = "chose \""

    public enum Choice: Equatable, Sendable {
        case one(Int)
        /// Several options fit equally well: choose none of them.
        case several([Int])
        case none
    }

    /// The option that `value` means: the one with that very name, else the only one that has it as a whole part, begins
    /// with it or holds its words (rule 2.5). Nobody can know the exact words of a list that was closed.
    public static func option(for value: String, in names: [String]) -> Choice {
        for fit in [NameFit.same, .part, .longer, .inside] {
            let found = names.indices.filter { NameMatching.fit(value, names[$0]) == fit }
            if !found.isEmpty { return found.count == 1 ? .one(found[0]) : .several(found) }
        }
        return .none
    }

    /// The user was asked about the words of the step, not about this longer name.
    static func isAnotherDeed(_ option: String, asked: String) -> Bool {
        NameMatching.fit(asked, option) != .same && DialogConsequencePolicy.saysItCommits(option)
    }

    /// Whether an option of a list in a web page may be chosen for `asked`. The very name was judged with the step. A longer
    /// one has to be harmless by its own words too, all of which have to be known. `mayChoose`: a press on that name needs
    /// no confirmation.
    static func mayTake(_ option: String, asked: String, mayChoose: (String) -> Bool) -> Bool {
        NameMatching.fit(asked, option) == .same || option.count < pageNameLimit && !isAnotherDeed(option, asked: asked) && mayChoose(option)
    }

    /// The page cuts longer names here.
    static let pageNameLimit = 60

    public static func fullNameDetail(option: String) -> String {
        "the option is called \"\(option.prefix(60))\", so nothing was chosen. Use its full name if that is what the user wants."
    }

    /// Whether what the control says now is the chosen option, alone or with words around it ("Size: Large").
    public static func says(_ texts: [String], option: String) -> Bool {
        texts.contains { NameMatching.fit(option, $0) >= .inside }
    }

    /// A control that does not say the name of its option. When it says something new, that is its own short form of it ("3" for
    /// "Three people"), and the model reads what it is. When it says what it said before, nothing was chosen.
    static func toldOtherwise(option: String, what: String, was: [String], reads: String) -> (ok: Bool, detail: String) {
        was.contains(reads) || reads.isEmpty
            ? (false, "pressed the option \"\(option)\", but \(what) says \"\(reads.prefix(60))\". Look at the screen before trying again.")
            : (true, "\(chose)\(option)\"; \(what) now reads \"\(reads.prefix(60))\"")
    }

    /// Whether a control is a list to choose from, not a field to type in.
    public static func isDropdown(role: String, hasPopup: Bool, isEditable: Bool, inWebPage: Bool) -> Bool {
        switch TargetResolver.normalizedRole(role) {
        case "popupbutton", "menubutton": return true
        case "combobox": return inWebPage && !isEditable
        case "button": return hasPopup && !isEditable
        default: return false
        }
    }

    /// Whether one can type in a control. Chrome names the field around the text; Safari only says in which line of the
    /// text the cursor is, and for a list it says nothing. Chrome says "not found" there.
    public static func takesText(hasEditableAncestor: Bool, cursorLine: Int?) -> Bool {
        hasEditableAncestor || cursorLine.map { $0 != NSNotFound } ?? false
    }

    /// Of a long list, the options that share the most words with what was asked for.
    public static func noneDetail(asked: String, options: [String], isOpen: Bool = true, limit: Int = 20) -> String {
        guard !options.isEmpty else { return "opened it, but no list of options appeared, so nothing was chosen. Look at the screen again." }
        func words(_ text: String) -> Set<String> { Set(text.lowercased().split { !$0.isLetter && !$0.isNumber }.map(String.init)) }
        let wanted = words(asked), shared = options.map { words($0).intersection(wanted).count }
        let closest = options.count > limit ? options.indices.sorted { (-shared[$0], $0) < (-shared[$1], $1) }.map { options[$0] } : options
        let shown = closest.prefix(limit).map { "\"\($0.prefix(40))\"" }.joined(separator: ", ")
        let more = options.count > limit ? " and \(options.count - limit) more" : ""
        return "the list has no option \"\(asked.prefix(60))\", so nothing was chosen. It has \(shown)\(more). \(isOpen ? "The list is open: `press` one by its name." : "Give one of these names.")"
    }

    public static func severalDetail(asked: String, options: [String], isOpen: Bool = true, limit: Int = 6) -> String {
        "\(options.count) options match \"\(asked.prefix(60))\": \(options.prefix(limit).map { "\"\($0.prefix(40))\"" }.joined(separator: ", ")). "
            + "So nothing was chosen. " + (isOpen ? "The list is open: `press` one by its full name." : "Give the full name.")
    }

    /// An option that a press may first ask the user about is not chosen on the side.
    public static func needsPressDetail(option: String) -> String {
        "\"\(option.prefix(60))\" has to be checked like any button before it is pressed, so nothing was chosen. The list is open: `press` it by its name."
    }
}

/// The field of a drop-down in a tool bar, such as a font size, gives its app what is in it only with Enter.
enum EnteredValue {
    static let waitMs = 300
    private static let entered = "pressed Enter"
    static let alreadyDetail = "pressed already with the step before"
    static func wentDetail(_ address: String) -> String { "went to \(address) and \(entered) for that" }

    static func isNeeded(role: String, inWebPage: Bool) -> Bool { !inWebPage && TargetResolver.normalizedRole(role) == "combobox" }

    /// `reads`: what the field says once the app has taken the value, or has put the old one back.
    static func told(_ field: String, was: String?, written: String, reads: String?) -> (ok: Bool, detail: String) {
        guard let reads else { return (true, "wrote it into \(field) and \(entered)") }
        // The size of a word that is not marked any more.
        if reads.isEmpty { return was?.isEmpty == false ? (false, "wrote \"\(written.prefix(60))\" into \(field) and \(entered), but it shows nothing now. What it is for may not be marked any more") : (true, "wrote it into \(field) and \(entered)") }
        let isOld = reads == was && NameMatching.fit(written, reads) == .none
        return isOld ? (false, "wrote \"\(written.prefix(60))\" into \(field) and \(entered), but it still reads \"\(reads.prefix(60))\"")
            : (true, "\(entered): \(field) now reads \"\(reads.prefix(60))\"")
    }

    /// The model's own Enter or Tab right behind it would go into the document.
    static func isDone(_ step: ActionStep, after last: StepOutcome?) -> Bool {
        guard let last, last.ok, last.step.op == "ax_set_value", last.detail.contains(entered), step.op == "key" || step.op == "hotkey" else { return false }
        return StepExpectation.isEnter(step) || [step.key, step.keys?.count == 1 ? step.keys?.first : nil].contains { $0?.lowercased() == "tab" }
    }
}

extension AccessibilityEngine {
    func isInToolbar(_ element: AXUIElement) -> Bool {
        var next = parent(of: element)
        for _ in 0..<8 {
            guard let at = next else { return false }
            if stringAttr(at, kAXRoleAttribute) == kAXToolbarRole as String { return true }
            next = parent(of: at)
        }
        return false
    }

    /// The app's own "take this" where the field has one, else the key, and only while the keyboard is in a field.
    func enterValue(in field: AXUIElement, backgroundOnly: Bool) -> Bool {
        guard !backgroundOnly, isFocusedElementTextInput() else { return AXUIElementPerformAction(field, kAXConfirmAction as CFString) == .success }
        InputInjector.shared.pressKey("return")
        return true
    }

    typealias SetResult = (ok: Bool, point: CGPoint?, detail: String)

    private struct Option {
        let name: String
        let element: AXUIElement
        let list: AXUIElement?
        let isPressable: Bool
    }

    /// Whether `element` is a list to choose from.
    func isDropdown(_ element: AXUIElement, inWebPage: Bool) -> Bool {
        AXUIElementSetMessagingTimeout(element, 0.15)
        let raw = multiAttrs(element, [kAXRoleAttribute, "AXHasPopup", "AXEditableAncestor", kAXInsertionPointLineNumberAttribute] as CFArray, count: 4)
        return DropdownPolicy.isDropdown(
            role: raw[0] as? String ?? "", hasPopup: (raw[1] as? NSNumber)?.boolValue ?? false,
            isEditable: DropdownPolicy.takesText(hasEditableAncestor: Self.asAXElement(raw[2]) != nil, cursorLine: (raw[3] as? NSNumber)?.intValue),
            inWebPage: inWebPage
        )
    }

    /// The dropdown at a place in a web page, for controls that only Benson's browser extension listed.
    func dropdown(at point: CGPoint) -> AXUIElement? {
        var next = liveElement(at: point)?.element
        for _ in 0..<4 {
            guard let element = next else { return nil }
            if isDropdown(element, inWebPage: true) { return element }
            next = parent(of: element)
        }
        return nil
    }

    /// Opens a dropdown, waits for the option, chooses it and reads back what the control says.
    /// `mayChoose` is asked with the option's own name; when it says no, nothing is chosen. `openSince`: the step before has
    /// opened it already, and these are the names that were there until then.
    func choose(
        _ value: String, in box: AXUIElement, what: String, app: pid_t, backgroundOnly: Bool,
        privacyShieldEnabled: Bool, excludedAppNames: Set<String>, openSince: [String: Int]? = nil, mayChoose: (String) -> Bool
    ) -> SetResult {
        func look() -> (names: [String: Int], nodes: [AXNodeSnapshot], elements: [Int: AXUIElement]) {
            let list = AsideList()
            let now = readFrontmost(maxElements: 140, excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled, aside: list)
            let nodes = now.elements + now.alsoVisible + now.staticAnchors
            return (Dictionary(nodes.map { ("\($0.role)\u{1F}\($0.title)", 1) }, uniquingKeysWith: +), nodes, list.elements)
        }
        func frameNow() -> CGPoint? { frameAttr(box).map { CGPoint(x: $0.midX, y: $0.midY) } }

        let saidBefore = textsNow(of: box)
        if saidBefore.contains(where: { NameMatching.fit(value, $0) == .same }) {
            return (true, frameNow(), "\(what) already says \"\(value.prefix(60))\"")
        }
        func options(in now: (names: [String: Int], nodes: [AXNodeSnapshot], elements: [Int: AXUIElement]), since known: [String: Int]) -> [Option] {
            let fresh = now.nodes.filter { (now.names["\($0.role)\u{1F}\($0.title)"] ?? 0) > (known["\($0.role)\u{1F}\($0.title)"] ?? 0) }
            return self.options(among: fresh, elements: now.elements, box: box, value: value)
        }
        var known = openSince ?? [:]
        if openSince == nil || options(in: look(), since: known).isEmpty {
            // Only what appears after the opening counts as an option, so no list may be open yet: the last one may still be
            // fading, or was left open.
            if isExpanded(box), open(box, app: app, backgroundOnly: backgroundOnly) == nil {
                for _ in 0..<10 where isExpanded(box) { usleep(40_000) }
            }
            var before = look()
            for round in 0..<20 {
                let menuItems = before.nodes.filter { TargetResolver.normalizedRole($0.role) == "menuitem" }
                guard let item = menuItems.first else { break }
                if round == 10, let menu = (before.elements[item.id] ?? liveElement(at: item.center)?.element).flatMap(listAround) {
                    AXUIElementPerformAction(menu, kAXCancelAction as CFString)
                }
                usleep(40_000)
                before = look()
            }
            known = before.names
            if let why = open(box, app: app, backgroundOnly: backgroundOnly) { return (false, frameNow(), why) }
        }

        // The option: 2.5 s for one that fits, less once a list is there that stays as it is.
        let end = ProcessInfo.processInfo.systemUptime + 2.5
        var offered: [Option] = [], choice = DropdownPolicy.Choice.none, sameSince = 0.0
        while true {
            let found = options(in: look(), since: known)
            let time = ProcessInfo.processInfo.systemUptime
            if found.map(\.name) != offered.map(\.name) { sameSince = time }
            offered = found
            choice = DropdownPolicy.option(for: value, in: offered.map(\.name))
            // The very name is taken at once. For a longer one the list has to be complete.
            if case .one(let index) = choice, NameMatching.fit(value, offered[index].name) == .same || time - sameSince >= 0.12 { break }
            if !offered.isEmpty, time - sameSince >= 0.3 { break }
            guard time < end else { break }
            usleep(40_000)
        }
        let option: Option
        switch choice {
        case .one(let index): option = offered[index]
        case .several(let found): return (false, frameNow(), "\(what): " + DropdownPolicy.severalDetail(asked: value, options: found.map { offered[$0].name }))
        case .none: return (false, frameNow(), "\(what): " + DropdownPolicy.noneDetail(asked: value, options: offered.map(\.name)))
        }
        guard mayChoose(option.name), !DropdownPolicy.isAnotherDeed(option.name, asked: value) else { return (false, frameNow(), "\(what): " + DropdownPolicy.needsPressDetail(option: option.name)) }
        let place = frameNow()
        if let why = press(option, app: app, backgroundOnly: backgroundOnly) { return (false, place, "\(what): \(why)") }

        // What it says now. A page may draw the control anew, so what is at its place counts too.
        let shown = String(option.name.prefix(60))
        var says: [String] = []
        let readUntil = ProcessInfo.processInfo.systemUptime + 0.8
        while true {
            says = textsNow(of: box)
            if says.isEmpty, let place, let there = dropdown(at: place) { says = textsNow(of: there) }
            if DropdownPolicy.says(says, option: option.name) { return (true, place, "\(DropdownPolicy.chose)\(shown)\"; \(what) now says it") }
            guard ProcessInfo.processInfo.systemUptime < readUntil else { break }
            usleep(40_000)
        }
        // A menu of actions has a name and no value.
        guard let value = stringAttr(box, kAXValueAttribute) else { return (true, place, "\(DropdownPolicy.chose)\(shown)\" in \(what), which does not say what is chosen") }
        let told = DropdownPolicy.toldOtherwise(option: shown, what: what, was: saidBefore, reads: value)
        return (told.ok, place, told.detail)
    }

    // MARK: - Steps

    /// Opens the list. Gives the reason when that was not possible.
    private func open(_ box: AXUIElement, app: pid_t, backgroundOnly: Bool) -> String? {
        if offersPressAction(box) == true, pressOnce(box, in: app).outcome != .notPressed { return nil }
        guard let frame = frameAttr(box), !frame.isEmpty else { return PressTargetPolicy.goneDetail("The dropdown") }
        return clickReally(CGPoint(x: frame.midX, y: frame.midY), app: app, backgroundOnly: backgroundOnly)
    }

    private func clickReally(_ point: CGPoint, app: pid_t, backgroundOnly: Bool) -> String? {
        if let why = refusal(toPressAt: point, for: [app], bringForward: !backgroundOnly) { return why }
        if backgroundOnly { InputInjector.shared.clickPreservingCursor(at: point) } else { InputInjector.shared.click(at: point) }
        return nil
    }

    /// Presses an option, scrolled to when the list is long. Gives the reason when it was not pressed.
    private func press(_ option: Option, app: pid_t, backgroundOnly: Bool) -> String? {
        if option.isPressable, pressOnce(option.element, in: app).outcome != .notPressed { return nil }
        AXUIElementSetMessagingTimeout(option.element, 0.3)
        func isShown() -> CGRect? {
            guard let frame = frameAttr(option.element), frame.width >= 4, frame.height >= 4 else { return nil }
            if let list = option.list.flatMap(frameAttr), !list.contains(CGPoint(x: frame.midX, y: frame.midY)) { return nil }
            return frame
        }
        if isShown() == nil { AXUIElementPerformAction(option.element, "AXScrollToVisible" as CFString) }
        // The same place twice, 50 ms apart: a list may slide open.
        var last: CGRect?
        for _ in 0..<16 {
            let now = isShown()
            if let now, let last, PressTargetPolicy.samePlace(now, last) {
                let point = CGPoint(x: now.midX, y: now.midY)
                guard isAt(point, name: option.name) else { return "the option \"\(option.name.prefix(60))\" is covered, so \(PressTargetPolicy.refusedMark)" }
                return clickReally(point, app: app, backgroundOnly: backgroundOnly)
            }
            last = now
            usleep(50_000)
        }
        return PressTargetPolicy.outOfReachDetail("The option \"\(option.name.prefix(60))\"")
    }

    /// Whether what is at `point`, or something it is a part of, has this name.
    private func isAt(_ point: CGPoint, name: String) -> Bool {
        var next = liveElement(at: point)?.element
        for _ in 0..<4 {
            guard let element = next else { return false }
            if textsNow(of: element).contains(where: { PressTargetPolicy.sameName($0, name) }) { return true }
            next = parent(of: element)
        }
        return false
    }

    // MARK: - What is there

    private static let listRoles: Set<String> = ["AXMenu", "AXList", "AXOutline", "AXTable"]

    /// The options among what appeared: everything in the lists that hold it, else the new controls and texts themselves.
    /// A browser can name one list twice; the one whose options can be pressed goes first.
    private func options(among fresh: [AXNodeSnapshot], elements: [Int: AXUIElement], box: AXUIElement, value: String) -> [Option] {
        var lists: [AXUIElement] = [], loose: [Option] = []
        for node in fresh.prefix(60) where node.title != "(unlabeled)" {
            guard let element = elements[node.id] ?? liveElement(at: node.center)?.element, !CFEqual(element, box) else { continue }
            if let list = listAround(element) {
                if !lists.contains(where: { CFEqual($0, list) }) { lists.append(list) }
            } else {
                loose.append(Option(name: node.title, element: element, list: nil, isPressable: offersPressAction(element) == true))
            }
            if lists.count >= 3 { break }
        }
        let read = lists.map(optionsIn).filter { !$0.isEmpty }
        let ordered = read.filter { $0[0].isPressable } + read.filter { !$0[0].isPressable }
        return ordered.first { DropdownPolicy.option(for: value, in: $0.map(\.name)) != .none } ?? ordered.first ?? loose
    }

    private func listAround(_ element: AXUIElement) -> AXUIElement? {
        var next: AXUIElement? = element
        for _ in 0..<5 {
            guard let here = next else { return nil }
            if let role = stringAttr(here, kAXRoleAttribute), Self.listRoles.contains(role) { return here }
            next = parent(of: here)
        }
        return nil
    }

    private func optionsIn(_ list: AXUIElement) -> [Option] {
        var found: [Option] = [], pressable: Bool?
        func read(_ element: AXUIElement, _ depth: Int) {
            guard found.count < 600 else { return }
            let raw = multiAttrs(element, [kAXTitleAttribute, kAXDescriptionAttribute, kAXValueAttribute, kAXEnabledAttribute, kAXChildrenAttribute] as CFArray, count: 5)
            let children = raw[4] as? [AXUIElement] ?? []
            if depth > 0, let name = Self.firstNonEmptyStrings(raw[0], raw[1], raw[2], nil) {
                guard (raw[3] as? NSNumber)?.boolValue != false else { return }
                // One list has one kind of options, so the first answers for all.
                let press = pressable ?? (offersPressAction(element) == true)
                pressable = press
                found.append(Option(name: name, element: element, list: list, isPressable: press))
            } else if depth < 4 {
                children.forEach { read($0, depth + 1) }
            }
        }
        read(list, 0)
        return found
    }

    private func isExpanded(_ element: AXUIElement) -> Bool {
        var obj: CFTypeRef?
        return AXUIElementCopyAttributeValue(element, kAXExpandedAttribute as CFString, &obj) == .success && (obj as? NSNumber)?.boolValue == true
    }

    /// What a control says: its value first, then its names.
    private func textsNow(of element: AXUIElement) -> [String] {
        multiAttrs(element, [kAXValueAttribute, kAXTitleAttribute, kAXDescriptionAttribute] as CFArray, count: 3)
            .compactMap { ($0 as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) }.filter { !$0.isEmpty }
    }

    private func parent(of element: AXUIElement) -> AXUIElement? {
        var obj: CFTypeRef?
        return AXUIElementCopyAttributeValue(element, kAXParentAttribute as CFString, &obj) == .success ? Self.asAXElement(obj) : nil
    }
}
