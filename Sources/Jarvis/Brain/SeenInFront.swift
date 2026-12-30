import Foundation

/// What was in front lately, by its title. "Switch back to Claude" means the later one when a window and a tab of the
/// browser both go by that name. It stays on this Mac, in memory. The same as `SeenInFront.cs` on Windows and Linux.
struct SeenInFront: Sendable {
    private static let most = 80

    private struct Seen: Sendable {
        let isPage: Bool, title: String
    }
    /// The last one is in front now.
    private var all: [Seen] = []

    mutating func note(app: String, title: String) {
        let title = title.trimmingCharacters(in: .whitespacesAndNewlines), isPage = SafetyGate.isBrowserApp(app)
        guard !title.isEmpty else { return }
        all.removeAll { $0.isPage == isPage && $0.title == title }
        all.append(Seen(isPage: isPage, title: title))
        if all.count > Self.most { all.removeFirst(all.count - Self.most) }
    }

    /// Whether a page was in front later than a window. Nil when neither was.
    func wasPageLater(_ page: (String) -> Bool, than window: (String) -> Bool) -> Bool? {
        all.last { $0.isPage ? page($0.title) : window($0.title) }?.isPage
    }
}
