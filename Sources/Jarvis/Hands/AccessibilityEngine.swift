import AppKit
import ApplicationServices
import BrowserBridgeKit
import Carbon
import Foundation
import os

/// Shared Privacy Shield app-matching policy used across Accessibility, ScreenCaptureKit, OCR, and SafetyGate.
/// The app lists come from `Resources/Shared/privacy-apps.json` (see `PrivacyAppList`), shared with Windows and Linux.
public enum PrivacyAppPolicy {
    /// Password managers, authenticators, private messengers and mail, keyrings and crypto wallets.
    public static let sensitiveBundlePrefixes: [String] = PrivacyAppList.active.sensitiveApps

    /// macOS security prompts Benson never reads or drives, even with Privacy Shield off.
    public static let systemSecurityBundleIDs: Set<String> = PrivacyAppList.active.systemPrompts

    public static func isSystemSecurityOrSelf(bundleID: String) -> Bool {
        let low = bundleID.lowercased()
        if low.isEmpty { return false }
        if let selfID = Bundle.main.bundleIdentifier?.lowercased(), !selfID.isEmpty, low == selfID {
            return true
        }
        return systemSecurityBundleIDs.contains(low)
    }

    private static func normalizePolicyIdentifier(_ raw: String) -> String {
        var s = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if let lastSep = s.lastIndex(where: { $0 == "/" || $0 == "\\" }) {
            s = String(s[s.index(after: lastSep)...])
        }
        s = s.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if s.hasSuffix(".app") {
            s = String(s.dropLast(4))
        }
        return s
    }

    private static func matchesPolicyToken(_ candidate: String, _ prefix: String) -> Bool {
        candidate == prefix
            || candidate.hasPrefix(prefix + ".")
            || candidate.hasPrefix(prefix + "-")
            || candidate.hasPrefix(prefix + " ")
    }

    public static func isPrivacyBlocked(
        appName: String,
        bundleID: String,
        userExcludedApps: Set<String>
    ) -> Bool {
        // A browser whose front tab shows a bank, payment or password manager site (or a site the user hides)
        // is hidden like an app for as long as it shows it.
        isPrivacyBlockedAsApp(appName: appName, bundleID: bundleID, userExcludedApps: userExcludedApps)
            || SensitiveSiteGuard.shared.isHiding(appName: appName, bundleID: bundleID)
    }

    /// True when the app itself is hidden (the user's list or the built-in one), whatever site its front tab shows.
    public static func isPrivacyBlockedAsApp(
        appName: String,
        bundleID: String,
        userExcludedApps: Set<String>
    ) -> Bool {
        let nameLow = normalizePolicyIdentifier(appName)
        let bidLow = normalizePolicyIdentifier(bundleID)
        guard !nameLow.isEmpty || !bidLow.isEmpty else { return false }

        for rawBlocked in userExcludedApps {
            let blocked = normalizePolicyIdentifier(rawBlocked)
            guard !blocked.isEmpty else { continue }
            if (!nameLow.isEmpty && matchesPolicyToken(nameLow, blocked))
                || (!bidLow.isEmpty && matchesPolicyToken(bidLow, blocked)) {
                return true
            }
        }
        for prefix in sensitiveBundlePrefixes {
            if (!nameLow.isEmpty && matchesPolicyToken(nameLow, prefix))
                || (!bidLow.isEmpty && matchesPolicyToken(bidLow, prefix)) {
                return true
            }
        }
        return false
    }
}

public struct AXNodeSnapshot: Sendable, Codable {
    public let id: Int
    public let role: String
    public internal(set) var title: String
    public internal(set) var value: String?
    public let x: Int
    public let y: Int
    public let w: Int
    public let h: Int
    public let isFocused: Bool
    public let isEnabled: Bool?
    public let isSelected: Bool?
    public internal(set) var isExpanded: Bool?
    /// Optional row/card/fieldset label distinguishing duplicate controls (e.g., "Billing address").
    public let context: String?
    /// An entry of the open list that one would have to scroll to. The app chooses it when it is asked to press it. There is
    /// no place for a click, and its frame is that of the list.
    var isOutOfView = false
    /// What an empty field shows in grey, see `FieldHint`. nil when something is in it.
    var hint: String?

    public init(
        id: Int,
        role: String,
        title: String,
        value: String?,
        x: Int,
        y: Int,
        w: Int,
        h: Int,
        isFocused: Bool = false,
        isEnabled: Bool? = nil,
        isSelected: Bool? = nil,
        isExpanded: Bool? = nil,
        context: String? = nil
    ) {
        self.id = id
        self.role = role
        self.title = title
        self.value = value
        self.x = x
        self.y = y
        self.w = w
        self.h = h
        self.isFocused = isFocused
        self.isEnabled = isEnabled
        self.isSelected = isSelected
        self.isExpanded = isExpanded
        self.context = context
    }

    private enum CodingKeys: String, CodingKey {
        case id, role, title, value, x, y, w, h, isFocused, isEnabled, isSelected, isExpanded, context
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decode(Int.self, forKey: .id)
        role = try c.decode(String.self, forKey: .role)
        title = try c.decode(String.self, forKey: .title)
        value = try c.decodeIfPresent(String.self, forKey: .value)
        x = try c.decode(Int.self, forKey: .x)
        y = try c.decode(Int.self, forKey: .y)
        w = try c.decode(Int.self, forKey: .w)
        h = try c.decode(Int.self, forKey: .h)
        isFocused = try c.decodeIfPresent(Bool.self, forKey: .isFocused) ?? false
        isEnabled = try c.decodeIfPresent(Bool.self, forKey: .isEnabled)
        isSelected = try c.decodeIfPresent(Bool.self, forKey: .isSelected)
        isExpanded = try c.decodeIfPresent(Bool.self, forKey: .isExpanded)
        context = try c.decodeIfPresent(String.self, forKey: .context)
    }

    public var center: CGPoint {
        CGPoint(x: Double(x) + Double(w) / 2.0, y: Double(y) + Double(h) / 2.0)
    }

    public var compactLine: String {
        compactLine(redactSecrets: true)
    }

    /// Redacts secrets BEFORE truncating so API keys / cards are never sliced below regex thresholds.
    /// When `imageLogicalBounds` + `imageEncodedSize` are provided (screenshot attached), projects `@(x,y)`
    /// into that exact screenshot's pixel coordinate space so the VLM never mixes logical points and image pixels.
    public func compactLine(
        number: Int? = nil,
        redactSecrets: Bool,
        imageLogicalBounds: CGRect? = nil,
        imageEncodedSize: CGSize? = nil
    ) -> String {
        let id = number ?? id
        let name = NamesOnly.short(redactSecrets ? PrivacyRedactor.redactText(title) : title)
        let valPart: String = {
            guard let v = value else { return "" }
            let safeV = redactSecrets ? PrivacyRedactor.redactText(v) : v
            return " val=\"\(safeV.prefix(40))\""
        }() + (hint.map { " hint=\"\(redactSecrets ? PrivacyRedactor.redactText($0) : $0)\"" } ?? "")
        var statePart = ""
        if let ctx = context?.trimmingCharacters(in: .whitespacesAndNewlines), !ctx.isEmpty {
            let safeCtx = redactSecrets ? PrivacyRedactor.redactText(ctx) : ctx
            statePart += " [in \(safeCtx.prefix(40))]"
        }
        if isFocused { statePart += " *focused" }
        if isEnabled == false { statePart += " [disabled]" }
        if isSelected == true { statePart += " [selected]" }
        if let expanded = isExpanded { statePart += expanded ? " [expanded]" : " [collapsed]" }

        if let bounds = imageLogicalBounds, let encoded = imageEncodedSize,
           bounds.width > 0, bounds.height > 0, encoded.width > 0, encoded.height > 0 {
            let cx = CGFloat(x) + CGFloat(w) / 2.0
            let cy = CGFloat(y) + CGFloat(h) / 2.0
            if bounds.contains(CGPoint(x: cx, y: cy)) {
                let sx = encoded.width / bounds.width
                let sy = encoded.height / bounds.height
                if encoded.width <= 1.0 && encoded.height <= 1.0 {
                    let fx = String(format: "%.3f", Double((cx - bounds.origin.x) * sx))
                    let fy = String(format: "%.3f", Double((cy - bounds.origin.y) * sy))
                    let fw = String(format: "%.3f", Double(CGFloat(w) * sx))
                    let fh = String(format: "%.3f", Double(CGFloat(h) * sy))
                    return "[\(id)] \(role) \"\(name)\"\(valPart)\(statePart) @(\(fx),\(fy)) \(fw)x\(fh)"
                }
                let px = Int(((cx - bounds.origin.x) * sx).rounded())
                let py = Int(((cy - bounds.origin.y) * sy).rounded())
                let pw = max(1, Int((CGFloat(w) * sx).rounded()))
                let ph = max(1, Int((CGFloat(h) * sy).rounded()))
                return "[\(id)] \(role) \"\(name)\"\(valPart)\(statePart) @(\(px),\(py)) \(pw)x\(ph)"
            }
            return "[\(id)] \(role) \"\(name)\"\(valPart)\(statePart) [off-crop — use ax_press]"
        }
        return "[\(id)] \(role) \"\(name)\"\(valPart)\(statePart) @(\(x + w/2),\(y + h/2)) \(w)x\(h)"
    }
}

/// A menu, sheet, dialog or popover that is open.
public struct OpenPopup: Sendable, Hashable {
    public let name: String
    public let frame: CGRect
}

public struct DesktopContextSnapshot: Sendable {
    public let appName: String
    public let bundleID: String
    public let pid: pid_t
    public let windowTitle: String
    public let windowFrame: CGRect
    public let screenSize: CGSize
    public let elements: [AXNodeSnapshot]
    /// Bounding boxes of any AXSecureTextField password inputs so Privacy Shield masks them locally.
    public let secureFieldRects: [CGRect]
    public let elapsedMs: Int
    /// Non-interactive headings, row labels, and static text anchors indexed outside the interactive element cap
    /// so `TargetResolver.bestMatch(near:)` resolves phrases like `press {label: "Edit", near: "Billing address"}`.
    public let staticAnchors: [AXNodeSnapshot]
    /// Optional WebMCP tools discovered by the browser extension on the active page.
    public let webMCPTools: [WebMCPTool]
    /// True when the page's interactive elements came directly from the Benson MV3 browser extension.
    public let fromBrowserExtension: Bool
    /// Visible controls past the limit of `elements`: the model gets their names only.
    public let alsoVisible: [AXNodeSnapshot]
    /// Named controls outside the visible part of the window, the nearest below first. A press scrolls to them.
    public let further: [AXNodeSnapshot]
    /// So many of `further` the model is told about; a press by name finds the others too.
    static let maxFurtherListed = 30
    /// All languages or countries there are fit in.
    static let maxEntriesListed = 300
    /// A web page is in the window, also when nothing on it could be read yet.
    public let hasPage: Bool
    /// Ids of what belongs to the web page, and of what is in a menu, sheet, dialog or popover.
    public let pageIDs: Set<Int>
    public let popupIDs: Set<Int>
    public let popups: [OpenPopup]
    /// The app was too slow to say what its window holds: most of it is missing here.
    public let isPartial: Bool
    /// `further` is not all there is.
    public let furtherCut: Bool
    /// The file that the window shows, when the app says which one it is.
    public let document: OpenDocument?
    /// The cells of a spreadsheet. They are in none of the lists.
    let grid: SheetGrid?
    /// The numbers that the model knows the controls by, once they have some.
    var numbers: ListNumbers?

    init(
        appName: String,
        bundleID: String,
        pid: pid_t,
        windowTitle: String,
        windowFrame: CGRect,
        screenSize: CGSize,
        elements: [AXNodeSnapshot],
        secureFieldRects: [CGRect],
        elapsedMs: Int,
        staticAnchors: [AXNodeSnapshot] = [],
        webMCPTools: [WebMCPTool] = [],
        fromBrowserExtension: Bool = false,
        alsoVisible: [AXNodeSnapshot] = [],
        further: [AXNodeSnapshot] = [],
        hasPage: Bool = false,
        pageIDs: Set<Int> = [],
        popupIDs: Set<Int> = [],
        popups: [OpenPopup] = [],
        isPartial: Bool = false,
        furtherCut: Bool = false,
        document: OpenDocument? = nil,
        grid: SheetGrid? = nil
    ) {
        self.appName = appName
        self.bundleID = bundleID
        self.pid = pid
        self.windowTitle = windowTitle
        self.windowFrame = windowFrame
        self.screenSize = screenSize
        self.elements = elements
        self.secureFieldRects = secureFieldRects
        self.elapsedMs = elapsedMs
        self.staticAnchors = staticAnchors
        self.webMCPTools = webMCPTools
        self.fromBrowserExtension = fromBrowserExtension
        self.alsoVisible = alsoVisible
        self.further = further
        self.hasPage = hasPage
        self.pageIDs = pageIDs
        self.popupIDs = popupIDs
        self.popups = popups
        self.isPartial = isPartial
        self.furtherCut = furtherCut
        self.document = document
        self.grid = grid
    }

    public var isVisuallyOpaque: Bool {
        elements.count < 4
    }

    static let unfinishedLine = "This list is not finished, the app answers slowly: more may be on screen than it says"

    /// `relevantTo`: the command or goal. Names from it come first among the controls that are told by name only.
    public func compactPromptSummary(
        redactSecrets: Bool = true,
        imageLogicalBounds: CGRect? = nil,
        imageEncodedSize: CGSize? = nil,
        relevantTo: String? = nil
    ) -> String {
        let hasImageProjection = (imageLogicalBounds != nil && imageEncodedSize != nil)
        let safeWindowTitle = redactSecrets ? PrivacyRedactor.redactText(windowTitle) : windowTitle
        var lines: [String] = [
            "App: \(appName) (\(bundleID))"
        ]
        if imageEncodedSize != nil {
            // Omit raw logical `frame=` / `Display:` when a screenshot is attached so the VLM only sees pixel space.
            lines.append("Window: \"\(safeWindowTitle)\"")
        } else {
            lines.append("Window: \"\(safeWindowTitle)\" frame=(\(Int(windowFrame.origin.x)),\(Int(windowFrame.origin.y)),\(Int(windowFrame.width))x\(Int(windowFrame.height)))")
            lines.append("Display: \(Int(screenSize.width))x\(Int(screenSize.height)) logical pts")
        }
        if elements.isEmpty {
            lines.append("AX Elements: NONE (opaque/canvas UI — request screenshot if clicking needed)")
        } else {
            let coordNote: String = {
                guard let enc = imageEncodedSize, hasImageProjection else { return "logical pts" }
                if enc.width <= 1.0 && enc.height <= 1.0 { return "normalized 0.0-1.0" }
                if Int(enc.width.rounded()) == 1000 && Int(enc.height.rounded()) == 1000 { return "normalized 0-1000" }
                return "coords in attached screenshot px"
            }()
            lines.append("AX Elements (\(elements.count), \(coordNote)):")
            for el in elements {
                lines.append("  \(el.compactLine(number: numbers?.number(of: el.id), redactSecrets: redactSecrets, imageLogicalBounds: imageLogicalBounds, imageEncodedSize: imageEncodedSize))")
            }
            let isAbove = { (node: AXNodeSnapshot) in node.center.y < windowFrame.midY }
            // What a list that lies over the page leaves out goes before the page.
            let entries = further.filter(\.isOutOfView), near = entries.isEmpty ? further.prefix(Self.maxFurtherListed) : []
            lines += [
                NamesOnly.line(
                    "MORE IN THE OPEN LIST, by name only (\(entries.count) entries; `press` chooses one, also when it is out of view)", Array(entries.prefix(Self.maxEntriesListed)),
                    command: relevantTo, redactSecrets: redactSecrets, limit: NamesOnly.maxCharactersOfTheWindow
                ),
                NamesOnly.line(
                    "Also visible (press by name)", alsoVisible, command: relevantTo, redactSecrets: redactSecrets, limit: NamesOnly.maxCharactersOfTheWindow
                ),
                NamesOnly.line(
                    "Further down, not on screen yet (press by name scrolls to it)", near.filter { !isAbove($0) },
                    redactSecrets: redactSecrets
                ),
                NamesOnly.line("Further up, not on screen (press by name scrolls to it)", near.filter(isAbove), redactSecrets: redactSecrets)
            ].compactMap { $0 }
        }
        if isPartial { lines.append(Self.unfinishedLine) }
        if let grid { lines.append(grid.text { redactSecrets ? PrivacyRedactor.redactText($0) : $0 }) }
        if !webMCPTools.isEmpty {
            let toolList = webMCPTools.prefix(12).map { tool -> String in
                let desc = tool.description?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
                return desc.isEmpty ? tool.name : "\(tool.name) (\(desc.prefix(60)))"
            }.joined(separator: ", ")
            lines.append("Page WebMCP Tools: \(redactSecrets ? PrivacyRedactor.redactText(toolList) : toolList)")
        }
        return lines.joined(separator: "\n")
    }
}

/// Pre-bridged static `CFArray` attribute lists so AX tree walks never re-bridge `[CFString]` across 750+ nodes.
final class AXStaticAttrs: @unchecked Sendable {
    static let shared = AXStaticAttrs()

    // `[role] + base11 + [children]` (13) — when role was not yet cached.
    let walkAttrsFull: CFArray
    let walkFullCount: Int = 13

    // `base11 + [children]` (12) — when role was cached and is a non-scrollable container.
    let walkAttrsKnown: CFArray
    let walkKnownCount: Int = 12

    // `base11 + [visibleChildren]` (12) — when role was cached and is a scrollable container (avoids `kAXChildrenAttribute`).
    let walkAttrsKnownVisible: CFArray
    let walkKnownVisibleCount: Int = 12

    // `base11` (11) — when role was cached and is a non-recursive leaf.
    let walkAttrsKnownLeaf: CFArray
    let walkKnownLeafCount: Int = 11

    // Compact walk attributes for `captureSecureFieldRects` (role, subrole, title, desc, help, placeholder, pos, size, children).
    let secureWalkAttrs: CFArray
    let secureWalkCount: Int = 9

    let windowMetaAttrs: CFArray
    let windowMetaCount: Int = 4

    let hitTestAttrs: CFArray
    let hitTestCount: Int = 5

    let selectedTextAttrs: CFArray
    let selectedTextCount: Int = 5

    let focusedInputAttrs: CFArray
    let focusedInputCount: Int = 3

    let roleAndSubroleAttrs: CFArray
    let roleAndSubroleCount: Int = 2

    let frameAttrs: CFArray
    let frameCount: Int = 2

    private init() {
        let base11: [CFString] = [
            kAXSubroleAttribute as CFString,     // +0
            kAXTitleAttribute as CFString,       // +1
            kAXDescriptionAttribute as CFString, // +2
            kAXHelpAttribute as CFString,        // +3
            "AXPlaceholderValue" as CFString,    // +4
            kAXPositionAttribute as CFString,    // +5
            kAXSizeAttribute as CFString,        // +6
            kAXEnabledAttribute as CFString,     // +7
            kAXSelectedAttribute as CFString,    // +8
            kAXExpandedAttribute as CFString,    // +9
            kAXTitleUIElementAttribute as CFString // +10
        ]
        walkAttrsFull = ([kAXRoleAttribute as CFString] + base11 + [kAXChildrenAttribute as CFString]) as CFArray
        walkAttrsKnown = (base11 + [kAXChildrenAttribute as CFString]) as CFArray
        walkAttrsKnownVisible = (base11 + [kAXVisibleChildrenAttribute as CFString]) as CFArray
        walkAttrsKnownLeaf = base11 as CFArray

        secureWalkAttrs = [
            kAXRoleAttribute as CFString,
            kAXSubroleAttribute as CFString,
            kAXTitleAttribute as CFString,
            kAXDescriptionAttribute as CFString,
            kAXHelpAttribute as CFString,
            "AXPlaceholderValue" as CFString,
            kAXPositionAttribute as CFString,
            kAXSizeAttribute as CFString,
            kAXChildrenAttribute as CFString
        ] as CFArray

        windowMetaAttrs = [
            kAXTitleAttribute as CFString,
            kAXPositionAttribute as CFString,
            kAXSizeAttribute as CFString,
            kAXDocumentAttribute as CFString
        ] as CFArray

        hitTestAttrs = [
            kAXRoleAttribute as CFString,
            kAXTitleAttribute as CFString,
            kAXDescriptionAttribute as CFString,
            kAXHelpAttribute as CFString,
            kAXValueAttribute as CFString
        ] as CFArray

        selectedTextAttrs = [
            kAXRoleAttribute as CFString,
            kAXSubroleAttribute as CFString,
            kAXTitleAttribute as CFString,
            kAXDescriptionAttribute as CFString,
            kAXSelectedTextAttribute as CFString
        ] as CFArray

        focusedInputAttrs = [
            kAXRoleAttribute as CFString,
            kAXSubroleAttribute as CFString,
            "AXEditableAncestor" as CFString
        ] as CFArray

        roleAndSubroleAttrs = [
            kAXRoleAttribute as CFString,
            kAXSubroleAttribute as CFString
        ] as CFArray

        frameAttrs = [
            kAXPositionAttribute as CFString,
            kAXSizeAttribute as CFString
        ] as CFArray
    }
}

/// Fast (5–30 ms) macOS Accessibility tree inspector & direct AX action executor.
public final class AccessibilityEngine: @unchecked Sendable {
    public static let shared = AccessibilityEngine()

    struct CachedMenuItem: @unchecked Sendable {
        let command: MenuCommand
        fileprivate let element: AXUIElement
        fileprivate let app: pid_t
    }

    /// The menu command that a step means, or why it cannot be chosen.
    enum MenuTarget: Sendable {
        case found(CachedMenuItem)
        case refused(String)
    }

    /// A window or scroll area around a control, linked outwards, so that what shows of the control can be read again.
    final class ScrollBox {
        let element: AXUIElement
        let parent: ScrollBox?
        /// The app whose list this was read for. Its controls can live in a helper process.
        let app: pid_t
        /// What shows of it, inside everything around it.
        let clip: CGRect

