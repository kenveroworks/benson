using System.Globalization;
using Benson.Core.Brain;
using Benson.Core.Networking;
using Benson.Core.Security;

namespace Benson.Core.Errands;

/// <summary>How a background task stands. <see cref="IsYesNo"/>: a step that needs the user's yes, otherwise a question of the AI's.</summary>
public sealed record ErrandState(ErrandState.Kind Is, string Text = "", bool IsYesNo = false)
{
    public enum Kind
    {
        Working,
        /// <summary>Waits for the user.</summary>
        Asking,
        Done,
        Stopped
    }

    internal static readonly ErrandState Working = new(Kind.Working);
    internal static ErrandState Asking(string question, bool yesNo) => new(Kind.Asking, question, yesNo);
    internal static ErrandState Done(string text) => new(Kind.Done, text);
    internal static ErrandState Stopped(string why) => new(Kind.Stopped, why);

    public bool IsOver => Is is Kind.Done or Kind.Stopped;
}

/// <summary>
/// One task on websites that Benson does beside the user, in an <see cref="ErrandPage"/>, with a conversation of its own with
/// the AI. The user's screen, pointer and keyboard are never touched.
/// </summary>
public sealed class Errand
{
    /// <summary>What the errand needs from the rest of Benson.</summary>
    internal sealed record Needs
    {
        /// <summary>One answer of the AI's, for the turns so far.</summary>
        public required Func<IReadOnlyList<SideRequest.Turn>, CancellationToken, Task<string>> Ask { get; init; }
        /// <summary>For a host where the user signed in or helped, so what it shows is theirs: the host up to which that is so.</summary>
        public Func<string, string?> PersonalHost { get; init; } = static _ => null;
        /// <summary>Says why no more may be spent, or null.</summary>
        public Func<string?> Limit { get; init; } = static () => null;
        public Func<Exception, string> Explain { get; init; } = SideRequest.Explain;
        public Action<string> Log { get; init; } = static _ => { };
        /// <summary>It is over, it asks something, or goes on. Also when what it says about itself is another.</summary>
        public Action<Errand, bool> Changed { get; init; } = static (_, _) => { };
    }

    /// <summary>What has kept it for longer than usual, and for how many seconds.</summary>
    internal readonly record struct Kept(string By, int Seconds);

    /// <summary>Doing the same three times over helps nobody.</summary>
    private const int MaxRepeats = 3;
    /// <summary>So many steps in a row that would give something of the user's away, and it ends.</summary>
    internal const int MaxSentBack = 5;
    private const string ThePage = "the page", TheAI = "the AI";

    /// <summary>Only the button says this. Nothing that is spoken or typed can be mistaken for it.</summary>
    public const string Yes = "\u2713";

    private readonly object _lock = new();
    private readonly Needs _needs;
    private readonly ErrandRules _rules;
    private readonly CancellationTokenSource _over = new();
    private readonly List<SideRequest.Turn> _turns = [];
    private ErrandState _state = ErrandState.Working;
    private string _note = "Starting";
    private bool _isHeld, _hasStarted;
    private DateTimeOffset? _endedAt;
    private (string For, DateTimeOffset Since)? _wait;
    private TaskCompletionSource<string?>? _answer;
    private int _looks;
    /// <summary>Where it is now, and what it has seen on the way there.</summary>
    private ErrandRules.Place _place = new();
    /// <summary>The page that was typed in last. What waits there to be sent waits until another page is there.</summary>
    private string _typedIn = string.Empty;
    private readonly List<(string Id, string Text)> _typed = [];
    private string _asksFor = string.Empty;
    /// <summary>The steps in a row that it was told to do without something that may be the user's.</summary>
    private int _sentBack;

    internal Errand(string name, string task, ErrandPage page, ErrandRules rules, Needs needs) =>
        (Name, Task, Page, _rules, _needs) = (name, task, page, rules, needs);

    public Guid Id { get; } = Guid.NewGuid();
    /// <summary>What the user calls it.</summary>
    public string Name { get; }
    internal string Task { get; }
    public ErrandPage Page { get; }
    internal DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;
    public ErrandState State { get { lock (_lock) return _state; } }
    internal string Note { get { lock (_lock) return _note; } }
    /// <summary>How often it has looked at a page.</summary>
    internal int Looks { get { lock (_lock) return _looks; } }
    /// <summary>The user has the page in hand, so the next step waits.</summary>
    internal bool IsHeld { get { lock (_lock) return _isHeld; } set { lock (_lock) _isHeld = value; } }
    public bool IsAsking => State.Is == ErrandState.Kind.Asking;
    /// <summary>The only host that an answer to the open question may be typed on, with what is below it. Empty: none.</summary>
    internal string AsksFor { get { lock (_lock) return _state is { Is: ErrandState.Kind.Asking, IsYesNo: false } ? _asksFor : string.Empty; } }

