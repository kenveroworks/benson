import AppKit
import Combine
import SwiftUI

/// Fully non-activating, click-through overlay panel so Benson's transparent HUD canvas never steals focus.
private final class HUDPassthroughPanel: NSPanel {
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }

    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect {
        frameRect
    }
}

/// Skydive-inspired click-through transparent desktop overlay (multi-monitor aware):
/// - Pure-black rounded Skydive reply card with smooth typewriter reveal (~200 chars/sec)
/// - Organic thin Apple-Pencil-style hand-drawn vector annotations & pure-black callout chips
/// - C10 Interactive "Guide Me" pulsing step ring + arrow + step badge
/// - C11a Visual Pre-Flight amber spotlight bounding box over confirmation targets
/// - C17a Live Stealth on Screen Share (`sharingType = .none / .readOnly`)
/// - Zero-lag lockstep custom Jarvis cursor isolated into its own `CursorOverlayState` layer
/// - Automatic `orderOut(nil)` when a display's overlay is empty (frees ~25–60 MB WindowServer VRAM per display!)
@MainActor
public final class HUDOverlayController {
    public static let shared = HUDOverlayController()

    private struct ScreenPanelEntry {
        let panel: NSPanel
        let cgFrame: CGRect
        let notchHeight: CGFloat
        let ink: InkPageStore
    }

    /// Optional callback fired when the pointer enters or leaves the interactive reply card (for hover-to-pause).
    public var onReplyHoverChanged: (@MainActor (Bool) -> Void)?

    private var panels: [ScreenPanelEntry] = []
    private var replyPanel: HUDPassthroughPanel?
    private var replyHideTask: Task<Void, Never>?
    private var measuredReplyCardSize: CGSize = .zero
    private var measuredReplyCharCount: Int = 0
    private var lastSampledReplyRect: CGRect?
    private var hasLockedReplySurface: Bool = false
    private var lockedReplyBaseText: String = ""
    private var isReplyHovered: Bool = false
    /// Where the card was placed last, on its display.
    private var lastReplyRect: CGRect?
    private let inkHandle = InkHandle()
    private var replyDodgeDepth: Int = 0
    private var primaryScreenHeight: CGFloat = 0
    private var observer: NSObjectProtocol?
    private var appSwitchObserver: NSObjectProtocol?
    private var spaceChangeObserver: NSObjectProtocol?
    private var lastActiveBundleID: String = ""
    private var cancellables: Set<AnyCancellable> = []
    private var hideTasks: [Int: Task<Void, Never>] = [:]
    private weak var boundAppState: AppState?

    private static let replyShadowPad: CGFloat = 36
    /// The reply card is always the top bar's width: it no longer hugs short replies or widens as text
    /// streams in.
    private static let replyMaxCardWidth: CGFloat = StatusPillController.compactBarWidth
    /// A long text in its window, with a tip and a button under it.
    private static let replyMaxCardHeight: CGFloat = 420

    private init() {}

    public func start(appState: AppState) {
        if boundAppState !== appState {
            replyHideTask?.cancel()
            replyHideTask = nil
            replyPanel?.orderOut(nil)
            replyPanel?.close()
            replyPanel = nil
            measuredReplyCardSize = .zero
            measuredReplyCharCount = 0
            lastSampledReplyRect = nil
            hasLockedReplySurface = false
            lockedReplyBaseText = ""
            replyDodgeDepth = 0
            if isReplyHovered {
                isReplyHovered = false
                onReplyHoverChanged?(false)
            }
        }
        boundAppState = appState
        rebuildOverlays(appState: appState)

        cancellables.removeAll()
        inkHandle.sheet = { [weak self] in self?.inkSheet(at: $0) }
        appState.$drawings.combineLatest(appState.$areDrawingsAway).map { !$0.isEmpty && !$1 }.removeDuplicates()
            .sink { [weak self] in self?.inkHandle.follow(appState, isNeeded: $0) }
            .store(in: &cancellables)
        appState.$drawings.combineLatest(appState.$areDrawingsAway).map { $1 ? [] : $0 }
            .combineLatest(appState.$pendingConfirmation)
            .combineLatest(CursorOverlayState.shared.$agentCursorPoint)
            .combineLatest(GuideModeController.shared.$activeSteps, GuideModeController.shared.$currentStepIndex)
            .combineLatest(ElementHintSession.shared.$activeHints)
            .sink { [weak self] combinedAll, activeHints in
                let (combined, steps, stepIdx) = combinedAll
                let ((drawings, pendingConfirm), cursorPoint) = combined
                let currentGuide = (stepIdx >= 0 && stepIdx < steps.count) ? steps[stepIdx] : nil
                self?.syncPanelVisibility(
                    drawings: drawings,
                    pendingConfirm: pendingConfirm,
                    cursorPoint: cursorPoint,
                    guideStep: currentGuide,
                    elementHints: activeHints
                )
            }
            .store(in: &cancellables)

        // Compact interactive reply card panel lives independently from full-screen drawing overlays
        // so text-only replies never wake a full-screen 5K backing store or block clicks elsewhere.
        appState.$drawings.combineLatest(appState.$areDrawingsAway).map { $1 ? [] : $0 }
            .combineLatest(
                appState.$replyText, appState.$replyAnchorPoint,
                // The next reply waits until the card with the question is gone.
                appState.$pendingConfirmation.combineLatest(appState.$answeredQuestion).map { $0 ?? $1 }
            )
            .combineLatest(appState.$replyAvoidRect, appState.$isReplyOnlySpoken)
            .combineLatest(GuideModeController.shared.$activeSteps, GuideModeController.shared.$currentStepIndex)
            .sink { [weak self] combinedReply, steps, stepIdx in
                let (replyState, replyAvoidRect, isReplyOnlySpoken) = combinedReply
                let (drawings, replyText, replyAnchor, pendingConfirm) = replyState
                let guideActive = !steps.isEmpty && stepIdx >= 0 && stepIdx < steps.count
                self?.syncReplyPanel(
                    appState: appState,
                    drawings: drawings,
                    replyText: isReplyOnlySpoken ? nil : replyText,
                    replyAnchor: replyAnchor,
                    replyAvoidRect: replyAvoidRect,
                    pendingConfirm: pendingConfirm,
                    guideActive: guideActive
                )
            }
            .store(in: &cancellables)

        appState.$topBarPositions
            .dropFirst()
            .receive(on: RunLoop.main)
            .sink { [weak self] _ in
                self?.topBarDidMove()
            }
            .store(in: &cancellables)

        appState.$phase
            .combineLatest(appState.$isScreenRecording, appState.$screenRecordingCountdown, appState.$canUndoLastTask)
            .combineLatest(appState.$backgroundPiPThumbnail, appState.$isSessionAwake)
            .dropFirst()
            .receive(on: RunLoop.main)
            .sink { [weak self] _, _, _ in
                guard let self, appState.replyText != nil else { return }
                self.syncReplyPanelFromCurrentState(appState: appState)
            }
            .store(in: &cancellables)

        // What is dropped on the bar takes the place next to it.
        BarDrop.shared.$items
            .combineLatest(BarDrop.shared.$inUse)
            .dropFirst()
            .receive(on: RunLoop.main)
            .sink { [weak self] _, _ in
                guard let self, appState.replyText != nil else { return }
                self.syncReplyPanelFromCurrentState(appState: appState)
            }
            .store(in: &cancellables)

        // C17a: Live Stealth on Screen Share sharingType toggle
        appState.$stealthOnScreenShare
            .sink { [weak self] stealth in
                guard let self else { return }
                let sharing: NSWindow.SharingType = stealth ? .none : .readOnly
                for entry in self.panels {
                    entry.panel.sharingType = sharing
                }
                self.replyPanel?.sharingType = sharing
            }
            .store(in: &cancellables)

        if observer == nil {
            observer = NotificationCenter.default.addObserver(
                forName: NSApplication.didChangeScreenParametersNotification,
                object: nil,
                queue: .main
            ) { [weak self] _ in
                Task { @MainActor in
                    self?.rebuildOverlays(appState: appState)
                }
            }
        }

        // Clear app-specific ephemeral drawings whenever the user switches to a different app or macOS Space
        // so annotations drawn over Brave never linger floating on top of Terminal or the Desktop!
        lastActiveBundleID = NSWorkspace.shared.frontmostApplication?.bundleIdentifier ?? ""
        if appSwitchObserver == nil {
            appSwitchObserver = NSWorkspace.shared.notificationCenter.addObserver(
                forName: NSWorkspace.didActivateApplicationNotification,
                object: nil,
                queue: .main
            ) { [weak self] note in
                let activatedBundle = (note.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication)?.bundleIdentifier ?? ""
                Task { @MainActor in
                    guard let self else { return }
                    let selfBundle = Bundle.main.bundleIdentifier ?? ""
                    guard !activatedBundle.isEmpty, activatedBundle != selfBundle else { return }
                    if !self.lastActiveBundleID.isEmpty && activatedBundle != self.lastActiveBundleID {
                        if !appState.drawings.isEmpty, !DrawingsOnScreen.isPicture(appState.drawings) {
                            appState.clearEphemeralDrawings()
                        }
                        if appState.pendingConfirmation == nil && appState.replyAnchorPoint != nil {
                            appState.dismissReply()
                        }
                    }
                    self.lastActiveBundleID = activatedBundle
                }
            }
        }
        if spaceChangeObserver == nil {
            spaceChangeObserver = NSWorkspace.shared.notificationCenter.addObserver(
                forName: NSWorkspace.activeSpaceDidChangeNotification,
                object: nil,
                queue: .main
            ) { _ in
                Task { @MainActor in
                    appState.handleWorkspaceAppChanged()
                    if appState.pendingConfirmation == nil && appState.replyAnchorPoint != nil {
                        appState.dismissReply()
                    }
                }
            }
        }
    }

    /// The ink on the display at `p`, unless the bar or a reply is there.
    private func inkSheet(at p: CGPoint) -> InkHandle.Sheet? {
        guard let entry = panels.first(where: { $0.cgFrame.contains(p) }) else { return nil }
        let local = CGPoint(x: p.x - entry.cgFrame.minX, y: p.y - entry.cgFrame.minY)
        if barRectLocal(on: entry.cgFrame)?.rect.contains(local) == true { return nil }
        if let replyPanel, replyPanel.isVisible, replyPanel.frame.insetBy(dx: Self.replyShadowPad, dy: Self.replyShadowPad).contains(CGPoint(x: p.x, y: primaryScreenHeight - p.y)) { return nil }
        return .init(ink: entry.ink, screen: entry.cgFrame)
    }

    public func rebuildOverlays(appState: AppState) {
        for task in hideTasks.values { task.cancel() }
        hideTasks.removeAll()
        for entry in panels {
            entry.panel.orderOut(nil)
            entry.panel.close()
        }
        panels.removeAll()

        let screens = NSScreen.screens
        guard !screens.isEmpty else {
            primaryScreenHeight = 0
            replyHideTask?.cancel()
            replyHideTask = nil
            replyPanel?.orderOut(nil)
            return
        }
        let primaryHeight = screens[0].frame.height
        primaryScreenHeight = primaryHeight

        let allCGFrames: [CGRect] = screens.map { screen in
            CGRect(
                x: screen.frame.origin.x,
                y: primaryHeight - screen.frame.origin.y - screen.frame.height,
                width: screen.frame.width,
                height: screen.frame.height
            )
        }

        for (idx, screen) in screens.enumerated() {
            let panel = HUDPassthroughPanel(
                contentRect: screen.frame,
                styleMask: [.borderless, .nonactivatingPanel],
                backing: .buffered,
                defer: false
            )
            panel.level = .statusBar
            panel.sharingType = appState.stealthOnScreenShare ? .none : .readOnly
            panel.backgroundColor = .clear
            panel.isOpaque = false
            panel.hasShadow = false
            panel.ignoresMouseEvents = true
            panel.setAccessibilityElement(false)
            panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
            panel.isReleasedWhenClosed = false

            // Convert AppKit bottom-left screen frame into CGEvent / ScreenCaptureKit top-left global coords
            let cgFrame = allCGFrames[idx]

            let ink = InkPageStore()
            ink.bar = { [weak self] in self?.barRectLocal(on: cgFrame)?.rect }
            let view = HUDCanvasView(
                appState: appState,
                cgScreenFrame: cgFrame,
                allCGScreenFrames: allCGFrames,
                notchHeight: screen.safeAreaInsets.top,
                showReplyPill: idx == 0,
                inkPages: ink
            )
            let host = NSHostingView(rootView: view)
            host.frame = NSRect(origin: .zero, size: screen.frame.size)
            host.autoresizingMask = [.width, .height]
            panel.contentView = host
            // Keep panels ordered out when idle so macOS WindowServer holds 0 VRAM backing store!
            panels.append(ScreenPanelEntry(panel: panel, cgFrame: cgFrame, notchHeight: screen.safeAreaInsets.top, ink: ink))
        }

        syncPanelVisibility(
            drawings: appState.drawingsInSight,
            pendingConfirm: appState.pendingConfirmation,
            cursorPoint: CursorOverlayState.shared.agentCursorPoint,
            guideStep: GuideModeController.shared.currentStep,
            elementHints: ElementHintSession.shared.activeHints
        )
        syncReplyPanelFromCurrentState(appState: appState)
    }

