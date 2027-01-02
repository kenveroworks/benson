import Foundation

/// Answers everything the user says about their skills: making, running, listing, renaming and deleting them.
///
/// It only ever sees the user's own words. Text from a page, a message or a file never gets here.
@MainActor
public final class SkillAssistant {
    public static let shared = SkillAssistant()

    let store: SkillStore
    private let recorder: SkillRecorder
    /// Replaced in tests.
    public var now: @MainActor () -> Date = { Date() }
    public var confirm: @MainActor (SafetyRisk) async -> Bool = { await SafetyGate.shared.requestVerbalConfirmation(for: $0) }
    public var shortcutTriggers: @MainActor () -> [String] = { JarvisShortcutStore.shared.allShortcuts().map(\.trigger) }
    public var isInstalledApp: (String) -> Bool = SkillNamePolicy.isInstalledApp

    /// Benson asked for a name and waits a short while for it.
    enum Question {
        case save(SkillRecorder.Selection)
        case rename(String)
        /// Whether to do the skill that was just learned once.
        case tryOut(String)
    }
    var question: (about: Question, until: Date)?
    public static let answerSeconds: TimeInterval = 45

    /// The skill that was last saved, run or changed, for "rename it" and "delete that skill".
    private var lastSkill: String?

    /// The user is describing a skill, until this moment. "You open X" is then no order to open it.
    var talkUntil: Date?
    public static let talkSeconds: TimeInterval = 90
    /// The name the user gave for the skill they are about to describe.
    private var wantedName: String?
    /// What the user has just shown, until a skill has come of it.
    var lesson: Lesson?
    /// Benson's last words asked about that skill, so the next words are the answer.
    private var hasAsked = false
    /// The words being worked on are that answer.
    private var isAnswer = false
    /// Skills made or changed by describing them, and when: these change again without a question.
    private var described: [UUID: Date] = [:]
    private static let describedSeconds: TimeInterval = 900

    public init(store: SkillStore = .shared, recorder: SkillRecorder = .shared) {
        self.store = store
        self.recorder = recorder
    }

    /// Whether Benson has just asked for a name, so the next words are the answer.
    public var isWaitingForName: Bool { question.map { now() < $0.until } ?? false }

    /// Whether these words are about skills. Changes nothing.
    public func isAboutSkills(_ raw: String, wakeWord: String = "benson") -> Bool {
        isWaitingForName || SkillLanguage.parse(raw, names: store.allSkills().map(\.name), wakeWord: wakeWord) != nil
            || store.autoMatch(command: raw) != nil
    }

