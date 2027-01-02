import SwiftUI

/// How the user and Benson talk: its name, how long it listens and how it answers, as three steps, and the sound. Speech
/// recognition and the downloads are behind the Advanced card. The speech engine, the voice pack model and the listening rules
/// pick themselves (see `SpeechLanguagePlan` and `AutomaticBehaviour.swift`).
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

    @ObservedObject private var spoken = SpokenLanguage.shared

    private var plan: SpeechLanguagePlan { .current }

    var body: some View {
        Group {
            if navigator.isAdvancedExpanded(.voice) { advanced } else { cards }
        }
        .onAppear {
            inputDevices = AudioInputDevices.availableInputs()
        }
    }

    private var cards: some View {
        SettingsCardPage(page: .voice) {
            if let missing { missingCard(missing) }
            HStack(spacing: 7) {
                nameStep
                arrow
                listenStep
                arrow
                answerStep
            }
            .fixedSize(horizontal: false, vertical: true)
            CardHeading("Sound")
            CardGrid {
                microphoneCard
                SettingsCard(icon: "chime", title: "Chimes", detail: "A soft sound when it wakes, is done or asks.", entry: SettingsIndex.soundChimes) {
                    CardSwitch("Chimes", isOn: $appState.enableChimes).help("Reminders always make a sound.")
                }
                OwnWordsCard()
                if appState.voiceReplyChoice != .off, !appState.voiceReplyChoice.isVoxtral { speedCard }
            }
            AdvancedCard(page: .voice)
        }
    }

    private var advanced: some View {
        SettingsForm(page: .voice, isAdvanced: true) {
            speechSection
            EchoSection(appState: appState)
            DownloadsSection(appState: appState)
        }
    }

    private var arrow: some View {
        Image(systemName: "arrow.right").font(.system(size: 13, weight: .medium)).foregroundStyle(.tertiary).accessibilityHidden(true)
    }

    // MARK: - What is missing to understand anything

    private var missing: (title: String, detail: String)? {
        if plan.appleCommandLocale != nil, !appState.permissions.speechRecognition {
            return ("\(plan.languageName) needs a permission", "Allow Apple\u{2019}s speech recognition.")
        }
        if !appState.isSileroVADInstalled || plan.usesVoicePack && !appState.isParakeetInstalled {
            let isComing = appState.isParakeetDownloading || appState.isSileroVADDownloading
            return ("The voice pack is missing", isComing ? "It is downloading." : "\(AssistantName.current) needs it to understand you well.")
        }
        return nil
    }

    private func missingCard(_ missing: (title: String, detail: String)) -> some View {
        SettingsBanner(systemImage: "exclamationmark.triangle.fill", title: missing.title, text: missing.detail, buttonTitle: "Open\u{2026}", prominent: true) {
            navigator.setAdvancedExpanded(.voice, true)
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

    private var nameStep: some View {
        let isCustom = showCustomWakeField || WakePhraseChoice.from(wakeWord: appState.wakeWord) == .custom
        let hasHey = appState.wakeWord.lowercased().hasPrefix("hey ")
        return TalkStep(
            number: 1, step: "You say", title: hasHey ? "\u{201C}Hey\u{201D} and its name" : "Its name",
            detail: isCustom ? "Two or more syllables you don\u{2019}t say often." : hasHey ? "Harder to set off by accident." : "\u{201C}Hey \(AssistantName.current)\u{201D} works too.",
            entry: SettingsIndex.wakePhrase
        ) {
            SpeechBubble(text: WakePhraseChoice.displayName(forPreset: appState.wakeWord), isMine: true).padding(.horizontal, 8)
        } choice: {
            VStack(alignment: .leading, spacing: 7) {
                Picker("Wake phrase", selection: wakePhraseBinding) {
                    ForEach(VoiceLexicon.active.wake.selectablePhrases, id: \.self) { preset in
                        Text(WakePhraseChoice.displayName(forPreset: preset)).tag(WakePhraseChoice.preset(preset))
                    }
                    Text("Another name\u{2026}").tag(WakePhraseChoice.custom)
                }
                .labelsHidden()
                .accessibilityLabel("Wake phrase")
                if isCustom {
                    TextField("Its name", text: $customWakeWordDraft, prompt: Text("for example: Athena"))
                        .textFieldStyle(.roundedBorder)
                        .labelsHidden()
                        .focused($focusedField, equals: .wakeWord)
                        .accessibilityLabel("Its name")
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
        }
    }

    private var listenStep: some View {
        TalkStep(number: 2, step: "It listens", title: "For \(OpenMicWindow.label(minutes: appState.openMicMinutes))", detail: "Then say its name again.",
                 entry: SettingsIndex.keepListening) {
            MinutesRing(minutes: appState.openMicMinutes)
        } choice: {
            Picker("Keep listening for", selection: $appState.openMicMinutes) {
                ForEach(OpenMicWindow.choices, id: \.self) { minutes in
                    Text(OpenMicWindow.label(minutes: minutes)).tag(minutes)
                }
            }
            .labelsHidden()
            .accessibilityLabel("Keep listening for")
            .help("Counted from the last time you used \(AssistantName.current). \u{201C}Sleep\u{201D} ends it at once.")
        }
    }

    // MARK: - Speech recognition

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

    /// For who isn't understood well: their own language, with a recognizer made for it.
    @ViewBuilder
    private var languageRow: some View {
        Picker(selection: Binding(get: { spoken.picked?.code }, set: { spoken.pick($0) })) {
            Text("Automatic (\(SpeechLanguagePlan.ofTheMac.languageName))").tag(String?.none)
            Divider()
            ForEach(SpokenLanguages.all?.languages ?? []) { Text($0.name).tag(Optional($0.code)) }
        } label: {
            SettingLabel(title: "Language you speak", detail: "If \(AssistantName.current) doesn\u{2019}t understand your language well, pick it here. About 35 MB, and it stays on this Mac.")
        }
        .accessibilityLabel("Language you speak")
        .settingAnchor(SettingsIndex.spokenLanguage)

        switch spoken.state {
        case .idle: EmptyView()
        case .downloading(let part): ProgressView(value: part).controlSize(.small).accessibilityLabel("Downloading \(spoken.picked?.name ?? "")")
        case .failed:
            HStack {
                SettingsNote(text: "It could not be downloaded.", systemImage: "exclamationmark.triangle.fill", tint: .orange)
                Button("Try again") { spoken.pick(spoken.picked?.code) }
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
                    text: "This needs an OpenRouter key, under Model. Until one is saved, speech stays on this Mac.",
                    systemImage: "info.circle"
                )
            }
        }
    }

    private var speechSection: some View {
        Section {
            if SpokenLanguage.isOffered { languageRow }
            if plan.appleCommandLocale != nil { appleLanguageRow }
            transcriptionRow
        } footer: {
            SettingsFooter("\(AssistantName.current) ignores talk meant for someone else, needs the wake phrase while media plays, and stops listening while the Mac is locked.")
                .foregroundStyle(.secondary)
        }
    }

    // MARK: - Replies

    /// Voices that can speak with their own engine in this build, plus the current choice.
    private var selectableVoiceChoices: [DarianVoiceChoice] {
        var list = DarianVoiceChoice.offered(hasOpenRouterKey: appState.hasOpenRouterKey)
        if !list.contains(appState.voiceReplyChoice) {
            list.append(appState.voiceReplyChoice)
        }
        return list
    }

    /// Only what the user has to know: the voice that speaks is another one for now. Everything else is in the tooltip.
    private var replyProblem: String? {
        let choice = appState.voiceReplyChoice
        if choice.isParadee {
            switch paradee.state {
            case .downloading: return "This voice is downloading. Until then the Mac\u{2019}s own speaks."
            case .failed: return "This voice could not be loaded. The Mac\u{2019}s own speaks."
            case .idle, .ready: return nil
            }
        }
        if choice.isVoxtral { return appState.hasOpenRouterKey ? nil : "This voice needs an OpenRouter key. The Mac\u{2019}s own speaks." }
        return choice != .off && choice != .system && DarianTTSPlayer.helperURL(for: choice) == nil ? "This voice is not in this build. The Mac\u{2019}s own speaks." : nil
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

    private var answerStep: some View {
        let speaks = appState.voiceReplyChoice != .off
        return TalkStep(
            number: 3, step: "It answers", title: speaks ? "Out loud" : "In text",
            detail: replyProblem ?? (appState.voiceReplyChoice.isVoxtral ? "Its text goes through OpenRouter to be spoken. Nothing is kept." : speaks ? "Text only when there is something to read." : "Or pick a voice to hear it."), detailTint: replyProblem == nil ? nil : .orange,
            entry: SettingsIndex.replyVoice
        ) {
            BensonMark(size: 32)
            SpeechBubble(text: "Done.", symbol: speaks ? "speaker.wave.2.fill" : nil)
        } choice: {
            HStack(spacing: 7) {
                Picker("Reply voice", selection: $appState.voiceReplyChoice) {
                    ForEach(selectableVoiceChoices) { choice in
                        Text(choice == .off ? "Text only" : choice == .system ? "Mac voice" : choice.displayName).tag(choice)
                    }
                }
                .labelsHidden()
                .accessibilityLabel("Reply voice")
                .help(appState.voiceReplyChoice == .system ? "For a more natural sound, add an Enhanced or Premium voice in Accessibility > Spoken Content." : "")
                if speaks { previewButton }
            }
        }
    }

    private var speedCard: some View {
        SettingsCard(icon: "fast", title: "Speed", detail: "How fast it speaks.", entry: SettingsIndex.voiceSpeed) {
            Picker("Voice speed", selection: $appState.replyVoiceSpeed) {
                ForEach(ReplyVoiceSpeed.allCases) { Text($0.title).tag($0) }
            }
            .labelsHidden()
            .accessibilityLabel("Voice speed")
        }
    }

    // MARK: - Microphone

    /// It hears the user at this moment.
    private var isListening: Bool {
        appState.isWakeListeningEnabled && !appState.isMuted && !appState.isListeningPausedForLock && appState.permissions.microphone
    }

    private var microphoneCard: some View {
        SettingsCard(icon: "mic", title: "Microphone", detail: isListening ? "It hears you now." : appState.isMuted ? "Muted." : "Which one it listens on.",
                     entry: SettingsIndex.microphone) {
            MicrophoneBars(isListening: isListening)
        } more: {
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
            .accessibilityLabel("Microphone")
            .help("On System Default, \(AssistantName.current) uses the Mac\u{2019}s own mic while Bluetooth headphones are connected, so your music keeps its quality.")
            .onReceive(Timer.publish(every: 4, on: .main, in: .common).autoconnect()) { _ in
                // One that was just plugged in.
                let now = AudioInputDevices.availableInputs()
                if now != inputDevices { inputDevices = now }
            }
        }
    }
}

/// The names Benson should get right, each with a cross to take it away.
private struct OwnWordsCard: View {
    @ObservedObject private var own = OwnWords.shared
    @State private var draft = ""
    @State private var isAdding = false
    @FocusState private var isFocused: Bool

    var body: some View {
        SettingsCard(icon: "names", title: "Names to know", detail: "So it spells them right.", entry: SettingsIndex.ownWords) {
            Button("Add\u{2026}") { isAdding = true }
                .accessibilityLabel("Add a name")
                .popover(isPresented: $isAdding, arrowEdge: .bottom) {
                    HStack(spacing: 7) {
                        TextField("Name", text: $draft, prompt: Text("A name or a word"))
                            .textFieldStyle(.roundedBorder)
                            .labelsHidden()
                            .frame(width: 170)
                            .focused($isFocused)
                            .onSubmit(add)
                            .accessibilityLabel("A name or a word")
                        Button("Add", action: add).disabled(draft.trimmingCharacters(in: .whitespaces).isEmpty)
                    }
                    .padding(12)
                    .onAppear { isFocused = true }
                }
        } more: {
            if !own.words.isEmpty {
                FlowLayout(spacing: 5) {
                    ForEach(own.words.reversed()) { word in
                        RemovableChip(text: word.word) { own.remove(word.word) }
                            .help(word.heard.isEmpty ? "" : "Heard as \(word.heard.map { "\u{201C}\($0)\u{201D}" }.joined(separator: ", "))")
                    }
                }
            }
        }
    }

    /// The field stays, for the next one.
    private func add() {
        own.add(draft)
        draft = ""
    }
}

private struct RemovableChip: View {
    let text: String
    let onRemove: () -> Void

    var body: some View {
        HStack(spacing: 4) {
            Text(text).font(.system(size: 11.5, weight: .semibold)).lineLimit(1)
            Button(action: onRemove) { Image(systemName: "xmark").font(.system(size: 8, weight: .bold)).frame(width: 13, height: 13).contentShape(Rectangle()) }
                .buttonStyle(.plain)
                .opacity(0.6)
                .accessibilityLabel("Remove \(text)")
        }
        .foregroundStyle(.tint)
        .padding(.leading, 10)
        .padding(.trailing, 5)
        .padding(.vertical, 3)
        .background(Capsule().fill(.tint.opacity(0.11)))
    }
}
