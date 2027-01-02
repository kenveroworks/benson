namespace Benson.Core.Security;

/// <summary>
/// Where a message goes: a site, an app, or an AI agent in a terminal. "Don't ask again" on the card is about one of them,
/// for today or always.
/// </summary>
/// <param name="Name">As the card and Settings show it.</param>
public sealed record SendPlace(string Id, string Name)
{
    public const string Offer = "Don't ask again", ForToday = "For today", Always = "Always";
    public string Question => $"Don't ask for {Name}";

    /// <summary>Null in a browser that does not tell which page is in front.</summary>
    internal static SendPlace? Of(string app, string process, string browserUrl)
    {
        if (SafetyGate.IsBrowserApp(app) || SafetyGate.IsBrowserApp(process))
        {
            if (!SafetyGate.TryNormalizeHttpUrl((browserUrl ?? string.Empty).Trim(), out var page) || page is null) return null;
            string host = SafetyGate.CanonicalHost(page.Host);
            return new($"site:{host}", host);
        }
        string name = PrivacyAppPolicy.NormalizeProcessName(process is { Length: > 0 } ? process : app);
        return name.Length == 0 ? null : new($"app:{name}", app is { Length: > 0 } ? app : process);
    }

    internal static SendPlace Of(TerminalProgram agent) => new($"agent:{agent.Name}", $"{char.ToUpperInvariant(agent.Name[0])}{agent.Name[1..]} in the terminal");
}

/// <summary>Messages to this place go without a question, until <paramref name="Until"/> or until the user takes it back.</summary>
public sealed record SendPermission(string Id, string Name, DateTimeOffset? Until = null)
{
    /// <summary>"For today" lasts until the next four in the morning, so an evening at work does not end at midnight.</summary>
    private const int DayEndsAt = 4;

    public const string Title = "Sends without asking", TakeBack = "Ask again";
    public string HowLong => Until is null ? SendPlace.Always : SendPlace.ForToday;

    internal bool Holds(DateTimeOffset now) => Until is not { } until || now < until;

    internal static DateTimeOffset EndOfDay(DateTimeOffset now)
    {
        var end = now.Date.AddHours(DayEndsAt);
        if (now.DateTime >= end) end = end.AddDays(1);
        return new DateTimeOffset(end, TimeZoneInfo.Local.GetUtcOffset(end));
    }
}
