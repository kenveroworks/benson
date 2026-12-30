import AppKit

/// Names that Benson should get right: the ones the user has added in Settings, and the ones it has misheard before.
/// It learns one when the user types it right behind a spoken command, or spells it. Everything stays on this Mac.
@MainActor final class OwnWords: ObservableObject {
    struct Word: Codable, Equatable, Identifiable {
        var word: String
        /// What was heard instead of it.
        var heard: [String] = []
        var id: String { word }
    }

    static let shared = OwnWords(defaults: NSClassFromString("XCTestCase") == nil ? .standard : UserDefaults(suiteName: "benson-test-words") ?? .standard)
    static let key = "jarvis.ownWords"
    static let most = 200
    /// A correction comes soon after what was misheard.
    static let correctionSeconds = 120.0

    @Published private(set) var words: [Word]
    private let defaults: UserDefaults
    private var lastHeard: (text: String, at: Double)?

    init(defaults: UserDefaults) {
        self.defaults = defaults
        words = defaults.data(forKey: Self.key).flatMap { try? JSONDecoder().decode([Word].self, from: $0) } ?? []
    }

    var names: [String] { words.map(\.word) }

    func add(_ raw: String, heard: String? = nil) {
        let word = String(raw.trimmingCharacters(in: .whitespacesAndNewlines).prefix(60))
        guard word.contains(where: \.isLetter) else { return }
        var list = words, entry = Word(word: word)
        if let i = list.firstIndex(where: { $0.word.caseInsensitiveCompare(word) == .orderedSame }) {
            entry.heard = list.remove(at: i).heard
        }
        if let heard {
            // One thing that is heard means one word: the newest.
            for i in list.indices { list[i].heard.removeAll { $0 == heard } }
            entry.heard = Array((entry.heard.filter { $0 != heard } + [heard]).suffix(8))
        }
        list.append(entry)
        save(Array(list.suffix(Self.most)))
    }

    func remove(_ word: String) { save(words.filter { $0.word != word }) }

    private func save(_ list: [Word]) {
        words = list
        defaults.set(try? JSONEncoder().encode(list), forKey: Self.key)
    }

    // MARK: - Using them

    /// The words that were heard, with the user's names in them put right. `exactly`: only what was corrected before.
    func corrected(_ text: String, exactly: Bool = false) -> String {
        guard !words.isEmpty else { return text }
        let known = Self.replacing(words, in: text)
        return exactly ? known : ScreenEntitySnapper.snap(known, entities: names, keepsWords: true).text
    }

    nonisolated static func replacing(_ words: [Word], in text: String) -> String {
        var tokens = text.split(whereSeparator: \.isWhitespace).map(Token.init)
        let forms = words.flatMap { word in word.heard.map { ($0.split(separator: " ").map(String.init), word.word) } }.sorted { $0.0.count > $1.0.count }
        var i = 0, didChange = false
        while i < tokens.count {
            if let (form, word) = forms.first(where: { form, _ in
                i + form.count <= tokens.count && zip(form, tokens[i...]).allSatisfy { $0 == $1.low }
                    && tokens[i..<(i + form.count - 1)].allSatisfy(\.trail.isEmpty)
            }), !form.isEmpty {
                let last = tokens[i + form.count - 1]
                tokens.replaceSubrange(i..<(i + form.count), with: [Token(lead: tokens[i].lead, core: word, trail: last.trail)])
                didChange = true
            }
            i += 1
        }
        return didChange ? tokens.map(\.text).joined(separator: " ") : text
    }

    // MARK: - Learning them

    /// A spoken command. One in which a name is spelled puts the one before it right.
    func heard(_ text: String, now: Double = ProcessInfo.processInfo.systemUptime) {
        if let last = recent(now), let name = Self.spelled(in: text) { learn(name, from: last, isSpelled: true) }
        lastHeard = (text, now)
    }

    /// Typed into the bar. Names in it that sound like something in the spoken command before it are what was said there.
    func typed(_ text: String, now: Double = ProcessInfo.processInfo.systemUptime) {
        guard let last = recent(now) else { return }
        let said = Set(last.split(whereSeparator: \.isWhitespace).map { Token($0).low })
        for token in text.split(whereSeparator: \.isWhitespace).map(Token.init)
        where token.low.count >= 4 && token.low.allSatisfy(\.isLetter) && !said.contains(token.low) && Self.isName(token) {
            learn(token.core, from: last, isSpelled: false)
        }
    }

