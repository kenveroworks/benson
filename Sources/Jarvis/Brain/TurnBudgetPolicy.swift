import Foundation

/// How many turns a task may take. Thirty used to be a hard stop. Now the budget grows while the model's
/// plan moves on, and at the limit the user is asked whether to keep going. A long task asks before that, once it costs more
/// than the user wants to spend on one (`SpendingGuard`).
public enum TurnBudgetPolicy {
    public static let baseTurns = 30
    public static let extensionTurns = 10
    public static let hardCapTurns = 200
    /// How many recent plans are looked at.
    public static let planWindow = 6
    /// Different plans needed among them to earn more turns.
    public static let minDifferentPlans = 3

    /// What the Continue button and a spoken "continue" send after the limit.
    public static let continueCommand = "Continue the previous task from where it stopped."

    public static func cleanedPlan(_ raw: String?, maxLength: Int = 240) -> String {
        let flat = (raw ?? "")
            .split(whereSeparator: { $0.isNewline })
            .joined(separator: " ")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        return flat.count > maxLength ? String(flat.prefix(maxLength)) : flat
    }

    /// Assistant memo for session memory. It always starts with `Ran:` when there is anything to keep, because
    /// compaction only carries forward lines it recognizes by their first word.
    public static func memo(actions: String, plan: String) -> String {
        if plan.isEmpty {
            return actions.isEmpty ? "Observed screen." : actions
        }
        let head = actions.isEmpty ? "Ran: nothing" : actions
        return head + planMark + plan
    }

    /// What stands before the plan in a memo.
    static let planMark = " | Plan: "

    private static func normalized(_ note: String) -> String {
        note.lowercased().split(whereSeparator: { $0.isWhitespace }).joined(separator: " ")
    }

    /// True at the current limit when the task is visibly still moving: the model wrote at least three different
    /// plans in the last six turns, real observable state (screen/URL/AX) changed, and nothing looks stuck. A model that
    /// writes no plan or merely varies its words without changing state never earns an extension.
    public static func shouldExtend(
        turn: Int,
        limit: Int,
        plans: [String],
        consecutiveFailedTurns: Int,
        unchangedStreak: Int,
        hasRecentStateDelta: Bool = true
    ) -> Bool {
        guard turn >= limit, limit < hardCapTurns else { return false }
        guard consecutiveFailedTurns < 2, unchangedStreak < 2 else { return false }
        guard hasRecentStateDelta else { return false }
        let recent = plans.suffix(planWindow).map(normalized).filter { !$0.isEmpty }
        return Set(recent).count >= minDifferentPlans
    }

    public static func limitReply(turns: Int, lastPlan: String?, pendingSay: String?) -> String {
        let plan = (lastPlan ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let said = (pendingSay ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        var text = "I have taken \(turns) steps and this is not finished yet."
        if !plan.isEmpty {
            text += " Still to do: \(plan.prefix(140))"
            if !text.hasSuffix(".") { text += "." }
        } else if !said.isEmpty {
            text += " \(said.prefix(140))"
            if !text.hasSuffix(".") && !text.hasSuffix("?") { text += "." }
        }
        return text + " Want me to keep going?"
    }
}
