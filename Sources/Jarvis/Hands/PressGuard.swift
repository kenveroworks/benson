import AppKit
import ApplicationServices
import Foundation

// The live side of `PressTargetPolicy`: finds a listed control again just before it is pressed, scrolls to it, and
// checks which app is under the point.

/// Where a click at a point has to go.
public enum ClickAim: Sendable, Equatable {
    /// `note` says when the click went along with a control that had moved.
    case go(CGPoint, note: String?)
    case refused(String)
}

extension AccessibilityEngine {

    // MARK: - The control

    /// Finds control `id` again: where it is now when it moved, the same one in a fresh list when the app drew it
    /// anew, scrolled to when it is outside the visible part of its window. Its id then stands for what was found.
    public func makeReady(
        id: Int, scroll: Bool = true, forPress: Bool = false, privacyShieldEnabled: Bool = true, excludedAppNames: Set<String> = []
    ) -> ReadyControl {
        // A page read by Benson's browser extension finds and scrolls to its own controls.
        if let page = BrowserPageAgent.shared.listed(id: id) { return .ready(page.node) }
        guard let known = lock.withLock({ snapshotCache[id].flatMap { node in elementCache[id].map { (node: node, element: $0) } } }) else {
            return .refused(PressTargetPolicy.goneDetail("Control #\(id)"))
        }
        let seen = known.node
        let what = TargetResolver.describe(role: seen.role, title: seen.title, redactSecrets: privacyShieldEnabled)
        var refound = false
        func findAgain() -> Bool {
            guard !refound else { return false }
            refound = true
            return adoptAgain(seen, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames)
        }
        if !isStill(seen, known.element), !findAgain() { return .refused(PressTargetPolicy.goneDetail(what)) }
        if seen.isOutOfView { return forPress ? .ready(seen) : .refused(PressTargetPolicy.furtherInListDetail(what)) }
        for _ in 0..<2 {
            guard let (element, box) = lock.withLock({ elementCache[id].map { ($0, boxCache[id]) } }) else { break }
            let clip = liveClip(box)
            // Without a size it is gone, unless a browser only means that it is further down.
            guard let frame = frameAttr(element), (frame.width >= 1 && frame.height >= 1) || PlacePolicy.squeezed(frame, in: clip) != nil else {
                if findAgain() { continue }
                return .refused(PressTargetPolicy.goneDetail(what))
            }
            var part = PlacePolicy.visiblePart(of: frame, in: clip)
            if part == nil, forPress, PressTargetPolicy.takesAPressUnseen(role: seen.role, isInPage: isInPage(id: id)) {
                var tab = seen
                tab.isOutOfView = true
                return .ready(tab)
            }
            if part == nil, scroll {
                part = scrollIntoView(element, box: box)
                lock.withLock { lastScrolledAt = ProcessInfo.processInfo.systemUptime }
            }
            if let part {
                let node = seen.with(frame: part)
                lock.withLock {
                    snapshotCache[id] = node
                    lastReadyFrame = part
                }
                return .ready(node)
            }
            // A list that reuses its rows gives the control a new element once it is scrolled.
            if scroll, findAgain() { continue }
            return .refused(PressTargetPolicy.outOfReachDetail(what))
        }
        return .refused(PressTargetPolicy.goneDetail(what))
    }

    /// Whether an element still answers and still has the name it was listed with. A list that reuses its rows can put
    /// another one behind the same element.
    private func isStill(_ seen: AXNodeSnapshot, _ element: AXUIElement) -> Bool {
        AXUIElementSetMessagingTimeout(element, 0.15)
        var roleObj: CFTypeRef?
        let answer = AXUIElementCopyAttributeValue(element, kAXRoleAttribute as CFString, &roleObj)
        guard answer == .success, let role = roleObj as? String else {
            // Too busy to answer is no sign that it is gone.
            return answer == .cannotComplete
        }
        guard seen.title != "(unlabeled)", let name = nameNow(element, role: role) else { return true }
        return PressTargetPolicy.sameName(name, seen.title) || NameMatching.differsOnlyInSigns(name, seen.title)
    }

