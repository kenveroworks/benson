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
