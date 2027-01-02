import Foundation

/// A hint about something Benson can do. The first two stand small under a reply, at the moment when they would have helped. The
/// others are one line under the bar while the user waits for a task (`Tips.idea`).
enum Tip: String, CaseIterable, Sendable {
    /// The browser in the corner, which leaves the screen to its user.
    case background
    /// Balanced instead of Fast.
    case balanced
    case ramble
    /// A file on the bar.
    case drop
    case toDo
    /// "Watch me do this".
    case watch
    case guide
    case image
    case miniApp
    case schedule
    /// Benson says when something has happened.
    case wait
    case phone

    var text: String {
        switch self {
        case .background: return "Tip: say \u{201C}in the background\u{201D} and keep working."
        case .balanced: return "Tip: you\u{2019}re on Fast. Balanced thinks a little before each step and gets more right."
        case .ramble: return "Say \u{201C}ramble mode\u{201D} and think out loud. I\u{2019}ll sum it up."
        case .drop: return "Drop a file on my bar, then ask about it."
        case .toDo: return "Say \u{201C}add invoices to my list\u{201D}."
        case .watch: return "Say \u{201C}watch me do this\u{201D} once. Next time, I\u{2019}ll do it."
        case .guide: return "Say \u{201C}guide me through this\u{201D}. I\u{2019}ll show you where to click."
        case .image: return "Say \u{201C}make an image of...\u{201D} and then what you want."
        case .miniApp: return "Say \u{201C}make me a timer\u{201D}. You get your own little app."
        case .schedule: return "Say \u{201C}every weekday at 9, open my mail\u{201D}."
        case .wait: return "Say \u{201C}tell me when this download is done\u{201D}."
        case .phone: return "Use me from your phone."
        }
    }

    /// Its button, when it can be followed on the spot.
    var button: String? {
        switch self {
        case .balanced: return "Switch to Balanced"
        case .phone: return "Show me"
        default: return nil
        }
    }

    /// It stands under the bar while Benson works, and not under a reply.
    var isIdea: Bool { self != .background && self != .balanced }
}

/// How a task ended, as far as a tip depends on it.
struct TaskEnd: Equatable, Sendable {
    enum How: Sendable {
        case done
        /// The user stopped it halfway.
        case stopped
        /// It got no further by itself.
        case stuck
    }

    var how: How
    var seconds = 0.0
    /// See `WebTrail.isAllThereWas`.
    var wasOnTheWeb = false
    var wasOnFast = false
}

/// The web pages that a task went through in the user's own browser.
struct WebTrail: Equatable, Sendable {
    /// Looking something up takes a search and what it leads to. A task on one site is mostly one where the user is signed
    /// in, and the browser in the corner is not.
    static let pagesNeeded = 3, sitesNeeded = 2

    private(set) var pages: Set<String> = []
    private(set) var sites: Set<String> = []
    /// After the web it was in an app as well, where a browser of its own does not come.
    private(set) var wentElsewhere = false

    mutating func saw(page address: String) {
        guard let host = SensitiveSites.host(ofURL: address) else { return }
        // The part behind the # is a place on the same page.
        pages.insert(address.split(separator: "#", maxSplits: 1).first.map(String.init) ?? address)
        sites.insert(ErrandRules.site(host))
    }

    mutating func sawAnApp() { if !pages.isEmpty { wentElsewhere = true } }

    var isAllThereWas: Bool { !wentElsewhere && pages.count >= Self.pagesNeeded && sites.count >= Self.sitesNeeded }
}

/// Keeps the tips rare: each of them comes twice at most and a week apart, not at all to somebody who knows what it is about,
/// and there is no more than one a day. Only where one task after another goes wrong does the one about it come sooner again.
@MainActor
final class Tips {
    static let shared = Tips(memory: .standard)
    nonisolated static let title = "Tips", detail = "One line under the bar while I work, at most once a day.", stopAll = "No more tips"
    /// False once the user wants no more of them.
    nonisolated static let isOnKey = "jarvis.showsTips"

    static let most = 2
    static let day = 86_400.0
    static let apart = 7 * day
    /// The user could not use the screen for this long.
    static let longWait = 20.0
    /// One task that goes wrong says nothing yet.
    static let troubleNeeded = 2, troubleWithin = 600.0
    /// This many in an hour is somebody who gets nowhere.
    static let muchTrouble = 5, muchTroubleWithin = 3600.0
    static let mostInMuchTrouble = 4, apartInMuchTrouble = 2 * day

    private let memory: UserDefaults
    private var troubles: [Date] = []

    init(memory: UserDefaults) { self.memory = memory }

    /// The tip that would have helped with the task that has just ended, if it is time for one.
    func tip(after end: TaskEnd, at now: Date = Date()) -> Tip? {
        if !end.wasOnFast {
            troubles = []
        } else if end.how != .done {
            troubles = troubles.filter { now.timeIntervalSince($0) < Self.muchTroubleWithin } + [now]
        }
        if end.how != .done {
            let isMuch = troubles.count >= Self.muchTrouble
            let isEnough = isMuch || troubles.filter { now.timeIntervalSince($0) < Self.troubleWithin }.count >= Self.troubleNeeded
            return isEnough && mayShow(.balanced, at: now, inMuchTrouble: isMuch) ? .balanced : nil
        }
        return end.wasOnTheWeb && end.seconds >= Self.longWait && mayShow(.background, at: now) ? .background : nil
    }

    func mayShow(_ tip: Tip, at now: Date = Date(), inMuchTrouble: Bool = false) -> Bool {
        guard !memory.bool(forKey: Self.usedKey(tip)), memory.object(forKey: Self.isOnKey) as? Bool ?? true else { return false }
        // Notes that were offered in a call count as the tip of that day.
        if let offered = memory.object(forKey: NotesDesk.offeredKey) as? Date, now.timeIntervalSince(offered) < Self.day { return false }
        let times = shown(tip), apart = inMuchTrouble ? Self.apartInMuchTrouble : Self.apart
        guard times.count < (inMuchTrouble ? Self.mostInMuchTrouble : Self.most), times.allSatisfy({ now.timeIntervalSince($0) >= apart }) else { return false }
        return Tip.allCases.flatMap(shown).allSatisfy { now.timeIntervalSince($0) >= Self.day }
    }

    /// What the user reads while they wait: something they have not used yet, and what they were shown least comes first.
    /// - Parameter possible: What works on this Mac right now.
    func idea(of possible: Set<Tip>, at now: Date = Date()) -> Tip? {
        let ideas = Tip.allCases.filter { $0.isIdea && possible.contains($0) && mayShow($0, at: now) }
        let least = ideas.map { shown($0).count }.min()
        return ideas.first { shown($0).count == least }
    }

    func wasShown(_ tip: Tip, at now: Date = Date()) {
        memory.set(shown(tip) + [now], forKey: Self.shownKey(tip))
        troubles = []
    }

    /// Its user knows it from now on.
    func wasUsed(_ tip: Tip) {
        guard !memory.bool(forKey: Self.usedKey(tip)) else { return }
        memory.set(true, forKey: Self.usedKey(tip))
    }

    private func shown(_ tip: Tip) -> [Date] { memory.array(forKey: Self.shownKey(tip)) as? [Date] ?? [] }
    static func shownKey(_ tip: Tip) -> String { "jarvis.tips.\(tip.rawValue).shown" }
    static func usedKey(_ tip: Tip) -> String { "jarvis.tips.\(tip.rawValue).used" }
}
