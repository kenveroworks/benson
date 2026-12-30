import SwiftUI
import AppKit

/// The models Benson downloads to this Mac, with their size on disk and a download or delete button: the voice
/// pack (speech recognition and speech detection, one row), Voice ID echo cancellation and image generation. Earlybird and smart
/// turn detection are built in.
struct LocalModelsSettingsPage: View {
    @ObservedObject var appState: AppState

    private let image = LocalImageModel.klein4B
    private let memoryGB = LocalImageDisk.physicalMemoryGB()
    @AppStorage(ImageSettings.modelKey) private var imageModel = ""
    @AppStorage(ImageSettings.localPrecisionKey) private var imagePrecision = "int8"
    @State private var imageSize: Int64 = 0
    /// Whether Benson downloaded the weights itself — the Delete button's precondition. A model
    /// that only sits in the user's Hugging Face cache is used in place and never deleted here.
    @State private var imageOwnedByBenson = false
    @State private var sizes: [LocalModelKind: Int64] = [:]
    @State private var pendingDelete: PendingDelete?
    @State private var refreshToken = 0

    /// What the delete confirmation is for.
    private enum PendingDelete: Identifiable, Equatable {
        case voicePack
        case image
        case model(LocalModelKind)

        var id: String {
            switch self {
            case .image: return LocalImageModel.klein4B.id
            case .voicePack: return "voicePack"
            case .model(let kind): return kind.rawValue
            }
        }

        var name: String {
            switch self {
            case .image: return LocalImageModel.klein4B.name
            case .voicePack: return "the voice pack"
            case .model(let kind): return kind.name
            }
        }
    }

    private let plan = SpeechLanguagePlan.current

    var body: some View {
        SettingsForm(page: .localModels) {
            Section {
                voicePackRow
                modelRow(.voiceID)
                modelRow(.echoCancellation)
            } header: {
                Text("On this Mac")
            }
            Section {
                imageRow
                cacheFolderRow
                Picker("Quality", selection: precisionSelection) {
                    ForEach(availablePrecisions, id: \.self) { precision in
                        Text(precision == "bf16" ? "Full precision" : precision.capitalized).tag(precision)
                    }
                }
            } header: {
                Text("Images")
            } footer: {
                Text("Downloaded models use \(LocalModelDisk.formatted(totalDownloaded)). They run offline and cost nothing to use.")
                    .foregroundStyle(.secondary)
            }
        }
        .task(id: sizeKey) {
            await refreshSizes()
        }
        .confirmationDialog(
            pendingDelete.map { "Delete \($0.name)?" } ?? "",
            isPresented: Binding(get: { pendingDelete != nil }, set: { if !$0 { pendingDelete = nil } }),
            presenting: pendingDelete
        ) { item in
            Button("Delete", role: .destructive) { delete(item) }
            Button("Cancel", role: .cancel) { pendingDelete = nil }
        } message: { item in
            Text("This frees \(LocalModelDisk.formatted(size(of: item))). You can download it again at any time.")
        }
    }

    // MARK: - Voice pack

    private static let voicePackKinds: [LocalModelKind] = [.parakeetV2, .parakeetUltra, .silero]

    private var voicePackSize: Int64 {
        Self.voicePackKinds.reduce(0) { $0 + (sizes[$1] ?? 0) }
    }

    /// The parts the speech language needs: speech detection always, Parakeet unless Apple's speech
    /// recognition transcribes the language.
    private var voicePackInstalled: Bool {
        appState.isSileroVADInstalled && (!plan.usesVoicePack || appState.isParakeetInstalled)
    }

    private var voicePackDownloading: Bool {
        appState.isParakeetDownloading || appState.isSileroVADDownloading
    }

    private var voicePackPurpose: String {
        plan.usesVoicePack
            ? "\(appState.parakeetModelChoice.shortName) speech recognition and Silero speech detection."
            : "Silero speech detection. Commands in \(plan.languageName) use Apple's speech recognition."
    }

    private var voicePackStatus: String {
        if voicePackDownloading {
            if let progress = appState.parakeetDownloadFraction, appState.isParakeetDownloading {
                return "Downloading, \(Int((progress * 100).rounded()))%…"
            }
            return "Downloading…"
        }
        if voicePackInstalled {
            return voicePackSize > 0 ? "On this Mac, \(LocalModelDisk.formatted(voicePackSize))." : "On this Mac."
        }
        return plan.usesVoicePack ? "Not downloaded (about 630 MB)." : "Not downloaded (about 2 MB)."
    }

