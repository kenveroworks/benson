import CoreGraphics
import Foundation

/// The screen as it is now, next to what the model saw and what was there right before the last step. It says what a name
/// means on a screen that a step of the same reply has changed, and what may not be pressed there yet (rules 2.5, 2.6, 2.8).
/// The same as in `ScreenWatch.cs` on Windows and Linux.
struct ChangedScreen {
    let now: DesktopContextSnapshot
    /// The list the model answered.
    let seen: ScreenDigest?
    /// Right before the last step. The same as `seen` before the first one.
    let before: ScreenDigest?
    /// The last step is expected to change something: a press or a key, not typing.
    let mayHaveOpened: Bool
    /// The last step pressed something that opens a list, so the next name is meant for an entry of it.
    var openedList = false
    /// The last press was in a menu, or on what opens one, so the next name is meant for what is open there.
    var isInMenu = false
    /// Text or keys went to a dialog that the model has not seen. Which field of it took them is not always told.
    var wroteInNew = false

    private var visible: [AXNodeSnapshot] { now.elements + now.alsoVisible }

    private static func isSame(_ node: AXNodeSnapshot, _ item: ScreenDigest.Item) -> Bool {
        node.role == item.role && node.title == item.title && abs(node.x - item.x) <= 1 && abs(node.y - item.y) <= 1 && abs(node.w - item.w) <= 2 && abs(node.h - item.h) <= 2
    }

    /// It was not there before the last step.
    func isNew(_ node: AXNodeSnapshot) -> Bool { !(before?.items.contains { Self.isSame(node, $0) } ?? false) }

    /// The model had it in front of it, maybe drawn anew since.
    func wasSeen(_ node: AXNodeSnapshot) -> Bool {
        seen?.items.contains { $0.role == node.role && NameMatching.fit($0.title, node.title) == .same } == true || seen?.otherNames.contains("\(node.role)\u{1F}\(node.title)") == true
    }

    /// The model had it in front of it under a name with other signs: a program that works turns the small one in front of it.
    private func wasSeenWithOtherSigns(_ node: AXNodeSnapshot) -> Bool {
        seen?.items.contains { $0.role == node.role && NameMatching.differsOnlyInSigns($0.title, node.title) } == true
    }

    /// The model saw it in this very place.
    func stoodThere(_ node: AXNodeSnapshot) -> Bool { seen?.items.contains { Self.isSame(node, $0) } ?? false }

    /// Beyond doubt what the name means, so it is pressed as soon as it stands still. With a longer name, or for a tab with a
    /// whole part of its name, it is only when the model had it in front of it, because the very name may still come. Plain
    /// text is never beyond doubt, and nor is the card that it stands on: "Priya" on a card is not the "Priya" of the list that
    /// is just opening.
    func isFirm(_ match: TargetResolver.Match, orLonger: Bool) -> Bool {
        !match.onlyHoldsIt && TargetResolver.isInteractive(role: match.node.role) && (match.fit == .same || isInPopup(match.node) || (orLonger || match.fit == .part && TargetResolver.isTab(role: match.node.role)) && (wasSeen(match.node) || wasSeenWithOtherSigns(match.node)))
    }

    /// On a page any words can be there to be pressed. In an app's own window, words that have just come mostly belong to a
    /// control, and that can be listed after them.
    func mayBeALabel(_ match: TargetResolver.Match) -> Bool { !TargetResolver.isInteractive(role: match.node.role) && !now.hasPage && !wasSeen(match.node) }

    func isInPopup(_ node: AXNodeSnapshot) -> Bool { now.popupIDs.contains(node.id) || now.popups.contains { $0.frame.contains(node.center) } }

    /// The app says itself what belongs to its dialog. The place only counts when it does not.
    func isPartOfPopup(_ node: AXNodeSnapshot) -> Bool { now.popupIDs.isEmpty ? isInPopup(node) : now.popupIDs.contains(node.id) }

    // MARK: What a name means

