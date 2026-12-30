import Foundation

/// An image model Benson can run on this Mac — the image-side counterpart of `LocalModelKind`.
/// Same methodology (docs/DESIGN-local-images.md §5.3): the user starts the download, weights
/// either already sit on this Mac (the user's Hugging Face cache, used in place) or land in
/// Benson's own folder, and nothing is ever fetched on its own.
struct LocalImageModel: Identifiable, Equatable, Sendable {
    let id: String
    let name: String
    let purpose: String
    /// The Hugging Face repo the weights come from. Apache-2.0, so no gate and no token needed.
    let repo: String
    let licenseNote: String
    /// Shown before the model is on disk.
    let approximateDownload: String
    /// The download's footprint in bytes — what the disk gate reserves before fetching (plus
    /// `LocalImageDisk.downloadHeadroomGB` left over after; spec §5.4). Conservative against the
    /// displayed estimate: the bf16 snapshot measures 16.0 GB, the copy says "about 17 GB".
    let downloadBytes: Int
    /// Physical memory (GB) below which image generation does not run at all. At or above it,
    /// int4 is the tier — the 16–24 GB band (docs/DESIGN-local-images.md §5.4, measured).
    let minimumRAMGB: Int
    /// int8 needs this much: the default on 24 GB+ Macs.
    let int8RAMGB: Int
    /// Full precision (bf16) needs more; offered only on Macs that have it.
    let fullPrecisionRAMGB: Int

    var symbol: String { "photo" }
    /// Benson's folder for these weights — the one the delete action removes. The user's
    /// Hugging Face cache, when it holds the model too, is a separate copy Benson never touches.
    var location: URL? { LocalImageDisk.cacheDirectory(for: self) }

    /// FLUX.2 [klein] 4B — the P1 model: step-distilled (4 steps is its designed operating
    /// point), good quality at int4 even on 16 GB Macs (docs/DESIGN-local-images.md §3.2, §6.1).
    /// Apache-2.0, commercial use allowed — the 4B checkpoint specifically. The 9B sibling is
    /// under a NON-commercial license and must never be added (model card, release decision 4).
    static let klein4B = LocalImageModel(
        id: "flux2-klein-4b",
        name: "FLUX.2 [klein] 4B",
        purpose: "Fast, accurate image generation and editing that runs on this Mac.",
        repo: "black-forest-labs/FLUX.2-klein-4B",
        licenseNote: "Apache-2.0",
        approximateDownload: "about 17 GB",
        downloadBytes: 17_000_000_000,
        minimumRAMGB: 16,
        int8RAMGB: 24,
        fullPrecisionRAMGB: 24
    )

    static let all: [LocalImageModel] = [klein4B]

    /// What a download fetches: the diffusers layout the pipeline loads — the index and the five
    /// component folders — and nothing else. The repo also carries a single-file checkpoint
    /// duplicate (~7 GB) the pipeline never reads; fetching it would make the download 23 GB when
    /// the copy says "about 17 GB" and the disk gate reserves for 17. fnmatch patterns without
    /// FNM_PATHNAME (HubApi's matcher), so `transformer/*` takes the whole folder, nested too.
    var downloadGlobs: [String] {
        ["model_index.json"] + ["tokenizer", "scheduler", "transformer", "text_encoder", "vae"].map { "\($0)/*" }
    }

    static func withID(_ id: String) -> LocalImageModel? { all.first { $0.id == id } }

    /// The folder name in the Hugging Face cache (`models--black-forest-labs--FLUX.2-klein-4B`).
    var hfCacheFolder: String { "models--" + repo.replacingOccurrences(of: "/", with: "--") }
}

