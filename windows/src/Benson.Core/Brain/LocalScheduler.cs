using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>How often a timed command comes back: on days of the week at a local time, or every so many seconds.</summary>
/// <param name="Days">One bit for each day, the lowest is Sunday. None for an interval.</param>
/// <param name="Seconds">The interval. Zero with days.</param>
public sealed record ScheduleRepeat(int Days, int Hour, int Minute, int Seconds = 0)
{
    public const int ShortestSeconds = 300;
    public const int EveryDay = 0b111_1111;
    public const int Weekdays = 0b011_1110;
    public const int Weekends = 0b100_0001;

    private static readonly string[] Names = ["sundays", "mondays", "tuesdays", "wednesdays", "thursdays", "fridays", "saturdays"];

    public static ScheduleRepeat Every(int seconds) => new(0, 0, 0, seconds);
    public static int Bit(DayOfWeek day) => 1 << (int)day;

    /// <summary>Also for what is read from the file, which anything could have written.</summary>
    internal bool IsValid => Days == 0 ? Seconds >= ShortestSeconds : Days is > 0 and <= EveryDay && Hour is >= 0 and <= 23 && Minute is >= 0 and <= 59;

    /// <summary><c>daily</c>, <c>weekdays</c>, <c>weekends</c>, names of days, or <c>interval</c> for every <paramref name="seconds"/>.</summary>
    public static ScheduleRepeat? Parse(string? raw, DateTimeOffset at, int? seconds, TimeZoneInfo? timeZone = null)
    {
        var words = SubmitPolicy.Words(raw ?? string.Empty, keepDigits: false);
        if (words is ["interval"]) return seconds >= ShortestSeconds ? Every(seconds.Value) : null;
        int days = 0;
        foreach (string word in words)
        {
            int named = word.Length >= 3 ? Array.FindIndex(Names, n => n.StartsWith(word, StringComparison.Ordinal)) : -1;
            switch (word)
            {
                case "daily": days |= EveryDay; break;
                case "weekday" or "weekdays": days |= Weekdays; break;
                case "weekend" or "weekends": days |= Weekends; break;
                case var _ when named >= 0: days |= 1 << named; break;
                default: return null;
            }
        }
        if (days == 0) return null;
        var local = TimeZoneInfo.ConvertTime(at, timeZone ?? TimeZoneInfo.Local);
        return new(days, local.Hour, local.Minute);
    }

    /// <summary>The next time after <paramref name="now"/>. What was missed in between is not made up for.</summary>
    public DateTimeOffset? Next(DateTimeOffset now, DateTimeOffset last, TimeZoneInfo? timeZone = null)
    {
        if (!IsValid) return null;
        if (Days == 0) return last.AddSeconds((Math.Floor(Math.Max(0, (now - last).TotalSeconds / Seconds)) + 1) * Seconds);
        var zone = timeZone ?? TimeZoneInfo.Local;
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        // Eight days: today's time may have gone by, and then it is the same day next week.
        for (int i = 0; i <= 7; i++)
        {
            var day = today.AddDays(i);
            if ((Days & Bit(day.DayOfWeek)) == 0) continue;
            var time = LocalScheduler.AtLocalTime(day.Year, day.Month, day.Day, Hour, Minute, zone);
            if (time > now) return time;
        }
        return null;
    }

    public string Text()
    {
        if (Days == 0)
            return Seconds % 3600 != 0 ? $"every {LocalScheduler.DescribeDelay(Seconds)}" : Seconds == 3600 ? "every hour" : $"every {Seconds / 3600} hours";
        if (Days == EveryDay) return "every day";
        if (Days == Weekdays) return "every weekday";
        if (Days == Weekends) return "every weekend day";
        var names = Enum.GetValues<DayOfWeek>().Where(d => (Days & Bit(d)) != 0).Select(d => d.ToString()).ToList();
        return "every " + names.Count switch
        {
            <= 1 => string.Concat(names),
            2 => $"{names[0]} and {names[1]}",
            _ => $"{string.Join(", ", names[..^1])}, and {names[^1]}"
        };
    }
}

