import AppKit
import SwiftUI

/// One macOS permission: whether Benson has it, and the way to allow it or to see it in System Settings.
struct PermissionCard: View {
    let icon: String, title: String, detail: String
    /// As System Settings calls it.
    let name: String
    let isAllowed: Bool
    /// macOS asks once. After a no only System Settings helps.
    var opensSettings = false
    let pane: SettingsActions.PrivacyPane
    let entry: SettingsSearchEntry
    let onAllow: () -> Void

    var body: some View {
        SettingsCard(icon: icon, title: title, detail: detail, entry: entry) {
            if isAllowed {
                Button { SettingsActions.openSystemSettings(pane) } label: { SettingsStatusBadge(text: "Allowed", systemImage: "checkmark") }
                    .buttonStyle(.plain)
                    .help("Open \(name) in System Settings")
                    .accessibilityLabel("\(name) allowed. Opens it in System Settings")
            } else {
                Button(opensSettings ? "Open\u{2026}" : "Allow\u{2026}", action: onAllow)
                    .buttonStyle(.borderedProminent)
                    .help("\(name) in System Settings")
                    .accessibilityLabel("Grant \(name) permission")
            }
        }
    }
}

/// After an update, macOS can keep showing Benson as allowed while the permission no longer applies to the new copy. This
/// explains the remove-and-re-add step and offers to do the removal.
struct StalePermissions: View {
    @ObservedObject var appState: AppState
    @State private var note = ""

    var body: some View {
        let stale = PermissionRepair.staleKinds(
            hasCompletedOnboarding: appState.hasCompletedOnboarding,
            accessibility: appState.permissions.accessibility,
            screenRecording: appState.permissions.screenRecording
        )
        if !stale.isEmpty {
            VStack(alignment: .leading, spacing: 10) {
                SettingsBanner(
                    systemImage: "exclamationmark.triangle.fill",
                    tint: .orange,
                    title: "\(stale.map(\.title).joined(separator: " and ")) needs to be granted again",
                    text: PermissionRepair.explanation
                )
                ForEach(stale, id: \.rawValue) { kind in
                    HStack(spacing: 8) {
                        Text(kind.title).font(.system(size: 13, weight: .medium))
                        Spacer(minLength: 8)
                        Button("Reset Benson's Entry") {
                            note = SettingsActions.repairPermission(kind, appState: appState)
                        }
                        .help("Removes Benson's old entry so macOS asks again, then opens the \(kind.title) list")
                        Button("Open Settings…") {
                            if let url = URL(string: kind.settingsURL) {
                                NSWorkspace.shared.open(url)
                            }
                        }
                    }
                }
                if !note.isEmpty {
                    SettingsNote(text: note, systemImage: "info.circle")
                }
            }
            .settingsCard()
            .fixedSize(horizontal: false, vertical: true)
        }
    }
}
