import AppKit
import ImageIO
import ScreenCaptureKit

/// The wallpaper the user has now, for an image that starts from it.
enum WallpaperPicture {
    /// As large as an image model looks at it.
    static let longestSide = 2048

    /// As it is on the screen, without the windows and icons on it: a wallpaper that moves or changes with the hour has no
    /// file that shows it. Else its file.
    @MainActor
    static func now() async -> ImageRequest.Picture? {
        guard let screen = NSScreen.screens.first else { return nil }
        if let image = await seen(on: screen), let picture = picture(of: image) { return picture }
        guard let file = NSWorkspace.shared.desktopImageURL(for: screen) else { return nil }
        return await Task.detached { read(file) }.value
    }

    @MainActor
    private static func seen(on screen: NSScreen) async -> CGImage? {
        guard ScreenVisionEngine.shared.hasScreenRecordingPermission(),
              let content = try? await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true) else { return nil }
        let size = screen.frame.size
        guard let window = content.windows.first(where: {
            isWallpaper(title: $0.title, owner: $0.owningApplication?.bundleIdentifier, layer: $0.windowLayer) && $0.frame.size == size && $0.frame.origin == .zero
        }) else { return nil }
        let setup = SCStreamConfiguration(), scale = min(screen.backingScaleFactor, CGFloat(longestSide) / max(size.width, size.height, 1))
        setup.width = Int(size.width * scale)
        setup.height = Int(size.height * scale)
        setup.showsCursor = false
        return try? await SCScreenshotManager.captureImage(contentFilter: SCContentFilter(desktopIndependentWindow: window), configuration: setup)
    }

    /// The Dock draws it, below everything else.
    nonisolated static func isWallpaper(title: String?, owner: String?, layer: Int) -> Bool {
        owner == "com.apple.dock" && title?.hasPrefix("Wallpaper") == true && layer < Int(CGWindowLevelForKey(.desktopIconWindow))
    }

    /// From a file in any format macOS can show, no larger than it has to be.
    nonisolated static func read(_ file: URL) -> ImageRequest.Picture? {
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceThumbnailMaxPixelSize: longestSide, kCGImageSourceCreateThumbnailWithTransform: true
        ]
        guard let source = CGImageSourceCreateWithURL(file as CFURL, nil) else { return nil }
        return CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary).flatMap(picture)
    }

    nonisolated static func picture(of image: CGImage) -> ImageRequest.Picture? {
        NSBitmapImageRep(cgImage: image).representation(using: .jpeg, properties: [.compressionFactor: 0.9]).map { ImageRequest.Picture(data: $0, kind: .jpeg, memory: nil) }
    }
}
