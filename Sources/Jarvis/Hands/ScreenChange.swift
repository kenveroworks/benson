import CoreGraphics
import Foundation

// What is different between two looks, and what of it says something. The same rules as `ScreenChange.cs` and
// `ScreenWatch.cs` on Windows and Linux.

// MARK: - What moves by itself

/// Places that say something else again and again while nobody does anything: a clock, a counter, a changing advert
/// (rule 1.7). Seen twice, they no longer count as an answer, as news or as a reason to look again.
public struct OwnMovement: Sendable {
    private static let times = 2
    private var spots: [(item: ScreenDigest.Item, times: Int)] = []

    public init() {}

    /// The same line, and one mostly over the other: a text that counts gets wider and narrower, and moves with that.
    static func sameSpot(_ a: ScreenDigest.Item, _ b: ScreenDigest.Item) -> Bool {
        a.role == b.role && abs(a.y - b.y) <= 4 && abs(a.h - b.h) <= 4 && Double(min(a.x + a.w, b.x + b.w) - max(a.x, b.x)) >= 0.5 * Double(min(a.w, b.w))
    }

    /// To be fed with looks between which nothing was pressed or typed.
    public mutating func note(before: ScreenDigest, now: ScreenDigest) {
        guard before.app == now.app else { spots = []; return }
        func says(_ item: ScreenDigest.Item) -> [String] { [item.role, item.title, item.value] }
        let said = Set(before.items.map(says)), saysNow = Set(now.items.map(says))
        let went = before.items.filter { !saysNow.contains(says($0)) }
        for item in now.items where !said.contains(says(item)) && went.contains(where: { Self.sameSpot($0, item) }) {
            if let i = spots.firstIndex(where: { Self.sameSpot($0.item, item) }) { spots[i] = (item, spots[i].times + 1) } else { spots.append((item, 1)) }
        }
    }

    func movesByItself(_ item: ScreenDigest.Item) -> Bool { spots.contains { $0.times >= Self.times && Self.sameSpot($0.item, item) } }
}

// MARK: - What a step brought

/// What came after a step, from the looks since then. Only what ARRIVES is its answer: a control or words that were not
/// in every look since the step. So a list that is emptied and comes back shorter has answered once it is back.
struct StepAnswer: Sendable {
    /// Right before the step.
    let before: ScreenDigest
    private let pressed: ScreenDigest.Item?
    /// What has been there in every look since.
    private var stayed: Set<String>

    init(before: ScreenDigest, pressed: ScreenDigest.Item?) {
        self.before = before
        self.pressed = pressed
        stayed = Self.names(before)
    }

    /// The same step, seen from a later look.
    func starting(at look: ScreenDigest) -> StepAnswer { StepAnswer(before: look, pressed: pressed) }

    private static func names(_ screen: ScreenDigest) -> Set<String> { Set(screen.items.lazy.map(\.name)).union(screen.otherNames) }

    /// To be told every look since the step.
    mutating func note(_ now: ScreenDigest) { if !now.isPartial { stayed.formIntersection(Self.names(now)) } }

    /// The page was used, and this belongs to the browser around it: a tab that shows that it is loading, a bubble that
    /// closed.
    private func isAroundPage(_ item: ScreenDigest.Item) -> Bool { before.hasPage && pressed?.inPage == true && !item.inPage && !item.inPopup }

    private func isPressed(_ item: ScreenDigest.Item) -> Bool { pressed.map { $0.role == item.role && $0.title == item.title && ScreenChange.samePlace($0, item) } ?? false }

    /// The step brought controls or words: they were not there before it, or they were gone in between.
    func hasBrought(_ now: ScreenDigest, ignoring: OwnMovement) -> Bool {
        now.items.contains { item in
            !item.title.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && !stayed.contains(item.name) && !ignoring.movesByItself(item)
                && !(isAroundPage(item) && before.items.contains { OwnMovement.sameSpot($0, item) })
        }
    }

    /// Things only went away, or the only difference is around the page that was used. What the step brings is still to come.
    func onlyClosed(_ now: ScreenDigest, ignoring: OwnMovement, earlier: [ScreenDigest]) -> Bool {
        if ScreenChange.onlyCameBack(before: before, now: now, earlier: earlier, ignoring: ignoring) { return true }
        guard before.app == now.app, !hasBrought(now, ignoring: ignoring) else { return false }
        let onlyAround = !ScreenChange.between(before, now, ignoring: ignoring).isEmpty && ScreenChange.between(before, now, ignoring: ignoring, leavingOut: isAroundPage).isEmpty
        return onlyAround || ScreenChange.onlyClosed(before: before, now: now, ignoring: ignoring, leavingOut: isAroundPage, isPressed: isPressed)
    }

