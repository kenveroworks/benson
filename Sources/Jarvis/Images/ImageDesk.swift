import AppKit
import ImageIO

/// How long images stay on the Mac, which AI makes them, and how well.
enum ImageSettings {
    static let modelKey = "jarvis.imageModel"
    static let qualityKey = "jarvis.imageQuality"
    static let localPrecisionKey = "jarvis.localImagePrecision"
    static let keptKey = "jarvis.imagesKeptMinutes"
    /// The Hugging Face cache folder the user chose in Settings > On this Mac, or nil for the
    /// environment/default. A GUI-launched app never inherits the shell's HF_HOME, so a cache on
    /// another drive would otherwise be invisible (spec §5.3, as amended 2026-12-30).
    static let huggingFaceCacheFolderKey = "jarvis.huggingFaceCacheFolder"
    /// When this Mac cannot make an image, a cloud model can instead — the words and the image go
    /// to that provider, announced on the card every time (spec §5.10). Default on.
    static let cloudFailoverKey = "jarvis.imageCloudFailover"
    /// Four hours: long enough to come back to one, and nothing piles up.
    static let keptDefault = 240
    /// 0 keeps them until the user deletes them.
    static let kept: [(minutes: Int, name: String)] = [(5, "5 minutes"), (240, "4 hours"), (1_440, "1 day"), (0, "Until you delete them")]

    static func quality(_ defaults: UserDefaults = .standard) -> ImageQuality { defaults.string(forKey: qualityKey).flatMap(ImageQuality.init) ?? .automatic }

    /// "int4" (the 16 GB Macs tier), "int8" (the default; 24 GB+ Macs) or "bf16" (full precision;
    /// offered on 24 GB+ Macs). Anything else becomes "int8"; the engine clamps to what the Mac's
    /// memory offers (docs/DESIGN-local-images.md §5.4).
    static func localPrecision(_ defaults: UserDefaults = .standard) -> String {
        let saved = defaults.string(forKey: localPrecisionKey)
        return ["int4", "int8", "bf16"].contains(saved) ? saved! : "int8"
    }

    /// The folder the user chose, or nil — an empty string means "no choice made".
    static func huggingFaceCacheFolder(_ defaults: UserDefaults = .standard) -> String? {
        let saved = defaults.string(forKey: huggingFaceCacheFolderKey)
        return saved.flatMap { $0.isEmpty ? nil : $0 }
    }

    /// Whether a local failure may fall over to a cloud model. Default on (decision 2026-12-30).
    static func cloudFailover(_ defaults: UserDefaults = .standard) -> Bool {
        defaults.object(forKey: cloudFailoverKey) as? Bool ?? true
    }

    static func keptMinutes(_ defaults: UserDefaults = .standard) -> Int { defaults.object(forKey: keptKey) as? Int ?? keptDefault }

    /// What stands under an image that isn't saved.
    static func note(keptMinutes minutes: Int) -> String {
        guard let kept = kept.first(where: { $0.minutes == minutes }), minutes > 0 else { return "Kept until you delete it" }
        return "Deleted in \(kept.name) unless you save it"
    }
}

/// The images Benson makes. One shows at a time: small under the bar, large, or over the whole screen.
@MainActor
final class ImageDesk: ObservableObject {
    static let shared = ImageDesk()

    enum Form: Int { case small, large, full }

    struct Shown: Identifiable, Equatable {
        let id: UUID
        /// What it shows, in the words it was asked for.
        let asked: String
        let file: URL
        let image: NSImage
        /// The model that made it, and what that one wants to get back when it is changed.
        let maker: String
        let memory: Data?
        var savedAs: URL?

        static func == (a: Shown, b: Shown) -> Bool { a.id == b.id && a.savedAs == b.savedAs }
    }

    /// One image that was asked for.
    struct Order: Identifiable {
        let id = UUID()
        let words: String
        /// About the one before it, and not a new one.
        let isChange: Bool
        /// It starts from the wallpaper they have now, and the words only say what should be different.
        var isFromWallpaper = false
    }

