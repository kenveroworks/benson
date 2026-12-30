import AppKit
import Combine
import SwiftUI
import WebKit

/// The background tasks in a corner of the screen: the page of one of them, small and live, and a line for each other one.
/// The user puts them where they like, in the size they like, as a line or over the whole screen. They never take the
/// keyboard by themselves, and they come along to every Space.
@MainActor
final class ErrandCards: NSObject, NSWindowDelegate {
    static let shared = ErrandCards()

    private let defaults: UserDefaults
    private let look = ErrandCardLook()
    private var spot: ErrandSpot
    private var folding = ErrandFolding()
    private weak var desk: ErrandDesk?
    private var panel: ErrandPanel?
    private var browser: ErrandBrowserWindow?
    /// The size of what the cards hold.
    private var needed = CGSize.zero
    /// The shape that the panel has its place for.
    private var placed: ErrandCardLook.Shape?
    /// The screen in use when the panel came up, for as long as the user has not put it anywhere.
    private var home: String?
    private var isInHand = false
    /// Where the card goes in a new size while the user pulls at a side of it.
    private var pulling: ((CGSize) -> CGRect)?
    private var filled: NSScreen?
    private var whileFull: [AnyCancellable] = []
    private var dodges = 0

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        spot = .load(from: defaults)
        super.init()
        look.cards = self
        NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: .main) { [weak self] _ in
            Task { @MainActor in
                self?.leaveFull()
                self?.place()
            }
        }
    }

    func show(_ desk: ErrandDesk) {
        self.desk = desk
        guard !desk.errands.isEmpty else {
            leaveFull()
            panel?.orderOut(nil)
            (panel, placed, folding) = (nil, nil, ErrandFolding())
            return
        }
        folding.asks(desk.question)
        reshape()
        if panel == nil { make(desk) }
        if desk.question != nil { place() }
        panel?.comeForward()
    }

    private func make(_ desk: ErrandDesk) {
        home = NSScreen.main.map(TopBarDisplay.key)
        (look.width, look.isTop, look.isRight) = (spot.width, spot.isTop, spot.isRight)
        // `resizable` gives the edges their pointers. The pulling itself is done here.
        let panel = ErrandPanel(contentRect: NSRect(x: 0, y: 0, width: look.width, height: 300), styleMask: [.borderless, .nonactivatingPanel, .resizable], backing: .buffered, defer: false)
        panel.level = .floating
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        panel.isReleasedWhenClosed = false
        panel.hidesOnDeactivate = false
        panel.becomesKeyOnlyIfNeeded = true
        panel.backgroundColor = .clear
        panel.isOpaque = false
        panel.hasShadow = true
        panel.setAccessibilityLabel("Background tasks")
        panel.pull = { [weak self] in self?.pull($0) ?? false }
        panel.escape = { [weak self] in
            guard let self, self.filled != nil else { return false }
            self.leaveFull()
            return true
        }
        let view = NSHostingView(rootView: ErrandCard(desk: desk, look: look) { [weak self] in self?.fit($0) })
        view.sizingOptions = []
        panel.contentView = view
        self.panel = panel
        needed = view.fittingSize
        place()
    }

    // MARK: - Its place and size

    private func fit(_ size: CGSize) {
        guard size.height > 0, size != needed else { return }
        needed = size
        if let pulling { panel?.setFrame(pulling(size), display: true) } else if !isInHand { place() }
    }

    private func screen() -> NSScreen? {
        for key in [spot.display, home] {
            if let key, let screen = NSScreen.screens.first(where: { TopBarDisplay.key(for: $0) == key }) { return screen }
        }
        return NSScreen.main ?? NSScreen.screens.first
    }

    private func place() {
        guard let panel, let screen = filled ?? screen() else { return }
        let frame = filled == nil ? spot.frame(for: needed, in: screen.visibleFrame, isWhole: desk?.question != nil) : screen.frame
        if frame != panel.frame {
            panel.setFrame(frame, display: true)
            panel.invalidateShadow()
        }
        guard placed != look.shape else { return }
        placed = look.shape
        appear()
    }

    /// A new shape grows into its place.
    private func appear() {
        guard !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion, let layer = panel?.contentView?.layer else { return }
        // From the middle, wherever the layer has its anchor.
        let x = layer.bounds.width * (0.5 - layer.anchorPoint.x), y = layer.bounds.height * (0.5 - layer.anchorPoint.y)
        let small = CATransform3DTranslate(CATransform3DScale(CATransform3DMakeTranslation(x, y, 0), 0.94, 0.94, 1), -x, -y, 0)
        let grow = CABasicAnimation(keyPath: "transform"), show = CABasicAnimation(keyPath: "opacity")
        grow.fromValue = small
        show.fromValue = 0
        for (animation, name) in [(grow, "grow"), (show, "show")] {
            animation.duration = 0.18
            animation.timingFunction = CAMediaTimingFunction(name: .easeOut)
            layer.add(animation, forKey: name)
        }
    }

    /// Calls `move` with the way the mouse has gone, until the button is let go. False when it stayed where it was.
    private func follow(_ window: NSWindow, _ move: (CGSize) -> Void) -> Bool {
        let start = NSEvent.mouseLocation
        var hasMoved = false
        while let event = window.nextEvent(matching: [.leftMouseDragged, .leftMouseUp]), event.type == .leftMouseDragged {
            let now = NSEvent.mouseLocation, way = CGSize(width: now.x - start.x, height: now.y - start.y)
            guard hasMoved || hypot(way.width, way.height) > 3 else { continue }
            hasMoved = true
            move(way)
        }
        return hasMoved
    }

    /// The user took hold of the card. False when that was only a click.
    fileprivate func drag() -> Bool {
        guard let panel else { return false }
        guard filled == nil else { return follow(panel) { _ in } }
        let start = panel.frame.origin
        isInHand = true
        let hasMoved = follow(panel) { panel.setFrameOrigin(NSPoint(x: start.x + $0.width, y: start.y + $0.height)) }
        isInHand = false
        if hasMoved { putDown(on: NSScreen.screens.first { $0.frame.contains(NSEvent.mouseLocation) }) } else { place() }
        return hasMoved
    }

    private func pull(_ edge: ErrandEdge) -> Bool {
        guard let panel, look.shape == .card, let screen = panel.screen ?? screen() else { return false }
        let start = panel.frame, area = screen.visibleFrame, words = start.height - look.width / ErrandCard.ratio
        pulling = { edge.settled(start, to: $0, in: area) }
        let hasMoved = follow(panel) { move in
            let width = edge.width(start, pulledBy: move, words: words, ratio: ErrandCard.ratio, in: area)
            if width != look.width { look.width = width }
        }
        pulling = nil
        panel.invalidateShadow()
        if hasMoved { putDown(on: screen) }
        return true
    }

    /// Where it is now, it stays.
    private func putDown(on screen: NSScreen?) {
        guard let panel, let screen = screen ?? self.screen() else { return }
        spot = ErrandSpot(panel.frame, width: look.width, in: screen.visibleFrame, display: TopBarDisplay.key(for: screen))
        spot.save(to: defaults)
        if look.isTop != spot.isTop { look.isTop = spot.isTop }
        if look.isRight != spot.isRight { look.isRight = spot.isRight }
        place()
    }

    // MARK: - A line, a card, the whole screen

    /// The panel follows when the cards say how large they are in the new shape (`fit`).
    private func reshape() {
        let shape: ErrandCardLook.Shape = filled != nil ? .full : folding.isFolded ? .folded : .card
        if look.shape != shape { look.shape = shape }
    }

    fileprivate func fold() {
        folding.user(folds: true, question: desk?.question)
        if filled != nil { leaveFull() } else { reshape() }
    }

    fileprivate func unfold() {
        folding.user(folds: false, question: nil)
        reshape()
    }

    fileprivate func toggleFull() {
        guard filled == nil else { return leaveFull() }
        guard let panel, let screen = panel.screen ?? screen() else { return }
        filled = screen
        look.room = screen.frame.size
        look.top = max(screen.safeAreaInsets.top, screen.frame.maxY - screen.visibleFrame.maxY)
        // Over the menu bar and the Dock, and under Benson's own bar.
        panel.level = .statusBar
        panel.hasShadow = false
        reshape()
        panel.makeKey()
        let workspace = NSWorkspace.shared.notificationCenter
        whileFull = [
            workspace.publisher(for: NSWorkspace.didActivateApplicationNotification).map { _ in }.eraseToAnyPublisher(),
            workspace.publisher(for: NSWorkspace.activeSpaceDidChangeNotification).map { _ in }.eraseToAnyPublisher(),
            // Benson does something on the screen itself.
            AppState.shared.$phase.dropFirst().filter { $0 == .acting }.map { _ in }.eraseToAnyPublisher(),
        ].map { $0.sink { [weak self] in Task { @MainActor in self?.leaveFull() } } }
    }

    private func leaveFull() {
        guard filled != nil else { return }
        (filled, whileFull) = (nil, [])
        panel?.level = .floating
        panel?.hasShadow = true
        reshape()
        // The app in front gets the keyboard back.
        if panel?.isKeyWindow == true {
            panel?.orderOut(nil)
            panel?.comeForward()
        }
    }

    /// While Benson presses what lies under the cards, the press goes through them.
    func withTemporaryDodge<T>(for points: [CGPoint], _ body: @MainActor () async -> T) async -> T {
        guard let panel, panel.isVisible, let top = NSScreen.screens.first?.frame.maxY,
              points.contains(where: { panel.frame.insetBy(dx: -8, dy: -8).contains(NSPoint(x: $0.x, y: top - $0.y)) }) else { return await body() }
        leaveFull()
        dodges += 1
        panel.ignoresMouseEvents = true
        defer {
            dodges -= 1
            if dodges == 0 { panel.ignoresMouseEvents = false }
        }
        return await body()
    }

    // MARK: - The page in a window of its own

    func open(_ errand: Errand, at desk: ErrandDesk) {
        leaveFull()
        desk.open(errand)
        browser?.close()
        let window = ErrandBrowserWindow(errand: errand, desk: desk)
        browser = window
        window.window.delegate = self
        NSApp.activate()
        window.window.comeForward(withKeyboard: true)
    }

    func closeBrowser() { browser?.window.performClose(nil) }

    func windowWillClose(_ notification: Notification) {
        guard let closing = notification.object as? NSWindow, closing === browser?.window else { return }
        browser?.close()
        browser = nil
    }
}

