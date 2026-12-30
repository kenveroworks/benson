import AppKit
import CoreGraphics
import Flux2Kit
import Foundation
import ImageIO
import UniformTypeIdentifiers

/// Runs local image models in-process — Flux2Kit on MLX, no Python, no server subprocess.
/// Follows the voice-pack lifecycle (`ParakeetLocalSTT`, `SpeakerVerifierController`):
/// user-initiated download into Benson's own cache, lazy load, generation off the main thread,
/// unload when idle or asleep. State mirrors onto `AppState` so the "On this Mac" page binds
/// the same way as every other local model.
@MainActor
final class LocalImageEngine: ObservableObject {
    static let shared = LocalImageEngine()

    /// How long one generation may run before the wall-clock guard stops it. The 240 s budget
    /// that fits cloud images also fits Klein 4B, even at 2048² (spec §5.4).
    static let generationTimeout: Duration = .seconds(240)
    /// A resident model holds 4–8 GB of GPU memory; idle should cost nothing, like the voice
    /// pack's ~45 MB between sessions (spec §5.3).
    static let idleUnloadAfter: Duration = .seconds(10 * 60)

    // MARK: - State

    @Published private(set) var isDownloading = false
    @Published private(set) var downloadFraction: Double?
    @Published private(set) var statusNote = ""
    @Published private(set) var isLoadedInRAM = false
    /// "Making image — step 3 of 4" while generating; nil otherwise.
    @Published private(set) var generationNote: String?

    private var pipeline: Flux2Pipeline?
    /// The quantization the resident pipeline was built with; a changed setting reloads.
    private var residentQuantization: String?
    private var downloadTask: Task<Bool, Never>?
    private var loadTask: Task<Flux2Pipeline, Error>?
    private var unloadWhenIdle: Task<Void, Never>?

