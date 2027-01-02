import AppKit
import SwiftUI

/// Each page says its own name, large. In the bar it would stand there twice, and SwiftUI switches it on again with every page.
final class SettingsWindow: NSWindow {
    override var titleVisibility: NSWindow.TitleVisibility {
        get { super.titleVisibility }
        set { super.titleVisibility = .hidden }
    }
}

/// Owns Benson's Settings window. Closing the window tears its views down, so typed keys and
/// pending key checks never outlive it (as they never outlived the old popover).
@MainActor
public final class SettingsWindowController: NSObject, NSWindowDelegate {
    public static let shared = SettingsWindowController()

    /// Opens the first-run setup window; wired by the app delegate.
    public var onRerunSetup: (() -> Void)?
    /// Set once launch-time window restoration is over, so a restored SwiftUI Settings scene
    /// window never opens this window by itself.
    var allowsSceneRedirect = false

    private var window: NSWindow?
    let navigator = SettingsNavigator()

    private static let autosaveName = "BensonSettingsWindow"
    static let defaultSize = NSSize(width: 960, height: 720)
    static let minimumSize = NSSize(width: 840, height: 480)

    private override init() {
        super.init()
    }

    public var isVisible: Bool {
        window?.isVisible ?? false
    }

    /// The window, or something in front of it, has the user's attention: it is the active window, a sheet is open (the
    /// skill editor, Voice ID) or text is being typed. An update must not close it then.
    var isInUse: Bool {
        guard let window, window.isVisible else { return false }
        return (NSApp.isActive && window.isKeyWindow) || window.attachedSheet != nil || window.firstResponder is NSText
    }

    func owns(_ other: NSWindow) -> Bool { other === window }

    /// Shows the window at one row, and does what the user came for: it unfolds, or its own window opens.
    func show(_ entry: SettingsSearchEntry) {
        navigator.searchText = ""
        show(page: entry.page)
        navigator.reveal(entry, opens: true)
    }

    /// Shows the window (creating it if needed) and optionally jumps to a page.
    public func show(page: SettingsPage? = nil) {
        if let page {
            navigator.searchText = ""
            navigator.show(page)
        }
        let win = window ?? makeWindow()
        window = win
        if win.contentViewController == nil {
            // Fresh views each time the window opens; keep the frame the user left it at.
            let frame = win.frame
            win.contentViewController = makeHost()
            win.setFrame(frame, display: false)
        }
        NSApp.activate()
        win.comeForward(withKeyboard: true)
        // Nothing starts focused, so no key field or search is selected when the window opens.
        DispatchQueue.main.async {
            win.makeFirstResponder(nil)
        }
    }

    public func close() {
        window?.performClose(nil)
    }

    private func makeHost() -> NSViewController {
        let root = SettingsRootView(
            appState: AppState.shared,
            navigator: navigator,
            onRerunSetup: { [weak self] in self?.onRerunSetup?() }
        )
        let host = NSHostingController(rootView: root)
        host.sceneBridgingOptions = [.toolbars, .title]
        return host
    }

    private func makeWindow() -> NSWindow {
        let win = SettingsWindow(
            contentRect: NSRect(origin: .zero, size: Self.defaultSize),
            styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
            backing: .buffered,
            defer: false
        )
        win.contentViewController = makeHost()
        win.title = "\(AssistantName.current) Settings"
        win.toolbarStyle = .unified
        win.titleVisibility = .hidden
        win.titlebarSeparatorStyle = .none
        win.isReleasedWhenClosed = false
        win.isRestorable = false
        win.contentMinSize = Self.minimumSize
        win.setContentSize(Self.defaultSize)
        win.delegate = self
        win.collectionBehavior.insert(.fullScreenNone)
        if !win.setFrameUsingName(Self.autosaveName) {
            win.center()
        }
        win.setFrameAutosaveName(Self.autosaveName)
        return win
    }

    public func windowWillClose(_ notification: Notification) {
        NotificationCenter.default.post(name: .bensonSettingsWindowClosed, object: nil)
        navigator.searchText = ""
        navigator.scrollTarget = nil
        // Drop the views: their typed fields, tasks and pending key checks go with them. The
        // window itself is kept, so its saved size and position stay attached to it.
        let closing = window
        DispatchQueue.main.async {
            // Unless it was reopened in the meantime.
            guard let closing, !closing.isVisible else { return }
            closing.contentViewController = nil
        }
    }
}

/// Content of the SwiftUI `Settings` scene. ⌘, (or a restored scene window) lands here; it
/// opens the real Settings window and closes itself.
struct SettingsSceneRedirectView: View {
    var body: some View {
        Color.clear
            .frame(width: 1, height: 1)
            .onAppear {
                Task { @MainActor in
                    if SettingsWindowController.shared.allowsSceneRedirect {
                        SettingsWindowController.shared.show()
                    }
                    JarvisAppDelegate.dismissRestoredSettingsWindow()
                }
            }
    }
}
