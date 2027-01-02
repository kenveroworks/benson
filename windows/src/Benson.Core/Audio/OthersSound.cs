namespace Benson.Core.Audio;

/// <summary>What one app sends to the speakers right now.</summary>
/// <param name="App">Its process.</param>
/// <param name="Peak">How loud it is, from 0 to 1. Null when the system does not say.</param>
/// <param name="IsSystemSound">A sound of the system itself, such as an alert.</param>
public readonly record struct AppSound(uint App, float? Peak, bool IsMuted = false, bool IsSystemSound = false);

/// <summary>
/// What plays besides Benson. All that the speakers play has Benson's own voice in it. When a long reply came in pieces,
/// its first one looked like a video by the time the second one came, and Benson could only be talked over by its name.
/// </summary>
public static class OthersSound
{
    /// <summary>Quieter than this is silence.</summary>
    public const float LeastPeak = 0.005f;

    /// <summary>Whether something other than Benson, the process <paramref name="own"/>, can be heard.</summary>
    public static bool IsHeard(IReadOnlyCollection<AppSound> sounds, uint own)
    {
        // Something is heard, and nobody says how loud that one app is: it can only be that app when Benson itself is silent.
        bool isBensonSilent = !sounds.Any(s => s.App == own && s.Peak > LeastPeak);
        return sounds.Any(s => s.App != own && !s.IsMuted && !s.IsSystemSound && (s.Peak is { } peak ? peak > LeastPeak : isBensonSilent));
    }

    /// <summary>
    /// What plays has to be this much quieter at the microphone than the command: it would have to get as much louder, all of a
    /// sudden, as somebody else is quieter than the user, to be taken for them.
    /// </summary>
    private const float PlaysFarBelowDb = SpeechLoudness.SomebodyElseDb + SpeechLoudness.MaybeDb;

    /// <summary>
    /// A command was said to Benson by name while something played. Where in what was recorded since then the user goes on
    /// with it, or null when that can be what plays. It is surely the user when what plays is much quieter at the
    /// microphone, and what follows is as loud as the command was.
    /// </summary>
    /// <param name="played">How loud what plays is.</param>
    /// <param name="usual">How loud the command was.</param>
    /// <param name="withinSeconds">How soon after the command it has to begin.</param>
    public static int? WhereUserGoesOn(ReadOnlySpan<short> after, float played, float usual, double withinSeconds)
    {
        const int tenth = 5, softBeginning = 10;
        var powers = SpeechLoudness.FramePowers(after);
        double least = Math.Pow(10, (usual - SpeechLoudness.SomebodyElseDb) / 10.0);
        if (played <= SpeechLoudness.Nothing || usual - played < PlaysFarBelowDb) return null;
        int loud = 0;
        while (loud + tenth <= powers.Length && powers.AsSpan(loud, tenth).ToArray().Average() < least) loud++;
        if (loud + tenth > powers.Length || loud * SpeechLoudness.Frame / 16_000.0 > withinSeconds) return null;
        int start = Math.Max(0, loud - softBeginning);
        // What plays may have become louder since.
        if (usual - SpeechLoudness.OfFrames(powers[..start]) < PlaysFarBelowDb) return null;
        float said = SpeechLoudness.OfFrames(powers[loud..]);
        return said > SpeechLoudness.Nothing && SpeechLoudness.WhoSpoke(said, usual) == SpeechLoudness.Speaker.User
            ? start * SpeechLoudness.Frame : null;
    }
}