    private init() {
        // A sleeping Mac must not keep 4–8 GB of GPU memory hostage (the voice pack's rule).
        NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.willSleepNotification, object: nil, queue: .main) { [weak self] _ in
            Task { @MainActor in self?.unload() }
        }
    }

    // MARK: - On disk

    /// Whether the weights are in Benson's cache (the settings row and the picker ask this).
    nonisolated static func isModelDownloaded(_ model: LocalImageModel = .klein4B) -> Bool {
        LocalImageDisk.isCompleteSnapshot(at: LocalImageDisk.cacheDirectory(for: model))
    }

    /// Downloaded and this Mac has the memory for the default quantization — what the image
    /// picker offers.
    nonisolated static func isModelReady(_ model: LocalImageModel = .klein4B) -> Bool {
        isModelDownloaded(model) && LocalImageDisk.physicalMemoryGB() >= model.minimumRAMGB
    }

    // MARK: - Download

    /// Fetches weights into Benson's cache. A complete snapshot already in the standard
    /// Hugging Face cache is copied from there (offline, no bandwidth); otherwise it downloads
    /// from the Hub. Never runs unless the user asks — the voice pack's rule. Returns whether
    /// the model is on disk when it finishes.
    @discardableResult
    func downloadModelIfNeeded(progress: (@MainActor (String) -> Void)? = nil) async -> Bool {
        guard !isDownloading else { return await downloadTask?.value ?? false }
        let model = LocalImageModel.klein4B
        isDownloading = true
        AppState.shared.isLocalImageDownloading = true
        setStatusNote("Downloading \(model.name) (\(model.approximateDownload))…")
        let task = Task<Bool, Never> { [weak self] in
            guard let self else { return false }
            do {
                try await Self.fetch(model: model) { fraction, label in
                    Task { @MainActor in
                        self.downloadFraction = fraction
                        AppState.shared.localImageDownloadFraction = fraction
                        self.setStatusNote(label)
                        progress?(label)
                    }
                }
                return true
            } catch {
                self.setStatusNote("Could not put \(model.name) on this Mac: \(error)")
                return false
            }
        }
        downloadTask = task
        let downloaded = await task.value
        downloadTask = nil
        isDownloading = false
        downloadFraction = nil
        AppState.shared.isLocalImageDownloading = false
        AppState.shared.localImageDownloadFraction = nil
        if downloaded {
            setStatusNote("Ready")
            AppState.shared.isLocalImageInstalled = true
            AppState.shared.appendLog("Local image: \(model.name) is on this Mac")
        }
        return downloaded
    }

    /// What can go wrong fetching weights, in plain words for the settings row.
    struct FetchProblem: Error, CustomStringConvertible {
        let description: String
        init(_ description: String) { self.description = description }
    }

    /// Downloads or copies, off the main thread. `report` fires at most a few times per second
    /// (throttled like the voice pack's), with the overall fraction 0...1 and a plain label.
    private nonisolated static func fetch(model: LocalImageModel, report: @escaping @Sendable (Double, String) -> Void) async throws {
        let files = FileManager.default
        let cache = LocalImageDisk.cacheDirectory(for: model)
        // Already there.
        if LocalImageDisk.isCompleteSnapshot(at: cache) { return }

        // A complete snapshot in the Hugging Face cache becomes a local copy first: fast,
        // offline, no bandwidth. Benson still owns one canonical location (spec §5.3).
        var fromCache = LocalImageDisk.huggingFaceSnapshot(for: model, fileManager: files)
        let needsDownload = fromCache == nil
        if needsDownload {
            let throttle = DownloadProgressThrottle()
            fromCache = try await Task.detached(priority: .userInitiated) {
                try await downloadFluxSnapshot(repoId: model.repo) { fraction in
                    let label = "Downloading \(model.name) — \(Int(fraction * 100))%"
                    guard throttle.shouldEmit(fraction: fraction, label: "Downloading") else { return }
                    // The last tenth belongs to the copy into Benson's cache.
                    report(fraction * 0.9, label)
                }
            }.value
        }
        guard let snapshot = fromCache else {
            throw FetchProblem("The Hugging Face cache holds no complete snapshot of \(model.repo).")
        }
        try Task.checkCancellation()
        let label = "Copying into Benson's cache"
        // A snapshot copied from the Hugging Face cache owns the whole 0...1; a download leaves
        // the last tenth for the copy.
        let copyBase = needsDownload ? 0.9 : 0.0
        report(copyBase, "\(label)…")
        try await Task.detached(priority: .userInitiated) {
            try Self.copy(snapshot: snapshot, into: cache) { done in
                report(copyBase + (1 - copyBase) * done, "\(label) — \(Int(done * 100))%")
            }
        }.value
        // Validate what landed; a half-copied cache must not look installed (the Voice ID rule).
        guard LocalImageDisk.isCompleteSnapshot(at: cache) else {
            try? files.removeItem(at: cache)
            throw FetchProblem("The copy into Benson's cache did not complete.")
        }
    }

    /// Copies a snapshot — whose files may be symlinks into the Hugging Face blob store — into
    /// Benson's cache as real files, reporting 0...1 as files finish.
    private nonisolated static func copy(snapshot: URL, into destination: URL, report: @Sendable (Double) -> Void) throws {
        let files = FileManager.default
        var isDirectory: ObjCBool = false
        guard files.fileExists(atPath: snapshot.path, isDirectory: &isDirectory), isDirectory.boolValue else {
            throw FetchProblem("The snapshot at \(snapshot.path) is not a folder.")
        }
        guard let enumerator = files.enumerator(at: snapshot, includingPropertiesForKeys: [.isRegularFileKey]) else {
            throw FetchProblem("Could not read the snapshot at \(snapshot.path).")
        }
        var sources: [URL] = []
        for case let entry as URL in enumerator where (try? entry.resourceValues(forKeys: [.isRegularFileKey]))?.isRegularFile == true {
            sources.append(entry)
        }
        guard !sources.isEmpty else { throw FetchProblem("The snapshot at \(snapshot.path) holds no files.") }
        try files.createDirectory(at: destination, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        for (done, source) in sources.enumerated() {
            try Task.checkCancellation()
            let relative = source.path.dropFirst(snapshot.path.count).drop(while: { $0 == "/" })
            let target = destination.appendingPathComponent(String(relative))
            try files.createDirectory(at: target.deletingLastPathComponent(), withIntermediateDirectories: true)
            // Resolving turns blob symlinks into the real files and fails loudly on a broken link.
            try files.copyItem(at: source.resolvingSymlinksInPath(), to: target)
            report(Double(done + 1) / Double(sources.count))
        }
    }

    /// Deletes the weights from this Mac (Settings > On this Mac). Keeps the model selection,
    /// like the voice pack's delete; logs the space freed.
    func removeCachedModel(_ model: LocalImageModel = .klein4B) {
        // Release first: deleting weights from under a resident pipeline is never kind.
        unload()
        let cache = LocalImageDisk.cacheDirectory(for: model)
        let freed = LocalModelDisk.sizeOnDisk(at: cache)
        try? FileManager.default.removeItem(at: cache)
        AppState.shared.isLocalImageInstalled = false
        setStatusNote("")
        AppState.shared.appendLog("Local image: \(model.name) removed from disk (\(LocalModelDisk.formatted(freed)) freed)")
    }

    // MARK: - Load

    /// Brings the pipeline up — lazily (the spike measured 0.4 s), from Benson's cache only.
    /// Reloads when the quantization setting changed since the resident pipeline.
    func ensureLoaded() async throws -> Flux2Pipeline {
        let model = LocalImageModel.klein4B
        guard Self.isModelDownloaded(model) else { throw ImageRequest.Problem.modelNotDownloaded }
        let quantization = Self.resolvedQuantization(model)
        let memory = LocalImageDisk.physicalMemoryGB()
        let needed = LocalImageDisk.neededMemoryGB(for: model, quantization: quantization)
        guard memory >= needed else {
            throw ImageRequest.Problem.needsMemory(neededGB: needed, availableGB: memory)
        }
        if let pipeline, residentQuantization == quantization {
            scheduleIdleUnload()
            return pipeline
        }
        if let inFlight = loadTask { return try await inFlight.value }
        setStatusNote("Loading \(model.name)…")
        let task = Task.detached(priority: .userInitiated) {
            try await Flux2Pipeline(
                configuration: PipelineConfiguration(
                    repoId: model.repo,
                    repoPath: LocalImageDisk.cacheDirectory(for: model),
                    // bf16 is full precision; int8 is the default that fits 16 GB Macs (spec §5.4).
                    quantize: quantization == "bf16" ? nil : "int8",
                    residency: .keepResident))
        }
        loadTask = task
        do {
            let made = try await task.value
            loadTask = nil
            pipeline = made
            residentQuantization = quantization
            isLoadedInRAM = true
            AppState.shared.isLocalImageLoadedInRAM = true
            setStatusNote("Ready")
            AppState.shared.appendLog("Local image: \(model.name) loaded (\(quantization))")
            scheduleIdleUnload()
            return made
        } catch {
            loadTask = nil
            setStatusNote("")
            AppState.shared.appendLog("Local image: \(model.name) could not load — \(error)")
            throw error
        }
    }

    /// The quantization to run at: the user's setting, clamped to what this Mac's memory offers.
    /// bf16 is the advanced option on 24 GB+ Macs; everyone else gets int8 (spec §5.4).
    private static func resolvedQuantization(_ model: LocalImageModel) -> String {
        ImageSettings.localPrecision() == "bf16" && LocalImageDisk.physicalMemoryGB() >= model.fullPrecisionRAMGB ? "bf16" : "int8"
    }

    // MARK: - Unload

    /// Releases GPU memory now — the settings' Unload button, the idle window, system sleep.
    func unload() {
        unloadWhenIdle?.cancel()
        unloadWhenIdle = nil
        pipeline = nil
        residentQuantization = nil
        isLoadedInRAM = false
        AppState.shared.isLocalImageLoadedInRAM = false
        AppState.shared.refreshMemoryUsage()
    }

    private func scheduleIdleUnload() {
        unloadWhenIdle?.cancel()
        unloadWhenIdle = Task { [weak self] in
            try? await Task.sleep(for: Self.idleUnloadAfter)
            guard !Task.isCancelled else { return }
            self?.unload()
        }
    }

    // MARK: - Generate

    /// Makes one image, or changes `before` into a new one. Runs off the main thread; the
    /// pipeline's own lock serializes overlapping calls. Throws `ImageRequest.Problem` cases in
    /// Benson's plain words, or `CancellationError` when the caller's task was cancelled.
    func generate(
        prompt: String,
        before: ImageRequest.Picture?,
        model: LocalImageModel = .klein4B,
        quality: ImageQuality = ImageSettings.quality()
    ) async throws -> ImageRequest.Picture {
        let pipeline = try await ensureLoaded()
        // Quality presets (spec §5.4): Klein is step-distilled, so fast and automatic share its
        // designed 4-step / 1024² operating point; best doubles both.
        let size = quality == .best ? 2048 : 1024
        let steps = quality == .best ? 8 : 4
        let cancellation = GenerationCancellation()
        let timedOut = TimeoutFlag()
        // The wall-clock guard (spec §5.4): a runaway generation ends in plain words, not ever.
        let watchdog = Task.detached { [cancellation, timedOut] in
            try? await Task.sleep(for: Self.generationTimeout)
            guard !Task.isCancelled else { return }
            timedOut.set()
            cancellation.cancel()
        }
        defer { watchdog.cancel() }
        generationNote = "Making image…"
        defer { generationNote = nil }
        let onProgress: @Sendable (GenerationProgress) -> Void = { [weak self] progress in
            Task { @MainActor in self?.generationNote = "Making image — step \(progress.step) of \(progress.totalSteps)" }
        }
        let beforeData = before?.data
        let image: CGImage
        do {
            image = try await withTaskCancellationHandler {
                try await Task.detached(priority: .userInitiated) {
                    if let beforeData, let source = Self.cgImage(from: beforeData) {
                        // An edit: the prior picture is the reference; 0.6 kept identity in the spike.
                        let options = ImageToImageOptions(
                            prompt: prompt, strength: 0.6, width: size, height: size,
                            denoise: DenoiseOptions(numSteps: steps, progress: onProgress, cancellation: cancellation))
                        return try pipeline.generateImg2Img(options, source: source)
                    }
                    let options = GenerationOptions(
                        prompt: prompt, width: size, height: size, numSteps: steps,
                        progress: onProgress, cancellation: cancellation)
                    return try pipeline.generate(options)
                }.value
            } onCancel: {
                cancellation.cancel()
            }
        } catch {
            throw Self.problem(from: error, timedOut: timedOut.value)
        }
        guard let data = Self.pngData(from: image) else { throw ImageRequest.Problem.noPicture }
        return ImageRequest.Picture(data: data, kind: .png)
    }

    /// Set when the wall-clock guard — not the user — stopped the generation, so the catch can
    /// say "took too long" instead of treating it as a cancel.
    private final class TimeoutFlag: @unchecked Sendable {
        private let lock = NSLock()
        private var isSet = false
        func set() { lock.withLock { isSet = true } }
        var value: Bool { lock.withLock { isSet } }
    }

    /// Flux2Kit failures in Benson's plain words.
    private static func problem(from error: any Error, timedOut: Bool) -> any Error {
        if timedOut { return ImageRequest.Problem.tookTooLong }
        if error is CancellationError { return error }
        if case Flux2Error.cancelled = error { return CancellationError() }
        if case Flux2Error.generationFailed(let message) = error {
            let said = message.lowercased()
            if said.contains("memory") || said.contains("alloc") { return ImageRequest.Problem.outOfMemory }
        }
        return error
    }

    private nonisolated static func cgImage(from data: Data) -> CGImage? {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil) else { return nil }
        return CGImageSourceCreateImageAtIndex(source, 0, nil)
    }

    private nonisolated static func pngData(from image: CGImage) -> Data? {
        let bytes = NSMutableData()
        guard let destination = CGImageDestinationCreateWithData(bytes, UTType.png.identifier as CFString, 1, nil) else { return nil }
        CGImageDestinationAddImage(destination, image, nil)
        guard CGImageDestinationFinalize(destination) else { return nil }
        return bytes as Data
    }

    private func setStatusNote(_ note: String) {
        statusNote = note
        AppState.shared.localImageStatusNote = note
    }
}