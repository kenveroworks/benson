import AppKit
import Foundation
import os
import Security

/// Benson Pro: the same Benson with the AI included, so nobody needs a key of their own. The user signs in once in the browser,
/// and from then on Benson asks our own server. That one speaks like OpenRouter, chooses the model, and passes on what it gets only
/// to American companies that keep nothing. It keeps nothing of it either, only how many commands were used.
public enum BensonPro {
    public static let name = "Benson Pro"

    /// Nobody would see it if it could not be bought. `isShownKey` is for trying it out.
    static let isOnSale = true
    static let isShownKey = "jarvis.pro.shown"
    static var isOffered: Bool { isOnSale || UserDefaults.standard.bool(forKey: isShownKey) || KeychainStore.exists(.pro) }

    // MARK: - Where it is

    /// The server, and the page where people sign in, pay and see what they used.
    struct Place: Equatable, Sendable {
        let api: String
        let account: URL

        static let real = Place(api: "https://api.usebenson.com/v1", account: URL(string: "https://usebenson.com/account/")!)

        /// A server on this Mac, to try it out. Nothing but this Mac can be named here.
        static func here(port: Int) -> Place? {
            guard (1_024...65_535).contains(port) else { return nil }
            return Place(api: "http://localhost:\(port)/v1", account: URL(string: "http://localhost:\(port)/account/")!)
        }
    }

    static let practicePortKey = "jarvis.pro.practicePort"
    static let place: Place = Place.here(port: UserDefaults.standard.integer(forKey: practicePortKey)) ?? .real

    static func isServer(_ url: URL?, place: Place = place) -> Bool {
        guard let url, let own = URL(string: place.api), let host = url.host?.lowercased() else { return false }
        return host == own.host && url.port == own.port && url.scheme?.lowercased() == own.scheme
    }

    /// Its keys all begin like this. The key decides where a request goes (`OpenRouterCatalog.baseURL(for:)`), so one of these
    /// never reaches OpenRouter, and a key for OpenRouter never reaches our server.
    static func isKey(_ key: String) -> Bool { key.hasPrefix("kv_") }

    // MARK: - Sign-in

    static func service(_ place: Place = place) -> OpenRouterOAuth.Service {
        OpenRouterOAuth.Service(
            name: name, authorizeURL: place.account, exchangeURL: place.account.appendingPathComponent("token"),
            extra: [("app", "benson"), ("system", "mac")], takesPastedKey: false
        )
    }

    // MARK: - What is counted

    /// One command of the user's is one, however many requests it takes: they all carry its name.
    static let commandHeader = "X-Command"
    /// An early try, or a check beside a command. It takes no command by itself.
    static let besideHeader = "X-Beside"
    /// Why a live talk was refused. Nobody can read what else stands in such an answer.
    static let whyHeader = "X-Why"

    /// What several requests are for together: one mini app with its corrections, or all the looks of one watch.
    @TaskLocal static var together: String?
    static func newCommand() -> String { together ?? UUID().uuidString.lowercased() }

    static func name(_ request: inout URLRequest, command: String?, isBeside: Bool) {
        guard isServer(request.url) else { return }
        if let command { request.setValue(command, forHTTPHeaderField: commandHeader) }
        if isBeside { request.setValue("1", forHTTPHeaderField: besideHeader) }
    }

    /// The first answer to what was said was meant for Benson, so it is a command now. Nobody waits for this.
    static func count(_ command: String, key: String, session: URLSession = session) {
        guard isKey(key), let url = URL(string: place.api + "/command") else { return }
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("Bearer \(key)", forHTTPHeaderField: "Authorization")
        request.setValue(command, forHTTPHeaderField: commandHeader)
        let asked = request
        Task.detached(priority: .utility) { _ = try? await session.data(for: asked) }
    }

    static let session = LLMNetworking.makeHardenedSession(requestTimeout: 15, resourceTimeout: 20)

    // MARK: - What is left

    struct Plan: Codable, Equatable, Sendable {
        struct Share: Codable, Equatable, Sendable {
            let used: Int, of: Int
            var part: Double { of > 0 ? min(1, max(0, Double(used) / Double(of))) : 0 }
        }

        let active: Bool
        let commands: Share
        let images: Share
        /// Seconds of Live.
        var live: Share?
        /// Bought on top. They stay until they are used.
        let extra: Int
        /// The model the server works with now.
        var model: String?
        /// When the next month starts, in milliseconds since 1970. An older server doesn't say it.
        var ends: Double?
        /// Cancelled: it ends then, and nothing starts again.
        var leaves: Bool?

        /// What can still be asked of the AI, with what was bought on top.
        var commandsLeft: Int { max(0, commands.of - commands.used) + max(0, extra) }
        var leftInWords: String { commandsLeft == 1 ? "1 command left" : "\(commandsLeft.formatted()) commands left" }
        var untilInWords: String? {
            guard let ends else { return nil }
            let day = Date(timeIntervalSince1970: ends / 1_000).formatted(.dateTime.day().month(.wide))
            return leaves == true ? "Your plan ends on \(day)." : "Your next month starts on \(day)."
        }

        var inWords: String {
            guard active else { return "There is no active plan on this account." }
            let more = extra > 0 ? ", and \(extra.formatted()) extra ones left" : ""
            return "\(commands.used.formatted()) of \(commands.of.formatted()) AI commands and \(images.used) of \(images.of) images used this month\(more)."
        }
    }

