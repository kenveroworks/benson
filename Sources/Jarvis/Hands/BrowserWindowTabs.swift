import AppKit
import ApplicationServices

/// The tabs as the browser's own window shows them, read, shown and closed there. This needs no permission to control the
/// browser, which macOS can leave unanswered for good (`BrowserControlGate`). It only sees windows on the desktop in front,
/// and titles instead of addresses.
enum BrowserWindowTabs {
    /// The tabs of one window, in their order.
    struct Strip: Equatable, Sendable {
        var titles: [String]
        /// Counted from 0; -1 when no tab says that it is in front.
        var active: Int
    }

    enum Outcome: Equatable, Sendable {
        case done
        /// The tab is not where it was, or its window is on another desktop.
        case notFound
        /// It was pressed, and the tab is still there: the page may be asking whether to leave.
        case stillOpen
    }

    /// In full screen the bar with the tabs is a window of its own, so the same tabs are found twice.
    static func withoutRepeats<T>(_ found: [T], strip: (T) -> Strip) -> [T] {
        var seen: [Strip] = []
        return found.filter { item in
            let one = strip(item)
            guard !one.titles.isEmpty, !seen.contains(one) else { return false }
            seen.append(one)
            return true
        }
    }

    /// In full screen a window can also list its own tabs twice, as the very same elements.
    static func once<T>(_ found: [T], isSame: (T, T) -> Bool) -> [T] {
        found.reduce(into: []) { kept, item in
            if !kept.contains(where: { isSame($0, item) }) { kept.append(item) }
        }
    }

    static func tabs(_ strips: [Strip]) -> [BrowserTab] {
        strips.enumerated().flatMap { w, strip in
            strip.titles.enumerated().map { t, title in
                BrowserTab(window: w + 1, index: t + 1, url: "", title: title, isActive: w == 0 && t == strip.active)
            }
        }
    }

    /// Whether closing the tab at `index` (from 0) worked, by what the window shows now.
    static func isClosed(_ title: String, before: [Strip], after: [Strip]) -> Bool {
        func count(_ strips: [Strip]) -> Int { strips.reduce(0) { $0 + $1.titles.count { $0 == title } } }
        func all(_ strips: [Strip]) -> Int { strips.reduce(0) { $0 + $1.titles.count } }
        return all(after) < all(before) && count(after) < count(before)
    }

    // MARK: - The real window

    private struct Live {
        let window: AXUIElement
        let tabs: [AXUIElement]
        let strip: Strip
    }

    /// The tabs of every window in reach. `showing`: when none is, the browser comes to the front first, as its windows can be
    /// on another desktop or in full screen.
    static func read(_ bundleID: String, showing: Bool) async -> [BrowserTab] {
        await onOwnThread { tabs(live(bundleID, showing: showing).map(\.strip)) }
    }

    static func select(_ tab: BrowserTab, in bundleID: String) async -> Outcome {
        await onOwnThread {
            guard let place = find(tab, in: live(bundleID, showing: true)) else { return .notFound }
            guard AXUIElementPerformAction(place.element, kAXPressAction as CFString) == .success else { return .notFound }
            AXUIElementPerformAction(place.window, kAXRaiseAction as CFString)
            NSRunningApplication.runningApplications(withBundleIdentifier: bundleID).first?.activate()
            return waitUntil(0.6) { isInFront(place.element) } ? .done : .stillOpen
        }
    }

    /// Presses the tab's own close button. A tab in the back often has none, so it is shown first, and the tab that was in
    /// front comes back afterwards.
    static func close(_ tab: BrowserTab, in bundleID: String) async -> Outcome {
        await onOwnThread {
            let before = live(bundleID, showing: true)
            guard let place = find(tab, in: before) else { return .notFound }
            let inFront = before[place.strip].strip.active
            var button = closeButton(of: place.element)
            if button == nil {
                AXUIElementPerformAction(place.element, kAXPressAction as CFString)
                _ = waitUntil(0.8) {
                    button = closeButton(of: place.element)
                    return button != nil
                }
            }
            guard let button, AXUIElementPerformAction(button, kAXPressAction as CFString) == .success else { return .notFound }
            let old = before.map(\.strip)
            var now: [Live] = []
            let isGone = waitUntil(1.5) {
                now = live(bundleID, showing: false)
                return isClosed(tab.title, before: old, after: now.map(\.strip))
            }
            guard isGone else { return .stillOpen }
            if inFront >= 0, inFront != place.index, before[place.strip].tabs.indices.contains(inFront) {
                AXUIElementPerformAction(before[place.strip].tabs[inFront], kAXPressAction as CFString)
            }
            return .done
        }
    }

