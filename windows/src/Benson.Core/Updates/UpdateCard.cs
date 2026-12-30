using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.State;

namespace Benson.Core.Updates;

public enum UpdateCardKind
{
    /// <summary>Benson was updated and has just started as this version.</summary>
    IsHere,
    /// <summary>This version is out, and nothing happens before the user says so.</summary>
    IsOut,
    /// <summary>It is downloaded, and Benson does not restart for it by itself here (<see cref="AutoUpdaterOptions.InstallsWhenIdle"/>).</summary>
    IsReady,
    /// <summary>They said so.</summary>
    Updating,
    /// <summary>It did not work, or this copy can't replace itself. The download page is what is left.</summary>
    ByHand,
    /// <summary>It did not pass its signature check. Nothing may point to it then.</summary>
    Refused,
    /// <summary>
    /// They work with another model than the one Benson does best with (<see cref="UpdateCard.Model"/>). Whether that one may
    /// take its place is asked a single time, because it costs something else and sends what they say somewhere else.
    /// </summary>
    OtherModel
}

/// <summary>
/// The card about an update, under the bar. Every version gets one, and never two. One question that has nothing to do with a
/// version is asked in the same place (<see cref="UpdateCardKind.OtherModel"/>).
/// </summary>
/// <param name="CanUpdate">This copy can replace itself. Another one can only show the page.</param>
public sealed record UpdateCard(UpdateCardKind Kind, UpdateNotes Notes, bool CanUpdate = true)
{
    /// <summary>What they work with, for <see cref="UpdateCardKind.OtherModel"/>.</summary>
    public OtherModel Model { get; init; } = new(OtherModelKind.Haiku);

    /// <summary>It waits for an answer, and comes back until it got one.</summary>
    public bool IsImportant => Notes.Important is not null && Kind == UpdateCardKind.IsOut;

    public string Title => Kind switch
    {
        UpdateCardKind.IsHere => $"Benson {Notes.ShortVersion} is here",
        UpdateCardKind.IsOut => IsImportant ? "Important update" : $"Benson {Notes.ShortVersion} is out",
        UpdateCardKind.IsReady => $"Benson {Notes.ShortVersion} is ready",
        UpdateCardKind.Updating => $"Getting Benson {Notes.ShortVersion}\u2026",
        UpdateCardKind.ByHand => $"Benson {Notes.ShortVersion} could not be installed",
        UpdateCardKind.OtherModel => Model.Title,
        _ => "Update refused"
    };

    public string Message => Kind switch
    {
        UpdateCardKind.IsHere => string.Empty,
        UpdateCardKind.IsOut => Notes.Important ?? string.Empty,
        UpdateCardKind.IsReady => "It installs when Benson restarts. Your desktop may then ask again whether Benson can see your screen.",
        UpdateCardKind.Updating => "It restarts by itself once everything is there.",
        UpdateCardKind.ByHand => "You can get it from the download page.",
        UpdateCardKind.OtherModel => Model.Message,
        _ => "It did not pass its signature check, so nothing was installed."
    };

    /// <summary>The lines about what is new. An important update only says what it is about.</summary>
    public IReadOnlyList<string> Lines => Kind is UpdateCardKind.IsHere or UpdateCardKind.IsReady || Kind == UpdateCardKind.IsOut && !IsImportant ? Notes.Lines : [];

    public string? Yes => Kind switch
    {
        UpdateCardKind.IsHere => "Got it",
        UpdateCardKind.IsOut => CanUpdate ? "Update now" : "Open the page",
        UpdateCardKind.IsReady => UpdateText.Restart,
        UpdateCardKind.Updating => null,
        UpdateCardKind.ByHand => "Open the page",
        UpdateCardKind.OtherModel => Model.Yes,
        _ => "OK"
    };

    public string? No => Kind switch
    {
        UpdateCardKind.IsHere => "Get news by email",
        UpdateCardKind.IsOut or UpdateCardKind.IsReady or UpdateCardKind.ByHand => "Later",
        UpdateCardKind.OtherModel => Model.No,
        _ => null
    };

    /// <summary>Leads to the release on GitHub. Null where there is nothing to read about.</summary>
    public string? Link => Kind is UpdateCardKind.IsHere or UpdateCardKind.IsOut or UpdateCardKind.IsReady ? $"Everything new in {Notes.ShortVersion}" : null;
}

public static class UpdateCardRules
{
    /// <summary>How long a card stays that needs no answer. The time stands still while the pointer is on it.</summary>
    public const int ReadingSeconds = 30;
    /// <summary>Gone sooner than this, nobody has read it.</summary>
    public const int GlanceSeconds = 6;
    /// <summary>Two different ones are at least this far apart.</summary>
    public const int BetweenCardsSeconds = 60;
    /// <summary>Somebody has touched the computer this recently, so somebody is there to see it.</summary>
    public const double PresentSeconds = 45;
    /// <summary>An important update that was put off, or one that waits for a restart, is brought up again after this long.</summary>
    public static readonly TimeSpan Later = TimeSpan.FromDays(1);

    /// <summary>
    /// Whether this is the first start of a newer version. Versions before this one did not write down what they were, so for
    /// them a finished setup says that Benson was here before.
    /// </summary>
    public static bool IsFirstRunAfterUpdate(string current, string? lastRun, bool setupDone) =>
        setupDone && (string.IsNullOrEmpty(lastRun) || UpdateChecker.IsNewerVersion(current, lastRun));

    /// <summary>
    /// Whether this version still has to be shown, right after it started. A new user has nothing to compare it with, and who
    /// saw the card before the update has read it.
    /// </summary>
    public static bool ShowsWhatIsHere(string current, string? shown, bool isUpdate) =>
        isUpdate && (string.IsNullOrEmpty(shown) || UpdateChecker.IsNewerVersion(current, shown));

    /// <summary>Whether to say that this version is out: once, or once a day as long as an important one is missing.</summary>
    public static bool ShowsWhatIsOut(UpdateNotes notes, string? shown, DateTimeOffset? putOffAt, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(shown) || UpdateChecker.IsNewerVersion(notes.Version, shown)) return true;
        return notes.Important is not null && IsLater(putOffAt, now);
    }

    /// <summary>Whether to say that this version waits for a restart: once a day, because someone who never quits Benson would never get it.</summary>
    public static bool ShowsWhatIsReady(string version, string? shown, DateTimeOffset? putOffAt, DateTimeOffset now) =>
        string.IsNullOrEmpty(shown) || UpdateChecker.IsNewerVersion(version, shown) || IsLater(putOffAt, now);

    private static bool IsLater(DateTimeOffset? putOffAt, DateTimeOffset now) => putOffAt is not { } at || now - at >= Later || now < at;

    /// <summary>
    /// Benson is not being used, nothing else of it is on the screen, and somebody is there who is not in the middle of a film
    /// or a talk.
    /// </summary>
    public static bool IsRightMoment(UpdateActivity activity, bool isReplyShowing, bool isAskingAboutUpdates, double secondsSinceInput, bool isWatchingSomething) =>
        !KeyboardAbortPolicy.ShouldAct(activity.Work) && activity.Work.Phase == JarvisPhase.Sleeping && !activity.IsSessionAwake && !activity.IsLocked
        && !isReplyShowing && !isAskingAboutUpdates && secondsSinceInput < PresentSeconds && !isWatchingSomething;
}
