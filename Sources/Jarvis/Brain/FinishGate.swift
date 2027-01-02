import Foundation

/// Decides whether a task is finished when the model says so, by what its last steps did on screen (rule 3). One per task.
/// Each reason sends the model back once, never in a circle.
struct FinishGate {
    private var gate = DoneGate()
    private var retriedDeadClick = false, lookedOnArrival = false, toldUnsent = false, toldWorking = false, toldUnsaved = false, toldStaysOpen = false, toldNoSteps = false, toldUnanswered = false, toldUnguided = false

    static let missedClickNote = "NOTE: nothing on screen changed after the last click. It may have missed, or the control may be switched off. The red crosshair in the picture shows where it went."
    static let onlyOpenedNote = "NOT DONE YET: so far it was only opened, and the user asked for more than that. If the request is complete anyway, reply more_steps:false with no actions."

    static let unsentNote = "NOT DONE YET: what you typed is still in its box, so it may not have been sent. Send it if the request calls for it. If it was sent, reply more_steps:false with no actions."
    static let stillWorkingNote = "NOT DONE YET: the button that was pressed last is greyed out and nothing has come yet, so the app is still working on it. Look again whether it asks for something. If the request is complete, reply more_steps:false with no actions."
    static let unsavedNote = "NOT DONE YET: the document was not saved, its file is still the old one. Something else may have had the keyboard. Save it another way, such as with the menu; if nothing was changed since it was last saved, reply more_steps:false with no actions."
    static let othersWorkedNote = "NOT DONE YET: the steps before that one worked. If the request is complete without it, reply more_steps:false with no actions."

    static let noStepsNote = "Your last reply had a `plan` and no steps in `actions`, so nothing has been done. Send the steps now, or tell the user in `say` why there is nothing to do."

    static let unansweredNote = "NOT DONE YET: the user asked something and has heard no answer. Words from an earlier reply were not shown to them. Give the answer in `say`. If the screen shows it, or there is nothing to tell, reply more_steps:false with no actions."

    /// Benson's own words next to those that quote the screen, which are only data to the model.
    static let unguidedNote = "NOT DONE YET: the user wanted to be guided, and no guide is on the screen. Show the way from here with `guide_steps`. If they wanted something else, or it is complete, reply more_steps:false with no actions."
    static let stillOpenNote = "NOT DONE YET: something is still open after the last step, see LAST ACTION RESULTS. Answer or press it if the request calls for it, ask the user when only they can decide, or reply more_steps:false with no actions when the request is complete."

    /// Steps that find something out. What they found has to be seen before the task can finish.
    static let outputOps = JarvisOrchestrator.observeRequiredOps

    /// Whether a reply that says "done" can be the end at all. What a tool found has to be seen first, a step that failed or
    /// was left has to be dealt with, and how a command ended that was waited for has to be told.
    static func mayFinish(planDone: Bool, end: StepEnd, failed: Bool, story: [StepOutcome], isLastTurn: Bool, awaitedCommand: Bool = false) -> Bool {
        planDone && end == .next && !failed && !awaitedCommand && (isLastTurn || !story.contains(where: hasToBeRead))
    }

    /// A step that was taken to find something out. A command that worked and wrote nothing leaves nothing to read.
    static func hasToBeRead(_ one: StepOutcome) -> Bool {
        let step = one.step
        switch step.op {
        case "shell", "applescript": return !(one.ok && one.detail == CommandRun.nothing)
        case "mcp_call": return SafetyGate.isLookUpTool(step.tool ?? step.target ?? "")
        case "background": return step.kind == "show"
        default: return outputOps.contains(step.op)
        }
    }

    struct Facts {
        /// The screen the model had when it wrote its steps, and the one after them, once it came to rest.
        let seen: ScreenDigest?
        let now: ScreenDigest?
        /// Everything the reply did on screen was to open an app or a page.
        let onlyWentSomewhere: Bool
        /// The last step closed something, and what shows now was behind it. Nothing there was opened by a step.
        var showsWhatWasBehind = false
        let executed: Int
        /// A press that was left out, in words for the model.
        let leftOut: String?
        /// The last step should have changed something and did not.
        let missed: Bool
        /// The pressed button is greyed out and nothing has come.
        var isWorking = false
        /// A step saved the document. nil when none did, or nobody can tell whether its file was written.
        var isSaved: Bool?
        /// A dialog that the model saw is still open, although the last step was to finish it, or the keys for saving went there.
        var staysOpen: (dialog: String, tookSave: Bool)?
        /// The text of a message is still in its box after it was sent.
        var isStillInBox = false
        /// The request asks for more than one thing.
        let severalParts: Bool
    }

