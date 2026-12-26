using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// What is different between two readings of the window in front. Controls are told apart by what they are and what they
/// are called, so scrolling or resizing alone brings nothing new.
/// </summary>
/// <param name="Appeared">Controls that were not there before.</param>
/// <param name="Gone">Controls that are no longer there.</param>
/// <param name="NewText">Text outside controls that was not there before.</param>
/// <param name="GoneText">Text outside controls that is no longer there.</param>
/// <param name="Updated">Controls that hold or show something else now: a box that is ticked, a field that is filled.</param>
public sealed record ScreenChange(
    IReadOnlyList<AXNodeSnapshot> Appeared,
    IReadOnlyList<AXNodeSnapshot> Gone,
    IReadOnlyList<string> NewText,
    IReadOnlyList<string> GoneText,
    IReadOnlyList<AXNodeSnapshot> Updated)
{
    /// <summary>This many controls gone at once, with nothing in their place, is a page that is still loading.</summary>
    private const int ManyGone = 3;

    public bool IsEmpty => Appeared.Count + Gone.Count + NewText.Count + GoneText.Count + Updated.Count == 0;

    public static bool IsControl(AXNodeSnapshot node) => TargetResolver.IsInteractive(node.Role);

    public static (string Role, string Title) NameOf(AXNodeSnapshot node) => (TargetResolver.NormalizedRole(node.Role), node.Title);

    /// <param name="ignore">Leaves out what moves by itself: a clock, an advert, a video's time.</param>
    public static ScreenChange Between(AccessibilitySnapshot before, AccessibilitySnapshot now, Func<AXNodeSnapshot, bool>? ignore = null)
    {
        var old = before.Nodes.Where(n => ignore?.Invoke(n) != true).ToList();
        var current = now.Nodes.Where(n => ignore?.Invoke(n) != true).ToList();
        var oldControls = old.Where(IsControl).Select(NameOf).ToHashSet();
        var controls = current.Where(IsControl).Select(NameOf).ToHashSet();
        var oldText = Texts(old);
        var text = Texts(current);

        var updated = new List<AXNodeSnapshot>();
        var known = old.Where(IsControl).GroupBy(IdentityOf).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
        foreach (var n in current)
        {
            if (IsControl(n) && known.TryGetValue(IdentityOf(n), out var was) && NameOf(was) == NameOf(n) &&
                (was.Value ?? string.Empty, was.IsSelected, was.IsExpanded, was.IsEnabled) != (n.Value ?? string.Empty, n.IsSelected, n.IsExpanded, n.IsEnabled))
                updated.Add(n);
        }

        return new ScreenChange(
            [.. current.Where(n => IsControl(n) && !oldControls.Contains(NameOf(n))).DistinctBy(NameOf)],
            [.. old.Where(n => IsControl(n) && !controls.Contains(NameOf(n))).DistinctBy(NameOf)],
            [.. text.Where(t => !oldText.Contains(t))],
            [.. oldText.Where(t => !text.Contains(t))],
            updated);
    }

    /// <summary>
    /// Controls went away and nothing has come in their place: the page is still loading. A menu or dialog that closed
    /// does not count, and in a browser only the page does, because tabs and buttons around it always stay.
    /// </summary>
    public static bool IsStillLoading(AccessibilitySnapshot seen, AccessibilitySnapshot now, Func<AXNodeSnapshot, bool>? ignore = null)
    {
        if (now.IsPrivacyBlocked || seen.IsPrivacyBlocked) return false;
        if (now.IsIncomplete || now.IsPageLoading) return true;
        var before = Inside(seen, ignore);
        var current = Inside(now, ignore);
        if (now.PageFrame is not null && current.Count == 0) return true;

        var had = before.Where(n => IsControl(n) && !n.InPopup).Select(NameOf).ToHashSet();
        var has = current.Where(IsControl).Select(NameOf).ToHashSet();
        int gone = had.Count(x => !has.Contains(x));
        if (gone == 0 || has.Any(x => !had.Contains(x))) return false;
        if (OthersStayed(before.Where(n => IsControl(n) && !n.InPopup && !has.Contains(NameOf(n))), current)) return false;
        if (gone < ManyGone && (had.Count - gone) * 2 >= had.Count) return false;
        var oldText = Texts(before);
        return !Texts(current).Any(t => !oldText.Contains(t));
    }

    /// <summary>
    /// Things only went away or were greyed out, and nothing came: a menu that closed over its command, a page that was
    /// emptied, a dialog that cannot be used while the app works on it. That is half an answer, because what the command
    /// brings comes after it.
    /// </summary>
    /// <param name="isPressed">The control that was pressed. A box that shows its tick is no answer to the list that it empties.</param>
    public static bool OnlyClosed(AccessibilitySnapshot before, AccessibilitySnapshot now, Func<AXNodeSnapshot, bool>? ignore = null, Func<AXNodeSnapshot, bool>? isPressed = null)
    {
        var change = Between(before, now, ignore);
        if (change.IsEmpty || change.BringsAnything || OthersStayed(change.Gone, now.Nodes)) return false;
        bool hasGone = change.Gone.Count + change.GoneText.Count > 0;
        return change.Updated.All(n => n.IsExpanded == false || n.IsEnabled == false || (hasGone && isPressed?.Invoke(n) == true));
    }

    /// <summary>
    /// Some of a column went away and others of it stayed: a list that is shorter now, which is the answer. When the whole
    /// column is gone, its place is empty and something may still come there.
    /// </summary>
    private static bool OthersStayed(IEnumerable<AXNodeSnapshot> gone, IReadOnlyList<AXNodeSnapshot> now) =>
        gone.Any(g => !g.InPopup && now.Any(n => n.Role == g.Role && Math.Abs(n.X - g.X) <= 2 && Math.Abs(n.W - g.W) <= 2 && Math.Abs(n.H - g.H) <= 2));

    public bool BringsAnything => Appeared.Count + NewText.Count > 0;

    /// <summary>
    /// The dialog that was in front has closed, and the window behind it is as it was. What the dialog leads to may still
    /// come: the next one of its kind, or a question.
    /// </summary>
    /// <param name="earlier">Windows as they were when they were last in front.</param>
    public static bool OnlyCameBack(AccessibilitySnapshot before, AccessibilitySnapshot now, IEnumerable<AccessibilitySnapshot> earlier, Func<AXNodeSnapshot, bool>? ignore = null) =>
        !IsSameWindow(before, now) && earlier.LastOrDefault(e => IsSameWindow(e, now)) is { } was && !Between(was, now, ignore).BringsAnything;

    public static bool IsSameWindow(AccessibilitySnapshot a, AccessibilitySnapshot b) => a.Pid == b.Pid && a.WindowTitle == b.WindowTitle;

    private static List<AXNodeSnapshot> Inside(AccessibilitySnapshot s, Func<AXNodeSnapshot, bool>? ignore) =>
        [.. s.Nodes.Where(n => ignore?.Invoke(n) != true && (s.PageFrame is not { } page || page.Contains(n.Center)))];

    private static HashSet<string> Texts(IEnumerable<AXNodeSnapshot> nodes) =>
        nodes.Where(n => !IsControl(n) && n.Title.Trim().Length > 0).Select(n => n.Title.Trim()).ToHashSet(StringComparer.Ordinal);

    /// <summary>One control in two readings: by its key where the system gives one, else by role and name.</summary>
    private static string IdentityOf(AXNodeSnapshot n) => n.Key ?? $"{TargetResolver.NormalizedRole(n.Role)}|{n.Title}";
}
