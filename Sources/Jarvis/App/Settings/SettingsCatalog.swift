import Foundation

/// The pages of the Settings window, in sidebar order. About is not in the sidebar: the version at its foot opens it.
public enum SettingsPage: String, CaseIterable, Identifiable, Sendable {
    case general
    case features
    case modelAndKeys
    case voice
    case privacy
    case activity
    case about

    static let inSidebar = allCases.filter { $0 != .about }

    public var id: String { rawValue }

    /// Its name in `settings.json`, for the words and the icon.
    var lookID: String {
        switch self {
        case .modelAndKeys: return "model"
        case .activity: return "usage"
        default: return rawValue
        }
    }

    private var words: SettingsLook.Words? { SettingsLook.shared.pages.first { $0.id == lookID } }

    public var title: String { self == .about ? "About" : words?.title ?? lookID.capitalized }

    /// One plain line under the page title.
    public var summary: String {
        self == .about ? "Version, links, credits and licences." : AssistantName.said(words?.summary ?? "")
    }

    /// What is behind its Advanced card. Empty for a page without one.
    var advanced: String { AssistantName.said(words?.advanced ?? "") }
}

/// What Benson can do. Each has a card on the Features page, and a page of its own behind it.
public enum SettingsFeature: String, CaseIterable, Identifiable, Sendable {
    case phone, callNotes, live, voiceID, memory, toDo, ramble, skills, schedule, images, miniApps, guide, background

    public var id: String { rawValue }
    private var words: SettingsLook.Words? { SettingsLook.shared.features.first { $0.id == rawValue } }
    var title: String { words?.title ?? rawValue }
    var summary: String { AssistantName.said(words?.summary ?? "") }
    /// What to say to use it.
    var say: String? { words?.say.flatMap { $0.isEmpty ? nil : $0 } }
}

/// One searchable setting: its name, the page it lives on, and other words people might type.
public struct SettingsSearchEntry: Identifiable, Hashable, Sendable {
    /// Stable anchor used to scroll to the row on its page.
    public let id: String
    private let words: String
    public var title: String { AssistantName.said(words) }
    public let page: SettingsPage
    /// The feature whose own page holds the row. Nil for a row on the page itself.
    public let feature: SettingsFeature?
    public let keywords: [String]
    /// True when the row is behind the page's Advanced card.
    public let isAdvanced: Bool

    public init(id: String, title: String, page: SettingsPage, feature: SettingsFeature? = nil, keywords: [String] = [], isAdvanced: Bool = false) {
        self.id = id
        words = title
        self.page = page
        self.feature = feature
        self.keywords = keywords
        self.isAdvanced = isAdvanced
    }
}

/// Every searchable setting. Pages tag their rows with these entries so a search result can
/// scroll to the right row (and open what is behind the Advanced card first when it is needed).
public enum SettingsIndex {
    private static func entry(
        _ id: String,
        _ title: String,
        _ page: SettingsPage,
        _ keywords: [String] = [],
        advanced: Bool = false
    ) -> SettingsSearchEntry {
        SettingsSearchEntry(id: id, title: title, page: page, keywords: keywords, isAdvanced: advanced)
    }

    private static func entry(_ id: String, _ title: String, _ feature: SettingsFeature, _ keywords: [String] = []) -> SettingsSearchEntry {
        SettingsSearchEntry(id: id, title: title, page: .features, feature: feature, keywords: keywords)
    }

