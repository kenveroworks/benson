import Foundation
import os
import XCTest
@testable import JarvisCore

/// The settings that became automatic or were removed: the migration of saved values, the fixed behaviour that
/// replaced each switch, the speech language plan and the sensitive sites.
final class SettingsSimplificationTests: XCTestCase {

    func testOnlyTimeTogetherCounts() {
        var time = TimeTogether()
        XCTAssertEqual(time.turned(to: .listening, at: 1_000), 0, "it waited")
        XCTAssertEqual(time.turned(to: .thinking, at: 1_004), 4)
        XCTAssertEqual(time.turned(to: .acting, at: 1_006), 2)
        XCTAssertEqual(time.turned(to: .confirming, at: 1_206), 200)
        XCTAssertEqual(time.turned(to: .sleeping, at: 2_206), TimeTogether.longestWait, "nobody answered")
        XCTAssertEqual(time.turned(to: .sleeping, at: 9_000), 0)
        XCTAssertEqual([0, 20, 95, 3_600, 24_060].map(TimeTogether.text), ["0 min", "< 1 min", "2 min", "1 h", "6 h 41 min"])
    }

    func testTheTimeOfEachDayIsKeptBesideWhatItCost() throws {
        let now = Date(timeIntervalSince1970: 1_780_000_000), day = 86_400.0
        var buckets = RollingUsageLedger.recordTime(into: [], seconds: 60, commands: 1, now: now - 40 * day)
        buckets = RollingUsageLedger.recordTime(into: buckets, seconds: 300, now: now - 3 * day)
        buckets = RollingUsageLedger.record(into: buckets, inputTokens: 1, cachedReadTokens: 0, outputTokens: 1, estimatedUSD: 0.5, provider: "OpenRouter", now: now)
        buckets = RollingUsageLedger.recordTime(into: buckets, seconds: 30, commands: 1, now: now)
        buckets = RollingUsageLedger.recordTime(into: buckets, seconds: 30, commands: 1, now: now)
        buckets = try JSONDecoder().decode([DailyUsageBucket].self, from: JSONEncoder().encode(buckets))
        let today = RollingUsageLedger.time(in: buckets, days: 1, now: now), month = RollingUsageLedger.time(in: buckets, days: 30, now: now)
        XCTAssertEqual([today.seconds, month.seconds], [60, 360])
        XCTAssertEqual([today.commands, month.commands], [2, 2])
        XCTAssertEqual(RollingUsageLedger.aggregate(buckets, now: now).totalEstimatedUSD, 0.5)
        // What an earlier version kept has no time in it.
        let old = try JSONDecoder().decode([DailyUsageBucket].self, from: JSONEncoder().encode([DailyUsageBucket(dayKey: "2026-05-28", stats: TokenUsageStats())]))
        XCTAssertNil(old[0].seconds)
    }

    func testACostReadsLikeAPriceTag() {
        XCTAssertEqual(CostParts(0).text, "$0.00")
        XCTAssertEqual(CostParts(0.0002).text, "<0.1\u{00A2}")
        XCTAssertEqual(CostParts(0.0047).text, "0.5\u{00A2}")
        XCTAssertEqual(CostParts(0.0994).text, "9.9\u{00A2}")
        XCTAssertEqual(CostParts(0.0996).text, "$0.10")
        XCTAssertEqual(CostParts(1_204.5).text, "$1204.50")
        XCTAssertEqual(CostParts(-.infinity).text, "$0.00")
        let cost = CostParts(14.4651)
        XCTAssertEqual([cost.sign, cost.whole, cost.rest], ["$", "14", ".47"])
    }

    // MARK: - Migration

    private func freshDefaults() -> UserDefaults {
        let name = "benson-migration-\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: name)!
        defaults.removePersistentDomain(forName: name)
        return defaults
    }

