import AppKit
import BrowserBridgeKit
import Foundation

/// Where a page sits on screen: CSS pixels of the page's viewport to screen points.
public struct PageGeometry: Sendable, Equatable {
    /// The page's web area on screen, in points (top-left origin), from the window's accessibility tree.
    public let area: CGRect
    /// Screen points per CSS pixel (page zoom times pinch zoom).
    public let scale: CGFloat
    /// Pinch-zoom offset of the visual viewport, in CSS pixels.
    public let visualOffset: CGPoint

    public init(area: CGRect, scale: CGFloat, visualOffset: CGPoint = .zero) {
        self.area = area
        self.scale = scale
        self.visualOffset = visualOffset
    }

    public func screenRect(_ css: CGRect) -> CGRect {
        CGRect(
            x: area.minX + (css.minX - visualOffset.x) * scale,
            y: area.minY + (css.minY - visualOffset.y) * scale,
            width: css.width * scale,
            height: css.height * scale
        )
    }

    public func cssPoint(_ screen: CGPoint) -> CGPoint {
        CGPoint(
            x: (screen.x - area.minX) / scale + visualOffset.x,
            y: (screen.y - area.minY) / scale + visualOffset.y
        )
    }

    /// How far a web area may differ from the page's viewport size and still be the same page.
    public static let sizeTolerance: CGFloat = 0.06

    /// The web area showing this page: the one whose size matches the viewport at the page's zoom. nil
    /// when none does, so element positions would be a guess.
    public static func resolve(viewport: PageViewport, zoom: Double?, webAreas: [CGRect]) -> PageGeometry? {
        let z = CGFloat((zoom ?? 1) > 0 ? (zoom ?? 1) : 1)
        let expected = CGSize(width: CGFloat(viewport.width) * z, height: CGFloat(viewport.height) * z)
        guard expected.width >= 1, expected.height >= 1 else { return nil }
        var best: (area: CGRect, error: CGFloat)?
        for area in webAreas where area.width >= 1 && area.height >= 1 {
            let error = max(abs(area.width - expected.width) / expected.width, abs(area.height - expected.height) / expected.height)
            if best == nil || error < best!.error { best = (area, error) }
        }
        guard let best, best.error <= sizeTolerance else { return nil }
        let pinch = CGFloat(viewport.vvScale ?? 1)
        return PageGeometry(
            area: best.area,
            scale: z * (pinch > 0 ? pinch : 1),
            visualOffset: CGPoint(x: viewport.vvLeft ?? 0, y: viewport.vvTop ?? 0)
        )
    }

    /// Two window frames that are the same window (the browser and accessibility round differently).
    public static func sameWindow(_ a: CGRect, _ b: CGRect, tolerance: CGFloat = 24) -> Bool {
        abs(a.minX - b.minX) <= tolerance && abs(a.minY - b.minY) <= tolerance
            && abs(a.width - b.width) <= tolerance && abs(a.height - b.height) <= tolerance
    }
}

/// Web pages through the Benson extension. When the extension is connected in the frontmost browser,
/// the accessibility snapshot lists the page's controls from the page itself (AccessibilityEngine skips
/// the browser's accessibility tree for the page), and pressing or typing into them goes through the
/// page, so the real mouse and keyboard are not used. Every failure falls back to the usual path.
public final class BrowserPageAgent: @unchecked Sendable {
    public static let shared = BrowserPageAgent()

    /// The page's answer has to arrive within this time of the snapshot's start.
    static let snapshotBudget: TimeInterval = 0.6
    /// One request past which the page is treated as unresponsive.
    static let actionTimeout: TimeInterval = 3
    /// Lines to points, as InputInjector scrolls.
    static let pointsPerScrollLine: Double = 28

    struct ElementRef: Sendable {
        let connection: BrowserConnection
        let tabId: Int
        let docId: String
        let elementID: String
        let node: AXNodeSnapshot
        /// The options of a drop-down list of the page. Empty when it is none, or when the page did not send them all.
        var options: [String] = []
        /// A field for a number. The list calls it a text field.
        var isNumber = false
    }

    struct PageContext: Sendable {
        let connection: BrowserConnection
        let tabId: Int
        let geometry: PageGeometry
        let url: String
    }

    struct MergedPage: Sendable {
        let nodes: [AXNodeSnapshot]
        let anchors: [AXNodeSnapshot]
        let secureRects: [CGRect]
        let refs: [Int: ElementRef]
        let domRefToID: [String: Int]
        let docKey: String
        let webMCPTools: [WebMCPTool]
        let context: PageContext
        let readMs: Int?
        /// When the page was asked for this list (system uptime); 0 when not known.
        var readAt: TimeInterval = 0
        /// The tab's address when the list was read.
        var pageURL: String = ""
    }

    /// Page requests started at the beginning of a snapshot, collected at its end.
    final class PendingSnapshot: @unchecked Sendable {
        let requests: [(connection: BrowserConnection, answer: BrowserConnection.PendingRequest)]
        let started: TimeInterval

        init(requests: [(connection: BrowserConnection, answer: BrowserConnection.PendingRequest)], started: TimeInterval) {
            self.requests = requests
            self.started = started
        }
    }

    private let lock = NSLock()
    private var refs: [Int: ElementRef] = [:]
    private var stableIDByDOMRef: [String: Int] = [:]
    private var stableDocKey: String = ""
    private var context: PageContext?
    private var lastRead: (elements: Int, ms: Int?)?
    /// When the page behind `refs` was read (see `MergedPage.readAt`).
    private var refsReadAt: TimeInterval = 0
    /// Address of the tab behind `refs`, empty when the last list did not come from the extension.
    private var refsPageURL: String = ""

    /// Clicks a page took without anything coming of it. Some sites ignore clicks that come from a script, so
    /// the same control pressed once more, after a look at the screen, is clicked with the real mouse.
    private var unansweredClicks: Set<String> = []

