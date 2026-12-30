import Foundation

/// What an app wants answered before it closes or leaves something: "Leave site? Changes you made may not be saved."
struct AppQuestion: Equatable, Sendable {
    /// Its texts, one per line.
    var text: String
    /// The names of its buttons, in their order.
    var buttons: [String]

    struct Choice: Equatable, Sendable {
        var goes: String
        var stays: String
    }

    /// The button that goes on and the one that stays, when there is nothing else to choose. Whether to save as well is for the
    /// user to say.
    var choice: Choice? {
        let named = buttons.filter { !$0.isEmpty }, goes = named.filter(Self.goesOn)
        guard named.count == 2, goes.count == 1, let stays = named.first(where: { !Self.goesOn($0) }), DialogConsequencePolicy.leadsOut(stays) else { return nil }
        return Choice(goes: goes[0], stays: stays)
    }

    private static func goesOn(_ button: String) -> Bool { DialogConsequencePolicy.isUnclear(button) || DialogConsequencePolicy.losesWork(button) }

    /// A window that picks a file or prints has a way out too, and asks nothing.
    var isAsked: Bool { text.contains(where: Self.marks.contains) || DialogConsequencePolicy.announcement(in: text) != nil }

    private static let marks: Set<Character> = ["?", "？", "؟"]

    /// The question itself, and what else the app says about it.
    var parts: (question: String, more: String) {
        var lines = text.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        guard !lines.isEmpty else { return ("", "") }
        let question = lines.remove(at: lines.firstIndex { $0.contains(where: Self.marks.contains) } ?? 0)
        return (question, lines.joined(separator: "\n"))
    }

    /// "Do you want to keep this new document “Plan”? Delete, Cancel or Save?"
    var inWords: String {
        let named = buttons.filter { !$0.isEmpty }, last = named.last ?? ""
        let list = named.count > 1 ? named.dropLast().joined(separator: ", ") + " or " + last : last
        return [parts.question, list.isEmpty ? "" : list + "?"].filter { !$0.isEmpty }.joined(separator: " ")
    }

    /// Whether the user has to say yes first. Not when their command asked for exactly this ("close it without saving"), nor when
    /// the app only wants to hear once more what it was told ("Are you sure you want to quit?").
    /// - Parameter command: Empty when it was not their own.
    func needsYes(_ choice: Choice, command: String) -> Bool {
        let loses = DialogConsequencePolicy.losesWork(choice.goes)
        if loses, !DialogConsequencePolicy.commandLosesWork(command, button: choice.goes) { return true }
        if let announced = DialogConsequencePolicy.announcement(in: text) {
            return !DialogConsequencePolicy.commandAsksFor(announced, button: choice.goes, command: command)
        }
        return command.isEmpty || !loses && (!DialogConsequencePolicy.leaves(choice.goes) || !parts.more.isEmpty)
    }

    /// The same question on Benson's card, with the app's own words and buttons.
    func risk(_ choice: Choice) -> SafetyRisk {
        var risk = SafetyRisk(
            reason: DialogConsequencePolicy.announcement(in: text).map { "Agrees to a dialog that \($0.consequence)" } ?? "The app asks this before it goes on",
            summary: String(parts.question.prefix(200)), preview: String(parts.more.prefix(400)), canAlwaysAllow: false, control: choice.goes
        )
        risk.stays = choice.stays
        return risk
    }

    /// Steps that an app may ask something about before it does them: closing, quitting, loading a page again and going to another.
    /// - Parameter control: What was pressed.
    static func mayFollow(_ step: ActionStep, control: String? = nil) -> Bool {
        if step.shortcutByShortcut.contains(where: { mayFollow(keys: $0.pressedKeys) }) { return true }
        guard StepExpectation.pressesSomething(step.op) else { return false }
        // "File > Close Tab"
        return [control, step.target, step.label].compactMap { $0?.split(separator: ">").last }.contains { DialogConsequencePolicy.leaves(String($0)) }
    }

    static func mayFollow(keys: [String]) -> Bool {
        let pressed = Set(keys.map { $0.lowercased() }).subtracting(["shift"])
        guard pressed.count == 2, !pressed.isDisjoint(with: ["cmd", "command", "meta", "⌘"]) else { return false }
        return !pressed.isDisjoint(with: ["w", "q", "r", "[", "]"])
    }
}

