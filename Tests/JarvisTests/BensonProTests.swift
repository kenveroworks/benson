import Foundation
import XCTest
@testable import JarvisCore

/// The AI is included: signing in, where requests go, and what counts as a command. The keys here are made up.
final class BensonProTests: XCTestCase {
    private let pro = "kv_made_up_for_a_test", other = "sk-or-v1-made-up-for-a-test"
    private let chat = URL(string: "https://api.usebenson.com/v1/chat/completions")!

    // MARK: - Where a request goes

    func testTheKeyDecidesWhereARequestGoes() {
        func places(_ key: String) -> [URL] {
            [URL(string: OpenRouterCatalog.baseURL(for: key))!, JevClient.Access.openRouter(key: key).url, EarlyQuestionClient.url(for: key),
             ImageRequest(model: ImageModels.all[0], key: key, prompt: "a boat").url]
        }
        XCTAssertEqual(Set(places(pro).map(\.host)), ["api.usebenson.com"])
        XCTAssertEqual(Set(places(other).map(\.host)), ["openrouter.ai"])
        XCTAssertEqual(Set(places("").map(\.host)), ["openrouter.ai"])
        XCTAssertNil(BensonPro.planRequest(key: other), "another key is never shown to our server")
        XCTAssertEqual(BensonPro.planRequest(key: pro)?.url?.absoluteString, "https://api.usebenson.com/v1/plan")
    }

    func testOnlyAServerOnThisMacCanStandInForTheRealOne() {
        XCTAssertEqual(BensonPro.place, .real)
        XCTAssertEqual(BensonPro.Place.here(port: 8_801)?.api, "http://localhost:8801/v1")
        for port in [0, -1, 80, 443, 70_000] { XCTAssertNil(BensonPro.Place.here(port: port)) }
    }

    func testItsServerIsSpokenToLikeOpenRouter() {
        XCTAssertTrue(ProviderCachePolicy.isOpenRouter(chat))
        for address in ["https://api.usebenson.com.example.org/v1", "http://api.usebenson.com/v1", "https://api.usebenson.com:8443/v1", "https://usebenson.com/v1", "https://example.org/api.usebenson.com"] {
            XCTAssertFalse(BensonPro.isServer(URL(string: address)), address)
            XCTAssertFalse(ProviderCachePolicy.isOpenRouter(URL(string: address)), address)
        }
        XCTAssertEqual(JevClient.Access.openRouter(key: pro).provider, "Benson Pro")
        XCTAssertEqual(JevClient.Access.openRouter(key: other).provider, "OpenRouter")
    }

    // MARK: - What is counted

    private func step(to url: URL, key: String) throws -> URLRequest {
        var payload = LLMRequestPayload(
            systemPrompt: "x", messages: [ConversationMessage(role: .user, text: "open the calendar", imageJPEG: nil)], tier: .fast,
            modelID: OpenRouterCatalog.defaultModel, apiKey: key, customBaseURL: url.absoluteString, reasoningEffort: .lowest
        )
        payload.command = "one-command"
        payload.isBeside = true
        return try CustomOpenAIClient.shared.makeURLRequest(payload: payload, endpointURL: url, streaming: true)
    }

    func testACommandIsNamedToOurServerAndToNobodyElse() throws {
        let own = try step(to: chat, key: pro)
        XCTAssertEqual(own.value(forHTTPHeaderField: "X-Command"), "one-command")
        XCTAssertEqual(own.value(forHTTPHeaderField: "X-Beside"), "1")
        XCTAssertEqual(own.value(forHTTPHeaderField: "Authorization"), "Bearer \(pro)")
        let router = try step(to: URL(string: "https://openrouter.ai/api/v1/chat/completions")!, key: other)
        XCTAssertNil(router.value(forHTTPHeaderField: "X-Command"))
        XCTAssertNil(router.value(forHTTPHeaderField: "X-Beside"))
    }