    /// Parses inline-only Markdown (bold, italic, inline code, strikethrough) while stripping every `.link` attribute
    /// so untrusted screen/web content can never inject clickable links into the reply card.
    public nonisolated static func safeMarkdownAttributedString(from text: String) -> AttributedString {
        guard var attr = try? AttributedString(
            markdown: text,
            options: AttributedString.MarkdownParsingOptions(
                interpretedSyntax: .inlineOnlyPreservingWhitespace
            )
        ) else {
            return AttributedString(text)
        }
        let linkRanges = attr.runs.compactMap { $0.link != nil ? $0.range : nil }
        for range in linkRanges {
            attr[range].link = nil
        }
        return attr
    }

    internal nonisolated static func plainTextForMeasurement(_ text: String) -> String {
        guard text.contains("*") || text.contains("_") || text.contains("`") || text.contains("[") || text.contains("~") else {
            return text
        }
        return String(safeMarkdownAttributedString(from: text).characters)
    }

    /// Synchronously determines whether a reply card body will exceed `maxBodyHeight` at `maxCardWidth`,
    /// avoiding async `GeometryReader`/`PreferenceKey` loops that can lock short cards at the max height.
    public static func shouldScrollReplyBody(
        text: String,
        maxCardWidth: CGFloat = StatusPillController.compactBarWidth,
        maxBodyHeight: CGFloat = 280
    ) -> Bool {
        shouldScrollReplyBody(
            measuredText: plainTextForMeasurement(text),
            maxCardWidth: maxCardWidth,
            maxBodyHeight: maxBodyHeight
        )
    }

    /// Same check on text that has already been reduced to plain characters by `plainTextForMeasurement`.
    internal static func shouldScrollReplyBody(
        measuredText: String,
        maxCardWidth: CGFloat,
        maxBodyHeight: CGFloat
    ) -> Bool {
        guard !measuredText.isEmpty else { return false }
        let isCompactSingleLine = measuredText.count <= 44 && !measuredText.contains("\n")
        if isCompactSingleLine { return false }

        let innerWidth = max(1, maxCardWidth - 32)
        let constraint = CGSize(width: innerWidth, height: .greatestFiniteMagnitude)
        let style = NSMutableParagraphStyle()
        style.lineSpacing = 2.5
        style.lineBreakMode = .byWordWrapping

        let font = NSFont.systemFont(ofSize: 13.8, weight: .medium)
        let attr = NSAttributedString(string: measuredText, attributes: [.font: font, .paragraphStyle: style])
        let height = ceil(attr.boundingRect(with: constraint, options: [.usesLineFragmentOrigin, .usesFontLeading], context: nil).height)
        return height > maxBodyHeight
    }

    /// Synchronously estimates the rendered reply card size before SwiftUI's first layout pass so
    /// the floating panel opens at its final height and samples surface contrast behind the exact card rect.
    internal static func estimatedReplyCardSize(
        for text: String,
        maxCardWidth: CGFloat = StatusPillController.compactBarWidth,
        maxBodyHeight: CGFloat = 280,
        hasAction: Bool = false,
        tip: String? = nil
    ) -> CGSize {
        let measuredText = plainTextForMeasurement(text)
        guard !measuredText.isEmpty else { return CGSize(width: maxCardWidth, height: 40) }
        let isCompactSingleLine = measuredText.count <= 44 && !measuredText.contains("\n") && !hasAction && tip == nil
        let hPad: CGFloat = isCompactSingleLine ? 28 : 32
        let vPad: CGFloat = isCompactSingleLine ? 17 : 24
        let innerWidth = max(1, maxCardWidth - hPad)
        let style = NSMutableParagraphStyle()
        style.lineSpacing = 2.5
        style.lineBreakMode = .byWordWrapping
        let font = NSFont.systemFont(ofSize: 13.8, weight: .medium)
        let attr = NSAttributedString(string: measuredText, attributes: [.font: font, .paragraphStyle: style])
        let rect = attr.boundingRect(
            with: CGSize(width: innerWidth, height: .greatestFiniteMagnitude),
            options: [.usesLineFragmentOrigin, .usesFontLeading],
            context: nil
        )
        let bodyH = min(maxBodyHeight, ceil(rect.height))
        let extraActionH: CGFloat = hasAction ? 28 : 0
        // The line above it and the space around both.
        let tipH = tip.map { tip in
            17 + ceil(NSAttributedString(string: tip, attributes: [.font: NSFont.systemFont(ofSize: TypewriterReplyCardView.tipSize), .paragraphStyle: style])
                .boundingRect(with: CGSize(width: innerWidth, height: .greatestFiniteMagnitude), options: [.usesLineFragmentOrigin, .usesFontLeading], context: nil).height)
        } ?? 0
        let w = maxCardWidth
        let h = min(replyMaxCardHeight, max(34, bodyH + vPad + extraActionH + tipH))
        return CGSize(width: w, height: h)
    }

    private var visibleReplyCGFrame: CGRect? {
        guard let panel = replyPanel, panel.isVisible else { return nil }
        let primaryH = primaryScreenHeight > 0
            ? primaryScreenHeight
            : (NSScreen.screens.first?.frame.height ?? 0)
        guard primaryH > 0 else { return nil }
        let f = panel.frame
        let pad = Self.replyShadowPad
        return CGRect(
            x: f.origin.x + pad,
            y: primaryH - f.origin.y - f.height + pad,
            width: max(1, f.width - pad * 2),
            height: max(1, f.height - pad * 2)
        )
    }

    /// True if a global macOS top-left point lands on (or within `padding` of) the visible reply panel.
    public func overlapsReplyPanel(_ pt: CGPoint, padding: CGFloat = 24) -> Bool {
        guard let rect = visibleReplyCGFrame else { return false }
        return rect.insetBy(dx: -padding, dy: -padding).contains(pt)
    }

    /// Instantly makes the reply panel click-through while executing `body` if `point` overlaps it,
    /// restoring interactivity in `defer` when a reply is still visible.
    public func withTemporaryDodge<T>(
        for point: CGPoint,
        padding: CGFloat = 24,
        _ body: @MainActor () async -> T
    ) async -> T {
        guard overlapsReplyPanel(point, padding: padding),
              let panel = replyPanel, panel.isVisible else {
            return await body()
        }
        replyDodgeDepth += 1
        panel.ignoresMouseEvents = true
        defer {
            replyDodgeDepth = max(0, replyDodgeDepth - 1)
            if replyDodgeDepth == 0,
               let currentPanel = self.replyPanel,
               currentPanel.isVisible,
               let state = self.boundAppState,
               state.pendingConfirmation == nil,
               !(state.replyCardText?.isEmpty ?? true) {
                currentPanel.ignoresMouseEvents = false
            }
        }
        return await body()
    }

    /// Converts a screen-local top-left center coordinate into an AppKit global bottom-left `NSRect`
    /// padded symmetrically by `shadowPad` so the card's drop shadow is never clipped by the panel bounds.
    public nonisolated static func replyPanelAppKitFrame(
        localCenter: CGPoint,
        in cgScreenFrame: CGRect,
        cardSize: CGSize,
        primaryScreenHeight: CGFloat,
        shadowPad: CGFloat = 20
    ) -> NSRect {
        let panelW = ceil(max(1, cardSize.width)) + shadowPad * 2
        let panelH = ceil(max(1, cardSize.height)) + shadowPad * 2
        let cgCenterX = cgScreenFrame.minX + localCenter.x
        let cgCenterY = cgScreenFrame.minY + localCenter.y
        let originX = (cgCenterX - panelW * 0.5).rounded()
        let originY = (primaryScreenHeight - cgCenterY - panelH * 0.5).rounded()
        return NSRect(x: originX, y: originY, width: panelW, height: panelH)
    }

