import Foundation
import os

/// What takes a step for real: finds its control, judges it, asks the user and acts. Tests put a scripted app in its place.
@MainActor
protocol StepHands: AnyObject {
    /// The task is still the one being worked on.
    var isCurrent: Bool { get }
    /// The user took the mouse, or said something that comes first.
    var isInterrupted: Bool { get }
    /// While the user is speaking, no step begins.
    func waitWhileUserSpeaks() async
    /// Before a step that touches the screen: types text again that a page has wiped out, and waits until a field has
    /// given away what was used. The reason when the step must not be taken.
    func prepareText(for step: ActionStep, in run: StepRun) async -> String?
    /// Takes the step. It says when it is about to touch the app with `ScreenWatch.beforeInput`. Without `mayAsk` it
    /// takes none that needs a question.
    func perform(_ step: ActionStep, in run: StepRun, mayAsk: Bool) async -> Performed
    /// Whether words show up on screen in time.
    func sees(_ words: String, withinMs ms: Int) async -> Bool
    /// Whether the keyboard has gone on to the next field by itself after the last step had filled one.
    func wentOn() async -> Bool
    /// Where a step with a point goes, on screen.
    func point(of step: ActionStep) -> CGPoint?
    /// The step with its points in the pixels of the picture that the model has now. See `GivenPoints`.
    func inThisPicture(_ step: ActionStep) -> ActionStep
    /// The step will be taken in a moment, and nothing before it stands in its way: what can begin now begins.
    func getAhead(of step: ActionStep)
    /// The step puts a window where Benson has put it already, before the first step, because the user said it first.
    func wasDoneFirst(_ step: ActionStep) async -> Bool
}

extension StepHands {
    func inThisPicture(_ step: ActionStep) -> ActionStep { step }
    func wentOn() async -> Bool { false }
    func getAhead(of step: ActionStep) {}
    func wasDoneFirst(_ step: ActionStep) async -> Bool { false }
}

/// Takes the steps of one reply, in order, while it is still being written (rule 1). A step waits for what it needs and
/// never for a fixed time. The first one that fails, or needs a question, ends the taking from the stream; `takeRest` does
/// what is left once the reply is complete. The same as `JarvisOrchestrator.Steps.cs` on Windows and Linux.
@MainActor
final class StepTaker {
    let run: StepRun
    let hands: StepHands
    /// Asked before the first step: whether the answer still fits the screen.
    private let begin: (ActionStep) async -> Bool

    private let continuation: AsyncStream<ActionStep>.Continuation
    private var arrived: [ActionStep] = []
    /// The step being taken from the stream.
    private var current: ActionStep?
    private var streamIsOver = false
    private var waiter: CheckedContinuation<Void, Never>?
    private var draining: Task<Void, Never>?
    private let searchTaint = OSAllocatedUnfairLock(initialState: false)

    init(run: StepRun, hands: StepHands, begin: @escaping (ActionStep) async -> Bool = { _ in true }) {
        self.run = run
        self.hands = hands
        self.begin = begin
        let (steps, continuation) = AsyncStream<ActionStep>.makeStream()
        self.continuation = continuation
        Task { @MainActor [weak self] in
            for await step in steps { self?.hasArrived(step) }
            self?.hasArrived(nil)
        }
        draining = Task { @MainActor [weak self] in await self?.takeStreamed() }
    }

    // MARK: - The stream

    /// A step has been written. From any thread.
    nonisolated func yield(_ step: ActionStep) { continuation.yield(step) }

    /// The provider began to search the web by itself.
    nonisolated func markServerSearchTainted() { searchTaint.withLock { $0 = true } }
    var isSearchTainted: Bool { searchTaint.withLock { $0 } }

    /// The reply is complete. Returns when the last step that arrived is dealt with.
    func finish() async {
        continuation.finish()
        await draining?.value
    }

    /// New words from the user: what has begun is finished, and nothing more is taken.
    func haltForSteering() {
        run.isHalted = true
        continuation.finish()
    }

    /// Stops everything, also what has begun.
    func cancelAndStop() async {
        run.isHalted = true
        continuation.finish()
        draining?.cancel()
        await draining?.value
    }

