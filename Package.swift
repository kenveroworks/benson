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
        .package(url: "https://github.com/sparkle-project/Sparkle", from: "2.11.0"),
        // Native Swift diffusion runtime for local image models (Images/LocalImageEngine.swift): FLUX.2 [klein] on
        // MLX, no Python. The repo has no tags, so pin the revision the spike validated (docs/DESIGN-local-images.md
        // §6.1); bump deliberately, with the generation matrix re-run. macOS 14 floor matches Benson's.
        .package(url: "https://github.com/icakinser/mlx-flux2-swift.git", revision: "ea8d6802eed9d8b98e4bc6ba885b76434c7b5111"),
        // Direct only for Hub's explicit downloadBase — weight downloads go straight into Benson's
        // own folder (spec §5.3). Pinned to the exact revision Flux2Kit itself depends on, so the
        // two resolve to one shared checkout.
        .package(url: "https://github.com/huggingface/swift-transformers.git", revision: "eec09bdffb04a6f13eaed57c7b4acca3f6729a6c")
    ],
    targets: [
        // Foundation only: the browser protocol, framing and local socket, shared by the app and the host.
        .target(
            name: "BrowserBridgeKit",
            path: "Sources/BrowserBridgeKit"
        ),
        // C: the inner loops of the wake-word recognizer (Audio/EarlybirdEngine.swift).
        .target(
            name: "EarlybirdKernels",
            path: "Sources/EarlybirdKernels"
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
                .product(name: "Flux2Kit", package: "mlx-flux2-swift"),
                // Weight downloads go straight into Benson's own directory: HubApi's downloadBase.
                // Flux2Kit's downloadFluxSnapshot wrapper does not expose it (its default is
                // ~/Documents/huggingface), so Images/LocalImageEngine.swift talks to Hub directly.
                .product(name: "Hub", package: "swift-transformers"),
                "BrowserBridgeKit",
                "EarlybirdKernels"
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
            dependencies: ["JarvisCore", "BrowserBridgeKit", "BensonBrowserHost", "EarlybirdKernels"],
            path: "Tests/JarvisTests"
        )
    ]
)