    private func ensureReplyPanel(appState: AppState) -> HUDPassthroughPanel {
        if let existing = replyPanel { return existing }
        let initialSize = NSSize(
            width: Self.replyMaxCardWidth + Self.replyShadowPad * 2,
            height: 110 + Self.replyShadowPad * 2
        )
        let panel = HUDPassthroughPanel(
            contentRect: NSRect(origin: .zero, size: initialSize),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        panel.level = .statusBar
        panel.sharingType = appState.stealthOnScreenShare ? .none : .readOnly
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hasShadow = false
        panel.ignoresMouseEvents = false
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        panel.isReleasedWhenClosed = false

        let rootView = HUDReplyPanelView(
            appState: appState,
            maxCardWidth: Self.replyMaxCardWidth,
            maxCardHeight: Self.replyMaxCardHeight,
            onHoverChanged: { [weak self] hovering in
                self?.handleReplyHoverChanged(hovering)
            },
            onSizeChanged: { [weak self] size in
                Task { @MainActor in
                    self?.handleReplyCardSizeChanged(size)
                }
            }
        )
        let host = NSHostingView(rootView: rootView)
        host.sizingOptions = []
        host.frame = NSRect(origin: .zero, size: initialSize)
        host.autoresizingMask = [.width, .height]
        panel.contentView = host
        self.replyPanel = panel
        return panel
    }

    private func handleReplyHoverChanged(_ hovering: Bool) {
        // Every move on it is passed on: the first one after it came up is what holds it.
        guard hovering || isReplyHovered else { return }
        isReplyHovered = hovering
        onReplyHoverChanged?(hovering)
    }

    private func handleReplyCardSizeChanged(_ size: CGSize) {
        let clamped = CGSize(
            width: min(Self.replyMaxCardWidth, max(1, size.width)),
            height: min(Self.replyMaxCardHeight, max(1, size.height))
        )
        guard abs(clamped.width - measuredReplyCardSize.width) > 0.5
            || abs(clamped.height - measuredReplyCardSize.height) > 0.5 else {
            return
        }
        measuredReplyCardSize = clamped
        measuredReplyCharCount = boundAppState?.replyText?.count ?? 0
        if let appState = boundAppState {
            syncReplyPanelFromCurrentState(appState: appState)
        }
    }

    private func syncReplyPanelFromCurrentState(appState: AppState) {
        syncReplyPanel(
            appState: appState,
            drawings: appState.drawingsInSight,
            replyText: appState.replyCardText,
            replyAnchor: appState.replyAnchorPoint,
            replyAvoidRect: appState.replyAvoidRect,
            pendingConfirm: appState.questionOnScreen,
            guideActive: GuideModeController.shared.isActive
        )
    }

    private func contextualReplyPosition(
        for globalAnchor: CGPoint,
        in entry: ScreenPanelEntry,
        drawings: [HUDDrawing],
        cardSize: CGSize
    ) -> CGPoint {
        let expanded = entry.cgFrame.insetBy(dx: -80, dy: -80)
        let localDrawings = drawings.map(\.placed).filter { expanded.intersects(HUDCanvasView.globalBoundingRect(for: $0)) }
        var union: CGRect?
        if let first = localDrawings.first {
            var u = HUDCanvasView.drawingRectLocal(for: first, in: entry.cgFrame)
            for item in localDrawings.dropFirst() {
                u = u.union(HUDCanvasView.drawingRectLocal(for: item, in: entry.cgFrame))
            }
            union = u
        }
        let anchorLocal = CGPoint(
            x: globalAnchor.x - entry.cgFrame.minX,
            y: globalAnchor.y - entry.cgFrame.minY
        )
        return HUDCanvasView.clampedReplyCenter(
            union: union,
            anchorLocal: anchorLocal,
            cardSize: cardSize,
            screenSize: entry.cgFrame.size,
            notchHeight: entry.notchHeight
        )
    }

    private func syncReplyPanel(
        appState: AppState,
        drawings: [HUDDrawing],
        replyText: String?,
        replyAnchor: CGPoint?,
        replyAvoidRect: CGRect? = nil,
        pendingConfirm: PendingConfirmation?,
        guideActive: Bool
    ) {
        let hasReply = (pendingConfirm == nil) && !(replyText?.isEmpty ?? true)
        let targetEntry: ScreenPanelEntry?
        var isAnchoredOnTarget = false
        if hasReply, !panels.isEmpty {
            if let anchor = replyAnchor,
               let match = panels.first(where: { $0.cgFrame.contains(anchor) }) {
                targetEntry = match
                isAnchoredOnTarget = true
            } else if HUDCanvasView.shouldShowBottomCenterFallback(
                anchor: replyAnchor,
                allScreenFrames: panels.map(\.cgFrame),
                isPrimaryScreen: true
            ) {
                // Unanchored replies follow the top bar to its display.
                targetEntry = barEntry() ?? panels[0]
            } else {
                targetEntry = nil
            }
        } else {
            targetEntry = nil
        }

        guard let entry = targetEntry else {
            if isReplyHovered {
                isReplyHovered = false
                onReplyHoverChanged?(false)
            }
            guard let panel = replyPanel, panel.isVisible else {
                measuredReplyCardSize = .zero
                measuredReplyCharCount = 0
                lastSampledReplyRect = nil
                hasLockedReplySurface = false
                lockedReplyBaseText = ""
                return
            }
            // Immediately release mouse events so fading reply cards never intercept clicks.
            panel.ignoresMouseEvents = true
            if pendingConfirm != nil {
                replyHideTask?.cancel()
                replyHideTask = nil
                panel.orderOut(nil)
                measuredReplyCardSize = .zero
                measuredReplyCharCount = 0
                lastSampledReplyRect = nil
                hasLockedReplySurface = false
                lockedReplyBaseText = ""
            } else if replyHideTask == nil {
                replyHideTask = Task { @MainActor [weak self] in
                    try? await Task.sleep(nanoseconds: 280_000_000)
                    guard !Task.isCancelled, let self, let state = self.boundAppState else { return }
                    self.replyHideTask = nil
                    let stillHasReply = (state.questionOnScreen == nil) && !(state.replyCardText?.isEmpty ?? true)
                    if !stillHasReply {
                        self.replyPanel?.orderOut(nil)
                        self.measuredReplyCardSize = .zero
                        self.measuredReplyCharCount = 0
                        self.lastSampledReplyRect = nil
                        self.hasLockedReplySurface = false
                        self.lockedReplyBaseText = ""
                    }
                }
            }
            return
        }

        replyHideTask?.cancel()
        replyHideTask = nil

        let currentReply = replyText ?? ""
        let isContinuation = !lockedReplyBaseText.isEmpty
            && (currentReply.hasPrefix(lockedReplyBaseText) || lockedReplyBaseText.hasPrefix(currentReply))
        if !isContinuation {
            hasLockedReplySurface = false
            lockedReplyBaseText = currentReply
            measuredReplyCardSize = .zero
            measuredReplyCharCount = 0
        } else {
            lockedReplyBaseText = currentReply
            // Allow a growing streamed reply to widen cleanly past an earlier narrow single-line width.
            if currentReply.count > measuredReplyCharCount && measuredReplyCardSize.width < Self.replyMaxCardWidth - 4 {
                measuredReplyCardSize = .zero
            }
        }

        let hasAction = (appState.replyActionLabel?.isEmpty == false) && appState.replyAction != nil
        let cardSize = (measuredReplyCardSize.width > 1 && measuredReplyCardSize.height > 1)
            ? measuredReplyCardSize
            : Self.estimatedReplyCardSize(for: currentReply, maxCardWidth: Self.replyMaxCardWidth, hasAction: hasAction, tip: appState.replyTip)

        var localCenter: CGPoint
        var inTheWay = entry.ink.page(for: HUDCanvasView.drawings(drawings, on: entry.cgFrame), in: entry.cgFrame, notchHeight: entry.notchHeight).areas
        if isAnchoredOnTarget, let anchor = replyAnchor {
            localCenter = contextualReplyPosition(for: anchor, in: entry, drawings: drawings, cardSize: cardSize)
        } else {
            let statusActive = HUDCanvasView.isStatusWidgetActive(appState: appState, guideActive: guideActive)
            let undoOnly = StatusPillController.showsUndoChipOnly(
                phase: appState.phase,
                canUndoLastTask: appState.canUndoLastTask,
                hasPendingConfirmation: pendingConfirm != nil,
                isScreenRecording: appState.isScreenRecording,
                recordingCountdown: appState.screenRecordingCountdown,
                isGuideActive: guideActive,
                errorPillLabel: appState.errorPillLabel,
                pausedByUserTakeover: appState.pausedByUserTakeover
            )
            let openMicActive = StatusPillController.showsOpenMicIndicator(
                phase: appState.phase,
                isSessionAwake: appState.isSessionAwake,
                isListeningEnabled: appState.isWakeListeningEnabled && !appState.isMuted,
                isPausedForLock: appState.isListeningPausedForLock,
                hasOtherPillContent: StatusPillController.hasBlockingPillContent(
                    phase: appState.phase,
                    hasPendingConfirmation: pendingConfirm != nil,
                    isScreenRecording: appState.isScreenRecording,
                    recordingCountdown: appState.screenRecordingCountdown,
                    canUndoLastTask: appState.canUndoLastTask,
                    errorPillLabel: appState.errorPillLabel,
                    pausedByUserTakeover: appState.pausedByUserTakeover,
                    isGuideActive: guideActive
                )
            )
            let desiredTop = HUDCanvasView.topReplyOffset(
                notchHeight: entry.notchHeight,
                statusWidgetActive: statusActive,
                hasBackgroundPiP: appState.backgroundPiPThumbnail != nil,
                openMicIndicatorActive: openMicActive,
                undoChipOnly: undoOnly,
                persistentBarVisible: RestingTypeBarSettings.isEnabled() && appState.isWakeListeningEnabled
            )
            let typingLineLocal: CGRect? = replyAvoidRect.flatMap { rect in
                let local = CGRect(
                    x: rect.minX - entry.cgFrame.minX,
                    y: rect.minY - entry.cgFrame.minY,
                    width: rect.width,
                    height: rect.height
                )
                return local.intersects(CGRect(origin: .zero, size: entry.cgFrame.size)) ? local : nil
            }
            // Below the bar (or above it when the bar sits in the lower half), centered on it.
            var preferred: CGPoint?
            if let bar = barRectLocal(on: entry.cgFrame) {
                let barVisible = statusActive || openMicActive || RestingTypeBarSettings.isEnabled()
                preferred = HUDCanvasView.barAnchoredReplyCenter(
                    barRectLocal: bar.rect,
                    opensAbove: bar.opensAbove,
                    barVisible: barVisible,
                    extraClearance: !BarDrop.shared.shown.isEmpty ? DropTray.size(BarDrop.shared.shown).height + 6
                        : (statusActive && appState.backgroundPiPThumbnail != nil && !undoOnly) ? 134 : 0,
                    cardSize: cardSize,
                    screenSize: entry.cgFrame.size,
                    notchHeight: entry.notchHeight
                )
            }
            localCenter = HUDCanvasView.unanchoredReplyCenter(
                typingLineLocal: typingLineLocal,
                cardSize: cardSize,
                screenSize: entry.cgFrame.size,
                notchHeight: entry.notchHeight,
                desiredTop: desiredTop,
                preferredCenter: preferred
            )
            if !inTheWay.isEmpty, let line = typingLineLocal { inTheWay.append(line.insetBy(dx: -10, dy: -5)) }
        }
        if let image = ImageWindow.shared.smallFrame, let primaryH = currentPrimaryHeight {
            inTheWay.append(CGRect(x: image.minX - entry.cgFrame.minX, y: primaryH - image.maxY - entry.cgFrame.minY, width: image.width, height: image.height))
        }
        if !inTheWay.isEmpty {
            if let bar = barRectLocal(on: entry.cgFrame) { inTheWay.append(bar.rect) }
            localCenter = HUDCanvasView.replyCenter(
                near: localCenter, clearOf: inTheWay, cardSize: cardSize, last: isContinuation ? lastReplyRect : nil,
                area: CGRect(x: 8, y: max(entry.notchHeight, 26) + 8, width: entry.cgFrame.width - 16, height: entry.cgFrame.height - max(entry.notchHeight, 26) - 16))
        }
        lastReplyRect = CGRect(x: localCenter.x - cardSize.width / 2, y: localCenter.y - cardSize.height / 2, width: cardSize.width, height: cardSize.height)

        let primaryH = primaryScreenHeight > 0
            ? primaryScreenHeight
            : (NSScreen.screens.first?.frame.height ?? entry.cgFrame.height)
        let targetFrame = Self.replyPanelAppKitFrame(
            localCenter: localCenter,
            in: entry.cgFrame,
            cardSize: cardSize,
            primaryScreenHeight: primaryH,
            shadowPad: Self.replyShadowPad
        )

        let cardCGRect = CGRect(
            x: entry.cgFrame.minX + localCenter.x - cardSize.width * 0.5,
            y: entry.cgFrame.minY + localCenter.y - cardSize.height * 0.5,
            width: cardSize.width,
            height: cardSize.height
        )
        // Lock dark/light contrast ONCE synchronously before showing the reply so a visible card never flips mid-display.
        if !hasLockedReplySurface {
            hasLockedReplySurface = true
            lastSampledReplyRect = cardCGRect
            appState.refreshReplySurfaceLuminance(in: cardCGRect)
        }

        let panel = ensureReplyPanel(appState: appState)
        panel.sharingType = appState.stealthOnScreenShare ? .none : .readOnly
        panel.ignoresMouseEvents = (replyDodgeDepth > 0)
        if panel.frame != targetFrame {
            panel.setFrame(targetFrame, display: true)
        }
        if !panel.isVisible {
            panel.comeForward()
        }
    }

    /// The overlay entry for the display the top bar is on.
    private func barEntry() -> ScreenPanelEntry? {
        guard let anchor = StatusPillController.shared.currentAnchor(), let primaryH = currentPrimaryHeight else { return nil }
        let center = CGPoint(x: anchor.barFrame.midX, y: primaryH - anchor.barFrame.midY)
        return panels.first(where: { $0.cgFrame.contains(center) })
    }

    /// The top bar's resting rect in a display's local (top-left) coordinates, if it is on that display.
    private func barRectLocal(on screen: CGRect) -> (rect: CGRect, opensAbove: Bool)? {
        guard let anchor = StatusPillController.shared.currentAnchor(), let primaryH = currentPrimaryHeight else { return nil }
        let global = CGRect(
            x: anchor.barFrame.minX,
            y: primaryH - anchor.barFrame.maxY,
            width: anchor.barFrame.width,
            height: anchor.barFrame.height
        )
        guard screen.contains(CGPoint(x: global.midX, y: global.midY)) else { return nil }
        return (global.offsetBy(dx: -screen.minX, dy: -screen.minY), anchor.opensAbove)
    }

    private var currentPrimaryHeight: CGFloat? {
        let h = primaryScreenHeight > 0 ? primaryScreenHeight : (NSScreen.screens.first?.frame.height ?? 0)
        return h > 0 ? h : nil
    }

    /// The top bar moved (dragged, reset, or to another display): an unanchored reply follows it.
    public func topBarDidMove() {
        guard let state = boundAppState, state.replyText != nil, state.replyAnchorPoint == nil else { return }
        syncReplyPanelFromCurrentState(appState: state)
    }

    private func screenNeedsVisibility(
        cgFrame: CGRect,
        drawings: [HUDDrawing],
        pendingConfirm: PendingConfirmation?,
        cursorPoint: CGPoint?,
        guideStep: GuideModeController.StepItem?,
        elementHints: [ElementHint] = []
    ) -> Bool {
        if let cursorPoint, cgFrame.contains(cursorPoint) {
            return true
        }
        if let guideStep, cgFrame.insetBy(dx: -80, dy: -80).contains(guideStep.center) {
            return true
        }
        if !elementHints.isEmpty,
           elementHints.contains(where: { cgFrame.insetBy(dx: -40, dy: -40).intersects($0.rect) }) {
            return true
        }
        if let targetRect = pendingConfirm?.targetRect,
           cgFrame.insetBy(dx: -40, dy: -40).intersects(targetRect) {
            return true
        }
        if !drawings.isEmpty {
            let expanded = cgFrame.insetBy(dx: -80, dy: -80)
            if drawings.contains(where: { expanded.intersects(HUDCanvasView.globalBoundingRect(for: $0)) }) {
                return true
            }
        }
        return false
    }

    private func syncPanelVisibility(
        drawings: [HUDDrawing],
        pendingConfirm: PendingConfirmation?,
        cursorPoint: CGPoint?,
        guideStep: GuideModeController.StepItem?,
        elementHints: [ElementHint] = []
    ) {
        for (idx, entry) in panels.enumerated() {
            let needsVisible = screenNeedsVisibility(
                cgFrame: entry.cgFrame,
                drawings: drawings,
                pendingConfirm: pendingConfirm,
                cursorPoint: cursorPoint,
                guideStep: guideStep,
                elementHints: elementHints
            )
            if needsVisible {
                hideTasks[idx]?.cancel()
                hideTasks[idx] = nil
                if !entry.panel.isVisible {
                    entry.panel.comeForward()
                }
            } else if entry.panel.isVisible && hideTasks[idx] == nil {
                // Allow spring fade-out transition (~320 ms) to finish cleanly before releasing VRAM backing store
                hideTasks[idx] = Task { @MainActor [weak self] in
                    try? await Task.sleep(nanoseconds: 360_000_000)
                    guard !Task.isCancelled, let self, idx < self.panels.count, let state = self.boundAppState else {
                        return
                    }
                    self.hideTasks[idx] = nil
                    let stillNeeded = self.screenNeedsVisibility(
                        cgFrame: self.panels[idx].cgFrame,
                        drawings: state.drawingsInSight,
                        pendingConfirm: state.pendingConfirmation,
                        cursorPoint: CursorOverlayState.shared.agentCursorPoint,
                        guideStep: GuideModeController.shared.currentStep,
                        elementHints: ElementHintSession.shared.activeHints
                    )
                    if !stillNeeded {
                        self.panels[idx].panel.orderOut(nil)
                    }
                }
            }
        }
    }
}

/// High-contrast `[1] [2] [3]` numbered disambiguation and on-demand element hint badges.
private struct HUDElementHintsLayerView: View {
    @ObservedObject var hintSession: ElementHintSession
    let cgScreenFrame: CGRect

