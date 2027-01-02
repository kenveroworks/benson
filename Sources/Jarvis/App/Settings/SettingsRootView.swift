import AppKit
import SwiftUI

/// The Settings window: a System Settings style sidebar with search, and one page at a time.
struct SettingsRootView: View {
    @ObservedObject var appState: AppState
    @ObservedObject var navigator: SettingsNavigator
    let onRerunSetup: (() -> Void)?

    var body: some View {
        NavigationSplitView {
            SettingsSidebar(
                navigator: navigator,
                entries: SettingsIndex.visibleEntries(provider: appState.providerChoice, openRouterModelID: appState.openRouterModelID, hasJevKey: appState.hasJevKey)
            )
            .navigationSplitViewColumnWidth(min: 200, ideal: 218, max: 280)
        } detail: {
            page(navigator.page)
                .id(navigator.page)
                .frame(minWidth: 480, maxWidth: .infinity, maxHeight: .infinity)
        }
        .searchable(text: $navigator.searchText, placement: .sidebar, prompt: "Search")
        .background(
            // ⌘W closes the window even though Benson shows no menu bar of its own.
            Button("Close Settings") {
                SettingsWindowController.shared.close()
            }
            .keyboardShortcut("w", modifiers: .command)
            .opacity(0)
            .frame(width: 0, height: 0)
            .accessibilityHidden(true)
        )
        .onChange(of: navigator.searchText) { _, _ in navigator.searchChanged() }
        .environmentObject(navigator)
        .onAppear {
            SettingsActions.refreshOnOpen(appState)
        }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            SettingsActions.refreshPermissions(appState)
        }
        .task {
            // Same live permission check the popover ran: re-read every 1.5 s while one is missing.
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 1_500_000_000)
                if SettingsActions.hasMissingPermission(appState) {
                    SettingsActions.refreshPermissions(appState)
                }
            }
        }
    }

    @ViewBuilder
    private func page(_ page: SettingsPage) -> some View {
        switch page {
        case .general: GeneralSettingsPage(appState: appState, onRerunSetup: onRerunSetup)
        case .features: FeaturesSettingsPage(appState: appState)
        case .voice: VoiceSettingsPage(appState: appState)
        case .modelAndKeys: ModelKeysSettingsPage(appState: appState)
        case .privacy: PrivacySettingsPage(appState: appState)
        case .activity: ActivitySettingsPage(appState: appState)
        case .about: AboutSettingsPage(appState: appState)
        }
    }
}

/// Pages, or while searching, the matching pages and settings.
struct SettingsSidebar: View {
    @ObservedObject var navigator: SettingsNavigator
    /// The searchable settings shown for the current provider.
    var entries: [SettingsSearchEntry] = SettingsIndex.all

    private var isSearching: Bool {
        !SettingsSearch.tokens(navigator.searchText).isEmpty
    }

    var body: some View {
        let selection = Binding<SettingsNavigator.SidebarItem?>(
            get: { navigator.sidebarSelection },
            set: { navigator.select($0) }
        )
        List(selection: selection) {
            if isSearching {
                let pages = SettingsSearch.pages(matching: navigator.searchText, in: entries)
                let results = SettingsSearch.results(for: navigator.searchText, in: entries)
                if pages.isEmpty && results.isEmpty {
                    Text("No results for \u{201C}\(navigator.searchText)\u{201D}")
                        .foregroundStyle(.secondary)
                        .selectionDisabled()
                }
                if !results.isEmpty {
                    Section("Settings") {
                        ForEach(results) { entry in
                            SidebarResultRow(entry: entry)
                                .tag(SettingsNavigator.SidebarItem.result(entry.id))
                        }
                    }
                }
                if !pages.isEmpty {
                    Section("Pages") {
                        ForEach(pages) { page in
                            SidebarPageRow(page: page)
                                .tag(SettingsNavigator.SidebarItem.page(page))
                        }
                    }
                }
            } else {
                ForEach(SettingsPage.inSidebar) { page in
                    SidebarPageRow(page: page)
                        .tag(SettingsNavigator.SidebarItem.page(page))
                }
            }
        }
        .listStyle(.sidebar)
        .safeAreaInset(edge: .bottom, spacing: 0) { SidebarVersion(appState: .shared) { navigator.show(.about) } }
    }
}

/// The version, and whether there is a newer one. Opens About.
private struct SidebarVersion: View {
    @ObservedObject var appState: AppState
    let onOpen: () -> Void

    private var news: String? {
        if appState.availableUpdateTag != nil { return "Update available" }
        switch appState.updateStatus {
        case .downloading: return "Updating\u{2026}"
        case .ready: return "Update ready"
        case .installing: return "Restarting\u{2026}"
        case .refused: return "Update refused"
        case .idle, .manual: return UpdateChecker.lastCheckedAt == nil ? nil : "Up to date"
        }
    }

    private var words: String {
        let version = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "dev"
        return "Benson \(version)" + (news.map { " \u{00B7} \($0)" } ?? "")
    }

    var body: some View {
        Button(action: onOpen) {
            Text(words)
                .font(.system(size: 11))
                .foregroundStyle(.secondary)
                .frame(maxWidth: .infinity, alignment: .leading)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .padding(.horizontal, 18)
        .padding(.vertical, 12)
        .help("Version, links and licences")
    }
}

private struct SidebarPageRow: View {
    let page: SettingsPage

    var body: some View {
        Label {
            Text(page.title)
        } icon: {
            SettingsIcon(id: page.lookID)
        }
        .accessibilityLabel(page.title)
    }
}

private struct SidebarResultRow: View {
    let entry: SettingsSearchEntry

    var body: some View {
        Label {
            VStack(alignment: .leading, spacing: 1) {
                Text(entry.title)
                    .lineLimit(2)
                Text(entry.feature?.title ?? entry.page.title)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
        } icon: {
            SettingsIcon(id: entry.feature?.id ?? entry.page.lookID)
        }
        .accessibilityLabel("\(entry.title), in \(entry.feature?.title ?? entry.page.title)")
    }
}
