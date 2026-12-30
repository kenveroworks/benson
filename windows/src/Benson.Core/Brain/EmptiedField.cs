namespace Benson.Core.Brain;

/// <summary>What is left in a field that was emptied.</summary>
public static class EmptiedField
{
    /// <summary>
    /// Whether that is the old text or a part of it. An editor can say what it is for once it is empty, and a counter goes
    /// back to zero.
    /// </summary>
    public static bool IsOld(string left, string? was, bool isNumber)
    {
        left = left.Trim();
        if (left.Length == 0 || was?.Contains(left, StringComparison.Ordinal) != true) return false;
        return !isNumber || left.Any(c => char.IsDigit(c) && char.GetNumericValue(c) > 0);
    }

    /// <param name="left">What the field says now. Null when it does not tell.</param>
    public static (bool Ok, string Detail) Told(string field, string? was, string? left, bool isNumber) => left?.Trim() switch
    {
        null => (true, $"emptied {field}. What is in it now cannot be read"),
        "" => (true, $"{field} is empty now"),
        var rest => IsOld(rest, was, isNumber) ? (false, $"{field} still holds '{rest}'") : (true, $"emptied {field}, which shows '{rest}' now")
    };
}
