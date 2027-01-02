import Foundation

/// Who talks with the user in Live. The first two hear the user, see the screen and answer with a voice of their own. With
/// Voxtral Benson answers itself and only its voice is another one. With none of them its answers are only shown. All are
/// reached through OpenRouter with the key for it, and the ones in `inPro` through Benson Pro as well (`LiveOffer`).
enum LiveModel: String, CaseIterable, Identifiable, Sendable {
    case liveOne = "google/gemini-live-1"
    case voxtral = "mistralai/voxtral-mini-tts-3-1"
    case realtime = "openai/gpt-realtime-2.1"
    case silent = "none"

    static let key = "jarvis.liveModel"
    static let standard = liveOne
    static var chosen: LiveModel { UserDefaults.standard.string(forKey: key).flatMap(LiveModel.init) ?? standard }
    /// Benson Pro includes these. The others need an OpenRouter key of one's own.
    static let inPro: [LiveModel] = [.liveOne, .silent]

    var id: String { rawValue }
    var name: String {
        switch self {
        case .liveOne: "Gemini Live 1"
        case .voxtral: "Voxtral"
        case .realtime: "GPT-Realtime 2.1"
        case .silent: "No voice"
        }
    }

    /// It hears the user itself and answers what is only talk.
    var talksItself: Bool { self == .liveOne || self == .realtime }

    /// It ends by itself when nobody has spoken for so long, in seconds. A live model is paid for while it listens.
    var longestSilence: Double { talksItself ? 180 : 600 }

    var strength: String {
        switch self {
        case .liveOne: "recommended"
        case .voxtral: "nothing kept, slower to answer"
        case .realtime: "nothing kept, costs more"
        case .silent: "only shows its answers"
        }
    }

    /// The only company that may run it, as OpenRouter names it. OpenAI itself keeps what it hears, Microsoft doesn't.
    var onlyAt: String? { self == .realtime ? "azure" : nil }

    /// What becomes of the user's voice and of the pictures, by OpenRouter's list of what each company does with them.
    func privacy(isPro: Bool = false) -> String {
        let way = isPro ? "Benson Pro and OpenRouter" : "OpenRouter"
        if self == .silent { return "While Live is on, your words go through \(way) as text, to decide what to do. They aren\u{2019}t kept or used for training." }
        guard talksItself else {
            return "While Live is on, your words and its answers go through \(way) as text, to decide what to do and to be spoken. Neither is kept or used for training."
        }
        let who = self == .realtime ? "Microsoft" : "Google"
        return "While Live is on, your voice and pictures of your screen go to \(who) through \(way). Hidden apps and password fields are left out. "
            + (self == .realtime ? "Nothing is kept, and nothing is used for training." : "It isn\u{2019}t used for training. Google keeps it for up to 55 days.")
            + " To decide what to do, your words also go to a small model as text, and that isn\u{2019}t kept."
    }

    /// Google's model tells what it heard, in words, takes pictures as they come and goes on by itself after a task.
    /// OpenAI's has to be asked to go on, and keeps every picture, so it gets one only when the user begins to speak.
    var isGoogle: Bool { self == .liveOne }

    /// As measured in talks of two minutes, with a question every 20 s. All that was said before is paid for again with every
    /// answer, so the list prices alone mislead.
    var price: String {
        let cents = switch self {
        case .liveOne: "1 cent"
        case .voxtral, .silent: ""
        case .realtime: "3 to 6 cents"
        }
        if self == .silent { return "Almost nothing on top of what your model costs" }
        guard talksItself else { return "About 0.1 cents an answer, on top of what your model costs" }
        return "About \(cents) a minute, more in long talks"
    }

    /// List prices in USD: a minute of listening, a minute of talking, and one picture of the screen.
    var perMinuteHeard: Double { isGoogle ? 0.005 : talksItself ? 0.019 : 0 }
    var perMinuteSaid: Double { isGoogle ? 0.018 : talksItself ? 0.077 : 0 }
    var perPicture: Double { isGoogle ? 0.015 / 60 : talksItself ? 0.005 : 0 }
}

