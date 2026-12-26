import CryptoKit
import Foundation
import Security

/// "Continue with ChatGPT": OpenAI's Sign in with ChatGPT for open-source apps, which lets Benson run on the user's
/// ChatGPT plan. As documented at developers.openai.com/siwc/token-sharing-open-source (checked December 2026).
///
/// 1. Benson listens on a free loopback port and opens OpenAI's authorization page. The first time it asks for a new
///    registration (`client_id=dynamic_agent_client`); after that it uses the client ID it was given.
/// 2. Once the user approves, the browser comes back with `code`, `state` and, for a new registration, `client_id`.
/// 3. Benson trades the code for an access token (one hour), a refresh token (30 days, replaced at each use) and an ID
///    token, and checks the ID token's signature and that the plan may be used.
///
/// There is no client secret. Only what belongs to one account goes to the Keychain (`ChatGPTSession`).
public enum ChatGPTOAuth {
    public static let issuer = "https://auth.openai.com"
    public static let authorizeURL = URL(string: "https://auth.openai.com/api/accounts/authorize")!
    public static let tokenURL = URL(string: "https://auth.openai.com/api/accounts/oauth/token")!
    public static let revokeURL = URL(string: "https://auth.openai.com/api/accounts/oauth/revoke")!
    public static let signingKeysURL = URL(string: "https://auth.openai.com/.well-known/jwks.json")!
    /// Where the user sees what Benson has used, and sets how much it may use.
    public static let usageURL = URL(string: "https://chatgpt.com/settings/usage")!
    public static let resource = "https://api.openai.com/v1"
    public static let callbackPath = "/auth/callback"
    /// Asks for a new registration. Never saved, and never used for a token.
    public static let newRegistrationClientID = "dynamic_agent_client"
    public static let appName = "Benson"
    /// Without this scope the account is signed in but its plan may not be used.
    public static let planScope = "chatgpt.tokens.use.direct"
    public static let scopes = ["openid", "profile", "email", "offline_access", "resource.invoke", planScope]

    public enum SignInError: Error, Equatable, LocalizedError {
        case denied
        case timedOut
        case cancelled
        case browserUnavailable
        case listenerFailed
        /// Signed in, but without the permission to use the plan.
        case planNotShared
        /// Another account than the one Benson is registered with.
        case differentAccount
        case unverifiedIdentity
        case exchangeFailed(status: Int, code: String?)
        case invalidResponse

        public var errorDescription: String? {
            switch self {
            case .denied: return "Sign-in was cancelled in the browser."
            case .timedOut: return "Sign-in timed out. Try again."
            case .cancelled: return "Sign-in stopped."
            case .browserUnavailable: return "Benson could not open your browser."
            case .listenerFailed: return "Benson could not start sign-in on this Mac. Try again."
            case .planNotShared: return "ChatGPT did not let Benson use your plan. Sign in again and allow it. It needs ChatGPT Plus or Pro."
            case .differentAccount: return "That is another ChatGPT account. Choose \u{201C}Use Another Account\u{201D} to switch."
            case .unverifiedIdentity: return "Benson could not verify the reply from ChatGPT. Try again."
            case .exchangeFailed(let status, _): return "ChatGPT could not finish sign-in (HTTP \(status)). Try again."
            case .invalidResponse: return "ChatGPT sent an unexpected reply. Try again."
            }
        }
    }

    // MARK: - Authorization page

    /// The random values of one sign-in.
    public struct Attempt: Sendable, Equatable {
        public let pkce: OpenRouterOAuth.PKCE
        /// Comes back inside the ID token, which ties the token to this sign-in.
        public let nonce: String

        public init(pkce: OpenRouterOAuth.PKCE = OpenRouterOAuth.makePKCE(), nonce: String = OpenRouterOAuth.randomURLSafeString()) {
            self.pkce = pkce
            self.nonce = nonce
        }
    }

