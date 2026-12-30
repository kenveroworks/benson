using Benson.Core.Brain;
using Benson.Core.Networking;
using Benson.Core.Security;

namespace Benson.Core.Errands;

/// <summary>What the background browser keeps between two starts.</summary>
public interface IErrandMemory
{
    /// <summary>The hosts where the user signed in or helped, in Benson's own browser.</summary>
    IReadOnlyList<string> PersonalSites { get; set; }
}

/// <summary>The tasks that Benson does in its own browser while the user goes on with something else.</summary>
/// <param name="pages">Null where the system has no web view for it. Then there are no background tasks.</param>
public sealed class ErrandDesk(IWebPages? pages, IErrandMemory memory)
{
    /// <summary>Each has a web page open, which takes memory.</summary>
    internal const int MaxWorking = 3;
    private const int MaxShown = 5;

    internal enum Outcome
    {
        Started,
        TooMany,
        Unavailable
    }

    /// <param name="Name">What it is called, when it has started.</param>
    internal readonly record struct Start(Outcome Is, string Name = "");

    /// <summary>What the rest of Benson gives it.</summary>
    internal sealed record Means
    {
        public required Func<IReadOnlyList<SideRequest.Turn>, CancellationToken, Task<string>> Ask { get; init; }
        public required Func<Uri, string?> Refusal { get; init; }
        public Func<string?> Limit { get; init; } = static () => null;
        public Action<string> Log { get; init; } = static _ => { };
    }

    private readonly object _lock = new();
    private readonly List<Errand> _errands = [];
    private Guid? _frontId, _openId;
    private bool _isInHand;
    private (string Name, string How)? _lastClosed;

    public bool IsAvailable => pages is not null;

    /// <summary>Something shows differently now. On any thread.</summary>
    public event Action? Changed;

    /// <summary>It asks something, or is over.</summary>
    internal Action<Errand>? Tell { get; set; }

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<Errand> Errands { get { lock (_lock) return [.. _errands]; } }

    /// <summary>The one whose page shows in the corner. The others are a line each.</summary>
    public Errand? Front
    {
        get { lock (_lock) return _errands.Find(e => e.Id == _frontId); }
        set
        {
            lock (_lock) _frontId = value?.Id;
            Changed?.Invoke();
        }
    }

    /// <summary>The one whose page the user has open in a window.</summary>
    public Errand? Opened { get { lock (_lock) return _errands.Find(e => e.Id == _openId); } }

    // ---------------- starting one ----------------

    internal Start Begin(string? name, string task, Uri? url, ErrandRules rules, Means means)
    {
        if (pages is null) return new(Outcome.Unavailable);
        if (Errands.Count(static e => !e.State.IsOver) >= MaxWorking) return new(Outcome.TooMany);
        while (Errands is { Count: >= MaxShown } all && all.FirstOrDefault(static e => e.State.IsOver) is { } old) Close(old);
        if (ErrandPage.Make(pages, means.Refusal) is not { } page) return new(Outcome.Unavailable);
        var errand = new Errand(Title(name, task), task, page, rules, new Errand.Needs
        {
            Ask = means.Ask, PersonalHost = PersonalHost, Limit = means.Limit, Log = means.Log, Changed = HasChanged
        });
        page.Moved = url =>
        {
            bool isTheirs;
            lock (_lock) isTheirs = _openId == errand.Id && _isInHand;
            if (isTheirs) IsPersonalNow(url);
        };
        lock (_lock)
        {
            _errands.Add(errand);
            // One that asks something keeps the picture until it has its answer.
            if (_errands.Find(e => e.Id == _frontId)?.IsAsking != true) _frontId = errand.Id;
        }
        Changed?.Invoke();
        errand.Start(url);
        return new(Outcome.Started, errand.Name);
    }

    /// <summary>Short enough for the card, and no two alike.</summary>
    private string Title(string? name, string task)
    {
        string wanted = SpokenWords.Start(SpokenWords.OneLine(string.IsNullOrWhiteSpace(name) ? task : name), 40);
        string title = wanted;
        for (int number = 2; Find(title) is not null && number < 100; number++) title = $"{wanted} {number}";
        return title;
    }

    // ---------------- finding one ----------------

    /// <summary>The one of that name. Without a name, the only one there is.</summary>
    internal Errand? Find(string? name)
    {
        var wanted = SpokenWords.Of(name);
        var all = Errands;
        return wanted.Count == 0 ? (all.Count == 1 ? all[0] : null) : all.LastOrDefault(e => SpokenWords.Of(e.Name).SequenceEqual(wanted));
    }

    /// <summary>For the model, or null when there are none. Only what Benson knows itself: what a task found was written by others.</summary>
    internal string? Note(DateTimeOffset? at = null)
    {
        var now = at ?? DateTimeOffset.Now;
        return Errands is { Count: > 0 } all ? "BACKGROUND TASKS: " + string.Join(", ", all.Select(e => $"{e.Name} ({e.Progress(now)})")) : null;
    }