    var body: some View {
        let localHints = hintSession.activeHints.filter {
            cgScreenFrame.insetBy(dx: -40, dy: -40).intersects($0.rect)
        }
        if !localHints.isEmpty {
            ZStack(alignment: .topLeading) {
                ForEach(localHints) { hint in
                    let localRect = CGRect(
                        x: hint.rect.minX - cgScreenFrame.minX,
                        y: hint.rect.minY - cgScreenFrame.minY,
                        width: max(18, hint.rect.width),
                        height: max(16, hint.rect.height)
                    )
                    let badgeX = min(max(localRect.minX + 12, 16), max(16, cgScreenFrame.width - 20))
                    let badgeY = min(max(localRect.minY + 10, 16), max(16, cgScreenFrame.height - 20))
                    ZStack {
                        RoundedRectangle(cornerRadius: 6, style: .continuous)
                            .stroke(Color.yellow.opacity(0.85), lineWidth: 1.5)
                            .frame(width: localRect.width + 4, height: localRect.height + 4)
                            .position(x: localRect.midX, y: localRect.midY)

                        Text("\(hint.number)")
                            .font(.system(size: 12, weight: .heavy, design: .rounded))
                            .foregroundStyle(Color.black)
                            .padding(.horizontal, 6)
                            .padding(.vertical, 2)
                            .background(
                                RoundedRectangle(cornerRadius: 6, style: .continuous)
                                    .fill(Color(red: 1.0, green: 0.85, blue: 0.22))
                                    .overlay(
                                        RoundedRectangle(cornerRadius: 6, style: .continuous)
                                            .stroke(Color.black.opacity(0.85), lineWidth: 1.2)
                                    )
                            )
                            .shadow(color: Color.black.opacity(0.45), radius: 4, y: 2)
                            .position(x: badgeX, y: badgeY)
                    }
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        }
    }
}

/// Dedicated cursor subview observing ONLY `CursorOverlayState` so 60 Hz cursor glides never redraw drawings or reply cards.
private struct HUDCursorLayerView: View {
    @ObservedObject var cursorState: CursorOverlayState
    let cgScreenFrame: CGRect

    var body: some View {
        if let cursor = cursorState.agentCursorPoint, cgScreenFrame.contains(cursor) {
            LockstepJarvisCursorView(clickTick: cursorState.agentCursorClickTick)
                .position(
                    x: cursor.x - cgScreenFrame.minX,
                    y: cursor.y - cgScreenFrame.minY
                )
        }
    }
}

/// C10: Dedicated Guide Mode subview observing ONLY `GuideModeController` so pulsing step rings never redraw other layers.
private struct HUDGuideStepLayerView: View {
    @ObservedObject var guideController: GuideModeController
    let cgScreenFrame: CGRect
    @State private var pulse = false

    var body: some View {
        if let step = guideController.currentStep,
           cgScreenFrame.insetBy(dx: -80, dy: -80).contains(step.center) {
            let localRect = CGRect(
                x: step.rect.minX - cgScreenFrame.minX,
                y: step.rect.minY - cgScreenFrame.minY,
                width: max(44, step.rect.width),
                height: max(36, step.rect.height)
            )
            let ringW = localRect.width + 18
            let ringH = localRect.height + 16
            let skyBlue = Color(red: 0.39, green: 0.70, blue: 1.0)
            let badgeAbove = localRect.minY > 96
            let badgeY = badgeAbove ? max(38, localRect.minY - 46) : min(cgScreenFrame.height - 46, localRect.maxY + 46)
            let arrowStart = CGPoint(x: localRect.midX, y: badgeAbove ? (badgeY + 18) : (badgeY - 18))
            let arrowEnd = CGPoint(x: localRect.midX, y: badgeAbove ? (localRect.minY - 8) : (localRect.maxY + 8))

            ZStack {
                // A ring in ink, pulsing
                InkCircleShape(id: step.id)
                    .fill(skyBlue.opacity(pulse ? 0.55 : 0.95))
                    .frame(width: ringW, height: ringH)
                    .scaleEffect(pulse ? 1.08 : 0.99)
                    .position(x: localRect.midX, y: localRect.midY)

                // Crisp directional arrow into the target
                InkArrowShape(start: arrowStart, end: arrowEnd, id: step.id)
                    .fill(skyBlue)

                // Pure-black floating step badge ("1/N · <label>")
                HStack(spacing: 7) {
                    Text(guideController.stepProgressLabel)
                        .font(.system(size: 12, weight: .bold, design: .rounded))
                        .foregroundStyle(skyBlue)
                    Text("·")
                        .font(.system(size: 12, weight: .bold))
                        .foregroundStyle(Color.white.opacity(0.45))
                    Text(step.label)
                        .font(.system(size: 13, weight: .medium))
                        .foregroundStyle(Color.white)
                        .lineLimit(2)
                }
                .padding(.horizontal, 13)
                .padding(.vertical, 7)
                .background(RoundedRectangle(cornerRadius: 14, style: .continuous).fill(Color.black))
                .shadow(color: Color.black.opacity(0.32), radius: 12, y: 4)
                .position(
                    x: min(max(localRect.midX, 130), max(130, cgScreenFrame.width - 130)),
                    y: badgeY
                )
            }
            .onAppear {
                pulse = false
                withAnimation(.easeInOut(duration: 1.05).repeatForever(autoreverses: true)) {
                    pulse = true
                }
            }
            .onChange(of: guideController.currentStepIndex) { _, _ in
                pulse = false
                withAnimation(.easeInOut(duration: 1.05).repeatForever(autoreverses: true)) {
                    pulse = true
                }
            }
        }
    }
}

/// C11a: Pulsing amber spotlight bounding box drawn directly over the screen target awaiting user confirmation.
private struct PreFlightSpotlightBoxView: View {
    let localRect: CGRect
    let summary: String
    @State private var pulse = false

    var body: some View {
        let amber = Color(red: 1.0, green: 0.70, blue: 0.25)
        let boxRect = CGRect(
            x: localRect.minX - 6,
            y: localRect.minY - 6,
            width: max(36, localRect.width + 12),
            height: max(28, localRect.height + 12)
        )
        ZStack {
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .fill(amber.opacity(pulse ? 0.14 : 0.06))
                .frame(width: boxRect.width, height: boxRect.height)
                .position(x: boxRect.midX, y: boxRect.midY)

            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .stroke(amber.opacity(pulse ? 0.98 : 0.62), style: StrokeStyle(lineWidth: 2.4, lineCap: .round, lineJoin: .round))
                .frame(width: boxRect.width, height: boxRect.height)
                .scaleEffect(pulse ? 1.02 : 0.995)
                .shadow(color: amber.opacity(0.45), radius: 10)
                .position(x: boxRect.midX, y: boxRect.midY)

            HStack(spacing: 6) {
                Image(systemName: "exclamationmark.triangle.fill")
                    .font(.system(size: 10.5, weight: .bold))
                    .foregroundStyle(amber)
                Text(summary)
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(amber)
                    .lineLimit(1)
            }
            .padding(.horizontal, 11)
            .padding(.vertical, 5.5)
            .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(Color.black))
            .shadow(color: Color.black.opacity(0.32), radius: 10, y: 4)
            .position(x: boxRect.midX, y: max(34, boxRect.minY - 18))
        }
        .onAppear {
            withAnimation(.easeInOut(duration: 0.85).repeatForever(autoreverses: true)) {
                pulse = true
            }
        }
    }
}

public struct HUDCanvasView: View {
    @ObservedObject var appState: AppState
    let cgScreenFrame: CGRect
    let allCGScreenFrames: [CGRect]
    let notchHeight: CGFloat
    let showReplyPill: Bool
    let inkPages: InkPageStore

    /// Returns true when the primary screen should display the default fallback reply card:
    /// either no anchor point was supplied, OR the anchor landed off-edge outside every connected display.
    public nonisolated static func shouldShowBottomCenterFallback(
        anchor: CGPoint?,
        allScreenFrames: [CGRect],
        isPrimaryScreen: Bool
    ) -> Bool {
        guard isPrimaryScreen else { return false }
        guard let anchor else { return true }
        return !allScreenFrames.contains { $0.contains(anchor) }
    }

    public nonisolated static let replyBottomSafe: CGFloat = 72

    static func isStatusWidgetActive(appState: AppState, guideActive: Bool) -> Bool {
        appState.phase == .listening
            || appState.phase == .thinking
            || appState.phase == .acting
            || appState.phase == .confirming
            || appState.isScreenRecording
            || (appState.screenRecordingCountdown ?? 0) > 0
            || appState.canUndoLastTask
            || guideActive
    }

