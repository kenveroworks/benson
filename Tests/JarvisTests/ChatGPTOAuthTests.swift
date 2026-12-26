import Foundation
import os
import Security
import XCTest
@testable import JarvisCore

/// Stands in for auth.openai.com and api.openai.com.
final class MockChatGPTServer: URLProtocol, @unchecked Sendable {
    typealias Handler = @Sendable (_ path: String, _ form: [String: String], _ request: URLRequest) -> (status: Int, body: String)
    private static let handler = OSAllocatedUnfairLock<Handler?>(initialState: nil)

    static func session(_ newHandler: @escaping Handler) -> URLSession {
        handler.withLock { $0 = newHandler }
        let config = URLSessionConfiguration.ephemeral
        config.protocolClasses = [MockChatGPTServer.self]
        return URLSession(configuration: config)
    }

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

    override func startLoading() {
        guard let handle = Self.handler.withLock({ $0 }), let url = request.url else {
            client?.urlProtocol(self, didFailWithError: URLError(.badServerResponse))
            return
        }
        let (status, body) = handle(url.path, Self.form(String(decoding: Self.body(of: request), as: UTF8.self)), request)
        if status == 0 {
            client?.urlProtocol(self, didFailWithError: URLError(.notConnectedToInternet))
            return
        }
        let response = HTTPURLResponse(url: url, statusCode: status, httpVersion: "HTTP/1.1", headerFields: ["Content-Type": "application/json"])!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: Data(body.utf8))
        client?.urlProtocolDidFinishLoading(self)
    }

    override func stopLoading() {}

    static func form(_ text: String) -> [String: String] {
        let items = URLComponents(string: "http://x/?" + text)?.queryItems ?? []
        return Dictionary(items.map { ($0.name, $0.value ?? "") }) { first, _ in first }
    }

    private static func body(of request: URLRequest) -> Data {
        if let body = request.httpBody { return body }
        guard let stream = request.httpBodyStream else { return Data() }
        stream.open()
        defer { stream.close() }
        var data = Data()
        var buffer = [UInt8](repeating: 0, count: 4096)
        while stream.hasBytesAvailable {
            let read = stream.read(&buffer, maxLength: buffer.count)
            if read <= 0 { break }
            data.append(buffer, count: read)
        }
        return data
    }
}

/// Writes ID tokens the way OpenAI does, with a key of its own.
struct FakeTokenIssuer: @unchecked Sendable {
    let key: SecKey
    let keyID = "test-key"

    init() {
        let attributes: [CFString: Any] = [kSecAttrKeyType: kSecAttrKeyTypeRSA, kSecAttrKeySizeInBits: 2048]
        key = SecKeyCreateRandomKey(attributes as CFDictionary, nil)!
    }

    /// The public key as OpenAI's JWKS would list it.
    var signingKeys: String {
        let der = SecKeyCopyExternalRepresentation(SecKeyCopyPublicKey(key)!, nil)! as Data
        var rest = der[...]
        func open() -> Data {
            rest = rest.dropFirst()
            var length = Int(rest.removeFirst())
            if length >= 0x80 {
                let count = length & 0x7F
                length = rest.prefix(count).reduce(0) { $0 << 8 | Int($1) }
                rest = rest.dropFirst(count)
            }
            return Data(rest.prefix(length))
        }
        _ = open()
        let modulus = open()
        rest = rest.dropFirst(modulus.count)
        let exponent = open()
        return #"{"keys":[{"kty":"RSA","kid":"\#(keyID)","alg":"RS256","n":"\#(OpenRouterOAuth.base64URL(Data(modulus.drop { $0 == 0 })))","e":"\#(OpenRouterOAuth.base64URL(exponent))"}]}"#
    }

    func idToken(_ claims: [String: Any], alg: String = "RS256") -> String {
        func part(_ json: [String: Any]) -> String {
            OpenRouterOAuth.base64URL(try! JSONSerialization.data(withJSONObject: json, options: [.sortedKeys]))
        }
        let signed = part(["alg": alg, "kid": keyID]) + "." + part(claims)
        let signature = SecKeyCreateSignature(key, .rsaSignatureMessagePKCS1v15SHA256, Data(signed.utf8) as CFData, nil)! as Data
        return signed + "." + OpenRouterOAuth.base64URL(signature)
    }

