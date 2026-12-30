import XCTest
@testable import JarvisCore

/// Who is asked about DeepSeek V4.1 Flash over OpenRouter, what they read, and what a yes does.
@MainActor
final class OtherModelTests: XCTestCase {
    private func inUse(_ provider: LLMProviderChoice, _ change: (inout OtherModel.Setup) -> Void = { _ in }) -> OtherModel? {
        var setup = OtherModel.Setup(provider: provider)
        change(&setup)
        return OtherModel.inUse(setup)
    }

    // MARK: - Who is asked

    func testWhoeverWorksWithDeepSeekOverOpenRouterIsNotAsked() {
        XCTAssertNil(inUse(.openRouter) { $0.hasOpenRouterKey = true })
        XCTAssertNil(inUse(.openRouter) { $0.hasOpenRouterKey = true; $0.openRouterModelID = " DeepSeek/DeepSeek-V4.1-Flash-1214 " })
    }

    func testNobodyIsAskedBeforeAnythingWorks() {
        for provider in LLMProviderChoice.allCases {
            XCTAssertNil(inUse(provider) { $0.openRouterModelID = OpenRouterCatalog.haikuModel }, "\(provider)")
        }
    }

    func testEverybodyElseIsAsked() {
        XCTAssertEqual(inUse(.openRouter) { $0.hasOpenRouterKey = true; $0.openRouterModelID = OpenRouterCatalog.haikuModel }, OtherModel(kind: .haiku))
        XCTAssertEqual(inUse(.openRouter) { $0.hasOpenRouterKey = true; $0.openRouterModelID = "openai/gpt-6-luna" }, OtherModel(kind: .onOpenRouter))
        XCTAssertEqual(inUse(.anthropic) { $0.hasAnthropicKey = true }, OtherModel(kind: .ownKey, needsSignIn: true))
        XCTAssertEqual(inUse(.openAI) { $0.hasOpenAIKey = true; $0.hasOpenRouterKey = true }, OtherModel(kind: .ownKey))
        XCTAssertEqual(inUse(.chatGPT) { $0.hasChatGPTSignIn = true }, OtherModel(kind: .chatGPTPlan, needsSignIn: true))
        XCTAssertEqual(inUse(.deepSeek) { $0.hasDeepSeekKey = true }, OtherModel(kind: .deepSeekItself, needsSignIn: true))
        XCTAssertEqual(inUse(.custom) { $0.hasCustomKey = true }, OtherModel(kind: .ownKey, needsSignIn: true))
    }

    func testAModelOnTheirOwnComputerIsToldFromTheRest() {
        XCTAssertEqual(inUse(.custom) { $0.hasOwnComputer = true }, OtherModel(kind: .ownComputer, needsSignIn: true))
        XCTAssertEqual(inUse(.custom) { $0.hasOwnComputer = true; $0.hasAnthropicKey = true }, OtherModel(kind: .ownComputer, needsSignIn: true))
        XCTAssertEqual(inUse(.anthropic) { $0.hasOwnComputer = true; $0.hasAnthropicKey = true }, OtherModel(kind: .ownKey, needsSignIn: true))
        XCTAssertEqual(inUse(.anthropic) { $0.hasOwnComputer = true }, OtherModel(kind: .ownComputer, needsSignIn: true), "it stands in for the key that is missing")
    }

    // MARK: - What they read

    func testHaikuKeepsItsWords() {
        let card = OtherModel(kind: .haiku)
        XCTAssertEqual(card.message, "DeepSeek V4.1 Flash is ultrafast through OpenRouter and gets more right than Haiku in our tests. It costs a bit more per task, and runs only at American companies with zero data retention.")
        XCTAssertEqual([card.title, card.yes, card.no], ["Switch to DeepSeek?", "Switch", "Keep Haiku"])
    }

    func testEverybodyReadsWhatChangesForThem() {
        for kind in OtherModel.Kind.allCases {
            for needsSignIn in [false, true] {
                let card = OtherModel(kind: kind, needsSignIn: needsSignIn)
                XCTAssertTrue(card.message.contains("only at American companies with zero data retention"), "\(kind)")
                XCTAssertFalse(card.message.contains("\u{2014}"))
                XCTAssertEqual(card.yes, needsSignIn ? "Sign in" : "Switch")
                XCTAssertEqual(card.message.contains("leave this computer"), kind == .ownComputer, "\(kind)")
                XCTAssertEqual(card.message.contains("on top of your ChatGPT plan"), kind == .chatGPTPlan, "\(kind)")
                guard kind != .haiku, kind != .onOpenRouter else { continue }
                XCTAssertTrue(card.message.contains("per use"), "\(kind)")
                XCTAssertEqual(card.message.contains("needs an account at OpenRouter"), needsSignIn, "\(kind)")
            }
        }
    }

    // MARK: - After a yes