    /// <summary>Where none is of that name.</summary>
    internal string WhatIsThere
    {
        get
        {
            (string Name, string How)? last;
            lock (_lock) last = _lastClosed;
            return Note() ?? "none is running" + (last is { } one ? $". The last one, {one.Name}, {one.How}" : string.Empty);
        }
    }

    /// <summary>What is asked at this moment, if anything is.</summary>
    public string? Question => Errands.FirstOrDefault(static e => e.IsAsking) is { } errand ? $"{errand.Id} {errand.Words}" : null;

    // ---------------- what happens to them ----------------

    private void HasChanged(Errand errand, bool isAnotherState)
    {
        lock (_lock)
        {
            if (!_errands.Contains(errand)) return;
            if (errand.IsAsking && _errands.Find(e => e.Id == _frontId)?.IsAsking != true) _frontId = errand.Id;
        }
        if (isAnotherState && errand.State.Is != ErrandState.Kind.Working) Tell?.Invoke(errand);
        Changed?.Invoke();
    }

    public void Close(Errand errand)
    {
        lock (_lock)
        {
            if (!_errands.Contains(errand)) return;
            _lastClosed = (errand.Name, errand.State.Is switch
            {
                ErrandState.Kind.Done => "was done, and its card is closed",
                ErrandState.Kind.Stopped => "had stopped, and its card is closed",
                _ => "was closed while it was still at work"
            });
        }
        errand.Stop();
        lock (_lock)
        {
            if (_openId == errand.Id) (_openId, _isInHand) = (null, false);
            _errands.Remove(errand);
            if (_frontId == errand.Id) _frontId = (_errands.FindLast(static e => e.IsAsking) ?? _errands.FindLast(static e => !e.State.IsOver) ?? _errands.LastOrDefault())?.Id;
        }
        errand.IsHeld = false;
        errand.Page.Dispose();
        Changed?.Invoke();
    }

    /// <summary>Benson was turned off.</summary>
    internal void StopAll()
    {
        foreach (var errand in Errands) errand.Stop();
    }

    internal bool IsAtWork => Errands.Any(static e => !e.State.IsOver);

    /// <summary>The user said "stop". What is still at work ends and its card goes, and an answer that is there stays. How many they were.</summary>
    internal int StopWorking()
    {
        var working = Errands.Where(static e => !e.State.IsOver).ToList();
        foreach (var errand in working) Close(errand);
        return working.Count;
    }

    // ---------------- the user's own hand in it ----------------

    /// <summary>The page opens in a window that the user can work in, and the task waits.</summary>
    public void Open(Errand errand)
    {
        if (Opened is { } other && other != errand) LetGo();
        lock (_lock) (_openId, _isInHand) = (errand.Id, false);
        errand.IsHeld = true;
        Changed?.Invoke();
    }

    /// <summary>The user pressed or typed something in the open page. From then on it may show what is only theirs.</summary>
    public void UserDidSomething()
    {
        if (Opened is not { } errand) return;
        lock (_lock) _isInHand = true;
        // The page under their hand, and not one that is on its way.
        if ((errand.Page.Shown ?? errand.Page.Address) is { } url) IsPersonalNow(url);
    }

    public void LetGo()
    {
        if (Opened is { } errand) errand.IsHeld = false;
        lock (_lock) (_openId, _isInHand) = (null, false);
        Changed?.Invoke();
    }

    public bool HasPersonal => memory.PersonalSites.Count > 0;

    /// <summary>
    /// Null when the user never did anything there, else the host that what it shows may go to, with all below it. A sign-in can
    /// count for the hosts beside it too, so what those show is taken for the user's as well, and stays on each of them.
    /// </summary>
    internal string? PersonalHost(string host)
    {
        var personal = memory.PersonalSites;
        return personal.Where(one => ErrandRules.IsPart(host, one)).MinBy(static one => one.Length)
               ?? (personal.Any(one => ErrandRules.SiteOf(one) == ErrandRules.SiteOf(host)) ? RequestedSitePolicy.Canonical(host) : null);
    }

    internal bool IsPersonal(string host) => PersonalHost(host) is not null;

    private void IsPersonalNow(Uri address)
    {
        string host = RequestedSitePolicy.Canonical(address.Host);
        lock (_lock)
        {
            if (host.Length == 0 || memory.PersonalSites.Any(one => ErrandRules.IsPart(host, one))) return;
            memory.PersonalSites = [.. memory.PersonalSites.Append(host).Order(StringComparer.Ordinal)];
        }
    }

    /// <summary>Signs out everywhere: its cookies and all that pages have kept.</summary>
    public async Task ClearAsync()
    {
        foreach (var errand in Errands) Close(errand);
        if (pages is not null) await pages.ForgetEverythingAsync().ConfigureAwait(false);
        memory.PersonalSites = [];
        Changed?.Invoke();
    }
}