    /// To be told every list that goes to the model.
    mutating func saw(_ shown: ScreenDigest) { gate.saw(shown) }

    /// To be told what the steps of a reply have pressed or written into.
    mutating func pressed(_ controls: [AXNodeSnapshot]) { gate.pressed(controls) }

    /// The controls that the last steps have brought and that no step of this task has used.
    func brought(seen: ScreenDigest?, now: ScreenDigest?) -> [ScreenDigest.Item] { gate.brought(seen: seen, now: now) }

    /// To be told the steps of a reply that worked: what they wrote is no question of the app.
    mutating func took(_ story: [StepOutcome]) {
        gate.wrote(story.filter { $0.ok && StepExpectation.typeOps.contains($0.step.op) }.compactMap(\.step.text))
    }

    /// Why a reply without steps does not end the task: it says nothing either, and a button that the steps before have
    /// brought still waits. Asked once for each button.
    mutating func leftUnpressed(_ now: ScreenDigest?, say: String?) -> String? {
        guard let now, (say ?? "").trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return nil }
        return gate.leftUnpressed(now)
    }

    /// Why a plan without steps, words or a drawing does not end a task in which nothing has been done yet: the steps were
    /// forgotten, or came under a name that nobody knows, and the user would hear nothing. Asked about once.
    mutating func onlyPlanned(_ plan: String?, say: String?, hasDone: Bool) -> String? {
        func isEmpty(_ words: String?) -> Bool { (words ?? "").trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
        guard !toldNoSteps, !hasDone, !isEmpty(plan), isEmpty(say) else { return nil }
        toldNoSteps = true
        return Self.noStepsNote
    }

    /// A question, and one that wants words: "can you open Safari?" does not. "Read both offers" is an order and may end in silence.
    static func asksForWords(_ command: String) -> Bool { command.contains("?") && JarvisOrchestrator.commandAsksForAnswer(command) }

    /// Why a question does not end without a word: only the last reply is shown, and the answer may have been in one before
    /// it, or in none. Asked about once.
    mutating func leftUnanswered(_ command: String, hasHeard: Bool) -> String? {
        guard !toldUnanswered, !hasHeard, Self.asksForWords(command) else { return nil }
        toldUnanswered = true
        return Self.unansweredNote
    }

    /// Why somebody who wanted to be led does not end up in front of an open window with nothing to follow. Asked about once.
    mutating func leftUnguided(_ command: String) -> String? {
        guard !toldUnguided, GuideRequest.wantsToBeLed(command) else { return nil }
        toldUnguided = true
        return Self.unguidedNote
    }

    /// Why the task goes on, in words for the model, empty when they have been told already. nil when it is finished.
    mutating func objection(_ facts: Facts) -> String? {
        if let seen = facts.seen, let now = facts.now, let open = gate.stillOpen(seen: seen, now: now, arrivedOnly: facts.onlyWentSomewhere || facts.showsWhatWasBehind || facts.isSaved == true) { return open }
        if let leftOut = facts.leftOut { return "NOT DONE YET: \(leftOut). If the request is complete, reply more_steps:false with no actions." }
        if facts.isWorking, !toldWorking {
            toldWorking = true
            return Self.stillWorkingNote
        }
        if let open = facts.staysOpen, open.tookSave ? !toldUnsaved : !toldStaysOpen {
            if open.tookSave { toldUnsaved = true } else { toldStaysOpen = true }
            let name = open.dialog.isEmpty ? "a dialog" : "\"\(open.dialog.prefix(60))\""
            return open.tookSave ? "NOT DONE YET: \(name) is still open. The keys for saving went there, so nothing was saved. Answer or close it first."
                : "NOT DONE YET: \(name) is still open, so the last step did not finish it. Look at what it needs. If it is meant to stay open and the request is complete, reply more_steps:false with no actions."
        }
        if facts.isSaved == false, !toldUnsaved {
            toldUnsaved = true
            return Self.unsavedNote
        }
        if facts.isStillInBox, !toldUnsent {
            toldUnsent = true
            return Self.unsentNote
        }
        if facts.missed {
            defer { retriedDeadClick = true }
            return retriedDeadClick ? nil : ""
        }
        // "Open YouTube and play the newest video": opening it is only the first part.
        if facts.severalParts, !lookedOnArrival, facts.onlyWentSomewhere, facts.executed == 1 {
            lookedOnArrival = true
            return Self.onlyOpenedNote
        }
        return nil
    }
}

