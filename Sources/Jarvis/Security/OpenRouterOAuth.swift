import CryptoKit
import Foundation
import Network
import os
import Security

/// "Sign in with OpenRouter": OAuth with PKCE, as documented at openrouter.ai/docs/guides/overview/auth/oauth
/// (checked December 2026).
///
/// 1. Benson makes a random `code_verifier`, its S256 `code_challenge` and a random `state`, listens on a free
///    loopback port, and opens `https://openrouter.ai/auth?callback_url=http://localhost:<port>/callback
///    &code_challenge=...&code_challenge_method=S256&state=...&key_label=Benson` in the default browser.
///    OpenRouter accepts localhost callbacks on any port.
/// 2. Once the user approves, OpenRouter sends the browser to the callback with `code` and the same `state`.
/// 3. Benson posts `{code, code_verifier, code_challenge_method: "S256"}` to `https://openrouter.ai/api/v1/auth/keys`
///    and gets `{key, user_id}`: an ordinary OpenRouter API key on the user's account, saved to the Keychain like a
///    pasted key. A code works once and expires after 10 minutes, and it is useless without the verifier, which
///    never leaves this process.
public enum OpenRouterOAuth {
    public static let authorizeURL = URL(string: "https://openrouter.ai/auth")!
    public static let exchangeURL = URL(string: "https://openrouter.ai/api/v1/auth/keys")!
    public static let callbackPath = "/callback"
    /// Prefills the label of the key OpenRouter creates.
    public static let keyLabel = "Benson"
    /// Codes expire 10 minutes after they are issued, so waiting longer cannot succeed.
    public static let defaultTimeout: TimeInterval = 600

    /// Who is signed in to. Benson Pro is signed in to in the same way.
    struct Service: Sendable {
        let name: String
        let authorizeURL: URL
        let exchangeURL: URL
        /// What its page is told as well.
        var extra: [(String, String)] = []
        var takesPastedKey = true

        static let openRouter = Service(name: "OpenRouter", authorizeURL: OpenRouterOAuth.authorizeURL, exchangeURL: OpenRouterOAuth.exchangeURL, extra: [("key_label", keyLabel)])
    }

    public struct PKCE: Sendable, Equatable {
        public let verifier: String
        public let challenge: String
        public let state: String

        public init(verifier: String, challenge: String, state: String) {
            self.verifier = verifier
            self.challenge = challenge
            self.state = state
        }
    }

    public enum SignInError: Error, Equatable, LocalizedError {
        case denied
        case timedOut
        case cancelled
        case browserUnavailable
        case listenerFailed
        case exchangeFailed(status: Int, message: String)
        case invalidResponse

        public var errorDescription: String? {
            switch self {
            case .denied:
                return "Sign-in was cancelled in the browser."
            case .timedOut:
                return "Sign-in timed out. Try again."
            case .cancelled:
                return "Sign-in stopped."
            case .browserUnavailable:
                return "Benson could not open your browser. Paste a key instead."
            case .listenerFailed:
                return "Benson could not start sign-in on this Mac. Paste a key instead."
            case .exchangeFailed(let status, _):
                return status == 403
                    ? "OpenRouter did not accept the sign-in code. Try again."
                    : "OpenRouter could not finish sign-in (HTTP \(status)). Try again, or paste a key."
            case .invalidResponse:
                return "OpenRouter sent an unexpected reply. Try again, or paste a key."
            }
        }
    }

    // MARK: - PKCE

    public static func makePKCE() -> PKCE {
        let verifier = randomURLSafeString()
        return PKCE(verifier: verifier, challenge: codeChallenge(for: verifier), state: randomURLSafeString(byteCount: 16))
    }

    /// Unpadded base64url of `byteCount` secure random bytes: 43 characters for 32 bytes, within PKCE's 43 to 128.
    public static func randomURLSafeString(byteCount: Int = 32) -> String {
        var bytes = [UInt8](repeating: 0, count: byteCount)
        if SecRandomCopyBytes(kSecRandomDefault, byteCount, &bytes) != errSecSuccess {
            var rng = SystemRandomNumberGenerator()
            bytes = (0..<byteCount).map { _ in UInt8.random(in: .min ... .max, using: &rng) }
        }
        return base64URL(Data(bytes))
    }

    /// S256: unpadded base64url of the SHA-256 of the verifier.
    public static func codeChallenge(for verifier: String) -> String {
        base64URL(Data(SHA256.hash(data: Data(verifier.utf8))))
    }

    public static func base64URL(_ data: Data) -> String {
        data.base64EncodedString()
            .replacingOccurrences(of: "+", with: "-")
            .replacingOccurrences(of: "/", with: "_")
            .replacingOccurrences(of: "=", with: "")
    }

    // MARK: - URLs