/// Borderless, and still able to take what the user types in its field.
private final class ErrandPanel: NSPanel {
    /// The user took hold of a side or a corner. True when the card can be pulled.
    var pull: ((ErrandEdge) -> Bool)?
    var escape: (() -> Bool)?

    override var canBecomeKey: Bool { true }

    override func sendEvent(_ event: NSEvent) {
        if event.type == .leftMouseDown {
            let edge = ErrandEdge.at(event.locationInWindow, of: frame.size)
            if !edge.isEmpty, pull?(edge) == true { return }
        }
        if event.type == .keyDown, event.keyCode == 53, escape?() == true { return }
        super.sendEvent(event)
    }
}

// MARK: - The card

/// How the cards stand on the screen at this moment.
@MainActor
final class ErrandCardLook: ObservableObject {
    enum Shape { case folded, card, full }

    @Published var shape = Shape.card
    @Published var width = ErrandSpot.usualWidth
    /// It hangs from the top of the screen and grows downwards. The other tasks stand below it then.
    @Published var isTop = false
    /// It stands on the right of the screen and grows to the left.
    @Published var isRight = true
    /// The screen that it fills, and what the notch and the menu bar take of its top.
    @Published var room = CGSize.zero
    @Published var top: CGFloat = 0
    /// Nil where it is only drawn, as in tests.
    weak var cards: ErrandCards?
}

