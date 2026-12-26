import Foundation

/// Tells the model the menu commands of the app in front, once per app in a task, with the first request for which they
/// are ready (rule 12). They are read in the background at the start of a look, and no request waits for them. One
/// teller belongs to one task.
@MainActor
public final class MenuTeller {
    public typealias Reader = @Sendable (pid_t) -> [MenuCommand]

    static let maxTries = 3
    private let reader: Reader
    private var readings: [pid_t: (task: Task<Void, Never>, commands: [MenuCommand]?, tries: Int)] = [:]
    private var told: Set<pid_t> = []

    /// `reader` runs away from the main thread and gives nothing for a private app.
    public init(reader: @escaping Reader) { self.reader = reader }

    /// Starts reading the menus of `app`, unless the model has them or they are being read. An app that has only just
    /// started may have no menus yet, so it is asked `maxTries` times.
    public func read(_ app: pid_t) {
        guard app > 0, !told.contains(app) else { return }
        let last = readings[app]
        if let last, last.commands != [] || last.tries >= Self.maxTries { return }
        let reader = reader
        let task = Task { [weak self] in
            let commands = await Task.detached(priority: .utility) { reader(app) }.value
            self?.readings[app]?.commands = commands
        }
        readings[app] = (task, nil, (last?.tries ?? 0) + 1)
    }

    /// The menus of `app` in words, or nil when the model has them, there are none or they are not read yet. They are the
    /// app's own words, so they belong with what is not trusted.
    public func tell(_ app: pid_t, name: String, windowTitles: [String], redactSecrets: Bool = true) -> String? {
        guard !told.contains(app), let commands = readings[app]?.commands else { return nil }
        // Every window counts, but a title of one or two letters is part of half the menu.
        let titles = windowTitles.map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }.filter { $0.count > 2 }
        guard let text = MenuCommand.text(commands, windowTitles: titles) else { return nil }
        told.insert(app)
        let marks = text.contains(MenuCommand.onMark) ? " (\"(on)\": it is on now, so choosing it again can turn it off)" : ""
        return "MENU COMMANDS of \(name), for `ax_menu`\(marks):\n\(redactSecrets ? PrivacyRedactor.redactText(text) : text)"
    }

    /// What `app` calls the command with these keys, when its menus are read.
    func name(of shortcut: String, in app: pid_t) -> String? { readings[app]?.commands?.first { $0.shortcut == shortcut }?.path.last }

    /// The request that told them was dropped, so they are told again.
    public func takeBack(_ app: pid_t) { told.remove(app) }

    /// A request that was put together elsewhere has told them.
    public func wereTold(_ app: pid_t) { told.insert(app) }

    /// For tests: until what is being read is there.
    func finishReading() async {
        for reading in readings.values { await reading.task.value }
    }
}