/// Looks whether an app asks something before it closes or leaves what it should. It runs beside whatever comes next, so nothing
/// waits for it, and the next command ends it. Only when there is such a question does Benson come back.
@MainActor
final class QuestionLook {
    struct Means {
        /// What the app asks now.
        var question: @MainActor (pid_t) async -> AppQuestion?
        /// Presses that button of it. False when the app no longer asks this, or goes on asking.
        var press: @MainActor (String, AppQuestion, pid_t) async -> Bool
        /// Benson is at nothing else, and nobody is saying anything.
        var isFree: @MainActor () -> Bool
        /// When Benson last asked the user something. The question may have been this one already.
        var lastAsked: @MainActor () -> Date?
        /// Whether cards come at all: the user can switch them off.
        var asksOnCards: @MainActor () -> Bool
        /// Shows the card. True is a yes, and nil something else that the user wants instead.
        var ask: @MainActor (SafetyRisk) async -> Bool?
        /// The question was answered in the app itself, so its card goes.
        var dropCard: @MainActor () -> Void
        /// Says it in the bar, and the next words are the answer.
        var say: @MainActor (String) -> Void
        /// What came of it, for the log and for what the model remembers.
        var note: @MainActor (String) -> Void
        var now: @MainActor () -> Date = { Date() }
        var sleep: @MainActor (TimeInterval) async -> Void = { try? await Task.sleep(for: .seconds($0)) }
    }

    /// How long a question may take to come. A page is asked first whether it has one.
    static let seconds: TimeInterval = 3
    /// How long it waits for its turn after that, while a task goes on or the user is talking.
    static let patience: TimeInterval = 120

    private let means: Means
    private var task: Task<Void, Never>?

    init(_ means: Means) { self.means = means }

    /// - Parameter command: The words this is done for. Empty when they were not the user's own.
    func begin(in pid: pid_t, command: String) {
        task?.cancel()
        let began = means.now()
        task = Task { [weak self] in
            guard let self, let asked = await self.found(in: pid), self.means.lastAsked().map({ $0 < began }) ?? true else { return }
            await self.put(asked, of: pid, command: command)
        }
    }

    /// Something else comes first. What the app asks stays for the user to answer.
    func end() {
        task?.cancel()
        task = nil
    }

    /// The question, once it is Benson's turn to talk about it.
    private func found(in pid: pid_t) async -> AppQuestion? {
        let began = means.now()
        var asked = await means.question(pid)
        while asked == nil {
            guard !Task.isCancelled, means.now().timeIntervalSince(began) < Self.seconds else { return nil }
            await means.sleep(means.now().timeIntervalSince(began) < 1 ? 0.08 : 0.2)
            asked = await means.question(pid)
        }
        // A task that goes on may answer it, and what the user is saying may be about it.
        let seen = means.now()
        var hasWaited = false
        while !means.isFree() {
            guard !Task.isCancelled, means.now().timeIntervalSince(seen) < Self.patience else { return nil }
            await means.sleep(0.15)
            hasWaited = true
        }
        if hasWaited { asked = await means.question(pid) }
        return Task.isCancelled ? nil : asked
    }

    private func put(_ asked: AppQuestion, of pid: pid_t, command: String) async {
        guard let choice = asked.choice else { return means.say(asked.inWords) }
        guard asked.needsYes(choice, command: command) else { return await press(choice.goes, of: asked, in: pid, command: command, goesOn: true, said: nil) }
        guard means.asksOnCards() else { return means.say(asked.inWords) }
        let watch = Task { [means] in
            // An app that is slow to answer can seem to ask nothing for once.
            var missed = 0
            while missed < 2 {
                await means.sleep(0.25)
                missed = await means.question(pid) == asked ? 0 : missed + 1
                if Task.isCancelled { return false }
            }
            means.dropCard()
            return true
        }
        let answer = await means.ask(asked.risk(choice))
        watch.cancel()
        // They have stopped, want something else, or have answered it themselves.
        guard !Task.isCancelled, let isYes = answer, await !watch.value else { return }
        await press(isYes ? choice.goes : choice.stays, of: asked, in: pid, command: command, goesOn: isYes, said: isYes ? "yes" : "no")
    }

    private func press(_ button: String, of asked: AppQuestion, in pid: pid_t, command: String, goesOn: Bool, said: String?) async {
        let isPressed = await means.press(button, asked, pid)
        guard !Task.isCancelled else { return }
        let why = said.map { ", because the user said \($0)" } ?? ", as the user had asked"
        means.note("\"\(asked.parts.question)\": \(isPressed ? "Benson pressed" : "the app did not take a press on") \"\(button)\"\(why)")
        // To quit, a browser asks for one page after the other.
        if goesOn, isPressed { begin(in: pid, command: command) }
    }
}
