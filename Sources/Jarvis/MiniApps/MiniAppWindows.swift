import AppKit
import SwiftUI
import WebKit

/// The windows of the mini apps. One opens as a small note while its app is written, and turns into the app. It floats above
/// the other windows and leaves the keyboard where it is until the user clicks in it.
@MainActor
final class MiniAppWindows {
    static let shared = MiniAppWindows(store: .shared)
    static let maxOpen = 6

    /// Has the app written: a new one, or the given one with a change.
    typealias Write = @MainActor (_ changing: MiniApp?) async throws -> MiniApp

    let store: MiniAppStore
    private(set) var open: [MiniAppWindow] = []

    init(store: MiniAppStore) { self.store = store }

    /// The open or kept app that the user means by this name.
    func find(_ name: String?) -> MiniApp? {
        guard let name, case let wanted = Self.words(name), !wanted.isEmpty else { return nil }
        return everyOne.first { Self.words($0.name) == wanted }
    }

    /// Those on the screen first, then the rest of the kept ones.
    private var everyOne: [MiniApp] {
        var seen: Set<UUID> = []
        return (open.compactMap(\.app) + store.all).filter { seen.insert($0.id).inserted }
    }

    /// What `kind` of a step would delete: the app of that name, or all there are.
    func toDelete(_ kind: String?, name: String?) -> [MiniApp] {
        switch kind {
        case "delete": return find(name).map { [$0] } ?? []
        case "delete_all": return everyOne
        default: return []
        }
    }

    /// Closed first: a window that closes may still write what its app saved.
    func delete(_ apps: [MiniApp]) {
        for app in apps {
            window(of: app)?.close()
            store.delete(app.id)
        }
    }

    /// Without what people say around a name: "my tip calculator app" is "Tip Calculator".
    static func words(_ name: String) -> [String] {
        let all = name.lowercased().split { !$0.isLetter && !$0.isNumber }.map(String.init)
        let kept = all.filter { !["my", "the", "a", "an", "app", "mini"].contains($0) }
        return kept.isEmpty ? all : kept
    }

    /// The words without the names of the mini apps there are: "open my tip calculator" is not about the Mac's own calculator.
    func leavingOutNames(_ said: String) -> String {
        let names = (open.map(\.name) + store.all.map(\.name)).map(Self.words).filter { !$0.isEmpty }.sorted { $0.count > $1.count }
        guard !names.isEmpty else { return said }
        var left = said.split(whereSeparator: \.isWhitespace).map(String.init)
        for name in names {
            // Every part is one word here: a name with a hyphen was cut in two above.
            let plain = left.map { $0.lowercased().filter { $0.isLetter || $0.isNumber } }
            guard left.count >= name.count, let at = (0...(left.count - name.count)).first(where: { Array(plain[$0..<($0 + name.count)]) == name }) else { continue }
            left.removeSubrange(at..<(at + name.count))
        }
        return left.joined(separator: " ")
    }

    func names(oneIn said: String) -> Bool { leavingOutNames(said) != said }

    func window(of app: MiniApp) -> MiniAppWindow? { open.first { $0.app?.id == app.id } }

    func show(_ app: MiniApp) {
        if let window = window(of: app) { return window.bringForward() }
        add(MiniAppWindow(app: app, windows: self))
    }

    /// Does nothing for a name without a letter or digit in it.
    func rename(_ id: UUID, to raw: String) {
        guard let name = MiniApp.name(raw), var app = open.first(where: { $0.app?.id == id })?.app ?? store.all.first(where: { $0.id == id }) else { return }
        app.name = name
        open.first { $0.app?.id == id }?.rename(name)
        if store.isKept(id) { store.keep(app) }
    }

    /// For a name that was not heard quite right. The user's own app comes before one of the Mac's with a name like it.
    var named: [NamedThing] {
        everyOne.map { NamedThing(name: $0.name, place: .tab, target: .miniApp($0.name), habit: 1) }
    }

    enum Start: Equatable { case new, change, tooMany, stillBuilding }

