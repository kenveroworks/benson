import Foundation
import os

/// One open tab.
struct BrowserTab: Equatable, Sendable {
    /// Counted from 1. Window 1 is the one in front.
    var window: Int
    var index: Int
    var url: String
    var title: String
    var isActive: Bool
    /// Its name on the debugging port, when the list came from there.
    var portID: String?
    /// The tab in the browser's window, when the list came from there.
    var handle: BrowserWindowTabs.Handle?
    /// Read from the browser's window, which shows no addresses (`BrowserWindowTabs`).
    var isFromWindow: Bool { url.isEmpty && portID == nil }

    init(window: Int, index: Int, url: String, title: String = "", isActive: Bool = false, portID: String? = nil) {
        self.window = window
        self.index = index
        self.url = url
        self.title = title
        self.isActive = isActive
        self.portID = portID
    }
}

/// Which tab is meant: by its number in the list the model saw, by its place, or by its site or title.
enum BrowserTabs {
    /// The list the model last saw, for the question before a tab closes: "Close tab "2"" says nothing to the user.
    static let listed = OSAllocatedUnfairLock<[BrowserTab]>(initialState: [])

    /// The tab that `target` numbers in that list.
    static func numbered(_ target: String) -> BrowserTab? {
        guard let number = number(target.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()) else { return nil }
        let list = listed.withLock { $0 }
        return list.indices.contains(number - 1) ? list[number - 1] : nil
    }

    /// The tab in front.
    static let activeTarget = "active tab"
    static func meansTheOneInFront(_ target: String) -> Bool {
        ["active", "current", activeTarget, "current tab", "this tab"].contains(target.trimmingCharacters(in: .whitespacesAndNewlines).lowercased())
    }

    static func place(window: Int, index: Int) -> String { "window \(window) tab \(index)" }

    enum Pick: Equatable {
        case none
        case one(BrowserTab)
        /// More than one fits. Closing the wrong one can lose what was typed there, so nobody guesses.
        case several([BrowserTab])
    }

    /// The tabs of every window in their order, without the ones on hidden sites.
    static func list(
        windows: [[String]], titles: [[String]] = [], activeURL: String = "", activeIndex: Int = 0, isHidden: (String) -> Bool
    ) -> [BrowserTab] {
        var out: [BrowserTab] = []
        for (w, urls) in windows.enumerated() {
            // Titles are read a moment after the addresses: with another count they belong to other tabs.
            let named = titles.indices.contains(w) && titles[w].count == urls.count ? titles[w] : []
            for (t, url) in urls.enumerated() where !isHidden(url) {
                let isActive = activeIndex > 0 ? (w == 0 && t + 1 == activeIndex) : (!activeURL.isEmpty && url == activeURL)
                out.append(BrowserTab(window: w + 1, index: t + 1, url: url, title: named.isEmpty ? "" : named[t], isActive: isActive))
            }
        }
        return out
    }

    /// The tab `target` means among the ones open now. `listed` is the list the model last saw: a number counts in that
    /// one, and the tab is found again by its address, as closing one tab moves the others along.
    static func pick(_ target: String, now: [BrowserTab], listed: [BrowserTab]) -> Pick {
        let wanted = target.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !wanted.isEmpty else { return .none }
        if meansTheOneInFront(wanted) {
            return now.first(where: \.isActive).map(Pick.one) ?? .none
        }
        if let place = placeNamed(wanted) {
            return now.first { $0.window == place.window && $0.index == place.index }.map(Pick.one) ?? .none
        }
        if let number = number(wanted) {
            let list = listed.isEmpty ? now : listed
            guard list.indices.contains(number - 1) else { return .none }
            return again(list[number - 1], now: now).map(Pick.one) ?? .none
        }
        // "The other X tab": the one in front stays.
        if wanted.hasPrefix("the ") || wanted.hasPrefix("other "), !now.contains(where: { $0.title.lowercased().contains(wanted) }) {
            let isOther = wanted.hasPrefix("other ") || wanted.hasPrefix("the other ")
            var name = wanted
            for word in ["the ", "other "] where name.hasPrefix(word) { name.removeFirst(word.count) }
            for word in [" tab", " tabs"] where name.hasSuffix(word) { name.removeLast(word.count) }
            return pick(name, now: isOther ? now.filter { !$0.isActive } : now, listed: listed)
        }
        let found = named(wanted, in: now)
        if found.isEmpty {
            if wanted.hasSuffix(" tab") { return pick(String(wanted.dropLast(4)), now: now, listed: listed) }
            // A whole line of the list instead of its number.
            if let n = numberOfLine(wanted) { return pick(n, now: now, listed: listed) }
        }
        return found.count > 1 ? .several(found) : found.first.map(Pick.one) ?? .none
    }