        init(_ element: AXUIElement, frame: CGRect?, parent: ScrollBox?, app: pid_t, screen: CGRect) {
            self.element = element
            self.parent = parent
            self.app = app
            clip = PlacePolicy.clip(of: [frame].compactMap { $0 }, screen: parent?.clip ?? screen)
        }
    }

    /// What one walk through an app's controls found.
    private struct Walked {
        var nodes: [AXNodeSnapshot] = []
        var alsoVisible: [AXNodeSnapshot] = []
        var further: [AXNodeSnapshot] = []
        var anchors: [AXNodeSnapshot] = []
        var secureRects: [CGRect] = []
        var cache: [Int: AXUIElement] = [:]
        var snaps: [Int: AXNodeSnapshot] = [:]
        var boxes: [Int: ScrollBox] = [:]
        var webIDs: Set<Int> = []
        var webAnchorIDs: Set<Int> = []
        var popupIDs: Set<Int> = []
        var popups: [OpenPopup] = []
        /// The open menu or list of macOS itself, not one that a page draws.
        var openMenu: AXUIElement?
        var sawWebArea = false
        /// There is more further down than was read.
        var furtherCut = false
        /// Time ran out while the visible part was still being read, and there is little of it.
        var isPartial = false
        var nextId = 1
        var nextAnchorId = -1
        var grid: SheetGrid?
        var visited = 0
        var chromeNodesAdded = 0
        var pressActionChecks = 0
    }

    private struct ConfirmationCardState: Sendable {
        var isVisible: Bool = false
        var cgFrame: CGRect? = nil
    }

    private static let confirmationCardLock = OSAllocatedUnfairLock(initialState: ConfirmationCardState())

    /// Thread-safe hook updated by `StatusPillController` so AX hit-testing / `backgroundPress` / `raiseWindow`
    /// never pierce `pid == getpid()` into windows behind an active confirmation card.
    public nonisolated static var isConfirmationCardVisible: Bool {
        get { confirmationCardLock.withLock { $0.isVisible } }
        set {
            confirmationCardLock.withLock { state in
                state.isVisible = newValue
                if !newValue { state.cgFrame = nil }
            }
        }
    }

    /// Global macOS top-left rect of the active confirmation card (nil when hidden or unmeasured).
    public nonisolated static var activeConfirmationRect: CGRect? {
        get { confirmationCardLock.withLock { $0.isVisible ? $0.cgFrame : nil } }
        set {
            confirmationCardLock.withLock { state in
                state.isVisible = (newValue != nil)
                state.cgFrame = newValue
            }
        }
    }

    /// Atomic update matching `PopoverMetricsState.setPopoverVisible(_:cgFrame:)`.
    public nonisolated static func setConfirmationCardVisible(_ visible: Bool, cgFrame: CGRect? = nil) {
        confirmationCardLock.withLock { state in
            state.isVisible = visible
            state.cgFrame = visible ? cgFrame : nil
        }
    }

    /// Returns `true` when a confirmation card is visible and `point` falls inside it (or its frame is not yet known).
    public nonisolated static func isPointInsideActiveConfirmationCard(_ point: CGPoint, padding: CGFloat = 12) -> Bool {
        confirmationCardLock.withLock { state in
            guard state.isVisible else { return false }
            guard let rect = state.cgFrame else { return true }
            return rect.insetBy(dx: -padding, dy: -padding).contains(point)
        }
    }

    let lock = NSLock()
    var elementCache: [Int: AXUIElement] = [:]
    var snapshotCache: [Int: AXNodeSnapshot] = [:]
    /// The first number of each reading that is kept there.
    private var listStarts: [Int] = []
    private var anchorCache: [AXNodeSnapshot] = []
    private var webElementIDs: Set<Int> = []
    /// The field over the sheet in front that says which cell is chosen.
    var sheetBox: AXUIElement?
    var boxCache: [Int: ScrollBox] = [:]
    /// The list the model saw, as it saw it: the visible controls, and those outside the visible part of the window.
    /// Later looks within the same reply are kept next to it, so its ids stay good.
    private var seenVisible: [AXNodeSnapshot] = []
    private var seenFurther: [AXNodeSnapshot] = []
    private var seenReading: ScreenReading?
    private struct LastLook {
        let snapshot: DesktopContextSnapshot
        let reading: ScreenReading
        let list: AsideList
        let excludedAppNames: Set<String>
        let privacyShieldEnabled: Bool
    }
    private var lastLook: LastLook?
    /// The menus and dialogs that were open when the list was read, and the ids of what is in them.
    var seenPopups: (popups: [OpenPopup], ids: Set<Int>) = ([], [])
    /// The open menu or list of macOS itself, as of the last look, and the ids of what is in it, also from the looks between steps.
    var openMenu: AXUIElement?, openMenuIDs: Set<Int> = []
    var replySteps = ReplySteps()
    /// Where the control was that was last made ready for a press.
    var lastReadyFrame: CGRect?
    /// When a control was last scrolled into view for a press (system uptime).
    var lastScrolledAt: Double = 0
    /// The app and the windows on screen when the list was read.
    var seenScene: (pid: pid_t, appName: String, windows: [BrowserPageAgent.ScreenWindow]) = (0, "", [])
    private var enhancedPIDs: Set<pid_t> = []
    /// The newest reading of an app's menus.
    private var menuBarCache: (pid: pid_t, items: [CachedMenuItem])?

    private static let interactiveRoles: Set<String> = [
        kAXButtonRole as String,
        kAXTextFieldRole as String,
        kAXTextAreaRole as String,
        kAXCheckBoxRole as String,
        "AXSwitch",
        kAXRadioButtonRole as String,
        kAXPopUpButtonRole as String,
        kAXComboBoxRole as String,
        kAXMenuButtonRole as String,
        kAXMenuItemRole as String,
        kAXSliderRole as String,
        "AXDisclosureTriangle",
        "AXIncrementor",
        "AXDateTimeArea",
        "AXDateField",
        "AXTimeField",
        "AXLink",
        "AXTab",
        "AXSearchField",
        "AXCell",
        "AXRow",
        "AXOutlineRow"
    ]

    private static let valueBearingRoles: Set<String> = [
        kAXTextFieldRole as String,
        kAXTextAreaRole as String,
        kAXComboBoxRole as String,
        "AXSearchField",
        kAXCheckBoxRole as String,
        "AXSwitch",
        kAXRadioButtonRole as String,
        kAXSliderRole as String,
        kAXPopUpButtonRole as String,
        "AXTab",
        "AXIncrementor",
        "AXDateTimeArea",
        "AXDateField",
        "AXTimeField"
    ]

    private static let toggleValueRoles: Set<String> = [
        kAXCheckBoxRole as String,
        "AXSwitch",
        kAXRadioButtonRole as String,
        "AXTab"
    ]

    /// The last three are boxes over a web page.
    static let overlayRolesOrSubroles: Set<String> = [
        "AXSheet", "AXDialog", "AXPopover", "AXMenu", "AXSystemDialog", "AXFloatingWindow", "AXApplicationDialog", "AXApplicationAlertDialog", "AXWebDialog"
    ]

    /// An ordinary window calls itself a dialog while it is in the Dock or its app is hidden. Then "minimize" looked as if it
    /// had opened a question.
    private static func isPutAway(_ window: AXUIElement, role: String, subrole: String) -> Bool {
        guard role == kAXWindowRole as String, subrole == kAXDialogSubrole as String else { return false }
        var isMinimized: CFTypeRef?
        if AXUIElementCopyAttributeValue(window, kAXMinimizedAttribute as CFString, &isMinimized) == .success, (isMinimized as? NSNumber)?.boolValue == true { return true }
        var pid: pid_t = 0
        return AXUIElementGetPid(window, &pid) == .success && NSRunningApplication(processIdentifier: pid)?.isHidden == true
    }

    private static let rowOrCellRoles: Set<String> = [
        "AXRow", "AXCell", "AXOutlineRow"
    ]

    /// What an item of a collection view is called in the list.
    private static let itemRole = "Row"

    /// The items of a collection view, as the pages in Preview's side bar, are groups without a name or an action. The files
    /// in a column view, as in the dialogs for opening and saving, are text fields without a name. Both are picked like rows.
    static func roleInList(_ role: String, _ subrole: String, isInSection: Bool, inColumns: Bool = false) -> String {
        if isInSection && role == kAXGroupRole as String || inColumns && role == kAXTextFieldRole as String { return "AX\(itemRole)" }
        return subrole.isEmpty ? role : "\(role)/\(subrole)"
    }

    /// Something with a name that the app says is selected or not, but has no kind for, such as a box on a slide or a slide
    /// beside it. It is picked with a click. What has a kind is not listed for this: every file name in Finder has a picture that
    /// can be selected too, and so has every heading of a web page.
    static func isPicked(role: String, name: String, isSelected: Bool?) -> Bool {
        role == kAXUnknownRole as String && isSelected != nil && name.contains { !$0.isWhitespace }
    }

    private static let wrapperGroupRoles: Set<String> = [
        kAXGroupRole as String, "AXGenericContainer", "AXSection"
    ]

    private static let chromeContainerRoles: Set<String> = [
        "AXToolbar", "AXTabGroup", "AXMenuBar"
    ]

    private static let potentiallyPressableRoles: Set<String> = [
        kAXGroupRole as String,
        kAXStaticTextRole as String,
        kAXImageRole as String
    ]

    private static let nonRecursiveLeafRoles: Set<String> = [
        kAXStaticTextRole as String,
        kAXImageRole as String,
        kAXCheckBoxRole as String,
        "AXSwitch",
        kAXRadioButtonRole as String,
        // Their small boxes mean nothing one by one.
        "AXDateTimeArea",
        "AXDateField",
        "AXTimeField"
    ]

    private static let scrollableContainerRoles: Set<String> = [
        "AXScrollArea", "AXTable", "AXOutline", "AXList"
    ]

    private static let openAndSavePanelBundleID = "com.apple.appkit.xpc.openandsavepanelservice"

    private init() {}

    /// Resolves the active display bounds (global top-left CoreGraphics coordinates) containing `rect`,
    /// falling back to largest intersection, then main display.
    public nonisolated static func displayBounds(containing rect: CGRect) -> CGRect {
        let fallbackMain: () -> CGRect = {
            let main = CGDisplayBounds(CGMainDisplayID())
            return (main.width > 0 && main.height > 0) ? main : CGRect(x: 0, y: 0, width: 1440, height: 900)
        }
        guard rect.width > 0 && rect.height > 0 else { return fallbackMain() }
        var displays = [CGDirectDisplayID](repeating: 0, count: 16)
        var count: UInt32 = 0
        guard CGGetActiveDisplayList(UInt32(displays.count), &displays, &count) == .success, count > 0 else {
            return fallbackMain()
        }
        let center = CGPoint(x: rect.midX, y: rect.midY)
        var bestBounds: CGRect?
        var bestArea: CGFloat = 0
        for i in 0..<Int(count) {
            let b = CGDisplayBounds(displays[i])
            if b.contains(center) {
                return b
            }
            let inter = b.intersection(rect)
            if !inter.isNull {
                let area = inter.width * inter.height
                if area > bestArea {
                    bestArea = area
                    bestBounds = b
                }
            }
        }
        return bestBounds ?? fallbackMain()
    }

    /// Convenience helper returning the focused window frame & title for `pid` (or the frontmost app when `nil`).
    public func focusedWindow(for pid: pid_t? = nil) -> (frame: CGRect, title: String)? {
        let targetPID = pid ?? (NSWorkspace.shared.frontmostApplication?.processIdentifier ?? 0)
        return focusedWindowHint(for: targetPID)
    }

    /// Fast (<1 ms) focused window frame & title hint for display/window selection without walking the AX tree.
    public func focusedWindowHint(for pid: pid_t) -> (frame: CGRect, title: String)? {
        guard pid > 0, isTrusted(prompt: false) else { return nil }
        let appEl = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(appEl, 0.15)
        var winObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(appEl, kAXFocusedWindowAttribute as CFString, &winObj) == .success,
              let winObj else {
            return nil
        }
        let winEl = winObj as! AXUIElement
        AXUIElementSetMessagingTimeout(winEl, 0.15)
        let meta = multiAttrs(winEl, AXStaticAttrs.shared.windowMetaAttrs, count: AXStaticAttrs.shared.windowMetaCount)
        guard let frame = Self.extractFrame(posRaw: meta[1], sizeRaw: meta[2]), frame.width > 0, frame.height > 0 else {
            return nil
        }
        let title = meta[0] as? String ?? ""
        return (frame, title)
    }

    public func isTrusted(prompt: Bool = false) -> Bool {
        let key = "AXTrustedCheckOptionPrompt"
        let opts = [key: prompt] as CFDictionary
        return AXIsProcessTrustedWithOptions(opts)
    }

    public func captureFrontmostSnapshot(
        maxElements: Int = 140,
        maxDepth: Int = 9,
        excludedAppNames: Set<String> = [],
        privacyShieldEnabled: Bool = true,
        keepingSeen: Bool = false,
        wholePage: Bool = false
    ) -> DesktopContextSnapshot {
        if !keepingSeen, maxDepth == 9, let ready = adoptLastLook(maxElements: maxElements, excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled) {
            return ready
        }
        return readFrontmost(
            maxElements: maxElements, maxDepth: maxDepth, excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled,
            keepingSeen: keepingSeen, reach: wholePage ? .wholePage : .near, aside: nil
        )
    }

    /// The look that has just shown the screen at rest (`ScreenRest`) is the one the model gets: reading a third time
    /// would cost as much again. Only right after it, with nothing pressed since.
    private func adoptLastLook(maxElements: Int, excludedAppNames: Set<String>, privacyShieldEnabled: Bool) -> DesktopContextSnapshot? {
        guard let look = lock.withLock({ () -> LastLook? in defer { lastLook = nil }; return lastLook }),
              look.reading.maxElements == maxElements, look.excludedAppNames == excludedAppNames, look.privacyShieldEnabled == privacyShieldEnabled,
              look.reading.isFresh(at: ProcessInfo.processInfo.systemUptime, lastInput: InputClock.lastInputUptime), !look.snapshot.isPartial,
              look.snapshot.pid == NSWorkspace.shared.frontmostApplication?.processIdentifier else { return nil }
        look.list.install()
        lock.withLock { seenReading = look.reading }
        return look.snapshot
    }

    /// The controls behind a list that was read without replacing the one the model saw.
    final class AsideList {
        /// A whole look, which the model gets when nothing happened since (`adoptLastLook`). Other lists serve one step only.
        let mayBecomeTheList: Bool
        var elements: [Int: AXUIElement] = [:]
        var boxes: [Int: ScrollBox] = [:]
        var webIDs: Set<Int> = []
        /// Makes it the list that the model sees.
        var install: () -> Void = {}

        init(mayBecomeTheList: Bool = false) { self.mayBecomeTheList = mayBecomeTheList }
    }

    /// From this limit on a list also names what does not fit in it and what is further down.
    static let namesRestFrom = 80
    /// Controls further down that the model is told about, and how many are looked at to find the nearest.
    static let maxFurther = 30
    /// More than any list has that a person chooses from.
    static let maxEntries = 1_000
    /// How far the part of a page that does not show is read.
    struct Reach {
        let seconds: Double, visited: Int, controls: Int
        /// For a look: what is nearest.
        static let near = Reach(seconds: 0.04, visited: 600, controls: 160)
        /// For a name that was not found there, once.
        static let wholePage = Reach(seconds: 1.0, visited: 20_000, controls: 4_000)
        var isWholePage: Bool { visited > Self.near.visited }
    }
    private static let byNameSeconds = 0.06
    /// Fewer controls than this are little for a window.
    private static let thinList = 30
    private static let moreSeconds = 0.35
    /// How long one look asks an app that is slow to answer, in all. Each question has its own limit, but a look has many of them.
    private static let lookSeconds = 1.5

    func readFrontmost(
        maxElements: Int, maxDepth: Int = 9, excludedAppNames: Set<String>, privacyShieldEnabled: Bool, keepingSeen: Bool = false, reach: Reach = .near,
        aside: AsideList?
    ) -> DesktopContextSnapshot {
        let startedAt = ProcessInfo.processInfo.systemUptime
        let clock = ContinuousClock()
        let start = clock.now
        let mainDisplayBounds = CGDisplayBounds(CGMainDisplayID())
        var screenSize = (mainDisplayBounds.width > 0 && mainDisplayBounds.height > 0)
            ? mainDisplayBounds.size
            : CGSize(width: 1440, height: 900)

        guard let frontApp = NSWorkspace.shared.frontmostApplication else {
            return DesktopContextSnapshot(
                appName: "Unknown",
                bundleID: "",
                pid: 0,
                windowTitle: "",
                windowFrame: .zero,
                screenSize: screenSize,
                elements: [],
                secureFieldRects: [],
                elapsedMs: 0
            )
        }

        let appName = frontApp.localizedName ?? "Unknown"
        let bundleID = frontApp.bundleIdentifier ?? ""
        let pid = frontApp.processIdentifier

        // Privacy Shield: NEVER read window title or AX tree of blocked apps, macOS auth agents, or Jarvis itself
        if (privacyShieldEnabled && PrivacyAppPolicy.isPrivacyBlocked(appName: appName, bundleID: bundleID, userExcludedApps: excludedAppNames))
            || PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bundleID) {
            if aside == nil {
                lock.lock()
                self.elementCache = [:]
                self.snapshotCache = [:]
                self.anchorCache = []
                self.webElementIDs = []
                self.boxCache = [:]
                self.seenVisible = []
                self.seenFurther = []
                self.seenReading = nil
                self.seenScene = (0, "", [])
                self.seenPopups = ([], [])
                self.openMenu = nil
                self.openMenuIDs = []
                self.replySteps = ReplySteps()
                BrowserPageAgent.shared.replace(with: nil)
                lock.unlock()
            }
            return DesktopContextSnapshot(
                appName: appName,
                bundleID: bundleID,
                pid: pid,
                windowTitle: pid == getpid() ? "[Benson's own window. Bring the app you need to the front first]" : "[Privacy Shield: hidden app]",
                windowFrame: .zero,
                screenSize: screenSize,
                elements: [],
                secureFieldRects: [],
                elapsedMs: 0
            )
        }

        guard isTrusted(prompt: false) else {
            return DesktopContextSnapshot(
                appName: appName,
                bundleID: bundleID,
                pid: pid,
                windowTitle: "(Accessibility permission not granted)",
                windowFrame: .zero,
                screenSize: screenSize,
                elements: [],
                secureFieldRects: [],
                elapsedMs: 0
            )
        }

        // With Benson's browser extension connected in this browser, the page lists its own controls (read in
        // parallel with the walk below), so the walk skips the browser's accessibility tree for the page.
        let pendingPage = BrowserPageAgent.shared.beginSnapshot(
            pid: pid, maxElements: maxElements >= Self.namesRestFrom ? ControlList.most : maxElements
        )
        let isChromiumBrowser = Self.looksLikeChromiumBrowser(bundleID: bundleID, appName: appName)

        let appEl = AXUIElementCreateApplication(pid)
        // Strictly bound per-IPC AX timeout (0.25s vs macOS's 6.0s default!) so a heavy loading Chromium/Electron tab
        // like chess.com or YouTube can NEVER freeze perception for 5–10+ seconds!
        AXUIElementSetMessagingTimeout(appEl, 0.25)
        // Enable Chrome/Electron AX tree once per PID instead of repeating IPC on every turn.
        // Skip setting AXEnhancedUserInterface on Chromium browsers when the MV3 browser extension is already
        // covering the tab (avoids Chrome AX tree materialization overhead and the 820 ms double-walk penalty).
        let isElectron = Self.looksLikeElectronApp(bundleID: bundleID, bundleURL: frontApp.bundleURL)
        let alreadyEnhanced = lock.withLock { enhancedPIDs.contains(pid) }
        var didNewlyEnhance = false
        func enableEnhancedAXIfNeeded() {
            if lock.withLock({ enhancedPIDs.contains(pid) }) { return }
            let wasAlreadyTrue = isEnhancedUIEnabled(on: appEl)
                || (isElectron && isBoolAttrTrue(on: appEl, attr: "AXManualAccessibility"))
            var activated = wasAlreadyTrue
            if !wasAlreadyTrue {
                if isElectron {
                    let manualErr = AXUIElementSetAttributeValue(appEl, "AXManualAccessibility" as CFString, kCFBooleanTrue)
                    if manualErr == .success {
                        activated = true
                    } else {
                        let enhancedErr = AXUIElementSetAttributeValue(appEl, "AXEnhancedUserInterface" as CFString, kCFBooleanTrue)
                        activated = (enhancedErr == .success)
                    }
                } else {
                    let enhancedErr = AXUIElementSetAttributeValue(appEl, "AXEnhancedUserInterface" as CFString, kCFBooleanTrue)
                    if enhancedErr == .success {
                        activated = true
                    } else if enhancedErr == .attributeUnsupported {
                        let manualErr = AXUIElementSetAttributeValue(appEl, "AXManualAccessibility" as CFString, kCFBooleanTrue)
                        activated = (manualErr == .success)
                    }
                }
            }
            if activated {
                lock.withLock {
                    if enhancedPIDs.count > 64 { enhancedPIDs.removeAll() }
                    enhancedPIDs.insert(pid)
                }
                didNewlyEnhance = !wasAlreadyTrue
            }
        }
        if !alreadyEnhanced && !(pendingPage != nil && isChromiumBrowser) {
            enableEnhancedAXIfNeeded()
        }

        var windowObj: CFTypeRef?
        let winErr = AXUIElementCopyAttributeValue(appEl, kAXFocusedWindowAttribute as CFString, &windowObj)
        let rootEl: AXUIElement
        let rootKnownRole: String?
        let hasFocusedWindow: Bool
        var windowTitle = ""
        var document: OpenDocument?
        var windowFrame = CGRect(origin: .zero, size: screenSize)

