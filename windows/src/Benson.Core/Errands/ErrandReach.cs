using System.Text;

namespace Benson.Core.Errands;

/// <summary>
/// How far a background task may go: as long as it still gets to see something new, up to a point. The user waits for none of
/// it, so a long way round is better than no answer, and going in circles is worth nothing.
/// </summary>
internal sealed class ErrandReach
{
    /// <summary>So many looks in any case.</summary>
    internal const int Sure = 40;
    /// <summary>So many more after the last one that showed something new.</summary>
    internal const int WithoutNews = 15;
    /// <summary>And never more than this.</summary>
    internal const int Most = 120;

    /// <summary>What it is told at its last look, so that what it has found is not lost. The same words as on the Mac.</summary>
    internal const string LastWords = "\n\nTHIS IS YOUR LAST TURN. Answer with `done` now: what you have found so far, and what is still missing.";

    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private int _looks, _newest;
    private string _text = string.Empty;

    /// <summary>To be asked at every look, once.</summary>
    internal bool IsLast(ErrandLook look)
    {
        _looks++;
        _text = look.Text ?? _text;
        if (look.Page is { } page && _seen.Add(MarkOf(page, _text, look.TextFrom))) _newest = _looks;
        return _looks >= Math.Min(Most, Math.Max(Sure, _newest + WithoutNews));
    }

    /// <summary>The same for the same page in the same place. A clock or a counter that moves on makes no new page.</summary>
    private static string MarkOf(ErrandLook.Snapshot page, string text, int from)
    {
        var mark = new StringBuilder(page.Url.Split('#', 2)[0]).Append('\n').Append(from).Append('\n');
        void Words(string words)
        {
            foreach (char c in words) if (!char.IsAsciiDigit(c)) mark.Append(c);
            mark.Append('\n');
        }
        Words(text);
        foreach (var control in page.Elements) Words(control.Name);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(mark.ToString())));
    }
}
