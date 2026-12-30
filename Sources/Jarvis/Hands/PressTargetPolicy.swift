import CoreGraphics
import Foundation

// Decides whether a press may go ahead and where: which app is under the point, whether the control can be seen, and
// whether what is there now is still what was listed. Pure, so each rule is tested without a screen.

// MARK: - Where a control is

/// Where a control lies compared with the part of its window that shows.
public enum ControlPlace: String, Sendable, Equatable {
    case visible, below, above, beside
}

public enum PlacePolicy {
    /// Half of a control has to show, or this many points of a large one, before it counts as visible.
    static let enoughPoints: CGFloat = 24

    /// The part of `frame` that shows inside `clip`, or nil when too little of it does to be seen and pressed.
    public static func visiblePart(of frame: CGRect, in clip: CGRect) -> CGRect? {
        let part = frame.intersection(clip)
        guard !part.isNull, part.width >= 4, part.height >= 4 else { return nil }
        guard part.width >= min(frame.width * 0.5, enoughPoints), part.height >= min(frame.height * 0.5, enoughPoints) else { return nil }
        return part
    }

    public static func place(of frame: CGRect, in clip: CGRect) -> ControlPlace {
        if visiblePart(of: frame, in: clip) != nil { return .visible }
        if frame.midY >= clip.maxY || frame.maxY > clip.maxY { return .below }
        if frame.midY <= clip.minY || frame.minY < clip.minY { return .above }
        return .beside
    }

    /// The entry at the edge of a list that is longer than its window: macOS draws its arrow over what shows of it.
    static func isUnderArrow(_ frame: CGRect, in list: CGRect) -> Bool { frame.minY < list.minY - 2 || frame.maxY > list.maxY + 2 }

    /// Chromium browsers do not say where something further down is: they press it flat against the edge of the page, one
    /// pixel high, which reads as 1 on an ordinary screen and as 0 on a Retina one. Which edge, or nil for an ordinary
    /// place.
    public static func squeezed(_ frame: CGRect, in clip: CGRect) -> ControlPlace? {
        guard frame.width >= 4, frame.height >= 0, frame.height <= 1.5, clip.height > 8 else { return nil }
        if abs(frame.maxY - clip.maxY) <= 2 { return .below }
        if abs(frame.minY - clip.minY) <= 2 { return .above }
        return nil
    }

    /// The part of a window that shows, inside the scroll areas around a control. `boxes` goes from the control outwards.
    public static func clip(of boxes: [CGRect], screen: CGRect) -> CGRect {
        boxes.filter { $0.width >= 8 && $0.height >= 8 }.reduce(screen) { clip, box in
            let part = clip.intersection(box)
            return part.isNull ? CGRect(x: box.minX, y: box.minY, width: 0, height: 0) : part
        }
    }

    /// The `limit` nearest of the controls that do not show. Those as near come in the order they were read, which starts
    /// at the visible part. One control listed twice (a row and the link in it) counts once.
    public static func nearest(_ hidden: [AXNodeSnapshot], view: CGRect, limit: Int) -> [AXNodeSnapshot] {
        var byName: [String: [AXNodeSnapshot]] = [:]
        for node in hidden { byName[node.title, default: []].append(node) }
        func gap(_ node: AXNodeSnapshot) -> CGFloat { max(0, node.frame.midY - view.maxY, view.minY - node.frame.midY) }
        // A row far from the visible part can report another place than its cell, so the two are matched by name.
        func withoutTheirRows(_ nodes: [AXNodeSnapshot]) -> [AXNodeSnapshot] {
            let cells = nodes.filter { TargetResolver.normalizedRole($0.role).hasPrefix("cell") }.count
            let isRow = { (node: AXNodeSnapshot) in TargetResolver.normalizedRole(node.role).hasPrefix("row") || TargetResolver.normalizedRole(node.role).hasPrefix("outlinerow") }
            return cells > 0 && nodes.filter(isRow).count == cells ? nodes.filter { !isRow($0) } : nodes
        }
        return Array(byName.values.flatMap { SkillTargetFinder.withoutNested(withoutTheirRows($0)) }.sorted { (gap($0), $0.id) < (gap($1), $1.id) }.prefix(limit))
    }

    /// Where the scroll bar (0 top, 1 end) has to stand to bring something at `midY` to the middle of `view`, when it
    /// stands at `value` now and `hidden` points of the content do not fit.
    public static func scrollValue(now value: Double, midY: CGFloat, view: CGRect, hidden: CGFloat) -> Double {
        guard hidden > 1 else { return value }
        return min(1, max(0, value + Double((midY - view.midY) / hidden)))
    }

