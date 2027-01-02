import Foundation
import XCTest
@testable import JarvisCore

final class SettingsSearchTests: XCTestCase {

    // MARK: - Index

    func testEveryEntryHasAUniqueID() {
        let ids = SettingsIndex.all.map(\.id)
        XCTAssertEqual(ids.count, Set(ids).count, "duplicate settings search ids")
    }

    func testEveryPageHasSearchableSettings() {
        let pages = Set(SettingsIndex.all.map(\.page))
        for page in SettingsPage.allCases {
            XCTAssertTrue(pages.contains(page), "\(page) has no searchable settings")
        }
    }

    func testWhatMattersMostComesFirst() {
        XCTAssertEqual(SettingsPage.inSidebar, [.general, .features, .modelAndKeys, .voice, .privacy, .activity])
        XCTAssertEqual(SettingsIndex.all.first, SettingsIndex.launchAtLogin)
        // The pages follow each other in the search in the order of the sidebar.
        var pages: [SettingsPage] = []
        for entry in SettingsIndex.all where pages.last != entry.page { pages.append(entry.page) }
        XCTAssertEqual(pages, SettingsPage.allCases)
        // And the features in the order of their cards.
        var features: [SettingsFeature] = []
        for case let feature? in SettingsIndex.all.map(\.feature) where features.last != feature { features.append(feature) }
        XCTAssertEqual(features, SettingsFeature.allCases)
    }

    /// The words, icons and colours are in the file that all three apps share.
    func testEveryPageAndFeatureHasItsWordsAndItsIcon() throws {
        let look = SettingsLook.shared
        XCTAssertEqual(look.pages.map(\.id), SettingsPage.inSidebar.map(\.lookID))
        XCTAssertEqual(look.features.map(\.id), SettingsFeature.allCases.map(\.id))
        // The rest are on the cards.
        let onCards = ["name", "persona", "login", "update", "fast", "mic", "chime", "names", "see", "click", "keys", "share", "keep", "limit", "log", "report"]
        XCTAssertEqual(Set(look.icons.keys), Set((look.pages + look.features).map(\.id) + onCards))
        XCTAssertEqual(SettingsPage.allCases.filter { !$0.advanced.isEmpty }, [.general, .modelAndKeys, .voice], "the pages with an Advanced card say what is behind it")
        for entry in SettingsIndex.all where entry.isAdvanced { XCTAssertFalse(entry.page.advanced.isEmpty, "\(entry.title) is behind a card that is not there") }
        for words in look.pages + look.features {
            XCTAssertFalse(words.title.isEmpty || words.summary.isEmpty, words.id)
            for text in [words.title, words.summary, words.say ?? "", words.advanced ?? ""] { XCTAssertFalse(text.contains("\u{2014}"), text) }
        }
        for (id, icon) in look.icons {
            XCTAssertEqual(look.colors(of: icon.tone).count, 5, "\(id) has the colour \(icon.tone)")
            XCTAssertFalse(icon.layers.isEmpty, id)
            for layer in icon.layers {
                XCTAssertTrue((layer.fill == nil) != (layer.line == nil), "a layer of \(id) is filled or a line")
                XCTAssertTrue(["paper", "ink", "tone", "tint"].contains(layer.fill ?? layer.line), id)
                let path = try XCTUnwrap(SettingsLook.path(layer.d, scale: 1), "\(id): \(layer.d)")
                XCTAssertTrue(CGRect(x: 0, y: 0, width: 24, height: 24).contains(path.boundingRect), "\(id) is drawn on the square")
            }
        }
        XCTAssertNil(SettingsLook.path("M 1 1 A 2 2", scale: 1), "a step it does not know")
        XCTAssertNil(SettingsLook.path("M 1", scale: 1), "half a point")
    }

    func testEntryLookupByID() {
        XCTAssertEqual(SettingsIndex.entry(withID: SettingsIndex.launchAtLogin.id), SettingsIndex.launchAtLogin)
        XCTAssertNil(SettingsIndex.entry(withID: "no.such.setting"))
    }

    func testTitlesAvoidEmDashes() {
        for entry in SettingsIndex.all {
            XCTAssertFalse(entry.title.contains("\u{2014}"), entry.title)
        }
        for page in SettingsPage.allCases {
            XCTAssertFalse(page.summary.contains("\u{2014}"), page.title)
        }
    }

    // MARK: - Matching

    func testBlankQueryMatchesNothingAndListsEveryPage() {
        XCTAssertTrue(SettingsSearch.results(for: "").isEmpty)
        XCTAssertTrue(SettingsSearch.results(for: "   ").isEmpty)
        XCTAssertEqual(SettingsSearch.pages(matching: " "), SettingsPage.allCases)
    }

