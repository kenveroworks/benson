using System.Diagnostics;
using Benson.Core.Accessibility;
using Benson.Core.Audio;
using Benson.Core.Browser;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>Going to the desktop, back to an app that was in front earlier, and putting windows side by side.</summary>
public sealed partial class JarvisOrchestrator
{
    /// <summary>How long a window may take to come forward, and how long the first one of an app that has just been started.</summary>
    private const int ComesForwardMs = 1_500, FirstWindowMs = 5_000;

    private PageOpenedInFront _pageOpenedInFront;
    /// <summary>The last task that put windows where the user wants them.</summary>
    private Guid _windowsArrangedBy;

    /// <summary>Uncovers the desktop, and reports what the system says about it.</summary>
    private async Task<DesktopOutcome> GoToDesktopAsync(CancellationToken ct)
    {
        long began = Stopwatch.GetTimestamp();
        _vision.InvalidateBuffer();
        var outcome = await DesktopCommand.RunAsync(
            () => new DesktopState(_ax.ScreenCovered(), _vision.CurrentRingHash()),
            method => method == DesktopMethod.ShowDesktop ? _ax.ShowDesktop() : _ax.MinimizeWindows(),
            ms => Task.Delay(ms, ct), ct).ConfigureAwait(false);
        _vision.InvalidateBuffer();
        _state.AppendLog($"Desktop: {outcome.Detail}{(outcome.By is { } by ? $" ({by})" : "")}, {Stopwatch.GetElapsedTime(began).TotalMilliseconds:0} ms");
        return outcome;
    }

    /// <summary>How long the system may take to show all windows, and how often it is asked.</summary>
    private const int AllWindowsMs = 1_300, AllWindowsEveryMs = 60;

    /// <summary>Mission Control, Task View, Activities: whichever this system has.</summary>
    private async Task<(bool Worked, string Detail)> ShowAllWindowsAsync(CancellationToken ct)
    {
        long began = Stopwatch.GetTimestamp();
        string detail = "this computer has no view of all open windows";
        bool worked = _ax.IsShowingAllWindows() == true;
        if (worked) detail = "all open windows were showing already";
        else
        {
            _vision.InvalidateBuffer();
            bool isAsked = _ax.ShowAllWindows();
            if (!isAsked && _ax.KeysForAllWindows is { } keys)
            {
                _input.PressHotkey(keys);
                isAsked = true;
            }
            if (isAsked)
            {
                bool? isShowing = null;
                for (int waited = 0; waited < AllWindowsMs; waited += AllWindowsEveryMs)
                {
                    if ((isShowing = _ax.IsShowingAllWindows()) != false) break;
                    await Task.Delay(AllWindowsEveryMs, ct).ConfigureAwait(false);
                }
                worked = isShowing != false;
                detail = isShowing switch { true => "all open windows are showing now (checked)", null => "asked the system to show all open windows", _ => "the view of all open windows did not come" };
            }
            _vision.InvalidateBuffer();
        }
        _state.AppendLog($"All windows: {detail}, {Stopwatch.GetElapsedTime(began).TotalMilliseconds:0} ms");
        return (worked, detail);
    }

    /// <summary>1 after the user had all windows shown while a task is at work, until the task goes on.</summary>
    private int _isInAllWindows;

    /// <summary>
    /// Closes the view of all windows where it is on screen. Benson's bar and its questions lie behind it on Windows and in GNOME,
    /// and so does the app that a task works in.
    /// </summary>
    /// <returns>Whether it was on screen.</returns>
    public bool LeaveAllWindows()
    {
        if (_ax.IsShowingAllWindows() != true) return false;
        if (!_ax.LeaveAllWindows()) _input.PressKey("escape");
        _vision.InvalidateBuffer();
        _state.AppendLog("All windows: closed again");
        return true;
    }