    internal void Start(Uri? at = null)
    {
        lock (_lock)
        {
            if (_hasStarted || _state.IsOver) return;
            _hasStarted = true;
        }
        _ = System.Threading.Tasks.Task.Run(() => RunToTheEndAsync(at));
    }

    internal void Stop(string why = "Stopped")
    {
        if (!Become(ErrandState.Stopped(why), out var answer)) return;
        _over.Cancel();
        answer?.TrySetResult(null);
        Page.EndCalls(new OperationCanceledException());
        Page.View.StopLoading();
    }

    /// <summary>The user's answer to what it asks. False when it asks nothing.</summary>
    /// <param name="asked">The question that the user has seen. A second click must not answer the next one.</param>
    public bool Reply(string words, ErrandState? asked = null)
    {
        TaskCompletionSource<string?>? answer;
        lock (_lock)
        {
            if (_state.Is != ErrandState.Kind.Asking || _answer is null || (asked is not null && !ReferenceEquals(asked, _state))) return false;
            (answer, _answer, _state) = (_answer, null, ErrandState.Working);
        }
        _needs.Changed(this, true);
        answer.TrySetResult(words);
        return true;
    }

    /// <summary>False when it was over already: the first end stays.</summary>
    private bool Become(ErrandState state, out TaskCompletionSource<string?>? answer)
    {
        lock (_lock)
        {
            answer = null;
            if (_state.IsOver) return false;
            _state = state;
            if (state.IsOver)
            {
                _endedAt = DateTimeOffset.Now;
                (answer, _answer) = (_answer, null);
            }
        }
        _needs.Changed(this, true);
        return true;
    }

    // ---------------- turn after turn ----------------