    private static func find(_ tab: BrowserTab, in windows: [Live]) -> (strip: Int, index: Int, element: AXUIElement, window: AXUIElement)? {
        let w = tab.window - 1, t = tab.index - 1
        guard windows.indices.contains(w), windows[w].tabs.indices.contains(t), windows[w].strip.titles[t] == tab.title else { return nil }
        return (w, t, windows[w].tabs[t], windows[w].window)
    }

    private static func live(_ bundleID: String, showing: Bool) -> [Live] {
        guard let app = NSRunningApplication.runningApplications(withBundleIdentifier: bundleID).first else { return [] }
        let found = windows(of: app.processIdentifier)
        guard found.isEmpty, showing else { return found }
        app.activate()
        var shown: [Live] = []
        _ = waitUntil(1.5) {
            shown = windows(of: app.processIdentifier)
            return !shown.isEmpty
        }
        return shown
    }

    private static func windows(of pid: pid_t) -> [Live] {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 1)
        let all = value(app, kAXWindowsAttribute) as? [AXUIElement] ?? []
        let found = all.map { window -> Live in
            var budget = 400
            let tabs = once(tabButtons(in: window, depth: 0, budget: &budget), isSame: { CFEqual($0, $1) })
            return Live(window: window, tabs: tabs, strip: Strip(titles: tabs.map(title), active: tabs.firstIndex(where: isInFront) ?? -1))
        }
        return withoutRepeats(found, strip: \.strip)
    }

    /// The tab buttons above the page. The page itself is never looked into: it can have tabs of its own.
    private static func tabButtons(in element: AXUIElement, depth: Int, budget: inout Int) -> [AXUIElement] {
        budget -= 1
        guard budget > 0, depth < 14 else { return [] }
        if value(element, kAXSubroleAttribute) as? String == "AXTabButton" { return [element] }
        guard value(element, kAXRoleAttribute) as? String != "AXWebArea" else { return [] }
        return (value(element, kAXChildrenAttribute) as? [AXUIElement] ?? []).flatMap { tabButtons(in: $0, depth: depth + 1, budget: &budget) }
    }

    private static func title(_ tab: AXUIElement) -> String {
        let name = value(tab, kAXTitleAttribute) as? String ?? ""
        return (name.isEmpty ? value(tab, kAXDescriptionAttribute) as? String ?? "" : name).trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private static func isInFront(_ tab: AXUIElement) -> Bool { (value(tab, kAXValueAttribute) as? NSNumber)?.boolValue ?? false }

    /// The only button inside a tab closes it; one that is there to mute the sound says so.
    private static func closeButton(of tab: AXUIElement) -> AXUIElement? {
        let buttons = (value(tab, kAXChildrenAttribute) as? [AXUIElement] ?? []).filter { value($0, kAXRoleAttribute) as? String == "AXButton" }
        return buttons.first { title($0).lowercased().contains("close") } ?? (buttons.count == 1 ? buttons[0] : nil)
    }

    private static func value(_ element: AXUIElement, _ attribute: String) -> CFTypeRef? {
        var out: CFTypeRef?
        return AXUIElementCopyAttributeValue(element, attribute as CFString, &out) == .success ? out : nil
    }

    private static func waitUntil(_ seconds: TimeInterval, _ isTrue: () -> Bool) -> Bool {
        let end = Date().addingTimeInterval(seconds)
        repeat {
            if isTrue() { return true }
            usleep(25_000)
        } while Date() < end
        return isTrue()
    }

    private static func onOwnThread<T: Sendable>(_ work: @escaping @Sendable () -> T) async -> T {
        await withCheckedContinuation { done in
            DispatchQueue.global(qos: .userInitiated).async { done.resume(returning: work()) }
        }
    }
}