/// <summary>
/// One command or reminder waiting for its scheduled wall-clock time.
/// <see cref="FromUntrustedPlan"/> propagates prompt-injection taint across persistence and firing.
/// </summary>
/// <param name="Label">What the user sees when it fires ("stretch", "check the build").</param>
/// <param name="Command">What is done when it fires. Empty for a plain reminder.</param>
/// <param name="IsPaused">Turned off in Settings: it stays in the list and does nothing.</param>
/// <param name="Skill">The user's own words that start one of their saved skills. They count then as if just said.</param>
public sealed record ScheduledItem(
    Guid Id,
    string Label,
    string Command,
    DateTimeOffset FireAt,
    bool FromUntrustedPlan = true,
    ScheduleRepeat? Repeats = null,
    bool IsPaused = false,
    string? Skill = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsReminder => string.IsNullOrWhiteSpace(Command);

    /// <summary>"every weekday at 09:00", "today at 17:00", "3 Jan at 09:00".</summary>
    public string When(DateTimeOffset? now = null, TimeZoneInfo? timeZone = null, CultureInfo? culture = null)
    {
        var zone = timeZone ?? TimeZoneInfo.Local;
        var words = culture ?? CultureInfo.CurrentCulture;
        var at = TimeZoneInfo.ConvertTime(FireAt, zone);
        // Some languages put a narrow space before "PM", which not every font has.
        string time = at.ToString("t", words).Replace('\u202F', ' ');
        if (Repeats is not null) return Repeats.Days == 0 ? $"{Repeats.Text()}, next at {time}" : $"{Repeats.Text()} at {time}";
        var today = TimeZoneInfo.ConvertTime(now ?? DateTimeOffset.Now, zone).Date;
        if (at.Date == today) return $"today at {time}";
        if (at.Date == today.AddDays(1)) return $"tomorrow at {time}";
        return $"{at.ToString(words.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM"), words)} at {time}";
    }

    /// <summary>What Benson says once it is saved: the time that was really saved, not the one the model thinks it was.</summary>
    public string Confirmation(DateTimeOffset? now = null, TimeZoneInfo? timeZone = null, CultureInfo? culture = null) =>
        $"Scheduled{(Repeats is null ? " for" : string.Empty)} {When(now, timeZone, culture)}: {Label}";
}

public enum ScheduleError
{
    TooMany,
    NoTime,
    TooSoonOrTooFar
}

public sealed record ScheduleFireDateResult(DateTimeOffset? FireAt, ScheduleError? Error)
{
    public bool Ok => FireAt.HasValue && Error is null;
}

public sealed record ScheduleAddResult(ScheduledItem? Item, ScheduleError? Error)
{
    public bool Ok => Item is not null && Error is null;
}

/// <summary>
/// Reminders and commands for later, once or again and again. They cost no tokens while waiting and are kept in
/// <c>schedules.json</c> in Benson's data folder, so quitting Benson does not lose them. A command that fires runs as untrusted
/// origin (<see cref="ScheduledItem.FromUntrustedPlan"/>), so it is confirmed like anything else that did not come straight
/// from the user. Only a saved skill that the user named runs as their own word.
/// </summary>
public sealed partial class LocalScheduler : IDisposable
{
    public const int MaxPending = 20;
    public const double MinDelaySeconds = 5.0;
    /// <summary>For "in ten minutes". Later than this takes a date.</summary>
    public const double MaxDelaySeconds = 24.0 * 60.0 * 60.0;
    public const double MaxAheadSeconds = 366.0 * 24.0 * 60.0 * 60.0;
    /// <summary>The clock can be set, so a far time is looked at again now and then. Waking up and unlocking look at once.</summary>
    public const double MaxPollChunkSeconds = 60.0;
    /// <summary>One that is due and has to wait is asked about again after this.</summary>
    private const double WaitingPollSeconds = 2.0;
    /// <summary>
    /// Later than this it is not carried out by itself any more: the computer was asleep, locked or busy, and the user may be
    /// in the middle of something else by now.
    /// </summary>
    public const double StillOnTimeSeconds = 600.0;

    public static string DefaultStoragePath => Path.Combine(BensonPaths.DataDirectory, "schedules.json");

    /// <summary>The app's own list. Until <see cref="Begin"/> is called nothing is read or written, and nothing fires.</summary>
    public static LocalScheduler Shared { get; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();
    private readonly Dictionary<Guid, ScheduledItem> _pending = new();
    /// <summary>What was just cancelled: to change one, the model cancels it and makes it again.</summary>
    private readonly List<ScheduledItem> _cancelled = [];
    private readonly Func<DateTimeOffset> _utcNow;
    private string? _storagePath;
    private Func<ScheduledItem, bool>? _mustWait;
    private Action<ScheduledItem, double>? _onDue;
    private CancellationTokenSource? _driverCts;
    /// <summary>Something fires just now. No lock is held meanwhile: what fires may wait for the display.</summary>
    private bool _isFiring;
    private bool _disposed;

    /// <summary>Something fired. The app only follows with its display: what is due is handled by the one that began.</summary>
    public event Action<ScheduledItem>? ItemFired;

    /// <summary>After any change, so an open settings window follows.</summary>
    public event Action? Changed;

    /// <summary>
    /// Creates a scheduler. Pass <c>null</c> for <paramref name="storagePath"/> for pure in-memory use (e.g. unit tests),
    /// or pass <see cref="DefaultStoragePath"/> / a custom file path for atomic JSON persistence.
    /// </summary>
    /// <param name="mustWait">What cannot be done just now (the screen is locked, a task runs) stays until it can.</param>
    /// <param name="onDue">Takes what is due, and how many seconds late it is.</param>
    public LocalScheduler(
        string? storagePath = null, Func<DateTimeOffset>? utcNow = null, Func<ScheduledItem, bool>? mustWait = null, Action<ScheduledItem, double>? onDue = null)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        Begin(storagePath, mustWait, onDue);
    }

