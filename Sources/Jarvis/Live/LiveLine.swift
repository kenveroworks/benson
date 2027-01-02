import Foundation

/// The connection to a live model.
protocol LiveLine: AnyObject, Sendable {
    func send(_ message: String)
    func close()
}

/// Why it is over, when Benson has not closed it.
struct LiveEnd: Equatable, Sendable {
    /// For the user.
    let words: String
    /// The talk was going on when the other end closed it, so it can go on over a new connection.
    var mayGoOn = false
}

/// OpenRouter's realtime connection, or the one of Benson Pro, which speaks the same way: the key decides. It is in testing
/// there, so what is not understood is left alone and a refusal is said plainly. The key goes in a header, and neither it nor
/// what is said gets into the log.
final class OpenRouterLine: LiveLine, @unchecked Sendable {
    static func address(of model: LiveModel, key: String = "") -> URL? {
        // The server there knows which model it is.
        if BensonPro.isKey(key) { return LiveModel.inPro.contains(model) ? URL(string: "ws" + BensonPro.place.api.dropFirst("http".count) + "/live") : nil }
        var parts = URLComponents(string: "wss://openrouter.ai/api/alpha/realtime")
        parts?.percentEncodedQuery = "model=" + model.rawValue.replacingOccurrences(of: "/", with: "%2F")
            + (model.onlyAt.map { "&provider=%7B%22only%22%3A%5B%22\($0)%22%5D%7D" } ?? "")
        return parts?.url
    }

    private let task: URLSessionWebSocketTask
    private let isPro: Bool
    private let hears: @Sendable (LiveEvent) -> Void
    private let ended: @Sendable (LiveEnd) -> Void
    private let lock = NSLock()
    private var isOver = false

    init?(_ model: LiveModel, key: String, hears: @escaping @Sendable (LiveEvent) -> Void, ended: @escaping @Sendable (LiveEnd) -> Void) {
        guard let url = Self.address(of: model, key: key) else { return nil }
        isPro = BensonPro.isKey(key)
        var request = URLRequest(url: url, timeoutInterval: 20)
        request.setValue("Bearer \(key)", forHTTPHeaderField: "Authorization")
        request.setValue(OpenRouterCatalog.appReferer, forHTTPHeaderField: "HTTP-Referer")
        request.setValue(OpenRouterCatalog.appTitle, forHTTPHeaderField: "X-Title")
        (self.hears, self.ended) = (hears, ended)
        task = URLSession.shared.webSocketTask(with: request)
        task.maximumMessageSize = 8 << 20
        task.resume()
        listen()
    }

    func send(_ message: String) {
        task.send(.string(message)) { [weak self] error in if error != nil { self?.isLost() } }
    }

    func close() {
        lock.withLock { isOver = true }
        task.cancel(with: .normalClosure, reason: nil)
    }

    private func listen() {
        task.receive { [weak self] result in
            guard let self else { return }
            switch result {
            case .success(let message):
                let text = switch message {
                case .string(let text): text
                case .data(let data): String(decoding: data, as: UTF8.self)
                @unknown default: ""
                }
                if let event = LiveEvent(text) { hears(event) }
                listen()
            case .failure: isLost()
            }
        }
    }

    private func isLost() {
        let isNew = lock.withLock {
            defer { isOver = true }
            return !isOver
        }
        guard isNew else { return }
        let answer = task.response as? HTTPURLResponse, status = answer?.statusCode ?? 0
        let reason = task.closeReason.map { String(decoding: $0, as: UTF8.self) } ?? answer?.value(forHTTPHeaderField: BensonPro.whyHeader) ?? ""
        ended(isPro ? Self.endInPro(status: status, reason: reason) : LiveEnd(words: Self.words(status: status, reason: reason), mayGoOn: status == 101))
        task.cancel()
    }

    /// Our own server says in one word why it is over. When the month's time is used up, a new connection would be no help.
    static func endInPro(status: Int, reason: String) -> LiveEnd {
        if let problem = BensonPro.Problem(rawValue: reason) { return LiveEnd(words: problem.text) }
        if status == 101, reason.contains("budget") { return LiveEnd(words: "This talk was ended early. Say \u{201C}live mode\u{201D} to go on.", mayGoOn: true) }
        if status == 101 || status == 0 { return LiveEnd(words: words(status: status, reason: reason), mayGoOn: status == 101) }
        return LiveEnd(words: "Live is busy right now. Try again in a minute.")
    }

    /// `status`: how the connection was answered. 101 means it was open.
    static func words(status: Int, reason: String) -> String {
        switch status {
        case 401: return "OpenRouter turned your key down. You can put in a new one in Settings, under Model."
        case 402: return "Your OpenRouter credit is used up, so Live can\u{2019}t start."
        case 403: return "OpenRouter doesn\u{2019}t let your key use Live yet. It\u{2019}s still being tested there."
        case 404: return "OpenRouter doesn\u{2019}t offer this live model right now. You can pick the other one in Settings, under Live."
        case 429: return "OpenRouter is busy. Try Live again in a minute."
        case 101 where reason.contains("max_session"): return "A live talk ends after 30 minutes. Say \u{201C}live mode\u{201D} to go on."
        case 101 where reason.contains("budget"): return "OpenRouter ended this talk early. Say \u{201C}live mode\u{201D} to go on."
        case 101: return "The connection to Live was lost."
        default: return "I couldn\u{2019}t reach Live. Check your internet connection and try again."
        }
    }
}