    func testFindsSettingByName() {
        let results = SettingsSearch.results(for: "launch")
        XCTAssertEqual(results.first, SettingsIndex.launchAtLogin)
    }

    func testMatchingIgnoresCaseAccentsAndExtraSpaces() {
        XCTAssertEqual(SettingsSearch.results(for: "  LAUNCH   at  ").first, SettingsIndex.launchAtLogin)
        XCTAssertTrue(SettingsSearch.results(for: "mícrophone").contains(SettingsIndex.microphone))
    }

    func testEveryWordMustMatch() {
        let results = SettingsSearch.results(for: "push mode")
        XCTAssertEqual(results, [SettingsIndex.pushToTalkMode])
        XCTAssertTrue(SettingsSearch.results(for: "wake zebra").isEmpty)
    }

    func testFindsSettingByOtherWords() {
        XCTAssertTrue(SettingsSearch.results(for: "ollama").contains(SettingsIndex.customEndpoint))
        XCTAssertTrue(SettingsSearch.results(for: "1password").contains(SettingsIndex.hiddenApps))
        XCTAssertTrue(SettingsSearch.results(for: "bank").contains(SettingsIndex.hiddenApps))
        // Former settings lead to where their automatic behaviour now lives.
        XCTAssertTrue(SettingsSearch.results(for: "privacy shield").contains(SettingsIndex.hiddenApps))
        XCTAssertTrue(SettingsSearch.results(for: "speech engine").contains(SettingsIndex.voicePack))
        XCTAssertTrue(SettingsSearch.results(for: "deep model").contains(SettingsIndex.effort))
    }

    /// The settings that became automatic or were removed have no row and no search entry any more.
    func testRemovedSettingsAreGoneFromTheIndex() {
        let removedIDs = [
            "general.topBarPosition", "voice.interrupt", "voice.speechEngine", "voice.parakeetModel", "voice.groqKey",
            "voice.ignoreSideConversation", "voice.wakeWordDuringMedia", "voice.pauseWhenLocked",
            "voice.smartSpeechDetection", "model.exactEffort", "model.autoBoost", "model.deepEscalation",
            "model.speculativeOverlap", "model.openAIFastMode", "model.openAIWebSocket", "model.trimAccessibilityList",
            "model.cropToActiveWindow", "model.screenshotHistory", "model.screenshotEveryTurn",
            "model.skipNavigationScreenshot", "model.dropEarlierScreenshots", "model.highResScreenshots",
            "model.checkFinishedTasks", "model.doubleCheck", "model.snapNearMiss", "permissions.tryDemo",
            "permissions.testCommand", "privacy.shield", "privacy.countdownSending", "privacy.countdownLinks",
            "privacy.instantShortcuts", "models.silero", "models.earlybird", "activity.resetSpending",
            "activity.memory", "local.clickModelAllClicks"
        ]
        for id in removedIDs {
            XCTAssertNil(SettingsIndex.entry(withID: id), id)
        }
        XCTAssertTrue(SettingsSearch.results(for: "groq").isEmpty)
        XCTAssertTrue(SettingsSearch.results(for: "barge").isEmpty)
    }

    func testProviderSpecificRowsShowOnlyForTheirProvider() {
        func visible(_ provider: LLMProviderChoice, model: String = OpenRouterCatalog.haikuModel) -> [SettingsSearchEntry] {
            SettingsIndex.visibleEntries(provider: provider, openRouterModelID: model)
        }
        XCTAssertTrue(visible(.custom).contains(SettingsIndex.customEndpoint))
        XCTAssertFalse(visible(.anthropic).contains(SettingsIndex.customEndpoint))
        XCTAssertTrue(visible(.openRouter).contains(SettingsIndex.openRouterModel))
        XCTAssertFalse(visible(.anthropic).contains(SettingsIndex.openRouterModel))
        XCTAssertTrue(visible(.openAI).contains(SettingsIndex.chatGPTSignIn), "The choice between a key and the plan")
        XCTAssertTrue(visible(.chatGPT).contains(SettingsIndex.chatGPTSignIn))
        XCTAssertFalse(visible(.anthropic).contains(SettingsIndex.chatGPTSignIn))
        for entry in [SettingsIndex.chatGPTModel, SettingsIndex.chatGPTFastMode] {
            XCTAssertTrue(visible(.chatGPT).contains(entry), entry.title)
            XCTAssertFalse(visible(.openAI).contains(entry), entry.title)
        }
        XCTAssertFalse(visible(.chatGPT).contains(SettingsIndex.apiKey), "A plan has no key")
        XCTAssertTrue(visible(.openAI).contains(SettingsIndex.apiKey))
        XCTAssertTrue(SettingsSearch.results(for: "chatgpt", in: visible(.anthropic)).contains(SettingsIndex.provider), "How to find it at first")
        // A search for a row another provider would show finds nothing to point at.
        XCTAssertFalse(SettingsSearch.results(for: "openrouter model", in: visible(.anthropic)).contains(SettingsIndex.openRouterModel))
        XCTAssertEqual(SettingsSearch.results(for: "openrouter model", in: visible(.openRouter)).first, SettingsIndex.openRouterModel)
        // The provider row still answers for local models.
        XCTAssertTrue(SettingsSearch.results(for: "ollama", in: visible(.anthropic)).contains(SettingsIndex.provider))
    }