    /// The name the list would give an element now (see `captureFrontmostSnapshot`). nil when it says none.
    private func nameNow(_ element: AXUIElement, role: String) -> String? {
        let names = [kAXTitleAttribute, kAXDescriptionAttribute, kAXHelpAttribute, "AXPlaceholderValue", kAXTitleUIElementAttribute] as CFArray
        let raw = multiAttrs(element, names, count: 5)
        if let own = Self.firstNonEmptyStrings(raw[0], raw[1], raw[2], raw[3]) { return own }
        if let label = Self.asAXElement(raw[4]) {
            let values = multiAttrs(label, AXStaticAttrs.shared.hitTestAttrs, count: AXStaticAttrs.shared.hitTestCount)
            if let text = Self.firstNonEmptyStrings(values[4], values[1], values[2], values[3]) { return text }
        }
        if role == kAXStaticTextRole as String { return stringAttr(element, kAXValueAttribute) }
        return nil
    }

    /// Looks for a listed control in a fresh list and lets its id stand for the one found there.
    private func adoptAgain(_ seen: AXNodeSnapshot, privacyShieldEnabled: Bool, excludedAppNames: Set<String>) -> Bool {
        let list = AsideList()
        let fresh = readFrontmost(
            maxElements: 140, excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled, aside: list
        )
        let (app, others) = lock.withLock { (boxCache[seen.id]?.app ?? 0, PressTargetPolicy.namesakes(of: seen, in: listed(with: seen.id)).compactMap { elementCache[$0.id] }) }
        func isAnother(_ node: AXNodeSnapshot) -> Bool { list.elements[node.id].map { one in others.contains { CFEqual($0, one) } } ?? false }
        guard app == 0 || fresh.pid == app,
              let found = PressTargetPolicy.refind(seen, in: fresh.elements + fresh.alsoVisible, isAnother: isAnother)
                ?? PressTargetPolicy.refind(seen, in: fresh.further, isAnother: isAnother),
              let element = list.elements[found.id] else { return false }
        lock.withLock {
            elementCache[seen.id] = element
            boxCache[seen.id] = list.boxes[found.id]
        }
        return true
    }

    // MARK: - Into view

    /// What shows of the window and the scroll areas around a control now.
    private func liveClip(_ box: ScrollBox?) -> CGRect {
        var frames: [CGRect] = []
        var next = box
        while let here = next {
            AXUIElementSetMessagingTimeout(here.element, 0.1)
            if let frame = frameAttr(here.element) { frames.append(frame) }
            next = here.parent
        }
        return PlacePolicy.clip(of: frames, screen: Self.desktopBounds() ?? .infinite)
    }

    /// Scrolls until enough of `element` shows, and gives the part that does. nil when nothing brings it into view.
    private func scrollIntoView(_ element: AXUIElement, box: ScrollBox?) -> CGRect? {
        func perform(_ target: AXUIElement, _ action: String) -> Bool {
            AXUIElementSetMessagingTimeout(target, 0.3)
            return AXUIElementPerformAction(target, action as CFString) == .success
        }
        // Web pages, and some apps, do it themselves.
        if perform(element, "AXScrollToVisible"), let part = shows(element, box, withinMs: 500) { return part }
        var next = box
        while let area = next {
            next = area.parent
            guard stringAttr(area.element, kAXRoleAttribute) == kAXScrollAreaRole as String else { continue }
            if let part = turnScrollBar(of: area.element, toShow: element, box: box) { return part }
            // Page by page. Some apps report an error for this and scroll all the same, so only the movement counts.
            for _ in 0..<12 {
                guard let frame = frameAttr(element), let view = frameAttr(area.element) else { break }
                _ = perform(area.element, frame.midY > view.midY ? "AXScrollDownByPage" : "AXScrollUpByPage")
                guard moves(element, from: frame, withinMs: 600) else { break }
                if let part = shows(element, box, withinMs: 400) { return part }
            }
        }
        return nil
    }

