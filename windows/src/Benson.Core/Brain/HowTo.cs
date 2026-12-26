using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// A quick reply likes to explain how something is done, or to promise it, when Benson could just do it. The model says
/// itself that it is about to (<c>tells_how</c>). Before the user hears that, it is thought about once. When somebody wants to learn it, or
/// when it cannot be undone, it stays with the words, and those are ready by then.
/// </summary>
public static class HowTo
{
    /// <summary>The words themselves are left out: they can come from a page, and this is Benson speaking.</summary>
    public const string Note =
        "BENSON: You were about to tell the user how this is done instead of doing it. Do it yourself now. " +
        "Only when they said that they want to learn it or do it themselves, or when it cannot be undone, costs money or reaches other people, " +
        "open and change nothing: reply with no actions and an empty `say`, and they hear the words you had ready.";

    /// <summary>Nothing but words that tell how it is done.</summary>
    public static bool IsAll(ModelPlanResponse plan) =>
        plan is { TellsHow: true, Actions.Count: 0, Ignore: false, SleepListening: false, NeedScreenshot: false } &&
        plan.Annotate is not { Count: > 0 } && !string.IsNullOrWhiteSpace(plan.Say);
}
