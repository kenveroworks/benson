import SwiftUI

/// How Benson drives apps, for the few who want to change it.
struct AutomationSection: View {
    @ObservedObject var appState: AppState

    var body: some View {
        Section("Automation") {
            SettingsToggle(
                title: "Terminal and AppleScript commands",
                detail: "Lets \(AssistantName.current) run shell and AppleScript steps. Each one still asks first. \(AssistantName.current)'s own app and tab shortcuts work either way.",
                isOn: $appState.allowShellCommands,
                entry: SettingsIndex.terminalCommands
            )
        }
    }
}

/// Hearing the user over the Mac's own sound.
struct EchoSection: View {
    @ObservedObject var appState: AppState

    var body: some View {
        Section("Sound from the speakers") {
            SettingsToggleWithAccessory(
                title: "Echo cancellation (Beta)",
                detail: subtitle,
                detailTint: isWarning ? .orange : nil,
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
        }
    }

    private var isWarning: Bool {
        let note = appState.enhancerStatusNote.lowercased()
        return note.contains("failed") || note.contains("blocked") || note.contains("requires")
    }

    private var subtitle: String {
        if !SystemAudioLoopback.isSupported {
            return "Requires macOS 14.2 or later."
        }
        if !appState.enhancerStatusNote.isEmpty {
            return appState.enhancerStatusNote
        }
        return "Hears you over music or video from the Mac's speakers, so follow-ups work without the wake phrase. Needs a 19 MB download and audio-capture permission."
    }
}
