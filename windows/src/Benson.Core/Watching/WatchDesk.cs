using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Networking;

namespace Benson.Core.Watching;

/// <summary>
/// The windows Benson keeps an eye on for the user. Looking is free: the AI is asked only once something in the window has
/// changed (<see cref="WatchEye"/>), and Benson takes over only when it is free and the user's hands are still.
/// </summary>
public sealed class WatchDesk(WatchDesk.Means means)
{
    public const int Most = 3;
    /// <summary>Nobody waits for it any more after that.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromHours(8);
    internal const int MostFailures = 8;
    /// <summary>The first look or two can fail while a window opens. More than that is for the user to know.</summary>
    private const int MostLooksWithoutAPicture = 4;
    private const int PauseInTrouble = 3_000;
    private const int MostTimesClosed = 3;

    public enum NewsKind
    {
        /// <summary>What they wanted to know has happened.</summary>
        Happened,
        /// <summary>It can't happen any more, and why, in the words of the AI.</summary>
        Over,
        /// <summary>Benson has stopped looking, and why: the first half of a sentence.</summary>
        GaveUp
    }

    public readonly record struct News(NewsKind Kind, string Text);

    /// <summary>What the desk needs from the rest of Benson.</summary>
    public sealed record Means
    {
        public required Func<OpenWindow, CancellationToken, Task<WindowLook>> Look { get; init; }
        /// <summary>The picture as the AI may see it. Null when it may not.</summary>
        public required Func<WindowPicture, OpenWindow, CancellationToken, Task<byte[]?>> Show { get; init; }
        public required Func<string, IReadOnlyList<SideRequest.Picture>, CancellationToken, Task<(string Text, double CostUsd)>> Ask { get; init; }
        public required Func<bool> IsLimitReached { get; init; }
        /// <summary>It has cost more than a command may without a question.</summary>
        public required Func<WatchOrder, CancellationToken, Task<bool>> MayGoOn { get; init; }
        /// <summary>Benson works itself, or the screen is locked: nothing is looked at.</summary>
        public required Func<bool> MustWait { get; init; }
        /// <summary>Something lies all over it. A browser stops drawing then, so what it shows may be old.</summary>
        public required Func<OpenWindow, bool> IsCovered { get; init; }
        /// <summary>Benson is free, and the user's hands are still.</summary>
        public required Func<WatchOrder, bool> MayTakeOver { get; init; }
        /// <summary>Gives back the window that was in front before, when it was another one.</summary>
        public required Func<WatchOrder, CancellationToken, Task<OpenWindow?>> BringForward { get; init; }
        public required Action<WatchOrder, OpenWindow?> TakeOver { get; init; }
        public required Action<WatchOrder, News> Tell { get; init; }
        /// <summary>The line in the bar and the menu, or null when nothing is watched any more.</summary>
        public required Action<string?> Changed { get; init; }
        public required Action<string> Log { get; init; }
        public Func<long> Now { get; init; } = static () => Environment.TickCount64;
        public Func<int, CancellationToken, Task> Sleep { get; init; } = Task.Delay;
    }

    private sealed class Watched(WatchOrder order, byte[]? before, string? ownSteps)
    {
        public WatchOrder Order = order;
        /// <summary>The window from before, and what Benson did itself after that.</summary>
        public byte[]? Before = before;
        public readonly string? OwnSteps = ownSteps;
        /// <summary>The model saw the first one. From then on it is the window as it was when nothing had happened yet.</summary>
        public bool IsBeforeOwnSteps = true;
        /// <summary>It has happened, and the user is still at the keyboard.</summary>
        public bool IsHeldUp;
        /// <summary>Why Benson can't see it at the moment, for the bar.</summary>
        public string? Trouble;
        public readonly CancellationTokenSource Stop = new();
    }

    private readonly object _lock = new();
    private readonly List<Watched> _watched = [];
    private Task _following = Task.CompletedTask;

    public IReadOnlyList<WatchOrder> Orders { get { lock (_lock) return [.. _watched.Select(static w => w.Order)]; } }

    /// <summary>Over once nothing is being followed any more.</summary>
    internal Task Following { get { lock (_lock) return _following; } }

    /// <param name="before">The window as the model saw it when it decided to wait.</param>
    /// <param name="ownSteps">What it did after that.</param>
    /// <returns>False when enough is being watched already.</returns>
    public bool Start(WatchOrder order, byte[]? before, string? ownSteps)
    {
        // The same thing again takes the place of the one before.
        End(o => o.Window.App.MainWindowHandle == order.Window.App.MainWindowHandle && o.Condition.Equals(order.Condition, StringComparison.OrdinalIgnoreCase));
        var one = new Watched(order, before, ownSteps);
        lock (_lock)
        {
            if (_watched.Count >= Most) return false;
            _watched.Add(one);
        }
        means.Log($"Watching ({order.Window.App.AppName}): until {order.Condition}");
        Changed();
        lock (_lock) _following = Task.WhenAll(_following, Task.Run(() => FollowAsync(one)));
        return true;
    }

