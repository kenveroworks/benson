import AppKit
import Combine
import SwiftUI

/// The drawings that the user is dragging, and how far they are by now. Only their place changes meanwhile.
@MainActor final class InkDrag: ObservableObject {
    @Published private(set) var offset = CGVector.zero
    /// The drawing that the user has clicked on.
    @Published var chosen: UUID?
    private(set) var items: Set<UUID> = []

    func move(_ items: Set<UUID>, by offset: CGVector) { (self.items, self.offset) = (items, offset) }
    func end() { move([], by: .zero) }
}

struct InkDragged: ViewModifier {
    @ObservedObject var drag: InkDrag
    @ObservedObject private var follower = MarkFollower.shared
    let item: UUID

    init(drag: InkDrag, item: UUID) { (self.drag, self.item) = (drag, item) }

    func body(content: Content) -> some View {
        let scrolled = follower.shifts[item] ?? .zero, isHeld = drag.items.contains(item)
        content
            .offset(x: scrolled.dx + (isHeld ? drag.offset.dx : 0), y: scrolled.dy + (isHeld ? drag.offset.dy : 0))
            .opacity(follower.away.contains(item) ? 0 : 1)
    }
}

/// The outline of the drawing that the user has clicked on, and the X that takes it away.
struct InkChoiceView: View {
    @ObservedObject var drag: InkDrag
    let page: InkPage, items: [HUDDrawing], screen: CGSize

    var body: some View {
        if let item = drag.chosen,
           let choice = InkGrab.choice(of: InkGrab.group(of: item, in: items), on: page, in: screen, textSize: InkPage.textSize) {
            let line = choice.box.insetBy(dx: -InkGrab.margin, dy: -InkGrab.margin), r = InkGrab.crossRadius
            ZStack(alignment: .topLeading) {
                RoundedRectangle(cornerRadius: 10)
                    .strokeBorder(Color(white: 0.55).opacity(0.8), style: StrokeStyle(lineWidth: 1.2, dash: [4, 4]))
                    .frame(width: line.width, height: line.height)
                    .offset(x: line.minX, y: line.minY)
                Image(systemName: "xmark")
                    .font(.system(size: 10, weight: .bold))
                    .foregroundStyle(.white)
                    .frame(width: 2 * r, height: 2 * r)
                    .background(Circle().fill(Color(white: 0.11)))
                    .overlay(Circle().strokeBorder(.white.opacity(0.35), lineWidth: 1))
                    .offset(x: choice.cross.x - r, y: choice.cross.y - r)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            .modifier(InkDragged(drag: drag, item: item))
        }
    }
}

/// Lets the user take hold of the drawings: a drag moves one, and a click or a drag chooses it, which shows an X that takes
/// it away.
/// The layer they are on lets everything through to the app below. So a press on ink is taken on its way there, or that app
/// would come to the front and the drawings of the other one go. Every other press goes on: beside the ink, the wheel, a right
/// click.
@MainActor final class InkHandle {
    /// A display with its ink. Coordinates have their origin at the top left of the main display.
    struct Sheet {
        let ink: InkPageStore
        let screen: CGRect
    }

    /// The display at a point. nil where something of Benson's own lies over the ink.
    var sheet: (CGPoint) -> Sheet? = { _ in nil }
    private weak var appState: AppState?
    private var presses: PressCatcher?
    private var held: (item: UUID, ids: Set<UUID>, sheet: Sheet, box: CGRect, from: CGPoint, isMoving: Bool)?
    /// The press that is still held has moved something, so it is no click.
    private var hasMoved = false
    /// The press that is still held was on ink or on the X, so the app below hears nothing of it.
    private var isOurs = false, isOnCross = false
    /// Where a drawing is chosen.
    private weak var marked: InkDrag?
    private var phases: AnyCancellable?

    /// `isNeeded`: there are drawings in sight. Without them no press is looked at.
    func follow(_ appState: AppState, isNeeded: Bool) {
        self.appState = appState
        guard isNeeded else {
            presses?.stop()
            (presses, phases) = (nil, nil)
            letGo()
            choose(nil)
            return
        }
        // Benson starts to work: a click on the X would not count then.
        phases = appState.$phase.sink { [weak self] in if !Self.isIdle($0) { self?.choose(nil) } }
        // In tests the mouse belongs to whoever runs them.
        guard presses == nil, NSWindow.showsBenson else { return }
        presses = PressCatcher(.init(
            take: { [weak self] in self?.press(at: $0) ?? false },
            move: { [weak self] in self?.drag(to: $0) },
            release: { [weak self] in self?.release(at: $0) ?? false }))
    }

