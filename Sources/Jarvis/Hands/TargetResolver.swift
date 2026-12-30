import CoreGraphics
import Foundation

/// Pure target resolution over an accessibility snapshot (testable without a screen).
///
/// The model names what it wants ("Send", a button near "Billing address") and the target is found at execution
/// time, so a step still lands after the UI changed earlier in the same batch and no pixel has to be transcribed.
public enum TargetResolver {
    public struct Match: Sendable {
        public let node: AXNodeSnapshot
        /// `.same`, or `.part` or `.longer` when a shortened name was allowed.
        public let fit: NameFit
        /// Every control that answers just as well, `node` first. Nested parts of one control count once.
        public let rivals: [AXNodeSnapshot]
        /// It is called something else, and only holds the words.
        public let onlyHoldsIt: Bool

        public init(node: AXNodeSnapshot, fit: NameFit = .same, rivals: [AXNodeSnapshot]? = nil, onlyHoldsIt: Bool = false) {
            self.node = node
            self.onlyHoldsIt = onlyHoldsIt
            self.fit = fit
            self.rivals = rivals ?? [node]
        }

        /// How many other controls answer just as well. More than zero means the label was ambiguous.
        public var ties: Int { rivals.count - 1 }
    }

    private static let interactiveRoles: Set<String> = [
        "button", "link", "checkbox", "radiobutton", "popupbutton", "menubutton", "menuitem", "menubaritem",
        "textfield", "textarea", "searchfield", "securetextfield", "combobox", "switch", "slider",
        "tab", "tabbutton", "disclosuretriangle", "incrementor", "datetimearea", "datefield", "timefield", "segment", "cell", "row", "toolbarbutton"
    ]

    private static let roleSynonyms: [String: [String]] = [
        "button": ["button", "popupbutton", "menubutton", "toolbarbutton", "tabbutton", "disclosuretriangle"],
        "link": ["link"],
        "field": ["textfield", "textarea", "searchfield", "combobox", "securetextfield", "datetimearea", "datefield", "timefield"],
        "input": ["textfield", "textarea", "searchfield", "combobox", "securetextfield", "datetimearea", "datefield", "timefield"],
        "textfield": ["textfield", "textarea", "searchfield", "combobox"],
        "text": ["textfield", "textarea", "statictext"],
        "search": ["searchfield", "textfield"],
        "checkbox": ["checkbox", "switch"],
        "switch": ["switch", "checkbox"],
        "toggle": ["switch", "checkbox"],
        "radio": ["radiobutton"],
        "tab": ["tab", "tabbutton", "radiobutton"],
        "menu": ["menuitem", "menubutton", "menubaritem", "popupbutton"],
        "menuitem": ["menuitem"],
        "row": ["row", "cell"],
        "slider": ["slider"]
    ]

    public static func normalizedRole(_ role: String) -> String {
        let low = role.lowercased().filter { $0.isLetter }
        return low.hasPrefix("ax") ? String(low.dropFirst(2)) : low
    }

    /// "CheckBox/Switch" is both.
    private static func kinds(_ role: String) -> [String] { role.split(separator: "/").map { normalizedRole(String($0)) } }

    public static func isInteractive(role: String) -> Bool {
        kinds(role).contains(where: interactiveRoles.contains)
    }

    // MARK: Kinds of controls

    /// Something that is on or off, and that a second press would set back. Some apps list a switch as a button that says "on".
    public static func isSwitch(_ node: AXNodeSnapshot) -> Bool { isSwitch(role: node.role, value: node.value) }

    static func isSwitch(role: String, value: String?) -> Bool {
        let kinds = kinds(role)
        return kinds.contains { ["checkbox", "switch", "toggle", "togglebutton"].contains($0) } || (kinds.contains("button") && onOrOff(value) != nil)
    }

    public static func onOrOff(_ value: String?) -> Bool? {
        switch value?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() {
        case "on", "true", "checked", "1": return true
        case "off", "false", "unchecked", "0": return false
        default: return nil
        }
    }

