using System.Diagnostics;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Brain;

/// <summary>Small apps in windows of their own, which the user's AI writes while everything else goes on (<see cref="MiniAppWindows"/>).</summary>
public sealed partial class JarvisOrchestrator
{
    /// <summary>The app gives it when the system has a web view that can be sealed off. Null: there are no mini apps, and the model hears of none.</summary>
    public MiniAppWindows? MiniApps { get; set; }

    private bool HasMiniApps => MiniApps?.IsAvailable == true;

    /// <summary>What a schedule, a watched window or a page brings was not said by anybody.</summary>
    private bool IsUntrustedCommand { get { lock (_lock) return _spokenCommand.Length == 0; } }

    /// <summary>Opens, keeps, closes or deletes a mini app there is, or has one written or changed while everything else goes on.</summary>
    private SingleExecResult MiniApp(ActionStep step)
    {
        if (!HasMiniApps || MiniApps is not { } windows) return new(false, "mini apps are missing in this copy of Benson");
        if (IsUntrustedCommand) return new(false, "only the user can ask for a mini app");
        string? name = step.Label ?? step.Target;
        string asked = (step.Text ?? string.Empty).Trim();
        if (step.Kind is { } kind && kind.StartsWith("delete", StringComparison.Ordinal))
        {
            var apps = windows.ToDelete(kind, name);
            if (apps.Count == 0) return new(false, $"nothing to delete. {windows.Note() ?? "There are no mini apps"}");
            windows.Delete(apps);
            string names = string.Join(", ", apps.Select(static a => a.Name));
            lock (_lock) _doneOutOfSight.Add($"Deleted: {names}");
            return new(true, $"deleted {names}");
        }
        if (asked.Length == 0)
        {
            if (windows.Find(name) is not { } app) return new(false, "there is no mini app of that name. To make it, say in text what it should do");
            switch (step.Kind)
            {
                case "close":
                    windows.WindowOf(app)?.Close();
                    return new(true, $"{app.Name} is closed{(windows.Store.IsKept(app.Id) ? ", and kept for next time" : string.Empty)}");
                case "keep":
                    windows.Show(app);
                    if (windows.WindowOf(app) is { } window)
                    {
                        if (!window.IsKept) window.ToggleKept();
                        if (window.IsKept) return new(true, $"{app.Name} is kept. The user gets it back by asking for it by name");
                    }
                    return new(false, $"{app.Name} could not be kept: there are {MiniAppStore.MaxKept} already");
                default:
                    windows.Show(app);
                    return new(true, $"{app.Name} is open");
            }
        }
        if (SideRoute(ModelTier.Fast) is null) return new(false, "no model is set up");
        _state.Tips.WasUsed(Tip.MiniApp);
        string said = WhatTheySaid(), words = said.Length == 0 || said == asked ? asked : $"{asked}\n\nIn the user's own words: {said}";
        return windows.Make(name, (before, ct) => WriteMiniAppAsync(name, words, before, ct)) switch
        {
            MiniAppWindows.Outcome.New => new(true, "it is being made and opens in its own window when it is ready. That is all: tell the user it is on its way"),
            MiniAppWindows.Outcome.Change => new(true, "it is being changed in its window. That is all: tell the user it is on its way"),
            MiniAppWindows.Outcome.StillBuilding => new(false, "that one is still being made"),
            _ => new(false, $"{MiniAppWindows.MaxOpen} mini apps are open: close one first")
        };
    }

    private async Task<MiniApp> WriteMiniAppAsync(string? name, string words, MiniApp? before, CancellationToken ct)
    {
        if (SideRoute(ModelTier.Fast) is not { } route) throw LLMClientException.MissingApiKey();
        return await MiniAppWriter.WriteAsync(RedactIfEnabled(words), before, name, route, async request =>
        {
            if (SpendingGuard.IsOverDailyLimit(_state.TodaySpendUsd, _state.SpendLimitTodayUsd)) throw new MiniAppException(MiniAppProblem.DailyLimit);
            long began = Stopwatch.GetTimestamp();
            var reply = await AskAside(request, ct).ConfigureAwait(false);
            Paid(reply, route);
            _state.AppendLog($"Mini app: {reply.Text.Length} characters in {Stopwatch.GetElapsedTime(began).TotalSeconds:0} s, {SpendingGuard.FormatUsd(reply.Usage?.EstimatedUsd ?? 0)}{(reply.WasCutOff ? ", cut off" : string.Empty)}");
            return reply;
        }, async app =>
        {
            string? found = MiniApps is { } windows ? await windows.SlipsAsync(app, before?.Saved, ct).ConfigureAwait(false) : null;
            if (found is not null) _state.AppendLog($"Mini app: does not run yet, {found[..Math.Min(160, found.Length)]}");
            return found;
        }, ct).ConfigureAwait(false);
    }

    private void Paid(SideRequest.Reply reply, SideRequest.Route route)
    {
        if (reply.Usage is { } usage) _state.RecordUsage(usage.InputTokens, usage.CachedReadTokens, usage.OutputTokens, usage.EstimatedUsd, route.Label);
    }

    /// <summary>One that was never kept is gone when it closes, so only the others are a loss.</summary>
    private SafetyOutboundContext WithMiniAppsToDelete(SafetyOutboundContext outbound, ActionStep step)
    {
        if (MiniApps is not { } windows) return outbound;
        var apps = windows.ToDelete(step.Kind, step.Label ?? step.Target);
        return apps.Any(a => windows.Store.IsKept(a.Id)) ? outbound with { MiniAppsToDelete = [.. apps.Select(static a => a.Name)] } : outbound;
    }

    /// <summary>
    /// "Open my tip calculator", without the model: a mini app goes by its whole name. Null when the words name none. False
    /// when they do and more is wanted, or something else: the model is told which there are.
    /// </summary>
    private bool? OpenedMiniApp(string raw, string stripped)
    {
        if (!HasMiniApps || MiniApps is not { } windows || !windows.Names(raw)) return null;
        if (IsUntrustedCommand || OpenPhrases.Name(stripped) is not { } name || windows.Find(name) is not { } app) return false;
        windows.Show(app);
        RecordTier0(raw, $"opened the mini app {app.Name}", new() { Op = "mini_app", Label = app.Name });
        return true;
    }

    /// <summary>What the user had made comes before an app of the system's with the same name.</summary>
    private SingleExecResult? OpenedOwnApp(string? target)
    {
        if (!HasMiniApps || IsUntrustedCommand || target is null || target.Contains('/') || target.Contains('\\') || MiniApps?.Find(target) is not { } app) return null;
        MiniApps.Show(app);
        string other = HostPlatform.IsLinux ? "the name of its program, such as `gnome-calculator`" : "its full path";
        return new(true, $"{app.Name} is open: a mini app of the user's. For an app of the computer's with that name, give `open_app` {other}", Instead: Expected.Nothing);
    }
}
