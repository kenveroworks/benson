using System.Diagnostics;
using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Linux.Platform.AtSpi;

// The commands in an app's menus. Most apps publish them while the menus are closed, and let them be chosen like that.
internal sealed partial class LinuxAccessibilityEngine
{
    private const int MenusPerMenu = 80;
    private const int DeepestMenu = 4;
    private const int MenuItemsAtOnce = 120;
    private static readonly TimeSpan MenusMayTake = TimeSpan.FromSeconds(2.5);

    /// <summary>How long a command that switches something may take to say so.</summary>
    private const int SwitchedMs = 250;

    /// <param name="Role">"check menu item" and "radio menu item" where the app tells them apart.</param>
    private sealed record MenuEntry(MenuCommand Command, AtspiRef Ref, int? Action, string Role, bool Checkable)
    {
        /// <summary>Choosing it twice sets it back. Of several to choose from, that is not so.</summary>
        public bool IsSwitch => Role != "radio menu item";
        /// <summary>The app says beforehand that it can be switched.</summary>
        public bool Switches => Role == "check menu item" || (Checkable && IsSwitch);
    }

    /// <summary>The newest reading, so that a command can be run at once.</summary>
    private (int Pid, string Title, List<MenuEntry> Entries)? _menus;

    public IReadOnlyList<MenuCommand> MenuCommands(int pid)
    {
        var (app, title, _) = ResolveFront();
        if (pid > 0 && app.Pid != pid || IsBlocked(app, title) || GetClient() is not { } client) return [];
        return ReadMenus(client, app, title).ConvertAll(e => e.Command);
    }

    private List<MenuEntry> ReadMenus(AtspiClient client, RunningAppInfo app, string title)
    {
        var entries = Run(() => ReadMenusAsync(client, app, title), MenusMayTake) ?? [];
        lock (_lock) _menus = entries.Count > 0 ? (app.Pid, title, entries) : null;
        return entries;
    }

    /// <summary>
    /// The command as it was read before, when it is still there under that name and can be chosen now. Everything else
    /// needs a new reading: what is greyed out and what is there changes with what is selected.
    /// </summary>
    private MenuEntry? KnownEntry(AtspiClient client, RunningAppInfo app, string title, string query)
    {
        List<MenuEntry> entries;
        lock (_lock)
        {
            if (_menus is not { } known || known.Pid != app.Pid || known.Title != title) return null;
            entries = known.Entries;
        }
        var (index, problem) = MenuCommand.Find(query, entries.ConvertAll(e => e.Command with { IsEnabled = true }));
        if (problem is not null || entries[index] is not { Action: not null } entry) return null;
        ulong? usable = Run<ulong?>(async () =>
        {
            var name = client.GetNameAsync(entry.Ref);
            var states = await client.GetStatesAsync(entry.Ref).ConfigureAwait(false);
            return (await name.ConfigureAwait(false)).Trim() == entry.Command.Path[^1] && CanBeChosen(states) ? states : null;
        }, TimeSpan.FromMilliseconds(300));
        return usable is { } now ? entry with { Command = entry.Command with { IsOn = entry.IsSwitch && AtspiState.Has(now, AtspiState.Checked) } } : null;
    }

    private static bool CanBeChosen(ulong states) => AtspiState.Has(states, AtspiState.Enabled) || AtspiState.Has(states, AtspiState.Sensitive);

    public ToolExecResult InvokeMenuItem(string query, int pid)
    {
        var (app, title, _) = ResolveFront();
        if (pid > 0 && app.Pid != pid) return new ToolExecResult(false, "that app is no longer in front");
        if (IsBlocked(app, title)) return new ToolExecResult(false, "Blocked by Privacy Shield");
        if (GetClient() is not { } client) return new ToolExecResult(false, "Accessibility bus unavailable");

        if (KnownEntry(client, app, title, query) is not { } entry)
        {
            var entries = ReadMenus(client, app, title);
            // Thunderbird and Electron apps fill a menu only when it opens.
            if (entries.TrueForAll(e => e.Command.Path.Count == 1)) return new ToolExecResult(false, $"{app.AppName} does not tell what is in its menus while they are closed. Press the menu first, then the command in it") { MenusUntold = true };
            var (index, problem) = MenuCommand.Find(query, entries.ConvertAll(e => e.Command), app.AppName);
            if (problem is not null) return new ToolExecResult(false, problem);
            entry = entries[index];
        }
        string name = $"'{entry.Command.FullPath}'";
        if (entry.Action is not { } press) return new ToolExecResult(false, $"{name} cannot be chosen that way. Open the menu with a press");
        return PressOnce(client, entry.Ref, press) switch
        {
            PressOutcome.Pressed => new ToolExecResult(true, $"Chose {name}{(SwitchedTo(client, entry) is { } on ? $", it is {(on ? "on" : "off")} now" : string.Empty)}"),
            PressOutcome.Uncertain => PressCheck.Uncertain($"Chose {name}"),
            _ => new ToolExecResult(false, $"{name} could not be chosen")
        };
    }