    /// nil: nothing more will come.
    private func hasArrived(_ step: ActionStep?) {
        if let step { arrived.append(step) } else { streamIsOver = true }
        moveWindowsTogether()
        waiter?.resume()
        waiter = nil
    }

    /// Waits for one more step than there are now. False when none comes.
    private func hasMore() async -> Bool {
        let had = arrived.count
        while arrived.count == had, !streamIsOver { await withCheckedContinuation { waiter = $0 } }
        return arrived.count > had
    }

    private func takeStreamed() async {
        var hasBegun = false
        while true {
            if arrived.isEmpty, !(await hasMore()) { return }
            let step = arrived.removeFirst()
            if run.isHalted { continue }
            // As long as nothing of the answer is used, it can still be dropped for what the user says now.
            if !hasBegun { await hands.waitWhileUserSpeaks() }
            guard !Task.isCancelled, hands.isCurrent, !hands.isInterrupted else {
                run.isHalted = true
                continue
            }
            if !hasBegun {
                hasBegun = await begin(step)
                guard hasBegun else {
                    run.isHalted = true
                    continue
                }
            }
            current = step
            moveWindowsTogether()
            run.end = await take(step, mayAsk: false) { await self.nextOther(than: step) }
            current = nil
            run.isHalted = run.end != .next
        }
    }

    /// Windows put in place one after the other move at the same time.
    private func moveWindowsTogether() {
        guard !run.isHalted, let current, current.op == "arrange_window" else { return }
        let more = arrived.prefix { $0.op == "arrange_window" }
        if !more.isEmpty { ([current] + more).forEach(hands.getAhead) }
    }

    /// The first step behind this one that is not the same again, once the reply has got that far. nil at its end.
    private func nextOther(than step: ActionStep) async -> ActionStep? {
        var at = 0
        while true {
            if at == arrived.count, !(await hasMore()) { return nil }
            if !StepExpectation.isSame(step, arrived[at]) { return arrived[at] }
            at += 1
        }
    }

    // MARK: - The rest

    /// Takes the steps that the stream left, asking the user where that is needed.
    func takeRest(_ steps: [ActionStep]) async {
        guard run.end != .ended else { return }
        while run.end != .stop, run.taken < steps.count {
            guard !Task.isCancelled, hands.isCurrent else { return }
            let step = steps[run.taken], behind = steps.dropFirst(run.taken + 1)
            run.behind = Array(behind)
            run.end = hands.isInterrupted ? .interrupted : await take(step, mayAsk: true) { behind.first { !StepExpectation.isSame($0, step) } }
            if run.end == .ended { return }
            if run.end == .interrupted { break }
        }
        if run.end == .stop { BatchExecutionPolicy.notExecutedLines(for: Array(steps.dropFirst(run.taken)), because: run.isUnfinished ? BatchExecutionPolicy.notEnded : nil).forEach(run.note) }
    }

    // MARK: - One step

