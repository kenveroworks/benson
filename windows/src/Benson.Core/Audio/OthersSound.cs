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
}