    func testMigrationRemovesEverySavedValueOfARetiredSetting() {
        let defaults = freshDefaults()
        for key in SettingsMigration.retiredKeys {
            defaults.set(false, forKey: key)
        }
        defaults.set("groq", forKey: "jarvis.sttMode")
        defaults.set(180, forKey: "jarvis.systemAudioBufferSeconds")
        defaults.set(10, forKey: "jarvis.screenshotHistoryTurns")
        defaults.set(9333, forKey: "jarvis.cdpPort")
        SettingsMigration.run(defaults)
        for key in SettingsMigration.retiredKeys {
            XCTAssertNil(defaults.object(forKey: key), "\(key) must not survive the migration")
        }
        XCTAssertEqual(defaults.integer(forKey: SettingsMigration.versionKey), SettingsMigration.currentVersion)
    }

    func testMigrationFoldsEffortIntoTheThreeLevels() {
        for (saved, expected) in [("low", "lowest"), ("max", "high"), ("medium", "medium"), ("lowest", "lowest"),
                                  ("high", "high"), ("extreme", "lowest")] {
            let defaults = freshDefaults()
            defaults.set(saved, forKey: "jarvis.reasoningEffort")
            SettingsMigration.run(defaults)
            XCTAssertEqual(defaults.string(forKey: "jarvis.reasoningEffort"), expected, saved)
        }
    }

    func testMigrationKeepsShellCommandsOffForPeopleWhoTurnedTheShortcutsOff() {
        let tiedOff = freshDefaults()
        tiedOff.set(false, forKey: "jarvis.enableShell")
        SettingsMigration.run(tiedOff)
        XCTAssertEqual(tiedOff.object(forKey: "jarvis.allowShellCommands") as? Bool, false)
        XCTAssertNil(tiedOff.object(forKey: "jarvis.enableShell"), "the shortcuts switch itself is gone")

        let ownChoice = freshDefaults()
        ownChoice.set(false, forKey: "jarvis.enableShell")
        ownChoice.set(true, forKey: "jarvis.allowShellCommands")
        SettingsMigration.run(ownChoice)
        XCTAssertEqual(ownChoice.object(forKey: "jarvis.allowShellCommands") as? Bool, true, "a value set on its own wins")

        let untouched = freshDefaults()
        SettingsMigration.run(untouched)
        XCTAssertNil(untouched.object(forKey: "jarvis.allowShellCommands"), "default stays on")
    }

    func testMigrationRunsOnceSoADeveloperKeyStaysAfterwards() {
        let defaults = freshDefaults()
        defaults.set(true, forKey: "jarvis.highResScreenshots")
        SettingsMigration.run(defaults)
        XCTAssertNil(defaults.object(forKey: "jarvis.highResScreenshots"))
        defaults.set(true, forKey: "jarvis.highResScreenshots")
        SettingsMigration.run(defaults)
        XCTAssertEqual(defaults.object(forKey: "jarvis.highResScreenshots") as? Bool, true)
    }

    func testTheLocalClickModelsKeysGoWithoutTouchingWhatWasSavedSinceTheFirstMigration() {
        let defaults = freshDefaults()
        defaults.set(1, forKey: SettingsMigration.versionKey)
        defaults.set(true, forKey: "jarvis.highResScreenshots")
        defaults.set("medium", forKey: "jarvis.reasoningEffort")
        for key in SettingsMigration.localClickModelKeys {
            defaults.set(true, forKey: key)
        }
        SettingsMigration.run(defaults)
        for key in SettingsMigration.localClickModelKeys {
            XCTAssertNil(defaults.object(forKey: key), "\(key) must not survive the migration")
        }
        XCTAssertEqual(defaults.object(forKey: "jarvis.highResScreenshots") as? Bool, true, "the first migration does not run again")
        XCTAssertEqual(defaults.string(forKey: "jarvis.reasoningEffort"), "medium")
        XCTAssertEqual(defaults.integer(forKey: SettingsMigration.versionKey), SettingsMigration.currentVersion)
    }