    func isStillLoading(_ now: ScreenDigest, seen: ScreenDigest, ignoring: OwnMovement) -> Bool {
        !hasBrought(now, ignoring: ignoring) && ScreenChange.isStillLoading(seen: seen, now: now, ignoring: ignoring)
    }
}

// MARK: - What came and went

/// Controls are told apart by what they are and what they are called, so scrolling or resizing alone brings nothing new.
public struct ScreenDifference: Sendable, Equatable {
    /// From top to bottom, each name once.
    let appeared: [ScreenDigest.Item]
    let gone: [ScreenDigest.Item]
    /// Text outside controls.
    let newText: [String]
    let goneText: [String]
    /// Controls that hold or show something else now, as they are now: a box that is ticked, a field that is filled.
    let updated: [ScreenDigest.Item]
    /// Cells of a sheet that say something else now, "" for one that is empty now.
    var cells: [CellAddress: String] = [:]

    public var isEmpty: Bool { appeared.isEmpty && gone.isEmpty && newText.isEmpty && goneText.isEmpty && updated.isEmpty && cells.isEmpty }

    var bringsAnything: Bool { !(appeared.isEmpty && newText.isEmpty) }

    var withoutGone: ScreenDifference {
        ScreenDifference(appeared: appeared, gone: [], newText: newText, goneText: [], updated: updated, cells: cells.filter { !$0.value.isEmpty })
    }

    /// Without what stands where it stood and says the same with another sign.
    var withoutOtherSigns: ScreenDifference {
        func isIt(_ a: ScreenDigest.Item, _ b: ScreenDigest.Item) -> Bool { OwnMovement.sameSpot(a, b) && ScreenChange.saysTheSame(a.title, b.title) }
        return ScreenDifference(
            appeared: appeared.filter { now in !gone.contains { isIt($0, now) } }, gone: gone.filter { was in !appeared.contains { isIt($0, was) } },
            newText: newText.filter { now in !goneText.contains { ScreenChange.saysTheSame($0, now) } },
            goneText: goneText.filter { was in !newText.contains { ScreenChange.saysTheSame($0, was) } }, updated: updated, cells: cells
        )
    }

    /// One or two controls got another name where they stand, and no words came or went: a tab that adds how much memory it
    /// takes is still that tab. `byItself`: nothing was done lately, so words may change as well, as an advert does.
    func isOnlyRenamed(byItself: Bool) -> Bool {
        guard cells.isEmpty, appeared.count == gone.count, appeared.count <= 2, byItself || newText.isEmpty && goneText.isEmpty else { return false }
        return appeared.allSatisfy { now in
            gone.contains { was in
                was.role == now.role && (byItself ? was.frame.contains(now.center) && now.frame.contains(was.center) : ScreenChange.samePlace(was, now))
            }
        }
    }
}

public enum ScreenChange {
    /// So many controls gone at once, with nothing in their place, is a screen that is still loading.
    static let manyGone = 3
    /// After this long without input, what changes does so by itself.
    static let untouchedMs = 4_000
    private static let textRoles: Set<String> = ["textfield", "textarea", "combobox", "searchfield"]

    static func samePlace(_ a: ScreenDigest.Item, _ b: ScreenDigest.Item) -> Bool {
        abs(a.x - b.x) <= 1 && abs(a.y - b.y) <= 1 && abs(a.w - b.w) <= 2 && abs(a.h - b.h) <= 2
    }

