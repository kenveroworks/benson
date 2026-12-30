namespace Benson.Core.Brain;

/// <summary>
/// What was in front lately, by its title. "Switch back to Claude" means the later one when a window and a tab of the browser
/// both go by that name. It stays on this computer, in memory. The same as <c>SeenInFront.swift</c> on the Mac.
/// </summary>
internal sealed class SeenInFront
{
    private const int Most = 80;

    private readonly object _lock = new();
    /// <summary>The last one is in front now.</summary>
    private readonly List<(bool IsPage, string Title)> _all = [];

    /// <param name="isPage">The browser shows it.</param>
    public void Note(bool isPage, string title)
    {
        title = title.Trim();
        if (title.Length == 0) return;
        lock (_lock)
        {
            _all.Remove((isPage, title));
            _all.Add((isPage, title));
            if (_all.Count > Most) _all.RemoveRange(0, _all.Count - Most);
        }
    }

    /// <summary>Whether a page was in front later than a window. Null when neither was.</summary>
    public bool? WasPageLater(Func<string, bool> page, Func<string, bool> window)
    {
        lock (_lock)
        {
            int at = _all.FindLastIndex(s => s.IsPage ? page(s.Title) : window(s.Title));
            return at < 0 ? null : _all[at].IsPage;
        }
    }
}