    /// An app that is made up: what it works with, and what happened to it.
    @MainActor private final class Desk {
        var model: OtherModel?, key: String?, newKey: String?, answer: (any Error)?
        var whileAsking: () -> Void = {}
        private(set) var did: [String] = [], said: [ModelSwitch.Said] = []

        init(_ kind: OtherModel.Kind, key: String? = nil) { (model, self.key) = (OtherModel(kind: kind, needsSignIn: key == nil), key) }

        func run() async {
            await ModelSwitch(.init(
                inUse: { [self] in model }, key: { [self] in key },
                signIn: { [self] in did.append("sign in"); return newKey },
                ask: { [self] key in
                    did.append("ask with \(key)")
                    whileAsking()
                    if let answer { throw answer }
                },
                use: { [self] in did.append("use"); model = nil },
                say: { [self] in said.append($0) }
            )).run()
        }
    }

    func testOnOpenRouterItChangesAtOnce() async {
        for kind in [OtherModel.Kind.haiku, .onOpenRouter] {
            let desk = Desk(kind, key: "k")
            await desk.run()
            XCTAssertEqual(desk.did, ["use"])
            XCTAssertEqual(desk.said, [])
        }
    }

    func testWithAKeyItChangesOnceDeepSeekHasAnswered() async {
        let desk = Desk(.ownKey, key: "k")
        await desk.run()
        XCTAssertEqual(desk.did, ["ask with k", "use"])
        XCTAssertEqual(desk.said, [.done])
    }

    func testWithoutAKeyTheySignInFirst() async {
        let desk = Desk(.chatGPTPlan)
        desk.newKey = "new"
        await desk.run()
        XCTAssertEqual(desk.did, ["sign in", "ask with new", "use"])
        XCTAssertEqual(desk.said, [.done])
    }

    func testWhatWorksStaysWhenItComesToNothing() async {
        let away = Desk(.ownKey)
        await away.run()
        XCTAssertEqual(away.did, ["sign in"])
        XCTAssertEqual(away.said, [.noSignIn])
        let answers: [(any Error, ModelSwitch.Said)] = [
            (LLMClientError.httpError(402, ""), .noCredit), (LLMClientError.httpError(401, ""), .keyRefused),
            (LLMClientError.httpError(503, ""), .noAnswer), (URLError(.timedOut), .noAnswer)
        ]
        for (answer, said) in answers {
            let desk = Desk(.ownComputer, key: "k")
            desk.answer = answer
            await desk.run()
            XCTAssertEqual(desk.did, ["ask with k"], "nothing is changed")
            XCTAssertEqual(desk.said, [said])
            XCTAssertTrue(said.text.contains("you keep your model"))
        }
    }

    func testWhatTheyPickedInTheMeantimeStays() async {
        let desk = Desk(.ownKey, key: "k")
        desk.whileAsking = { desk.model = OtherModel(kind: .chatGPTPlan) }
        await desk.run()
        XCTAssertEqual(desk.did, ["ask with k"])
        XCTAssertEqual(desk.said, [])
    }

    // MARK: - Who knows it already

    func testLeavingDeepSeekCountsAsAnAnswer() {
        let state = AppState.shared, memory = UserDefaults.standard
        let was = (state.providerChoice, state.openRouterModelID, state.hasOpenRouterKey, memory.bool(forKey: UpdateNews.modelIsDecidedKey))
        defer {
            (state.providerChoice, state.openRouterModelID, state.hasOpenRouterKey) = (was.0, was.1, was.2)
            memory.set(was.3, forKey: UpdateNews.modelIsDecidedKey)
        }
        var isDecided: Bool { memory.bool(forKey: UpdateNews.modelIsDecidedKey) }
        func start(_ provider: LLMProviderChoice, _ model: String, hasKey: Bool = true) {
            (state.hasOpenRouterKey, state.providerChoice, state.openRouterModelID) = (hasKey, provider, model)
            memory.set(false, forKey: UpdateNews.modelIsDecidedKey)
        }
        start(.openRouter, OpenRouterCatalog.haikuModel)
        state.openRouterModelID = "openai/gpt-6-luna"
        XCTAssertFalse(isDecided, "from one other model to the next")
        state.openRouterModelID = OpenRouterCatalog.defaultModel
        XCTAssertFalse(isDecided)
        state.openRouterModelID = OpenRouterCatalog.haikuModel
        XCTAssertTrue(isDecided)
        start(.openRouter, OpenRouterCatalog.defaultModel)
        state.providerChoice = .chatGPT
        XCTAssertTrue(isDecided)
        start(.openRouter, OpenRouterCatalog.defaultModel, hasKey: false)
        state.providerChoice = .anthropic
        XCTAssertFalse(isDecided, "they never worked with it")
        start(.anthropic, OpenRouterCatalog.defaultModel)
        state.openRouterModelID = OpenRouterCatalog.haikuModel
        XCTAssertFalse(isDecided, "it was not in use")
    }
}
