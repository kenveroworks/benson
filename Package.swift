// swift-tools-version: 6.2
import PackageDescription

/// Benson.app keeps Sparkle.framework in Contents/Frameworks.
let bundledFrameworks: LinkerSetting = .unsafeFlags(["-Xlinker", "-rpath", "-Xlinker", "@executable_path/../Frameworks"])

let package = Package(
    name: "Jarvis",
    platforms: [
        .macOS(.v14)
    ],
    products: [
        .executable(name: "Jarvis", targets: ["Jarvis"]),
        // Native messaging host for the browser extension (Benson.app/Contents/Helpers/benson-browser-host).
        .executable(name: "BensonBrowserHost", targets: ["BensonBrowserHost"]),
        .library(name: "JarvisCore", targets: ["JarvisCore"])
    ],
    dependencies: [
        // ASR, VAD and the voices (`TTS`, for Paradee: Audio/ParadeeVoiceSpeaker.swift); no Diarizer and no 8 MB Rust
        // xcframework. The default voice stays macOS's own, which needs no download.
        .package(url: "https://github.com/FluidInference/FluidAudio.git", from: "0.18.7", traits: ["TTS"]),
        // Signed automatic updates (App/AppUpdater.swift, docs/auto-updates.md). 2.11 is the first version that can
        // refuse every update without a valid EdDSA signature, with no code-signing fallback.
        .package(url: "https://github.com/sparkle-project/Sparkle", from: "2.11.0")
    ],
    targets: [
        .target(name: "AudioInputBridge", path: "Sources/AudioInputBridge"),
        // Foundation only: the browser protocol, framing and local socket, shared by the app and the host.
        .target(
            name: "BrowserBridgeKit",
            path: "Sources/BrowserBridgeKit"
        ),
        .executableTarget(
            name: "BensonBrowserHost",
            dependencies: ["BrowserBridgeKit"],
            path: "Sources/BensonBrowserHost"
        ),
        .target(
            name: "JarvisCore",
            dependencies: [
                .product(name: "FluidAudio", package: "FluidAudio"),
                .product(name: "Sparkle", package: "Sparkle"),
                "BrowserBridgeKit",
                "AudioInputBridge"
            ],
            path: "Sources/Jarvis",
            linkerSettings: [
                .linkedFramework("AppKit"),
                .linkedFramework("SwiftUI"),
                .linkedFramework("AVFoundation"),
                .linkedFramework("AudioToolbox"),
                .linkedFramework("Speech"),
                .linkedFramework("CoreML"),
                .linkedFramework("Accelerate"),
                .linkedFramework("Vision"),
                .linkedFramework("ScreenCaptureKit"),
                .linkedFramework("CoreMedia"),
                .linkedFramework("CoreText"),
                .linkedFramework("VideoToolbox"),
                .linkedFramework("ApplicationServices"),
                .linkedFramework("Security"),
                .linkedFramework("QuartzCore"),
                .linkedFramework("Carbon"),
                .linkedFramework("EventKit"),
                .linkedFramework("Contacts")
            ]
        ),
        .executableTarget(
            name: "Jarvis",
            dependencies: ["JarvisCore"],
            path: "Sources/JarvisEntry",
            linkerSettings: [bundledFrameworks]
        ),
        // Never shipped: the updater on its own (no microphone, hotkeys or windows), for scripts/update_rehearsal.py.
        .executableTarget(
            name: "BensonUpdateRehearsal",
            dependencies: ["JarvisCore"],
            path: "Sources/BensonUpdateRehearsal",
            linkerSettings: [bundledFrameworks]
        ),
        .testTarget(
            name: "JarvisTests",
            dependencies: ["JarvisCore", "BrowserBridgeKit", "BensonBrowserHost"],
            path: "Tests/JarvisTests"
        )
    ]
)