    public nonisolated static func topReplyOffset(
        notchHeight: CGFloat,
        statusWidgetActive: Bool,
        hasBackgroundPiP: Bool,
        openMicIndicatorActive: Bool = false,
        undoChipOnly: Bool = false,
        persistentBarVisible: Bool = false
    ) -> CGFloat {
        let notch = max(notchHeight, 26)
        // The floating bar ends 46 pt below the menu bar; leave a 10 pt gap under it.
        if statusWidgetActive {
            if hasBackgroundPiP && !undoChipOnly {
                return notch + 190
            }
            return notch + 56
        }
        if openMicIndicatorActive || persistentBarVisible {
            return notch + 56
        }
        return notch + 16
    }

    private var statusWidgetActive: Bool {
        Self.isStatusWidgetActive(appState: appState, guideActive: GuideModeController.shared.isActive)
    }

    private var topReplyOffset: CGFloat {
        Self.topReplyOffset(
            notchHeight: notchHeight,
            statusWidgetActive: statusWidgetActive,
            hasBackgroundPiP: appState.backgroundPiPThumbnail != nil
        )
    }

    public var body: some View {
        let localDrawings = drawingsForThisScreen
        ZStack(alignment: .top) {
            // Layer 1: ink drawings on this display
            let page = inkPages.page(for: localDrawings, in: cgScreenFrame, notchHeight: notchHeight)
            InkPageView(page: page, drag: inkPages.drag)
            .animation(
                NSWorkspace.shared.accessibilityDisplayShouldReduceMotion ? nil : .easeOut(duration: 0.28),
                value: localDrawings.map(\.id)
            )
            InkChoiceView(drag: inkPages.drag, page: page, items: localDrawings, screen: cgScreenFrame.size)

            // Layer 1.5: C10 Interactive "Guide Me" pulsing step ring + arrow + badge
            HUDGuideStepLayerView(guideController: GuideModeController.shared, cgScreenFrame: cgScreenFrame)

            // Layer 1.6: [1] [2] [3] Visual Disambiguation & On-Demand Element Hint Badges
            HUDElementHintsLayerView(hintSession: ElementHintSession.shared, cgScreenFrame: cgScreenFrame)

            // Layer 1.75: C11a Visual Pre-Flight amber spotlight bounding box over target awaiting confirmation
            if let pending = appState.pendingConfirmation,
               let targetRect = pending.targetRect,
               cgScreenFrame.insetBy(dx: -40, dy: -40).intersects(targetRect) {
                let localRect = CGRect(
                    x: targetRect.minX - cgScreenFrame.minX,
                    y: targetRect.minY - cgScreenFrame.minY,
                    width: targetRect.width,
                    height: targetRect.height
                )
                PreFlightSpotlightBoxView(localRect: localRect, summary: pending.summary)
            }

            // Layer 2: Zero-lag lockstep custom Jarvis pointer cursor isolated in its own CursorOverlayState view
            // (The interactive reply card is hosted in HUDOverlayController's compact `replyPanel`.)
            HUDCursorLayerView(cursorState: CursorOverlayState.shared, cgScreenFrame: cgScreenFrame)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        .ignoresSafeArea()
    }

    /// Full global macOS top-left bounding rect (including `endX`/`endY` and padded circles) for cross-monitor checks.
    public nonisolated static func globalBoundingRect(for item: HUDDrawing) -> CGRect {
        switch item.kind {
        case .box, .highlight:
            return CGRect(x: item.x, y: item.y, width: max(28, item.width), height: max(20, item.height))
        case .underline:
            let rawMinX = item.endX.map { min(item.x, $0) } ?? item.x
            let rawW = item.endX.map { abs($0 - item.x) } ?? item.width
            let bottomY = item.endY.map { max(item.y, $0) } ?? (item.y + max(0, item.height))
            return CGRect(x: rawMinX, y: item.y, width: max(24, rawW), height: max(12, bottomY - item.y + 8))
        case .circle:
            let w = max(32, item.width) * 1.25 + 10
            let h = max(32, item.height) * 1.25 + 10
            return CGRect(x: item.x - w * 0.5, y: item.y - h * 0.5, width: w, height: h)
        case .ripple, .animation:
            let w = max(32, item.width)
            let h = max(32, item.height)
            return CGRect(x: item.x - w * 0.5, y: item.y - h * 0.5, width: w, height: h)
        case .arrow, .line:
            let ex = item.endX ?? (item.x + (item.kind == .arrow ? 70 : 90))
            let ey = item.endY ?? (item.y + (item.kind == .arrow ? 45 : 0))
            return CGRect(
                x: min(item.x, ex),
                y: min(item.y, ey),
                width: max(12, abs(ex - item.x)),
                height: max(12, abs(ey - item.y))
            )
        case .label:
            return CGRect(x: item.x - 100, y: item.y - 20, width: 200, height: 40)
        }
    }

    internal nonisolated static func clampChipX(_ rawX: CGFloat, screenWidth: CGFloat, halfWidth: CGFloat = 94) -> CGFloat {
        let margin = min(halfWidth + 16, screenWidth * 0.5)
        return min(max(rawX, margin), max(margin, screenWidth - margin))
    }

    /// Computes screen-local centers for callout chips, flipping chips below their target when near the notch/status pill
    /// and greedily nudging vertically so stacked chips do not overlap. `marks`: the shapes on the screen, by drawing.
    /// `size`: the room its words take as they are written.
    public nonisolated static func resolvedCalloutChipLayouts(
        for items: [HUDDrawing],
        in cgScreenFrame: CGRect,
        notchHeight: CGFloat,
        marks: [UUID: CGRect] = [:],
        size: (String) -> CGSize
    ) -> [UUID: CGPoint] {
        struct Candidate {
            let id: UUID
            let order: Int
            let x: CGFloat
            let halfW: CGFloat
            let halfH: CGFloat
            let preferredY: CGFloat
            let minY: CGFloat
            let maxY: CGFloat
        }
        let sw = max(1, cgScreenFrame.width)
        let sh = max(1, cgScreenFrame.height)
        let globalMinY = max(notchHeight, 26) + 20
        let globalMaxY = max(globalMinY, sh - 24)
        let centerPillTopSafe = max(notchHeight, 26) + 96
        let edgeTopSafe = max(notchHeight, 26) + 32

        var candidates: [Candidate] = []
        for (idx, item) in items.enumerated() {
            guard item.kind != .line, let label = item.label, !label.isEmpty else { continue }
            let sx: CGFloat = CGFloat(item.x) - cgScreenFrame.minX
            let sy: CGFloat = CGFloat(item.y) - cgScreenFrame.minY
            let itemW: CGFloat = CGFloat(item.width)
            let itemH: CGFloat = CGFloat(item.height)
            let room = size(label), halfW = room.width / 2 + 6, halfH = room.height / 2 + 2
            /// From the edge of a shape to the middle of its words.
            let off = halfH + 7
            let chipX: CGFloat
            let rawPreferredY: CGFloat

            switch item.kind {
            case .circle, .ripple, .animation:
                let baseW: CGFloat = max(32, itemW)
                let baseH: CGFloat = max(32, itemH)
                let w: CGFloat = min(item.kind == .circle ? (baseW * 1.25 + 10) : baseW, max(32, sw - 24))
                let h: CGFloat = min(item.kind == .circle ? (baseH * 1.25 + 10) : baseH, max(32, sh - 48))
                let cx: CGFloat = min(max(sx, w / 2 + 12), max(w / 2 + 12, sw - w / 2 - 12))
                let cy: CGFloat = min(max(sy, h / 2 + 28), max(h / 2 + 28, sh - h / 2 - 12))
                chipX = clampChipX(cx, screenWidth: sw, halfWidth: halfW)
                let topSafe = abs(chipX - sw * 0.5) < 220 ? centerPillTopSafe : edgeTopSafe
                let shapeTop = cy - h * 0.5
                let shapeBottom = cy + h * 0.5
                rawPreferredY = (shapeTop - off - halfH >= topSafe) ? (shapeTop - off) : (shapeBottom + off)

            case .box, .highlight:
                let minW: CGFloat = item.kind == .box ? 28 : 36
                let minH: CGFloat = item.kind == .box ? 22 : 20
                let w: CGFloat = min(max(minW, itemW), max(minW, sw - 24))
                let h: CGFloat = min(max(minH, itemH), max(minH, sh - 48))
                let leftX: CGFloat = min(max(sx, 12), max(12, sw - w - 12))
                let topY: CGFloat = min(max(sy, 28), max(28, sh - h - 12))
                chipX = clampChipX(leftX + w * 0.5, screenWidth: sw, halfWidth: halfW)
                let topSafe = abs(chipX - sw * 0.5) < 220 ? centerPillTopSafe : edgeTopSafe
                rawPreferredY = (topY - off - halfH >= topSafe) ? (topY - off) : (topY + h + off)

            case .underline:
                let rawMinX: CGFloat = CGFloat(item.endX.map { min(item.x, $0) } ?? item.x)
                let rawW: CGFloat = CGFloat(item.endX.map { abs($0 - item.x) } ?? item.width)
                let w: CGFloat = min(max(24, rawW), max(24, sw - 24))
                let h: CGFloat = min(max(0, itemH), max(0, sh - 48))
                let leftX: CGFloat = min(max(rawMinX - cgScreenFrame.minX, 12), max(12, sw - w - 12))
                let baseY: CGFloat = item.endY.map { max(sy, CGFloat($0) - cgScreenFrame.minY) + 3 } ?? (sy + h + 3)
                let lineY: CGFloat = min(max(baseY, 32), max(32, sh - 14))
                chipX = clampChipX(leftX + w * 0.5, screenWidth: sw, halfWidth: halfW)
                let topSafe = abs(chipX - sw * 0.5) < 220 ? centerPillTopSafe : edgeTopSafe
                rawPreferredY = (lineY + off + halfH <= globalMaxY) ? (lineY + off) : max(topSafe, lineY - off)

            case .arrow:
                let clampedSX = min(max(sx, 14), max(14, sw - 14))
                let clampedSY = min(max(sy, 28), max(28, sh - 14))
                chipX = clampChipX(clampedSX, screenWidth: sw, halfWidth: halfW)
                let topSafe = abs(chipX - sw * 0.5) < 220 ? centerPillTopSafe : edgeTopSafe
                rawPreferredY = (clampedSY - off - halfH >= topSafe) ? (clampedSY - off) : (clampedSY + off)

            case .label:
                chipX = clampChipX(sx, screenWidth: sw, halfWidth: halfW)
                rawPreferredY = min(max(sy, globalMinY), globalMaxY)

            case .line:
                continue
            }

            let minY = globalMinY + max(0, halfH - 14), maxY = max(minY, globalMaxY - max(0, halfH - 14))
            let clampedY = min(max(rawPreferredY, minY), maxY)
            candidates.append(Candidate(
                id: item.id,
                order: idx,
                x: chipX,
                halfW: halfW,
                halfH: halfH,
                preferredY: clampedY,
                minY: minY,
                maxY: maxY
            ))
        }

        let sorted = candidates.sorted {
            if abs($0.preferredY - $1.preferredY) > 0.5 { return $0.preferredY < $1.preferredY }
            return $0.order < $1.order
        }

        var placed: [CGRect] = []
        var result: [UUID: CGPoint] = [:]
        for cand in sorted {
            func rect(_ y: CGFloat) -> CGRect { CGRect(x: cand.x - cand.halfW, y: y - cand.halfH, width: cand.halfW * 2, height: cand.halfH * 2) }
            /// The free height next to `from` in one direction: past every label that is in the way.
            func free(_ from: CGFloat, down: Bool, off marks: [CGRect]) -> CGFloat? {
                var y = from
                for _ in 0...(placed.count + marks.count) {
                    guard y >= cand.minY, y <= cand.maxY else { return nil }
                    guard let hit = placed.first(where: { $0.intersects(rect(y)) }) ?? marks.first(where: { $0.intersects(rect(y)) && !$0.contains(rect(y)) }) else { return y }
                    y = down ? hit.maxY + cand.halfH + 0.5 : hit.minY - cand.halfH - 0.5
                }
                return nil
            }
            func nearest(off marks: [CGRect]) -> CGFloat? {
                [free(cand.preferredY, down: true, off: marks), free(cand.preferredY, down: false, off: marks)].compactMap { $0 }.min { abs($0 - cand.preferredY) < abs($1 - cand.preferredY) }
            }
            // Off every mark too, as long as it still stands by its own: a little further, or on the other side of it.
            let near = nearest(off: Array(marks.values)), other = marks[cand.id].map { 2 * $0.midY - cand.preferredY }
            func within(_ d: CGFloat) -> CGFloat? { near.flatMap { abs($0 - cand.preferredY) <= d ? $0 : nil } }
            let y = within(45) ?? other.flatMap { free($0, down: true, off: Array(marks.values)) == $0 ? $0 : nil } ?? within(110) ?? nearest(off: []) ?? cand.preferredY
            placed.append(rect(y))
            result[cand.id] = CGPoint(x: cand.x, y: y)
        }
        return result
    }

    public nonisolated static func drawingRectLocal(for item: HUDDrawing, in cgScreenFrame: CGRect, withName: Bool = true) -> CGRect {
        let sx = item.x - cgScreenFrame.minX
        let sy = item.y - cgScreenFrame.minY
        let hasLabel = withName && !(item.label?.isEmpty ?? true)
        var rect: CGRect
        let expandsUpwardForLabel: Bool
        switch item.kind {
        case .box, .highlight:
            let w = min(max(item.kind == .box ? 28 : 36, item.width), cgScreenFrame.width - 24)
            let h = min(max(item.kind == .box ? 22 : 20, item.height), cgScreenFrame.height - 48)
            let leftX = min(max(sx, 12), max(12, cgScreenFrame.width - w - 12))
            let topY = min(max(sy, 28), max(28, cgScreenFrame.height - h - 12))
            rect = CGRect(x: leftX, y: topY, width: w, height: h)
            expandsUpwardForLabel = (item.kind == .box)
        case .circle, .ripple, .animation:
            let w = min(max(32, item.width), cgScreenFrame.width - 24)
            let h = min(max(32, item.height), cgScreenFrame.height - 48)
            let cx = min(max(sx, w / 2 + 12), max(w / 2 + 12, cgScreenFrame.width - w / 2 - 12))
            let cy = min(max(sy, h / 2 + 28), max(h / 2 + 28, cgScreenFrame.height - h / 2 - 12))
            rect = CGRect(x: cx - w / 2, y: cy - h / 2, width: w, height: h)
            expandsUpwardForLabel = item.kind != .animation
        case .arrow, .line:
            let ex = (item.endX ?? (item.x + 80)) - cgScreenFrame.minX
            let ey = (item.endY ?? item.y) - cgScreenFrame.minY
            rect = CGRect(x: min(sx, ex), y: min(sy, ey), width: max(12, abs(ex - sx)), height: max(12, abs(ey - sy)))
            expandsUpwardForLabel = (item.kind == .arrow)
        case .label:
            let z = item.fillsItsSize ? CGSize(width: item.width, height: item.height) : CGSize(width: 160, height: 36)
            rect = CGRect(x: sx - z.width / 2, y: sy - z.height / 2, width: z.width, height: z.height)
            expandsUpwardForLabel = false
        case .underline:
            let rawMinX: CGFloat = CGFloat(item.endX.map { min(item.x, $0) } ?? item.x)
            let rawW: CGFloat = CGFloat(item.endX.map { abs($0 - item.x) } ?? item.width)
            let w: CGFloat = min(max(24, rawW), max(24, cgScreenFrame.width - 24))
            let h: CGFloat = min(max(8, CGFloat(item.height)), max(8, cgScreenFrame.height - 48))
            let leftX: CGFloat = min(max(rawMinX - cgScreenFrame.minX, 12), max(12, cgScreenFrame.width - w - 12))
            let topY: CGFloat = min(max(sy, 28), max(28, cgScreenFrame.height - h - 12))
            rect = CGRect(x: leftX, y: topY, width: w, height: h)
            expandsUpwardForLabel = false
        }
        // Room for the name written above a circle, a box or the start of an arrow.
        if hasLabel && expandsUpwardForLabel {
            let newMinY = max(0, rect.minY - 28)
            rect = CGRect(x: rect.minX, y: newMinY, width: rect.width, height: rect.maxY - newMinY)
        }
        return rect
    }

    private func drawingRectLocal(for item: HUDDrawing) -> CGRect {
        Self.drawingRectLocal(for: item, in: cgScreenFrame)
    }

    /// Computes a screen-local top-left center point for the reply card using its actual rendered `cardSize`,
    /// preferring open right margin -> left margin -> top-center -> bottom-center around `union` and clamping
    /// both axes to keep the card clear of the notch/`StatusPillController`, side edges, and Dock/bottom edge.
    public nonisolated static func clampedReplyCenter(
        union: CGRect?,
        anchorLocal: CGPoint,
        cardSize: CGSize,
        screenSize: CGSize,
        notchHeight: CGFloat
    ) -> CGPoint {
        let w = max(1, screenSize.width)
        let h = max(1, screenSize.height)
        let topSafe = max(120, notchHeight + 90)
        let bottomSafe = replyBottomSafe
        let sidePad: CGFloat = 16
        let effectiveW = cardSize.width > 0 ? cardSize.width : 350
        let effectiveH = cardSize.height > 0 ? cardSize.height : 90
        let cardHalfW = effectiveW * 0.5
        let cardHalfH = effectiveH * 0.5
        let minX = min(w * 0.5, cardHalfW + sidePad)
        let maxX = max(w * 0.5, w - cardHalfW - sidePad)
        let minY = topSafe + cardHalfH
        let maxY = max(minY, h - bottomSafe - cardHalfH)
        let minSideSpace = effectiveW + sidePad * 2

        if let union, !union.isNull {
            let rightSpace = w - union.maxX
            let leftSpace = union.minX
            let midY = min(max(union.midY, minY), maxY)
            if rightSpace >= minSideSpace {
                let cx = min(maxX, max(union.maxX + cardHalfW + sidePad, union.maxX + rightSpace * 0.5))
                return CGPoint(x: cx, y: midY)
            }
            if leftSpace >= minSideSpace {
                let cx = max(minX, min(union.minX - cardHalfW - sidePad, leftSpace * 0.5))
                return CGPoint(x: cx, y: midY)
            }
            let topGap = union.minY - topSafe
            if topGap >= effectiveH + sidePad {
                return CGPoint(x: w * 0.5, y: minY)
            }
            let bottomGap = (h - bottomSafe) - union.maxY
            if bottomGap >= effectiveH + sidePad {
                return CGPoint(x: w * 0.5, y: maxY)
            }
            return CGPoint(x: w * 0.5, y: topGap >= bottomGap ? minY : maxY)
        }

        // No drawings (e.g. cursor "this" query): place neatly beside the anchor point
        let preferredOffset = cardHalfW + 20
        let preferredX = anchorLocal.x < w * 0.5 ? (anchorLocal.x + preferredOffset) : (anchorLocal.x - preferredOffset)
        let clampedX = min(max(preferredX, minX), maxX)
        let clampedY = min(max(anchorLocal.y, minY), maxY)
        return CGPoint(x: clampedX, y: clampedY)
    }

    /// The place nearest to `center` where a card lies on none of the ink, or on as little of it as can be. `last`: where the
    /// same reply was a moment ago. It grows while it comes in, and does not jump from place to place.
    nonisolated static func replyCenter(near center: CGPoint, clearOf ink: [CGRect], cardSize: CGSize, last: CGRect? = nil, area: CGRect) -> CGPoint {
        let halfW = cardSize.width / 2, halfH = cardSize.height / 2, gap: CGFloat = 12
        func covered(_ c: CGPoint) -> CGFloat {
            let card = CGRect(x: c.x - halfW, y: c.y - halfH, width: cardSize.width, height: cardSize.height)
            return ink.reduce(0) { let both = card.intersection($1); return both.isNull ? $0 : $0 + both.width * both.height }
        }
        guard covered(center) > 0 else { return center }
        let left = area.minX + halfW, right = area.maxX - halfW, top = area.minY + halfH, bottom = area.maxY - halfH
        guard right > left, bottom > top else { return center }
        if let last, case let stay = CGPoint(x: last.midX, y: last.minY + halfH), stay.x >= left, stay.x <= right, stay.y >= top, stay.y <= bottom, covered(stay) == 0 { return stay }
        let xs = Set([center.x, left, right] + ink.flatMap { [$0.minX - gap - halfW, $0.maxX + gap + halfW] }).filter { $0 >= left && $0 <= right }
        let ys = Set([center.y, top, bottom] + ink.flatMap { [$0.minY - gap - halfH, $0.maxY + gap + halfH] }).filter { $0 >= top && $0 <= bottom }
        var best = center, least = (CGFloat.infinity, CGFloat.infinity)
        for x in xs {
            for y in ys {
                let away = hypot(x - center.x, y - center.y)
                if least.0 == 0, away >= least.1 { continue }
                let this = (covered(CGPoint(x: x, y: y)), away)
                if this < least { (best, least) = (CGPoint(x: x, y: y), this) }
            }
        }
        return best
    }

    /// Picks a screen-local center for a reply that points at nothing on screen: always under the bar, where people look
    /// for it. Only when it would cover the line being typed on does it move, and then no further than it has to: to the
    /// side, or below the line when that is too far.
    public nonisolated static func unanchoredReplyCenter(
        typingLineLocal: CGRect?,
        cardSize: CGSize,
        screenSize: CGSize,
        notchHeight: CGFloat,
        desiredTop: CGFloat,
        preferredCenter: CGPoint? = nil
    ) -> CGPoint {
        let w = max(1, screenSize.width)
        let h = max(1, screenSize.height)
        let edge: CGFloat = 8
        let gap: CGFloat = 10
        let edgeTop = max(notchHeight, 26) + 8
        let effectiveW = cardSize.width > 0 ? cardSize.width : 350
        let effectiveH = cardSize.height > 0 ? cardSize.height : 96
        let halfW = effectiveW * 0.5
        let halfH = effectiveH * 0.5
        let lowest = h - replyBottomSafe - effectiveH

        // The bar's spot when it has been placed, else top center below the bar.
        let home = preferredCenter ?? CGPoint(x: w * 0.5, y: min(desiredTop, max(edgeTop + 12, lowest)) + halfH)
        guard let line = typingLineLocal, !line.isNull, !line.isEmpty else { return home }
        let homeCard = CGRect(x: home.x - halfW, y: home.y - halfH, width: effectiveW, height: effectiveH)
        guard homeCard.intersects(line.insetBy(dx: -gap, dy: -gap / 2)) else { return home }

        let sideways = [line.minX - gap - halfW, line.maxX + gap + halfW]
            .filter { $0 - halfW >= edge && $0 + halfW <= w - edge && abs($0 - home.x) <= effectiveW }
            .min { abs($0 - home.x) < abs($1 - home.x) }
        if let sideways { return CGPoint(x: sideways, y: home.y) }
        let below = line.maxY + gap
        if below + effectiveH <= h - replyBottomSafe { return CGPoint(x: home.x, y: below + halfH) }
        let above = line.minY - gap - effectiveH
        return above >= edgeTop ? CGPoint(x: home.x, y: above + halfH) : home
    }

    /// Where an unanchored reply card goes next to the top bar: just below it, or just above it
    /// when the bar sits in the lower half, centered on it and kept on screen. With the bar not
    /// showing, the card takes the bar's place. `barRectLocal` is the bar at rest, in the screen's
    /// top-left coordinates; `extraClearance` leaves room for the background tab preview.
    public nonisolated static func barAnchoredReplyCenter(
        barRectLocal: CGRect,
        opensAbove: Bool,
        barVisible: Bool,
        extraClearance: CGFloat = 0,
        cardSize: CGSize,
        screenSize: CGSize,
        notchHeight: CGFloat
    ) -> CGPoint {
        let w = max(1, screenSize.width)
        let h = max(1, screenSize.height)
        let cardW = cardSize.width > 0 ? cardSize.width : 350
        let cardH = cardSize.height > 0 ? cardSize.height : 96
        let gap: CGFloat = 10
        let edge: CGFloat = 8
        let centerY: CGFloat
        if opensAbove {
            let bottom = barVisible ? barRectLocal.minY - gap - extraClearance : barRectLocal.maxY - 8
            centerY = bottom - cardH / 2
        } else {
            let top = barVisible ? barRectLocal.maxY + gap + extraClearance : barRectLocal.minY + 8
            centerY = top + cardH / 2
        }
        let minY = max(notchHeight, 26) + 8 + cardH / 2
        let maxY = max(minY, h - edge - cardH / 2)
        let minX = min(w / 2, cardW / 2 + edge)
        let maxX = max(w / 2, w - cardW / 2 - edge)
        return CGPoint(
            x: min(max(barRectLocal.midX, minX), maxX),
            y: min(max(centerY, minY), maxY)
        )
    }

    private var drawingsForThisScreen: [HUDDrawing] { Self.drawings(appState.drawingsInSight, on: cgScreenFrame) }

    static func drawings(_ all: [HUDDrawing], on screen: CGRect) -> [HUDDrawing] {
        let expanded = screen.insetBy(dx: -80, dy: -80)
        return all.filter { expanded.intersects(globalBoundingRect(for: $0)) }
    }
}

private struct ReplyCardSizePreferenceKey: PreferenceKey {
    static let defaultValue: CGSize = .zero
    static func reduce(value: inout CGSize, nextValue: () -> CGSize) {
        let next = nextValue()
        if next.width > 0 && next.height > 0 {
            value = next
        }
    }
}

/// Hosts `TypewriterReplyCardView` inside a fixed maximum layout proposal so short replies hug tightly
/// and long replies can grow cleanly, reporting the card's actual rendered size back via `PreferenceKey`.
private struct HUDReplyPanelView: View {
    @ObservedObject var appState: AppState
    let maxCardWidth: CGFloat
    let maxCardHeight: CGFloat
    let onHoverChanged: @MainActor @Sendable (Bool) -> Void
    let onSizeChanged: @Sendable (CGSize) -> Void