    /// The bar value to try while `hidden` is not known yet: half of the way that is left.
    public static func probeValue(now value: Double, midY: CGFloat, view: CGRect) -> Double {
        midY > view.midY ? value + (1 - value) / 2 : value / 2
    }

    /// How many points do not fit, from how far something moved when the bar went from one value to another. Lists report
    /// their own height in different ways, so it is measured. nil when the two say nothing.
    public static func hiddenLength(from: (value: Double, y: CGFloat), to: (value: Double, y: CGFloat)) -> CGFloat? {
        let turned = to.value - from.value, moved = from.y - to.y
        guard abs(turned) > 0.0005, abs(moved) >= 1, (turned > 0) == (moved > 0) else { return nil }
        return moved / CGFloat(turned)
    }
}

/// The order in which what does not show is read: from the visible part outwards, two steps down for each step up, and
/// what is inside something before the next thing. Reading stops after a short time, so the nearest come first.
struct FurtherQueue<Item> {
    /// Both are taken from the end. `below` is turned round when reading starts.
    private var below: [Item] = []
    private var above: [Item] = []
    private var started = false
    private var taken = 0

    /// `items` in the order of the page.
    mutating func add(_ items: [Item], _ place: ControlPlace) {
        if place == .above { above += items } else { below += started ? items.reversed() : items }
    }

    mutating func next() -> Item? {
        if !started { below.reverse(); started = true }
        taken += 1
        return taken % 3 == 0 ? above.popLast() ?? below.popLast() : below.popLast() ?? above.popLast()
    }
}

// MARK: - Which app is under a point

/// What is under a point on screen now.
public struct PointReading: Sendable, Equatable {
    /// The process whose control accessibility finds there. nil when it did not say.
    public var elementPID: pid_t?
    /// That process only draws for another app: web content, an open or save panel.
    public var elementIsHelper: Bool
    /// The app that owns the top window there. nil when no window is there.
    public var windowPID: pid_t?

    public init(elementPID: pid_t?, elementIsHelper: Bool = false, windowPID: pid_t?) {
        self.elementPID = elementPID
        self.elementIsHelper = elementIsHelper
        self.windowPID = windowPID
    }
}

public enum PointOwner: Sendable, Equatable {
    case wanted
    case other(pid_t)
    /// Neither accessibility nor the window list says.
    case unknown
}

public enum PressTargetPolicy {
    /// Whether the app under a point is the one a step is for.
    public static func owner(_ now: PointReading, wanted: pid_t) -> PointOwner {
        guard wanted > 0 else { return .unknown }
        if let element = now.elementPID {
            if element == wanted { return .wanted }
            guard now.elementIsHelper else { return .other(element) }
            // A helper's own window (a save panel) belongs to the app it was opened from; other helpers draw into
            // the window of their app.
            guard let window = now.windowPID, window != element else { return .wanted }
            return window == wanted ? .wanted : .other(window)
        }
        guard let window = now.windowPID else { return .unknown }
        return window == wanted ? .wanted : .other(window)
    }

    /// The app a step is for: the one the model saw, unless an earlier step of the same reply went to another one.
    public static func stepApp(seen: pid_t, front: pid_t, screenChangedByStep: Bool) -> pid_t {
        seen > 0 && !screenChangedByStep ? seen : front
    }

    /// The app a click at a point is for. A point on a listed control belongs to the listed app. Anywhere else it is
    /// for the app that was there when the picture was taken, which can be the Dock or a second window.
    public static func clickApp(listedControl: Bool, seen: pid_t, thereThen: pid_t?) -> pid_t {
        listedControl ? seen : (thereThen ?? seen)
    }

    /// Whether a listed control is what showed at a place. Another window can cover it, and with the Desktop shown nothing
    /// covers it and it still is not there: its window is pushed aside, and macOS goes on naming the old place for it.
    static func showedListedApp(seen: pid_t, thereThen: pid_t?, isSystemPanel: (pid_t) -> Bool, isOnDesktop: () -> Bool) -> Bool {
        guard let thereThen else { return !isOnDesktop() }
        return thereThen == seen || isSystemPanel(thereThen)
    }

