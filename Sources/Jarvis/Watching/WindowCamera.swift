import AppKit
import ImageIO
@preconcurrency import ScreenCaptureKit
import UniformTypeIdentifiers

/// Pictures of one window by itself: whatever lies over it or beside it is not in them. Bank pages, hidden apps and macOS'
/// own security windows are never looked at.
@MainActor
final class WindowCamera {
    enum Look {
        case seen(CGImage)
        /// It may not be seen now, or macOS gives no picture of it. And why, for the log.
        case hidden(String)
        case closed
    }

    nonisolated static let longestSide: CGFloat = 1_280

    private var known: [CGWindowID: (window: SCWindow, size: CGSize)] = [:]

    func look(at window: NativeOSTools.WindowSummary) async -> Look {
        let id = window.windowID
        guard let frame = Self.now(window)?.bounds else {
            known[id] = nil
            return .closed
        }
        guard Self.mayBeSeen(window) else { return .hidden("it is left out of what Benson sees") }
        // A picture of another window would turn the video black too.
        if await ProtectedPlayback.shared.blocksCapture() { return .hidden("protected video plays") }
        do {
            if known[id]?.size != frame.size {
                let content = try await SCShareableContent.excludingDesktopWindows(true, onScreenWindowsOnly: false)
                known[id] = content.windows.first { $0.windowID == id }.map { ($0, frame.size) }
            }
            guard let there = known[id] else { return .hidden("macOS does not list it") }
            return .seen(try await Self.picture(of: there.window, size: there.size))
        } catch {
            known[id] = nil
            return .hidden(error.localizedDescription)
        }
    }

    /// The window with the place and the title it has by now. nil once it is closed.
    nonisolated static func now(_ window: NativeOSTools.WindowSummary) -> NativeOSTools.WindowSummary? {
        guard let entry = (CGWindowListCopyWindowInfo([.optionIncludingWindow], window.windowID) as? [[String: Any]])?.first,
              let bounds = (entry[kCGWindowBounds as String] as? NSDictionary).flatMap({ CGRect(dictionaryRepresentation: $0) }) else { return nil }
        return NativeOSTools.WindowSummary(
            windowID: window.windowID, pid: window.pid, appName: window.appName, bundleID: window.bundleID, title: entry[kCGWindowName as String] as? String ?? window.title, bounds: bounds
        )
    }

    private nonisolated static func picture(of window: SCWindow, size: CGSize) async throws -> CGImage {
        let scale = min(2, longestSide / max(size.width, size.height, 1)), config = SCStreamConfiguration()
        config.width = max(2, Int((size.width * scale).rounded()))
        config.height = max(2, Int((size.height * scale).rounded()))
        config.showsCursor = false
        config.scalesToFit = true
        config.ignoreShadowsSingleWindow = true
        config.colorSpaceName = CGColorSpace.sRGB
        return try await SCScreenshotManager.captureImage(contentFilter: SCContentFilter(desktopIndependentWindow: window), configuration: config)
    }

    // MARK: - What may be seen

    private static func mayBeSeen(_ window: NativeOSTools.WindowSummary) -> Bool {
        let state = AppState.shared
        return !PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: window.bundleID)
            && !(state.enablePrivacyShield && PrivacyAppPolicy.isPrivacyBlocked(appName: window.appName, bundleID: window.bundleID, userExcludedApps: state.excludedAppNameSet()))
    }

    /// Whether the window shows nothing that is hidden from Benson, as of now: for a browser its page is looked up first.
    static func mayBeShown(_ window: NativeOSTools.WindowSummary) async -> Bool {
        guard mayBeSeen(window) else { return false }
        guard AppState.shared.enablePrivacyShield, SystemToolsEngine.canonicalSupportedBrowserName(appName: window.appName, bundleID: window.bundleID) != nil else { return true }
        await SensitiveSiteGuard.shared.refresh()
        guard mayBeSeen(window), let frame = now(window)?.bounds else { return false }
        let pages = await Task.detached(priority: .userInitiated) { AccessibilityEngine.shared.pageURLs(pid: window.pid, at: [frame]) }.value
        return !pages.contains { SensitiveSiteGuard.shared.isHiddenSite(url: $0.url) }
    }

    /// The picture as it goes to the AI, without keys, card numbers and the like. nil when it may not go.
    static func forAI(_ picture: CGImage, of window: NativeOSTools.WindowSummary) async -> Data? {
        guard await mayBeShown(window) else { return nil }
        let hides = AppState.shared.enablePrivacyShield
        return await Task.detached(priority: .userInitiated) { jpeg(hides ? PrivacyRedactor.redactImageWithObservations(picture).image : picture) }.value
    }

    // MARK: - Pictures

    nonisolated static func jpeg(_ picture: CGImage) -> Data? {
        let data = NSMutableData()
        guard let file = CGImageDestinationCreateWithData(data, UTType.jpeg.identifier as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImage(file, picture, [kCGImageDestinationLossyCompressionQuality: ScreenshotPolicy.standardJPEGQuality] as CFDictionary)
        return CGImageDestinationFinalize(file) ? data as Data : nil
    }

    /// The part of a picture of the screen in which the window stands, so that it can be laid beside one of the window alone.
    /// nil when the window was not all in it.
    nonisolated static func part(of screen: Data, showing bounds: CGRect, window: CGRect) -> Data? {
        guard bounds.width > 0, bounds.height > 0, bounds.insetBy(dx: -4, dy: -4).contains(window),
              let source = CGImageSourceCreateWithData(screen as CFData, nil), let picture = CGImageSourceCreateImageAtIndex(source, 0, nil) else { return nil }
        let x = CGFloat(picture.width) / bounds.width, y = CGFloat(picture.height) / bounds.height
        let part = CGRect(x: (window.minX - bounds.minX) * x, y: (window.minY - bounds.minY) * y, width: window.width * x, height: window.height * y).integral
        return picture.cropping(to: part).flatMap(jpeg)
    }
}
