using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.Vision;
using Benson.Core.Watching;

namespace Benson.Core.Brain;

/// <summary>Keeping an eye on a window for the user, and doing what they want once it shows it (<see cref="WatchDesk"/>).</summary>
public sealed partial class JarvisOrchestrator
{
    /// <summary>What a command was waiting for has happened.</summary>
    /// <param name="From">The window that was in front until then. Null when it was the same one.</param>
    /// <param name="At">When, in the time of <see cref="Environment.TickCount64"/>.</param>
    private sealed record WatchedTurn(WatchOrder Order, OpenWindow? From, long At);

    /// <summary>How long nobody has to have touched anything: in the window that is watched, and in any other.</summary>
    private const int StillThereMs = 800, StillElsewhereMs = 2_500;
    /// <summary>After this long the user is not at the computer, and what they are told waits for them.</summary>
    private const int AwayMs = 60_000;

    private readonly WatchDesk _desk;

    /// <summary>Whether nobody can see the screen now. The app knows that from the system.</summary>
    public Func<bool>? IsScreenLocked { get; set; }

    /// <summary>Tests answer here instead of a model.</summary>
    internal Func<SideRequest, CancellationToken, Task<SideRequest.Reply>> AskAside { get; set; } = static (request, ct) => request.SendAsync(ct);

    internal WatchDesk Desk => _desk;

    private WatchDesk NewDesk() => new(new WatchDesk.Means
    {
        Look = LookAtAsync,
        Show = PictureForAIAsync,
        Ask = AskAboutPicturesAsync,
        IsLimitReached = () => SpendingGuard.IsOverDailyLimit(_state.TodaySpendUsd, _state.SpendLimitTodayUsd),
        MayGoOn = MayGoOnWatchingAsync,
        MustWait = () => CannotWatchNow,
        IsCovered = IsCoveredPage,
        MayTakeOver = MayTakeOver,
        BringForward = BringWatchedForwardAsync,
        TakeOver = TakeOver,
        Tell = Tell,
        Changed = line => _state.ActiveWatcherSummary = line,
        Log = _state.AppendLog
    });

    /// <summary>The model in use, for a question on the side.</summary>
    private SideRequest.Route? SideRoute(ModelTier tier)
    {
        if (ResolveProviderRoute() is not { } route) return null;
        var api = route.PrimaryClient is ChatGPTPlanClient ? SideRequest.Api.ChatGPTPlan
            : route.PrimaryClient is AnthropicClient ? SideRequest.Api.Messages
            : route.PrimaryClient is OpenAIClient ? SideRequest.Api.Responses : SideRequest.Api.Chat;
        return new(api, route.ModelIdFor(tier), route.ApiKey, route.CustomBaseUrl, api == SideRequest.Api.ChatGPTPlan ? _state.ChatGPT : null) { Label = route.Label };
    }

    // ---------------- the step ----------------

    /// <summary>
    /// Keeps an eye on a window from now on. What runs once it has happened is what the user said, not what the model writes
    /// here.
    /// </summary>
    private async Task<SingleExecResult> WatchAsync(StepRun run, ActionStep step, CancellationToken ct)
    {
        if (_vision.WhyNoWindowPictures is { } why) return new(false, $"{why}, so nothing can be watched here. Tell the user");
        if (SideRoute(ModelTier.Vision) is null) return new(false, "no model is set up");
        string? target = string.IsNullOrWhiteSpace(step.Target) ? null : step.Target.Trim();
        if (WindowToWatch(target) is not { } window)
            return new(false, target is null ? "no window in front that can be watched: open it first"
                : RedactIfEnabled($"no open window goes by \"{(target.Length > 60 ? target[..60] : target)}\": leave `target` out for the one in front"));

        var before = run.Tracker.Watched?.Order;
        string words;
        // The next round goes by the order, and by what the user has said since.
        lock (_lock) words = string.Join('\n', run.Tracker.Planned is { } planned ? [planned, .. _saidThisTask] : _saidThisTask);
        if (WatchOrder.Of(step.Condition, step.ThenCommand, words, window) is not { } order) return new(false, "missing condition: say what the window will show by then");
        // The rounds of one order are paid for together.
        if (before is not null) order = order with { SpentUsd = before.SpentUsd, AsksAtUsd = before.AsksAtUsd };

        // What the model has just looked at, unless it went somewhere else since. The other side can be quick, so the window as
        // it is now may hold the answer already.
        bool isElsewhere = run.Story.Exists(static s => s.Step.Op is "open_app" or "open_url" or "focus_window" or "switch_tab" or "close_tab" or "close_app");
        byte[]? seen = isElsewhere || run.Frame is not { } frame ? null : await Task.Run(() => PartWith(window, frame), ct).ConfigureAwait(false);
        string ownSteps = string.Join("; ", run.Story.Where(static s => s.Ok).Select(static s => s.Detail));
        ct.ThrowIfCancellationRequested();

        lock (_lock) run.Tracker.StartedToWatch.Add(order.Id);
        if (!_desk.Start(order, seen, ownSteps))
        {
            lock (_lock) run.Tracker.StartedToWatch.Remove(order.Id);
            return new(false, $"{WatchDesk.Most} things are being watched already: one has to end first");
        }
        if (before is null) lock (_lock) _doneOutOfSight.Add(order.Promise);
        return new(true, $"watching {window.App.AppName} until {order.Condition}. Finish now with more_steps false: you are called when it has happened");
    }

