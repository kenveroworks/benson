using System.Text;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <param name="Fit"><see cref="NameFit.Same"/>, or <see cref="NameFit.Part"/> or <see cref="NameFit.Longer"/> when a shortened name was allowed.</param>
/// <param name="Rivals">Every control that answers just as well, the chosen one first. Nested parts of one control count once.</param>
public sealed record TargetMatch(AXNodeSnapshot Node, NameFit Fit, IReadOnlyList<AXNodeSnapshot> Rivals)
{
    /// <summary>How many other controls answer just as well.</summary>
    public int Ties => Rivals.Count - 1;
}

public sealed record SnapTargetResult(AXNodeSnapshot Node, PointD Point, double Distance);

/// <summary>
/// Pure target resolution across UIA/AX snapshots and OCR text targets:
/// - Resolves <c>press</c> by visible <c>target</c>/<c>label</c>, <c>role</c>, and spatial <c>near</c> anchor
/// - Refuses stale remembered centers when hit-testing shows a different control took the spot
/// - Snaps near-miss clicks within tolerance onto the nearest interactive control
/// </summary>
public static partial class TargetResolver
{
    /// <summary>Lowest score at which text on screen counts as naming something: it holds the words asked for.</summary>
    public const int MinimumScore = 40;

    public const int MaxSoMBadges = 40;

    /// <summary>A field no higher than this holds one line.</summary>
    public const int OneLineHeight = 48;

    private static readonly HashSet<string> InteractiveRoles = new(StringComparer.Ordinal)
    {
        "button", "link", "hyperlink", "checkbox", "radiobutton", "popupbutton", "menubutton", "menuitem",
        "menubaritem", "splitbutton", "textfield", "textarea", "searchfield", "securetextfield", "edit",
        "combobox", "switch", "slider", "tab", "tabbutton", "tabitem", "disclosuretriangle", "incrementor",
        "spinner", "datetimearea", "segment", "cell", "row", "listitem", "treeitem", "dataitem", "toolbarbutton"
    };

    private static readonly Dictionary<string, string[]> RoleSynonyms = new(StringComparer.Ordinal)
    {
        ["button"] = ["button", "popupbutton", "menubutton", "toolbarbutton", "tabbutton", "disclosuretriangle", "splitbutton"],
        ["link"] = ["link", "hyperlink"],
        ["hyperlink"] = ["hyperlink", "link"],
        ["field"] = ["textfield", "textarea", "searchfield", "combobox", "securetextfield", "edit", "datetimearea"],
        ["input"] = ["textfield", "textarea", "searchfield", "combobox", "securetextfield", "edit", "datetimearea"],
        ["textfield"] = ["textfield", "textarea", "searchfield", "combobox", "edit"],
        ["edit"] = ["edit", "textfield", "textarea", "searchfield", "combobox"],
        ["text"] = ["textfield", "textarea", "statictext", "edit", "text"],
        ["search"] = ["searchfield", "textfield", "edit"],
        ["checkbox"] = ["checkbox", "switch"],
        ["switch"] = ["switch", "checkbox"],
        ["toggle"] = ["switch", "checkbox"],
        ["radio"] = ["radiobutton"],
        ["tab"] = ["tab", "tabbutton", "tabitem", "radiobutton"],
        ["menu"] = ["menuitem", "menubutton", "menubaritem", "popupbutton", "splitbutton"],
        ["menuitem"] = ["menuitem"],
        ["row"] = ["row", "cell", "listitem", "treeitem", "dataitem"],
        ["slider"] = ["slider"]
    };