    /// Benson's reply, or nil when the words are an ordinary command. An empty reply means there is nothing to say.
    public func handle(
        _ raw: String,
        fromOpenSession: Bool = false,
        wakeWord: String = "benson",
        run: @MainActor (BensonSkill) async -> String
    ) async -> String? {
        guard store.isOn() else {
            question = nil
            // A saved name is an ordinary command now; only words that are plainly about skills get an answer.
            guard SkillLanguage.saysSkill(raw),
                  SkillLanguage.parse(raw, names: store.allSkills().map(\.name), wakeWord: wakeWord) != nil else { return nil }
            return Self.off
        }
        let answers = isTalking && hasAsked
        hasAsked = false
        isAnswer = false
        let skills = store.allSkills()
        let intent = SkillLanguage.parse(raw, names: skills.map(\.name), wakeWord: wakeWord)

        if let asked = question {
            question = nil
            if intent == nil, now() < asked.until {
                if case .tryOut(let made) = asked.about {
                    if let reply = await tryAnswer(raw, made, run: run) { return reply }
                } else if let reply = await answer(raw, to: asked.about, wakeWord: wakeWord) {
                    return reply
                }
            }
        }

        guard let intent else {
            if answers {
                if Self.isNo(raw) {
                    stopTalking()
                    return "OK, no new skill."
                }
                if let scope = SkillLanguage.workPointedAt(raw, wakeWord: wakeWord) { return await save(wantedName, scope, wakeWord: wakeWord) }
                isAnswer = true
                return nil
            }
            // Automatic use, only for skills the user turned it on for.
            guard let skill = store.autoMatch(command: raw) else { return nil }
            return await start(skill, run: run)
        }

        switch intent {
        case .run(let name):
            guard let skill = store.lookupByName(name) else { return nil }
            let words = SkillText.words(raw)
            let bare = words.count <= SkillText.words(name).count + 1
            // An older skill named like a command never takes that command over: it needs "run" or "skill".
            if bare, SkillNamePolicy.isOrdinaryCommand(name, wakeWord: wakeWord, isInstalledApp: isInstalledApp) { return nil }
            // One stray word in open conversation is not a request.
            if fromOpenSession, words.count == 1 { return nil }
            return await start(skill, run: run)
        case .unknown(let name):
            let names = skills.map(\.name)
            return "You have no skill called \(quoted(name))." + (names.isEmpty ? " " + Self.howTo : " You have \(Self.listed(names)).")
        case .which:
            return skills.isEmpty ? "You have no skills yet. " + Self.howTo : "Which one? You have \(Self.listed(skills.map(\.name)))."
        case .list:
            guard !skills.isEmpty else { return "You have no skills yet. " + Self.howTo }
            return (skills.count == 1 ? "You have one skill: " : "Your skills: ") + Self.listed(skills.map(\.name)) + "."
        case .describe(let name):
            guard let skill = store.lookupByName(name) else { return nil }
            lastSkill = skill.name
            return "\(quoted(skill.name)): \(SkillText.summary(skill.steps, max: 8))."
        case .help: return Self.howTo
        // What it should do is in the user's own words: the model turns them into steps (`saveDescribed`).
        case .doItFirst: return nil
        case .edit(let name):
            lastSkill = name
            return nil

        case .save(let name, let scope):
            // "Save that" is then what the user described. Had Benson done anything since, they would not be talking about it any more.
            if isTalking, !answers { return nil }
            return await save(name ?? wantedName, scope, wakeWord: wakeWord)
        case .start(let name):
            // Something was described already: the model knows what this one is about.
            if isTalking, !answers { return nil }
            return begin(name ?? wantedName, wakeWord: wakeWord)
        case .add(let name):
            if isTalking { return nil }
            return add(to: name)
        case .rename(let old, let new): return await rename(old, to: new, wakeWord: wakeWord)
        case .delete(let name, let sure): return await delete(name, sure: sure)
        case .deleteAll: return await deleteAll(skills)
        case .automatic(let name, let enabled):
            guard let name = name ?? lastSkill, store.setUseAutomatically(name: name, enabled: enabled) != nil else {
                return skills.isEmpty ? "You have no skills yet. " + Self.howTo : "Which skill? You have \(Self.listed(skills.map(\.name)))."
            }
            lastSkill = name
            return enabled
                ? "\(quoted(name)) can now start when what you say is close to its name."
                : "\(quoted(name)) now runs only when you ask for it by name."
        }
    }

    static let off = "Skills are off. You can turn them on in Settings, under Skills."
    static let howTo = "Say \u{201C}watch me do this\u{201D} and show me, or tell me its name and what it should do. After that, just say its name."

    func quoted(_ name: String) -> String { "\u{201C}\(SkillText.short(name, 40))\u{201D}" }

    private static func listed(_ names: [String], max: Int = 10) -> String {
        let shown = names.prefix(max).map { "\u{201C}\(SkillText.short($0, 40))\u{201D}" }
        let more = names.count - shown.count
        guard shown.count > 1 || more > 0 else { return shown.first ?? "" }
        return more > 0
            ? shown.joined(separator: ", ") + " and \(more) more"
            : shown.dropLast().joined(separator: ", ") + " and " + shown.last!
    }

    func start(_ skill: BensonSkill, run: @MainActor (BensonSkill) async -> String) async -> String {
        lastSkill = skill.name
        stopTalking()
        return await run(skill)
    }

    // MARK: - Names

    func ask(_ about: Question, _ text: String) -> String {
        question = (about, now().addingTimeInterval(Self.answerSeconds))
        return text
    }

