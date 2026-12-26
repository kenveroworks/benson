namespace Benson.Core.Brain;

/// <summary>
/// What happens after the user says no to a step. The no is about that step: it is left out and the task goes on. A second
/// no, or "stop", ends the task. The same rules as on the Mac.
/// </summary>
public static class DeclinedStep
{
    public const string GoOnNote =
        "The user said no to that step. It was not done. Leave it out, do not reach the same result another way, and go on with the rest of the task. " +
        "If nothing is left without it, reply more_steps:false and say in one short sentence what was not done.";

    /// <param name="skipped">Steps of the same reply that had not run yet when the user said no.</param>
    public static bool EndsTask(bool planIsDone, int skipped, int noes) => noes > 1 || (planIsDone && skipped == 0);

    public static string Reply(bool isMessage) => isMessage ? "Okay, I didn\u2019t send it." : "Okay, I didn\u2019t do it.";
}
