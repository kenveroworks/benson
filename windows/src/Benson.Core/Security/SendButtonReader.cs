using Benson.Core.Models;

namespace Benson.Core.Security;

/// <summary>
/// Finds the button that sends what stands in a text field. Enter there does what that button does, whatever the site or the
/// app is called. Works on any tree of controls, so the rules can be tested without a desktop; each platform gives it the
/// live one. The same rules as <c>SendButtonReader</c> on the Mac.
/// </summary>
/// <param name="scale">How many of the frames' pixels are one of the screen at 100 %.</param>
public sealed class SendButtonReader<TNode>(
    Func<TNode, (bool IsButton, string Name, RectD? Frame)> describe,
    Func<TNode, TNode?> parent,
    Func<TNode, IReadOnlyList<TNode>> children,
    Func<TNode, TNode, bool> isSame,
    double scale = 1,
    Func<bool>? isOutOfTime = null)
    where TNode : class
{
    public const int MaxLevels = 7;
    public const int MaxDepth = 5;
    public const int MaxNodes = 90;
    /// <summary>How many boxes before and after the one with the field are looked into, on every level.</summary>
    public const int MaxNeighbours = 8;
    private const double ReachX = 120, ReachY = 90;

    private bool IsOutOfTime => isOutOfTime?.Invoke() ?? false;

    /// <summary>
    /// What the nearest button that <paramref name="sends"/> is called. The boxes around the field are looked into from the
    /// inside out, and only what lies right beside the field counts: a page can have a Send button somewhere else.
    /// </summary>
    public string? NameBeside(TNode field, Func<string, bool> sends)
    {
        if (describe(field).Frame is not { IsEmpty: false } frame) return null;
        var near = new RectD(frame.X - ReachX * scale, frame.Y - ReachY * scale, frame.Width + 2 * ReachX * scale, frame.Height + 2 * ReachY * scale);
        int left = MaxNodes;
        string? LookInto(TNode node, int depth)
        {
            if (left-- <= 0 || IsOutOfTime) return null;
            var (isButton, name, at) = describe(node);
            if (at is { IsEmpty: false } place && !place.Intersects(near)) return null;
            if (isButton) return at is { IsEmpty: false } && sends(name) ? name : null;
            if (depth >= MaxDepth) return null;
            foreach (var child in children(node))
                if (LookInto(child, depth + 1) is { } found) return found;
            return null;
        }

        var box = field;
        for (int level = 0; level < MaxLevels && left > 0 && !IsOutOfTime; level++)
        {
            if (parent(box) is not { } around) return null;
            var all = children(around);
            int at = -1;
            for (int i = 0; i < all.Count && at < 0; i++)
                if (isSame(all[i], box)) at = i;
            // The nearest first: what sends usually comes right behind the field.
            var order = at >= 0
                ? Enumerable.Range(1, MaxNeighbours).SelectMany(i => new[] { at + i, at - i }).Where(i => i >= 0 && i < all.Count)
                : Enumerable.Range(1, Math.Min(MaxNeighbours, all.Count)).Select(i => all.Count - i);
            foreach (int i in order)
                if (LookInto(all[i], 1) is { } name) return name;
            box = around;
        }
        return null;
    }

    /// <summary>
    /// False for a field that is much higher than its text: Enter only begins a new line in the box of a letter or a form, and
    /// the field of a chat grows with what is written in it.
    /// </summary>
    public static bool EnterSends(RectD frame, string text, double scale = 1)
    {
        double perRow = Math.Max(8, frame.Width / scale / 9);
        double rows = text.Split('\n').Sum(line => Math.Max(1, Math.Ceiling(line.Length / perRow)));
        return frame.Height / scale <= Math.Max(120, rows * 28 + 60);
    }
}