    static func isNo(_ raw: String) -> Bool {
        let said = SkillText.words(raw).joined(separator: " ")
        let polite: Set<String> = ["no", "nope", "nah", "not", "now", "thanks", "thank", "you", "please", "don't", "dont", "it", "it's", "i'm", "im", "fine", "good", "okay", "ok"]
        return !said.isEmpty && (VoiceLexicon.active.denyWords.contains(said)
            || ["never mind", "nevermind", "forget it", "cancel", "stop", "no", "nothing"].contains(said)
            || ["no ", "nope ", "nah ", "not now", "don't ", "dont "].contains { said.hasPrefix($0) } && said.split(separator: " ").allSatisfy { polite.contains(String($0)) })
    }

    /// The task that just ended was done a few times now, so Benson asks once whether it should be a skill. The next words are
    /// its name, or no. Nil when there is nothing to ask; the habit is noted in any case.
    /// `canAsk`: nothing else is being said to the user.
    func suggestion(canAsk: Bool, habits: SkillHabits = .shared) -> String? {
        guard store.isOn(), habits.isOn(), let last = recorder.entries.last, last.completed, last.skillName == nil,
              let selection = recorder.selection(.last(1)), habits.note(selection.steps),
              canAsk, question == nil, !isTalking, !store.isFull else { return nil }
        habits.settle(selection.steps)
        return ask(.save(selection), "You\u{2019}ve done this \(SkillHabits.times) times now. Want it as a skill? Give it a name, or say no.")
    }

    static func isYes(_ raw: String) -> Bool {
        let said = SkillText.words(raw)
        return !said.isEmpty && said.count <= 4 && said.allSatisfy {
            ["yes", "yeah", "yep", "yup", "sure", "ok", "okay", "please", "do", "it", "that", "save", "sounds", "good", "great"].contains($0)
        } || isYesInWords(said)
    }

    private func answer(_ raw: String, to about: Question, wakeWord: String) async -> String? {
        if Self.isNo(raw) {
            if case .save = about { return "OK, not saved." }
            return "OK, the name stays."
        }
        if case .save = about, Self.isYes(raw) { return ask(about, "What should I call it?") }
        guard let name = SkillLanguage.nameAnswer(raw, wakeWord: wakeWord) else { return nil }
        // "Open Slack" is the next command, not a name.
        if SkillNamePolicy.problem(with: name, wakeWord: wakeWord, shortcutTriggers: shortcutTriggers(), isInstalledApp: isInstalledApp) != nil { return nil }
        switch about {
        case .save(let selection): return await save(selection, as: name, wakeWord: wakeWord)
        case .rename(let old): return await rename(old, to: name, wakeWord: wakeWord)
        case .tryOut: return nil
        }
    }

    // MARK: - Describing

    /// Asks what a new skill should do. The answer is the start of its description.
    private func begin(_ name: String?, wakeWord: String) -> String {
        talkUntil = now().addingTimeInterval(Self.talkSeconds)
        hasAsked = true
        wantedName = nil
        guard let name else { return "What should I call it, and what should it do?" }
        if let old = store.lookupByName(name) {
            wantedName = old.name
            return "You already have \(quoted(old.name)). What should it do instead?"
        }
        if let problem = SkillNamePolicy.problem(with: name, wakeWord: wakeWord, shortcutTriggers: shortcutTriggers(), isInstalledApp: isInstalledApp) {
            return problem.message(for: name)
        }
        wantedName = name
        return "What should \(quoted(name)) do? Tell me the steps"
            + (recorder.selection(.recent) == nil ? "." : ", or say \u{201C}what we just did\u{201D}.")
    }

    /// Benson asked what a new skill should do and waits for the answer, or is reading it now. It is no side talk then,
    /// however little it sounds like a request ("Good morning.").
    public var isBeingAnswered: Bool { isTalking && (hasAsked || isAnswer) }

