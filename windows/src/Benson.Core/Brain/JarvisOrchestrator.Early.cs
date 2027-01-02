using System.Diagnostics;
using System.Globalization;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>What is done while the user is still talking: an app or a site opens, and windows go to their place.</summary>
public sealed partial class JarvisOrchestrator
{
    private const int FewestPlanWords = 4, MostPlanWords = 80;

    private static readonly EarlyQuestionClient EarlyClient = new();

    /// <summary>The instructions, the words and the most tokens of a short question to the model in use. Tests answer it here.</summary>
    internal Func<string, string, int, Task<EarlyReply?>> AskEarly { get; set; }

    /// <summary>The instructions and the words of <see cref="PartCheck"/>, for the model in use. Tests answer it here.</summary>
    internal Func<string, string, Task<EarlyReply?>> AskAboutParts { get; set; }

    /// <summary>The question and the words of <see cref="PartCheck"/>, for Jev: how likely is it that a part is missing? Tests answer it here.</summary>
    internal Func<string, string, Task<double?>> JudgeParts { get; set; }

    internal EarlyOpener Opener { get; }
    internal EarlyArranger Arranger { get; }

    private EarlyOpener NewOpener() => new()
    {
        // A mini app is no reason to open an app with a name like it.
        Find = words => Task.Run(() => EarlyOpen.Mentions(MiniApps?.LeavingOutNames(words) ?? words, EarlyNames)),
        Ask = SaysYesAsync,
        IsRunning = name => _tools.PresenceOf(name) != AppPresence.NotOpen,
        IsInFront = name => _tools.PresenceOf(name) == AppPresence.InFront,
        IsMoved = name => Arranger.HasMoved(name),
        Start = StartInBackground,
        Named = (words, apps) => Arranger.Heard(words, apps)
    };

    private EarlyArranger NewArranger() => new()
    {
        Ask = (words, isFinished) => Task.Run(() => WindowPlanAsync(words, isFinished)),
        Move = place =>
        {
            // A draft on the words so far has the picture from before.
            CancelSpeculativeDraft();
            return BeginMove(place.Layout, place.App);
        },
        IsModelLooking = () => HasRunningTask
    };

    private Dictionary<string, EarlyMention> EarlyNames()
    {
        var excluded = _state.ExcludedAppNameSet();
        return EarlyOpen.Names(NameCatalog.Apps(_tools.InstalledAppNames(), excluded, _state.EnablePrivacyShield), NameCatalog.Sites(OpenedSites.All()));
    }

    /// <summary>
    /// Where a short question about words that are still being said can go: only to the model in use, and only through
    /// OpenRouter. Null under a spending limit that is reached, and in front of a page that is hidden from Benson.
    /// </summary>
    private ProviderRoute? EarlyRoute() =>
        ResolveProviderRoute() is { Label: "OpenRouter" or Security.BensonPro.Name } route &&
        !SpendingGuard.IsOverDailyLimit(_state.TodaySpendUsd, _state.SpendLimitTodayUsd) &&
        SensitiveSiteGuard.Shared.RefusalForFrontmostApp() is null ? route : null;

    private Task<EarlyReply?> AskEarlyAsync(string instructions, string words, int maxTokens) => AskInWordsAsync(instructions, words, maxTokens, effort: null);

    private async Task<EarlyReply?> AskInWordsAsync(string instructions, string words, int maxTokens, string? effort)
    {
        if (EarlyRoute() is not { } route) return null;
        var reply = await EarlyClient.AskAsync(instructions, words, maxTokens, route.ModelId, route.ApiKey, effort).ConfigureAwait(false);
        if (reply is { } answer) _state.RecordUsage(answer.InputTokens, 0, answer.OutputTokens, answer.CostUsd, route.Label);
        return reply;
    }

    /// <summary><see cref="PartCheck"/>: true when a part of the request was never done, null when nobody has answered.</summary>
    private async Task<bool?> SaysPartIsLeftAsync(string words, bool isAgain = false)
    {
        long from = Environment.TickCount64;
        string asked = _state.EnablePrivacyShield ? PrivacyRedactor.RedactText(words) : words;
        double? likelihood = null;
        async Task<bool?> Judged()
        {
            likelihood = await JudgeParts(isAgain ? PartCheck.AgainQuestion : PartCheck.Question, asked).ConfigureAwait(false);
            return PartCheck.IsMissing(likelihood);
        }
        async Task<bool?> Told() =>
            await AskAboutParts(isAgain ? PartCheck.AgainInstructions : PartCheck.Instructions, asked).ConfigureAwait(false) is { } reply ? PartCheck.IsMissing(reply.Text) : null;
        bool? isLeft = await PartCheck.FirstClearAsync(Judged(), Told()).ConfigureAwait(false);
        string jev = likelihood is { } said ? string.Create(CultureInfo.InvariantCulture, $", Jev {said:F2}") : string.Empty;
        Trace?.Invoke("part check", $"{(isLeft switch { null => "no answer", true => "missing", _ => "complete" })} after {Environment.TickCount64 - from} ms{jev}{(isAgain ? ", asked again" : string.Empty)}");
        return isLeft;
    }

