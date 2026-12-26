using Benson.Core.Abstractions;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// Reads the menus of the app in front while its window is being looked at, and tells them to the model once per app in a
/// task, with the first request for which they are ready. No request waits for them.
/// </summary>
internal sealed class MenuTeller(IAccessibilityEngine ax)
{
    private const int MaxTries = 3;
    private readonly Dictionary<int, (Task<IReadOnlyList<MenuCommand>> Reading, int Tries)> _read = [];
    private readonly HashSet<int> _told = [];

    public void Read(RunningAppInfo app)
    {
        if (app.Pid <= 0 || _told.Contains(app.Pid)) return;
        int tries = 0;
        if (_read.TryGetValue(app.Pid, out var last))
        {
            // An app that has only just started may have no menus yet.
            if (!last.Reading.IsCompleted || last.Tries >= MaxTries || last.Reading is { IsCompletedSuccessfully: true, Result.Count: > 0 }) return;
            tries = last.Tries;
        }
        _read[app.Pid] = (Task.Run(() => ax.MenuCommands(app.Pid)), tries + 1);
    }

    /// <summary>The menu commands in words, or null when the model has them, the app has none or they are not read yet.</summary>
    public string? Tell(RunningAppInfo app, IEnumerable<string> windowTitles)
    {
        if (_told.Contains(app.Pid) || !_read.TryGetValue(app.Pid, out var last) || last.Reading is not { IsCompletedSuccessfully: true, Result: { Count: > 0 } commands }) return null;
        if (MenuCommand.Text(commands, [.. windowTitles.Select(t => t.Trim()).Where(t => t.Length > 2)]) is not { } text) return null;
        _told.Add(app.Pid);
        string marks = text.Contains(MenuCommand.OnMark, StringComparison.Ordinal) ? $" ({MenuCommand.OnMark.Trim()}: it is on now, choosing it turns it off)" : string.Empty;
        return $"MENU COMMANDS of {app.AppName}, for `ax_menu`{marks}:\n{text}";
    }

    /// <summary>The request that told them was taken back.</summary>
    public void TakeBack(RunningAppInfo app) => _told.Remove(app.Pid);

    /// <summary>The command that the app itself gives these keys ("ctrl+s"), in its own language.</summary>
    public MenuCommand? CommandOf(int pid, string shortcut) =>
        _read.TryGetValue(pid, out var last) && last.Reading is { IsCompletedSuccessfully: true, Result: var commands } ? commands.FirstOrDefault(c => c.Shortcut == shortcut) : null;

    /// <summary>A request that was put together elsewhere has told them.</summary>
    public void WereTold(int pid) => _told.Add(pid);
}
