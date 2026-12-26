namespace Benson.Core.Brain;

/// <summary>How a single command ended. Reported by <see cref="JarvisOrchestrator.TaskFinished"/>.</summary>
public enum TaskRunOutcome
{
    /// <summary>The model reported the task done (or a local command ran).</summary>
    Completed,
    /// <summary>The model stopped because it kept re-checking the screen without acting.</summary>
    Stalled,
    /// <summary>The turn budget ran out before the task finished.</summary>
    TurnLimit,
    /// <summary>The user said no to a step, and nothing was left to do without it, or they said no a second time.</summary>
    Declined,
    /// <summary>SafetyGate hard-blocked a step.</summary>
    Blocked,
    /// <summary>The task ended early without a result (stop, pause expiry, ignored speech).</summary>
    Stopped,
    /// <summary>The task was cancelled (emergency stop or a newer command).</summary>
    Cancelled,
    /// <summary>The provider or pipeline failed.</summary>
    Error,
    /// <summary>No usable model provider was configured.</summary>
    NoProvider
}

public sealed record TaskRunSummary(
    Guid TaskId,
    string Command,
    TaskRunOutcome Outcome,
    int Turns,
    int Actions,
    int DeclinedConfirmations,
    bool HandledLocally,
    string? Detail);