    func claims(clientID: String = "oaiapp_1", nonce: String, subject: String = "user-1") -> [String: Any] {
        [
            "iss": ChatGPTOAuth.issuer, "aud": clientID, "sub": subject, "email": "a@example.com", "nonce": nonce,
            "exp": Date().timeIntervalSince1970 + 600
        ]
    }
}

final class ChatGPTOAuthTests: XCTestCase {
    private static let issuer = FakeTokenIssuer()
    private let hostID = "urn:uuid:00000000-0000-4000-8000-000000000000"

    private func query(_ url: URL) -> [String: String] {
        Dictionary(uniqueKeysWithValues: (URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems ?? []).map { ($0.name, $0.value ?? "") })
    }

    // MARK: - Authorization page

    func testTheFirstSignInRegistersBenson() {
        let attempt = ChatGPTOAuth.Attempt(pkce: .init(verifier: "v3rifier", challenge: "ch", state: "st"), nonce: "no")
        let url = ChatGPTOAuth.authorizationURL(
            callbackURL: ChatGPTOAuth.callbackURL(port: 51423), attempt: attempt, registration: nil, hostID: hostID
        )
        XCTAssertTrue(url.absoluteString.hasPrefix("https://auth.openai.com/api/accounts/authorize?"))
        XCTAssertEqual(query(url), [
            "client_id": "dynamic_agent_client",
            "agent_name_hint": "Benson",
            "ext_agent_host_id": hostID,
            "response_type": "code",
            "redirect_uri": "http://127.0.0.1:51423/auth/callback",
            "scope": "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct",
            "resource": "https://api.openai.com/v1",
            "state": "st", "nonce": "no", "code_challenge": "ch", "code_challenge_method": "S256"
        ])
        XCTAssertFalse(url.absoluteString.contains("v3rifier"), "The verifier never goes in a URL")
        XCTAssertFalse(url.absoluteString.contains("+"), "Spaces are written as %20")
    }

    func testALaterSignInUsesTheSavedRegistration() {
        let url = ChatGPTOAuth.authorizationURL(
            callbackURL: ChatGPTOAuth.callbackURL(port: 1), attempt: .init(),
            registration: .init(clientID: "oaiapp_1", subject: "user-1", email: "a+b@example.com"), hostID: hostID
        )
        XCTAssertEqual(query(url)["client_id"], "oaiapp_1")
        XCTAssertEqual(query(url)["login_hint"], "a+b@example.com")
        XCTAssertNil(query(url)["agent_name_hint"], "The name belongs to a new registration only")
        XCTAssertTrue(url.absoluteString.contains("a%2Bb%40example.com"), "A plus would be read as a space")
    }

    func testEachSignInHasItsOwnValues() {
        let (a, b) = (ChatGPTOAuth.Attempt(), ChatGPTOAuth.Attempt())
        XCTAssertNotEqual(a.nonce, b.nonce)
        XCTAssertNotEqual(a.pkce.state, b.pkce.state)
    }

    // MARK: - Callback

    func testCallbackOutcomes() {
        func outcome(_ target: String) -> OAuthCallbackOutcome<ChatGPTOAuth.Grant> {
            ChatGPTOAuth.callbackOutcome(requestTarget: target, expectedState: "good")
        }
        XCTAssertEqual(outcome("/auth/callback?code=c&state=good&client_id=oaiapp_1&scope=a+b"), .code(.init(code: "c", clientID: "oaiapp_1")))
        XCTAssertEqual(outcome("/auth/callback?code=c&state=good"), .code(.init(code: "c", clientID: nil)))
        XCTAssertEqual(outcome("/auth/callback?code=c&state=good&iss=https%3A%2F%2Fauth.openai.com"), .code(.init(code: "c", clientID: nil)))
        XCTAssertEqual(outcome("/auth/callback?code=c&state=good&iss=https%3A%2F%2Fevil.example"), .foreign)
        XCTAssertEqual(outcome("/auth/callback?code=c&state=evil"), .foreign)
        XCTAssertEqual(outcome("/auth/callback?code=c&state=good&state=evil"), .foreign, "Two states are none")
        XCTAssertEqual(outcome("/auth/callback?error=access_denied&state=good"), .denied)
        XCTAssertEqual(outcome("/auth/callback?error=access_denied"), .foreign, "Any page could send this")
        XCTAssertEqual(outcome("/callback?code=c&state=good"), .notFound)
        XCTAssertEqual(outcome("/favicon.ico"), .notFound)
        XCTAssertEqual(outcome("/auth/callback?code=c&state=good&client_id=dynamic_agent_client"), .code(.init(code: "c", clientID: nil)),
                       "That is no client ID of ours")
    }

