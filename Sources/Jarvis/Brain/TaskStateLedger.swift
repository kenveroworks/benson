import Foundation

/// Externalized, trusted per-task state ledger maintained by Benson's orchestrator outside of
/// `<untrusted_screen_data_*>`. Tracks verified completed steps, failed attempts with exact reasons,
/// remaining subgoals, and visited states so multi-step tasks never repeat already-completed actions
/// or blindly re-run failed attempts.
public struct TaskStateLedger: Sendable, Equatable {
    public struct StepRecord: Sendable, Equatable {
        public let turn: Int
        public let op: String
        public let summary: String
        public let detail: String
        var aimed: AimedStep?

        public init(turn: Int, op: String, summary: String, detail: String) {
            self.turn = turn
            self.op = op
            self.summary = summary
            self.detail = detail
        }
    }

    /// A step with a point in it, and the picture that the point is in.
    struct AimedStep: Sendable, Equatable {
        let step: ActionStep
        let picture: GivenPoints.Picture

        init?(_ step: ActionStep, _ picture: GivenPoints.Picture?) {
            guard let picture, step.x != nil || step.end_x != nil else { return nil }
            (self.step, self.picture) = (step, picture)
        }

        static func == (a: Self, b: Self) -> Bool { a.picture == b.picture && JarvisOrchestrator.formatActionStep(a.step) == JarvisOrchestrator.formatActionStep(b.step) }

        /// A step is told in the pixels of the newest picture: the model takes up points from everything it reads.
        func summary(in now: GivenPoints.Picture?) -> String? {
            now.map { JarvisOrchestrator.formatActionStep(GivenPoints.scaled(step, from: picture, to: $0)) }
        }
    }

    public struct FailedAttempt: Sendable, Equatable {
        public let turn: Int
        public let op: String
        public let actionSignature: String
        public let summary: String
        public let reason: String
        public let stateFingerprint: String
        /// The app never confirmed it, so it may have happened after all.
        public let mayHaveWorked: Bool
        var aimed: AimedStep?

        public init(
            turn: Int,
            op: String,
            actionSignature: String,
            summary: String,
            reason: String,
            stateFingerprint: String,
            mayHaveWorked: Bool = false
        ) {
            self.turn = turn
            self.op = op
            self.actionSignature = actionSignature
            self.summary = summary
            self.reason = reason
            self.stateFingerprint = stateFingerprint
            self.mayHaveWorked = mayHaveWorked
        }
    }

    public struct StateVisit: Sendable, Equatable {
        public let fingerprint: String
        public let label: String
        public var count: Int
        public var lastTurn: Int

        public init(fingerprint: String, label: String, count: Int = 1, lastTurn: Int) {
            self.fingerprint = fingerprint
            self.label = label
            self.count = count
            self.lastTurn = lastTurn
        }
    }

    /// Trusted instruction injected when pre-done verification overrides `plan.done == true`.
    public static let verifyOnlyInstruction =
        "VERIFY ONLY: you marked more_steps:false last turn; if the screen confirms success, return actions:[] and more_steps:false without repeating actions."

    /// Ops whose output lines carry raw external/untrusted content that must remain inside `<untrusted_screen_data_*>`.
    public static let externalOutputOps: Set<String> = [
        "web_search", "fetch_url", "read_text", "read_file", "find_files", "clipboard_get", "copy_text",
        "cdp_eval", "shell", "applescript", "mcp_call"
    ]

    public var goal: String
    public private(set) var completedSteps: [StepRecord] = []
    public private(set) var failedAttempts: [FailedAttempt] = []
    public private(set) var remainingSubgoals: [String] = []
    public private(set) var visitedStates: [StateVisit] = []
    public private(set) var steeringNotes: [String] = []
    public var verifyOnlyPending: Bool = false

    private static let maxCompletedKept = 24
    private static let maxFailedKept = 12
    private static let maxStatesKept = 16

    public init(goal: String) {
        self.goal = goal.trimmingCharacters(in: .whitespacesAndNewlines)
        self.remainingSubgoals = Self.extractInitialSubgoals(from: self.goal)
    }