    private async Task RunToTheEndAsync(Uri? from)
    {
        try { await RunAsync(from, _over.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (_over.IsCancellationRequested) { }
        // Nobody would hear of it otherwise, and its card would say for ever that it is at work.
        catch (Exception ex) { Stop(_needs.Explain(ex)); }
    }

    private async Task RunAsync(Uri? from, CancellationToken ct)
    {
        var results = new List<string>();
        WaitsFor(ThePage);
        if (from is not null)
        {
            try { await Page.OpenAsync(from, ct).ConfigureAwait(false); }
            catch (WebPageException ex) { results.Add($"open {from.AbsoluteUri}: {ErrandPage.Explain(ex)}"); }
        }
        IReadOnlyList<ErrandStep> before = [];
        int repeats = 0, readFrom = 0, oddAnswers = 0;
        var reach = new ErrandReach();
        while (true)
        {
            await UntilLetGoAsync(ct).ConfigureAwait(false);
            if (_needs.Limit() is { } enough)
            {
                Stop(enough);
                return;
            }
            WaitsFor(ThePage);
            var look = await Page.LookAsync(readFrom, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            lock (_lock) _looks++;
            bool isLast = reach.IsLast(look);
            // The page that was read says where it is from. One that could not be read is from nowhere, so nothing is for it.
            string host = Uri.TryCreate(look.Page?.Url, UriKind.Absolute, out var read) ? read.Host : string.Empty;
            _place = _place with { Host = host, IsSecure = read?.Scheme != Uri.UriSchemeHttp, Title = look.Page?.Title ?? string.Empty };
            if ((host.Length > 0 ? read : Page.Address) is { Host.Length: > 0 } at && _needs.PersonalHost(at.Host) is { } theirs)
                _place = _place with { Personal = _place.Personal.Append(ErrandRules.SiteKey(theirs, at.Scheme != Uri.UriSchemeHttp)).ToHashSet(StringComparer.Ordinal) };
            if (look.Page is { } page && page.DocId != _typedIn)
            {
                _place = _place with { Typed = string.Empty };
                _typed.Clear();
            }
            readFrom = 0;
            Tell(ErrandPlan.Describe(look, [.. results, .. Page.TakeEvents()]) + (isLast ? ErrandReach.LastWords : string.Empty));
            WaitsFor(TheAI);
            var asked = DateTimeOffset.Now;
            string answer;
            try { answer = await _needs.Ask([.. _turns], ct).ConfigureAwait(false); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Stop(_needs.Explain(ex));
                return;
            }
            ct.ThrowIfCancellationRequested();
            WaitsFor(ThePage);
            if (ErrandPlan.Read(answer) is not { Steps.Count: > 0 } plan)
            {
                if (++oddAnswers >= MaxRepeats || isLast)
                {
                    Stop("The AI did not say what to do next.");
                    return;
                }
                results = ["Your answer could not be read. Answer with one JSON object that has steps."];
                continue;
            }
            _needs.Log(string.Create(CultureInfo.InvariantCulture, $"Background task, look {Looks} at {(_place.Host.Length == 0 ? "no page yet" : _place.Host)}: the AI took {(DateTimeOffset.Now - asked).TotalSeconds:0.0} s, now {string.Join(", ", plan.Steps.Select(static s => s.Op))}"));
            _turns.Add(new SideRequest.Turn(IsUser: false, SpokenWords.Start(answer, 4_000)));
            if (plan.Note?.Trim() is { Length: > 0 } note)
            {
                lock (_lock) _note = SpokenWords.Start(note, 60);
                _needs.Changed(this, false);
            }
            repeats = plan.Steps.SequenceEqual(before) ? repeats + 1 : 0;
            before = plan.Steps;
            results = repeats >= MaxRepeats - 1 ? [$"You have done the same {repeats + 1} times. Try another way, or ask the user."] : [];
            if (repeats > MaxRepeats)
            {
                Stop($"It got stuck: {Note}");
                return;
            }
            // After the last look only the answer counts: any other step leads to a page that nobody looks at any more.
            foreach (var step in isLast ? plan.Steps.Where(static s => s.Op == "done") : plan.Steps)
            {
                ct.ThrowIfCancellationRequested();
                if (step.Op == "done")
                {
                    _needs.Log($"Background task done after {Looks} looks and {Clock(DateTimeOffset.Now)}");
                    Become(ErrandState.Done(step.Text?.Trim() ?? "Done"), out _);
                    return;
                }
                if (step.Op == "read") readFrom = Math.Max(0, step.From ?? 0);
                await UntilLetGoAsync(ct).ConfigureAwait(false);
                var (said, goesOn) = await PerformAsync(step, look, ct).ConfigureAwait(false);
                results.Add(said);
                if (!goesOn) break;
            }
            if (_sentBack >= MaxSentBack)
            {
                Stop("It could not go on without giving away something that may be yours.");
                return;
            }
            if (isLast)
            {
                Stop("It took too many steps.");
                return;
            }
        }
    }

    private void WaitsFor(string what) { lock (_lock) _wait = (what, DateTimeOffset.Now); }

    private async Task UntilLetGoAsync(CancellationToken ct)
    {
        while (IsHeld) await System.Threading.Tasks.Task.Delay(200, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>Only the last page stays whole, or a long errand would send every page again and again.</summary>
    private void Tell(string page)
    {
        static string WithoutThePage(string text) => text.IndexOf(ErrandPlan.ControlsBegin, StringComparison.Ordinal) is >= 0 and var at ? text[..at] : text;
        if (_turns.Count == 0)
        {
            _turns.Add(new SideRequest.Turn(IsUser: true, $"THE TASK: {Task}\n\nToday is {DateTimeOffset.Now.ToString("f", CultureInfo.CurrentCulture)}.\n\n{page}"));
            return;
        }
        for (int i = 1; i < _turns.Count; i++) if (_turns[i].IsUser) _turns[i] = _turns[i] with { Text = SpokenWords.Start(WithoutThePage(_turns[i].Text), 1_500) };
        _turns[0] = _turns[0] with { Text = WithoutThePage(_turns[0].Text) };
        _turns.Add(new SideRequest.Turn(IsUser: true, page));
    }

    // ---------------- one step ----------------

    /// <summary>What it did, for the AI, and whether the next step of the same plan may follow.</summary>
    private async Task<(string Said, bool GoesOn)> PerformAsync(ErrandStep step, ErrandLook look, CancellationToken ct)
    {
        string label = string.Join(' ', ((string?[])[step.Op, step.Id, step.Op == "type" || (step.Url ?? step.Text) is not { } about ? null : SpokenWords.Start(about, 80)]).Where(static part => part is not null));
        var element = step.Id is null ? null : look.Page?.Elements.FirstOrDefault(e => e.Id == step.Id);
        try
        {
            if (ErrandStep.NeedsElement(step.Op) && element is null) return ($"{label}: there is no such control in view", false);
            string document = look.Page?.DocId ?? string.Empty, id = step.Id ?? string.Empty;
            var press = step.Op == "click" ? await Page.WhatPressSendsAsync(id, document, _typed).ConfigureAwait(false) : null;
            if (step.Op != "ask" && await MayDoAsync(step, element, press, ct).ConfigureAwait(false) is { } refused) return ($"{label}: {refused}", false);
            if (step.Op is "open" or "search" or "type" or "choose") _sentBack = 0;
            switch (step.Op)
            {
                case "open" or "search":
                    if (AddressOf(step) is not { } url) return ($"{label}: that is no web address", false);
                    await Page.OpenAsync(url, ct).ConfigureAwait(false);
                    return ($"{label}: done", false);
                case "click":
                    var was = Page.Address;
                    await SendingAsync(press!, async () =>
                    {
                        await Page.ClickAsync(id, document).ConfigureAwait(false);
                        _typed.RemoveAll(one => press!.Searched.Contains(one.Id));
                        await Page.RestAsync(ct: ct).ConfigureAwait(false);
                    }).ConfigureAwait(false);
                    bool isElsewhere = Page.Address?.AbsoluteUri != was?.AbsoluteUri;
                    return ($"{label} \"{SpokenWords.Start(element?.Name, 60)}\": done", !isElsewhere);
                case "type":
                    string text = step.Text ?? string.Empty;
                    await Page.TypeAsync(text, id, document).ConfigureAwait(false);
                    (_place, _typedIn) = (_place with { Typed = text }, document);
                    _typed.RemoveAll(one => one.Id == id);
                    _typed.Add((id, text));
                    if (step.Enter != true) return ($"{label}: done", true);
                    var enter = await Page.WhatEnterSendsAsync(document).ConfigureAwait(false);
                    string button = enter.Label.Length > 0 || enter.IsSearch ? enter.Label : "Submit";
                    if (await MayDoAsync(new ErrandStep("click", id), new PageElement(id, "button", button), enter, ct).ConfigureAwait(false) is { } no)
                        return ($"{label}: typed, but not sent off: {no}", false);
                    await SendingAsync(enter, async () =>
                    {
                        await Page.EnterAsync(document).ConfigureAwait(false);
                        await Page.RestAsync(ct: ct).ConfigureAwait(false);
                    }).ConfigureAwait(false);
                    _place = _place with { Typed = string.Empty };
                    if (enter.IsSearch) _typed.RemoveAll(one => one.Id == id);
                    return ($"{label}: done, and sent off", false);
                case "choose":
                    await Page.ChooseAsync(step.Text ?? string.Empty, id, document).ConfigureAwait(false);
                    await Page.RestAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                    return ($"{label}: done", true);
                case "scroll":
                    await Page.ScrollAsync(up: string.Equals(step.Text, "up", StringComparison.OrdinalIgnoreCase)).ConfigureAwait(false);
                    await Page.RestAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
                    return ($"{label}: done", false);
                case "read": return ($"{label}: below", false);
                case "back":
                    await Page.BackAsync(ct).ConfigureAwait(false);
                    return ("back: done", false);
                case "wait":
                    await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
                    await Page.RestAsync(ct: ct).ConfigureAwait(false);
                    return ("wait: done", false);
                case "ask":
                    if (await AskAsync(step.Text ?? "How should I go on?", yesNo: false).ConfigureAwait(false) is not { } words) return ("ask: no answer", false);
                    return ($"THE USER ANSWERS: {(words.Length == 0 ? "go on" : words)}", false);
                default: return ($"{label}: there is no such step", false);
            }
        }
        catch (WebPageException ex) { return ($"{label}: did not work: {ErrandPage.Explain(ex)}", false); }
    }

    /// <summary>From then on a form that posts counts there, also with nothing typed by it: where it was, where it went and where that led.</summary>
    private async Task SendingAsync(ErrandPress press, Func<Task> work)
    {
        bool counts = _rules.MessageIn(press, _place) is not null;
        void Counts(string? host) => _place = counts && host is { Length: > 0 } ? _place with { SentTo = _place.SentTo.Add(ErrandRules.SiteOf(host)) } : _place;
        Counts(_place.Host);
        Counts(Uri.TryCreate(press.To, UriKind.Absolute, out var to) ? to.Host : null);
        await work().ConfigureAwait(false);
        Counts(Page.Address?.Host);
    }

    /// <summary>Null when it may, else what the AI is told.</summary>
    private async Task<string?> MayDoAsync(ErrandStep step, PageElement? element, ErrandPress? press, CancellationToken ct)
    {
        if (_rules.RiskOf(step, element, _place, press) is not { } risk) return null;
        if (risk.IsNever) return $"not allowed: {risk.Why}";
        if (risk.Instead is { } instead)
        {
            _sentBack++;
            return $"not done, because {risk.Why}: {instead}";
        }
        string? words = await AskAsync(risk.Why, yesNo: true).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (words == Yes && risk.Once is { } once) _place = _place with { Agreed = _place.Agreed.Add(once) };
        return words is null ? "the user stopped it" : words == Yes ? null : $"the user said no{(words.Length == 0 ? string.Empty : $": {words}")}";
    }

    private async Task<string?> AskAsync(string question, bool yesNo)
    {
        string site = ErrandRules.SiteKey(_place);
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (_state.IsOver) return null;
            (_answer, _state, _asksFor) = (answer, ErrandState.Asking(question, yesNo), RequestedSitePolicy.Canonical(_place.Host));
        }
        _needs.Changed(this, true);
        string? words = await answer.Task.ConfigureAwait(false);
        // Their own words may go where they were asked for them, and nowhere else.
        if (words is not null and not Yes) _place = _place with { Told = _place.Told.SetItem(site, $"{_place.Told.GetValueOrDefault(site)} {words}") };
        return words;
    }

    internal static Uri? AddressOf(ErrandStep step)
    {
        if (step.Op == "search") return new Uri($"https://duckduckgo.com/?q={Uri.EscapeDataString(step.Text ?? string.Empty)}");
        string raw = (step.Url ?? step.Text ?? string.Empty).Trim();
        return Uri.TryCreate(raw.Contains("://", StringComparison.Ordinal) ? raw : $"https://{raw}", UriKind.Absolute, out var url) && url.Scheme is "http" or "https" &&
               (url.Host.Contains('.') || url.Host == "127.0.0.1") ? url : null;
    }

    // ---------------- what it says about itself ----------------

    /// <summary>How long it has been at it: "0:42".</summary>
    internal string Clock(DateTimeOffset now)
    {
        DateTimeOffset end;
        lock (_lock) end = _endedAt ?? now;
        int seconds = Math.Max(0, (int)(end - StartedAt).TotalSeconds);
        return seconds < 3_600 ? $"{seconds / 60}:{seconds % 60:00}" : $"{seconds / 3_600}:{seconds / 60 % 60:00}:{seconds % 60:00}";
    }

    internal Kept? IsKept(DateTimeOffset now)
    {
        lock (_lock)
        {
            if (_state.Is != ErrandState.Kind.Working || _isHeld || _wait is not { } wait || (now - wait.Since).TotalSeconds < 8) return null;
            return new Kept(wait.For, (int)(now - wait.Since).TotalSeconds);
        }
    }

    internal string StateName => State switch
    {
        { Is: ErrandState.Kind.Working } => "working",
        { Is: ErrandState.Kind.Asking, IsYesNo: true } => "waits for a yes or no in its window",
        { Is: ErrandState.Kind.Asking } => "asks the user something",
        { Is: ErrandState.Kind.Done } => "done",
        _ => "stopped"
    };

    /// <summary>The same with how far it is, for the model.</summary>
    internal string Progress(DateTimeOffset now)
    {
        if (State.Is != ErrandState.Kind.Working) return StateName;
        string kept = IsKept(now) is { } wait ? $", has waited {wait.Seconds} s for {wait.By}" : string.Empty;
        return $"{StateName} for {Clock(now)} min, looked at {Looks} page{(Looks == 1 ? string.Empty : "s")}{kept}";
    }

    /// <summary>What it says about itself, the page's words included.</summary>
    public string Words => State is { Is: not ErrandState.Kind.Working } state ? state.Text : Note;

    /// <summary>What it says about itself. A task that hears nothing for a while says that too, or it would look dead.</summary>
    public string WordsAt(DateTimeOffset now) => Words + (IsKept(now) is { } wait ? $", waiting for {wait.By}" : string.Empty);
}