        if winErr == .success, let winEl = Self.asAXElement(windowObj) {
            AXUIElementSetMessagingTimeout(winEl, 0.25)
            rootEl = winEl
            rootKnownRole = nil
            hasFocusedWindow = true
            let meta = multiAttrs(winEl, AXStaticAttrs.shared.windowMetaAttrs, count: AXStaticAttrs.shared.windowMetaCount)
            windowTitle = meta[0] as? String ?? ""
            windowFrame = Self.extractFrame(posRaw: meta[1], sizeRaw: meta[2]) ?? windowFrame
            document = OpenDocument(address: meta[3])
            let resolvedDisplay = Self.displayBounds(containing: windowFrame)
            if resolvedDisplay.width > 0 && resolvedDisplay.height > 0 {
                screenSize = resolvedDisplay.size
            }
        } else {
            rootEl = appEl
            rootKnownRole = kAXApplicationRole as String
            hasFocusedWindow = false
        }

        let desktop = Self.desktopBounds() ?? CGRect(origin: .zero, size: screenSize)
        let rootBox = ScrollBox(rootEl, frame: hasFocusedWindow ? windowFrame : nil, parent: nil, app: pid, screen: desktop)

        // The windows belong to every list that the model may get. Without them a click into the app beside the one in front
        // counts as a click into the one in front, and is refused.
        let windowsThen = keepingSeen || aside?.mayBecomeTheList == false ? [] : windowsOnScreen()
        // Next to the list the model saw, new controls get numbers of their own.
        let firstID = keepingSeen ? (lock.withLock { snapshotCache.keys.lazy.filter { !SheetGrid.isCell($0) }.max() } ?? 0) + 1 : 1
        var got = Walked(nextId: firstID)
        var foundWebContent = false
        let maxPressActionChecks = maxElements <= 30 ? min(30, maxElements) : 110
        let maxChromeNodes = 18
        let maxVisited = max(2500, reach.visited)
        let maxStaticAnchors = 120
        let maxRawDepth = 48
        // Quick looks for one thing (small limits) skip what the model only gets by name.
        let listsRest = maxElements >= Self.namesRestFrom
        let mostRead = listsRest ? max(maxElements, ControlList.most) : maxElements
        var toolIDs: Set<Int> = []
        var walkDeadline = CFAbsoluteTimeGetCurrent() + 0.24
        if reach.isWholePage { walkDeadline += reach.seconds }
        let staticAttrs = AXStaticAttrs.shared
        var skipWebAreas = pendingPage != nil
        var webAreaFrames: [CGRect] = []

        struct WalkItem {
            let el: AXUIElement
            let depth: Int
            let rawDepth: Int
            let inWebArea: Bool
            let inChrome: Bool
            let inOverlay: Bool
            let knownRole: String?
            let box: ScrollBox
            /// Where it is when it lies outside the visible part of the window: only names are wanted from it.
            var further: ControlPlace?
            /// It stands in a section of a collection view.
            var isInSection = false
            /// It stands in a column view.
            var inColumns = false
        }

        func rankForRole(_ role: String) -> Int {
            switch role {
            case "AXSheet", "AXDialog", "AXPopover", "AXMenu", "AXSystemDialog", "AXFloatingWindow":
                return 0
            case "AXWebArea":
                return 1
            case "AXScrollArea", "AXSplitGroup":
                return 2
            case "AXGroup", "AXTabGroup":
                return 3
            case "AXToolbar", "AXMenuBar":
                return 5
            default:
                return 4
            }
        }

        let askUntil = CFAbsoluteTimeGetCurrent() + Self.lookSeconds + (reach.isWholePage ? reach.seconds : 0)
        func mayAsk() -> Bool { CFAbsoluteTimeGetCurrent() < askUntil }

        func childRoleAndRank(_ child: AXUIElement) -> (role: String, rank: Int) {
            let role = mayAsk() ? stringAttr(child, kAXRoleAttribute) ?? "" : ""
            return (role, rankForRole(role))
        }

        func collectOverlayRoots(focusedAppEl: AXUIElement?, focusedAppBundleID: String?) -> [(el: AXUIElement, role: String?)] {
            var overlays: [(el: AXUIElement, role: String?)] = []
            func appendUnique(_ candidate: AXUIElement, role: String?) {
                if CFEqual(candidate, rootEl) { return }
                if overlays.contains(where: { CFEqual($0.el, candidate) }) { return }
                overlays.append((candidate, role))
            }

            // 1. Out-of-process Save/Open panels (`com.apple.appkit.xpc.openAndSavePanelService`)
            if let fApp = focusedAppEl,
               focusedAppBundleID?.lowercased() == Self.openAndSavePanelBundleID {
                AXUIElementSetMessagingTimeout(fApp, 0.12)
                var fWinRef: CFTypeRef?
                if AXUIElementCopyAttributeValue(fApp, kAXFocusedWindowAttribute as CFString, &fWinRef) == .success,
                   let fWin = Self.asAXElement(fWinRef) {
                    AXUIElementSetMessagingTimeout(fWin, 0.15)
                    appendUnique(fWin, role: "AXSheet")
                } else {
                    var fWinsRef: CFTypeRef?
                    if AXUIElementCopyAttributeValue(fApp, kAXWindowsAttribute as CFString, &fWinsRef) == .success,
                       let fWins = fWinsRef as? [AXUIElement] {
                        for w in fWins.prefix(4) {
                            AXUIElementSetMessagingTimeout(w, 0.15)
                            appendUnique(w, role: "AXSheet")
                        }
                    }
                }
            }

            // 2. Attached sheets on the focused window (`"AXSheets"`)
            if hasFocusedWindow {
                var sheetsRef: CFTypeRef?
                if AXUIElementCopyAttributeValue(rootEl, "AXSheets" as CFString, &sheetsRef) == .success,
                   let sheets = sheetsRef as? [AXUIElement] {
                    for s in sheets.prefix(4) {
                        AXUIElementSetMessagingTimeout(s, 0.15)
                        appendUnique(s, role: "AXSheet")
                    }
                }
            }

            // 3. Floating dialogs, popovers, sheets, and open menus belonging to the frontmost app
            var winsRef: CFTypeRef?
            if AXUIElementCopyAttributeValue(appEl, kAXWindowsAttribute as CFString, &winsRef) == .success,
               let wins = winsRef as? [AXUIElement] {
                for w in wins.prefix(8) where mayAsk() {
                    if CFEqual(w, rootEl) { continue }
                    AXUIElementSetMessagingTimeout(w, 0.12)
                    let rs = multiAttrs(w, staticAttrs.roleAndSubroleAttrs, count: staticAttrs.roleAndSubroleCount)
                    let r = rs[0] as? String ?? ""
                    let sr = rs[1] as? String ?? ""
                    if Self.overlayRolesOrSubroles.contains(r) || Self.overlayRolesOrSubroles.contains(sr), !Self.isPutAway(w, role: r, subrole: sr) {
                        appendUnique(w, role: r.isEmpty ? nil : r)
                    }
                }
            }

            var appChildrenRef: CFTypeRef?
            if AXUIElementCopyAttributeValue(appEl, kAXChildrenAttribute as CFString, &appChildrenRef) == .success,
               let appChildren = appChildrenRef as? [AXUIElement] {
                for child in appChildren.prefix(12) where mayAsk() {
                    if CFEqual(child, rootEl) { continue }
                    let r = stringAttr(child, kAXRoleAttribute) ?? ""
                    if r == "AXMenu" || r == "AXPopover" || r == "AXSheet" {
                        AXUIElementSetMessagingTimeout(child, 0.12)
                        appendUnique(child, role: r)
                    }
                }
            }

            return overlays
        }

        var gotMoreTime = false
        func runBFS() {
            // Resolve system-wide focused application once (catches out-of-process Save/Open panels).
            let sysWide = AXUIElementCreateSystemWide()
            AXUIElementSetMessagingTimeout(sysWide, 0.10)
            var focusedAppObj: CFTypeRef?
            var focusedAppEl: AXUIElement? = nil
            var focusedAppBid: String? = nil
            if AXUIElementCopyAttributeValue(sysWide, kAXFocusedApplicationAttribute as CFString, &focusedAppObj) == .success,
               let fApp = Self.asAXElement(focusedAppObj) {
                var fPID: pid_t = 0
                if AXUIElementGetPid(fApp, &fPID) == .success, fPID > 0, fPID != getpid() {
                    let fRunning = NSRunningApplication(processIdentifier: fPID)
                    let fBid = fRunning?.bundleIdentifier ?? ""
                    let fName = fRunning?.localizedName ?? ""
                    let blocked = PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: fBid)
                        || (privacyShieldEnabled && PrivacyAppPolicy.isPrivacyBlocked(appName: fName, bundleID: fBid, userExcludedApps: excludedAppNames))
                    if !blocked {
                        focusedAppEl = fApp
                        focusedAppBid = fBid
                    }
                }
            }

            // Query `kAXFocusedUIElementAttribute` once per snapshot (marking focused node `*focused`
            // and masking deeply nested web password fields whenever Secure Event Input is active).
            let focusSourceApp: AXUIElement = (focusedAppBid?.lowercased() == Self.openAndSavePanelBundleID && focusedAppEl != nil)
                ? focusedAppEl!
                : appEl
            var focusedElObj: CFTypeRef?
            let focusedEl: AXUIElement? = (AXUIElementCopyAttributeValue(focusSourceApp, kAXFocusedUIElementAttribute as CFString, &focusedElObj) == .success)
                ? Self.asAXElement(focusedElObj)
                : nil
            if IsSecureEventInputEnabled(), let fEl = focusedEl,
               let frame = frameAttr(fEl), frame.width >= 4, frame.height >= 4 {
                got.secureRects.append(frame)
            }

            // 6-bucket priority FIFO queues (bounded BFS within each rank):
            // 0 = sheets/dialogs/popovers/menus/Save-Open panels, 1 = AXWebArea, 2 = AXScrollArea/AXSplitGroup,
            // 3 = AXGroup/AXTabGroup, 4 = default, 5 = AXToolbar/AXMenuBar.
            // Then what is outside the visible part, nearest first.
            var buckets: [[WalkItem]] = Array(repeating: [], count: 6)
            var heads: [Int] = Array(repeating: 0, count: 6)
            var furtherQueue = FurtherQueue<WalkItem>()
            // Names of the controls past the limit, and of those further down, may each take a little more time.
            var byNameUntil: CFAbsoluteTime?
            var furtherUntil: CFAbsoluteTime?
            var furtherVisited = 0

            func enqueue(_ item: WalkItem, rank: Int) {
                buckets[min(max(rank, 0), 5)].append(item)
            }

            func dequeue() -> WalkItem? {
                for r in buckets.indices {
                    if heads[r] < buckets[r].count {
                        let item = buckets[r][heads[r]]
                        heads[r] += 1
                        return item
                    }
                }
                return furtherQueue.next()
            }

            for overlay in collectOverlayRoots(focusedAppEl: focusedAppEl, focusedAppBundleID: focusedAppBid) {
                enqueue(
                    WalkItem(
                        el: overlay.el,
                        depth: 0,
                        rawDepth: 0,
                        inWebArea: false,
                        inChrome: false,
                        inOverlay: true,
                        knownRole: overlay.role,
                        box: ScrollBox(overlay.el, frame: nil, parent: nil, app: pid, screen: desktop)
                    ),
                    rank: 0
                )
            }
            enqueue(
                WalkItem(
                    el: rootEl,
                    depth: 0,
                    rawDepth: 0,
                    inWebArea: false,
                    inChrome: false,
                    inOverlay: false,
                    knownRole: rootKnownRole,
                    box: rootBox
                ),
                rank: 2
            )

