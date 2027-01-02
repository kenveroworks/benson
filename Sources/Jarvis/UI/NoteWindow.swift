import AppKit
import Combine
import SwiftUI

/// Buttons work with the first click, whichever app is in front.
private final class NoteHost: NSHostingView<AnyView> {
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}

/// Keeps its place even where macOS would push it back onto the screen.
private final class NotePanel: NSPanel {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }
    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect { frameRect }
}

/// The card of the notes, under the bar. It stays until the user closes it, and makes room for a question, an answer, a picture
/// and whatever Benson does meanwhile. In a call the offer to take notes has the same place, and so has the one about the
/// language (`LanguageOffer`).
@MainActor
final class NoteWindow {
    static let shared = NoteWindow()
    private static let gap: CGFloat = 7

    private var state: AppState?
    private var panel: NotePanel?
    private var host: NoteHost?
    private var watching: Set<AnyCancellable> = []
    private var shown: (card: NoteCard, parts: CGFloat, height: CGFloat)?
    private enum Offer: Equatable { case notes, language(String) }
    private var offer: Offer?

    func start(appState: AppState = .shared) {
        state = appState
        let changes: [AnyPublisher<Void, Never>] = [
            appState.$noteCard.map { _ in }.eraseToAnyPublisher(),
            appState.$offersNotes.map { _ in }.eraseToAnyPublisher(),
            appState.$offeredLanguage.map { _ in }.eraseToAnyPublisher(),
            appState.$phase.map { _ in }.eraseToAnyPublisher(),
            appState.$pendingConfirmation.map { _ in }.eraseToAnyPublisher(),
            appState.$answeredQuestion.map { _ in }.eraseToAnyPublisher(),
            appState.$replyText.map { $0 != nil }.removeDuplicates().map { _ in }.eraseToAnyPublisher(),
            ImageDesk.shared.objectWillChange.map { _ in }.eraseToAnyPublisher()
        ]
        Publishers.MergeMany(changes)
            .receive(on: RunLoop.main)
            .sink { [weak self] in self?.sync() }
            .store(in: &watching)
        appState.$stealthOnScreenShare
            .receive(on: RunLoop.main)
            .sink { [weak self] _ in self?.hideFromPictures() }
            .store(in: &watching)
    }

    /// The bar was dragged, is on another display now, or the list under it grew.
    func barDidMove() {
        if panel?.isVisible == true { sync() }
    }

    private func sync() {
        guard let state, state.noteCard != nil || state.offersNotes || state.offeredLanguage != nil else {
            shown = nil
            return hide(for: true)
        }
        let isBusy = [.thinking, .acting].contains(state.phase) || state.questionOnScreen != nil || state.replyText != nil || ImageDesk.shared.isShowing
        guard !isBusy, let anchor = StatusPillController.shared.currentAnchor(appState: state) else { return hide(for: false) }
        let screen = NSScreen.screens.first { $0.frame == anchor.screenFrame }?.visibleFrame ?? anchor.screenFrame
        guard let card = state.noteCard else {
            let now = state.offersNotes ? Offer.notes : .language(state.offeredLanguage?.name ?? "")
            let view = switch now {
            case .notes: AnyView(NoteOfferView { NotesDesk.shared.answer($0) })
            case .language(let name): AnyView(LanguageOfferView(language: name) { SpokenLanguage.shared.answerOffer($0) })
            }
            if offer != now || host == nil { place(view) }
            (shown, offer) = (nil, now)
            return show(height: ceil(NSHostingView(rootView: view).fittingSize.height), at: anchor, on: screen)
        }
        let parts = shown?.card == card ? shown?.parts ?? 0 : NoteCardView.partsHeight(card)
        var view = NoteCardView(card: card, height: min(parts, NoteCardView.tallest), offersAlways: card.isCall && !state.takesNotesInCalls) { [weak self] in self?.act($0) }
        let room = Self.room(at: anchor, on: screen), tall = NoteCardView.fullHeight(view)
        let least = tall - view.height
        if tall > room { view.height = max(80, view.height - (tall - room)) }
        if offer != nil || host == nil || shown?.card != card || shown?.height != view.height { place(view.id(card.madeAt)) }
        (shown, offer) = ((card, parts, view.height), nil)
        show(height: min(tall, max(room, least)), at: anchor, on: screen)
    }

    private func place(_ view: some View) {
        if let host { host.rootView = AnyView(view) } else { makePanel(AnyView(view)) }
    }

    private func show(height: CGFloat, at anchor: StatusPillController.Anchor, on screen: CGRect) {
        guard let panel else { return }
        hideFromPictures()
        panel.setFrame(Self.frame(height: height, at: anchor, on: screen), display: true)
        if !panel.isVisible { panel.comeForward() }
    }

    /// The others in a call are not to see the offer (`CallOffer.isScreenWatched` is the other half of that).
    private func hideFromPictures() { panel?.sharingType = offer == .notes || state?.stealthOnScreenShare == true ? .none : .readOnly }

    /// How tall the card can be between the bar and the edge of the screen.
    static func room(at anchor: StatusPillController.Anchor, on screen: CGRect) -> CGFloat {
        (anchor.opensAbove ? screen.maxY - anchor.barFrame.maxY : anchor.barFrame.minY - screen.minY) - gap - 8
    }

    static func frame(height: CGFloat, at anchor: StatusPillController.Anchor, on screen: CGRect) -> CGRect {
        let bar = anchor.barFrame, width = NoteCardView.width
        let x = min(max(bar.midX - width / 2, screen.minX + 8), screen.maxX - width - 8).rounded()
        return CGRect(x: x, y: anchor.opensAbove ? bar.maxY + gap : bar.minY - gap - height, width: width, height: height)
    }

    private func hide(for good: Bool) {
        panel?.orderOut(nil)
        guard good, let panel else { return }
        panel.close()
        (self.panel, host) = (nil, nil)
    }

    private func act(_ action: NoteCardView.Action) {
        guard let card = state?.noteCard else { return }
        switch action {
        case .copy: _ = SystemToolsEngine.shared.setClipboard(card.words)
        case .save: NotesDesk.shared.save()
        case .showInFinder: if let file = card.savedAs { NSWorkspace.shared.activateFileViewerSelecting([file]) }
        case .close: state?.noteCard = nil
        case .always: state?.takesNotesInCalls = true
        }
    }

    private func makePanel(_ view: AnyView) {
        let panel = NotePanel(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.level = .statusBar
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hasShadow = false
        panel.hidesOnDeactivate = false
        panel.becomesKeyOnlyIfNeeded = true
        panel.isReleasedWhenClosed = false
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        let host = NoteHost(rootView: view)
        host.sizingOptions = []
        host.autoresizingMask = [.width, .height]
        panel.contentView = host
        (self.panel, self.host) = (panel, host)
    }
}
