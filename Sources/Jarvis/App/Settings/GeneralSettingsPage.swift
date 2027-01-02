import AppKit
import ServiceManagement
import SwiftUI

/// How Benson looks and starts, its shortcuts and how it treats the user. What is rarely needed is behind the Advanced card.
/// The top bar has no setting for its place: drag it to move it, right-click it to put it back.
struct GeneralSettingsPage: View {
    @ObservedObject var appState: AppState
    let onRerunSetup: (() -> Void)?

    @EnvironmentObject private var navigator: SettingsNavigator
    @AppStorage(RestingTypeBarSettings.defaultsKey) private var showsBar: Bool = RestingTypeBarSettings.defaultValue
    @AppStorage(MascotSettings.defaultsKey) private var showsMascot: Bool = MascotSettings.defaultValue
    @State private var opensAtLogin: Bool = (SMAppService.mainApp.status == .enabled)
    @State private var loginNote: String = ""
    @State private var mcpCopiedNote = false

    var body: some View {
        Group {
            if navigator.isAdvancedExpanded(.general) { advanced } else { cards }
        }
        .onAppear { opensAtLogin = (SMAppService.mainApp.status == .enabled) }
    }

    private var cards: some View {
        SettingsCardPage(page: .general) {
            bar
            CardHeading("Shortcuts")
            CardGrid {
                ShortcutCard(appState: appState, use: .talk, title: "Talk or type", detail: "Once to talk, twice to type.", entry: SettingsIndex.commandBarShortcut)
                ShortcutCard(appState: appState, use: .onOff, title: "On or off", detail: "The microphone goes with it.", entry: SettingsIndex.onOffShortcut)
                ShortcutCard(appState: appState, use: .stop, title: "Stop", detail: "Esc twice works too.", entry: SettingsIndex.stopShortcut)
            }
            CardHeading("You and \(AssistantName.current)")
            CardGrid {
                SettingsCard(icon: "name", title: "Calls you", detail: "Anything you like.", entry: SettingsIndex.callMe) {
                    TextField("What \(AssistantName.current) calls you", text: $appState.callMe, prompt: Text("Nothing"))
                        .labelsHidden()
                        .textFieldStyle(.roundedBorder)
                        .multilineTextAlignment(.center)
                        .frame(maxWidth: 92)
                }
                SettingsCard(icon: "persona", title: "Personality", detail: "How it talks.", entry: SettingsIndex.persona) {
                    Picker("Personality", selection: $appState.persona) {
                        ForEach(Persona.allCases) { Text($0.name).tag($0) }
                    }
                    .labelsHidden()
                    .help(appState.persona.style ?? "")
                } more: {
                    if appState.persona == .own {
                        Button("Write it\u{2026}") { PersonaFile.shared.openInDefaultEditor() }.help("Opens persona.md")
                    }
                }
                SettingsCard(icon: "login", title: "Open at login", detail: loginNote.isEmpty ? "Ready when you are." : loginNote,
                             detailTint: loginNote.isEmpty ? nil : .orange, entry: SettingsIndex.launchAtLogin) {
                    CardSwitch("Open at login", isOn: login)
                }
                SettingsCard(icon: "update", title: "Update itself", detail: "Never while it works.", entry: SettingsIndex.updateAutomatically) {
                    CardSwitch("Update itself", isOn: $appState.updatesAutomatically).help(UpdateText.switchDetail)
                }
            }
            AdvancedCard(page: .general)
        }
    }

    /// A picture of the bar, and right below it what changes it.
    private var bar: some View {
        VStack(spacing: 0) {
            BarPicture(showsBar: showsBar, showsTips: appState.showsTips && showsBar)
            HStack(spacing: 0) {
                barSwitch("Show the bar", $showsBar, SettingsIndex.alwaysShowCommandBar)
                    .help("While \(AssistantName.current) rests. It always comes when you talk or type.")
                barSwitch(MascotSettings.title, $showsMascot, SettingsIndex.mascot).help(MascotSettings.detail)
                barSwitch(Tips.title, $appState.showsTips, SettingsIndex.tips).help(Tips.detail)
            }
            .padding(.vertical, 11)
            .padding(.horizontal, 8)
        }
        .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
        .settingsCard(padding: 0)
        .fixedSize(horizontal: false, vertical: true)
    }

    private func barSwitch(_ title: String, _ isOn: Binding<Bool>, _ entry: SettingsSearchEntry) -> some View {
        HStack(spacing: 9) {
            Text(title).font(.system(size: 13, weight: .semibold)).lineLimit(1).accessibilityHidden(true)
            CardSwitch(title, isOn: isOn)
        }
        .settingAnchor(entry)
        .frame(maxWidth: .infinity)
    }

    private var advanced: some View {
        SettingsForm(page: .general, isAdvanced: true) {
            Section {
                ShortcutRow(appState: appState, use: .mute, title: "Mute the microphone",
                            detail: "What \(AssistantName.current) is doing goes on, and you can type.", entry: SettingsIndex.muteShortcut)
                Picker(selection: $appState.pushToTalkTrigger) {
                    ForEach(PushToTalkTrigger.allCases) { trigger in
                        Text(trigger.displayName).tag(trigger)
                    }
                } label: {
                    SettingLabel(title: "Push to talk", detail: "Hold this key to speak without the wake phrase.")
                }
                .settingAnchor(SettingsIndex.pushToTalk)

                if appState.pushToTalkTrigger != .off {
                    Picker(selection: $appState.pushToTalkMode) {
                        ForEach(PushToTalkMode.allCases) { mode in
                            Text(mode.displayName).tag(mode)
                        }
                    } label: {
                        SettingLabel(title: "When you hold it", detail: "Give a command, or dictate cleaned-up text.")
                    }
                    .pickerStyle(.segmented)
                    .settingAnchor(SettingsIndex.pushToTalkMode)
                }
            }
            AutomationSection(appState: appState)
            Section("Other AI apps") {
                SettingsRow(
                    title: "MCP server",
                    detail: "Lets Claude Code, Codex or Grok Build drive Benson safely (Benson --mcp).",
                    entry: SettingsIndex.mcpServer
                ) {
                    Button(mcpCopiedNote ? "Copied!" : "Copy Config") {
                        _ = SystemToolsEngine.shared.setClipboard(JarvisMCPServer.mcpConfigSnippet())
                        mcpCopiedNote = true
                        Task { @MainActor in
                            try? await Task.sleep(nanoseconds: 1_800_000_000)
                            mcpCopiedNote = false
                        }
                    }
                }
            }
            Section("Setup") {
                SettingsRow(
                    title: "Run setup again",
                    detail: "Opens the first-run window: model, permissions and voice pack.",
                    entry: SettingsIndex.rerunSetup
                ) {
                    Button("Open Setup…") {
                        onRerunSetup?()
                    }
                    .disabled(onRerunSetup == nil)
                }
            }
        }
    }

    private var login: Binding<Bool> {
        Binding(
            get: { opensAtLogin },
            set: { enabled in
                do {
                    if enabled {
                        try SMAppService.mainApp.register()
                    } else {
                        try SMAppService.mainApp.unregister()
                    }
                    loginNote = ""
                } catch {
                    loginNote = "Approve it in System Settings > Login Items."
                }
                opensAtLogin = (SMAppService.mainApp.status == .enabled)
            }
        )
    }
}
