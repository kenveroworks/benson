import SwiftUI

/// Voice ID: whether it is on, the recordings it knows the user by, and its shortcut.
struct VoiceIDSection: View {
    @ObservedObject var appState: AppState
    @EnvironmentObject private var navigator: SettingsNavigator
    @State private var voiceIDSetup: VoiceIDSetup?

    var body: some View {
        Section {
            SettingsToggleWithAccessory(
                title: "Voice ID",
                detail: speakerVerifierSubtitle,
                detailTint: speakerStatusIsWarning ? .orange : nil,
                isOn: isVoiceIDOn,
                isToggleEnabled: SpeakerVerifierController.isSupportedOnThisOS,
                entry: SettingsIndex.voiceID
            ) {
                if SpeakerVerifierController.isSupportedOnThisOS {
                    speakerVerifierActionControl
                }
            }
            // On this row, because it is always there, and once: on the section they would be on every row.
            .onAppear { openVoiceIDSetupIfAsked() }
            .onChange(of: navigator.opensID) { openVoiceIDSetupIfAsked() }
            .sheet(item: $voiceIDSetup) { setup in
                VoiceIDSetupView(setup: setup) { voiceIDSetup = nil }
                    .onAppear { setup.record() }
            }
            if SpeakerVerifierController.isSupportedOnThisOS {
                ShortcutRow(appState: appState, use: .voiceID, title: "Turn Voice ID on or off", detail: nil, entry: SettingsIndex.voiceIDShortcut)
            }
        } header: {
            Text("Experimental")
        } footer: {
            SettingsFooter("It can miss you, or let someone else through, most of all in a noisy room. Don\u{2019}t rely on it to keep others out.")
                .foregroundStyle(.secondary)
        }
    }

    /// From the menu bar.
    private func openVoiceIDSetupIfAsked() {
        guard navigator.opensID == SettingsIndex.voiceID.id else { return }
        navigator.opensID = nil
        if !VoiceIDSwitch.isReady { setUpVoiceID() }
    }

    /// The model comes first, when it is not there yet.
    private func setUpVoiceID() {
        guard voiceIDSetup == nil, SpeakerVerifierController.isSupportedOnThisOS, !appState.isSpeakerDownloading else { return }
        Task {
            if !appState.isSpeakerModelInstalled { await SettingsActions.downloadSpeakerModel(appState) }
            guard voiceIDSetup == nil, appState.isSpeakerModelInstalled else { return }
            voiceIDSetup = SettingsActions.voiceIDSetup(appState, adding: false)
        }
    }

    private var isVoiceIDOn: Binding<Bool> {
        Binding(get: { appState.useSpeakerVerification && VoiceIDSwitch.isReady },
                set: { VoiceIDSwitch.turn($0, appState, isReady: VoiceIDSwitch.isReady, setUp: setUpVoiceID) })
    }

    /// A voice set up when three recordings were enough.
    private var missingRecordings: Int { max(0, SpeakerVerifierController.requiredEnrollmentPhrases - appState.voiceIDRecordings) }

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
        let kept = "\(AssistantName.current) only acts on your voice. Fully local: it keeps a small voiceprint on this Mac, never the audio."
        if appState.voiceIDRecordings > 0 {
            let missing = missingRecordings
            let more = missing == 0 ? "" : " Add \(missing) more, so it knows you better."
            return "Set up with \(appState.voiceIDRecordings) recordings.\(more) \(kept)"
        }
        return appState.isSpeakerEnrolled ? "Set up with another microphone. It works best when you set it up with this one too. \(kept)" : kept
    }

    @ViewBuilder
    private var speakerVerifierActionControl: some View {
        if appState.isSpeakerDownloading {
            ProgressView().controlSize(.small)
                .accessibilityLabel("Downloading Voice ID model")
        } else if !appState.isSpeakerModelInstalled || appState.voiceIDRecordings == 0 {
            Button("Set Up\u{2026}", action: setUpVoiceID)
        } else {
            Menu("Edit") {
                Button(missingRecordings > 1 ? "Add \(missingRecordings) More Recordings\u{2026}" : "Add a Recording\u{2026}") { voiceIDSetup = SettingsActions.voiceIDSetup(appState, adding: true) }
                    .disabled(appState.voiceIDRecordings >= SpeakerVerifierController.mostRecordings)
                Button("Set Up Again\u{2026}") { voiceIDSetup = SettingsActions.voiceIDSetup(appState, adding: false) }
                Divider()
                Button("Delete My Voice", role: .destructive) { SettingsActions.clearSpeakerProfile(appState) }
            }
            .fixedSize()
            .accessibilityLabel("Edit Voice ID")
        }
}
}