    public static func callbackURL(port: UInt16) -> URL {
        URL(string: "http://localhost:\(port)\(callbackPath)")!
    }

    static func authorizationURL(callbackURL: URL, pkce: PKCE, service: Service = .openRouter) -> URL {
        let items: [(String, String)] = [
            ("callback_url", callbackURL.absoluteString),
            ("code_challenge", pkce.challenge),
            ("code_challenge_method", "S256"),
            ("state", pkce.state)
        ] + service.extra
        var components = URLComponents(url: service.authorizeURL, resolvingAgainstBaseURL: false)!
        components.percentEncodedQuery = items.map { "\($0.0)=\(strictlyEncoded($0.1))" }.joined(separator: "&")
        return components.url!
    }

    private static func strictlyEncoded(_ value: String) -> String {
        var allowed = CharacterSet.alphanumerics
        allowed.insert(charactersIn: "-._~")
        return value.addingPercentEncoding(withAllowedCharacters: allowed) ?? value
    }

    // MARK: - Callback

    public typealias CallbackOutcome = OAuthCallbackOutcome<String>

    /// Reads a request target such as `/callback?code=...&state=...`.
    public static func callbackOutcome(requestTarget: String, expectedState: String) -> CallbackOutcome {
        guard let components = URLComponents(string: "http://localhost" + requestTarget),
              components.path == callbackPath else { return .notFound }
        let items = components.queryItems ?? []
        func value(_ name: String) -> String? {
            items.first { $0.name == name }?.value?.trimmingCharacters(in: .whitespacesAndNewlines)
        }
        if let code = value("code"), !code.isEmpty {
            return value("state") == expectedState ? .code(code) : .foreign
        }
        return value("error") != nil ? .denied : .notFound
    }

    /// The target of an HTTP GET request head (`GET /callback?code=x HTTP/1.1`), once the request line is complete.
    public static func requestTarget(fromRequestHead data: Data) -> String? {
        guard let lineEnd = data.range(of: Data("\r\n".utf8)),
              let line = String(data: data[data.startIndex..<lineEnd.lowerBound], encoding: .utf8) else { return nil }
        let parts = line.split(separator: " ", omittingEmptySubsequences: true)
        guard parts.count == 3, parts[0] == "GET", parts[2].hasPrefix("HTTP/1."), parts[1].hasPrefix("/") else { return nil }
        return String(parts[1])
    }

    /// The page in the browser stands on its own: nothing on it is loaded from anywhere.
    private static let pageStyle = ":root{--back:#fff;--ink:#0b0c0f;--soft:#5f6470;color-scheme:light dark}@media(prefers-color-scheme:dark){:root{--back:#111214;--ink:#f2f3f5;--soft:#a2a7b3}}body{margin:0;min-height:100vh;box-sizing:border-box;padding:24px;display:grid;place-content:center;justify-items:center;text-align:center;font:16px/1.5 -apple-system,system-ui,sans-serif;background:var(--back);color:var(--ink)}h1{font-size:28px;line-height:1.2;letter-spacing:-.02em;margin:22px 0 8px}p{margin:0;max-width:24em;color:var(--soft)}"
    private static let pageIcon = "<svg width='72' height='72' viewBox='0 0 26 26' aria-hidden='true'><clipPath id='c'><rect width='26' height='26' rx='6'/></clipPath><g clip-path='url(#c)'><rect width='26' height='26' fill='#0552D6'/><circle cx='8.6' cy='8.6' r='17.5' fill='#0F74F5'/><circle cx='8.6' cy='8.6' r='12' fill='#3A9BFF'/><circle cx='8.6' cy='8.6' r='7' fill='#7CC2FF'/><path d='M2.2 30V16.2C2.2 9 7 5 13 5s10.8 4 10.8 11.2V30Z' fill='#fff'/><rect x='7.6' y='11' width='3.2' height='7.2' rx='1.6' fill='#0A2A6B'/><rect x='15.2' y='11' width='3.2' height='7.2' rx='1.6' fill='#0A2A6B'/></g></svg>"

    static func httpResponse<Grant>(for outcome: OAuthCallbackOutcome<Grant>) -> Data {
        let (status, title, text): (String, String, String)
        switch outcome {
        case .code:
            (status, title, text) = ("200 OK", "Signed in", "Benson is finishing sign-in. You can close this tab and go back to Benson.")
        case .denied:
            (status, title, text) = ("200 OK", "Sign-in cancelled", "Sign-in was cancelled. You can close this tab.")
        case .foreign:
            (status, title, text) = ("400 Bad Request", "Not this sign-in", "This link is not from the sign-in Benson started. Start again from Benson.")
        case .notFound:
            (status, title, text) = ("404 Not Found", "Not found", "Nothing here.")
        }
        let html = """
        <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>\(title)</title>\
        <style>\(pageStyle)</style></head><body>\(pageIcon)<h1>\(title)</h1><p>\(text)</p></body></html>
        """
        let body = Data(html.utf8)
        let head = "HTTP/1.1 \(status)\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: \(body.count)\r\n"
            + "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n"
        return Data(head.utf8) + body
    }