    /// <summary>
    /// Ends the watch that the reply has just begun when it was only a wait. What another watch has called for is about the next
    /// time, so there it stays.
    /// </summary>
    private void TakeBackWait(StepRun run, bool goesOn)
    {
        if (run.Tracker.Watched is not null || run.Story.LastOrDefault() is not { } last || !WatchOrder.IsOnlyAWait(last, goesOn)) return;
        Guid id;
        lock (_lock)
        {
            if (run.Tracker.StartedToWatch is not [.., var newest]) return;
            id = newest;
            run.Tracker.StartedToWatch.Remove(id);
        }
        foreach (var order in _desk.End(o => o.Id == id))
            lock (_lock) _doneOutOfSight.RemoveAll(line => line == order.Promise);
        run.Confirm(last.Step, ok: true, WatchOrder.OnlyAWait);
        _state.AppendLog("Not watching: it was only a wait for the next look");
    }

    /// <summary>The window that goes by <paramref name="name"/>, else the one in front. Null for one that is hidden from Benson.</summary>
    private OpenWindow? WindowToWatch(string? name = null)
    {
        var excluded = _state.ExcludedAppNameSet();
        if (name is not null) return WindowNamed(name, excluded);
        var front = _ax.GetFrontmostApp();
        return front.MainWindowHandle != IntPtr.Zero && _ax.WindowNow(new OpenWindow(string.Empty, front)) is { } window && !IsHidden(window, excluded) ? window : null;
    }

    private bool IsInFront(OpenWindow window) => _ax.GetFrontmostApp().MainWindowHandle == window.App.MainWindowHandle;

    /// <summary>The part of a picture of the screen in which the window stands, so that it can be laid beside one of the window alone.</summary>
    private byte[]? PartWith(OpenWindow window, CapturedFrame frame) =>
        _ax.PlacementOf(window.App.MainWindowHandle) is { IsMinimized: false } place && PartOf(frame.EncodedSize, frame.LogicalBounds, place.Frame) is { } part
            ? _vision.Cut(frame.JpegData, part) : null;

    /// <summary>Where a window stands in a picture of the screen. Null when the window was not all in it.</summary>
    internal static RectI? PartOf(SizeD picture, RectD shows, RectD window)
    {
        if (shows.IsEmpty || window.IsEmpty) return null;
        const double edge = 4;
        if (window.Left < shows.Left - edge || window.Top < shows.Top - edge || window.Right > shows.Right + edge || window.Bottom > shows.Bottom + edge) return null;
        double x = picture.Width / shows.Width, y = picture.Height / shows.Height;
        int left = Math.Max(0, (int)Math.Floor((window.Left - shows.Left) * x)), top = Math.Max(0, (int)Math.Floor((window.Top - shows.Top) * y));
        int right = (int)Math.Min(picture.Width, Math.Ceiling((window.Right - shows.Left) * x)), bottom = (int)Math.Min(picture.Height, Math.Ceiling((window.Bottom - shows.Top) * y));
        return right > left && bottom > top ? new RectI(left, top, right - left, bottom - top) : null;
    }

