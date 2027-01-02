import SwiftUI

/// Everything Benson can do, one card each. A card opens the feature's own page, with what to say and its settings.
struct FeaturesSettingsPage: View {
    @ObservedObject var appState: AppState
    @EnvironmentObject private var navigator: SettingsNavigator

    var body: some View {
        if let feature = navigator.feature {
            FeatureSettingsPage(feature: feature, appState: appState).id(feature)
        } else {
            FeatureCards(appState: appState)
        }
    }
}

struct FeatureCards: View {
    @ObservedObject var appState: AppState
    @ObservedObject private var phone = PhoneRemote.shared
    @EnvironmentObject private var navigator: SettingsNavigator

    var body: some View {
        SettingsCardPage(page: .features) {
            CardGrid(minimum: 184) {
                ForEach(SettingsFeature.allCases.filter { $0 != .live || appState.liveOffer.isThere }) { feature in
                    FeatureCard(feature: feature, isOn: binding(for: feature), status: status(of: feature)) { navigator.open(feature) }
                }
            }
        }
    }

    /// Only for a feature that is on or off as a whole.
    private func binding(for feature: SettingsFeature) -> Binding<Bool>? {
        switch feature {
        case .phone: return Binding(get: { phone.isOn }, set: { on in Task { await phone.turn(on) } })
        case .callNotes: return CallNotesRows.isOn(appState)
        case .voiceID:
            guard SpeakerVerifierController.isSupportedOnThisOS else { return nil }
            return Binding(get: { appState.useSpeakerVerification && VoiceIDSwitch.isReady }, set: { on in
                // Its page has the window to record a voice in.
                VoiceIDSwitch.turn(on, appState, isReady: VoiceIDSwitch.isReady) { navigator.reveal(SettingsIndex.voiceID, opens: true) }
            })
        case .live:
            // What it costs and what it sends stands on its page, so that is where it goes on.
            return Binding(get: { appState.usesLive }, set: { on in if on { navigator.open(.live) } else { appState.usesLive = false } })
        case .memory: return $appState.usesMemory
        default: return nil
        }
    }

    private func status(of feature: SettingsFeature) -> String {
        switch feature {
        case .phone:
            guard phone.isOn else { return "Off" }
            return phone.phones.isEmpty ? "On, no phone yet" : phone.phones.count == 1 ? "1 phone" : "\(phone.phones.count) phones"
        case .callNotes: return appState.takesNotesInCalls ? "On" : "Off"
        case .voiceID:
            guard SpeakerVerifierController.isSupportedOnThisOS else { return "Needs macOS 15" }
            guard VoiceIDSwitch.isReady else { return "Not set up" }
            return appState.useSpeakerVerification ? "On" : "Off"
        case .live where !appState.usesLive: return "Off \u{00B7} Beta"
        case .memory where !appState.usesMemory: return "Off"
        default: return feature.say.map { "\u{201C}\($0)\u{201D}" } ?? ""
        }
    }
}

/// The icon, what it is, and what to say or whether it is on. All of it opens the feature's own page, and says so.
struct FeatureCard: View {
    let feature: SettingsFeature
    var isOn: Binding<Bool>?
    let status: String
    let onOpen: () -> Void

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var isPointedAt = false

    var body: some View {
        Button(action: onOpen) {
            VStack(alignment: .leading, spacing: 0) {
                VStack(alignment: .leading, spacing: 2) {
                    SettingsIcon(id: feature.id, size: 36).padding(.bottom, 7)
                    Text(feature.title).font(.system(size: 13.5, weight: .semibold))
                    Text(feature.summary).foregroundStyle(.secondary)
                    Text(status).foregroundStyle(status.hasPrefix("\u{201C}") ? .primary : .secondary)
                }
                .padding(EdgeInsets(top: 12, leading: 12, bottom: 9, trailing: 12))
                Divider().opacity(0.7)
                HStack {
                    Text("How it works")
                    Spacer(minLength: 0)
                    Image(systemName: "chevron.right").font(.system(size: 10, weight: .semibold))
                }
                .fontWeight(.medium)
                .foregroundStyle(.tint)
                .padding(.horizontal, 12)
                .padding(.vertical, 7)
            }
            .font(.system(size: 12))
            .lineLimit(1)
            .settingsCard(padding: 0)
            .overlay { if isPointedAt { RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(Color.accentColor, lineWidth: 1.4) } }
        }
        .buttonStyle(.plain)
        .accessibilityLabel("\(feature.title). \(feature.summary) \(status)")
        .accessibilityHint("Opens how it works")
        // Beside the button, not in it: a click on the switch does not open the page.
        .overlay(alignment: .topTrailing) {
            if let isOn { CardSwitch(feature.title, isOn: isOn).padding(12) }
        }
        .background { RoundedRectangle(cornerRadius: 12, style: .continuous).fill(.background).shadow(color: .black.opacity(isPointedAt ? 0.16 : 0), radius: 8, y: 4) }
        .offset(y: isPointedAt && !reduceMotion ? -2 : 0)
        .onHover { isPointedAt = $0 }
        .animation(.easeOut(duration: 0.14), value: isPointedAt)
    }
}