extension StepRun {
    /// What the finish gate goes by. To be asked once the screen is at rest after the last step.
    func facts(severalParts: Bool, sent: Bool = false, isStillInBox: Bool = false, saveCommand: String? = nil) async -> FinishGate.Facts {
        FinishGate.Facts(
            seen: watch.seenDigest, now: watch.nowDigest, onlyWentSomewhere: touchedScreen && onlyWentSomewhere,
            showsWhatWasBehind: Self.showsWhatWasBehind(after: last?.step, control: last?.control, seen: watch.seenDigest, now: watch.nowDigest), executed: executed, leftOut: leftOut,
            missed: lastStepMissed && !sent, isWorking: watch.isWorkingOnIt, isSaved: watch.document != nil && saves(saveCommand) ? watch.isSaved : nil,
            staysOpen: await staysOpen(saveCommand), isStillInBox: isStillInBox, severalParts: severalParts
        )
    }

    /// Another window or tab is in front since the step that closed one or went to that other one. What is on it was there
    /// before. A question of the thing itself ("Save the draft?") comes in the same window.
    nonisolated static func showsWhatWasBehind(after step: ActionStep?, control: AXNodeSnapshot? = nil, seen: ScreenDigest?, now: ScreenDigest?) -> Bool {
        guard let step, StepExpectation.closes(step) || StepExpectation.goesToAnother(step, control: control), let seen, let now else { return false }
        return seen.app != now.app || seen.window != now.window
    }

    private func staysOpen(_ saveCommand: String?) async -> (dialog: String, tookSave: Bool)? {
        guard touchedScreen, let last = story.last, last.ok else { return nil }
        if saves(saveCommand), !watch.isSaved, let dialog = await watch.dialogInTheWay() { return (dialog, true) }
        guard endedWithPress || StepExpectation.isEnter(last.step) else { return nil }
        return await watch.dialogThatStayed(afterPress: endedWithPress ? self.last?.control : nil).map { ($0, false) }
    }

    /// One of the steps saved the document. `command`: what the app calls that.
    func saves(_ command: String?) -> Bool { story.contains { $0.ok && StepExpectation.saves($0.step, command: command) } }

    /// The file says that the document was saved, and what was left were only presses for a question that the app did not
    /// ask, so nothing is missing.
    func onlyMissedAQuestion(of steps: [ActionStep], saveCommand: String?) -> Bool {
        guard watch.isSaved, failed, end == .stop, taken > 0 else { return false }
        let prior = story.dropLast().last
        guard watch.waitedForNothing || prior.map({ $0.ok && StepExpectation.saves($0.step, command: saveCommand) }) == true else { return false }
        return steps.dropFirst(taken - 1).allSatisfy { StepExpectation.pressesSomething($0.op) || StepExpectation.isEnter($0) }
    }

    /// The next reply has to be thought about. A quick answer repeats the step that has just failed.
    func wentWrong(missed: Bool, thoughtItWasDone: Bool, isDone: Bool) -> Bool {
        missed || thoughtItWasDone && !isDone && !awaitedCommand || failed && !MovedPage.wasSkipped(in: results)
    }

    /// The last step should have shown something and did not: a click beside its target, a key that nobody took.
    var lastStepMissed: Bool {
        guard touchedScreen, lastActed, watch.answered == false, let step = last?.step, !StepExpectation.saves(step, command: nil) else { return false }
        return endedWithPress || ["key", "hotkey"].contains(step.op) && StepExpectation.of(step) == .change
    }
}