/// Which voices there are for Live, and what each goes through. With Benson Pro the ones it includes go through that, also when
/// there is an OpenRouter key, so that nobody pays for what is included, and never the other way round when the time is used up.
struct LiveOffer: Equatable, Sendable {
    /// Benson works with Benson Pro.
    var isPro: Bool
    /// There is an OpenRouter key.
    var hasKey: Bool
    /// What was picked.
    var picked: LiveModel

    var models: [LiveModel] { hasKey ? LiveModel.allCases : isPro ? LiveModel.inPro : [] }
    var isThere: Bool { !models.isEmpty }

    /// Who picked a voice that keeps nothing is not moved to one that does.
    var model: LiveModel { !isThere || models.contains(picked) ? picked : .silent }

    func isIncluded(_ model: LiveModel) -> Bool { isPro && LiveModel.inPro.contains(model) }

    /// `time`: how much of this month's is used, when that is known.
    func price(time: BensonPro.Plan.Share? = nil) -> String {
        guard isIncluded(model) else { return "\(model.price). Comes from your OpenRouter credit." }
        guard model.talksItself else { return "Included in Benson Pro. What it does counts as AI commands." }
        return "Included in Benson Pro" + (time.map { ": \(($0.used + 59) / 60) of \($0.of / 60) minutes used this month." } ?? ".")
    }

    var privacy: String { model.privacy(isPro: isIncluded(model)) }
}

extension AppState {
    var liveOffer: LiveOffer { LiveOffer(isPro: usesPro, hasKey: hasOpenRouterKey, picked: .chosen) }
}

/// What the bar shows while Live is on.
struct LiveSign: Equatable, Sendable {
    enum Phase: Sendable { case connecting, listening, speaking }

    var phase = Phase.connecting
    /// Benson is doing something it was asked for.
    var isWorking = false
    /// What Benson itself speaks with. Nil when a live model does the talking, or nobody.
    var voice: DarianVoiceChoice?
    /// What comes of it is seen, so nothing is said while it is done.
    var isQuiet = false
    /// A live model tells what Benson has to say.
    var tells = false

    func text(isMuted: Bool, doing: String) -> String {
        if phase == .connecting { return "Connecting\u{2026}" }
        if isMuted { return "Live, muted" }
        if isWorking, !doing.isEmpty { return doing }
        return phase == .speaking ? "Live, talking" : "Live, listening"
    }
}

/// "Live mode" and "live mode off". While Live is on it hears everything else itself.
enum LiveOrders {
    private static let small: Set<String> = [
        "hey", "ok", "okay", "so", "now", "please", "can", "could", "you", "let's", "lets", "let", "us", "me", "want", "to", "i", "i'd", "like", "the", "a", "in", "into", "on", "mode", "benson", "thanks"
    ]
    private static let begins: Set<String> = ["go", "start", "turn", "switch", "begin", "enter", "live", "talk"]
    private static let ends: Set<String> = ["off", "stop", "end", "exit", "leave", "quit", "close", "turn", "switch", "live"]

    static func starts(_ said: String, wakeWord: String) -> Bool { isOnly(said, begins, wakeWord) }
    static func ends(_ said: String, wakeWord: String) -> Bool {
        let words = words(said, wakeWord)
        return isOnly(said, ends, wakeWord) && words.contains { ["off", "stop", "end", "exit", "leave", "quit", "close"].contains($0) }
    }

    /// Nothing is left over: "is the live show on" is something else.
    private static func isOnly(_ said: String, _ order: Set<String>, _ wakeWord: String) -> Bool {
        let words = words(said, wakeWord)
        return (1...8).contains(words.count) && words.contains("live") && words.allSatisfy { small.contains($0) || order.contains($0) }
    }

    private static func words(_ said: String, _ wakeWord: String) -> [String] {
        let after = WakeAndSTTManager.stripLeadingWakeWord(in: said, wakeWord: wakeWord) ?? said
        return DesktopCommand.split(after.replacingOccurrences(of: "\u{2019}", with: "'"))
    }
}