    /// What the desk needs from outside, so that tests can stand in for it.
    struct Means {
        var model: @MainActor () -> ImageModel? = {
            let state = AppState.shared
            return ImageModels.inUse(
                picked: UserDefaults.standard.string(forKey: ImageSettings.modelKey), prefersOpenAI: state.providerChoice == .openAI,
                hasOpenRouterKey: state.hasOpenRouterKey, hasOpenAIKey: state.hasOpenAIKey,
                hasLocalImage: LocalImageEngine.isModelReady()
            )
        }
        var send: @MainActor (_ prompt: String, _ before: ImageRequest.Picture?, _ model: ImageModel) async throws -> ImageRequest.Picture = { prompt, before, model in
            // Local models run in-process on this Mac: no key, no spending guard, no redaction —
            // nothing leaves the Mac (docs/DESIGN-local-images.md §5.6).
            if model.provider == .local {
                return try await LocalImageSend.send(prompt: prompt, before: before, model: model)
            }
            let state = AppState.shared
            guard let key = KeychainStore.load(model.provider == .openRouter ? .openRouter : .openAI), !key.isEmpty else { throw ImageRequest.Problem.noKey }
            guard !SpendingGuard.isOverDailyLimit(todaySpendUSD: state.todaySpendUSD, dailyLimitUSD: state.spendLimitTodayUSD) else { throw ImageRequest.Problem.dailyLimit }
            let clock = ContinuousClock.now
            let reply = try await ImageRequest(model: model, key: key, prompt: state.enablePrivacyShield ? PrivacyRedactor.redactText(prompt) : prompt, before: before, quality: ImageSettings.quality()).send()
            state.recordUsage(
                inputTokens: reply.usage.inputTokens, cachedReadTokens: 0, outputTokens: reply.usage.outputTokens,
                estimatedUSD: reply.usage.estimatedUSD, provider: model.provider.rawValue
            )
            state.appendLog("Image: \(reply.picture.data.count / 1_024) KB from \(model.name) in \(Int((ContinuousClock.now - clock).components.seconds)) s, \(SpendingGuard.formatUSD(reply.usage.estimatedUSD))")
            return reply.picture
        }
        /// When the model that failed cannot finish, the one to retry with — or nil (spec §5.10).
        /// Tests stand in for it; the default reads the machine's truth.
        var failoverTarget: @MainActor (_ failed: ImageModel, _ error: any Error) -> ImageModel? = { failed, error in
            let state = AppState.shared
            return ImageFailover.target(
                for: error, from: failed,
                toggleOn: ImageSettings.cloudFailover(),
                hasOpenRouterKey: state.hasOpenRouterKey, hasOpenAIKey: state.hasOpenAIKey,
                prefersOpenAI: state.providerChoice == .openAI,
                localReady: LocalImageEngine.isModelReady()
            )
        }
        var log: @MainActor (String) -> Void = { AppState.shared.appendLog($0) }
        var keptMinutes: @MainActor () -> Int = { ImageSettings.keptMinutes() }
        var folder = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("Benson/Images", isDirectory: true)
        var downloads = FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask)[0]
        /// The desktop shows the file itself, so what became the wallpaper must not go with the other images.
        var wallpapers = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("Benson/Wallpapers", isDirectory: true)
        var wallpaper: @MainActor () async -> ImageRequest.Picture? = { await WallpaperPicture.now() }
        var putOnDesktop: @MainActor (URL) throws -> Void = { file in
            for screen in NSScreen.screens {
                try NSWorkspace.shared.setDesktopImageURL(file, for: screen, options: [.imageScaling: NSImageScaling.scaleProportionallyUpOrDown.rawValue, .allowClipping: true])
            }
        }
        var now: () -> Date = { Date() }
    }

    @Published private(set) var isShowing = false
    @Published private(set) var picture: Shown?
    /// What is being made, the first one first.
    @Published private(set) var making: [Order] = []
    @Published private(set) var problem: String?
    /// While a failover retry runs: what stopped the first maker, and who is next (§5.10).
    @Published private(set) var makingNote: String?
    @Published private(set) var form = Form.small
    /// The ones before this one.
    @Published private(set) var earlier: [Shown] = []

    let means: Means
    private var last: Order?
    /// What is being made becomes the wallpaper when it is ready.
    private var isForDesktop = false
    private var work: [Task<Void, Never>] = []
    private var cleaning: Task<Void, Never>?

    init(means: Means = Means()) { self.means = means }

    var isMaking: Bool { !making.isEmpty }
    /// What the card shows: not the image from before while a new one is made.
    var visible: Shown? { making.contains { !$0.isChange } ? nil : picture }
    var model: ImageModel? { means.model() }
    /// What stands under the image.
    var goneNote: String { picture?.savedAs == nil ? ImageSettings.note(keptMinutes: means.keptMinutes()) : "Saved to Downloads" }

    // MARK: - Making

    /// Has an image made, or the one that shows changed. Asked for several, it makes one after the other.
    func make(_ words: String, isChange: Bool, fromWallpaper: Bool = false) {
        problem = nil
        isShowing = true
        let order = Order(words: words, isChange: isChange && !fromWallpaper, isFromWallpaper: fromWallpaper), before = work.last
        making.append(order)
        work.append(Task {
            await before?.value
            await self.makeNow(order)
        })
    }

    /// Not one that was stopped, also when its answer still comes.
    private func isWanted(_ order: Order) -> Bool { making.contains { $0.id == order.id } }

    private func makeNow(_ order: Order) async {
        guard isWanted(order) else { return }
        last = order
        do {
            guard let model = means.model() else { throw ImageRequest.Problem.noKey }
            let from = order.isChange ? picture : nil
            var words = order.words, start = from.flatMap { Self.request(for: $0, to: model) }
            if order.isFromWallpaper {
                start = await means.wallpaper()
                guard start != nil else { throw ImageRequest.Problem.noWallpaper }
                words = "Change this picture and keep everything else in it as it is: \(words)"
                guard isWanted(order) else { return }
            }
            let made = try await sendWithFailover(order, words: words, start: start, model: model)
            guard isWanted(order) else { return }
            guard let shown = keep(made.picture, asked: order.words, from: from, maker: made.by.id) else { throw ImageRequest.Problem.notKept }
            if let picture { earlier.append(picture) }
            picture = shown
            problem = nil
            makingNote = nil
            making.removeAll { $0.id == order.id }
        } catch {
            guard isWanted(order) else { return }
            problem = ImageRequest.explain(error)
            makingNote = nil
            means.log("Image: \(problem ?? "")")
            // What was to be different in it goes with it.
            let after = making.drop { $0.id != order.id }.dropFirst()
            let gone = Set([order.id] + (order.isChange ? [] : after.prefix { $0.isChange }.map(\.id)))
            making.removeAll { gone.contains($0.id) }
            isForDesktop = false
        }
        if making.isEmpty {
            work = []
            if isForDesktop { makeWallpaper() }
        }
        deleteOld()
    }

    private func dropOrders() {
        work.forEach { $0.cancel() }
        work = []
        making = []
        isForDesktop = false
        makingNote = nil
    }

    /// The send, with one announced failover when the first maker cannot finish (spec §5.10):
    /// local to cloud when this Mac ran out of memory or the weights went missing, cloud to local
    /// for the free, private rescue. One retry per order, never chained; a second failure surfaces
    /// as it is, and both attempts stay in the log. The maker that actually finished comes back
    /// with the picture — the next edit's memory and the attribution follow it.
    private func sendWithFailover(_ order: Order, words: String, start: ImageRequest.Picture?, model: ImageModel) async throws -> (picture: ImageRequest.Picture, by: ImageModel) {
        do {
            return (try await means.send(words, start, model), model)
        } catch {
            // A stop is the user's: never retry around it, and a dropped order is not this one.
            guard isWanted(order), !(error is CancellationError) else { throw error }
            guard let target = means.failoverTarget(model, error) else { throw error }
            let note = ImageFailover.note(for: error, to: target)
            makingNote = note
            means.log("Image: \(note) (\(model.name) → \(target.name))")
            do {
                return (try await means.send(words, start, target), target)
            } catch {
                means.log("Image: the retry with \(target.name) also failed: \(ImageRequest.explain(error))")
                throw error
            }
        }
    }

    /// The image as its maker wants it back. Another model gets only the image.
    private static func request(for shown: Shown, to model: ImageModel) -> ImageRequest.Picture? {
        guard let data = try? Data(contentsOf: shown.file), let kind = ImageRequest.Kind(data) else { return nil }
        return ImageRequest.Picture(data: data, kind: kind, memory: shown.maker == model.id ? shown.memory : nil)
    }

    func change(_ words: String) {
        let words = words.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !words.isEmpty else { return }
        make(words, isChange: picture != nil || isMaking)
    }

    func tryAgain() {
        guard let last, !isMaking else { return }
        make(last.words, isChange: last.isChange, fromWallpaper: last.isFromWallpaper)
    }

    /// Nothing more is made. The card goes when there is no image on it.
    func stop() {
        guard isMaking else { return }
        dropOrders()
        if picture == nil { isShowing = false }
    }

    // MARK: - What the user sees

    func show(_ form: Form) {
        guard picture != nil else { return }
        self.form = form
        isShowing = true
    }

    /// One size smaller, and away after the smallest.
    func shrink() {
        guard let smaller = Form(rawValue: form.rawValue - 1), picture != nil else { return close() }
        form = smaller
    }

    func close() {
        dropOrders()
        isShowing = false
        form = .small
        problem = nil
        deleteOld()
    }

    @discardableResult
    func back() -> Bool {
        guard let before = earlier.popLast() else { return false }
        picture = before
        return true
    }

    /// Into Downloads, under a name one can read.
    @discardableResult
    func save() -> URL? {
        guard let shown = picture else { return nil }
        if let there = shown.savedAs, FileManager.default.fileExists(atPath: there.path) { return there }
        let file = Self.free(shown.file.deletingPathExtension().lastPathComponent, ending: shown.file.pathExtension, in: means.downloads)
        guard (try? FileManager.default.copyItem(at: shown.file, to: file)) != nil else { return nil }
        picture?.savedAs = file
        return file
    }

    enum Wallpaper { case done, whenReady, noImage, refused }

    /// On the desktop of every display. One that is still being made goes there when it is ready.
    @discardableResult
    func makeWallpaper() -> Wallpaper {
        isForDesktop = isMaking
        guard !isMaking else { return .whenReady }
        guard let shown = picture else { return .noImage }
        let files = FileManager.default
        try? files.createDirectory(at: means.wallpapers, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        let file = Self.free(Self.plain(shown.file.deletingPathExtension().lastPathComponent), ending: shown.file.pathExtension, in: means.wallpapers)
        do {
            try files.copyItem(at: shown.file, to: file)
            try means.putOnDesktop(file)
        } catch {
            try? files.removeItem(at: file)
            means.log("Image: not taken as the wallpaper")
            return .refused
        }
        // The desktop of another space can still show one of the last few.
        let others = ((try? files.contentsOfDirectory(at: means.wallpapers, includingPropertiesForKeys: [.contentModificationDateKey])) ?? [])
            .filter { $0.lastPathComponent != file.lastPathComponent }
            .sorted { Self.changed($0) > Self.changed($1) }
        others.dropFirst(9).forEach { try? files.removeItem(at: $0) }
        means.log("Image: it is the wallpaper now")
        return .done
    }

    private static func changed(_ file: URL) -> Date {
        (try? file.resourceValues(forKeys: [.contentModificationDateKey]))?.contentModificationDate ?? .distantPast
    }

    /// For the model, so that it knows what "make the sky pink" is about.
    func note() -> String? {
        guard isShowing else { return nil }
        if let order = making.last { return "IMAGE: the one you were asked for (\"\(order.words.prefix(160))\") is still being made and shows by itself when it is ready. `kind` `wallpaper` makes it their wallpaper then." }
        guard let picture else { return nil }
        return "IMAGE: the user sees the image you made (\"\(picture.asked.prefix(160))\"). What they say about it (how it should be, its size, saving or closing it) is an `image` step with its `kind`; `wallpaper` makes it their wallpaper."
    }

    /// Only while they talk about it, and also while no image shows.
    func wallpaperNote(for said: String) -> String? {
        let low = said.lowercased()
        guard low.contains("wallpaper") || low.contains("desktop"), means.model() != nil else { return nil }
        return "WALLPAPER: for one like the wallpaper they have now, `image` with `path` `wallpaper` starts from the real picture, and its `text` says only what should be different. `kind` `wallpaper` afterwards puts the new one on the desktop, if they asked for that."
    }

    // MARK: - Files

    private func keep(_ made: ImageRequest.Picture, asked: String, from: Shown?, maker: String) -> Shown? {
        guard let image = NSImage(data: made.data), image.isValid else { return nil }
        let files = FileManager.default
        try? files.createDirectory(at: means.folder, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        // A change keeps the name of what was changed: "make the sky pink" says nothing about what it shows.
        let name = from.map { Self.plain($0.file.deletingPathExtension().lastPathComponent) } ?? Self.name(for: asked)
        let file = Self.free(name, ending: made.kind.fileEnding, in: means.folder)
        guard (try? made.data.write(to: file, options: .atomic)) != nil else { return nil }
        try? files.setAttributes([.posixPermissions: 0o600], ofItemAtPath: file.path)
        return Shown(id: UUID(), asked: from.map { "\($0.asked). \(asked)" } ?? asked, file: file, image: image, maker: maker, memory: made.memory)
    }

    /// The first words of what was asked for, as a file name.
    static func name(for asked: String) -> String {
        let clean = String(asked.map { $0.isLetter || $0.isNumber || $0 == "'" || $0 == "-" ? $0 : " " })
        var name = ""
        for word in clean.split(separator: " ") {
            guard name.count + word.count < 48 else { break }
            name += (name.isEmpty ? "" : " ") + word
        }
        return name.isEmpty ? "Image" : name.prefix(1).uppercased() + name.dropFirst()
    }

    /// Without the number that told it from others of that name.
    private static func plain(_ name: String) -> String {
        guard let space = name.lastIndex(of: " "), Int(name[name.index(after: space)...]) != nil else { return name }
        return String(name[..<space])
    }

    private static func free(_ name: String, ending: String, in folder: URL) -> URL {
        var file = folder.appendingPathComponent("\(name).\(ending)"), number = 2
        while FileManager.default.fileExists(atPath: file.path) {
            file = folder.appendingPathComponent("\(name) \(number).\(ending)")
            number += 1
        }
        return file
    }

    /// Deletes the ones whose time is up, but none that the user is looking at, and comes back when the next one is due.
    func deleteOld() {
        cleaning?.cancel()
        let minutes = means.keptMinutes()
        guard minutes > 0 else { return }
        let files = FileManager.default, life = Double(minutes) * 60, now = means.now()
        var next: Date?
        for file in (try? files.contentsOfDirectory(at: means.folder, includingPropertiesForKeys: [.contentModificationDateKey])) ?? [] {
            guard let made = (try? file.resourceValues(forKeys: [.contentModificationDateKey]))?.contentModificationDate else { continue }
            let due = made.addingTimeInterval(life)
            if due > now {
                next = min(next ?? due, due)
            } else if !(isShowing && picture?.file.lastPathComponent == file.lastPathComponent) {
                try? files.removeItem(at: file)
                earlier.removeAll { $0.file.lastPathComponent == file.lastPathComponent }
                if picture?.file.lastPathComponent == file.lastPathComponent { picture = nil }
            }
        }
        guard let next else { return }
        cleaning = Task { [weak self] in
            try? await Task.sleep(for: .seconds(max(1, next.timeIntervalSince(now) + 1)))
            guard !Task.isCancelled else { return }
            self?.deleteOld()
        }
    }
}