    /// `leavingOut`: what is not looked at.
    static func between(
        _ before: ScreenDigest, _ now: ScreenDigest, ignoring: OwnMovement = OwnMovement(), leavingOut: (ScreenDigest.Item) -> Bool = { _ in false }
    ) -> ScreenDifference {
        func inOrder(_ screen: ScreenDigest) -> [ScreenDigest.Item] {
            screen.items.filter { !ignoring.movesByItself($0) && !leavingOut($0) }.sorted { ($0.y, $0.x, $0.title) < ($1.y, $1.x, $1.title) }
        }
        let old = inOrder(before), current = inOrder(now)
        /// Those whose name the other list does not have.
        func only(_ items: [ScreenDigest.Item], notIn other: [ScreenDigest.Item], or others: Set<String>, controls: Bool) -> [ScreenDigest.Item] {
            var known = Set(other.lazy.filter { $0.isControl == controls }.map(\.name))
            if controls { known.formUnion(others) }
            return items.filter { $0.isControl == controls && (controls || !$0.title.isEmpty) && known.insert($0.name).inserted }
        }
        let known = Dictionary(grouping: old.lazy.filter(\.isControl), by: \.name).filter { $0.value.count == 1 }
        return ScreenDifference(
            appeared: only(current, notIn: old, or: before.otherNames, controls: true), gone: only(old, notIn: current, or: now.otherNames, controls: true),
            newText: only(current, notIn: old, or: [], controls: false).map(\.title), goneText: only(old, notIn: current, or: [], controls: false).map(\.title),
            updated: current.filter { item in
                guard item.isControl, let was = known[item.name]?.first else { return false }
                return was.value != item.value || was.isSelected != item.isSelected || was.isExpanded != item.isExpanded || was.isEnabled != item.isEnabled
            },
            cells: cellsChanged(before, now)
        )
    }

    /// A sheet that was scrolled shows other cells, and none of them has changed for that.
    private static func cellsChanged(_ before: ScreenDigest, _ now: ScreenDigest) -> [CellAddress: String] {
        guard before.app == now.app, before.window == now.window, before.shownCells == now.shownCells else { return [:] }
        return Dictionary(uniqueKeysWithValues: Set(before.cells.keys).union(now.cells.keys).filter { before.cells[$0] != now.cells[$0] }.map { ($0, now.cells[$0] ?? "") })
    }

    /// Things only went away or were greyed out and nothing came: a menu that closed over its command, a page that was
    /// emptied, a dialog that cannot be used while the app works on it. That is half an answer, because what the command
    /// brings comes after it. `isPressed`: the control that was pressed. A box that shows its tick is no answer to the list
    /// that it empties.
    static func onlyClosed(
        before: ScreenDigest, now: ScreenDigest, ignoring: OwnMovement = OwnMovement(), leavingOut: (ScreenDigest.Item) -> Bool = { _ in false },
        isPressed: (ScreenDigest.Item) -> Bool = { _ in false }
    ) -> Bool {
        let change = between(before, now, ignoring: ignoring, leavingOut: leavingOut)
        if change.isEmpty || change.bringsAnything || !change.cells.isEmpty || othersStayed(change.gone, now) { return false }
        let hasGone = !(change.gone.isEmpty && change.goneText.isEmpty), wereOpen = before.items.filter { $0.isExpanded == true }
        func hasClosed(_ item: ScreenDigest.Item) -> Bool { item.isExpanded != true && wereOpen.contains { $0.name == item.name && $0.value == item.value } }
        return change.updated.allSatisfy { hasClosed($0) || !$0.isEnabled || hasGone && isPressed($0) }
    }

    /// Some of a column went away and others of it stayed: a list that is shorter now, which is the answer. When the whole
    /// column is gone, its place is empty and something may still come there. A window that was read in part does not say what
    /// is gone.
    private static func othersStayed(_ gone: some Sequence<ScreenDigest.Item>, _ now: ScreenDigest) -> Bool {
        !now.isPartial && gone.contains { went in !went.inPopup && now.items.contains { $0.role == went.role && abs($0.x - went.x) <= 2 && abs($0.w - went.w) <= 2 && abs($0.h - went.h) <= 2 } }
    }

    static func isSameWindow(_ a: ScreenDigest, _ b: ScreenDigest) -> Bool { a.app == b.app && saysTheSame(a.window, b.window) }

    /// The words are the same, and only the signs around them are not: a title with a mark that turns while something
    /// works, a dot for what is not saved yet.
    static func saysTheSame(_ a: String, _ b: String) -> Bool {
        if a == b { return true }
        func words(_ text: String) -> String { text.filter { $0.isLetter || $0.isNumber } }
        let said = words(a)
        return !said.isEmpty && said == words(b)
    }

    /// The dialog that was in front has closed, and the window behind it is as it was. What the dialog leads to may still
    /// come: the next one of its kind, or a question. `earlier`: windows as they were when they were last in front.
    static func onlyCameBack(before: ScreenDigest, now: ScreenDigest, earlier: [ScreenDigest], ignoring: OwnMovement = OwnMovement()) -> Bool {
        guard !isSameWindow(before, now), let was = earlier.last(where: { isSameWindow($0, now) }) else { return false }
        return !between(was, now, ignoring: ignoring).bringsAnything
    }

