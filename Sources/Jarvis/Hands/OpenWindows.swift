import AppKit
import ApplicationServices
import Foundation

/// Which open window is meant by its title, and which titles may be told. The same as `OpenWindows.cs` on Windows and Linux.
enum OpenWindows {
    static let mostTitles = 8

    /// Whether `name` names a window by its title: all of it, or what comes before the app's name in it ("plan.txt" for
    /// "plan.txt — Edited"). Many apps put a mark before it while the file is not saved.
    static func isTitle(_ title: String, _ name: String) -> Bool {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        var title = title.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()[...]
        guard !name.isEmpty else { return false }
        if !title.hasPrefix(name) { title = title.drop { !$0.isLetter && !$0.isNumber } }
        guard title.hasPrefix(name) else { return false }
        let rest = title.dropFirst(name.count), end = rest.drop(while: \.isWhitespace)
        return end.isEmpty || rest.first?.isWhitespace == true && end.first?.unicodeScalars.first?.properties.generalCategory == .dashPunctuation
    }

    /// Which of `names` means the window called `title`: the one with all of its words and the fewest others. The signs and
    /// the size in a terminal's title move, and its tabs show the whole folder and no size, so only words with a letter count.
    static func index(of title: String, among names: [String]) -> Int? { indices(of: title, among: names).first }

    /// More than one when the words of several fit equally well.
    static func indices(of title: String, among names: [String]) -> [Int] {
        func words(_ text: String) -> [Substring] { text.lowercased().split { !$0.isLetter && !$0.isNumber }.filter { $0.contains(where: \.isLetter) } }
        let wanted = words(title)
        guard !wanted.isEmpty else { return [] }
        var best: [Int] = [], fewest = Int.max
        for (index, name) in names.enumerated() {
            let has = words(name)
            var open = wanted[...]
            for word in has where word == open.first { open = open.dropFirst() }
            let others = has.count - wanted.count
            guard open.isEmpty, others <= fewest else { continue }
            best = others < fewest ? [index] : best + [index]
            fewest = others
        }
        return best
    }

    /// What is said once an app has come forward. `others`: the titles of its other windows that may be told.
    static func told(_ name: String, wasInFront: Bool, others: [String]) -> String {
        (wasInFront ? "\(name) is open and in front" : "Switched to \(name)")
            + (others.isEmpty ? "" : ". It has more windows, `open_app` with the title brings one forward: \(others.prefix(mostTitles).map { "\"\($0.prefix(80))\"" }.joined(separator: ", "))")
    }
}

extension AccessibilityEngine {
    struct AppWindow {
        let element: AXUIElement
        let title: String
        let isMinimized: Bool
    }

