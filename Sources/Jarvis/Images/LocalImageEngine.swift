import AppKit
import CoreGraphics
import Flux2Kit
import Foundation
import Hub
import ImageIO
import UniformTypeIdentifiers

/// Runs local image models in-process — Flux2Kit on MLX, no Python, no server subprocess.
/// Follows the voice-pack lifecycle (`ParakeetLocalSTT`, `SpeakerVerifierController`):
/// user-initiated download, lazy load, generation off the main thread, unload when idle or
/// asleep. Weights already in the user's Hugging Face cache (HF_HOME/HF_HUB_CACHE honored) are
/// used in place — Benson copies nothing. State mirrors onto `AppState` so the "On this Mac"
/// page binds the same way as every other local model.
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

    /// Whether Benson downloaded the weights itself — what the Delete button offers. A model
    /// that only sits in the user's Hugging Face cache is never deleted by Benson: Benson does
    /// not own that copy.
    nonisolated static func isModelDownloaded(_ model: LocalImageModel = .klein4B) -> Bool {
        LocalImageDisk.bensonSnapshot(for: model) != nil
    }

    /// Whether the weights are on this Mac at all — in Benson's folder or, used in place, the
    /// standard Hugging Face cache honoring HF_HOME/HF_HUB_CACHE (spec §5.3, as amended
    /// 2026-12-30).
    nonisolated static func isModelAvailable(_ model: LocalImageModel = .klein4B) -> Bool {
        snapshotURL(for: model) != nil
    }

    /// The snapshot to run from: Benson's own copy first, else the user's Hugging Face cache.
    nonisolated static func snapshotURL(for model: LocalImageModel = .klein4B) -> URL? {
        LocalImageDisk.bensonSnapshot(for: model) ?? LocalImageDisk.huggingFaceSnapshot(for: model)
    }

    /// Available and this Mac has the memory for the default quantization — what the image
    /// picker offers.
    nonisolated static func isModelReady(_ model: LocalImageModel = .klein4B) -> Bool {
        isModelAvailable(model) && LocalImageDisk.physicalMemoryGB() >= model.minimumRAMGB
    }

    // MARK: - Download

    /// Fetches weights. A complete snapshot already in the standard Hugging Face cache
    /// (HF_HOME/HF_HUB_CACHE honored) is used in place — offline, no bandwidth, no copy;
    /// otherwise it downloads straight into Benson's folder. Never runs unless the user asks —
    /// the voice pack's rule. Returns whether the model is on disk when it finishes.
    @discardableResult
    func downloadModelIfNeeded(progress: (@MainActor (String) -> Void)? = nil) async -> Bool {
        guard !isDownloading else { return await downloadTask?.value ?? false }
        let model = LocalImageModel.klein4B
        // Already on this Mac — in Benson's folder or in the user's Hugging Face cache, used
        // in place. Nothing to fetch; this is the safety net for double-clicks and stale state.
        if Self.isModelAvailable(model) {
            AppState.shared.isLocalImageInstalled = true
            return true
        }
        // The disk gate (spec §5.4): the download must leave `downloadHeadroomGB` free after it
        // finishes — one image model must never fill a Mac's disk. Benson's own copy, when it is
        // there but not a valid snapshot, is replaced by the download, so its bytes count as
        // reclaimable. An unreadable volume does not block: the fetch fails loudly and cleans up.
        let credit = Int(LocalModelDisk.sizeOnDisk(at: LocalImageDisk.cacheDirectory(for: model)))
        if let free = LocalImageDisk.freeBytes(onVolumeOf: LocalImageDisk.cacheDirectory(for: model)),
           !LocalImageDisk.downloadFits(freeBytes: free, creditBytes: credit, for: model) {
            let note = LocalImageDisk.downloadRoomNote(freeBytes: free, creditBytes: credit, for: model)
                ?? "This Mac does not have enough disk space for the download."
            setStatusNote(note)
            AppState.shared.appendLog("Local image: \(model.name) not downloaded — \(note)")
            return false
        }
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
            // Benson knows when the download finishes and says so — the user never has to ask,
            // and nothing has to watch the screen for it (spec §5.11).
            AppState.shared.announceLocalImageReady(model.name)
        }
        return downloaded
    }

    /// What can go wrong fetching weights, in plain words for the settings row.
    struct FetchProblem: Error, CustomStringConvertible {
        let description: String
        init(_ description: String) { self.description = description }
    }

    /// Fetches weights, off the main thread. A complete snapshot in the standard Hugging Face
    /// cache (HF_HOME/HF_HUB_CACHE honored) is used in place and nothing happens — no network,
    /// no copy. Otherwise the download goes straight into Benson's folder via HubApi's explicit
    /// `downloadBase`: Flux2Kit's `downloadFluxSnapshot` wrapper cannot target that place (its
    /// default is `~/Documents/huggingface` and it ignores HF_HOME). Only the diffusers layout is
    /// fetched (`model.downloadGlobs`) — the repo's single-file checkpoint duplicate is not.
    /// `report` fires at most a few times per second (throttled like the voice pack's), with the
    /// overall fraction 0...1 and a plain label.
    private nonisolated static func fetch(model: LocalImageModel, report: @escaping @Sendable (Double, String) -> Void) async throws {
        let files = FileManager.default
        // Already on this Mac — Benson's folder, or the user's Hugging Face cache in place.
        if LocalImageDisk.bensonSnapshot(for: model, fileManager: files) != nil
            || LocalImageDisk.huggingFaceSnapshot(for: model, fileManager: files) != nil { return }

        let api = HubApi(downloadBase: LocalImageDisk.cacheDirectory(for: model))
        let throttle = DownloadProgressThrottle()
        try await Task.detached(priority: .userInitiated) {
            _ = try await api.snapshot(from: Hub.Repo(id: model.repo), matching: model.downloadGlobs) { progress in
                let fraction = progress.fractionCompleted
                guard throttle.shouldEmit(fraction: fraction, label: "Downloading") else { return }
                report(fraction, "Downloading \(model.name) — \(Int((fraction * 100).rounded()))%")
            }
        }.value
        // snapshot() hands back its destination even when the task was cancelled mid-download,
        // so only a complete snapshot may look installed (the Voice ID rule). Benson's folder
        // holds only this model's files, so the scan below finds what really landed.
        guard LocalImageDisk.bensonSnapshot(for: model, fileManager: files) != nil else {
            try? files.removeItem(at: LocalImageDisk.cacheDirectory(for: model))
            throw FetchProblem("The download of \(model.repo) did not complete.")
        }
    }

    /// Deletes the weights Benson downloaded from this Mac (Settings > On this Mac). Never
    /// touches the user's Hugging Face cache — Benson does not own that copy. Keeps the model
    /// selection, like the voice pack's delete; logs the space freed.
    func removeCachedModel(_ model: LocalImageModel = .klein4B) {
        // Release first: deleting weights from under a resident pipeline is never kind.
        unload()
        let cache = LocalImageDisk.cacheDirectory(for: model)
        let freed = LocalModelDisk.sizeOnDisk(at: cache)
        try? FileManager.default.removeItem(at: cache)
        // If the model also sits in the user's Hugging Face cache it stays available, used
        // in place — deleting Benson's copy is not "not downloaded" in that case.
        AppState.shared.isLocalImageInstalled = Self.isModelAvailable(model)
        setStatusNote("")
        AppState.shared.appendLog("Local image: \(model.name) removed from Benson's folder (\(LocalModelDisk.formatted(freed)) freed)")
    }

    // MARK: - Load

    /// Brings the pipeline up — lazily (the spike measured 0.4 s), from Benson's folder or,
    /// used in place, the user's Hugging Face cache. Reloads when the quantization setting
    /// changed since the resident pipeline.
    func ensureLoaded() async throws -> Flux2Pipeline {
        let model = LocalImageModel.klein4B
        guard let repoPath = Self.snapshotURL(for: model) else { throw ImageRequest.Problem.modelNotDownloaded }
        let wanted = Self.resolvedQuantization(model)
        let memory = LocalImageDisk.physicalMemoryGB()
        let needed = LocalImageDisk.neededMemoryGB(for: model, quantization: wanted)
        guard memory >= needed else {
            throw ImageRequest.Problem.needsMemory(neededGB: needed, availableGB: memory)
        }
        if let pipeline, residentQuantization == wanted {
            scheduleIdleUnload()
            return pipeline
        }
        // The free-memory sanity check (2026-12-30, recalibrated the same day): the ladder
        // above asks what the Mac has; this asks what it can hand out right now — and only
        // where the tier is chosen, the cold load. A resident pipeline already holds its
        // working set (dogfood: an edit was refused at "11 GB free" against a resident
        // pipeline whose own weights were inside that 11), so warm generations reuse the
        // tier chosen at load. Short on free memory: step down (int8 → int4). Not even
        // int4 fits: fail loudly — needsMemory is a failover trigger, a clear failure beats
        // a crawl.
        let freeGB = LocalImageDisk.availableMemoryGB()
        guard let quantization = LocalImageDisk.clampToFreeMemory(candidate: wanted, freeGB: freeGB) else {
            let int4Set = LocalImageDisk.workingSetGB(quantization: "int4")
            AppState.shared.appendLog("Local image: only \(freeGB ?? 0) GB free — \(model.name) needs about \(int4Set) GB; not loading")
            throw ImageRequest.Problem.needsMemory(neededGB: int4Set, availableGB: freeGB ?? memory)
        }
        if quantization != wanted, let freeGB {
            AppState.shared.appendLog("Local image: \(wanted) would need about \(LocalImageDisk.workingSetGB(quantization: wanted)) GB and only \(freeGB) GB is free — running \(quantization)")
        }
        if let pipeline, residentQuantization == quantization {
            // The setting wants a different tier, but free memory says keep what is resident.
            scheduleIdleUnload()
            return pipeline
        }
        if let inFlight = loadTask { return try await inFlight.value }
        setStatusNote("Loading \(model.name)…")
        let task = Task.detached(priority: .userInitiated) {
            try await Flux2Pipeline(
                configuration: PipelineConfiguration(
                    repoId: model.repo,
                    repoPath: repoPath,
                    // bf16 is full precision; "int8"/"int4" are quantized on the fly by Flux2Kit
                    // (spec §5.4 — int4 is the 16–24 GB Macs tier, measured in the spike).
                    quantize: quantization == "bf16" ? nil : quantization,
                    residency: .keepResident))
        }
        loadTask = task
        let loadStart = CFAbsoluteTimeGetCurrent()
        do {
            let made = try await task.value
            loadTask = nil
            pipeline = made
            residentQuantization = quantization
            isLoadedInRAM = true
            AppState.shared.isLocalImageLoadedInRAM = true
            setStatusNote("Ready")
            // Load seconds and the free-memory decision travel together — the log is where a
            // slow first generation gets diagnosed (2026-12-30).
            let loadSeconds = CFAbsoluteTimeGetCurrent() - loadStart
            let memoryNote = freeGB.map { "\($0) GB free" } ?? "\(memory) GB RAM"
            AppState.shared.appendLog("Local image: \(model.name) loaded (\(quantization), \(memoryNote)) in \(String(format: "%.1f", loadSeconds)) s")
            scheduleIdleUnload()
            return made
        } catch {
            loadTask = nil
            if Self.isDamagedWeights(error), LocalImageDisk.bensonSnapshot(for: model) != nil {
                // Benson's own copy failed on its weights: remove it so the next Download
                // re-fetches (the Voice ID corrupt-cache rule). A snapshot in the user's
                // Hugging Face cache is never removed — Benson does not own that copy.
                try? FileManager.default.removeItem(at: LocalImageDisk.cacheDirectory(for: model))
                let stillThere = Self.isModelAvailable(model)
                AppState.shared.isLocalImageInstalled = stillThere
                setStatusNote(stillThere
                    ? ""
                    : "\(model.name)'s weights were damaged and removed. Press Download to fetch them again.")
                AppState.shared.appendLog(stillThere
                    ? "Local image: removed Benson's damaged copy of \(model.name); the Hugging Face cache will be used instead"
                    : "Local image: removed Benson's damaged copy of \(model.name)")
            } else {
                setStatusNote("")
            }
            AppState.shared.appendLog("Local image: \(model.name) could not load — \(error)")
            throw error
        }
    }

    /// Errors that mean the weights on disk are damaged — truncated safetensors, missing
    /// tensors — rather than a missing snapshot or a usage mistake. Flux2Kit signals truncation
    /// as `missingWeights` and shard/safetensors problems as `loadFailed` (WeightLoading.swift).
    private nonisolated static func isDamagedWeights(_ error: any Error) -> Bool {
        if case Flux2Error.missingWeights = error { return true }
        if case Flux2Error.loadFailed(let message) = error {
            let said = message.lowercased()
            return said.contains("safetensors") || said.contains("weights") || said.contains("corrupt")
        }
        return false
    }

    /// The quantization to run at: the user's setting, clamped to what this Mac's memory offers —
    /// int4 on 16–24 GB Macs, int8 the default on 24 GB+, bf16 the advanced option (spec §5.4).
    /// The ladder lives in `LocalImageDisk` so tests can exercise it hermetically.
    private static func resolvedQuantization(_ model: LocalImageModel) -> String {
        LocalImageDisk.quantization(wanted: ImageSettings.localPrecision(), memoryGB: LocalImageDisk.physicalMemoryGB(), for: model)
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
        // designed 4-step / 1024² operating point. "best" doubles both — but 2048² measured a
        // 16.1 GB peak at int4 (spike, results/kit-int4-2048-best), too much for the 16 GB Macs
        // the int4 tier exists for: there "best" is 1024² at 8 steps instead.
        let best = quality == .best && LocalImageDisk.physicalMemoryGB() >= model.int8RAMGB
        let size = best ? 2048 : 1024
        let steps = quality == .best ? 8 : 4
        let cancellation = GenerationCancellation()
        let timedOut = TimeoutFlag()
        let stepClock = StepClock()
        let generateStart = CFAbsoluteTimeGetCurrent()
        // Free memory at the start of the run, for the completion line: a slow generation is
        // only diagnosable after the fact if the log says what the Mac had to give (dogfood
        // 2026-12-30: the 37 GB-resident brain squeezed an edit into 19 s steps).
        let freeAtStart = LocalImageDisk.availableMemoryGB()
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
            stepClock.record(progress.elapsedMilliseconds)
            Task { @MainActor in self?.generationNote = "Making image — step \(progress.step) of \(progress.totalSteps)" }
        }
        let beforeData = before?.data
        let image: CGImage
        do {
            image = try await withTaskCancellationHandler {
                try await Task.detached(priority: .userInitiated) {
                    if let beforeData, let source = Self.cgImage(from: beforeData) {
                        // An edit: the prior picture is the reference; 0.6 kept identity in the spike.
                        // The reference is downscaled first: the edit path's transient memory scales
                        // with the reference's resolution — a 1024² reference peaked the allocator at
                        // 17.9 GB, a 512² one at 10.0 GB (both int4, spike results/kit-int4-i2i*) —
                        // and 512² kept identity while generating 2.5× faster.
                        let options = ImageToImageOptions(
                            prompt: prompt, strength: 0.6, width: size, height: size,
                            denoise: DenoiseOptions(numSteps: steps, progress: onProgress, cancellation: cancellation))
                        return try pipeline.generateImg2Img(
                            options, source: Self.referenceScaled(source, maxEdge: Self.referenceMaxEdge))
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
        // Where the time went: load has its own line at load; this one breaks the generation
        // down per step, so a crawl (2026-12-30 dogfood: ~160 s for work the spike does in
        // ~15 s) is diagnosable from the log alone.
        let seconds = CFAbsoluteTimeGetCurrent() - generateStart
        let stepTimes = stepClock.snapshot
        let slowest = stepTimes.max().map { String(format: "%.1f", $0 / 1000) } ?? "—"
        AppState.shared.appendLog("Local image: \(model.name) \(before == nil ? "generated" : "edited") in \(String(format: "%.0f", seconds)) s (\(stepTimes.count) steps, slowest \(slowest) s\(freeAtStart.map { ", \($0) GB free at start" } ?? ""))")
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

    /// Per-step times of one generation: the progress callback records from the generating
    /// thread, the completion log reads them afterwards. A lock because the callback is
    /// `@Sendable` and may fire while the main actor is elsewhere.
    private final class StepClock: @unchecked Sendable {
        private let lock = NSLock()
        private var values: [Double] = []
        func record(_ milliseconds: Double) { lock.withLock { values.append(milliseconds) } }
        var snapshot: [Double] { lock.withLock { values } }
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

    /// The longest edge an edit reference is given to the pipeline. Measured (spike, int4,
    /// 1024² output): a 1024² reference drove the edit's transient peak to 17.9 GB; 512² peaked
    /// at 10.0 GB, generated 2.5× faster and kept identity (results/kit-int4-i2i*).
    nonisolated static let referenceMaxEdge = 512

    /// Downscales an edit reference so its longest edge fits `maxEdge` (high quality, sRGB).
    private nonisolated static func referenceScaled(_ image: CGImage, maxEdge: Int) -> CGImage {
        let longEdge = max(image.width, image.height)
        guard longEdge > maxEdge, let space = CGColorSpace(name: CGColorSpace.sRGB) else { return image }
        let scale = Double(maxEdge) / Double(longEdge)
        let width = max(1, Int(Double(image.width) * scale))
        let height = max(1, Int(Double(image.height) * scale))
        guard let context = CGContext(
            data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
            space: space, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return image }
        context.interpolationQuality = .high
        context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
        return context.makeImage() ?? image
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