    /// What a page action needs from the Mac besides the page itself. Tests bring their own.
    struct Desk: Sendable {
        var isInFront: @Sendable (pid_t) -> Bool
        var click: @Sendable (CGPoint, _ keepCursor: Bool) -> Void
        /// Focus and windows of the browser, for a sign that a click did something (a dialog, a new window).
        var facts: @Sendable (pid_t) -> PressFacts
        var sleep: @Sendable (_ ms: Int) -> Void
        /// Why a click at a point would land in another app than this browser. nil when it may go ahead.
        var refusal: @Sendable (CGPoint, _ browser: pid_t, _ bringForward: Bool) -> String? = { _, _, _ in nil }

        static let live = Desk(
            isInFront: { $0 > 0 && NSWorkspace.shared.frontmostApplication?.processIdentifier == $0 },
            click: { point, keepCursor in
                if keepCursor {
                    InputInjector.shared.clickPreservingCursor(at: point)
                } else {
                    InputInjector.shared.click(at: point)
                }
            },
            facts: { AccessibilityEngine.shared.appFacts(pid: $0) },
            sleep: { usleep(UInt32($0) * 1_000) },
            refusal: { AccessibilityEngine.shared.refusal(toPressAt: $0, for: [$1], bringForward: $2) }
        )
    }

    private let desk: Desk

    init(desk: Desk = .live) { self.desk = desk }

    // MARK: - Snapshot (called by AccessibilityEngine, off the main thread)

    /// Starts reading the active tab when Benson's extension is connected in the browser `pid`.
    /// Returns at once; nil when there is nothing to ask.
    func beginSnapshot(pid: pid_t, maxElements: Int) -> PendingSnapshot? {
        let candidates = BrowserBridge.shared.connections(forBrowserPID: pid)
        guard !candidates.isEmpty else { return nil }
        let cap = min(max(maxElements, 20), 400)
        let requests = candidates.map { connection in
            (connection: connection, answer: connection.begin(.snapshot, SnapshotParams(maxElements: cap), timeout: Self.snapshotBudget + 0.2))
        }
        return PendingSnapshot(requests: requests, started: ProcessInfo.processInfo.systemUptime)
    }

    /// Collects the page started by `beginSnapshot` and turns its controls into accessibility-style
    /// elements numbered from `firstID` (one the page listed before keeps its number when that is `reuseFrom` or more), positioned through the window's `webAreas`. nil when the page did
    /// not answer in time, refused (a bank or password manager site, a browser page), or shows another
    /// window than `windowFrame`.
    func finishSnapshot(_ pending: PendingSnapshot, windowFrame: CGRect, webAreas: [CGRect], firstID: Int, reuseFrom: Int? = nil) -> MergedPage? {
        let deadline = pending.started + Self.snapshotBudget
        for request in pending.requests {
            guard let snapshot = try? request.answer.wait(until: deadline, as: PageSnapshot.self),
                  Self.showsFrontWindow(snapshot.window, windowFrame: windowFrame) else { continue }
            guard let geometry = PageGeometry.resolve(viewport: snapshot.viewport, zoom: snapshot.zoom, webAreas: webAreas),
                  !Self.mostlyOtherSites(snapshot) else {
                continue
            }
            let priorMap: (docKey: String, map: [String: Int]) = lock.withLock { (stableDocKey, stableIDByDOMRef) }
            let docKey = "\(snapshot.tab.id):\(snapshot.docId)"
            let reusedMap = (priorMap.docKey == docKey) ? priorMap.map : [:]
            var merged = Self.merge(
                snapshot,
                connection: request.connection,
                geometry: geometry,
                firstID: firstID,
                reuseFrom: reuseFrom,
                existingDOMRefIDs: reusedMap
            )
            // Nothing listed (a canvas, a page still blank): the browser's own tree may still know more.
            if merged.nodes.isEmpty { continue }
            merged.readAt = pending.started
            return merged
        }
        return nil
    }

    /// True when the extension's window is the one in front: focused (a private window the extension may not
    /// see can sit exactly over a normal one) and where accessibility says the front window is.
    static func showsFrontWindow(_ window: WindowInfo, windowFrame: CGRect?) -> Bool {
        guard window.focused else { return false }
        guard let windowFrame, windowFrame.width > 0, let frame = window.frame else { return true }
        return PageGeometry.sameWindow(frame, windowFrame)
    }

    /// True when frames from other sites cover most of the viewport: their controls are not listed, and the
    /// browser's accessibility tree does include them.
    static func mostlyOtherSites(_ snapshot: PageSnapshot) -> Bool {
        let viewportArea = snapshot.viewport.width * snapshot.viewport.height
        guard viewportArea > 0, let frames = snapshot.opaqueFrames else { return false }
        let covered = frames.compactMap { BridgeGeometry.rect($0) }.reduce(0) { $0 + Double($1.width * $1.height) }
        return covered / viewportArea > 0.5
    }

