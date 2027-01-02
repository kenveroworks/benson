import Carbon.HIToolbox
import SwiftUI

/// A shortcut the user can set: click the field, press the keys. The cross removes it, the arrow brings back the usual one.
struct ShortcutRow: View {
    @ObservedObject var appState: AppState
    let use: KeyCombo.Use
    let title: String
    var detail: String?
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

/// A shortcut as a card with its keys drawn on it. A click anywhere on it, then the new keys.
struct ShortcutCard: View {
    @ObservedObject var appState: AppState
    let use: KeyCombo.Use
    let title: String, detail: String
    let entry: SettingsSearchEntry
    @StateObject private var recorder = ShortcutRecorder()
    @State private var isPointedAt = false

    var body: some View {
        let combo = appState.hotkey(for: use), usual = AppState.standardHotkey(for: use)
        Button { recorder.isRecording ? recorder.stop() : recorder.start(use, appState) } label: {
            VStack(alignment: .leading, spacing: 9) {
                if recorder.isRecording {
                    place("Press the keys\u{2026}", .accentColor)
                } else if let combo {
                    KeyCaps(caps: combo.caps)
                } else {
                    place("No key", .secondary)
                }
                CardWords(title: title, detail: recorder.isRecording ? "Esc leaves it as it was." : isPointedAt ? "Click to change it." : detail,
                          detailTint: isPointedAt || recorder.isRecording ? .accentColor : nil)
                if let warning = warning(combo) {
                    SettingsNote(text: warning.text, systemImage: warning.isProblem ? "exclamationmark.triangle.fill" : "info.circle",
                                 tint: warning.isProblem ? .orange : .secondary)
                }
            }
            .settingsCard(entry, isChosen: recorder.isRecording, isPointedAt: isPointedAt)
        }
        .buttonStyle(.plain)
        .accessibilityLabel("\(title): \(combo?.name ?? "no key"). \(detail)")
        .accessibilityHint("Press, then press the new keys")
        .accessibilityAction(named: "Remove the shortcut") { recorder.set(nil, use, appState) }
        .accessibilityAction(named: "Back to the usual shortcut") { recorder.choose(usual, use, appState) }
        // Beside the button, not in it: these do not wait for keys.
        .overlay(alignment: .topTrailing) {
            HStack(spacing: 7) {
                if combo != usual {
                    Button { recorder.choose(usual, use, appState) } label: { Image(systemName: "arrow.uturn.backward") }
                        .help("Back to \(usual.glyphs)")
                }
                if combo != nil, isPointedAt {
                    Button { recorder.set(nil, use, appState) } label: { Image(systemName: "xmark.circle.fill") }
                        .help("No key for this")
                }
            }
            .buttonStyle(.plain)
            .foregroundStyle(.secondary)
            .padding(10)
            .accessibilityHidden(true)
        }
        .onHover { isPointedAt = $0 }
        .onDisappear { recorder.stop() }
    }

    private func place(_ words: String, _ tint: Color) -> some View {
        Text(words)
            .font(.system(size: 12.5, weight: .medium))
            .foregroundStyle(tint)
            .lineLimit(1)
            .padding(.horizontal, 12)
            .frame(height: 34)
            .overlay { RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(tint.opacity(0.6), style: StrokeStyle(lineWidth: 1, dash: [4, 3])) }
            .padding(.bottom, 2)
    }

    private func warning(_ combo: KeyCombo?) -> (text: String, isProblem: Bool)? {
        if let note = recorder.note { return (note, true) }
        if use == .talk, let failed = appState.commandShortcut.warning { return (failed, true) }
        if let note = combo?.warning { return (note, false) }
        guard use != .talk, appState.failedHotkeys.contains(use), let combo else { return nil }
        return (KeyCombo.Problem.usedByAnotherApp.text(combo), true)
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