    /// The tab a bare name of a site stands for ("close X"): the one in front when it shows that site, else the only one that
    /// does. nil when it could be any of several, or none.
    static func meant(by site: String, called name: String = "", among open: [BrowserTab]) -> BrowserTab? {
        let fitting = open.filter { isOn($0, site: site, called: name) }
        return fitting.first(where: \.isActive) ?? (fitting.count == 1 ? fitting[0] : nil)
    }

    /// What the model is told when several tabs fit. "All" is no way out of not knowing which one.
    static func whichOne(_ several: [BrowserTab], of open: [BrowserTab], asked: String) -> String {
        let inFront = several.first(where: \.isActive).flatMap { open.firstIndex(of: $0) }.map { ": \($0 + 1) is in front, and is meant when the user only named the site" } ?? ""
        return "\(several.count) open tabs match, none closed. Send `close_tab` again with the number of the one that is meant as `target`\(inFront). "
            + "'all \(asked.prefix(40))' closes every one, only for when the user asked for that:"
    }

    /// The best kind of match there is: the address, the site's name ("X" is x.com, not every page with an x in it), a part
    /// of the title that says just that ("Plan - Google Docs"), whole words of the title, and only then any part of either.
    private static func named(_ wanted: String, in tabs: [BrowserTab]) -> [BrowserTab] {
        let joined = wanted.filter { !$0.isWhitespace }
        let phrase = words(wanted)
        let ways: [(BrowserTab) -> Bool] = [
            { isOn($0, site: wanted) },
            { (URL(string: $0.url)?.host?.lowercased().split(separator: ".").dropLast() ?? []).contains { $0 == joined } },
            { isCalled($0, [wanted]) },
            { phrase.count > 2 && words($0.title).contains(phrase) },
            { $0.title.lowercased().contains(wanted) || $0.url.lowercased().contains(wanted) }
        ]
        for way in ways {
            let found = tabs.filter(way)
            if !found.isEmpty { return found }
        }
        return []
    }

    /// The words of a text with one space around each.
    private static func words(_ text: String) -> String { " " + text.lowercased().split { !$0.isLetter && !$0.isNumber }.joined(separator: " ") + " " }

    /// Whether the tab shows a page of `site` ("x.com"), which the user calls `name`. A tab whose address is not known is told
    /// by its title, where nearly every site has a part for its own name: "Home / X", "Inbox - Gmail". A name among other
    /// words says nothing: "SpaceX vs X explained - YouTube".
    static func isOn(_ tab: BrowserTab, site: String, called name: String = "") -> Bool {
        guard tab.isFromWindow else { return SystemToolsEngine.tabURLMatchesHost(tab.url, targetHost: site) }
        let host = site.lowercased().hasPrefix("www.") ? String(site.dropFirst(4)) : site
        guard host.contains("."), !host.contains(" ") else { return false }
        return isCalled(tab, [name, host, RequestedSitePolicy.mainLabel(ofBareDomain: host) ?? ""])
    }

    /// Whether one part of the tab's title says just one of these names. A number in front of it counts messages: "(5) YouTube".
    private static func isCalled(_ tab: BrowserTab, _ names: [String]) -> Bool {
        let names = Set(names.map(NameMatcher.joined)).subtracting([""])
        return NameCatalog.parts(ofTitle: tab.title).contains { part in
            let bare = part.trimmingCharacters(in: .whitespaces)
            return names.contains(NameMatcher.joined(bare)) || names.contains(NameMatcher.joined(String(bare.trimmingPrefix(/\(\d+\+?\)/))))
        }
    }

    /// "3" of `3. [W1] "Home" (example.com)`.
    private static func numberOfLine(_ text: String) -> String? {
        let digits = text.prefix { $0.isNumber }
        let rest = text.dropFirst(digits.count)
        return !digits.isEmpty && digits.count < 4 && rest.hasPrefix(".") ? String(digits) : nil
    }

    /// "all pyramid": every tab `target` fits, or nil when it does not ask for all of them. The last ones come first, as
    /// closing a tab moves the ones after it along.
    static func pickAll(_ target: String, now: [BrowserTab]) -> [BrowserTab]? {
        let wanted = target.trimmingCharacters(in: .whitespacesAndNewlines)
        guard wanted.lowercased().hasPrefix("all ") else { return nil }
        // A tab that is called that: "All my trips".
        if case .one = pick(wanted, now: now, listed: []) { return nil }
        switch pick(String(wanted.dropFirst(4)), now: now, listed: now) {
        case .none: return []
        case .one(let tab): return [tab]
        case .several(let tabs): return tabs.sorted { ($0.window, $0.index) > ($1.window, $1.index) }
        }
    }