struct ErrandCard: View {
    static let ratio = ErrandPage.size.width / ErrandPage.size.height
    static let lineWidth: CGFloat = 264

    @ObservedObject var desk: ErrandDesk
    @ObservedObject var look: ErrandCardLook
    var fit: ((CGSize) -> Void)?

    private var isFull: Bool { look.shape == .full }

    var body: some View {
        VStack(spacing: isFull ? 14 : 6) {
            if look.shape == .folded {
                ForEach(desk.errands) { ErrandLine(errand: $0, desk: desk, look: look, holdsPages: $0.id == desk.frontID) }
            } else {
                if !isFull, !look.isTop { others }
                if let front = desk.front { ErrandFront(errand: front, desk: desk, look: look) }
                if isFull { HStack(spacing: 8) { others.frame(maxWidth: Self.lineWidth) } } else if look.isTop { others }
            }
        }
        .padding(.top, isFull ? look.top + 8 : 0)
        .padding([.horizontal, .bottom], isFull ? 20 : 0)
        .frame(width: isFull ? look.room.width : look.shape == .folded ? Self.lineWidth : look.width, height: isFull ? look.room.height : nil)
        .fixedSize(horizontal: false, vertical: !isFull)
        .overlay {
            if look.shape == .card, desk.errands.count == 1 {
                ErrandCorner(isLeft: look.isRight, isTop: !look.isTop)
                    .stroke(.white.opacity(0.75), style: StrokeStyle(lineWidth: 2.5, lineCap: .round))
                    // The page behind it can be white.
                    .shadow(color: .black.opacity(0.7), radius: 1.5)
                    .allowsHitTesting(false)
                    .accessibilityHidden(true)
            }
        }
        .background(isFull ? Color.black : .clear)
        .background(GeometryReader { box in Color.clear.onChange(of: box.size, initial: true) { fit?(box.size) } })
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: look.isTop ? .top : .bottom)
        .environment(\.colorScheme, .dark)
    }

    private var others: some View {
        ForEach(desk.errands.filter { $0.id != desk.frontID }) { ErrandLine(errand: $0, desk: desk, look: look) }
    }

    static func shape(_ radius: CGFloat = 18) -> some InsettableShape { RoundedRectangle(cornerRadius: radius, style: .continuous) }
}

