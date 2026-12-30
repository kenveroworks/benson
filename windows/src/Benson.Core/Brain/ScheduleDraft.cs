using Benson.Core.State;
using System.Globalization;

namespace Benson.Core.Brain;

/// <summary>The words of the Schedule part of Settings, the same on both systems.</summary>
public static class ScheduleText
{
    public const string Title = "Timed commands and reminders";
    public static string Footer => $"They run while {AssistantName.Current} is open and your computer is awake and unlocked. Risky steps still ask you first.";
    public const string EmptyTitle = "Nothing planned";
    public static string EmptyDetail => $"Make one here, or just say it to {AssistantName.Current}.";
    public const string SayItTitle = "Or say it";

    public static readonly IReadOnlyList<(string Title, string Example)> Examples =
    [
        ("Once", "\u201CAt 5, get my workspace ready and open X on the left.\u201D"),
        ("Again and again", "\u201CEvery weekday at 9, open my mail.\u201D"),
        ("A reminder", "\u201CRemind me in 20 minutes to call back.\u201D")
    ];

    public static readonly IReadOnlyList<(ScheduleOften Value, string Label)> Often =
    [
        (ScheduleOften.Once, "Once"),
        (ScheduleOften.Daily, "Every day"),
        (ScheduleOften.Weekdays, "Weekdays"),
        (ScheduleOften.Weekends, "Weekends"),
        (ScheduleOften.Days, "Days you choose"),
        (ScheduleOften.Interval, "Every few minutes or hours")
    ];

    public static string Hint(bool isReminder) => isReminder ? "Call the dentist" : "Open X on the left and my notes on the right";

    /// <summary>The line below the name in the list.</summary>
    public static string Detail(ScheduledItem item, DateTimeOffset? now = null, TimeZoneInfo? timeZone = null, CultureInfo? culture = null)
    {
        string when = item.When(now, timeZone, culture);
        string said = item.IsReminder ? $"Reminder, {when}" : char.ToUpperInvariant(when[0]) + when[1..];
        return item.IsPaused ? $"Off. {said}" : said;
    }

    public static string Of(ScheduleProblem problem) => problem switch
    {
        ScheduleProblem.NothingToDo => $"Write what {AssistantName.Current} should do or remind you of.",
        ScheduleProblem.NoTime => "Write a time, such as 17:30.",
        ScheduleProblem.IsPast => "Choose a time that is still to come.",
        ScheduleProblem.TooFar => "Choose a day within the next year.",
        ScheduleProblem.NoDays => "Choose at least one day.",
        _ => $"There are {LocalScheduler.MaxPending} already. Delete one first."
    };

    /// <summary>The days in the order this computer shows them.</summary>
    public static IReadOnlyList<(DayOfWeek Day, string Short)> Week(CultureInfo? culture = null)
    {
        int first = (int)(culture ?? CultureInfo.CurrentCulture).DateTimeFormat.FirstDayOfWeek;
        return [.. Enumerable.Range(0, 7).Select(i => (DayOfWeek)((first + i) % 7)).Select(d => (d, d.ToString()[..3]))];
    }
}

public enum ScheduleOften { Once, Daily, Weekdays, Weekends, Days, Interval }

public enum ScheduleProblem { NothingToDo, NoTime, IsPast, TooFar, NoDays, TooMany }

/// <summary>One reminder or timed command while it is written in Settings.</summary>
public sealed class ScheduleDraft
{
    private static readonly int[] Intervals = [5, 10, 15, 30, 60, 120, 180, 240, 360, 720];

    private readonly TimeZoneInfo _zone;
    private readonly DateTime _firstDate;
    private readonly string _firstTime;

    public ScheduleDraft(DateTimeOffset? now = null, TimeZoneInfo? timeZone = null)
    {
        _zone = timeZone ?? TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(now ?? DateTimeOffset.Now, _zone);
        var hour = local.Date.AddHours(local.Hour + 1);
        Date = _firstDate = hour.Date;
        Time = _firstTime = Written(hour);
    }

    public ScheduleDraft(ScheduledItem item, TimeZoneInfo? timeZone = null)
    {
        _zone = timeZone ?? TimeZoneInfo.Local;
        Item = item;
        IsReminder = item.IsReminder;
        Text = WordsOf(item);
        var local = TimeZoneInfo.ConvertTime(item.FireAt, _zone);
        Date = _firstDate = local.Date;
        Time = _firstTime = Written(local.DateTime);
        switch (item.Repeats)
        {
            case null:
                break;
            case { Days: 0 } every:
                Often = ScheduleOften.Interval;
                Minutes = Math.Max(1, every.Seconds / 60);
                break;
            case { } on:
                Days = on.Days;
                Often = on.Days switch
                {
                    ScheduleRepeat.EveryDay => ScheduleOften.Daily,
                    ScheduleRepeat.Weekdays => ScheduleOften.Weekdays,
                    ScheduleRepeat.Weekends => ScheduleOften.Weekends,
                    _ => ScheduleOften.Days
                };
                break;
        }
    }