    /// Turns the scroll bar of `area` until `element` shows in its middle.
    private func turnScrollBar(of area: AXUIElement, toShow element: AXUIElement, box: ScrollBox?) -> CGRect? {
        var barObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(area, kAXVerticalScrollBarAttribute as CFString, &barObj) == .success,
              let bar = Self.asAXElement(barObj), let view = frameAttr(area) else { return nil }
        func value() -> Double? {
            var obj: CFTypeRef?
            return AXUIElementCopyAttributeValue(bar, kAXValueAttribute as CFString, &obj) == .success ? (obj as? NSNumber)?.doubleValue : nil
        }
        var hidden: CGFloat?
        for _ in 0..<5 {
            guard let from = value(), let frame = frameAttr(element) else { return nil }
            let target = hidden.map { PlacePolicy.scrollValue(now: from, midY: frame.midY, view: view, hidden: $0) }
                ?? PlacePolicy.probeValue(now: from, midY: frame.midY, view: view)
            guard abs(target - from) > 0.0005,
                  AXUIElementSetAttributeValue(bar, kAXValueAttribute as CFString, NSNumber(value: target)) == .success,
                  moves(element, from: frame, withinMs: 200) else { return nil }
            if let part = shows(element, box, withinMs: 120) { return part }
            guard let now = frameAttr(element) else { return nil }
            hidden = PlacePolicy.hiddenLength(from: (from, frame.midY), to: (value() ?? target, now.midY)) ?? hidden
        }
        return nil
    }

    /// Whether `element` leaves its place.
    private func moves(_ element: AXUIElement, from old: CGRect, withinMs limit: Int) -> Bool {
        let end = ProcessInfo.processInfo.systemUptime + Double(limit) / 1000
        while true {
            guard let now = frameAttr(element) else { return false }
            if abs(now.minY - old.minY) >= 1 || abs(now.minX - old.minX) >= 1 { return true }
            guard ProcessInfo.processInfo.systemUptime < end else { return false }
            usleep(8_000)
        }
    }

    /// The part of `element` that shows once it does, and has stopped moving.
    private func shows(_ element: AXUIElement, _ box: ScrollBox?, withinMs limit: Int) -> CGRect? {
        let end = ProcessInfo.processInfo.systemUptime + Double(limit) / 1000
        var last: CGRect?
        while true {
            let now = frameAttr(element).flatMap { PlacePolicy.visiblePart(of: $0, in: liveClip(box)) }
            if let now, let last, PressTargetPolicy.samePlace(now, last) { return now }
            last = now
            guard ProcessInfo.processInfo.systemUptime < end else { return nil }
            usleep(16_000)
        }
    }

    // MARK: - The point

    /// Where a click has to go that the model aimed at `point`. On a control of the list it saw, the click belongs to
    /// that control: it goes along when the control moved, and is refused when the control is gone. `dialogs`: open now.
    /// `isDouble`: a double click.
    public func aim(at point: CGPoint, isDouble: Bool = false, dialogs: [OpenPopup] = [], privacyShieldEnabled: Bool = true, excludedAppNames: Set<String> = []) -> ClickAim {
        let (popups, inPopup) = lock.withLock { seenPopups }
        guard let seen = PressTargetPolicy.listedControl(at: point, in: cachedNodes(), popups: popups, inPopup: inPopup), showedListedApp(at: point) else {
            return .go(point, note: nil)
        }
        if let page = BrowserPageAgent.shared.listed(id: seen.id), InputClock.lastInputUptime >= page.readAt {
            // Something was done since the page was read: ask it again where its controls are.
            _ = readFrontmost(
                maxElements: 140, excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled, keepingSeen: true, aside: nil
            )
            guard BrowserPageAgent.shared.listed(id: seen.id) != nil else {
                return .refused(PressTargetPolicy.goneDetail(TargetResolver.describe(role: seen.role, title: seen.title, redactSecrets: privacyShieldEnabled)))
            }
        }
        switch makeReady(id: seen.id, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) {
        case .refused(let why): return .refused(why)
        case .ready(let now):
            let isThere = PressTargetPolicy.samePlace(now.frame, seen.frame), at = isThere ? point : PressTargetPolicy.movedPoint(point, from: seen.frame, to: now.frame)
            // Something that opened since the model looked.
            if let element = lock.withLock({ elementCache[seen.id] }), let over = whatLiesOver(element, at: at, dialogs: dialogs) { return .refused(PressTargetPolicy.coveredDetail(by: over)) }
            if isThere {
                guard PressTargetPolicy.meansTheControl(point, seen, isDouble: isDouble, inPage: isInPage(id: seen.id)), case let free = freePlace(on: seen.id, near: point).place, free != point else { return .go(point, note: nil) }
                return .go(free, note: "something lies over that spot; went to a free part of \(TargetResolver.describe(role: seen.role, title: seen.title, redactSecrets: privacyShieldEnabled))")
            }
            return .go(
                at,
                note: "it had moved; followed \(TargetResolver.describe(role: seen.role, title: seen.title, redactSecrets: privacyShieldEnabled))"
            )
        }
    }

