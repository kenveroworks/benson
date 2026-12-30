import ApplicationServices
import Foundation

/// What the steps of one reply went to. Begins anew with each list the model gets.
struct ReplySteps {
    var used: [AXNodeSnapshot] = []
    var switches: [(element: AXUIElement?, node: AXNodeSnapshot)] = []
    /// The box that the last step typed a number into. See `wentOn` and `goOn`.
    var filled: (box: AXUIElement, text: String, mayPassOn: Bool)?
}

extension AccessibilityEngine {
    /// A step gave this control what it needs, so nothing is left to choose there.
    func noteUsed(_ node: AXNodeSnapshot) { lock.withLock { replySteps.used.append(node) } }

    func usedInThisReply() -> [AXNodeSnapshot] { lock.withLock { replySteps.used } }

    func notePressed(_ node: AXNodeSnapshot, id: Int) {
        lock.withLock {
            replySteps.used.append(node)
            if TargetResolver.isSwitch(node) { replySteps.switches.append((elementCache[id], node)) }
        }
    }

    func listedNode(id: Int) -> AXNodeSnapshot? { cachedNode(id: id) ?? BrowserPageAgent.shared.listed(id: id)?.node }

    /// Switch `id` was already pressed in this reply. A second press would only take the first one back.
    func wasSwitched(id: Int) -> Bool {
        guard let node = listedNode(id: id), TargetResolver.isSwitch(node) else { return false }
        return lock.withLock {
            let element = elementCache[id]
            return replySteps.switches.contains { old in
                if let a = old.element, let b = element, CFEqual(a, b) { return true }
                return old.node.role == node.role && old.node.title == node.title && PressTargetPolicy.samePlace(old.node.frame, node.frame)
            }
        }
    }

    // MARK: - What lies over a control

    /// The open menu, dialog or bubble that lies over `element` at `point`, by its name or its first words. nil when
    /// nothing does. The app says what belongs to it; the place alone would not tell.
    /// `dialogs`: what is open now. A page may dim everything behind its dialog with something that has no name.
    func whatLiesOver(_ element: AXUIElement, at point: CGPoint, dialogs: [OpenPopup] = []) -> String? {
        guard let there = liveElement(at: point), there.pid != getpid(), let hit = there.element else { return nil }
        let end = ProcessInfo.processInfo.systemUptime + 0.15
        func parent(_ node: AXUIElement) -> AXUIElement? {
            guard ProcessInfo.processInfo.systemUptime < end else { return nil }
            var obj: CFTypeRef?
            return AXUIElementCopyAttributeValue(node, kAXParentAttribute as CFString, &obj) == .success ? Self.asAXElement(obj) : nil
        }
        var next: AXUIElement? = hit, over: AXUIElement?
        while let here = next, over == nil {
            if CFEqual(here, element) { return nil }
            let kind = multiAttrs(here, [kAXRoleAttribute, kAXSubroleAttribute] as CFArray, count: 2).compactMap { $0 as? String }
            if kind.contains(where: Self.overlayRolesOrSubroles.contains) { over = here }
            next = parent(here)
        }
        guard let over else {
            // The page itself is there and not the control.
            guard let dialog = dialogs.first(where: { !$0.frame.contains(point) }), stringAttr(hit, kAXRoleAttribute) == "AXWebArea" else { return nil }
            next = parent(element)
            while let here = next {
                if CFEqual(here, hit) { return dialog.name.isEmpty ? "An open menu or dialog" : "\"\(dialog.name.prefix(60))\"" }
                next = parent(here)
            }
            return nil
        }
        next = element
        while let here = next {
            if CFEqual(here, over) { return nil }
            next = parent(here)
        }
        guard ProcessInfo.processInfo.systemUptime < end else { return nil }
        let name = nameInside([over])
        return name.isEmpty ? "An open menu or dialog" : "\"\(name.prefix(60))\""
    }

    /// Clicks control `id` at a point of it, when its app is in front there and nothing of that app lies over it.
    func click(controlAt point: CGPoint, id: Int, backgroundOnly: Bool, clickCount: Int = 1) -> PressResult {
        let (element, app) = lock.withLock { (elementCache[id], boxCache[id]?.app ?? 0) }
        if let why = refusal(toPressAt: point, for: [app], bringForward: !backgroundOnly) { return PressResult(.notPressed, detail: why) }
        if let element, let over = whatLiesOver(element, at: point) { return PressResult(.notPressed, detail: PressTargetPolicy.coveredDetail(by: over)) }
        let (point, over) = freePlace(on: id, near: point), where_ = over.map { ", where \($0) lies over it" } ?? ""
        if backgroundOnly {
            InputInjector.shared.clickPreservingCursor(at: point)
            return PressResult(.pressed, point: point, detail: "Background click-and-restore on AX #\(id)\(where_)", over: over)
        }
        InputInjector.shared.click(at: point, clickCount: clickCount)
        return PressResult(.pressed, point: point, detail: "Clicked AX #\(id)\(where_)", over: over)
    }
}
