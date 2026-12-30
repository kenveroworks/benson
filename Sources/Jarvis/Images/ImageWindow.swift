import AppKit
import Combine
import SwiftUI

/// Takes the keyboard for its text field without making Benson the app in front.
private final class ImagePanel: NSPanel {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }
    /// Escape, when it wasn't for the text field: one size smaller.
    override func cancelOperation(_ sender: Any?) { ImageDesk.shared.shrink() }
    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect { frameRect }
}

/// Buttons work with the first click, whichever app is in front.
private final class ImageHost: NSHostingView<ImageCard> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}

/// The window of the image that shows. Small, it hangs under the bar.
@MainActor
final class ImageWindow {
    static let shared = ImageWindow()

    private var desk: ImageDesk { .shared }
    private var panel: ImagePanel?
    private var watching: Set<AnyCancellable> = []
    private var showing: (form: ImageDesk.Form, frame: CGRect)?

    func start(appState: AppState = .shared) {
        desk.deleteOld()
        desk.objectWillChange
            .receive(on: RunLoop.main)
            .sink { [weak self] _ in self?.sync() }
            .store(in: &watching)
        appState.$stealthOnScreenShare
            .receive(on: RunLoop.main)
            .sink { [weak self] isHidden in self?.panel?.sharingType = isHidden ? .none : .readOnly }
            .store(in: &watching)
    }

    /// The bar was dragged, or is on another display now. The card hangs on it, so it moves along at once.
    func barDidMove() {
        guard showing != nil else { return }
        sync(withBar: true)
    }

    /// The card under the bar, in AppKit coordinates: other cards keep clear of it.
    var smallFrame: CGRect? { showing.flatMap { $0.form == .small ? $0.frame : nil } }

    private func sync(withBar: Bool = false) {
        guard desk.isShowing, let spot = Self.spot(for: desk, at: StatusPillController.shared.currentAnchor()) else { return hide() }
        let panel = panel ?? makePanel()
        let before = showing
        guard before?.form != desk.form || before?.frame != spot.frame || !panel.isVisible else { return }
        showing = (desk.form, spot.frame)
        panel.level = desk.form == .large ? .floating : .statusBar
        panel.hasShadow = desk.form == .large
        guard panel.isVisible else {
            // It grows from the bar's side.
            let grown = spot.frame
            panel.setFrame(CGRect(x: grown.minX, y: spot.opensAbove ? grown.minY : grown.maxY - 1, width: grown.width, height: 1), display: false)
            panel.alphaValue = 1
            panel.comeForward()
            return move(panel, to: grown, seconds: 0.3)
        }
        // It may just have been on its way out.
        NSAnimationContext.runAnimationGroup { animation in
            animation.duration = 0
            panel.animator().alphaValue = 1
        }
        move(panel, to: spot.frame, seconds: Self.glide(from: before?.form, to: desk.form, withBar: withBar))
        // There is nothing else to type to, and Escape makes it smaller.
        if desk.form == .full { panel.makeKey() }
    }

    /// How long it takes to its new place. Behind a bar that is dragged, a glide would look like a delay.
    static func glide(from before: ImageDesk.Form?, to form: ImageDesk.Form, withBar: Bool) -> Double {
        withBar ? 0 : before == form ? 0.2 : 0.26
    }

    private func move(_ panel: NSPanel, to frame: CGRect, seconds: Double) {
        guard seconds > 0, !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion else {
            // A glide that is still on its way would pull it back.
            NSAnimationContext.runAnimationGroup { animation in
                animation.duration = 0
                panel.animator().setFrame(frame, display: true)
            }
            return panel.setFrame(frame, display: true)
        }
        NSAnimationContext.runAnimationGroup { animation in
            animation.duration = seconds
            animation.timingFunction = CAMediaTimingFunction(controlPoints: 0.2, 0.9, 0.25, 1)
            panel.animator().setFrame(frame, display: true)
        }
    }

    private func hide() {
        guard showing != nil, let panel else { return }
        showing = nil
        NSAnimationContext.runAnimationGroup({ animation in
            animation.duration = 0.16
            panel.animator().alphaValue = 0
        }, completionHandler: { [weak self] in
            MainActor.assumeIsolated {
                guard let self, self.showing == nil else { return }
                panel.orderOut(nil)
                panel.close()
                self.panel = nil
            }
        })
    }

    private func makePanel() -> ImagePanel {
        let panel = ImagePanel(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.sharingType = AppState.shared.stealthOnScreenShare ? .none : .readOnly
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hidesOnDeactivate = false
        panel.becomesKeyOnlyIfNeeded = true
        panel.isReleasedWhenClosed = false
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        let host = ImageHost(rootView: ImageCard(desk: desk))
        host.sizingOptions = []
        host.autoresizingMask = [.width, .height]
        panel.contentView = host
        self.panel = panel
        return panel
    }

    // MARK: - Where it goes

    struct Spot: Equatable {
        /// The whole window, in AppKit coordinates.
        let frame: CGRect
        var opensAbove = false
    }

    static func spot(for desk: ImageDesk, at anchor: StatusPillController.Anchor?) -> Spot? {
        guard let anchor else { return nil }
        let visible = NSScreen.screens.first { $0.frame == anchor.screenFrame }?.visibleFrame ?? anchor.screenFrame
        return spot(form: desk.form, size: desk.visible?.image.size, at: anchor, visible: visible)
    }

    static func spot(form: ImageDesk.Form, size: CGSize?, at anchor: StatusPillController.Anchor, visible: CGRect) -> Spot {
        let screen = anchor.screenFrame, bar = anchor.barFrame
        switch form {
        case .full: return Spot(frame: screen)
        case .large: return Spot(frame: ImageLayout.large(size, on: visible))
        case .small:
            let card = ImageLayout.small(size)
            let x = min(max(bar.midX - card.width / 2, screen.minX + 8), screen.maxX - card.width - 8).rounded()
            let y = anchor.opensAbove ? bar.maxY + ImageLayout.gap : bar.minY - ImageLayout.gap - card.height
            return Spot(frame: CGRect(x: x, y: y, width: card.width, height: card.height), opensAbove: anchor.opensAbove)
        }
    }
}
