import Foundation
import XCTest
@testable import JarvisCore

final class LocalImageTests: XCTestCase {
    private let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)

    override func tearDown() async throws {
        if FileManager.default.fileExists(atPath: folder.path) {
            try FileManager.default.removeItem(at: folder)
        }
    }

    private func makeSnapshot(at url: URL) throws {
        for component in ["tokenizer", "scheduler", "transformer", "text_encoder", "vae"] {
            try FileManager.default.createDirectory(at: url.appendingPathComponent(component), withIntermediateDirectories: true)
        }
        try Data("{}".utf8).write(to: url.appendingPathComponent("model_index.json"))
        try Data().write(to: url.appendingPathComponent("transformer/model.safetensors"))
    }

    func testSnapshotRequiresIndexComponentsAndWeights() throws {
        for path in ["model_index.json", "tokenizer", "scheduler", "transformer", "text_encoder", "vae", "transformer/model.safetensors"] {
            try makeSnapshot(at: folder)
            XCTAssertTrue(LocalImageDisk.isCompleteSnapshot(at: folder))
            try FileManager.default.removeItem(at: folder.appendingPathComponent(path))
            XCTAssertFalse(LocalImageDisk.isCompleteSnapshot(at: folder), path)
        }
    }

    func testSnapshotRejectsUnfinishedFiles() throws {
        try makeSnapshot(at: folder)
        for path in ["download.partial", "vae/model.incomplete", "tokenizer/data.partial"] {
            let file = folder.appendingPathComponent(path)
            try Data().write(to: file)
            XCTAssertFalse(LocalImageDisk.isCompleteSnapshot(at: folder), path)
            try FileManager.default.removeItem(at: file)
            XCTAssertTrue(LocalImageDisk.isCompleteSnapshot(at: folder))
        }
    }

    func testHuggingFaceCacheRootPrecedence() {
        let both = ["HF_HUB_CACHE": "/custom/cache", "HF_HOME": "/custom/home"]
        XCTAssertEqual(LocalImageDisk.huggingFaceCacheRoot(environment: both, cacheFolder: nil).path, "/custom/cache")
        XCTAssertEqual(LocalImageDisk.huggingFaceCacheRoot(environment: ["HF_HOME": "/custom/home"], cacheFolder: nil).path, "/custom/home/hub")
        let home = FileManager.default.homeDirectoryForCurrentUser
        XCTAssertEqual(LocalImageDisk.huggingFaceCacheRoot(environment: [:], cacheFolder: nil).path, home.appendingPathComponent(".cache/huggingface/hub").path)
    }

    // A GUI-launched app never inherits the shell's HF_HOME, so the folder chosen in settings
    // wins over the environment (spec §5.3, as amended 2026-12-30).
    func testChosenCacheFolderWinsOverEnvironment() {
        let both = ["HF_HUB_CACHE": "/custom/cache", "HF_HOME": "/custom/home"]
        XCTAssertEqual(LocalImageDisk.huggingFaceCacheRoot(environment: both, cacheFolder: "/chosen/cache").path, "/chosen/cache")
        XCTAssertEqual(LocalImageDisk.huggingFaceCacheRoot(environment: both, cacheFolder: "").path, "/custom/cache", "empty means no choice")
        let home = FileManager.default.homeDirectoryForCurrentUser
        XCTAssertEqual(LocalImageDisk.huggingFaceCacheRoot(environment: [:], cacheFolder: "~/weights").path,
                       home.appendingPathComponent("weights").path, "tilde expands")
    }

    // The first-run guidance (spec §5.9): an incapable Mac keeps the current key message; a
    // capable one is told its options, local and cloud together.
    func testGuidanceIsNothingForAnIncapableMac() {
        XCTAssertNil(ImageSetup.guidance(.init(canRunLocal: false, downloaded: false, roomForDownload: true, hasOpenRouterKey: false, hasOpenAIKey: false)))
    }

    func testGuidanceOffersLocalAndCloudOnACapableMac() throws {
        let guidance = ImageSetup.guidance(.init(canRunLocal: true, downloaded: false, roomForDownload: true, hasOpenRouterKey: false, hasOpenAIKey: false))
        let text = try XCTUnwrap(guidance)
        XCTAssertTrue(text.contains("FLUX.2 [klein] 4B"), "the local model is named")
        XCTAssertTrue(text.contains("about 17 GB"), "what it costs in disk is said")
        XCTAssertTrue(text.contains("kind download"), "the voice path to fetch it is named")
        XCTAssertTrue(text.contains("kind model"), "the voice path to choose is named")
        XCTAssertTrue(text.contains("kind settings"), "the voice path to Settings is named")
        XCTAssertTrue(text.contains("OpenRouter or OpenAI"), "the cloud way is offered too")
    }

    func testGuidanceSaysWhenThereIsNoRoomToDownload() throws {
        let text = try XCTUnwrap(ImageSetup.guidance(.init(canRunLocal: true, downloaded: false, roomForDownload: false, hasOpenRouterKey: true, hasOpenAIKey: false)))
        XCTAssertTrue(text.contains("37 GB"), "the disk gate's words carry over: \(text)")
        XCTAssertTrue(text.contains("free up disk space"), "what to do about it is said: \(text)")
    }

    func testModelIDMapping() {
        XCTAssertEqual(ImageSetup.modelID(named: "use the local one"), "local/flux2-klein-4b")
        XCTAssertEqual(ImageSetup.modelID(named: "flux"), "local/flux2-klein-4b")
        XCTAssertEqual(ImageSetup.modelID(named: "on this mac"), "local/flux2-klein-4b")
        XCTAssertEqual(ImageSetup.modelID(named: "OpenRouter"), "google/gemini-nano-banana-3")
        XCTAssertEqual(ImageSetup.modelID(named: "gpt image"), "gpt-image-2.6-flare")
        XCTAssertEqual(ImageSetup.modelID(named: "chatgpt"), "gpt-image-2.6-flare")
        XCTAssertEqual(ImageSetup.modelID(named: "automatic"), "")
        XCTAssertEqual(ImageSetup.modelID(named: "  Auto  "), "")
        XCTAssertEqual(ImageSetup.modelID(named: ""), "", "no words means automatic")
        XCTAssertNil(ImageSetup.modelID(named: "banana phone"), "what it did not catch, the handler says so")
    }

    // Failover (spec §5.10): local to cloud is toggle-gated and announced; cloud to local is the
    // free, private rescue; a refusal or a stop is never routed around.
    func testFailoverTargets() throws {
        let local = try XCTUnwrap(ImageModels.all.first { $0.provider == .local })
        let cloud = try XCTUnwrap(ImageModels.all.first { $0.provider == .openRouter })
        func target(
            _ error: any Error, from failed: ImageModel, toggle: Bool = true,
            openRouter: Bool = true, openAI: Bool = false, prefersOpenAI: Bool = false, localReady: Bool = true
        ) -> ImageModel? {
            ImageFailover.target(
                for: error, from: failed, toggleOn: toggle,
                hasOpenRouterKey: openRouter, hasOpenAIKey: openAI,
                prefersOpenAI: prefersOpenAI, localReady: localReady)
        }
        // Anything that stopped this Mac fails over to cloud — except a stop.
        XCTAssertEqual(target(ImageRequest.Problem.outOfMemory, from: local)?.id, cloud.id)
        XCTAssertEqual(target(ImageRequest.Problem.tookTooLong, from: local)?.id, cloud.id)
        XCTAssertEqual(target(ImageRequest.Problem.modelNotDownloaded, from: local)?.id, cloud.id, "an unmounted volume still gets an image")
        XCTAssertEqual(
            target(ImageRequest.Problem.outOfMemory, from: local, openRouter: false, openAI: true)?.id,
            "gpt-image-2.6-flare", "the OpenAI side when that is the key there")
        XCTAssertNil(target(CancellationError(), from: local), "a stop is never retried around")
        XCTAssertNil(target(ImageRequest.Problem.outOfMemory, from: local, toggle: false), "the toggle says no")
        XCTAssertNil(target(ImageRequest.Problem.outOfMemory, from: local, openRouter: false, openAI: false), "no cloud keys, no failover")
        // Cloud to local: the plumbing failures rescue with the free, private side — no toggle.
        XCTAssertEqual(target(ImageRequest.Problem.dailyLimit, from: cloud, toggle: false)?.provider, .local)
        XCTAssertEqual(target(LLMClientError.httpError(402, ""), from: cloud)?.provider, .local)
        XCTAssertEqual(target(URLError(.timedOut), from: cloud)?.provider, .local)
        XCTAssertNil(target(LLMClientError.httpError(400, "moderation"), from: cloud), "a refusal is respected, not routed around")
        XCTAssertNil(target(LLMClientError.httpError(400, "content policy"), from: cloud))
        XCTAssertNil(target(ImageRequest.Problem.notKept, from: cloud), "the same disk stops both")
        XCTAssertNil(target(LLMClientError.httpError(402, ""), from: cloud, localReady: false), "no weights here, no rescue")
    }

    func testFailoverNoteNamesWhatStoppedAndWhoIsNext() throws {
        let local = try XCTUnwrap(ImageModels.all.first { $0.provider == .local })
        let cloud = try XCTUnwrap(ImageModels.all.first { $0.provider == .openRouter })
        XCTAssertEqual(
            ImageFailover.note(for: ImageRequest.Problem.outOfMemory, to: cloud),
            "This Mac ran out of memory — making it with Nano Banana 3 instead.")
        XCTAssertEqual(
            ImageFailover.note(for: ImageRequest.Problem.dailyLimit, to: local),
            "Today\u{2019}s spending limit is reached — finishing it on this Mac instead.")
    }

    // Download status (spec §5.11): asking how a download is going answers with the live truth —
    // never a watch of the screen, never a stale plan, and a finished download is announced, so
    // the user never has to ask again.
    func testDownloadNoteAnswersTheLiveTruth() throws {
        let model = LocalImageModel.klein4B
        let running = try XCTUnwrap(ImageSetup.downloadNote(isDownloading: true, fraction: 0.62, available: false, model: model))
        XCTAssertTrue(running.contains("62% done"), running)
        XCTAssertTrue(running.contains("no watching needed"), "the answer retires the watch")
        let starting = try XCTUnwrap(ImageSetup.downloadNote(isDownloading: true, fraction: nil, available: false, model: model))
        XCTAssertTrue(starting.contains("0% done"), "no fraction yet is still honest")
        let ready = try XCTUnwrap(ImageSetup.downloadNote(isDownloading: false, fraction: nil, available: true, model: model))
        XCTAssertEqual(ready, "\(model.name) is already on this Mac. That is all: tell the user it is ready to use")
        XCTAssertNil(ImageSetup.downloadNote(isDownloading: false, fraction: nil, available: false, model: model), "neither: the gates run and the fetch starts")
    }

    // The download takes the diffusers layout the pipeline loads and leaves the repo's
    // single-file checkpoint duplicate (~7 GB) behind — the copy says "about 17 GB" because the
    // layout measures 16.0, and the disk gate reserves for 17.
    func testDownloadGlobsTakeTheLayoutAndLeaveTheDuplicate() {
        let globs = LocalImageModel.klein4B.downloadGlobs
        func matches(_ file: String) -> Bool { globs.contains { fnmatch($0, file, 0) == 0 } }
        XCTAssertTrue(matches("model_index.json"))
        for component in ["tokenizer", "scheduler", "transformer", "text_encoder", "vae"] {
            XCTAssertTrue(matches("\(component)/config.json"), component)
            XCTAssertTrue(matches("\(component)/nested/deep/file.safetensors"), "\(component)/* spans / without FNM_PATHNAME")
        }
        XCTAssertFalse(matches("flux-2-klein-4b.safetensors"), "the single-file duplicate is not fetched")
        XCTAssertFalse(matches("editing.jpg"))
        XCTAssertFalse(matches("README.md"))
    }

    // The disk gate (spec §5.4): 17 GB of weights must still leave 20 GB free afterwards.
    func testDownloadRoomGate() {
        let model = LocalImageModel.klein4B
        XCTAssertEqual(model.downloadBytes, 17_000_000_000)
        XCTAssertEqual(LocalImageDisk.requiredDownloadBytes(for: model), 37_000_000_000, "the weights plus 20 GB left over")
        XCTAssertTrue(LocalImageDisk.downloadFits(freeBytes: 37_000_000_000, for: model))
        XCTAssertFalse(LocalImageDisk.downloadFits(freeBytes: 36_999_999_999, for: model), "one byte short is short")
        XCTAssertTrue(
            LocalImageDisk.downloadFits(freeBytes: 25_000_000_000, creditBytes: 12_000_000_000, for: model),
            "a damaged copy the download replaces counts as reclaimable")
        XCTAssertTrue(LocalImageDisk.downloadFits(freeBytes: 40_000_000_000, creditBytes: -5, for: model), "negative credit is no credit")
    }

    func testDownloadRoomNoteSaysWhatIsNeededAndWhatThereIs() {
        XCTAssertNil(LocalImageDisk.downloadRoomNote(freeBytes: 40_000_000_000, for: .klein4B))
        let note = LocalImageDisk.downloadRoomNote(freeBytes: 24_000_000_000, for: .klein4B)
        let text = try? XCTUnwrap(note)
        XCTAssertTrue(text?.contains("37 GB") == true, "the need is stated: \(text ?? "nil")")
        XCTAssertTrue(text?.contains("24 GB") == true, "what there is, is stated: \(text ?? "nil")")
    }

    func testFreeBytesOnVolumeAnswersBeforeTheFolderExists() throws {
        let free = try XCTUnwrap(LocalImageDisk.freeBytes(onVolumeOf: folder), "the temp volume is reachable")
        XCTAssertGreaterThan(free, 0)
        // Benson's download directory does not exist on a first run: the probe walks up to a
        // path that does and reads that volume (spec §5.4).
        let nested = folder.appendingPathComponent("Benson/ImageModels/flux2-klein-4b", isDirectory: true)
        XCTAssertGreaterThan(try XCTUnwrap(LocalImageDisk.freeBytes(onVolumeOf: nested)), 0)
    }

    func testChosenCacheFolderFindsTheSnapshotWithoutTheEnvironment() throws {
        // The point of the choice: a cache on another drive is found with no HF_HOME in sight
        // (spec §5.3, as amended 2026-12-30).
        let revision = folder.appendingPathComponent("models--black-forest-labs--FLUX.2-klein-4B/snapshots/e7b7dc27")
        try makeSnapshot(at: revision)
        XCTAssertEqual(LocalImageDisk.huggingFaceSnapshot(for: .klein4B, cacheFolder: folder.path)?.lastPathComponent, "e7b7dc27")
        XCTAssertNil(LocalImageDisk.huggingFaceSnapshot(for: .klein4B, cacheFolder: folder.appendingPathComponent("elsewhere").path))
    }

    // Redirect the hub listing even if the developer has set HF_HOME or HF_HUB_CACHE.
    private final class FixtureCache: FileManager, @unchecked Sendable {
        let root: URL

        init(root: URL) {
            self.root = root
            super.init()
        }

        override func contentsOfDirectory(
            at url: URL, includingPropertiesForKeys keys: [URLResourceKey]?,
            options mask: FileManager.DirectoryEnumerationOptions = []
        ) throws -> [URL] {
            let directory = url.lastPathComponent == "snapshots"
                ? root.appendingPathComponent(url.deletingLastPathComponent().lastPathComponent).appendingPathComponent("snapshots")
                : url
            return try super.contentsOfDirectory(at: directory, includingPropertiesForKeys: keys, options: mask)
        }
    }

    func testHuggingFaceSnapshotSelectsNewestCompleteRevision() throws {
        let cache = FixtureCache(root: folder)
        let snapshots = folder.appendingPathComponent("models--black-forest-labs--FLUX.2-klein-4B/snapshots")
        func selected() -> String? { LocalImageDisk.huggingFaceSnapshot(for: .klein4B, fileManager: cache)?.lastPathComponent }

        XCTAssertNil(selected())
        try cache.createDirectory(at: snapshots, withIntermediateDirectories: true)
        XCTAssertNil(selected())

        let older = snapshots.appendingPathComponent("aaa")
        let newer = snapshots.appendingPathComponent("bbb")
        let unfinished = snapshots.appendingPathComponent("ccc")
        for revision in [older, newer, unfinished] { try makeSnapshot(at: revision) }
        try Data().write(to: unfinished.appendingPathComponent("download.partial"))
        func setDate(_ url: URL, _ seconds: TimeInterval) throws {
            try cache.setAttributes([.modificationDate: Date(timeIntervalSince1970: seconds)], ofItemAtPath: url.path)
        }
        try setDate(older, 100)
        try setDate(newer, 200)
        try setDate(unfinished, 400)
        XCTAssertEqual(selected(), newer.lastPathComponent)
        try setDate(older, 300)
        XCTAssertEqual(selected(), older.lastPathComponent)
    }

    func testNestedSnapshotDiscoveryFindsCommitUnderDownloadLayout() throws {
        // HubApi nests its downloads as <base>/models/<repo-id>/snapshots/<commit> and keeps its
        // own scratch under a .cache directory inside the repo; discovery must find the commit
        // folder and never mistake the scratch for a broken snapshot (spec §5.3).
        let repo = folder.appendingPathComponent("models/black-forest-labs--FLUX.2-klein-4B")
        let snapshots = repo.appendingPathComponent("snapshots")
        let complete = snapshots.appendingPathComponent("e7b7dc27")
        try makeSnapshot(at: complete)
        let partial = snapshots.appendingPathComponent("5e67da95")
        try makeSnapshot(at: partial)
        try FileManager.default.removeItem(at: partial.appendingPathComponent("vae"))
        let scratch = repo.appendingPathComponent(".cache/huggingface/download")
        try FileManager.default.createDirectory(at: scratch, withIntermediateDirectories: true)
        try Data().write(to: scratch.appendingPathComponent("blob.abc123.incomplete"))

        // Compared by name: the enumerator resolves /var to /private/var and adds a trailing slash.
        XCTAssertEqual(LocalImageDisk.newestCompleteSnapshot(in: folder)?.lastPathComponent, complete.lastPathComponent)
    }

    func testLocalModelRegistrationAndProviderGating() throws {
        let model = try XCTUnwrap(ImageModels.all.first { $0.localID == "flux2-klein-4b" })
        XCTAssertEqual(model.provider, .local)
        for router in [false, true] {
            for ai in [false, true] {
                for local in [false, true] {
                    let models = ImageModels.there(hasOpenRouterKey: router, hasOpenAIKey: ai, hasLocalImage: local)
                    XCTAssertEqual(models.contains { $0.provider == .openRouter }, router)
                    XCTAssertEqual(models.contains { $0.provider == .openAI }, ai)
                    XCTAssertEqual(models.contains(model), local)
                }
            }
        }
    }

    func testSelectionUsesPickThenPreferenceThenFirstAvailable() throws {
        let local = try XCTUnwrap(ImageModels.all.first { $0.provider == .local })
        func selected(router: Bool, ai: Bool, available: Bool) -> ImageModel? {
            ImageModels.inUse(picked: local.id, prefersOpenAI: true, hasOpenRouterKey: router,
                              hasOpenAIKey: ai, hasLocalImage: available)
        }
        XCTAssertEqual(selected(router: true, ai: true, available: true), local)
        XCTAssertEqual(selected(router: true, ai: true, available: false), ImageModels.all.first { $0.provider == .openAI })
        XCTAssertEqual(selected(router: true, ai: false, available: false), ImageModels.all.first { $0.provider == .openRouter })
        XCTAssertNil(selected(router: false, ai: false, available: false))
    }

    func testLocalProblemExplanations() {
        typealias Problem = ImageRequest.Problem
        XCTAssertTrue(ImageRequest.explain(Problem.modelNotDownloaded).contains("isn't on this Mac yet"))
        let memory = ImageRequest.explain(Problem.needsMemory(neededGB: 24, availableGB: 16))
        XCTAssertTrue(memory.contains("needs about 24 GB"))
        XCTAssertTrue(memory.contains("has 16 GB"))
        XCTAssertTrue(ImageRequest.explain(Problem.outOfMemory).contains("ran out of memory"))
        XCTAssertTrue(ImageRequest.explain(Problem.tookTooLong).contains("took too long"))
        XCTAssertEqual(ImageRequest.explain(Problem.localNotRemote), SideRequest.explain(Problem.localNotRemote))
    }

    func testLocalPrecisionDefaultsAndClamping() throws {
        let suite = "LocalImageTests." + UUID().uuidString
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        XCTAssertEqual(ImageSettings.localPrecision(defaults), "int8")
        for value in ["int4", "int8", "bf16"] {
            defaults.set(value, forKey: ImageSettings.localPrecisionKey)
            XCTAssertEqual(ImageSettings.localPrecision(defaults), value)
        }
        for value in ["BF16", "INT4", "unknown", ""] {
            defaults.set(value, forKey: ImageSettings.localPrecisionKey)
            XCTAssertEqual(ImageSettings.localPrecision(defaults), "int8", value)
        }
    }

    func testKleinMemoryRequirements() {
        // Under 16 GB image generation does not run at all; 16–24 GB is the int4 tier;
        // 24 GB+ offers int8 (the default there) and bf16.
        XCTAssertEqual(LocalImageDisk.neededMemoryGB(for: .klein4B, quantization: "int4"), 16)
        XCTAssertEqual(LocalImageDisk.neededMemoryGB(for: .klein4B, quantization: "int8"), 24)
        XCTAssertEqual(LocalImageDisk.neededMemoryGB(for: .klein4B, quantization: "bf16"), 24)
        XCTAssertEqual(LocalImageDisk.neededMemoryGB(for: .klein4B, quantization: "nonsense"), 16, "unknown falls back to the floor")
    }

    func testQuantizationClampsToTheMacsMemory() {
        let model = LocalImageModel.klein4B
        func q(_ wanted: String, _ memory: Int) -> String {
            LocalImageDisk.quantization(wanted: wanted, memoryGB: memory, for: model)
        }
        // Under the floor nothing runs — the engine's needs-memory check throws first; the
        // ladder still names the fallback tier.
        XCTAssertEqual(q("int8", 8), "int4")
        // 16–24 GB: int4, and a preference for a richer Mac clamps down to it.
        XCTAssertEqual(q("int4", 16), "int4")
        XCTAssertEqual(q("int8", 20), "int4")
        XCTAssertEqual(q("bf16", 20), "int4")
        // 24 GB+: int8 is the default, bf16 is offered, int4 stays selectable.
        XCTAssertEqual(q("int8", 24), "int8")
        XCTAssertEqual(q("bf16", 24), "bf16")
        XCTAssertEqual(q("int4", 64), "int4")
        XCTAssertEqual(q("nonsense", 24), "int8")
        XCTAssertEqual(q("nonsense", 16), "int4")
    }

    // The free-memory sanity check (2026-12-30): the ladder picks the tier from physical RAM;
    // this clamps to what the Mac can hand out at load time — dogfood showed generations
    // crawling when free memory was short.
    func testWorkingSetOrdersTiers() {
        XCTAssertLessThan(LocalImageDisk.workingSetGB(quantization: "int4"), LocalImageDisk.workingSetGB(quantization: "int8"))
        XCTAssertLessThan(LocalImageDisk.workingSetGB(quantization: "int8"), LocalImageDisk.workingSetGB(quantization: "bf16"))
    }

    func testClampToFreeMemoryStepsDownAndFailsLoudly() {
        func clamp(_ candidate: String, _ free: Int?) -> String? {
            LocalImageDisk.clampToFreeMemory(candidate: candidate, freeGB: free)
        }
        // Working sets: int4 10 (the measured edit peak), int8 12, bf16 18.
        // Plenty free: the candidate stands.
        XCTAssertEqual(clamp("int8", 50), "int8")
        XCTAssertEqual(clamp("bf16", 50), "bf16")
        XCTAssertEqual(clamp("int8", 12), "int8")
        XCTAssertEqual(clamp("bf16", 18), "bf16")
        // Short on free memory: step down — "use int8 or int4 based on what's free".
        XCTAssertEqual(clamp("int8", 11), "int4")
        XCTAssertEqual(clamp("bf16", 13), "int8")
        XCTAssertEqual(clamp("bf16", 11), "int4")
        // int4 is the floor; its boundary is inclusive.
        XCTAssertEqual(clamp("int4", 10), "int4")
        // Not even int4 fits: nil — the engine throws needsMemory (a failover trigger).
        XCTAssertNil(clamp("int8", 9))
        XCTAssertNil(clamp("int4", 0))
        // Unknown free memory: fail open, the candidate stands.
        XCTAssertEqual(clamp("int8", nil), "int8")
    }

    func testAvailableMemoryIsSane() {
        guard let available = LocalImageDisk.availableMemoryGB() else {
            return XCTFail("host_statistics64 answers on every macOS")
        }
        XCTAssertGreaterThan(available, 0)
        XCTAssertLessThanOrEqual(available, LocalImageDisk.physicalMemoryGB())
    }
}