    private var voicePackRow: some View {
        VStack(alignment: .leading, spacing: 6) {
            LabeledContent {
                HStack(spacing: 8) {
                    if voicePackInstalled && !voicePackDownloading {
                        SettingsStatusBadge(text: "In use", tint: .green)
                    }
                    if voicePackDownloading {
                        if appState.parakeetDownloadFraction == nil || !appState.isParakeetDownloading {
                            ProgressView().controlSize(.small)
                                .accessibilityLabel("Downloading the voice pack")
                        }
                    } else if voicePackInstalled || voicePackSize > 0 {
                        if !voicePackInstalled {
                            Button("Download", action: downloadVoicePack)
                                .accessibilityLabel("Download the voice pack")
                        }
                        Button("Delete…", role: .destructive) {
                            pendingDelete = .voicePack
                        }
                        .accessibilityLabel("Delete the voice pack")
                    } else {
                        Button("Download", action: downloadVoicePack)
                            .accessibilityLabel("Download the voice pack")
                    }
                }
            } label: {
                HStack(spacing: 10) {
                    SettingsRowIcon(symbol: "waveform", tint: voicePackInstalled ? .accentColor : .secondary)
                    SettingLabel(title: "Voice pack", detail: "\(voicePackPurpose) \(voicePackStatus)")
                }
            }
            if appState.isParakeetDownloading, let progress = appState.parakeetDownloadFraction {
                ProgressView(value: progress)
                    .controlSize(.small)
                    .accessibilityLabel("Voice pack download")
            }
            if !appState.isParakeetInstalled, plan.usesVoicePack, !appState.parakeetStatusNote.isEmpty, !appState.isParakeetDownloading {
                SettingsNote(text: appState.parakeetStatusNote, systemImage: "exclamationmark.triangle.fill", tint: .orange)
            }
        }
        .settingAnchor(SettingsIndex.localVoicePack)
    }

    private func downloadVoicePack() {
        if !appState.isSileroVADInstalled && !appState.isSileroVADDownloading {
            SileroVADController.shared.downloadAndLoad()
        }
        if plan.usesVoicePack && !appState.isParakeetInstalled && !appState.isParakeetDownloading {
            ParakeetLocalSTT.shared.downloadModel()
        }
    }

    // MARK: - Voice ID and echo cancellation

    private struct RowState {
        var installed: Bool
        var downloading: Bool
        var unsupportedNote: String?
        var inUse: Bool
    }

    private func state(for kind: LocalModelKind) -> RowState {
        switch kind {
        case .voiceID:
            return RowState(
                installed: appState.isSpeakerModelInstalled,
                downloading: appState.isSpeakerDownloading,
                unsupportedNote: SpeakerVerifierController.isSupportedOnThisOS ? nil : "Needs macOS 15 or later.",
                inUse: appState.useSpeakerVerification
            )
        case .echoCancellation:
            return RowState(
                installed: appState.isEnhancerModelInstalled,
                downloading: appState.isEnhancerDownloading,
                unsupportedNote: SystemAudioLoopback.isSupported ? nil : "Needs macOS 14.2 or later.",
                inUse: appState.useSpeechEnhancement
            )
        case .parakeetV2, .parakeetUltra, .silero:
            // Shown together as the voice pack row.
            return RowState(installed: false, downloading: false, unsupportedNote: nil, inUse: false)
        }
    }

    private func statusLine(_ kind: LocalModelKind, _ row: RowState) -> String {
        if let unsupported = row.unsupportedNote { return unsupported }
        if row.downloading { return "Downloading…" }
        if row.installed {
            let size = sizes[kind] ?? 0
            return size > 0 ? "On this Mac, \(LocalModelDisk.formatted(size))." : "On this Mac."
        }
        return "Not downloaded (\(kind.approximateDownload)). Its switch on the Voice page downloads it."
    }

    private func modelRow(_ kind: LocalModelKind) -> some View {
        let row = state(for: kind)
        return LabeledContent {
            HStack(spacing: 8) {
                if row.inUse && row.installed && !row.downloading {
                    SettingsStatusBadge(text: "In use", tint: .green)
                }
                if row.unsupportedNote == nil {
                    if row.downloading {
                        ProgressView().controlSize(.small)
                            .accessibilityLabel("Downloading \(kind.name)")
                    } else if row.installed {
                        Button("Delete…", role: .destructive) {
                            pendingDelete = .model(kind)
                        }
                        .accessibilityLabel("Delete \(kind.name)")
                    }
                }
            }
        } label: {
            HStack(spacing: 10) {
                SettingsRowIcon(symbol: kind.symbol, tint: row.installed ? .accentColor : .secondary)
                SettingLabel(
                    title: kind.name,
                    detail: "\(kind.purpose) \(statusLine(kind, row))",
                    detailTint: row.unsupportedNote != nil ? .orange : nil
                )
            }
        }
        .settingAnchor(kind.searchEntry)
    }