    func testWhatIsAskedBesideACommandHasOneNameOfItsOwn() throws {
        func side(_ key: String) -> SideRequest {
            SideRequest(route: .init(label: "x", api: .chat, modelID: OpenRouterCatalog.defaultModel, key: key, baseURL: OpenRouterCatalog.baseURL(for: key)), instructions: "x", turns: [.init(isUser: true, text: "y")])
        }
        let one = side(pro)
        let first = try one.request(token: pro).value(forHTTPHeaderField: "X-Command"), again = try one.request(token: pro).value(forHTTPHeaderField: "X-Command")
        XCTAssertNotNil(first)
        XCTAssertEqual(first, again, "asked again after a stumble it is still the same")
        XCTAssertNotEqual(first, side(pro).command)
        XCTAssertNil(try one.request(token: pro).value(forHTTPHeaderField: "X-Beside"))
        XCTAssertNil(try side(other).request(token: other).value(forHTTPHeaderField: "X-Command"))
        BensonPro.$together.withValue("one-watch") {
            XCTAssertEqual(side(pro).command, "one-watch")
            XCTAssertEqual(side(pro).command, "one-watch")
        }
    }

    @MainActor
    func testAMiniAppWithItsCorrectionsIsOneCommand() async throws {
        var names: [String] = [], looks = 0
        let route = SideRequest.Route(label: "Benson Pro", api: .chat, modelID: OpenRouterCatalog.defaultModel, key: pro, baseURL: BensonPro.place.api)
        _ = try await MiniAppWriter.write(asked: "a timer", changing: nil, name: "timer", route: route) { request in
            names.append(request.command)
            return .init(text: "<!doctype html><html><head><title>Timer</title></head><body><p>0:00</p><script>let a = 1</script></body></html>")
        } slips: { _ in
            looks += 1
            return looks == 1 ? "a is not defined" : nil
        }
        XCTAssertEqual(names.count, 2)
        XCTAssertEqual(Set(names).count, 1)
    }

    // MARK: - Signing in

    func testSignsInLikeOpenRouterButAtItsOwnPage() throws {
        let pkce = OpenRouterOAuth.PKCE(verifier: "v", challenge: "c", state: "s"), back = URL(string: "http://localhost:5000/callback")!
        let url = OpenRouterOAuth.authorizationURL(callbackURL: back, pkce: pkce, service: BensonPro.service())
        let parts = try XCTUnwrap(URLComponents(url: url, resolvingAgainstBaseURL: false))
        XCTAssertEqual(url.host, "usebenson.com")
        XCTAssertEqual(parts.path, "/account/")
        let asked = Dictionary(uniqueKeysWithValues: (parts.queryItems ?? []).map { ($0.name, $0.value ?? "") })
        XCTAssertEqual(asked, ["callback_url": back.absoluteString, "code_challenge": "c", "code_challenge_method": "S256", "state": "s", "app": "benson", "system": "mac"])
        XCTAssertEqual(OpenRouterOAuth.exchangeRequest(code: "a", verifier: "v", service: BensonPro.service()).url?.absoluteString, "https://usebenson.com/account/token")

        let before = OpenRouterOAuth.authorizationURL(callbackURL: back, pkce: pkce).absoluteString
        XCTAssertTrue(before.hasPrefix("https://openrouter.ai/auth?"))
        XCTAssertTrue(before.contains("key_label=Benson"))
        XCTAssertFalse(before.contains("app="))
    }

    func testAFailedSignInDoesNotSpeakOfKeys() {
        for error in [OpenRouterOAuth.SignInError.browserUnavailable, .listenerFailed, .exchangeFailed(status: 500, message: ""), .invalidResponse] {
            let said = OpenRouterOAuth.OtherSignInError(service: "Benson Pro", error: error)?.errorDescription ?? ""
            XCTAssertFalse(said.isEmpty)
            XCTAssertFalse(said.contains("key") || said.contains("OpenRouter"), said)
        }
    }