    /// Why a click at `point` must not go ahead: it would land in another app than the step is for. nil when it may.
    /// `screenChangedByStep`: an earlier step of the same reply already acted, so the app in front counts too.
    public func refusal(toClickAt point: CGPoint, screenChangedByStep: Bool, bringForward: Bool) -> String? {
        let front = NSWorkspace.shared.frontmostApplication?.processIdentifier ?? 0
        let (seen, hasWindows) = lock.withLock { (seenScene.pid, !seenScene.windows.isEmpty) }
        let app = PressTargetPolicy.stepApp(seen: seen, front: front, screenChangedByStep: screenChangedByStep)
        // No step is meant for Benson. With a window of its own in front, a click is for what showed at that place, and
        // `SafetyGate` blocks one on the window itself.
        if app == getpid() {
            return windowThen(at: point).flatMap { refusal(toPressAt: point, for: [$0], windowThen: .some($0), bringForward: bringForward) }
        }
        // The work goes on in the app behind it, and a click there gives that app the keyboard back. `SafetyGate` blocks a click
        // on the question itself.
        if SystemQuestion.isNoStepFor(NSRunningApplication(processIdentifier: app)?.bundleIdentifier, isOwn: app == getpid()) { return nil }
        let isListed = lock.withLock { snapshotCache.values.contains { $0.frame.contains(point) } }
        if !hasWindows || (isListed && showedListedApp(at: point)) {
            return refusal(toPressAt: point, for: [app], bringForward: bringForward)
        }
        let then = windowThen(at: point)
        // The Desktop showed there and still does. What lies on it can be pressed whichever app is in front.
        if then == nil, isOnDesktop(point) { return nil }
        let wanted = PressTargetPolicy.clickApp(listedControl: false, seen: app, thereThen: then)
        return refusal(toPressAt: point, for: screenChangedByStep ? [wanted, app] : [wanted], windowThen: .some(then), bringForward: bringForward)
    }

    /// Whether a file or folder on the Desktop is at `point`. The empty Desktop does not count: a click there can push every
    /// window aside.
    func isOnDesktop(_ point: CGPoint) -> Bool {
        guard let there = liveElement(at: point), let element = there.element,
              NSRunningApplication(processIdentifier: there.pid)?.bundleIdentifier == "com.apple.finder",
              PressTargetPolicy.topWindow(at: point, in: windowsOnScreen(), own: getpid(), displays: Self.displayFrames()) == nil else { return false }
        return PressTargetPolicy.isDesktopItem(role: stringAttr(element, kAXRoleAttribute))
    }

    /// The app that owned the top window at `point` when the model's list was read.
    private func windowThen(at point: CGPoint) -> pid_t? {
        PressTargetPolicy.topWindow(at: point, in: lock.withLock { seenScene.windows }, own: getpid(), displays: Self.displayFrames())
    }

    /// Whether the listed app was what showed at `point` then. The Dock or another window can cover a listed control.
    private func showedListedApp(at point: CGPoint) -> Bool {
        PressTargetPolicy.showedListedApp(
            seen: lock.withLock { seenScene.pid }, thereThen: windowThen(at: point), isSystemPanel: isSystemPanel, isOnDesktop: { isOnDesktop(point) }
        )
    }

