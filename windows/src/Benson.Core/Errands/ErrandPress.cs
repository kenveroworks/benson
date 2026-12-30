namespace Benson.Core.Errands;

/// <summary>What a press on a control, or Return in a field, does on the page. Its forms and fields say so, and not the words on a button.</summary>
/// <param name="Label">The button that Return presses.</param>
/// <param name="Text">What stands in the fields that it sends.</param>
/// <param name="IsOfSeveral">The search is a form with more than one field.</param>
/// <param name="To">The address that the form goes to. Empty: the page's own, or none is told.</param>
/// <param name="Posts">The form posts, or only a script reads it, and the press does more than look something up.</param>
/// <param name="Form">Tells one form that posts from another. Empty: the page does not say.</param>
/// <param name="Others">What stands in other forms of the page while a plain button is pressed. A script could send that too.</param>
public sealed record ErrandPress(
    string Label = "", string Text = "", bool Sends = false, bool IsSearch = false, bool IsOfSeveral = false, string To = "", bool Posts = false, string Form = "", string Others = "")
{
    /// <summary>What the task had typed and what goes out with this search, by control.</summary>
    internal IReadOnlyList<string> Searched { get; init; } = [];
}