    /// <summary>"Show desktop", "Mission Control". Null when it is none of these, or this computer has no such view, and the model takes it.</summary>
    /// <returns>What was done, with its step. No step: the user was told that it did not work.</returns>
    private async Task<(string Detail, ActionStep? Step)?> WentToSystemViewAsync(string command, CancellationToken ct)
    {
        var view = SystemViews.Asked(command);
        if (view is null && SystemViews.SoundsLike(command) is { } guess && (guess.IsSure || await WasHeardWrongAsync(guess.Words, command).ConfigureAwait(false)))
        {
            _state.AppendLog($"\"{command}\" was taken for \"{guess.Words}\"");
            view = guess.View;
        }
        switch (view)
        {
            case SystemView.Desktop:
                var desktop = await GoToDesktopAsync(ct).ConfigureAwait(false);
                if (desktop.Worked) return ($"desktop: {desktop.Detail}", new() { Op = "open_app", Target = "desktop" });
                _state.ShowReply(desktop.Reply, 4.0);
                return (desktop.Detail, null);
            case SystemView.AllWindows:
                var all = await ShowAllWindowsAsync(ct).ConfigureAwait(false);
                return all.Worked ? (all.Detail, new() { Op = "open_app", Target = "Mission Control" }) : null;
            default:
                return null;
        }
    }

    /// <summary>A small question to the model in use, about half a second. A no where it cannot be asked.</summary>
    private async Task<bool> WasHeardWrongAsync(string meant, string said)
    {
        const EarlyQuestion question = EarlyQuestion.WasHeardWrong;
        return await AskEarly(question.Instructions(), question.Words(meant, said), EarlyQuestionClient.YesOrNoTokens).ConfigureAwait(false) is { } reply && EarlyQuestions.IsYes(reply.Text);
    }

