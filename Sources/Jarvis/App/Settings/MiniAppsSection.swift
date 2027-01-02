import SwiftUI

/// The mini apps that the user kept.
struct MiniAppsSection: View {
    private let windows: MiniAppWindows
    @State private var apps: [MiniApp]
    @State private var renaming: MiniApp?
    @State private var newName = ""

    init(windows: MiniAppWindows = .shared) {
        self.windows = windows
        _apps = State(initialValue: windows.store.all)
    }

    var body: some View {
        Section {
            if apps.isEmpty {
                SettingLabel(title: "No mini apps yet", detail: "Click Keep in the window of one, and it stays here.")
            }
            ForEach(apps) { app in
                SettingsRow(title: app.name, detail: "Changed \(app.changedAt.formatted(date: .abbreviated, time: .omitted))") {
                    Button("Open") { windows.show(app) }
                    Menu {
                        Button("Rename\u{2026}") { (newName, renaming) = (app.name, app) }
                        Button("Delete", role: .destructive) { windows.store.delete(app.id) }
                    } label: {
                        Image(systemName: "ellipsis")
                    }
                    .menuStyle(.borderlessButton)
                    .menuIndicator(.hidden)
                    .fixedSize()
                    .accessibilityLabel("More for \(app.name)")
                }
            }
        } header: {
            Text("Yours").settingAnchor(SettingsIndex.miniApps)
        } footer: {
            SettingsFooter("Small apps your AI writes for you. Each is sealed off: it can\u{2019}t use the internet, your files or your Mac.")
                .foregroundStyle(.secondary)
        }
        .onReceive(NotificationCenter.default.publisher(for: MiniAppStore.didChange)) { _ in apps = windows.store.all }
        .alert("Rename Mini App", isPresented: Binding(get: { renaming != nil }, set: { if !$0 { renaming = nil } }), presenting: renaming) { app in
            TextField("Name", text: $newName)
            Button("Rename") { windows.rename(app.id, to: newName) }
            Button("Cancel", role: .cancel) {}
        } message: { _ in
            Text("Say this name to open it.")
        }
    }
}