/// One feature: what to say, and what can be set.
struct FeatureSettingsPage: View {
    let feature: SettingsFeature
    @ObservedObject var appState: AppState

    var body: some View {
        SettingsForm(page: .features, feature: feature) {
            switch feature {
            case .phone: PhoneSection(remote: .shared)
            case .callNotes: CallNotesRows(appState: appState)
            case .live:
                LiveSection(appState: appState)
                SayIt([("Start", "live mode"), ("End", "live mode off")], footer: "It ends by itself when nobody has talked for a while, and doesn\u{2019}t start in a call.")
            case .voiceID: VoiceIDSection(appState: appState)
            case .memory: MemorySection(appState: appState)
            case .toDo: ToDoSection()
            case .ramble:
                SayIt([("Start", "ramble mode"), ("End", "ramble mode off")], footer: "\(AssistantName.current) only listens until you end it. Then you get a short summary, what to do and what is still open.")
            case .skills: SkillsSettingsView(isOn: $appState.usesSkills, suggests: $appState.suggestsSkills)
            case .schedule: ScheduleSettingsView()
            case .images: ImagesSection()
            case .miniApps:
                MiniAppsSection()
                SayIt([("Make one", "make me a tip calculator"), ("Change it", "make the buttons in the tip calculator bigger"), ("Open it", "open my tip calculator"), ("Delete it", "delete my tip calculator")])
            case .guide:
                SayIt([("Be shown", "guide me through this"), ("Learn a task", "show me how to make a chart here")], footer: "\(AssistantName.current) points at one step at a time. You do the clicking.")
            case .background:
                SayIt([("Hand it over", "in the background, find a cheap flight to London")], footer: "It works in a small window in the corner, in a browser of its own, while you carry on.")
                OwnBrowserSection()
            }
        }
    }
}

/// What to say, in the user's words.
struct SayIt: View {
    private struct Line: Identifiable {
        let title: String, words: String
        var id: String { title }
    }

    private let lines: [Line]
    private let footer: String?

    init(_ lines: [(String, String)], footer: String? = nil) {
        self.lines = lines.map { Line(title: $0.0, words: $0.1) }
        self.footer = footer
    }

    var body: some View {
        Section {
            ForEach(lines) { SettingLabel(title: $0.title, detail: "\u{201C}\($0.words)\u{201D}") }
        } header: {
            Text("Say it")
        } footer: {
            if let footer { SettingsFooter(footer) }
        }
    }
}

struct CallNotesRows: View {
    @ObservedObject var appState: AppState

    static func isOn(_ state: AppState) -> Binding<Bool> {
        Binding(get: { state.takesNotesInCalls }, set: { on in
            state.takesNotesInCalls = on
            if on { NotesDesk.shared.askForSound() }
        })
    }

    var body: some View {
        Section {
            SettingsToggle(title: NotesDesk.title, detail: NotesDesk.detail, isOn: Self.isOn(appState), entry: SettingsIndex.callNotes)
            ShortcutRow(appState: appState, use: .notes, title: "Only this call",
                        detail: "Press it in a call, and again for the summary. The others hear nothing. Outside a call it starts ramble mode.", entry: SettingsIndex.notesShortcut)
            SettingsToggle(title: CallOffer.title, detail: CallOffer.settingDetail, isOn: $appState.suggestsCallNotes, entry: SettingsIndex.callOffer)
        }
    }
}

struct LiveSection: View {
    @ObservedObject var appState: AppState
    @AppStorage(LiveModel.key) private var saved = LiveModel.standard.rawValue
    /// A saved model that is no longer offered counts as the usual one.
    private var offer: LiveOffer { LiveOffer(isPro: appState.usesPro, hasKey: appState.hasOpenRouterKey, picked: LiveModel(rawValue: saved) ?? .standard) }
    /// How much of the month is left changes with every talk.
    @ObservedObject private var account = BensonProAccount.shared

    static let detail = "Talk back and forth without saying its name. \(AssistantName.current) does what you ask for, answers what you ask, and still checks with you before anything risky."

    var body: some View {
        Section {
            if offer.isThere {
                SettingsToggle(title: "Live (Beta)", detail: Self.detail, isOn: $appState.usesLive, entry: SettingsIndex.live)
                    .onChange(of: appState.usesLive) { _, isOn in if !isOn { LiveDesk.shared.end() } }
                Picker(selection: Binding(get: { offer.model }, set: { saved = $0.rawValue })) {
                    ForEach(offer.models) { Text("\($0.name), \($0.strength)").tag($0) }
                } label: {
                    SettingLabel(title: "Voice", detail: offer.price(time: account.plan?.live))
                }
                .settingAnchor(SettingsIndex.liveModel)
            } else {
                SettingLabel(title: "Live (Beta)", detail: "Needs an OpenRouter key. You can add one under Model.").settingAnchor(SettingsIndex.live)
            }
        } footer: {
            SettingsFooter(offer.privacy)
        }
        .task(id: appState.usesPro) { if appState.usesPro { account.refresh() } }
    }
}

