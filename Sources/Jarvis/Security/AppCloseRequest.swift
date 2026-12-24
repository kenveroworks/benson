import Foundation

/// Whether the user's own words ask to close an app. Text on a page can ask for that too, so only these words settle it.
/// Names are often misheard ("close what's up"), so any request to close something that is not a tab or a page will do:
/// closing is gentle, and the app asks about unsaved work itself. A browser can hold many pages, so it has to be named or
/// in front.
enum AppCloseRequest {
    private static let closing: Set<String> = ["close", "closing", "shut", "kill", "exit", "quit", "quitting", "remove", "ditch", "leave"]
    /// "Close that", said about what is in front.
    private static let pointing: Set<String> = ["that", "this", "it", "them", "those", "these", "app", "application", "window", "windows"]
    private static let pageWords: Set<String> = ["tab", "tabs", "page", "pages", "site", "sites", "website", "websites"]
    /// Parts of app names that name no app by themselves.
    private static let commonParts: Set<String> = ["app", "browser", "desktop", "google", "microsoft", "apple", "adobe", "studio", "visual", "the", "for", "pro"]

    /// `command`: the user's current words, never page content. `frontApp`: the app in front as the step runs.
    static func asks(_ command: String, toClose app: String, frontApp: String) -> Bool {
        let words = OutboundSendPolicy.words(command)
        // "Not that one, close it": the "not" belongs to the words before the comma.
        var isAsked = false
        var isApp = false
        var pointsAtIt = false
        for clause in command.components(separatedBy: CharacterSet(charactersIn: ",.;!?:\n")) {
            let said = OutboundSendPolicy.words(clause)
            for i in said.indices {
                guard closing.contains(said[i]) || (said[i] == "rid" && i > 0 && ["get", "getting"].contains(said[i - 1])) else { continue }
                if OutboundSendPolicy.isHeldBack(said, at: i) { return false }
                isAsked = true
                let what = said[(i + 1)...].prefix(3)
                guard !what.isEmpty, !what.contains(where: pageWords.contains) else { continue }
                if what.contains(where: pointing.contains) {
                    pointsAtIt = true
                } else if !["leave", "remove"].contains(said[i]) {
                    // "Leave a comment" closes nothing.
                    isApp = true
                }
            }
        }
        guard isAsked else { return false }
        if names(app, in: words) { return true }
        if pointsAtIt, app.caseInsensitiveCompare(frontApp) == .orderedSame { return true }
        return isApp && !SafetyGate.isBrowserApp(app)
    }

    private static func names(_ app: String, in words: [String]) -> Bool {
        let parts = OutboundSendPolicy.words(app)
        guard !parts.isEmpty else { return false }
        if parts.contains(where: { $0.count > 2 && !commonParts.contains($0) && words.contains($0) }) { return true }
        // What people call it: "iMessage", "VS Code", "WhatsApp" heard as two words.
        for i in words.indices {
            for said in [words[i], words[i...].prefix(2).joined(separator: " ")] {
                if case .app(let known)? = WakeAndSTTManager.resolveSiteOrAppTarget(for: said), known.caseInsensitiveCompare(app) == .orderedSame { return true }
                if NameMatcher.joined(said) == NameMatcher.joined(app) { return true }
            }
        }
        return false
    }
}
