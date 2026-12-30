using System.Diagnostics;
using System.Runtime.InteropServices;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Windows.Native;

namespace Benson.Windows.Hands;

// The commands in an app's menus, read and chosen while the menus are closed.
public sealed partial class WindowsAccessibilityEngine
{
    private const int MenusPerMenu = 80, MostCommands = 600;
    private const int DeepestMenu = 4;
    private const int MenusMs = 2500;
    /// <summary>How long a command that switches something may take to say so.</summary>
    private const int SwitchedMs = 250;

    private const uint MenuOpens = 0x0116, SubmenuOpens = 0x0117, SubmenuClosed = 0x0125, MenuChosen = 0x0126, Command = 0x0111;
    private const int Unavailable = 0x1, Checked = 0x10;

    private readonly record struct EntryState(string Name, bool IsEnabled, bool IsOn);

    /// <param name="Now">Asks the app about it again. Null when it is not there any more.</param>
    /// <param name="Choose">Null when it can only be chosen in the open menu.</param>
    private sealed record MenuEntry(MenuCommand Command, Func<EntryState?> Now, Func<PressOutcome>? Choose, bool IsSwitch = true);

    /// <summary>The newest reading, so that a command can be run at once.</summary>
    private (IntPtr Window, List<MenuEntry> Entries)? _menus;

    /// <summary>The window in front, when it is of that app and may be read.</summary>
    private (RunningAppInfo App, ToolExecResult? Problem) FrontForMenus(int pid)
    {
        var front = GetFrontmostApp();
        if (front.Pid <= 0 || (pid > 0 && front.Pid != pid)) return (front, new ToolExecResult(false, "that app is no longer in front"));
        return IsBlocked(front.AppName, front.ProcessName, front.Pid, Win32.ReadWindowText(front.MainWindowHandle), GetLiveExcludedApps())
            ? (front, new ToolExecResult(false, "Blocked by Privacy Shield"))
            : (front, null);
    }

    public IReadOnlyList<MenuCommand> MenuCommands(int pid)
    {
        var (front, problem) = FrontForMenus(pid);
        return problem is not null ? [] : ReadMenus(front.MainWindowHandle).ConvertAll(e => e.Command);
    }

    private List<MenuEntry> ReadMenus(IntPtr window)
    {
        var entries = InTime(() =>
        {
            try { return Win32.GetMenu(window) is var menu && menu != IntPtr.Zero ? ClassicMenus(window, menu) : ToldMenus(window); }
            catch { return []; }
        }, MenusMs, []);
        lock (_lock) _menus = entries.Count > 0 ? (window, entries) : null;
        return entries;
    }

    public ToolExecResult InvokeMenuItem(string query, int pid)
    {
        var (front, blocked) = FrontForMenus(pid);
        if (blocked is not null) return blocked;
        if (KnownEntry(front.MainWindowHandle, query) is not { } entry)
        {
            var entries = ReadMenus(front.MainWindowHandle);
            if (entries.Count == 0) return new ToolExecResult(false, $"{front.AppName} has no menu bar that tells its commands") { MenusUntold = true };
            // Most newer apps fill a menu only when it opens.
            if (entries.TrueForAll(e => e.Command.Path.Count == 1)) return new ToolExecResult(false, $"{front.AppName} does not tell what is in its menus while they are closed. Press the menu first, then the command in it") { MenusUntold = true };
            var (index, problem) = MenuCommand.Find(query, entries.ConvertAll(e => e.Command), front.AppName);
            if (problem is not null) return new ToolExecResult(false, problem);
            entry = entries[index];
        }
        string name = $"'{entry.Command.FullPath}'";
        if (entry.Choose is not { } choose) return new ToolExecResult(false, $"{name} cannot be chosen that way. Open the menu with a press");
        return choose() switch
        {
            PressOutcome.Pressed => new ToolExecResult(true, $"Chose {name}{(SwitchedTo(entry) is { } on ? $", it is {(on ? "on" : "off")} now" : string.Empty)}"),
            PressOutcome.Uncertain => PressCheck.Uncertain($"Chose {name}"),
            _ => new ToolExecResult(false, $"{name} could not be chosen")
        };
    }