    /// No everyday word. A name that the user has taught the Mac's own dictionary is still one.
    private static func isName(_ token: Token) -> Bool {
        !EnglishWords.contains(token.low) || [token.core, token.low].contains { NSSpellChecker.shared.hasLearnedWord($0) }
    }

    private func recent(_ now: Double) -> String? {
        lastHeard.flatMap { now - $0.at <= Self.correctionSeconds ? $0.text : nil }
    }

    private func learn(_ name: String, from said: String, isSpelled: Bool) {
        guard let wrong = Self.misheard(name, in: said, isSpelled: isSpelled) else { return }
        // A single everyday word that was heard for it stays that word everywhere else.
        let isOrdinary = !wrong.contains(" ") && EnglishWords.contains(wrong)
        add(name, heard: isOrdinary ? nil : wrong)
        AppState.shared.appendLog("Learned a name: \"\(name)\", heard as \"\(wrong)\"")
    }

    /// "It's K E N V E R O", "K-E-N-V-E-R-O": what the single letters make, or nil.
    nonisolated static func spelled(in text: String) -> String? {
        var best = "", run = ""
        for part in text.split(whereSeparator: { $0.isWhitespace || "-.,".contains($0) }) {
            let core = part.filter(\.isLetter)
            run = core.count == 1 ? run + core : ""
            if run.count > best.count { best = run }
        }
        return best.count >= 4 ? best.prefix(1).uppercased() + best.dropFirst().lowercased() : nil
    }

    /// The one to three words in `said` that sound like `name`, or nil.
    nonisolated static func misheard(_ name: String, in said: String, isSpelled: Bool) -> String? {
        let low = name.lowercased().filter(\.isLetter), sound = ScreenEntitySnapper.phoneticKey(low)
        guard low.count >= 3, let first = sound.first else { return nil }
        let tokens = said.split(whereSeparator: \.isWhitespace).map(Token.init)
        var best: (words: String, far: Double)?
        for start in tokens.indices {
            for end in start..<min(start + 3, tokens.count) {
                let span = tokens[start...end], words = span.map(\.low)
                // "Can vero" may be a name, "stop" and "send it" never are.
                guard words.allSatisfy({ !$0.isEmpty }), span.dropLast().allSatisfy(\.trail.isEmpty),
                      !words.allSatisfy(ScreenEntitySnapper.isCommandWord) else { continue }
                let hasCommandWord = ScreenEntitySnapper.isCommandWord(words[0]) || ScreenEntitySnapper.isCommandWord(words[words.count - 1])
                let joined = words.joined().filter(\.isLetter)
                guard joined != low, joined.count >= 3 else { continue }
                let heard = ScreenEntitySnapper.phoneticKey(joined)
                guard heard.first == first else { continue }
                let far = Double(ScreenEntitySnapper.distance(joined, low)) / Double(max(joined.count, low.count))
                let sounds = ScreenEntitySnapper.distance(heard, sound)
                // Somebody who spells a name says that it was wrong, so it may be further away.
                guard !hasCommandWord || (sounds == 0 && far <= 0.34) else { continue }
                guard isSpelled ? far <= 0.6 && sounds <= 2 : (sounds == 0 && far <= 0.5) || (sounds <= 1 && far <= 0.34) else { continue }
                if best.map({ far < $0.far }) ?? true { best = (words.joined(separator: " "), far) }
            }
        }
        return best?.words
    }

    private struct Token {
        var lead: String, core: String, trail: String
        var low: String { core.lowercased() }
        var text: String { lead + core + trail }

        init(lead: String, core: String, trail: String) { (self.lead, self.core, self.trail) = (lead, core, trail) }
        init(_ raw: Substring) {
            func isInside(_ c: Character) -> Bool { c.isLetter || c.isNumber }
            guard let from = raw.firstIndex(where: isInside), let to = raw.lastIndex(where: isInside) else {
                self.init(lead: String(raw), core: "", trail: "")
                return
            }
            self.init(lead: String(raw[..<from]), core: String(raw[from...to]), trail: String(raw[raw.index(after: to)...]))
        }
    }
}