    // MARK: - Exchange

    static func exchangeRequest(code: String, verifier: String, service: Service = .openRouter) -> URLRequest {
        var req = URLRequest(url: service.exchangeURL)
        req.httpMethod = "POST"
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        req.timeoutInterval = 20
        req.cachePolicy = .reloadIgnoringLocalCacheData
        let body: [String: String] = ["code": code, "code_verifier": verifier, "code_challenge_method": "S256"]
        req.httpBody = try? JSONSerialization.data(withJSONObject: body, options: [.sortedKeys])
        return req
    }

    /// The key from a `POST /auth/keys` reply. Error bodies are reduced to their message; the key is never logged.
    public static func parseExchangeResponse(status: Int, data: Data) throws -> String {
        guard (200..<300).contains(status) else {
            let message = LLMErrorClassifier.parseErrorBody(String(decoding: data.prefix(2048), as: UTF8.self)).message ?? ""
            throw SignInError.exchangeFailed(status: status, message: message)
        }
        guard let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let key = (root["key"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines),
              !key.isEmpty else {
            throw SignInError.invalidResponse
        }
        return key
    }

    static func exchange(code: String, verifier: String, session: URLSession, service: Service = .openRouter) async throws -> String {
        let (data, response) = try await session.data(for: exchangeRequest(code: code, verifier: verifier, service: service))
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        return try parseExchangeResponse(status: status, data: data)
    }

    /// A short-lived session for the exchange: no cookies, no cache.
    public static func makeExchangeSession() -> URLSession {
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 20
        config.timeoutIntervalForResource = 30
        config.httpShouldSetCookies = false
        config.urlCache = nil
        return URLSession(configuration: config)
    }

    // MARK: - Whole flow

    /// Runs the sign-in and returns the new key. `openURL` shows the authorization page (the default browser in the
    /// app) and returns false if it could not. Cancelling the calling task stops the wait.
    static func signIn(
        session: URLSession,
        service: Service = .openRouter,
        timeout: TimeInterval = defaultTimeout,
        openURL: @escaping @Sendable (URL) async -> Bool
    ) async throws -> String {
        do { return try await signedIn(session: session, service: service, timeout: timeout, openURL: openURL) } catch let error as SignInError {
            // The words of the others are about OpenRouter and its keys.
            if !service.takesPastedKey, let said = OtherSignInError(service: service.name, error: error) { throw said }
            throw error
        }
    }

    /// The same, said of a place where no key can be pasted.
    struct OtherSignInError: LocalizedError {
        let errorDescription: String?

        init?(service: String, error: SignInError) {
            switch error {
            case .denied, .timedOut, .cancelled: return nil
            case .browserUnavailable: errorDescription = "Benson could not open your browser. Try again."
            case .listenerFailed: errorDescription = "Benson could not start sign-in on this Mac. Try again."
            case .exchangeFailed, .invalidResponse: errorDescription = "\(service) could not finish sign-in. Try again."
            }
        }
    }

    private static func signedIn(
        session: URLSession, service: Service, timeout: TimeInterval, openURL: @escaping @Sendable (URL) async -> Bool
    ) async throws -> String {
        let pkce = makePKCE()
        let listener: OAuthCallbackListener<String>
        do {
            listener = try OAuthCallbackListener { callbackOutcome(requestTarget: $0, expectedState: pkce.state) }
        } catch {
            throw SignInError.listenerFailed
        }
        defer { listener.stop() }
        let port = try await listener.start()
        let url = authorizationURL(callbackURL: callbackURL(port: port), pkce: pkce, service: service)
        guard await openURL(url) else { throw SignInError.browserUnavailable }
        let code = try await listener.waitForCode(timeout: timeout)
        try Task.checkCancellation()
        return try await exchange(code: code, verifier: pkce.verifier, session: session, service: service)
    }
}

/// What a request to a sign-in's loopback port turned out to be. `Grant` is what the provider hands over.
public enum OAuthCallbackOutcome<Grant: Equatable & Sendable>: Equatable, Sendable {
    /// The authorization code, from a callback whose `state` matches.
    case code(Grant)
    /// The user turned the request down.
    case denied
    /// A callback whose `state` is missing or wrong: not from this sign-in.
    case foreign
    /// Something else the browser asked for, such as /favicon.ico.
    case notFound
}

/// Answers a provider's redirect on a loopback-only port, for OpenRouter and ChatGPT. It takes the first callback
/// whose `state` matches, ignores everything else (a stray /favicon.ico, a page that guessed the port), and stops when
/// sign-in ends.
final class OAuthCallbackListener<Grant: Equatable & Sendable>: @unchecked Sendable {
    private struct State {
        var ready: CheckedContinuation<UInt16, Error>?
        var waiter: CheckedContinuation<Grant, Error>?
        var outcome: Result<Grant, Error>?
    }