    /// <summary>
    /// The command as it was read before, when it is still there under that name and can be chosen now. Everything else
    /// needs a new reading: what is greyed out and what is there changes with what is selected.
    /// </summary>
    private MenuEntry? KnownEntry(IntPtr window, string query)
    {
        List<MenuEntry> entries;
        lock (_lock)
        {
            if (_menus is not { } known || known.Window != window) return null;
            entries = known.Entries;
        }
        var (index, problem) = MenuCommand.Find(query, entries.ConvertAll(e => e.Command with { IsEnabled = true }));
        if (problem is not null || entries[index] is not { Choose: not null } entry) return null;
        try
        {
            return entry.Now() is { IsEnabled: true } now && now.Name == entry.Command.Path[^1] ? entry with { Command = entry.Command with { IsOn = now.IsOn } } : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool? SwitchedTo(MenuEntry entry)
    {
        if (!entry.IsSwitch) return null;
        var clock = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                if (entry.Now() is not { } now) return null;
                if (now.IsOn != entry.Command.IsOn) return now.IsOn;
                // Only what was on is known to be a switch, so only that is worth waiting for.
                if (!entry.Command.IsOn || clock.ElapsedMilliseconds >= SwitchedMs) return null;
                Thread.Sleep(20);
            }
        }
        catch
        {
            return null;
        }
    }

    // ---------------- classic menus, which Windows itself knows ----------------

    private static List<MenuEntry> ClassicMenus(IntPtr window, IntPtr bar)
    {
        var entries = new List<MenuEntry>();
        var info = new Win32.MENUINFO { Size = Marshal.SizeOf<Win32.MENUINFO>(), Mask = Win32.MIM_STYLE };
        // Some apps want to be told the place of the command and not its number.
        bool byPlace = Win32.GetMenuInfo(bar, ref info) && (info.Style & Win32.MNS_NOTIFYBYPOS) != 0;
        // Many apps set what is greyed out and what is on only when a menu is about to open, so they are told that it is.
        bool answers = Tell(MenuOpens, bar, 0);
        Read(bar, []);
        return entries;

        bool Tell(uint message, IntPtr menu, int place) =>
            Win32.SendMessageTimeoutW(window, message, unchecked((UIntPtr)(ulong)menu.ToInt64()), place, Win32.SMTO_ABORTIFHUNG, 150, out _) != IntPtr.Zero;

        void Read(IntPtr menu, string[] path)
        {
            int count = Math.Min(Win32.GetMenuItemCount(menu), MenusPerMenu);
            for (int i = 0; i < count && entries.Count < MostCommands; i++)
            {
                if (ItemAt(menu, i) is not { } item || (item.Type & Win32.MFT_SEPARATOR) != 0) continue;
                var (name, shortcut) = MenuText.Split(item.Text);
                if (name.Length == 0) continue;
                string[] here = [.. path, name];
                bool isRadio = (item.Type & Win32.MFT_RADIOCHECK) != 0;
                int place = i;
                uint id = item.Id;
                bool holds = item.Submenu != IntPtr.Zero;
                entries.Add(new MenuEntry(
                    new MenuCommand(here, IsEnabled(item), holds ? null : shortcut, !isRadio && IsOn(item)),
                    () => ItemAt(menu, place) is { } now ? new EntryState(MenuText.Split(now.Text).Name, IsEnabled(now), !isRadio && IsOn(now)) : null,
                    holds ? null : () => Win32.IsWindowEnabled(window) && (byPlace
                        ? Win32.PostMessageW(window, MenuChosen, (UIntPtr)(uint)place, menu)
                        : Win32.PostMessageW(window, Command, (UIntPtr)(id & 0xFFFF), IntPtr.Zero)) ? PressOutcome.Pressed : PressOutcome.NotPressed,
                    !isRadio));
                if (!holds || here.Length >= DeepestMenu) continue;
                if (answers) answers = Tell(SubmenuOpens, item.Submenu, i);
                Read(item.Submenu, here);
                if (answers) answers = Tell(SubmenuClosed, item.Submenu, 0);
            }
        }

        static bool IsEnabled(MenuItemRead item) => (item.State & Win32.MFS_DISABLED) == 0;
        static bool IsOn(MenuItemRead item) => (item.State & Win32.MFS_CHECKED) != 0;
    }

    private readonly record struct MenuItemRead(uint Type, uint State, uint Id, IntPtr Submenu, string Text);