    // MARK: General
    public static let launchAtLogin = entry("general.launchAtLogin", "Open at login", .general, ["startup", "login items", "start automatically", "launch at login"])
    public static let onOffShortcut = entry("general.onOffShortcut", "Turn Benson on or off shortcut", .general, ["hotkey", "keyboard", "on", "off", "listening", "microphone", "option b"])
    public static let voiceIDShortcut = entry("general.voiceIDShortcut", "Voice ID shortcut", .voiceID, ["hotkey", "keyboard", "voice id", "my voice", "option v"])
    public static let muteShortcut = entry("general.muteShortcut", "Mute shortcut", .general, ["hotkey", "keyboard", "mute", "microphone", "option m"], advanced: true)
    public static let commandBarShortcut = entry("general.commandBarShortcut", "Talk to Benson shortcut", .general, ["hotkey", "talk", "listen", "microphone", "command bar", "notch bar", "keyboard", "option space", "type a command"])
    public static let alwaysShowCommandBar = entry("general.alwaysShowCommandBar", "Show the bar", .general, ["always show command bar", "type bar", "resting bar", "idle", "top bar", "position", "drag", "move", "status pill"])
    public static let mascot = entry("general.mascot", MascotSettings.title, .general, ["face", "avatar", "character", "pointer", "arrow", "icon", "look"])
    public static let pushToTalk = entry("general.pushToTalk", "Push to talk", .general, ["hold to talk", "ptt", "fn", "globe", "right option", "key"], advanced: true)
    public static let pushToTalkMode = entry("general.pushToTalkMode", "Push-to-talk mode", .general, ["smart dictation", "voice command", "ptt"], advanced: true)
    public static let updateAutomatically = entry("general.updateAutomatically", "Update itself", .general, ["update automatically", "auto update", "automatic updates", "install updates", "upgrade"])
    public static let updates = entry("general.updates", "Updates", .about, ["version", "release", "download", "new version", "github"])
    public static let skills = entry("skills.useSkills", "Use skills", .skills, ["saved skills", "teach", "routine", "steps", "macros", "repeat a task", "automation", "new skill", "edit", "rename", "delete", "automatic", "turn off"])
    public static let suggestsSkills = entry("skills.suggestSkills", "Suggest skills", .skills, ["offer", "automatic", "auto", "habits", "again", "repeat"])
    public static let callMe = entry("general.callMe", "What Benson calls you", .general, ["name", "sir", "ma'am", "boss", "nickname", "call me"])
    public static let persona = entry("general.persona", "Personality", .general, ["persona.md", "butler", "cheerful", "blunt", "character", "tone", "style", "jarvis"])
    public static let personalMemory = entry("general.personalMemory", "Personal memory", .memory, ["memory.md", "remember", "instructions", "preferences", "clear", "turn off"])
    public static let learnsFacts = entry("general.learnsFacts", "Remember things by itself", .memory, ["memory", "automatic memory", "learn", "facts", "auto"])
    public static let voiceShortcuts = entry("general.voiceShortcuts", "Voice shortcuts", .memory, ["shortcuts.md", "when i say", "macros", "clear"])
    static let live = entry("general.live", "Live", .live, ["gemini", "talk", "conversation", "voice", "realtime", "video", "watch", "screen share", "openrouter", "live mode"])
    static let liveModel = entry("general.liveModel", "Live voice", .live, ["model", "no voice", "silent", "gemini live 1", "gpt-realtime", "openai", "microsoft", "nothing kept", "private", "privacy", "cheaper", "price", "cost"])
    public static let callNotes = entry("general.callNotes", NotesDesk.title, .callNotes, ["meeting", "zoom", "teams", "facetime", "summary", "transcript", "minutes", "ramble mode", "record"])
    public static let callOffer = entry("general.callOffer", CallOffer.title, .callNotes, ["meeting", "zoom", "teams", "never again", "offer", "ask", "notes"])
    static let notesShortcut = entry("general.notesShortcut", "Call notes shortcut", .callNotes, ["hotkey", "keyboard", "take notes", "one call", "this call", "ramble mode", "option shift n"])
    public static let tips = entry("general.tips", Tips.title, .general, ["hint", "suggestion", "idea", "no more tips", "popup", "feature", "discover"])
    public static let toDoList = entry("general.toDoList", "To-do list", .toDo, ["tasks", "todo", "to do", "reminders", "checklist", "bar", "show", "hide"])
    public static let phone = entry("general.phone", "Use Benson from your phone", .phone, ["remote", "iphone", "android", "mobile", "qr code", "pair", "tailscale", "wifi", "away"])
    public static let stopShortcut = entry("general.stopShortcut", "Stop shortcut", .general, ["abort", "escape", "esc twice", "halt", "cancel", "hotkey"])
    public static let rerunSetup = entry("general.rerunSetup", "Run setup again", .general, ["onboarding", "welcome", "first run", "voice pack", "demo"], advanced: true)
    public static let mcpServer = entry("general.mcpServer", "MCP server", .general, ["claude code", "cursor", "codex", "config", "integration", "--mcp"], advanced: true)