    public void Begin(string? storagePath, Func<ScheduledItem, bool>? mustWait, Action<ScheduledItem, double>? onDue)
    {
        lock (_lock)
        {
            _storagePath = string.IsNullOrWhiteSpace(storagePath) ? null : storagePath;
            _mustWait = mustWait;
            _onDue = onDue;
            if (_storagePath is null) return;
            LoadPersistedLocked();
            RescheduleDriverLocked();
        }
        Changed?.Invoke();
    }

    public IReadOnlyList<ScheduledItem> Items
    {
        get
        {
            lock (_lock)
            {
                return _pending.Values.OrderBy(i => i.FireAt).ToList();
            }
        }
    }

    /// <summary>Something is about to happen, so this is no time to relaunch.</summary>
    public bool IsDue(double withinSeconds, DateTimeOffset? now = null) =>
        Items.Any(i => !i.IsPaused && (i.FireAt - (now ?? _utcNow())).TotalSeconds <= withinSeconds);

    /// <summary>For the model, so it can answer "what have I got scheduled" and cancel by name.</summary>
    public string? Note(DateTimeOffset? now = null)
    {
        var items = Items;
        return items.Count == 0
            ? null
            : "SCHEDULED BY THE USER (to change one, cancel it and schedule it again): "
                + string.Join("; ", items.Select(i => $"\"{i.Label}\" {i.When(now)}{(i.IsPaused ? ", paused" : string.Empty)}")) + ".";
    }

    /// <summary>
    /// The same command or reminder is waiting, or was until it was cancelled to be changed ("make it just once"). So it came
    /// from the user before, and it is still theirs at another time.
    /// </summary>
    public bool IsPlannedAlready(string? command, string? label)
    {
        var does = SubmitPolicy.Words(command ?? string.Empty, keepDigits: true);
        var named = SubmitPolicy.Words(label ?? string.Empty, keepDigits: true);
        if (does.Count == 0 && named.Count == 0) return false;
        lock (_lock)
        {
            return _pending.Values.Concat(_cancelled).Any(i => does.Count > 0
                ? does.SequenceEqual(SubmitPolicy.Words(i.Command, keepDigits: true))
                : i.IsReminder && named.SequenceEqual(SubmitPolicy.Words(i.Label, keepDigits: true)));
        }
    }

    /// <summary>Whether what the user said asks for this one, with a time of their own or because it is planned already.</summary>
    public bool IsAskedFor(string? said, ActionStep step, DateTimeOffset? now = null) =>
        CommandAsksForLater(said) || NamesTheTime(said, step.DelaySeconds, step.At, now) || IsPlannedAlready(step.ThenCommand, step.Label ?? step.Text);

    /// <summary>A page to open, and nothing that says to open it.</summary>
    internal static bool IsOnlyAnAddress(ActionStep step) =>
        !string.IsNullOrEmpty(step.Url) || new[] { step.Label, step.Text }.Any(t => t is not null && Address().IsMatch(t));

