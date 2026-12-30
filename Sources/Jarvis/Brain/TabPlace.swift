import AppKit

/// "Switch to the second terminal tab", "tab 3", "go to the last tab": a tab called by its place in the row. The same as
/// `TabPlace.cs` on Windows and Linux.
struct TabPlace: Equatable, Sendable {
    enum Place: Equatable, Sendable {
        /// Counted from 1.
        case number(Int)
        case last

        /// Where it is among `count` tabs, from 0. Nil when there are fewer.
        func index(among count: Int) -> Int? {
            let index = switch self { case .number(let number): number - 1; case .last: count - 1 }
            return (0..<count).contains(index) ? index : nil
        }
    }

    let place: Place
    /// What else was said: "terminal", "brave". Empty when the app in front is meant.
    let app: String

    // MARK: - The words

    private static let ordinals = ["first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth"]
    private static let cardinals = ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"]
    private static let small: Set<String> = ["the", "my", "in", "of", "on", "from"]

    /// The place in "first", "3rd" and "last".
    private static func place(in word: String) -> Place? {
        if word == "last" { return .last }
        if let index = ordinals.firstIndex(of: word) { return .number(index + 1) }
        guard ["st", "nd", "rd", "th"].contains(where: word.hasSuffix) else { return nil }
        return counted(String(word.dropLast(2)), isWord: false)
    }

    private static func counted(_ word: String, isWord: Bool = true) -> Place? {
        if isWord, let index = cardinals.firstIndex(of: word) { return .number(index + 1) }
        guard word.count <= 2, let number = Int(word), number > 0 else { return nil }
        return .number(number)
    }

    /// Nil when `command` asks for anything else. Every word that is left over names the app: "the Last Week Tonight tab" is
    /// a tab of that name, as no app is called "week tonight".
    static func asked(_ command: String) -> TabPlace? {
        guard var words = DesktopCommand.bareWords(of: command) else { return nil }
        var goesBack = false
        for count in stride(from: min(5, words.count - 1), through: 1, by: -1) {
            let way = words.prefix(count).joined(separator: " ")
            guard DesktopCommand.ways.contains(way) || way == "open" else { continue }
            goesBack = way.contains("back") || way.hasPrefix("return")
            words.removeFirst(count)
            break
        }
        guard let tab = words.firstIndex(of: "tab") else { return nil }
        words.remove(at: tab)
        var place: Place?
        // "Tab 3", "tab number three"
        if tab < words.count {
            let at = words[tab] == "number" && tab + 1 < words.count ? tab + 1 : tab
            if let number = counted(words[at]) {
                place = number
                words.removeSubrange(tab...at)
            }
        }
        if place == nil, let at = words.firstIndex(where: { Self.place(in: $0) != nil }) { place = Self.place(in: words.remove(at: at)) }
        // "Second to last" is another place, and "back to the last tab" is the one from before.
        guard let place, !words.contains(where: { $0 == "tab" || Self.place(in: $0) != nil }), !(goesBack && place == .last) else { return nil }
        return TabPlace(place: place, app: words.filter { !small.contains($0) }.joined(separator: " "))
    }

    /// The first of `apps` that is meant, front to back. Nil when none goes by the words that were said.
    func app<App>(among apps: [App], name: (App) -> String) -> App? {
        guard !app.isEmpty else { return apps.first }
        let said = app.split(separator: " ")
        return apps.first { item in
            let name = name(item), words = name.lowercased().split { !$0.isLetter && !$0.isNumber }
            return words.starts(with: said) || words.suffix(said.count).elementsEqual(said)
                || app == "terminal" && SafetyGate.isTerminalApp(name) || app == "browser" && SafetyGate.isBrowserApp(name)
        }
    }

    // MARK: - The tabs

    enum Outcome: Equatable, Sendable {
        case shown(title: String)
        /// There are not that many.
        case only(Int)
        /// No row of tabs could be read, or the tab did not come to the front.
        case unknown

        /// Said when there is no such tab.
        var reply: String? {
            guard case .only(let count) = self else { return nil }
            return count == 1 ? "There is only one tab." : "There are only \(count) tabs."
        }
    }

    /// Shows the tab at this place in the window of the app that is in front.
    func show(in app: NSRunningApplication) async -> Outcome {
        let place = place, pid = app.processIdentifier
        guard SafetyGate.isBrowserApp(app.localizedName ?? ""), let bundleID = app.bundleIdentifier else {
            let outcome = await Task.detached(priority: .userInitiated) { AccessibilityEngine.shared.showTab(at: place, of: pid) }.value
            if case .shown = outcome { app.activate() }
            return outcome
        }
        let tabs = await BrowserWindowTabs.read(bundleID, showing: true).filter { $0.window == 1 }
        guard !tabs.isEmpty else { return .unknown }
        guard let index = place.index(among: tabs.count) else { return .only(tabs.count) }
        return await BrowserWindowTabs.select(tabs[index], in: bundleID) == .done ? .shown(title: tabs[index].title) : .unknown
    }
}