/// Shows that the card can be pulled larger, in the corner that moves then.
struct ErrandCorner: Shape {
    let isLeft: Bool, isTop: Bool

    func path(in rect: CGRect) -> Path {
        let round: CGFloat = 18, inside: CGFloat = 6
        let middle = CGPoint(x: isLeft ? rect.minX + round : rect.maxX - round, y: isTop ? rect.minY + round : rect.maxY - round)
        let start: Double = isTop ? (isLeft ? 180 : 270) : (isLeft ? 90 : 0)
        var path = Path()
        path.addArc(center: middle, radius: round - inside, startAngle: .degrees(start + 8), endAngle: .degrees(start + 82), clockwise: false)
        return path
    }
}

/// The task whose page shows.
private struct ErrandFront: View {
    @ObservedObject var errand: Errand
    @ObservedObject var desk: ErrandDesk
    @ObservedObject var look: ErrandCardLook
    @State private var answer = ""
    /// A click meant for something else can't say yes to a question that has only just come up.
    @State private var isReady = false

    private var isFull: Bool { look.shape == .full }
    private var isOpen: Bool { desk.openID == errand.id }

    var body: some View {
        VStack(spacing: isFull ? 14 : 0) {
            ZStack {
                Color(white: 0.12)
                ErrandStage(pages: desk.hosted, front: isOpen ? nil : errand.page.view)
                if isOpen { Text("Open in its window").font(.system(size: 13)).foregroundStyle(.white.opacity(0.6)) }
            }
            .aspectRatio(ErrandCard.ratio, contentMode: .fit)
            .clipShape(ErrandCard.shape(isFull ? 12 : 0))
            .overlay(ErrandGrip(cards: look.cards) { look.cards?.open(errand, at: desk) })
            .help("Click to open the page. You can sign in there, or take over.")
            .accessibilityElement()
            .accessibilityAddTraits(.isButton)
            .accessibilityLabel("Open the page of \(errand.name)")
            .accessibilityAction { look.cards?.open(errand, at: desk) }
            .frame(maxHeight: isFull ? .infinity : nil)
            VStack(alignment: .leading, spacing: 8) {
                head
                words
                controls
            }
            .padding(.horizontal, isFull ? 0 : 14)
            .padding(.top, isFull ? 0 : 10)
            .padding(.bottom, isFull ? 0 : 13)
            .frame(maxWidth: isFull ? 640 : .infinity)
            .background(ErrandGrip(cards: look.cards))
        }
        .foregroundStyle(.white)
        .background(.black)
        .clipShape(ErrandCard.shape(isFull ? 0 : 18))
        .overlay(ErrandCard.shape().strokeBorder(.white.opacity(isFull ? 0 : 0.13), lineWidth: 1).allowsHitTesting(false))
        .task(id: errand.state) {
            isReady = false
            answer = ""
            try? await Task.sleep(for: .milliseconds(700))
            isReady = !Task.isCancelled
        }
    }