    private let listener: NWListener
    private let queue = DispatchQueue(label: "benson.oauth-callback")
    private let state = OSAllocatedUnfairLock(initialState: State())
    private let outcomeOfTarget: @Sendable (String) -> OAuthCallbackOutcome<Grant>
    private static var maxRequestHead: Int { 16 * 1024 }

    /// - Parameter outcomeOfTarget: reads a request target such as `/callback?code=...&state=...`.
    init(outcomeOfTarget: @escaping @Sendable (String) -> OAuthCallbackOutcome<Grant>) throws {
        self.outcomeOfTarget = outcomeOfTarget
        let parameters = NWParameters.tcp
        // Loopback only: nothing on the network can reach the port, and macOS shows no firewall prompt.
        parameters.requiredInterfaceType = .loopback
        parameters.allowLocalEndpointReuse = true
        listener = try NWListener(using: parameters, on: .any)
    }

    /// Starts listening and returns the port the system picked.
    func start() async throws -> UInt16 {
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<UInt16, Error>) in
            state.withLock { $0.ready = continuation }
            listener.stateUpdateHandler = { [weak self] newState in self?.listenerChanged(newState) }
            listener.newConnectionHandler = { [weak self] connection in self?.accept(connection) }
            listener.start(queue: queue)
        }
    }

    private func listenerChanged(_ newState: NWListener.State) {
        switch newState {
        case .ready:
            let port = listener.port?.rawValue ?? 0
            let ready = state.withLock { s -> CheckedContinuation<UInt16, Error>? in
                defer { s.ready = nil }
                return s.ready
            }
            if port == 0 {
                ready?.resume(throwing: OpenRouterOAuth.SignInError.listenerFailed)
            } else {
                ready?.resume(returning: port)
            }
        case .failed, .cancelled, .waiting:
            let ready = state.withLock { s -> CheckedContinuation<UInt16, Error>? in
                defer { s.ready = nil }
                return s.ready
            }
            ready?.resume(throwing: OpenRouterOAuth.SignInError.listenerFailed)
            finish(.failure(OpenRouterOAuth.SignInError.listenerFailed))
        default:
            break
        }
    }

    private func accept(_ connection: NWConnection) {
        connection.start(queue: queue)
        receive(on: connection, buffered: Data())
    }

    private func receive(on connection: NWConnection, buffered: Data) {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 8192) { [weak self] data, _, isComplete, error in
            guard let self else {
                connection.cancel()
                return
            }
            var buffer = buffered
            if let data { buffer.append(data) }
            if let target = OpenRouterOAuth.requestTarget(fromRequestHead: buffer) {
                self.answer(connection, target: target)
            } else if isComplete || error != nil || buffer.count > Self.maxRequestHead {
                connection.cancel()
            } else {
                self.receive(on: connection, buffered: buffer)
            }
        }
    }

    private func answer(_ connection: NWConnection, target: String) {
        let outcome = outcomeOfTarget(target)
        connection.send(content: OpenRouterOAuth.httpResponse(for: outcome), completion: .contentProcessed { _ in
            connection.cancel()
        })
        switch outcome {
        case .code(let code):
            finish(.success(code))
        case .denied:
            finish(.failure(OpenRouterOAuth.SignInError.denied))
        case .foreign, .notFound:
            break
        }
    }

    /// Waits for the code. Ends with `.timedOut` after `timeout`, or `.cancelled` if the calling task is cancelled.
    func waitForCode(timeout: TimeInterval) async throws -> Grant {
        queue.asyncAfter(deadline: .now() + timeout) { [weak self] in
            self?.finish(.failure(OpenRouterOAuth.SignInError.timedOut))
        }
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Grant, Error>) in
                let early = state.withLock { s -> Result<Grant, Error>? in
                    if let outcome = s.outcome { return outcome }
                    s.waiter = continuation
                    return nil
                }
                if let early { continuation.resume(with: early) }
            }
        } onCancel: {
            finish(.failure(OpenRouterOAuth.SignInError.cancelled))
        }
    }

    /// Records the first outcome and wakes the waiter; later outcomes are ignored.
    private func finish(_ result: Result<Grant, Error>) {
        let waiter = state.withLock { s -> CheckedContinuation<Grant, Error>? in
            guard s.outcome == nil else { return nil }
            s.outcome = result
            defer { s.waiter = nil }
            return s.waiter
        }
        waiter?.resume(with: result)
    }

    func stop() {
        listener.cancel()
    }
}