    /// A control that takes typed text as soon as it has the keyboard.
    public static func isTextField(role: String) -> Bool { kinds(role).contains { ["textfield", "textarea", "searchfield"].contains($0) } }

    /// A field for a number, with or without arrows to change it.
    static func isNumberField(role: String) -> Bool { kinds(role).contains { ["spinner", "stepper", "incrementor"].contains($0) } }

    static func takesTyping(role: String) -> Bool { isTextField(role: role) || isNumberField(role: role) }

    /// A control that holds something the user can set: a field, a switch, a list, an amount.
    static func holdsAChoice(_ node: AXNodeSnapshot) -> Bool { holdsAChoice(role: node.role, value: node.value) }

    static func holdsAChoice(role: String, value: String?) -> Bool {
        isTextField(role: role) || isSwitch(role: role, value: value)
            || kinds(role).contains { ["combobox", "popupbutton", "radiobutton", "slider", "spinner", "stepper", "incrementor", "datetimearea", "datefield", "timefield"].contains($0) }
    }

    static func isTab(role: String) -> Bool { kinds(role).contains { ["tab", "tabbutton"].contains($0) } }

    /// Safari says of everything in a page that it is closed, also of a checkbox and of plain text, and with that it says
    /// nothing. Leaves "closed" only at what opens a list, unless some controls of the page say nothing about it: then the
    /// others mean it.
    static func leaveOutEmptyStates(_ nodes: inout [AXNodeSnapshot], inPage: Set<Int>) {
        let page = nodes.indices.filter { inPage.contains(nodes[$0].id) }
        guard page.allSatisfy({ nodes[$0].isExpanded != nil }) else { return }
        for i in page where nodes[i].isExpanded == false && !opensByKind(nodes[i].role) { nodes[i].isExpanded = nil }
    }

    private static func opensByKind(_ role: String) -> Bool { kinds(role).contains { ["combobox", "popupbutton", "menubutton"].contains($0) } }

    /// A press on it may open a list over the window.
    static func opensAList(_ node: AXNodeSnapshot) -> Bool {
        opensByKind(node.role) || node.isExpanded != nil
    }

    /// A press on it only opens a list or shows what is in a folder, and nothing is done before something there is pressed.
    static func onlyOpens(role: String) -> Bool { opensByKind(role) || kinds(role).contains { ["disclosuretriangle", "outlinerow"].contains($0) } }

    static func isPlainButton(role: String) -> Bool { kinds(role).contains { $0.contains("button") && !$0.hasPrefix("radio") && $0 != "tabbutton" } }

    private static func roleMatches(_ wanted: String, _ node: AXNodeSnapshot) -> Bool {
        let want = normalizedRole(wanted)
        guard !want.isEmpty else { return true }
        if want == roleWithValue { return holdsAChoice(node) }
        let have = normalizedRole(node.role)
        if have == want || have.contains(want) { return true }
        return (roleSynonyms[want] ?? []).contains(have)
    }

    /// The control called `label`: only one with that very name. When none has it and `orLonger` is set, one whose name
    /// has it as a whole part or begins with it will do; that is for a name shortened by someone who has the screen in front of them.
    /// For a tab its whole part will always do: it is called like its page, and the browser writes more behind that. `role` and
    /// `near` choose between several of one name. `anchors` are texts that are no controls, for `near`.
    /// Whoever presses has to check `ties` and whether it is greyed out.
    public static func bestMatch(
        label: String,
        role: String? = nil,
        near: String? = nil,
        in elements: [AXNodeSnapshot],
        anchors: [AXNodeSnapshot] = [],
        orLonger: Bool = false
    ) -> Match? {
        var fit = NameFit.same
        var called = called(label, in: elements, anchors: anchors, fit: fit)
        for shortened in [NameFit.part, .longer] where called.isEmpty && (orLonger || shortened == .part) {
            called = self.called(label, in: elements, anchors: anchors, fit: shortened).filter { orLonger || isTab(role: $0.role) }
            // When there is no such tab, a field that the words at it name is as certain as before.
            if orLonger || !called.isEmpty { fit = shortened }
        }
        if let fields = fields(ofWords: called, label, role: role, in: elements, anchors: anchors, orLonger: orLonger) { called = fields }
        return best(of: called, fit: fit, label: label, role: role, near: near, in: elements, anchors: anchors)
    }