    /// <summary>Jev, with the OpenRouter key that the model in use runs on.</summary>
    private async Task<double?> JudgePartsAsync(string question, string words)
    {
        if (EarlyRoute() is not { } route) return null;
        if (await Jev.PartMissingAsync(question, words, route.ApiKey).ConfigureAwait(false) is not { } answer) return null;
        RecordJevUsage(answer.InputTokens, answer.CostUsd, route.Label);
        return answer.Likelihood;
    }

    /// <summary>What it says, or null when that takes too long: then the task ends as it would have without it.</summary>
    private static async Task<bool?> InTimeAsync(Task<bool?> asked) =>
        await Task.WhenAny(asked, Task.Delay(PartCheck.WaitsMs)).ConfigureAwait(false) == asked ? await asked.ConfigureAwait(false) : null;

    /// <summary><see cref="EarlyOpen"/>: a small question to the model in use while the user is still talking. A no where it cannot be asked.</summary>
    private async Task<bool> SaysYesAsync(EarlyQuestion question, EarlyMention mention, string words)
    {
        if (HasRunningTask) return false;
        var reply = await AskEarly(question.Instructions(), question.Words(mention.Name, words), EarlyQuestionClient.YesOrNoTokens).ConfigureAwait(false);
        if (reply is { } answer && EarlyQuestions.IsYes(answer.Text)) return true;
        if (reply is not null) _state.AppendLog($"Early: {mention.Name} was named, not opened yet");
        return false;
    }

    private void StartInBackground(string app)
    {
        var excluded = _state.ExcludedAppNameSet();
        if (IsAppProtectedOrPrivacyBlocked(app, app, 0, excluded)) return;
        _state.AppendLog($"Starting {app} in the background while listening");
        _ = Task.Run(async () =>
        {
            try { await _tools.StartInBackgroundAsync(app, excluded).ConfigureAwait(false); }
            // Then the command opens it, and says why if that does not work either.
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        });
    }

    // ---------------- windows moved while the user is talking ----------------

    /// <summary>What this computer does by itself needs no plan.</summary>
    private bool NeedsNoModel(string words) =>
        VoiceCommandParsers.ShouldSkipCloudRefine(words) || VoiceCommandParsers.ParseLiveDictation(words) is not null ||
        SystemViews.Asked(words) is not null || SwitchBackCommand.Matches(words) || OpenPhrases.Name(words) is not null || Shortcuts?.Lookup(words) is not null ||
        Skills is { } skills && (skills.IsDescribing(words) || skills.IsAboutSkills(words, _state.WakeWord));

    /// <summary>Which window goes where, asked of the model in use. Null where it cannot be asked, or need not be.</summary>
    private async Task<WindowPlan?> WindowPlanAsync(string words, bool isFinished)
    {
        if (words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length is < FewestPlanWords or > MostPlanWords || _state.BackgroundModeEnabled ||
            _ax.WhyWindowsStay is not null || NeedsNoModel(words)) return null;
        long began = Stopwatch.GetTimestamp();
        var (windows, frontApp) = WindowsNow();
        List<string> open = [.. windows.Select(static w => w.App.AppName).Where(static n => n.Length > 0).Distinct()];
        string? front = windows.FirstOrDefault(w => w.App.Pid == frontApp.Pid)?.App.AppName;
        var installed = Task.Run(EarlyNames);
        if (await AskEarly(WindowPlan.Instructions, WindowPlan.Question(words, isFinished, open, front, SaidBefore(words)), WindowPlan.AnswerTokens).ConfigureAwait(false) is not { } reply) return null;
        var known = await installed.ConfigureAwait(false);
        var plan = WindowPlan.From(reply.Text, name =>
        {
            string said = NameMatcher.Joined(name);
            return open.FirstOrDefault(a => NameMatcher.Joined(a) == said) ??
                (known.GetValueOrDefault(said) is { Target.Kind: SpeculativeTargetKind.App } app ? app.Target.Value : null);
        }).Meant(words);
        // "Put this in full screen" is about the video there, which the window plan knows nothing of.
        if (plan.Places.Any(static p => p.Layout == WindowTileLayout.FullScreen) && HasVideoPageInFront()) return null;
        // Nor does it know of an image that has just come, which "make it bigger" is about.
        if (plan.Places.Any(p => !IsNamed(p.App, words)) && IsItTheImage()) return null;
        if (plan.Places.Count > 0)
            _state.AppendLog($"Windows asked for{(isFinished ? "" : " so far")}: {string.Join(", ", plan.Places.Select(static p => $"{p.App} {WindowArranger.Key(p.Layout)}"))}" +
                $"{(plan.IsAll ? ", nothing else" : "")}, {Stopwatch.GetElapsedTime(began).TotalMilliseconds:0} ms");
        return plan;
    }

