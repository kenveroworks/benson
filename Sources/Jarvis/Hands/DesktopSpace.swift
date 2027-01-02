import AppKit
import ApplicationServices
import CoreGraphics
import Foundation

/// Which Space is in front, and how much of the desktop windows cover. Reads only.
public enum SpaceProbe {
    private typealias MainConnection = @convention(c) () -> Int32
    private typealias CopyManagedSpaces = @convention(c) (Int32) -> Unmanaged<CFArray>?
    private typealias CopyActiveDisplay = @convention(c) (Int32) -> Unmanaged<CFString>?

    /// macOS has no public call that names the Space in front. The window server's own read calls are looked up by
    /// name, so if a later macOS drops them the public signs below decide.
    private static let calls: (main: MainConnection, spaces: CopyManagedSpaces, active: CopyActiveDisplay)? = {
        guard let lib = dlopen("/System/Library/PrivateFrameworks/SkyLight.framework/SkyLight", RTLD_LAZY),
              let main = dlsym(lib, "SLSMainConnectionID"),
              let spaces = dlsym(lib, "SLSCopyManagedDisplaySpaces"),
              let active = dlsym(lib, "SLSCopyActiveMenuBarDisplayIdentifier") else { return nil }
        return (unsafeBitCast(main, to: MainConnection.self),
                unsafeBitCast(spaces, to: CopyManagedSpaces.self),
                unsafeBitCast(active, to: CopyActiveDisplay.self))
    }()

    /// A Space that belongs to one full-screen app (or two, tiled).
    static let fullScreenSpaceType = 4

    /// Whether the Space in front, on the display with the active menu bar, belongs to a full-screen app.
    public static func isFullScreenSpaceInFront() -> Bool {
        if let calls {
            let connection = calls.main()
            if let displays = calls.spaces(connection)?.takeRetainedValue() as? [[String: Any]],
               let answer = isFullScreen(displays: displays, activeDisplay: calls.active(connection)?.takeRetainedValue() as String?) {
                return answer
            }
        }
        return looksFullScreen(windows: onScreenWindows(), screen: activeScreenBounds())
    }

    /// A number for the Space in front, the same each time the user is back on it. Nil when macOS doesn't say.
    static func spaceInFront() -> Int? {
        guard let calls else { return nil }
        let connection = calls.main()
        guard let displays = calls.spaces(connection)?.takeRetainedValue() as? [[String: Any]] else { return nil }
        return (current(displays: displays, activeDisplay: calls.active(connection)?.takeRetainedValue() as String?)?["ManagedSpaceID"] as? NSNumber)?.intValue
    }

    private static func current(displays: [[String: Any]], activeDisplay: String?) -> [String: Any]? {
        // With one set of Spaces for all displays there is a single entry, named "Main".
        let display = displays.first { ($0["Display Identifier"] as? String) == activeDisplay } ?? (displays.count == 1 ? displays[0] : nil)
        return display?["Current Space"] as? [String: Any]
    }

    /// The answer in the window server's list of displays, or nil when it is not there.
    static func isFullScreen(displays: [[String: Any]], activeDisplay: String?) -> Bool? {
        guard let type = (current(displays: displays, activeDisplay: activeDisplay)?["type"] as? NSNumber)?.intValue else { return nil }
        return type == fullScreenSpaceType
    }

    struct Window: Equatable, Sendable {
        var pid: pid_t
        var layer: Int
        var frame: CGRect
        var isFinder = false
    }

    /// The public signs of a full-screen Space: no desktop icons, and one window as wide as the screen that reaches
    /// its bottom edge.
    static func looksFullScreen(windows: [Window], screen: CGRect) -> Bool {
        let iconLevel = Int(CGWindowLevelForKey(.desktopIconWindow))
        guard !screen.isEmpty, !windows.contains(where: { $0.isFinder && $0.layer == iconLevel }) else { return false }
        return windows.contains {
            $0.layer == 0 && $0.frame.width >= screen.width - 2 && $0.frame.maxY >= screen.maxY - 2
                && $0.frame.height >= screen.height - 48
        }
    }