    public static string NormalizedRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role))
            return string.Empty;

        var sb = new StringBuilder(role.Length);
        foreach (char c in role)
        {
            if (char.IsLetter(c))
                sb.Append(char.ToLowerInvariant(c));
        }

        var low = sb.ToString();
        if (low.StartsWith("ax", StringComparison.Ordinal) && low.Length > 2)
            low = low[2..];
        else if (low.StartsWith("controltype", StringComparison.Ordinal) && low.Length > "controltype".Length)
            low = low["controltype".Length..];
        else if (low.StartsWith("uia", StringComparison.Ordinal) && low.Length > 3)
            low = low[3..];
        if (low.EndsWith("controltype", StringComparison.Ordinal) && low.Length > "controltype".Length)
            low = low[..^"controltype".Length];
        return low;
    }

    public static bool IsInteractive(string? role) =>
        InteractiveRoles.Contains(NormalizedRole(role));

    /// <summary>Something that is on or off, and that a second press would set back. Some apps list a switch as a button that says "on".</summary>
    public static bool IsSwitch(AXNodeSnapshot node) =>
        NormalizedRole(node.Role) is "checkbox" or "switch" or "togglebutton" || (NormalizedRole(node.Role) == "button" && OnOrOff(node.Value) is not null);

    public static bool? OnOrOff(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "on" or "true" or "checked" or "1" => true,
        "off" or "false" or "unchecked" or "0" => false,
        _ => null
    };

    /// <summary>A control that holds something the user can set: a field, a switch, a list, an amount.</summary>
    public static bool HoldsAChoice(AXNodeSnapshot node) =>
        IsTextField(node.Role) || IsSwitch(node) || (NormalizedRole(node.Role) == "menubutton" && node.Value is not null) || NormalizedRole(node.Role) is "combobox" or "popupbutton" or "radiobutton" or "slider" or "spinner" or "stepper" or "incrementor" or "datetimearea";

    /// <summary>A control that takes typed text as soon as it has the keyboard.</summary>
    public static bool IsTextField(string? role) => NormalizedRole(role) is "edit" or "textfield" or "textarea" or "searchfield";

    /// <summary>A field for a number. It takes typed text too, but only what it likes.</summary>
    public static bool IsNumberField(string? role) => NormalizedRole(role) is "spinner" or "stepper" or "incrementor";

    public static bool IsTab(string? role) => NormalizedRole(role) is "tab" or "tabbutton" or "tabitem";

    public static bool TakesTyping(string? role) => IsTextField(role) || IsNumberField(role);

    /// <summary>The ladder for text read from a picture and for finding what `near` names.</summary>
    public static int TextScore(string? label, string? candidate) => NameMatching.Fit(label, candidate) switch
    {
        NameFit.Same => 100,
        NameFit.Part => 80,
        NameFit.Longer => 70,
        NameFit.Inside => 55,
        NameFit.PartOfAsked => 35,
        _ => 0
    };

    /// <summary>Stands for every role that holds something the user can set. For a step that sets a value and names no role.</summary>
    public const string RoleWithValue = "value";

    private static bool RoleMatches(string wanted, AXNodeSnapshot node)
    {
        var want = NormalizedRole(wanted);
        if (want.Length == 0)
            return true;
        if (want == RoleWithValue)
            return HoldsAChoice(node);
        var have = NormalizedRole(node.Role);
        if (have == want || have.Contains(want, StringComparison.Ordinal))
            return true;
        return RoleSynonyms.TryGetValue(want, out var synonyms) && synonyms.Contains(have, StringComparer.Ordinal);
    }

    /// <summary>
    /// The control called <paramref name="label"/>: only one with that very name. When none has it and
    /// <paramref name="orLonger"/> is set, one whose name has it as a whole part or begins with it will do; that is for a
    /// name shortened by someone who has the screen in front of them. For a tab its whole part will always do: it is called
    /// like its page, and the browser writes more behind that. <paramref name="role"/> and <paramref name="near"/> choose between
    /// several of one name, and then how it is written. Whoever presses has to check <see cref="TargetMatch.Ties"/> and whether it is greyed out.
    /// </summary>
    public static TargetMatch? BestMatch(
        string? label,
        IReadOnlyList<AXNodeSnapshot> elements,
        string? role = null,
        string? near = null,
        bool orLonger = false)
    {
        if (string.IsNullOrWhiteSpace(label) || elements is null || elements.Count == 0)
            return null;

        var fit = NameFit.Same;
        var called = Called(label, elements, fit);
        if (called.Count == 0) called = [.. Called(label, elements, fit = NameFit.Part).Where(n => orLonger || IsTab(n.Role))];
        if (called.Count == 0 && orLonger) called = Called(label, elements, fit = NameFit.Longer);
        if (called.Count == 0)
            return null;
        called = FieldsOfWords(called, label, role, elements, orLonger) ?? called;
        return BestOf(called, fit, label, elements, role, near);
    }

    /// <summary>
    /// For a name that nothing is called: the control whose name differs from it in signs alone, see
    /// <see cref="NameMatching.DiffersOnlyInSigns"/>. It counts like a longer name, because the very name may still come.
    /// </summary>
    public static TargetMatch? DifferingInSigns(string label, IReadOnlyList<AXNodeSnapshot> elements, string? role = null, string? near = null)
    {
        var called = elements.Where(n => n is { W: > 0, H: > 0 } && IsInteractive(n.Role) && NameMatching.DiffersOnlyInSigns(label, n.Title)).ToList();
        return called.Count > 0 ? BestOf(called, NameFit.Longer, label, elements, role, near) : null;
    }

    private static TargetMatch BestOf(List<AXNodeSnapshot> called, NameFit fit, string label, IReadOnlyList<AXNodeSnapshot> elements, string? role, string? near)
    {
        var anchor = PlaceOf(near, elements);
        // What was asked for comes first, then what can be pressed at all, then the nearest, then what nothing lies over. A
        // greyed-out one only gives way to another in the same place: the "Delete" of the next row is not what was asked for.
        var ranked = called
            .Select(node => (
                Node: node,
                Kind: (string.IsNullOrWhiteSpace(role) || RoleMatches(role, node) ? 2 : 0) + (IsInteractive(node.Role) ? 1 : 0),
                Away: anchor is { } at ? Math.Round(DistanceFrom(at, node)) : 0,
                node.IsCovered,
                Usable: node.CanBeUsed,
                AsWritten: IsAsWritten(label, node)))
            .OrderByDescending(x => x.Kind).ThenBy(x => x.Away).ThenBy(x => x.IsCovered).ThenByDescending(x => x.Usable).ThenByDescending(x => x.AsWritten).ThenBy(x => x.Node.Y).ThenBy(x => x.Node.X)
            .ToList();
        var first = ranked[0];
        var rivals = WithoutNested(ranked.Where(x => x.Kind == first.Kind && x.Away == first.Away && x.IsCovered == first.IsCovered && x.Usable == first.Usable && x.AsWritten == first.AsWritten).Select(x => x.Node));
        return new TargetMatch(rivals[0], fit, rivals);
    }

    /// <summary>
    /// The option that a name means in a menu or list that is open. Nobody can know its exact words before it shows, so it
    /// may be called something longer ("4 guests" for "4", "January 12" for "12"), or be the same date or time written
    /// another way ("15:00" for "3:00 PM"). Several that answer are all told.
    /// </summary>
    /// <param name="anywhere">The words may stand anywhere in it. Without it only a number may, because "Turn off sound" is not "Sound".</param>
    /// <param name="role">Chooses between a field and the text or button of the same name next to it.</param>
    public static TargetMatch? OptionCalled(string name, IReadOnlyList<AXNodeSnapshot> offered, bool anywhere = false, string? role = null)
    {
        bool isNumber = name.Any(char.IsDigit) && !name.Any(char.IsLetter);
        foreach (var fit in (ReadOnlySpan<NameFit>)[NameFit.Same, NameFit.Part, NameFit.Longer, NameFit.Inside])
        {
            if (fit == NameFit.Inside && !anywhere && !isNumber) break;
            var called = offered.Where(n => NameMatching.Fits(name, n.Title, fit)).ToList();
            // A field and the words in front of it are often called the same. The words are not what is meant.
            Prefer(called, n => IsInteractive(n.Role));
            called = FieldsOfWords(called, name, role, offered, orLonger: true) ?? called;
            if (!string.IsNullOrWhiteSpace(role)) Prefer(called, n => RoleMatches(role, n));
            Prefer(called, n => IsAsWritten(name, n));
            if (WithoutNested(called) is { Count: > 0 } options) return new TargetMatch(options[0], fit, options);
        }
        // The same date or time in other words. One that only the rest of the list can settle is no more than a guess.
        if (anywhere && ListDates.Choose(name, [.. offered.Select(n => n.Title)]) is { } same)
        {
            var called = offered.Where(n => n.Title == offered[same.Index].Title).ToList();
            Prefer(called, n => IsInteractive(n.Role));
            var options = WithoutNested(called);
            return new TargetMatch(options[0], same.IsCertain ? NameFit.Same : NameFit.Inside, options);
        }
        return null;
    }

    /// <summary>
    /// A value is for a field, and never for the words in front of it. Those can have the very name that was asked for while
    /// the field is called something longer: a browser adds the hint under the words to its name. Null when it is not like that.
    /// </summary>
    /// <param name="orLonger">Such a name will do anyway. Without it nobody has looked at this screen, so the words have to stand at the field.</param>
    private static List<AXNodeSnapshot>? FieldsOfWords(List<AXNodeSnapshot> called, string name, string? role, IReadOnlyList<AXNodeSnapshot> elements, bool orLonger)
    {
        // What is called "document" is a letter that is being written.
        if (called.Count == 0 || NormalizedRole(role) is not (RoleWithValue or "field") || called.Exists(n => IsInteractive(n.Role) || NormalizedRole(n.Role) == "document")) return null;
        foreach (var fit in (ReadOnlySpan<NameFit>)[NameFit.Part, NameFit.Longer])
        {
            var fields = elements.Where(n => n is { W: > 0, H: > 0 } && HoldsAChoice(n) && RoleMatches(role!, n) && NameMatching.Fit(name, n.Title) == fit).ToList();
            if (fields.Exists(field => orLonger || called.Exists(words => LabelBeside.Belong(words, field)))) return fields;
        }
        return null;
    }

    /// <summary>Called exactly that, down to the last sign: a dialog can have "Font Color" over a group and "Font color:" in it.</summary>
    private static bool IsAsWritten(string name, AXNodeSnapshot node) => string.Equals(name.Trim(), node.Title.Trim(), StringComparison.Ordinal);

    private static void Prefer(List<AXNodeSnapshot> nodes, Predicate<AXNodeSnapshot> better)
    {
        if (nodes.Exists(better)) nodes.RemoveAll(n => !better(n));
    }

    /// <summary>
    /// The control that words on screen are a part of: the "Choose a date" that a closed list shows is that list. A row, a
    /// cell and a page of text hold more than one thing, so they do not count.
    /// </summary>
    public static AXNodeSnapshot? ControlAround(AXNodeSnapshot words, IReadOnlyList<AXNodeSnapshot> elements) =>
        elements.Where(n => IsInteractive(n.Role) && n is { W: > 0, H: > 0 } && n.Frame.Contains(words.Center) && !(IsTextField(n.Role) && n.H > OneLineHeight) &&
                            NormalizedRole(n.Role) is not ("row" or "cell" or "listitem" or "treeitem" or "dataitem" or "slider"))
            .MinBy(n => (long)n.W * n.H);

    /// <summary>
    /// Controls whose name fits like that. A field without a name is known by what it holds ("Type a message"). A name that
    /// was cut off at its end has a longer one, also where it was cut in the middle of a word.
    /// </summary>
    private static List<AXNodeSnapshot> Called(string label, IReadOnlyList<AXNodeSnapshot> elements, NameFit fit)
    {
        var byTitle = elements.Where(el => el is { W: > 0, H: > 0 } && NameMatching.Fits(label, el.Title, fit)).ToList();
        return byTitle.Count > 0 || fit != NameFit.Same
            ? byTitle
            : elements.Where(el => el is { W: > 0, H: > 0 } && NameMatching.Fit(label, el.Value) == fit).ToList();
    }

    /// <summary>The names on screen that share a word with <paramref name="label"/>, for telling the model what is there instead.</summary>
    public static List<string> SimilarNames(string label, IReadOnlyList<AXNodeSnapshot> elements, int atMost = 6)
    {
        var words = WordsOf(label);
        return elements
            .Where(el => el.W > 0 && el.H > 0 && IsInteractive(el.Role) && el.Title.Length > 0)
            .Select(el => (el.Title, Shared: WordsOf(el.Title).Count(words.Contains)))
            .Where(x => x.Shared > 0)
            .OrderByDescending(x => x.Shared)
            .Select(x => ControlList.Short(x.Title))
            .Distinct(StringComparer.Ordinal)
            .Take(atMost)
            .ToList();

        static HashSet<string> WordsOf(string text) =>
            NameMatching.Plain(text).Split([' ', '-', '/', ',', '(', ')'], StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The text that <paramref name="near"/> names is there, so it can choose between controls of one name.</summary>
    public static bool IsOnScreen(string? near, IReadOnlyList<AXNodeSnapshot> elements) => PlaceOf(near, elements) is not null;

    private static PointD? PlaceOf(string? near, IReadOnlyList<AXNodeSnapshot> elements)
    {
        PointD? place = null;
        var best = NameFit.PartOfAsked;
        foreach (var el in string.IsNullOrWhiteSpace(near) ? [] : elements)
        {
            var fit = (NameFit)Math.Max((int)NameMatching.Fit(near, el.Title), (int)NameMatching.Fit(near, el.Value));
            if (fit <= best) continue;
            best = fit;
            place = el.Center;
        }
        return place;
    }

    /// <summary>The one of <paramref name="nodes"/> beside the text <paramref name="near"/>. Null when that text is not there, or two are as near.</summary>
    internal static AXNodeSnapshot? Beside(string near, IReadOnlyList<AXNodeSnapshot> nodes, IReadOnlyList<AXNodeSnapshot> elements)
    {
        static NameFit FitOf(string near, AXNodeSnapshot el) => (NameFit)Math.Max((int)NameMatching.Fit(near, el.Title), (int)NameMatching.Fit(near, el.Value));
        var fits = elements.Select(el => (Fit: FitOf(near, el), el.Center)).Where(static x => x.Fit > NameFit.PartOfAsked).ToList();
        if (fits.Count == 0) return null;
        var best = fits.Max(static x => x.Fit);
        var ranked = nodes.Select(n => (Node: n, Away: fits.Where(x => x.Fit == best).Min(x => DistanceFrom(x.Center, n)))).OrderBy(static x => x.Away).ToList();
        return ranked.Count > 1 && ranked[1].Away <= ranked[0].Away ? null : ranked[0].Node;
    }

    /// <summary>
    /// How far a control is from a piece of text. In the same row it is close, however wide the window is: the "Edit"
    /// at the far right belongs to the name at the far left.
    /// </summary>
    private static double DistanceFrom(PointD anchor, AXNodeSnapshot node)
    {
        double dx = node.Center.X - anchor.X, dy = node.Center.Y - anchor.Y;
        return Math.Abs(dy) <= Math.Max(node.H * 0.5, 8) ? Math.Abs(dx) / 10 : double.Hypot(dx, dy);
    }

    /// <summary>
    /// A row, its cell and the link in it often carry the same name in the same place. They are one thing to press, the
    /// innermost one, and not a choice between three.
    /// </summary>
    private static List<AXNodeSnapshot> WithoutNested(IEnumerable<AXNodeSnapshot> nodes)
    {
        var kept = new List<AXNodeSnapshot>();
        foreach (var node in nodes)
        {
            int same = kept.FindIndex(k => k.Title == node.Title && (k.Frame.Contains(node.Center) || node.Frame.Contains(k.Center)));
            if (same < 0) kept.Add(node);
            else if ((long)node.W * node.H < (long)kept[same].W * kept[same].H) kept[same] = node;
        }
        return kept;
    }

    /// <summary>Where the text named by <paramref name="near"/> is, from the text read on screen or the UIA/AX nodes.</summary>
    public static PointD? NearAnchor(
        string? near,
        IReadOnlyList<OcrTextTarget> ocrTargets,
        IReadOnlyList<AXNodeSnapshot>? axAnchors = null)
    {
        var nearText = (near ?? string.Empty).Trim();
        PointD? anchor = null;
        if (nearText.Length > 0)
        {
            int bestAnchorScore = 0;
            foreach (var target in ocrTargets)
            {
                int s = TextScore(nearText, target.Text);
                if (s > bestAnchorScore)
                {
                    bestAnchorScore = s;
                    anchor = target.Center;
                }
            }
            if (axAnchors is not null)
            {
                foreach (var el in axAnchors)
                {
                    int s = Math.Max(TextScore(nearText, el.Title), TextScore(nearText, el.Value));
                    if (s > bestAnchorScore)
                    {
                        bestAnchorScore = s;
                        anchor = el.Center;
                    }
                }
            }
            if (bestAnchorScore < MinimumScore)
                anchor = null;
        }
        return anchor;
    }

    /// <summary>
    /// Moves a click landing just outside an interactive element (within <paramref name="tolerance"/> logical px)
    /// onto that element. Returns null if the point is already inside a control or not near any.
    /// </summary>
    public static SnapTargetResult? SnapTarget(
        PointD point,
        IReadOnlyList<AXNodeSnapshot> elements,
        double tolerance = 10.0)
    {
        if (elements is null || elements.Count == 0 || tolerance < 0)
            return null;

        AXNodeSnapshot? bestNode = null;
        double bestDist = double.PositiveInfinity;

        foreach (var el in elements)
        {
            if (el.W <= 0 || el.H <= 0 || !IsInteractive(el.Role))
                continue;

            var rect = el.Frame;
            if (rect.Contains(point))
                return null;

            double dx = Math.Max(Math.Max(rect.Left - point.X, 0.0), point.X - rect.Right);
            double dy = Math.Max(Math.Max(rect.Top - point.Y, 0.0), point.Y - rect.Bottom);
            double d = double.Hypot(dx, dy);
            if (d <= tolerance && d < bestDist)
            {
                bestNode = el;
                bestDist = d;
            }
        }

        if (bestNode is null)
            return null;

        var targetRect = bestNode.Frame;
        double insetX = Math.Min(3.0, targetRect.Width / 4.0);
        double insetY = Math.Min(3.0, targetRect.Height / 4.0);
        var inner = targetRect.InsetBy(insetX, insetY);
        var snapped = new PointD(
            Math.Clamp(point.X, inner.Left, inner.Right),
            Math.Clamp(point.Y, inner.Top, inner.Bottom));

        return new SnapTargetResult(bestNode, snapped, bestDist);
    }

    /// <summary>
    /// Refuses stale remembered centers when live hit-testing shows a different control now occupies the spot.
    /// </summary>
    public static bool CachedCenterStillMatches(
        string? snapshotRole,
        string? snapshotTitle,
        string? hitRole,
        string? hitTitle)
    {
        var wanted = (snapshotTitle ?? string.Empty).Trim().ToLowerInvariant();
        var found = (hitTitle ?? string.Empty).Trim().ToLowerInvariant();
        if (wanted.Length > 0)
        {
            if (found.Length == 0)
                return false;
            return wanted == found
                || wanted.Contains(found, StringComparison.Ordinal)
                || found.Contains(wanted, StringComparison.Ordinal);
        }
        return NormalizedRole(snapshotRole) == NormalizedRole(hitRole);
    }

    public static string MissingPointerTargetDetail(ActionStep action) =>
        action.Id is { } id
            ? $"element #{id} is not on the screen. Use a number from the current list, a name, or x/y."
            : "missing x/y (or an element id)";

    public static string TypedDetail(int charCount, string? focusName) =>
        string.IsNullOrEmpty(focusName)
            ? $"typed {charCount} chars"
            : $"typed {charCount} chars into {focusName}";

    /// <summary>
    /// Numbered Set-of-Mark badges for custom (non-Claude) models, restricted to interactive controls &gt;= 8x8.
    /// </summary>
    public static List<SoMBadge> BuildSoMBadges(AccessibilitySnapshot desktop, bool enabled = false)
    {
        if (!enabled || desktop is null || desktop.Nodes.Count == 0)
            return [];

        var badges = new List<SoMBadge>();
        foreach (var node in desktop.Nodes)
        {
            if (badges.Count >= MaxSoMBadges)
                break;
            if (node.W >= 8 && node.H >= 8 && IsInteractive(node.Role))
                badges.Add(new SoMBadge(node.Id, node.Frame));
        }
        return badges;
    }

    /// <summary>
    /// Formats OCR hits as click targets in the screenshot's model coordinate space, sorted in reading order.
    /// </summary>
    public static string? FormatOcrTargets(
        IReadOnlyList<OcrHit> hits,
        CapturedFrame frame,
        ModelCoordinateSpace coordinateSpace = ModelCoordinateSpace.Pixels,
        int maxLines = 40)
    {
        if (hits is null || hits.Count == 0 || frame is null)
            return null;

        var targets = new List<OcrTextTarget>(hits.Count);
        foreach (var hit in hits)
            targets.Add(new OcrTextTarget(hit.Text, hit.Frame, hit.Center, hit.Confidence));
        return FormatOcrTargets(targets, frame, coordinateSpace, maxLines);
    }

    public static string? FormatOcrTargets(
        IReadOnlyList<OcrTextTarget> targets,
        CapturedFrame frame,
        ModelCoordinateSpace coordinateSpace = ModelCoordinateSpace.Pixels,
        int maxLines = 40)
    {
        if (targets is null || targets.Count == 0 || frame is null || maxLines <= 0)
            return null;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<(double Y, double X, string Line)>();

        foreach (var target in targets)
        {
            var flat = string.Join(
                " ",
                (target.Text ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
            if (flat.Length < 2 || !frame.LogicalBounds.Contains(target.Center))
                continue;

            var img = frame.ToImagePoint(target.Center.X, target.Center.Y);
            if (!double.IsFinite(img.X) || !double.IsFinite(img.Y))
                continue;

            var (mx, my) = OrchestratorHelpers.ScaleImageToModel(
                img.X,
                img.Y,
                frame.EncodedSize.Width,
                frame.EncodedSize.Height,
                coordinateSpace);
            var coords = OrchestratorHelpers.FormatModelPoint(new PointD(mx, my), coordinateSpace);
            var clipped = flat.Length <= 50 ? flat : flat[..50];
            var line = $"\"{clipped}\" @{coords}";
            if (!seen.Add(line))
                continue;

            entries.Add((target.Center.Y, target.Center.X, line));
        }

        if (entries.Count == 0)
            return null;

        entries.Sort(static (a, b) =>
        {
            if (Math.Abs(a.Y - b.Y) > 4.0)
                return a.Y.CompareTo(b.Y);
            return a.X.CompareTo(b.X);
        });

        int take = Math.Min(maxLines, entries.Count);
        var lines = new string[take];
        for (int i = 0; i < take; i++)
            lines[i] = entries[i].Line;

        return "ON-SCREEN TEXT (read from the screenshot; same coordinates; use these as click targets):\n"
            + string.Join("\n", lines);
    }

    /// <summary>
    /// Short human-readable element label for result lines, for example <c>Button "Send"</c>.
    /// </summary>
    public static string Describe(string? role, string? title, bool redactSecrets = true, int maxTitleLength = 40)
    {
        var cleanRole = (role ?? string.Empty).Trim();
        if (cleanRole.StartsWith("AX", StringComparison.Ordinal) && cleanRole.Length > 2)
            cleanRole = cleanRole[2..];
        else if (cleanRole.StartsWith("ControlType.", StringComparison.OrdinalIgnoreCase) && cleanRole.Length > "ControlType.".Length)
            cleanRole = cleanRole["ControlType.".Length..];

        var safeTitle = redactSecrets ? PrivacyRedactor.RedactText(title) : (title ?? string.Empty);
        var flat = string.Join(" ", safeTitle.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        var shown = flat.Length > maxTitleLength ? flat[..maxTitleLength] + "..." : flat;

        if (cleanRole.Length == 0 && shown.Length == 0) return string.Empty;
        if (shown.Length == 0) return cleanRole;
        if (cleanRole.Length == 0) return $"\"{shown}\"";
        return $"{cleanRole} \"{shown}\"";
    }
}