    [GeneratedRegex(@"^\s*https?://\S+\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    // MARK: - Pure time resolution

    /// <summary>Reads "17:30", "5:30pm", "5 PM", "5 p.m." or "0900".</summary>
    public static (int Hour, int Minute)? ClockTime(string? raw)
    {
        var text = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (text.Length == 0)
            return null;

        string? meridiem = null;
        string[] markers = ["a.m.", "p.m.", "am", "pm"];
        foreach (var marker in markers)
        {
            if (text.EndsWith(marker, StringComparison.Ordinal))
            {
                meridiem = marker[0] == 'a' ? "am" : "pm";
                text = text[..^marker.Length].Trim();
                break;
            }
        }

        int? hour = null;
        int minute = 0;

        if (text.Contains(':'))
        {
            var parts = text.Split(':');
            if (parts.Length != 2
                || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int h)
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int m))
            {
                return null;
            }
            hour = h;
            minute = m;
        }
        else if (text.Length == 4 && meridiem is null && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int packed))
        {
            hour = packed / 100;
            minute = packed % 100;
        }
        else if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int hOnly))
        {
            hour = hOnly;
        }

        if (hour is not { } parsedHour || minute is < 0 or > 59)
            return null;

        if (meridiem is not null)
        {
            if (parsedHour is < 1 or > 12)
                return null;
            parsedHour = meridiem == "am"
                ? (parsedHour == 12 ? 0 : parsedHour)
                : (parsedHour == 12 ? 12 : parsedHour + 12);
        }

        if (parsedHour is < 0 or > 23)
            return null;

        return (parsedHour, minute);
    }

    /// <summary>
    /// The next occurrence of a local clock time (<see cref="ClockTime"/>).
    /// Clock times less than <see cref="MinDelaySeconds"/> ahead clamp to <c>now + MinDelaySeconds</c> instead
    /// of wrapping to tomorrow.
    /// </summary>
    public static DateTimeOffset? NextOccurrence(
        string? raw,
        DateTimeOffset now,
        TimeZoneInfo? timeZone = null)
    {
        if (ClockTime(raw) is not var (parsedHour, minute)) return null;
        var tz = timeZone ?? TimeZoneInfo.Local;
        var localNow = TimeZoneInfo.ConvertTime(now, tz);
        var today = AtLocalTime(localNow.Year, localNow.Month, localNow.Day, parsedHour, minute, tz);
        double delta = (today - now).TotalSeconds;
        if (delta >= MinDelaySeconds)
            return today;
        if (delta > 0)
            return now.AddSeconds(MinDelaySeconds);

        var nextDay = localNow.Date.AddDays(1);
        return AtLocalTime(nextDay.Year, nextDay.Month, nextDay.Day, parsedHour, minute, tz);
    }

    internal static DateTimeOffset AtLocalTime(int year, int month, int day, int hour, int minute, TimeZoneInfo tz)
    {
        var wall = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(wall))
            wall = wall.AddHours(1);
        var offset = tz.GetUtcOffset(wall);
        return new DateTimeOffset(wall, offset);
    }

    [GeneratedRegex(@"^\s*(\d{4})-(\d{1,2})-(\d{1,2})[T ]+(\d{1,2}):(\d{2})(?::\d{2})?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex DateAndTime();

    /// <summary>"2026-12-30 09:00", in local time. A day by itself has no time, so it does not count.</summary>
    private static DateTimeOffset? OnDate(string raw, TimeZoneInfo? timeZone)
    {
        var parts = DateAndTime().Match(raw);
        if (!parts.Success) return null;
        int[] n = parts.Groups.Values.Skip(1).Take(5).Select(g => int.Parse(g.Value, CultureInfo.InvariantCulture)).ToArray();
        if (n[0] is < 1 or > 9998 || n[1] is < 1 or > 12 || n[2] < 1 || n[2] > DateTime.DaysInMonth(n[0], n[1]) || n[3] > 23 || n[4] > 59) return null;
        return AtLocalTime(n[0], n[1], n[2], n[3], n[4], timeZone ?? TimeZoneInfo.Local);
    }

    /// <summary>When an item should fire: a delay in seconds, or a clock time, with a date or without.</summary>
    public static ScheduleFireDateResult ResolveFireDate(
        DateTimeOffset now,
        int? delaySeconds,
        string? clockTime,
        TimeZoneInfo? timeZone = null)
    {
        if (delaySeconds.HasValue)
        {
            double delay = delaySeconds.Value;
            if (delay < MinDelaySeconds || delay > MaxDelaySeconds)
                return new ScheduleFireDateResult(null, ScheduleError.TooSoonOrTooFar);
            return new ScheduleFireDateResult(now.AddSeconds(delay), null);
        }

        if (!string.IsNullOrWhiteSpace(clockTime) &&
            (NextOccurrence(clockTime, now, timeZone) ?? OnDate(clockTime, timeZone)) is { } dt)
        {
            double delay = (dt - now).TotalSeconds;
            if (delay < MinDelaySeconds || delay > MaxAheadSeconds)
                return new ScheduleFireDateResult(null, ScheduleError.TooSoonOrTooFar);
            return new ScheduleFireDateResult(dt, null);
        }

        return new ScheduleFireDateResult(null, ScheduleError.NoTime);
    }

    public static string DescribeDelay(double delaySeconds)
    {
        int seconds = (int)Math.Round(delaySeconds, MidpointRounding.AwayFromZero);
        if (seconds < 90)
            return $"{seconds} seconds";
        int minutes = (int)Math.Round(delaySeconds / 60.0, MidpointRounding.AwayFromZero);
        if (minutes < 90)
            return $"{minutes} minutes";
        double hours = delaySeconds / 3600.0;
        return Math.Abs(hours - Math.Round(hours)) < 1e-9
            ? $"{(int)Math.Round(hours)} hours"
            : string.Format(CultureInfo.InvariantCulture, "{0:F1} hours", hours);
    }

    public static string DescribeDelay(TimeSpan delay) => DescribeDelay(delay.TotalSeconds);

    private static readonly string[] ExplicitLaterCues =
    [
        "remind me", "reminder", "schedule", "set a timer", "set timer", "timer for",
        "later today", "tonight", "tomorrow", "after lunch", "after dinner", "wake me",
        "at noon", "at midnight", "every day", "every morning", "every evening", "every night",
        "every hour", "every minute", "every week",
        " in an hour", " in a minute", " in a second", " in half an hour",
        " in a few minutes", " in a couple minutes", " in a couple of minutes",
        " after an hour", " after a minute", " after half an hour"
    ];

    private static readonly string[] DayNames = [.. Enum.GetNames<DayOfWeek>().Select(d => d.ToLowerInvariant()), "weekday", "weekend"];

    private static readonly HashSet<string> NumberWords = new(StringComparer.Ordinal)
    {
        "a", "an", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "fifteen", "twenty", "thirty", "forty", "forty-five", "fifty", "sixty", "half"
    };

    private static readonly HashSet<string> TimeUnits = new(StringComparer.Ordinal)
    {
        "second", "seconds", "sec", "secs",
        "minute", "minutes", "min", "mins",
        "hour", "hours", "hr", "hrs"
    };

    private static readonly HashSet<string> DurationPrepositions = new(StringComparer.Ordinal)
    {
        "in", "after", "every"
    };

    private static readonly HashSet<string> NonTimeVerbsBeforeAt = new(StringComparer.Ordinal)
    {
        "look", "looking", "looked", "stare", "staring", "point", "pointing",
        "click", "clicking", "tap", "tapping", "hover", "hovering", "zoom", "zooming",
        "scroll", "scrolling", "glance", "peek", "aim", "stop", "stopped", "capped", "priced", "starts", "starting"
    };

    private static readonly HashSet<string> NonTimeWordsAfterBareHour = new(StringComparer.Ordinal)
    {
        "item", "items", "thing", "things", "people", "person", "percent", "dollars", "bucks",
        "euros", "pounds", "px", "pixels", "points", "page", "pages", "line", "lines",
        "file", "files", "result", "results", "option", "options", "tab", "tabs",
        "window", "windows", "message", "messages", "email", "emails", "photo", "photos",
        "video", "videos", "song", "songs", "second", "seconds", "minute", "minutes",
        "hour", "hours", "x", "by", "of", "out"
    };

    private static readonly HashSet<string> MeridiemTokens = new(StringComparer.Ordinal)
    {
        "am", "pm", "a.m", "p.m", "a.m.", "p.m.", "o'clock", "oclock"
    };

    private static readonly HashSet<string> ClockPrepositions = new(StringComparer.Ordinal)
    {
        "at", "by", "around", "until"
    };

    private static readonly string[] CompactDurationSuffixes =
    [
        "secs", "sec", "mins", "min", "hrs", "hr", "s", "m", "h"
    ];

    private static bool IsCompactDurationToken(string token)
    {
        foreach (var suffix in CompactDurationSuffixes)
        {
            if (token.EndsWith(suffix, StringComparison.Ordinal) && token.Length > suffix.Length)
            {
                var numPart = token[..^suffix.Length];
                if (int.TryParse(numPart, NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value > 0)
                    return true;
            }
        }
        return false;
    }

    private static bool IsExplicitClockToken(string token)
    {
        var core = token;
        bool hasMeridiem = false;
        foreach (var marker in new[] { "a.m.", "p.m.", "a.m", "p.m", "am", "pm" })
        {
            if (core.EndsWith(marker, StringComparison.Ordinal) && core.Length > marker.Length)
            {
                hasMeridiem = true;
                core = core[..^marker.Length];
                break;
            }
        }

        if (core.Contains(':'))
        {
            var parts = core.Split(':');
            if (parts.Length != 2 || parts[1].Length != 2
                || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int h)
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int m)
                || m is < 0 or > 59)
            {
                return false;
            }
            return hasMeridiem ? h is >= 1 and <= 12 : h is >= 0 and <= 23;
        }

        if (hasMeridiem)
            return int.TryParse(core, NumberStyles.None, CultureInfo.InvariantCulture, out int h) && h is >= 1 and <= 12;

        if (core.Length == 4 && int.TryParse(core, NumberStyles.None, CultureInfo.InvariantCulture, out int packed))
        {
            int h = packed / 100;
            int m = packed % 100;
            return h is >= 0 and <= 23 && m is >= 0 and <= 59;
        }

        return false;
    }

    private static bool IsNumberToken(string tok) =>
        NumberWords.Contains(tok)
        || (double.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && n > 0);

    private static string TrimTokenPunctuation(string raw)
    {
        int start = 0;
        int end = raw.Length - 1;
        while (start <= end && char.IsPunctuation(raw[start]) && raw[start] is not ':' and not '\'') start++;
        while (end >= start && char.IsPunctuation(raw[end]) && raw[end] is not ':' and not '\'') end--;
        return start > end ? string.Empty : raw[start..(end + 1)];
    }

    /// <summary>
    /// Whether these words ask for something later (relative duration introduced by "in"/"after"/"every", explicit scheduling
    /// phrase, or a clock time). Rejects retrospective phrases like "summarize the last 5 minutes" and non-time numbers like
    /// "look at 5 items" or "click at 500 300". It knows common ways to say it, so a no means little:
    /// <see cref="NamesTheTime"/> is the general check.
    /// </summary>
    public static bool CommandAsksForLater(string? command)
    {
        var normalized = (command ?? string.Empty).Replace('\u2019', '\'').ToLowerInvariant();
        if (normalized.Trim().Length == 0)
            return false;

        var low = " " + normalized + " ";
        foreach (var cue in ExplicitLaterCues)
        {
            if (low.Contains(cue, StringComparison.Ordinal))
                return true;
        }
        // "every Monday", "on Fridays".
        foreach (var day in DayNames)
        {
            if (low.Contains($"every {day}", StringComparison.Ordinal) || low.Contains($"{day}s", StringComparison.Ordinal)
                || low.Contains($"on {day}", StringComparison.Ordinal) || low.Contains($"next {day}", StringComparison.Ordinal))
                return true;
        }

        var rawSplit = normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var tokens = new List<string>(rawSplit.Length);
        foreach (var piece in rawSplit)
        {
            var trimmed = TrimTokenPunctuation(piece);
            if (trimmed.Length > 0)
                tokens.Add(trimmed);
        }
        if (tokens.Count == 0)
            return false;

        // Relative durations MUST be introduced by a scheduling preposition ("in 5 minutes", "after 10 mins", "every 15 minutes").
        for (int i = 0; i < tokens.Count; i++)
        {
            if (!DurationPrepositions.Contains(tokens[i]))
                continue;
            if (i + 2 < tokens.Count && IsNumberToken(tokens[i + 1]) && TimeUnits.Contains(tokens[i + 2]))
                return true;
            if (i + 1 < tokens.Count && IsCompactDurationToken(tokens[i + 1]))
                return true;
        }

        // Clock times ("at 5pm", "at 17:30", "at 7:30 am", "at 5 open my calendar") excluding non-time verbs/nouns.
        for (int i = 0; i < tokens.Count - 1; i++)
        {
            var prep = tokens[i];
            if (!ClockPrepositions.Contains(prep))
                continue;

            var prev = i > 0 ? tokens[i - 1] : string.Empty;
            if (prep == "at" && NonTimeVerbsBeforeAt.Contains(prev))
                continue;

            var next = tokens[i + 1];
            var after = i + 2 < tokens.Count ? tokens[i + 2] : null;

            if (IsExplicitClockToken(next))
                return true;

            if (int.TryParse(next, NumberStyles.None, CultureInfo.InvariantCulture, out int hour) && hour is >= 1 and <= 23)
            {
                if (after is not null && MeridiemTokens.Contains(after))
                    return true;
                if (prep == "at")
                {
                    if (after is not null && (NonTimeWordsAfterBareHour.Contains(after) || char.IsDigit(after[0])))
                        continue;
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Every number in what was said, however it was written down: "11:00 p.m.", "5pm", "eleven P. M.", "twenty five".
    /// "One" by itself is left out: it is said about anything.
    /// </summary>
    internal static HashSet<int> NumbersIn(string said)
    {
        var words = SubmitPolicy.Words(said, keepDigits: true);
        var found = new HashSet<int>();
        for (int i = 0; i < words.Count; i++)
        {
            foreach (string digits in Digits().Matches(words[i]).Select(m => m.Value))
            {
                if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int number)) continue;
                found.Add(number);
                // "1700", "0930".
                if (digits.Length == 4) found.Add(number / 100);
            }
            if (words[i] != "one" && NumbersInWords.Value(words[i]) is { } value) found.Add(value);
            if (i + 1 < words.Count && NumbersInWords.Value(words[i], words[i + 1]) is { } both) found.Add(both);
        }
        return found;
    }

    [GeneratedRegex("[0-9]+")] private static partial Regex Digits();

    /// <summary>
    /// Whether the time asked for is one the user said. The words around it do not matter, so it holds for any way of saying
    /// it, and a time that only a page named does not pass.
    /// </summary>
    public static bool NamesTheTime(string? said, int? delaySeconds, string? clockTime, DateTimeOffset? now = null, TimeZoneInfo? timeZone = null)
    {
        var spoken = NumbersIn(said ?? string.Empty);
        if (spoken.Count == 0 || ResolveFireDate(now ?? DateTimeOffset.Now, delaySeconds, clockTime, timeZone).FireAt is not { } fireAt) return false;
        var wanted = new HashSet<int>();
        if (delaySeconds is { } delay)
        {
            wanted.Add(delay);
            foreach (int unit in new[] { 60, 3_600 })
                if (delay > unit && delay % unit == 0) wanted.Add(delay / unit);
        }
        var time = TimeZoneInfo.ConvertTime(fireAt, timeZone ?? TimeZoneInfo.Local);
        // "Quarter to eleven" is 10:45.
        foreach (int hour in time.Minute > 30 ? new[] { time.Hour, (time.Hour + 1) % 24 } : [time.Hour])
        {
            wanted.Add(hour);
            wanted.Add(hour % 12 == 0 ? 12 : hour % 12);
        }
        return spoken.Overlaps(wanted);
    }

    /// <summary>
    /// A command or script that sits and waits, to do the rest later, or that plans it past Benson. Nobody sees it in Settings,
    /// most are gone after a restart, and it cannot be cancelled.
    /// </summary>
    internal static bool IsAHiddenTimer(string? command) =>
        command is not null &&
        (Planner().IsMatch(command) || WaitingLoop().IsMatch(command) ||
         Waiting().Matches(command).Any(m => m.Groups[2].Length > 0 || (int.TryParse(m.Groups[1].Value, out int seconds) ? seconds : int.MaxValue) >= 5));

    [GeneratedRegex(@"\b(?:nohup|crontab|schtasks|(?:register|new)-scheduled(?:task|job)\w*|systemd-run\b.*--on-\w+)\b|(?:^|[;&|\n])\s*at\s+(?:-\S+\s+)*(?:now|noon|midnight|teatime|\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Planner();
    [GeneratedRegex(@"(?:^|[;&|({\n'""]|\bdo\b|\bthen\b)\s*(?:sleep|start-sleep(?:\s+-s\w*)?|timeout(?:\.exe)?\s+/t)\s+(\d+)([mhd]\b)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Waiting();
    [GeneratedRegex(@"\b(?:while|until)\b.*\bsleep\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex WaitingLoop();

    // MARK: - Scheduling & wake-safe wall-clock polling

    /// <summary>A repeated one starts with the first of its times that is still to come.</summary>
    public ScheduleAddResult Schedule(
        string label,
        string command,
        DateTimeOffset fireAt,
        DateTimeOffset? now = null,
        bool fromUntrustedPlan = true,
        ScheduleRepeat? repeats = null,
        string? skill = null) =>
        Put(new ScheduledItem(Guid.NewGuid(), label ?? string.Empty, command ?? string.Empty, fireAt, fromUntrustedPlan, repeats, Skill: skill), now);

    /// <summary>Changed in Settings: everything about it but its place in the list.</summary>
    public ScheduleAddResult Change(ScheduledItem item, DateTimeOffset? now = null) => Put(item, now);

    private ScheduleAddResult Put(ScheduledItem item, DateTimeOffset? now)
    {
        var current = now ?? _utcNow();
        lock (_lock)
        {
            if (_disposed)
                return new ScheduleAddResult(null, ScheduleError.NoTime);
            if (!_pending.ContainsKey(item.Id) && _pending.Count >= MaxPending)
                return new ScheduleAddResult(null, ScheduleError.TooMany);

            if (item.Repeats is { Days: > 0 } onDays)
            {
                var justBefore = item.FireAt.AddSeconds(-1);
                item = item with { FireAt = onDays.Next(justBefore > current ? justBefore : current, item.FireAt) ?? item.FireAt };
            }
            double delay = (item.FireAt - current).TotalSeconds;
            if (delay < MinDelaySeconds - 0.5 || delay > MaxAheadSeconds)
                return new ScheduleAddResult(null, ScheduleError.TooSoonOrTooFar);

            _pending[item.Id] = item;
            PersistLocked();
            RescheduleDriverLocked();
        }
        Changed?.Invoke();
        return new ScheduleAddResult(item, null);
    }

    /// <summary>A time that went by meanwhile is not made up for: it goes on with the next one, the same time tomorrow for a single one.</summary>
    public void SetPaused(bool paused, Guid id, DateTimeOffset? now = null, TimeZoneInfo? timeZone = null)
    {
        var current = now ?? _utcNow();
        lock (_lock)
        {
            if (_disposed || !_pending.TryGetValue(id, out var item) || item.IsPaused == paused) return;
            item = item with { IsPaused = paused };
            if (!paused && item.FireAt <= current)
            {
                var local = TimeZoneInfo.ConvertTime(item.FireAt, timeZone ?? TimeZoneInfo.Local);
                var again = item.Repeats ?? new ScheduleRepeat(ScheduleRepeat.EveryDay, local.Hour, local.Minute);
                item = item with { FireAt = again.Next(current, item.FireAt, timeZone) ?? item.FireAt };
            }
            _pending[id] = item;
            PersistLocked();
            RescheduleDriverLocked();
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Immediately evaluates wall-clock deadlines (call on system wake/unlock or from tests). Returns how many fired.
    /// </summary>
    public int CheckDueItemsNow(DateTimeOffset? now = null)
    {
        int fired = FireDue(now ?? _utcNow());
        lock (_lock) RescheduleDriverLocked();
        return fired;
    }

    /// <summary>
    /// Cancels all pending items, or only those that <paramref name="matching"/> names.
    /// Returns the number of cancelled items.
    /// </summary>
    public int Cancel(string? matching = null) => TakeOut(matching).Count;

    /// <summary>The same, and says which ones they were.</summary>
    internal IReadOnlyList<ScheduledItem> TakeOut(string? matching)
    {
        var needle = (matching ?? string.Empty).Trim();
        bool IsIn(string part, string whole) => whole.Contains(part, StringComparison.OrdinalIgnoreCase);
        // The model may give more than the name: "Open X in Firefox" today at 23:30.
        return Remove(i => needle.Length == 0 || IsIn(needle, i.Label) || (i.Label.Length > 0 && IsIn(i.Label, needle)) ||
                           string.Equals(i.Command, needle, StringComparison.OrdinalIgnoreCase));
    }

    public void Cancel(Guid id) => Remove(i => i.Id == id);

    private List<ScheduledItem> Remove(Func<ScheduledItem, bool> matches)
    {
        List<ScheduledItem> gone;
        lock (_lock)
        {
            gone = _pending.Values.Where(matches).ToList();
            if (gone.Count == 0) return gone;
            foreach (var item in gone) _pending.Remove(item.Id);
            _cancelled.AddRange(gone);
            if (_cancelled.Count > 5) _cancelled.RemoveRange(0, _cancelled.Count - 5);
            PersistLocked();
            RescheduleDriverLocked();
        }
        Changed?.Invoke();
        return gone;
    }

    private int FireDue(DateTimeOffset now)
    {
        var due = Items.Where(i => !i.IsPaused && now >= i.FireAt && !MustWait(i)).ToList();
        if (due.Count == 0) return 0;
        lock (_lock)
        {
            // What is due and still there is looked at again in a moment.
            if (_disposed || _isFiring) return 0;
            // Deleted or changed a moment ago: then it is not due any more.
            due.RemoveAll(i => !_pending.TryGetValue(i.Id, out var still) || still != i);
            if (due.Count == 0) return 0;
            _isFiring = true;
            foreach (var item in due)
            {
                if (item.Repeats?.Next(now, item.FireAt) is { } next) _pending[item.Id] = item with { FireAt = next };
                else _pending.Remove(item.Id);
            }
            PersistLocked();
        }
        int fired = 0;
        try
        {
            foreach (var item in due)
            {
                // One command at a time: the next one waits for this one.
                if (MustWait(item))
                {
                    lock (_lock)
                    {
                        if (_disposed || (item.Repeats is not null && !_pending.ContainsKey(item.Id))) continue;
                        _pending[item.Id] = item;
                        PersistLocked();
                    }
                    continue;
                }
                fired++;
                try { _onDue?.Invoke(item, Math.Max(0, (now - item.FireAt).TotalSeconds)); } catch { }
                try { ItemFired?.Invoke(item); } catch { }
            }
        }
        finally
        {
            lock (_lock) _isFiring = false;
        }
        Changed?.Invoke();
        return fired;
    }

    private bool MustWait(ScheduledItem item)
    {
        try { return _mustWait?.Invoke(item) ?? false; }
        catch { return true; }
    }

    private void RescheduleDriverLocked()
    {
        CancelDriverLocked();
        if (_disposed || !_pending.Values.Any(i => !i.IsPaused))
            return;

        var cts = new CancellationTokenSource();
        _driverCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    FireDue(_utcNow());
                    double remaining;
                    lock (_lock)
                    {
                        var waiting = _pending.Values.Where(i => !i.IsPaused).ToList();
                        if (_disposed || token.IsCancellationRequested || waiting.Count == 0) return;
                        remaining = (waiting.Min(i => i.FireAt) - _utcNow()).TotalSeconds;
                    }
                    double chunk = remaining > 0 ? Math.Clamp(remaining, 0.05, MaxPollChunkSeconds) : WaitingPollSeconds;
                    await Task.Delay(TimeSpan.FromSeconds(chunk), token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                lock (_lock)
                {
                    if (ReferenceEquals(_driverCts, cts))
                        _driverCts = null;
                }
                try { cts.Dispose(); } catch { }
            }
        }, CancellationToken.None);
    }

    private void CancelDriverLocked()
    {
        var old = _driverCts;
        _driverCts = null;
        if (old is not null)
        {
            try { old.Cancel(); } catch { }
        }
    }

    // MARK: - Persistence

    private static bool IsReparsePoint(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.LinkTarget is not null || (fi.Exists && (fi.Attributes & FileAttributes.ReparsePoint) != 0);
        }
        catch
        {
            return true;
        }
    }

    private void LoadPersistedLocked()
    {
        if (_storagePath is null || !File.Exists(_storagePath) || IsReparsePoint(_storagePath))
            return;

        try
        {
            var json = File.ReadAllText(_storagePath, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<List<ScheduledItem>>(json, JsonOptions);
            if (loaded is null)
                return;

            foreach (var item in loaded.OrderBy(i => i.FireAt))
            {
                if (_pending.Count >= MaxPending)
                    break;
                if (item.Repeats is { IsValid: false })
                    continue;
                var id = item.Id == Guid.Empty ? Guid.NewGuid() : item.Id;
                _pending[id] = item with { Id = id, Label = item.Label ?? string.Empty, Command = item.Command ?? string.Empty };
            }
        }
        catch
        {
            // Ignore malformed persisted schedule file.
        }
    }

    private void PersistLocked()
    {
        if (_storagePath is null || IsReparsePoint(_storagePath))
            return;

        string? tmp = null;
        try
        {
            var dir = Path.GetDirectoryName(_storagePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var snapshot = _pending.Values.OrderBy(i => i.FireAt).ToList();
            var json = JsonSerializer.Serialize(snapshot, JsonOptions);
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json);

            tmp = $"{_storagePath}.{Guid.NewGuid():N}.tmp";
            var opts = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (!OperatingSystem.IsWindows())
                opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

            using (var fs = new FileStream(tmp, opts))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }

            if (IsReparsePoint(_storagePath))
                return;

            File.Move(tmp, _storagePath, overwrite: true);
            tmp = null;
        }
        catch
        {
            // Non-fatal persistence error.
        }
        finally
        {
            if (tmp is not null)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            CancelDriverLocked();
            _pending.Clear();
        }
    }
}