    /// Finder's Desktop is a scroll area with a group in it, both as large as the screen. What lies on it is in that group.
    static func isDesktopItem(role: String?) -> Bool {
        guard let role, !role.isEmpty else { return false }
        return !["AXScrollArea", "AXGroup", "AXList", "AXWindow", "AXApplication"].contains(role)
    }

    /// The app that owns the top window at `point`. Benson's own windows are skipped, and so are the see-through ones
    /// that macOS and other tools stretch over a whole display above the normal windows.
    public static func topWindow(
        at point: CGPoint, in windows: [BrowserPageAgent.ScreenWindow], own: pid_t, displays: [CGRect]
    ) -> pid_t? {
        windows.first { window in
            guard window.ownerPID != own, window.alpha > 0, window.bounds.contains(point) else { return false }
            guard !BrowserPageAgent.coveringLayers.contains(window.layer) else { return true }
            return !displays.contains { spans(window.bounds, $0) }
        }?.ownerPID
    }

    private static func spans(_ window: CGRect, _ display: CGRect) -> Bool {
        let part = window.intersection(display)
        return !part.isNull && display.width > 0 && display.height > 0
            && part.width * part.height >= 0.9 * display.width * display.height
    }

    // MARK: Is it still the same control

    /// The same control, a counter in its name aside ("Inbox (3)" and "Inbox (4)").
    public static func sameName(_ a: String, _ b: String) -> Bool {
        if NameMatching.fit(a, b) == .same { return true }
        let x = NameMatching.plain(a), y = NameMatching.plain(b)
        let bare = SkillTargetFinder.withoutCounts(x)
        return bare.contains(where: \.isLetter) && bare == SkillTargetFinder.withoutCounts(y)
    }

    /// The one control in a fresh list that `seen` can be: same kind and name, and the same row when the list says it. The
    /// signs in its name may have changed. nil when there is none, or when several could be meant.
    /// `isAnother`: it was listed beside `seen` under the same name. While a panel is drawn anew, the only "Close" left is
    /// that of the window.
    public static func refind(_ seen: AXNodeSnapshot, in fresh: [AXNodeSnapshot], isAnother: (AXNodeSnapshot) -> Bool = { _ in false }) -> AXNodeSnapshot? {
        guard seen.title != "(unlabeled)", !seen.title.isEmpty else { return nil }
        let role = TargetResolver.normalizedRole(seen.role)
        let named = fresh.filter { TargetResolver.normalizedRole($0.role) == role && !isAnother($0) }
        for same in [{ NameMatching.fit($0, seen.title) == .same }, { sameName($0, seen.title) }, { NameMatching.differsOnlyInSigns($0, seen.title) }] as [(String) -> Bool] {
            var hits = named.filter { same($0.title) }
            if hits.count > 1, let context = seen.context, !context.isEmpty { hits = hits.filter { $0.context == context } }
            if hits.count == 1 { return hits[0] }
            if hits.count > 1 { return nil }
        }
        return nil
    }

    /// The controls that were listed beside `seen` under its name, or under one that differs from it in signs alone.
    static func namesakes(of seen: AXNodeSnapshot, in listed: some Sequence<AXNodeSnapshot>) -> [AXNodeSnapshot] {
        listed.filter { node in
            node.id != seen.id && TargetResolver.normalizedRole(node.role) == TargetResolver.normalizedRole(seen.role)
                && (sameName(node.title, seen.title) || NameMatching.differsOnlyInSigns(node.title, seen.title))
        }
    }

    /// A click aimed at a control that moved goes along with it, at the same place inside it.
    public static func movedPoint(_ point: CGPoint, from old: CGRect, to new: CGRect) -> CGPoint {
        guard new.width > 0, new.height > 0 else { return point }
        func along(_ p: CGFloat, _ oldMin: CGFloat, _ oldLength: CGFloat, _ newMin: CGFloat, _ newLength: CGFloat) -> CGFloat {
            // Same size: the same distance from its corner. Another size: the same share of it.
            let offset = abs(oldLength - newLength) <= 2 || oldLength <= 0 ? p - oldMin : (p - oldMin) / oldLength * newLength
            let inset = min(2, newLength / 4)
            return newMin + min(max(offset, inset), newLength - inset)
        }
        return CGPoint(
            x: along(point.x, old.minX, old.width, new.minX, new.width),
            y: along(point.y, old.minY, old.height, new.minY, new.height)
        )
    }

