import AppKit
import UserNotifications

/// A notification when Benson is done or needs an answer and nobody is at the Mac. At the Mac the bar says it, so there is none.
@MainActor
final class AwayNotes {
    static let shared = AwayNotes()

    struct Note: Equatable, Sendable {
        /// The same question never has two.
        let id: String
        let title: String
        let body: String
    }

    enum News: Equatable {
        case question(String)
        /// What it came to, in Benson's words. Nil when it only said "Done".
        case over(String?, isWell: Bool)
        /// A reminder, or what Benson was keeping an eye on.
        case news(String)
        /// A background task, by its name.
        case errand(String, String, asks: Bool)
    }

    /// As long without a key, a click or a command, and nobody is there.
    nonisolated static let awayAfter = 120.0
    private nonisolated static let longestBody = 180

    var isLocked: @MainActor () -> Bool = { JarvisAppDelegate.isScreenLocked() }
    /// Seconds since the user last did anything, when the news is this old.
    var quietFor: @MainActor (_ age: Double) -> Double = { AwayNotes.quiet(since: $0) }
    var send: @MainActor (Note, _ isWanted: @escaping @MainActor () -> Bool) -> Void = { SystemNotes.shared.send($0, isWanted: $1) }
    var withdraw: @MainActor ([String]) -> Void = { SystemNotes.shared.withdraw($0) }
    /// Between two looks at whether somebody is there.
    var pause: @MainActor () async -> Void = { try? await Task.sleep(nanoseconds: 5_000_000_000) }

    private(set) var waiting: [String: Task<Void, Never>] = [:]
    private var sent: Set<String> = []
    private var lastReply: (text: String, isWell: Bool)?

    // MARK: - What happens

    /// A card asks for permission, or went.
    func asked(_ question: PendingConfirmation?) {
        drop("question")
        guard let question else { return }
        let copy = ConfirmCopy(question)
        // Where a message goes, never what it says.
        let place = copy.isMessage ? copy.message.split(separator: "\n").first.map(String.init) ?? "" : ""
        tell("question", .question([copy.title, place].filter { !$0.isEmpty }.joined(separator: " ")), whileWanted: { AppState.shared.pendingConfirmation == question })
    }

    /// Benson said something. It is news once no task goes on.
    func replied(_ text: String, isError: Bool) { lastReply = (text, !isError) }

    func taskBegan() {
        lastReply = nil
        drop("over")
    }

    func gotStuck() { lastReply?.isWell = false }

    func taskEnded() {
        tell("over", .over(lastReply?.text, isWell: lastReply?.isWell ?? true))
        lastReply = nil
    }

    func hasNews(_ text: String) { tell("news", .news(text)) }

    func errandHasNews(name: String, words: String, asks: Bool, whileWanted: @escaping @MainActor () -> Bool) {
        tell("errand \(name)", .errand(name, words, asks: asks), whileWanted: whileWanted)
    }

    // MARK: - Whether somebody is there

    /// Tells them when nobody is there. A question waits for that, because they can leave while it is open. What is over is only
    /// looked at once: someone who asked for a film two minutes ago is there and wants no note in it.
    private func tell(_ id: String, _ news: News, whileWanted isWanted: @escaping @MainActor () -> Bool = { true }) {
        drop(id)
        let since = ProcessInfo.processInfo.systemUptime
        let isQuestion = news.isQuestion
        waiting[id] = Task { @MainActor [weak self] in
            while let self, !Task.isCancelled, isWanted() {
                let age = ProcessInfo.processInfo.systemUptime - since, quiet = self.quietFor(age), isLocked = self.isLocked()
                if isLocked || quiet >= Self.awayAfter {
                    self.sent.insert(id)
                    self.send(Self.note(id, news, isLocked: isLocked), isWanted)
                    break
                }
                guard isQuestion else { break }
                await self.pause()
            }
            if !Task.isCancelled { self?.waiting[id] = nil }
        }
    }