    static func merge(
        _ snapshot: PageSnapshot,
        connection: BrowserConnection,
        geometry: PageGeometry,
        firstID: Int,
        reuseFrom: Int? = nil,
        existingDOMRefIDs: [String: Int] = [:]
    ) -> MergedPage {
        var nodes: [AXNodeSnapshot] = []
        var anchors: [AXNodeSnapshot] = []
        var refs: [Int: ElementRef] = [:]
        var domRefToID: [String: Int] = [:]
        var usedIDs = Set<Int>()
        // Preserve previously assigned numeric IDs for unchanged DOM refs (`e1`, `e2`...) on the same document
        // so element IDs remain stable across refreshes within a batch or multi-turn task.
        var nextID = max(firstID, (existingDOMRefIDs.values.max() ?? (firstID - 1)) + 1)
        var nextAnchorID = -10_000
        for element in snapshot.elements {
            let assignedID: Int
            let allocatedNew: Bool
            if let existing = existingDOMRefIDs[element.id], existing >= reuseFrom ?? firstID, !usedIDs.contains(existing) {
                assignedID = existing
                allocatedNew = false
            } else {
                while usedIDs.contains(nextID) { nextID += 1 }
                assignedID = nextID
                allocatedNew = true
            }
            guard let node = node(for: element, id: assignedID, geometry: geometry) else { continue }
            if allocatedNew { nextID += 1 }
            usedIDs.insert(assignedID)
            nodes.append(node)
            refs[assignedID] = ElementRef(connection: connection, tabId: snapshot.tab.id, docId: snapshot.docId, elementID: element.id, node: node, options: Self.wholeOptions(element.options), isNumber: element.role == "spinbutton")
            domRefToID[element.id] = assignedID
            if let ctx = node.context, !ctx.isEmpty {
                anchors.append(AXNodeSnapshot(
                    id: nextAnchorID,
                    role: "StaticText",
                    title: ctx,
                    value: nil,
                    x: node.x,
                    y: node.y,
                    w: node.w,
                    h: node.h
                ))
                nextAnchorID -= 1
            }
        }
        let secure = snapshot.secureRects.compactMap { BridgeGeometry.rect($0) }
            .map { geometry.screenRect($0).intersection(geometry.area) }
            .filter { !$0.isNull && $0.width >= 2 && $0.height >= 2 }
        let context = PageContext(connection: connection, tabId: snapshot.tab.id, geometry: geometry, url: snapshot.url)
        let docKey = "\(snapshot.tab.id):\(snapshot.docId)"
        var page = MergedPage(
            nodes: nodes,
            anchors: anchors,
            secureRects: secure,
            refs: refs,
            domRefToID: domRefToID,
            docKey: docKey,
            webMCPTools: snapshot.webmcpTools ?? [],
            context: context,
            readMs: snapshot.ms.map { Int($0) }
        )
        page.pageURL = snapshot.tab.url
        return page
    }

    /// The accessibility-style element for one page control, or nil when it has no usable name or size.
    public static func node(for element: PageElement, id: Int, geometry: PageGeometry) -> AXNodeSnapshot? {
        guard let css = element.cssRect else { return nil }
        let screen = geometry.screenRect(css).intersection(geometry.area)
        guard !screen.isNull, screen.width >= 2, screen.height >= 2 else { return nil }
        let role = axRole(for: element)
        let name = element.name.trimmingCharacters(in: .whitespacesAndNewlines)
        let value = element.value?.trimmingCharacters(in: .whitespacesAndNewlines)
        let ctx = element.context?.trimmingCharacters(in: .whitespacesAndNewlines)
        let takesText = ["TextField", "TextArea", "SearchField", "ComboBox"].contains(role)
        if name.isEmpty && (value ?? "").isEmpty && !takesText { return nil }
        return AXNodeSnapshot(
            id: id,
            role: role,
            title: name.isEmpty ? "(unlabeled)" : name,
            value: (value ?? "").isEmpty ? nil : value,
            x: Int(screen.minX.rounded()),
            y: Int(screen.minY.rounded()),
            w: max(1, Int(screen.width.rounded())),
            h: max(1, Int(screen.height.rounded())),
            isFocused: element.focused == true,
            isEnabled: element.disabled == true ? false : nil,
            isSelected: element.selected == true ? true : nil,
            isExpanded: element.expanded,
            context: (ctx ?? "").isEmpty ? nil : ctx
        )
    }

    /// The options of a drop-down list, unless the page may have left some out (it sends 30 at most).
    static func wholeOptions(_ options: [String]?) -> [String] { options.map { $0.count < 30 ? $0 : [] } ?? [] }

    /// The accessibility role name (without "AX") that the rest of Benson already understands.
    public static func axRole(for element: PageElement) -> String {
        if element.options != nil { return "PopUpButton" }
        switch element.role {
        case "link": return "Link"
        case "checkbox", "menuitemcheckbox": return "CheckBox"
        case "switch": return "Switch"
        case "radio", "menuitemradio": return "RadioButton"
        case "textbox": return element.multiline == true ? "TextArea" : "TextField"
        case "searchbox": return "SearchField"
        case "spinbutton": return "TextField"
        case "combobox": return "ComboBox"
        case "listbox": return "PopUpButton"
        case "slider": return "Slider"
        case "tab": return "Tab"
        case "menuitem", "option": return "MenuItem"
        case "treeitem": return "Row"
        case "gridcell": return "Cell"
        default: return "Button"
        }
    }

    /// Replaces the page elements behind the current accessibility ids (with the snapshot's own caches).
    func replace(with page: MergedPage?) {
        lock.withLock {
            refs = page?.refs ?? [:]
            refsReadAt = page?.readAt ?? 0
            refsPageURL = page?.pageURL ?? ""
            if let page {
                stableDocKey = page.docKey
                stableIDByDOMRef = page.domRefToID
            } else {
                stableDocKey = ""
                stableIDByDOMRef = [:]
            }
            context = page?.context ?? context.flatMap { $0.connection.isReady ? $0 : nil }
            if let page { lastRead = (page.nodes.count, page.readMs) }
        }
    }

    /// Host of the page in the latest accessibility list, when that list came from the extension and is at most
    /// `maxAge` seconds old. Nil otherwise (no extension, another app in front, or an old list).
    public func currentPageHost(maxAge: TimeInterval = 120) -> String? {
        let (raw, readAt) = lock.withLock { (refsPageURL, refsReadAt) }
        guard !raw.isEmpty, readAt > 0, ProcessInfo.processInfo.systemUptime - readAt <= maxAge,
              let host = URL(string: raw)?.host?.lowercased(), !host.isEmpty else { return nil }
        return host
    }

    /// Stable extension DOM ref (`e1`, `e2`...) corresponding to numeric element `id`, if any.
    public func stableDOMRef(for id: Int) -> String? {
        lock.withLock { refs[id]?.elementID }
    }

    /// Returns the last snapshot URL for `pid` when the browser extension covers that browser.
    public func currentPageURL(forBrowserPID pid: pid_t) -> String? {
        guard pid > 0 else { return nil }
        return lock.withLock {
            guard let ctx = context, ctx.connection.browserPID == pid, !ctx.url.isEmpty else { return nil }
            return ctx.url
        }
    }

