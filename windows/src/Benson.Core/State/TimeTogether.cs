using Benson.Core.Models;

namespace Benson.Core.State;

/// <summary>
/// How long the user and Benson are at something: it hears them, thinks, works or waits for a yes. Waiting for the next
/// command is not that.
/// </summary>
public sealed class TimeTogether
{
    /// <summary>A question nobody answers, or a microphone that hears a television, is not time together.</summary>
    public const double LongestWait = 60;
    private JarvisPhase _phase = JarvisPhase.Sleeping;
    private double _since;

    /// <summary>A live talk is on. All of that counts.</summary>
    public bool IsLive { get; set; }

    /// <summary>The seconds that the phase before <paramref name="next"/> lasted, as far as they count.</summary>
    public double Turned(JarvisPhase next, double now)
    {
        double lasted = Math.Max(0, now - _since);
        var before = _phase;
        (_phase, _since) = (next, now);
        if (IsLive) return lasted;
        return before switch
        {
            JarvisPhase.Thinking or JarvisPhase.Acting => lasted,
            JarvisPhase.Listening or JarvisPhase.Confirming => Math.Min(lasted, LongestWait),
            _ => 0
        };
    }

    public static string Text(double seconds)
    {
        int minutes = (int)Math.Round(seconds / 60, MidpointRounding.AwayFromZero);
        if (minutes == 0) return seconds > 0 ? "< 1 min" : "0 min";
        return minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";
    }

    /// <summary>The same in pieces: the numbers stand large, and "h" and "min" small beside them.</summary>
    public static IEnumerable<(string Text, bool IsLarge)> Parts(double seconds) =>
        Text(seconds).Split(' ').SelectMany(static (part, i) => ((string, bool)[])[(i == 0 ? string.Empty : " ", false), (part, !char.IsLetter(part[0]))]);
}