/// Where local image weights live, and whether what is there is complete. Pure helpers, so they
/// can be tested with a temporary folder (like `LocalModelDisk`).
enum LocalImageDisk {
    /// Benson's own download folder — one per model, so delete works uniformly. Weights Benson
    /// downloaded live here and only here; the user's Hugging Face cache is read in place but
    /// never written or deleted by Benson (spec §5.3, as amended 2026-12-30).
    static func cacheDirectory(for model: LocalImageModel) -> URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("Benson/ImageModels", isDirectory: true)
            .appendingPathComponent(model.id, isDirectory: true)
    }

    /// The Hugging Face cache root, in order of authority: the folder the user chose in
    /// Settings > On this Mac, then `HF_HUB_CACHE`, then `HF_HOME`/hub, then
    /// `~/.cache/huggingface/hub`. The December survey missed weights already on this Mac
    /// because it only looked at `~/.cache` (spec §6.1) — so the environment wins over the
    /// default. The chosen folder wins over the environment because a GUI-launched app never
    /// inherits the shell's HF_HOME: a cache on another drive would otherwise be invisible
    /// (spec §5.3, as amended 2026-12-30).
    static func huggingFaceCacheRoot(
        environment: [String: String] = ProcessInfo.processInfo.environment,
        fileManager: FileManager = .default,
        cacheFolder: String? = ImageSettings.huggingFaceCacheFolder()
    ) -> URL {
        func expanded(_ path: String) -> URL { URL(fileURLWithPath: (path as NSString).expandingTildeInPath, isDirectory: true) }
        if let chosen = cacheFolder, !chosen.isEmpty { return expanded(chosen) }
        if let hub = environment["HF_HUB_CACHE"], !hub.isEmpty { return expanded(hub) }
        if let home = environment["HF_HOME"], !home.isEmpty { return expanded(home).appendingPathComponent("hub", isDirectory: true) }
        return fileManager.homeDirectoryForCurrentUser.appendingPathComponent(".cache/huggingface/hub", isDirectory: true)
    }

    /// True when the folder holds a complete, loadable snapshot: the diffusers index, every
    /// component folder, at least one weight file under `transformer/`, and nothing half-written
    /// (`.partial`/`.incomplete`) — the Voice ID corrupt-cache pattern (spec §5.3).
    static func isCompleteSnapshot(at url: URL, fileManager: FileManager = .default) -> Bool {
        guard fileManager.fileExists(atPath: url.appendingPathComponent("model_index.json").path) else { return false }
        guard let contents = try? fileManager.contentsOfDirectory(at: url, includingPropertiesForKeys: [.isDirectoryKey]) else { return false }
        for component in ["tokenizer", "scheduler", "transformer", "text_encoder", "vae"] {
            let isThere = contents.contains {
                $0.lastPathComponent == component && ((try? $0.resourceValues(forKeys: [.isDirectoryKey]))?.isDirectory == true)
            }
            guard isThere else { return false }
        }
        let transformer = url.appendingPathComponent("transformer", isDirectory: true)
        guard let weights = try? fileManager.contentsOfDirectory(at: transformer, includingPropertiesForKeys: nil),
              weights.contains(where: { ["safetensors", "bin"].contains($0.pathExtension) || $0.lastPathComponent.hasSuffix(".index.json") }) else { return false }
        guard let enumerator = fileManager.enumerator(at: url, includingPropertiesForKeys: nil) else { return false }
        for case let entry as URL in enumerator {
            let name = entry.lastPathComponent
            // HubApi keeps its own download scratch under a .cache directory inside the repo;
            // its .incomplete staging files there are not signs of a broken snapshot.
            if entry.path.contains("/.cache/") { continue }
            if name.hasSuffix(".partial") || name.hasSuffix(".incomplete") { return false }
        }
        return true
    }

    /// The newest complete snapshot Benson downloaded itself, or nil. Benson's download directory
    /// holds only this model's files, so everything complete found inside belongs to it.
    static func bensonSnapshot(
        for model: LocalImageModel,
        fileManager: FileManager = .default
    ) -> URL? {
        newestCompleteSnapshot(in: cacheDirectory(for: model), fileManager: fileManager)
    }

    /// The newest complete snapshot of `model` in the standard Hugging Face cache, or nil —
    /// weights Benson uses in place when the user already has them (spec §5.3, as amended
    /// 2026-12-30: honor HF_HOME/HF_HUB_CACHE, copy nothing).
    static func huggingFaceSnapshot(
        for model: LocalImageModel,
        fileManager: FileManager = .default,
        cacheFolder: String? = ImageSettings.huggingFaceCacheFolder()
    ) -> URL? {
        let snapshots = huggingFaceCacheRoot(fileManager: fileManager, cacheFolder: cacheFolder)
            .appendingPathComponent(model.hfCacheFolder, isDirectory: true)
            .appendingPathComponent("snapshots", isDirectory: true)
        guard let entries = try? fileManager.contentsOfDirectory(at: snapshots, includingPropertiesForKeys: [.contentModificationDateKey]) else { return nil }
        return newest(of: entries.filter { isCompleteSnapshot(at: $0, fileManager: fileManager) })
    }

    /// Finds the newest complete snapshot at any depth under `root` (Benson's download directory
    /// nests it under the repo id, whose shape is HubApi's to choose). Internal so the nested
    /// layout HubApi produces can be tested with a temporary folder.
    static func newestCompleteSnapshot(in root: URL, fileManager: FileManager = .default) -> URL? {
        guard let enumerator = fileManager.enumerator(
            at: root, includingPropertiesForKeys: [.isDirectoryKey, .contentModificationDateKey],
            options: [.skipsHiddenFiles]
        ) else { return nil }
        var candidates: [URL] = []
        for case let entry as URL in enumerator {
            guard (try? entry.resourceValues(forKeys: [.isDirectoryKey]))?.isDirectory == true else { continue }
            if fileManager.fileExists(atPath: entry.appendingPathComponent("model_index.json").path) {
                // A snapshot root: do not descend into it looking for nested ones.
                enumerator.skipDescendants()
                if isCompleteSnapshot(at: entry, fileManager: fileManager) { candidates.append(entry) }
            }
        }
        return newest(of: candidates)
    }

    private static func newest(of urls: [URL]) -> URL? {
        urls.max { changed($0) < changed($1) }
    }

    private static func changed(_ url: URL) -> Date {
        (try? url.resourceValues(forKeys: [.contentModificationDateKey]))?.contentModificationDate ?? .distantPast
    }

    /// Memory the model needs at this quantization, in GB — what the picker and the engine
    /// compare against `hw.memsize` (spec §5.4). Unknown values fall back to the floor.
    static func neededMemoryGB(for model: LocalImageModel, quantization: String) -> Int {
        switch quantization {
        case "bf16": return model.fullPrecisionRAMGB
        case "int8": return model.int8RAMGB
        default: return model.minimumRAMGB // int4
        }
    }

    /// The quantization to run at: the user's preference, clamped to what this Mac's memory
    /// offers (spec §5.4). Below `minimumRAMGB` nothing runs — the engine's needs-memory check
    /// throws first, so int4 is the fallback returned here. 16–24 GB: int4. 24 GB+: int8 is the
    /// default, bf16 is offered as the advanced option, int4 stays selectable.
    static func quantization(wanted: String, memoryGB: Int, for model: LocalImageModel) -> String {
        if wanted == "bf16", memoryGB >= model.fullPrecisionRAMGB { return "bf16" }
        if wanted == "int8", memoryGB >= model.int8RAMGB { return "int8" }
        if wanted == "int4", memoryGB >= model.minimumRAMGB { return "int4" }
        // The preference belongs to a richer Mac (or is unrecognized): fall to the best tier
        // this Mac offers.
        return memoryGB >= model.int8RAMGB ? "int8" : "int4"
    }

    /// Physical memory in GB.
    static func physicalMemoryGB() -> Int {
        Int(ProcessInfo.processInfo.physicalMemory / (1024 * 1024 * 1024))
    }

    /// Memory the system can hand out right now, in GB: free pages plus inactive ones — cached
    /// but reclaimable without I/O. This is the "free" in the load-time sanity check
    /// (2026-12-30): physical RAM never changes, but what a run can actually use shrinks as
    /// browsers, the voice models and the brain take theirs. Nil only when the mach call
    /// fails; the caller then skips the check rather than guess.
    static func availableMemoryGB() -> Int? {
        var stats = vm_statistics64()
        var count = mach_msg_type_number_t(MemoryLayout<vm_statistics64>.stride / MemoryLayout<integer_t>.stride)
        let result = withUnsafeMutablePointer(to: &stats) { pointer in
            pointer.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                host_statistics64(mach_host_self(), HOST_VM_INFO64, $0, &count)
            }
        }
        guard result == KERN_SUCCESS else { return nil }
        let bytes = (UInt64(stats.free_count) + UInt64(stats.inactive_count)) * UInt64(getpagesize())
        return Int(bytes / (1024 * 1024 * 1024))
    }

    /// The GPU working set a quantization occupies, in GB — the measured peak of the heaviest
    /// path Benson runs (spike, 1024²: int4 10.0 GB for an edit with a 512² reference, int8 10.5,
    /// bf16 15.9 — `results/kit-*`) plus a small margin where the edit path went unmeasured.
    /// Distinct from `neededMemoryGB` — the device-class ladder asking what the Mac *has*; this
    /// asks what a run takes *now*, and is compared against `availableMemoryGB`.
    static func workingSetGB(quantization: String) -> Int {
        switch quantization {
        case "bf16": return 18
        case "int8": return 12
        default: return 10 // int4 — the measured edit peak; text-to-image peaks at 7.5
        }
    }

    /// The largest tier that fits in the memory free right now, stepping the candidate down
    /// (bf16 → int8 → int4); nil when even int4 does not fit. The device-class ladder
    /// (`quantization`) picks the candidate from physical RAM; this clamps it to what the
    /// machine can actually hand out at load time — dogfood 2026-12-30: generations crawled
    /// when free memory was short, and a load-time sanity check either picks the tier that
    /// fits or fails loudly (`needsMemory`, a failover trigger — a clear failure beats a
    /// crawl). Unknown free memory (nil) skips the check, failing open.
    static func clampToFreeMemory(candidate: String, freeGB: Int?) -> String? {
        guard let freeGB else { return candidate }
        let ladder: [String]
        switch candidate {
        case "bf16": ladder = ["bf16", "int8", "int4"]
        case "int8": ladder = ["int8", "int4"]
        default: ladder = ["int4"]
        }
        for tier in ladder where freeGB >= workingSetGB(quantization: tier) { return tier }
        return nil
    }

    // MARK: - The download's disk gate (spec §5.4, 2026-12-30)

    /// The free space that must remain *after* the download finishes: one image model must never
    /// fill a Mac's disk (the user's rule, 2026-12-30).
    static let downloadHeadroomGB = 20

    /// What a download must have room for: the weights themselves plus the headroom left over.
    static func requiredDownloadBytes(for model: LocalImageModel) -> Int {
        model.downloadBytes + downloadHeadroomGB * 1_000_000_000
    }

    /// Whether the download fits: free bytes plus reclaimable ones — Benson's own copy, when it
    /// is there but not a valid snapshot, is replaced by the download, so its bytes come back.
    static func downloadFits(freeBytes: Int, creditBytes: Int = 0, for model: LocalImageModel) -> Bool {
        freeBytes + max(creditBytes, 0) >= requiredDownloadBytes(for: model)
    }

    /// Plain words when the download does not fit, nil when it does.
    static func downloadRoomNote(freeBytes: Int, creditBytes: Int = 0, for model: LocalImageModel) -> String? {
        let needed = Int64(requiredDownloadBytes(for: model))
        let have = Int64(freeBytes + max(creditBytes, 0))
        guard have < needed else { return nil }
        return "The download needs about \(LocalModelDisk.formatted(needed)) free; this Mac has \(LocalModelDisk.formatted(have))."
    }

    /// Free bytes on the volume that would hold `url`, counting APFS purgeable space as available.
    /// Walks up from `url` to the nearest path that exists, so it answers before Benson's download
    /// directory has ever been created. Nil only when no volume can be reached.
    static func freeBytes(onVolumeOf url: URL, fileManager: FileManager = .default) -> Int? {
        var probe = url
        while !fileManager.fileExists(atPath: probe.path) {
            let parent = probe.deletingLastPathComponent()
            guard parent.path != probe.path else { return nil }
            probe = parent
        }
        if let capacity = (try? probe.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey]))?.volumeAvailableCapacityForImportantUsage {
            return Int(capacity)
        }
        if let attributes = try? fileManager.attributesOfFileSystem(forPath: probe.path),
           let free = attributes[.systemFreeSize] as? Int {
            return free
        }
        return nil
    }
}