    // MARK: Voice
    public static let wakePhrase = entry("voice.wakePhrase", "Its name", .voice, ["wake phrase", "wake word", "hey benson", "name", "trigger", "custom"])
    public static let keepListening = entry("voice.keepListening", "Keep listening for", .voice, ["open mic", "follow-up", "how long", "minutes", "timeout", "standby", "sleep", "always listening", "wake word"])
    public static let voiceID = entry("voice.voiceID", "Voice ID", .voiceID, ["speaker verification", "speaker recognition", "my voice", "enroll", "record", "fingerprint"])
    public static let voicePack = entry("voice.voicePack", "Voice pack", .voice, ["speech recognition", "speech engine", "parakeet", "earlybird", "apple speech", "language", "languages", "download", "accuracy", "transcription", "speech detection", "silero", "smart turn", "delete", "disk", "speech model"], advanced: true)
    public static let spokenLanguage = entry("voice.spokenLanguage", "Language you speak", .voice, ["language", "languages", "not understood", "misheard", "accent", "tinyasr", "speech recognition", "japanese", "chinese", "korean", "arabic", "hindi", "turkish", "vietnamese"], advanced: true)
    public static let transcription = entry("voice.transcription", "Transcription", .voice, ["cloud", "hybrid", "on this mac", "openrouter", "elevenlabs", "scribe", "speech to text", "accuracy", "accurate", "private"], advanced: true)
    public static let ownWords = entry("voice.ownWords", "Names to know", .voice, ["your names", "vocabulary", "dictionary", "custom words", "misheard", "spelling", "pronunciation", "learn"])
    public static let replyVoice = entry("voice.replyVoice", "Reply voice", .voice, ["speak replies", "talk back", "voices", "spoken replies", "tts", "text to speech", "system voice", "paradee", "darian", "speak"])
    public static let voiceSpeed = entry("voice.voiceSpeed", "Voice speed", .voice, ["speaking rate", "talk faster", "slower", "pace", "reply voice", "quick"])
    public static let soundChimes = entry("voice.chimes", "Chimes", .voice, ["sound chimes", "sounds", "chime", "beep", "audio cues"])
    public static let microphone = entry("voice.microphone", "Microphone", .voice, ["input device", "mic", "audio input", "airpods", "bluetooth", "headset", "built-in mic", "call mode"])
    public static let echoCancellation = entry("voice.echoCancellation", "Echo cancellation", .voice, ["speech enhancer", "localvqe", "speakers", "music", "media", "aec"], advanced: true)

    // MARK: Mini Apps
    public static let miniApps = entry("miniApps.kept", "Your mini apps", .miniApps, ["rename", "delete", "mini app", "small app", "widget", "calculator", "tool", "generate", "build an app"])

    // MARK: Schedule
    public static let timedCommands = entry("schedule.timedCommands", "Timed commands and reminders", .schedule, ["cron", "cron job", "schedule", "scheduled", "timer", "every day", "repeat", "daily", "weekly", "later", "automation", "remind me"])