    // MARK: - Tokens

    func testTokenRequests() throws {
        func form(_ request: URLRequest) -> [String: String] { MockChatGPTServer.form(String(decoding: request.httpBody ?? Data(), as: UTF8.self)) }
        let exchange = ChatGPTOAuth.exchangeRequest(
            grant: .init(code: "c", clientID: nil), clientID: "oaiapp_1", verifier: "v", callbackURL: ChatGPTOAuth.callbackURL(port: 7)
        )
        XCTAssertEqual(exchange.url, ChatGPTOAuth.tokenURL)
        XCTAssertEqual(exchange.value(forHTTPHeaderField: "Content-Type"), "application/x-www-form-urlencoded")
        XCTAssertEqual(form(exchange), [
            "grant_type": "authorization_code", "client_id": "oaiapp_1", "code": "c", "code_verifier": "v",
            "redirect_uri": "http://127.0.0.1:7/auth/callback", "resource": "https://api.openai.com/v1"
        ])
        XCTAssertEqual(form(ChatGPTOAuth.refreshRequest(refreshToken: "r+/=", clientID: "oaiapp_1")), [
            "grant_type": "refresh_token", "client_id": "oaiapp_1", "refresh_token": "r+/=", "resource": "https://api.openai.com/v1"
        ])
        let revoke = ChatGPTOAuth.revokeRequest(refreshToken: "r", clientID: "oaiapp_1")
        XCTAssertEqual(revoke.url, ChatGPTOAuth.revokeURL)
        XCTAssertEqual(form(revoke), ["token": "r", "token_type_hint": "refresh_token", "client_id": "oaiapp_1"])
    }

