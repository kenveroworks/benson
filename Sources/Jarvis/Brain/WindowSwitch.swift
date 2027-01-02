import AppKit
import Foundation
import os

/// "Switch back to Claude" while Claude runs in a terminal window: which open window is meant, by the names in its title.
/// "Open" and "go to" ask for the app or the site itself first. "Go to" is only looked at here when a program of that name
/// runs in a terminal at that moment: then it is there already, and the site would be something else.
enum WindowSwitch {
    typealias Window = NativeOSTools.WindowSummary

    /// What runs in terminals now (`TerminalPrograms`). Tests replace it.
    static let programs = OSAllocatedUnfairLock<@Sendable () -> Set<String>>(initialState: { TerminalPrograms.names() })

    struct Match: Equatable, Sendable {
        let window: Window
        /// What it goes by, as its title has it.
        let name: String
        let next: Next
        /// It was called by the name of its app.
        var isApp = false
        /// The command asks for nothing else.
        var isAll: Bool { next == .nothing }
    }

    /// What comes behind the name.
    enum Next: Equatable, Sendable {
        case nothing
        /// Another step: "and ask it how far it is".
        case step
        /// Anything else, and it may say that the window is wanted later: "after I have sent this".
        case unclear
    }

    // MARK: - The words

    /// Behind a name, these say that the page in the browser is meant.
    private static let pages: Set<String> = ["tab", "page", "site", "website", "webpage", "browser"]
    private static let longestName = 6
    /// Shorter names are in too many titles.
    private static let fewestLetters = 3

    /// The words that follow "switch to", "go back to", "take me back to" at the start of `words`. Nil when it starts with
    /// anything else. `runs`: it was "go to", and what follows runs in a terminal.
    private static func following(_ words: [String]) -> (rest: [String], turns: Bool, runs: Bool)? {
        for count in stride(from: min(5, words.count - 1), through: 1, by: -1) {
            let way = Array(words.prefix(count)), turns = SwitchBackCommand.turning.contains(way[0])
            guard DesktopCommand.ways.contains(way.joined(separator: " ")) else { continue }
            var rest = Array(words.dropFirst(count))
            if rest.count > 1, ["the", "my", "that", "our"].contains(rest[0]) { rest.removeFirst() }
            if turns || way.contains("back") || way[0] == "return" { return (rest, turns, false) }
            if runsInATerminal(rest) { return (rest, true, true) }
        }
        return nil
    }

    private static func runsInATerminal(_ rest: [String]) -> Bool {
        let said = (1...3).filter { $0 <= rest.count }.map { NameMatcher.joined(rest.prefix($0).joined()) }.filter { $0.count >= fewestLetters }
        guard !said.isEmpty else { return false }
        return !programs.withLock { $0 }().isDisjoint(with: said)
    }

    /// The window as the model is told of it. A terminal rarely says which program runs in it, and the model then looks for the
    /// site of that name although the right window is in front.
    static func label(_ target: SpeculativeTarget) -> String {
        guard case .window(_, let name, let app) = target, SafetyGate.isTerminalApp(app), runsInATerminal(name.split(separator: " ").map(String.init)) else { return target.displayLabel }
        return "\(target.displayLabel), in which \(name.prefix(60)) is running (this is the one the user means, also when nothing on screen says its name)"
    }

    static func begins(_ command: String) -> Bool { following(DesktopCommand.withoutLeadIn(command)) != nil }

    /// "Go to Claude": the app or the site of that name first. An open window counts when there is none (`openClosestName`).
    static func goesThere(_ command: String) -> Bool {
        let words = DesktopCommand.withoutLeadIn(command)
        return (1...5).contains { $0 < words.count && DesktopCommand.ways.contains(words.prefix($0).joined(separator: " ")) }
    }

    /// The words behind "switch back to", for what is not an open window.
    static func rest(of command: String) -> String? { following(DesktopCommand.withoutLeadIn(command))?.rest.joined(separator: " ") }