    /// Version 2 only reset the chimes, on Macs that still had the keys of the click model.
    func testTheKeysGoAfterTheChimesWereResetAndTheChimesStayAsChosenSince() {
        let defaults = freshDefaults()
        defaults.set(2, forKey: SettingsMigration.versionKey)
        defaults.set(true, forKey: "jarvis.enableChimes")
        for key in SettingsMigration.localClickModelKeys { defaults.set(true, forKey: key) }
        SettingsMigration.run(defaults)
        for key in SettingsMigration.localClickModelKeys { XCTAssertNil(defaults.object(forKey: key), key) }
        XCTAssertEqual(defaults.object(forKey: "jarvis.enableChimes") as? Bool, true)
    }

    /// Version 4: what someone had switched on goes, and so does the key of the Google helper model, once.
    func testTheChoicesBensonMakesItselfAreForgottenAndTheGoogleKeyIsDeletedOnce() {
        for version in [0, 3, 4] {
            let defaults = freshDefaults(), deleted = OSAllocatedUnfairLock(initialState: [KeychainStore.Account]())
            defaults.set(version, forKey: SettingsMigration.versionKey)
            defaults.set(true, forKey: "jarvis.enableChimes")
            for key in SettingsMigration.choicesBensonMakesKeys { defaults.set(true, forKey: key) }
            for _ in 1...2 {
                SettingsMigration.run(defaults) { account in deleted.withLock { $0.append(account) } }
            }
            for key in SettingsMigration.choicesBensonMakesKeys { XCTAssertEqual(defaults.object(forKey: key) == nil, version < 4, key) }
            XCTAssertEqual(deleted.withLock { $0 }, version < 4 ? [.geminiDecision] : [])
            if version == 3 { XCTAssertEqual(defaults.object(forKey: "jarvis.enableChimes") as? Bool, true) }
        }
    }

    func testTheLocalClickModelsDownloadAndLogsAreDeletedAndNothingElse() throws {
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent("benson-retired-\(UUID().uuidString)", isDirectory: true)
        defer { try? files.removeItem(at: root) }
        let models = root.appendingPathComponent("Benson/Models", isDirectory: true), logs = root.appendingPathComponent("Logs", isDirectory: true)
        let gone = [
            models.appendingPathComponent("Swooplet-Omni-2B/abc/model.gguf"), models.appendingPathComponent("Swooplet-Omni-2B/run/server.pid"),
            logs.appendingPathComponent("click-paths.jsonl"), logs.appendingPathComponent("local-click-server.log")
        ]
        let kept = [models.appendingPathComponent("parakeet/encoder.bin"), logs.appendingPathComponent("stage-timings.jsonl")]
        for file in gone + kept {
            try files.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            try Data([1]).write(to: file)
        }
        SettingsMigration.removeRetiredFiles(applicationSupport: root, logs: logs)
        SettingsMigration.removeRetiredFiles(applicationSupport: root, logs: logs)
        XCTAssertFalse(files.fileExists(atPath: models.appendingPathComponent("Swooplet-Omni-2B").path))
        for file in gone { XCTAssertFalse(files.fileExists(atPath: file.path), file.lastPathComponent) }
        for file in kept { XCTAssertTrue(files.fileExists(atPath: file.path), file.lastPathComponent) }
    }

    func testMigrationDropsAProviderFromANewerBuild() {
        let defaults = freshDefaults()
        defaults.set("someday", forKey: "jarvis.providerChoice")
        SettingsMigration.run(defaults)
        XCTAssertNil(defaults.string(forKey: "jarvis.providerChoice"))
        let custom = freshDefaults()
        custom.set("custom", forKey: "jarvis.providerChoice")
        SettingsMigration.run(custom)
        XCTAssertEqual(custom.string(forKey: "jarvis.providerChoice"), "custom", "Local or custom stays chosen")
    }

    // MARK: - Automatic behaviour

