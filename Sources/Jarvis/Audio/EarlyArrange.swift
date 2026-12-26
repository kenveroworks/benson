import AppKit
import Foundation

/// Which window goes where, as far as the user has said it. Benson keeps no list of ways to say that: the user's own
/// model reads the words and answers in a few lines, without a picture.
struct WindowPlan: Equatable, Sendable {
    struct Place: Equatable, Sendable {
        let app: String
        let layout: WindowArranger.Layout
    }

    var places: [Place] = []
    /// Nothing else was asked for, and every window in it is known.
    var isAll = false

    static let instructions = """
    Someone is talking to the assistant on their computer. The assistant can put whole windows in their place at once and needs to know which, as far as they have said it.
    Write one line for every single thing they ask for, in their order. There are two kinds:
    window: PLACE: APP
    other: a few words
    "window" is only for a whole app window that they want moved to, opened in or made to fill a place on the screen now, and only when they said the place. PLACE is left, right, top, bottom, top left, top right, bottom left, bottom right or full. APP is its name from the list of open apps, or the name they said when it is not open yet. "This window" is the app in front; "it" and "that" are the window they named last, or else the app in front. For a website write the website.
    "other" is everything else: reading, explaining, clicking, scrolling, typing, playing, opening something without a place. When they say where something is in a page, an app or a list, such as a post at the top or a button on the right, that is no place for a window.
    Leave out what they only talk about, want later or don't want. When the sentence breaks off, end with the line: unfinished
    When they ask for nothing, answer: none
    Example, for "put my notes on the right, then read me the message on the left":
    window: right: Notes
    other: read the message on the left
    """

    static func question(_ said: String, isFinished: Bool, open: [String], front: String?) -> String {
        let apps = open.map { $0 == front ? "\($0) (in front)" : $0 }.joined(separator: ", ")
        return "Open apps: \(apps.isEmpty ? "none" : apps)\nThey said\(isFinished ? "" : " so far"): \"\(said.prefix(500))\(isFinished ? "" : "\u{2026}")\""
    }

    /// `app`: the app that a name stands for, or nil. A window Benson is not sure of is left to the model that sees the screen.
    init(answer: String, app: (String) -> String?) {
        var isKnown = true
        for line in answer.split(whereSeparator: \.isNewline).map({ $0.trimmingCharacters(in: CharacterSet(charactersIn: " -*•.`\t")) }) where !line.isEmpty {
            let parts = line.split(separator: ":", maxSplits: 2).map { $0.trimmingCharacters(in: .whitespaces) }
            guard parts.count == 3, parts[0].lowercased() == "window", WindowArranger.Layout.isOnlyAPlace(parts[1]), let layout = WindowArranger.Layout(parts[1]),
                  let app = app(parts[2].replacingOccurrences(of: " (in front)", with: "")) else {
                // Something else to do, the rest of the sentence, or a window that is not known.
                if line.lowercased() != "none" { isKnown = false }
                continue
            }
            places.append(Place(app: app, layout: layout))
        }
        // Two windows of one app cannot be told apart by its name.
        let twice = Set(places.map(\.app).filter { name in places.filter { $0.app == name }.count > 1 })
        places.removeAll { twice.contains($0.app) }
        isAll = isKnown && twice.isEmpty && !places.isEmpty
    }

    init(places: [Place] = [], isAll: Bool = false) { (self.places, self.isAll) = (places, isAll) }
}

/// What came of moving one window.
struct WindowMove: Equatable, Sendable {
    let worked: Bool
    let detail: String
    let reply: String
    var app: String?
    /// Where it is now.
    var layout: WindowArranger.Layout?

    static func failed(_ detail: String) -> WindowMove { WindowMove(worked: false, detail: detail, reply: detail) }
}

/// Moves windows while the user is still talking. It asks when an app was named and a few more words have come, and again
/// at the end of the sentence.
@MainActor
final class EarlyArranger {
    static let shared = EarlyArranger()

    /// A long story asks no more than this.
    static let mostQuestions = 8
    /// "Move the terminal | to the right side": what is said about a name has mostly been said by then.
    static let wordsAfterName = 4
    /// "Open the terminal and move it to | the right": when the place was not in it yet, it asks again this soon, twice.
    static let wordsUntilAgain = 2

    var ask: @MainActor (_ words: String, _ isFinished: Bool) async -> WindowPlan? = { await JarvisOrchestrator.shared.windowPlan(for: $0, isFinished: $1) }
    var move: @MainActor (WindowPlan.Place) -> Task<WindowMove, Never> = {
        // A draft on the words so far has the picture from before.
        JarvisOrchestrator.shared.cancelSpeculativeDraft()
        return JarvisOrchestrator.shared.beginMove($0.layout, target: $0.app)
    }
    /// The model is looking at the screen already: a window that moves now would make its picture wrong.
    var isModelLooking: @MainActor () -> Bool = { JarvisOrchestrator.shared.isModelLooking }

