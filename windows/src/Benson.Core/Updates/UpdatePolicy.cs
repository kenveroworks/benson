using Benson.Core.State;

namespace Benson.Core.Updates;

public enum UpdateState
{
    /// <summary>Up to date, or nothing found yet.</summary>
    Idle,
    /// <summary>A newer version was found. It is being downloaded and checked.</summary>
    Downloading,
    /// <summary>
    /// Downloaded and checked. It installs when Benson quits or is not being used, or with "Restart to update".
    /// </summary>
    Ready,
    /// <summary>Benson is about to quit and come back as the new version.</summary>
    Installing,
    /// <summary>The last update failed its signature or hash check. It was thrown away, and no link is shown for it.</summary>
    Refused,
    /// <summary>This copy cannot update itself (a read-only folder, for example): the link is shown instead.</summary>
    Manual
}

public readonly record struct UpdateStatus(UpdateState State, string? Version = null);

/// <summary>What keeps an update from relaunching Benson.</summary>
/// <param name="Work">What Esc twice would stop: a task, a question, speech, the open command bar, a guide or a recording.</param>
/// <param name="IsSessionAwake">The microphone is open for follow-ups.</param>
/// <param name="IsWatching">A screen watcher is running.</param>
/// <param name="IsDownloading">A voice pack is downloading.</param>
/// <param name="IsWindowInUse">Setup is open, or Settings is being used.</param>
/// <param name="IsSettingsLeftOpen">Settings is open behind other apps, with nothing half-typed in it.</param>
/// <param name="HasConversation">Something was said since Benson started. It lives in memory, so a restart loses it.</param>
/// <param name="IsLocked">The screen is locked. A fresh launch would not know that and would open the microphone.</param>
public sealed record UpdateActivity(
    KeyboardAbortActivity Work,
    bool IsSessionAwake = false,
    bool IsWatching = false,
    bool IsDownloading = false,
    bool IsWindowInUse = false,
    bool IsSettingsLeftOpen = false,
    bool HasConversation = false,
    bool IsLocked = false);

/// <summary>When a downloaded update may install and relaunch Benson by itself. Never while it is doing anything.</summary>
public static class UpdateInstallPolicy
{
    /// <summary>
    /// How long Benson must have been idle before it relaunches for an update when that would cost something: the
    /// conversation, or a Settings window left open.
    /// </summary>
    public static readonly TimeSpan QuietTime = TimeSpan.FromMinutes(10);

    /// <summary>The same when there is nothing to lose. So opening Benson is enough to get an update that was waiting.</summary>
    public static readonly TimeSpan FreshQuietTime = TimeSpan.FromMinutes(1);

    /// <summary>Whether a relaunch now would cost something, so that the longer time counts.</summary>
    public static bool CostsSomething(UpdateActivity activity) => activity.HasConversation || activity.IsSettingsLeftOpen;

    public static bool IsIdle(UpdateActivity activity) =>
        !KeyboardAbortPolicy.ShouldAct(activity.Work)
        && !activity.IsSessionAwake
        && !activity.IsWatching
        && !activity.IsDownloading
        && !activity.IsWindowInUse
        && !activity.IsLocked;
}

/// <summary>How long Benson has been idle without a break. Anything it does starts the count again.</summary>
public sealed class UpdateQuietClock
{
    private readonly object _lock = new();
    private DateTimeOffset? _quietSince;

    public void NoteActivity()
    {
        lock (_lock) _quietSince = null;
    }

    /// <summary>Records one look at Benson. True once it has been idle at every look for that long.</summary>
    public bool IsQuiet(bool idle, DateTimeOffset now, TimeSpan forTime)
    {
        lock (_lock)
        {
            if (!idle)
            {
                _quietSince = null;
                return false;
            }
            // A clock set back must not leave the start in the future.
            if (_quietSince is not { } since || since > now)
            {
                _quietSince = now;
                return forTime <= TimeSpan.Zero;
            }
            return now - since >= forTime;
        }
    }
}

/// <summary>The wording of the update line and its switch, shared by the Windows and Linux apps.</summary>
public static class UpdateText
{
    public const string SwitchTitle = "Update automatically";
    public const string Restart = "Restart to update";

    public const string UsedByAnother = "Another app, such as a code editor, is using Benson right now. Close it, then press \"Restart to update\" again.";

    /// <summary>Shown once after an update, because Benson restarts by itself for one.</summary>
    public static string Updated(string version) => $"Benson is now on {version}.";

    /// <summary>Asked once: in setup, or the first time someone who already did setup runs a version that has it.</summary>
    public const string Question = "Keep Benson up to date automatically?";
    public const string QuestionDetail = "Updates are signed and install when you're not using it.";
    public const string Yes = "Yes, keep it updated";
    public const string No = "No, just tell me";

    public static string SwitchDetail(bool installsWhenIdle) => installsWhenIdle
        ? "Downloads new releases from GitHub and installs them when you're not using Benson, or when you quit. Never while it is listening or working."
        : "Downloads new releases from GitHub and installs them when you quit.";

    public static string Describe(UpdateStatus status, bool automatic, string? availableTag, bool installsWhenIdle)
    {
        if (!string.IsNullOrWhiteSpace(availableTag)) return $"Update available: {availableTag}. Download it from GitHub Releases.";
        if (!automatic) return "Benson looks for a newer release every hour and tells you here. It installs nothing.";
        return status.State switch
        {
            UpdateState.Downloading => $"Downloading Benson {status.Version}\u2026 You can keep using Benson.",
            UpdateState.Ready when installsWhenIdle => $"Benson {status.Version} is ready to install. It also installs by itself when you're not using Benson, or when you quit.",
            UpdateState.Ready => $"Benson {status.Version} is ready to install. It also installs when you quit.",
            UpdateState.Installing => $"Restarting for Benson {status.Version}\u2026 It will be back in a few seconds.",
            UpdateState.Refused => "The last update did not pass its signature check, so Benson did not install it.",
            UpdateState.Manual => "This copy of Benson cannot update itself. New releases are shown here with a link.",
            _ => "Benson looks for a newer release every hour."
        };
    }
}