    // ---------------- looking ----------------

    private Task<WindowLook> LookAtAsync(OpenWindow window, CancellationToken ct)
    {
        if (_ax.WindowNow(window) is not { } now) return Task.FromResult(WindowLook.Closed);
        return IsHidden(now, _state.ExcludedAppNameSet())
            ? Task.FromResult(WindowLook.Hidden("it is left out of what Benson sees"))
            : _vision.LookAtAsync(now.App.MainWindowHandle, ct);
    }

    /// <summary>Whether the window shows nothing that is hidden from Benson, as of now: for a browser its page is looked up first.</summary>
    private bool MayBeShown(OpenWindow window)
    {
        if (_state.EnablePrivacyShield && SensitiveSiteGuard.IsBrowser(window.App)) SensitiveSiteGuard.Shared.Refresh();
        if (_ax.WindowNow(window) is not { } now || IsHidden(now, _state.ExcludedAppNameSet())) return false;
        return !_state.EnablePrivacyShield || !SensitiveSiteGuard.IsBrowser(now.App) || !SensitiveSiteGuard.Shared.ShowsHiddenPage(now);
    }

    private async Task<byte[]?> PictureForAIAsync(WindowPicture picture, OpenWindow window, CancellationToken ct) =>
        await Task.Run(() => MayBeShown(window), ct).ConfigureAwait(false)
            ? await _vision.ForAIAsync(picture, _state.EnablePrivacyShield, ct).ConfigureAwait(false) : null;

    private async Task<(string Text, double CostUsd)> AskAboutPicturesAsync(string words, IReadOnlyList<SideRequest.Picture> pictures, CancellationToken ct)
    {
        if (SideRoute(ModelTier.Vision) is not { } route) throw LLMClientException.MissingApiKey();
        var reply = await AskAside(new SideRequest(route, WatchQuestion.Instructions, RedactIfEnabled(words), pictures), ct).ConfigureAwait(false);
        if (reply.Usage is not { } usage) return (reply.Text, 0);
        _state.RecordUsage(usage.InputTokens, usage.CachedReadTokens, usage.OutputTokens, usage.EstimatedUsd, route.Label);
        return (reply.Text, usage.EstimatedUsd);
    }

    private static bool IsUntrustedContentApp(string name) => OrchestratorHelpers.UntrustedContentApps.Contains(PrivacyAppPolicy.NormalizeProcessName(name));

    private bool IsCoveredPage(OpenWindow window)
    {
        if (!_vision.CoveredPagesStandStill || !SensitiveSiteGuard.IsBrowser(window.App)) return false;
        var fromTop = _ax.WindowsFromTop().Where(static w => w.App.Pid != Environment.ProcessId).ToList();
        return fromTop.Count > 0 && !WindowsInView.Of(fromTop).Exists(w => w.Window.App.MainWindowHandle == window.App.MainWindowHandle);
    }

    // ---------------- whose turn it is ----------------

    /// <summary>Nothing is looked at while Benson works itself, is being spoken to, or nobody can see the screen.</summary>
    private bool CannotWatchNow
    {
        get
        {
            lock (_lock) if (_hasRunningTask || _endCheckOf is not null) return true;
            return IsHearingNewerWords || IsScreenLocked?.Invoke() == true;
        }
    }

    private bool MayTakeOver(WatchOrder order)
    {
        if (CannotWatchNow || IsPausedByUser || _state.Phase is not (JarvisPhase.Sleeping or JarvisPhase.Error) || _state.PendingConfirmation is not null ||
            _tts.IsSpeaking || _overlay.IsTyping) return false;
        // Whoever moves there may not be done yet, and no window should jump up while the user types in another one.
        return Environment.TickCount64 - _input.LastInputAt > (IsInFront(order.Window) ? StillThereMs : StillElsewhereMs);
    }

    private async Task<OpenWindow?> BringWatchedForwardAsync(WatchOrder order, CancellationToken ct)
    {
        if (IsInFront(order.Window) || _ax.WindowNow(order.Window) is not { } there) return null;
        var front = WindowToWatch();
        await ComeForwardAsync(there.App, ct).ConfigureAwait(false);
        _vision.InvalidateBuffer();
        return front;
    }

