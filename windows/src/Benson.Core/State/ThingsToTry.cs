namespace Benson.Core.State;

/// <summary>Example commands, shown in Settings and in the empty command bar.</summary>
public static class ThingsToTry
{
    public sealed record Example(string Phrase, string Note);

    public const string Title = "Things to try";
    public static string Detail => $"Example commands, and how to stop {AssistantName.Current}.";

    public static IReadOnlyList<Example> Examples =>
    [
        new($"{AssistantName.Current}, open YouTube", "Instant, handled on your computer"),
        new("What is this?", "Explains what is under your cursor"),
        new("Summarize this page", "Reads the screen and answers in a card"),
        new("Tell me when this download is done", "Keeps an eye on it for you"),
        new("Every weekday at 9, open my mail", "Does it by itself from then on"),
        new("Reply to the last email and say thanks", "A multi-step task across apps"),
        new("Type in the chat: running late", "Types what you say"),
        new("Scroll down... more... up", "Keeps going without the wake word"),
        new("Undo that", $"Rewinds {AssistantName.Current}'s last reversible actions"),
        new("Remember that I use Thunderbird for email", "Saved to memory.md on your computer"),
        new("When I say good morning, open Mail then open Calendar", "Creates a voice shortcut")
    ];

    /// <summary>How to stop Benson, in one line. Shown wherever examples are shown.</summary>
    /// <param name="seesInput">False where no app may watch the keyboard and the mouse, as on Wayland.</param>
    public static string HowToStop(bool seesInput) => seesInput
        ? $"To stop {AssistantName.Current}: press Esc twice, say \"stop\", or click Stop on the bar. Moving the mouse while {AssistantName.Current} is clicking also takes control back."
        : $"To stop {AssistantName.Current}: say \"stop\", or click Stop on the bar.";

    private static string[] BarPlaceholders(string name) =>
    [
        $"Ask {name} anything\u2026",
        "Try: open YouTube",
        "Try: summarize this page",
        "Try: what is this?",
        "Try: reply to the last email and say thanks",
        "Try: when I say good morning, open Mail"
    ];

    /// <summary>What the empty command bar says the <paramref name="index"/>th time it opens.</summary>
    /// <param name="name">See <see cref="Networking.WakePhraseChoice.AssistantName"/>.</param>
    public static string Placeholder(int index, string name)
    {
        var all = BarPlaceholders(name);
        return all[(index % all.Length + all.Length) % all.Length];
    }
}
