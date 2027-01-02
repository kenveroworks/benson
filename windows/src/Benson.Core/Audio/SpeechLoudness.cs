namespace Benson.Core.Audio;

/// <summary>
/// Whether speech without Benson's name is the user's, by how loud it is compared with their own commands. Somebody else in
/// the room is further from the microphone: at two or three times the distance they are 6 to 10 dB quieter. A person's own
/// words after a pause are 8 dB quieter in 3 of 100 cases (757 pauses of real people, in 13 languages).
/// </summary>
public static class SpeechLoudness
{
    public const float SomebodyElseDb = 8;
    /// <summary>From here on it may be somebody else, and what was said has to tell.</summary>
    public const float MaybeDb = 3;
    /// <summary>One word can be soft. This much speech has to be heard before it is judged while it goes on.</summary>
    public const double JudgeAfterSeconds = 1.0;
    /// <summary>
    /// What goes on after a command is told a little later: the first words after a pause can be soft. Over one second a person
    /// is 8 dB quieter than before in 4 of 100 cases, over one and a half in less than 3 (252 pauses of real people).
    /// </summary>
    public const double TellRestAfterSeconds = 1.5;
    /// <summary>
    /// What may be somebody else, by the voice too, is not listened to for longer. Without a voice to compare with it is heard to
    /// its end: people are 3 to 8 dB quieter over 4 seconds in 29 of 100 cases (104 longer stretches of the same people).
    /// </summary>
    public const double MaybeSeconds = 4.0;

    /// <summary>
    /// Sound this far below the command so far is a pause in it, also when somebody else talks in it. A person's own soft
    /// syllables are that quiet too, but not for as long as a pause.
    /// </summary>
    public const float PauseDb = 14;

    internal const float Nothing = -120;
    internal const int Frame = 320;

    /// <summary>
    /// How loud the speech in 16 kHz audio is, in dB below full scale: the louder half of its 20 ms frames, without the
    /// silence around them. A single click does not count.
    /// </summary>
    public static float Of(ReadOnlySpan<short> samples)
    {
        return samples.Length / Frame < 8 ? Nothing : OfFrames(FramePowers(samples));
    }

    /// <summary>The power of each 20 ms frame, 1 being full scale.</summary>
    internal static double[] FramePowers(ReadOnlySpan<short> samples)
    {
        var powers = new double[samples.Length / Frame];
        for (int i = 0; i < powers.Length; i++)
        {
            double sum = 0;
            foreach (short s in samples.Slice(i * Frame, Frame)) sum += (double)s * s;
            powers[i] = sum / Frame / (32_768.0 * 32_768.0);
        }
        return powers;
    }

    /// <param name="powers">The power of each 20 ms frame. They are sorted.</param>
    internal static float OfFrames(double[] powers)
    {
        int n = powers.Length;
        if (n < 8) return Nothing;
        Array.Sort(powers);
        // The few loudest frames may be a click, and 25 dB below the loud parts there is no speech any more.
        static int WithoutTheLoudest(int count) => count > 20 ? (int)(count * 0.95) : count - 2;
        double top = powers[WithoutTheLoudest(n)];
        int first = Array.FindIndex(powers, p => p > top * 0.00316);
        if (top <= 1e-11 || first < 0 || n - first < 2) return Nothing;
        int last = first + WithoutTheLoudest(n - first);
        int from = first + (last + 1 - first) / 2;
        double mean = 0;
        for (int i = from; i <= last; i++) mean += powers[i];
        return (float)(10 * Math.Log10(mean / (last + 1 - from) + 1e-12));
    }

    public enum Speaker { User, Maybe, SomebodyElse }

    /// <param name="usual">How loud the user's commands are. Without one to compare with, it is the user.</param>
    public static Speaker WhoSpoke(float heard, float? usual)
    {
        if (usual is not > Nothing + 20 || heard <= Nothing) return Speaker.User;
        float quieter = usual.Value - heard;
        return quieter > SomebodyElseDb ? Speaker.SomebodyElse : quieter > MaybeDb ? Speaker.Maybe : Speaker.User;
    }

    /// <summary>
    /// Whether speech in the open mic is left out. With the name it is said to Benson, whoever says it. "Stop" and "go to
    /// sleep" always count.
    /// </summary>
    /// <param name="noticed">While it went on it was already taken for somebody else.</param>
    public static bool IsLeftOut(Speaker who, bool noticed, bool hasName, bool stops) =>
        !hasName && !stops && (who == Speaker.SomebodyElse || (noticed && who == Speaker.Maybe));
}