    @MainActor
    private func makeActionHandler() -> (@MainActor @Sendable () -> Void)? {
        guard appState.replyAction != nil else { return nil }
        let state = appState
        return { @MainActor in
            let act = state.replyAction
            state.dismissReply()
            act?()
        }
    }

    var body: some View {
        ZStack {
            if appState.questionOnScreen == nil, let reply = appState.replyCardText, !reply.isEmpty {
                let state = appState
                let actionHandler = makeActionHandler()
                TypewriterReplyCardView(
                    fullText: reply,
                    useLightSurface: state.replyUseLightSurface,
                    isStreaming: state.isReplyStreaming,
                    tip: state.replyTip,
                    actionLabel: state.replyActionLabel,
                    onAction: actionHandler,
                    onDismiss: { @MainActor in state.dismissReply() },
                    onHoverChanged: onHoverChanged,
                    notchWidth: StatusPillController.shared.widthAtNotch
                )
                .fixedSize(horizontal: false, vertical: true)
                .background(
                    GeometryReader { proxy in
                        Color.clear.preference(key: ReplyCardSizePreferenceKey.self, value: proxy.size)
                    }
                )
                .onPreferenceChange(ReplyCardSizePreferenceKey.self) { [onSizeChanged] size in
                    guard size.width > 0 && size.height > 0 else { return }
                    onSizeChanged(size)
                }
                .transition(.scale(scale: 0.94).combined(with: .opacity))
            }
        }
        .frame(maxWidth: maxCardWidth, alignment: .center)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .center)
        .animation(.spring(response: 0.28, dampingFraction: 0.86), value: appState.replyCardText != nil)
    }
}

private struct StreamingPulseDot: View {
    let color: Color
    @State private var pulse = false