    /// <summary>It has happened, and there is something to do. Like a scheduled command it is one that nobody vouches for at this moment.</summary>
    private void TakeOver(WatchOrder order, OpenWindow? from)
    {
        var turn = new WatchedTurn(order, from, Environment.TickCount64);
        _overlay.RunOnUiThread(() => StartUserCommand(order.Words, fromOpenSession: false, preserveTaintSkipHostSeed: true, address: null, turn));
    }

    /// <summary>What Benson did because something had happened is done.</summary>
    private void LeaveWatched(WatchedTurn turn, RunTracker run)
    {
        bool goesOn;
        lock (_lock)
        {
            if (_hasRunningTask) return;
            goesOn = run.StartedToWatch.Count > 0;
        }
        if (!goesOn)
        {
            _state.ShowBarNote("Done watching");
            return;
        }
        // It goes on, and until the next time the screen is the user's again.
        if (turn.From is { } front && _input.LastHumanInputAt < turn.At && _ax.WindowNow(front) is { } there) _ax.ActivateWindow(there.App.MainWindowHandle, there.App.ProcessName);
    }

    // ---------------- telling, asking, ending ----------------

    private void Tell(WatchOrder order, WatchDesk.News news)
    {
        string text = news.Kind switch
        {
            WatchDesk.NewsKind.Happened => news.Text.Length == 0 ? $"It has happened: {order.Condition}." : news.Text,
            WatchDesk.NewsKind.Over => news.Text,
            _ => $"{news.Text}, so I'm no longer watching until {order.Condition}."
        };
        _state.AppendLog($"Jarvis: {text}");
        var app = order.Window.App;
        lock (_lock)
        {
            // The AI has written it from what a window shows.
            if (IsUntrustedContentApp(app.AppName) || IsUntrustedContentApp(app.ProcessName)) _sessionWebTainted = true;
            AddOwnWordsLocked($"Replied: {PrivacyRedactor.RedactText(text)}");
        }
        _cues.Play(SoundCue.Done, isAwaited: true);
        // Someone who is away reads it when they are back.
        bool isAway = Environment.TickCount64 - _input.LastInputAt > AwayMs;
        Away.HasNews(text);
        _state.ShowReply(text, isAway ? 600 : 60, actionLabel: IsInFront(order.Window) ? null : "Show", action: () =>
        {
            if (_ax.WindowNow(order.Window) is { } there) _ax.ActivateWindow(there.App.MainWindowHandle, there.App.ProcessName);
        });
    }

    private async Task<bool> MayGoOnWatchingAsync(WatchOrder order, CancellationToken ct)
    {
        bool goesOn = await AskAboutSpendingAsync(
            SpendingGuard.CheckpointQuestion(order.SpentUsd),
            SpendingGuard.CheckpointReason,
            SpendingGuard.CheckpointSpokenPrompt(order.SpentUsd),
            order.Words).ConfigureAwait(false);
        if (!HasRunningTask) RestAfterWork();
        return goesOn;
    }

    /// <summary>The x in the bar, the menu, or "stop watching".</summary>
    public void StopWatching()
    {
        if (_desk.End().Count == 0) return;
        _cues.Play(SoundCue.Abort);
        _state.AppendLog("Stopped watching");
        _state.ShowBarNote("Stopped watching");
    }

    /// <summary>"Stop watching", or just "stop" while nothing else goes on: that is about the background tasks too.</summary>
    private bool StopsWatching(string said)
    {
        bool isWatching = _desk.Orders.Count > 0;
        if (!isWatching && Errands?.IsAtWork != true) return false;
        string words = string.Join(' ', DesktopCommand.BareWords(WakeWordMatcher.StripLeadingWakeWord(said, _state.WakeWord) ?? said) ?? []);
        if (isWatching && WatchOrder.IsStop(words))
        {
            StopWatching();
            return true;
        }
        if (HasRunningTask || words.Count(static c => c == ' ') > 1 || !VoiceCommandParsers.IsExplicitStopIntent(words, _state.WakeWord) || EndWhatGoesOn() is not { } ended) return false;
        _cues.Play(SoundCue.Abort);
        _state.AppendLog(ended);
        _state.ShowBarNote(ended);
        return true;
    }
}
