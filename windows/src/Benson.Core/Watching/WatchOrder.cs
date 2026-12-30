using Benson.Core.Accessibility;
using Benson.Core.Brain;

namespace Benson.Core.Watching;

/// <summary>
/// Something the user wants to know, or wants done, once a window shows it: "tell me when the download is done", "each time the
/// other one has moved, make your move until the game is over". It ends when it has happened. Whether it goes on after that is up
/// to the model, which asks for the next one together with its steps.
/// </summary>
public sealed record WatchOrder
{
    public const int LongestCondition = 160;
    private const int LongestNote = 1_000;

    private WatchOrder(string condition, string next, string words, OpenWindow window, DateTimeOffset startedAt) =>
        (Condition, Next, Words, Window, StartedAt) = (condition, next, words, window, startedAt);

    public Guid Id { get; } = Guid.NewGuid();
    /// <summary>As it completes "until …": "the download is done".</summary>
    public string Condition { get; }
    /// <summary>What the model means to do then, a note to itself. Empty: the user is only told.</summary>
    public string Next { get; }
    /// <summary>What the user said. This alone is the order.</summary>
    public string Words { get; }
    public OpenWindow Window { get; }
    public DateTimeOffset StartedAt { get; }
    /// <summary>What this and the rounds before it have cost, and where the user is asked whether to go on.</summary>
    public double SpentUsd { get; init; }
    public double AsksAtUsd { get; init; } = SpendingGuard.FirstCommandCheckpointUsd;

    /// <summary>Null when nothing says what to wait for.</summary>
    public static WatchOrder? Of(string? condition, string? next, string words, OpenWindow window, DateTimeOffset? startedAt = null)
    {
        string until = Bare(condition ?? string.Empty);
        foreach (string lead in (string[])["until", "when"])
        {
            int end = until.TakeWhile(static c => !char.IsWhiteSpace(c)).Count();
            if (until[..end].Equals(lead, StringComparison.OrdinalIgnoreCase)) until = Bare(until[end..]);
        }
        if (until.Length == 0) return null;
        return new(Upto(until, LongestCondition), Upto((next ?? string.Empty).Trim(), LongestNote), words, window, startedAt ?? DateTimeOffset.UtcNow);
    }

    /// <summary>Without the blanks, dots and quotation marks around it.</summary>
    private static string Bare(string text)
    {
        static bool IsEdge(char c) => char.IsWhiteSpace(c) || c is '.' or '…' or '"' or '“' or '”';
        int start = 0, end = text.Length;
        while (start < end && IsEdge(text[start])) start++;
        while (end > start && IsEdge(text[end - 1])) end--;
        return text[start..end];
    }

    internal static string Upto(string text, int most) => text.Length <= most ? text : text[..(char.IsHighSurrogate(text[most - 1]) ? most - 1 : most)];

    /// <summary>What the user hears when the task that began it is over.</summary>
    public string Promise => $"I'm watching until {Condition}.";

    /// <summary>As the last step of a reply that goes on it is only a wait for the next look, and that comes without it.</summary>
    internal static bool IsOnlyAWait(StepOutcome? last, bool goesOn) => goesOn && last is { Ok: true, Step.Op: "watch_screen" };
    internal const string OnlyAWait = "not watching: each reply brings a fresh picture anyway. To be called later, make `watch_screen` the last step of a reply with more_steps false";

    public bool IsOnlyToTell => Next.Length == 0;

    /// <summary>For the bar and the menu.</summary>
    public static string? Summary(IReadOnlyList<WatchOrder> orders) => orders.Count switch
    {
        0 => null,
        1 => $"Watching until {orders[0].Condition}",
        _ => $"Watching for {orders.Count} things"
    };

    /// <summary>For the model: what is being watched for, or null when nothing is. The model wrote these lines itself.</summary>
    public static string? Note(IReadOnlyList<WatchOrder> orders) => orders.Count == 0 ? null
        : "YOU ARE WATCHING until " + string.Join(", until ", orders.Select(static o => $"\"{o.Condition}\" ({o.Window.App.AppName})")) +
          ". `cancel_scheduled` with those words in `label` ends it.";

    /// <summary>
    /// For the model once it has happened. What it meant to do then may rest on what stood on a page, so it is given as a note.
    /// The order is the command above it, which is the user's.
    /// </summary>
    public string NoteOnceItHappened =>
        $"WATCHING IS OVER: you were waiting until \"{Condition}\", and that has happened. The command above is what the user said when it began, and its first steps are done. " +
        $"Look at the screen as it is now and do what they want done at this point. Your own note from then: \"{Next}\". " +
        "If they want it again after this, make `watch_screen` your last step, or you will miss the next time. If there is nothing more to wait for, leave it out.";

    /// <summary>"Stop watching" and nothing more. Any other way to say it is up to the model.</summary>
    public static bool IsStop(string said) =>
        SettledWords(said) is ["stop", "watching", .. var rest] && rest.All(static w => w is "it" or "that" or "this" or "now" or "please");

    private static string[] SettledWords(string text) =>
        string.Concat(text.ToLowerInvariant().Select(static c => char.IsLetter(c) ? c : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