    /// While Benson itself works, the screen is its own.
    private var isFree: Bool {
        guard let appState else { return false }
        return Self.isIdle(appState.phase) && !InputInjector.shared.isCurrentlyActing
    }

    private static func isIdle(_ phase: JarvisPhase) -> Bool { [.sleeping, .listening, .error].contains(phase) }

    /// True when there is ink to take hold of, or the X. A press anywhere else ends the choice.
    func press(at p: CGPoint) -> Bool {
        letGo()
        guard isFree, let appState, let sheet = sheet(p) else {
            choose(nil)
            return false
        }
        if crossed(at: p) != nil {
            (isOurs, isOnCross) = (true, true)
            return true
        }
        guard let item = InkGrab.item(at: local(p, on: sheet), on: sheet.ink.page, textSize: InkPage.textSize) else {
            choose(nil)
            return false
        }
        let ids = InkGrab.group(of: item, in: appState.drawings)
        if let chosen = marked?.chosen, !ids.contains(chosen) { choose(nil) }
        held = (item, ids, sheet, InkGrab.bounds(of: ids, on: sheet.ink.page, textSize: InkPage.textSize), p, false)
        isOurs = true
        return true
    }

    private func local(_ p: CGPoint, on sheet: Sheet) -> CGPoint { CGPoint(x: p.x - sheet.screen.minX, y: p.y - sheet.screen.minY) }

    /// The chosen drawing, when its X is at this point.
    private func crossed(at p: CGPoint) -> InkChoice? {
        guard let appState, let sheet = sheet(p), let item = sheet.ink.drag.chosen,
              let choice = InkGrab.choice(of: InkGrab.group(of: item, in: appState.drawings), on: sheet.ink.page, in: sheet.screen.size, textSize: InkPage.textSize)
        else { return nil }
        return InkGrab.isOnCross(local(p, on: sheet), of: choice) ? choice : nil
    }

    private func choose(_ item: UUID?, on drag: InkDrag? = nil) {
        if marked !== drag { marked?.chosen = nil }
        drag?.chosen = item
        marked = drag
    }

    func drag(to p: CGPoint) {
        guard let held else { return }
        // Benson starts to work: they stay where they are by now.
        guard isFree else { return drop(at: p) }
        let d = CGVector(dx: p.x - held.from.x, dy: p.y - held.from.y)
        guard held.isMoving || hypot(d.dx, d.dy) >= 4 else { return }
        if !held.isMoving { choose(held.item, on: held.sheet.ink.drag) }
        self.held?.isMoving = true
        hasMoved = true
        appState?.isDraggingDrawings = true
        held.sheet.ink.drag.move(held.ids, by: InkGrab.kept(d, of: held.box, in: held.sheet.screen.size))
    }

    private func drop(at p: CGPoint) {
        guard let held else { return }
        let d = CGVector(dx: p.x - held.from.x, dy: p.y - held.from.y)
        self.held = nil
        guard held.isMoving else { return }
        held.sheet.ink.drag.end()
        appState?.isDraggingDrawings = false
        // Dropped on another display, they are laid out again for that one.
        if let other = sheet(p), other.screen != held.sheet.screen {
            appState?.dragDrawings(held.ids, by: d, onto: other.screen)
            if let chosen = marked?.chosen { choose(chosen, on: other.ink.drag) }
        } else {
            appState?.dragDrawings(held.ids, by: InkGrab.kept(d, of: held.box, in: held.sheet.screen.size))
        }
    }

    /// False when the press was none of ours, but one for the app below.
    func release(at p: CGPoint) -> Bool {
        defer { letGo() }
        if isOnCross {
            // As on any button: it counts when it is let go there too.
            if isFree, let choice = crossed(at: p) {
                choose(nil)
                appState?.removeDrawings(choice.ids)
            }
            return true
        }
        let clicked = held
        drop(at: p)
        if let clicked, !hasMoved, isFree {
            choose(clicked.item, on: clicked.sheet.ink.drag)
            appState?.keepDrawings()
        }
        return isOurs
    }

    private func letGo() {
        held?.sheet.ink.drag.end()
        if held?.isMoving == true { appState?.isDraggingDrawings = false }
        held = nil
        (hasMoved, isOurs, isOnCross) = (false, false, false)
    }
}
