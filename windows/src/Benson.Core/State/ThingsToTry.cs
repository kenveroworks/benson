namespace Benson.Core.State;

/// <summary>What the empty command bar says, one after the other.</summary>
public static class ThingsToTry
{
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