    /// <summary>What a command that switches something has switched to. Null when it did not change, or only says so while its menu is open.</summary>
    private static bool? SwitchedTo(AtspiClient client, MenuEntry entry)
    {
        if (!entry.IsSwitch) return null;
        var clock = Stopwatch.StartNew();
        while (true)
        {
            bool? isOn = Run<bool?>(async () => AtspiState.Has(await client.GetStatesAsync(entry.Ref).ConfigureAwait(false), AtspiState.Checked), TimeSpan.FromMilliseconds(100));
            if (isOn is { } now && now != entry.Command.IsOn) return now;
            // Only what says that it can be switched is worth waiting for.
            if (isOn is null || !(entry.Switches || entry.Command.IsOn) || clock.ElapsedMilliseconds >= SwitchedMs) return null;
            Thread.Sleep(20);
        }
    }

    /// <summary>Everything in the menu bar of the window in front, menu by menu in the order of the app.</summary>
    private async Task<List<MenuEntry>> ReadMenusAsync(AtspiClient client, RunningAppInfo app, string title)
    {
        if (await FindFrontFrameAsync(client, app, title).ConfigureAwait(false) is not { } frame) return [];
        if (await FindMenuBarAsync(client, frame).ConfigureAwait(false) is not { } bar) return [];
        using var gate = new SemaphoreSlim(MenuItemsAtOnce);
        return await ReadMenuAsync(client, bar, [], gate).ConfigureAwait(false);
    }

    /// <summary>
    /// The menu bar near the top of the window. LibreOffice publishes a second one with the same in it that is nowhere on
    /// screen, and after a command from that one its document no longer gets the keys. So the one that can be seen counts,
    /// and another only when there is none.
    /// </summary>
    private async Task<AtspiRef?> FindMenuBarAsync(AtspiClient client, AtspiRef frame)
    {
        AtspiRef? unseen = null;
        List<AtspiRef> level = [frame];
        for (int depth = 0; depth <= 6 && level.Count > 0; depth++)
        {
            var roles = await Task.WhenAll(level.Select(client.GetRoleNameAsync)).ConfigureAwait(false);
            for (int i = 0; i < level.Count; i++)
            {
                if (roles[i] != "menu bar" || await client.GetChildCountAsync(level[i]).ConfigureAwait(false) <= 0) continue;
                if (await client.GetExtentsAsync(level[i], Coords).ConfigureAwait(false) is { Width: > 1, Height: > 1 }) return level[i];
                unseen ??= level[i];
            }
            var parts = await Task.WhenAll(level.Where((_, i) => roles[i] is not ("document web" or "table" or "list" or "tree" or "tree table" or "menu bar"))
                .Take(60).Select(obj => client.GetFewChildrenAsync(obj, 120))).ConfigureAwait(false);
            level = [.. parts.SelectMany(p => p)];
        }
        return unseen;
    }

    private static async Task<List<MenuEntry>> ReadMenuAsync(AtspiClient client, AtspiRef menu, string[] path, SemaphoreSlim gate)
    {
        List<AtspiRef> children;
        await gate.WaitAsync().ConfigureAwait(false);
        try { children = await client.GetChildrenAsync(menu).ConfigureAwait(false); }
        finally { gate.Release(); }

        var parts = await Task.WhenAll(children.Take(MenusPerMenu).Select(async child =>
        {
            string name, role;
            ulong states;
            int count;
            (int? Press, string Keys) action;
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var n = client.GetNameAsync(child);
                var r = client.GetRoleNameAsync(child);
                var s = client.GetStatesAsync(child);
                var c = client.GetChildCountAsync(child);
                var a = client.GetPressAndKeysAsync(child);
                (name, role, states, count, action) = (await n.ConfigureAwait(false), await r.ConfigureAwait(false), await s.ConfigureAwait(false), await c.ConfigureAwait(false), await a.ConfigureAwait(false));
            }
            finally { gate.Release(); }

            name = name.Trim();
            // Qt puts an unnamed pop-up between a menu and what is in it.
            if (name.Length == 0) return count > 0 && path.Length > 0 ? await ReadMenuAsync(client, child, path, gate).ConfigureAwait(false) : [];
            if (role.Contains("separator", StringComparison.Ordinal) || role.Contains("tear", StringComparison.Ordinal)) return [];
            string[] here = [.. path, name];
            var command = new MenuCommand(here, CanBeChosen(states), count > 0 ? null : MenuKeys.Shortcut(action.Keys), IsOn: count <= 0 && role != "radio menu item" && AtspiState.Has(states, AtspiState.Checked));
            var own = new MenuEntry(command, child, action.Press, role, AtspiState.Has(states, AtspiState.Checkable));
            return count > 0 && here.Length < DeepestMenu ? [own, .. await ReadMenuAsync(client, child, here, gate).ConfigureAwait(false)] : (List<MenuEntry>)[own];
        })).ConfigureAwait(false);
        return [.. parts.SelectMany(p => p)];
    }
}
