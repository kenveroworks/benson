using Benson.Core.Errands;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.State;

/// <summary>
/// A hint about something Benson can do. The first two stand small under a reply, at the moment when they would have helped. The
/// others are one line under the bar while the user waits for a task (<see cref="Tips.Idea"/>).
/// </summary>
public enum Tip
{
    /// <summary>The browser in the corner, which leaves the screen to its user.</summary>
    Background,
    /// <summary>Balanced instead of Fast.</summary>
    Balanced,
    Ramble,
    /// <summary>A file on the bar.</summary>
    Drop,
    ToDo,
    /// <summary>"Watch me do this".</summary>
    Watch,
    Guide,
    Image,
    MiniApp,
    Schedule,
    /// <summary>Benson says when something has happened.</summary>
    Wait,
    Phone
}

public static class TipWords
{
    public static string Text(this Tip tip) => tip switch
    {
        Tip.Background => "Tip: say \u201Cin the background\u201D and keep working.",
        Tip.Balanced => "Tip: you\u2019re on Fast. Balanced thinks a little before each step and gets more right.",
        Tip.Ramble => "Say \u201Cramble mode\u201D and think out loud. I\u2019ll sum it up.",
        Tip.Drop => "Drop a file on my bar, then ask about it.",
        Tip.ToDo => "Say \u201Cadd invoices to my list\u201D.",
        Tip.Watch => "Say \u201Cwatch me do this\u201D once. Next time, I\u2019ll do it.",
        Tip.Guide => "Say \u201Cguide me through this\u201D. I\u2019ll show you where to click.",
        Tip.Image => "Say \u201Cmake an image of...\u201D and then what you want.",
        Tip.MiniApp => "Say \u201Cmake me a timer\u201D. You get your own little app.",
        Tip.Schedule => "Say \u201Cevery weekday at 9, open my mail\u201D.",
        Tip.Wait => "Say \u201Ctell me when this download is done\u201D.",
        Tip.Phone => "Use me from your phone.",
        _ => string.Empty
    };

    /// <summary>Its button, when it can be followed on the spot.</summary>
    public static string? Button(this Tip tip) => tip switch { Tip.Balanced => "Switch to Balanced", Tip.Phone => "Show me", _ => null };

    /// <summary>It stands under the bar while Benson works, and not under a reply.</summary>
    public static bool IsIdea(this Tip tip) => tip is not (Tip.Background or Tip.Balanced);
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
/// <param name="isOn">False once the user wants no more of them.</param>
/// <param name="offered">When something else was suggested last. It counts as the tip of that day.</param>
public sealed class Tips(Func<Dictionary<string, TipMemory>?> recall, Action<Dictionary<string, TipMemory>> remember, Func<bool>? isOn = null, Func<DateTimeOffset?>? offered = null)
{
    public const string Title = "Tips", Detail = "One line under the bar while I work, at most once a day.", StopAll = "No more tips", Word = "Tip: ";

    /// <summary>A light bulb, 8 wide and 12 high: so nobody takes the line for a part of the task.</summary>
    public const string Bulb =
        "M 4,0 A 4,4 0 0 1 6.6,7.04 C 6,7.6 5.8,8 5.8,8.7 L 2.2,8.7 C 2.2,8 2,7.6 1.4,7.04 A 4,4 0 0 1 4,0 Z M 2.4,9.6 L 5.6,9.6 L 5.6,10.4 L 2.4,10.4 Z M 3,11.2 L 5,11.2 L 5,12 L 3,12 Z";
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
        if (isOn?.Invoke() == false || offered?.Invoke() is { } other && now - other < TimeSpan.FromDays(1)) return false;
        lock (_lock)
        {
            var kept = Of(tip);
            return !kept.IsKnown && kept.Shown.Count < (inMuchTrouble ? MostInMuchTrouble : Most) &&
                kept.Shown.All(at => now - at >= (inMuchTrouble ? ApartInMuchTrouble : Apart)) &&
                Enum.GetValues<Tip>().SelectMany(t => Of(t).Shown).All(at => now - at >= TimeSpan.FromDays(1));
        }
    }

    /// <summary>What the user reads while they wait: something they have not used yet, and what they were shown least comes first.</summary>
    /// <param name="possible">What works on this computer right now.</param>
    public Tip? Idea(IReadOnlySet<Tip> possible, DateTimeOffset now) =>
        Enum.GetValues<Tip>().Where(t => t.IsIdea() && possible.Contains(t) && MayShow(t, now)).OrderBy(t => Of(t).Shown.Count).Select(static t => (Tip?)t).FirstOrDefault();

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
