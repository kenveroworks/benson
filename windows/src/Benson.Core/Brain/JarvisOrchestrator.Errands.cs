using Benson.Core.Errands;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Watching;

namespace Benson.Core.Brain;

/// <summary>Tasks on websites in Benson's own browser, while the user goes on with something else (<see cref="ErrandDesk"/>).</summary>
public sealed partial class JarvisOrchestrator
{
    private ErrandDesk? _errands;

    /// <summary>The app gives it when the system has a web view for it. Null: there are no background tasks, and the model hears of none.</summary>
    public ErrandDesk? Errands
    {
        get => _errands;
        set
        {
            _errands = value;
            if (value is not null) value.Tell = BackgroundTaskHasNews;
        }
    }

    private bool HasBackgroundBrowser => Errands?.IsAvailable == true;

    /// <summary>A task on websites in Benson's own browser, or something about one that is there.</summary>
    private SingleExecResult Background(ActionStep step)
    {
        const string missing = "the background browser is missing in this copy of Benson";
        if (!HasBackgroundBrowser || Errands is not { } desk) return new(false, missing);
        string text = (step.Text ?? string.Empty).Trim();
        if (step.Kind is { } kind && (kind is "show" or "stop" or "answer" || text.Length == 0))
        {
            // That none is there answers a question about it, and there is nothing left to stop.
            if (desk.Find(step.Label ?? step.Target) is not { } errand)
                return new(kind != "answer" && desk.Errands.Count == 0, $"no background task of that name: {desk.WhatIsThere}");
            switch (kind)
            {
                case "stop":
                    desk.Close(errand);
                    return new(true, $"{errand.Name} is stopped, and its card is gone");
                case "answer":
                    var asked = errand.State;
                    bool isWebTainted;
                    lock (_lock) isWebTainted = _sessionWebTainted;
                    // It may be typed in a page as the user's own. After reading the web the model passes on only what they said.
                    if (asked is { Is: ErrandState.Kind.Asking, IsYesNo: false } && isWebTainted && text.Length > 0 && !new ErrandRules(WhatTheySaid()).IsUsersOwn(text))
                        return new(false, "not passed on: say it in words that the user has just used, or let them answer on its card");
                    return asked is { Is: ErrandState.Kind.Asking, IsYesNo: false } && !IsUntrustedCommand && errand.Reply(text, asked)
                        ? new(true, $"{errand.Name} goes on with that")
                        : new(false, $"{errand.Name} {errand.StateName}{(errand.IsAsking ? ": the user has to press the button there" : string.Empty)}");
                default:
                    desk.Front = errand;
                    // What it says was made from web pages.
                    lock (_lock) _sessionWebTainted = true;
                    return new(true, RedactIfEnabled($"{errand.Name}: {errand.Progress(DateTimeOffset.Now)}. It says, from the pages it read: {errand.Words}"));
            }
        }
        if (text.Length == 0) return new(false, "say in text what the background task is");
        if (SideRoute(ModelTier.Fast) is null) return new(false, "no model is set up");
        Uri? url = null;
        if (!string.IsNullOrEmpty(step.Url))
        {
            url = Errand.AddressOf(new ErrandStep("open") { Url = step.Url });
            if (url is null) return new(false, "that is no web address");
        }
        string own = WhatTheySaid();
        bool isTainted;
        lock (_lock) isTainted = _sessionWebTainted || _spokenCommand.Length == 0;
        var rules = new ErrandRules(own, isTainted);
        // The first page is judged like any other that it opens.
        if (url is not null && rules.RiskOf(new ErrandStep("open") { Url = url.AbsoluteUri }, null, new ErrandRules.Place()) is not null) url = null;
        string task = own.Length == 0 || own == text ? text : $"{text}\n\nIn the user's own words: {own}";
        // All that it asks is one command (Benson Pro).
        string counted = Security.BensonPro.NewCommand();
        var started = desk.Begin(step.Label, task, url, rules, new ErrandDesk.Means
        {
            Ask = (turns, end) => AskForErrandAsync(turns, counted, end),
            Refusal = address => ErrandRules.Refusal(address, IsHiddenSite),
            Limit = () => SpendingGuard.IsOverDailyLimit(_state.TodaySpendUsd, _state.SpendLimitTodayUsd) ? MiniAppException.TextOf(MiniAppProblem.DailyLimit) : null,
            Log = _state.AppendLog
        });
        switch (started.Is)
        {
            case ErrandDesk.Outcome.Started:
                _state.AppendLog("Background task started");
                _state.Tips.WasUsed(Tip.Background);
                return new(true, $"{started.Name} is running in its own browser, in the corner of the screen. That is all: tell the user it is on its way");
            case ErrandDesk.Outcome.TooMany:
                return new(false, $"{ErrandDesk.MaxWorking} background tasks are running: one has to end first");
            default:
                return new(false, missing);
        }
    }