    /// Queries the live active-tab URL from a connected browser extension (fast 150 ms budget),
    /// falling back to the cached `currentPageURL(forBrowserPID:)` when offline or timed out.
    public func livePageURL(forBrowserPID pid: pid_t) async -> String? {
        guard pid > 0 else { return nil }
        let cached = lock.withLock { () -> (connection: BrowserConnection, tabId: Int, url: String)? in
            guard let ctx = context, ctx.connection.browserPID == pid, ctx.connection.isReady else { return nil }
            return (ctx.connection, ctx.tabId, ctx.url)
        }
        if let cached,
           let state = try? await cached.connection.request(.state, TabParams(tabId: cached.tabId), as: StateResult.self, timeout: 0.15),
           !state.tab.url.isEmpty {
            return state.tab.url
        }
        if let cached, !cached.url.isEmpty {
            return cached.url
        }
        return nil
    }

    /// The last page read through the extension, for diagnostics ("42 elements, 14 ms in the page").
    public var lastReadSummary: String? {
        lock.withLock {
            lastRead.map { read in "\(read.elements) elements" + (read.ms.map { ", \($0) ms in the page" } ?? "") }
        }
    }

    private func ref(_ id: Int) -> ElementRef? {
        lock.withLock { refs[id] }
    }

    /// What the page itself knows element `id` by, for as long as it is that page.
    func key(id: Int) -> String? { ref(id).map { "\($0.tabId) \($0.docId) \($0.elementID)" } }

    /// Where the page says element `id` is, from its last read, and when that was. nil when it lists no such element.
    func listed(id: Int) -> (node: AXNodeSnapshot, readAt: TimeInterval)? {
        lock.withLock { refs[id].map { ($0.node, refsReadAt) } }
    }

    // MARK: - Actions on listed elements (called by AccessibilityEngine, off the main thread)

    /// Presses page element `id` through the page. nil when `id` is not a page element.
    func press(id: Int, backgroundOnly: Bool) -> PressResult? {
        guard let ref = ref(id) else { return nil }
        if takeUnansweredClick(ref) {
            return clickForReal(ref, id: id, backgroundOnly: backgroundOnly)
        }
        switch clickInPage(ref) {
        case .clicked(let openedTab):
            return PressResult(.pressed, point: ref.node.center, detail: "Clicked #\(id) in the page" + (openedTab ? " (it opened in a new tab)" : ""))
        case .leftPage:
            return PressResult(.pressed, point: ref.node.center, detail: "Clicked #\(id), and the page changed")
        case .noReaction where Self.pressingTwiceIsHarmless(ref.node.role):
            return clickForReal(ref, id: id, backgroundOnly: backgroundOnly)
        case .noReaction, .unknown:
            return .uncertain("Clicked #\(id) in the page", point: ref.node.center)
        case .refused(let error):
            guard error.code.allowsFallback else { return PressResult(.notPressed, detail: Self.explain(error, id: id)) }
            return clickForReal(ref, id: id, backgroundOnly: backgroundOnly)
        }
    }

    private enum PageClick {
        case clicked(openedTab: Bool)
        /// The page went elsewhere as it was clicked.
        case leftPage
        /// The page took the click and showed nothing for it: a site that ignores script clicks, a control that
        /// does nothing, or one that works silently.
        case noReaction
        /// No answer, and no sign either way.
        case unknown
        /// It certainly did not happen.
        case refused(BrowserBridgeError)
    }

    /// One click through the page, and what came of it. Never clicks twice.
    private func clickInPage(_ ref: ElementRef) -> PageClick {
        let before = desk.facts(ref.connection.browserPID)
        let params = ElementParams(tabId: ref.tabId, id: ref.elementID, docId: ref.docId)
        do {
            // Smart waiting times the step's effect from its input; this one is the page's own click.
            InputClock.noteInput()
            let result = try ref.connection.requestSync(.click, params, as: ActionResult.self, timeout: Self.actionTimeout)
            if result.openedTabId != nil { return .clicked(openedTab: true) }
            guard result.mutated == false, desk.facts(ref.connection.browserPID).change(since: before) == nil else {
                return .clicked(openedTab: false)
            }
            noteUnansweredClick(ref)
            return .noReaction
        } catch {
            let error = error as? BrowserBridgeError ?? BrowserBridgeError(.internal, "\(error)")
            guard error.code.mayHaveActed else { return .refused(error) }
            if error.code == .navigated { return .leftPage }
            // A page that opened a dialog of its own cannot answer until the dialog is closed.
            if showsChange(ref, since: before) { return .clicked(openedTab: false) }
            noteUnansweredClick(ref)
            return .unknown
        }
    }

    /// Looks for a sign that the page did something: the browser's windows and focus, the tab's address, the
    /// control's own state.
    private func showsChange(_ ref: ElementRef, since before: PressFacts) -> Bool {
        let (address, params) = (lock.withLock { refsPageURL }, ElementParams(tabId: ref.tabId, id: ref.elementID, docId: ref.docId))
        var waited = 0
        while true {
            if desk.facts(ref.connection.browserPID).change(since: before) != nil { return true }
            if ref.connection.isReady {
                if !address.isEmpty,
                   let state = try? ref.connection.requestSync(.state, TabParams(tabId: ref.tabId), as: StateResult.self, timeout: 0.3),
                   !state.tab.url.isEmpty, state.tab.url != address {
                    return true
                }
                do {
                    let now = try ref.connection.requestSync(.inspect, params, as: InspectResult.self, timeout: 0.3)
                    if let value = now.value, let listed = ref.node.value, value != listed { return true }
                } catch let error as BrowserBridgeError where error.code == .staleElement {
                    return true
                } catch {}
            }
            guard waited < PressCheck.evidenceWaitMs else { return false }
            desk.sleep(200)
            waited += 200
        }
    }

    /// Clicking into a text field a second time only puts the cursor there again.
    private static func pressingTwiceIsHarmless(_ role: String) -> Bool {
        ["TextField", "TextArea", "SearchField", "ComboBox"].contains(role)
    }

    private static func clickKey(_ ref: ElementRef) -> String { "\(ref.tabId) \(ref.docId) \(ref.elementID)" }