    /// A tab from an earlier list, where it is now.
    static func again(_ tab: BrowserTab, now: [BrowserTab]) -> BrowserTab? {
        if let id = tab.portID { return now.first { $0.portID == id } }
        let same = now.filter { $0.url == tab.url && ($0.title == tab.title || $0.title.isEmpty || tab.title.isEmpty) }
        let candidates = same.isEmpty ? now.filter { $0.url == tab.url } : same
        // Tabs only move towards the front when others close, so the nearest one at or before its old place.
        return candidates.min { a, b in
            func distance(_ t: BrowserTab) -> Int {
                abs(t.window - tab.window) * 10_000 + (t.index > tab.index ? 1_000 : 0) + abs(t.index - tab.index)
            }
            return distance(a) < distance(b)
        }
    }

    private static func number(_ text: String) -> Int? {
        let digits = text.hasPrefix("#") ? String(text.dropFirst()) : text.hasPrefix("tab ") ? String(text.dropFirst(4)) : text
        guard let n = Int(digits), n >= 1 else { return nil }
        return n
    }

    private static func placeNamed(_ text: String) -> (window: Int, index: Int)? {
        let words = text.split(separator: " ")
        guard words.count == 4, words[0] == "window", words[2] == "tab", let w = Int(words[1]), let t = Int(words[3]) else { return nil }
        return (w, t)
    }

    /// One line of the list the model reads. The tab in front keeps its whole address, which the address bar shows anyway.
    static func line(_ tab: BrowserTab, number: Int, showsWindow: Bool = true) -> String {
        let whole = tab.isActive && tab.url.count <= 300 && !SafetyGate.containsSecretRawOrDecoded(tab.url)
        let address = whole ? tab.url : SystemToolsEngine.sanitizedTabURL(tab.url)
        let title = tab.title.trimmingCharacters(in: .whitespacesAndNewlines).replacingOccurrences(of: "\n", with: " ")
        let name = title.isEmpty ? address : address.isEmpty ? "\"\(title.prefix(70))\"" : "\"\(title.prefix(70))\" (\(address))"
        return "\(number). \(showsWindow ? "[W\(tab.window)] " : "")\(name)\(tab.isActive ? " *active" : "")"
    }
}

/// Whether the user's own command asks to close a tab, so that Benson does not ask again.
enum TabRequest {
    private static let closing: Set<String> = ["close", "closing", "shut", "kill", "exit", "quit", "remove", "ditch"]

    /// `said`: the user's own words, never page content, a line for each time they spoke. `url` and `title`: of the tab that
    /// would close, as far as they are known.
    static func asksToClose(_ said: String, url: String = "", title: String = "") -> Bool {
        guard let command = AppCloseRequest.lastAboutClosing(said) else { return false }
        let words = OutboundSendPolicy.words(command)
        let verbs = words.indices.filter { i in
            closing.contains(words[i]) || (words[i] == "rid" && i > 0 && ["get", "getting"].contains(words[i - 1]))
        }
        guard !verbs.isEmpty, !verbs.contains(where: { OutboundSendPolicy.isHeldBack(words, at: $0) }) else { return false }
        if words.contains(where: ["tab", "tabs", "page", "pages", "site", "sites", "website", "websites"].contains) { return true }
        let host = URL(string: url.contains("://") ? url : "https://\(url)")?.host
        // The model often gives the tab's title: "close X" and "Home / X".
        if let verb = verbs.first, isNamed(Array(words[(verb + 1)...]), title: title.isEmpty ? url : title, host: host) { return true }
        guard let host else { return false }
        return SafetyGate.hostMatchesAllowed(host, allowedWebHosts: RequestedSitePolicy.spokenNameEntries(from: command))
    }

    /// Whether what was said behind "close" is, whole, the name of the tab's site or one of the names in its title.
    private static func isNamed(_ said: [String], title: String, host: String?) -> Bool {
        guard let words = DesktopCommand.bareWords(of: said.joined(separator: " ")) else { return false }
        let name = NameMatcher.joined(words.drop { ["of", "the", "my", "that"].contains($0) }.joined())
        guard !name.isEmpty else { return false }
        return host.flatMap(RequestedSitePolicy.mainLabel(ofBareDomain:)) == name
            || !title.contains("://") && NameCatalog.names(inTitle: title).contains { NameMatcher.joined($0) == name }
    }
}