    /// Returns at once. The app comes when it is written.
    @discardableResult
    func make(name: String?, write: @escaping Write) -> Start {
        Tips.shared.wasUsed(.miniApp)
        if let name, open.contains(where: { $0.isBuilding && Self.words($0.name) == Self.words(name) }) { return .stillBuilding }
        if let app = find(name) {
            show(app)
            window(of: app)?.build(write)
            return .change
        }
        guard open.count < Self.maxOpen else { return .tooMany }
        let window = MiniAppWindow(name: MiniApp.name(name) ?? "your app", windows: self)
        add(window)
        window.build(write)
        return .new
    }

    /// For the model, or nil when there are none.
    func note() -> String? {
        let shown = open.map { $0.isBuilding ? "\($0.name) (being made)" : "\($0.name) (open)" }
        let rest = store.all.filter { app in !open.contains { $0.app?.id == app.id } }.map(\.name)
        guard !shown.isEmpty || !rest.isEmpty else { return nil }
        return "MINI APPS THERE ARE: " + (shown + rest).prefix(20).joined(separator: ", ")
    }

    fileprivate func add(_ window: MiniAppWindow) {
        open.append(window)
        window.place(above: open.count - 1)
        window.bringForward()
    }

    fileprivate func closed(_ window: MiniAppWindow) { open.removeAll { $0 === window } }
}

/// One mini app in its window.
@MainActor
final class MiniAppWindow: NSObject, NSWindowDelegate, WKScriptMessageHandler, ObservableObject {
    static let noteSize = NSSize(width: 300, height: 92)
    static let margin: CGFloat = 28

    @Published private(set) var app: MiniApp?
    @Published private(set) var problem: String?
    @Published private(set) var isBuilding = false
    @Published private(set) var isKept = false
    private(set) var name: String

    let panel: NSPanel
    private unowned let windows: MiniAppWindows
    private var seal: MiniAppGuard?
    private var web: WKWebView?
    private var work: Task<Void, Never>?
    private var write: MiniAppWindows.Write?
    private var pendingSave: Task<Void, Never>?

    init(name: String, windows: MiniAppWindows) {
        self.name = name
        self.windows = windows
        panel = NSPanel(
            contentRect: NSRect(origin: .zero, size: Self.noteSize), styleMask: [.titled, .closable, .resizable, .nonactivatingPanel], backing: .buffered, defer: false
        )
        super.init()
        panel.title = name
        panel.level = .floating
        panel.collectionBehavior = [.fullScreenAuxiliary]
        panel.isReleasedWhenClosed = false
        panel.hidesOnDeactivate = false
        panel.becomesKeyOnlyIfNeeded = true
        for button in [NSWindow.ButtonType.miniaturizeButton, .zoomButton] { panel.standardWindowButton(button)?.isHidden = true }
        panel.delegate = self
        let keep = NSTitlebarAccessoryViewController()
        keep.layoutAttribute = .right
        // Room for the button from the start: it only shows when there is an app to keep.
        let button = NSHostingView(rootView: MiniAppKeepButton(window: self).frame(width: 84, height: 28, alignment: .trailing))
        button.frame = NSRect(x: 0, y: 0, width: 84, height: 28)
        keep.view = button
        panel.addTitlebarAccessoryViewController(keep)
        showNote()
    }

    convenience init(app: MiniApp, windows: MiniAppWindows) {
        self.init(name: app.name, windows: windows)
        isKept = windows.store.isKept(app.id)
        self.app = app
        Task { await self.showApp() }
    }

    // MARK: - Writing it

    func build(_ write: @escaping MiniAppWindows.Write) {
        self.write = write
        work?.cancel()
        problem = nil
        isBuilding = true
        if web == nil { showNote() }
        let before = app
        work = Task { [weak self] in
            do {
                var made = try await write(before)
                guard let self, !Task.isCancelled else { return }
                if let now = self.app {
                    // The same app with a change: it keeps its place, its name and what it saved, also while it was rewritten.
                    made = MiniApp(id: now.id, name: now.name, html: made.html, saved: now.saved, width: made.width, height: made.height)
                }
                self.app = made
                if self.isKept { self.windows.store.keep(made) }
                self.isBuilding = false
                await self.showApp()
            } catch {
                guard let self, !Task.isCancelled else { return }
                self.isBuilding = false
                self.problem = MiniAppWriter.explain(error)
                if self.web == nil { self.showNote() }
            }
        }
    }