    /// <summary>Ends all of them, or the ones it is about. Returns those.</summary>
    public IReadOnlyList<WatchOrder> End(Func<WatchOrder, bool>? isMeant = null)
    {
        List<Watched> over;
        lock (_lock)
        {
            over = _watched.FindAll(w => isMeant?.Invoke(w.Order) ?? true);
            _watched.RemoveAll(over.Contains);
        }
        if (over.Count == 0) return [];
        foreach (var one in over) one.Stop.Cancel();
        Changed();
        return [.. over.Select(static w => w.Order)];
    }

    /// <summary>By the words the model was given for it, or the ones it makes of them.</summary>
    public IReadOnlyList<WatchOrder> End(string called)
    {
        static HashSet<string> Words(string text) =>
            [.. string.Concat(text.ToLowerInvariant().Select(static c => char.IsLetterOrDigit(c) ? c : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        var wanted = Words(called);
        if (wanted.Count == 0) return End();
        var fits = Orders.Select(o => (o.Id, Share: (double)Words(o.Condition).Count(wanted.Contains) / wanted.Count)).ToList();
        double best = fits.Count == 0 ? 0 : fits.Max(static f => f.Share);
        if (best < 0.5) return [];
        var meant = fits.Where(f => f.Share == best).Select(static f => f.Id).ToHashSet();
        return End(o => meant.Contains(o.Id));
    }

    /// <summary>What a task has cost that began to watch something.</summary>
    public void Add(double usd, IReadOnlyCollection<Guid> to)
    {
        if (usd <= 0) return;
        lock (_lock)
            foreach (var one in _watched.Where(w => to.Contains(w.Order.Id))) one.Order = one.Order with { SpentUsd = one.Order.SpentUsd + usd };
    }

    private string? Line()
    {
        lock (_lock)
            return _watched.Exists(static w => w.IsHeldUp) ? "Waiting for you to pause"
                : _watched.Find(static w => w.Trouble is not null)?.Trouble ?? WatchOrder.Summary(Orders);
    }

    /// <summary>Whoever is last says what is true: two of them can end at the same moment.</summary>
    private void Changed()
    {
        string? line;
        do means.Changed(line = Line());
        while (line != Line());
    }

    private bool IsStillWatched(Watched one) { lock (_lock) return _watched.Contains(one); }

    /// <summary>Gives it up from within its own loop, which then ends by itself. False when somebody else has ended it before.</summary>
    private bool Finish(Watched one, News? news = null)
    {
        lock (_lock) if (!_watched.Remove(one)) return false;
        Changed();
        if (news is { } said) means.Tell(one.Order, said);
        return true;
    }

    private void GiveUp(Watched one, string why) => Finish(one, new(NewsKind.GaveUp, why));

    private void IsInTrouble(Watched one, string? trouble)
    {
        if (one.Trouble == trouble) return;
        lock (_lock) one.Trouble = trouble;
        if (IsStillWatched(one)) Changed();
    }

    // ---------------- looking ----------------

    private async Task FollowAsync(Watched one)
    {
        try
        {
            await LookUntilItHappensAsync(one, one.Stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (one.Stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            means.Log($"Watching has broken off: {ex.GetType().Name}");
            GiveUp(one, "Something went wrong");
        }
    }

    private async Task LookUntilItHappensAsync(Watched one, CancellationToken ct)
    {
        var eye = new WatchEye();
        int failures = 0, timesClosed = 0, timesHidden = 0;
        bool wasRefused = false;
        string app = one.Order.Window.App.AppName, unseen = $"Can't see the {app} window";
        while (true)
        {
            await means.Sleep(one.Trouble is null ? eye.Pause(means.Now()) : PauseInTrouble, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (means.MustWait()) continue;
            if (DateTimeOffset.UtcNow - one.Order.StartedAt > Longest)
            {
                GiveUp(one, $"It has not happened for {Longest.TotalHours:0} hours");
                return;
            }

            var look = await means.Look(one.Order.Window, ct).ConfigureAwait(false);
            using var picture = look.Picture;
            if (look.IsClosed)
            {
                if (++timesClosed < MostTimesClosed) continue;
                GiveUp(one, "The window is closed");
                return;
            }
            if (picture is null)
            {
                if (++timesHidden == MostLooksWithoutAPicture)
                {
                    means.Log($"Watching, no picture: {look.Why}");
                    IsInTrouble(one, unseen);
                }
                continue;
            }
            (timesClosed, timesHidden) = (0, 0);
            IsInTrouble(one, means.IsCovered(one.Order.Window) ? $"Covered: bring the {app} window into view" : wasRefused ? unseen : null);
            if (Glimpse.Of(picture) is not { } glimpse || means.MustWait() || !eye.IsWorthAsking(glimpse, means.Now())) continue;
            ct.ThrowIfCancellationRequested();

            if (means.IsLimitReached())
            {
                GiveUp(one, "Today's spending limit is reached");
                return;
            }
            if (one.Order.SpentUsd is var spent && spent >= one.Order.AsksAtUsd)
            {
                bool goesOn = await means.MayGoOn(one.Order, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (!goesOn)
                {
                    GiveUp(one, $"It had cost {SpendingGuard.FormatUsd(spent)}");
                    return;
                }
                lock (_lock) one.Order = one.Order with { AsksAtUsd = SpendingGuard.NextCheckpoint(one.Order.AsksAtUsd, spent) };
                // The answer can have taken a while, so the window is looked at anew.
                continue;
            }

            byte[]? shown = await means.Show(picture, one.Order.Window, ct).ConfigureAwait(false);
            wasRefused = shown is null;
            if (shown is null)
            {
                // A page that is hidden from Benson. It goes on once another one is there.
                IsInTrouble(one, unseen);
                eye.GotNoAnswer(means.Now());
                continue;
            }

            WatchQuestion.Answer? answer;
            try
            {
                // All the looks of one watch are one command (Benson Pro).
                var (text, cost) = await Security.BensonPro.AsOneAsync(one.Order.Id.ToString("D"), () => means.Ask(
                    WatchQuestion.Words(one.Order, one.IsBeforeOwnSteps ? one.OwnSteps : null, hasBefore: one.Before is not null),
                    one.Before is { } before ? [new("BEFORE", before), new("NOW", shown)] : [new("NOW", shown)],
                    ct)).ConfigureAwait(false);
                lock (_lock) one.Order = one.Order with { SpentUsd = one.Order.SpentUsd + cost };
                answer = WatchQuestion.AnswerIn(text);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                if (++failures >= MostFailures || !SideRequest.MayPass(ex))
                {
                    GiveUp(one, SideRequest.Explain(ex).Split('.')[0]);
                    return;
                }
                eye.GotNoAnswer(means.Now());
                await means.Sleep(Math.Min(5_000 << (failures - 1), 60_000), ct).ConfigureAwait(false);
                continue;
            }
            ct.ThrowIfCancellationRequested();
            failures = 0;
            switch (answer?.Kind)
            {
                case WatchQuestion.AnswerKind.Happened:
                    means.Log($"Watching, it has happened: {answer.Value.What}");
                    await HasHappenedAsync(one, answer.Value.What, ct).ConfigureAwait(false);
                    return;
                case WatchQuestion.AnswerKind.Over:
                    means.Log($"Watching, it can no longer happen: {answer.Value.What}");
                    Finish(one, answer.Value.What.Length == 0 ? new(NewsKind.GaveUp, "It can't happen any more") : new(NewsKind.Over, answer.Value.What));
                    return;
                default:
                    means.Log("Watching, not yet");
                    eye.MeantNothing(glimpse, means.Now());
                    if (one.IsBeforeOwnSteps) (one.Before, one.IsBeforeOwnSteps) = (shown, false);
                    break;
            }
        }
    }

    private async Task HasHappenedAsync(Watched one, string what, CancellationToken ct)
    {
        if (one.Order.IsOnlyToTell)
        {
            while (means.MustWait()) await means.Sleep(200, ct).ConfigureAwait(false);
            Finish(one, new(NewsKind.Happened, what));
            return;
        }
        long since = means.Now();
        OpenWindow? from = null;
        do
        {
            while (!means.MayTakeOver(one.Order))
            {
                if (means.Now() - since > 2_000 && !one.IsHeldUp)
                {
                    lock (_lock) one.IsHeldUp = true;
                    Changed();
                }
                await means.Sleep(200, ct).ConfigureAwait(false);
            }
            from = await means.BringForward(one.Order, ct).ConfigureAwait(false) ?? from;
            ct.ThrowIfCancellationRequested();
        }
        while (!means.MayTakeOver(one.Order));
        if (Finish(one)) means.TakeOver(one.Order, from);
    }
}