            while got.visited < maxVisited, let item = dequeue() {
                let now = CFAbsoluteTimeGetCurrent()
                if now >= walkDeadline {
                    guard item.further == nil, got.nodes.count < Self.thinList else { got.furtherCut = true; break }
                    // A short list that is not finished: the app is slow to answer, and most of its window is missing.
                    guard !gotMoreTime else { got.isPartial = true; break }
                    gotMoreTime = true
                    walkDeadline = now + Self.moreSeconds
                }
                if item.further != nil {
                    let until = furtherUntil ?? now + reach.seconds
                    furtherUntil = until
                    furtherVisited += 1
                    if now >= until || furtherVisited > reach.visited || got.further.count >= reach.controls { got.furtherCut = true; break }
                } else if got.nodes.count >= maxElements {
                    let until = byNameUntil ?? now + Self.byNameSeconds
                    byNameUntil = until
                    if now >= until || got.nodes.count >= mostRead {
                        // Enough of what is visible: go on with what is further down.
                        for r in buckets.indices { heads[r] = buckets[r].count }
                        continue
                    }
                }
                let effectiveMaxDepth = (item.inWebArea || item.inOverlay) ? max(maxDepth, 18) : maxDepth
                if item.depth > effectiveMaxDepth || item.rawDepth > maxRawDepth { continue }
                got.visited += 1

                let el = item.el
                let attrs: [Any?]
                let role: String
                let base: Int
                let childrenRaw: Any?
                let fetchedVisibleOnly: Bool
                let skippedChildrenFetch: Bool

                if let cachedRole = item.knownRole {
                    role = cachedRole
                    base = 0
                    if Self.nonRecursiveLeafRoles.contains(cachedRole) {
                        attrs = multiAttrs(el, staticAttrs.walkAttrsKnownLeaf, count: staticAttrs.walkKnownLeafCount)
                        childrenRaw = nil
                        fetchedVisibleOnly = false
                        skippedChildrenFetch = true
                    } else if Self.scrollableContainerRoles.contains(cachedRole) {
                        attrs = multiAttrs(el, staticAttrs.walkAttrsKnownVisible, count: staticAttrs.walkKnownVisibleCount)
                        childrenRaw = attrs[11]
                        fetchedVisibleOnly = true
                        skippedChildrenFetch = false
                    } else {
                        attrs = multiAttrs(el, staticAttrs.walkAttrsKnown, count: staticAttrs.walkKnownCount)
                        childrenRaw = attrs[11]
                        fetchedVisibleOnly = false
                        skippedChildrenFetch = false
                    }
                } else {
                    attrs = multiAttrs(el, staticAttrs.walkAttrsFull, count: staticAttrs.walkFullCount)
                    role = attrs[0] as? String ?? ""
                    base = 1
                    childrenRaw = attrs[12]
                    fetchedVisibleOnly = false
                    skippedChildrenFetch = false
                }

                let subrole = attrs[base + 0] as? String ?? ""
                // While its name is being changed it is a field to write in.
                var effectiveRole = Self.roleInList(role, subrole, isInSection: item.isInSection, inColumns: item.inColumns && focusedEl.map { CFEqual(el, $0) } != true)
                let isItem = effectiveRole == "AX\(Self.itemRole)" && role != effectiveRole

                if skipWebAreas && role == "AXWebArea" {
                    if let area = Self.extractFrame(posRaw: attrs[base + 5], sizeRaw: attrs[base + 6]),
                       area.width >= 1, area.height >= 1 {
                        webAreaFrames.append(area)
                    }
                    foundWebContent = true
                    continue
                }

                // Detect macOS password / secure text fields so Privacy Shield masks them before screenshot upload!
                if subrole == "AXSecureTextField" || role == "AXSecureTextField" {
                    if let frame = Self.extractFrame(posRaw: attrs[base + 5], sizeRaw: attrs[base + 6]),
                       frame.width >= 4, frame.height >= 4 {
                        got.secureRects.append(frame)
                    }
                    continue
                }

                let isOverlayItself = (Self.overlayRolesOrSubroles.contains(role) || Self.overlayRolesOrSubroles.contains(subrole)) && !Self.isPutAway(el, role: role, subrole: subrole)
                let nowInOverlay = item.inOverlay || isOverlayItself
                let nowInWebArea = item.inWebArea || (role == "AXWebArea")
                if role == "AXWebArea" { got.sawWebArea = true }
                let nowInChrome = !nowInWebArea && !nowInOverlay && (item.inChrome || Self.chromeContainerRoles.contains(role))

                let isTextRole = !isItem && (role == (kAXTextFieldRole as String) || role == (kAXTextAreaRole as String) || role == (kAXComboBoxRole as String) || role == "AXSearchField")
                var isInteractive = Self.interactiveRoles.contains(role) || Self.interactiveRoles.contains(subrole)
                var title = Self.firstNonEmptyStrings(attrs[base + 1], attrs[base + 2], attrs[base + 3], attrs[base + 4]) ?? ""
                if isItem {
                    if title.isEmpty { title = item.inColumns ? stringAttr(el, kAXValueAttribute) ?? "" : nameInside(childrenRaw as? [AXUIElement] ?? []) }
                    isInteractive = !title.isEmpty
                }

                // Fall back to `kAXTitleUIElementAttribute` when title/description are empty on interactive/text controls.
                if title.isEmpty && (isInteractive || isTextRole),
                   let titleEl = Self.asAXElement(attrs[base + 10]) {
                    AXUIElementSetMessagingTimeout(titleEl, 0.10)
                    let tVals = multiAttrs(titleEl, staticAttrs.hitTestAttrs, count: staticAttrs.hitTestCount)
                    title = Self.firstNonEmptyStrings(tVals[4], tVals[1], tVals[2], tVals[3]) ?? ""
                }

                var emptyText: AXUIElement?
                if !isInteractive, !isTextRole, Self.isPicked(role: role, name: title, isSelected: Self.extractBool(attrs[base + 8])) {
                    isInteractive = true
                    emptyText = self.emptyText(in: childrenRaw as? [AXUIElement] ?? [])
                    effectiveRole = emptyText == nil ? "AX\(Self.itemRole)" : kAXTextAreaRole as String
                }

                let frame = Self.extractFrame(posRaw: attrs[base + 5], sizeRaw: attrs[base + 6])
                if isOverlayItself, let frame, frame.width >= 4, frame.height >= 4 {
                    got.popups.append(OpenPopup(name: title, frame: frame))
                    if role == (kAXMenuRole as String), !nowInWebArea, got.openMenu == nil { got.openMenu = el }
                }
                let isMenuEntry = nowInOverlay && !nowInWebArea && role == (kAXMenuItemRole as String)
                let box: ScrollBox = {
                    // A sheet, dialog, popover or menu is a window of its own: it may reach past the one it belongs to.
                    if (isOverlayItself || role == (kAXWindowRole as String)) && !nowInWebArea && !CFEqual(el, rootEl) {
                        return ScrollBox(el, frame: frame, parent: nil, app: pid, screen: desktop)
                    }
                    guard role == "AXScrollArea" || role == "AXWebArea" else { return item.box }
                    return ScrollBox(el, frame: frame, parent: item.box, app: pid, screen: desktop)
                }()
                let shownPart: CGRect? = {
                    guard let frame, frame.width >= 4, frame.height >= 4, !isMenuEntry || !PlacePolicy.isUnderArrow(frame, in: item.box.clip) else { return nil }
                    return PlacePolicy.visiblePart(of: frame, in: item.box.clip)
                }()
                let isVisibleNonZero = shownPart != nil
                // Something with a size that does not show.
                let hiddenPlace: ControlPlace? = {
                    guard shownPart == nil, let frame, frame.width >= 4 else { return nil }
                    if frame.height >= 4 { return PlacePolicy.place(of: frame, in: item.box.clip) }
                    return nowInWebArea ? PlacePolicy.squeezed(frame, in: item.box.clip) : nil
                }()
                let isFurther = hiddenPlace != nil
                let isEntry = isFurther && isMenuEntry

                // Aggregate direct child AXStaticText for unlabeled interactive controls (e.g., Electron/SwiftUI
                // buttons whose text lives on a child AXStaticText node rather than kAXTitleAttribute).
                if isInteractive && title.isEmpty && isFurther && Self.rowOrCellRoles.contains(role) {
                    title = nameInside(childrenRaw as? [AXUIElement] ?? [])
                } else if isInteractive && title.isEmpty && !skippedChildrenFetch {
                    if let kids = childrenRaw as? [AXUIElement], !kids.isEmpty {
                        var childTexts: [String] = []
                        for child in kids.prefix(6) {
                            AXUIElementSetMessagingTimeout(child, 0.06)
                            let cAttrs = multiAttrs(child, staticAttrs.hitTestAttrs, count: staticAttrs.hitTestCount)
                            if let txt = Self.firstNonEmptyStrings(cAttrs[1], cAttrs[4], cAttrs[2], cAttrs[3]), !txt.isEmpty {
                                childTexts.append(txt)
                                if childTexts.count >= 2 { break }
                            }
                        }
                        if !childTexts.isEmpty {
                            title = childTexts.joined(separator: " ").trimmingCharacters(in: .whitespacesAndNewlines)
                        }
                    }
                }

                // Index visible non-interactive headings, static text, and row labels separately outside the
                // interactive element cap so `press {label: "Edit", near: "Billing address"}` finds its anchor!
                if !isInteractive && !isTextRole && isVisibleNonZero,
                   let frame = shownPart,
                   got.anchors.count < maxStaticAnchors,
                   (role == (kAXStaticTextRole as String) || role == "AXHeading" || subrole == "AXHeading") {
                    var anchorText = title
                    if anchorText.isEmpty && role == (kAXStaticTextRole as String) {
                        anchorText = stringAttr(el, kAXValueAttribute)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
                    }
                    if anchorText.count >= 2 && anchorText.count <= 140 {
                        got.anchors.append(AXNodeSnapshot(
                            id: got.nextAnchorId,
                            role: role.replacingOccurrences(of: "AX", with: ""),
                            title: anchorText,
                            value: nil,
                            x: Int(frame.origin.x),
                            y: Int(frame.origin.y),
                            w: Int(frame.width),
                            h: Int(frame.height)
                        ))
                        if nowInWebArea { got.webAnchorIDs.insert(got.nextAnchorId) }
                        got.nextAnchorId -= 1
                    }
                }

                // Defer `AXUIElementCopyActionNames` IPC strictly to plausible pressable candidates
                // (reasonable click-target size and already carrying a title or static text value).
                if !isInteractive && !isTextRole,
                   isVisibleNonZero,
                   Self.potentiallyPressableRoles.contains(role),
                   let frame, frame.width >= 12, frame.width <= 700, frame.height >= 12, frame.height <= 180,
                   got.pressActionChecks < maxPressActionChecks {
                    if !title.isEmpty || (role == (kAXStaticTextRole as String) && frame.height <= 64) {
                        got.pressActionChecks += 1
                        if supportsPressAction(el) {
                            if title.isEmpty && role == (kAXStaticTextRole as String) {
                                title = stringAttr(el, kAXValueAttribute)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
                            }
                            if !title.isEmpty {
                                isInteractive = true
                            }
                        }
                    }
                }

                if isInteractive || isTextRole {
                    let isSensitiveInput = (role == (kAXTextFieldRole as String) || role == (kAXTextAreaRole as String)) && SensitiveFields.suggests(title)

                    if isSensitiveInput, let frame, frame.width >= 4, frame.height >= 4 {
                        got.secureRects.append(frame)
                    }

                    let isChromeLeaf = nowInChrome || role == "AXTab" || subrole == "AXTabButton"
                    let isTool = isChromeLeaf && got.chromeNodesAdded >= maxChromeNodes

                    if isInteractive && listsRest && isFurther {
                        if !title.isEmpty, let frame = isEntry ? item.box.clip : frame, got.further.count < (isEntry ? Self.maxEntries : reach.controls) {
                            let id = got.nextId
                            got.nextId += 1
                            var snap = AXNodeSnapshot(
                                id: id,
                                role: effectiveRole.replacingOccurrences(of: "AX", with: ""),
                                title: title,
                                value: nil,
                                // A Chromium browser gives what is further down no height at all on a Retina screen.
                                x: Int(frame.origin.x), y: Int(frame.origin.y), w: Int(frame.width), h: max(1, Int(frame.height)),
                                isEnabled: Self.extractBool(attrs[base + 7]),
                                isSelected: Self.extractBool(attrs[base + 8]),
                                isExpanded: Self.extractBool(attrs[base + 9])
                            )
                            snap.isOutOfView = isEntry
                            got.further.append(snap)
                            got.cache[id] = el
                            got.snaps[id] = snap
                            got.boxes[id] = item.box
                            if nowInWebArea { got.webIDs.insert(id) }
                        }
                    } else if isInteractive, got.nodes.count < mostRead, listsRest || !isTool, let frame = shownPart {
                        let wantsValue = !isSensitiveInput && !isItem && (Self.valueBearingRoles.contains(role) || Self.valueBearingRoles.contains(subrole))
                        var valStr: String? = wantsValue ? formattedValueAttr(el, role: role) : nil
                        if FieldHint.isEmpty(number: valStr, shown: attrs[base + 4] as? String) { valStr = nil }
                        let trimmedVal = valStr?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
                        let isEmptyRowOrCell = Self.rowOrCellRoles.contains(role) && title.isEmpty && trimmedVal.isEmpty

                        if !isEmptyRowOrCell && (!title.isEmpty || !trimmedVal.isEmpty || role == (kAXTextFieldRole as String) || role == (kAXTextAreaRole as String)) {
                            let isFocused = focusedEl.map { focused in CFEqual(el, focused) || emptyText.map { CFEqual($0, focused) } == true } ?? false
                            let isEnabled = Self.extractBool(attrs[base + 7])
                            let isSelected = Self.extractBool(attrs[base + 8])
                            let isExpanded = Self.extractBool(attrs[base + 9])

                            let id = got.nextId
                            got.nextId += 1
                            var snap = AXNodeSnapshot(
                                id: id,
                                role: effectiveRole.replacingOccurrences(of: "AX", with: ""),
                                title: title.isEmpty ? "(unlabeled)" : title,
                                value: valStr,
                                x: Int(frame.origin.x),
                                y: Int(frame.origin.y),
                                w: Int(frame.width),
                                h: Int(frame.height),
                                isFocused: isFocused,
                                isEnabled: isEnabled,
                                isSelected: isSelected,
                                isExpanded: isExpanded
                            )
                            if wantsValue, trimmedVal.isEmpty { snap.hint = FieldHint.of(attrs[base + 4] as? String, name: title) }
                            got.nodes.append(snap)
                            got.cache[id] = el
                            got.snaps[id] = snap
                            got.boxes[id] = item.box
                            if nowInOverlay { got.popupIDs.insert(id) }
                            if nowInWebArea {
                                got.webIDs.insert(id)
                                foundWebContent = true
                            }
                            if isTool { toolIDs.insert(id) }
                            if isChromeLeaf { got.chromeNodesAdded += 1 }
                        }
                    }
                }

                // Skip recursion into leaf roles, capped toolbar chrome, and off-screen container subtrees.
                if skippedChildrenFetch || Self.nonRecursiveLeafRoles.contains(role) {
                    continue
                }
                if role == "AXToolbar" && got.chromeNodesAdded >= maxChromeNodes && !listsRest {
                    continue
                }
                var branchPlace = item.further ?? (listsRest ? hiddenPlace : nil)
                if item.rawDepth > 0,
                   let frame, frame.width >= 8, frame.height >= 8,
                   !item.box.clip.intersects(frame),
                   (Self.wrapperGroupRoles.contains(role) || Self.scrollableContainerRoles.contains(role) || role == "AXWebArea") {
                    guard listsRest else { continue }
                    branchPlace = branchPlace ?? PlacePolicy.place(of: frame, in: item.box.clip)
                }

                // Unlabeled non-interactive AXGroup wrappers do not consume effective depth (bounded by `maxRawDepth`).
                let isUnlabeledWrapper = Self.wrapperGroupRoles.contains(role)
                    && !isInteractive
                    && !isTextRole
                    && title.isEmpty
                let nextDepth = isUnlabeledWrapper ? item.depth : (item.depth + 1)
                let nextRawDepth = item.rawDepth + 1
                let childEffectiveMaxDepth = (nowInWebArea || nowInOverlay) ? max(maxDepth, 18) : maxDepth
                if nextDepth > childEffectiveMaxDepth || nextRawDepth > maxRawDepth {
                    continue
                }

                let children = childrenForWalk(el, role: role, rawChildren: childrenRaw, fetchedVisibleOnly: fetchedVisibleOnly)
                guard !children.isEmpty else { continue }
                // Chrome puts every option of a list into the button that opens it, all at the place of that button.
                if nowInWebArea, role == (kAXPopUpButtonRole as String), let frame, let inside = frameAttr(children[0]), frame.insetBy(dx: -1, dy: -1).contains(inside),
                   [kAXMenuRole as String, kAXMenuItemRole as String].contains(stringAttr(children[0], kAXRoleAttribute) ?? "") { continue }
                let isSection = subrole == "AXSectionList", inColumns = !nowInWebArea && (item.inColumns || role == kAXBrowserRole as String)
                if !nowInWebArea, got.grid == nil, branchPlace == nil, let sheet = readSheet(children, name: title, frame: frame, clip: box.clip) {
                    got.grid = sheet.grid
                    for (at, node) in sheet.grid.cells {
                        let id = SheetGrid.id(of: at)
                        (got.cache[id], got.snaps[id], got.boxes[id]) = (sheet.elements[id], node, box)
                    }
                    continue
                }
                if listsRest, item.further == nil, Self.scrollableContainerRoles.contains(role) {
                    let rows = rowsAround(children, in: el, role: role, limit: Self.maxFurther)
                    for (some, place) in [(rows.before, ControlPlace.above), (rows.after, .below)] {
                        furtherQueue.add(some.map {
                            WalkItem(el: $0, depth: nextDepth, rawDepth: nextRawDepth, inWebArea: nowInWebArea, inChrome: false, inOverlay: nowInOverlay, knownRole: nil, box: box, further: place, isInSection: isSection, inColumns: inColumns)
                        }, place)
                    }
                }
                if let branchPlace {
                    furtherQueue.add(children.map {
                        WalkItem(el: $0, depth: nextDepth, rawDepth: nextRawDepth, inWebArea: nowInWebArea, inChrome: nowInChrome, inOverlay: nowInOverlay, knownRole: nil, box: box, further: branchPlace, isInSection: isSection, inColumns: inColumns)
                    }, branchPlace)
                    continue
                }

                if nowInOverlay {
                    for child in children {
                        enqueue(WalkItem(el: child, depth: nextDepth, rawDepth: nextRawDepth, inWebArea: nowInWebArea, inChrome: false, inOverlay: true, knownRole: nil, box: box, isInSection: isSection, inColumns: inColumns), rank: 0)
                    }
                } else if !nowInWebArea && !nowInChrome && item.depth <= 5 && children.count <= 48 {
                    for child in children {
                        let (cRole, cRank) = childRoleAndRank(child)
                        enqueue(
                            WalkItem(
                                el: child,
                                depth: nextDepth,
                                rawDepth: nextRawDepth,
                                inWebArea: false,
                                inChrome: false,
                                inOverlay: cRank == 0,
                                knownRole: cRole.isEmpty ? nil : cRole,
                                box: box,
                                isInSection: isSection,
                                inColumns: inColumns
                            ),
                            rank: cRank
                        )
                    }
                } else if nowInWebArea {
                    for child in children {
                        enqueue(WalkItem(el: child, depth: nextDepth, rawDepth: nextRawDepth, inWebArea: true, inChrome: false, inOverlay: false, knownRole: nil, box: box, isInSection: isSection, inColumns: inColumns), rank: 1)
                    }
                } else {
                    let targetRank = nowInChrome ? 5 : 4
                    for child in children {
                        enqueue(WalkItem(el: child, depth: nextDepth, rawDepth: nextRawDepth, inWebArea: false, inChrome: nowInChrome, inOverlay: false, knownRole: nil, box: box, isInSection: isSection, inColumns: inColumns), rank: targetRank)
                    }
                }
            }
        }

        runBFS()

        // Newly enhanced Chromium/Electron PIDs can take 40–180 ms to materialize their AXWebArea subtree after
        // enabling accessibility; poll briefly (up to ~160 ms in 40 ms steps) whenever `!foundWebContent` and
        // NOT skipping web areas for the browser extension.
        if didNewlyEnhance && !foundWebContent && !skipWebAreas {
            let pollDeadline = CFAbsoluteTimeGetCurrent() + 0.16
            var best = got
            while !foundWebContent && CFAbsoluteTimeGetCurrent() < pollDeadline {
                usleep(40_000)
                got = Walked(nextId: firstID)
                walkDeadline = CFAbsoluteTimeGetCurrent() + 0.22
                runBFS()
                if foundWebContent || got.nodes.count >= best.nodes.count { best = got }
            }
            got = best
        }

        var mergedPage: BrowserPageAgent.MergedPage?
        var webMCPTools: [WebMCPTool] = []
        if let pendingPage {
            mergedPage = BrowserPageAgent.shared.finishSnapshot(
                pendingPage,
                windowFrame: hasFocusedWindow ? windowFrame : .zero,
                webAreas: webAreaFrames,
                firstID: got.nextId,
                reuseFrom: keepingSeen ? 1 : got.nextId
            )
            if let page = mergedPage {
                let room = max(0, mostRead - got.nodes.count)
                got.nodes.append(contentsOf: page.nodes.prefix(room))
                got.alsoVisible.append(contentsOf: page.nodes.dropFirst(room))
                got.anchors.append(contentsOf: page.anchors)
                got.secureRects.append(contentsOf: page.secureRects)
                webMCPTools = page.webMCPTools
                for node in page.nodes { got.snaps[node.id] = node }
            } else if !webAreaFrames.isEmpty {
                // The page did not answer in time or refused: enable Chrome AX now if needed and read the browser's tree.
                if isChromiumBrowser {
                    enableEnhancedAXIfNeeded()
                }
                got = Walked(nextId: firstID)
                walkDeadline = CFAbsoluteTimeGetCurrent() + 0.22
                skipWebAreas = false
                runBFS()
            }
        }

        // One list, so that what a page says of its controls is judged by all of them.
        var all = got.nodes + got.alsoVisible + got.further
        TargetResolver.leaveOutEmptyStates(&all, inPage: got.webIDs)
        (got.nodes, got.alsoVisible, got.further) = (Array(all.prefix(got.nodes.count)), Array(all.dropFirst(got.nodes.count).prefix(got.alsoVisible.count)), Array(all.suffix(got.further.count)))
        for node in all where got.snaps[node.id] != nil { got.snaps[node.id] = node }

        // A field without a name is called what a person would call it, and what that name says is private stays private.
        for i in got.nodes.indices where got.cache[got.nodes[i].id] != nil && LabelBeside.isNameless(got.nodes[i]) {
            var field = got.nodes[i]
            guard let name = LabelBeside.name(of: field, controls: got.nodes, texts: got.anchors) else { continue }
            field.title = name
            field.hint = FieldHint.of(field.hint, name: name)
            if TargetResolver.isTextField(role: field.role), SensitiveFields.suggests(name) {
                (field.value, field.hint) = (nil, nil)
                got.secureRects.append(field.frame)
            }
            got.nodes[i] = field
            got.snaps[field.id] = field
        }

        let grid = got.grid?.chosen(by: got.nodes + got.alsoVisible)
        let box = grid?.nameBox(in: got.nodes + got.alsoVisible).flatMap { got.cache[$0.id] }
        let inFull = Set(ControlList.fit(got.nodes, maxElements) {
            ControlList.rank($0, inPopup: got.popupIDs.contains($0.id), isTool: toolIDs.contains($0.id))
        }.map(\.id))
        got.alsoVisible = got.nodes.filter { !inFull.contains($0.id) && $0.title != "(unlabeled)" } + got.alsoVisible
        got.nodes.removeAll { !inFull.contains($0.id) }

        let entries = got.further.filter { $0.isOutOfView && $0.isEnabled != false }
        let further = entries.isEmpty ? PlacePolicy.nearest(got.further, view: rootBox.clip, limit: reach.controls) : entries
        let listed = Set(further.map(\.id))
        for node in got.further where !listed.contains(node.id) {
            got.cache[node.id] = nil
            got.snaps[node.id] = nil
            got.boxes[node.id] = nil
        }

        let install = { [self] in
            lock.lock()
            if keepingSeen {
                elementCache.merge(got.cache) { $1 }
                boxCache.merge(got.boxes) { $1 }
                webElementIDs.formUnion(got.webIDs)
                snapshotCache.merge(got.snaps) { $1 }
                listStarts.append(firstID)
                openMenu = got.openMenu
                openMenuIDs.formUnion(got.popupIDs)
            } else {
                elementCache = got.cache
                snapshotCache = got.snaps
                listStarts = [firstID]
                anchorCache = got.anchors
                webElementIDs = got.webIDs
                boxCache = got.boxes
                seenVisible = got.nodes + got.alsoVisible
                seenFurther = further
                seenScene = (pid, appName, windowsThen)
                seenPopups = (got.popups, got.popupIDs)
                openMenu = got.openMenu
                openMenuIDs = got.popupIDs
                replySteps = ReplySteps()
            }
            sheetBox = box
            BrowserPageAgent.shared.replace(with: mergedPage)
            lock.unlock()
        }
        if let aside {
            aside.elements = got.cache
            aside.boxes = got.boxes
            aside.webIDs = got.webIDs
            aside.install = install
        } else {
            install()
        }

        let elapsed = start.duration(to: clock.now)
        let ms = Int(Double(elapsed.components.seconds) * 1000.0 + Double(elapsed.components.attoseconds) / 1e15)

        let snapshot = DesktopContextSnapshot(
            appName: appName,
            bundleID: bundleID,
            pid: pid,
            windowTitle: windowTitle,
            windowFrame: windowFrame,
            screenSize: screenSize,
            elements: got.nodes,
            secureFieldRects: got.secureRects + SensitiveSiteGuard.shared.partsToPaintOver(),
            elapsedMs: ms,
            staticAnchors: got.anchors,
            webMCPTools: webMCPTools,
            fromBrowserExtension: mergedPage != nil,
            alsoVisible: got.alsoVisible,
            further: further,
            hasPage: got.sawWebArea || !webAreaFrames.isEmpty,
            pageIDs: got.webIDs.union(got.webAnchorIDs).union(mergedPage.map { Set(($0.nodes + $0.anchors).map(\.id)) } ?? []),
            popupIDs: got.popupIDs,
            popups: got.popups,
            isPartial: got.isPartial || !mayAsk(),
            furtherCut: got.furtherCut,
            document: document,
            grid: grid
        )
        if aside == nil, !keepingSeen {
            let reading = ScreenReading(
                digest: ScreenDigest(snapshot), startedAt: startedAt, finishedAt: ProcessInfo.processInfo.systemUptime, maxElements: maxElements
            )
            lock.withLock { seenReading = reading }
        }
        return snapshot
    }

    /// A look for comparing with another one. The list the model saw stays as it is.
    public func readScreen(maxElements: Int, excludedAppNames: Set<String> = [], privacyShieldEnabled: Bool = true) -> ScreenReading {
        lookAside(maxElements: maxElements, excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled).reading
    }

    /// The same with everything that was read. What is in it cannot be pressed by its number, unless it becomes the list of
    /// the model right after (`adoptLastLook`).
    func lookAside(maxElements: Int, excludedAppNames: Set<String> = [], privacyShieldEnabled: Bool = true) -> (reading: ScreenReading, snapshot: DesktopContextSnapshot) {
        let startedAt = ProcessInfo.processInfo.systemUptime
        let list = AsideList(mayBecomeTheList: true)
        let snapshot = readFrontmost(
            maxElements: maxElements, excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled, aside: list
        )
        let reading = ScreenReading(
            digest: ScreenDigest(snapshot), startedAt: startedAt, finishedAt: ProcessInfo.processInfo.systemUptime, maxElements: maxElements
        )
        let look = LastLook(snapshot: snapshot, reading: reading, list: list, excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled)
        lock.withLock { lastLook = look }
        return (reading, snapshot)
    }

    /// When a control was last scrolled into view for a press (system uptime).
    func lastScroll() -> Double { lock.withLock { lastScrolledAt } }

    /// Control `id` is part of a web page.
    func isInPage(id: Int) -> Bool { lock.withLock { webElementIDs.contains(id) } }

    /// What one reading listed together with control `id`. To be called with the lock held.
    func listed(with id: Int) -> [AXNodeSnapshot] {
        let first = listStarts.last { $0 <= id } ?? 0, next = listStarts.first { $0 > id } ?? .max
        return snapshotCache.filter { $0.key >= first && $0.key < next }.map(\.value)
    }

    /// The look the model's list came from.
    public func lastSeenReading() -> ScreenReading? { lock.withLock { seenReading } }

    /// Where the text field with the focus is, when one has it.
    func focusedTextFrame(pid: pid_t) -> CGRect? {
        guard pid > 0, isTrusted(prompt: false) else { return nil }
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.05)
        var focusedObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXFocusedUIElementAttribute as CFString, &focusedObj) == .success,
              let focused = Self.asAXElement(focusedObj) else { return nil }
        AXUIElementSetMessagingTimeout(focused, 0.05)
        let role = stringAttr(focused, kAXRoleAttribute) ?? ""
        guard [kAXTextFieldRole, kAXTextAreaRole, kAXComboBoxRole, "AXSearchField"].contains(role) else { return nil }
        return frameAttr(focused)
    }

    /// Read-only lookup of focused-app secure/password field bounding rects without modifying
    /// `elementCache` or `snapshotCache` (safe for screenshots/probes while AX element IDs are in use).
    public func captureSecureFieldRects(
        excludedAppNames: Set<String> = [],
        privacyShieldEnabled: Bool = true
    ) -> [CGRect] {
        guard isTrusted(prompt: false), let front = NSWorkspace.shared.frontmostApplication else { return [] }
        let appName = front.localizedName ?? ""
        let bundleID = front.bundleIdentifier ?? ""
        if PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bundleID)
            || (privacyShieldEnabled && PrivacyAppPolicy.isPrivacyBlocked(appName: appName, bundleID: bundleID, userExcludedApps: excludedAppNames)) {
            return []
        }

        let appEl = AXUIElementCreateApplication(front.processIdentifier)
        AXUIElementSetMessagingTimeout(appEl, 0.18)
        var winObj: CFTypeRef?
        let rootEl: AXUIElement
        if AXUIElementCopyAttributeValue(appEl, kAXFocusedWindowAttribute as CFString, &winObj) == .success,
           let winObj {
            let winEl = winObj as! AXUIElement
            AXUIElementSetMessagingTimeout(winEl, 0.18)
            rootEl = winEl
        } else {
            rootEl = appEl
        }

        var rects: [CGRect] = []
        if let focused = focusedSecureFieldRect(in: appEl) {
            rects.append(focused)
        }

        let staticAttrs = AXStaticAttrs.shared
        var visited = 0
        let maxVisited = 500
        let deadline = CFAbsoluteTimeGetCurrent() + 0.15

        func walk(_ el: AXUIElement, depth: Int, inWebArea: Bool) {
            let effectiveMaxDepth = inWebArea ? 18 : 9
            if depth > effectiveMaxDepth || visited >= maxVisited { return }
            if (visited & 7) == 0 && CFAbsoluteTimeGetCurrent() >= deadline { return }
            visited += 1

            let attrs = multiAttrs(el, staticAttrs.secureWalkAttrs, count: staticAttrs.secureWalkCount)
            let role = attrs[0] as? String ?? ""
            let subrole = attrs[1] as? String ?? ""

            if subrole == "AXSecureTextField" || role == "AXSecureTextField" {
                if let frame = Self.extractFrame(posRaw: attrs[6], sizeRaw: attrs[7]), frame.width >= 4, frame.height >= 4 {
                    rects.append(frame)
                }
                return
            }

            if role == (kAXTextFieldRole as String) || role == (kAXTextAreaRole as String) {
                if SensitiveFields.suggests(Self.firstNonEmptyStrings(attrs[2], attrs[3], attrs[4], attrs[5]) ?? ""),
                   let frame = Self.extractFrame(posRaw: attrs[6], sizeRaw: attrs[7]),
                   frame.width >= 4, frame.height >= 4 {
                    rects.append(frame)
                }
            }

            if Self.nonRecursiveLeafRoles.contains(role) { return }
            let nowInWebArea = inWebArea || (role == "AXWebArea")
            for child in childrenForWalk(el, role: role, rawChildren: attrs[8], fetchedVisibleOnly: false) {
                if visited >= maxVisited || CFAbsoluteTimeGetCurrent() >= deadline { break }
                walk(child, depth: depth + 1, inWebArea: nowInWebArea)
            }
        }

        walk(rootEl, depth: 0, inWebArea: false)
        return rects + SensitiveSiteGuard.shared.partsToPaintOver()
    }

    /// Every visible control of the list the model was shown this turn, in id order.
    public func cachedNodes() -> [AXNodeSnapshot] {
        lock.withLock { seenVisible.sorted { $0.id < $1.id } }
    }

    /// The controls of that list that were outside the visible part of the window, the nearest below first.
    public func cachedFurther() -> [AXNodeSnapshot] {
        lock.withLock { seenFurther }
    }

    /// Non-interactive headings / static text anchors from the most recent snapshot for `TargetResolver(near:)`.
    public func cachedAnchors() -> [AXNodeSnapshot] {
        lock.withLock { anchorCache }
    }

    /// What the app, or the page, itself knows the controls of the last list by.
    func keys(of controls: [AXNodeSnapshot]) -> [Int: AnyHashable] {
        let elements = lock.withLock { elementCache }
        return controls.reduce(into: [:]) { keys, control in
            if let page = BrowserPageAgent.shared.key(id: control.id) { keys[control.id] = page } else if let element = elements[control.id] { keys[control.id] = AnyHashable(element) }
        }
    }

    /// Return the cached OS-level AX snapshot for `id` so SafetyGate checks real element titles, not LLM claims.
    public func cachedNode(id: Int) -> AXNodeSnapshot? {
        lock.withLock { snapshotCache[id] }
    }

    /// The current value of a cached element ("on"/"off" for switches and checkboxes), read live.
    public func liveValue(id: Int) -> String? {
        if case .some(let pageValue) = BrowserPageAgent.shared.liveValue(id: id) { return pageValue }
        lock.lock()
        let el = elementCache[id]
        let role = snapshotCache[id]?.role ?? ""
        lock.unlock()
        guard let el else { return nil }
        AXUIElementSetMessagingTimeout(el, 0.15)
        return formattedValueAttr(el, role: role)
    }

    /// Whether the page in the front window of `pid` has finished loading, from its accessibility web area
    /// (`AXLoaded`, `AXLoadingProgress`, exposed by Safari and Chromium browsers). nil when no web area is found.
    public func webAreaLoadState(pid: pid_t) -> (loaded: Bool?, progress: Double?)? {
        guard pid > 0, isTrusted(prompt: false) else { return nil }
        let appEl = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(appEl, 0.15)
        var winObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(appEl, kAXFocusedWindowAttribute as CFString, &winObj) == .success,
              let winObj else { return nil }
        var queue: [(AXUIElement, Int)] = [(winObj as! AXUIElement, 0)]
        var visited = 0
        while !queue.isEmpty, visited < 400 {
            let (el, depth) = queue.removeFirst()
            visited += 1
            AXUIElementSetMessagingTimeout(el, 0.1)
            var roleObj: CFTypeRef?
            AXUIElementCopyAttributeValue(el, kAXRoleAttribute as CFString, &roleObj)
            if (roleObj as? String) == "AXWebArea" {
                var loadedObj: CFTypeRef?
                var progressObj: CFTypeRef?
                AXUIElementCopyAttributeValue(el, "AXLoaded" as CFString, &loadedObj)
                AXUIElementCopyAttributeValue(el, "AXLoadingProgress" as CFString, &progressObj)
                let progress = (progressObj as? NSNumber)?.doubleValue
                return (Self.extractBool(loadedObj), progress)
            }
            guard depth < 14 else { continue }
            var kids: CFTypeRef?
            if AXUIElementCopyAttributeValue(el, kAXChildrenAttribute as CFString, &kids) == .success,
               let arr = kids as? [AXUIElement] {
                for child in arr.prefix(40) { queue.append((child, depth + 1)) }
            }
        }
        return nil
    }

    /// Where the links of the last snapshot lead, by element id. Asks the app once per link, for at most `budgetMs`, so
    /// it is only for a name that nothing on screen spells out. Addresses of bank and hidden sites are left out.
    public func linkAddresses(of ids: [Int]? = nil, budgetMs: Int = 150) -> [Int: String] {
        guard isTrusted(prompt: false) else { return [:] }
        let links: [(Int, AXUIElement)] = lock.withLock {
            (ids.map { $0.compactMap { snapshotCache[$0] } } ?? Array(snapshotCache.values)).filter { Self.normalizedRole($0.role) == "link" }
                .sorted { $0.id < $1.id }
                .compactMap { node in elementCache[node.id].map { (node.id, $0) } }
        }
        let end = ProcessInfo.processInfo.systemUptime + Double(budgetMs) / 1000
        var out: [Int: String] = [:]
        for (id, element) in links {
            guard ProcessInfo.processInfo.systemUptime < end else { break }
            AXUIElementSetMessagingTimeout(element, 0.05)
            var value: CFTypeRef?
            guard AXUIElementCopyAttributeValue(element, kAXURLAttribute as CFString, &value) == .success else { continue }
            let address = (value as? URL)?.absoluteString ?? (value as? String) ?? ""
            guard address.lowercased().hasPrefix("http"), address.count < 600, !SensitiveSiteGuard.shared.isHiddenSite(url: address) else { continue }
            out[id] = address
        }
        return out
    }

    /// The address of the page in the front window of browser `pid`, for `SensitiveSiteGuard`: the window's
    /// `AXDocument`, else the `AXURL` of its first web area. A Chromium browser whose page tree is not on yet gets it
    /// turned on (as the next snapshot would) and a short wait for the page to appear. nil when accessibility is
    /// off or the browser does not say. Reads only the address, never the page.
    public func focusedPageURL(pid: pid_t) -> String? {
        guard pid > 0, isTrusted(prompt: false) else { return nil }
        let appEl = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(appEl, 0.15)
        let alreadyEnhanced = lock.withLock { enhancedPIDs.contains(pid) }
        var waitForTree = false
        if !alreadyEnhanced, !isEnhancedUIEnabled(on: appEl) {
            var err = AXUIElementSetAttributeValue(appEl, "AXEnhancedUserInterface" as CFString, kCFBooleanTrue)
            if err == .attributeUnsupported {
                err = AXUIElementSetAttributeValue(appEl, "AXManualAccessibility" as CFString, kCFBooleanTrue)
            }
            if err == .success {
                lock.withLock {
                    if enhancedPIDs.count > 64 { enhancedPIDs.removeAll() }
                    enhancedPIDs.insert(pid)
                }
                waitForTree = true
            }
        }
        // A page tree turned on just now takes a moment to appear.
        let attempts = waitForTree ? 4 : 1
        for attempt in 0..<attempts {
            if attempt > 0 { usleep(60_000) }
            var winObj: CFTypeRef?
            if AXUIElementCopyAttributeValue(appEl, kAXFocusedWindowAttribute as CFString, &winObj) == .success,
               let window = Self.asAXElement(winObj), let url = pageURL(window: window) { return url }
        }
        return nil
    }

    /// The addresses of the pages in the windows of browser `pid` that stand at `frames`, for `SensitiveSiteGuard`.
    func pageURLs(pid: pid_t, at frames: [CGRect]) -> [(frame: CGRect, url: String)] {
        guard pid > 0, !frames.isEmpty, isTrusted(prompt: false) else { return [] }
        let appEl = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(appEl, 0.15)
        var list: CFTypeRef?
        AXUIElementCopyAttributeValue(appEl, kAXWindowsAttribute as CFString, &list)
        return (list as? [AXUIElement] ?? []).compactMap { window in
            let place = multiAttrs(window, [kAXPositionAttribute, kAXSizeAttribute] as CFArray, count: 2)
            guard let stands = Self.extractFrame(posRaw: place[0], sizeRaw: place[1]),
                  let frame = frames.first(where: { $0.insetBy(dx: -2, dy: -2).contains(stands) && stands.insetBy(dx: -2, dy: -2).contains($0) }),
                  let url = pageURL(window: window) else { return nil }
            return (frame, url)
        }
    }

    private func pageURL(window: AXUIElement) -> String? {
        AXUIElementSetMessagingTimeout(window, 0.15)
        func address(_ raw: CFTypeRef?) -> String? {
            if let url = raw as? URL { return url.absoluteString }
            if let text = raw as? String, !text.isEmpty { return text }
            return nil
        }
        var docObj: CFTypeRef?
        if AXUIElementCopyAttributeValue(window, kAXDocumentAttribute as CFString, &docObj) == .success,
           let doc = address(docObj), doc.lowercased().hasPrefix("http") {
            return doc
        }
        var queue: [(AXUIElement, Int)] = [(window, 0)]
        var visited = 0
        while !queue.isEmpty, visited < 400 {
            let (el, depth) = queue.removeFirst()
            visited += 1
            AXUIElementSetMessagingTimeout(el, 0.1)
            var roleObj: CFTypeRef?
            AXUIElementCopyAttributeValue(el, kAXRoleAttribute as CFString, &roleObj)
            if (roleObj as? String) == "AXWebArea" {
                var urlObj: CFTypeRef?
                if AXUIElementCopyAttributeValue(el, kAXURLAttribute as CFString, &urlObj) == .success,
                   let url = address(urlObj) {
                    return url
                }
                // The browser exposes the page but not its address: keep looking (a frame may be first).
                continue
            }
            guard depth < 14 else { continue }
            var kids: CFTypeRef?
            if AXUIElementCopyAttributeValue(el, kAXChildrenAttribute as CFString, &kids) == .success,
               let arr = kids as? [AXUIElement] {
                for child in arr.prefix(40) { queue.append((child, depth + 1)) }
            }
        }
        return nil
    }

    /// Hit-test the live macOS Accessibility element at a global top-left point so SafetyGate knows
    /// the TRUE target app, bundle ID, role, and button label even if the LLM omits `label`.
    public func hitTestElement(at globalPoint: CGPoint) -> (appName: String, bundleID: String, title: String, role: String)? {
        guard let detailed = hitTestElementDetailed(at: globalPoint) else { return nil }
        return (detailed.appName, detailed.bundleID, detailed.title, detailed.role)
    }

    /// Detailed hit-test also returning owning PID (for C4 unfocused window wake-up) and element rect (for C11a spotlight).
    public func hitTestElementDetailed(
        at globalPoint: CGPoint
    ) -> (appName: String, bundleID: String, title: String, role: String, pid: pid_t, frame: CGRect?)? {
        guard isTrusted(prompt: false), let found = liveElement(at: globalPoint) else { return nil }
        let pid = found.pid
        let runningApp = NSRunningApplication(processIdentifier: pid)
        let appName = runningApp?.localizedName ?? ""
        let bundleID = runningApp?.bundleIdentifier ?? ""
        guard let resolvedEl = found.element else { return (appName, bundleID, "", "", pid, nil) }

        AXUIElementSetMessagingTimeout(resolvedEl, 0.15)
        let attrs = multiAttrs(resolvedEl, AXStaticAttrs.shared.hitTestAttrs, count: AXStaticAttrs.shared.hitTestCount)
        let role = attrs[0] as? String ?? ""
        let title = Self.firstNonEmptyStrings(attrs[1], attrs[2], attrs[3], attrs[4]) ?? ""
        let frame = frameAttr(resolvedEl)
        return (appName, bundleID, title, role, pid, frame)
    }

    /// Whether something at this point can scroll; nil when the app does not say (`ScrollAim.canScroll`).
    func canScroll(at globalPoint: CGPoint) -> Bool? {
        guard isTrusted(prompt: false), let start = liveElement(at: globalPoint)?.element else { return nil }
        let deadline = ProcessInfo.processInfo.systemUptime + 0.15
        var roles: [String] = [], node = start
        while roles.count < 40 {
            AXUIElementSetMessagingTimeout(node, 0.10)
            let role = stringAttr(node, kAXRoleAttribute) ?? ""
            roles.append(role)
            if role == (kAXWindowRole as String) || ScrollAim.canScroll(roles: [role]) == true { break }
            var parent: CFTypeRef?
            guard ProcessInfo.processInfo.systemUptime < deadline,
                  AXUIElementCopyAttributeValue(node, kAXParentAttribute as CFString, &parent) == .success,
                  let next = Self.asAXElement(parent) else { break }
            node = next
        }
        return ScrollAim.canScroll(roles: roles)
    }

    /// What a click at this place goes to. Chromium answers at once with what it takes to be there, which can be what was at
    /// the place asked for before: a whole row, for the "Delete" in it. It asks the page meanwhile, and the page's own answer
    /// comes with the next question. The same as `TopAtAsync` in C#. That one is the words or the icon in a button, so it is
    /// the button that is told: it has the name, and it is what is pressed.
    static func topmost(in root: AXUIElement, at point: CGPoint, once: Bool = false) -> AXUIElement? {
        func attribute(_ name: String, _ element: AXUIElement) -> CFTypeRef? {
            var value: CFTypeRef?
            return AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success ? value : nil
        }
        return secondAnswer(ask: {
            var element: AXUIElement?
            return AXUIElementCopyElementAtPosition(root, Float(point.x), Float(point.y), &element) == .success ? element : nil
        }, isOfPage: { !once && attribute("ChromeAXNodeId", $0) != nil }, wait: { usleep(10_000) }, isPartOf: { element in
            guard ["AXStaticText", "AXImage", "AXGroup"].contains(attribute(kAXRoleAttribute, element) as? String ?? "") else { return nil }
            return attribute(kAXParentAttribute, element).flatMap(asAXElement)
        }, isControl: { Self.pagePressables.contains(attribute(kAXRoleAttribute, $0) as? String ?? "") })
    }

    private static let pagePressables: Set<String> = ["AXButton", "AXLink", "AXMenuItem", "AXCheckBox", "AXRadioButton", "AXPopUpButton", "AXMenuButton", "AXTab"]

    /// `isPartOf`: what the words or the icon stand in, nil for anything else.
    static func secondAnswer<Element>(
        ask: () -> Element?, isOfPage: (Element) -> Bool, wait: () -> Void, isPartOf: (Element) -> Element?, isControl: (Element) -> Bool
    ) -> Element? {
        let first = ask()
        guard let known = first, isOfPage(known) else { return first }
        wait()
        let there = ask() ?? known
        var next = isPartOf(there)
        for _ in 0..<4 {
            guard let here = next else { break }
            if isControl(here) { return here }
            next = isPartOf(here)
        }
        return there
    }

    /// The live element under a point, and the app it belongs to. No element when that app did not say. `onlyApp`: which
    /// element it is does not matter, so a browser is asked once.
    func liveElement(at globalPoint: CGPoint, onlyApp: Bool = false) -> (element: AXUIElement?, pid: pid_t)? {
        let sysWide = AXUIElementCreateSystemWide()
        AXUIElementSetMessagingTimeout(sysWide, 0.15)
        guard let el = Self.topmost(in: sysWide, at: globalPoint, once: onlyApp) else { return nil }
        var pid: pid_t = 0
        AXUIElementGetPid(el, &pid)

        // If AX hit-testing lands on Benson's own transient floating HUD/Status Pill outside our Settings
        // popover while another app (e.g. Brave's URL bar) is frontmost, pierce through to the real
        // frontmost app so SafetyGate inspects the true target instead of false-blocking our own HUD!
        if pid == getpid(),
           !PopoverMetricsState.isPointInsideOpenSettingsPopover(globalPoint),
           !Self.isPointInsideActiveConfirmationCard(globalPoint),
           let front = NSWorkspace.shared.frontmostApplication,
           front.processIdentifier != getpid() {
            let frontPID = front.processIdentifier
            let frontAppEl = AXUIElementCreateApplication(frontPID)
            AXUIElementSetMessagingTimeout(frontAppEl, 0.15)
            return (Self.topmost(in: frontAppEl, at: globalPoint, once: onlyApp), frontPID)
        }
        return (el, pid)
    }

    // MARK: - Dialogs

    /// What the dialog around the control at `point` says; nil when it is not in one.
    func dialog(at point: CGPoint, privacyShieldEnabled: Bool = true, excludedAppNames: Set<String> = []) -> DialogFacts? {
        guard isTrusted(prompt: false), let el = liveElement(at: point)?.element,
              blockedAppReason(for: el, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) == nil else { return nil }
        let reader = dialogReader()
        return reader.dialog(around: el).map { reader.read($0) }
    }

    /// What the dialog that has the keyboard says, and the button Return (or Space) would press in it. nil when there
    /// is none, or when the key would only be typed.
    func dialogWithKeyboard(bySpace: Bool = false, privacyShieldEnabled: Bool = true, excludedAppNames: Set<String> = []) -> DialogFacts? {
        guard isTrusted(prompt: false), let front = NSWorkspace.shared.frontmostApplication else { return nil }
        let appEl = AXUIElementCreateApplication(front.processIdentifier)
        AXUIElementSetMessagingTimeout(appEl, 0.10)
        guard blockedAppReason(for: appEl, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) == nil else { return nil }
        func element(_ attribute: String) -> AXUIElement? {
            var ref: CFTypeRef?
            guard AXUIElementCopyAttributeValue(appEl, attribute as CFString, &ref) == .success else { return nil }
            return Self.asAXElement(ref)
        }
        let reader = dialogReader(), focused = element(kAXFocusedUIElementAttribute)
        let role = focused.map { reader.traits($0).role } ?? ""
        if bySpace ? role != "AXButton" : role == "AXTextArea" { return nil }
        return reader.frontDialog(focused: focused, window: element(kAXFocusedWindowAttribute))
            .map { reader.read($0, focused: focused, pressesFocused: bySpace) }
    }

    /// The button that Enter stands for in the sheet, dialog or window that has the keyboard. nil when there is none, or
    /// when the key would only begin a new line.
    func enterButton() -> EnterButton? {
        let field = focused(), window = focused(kAXFocusedWindowAttribute), reader = dialogReader()
        guard field.map({ reader.traits($0).role }) != "AXTextArea", let place = reader.frontDialog(focused: field, window: window) ?? window,
              let button = reader.defaultButton(place), let frame = frameAttr(button) else { return nil }
        return EnterButton(frame: frame, isEnabled: Self.extractBool(multiAttrs(button, [kAXEnabledAttribute] as CFArray, count: 1)[0]) != false)
    }

    /// What an app wants answered before it goes on. nil when it asks nothing.
    func question(of pid: pid_t, privacyShieldEnabled: Bool = true, excludedAppNames: Set<String> = []) -> AppQuestion? {
        liveQuestion(of: pid, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames)?.question
    }

    /// Whether it asks something at this moment. Keys that are about to go to it wait for this, so it is one quick look at the
    /// window in front, and an app that is slow to answer counts as one that asks nothing.
    func isAsking(_ pid: pid_t, privacyShieldEnabled: Bool = true, excludedAppNames: Set<String> = []) -> Bool {
        guard isTrusted(prompt: false) else { return false }
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.015)
        var ref: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXFocusedWindowAttribute as CFString, &ref) == .success, let window = Self.asAXElement(ref),
              dialogReader(within: 0.045, each: 0.015).question(on: window) != nil else { return false }
        return question(of: pid, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) != nil
    }

    /// Presses that button in it, and clicks it when that did nothing. False when the app no longer asks this, or goes on asking.
    func press(_ button: String, in question: AppQuestion, of pid: pid_t, privacyShieldEnabled: Bool = true, excludedAppNames: Set<String> = []) -> Bool {
        func now() -> (question: AppQuestion, buttons: [AXUIElement])? {
            liveQuestion(of: pid, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames)
        }
        guard let there = now(), there.question == question, let at = question.buttons.firstIndex(of: button) else { return false }
        let control = there.buttons[at]
        // The next page of a browser that quits asks in the same words: only this very button says that nothing has happened.
        func isGone(within seconds: TimeInterval) -> Bool {
            let until = ProcessInfo.processInfo.systemUptime + seconds
            repeat {
                guard let still = now(), still.buttons.contains(where: { CFEqual($0, control) }) else { return true }
                usleep(60_000)
            } while ProcessInfo.processInfo.systemUptime < until
            return false
        }
        if pressOnce(control, in: pid).outcome != .notPressed, isGone(within: 0.8) { return true }
        guard let frame = frameAttr(control) else { return false }
        let point = CGPoint(x: frame.midX, y: frame.midY), reader = dialogReader()
        guard refusal(toPressAt: point, for: [pid], bringForward: true) == nil else { return false }
        // Were it gone by now, the click would go to the page behind it.
        var hit = liveElement(at: point)?.element
        for _ in 0..<4 {
            guard let here = hit, !CFEqual(here, control) else { break }
            hit = reader.parent(here)
        }
        guard let hit, CFEqual(hit, control) else { return false }
        InputInjector.shared.clickPreservingCursor(at: point)
        return isGone(within: 0.8)
    }

    /// The question of an app and its buttons. It is on the window in front, or on one of the first: a browser asks in a window
    /// of its own. An app can be slow to answer while it asks, and nothing waits for this.
    private func liveQuestion(of pid: pid_t, privacyShieldEnabled: Bool, excludedAppNames: Set<String>) -> (question: AppQuestion, buttons: [AXUIElement])? {
        guard isTrusted(prompt: false) else { return nil }
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 1)
        guard blockedAppReason(for: app, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) == nil else { return nil }
        func attribute(_ name: String) -> CFTypeRef? {
            var ref: CFTypeRef?
            return AXUIElementCopyAttributeValue(app, name as CFString, &ref) == .success ? ref : nil
        }
        let reader = dialogReader(within: 3, each: 1)
        var seen: [AXUIElement] = []
        func asked(on window: AXUIElement) -> (question: AppQuestion, buttons: [AXUIElement])? {
            guard !seen.contains(where: { CFEqual($0, window) }) else { return nil }
            seen.append(window)
            guard let dialog = reader.question(on: window) else { return nil }
            let buttons = reader.buttons(in: dialog), question = AppQuestion(text: reader.read(dialog).text, buttons: buttons.map(\.name))
            return question.isAsked ? (question, buttons.map(\.node)) : nil
        }
        if let front = Self.asAXElement(attribute(kAXFocusedWindowAttribute)), let found = asked(on: front) { return found }
        for window in (attribute(kAXWindowsAttribute) as? [AXUIElement] ?? []).prefix(4) {
            if let found = asked(on: window) { return found }
        }
        return nil
    }

    /// What the button right beside the field with the keyboard is called, when it sends what stands there. Read live, as it
    /// often comes only once something is typed. nil when there is none, or when Return alone only begins a new line.
    /// A slow app gets 200 ms in all.
    func sendButton(for text: String, isReturnAlone: Bool, sends: (String) -> Bool) -> String? {
        guard isTrusted(prompt: false), let field = focused(), let frame = frameAttr(field), stringAttr(field, kAXSubroleAttribute) != "AXSearchField",
              OutboundSendPolicy.field(label: stringAttr(field, kAXDescriptionAttribute) ?? stringAttr(field, kAXTitleAttribute) ?? "", isSearchField: false) == .message,
              !isReturnAlone || SendButtonReader<AXUIElement>.returnSends(in: frame, text: text) else { return nil }
        let deadline = ProcessInfo.processInfo.systemUptime + 0.20
        let names = [kAXRoleAttribute, kAXTitleAttribute, kAXDescriptionAttribute, kAXPositionAttribute, kAXSizeAttribute] as CFArray
        func related(_ el: AXUIElement, _ attribute: String) -> CFTypeRef? {
            AXUIElementSetMessagingTimeout(el, 0.10)
            var ref: CFTypeRef?
            return AXUIElementCopyAttributeValue(el, attribute as CFString, &ref) == .success ? ref : nil
        }
        return SendButtonReader<AXUIElement>(
            traits: { el in
                AXUIElementSetMessagingTimeout(el, 0.10)
                let a = self.multiAttrs(el, names, count: 5)
                return .init(isButton: a[0] as? String == "AXButton", name: Self.firstNonEmptyStrings(a[1], a[2], nil, nil) ?? "",
                             frame: Self.extractFrame(posRaw: a[3], sizeRaw: a[4]))
            },
            parent: { Self.asAXElement(related($0, kAXParentAttribute)) },
            children: { related($0, kAXChildrenAttribute) as? [AXUIElement] ?? [] },
            isSame: { CFEqual($0, $1) },
            isOutOfTime: { ProcessInfo.processInfo.systemUptime > deadline }
        ).name(beside: field, sends: sends)
    }

    /// Reads live dialogs. A slow app gets 350 ms in all, unless there is more time.
    private func dialogReader(within seconds: TimeInterval = 0.35, each: Float = 0.10) -> DialogReader<AXUIElement> {
        let deadline = ProcessInfo.processInfo.systemUptime + seconds
        let names = [kAXRoleAttribute, kAXSubroleAttribute, kAXTitleAttribute, kAXDescriptionAttribute, kAXValueAttribute, kAXModalAttribute] as CFArray
        func related(_ el: AXUIElement, _ attribute: String) -> CFTypeRef? {
            AXUIElementSetMessagingTimeout(el, each)
            var ref: CFTypeRef?
            return AXUIElementCopyAttributeValue(el, attribute as CFString, &ref) == .success ? ref : nil
        }
        return DialogReader(
            traits: { el in
                AXUIElementSetMessagingTimeout(el, each)
                let raw = self.multiAttrs(el, names, count: 6), a = raw.map { $0 as? String ?? "" }
                return .init(role: a[0], subrole: a[1], title: a[2], label: a[3], value: a[4], isModal: Self.extractBool(raw[5]) ?? false)
            },
            parent: { Self.asAXElement(related($0, kAXParentAttribute)) },
            children: { related($0, kAXChildrenAttribute) as? [AXUIElement] ?? [] },
            defaultButton: { Self.asAXElement(related($0, kAXDefaultButtonAttribute)) },
            isOutOfTime: { ProcessInfo.processInfo.systemUptime > deadline }
        )
    }

    /// Raises the window owning the Accessibility element at `point` via `kAXRaiseAction` (even when its owning
    /// PID already matches the frontmost application) so same-app rear windows do not swallow clicks.
    @discardableResult
    public func raiseWindow(
        at point: CGPoint,
        privacyShieldEnabled: Bool = true,
        excludedAppNames: Set<String> = []
    ) -> Bool {
        guard isTrusted(prompt: false) else { return false }
        let sysWide = AXUIElementCreateSystemWide()
        AXUIElementSetMessagingTimeout(sysWide, 0.15)
        var el: AXUIElement?
        guard AXUIElementCopyElementAtPosition(sysWide, Float(point.x), Float(point.y), &el) == .success,
              var resolvedEl = el else {
            return false
        }
        var pid: pid_t = 0
        AXUIElementGetPid(resolvedEl, &pid)
        if pid == getpid() {
            guard !PopoverMetricsState.isPointInsideOpenSettingsPopover(point),
                  !Self.isPointInsideActiveConfirmationCard(point),
                  let front = NSWorkspace.shared.frontmostApplication,
                  front.processIdentifier != getpid() else {
                return false
            }
            let frontAppEl = AXUIElementCreateApplication(front.processIdentifier)
            AXUIElementSetMessagingTimeout(frontAppEl, 0.15)
            var underEl: AXUIElement?
            guard AXUIElementCopyElementAtPosition(frontAppEl, Float(point.x), Float(point.y), &underEl) == .success,
                  let underEl else {
                return false
            }
            resolvedEl = underEl
        }
        guard blockedAppReason(for: resolvedEl, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) == nil else {
            return false
        }
        AXUIElementSetMessagingTimeout(resolvedEl, 0.15)
        let hitRole = stringAttr(resolvedEl, kAXRoleAttribute) ?? ""
        if hitRole == (kAXWindowRole as String) || hitRole == "AXSheet" || hitRole == "AXDialog" {
            return AXUIElementPerformAction(resolvedEl, kAXRaiseAction as CFString) == .success
        }
        var winRef: CFTypeRef?
        if AXUIElementCopyAttributeValue(resolvedEl, kAXWindowAttribute as CFString, &winRef) == .success,
           let winEl = Self.asAXElement(winRef) {
            AXUIElementSetMessagingTimeout(winEl, 0.15)
            if AXUIElementPerformAction(winEl, kAXRaiseAction as CFString) == .success {
                return true
            }
        }
        var current: AXUIElement? = resolvedEl
        for _ in 0..<8 {
            guard let node = current else { break }
            var parentRef: CFTypeRef?
            guard AXUIElementCopyAttributeValue(node, kAXParentAttribute as CFString, &parentRef) == .success,
                  let parent = Self.asAXElement(parentRef) else {
                break
            }
            AXUIElementSetMessagingTimeout(parent, 0.12)
            let pRole = stringAttr(parent, kAXRoleAttribute) ?? ""
            if pRole == (kAXWindowRole as String) || pRole == "AXSheet" || pRole == "AXDialog" {
                return AXUIElementPerformAction(parent, kAXRaiseAction as CFString) == .success
            }
            if pRole == (kAXApplicationRole as String) { break }
            current = parent
        }
        return false
    }

    // MARK: - C6: Safe Selected Text Reader

    /// Safely reads `kAXSelectedTextAttribute` from the frontmost app's focused element ONLY when:
    /// - Frontmost app is NOT system/self and NOT Privacy-blocked
    /// - Secure Event Input is inactive and focused element is NOT `AXSecureTextField` / password input
    /// Always runs `PrivacyRedactor.redactText(...)` on the extracted string.
    public func readSelectedTextIfSafe(
        excludedAppNames: Set<String> = [],
        privacyShieldEnabled: Bool = true
    ) -> String? {
        guard isTrusted(prompt: false), !IsSecureEventInputEnabled() else { return nil }
        guard let front = NSWorkspace.shared.frontmostApplication else { return nil }
        let appName = front.localizedName ?? ""
        let bundleID = front.bundleIdentifier ?? ""
        if PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bundleID) { return nil }
        if privacyShieldEnabled && PrivacyAppPolicy.isPrivacyBlocked(appName: appName, bundleID: bundleID, userExcludedApps: excludedAppNames) {
            return nil
        }

        let appEl = AXUIElementCreateApplication(front.processIdentifier)
        AXUIElementSetMessagingTimeout(appEl, 0.18)
        var focusedObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(appEl, kAXFocusedUIElementAttribute as CFString, &focusedObj) == .success,
              let focusedEl = Self.asAXElement(focusedObj) else {
            return nil
        }
        AXUIElementSetMessagingTimeout(focusedEl, 0.18)

        let attrs = multiAttrs(focusedEl, AXStaticAttrs.shared.selectedTextAttrs, count: AXStaticAttrs.shared.selectedTextCount)
        let role = attrs[0] as? String ?? ""
        let subrole = attrs[1] as? String ?? ""
        if role == "AXSecureTextField" || subrole == "AXSecureTextField" {
            return nil
        }
        if SensitiveFields.suggests(Self.firstNonEmptyStrings(attrs[2], attrs[3], nil, nil) ?? "") {
            return nil
        }

        guard let rawSelected = attrs[4] as? String, !rawSelected.isEmpty else {
            return nil
        }
        let trimmed = rawSelected.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }
        return String(PrivacyRedactor.redactText(trimmed).prefix(2500))
    }

    // MARK: - Pillar 5.5: AX-Native Structural Text Editing (`AXValue` + `AXSelectedTextRange`)

    public enum AXTextEditOutcome: Equatable, Sendable {
        case applied(String)
        case notTextInput
        case targetNotFound
        case fallbackNeeded
    }

    /// Executes a parsed structural voice text edit (`change X to Y`, `delete last word`, `select X`,
    /// `insert X before/after Y`, `capitalize X`, `new line`, `new paragraph`) directly via macOS
    /// Accessibility (`kAXValueAttribute` + `kAXSelectedTextRangeAttribute`) in <20 ms with zero LLM cost.
    /// Returns `.fallbackNeeded` if the focused editor does not expose readable/writable AX text attributes
    /// (e.g. some Electron / Chromium `contenteditable` fields) so the caller can run keyboard/clipboard fallback.
    public func applyStructuralTextEdit(
        _ command: TextEditCommand,
        excludedAppNames: Set<String> = [],
        privacyShieldEnabled: Bool = true
    ) -> AXTextEditOutcome {
        guard isTrusted(prompt: false), !IsSecureEventInputEnabled() else { return .notTextInput }
        guard let front = NSWorkspace.shared.frontmostApplication else { return .notTextInput }
        let appName = front.localizedName ?? ""
        let bundleID = front.bundleIdentifier ?? ""
        if PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bundleID) { return .notTextInput }
        if privacyShieldEnabled && PrivacyAppPolicy.isPrivacyBlocked(appName: appName, bundleID: bundleID, userExcludedApps: excludedAppNames) {
            return .notTextInput
        }

        let appEl = AXUIElementCreateApplication(front.processIdentifier)
        AXUIElementSetMessagingTimeout(appEl, 0.18)
        var focusedObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(appEl, kAXFocusedUIElementAttribute as CFString, &focusedObj) == .success,
              let focusedEl = Self.asAXElement(focusedObj) else {
            return .notTextInput
        }
        AXUIElementSetMessagingTimeout(focusedEl, 0.18)

        let attrs = multiAttrs(focusedEl, AXStaticAttrs.shared.selectedTextAttrs, count: AXStaticAttrs.shared.selectedTextCount)
        let role = attrs[0] as? String ?? ""
        let subrole = attrs[1] as? String ?? ""
        if role == "AXSecureTextField" || subrole == "AXSecureTextField" {
            return .notTextInput
        }
        if SensitiveFields.suggests(Self.firstNonEmptyStrings(attrs[2], attrs[3], nil, nil) ?? "") {
            return .notTextInput
        }

        let isDirectTextRole = (role == "AXTextField" || role == "AXTextArea" || role == "AXComboBox" || role == "AXSearchField")
        if !isDirectTextRole {
            // Check editable web/Electron element via kAXEditableAttribute or writable kAXValueAttribute
            var editableRef: CFTypeRef?
            let isEditable = (AXUIElementCopyAttributeValue(focusedEl, "AXEditable" as CFString, &editableRef) == .success)
                && ((editableRef as? Bool) == true)
            if !isEditable && !isFocusedElementTextInput() {
                return .notTextInput
            }
        }

        // Read current buffer value & UTF-16 selection range
        var valueObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(focusedEl, kAXValueAttribute as CFString, &valueObj) == .success,
              let currentText = valueObj as? String else {
            return .fallbackNeeded
        }

        var selRange: NSRange? = nil
        var rangeObj: CFTypeRef?
        if AXUIElementCopyAttributeValue(focusedEl, kAXSelectedTextRangeAttribute as CFString, &rangeObj) == .success,
           let rangeVal = rangeObj,
           CFGetTypeID(rangeVal) == AXValueGetTypeID() {
            var cfRange = CFRange(location: 0, length: 0)
            if AXValueGetValue(rangeVal as! AXValue, .cfRange, &cfRange), cfRange.location >= 0, cfRange.length >= 0 {
                selRange = NSRange(location: cfRange.location, length: cfRange.length)
            }
        }

        guard let editResult = TextEditingGrammar.apply(command, to: currentText, selectionUTF16: selRange) else {
            // If buffer is empty on an opaque web editor where AXValue returns "", signal fallback instead of not-found!
            if currentText.isEmpty && !isDirectTextRole {
                return .fallbackNeeded
            }
            return .targetNotFound
        }

        if editResult.didModifyText {
            var valueSettable: DarwinBoolean = false
            let settableErr = AXUIElementIsAttributeSettable(focusedEl, kAXValueAttribute as CFString, &valueSettable)
            guard settableErr == .success && valueSettable.boolValue else {
                return .fallbackNeeded
            }
            InputClock.noteInput()
            let setErr = AXUIElementSetAttributeValue(focusedEl, kAXValueAttribute as CFString, editResult.updatedText as CFTypeRef)
            guard setErr == .success else {
                return .fallbackNeeded
            }
            // Verify write stuck (some Electron fields report .success while ignoring kAXValueAttribute writes)
            var verifyRef: CFTypeRef?
            if AXUIElementCopyAttributeValue(focusedEl, kAXValueAttribute as CFString, &verifyRef) == .success,
               let verified = verifyRef as? String,
               verified != editResult.updatedText {
                return .fallbackNeeded
            }
        }

        // Update caret / selection range via kAXSelectedTextRangeAttribute
        var newCF = CFRange(location: editResult.newSelectionUTF16.location, length: editResult.newSelectionUTF16.length)
        if let axRange = AXValueCreate(.cfRange, &newCF) {
            let selErr = AXUIElementSetAttributeValue(focusedEl, kAXSelectedTextRangeAttribute as CFString, axRange)
            if !editResult.didModifyText && selErr != .success {
                return .fallbackNeeded
            }
        } else if !editResult.didModifyText {
            return .fallbackNeeded
        }

        return .applied(editResult.summary)
    }

    // MARK: - C7: Native macOS Menu Bar Walker & Direct Invoker (`ax_menu`)

    private nonisolated(unsafe) static let menuAttrs = [
        kAXRoleAttribute, kAXTitleAttribute, kAXEnabledAttribute, kAXChildrenAttribute, kAXIdentifierAttribute,
        kAXMenuItemCmdCharAttribute, kAXMenuItemCmdModifiersAttribute, kAXMenuItemCmdVirtualKeyAttribute, kAXMenuItemMarkCharAttribute
    ] as CFArray

    /// Every command in the menus of `pid`, with one combined read for each. The Apple menu is left out. Kept as the
    /// newest reading, so that a command can be run at once.
    private func readMenuItems(of pid: pid_t) -> [CachedMenuItem] {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.20)
        var barObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXMenuBarAttribute as CFString, &barObj) == .success, let bar = Self.asAXElement(barObj) else { return [] }
        let deadline = CFAbsoluteTimeGetCurrent() + 0.5
        var collected: [CachedMenuItem] = []

        func walk(_ element: AXUIElement, path: [String], depth: Int) {
            guard depth <= 6, collected.count < 1_000, CFAbsoluteTimeGetCurrent() < deadline else { return }
            AXUIElementSetMessagingTimeout(element, 0.12)
            var raw: CFArray?
            guard AXUIElementCopyMultipleAttributeValues(element, Self.menuAttrs, [], &raw) == .success, let got = raw as? [Any], got.count == 9 else { return }
            let role = got[0] as? String ?? "", title = (got[1] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let children = got[3] as? [AXUIElement] ?? []
            var path = path
            if role == (kAXMenuBarItemRole as String) || role == (kAXMenuItemRole as String) {
                guard !title.isEmpty, title != "Apple" else { return }
                path.append(title)
            }
            if role == (kAXMenuItemRole as String), children.isEmpty {
                collected.append(CachedMenuItem(
                    command: MenuCommand(
                        path: path, isEnabled: Self.extractBool(got[2]) != false,
                        shortcut: MenuCommand.shortcut(character: got[5] as? String, modifiers: (got[6] as? NSNumber)?.intValue ?? 0, virtualKey: (got[7] as? NSNumber)?.intValue),
                        action: got[4] as? String, isOn: (got[8] as? String)?.isEmpty == false
                    ),
                    element: element, app: pid
                ))
            }
            for child in children { walk(child, path: path, depth: depth + 1) }
        }

        walk(bar, path: [], depth: 0)
        lock.withLock { menuBarCache = collected.isEmpty ? nil : (pid: pid, items: collected) }
        return collected
    }

    /// The commands in the menus of `pid`, for `MenuTeller`. Empty for a private app.
    public func menuCommands(of pid: pid_t, excludedAppNames: Set<String> = [], privacyShieldEnabled: Bool = true) -> [MenuCommand] {
        guard isTrusted(prompt: false), let app = NSRunningApplication(processIdentifier: pid) else { return [] }
        let appName = app.localizedName ?? "", bundleID = app.bundleIdentifier ?? ""
        guard !PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bundleID),
              !(privacyShieldEnabled && PrivacyAppPolicy.isPrivacyBlocked(appName: appName, bundleID: bundleID, userExcludedApps: excludedAppNames)) else { return [] }
        return readMenuItems(of: pid).map(\.command)
    }

    /// The titles of the windows of `pid`. Its menus list them too, and there they are no commands.
    public func windowTitles(of pid: pid_t) -> [String] {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.12)
        var windowsObj: CFTypeRef?
        AXUIElementCopyAttributeValue(app, kAXWindowsAttribute as CFString, &windowsObj)
        return (windowsObj as? [AXUIElement] ?? []).prefix(20).compactMap { stringAttr($0, kAXTitleAttribute) }
    }

    /// The command as it was read before, when it still has that name and can be chosen now. Everything else needs a new
    /// reading: what is there changes with what is selected.
    private func knownMenuItem(_ query: String, of pid: pid_t) -> CachedMenuItem? {
        guard let cached = lock.withLock({ menuBarCache }), cached.pid == pid,
              let index = MenuCommand.known(query, in: cached.items.map(\.command)) else { return nil }
        let item = cached.items[index]
        AXUIElementSetMessagingTimeout(item.element, 0.12)
        let now = multiAttrs(item.element, [kAXTitleAttribute, kAXEnabledAttribute] as CFArray, count: 2)
        guard (now[0] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) == item.command.path.last, Self.extractBool(now[1]) != false else { return nil }
        return item
    }

    /// The app in front when its menus may be used, or why not.
    private func menusInFront(excludedAppNames: Set<String>, privacyShieldEnabled: Bool) -> (app: (pid: pid_t, name: String)?, refusal: String) {
        guard isTrusted(prompt: false) else { return (nil, "Accessibility permission not granted") }
        guard let front = NSWorkspace.shared.frontmostApplication else { return (nil, "No frontmost app") }
        let appName = front.localizedName ?? ""
        let bundleID = front.bundleIdentifier ?? ""
        if PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bundleID) {
            return (nil, "Blocked menu access on protected/self app")
        }
        if privacyShieldEnabled && PrivacyAppPolicy.isPrivacyBlocked(appName: appName, bundleID: bundleID, userExcludedApps: excludedAppNames) {
            return (nil, "Blocked menu access on Privacy Shield app (\(appName))")
        }
        return ((front.processIdentifier, appName), "")
    }

    /// The way to the command that a step means but does not name itself: `MenuCommand.way(meantBy:in:app:)`.
    func menuWay(meantBy step: ActionStep, excludedAppNames: Set<String> = [], privacyShieldEnabled: Bool = true) -> String? {
        guard let asked = step.target ?? step.label, let app = menusInFront(excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled).app,
              knownMenuItem(asked, of: app.pid) == nil else { return nil }
        return MenuCommand.way(meantBy: step, in: readMenuItems(of: app.pid).map(\.command), app: app.name)
    }

    /// The command in the menus of the app in front that a step names. Nothing is touched yet, so a step that is refused here
    /// has changed nothing.
    func menuItem(matching query: String, excludedAppNames: Set<String> = [], privacyShieldEnabled: Bool = true) -> MenuTarget {
        let q = query.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !q.isEmpty else { return .refused("Empty menu target") }
        let front = menusInFront(excludedAppNames: excludedAppNames, privacyShieldEnabled: privacyShieldEnabled)
        guard let app = front.app else { return .refused(front.refusal) }
        if let known = knownMenuItem(q, of: app.pid) { return .found(known) }
        let items = readMenuItems(of: app.pid)
        guard !items.isEmpty else { return .refused(MenuCommand.closedDetail(app: app.name)) }
        switch MenuCommand.find(q, in: items.map(\.command), app: app.name) {
        case .one(let index): return .found(items[index])
        case .refused(let why): return .refused(why)
        }
    }

    /// Chooses it in ~15 ms via `kAXPressAction`, with zero cursor movement.
    func choose(_ target: CachedMenuItem) -> PressResult {
        // Many menu items open a dialog, and then the app answers only once that dialog is closed.
        let tried = pressOnce(target.element, in: target.app)
        switch tried.outcome {
        case .pressed:
            // A switch says what it is now, when the app keeps that up to date while the menu is closed.
            var now: Bool?
            for _ in 0..<(target.command.isOn ? 6 : 2) where now == nil || now == target.command.isOn {
                usleep(40_000)
                now = (multiAttrs(target.element, [kAXMenuItemMarkCharAttribute, kAXTitleAttribute] as CFArray, count: 2)[0] as? String).map { !$0.isEmpty } ?? false
            }
            return PressResult(.pressed, detail: "Menu '\(target.command.fullPath)' invoked\(MenuCommand.onDetail(was: target.command.isOn, now: now))")
        case .uncertain: return .uncertain("Menu '\(target.command.fullPath)'")
        case .notPressed: return PressResult(.notPressed, detail: "Menu '\(target.command.fullPath)' could not be invoked (\(tried.error.rawValue))")
        }
    }

    /// Performs the press action once, with enough time for the app to answer, and says what came of it.
    func pressOnce(_ el: AXUIElement, in pid: pid_t? = nil) -> (outcome: PressOutcome, error: AXError) {
        var owner: pid_t = pid ?? 0
        if owner == 0 { AXUIElementGetPid(el, &owner) }
        let app = owner
        let tried = PressCheck.attempt(
            offersPress: offersPressAction(el),
            facts: { self.pressFacts(for: el, pid: app) },
            perform: {
                AXUIElementSetMessagingTimeout(el, PressCheck.answerTimeout)
                InputClock.noteInput()
                return AXUIElementPerformAction(el, kAXPressAction as CFString)
            }
        )
        return (tried.outcome, tried.error ?? .success)
    }

    /// What shows that a press did something: the control itself, and its app (see `appFacts`). Kept in memory for
    /// the comparison only.
    private func pressFacts(for el: AXUIElement, pid: pid_t) -> PressFacts {
        var facts = appFacts(pid: pid)
        switch Self.readFacts(of: el, [
            ("value", kAXValueAttribute), ("title", kAXTitleAttribute), ("description", kAXDescriptionAttribute),
            ("enabled", kAXEnabledAttribute), ("selected", kAXSelectedAttribute), ("expanded", kAXExpandedAttribute),
        ], into: &facts) {
        case .success: facts["control"] = "there"
        case .invalidUIElement: facts["control"] = "gone"
        default: break
        }
        return facts
    }

    /// An app's focus and windows as it reports them, and its windows on screen as macOS lists them, which works
    /// while the app is busy. An open menu, sheet or dialog is a window there too.
    func appFacts(pid: pid_t) -> PressFacts {
        var facts = PressFacts()
        guard pid > 0 else { return facts }
        _ = Self.readFacts(of: AXUIElementCreateApplication(pid), [
            ("focus", kAXFocusedUIElementAttribute), ("front window", kAXFocusedWindowAttribute), ("window count", kAXWindowsAttribute),
        ], into: &facts)
        if let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly], kCGNullWindowID) as? [[String: Any]] {
            facts["windows on screen"] = windows
                .filter { ($0[kCGWindowOwnerPID as String] as? NSNumber)?.int32Value == pid }
                .compactMap { ($0[kCGWindowNumber as String] as? NSNumber)?.stringValue }
                .sorted().joined(separator: ",")
        }
        return facts
    }

    private static func readFacts(
        of element: AXUIElement, _ names: [(fact: String, attribute: String)], into facts: inout PressFacts
    ) -> AXError {
        func text(_ value: Any) -> String? {
            let object = value as CFTypeRef
            if CFGetTypeID(object) == CFNullGetTypeID() { return nil }
            if CFGetTypeID(object) == AXUIElementGetTypeID() { return "element \(CFHash(object))" }
            if CFGetTypeID(object) == AXValueGetTypeID(), AXValueGetType(object as! AXValue) == .axError {
                // "No window has focus" is a fact; "the app is too busy to say" is not.
                var error = AXError.success
                AXValueGetValue(object as! AXValue, .axError, &error)
                return error == .noValue ? "none" : nil
            }
            if let list = value as? [Any] { return "\(list.count)" }
            return String(describing: value)
        }
        AXUIElementSetMessagingTimeout(element, 0.12)
        var answers: CFArray?
        let error = AXUIElementCopyMultipleAttributeValues(
            element, names.map(\.attribute) as CFArray, AXCopyMultipleAttributeOptions(rawValue: 0), &answers
        )
        if error == .success, let answers = answers as? [Any], answers.count == names.count {
            for (name, answer) in zip(names, answers) { facts[name.fact] = text(answer) }
        }
        return error
    }

    private func supportsPressAction(_ el: AXUIElement) -> Bool { offersPressAction(el) ?? false }

    /// Nil when the element did not answer.
    func offersPressAction(_ el: AXUIElement) -> Bool? {
        var actionsRef: CFArray?
        guard AXUIElementCopyActionNames(el, &actionsRef) == .success,
              let names = actionsRef as? [String] else {
            return nil
        }
        return names.contains(kAXPressAction as String)
    }

    /// True if the frontmost app's currently focused AX element is a text input (prevents media key shortcuts
    /// like YouTube `0`–`9` seek digits from typing into search or comment boxes).
    public func isFocusedElementTextInput() -> Bool {
        guard isTrusted(prompt: false) else { return false }
        guard let front = NSWorkspace.shared.frontmostApplication else { return false }
        let appEl = AXUIElementCreateApplication(front.processIdentifier)
        AXUIElementSetMessagingTimeout(appEl, 0.10)
        var focusedObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(appEl, kAXFocusedUIElementAttribute as CFString, &focusedObj) == .success,
              let focusedEl = Self.asAXElement(focusedObj) else {
            return false
        }
        AXUIElementSetMessagingTimeout(focusedEl, 0.10)
        let attrs = multiAttrs(focusedEl, AXStaticAttrs.shared.focusedInputAttrs, count: AXStaticAttrs.shared.focusedInputCount)
        let role = attrs[0] as? String ?? ""
        let subrole = attrs[1] as? String ?? ""
        let textRoles: Set<String> = [
            "AXTextField", "AXTextArea", "AXSearchField", "AXComboBox", "AXSecureTextField"
        ]
        if textRoles.contains(role) || subrole == "AXSearchField" || subrole == "AXContentEditable" {
            return true
        }
        return Self.asAXElement(attrs[2]) != nil
    }

    /// The text in the focused text input, for the local check after a send: still there means it was not sent,
    /// empty means it went. `isSearchField` is true for search boxes, which keep their query after a search. So may a
    /// field with a list (`isComboBox`), but a chat box that suggests names is one too.
    /// `label` is what the field is called ("To:", "Search", "Message"). Nil when focus is not on a text input, the
    /// input is a password field, or the app is protected. The value stays on this Mac: it is compared, or shown to
    /// the user before a message goes, and never logged or sent anywhere.
    public func focusedTextInputState(
        privacyShieldEnabled: Bool = true,
        excludedAppNames: Set<String> = []
    ) -> (value: String, isSearchField: Bool, isComboBox: Bool, label: String)? {
        guard isTrusted(prompt: false) else { return nil }
        guard let front = NSWorkspace.shared.frontmostApplication else { return nil }
        let appEl = AXUIElementCreateApplication(front.processIdentifier)
        AXUIElementSetMessagingTimeout(appEl, 0.10)
        var focusedObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(appEl, kAXFocusedUIElementAttribute as CFString, &focusedObj) == .success,
              let focusedEl = Self.asAXElement(focusedObj) else {
            return nil
        }
        if blockedAppReason(for: focusedEl, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) != nil {
            return nil
        }
        AXUIElementSetMessagingTimeout(focusedEl, 0.10)
        let attrs = multiAttrs(focusedEl, AXStaticAttrs.shared.focusedInputAttrs, count: AXStaticAttrs.shared.focusedInputCount)
        let role = attrs[0] as? String ?? ""
        let subrole = attrs[1] as? String ?? ""
        guard role != "AXSecureTextField" else { return nil }
        let textRoles: Set<String> = ["AXTextField", "AXTextArea", "AXSearchField", "AXComboBox"]
        guard textRoles.contains(role) || subrole == "AXSearchField" || subrole == "AXContentEditable" else { return nil }
        var valueObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(focusedEl, kAXValueAttribute as CFString, &valueObj) == .success,
              let value = valueObj as? String else {
            return nil
        }
        let isSearch = role == "AXSearchField" || subrole == "AXSearchField"
        let label = [kAXTitleAttribute, kAXDescriptionAttribute, "AXPlaceholderValue"].lazy
            .compactMap { self.stringAttr(focusedEl, $0) }.first { !$0.isEmpty } ?? ""
        return (value, isSearch, role == "AXComboBox", label)
    }

    /// Role and name of the element that holds keyboard focus (for example `TextField "Message"`), so a result
    /// can say where typed text went. Never reads the element's value, and returns nil for protected apps.
    public func focusedElementDescription(
        privacyShieldEnabled: Bool = true,
        excludedAppNames: Set<String> = []
    ) -> String? {
        guard isTrusted(prompt: false) else { return nil }
        guard let front = NSWorkspace.shared.frontmostApplication else { return nil }
        let appEl = AXUIElementCreateApplication(front.processIdentifier)
        AXUIElementSetMessagingTimeout(appEl, 0.10)
        var focusedObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(appEl, kAXFocusedUIElementAttribute as CFString, &focusedObj) == .success,
              let focusedEl = Self.asAXElement(focusedObj) else {
            return nil
        }
        if blockedAppReason(for: focusedEl, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) != nil {
            return nil
        }
        AXUIElementSetMessagingTimeout(focusedEl, 0.10)
        let attrs = multiAttrs(focusedEl, AXStaticAttrs.shared.hitTestAttrs, count: AXStaticAttrs.shared.hitTestCount)
        let role = attrs[0] as? String ?? ""
        let title = Self.firstNonEmptyStrings(attrs[1], attrs[2], attrs[3], attrs[4]) ?? ""
        let described = TargetResolver.describe(role: role, title: title, redactSecrets: privacyShieldEnabled)
        return described.isEmpty ? nil : described
    }

    /// Attempt a pure background Accessibility `kAXPressAction` directly at a global point WITHOUT
    /// moving the user's physical mouse cursor (used in Background Mode).
    /// Strictly restricted to discrete non-positional controls (buttons/links/tabs/checkboxes) so positional
    /// controls like video progress sliders, text inputs, chat rows, and canvases ALWAYS receive an exact `(x, y)` click!
    public func backgroundPress(
        at globalPoint: CGPoint,
        privacyShieldEnabled: Bool = true,
        excludedAppNames: Set<String> = []
    ) -> PressResult {
        func refused(_ why: String) -> PressResult { PressResult(.notPressed, detail: why) }
        guard isTrusted(prompt: false) else { return refused("AX not trusted") }
        let sysWide = AXUIElementCreateSystemWide()
        AXUIElementSetMessagingTimeout(sysWide, 0.15)
        guard var hitEl = Self.topmost(in: sysWide, at: globalPoint) else { return refused("No AX element at point") }
        var hitPID: pid_t = 0
        AXUIElementGetPid(hitEl, &hitPID)
        if hitPID == getpid() {
            guard !PopoverMetricsState.isPointInsideOpenSettingsPopover(globalPoint),
                  !Self.isPointInsideActiveConfirmationCard(globalPoint),
                  let front = NSWorkspace.shared.frontmostApplication,
                  front.processIdentifier != getpid() else {
                return refused("Blocked background AXPress on Benson UI")
            }
            let frontAppEl = AXUIElementCreateApplication(front.processIdentifier)
            AXUIElementSetMessagingTimeout(frontAppEl, 0.15)
            guard let underEl = Self.topmost(in: frontAppEl, at: globalPoint) else { return refused("No underlying AX element under overlay") }
            hitEl = underEl
        }
        if let reason = blockedAppReason(for: hitEl, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) {
            return refused(reason)
        }

        let positionalOrTextRoles: Set<String> = [
            "AXSlider", "AXValueIndicator", "AXScrollBar",
            "AXTextField", "AXTextArea", "AXSearchField", "AXComboBox", "AXSecureTextField",
            "AXWebArea", "AXCanvas"
        ]
        let discretePressableRoles: Set<String> = [
            "AXButton", "AXLink", "AXMenuItem", "AXCheckBox",
            "AXRadioButton", "AXPopUpButton", "AXTab", "AXDisclosureTriangle"
        ]

        AXUIElementSetMessagingTimeout(hitEl, 0.12)
        let hitRole = stringAttr(hitEl, kAXRoleAttribute) ?? ""
        if positionalOrTextRoles.contains(hitRole) {
            return refused("Positional or text element (\(hitRole)), use coordinate click")
        }

        return PressCheck.pressNearest(hitEl) { node in
            AXUIElementSetMessagingTimeout(node, 0.15)
            let role = self.stringAttr(node, kAXRoleAttribute) ?? ""
            let why = "Element does not support safe background AXPress"
            if role == (kAXWindowRole as String) || role == (kAXApplicationRole as String) || positionalOrTextRoles.contains(role) {
                return .stop(why)
            }
            guard discretePressableRoles.contains(role), self.supportsPressAction(node) else { return .skip }
            if let frame = self.frameAttr(node), (frame.width > 360 || frame.height > 120) {
                return .stop("Large container (\(Int(frame.width))x\(Int(frame.height))), use coordinate click")
            }
            return .tried(self.pressOnce(node).outcome, detail: "Background AXPress")
        } parent: { node in
            var parentRef: CFTypeRef?
            guard AXUIElementCopyAttributeValue(node, kAXParentAttribute as CFString, &parentRef) == .success else { return nil }
            return Self.asAXElement(parentRef)
        }
    }

    /// The text of a box that holds none yet. It has no size of its own, so the box has to stand for it.
    private func emptyText(in children: [AXUIElement]) -> AXUIElement? {
        guard children.count == 1 else { return nil }
        AXUIElementSetMessagingTimeout(children[0], 0.06)
        let raw = multiAttrs(children[0], [kAXRoleAttribute, kAXPositionAttribute, kAXSizeAttribute] as CFArray, count: 3)
        guard [kAXTextAreaRole as String, kAXTextFieldRole as String].contains(raw[0] as? String ?? ""), let frame = Self.extractFrame(posRaw: raw[1], sizeRaw: raw[2]) else { return nil }
        return frame.width < 4 || frame.height < 4 ? children[0] : nil
    }

    /// Press a cached AX element directly. Clicks its center instead only when it is certain that the element
    /// itself was not pressed.
    public func press(
        id: Int,
        backgroundOnly: Bool = false,
        privacyShieldEnabled: Bool = true,
        excludedAppNames: Set<String> = []
    ) -> PressResult {
        // A web page control listed by Benson's browser extension: pressed through the page.
        let page = BrowserPageAgent.shared.listed(id: id)?.node
        if let pageResult = BrowserPageAgent.shared.press(id: id, backgroundOnly: backgroundOnly) {
            if let page, pageResult.outcome != .notPressed { notePressed(page, id: id) }
            return pageResult
        }
        // Followed when it moved, scrolled to when it does not show, refused when it is gone.
        let snap: AXNodeSnapshot
        switch makeReady(id: id, forPress: true, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) {
        case .ready(let node): snap = node
        case .refused(let why): return PressResult(.notPressed, detail: why)
        }
        guard let el = lock.withLock({ elementCache[id] }) else { return PressResult(.notPressed, detail: "AX element #\(id) not found") }
        if !snap.isOutOfView { closeMenu(before: id) }
        if let reason = blockedAppReason(for: el, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) {
            return PressResult(.notPressed, detail: reason)
        }
        func ask(_ element: AXUIElement, _ node: AXNodeSnapshot) -> PressResult {
            if SheetGrid.isCell(id) { return PressResult(goTo(cell: node, element) ? .pressed : .notPressed, point: node.center, detail: "went to cell \(node.title)") }
            // An item of a collection or column view takes a click and nothing else. It answers a press with an error, a second later.
            // What the app has no kind for says that it was pressed, and nothing happens.
            let isRow = node.role == Self.itemRole
            if isRow || TargetResolver.isTextField(role: node.role), let role = stringAttr(element, kAXRoleAttribute), role == kAXUnknownRole as String || isRow && [kAXGroupRole as String, kAXTextFieldRole as String].contains(role) {
                return PressResult(.notPressed, point: node.center, detail: "")
            }
            let tried = pressOnce(element)
            return tried.outcome == .uncertain ? .uncertain("AXPress #\(id)", point: node.center) : PressResult(tried.outcome, point: node.center, detail: "AXPress #\(id)")
        }
        let result = PressCheck.orElse(ask(el, snap)) {
            let now: AXNodeSnapshot
            switch makeReady(id: id, forPress: true, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) {
            case .ready(let node): now = node
            case .refused(let why): return PressResult(.notPressed, detail: why)
            }
            // The app drew it anew since it was found, so it is asked once more with the new one.
            if let anew = lock.withLock({ elementCache[id] }), !CFEqual(anew, el), case let again = ask(anew, now), again.outcome != .notPressed { return again }
            if now.isOutOfView {
                let what = TargetResolver.describe(role: now.role, title: now.title, redactSecrets: privacyShieldEnabled)
                return PressResult(.notPressed, detail: TargetResolver.isTab(role: now.role) ? PressTargetPolicy.outOfReachDetail(what) : PressTargetPolicy.furtherInListDetail(what, wasAsked: true))
            }
            return click(controlAt: now.center, id: id, backgroundOnly: backgroundOnly)
        }
        if result.outcome != .notPressed { notePressed(snap, id: id) }
        return result
    }

    /// An open menu or list of macOS holds up its app: a press on something else arrives only once it is closed. The click of
    /// a person closes it by itself, so Benson closes it before it presses something else.
    private func closeMenu(before id: Int) {
        let (menu, inPopup) = lock.withLock { (openMenu, openMenuIDs) }
        guard let menu, !inPopup.contains(id) else { return }
        AXUIElementSetMessagingTimeout(menu, 0.3)
        func isOpen() -> Bool { frameAttr(menu).map { $0.width >= 4 && $0.height >= 4 } ?? false }
        guard isOpen() else { return }
        // A list that is still coming up takes no notice, so it is asked again.
        for _ in 0..<4 where isOpen() {
            AXUIElementPerformAction(menu, kAXCancelAction as CFString)
            for _ in 0..<8 where isOpen() { usleep(20_000) }
        }
        lock.withLock { openMenu = nil }
    }

    /// Set text value directly on a cached text field (verifying `readBack == value`, or preferring
    /// click-and-type with focus settle for web/Electron `contenteditable` and `AXWebArea` fields).
    /// In a dropdown it chooses the option of that name, when `mayChoose` allows a press on it. `openSince`: see `choose`.
    public func setValue(
        id: Int,
        value: String,
        backgroundOnly: Bool = false,
        privacyShieldEnabled: Bool = true,
        excludedAppNames: Set<String> = [],
        openSince: [String: Int]? = nil,
        mayChoose: (String) -> Bool
    ) -> (ok: Bool, point: CGPoint?, detail: String) {
        func chooseOption(in box: AXUIElement, what: String, app: pid_t) -> SetResult {
            choose(
                value, in: box, what: what, app: app, backgroundOnly: backgroundOnly,
                privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames, openSince: openSince, mayChoose: mayChoose
            )
        }
        if SheetGrid.isCell(id) {
            return write(value, intoCell: id, backgroundOnly: backgroundOnly, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames)
        }
        let node = listedNode(id: id)
        if let node { noteUsed(node) }
        // A web page field listed by Benson's browser extension: filled through the page.
        if let pageResult = BrowserPageAgent.shared.setValue(id: id, value: value, backgroundOnly: backgroundOnly, mayChoose: mayChoose, dropdown: { node, browser in
            self.dropdown(at: node.center).map {
                chooseOption(in: $0, what: TargetResolver.describe(role: node.role, title: node.title, redactSecrets: privacyShieldEnabled), app: browser)
            }
        }) {
            return (pageResult.ok, pageResult.point, privacyShieldEnabled ? PrivacyRedactor.redactText(pageResult.detail) : pageResult.detail)
        }
        lock.lock()
        let el = elementCache[id]
        let snap = snapshotCache[id]
        let inWebArea = webElementIDs.contains(id)
        lock.unlock()

        guard let el else { return (false, nil, "AX element #\(id) not found") }
        if let reason = blockedAppReason(for: el, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) {
            return (false, nil, reason)
        }
        var app: pid_t = 0
        AXUIElementGetPid(el, &app)
        if isDropdown(el, inWebPage: inWebArea) {
            let what = TargetResolver.describe(role: snap?.role ?? "", title: snap?.title ?? "", redactSecrets: privacyShieldEnabled)
            return chooseOption(in: el, what: what, app: app)
        }

        let what = TargetResolver.describe(role: snap?.role ?? "", title: snap?.title ?? "", redactSecrets: privacyShieldEnabled)
        if DateField.roles.contains(stringAttr(el, kAXRoleAttribute) ?? "") {
            // Its boxes take keys, and keys go to the app in front.
            if backgroundOnly, NSWorkspace.shared.frontmostApplication?.processIdentifier != app { return (false, snap?.center, "\(what) can only be filled in when its app is in front.") }
            if InputInjector.shared.isSecureInputActive() { return (false, snap?.center, "Paused: macOS Secure Input active") }
            switch makeReady(id: id, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) {
            case .refused(let why): return (false, snap?.center, why)
            case .ready(let node):
                let written = value.isEmpty ? emptyDate(in: el, what: what) : writeDate(value, in: el, what: what)
                return (written.ok, node.center, written.detail)
            }
        }
        let preferClickAndType = shouldPreferClickAndType(for: el, inWebArea: inWebArea)
        let needsEnter = EnteredValue.isNeeded(role: snap?.role ?? "", inWebPage: inWebArea) && isInToolbar(el)
        /// Makes the app take what was just written, and tells what the field says then.
        func enter() -> SetResult {
            guard enterValue(in: el, backgroundOnly: backgroundOnly) else { return (false, snap?.center, "wrote it into \(what), but the app did not take Enter there") }
            var reads: String?
            _ = waits(EnteredValue.waitMs, for: {
                reads = self.stringAttr(el, kAXValueAttribute)
                return reads?.isEmpty == false && reads != value
            })
            let told = EnteredValue.told(what, was: snap?.value, written: value, reads: reads)
            return (told.ok, snap?.center, told.detail)
        }
        // Writing the same text again would only lose what is marked in it.
        if !needsEnter, !value.isEmpty, stringAttr(el, kAXValueAttribute) == value, Self.extractBool(multiAttrs(el, [kAXFocusedAttribute] as CFArray, count: 1)[0]) == true {
            return (true, snap?.center, "\(what) already reads \"\(value.prefix(60))\"")
        }
        // A value that is only set has no Tab or line break behind it.
        let isNumber = TargetResolver.isNumberField(role: snap?.role ?? ""), goesOn = isNumber && NumberTyping.split(value)?.behind.isEmpty == false
        // Some apps show a value that is put into a box of a tool bar and take no notice of it. What is typed there counts.
        if !preferClickAndType, !goesOn, !needsEnter || backgroundOnly {
            if !backgroundOnly {
                AXUIElementSetAttributeValue(el, kAXFocusedAttribute as CFString, kCFBooleanTrue)
            }
            InputClock.noteInput()
            if isNumber, let number = Double(value),
               AXUIElementSetAttributeValue(el, kAXValueAttribute as CFString, number as CFNumber) == .success {
                var nowRef: CFTypeRef?
                if AXUIElementCopyAttributeValue(el, kAXValueAttribute as CFString, &nowRef) == .success, (nowRef as? NSNumber)?.doubleValue == number { return (true, snap?.center, "AXSetValue #\(id)") }
            }
            let err = AXUIElementSetAttributeValue(el, kAXValueAttribute as CFString, value as CFTypeRef)
            if err == .success {
                var readBackRef: CFTypeRef?
                let readBack: String? = (AXUIElementCopyAttributeValue(el, kAXValueAttribute as CFString, &readBackRef) == .success)
                    ? (readBackRef as? String)
                    : nil
                // Strictly require `readBack == value` (do NOT treat `readBack == nil` as success).
                if let readBack, readBack == value {
                    if value.isEmpty { return (true, snap?.center, "\(what) is empty now") }
                    return needsEnter ? enter() : (true, snap?.center, "AXSetValue #\(id)")
                }
            }
        }
        let fallback = fallbackClickPoint(for: el, snap: snap)
        if fallback.point == nil, let staleReason = fallback.staleReason {
            return (false, nil, staleReason)
        }
        if let pt = fallback.point {
            if InputInjector.shared.isSecureInputActive() {
                return (false, pt, "Paused: macOS Secure Input active")
            }
            // Cmd+A only once the keyboard is in a text field, or it would select a whole page, and typing would replace it.
            if backgroundOnly {
                if let why = refusal(toPressAt: pt, for: [app], bringForward: false) {
                    return (false, pt, why)
                }
                InputInjector.shared.clickPreservingCursor(at: pt)
                guard waits(TypedTextPolicy.keyboardMs, for: isFocusedElementTextInput) else {
                    return (false, pt, "the field did not get the keyboard, so nothing was typed.")
                }
            } else if let why = enterField(id: id, privacyShieldEnabled: privacyShieldEnabled, excludedAppNames: excludedAppNames) {
                return (false, pt, why)
            }
            let isSecret = isSecureField(el, snap: snap)
            if value.isEmpty {
                let emptied = empty(el, what: what, isNumber: isNumber, isSecret: isSecret)
                return (emptied.ok, pt, privacyShieldEnabled ? PrivacyRedactor.redactText(emptied.detail) : emptied.detail)
            }
            // A box of a date does not take every number, and can get more than its own part.
            if isNumber, let date = typeDate(value) { return (date.ok, pt, date.detail) }
            if !isSecret, isNumber, let snap, let typed = typeNumber(
                value, into: el, snap, isInPage: inWebArea, overAll: true, isNamed: true, privacyShieldEnabled: privacyShieldEnabled
            ) {
                let inside = (NumberTyping.split(value)?.inside ?? value).prefix(60)
                return (typed.took != false, pt, typed.took == false ? typed.detail : "Focused & typed into #\(id): \"\(inside)\" is now the whole text of \(what)\(typed.detail)")
            }
            if !isSecret {
                InputInjector.shared.pressHotkey(["cmd", "a"])
                usleep(20_000)
            }
            InputInjector.shared.typeText(value)
            // Meant for the size of a text box, "60" can end up as its text. Said plainly, the model sees that and takes it back.
            if needsEnter { return enter() }
            return (true, pt, "Focused & typed into #\(id): \"\(value.prefix(60))\" is now the whole text of \(what)")
        }
        if preferClickAndType {
            // Last-resort direct AXSetValue when no bounding box was available for click-and-type.
            InputClock.noteInput()
            let err = AXUIElementSetAttributeValue(el, kAXValueAttribute as CFString, value as CFTypeRef)
            if err == .success {
                var readBackRef: CFTypeRef?
                if AXUIElementCopyAttributeValue(el, kAXValueAttribute as CFString, &readBackRef) == .success,
                   let readBack = readBackRef as? String,
                   readBack == value {
                    return (true, snap?.center, value.isEmpty ? "\(what) is empty now" : "AXSetValue #\(id)")
                }
            }
        }
        return (false, nil, "AXSetValue #\(id) failed")
    }

    /// Zero-LLM fast lookup: find best matching element by label on the active window.
    public func findBestMatch(
        label query: String,
        excludedAppNames: Set<String> = [],
        privacyShieldEnabled: Bool = true
    ) -> AXNodeSnapshot? {
        let snap = captureFrontmostSnapshot(
            maxElements: 100,
            maxDepth: 9,
            excludedAppNames: excludedAppNames,
            privacyShieldEnabled: privacyShieldEnabled
        )
        return findBestMatch(label: query, in: snap)
    }

    public func findBestMatch(label query: String, in snap: DesktopContextSnapshot) -> AXNodeSnapshot? {
        let q = query.lowercased().trimmingCharacters(in: .whitespacesAndNewlines)
        guard !q.isEmpty else { return nil }

        if let exact = snap.elements.first(where: { $0.title.lowercased() == q }) {
            return exact
        }
        if let prefix = snap.elements.first(where: { $0.title.lowercased().hasPrefix(q) }) {
            return prefix
        }
        return snap.elements.first(where: { $0.title.lowercased().contains(q) })
    }

    /// Zero-LLM fast lookup for text inputs (e.g. "chat", "search", "message") used by live streaming dictation.
    public func findBestTextField(
        matching query: String,
        excludedAppNames: Set<String> = [],
        privacyShieldEnabled: Bool = true
    ) -> AXNodeSnapshot? {
        let snap = captureFrontmostSnapshot(
            maxElements: 90,
            maxDepth: 9,
            excludedAppNames: excludedAppNames,
            privacyShieldEnabled: privacyShieldEnabled
        )
        let q = query.lowercased().trimmingCharacters(in: .whitespacesAndNewlines)
        let textInputs = snap.elements.filter { el in
            let r = el.role.lowercased()
            return r.contains("textfield") || r.contains("textarea") || r.contains("searchfield") || r.contains("combobox")
        }
        if !q.isEmpty {
            if let hit = textInputs.first(where: { $0.title.lowercased().contains(q) }) {
                return hit
            }
            if let anyHit = findBestMatch(label: q, in: snap) {
                return anyHit
            }
        }
        return textInputs.first
    }

    // MARK: - Low-level Batched AX helpers

    func multiAttrs(_ el: AXUIElement, _ cfNames: CFArray, count expectedCount: Int) -> [Any?] {
        var valuesRef: CFArray?
        guard AXUIElementCopyMultipleAttributeValues(el, cfNames, [], &valuesRef) == .success,
              let valuesRef else {
            return Array(repeating: nil, count: expectedCount)
        }
        let count = CFArrayGetCount(valuesRef)
        var out: [Any?] = []
        out.reserveCapacity(expectedCount)
        for i in 0..<expectedCount {
            if i < count, let ptr = CFArrayGetValueAtIndex(valuesRef, i) {
                let obj = Unmanaged<AnyObject>.fromOpaque(ptr).takeUnretainedValue()
                out.append(obj)
            } else {
                out.append(nil)
            }
        }
        return out
    }

    static func extractFrame(posRaw: Any?, sizeRaw: Any?) -> CGRect? {
        guard let posRaw, let sizeRaw else { return nil }
        let posObj = posRaw as AnyObject
        let sizeObj = sizeRaw as AnyObject
        guard CFGetTypeID(posObj) == AXValueGetTypeID(),
              CFGetTypeID(sizeObj) == AXValueGetTypeID() else {
            return nil
        }
        var pt = CGPoint.zero
        var sz = CGSize.zero
        guard AXValueGetValue(posObj as! AXValue, .cgPoint, &pt),
              AXValueGetValue(sizeObj as! AXValue, .cgSize, &sz) else {
            return nil
        }
        return CGRect(origin: pt, size: sz)
    }

    static func firstNonEmptyStrings(_ a: Any?, _ b: Any?, _ c: Any?, _ d: Any?) -> String? {
        for raw in [a, b, c, d] {
            if let s = raw as? String {
                let trimmed = s.trimmingCharacters(in: .whitespacesAndNewlines)
                if !trimmed.isEmpty { return trimmed }
            }
        }
        return nil
    }

    func stringAttr(_ el: AXUIElement, _ attr: String) -> String? {
        var val: CFTypeRef?
        guard AXUIElementCopyAttributeValue(el, attr as CFString, &val) == .success, let val else {
            return nil
        }
        if let s = val as? String, !s.isEmpty { return s }
        return nil
    }

    func frameAttr(_ el: AXUIElement) -> CGRect? {
        let vals = multiAttrs(el, AXStaticAttrs.shared.frameAttrs, count: AXStaticAttrs.shared.frameCount)
        return Self.extractFrame(posRaw: vals[0], sizeRaw: vals[1])
    }

    private static func normalizedRole(_ role: String) -> String {
        let low = role.lowercased()
        return low.hasPrefix("ax") ? String(low.dropFirst(2)) : low
    }

    /// Whether the element now under a remembered centre still looks like the one that was listed there.
    /// A matching title is enough (a hit-test often lands on the label inside a control); an untitled element
    /// has to keep its role.
    public nonisolated static func cachedCenterStillMatches(
        snapshotRole: String,
        snapshotTitle: String,
        hitRole: String,
        hitTitle: String
    ) -> Bool {
        let wanted = snapshotTitle.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let found = hitTitle.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if !wanted.isEmpty {
            guard !found.isEmpty else { return false }
            return wanted == found || wanted.contains(found) || found.contains(wanted)
        }
        return normalizedRole(snapshotRole) == normalizedRole(hitRole)
    }

    /// Where to click when an AX action could not be performed directly. A live frame is always trusted. When the
    /// element no longer answers (the UI re-rendered), its remembered centre is used only if the element there
    /// still matches; otherwise the click is refused, because that spot may now hold a different control.
    private func fallbackClickPoint(for el: AXUIElement, snap: AXNodeSnapshot?) -> (point: CGPoint?, staleReason: String?) {
        AXUIElementSetMessagingTimeout(el, 0.15)
        if let live = frameAttr(el),
           !live.isEmpty,
           live.origin.x.isFinite, live.origin.y.isFinite,
           live.width.isFinite, live.height.isFinite {
            return (CGPoint(x: live.midX, y: live.midY), nil)
        }
        guard let snap else { return (nil, nil) }
        let pt = snap.center
        if let hit = hitTestElementDetailed(at: pt),
           Self.cachedCenterStillMatches(
               snapshotRole: snap.role,
               snapshotTitle: snap.title,
               hitRole: hit.role,
               hitTitle: hit.title
           ) {
            return (pt, nil)
        }
        return (nil, "AX #\(snap.id) is gone: the screen changed since it was listed. Re-check the screen and use a current id or x/y.")
    }

    func isSecureField(_ el: AXUIElement, snap: AXNodeSnapshot?) -> Bool {
        if IsSecureEventInputEnabled() { return true }
        let role = stringAttr(el, kAXRoleAttribute) ?? ""
        let subrole = stringAttr(el, kAXSubroleAttribute) ?? ""
        if role == "AXSecureTextField" || subrole == "AXSecureTextField" { return true }
        if let snapRole = snap?.role, snapRole.contains("SecureTextField") { return true }
        return SensitiveFields.suggests(firstNonEmpty([stringAttr(el, kAXTitleAttribute), stringAttr(el, kAXDescriptionAttribute), snap?.title]) ?? "")
    }

    /// Whether the keyboard is in a field for a password or a code. Also when that cannot be read and macOS guards the keyboard.
    func isFocusInSecureField() -> Bool {
        if IsSecureEventInputEnabled() { return true }
        guard isTrusted(prompt: false), let front = NSWorkspace.shared.frontmostApplication else { return false }
        let app = AXUIElementCreateApplication(front.processIdentifier)
        AXUIElementSetMessagingTimeout(app, 0.10)
        var focused: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXFocusedUIElementAttribute as CFString, &focused) == .success, let field = Self.asAXElement(focused) else { return false }
        AXUIElementSetMessagingTimeout(field, 0.10)
        return isSecureField(field, snap: nil)
    }

    private func focusedSecureFieldRect(in appEl: AXUIElement) -> CGRect? {
        guard IsSecureEventInputEnabled() else { return nil }
        var focusedObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(appEl, kAXFocusedUIElementAttribute as CFString, &focusedObj) == .success,
              let focusedObj else {
            return nil
        }
        let focusedEl = focusedObj as! AXUIElement
        guard let frame = frameAttr(focusedEl), frame.width >= 4, frame.height >= 4 else {
            return nil
        }
        return frame
    }

    static func asAXElement(_ raw: Any?) -> AXUIElement? {
        guard let raw else { return nil }
        let obj = raw as AnyObject
        guard CFGetTypeID(obj) == AXUIElementGetTypeID() else { return nil }
        return (obj as! AXUIElement)
    }

    static func extractBool(_ raw: Any?) -> Bool? {
        guard let raw else { return nil }
        let obj = raw as AnyObject
        if CFGetTypeID(obj) == CFBooleanGetTypeID() {
            return CFBooleanGetValue(obj as! CFBoolean)
        }
        if CFGetTypeID(obj) == AXValueGetTypeID() {
            return nil
        }
        return raw as? Bool
    }

    private func formattedValueAttr(_ el: AXUIElement, role: String) -> String? {
        if DateField.roles.contains(role) { return dateHeld(in: el)?.text }
        var val: CFTypeRef?
        guard AXUIElementCopyAttributeValue(el, kAXValueAttribute as CFString, &val) == .success, let val else {
            return nil
        }
        if let s = val as? String {
            return s.isEmpty ? nil : s
        }
        if CFGetTypeID(val) == CFBooleanGetTypeID() {
            return CFBooleanGetValue(val as! CFBoolean) ? "on" : "off"
        }
        if let num = val as? NSNumber {
            if Self.toggleValueRoles.contains(role) {
                switch num.intValue {
                case 0: return "off"
                case 1: return "on"
                case 2: return "mixed"
                default: return nil
                }
            }
            let d = num.doubleValue
            guard d.isFinite else { return nil }
            if d == d.rounded(), abs(d) < Double(Int.max) {
                return String(Int(d))
            }
            return String(format: "%.2g", d)
        }
        return nil
    }

    func blockedAppReason(
        for el: AXUIElement,
        privacyShieldEnabled: Bool,
        excludedAppNames: Set<String>
    ) -> String? {
        var pid: pid_t = 0
        guard AXUIElementGetPid(el, &pid) == .success, pid > 0 else { return nil }
        if pid == getpid() {
            return "Blocked AX action on Benson UI"
        }
        guard let app = NSRunningApplication(processIdentifier: pid) else { return nil }
        let bid = app.bundleIdentifier ?? ""
        let name = app.localizedName ?? ""
        if PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bid) {
            return "Blocked AX action on protected/security app (\(bid.isEmpty ? name : bid))"
        }
        if privacyShieldEnabled && PrivacyAppPolicy.isPrivacyBlocked(
            appName: name,
            bundleID: bid,
            userExcludedApps: excludedAppNames
        ) {
            return "Blocked AX action on Privacy Shield app (\(name.isEmpty ? bid : name))"
        }
        return nil
    }

    private func shouldPreferClickAndType(for el: AXUIElement, inWebArea: Bool) -> Bool {
        if inWebArea { return true }
        AXUIElementSetMessagingTimeout(el, 0.12)
        let attrs = multiAttrs(el, AXStaticAttrs.shared.focusedInputAttrs, count: AXStaticAttrs.shared.focusedInputCount)
        let role = attrs[0] as? String ?? ""
        let subrole = attrs[1] as? String ?? ""
        if role == "AXWebArea" || subrole == "AXContentEditable" || Self.asAXElement(attrs[2]) != nil {
            return true
        }
        var pid: pid_t = 0
        if AXUIElementGetPid(el, &pid) == .success, pid > 0,
           let app = NSRunningApplication(processIdentifier: pid),
           Self.looksLikeElectronApp(bundleID: app.bundleIdentifier ?? "", bundleURL: app.bundleURL) {
            return true
        }
        return false
    }

    private func childrenForWalk(_ el: AXUIElement, role: String, rawChildren: Any?, fetchedVisibleOnly: Bool) -> [AXUIElement] {
        if fetchedVisibleOnly {
            if let visible = rawChildren as? [AXUIElement], !visible.isEmpty {
                return visible
            }
            var fallbackObj: CFTypeRef?
            if AXUIElementCopyAttributeValue(el, kAXChildrenAttribute as CFString, &fallbackObj) == .success,
               let fallback = fallbackObj as? [AXUIElement] {
                return fallback
            }
            return []
        }
        if let existing = rawChildren as? [AXUIElement] {
            if Self.scrollableContainerRoles.contains(role) && existing.count > 48 {
                var visibleObj: CFTypeRef?
                if AXUIElementCopyAttributeValue(el, kAXVisibleChildrenAttribute as CFString, &visibleObj) == .success,
                   let visible = visibleObj as? [AXUIElement],
                   !visible.isEmpty {
                    return visible
                }
            }
            return existing
        }
        if Self.scrollableContainerRoles.contains(role) {
            var visibleObj: CFTypeRef?
            if AXUIElementCopyAttributeValue(el, kAXVisibleChildrenAttribute as CFString, &visibleObj) == .success,
               let visible = visibleObj as? [AXUIElement] {
                return visible
            }
        }
        return []
    }

    private func isBoolAttrTrue(on appEl: AXUIElement, attr: String) -> Bool {
        var ref: CFTypeRef?
        guard AXUIElementCopyAttributeValue(appEl, attr as CFString, &ref) == .success,
              let enabled = Self.extractBool(ref) else {
            return false
        }
        return enabled
    }

    private func isEnhancedUIEnabled(on appEl: AXUIElement) -> Bool {
        isBoolAttrTrue(on: appEl, attr: "AXEnhancedUserInterface")
    }

    private static func looksLikeChromiumBrowser(bundleID: String, appName: String) -> Bool {
        let bid = bundleID.lowercased()
        let name = appName.lowercased()
        let chromiumIDs = [
            "com.google.chrome", "com.brave.browser", "company.thebrowser.browser",
            "com.microsoft.edgemac", "com.vivaldi.vivaldi", "com.operasoftware.opera"
        ]
        if chromiumIDs.contains(where: { bid.hasPrefix($0) }) { return true }
        return ["google chrome", "brave browser", "arc", "microsoft edge", "vivaldi", "opera"].contains(name)
    }

    private static func looksLikeElectronApp(bundleID: String, bundleURL: URL?) -> Bool {
        if bundleID.lowercased().contains("electron") { return true }
        if let bundleURL {
            let frameworkPath = bundleURL
                .appendingPathComponent("Contents/Frameworks/Electron Framework.framework", isDirectory: true)
                .path
            if FileManager.default.fileExists(atPath: frameworkPath) {
                return true
            }
        }
        return false
    }

    private func firstNonEmpty(_ candidates: [String?]) -> String? {
        for c in candidates {
            if let s = c?.trimmingCharacters(in: .whitespacesAndNewlines), !s.isEmpty {
                return s
            }
        }
        return nil
    }

    /// Expands the frontmost app's window to fill the visible screen (menu bar to Dock, NOT native macOS Full Screen)
    /// when it opens noticeably smaller than the display, skipping already-filled or native full-screen windows.
    @discardableResult
    public func fillFrontmostWindowIfCompact(
        visibleBoundsTopLeft: CGRect,
        excludedAppNames: Set<String> = [],
        privacyShieldEnabled: Bool = true
    ) -> Bool {
        guard let front = NSWorkspace.shared.frontmostApplication else { return false }
        let name = front.localizedName ?? ""
        let bid = front.bundleIdentifier ?? ""
        if PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bid) { return false }
        if privacyShieldEnabled && PrivacyAppPolicy.isPrivacyBlocked(appName: name, bundleID: bid, userExcludedApps: excludedAppNames) {
            return false
        }

        let appEl = AXUIElementCreateApplication(front.processIdentifier)
        AXUIElementSetMessagingTimeout(appEl, 0.20)
        var winRef: CFTypeRef?
        guard AXUIElementCopyAttributeValue(appEl, kAXFocusedWindowAttribute as CFString, &winRef) == .success,
              let winRef else {
            return false
        }
        let win = winRef as! AXUIElement
        AXUIElementSetMessagingTimeout(win, 0.20)

        // Never touch native macOS Spaces full-screen windows
        var fsRef: CFTypeRef?
        if AXUIElementCopyAttributeValue(win, "AXFullScreen" as CFString, &fsRef) == .success,
           let isFS = fsRef as? Bool, isFS {
            return false
        }

        if let cur = frameAttr(win) {
            // Skip if window already fills >= 85% of the visible screen in both dimensions
            if cur.width >= visibleBoundsTopLeft.width * 0.85, cur.height >= visibleBoundsTopLeft.height * 0.85 { return false }
            // Or fills a half or a corner: it was put there.
            for side in WindowArranger.Layout.allCases where WindowArranger.fits(cur, side.frame(in: visibleBoundsTopLeft)) { return false }
        }

        LiveWindow.set(visibleBoundsTopLeft, window: win, app: appEl)
        return true
    }
}