    var body: some View {
        Circle()
            .fill(color)
            .frame(width: 5.5, height: 5.5)
            .opacity(pulse ? 0.28 : 0.90)
            .onAppear {
                guard !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion else { return }
                withAnimation(.easeInOut(duration: 0.65).repeatForever(autoreverses: true)) {
                    pulse = true
                }
            }
    }
}

/// One-entry memo of the reply card's per-text work: the Markdown parse, the plain-text reduction and the
/// scroll measurement. The typewriter re-renders the card every 10 ms while the text itself is unchanged,
/// so without this each tick re-parsed the Markdown up to three times and laid the text out once.
/// Each value is a pure function of its inputs, so a hit returns exactly what a fresh computation would.
@MainActor
final class ReplyTextRenderCache {
    static let shared = ReplyTextRenderCache()

    /// Fresh computations so far, by kind (for tests).
    private(set) var markdownParses = 0
    private(set) var plainTextReductions = 0
    private(set) var scrollMeasurements = 0

    private var markdownKey: String?
    private var markdownValue = AttributedString()
    private var plainKey: String?
    private var plainValue = ""
    private var scrollKey: String?
    private var scrollWidth: CGFloat = 0
    private var scrollHeight: CGFloat = 0
    private var scrollValue = false

    func markdown(_ text: String) -> AttributedString {
        if markdownKey == text { return markdownValue }
        markdownParses += 1
        markdownValue = HUDOverlayController.safeMarkdownAttributedString(from: text)
        markdownKey = text
        return markdownValue
    }

    func plainText(_ text: String) -> String {
        if plainKey == text { return plainValue }
        plainTextReductions += 1
        plainValue = HUDOverlayController.plainTextForMeasurement(text)
        plainKey = text
        return plainValue
    }

    func needsScroll(_ text: String, maxCardWidth: CGFloat, maxBodyHeight: CGFloat) -> Bool {
        if scrollKey == text, scrollWidth == maxCardWidth, scrollHeight == maxBodyHeight {
            return scrollValue
        }
        scrollMeasurements += 1
        scrollValue = HUDOverlayController.shouldScrollReplyBody(
            measuredText: plainText(text),
            maxCardWidth: maxCardWidth,
            maxBodyHeight: maxBodyHeight
        )
        scrollKey = text
        scrollWidth = maxCardWidth
        scrollHeight = maxBodyHeight
        return scrollValue
    }
}

/// Adaptive Skydive rounded reply card with smooth ~200 chars/sec typewriter reveal:
/// - Light backgrounds: pure-black card with crisp plain white text
/// - Dark backgrounds / dark mode apps: crisp inverted white card with plain jet-black text
struct TypewriterReplyCardView: View {
    private static let maxBodyHeight: CGFloat = 280
    /// The last lines fade out over this height, so a text ends this far above the edge.
    private static let fadeHeight: CGFloat = 28
    static let tipSize: CGFloat = 12

    let fullText: String
    let useLightSurface: Bool
    var isStreaming: Bool = false
    /// Stands small under the text, once that is there.
    var tip: String? = nil
    var actionLabel: String? = nil
    var onAction: (@MainActor @Sendable () -> Void)? = nil
    var onDismiss: (@MainActor @Sendable () -> Void)? = nil
    var onHoverChanged: (@MainActor @Sendable (Bool) -> Void)? = nil
    /// Set while the bar is as narrow as the notch.
    var notchWidth: CGFloat? = nil
    /// Tests read faster.
    var timeToRead: (String) -> Double = { ReadingTime.seconds(for: $0) }

    @State private var revealedCount: Int = 0
    @State private var lastFullText: String = ""
    @State private var isHovered: Bool = false
    @State private var didCopy: Bool = false
    @State private var copyResetTask: Task<Void, Never>?
    /// Counts replies, so each one starts at its beginning.
    @State private var replyNumber = 0
    @State private var secondsToRead: Double = 0
    /// The long text in its window. A plain object, so the card is not drawn again for every step it scrolls.
    @State private var longText = LongTextPlace()

    /// A few words are as narrow as the bar they hang from. What would need a second line there keeps the width that reads well.
    nonisolated static func width(for plain: String, notchWidth: CGFloat?, isMore: Bool) -> CGFloat {
        let wide = StatusPillController.compactBarWidth
        guard let notchWidth, notchWidth < wide, !isMore, !plain.contains("\n") else { return wide }
        let words = (plain as NSString).size(withAttributes: [.font: NSFont.systemFont(ofSize: 13.8, weight: .medium)]).width
        return ceil(words) + 28 <= notchWidth ? notchWidth : wide
    }

    private var accentColor: Color {
        useLightSurface
            ? Color(red: 0.0, green: 0.42, blue: 0.85)
            : Color(red: 0.39, green: 0.70, blue: 1.0)
    }

    private var bodyColor: Color {
        useLightSurface
            ? Color(red: 0.06, green: 0.07, blue: 0.09)
            : Color.white
    }

    private var cardFill: Color {
        useLightSurface
            ? Color(red: 0.98, green: 0.98, blue: 0.99)
            : Color.black
    }

    private var cardBorderColor: Color {
        useLightSurface
            ? Color.black.opacity(0.12)
            : Color.white.opacity(0.08)
    }

    private static func prefixAttributed(_ attr: AttributedString, count: Int) -> AttributedString {
        let chars = attr.characters
        guard !chars.isEmpty, count > 0 else { return AttributedString() }
        guard count < chars.count else { return attr }
        let end = chars.index(chars.startIndex, offsetBy: count)
        return AttributedString(attr[chars.startIndex..<end])
    }

