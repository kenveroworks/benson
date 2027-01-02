import SwiftUI

/// Which page the Settings window shows, the sidebar search, and which pages show what is behind their
/// Advanced card. Kept outside the window's views so the page survives closing and reopening the window.
@MainActor
final class SettingsNavigator: ObservableObject {
    enum SidebarItem: Hashable {
        case page(SettingsPage)
        case result(String)
    }

    @Published var page: SettingsPage = .general
    /// The feature whose own page is open, on top of the cards.
    @Published private(set) var feature: SettingsFeature?
    @Published var sidebarSelection: SidebarItem? = .page(.general)
    @Published var searchText: String = ""
    @Published private(set) var expandedPages: Set<SettingsPage> = []
    /// The row a search result points at; the page scrolls to it once and clears it.
    @Published var scrollTarget: String?
    /// The row briefly tinted after a search result opens it.
    @Published private(set) var highlightedID: String?

    /// The row whose own window is to open too. The page does that once and clears it.
    @Published var opensID: String?

    private var highlightTask: Task<Void, Never>?

    func show(_ page: SettingsPage) {
        self.page = page
        feature = nil
        expandedPages.remove(page)
        // About is not in the sidebar.
        sidebarSelection = page == .about ? nil : .page(page)
    }

    func open(_ feature: SettingsFeature) {
        show(.features)
        self.feature = feature
    }

    /// Opens the page that holds `entry`, or what is behind its Advanced card when the row lives there, and
    /// scrolls to and briefly highlights the row.
    func reveal(_ entry: SettingsSearchEntry, opens: Bool = false) {
        page = entry.page
        feature = entry.feature
        opensID = opens ? entry.id : nil
        if entry.isAdvanced {
            expandedPages.insert(entry.page)
        } else {
            expandedPages.remove(entry.page)
        }
        sidebarSelection = .result(entry.id)
        scrollTarget = entry.id
        highlightedID = entry.id
        highlightTask?.cancel()
        highlightTask = Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: 1_800_000_000)
            guard !Task.isCancelled else { return }
            withAnimation(.easeOut(duration: 0.4)) {
                self?.highlightedID = nil
            }
        }
    }

    func select(_ item: SidebarItem?) {
        guard let item else { return }
        switch item {
        case .page(let page):
            show(page)
        case .result(let id):
            if let entry = SettingsIndex.entry(withID: id) {
                reveal(entry)
            }
        }
    }

    func isAdvancedExpanded(_ page: SettingsPage) -> Bool {
        expandedPages.contains(page)
    }

    func setAdvancedExpanded(_ page: SettingsPage, _ expanded: Bool) {
        if expanded {
            expandedPages.insert(page)
        } else {
            expandedPages.remove(page)
        }
    }

    func searchChanged() {
        if SettingsSearch.tokens(searchText).isEmpty {
            sidebarSelection = page == .about ? nil : .page(page)
        }
    }
}