    /// Whether the screen has changed so much since the model saw it that an answer to it is of no use (rule 7): controls
    /// came or went, a dialog opened, another app is in front. A clock that ticks or a message that goes away is not that.
    /// `sinceInputMs`: how long ago Benson last pressed or typed.
    public static func makesOutdated(seen: ScreenDigest, now: ScreenDigest, ignoring: OwnMovement, sinceInputMs: Int) -> Bool {
        guard !now.isPartial else { return false }
        if now.app != seen.app || now.popups.count > seen.popups.count { return true }
        let change = between(seen, now, ignoring: ignoring).withoutOtherSigns
        if !(change.appeared.isEmpty && change.gone.isEmpty), !change.isOnlyRenamed(byItself: sinceInputMs > untouchedMs), !isOnlyInTheTabBar(change, seen, now) { return true }
        // Text that is new where there was none: a page that fills up. Text that changes in its place is not.
        let new = Set(change.newText)
        return now.items.filter { item in !item.isControl && new.contains(item.title) && !seen.items.contains { OwnMovement.sameSpot($0, item) } }.count >= 2
    }

    /// One button came or went beside the tabs of the window, such as the one for a new tab, which some apps show only while
    /// the pointer is there. The tabs and what is under them are as they were.
    private static func isOnlyInTheTabBar(_ change: ScreenDifference, _ seen: ScreenDigest, _ now: ScreenDigest) -> Bool {
        let moved = change.appeared + change.gone
        guard moved.count == 1, let button = moved.first, !button.inPage, !button.inPopup, TargetResolver.isPlainButton(role: button.role) else { return false }
        return [seen, now].allSatisfy { screen in screen.items.contains { !$0.inPage && TargetResolver.isTab(role: $0.role) && abs($0.center.y - button.center.y) <= 6 } }
    }

    /// Whether the screen has answered a step. After a press, the pressed control taking the focus or the selection says
    /// only that it was pressed. The focus going to a text field is an answer, but not that another field has lost it.
    static func answered(before: ScreenDigest, now: ScreenDigest, byPress: Bool, ignoring: OwnMovement = OwnMovement()) -> Bool {
        guard isSameWindow(before, now), before.popups.count == now.popups.count, before.hasSameCells(as: now) else { return true }
        func compared(_ screen: ScreenDigest) -> Set<ScreenDigest.Item> {
            Set(screen.items.lazy.filter { !ignoring.movesByItself($0) }.map { item in
                guard byPress else { return item }
                var item = item
                item.isSelected = false
                item.isFocused = false
                return item
            })
        }
        if compared(before) != compared(now) { return true }
        guard byPress, let field = now.items.first(where: { $0.isFocused && textRoles.contains(TargetResolver.normalizedRole($0.role)) }) else { return false }
        return !before.items.contains { $0.isFocused && samePlace($0, field) }
    }

    /// Where only the focus or the selection is different: the highlight there says that something was pressed, no more.
    static func highlights(before: ScreenDigest, now: ScreenDigest) -> [CGRect] {
        before.items.symmetricDifference(now.items).filter { $0.isSelected || $0.isFocused }.map(\.frame)
    }

    /// Controls went away and nothing has come in their place (rule 1.6). A menu or dialog that closed does not count, and
    /// in a browser only the page does, because the tabs and buttons around it always stay.
    static func isStillLoading(seen: ScreenDigest, now: ScreenDigest, ignoring: OwnMovement = OwnMovement()) -> Bool {
        guard seen.app == now.app else { return !now.items.contains(where: \.isControl) }
        func inside(_ screen: ScreenDigest) -> [ScreenDigest.Item] {
            screen.items.filter { !ignoring.movesByItself($0) && (!seen.hasPage || $0.inPage) }
        }
        let before = inside(seen), current = inside(now)
        let had = Set(before.lazy.filter { $0.isControl && !$0.inPopup }.map(\.name)), has = Set(current.lazy.filter(\.isControl).map(\.name))
        let gone = had.subtracting(has).subtracting(now.otherNames).count
        guard gone > 0, has.isSubset(of: had.union(seen.otherNames)) else { return false }
        guard gone >= manyGone || gone * 2 > had.count, !othersStayed(before.filter { $0.isControl && !$0.inPopup && !has.contains($0.name) && !now.otherNames.contains($0.name) }, now) else { return false }
        return Set(current.lazy.filter { !$0.isControl }.map(\.name)).isSubset(of: before.lazy.filter { !$0.isControl }.map(\.name))
    }
}
