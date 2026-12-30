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
        XCTAssertEqual(LocalImageDisk.huggingFaceCacheRoot(environment: both).path, "/custom/cache")
        XCTAssertEqual(LocalImageDisk.huggingFaceCacheRoot(environment: ["HF_HOME": "/custom/home"]).path, "/custom/home/hub")
        let home = FileManager.default.homeDirectoryForCurrentUser
        XCTAssertEqual(LocalImageDisk.huggingFaceCacheRoot(environment: [:]).path, home.appendingPathComponent(".cache/huggingface/hub").path)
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
        defaults.set("bf16", forKey: ImageSettings.localPrecisionKey)
        XCTAssertEqual(ImageSettings.localPrecision(defaults), "bf16")
        for value in ["BF16", "int8", "unknown", ""] {
            defaults.set(value, forKey: ImageSettings.localPrecisionKey)
            XCTAssertEqual(ImageSettings.localPrecision(defaults), "int8", value)
        }
    }

    func testKleinMemoryRequirements() {
        XCTAssertEqual(LocalImageDisk.neededMemoryGB(for: .klein4B, quantization: "int8"), 16)
        XCTAssertEqual(LocalImageDisk.neededMemoryGB(for: .klein4B, quantization: "bf16"), 24)
    }
}
