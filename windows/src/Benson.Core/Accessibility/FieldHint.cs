using Benson.Core.Brain;

namespace Benson.Core.Accessibility;

/// <summary>
/// What a field shows in grey while nothing is in it: "dd/mm/yyyy", "0.00", "such as Oslo". Who knows it writes "04" where it
/// says "mm", and not "April". It is told as a hint and never as what the field holds.
/// </summary>
public static class FieldHint
{
    /// <summary>What is longer explains something, and does not show how it is written.</summary>
    private const int Longest = 40;

    /// <summary>The hint as the model is told it. Null when it says nothing, or no more than the name of the field.</summary>
    public static string? Of(string? shown, string name)
    {
        string hint = string.Join(' ', ControlTree.Clean(shown ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return hint.Length is > 0 and <= Longest && !hint.Contains('"') && hint.Any(char.IsLetterOrDigit) && NameMatching.Fit(hint, name) < NameFit.Inside ? hint : null;
    }

    /// <summary>
    /// Whether a number field that says 0 has nothing in it, as one box of a date or a week in a browser does. Its hint then
    /// has one sign for each digit, in any language: "mm", "yyyy", "--". "Children" beside a counter is no such hint, and a
    /// real zero is written "00" there.
    /// </summary>
    public static bool IsEmpty(string? number, string? shown) =>
        number?.Trim() == "0" && shown?.Trim().ToLowerInvariant() is { Length: > 0 and <= 5 } mask && !char.IsDigit(mask[0]) && mask.All(c => c == mask[0]);
}