    /// The listed control a click at `point` was aimed at: the smallest one there. A menu or dialog that was open covers
    /// what lies behind it, so where one was only its own controls count.
    public static func listedControl(at point: CGPoint, in seen: [AXNodeSnapshot], popups: [OpenPopup] = [], inPopup: Set<Int> = []) -> AXNodeSnapshot? {
        let isPopup = popups.contains { $0.frame.contains(point) }
        return seen.filter { $0.w > 0 && $0.h > 0 && $0.frame.contains(point) && (!isPopup || inPopup.contains($0.id)) }.min { $0.w * $0.h < $1.w * $1.h }
    }

    // MARK: Things that lie over each other

    /// Another thing of the app is on top, as pictures and boxes on a slide lie over each other: neither a part of the
    /// control, nor something that the control is a part of.
    static func liesOver(_ top: CGRect, _ control: CGRect) -> Bool { !top.isEmpty && !isWithin(control, top) && !isWithin(top, control) }

    private static func isWithin(_ part: CGRect, _ whole: CGRect) -> Bool {
        let both = part.intersection(whole)
        return !both.isNull && both.width * both.height >= part.width * part.height * 0.95
    }

    /// The place on a control closest to `point` where the app says that a click goes to the control itself. `topAt`: the
    /// frame of what is on top at a point.
    static func freePlace(on control: CGRect, near point: CGPoint, topAt: (CGPoint) -> CGRect?) -> CGPoint? {
        let shares: [CGFloat] = [0.5, 0.25, 0.75, 0.06, 0.94]
        let places = shares.flatMap { x in shares.map { CGPoint(x: control.minX + control.width * x, y: control.minY + control.height * $0) } }
        return places.sorted { hypot($0.x - point.x, $0.y - point.y) < hypot($1.x - point.x, $1.y - point.y) }.first { topAt($0).map { !$0.isEmpty && isWithin($0, control) } == true }
    }

    /// A model that gives the very middle of a control has it from the list, and means the control and not that spot. The
    /// list gives places in whole pixels of the picture, which can be half as fine as the screen. To write on a slide it does
    /// not matter where in the box a double click goes, as long as it goes there.
    static func meansTheControl(_ point: CGPoint, _ control: AXNodeSnapshot, isDouble: Bool, inPage: Bool) -> Bool {
        hypot(point.x - control.center.x, point.y - control.center.y) <= 3 || isDouble && !inPage && TargetResolver.isTextField(role: control.role)
    }

    /// Two frames count as the same place within this many points.
    static let samePlaceTolerance: CGFloat = 2

    public static func samePlace(_ a: CGRect, _ b: CGRect) -> Bool {
        abs(a.minX - b.minX) <= samePlaceTolerance && abs(a.minY - b.minY) <= samePlaceTolerance
            && abs(a.width - b.width) <= samePlaceTolerance && abs(a.height - b.height) <= samePlaceTolerance
    }

    // MARK: Words for the model

    /// Fixed words, so that a refusal can be recognised on its way through the orchestrator.
    public static let refusedMark = "nothing was pressed"

    public static func isRefusal(_ detail: String) -> Bool { detail.contains(refusedMark) }

    private static let goneMark = "is no longer there"

    /// A control that went away may be found again in a fresh list or in the picture. Any other refusal is final.
    public static func isFinal(_ detail: String) -> Bool { isRefusal(detail) && !detail.contains(goneMark) }

    public static func otherAppDetail(wanted: String, there: String) -> String {
        let app = there.isEmpty ? "Another app" : there
        return "\(app) is in front of \(wanted.isEmpty ? "the app" : wanted) at that place, so \(refusedMark). Bring \(wanted.isEmpty ? "it" : wanted) forward or move the other window first."
    }

    public static func goneDetail(_ what: String) -> String {
        "\(what.isEmpty ? "The control" : what) \(goneMark), so \(refusedMark). Look at the screen again."
    }

    /// An entry of the open list that does not show has no place for a click. `wasAsked`: the app did not take the press.
    static func furtherInListDetail(_ what: String, wasAsked: Bool = false) -> String {
        "where \(what) is in the open list is not known, so \(refusedMark). " + (wasAsked ? "The app did not choose it when asked: scroll to it in the list and click it." : "`press` with its name chooses it.")
    }

    /// In full screen a browser hides its tabs until the pointer goes to the top. They take a press all the same, and it only
    /// shows another page. A page can have tabs of its own, and those are scrolled to like everything else in it.
    static func takesAPressUnseen(role: String, isInPage: Bool) -> Bool { !isInPage && TargetResolver.isTab(role: role) }

