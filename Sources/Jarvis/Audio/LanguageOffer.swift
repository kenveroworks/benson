import Foundation

/// Asks once whether Benson should learn the Mac's own language, when neither the voice pack nor Apple's speech recognition
/// knows it. Nobody else is ever asked, and it goes by the Mac's language, never by a guess from what was said.
enum LanguageOffer {
    /// After the start, so that it is not the first thing the user sees. In seconds.
    static let after = 20.0
    /// The card goes by itself after this. It is not shown again: the language stays in Settings.
    static let shows = 120.0

    static func question(_ language: String) -> String { "Want me to understand \(language)?" }
    static func detail(_ language: String) -> String {
        "Your Mac is set to \(language), and I don\u{2019}t know it yet. It\u{2019}s about 35 MB, once, and your voice stays on this Mac. You can change it in Settings, under Voice."
    }
    static let yes = "Yes, add it", no = "No thanks"
    static func added(_ language: String) -> String { "I understand \(language) now. Just talk to me." }
    static func failed(_ language: String) -> String { "I couldn\u{2019}t download \(language). You can try again in Settings, under Voice." }

    /// The language to ask about. Nil when it is understood already, was picked, or cannot be added.
    static func language(for plan: SpeechLanguagePlan, from all: SpokenLanguages?) -> SpokenLanguages.Language? {
        guard plan.picked == nil, plan.appleCommandLocale == nil, !SpeechLanguagePlan.parakeetUltraLanguages.contains(plan.languageCode) else { return nil }
        return all?.language(closestTo: plan.language)
    }
}

extension SpokenLanguages {
    /// Codes that systems use for a language that has another one here.
    private static let otherCodes = ["no": "no-Bokm\u{E5}l", "nb": "no-Bokm\u{E5}l", "nn": "no-Nynorsk", "iw": "he", "in": "id", "ku": "ku-Kurmanji", "ckb": "ku-Sorani"]

    /// For a language as the system writes it: "bn-IN" is "bn", "zh-Hant-HK" and "zh-TW" are "zh-Hant".
    func language(closestTo identifier: String) -> Language? {
        let parts = identifier.lowercased().split { $0 == "-" || $0 == "_" }.map(String.init)
        guard let code = parts.first else { return nil }
        func has(_ marks: String...) -> Bool { marks.contains { parts.dropFirst().contains($0) } }
        switch code {
        case "zh": return language(has("hant", "tw", "hk", "mo") ? "zh-Hant" : "zh-Hans")
        case "uz": return language(has("cyrl") ? "uz-Cyrl" : "uz-Latn")
        case "sr": return language(has("latn") ? "sr-Latn" : "sr")
        default: return language(Self.otherCodes[code] ?? code)
        }
    }
}

extension SpokenLanguage {
    private static let askedKey = "jarvis.askedAboutLanguage"

    /// Shows the card when it is due, and that is once.
    func offerOnce() {
        guard Self.isOffered, let language = LanguageOffer.language(for: .current, from: SpokenLanguages.all),
              UserDefaults.standard.string(forKey: Self.askedKey) != language.code else { return }
        Task {
            let state = AppState.shared
            repeat { try? await Task.sleep(for: .seconds(LanguageOffer.after)) } while !state.hasCompletedOnboarding || state.noteCard != nil || state.offersNotes || !state.isWakeListeningEnabled
            guard picked == nil else { return }
            UserDefaults.standard.set(language.code, forKey: Self.askedKey)
            state.offeredLanguage = language
            try? await Task.sleep(for: .seconds(LanguageOffer.shows))
            state.offeredLanguage = nil
        }
    }

    func answerOffer(_ isYes: Bool) {
        let state = AppState.shared
        guard let language = state.offeredLanguage else { return }
        state.offeredLanguage = nil
        guard isYes else { return }
        pick(language.code)
        Task {
            while picked == language, case .downloading = self.state { try? await Task.sleep(for: .milliseconds(300)) }
            guard picked == language else { return }
            state.showReply(self.state == .failed ? LanguageOffer.failed(language.name) : LanguageOffer.added(language.name), autoHideAfter: 8, speak: false)
        }
    }
}