    private func take(_ written: ActionStep, mayAsk: Bool, next: () async -> ActionStep?) async -> StepEnd {
        let watch = run.watch, numbers = watch.seen?.numbers
        guard let written = numbers.map({ $0.step(written) }) ?? written else {
            run.took(written, StepResult(ok: false, detail: ListNumbers.unknownDetail(written.id ?? 0)))
            return .stop
        }
        let step = hands.inThisPicture(StepExpectation.meantAsKey(written, after: run.previous?.step) ?? StepExpectation.meantByName(written) ?? written)
        await hands.waitWhileUserSpeaks()
        guard hands.isCurrent, !Task.isCancelled else { return .ended }
        if hands.isInterrupted { return .interrupted }

        if let goal = await goalOfRepeat(step, next: next) {
            run.leaveOut(step, StepExpectation.leftOutDetail(step, goal: goal))
            return .next
        }
        if await isChosenAlready(step) {
            run.leaveOut(step, "it was chosen by the step before, so nothing had to be pressed", inDoubt: false)
            return .next
        }
        if EnteredValue.isDone(step, after: run.story.last) {
            run.leaveOut(step, EnteredValue.alreadyDetail, inDoubt: false)
            return .next
        }
        // The boxes of a date or a code pass the keyboard on when they are full, and the key would skip the next one.
        if StepExpectation.goesToTheNextField(step), await hands.wentOn() {
            run.leaveOut(step, StepExpectation.wentOnDetail, inDoubt: false)
            return .next
        }
        // Only when nothing behind it needs that window in front: words that are typed next would go into another one.
        if step.op == "arrange_window", await hands.wasDoneFirst(step), await next().map(IncomingAnswer.needsTheScreen) != true {
            run.leaveOut(step, StepExpectation.doneFirstDetail, inDoubt: false)
            return .next
        }
        let touches = StepExpectation.touchesScreen(step.op)
        if touches, run.isWindowUnclear, !StepExpectation.goesToAWindow(step.op) {
            run.took(step, StepResult(ok: false, detail: StepRun.unclearDetail))
            return .stop
        }
        if run.taken > 0, touches || step.op == "read_text" || step.op == "wait_for" {
            let seen = watch.seen.map { $0.elements + $0.alsoVisible } ?? [], at = hands.point(of: step)
            await watch.effect(
                next: StepExpectation.knownNext(step, after: run.last?.control, seen: seen, at: at),
                typesNext: StepExpectation.goesToTheCursor(step)
            )
            // What is typed belongs to the page that the last press leads to, and Enter to the question that it opens.
            if run.endedWithPress, !run.isInField, !run.isInCells, !watch.isAtCursor, StepExpectation.needsRestAfterPress(step, seen: seen, at: at) { await watch.settle() }
            else if step.op == "key" || step.op == "hotkey", let last = run.previous, last.ok,
                    StepExpectation.isEnter(last.step) || run.endedWithPress && TargetResolver.normalizedRole(run.last?.control?.role ?? "") == "button" { await watch.leaveDialog() }
        }
        if StepExpectation.pressOps.contains(step.op), let last = run.previous, last.ok, StepExpectation.isEnter(last.step),
           let dialog = await watch.dialogThatStays(
               over: StepExpectation.name(step), role: step.role, near: step.near,
               known: step.id == nil && step.x == nil ? nil : StepExpectation.seenControl(step, seen: watch.seen.map { $0.elements + $0.alsoVisible } ?? [], at: hands.point(of: step))
           ), !hands.isInterrupted {
            run.took(step, StepResult(ok: false, detail: StepExpectation.dialogStaysDetail(dialog)))
            return .stop
        }
        if let why = await wasForNoQuestion(step), !hands.isInterrupted {
            run.leaveOut(step, why, inDoubt: false)
            return .next
        }
        if hands.isInterrupted { return .interrupted }
        if touches {
            if let why = await hands.prepareText(for: step, in: run) {
                run.took(step, StepResult(ok: false, detail: why))
                return .stop
            }
            if StepExpectation.pressesSomething(step.op) || StepExpectation.isEnter(step) { await watch.letChoiceCount() }
            await watch.ensureFresh()
            if StepExpectation.isEnter(step) { await watch.beforeEnter(hasTyped: run.previous.map { $0.ok && StepExpectation.typeOps.contains($0.step.op) } ?? false) }
        }
        guard hands.isCurrent, !Task.isCancelled else { return .ended }
        if hands.isInterrupted { return .interrupted }

        var result: StepResult
        switch await hands.perform(step, in: run, mayAsk: mayAsk) {
        case .needsQuestion: return .ask
        case .interrupted: return .interrupted
        case .ended(let lines):
            lines.forEach(run.note)
            return .ended
        case .done(let done): result = done
        }
        if let numbers { result.detail = numbers.told(result.detail, about: result.control, id: step.id) }
        if touches {
            if result.didNothing { watch.didNothing() }
            watch.afterInput(instead: result.instead)
        }
        if result.ok, Self.asksForMore(step, result) { watch.dialogAsks() }
        if result.ok, Self.isChoice(step, result) { watch.chose(result.control) }
        run.took(step, result)
        guard result.ok, !result.isUnfinished else { return .stop }
        return await confirmExpected(step, result)
    }