    private func drop(_ id: String) {
        waiting.removeValue(forKey: id)?.cancel()
        if sent.remove(id) != nil { withdraw([id]) }
    }

    /// Benson clicks and types too, and macOS counts that as input. From the news on its hands are still, so anything later than
    /// that is the user's. Before it only what the event tap knows to be theirs counts.
    private static func quiet(since age: Double) -> Double {
        let any = WatchDesk.secondsSinceAnyInput()
        if any < age { return any }
        let last = max(InputInjector.shared.lastHumanInputAt, JarvisOrchestrator.shared.lastSaidUptime)
        return ProcessInfo.processInfo.systemUptime - last
    }

    // MARK: - The words

    /// On a locked screen anybody can read it, so there it says nothing about what was done.
    nonisolated static func note(_ id: String, _ news: News, isLocked: Bool, name: String = AssistantName.current) -> Note {
        func short(_ text: String) -> String {
            let line = PrivacyRedactor.redactText(text).split(whereSeparator: \.isWhitespace).joined(separator: " ")
            return line.count <= longestBody ? line : line.prefix(longestBody - 1).trimmingCharacters(in: .whitespaces) + "…"
        }
        let title, body: String
        switch news {
        case .question(let words): (title, body) = ("\(name) needs your answer", short(words))
        case .over(let words, let isWell): (title, body) = (isWell ? "\(name) is done" : "\(name) has stopped", short(words ?? ""))
        case .news(let words): (title, body) = ("\(name) has news for you", short(words))
        case .errand(let task, let words, let asks):
            (title, body) = (asks ? "\(name) needs your answer" : "\(name) has news about a background task", short("\(task): \(words)"))
        }
        return Note(id: id, title: title, body: isLocked ? "" : body)
    }
}

extension AwayNotes.News {
    var isQuestion: Bool {
        switch self {
        case .question: return true
        case .over, .news: return false
        case .errand(_, _, let asks): return asks
        }
    }
}

/// macOS's own notifications. macOS asks whether Benson may send any, the first time there is one.
@MainActor
private final class SystemNotes: NSObject, UNUserNotificationCenterDelegate {
    static let shared = SystemNotes()

    /// Only an app that is installed has one. macOS ends any other program that asks for it.
    private lazy var center: UNUserNotificationCenter? = {
        guard NSClassFromString("XCTestCase") == nil, Bundle.main.bundleIdentifier != nil, Bundle.main.bundleURL.pathExtension == "app" else { return nil }
        let center = UNUserNotificationCenter.current()
        center.delegate = self
        return center
    }()

    func send(_ note: AwayNotes.Note, isWanted: @escaping @MainActor () -> Bool) {
        guard let center else { return }
        Task { @MainActor in
            let wasAsked = await center.notificationSettings().authorizationStatus != .notDetermined
            guard (try? await center.requestAuthorization(options: [.alert])) == true else { return }
            // They have just answered macOS's question, so they are there and see it in the bar.
            guard wasAsked, isWanted() else { return }
            let content = UNMutableNotificationContent()
            (content.title, content.body) = (note.title, note.body)
            try? await center.add(UNNotificationRequest(identifier: note.id, content: content, trigger: nil))
            AppState.shared.appendLog("Notification, as nobody is at the Mac: \(note.title)")
        }
    }

    func withdraw(_ ids: [String]) {
        center?.removeDeliveredNotifications(withIdentifiers: ids)
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification) async -> UNNotificationPresentationOptions { [.banner, .list] }

    /// A click brings back what Benson said. A question stands on its card already.
    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse) async {
        let id = response.notification.request.identifier
        await MainActor.run {
            let state = AppState.shared
            if ["over", "news"].contains(id), state.pendingConfirmation == nil, state.replyText == nil, let last = state.lastReplyText, !last.isEmpty {
                state.showReply(last, autoHideAfter: 30, speak: false)
            }
            StatusPillController.shared.syncNow(appState: state)
        }
    }
}