    /// People stop to think while they say what a skill should do, so a pause ends their turn later than usual.
    public static let pauseWhileDescribingMs = 1_500
    public func needsTime(_ partial: String, wakeWord: String = "benson") -> Bool {
        guard isDescribing(partial), !isBeingShown else { return false }
        switch SkillLanguage.parse(partial, names: store.allSkills().map(\.name), wakeWord: wakeWord) {
        case .start(nil), .doItFirst, .edit: return true
        case .some: return false
        case nil:
            return !Self.isNo(partial) && !ShortAnswerWindow.isShortAnswer(partial) && !SkillRecorder.isAboutBenson(partial)
                && SkillLanguage.workPointedAt(partial, wakeWord: wakeWord) == nil
        }
    }

    /// Benson watches the user do a task. What they say then is about that, and nothing is begun early.
    var isBeingShown = false

    /// Whether the user has just been talking about a skill.
    public var isTalking: Bool { talkUntil.map { now() < $0 } ?? false }

    /// These words are about making or changing a skill, or follow such words, so the model gets `SkillMaker.note`.
    public func isDescribing(_ raw: String) -> Bool { store.isOn() && (isBeingShown || isTalking || SkillLanguage.saysSkill(raw)) }

    /// What the model has to know when the user describes a skill. Changes nothing.
    public func note(for raw: String) -> String? {
        guard isDescribing(raw) else { return store.isOn() ? namedNote(raw) : nil }
        let lesson = lessonNote
        let note = SkillMaker.note(skills: store.allSkills(), name: isTalking ? wantedName : nil, namesOnly: lesson != nil)
        return lesson.map { "\(note)\n\($0)" } ?? note
    }

    /// The user's words are on their way to the model.
    public func heard(_ raw: String) {
        if isDescribing(raw) { talkUntil = now().addingTimeInterval(lesson == nil ? Self.talkSeconds : Self.lessonSeconds) }
    }

    /// While a skill is being described, what sounds like an instant command may be one of its steps. Only a few words
    /// for Benson itself ("new session", "stop listening") are still taken at once.
    public func leavesToModel(_ raw: String, wakeWord: String = "benson") -> Bool {
        guard isDescribing(raw) else { return false }
        let said = WakeAndSTTManager.stripLeadingWakeWord(in: raw, wakeWord: wakeWord) ?? raw
        return SkillText.words(said).count > 4 || !SkillRecorder.isAboutBenson(said)
    }

    /// The user went on to something else: Benson did a task, or the session ended.
    public func stopTalking() {
        talkUntil = nil
        lesson = nil
        wantedName = nil
        hasAsked = false
        isAnswer = false
    }

    public struct Made: Sendable, Equatable {
        /// What Benson says: what was saved, or a question about it. Nil when the model has to send it again.
        public var reply: String?
        /// For the model.
        public var detail: String
    }

