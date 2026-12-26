using Benson.Core.Models;

namespace Benson.Core.Abstractions;

public enum PressOutcome
{
    /// <summary>It is certain that nothing was pressed, so another way of pressing is safe.</summary>
    NotPressed,

    /// <summary>The app said it did it, or something changed that shows it did.</summary>
    Pressed,

    /// <summary>The app did not say, and nothing shows it either way. Pressing again could do it twice.</summary>
    Uncertain
}

/// <summary>
/// Decides what an app's answer to a press means. An error is often only a late answer: a button that opens a modal
/// dialog may not return until the dialog closes. So a second press needs certainty that the first one did nothing,
/// not just the lack of a "yes".
/// </summary>
public static class PressCheck
{
    /// <summary>How long to look for a sign of the press once the app has not confirmed it.</summary>
    public const int EvidenceWaitMs = 1_200;
    public const int PollMs = 60;
    /// <summary>An app that has not answered by now is probably busy with what the press opened.</summary>
    public const int LateAnswerMs = 120;

    public const string UncertainMark = "it is not known whether this worked";
    public const string UncertainNote = UncertainMark
        + ". It was not confirmed and nothing shows it yet. It may have worked, so it was not done a second time. "
        + "Look at the screen first, and do it again only if that shows it did not work.";

    public static ToolExecResult Uncertain(string what) => new(false, $"{what}: {UncertainNote}");

    public static bool IsUncertain(string? detail) => detail?.Contains(UncertainMark, StringComparison.Ordinal) == true;

    /// <summary>
    /// Presses once and says what came of it. <paramref name="perform"/> is called exactly once. It returns
    /// <see cref="PressOutcome.Uncertain"/> for an answer that proves nothing; then <paramref name="facts"/>, read
    /// before and after, may show a change. They are looked at while the answer is late as well: the dialog that keeps
    /// an app from answering is the sign that the press worked.
    /// </summary>
    public static PressOutcome Attempt(
        Func<PressOutcome> perform,
        Func<IReadOnlyDictionary<string, string>> facts,
        Action<int>? sleep = null)
    {
        var before = facts();
        var answering = Task.Run(perform);
        if (Task.WaitAny([answering], LateAnswerMs) < 0)
        {
            // An app that is busy does not tell the facts either, so nobody waits for them.
            Task<IReadOnlyDictionary<string, string>>? looking = null;
            while (!answering.IsCompleted)
            {
                looking ??= Task.Run(facts);
                Task.WaitAny(answering, looking);
                if (!looking.IsCompleted) break;
                if (looking.IsCompletedSuccessfully && Change(before, looking.Result) is not null) return PressOutcome.Pressed;
                looking = null;
                Task.WaitAny([answering], PollMs);
            }
        }
        var answer = answering.GetAwaiter().GetResult();
        if (answer != PressOutcome.Uncertain) return answer;
        for (int waited = 0; ; waited += PollMs)
        {
            if (Change(before, facts()) is not null) return PressOutcome.Pressed;
            if (waited >= EvidenceWaitMs) return PressOutcome.Uncertain;
            (sleep ?? Thread.Sleep)(PollMs);
        }
    }

    /// <summary>
    /// The name of something that changed, or null. Only facts read both times count, so an app too busy to answer
    /// is never mistaken for a change.
    /// </summary>
    public static string? Change(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
    {
        foreach (var (name, value) in after)
            if (before.TryGetValue(name, out var old) && !string.Equals(old, value, StringComparison.Ordinal)) return name;
        return null;
    }
}