    /// <summary>
    /// "Show desktop" or "Mission Control", said while a task is at work: done at once, and the task goes on. A task that
    /// only waits for its last step to settle would hold them up for seconds.
    /// </summary>
    private bool GoesToSystemView(string said)
    {
        if (SystemViews.Asked(said) is null && SystemViews.SoundsLike(said) is not { IsSure: true }) return false;
        _ = Task.Run(async () =>
        {
            try
            {
                if (await WentToSystemViewAsync(said, CancellationToken.None).ConfigureAwait(false) is { Step.Target: "Mission Control" }) Volatile.Write(ref _isInAllWindows, 1);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { _state.AppendLog($"\"{said}\" did not work: {ex.Message}"); }
        });
        EndVoiceHold("carried on (went there)");
        return true;
    }

    /// <summary>Called before Benson opens a page, while the app that was in front still is.</summary>
    private void WillOpenPage()
    {
        if (!IsBrowserFrontmost()) return;
        var front = _ax.GetFrontmostApp();
        int before = EarlierApps.Of(_ax.SwitchableWindows(), front).FirstOrDefault()?.App.Pid ?? 0;
        lock (_lock) _pageOpenedInFront = new(front.Pid, before);
    }

    /// <summary>The app "switch back" and "what I had open before" mean. Null when there is none, or it is hidden from Benson.</summary>
    private OpenWindow? PreviousApp(List<OpenWindow> earlier, IReadOnlySet<string> excluded) =>
        earlier.FirstOrDefault() is { } last && !IsAppProtectedOrPrivacyBlocked(last.App.AppName, last.App.ProcessName, last.App.Pid, excluded) ? last : null;

    private string? PreviousAppName(RunningAppInfo front, IReadOnlySet<string> excluded) =>
        PreviousApp(EarlierApps.Of(_ax.SwitchableWindows(), front), excluded)?.App.AppName is { Length: > 0 } name
            ? OrchestratorHelpers.SanitizeUntrustedPayload(name.ReplaceLineEndings(" "))
            : null;

    /// <summary>
    /// "Switch back": the app that was in front before this one. When it could mean something else, the model decides.
    /// "Go back to my terminal": an app that was in front earlier, by its name.
    /// </summary>
    private async Task<bool> SwitchedBackAsync(string command, IReadOnlySet<string> excluded, CancellationToken ct)
    {
        bool isPlain = SwitchBackCommand.Matches(command);
        if (!isPlain && DesktopCommand.BareWords(command)?.Any(static w => w is "back" or "return") != true) return false;
        var front = _ax.GetFrontmostApp();
        var earlier = EarlierApps.Of(_ax.SwitchableWindows(), front);
        OpenWindow? to;
        if (isPlain)
        {
            lock (_lock) if (_pageOpenedInFront.StillCounts(front.Pid, earlier.FirstOrDefault()?.App.Pid ?? 0)) return false;
            to = PreviousApp(earlier, excluded);
        }
        else
        {
            // With a website in front only the last one: "go back to messages" can be a part of that site.
            to = earlier.Take(IsBrowserFrontmost() ? 1 : earlier.Count).FirstOrDefault(w =>
                !IsAppProtectedOrPrivacyBlocked(w.App.AppName, w.App.ProcessName, w.App.Pid, excluded) && SwitchBackCommand.GoesBackTo(w.App.AppName, command));
        }
        if (to is null) return false;

        string name = to.App.AppName;
        var (tainted, allowed) = SnapshotWebTaint();
        if (SafetyGate.EvaluateRisk(
            new ActionStep { Op = "open_app", Target = name },
            front.AppName,
            front.ProcessName,
            excludedAppNames: excluded,
            webTainted: tainted,
            allowedWebHosts: allowed,
            frontmostPid: front.Pid,
            privacyShieldEnabled: _state.EnablePrivacyShield) is not null) return false;

        _ax.ActivateWindow(to.App.MainWindowHandle, to.App.ProcessName);
        long began = Environment.TickCount64;
        bool cameForward;
        while (!(cameForward = _ax.GetFrontmostApp().Pid == to.App.Pid) && Environment.TickCount64 - began < ComesForwardMs)
            await Task.Delay(30, ct).ConfigureAwait(false);
        if (!cameForward && !(await _tools.OpenAppAsync(name, excluded, ct).ConfigureAwait(false)).Ok) return false;
        _vision.InvalidateBuffer();
        _state.AppendLog($"Switched back to {name}");
        RecordTier0(command, $"open_app {name}", new() { Op = "open_app", Target = name });
        return true;
    }

    /// <summary>"Switch to the second terminal tab". False when another thing is asked for, or when the app has no keys for it: then the model looks.</summary>
    private async Task<bool> WentToTabAsync(string command, IReadOnlySet<string> excluded, CancellationToken ct)
    {
        if (TabPlace.Asked(command) is not { } asked) return false;
        var (open, front) = WindowsNow();
        if (asked.AppAmong(open.Select(static w => w.App).Prepend(front)) is not { } app || asked.KeysIn(app, HostPlatform.IsLinux) is not { } keys ||
            IsAppProtectedOrPrivacyBlocked(app.AppName, app.ProcessName, app.Pid, excluded)) return false;
        if (app.Pid != front.Pid)
        {
            if (SafetyGate.EvaluateRisk(new ActionStep { Op = "open_app", Target = app.AppName }, excludedAppNames: excluded, privacyShieldEnabled: _state.EnablePrivacyShield) is not null ||
                !await ComeForwardAsync(app, ct).ConfigureAwait(false)) return false;
            lock (_lock) _unsent.OpenedApp();
        }
        if (IsFrontmostProtectedOrPrivacyBlocked(out var now, excluded) || now.Pid != app.Pid) return false;
        _input.PressHotkey(keys);
        _vision.InvalidateBuffer();
        _state.AppendLog($"Went to a tab of {app.AppName} by its place");
        RecordTier0(command, $"went to that tab of {app.AppName}", new() { Op = "hotkey", Keys = [.. keys] });
        return true;
    }

    // ---------------- windows side by side ----------------

    /// <summary>The window that a move is about, with its app in front, or what came of it already.</summary>
    /// <param name="IsFullScreen">It has to leave that first, which the keys of the window in front may do.</param>
    private readonly record struct WindowToMove(RunningAppInfo? App, string Name, bool IsFullScreen = false, WindowMove? Over = null);

    private sealed record WindowOnItsWay(WindowTileLayout Layout, MovingWindow Move)
    {
        public long? EndedAt { get; set; }
    }

    private readonly object _movesLock = new();
    /// <summary>By what each was called. The window in front has no name.</summary>
    private readonly Dictionary<string, WindowOnItsWay> _windowMoves = [];
    /// <summary>Over when the next app may come forward.</summary>
    private Task _windowTurn = Task.CompletedTask;

    /// <summary>Puts the window in front, or that of the app or title in <paramref name="target"/>, in its place. The app is opened if needed.</summary>
    /// <param name="isAgain">It was put there before the first step, and now it has to be in front as well.</param>
    /// <param name="leavesFullScreen">Making it fill the screen is meant to end its full screen, too.</param>
    private async Task<WindowMove> ArrangeWindowAsync(WindowTileLayout layout, string? target, CancellationToken ct, bool isAgain = false, bool leavesFullScreen = false)
    {
        lock (_lock) _windowsArrangedBy = _activeTaskId;
        var move = BeginMove(layout, target, isAgain, leavesFullScreen);
        await using var stop = ct.Register(move.Stop);
        var result = await move.Result.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        _lastArrangedApp = result.Worked ? result.App ?? target : null;
        return result;
    }

    /// <summary>
    /// Begins to put a window in its place, and returns at once. Several move at the same time; only their apps come to the
    /// front one after the other, in the order they were named. The same move asked for again while it goes on, or right
    /// after it, is that move.
    /// </summary>
    private MovingWindow BeginMove(WindowTileLayout layout, string? target, bool isAgain = false, bool leavesFullScreen = false)
    {
        string key = target is null ? string.Empty : NameMatcher.Joined(target);
        long began = Stopwatch.GetTimestamp();
        lock (_movesLock)
        {
            var before = key.Length > 0 ? _windowMoves.GetValueOrDefault(key) : null;
            if (!isAgain && before is not null && before.Layout == layout && (before.EndedAt is not { } ended || Stopwatch.GetElapsedTime(ended).TotalSeconds < 1)) return before.Move;
            DidOther();
            _vision.InvalidateBuffer();
            // The newest place counts: a move from before that is still on its way must not end after this one.
            before?.Move.Stop();
            var stop = new CancellationTokenSource();
            var turn = _windowTurn;
            Task[] others = [.. _windowMoves.Values.Select(static m => m.Move.Result)];
            var opening = Task.Run(async () =>
            {
                await turn.ConfigureAwait(false);
                if (target is null || !DesktopCommand.IsDesktopTarget(target)) return await WindowToMoveAsync(target, stop.Token).ConfigureAwait(false);
                // It takes the other windows away, so nothing else may be on its way.
                await Task.WhenAll(others).ConfigureAwait(false);
                return new WindowToMove(null, string.Empty, Over: await ClearSideAsync(layout, stop.Token).ConfigureAwait(false));
            });
            var result = Task.Run(async () =>
            {
                WindowMove moved;
                try
                {
                    var opened = await opening.ConfigureAwait(false);
                    if (before is not null) await before.Move.Result.ConfigureAwait(false);
                    stop.Token.ThrowIfCancellationRequested();
                    moved = await CarryOutAsync(opened, layout, leavesFullScreen, stop.Token).ConfigureAwait(false);
                    if (moved.Worked) moved = moved with { Layout = layout };
                }
                catch (OperationCanceledException) { moved = WindowMove.Failed($"{target ?? "The window"} was asked for in another place, or not any more"); }
                catch (Exception ex) { moved = WindowMove.Failed(ScrubExceptionMessage(ex.Message)); }
                _vision.InvalidateBuffer();
                lock (_movesLock) if (_windowMoves.GetValueOrDefault(key) is { } own && own.Layout == layout) own.EndedAt = Stopwatch.GetTimestamp();
                _state.AppendLog($"Window: {RedactIfEnabled(moved.Detail)}, {Stopwatch.GetElapsedTime(began).TotalMilliseconds:0} ms");
                return moved;
            });
            // While a window leaves full screen or goes into it, the next app waits: it would take the keys, and the place in front.
            _windowTurn = Task.Run(async () =>
            {
                try { if (!(await opening.ConfigureAwait(false)).IsFullScreen && layout != WindowTileLayout.FullScreen) return; }
                catch (Exception) { return; }
                await result.ConfigureAwait(false);
            });
            var moving = new MovingWindow(result, () => { try { stop.Cancel(); } catch (ObjectDisposedException) { } });
            _windowMoves[key] = new(layout, moving);
            return moving;
        }
    }

    // ---------------- in the order in which they were said ----------------

    private static string NameOfApp(string? target) => NameMatcher.Joined(BrowserUrlHelpers.CanonicalAppName(target ?? string.Empty));

    /// <summary>
    /// Before the first step of an answer that needs nothing from the screen: puts the windows in their place that the user
    /// named before anything else, and waits until their apps have been in front. So the one named last ends up there.
    /// </summary>
    private async Task BeginWindowsSaidFirstAsync(StepRun run, ActionStep step, CancellationToken ct)
    {
        if (NeedsTheScreen(step)) return;
        lock (_lock) if (_taskExecutedAnyAction) return;
        string? app = step.Op is "open_app" or "arrange_window" && !string.IsNullOrWhiteSpace(step.Target) ? BrowserUrlHelpers.CanonicalAppName(step.Target) : null;
        var places = Arranger.BeginWhatWasSaidFirst(app, place =>
        {
            var move = BeginMove(place.Layout, place.App);
            run.SaidFirst[NameOfApp(place.App)] = (place.Layout, move);
            return move;
        });
        if (places.Count == 0) return;
        _state.AppendLog($"Said first, so it goes first: {string.Join(", ", places.Select(static p => p.App))}");
        Task turn;
        lock (_movesLock) turn = _windowTurn;
        await turn.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The move that did this step before the first one, if there was one.</summary>
    private static MovingWindow? WentFirst(StepRun run, ActionStep step) =>
        step.Op == "arrange_window" && !string.IsNullOrWhiteSpace(step.Target) && WindowArranger.LayoutOf(step.Layout) is { } layout && !WindowArranger.IsWholeScreen(layout) &&
        run.SaidFirst.TryGetValue(NameOfApp(step.Target), out var first) && first.Layout == layout ? first.Move : null;

    /// <summary>What the model has to know about them, when it did not ask for them itself.</summary>
    private async Task<List<string>> NotesOnWindowsSaidFirstAsync(StepRun run)
    {
        var notes = new List<string>();
        foreach (var (_, move) in run.SaidFirst.Values)
            if (await move.Result.ConfigureAwait(false) is { Worked: true } moved)
                notes.Add($"ALREADY DONE before your first step, because the user said it first: {RedactIfEnabled(moved.Detail)}");
        run.SaidFirst.Clear();
        return notes;
    }

    private async Task<WindowToMove> WindowToMoveAsync(string? target, CancellationToken ct)
    {
        var excluded = _state.ExcludedAppNameSet();
        static WindowToMove Failed(string why) => new(null, string.Empty, Over: WindowMove.Failed(why));
        RunningAppInfo app;
        string? title = null;
        if (target is null) app = _ax.GetFrontmostApp();
        else
        {
            if (WindowArranger.IsBenson(target)) return Failed("Benson is only the bar at the top of the screen, so it has no window to arrange");
            if (await BringForwardAsync(target, excluded, ct).ConfigureAwait(false) is not { } named)
                return Failed($"No app or open window called \"{(target.Length > 60 ? target[..60] : target)}\". For a website, open it first, then arrange the browser");
            (app, title) = (named.App, named.Title);
        }

        string name = app.AppName is { Length: > 0 } called ? called : "The app";
        return IsHidden(new OpenWindow(title ?? _ax.FocusedWindowHint(app.Pid), app), excluded)
            ? Failed($"{name} is protected, so its window can't be moved")
            : new(app, name, _ax.PlacementOf(app.MainWindowHandle)?.IsFullScreen ?? false);
    }

    private async Task<WindowMove> CarryOutAsync(WindowToMove opened, WindowTileLayout layout, bool leavesFullScreen, CancellationToken ct)
    {
        if (opened.App is not { } app) return opened.Over ?? WindowMove.Failed("There is no window to arrange");
        // It is across the screen already. Taking it out of full screen is for who sees what is there.
        if (layout == WindowTileLayout.Maximize && !leavesFullScreen && opened.IsFullScreen)
            return new(true, $"{opened.Name} is in full screen already", string.Empty, opened.Name);
        var outcome = await WindowArranger.RunAsync(layout, new LiveWindow(_ax, _input, app, ct)).ConfigureAwait(false);
        return outcome.Result == ArrangeResult.NoWindow && _ax.WhyWindowsStay is { } why
            ? WindowMove.Failed(why)
            : new(outcome.Worked, outcome.Detail(layout, opened.Name), outcome.Reply(opened.Name), outcome.Worked ? opened.Name : null);
    }

    /// <summary>A site that plays videos is in front. There, full screen is the video's, with a key of its own.</summary>
    private bool HasVideoPageInFront()
    {
        if (!IsBrowserFrontmost()) return false;
        string title = _ax.FocusedWindowHint(_ax.GetFrontmostApp().Pid);
        return VideoSites.Any(s => title.Contains(s, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly string[] VideoSites = ["youtube", "twitch", "netflix", "vimeo", "prime video", "disney"];

    /// <summary>The ways to ask for full screen that need no model. Null for anything else.</summary>
    private static bool? IntoFullScreen(string command) => command switch
    {
        "full screen" or "fullscreen" or "go full screen" or "make it full screen" or "enter full screen" => true,
        "exit full screen" or "leave full screen" => false,
        _ => null
    };

    /// <summary>Full screen for what is in front. Returns what the user has to know.</summary>
    private async Task<string> FullScreenAsync(bool isInto, CancellationToken ct)
    {
        if (HasVideoPageInFront())
        {
            _input.PressKey("f");
            return string.Empty;
        }
        if (isInto) return (await ArrangeWindowAsync(WindowTileLayout.FullScreen, null, ct).ConfigureAwait(false)).Reply;
        var app = _ax.GetFrontmostApp();
        string name = app.AppName is { Length: > 0 } called ? called : "The window";
        var window = new LiveWindow(_ax, _input, app, ct);
        // The key goes both ways: pressed for a window that is not in it, it would bring it there.
        if (window.State() is { IsFullScreen: false }) return $"{name} isn't in full screen.";
        return await WindowArranger.LeaveFullScreenAsync(window).ConfigureAwait(false) ? string.Empty : new ArrangeOutcome(ArrangeResult.StillFullScreen).Reply(name);
    }

    /// <summary>The window of an app, which is opened if needed, or the one that a title means. Null when there is neither.</summary>
    private async Task<OpenWindow?> BringForwardAsync(string target, IReadOnlySet<string> excluded, CancellationToken ct)
    {
        string name = BrowserUrlHelpers.CanonicalAppName(target);
        IntPtr before = _ax.GetFrontmostApp().MainWindowHandle;
        var opened = await _tools.OpenAppAsync(name, excluded, ct).ConfigureAwait(false);
        if (opened.Ok)
        {
            lock (_lock) _unsent.OpenedApp();
            RunningAppInfo front = _ax.GetFrontmostApp();
            if (await UntilAsync(() =>
            {
                front = _ax.GetFrontmostApp();
                return front.MainWindowHandle != IntPtr.Zero &&
                    (opened.WasInFront || front.MainWindowHandle != before && (opened.WasOpen || IsAWindowToWorkIn(front.MainWindowHandle)));
            }, opened.WasOpen ? ComesForwardMs : FirstWindowMs, ct).ConfigureAwait(false))
                return new OpenWindow(_ax.FocusedWindowHint(front.Pid), front);
        }

        // Not an app: a page or a document, by the title of its window. Or an app whose window did not come forward by itself.
        if (WindowNamed(opened.Ok ? name : target, excluded) is not { } window)
            return opened.Ok ? new OpenWindow(string.Empty, new RunningAppInfo(0, name, name)) : null;
        await ComeForwardAsync(window.App, ct).ConfigureAwait(false);
        return window;
    }

    /// <summary>The window that a title or the name of its app means, of those that are open and not hidden from Benson.</summary>
    private OpenWindow? WindowNamed(string name, IReadOnlySet<string> excluded) => OpenWindows.Named(name, OpenToSee(excluded));

    private List<OpenWindow> OpenToSee(IReadOnlySet<string> excluded) => [.. _ax.SwitchableWindows().Where(w => !IsHidden(w, excluded))];

    private async Task<SingleExecResult> FocusWindowAsync(string name, RunTracker task, IReadOnlySet<string> excluded, CancellationToken ct)
    {
        IntPtr front = _ax.GetFrontmostApp().MainWindowHandle;
        if (OpenWindows.Meant(name, OpenToSee(excluded), front, w => _ax.PlacementOf(w)?.IsMinimized == true) is not var (window, others))
            return new(false, RedactIfEnabled($"No open window matching \"{(name.Length > 60 ? name[..60] : name)}\""));
        string title = window.Title.Length > 60 ? window.Title[..60] : window.Title;
        string called = title.Length == 0 ? window.App.AppName : $"{window.App.AppName}: \"{title}\"";
        string more = others.Count == 0 ? string.Empty : $". {OpenWindows.FitAsWell(others, excluded)}";
        bool isUnclear = others.Count > 0 && task.UnclearWindow != name;
        if (others.Count > 0) task.UnclearWindow = name;
        if (front == window.App.MainWindowHandle) return new(true, RedactIfEnabled($"{called} is in front already{more}"), Instead: Expected.Nothing, IsUnclear: isUnclear);
        bool came = await ComeForwardAsync(window.App, ct).ConfigureAwait(false);
        if (came) lock (_lock) _unsent.OpenedApp();
        return new(came, RedactIfEnabled(came ? $"Focused window: {called}{more}" : $"{called} is open, but its window did not come forward"), IsUnclear: isUnclear);
    }

    /// <summary>What an app shows while it starts is no window to switch to. Without a list of those, any window counts.</summary>
    private bool IsAWindowToWorkIn(IntPtr window)
    {
        var open = _ax.SwitchableWindows();
        return open.Count == 0 || open.Any(w => w.App.MainWindowHandle == window);
    }

    private Task<bool> ComeForwardAsync(RunningAppInfo app, CancellationToken ct)
    {
        _ax.ActivateWindow(app.MainWindowHandle, app.ProcessName);
        return UntilAsync(() => _ax.GetFrontmostApp().MainWindowHandle == app.MainWindowHandle, ComesForwardMs, ct);
    }

    private static async Task<bool> UntilAsync(Func<bool> done, int atMostMs, CancellationToken ct)
    {
        long began = Environment.TickCount64;
        while (!done())
        {
            if (Environment.TickCount64 - began >= atMostMs) return false;
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
        return true;
    }

    private bool IsHidden(OpenWindow window, IReadOnlySet<string> excluded) =>
        IsAppProtectedOrPrivacyBlocked(window.App.AppName, window.App.ProcessName, window.App.Pid, excluded) ||
        _state.EnablePrivacyShield && OpenWindows.IsPrivate(window.Title, window.App, excluded);

    /// <summary>The desktop on one side: every window is minimized except those of the app in front, which keeps the other side.</summary>
    private async Task<WindowMove> ClearSideAsync(WindowTileLayout layout, CancellationToken ct)
    {
        if (layout == WindowTileLayout.Maximize)
        {
            var desktop = await GoToDesktopAsync(ct).ConfigureAwait(false);
            return new(desktop.Worked, desktop.Detail, desktop.Reply);
        }
        var front = _ax.GetFrontmostApp();
        _ax.MinimizeOtherApps(front.Pid);
        await Task.Delay(250, ct).ConfigureAwait(false);
        RectD? side = _ax.PlacementOf(front.MainWindowHandle) is { } place ? WindowArranger.FrameIn(layout, place.Area) : null;
        return _ax.ScreenCovered(side) is < 0.1
            ? new(true, $"the desktop shows {WindowArranger.Place(layout)} now (checked)", string.Empty)
            // Asked for before the other side was given to an app.
            : new(true, "the other windows are minimized, and the app in front still covers the desktop: arrange it on the other side", string.Empty);
    }

    /// <summary>Opens a page in a window of its own, for one side of the screen.</summary>
    private async Task<SingleExecResult> OpenInOwnWindowAsync(string url, WindowTileLayout layout, IReadOnlySet<string> excluded, CancellationToken ct)
    {
        string browser = BrowserUrlHelpers.CanonicalAppName(_tools.DefaultBrowserName());
        // A browser that is started now takes the page into its first window. Else it goes to the window in front, which is then the new one.
        if (_ax.SwitchableWindows().Any(w => BrowserUrlHelpers.CanonicalAppName(w.App.AppName).Equals(browser, StringComparison.OrdinalIgnoreCase)) &&
            await _tools.OpenAppAsync(browser, excluded, ct).ConfigureAwait(false) is { Ok: true })
        {
            IntPtr before = _ax.GetFrontmostApp().MainWindowHandle;
            _input.PressHotkey(["ctrl", "n"]);
            await UntilAsync(() => _ax.GetFrontmostApp().MainWindowHandle != before, ComesForwardMs, ct).ConfigureAwait(false);
        }
        var opened = await _tools.OpenUrlAsync(url, activateBrowser: true, allowTabReuse: false, cdpPort: null, ct).ConfigureAwait(false);
        if (!opened.Ok) return new(false, opened.Detail);
        lock (_lock) _unsent.OpenedPage();
        _journal.Record(ReversibleEntry.OpenedUrl(url));
        // The page is open either way, so a window that would not move is no reason to open it again.
        bool isInFront = await UntilAsync(IsBrowserFrontmost, FirstWindowMs, ct).ConfigureAwait(false);
        var placed = await ArrangeWindowAsync(layout, isInFront ? null : browser, ct).ConfigureAwait(false);
        return new(true, $"{opened.Detail}, in its own window. {RedactIfEnabled(placed.Detail)}");
    }
}