    /// `ax_menu` tells which command it was: "Menu 'Format > Character…' invoked".
    static func asksForMore(_ step: ActionStep, _ result: StepResult) -> Bool {
        if step.op == "ax_menu" { return NameMatching.asksForMore(StepExpectation.name(step)) || result.detail.split(separator: "'").contains { NameMatching.asksForMore(String($0)) } }
        return StepExpectation.pressesSomething(step.op) && NameMatching.asksForMore(result.control?.title)
    }

    /// One of the things in a list that opens was taken, by its value or by a press on it.
    static func isChoice(_ step: ActionStep, _ result: StepResult) -> Bool {
        step.op == "ax_set_value" ? result.detail.contains(DropdownPolicy.chose) : StepExpectation.pressOps.contains(step.op) && TargetResolver.normalizedRole(result.control?.role ?? "") == "menuitem"
    }

    /// Enter or a button right after saving is for the question that some apps ask then. Without one, Enter would go into the
    /// document. Why the step is left out, or nil when it is needed.
    private func wasForNoQuestion(_ step: ActionStep) async -> String? {
        let watch = run.watch, name = StepExpectation.name(step), isPress = step.op == "press" && !name.isEmpty && !run.wasShown(name)
        guard isPress || StepExpectation.isEnter(step), let last = run.previous, last.ok, StepExpectation.saves(last.step, command: nil) else { return nil }
        await watch.settle(saves: true)
        // What such an app shows can only be seen in the picture.
        if ScreenWatch.isThin(watch.now) { return nil }
        if !isPress { return watch.broughtSomething ? nil : StepExpectation.nothingAskedDetail }
        return !watch.isSaved || watch.openedSomething || watch.changed?.isThere(name, role: step.role, near: step.near) == true ? nil : StepExpectation.savedWithoutAskingDetail
    }

    /// The words that the model expects after this step have to show up before the next one is taken.
    private func confirmExpected(_ step: ActionStep, _ result: StepResult) async -> StepEnd {
        let expected = (step.expect ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        // Benson knows itself whether a tab is gone; the text of the page behind it proves nothing.
        guard !expected.isEmpty, step.op != "wait_for", step.op != "close_tab" else { return .next }
        let isSeen = await hands.sees(expected, withinMs: WaitPolicy.clampedTimeout(step.timeout_ms, defaultMs: WaitPolicy.defaultExpectTimeoutMs))
        if !isSeen, hands.isInterrupted { return .interrupted }
        run.confirm(step, ok: isSeen, "\(result.detail) (\(isSeen ? "confirmed" : "expected") \"\(expected.prefix(60))\"\(isSeen ? "" : " did not appear"))")
        return isSeen ? .next : .stop
    }

    /// "Set Day to Friday" and then "press Friday": the first step has opened the list, chosen and closed it again. Only
    /// when nothing else of that name is there to press.
    private func isChosenAlready(_ step: ActionStep) async -> Bool {
        let name = StepExpectation.name(step)
        guard StepExpectation.pressOps.contains(step.op), !name.isEmpty, let last = run.previous, last.ok, last.step.op == "ax_set_value",
              last.detail.hasPrefix(DropdownPolicy.chose), NameMatching.fit(name, last.step.text ?? "") == .same else { return false }
        await run.watch.ensureFresh()
        guard let screen = run.watch.changed else { return false }
        guard case .one(let match, needsScroll: false) = screen.pick(label: name, role: step.role, near: step.near, orLonger: false) else { return true }
        return run.last?.control.map { PressTargetPolicy.samePlace($0.frame, match.node.frame) } ?? false
    }

    /// "Next month" twice and then "9 March": when what comes after the repeated presses is there already, one more would
    /// take it away again (rule 5.4).
    private func goalOfRepeat(_ step: ActionStep, next: () async -> ActionStep?) async -> ActionStep? {
        guard StepExpectation.pressOps.contains(step.op), let last = run.previous, last.ok, StepExpectation.isSame(last.step, step), let other = await next(),
              let goal = StepExpectation.goalOfRepeat(step, after: last.step, next: [other], wasShown: run.wasShown) else { return nil }
        await run.watch.settle()
        return run.watch.changed?.isThere((goal.target ?? goal.label ?? "").trimmingCharacters(in: .whitespacesAndNewlines), role: goal.role, near: goal.near) == true ? goal : nil
    }
}