    /// OpenAI accepts any port here, but only `127.0.0.1` and not `localhost`.
    public static func callbackURL(port: UInt16) -> URL {
        URL(string: "http://127.0.0.1:\(port)\(callbackPath)")!
    }

    public static func authorizationURL(
        callbackURL: URL,
        attempt: Attempt,
        registration: ChatGPTRegistration?,
        hostID: String
    ) -> URL {
        var items: [(String, String)] = [
            ("client_id", registration?.clientID ?? newRegistrationClientID),
            ("response_type", "code"),
            ("redirect_uri", callbackURL.absoluteString),
            ("scope", scopes.joined(separator: " ")),
            ("resource", resource),
            ("state", attempt.pkce.state),
            ("nonce", attempt.nonce),
            ("code_challenge", attempt.pkce.challenge),
            ("code_challenge_method", "S256"),
            ("ext_agent_host_id", hostID)
        ]
        if registration == nil {
            items.append(("agent_name_hint", appName))
        } else if let email = registration?.email {
            items.append(("login_hint", email))
        }
        var components = URLComponents(url: authorizeURL, resolvingAgainstBaseURL: false)!
        components.percentEncodedQuery = formEncoded(items)
        return components.url!
    }

    static func formEncoded(_ items: [(String, String)]) -> String {
        var allowed = CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789")
        allowed.insert(charactersIn: "-._~")
        return items
            .map { "\($0.0)=\($0.1.addingPercentEncoding(withAllowedCharacters: allowed) ?? $0.1)" }
            .joined(separator: "&")
    }

    // MARK: - Callback

    public struct Grant: Equatable, Sendable {
        public let code: String
        /// The client ID of a new registration. A sign-in with a saved one may leave it out.
        public let clientID: String?
    }

    /// Reads a request target such as `/auth/callback?code=...&state=...&client_id=...`.
    public static func callbackOutcome(requestTarget: String, expectedState: String) -> OAuthCallbackOutcome<Grant> {
        guard let components = URLComponents(string: "http://127.0.0.1" + requestTarget),
              components.path == callbackPath else { return .notFound }
        // Spaces arrive as "+", which only matters for the scopes, and those are read from the token reply.
        func value(_ name: String) -> String? {
            let values = (components.queryItems ?? []).filter { $0.name == name }.compactMap(\.value)
            return values.count == 1 && !values[0].isEmpty ? values[0] : nil
        }
        guard value("code") != nil || value("error") != nil else { return .notFound }
        guard value("state") == expectedState else { return .foreign }
        if let sender = value("iss"), sender != issuer { return .foreign }
        guard let code = value("code") else { return .denied }
        return .code(Grant(code: code, clientID: value("client_id").flatMap { isIssuedClientID($0) ? $0 : nil }))
    }

    static func isIssuedClientID(_ id: String) -> Bool {
        id != newRegistrationClientID && id.wholeMatch(of: /[A-Za-z0-9_-]{1,200}/) != nil
    }

    // MARK: - Tokens

    public struct TokenReply: Equatable, Sendable {
        public let accessToken: String
        public let refreshToken: String?
        public let idToken: String?
        public let expiresIn: TimeInterval
        /// Nil when the reply does not repeat them: nothing changed.
        public let scopes: Set<String>?
        /// Refreshing before this is turned down.
        public let earliestRefreshAt: Date?
    }

    /// A refusal from the token endpoint.
    public struct TokenError: Error, Equatable, Sendable {
        public let status: Int
        public let code: String?

        /// The refresh token is used up or revoked: only signing in again helps. Anything else may pass.
        public var endsSignIn: Bool {
            [
                "invalid_grant", "invalid_refresh_token", "token_expired", "refresh_token_expired",
                "refresh_token_invalidated", "refresh_token_reused"
            ].contains(code ?? "")
        }
    }

