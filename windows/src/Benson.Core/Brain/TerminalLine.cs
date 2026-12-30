using System.Text;

namespace Benson.Core.Brain;

/// <summary>
/// What stands at the cursor of a terminal. A terminal shows all that was ever typed and answered in it, so only the text
/// right before its cursor tells what waits there to be sent. The same rules as <c>TerminalLine</c> on the Mac.
/// </summary>
public static class TerminalLine
{
    /// <summary>So long may the program in it take to show what was typed, and to take it away once it is sent.</summary>
    internal const int ArrivesMs = 1_000, LeavesMs = 700;
    /// <summary>What a program shows in place of a long text ("[Pasted text]") counts as arrived once it stays as it is.</summary>
    internal const int RestsMs = 120;
    internal const int PollMs = 20;
    /// <summary>So many characters before the cursor are read.</summary>
    public const int ReadsBack = 600;

    private const string LineBreaks = "\n\r\v\f\u0085\u2028\u2029";

    /// <summary>Compared by letters and digits: a line that is too long goes on in the next one, behind a border or an indent.</summary>
    private static string Letters(string text)
    {
        var letters = new StringBuilder(text.Length);
        foreach (var rune in text.ToLowerInvariant().EnumerateRunes())
            if (IsLetter(rune)) letters.Append(rune.ToString());
        return letters.ToString();
    }

    private static bool IsLetter(Rune rune) => Rune.IsLetter(rune) || Rune.IsNumber(rune);

    internal static bool HasArrived(string text, string cursor)
    {
        string typed = Letters(text);
        return typed.Length > 0 && Letters(cursor).EndsWith(typed.Length <= 40 ? typed : typed[^40..], StringComparison.Ordinal);
    }

    /// <summary>It is still in the line with the cursor. On the line below, it may have been sent, and nobody has answered yet.</summary>
    internal static bool Waits(string text, string cursor)
    {
        int behind = 0, at = 0;
        foreach (var rune in cursor.EnumerateRunes())
        {
            at += rune.Utf16SequenceLength;
            if (IsLetter(rune)) behind = at;
        }
        return HasArrived(text, cursor) && cursor.AsSpan(behind).IndexOfAny(LineBreaks) < 0;
    }
}