    // MARK: Model & Keys
    public static let provider = entry("model.provider", "Provider", .modelAndKeys, ["anthropic", "openai", "openrouter", "deepseek", "gemini", "google", "chatgpt", "plus", "pro", "subscription", "local", "custom", "claude", "gpt", "api", "model", "ollama", "lm studio"], advanced: true)
    public static let apiKey = entry("model.apiKey", "API key", .modelAndKeys, ["key", "keychain", "token", "secret", "verify", "sk-"], advanced: true)
    public static let openRouterModel = entry("model.openRouterModel", "OpenRouter model", .modelAndKeys, ["model picker", "price", "models", "catalog"])
    public static let deepSeekModel = entry("model.deepSeekModel", "DeepSeek model", .modelAndKeys, ["model picker", "models", "flash", "pro", "china"], advanced: true)
    public static let geminiModel = entry("model.geminiModel", "Gemini model", .modelAndKeys, ["model picker", "models", "flash", "helium", "google"], advanced: true)
    public static let openRouterSignIn = entry("model.openRouterSignIn", "Sign in with OpenRouter", .modelAndKeys, ["openrouter", "log in", "login", "oauth", "account", "key"], advanced: true)
    static let proAccount = entry("model.proAccount", "Benson Pro", .modelAndKeys, ["plan", "account", "subscription", "sign in", "log in", "sign out", "included", "usage", "invoice", "cancel"], advanced: true)
    public static let chatGPTSignIn = entry("model.chatGPTSignIn", "Use OpenAI with an API key or ChatGPT plan", .modelAndKeys, ["sign in", "log in", "login", "sign out", "account", "plus", "pro", "subscription", "usage", "limit", "openai"], advanced: true)
    public static let chatGPTModel = entry("model.chatGPTModel", "ChatGPT model", .modelAndKeys, ["model picker", "models", "gpt"], advanced: true)
    public static let chatGPTFastMode = entry("model.chatGPTFastMode", "Fast mode", .modelAndKeys, ["chatgpt", "speed", "priority", "quick"], advanced: true)
    public static let customEndpoint = entry("model.customEndpoint", "Local or custom endpoint", .modelAndKeys, ["ollama", "lm studio", "mlx", "omlx", "vllm", "vercel", "base url", "model id", "local model", "self-hosted"], advanced: true)
    public static let effort = entry("model.effort", "How hard it thinks", .modelAndKeys, ["effort", "reasoning", "thinking", "fast", "balanced", "thorough", "speed", "deep model", "sonnet", "sol", "boost"])
    static let imageModel = entry("model.imageModel", "Image model", .images, ["picture", "photo", "generate", "nano banana", "gpt image", "art"])
    static let imageQuality = entry("model.imageQuality", "Image quality", .images, ["pictures", "resolution", "detail", "size", "4k", "fast", "best"])
    static let keepImages = entry("model.keepImages", "Delete unsaved images after", .images, ["pictures", "keep images", "storage", "saved", "downloads", "folder"])
    public static let jevKey = entry("model.jevKey", "Jev key", .modelAndKeys, ["jev turbo", "typesafe", "side talk", "other people talking", "helper key"], advanced: true)

    // MARK: Permissions
    public static let micPermission = entry("permissions.microphone", "Microphone access", .privacy, ["permission", "mic", "privacy", "allow"])
    public static let accessibilityPermission = entry("permissions.accessibility", "Accessibility access", .privacy, ["permission", "click", "type", "control", "allow", "override", "protection"])
    public static let screenRecordingPermission = entry("permissions.screenRecording", "Screen Recording access", .privacy, ["permission", "screen capture", "see the screen", "allow"])
    public static let speechPermission = entry("permissions.speech", "Speech Recognition access", .privacy, ["permission", "apple speech", "dictation", "language", "allow"])
    public static let inputMonitoringPermission = entry("permissions.inputMonitoring", "Keyboard shortcuts access", .privacy, ["input monitoring", "esc twice", "push to talk", "event tap", "allow"])

    // MARK: Privacy & Safety
    public static let hiddenApps = entry("privacy.hiddenApps", "Hidden apps and sites", .privacy, ["privacy shield", "blocked apps", "exclude", "1password", "bank", "banking", "password manager", "websites", "domains", "redact", "mask", "privacy"])
    public static let stealthOnScreenShare = entry("privacy.stealth", "Hide in screen shares", .privacy, ["hide benson when sharing your screen", "stealth", "zoom", "meet", "discord", "screen share"])
    public static let ownBrowser = entry("privacy.ownBrowser", "Benson\u{2019}s own browser", .background, ["background", "background task", "cookies", "sign out", "clear", "second browser"])
    public static let remembersConversation = entry("privacy.conversation", "Remember our talks", .privacy, ["remember conversations", "memory", "history", "forget", "remember", "restart", "session", "chat"])
    public static let confirmRiskyActions = entry("privacy.confirmRisky", "Ask me first", .privacy, ["confirm before risky actions", "confirmation", "delete", "send", "safety", "message", "always allow", "deny"])
    public static let terminalCommands = entry("privacy.terminal", "Terminal and AppleScript commands", .general, ["shell", "scripts", "applescript", "terminal"], advanced: true)

    // MARK: Features without a setting
    static let ramble = entry("features.ramble", "Ramble mode", .ramble, ["think aloud", "out loud", "brainstorm", "notes", "summary", "listen"])
    static let guide = entry("features.guide", "Guide", .guide, ["guide me", "show me how", "step by step", "teach", "learn", "where to click"])
    static let inBackground = entry("features.background", "In the background", .background, ["background task", "browser", "own window", "meanwhile"])