    /// Share of `screen` that ordinary windows cover, read on a grid of points.
    static func coveredShare(windows: [Window], screen: CGRect, columns: Int = 32, rows: Int = 20) -> Double? {
        guard screen.width > 0, screen.height > 0 else { return nil }
        let frames = windows.filter { $0.layer == 0 }.map(\.frame)
        var covered = 0
        for row in 0..<rows {
            for column in 0..<columns {
                let point = CGPoint(x: screen.minX + (CGFloat(column) + 0.5) * screen.width / CGFloat(columns),
                                    y: screen.minY + (CGFloat(row) + 0.5) * screen.height / CGFloat(rows))
                if frames.contains(where: { $0.contains(point) }) { covered += 1 }
            }
        }
        return Double(covered) / Double(rows * columns)
    }

    /// Without the clear sheets that some helper programs keep over the whole screen. Nobody sees them, and Show Desktop leaves
    /// them where they are.
    static func withoutSheets(_ windows: [Window], screen: CGRect, hasDockIcon: (pid_t) -> Bool) -> [Window] {
        windows.filter { $0.layer != 0 || !$0.frame.insetBy(dx: -2, dy: -2).contains(screen) || hasDockIcon($0.pid) }
    }

    static func onScreenWindows() -> [Window] {
        let own = ProcessInfo.processInfo.processIdentifier
        let finder = NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.finder").first?.processIdentifier
        guard let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly], kCGNullWindowID) as? [[String: Any]] else { return [] }
        return list.compactMap { info in
            guard let pid = (info[kCGWindowOwnerPID as String] as? NSNumber)?.int32Value, pid != own,
                  let layer = (info[kCGWindowLayer as String] as? NSNumber)?.intValue,
                  let bounds = info[kCGWindowBounds as String] as? NSDictionary,
                  let frame = CGRect(dictionaryRepresentation: bounds as CFDictionary) else { return nil }
            if let alpha = (info[kCGWindowAlpha as String] as? NSNumber)?.doubleValue, alpha < 0.05 { return nil }
            return Window(pid: pid, layer: layer, frame: frame, isFinder: pid == finder)
        }
    }

    /// The display under the pointer, in the window list's coordinates.
    static func activeScreenBounds() -> CGRect {
        let pointer = CGEvent(source: nil)?.location ?? .zero
        var display = CGMainDisplayID()
        var count: UInt32 = 0
        var under: CGDirectDisplayID = 0
        if CGGetDisplaysWithPoint(pointer, 1, &under, &count) == .success, count > 0 { display = under }
        return CGDisplayBounds(display)
    }
}

/// The real Mac behind `AllWindows.run`.
@MainActor
struct LiveAllWindows: AllWindowsShowing {
    private typealias SendToDock = @convention(c) (CFString, UnsafeMutableRawPointer?) -> Void

    /// No public call opens Mission Control. The one that its app uses is looked up by name, so a macOS without it only
    /// loses the second way.
    private static let sendToDock: SendToDock? = {
        guard let lib = dlopen("/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices", RTLD_LAZY),
              let send = dlsym(lib, "CoreDockSendNotification") else { return nil }
        return unsafeBitCast(send, to: SendToDock.self)
    }()

    func look() async -> AllWindows.Look {
        await Task.detached(priority: .userInitiated) {
            let dock = NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.dock").first?.processIdentifier
            return AllWindows.Look(
                panes: dock.map { dock in SpaceProbe.onScreenWindows().filter { $0.pid == dock && $0.layer > 0 }.count },
                picture: ScreenVisionEngine.shared.liveRingHash()
            )
        }.value
    }

    func show(_ way: AllWindows.Way) async -> Bool {
        switch way {
        case .app:
            return await LiveDesktop.open(LiveDesktop.missionControlURL, newInstance: true, activates: false)
        case .dock:
            guard let send = Self.sendToDock else { return false }
            send("com.apple.expose.awake" as CFString, nil)
            return true
        }
    }