    /// Whether `command` asks for nothing but the window that came forward as `name` while it was being said. The last
    /// words may spell the name in another way.
    static func isAll(_ command: String, name: String) -> Bool {
        guard let rest = DesktopCommand.bareWords(of: command).flatMap(following)?.rest else { return false }
        return SpokenPlaces.withoutKind(rest.joined(separator: " ")).split(separator: " ").count <= max(1, name.split(separator: " ").count)
    }

    /// What comes behind the first `count` words of `command`.
    private static func next(in command: String, behind count: Int) -> Next {
        func isInWord(_ character: Character) -> Bool { character.isLetter || character.isNumber || character == "'" }
        var rest = command[...]
        for _ in 0..<count { rest = rest.drop { !isInWord($0) }.drop(while: isInWord) }
        while true {
            let gap = rest.prefix { !isInWord($0) }, word = rest.dropFirst(gap.count).prefix(while: isInWord).lowercased()
            if word.isEmpty { return .nothing }
            if ["and", "then"].contains(word) || gap.contains(where: ".!?".contains) { return .step }
            guard SpokenPlaces.kinds.contains(word) else { return .unclear }
            rest = rest.dropFirst(gap.count + word.count)
        }
    }

    /// For the model, when only it can tell whether the window is wanted now.
    static func note(_ match: Match) -> String {
        "\"\(match.name.prefix(60))\" is what an open window of \(match.window.appName) goes by. When the user wants it, now or later, bring it forward with focus_window. Do not open an app or a site of that name."
    }

    // MARK: - The window

    private static func names(of window: Window) -> [String] { NameCatalog.windows([window]).map(\.name) }

    /// The windows that may be meant: not the one in front. "Go back to messages" on a website can be a part of that site,
    /// so then only the app that was used just before counts.
    private static func behind(_ open: [Window], front: pid_t?, turns: Bool) -> [Window] {
        let inFront = open.first { $0.pid == front }
        let others = open.filter { $0.windowID != inFront?.windowID }
        guard !turns, SafetyGate.isBrowserApp(inFront?.appName ?? ""), let last = others.first(where: { $0.pid != front }) else { return others }
        return others.filter { $0.pid == last.pid }
    }

    /// The window that `command` switches to first. `open`: front to back, so the one used last comes first.
    /// - Parameter isOver: the user is done speaking. Before that the last word may be half of one, and a name counts only
    ///   once another word has begun that cannot belong to it.
    static func window(in command: String, open: [Window], front: pid_t?, isOver: Bool) -> Match? {
        let asked = DesktopCommand.withoutLeadIn(command), words = (isOver ? DesktopCommand.bareWords(of: command) : nil) ?? asked
        guard let (rest, turns, runs) = following(words) else { return nil }
        let before = DesktopCommand.split(command).count - asked.count + words.count - rest.count
        // Who is asked to go to it and is there already stays.
        let windows = runs ? open.filter { SafetyGate.isTerminalApp($0.appName) } : behind(open, front: front, turns: turns)
        for length in stride(from: min(longestName, rest.count), through: 1, by: -1) {
            let said = NameMatcher.joined(rest.prefix(length).joined())
            guard said.count >= fewestLetters else { continue }
            // Some terminals show only what the program is busy with: then it is the one that was used last.
            guard let window = windows.first(where: { goesBy(said, $0) }) ?? (runs && runsInATerminal([said]) ? windows.first : nil) else { continue }
            // The browser was used after any such window, and shows a page of that name: that one is meant.
            let isApp = NameMatcher.joined(window.appName) == said
            // An app that is in front already stays as it is.
            guard isApp ? window.pid != front : !SafetyGate.isBrowserApp(window.appName) else { return nil }
            let after = Array(rest.dropFirst(length))
            if let next = after.first {
                if ["in", "on"].contains(next) || pages.contains(where: { isOver ? $0 == next : $0.hasPrefix(next) }) { return nil }
            }
            if !isOver {
                guard !after.isEmpty else { return nil }
                let soFar = NameMatcher.joined(rest.joined())
                let longer = windows.flatMap(names) + NameCatalog.instantSites + NameCatalog.moreSites.map(\.name)
                if longer.contains(where: { NameMatcher.joined($0).hasPrefix(soFar) }) { return nil }
            }
            let name = names(of: window).first { NameMatcher.joined($0) == said } ?? rest.prefix(length).joined(separator: " ")
            let isAll = after.allSatisfy(SpokenPlaces.kinds.contains)
            return Match(window: window, name: name, next: isAll ? .nothing : next(in: command, behind: before + length), isApp: isApp)
        }
        return nil
    }

