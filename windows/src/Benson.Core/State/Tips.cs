using Benson.Core.Errands;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.State;

/// <summary>A hint about something Benson can do, shown small under a reply at the moment when it would have helped.</summary>
public enum Tip
{
    /// <summary>The browser in the corner, which leaves the screen to its user.</summary>
    Background,
    /// <summary>Balanced instead of Fast.</summary>
    Balanced
}

public static class TipWords
{
    public static string Text(this Tip tip) => tip switch
    {
        Tip.Background => "Tip: start with \u201Cin the background\u201D next time, and I\u2019ll do it in the corner while you carry on.",
        Tip.Balanced => "Tip: you\u2019re on Fast. Balanced thinks a little before each step and gets more right.",
        _ => string.Empty
    };

    /// <summary>Its button, when it can be followed on the spot.</summary>
    public static string? Button(this Tip tip) => tip == Tip.Balanced ? "Switch to Balanced" : null;
}

public enum HowTaskEnded
{
    Done,
    /// <summary>The user stopped it halfway.</summary>
    Stopped,
    /// <summary>It got no further by itself.</summary>
    Stuck
}

/// <summary>How a task ended, as far as a tip depends on it.</summary>
/// <param name="WasOnTheWeb">See <see cref="WebTrail.IsAllThereWas"/>.</param>
public readonly record struct TaskEnd(HowTaskEnded How, bool WasOnFast = false, double Seconds = 0, bool WasOnTheWeb = false);

/// <summary>The web pages that a task went through in the user's own browser.</summary>
public sealed class WebTrail
{
    /// <summary>
    /// Looking something up takes a search and what it leads to. A task on one site is mostly one where the user is signed in,
    /// and the browser in the corner is not.
    /// </summary>
    public const int PagesNeeded = 3, SitesNeeded = 2;

    private readonly object _lock = new();
    private readonly HashSet<string> _pages = new(StringComparer.Ordinal), _sites = new(StringComparer.Ordinal);
    /// <summary>After the web it was in an app as well, where a browser of its own does not come.</summary>
    private bool _wentElsewhere;

    public int Pages { get { lock (_lock) return _pages.Count; } }
    public int Sites { get { lock (_lock) return _sites.Count; } }

    /// <param name="address">A whole one, or as the address bar shows it.</param>
    public void Saw(string? address)
    {
        if (address is null || SensitiveSites.HostOfAddress(address) is not { } host) return;
        // The part behind the # is a place on the same page, and an address bar leaves out how it was fetched.
        string page = address.Trim().Split('#')[0];
        int scheme = page.IndexOf("://", StringComparison.Ordinal);
        lock (_lock)
        {
            _pages.Add(scheme < 0 ? page : page[(scheme + 3)..]);
            _sites.Add(ErrandRules.SiteOf(host));
        }
    }

    public void SawAnApp() { lock (_lock) _wentElsewhere |= _pages.Count > 0; }

    public bool IsAllThereWas { get { lock (_lock) return !_wentElsewhere && _pages.Count >= PagesNeeded && _sites.Count >= SitesNeeded; } }
}

/// <summary>When a tip was shown, and whether its user knows about it by now.</summary>
public sealed record TipMemory
{
    public List<DateTimeOffset> Shown { get; init; } = [];
    public bool IsKnown { get; init; }
}

/// <summary>
/// Keeps the tips rare: each of them comes twice at most and a week apart, not at all to somebody who knows what it is about,
/// and there is no more than one a day. The Mac app has the same rules.
/// </summary>
/// <param name="recall">What was kept, by the name of the tip.</param>
public sealed class Tips(Func<Dictionary<string, TipMemory>?> recall, Action<Dictionary<string, TipMemory>> remember)
{
    public const int Most = 2;
    public static readonly TimeSpan Apart = TimeSpan.FromDays(7);
    /// <summary>The user could not use the screen for this many seconds.</summary>
    public const double LongWait = 20;
    /// <summary>One task that goes wrong says nothing yet.</summary>
    public const int TroubleNeeded = 2;
    public static readonly TimeSpan TroubleWithin = TimeSpan.FromMinutes(10);
    /// <summary>This many in an hour is somebody who gets nowhere. Only then does the tip come sooner again.</summary>
    public const int MuchTrouble = 5;
    public static readonly TimeSpan MuchTroubleWithin = TimeSpan.FromHours(1);
    public const int MostInMuchTrouble = 4;
    public static readonly TimeSpan ApartInMuchTrouble = TimeSpan.FromDays(2);

    private readonly object _lock = new();
    private readonly List<DateTimeOffset> _troubles = [];

    /// <summary>The tip that would have helped with the task that has just ended, if it is time for one.</summary>
    public Tip? After(TaskEnd end, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (!end.WasOnFast) _troubles.Clear();
            else if (end.How != HowTaskEnded.Done)
            {
                _troubles.RemoveAll(at => now - at >= MuchTroubleWithin);
                _troubles.Add(now);
            }
            if (end.How != HowTaskEnded.Done)
            {
                bool isMuch = _troubles.Count >= MuchTrouble;
                bool isEnough = isMuch || _troubles.Count(at => now - at < TroubleWithin) >= TroubleNeeded;
                return isEnough && MayShow(Tip.Balanced, now, isMuch) ? Tip.Balanced : null;
            }
            return end is { WasOnTheWeb: true, Seconds: >= LongWait } && MayShow(Tip.Background, now) ? Tip.Background : null;
        }
    }

    public bool MayShow(Tip tip, DateTimeOffset now, bool inMuchTrouble = false)
    {
        lock (_lock)
        {
            var kept = Of(tip);
            return !kept.IsKnown && kept.Shown.Count < (inMuchTrouble ? MostInMuchTrouble : Most) &&
                kept.Shown.All(at => now - at >= (inMuchTrouble ? ApartInMuchTrouble : Apart)) &&
                Enum.GetValues<Tip>().SelectMany(t => Of(t).Shown).All(at => now - at >= TimeSpan.FromDays(1));
        }
    }

    public void WasShown(Tip tip, DateTimeOffset now)
    {
        lock (_lock)
        {
            var kept = Of(tip);
            Keep(tip, kept with { Shown = [.. kept.Shown, now] });
            _troubles.Clear();
        }
    }

    /// <summary>Its user knows it from now on.</summary>
    public void WasUsed(Tip tip)
    {
        lock (_lock)
        {
            if (Of(tip) is { IsKnown: false } kept) Keep(tip, kept with { IsKnown = true });
        }
    }

    private TipMemory Of(Tip tip) => recall()?.GetValueOrDefault(tip.ToString()) is { Shown: not null } kept ? kept : new();

    // Another dictionary each time: the settings may be written to the disk while this one changes.
    private void Keep(Tip tip, TipMemory memory) => remember(new Dictionary<string, TipMemory>(recall() ?? []) { [tip.ToString()] = memory });
}