    func tryAgain() { if let write { build(write) } }

    // MARK: - Showing it

    private func showNote() {
        panel.title = name
        let note = NSHostingView(rootView: MiniAppNote(window: self))
        // The window has the say about its size, not what is in it.
        note.sizingOptions = []
        panel.contentView = note
        resize(to: Self.noteSize, minimum: Self.noteSize)
    }

    private func showApp() async {
        guard let app, let configuration = await MiniAppSeal.configuration(saved: app.saved), self.app?.id == app.id, panel.delegate != nil else {
            if app != nil { problem = "This app can\u{2019}t be opened safely on this Mac." }
            return
        }
        configuration.userContentController.add(MiniAppMessages(self), name: MiniAppSeal.saveMessage)
        var size = NSSize(width: app.width, height: app.height)
        let view = WKWebView(frame: NSRect(origin: .zero, size: size), configuration: configuration)
        view.allowsBackForwardNavigationGestures = false
        view.allowsLinkPreview = false
        let seal = MiniAppGuard()
        await seal.load(app.html, in: view)
        if let height: Double = await MiniAppSeal.answer(of: view, to: Self.height) { size.height = min(800, max(120, height)) }
        guard panel.delegate != nil, self.app?.html == app.html else { return }
        self.seal = seal
        web?.configuration.userContentController.removeAllScriptMessageHandlers()
        web = view
        name = app.name
        panel.title = app.name
        let shell = NSView(frame: view.frame)
        view.autoresizingMask = [.width, .height]
        shell.addSubview(view)
        let status = NSHostingView(rootView: MiniAppStatus(window: self))
        status.translatesAutoresizingMaskIntoConstraints = false
        shell.addSubview(status)
        NSLayoutConstraint.activate([status.centerXAnchor.constraint(equalTo: shell.centerXAnchor), status.bottomAnchor.constraint(equalTo: shell.bottomAnchor, constant: -10)])
        panel.contentView = shell
        resize(to: size, minimum: NSSize(width: 180, height: 120))
        panel.initialFirstResponder = view
        panel.makeFirstResponder(view)
    }

    /// How high the page is with everything in it: the AI only guesses that.
    private static let height = """
    Math.ceil(Math.max(0, ...[...document.body.children].map(e => e.getBoundingClientRect().bottom)) + parseFloat(getComputedStyle(document.body).paddingBottom) + parseFloat(getComputedStyle(document.body).marginBottom))
    """

    /// The top right corner stays where it is.
    private func resize(to size: NSSize, minimum: NSSize) {
        let old = panel.frame
        var frame = panel.frameRect(forContentRect: NSRect(origin: .zero, size: size))
        frame.origin = NSPoint(x: old.maxX - frame.width, y: old.maxY - frame.height)
        if let screen = (panel.screen ?? NSScreen.main)?.visibleFrame {
            frame.origin.x = min(max(frame.minX, screen.minX), screen.maxX - frame.width)
            frame.origin.y = min(max(frame.minY, screen.minY), screen.maxY - frame.height)
        }
        panel.contentMinSize = minimum
        panel.setFrame(frame, display: true, animate: panel.isVisible && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion)
    }

    func place(above others: Int) {
        guard let screen = NSScreen.main?.visibleFrame else { return }
        let step = CGFloat(others % 6) * 30
        panel.setFrameOrigin(NSPoint(x: screen.maxX - panel.frame.width - Self.margin - step, y: screen.maxY - panel.frame.height - screen.height * 0.18 - step))
    }

    func bringForward() { panel.comeForward() }

    fileprivate func rename(_ new: String) {
        app?.name = new
        name = new
        panel.title = new
    }

    // MARK: - Keeping it

    func toggleKept() {
        guard let app else { return }
        if isKept {
            windows.store.delete(app.id)
            isKept = false
        } else {
            isKept = windows.store.keep(app)
        }
    }

