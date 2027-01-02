import AppKit
import WebKit

/// The tasks that Benson does in its own browser while the user goes on with something else.
@MainActor
final class ErrandDesk: ObservableObject {
    static let shared = CommandLine.arguments.contains("--mcp") ? forMCP() : ErrandDesk()

    /// For a coding agent (`--mcp`), which runs in a process beside the app. Two processes can't share one browser's files, and
    /// an agent from outside has no business where the user signed in for Benson. So this one is kept in memory: the user can
    /// sign in by hand in its window, and that ends with the client.
    static func forMCP(agent: @escaping () -> String? = { ErrandPage.agent() }) -> ErrandDesk {
        let store = WKWebsiteDataStore.nonPersistent()
        let desk = ErrandDesk(defaults: nil, agent: agent, store: { store })
        // The client reads how it went. Only a question is for the user, and then they have to look at the card.
        desk.tell = { if $0.isAsking { JarvisOrchestrator.shared.backgroundTaskHasNews($0) } }
        return desk
    }

    /// Each has a web page open, which takes memory.
    static let maxWorking = 3
    static let maxShown = 5
    /// The hosts where the user signed in or helped.
    private static let personalKey = "backgroundBrowserPersonalHosts"
    /// Written by earlier versions: only the end of those hosts, such as "example.com".
    private static let olderKey = "backgroundBrowserPersonalSites"

    /// Oldest first.
    @Published private(set) var errands: [Errand] = []
    /// The one whose page shows in the corner. The others are a line each.
    @Published var frontID: UUID?
    /// The one whose page the user has open in a window.
    @Published private(set) var openID: UUID?

    /// Nil: the personal hosts are only kept in memory.
    private let defaults: UserDefaults?
    private var personalInMemory: [String] = []
    private let agent: () -> String?
    private let store: @MainActor () -> WKWebsiteDataStore
    /// Shows and hides the cards. Nil in tests.
    var show: (@MainActor (ErrandDesk) -> Void)? = { ErrandCards.shared.show($0) }
    /// It asks something, or is over.
    var tell: (@MainActor (Errand) -> Void)? = { JarvisOrchestrator.shared.backgroundTaskHasNews($0) }

    init(defaults: UserDefaults? = .standard, agent: @escaping () -> String? = { ErrandPage.agent() },
         store: @escaping @MainActor () -> WKWebsiteDataStore = { WKWebsiteDataStore(forIdentifier: ErrandPage.storeID) }) {
        (self.defaults, self.agent, self.store) = (defaults, agent, store)
    }

    // MARK: - Starting one

    enum Start: Equatable { case started(String), tooMany, unavailable }

    /// What the rest of Benson gives it.
    struct Means {
        var ask: @MainActor (_ turns: [SideRequest.Turn]) async throws -> String
        var refusal: @MainActor (URL) -> String?
        var limit: @MainActor () -> String? = { nil }
        var log: @MainActor (String) -> Void = { _ in }
    }

    @discardableResult
    func start(name: String?, task: String, url: URL?, rules: ErrandRules, means: Means) -> Start {
        guard errands.filter({ !$0.state.isOver }).count < Self.maxWorking else { return .tooMany }
        guard let agent = agent() else { return .unavailable }
        while errands.count >= Self.maxShown, let old = errands.first(where: { $0.state.isOver }) { close(old) }
        let page = ErrandPage(agent: agent, store: store(), refusal: means.refusal)
        let errand = Errand(name: title(name, task), task: task, page: page, rules: rules, needs: .init(
            ask: means.ask,
            personalHost: { [weak self] host in
                guard let self else { return host }
                return self.personalHost(host)
            },
            limit: means.limit, explain: SideRequest.explain, log: means.log,
            changed: { [weak self] in self?.changed($0) }
        ))
        page.wentTo = { [weak self, weak errand] url in
            guard let self, let errand, self.openID == errand.id, self.isInHand else { return }
            self.isPersonalNow(url)
        }
        errands.append(errand)
        // One that asks something keeps the picture until it has its answer.
        if front?.isAsking != true { frontID = errand.id }
        show?(self)
        errand.start(at: url)
        return .started(errand.name)
    }

