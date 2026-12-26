using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// Tells the model what its last steps did, as seen by Benson: what came, what came and went again, what is gone. Without
/// it the model has to find out by comparing two pictures, and a message that has gone again it never sees at all.
/// </summary>
public static class ScreenReceipt
{
    public const string Heading = "WHAT CHANGED ON SCREEN AFTER THOSE STEPS (seen by Benson): ";
    private const int MaxLength = 60;
    private const int MaxBelow = 30;
    /// <summary>All languages or countries there are fit in.</summary>
    private const int MaxEntries = 300;

    /// <param name="passed">Messages that were there at some moment in between and are not there now.</param>
    public static string Write(ScreenChange change, IReadOnlyCollection<string> passed)
    {
        // What a person would notice first: words on screen, then the buttons that came with them.
        var appeared = change.NewText.Concat(change.Appeared.Select(NameFor)).Where(HasWords).Distinct(StringComparer.Ordinal).ToList();
        var gone = change.Gone.Select(NameFor).Concat(change.GoneText).Where(HasWords).Distinct(StringComparer.Ordinal).ToList();
        var parts = new List<string>();
        if (passed.Count > 0) parts.Add("a message came and went before this picture: " + Quoted([.. passed], 3));
        if (appeared.Count > 0) parts.Add("appeared: " + Quoted(appeared, 6));
        if (gone.Count > 0) parts.Add("gone: " + Quoted(gone, 4));
        var updated = change.Updated.Select(StateOf).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).Take(3).ToList();
        if (updated.Count > 0) parts.Add("changed: " + string.Join(", ", updated));
        return Heading + (parts.Count > 0 ? string.Join("; ", parts) : "nothing yet");
    }

    /// <summary>The page or the open list goes on below the picture. The model may press what is there by name. Null when there is nothing.</summary>
    public static string? Below(IReadOnlyList<AXNodeSnapshot> furtherDown)
    {
        bool isList = furtherDown.Any(n => n.IsOutOfView);
        var names = furtherDown.Select(NameFor).Where(HasWords).Distinct(StringComparer.Ordinal).Take(isList ? MaxEntries : MaxBelow).ToList();
        return names.Count == 0 ? null
            : (isList ? $"MORE IN THE OPEN LIST, by name only ({furtherDown.Count} entries; `press` chooses one, also when it is out of view): "
                : $"FURTHER DOWN THE PAGE, not in the picture ({furtherDown.Count} controls; `press` scrolls to them): ") + string.Join(", ", names.Select(n => $"'{Short(n)}'"));
    }

    /// <summary>What to call a control: its name, or what it holds.</summary>
    public static string NameFor(AXNodeSnapshot n) => n.Title.Trim().Length > 0 ? n.Title.Trim() : (n.Value ?? string.Empty).Trim();

    private static bool HasWords(string s) => s.Any(char.IsLetterOrDigit);

    private static string StateOf(AXNodeSnapshot n)
    {
        string name = NameFor(n);
        if (!HasWords(name)) return string.Empty;
        if (n.Value is { Length: > 0 } value && value != name) return $"'{Short(name)}' is now {(value is "on" or "off" ? value : $"\"{Short(value)}\"")}";
        if (n.IsEnabled is { } usable) return $"'{Short(name)}' is now {(n.IsSelected == true ? "selected" : n.IsExpanded == true ? "open" : usable ? "available" : "greyed out")}";
        return $"'{Short(name)}' changed";
    }

    private static string Quoted(IReadOnlyList<string> names, int atMost) =>
        string.Join(", ", names.Take(atMost).Select(n => $"'{Short(n)}'")) + (names.Count > atMost ? $" and {names.Count - atMost} more" : string.Empty);

    private static string Short(string s)
    {
        s = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return s.Length <= MaxLength ? s : s[..MaxLength];
    }
}