    // MARK: - Images

    /// The precision tiers this Mac's memory unlocks: int4 from 16 GB, int8 and bf16 from 24 GB.
    private var availablePrecisions: [String] {
        var precisions = ["int4"]
        if memoryGB >= image.int8RAMGB { precisions.append("int8") }
        if memoryGB >= image.fullPrecisionRAMGB { precisions.append("bf16") }
        return precisions
    }

    /// The picker's selection: the saved preference, or the best tier on offer when that
    /// preference belongs to a richer Mac — the engine clamps the same way.
    private var precisionSelection: Binding<String> {
        Binding(
            get: { availablePrecisions.contains(imagePrecision) ? imagePrecision : availablePrecisions[0] },
            set: { imagePrecision = $0 })
    }

    /// The at-rest disk warning: the volume holding Benson's download folder must keep
    /// `downloadHeadroomGB` free after the download finishes (spec §5.4). The click-time check in
    /// `downloadModelIfNeeded` stays authoritative — free space changes under everyone.
    private var diskRoomNote: String? {
        guard memoryGB >= image.minimumRAMGB, !appState.isLocalImageInstalled else { return nil }
        guard let free = LocalImageDisk.freeBytes(onVolumeOf: LocalImageDisk.cacheDirectory(for: image)) else { return nil }
        return LocalImageDisk.downloadRoomNote(freeBytes: free, for: image)
    }

    private var imageStatus: String {
        if appState.isLocalImageDownloading {
            guard let fraction = appState.localImageDownloadFraction else { return "Downloading…" }
            return "Downloading, \(Int((fraction * 100).rounded()))%…"
        }
        if appState.isLocalImageInstalled {
            if imageOwnedByBenson {
                return imageSize > 0 ? "On this Mac, \(LocalModelDisk.formatted(imageSize))." : "On this Mac."
            }
            // Used in place from the user's Hugging Face cache — Benson copied nothing, so it
            // shows no size and offers no Delete (spec §5.3, as amended).
            return "On this Mac, in your Hugging Face cache."
        }
        return "Not downloaded (\(image.approximateDownload))."
    }

    private var imageRow: some View {
        let installed = appState.isLocalImageInstalled
        let supported = memoryGB >= image.minimumRAMGB
        return VStack(alignment: .leading, spacing: 6) {
            LabeledContent {
                HStack(spacing: 8) {
                    if appState.isLocalImageDownloading {
                        if appState.localImageDownloadFraction == nil {
                            ProgressView().controlSize(.small)
                                .accessibilityLabel("Downloading \(image.name)")
                        }
                    } else {
                        if imageModel == "local/\(image.id)" && LocalImageEngine.isModelReady() {
                            SettingsStatusBadge(text: "In use", tint: .green)
                        }
                        if !installed && supported {
                            Button("Download") {
                                Task { await LocalImageEngine.shared.downloadModelIfNeeded() }
                            }
                            .accessibilityLabel("Download \(image.name)")
                        }
                        if appState.isLocalImageLoadedInRAM {
                            Button("Unload") { LocalImageEngine.shared.unload() }
                                .accessibilityLabel("Unload \(image.name)")
                        }
                        if imageOwnedByBenson {
                            Button("Delete…", role: .destructive) { pendingDelete = .image }
                                .accessibilityLabel("Delete \(image.name)")
                        }
                    }
                }
            } label: {
                HStack(spacing: 10) {
                    SettingsRowIcon(symbol: image.symbol, tint: installed ? .accentColor : .secondary)
                    SettingLabel(title: image.name, detail: "\(image.purpose) \(image.licenseNote). \(imageStatus)")
                }
            }
            if appState.isLocalImageDownloading, let fraction = appState.localImageDownloadFraction {
                ProgressView(value: fraction).controlSize(.small)
                    .accessibilityLabel("Downloading \(image.name)")
            }
            if !supported {
                SettingsNote(text: "Needs a \(image.minimumRAMGB) GB Mac.", systemImage: "exclamationmark.triangle.fill", tint: .orange)
            } else if !installed && !appState.isLocalImageDownloading && !appState.localImageStatusNote.isEmpty {
                SettingsNote(text: appState.localImageStatusNote, systemImage: "exclamationmark.triangle.fill", tint: .orange)
            } else if !installed && !appState.isLocalImageDownloading, let room = diskRoomNote {
                SettingsNote(text: room, systemImage: "exclamationmark.triangle.fill", tint: .orange)
            }
        }
        .settingAnchor(SettingsIndex.localImageModel)
    }

    // MARK: - Hugging Face cache folder