    private static func goesBy(_ said: String, _ window: Window) -> Bool {
        // What page a browser shows only tells that the page is meant.
        let names = SafetyGate.isBrowserApp(window.appName) ? [window.appName] + NameCatalog.names(inTitle: window.title) : names(of: window)
        return names.contains { NameMatcher.joined($0) == said }
    }

    // MARK: - A name that was heard wrong

    /// Only what is open is chosen from, and a wrong window is put right with one word, so less is needed than for a link.
    static let needed = 0.68
    static let lead = 0.10

    /// "Switch back to clone": the open window whose name clearly sounds like it. `known`: the apps and sites there are. One
    /// that has exactly that name, or sounds much more like it, is meant instead.
    static func closest(to command: String, open: [Window], front: pid_t?, known: [NamedThing]) -> Match? {
        guard let step = SpokenPlaces.steps(of: command).first, let words = DesktopCommand.bareWords(of: step), let (rest, turns, _) = following(words),
              rest.count <= 5, !rest.contains(where: pages.contains) else { return nil }
        let heard = SpokenPlaces.withoutKind(rest.joined(separator: " ")), said = NameMatcher.joined(heard)
        guard said.count >= fewestLetters, !SpokenPlaces.isKnownName(heard), !known.contains(where: { NameMatcher.joined($0.name) == said }) else { return nil }
        let sounds = SoundMatch.pronunciations(of: heard)
        func likeness(_ name: String) -> Double { NameMatcher.likeness(said, sounds, name) }

        let windows = behind(open, front: front, turns: turns).map { window in
            (window: window, best: names(of: window).map { (name: $0, score: likeness($0)) }.max { $0.score < $1.score })
        }
        // The name was heard right, and the other words say which one is meant: "my first terminal".
        let parts = heard.split(separator: " ").map(String.init)
        func isPart(_ name: String) -> Bool {
            let name = NameMatcher.joined(name)
            return name.count >= fewestLetters && parts.indices.contains { from in
                (from..<parts.count).contains { to in to - from + 1 < parts.count && NameMatcher.joined(parts[from...to].joined()) == name }
            }
        }
        guard !windows.contains(where: { names(of: $0.window).contains(where: isPart) }) else { return nil }
        guard let top = windows.compactMap(\.best).max(by: { $0.score < $1.score }), top.score >= needed,
              let window = windows.first(where: { names(of: $0.window).contains { NameMatcher.joined($0) == NameMatcher.joined(top.name) } })?.window else { return nil }
        let others = windows.filter { !names(of: $0.window).contains { NameMatcher.joined($0) == NameMatcher.joined(top.name) } }.compactMap(\.best?.score)
        guard top.score - (others.max() ?? 0) >= lead,
              !known.contains(where: { NameMatcher.joined($0.name) != NameMatcher.joined(top.name) && likeness($0.name) >= top.score + lead }) else { return nil }
        let before = DesktopCommand.split(command).count - DesktopCommand.withoutLeadIn(command).count
        return Match(
            window: window, name: top.name,
            next: SpokenPlaces.steps(of: command).count == 1 ? .nothing : next(in: command, behind: before + DesktopCommand.withoutLeadIn(step).count)
        )
    }

