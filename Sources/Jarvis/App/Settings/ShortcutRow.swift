import Carbon.HIToolbox
import SwiftUI

/// A shortcut the user can set: click the field, press the keys. The cross removes it, the arrow brings back the usual one.
struct ShortcutRow: View {
    @ObservedObject var appState: AppState
    let use: KeyCombo.Use
    let title: String
    let detail: String
    let entry: SettingsSearchEntry
    @StateObject private var recorder = ShortcutRecorder()

    var body: some View {
        let combo = appState.hotkey(for: use)
        SettingsRow(title: title, detail: detail, entry: entry) {
            Button {
                recorder.isRecording ? recorder.stop() : recorder.start(use, appState)
            } label: {
                Text(recorder.isRecording ? "Press the keys…" : combo?.glyphs ?? "None")
                    .foregroundStyle(recorder.isRecording || combo == nil ? Color.secondary : Color.primary)
                    .frame(minWidth: 96)
            }
            .accessibilityLabel("\(title): \(combo?.name ?? "none")")
            .accessibilityHint("Press, then press the new keys")
            if combo != nil {
                Button { recorder.set(nil, use, appState) } label: { Image(systemName: "xmark.circle.fill") }
                    .buttonStyle(.plain)
                    .foregroundStyle(.secondary)
                    .help("No key for this")
                    .accessibilityLabel("Remove the shortcut")
            }
            if combo != AppState.standardHotkey(for: use) {
                Button { recorder.choose(AppState.standardHotkey(for: use), use, appState) } label: { Image(systemName: "arrow.uturn.backward") }
                    .buttonStyle(.plain)
                    .foregroundStyle(.secondary)
                    .help("Back to \(AppState.standardHotkey(for: use).glyphs)")
                    .accessibilityLabel("Back to the usual shortcut")
            }
        }
        .onDisappear { recorder.stop() }
        if let note = recorder.note ?? combo?.warning {
            SettingsNote(text: note, systemImage: recorder.note == nil ? "info.circle" : "exclamationmark.triangle.fill",
                         tint: recorder.note == nil ? .secondary : .orange)
        } else if appState.failedHotkeys.contains(use), use != .talk, let combo {
            SettingsNote(text: KeyCombo.Problem.usedByAnotherApp.text(combo), systemImage: "exclamationmark.triangle.fill", tint: .orange)
        }
    }
}

/// Waits for the keys. No shortcut of Benson's does anything meanwhile.
@MainActor
final class ShortcutRecorder: ObservableObject {
    @Published private(set) var isRecording = false
    /// Why the keys that were pressed cannot be used. The ones before stay.
    @Published private(set) var note: String?
    private var monitor: Any?
    private var resignObserver: NSObjectProtocol?
    /// While macOS holds its own shortcuts back: Command + Space then comes here, to be told whose it is, and not to Spotlight.
    private var systemKeysHeld: UnsafeMutableRawPointer?

    func start(_ use: KeyCombo.Use, _ appState: AppState) {
        stop()
        note = nil
        isRecording = true
        InputInjector.shared.setChoosingKeys(true)
        systemKeysHeld = PushSymbolicHotKeyMode(OptionBits(kHIHotKeyModeAllDisabled))
        monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            let combo = KeyCombo(KeyCombo.Modifiers(event.modifierFlags), Int(event.keyCode)), isRepeat = event.isARepeat
            MainActor.assumeIsolated { if !isRepeat { self?.pressed(combo, use, appState) } }
            return nil
        }
        // In another window the keys are for that one.
        resignObserver = NotificationCenter.default.addObserver(forName: NSWindow.didResignKeyNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.stop() }
        }
    }

    func stop() {
        guard isRecording else { return }
        isRecording = false
        if let monitor { NSEvent.removeMonitor(monitor) }
        if let resignObserver { NotificationCenter.default.removeObserver(resignObserver) }
        monitor = nil
        resignObserver = nil
        if let systemKeysHeld { PopSymbolicHotKeyMode(systemKeysHeld) }
        systemKeysHeld = nil
        InputInjector.shared.setChoosingKeys(false)
    }

    private func pressed(_ combo: KeyCombo, _ use: KeyCombo.Use, _ appState: AppState) {
        // Esc alone leaves it as it was.
        if combo == KeyCombo([], 53) { return stop() }
        if choose(combo, use, appState) { stop() }
    }

    /// False when these keys cannot be used: `note` says why, and the ones before stay.
    @discardableResult
    func choose(_ combo: KeyCombo, _ use: KeyCombo.Use, _ appState: AppState) -> Bool {
        let problem = combo.problem(for: use, others: appState.hotkeys, isUsedBySystem: KeyCombo.isUsedBySystem, isFree: InputInjector.shared.isFree)
        note = problem?.text(combo)
        if problem == nil { set(combo, use, appState) }
        return problem == nil
    }

    func set(_ combo: KeyCombo?, _ use: KeyCombo.Use, _ appState: AppState) {
        note = nil
        appState.failedHotkeys.remove(use)
        appState.setHotkey(combo, for: use)
    }
}