    /// Short enough for the card, and no two alike.
    private func title(_ name: String?, _ task: String) -> String {
        let said = (name ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let base = String((said.isEmpty ? task : said).split(whereSeparator: \.isWhitespace).joined(separator: " ").prefix(40))
        guard find(base) != nil else { return base }
        return (2...).lazy.map { "\(base) \($0)" }.first { self.find($0) == nil } ?? base
    }

    // MARK: - Finding one

    var front: Errand? { errands.first { $0.id == frontID } }

    /// The one of that name. Without a name, the only one there is.
    func find(_ name: String?) -> Errand? {
        let wanted = SkillText.words(name ?? "")
        guard !wanted.isEmpty else { return errands.count == 1 ? errands[0] : nil }
        return errands.last { SkillText.words($0.name) == wanted }
    }

    /// For the model, or nil when there are none. Only what Benson knows itself: what a task found was written by others.
    func note(at now: Date = Date()) -> String? {
        guard !errands.isEmpty else { return nil }
        return "BACKGROUND TASKS: " + errands.map { "\($0.name) (\($0.progress(at: now)))" }.joined(separator: ", ")
    }

    /// The last one whose card went away, and how it stood then.
    private(set) var lastClosed: (name: String, how: String)?

    /// Where none is of that name.
    var whatIsThere: String {
        note() ?? "none is running" + (lastClosed.map { ". The last one, \($0.name), \($0.how)" } ?? "")
    }

    /// What is asked at this moment, if anything is.
    var question: String? { errands.first(where: \.isAsking).map { "\($0.id) \($0.words)" } }

    /// Their pages, without the one that the user has open in a window.
    var hosted: [WKWebView] { errands.filter { $0.id != openID }.map(\.page.view) }

    // MARK: - What happens to them

    private func changed(_ errand: Errand) {
        guard errands.contains(where: { $0.id == errand.id }) else { return }
        if errand.isAsking, front?.isAsking != true { frontID = errand.id }
        if errand.state != .working { tell?(errand) }
        show?(self)
    }

    func close(_ errand: Errand) {
        switch errand.state {
        case .working, .asking: lastClosed = (errand.name, "was closed while it was still at work")
        case .done: lastClosed = (errand.name, "was done, and its card is closed")
        case .stopped: lastClosed = (errand.name, "had stopped, and its card is closed")
        }
        errand.stop()
        if openID == errand.id { letGo() }
        errands.removeAll { $0.id == errand.id }
        errand.page.close()
        if frontID == errand.id { frontID = (errands.last { $0.isAsking } ?? errands.last { !$0.state.isOver } ?? errands.last)?.id }
        show?(self)
    }

    /// Benson was turned off.
    func stopAll() {
        for errand in errands { errand.stop() }
    }

    var isAtWork: Bool { errands.contains { !$0.state.isOver } }

    /// The user said "stop". What is still at work ends and its card goes, and an answer that is there stays. How many they were.
    func stopWorking() -> Int {
        let working = errands.filter { !$0.state.isOver }
        for errand in working { close(errand) }
        return working.count
    }

    // MARK: - The user's own hand in it

    private var isInHand = false

    /// The page opens in a window that the user can work in, and the task waits.
    func open(_ errand: Errand) {
        if let openID, openID != errand.id { letGo() }
        openID = errand.id
        errand.isHeld = true
        isInHand = false
    }

    /// The user pressed or typed something in the open page. From then on it may show what is only theirs.
    func userDidSomething() {
        guard let errand = errands.first(where: { $0.id == openID }) else { return }
        isInHand = true
        // The page under their hand, and not one that is on its way.
        if let url = errand.page.shown ?? errand.page.view.url { isPersonalNow(url) }
    }

    func letGo() {
        errands.first { $0.id == openID }?.isHeld = false
        openID = nil
        isInHand = false
    }

    private var personal: [String] { defaults.map { $0.stringArray(forKey: Self.personalKey) ?? [] } ?? personalInMemory }
    private var older: [String] { defaults?.stringArray(forKey: Self.olderKey) ?? [] }
    var hasPersonal: Bool { !personal.isEmpty || !older.isEmpty }

    /// Nil when the user never did anything there, else the host that what it shows may go to, with all below it. A sign-in
    /// can count for the hosts beside it too, so what those show is taken for the user's as well, and stays on each of them.
    func personalHost(_ host: String) -> String? {
        if let theirs = personal.filter({ ErrandRules.isPart(host, of: $0) }).min(by: { $0.count < $1.count }) { return theirs }
        return (older + personal.map(ErrandRules.site)).contains(ErrandRules.site(host)) ? RequestedSitePolicy.canonical(host) : nil
    }

    func isPersonal(_ host: String) -> Bool { personalHost(host) != nil }

    private func isPersonalNow(_ url: URL) {
        guard let host = url.host.map(RequestedSitePolicy.canonical), !host.isEmpty, !personal.contains(where: { ErrandRules.isPart(host, of: $0) }) else { return }
        let hosts = (personal + [host]).sorted()
        if let defaults { defaults.set(hosts, forKey: Self.personalKey) } else { personalInMemory = hosts }
    }

    /// Signs out everywhere: its cookies and all that pages have kept.
    func clear() async {
        for errand in errands { close(errand) }
        await store().removeData(ofTypes: WKWebsiteDataStore.allWebsiteDataTypes(), modifiedSince: .distantPast)
        for key in [Self.personalKey, Self.olderKey] { defaults?.removeObject(forKey: key) }
        personalInMemory = []
        objectWillChange.send()
    }
}

extension Errand {
    var isAsking: Bool { if case .asking = state { return true } else { return false } }

    var stateName: String {
        switch state {
        case .working: return "working"
        case .asking(_, let yesNo): return yesNo ? "waits for a yes or no in its window" : "asks the user something"
        case .done: return "done"
        case .stopped: return "stopped"
        }
    }

    /// The same with how far it is, for the model.
    func progress(at now: Date) -> String {
        guard state == .working else { return stateName }
        let kept = isKept(at: now).map { ", has waited \($0.seconds) s for \($0.by.rawValue)" } ?? ""
        return "\(stateName) for \(clock(at: now)) min, looked at \(looks) page\(looks == 1 ? "" : "s")\(kept)"
    }

    /// What it says about itself. A task that hears nothing for a while says that too, or it would look dead.
    func words(at now: Date) -> String {
        words + (isKept(at: now).map { ", waiting for \($0.by.rawValue)" } ?? "")
    }

    /// What it says about itself, the page's words included.
    var words: String {
        switch state {
        case .working: return note
        case .asking(let question, _): return question
        case .done(let text), .stopped(let text): return text
        }
    }
}