    /// What the app asks to remember. Written a moment later, as it may ask at every key.
    func save(_ text: String) {
        guard text.utf8.count <= MiniApp.maxSavedBytes, app?.saved != text else { return }
        app?.saved = text
        guard isKept, pendingSave == nil else { return }
        pendingSave = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(500))
            self?.writeSaved()
        }
    }

    private func writeSaved() {
        pendingSave = nil
        // Deleted in Settings while it was open.
        guard let app, windows.store.isKept(app.id) else { return isKept = false }
        windows.store.keep(app)
    }

    nonisolated func userContentController(_ controller: WKUserContentController, didReceive message: WKScriptMessage) {
        MainActor.assumeIsolated {
            guard message.frameInfo.isMainFrame, let text = message.body as? String else { return }
            save(text)
        }
    }

    // MARK: - Closing it

    func close() { panel.close() }

    func windowWillClose(_ notification: Notification) {
        work?.cancel()
        if pendingSave != nil { writeSaved() }
        web?.stopLoading()
        web?.configuration.userContentController.removeAllScriptMessageHandlers()
        web = nil
        panel.delegate = nil
        panel.contentView = nil
        windows.closed(self)
    }
}

/// The page holds on to whoever gets its messages, so that is not the window itself.
private final class MiniAppMessages: NSObject, WKScriptMessageHandler {
    private weak var window: MiniAppWindow?
    init(_ window: MiniAppWindow) { self.window = window }
    func userContentController(_ controller: WKUserContentController, didReceive message: WKScriptMessage) { window?.userContentController(controller, didReceive: message) }
}

// MARK: - What Benson draws itself

/// While the app is written, and when that did not work.
struct MiniAppNote: View {
    @ObservedObject var window: MiniAppWindow

    var body: some View {
        HStack(spacing: 12) {
            if let problem = window.problem {
                Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.orange).font(.system(size: 20))
                Text(problem).font(.system(size: 13)).fixedSize(horizontal: false, vertical: true)
                Spacer(minLength: 0)
                Button("Try Again") { window.tryAgain() }
            } else {
                ProgressView().controlSize(.small)
                VStack(alignment: .leading, spacing: 2) {
                    Text("Building \(window.name)\u{2026}").font(.system(size: 13, weight: .semibold)).lineLimit(1)
                    Text("Carry on, it opens here.").font(.system(size: 12)).foregroundStyle(.secondary)
                }
                Spacer(minLength: 0)
            }
        }
        .padding(.horizontal, 16)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .accessibilityElement(children: .combine)
    }
}

/// Over the app while it is being changed.
struct MiniAppStatus: View {
    @ObservedObject var window: MiniAppWindow

    var body: some View {
        if window.isBuilding || window.problem != nil {
            HStack(spacing: 8) {
                if window.isBuilding { ProgressView().controlSize(.mini) }
                Text(window.isBuilding ? "Changing it\u{2026}" : window.problem ?? "").font(.system(size: 12, weight: .medium)).lineLimit(2)
                if window.problem != nil { Button("Try Again") { window.tryAgain() }.controlSize(.small) }
            }
            .padding(.horizontal, 12)
            .padding(.vertical, 7)
            .background(.regularMaterial, in: Capsule())
            .overlay(Capsule().strokeBorder(.separator))
        }
    }
}

struct MiniAppKeepButton: View {
    @ObservedObject var window: MiniAppWindow

    var body: some View {
        if window.app != nil {
            Button { window.toggleKept() } label: {
                Label(window.isKept ? "Kept" : "Keep", systemImage: window.isKept ? "checkmark" : "pin")
                    .font(.system(size: 11, weight: .medium))
                    .padding(.horizontal, 8)
                    .padding(.vertical, 3)
                    .background(Capsule().fill(window.isKept ? Color.accentColor.opacity(0.18) : Color.primary.opacity(0.08)))
            }
            .buttonStyle(.plain)
            .padding(.trailing, 8)
            .help(window.isKept ? "Kept. Say \u{201C}open \(window.name)\u{201D} to bring it back. Click to forget it." : "Keep it for next time. Otherwise it is gone when you close it.")
        }
    }
}