    private func noteUnansweredClick(_ ref: ElementRef) {
        lock.withLock { _ = unansweredClicks.insert(Self.clickKey(ref)) }
    }

    private func takeUnansweredClick(_ ref: ElementRef) -> Bool {
        lock.withLock { unansweredClicks.remove(Self.clickKey(ref)) != nil }
    }

    private func clickForReal(_ ref: ElementRef, id: Int, backgroundOnly: Bool) -> PressResult {
        guard desk.isInFront(ref.connection.browserPID) else {
            return PressResult(.notPressed, detail: "The browser is no longer in front, so #\(id) was not clicked.")
        }
        if let why = desk.refusal(ref.node.center, ref.connection.browserPID, !backgroundOnly) {
            return PressResult(.notPressed, detail: why)
        }
        desk.click(ref.node.center, backgroundOnly)
        return PressResult(
            .pressed, point: ref.node.center,
            detail: backgroundOnly ? "Background click-and-restore on #\(id)" : "Clicked center of #\(id)"
        )
    }

    /// Types `value` into page element `id` (replacing what is there), chooses it in a drop-down list, or
    /// turns a checkbox on or off. nil when `id` is not a page element. `dropdown` chooses in a list that the page
    /// built itself, which it cannot be told to do; nil when the control is no such list. `mayChoose`: see `DropdownPolicy.mayTake`.
    func setValue(
        id: Int, value: String, backgroundOnly: Bool, mayChoose: (String) -> Bool = { _ in true },
        dropdown: (_ node: AXNodeSnapshot, _ browser: pid_t) -> (ok: Bool, point: CGPoint?, detail: String)? = { _, _ in nil }
    ) -> (ok: Bool, point: CGPoint?, detail: String)? {
        guard let ref = ref(id) else { return nil }
        var params = ElementParams(tabId: ref.tabId, id: ref.elementID, docId: ref.docId)
        params.text = value
        if !ref.options.isEmpty {
            switch DropdownPolicy.option(for: value, in: ref.options) {
            // The page cuts long names short; those it finds by what was asked.
            case .one(let index):
                let option = ref.options[index]
                guard DropdownPolicy.mayTake(option, asked: value, mayChoose: mayChoose) else {
                    return (false, ref.node.center, "#\(id): \(DropdownPolicy.fullNameDetail(option: option))")
                }
                if option.count < DropdownPolicy.pageNameLimit { params.text = option }
            case .several(let found):
                return (false, ref.node.center, "#\(id): \(DropdownPolicy.severalDetail(asked: value, options: found.map { ref.options[$0] }, isOpen: false))")
            case .none:
                return (false, ref.node.center, "#\(id): \(DropdownPolicy.noneDetail(asked: value, options: ref.options, isOpen: false))")
            }
        }
        params.replace = true
        do {
            InputClock.noteInput()
            let result = try ref.connection.requestSync(.type, params, as: ActionResult.self, timeout: Self.actionTimeout + 1)
            if let selected = result.selected {
                return (true, ref.node.center, "Chose \"\(selected.prefix(60))\" in #\(id) in the page")
            }
            if result.value != nil || result.unchanged == true {
                return (true, ref.node.center, "Set #\(id) in the page to \(result.value ?? value)")
            }
            if value.isEmpty { return emptied(ref, id: id, left: result.length == 0 ? "" : liveValue(id: id) ?? nil) }
            if ref.isNumber, result.matches == false, let now = liveValue(id: id) ?? nil, NumberText.took(value, was: ref.node.value, now: now, isInPage: true) == false {
                return (false, ref.node.center, NumberText.told(value, "#\(id)", now: now))
            }
            return (true, ref.node.center, "Typed into #\(id) in the page")
        } catch let error as BrowserBridgeError {
            // Typing a text again replaces it with the same text. A switch or a list would be changed back.
            if error.code.mayHaveActed, !Self.pressingTwiceIsHarmless(ref.node.role) {
                if let now = liveValue(id: id) ?? nil, now.caseInsensitiveCompare(value) == .orderedSame {
                    return (true, ref.node.center, "Set #\(id) in the page to \(now)")
                }
                return (false, ref.node.center, PressResult.uncertain("Set #\(id) in the page").detail)
            }
            guard error.code.allowsFallback || error.code == .notEditable else { return (false, nil, Self.explain(error, id: id)) }
            guard desk.isInFront(ref.connection.browserPID) else {
                return (false, nil, "The browser is no longer in front, so #\(id) was not typed into.")
            }
            if let chosen = dropdown(ref.node, ref.connection.browserPID) { return chosen }
            guard error.code.allowsFallback else { return (false, nil, Self.explain(error, id: id)) }
            if let why = desk.refusal(ref.node.center, ref.connection.browserPID, !backgroundOnly) { return (false, nil, why) }
            // The usual path: click the field, select what is there and type.
            guard !InputInjector.shared.isSecureInputActive() else {
                return (false, ref.node.center, "Paused: macOS Secure Input active")
            }
            let pt = ref.node.center
            if backgroundOnly {
                InputInjector.shared.clickPreservingCursor(at: pt)
            } else {
                InputInjector.shared.click(at: pt)
            }
            usleep(50_000)
            if value.isEmpty {
                // In another place the same keys would delete something else.
                guard (try? ref.connection.requestSync(.inspect, params, as: InspectResult.self, timeout: 1))?.focused == true else {
                    return (false, pt, "#\(id) did not get the keyboard, so nothing was deleted.")
                }
                InputInjector.shared.pressHotkey(["cmd", "a"])
                usleep(20_000)
                InputInjector.shared.pressHotkey(["delete"])
                usleep(50_000)
                return emptied(ref, id: id, left: liveValue(id: id) ?? nil)
            }
            func typeOverAll(_ text: String) {
                InputInjector.shared.pressHotkey(["cmd", "a"])
                usleep(20_000)
                InputInjector.shared.typeText(text)
            }
            if ref.isNumber, let (inside, behind) = NumberTyping.split(value) {
                let made = NumberTyping(
                    text: inside, isInPage: true, row: { [self.liveValue(id: id) ?? nil] }, type: { _ in typeOverAll(inside) }, keyboard: { .notTold }
                ).run(overAll: true, isNamed: true)
                if made.took == false { return (false, pt, NumberText.told(inside, "#\(id)", now: made.holds, behind: !behind.isEmpty)) }
                if let next = AccessibilityEngine.shared.typeOn(behind).next, !next.ok { return (false, pt, "Focused & typed into #\(id). \(next.detail)") }
            } else {
                typeOverAll(value)
            }
            return (true, pt, "Focused & typed into #\(id)")
        } catch {
            return (false, nil, "Could not type into #\(id): \(error)")
        }
    }