    /// Splits an explicit multi-clause command ("open Gmail and draft a reply, then send it") into subgoals.
    public static func extractInitialSubgoals(from goal: String) -> [String] {
        let trimmed = goal.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return [] }
        let separators = [" and then ", " then ", "; "]
        var parts = [trimmed]
        for sep in separators {
            parts = parts.flatMap { chunk -> [String] in
                chunk.components(separatedBy: sep)
            }
        }
        let cleaned = parts
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { $0.count >= 3 }
        return cleaned.count >= 2 ? cleaned : [trimmed]
    }

    /// Records what the user said while the task was running. The goal stays: most of what people say then adds to it.
    public mutating func applySteering(_ note: String) {
        let trimmed = note.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        steeringNotes.append(trimmed)
        // Split from the first command alone, so no longer the whole job. `currentGoal` is.
        remainingSubgoals = []
        verifyOnlyPending = false
    }

    /// The whole job: the first command, and what the user has said since then in the order they said it.
    public var currentGoal: String {
        guard !steeringNotes.isEmpty else { return goal }
        // The newest words count most, so a long first command makes room for them.
        let first = goal.count > 260 ? String(goal.prefix(260)) + "..." : goal
        // `pinnedGoalLine` cuts at 1,000 characters, so what does not fit goes here, oldest first.
        var room = 960 - first.count
        var said: [String] = []
        for note in steeringNotes.reversed() {
            let line = "then the user said: \(note.prefix(200))"
            room -= line.count + 3
            guard room >= 0 else { break }
            said.insert(line, at: 0)
        }
        return ([first] + said).joined(separator: "\n")
    }

    /// Classifies a single execution result line into an explicit outcome tag for memos and ledger tracking.
    public static func classifyOutcome(from resultLine: String) -> String {
        // A step that worked is OK whatever its detail quotes ("pressed Skip", "opened Cancelled orders").
        if resultLine.hasPrefix("OK ") || resultLine.hasPrefix("OK:") {
            return "OK"
        }
        if [OutboundSendPolicy.notSentYetNote, OutboundSendPolicy.editedNote, OutboundSendPolicy.stillTypedNote].contains(resultLine) { return "SKIPPED" }
        let low = resultLine.lowercased()
        if resultLine.hasPrefix("ERR "), PressCheck.isUncertain(resultLine) {
            return "UNSURE"
        }
        if low.contains("paused because the user took the mouse") || low.contains("paused:") {
            return "PAUSED"
        }
        if low.contains("cancelled") || low.contains("canceled") || low.contains("aborted") {
            return "CANCELLED"
        }
        if low.contains("not executed:") || low.contains("skipped") {
            return "SKIPPED"
        }
        if resultLine.hasPrefix("ERR ") || resultLine.hasPrefix("ERR:") {
            return "ERR"
        }
        return "OK"
    }

    /// Benson's own notes that quote nothing from the screen, the web or a tool, so they can be shown word for word
    /// outside `<untrusted_screen_data_*>`.
    public static let trustedNotes: Set<String> = [
        PausePolicy.resumeNote,
        MovedPage.note,
        OutboundSendPolicy.notSentYetNote,
        OutboundSendPolicy.editedNote,
        OutboundSendPolicy.stillTypedNote,
        DeclinedStep.goOnNote,
        DeclinedStep.somethingElseNote,
        FinishGate.missedClickNote,
        FinishGate.onlyOpenedNote,
        FinishGate.stillOpenNote,
        FinishGate.unansweredNote,
        FinishGate.unguidedNote,
        FinishGate.unsentNote,
        FinishGate.stillWorkingNote,
        FinishGate.unsavedNote,
        FinishGate.othersWorkedNote,
        FinishGate.noStepsNote,
        PartCheck.note,
        QuickAnswerPolicy.lookFirstNote,
        HowTo.note,
        TurnReasoningPolicy.cutOffNote,
        EndCheck.note,
        "Capturing requested screenshot...",
        "Handed this step to the deeper model.",
        "Re-running this step with deeper reasoning."
    ]

    /// Splits the previous step results. Outside `<untrusted_screen_data_*>` (trusted) goes only what Benson itself
    /// knows: each step's outcome and op ("OK open_app", "ERR press", "SKIPPED type_text") and its own fixed notes.
    /// The full lines stay inside, because their details quote what was on screen or what a tool returned (a button
    /// label, a tab title, a calendar event, a page's text, a shell's output), which anyone could have written.
    public static func partitionResults(
        _ results: [String]
    ) -> (trustedStatus: [String], externalToolOutputs: [String]) {
        var trusted: [String] = []
        var external: [String] = []

        for line in results {
            let trimmed = line.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty else { continue }
            if trustedNotes.contains(trimmed) {
                trusted.append(trimmed)
                continue
            }
            // `OK <op>: detail` or `ERR <op>: detail`: the outcome and the op are Benson's; the detail is data.
            let parts = trimmed.split(separator: " ", maxSplits: 2)
            if parts.count >= 2, parts[0] == "OK" || parts[0] == "ERR" {
                let opToken = String(parts[1]).trimmingCharacters(in: CharacterSet(charactersIn: ":"))
                let tag = classifyOutcome(from: trimmed)
                trusted.append(isPlainOpName(opToken) ? "\(tag) \(opToken)" : tag)
            }
            external.append(trimmed)
        }
        return (trusted, external)
    }

    /// An op name as Benson's schema spells them (`open_app`, `press`), never free text.
    static func isPlainOpName(_ token: String) -> Bool {
        !token.isEmpty && token.count <= 32 && token.unicodeScalars.allSatisfy {
            ($0.value >= 0x61 && $0.value <= 0x7A) || $0 == "_"
        }
    }

    /// Records the executed batch outcomes into `completedSteps` and `failedAttempts`. `goingOn`: the step whose work goes on,
    /// so it is neither.
    mutating func recordExecution(
        actions: [ActionStep],
        resultLines: [String],
        goingOn: Int? = nil,
        stateFingerprint: String,
        turn: Int,
        coordinateSpace: ModelCoordinateSpace = .pixels,
        picture: GivenPoints.Picture? = nil
    ) {
        for (idx, step) in actions.enumerated() where idx != goingOn {
            // Nothing is known about a step without a line, so it is never told as done.
            guard idx < resultLines.count else { break }
            let line = resultLines[idx]
            let outcome = Self.classifyOutcome(from: line)
            let summary = JarvisOrchestrator.formatActionStep(step, coordinateSpace: coordinateSpace)
            if outcome == "OK" {
                let shortDetail = String(line.prefix(140))
                var record = StepRecord(turn: turn, op: step.op, summary: summary, detail: shortDetail)
                record.aimed = AimedStep(step, picture)
                completedSteps.append(record)
                if completedSteps.count > Self.maxCompletedKept {
                    completedSteps.removeFirst(completedSteps.count - Self.maxCompletedKept)
                }
            } else if outcome == "ERR" || outcome == "UNSURE" {
                let reason = Self.extractErrorReason(from: line)
                let sig = LoopBreaker.semanticActionSignature(for: [step])
                var attempt = FailedAttempt(
                    turn: turn,
                    op: step.op,
                    actionSignature: sig,
                    summary: summary,
                    reason: reason,
                    stateFingerprint: stateFingerprint,
                    mayHaveWorked: outcome == "UNSURE"
                )
                attempt.aimed = AimedStep(step, picture)
                failedAttempts.append(attempt)
                if failedAttempts.count > Self.maxFailedKept {
                    failedAttempts.removeFirst(failedAttempts.count - Self.maxFailedKept)
                }
            }
        }
    }

    /// The model has made a plan of its own, and it reads that in its own messages. What was split from the command is worth
    /// less from then on.
    public mutating func hasPlan(_ plan: String) {
        if !plan.isEmpty { remainingSubgoals = [] }
    }

    /// Records visiting a semantic UI state fingerprint so cycles and revisits are tracked explicitly.
    public mutating func recordStateVisit(fingerprint: String, label: String, turn: Int) {
        guard !fingerprint.isEmpty else { return }
        if let idx = visitedStates.firstIndex(where: { $0.fingerprint == fingerprint }) {
            visitedStates[idx].count += 1
            visitedStates[idx].lastTurn = turn
        } else {
            visitedStates.append(StateVisit(fingerprint: fingerprint, label: label, count: 1, lastTurn: turn))
            if visitedStates.count > Self.maxStatesKept {
                visitedStates.removeFirst(visitedStates.count - Self.maxStatesKept)
            }
        }
    }

    /// Renders a concise trusted status block placed OUTSIDE `<untrusted_screen_data_*>`.
    func trustedPromptBlock(
        maxCompleted: Int = 8,
        maxFailed: Int = 5,
        privacyEnabled: Bool = false,
        picture: GivenPoints.Picture? = nil
    ) -> String? {
        var sections: [String] = []
        func clean(_ s: String) -> String {
            privacyEnabled ? PrivacyRedactor.redactText(s) : s
        }

        if !completedSteps.isEmpty {
            let recent = completedSteps.suffix(maxCompleted).map {
                "- T\($0.turn) OK: \(clean($0.aimed?.summary(in: picture) ?? $0.summary))"
            }
            sections.append("COMPLETED STEPS (verified OK, do NOT repeat):\n" + recent.joined(separator: "\n"))
        }

        let unsure = failedAttempts.filter(\.mayHaveWorked)
        if !unsure.isEmpty {
            let recent = unsure.suffix(maxFailed).map { "- T\($0.turn) UNSURE: \(clean($0.aimed?.summary(in: picture) ?? $0.summary))" }
            sections.append(
                "MAY HAVE WORKED (the app did not confirm; do NOT repeat unless the screen shows it did not happen):\n"
                    + recent.joined(separator: "\n")
            )
        }

        let failed = failedAttempts.filter { !$0.mayHaveWorked }
        if !failed.isEmpty {
            // Why each one failed quotes the screen, so the reasons go inside the untrusted block
            // (`failedAttemptReasons`); here only what was tried.
            let recent = failed.suffix(maxFailed).map {
                "- T\($0.turn) FAILED: \(clean($0.aimed?.summary(in: picture) ?? $0.summary))"
            }
            sections.append("FAILED ATTEMPTS (do NOT repeat unchanged):\n" + recent.joined(separator: "\n"))
        }

        if remainingSubgoals.count > 1 {
            sections.append("SUBGOALS: " + remainingSubgoals.map(clean).joined(separator: " -> "))
        }

        if verifyOnlyPending {
            sections.append(Self.verifyOnlyInstruction)
        }

        guard !sections.isEmpty else { return nil }
        return sections.joined(separator: "\n\n")
    }

    /// Why the recent failed attempts failed, for the untrusted block: the reasons quote labels and page text.
    public func failedAttemptReasons(maxFailed: Int = 5, privacyEnabled: Bool = false) -> String? {
        guard !failedAttempts.isEmpty else { return nil }
        let lines = failedAttempts.suffix(maxFailed).map { attempt -> String in
            let reason = privacyEnabled ? PrivacyRedactor.redactText(attempt.reason) : attempt.reason
            return "- T\(attempt.turn) \(attempt.op): \(reason)"
        }
        return "WHY EARLIER ATTEMPTS FAILED:\n" + lines.joined(separator: "\n")
    }

    /// Stands before the user's words in `steeringPrompt`. The digest of an older conversation finds them by it.
    static let saidMark = "user_said: "

    /// What the user just said while the task was running, next to the job it is about. The model decides whether it adds
    /// to the job, changes it or replaces it: only it knows what the words mean for this screen.
    public func steeringPrompt(_ note: String, privacyEnabled: Bool = false) -> String {
        func clean(_ s: String) -> String {
            privacyEnabled ? PrivacyRedactor.redactText(s) : s
        }
        let completed = completedSteps.suffix(6).map { clean($0.summary) }
        return """
        LIVE USER STEERING (HIGHEST PRIORITY), said while you work:
        \(Self.saidMark)\(clean(note))
        current_job: \(clean(currentGoal))
        completed_steps: \(completed.isEmpty ? "none" : completed.joined(separator: "; "))
        If `user_said` adds something, keep going with `current_job` and do this too, in whichever order is quickest. If it corrects or replaces part of the job, change that part at once. If it asks something, answer in `say` now and keep going. If it only thanks or praises, just keep going. Do not repeat completed steps. `more_steps: false` only when everything the user still wants is done or in this reply.
        """
    }

    private static func extractErrorReason(from line: String) -> String {
        if let colon = line.firstIndex(of: ":") {
            let tail = line[line.index(after: colon)...].trimmingCharacters(in: .whitespacesAndNewlines)
            if !tail.isEmpty { return String(tail.prefix(160)) }
        }
        return String(line.prefix(160))
    }
}