    static func planRequest(key: String) -> URLRequest? {
        guard isKey(key), let url = URL(string: place.api + "/plan") else { return nil }
        var request = URLRequest(url: url)
        request.setValue("Bearer \(key)", forHTTPHeaderField: "Authorization")
        request.cachePolicy = .reloadIgnoringLocalCacheData
        return request
    }

    static func plan(key: String, session: URLSession = session) async throws -> Plan {
        guard let request = planRequest(key: key) else { throw LLMClientError.missingAPIKey }
        let (data, response) = try await session.data(for: request)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        guard status == 200 else { throw LLMClientError.httpError(status, String(decoding: data.prefix(1_000), as: UTF8.self)) }
        return try JSONDecoder().decode(Plan.self, from: data)
    }

    /// The server may move to a better model, and Benson has to know which one it talks to.
    static let modelKey = "jarvis.pro.model"
    static var modelID: String { UserDefaults.standard.string(forKey: modelKey) ?? OpenRouterCatalog.defaultModel }

    // MARK: - What can go wrong

    enum Problem: String, CaseIterable, Sendable {
        case signedOut = "signed_out", noPlan = "no_plan", noCommands = "no_commands", noImages = "no_images", noLive = "no_live", fairUse = "fair_use"

        var text: String {
            switch self {
            case .signedOut: "This Mac is signed out of Benson Pro. Sign in again in Settings."
            case .noPlan: "There is no active Benson Pro plan on this account."
            case .noCommands: "You\u{2019}ve used all AI commands of this month. You can add more on your account page. Basic commands still work."
            case .noImages: "You\u{2019}ve used all images of this month."
            case .noLive: "You\u{2019}ve used all Live time of this month. \u{201C}\(LiveModel.silent.name)\u{201D} still works. You can pick it in Settings, under Live."
            case .fairUse: "This account has used far more than a month holds. Please write to \(Feedback.address)."
            }
        }

        var label: String {
            switch self {
            case .signedOut: "Signed out"
            case .noPlan: "No plan"
            case .noCommands, .noImages, .noLive, .fairUse: "Limit reached"
            }
        }
    }

    static func problem(_ error: any Error) -> Problem? {
        guard case LLMClientError.httpError(let status, let body) = error, status == 401 || status == 402 else { return nil }
        return problem(in: body)
    }

    static func problem(in body: String) -> Problem? { Problem.allCases.first { body.contains($0.rawValue) } }
}

/// Signing in to Benson Pro and what is left of the month, for Settings and setup.
@MainActor
final class BensonProAccount: ObservableObject {
    static let shared = BensonProAccount()

    enum Phase: Equatable { case idle, waitingForBrowser, failed(String) }

    @Published var phase = Phase.idle
    @Published var plan: BensonPro.Plan?
    /// Why there is no plan to show.
    @Published var problem: String?
    /// This Mac was signed out on the account page.
    @Published var isSignedOut = false
    private var task: Task<Void, Never>?
    private var look: Task<Void, Never>?

    var isWaiting: Bool { phase == .waitingForBrowser }
    var failure: String? { if case .failed(let why) = phase { why } else { nil } }

    func signIn(then done: @escaping @MainActor () -> Void = {}) {
        guard task == nil else { return }
        phase = .waitingForBrowser
        task = Task { [weak self] in
            let session = OpenRouterOAuth.makeExchangeSession()
            defer { session.finishTasksAndInvalidate() }
            do {
                let key = try await OpenRouterOAuth.signIn(session: session, service: BensonPro.service()) { url in
                    await MainActor.run { NSWorkspace.shared.open(url) }
                }
                self?.came(key, done)
            } catch {
                let isOver = (error as? OpenRouterOAuth.SignInError) == .cancelled || error is CancellationError
                self?.phase = isOver ? .idle : .failed((error as? LocalizedError)?.errorDescription ?? "Sign-in did not finish. Try again.")
            }
            self?.task = nil
        }
    }

    private func came(_ key: String, _ done: @MainActor () -> Void) {
        guard BensonPro.isKey(key) else { return phase = .failed("Sign-in did not finish. Try again.") }
        let status = KeychainStore.saveWithStatus(key, for: .pro)
        guard status == errSecSuccess else { return phase = .failed("Could not save the sign-in: \(KeychainStore.describeError(status))") }
        AppState.shared.refreshKeychainStatus()
        AppState.shared.providerChoice = .pro
        AppState.shared.forgetKeyProblem()
        phase = .idle
        problem = nil
        isSignedOut = false
        NSApp.activate()
        refresh()
        done()
    }

    func cancel() { task?.cancel() }

    /// Only this Mac. The plan goes on, and the account page shows the computers that are signed in.
    func signOut() {
        KeychainStore.delete(.pro)
        plan = nil
        problem = nil
        isSignedOut = false
        AppState.shared.refreshKeychainStatus()
    }

    func openAccount() { NSWorkspace.shared.open(BensonPro.place.account) }

    func refresh() {
        guard look == nil, let key = KeychainStore.load(.pro) else { return }
        look = Task { [weak self] in
            do {
                let now = try await BensonPro.plan(key: key)
                self?.plan = now
                self?.problem = now.active ? nil : BensonPro.Problem.noPlan.text
                self?.isSignedOut = false
                if let model = now.model { UserDefaults.standard.set(model, forKey: BensonPro.modelKey) }
            } catch {
                let known = BensonPro.problem(error)
                self?.problem = known == .signedOut ? "This Mac was signed out. Sign in again to go on." : known?.text ?? "Benson Pro isn\u{2019}t answering right now."
                self?.isSignedOut = known == .signedOut
            }
            self?.look = nil
        }
    }
}
