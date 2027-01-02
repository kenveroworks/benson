import Combine
import Compression
import Foundation
import os

/// The languages of TinyASR and the files that hold them: `Resources/Shared/spoken-languages.json`, the same file on
/// Windows and Linux. Who is not understood well in their own language picks it in Settings.
public struct SpokenLanguages: Decodable, Sendable {
    public struct File: Decodable, Sendable, Equatable {
        public let name: String
        /// Bytes as they are downloaded, and unpacked.
        public let download: Int
        public let downloadSHA256: String
        public let size: Int
    }

    public struct Language: Decodable, Sendable, Identifiable, Hashable {
        public let code: String
        public let name: String
        let file: String
        public var id: String { code }
    }

    let source: URL
    /// Finds the speech in the sound. Every language needs it.
    let detector: File
    let files: [File]
    public let languages: [Language]

    public static let all: SpokenLanguages? = VoiceLexicon.sharedResourceDirectories().lazy
        .compactMap { try? Data(contentsOf: $0.appendingPathComponent("spoken-languages.json")) }
        .compactMap { try? JSONDecoder().decode(SpokenLanguages.self, from: $0) }
        .first

    public func language(_ code: String?) -> Language? { languages.first { $0.code == code } }

    func file(of language: Language) -> File? { files.first { $0.name == language.file } }

    /// Everything that has to be on this Mac for `language`.
    func needed(for language: Language) -> [File] { [detector] + [file(of: language)].compactMap { $0 } }
}

/// Where the files are, and how they get there.
enum SpokenLanguageFiles {
    static let folder = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("Benson", isDirectory: true).appendingPathComponent("Languages", isDirectory: true)

    enum Problem: Error { case damaged }

    static func isThere(_ file: SpokenLanguages.File, in folder: URL = folder) -> Bool {
        let size = try? FileManager.default.attributesOfItem(atPath: folder.appendingPathComponent(file.name).path)[.size] as? Int
        return size == file.size
    }

    /// Puts a downloaded file in its place, if it is the very one that was asked for.
    static func unpack(_ download: URL, as file: SpokenLanguages.File, in folder: URL = folder) throws {
        guard try SmartTurnController.sha256Hex(ofFileAt: download) == file.downloadSHA256,
              let plain = unzipped(try Data(contentsOf: download, options: .mappedIfSafe), size: file.size) else { throw Problem.damaged }
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try plain.write(to: folder.appendingPathComponent(file.name), options: .atomic)
    }

    /// The content of a gzip file, nil when it isn't exactly `size` bytes.
    static func unzipped(_ packed: Data, size: Int) -> Data? {
        let bytes = [UInt8](packed.prefix(1_024))
        guard bytes.count >= 18, bytes[0] == 0x1f, bytes[1] == 0x8b, bytes[2] == 8 else { return nil }
        let flags = bytes[3]
        var start = 10
        if flags & 4 != 0 { start += 2 + Int(bytes[10]) + Int(bytes[11]) << 8 }
        // The file's name and a remark, each ended by a zero.
        for flag: UInt8 in [8, 16] where flags & flag != 0 {
            guard start < bytes.count, let end = bytes[start...].firstIndex(of: 0) else { return nil }
            start = end + 1
        }
        if flags & 2 != 0 { start += 2 }
        guard start < packed.count else { return nil }
        // One byte of room more than there should be, so that a longer one is noticed.
        var plain = Data(count: size + 1)
        let length = plain.withUnsafeMutableBytes { room in
            packed.withUnsafeBytes { from in
                compression_decode_buffer(
                    room.bindMemory(to: UInt8.self).baseAddress!, size + 1,
                    from.bindMemory(to: UInt8.self).baseAddress! + start, packed.count - start, nil, COMPRESSION_ZLIB
                )
            }
        }
        guard length == size else { return nil }
        plain.removeLast()
        return plain
    }

    /// Only the files that are in use stay.
    static func keepOnly(_ files: [SpokenLanguages.File], in folder: URL = folder) {
        let wanted = Set(files.map(\.name))
        for name in (try? FileManager.default.contentsOfDirectory(atPath: folder.path)) ?? [] where !wanted.contains(name) {
            try? FileManager.default.removeItem(at: folder.appendingPathComponent(name))
        }
    }
}

/// The language picked in Settings, and its download. Until its file is on this Mac, everything stays as it was.
@MainActor
public final class SpokenLanguage: ObservableObject {
    public static let shared = SpokenLanguage()

    enum State: Equatable { case idle, downloading(Double), failed }

    private nonisolated static let key = "jarvis.spokenLanguage"

    /// What is picked, also while it is still downloading. Nil: the Mac's own language.
    @Published public private(set) var picked: SpokenLanguages.Language?
    @Published private(set) var state = State.idle
    private var download: Task<Void, Never>?

    /// Whether this build has the recognizer in it.
    static var isOffered: Bool { TinyLibrary.shared != nil && SpokenLanguages.all != nil }

    private init() {
        picked = SpokenLanguages.all?.language(UserDefaults.standard.string(forKey: Self.key))
    }