    /// <summary>The one that is changed. Null for a new one.</summary>
    public ScheduledItem? Item { get; }
    public bool IsReminder { get; set; }
    public string Text { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    /// <summary>As written: "17:30", "5:30pm".</summary>
    public string Time { get; set; }
    public ScheduleOften Often { get; set; } = ScheduleOften.Once;
    /// <summary>See <see cref="ScheduleRepeat.Days"/>.</summary>
    public int Days { get; set; } = ScheduleRepeat.Bit(DayOfWeek.Monday);
    public int Minutes { get; set; } = 60;

    /// <summary>What the menu offers, with a time that was said and is none of these.</summary>
    public IReadOnlyList<int> OfferedMinutes => Intervals.Contains(Minutes) ? Intervals : [.. Intervals.Append(Minutes).Order()];

    private string Words => Text.Trim();
    private static string WordsOf(ScheduledItem item) => item.IsReminder ? item.Label : item.Command;
    private static string Written(DateTime at) => at.ToString("HH:mm", CultureInfo.InvariantCulture);

    public ScheduleProblem? Problem(DateTimeOffset? now = null)
    {
        if (Words.Length == 0) return ScheduleProblem.NothingToDo;
        if (Often == ScheduleOften.Interval) return null;
        if (LocalScheduler.ClockTime(Time) is null) return ScheduleProblem.NoTime;
        if (Often == ScheduleOften.Days && (Days & ScheduleRepeat.EveryDay) == 0) return ScheduleProblem.NoDays;
        if (Often != ScheduleOften.Once) return null;
        double ahead = (OnceAt() - (now ?? DateTimeOffset.Now)).TotalSeconds;
        return ahead < LocalScheduler.MinDelaySeconds ? ScheduleProblem.IsPast : ahead > LocalScheduler.MaxAheadSeconds ? ScheduleProblem.TooFar : null;
    }

    private DateTimeOffset OnceAt()
    {
        // What was not touched keeps its seconds.
        if (Item is not null && Date.Date == _firstDate && Time == _firstTime) return Item.FireAt;
        var (hour, minute) = LocalScheduler.ClockTime(Time) ?? (0, 0);
        return LocalScheduler.AtLocalTime(Date.Year, Date.Month, Date.Day, hour, minute, _zone);
    }

    /// <summary>The finished one. Its name stays unless the words changed.</summary>
    /// <param name="skills">The saved skills, so that one named here starts as if the user said it then.</param>
    public ScheduledItem Made(DateTimeOffset? now = null, SkillStore? skills = null)
    {
        var current = now ?? DateTimeOffset.Now;
        var (hour, minute) = LocalScheduler.ClockTime(Time) ?? (0, 0);
        ScheduleRepeat? repeats = Often switch
        {
            ScheduleOften.Once => null,
            ScheduleOften.Daily => new(ScheduleRepeat.EveryDay, hour, minute),
            ScheduleOften.Weekdays => new(ScheduleRepeat.Weekdays, hour, minute),
            ScheduleOften.Weekends => new(ScheduleRepeat.Weekends, hour, minute),
            ScheduleOften.Days => new(Days & ScheduleRepeat.EveryDay, hour, minute),
            _ => ScheduleRepeat.Every(Item?.Repeats is { Days: 0 } was && was.Seconds / 60 == Minutes ? was.Seconds : Minutes * 60)
        };
        var first = Often switch
        {
            ScheduleOften.Once => OnceAt(),
            ScheduleOften.Interval => Item is not null && repeats == Item.Repeats && Item.FireAt > current ? Item.FireAt : current.AddMinutes(Minutes),
            _ => repeats!.Next(current, current, _zone) ?? current
        };
        bool isSameText = Item is not null && WordsOf(Item) == Words && Item.IsReminder == IsReminder;
        return new ScheduledItem(
            Item?.Id ?? Guid.NewGuid(),
            isSameText ? Item!.Label : Words.Length > 80 ? Words[..80] : Words,
            IsReminder ? string.Empty : Words,
            first,
            FromUntrustedPlan: true,
            repeats,
            Item?.IsPaused ?? false,
            IsReminder || skills is null ? null : SkillAssistant.CallIn(Words, [Words], skills));
    }

    /// <summary>Puts it in the list. Null when that worked.</summary>
    public ScheduleProblem? SaveTo(LocalScheduler scheduler, DateTimeOffset? now = null, SkillStore? skills = null)
    {
        var current = now ?? DateTimeOffset.Now;
        if (Problem(current) is { } problem) return problem;
        return scheduler.Change(Made(current, skills), current).Error switch
        {
            null => null,
            ScheduleError.TooMany => ScheduleProblem.TooMany,
            _ => ScheduleProblem.IsPast
        };
    }
}
