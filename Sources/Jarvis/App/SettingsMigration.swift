import Foundation

/// One-time clean-up for the settings that became automatic or were removed. Their saved values are deleted, so
/// an old choice can never switch an automatic behaviour back (see `AutomaticBehaviour.swift`). Each version's part
/// runs once; a developer can still set an experiment's key again with `defaults write` afterwards.
public enum SettingsMigration {
    public static let versionKey = "jarvis.settingsMigrationVersion"
    public static let currentVersion = 4

    /// Keys whose saved value means nothing any more (version 1).
    public static let retiredKeys: [String] = [
        // Voice: the speech engine, voice pack and listening rules pick themselves.
        "jarvis.sttMode", "jarvis.parakeetModelChoice", "jarvis.enableTTSBargeIn",
        "jarvis.useLocalAddresseeFilter", "jarvis.requireWakeWordDuringMedia", "jarvis.pauseListeningWhenLocked",
        "jarvis.useSileroVAD", "jarvis.systemAudioBufferSeconds",
        // Model & Keys: effort is the only thinking control; screenshots, speed and accuracy are fixed.
        "jarvis.autoEffortBump", "jarvis.useDeepEscalation", "jarvis.useSpeculativeTriageOverlap",
        "jarvis.trimAccessibilityList", "jarvis.useOpenAIFastMode", "jarvis.useOpenAIWebSocket",
        "jarvis.preferActiveWindowCrop", "jarvis.screenshotHistoryTurns", "jarvis.screenshotEveryTurn",
        "jarvis.skipNavigationScreenshot", "jarvis.dropEarlierCommandScreenshots", "jarvis.highResScreenshots",
        "jarvis.verifyCompletionLocally", "jarvis.modelCompletionCheck", "jarvis.snapNearMissClicks",
        // Privacy & Safety: the shield, the countdowns and Benson's own shortcuts are always on.
        "jarvis.enablePrivacyShield", "jarvis.confirmSends", "jarvis.guardUnrequestedLinks", "jarvis.enableShell",
        "jarvis.cdpPort"
    ]

    /// Keys of the local click model, which is gone (version 3).
    public static let localClickModelKeys: [String] = ["jarvis.localClickModel", "jarvis.localClickAllClicks"]

    /// Settings that are gone since version 4: Benson picks these itself, or no longer does them.
    public static let choicesBensonMakesKeys: [String] = [
        "jarvis.backgroundMode", "jarvis.enableCDP", "jarvis.enableSystemAudioEar", "jarvis.custom.coordinateSpace",
        "jarvis.anthropicServerWebSearch", "jarvis.openAIUseTerraForVision", "jarvis.numberedMarksForCustomModels"
    ]

    /// Applies what is new since the last run. Safe to call on every launch.
    /// - Parameter deleteKey: How a saved key goes. Not on the main thread: the Keychain may take its time.
    public static func run(
        _ defaults: UserDefaults,
        deleteKey: @Sendable @escaping (KeychainStore.Account) -> Void = { account in
            DispatchQueue.global(qos: .utility).async { KeychainStore.delete(account) }
        }
    ) {
        let done = defaults.integer(forKey: versionKey)
        guard done < currentVersion else { return }
        if done < 1 { simplify(defaults) }
        // Chimes were on until someone turned them off. They are off now, for everyone once: whoever likes them turns them on.
        if done < 2 { defaults.removeObject(forKey: "jarvis.enableChimes") }
        for key in localClickModelKeys + choicesBensonMakesKeys {
            defaults.removeObject(forKey: key)
        }
        // The key of the Google helper model. Deleted without looking whether there is one.
        if done < 4 { deleteKey(.geminiDecision) }
        defaults.set(currentVersion, forKey: versionKey)
    }

    /// Deletes what the local click model left behind: its download (1.4 GB) and its two logs. Nothing in Benson reads
    /// or shows them any more.
    public static func removeRetiredFiles(
        applicationSupport: URL? = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first,
        logs: URL = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Logs/Benson", isDirectory: true)
    ) {
        let left = [
            applicationSupport?.appendingPathComponent("Benson/Models/Swooplet-Omni-2B", isDirectory: true),
            logs.appendingPathComponent("click-paths.jsonl"), logs.appendingPathComponent("local-click-server.log")
        ]
        for file in left.compactMap({ $0 }) where FileManager.default.fileExists(atPath: file.path) {
            try? FileManager.default.removeItem(at: file)
        }
    }

    /// Version 1.
    private static func simplify(_ defaults: UserDefaults) {
        // Effort: Low was the same as Lowest, Max the same as High; both fold into Fast and Thorough. A value from
        // a newer or broken build becomes Fast.
        if let raw = defaults.string(forKey: "jarvis.reasoningEffort") {
            let level = ReasoningEffortLevel(rawValue: raw) ?? .lowest
            defaults.set(SimpleEffortLevel(effort: level).effort.rawValue, forKey: "jarvis.reasoningEffort")
        }

        // "Terminal and AppleScript commands" used to follow "Instant app and tab shortcuts" until it was set on its
        // own. Keep what people had: shell commands stay off for anyone whose shortcuts switch turned them off.
        if defaults.object(forKey: "jarvis.allowShellCommands") == nil,
           let shortcuts = defaults.object(forKey: "jarvis.enableShell") as? Bool {
            defaults.set(shortcuts, forKey: "jarvis.allowShellCommands")
        }

        // The provider list is Anthropic, OpenAI, OpenRouter and Local or custom ("auto" is read as Anthropic).
        if let raw = defaults.string(forKey: "jarvis.providerChoice"), LLMProviderChoice(rawValue: raw) == nil {
            defaults.removeObject(forKey: "jarvis.providerChoice")
        }

        for key in retiredKeys {
            defaults.removeObject(forKey: key)
        }
    }
}
