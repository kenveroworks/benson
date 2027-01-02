import Combine
import Foundation

/// Where a message goes: a site, an app, or an AI agent in a terminal. "Don't ask again" on the card is about one of them,
/// for today or always.
public struct SendPlace: Sendable, Equatable {
    let id: String
    /// As the card and Settings show it.
    let name: String

    static let offer = "Don’t ask again", forToday = "For today", always = "Always"
    var question: String { "Don’t ask for \(name)" }

    init(id: String, name: String) { (self.id, self.name) = (id, name) }

    /// Nil in a browser that does not tell which page is in front.
    static func of(app: String, pageHost: String) -> SendPlace? {
        if SafetyGate.isBrowserApp(app) {
            let host = SafetyGate.canonicalHost(pageHost.trimmingCharacters(in: .whitespacesAndNewlines))
            return host.isEmpty ? nil : SendPlace(id: "site:\(host)", name: host)
        }
        let name = SafetyGate.plainAppName(app)
        return name.isEmpty ? nil : SendPlace(id: "app:\(name.lowercased())", name: name)
    }

    static func of(_ agent: TerminalInputPolicy.Program) -> SendPlace? {
        guard case .assistant(let name) = agent else { return nil }
        return SendPlace(id: "agent:\(name)", name: "\(name.prefix(1).uppercased() + name.dropFirst()) in the terminal")
    }
}

/// Messages to this place go without a question, until then or until the user takes it back.
struct SendPermission: Codable, Equatable, Identifiable {
    let id: String
    let name: String
    var until: Date?

    static let title = "Sends without asking", takeBack = "Ask again"
    var howLong: String { until == nil ? SendPlace.always : SendPlace.forToday }

    func holds(_ now: Date) -> Bool { until.map { now < $0 } ?? true }

    /// "For today" lasts until the next four in the morning, so an evening at work does not end at midnight.
    static func endOfDay(_ now: Date, calendar: Calendar = .current) -> Date {
        calendar.nextDate(after: now, matching: DateComponents(hour: 4, minute: 0, second: 0), matchingPolicy: .nextTime) ?? now.addingTimeInterval(12 * 3600)
    }
}

/// The places where messages go without a question. Only the user's own clicks change it.
@MainActor
final class SendPermissionStore: ObservableObject {
    private static let key = "jarvis.sendPermissions"
    private let defaults: UserDefaults
    @Published private var all: [SendPermission]

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        all = defaults.data(forKey: Self.key).flatMap { try? JSONDecoder().decode([SendPermission].self, from: $0) } ?? []
    }

    var items: [SendPermission] { all.filter { $0.holds(Date()) } }

    func maySendUnasked(_ place: SendPlace) -> Bool { items.contains { $0.id == place.id } }

    /// The second choice for a place takes the place of the first.
    func sendUnasked(_ place: SendPlace, onlyToday: Bool) {
        keep(items.filter { $0.id != place.id } + [SendPermission(id: place.id, name: place.name, until: onlyToday ? SendPermission.endOfDay(Date()) : nil)])
    }

    func askBeforeSending(to id: String) { keep(items.filter { $0.id != id }) }

    private func keep(_ now: [SendPermission]) {
        all = now
        defaults.set(try? JSONEncoder().encode(now), forKey: Self.key)
    }
}