    /// The picked language, once it can be used.
    nonisolated static func ready() -> SpokenLanguages.Language? {
        guard TinyLibrary.shared != nil, let all = SpokenLanguages.all,
              let language = all.language(UserDefaults.standard.string(forKey: key)),
              all.needed(for: language).allSatisfy({ SpokenLanguageFiles.isThere($0) }) else { return nil }
        return language
    }

    /// A download that was cut off last time goes on.
    public func resume() {
        if let picked, Self.ready() == nil { fetch(picked) }
    }

    public func pick(_ code: String?) {
        guard let all = SpokenLanguages.all, code != picked?.code || state == .failed else { return }
        download?.cancel()
        download = nil
        state = .idle
        picked = all.language(code)
        UserDefaults.standard.set(picked?.code, forKey: Self.key)
        SpeechLanguagePlan.languageChanged()
        guard let picked else {
            TinySpeech.shared.letGo()
            SpokenLanguageFiles.keepOnly([])
            return
        }
        if Self.ready() == nil { fetch(picked) } else { finish(picked) }
    }

    private func finish(_ language: SpokenLanguages.Language) {
        state = .idle
        SpeechLanguagePlan.languageChanged()
        if let all = SpokenLanguages.all { SpokenLanguageFiles.keepOnly(all.needed(for: language)) }
        TinySpeech.shared.warmUp(language)
        AppState.shared.appendLog("Speech recognition: \(SpeechLanguagePlan.current.summary)")
    }

    private func fetch(_ language: SpokenLanguages.Language) {
        guard let all = SpokenLanguages.all, Self.isOffered, download == nil else { return }
        let missing = all.needed(for: language).filter { !SpokenLanguageFiles.isThere($0) }
        let total = Double(missing.reduce(0) { $0 + $1.download })
        state = .downloading(0)
        download = Task { [weak self] in
            do {
                var done = 0.0
                for file in missing {
                    let before = done
                    let packed = try await Self.download(all.source.appendingPathComponent(file.name + ".gz")) { part in
                        Task { @MainActor in
                            guard let self, self.picked == language, case .downloading = self.state else { return }
                            self.state = .downloading(min(1, (before + Double(part)) / total))
                        }
                    }
                    defer { try? FileManager.default.removeItem(at: packed) }
                    try Task.checkCancellation()
                    try await Task.detached(priority: .userInitiated) { try SpokenLanguageFiles.unpack(packed, as: file) }.value
                    done += Double(file.download)
                }
                guard !Task.isCancelled, let self else { return }
                self.download = nil
                self.finish(language)
            } catch {
                guard !Task.isCancelled, let self else { return }
                self.download = nil
                self.state = .failed
                AppState.shared.appendLog("The speech file for \(language.name) could not be downloaded: \(error.localizedDescription)")
            }
        }
    }

    private nonisolated static func download(_ url: URL, progress: @escaping @Sendable (Int64) -> Void) async throws -> URL {
        let watcher = Watcher(progress)
        let (file, answer) = try await URLSession.shared.download(from: url, delegate: watcher)
        let kept = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.moveItem(at: file, to: kept)
        guard (answer as? HTTPURLResponse)?.statusCode == 200 else {
            try? FileManager.default.removeItem(at: kept)
            throw URLError(.badServerResponse)
        }
        return kept
    }

    /// Reads how much of a download is here.
    private final class Watcher: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
        private let progress: @Sendable (Int64) -> Void
        private var watching: NSKeyValueObservation?
        private let shown = OSAllocatedUnfairLock<Int64>(initialState: 0)

        init(_ progress: @escaping @Sendable (Int64) -> Void) { self.progress = progress }

        func urlSession(_ session: URLSession, didCreateTask task: URLSessionTask) {
            watching = task.observe(\.countOfBytesReceived) { [progress, shown] task, _ in
                let part = task.countOfBytesReceived
                // Twice per megabyte is enough to see it move.
                let isNews = shown.withLock { last in
                    guard part - last >= 500_000 else { return false }
                    last = part
                    return true
                }
                if isNews { progress(part) }
            }
        }
    }
}

/// The recognizer itself (third_party/tinyasr), a library in the app's Frameworks folder. Nil when it isn't there.
struct TinyLibrary: Sendable {
    typealias Load = @convention(c) (UnsafePointer<CChar>, UnsafePointer<CChar>, UnsafeMutablePointer<CChar>?, Int) -> OpaquePointer?
    typealias SetThreads = @convention(c) (OpaquePointer?, UInt32) -> Void
    typealias Free = @convention(c) (OpaquePointer?) -> Void
    typealias NewFile = @convention(c) (OpaquePointer?, UnsafePointer<CChar>, UInt32, UnsafeMutablePointer<CChar>?, Int) -> OpaquePointer?
    typealias Push = @convention(c) (OpaquePointer?, UnsafePointer<Float>, Int) -> Void
    typealias Finish = @convention(c) (OpaquePointer?) -> Void
    typealias Next = @convention(c) (OpaquePointer?) -> UnsafePointer<CChar>?

    let load: Load
    let setThreads: SetThreads
    let free: Free
    let newFile: NewFile
    let push: Push
    let finish: Finish
    let next: Next
    let freeFile: Free