    /// The check itself: the app at `point` has to be one of `apps`, or the window there still the same app's as when the
    /// picture was taken (`windowThen`, when given). If not, the first of `apps` is brought forward once and looked for again.
    func refusal(toPressAt point: CGPoint, for apps: [pid_t], windowThen: pid_t?? = nil, bringForward: Bool) -> String? {
        let apps = apps.filter { $0 > 0 }
        guard let wanted = apps.first else { return nil }
        func other() -> pid_t? {
            let now = reading(at: point, wanted: apps)
            if case .some(let then) = windowThen, now.windowPID == then { return nil }
            var there: pid_t?
            for app in apps {
                guard case .other(let pid) = PressTargetPolicy.owner(now, wanted: app) else { return nil }
                there = pid
            }
            return there
        }
        guard var there = other() else { return nil }
        if bringForward {
            bringToFront(wanted)
            for _ in 0..<20 {
                usleep(15_000)
                guard let still = other() else { return nil }
                there = still
            }
        }
        func name(_ pid: pid_t) -> String { NSRunningApplication(processIdentifier: pid)?.localizedName ?? "" }
        return PressTargetPolicy.otherAppDetail(wanted: name(wanted), there: name(there))
    }

    /// What is under `point`. The windows are only listed when accessibility alone does not settle it (1 to 9 ms).
    private func reading(at point: CGPoint, wanted: [pid_t]) -> PointReading {
        // Benson's own pill or card over the point says nothing: it moves out of the way before the press.
        let element = liveElement(at: point, onlyApp: true).map(\.pid).flatMap { $0 == getpid() ? nil : $0 }
        if let element, wanted.contains(element) { return PointReading(elementPID: element, windowPID: nil) }
        return PointReading(
            elementPID: element,
            elementIsHelper: element.map { isHelper($0, of: wanted) } ?? false,
            windowPID: PressTargetPolicy.topWindow(at: point, in: windowsOnScreen(), own: getpid(), displays: Self.displayFrames())
        )
    }

    /// A process that only draws for another app: a system service, or a part of the wanted app itself.
    private func isHelper(_ pid: pid_t, of apps: [pid_t]) -> Bool {
        guard let path = NSRunningApplication(processIdentifier: pid)?.bundleURL?.path else { return true }
        if path.hasSuffix(".xpc") { return true }
        return apps.contains { app in
            NSRunningApplication(processIdentifier: app)?.bundleURL.map { path.hasPrefix($0.path + "/") } ?? false
        }
    }