    /// <summary>The last two things the user said before <paramref name="words"/>, for a question about these words alone.</summary>
    private List<string> SaidBefore(string words)
    {
        string now = WakeWordMatcher.NormalizeForTimerComparison(words);
        bool IsAnother(string said) => WakeWordMatcher.NormalizeForTimerComparison(said) is { Length: > 0 } one &&
            !now.StartsWith(one, StringComparison.Ordinal) && !one.StartsWith(now, StringComparison.Ordinal);
        lock (_lock)
            return [.. _userWords.Where(w => DateTimeOffset.UtcNow - w.At < JustNow).Select(static w => w.Text.ReplaceLineEndings(" ")).Where(IsAnother).TakeLast(2)];
    }

    /// <summary>Finishes what the user's words have moved already.</summary>
    /// <returns>IsAll: that was all they asked for. Note: what the model has to know about the rest.</returns>
    private async Task<(bool IsAll, bool HasMoved, string? Note)> MovedWindowsOnlyAsync(string command, Guid taskId, RunTracker run, CancellationToken ct)
    {
        int saidBefore;
        lock (_lock) saidBefore = _sessionMessages.Count;
        var said = await Arranger.HandOverAsync(command, () =>
        {
            lock (_lock) return _hasRunningTask && _activeTaskId == taskId && _steeringQueue.Count == 0 && _state.Phase != JarvisPhase.Confirming;
        }).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (said.IsAll)
        {
            WindowsAreDone(said.Moves, command, run);
            return (true, true, null);
        }
        if (said.Later is { } later)
        {
            _ = Task.Run(async () =>
            {
                // The model that sees the screen has been asked by now. As long as it has done nothing, it is not needed.
                if (await later.ConfigureAwait(false) is not { } moves) return;
                lock (_lock)
                {
                    if (_activeTaskId != taskId || !_hasRunningTask || _taskExecutedAnyAction || _steeringQueue.Count > 0) return;
                    if (_sessionMessages.Count > saidBefore) _sessionMessages.RemoveRange(saidBefore, _sessionMessages.Count - saidBefore);
                }
                CancelActiveWork();
                WindowsAreDone(moves, command, run);
            }, CancellationToken.None);
        }
        var done = said.Moves.Where(static m => m.Worked).Select(static m => m.Detail).ToList();
        return (false, said.Moves.Count > 0, done.Count == 0 ? null : $"ALREADY DONE WHILE THE USER WAS SPEAKING: {string.Join("; ", done)}. Do the rest.");
    }

    /// <summary>The command was only about windows, and they are in their place: nothing to say, they can be seen.</summary>
    private void WindowsAreDone(IReadOnlyList<WindowMove> moves, string command, RunTracker run)
    {
        run.Local = true;
        run.Outcome = TaskRunOutcome.Completed;
        lock (_lock)
        {
            _windowsArrangedBy = _activeTaskId;
            _sessionMessages.Add(new ConversationMessage(ConversationRole.User, $"USER COMMAND: {RedactIfEnabled(command)}"));
            _sessionMessages.Add(new ConversationMessage(ConversationRole.Assistant, $"Done: {RedactIfEnabled(string.Join("; ", moves.Select(static m => m.Detail)))}"));
            SessionChangedLocked();
        }
        Skills?.Recorder.NoteInstant(command, [.. moves.Where(static m => m.Worked).Select(static m =>
            new SemanticStep("arrange_window") { Layout = m.Layout is { } side ? WindowArranger.Key(side) : null, App = m.App })]);
        _state.LiveStatusText = string.Empty;
        _state.AppendLog("Windows: done without a look at the screen");
    }
}