    /// Saves what the user described. `said` are the user's own words of this session.
    public func saveDescribed(
        name rawName: String?, json: String?, said: [String], browser: String, wakeWord: String = "benson",
        appName: (String) -> String = { $0 }
    ) async -> Made {
        guard store.isOn() else { return Made(reply: Self.off, detail: "not saved: skills are off") }
        let given = (rawName ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let wanted = isTalking ? wantedName ?? "" : ""
        let name = given.isEmpty ? wanted : given
        let learned = isTalking ? lesson : nil
        let said = said + (learned?.words ?? [])
        let known = (store.lookupByName(name)?.steps ?? []) + (learned?.steps ?? [])
        switch SkillMaker.steps(fromJSON: json ?? "", keeping: known, said: said, browser: browser, appName: appName) {
        case .failure(let problem): return Made(reply: nil, detail: problem.detail)
        case .success(let steps):
            let selection = SkillRecorder.Selection(steps: steps, commands: [], leftOut: nil, numbers: [])
            // The name comes from the user. One they never said may come from a page, so they see it first.
            // What Benson learned by watching they always see: they never put it in words themselves.
            if !name.isEmpty, learned != nil || !SkillMaker.isNamed(name, in: said + [wanted]) {
                guard await confirm(Self.newName(name, steps, isLearned: learned != nil)) else {
                    return learned == nil ? Made(reply: "OK, not saved.", detail: "not saved: the user said no")
                        : Made(reply: "OK, not saved. Tell me what to change, or say \u{201C}never mind\u{201D}.", detail: "not saved: the user wants something changed, and says what next")
                }
            }
            var reply = name.isEmpty ? ask(.save(selection), "What should I call it?") : await save(selection, as: name, wakeWord: wakeWord)
            let isSaved = question == nil && store.lookupByName(name)?.steps == steps
            if isSaved { wantedName = nil }
            if isSaved, learned != nil {
                lesson = nil
                // They have just read the steps on the card.
                reply = offerTry(store.lookupByName(name)?.name ?? name, "Saved \(quoted(store.lookupByName(name)?.name ?? name)).")
            }
            return Made(reply: reply, detail: isSaved ? "saved \"\(name)\" with \(steps.count) steps; none of them was run" : "not saved yet: \(reply)")
        }
    }

    // MARK: - Making

    private func save(_ name: String?, _ scope: SkillScope, wakeWord: String) async -> String {
        guard let selection = recorder.selection(scope) else {
            return "There is nothing to save yet. " + begin(name, wakeWord: wakeWord)
        }
        let canRepeat = selection.steps.contains { $0.op != "look" && $0.op != "secret" }
        guard canRepeat else {
            let why = selection.steps.first?.note ?? "nothing in it stays the same"
            return "I can't make a skill from that: \(why)."
        }
        // It is what was done, not something the user will describe.
        stopTalking()
        guard let name else { return ask(.save(selection), "What should I call it?") }
        return await save(selection, as: name, wakeWord: wakeWord)
    }

    private func save(_ selection: SkillRecorder.Selection, as name: String, wakeWord: String) async -> String {
        // Nothing was done for a skill that was described.
        let isDescribed = selection.numbers.isEmpty
        if let problem = SkillNamePolicy.problem(with: name, wakeWord: wakeWord, shortcutTriggers: shortcutTriggers(), isInstalledApp: isInstalledApp),
           store.lookupByName(name) == nil {
            return ask(.save(selection), problem.message(for: name))
        }
        let old = store.lookupByName(name)
        if isDescribed, let old, let at = described[old.id], now().timeIntervalSince(at) < Self.describedSeconds {
            // The user is still telling Benson what it should be.
        } else if let old {
            let approved = await confirm(SafetyRisk(
                reason: "You already have this skill. The new steps take the place of the old ones.",
                summary: "Replace the skill \"\(SkillText.short(old.name, 40))\"",
                preview: "New: \(SkillText.summary(selection.steps, max: 6))",
                ignoresGlobalToggle: true
            ))
            guard approved else { return "Kept \(quoted(old.name)) as it was." }
        } else if store.isFull {
            return "You have \(SkillStore.maxSkills) skills, the most I can keep. Delete one first."
        }
        guard let skill = store.saveSkill(name: name, steps: selection.steps, commands: selection.commands, replaceExisting: old != nil) else {
            return "I couldn't save \(quoted(name))."
        }
        lastSkill = skill.name
        if isDescribed {
            described[skill.id] = now()
            return "\(old == nil ? "Saved \(quoted(skill.name))" : "\(quoted(skill.name)) is now"): \(SkillText.summary(skill.steps, max: 8))."
                + Self.warnings(skill.steps) + (old == nil ? " Say \(quoted(skill.name)) to run it." : "")
        }
        recorder.markSaved(selection)
        var reply = "Saved \(quoted(skill.name)): \(SkillText.summary(skill.steps))."
        reply += Self.warnings(skill.steps)
        if let left = selection.leftOut { reply += " Not in it, because it didn't finish: \(quoted(left))." }
        return reply
    }

    /// What a replay can't do by itself, said when the skill is saved.
    static func warnings(_ steps: [SemanticStep]) -> String {
        var out = ""
        // A step the user put in words is looked at by its nature: nothing to warn about.
        let looks = steps.enumerated().filter { $0.element.op == "look" && $0.element.note != nil }
        if let first = looks.first {
            let why = first.element.note ?? "it has no fixed target"
            out += looks.count == 1
                ? " I can't repeat step \(first.offset + 1) exactly, because \(why), so I'll look at the screen for that one."
                : " I can't repeat \(looks.count) of the steps exactly, so I'll look at the screen for those."
        }
        if steps.contains(where: { $0.op == "secret" }) { out += " I didn't keep the private text, so you type that part each time." }
        return out
    }

    private func add(to name: String) -> String {
        guard let skill = store.lookupByName(name) else { return "You have no skill called \(quoted(name))." }
        guard let selection = recorder.selection(.recent) else { return "There is nothing to add yet. Do the task first." }
        guard store.saveSkill(
            name: skill.name, steps: skill.steps + selection.steps, triggerPhrases: skill.triggerPhrases,
            commands: (skill.commands ?? []) + selection.commands, replaceExisting: true
        ) != nil else { return "I couldn't change \(quoted(skill.name))." }
        recorder.markSaved(selection)
        lastSkill = skill.name
        return "Added to \(quoted(skill.name)): \(SkillText.summary(selection.steps))." + Self.warnings(selection.steps)
    }

    // MARK: - Changing

    private func rename(_ old: String?, to new: String?, wakeWord: String) async -> String {
        guard let old = old ?? lastSkill, let skill = store.lookupByName(old) else {
            let names = store.allSkills().map(\.name)
            return names.isEmpty ? "You have no skills yet. " + Self.howTo : "Which skill? You have \(Self.listed(names))."
        }
        guard let new else { return ask(.rename(skill.name), "What should I call \(quoted(skill.name))?") }
        if SkillStore.normalizeName(new) != SkillStore.normalizeName(skill.name),
           let problem = SkillNamePolicy.problem(with: new, wakeWord: wakeWord, shortcutTriggers: shortcutTriggers(), isInstalledApp: isInstalledApp) {
            return ask(.rename(skill.name), problem.message(for: new))
        }
        switch store.renameSkill(from: skill.name, to: new) {
        case .renamed:
            lastSkill = new
            return "\(quoted(skill.name)) is now \(quoted(new))."
        case .nameTaken: return ask(.rename(skill.name), "You already have \(quoted(new)). What else should I call it?")
        case .notFound: return "I couldn't rename \(quoted(skill.name))."
        }
    }

    private func delete(_ name: String?, sure: Bool) async -> String {
        guard let name = name ?? lastSkill, let skill = store.lookupByName(name) else {
            let names = store.allSkills().map(\.name)
            return names.isEmpty ? "You have no skills to delete." : "Which skill? You have \(Self.listed(names))."
        }
        if !sure {
            let approved = await confirm(SafetyRisk(
                reason: "This can't be undone.", summary: "Delete the skill \"\(SkillText.short(skill.name, 40))\"",
                preview: SkillText.summary(skill.steps, max: 6), ignoresGlobalToggle: true
            ))
            guard approved else { return "Kept \(quoted(skill.name))." }
        }
        guard store.deleteSkill(name: skill.name) else { return "I couldn't delete \(quoted(skill.name))." }
        if lastSkill == skill.name { lastSkill = nil }
        return "Deleted \(quoted(skill.name))."
    }

    /// `forget` of the model. A skill that the user has not called by its name is asked about.
    func delete(named name: String, all: Bool, said: [String]) async -> Forgetting.Outcome {
        let skills = store.allSkills()
        if all { return .init(text: await deleteAll(skills), isFound: !skills.isEmpty) }
        return .init(text: await delete(name, sure: SkillMaker.isNamed(name, in: said)), isFound: store.lookupByName(name) != nil || store.allSkills().count < skills.count)
    }

    private func deleteAll(_ skills: [BensonSkill]) async -> String {
        guard !skills.isEmpty else { return "You have no skills to delete." }
        let approved = await confirm(SafetyRisk(
            reason: "This can't be undone.", summary: skills.count == 1 ? "Delete your only skill" : "Delete all \(skills.count) skills",
            preview: skills.map(\.name).joined(separator: ", "), ignoresGlobalToggle: true
        ))
        guard approved else { return "Kept your skills." }
        for skill in skills { store.deleteSkill(name: skill.name) }
        lastSkill = nil
        return "Deleted all your skills."
    }
}