    private func bringToFront(_ pid: pid_t) {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.2)
        NSRunningApplication(processIdentifier: pid)?.activate(options: [])
        AXUIElementSetAttributeValue(app, kAXFrontmostAttribute as CFString, kCFBooleanTrue)
        var windowObj: CFTypeRef?
        if AXUIElementCopyAttributeValue(app, kAXFocusedWindowAttribute as CFString, &windowObj) == .success,
           let window = Self.asAXElement(windowObj) {
            AXUIElementPerformAction(window, kAXRaiseAction as CFString)
        }
    }

    // MARK: - Windows

    /// Whether a place read from a picture of the screen lies in a window of `app`, or in its own menus.
    public func placesOf(app: pid_t) -> @Sendable (CGPoint) -> Bool {
        let windows = windowsOnScreen(), displays = Self.displayFrames(), own = getpid()
        let panels = Set(windows.map(\.ownerPID)).filter { $0 != app && $0 != own && isSystemPanel($0) }
        return { point in
            guard app > 0 else { return true }
            guard let owner = PressTargetPolicy.topWindow(at: point, in: windows, own: own, displays: displays) else { return false }
            if owner == app || panels.contains(owner) { return true }
            // The menu bar also holds the icons of other apps.
            guard displays.contains(where: { $0.contains(point) && point.y - $0.minY < 40 }) else { return false }
            return AccessibilityEngine.shared.liveElement(at: point, onlyApp: true)?.pid == app
        }
    }

    /// An open or save panel is drawn by a system service for the app in front.
    private func isSystemPanel(_ pid: pid_t) -> Bool {
        NSRunningApplication(processIdentifier: pid)?.bundleURL?.pathExtension == "xpc"
    }

    /// The windows on screen, front to back, with the Dock where its icons are: macOS lists the Dock's window over the
    /// whole display.
    func windowsOnScreen() -> [BrowserPageAgent.ScreenWindow] {
        var windows = BrowserPageAgent.ScreenWindow.onScreen()
        if let dock = NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.dock").first?.processIdentifier {
            let app = AXUIElementCreateApplication(dock)
            AXUIElementSetMessagingTimeout(app, 0.05)
            var listObj: CFTypeRef?
            if AXUIElementCopyAttributeValue(app, kAXChildrenAttribute as CFString, &listObj) == .success,
               let list = (listObj as? [AXUIElement])?.first, let frame = frameAttr(list) {
                windows.insert(.init(ownerPID: dock, layer: 20, bounds: frame), at: 0)
            }
        }
        return windows
    }

    static func displayFrames() -> [CGRect] {
        var ids = [CGDirectDisplayID](repeating: 0, count: 16)
        var count: UInt32 = 0
        guard CGGetActiveDisplayList(UInt32(ids.count), &ids, &count) == .success else { return [] }
        return ids.prefix(Int(count)).map { CGDisplayBounds($0) }
    }

    /// Everything the displays cover together.
    static func desktopBounds() -> CGRect? {
        let all = displayFrames().reduce(CGRect.null) { $0.union($1) }
        return all.isNull || all.isEmpty ? nil : all
    }

    // MARK: - Rows and names further down

    /// The first text inside a row that has no name of its own.
    func nameInside(_ children: [AXUIElement]) -> String {
        var queue = children[...]
        var reads = 0
        while let el = queue.popFirst(), reads < 8 {
            reads += 1
            AXUIElementSetMessagingTimeout(el, 0.06)
            let names = [kAXTitleAttribute, kAXValueAttribute, kAXDescriptionAttribute, kAXHelpAttribute, kAXChildrenAttribute] as CFArray
            let raw = multiAttrs(el, names, count: 5)
            if let text = Self.firstNonEmptyStrings(raw[0], raw[1], raw[2], raw[3]) { return text }
            queue.append(contentsOf: (raw[4] as? [AXUIElement] ?? []).prefix(4))
        }
        return ""
    }

    /// The rows of a list before and after the ones it calls visible, `limit` at most after them and half as many before.
    func rowsAround(_ shown: [AXUIElement], in list: AXUIElement, role: String, limit: Int) -> (before: [AXUIElement], after: [AXUIElement]) {
        let hasRows = role == kAXTableRole as String || role == kAXOutlineRole as String
        let attribute = (hasRows ? kAXRowsAttribute : kAXChildrenAttribute) as CFString
        var count: CFIndex = 0
        guard AXUIElementGetAttributeValueCount(list, attribute, &count) == .success, count > shown.count else { return ([], []) }
        var first: CFIndex?, last: CFIndex?
        if hasRows {
            // A table can hold many thousand rows: ask the visible ones at the ends for their place instead of reading all.
            func index(_ row: AXUIElement) -> CFIndex? {
                var obj: CFTypeRef?
                return AXUIElementCopyAttributeValue(row, kAXIndexAttribute as CFString, &obj) == .success ? obj as? Int : nil
            }
            first = shown.prefix(4).lazy.compactMap(index).first
            last = shown.suffix(4).reversed().lazy.compactMap(index).first
        } else if count <= 400, let top = shown.first, let end = shown.last {
            var all: CFArray?
            if AXUIElementCopyAttributeValues(list, attribute, 0, count, &all) == .success, let all = all as? [AXUIElement] {
                first = all.firstIndex { CFEqual($0, top) }
                last = all.lastIndex { CFEqual($0, end) }
            }
        }
        func rows(_ from: CFIndex, _ to: CFIndex) -> [AXUIElement] {
            var some: CFArray?
            guard from < to, AXUIElementCopyAttributeValues(list, attribute, from, to - from, &some) == .success else { return [] }
            return some as? [AXUIElement] ?? []
        }
        return (first.map { rows(max(0, $0 - limit / 2), $0) } ?? [], last.map { rows($0 + 1, min(count, $0 + 1 + limit)) } ?? [])
    }
}
