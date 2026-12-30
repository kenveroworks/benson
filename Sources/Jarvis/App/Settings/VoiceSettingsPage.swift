import SwiftUI

/// Wake phrase, speech recognition, spoken replies, microphone and Voice ID. Echo cancellation and the
/// Mac audio buffer are under Show advanced. The speech engine, the voice pack model and the listening
/// rules pick themselves (see `SpeechLanguagePlan` and `AutomaticBehaviour.swift`).
struct VoiceSettingsPage: View {
    @ObservedObject var appState: AppState
    @ObservedObject private var paradee = ParadeeVoiceSpeaker.shared
    @EnvironmentObject private var navigator: SettingsNavigator

    private enum Field: Hashable {
        case wakeWord
    }

    @FocusState private var focusedField: Field?
    @State private var showCustomWakeField = false
    @State private var customWakeWordDraft = ""
    @State private var inputDevices: [AudioInputDeviceInfo] = []
    @State private var voiceIDSetup: VoiceIDSetup?

    private let plan = SpeechLanguagePlan.current

    var body: some View {
        SettingsForm(page: .voice) {
            wakePhraseSection
            voiceIDSection
            speechSection
            repliesSection
            microphoneSection

            SettingsAdvancedToggle(page: .voice)
            if navigator.isAdvancedExpanded(.voice) {
                advancedAudioSection
            }
        }
        .onAppear {
            inputDevices = AudioInputDevices.availableInputs()
        }
        .sheet(item: $voiceIDSetup) { setup in
            VoiceIDSetupView(setup: setup) { voiceIDSetup = nil }
                .onAppear { setup.record() }
        }
    }

    // MARK: - Wake phrase

    private var wakePhraseBinding: Binding<WakePhraseChoice> {
        Binding(
            get: {
                if showCustomWakeField { return .custom }
                return WakePhraseChoice.from(wakeWord: appState.wakeWord)
            },
            set: { choice in
                switch choice {
                case .preset(let phrase):
                    showCustomWakeField = false
                    appState.wakeWord = phrase
                case .custom:
                    // Keep the current phrase until a custom name is typed, so Benson is never left
                    // with an empty wake word.
                    customWakeWordDraft = WakePhraseChoice.from(wakeWord: appState.wakeWord) == .custom ? appState.wakeWord : ""
                    showCustomWakeField = true
                }
            }
        )
    }

    private var wakePhraseSection: some View {
        let presets = VoiceLexicon.active.wake.selectablePhrases
        let isCustom = showCustomWakeField || WakePhraseChoice.from(wakeWord: appState.wakeWord) == .custom
        return Section("Wake phrase") {
            Picker(selection: wakePhraseBinding) {
                ForEach(presets, id: \.self) { preset in
                    Text(WakePhraseChoice.displayName(forPreset: preset)).tag(WakePhraseChoice.preset(preset))
                }
                Text("Custom…").tag(WakePhraseChoice.custom)
            } label: {
                SettingLabel(title: "Wake phrase", detail: "\u{201C}Hey Benson\u{201D} is harder to trigger by accident than the name alone.")
            }
            .accessibilityLabel("Wake phrase")
            .settingAnchor(SettingsIndex.wakePhrase)

            if isCustom {
                SettingsRow(title: "Custom name", detail: "Pick a name of two or more syllables that you do not say often.") {
                    TextField("Custom wake name", text: $customWakeWordDraft, prompt: Text("for example: Athena"))
                        .textFieldStyle(.roundedBorder)
                        .labelsHidden()
                        .multilineTextAlignment(.leading)
                        .frame(width: 180)
                        .focused($focusedField, equals: .wakeWord)
                        .accessibilityLabel("Custom wake name")
                        .onChange(of: customWakeWordDraft) { _, draft in
                            let trimmed = draft.trimmingCharacters(in: .whitespacesAndNewlines)
                            if !trimmed.isEmpty {
                                appState.wakeWord = trimmed
                            }
                        }
                        .onAppear {
                            if customWakeWordDraft.isEmpty, WakePhraseChoice.from(wakeWord: appState.wakeWord) == .custom {
                                customWakeWordDraft = appState.wakeWord
                            }
                        }
                }
            }

            Picker(selection: $appState.openMicMinutes) {
                ForEach(OpenMicWindow.choices, id: \.self) { minutes in
                    Text(OpenMicWindow.label(minutes: minutes)).tag(minutes)
                }
            } label: {
                SettingLabel(
                    title: "Keep listening for",
                    detail: "Counted from the last time you used \(AssistantName.current). After that, say its name again. \u{201C}Sleep\u{201D} ends it at once."
                )
            }
            .accessibilityLabel("Keep listening for")
            .settingAnchor(SettingsIndex.keepListening)
        }
    }