    private func emptied(_ ref: ElementRef, id: Int, left: String?) -> (ok: Bool, point: CGPoint?, detail: String) {
        let told = EmptiedField.told("#\(id)", was: ref.node.value, left: left, isNumber: TargetResolver.isNumberField(role: ref.node.role))
        return (told.ok, ref.node.center, told.detail)
    }

    /// The live value of page element `id` ("on"/"off" for a switch). Outer nil when `id` is not a page
    /// element; inner nil when the page did not say.
    func liveValue(id: Int) -> String?? {
        guard let ref = ref(id) else { return .none }
        let params = ElementParams(tabId: ref.tabId, id: ref.elementID, docId: ref.docId)
        let result = try? ref.connection.requestSync(.inspect, params, as: InspectResult.self, timeout: 1)
        return .some(result?.value)
    }

    /// What the web dialog around the listed element at `point` says; nil when it is not in one.
    func dialog(at point: CGPoint) -> DialogFacts? {
        let refs = lock.withLock { self.refs }
        guard let ref = Self.soleElementID(containing: point, in: refs.values.map(\.node)).flatMap({ refs[$0] }) else { return nil }
        var params = ElementParams(tabId: ref.tabId, id: ref.elementID, docId: ref.docId)
        params.dialog = true
        return Self.facts(try? ref.connection.requestSync(.inspect, params, as: InspectResult.self, timeout: 0.4))
    }

    /// What the web dialog that has the keyboard says, and the button Return presses in it.
    func dialogWithKeyboard(browserPID: pid_t) -> DialogFacts? {
        guard let context = lock.withLock({ self.context }), context.connection.browserPID == browserPID, context.connection.isReady else { return nil }
        return Self.facts(try? context.connection.requestSync(.inspect, FocusedDialogParams(tabId: context.tabId), as: InspectResult.self, timeout: 0.4))
    }

    private static func facts(_ result: InspectResult?) -> DialogFacts? {
        result?.dialog.map { DialogFacts(text: $0.text, defaultButton: $0.defaultButton ?? "") }
    }

    /// A result line for the model when the page refused.
    static func explain(_ error: BrowserBridgeError, id: Int) -> String {
        switch error.code {
        case .staleElement, .navigated:
            return "The page changed, so #\(id) is gone. Look at the screen again."
        case .notVisible:
            return "#\(id) is covered (maybe by a dialog) or off screen."
        case .disabled:
            return "#\(id) is turned off (disabled)."
        case .passwordField:
            return "Benson does not fill password fields. Ask the user to type it."
        case .sensitiveSite:
            return SensitiveSites.refusal(for: .builtIn)
        case .notEditable:
            return "#\(id) does not take text."
        case .notFound:
            return String(error.message.prefix(400))
        default:
            return "#\(id): \(error.message.prefix(200))"
        }
    }

    // MARK: - A click at screen pixels on a listed element (called by the orchestrator, off the main thread)

    /// One on-screen window, as the window server lists them (front to back).
    public struct ScreenWindow: Sendable, Equatable {
        public let ownerPID: pid_t
        public let layer: Int
        /// Global screen points, top-left origin.
        public let bounds: CGRect
        public let alpha: Double

        public init(ownerPID: pid_t, layer: Int, bounds: CGRect, alpha: Double = 1) {
            self.ownerPID = ownerPID
            self.layer = layer
            self.bounds = bounds
            self.alpha = alpha
        }

