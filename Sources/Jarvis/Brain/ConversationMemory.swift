import Foundation

/// Keeps what was said and done over a restart: the same short record a long session carries along
/// (`JarvisOrchestrator.compactedSummaryText`), in one file on this Mac. No screenshots and nothing read from a page go in
/// it, and keys, card numbers and the like are masked first. "New session" and the switch in Settings delete it.
public final class ConversationMemory: @unchecked Sendable {
    public static let shared = ConversationMemory(fileURL: sharedFileURL())
    public static let isOnKey = "jarvis.remembersConversation"
    /// Starts the line that says Benson was closed in between.
    static let restartNote = "- [assistant] Ran: nothing, Benson was closed and opened again"

    struct Saved: Codable, Equatable {
        var lines: [String]
        /// Text from a web page or a message had a part in this conversation, so Benson keeps asking more often.
        var sawOutsideText: Bool
        var at: Date
    }

    private let fileURL: URL
    private let isOn: @Sendable () -> Bool
    private let queue = DispatchQueue(label: "com.kenveroworks.benson.conversation-memory", qos: .utility)
    private let lock = NSLock()
    private var waiting: (messages: [ConversationMessage], sawOutsideText: Bool)?
    private var isScheduled = false

    init(fileURL: URL, isOn: @escaping @Sendable () -> Bool = { UserDefaults.standard.object(forKey: ConversationMemory.isOnKey) as? Bool ?? true }) {
        self.fileURL = fileURL
        self.isOn = isOn
    }

    /// Tests and off-screen renders never touch the user's own conversation.
    private static func sharedFileURL() -> URL {
        if NSClassFromString("XCTestCase") != nil {
            return FileManager.default.temporaryDirectory.appendingPathComponent("benson-test-conversation-\(ProcessInfo.processInfo.processIdentifier).json")
        }
        let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support", isDirectory: true)
        return support.appendingPathComponent("Benson", isDirectory: true).appendingPathComponent("conversation.json")
    }

    /// Writes the conversation down a moment later, so that a task with many steps writes once.
    func changed(_ messages: [ConversationMessage], sawOutsideText: Bool) {
        guard isOn() else { return }
        let isFirst = lock.withLock {
            waiting = (messages, sawOutsideText)
            defer { isScheduled = true }
            return !isScheduled
        }
        if isFirst { queue.asyncAfter(deadline: .now() + 2) { self.writeWaiting() } }
    }

    /// For when Benson quits.
    func saveNow() {
        queue.sync { writeWaiting() }
    }

    func forget() {
        lock.withLock { waiting = nil }
        queue.sync { try? FileManager.default.removeItem(at: fileURL) }
    }

    /// The conversation from before Benson was closed, as the first message of a new session.
    func recall(now: Date = Date()) -> (message: ConversationMessage, sawOutsideText: Bool)? {
        guard isOn(), let data = try? Data(contentsOf: fileURL), let saved = try? JSONDecoder().decode(Saved.self, from: data) else { return nil }
        var lines = saved.lines.filter { ($0.hasPrefix("- [user] ") || $0.hasPrefix("- [assistant] ")) && !$0.contains(where: \.isNewline) }
        // Opened and closed without a word in between: one note is enough.
        while lines.last?.hasPrefix(Self.restartNote) == true { lines.removeLast() }
        guard !lines.isEmpty else { return nil }
        let day = Date.FormatStyle(date: .abbreviated, time: .shortened)
        lines.append("\(Self.restartNote). All of this was before \(saved.at.formatted(day)); it is \(now.formatted(day)) now, and the screen is another one.")
        let message = ConversationMessage(role: .user, text: ([JarvisOrchestrator.compactionHeader] + lines).joined(separator: "\n"))
        return (message, saved.sawOutsideText)
    }

    private func writeWaiting() {
        let next = lock.withLock {
            isScheduled = false
            defer { waiting = nil }
            return waiting
        }
        guard let next, isOn() else { return }
        let lines = JarvisOrchestrator.compactedSummaryText(for: next.messages).split(separator: "\n").dropFirst()
            .map { PrivacyRedactor.redactText(String($0)).replacingOccurrences(of: "\n", with: " ") }
            .filter { $0 != "- [assistant] Turn observation." }
        guard !lines.isEmpty, let data = try? JSONEncoder().encode(Saved(lines: lines, sawOutsideText: next.sawOutsideText, at: Date())) else { return }
        do {
            let folder = fileURL.deletingLastPathComponent()
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            try data.write(to: fileURL, options: .atomic)
            try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: fileURL.path)
            var file = fileURL
            var values = URLResourceValues()
            values.isExcludedFromBackup = true
            try file.setResourceValues(values)
        } catch {
            NSLog("Benson could not save its conversation: \(error.localizedDescription)")
        }
    }
}
