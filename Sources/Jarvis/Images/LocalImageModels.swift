import Foundation

/// An image model Benson can run on this Mac — the image-side counterpart of `LocalModelKind`.
/// Same methodology (docs/DESIGN-local-images.md §5.3): the user starts the download, Benson owns
/// one canonical cache location, and nothing is ever fetched on its own.
struct LocalImageModel: Identifiable, Equatable, Sendable {
    let id: String
    let name: String
    let purpose: String
    /// The Hugging Face repo the weights come from. Apache-2.0, so no gate and no token needed.
    let repo: String
    let licenseNote: String
    /// Shown before the model is on disk.
    let approximateDownload: String
    /// Physical memory (GB) the model needs at the default int8 quantization.
    let minimumRAMGB: Int
    /// Full precision (bf16) needs more; offered only on Macs that have it.
    let fullPrecisionRAMGB: Int

    var symbol: String { "photo" }
    /// The folder holding the weights — the same one the delete action removes.
    var location: URL? { LocalImageDisk.cacheDirectory(for: self) }

    /// FLUX.2 [klein] 4B — the P1 model: step-distilled (4 steps is its designed operating
    /// point), good quality at int8 on 16 GB Macs (docs/DESIGN-local-images.md §3.2, §6.1).
    static let klein4B = LocalImageModel(
        id: "flux2-klein-4b",
        name: "FLUX.2 [klein] 4B",
        purpose: "Fast, accurate image generation and editing that runs on this Mac.",
        repo: "black-forest-labs/FLUX.2-klein-4B",
        licenseNote: "Apache-2.0",
        approximateDownload: "about 17 GB",
        minimumRAMGB: 16,
        fullPrecisionRAMGB: 24
    )

    static let all: [LocalImageModel] = [klein4B]

    static func withID(_ id: String) -> LocalImageModel? { all.first { $0.id == id } }

    /// The folder name in the Hugging Face cache (`models--black-forest-labs--FLUX.2-klein-4B`).
    var hfCacheFolder: String { "models--" + repo.replacingOccurrences(of: "/", with: "--") }
}

/// Where local image weights live, and whether what is there is complete. Pure helpers, so they
/// can be tested with a temporary folder (like `LocalModelDisk`).
enum LocalImageDisk {
    /// Benson's canonical cache: one folder per model, so delete works uniformly and runtime
    /// never reads weights from outside it (spec §5.3).
    static func cacheDirectory(for model: LocalImageModel) -> URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("Benson/ImageModels", isDirectory: true)
            .appendingPathComponent(model.id, isDirectory: true)
    }

    /// The standard Hugging Face cache root: `HF_HUB_CACHE`, then `HF_HOME`/hub, then
    /// `~/.cache/huggingface/hub`. The December survey missed weights already on this Mac
    /// because it only looked at `~/.cache` (spec §6.1) — so the environment wins.
    static func huggingFaceCacheRoot(
        environment: [String: String] = ProcessInfo.processInfo.environment,
        fileManager: FileManager = .default
    ) -> URL {
        func expanded(_ path: String) -> URL { URL(fileURLWithPath: (path as NSString).expandingTildeInPath, isDirectory: true) }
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
            if name.hasSuffix(".partial") || name.hasSuffix(".incomplete") { return false }
        }
        return true
    }

    /// The newest complete snapshot of `model` in the standard Hugging Face cache, or nil —
    /// what the Download action checks before it goes to the network (spec §5.3).
    static func huggingFaceSnapshot(
        for model: LocalImageModel,
        fileManager: FileManager = .default
    ) -> URL? {
        let snapshots = huggingFaceCacheRoot(fileManager: fileManager)
            .appendingPathComponent(model.hfCacheFolder, isDirectory: true)
            .appendingPathComponent("snapshots", isDirectory: true)
        guard let entries = try? fileManager.contentsOfDirectory(at: snapshots, includingPropertiesForKeys: [.contentModificationDateKey]) else { return nil }
        func changed(_ url: URL) -> Date {
            (try? url.resourceValues(forKeys: [.contentModificationDateKey]))?.contentModificationDate ?? .distantPast
        }
        return entries
            .filter { isCompleteSnapshot(at: $0, fileManager: fileManager) }
            .max(by: { changed($0) < changed($1) })
    }

    /// Memory the model needs at this quantization, in GB — what the picker and the engine
    /// compare against `hw.memsize` (spec §5.4).
    static func neededMemoryGB(for model: LocalImageModel, quantization: String) -> Int {
        quantization == "bf16" ? model.fullPrecisionRAMGB : model.minimumRAMGB
    }

    /// Physical memory in GB.
    static func physicalMemoryGB() -> Int {
        Int(ProcessInfo.processInfo.physicalMemory / (1024 * 1024 * 1024))
    }
}