    /// What can't be pressed lets the mouse through to the grip behind it.
    private var head: some View {
        HStack(spacing: 7) {
            ErrandSign(state: errand.state).allowsHitTesting(false)
            Text(errand.name).font(.system(size: 13, weight: .semibold)).lineLimit(1).allowsHitTesting(false)
            Spacer(minLength: 4)
            if isFull || look.width >= 270 {
                TimelineView(.periodic(from: errand.startedAt, by: 1)) { now in
                    Text(errand.clock(at: now.date)).font(.system(size: 11).monospacedDigit()).foregroundStyle(.white.opacity(0.5)).fixedSize()
                }
                .allowsHitTesting(false)
            }
            HStack(spacing: 2) {
                button("minus", "Minimize") { look.cards?.fold() }
                button(isFull ? "arrow.down.right.and.arrow.up.left" : "arrow.up.left.and.arrow.down.right", isFull ? "Leave full screen" : "Full screen") { look.cards?.toggleFull() }
                button("xmark", errand.state.isOver ? "Close" : "Stop and close") { desk.close(errand) }
            }
        }
    }

    private func button(_ symbol: String, _ name: String, action: @escaping () -> Void) -> some View {
        Button(action: action) { Image(systemName: symbol).font(.system(size: 10, weight: .bold)).frame(width: 20, height: 20).contentShape(Rectangle()) }
            .buttonStyle(.plain)
            .foregroundStyle(.white.opacity(0.6))
            .help(name)
            .accessibilityLabel(name)
    }

    private var isTold: Bool { errand.state != .working }

    private var words: some View {
        ViewThatFits(in: .vertical) {
            said
            ScrollView { said }
        }
        .frame(maxHeight: 150)
        .fixedSize(horizontal: false, vertical: true)
        .allowsHitTesting(isTold)
    }

    private var said: some View {
        TimelineView(.periodic(from: errand.startedAt, by: 1)) { now in
            Text(errand.isHeld && !isTold ? "Waits while you have the page open" : errand.words(at: now.date))
                .font(.system(size: 13))
                .foregroundStyle(.white.opacity(isTold ? 0.95 : 0.62))
                .lineSpacing(1.5)
                .frame(maxWidth: .infinity, alignment: .leading)
                .fixedSize(horizontal: false, vertical: true)
                .textSelection(.enabled)
        }
    }

    @ViewBuilder
    private var controls: some View {
        switch errand.state {
        case .working: EmptyView()
        case .asking(_, yesNo: true):
            HStack(spacing: 8) {
                Button("No") { errand.reply("") }.buttonStyle(ConfirmCardButton(fill: ConfirmCard.quiet))
                Button("Yes") { if isReady { errand.reply(Errand.yes) } }.buttonStyle(ConfirmCardButton(fill: ConfirmCard.blue)).opacity(isReady ? 1 : 0.6)
            }
        case .asking(_, yesNo: false):
            HStack(spacing: 8) {
                TextField("Your answer", text: $answer)
                    .textFieldStyle(.plain)
                    .font(.system(size: 13))
                    .padding(.horizontal, 10)
                    .frame(height: 26)
                    .background(.white.opacity(0.1), in: Capsule())
                    .onSubmit(send)
                Button(answer.isEmpty ? "Go On" : "Send", action: send).buttonStyle(ConfirmCardButton(fill: ConfirmCard.blue, isSmall: true))
            }
            if !errand.asksFor.isEmpty {
                Text("Your answer is only for \(errand.asksFor).").font(.system(size: 11)).foregroundStyle(.white.opacity(0.62)).fixedSize(horizontal: false, vertical: true)
            }
        case .done(let text):
            HStack(spacing: 6) {
                Button("Copy") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(text, forType: .string)
                }
                .buttonStyle(ConfirmCardButton(fill: ConfirmCard.quiet, isSmall: true))
                Button("Open Page") { look.cards?.open(errand, at: desk) }.buttonStyle(ConfirmCardButton(fill: ConfirmCard.quiet, isSmall: true))
            }
        case .stopped: EmptyView()
        }
    }

    private func send() {
        let words = answer.trimmingCharacters(in: .whitespacesAndNewlines)
        if isOpen { look.cards?.closeBrowser() }
        errand.reply(words)
    }
}