    func testNothingIsFoundThatIsGone() {
        for query in ["numbered marks", "click coordinates", "terra", "server-side web search", "background mode", "cdp", "mac audio",
                      "browser extension", "things to try"] {
            XCTAssertTrue(SettingsSearch.results(for: query).isEmpty, query)
        }
        XCTAssertEqual(Set(SettingsSearch.results(for: "gemini")), [SettingsIndex.live, SettingsIndex.liveModel, SettingsIndex.provider, SettingsIndex.geminiModel])
    }

    func testTitleMatchesRankAboveKeywordMatches() {
        // "Microphone" (title) should come before "Microphone access" only by order, and both
        // before settings that merely list "mic" among their other words.
        let results = SettingsSearch.results(for: "microphone")
        XCTAssertEqual(Array(results.prefix(2)), [SettingsIndex.microphone, SettingsIndex.micPermission])
        let keyword = SettingsSearch.results(for: "silero")
        XCTAssertEqual(keyword.first, SettingsIndex.voicePack)
    }

    func testResultsKeepPageOrderForTies() {
        let results = SettingsSearch.results(for: "delete")
        XCTAssertEqual(results.first, SettingsIndex.keepImages, "it has the word in its name")
        let order = results.dropFirst().map { SettingsIndex.all.firstIndex(of: $0)! }
        XCTAssertEqual(order, order.sorted())
        XCTAssertGreaterThan(order.count, 1)
    }

    func testPagesMatchByNameOrByASetting() {
        XCTAssertEqual(SettingsSearch.pages(matching: "privacy").first, .privacy)
        XCTAssertTrue(SettingsSearch.pages(matching: "ollama").contains(.modelAndKeys))
        XCTAssertEqual(SettingsSearch.pages(matching: "ollama"), [.modelAndKeys])
        XCTAssertTrue(SettingsSearch.pages(matching: "qwxz").isEmpty)
    }

    func testTheExtraKeyIsNotAskedForWhereOpenRouterDoesTheSame() {
        for provider in LLMProviderChoice.allCases {
            let without = SettingsIndex.visibleEntries(provider: provider, openRouterModelID: "")
            // Benson Pro's server does it there.
            XCTAssertEqual(without.contains(SettingsIndex.jevKey), provider != .openRouter && provider != .pro, provider.rawValue)
            let with = SettingsIndex.visibleEntries(provider: provider, openRouterModelID: "", hasJevKey: true)
            XCTAssertTrue(with.contains(SettingsIndex.jevKey), "one that is saved can be removed")
        }
    }

    func testAdvancedSettingsAreMarked() {
        for entry in [SettingsIndex.pushToTalk, SettingsIndex.echoCancellation, SettingsIndex.jevKey, SettingsIndex.terminalCommands] {
            XCTAssertTrue(entry.isAdvanced, entry.title)
        }
        // Where the model comes from has a card. The rows for it are one click further.
        for entry in [SettingsIndex.provider, SettingsIndex.apiKey, SettingsIndex.customEndpoint, SettingsIndex.transcription, SettingsIndex.downloads] {
            XCTAssertTrue(entry.isAdvanced, entry.title)
        }
        for entry in [SettingsIndex.openRouterModel, SettingsIndex.effort, SettingsIndex.wakePhrase, SettingsIndex.hiddenApps, SettingsIndex.commandBarShortcut] {
            XCTAssertFalse(entry.isAdvanced, entry.title)
        }
    }

    // MARK: - Navigator

    @MainActor
    func testRevealOpensPageAdvancedAndScrollTarget() {
        let navigator = SettingsNavigator()
        navigator.reveal(SettingsIndex.pushToTalk)
        XCTAssertEqual(navigator.page, .general)
        XCTAssertTrue(navigator.isAdvancedExpanded(.general))
        XCTAssertEqual(navigator.scrollTarget, SettingsIndex.pushToTalk.id)
        XCTAssertEqual(navigator.highlightedID, SettingsIndex.pushToTalk.id)
        XCTAssertEqual(navigator.sidebarSelection, .result(SettingsIndex.pushToTalk.id))

        navigator.reveal(SettingsIndex.mascot)
        XCTAssertFalse(navigator.isAdvancedExpanded(.general), "its card is on the page itself")
        navigator.setAdvancedExpanded(.general, true)
        navigator.select(.page(.general))
        XCTAssertFalse(navigator.isAdvancedExpanded(.general), "a click in the sidebar leads back to the cards")

        navigator.reveal(SettingsIndex.wakePhrase)
        XCTAssertEqual(navigator.page, .voice)

        navigator.select(.page(.about))
        XCTAssertEqual(navigator.page, .about)
        XCTAssertNil(navigator.sidebarSelection, "About is opened by the version below the sidebar")
    }

