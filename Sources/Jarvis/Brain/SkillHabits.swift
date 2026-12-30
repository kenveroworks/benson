import CryptoKit
import Foundation

/// Notices, on this Mac alone, that the user has Benson do the same thing again and again, so that it can ask once whether that
/// should be a skill. Off unless they turned it on. No words are kept, only marks that tell whether two tasks were alike.
@MainActor
final class SkillHabits {
    static let shared = SkillHabits()
    nonisolated static let isOnKey = "jarvis.suggestsSkills"

    static let times = 3
    static let lastsDays = 30.0
    /// Two tasks are the same thing when they share this much of their steps.
    static let alike = 0.7
    static let most = 100

    struct Habit: Codable, Equatable {
        var marks: Set<String>
        var dates: [Date]
        /// The user was asked, whatever they said.
        var isSettled = false
    }

    private let file: URL
    let isOn: () -> Bool
    var now: () -> Date = { Date() }
    private var kept: [Habit]?

    init(file: URL? = nil, isOn: @escaping () -> Bool = { UserDefaults.standard.bool(forKey: SkillHabits.isOnKey) }) {
        self.isOn = isOn
        self.file = file ?? URL.applicationSupportDirectory.appending(path: "Benson/skill-habits.json")
    }

    /// Notes what was just done. True when it was done often enough to ask about it, and never was asked about.
    func note(_ steps: [SemanticStep]) -> Bool {
        let marks = Self.marks(of: steps)
        guard isOn(), marks.count >= 2 else { return false }
        var all = habits()
        let old = now().addingTimeInterval(-Self.lastsDays * 86_400)
        for i in all.indices { all[i].dates.removeAll { $0 < old } }
        // One that was asked about stays, so that it is never asked about again.
        all.removeAll { $0.dates.isEmpty && !$0.isSettled }
        if let i = Self.place(of: marks, in: all) {
            all[i].dates.append(now())
        } else {
            all.append(Habit(marks: marks, dates: [now()]))
        }
        if all.count > Self.most { all.removeFirst(all.count - Self.most) }
        save(all)
        return Self.place(of: marks, in: all).map { !all[$0].isSettled && all[$0].dates.count >= Self.times } ?? false
    }

    /// The user was asked about this.
    func settle(_ steps: [SemanticStep]) {
        var all = habits()
        guard let i = Self.place(of: Self.marks(of: steps), in: all) else { return }
        all[i].isSettled = true
        save(all)
    }

    func clear() {
        kept = nil
        try? FileManager.default.removeItem(at: file)
    }

    // MARK: - What makes two tasks alike

    /// One mark for each kind of step: what is done, in which app, to what. What is typed says nothing about it and is left out.
    static func marks(of steps: [SemanticStep]) -> Set<String> {
        Set(steps.filter { !["look", "secret", "wait_for"].contains($0.op) }.map { step in
            let site = step.url.flatMap { URL(string: $0)?.host() } ?? ""
            let what = [step.op, step.app ?? "", site, step.label ?? step.target ?? "", step.layout ?? "", step.key ?? step.keys?.joined(separator: "+") ?? ""]
            return SHA256.hash(data: Data(what.joined(separator: "|").lowercased().utf8)).prefix(8).map { String(format: "%02x", $0) }.joined()
        })
    }

    private static func place(of marks: Set<String>, in all: [Habit]) -> Int? {
        func shared(_ habit: Habit) -> Double { Double(habit.marks.intersection(marks).count) / Double(max(1, habit.marks.union(marks).count)) }
        return all.indices.filter { shared(all[$0]) >= alike }.max { shared(all[$0]) < shared(all[$1]) }
    }

    // MARK: - The file

    private func habits() -> [Habit] {
        if let kept { return kept }
        let read = (try? Data(contentsOf: file)).flatMap { try? JSONDecoder().decode([Habit].self, from: $0) } ?? []
        kept = read
        return read
    }

    private func save(_ all: [Habit]) {
        kept = all
        guard let data = try? JSONEncoder().encode(all) else { return }
        try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        guard (try? data.write(to: file, options: .atomic)) != nil else { return }
        try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: file.path)
    }
}