    @ViewBuilder
    private func replyTextContent(
        fullAttr: AttributedString,
        revealLimit: Int?
    ) -> some View {
        if isStreaming {
            let shown = revealLimit.map { String(fullText.prefix($0)) } ?? fullText
            Text(shown)
                .font(.system(size: 13.8, weight: .medium))
                .lineSpacing(2.5)
                .foregroundStyle(bodyColor)
                .multilineTextAlignment(.leading)
                .fixedSize(horizontal: false, vertical: true)
        } else {
            let shown = revealLimit.map { Self.prefixAttributed(fullAttr, count: $0) } ?? fullAttr
            Text(shown)
                .font(.system(size: 13.8, weight: .medium))
                .lineSpacing(2.5)
                .foregroundStyle(bodyColor)
                .multilineTextAlignment(.leading)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    @ViewBuilder
    private func measuredTypewriterBlock(
        fullAttr: AttributedString,
        totalDisplayChars: Int
    ) -> some View {
        let activeLimit: Int? = (revealedCount < totalDisplayChars) ? max(1, revealedCount) : nil
        // Measure tightly against the full text (hugging short replies snugly instead of stretching to 350pt)
        // while revealing smoothly with zero horizontal jitter or word-wrap jumps.
        replyTextContent(
            fullAttr: fullAttr,
            revealLimit: nil
        )
        .fixedSize(horizontal: false, vertical: true)
        .hidden()
        .overlay(alignment: .topLeading) {
            replyTextContent(
                fullAttr: fullAttr,
                revealLimit: activeLimit
            )
            .fixedSize(horizontal: false, vertical: true)
        }
    }

    /// A long reply starts at its beginning and moves on at the pace of a reader, who may have no hand on the mouse. It
    /// waits while the mouse is on it, and is left alone once the reader has scrolled it.
    private func scrollWhileRead(_ proxy: ScrollViewProxy) async {
        var elapsed = 0.0, before = 0.0, setTo = 0.0
        var lastStep = ProcessInfo.processInfo.systemUptime
        proxy.scrollTo("long-reply-text", anchor: .top)
        while !Task.isCancelled {
            try? await Task.sleep(nanoseconds: 50_000_000)
            // The time that really went by: a busy Mac takes longer for a step, and the reader does not wait for it.
            let now = ProcessInfo.processInfo.systemUptime
            let step = now - lastStep
            lastStep = now
            if isHovered { continue }
            let room = longText.frame.height - Self.maxBodyHeight
            guard room > 0 else { continue }
            // Between the last two places it is only on its way to the newer one.
            let place = -longText.frame.minY
            if elapsed > 1, place < before - 6 || place > setTo + 6 { return }
            elapsed += step
            let down = ReadingTime.scrolled(
                after: elapsed, of: secondsToRead, height: longText.frame.height, window: Self.maxBodyHeight)
            guard abs(down * room - setTo) >= 0.5 else { continue }
            before = setTo
            setTo = down * room
            proxy.scrollTo("long-reply-text", anchor: UnitPoint(x: 0, y: down))
        }
    }

    var body: some View {
        let renderCache = ReplyTextRenderCache.shared
        let fullAttr = !isStreaming
            ? renderCache.markdown(fullText)
            : AttributedString()
        let totalDisplayChars: Int = isStreaming ? fullText.count : fullAttr.characters.count
        let plainForCompact = isStreaming ? fullText : renderCache.plainText(fullText)
        let hasAction = (actionLabel?.isEmpty == false) && onAction != nil
        let isCompactSingleLine = plainForCompact.count <= 44 && !plainForCompact.contains("\n") && !hasAction && tip == nil
        let cornerRadius: CGFloat = isCompactSingleLine ? 20 : 18
        let needsScroll = renderCache.needsScroll(
            fullText,
            maxCardWidth: StatusPillController.compactBarWidth,
            maxBodyHeight: Self.maxBodyHeight
        )

        VStack(alignment: .leading, spacing: 8) {
            if needsScroll {
                ScrollViewReader { proxy in
                    ScrollView(.vertical, showsIndicators: true) {
                        VStack(alignment: .leading, spacing: 0) {
                            measuredTypewriterBlock(
                                fullAttr: fullAttr,
                                totalDisplayChars: totalDisplayChars
                            )
                            .frame(maxWidth: .infinity, alignment: .leading)
                        }
                        .padding(.bottom, Self.fadeHeight)
                        .onGeometryChange(for: CGRect.self) { $0.frame(in: .named("long-reply")) } action: { longText.frame = $0 }
                        .id("long-reply-text")
                    }
                    .coordinateSpace(name: "long-reply")
                    .frame(height: Self.maxBodyHeight)
                    .mask(
                        LinearGradient(
                            stops: [
                                .init(color: .black, location: 0.0),
                                .init(color: .black, location: 1 - Self.fadeHeight / Self.maxBodyHeight),
                                .init(color: .clear, location: 1.0)
                            ],
                            startPoint: .top,
                            endPoint: .bottom
                        )
                    )
                    .task(id: replyNumber) { await scrollWhileRead(proxy) }
                }
            } else {
                HStack(alignment: .bottom, spacing: 6) {
                    measuredTypewriterBlock(
                        fullAttr: fullAttr,
                        totalDisplayChars: totalDisplayChars
                    )
                    .fixedSize(horizontal: false, vertical: true)
                    if isStreaming {
                        StreamingPulseDot(color: accentColor)
                            .padding(.bottom, 4)
                    }
                }
            }

            if let tip {
                VStack(alignment: .leading, spacing: 8) {
                    Rectangle().fill(bodyColor.opacity(0.14)).frame(height: 0.8)
                    Text(tip)
                        .font(.system(size: Self.tipSize))
                        .lineSpacing(2.5)
                        .foregroundStyle(bodyColor.opacity(0.62))
                        .fixedSize(horizontal: false, vertical: true)
                }
                .opacity(revealedCount >= totalDisplayChars ? 1 : 0)
                .animation(.easeOut(duration: 0.25), value: revealedCount >= totalDisplayChars)
            }

            if (isStreaming && needsScroll) || hasAction {
                HStack(spacing: 8) {
                    if let actionLabel, !actionLabel.isEmpty, let onAction {
                        Button(action: onAction) {
                            Text(actionLabel)
                                .font(.system(size: 11.5, weight: .semibold))
                                .foregroundStyle(useLightSurface ? Color.white : Color(red: 0.06, green: 0.07, blue: 0.09))
                                .padding(.horizontal, 10)
                                .padding(.vertical, 3.5)
                                .background(accentColor, in: Capsule())
                        }
                        .buttonStyle(.plain)
                    }
                    if isStreaming && needsScroll {
                        StreamingPulseDot(color: accentColor)
                    }
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.horizontal, isCompactSingleLine ? 14 : 16)
        .padding(.vertical, isCompactSingleLine ? 8.5 : 12)
        .background(
            RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
                .fill(cardFill)
                .overlay(
                    RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
                        .strokeBorder(cardBorderColor, lineWidth: 0.85)
                )
        )
        .overlay(alignment: .topTrailing) {
            if isHovered {
                HStack(spacing: 4) {
                    Button {
                        NSPasteboard.general.clearContents()
                        _ = NSPasteboard.general.setString(fullText, forType: .string)
                        didCopy = true
                        copyResetTask?.cancel()
                        copyResetTask = Task { @MainActor in
                            try? await Task.sleep(nanoseconds: 1_200_000_000)
                            guard !Task.isCancelled else { return }
                            didCopy = false
                        }
                    } label: {
                        Image(systemName: didCopy ? "checkmark" : "doc.on.doc")
                            .font(.system(size: 10, weight: .semibold))
                            .foregroundStyle(didCopy ? Color(red: 0.36, green: 0.88, blue: 0.54) : bodyColor.opacity(0.84))
                            .frame(width: 22, height: 22)
                            .background(
                                Circle().fill(useLightSurface ? Color.black.opacity(0.08) : Color.white.opacity(0.14))
                            )
                            // 28×28 hit target per HIG Accessibility (macOS default); visual stays 22 pt.
                            .frame(width: 28, height: 28)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .help("Copy reply")

                    if let onDismiss {
                        Button(action: onDismiss) {
                            Image(systemName: "xmark")
                                .font(.system(size: 10, weight: .bold))
                                .foregroundStyle(bodyColor.opacity(0.84))
                                .frame(width: 22, height: 22)
                                .background(
                                    Circle().fill(useLightSurface ? Color.black.opacity(0.08) : Color.white.opacity(0.14))
                                )
                                // 28×28 hit target per HIG Accessibility (macOS default); visual stays 22 pt.
                                .frame(width: 28, height: 28)
                                .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                        .help("Dismiss")
                    }
                }
                .padding(3)
                .background(
                    Capsule()
                        .fill(cardFill.opacity(0.92))
                        .overlay(Capsule().strokeBorder(cardBorderColor, lineWidth: 0.6))
                )
                .padding(6)
                .transition(.opacity.combined(with: .scale(scale: 0.92)))
            }
        }
        .frame(width: Self.width(for: plainForCompact, notchWidth: notchWidth, isMore: isStreaming || hasAction || tip != nil))
        // Soft shadow that follows the card's rounded shape and fades out well inside the reply
        // window's 36 pt margin, so it is never cut off into a straight edge.
        .shadow(color: Color.black.opacity(useLightSurface ? 0.42 : 0.32), radius: 10, y: 4)
        .animation(.easeInOut(duration: 0.2), value: useLightSurface)
        .frame(width: StatusPillController.compactBarWidth)
        .onHover { hovering in
            withAnimation(.easeInOut(duration: 0.14)) {
                isHovered = hovering
            }
            onHoverChanged?(hovering)
        }
        .onContinuousHover { if case .active = $0 { onHoverChanged?(true) } }
        .onDisappear {
            copyResetTask?.cancel()
            copyResetTask = nil
        }
        .task(id: "\(fullText)\u{0}\(isStreaming ? 1 : 0)") {
            let total = isStreaming ? fullText.count : HUDOverlayController.plainTextForMeasurement(fullText).count
            guard total > 0 else {
                revealedCount = 0
                lastFullText = ""
                didCopy = false
                return
            }
            let isContinuation = !lastFullText.isEmpty
                && (fullText.hasPrefix(lastFullText) || lastFullText.hasPrefix(fullText))
            lastFullText = fullText
            secondsToRead = timeToRead(fullText)
            if !isContinuation {
                didCopy = false
                replyNumber += 1
            }
            // Reduce Motion: show the whole reply at once instead of the typewriter reveal.
            if NSWorkspace.shared.accessibilityDisplayShouldReduceMotion {
                revealedCount = total
                return
            }
            // New reply starts with first 2 chars; streaming updates and finalization smoothly
            // continue from the current reveal point at ~200 chars/sec with zero jump, also on a busy Mac
            // whose steps take longer.
            if !isContinuation {
                revealedCount = min(total, 2)
            } else {
                revealedCount = min(max(revealedCount, min(total, 2)), total)
            }
            let first = revealedCount, start = ProcessInfo.processInfo.systemUptime
            while revealedCount < total {
                try? await Task.sleep(nanoseconds: 10_000_000)
                if Task.isCancelled { return }
                revealedCount = min(total, first + Int(200 * (ProcessInfo.processInfo.systemUptime - start)))
            }
        }
    }
}

/// Where a long text is in its window: its height, and how far it is scrolled down.
@MainActor
private final class LongTextPlace {
    var frame = CGRect.zero
}

// MARK: - Zero-Lag Lockstep Custom Jarvis Cursor

private struct LockstepJarvisCursorView: View {
    let clickTick: Int

    @State private var pulseScale: CGFloat = 0.25
    @State private var pulseOpacity: Double = 0.0
    @State private var pressScale: CGFloat = 1.0
    @State private var pressResetTask: Task<Void, Never>?

    var body: some View {
        ZStack(alignment: .topLeading) {
            // Luminous sky-blue aura hugging the pointer
            Circle()
                .fill(Color(red: 0.28, green: 0.78, blue: 1.0).opacity(0.32))
                .frame(width: 30, height: 30)
                .blur(radius: 7)
                .offset(x: -6, y: -4)

            // Crisp click ripple centered directly at the pointer tip (0, 0)
            Circle()
                .stroke(Color(red: 0.36, green: 0.82, blue: 1.0).opacity(pulseOpacity), lineWidth: 2.2)
                .frame(width: 30, height: 30)
                .scaleEffect(pulseScale)
                .offset(x: -15, y: -15)

            // Custom luminous azure-blue Skydive-style pointer with razor-sharp white outline
            ZStack {
                SkydiveCursorArrowShape()
                    .fill(
                        LinearGradient(
                            colors: [
                                Color(red: 0.34, green: 0.80, blue: 1.0),
                                Color(red: 0.14, green: 0.52, blue: 0.98)
                            ],
                            startPoint: .topLeading,
                            endPoint: .bottomTrailing
                        )
                    )
                SkydiveCursorArrowShape()
                    .stroke(Color.white, style: StrokeStyle(lineWidth: 1.8, lineCap: .round, lineJoin: .round))
            }
            .frame(width: 21, height: 26)
            .scaleEffect(pressScale, anchor: .topLeading)
            .shadow(color: Color.black.opacity(0.42), radius: 5, y: 2)
        }
        .frame(width: 1, height: 1, alignment: .topLeading)
        .onChange(of: clickTick) { _, _ in
            fireClickRipple()
        }
        .onAppear {
            if clickTick > 0 { fireClickRipple() }
        }
        .onDisappear {
            pressResetTask?.cancel()
            pressResetTask = nil
        }
    }

    private func fireClickRipple() {
        pulseScale = 0.20
        pulseOpacity = 0.90
        withAnimation(.easeOut(duration: 0.34)) {
            pulseScale = 1.40
            pulseOpacity = 0.0
        }
        guard !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion else { return }
        pressResetTask?.cancel()
        withAnimation(.easeOut(duration: 0.045)) {
            pressScale = 0.90
        }
        pressResetTask = Task { @MainActor in
            try? await Task.sleep(nanoseconds: 90_000_000)
            guard !Task.isCancelled else { return }
            withAnimation(.easeOut(duration: 0.09)) {
                pressScale = 1.0
            }
        }
    }
}

private struct SkydiveCursorArrowShape: Shape {
    func path(in rect: CGRect) -> Path {
        let sx = rect.width / 20.0
        let sy = rect.height / 25.0
        var p = Path()
        p.move(to: CGPoint(x: 0.5 * sx, y: 0.5 * sy))
        p.addLine(to: CGPoint(x: 0.5 * sx, y: 20.0 * sy))
        p.addLine(to: CGPoint(x: 5.6 * sx, y: 15.2 * sy))
        p.addLine(to: CGPoint(x: 9.2 * sx, y: 23.2 * sy))
        p.addLine(to: CGPoint(x: 12.2 * sx, y: 21.8 * sy))
        p.addLine(to: CGPoint(x: 8.6 * sx, y: 14.0 * sy))
        p.addLine(to: CGPoint(x: 15.4 * sx, y: 14.0 * sy))
        p.closeSubpath()
        return p
    }
}