    func testTokenReplies() throws {
        let reply = try ChatGPTOAuth.parseTokenReply(status: 200, data: Data(#"""
        {"access_token":"a","refresh_token":"r","id_token":"i","token_type":"Bearer","expires_in":3600,
         "scope":"openid chatgpt.tokens.use.direct","earliest_refresh_at":"2026-12-26T10:00:00Z"}
        """#.utf8))
        XCTAssertEqual(reply.accessToken, "a")
        XCTAssertEqual(reply.expiresIn, 3600)
        XCTAssertEqual(reply.scopes, ["openid", "chatgpt.tokens.use.direct"])
        XCTAssertEqual(reply.earliestRefreshAt, Date(timeIntervalSince1970: 1_798_279_200))
        let numeric = try ChatGPTOAuth.parseTokenReply(status: 200, data: Data(#"{"access_token":"a","expires_in":1,"earliest_refresh_at":1798279200}"#.utf8))
        XCTAssertEqual(numeric.earliestRefreshAt, reply.earliestRefreshAt)
        XCTAssertNil(numeric.scopes)

        for bad in ["{}", "nonsense", #"{"access_token":"a"}"#, #"{"access_token":"a","expires_in":0}"#, #"{"access_token":"a","expires_in":1,"token_type":"mac"}"#] {
            XCTAssertThrowsError(try ChatGPTOAuth.parseTokenReply(status: 200, data: Data(bad.utf8)), bad) {
                XCTAssertEqual($0 as? ChatGPTOAuth.SignInError, .invalidResponse)
            }
        }
    }

    func testOnlyAUsedUpRefreshTokenEndsTheSignIn() {
        func refusal(_ status: Int, _ body: String) -> ChatGPTOAuth.TokenError? {
            do { _ = try ChatGPTOAuth.parseTokenReply(status: status, data: Data(body.utf8)) } catch { return error as? ChatGPTOAuth.TokenError }
            return nil
        }
        XCTAssertEqual(refusal(400, #"{"error":"invalid_grant"}"#)?.endsSignIn, true)
        XCTAssertEqual(refusal(401, #"{"error":{"code":"refresh_token_reused"}}"#)?.endsSignIn, true)
        XCTAssertEqual(refusal(503, "<html>")?.endsSignIn, false)
        XCTAssertEqual(refusal(400, #"{"error":"invalid_client"}"#)?.endsSignIn, false)
    }

    // MARK: - Identity

    func testIdentityNeedsEveryCheckToHold() throws {
        let issuer = Self.issuer
        let keys = ChatGPTOAuth.parseSigningKeys(Data(issuer.signingKeys.utf8))
        XCTAssertEqual(keys.count, 1)
        func identity(_ token: String, clientID: String = "oaiapp_1") throws -> ChatGPTOAuth.Identity {
            try ChatGPTOAuth.verifiedIdentity(idToken: token, clientID: clientID, nonce: "n", keys: keys)
        }
        let good = issuer.claims(nonce: "n")
        XCTAssertEqual(try identity(issuer.idToken(good)), .init(subject: "user-1", email: "a@example.com"))

        func refused(_ token: String, _ why: String, clientID: String = "oaiapp_1") {
            XCTAssertThrowsError(try identity(token, clientID: clientID), why) {
                XCTAssertEqual($0 as? ChatGPTOAuth.SignInError, .unverifiedIdentity, why)
            }
        }
        func changed(_ key: String, _ value: Any?) -> String {
            var claims = good
            claims[key] = value
            return issuer.idToken(claims)
        }
        refused(changed("iss", "https://evil.example"), "another issuer")
        refused(changed("aud", "oaiapp_2"), "another app")
        refused(changed("aud", ["oaiapp_1", "oaiapp_2"]), "two apps, and it does not say it is for us")
        refused(changed("nonce", "old"), "another sign-in")
        refused(changed("nonce", nil), "no sign-in at all")
        refused(changed("exp", Date().timeIntervalSince1970 - 3_600), "expired")
        refused(changed("sub", ""), "nobody")
        refused(issuer.idToken(good, alg: "none"), "an unsigned token")
        refused(FakeTokenIssuer().idToken(good), "somebody else's signature")
        refused("a.b", "not a token")
        let parts = issuer.idToken(good).split(separator: ".")
        let other = issuer.idToken(issuer.claims(nonce: "n", subject: "user-2")).split(separator: ".")
        refused("\(parts[0]).\(other[1]).\(parts[2])", "changed after signing")
    }

    // MARK: - Whole flow

    /// Plays the browser: reads the page's address and comes back the way OpenAI does.
    private func browser(_ items: @escaping @Sendable (_ page: [String: String]) -> String) -> @Sendable (URL) async -> Bool {
        { url in
            let page = MockChatGPTServer.form(url.query(percentEncoded: true) ?? "")
            guard let callback = page["redirect_uri"].flatMap(URL.init(string:)) else { return false }
            let session = URLSession(configuration: .ephemeral)
            _ = try? await session.data(from: URL(string: "/favicon.ico", relativeTo: callback)!)
            _ = try? await session.data(from: URL(string: "/auth/callback?code=forged&state=wrong", relativeTo: callback)!)
            _ = try? await session.data(from: URL(string: "/auth/callback?" + items(page), relativeTo: callback)!)
            return true
        }
    }

    private func server(
        nonce: OSAllocatedUnfairLock<String>,
        challenge: OSAllocatedUnfairLock<String>,
        subject: String = "user-1",
        scope: String = "openid chatgpt.tokens.use.direct"
    ) -> URLSession {
        let issuer = Self.issuer
        return MockChatGPTServer.session { path, form, _ in
            if path == "/.well-known/jwks.json" { return (200, issuer.signingKeys) }
            guard path == "/api/accounts/oauth/token", form["code"] == "real",
                  OpenRouterOAuth.codeChallenge(for: form["code_verifier"] ?? "") == challenge.withLock({ $0 }) else {
                return (400, #"{"error":"invalid_grant"}"#)
            }
            let token = issuer.idToken(issuer.claims(clientID: form["client_id"] ?? "", nonce: nonce.withLock { $0 }, subject: subject))
            return (200, #"{"access_token":"a1","refresh_token":"r1","id_token":"\#(token)","token_type":"Bearer","expires_in":3600,"scope":"\#(scope)"}"#)
        }
    }

    private func signIn(
        registration: ChatGPTRegistration? = nil,
        subject: String = "user-1",
        scope: String = "openid chatgpt.tokens.use.direct",
        returnedClientID: String? = "oaiapp_1",
        registered: OSAllocatedUnfairLock<[ChatGPTRegistration]> = .init(initialState: [])
    ) async throws -> ChatGPTOAuth.SignIn {
        let (nonce, challenge) = (OSAllocatedUnfairLock(initialState: ""), OSAllocatedUnfairLock(initialState: ""))
        return try await ChatGPTOAuth.signIn(
            registration: registration, hostID: hostID,
            session: server(nonce: nonce, challenge: challenge, subject: subject, scope: scope), timeout: 20,
            onRegistered: { new in registered.withLock { $0.append(new) } },
            openURL: browser { page in
                nonce.withLock { $0 = page["nonce"] ?? "" }
                challenge.withLock { $0 = page["code_challenge"] ?? "" }
                return "code=real&state=\(page["state"] ?? "")" + (returnedClientID.map { "&client_id=\($0)" } ?? "")
            }
        )
    }

    private func failure(_ body: () async throws -> ChatGPTOAuth.SignIn) async -> ChatGPTOAuth.SignInError? {
        do { _ = try await body() } catch { return error as? ChatGPTOAuth.SignInError }
        return nil
    }

    func testAFirstSignIn() async throws {
        let registered = OSAllocatedUnfairLock<[ChatGPTRegistration]>(initialState: [])
        let result = try await signIn(registered: registered)
        XCTAssertEqual(result.registration, .init(clientID: "oaiapp_1", subject: "user-1", email: "a@example.com"))
        XCTAssertEqual(result.credential.accessToken, "a1")
        XCTAssertEqual(result.credential.refreshToken, "r1")
        XCTAssertEqual(result.credential.clientID, "oaiapp_1")
        XCTAssertEqual(result.credential.expiresAt.timeIntervalSinceNow, 3_600, accuracy: 30)
        XCTAssertEqual(registered.withLock { $0 }, [.init(clientID: "oaiapp_1")], "Known before the code is traded in")
    }

    func testSigningInAgainKeepsTheAccount() async throws {
        let saved = ChatGPTRegistration(clientID: "oaiapp_1", subject: "user-1", email: "a@example.com")
        let registered = OSAllocatedUnfairLock<[ChatGPTRegistration]>(initialState: [])
        let again = try await signIn(registration: saved, returnedClientID: nil, registered: registered)
        XCTAssertEqual(again.registration, saved)
        XCTAssertTrue(registered.withLock { $0 }.isEmpty, "Nothing new was registered")
        let otherSubject = await failure { try await self.signIn(registration: saved, subject: "user-2", returnedClientID: nil) }
        XCTAssertEqual(otherSubject, .differentAccount)
        let otherClient = await failure { try await self.signIn(registration: saved, returnedClientID: "oaiapp_9") }
        XCTAssertEqual(otherClient, .differentAccount)
    }

    func testSignInWithoutThePlanOrWithoutARegistrationFails() async {
        let noPlan = await failure { try await self.signIn(scope: "openid email") }
        XCTAssertEqual(noPlan, .planNotShared)
        let unregistered = await failure { try await self.signIn(returnedClientID: nil) }
        XCTAssertEqual(unregistered, .invalidResponse)
    }

    func testDenyingTimingOutAndNoBrowser() async {
        let session = MockChatGPTServer.session { _, _, _ in (500, "") }
        let denied = await failure {
            try await ChatGPTOAuth.signIn(registration: nil, hostID: self.hostID, session: session, timeout: 20,
                                          openURL: self.browser { "error=access_denied&state=\($0["state"] ?? "")" })
        }
        XCTAssertEqual(denied, .denied)
        let late = await failure {
            try await ChatGPTOAuth.signIn(registration: nil, hostID: self.hostID, session: session, timeout: 0.3) { _ in true }
        }
        XCTAssertEqual(late, .timedOut)
        let noBrowser = await failure {
            try await ChatGPTOAuth.signIn(registration: nil, hostID: self.hostID, session: session, timeout: 5) { _ in false }
        }
        XCTAssertEqual(noBrowser, .browserUnavailable)
    }

    func testMessagesAreInPlainWords() throws {
        let errors: [ChatGPTOAuth.SignInError] = [
            .denied, .timedOut, .cancelled, .browserUnavailable, .listenerFailed, .planNotShared, .differentAccount,
            .unverifiedIdentity, .exchangeFailed(status: 500, code: "x"), .invalidResponse
        ]
        for error in errors {
            let text = try XCTUnwrap(error.errorDescription)
            XCTAssertFalse(text.contains("\u{2014}"), "No em dashes in UI text")
            XCTAssertFalse(text.lowercased().contains("key"), "A plan has no key: \(text)")
        }
    }
}