    /// The control to press. A menu or list that the last step opened lies over everything else, so the next press is
    /// meant for it. For what has come since the model looked, a whole part of its name will do: nobody can know that
    /// "Options for Oslo" goes on with ", Norway".
    func pick(label: String, role: String? = nil, near: String? = nil, orLonger: Bool, address: (Int) -> String? = { _ in nil }) -> TargetResolver.Pick {
        let near = near.flatMap { $0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? nil : $0 }
        // An open list lies over everything, so its entry is meant, also one that does not show, and not a row of the page behind.
        let hidden = now.further.filter(\.isOutOfView)
        if !hidden.isEmpty, near.map({ isInFront($0) || isListOpen(of: $0) }) ?? true,
           let entry = TargetResolver.optionCalled(label, among: visible.filter(isInPopup) + hidden, role: role), entry.rivals.contains(where: \.isOutOfView),
           entry.fit == .same || mayHaveOpened {
            return entry.ties == 0 ? .one(.init(node: entry.node, fit: entry.fit), needsScroll: true) : .several(entry.rivals)
        }
        let open = mayHaveOpened ? visible.filter(isInPopup) : []
        if var option = TargetResolver.optionCalled(label, among: open.filter { isInMenu || isNew($0) }, role: role) {
            // Words that have come are often the label of a control that was listed a moment before, still without its name.
            if !TargetResolver.isInteractive(role: option.node.role), let control = TargetResolver.optionCalled(label, among: open, role: role), TargetResolver.isInteractive(role: control.node.role) { option = control }
            let one = option.ties == 0 ? option.node : near.flatMap { TargetResolver.nearest(of: option.rivals, to: $0, elements: visible, anchors: now.staticAnchors) }
            guard let one else { return .several(option.rivals) }
            return one.isEnabled == false ? .greyedOut(one) : .one(.init(node: one, fit: option.fit), needsScroll: false)
        }
        // What lies in front is what the model has before its eyes: the folder in the dialog, and not the row behind it.
        if near.map(isInFront) ?? true, let front = TargetResolver.optionCalled(label, among: visible.filter(isInPopup), role: role), front.fit == .same {
            let one = front.ties == 0 ? front.node : near.flatMap { TargetResolver.nearest(of: front.rivals, to: $0, elements: visible, anchors: now.staticAnchors) }
            if let one, one.isEnabled != false { return .one(.init(node: one, fit: .same), needsScroll: false) }
        }
        let pick = TargetResolver.pick(
            label: label, role: role, near: near, in: visible, further: now.further, anchors: now.staticAnchors, orLonger: orLonger, address: address
        )
        switch pick {
        case .several(let rivals):
            guard near == nil, let one = inFront(rivals) else { return pick }
            return one.isEnabled == false ? .greyedOut(one) : .one(.init(node: one), needsScroll: false)
        case .none:
            if let part = TargetResolver.bestMatch(label: label, role: role, near: near, in: visible.filter { !wasSeen($0) }, anchors: now.staticAnchors, orLonger: true),
               part.fit == .part, part.ties == 0 {
                return part.node.isEnabled == false ? .greyedOut(part.node) : .one(part, needsScroll: false)
            }
            // Words that are no control, on a control that is called something else.
            let texts = now.staticAnchors.filter { NameMatching.fit(label, $0.title) == .same }
            if !openedList, texts.count == 1, let around = TargetResolver.controlAround(texts[0], in: visible) {
                return around.isEnabled == false ? .greyedOut(around) : .one(.init(node: around, onlyHoldsIt: true), needsScroll: false)
            }
            return pickByLetters(label, role: role, near: near)
        default: return pick
        }
    }

    /// Nothing is called so, so the signs in the name are left out of it. Where the model saw this one beside the one it asks
    /// for, the other one is meant, and that has gone: "Save!" is not "Save".
    private func pickByLetters(_ label: String, role: String?, near: String?) -> TargetResolver.Pick {
        let wasThere = wasShown(label, pictureTexts: [])
        for (list, needsScroll) in [(visible, false), (now.further, true)] {
            guard let match = TargetResolver.differingInSigns(label: label, role: role, near: near, in: list, anchors: now.staticAnchors),
                  !(wasThere && match.rivals.contains(where: wasSeen)) else { continue }
            if match.ties > 0 { return .several(match.rivals) }
            return match.node.isEnabled == false ? .greyedOut(match.node) : .one(match, needsScroll: needsScroll)
        }
        return .none
    }

    /// The words `label` outside of the field that holds the same: what an app suggests under a field is often no control.
    func wordsBesideField(_ label: String) -> AXNodeSnapshot? {
        let fields = visible.filter { TargetResolver.isTextField(role: $0.role) && NameMatching.fit(label, $0.value) == .same }
        let words = now.staticAnchors.filter { text in NameMatching.fit(label, text.title) == .same && !fields.contains { $0.frame.contains(text.center) } }
        return !fields.isEmpty && words.count == 1 ? words[0] : nil
    }

    /// The open list hangs on the drop-down that is called this. It lies over it or right beside it.
    private func isListOpen(of dropDown: String) -> Bool {
        visible.contains { control in
            ["popupbutton", "menubutton", "combobox"].contains(TargetResolver.normalizedRole(control.role)) && !isInPopup(control)
                && (NameMatching.fit(dropDown, control.title) == .same || NameMatching.fit(dropDown, control.value) == .same)
                && now.further.contains { $0.isOutOfView && $0.frame.insetBy(dx: -8, dy: -8).intersects(control.frame) }
        }
    }