    /// The windows of `pid` on this desktop, the front one first and the minimized ones too.
    func windows(of pid: pid_t) -> [AppWindow] {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.12)
        var windowsObj: CFTypeRef?
        AXUIElementCopyAttributeValue(app, kAXWindowsAttribute as CFString, &windowsObj)
        return (windowsObj as? [AXUIElement] ?? []).prefix(40).map { window in
            AXUIElementSetMessagingTimeout(window, 0.12)
            let raw = multiAttrs(window, [kAXTitleAttribute, kAXMinimizedAttribute] as CFArray, count: 2)
            return AppWindow(element: window, title: (raw[0] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines), isMinimized: Self.extractBool(raw[1]) == true)
        }
    }

    /// Brings the tab forward that macOS counts as a window called `title`: it does so for every tab of a terminal, a document
    /// or the Finder, while the app itself only lists the window with the tab in front. Nil when there is no such tab.
    func showTab(called title: String, of pid: pid_t) -> (isInFront: Bool, isOneOfSeveral: Bool)? {
        for window in windows(of: pid) where !window.isMinimized {
            let tabs = tabs(of: window)
            let fit = OpenWindows.indices(of: title, among: tabs.map { stringAttr($0, kAXTitleAttribute) ?? "" })
            guard let at = fit.first else { continue }
            return (show(tabs[at], of: window), fit.count > 1)
        }
        return nil
    }

    /// Brings the tab at `place` forward in the front window of `pid`. A window with one tab shows no row of them.
    func showTab(at place: TabPlace.Place, of pid: pid_t) -> TabPlace.Outcome {
        guard let window = windows(of: pid).first(where: { !$0.isMinimized }) else { return .unknown }
        // From left to right, whatever the order they are listed in.
        let tabs = tabs(of: window).map { (element: $0, x: frameAttr($0)?.minX ?? 0) }.enumerated()
            .sorted { ($0.element.x, $0.offset) < ($1.element.x, $1.offset) }.map(\.element.element)
        guard !tabs.isEmpty else { return .unknown }
        guard let index = place.index(among: tabs.count) else { return .only(tabs.count) }
        return show(tabs[index], of: window) ? .shown(title: stringAttr(tabs[index], kAXTitleAttribute) ?? "") : .unknown
    }

    private func tabs(of window: AppWindow) -> [AXUIElement] {
        func inside(_ element: AXUIElement, _ name: String) -> [AXUIElement] {
            multiAttrs(element, [name] as CFArray, count: 1)[0] as? [AXUIElement] ?? []
        }
        return inside(window.element, kAXChildrenAttribute).filter { stringAttr($0, kAXRoleAttribute) == kAXTabGroupRole }
            .flatMap { inside($0, kAXTabsAttribute) }
    }

    /// Whether the tab is in front now.
    private func show(_ tab: AXUIElement, of window: AppWindow) -> Bool {
        AXUIElementPerformAction(window.element, kAXRaiseAction as CFString)
        guard AXUIElementPerformAction(tab, kAXPressAction as CFString) == .success else { return false }
        for _ in 0..<10 {
            if Self.extractBool(multiAttrs(tab, [kAXValueAttribute] as CFArray, count: 1)[0]) == true { return true }
            usleep(50_000)
        }
        return false
    }

    /// The titles of an app's windows besides the one in front. Which pages are open behind the others is nobody's business:
    /// only their address would tell whether one is private.
    func otherTitles(of app: NSRunningApplication, excludedAppNames: Set<String>, privacyShieldEnabled: Bool) -> [String] {
        guard isTrusted(prompt: false), !SafetyGate.isBrowserApp(app.localizedName ?? "") else { return [] }
        var told: Set<String> = []
        return windows(of: app.processIdentifier).dropFirst().map(\.title).filter { title in
            !title.isEmpty && !(privacyShieldEnabled && PrivacyAppPolicy.isPrivacyBlocked(appName: title, bundleID: app.bundleIdentifier ?? "", userExcludedApps: excludedAppNames))
                && told.insert(title).inserted
        }.map { privacyShieldEnabled ? PrivacyRedactor.redactText($0) : $0 }
    }

    /// Brings the window called `name` forward, a minimized one too. nil when no window that may be seen is called that.
    func bringForward(windowCalled name: String, excludedAppNames: Set<String>, privacyShieldEnabled: Bool) -> ToolExecResult? {
        guard isTrusted(prompt: false) else { return nil }
        let front = NSWorkspace.shared.frontmostApplication?.processIdentifier
        let apps = NSWorkspace.shared.runningApplications.filter { $0.activationPolicy == .regular && $0.processIdentifier != getpid() }
        for app in apps.filter({ $0.processIdentifier == front }) + apps.filter({ $0.processIdentifier != front }) {
            let appName = app.localizedName ?? "", bundleID = app.bundleIdentifier ?? ""
            func isPrivate(_ name: String) -> Bool { privacyShieldEnabled && PrivacyAppPolicy.isPrivacyBlocked(appName: name, bundleID: bundleID, userExcludedApps: excludedAppNames) }
            guard !PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bundleID), !isPrivate(appName),
                  let window = windows(of: app.processIdentifier).first(where: { OpenWindows.isTitle($0.title, name) && !isPrivate($0.title) }) else { continue }
            if window.isMinimized { AXUIElementSetAttributeValue(window.element, kAXMinimizedAttribute as CFString, kCFBooleanFalse) }
            app.activate()
            guard AXUIElementPerformAction(window.element, kAXRaiseAction as CFString) == .success else { return ToolExecResult(ok: false, output: "The window \"\(window.title.prefix(80))\" did not come forward") }
            return ToolExecResult(ok: true, output: "Switched to \"\(window.title.prefix(80))\" in \(appName)", wasOpen: true)
        }
        return nil
    }

    // MARK: - Things that lie over each other

    /// A place on control `id`, the nearest to `point`, where a click goes to the control itself. `over`: what lies over it at
    /// `point`, when there is no such place. The same `point` when nothing does, or the app does not say.
    func freePlace(on id: Int, near point: CGPoint) -> (place: CGPoint, over: String?) {
        guard let control = cachedNode(id: id), let app = lock.withLock({ boxCache[id]?.app }) else { return (point, nil) }
        // 25 places at most, and a browser takes 10 to 20 ms for each.
        let end = ProcessInfo.processInfo.systemUptime + 0.5
        func top(_ at: CGPoint) -> (element: AXUIElement, frame: CGRect)? {
            guard ProcessInfo.processInfo.systemUptime < end, let hit = liveElement(at: at), hit.pid == app, let element = hit.element, let frame = frameAttr(element) else { return nil }
            return (element, frame)
        }
        /// The picture in a row that is half scrolled away reaches past what shows of the row, and is still a part of it.
        func isPartOfIt(_ element: AXUIElement) -> Bool {
            guard let own = lock.withLock({ elementCache[id] }) else { return false }
            var next: AXUIElement? = element
            for _ in 0..<8 {
                guard let here = next, ProcessInfo.processInfo.systemUptime < end else { return false }
                if CFEqual(here, own) { return true }
                var parent: CFTypeRef?
                next = AXUIElementCopyAttributeValue(here, kAXParentAttribute as CFString, &parent) == .success ? Self.asAXElement(parent) : nil
            }
            return false
        }
        guard let there = top(point), PressTargetPolicy.liesOver(there.frame, control.frame), !isPartOfIt(there.element) else { return (point, nil) }
        if let free = PressTargetPolicy.freePlace(on: control.frame, near: point, topAt: { top($0)?.frame }) { return (free, nil) }
        let names = multiAttrs(there.element, [kAXRoleAttribute, kAXTitleAttribute, kAXDescriptionAttribute] as CFArray, count: 3).map { $0 as? String ?? "" }
        return (point, TargetResolver.describe(role: names[0], title: names[1].isEmpty ? names[2] : names[1]))
    }
}