    public static func outOfReachDetail(_ what: String) -> String {
        "\(what.isEmpty ? "The control" : what) is outside the visible part of the window and could not be scrolled into view, so \(refusedMark)."
    }

    /// `similar`: the names there are that share a word with it. Which one is meant, if any, is for the model to say.
    /// `nothingCame`: the step before it opened nothing.
    public static func notThereDetail(asked: String, similar: [String], nothingCame: Bool = false) -> String {
        "no control or text on screen is called \"\(asked.prefix(60))\", so \(refusedMark)."
            + (similar.isEmpty ? "" : " There is: \(similar.map { "\"\($0.prefix(60))\"" }.joined(separator: ", ")).")
            + (nothingCame ? " Nothing opened after the step before it. If this was for a question, the app did not ask it, so it is not needed." : "")
    }

    public static func greyedOutDetail(_ what: String) -> String {
        "\(what) is greyed out, so \(refusedMark). Something else may have to be done first."
    }

    /// `by`: the name of the menu or dialog, in quotation marks.
    public static func coveredDetail(by over: String) -> String { "\(over) lies over it, so \(refusedMark). Close that first." }

    /// The words leave no doubt that no permission is missing: the model only has to look (rule 2.8).
    public static func unseenDetail(_ name: String) -> String {
        "\(refusedMark) yet: \"\(name.prefix(60))\" came on a screen you had not seen. Now you see it: if this is what the user asked for, press it without asking."
    }

    public static func asksForMoreDetail(_ name: String, more: [String]) -> String {
        "\(refusedMark): \"\(name.prefix(60))\" is on a new screen, which also has \(more.prefix(4).map { "\"\($0.prefix(60))\"" }.joined(separator: ", ")). Set what the request needs first."
    }

    public static func pageBeforeDetail(_ name: String, has open: [String]) -> String {
        "\(refusedMark) a second time: the page before \"\(name.prefix(60))\" has \(open.prefix(6).map { "\"\($0.prefix(60))\"" }.joined(separator: ", ")). Now you see it: set what the request needs, then press it."
    }

    /// `unset`: what there is to set in the dialog and no step has touched.
    public static func unsetDetail(_ name: String, unset: [String]) -> String {
        "\(refusedMark): \"\(name.prefix(60))\" is in a dialog that has just come up, with \(unset.prefix(6).map { "\"\($0.prefix(60))\"" }.joined(separator: ", ")), and no step has set any of them. Now you see it: set what the request needs, then press it."
    }

    /// The same for text read from a picture, where nothing else tells the places apart.
    public static func severalPlacesDetail(asked: String, count: Int) -> String {
        "\(count) places on screen say \"\(asked.prefix(60))\", so \(refusedMark). Give `near` with text beside the right one, or click its place."
    }

    /// Names same-scoring controls and how to tell them apart, `limit` at most.
    public static func severalDetail(asked: String, controls: [(name: String, near: String?)], limit: Int = 6) -> String {
        let shown = controls.prefix(limit).map { control in
            control.name + (control.near.map { " near \"\($0.prefix(50))\"" } ?? "")
        }
        let more = controls.count > shown.count ? ", and \(controls.count - shown.count) more" : ""
        return "\(controls.count) controls match \"\(asked.prefix(60))\": \(shown.joined(separator: ", "))\(more). So \(refusedMark). Give the full name, the role, the id, or `near` with text beside the right one."
    }
}

extension AXNodeSnapshot {
    public var frame: CGRect { CGRect(x: x, y: y, width: w, height: h) }

    /// The same control with another number, or in another place.
    func with(id newID: Int? = nil, frame new: CGRect? = nil) -> AXNodeSnapshot {
        var node = AXNodeSnapshot(
            id: newID ?? id, role: role, title: title, value: value,
            x: new.map { Int($0.minX) } ?? x, y: new.map { Int($0.minY) } ?? y,
            w: new.map { Int($0.width) } ?? w, h: new.map { Int($0.height) } ?? h,
            isFocused: isFocused, isEnabled: isEnabled, isSelected: isSelected, isExpanded: isExpanded, context: context
        )
        (node.isOutOfView, node.hint) = (isOutOfView, hint)
        return node
    }
}

/// A listed control just before it is pressed.
public enum ReadyControl: Sendable {
    /// It is there and shows. The node says where it is now.
    case ready(AXNodeSnapshot)
    /// It is gone or cannot be reached. The words are for the model.
    case refused(String)
}
