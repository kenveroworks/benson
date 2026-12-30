namespace Benson.Core.Brain;

/// <summary>
/// Adaptive turn limit replacing the fixed 30-turn ceiling: the budget extends in 10-turn increments
/// up to 200 turns while the model's plan keeps moving on, and asks the user at the limit. A long task asks before that, once it
/// costs more than the user wants to spend on one (<c>SpendingGuard</c>).
/// </summary>
public static class TurnBudgetPolicy
{
    public const int BaseTurns = 30;
    public const int ExtensionTurns = 10;
    public const int HardCapTurns = 200;

    /// <summary>How many recent plans are looked at.</summary>
    public const int PlanWindow = 6;

    /// <summary>Different plans needed among them to earn more turns.</summary>
    public const int MinDifferentPlans = 3;

    /// <summary>What the Continue button and a spoken "continue" send after the limit.</summary>
    public const string ContinueCommand = "Continue the previous task from where it stopped.";

    public static string CleanedPlan(string? raw, int maxLength = 240)
    {
        if (string.IsNullOrWhiteSpace(raw) || maxLength <= 0)
            return string.Empty;

        var parts = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var flat = string.Join(" ", parts).Trim();
        return flat.Length > maxLength ? flat[..maxLength] : flat;
    }

    /// <summary>
    /// Assistant memo for session memory. Always starts with <c>Ran:</c> when there is a plan to keep,
    /// because compaction carries forward lines it recognizes by their trusted prefix.
    /// </summary>
    public static string Memo(string? actions, string? plan)
    {
        var act = actions ?? string.Empty;
        if (string.IsNullOrEmpty(plan))
            return act.Length == 0 ? "Observed screen." : act;

        var head = act.Length == 0 ? "Ran: nothing" : act;
        return $"{head}{PlanMark}{plan}";
    }

    /// <summary>What stands before the plan in a memo.</summary>
    public const string PlanMark = " | Plan: ";

    private static string NormalizeNote(string note)
    {
        if (string.IsNullOrWhiteSpace(note))
            return string.Empty;
        var parts = note.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", parts);
    }

    /// <summary>
    /// True at the current limit when the task is visibly still moving: at least three different plans in the last six
    /// turns and nothing looks stuck. A model that writes no plan never earns an extension.
    /// </summary>
    public static bool ShouldExtend(
        int turn,
        int limit,
        IReadOnlyList<string> plans,
        int consecutiveFailedTurns,
        int unchangedStreak)
    {
        if (turn < limit || limit >= HardCapTurns)
            return false;
        if (consecutiveFailedTurns >= 2 || unchangedStreak >= 2)
            return false;
        if (plans is null || plans.Count == 0)
            return false;

        int start = Math.Max(0, plans.Count - PlanWindow);
        var distinct = new HashSet<string>(StringComparer.Ordinal);
        for (int i = start; i < plans.Count; i++)
        {
            var norm = NormalizeNote(plans[i]);
            if (norm.Length > 0)
                distinct.Add(norm);
        }
        return distinct.Count >= MinDifferentPlans;
    }

    public static int NextLimit(int currentLimit) =>
        Math.Min(HardCapTurns, Math.Max(BaseTurns, currentLimit) + ExtensionTurns);

    /// <summary>Upper bound for an explicit turn budget (headless runs such as benchmarks).</summary>
    public const int MaxOverrideTurns = 500;

    /// <summary>
    /// Starting limit for a task. Without an override this is <see cref="BaseTurns"/>; an explicit budget
    /// replaces it (clamped to 1..<see cref="MaxOverrideTurns"/>) and may go above the usual 60-turn cap.
    /// </summary>
    public static int InitialLimit(int? overrideTurns) =>
        overrideTurns is { } n ? Math.Clamp(n, 1, MaxOverrideTurns) : BaseTurns;

    /// <summary>An explicit budget is fixed: the adaptive extension only applies to the default budget.</summary>
    public static bool AllowsAdaptiveExtension(int? overrideTurns) => overrideTurns is null;

    public static string LimitReply(int turns, string? lastPlan, string? pendingSay)
    {
        var plan = (lastPlan ?? string.Empty).Trim();
        var said = (pendingSay ?? string.Empty).Trim();
        var text = $"I have taken {turns} steps and this is not finished yet.";

        if (plan.Length > 0)
        {
            var snippet = plan.Length > 140 ? plan[..140] : plan;
            text += $" Still to do: {snippet}";
            if (!text.EndsWith('.'))
                text += ".";
        }
        else if (said.Length > 0)
        {
            var snippet = said.Length > 140 ? said[..140] : said;
            text += $" {snippet}";
            if (!text.EndsWith('.') && !text.EndsWith('?'))
                text += ".";
        }

        return text + " Want me to keep going?";
    }
}
