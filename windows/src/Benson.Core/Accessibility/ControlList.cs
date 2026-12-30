using Benson.Core.Brain;
using Benson.Core.Models;

namespace Benson.Core.Accessibility;

/// <summary>What the model hears of a window that has more controls than fit in its list.</summary>
public static class ControlList
{
    /// <summary>So many controls get a line of their own: what it is, what it holds and where it is.</summary>
    public const int Lines = 120;

    /// <summary>So many controls are read, and a step can press each of them by its name.</summary>
    public const int Most = 500;

    private const int MostNames = 250;
    private const int LongestName = 60;

    /// <summary>
    /// A name as it is told to the model. A long one ends in "…", so that it can be seen that it goes on, and so that a
    /// press by it finds the control (<see cref="NameMatching.IsCutOff"/>).
    /// </summary>
    public static string Short(string name) => Cut(name, LongestName);

    private static string Cut(string name, int most) =>
        name.Length <= most ? name : name[..(char.IsHighSurrogate(name[most - 2]) ? most - 2 : most - 1)] + "…";

    /// <summary>Names to choose between. Where the beginning does not tell them apart, the model gets more of them.</summary>
    public static List<string> ToChoose(IEnumerable<string> names)
    {
        List<string> all = [.. names.Distinct(StringComparer.Ordinal)], told = [.. all.Select(Short).Distinct(StringComparer.Ordinal)];
        return told.Count == all.Count ? told : [.. all.Select(n => Cut(n, 3 * LongestName))];
    }

    /// <summary>
    /// An open menu stays, because it is what the next step is about. So does what can be written in or chosen from: in a
    /// picture an empty box says nothing about itself, and it often sits deep in a window and so comes last. What cannot be
    /// used now goes first. The order stays as it was.
    /// </summary>
    public static List<T> Fit<T>(IReadOnlyList<T> all, int most, Func<T, (string Role, bool IsUsable, bool IsOnTop)> about)
    {
        if (all.Count <= most) return [.. all];
        var keep = all.Select((item, at) => (at, about: about(item)))
            .OrderBy(c => c.about.IsOnTop ? 0 : c.about.Role is "Edit" or "ComboBox" or "Spinner" or "Slider" or DateField.Role ? 1 : c.about.IsUsable ? 2 : 3)
            .Take(most).Select(c => c.at).Order().ToList();
        return [.. keep.Select(at => all[at])];
    }

    /// <summary>The controls that get a line of their own.</summary>
    public static List<AXNodeSnapshot> InFull(IReadOnlyList<AXNodeSnapshot> all, int lines = Lines) =>
        Fit(all, lines, n => (n.Role, n.CanBeUsed && !n.IsCovered, n.InPopup && !n.IsCovered && ScreenChange.IsControl(n)));

    /// <summary>The names of the others that can be pressed now, which is all that a press needs. Null when there are none.</summary>
    public static string? ByNameOnly(IReadOnlyList<AXNodeSnapshot> all, IReadOnlyList<AXNodeSnapshot> inFull)
    {
        var told = inFull.Select(n => n.Id).ToHashSet();
        var known = inFull.Select(ScreenReceipt.NameFor).ToHashSet(StringComparer.Ordinal);
        var names = all.Where(n => !told.Contains(n.Id) && ScreenChange.IsControl(n) && n.CanBeUsed && !n.IsCovered)
            .Select(ScreenReceipt.NameFor).Where(n => n.Any(char.IsLetterOrDigit) && !known.Contains(n))
            .Distinct(StringComparer.Ordinal).Take(MostNames).Select(n => $"'{Short(n)}'").ToList();
        return names.Count == 0 ? null : $"MORE CONTROLS IN THIS WINDOW, by name only (`press` finds them): {string.Join(", ", names)}";
    }
}
