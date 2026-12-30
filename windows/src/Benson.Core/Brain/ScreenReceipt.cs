using System.Globalization;
using Benson.Core.Accessibility;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// Tells the model what its last steps did, as seen by Benson: what came, what came and went again, what is gone. Without
/// it the model has to find out by comparing two pictures, and a message that has gone again it never sees at all.
/// </summary>
public static class ScreenReceipt
{
    public const string Heading = "WHAT CHANGED ON SCREEN AFTER THOSE STEPS (seen by Benson): ";
    private const int MaxOnPage = 30;
    /// <summary>What is above has been on screen before, so a few names of it do when there is more below.</summary>
    private const int FewAbove = 10;
    /// <summary>All languages or countries there are fit in.</summary>
    private const int MaxEntries = 300;

    /// <param name="passed">Messages that were there at some moment in between and are not there now.</param>
    /// <param name="title">What the window was called and is called now. That is told when it is all that has changed, as after saving in some editors.</param>
    public static string Write(ScreenChange change, IReadOnlyCollection<string> passed, (string Was, string Now) title = default)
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
        if (parts.Count == 0 && title is ({ } was, { } now) && was != now && HasWords(now)) parts.Add($"only the window's title: it was \"{Short(was)}\" and is \"{Short(now)}\" now");
        return Heading + (parts.Count > 0 ? string.Join("; ", parts) : "nothing yet");
    }

    /// <summary>The page or the open list goes on outside the picture. The model may press what is there by name. Null when there is nothing.</summary>
    public static string? OutsideThePicture(IReadOnlyList<AXNodeSnapshot> rest)
    {
        if (rest.Any(n => n.IsOutOfView)) return Line("MORE IN THE OPEN LIST, by name only ({0} entries; `press` chooses one, also when it is out of view): ", rest, NamesOf(rest, MaxEntries));
        List<AXNodeSnapshot> below = [.. rest.Where(n => !n.IsAbove)], above = [.. rest.Where(n => n.IsAbove)];
        var down = NamesOf(below, MaxOnPage);
        string? further = Line("FURTHER DOWN THE PAGE, not in the picture ({0} controls; `press` scrolls to them): ", below, down);
        string? up = Line("FURTHER UP THE PAGE, not in the picture ({0} controls; `press` scrolls to them): ", above, NamesOf(above, Math.Max(FewAbove, MaxOnPage - down.Count)));
        return further is null ? up : up is null ? further : $"{further}\n{up}";
    }

    private static List<string> NamesOf(IEnumerable<AXNodeSnapshot> nodes, int atMost) => [.. nodes.Select(NameFor).Where(HasWords).Distinct(StringComparer.Ordinal).Take(atMost)];

    private static string? Line(string heading, IReadOnlyCollection<AXNodeSnapshot> of, List<string> names) =>
        names.Count == 0 ? null : string.Format(CultureInfo.InvariantCulture, heading, of.Count) + string.Join(", ", names.Select(n => $"'{Short(n)}'"));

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

    private static string Short(string s) => ControlList.Short(string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
}
