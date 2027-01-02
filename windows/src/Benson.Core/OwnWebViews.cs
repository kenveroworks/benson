using Benson.Core.Brain;
using Benson.Core.Errands;
using Benson.Core.MiniApps;
using Benson.Core.State;

namespace Benson.Core;

/// <summary>Gives Benson what needs a web view of its own, where the system has one: the background browser and the mini apps.</summary>
public static class OwnWebViews
{
    /// <summary>
    /// Whether "--web-check" has passed on a real computer with this system. Until then there are no mini apps there, whatever
    /// the shorter trial at the start would say. Only somebody who has seen it pass may set one of these.
    /// </summary>
    internal const bool IsSealProvenOnWindows = false, IsSealProvenOnLinux = false;

    private static bool MayHaveMiniApps => OperatingSystem.IsWindows() ? IsSealProvenOnWindows : OperatingSystem.IsLinux() && IsSealProvenOnLinux;

    /// <param name="pages">Null: no background tasks.</param>
    /// <param name="screens">Null: no mini apps.</param>
    /// <param name="version">Benson's own. With another one the seal of the mini apps is tried again.</param>
    /// <returns>Done when it is known whether there are mini apps. They are only offered once their seal has held.</returns>
    public static Task GiveAsync(JarvisOrchestrator brain, AppState state, IWebPages? pages, IErrandMemory memory, IMiniAppScreens? screens, MiniAppStore apps, string version) =>
        GiveAsync(brain, state, pages, memory, screens, apps, version, MayHaveMiniApps);

    internal static async Task GiveAsync(JarvisOrchestrator brain, AppState state, IWebPages? pages, IErrandMemory memory, IMiniAppScreens? screens, MiniAppStore apps, string version, bool mayHaveMiniApps)
    {
        if (pages is not null) brain.Errands = new ErrandDesk(pages, memory);
        if (screens is null || !mayHaveMiniApps) return;
        var windows = new MiniAppWindows(apps, screens, () => HoldsAsync(state, screens, version));
        if (await windows.IsTightAsync().ConfigureAwait(false)) brain.MiniApps = windows;
    }

    private static async Task<bool> HoldsAsync(AppState state, IMiniAppScreens screens, string version)
    {
        string which = $"{screens.Engine}, Benson {version}";
        if (state.MiniAppSealHeld == which) return true;
        string? wrong = await MiniAppSealTrial.WhatGotOutAsync(() => screens.MakeSealedPageAsync()).ConfigureAwait(false);
        state.AppendLog(wrong is null ? $"Mini apps: the seal holds ({which})" : $"No mini apps here, their seal does not hold ({which}): {wrong}");
        if (wrong is null) state.MiniAppSealHeld = which;
        return wrong is null;
    }
}