    /// These words are part of the menu or dialog that is open, or its name.
    private func isInFront(_ words: String) -> Bool {
        now.popups.contains { NameMatching.fit(words, $0.name) == .same } || (visible + now.staticAnchors).contains { isInPopup($0) && NameMatching.fit(words, $0.title) == .same }
    }

    /// One control of that very name is there and can be pressed. `itself`: and not only a card that holds the words.
    func isThere(_ name: String, role: String? = nil, near: String? = nil, itself: Bool = false) -> Bool {
        if case .one(let match, needsScroll: false) = pick(label: name, role: role, near: near, orLonger: false) { return !(itself && match.onlyHoldsIt) }
        return false
    }

    /// Of several with one name: the one in the dialog that is open, else the one that the last step brought, else the one
    /// on the page and not in the browser around it. nil when that does not leave exactly one.
    private func inFront(_ rivals: [AXNodeSnapshot]) -> AXNodeSnapshot? {
        func only(_ those: (AXNodeSnapshot) -> Bool) -> AXNodeSnapshot? {
            let left = rivals.filter(those)
            return left.count == 1 ? left[0] : nil
        }
        return only(isInPopup) ?? only(isNew) ?? (now.hasPage ? only { now.pageIDs.contains($0.id) } : nil)
    }

    // MARK: A button nobody has looked at

    /// The model has seen a control or text of this very name, also further down or in the picture.
    func wasShown(_ name: String, pictureTexts: [String]) -> Bool {
        func isIt(_ text: String) -> Bool { NameMatching.fit(name, text) == .same }
        return seen?.items.contains { isIt($0.title) || isIt($0.value) } == true
            || seen?.otherNames.contains { $0.split(separator: "\u{1F}").last.map { isIt(String($0)) } == true } == true || pictureTexts.contains(where: isIt)
    }

    /// Why a control must not be pressed after an earlier step of the same reply, or nil when it may. `isCalled` is its own
    /// name, or the words in the picture when the app does not list it. `used`: what the steps of this reply went to.
    func refusal(toPress node: AXNodeSnapshot?, isCalled: String, asked: String, pictureTexts: [String] = [], used: [AXNodeSnapshot]) -> String? {
        // A switch or a tab does nothing that cannot be taken back, whatever it is called ("Delete old mail: on").
        // What only opens a menu or shows what is in a folder ("Address Book") does nothing yet.
        if let node, Self.isHarmless(node) { return nil }
        let isOfNewForm = node.map { isOfUntouchedForm($0, used: used) } ?? false
        guard let unseen = [asked, isCalled].first(where: { DialogConsequencePolicy.saysItCommits($0) && (isOfNewForm || !wasShown($0, pictureTexts: pictureTexts)) }) else { return blindly(node, used: used) }
        // Adding and saving can be taken back. It has to be called just that, and there must be nothing left to choose.
        guard NameMatching.fit(asked, isCalled) == .same, DialogConsequencePolicy.canBeTakenBack(isCalled) else {
            return PressTargetPolicy.unseenDetail(unseen)
        }
        let more = asksForMore(besides: node, used: used)
        return more.isEmpty ? blindly(node, used: used) : PressTargetPolicy.asksForMoreDetail(unseen, more: more)
    }

    private static func isHarmless(_ node: AXNodeSnapshot) -> Bool {
        TargetResolver.isSwitch(node) || TargetResolver.isTab(role: node.role) || TargetResolver.isTextField(role: node.role) || TargetResolver.onlyOpens(role: node.role)
    }

    /// "Sort…" and then "OK", with no step for anything in between: whatever the button is called, nobody has looked at what
    /// it would agree to.
    private func blindly(_ node: AXNodeSnapshot?, used: [AXNodeSnapshot]) -> String? {
        guard let node, TargetResolver.normalizedRole(node.role) == "button" else { return nil }
        let unset = leftUnset(besides: node, used: used)
        return unset.isEmpty ? nil : PressTargetPolicy.unsetDetail(node.title, unset: unset)
    }

