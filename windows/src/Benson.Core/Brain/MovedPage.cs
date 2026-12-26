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
    /// For a step that goes to a bare point of the picture. A control is found again where it is now, and so is what
    /// opening, typing and pressing by name go to.
    /// </summary>
    public const string Skipped = $"not done, {Marker}. Aim again from the new screenshot";

    public static bool WasSkipped(IEnumerable<string> results) => results.Any(r => r.Contains(Marker, StringComparison.Ordinal));
}