    /// For a name that nothing is called: the control whose name differs from it in signs alone (`NameMatching.differsOnlyInSigns`).
    /// It counts like a longer name, because the very name may still come.
    static func differingInSigns(
        label: String, role: String? = nil, near: String? = nil, in elements: [AXNodeSnapshot], anchors: [AXNodeSnapshot] = []
    ) -> Match? {
        let called = elements.filter { $0.w > 0 && $0.h > 0 && isInteractive(role: $0.role) && NameMatching.differsOnlyInSigns(label, $0.title) }
        return best(of: called, fit: .longer, label: label, role: role, near: near, in: elements, anchors: anchors)
    }

    private static func best(
        of called: [AXNodeSnapshot], fit: NameFit, label: String, role: String?, near: String?, in elements: [AXNodeSnapshot], anchors: [AXNodeSnapshot]
    ) -> Match? {
        guard !called.isEmpty else { return nil }
        let spots = places(of: near, in: elements, anchors: anchors)
        let wanted = (role ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        // What was asked for comes first, then what can be pressed at all, then the nearest. A greyed-out one only gives
        // way to another in the same place: the "Delete" of the next row is not what was asked for.
        let ranked = called.map { node in
            (
                node: node,
                kind: (wanted.isEmpty || roleMatches(wanted, node) ? 2 : 0) + (isInteractive(role: node.role) ? 1 : 0),
                away: away(node, from: spots),
                isGrey: node.isEnabled == false,
                isAsWritten: isAsWritten(label, node)
            )
        }.sorted { a, b in
            (-a.kind, a.away, a.isGrey ? 1 : 0, a.isAsWritten ? 0 : 1, a.node.y, a.node.x) < (-b.kind, b.away, b.isGrey ? 1 : 0, b.isAsWritten ? 0 : 1, b.node.y, b.node.x)
        }
        let first = ranked[0]
        let rivals = withoutNested(ranked.filter { $0.kind == first.kind && $0.away == first.away && $0.isGrey == first.isGrey && $0.isAsWritten == first.isAsWritten }.map(\.node))
        return Match(node: rivals[0], fit: fit, rivals: rivals)
    }

    /// The option that a name means in a menu or list that is open. Nobody can know its exact words before it shows, so it
    /// may be called something longer ("4 guests" for "4", "January 12" for "12"). All that answer are rivals. `anywhere`:
    /// the words may stand anywhere in it. Without it only a number may, because "Turn off sound" is not "Sound".
    /// `role` chooses between a field and the text or button of the same name next to it.
    static func optionCalled(_ name: String, among offered: [AXNodeSnapshot], anywhere: Bool = false, role: String? = nil) -> Match? {
        let isNumber = name.contains(where: \.isNumber) && !name.contains(where: \.isLetter)
        for fit in [NameFit.same, .part, .longer, .inside] where fit != .inside || anywhere || isNumber {
            // A field and the words in front of it are often called the same. The words are not what is meant.
            var called = preferring(offered.filter { NameMatching.fits(name, $0.title, fit) }) { isInteractive(role: $0.role) }
            if let fields = fields(ofWords: called, name, role: role, in: offered, orLonger: true) { called = fields }
            if let role, !role.isEmpty { called = preferring(called) { roleMatches(role, $0) } }
            let options = withoutNested(preferring(called) { isAsWritten(name, $0) })
            if !options.isEmpty { return Match(node: options[0], fit: fit, rivals: options) }
        }
        return nil
    }

    /// A value is for a field, and never for the words in front of it. Those can have the very name that was asked for while
    /// the field is called something longer: a browser adds the hint under the words to its name. With `orLonger` such a name
    /// will do anyway. Without it nobody has looked at this screen, so the words have to stand at the field. nil when it is not
    /// like that.
    private static func fields(
        ofWords called: [AXNodeSnapshot], _ name: String, role: String?, in elements: [AXNodeSnapshot], anchors: [AXNodeSnapshot] = [], orLonger: Bool
    ) -> [AXNodeSnapshot]? {
        guard let role, [roleWithValue, "field"].contains(normalizedRole(role)), !called.contains(where: { isInteractive(role: $0.role) }) else { return nil }
        let words = called.isEmpty ? anchors.filter { NameMatching.fit(name, $0.title) == .same } : called
        guard !words.isEmpty else { return nil }
        for fit in [NameFit.part, .longer] {
            let fields = elements.filter { $0.w > 0 && $0.h > 0 && holdsAChoice($0) && roleMatches(role, $0) && NameMatching.fit(name, $0.title) == fit }
            if fields.contains(where: { field in orLonger || words.contains { LabelBeside.belong($0, to: field) } }) { return fields }
        }
        return nil
    }

    /// Called exactly that, down to the last sign: a dialog can have "Font Color" over a group and "Font color:" in it.
    private static func isAsWritten(_ name: String, _ node: AXNodeSnapshot) -> Bool {
        name.trimmingCharacters(in: .whitespacesAndNewlines) == node.title.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    /// Only the better ones when there are any.
    private static func preferring(_ nodes: [AXNodeSnapshot], _ isBetter: (AXNodeSnapshot) -> Bool) -> [AXNodeSnapshot] {
        let better = nodes.filter(isBetter)
        return better.isEmpty ? nodes : better
    }

    /// Stands for every role that holds something the user can set. For a step that sets a value and names no role.
    static let roleWithValue = "value"

    /// A field no higher than this holds one line.
    static let oneLineHeight = 48

    /// The control that words on screen are a part of: the "Choose a date" that a closed list shows is that list. A row, a
    /// cell and a page of text hold more than one thing, so they do not count.
    static func controlAround(_ words: AXNodeSnapshot, in elements: [AXNodeSnapshot]) -> AXNodeSnapshot? {
        elements.filter { node in
            isInteractive(role: node.role) && node.w > 0 && node.h > 0 && node.frame.contains(words.center) && !(isTextField(role: node.role) && node.h > oneLineHeight)
                && !kinds(node.role).contains { ["row", "cell", "outlinerow", "slider"].contains($0) }
        }.min { $0.w * $0.h < $1.w * $1.h }
    }

    /// The field to write in that is called `label`. Writing in a field does nothing by itself, so "Album name" may be the
    /// one called "New album name", when there is only one like that. With a list called "Country" there, "Country code" is
    /// not it.
    static func field(called label: String, near: String? = nil, in elements: [AXNodeSnapshot], anchors: [AXNodeSnapshot] = []) -> AXNodeSnapshot? {
        let fields = elements.filter { isTextField(role: $0.role) }
        let isAnother = elements.contains { $0.w > 0 && $0.h > 0 && !isTextField(role: $0.role) && holdsAChoice($0) && NameMatching.fit(label, $0.title) == .same }
        if let match = bestMatch(label: label, near: near, in: fields, anchors: anchors, orLonger: !isAnother) { return match.ties == 0 ? match.node : nil }
        if isAnother { return nil }
        let near = fields.filter { [.inside, .partOfAsked].contains(NameMatching.fit(label, $0.title)) }
        return near.count == 1 ? near[0] : nil
    }

    /// A number typed into a number field, or a date into a date field, or right after one was pressed, replaces the old one.
    /// The app keeps the old one there when it was no mouse that pressed it, and "3" would become "23". `pressed`: what the
    /// step before pressed.
    static func numberField(for step: ActionStep, pressed: AXNodeSnapshot?, in seen: [AXNodeSnapshot]) -> AXNodeSnapshot? {
        guard let text = step.text?.trimmingCharacters(in: .whitespaces), !text.isEmpty else { return nil }
        let isDate = WrittenDate(text, order: DateField.order()) != nil, isNumber = NumberText.isPlain(text)
        func takesIt(_ node: AXNodeSnapshot) -> Bool { isNumber && isNumberField(role: node.role) || isDate && DateField.isOne(role: node.role) }
        let fields = seen.filter(takesIt), pressed = pressed.flatMap { takesIt($0) ? $0 : nil }
        // One that is named is meant whatever the text is, and tells then what it takes.
        let dates = seen.filter { DateField.isOne(role: $0.role) }, numbers = step.text.flatMap(NumberTyping.split) == nil ? [] : seen.filter { isNumberField(role: $0.role) }
        if let id = step.id { return (fields + dates + numbers).first { $0.id == id } }
        let name = (step.target ?? step.label ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        if name.isEmpty || pressed.map({ NameMatching.fit(name, $0.title) != .none }) == true { return pressed }
        if let best = bestMatch(label: name, near: step.near, in: fields), best.ties == 0 { return best.node }
        func isCalledSo(_ node: AXNodeSnapshot) -> Bool { NameMatching.fit(name, node.title) == .same }
        // The arrows beside a text field can have its name.
        let called = dates.contains(where: isCalledSo) || seen.contains { isTextField(role: $0.role) && isCalledSo($0) } ? dates : numbers
        return called.count(where: isCalledSo) == 1 ? called.first(where: isCalledSo) : nil
    }

    /// Controls whose name fits like that. A field without a name is known by what it holds ("Type a message"), unless words
    /// outside of it are called so: after "Oslo" was typed, "Oslo" is what the app suggests under the field. A name that was
    /// cut off at its end has a longer one, also where it was cut in the middle of a word.
    private static func called(_ label: String, in elements: [AXNodeSnapshot], anchors: [AXNodeSnapshot], fit: NameFit) -> [AXNodeSnapshot] {
        let shown = elements.filter { $0.w > 0 && $0.h > 0 }
        let byTitle = shown.filter { NameMatching.fits(label, $0.title, fit) }
        guard byTitle.isEmpty, fit == .same else { return byTitle }
        let words = anchors.filter { NameMatching.fit(label, $0.title) == .same }
        return shown.filter { node in
            NameMatching.fit(label, node.value) == .same && !(isTextField(role: node.role) && words.contains { !node.frame.contains($0.center) })
        }
    }

    /// The names on screen that share a word with `label`, for telling the model what is there instead.
    public static func similarNames(_ label: String, in elements: [AXNodeSnapshot], atMost limit: Int = 6) -> [String] {
        func words(_ text: String) -> Set<Substring> { Set(NameMatching.plain(text).split { " -/,()".contains($0) }) }
        let asked = words(label)
        var seen: Set<String> = []
        return elements.enumerated()
            .filter { $0.element.w > 0 && $0.element.h > 0 && isInteractive(role: $0.element.role) && $0.element.title != "(unlabeled)" }
            .map { (at: $0.offset, title: NamesOnly.short($0.element.title), shared: words($0.element.title).intersection(asked).count) }
            .filter { $0.shared > 0 }
            .sorted { ($1.shared, $0.at) < ($0.shared, $1.at) }
            .map(\.title).filter { seen.insert($0).inserted }
            .prefix(limit).map { $0 }
    }

    /// Where the text that `near` names is: every place whose name fits best. A control is also known by its row's title.
    private static func places(of near: String?, in elements: [AXNodeSnapshot], anchors: [AXNodeSnapshot]) -> [CGPoint] {
        guard let near, !near.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return [] }
        let fits = (anchors + elements).map { node in
            (node: node, fit: max(NameMatching.fit(near, node.title), NameMatching.fit(near, node.value), NameMatching.fit(near, node.context)))
        }
        guard let best = fits.map(\.fit).max(), best > .partOfAsked else { return [] }
        return fits.filter { $0.fit == best }.map(\.node.center)
    }

    /// Where the text `near` names is. nil when it is not on screen.
    public static func place(of near: String, in elements: [AXNodeSnapshot]) -> CGPoint? {
        places(of: near, in: elements, anchors: []).first
    }

    private static func away(_ node: AXNodeSnapshot, from spots: [CGPoint]) -> CGFloat {
        spots.map { distance(from: $0, to: node).rounded() }.min() ?? 0
    }

    /// How far a control is from a piece of text. In the same row it is close, however wide the window is: the "Edit" at
    /// the far right belongs to the name at the far left.
    private static func distance(from point: CGPoint, to node: AXNodeSnapshot) -> CGFloat {
        let dx = node.center.x - point.x, dy = node.center.y - point.y
        return abs(dy) <= max(CGFloat(node.h) * 0.5, 8) ? abs(dx) / 10 : hypot(dx, dy)
    }

    /// A row, its cell and the link in it often carry the same name in the same place. They are one thing to press, the
    /// innermost one, and not a choice between three.
    private static func withoutNested(_ nodes: [AXNodeSnapshot]) -> [AXNodeSnapshot] {
        var kept: [AXNodeSnapshot] = []
        for node in nodes {
            // An entry that does not show has only the place of its list.
            if !node.isOutOfView, let same = kept.firstIndex(where: { !$0.isOutOfView && $0.title == node.title && ($0.frame.contains(node.center) || node.frame.contains($0.center)) }) {
                if node.w * node.h < kept[same].w * kept[same].h { kept[same] = node }
            } else {
                kept.append(node)
            }
        }
        return kept
    }

    /// What a press by name comes down to.
    public enum Pick: Sendable {
        /// One control. `needsScroll` when it is outside the visible part of the window.
        case one(Match, needsScroll: Bool)
        /// Several fit equally well: press none of them.
        case several([AXNodeSnapshot])
        /// The right one is there and cannot be pressed yet. Another name never takes its place.
        case greyedOut(AXNodeSnapshot)
        case none
    }

    /// The control to press for `label`: among the visible ones, else among those further down.
    /// `orLonger`: see `bestMatch`; only while the model has the screen before it, or when the user said the name.
    /// `address` gives where a link leads, when known: links with one name and one address are the same choice.
    public static func pick(
        label: String,
        role: String? = nil,
        near: String? = nil,
        in visible: [AXNodeSnapshot],
        further: [AXNodeSnapshot] = [],
        anchors: [AXNodeSnapshot] = [],
        orLonger: Bool,
        address: (Int) -> String? = { _ in nil }
    ) -> Pick {
        // The very name further down goes before a longer one that shows.
        for longer in orLonger ? [false, true] : [false] {
            for (list, needsScroll) in [(visible, false), (further, true)] {
                guard let best = bestMatch(label: label, role: role, near: near, in: list, anchors: anchors, orLonger: longer) else { continue }
                if best.ties > 0 {
                    let first = address(best.node.id) ?? ""
                    guard !first.isEmpty, best.rivals.allSatisfy({ address($0.id) == first }) else { return .several(best.rivals) }
                }
                return best.node.isEnabled == false ? .greyedOut(best.node) : .one(Match(node: best.node, fit: best.fit), needsScroll: needsScroll)
            }
        }
        return .none
    }

    /// The one of `nodes` beside the text `near`. nil when that text is not there, or two are as near.
    static func nearest(of nodes: [AXNodeSnapshot], to near: String, elements: [AXNodeSnapshot], anchors: [AXNodeSnapshot]) -> AXNodeSnapshot? {
        let spots = places(of: near, in: elements, anchors: anchors)
        guard !spots.isEmpty else { return nil }
        let ranked = nodes.map { (node: $0, away: away($0, from: spots)) }.sorted { $0.away < $1.away }
        guard let first = ranked.first, ranked.count == 1 || ranked[1].away > first.away else { return nil }
        return first.node
    }

    /// The words for a press that would have been a guess between `controls`.
    public static func severalDetail(label: String, controls: [AXNodeSnapshot], elements: [AXNodeSnapshot], anchors: [AXNodeSnapshot]) -> String {
        let names = NamesOnly.toChoose(controls.map { PrivacyRedactor.redactText($0.title) })
        return PressTargetPolicy.severalDetail(
            asked: label,
            controls: zip(controls, names).map { node, name in
                (name: describe(role: node.role, title: name, redactSecrets: false, maxTitleLength: name.count), near: tellingText(for: node, among: controls, elements: elements, anchors: anchors))
            }
        )
    }

    /// Text that, given as `near`, would pick `node` out of `controls`: its row's title, else the closest that does.
    private static func tellingText(for node: AXNodeSnapshot, among controls: [AXNodeSnapshot], elements: [AXNodeSnapshot], anchors: [AXNodeSnapshot]) -> String? {
        func picksIt(_ text: String) -> Bool { nearest(of: controls, to: text, elements: elements, anchors: anchors)?.id == node.id }
        if let context = node.context, !context.isEmpty, picksIt(context) { return context }
        func isInRow(_ text: AXNodeSnapshot) -> Bool { abs(text.center.y - node.center.y) <= CGFloat(node.h) / 2 }
        let ids = Set(controls.map(\.id))
        return (anchors + elements.filter { !ids.contains($0.id) })
            .filter { $0.title != "(unlabeled)" && (2...80).contains($0.title.count) && distance(from: node.center, to: $0) <= 800 }
            .sorted { (isInRow($0) ? 0 : 1, distance(from: $0.center, to: node)) < (isInRow($1) ? 0 : 1, distance(from: $1.center, to: node)) }
            .prefix(8).map(\.title).first(where: picksIt)
    }

    /// A click that lands just outside an interactive element (within `tolerance` points) is moved onto it.
    /// A click already inside one, or not near any, is left alone (nil).
    public static func snapTarget(
        for point: CGPoint,
        in elements: [AXNodeSnapshot],
        tolerance: CGFloat = 10
    ) -> (node: AXNodeSnapshot, point: CGPoint, distance: CGFloat)? {
        var best: (node: AXNodeSnapshot, distance: CGFloat)? = nil
        for el in elements where el.w > 0 && el.h > 0 && isInteractive(role: el.role) {
            let rect = CGRect(x: el.x, y: el.y, width: el.w, height: el.h)
            if rect.contains(point) { return nil }
            let dx = max(rect.minX - point.x, 0, point.x - rect.maxX)
            let dy = max(rect.minY - point.y, 0, point.y - rect.maxY)
            let d = hypot(dx, dy)
            if d <= tolerance, d < (best?.distance ?? .greatestFiniteMagnitude) {
                best = (el, d)
            }
        }
        guard let best else { return nil }
        let rect = CGRect(x: best.node.x, y: best.node.y, width: best.node.w, height: best.node.h)
        let insetX = min(3, rect.width / 4)
        let insetY = min(3, rect.height / 4)
        let inner = rect.insetBy(dx: insetX, dy: insetY)
        let snapped = CGPoint(
            x: min(max(point.x, inner.minX), inner.maxX),
            y: min(max(point.y, inner.minY), inner.maxY)
        )
        return (best.node, snapped, best.distance)
    }

    /// Short human-readable name for a result line, for example `Button "Send"`.
    public static func describe(role: String, title: String, redactSecrets: Bool = true, maxTitleLength: Int = 40) -> String {
        let cleanRole: String = {
            let trimmed = role.trimmingCharacters(in: .whitespacesAndNewlines)
            return trimmed.hasPrefix("AX") ? String(trimmed.dropFirst(2)) : trimmed
        }()
        let safeTitle = redactSecrets ? PrivacyRedactor.redactText(title) : title
        let flat = safeTitle
            .split(whereSeparator: { $0.isNewline })
            .joined(separator: " ")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        let shown = flat.count > maxTitleLength ? String(flat.prefix(maxTitleLength)) + "..." : flat
        if cleanRole.isEmpty && shown.isEmpty { return "" }
        if shown.isEmpty { return cleanRole }
        if cleanRole.isEmpty { return "\"\(shown)\"" }
        return "\(cleanRole) \"\(shown)\""
    }
}