    func testChimesAreOffUntilSomeoneTurnsThemOn() {
        XCTAssertFalse(SoundCuePlayer.areOnByDefault)
        // Off once for everyone who has them from before, and on again for whoever turns them on after that.
        for version in [0, 1] {
            let defaults = freshDefaults()
            defaults.set(version, forKey: SettingsMigration.versionKey)
            defaults.set(true, forKey: "jarvis.enableChimes")
            SettingsMigration.run(defaults)
            XCTAssertNil(defaults.object(forKey: "jarvis.enableChimes"))
            defaults.set(true, forKey: "jarvis.enableChimes")
            SettingsMigration.run(defaults)
            XCTAssertEqual(defaults.object(forKey: "jarvis.enableChimes") as? Bool, true)
        }
    }

    @MainActor
    func testFormerSettingsAreFixedBehaviour() {
        let state = AppState.shared
        XCTAssertTrue(state.enablePrivacyShield)
        XCTAssertTrue(state.enableShellAndAppleScript, "instant app and tab shortcuts are always on")
        XCTAssertTrue(state.useSileroVAD)
        XCTAssertTrue(state.useLocalAddresseeFilter)
        XCTAssertTrue(state.requireWakeWordDuringMedia)
        XCTAssertTrue(state.pauseListeningWhenLocked)
        XCTAssertTrue(state.autoEffortBump)
        XCTAssertTrue(state.screenshotEveryTurn)
        XCTAssertTrue(state.snapNearMissClicks)
        XCTAssertTrue(state.guardUnrequestedLinks)
        XCTAssertFalse(state.preferActiveWindowCrop)
        XCTAssertEqual(state.screenshotHistoryTurns, 2)
        XCTAssertEqual(state.systemAudioBufferSeconds, 90)
        XCTAssertFalse(state.backgroundModeEnabled)
        XCTAssertFalse(state.enableBrowserCDP)
        XCTAssertFalse(state.enableSystemAudioEar)
        XCTAssertFalse(state.anthropicServerWebSearch)
        XCTAssertFalse(state.numberedMarksForCustomModels)
        XCTAssertEqual(state.customCoordinateSpace, .auto)
        XCTAssertTrue(LatencySettings.skipNavigationScreenshot)
        XCTAssertTrue(LatencySettings.dropEarlierCommandScreenshots)
        XCTAssertEqual(state.sttMode, state.isEarlybirdAvailable ? .earlybird : .appleLocal)
    }

    @MainActor
    func testThoroughStaysOnThePickedModelAndOtherLevelsFold() {
        let state = AppState.shared
        let saved = state.reasoningEffort
        defer { state.reasoningEffort = saved }
        XCTAssertFalse(SimpleEffortLevel.thorough.detail.contains("stronger model"))
        state.reasoningEffort = .max
        XCTAssertEqual(state.reasoningEffort, .high, "Max folds into Thorough")
        state.reasoningEffort = .low
        XCTAssertEqual(state.reasoningEffort, .lowest, "Low folds into Fast")
        XCTAssertEqual(SimpleEffortLevel.allCases.map(\.effort), [.lowest, .medium, .high])
    }

    @MainActor
    func testSendCountdownFollowsConfirmBeforeRiskyActions() {
        let state = AppState.shared
        let saved = state.requireVoiceConfirmation
        defer { state.requireVoiceConfirmation = saved }
        state.requireVoiceConfirmation = true
        XCTAssertTrue(state.confirmSends)
        state.requireVoiceConfirmation = false
        XCTAssertFalse(state.confirmSends)
    }

    @MainActor
    func testOpenMicOverlapNeedsAHelperKey() {
        let state = AppState.shared
        let jev = state.hasJevKey
        defer { state.hasJevKey = jev }
        state.hasJevKey = false
        XCTAssertFalse(state.useSpeculativeTriageOverlap)
        state.hasJevKey = true
        XCTAssertTrue(state.useSpeculativeTriageOverlap)
    }

