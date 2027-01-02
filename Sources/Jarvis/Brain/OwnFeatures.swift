import Foundation

/// For the model, when the words name something of Benson's own that has a switch ("turn on call notes"). Without it, the
/// model takes that for something on the Mac and goes looking for it.
enum OwnFeatures {
    /// Anything longer is a task of its own, in which the name means something else.
    private static let mostWords = 14

    /// - Parameters:
    ///   - isOn: The features that have a switch, and what each is set to.
    ///   - isRunning: The ones that only run now and then once they are switched on, and whether they do now.
    static func note(for said: String, isOn: KeyValuePairs<SettingsFeature, Bool>, isRunning: [SettingsFeature: Bool] = [:]) -> String? {
        let words = words(said)
        guard words.count <= mostWords, let (feature, on) = isOn.first(where: { Set(words).isSuperset(of: Self.words($0.key.title)) }) else { return nil }
        let now = switch (on, isRunning[feature]) {
        case (true, true?): "switched on, and running now"
        case (true, false?): "switched on in Settings, but NOT running now: it hears and sees nothing until it is started, and while it runs the bar at the top says so"
        default: on ? "on now" : "off now"
        }
        return "YOUR OWN FEATURE: \(feature.title), \(now). \(feature.summary) If the user wants it switched on or off, only they can do that, under Settings > Features in the Benson menu: "
            + "say so and take no step. If they mean something else by these words, ignore this."
    }

    @MainActor
    static func note(for said: String, state: AppState) -> String? {
        note(for: said, isOn: [
            .phone: PhoneRemote.shared.isOn, .callNotes: state.takesNotesInCalls,
            .voiceID: state.useSpeakerVerification && VoiceIDSwitch.isReady, .memory: state.usesMemory, .live: state.usesLive
        ], isRunning: [.live: LiveDesk.shared.isOn, .callNotes: state.notes != nil])
    }

    /// "Call notes" and "notes in my calls" name the same.
    private static func words(_ text: String) -> [String] {
        text.lowercased().split { !$0.isLetter }.map { $0.count > 3 && $0.hasSuffix("s") ? String($0.dropLast()) : String($0) }
    }
}