    /// What there is to set in a dialog that has come since the model looked, when no step has touched any of it. Empty for
    /// a dialog that only asks a question: its buttons are the answers, and a box to tick there says "do not ask again".
    private func leftUnset(besides button: AXNodeSnapshot, used: [AXNodeSnapshot]) -> [String] {
        guard isOfUntouchedForm(button, used: used) else { return [] }
        // A closed list always says something, and one without a name is nothing that could be asked for: the list of colour
        // sets over the colours that opened with it.
        let open = untouched(besides: button, used: used).filter { node in
            let role = TargetResolver.normalizedRole(node.role)
            return TargetResolver.holdsAChoice(node) && role != "button" && !(["popupbutton", "combobox"].contains(role) && ["", "(unlabeled)"].contains(node.title))
        }
        return open.count == 1 && TargetResolver.isSwitch(open[0]) ? [] : names(open)
    }

    /// A button of a dialog that has come since the model looked, in which there is something to write or to choose and no
    /// step has done so. That the window behind it has a button of the same name says nothing about this one.
    private func isOfUntouchedForm(_ button: AXNodeSnapshot, used: [AXNodeSnapshot]) -> Bool {
        isInPopup(button) && !wroteInNew && !stoodThere(button) && !used.contains(where: isInPopup) && untouched(besides: button, used: used).contains(where: TargetResolver.holdsAChoice)
    }

    /// What a screen that the model has not seen asks for besides this button: fields and choices that no step went to, or
    /// more buttons than the one that leads out. How many and which size have to be set before "Add".
    func asksForMore(besides button: AXNodeSnapshot?, used: [AXNodeSnapshot]) -> [String] {
        let rest = untouched(besides: button, used: used)
        var choices = rest.filter(TargetResolver.holdsAChoice)
        if choices.isEmpty { choices = rest.filter { TargetResolver.normalizedRole($0.role) == "button" } }
        if choices.count == 1, !TargetResolver.holdsAChoice(choices[0]) { return [] }
        return names(choices)
    }

    /// Why the same button is not pressed a second time in a reply, or nil when it may. "Next" and then "Next": the page in
    /// between has something to choose, and the model has not seen it.
    func refusal(toPressAgain node: AXNodeSnapshot, after last: AXNodeSnapshot?, used: [AXNodeSnapshot]) -> String? {
        guard let last, NameMatching.fit(last.title, node.title) == .same, !Self.isHarmless(node) else { return nil }
        let open = names(untouched(besides: node, used: used).filter { TargetResolver.holdsAChoice($0) && TargetResolver.normalizedRole($0.role) != "button" })
        return open.isEmpty ? nil : PressTargetPolicy.pageBeforeDetail(node.title, has: open)
    }

    private func names(_ nodes: [AXNodeSnapshot]) -> [String] {
        var told: Set<String> = []
        return nodes.map { $0.title == "(unlabeled)" ? $0.value ?? TargetResolver.describe(role: $0.role, title: "") : $0.title }.filter { told.insert($0).inserted }
    }

    /// What has come since the model looked and no step went to.
    private func untouched(besides button: AXNodeSnapshot?, used: [AXNodeSnapshot]) -> [AXNodeSnapshot] {
        func isUsed(_ node: AXNodeSnapshot) -> Bool { used.contains { $0.role == node.role && $0.title == node.title || PressTargetPolicy.samePlace($0.frame, node.frame) } }
        // It may come from another look at the same screen, with another number.
        func isTheButton(_ node: AXNodeSnapshot) -> Bool { button.map { $0.role == node.role && $0.title == node.title && PressTargetPolicy.samePlace($0.frame, node.frame) } ?? false }
        let onlyPopup = button.map(isInPopup) ?? false
        return visible.filter { !isTheButton($0) && $0.isEnabled != false && (!onlyPopup || isInPopup($0)) && !wasSeen($0) && !isUsed($0) }
    }
}

/// What a switch says after it was pressed (rule 2.9), in words that go on after "pressed Switch "Sound"".
enum SwitchPolicy {
    /// `now` is nil when the app does not say. `opened`: something came up instead, such as a question for a number.
    static func detail(was: Bool, now: Bool?, opened: Bool, role: String = "") -> (worked: Bool, words: String) {
        func name(_ on: Bool) -> String { on ? "on" : "off" }
        guard let now else { return (true, "") }
        if now != was { return (true, ", it is \(name(now)) now") }
        // One of a group, as "Color" beside "Gradient" and "Image": the chosen one stays chosen, and that is what was wanted.
        if was, !opened, ["button", "togglebutton", "radiobutton"].contains(TargetResolver.normalizedRole(role)) { return (true, ", it was on before and still is") }
        return opened ? (true, ". Something opened that comes first, it is still \(name(was))") : (false, ", but it is still \(name(was))")
    }

    static func secondPressDetail(_ what: String) -> String { "\(what) was already changed in this reply, so it was not pressed again" }
}
