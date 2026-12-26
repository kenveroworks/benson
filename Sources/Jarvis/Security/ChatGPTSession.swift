import Foundation
import Security

/// The tokens of one ChatGPT sign-in.
public struct ChatGPTCredential: Codable, Equatable, Sendable {
    public var clientID: String
    public var subject: String
    public var accessToken: String
    /// Works once: each refresh brings the next one.
    public var refreshToken: String
    public var expiresAt: Date
    public var earliestRefreshAt: Date?
}

/// Benson's registration with one ChatGPT account. OpenAI ties the client ID to that account and workspace, so another
/// account needs another registration.
public struct ChatGPTRegistration: Codable, Equatable, Sendable {
    public var clientID: String
    /// Nil until a sign-in has gone all the way through.
    public var subject: String?
    public var email: String?

    public init(clientID: String, subject: String? = nil, email: String? = nil) {
        self.clientID = clientID
        self.subject = subject
        self.email = email
    }
}

/// Where the sign-in is kept: the Keychain in the app, memory in tests.
struct ChatGPTVault: Sendable {
    var credential: @Sendable () -> ChatGPTCredential?
    /// Nil removes it.
    var saveCredential: @Sendable (ChatGPTCredential?) -> OSStatus
    var registration: @Sendable () -> ChatGPTRegistration?
    var saveRegistration: @Sendable (ChatGPTRegistration?) -> OSStatus

    static let keychain = ChatGPTVault(
        credential: { load(.chatGPT) },
        saveCredential: { save($0, for: .chatGPT) },
        registration: { load(.chatGPTRegistration) },
        saveRegistration: { save($0, for: .chatGPTRegistration) }
    )

    private static func load<Value: Decodable>(_ account: KeychainStore.Account) -> Value? {
        KeychainStore.load(account).flatMap { try? JSONDecoder().decode(Value.self, from: Data($0.utf8)) }
    }

    private static func save<Value: Encodable>(_ value: Value?, for account: KeychainStore.Account) -> OSStatus {
        guard let value else { return KeychainStore.saveWithStatus("", for: account) }
        guard let data = try? JSONEncoder().encode(value) else { return errSecParam }
        return KeychainStore.saveWithStatus(String(decoding: data, as: UTF8.self), for: account)
    }
}