    // MARK: Downloads
    public static let downloads = entry("models.downloads", "Downloads on this Mac", .voice, ["local models", "voice id model", "echo cancellation model", "speaker", "wespeaker", "localvqe", "delete", "disk", "storage", "space"], advanced: true)

    // MARK: Activity
    public static let spending = entry("activity.spending", "Spending", .activity, ["cost", "usd", "price", "tokens", "30 days", "90 days", "provider", "money", "usage", "cache"])
    static let planUsage = entry("activity.plan", "Benson Pro this month", .activity, ["commands left", "images", "live", "plan", "limit", "used", "extra commands", "usage"])
    public static let dailySpendingLimit = entry("activity.dailyLimit", "Daily limit", .activity, ["daily spending limit", "budget", "cost", "limit", "money", "spend", "cap", "runaway"])
    public static let timeTogether = entry("activity.time", "Time with Benson", .activity, ["time", "hours", "minutes", "today", "30 days", "commands", "how long", "screen time", "activity"])
    public static let activityLog = entry("activity.log", "Activity log", .activity, ["log", "history", "recent", "events", "clear"])
    public static let diagnostics = entry("activity.diagnostics", "Copy a report", .activity, ["copy diagnostics", "report", "bug", "github issue", "timings", "debug", "memory", "ram"])

    // MARK: About
    public static let version = entry("about.version", "Version", .about, ["about", "build", "release"])
    public static let links = entry("about.links", "Links", .about, ["github", "website", "source code", "issues", "report a problem", "report a bug", "send feedback", "idea", "suggestion", "contact", "email", "newsletter"])
    public static let credits = entry("about.credits", "Credits and licences", .about, ["license", "licence", "open source", "attribution", "earlybird", "fluidaudio", "darian"])

    /// Every entry, in page order. Settings added by other features append their own entries here.
    public static let all: [SettingsSearchEntry] = [
        launchAtLogin, updateAutomatically, alwaysShowCommandBar, mascot, tips, callMe, persona, commandBarShortcut, onOffShortcut, stopShortcut,
        muteShortcut, pushToTalk, pushToTalkMode, terminalCommands, mcpServer, rerunSetup,

        phone,
        callNotes, notesShortcut, callOffer, live, liveModel,
        voiceID, voiceIDShortcut,
        personalMemory, learnsFacts, voiceShortcuts,
        toDoList,
        ramble,
        skills, suggestsSkills,
        timedCommands,
        imageModel, imageQuality, keepImages,
        miniApps,
        guide,
        inBackground, ownBrowser,

        provider, proAccount, apiKey, openRouterSignIn, openRouterModel, deepSeekModel, geminiModel, chatGPTSignIn, chatGPTModel, customEndpoint, effort,
        chatGPTFastMode, jevKey,

        wakePhrase, keepListening, microphone, replyVoice, voiceSpeed, soundChimes, ownWords, spokenLanguage, transcription, voicePack, echoCancellation, downloads,

        micPermission, accessibilityPermission, screenRecordingPermission, inputMonitoringPermission, speechPermission,
        hiddenApps, stealthOnScreenShare, remembersConversation, confirmRiskyActions,

        spending, planUsage, dailySpendingLimit, timeTogether, activityLog, diagnostics,

        version, updates, links, credits,
    ]

    /// The entries whose rows the current provider shows. Rows for one provider (the OpenRouter model, the
    /// custom endpoint) are left out for the others, so a search never points at a row that is not there.
    public static func visibleEntries(
        provider: LLMProviderChoice,
        openRouterModelID: String,
        hasJevKey: Bool = false,
        in entries: [SettingsSearchEntry] = all
    ) -> [SettingsSearchEntry] {
        entries.filter { isVisible($0, provider: provider, openRouterModelID: openRouterModelID, hasJevKey: hasJevKey) }
    }