    // MARK: - What is left, and what goes wrong

    func testReadsWhatIsLeft() throws {
        let json = #"{"plan":"pro","active":true,"commands":{"used":1204,"of":1800},"images":{"used":3,"of":25},"extra":0,"model":"a/b"}"#
        let plan = try JSONDecoder().decode(BensonPro.Plan.self, from: Data(json.utf8))
        XCTAssertEqual(plan.inWords, "\(1_204.formatted()) of \(1_800.formatted()) AI commands and 3 of 25 images used this month.")
        XCTAssertNil(plan.live, "a server from before")
        let now = try JSONDecoder().decode(BensonPro.Plan.self, from: Data(json.replacingOccurrences(of: #""extra""#, with: #""live":{"used":90,"of":3600},"extra""#).utf8))
        XCTAssertEqual(now.live, .init(used: 90, of: 3_600))
        XCTAssertTrue(BensonPro.Plan(active: true, commands: .init(used: 1_800, of: 1_800), images: .init(used: 0, of: 25), extra: 600).inWords.hasSuffix("and 600 extra ones left."))
        XCTAssertEqual(BensonPro.Plan(active: false, commands: .init(used: 0, of: 0), images: .init(used: 0, of: 0), extra: 0).inWords, "There is no active plan on this account.")
    }

    func testSaysHowManyCommandsAreLeftAndUntilWhen() {
        func plan(_ used: Int, extra: Int = 0, ends: Double? = nil, leaves: Bool? = nil) -> BensonPro.Plan {
            BensonPro.Plan(active: true, commands: .init(used: used, of: 1_500), images: .init(used: 0, of: 25), extra: extra, ends: ends, leaves: leaves)
        }
        XCTAssertEqual(plan(4).leftInWords, "\(1_496.formatted()) commands left")
        XCTAssertEqual(plan(1_499).leftInWords, "1 command left")
        XCTAssertEqual(plan(1_500, extra: 998).leftInWords, "998 commands left", "what was bought on top counts, too")
        XCTAssertEqual(plan(1_600).commandsLeft, 0)
        XCTAssertNil(plan(4).untilInWords, "a server that doesn't say it")
        let day = Date(timeIntervalSince1970: 1_801_569_600).formatted(.dateTime.day().month(.wide))
        XCTAssertEqual(plan(4, ends: 1_801_569_600_000, leaves: false).untilInWords, "Your next month starts on \(day).")
        XCTAssertEqual(plan(4, ends: 1_801_569_600_000, leaves: true).untilInWords, "Your plan ends on \(day).")
        XCTAssertEqual(BensonPro.Plan.Share(used: 30, of: 25).part, 1)
        XCTAssertEqual(BensonPro.Plan.Share(used: 0, of: 0).part, 0)
    }

    func testTheMenuSaysWhatIsLeftInsteadOfDollars() {
        var input = MenuBarPanelInputs()
        (input.providerChoice, input.hasPro, input.hasMonthlyUsage, input.monthlySpendUSD) = (.pro, true, true, 16.06)
        XCTAssertNil(MenuBarPanelContent(input).spendLabel, "nothing is said before it is known")
        input.proPlan = BensonPro.Plan(active: true, commands: .init(used: 4, of: 1_500), images: .init(used: 0, of: 25), extra: 0)
        XCTAssertEqual(MenuBarPanelContent(input).spendLabel, "\(1_496.formatted()) commands left")
        input.proPlan = BensonPro.Plan(active: false, commands: .init(used: 0, of: 1_500), images: .init(used: 0, of: 25), extra: 0)
        XCTAssertNil(MenuBarPanelContent(input).spendLabel)
        input.providerChoice = .openRouter
        XCTAssertEqual(MenuBarPanelContent(input).spendLabel, "$16.06 in 30 days", "with an own key it is money")
    }

    func testEveryLimitIsSaidPlainlyAndLeadsSomewhere() {
        for problem in BensonPro.Problem.allCases {
            let status = problem == .signedOut ? 401 : 402
            let error = LLMClientError.httpError(status, #"{"error":{"code":"\#(problem.rawValue)","message":"…"}}"#)
            XCTAssertEqual(BensonPro.problem(error), problem)
            XCTAssertEqual(SideRequest.explain(error), problem.text)
            let shown = ErrorPresenter.present(classification: LLMErrorClassifier.present(error, provider: BensonPro.name), provider: .pro)
            XCTAssertEqual(shown.message, problem.text)
            XCTAssertEqual(shown.actionLabel, problem == .signedOut ? "Sign In" : "Open Account")
            XCTAssertFalse(problem.text.contains("key"), "there is none")
        }
        let used = LLMClientError.httpError(402, #"{"error":{"message":"Insufficient credits"}}"#)
        XCTAssertNil(BensonPro.problem(used), "another provider's words")
        XCTAssertNil(BensonPro.problem(LLMClientError.httpError(503, "no_plan")))
    }

    /// An answer that only talks about such a word is no error.
    func testAnAnswerIsNotTakenForAProblem() {
        XCTAssertNil(ErrorPresenter.present(rawReply: "The code no_plan means that there is no plan.", provider: .pro))
    }

    func testCostsNothingMoreThanThePlan() {
        XCTAssertEqual(LLMTokenUsage.openRouterCost(in: ["cost": 0.02], endpointURL: chat), 0)
        XCTAssertEqual(LLMTokenUsage.openRouterCost(in: ["cost": 0.02], endpointURL: URL(string: "https://openrouter.ai/api/v1/chat/completions")), 0.02)
    }

    // MARK: - In the app

    func testIsReadyOnceSignedIn() {
        func needsSetup(_ hasPro: Bool, others: Bool) -> Bool {
            JarvisAppDelegate.needsSetup(
                providerChoice: .pro, hasAnthropicKey: others, hasOpenAIKey: others, hasCustomKey: others, hasOpenRouterKey: others, hasPro: hasPro,
                customBaseURL: "", customModelID: "", hasAccessibility: true, hasScreenRecording: true
            )
        }
        XCTAssertFalse(needsSetup(true, others: false))
        XCTAssertTrue(needsSetup(false, others: true), "a used-up or signed-out plan never spends on a saved key")
    }

    func testItCanBeHad() {
        XCTAssertTrue(BensonPro.isOnSale)
        XCTAssertTrue(BensonPro.isOffered)
        XCTAssertFalse(SettingsIndex.visibleEntries(provider: .openRouter, openRouterModelID: "").contains { $0.title.contains("Benson Pro") })
        let own = SettingsIndex.visibleEntries(provider: .pro, openRouterModelID: "").map(\.id)
        XCTAssertTrue(own.contains(SettingsIndex.proAccount.id) && own.contains(SettingsIndex.planUsage.id))
        for hidden in [SettingsIndex.apiKey, SettingsIndex.jevKey, SettingsIndex.openRouterModel] { XCTAssertFalse(own.contains(hidden.id)) }
    }

    func testTheMenuShowsThePlanAndItsOneImageModel() {
        var input = MenuBarPanelInputs()
        input.providerChoice = .pro
        input.hasAnthropicKey = false
        XCTAssertEqual(MenuBarPanelContent.model(input).status, .signedOut)
        XCTAssertNil(MenuBarPanelContent.images(input))
        input.hasPro = true
        XCTAssertEqual(MenuBarPanelContent.model(input).status, .ready)
        XCTAssertEqual(MenuBarPanelContent.model(input).title, "Benson Pro")
        XCTAssertEqual(MenuBarPanelContent.images(input)?.models.map(\.id), ["", ImageModels.all[0].id])
    }
}