    private static MenuItemRead? ItemAt(IntPtr menu, int place)
    {
        const int longest = 260;
        IntPtr text = Marshal.AllocHGlobal(longest * 2);
        try
        {
            Marshal.WriteInt16(text, 0);
            var item = new Win32.MENUITEMINFO { Size = Marshal.SizeOf<Win32.MENUITEMINFO>(), Mask = Win32.MIIM_ALL, TextAt = text, TextLength = longest };
            if (!Win32.GetMenuItemInfoW(menu, (uint)place, true, ref item)) return null;
            return new MenuItemRead(item.Type, item.State, item.Id, item.Submenu, (item.Type & Win32.MFT_SEPARATOR) != 0 ? string.Empty : Marshal.PtrToStringUni(text) ?? string.Empty);
        }
        finally
        {
            Marshal.FreeHGlobal(text);
        }
    }

    // ---------------- menus that the app draws itself ----------------

    private static List<MenuEntry> ToldMenus(IntPtr window)
    {
        var entries = new List<MenuEntry>();
        var clock = Stopwatch.StartNew();
        if (Uia.Window(window) is not { } root) return entries;
        foreach (var bar in Uia.Find(root, UiaType.MenuBar))
        {
            // The one in the title bar holds only "move", "size" and "close".
            if (bar.IsOffscreen || Uia.ParentOf(bar) is { Type: UiaType.TitleBar }) continue;
            if (Quietly(() => Uia.Older(bar)) is { } older) Read(older, [], Uia.PidOf(bar));
            else
                foreach (var menu in Uia.ChildrenOf(bar).Where(c => c.Type == UiaType.MenuItem && ControlTree.Clean(c.Name, isMenu: true).Length > 0))
                    entries.Add(new MenuEntry(new MenuCommand([ControlTree.Clean(menu.Name, isMenu: true)], menu.IsEnabled), () => null, null));
        }
        // LibreOffice names what is in a menu once it has been open. The one command that has a name before that is not all there is.
        var menus = entries.Select(e => e.Command.Path[0]).Distinct().ToList();
        int telling = entries.Where(e => e.Command.Path.Count > 1).Select(e => e.Command.Path[0]).Distinct().Count();
        if (telling * 2 < menus.Count) entries.RemoveAll(e => e.Command.Path.Count > 1);
        return entries;

        void Read(IAccessible menu, string[] path, int pid)
        {
            int count = Math.Min(menu.get_accChildCount(), MenusPerMenu);
            for (int i = 1; i <= count && entries.Count < MostCommands && clock.ElapsedMilliseconds < MenusMs; i++)
            {
                // Some parts are objects of their own, others are only known by their number in the menu.
                IAccessible? own = null;
                try { own = menu.get_accChild(i) as IAccessible; } catch (Exception ex) when (ex is COMException or ArgumentException or NotImplementedException) { }
                var item = own ?? menu;
                object self = own is null ? i : 0;
                if (StateOf(item, self) is not { } state) continue;
                int inIt = 0;
                try { inIt = own?.get_accChildCount() ?? 0; } catch (COMException) { }
                if (state.Name.Length == 0)
                {
                    // An unnamed pop-up between a menu and what is in it.
                    if (inIt > 0 && path.Length > 0) Read(own!, path, pid);
                    continue;
                }
                string[] here = [.. path, state.Name];
                string? shortcut = null;
                try { shortcut = inIt > 0 ? null : MenuText.Shortcut(item.get_accKeyboardShortcut(self)); } catch (Exception ex) when (ex is COMException or ArgumentException or NotImplementedException) { }
                entries.Add(new MenuEntry(
                    new MenuCommand(here, state.IsEnabled, shortcut, state.IsOn),
                    () => StateOf(item, self),
                    inIt > 0 ? null : () => PressCheck.Attempt(() => InTime(() => Choose(item, self), PressMs, PressOutcome.Uncertain), () => WindowFacts(pid))));
                if (inIt > 0 && here.Length < DeepestMenu) Read(own!, here, pid);
            }
        }

        static PressOutcome Choose(IAccessible item, object self)
        {
            try
            {
                item.accDoDefaultAction(self);
                return PressOutcome.Pressed;
            }
            catch (Exception ex)
            {
                return ex is NotImplementedException or ArgumentException ? PressOutcome.NotPressed : PressOutcome.Uncertain;
            }
        }
    }

    private static EntryState? StateOf(IAccessible item, object self)
    {
        try
        {
            int state = item.get_accState(self) is int s ? s : 0;
            return new EntryState(MenuText.Split(item.get_accName(self) ?? string.Empty).Name, (state & Unavailable) == 0, (state & Checked) != 0);
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or NotImplementedException)
        {
            return null;
        }
    }
}