    static func tokenRequest(_ items: [(String, String)], to url: URL = tokenURL) -> URLRequest {
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        request.setValue("application/json", forHTTPHeaderField: "Accept")
        request.timeoutInterval = 20
        request.cachePolicy = .reloadIgnoringLocalCacheData
        request.httpBody = Data(formEncoded(items).utf8)
        return request
    }

    public static func exchangeRequest(grant: Grant, clientID: String, verifier: String, callbackURL: URL) -> URLRequest {
        tokenRequest([
            ("grant_type", "authorization_code"),
            ("client_id", clientID),
            ("code", grant.code),
            ("code_verifier", verifier),
            ("redirect_uri", callbackURL.absoluteString),
            ("resource", resource)
        ])
    }

    public static func refreshRequest(refreshToken: String, clientID: String) -> URLRequest {
        tokenRequest([
            ("grant_type", "refresh_token"),
            ("client_id", clientID),
            ("refresh_token", refreshToken),
            ("resource", resource)
        ])
    }

    public static func revokeRequest(refreshToken: String, clientID: String) -> URLRequest {
        tokenRequest([
            ("token", refreshToken),
            ("token_type_hint", "refresh_token"),
            ("client_id", clientID)
        ], to: revokeURL)
    }

    /// Error bodies are reduced to their code; tokens are never logged.
    public static func parseTokenReply(status: Int, data: Data) throws -> TokenReply {
        let root = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any]
        guard (200..<300).contains(status) else {
            let code = (root?["error"] as? String) ?? ((root?["error"] as? [String: Any])?["code"] as? String)
            throw TokenError(status: status, code: code)
        }
        func text(_ key: String) -> String? {
            (root?[key] as? String).flatMap { $0.isEmpty ? nil : $0 }
        }
        guard let accessToken = text("access_token"),
              (text("token_type") ?? "bearer").lowercased() == "bearer",
              let expiresIn = (root?["expires_in"] as? NSNumber)?.doubleValue, expiresIn > 0 else {
            throw SignInError.invalidResponse
        }
        return TokenReply(
            accessToken: accessToken,
            refreshToken: text("refresh_token"),
            idToken: text("id_token"),
            expiresIn: expiresIn,
            scopes: text("scope").map { Set($0.split(separator: " ").map(String.init)) },
            earliestRefreshAt: date(root?["earliest_refresh_at"])
        )
    }

    /// Seconds since 1970, or ISO 8601.
    private static func date(_ value: Any?) -> Date? {
        if let seconds = (value as? NSNumber)?.doubleValue { return Date(timeIntervalSince1970: seconds) }
        guard let text = value as? String else { return nil }
        if let seconds = Double(text) { return Date(timeIntervalSince1970: seconds) }
        let withFraction = Date.ISO8601FormatStyle(includingFractionalSeconds: true)
        return (try? withFraction.parse(text)) ?? (try? Date.ISO8601FormatStyle().parse(text))
    }

    static func requestTokens(_ request: URLRequest, session: URLSession) async throws -> TokenReply {
        let (data, response) = try await session.data(for: request)
        return try parseTokenReply(status: (response as? HTTPURLResponse)?.statusCode ?? 0, data: data)
    }

    // MARK: - Identity

    public struct Identity: Equatable, Sendable {
        /// Names the account, and stays the same.
        public let subject: String
        public let email: String?
    }

    /// One of OpenAI's public signing keys.
    public struct SigningKey: Equatable, Sendable {
        let id: String
        let modulus: Data
        let exponent: Data

        /// PKCS #1, which is what the Security framework reads.
        var secKey: SecKey? {
            func field(_ tag: UInt8, _ content: Data) -> Data {
                var length = Data()
                if content.count < 0x80 {
                    length.append(UInt8(content.count))
                } else {
                    let bytes = withUnsafeBytes(of: UInt32(content.count).bigEndian) { Data($0.drop { $0 == 0 }) }
                    length.append(0x80 | UInt8(bytes.count))
                    length.append(bytes)
                }
                return Data([tag]) + length + content
            }
            func integer(_ value: Data) -> Data {
                let trimmed = Data(value.drop { $0 == 0 })
                // A leading 1 bit would read as a negative number.
                return field(0x02, (trimmed.first ?? 0) & 0x80 == 0 ? trimmed : Data([0]) + trimmed)
            }
            let attributes: [CFString: Any] = [kSecAttrKeyType: kSecAttrKeyTypeRSA, kSecAttrKeyClass: kSecAttrKeyClassPublic]
            return SecKeyCreateWithData(field(0x30, integer(modulus) + integer(exponent)) as CFData, attributes as CFDictionary, nil)
        }
    }

    public static func parseSigningKeys(_ data: Data) -> [SigningKey] {
        let root = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any]
        return (root?["keys"] as? [[String: Any]] ?? []).compactMap { key in
            guard key["kty"] as? String == "RSA", let id = key["kid"] as? String,
                  let modulus = (key["n"] as? String).flatMap(dataFromBase64URL),
                  let exponent = (key["e"] as? String).flatMap(dataFromBase64URL) else { return nil }
            return SigningKey(id: id, modulus: modulus, exponent: exponent)
        }
    }

    static func dataFromBase64URL(_ text: String) -> Data? {
        let standard = text.replacingOccurrences(of: "-", with: "+").replacingOccurrences(of: "_", with: "/")
        return Data(base64Encoded: standard.padding(toLength: (standard.count + 3) / 4 * 4, withPad: "=", startingAt: 0))
    }

    /// The claims of a token, without any check of who wrote it.
    static func unverifiedClaims(_ token: String) -> [String: Any]? {
        let parts = token.split(separator: ".", omittingEmptySubsequences: false)
        guard parts.count == 3, let payload = dataFromBase64URL(String(parts[1])) else { return nil }
        return (try? JSONSerialization.jsonObject(with: payload)) as? [String: Any]
    }

    /// Who signed in, once the signature, issuer, audience, expiry and nonce all hold.
    public static func verifiedIdentity(
        idToken: String,
        clientID: String,
        nonce: String,
        keys: [SigningKey],
        now: Date = Date()
    ) throws -> Identity {
        let parts = idToken.split(separator: ".", omittingEmptySubsequences: false).map(String.init)
        guard parts.count == 3,
              let header = dataFromBase64URL(parts[0]).flatMap({ try? JSONSerialization.jsonObject(with: $0) }) as? [String: Any],
              header["alg"] as? String == "RS256",
              let key = keys.first(where: { $0.id == header["kid"] as? String })?.secKey,
              let signature = dataFromBase64URL(parts[2]),
              SecKeyVerifySignature(
                  key, .rsaSignatureMessagePKCS1v15SHA256,
                  Data("\(parts[0]).\(parts[1])".utf8) as CFData, signature as CFData, nil
              ),
              let claims = unverifiedClaims(idToken) else {
            throw SignInError.unverifiedIdentity
        }
        let audience = (claims["aud"] as? [String]) ?? [claims["aud"] as? String].compactMap(\.self)
        let clockTolerance: TimeInterval = 60
        guard claims["iss"] as? String == issuer,
              audience.contains(clientID),
              audience.count == 1 || claims["azp"] as? String == clientID,
              let expiry = (claims["exp"] as? NSNumber)?.doubleValue, expiry > now.timeIntervalSince1970 - clockTolerance,
              claims["nonce"] as? String == nonce,
              let subject = claims["sub"] as? String, !subject.isEmpty else {
            throw SignInError.unverifiedIdentity
        }
        return Identity(subject: subject, email: claims["email"] as? String)
    }

    // MARK: - Whole flow

    public struct SignIn: Equatable, Sendable {
        public let credential: ChatGPTCredential
        public let registration: ChatGPTRegistration
    }

    /// Runs the sign-in. `openURL` shows the authorization page and returns false if it could not. Cancelling the
    /// calling task stops the wait.
    /// - Parameters:
    ///   - registration: from an earlier sign-in. Nil registers Benson with whichever account the user picks.
    ///   - onRegistered: gets a new registration before the code is traded in, which can still fail. Kept, the next try
    ///     does not register Benson a second time.
    public static func signIn(
        registration: ChatGPTRegistration?,
        hostID: String,
        session: URLSession,
        timeout: TimeInterval = OpenRouterOAuth.defaultTimeout,
        onRegistered: @escaping @Sendable (ChatGPTRegistration) async -> Void = { _ in },
        openURL: @escaping @Sendable (URL) async -> Bool
    ) async throws -> SignIn {
        let attempt = Attempt()
        let (grant, callback) = try await authorize(
            attempt: attempt, registration: registration, hostID: hostID, timeout: timeout, openURL: openURL
        )
        try Task.checkCancellation()
        // The client ID of a saved registration belongs to its account: another one is not taken in its place.
        if let saved = registration?.clientID, let returned = grant.clientID, returned != saved { throw SignInError.differentAccount }
        guard let clientID = registration?.clientID ?? grant.clientID else { throw SignInError.invalidResponse }
        if registration == nil { await onRegistered(ChatGPTRegistration(clientID: clientID)) }

        let reply: TokenReply
        do {
            reply = try await requestTokens(
                exchangeRequest(grant: grant, clientID: clientID, verifier: attempt.pkce.verifier, callbackURL: callback), session: session
            )
        } catch let error as TokenError {
            throw SignInError.exchangeFailed(status: error.status, code: error.code)
        }
        guard let idToken = reply.idToken else { throw SignInError.invalidResponse }
        let (keys, _) = try await session.data(from: signingKeysURL)
        let identity = try verifiedIdentity(
            idToken: idToken, clientID: clientID, nonce: attempt.nonce, keys: parseSigningKeys(keys)
        )
        if let subject = registration?.subject, subject != identity.subject { throw SignInError.differentAccount }
        guard reply.scopes?.contains(planScope) == true else { throw SignInError.planNotShared }
        guard let refreshToken = reply.refreshToken else { throw SignInError.invalidResponse }
        return SignIn(
            credential: ChatGPTCredential(
                clientID: clientID,
                subject: identity.subject,
                accessToken: reply.accessToken,
                refreshToken: refreshToken,
                expiresAt: Date(timeIntervalSinceNow: reply.expiresIn),
                earliestRefreshAt: reply.earliestRefreshAt
            ),
            registration: ChatGPTRegistration(clientID: clientID, subject: identity.subject, email: identity.email)
        )
    }

    /// Shows the page and waits for the browser to come back.
    private static func authorize(
        attempt: Attempt,
        registration: ChatGPTRegistration?,
        hostID: String,
        timeout: TimeInterval,
        openURL: @escaping @Sendable (URL) async -> Bool
    ) async throws -> (Grant, URL) {
        do {
            let listener = try OAuthCallbackListener { callbackOutcome(requestTarget: $0, expectedState: attempt.pkce.state) }
            defer { listener.stop() }
            let callback = callbackURL(port: try await listener.start())
            let page = authorizationURL(callbackURL: callback, attempt: attempt, registration: registration, hostID: hostID)
            guard await openURL(page) else { throw SignInError.browserUnavailable }
            return (try await listener.waitForCode(timeout: timeout), callback)
        } catch let error as OpenRouterOAuth.SignInError {
            switch error {
            case .denied: throw SignInError.denied
            case .timedOut: throw SignInError.timedOut
            case .cancelled: throw SignInError.cancelled
            default: throw SignInError.listenerFailed
            }
        } catch let error as SignInError {
            throw error
        } catch {
            throw SignInError.listenerFailed
        }
    }
}