    func pause(seconds: Double) async {
        try? await Task.sleep(nanoseconds: UInt64(seconds * 1_000_000_000))
    }
}

/// The real Mac behind `DesktopCommand.run`.
@MainActor
struct LiveDesktop: DesktopActing {
    private static let finderURL = URL(fileURLWithPath: "/System/Library/CoreServices/Finder.app", isDirectory: true)
    fileprivate static let missionControlURL = URL(fileURLWithPath: "/System/Applications/Mission Control.app", isDirectory: true)

    func state() async -> DesktopCommand.ScreenState {
        await Task.detached(priority: .userInitiated) {
            let screen = SpaceProbe.activeScreenBounds()
            let windows = SpaceProbe.withoutSheets(SpaceProbe.onScreenWindows(), screen: screen) {
                NSRunningApplication(processIdentifier: $0)?.activationPolicy == .regular
            }
            return DesktopCommand.ScreenState(
                inFullScreenSpace: SpaceProbe.isFullScreenSpaceInFront(),
                covered: SpaceProbe.coveredShare(windows: windows, screen: screen),
                picture: ScreenVisionEngine.shared.currentRingHash()
            )
        }.value
    }

    func perform(_ method: DesktopCommand.Method) async -> Bool {
        switch method {
        case .finder:
            guard let finder = NSRunningApplication.runningApplications(withBundleIdentifier: "com.apple.finder").first else { return false }
            return finder.activate(options: [.activateAllWindows])
        case .finderWindow:
            return await Self.open(Self.finderURL)
        case .leaveFullScreen:
            return await Task.detached(priority: .userInitiated) { Self.takeFrontAppOutOfFullScreen() }.value
        case .showDesktop:
            // Mission Control's own app does what its shortcuts do: argument 1 is Show Desktop.
            return await Self.open(Self.missionControlURL, arguments: ["1"], newInstance: true, activates: false)
        case .hideApps:
            let own = ProcessInfo.processInfo.processIdentifier
            let apps = NSWorkspace.shared.runningApplications.filter {
                $0.activationPolicy == .regular && !$0.isHidden && $0.processIdentifier != own
            }
            for app in apps { app.hide() }
            return !apps.isEmpty
        }
    }

    func pause(seconds: Double) async {
        try? await Task.sleep(nanoseconds: UInt64(seconds * 1_000_000_000))
    }

    fileprivate static func open(_ url: URL, arguments: [String] = [], newInstance: Bool = false, activates: Bool = true) async -> Bool {
        guard FileManager.default.fileExists(atPath: url.path) else { return false }
        let config = NSWorkspace.OpenConfiguration()
        config.activates = activates
        config.arguments = arguments
        config.createsNewApplicationInstance = newInstance
        return await withCheckedContinuation { continuation in
            NSWorkspace.shared.openApplication(at: url, configuration: config) { _, error in
                continuation.resume(returning: error == nil)
            }
        }
    }

    /// The app that owns the Space in front: the largest ordinary window on screen, whichever app has the menu bar.
    private nonisolated static func takeFrontAppOutOfFullScreen() -> Bool {
        let largest = SpaceProbe.onScreenWindows()
            .filter { $0.layer == 0 }
            .max { $0.frame.width * $0.frame.height < $1.frame.width * $1.frame.height }
        guard let pid = largest?.pid else { return false }
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.5)
        var windowsRef: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXWindowsAttribute as CFString, &windowsRef) == .success,
              let windows = windowsRef as? [AXUIElement] else { return false }
        for window in windows {
            var value: CFTypeRef?
            guard AXUIElementCopyAttributeValue(window, "AXFullScreen" as CFString, &value) == .success,
                  (value as? Bool) == true else { continue }
            return AXUIElementSetAttributeValue(window, "AXFullScreen" as CFString, kCFBooleanFalse) == .success
        }
        return false
    }
}