/// Hands out a working access token for the signed-in ChatGPT account, and keeps the sign-in alive.
///
/// An access token lasts an hour. It is replaced shortly before that, also while Benson has nothing to do: OpenAI turns
/// down a refresh token that has not been used for some hours, long before its 30 days are over (seen in December 2026,
/// github.com/openai/sign-in-with-chatgpt-devkit/issues/5). After a night with the Mac asleep that can still happen, and
/// the user then signs in again.
public actor ChatGPTSession {
    public static let shared = ChatGPTSession(
        vault: .keychain,
        urlSession: LLMNetworking.makeHardenedSession(requestTimeout: 20, resourceTimeout: 30),
        onChange: { await AppState.shared.refreshKeychainStatus() }
    )

    /// A request never starts with a token that is about to run out.
    public static let requestMargin: TimeInterval = 120
    /// Ahead of time, while nobody waits for it.
    public static let idleMargin: TimeInterval = 600
    private static let checkInterval: Duration = .seconds(300)

    private let vault: ChatGPTVault
    private let urlSession: URLSession
    private let now: @Sendable () -> Date
    /// The sign-in began or ended.
    private let onChange: @Sendable () async -> Void
    private var refreshing: Task<ChatGPTCredential, Error>?
    private var keepingFresh: Task<Void, Never>?

    init(
        vault: ChatGPTVault,
        urlSession: URLSession,
        now: @escaping @Sendable () -> Date = { Date() },
        onChange: @escaping @Sendable () async -> Void = {}
    ) {
        self.vault = vault
        self.urlSession = urlSession
        self.now = now
        self.onChange = onChange
    }

    /// This Mac, as OpenAI asks each app to name the place it runs in. Random, and it says nothing about the user.
    static func hostID(in defaults: UserDefaults = .standard) -> String {
        let key = "jarvis.chatGPT.hostID"
        if let saved = defaults.string(forKey: key), saved.hasPrefix("urn:uuid:") { return saved }
        let made = "urn:uuid:\(UUID().uuidString.lowercased())"
        defaults.set(made, forKey: key)
        return made
    }

    // MARK: - Token

    /// A token that still works for at least `margin` seconds, refreshed first when needed.
    /// Throws `ChatGPTPlanError.signInNeeded` when only signing in again helps.
    public func accessToken(margin: TimeInterval = requestMargin) async throws -> String {
        guard let credential = vault.credential() else { throw ChatGPTPlanError.signInNeeded }
        let secondsLeft = credential.expiresAt.timeIntervalSince(now())
        if secondsLeft > margin { return credential.accessToken }
        let stillWorks = secondsLeft > 5
        if stillWorks, let earliest = credential.earliestRefreshAt, earliest > now() { return credential.accessToken }
        do {
            return try await refreshed(credential).accessToken
        } catch let error where stillWorks && (error as? ChatGPTPlanError) != .signInNeeded {
            // Offline or a passing server problem: the old token is good for a little longer.
            return credential.accessToken
        }
    }

    /// Another token than `rejected`, which OpenAI turned down before its time.
    func accessToken(insteadOf rejected: String) async throws -> String {
        guard let credential = vault.credential() else { throw ChatGPTPlanError.signInNeeded }
        // Another request may have replaced it in the meantime.
        guard credential.accessToken == rejected else { return credential.accessToken }
        return try await refreshed(credential).accessToken
    }

    /// One refresh at a time, because each refresh token works once. It runs in a task of its own: stopping a command
    /// must not cut it off between using up the old token and saving the new one.
    private func refreshed(_ credential: ChatGPTCredential) async throws -> ChatGPTCredential {
        if let refreshing { return try await refreshing.value }
        let task = Task { try await refresh(credential) }
        refreshing = task
        defer { refreshing = nil }
        return try await task.value
    }

    private func refresh(_ old: ChatGPTCredential) async throws -> ChatGPTCredential {
        let reply: ChatGPTOAuth.TokenReply
        do {
            reply = try await ChatGPTOAuth.requestTokens(
                ChatGPTOAuth.refreshRequest(refreshToken: old.refreshToken, clientID: old.clientID), session: urlSession
            )
        } catch let error as ChatGPTOAuth.TokenError {
            guard error.endsSignIn else { throw LLMClientError.httpError(error.status, error.code ?? "") }
            await endSignIn(of: old)
            throw ChatGPTPlanError.signInNeeded
        } catch is ChatGPTOAuth.SignInError {
            throw LLMClientError.serverStreamError(type: "api_error", message: "Unexpected reply from ChatGPT sign-in")
        }
        // The reply comes straight from OpenAI over TLS, so its ID token is only compared, not verified once more.
        let subject = reply.idToken.flatMap { ChatGPTOAuth.unverifiedClaims($0)?["sub"] as? String }
        guard subject == nil || subject == old.subject, reply.scopes?.contains(ChatGPTOAuth.planScope) != false else {
            await endSignIn(of: old)
            throw ChatGPTPlanError.signInNeeded
        }
        // The user signed in anew while this was on its way: that one counts.
        if let current = vault.credential(), current.refreshToken != old.refreshToken { return current }
        var fresh = old
        fresh.accessToken = reply.accessToken
        fresh.refreshToken = reply.refreshToken ?? old.refreshToken
        fresh.expiresAt = now().addingTimeInterval(reply.expiresIn)
        fresh.earliestRefreshAt = reply.earliestRefreshAt
        _ = vault.saveCredential(fresh)
        return fresh
    }

    private func endSignIn(of credential: ChatGPTCredential) async {
        guard vault.credential()?.refreshToken == credential.refreshToken else { return }
        _ = vault.saveCredential(nil)
        await onChange()
    }

    /// Looks every few minutes whether the token needs replacing. Does nothing while signed out.
    public func startKeepingFresh() {
        guard keepingFresh == nil else { return }
        keepingFresh = Task { [weak self] in
            while !Task.isCancelled {
                _ = try? await self?.accessToken(margin: Self.idleMargin)
                try? await Task.sleep(for: Self.checkInterval)
            }
        }
    }

    // MARK: - Signing in and out

    /// Runs the browser sign-in and keeps the result.
    /// - Parameter asNewAccount: register Benson with whichever account the user picks, instead of the one it knows.
    func signIn(
        asNewAccount: Bool = false,
        hostID: String = hostID(),
        openURL: @escaping @Sendable (URL) async -> Bool
    ) async throws {
        let vault = vault
        let result = try await ChatGPTOAuth.signIn(
            registration: asNewAccount ? nil : vault.registration(),
            hostID: hostID,
            session: urlSession,
            onRegistered: { _ = vault.saveRegistration($0) },
            openURL: openURL
        )
        let status = vault.saveCredential(result.credential)
        guard status == errSecSuccess else { throw KeychainFailure(status: status) }
        _ = vault.saveRegistration(result.registration)
        await onChange()
    }

    struct KeychainFailure: LocalizedError {
        let status: OSStatus
        var errorDescription: String? { "Could not save the sign-in: \(KeychainStore.describeError(status))" }
    }

    /// Forgets the tokens on this Mac and asks OpenAI to end the session. False when OpenAI did not confirm that.
    func signOut() async -> Bool {
        // A refresh on its way would bring the sign-in back.
        if let refreshing { _ = try? await refreshing.value }
        guard let credential = vault.credential() else { return true }
        await endSignIn(of: credential)
        let request = ChatGPTOAuth.revokeRequest(refreshToken: credential.refreshToken, clientID: credential.clientID)
        for attempt in 1...2 {
            if let (_, response) = try? await urlSession.data(for: request), (response as? HTTPURLResponse)?.statusCode == 200 { return true }
            if attempt == 1 { try? await Task.sleep(for: .milliseconds(500)) }
        }
        return false
    }
}