        /// The windows on screen now, front to back.
        static func onScreen() -> [ScreenWindow] {
            guard let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID)
                as? [[String: Any]] else { return [] }
            return list.compactMap { info in
                guard let pid = (info[kCGWindowOwnerPID as String] as? NSNumber)?.int32Value,
                      let dict = info[kCGWindowBounds as String] as? NSDictionary,
                      let bounds = CGRect(dictionaryRepresentation: dict) else { return nil }
                return ScreenWindow(
                    ownerPID: pid,
                    layer: (info[kCGWindowLayer as String] as? NSNumber)?.intValue ?? 0,
                    bounds: bounds,
                    alpha: (info[kCGWindowAlpha as String] as? NSNumber)?.doubleValue ?? 1
                )
            }
        }
    }

    /// What a pixel click checks on screen just before it goes through the page.
    struct ClickScene: Sendable {
        var frontmostPID: pid_t
        /// The last time Benson clicked, typed, pressed or scrolled (see `InputClock`).
        var lastInputUptime: Double
        var ownPID: pid_t
        /// Read last, only when everything else already allows the click.
        var windows: @Sendable () -> [ScreenWindow]

        static func live() -> ClickScene {
            ClickScene(
                frontmostPID: NSWorkspace.shared.frontmostApplication?.processIdentifier ?? 0,
                lastInputUptime: InputClock.lastInputUptime,
                ownPID: getpid(),
                windows: { ScreenWindow.onScreen() }
            )
        }
    }

    /// Window levels below the Dock's: normal windows, floating panels and utility windows. The Dock, the menu
    /// bar and status items sit higher, in windows that can span the screen while letting clicks through.
    static let coveringLayers = 0..<20

    /// The id of the one listed element whose rectangle contains `point` (screen points), or nil when none or
    /// several do (a button inside a clickable card): which of those a real click would reach is not known.
    public static func soleElementID(containing point: CGPoint, in nodes: [AXNodeSnapshot]) -> Int? {
        var found: Int?
        for node in nodes where node.w > 0 && node.h > 0 {
            guard CGRect(x: node.x, y: node.y, width: node.w, height: node.h).contains(point) else { continue }
            if found != nil { return nil }
            found = node.id
        }
        return found
    }

    /// True when a real click at `point` would reach the browser window showing the page (whose web area is
    /// `pageArea`): the frontmost window that could take the click there is that window, and not another app's,
    /// nor a browser pop-up over the page (an autofill list, a permission bubble). Benson's own windows are
    /// skipped (its overlays let clicks through or move aside), and so are invisible ones.
    public static func clickReachesPage(at point: CGPoint, pageArea: CGRect, browserPID: pid_t, windows: [ScreenWindow], ownPID: pid_t) -> Bool {
        for window in windows where window.ownerPID != ownPID && window.alpha > 0 && window.bounds.contains(point) {
            guard window.ownerPID == browserPID || coveringLayers.contains(window.layer) else { continue }
            return window.ownerPID == browserPID && window.bounds.insetBy(dx: -2, dy: -2).contains(pageArea)
        }
        return false
    }

    /// The listed element a real click at `point` would land on, when Benson can click it through the page
    /// instead: the browser is in front, nothing Benson did since the page was read (at `readAt`) can have moved
    /// what is there, exactly one listed element contains the point, and the page's window is the one under it.
    /// nil keeps the real click.
    static func pixelClickTarget(
        at point: CGPoint,
        nodes: [AXNodeSnapshot],
        pageArea: CGRect,
        browserPID: pid_t,
        readAt: Double,
        scene: ClickScene
    ) -> Int? {
        guard browserPID > 0, scene.frontmostPID == browserPID else { return nil }
        // A click, typing or scroll since the page was read may have moved what is at the point.
        guard readAt > 0, scene.lastInputUptime < readAt else { return nil }
        guard pageArea.contains(point), let id = soleElementID(containing: point, in: nodes) else { return nil }
        guard clickReachesPage(at: point, pageArea: pageArea, browserPID: browserPID, windows: scene.windows(), ownPID: scene.ownPID) else {
            return nil
        }
        return id
    }

    /// The one listed page element whose rectangle contains `point`, from the latest list (no live checks), so a
    /// pixel click can be safety-checked against that control's own name.
    public func listedElement(containing point: CGPoint) -> AXNodeSnapshot? {
        let refs = lock.withLock { self.refs }
        return Self.soleElementID(containing: point, in: refs.values.map(\.node)).flatMap { refs[$0]?.node }
    }

    /// A left click at screen `point`, sent through the page to the one listed element there (see
    /// `pixelClickTarget`), so the real mouse stays where it is. The element, and what came of the click; nil when
    /// the click should be a real one, including when the page certainly did not take it.
    func clickListedElement(
        at point: CGPoint,
        privacyShieldEnabled: Bool,
        excludedAppNames: Set<String>,
        scene: ClickScene? = nil
    ) -> (node: AXNodeSnapshot, openedTab: Bool, isUncertain: Bool)? {
        let (refs, context, readAt) = lock.withLock { (self.refs, self.context, self.refsReadAt) }
        guard let context, !refs.isEmpty else { return nil }
        let pid = context.connection.browserPID
        guard Self.allowed(pid: pid, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) else { return nil }
        let nodes = refs.values.filter { $0.connection === context.connection && $0.tabId == context.tabId }.map(\.node)
        guard let id = Self.pixelClickTarget(
            at: point,
            nodes: nodes,
            pageArea: context.geometry.area,
            browserPID: pid,
            readAt: readAt,
            scene: scene ?? .live()
        ), let ref = refs[id] else { return nil }
        // It was clicked here before and nothing came of it: this time with the real mouse.
        if takeUnansweredClick(ref) { return nil }
        switch clickInPage(ref) {
        case .clicked(let openedTab): return (ref.node, openedTab, false)
        // What the click changed is judged by the caller, from the screen.
        case .noReaction, .leftPage: return (ref.node, false, false)
        case .unknown: return (ref.node, false, true)
        case .refused: return nil
        }
    }

    // MARK: - Whole-page requests (async, for the orchestrator and SystemToolsEngine)

    /// False for a browser that Privacy Shield hides: the extension is never used there.
    static func allowed(pid: pid_t, privacyShieldEnabled: Bool, excludedAppNames: Set<String>) -> Bool {
        guard privacyShieldEnabled, let app = NSRunningApplication(processIdentifier: pid) else { return true }
        return !PrivacyAppPolicy.isPrivacyBlocked(
            appName: app.localizedName ?? "",
            bundleID: app.bundleIdentifier ?? "",
            userExcludedApps: excludedAppNames
        )
    }

    /// The connection and tab showing the front window of the browser `pid` (one connection per profile),
    /// or nil when no extension shows that window: a private window, a profile without the extension.
    func frontTab(browserPID pid: pid_t, windowFrame: CGRect? = nil) async -> (connection: BrowserConnection, tabId: Int)? {
        let candidates = BrowserBridge.shared.connections(forBrowserPID: pid)
        guard !candidates.isEmpty else { return nil }
        let frame = windowFrame ?? AccessibilityEngine.shared.focusedWindowHint(for: pid)?.frame
        for (connection, state) in await Self.states(of: candidates) where Self.showsFrontWindow(state.window, windowFrame: frame) {
            return (connection, state.tab.id)
        }
        return nil
    }

    /// The address of the tab in the front window of browser `pid`, and whether the extension itself refuses that
    /// page as a bank or password manager site (`SensitiveSiteGuard` asks before Benson looks at the screen). Reads
    /// only the tab's state, never the page. nil when no extension there shows the front window or none answered.
    public func frontTabAddress(browserPID pid: pid_t, timeout: TimeInterval = 0.6) async -> (url: String, refused: Bool)? {
        let candidates = BrowserBridge.shared.connections(forBrowserPID: pid)
        guard !candidates.isEmpty else { return nil }
        let frame = await Task.detached(priority: .userInitiated) {
            AccessibilityEngine.shared.focusedWindowHint(for: pid)?.frame
        }.value
        for (_, state) in await Self.states(of: candidates, timeout: timeout)
        where Self.showsFrontWindow(state.window, windowFrame: frame) {
            return (state.tab.url, state.page == BridgeErrorCode.sensitiveSite.rawValue)
        }
        return nil
    }

    private static func states(of candidates: [BrowserConnection], timeout: TimeInterval = 1) async -> [(BrowserConnection, StateResult)] {
        await withTaskGroup(of: (BrowserConnection, StateResult?).self) { group in
            for connection in candidates {
                group.addTask {
                    (connection, try? await connection.request(.state, TabParams(), as: StateResult.self, timeout: timeout))
                }
            }
            var out: [(BrowserConnection, StateResult)] = []
            for await (connection, state) in group {
                if let state { out.append((connection, state)) }
            }
            return out.sorted { $0.0.id < $1.0.id }
        }
    }

    /// Of the connections of one browser, the profile whose window is focused. When that browser is in
    /// front but no extension sees a focused window (a private window is in front), none.
    private static func pick(_ candidates: [BrowserConnection]) async -> BrowserConnection? {
        guard let first = candidates.first else { return nil }
        let states = await states(of: candidates)
        if let focused = states.first(where: { $0.1.window.focused }) { return focused.0 }
        let browserInFront = NSWorkspace.shared.frontmostApplication?.processIdentifier == first.browserPID
        return browserInFront ? nil : first
    }

    /// The text of the page in the front tab, or nil when the extension is not connected there or the page
    /// refused (a bank or password manager site, a browser page).
    public func readText(
        browserPID pid: pid_t,
        windowFrame: CGRect?,
        maxChars: Int,
        privacyShieldEnabled: Bool,
        excludedAppNames: Set<String>
    ) async -> TextResult? {
        guard Self.allowed(pid: pid, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames),
              let front = await frontTab(browserPID: pid, windowFrame: windowFrame) else { return nil }
        return try? await front.connection.request(.readText, ReadTextParams(tabId: front.tabId, maxChars: maxChars), as: TextResult.self, timeout: 6)
    }

    /// Waits for the front tab to finish loading and go quiet. true when it settled, false when it was still
    /// busy at the timeout, nil when the extension cannot tell (not connected, a browser page).
    public func waitForPageSettled(
        browserPID pid: pid_t,
        timeoutMs: Int,
        privacyShieldEnabled: Bool,
        excludedAppNames: Set<String>
    ) async -> Bool? {
        guard pid > 0, BrowserBridge.shared.hasConnection(forBrowserPID: pid),
              Self.allowed(pid: pid, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames),
              let front = await frontTab(browserPID: pid) else { return nil }
        let params = WaitSettledParams(tabId: front.tabId, timeoutMs: max(200, timeoutMs), quietMs: 300)
        let result = try? await front.connection.request(.waitSettled, params, as: SettleResult.self, timeout: Double(timeoutMs) / 1000 + 1.5)
        return result?.settled
    }

    /// Scrolls the page in front by `lines` (negative scrolls down, as for `scroll`), at `point` (screen
    /// points) when given. true when the page moved; nil to let the real scroll wheel try instead (no
    /// extension, a point outside the page, nothing moved).
    public func scroll(
        browserPID pid: pid_t,
        at point: CGPoint?,
        lines: Int,
        columns: Int,
        privacyShieldEnabled: Bool,
        excludedAppNames: Set<String>
    ) async -> Bool? {
        guard pid > 0, BrowserBridge.shared.hasConnection(forBrowserPID: pid),
              Self.allowed(pid: pid, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames),
              let front = await frontTab(browserPID: pid) else { return nil }
        let connection = front.connection
        let page = lock.withLock { context }.flatMap { $0.connection === connection && $0.tabId == front.tabId ? $0 : nil }
        let scale = Double(page?.geometry.scale ?? 1)
        var x: Double?
        var y: Double?
        if let point {
            guard let page, page.geometry.area.contains(point) else { return nil }
            let css = page.geometry.cssPoint(point)
            x = Double(css.x)
            y = Double(css.y)
        }
        let params = ScrollParams(
            tabId: front.tabId,
            x: x,
            y: y,
            dx: -Double(columns) * Self.pointsPerScrollLine / scale,
            dy: -Double(lines) * Self.pointsPerScrollLine / scale
        )
        InputClock.noteInput()
        guard let result = try? await connection.request(.scroll, params, as: ActionResult.self, timeout: 2),
              result.moved == true else { return nil }
        return true
    }

    /// Opens `url` in the running browser named `browserName` through its extension: an open tab on the same
    /// site is reused, otherwise a new tab opens in its front window. The result line, or nil when the
    /// extension is not connected in that browser (the usual path then opens the link).
    public func openURL(_ url: String, inBrowserNamed browserName: String, activate: Bool, keepPathIfRoot: Bool) async -> String? {
        let candidates = BrowserBridge.shared.readyConnections().filter { connection in
            connection.browserAppName.caseInsensitiveCompare(browserName) == .orderedSame
                || SystemToolsEngine.canonicalSupportedBrowserName(appName: connection.browserAppName, bundleID: connection.browserBundleID) == browserName
        }
        guard let connection = await Self.pick(candidates) else { return nil }
        let params = OpenTabParams(url: url, reuseHost: true, keepPathIfRoot: keepPathIfRoot, focusWindow: activate)
        guard let result = try? await connection.request(.openTab, params, as: OpenTabResult.self, timeout: 4) else { return nil }
        if activate {
            let pid = connection.browserPID
            await MainActor.run { _ = NSRunningApplication(processIdentifier: pid)?.activate() }
        }
        let name = connection.displayName
        let host = URL(string: url)?.host.map { $0.hasPrefix("www.") ? String($0.dropFirst(4)) : $0 } ?? url
        if result.reused == true {
            return result.navigated == true
                ? "Navigated existing \(host) tab to \(url) in \(name)"
                : "Focused existing \(host) tab in \(name) (reused, no duplicate tab)"
        }
        return "Opened \(url) in \(name)"
    }
}