    @MainActor
    func testASettingOfAFeatureOpensItsOwnPage() {
        let navigator = SettingsNavigator()
        navigator.reveal(SettingsIndex.keepImages)
        XCTAssertEqual(navigator.page, .features)
        XCTAssertEqual(navigator.feature, .images)
        XCTAssertEqual(navigator.scrollTarget, SettingsIndex.keepImages.id)
        navigator.show(.features)
        XCTAssertNil(navigator.feature, "back to the cards")
        navigator.open(.phone)
        XCTAssertEqual(navigator.feature, .phone)
        XCTAssertEqual(navigator.sidebarSelection, .page(.features))
        navigator.reveal(SettingsIndex.wakePhrase)
        XCTAssertNil(navigator.feature)
        for (words, feature) in [("ramble", SettingsFeature.ramble), ("guide me", .guide), ("qr", .phone), ("skills", .skills), ("milk", nil)] {
            XCTAssertEqual(SettingsSearch.results(for: words).first?.feature, feature, words)
        }
    }

    @MainActor
    func testClearingSearchSelectsTheCurrentPage() {
        let navigator = SettingsNavigator()
        navigator.searchText = "ollama"
        navigator.select(.result(SettingsIndex.customEndpoint.id))
        XCTAssertEqual(navigator.page, .modelAndKeys)
        navigator.searchText = ""
        navigator.searchChanged()
        XCTAssertEqual(navigator.sidebarSelection, .page(.modelAndKeys))
    }

    // MARK: - Cards

    /// The rows come out even: no card stands alone below three others.
    func testTheCardsOfARowComeOutEven() {
        func columns(_ count: Int, _ width: CGFloat, _ minimum: CGFloat = 146) -> Int { CardGrid.columns(count, width: width, minimum: minimum, spacing: 11) }
        XCTAssertEqual(columns(3, 440), 2, "too narrow for three")
        XCTAssertEqual(columns(3, 460), 3)
        XCTAssertEqual(columns(4, 500), 2, "not three and one")
        XCTAssertEqual(columns(4, 640), 4)
        XCTAssertEqual(columns(3, 900), 3, "never more than there are")
        XCTAssertEqual(columns(12, 700, 184), 3)
        XCTAssertEqual(columns(12, 860, 184), 4)
        XCTAssertEqual(columns(5, 640), 4)
        XCTAssertEqual(columns(2, 100), 1)
        XCTAssertEqual(columns(3, .infinity), 3)
    }

    @MainActor func testTheKeysOfAShortcutAreDrawnOneByOne() {
        XCTAssertEqual(AppState.standardHotkey(for: .talk).caps, ["\u{2325}", "Space"])
        XCTAssertEqual(AppState.standardHotkey(for: .stop).caps, ["\u{2325}", "Esc"])
        XCTAssertEqual(AppState.standardHotkey(for: .talk).caps.joined(), AppState.standardHotkey(for: .talk).glyphs)
    }

    // MARK: - Local model sizes

    func testSizeOnDiskAddsUpFilesInAFolder() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("benson-size-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: dir.appendingPathComponent("weights"), withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }
        try Data(count: 10_000).write(to: dir.appendingPathComponent("a.bin"))
        try Data(count: 50_000).write(to: dir.appendingPathComponent("weights/b.bin"))

        let size = LocalModelDisk.sizeOnDisk(at: dir)
        XCTAssertGreaterThanOrEqual(size, 60_000)
        XCTAssertLessThan(size, 200_000)
        XCTAssertGreaterThanOrEqual(LocalModelDisk.sizeOnDisk(at: dir.appendingPathComponent("a.bin")), 10_000)
        XCTAssertEqual(LocalModelDisk.sizeOnDisk(at: dir.appendingPathComponent("missing")), 0)
        XCTAssertEqual(LocalModelDisk.sizeOnDisk(at: nil), 0)
    }

    func testLocalModelsPointAtDistinctLocations() {
        let urls = LocalModelKind.allCases.compactMap(\.location).map(\.standardizedFileURL.path)
        XCTAssertEqual(urls.count, LocalModelKind.allCases.count)
        XCTAssertEqual(urls.count, Set(urls).count, "two models would share one delete target")
    }
}