    func testDevToolsPortIsReadFromTheBrowserProfile() throws {
        XCTAssertEqual(CDPPortDiscovery.parse("9333\n/devtools/browser/abc\n"), 9333)
        XCTAssertNil(CDPPortDiscovery.parse("80\n"), "privileged ports are not a debugging port")
        XCTAssertNil(CDPPortDiscovery.parse("not a port"))

        let support = FileManager.default.temporaryDirectory.appendingPathComponent("benson-cdp-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: support) }
        XCTAssertNil(CDPPortDiscovery.discover(in: support))
        let brave = support.appendingPathComponent("BraveSoftware/Brave-Browser", isDirectory: true)
        try FileManager.default.createDirectory(at: brave, withIntermediateDirectories: true)
        try "9444\n/devtools/browser/x\n".write(to: brave.appendingPathComponent("DevToolsActivePort"), atomically: true, encoding: .utf8)
        XCTAssertEqual(CDPPortDiscovery.discover(in: support), 9444)
    }

    // MARK: - Speech language plan

    private func plan(_ languages: [String], apple: [String] = ["en-US", "ja-JP", "ar-SA", "zh-CN", "fr-FR"]) -> SpeechLanguagePlan {
        SpeechLanguagePlan.resolve(preferredLanguages: languages) {
            AppleSpeechCommandTranscriber.bestLocale(for: $0, supported: apple)
        }
    }

    func testEnglishUsesTheEnglishVoicePack() {
        let english = plan(["en-GB", "en-US"])
        XCTAssertTrue(english.allEnglish)
        XCTAssertTrue(english.usesVoicePack)
        XCTAssertNil(english.appleCommandLocale)
        XCTAssertEqual(english.parakeetChoice(hasV2Cached: false, hasUltraCached: false), .englishV2)
        XCTAssertEqual(english.parakeetChoice(hasV2Cached: false, hasUltraCached: true), .englishV2, "v2 is downloaded; Ultra stands in")
        XCTAssertEqual(english.stopgapChoice(hasV2Cached: false, hasUltraCached: true), .multilingualUltra)
        XCTAssertEqual(english.parakeetChoice(hasV2Cached: true, hasUltraCached: true), .englishV2)
    }

    func testCoveredLanguagesUseTheMultilingualVoicePack() {
        for languages in [["fr-FR", "en-US"], ["de-DE"], ["uk-UA"]] {
            let p = plan(languages)
            XCTAssertTrue(p.usesVoicePack, "\(languages)")
            XCTAssertEqual(p.parakeetChoice(hasV2Cached: true, hasUltraCached: false), .multilingualUltra, "\(languages)")
        }
        // English first, other languages after it: still the English pack.
        XCTAssertEqual(plan(["en-US", "es-ES"]).parakeetChoice(hasV2Cached: true, hasUltraCached: false), .englishV2)
    }

    /// Someone speaking Japanese or Arabic is still understood: Apple's speech recognition takes the commands.
    func testUncoveredLanguagesFallBackToAppleSpeech() {
        let japanese = plan(["ja-JP", "en-US"])
        XCTAssertFalse(japanese.usesVoicePack)
        XCTAssertEqual(japanese.appleCommandLocale, "ja-JP")
        XCTAssertEqual(japanese.languageName, "Japanese")
        XCTAssertEqual(plan(["ar"]).appleCommandLocale, "ar-SA")
        XCTAssertEqual(plan(["zh-Hans-CN"]).appleCommandLocale, "zh-CN")
        XCTAssertTrue(plan(["ja-JP"]).summary.contains("Apple Speech"))
        // Apple has no recognizer for it either: the voice pack is the best there is.
        let unknown = plan(["xx-YY"])
        XCTAssertTrue(unknown.usesVoicePack)
        XCTAssertNil(unknown.appleCommandLocale)
    }

    func testAppleLocaleMatching() {
        let supported = ["en-US", "en-GB", "zh-CN", "zh-TW", "yue-CN", "pt-BR", "pt-PT"]
        XCTAssertEqual(AppleSpeechCommandTranscriber.bestLocale(for: "en_GB", supported: supported), "en-GB")
        XCTAssertEqual(AppleSpeechCommandTranscriber.bestLocale(for: "zh-Hant-TW", supported: supported), "zh-TW")
        XCTAssertEqual(AppleSpeechCommandTranscriber.bestLocale(for: "pt", supported: supported), "pt-BR")
        XCTAssertNil(AppleSpeechCommandTranscriber.bestLocale(for: "ko-KR", supported: supported))
        XCTAssertEqual(SpeechLanguagePlan.languageCode(of: "zh-Hans-CN"), "zh")
    }

    // MARK: - Sensitive sites

    func testSharedListHasTheSensitiveSites() throws {
        let sites = PrivacyAppList.active.sensitiveSites
        for host in ["chase.com", "1password.com", "bitwarden.com", "paypal.com", "coinbase.com", "pass.proton.me"] {
            XCTAssertTrue(sites.contains(host), host)
        }
        XCTAssertEqual(Set(sites).count, sites.count, "no repeats")
        for host in sites {
            XCTAssertEqual(SensitiveSites.normalizedHost(host), host, "\(host) is a plain lowercase host")
        }
    }

    /// The extension's own built-in list (`browser-extension/extension/lib/sites.js`) is part of the shared one, so
    /// the app never treats a site the extension refuses as an ordinary page.
    func testExtensionBuiltInSitesAreInTheSharedList() throws {
        let sitesJS = VoiceLexicon.repoSharedDirectory
            .deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("browser-extension/extension/lib/sites.js")
        let text = try String(contentsOf: sitesJS, encoding: .utf8)
        let start = try XCTUnwrap(text.range(of: "SENSITIVE_HOSTS = Object.freeze(["))
        let end = try XCTUnwrap(text.range(of: "]);", range: start.upperBound..<text.endIndex))
        let body = String(text[start.upperBound..<end.lowerBound])
        let hosts = body.split(separator: "'").enumerated().filter { $0.offset % 2 == 1 }.map { String($0.element) }
        XCTAssertGreaterThan(hosts.count, 20)
        let shared = Set(PrivacyAppList.builtIn.sensitiveSites)
        for host in hosts {
            XCTAssertTrue(shared.contains(host), "\(host) is in sites.js but not in privacy-apps.json")
        }
    }

    func testHostMatching() {
        XCTAssertTrue(SensitiveSites.host("online.chase.com", isOn: "chase.com"))
        XCTAssertTrue(SensitiveSites.host("CHASE.COM.", isOn: "chase.com"))
        XCTAssertTrue(SensitiveSites.host("www.chase.com", isOn: "chase.com"))
        XCTAssertFalse(SensitiveSites.host("notchase.com", isOn: "chase.com"))
        XCTAssertFalse(SensitiveSites.host("chase.com.evil.io", isOn: "chase.com"))
        XCTAssertEqual(SensitiveSites.host(ofURL: "https://secure.chase.com/web/auth?x=1"), "secure.chase.com")
        XCTAssertNil(SensitiveSites.host(ofURL: "chrome://newtab/"))
        XCTAssertNil(SensitiveSites.host(ofURL: "file:///Users/me/bank.html"))
    }

    func testHiddenListEntriesThatAreSites() {
        XCTAssertEqual(SensitiveSites.siteHost(fromEntry: "mybank.com"), "mybank.com")
        XCTAssertEqual(SensitiveSites.siteHost(fromEntry: "https://www.mybank.com/login?next=1"), "mybank.com")
        XCTAssertEqual(SensitiveSites.siteHost(fromEntry: "online.mybank.co.uk/accounts"), "online.mybank.co.uk")
        XCTAssertEqual(SensitiveSites.siteHost(fromEntry: "app.nordpass.com"), "app.nordpass.com")
        for app in ["1Password", "Keychain Access", "Signal", "com.agilebits.onepassword", "me.proton.pass", "com.1password", ""] {
            XCTAssertNil(SensitiveSites.siteHost(fromEntry: app), app)
        }
        XCTAssertEqual(SensitiveSites.storedEntry("  https://www.mybank.com/login "), "mybank.com")
        XCTAssertEqual(SensitiveSites.storedEntry(" WhatsApp "), "WhatsApp")
        XCTAssertEqual(SensitiveSites.userSites(from: ["1Password", "mybank.com", "MyBank.com", "work.example.org"]),
                       ["mybank.com", "work.example.org"])
    }

    func testSiteMatchSaysWhy() {
        XCTAssertEqual(SensitiveSites.match(host: "secure.chase.com", userSites: []), .builtIn)
        XCTAssertEqual(SensitiveSites.match(host: "intranet.example.org", userSites: ["example.org"]), .hiddenByUser)
        XCTAssertEqual(SensitiveSites.match(host: "chase.com", userSites: ["chase.com"]), .hiddenByUser, "the user's own entry names the reason")
        XCTAssertNil(SensitiveSites.match(host: "youtube.com", userSites: ["example.org"]))
        XCTAssertEqual(SensitiveSites.refusal(for: .builtIn), "Benson doesn't work on bank or password manager sites.")
        XCTAssertFalse(SensitiveSites.refusal(for: .hiddenByUser).contains("\u{2014}"))
        let hosts = SensitiveSites.extensionHosts(userSites: ["example.org", "chase.com"])
        XCTAssertTrue(hosts.contains("example.org"))
        XCTAssertEqual(hosts.filter { $0 == "chase.com" }.count, 1)
    }

    /// While a browser shows a hidden site it is a hidden app everywhere: screenshots, reading and every action.
    @MainActor
    func testBrowserOnAHiddenSiteIsTreatedLikeAHiddenApp() {
        let guardian = SensitiveSiteGuard.shared
        let before = guardian.generation
        guardian.setHiddenForTesting([
            .init(pid: 424_242, appName: "Google Chrome", bundleID: "com.google.Chrome", match: .builtIn)
        ])
        defer { guardian.setHiddenForTesting([]) }
        XCTAssertNotEqual(guardian.generation, before, "cached screenshots stop matching")
        XCTAssertTrue(PrivacyAppPolicy.isPrivacyBlocked(appName: "Google Chrome", bundleID: "com.google.Chrome", userExcludedApps: []))
        XCTAssertTrue(PrivacyAppPolicy.isPrivacyBlocked(appName: "", bundleID: "com.google.Chrome.helper", userExcludedApps: []))
        XCTAssertFalse(PrivacyAppPolicy.isPrivacyBlocked(appName: "Safari", bundleID: "com.apple.Safari", userExcludedApps: []))
        XCTAssertEqual(guardian.hiddenMatch(pid: 424_242), .builtIn)

        let click = ActionStep(
            op: "click", id: nil, x: 100, y: 100, end_x: nil, end_y: nil, dx: nil, dy: nil, text: nil, key: nil,
            keys: nil, target: nil, url: nil, query: nil, script: nil, command: nil, ms: nil, label: nil,
            condition: nil, then_command: nil
        )
        XCTAssertEqual(
            SafetyGate.evaluateRisk(for: click, targetAppName: "Google Chrome", targetBundleID: "com.google.Chrome", excludedAppNames: [])?.hardBlocked,
            true
        )

        guardian.setHiddenForTesting([])
        XCTAssertFalse(PrivacyAppPolicy.isPrivacyBlocked(appName: "Google Chrome", bundleID: "com.google.Chrome", userExcludedApps: []))
    }

    @MainActor
    func testAddingAWebAddressToTheHiddenListStoresItsHost() {
        let state = AppState.shared
        let saved = state.excludedPrivacyApps
        defer { state.excludedPrivacyApps = saved }
        state.excludedPrivacyApps = "1Password"
        state.addExcludedApp("https://www.mybank.com/login")
        state.addExcludedApp("MYBANK.COM")
        XCTAssertEqual(state.excludedAppNamesList(), ["1Password", "mybank.com"])
        XCTAssertTrue(SensitiveSiteGuard.shared.extensionHosts.contains("mybank.com"), "the extension learns the user's sites")
        state.removeExcludedApp("mybank.com")
        XCTAssertEqual(state.excludedAppNamesList(), ["1Password"])
        XCTAssertFalse(SensitiveSiteGuard.shared.extensionHosts.contains("mybank.com"))
    }
}