    public static func isVisible(_ entry: SettingsSearchEntry, provider: LLMProviderChoice, openRouterModelID: String, hasJevKey: Bool = false) -> Bool {
        switch entry.id {
        case jevKey.id:
            // With OpenRouter the same small model is asked with the key that is there already, so nobody needs one more.
            // A key that was saved stays in sight, so that it can be removed.
            return hasJevKey || provider != .openRouter && provider != .pro
        case proAccount.id, planUsage.id:
            return provider == .pro
        case openRouterModel.id, openRouterSignIn.id:
            return provider == .openRouter
        case chatGPTSignIn.id:
            return provider.listed == .openAI
        case chatGPTModel.id, chatGPTFastMode.id:
            return provider == .chatGPT
        case deepSeekModel.id:
            return provider == .deepSeek
        case geminiModel.id:
            return provider == .gemini
        case apiKey.id:
            // A ChatGPT plan is signed in to and has no key.
            return provider != .chatGPT && provider != .pro
        case customEndpoint.id:
            return provider == .custom
        default:
            return true
        }
    }

    public static func entry(withID id: String) -> SettingsSearchEntry? {
        all.first { $0.id == id }
    }
}

/// The search behind the Settings sidebar. Pure, so it can be tested without any UI.
public enum SettingsSearch {
    /// Lowercased, accent-free, single-spaced text for matching.
    public static func normalized(_ text: String) -> String {
        text.folding(options: [.caseInsensitive, .diacriticInsensitive, .widthInsensitive], locale: Locale(identifier: "en_US_POSIX"))
            .split(whereSeparator: { $0.isWhitespace })
            .joined(separator: " ")
    }

    /// The words of a query, normalized. An empty or blank query has no tokens.
    public static func tokens(_ query: String) -> [String] {
        normalized(query).split(separator: " ").map(String.init)
    }

    /// True when every word of the query appears in the setting's name or its other words.
    /// Page names are matched separately by `pages(matching:)`.
    public static func matches(_ entry: SettingsSearchEntry, query: String) -> Bool {
        let words = tokens(query)
        guard !words.isEmpty else { return false }
        let haystack = normalized(([entry.title] + entry.keywords).joined(separator: " "))
        return words.allSatisfy { haystack.contains($0) }
    }

    /// How well an entry matches (lower is better), or nil when it does not match.
    static func rank(_ entry: SettingsSearchEntry, query: String) -> Int? {
        guard matches(entry, query: query) else { return nil }
        let title = normalized(entry.title)
        let phrase = tokens(query).joined(separator: " ")
        if title.hasPrefix(phrase) { return 0 }
        let titleWords = title.split(separator: " ").map(String.init)
        let words = tokens(query)
        if words.allSatisfy({ word in titleWords.contains(where: { $0.hasPrefix(word) }) }) { return 1 }
        if words.allSatisfy({ title.contains($0) }) { return 2 }
        return 3
    }

    /// Settings that match the query, best matches first (ties keep page order). Empty for a blank query.
    public static func results(for query: String, in entries: [SettingsSearchEntry] = SettingsIndex.all) -> [SettingsSearchEntry] {
        entries.enumerated()
            .compactMap { offset, entry in rank(entry, query: query).map { (rank: $0, offset: offset, entry: entry) } }
            .sorted { ($0.rank, $0.offset) < ($1.rank, $1.offset) }
            .map(\.entry)
    }

    /// Pages to list in the sidebar: all of them for a blank query, otherwise the pages whose name
    /// matches (first), then those whose description matches, then those that hold a matching
    /// setting, each group in sidebar order.
    public static func pages(matching query: String, in entries: [SettingsSearchEntry] = SettingsIndex.all) -> [SettingsPage] {
        let words = tokens(query)
        guard !words.isEmpty else { return SettingsPage.allCases }
        let hits = Set(results(for: query, in: entries).map(\.page))
        func rank(_ page: SettingsPage) -> Int? {
            let title = normalized(page.title)
            if words.allSatisfy({ title.contains($0) }) { return 0 }
            let described = normalized(page.title + " " + page.summary)
            if words.allSatisfy({ described.contains($0) }) { return 1 }
            return hits.contains(page) ? 2 : nil
        }
        return SettingsPage.allCases.enumerated()
            .compactMap { offset, page in rank(page).map { (rank: $0, offset: offset, page: page) } }
            .sorted { ($0.rank, $0.offset) < ($1.rank, $1.offset) }
            .map(\.page)
    }
}