/// <summary>Speech that was left out, because it was somebody else's as far as one can tell.</summary>
/// <param name="Until">When it ended.</param>
public sealed record OthersHeard(float Loudness, double Until)
{
    /// <summary>
    /// Whether speech that began then is still theirs: what anybody says this soon after their last words goes with them, as
    /// the caller's own does (<see cref="CommandJoining.RestSeconds"/>), unless a louder voice says it. Often it is too short
    /// to know the voice by.
    /// </summary>
    public bool GoOn(float loudness, double began, float louderBy = SpeechLoudness.MaybeDb) =>
        loudness - Loudness <= louderBy && began - Until <= CommandJoining.RestSeconds;

    /// <summary>Somebody else who was heard this short a time ago is still there.</summary>
    public const double AroundSeconds = 30.0;
}

/// <summary>
/// The loudness of the last 15 seconds in 20 ms frames, and in which of them somebody spoke: who is in front of the
/// microphone, and since when.
/// </summary>
public sealed class LoudnessTrack
{
    private const int Kept = 750;
    /// <summary>A voice is known by this much of it.</summary>
    private const int NewFrames = 13;
    private const int PauseFrames = 10;
    /// <summary>Talk that a louder voice begins after: at least this much of it, in the last few seconds.</summary>
    private const int TalkFrames = 40, LookBackFrames = 250;

    private readonly double[] _power = new double[Kept];
    private readonly bool[] _speech = new bool[Kept];
    private long _frame = -1;
    private double _sum;
    private int _samples;
    private bool _spoken;

    /// <param name="end">The cursor behind these samples.</param>
    public void Append(ReadOnlySpan<short> samples, long end, bool isSpeech)
    {
        long at = end - samples.Length;
        foreach (short s in samples)
        {
            long frame = at++ / SpeechLoudness.Frame;
            if (frame != _frame) Close(frame);
            _sum += (double)s * s;
            _samples++;
            _spoken |= isSpeech;
        }
    }

    private void Close(long next)
    {
        if (_frame >= 0)
        {
            _power[_frame % Kept] = _samples == 0 ? 0 : _sum / _samples / (32_768.0 * 32_768.0);
            _speech[_frame % Kept] = _spoken;
            // After a jump of the cursor, what lies between was never heard.
            for (long f = _frame + 1; f < next && f - _frame <= Kept; f++) (_power[f % Kept], _speech[f % Kept]) = (0, false);
        }
        (_frame, _sum, _samples, _spoken) = (next, 0, 0, false);
    }

    private double[] Frames(long from, long to, bool speechOnly)
    {
        long first = Math.Max(Math.Max(0, _frame - Kept + 1), from / SpeechLoudness.Frame), last = Math.Min(_frame, to / SpeechLoudness.Frame);
        var found = new List<double>();
        for (long f = first; f < last; f++) if (!speechOnly || _speech[f % Kept]) found.Add(_power[f % Kept]);
        return [.. found];
    }

    public float Of(long from, long to) => SpeechLoudness.OfFrames(Frames(from, to, speechOnly: false));

    /// <summary>Whether what was heard last, after a pause, is a voice much quieter than the one before it: somebody else.</summary>
    public bool EndsWithSomebodyElse(long from, long to)
    {
        var heard = Frames(from, to, speechOnly: false);
        float level = SpeechLoudness.OfFrames([.. heard]);
        if (level <= SpeechLoudness.Nothing) return false;
        double pause = Math.Pow(10, (level - SpeechLoudness.PauseDb) / 10);
        int end = Array.FindLastIndex(heard, p => p >= pause), start = end, quiet = 0;
        if (end < 0) return false;
        for (int i = end; i >= 0 && quiet < PauseFrames; i--)
        {
            if (heard[i] >= pause) (start, quiet) = (i, 0);
            else quiet++;
        }
        float before = SpeechLoudness.OfFrames(heard[..start]), newest = SpeechLoudness.OfFrames(heard[start..(end + 1)]);
        return newest > SpeechLoudness.Nothing && before - newest > SpeechLoudness.SomebodyElseDb;
    }

    /// <summary>
    /// Where a voice began that is much louder than the talk before it, if one just did: the others were further away, and
    /// this is the user. Null while the same voice goes on, and after silence.
    /// </summary>
    public long? LouderVoiceSince(long now, long earliest)
    {
        long began = now - NewFrames * SpeechLoudness.Frame;
        var talk = Frames(Math.Max(earliest, began - LookBackFrames * SpeechLoudness.Frame), began, speechOnly: true);
        if (talk.Length < TalkFrames) return null;
        float before = SpeechLoudness.OfFrames(talk), front = Of(began, now);
        return front - before > SpeechLoudness.SomebodyElseDb ? began : null;
    }
}
