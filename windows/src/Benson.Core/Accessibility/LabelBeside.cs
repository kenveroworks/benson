using Benson.Core.Brain;
using Benson.Core.Models;

namespace Benson.Core.Accessibility;

/// <summary>Names a field that its app gives no name, the way a person does: by the words next to it.</summary>
public static class LabelBeside
{
    /// <summary>Words above a field stand this close to it.</summary>
    private const int MostAbove = 14;
    private const int SameEdge = 12;
    /// <summary>Forms put the names in one column and the fields in another, with room between them.</summary>
    private const int MostLeft = 220;

    /// <summary>What is higher is a page to write on.</summary>
    private const int MostHeight = 60;

    /// <summary>Room for a line or two of hint between a field and the words above it.</summary>
    private const int MostHint = 60;

    /// <summary>The words left of it in the same row with no other control in between, else those right above it. Null when there are none.</summary>
    public static string? Of(AXNodeSnapshot field, IReadOnlyList<AXNodeSnapshot> nodes)
    {
        if (field.H > MostHeight) return null;
        bool InRow(AXNodeSnapshot n) => Math.Abs(n.Center.Y - field.Center.Y) <= Math.Max(6, Math.Min(n.H, field.H) * 0.5);
        int GapLeft(AXNodeSnapshot n) => field.X - (n.X + n.W);
        int GapAbove(AXNodeSnapshot n) => field.Y - (n.Y + n.H);

        var left = nodes.Where(n => n.Title.Length > 0 && !ReferenceEquals(n, field) && InRow(n) && GapLeft(n) is >= -4 and <= MostLeft).MinBy(GapLeft);
        if (left is not null) return left.Role == "Text" ? left.Title : null;
        var above = nodes.Where(n => n.Title.Length > 0 && !ReferenceEquals(n, field) && Math.Abs(n.X - field.X) <= SameEdge && GapAbove(n) is >= -4 and <= MostAbove).MinBy(GapAbove);
        return above?.Role == "Text" ? above.Title : null;
    }

    /// <summary>
    /// Whether these words can belong to that field: they stand around it, in front of it in its row, or above it. What is
    /// switched on or chosen can have them behind it.
    /// </summary>
    public static bool Belong(AXNodeSnapshot words, AXNodeSnapshot field)
    {
        if (words.Frame.Contains(field.Center)) return true;
        if (words.Center.Y >= field.Y - 4 && words.Center.Y <= field.Y + field.H + 4)
            return words.X < field.X || TargetResolver.IsSwitch(field) || TargetResolver.NormalizedRole(field.Role) == "radiobutton";
        return field.Y - (words.Y + words.H) is >= -4 and <= MostHint && words.X < field.X + field.W && words.X + words.W > field.X - SameEdge;
    }
}