    // MARK: - A tab of that name

    /// A tab in the back of the browser in front can go by the name as well as the window `match` does. "Back" means the one
    /// that was in front later, and the tab when neither was: it is nearer. Its place among `tabs`, nil for the window.
    static func tab(in command: String, besides match: Match, tabs: [(title: String, isShown: Bool)], seen: SeenInFront) -> Int? {
        guard !match.isApp, let step = SpokenPlaces.steps(of: command).first,
              let (rest, _, runs) = following(DesktopCommand.bareWords(of: step) ?? DesktopCommand.withoutLeadIn(step)), !runs else { return nil }
        let heard = SpokenPlaces.withoutKind(rest.joined(separator: " ")), said = NameMatcher.joined(heard), called = NameMatcher.joined(match.name)
        let sounds = SoundMatch.pronunciations(of: heard)
        let enough = max(needed, NameMatcher.likeness(said, sounds, match.name))
        func isPage(_ title: String) -> Bool {
            NameCatalog.names(inTitle: title).contains { NameMatcher.joined($0) == called || NameMatcher.likeness(said, sounds, $0) >= enough }
        }
        func isWindow(_ title: String) -> Bool { NameCatalog.names(inTitle: title).contains { NameMatcher.joined($0) == called } }
        // Somebody who looks at such a page already wants the window.
        guard !tabs.contains(where: { $0.isShown && isPage($0.title) }), let at = tabs.firstIndex(where: { isPage($0.title) }),
              seen.wasPageLater(isPage, than: isWindow) != false else { return nil }
        return at
    }
}

/// The open windows as they were a moment ago, for the words that are still being said: reading them takes too long to wait
/// for on the main thread.
@MainActor
final class OpenWindowsNow {
    static let shared = OpenWindowsNow()
    private static let maxAge = 4.0

    private var list: [WindowSwitch.Window] = []
    /// Those of the browser in front, read together with the windows.
    private(set) var tabs: [(title: String, isShown: Bool)] = []
    private var readAt = -Double.infinity
    private var isReading = false

    /// Nil when they are not known yet: they are being read, and the next word asks again.
    func current() -> [WindowSwitch.Window]? {
        if ProcessInfo.processInfo.systemUptime - readAt < Self.maxAge { return list }
        guard !isReading else { return nil }
        isReading = true
        Task {
            async let titles = Self.tabsInFront()
            (list, tabs) = await (Self.read(), titles)
            (readAt, isReading) = (ProcessInfo.processInfo.systemUptime, false)
        }
        return nil
    }

    private static func tabsInFront() async -> [(title: String, isShown: Bool)] {
        guard let front = NSWorkspace.shared.frontmostApplication, SafetyGate.isBrowserApp(front.localizedName ?? ""), let bundleID = front.bundleIdentifier else { return [] }
        return await BrowserWindowTabs.read(bundleID, showing: false).filter { $0.window == 1 }.map { ($0.title, $0.isActive) }
    }

    /// Those on this desktop, front to back, then those elsewhere. Without what is hidden from Benson.
    static func read() async -> [WindowSwitch.Window] {
        let state = AppState.shared, privacy = state.enablePrivacyShield, hidden = privacy ? state.excludedAppNameSet() : []
        return await Task.detached(priority: .userInitiated) {
            (NativeOSTools.listWindows(excludedAppNames: hidden, privacyShieldEnabled: privacy, limit: 60)
                + NativeOSTools.windowsElsewhere(excludedAppNames: hidden, privacyShieldEnabled: privacy)).filter {
                !privacy || !PrivacyAppPolicy.isPrivacyBlocked(appName: $0.title, bundleID: $0.bundleID, userExcludedApps: hidden)
            }
        }.value
    }
}