    /// Where Benson looks for weights the user already has (spec §5.3): the folder chosen here
    /// first, then HF_HUB_CACHE/HF_HOME, then `~/.cache/huggingface/hub`. A GUI-launched app never
    /// inherits the shell's HF_HOME, so a cache on another drive has to be chosen here to be seen.
    private var cacheFolderRow: some View {
        let saved = ImageSettings.huggingFaceCacheFolder()
        let root = LocalImageDisk.huggingFaceCacheRoot(cacheFolder: saved)
        let found = LocalImageDisk.huggingFaceSnapshot(for: image, cacheFolder: saved) != nil
        let detail: String
        if found {
            detail = "Looking in \(root.path). \(image.name) is there — used in place, nothing is copied."
        } else if saved == nil {
            detail = "Looking in \(root.path) for weights you already have. None found — they are used in place when there."
        } else {
            detail = "Looking in \(root.path). No \(image.name) in that folder."
        }
        return LabeledContent {
            HStack(spacing: 8) {
                Button("Choose folder…") { chooseCacheFolder() }
                    .accessibilityLabel("Choose the Hugging Face cache folder")
                if saved != nil {
                    Button("Use default") { clearCacheFolder() }
                        .accessibilityLabel("Use the default Hugging Face cache location")
                }
            }
        } label: {
            SettingLabel(title: "Hugging Face cache", detail: detail)
        }
        .settingAnchor(SettingsIndex.localImageCacheFolder)
    }

    private func chooseCacheFolder() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = false
        panel.prompt = "Choose"
        panel.message = "Choose the folder that holds your Hugging Face cache — the one with models--… folders inside."
        guard panel.runModal() == .OK, let url = panel.url else { return }
        UserDefaults.standard.set(url.path, forKey: ImageSettings.huggingFaceCacheFolderKey)
        applyCacheFolderChange()
    }

    private func clearCacheFolder() {
        UserDefaults.standard.removeObject(forKey: ImageSettings.huggingFaceCacheFolderKey)
        applyCacheFolderChange()
    }

    /// The model may have just appeared (or gone) under the folder that changed: the row, the
    /// picker and the engine all ask the disk, so mirror the new truth into the state they read.
    private func applyCacheFolderChange() {
        appState.isLocalImageInstalled = LocalImageEngine.isModelAvailable()
        appState.localImageStatusNote = ""
        refreshToken &+= 1
    }

    // MARK: - Delete

    private func size(of item: PendingDelete) -> Int64 {
        switch item {
        case .image: return imageSize
        case .voicePack: return voicePackSize
        case .model(let kind): return sizes[kind] ?? 0
        }
    }

    private func delete(_ item: PendingDelete) {
        pendingDelete = nil
        switch item {
        case .image:
            LocalImageEngine.shared.removeCachedModel()
        case .voicePack:
            for choice in ParakeetModelChoice.allCases where ParakeetLocalSTT.isModelDownloaded(choice) {
                ParakeetLocalSTT.shared.removeModel(choice)
            }
            SileroVADController.shared.removeCachedModel()
        case .model(.voiceID):
            SpeakerVerifierController.shared.removeCachedModel()
        case .model(.echoCancellation):
            SpeechEnhancerController.shared.removeCachedModel()
        case .model:
            break
        }
        Task { @MainActor in
            // Deletion and the state updates it triggers finish on the next turns of the run loop.
            try? await Task.sleep(nanoseconds: 400_000_000)
            refreshToken &+= 1
        }
    }

    // MARK: - Sizes

    /// Changes whenever a model may have appeared or disappeared on disk.
    private var sizeKey: String {
        [
            appState.isLocalImageInstalled, appState.isLocalImageDownloading,
            appState.isParakeetInstalled, appState.isParakeetDownloading,
            appState.isSileroVADInstalled, appState.isSileroVADDownloading,
            appState.isSpeakerModelInstalled, appState.isEnhancerModelInstalled
        ].map { $0 ? "1" : "0" }.joined() + "\(appState.parakeetModelChoice.rawValue)-\(refreshToken)"
    }

    private var totalDownloaded: Int64 {
        sizes.values.reduce(imageSize, +)
    }

    private func refreshSizes() async {
        let locations = LocalModelKind.allCases.map { ($0, $0.location) }
        let imageLocation = image.location
        let measured = await Task.detached(priority: .utility) {
            var result: [LocalModelKind: Int64] = [:]
            for (kind, url) in locations {
                result[kind] = LocalModelDisk.sizeOnDisk(at: url)
            }
            return (result, LocalModelDisk.sizeOnDisk(at: imageLocation), LocalImageEngine.isModelDownloaded())
        }.value
        guard !Task.isCancelled else { return }
        (sizes, imageSize, imageOwnedByBenson) = measured
    }
}