    /// One sentence, from its first word until what it asked for is done.
    @MainActor
    final class Sentence {
        fileprivate struct Question {
            let id: Int
            let words: String
            let isFinished: Bool
            let task: Task<WindowPlan?, Never>
        }
        fileprivate(set) var questions = 0
        fileprivate var last: Question?
        /// Of the newest question that was answered.
        fileprivate var answer: (id: Int, plan: WindowPlan)?
        fileprivate var moves: [(place: WindowPlan.Place, task: Task<WindowMove, Never>)] = []
        fileprivate var names = 0, wordsAtLastQuestion = 0, askedAgain = 0
        fileprivate var isTaken = false
        fileprivate let began = Date()
        /// False once the user has said something else, or the command is over.
        fileprivate var isStillWanted: () -> Bool = { true }

        /// Everything that was asked for, done. nil while that is not so.
        fileprivate func whole(for words: String) async -> [WindowMove]? {
            guard let last, last.words == words, let answer, answer.id == last.id, answer.plan.isAll else { return nil }
            var done: [WindowMove] = []
            for place in answer.plan.places {
                guard let move = moves.last(where: { $0.place == place }) else { return nil }
                done.append(await move.task.value)
            }
            return done.allSatisfy(\.worked) ? done : nil
        }
    }

    private var sentence = Sentence()
    private var before: Sentence?
    /// The one whose command is being carried out.
    private var handedOver: Sentence?

    func newSentence() {
        if sentence.questions > 0 { before = sentence }
        sentence = Sentence()
    }

    /// Nothing more is moved for what was said.
    func drop() {
        for sentence in [sentence, before].compactMap({ $0 }) {
            sentence.isStillWanted = { false }
            sentence.moves.forEach { $0.task.cancel() }
        }
        (before, handedOver) = (nil, nil)
        sentence = Sentence()
    }

    /// The words so far, and how many apps they name.
    func heard(_ words: String, apps names: Int) {
        guard names > 0 else { return }
        let count = words.split(whereSeparator: \.isWhitespace).count
        defer { sentence.names = max(names, sentence.names) }
        if sentence.names == 0 { sentence.wordsAtLastQuestion = count - 1 }
        // With the next name, what was said about the one before is complete.
        let isNextName = sentence.names > 0 && names > sentence.names
        let lacksPlace = sentence.questions > 0 && sentence.askedAgain < 2 && (sentence.answer?.plan.places.count ?? 0) < names
        guard isNextName || count >= sentence.wordsAtLastQuestion + (lacksPlace ? Self.wordsUntilAgain : Self.wordsAfterName) else { return }
        sentence.askedAgain = isNextName ? 0 : sentence.askedAgain + (lacksPlace ? 1 : 0)
        sentence.wordsAtLastQuestion = count
        question(words, isFinished: false, in: sentence)
    }

    /// The user has stopped talking, perhaps only for a moment.
    func paused(_ words: String) { question(words, isFinished: true, in: sentence) }

    /// The user goes on with the sentence that was just handed over. What it has said about windows is done now, not at its end.
    func goesOn() {
        if let handedOver, handedOver.isStillWanted() { moveWhatIsKnown(in: handedOver) }
    }

    private func moveWhatIsKnown(in sentence: Sentence) {
        for place in sentence.answer?.plan.places ?? [] where sentence.moves.last(where: { $0.place.app == place.app })?.place != place {
            sentence.moves.append((place, move(place)))
        }
    }

    /// The command is about to be carried out: finishes what has begun. `isAll`: nothing is left to do. Otherwise `later`
    /// comes back with the same once an answer that is still on its way says so, or with nil.
    func handOver(_ command: String, isStillWanted: @escaping () -> Bool) async -> (moves: [WindowMove], isAll: Bool, later: Task<[WindowMove]?, Never>?) {
        let said = [sentence, before].compactMap { $0 }.first { $0.questions > 0 && !$0.isTaken && Date().timeIntervalSince($0.began) < 60 } ?? Sentence()
        said.isTaken = true
        said.isStillWanted = isStillWanted
        handedOver = said
        let asked = question(command, isFinished: true, in: said), words = Self.normalized(command)
        if let done = await said.whole(for: words) { return (done, true, nil) }
        var moves: [WindowMove] = []
        for move in said.moves { moves.append(await move.task.value) }
        // The answer may have come in the meantime.
        if let done = await said.whole(for: words) { return (done, true, nil) }
        guard let asked, said.answer?.id != said.last?.id else { return (moves, false, nil) }
        return (moves, false, Task {
            _ = await asked.value
            return isStillWanted() ? await said.whole(for: words) : nil
        })
    }

    private static func normalized(_ words: String) -> String { WakeAndSTTManager.normalizeForTimerComparison(words) }

    @discardableResult
    private func question(_ words: String, isFinished: Bool, in sentence: Sentence) -> Task<WindowPlan?, Never>? {
        let normalized = Self.normalized(words)
        if let last = sentence.last, last.words == normalized, last.isFinished == isFinished { return last.task }
        guard sentence.questions < Self.mostQuestions else { return nil }
        sentence.questions += 1
        let id = sentence.questions
        let task = Task { () -> WindowPlan? in
            guard let plan = await self.ask(words, isFinished), sentence.isStillWanted(), id > sentence.answer?.id ?? 0 else { return nil }
            sentence.answer = (id, plan)
            guard plan.isAll || !self.isModelLooking() else { return plan }
            self.moveWhatIsKnown(in: sentence)
            return plan
        }
        sentence.last = .init(id: id, words: normalized, isFinished: isFinished, task: task)
        return task
    }
}
