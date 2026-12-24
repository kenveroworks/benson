using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// The user scrolled while Benson was working. The work goes on; only a step aimed at a place in a picture taken before
/// that is not carried out, as something else is there now.
/// </summary>
internal static class MovedPage
{
    private const string Marker = "the user scrolled after this picture was taken";

    public const string Note =
        "The user had the page scrolled while you worked. Carry on from what is on screen now, and do not scroll back.";

    /// <summary>
    /// Steps that go to a point or a numbered element of the picture they were planned on. Opening, typing, keys and
    /// pressing by name find their target when they run.
    /// </summary>
    public static bool AimsAtPicture(ActionStep step) =>
        step.Op is "click" or "double_click" or "right_click" or "hover" or "drag" or "ax_press" or "zoom" &&
        (step.Id is not null || (step.X.HasValue && step.Y.HasValue));

    public static string Skipped(ActionStep step) =>
        BatchExecutionPolicy.ResultLine(step.Op, $"Not done, {Marker}. Aim again from the new screenshot.", failed: true);

    public static bool WasSkipped(IEnumerable<string> results) => results.Any(r => r.Contains(Marker, StringComparison.Ordinal));
}