    private async Task<string> AskForErrandAsync(IReadOnlyList<SideRequest.Turn> turns, string counted, CancellationToken ct)
    {
        if (SideRoute(ModelTier.Fast) is not { } route) throw LLMClientException.MissingApiKey();
        var request = new SideRequest(route, ErrandPlan.Instructions, [.. turns.Select(t => t with { Text = RedactIfEnabled(t.Text) })]) { Command = counted };
        // Its answers are short. A model on the user's own computer may need longer to read a page.
        bool isOwnComputer = route.Api == SideRequest.Api.Chat && CustomOpenAIClient.ResolvedEndpointUrl(route.BaseUrl) is { } url && CustomOpenAIClient.IsLocalEndpoint(url);
        var reply = await SideRequest.PatientlyAsync(again => AskAside(request, again), isOwnComputer ? null : TimeSpan.FromSeconds(40), [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)], ct).ConfigureAwait(false);
        Paid(reply, route);
        return reply.Text;
    }

    private bool IsHiddenSite(string address) =>
        _state.EnablePrivacyShield && SensitiveSites.Match(SensitiveSites.HostOfUrl(address), SensitiveSiteGuard.Shared.UserSites) is not null;

    /// <summary>A background task is done, or needs the user. Its card says it, and the voice does when nothing else is going on.</summary>
    private void BackgroundTaskHasNews(Errand errand)
    {
        _state.AppendLog($"Background task: {errand.StateName}");
        if (errand.State.Is == ErrandState.Kind.Stopped) return;
        var told = errand.State;
        Away.ErrandHasNews(errand.Name, errand.Words, errand.IsAsking, () => errand.State == told);
        _cues.Play(errand.IsAsking ? SoundCue.Confirm : SoundCue.Done, isAwaited: true);
        if (HasRunningTask || _state.Phase != JarvisPhase.Sleeping || _state.PendingConfirmation is not null) return;
        string news = $"{errand.Name}. {errand.Words}";
        if (!Live.Tells(news) && _state.SpeaksAloud) _tts.Speak(news, _state.SpokenVoice, _setMicMuted);
    }

    /// <summary>What is planned, open or going on beside the conversation.</summary>
    /// <param name="said">The user's own words, null when they are somebody else's.</param>
    private string? Besides(string? said) =>
        string.Join('\n', new[] { Scheduler.Note(), ToDoNote(), CardNote(), MiniApps?.Note(), Errands?.Note(), WatchOrder.Note(_desk.Orders), _guide.Note(), Images?.Note(IsItTheImage()), said is null ? null : Images?.WallpaperNote(said) }.Where(static note => note is not null)) is { Length: > 0 } notes ? notes : null;

    /// <summary>Ends the watching and the background tasks that are still at work. What it says about it, null when there were none.</summary>
    private string? EndWhatGoesOn()
    {
        bool hasWatched = _desk.End().Count > 0;
        int tasks = Errands?.StopWorking() ?? 0;
        return tasks switch
        {
            0 => hasWatched ? "Stopped watching" : null,
            1 => "Background task stopped",
            _ => $"{tasks} background tasks stopped"
        };
    }
}