    static let shared: TinyLibrary? = {
        var places = [Bundle.main.privateFrameworksURL?.appendingPathComponent("libtinyasr.dylib")].compactMap { $0 }
        #if DEBUG
        places.append(VoiceLexicon.repoSharedDirectory.deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("third_party/tinyasr/target/release/libtinyasr.dylib"))
        #endif
        return places.lazy.compactMap(TinyLibrary.init).first
    }()

    init?(at place: URL) {
        guard FileManager.default.fileExists(atPath: place.path), let handle = dlopen(place.path, RTLD_NOW | RTLD_LOCAL) else { return nil }
        func function<F>(_ name: String, _ type: F.Type) -> F? { dlsym(handle, "tinyasr_" + name).map { unsafeBitCast($0, to: type) } }
        guard let load = function("load_file", Load.self), let setThreads = function("set_threads", SetThreads.self),
              let free = function("free", Free.self), let newFile = function("file_new", NewFile.self),
              let push = function("file_push", Push.self), let finish = function("file_finish", Finish.self),
              let next = function("file_next", Next.self), let freeFile = function("file_free", Free.self) else { return nil }
        (self.load, self.setThreads, self.free, self.newFile) = (load, setThreads, free, newFile)
        (self.push, self.finish, self.next, self.freeFile) = (push, finish, next, freeFile)
    }
}

/// Turns what was said into words in the picked language, on this Mac.
final class TinySpeech: @unchecked Sendable {
    static let shared = TinySpeech()
    /// The label in the activity log.
    static let label = "TinyASR"
    /// It is loaded in about a tenth of a second, so it needn't stay in memory for long.
    private static let keptLoaded = 60.0

    /// One thing at a time: everything below is only touched here.
    private let line = DispatchQueue(label: "com.kenveroworks.benson.tinyspeech", qos: .userInitiated)
    private var loaded: (file: String, models: OpaquePointer)?
    private var uses = 0

    struct Word: Decodable, Equatable {
        let text: String
        /// It belongs to the word before it, without a space.
        var join: Bool?
    }

    static func sentence(_ words: [Word]) -> String {
        words.reduce(into: "") { text, word in text += (text.isEmpty || word.join == true ? "" : " ") + word.text }
            .trimmingCharacters(in: .whitespacesAndNewlines)
    }

    func warmUp(_ language: SpokenLanguages.Language) {
        line.async { [self] in
            _ = models(for: language)
            letGoLater()
        }
    }

    func letGo() {
        line.async { [self] in unload() }
    }

    /// 16 kHz mono samples. `.unavailable` when the file isn't there or can't be read.
    func transcribe(_ samples: [Float], in language: SpokenLanguages.Language) async -> TranscriptionOutcome {
        await withCheckedContinuation { answer in
            line.async { [self] in
                let start = Date()
                let heard = words(in: samples, language)
                letGoLater()
                let ms = Int(Date().timeIntervalSince(start) * 1_000)
                answer.resume(returning: heard.map { $0.isEmpty ? .emptySilence(latencyMs: ms) : .text($0, latencyMs: ms) } ?? .unavailable)
            }
        }
    }

    func transcribe(pcm16k: [Int16], in language: SpokenLanguages.Language) async -> TranscriptionOutcome {
        await transcribe(pcm16k.map { Float($0) / 32_768 }, in: language)
    }

    private func words(in samples: [Float], _ language: SpokenLanguages.Language) -> String? {
        guard let library = TinyLibrary.shared, let models = models(for: language),
              let file = library.newFile(models, language.code, 0, nil, 0) else { return nil }
        defer { library.freeFile(file) }
        // Half a second of quiet on both sides: a command is often cut right at its first and last word.
        let quiet = [Float](repeating: 0, count: 8_000)
        for part in [quiet, samples, quiet] { library.push(file, part, part.count) }
        library.finish(file)
        var all: [Word] = []
        while let found = library.next(file) {
            all += (try? JSONDecoder().decode([Word].self, from: Data(String(cString: found).utf8))) ?? []
        }
        return Self.sentence(all)
    }

    private func models(for language: SpokenLanguages.Language) -> OpaquePointer? {
        if let loaded, loaded.file == language.file { return loaded.models }
        unload()
        guard let library = TinyLibrary.shared, let all = SpokenLanguages.all, let file = all.file(of: language) else { return nil }
        let folder = SpokenLanguageFiles.folder
        guard let models = library.load(folder.appendingPathComponent(file.name).path, folder.appendingPathComponent(all.detector.name).path, nil, 0) else {
            return nil
        }
        library.setThreads(models, UInt32(max(1, min(4, ProcessInfo.processInfo.activeProcessorCount / 2))))
        loaded = (language.file, models)
        return models
    }

    private func letGoLater() {
        uses += 1
        line.asyncAfter(deadline: .now() + Self.keptLoaded) { [self, uses] in
            if uses == self.uses { unload() }
        }
    }

    private func unload() {
        if let loaded { TinyLibrary.shared?.free(loaded.models) }
        loaded = nil
    }
}
