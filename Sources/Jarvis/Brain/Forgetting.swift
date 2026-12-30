import Foundation

/// "Get rid of that shortcut", "forget where I work": what Benson keeps for the user goes when they ask, in any words. The
/// model says what is meant (`forget`), and the user reads what went. Mini apps and planned things have commands of their own.
@MainActor
struct Forgetting {
    enum Kind: String, CaseIterable, Sendable { case skill, shortcut, memory }

    struct Outcome: Equatable, Sendable {
        let text: String
        /// Whether there is such a thing. If not, `text` says what there is.
        var isFound = true
    }

    var skills = SkillAssistant.shared
    var shortcuts = JarvisShortcutStore.shared
    var memory = JarvisMemoryStore.shared
    var confirm: @MainActor (SafetyRisk) async -> Bool = { await SafetyGate.shared.requestVerbalConfirmation(for: $0) }

    /// "Add to your memory that I park on level 3": the other way round, also in any words (`remember`). What is kept goes along
    /// with every later request, so words that a page may have put there are shown to the user first.
    func remember(_ fact: String, said: [String], mayBeFromAPage: Bool) async -> Outcome {
        let text = fact.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return Outcome(text: "not saved: `text` is what to remember", isFound: false) }
        guard memory.isOn() else {
            return Outcome(text: "Not saved: memory is off. The user can turn it on in Settings, under General.", isFound: false)
        }
        let own = Set(said.flatMap { SkillText.words($0) })
        if mayBeFromAPage, !SkillText.words(text).allSatisfy(own.contains) {
            let isAgreed = await confirm(SafetyRisk(
                reason: "I will use this in everything you ask later.", summary: "Remember this", preview: text, ignoresGlobalToggle: true
            ))
            guard isAgreed else { return Outcome(text: "Nothing was saved.") }
        }
        guard let kept = memory.appendBullet(text) else { return Outcome(text: "Nothing was saved.", isFound: false) }
        return Outcome(text: "Remembered: \(kept.hasPrefix("- ") ? String(kept.dropFirst(2)) : kept)")
    }

    /// What Benson noticed without being asked (`remember` with `kind: "noticed"`). It never asks and never fails the task: a fact
    /// is kept only when it is short, lasting and plainly in the user's own words, and the bar shows it with a way to take it back.
    func notice(_ fact: String, said: [String], mayBeFromAPage: Bool) -> Outcome {
        func no(_ why: String) -> Outcome { Outcome(text: "not saved: \(why)", isFound: false) }
        let text = fact.split(whereSeparator: \.isWhitespace).joined(separator: " ")
        guard memory.isOn(), memory.learnsFacts() else { return no("remembering things by itself is off. Only do it when the user asks") }
        guard !text.isEmpty, text.count <= 160 else { return no("one short fact") }
        guard !PrivacyRedactor.containsSecret(text), !SafetyGate.holdsPrivateDetails(text, said: "") else { return no("that is private") }
        guard Self.isOwn(text, said: said, everyWord: mayBeFromAPage) else { return no("only what the user said themselves") }
        let words = SkillText.words(text), all = memory.facts()
        guard !all.contains(where: { SkillText.words($0) == words }) else { return no("you know that already") }
        guard all.count < JarvisMemoryStore.most else { return no("the memory is full") }
        guard let kept = memory.appendBullet(text) else { return no("nothing to keep") }
        return Outcome(text: kept.hasPrefix("- ") ? String(kept.dropFirst(2)) : kept)
    }

    /// Whether these are the user's own words: most of the ones that carry something, and every name and number.
    static func isOwn(_ text: String, said: [String], everyWord: Bool) -> Bool {
        let own = Set(said.flatMap { SkillText.words($0) })
        func isSaid(_ word: String) -> Bool {
            if own.contains(word) { return true }
            // "Works" is "work".
            guard word.count >= 4, !word.contains(where: \.isNumber) else { return false }
            let stem = word.dropLast(word.count > 5 ? 2 : 1)
            return own.contains { $0.count >= 4 && ($0.hasPrefix(stem) || word.hasPrefix($0)) }
        }
        let carrying = SkillText.words(text).filter { ($0.count >= 4 || $0.contains(where: \.isNumber)) && $0 != "user" }
        let names = text.split(separator: " ").dropFirst().filter { $0.first?.isUppercase == true || $0.contains(where: \.isNumber) }.flatMap { SkillText.words(String($0)) }
        guard !carrying.isEmpty, names.allSatisfy({ $0 == "i" || isSaid($0) }) else { return false }
        let theirs = carrying.count(where: isSaid)
        return everyWord ? theirs == carrying.count : theirs * 3 >= carrying.count * 2
    }

    /// `target` is a name, for a memory some of its words, or "all". One that the user asked for goes at once: `text` holds all
    /// that is needed to have it again. Everything at once is asked about, and so is what a page may have asked for.
    func run(_ kind: Kind, target: String, said: [String], mayBeFromAPage: Bool) async -> Outcome {
        let name = target.trimmingCharacters(in: .whitespacesAndNewlines), all = name.lowercased() == "all"
        func isAgreed(_ count: Int, _ things: String, _ preview: String) async -> Bool {
            guard all || (mayBeFromAPage && !SkillMaker.isNamed(name, in: said)) else { return true }
            return await confirm(SafetyRisk(
                reason: "This can't be undone.", summary: count == 1 ? "Delete this \(things)" : "Delete all \(count) \(things)", preview: preview,
                ignoresGlobalToggle: true
            ))
        }
        switch kind {
        case .skill:
            return await skills.delete(named: name, all: all, said: said)

        case .shortcut:
            let kept = shortcuts.allShortcuts(), names = kept.map { "\u{201C}\($0.trigger)\u{201D}" }.joined(separator: ", ")
            guard !kept.isEmpty else { return Outcome(text: "There are no voice shortcuts.", isFound: false) }
            guard let one = all ? kept.first : shortcuts.lookup(command: name) else {
                return Outcome(text: "No voice shortcut has that name. There are: \(names).", isFound: false)
            }
            let what = all ? names : "\u{201C}\(one.trigger)\u{201D}: \(one.action)"
            guard await isAgreed(all ? kept.count : 1, all && kept.count > 1 ? "voice shortcuts" : "voice shortcut", what) else {
                return Outcome(text: "Nothing was deleted.")
            }
            if all { shortcuts.clear() } else { shortcuts.delete(trigger: one.trigger) }
            return Outcome(text: "Deleted: \(what)")

        case .memory:
            let kept = memory.facts(), meant = all ? kept : memory.facts(about: name)
            guard !kept.isEmpty else { return Outcome(text: "Nothing is remembered.", isFound: false) }
            guard let first = meant.first, all || meant.count == 1 else {
                return Outcome(text: meant.isEmpty ? "Nothing that is remembered has these words." : "Which of these? \(meant.joined(separator: " / "))", isFound: false)
            }
            guard await isAgreed(all ? kept.count : 1, all && kept.count > 1 ? "things I remember" : "memory", all ? kept.joined(separator: ", ") : first) else {
                return Outcome(text: "Nothing was forgotten.")
            }
            if all { memory.clear() } else { memory.remove(first) }
            return Outcome(text: all ? "Forgot everything I remembered." : "Forgot: \(first)")
        }
    }
}
