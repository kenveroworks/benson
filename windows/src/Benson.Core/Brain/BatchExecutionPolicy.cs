using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// Pure rules for running one <c>execute_batch</c> in order:
/// - Every step result is prefixed <c>OK</c> or <c>ERR</c> so the model can tell outcomes apart at a glance.
/// - A batch stops at the first failed or skipped step. Remaining steps are reported as not executed so a
///   failed click can never be followed by typing and Return into whatever happens to have focus.
/// </summary>
public static class BatchExecutionPolicy
{
    public const string NotExecutedReason = "not executed: an earlier step in this batch failed";
    public const string NotEndedReason = "not executed: the command before it has not ended yet";

    public static string ResultLine(string op, string detail, bool failed) =>
        $"{(failed ? "ERR" : "OK")} {op}: {detail}";

    /// <summary>
    /// One line per step that was planned but never ran because the batch stopped early.
    /// </summary>
    public static List<string> NotExecutedLines(IReadOnlyList<ActionStep> actions, string reason = NotExecutedReason)
    {
        if (actions is null || actions.Count == 0)
            return [];

        var lines = new List<string>(actions.Count);
        foreach (var action in actions)
            lines.Add($"ERR {action.Op}: {reason}");
        return lines;
    }
}