/// One of the others, or each of them while the cards are folded. A click brings its page up.
private struct ErrandLine: View {
    @ObservedObject var errand: Errand
    @ObservedObject var desk: ErrandDesk
    @ObservedObject var look: ErrandCardLook
    /// While the cards are folded, the pages go on in the line of the one in front.
    var holdsPages = false

    var body: some View {
        HStack(spacing: 7) {
            if holdsPages {
                ErrandStage(pages: desk.hosted, front: desk.openID == errand.id ? nil : errand.page.view)
                    .frame(width: 33, height: 22)
                    .background(Color(white: 0.12))
                    .clipShape(ErrandCard.shape(4))
                    .padding(.leading, -4)
            }
            ErrandSign(state: errand.state)
            Text(errand.name).font(.system(size: 12, weight: .semibold)).lineLimit(1).layoutPriority(1)
            Text(errand.words).font(.system(size: 12)).foregroundStyle(.white.opacity(0.62)).lineLimit(1)
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 14)
        .frame(height: 34)
        .foregroundStyle(.white)
        .background(.black, in: Capsule())
        .overlay(Capsule().strokeBorder(.white.opacity(0.13), lineWidth: 1))
        .overlay(ErrandGrip(cards: look.cards, click: bringUp))
        .accessibilityElement(children: .ignore)
        .accessibilityAddTraits(.isButton)
        .accessibilityLabel("\(errand.name), \(errand.stateName)")
        .accessibilityAction(.default, bringUp)
    }

    private func bringUp() {
        desk.frontID = errand.id
        if look.shape == .folded { look.cards?.unfold() }
    }
}

/// Where the cards can be taken hold of: they go along with the mouse, and a press without moving is a click.
private struct ErrandGrip: NSViewRepresentable {
    weak var cards: ErrandCards?
    var click: (() -> Void)?

    init(cards: ErrandCards?, click: (() -> Void)? = nil) { (self.cards, self.click) = (cards, click) }

    func makeNSView(context: Context) -> ErrandGripView { ErrandGripView() }
    func updateNSView(_ view: ErrandGripView, context: Context) { (view.cards, view.click) = (cards, click) }
}

private final class ErrandGripView: NSView {
    weak var cards: ErrandCards?
    var click: (() -> Void)?

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
    override func mouseDown(with event: NSEvent) { if cards?.drag() != true { click?() } }
}

private struct ErrandSign: View {
    let state: Errand.State

    var body: some View {
        Group {
            switch state {
            case .working: ProgressView().controlSize(.mini)
            case .asking: Image(systemName: "questionmark.circle.fill").foregroundStyle(.orange)
            case .done: Image(systemName: "checkmark.circle.fill").foregroundStyle(ConfirmCard.green)
            case .stopped: Image(systemName: "stop.circle.fill").foregroundStyle(.white.opacity(0.5))
            }
        }
        .font(.system(size: 13))
        .frame(width: 15, height: 15)
        .accessibilityHidden(true)
    }
}

// MARK: - The pages

/// All pages, with one on top. The others stay under it, because a page that is in no window goes to sleep.
private struct ErrandStage: NSViewRepresentable {
    let pages: [WKWebView]
    let front: WKWebView?

    func makeNSView(context: Context) -> ErrandStageView { ErrandStageView() }
    func updateNSView(_ stage: ErrandStageView, context: Context) { stage.show(pages, front: front) }
}

/// Pages in their full size, drawn small. Only a picture: the mouse goes past it.
final class ErrandStageView: NSView {
    override init(frame: NSRect) {
        super.init(frame: frame)
        wantsLayer = true
        clipsToBounds = true
    }