    // MARK: - Speech recognition

    private var voicePackSummaryText: String {
        if appState.sttMode == .appleLocal && !appState.isParakeetInstalled {
            return "Speech is recognized on this Mac with Apple's speech recognition."
        }
        return appState.isParakeetInstalled
            ? "Speech is recognized on this Mac by the \(appState.parakeetModelChoice.shortName) voice pack."
            : "Speech is recognized on this Mac with the lighter built-in engine. The voice pack (about 630 MB) is more accurate."
    }

    @ViewBuilder
    private var voicePackRow: some View {
        if appState.isParakeetDownloading {
            VStack(alignment: .leading, spacing: 6) {
                SettingLabel(
                    title: "Voice pack",
                    detail: appState.parakeetStatusNote.isEmpty ? "Downloading the voice pack…" : appState.parakeetStatusNote
                )
                if let fraction = appState.parakeetDownloadFraction {
                    ProgressView(value: fraction)
                        .controlSize(.small)
                        .accessibilityLabel("Voice pack download")
                } else {
                    ProgressView().controlSize(.small)
                }
                Text("\(AssistantName.current) already works with the lighter built-in engine and switches over when this finishes.")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .settingAnchor(SettingsIndex.voicePack)
        } else {
            SettingsRow(title: "Voice pack", detail: voicePackSummaryText, entry: SettingsIndex.voicePack) {
                if appState.isParakeetInstalled {
                    SettingsStatusBadge(text: "Ready", systemImage: "checkmark", tint: .green)
                } else {
                    Button("Download") {
                        ParakeetLocalSTT.shared.downloadModel()
                    }
                    .help("Download the voice pack (about 630 MB, one time)")
                }
            }
            if !appState.parakeetStatusNote.isEmpty && !appState.isParakeetInstalled {
                SettingsNote(text: appState.parakeetStatusNote, systemImage: "exclamationmark.triangle.fill", tint: .orange)
            }
        }
    }

    /// A language the voice pack does not cover: Apple's speech recognition understands it.
    private var appleLanguageRow: some View {
        let allowed = appState.permissions.speechRecognition
        return SettingsRow(
            title: "Speech recognition",
            detail: allowed
                ? "Commands in \(plan.languageName) are recognized on this Mac by Apple's speech recognition. Earlybird hears the wake phrase."
                : "Commands in \(plan.languageName) need Apple's speech recognition. Allow it so \(AssistantName.current) understands them.",
            detailTint: allowed ? nil : .orange,
            entry: SettingsIndex.voicePack
        ) {
            if allowed {
                SettingsStatusBadge(text: "Ready", systemImage: "checkmark", tint: .green)
            } else {
                Button("Allow…") {
                    SettingsActions.requestSpeechRecognition(appState)
                }
            }
        }
    }

    /// Where commands are turned into text. The wake word and the live preview always stay on this Mac.
    @ViewBuilder
    private var transcriptionRow: some View {
        Picker(selection: $appState.transcriptionMode) {
            ForEach(TranscriptionMode.allCases) { mode in
                Text(mode.title).tag(mode)
            }
        } label: {
            SettingLabel(title: "Transcription", detail: appState.transcriptionMode.detail)
        }
        .accessibilityLabel("Transcription")
        .settingAnchor(SettingsIndex.transcription)

        if appState.transcriptionMode.sendsAudio {
            if let provider = appState.cloudTranscriptionProvider {
                if provider != .openRouter {
                    SettingsNote(text: "Uses your \(provider.label) key, because no OpenRouter key is saved.")
                }
            } else {
                SettingsNote(
                    text: "This needs an OpenRouter key, under Model & Keys. Until one is saved, speech stays on this Mac.",
                    systemImage: "info.circle"
                )
            }
        }
    }

    private var speechSection: some View {
        Section {
            if plan.usesVoicePack {
                voicePackRow
            } else {
                appleLanguageRow
            }
            transcriptionRow
            OwnWordsRows()
        } header: {
            Text("Speech recognition")
        } footer: {
            Text("\(AssistantName.current) ignores talk meant for someone else, needs the wake phrase while media plays, and stops listening while the Mac is locked.")
                .foregroundStyle(.secondary)
        }
    }

    // MARK: - Replies

    /// Voices that can speak with their own engine in this build, plus the current choice.
    private var selectableVoiceChoices: [DarianVoiceChoice] {
        var list = DarianVoiceChoice.offered()
        if !list.contains(appState.voiceReplyChoice) {
            list.append(appState.voiceReplyChoice)
        }
        return list
    }

    private var replyVoiceDetail: String {
        if appState.voiceReplyChoice == .system {
            return "The macOS system voice. For a more natural sound, add an Enhanced or Premium voice in Accessibility > Spoken Content."
        }
        if appState.voiceReplyChoice.isParadee {
            switch paradee.state {
            case .downloading:
                return "Downloading this voice. It is needed once; until then \(AssistantName.current) speaks with the macOS system voice."
            case .failed:
                return "This voice could not be loaded, so \(AssistantName.current) speaks with the macOS system voice. It tries again with the next reply."
            case .idle, .ready:
                return "Runs on this Mac. Text shows only when there is something to read, such as a link or a list."
            }
        }
        if appState.voiceReplyChoice != .off && DarianTTSPlayer.helperURL(for: appState.voiceReplyChoice) == nil {
            return "The \(appState.voiceReplyChoice.displayName) voice is not bundled in this build, so \(AssistantName.current) speaks with the macOS system voice."
        }
        if appState.voiceReplyChoice == .off {
            return "\(AssistantName.current) answers in text. Pick a voice to hear its replies."
        }
        return "\(AssistantName.current) speaks its replies. Text shows only when there is something to read, such as a link or a list."
    }

    /// True when this build has no voice besides the system one, so spoken replies are a plain switch.
    private var onlySystemVoice: Bool {
        selectableVoiceChoices.allSatisfy { $0 == .off || $0 == .system }
    }

    private var isVoiceDownloading: Bool {
        appState.voiceReplyChoice.isParadee && paradee.state == .downloading
    }

    private var previewButton: some View {
        Button {
            let sample = "Ready whenever you need me."
            if appState.voiceReplyChoice.isParadee {
                paradee.preview(sample, voice: appState.voiceReplyChoice)
            } else {
                DarianTTSPlayer.shared.speak(sample, voice: appState.voiceReplyChoice)
            }
        } label: {
            if isVoiceDownloading {
                ProgressView().controlSize(.small)
            } else {
                Image(systemName: "speaker.wave.2.fill")
            }
        }
        .disabled(isVoiceDownloading)
        .help("Preview the \(appState.voiceReplyChoice.displayName) voice")
        .accessibilityLabel("Preview voice")
    }

    private var repliesSection: some View {
        Section("Replies") {
            if onlySystemVoice {
                SettingsToggleWithAccessory(
                    title: "Speak replies",
                    detail: appState.voiceReplyChoice == .off
                        ? "\(AssistantName.current) answers in a card only."
                        : "\(AssistantName.current) reads its replies aloud with the macOS system voice. Add an Enhanced or Premium voice in Accessibility > Spoken Content for a more natural sound.",
                    isOn: Binding(
                        get: { appState.voiceReplyChoice != .off },
                        set: { appState.voiceReplyChoice = $0 ? .system : .off }
                    ),
                    entry: SettingsIndex.replyVoice
                ) {
                    if appState.voiceReplyChoice != .off {
                        previewButton
                    }
                }
            } else {
                LabeledContent {
                    HStack(spacing: 8) {
                        if appState.voiceReplyChoice != .off {
                            previewButton
                        }
                        Picker("Reply voice", selection: $appState.voiceReplyChoice) {
                            ForEach(selectableVoiceChoices) { choice in
                                Text(choice.displayName).tag(choice)
                            }
                        }
                        .labelsHidden()
                        .fixedSize()
                        .accessibilityLabel("Reply voice")
                    }
                } label: {
                    SettingLabel(title: "Reply voice", detail: replyVoiceDetail)
                }
                .settingAnchor(SettingsIndex.replyVoice)
            }

            if appState.voiceReplyChoice != .off {
                LabeledContent {
                    Picker("Voice speed", selection: $appState.replyVoiceSpeed) {
                        ForEach(ReplyVoiceSpeed.allCases) { Text($0.title).tag($0) }
                    }
                    .labelsHidden()
                    .pickerStyle(.segmented)
                    .fixedSize()
                    .accessibilityLabel("Voice speed")
                } label: {
                    SettingLabel(title: "Voice speed")
                }
                .settingAnchor(SettingsIndex.voiceSpeed)
            }

            SettingsToggle(
                title: "Sound chimes",
                detail: "Subtle sounds when \(AssistantName.current) wakes, finishes a task or needs you to confirm. Reminders always make one.",
                isOn: $appState.enableChimes,
                entry: SettingsIndex.soundChimes
            )
        }
    }

    // MARK: - Microphone

    private var microphoneSection: some View {
        Section("Microphone") {
            LabeledContent {
                HStack(spacing: 8) {
                    Button {
                        inputDevices = AudioInputDevices.availableInputs()
                    } label: {
                        Image(systemName: "arrow.clockwise")
                    }
                    .help("Refresh the list of microphones")
                    .accessibilityLabel("Refresh microphones")
                    Picker("Microphone", selection: $appState.preferredInputDeviceUID) {
                        Text("System Default").tag("")
                        ForEach(inputDevices) { device in
                            Text(device.name).tag(device.uid)
                        }
                        // A saved device that is unplugged stays selectable so the choice is not lost.
                        if !appState.preferredInputDeviceUID.isEmpty,
                           !inputDevices.contains(where: { $0.uid == appState.preferredInputDeviceUID }) {
                            Text("Saved device (not connected)").tag(appState.preferredInputDeviceUID)
                        }
                    }
                    .labelsHidden()
                    .fixedSize()
                    .accessibilityLabel("Microphone")
                }
            } label: {
                SettingLabel(
                    title: "Microphone",
                    detail: "The input \(AssistantName.current) listens on. On System Default, \(AssistantName.current) uses the Mac's own mic while AirPods or other Bluetooth headphones are connected, so they keep full-quality sound."
                )
            }
            .settingAnchor(SettingsIndex.microphone)
        }
    }

    // MARK: - Voice ID and echo cancellation

    private var speakerStatusIsWarning: Bool {
        let note = appState.speakerStatusNote.lowercased()
        return note.contains("failed") || note.contains("blocked") || note.contains("could not")
            || note.contains("requires")
    }

    private var speakerVerifierSubtitle: String {
        if !SpeakerVerifierController.isSupportedOnThisOS {
            return "Requires macOS 15 or later."
        }
        if !appState.speakerStatusNote.isEmpty {
            return appState.speakerStatusNote
        }
        let kept = "\(AssistantName.current) only acts on your voice. It keeps a tiny fingerprint of it on this Mac, never the audio."
        if appState.voiceIDRecordings > 0 {
            return "Set up with \(appState.voiceIDRecordings) recordings. \(kept)"
        }
        return appState.isSpeakerEnrolled ? "Set up with another microphone. It works best when you set it up with this one too. \(kept)" : kept
    }

    private var enhancerStatusIsWarning: Bool {
        let note = appState.enhancerStatusNote.lowercased()
        return note.contains("failed") || note.contains("blocked") || note.contains("requires")
    }

    private var speechEnhancerSubtitle: String {
        if !SystemAudioLoopback.isSupported {
            return "Requires macOS 14.2 or later."
        }
        if !appState.enhancerStatusNote.isEmpty {
            return appState.enhancerStatusNote
        }
        return "Hears you over music or video from the Mac's speakers, so follow-ups work without the wake phrase. Needs a 19 MB download and audio-capture permission."
    }

    private var voiceIDSection: some View {
        Section {
            SettingsToggleWithAccessory(
                title: "Voice ID",
                detail: speakerVerifierSubtitle,
                detailTint: speakerStatusIsWarning ? .orange : nil,
                isOn: $appState.useSpeakerVerification,
                isToggleEnabled: SpeakerVerifierController.isSupportedOnThisOS,
                entry: SettingsIndex.voiceID
            ) {
                if SpeakerVerifierController.isSupportedOnThisOS {
                    speakerVerifierActionControl
                }
            }
        } header: {
            Text("Voice ID (Experimental)")
        } footer: {
            Text("It can miss you, or let someone else through, most of all in a noisy room. Don\u{2019}t rely on it to keep others out.")
                .foregroundStyle(.secondary)
        }
    }

    @ViewBuilder
    private var speakerVerifierActionControl: some View {
        if !appState.isSpeakerModelInstalled {
            if appState.isSpeakerDownloading {
                ProgressView().controlSize(.small)
                    .accessibilityLabel("Downloading Voice ID model")
            } else {
                Button("Download (~8 MB)") {
                    SettingsActions.downloadSpeakerModel(appState)
                }
            }
        } else if appState.voiceIDRecordings == 0 {
            Button("Set Up\u{2026}") { voiceIDSetup = SettingsActions.voiceIDSetup(appState, adding: false) }
        } else {
            Menu("Edit") {
                Button("Add a Recording\u{2026}") { voiceIDSetup = SettingsActions.voiceIDSetup(appState, adding: true) }
                    .disabled(appState.voiceIDRecordings >= SpeakerVerifierController.mostRecordings)
                Button("Set Up Again\u{2026}") { voiceIDSetup = SettingsActions.voiceIDSetup(appState, adding: false) }
                Divider()
                Button("Delete My Voice", role: .destructive) { SettingsActions.clearSpeakerProfile(appState) }
            }
            .fixedSize()
            .accessibilityLabel("Edit Voice ID")
        }
    }

    // MARK: - Advanced: audio

    private var advancedAudioSection: some View {
        Section("Audio") {
            SettingsToggleWithAccessory(
                title: "Echo cancellation (Beta)",
                detail: speechEnhancerSubtitle,
                detailTint: enhancerStatusIsWarning ? .orange : nil,
                isOn: $appState.useSpeechEnhancement,
                isToggleEnabled: SystemAudioLoopback.isSupported,
                entry: SettingsIndex.echoCancellation
            ) {
                if SystemAudioLoopback.isSupported && !appState.isEnhancerModelInstalled {
                    if appState.isEnhancerDownloading {
                        ProgressView().controlSize(.small)
                            .accessibilityLabel("Downloading echo cancellation model")
                    } else {
                        Button("Download (~19 MB)") {
                            SettingsActions.downloadEnhancerModel(appState)
                        }
                    }
                }
            }
            SettingsToggle(
                title: "Remember recent Mac audio",
                detail: "Optional. Keeps the last 90 seconds in memory only, cleared on sleep and transcribed only when you ask.",
                isOn: $appState.enableSystemAudioEar,
                entry: SettingsIndex.rememberMacAudio
            )
        }
    }
}

/// The names Benson should get right, with a field to add one.
private struct OwnWordsRows: View {
    @ObservedObject private var own = OwnWords.shared
    @State private var draft = ""

    var body: some View {
        SettingsRow(
            title: "Your names",
            detail: "Names \(AssistantName.current) should hear right. It also learns one when you type or spell what it misheard.",
            entry: SettingsIndex.ownWords
        ) {
            HStack(spacing: 6) {
                TextField("Name", text: $draft, prompt: Text("Add a name"))
                    .textFieldStyle(.roundedBorder)
                    .labelsHidden()
                    .frame(width: 150)
                    .onSubmit(add)
                    .accessibilityLabel("Add a name")
                Button("Add", action: add).disabled(draft.trimmingCharacters(in: .whitespaces).isEmpty)
            }
        }
        ForEach(own.words.reversed()) { word in
            HStack {
                Text(word.word)
                if !word.heard.isEmpty {
                    Text("heard as \(word.heard.map { "\u{201C}\($0)\u{201D}" }.joined(separator: ", "))").foregroundStyle(.secondary).lineLimit(1)
                }
                Spacer()
                Button { own.remove(word.word) } label: { Image(systemName: "xmark.circle.fill").foregroundStyle(.secondary) }
                    .buttonStyle(.plain)
                    .accessibilityLabel("Remove \(word.word)")
            }
        }
    }

    private func add() {
        own.add(draft)
        draft = ""
    }
}
