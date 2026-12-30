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
    /// How many of the places were said before anything else in the command.
    var saidFirst = 0

    static let instructions = """
    Someone is talking to the assistant on their computer. The assistant can put whole windows in their place at once and needs to know which, as far as they have said it.
    Write one line for every single thing they ask for, in their order. There are two kinds:
    window: PLACE: APP
    other: a few words
    "window" is only for a whole app window that they want moved to, opened in or made to fill a place on the screen now, and only when they said the place. PLACE is left, right, top, bottom, top left, top right, bottom left, bottom right or full. APP is its name from the list of open apps, or the name they said when it is not open yet. "This window" is the app in front. "It", "that" and "that one" are what they talked about last, also in what they said before: an app or a window, or else the app in front. But when they talked about a file, a photo, a title, a drawing or anything else inside an app or on the desktop, moving it is "other", because it is no window. For a website write the website.
    "other" is everything else: reading, explaining, clicking, scrolling, typing, playing, opening something without a place. When they say where something is in a page, an app or a list, such as a post at the top or a button on the right, that is no place for a window.
    Leave out what they only talk about, want later or don't want. When the sentence breaks off, end with the line: unfinished
    When they ask for nothing, answer: none
    Example, for "put my notes on the right, then read me the message on the left":
    window: right: Notes
    other: read the message on the left
    Example, for "put it on the left" after "make that heading bold":
    other: put the heading on the left
    Example, for "put it on the left" after "open my mail":
    window: left: Mail
    Example, for "can you shift the calendar", where no place was said:
    other: shift the calendar
    """

    /// `before`: what they said right before this sentence. "It" may be the file they asked about then, and no window.
    static func question(_ said: String, before: [String] = [], isFinished: Bool, open: [String], front: String?) -> String {
        let apps = open.map { $0 == front ? "\($0) (in front)" : $0 }.joined(separator: ", ")
        let earlier = before.map { "\"\($0.prefix(200))\"" }.joined(separator: ", then ")
        return "Open apps: \(apps.isEmpty ? "none" : apps)\(earlier.isEmpty ? "" : "\nBefore that they said: \(earlier)")\nThey said\(isFinished ? "" : " so far"): \"\(said.prefix(500))\(isFinished ? "" : "\u{2026}")\""
    }

    /// `app`: the app that a name stands for, or nil. A window Benson is not sure of is left to the model that sees the screen.
    init(answer: String, app: (String) -> String?) {
        var isKnown = true, before = 0
        for line in answer.split(whereSeparator: \.isNewline).map({ $0.trimmingCharacters(in: CharacterSet(charactersIn: " -*•.`\t")) }) where !line.isEmpty {
            let parts = line.split(separator: ":", maxSplits: 2).map { $0.trimmingCharacters(in: .whitespaces) }
            guard parts.count == 3, parts[0].lowercased() == "window", WindowArranger.Layout.isOnlyAPlace(parts[1]), let layout = WindowArranger.Layout(parts[1]),
                  let app = app(parts[2].replacingOccurrences(of: " (in front)", with: "")) else {
                // Something else to do, the rest of the sentence, or a window that is not known.
                if line.lowercased() != "none" { isKnown = false }
                continue
            }
            places.append(Place(app: app, layout: layout))
            if isKnown { before += 1 }
        }
        // Two windows of one app cannot be told apart by its name.
        let twice = Set(places.map(\.app).filter { name in places.filter { $0.app == name }.count > 1 })
        saidFirst = places.prefix(before).prefix { !twice.contains($0.app) }.count
        places.removeAll { twice.contains($0.app) }
        isAll = isKnown && twice.isEmpty && !places.isEmpty
    }

    init(places: [Place] = [], isAll: Bool = false, saidFirst: Int? = nil) { (self.places, self.isAll, self.saidFirst) = (places, isAll, saidFirst ?? places.count) }

    /// The question has one word, "full", for a window that fills the screen and for macOS's own full screen. The user's
    /// words tell which one they want.
    func meant(by said: String) -> WindowPlan {
        guard WindowArranger.Layout.isFullScreen(said) else { return self }
        return WindowPlan(places: places.map { $0.layout == .maximize ? Place(app: $0.app, layout: .fullScreen) : $0 }, isAll: isAll, saidFirst: saidFirst)
    }

    /// The places that count while the sentence goes on. After "open the terminal and move it to ..." the model may guess one.
    /// Its own word for the place has to be among the user's, once for every window, or two answers in a row agree.
    func surePlaces(said: String, before: [Place]) -> [Place] {
        var words = WindowArranger.Layout.wordCounts(said)
        return places.filter { place in
            let own = place.layout.isWholeScreen ? words.keys.first { words[$0]! > 0 && WindowArranger.Layout.isFull($0) }.map { [$0] } : place.layout.ownWords
            guard let own, own.allSatisfy({ words[$0, default: 0] > 0 }) else { return before.contains(place) }
            for word in own { words[word]! -= 1 }
            return true
        }
    }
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
        /// The places in it that were surely said.
        fileprivate var sure: [WindowPlan.Place] = []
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
        [sentence, before].compactMap { $0 }.forEach(Self.leaveOut)
        (before, handedOver) = (nil, nil)
        sentence = Sentence()
    }

    /// The command was carried out in another way, such as with a key. What is being said by now goes on.
    func wasDoneOtherwise() {
        guard let done = handedOver else { return }
        Self.leaveOut(done)
        handedOver = nil
    }

    /// What is being said now is somebody else's.
    func leaveOutThis() {
        Self.leaveOut(sentence)
        sentence = Sentence()
    }

    /// What was said last was not for Benson. A command that is being carried out keeps its windows.
    func leaveOutUntaken() {
        if let last = before, !last.isTaken {
            Self.leaveOut(last)
            before = nil
        }
        if !sentence.isTaken { leaveOutThis() }
    }

    private static func leaveOut(_ sentence: Sentence) {
        sentence.isStillWanted = { false }
        sentence.moves.forEach { $0.task.cancel() }
    }

    /// The words so far, and how many apps they name.
    func heard(_ words: String, apps names: Int) {
        guard names > 0 else { return }
        let count = words.split(whereSeparator: \.isWhitespace).count
        defer { sentence.names = max(names, sentence.names) }
        if sentence.names == 0 { sentence.wordsAtLastQuestion = count - 1 }
        // With the next name, what was said about the one before is complete.
        let isNextName = sentence.names > 0 && names > sentence.names
        let lacksPlace = sentence.questions > 0 && sentence.askedAgain < 2 && sentence.sure.count < names
        guard isNextName || count >= sentence.wordsAtLastQuestion + (lacksPlace ? Self.wordsUntilAgain : Self.wordsAfterName) else { return }
        sentence.askedAgain = isNextName ? 0 : sentence.askedAgain + (lacksPlace ? 1 : 0)
        sentence.wordsAtLastQuestion = count
        question(words, isFinished: false, in: sentence)
    }

    /// The app is on its way to its place, or there, so it was in front already.
    func hasMoved(_ app: String) -> Bool { sentence.moves.contains { $0.place.app == app } }

    /// The user has stopped talking, perhaps only for a moment. So only a place that was said counts: after "can you move
    /// it" the model may guess one.
    func paused(_ words: String) { question(words, isFinished: true, in: sentence) }

    /// The user goes on with the sentence that was just handed over. What it has said about windows is done now, not at its end.
    func goesOn() {
        if let handedOver, handedOver.isStillWanted() { moveWhatIsKnown(in: handedOver) }
    }

    /// The model writes its steps in an order of its own, and "the terminal on the right and X on the left" came out with X
    /// first. What was said before everything else begins with `move`, up to the app that the first step is about anyway.
    func beginWhatWasSaidFirst(before app: String?, move: (WindowPlan.Place) -> Task<WindowMove, Never>) -> [WindowPlan.Place] {
        guard let said = handedOver, said.isStillWanted(), let plan = said.answer?.plan else { return [] }
        var begun: [WindowPlan.Place] = []
        for place in plan.places.prefix(plan.saidFirst) {
            guard said.sure.contains(place), app.map(NameMatcher.joined) != NameMatcher.joined(place.app) else { break }
            if said.moves.last(where: { $0.place.app == place.app })?.place == place { continue }
            said.moves.append((place, move(place)))
            begun.append(place)
        }
        return begun
    }

    private func moveWhatIsKnown(in sentence: Sentence) {
        for place in sentence.sure where sentence.moves.last(where: { $0.place.app == place.app })?.place != place {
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
        // Asked at the pause, and that was the end: now every place in the answer counts, also one said in other words.
        if let last = said.last, last.words == words, last.isFinished, let answer = said.answer, answer.id == last.id, answer.plan.isAll, isStillWanted() {
            said.sure = answer.plan.places
            moveWhatIsKnown(in: said)
        }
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
            let isTheEnd = isFinished && sentence.isTaken && id == sentence.questions
            sentence.sure = isTheEnd && plan.isAll ? plan.places : plan.surePlaces(said: words, before: sentence.answer?.plan.places ?? [])
            sentence.answer = (id, plan)
            guard plan.isAll || !self.isModelLooking() else { return plan }
            self.moveWhatIsKnown(in: sentence)
            return plan
        }
        sentence.last = .init(id: id, words: normalized, isFinished: isFinished, task: task)
        return task
    }
}