struct MemorySection: View {
    @ObservedObject var appState: AppState
    /// What was just cleared.
    @State private var cleared: String?

    var body: some View {
        Section {
            SettingsToggleWithAccessory(
                title: "Personal memory",
                detail: cleared == "memory" ? "Memory cleared." : appState.usesMemory
                    ? "Say \u{201C}remember that\u{2026}\u{201D} to add something."
                    : "Off. Nothing is added, and what is saved is not used.",
                isOn: $appState.usesMemory,
                entry: SettingsIndex.personalMemory
            ) {
                Button("Open") { JarvisMemoryStore.shared.openInDefaultEditor() }
                    .accessibilityLabel("Open memory.md")
                Button("Clear", role: .destructive) {
                    JarvisMemoryStore.shared.clear()
                    say("memory")
                }
                .accessibilityLabel("Clear personal memory")
            }
            SettingsToggle(
                title: "Remember things by itself",
                detail: "Lasting facts you mention, like where you work. Only from what you say, never from your screen.",
                isOn: $appState.learnsFacts,
                entry: SettingsIndex.learnsFacts
            )
            .disabled(!appState.usesMemory)
            SettingsRow(
                title: "Voice shortcuts",
                detail: cleared == "shortcuts" ? "Shortcuts cleared." : "\u{201C}When I say good morning, open Mail then open Calendar.\u{201D}",
                entry: SettingsIndex.voiceShortcuts
            ) {
                Button("Open") { JarvisShortcutStore.shared.openInDefaultEditor() }
                    .accessibilityLabel("Open shortcuts.md")
                Button("Clear", role: .destructive) {
                    JarvisShortcutStore.shared.clear()
                    say("shortcuts")
                }
                .accessibilityLabel("Clear voice shortcuts")
            }
        } footer: {
            SettingsFooter("Kept on your Mac. While memory is on, it goes to your AI model with each request.")
        }
    }

    private func say(_ what: String) {
        cleared = what
        Task { @MainActor in
            try? await Task.sleep(nanoseconds: 2_000_000_000)
            if cleared == what { cleared = nil }
        }
    }
}

struct ToDoSection: View {
    @ObservedObject private var list = ToDoList.shared

    var body: some View {
        Section {
            SettingsRow(title: "To-do list", detail: list.tasks.isEmpty ? "Nothing on it yet." : nil, entry: SettingsIndex.toDoList) {
                // A way to the list when it was put away.
                Button(list.isShown ? "Hide" : "Show") { _ = list.isShown ? list.hide() : list.show() }
                    .disabled(list.tasks.isEmpty)
                    .accessibilityLabel(list.isShown ? "Hide the to-do list" : "Show the to-do list")
            }
        } footer: {
            SettingsFooter("Kept on your Mac. It goes to your AI model with each request.")
        }
        SayIt([("Add", "add invoices to my list"), ("Tick off", "the invoices are done"), ("See it", "show my to-do list")])
    }
}

/// The browser that background tasks use.
struct OwnBrowserSection: View {
    var body: some View {
        Section {
            SettingsRow(title: "\(AssistantName.current)\u{2019}s own browser", detail: "Signed in only where you signed in there.", entry: SettingsIndex.ownBrowser) {
                Button("Clear") { Task { await ErrandDesk.shared.clear() } }
                    .help("Signs it out everywhere and forgets its cookies. Your own browser is not touched.")
            }
        }
    }
}

/// Which model draws, how well, and how long the pictures stay.
struct ImagesSection: View {
    @AppStorage(ImageSettings.modelKey) private var model = ""
    @AppStorage(ImageSettings.qualityKey) private var quality = ""
    @AppStorage(ImageSettings.keptKey) private var keptMinutes = ImageSettings.keptDefault

    var body: some View {
        Section {
            Picker(selection: $model) {
                Text("Automatic").tag("")
                ForEach(ImageModels.all) { Text("\($0.name) (\($0.provider.rawValue))").tag($0.id) }
            } label: {
                SettingLabel(title: "Image model", detail: "Needs an OpenRouter or OpenAI key.")
            }
            .settingAnchor(SettingsIndex.imageModel)
            Picker(selection: $quality) {
                ForEach(ImageQuality.allCases, id: \.rawValue) { Text($0.name).tag($0.rawValue) }
            } label: {
                SettingLabel(title: "Image quality", detail: "Best takes longer and costs more. Fast is the cheapest.")
            }
            .settingAnchor(SettingsIndex.imageQuality)
            SettingsRow(title: "Delete unsaved images after", detail: "The ones you save are in Downloads and stay there.", entry: SettingsIndex.keepImages) {
                Button("Show in Finder") { ImageDesk.shared.showFolder() }
                Picker("Delete unsaved images after", selection: $keptMinutes) {
                    ForEach(ImageSettings.kept, id: \.minutes) { Text($0.name).tag($0.minutes) }
                }
                .labelsHidden()
                .fixedSize()
            }
            .onChange(of: keptMinutes) { ImageDesk.shared.deleteOld() }
        }
    }
}
