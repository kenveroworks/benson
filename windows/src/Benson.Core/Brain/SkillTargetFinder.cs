using System.Text;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>What a skill's step acts on: a button, link or field by its name.</summary>
/// <param name="Label">Null means "the text box": a window's only field, which had no name when the skill was made.</param>
public sealed record SkillTarget(string? Label, string? Role = null, string? Near = null);

public abstract record SkillSighting
{
    private SkillSighting() { }
    public sealed record Found(AXNodeSnapshot Node) : SkillSighting;
    /// <summary>Only as text in the picture of the screen, in apps that name nothing.</summary>
    public sealed record OnScreen(string Text) : SkillSighting;
    /// <summary>It is there but greyed out.</summary>
    public sealed record NotReady : SkillSighting;
    public sealed record Several(int Count) : SkillSighting;
    public sealed record Missing : SkillSighting;
}

/// <summary>
/// Finds a skill's target on the screen by its name, and only by its name: "Save" is never satisfied by "Save as template". When
/// the name is gone, the model looks at the screen instead of Benson guessing.
/// </summary>
public static class SkillTargetFinder
{
    public static SkillSighting Find(SkillTarget target, IReadOnlyList<AXNodeSnapshot> elements)
    {
        List<AXNodeSnapshot> visible = [.. elements.Where(static n => n is { W: > 0, H: > 0 })], hits;
        if (target.Label is { } label)
        {
            hits = visible.FindAll(n => IsSame(label, n));
            if (hits.Count == 0) hits = visible.FindAll(n => IsSameWithoutCounts(label, n));
        }
        else
        {
            hits = visible.FindAll(static n => SkillStepBuilder.IsField(n.Role));
            if (hits.Count > 1 && hits.Find(static n => n.IsFocused) is { } focused) hits = [focused];
        }
        if (hits.Count == 0) return new SkillSighting.Missing();
        if (target.Role is { } role and not "text" && hits.FindAll(n => IsSameKind(role, n.Role)) is { Count: > 0 } alike) hits = alike;
        hits = WithoutNested(hits);
        List<AXNodeSnapshot> ready = hits.FindAll(static n => n.CanBeUsed);
        if (ready.Count == 0) return new SkillSighting.NotReady();
        if (ready.Count == 1) return new SkillSighting.Found(ready[0]);
        // Several with that name: the one next to what it was next to before.
        return target is { Near: { } near, Label: not null } && TargetResolver.Beside(near, ready, visible) is { } beside
            ? new SkillSighting.Found(beside) : new SkillSighting.Several(ready.Count);
    }

    internal static string Plain(string text) =>
        string.Join(' ', text.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.', ':', '\u2026', '*');

    /// <summary>A field without a title is known by its placeholder.</summary>
    private static string NameOf(AXNodeSnapshot node) => node.Title is "" or "(unlabeled)" ? node.Value ?? string.Empty : node.Title;

    private static bool IsSame(string label, AXNodeSnapshot node) => Plain(label) is { Length: > 0 } wanted && Plain(NameOf(node)) == wanted;

    private static bool IsSameWithoutCounts(string label, AXNodeSnapshot node)
    {
        string wanted = WithoutCounts(Plain(label));
        return wanted.Any(char.IsLetter) && WithoutCounts(Plain(NameOf(node))) == wanted;
    }

    private static bool IsCounted(string word) => word is
        "unread" or "new" or "notifications" or "notification" or "messages" or "message" or "items" or "item" or "updates" or "pending" or "emails" or "email";

    /// <summary>"Inbox (3)" and "Inbox, 5 unread" are both "inbox". "July 5" stays "july 5".</summary>
    internal static string WithoutCounts(string text)
    {
        var kept = new StringBuilder();
        StringBuilder? inside = null;
        foreach (char c in text)
        {
            if (inside is null && c is '(' or '[') inside = new();
            else if (inside is not null && c is ')' or ']')
            {
                string held = inside.ToString();
                if (!held.All(static h => char.IsDigit(h) || h is '+' or ',' or '.' or 'k')) kept.Append('(').Append(held).Append(')');
                inside = null;
            }
            else (inside ?? kept).Append(c);
        }
        kept.Append(inside);
        List<string> words = [.. kept.ToString().Split([' ', '\t', '\n', '\u00A0', ','], StringSplitOptions.RemoveEmptyEntries)];
        for (int i = 0; i + 1 < words.Count;)
        {
            if (words[i].All(static c => char.IsDigit(c) || c == '+') && IsCounted(words[i + 1])) words.RemoveRange(i, 2);
            else i++;
        }
        return string.Join(' ', words);
    }

    private static readonly HashSet<string>[] Kinds =
    [
        ["button", "popupbutton", "menubutton", "toolbarbutton", "splitbutton", "togglebutton", "pushbutton", "link", "hyperlink", "disclosuretriangle"],
        ["edit", "textfield", "textarea", "searchfield", "combobox", "securetextfield", "passwordtext", "field", "input", "entry", "spinner"],
        ["checkbox", "switch", "radiobutton", "toggle", "togglebutton"],
        ["tab", "tabbutton", "tabitem", "pagetab", "radiobutton"],
        ["menuitem", "menubaritem", "menubutton"],
        ["row", "cell", "listitem", "treeitem", "dataitem", "statictext", "text", "label", "group"]
    ];

    internal static bool IsSameKind(string a, string b)
    {
        string x = TargetResolver.NormalizedRole(a), y = TargetResolver.NormalizedRole(b);
        return x == y || Kinds.Any(k => k.Contains(x) && k.Contains(y));
    }

    /// <summary>A button inside a link of the same name is one thing, not two.</summary>
    internal static List<AXNodeSnapshot> WithoutNested(List<AXNodeSnapshot> nodes)
    {
        if (nodes.Count < 2) return nodes;
        var kept = new List<AXNodeSnapshot>();
        foreach (var node in nodes.OrderBy(static n => (long)n.W * n.H))
        {
            if (!kept.Exists(k => k.X >= node.X - 2 && k.Y >= node.Y - 2 && k.X + k.W <= node.X + node.W + 2 && k.Y + k.H <= node.Y + node.H + 2)) kept.Add(node);
        }
        return kept;
    }

    /// <summary>Whether other controls answer to the name of this one, so that the name alone does not say which is meant.</summary>
    internal static bool IsAmbiguous(AXNodeSnapshot node, IReadOnlyList<AXNodeSnapshot> elements) =>
        Find(new(NameOf(node), node.Role), elements) is SkillSighting.Several;

    /// <summary>What tells controls of the same name apart: words right beside the one that was hit. Null when nothing does.</summary>
    public static string? Neighbour(AXNodeSnapshot node, IReadOnlyList<AXNodeSnapshot> elements)
    {
        string own = NameOf(node);
        bool Works(string near) => Find(new(own, node.Role, near), elements) is SkillSighting.Found { Node: var hit } && hit.Frame == node.Frame;
        return elements.Where(n => n.Title is { Length: > 0 and <= 80 } && n is { W: > 0, H: > 0 } && Plain(n.Title) != Plain(own))
            .OrderBy(n => double.Hypot(n.Center.X - node.Center.X, (n.Center.Y - node.Center.Y) * 3))
            .Select(static n => n.Title).Distinct(StringComparer.Ordinal).Take(6).FirstOrDefault(Works);
    }
}
