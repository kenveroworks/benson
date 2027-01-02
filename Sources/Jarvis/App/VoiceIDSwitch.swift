import Foundation

/// Voice ID on and off without opening Settings: its key and its row in the menu bar. They change the switch that Settings
/// shows, and only once there is a voice to tell apart. Benson has no way to press either of them.
@MainActor
enum VoiceIDSwitch {
    static func isReady(isSupported: Bool, hasModel: Bool, hasVoice: Bool) -> Bool { isSupported && hasModel && hasVoice }

    static var isReady: Bool {
        let state = AppState.shared
        return isReady(isSupported: SpeakerVerifierController.isSupportedOnThisOS, hasModel: state.isSpeakerModelInstalled, hasVoice: state.isSpeakerEnrolled)
    }

    /// The switch in Settings. Without a voice to tell apart it would be on and do nothing: the setup comes first, and turns it on at its end.
    static func turn(_ isOn: Bool, _ state: AppState, isReady: Bool, setUp: () -> Void) {
        if isOn, !isReady { setUp() } else { state.useSpeakerVerification = isOn }
    }

    static func keyPressed() {
        guard isReady else { return }
        toggle(AppState.shared)
    }

    static func toggle(_ state: AppState) {
        state.useSpeakerVerification.toggle()
        state.showBarNote(note(isOn: state.useSpeakerVerification), seconds: 2)
    }

    nonisolated static func note(isOn: Bool) -> String { isOn ? "Voice ID on" : "Voice ID off" }
}
