import CoreGraphics
import Foundation

/// A step that was taken and how it went.
struct StepOutcome: Sendable {
    let step: ActionStep
    let ok: Bool
    let detail: String
}

extension NumberTyping.Before {
    init(_ last: StepOutcome?) {
        guard let last, last.ok, last.detail != StepExpectation.wentOnDetail else {
            self = .nothing
            return
        }
        let isKey = last.step.op == "key" || last.step.op == "hotkey", key = StepExpectation.keys(last.step).last ?? "tab"
        self = StepExpectation.typeOps.contains(last.step.op) ? .typed : isKey && !["tab", "enter", "return"].contains(key) ? .wentToWriteOn : .nothing
    }
}

/// How the taking of steps went on after one of them.
enum StepEnd: Sendable, Equatable {
    case next
    /// The step failed or was refused, so the ones after it are not taken.
    case stop
    /// It needs a question to the user, which waits until the whole reply is there.
    case ask
    /// The user took over or said something, so the step was left alone.
    case interrupted
    /// The task is over: blocked, stopped, or the user said no.
    case ended
}

/// What one step came to.
struct StepResult: Sendable {
    var ok: Bool
    var detail: String
    /// What it acted on, and where the pointer went.
    var control: AXNodeSnapshot?
    var at: CGPoint?
    /// What to wait for on screen, when that turned out to be something else than the step promises.
    var instead: StepExpectation?
    /// It stopped at a control that had not come. That may still come while the model is asked.
    var mayStillCome = false
    /// What it began goes on, and the steps behind it may need the end of that.
    var isUnfinished = false
    /// It waited for the end of a command.
    var awaitedCommand = false
    /// It went to a window whose name fits others as well.
    var isUnclear = false
    /// It ended before it did anything, because what it is for is not there.
    var didNothing = false
}

enum Performed: Sendable {
    case done(StepResult)
    case needsQuestion
    /// The user took over before the step was taken.
    case interrupted
    /// Nothing more of this reply is taken. The lines are for the model.
    case ended([String])
}

/// One reply being carried out: the screen it was written for, and what its steps did so far.
@MainActor
final class StepRun {
    let watch: ScreenWatch
    /// Text that was read from the picture and went to the model with it.
    var pictureTexts: [String] = []

    /// One line for each step, for the model's next look.
    private(set) var results: [String] = []
    private(set) var story: [StepOutcome] = []
    /// The step before this one. A pause does nothing, so it is not counted.
    var previous: StepOutcome? { story.last { !WaitPolicy.onlyWaits($0.step.op) } }
    /// How many steps of the reply are dealt with, and how many of those were done.
    private(set) var taken = 0
    private(set) var executed = 0
    private(set) var failed = false
    var end = StepEnd.next
    /// The steps after the one being taken, as far as they are known: once the reply is complete.
    var behind: [ActionStep] = []
    /// Nothing more is taken from the stream.
    var isHalted = false
    /// The last step began something that goes on, such as a command that takes long.
    private(set) var isUnfinished = false
    private(set) var awaitedCommand = false

    private(set) var touchedScreen = false
    /// Everything it did on screen was to open an app or a page.
    private(set) var onlyWentSomewhere = true
    private(set) var changedSomething = false
    /// The last step that touched the screen was a press, and whether it went into a text field.
    private(set) var endedWithPress = false
    private(set) var isInField = false
    /// The keyboard is in the cells of a sheet since the last step.
    private(set) var isInCells = false
    private(set) var last: (step: ActionStep, control: AXNodeSnapshot?)?
    /// What the last step that touched the screen pressed. Once something was typed there, that is no longer it.
    var pressed: AXNodeSnapshot? { last.flatMap { StepExpectation.pressesSomething($0.step.op) ? $0.control : nil } }
    /// The last step that touched the screen did something, and did not only fail to find its control.
    private(set) var lastActed = false
    private(set) var lastClick: CGPoint?
    /// A press that was left out because its goal was there already, in words for the model.
    private(set) var leftOut: String?
    /// The window in front came by a name that fits others as well. The model has to see which one it is, or a message could
    /// go to the wrong chat.
    private(set) var isWindowUnclear = false
    static let unclearDetail = "not done yet: the name of that window fits others as well, so look which one is in front. If it is the right one, go on. Else bring the right one forward by its whole title, and ask the user when nothing tells which one they mean"

    /// The last step stopped at a control that had not come.
    private(set) var mayGoOn = false
    private var goesOn = false, wentOnAt: Int?

    init(watch: ScreenWatch) { self.watch = watch }

    /// The model has the screen in front of it for this step, and not only an idea of what will be there.
    var isFirst: Bool { taken == 0 && !goesOn }
    /// A step failed, and none of those before it did anything on screen either.
    var gotNowhere: Bool { failed && !story.contains { $0.ok && StepExpectation.touchesScreen($0.step.op) } }

    func wasShown(_ name: String) -> Bool { watch.changed?.wasShown(name, pictureTexts: pictureTexts) ?? false }

