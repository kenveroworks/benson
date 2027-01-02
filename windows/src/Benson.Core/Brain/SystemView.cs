using Benson.Core.Audio;

namespace Benson.Core.Brain;

/// <summary>What the system itself shows in place of the windows.</summary>
internal enum SystemView
{
    Desktop,
    /// <summary>Every open window at once: Mission Control, Task View, the Activities overview.</summary>
    AllWindows
}

/// <summary>
/// "Show desktop" and "Mission Control": done on this computer as soon as they are said, also while a task is at work,
/// with no model call. <see cref="DesktopCommand"/> has the words for the desktop.
/// The Mac has the same rules in <c>SystemView.swift</c>.
/// </summary>
internal static class SystemViews
{
    /// <summary>People take the name they know from one system to the next, so each of them works on all.</summary>
    private static readonly HashSet<string> Names = ["mission control", "task view", "activities overview", "window overview"];

    /// <summary>A name that is an ordinary word as well, so it has to be asked for.</summary>
    private const string Activities = "activities";

    private static readonly HashSet<string> Opening = [.. DesktopCommand.Ways, "open", "open up", "launch", "start", "enter"];

    /// <summary>What <paramref name="command"/>, whole, asks for.</summary>
    public static SystemView? Asked(string command)
    {
        if (DesktopCommand.Matches(command)) return SystemView.Desktop;
        if (DesktopCommand.BareWords(command) is not { Count: > 0 and <= 7 } words) return null;
        string said = string.Join(' ', words);
        if (Names.Contains(said)) return SystemView.AllWindows;
        return Names.Append(Activities).Any(n => said.EndsWith($" {n}", StringComparison.Ordinal) && Opening.Contains(WithoutArticle(said[..^(n.Length + 1)])))
            ? SystemView.AllWindows : null;
    }

    private static string WithoutArticle(string way) => way.EndsWith(" the", StringComparison.Ordinal) ? way[..^4] : way;

    /// <summary>What a model may name as an app to open when it means one of these.</summary>
    public static SystemView? Target(string? target) =>
        DesktopCommand.IsDesktopTarget(target) ? SystemView.Desktop
        : target?.Trim().ToLowerInvariant() is { } name && (Names.Contains(name) || name == Activities) ? SystemView.AllWindows : null;

    // ---------------- a word that was heard wrong ----------------

    /// <summary>What was meant, when that is how it sounds.</summary>
    /// <param name="Words">The command that it sounds like.</param>
    /// <param name="IsSure">Nothing else that people say to a computer sounds so much like it. Otherwise the model is asked.</param>
    internal readonly record struct Guess(SystemView View, string Words, bool IsSure);

    /// <summary>
    /// "Version control" is as close to "Mission Control" as 0.87 and "permission control" 0.89, what was meant for it began
    /// at 0.91. For the desktop no number tells them apart: "share desktop" has 0.91, "shroud desktop" 0.84.
    /// </summary>
    internal const double SureLikeness = 0.9, WorthAsking = 0.76;

    /// <summary>What a short command sounds like that is none of these as it was written down.</summary>
    public static Guess? SoundsLike(string command)
    {
        if (Asked(command) is not null || DesktopCommand.BareWords(command) is not { Count: >= 2 and <= 4 } words) return null;
        string said = string.Join(' ', words), joined = NameMatcher.Joined(said);
        var sounds = SoundMatch.Pronunciations(said);
        double Like(string words) => NameMatcher.Likeness(joined, sounds, words);
        if (Like("mission control") >= SureLikeness || Like("open mission control") >= SureLikeness) return new(SystemView.AllWindows, "mission control", IsSure: true);
        return Like("show desktop") >= WorthAsking ? new(SystemView.Desktop, "show desktop", IsSure: false) : null;
    }
}