    required init?(coder: NSCoder) { nil }

    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    func show(_ pages: [WKWebView], front: WKWebView?) {
        for old in subviews where !pages.contains(where: { $0 === old }) { old.removeFromSuperview() }
        for page in pages where page.superview !== self { addSubview(page, positioned: .below, relativeTo: nil) }
        if let front, front.superview === self, subviews.last !== front { addSubview(front, positioned: .above, relativeTo: nil) }
        needsLayout = true
    }

    override func layout() {
        super.layout()
        layer?.sublayerTransform = CATransform3DMakeScale(frame.width / ErrandPage.size.width, frame.height / ErrandPage.size.height, 1)
        for page in subviews { page.frame = NSRect(origin: .zero, size: ErrandPage.size) }
    }
}

/// The page in full size, for the user's own hand: to sign in, to look, to finish it themselves.
@MainActor
final class ErrandBrowserWindow {
    let window: NSWindow
    private let errand: Errand
    private weak var desk: ErrandDesk?

    init(errand: Errand, desk: ErrandDesk) {
        (self.errand, self.desk) = (errand, desk)
        let screen = NSScreen.main?.visibleFrame.size ?? ErrandPage.size
        let size = NSSize(width: min(ErrandPage.size.width, screen.width - 40), height: min(ErrandPage.size.height + ErrandAddress.height, screen.height - 60))
        let window = HandWindow(contentRect: NSRect(origin: .zero, size: size), styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        window.collectionBehavior = .fullScreenPrimary
        window.touched = { [weak desk] in desk?.userDidSomething() }
        window.title = errand.name
        window.isReleasedWhenClosed = false
        self.window = window
        let shell = NSView(frame: NSRect(origin: .zero, size: size))
        let bar = NSHostingView(rootView: ErrandAddress(page: errand.page.view) { [weak window] in window?.performClose(nil) })
        bar.frame = NSRect(x: 0, y: size.height - ErrandAddress.height, width: size.width, height: ErrandAddress.height)
        bar.autoresizingMask = [.width, .minYMargin]
        let page = errand.page.view
        page.frame = NSRect(x: 0, y: 0, width: size.width, height: size.height - ErrandAddress.height)
        page.autoresizingMask = [.width, .height]
        shell.addSubview(page)
        shell.addSubview(bar)
        window.contentView = shell
        window.center()
        window.initialFirstResponder = page
    }

    func close() {
        guard window.contentView != nil else { return }
        window.delegate = nil
        window.contentView = nil
        errand.page.view.autoresizingMask = []
        errand.page.view.frame = NSRect(origin: .zero, size: ErrandPage.size)
        window.orderOut(nil)
        if desk?.openID == errand.id { desk?.letGo() }
    }
}

/// Knows when the user does something in it.
private final class HandWindow: NSWindow {
    var touched: (() -> Void)?

    override func sendEvent(_ event: NSEvent) {
        if event.type == .keyDown || event.type == .leftMouseDown, contentLayoutRect.contains(event.locationInWindow) || event.type == .keyDown { touched?() }
        super.sendEvent(event)
    }
}

/// Where the page really is. Nothing a page draws can stand here.
struct ErrandAddress: View {
    static let height: CGFloat = 40
    let page: WKWebView
    let done: () -> Void
    @State private var url: URL?

    var body: some View {
        HStack(spacing: 10) {
            Button { page.goBack() } label: { Image(systemName: "chevron.left") }.buttonStyle(.borderless).accessibilityLabel("Back")
            Image(systemName: url?.scheme == "https" ? "lock.fill" : "exclamationmark.triangle.fill").font(.system(size: 11)).foregroundStyle(.secondary)
            Text(url?.host ?? "").font(.system(size: 13, weight: .medium)).lineLimit(1).truncationMode(.head)
            Spacer(minLength: 8)
            Text("\(AssistantName.current) waits while this is open.").font(.system(size: 12)).foregroundStyle(.secondary).lineLimit(1)
            Button("Give Back", action: done).keyboardShortcut(.none)
        }
        .padding(.horizontal, 12)
        .frame(maxWidth: .infinity)
        .frame(height: Self.height)
        .background(.bar)
        .onReceive(page.publisher(for: \.url)) { url = $0 }
    }
}