    func took(_ step: ActionStep, _ result: StepResult) {
        taken += 1
        executed += 1
        failed = failed || !result.ok
        // Once for each step: when it is there and still cannot be used, the model has to see it.
        mayGoOn = !result.ok && result.mayStillCome && wentOnAt != taken - 1
        isUnfinished = result.isUnfinished
        awaitedCommand = awaitedCommand || result.awaitedCommand
        tell(step, ok: result.ok, result.detail)
        if let at = result.at { lastClick = at }
        guard StepExpectation.touchesScreen(step.op) else { return }
        if StepExpectation.goesToAWindow(step.op) { isWindowUnclear = result.isUnclear }
        touchedScreen = true
        onlyWentSomewhere = onlyWentSomewhere && (step.op == "open_app" || step.op == "open_url")
        changedSomething = changedSomething || result.ok
        last = (step, result.control)
        lastActed = result.ok || result.at != nil
        isInCells = result.ok && (result.control.map { SheetGrid.isCell($0.id) } == true || isInCells && StepExpectation.staysInCells(step))
        guard !StepExpectation.typeOps.contains(step.op) else { return }
        endedWithPress = StepExpectation.pressesSomething(step.op)
        isInField = endedWithPress && result.ok && result.control.map { TargetResolver.isTextField(role: $0.role) } == true
    }

    /// `inDoubt`: the model should look once more before it calls the request finished.
    func leaveOut(_ step: ActionStep, _ words: String, inDoubt: Bool = true) {
        if inDoubt { leftOut = words }
        taken += 1
        tell(step, ok: true, words)
    }

    /// The step is not taken at all, and nor are those behind it.
    func refuse(_ step: ActionStep, _ why: String) {
        taken += 1
        failed = true
        end = .stop
        tell(step, ok: false, why)
    }

    /// Something to tell that belongs to no single step.
    func note(_ line: String) { results.append(line) }

    /// Which steps were taken, for the log: only their names, never what they pressed or wrote.
    var names: String { Self.names(story.map(\.step)) }

    nonisolated static func names(_ steps: [ActionStep]) -> String {
        steps.reduce(into: [(op: String, times: Int)]()) { all, step in
            if all.last?.op == step.op { all[all.count - 1].times += 1 } else { all.append((step.op, 1)) }
        }.map { $0.op.prefix(24) + ($0.times > 1 ? " x\($0.times)" : "") }.joined(separator: ", ")
    }

    /// What the last step should have brought has come, or has not.
    func confirm(_ step: ActionStep, ok: Bool, _ detail: String) {
        guard !story.isEmpty, !results.isEmpty else { return }
        failed = failed || !ok
        results[results.count - 1] = BatchExecutionPolicy.resultLine(op: step.op, detail: detail, failed: !ok)
        story[story.count - 1] = StepOutcome(step: step, ok: ok, detail: detail)
    }

    /// The control is there after all, so its step and those behind it are taken as if nothing had been wrong.
    func goOn() {
        guard mayGoOn, !story.isEmpty else { return }
        taken -= 1
        executed -= 1
        story.removeLast()
        results.removeLast(results.count - story.count)
        (failed, mayGoOn, goesOn, isHalted, end, wentOnAt) = (false, false, true, false, .next, taken)
    }

    private func tell(_ step: ActionStep, ok: Bool, _ detail: String) {
        results.append(BatchExecutionPolicy.resultLine(op: step.op, detail: detail, failed: !ok))
        story.append(StepOutcome(step: step, ok: ok, detail: detail))
    }
}

/// Steps that stopped at a control which had not come. When it comes before the model has answered again, they go on as if
/// nothing had been wrong, and that answer is not needed. `Reply` is what their turn needs besides the steps.
@MainActor
struct LeftSteps<Reply> {
    private var left: (run: StepRun, reply: Reply)?
    private var hasCome = false

    /// After every turn. `mayGoOn`: neither finished nor interrupted.
    mutating func keep(_ run: StepRun, _ reply: Reply, steps: [ActionStep], mayGoOn: Bool) {
        // An id is only good in the list it was given in, and the next look makes a new one.
        let goesByName = steps.dropFirst(max(0, run.taken - 1)).allSatisfy { $0.id == nil }
        left = mayGoOn && run.mayGoOn && goesByName ? (run, reply) : nil
        hasCome = false
    }

    /// An answer was used, or the user said something new.
    mutating func forget() { (left, hasCome) = (nil, false) }

    /// To be asked with every new look: true when the model need not be asked about it.
    mutating func look() -> Bool {
        hasCome = left?.run.watch.hasCome ?? false
        return hasCome
    }

    /// The steps, ready to go on, when their control is there.
    mutating func goOn() -> Reply? {
        guard let left, hasCome || left.run.watch.hasCome else { return nil }
        forget()
        left.run.watch.goesOn()
        left.run.goOn()
        return left.reply
    }
}

/// Text on its way through a reply (rule 2.12): seen in its field after it was typed, then used by a press or Enter. The
/// field has to give it away before it takes more. `Text` is what the field is known by.
struct TypedFlow<Text> {
    /// A field was seen to hold it, until another step may have used it.
    private(set) var typed: Text?
    private(set) var handed: (text: Text, byPress: Bool)?

    mutating func wasTyped(_ text: Text?) { typed = text }

    /// `enteredField`: a press that went into a text field. Going back into the field does not mean that it has given its
    /// text away.
    mutating func stepDone(_ step: ActionStep, enteredField: Bool) {
        guard StepExpectation.touchesScreen(step.op), !StepExpectation.typeOps.contains(step.op) else { return }
        let byPress = StepExpectation.pressesSomething(step.op)
        if let typed, byPress || StepExpectation.isEnter(step) { handed = (typed, byPress) } else if !enteredField { handed = nil }
        typed = nil
    }

    mutating func takeHanded() -> (text: Text, byPress: Bool)? {
        defer { handed = nil }
        return handed
    }
}
